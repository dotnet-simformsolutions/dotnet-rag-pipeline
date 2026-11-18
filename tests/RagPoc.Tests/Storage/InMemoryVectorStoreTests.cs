using RagPoc.Core.Models;
using RagPoc.Core.Storage;

namespace RagPoc.Tests.Storage;

public class InMemoryVectorStoreTests
{
    private static readonly Guid DocA = Guid.NewGuid();
    private static readonly Guid DocB = Guid.NewGuid();

    private static DocumentChunk Chunk(Guid documentId, int index, params float[] vector) =>
        new(Guid.NewGuid(), documentId, $"Doc {documentId}", index, $"chunk {index}", 0, 7, vector);

    /// <summary>Review finding RPOC-003: the bounded top-K selection returns exactly what a full sort would.</summary>
    [Fact]
    public async Task The_top_k_selection_matches_a_full_sort()
    {
        var random = new Random(7);
        var chunks = Enumerable.Range(0, 500)
            .Select(i => Chunk(i % 2 == 0 ? DocA : DocB, i, Enumerable.Range(0, 16).Select(_ => (float)random.NextDouble() - 0.5f).ToArray()))
            .ToList();
        var store = new InMemoryVectorStore();
        await store.UpsertAsync(chunks);
        var query = Enumerable.Range(0, 16).Select(_ => (float)random.NextDouble() - 0.5f).ToArray();

        var hits = await store.SearchAsync(query, topK: 25);
        var expected = chunks
            .Select(c => RagPoc.Core.Retrieval.VectorMath.CosineSimilarity(query, c.Embedding.Span))
            .OrderByDescending(score => score)
            .Take(25);

        Assert.Equal(expected, hits.Select(h => h.Score));

        // A huge top-K is safe (the heap is sized by the store, not by the request), and the document scope applies.
        var scoped = await store.SearchAsync(query, topK: int.MaxValue, documentIds: new HashSet<Guid> { DocA });
        Assert.Equal(250, scoped.Count);
        Assert.All(scoped, hit => Assert.Equal(DocA, hit.Chunk.DocumentId));
    }

    [Fact]
    public async Task Search_returns_the_top_k_most_similar_chunks_in_order()
    {
        var store = new InMemoryVectorStore();
        await store.UpsertAsync(
        [
            Chunk(DocA, 0, 1f, 0f),
            Chunk(DocA, 1, 0.7f, 0.7f),
            Chunk(DocB, 0, 0f, 1f),
        ]);

        var hits = await store.SearchAsync(new float[] { 1f, 0.1f }, topK: 2);

        Assert.Equal(2, hits.Count);
        Assert.Equal(0, hits[0].Chunk.Index);
        Assert.Equal(DocA, hits[0].Chunk.DocumentId);
        Assert.True(hits[0].Score > hits[1].Score);
    }

    [Fact]
    public async Task Deleting_a_document_removes_only_its_chunks()
    {
        var store = new InMemoryVectorStore();
        await store.UpsertAsync([Chunk(DocA, 0, 1f, 0f), Chunk(DocA, 1, 1f, 1f), Chunk(DocB, 0, 0f, 1f)]);

        await store.DeleteByDocumentAsync(DocA);

        Assert.Equal(1, store.Count);
        Assert.Empty(await store.GetByDocumentAsync(DocA));
        Assert.Single(await store.GetByDocumentAsync(DocB));
    }

    [Fact]
    public async Task Vectors_of_another_dimension_are_rejected_and_search_keeps_working()
    {
        var store = new InMemoryVectorStore();
        await store.UpsertAsync([Chunk(DocA, 0, 1f, 0f), Chunk(DocA, 1, 0f, 1f)]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpsertAsync([Chunk(DocB, 0, 1f, 0f, 0f)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpsertAsync([Chunk(DocB, 0)]));

        Assert.Equal(2, store.Count);
        Assert.Equal(2, (await store.SearchAsync(new float[] { 1f, 0f }, topK: 5)).Count);
    }

    [Fact]
    public async Task A_new_dimension_is_accepted_once_the_store_is_empty_again()
    {
        var store = new InMemoryVectorStore();
        await store.UpsertAsync([Chunk(DocA, 0, 1f, 0f)]);
        await store.DeleteByDocumentAsync(DocA);

        await store.UpsertAsync([Chunk(DocB, 0, 1f, 0f, 0f)]);

        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task The_document_filter_is_applied_before_the_top_k()
    {
        var store = new InMemoryVectorStore();
        await store.UpsertAsync([Chunk(DocA, 0, 1f, 0f), Chunk(DocA, 1, 0.9f, 0.1f), Chunk(DocB, 0, 0f, 1f)]);

        var hits = await store.SearchAsync(new float[] { 1f, 0f }, topK: 1, documentIds: new HashSet<Guid> { DocB });

        Assert.Equal(DocB, Assert.Single(hits).Chunk.DocumentId);
    }

    [Fact]
    public async Task Chunks_of_a_document_are_returned_in_index_order()
    {
        var store = new InMemoryVectorStore();
        await store.UpsertAsync([Chunk(DocA, 2, 1f), Chunk(DocA, 0, 1f), Chunk(DocA, 1, 1f)]);

        var chunks = await store.GetByDocumentAsync(DocA);

        Assert.Equal([0, 1, 2], chunks.Select(c => c.Index));
    }
}
