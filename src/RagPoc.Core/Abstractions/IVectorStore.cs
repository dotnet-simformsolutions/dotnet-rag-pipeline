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

    Task UpsertAsync(IEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<VectorSearchHit>> SearchAsync(
        ReadOnlyMemory<float> queryEmbedding,
        int topK,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DocumentChunk>> GetByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task DeleteByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}
