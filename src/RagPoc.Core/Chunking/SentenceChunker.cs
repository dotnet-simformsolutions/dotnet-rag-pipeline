using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Options;

namespace RagPoc.Core.Chunking;

/// <summary>
/// Packs whole sentences into chunks until the size limit is reached, so a chunk never ends
/// mid-sentence. Overlap is applied by repeating the last sentence(s) of the previous chunk.
/// Sentences longer than the chunk size fall back to fixed-size windows.
/// </summary>
public sealed class SentenceChunker : ITextChunker
{
    public ChunkingStrategy Strategy => ChunkingStrategy.Sentence;

    public IReadOnlyList<TextChunk> Chunk(string text, ChunkingOptions options)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var spans = new List<TextSpan>();
        var window = new List<TextSpan>();

        foreach (var sentence in SentenceSplitter.Split(text))
        {
            if (sentence.Length > options.ChunkSize)
            {
                if (window.Count > 0)
                {
                    spans.Add(Cover(window));
                    window.Clear();
                }

                spans.AddRange(FixedWindowSplitter.Split(text, sentence, options.ChunkSize, options.ChunkOverlap));
                continue;
            }

            if (window.Count > 0 && sentence.End - window[0].Start > options.ChunkSize)
            {
                spans.Add(Cover(window));
                window = TakeOverlap(window, sentence, options);
            }

            window.Add(sentence);
        }

        if (window.Count > 0)
        {
            spans.Add(Cover(window));
        }

        return TextSpan.ToChunks(text, spans);
    }

    private static TextSpan Cover(List<TextSpan> sentences) => new(sentences[0].Start, sentences[^1].End);

    /// <summary>
    /// Carries the trailing sentences of the finished chunk into the next one, as long as they
    /// fit in the overlap budget and leave room for the next sentence.
    /// </summary>
    private static List<TextSpan> TakeOverlap(List<TextSpan> previous, TextSpan next, ChunkingOptions options)
    {
        var carried = new List<TextSpan>();
        var previousEnd = previous[^1].End;

        for (var i = previous.Count - 1; i >= 0; i--)
        {
            var candidate = previous[i];
            var fitsOverlap = previousEnd - candidate.Start <= options.ChunkOverlap;
            var fitsChunk = next.End - candidate.Start <= options.ChunkSize;
            if (!fitsOverlap || !fitsChunk)
            {
                break;
            }

            carried.Insert(0, candidate);
        }

        return carried;
    }
}
