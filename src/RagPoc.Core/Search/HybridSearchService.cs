using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Options;
using RagPoc.Core.Retrieval;
using RagPoc.Core.Text;

namespace RagPoc.Core.Search;

/// <summary>
/// Hybrid search: runs keyword (BM25) and vector search side by side and fuses the two rankings with
/// Reciprocal Rank Fusion (RRF), plus two precision signals:
/// <list type="bullet">
///   <item><b>Coverage</b>: the share of the query a passage contains, each word weighted by how rare it is (idf),
///   so "shuttle bus leave" prefers the passage about the shuttle bus over one that repeats "leave" many times.</item>
///   <item><b>Exact phrase</b>: the passage contains a quoted phrase, or the whole query word for word.</item>
/// </list>
/// <code>score = 1/(k + keyword rank) + 1/(k + vector rank) + (2 · coverage + phrase) / (k + 1)</code>
/// Each signal is worth at most what a rank-1 position is worth (coverage twice that), so no single ranking dominates.
/// Quoted phrases are required, <c>-words</c> are excluded, and when the query as typed finds nothing, misspelled words
/// are corrected from the index vocabulary.
/// </summary>
public sealed class HybridSearchService(
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    IEmbeddingInputFormatter inputFormatter,
    IVectorStore vectorStore,
    IKeywordIndex keywordIndex,
    IOptions<SearchOptions> options) : IHybridSearchService
{
    public async Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var settings = options.Value;
        settings.Validate();
        var topK = Math.Clamp(request.TopK ?? settings.TopK, 1, SearchOptions.MaxTopK);
        var stopwatch = Stopwatch.StartNew();

        var query = SearchQuery.Parse(request.Query);
        if (query.IsEmpty)
        {
            return SearchResponse.Empty(request.Query, request.Mode);
        }

        var result = await RunAsync(query, request, settings, topK, cancellationToken);

        // Spelling: a word that occurs nowhere in the knowledge base can never match a keyword. The corrected query only
        // replaces the query as typed when that found nothing; otherwise it is merely suggested. A word missing from the
        // index is often not a typo at all: "contractors" is a different question from "contracted", not a misspelling of it.
        string? correctedFrom = null;
        string? suggestion = null;
        var corrections = FindCorrections(query);
        if (corrections.Count > 0)
        {
            var corrected = query.ApplyCorrections(corrections);
            var correctedResult = request.AutoCorrect && result.Hits.Count == 0
                ? await RunAsync(SearchQuery.Parse(corrected), request, settings, topK, cancellationToken)
                : null;

            if (correctedResult is { Hits.Count: > 0 })
            {
                correctedFrom = query.Raw;
                query = SearchQuery.Parse(corrected);
                result = correctedResult;
            }
            else
            {
                suggestion = corrected;
            }
        }

        return new SearchResponse(
            request.Query, query, correctedFrom, suggestion, request.Mode, result.Hits, result.Facets, result.TotalMatches,
            Math.Max(keywordIndex.Count, vectorStore.Count), result.QueryVector, stopwatch.Elapsed);
    }

    /// <summary>Retrieves, scores and ranks the passages for one query.</summary>
    private async Task<RunResult> RunAsync(
        SearchQuery query, SearchRequest request, SearchOptions settings, int topK, CancellationToken cancellationToken)
    {
        // 1. Keyword retrieval (every chunk that contains at least one query word).
        var keywordHits = request.Mode == SearchMode.Semantic
            ? []
            : await keywordIndex.SearchAsync(query.Terms, int.MaxValue, cancellationToken);

        // 2. Vector retrieval.
        var queryVector = ReadOnlyMemory<float>.Empty;
        IReadOnlyList<VectorSearchHit> vectorHits = [];
        if (request.Mode != SearchMode.Keyword && vectorStore.Count > 0)
        {
            queryVector = await embeddingGenerator.GenerateVectorAsync(inputFormatter.FormatQuery(query.Text), cancellationToken: cancellationToken);
            var poolSize = Math.Max(settings.CandidatePoolSize, topK);
            vectorHits = await vectorStore.SearchAsync(queryVector, poolSize, documentIds: null, cancellationToken);

            if (request.DocumentIds is { Count: > 0 } scope)
            {
                // The global pool feeds the facets (result counts for every document). The selected documents also get a
                // pool of their own: filtered after a global top-N, their semantic matches would be lost as soon as
                // enough chunks in other documents scored higher.
                var scoped = await vectorStore.SearchAsync(queryVector, poolSize, scope, cancellationToken);
                vectorHits = [.. vectorHits.UnionBy(scoped, hit => hit.Chunk.Id)];
            }
        }

        // 3. Merge both candidate lists, apply the query operators, and score every survivor.
        var matcher = QueryMatcher.Create(query, keywordIndex.GetTerms);
        var candidates = new Dictionary<Guid, Candidate>();
        foreach (var hit in keywordHits)
        {
            candidates[hit.Chunk.Id] = new Candidate(hit.Chunk) { KeywordScore = hit.Score };
        }

        foreach (var hit in vectorHits.Where(h => h.Score >= settings.MinSemanticScore))
        {
            var candidate = candidates.TryGetValue(hit.Chunk.Id, out var existing) ? existing : candidates[hit.Chunk.Id] = new Candidate(hit.Chunk);
            candidate.IsSemanticMatch = true;
        }

        var survivors = candidates.Values.Where(c => matcher.Accepts(c)).ToList();
        foreach (var candidate in survivors)
        {
            candidate.SemanticScore = queryVector.IsEmpty ? 0f : VectorMath.CosineSimilarity(queryVector.Span, candidate.Chunk.Embedding.Span);
        }

        AssignRanks(survivors, c => c.KeywordScore, (c, rank) => c.KeywordRank = rank);
        AssignRanks(survivors.Where(c => c.IsSemanticMatch).ToList(), c => c.SemanticScore, (c, rank) => c.SemanticRank = rank);

        var signals = new FusionSignals(
            settings.RrfK,
            UsesKeywords: request.Mode != SearchMode.Semantic,
            UsesVectors: !queryVector.IsEmpty,
            UsesPhrase: matcher.HasPhrase,
            TermWeights: keywordIndex.GetTermWeights(query.Terms));
        foreach (var candidate in survivors)
        {
            candidate.Relevance = request.Mode == SearchMode.Semantic
                ? Math.Max(candidate.SemanticScore, 0f)
                : signals.Relevance(candidate);
        }

        var ranked = survivors
            .OrderByDescending(c => c.Relevance)
            .ThenByDescending(c => c.KeywordScore ?? 0f)
            .ThenBy(c => c.Chunk.DocumentTitle, StringComparer.Ordinal)
            .ThenBy(c => c.Chunk.Index)
            .ToList();

        // 4. Facets use the global cut-off; results use the cut-off within the selected documents.
        var facets = ApplyCutoff(ranked, settings.RelativeCutoff)
            .GroupBy(c => (c.Chunk.DocumentId, c.Chunk.DocumentTitle))
            .Select(g => new DocumentFacet(g.Key.DocumentId, g.Key.DocumentTitle, g.Count()))
            .OrderByDescending(f => f.HitCount)
            .ThenBy(f => f.Title, StringComparer.Ordinal)
            .ToList();

        var inScope = request.DocumentIds is { Count: > 0 } ids ? ranked.Where(c => ids.Contains(c.Chunk.DocumentId)).ToList() : ranked;
        var matches = ApplyCutoff(inScope, settings.RelativeCutoff);

        // Highlights only for the passages returned: finding them means tokenising the whole text, too costly for every candidate.
        var hits = matches
            .Take(topK)
            .Select((c, index) => new SearchHit(
                c.Chunk, index + 1, c.Relevance, c.KeywordScore, c.KeywordRank, c.SemanticScore, c.SemanticRank,
                c.MatchedTerms, c.ExactPhrase, matcher.Highlight(c.Chunk.Text)))
            .ToList();

        return new RunResult(hits, facets, matches.Count, queryVector);
    }

    private sealed record RunResult(
        IReadOnlyList<SearchHit> Hits, IReadOnlyList<DocumentFacet> Facets, int TotalMatches, ReadOnlyMemory<float> QueryVector);

    private Dictionary<string, string> FindCorrections(SearchQuery query)
    {
        var corrections = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var term in query.Terms)
        {
            if (keywordIndex.SuggestCorrection(term) is { } suggestion)
            {
                corrections[term] = suggestion.DisplayForm;
            }
        }

        return corrections;
    }

    /// <summary>Gives 1-based ranks by descending score; candidates without a score get no rank.</summary>
    private static void AssignRanks(IReadOnlyList<Candidate> candidates, Func<Candidate, float?> score, Action<Candidate, int> setRank)
    {
        var rank = 0;
        foreach (var candidate in candidates.Where(c => score(c) is not null).OrderByDescending(c => score(c)))
        {
            setRank(candidate, ++rank);
        }
    }

    private static List<Candidate> ApplyCutoff(IReadOnlyList<Candidate> ranked, float relativeCutoff)
    {
        if (ranked.Count == 0)
        {
            return [];
        }

        var threshold = ranked[0].Relevance * relativeCutoff;
        return ranked.Where(c => c.Relevance >= threshold).ToList();
    }

    /// <summary>
    /// The fusion formula. Each signal is worth at most 1/(k+1), the value of a rank-1 position, except coverage,
    /// which counts double: it is the signal that tells "contains what you asked for" from "is about something similar".
    /// </summary>
    private sealed record FusionSignals(int K, bool UsesKeywords, bool UsesVectors, bool UsesPhrase, IReadOnlyDictionary<string, double> TermWeights)
    {
        private const double CoverageWeight = 2;

        private double Perfect => 1.0 / (K + 1);

        private double Maximum => Perfect * ((UsesKeywords ? 1 + CoverageWeight : 0) + (UsesVectors ? 1 : 0) + (UsesKeywords && UsesPhrase ? 1 : 0));

        /// <summary>
        /// The share of the query's information a passage contains, weighting each word by its idf: for
        /// "shuttle bus leave", a passage with "shuttle bus" covers far more than one that only says "leave".
        /// </summary>
        private double Coverage(Candidate candidate)
        {
            var total = TermWeights.Values.Sum();
            return total <= 0 ? 0 : candidate.MatchedTerms.Sum(term => TermWeights.GetValueOrDefault(term)) / total;
        }

        public float Relevance(Candidate candidate)
        {
            var score = 0.0;
            if (UsesKeywords && candidate.KeywordRank is { } keywordRank)
            {
                score += 1.0 / (K + keywordRank);
            }

            if (UsesVectors && candidate.SemanticRank is { } semanticRank)
            {
                score += 1.0 / (K + semanticRank);
            }

            if (UsesKeywords)
            {
                score += Coverage(candidate) * CoverageWeight * Perfect;
                score += candidate.ExactPhrase && UsesPhrase ? Perfect : 0;
            }

            return Maximum == 0 ? 0f : (float)Math.Min(1.0, score / Maximum);
        }
    }

    /// <summary>
    /// Applies the query operators to a candidate and records which words and phrases it matched. A chunk's words come
    /// from the keyword index, where they were stored at indexing time, so a query does not tokenise every candidate again.
    /// </summary>
    private sealed class QueryMatcher
    {
        private readonly SearchQuery _query;
        private readonly Func<Guid, IReadOnlySet<string>?> _indexedTerms;
        private readonly HashSet<string> _terms;
        private readonly List<(Regex Pattern, IReadOnlyList<string> Terms)> _requiredPhrases;
        private readonly List<(Regex Pattern, IReadOnlyList<string> Terms)> _excludedPhrases;
        private readonly Regex? _wholeQueryPhrase;
        private readonly List<Regex> _highlightPhrases;

        private QueryMatcher(SearchQuery query, Func<Guid, IReadOnlySet<string>?> indexedTerms)
        {
            _query = query;
            _indexedTerms = indexedTerms;
            _terms = query.Terms.ToHashSet(StringComparer.Ordinal);
            _requiredPhrases = query.Phrases.Select(p => (TextHighlighter.BuildPhrasePattern(p), TextTokenizer.Tokenize(p))).ToList();
            _excludedPhrases = query.ExcludedPhrases.Select(p => (TextHighlighter.BuildPhrasePattern(p), TextTokenizer.Tokenize(p))).ToList();

            // Without quotes, a passage that contains the whole query word for word still deserves a boost.
            _wholeQueryPhrase = query.Phrases.Count == 0 && query.Terms.Count >= 2 ? TextHighlighter.BuildPhrasePattern(query.Text) : null;
            _highlightPhrases = _requiredPhrases.Select(p => p.Pattern).ToList();
            if (_wholeQueryPhrase is not null)
            {
                _highlightPhrases.Add(_wholeQueryPhrase);
            }
        }

        public bool HasPhrase => _requiredPhrases.Count > 0 || _wholeQueryPhrase is not null;

        public static QueryMatcher Create(SearchQuery query, Func<Guid, IReadOnlySet<string>?> indexedTerms) => new(query, indexedTerms);

        public bool Accepts(Candidate candidate)
        {
            var text = candidate.Chunk.Text;
            var chunkTerms = _indexedTerms(candidate.Chunk.Id) ?? TextTokenizer.Tokenize(text).ToHashSet(StringComparer.Ordinal);

            // A phrase pattern only matches whole words, so a phrase can only occur where all of its terms do: the
            // (cheap) term check runs first, and the regex only where it can succeed.
            if (_query.ExcludedTerms.Any(chunkTerms.Contains)
                || !_requiredPhrases.All(p => p.Terms.All(chunkTerms.Contains) && p.Pattern.IsMatch(text))
                || _excludedPhrases.Any(p => p.Terms.All(chunkTerms.Contains) && p.Pattern.IsMatch(text)))
            {
                return false;
            }

            candidate.MatchedTerms = _query.Terms.Where(chunkTerms.Contains).ToList();
            candidate.ExactPhrase = _requiredPhrases.Count > 0
                || (_wholeQueryPhrase is not null && candidate.MatchedTerms.Count == _query.Terms.Count && _wholeQueryPhrase.IsMatch(text));
            return true;
        }

        /// <summary>Where the query's words and phrases occur in a passage, for highlighting.</summary>
        public IReadOnlyList<TextRange> Highlight(string text) => TextHighlighter.FindMatches(text, _terms, _highlightPhrases);
    }

    private sealed class Candidate(DocumentChunk chunk)
    {
        public DocumentChunk Chunk { get; } = chunk;
        public float? KeywordScore { get; init; }
        public int? KeywordRank { get; set; }
        public bool IsSemanticMatch { get; set; }
        public float SemanticScore { get; set; }
        public int? SemanticRank { get; set; }
        public List<string> MatchedTerms { get; set; } = [];
        public bool ExactPhrase { get; set; }
        public float Relevance { get; set; }
    }
}
