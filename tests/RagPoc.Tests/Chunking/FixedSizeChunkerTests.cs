using RagPoc.Core.Chunking;
using RagPoc.Core.Options;

namespace RagPoc.Tests.Chunking;

public class FixedSizeChunkerTests
{
    private static readonly string Text = string.Join(' ', Enumerable.Range(1, 200).Select(i => $"word{i}"));

    private readonly FixedSizeChunker _chunker = new();

    [Fact]
    public void Chunks_never_exceed_the_configured_size()
    {
        var chunks = _chunker.Chunk(Text, new ChunkingOptions { ChunkSize = 100, ChunkOverlap = 20 });

        Assert.All(chunks, c => Assert.InRange(c.Length, 1, 100));
    }

    [Fact]
    public void Offsets_point_to_the_exact_chunk_text()
    {
        var chunks = _chunker.Chunk(Text, new ChunkingOptions { ChunkSize = 120, ChunkOverlap = 30 });

        Assert.All(chunks, c => Assert.Equal(c.Text, Text[c.StartOffset..c.EndOffset]));
    }

    [Fact]
    public void Words_are_never_cut_in_half()
    {
        var chunks = _chunker.Chunk(Text, new ChunkingOptions { ChunkSize = 90, ChunkOverlap = 25 });

        Assert.All(chunks, c => Assert.All(c.Text.Split(' '), word => Assert.Matches(@"^word\d+$", word)));
    }

    [Fact]
    public void Every_word_appears_in_at_least_one_chunk()
    {
        var chunks = _chunker.Chunk(Text, new ChunkingOptions { ChunkSize = 100, ChunkOverlap = 0 });
        var covered = chunks.SelectMany(c => c.Text.Split(' ')).ToHashSet();

        Assert.All(Text.Split(' '), word => Assert.Contains(word, covered));
    }

    [Fact]
    public void Consecutive_chunks_overlap_when_overlap_is_configured()
    {
        var chunks = _chunker.Chunk(Text, new ChunkingOptions { ChunkSize = 100, ChunkOverlap = 30 });

        for (var i = 1; i < chunks.Count; i++)
        {
            Assert.True(chunks[i].StartOffset < chunks[i - 1].EndOffset, $"Chunk {i} should start before chunk {i - 1} ends.");
        }
    }

    [Theory]
    [InlineData(10, 0)]
    [InlineData(100, 100)]
    [InlineData(100, -1)]
    public void Invalid_options_are_rejected(int size, int overlap) =>
        Assert.Throws<ArgumentException>(() => _chunker.Chunk(Text, new ChunkingOptions { ChunkSize = size, ChunkOverlap = overlap }));

    [Fact]
    public void Empty_text_produces_no_chunks() =>
        Assert.Empty(_chunker.Chunk(string.Empty, new ChunkingOptions()));
}
