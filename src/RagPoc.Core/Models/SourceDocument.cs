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
    ChunkingOptions Chunking)
{
    /// <summary>SHA-256 of the normalized content (hex), used to spot the same text uploaded under another name.</summary>
    public string ContentHash { get; init; } = string.Empty;
}
