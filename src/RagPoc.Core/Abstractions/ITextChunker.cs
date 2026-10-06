using RagPoc.Core.Models;
using RagPoc.Core.Options;

namespace RagPoc.Core.Abstractions;

/// <summary>Splits text into chunks small enough to embed and retrieve precisely.</summary>
public interface ITextChunker
{
    ChunkingStrategy Strategy { get; }

    IReadOnlyList<TextChunk> Chunk(string text, ChunkingOptions options);
}

/// <summary>Resolves the chunker for a given strategy.</summary>
public interface ITextChunkerFactory
{
    ITextChunker Resolve(ChunkingStrategy strategy);
}
