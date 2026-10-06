using RagPoc.Core.Models;

namespace RagPoc.Core.Chunking;

/// <summary>A half-open range [Start, End) inside a source text.</summary>
internal readonly record struct TextSpan(int Start, int End)
{
    public int Length => End - Start;

    public static IReadOnlyList<TextChunk> ToChunks(string text, IEnumerable<TextSpan> spans) =>
        spans.Select((span, index) => new TextChunk(index, text[span.Start..span.End], span.Start, span.End))
             .ToList();
}
