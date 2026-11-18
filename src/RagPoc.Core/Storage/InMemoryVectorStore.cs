using System.Collections.Concurrent;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Retrieval;

namespace RagPoc.Core.Storage;

/// <summary>
/// A thread-safe, in-memory vector store that performs exact (brute-force) nearest-neighbour
/// search: it scores the query against every stored chunk and keeps the top K.
/// All vectors must have the same dimension; a write that would mix dimensions is rejected, because the store could
/// then no longer answer any query. Data is lost when the app restarts.
/// </summary>
public sealed class InMemoryVectorStore : IVectorStore
{
    private readonly ConcurrentDictionary<Guid, DocumentChunk> _chunks = new();

    // Writes are serialised so two concurrent upserts can't each pass the dimension check with different sizes.
    private readonly Lock _writeGate = new();
    private int _dimensions;

    public int Count => _chunks.Count;

    public Task UpsertAsync(IEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var batch = chunks.ToList();
        if (batch.Count == 0)
        {
            return Task.CompletedTask;
        }

        lock (_writeGate)
        {
            var expected = _chunks.IsEmpty ? batch[0].Embedding.Length : _dimensions;
            foreach (var chunk in batch)
            {
                if (chunk.Embedding.Length == 0 || chunk.Embedding.Length != expected)
                {
                    throw new InvalidOperationException(
                        $"Embedding dimension mismatch: the store holds {expected}-dimension vectors, but a chunk of " +
                        $"'{chunk.DocumentTitle}' has {chunk.Embedding.Length}. Were documents embedded with a different model? " +
                        "Nothing from this batch was stored.");
                }
            }

            foreach (var chunk in batch)
            {
                _chunks[chunk.Id] = chunk;
            }

            _dimensions = expected;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<VectorSearchHit>> SearchAsync(
        ReadOnlyMemory<float> queryEmbedding,
        int topK,
        IReadOnlySet<Guid>? documentIds = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);

        var candidates = documentIds is { Count: > 0 }
            ? _chunks.Values.Where(chunk => documentIds.Contains(chunk.DocumentId))
            : _chunks.Values;

        // Keeps only the best K while scanning (a min-heap of size K) instead of sorting every chunk.
        var best = new PriorityQueue<VectorSearchHit, float>(Math.Min(topK, _chunks.Count) + 1);
        foreach (var chunk in candidates)
        {
            var score = VectorMath.CosineSimilarity(queryEmbedding.Span, chunk.Embedding.Span);
            if (best.Count < topK)
            {
                best.Enqueue(new VectorSearchHit(chunk, score), score);
            }
            else if (best.TryPeek(out _, out var lowest) && score > lowest)
            {
                best.DequeueEnqueue(new VectorSearchHit(chunk, score), score);
            }
        }

        var hits = new VectorSearchHit[best.Count];
        for (var i = hits.Length - 1; i >= 0; i--)
        {
            hits[i] = best.Dequeue();
        }

        return Task.FromResult<IReadOnlyList<VectorSearchHit>>(hits);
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
        lock (_writeGate)
        {
            foreach (var chunk in _chunks.Values.Where(c => c.DocumentId == documentId))
            {
                _chunks.TryRemove(chunk.Id, out _);
            }
        }

        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        lock (_writeGate)
        {
            _chunks.Clear();
        }

        return Task.CompletedTask;
    }
}
