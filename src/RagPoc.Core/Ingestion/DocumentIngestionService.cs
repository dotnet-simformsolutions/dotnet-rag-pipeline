using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Chunking;
using RagPoc.Core.Models;

namespace RagPoc.Core.Ingestion;

/// <summary>
/// The indexing pipeline: normalize → chunk → embed (in batches) → store.
/// Chunks go to the vector store (for similarity search) and to the keyword index (for BM25 / hybrid search).
/// </summary>
public sealed partial class DocumentIngestionService(
    ITextChunkerFactory chunkerFactory,
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    IVectorStore vectorStore,
    IKeywordIndex keywordIndex,
    IDocumentStore documentStore,
    ILogger<DocumentIngestionService> logger) : IDocumentIngestionService
{
    /// <summary>Embedding APIs limit how many inputs one request may carry, so chunks are sent in batches.</summary>
    private const int EmbeddingBatchSize = 32;

    public async Task<IngestionResult> IngestAsync(IngestionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Content);

        var content = TextNormalizer.Normalize(request.Content);

        var stopwatch = Stopwatch.StartNew();
        var textChunks = chunkerFactory.Resolve(request.Chunking.Strategy).Chunk(content, request.Chunking);
        var chunkingDuration = stopwatch.Elapsed;

        stopwatch.Restart();
        var embeddings = await EmbedAsync(textChunks, cancellationToken);
        var embeddingDuration = stopwatch.Elapsed;

        var documentId = Guid.NewGuid();
        var title = request.Title.Trim();
        var chunks = textChunks
            .Zip(embeddings, (chunk, embedding) => new DocumentChunk(
                Guid.NewGuid(), documentId, title, chunk.Index, chunk.Text, chunk.StartOffset, chunk.EndOffset, embedding))
            .ToList();

        // Register the document before its chunks become searchable, so a search running in between never returns
        // a chunk whose document is unknown. Deletion runs in the opposite order for the same reason.
        var document = new SourceDocument(
            documentId, title, content, request.Source, DateTimeOffset.UtcNow, chunks.Count, request.Chunking);
        documentStore.Add(document);

        try
        {
            await vectorStore.UpsertAsync(chunks, cancellationToken);
            await keywordIndex.UpsertAsync(chunks, cancellationToken);
        }
        catch
        {
            await DeleteAsync(documentId, CancellationToken.None);
            throw;
        }

        LogIngested(title, chunks.Count, chunkingDuration.TotalMilliseconds, embeddingDuration.TotalMilliseconds);
        return new IngestionResult(document, chunks, chunkingDuration, embeddingDuration);
    }

    public async Task DeleteAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        await vectorStore.DeleteByDocumentAsync(documentId, cancellationToken);
        await keywordIndex.DeleteByDocumentAsync(documentId, cancellationToken);
        documentStore.Remove(documentId);
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await vectorStore.ClearAsync(cancellationToken);
        await keywordIndex.ClearAsync(cancellationToken);
        documentStore.Clear();
    }

    private async Task<List<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<TextChunk> chunks, CancellationToken cancellationToken)
    {
        var vectors = new List<ReadOnlyMemory<float>>(chunks.Count);

        foreach (var batch in chunks.Chunk(EmbeddingBatchSize))
        {
            var embeddings = await embeddingGenerator.GenerateAsync(
                batch.Select(c => c.Text), cancellationToken: cancellationToken);
            vectors.AddRange(embeddings.Select(e => e.Vector));
        }

        return vectors;
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Ingested '{Title}': {ChunkCount} chunks (chunking {ChunkingMs:F1} ms, embedding {EmbeddingMs:F1} ms)")]
    private partial void LogIngested(string title, int chunkCount, double chunkingMs, double embeddingMs);
}
