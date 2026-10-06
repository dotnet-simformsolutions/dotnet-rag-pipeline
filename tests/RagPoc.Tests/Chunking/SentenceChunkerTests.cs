using RagPoc.Core.Chunking;
using RagPoc.Core.Options;

namespace RagPoc.Tests.Chunking;

public class SentenceChunkerTests
{
    private const string Text =
        "The first sentence is here. The second sentence follows it. A third one is a bit longer than the others. " +
        "Number four asks a question? Five exclaims! The sixth sentence closes the paragraph.";

    private readonly SentenceChunker _chunker = new();

    [Fact]
    public void Chunks_end_on_sentence_boundaries()
    {
        var chunks = _chunker.Chunk(Text, new ChunkingOptions { ChunkSize = 80, ChunkOverlap = 0 });

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.Matches(@"[.!?]$", c.Text));
    }

    [Fact]
    public void Chunks_respect_the_size_limit()
    {
        var chunks = _chunker.Chunk(Text, new ChunkingOptions { ChunkSize = 80, ChunkOverlap = 0 });

        Assert.All(chunks, c => Assert.True(c.Length <= 80, $"Chunk length {c.Length} exceeds 80."));
    }

    [Fact]
    public void Overlap_repeats_the_last_sentence_of_the_previous_chunk()
    {
        var chunks = _chunker.Chunk(Text, new ChunkingOptions { ChunkSize = 90, ChunkOverlap = 45 });

        Assert.True(chunks.Count > 1);
        for (var i = 1; i < chunks.Count; i++)
        {
            var previousLastSentence = chunks[i - 1].Text.Split(['.', '!', '?'], StringSplitOptions.RemoveEmptyEntries)[^1].Trim();
            if (previousLastSentence.Length <= 45)
            {
                Assert.Contains(previousLastSentence, chunks[i].Text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Very_long_sentences_fall_back_to_fixed_windows()
    {
        var longSentence = string.Join(' ', Enumerable.Repeat("lorem", 100)) + ".";

        var chunks = _chunker.Chunk(longSentence, new ChunkingOptions { ChunkSize = 100, ChunkOverlap = 10 });

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(c.Length <= 100));
    }

    [Fact]
    public void Line_breaks_separate_headings_from_body_text()
    {
        const string markdown = "# Leave Policy\nEmployees get 24 days.\n\n## Sick Leave\nTen days per year.";

        var chunks = _chunker.Chunk(markdown, new ChunkingOptions { ChunkSize = 50, ChunkOverlap = 0 });

        Assert.Equal("# Leave Policy\nEmployees get 24 days.", chunks[0].Text);
        Assert.All(chunks, c => Assert.Equal(c.Text, markdown[c.StartOffset..c.EndOffset]));
    }
}
