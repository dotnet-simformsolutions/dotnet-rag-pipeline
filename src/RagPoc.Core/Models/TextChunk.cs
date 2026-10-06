namespace RagPoc.Core.Models;

/// <summary>
/// A piece of text produced by a chunker. Offsets point into the (normalized) source text,
/// which lets the UI show exactly where each chunk came from and how chunks overlap.
/// </summary>
/// <param name="Index">Zero-based position of the chunk within its document.</param>
/// <param name="Text">The chunk content.</param>
/// <param name="StartOffset">Inclusive start offset in the source text.</param>
/// <param name="EndOffset">Exclusive end offset in the source text.</param>
public sealed record TextChunk(int Index, string Text, int StartOffset, int EndOffset)
{
    public int Length => Text.Length;
}
