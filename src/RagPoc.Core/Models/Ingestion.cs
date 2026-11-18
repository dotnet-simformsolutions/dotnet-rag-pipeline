using RagPoc.Core.Options;

namespace RagPoc.Core.Models;

/// <summary>A request to add a document to the knowledge base.</summary>
public sealed record IngestionRequest(string Title, string Content, string Source, ChunkingOptions Chunking)
{
    /// <summary>
    /// Documents this one replaces (an earlier version of the same file). The caller deletes them after ingestion; they
    /// are not counted against the library limits, so a full library can still take a new version of a document.
    /// </summary>
    public IReadOnlyCollection<Guid> Replaces { get; init; } = [];
}

/// <summary>The outcome of ingesting a document, including timings for each step.</summary>
public sealed record IngestionResult(
    SourceDocument Document,
    IReadOnlyList<DocumentChunk> Chunks,
    TimeSpan ChunkingDuration,
    TimeSpan EmbeddingDuration)
{
    /// <summary>
    /// Documents that were already in the knowledge base with exactly the same content. Identical passages crowd the
    /// prompt (two slots, one passage's worth of information), so callers should warn about them.
    /// </summary>
    public IReadOnlyList<SourceDocument> Duplicates { get; init; } = [];
}
