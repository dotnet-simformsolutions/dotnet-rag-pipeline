using RagPoc.Core.Abstractions;
using RagPoc.Core.Options;

namespace RagPoc.Core.Chunking;

/// <summary>Picks the registered <see cref="ITextChunker"/> for a strategy (Strategy pattern).</summary>
public sealed class TextChunkerFactory(IEnumerable<ITextChunker> chunkers) : ITextChunkerFactory
{
    private readonly Dictionary<ChunkingStrategy, ITextChunker> _chunkers = chunkers.ToDictionary(c => c.Strategy);

    public ITextChunker Resolve(ChunkingStrategy strategy) =>
        _chunkers.TryGetValue(strategy, out var chunker)
            ? chunker
            : throw new NotSupportedException($"No chunker is registered for strategy '{strategy}'.");
}
