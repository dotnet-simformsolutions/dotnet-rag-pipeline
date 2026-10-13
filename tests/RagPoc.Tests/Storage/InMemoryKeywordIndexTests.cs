using RagPoc.Core.Models;
using RagPoc.Core.Storage;
using RagPoc.Core.Text;

namespace RagPoc.Tests.Storage;

public class InMemoryKeywordIndexTests
{
    private static readonly Guid LeaveDoc = Guid.NewGuid();
    private static readonly Guid SecurityDoc = Guid.NewGuid();

    private static DocumentChunk Chunk(Guid documentId, int index, string text) =>
        new(Guid.NewGuid(), documentId, documentId == LeaveDoc ? "Leave" : "Security", index, text, 0, text.Length, new float[4]);

    private static async Task<InMemoryKeywordIndex> CreateIndexAsync()
    {
        var index = new InMemoryKeywordIndex();
        await index.UpsertAsync(
        [
            Chunk(LeaveDoc, 0, "Every employee receives 24 days of paid annual leave per year."),
            Chunk(LeaveDoc, 1, "Employees are entitled to 10 days of paid sick leave per year."),
            Chunk(LeaveDoc, 2, "Parental leave is 16 weeks for primary caregivers."),
            Chunk(SecurityDoc, 0, "If a laptop is lost or stolen, report it within 1 hour."),
            Chunk(SecurityDoc, 1, "Passwords must be at least 14 characters long."),
        ]);
        return index;
    }

    [Fact]
    public async Task Finds_every_chunk_containing_a_query_word_and_ranks_the_best_first()
    {
        var index = await CreateIndexAsync();

        var hits = await index.SearchAsync(TextTokenizer.Tokenize("annual leave"), topK: 10);

        Assert.Equal(3, hits.Count);
        Assert.Contains("annual leave", hits[0].Chunk.Text, StringComparison.Ordinal);
        Assert.Equal(["annual", "leav"], hits[0].MatchedTerms);
    }

    [Fact]
    public async Task Rare_words_weigh_more_than_common_ones()
    {
        var index = await CreateIndexAsync();

        // "leave" appears in three chunks, "sick" in one: the chunk with the rare word wins.
        var hits = await index.SearchAsync(TextTokenizer.Tokenize("sick leave"), topK: 10);

        Assert.Contains("sick", hits[0].Chunk.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_words_get_a_correction_from_the_vocabulary()
    {
        var index = await CreateIndexAsync();

        var suggestion = index.SuggestCorrection(TextTokenizer.Stem("parentel"));

        Assert.NotNull(suggestion);
        Assert.Equal("parental", suggestion.DisplayForm);
        Assert.Null(index.SuggestCorrection("laptop"));
        Assert.Null(index.SuggestCorrection("zebra"));
    }

    [Fact]
    public async Task Deleted_documents_disappear_from_results_and_vocabulary()
    {
        var index = await CreateIndexAsync();

        await index.DeleteByDocumentAsync(SecurityDoc);

        Assert.Empty(await index.SearchAsync(["laptop"], topK: 10));
        Assert.Null(index.SuggestCorrection("laptp"));
        Assert.Equal(3, index.Count);
    }
}
