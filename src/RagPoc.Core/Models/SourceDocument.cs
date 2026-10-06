using RagPoc.Core.Options;

namespace RagPoc.Core.Models;

/// <summary>A document that has been ingested into the knowledge base.</summary>
public sealed record SourceDocument(
    Guid Id,
    string Title,
    string Content,
    string Source,
    DateTimeOffset IngestedAt,
    int ChunkCount,
    ChunkingOptions Chunking);
