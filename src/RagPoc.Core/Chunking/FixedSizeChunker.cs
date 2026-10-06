using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Options;

namespace RagPoc.Core.Chunking;

/// <summary>
/// The simplest chunking strategy: equal-sized windows of characters with overlap.
/// Fast and predictable, but may split a sentence (and its meaning) across two chunks.
/// </summary>
public sealed class FixedSizeChunker : ITextChunker
{
    public ChunkingStrategy Strategy => ChunkingStrategy.FixedSize;

    public IReadOnlyList<TextChunk> Chunk(string text, ChunkingOptions options)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var spans = FixedWindowSplitter.Split(text, new TextSpan(0, text.Length), options.ChunkSize, options.ChunkOverlap);
        return TextSpan.ToChunks(text, spans);
    }
}
