namespace RagPoc.Core.Models;

/// <summary>A chunk stored in the vector store, together with its embedding vector.</summary>
public sealed record DocumentChunk(
    Guid Id,
    Guid DocumentId,
    string DocumentTitle,
    int Index,
    string Text,
    int StartOffset,
    int EndOffset,
    ReadOnlyMemory<float> Embedding)
{
    /// <summary>
    /// The headings the chunk sits under, without the document title ("Parental Leave", or "Travel › Hotels"), or null.
    /// Embedded with the chunk and shown in the prompt, so a passage such as "This applies for up to 16 weeks." keeps its subject.
    /// </summary>
    public string? Section { get; init; }
}
