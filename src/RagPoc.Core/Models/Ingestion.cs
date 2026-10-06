using RagPoc.Core.Options;

namespace RagPoc.Core.Models;

/// <summary>A request to add a document to the knowledge base.</summary>
public sealed record IngestionRequest(string Title, string Content, string Source, ChunkingOptions Chunking);

/// <summary>The outcome of ingesting a document, including timings for each step.</summary>
public sealed record IngestionResult(
    SourceDocument Document,
    IReadOnlyList<DocumentChunk> Chunks,
    TimeSpan ChunkingDuration,
    TimeSpan EmbeddingDuration);
