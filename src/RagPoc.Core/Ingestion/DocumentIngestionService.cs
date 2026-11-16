using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Chunking;
using RagPoc.Core.Models;

namespace RagPoc.Core.Ingestion;

/// <summary>
/// The indexing pipeline: normalize → chunk → embed (in batches) → validate → store.
/// Chunks go to the vector store (for similarity search) and to the keyword index (for BM25 / hybrid search).
/// </summary>
public sealed partial class DocumentIngestionService(
    ITextChunkerFactory chunkerFactory,
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    IEmbeddingInputFormatter inputFormatter,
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
        var title = request.Title.Trim();

        var stopwatch = Stopwatch.StartNew();
        var textChunks = chunkerFactory.Resolve(request.Chunking.Strategy).Chunk(content, request.Chunking);
        var outline = SectionOutline.Parse(content);
        var sections = textChunks.Select(chunk => outline.PathAt(chunk.StartOffset, title)).ToList();
        var chunkingDuration = stopwatch.Elapsed;

        // Each chunk is embedded together with its headings, so a passage from the middle of a section is still found by
        // what the section is about. The stored chunk text stays as written.
        stopwatch.Restart();
        var embeddingInputs = textChunks.Select((chunk, i) => inputFormatter.FormatDocument(WithContext(sections[i], chunk.Text))).ToList();
        var embeddings = await EmbedAsync(embeddingInputs, cancellationToken);
        var embeddingDuration = stopwatch.Elapsed;

        var documentId = Guid.NewGuid();
        var chunks = textChunks
            .Select((chunk, i) => new DocumentChunk(
                Guid.NewGuid(), documentId, title, chunk.Index, chunk.Text, chunk.StartOffset, chunk.EndOffset, embeddings[i])
            {
                Section = sections[i],
            })
            .ToList();

        var contentHash = HashContent(content);
        var duplicates = documentStore.GetAll().Where(d => d.ContentHash == contentHash).ToList();

        // Register the document before its chunks become searchable, so a search running in between never returns
        // a chunk whose document is unknown. Deletion runs in the opposite order for the same reason.
        var document = new SourceDocument(
            documentId, title, content, request.Source, DateTimeOffset.UtcNow, chunks.Count, request.Chunking)
        {
            ContentHash = contentHash,
        };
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
        return new IngestionResult(document, chunks, chunkingDuration, embeddingDuration) { Duplicates = duplicates };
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

    /// <summary>
    /// The text that is embedded for a chunk: its heading path on the first line ("Parental Leave"), then the chunk.
    /// The document title is left out on purpose: measured on the evaluation set (docs/evaluation), adding it to every
    /// chunk made all chunks of a document look alike and separated answerable from unanswerable questions less well.
    /// </summary>
    internal static string WithContext(string? section, string text) => section is null ? text : $"{section}\n{text}";

    /// <summary>
    /// Embeds in batches and checks what the provider returned before anything is stored: one vector per input, none
    /// empty, all of one dimension. Without these checks, a provider returning fewer vectors would silently drop chunks,
    /// and a vector of another dimension would be accepted here and then make every later search fail.
    /// </summary>
    private async Task<List<ReadOnlyMemory<float>>> EmbedAsync(List<string> inputs, CancellationToken cancellationToken)
    {
        var vectors = new List<ReadOnlyMemory<float>>(inputs.Count);

        foreach (var batch in inputs.Chunk(EmbeddingBatchSize))
        {
            var embeddings = await embeddingGenerator.GenerateAsync(batch, cancellationToken: cancellationToken);
            if (embeddings.Count != batch.Length)
            {
                throw new InvalidOperationException(
                    $"The embedding provider returned {embeddings.Count} vectors for {batch.Length} inputs. Nothing was stored.");
            }

            foreach (var embedding in embeddings)
            {
                var dimensions = embedding.Vector.Length;
                if (dimensions == 0)
                {
                    throw new InvalidOperationException("The embedding provider returned an empty vector. Nothing was stored.");
                }

                if (vectors.Count > 0 && dimensions != vectors[0].Length)
                {
                    throw new InvalidOperationException(
                        $"The embedding provider returned vectors of different sizes ({vectors[0].Length} and {dimensions}). Nothing was stored.");
                }

                vectors.Add(embedding.Vector);
            }
        }

        return vectors;
    }

    private static string HashContent(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Ingested '{Title}': {ChunkCount} chunks (chunking {ChunkingMs:F1} ms, embedding {EmbeddingMs:F1} ms)")]
    private partial void LogIngested(string title, int chunkCount, double chunkingMs, double embeddingMs);
}
