using RagPoc.Core.Models;

namespace RagPoc.Core.Abstractions;

/// <summary>
/// Stores chunk embeddings and finds the chunks most similar to a query vector.
/// The POC uses an in-memory implementation; production systems swap in a vector database
/// (Qdrant, Azure AI Search, pgvector, ...) behind this same interface.
/// </summary>
public interface IVectorStore
{
    int Count { get; }

    /// <summary>Adds or replaces chunks. Every vector must be non-empty and of the same dimension as those already stored.</summary>
    Task UpsertAsync(IEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the <paramref name="topK"/> chunks most similar to the query. With <paramref name="documentIds"/>, only
    /// chunks of those documents are considered, and the filter is applied <em>before</em> the top K are taken, so a
    /// document-scoped search is never crowded out by better matches in other documents.
    /// </summary>
    Task<IReadOnlyList<VectorSearchHit>> SearchAsync(
        ReadOnlyMemory<float> queryEmbedding,
        int topK,
        IReadOnlySet<Guid>? documentIds = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DocumentChunk>> GetByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task DeleteByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}
