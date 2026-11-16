using RagPoc.Core.Models;

namespace RagPoc.Core.Abstractions;

/// <summary>
/// A full-text (inverted) index over chunk text, ranked with BM25. It is the "keyword" half of hybrid search:
/// vectors find passages with the same meaning, the keyword index finds passages with the exact words.
/// Production systems use Elasticsearch, OpenSearch, Azure AI Search or Postgres full-text search behind this interface.
/// </summary>
public interface IKeywordIndex
{
    int Count { get; }

    Task UpsertAsync(IEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken = default);

    /// <summary>Returns every chunk containing at least one of <paramref name="terms"/>, best BM25 score first.</summary>
    /// <param name="terms">Search terms, already normalised by <see cref="Text.TextTokenizer"/>.</param>
    Task<IReadOnlyList<KeywordSearchHit>> SearchAsync(IReadOnlyCollection<string> terms, int topK, CancellationToken cancellationToken = default);

    /// <summary>
    /// How informative each term is (inverse document frequency): rare words such as "shuttle" weigh far more
    /// than common ones such as "leave". Terms that occur nowhere get the highest weight.
    /// </summary>
    IReadOnlyDictionary<string, double> GetTermWeights(IReadOnlyCollection<string> terms);

    /// <summary>
    /// For a term that does not occur in any chunk, the closest indexed term by edit distance ("laptp" → "laptop").
    /// Returns null when the term is known or nothing is close enough.
    /// </summary>
    TermSuggestion? SuggestCorrection(string term);

    /// <summary>
    /// The distinct terms of an indexed chunk (as <see cref="Text.TextTokenizer"/> produces them), or null if the chunk is
    /// not indexed. Lets search check which query words a passage contains without tokenising its text again.
    /// </summary>
    IReadOnlySet<string>? GetTerms(Guid chunkId);

    Task DeleteByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}
