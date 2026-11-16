using RagPoc.Core.Options;

namespace RagPoc.Core.Models;

/// <summary>A character range inside a text (used for highlighting).</summary>
public readonly record struct TextRange(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>A raw hit returned by the keyword index: a chunk, its BM25 score and the query terms it contains.</summary>
public sealed record KeywordSearchHit(DocumentChunk Chunk, float Score, IReadOnlyList<string> MatchedTerms);

/// <summary>A "did you mean" proposal for a query term that does not occur in the knowledge base.</summary>
/// <param name="Term">The indexed (stemmed) term.</param>
/// <param name="DisplayForm">The most common spelling of the term in the documents, for showing to people.</param>
/// <param name="DocumentFrequency">How many chunks contain the term.</param>
public sealed record TermSuggestion(string Term, string DisplayForm, int DocumentFrequency);

/// <summary>A search request from the demo portal.</summary>
public sealed record SearchRequest(string Query)
{
    public SearchMode Mode { get; init; } = SearchMode.Hybrid;

    /// <summary>How many results to return; falls back to <see cref="SearchOptions.TopK"/>.</summary>
    public int? TopK { get; init; }

    /// <summary>Only search these documents (null or empty = all documents).</summary>
    public IReadOnlySet<Guid>? DocumentIds { get; init; }

    /// <summary>
    /// Fix misspelled words automatically when the query as typed finds nothing. When it finds something, the
    /// correction is only offered as <see cref="SearchResponse.Suggestion"/>.
    /// </summary>
    public bool AutoCorrect { get; init; } = true;
}

/// <summary>One ranked search result, with every signal that put it there.</summary>
/// <param name="Chunk">The matching passage.</param>
/// <param name="Rank">1-based position in the result list.</param>
/// <param name="Relevance">0..1, the fused score relative to a perfect match (used for display and the cut-off).</param>
/// <param name="KeywordScore">BM25 score, or null when no query word occurs in the chunk.</param>
/// <param name="KeywordRank">Position in the BM25 ranking.</param>
/// <param name="SemanticScore">Cosine similarity between the query and chunk vectors.</param>
/// <param name="SemanticRank">Position in the vector ranking, or null if below <see cref="SearchOptions.MinSemanticScore"/>.</param>
/// <param name="MatchedTerms">Distinct query terms found in the chunk.</param>
/// <param name="ExactPhrase">The chunk contains a quoted phrase, or the whole query word for word.</param>
/// <param name="Highlights">Ranges in <see cref="DocumentChunk.Text"/> that match the query.</param>
public sealed record SearchHit(
    DocumentChunk Chunk,
    int Rank,
    float Relevance,
    float? KeywordScore,
    int? KeywordRank,
    float SemanticScore,
    int? SemanticRank,
    IReadOnlyList<string> MatchedTerms,
    bool ExactPhrase,
    IReadOnlyList<TextRange> Highlights);

/// <summary>How many results a document has (used to filter results by document).</summary>
public sealed record DocumentFacet(Guid DocumentId, string Title, int HitCount);

/// <summary>Everything the search engine did for a query.</summary>
/// <param name="Query">The query as typed.</param>
/// <param name="Parsed">The query that was actually run (after auto-correction).</param>
/// <param name="CorrectedFrom">
/// When the query as typed found nothing and the corrected query was run instead, the original text ("Search instead for …").
/// </param>
/// <param name="Suggestion">
/// A corrected query that was NOT applied, because the original found results or auto-correct was off ("Did you mean …").
/// </param>
/// <param name="Hits">Ranked results.</param>
/// <param name="Facets">Result counts per document, before the document filter is applied.</param>
/// <param name="TotalMatches">How many chunks matched before Top-K was applied.</param>
/// <param name="QueryEmbedding">The query vector (empty in keyword mode).</param>
public sealed record SearchResponse(
    string Query,
    SearchQuery Parsed,
    string? CorrectedFrom,
    string? Suggestion,
    SearchMode Mode,
    IReadOnlyList<SearchHit> Hits,
    IReadOnlyList<DocumentFacet> Facets,
    int TotalMatches,
    int ChunksSearched,
    ReadOnlyMemory<float> QueryEmbedding,
    TimeSpan Duration)
{
    public static SearchResponse Empty(string query, SearchMode mode) =>
        new(query, SearchQuery.Parse(query), null, null, mode, [], [], 0, 0, ReadOnlyMemory<float>.Empty, TimeSpan.Zero);
}
