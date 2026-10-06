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
    ReadOnlyMemory<float> Embedding);
