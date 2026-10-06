using System.Collections.Concurrent;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Retrieval;

namespace RagPoc.Core.Storage;

/// <summary>
/// A thread-safe, in-memory vector store that performs exact (brute-force) nearest-neighbour
/// search: it scores the query against every stored chunk and keeps the top K.
/// Data is lost when the app restarts.
/// </summary>
public sealed class InMemoryVectorStore : IVectorStore
{
    private readonly ConcurrentDictionary<Guid, DocumentChunk> _chunks = new();

    public int Count => _chunks.Count;

    public Task UpsertAsync(IEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);

        foreach (var chunk in chunks)
        {
            _chunks[chunk.Id] = chunk;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<VectorSearchHit>> SearchAsync(
        ReadOnlyMemory<float> queryEmbedding,
        int topK,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);

        IReadOnlyList<VectorSearchHit> hits = _chunks.Values
            .Select(chunk => new VectorSearchHit(chunk, VectorMath.CosineSimilarity(queryEmbedding.Span, chunk.Embedding.Span)))
            .OrderByDescending(hit => hit.Score)
            .Take(topK)
            .ToList();

        return Task.FromResult(hits);
    }

    public Task<IReadOnlyList<DocumentChunk>> GetByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DocumentChunk> chunks = _chunks.Values
            .Where(c => c.DocumentId == documentId)
            .OrderBy(c => c.Index)
            .ToList();

        return Task.FromResult(chunks);
    }

    public Task DeleteByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        foreach (var chunk in _chunks.Values.Where(c => c.DocumentId == documentId))
        {
            _chunks.TryRemove(chunk.Id, out _);
        }

        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        _chunks.Clear();
        return Task.CompletedTask;
    }
}
