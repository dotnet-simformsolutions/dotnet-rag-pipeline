using System.Collections.Frozen;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Text;

namespace RagPoc.Core.Storage;

/// <summary>
/// A thread-safe, in-memory inverted index ranked with Okapi BM25, the scoring function behind Lucene,
/// Elasticsearch and Azure AI Search:
/// <code>score(q, d) = Σ idf(t) · tf(t, d) · (k1 + 1) / (tf(t, d) + k1 · (1 − b + b · |d| / avgdl))</code>
/// Rare terms weigh more (idf), repeated terms help with diminishing returns (k1), and long chunks
/// are not favoured just for being long (b). Data is lost when the app restarts.
/// </summary>
public sealed class InMemoryKeywordIndex : IKeywordIndex
{
    private const double K1 = 1.2;
    private const double B = 0.75;

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, IndexedChunk> _chunks = [];
    private readonly Dictionary<string, HashSet<Guid>> _postings = new(StringComparer.Ordinal);

    /// <summary>For each term, how often each spelling occurred, so suggestions show a real word ("policies"), not a stem.</summary>
    private readonly Dictionary<string, Dictionary<string, int>> _spellings = new(StringComparer.Ordinal);

    private long _totalTerms;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _chunks.Count;
            }
        }
    }

    public Task UpsertAsync(IEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);

        lock (_gate)
        {
            foreach (var chunk in chunks)
            {
                RemoveChunk(chunk.Id);
                AddChunk(chunk);
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<KeywordSearchHit>> SearchAsync(
        IReadOnlyCollection<string> terms,
        int topK,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);

        lock (_gate)
        {
            if (_chunks.Count == 0 || terms.Count == 0)
            {
                return Task.FromResult<IReadOnlyList<KeywordSearchHit>>([]);
            }

            var averageLength = (double)_totalTerms / _chunks.Count;
            var scores = new Dictionary<Guid, (double Score, List<string> Matched)>();

            foreach (var term in terms.Distinct(StringComparer.Ordinal))
            {
                if (!_postings.TryGetValue(term, out var chunkIds))
                {
                    continue;
                }

                var idf = InverseDocumentFrequency(chunkIds.Count);
                foreach (var chunkId in chunkIds)
                {
                    var indexed = _chunks[chunkId];
                    var tf = indexed.TermFrequencies[term];
                    var norm = K1 * (1 - B + B * indexed.Length / averageLength);
                    var termScore = idf * tf * (K1 + 1) / (tf + norm);

                    if (scores.TryGetValue(chunkId, out var entry))
                    {
                        entry.Matched.Add(term);
                        scores[chunkId] = (entry.Score + termScore, entry.Matched);
                    }
                    else
                    {
                        scores[chunkId] = (termScore, [term]);
                    }
                }
            }

            IReadOnlyList<KeywordSearchHit> hits = scores
                .OrderByDescending(s => s.Value.Score)
                .ThenBy(s => _chunks[s.Key].Chunk.DocumentTitle, StringComparer.Ordinal)
                .ThenBy(s => _chunks[s.Key].Chunk.Index)
                .Take(topK)
                .Select(s => new KeywordSearchHit(_chunks[s.Key].Chunk, (float)s.Value.Score, s.Value.Matched))
                .ToList();

            return Task.FromResult(hits);
        }
    }

    public IReadOnlyDictionary<string, double> GetTermWeights(IReadOnlyCollection<string> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);

        lock (_gate)
        {
            return terms.Distinct(StringComparer.Ordinal).ToDictionary(
                term => term,
                term => InverseDocumentFrequency(_postings.TryGetValue(term, out var chunkIds) ? chunkIds.Count : 0),
                StringComparer.Ordinal);
        }
    }

    /// <summary>BM25's idf: ln(1 + (N − df + 0.5) / (df + 0.5)). Call while holding the lock.</summary>
    private double InverseDocumentFrequency(int documentFrequency) =>
        Math.Log(1 + (_chunks.Count - documentFrequency + 0.5) / (documentFrequency + 0.5));

    public TermSuggestion? SuggestCorrection(string term)
    {
        ArgumentNullException.ThrowIfNull(term);

        // Short words have too many close neighbours to guess safely, and numbers are never typos of words.
        if (term.Length < 5 || term.Any(char.IsDigit))
        {
            return null;
        }

        lock (_gate)
        {
            if (_postings.ContainsKey(term))
            {
                return null;
            }

            var maxDistance = term.Length >= 9 ? 2 : 1;
            TermSuggestion? best = null;
            var bestDistance = int.MaxValue;

            foreach (var (candidate, chunkIds) in _postings)
            {
                if (Math.Abs(candidate.Length - term.Length) > maxDistance || candidate.Any(char.IsDigit))
                {
                    continue;
                }

                var distance = EditDistance.Compute(term, candidate, maxDistance);
                if (distance > maxDistance)
                {
                    continue;
                }

                // Closest first; between equally close terms, the more common one is the likelier intent.
                if (distance < bestDistance || (distance == bestDistance && chunkIds.Count > best!.DocumentFrequency))
                {
                    bestDistance = distance;
                    best = new TermSuggestion(candidate, MostCommonSpelling(candidate), chunkIds.Count);
                }
            }

            return best;
        }
    }

    public IReadOnlySet<string>? GetTerms(Guid chunkId)
    {
        lock (_gate)
        {
            // The set is built once per chunk and never changed afterwards, so it is safe to hand out.
            return _chunks.TryGetValue(chunkId, out var indexed) ? indexed.Terms : null;
        }
    }

    public Task DeleteByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            foreach (var chunkId in _chunks.Values.Where(c => c.Chunk.DocumentId == documentId).Select(c => c.Chunk.Id).ToList())
            {
                RemoveChunk(chunkId);
            }
        }

        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _chunks.Clear();
            _postings.Clear();
            _spellings.Clear();
            _totalTerms = 0;
        }

        return Task.CompletedTask;
    }

    private void AddChunk(DocumentChunk chunk)
    {
        var tokens = TextTokenizer.TokenizeWithOffsets(chunk.Text);
        var frequencies = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var token in tokens)
        {
            frequencies[token.Term] = frequencies.GetValueOrDefault(token.Term) + 1;

            var spelling = chunk.Text.Substring(token.Start, token.Length).ToLowerInvariant();
            if (!_spellings.TryGetValue(token.Term, out var spellings))
            {
                _spellings[token.Term] = spellings = new Dictionary<string, int>(StringComparer.Ordinal);
            }

            spellings[spelling] = spellings.GetValueOrDefault(spelling) + 1;
        }

        foreach (var term in frequencies.Keys)
        {
            if (!_postings.TryGetValue(term, out var chunkIds))
            {
                _postings[term] = chunkIds = [];
            }

            chunkIds.Add(chunk.Id);
        }

        _chunks[chunk.Id] = new IndexedChunk(chunk, frequencies, tokens.Count, frequencies.Keys.ToFrozenSet(StringComparer.Ordinal));
        _totalTerms += tokens.Count;
    }

    private void RemoveChunk(Guid chunkId)
    {
        if (!_chunks.Remove(chunkId, out var indexed))
        {
            return;
        }

        _totalTerms -= indexed.Length;
        foreach (var term in indexed.TermFrequencies.Keys)
        {
            if (_postings.TryGetValue(term, out var chunkIds) && chunkIds.Remove(chunkId) && chunkIds.Count == 0)
            {
                _postings.Remove(term);
                _spellings.Remove(term);
            }
        }
    }

    private string MostCommonSpelling(string term) =>
        _spellings.TryGetValue(term, out var spellings) && spellings.Count > 0
            ? spellings.MaxBy(s => s.Value).Key
            : term;

    private sealed record IndexedChunk(DocumentChunk Chunk, Dictionary<string, int> TermFrequencies, int Length, FrozenSet<string> Terms);
}
