using Microsoft.Extensions.Logging.Abstractions;
using RagPoc.Core.Chunking;
using RagPoc.Core.Ingestion;
using RagPoc.Core.Models;
using RagPoc.Core.Options;
using RagPoc.Core.Search;
using RagPoc.Core.Storage;
using RagPoc.Infrastructure.Embeddings;

namespace RagPoc.Tests.Search;

/// <summary>End-to-end tests of the demo portal's hybrid search, using the offline embedder (no network needed).</summary>
public class HybridSearchServiceTests
{
    private const string LeavePolicy =
        """
        # Leave Policy
        Every full-time employee receives 24 days of paid annual leave per calendar year.
        Up to 5 unused annual leave days may be carried over into the next year.
        Employees are entitled to 10 days of paid sick leave per year.
        Primary caregivers receive 16 weeks of fully paid parental leave.
        """;

    private const string TravelPolicy =
        """
        # Travel Policy
        Economy class is the standard for flights under 6 hours. For longer flights, premium economy may be booked.
        Hotel costs are reimbursed up to 200 dollars per night in major cities.
        """;

    private const string SecurityPolicy =
        """
        # IT Security
        Passwords must be at least 14 characters long. Use the company password manager.
        If a laptop is lost or stolen, report it to the IT service desk within 1 hour.
        """;

    private readonly InMemoryDocumentStore _documents;
    private readonly HybridSearchService _search;
    private readonly DocumentIngestionService _ingestion;

    public HybridSearchServiceTests()
    {
        var rag = new TestRag();
        _documents = rag.Documents;
        _ingestion = rag.Ingestion;
        _search = rag.Search;
    }

    private async Task IngestAsync()
    {
        // Small chunks: one sentence each, so assertions can name the exact passage.
        var chunking = new ChunkingOptions { Strategy = ChunkingStrategy.Sentence, ChunkSize = 110, ChunkOverlap = 0 };
        await _ingestion.IngestAsync(new IngestionRequest("Leave Policy", LeavePolicy, "test", chunking));
        await _ingestion.IngestAsync(new IngestionRequest("Travel Policy", TravelPolicy, "test", chunking));
        await _ingestion.IngestAsync(new IngestionRequest("IT Security", SecurityPolicy, "test", chunking));
    }

    [Fact]
    public async Task The_passage_with_every_query_word_ranks_first()
    {
        await IngestAsync();

        var response = await _search.SearchAsync(new SearchRequest("annual leave carried over"));

        Assert.Contains("carried over", response.Hits[0].Chunk.Text, StringComparison.Ordinal);
        Assert.Equal(response.Parsed.Terms.Count, response.Hits[0].MatchedTerms.Count);
        Assert.True(response.Hits[0].Relevance >= response.Hits[^1].Relevance);
    }

    [Fact]
    public async Task Rare_words_decide_the_ranking_over_a_common_word_repeated_many_times()
    {
        await IngestAsync();
        var chunking = new ChunkingOptions { Strategy = ChunkingStrategy.Sentence, ChunkSize = 400, ChunkOverlap = 0 };
        await _ingestion.IngestAsync(new IngestionRequest("Handbook",
            "The company shuttle bus departs from Gate 7 at 08:15 every weekday. The journey to the station takes twenty minutes.",
            "test", chunking));

        // "leave" is everywhere in the leave policy; "shuttle" and "bus" are only in the handbook.
        var response = await _search.SearchAsync(new SearchRequest("When does the shuttle bus leave?"));

        Assert.Equal("Handbook", response.Hits[0].Chunk.DocumentTitle);
    }

    [Fact]
    public async Task Quoted_phrases_are_required_word_for_word()
    {
        await IngestAsync();

        var response = await _search.SearchAsync(new SearchRequest("\"premium economy\""));

        var hit = Assert.Single(response.Hits);
        Assert.True(hit.ExactPhrase);
        Assert.Contains("premium economy", hit.Chunk.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Excluded_words_remove_passages()
    {
        await IngestAsync();

        var response = await _search.SearchAsync(new SearchRequest("paid leave -sick"));

        Assert.NotEmpty(response.Hits);
        Assert.DoesNotContain(response.Hits, h => h.Chunk.Text.Contains("sick", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Review finding RPOC-016: <c>-"phrase"</c> removes the passages that contain the phrase.</summary>
    [Fact]
    public async Task Excluded_phrases_remove_passages()
    {
        await IngestAsync();

        var response = await _search.SearchAsync(new SearchRequest("leave -\"sick leave\"") { Mode = SearchMode.Keyword });

        Assert.NotEmpty(response.Hits);
        Assert.DoesNotContain(response.Hits, h => h.Chunk.Text.Contains("sick leave", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(response.Hits, h => h.Chunk.Text.Contains("parental leave", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Review finding RPOC-010: "car" must not match "care", nor "exceed" miss "exceeds".</summary>
    [Fact]
    public async Task Word_families_match_and_look_alike_words_do_not()
    {
        var chunking = new ChunkingOptions { Strategy = ChunkingStrategy.Sentence, ChunkSize = 120, ChunkOverlap = 0 };
        await _ingestion.IngestAsync(new IngestionRequest("Benefits",
            "Health care is covered for every employee and their family. Dental care is included as well.", "test", chunking));
        await _ingestion.IngestAsync(new IngestionRequest("Company Car",
            "A company car is provided to field sales staff. Expenses that exceed the monthly limit need approval.", "test", chunking));

        var car = await _search.SearchAsync(new SearchRequest("car") { Mode = SearchMode.Keyword });
        var exceed = await _search.SearchAsync(new SearchRequest("exceeds") { Mode = SearchMode.Keyword });

        Assert.All(car.Hits, h => Assert.Equal("Company Car", h.Chunk.DocumentTitle));
        Assert.Contains(exceed.Hits, h => h.Chunk.Text.Contains("exceed the monthly limit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_misspelled_query_that_finds_nothing_is_corrected_and_the_original_is_reported()
    {
        await IngestAsync();

        var response = await _search.SearchAsync(new SearchRequest("parentel"));

        Assert.Equal("parentel", response.CorrectedFrom);
        Assert.Equal("parental", response.Parsed.Raw);
        Assert.Contains("parental", response.Hits[0].Chunk.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_query_that_already_finds_passages_is_not_rewritten_only_a_correction_is_suggested()
    {
        await IngestAsync();

        // "leave" matches as typed, so the unknown word is not silently replaced.
        var response = await _search.SearchAsync(new SearchRequest("parentel leave"));

        Assert.Null(response.CorrectedFrom);
        Assert.Equal("parentel leave", response.Parsed.Raw);
        Assert.Equal("parental leave", response.Suggestion);
        Assert.NotEmpty(response.Hits);
    }

    [Fact]
    public async Task A_rare_word_is_not_turned_into_a_frequent_one_when_the_query_has_results()
    {
        await IngestAsync();
        var chunking = new ChunkingOptions { Strategy = ChunkingStrategy.Sentence, ChunkSize = 200, ChunkOverlap = 0 };
        await _ingestion.IngestAsync(new IngestionRequest("Working Time",
            "Employees work their contracted hours. Overtime is paid at 150%.", "test", chunking));

        var response = await _search.SearchAsync(new SearchRequest("Are contractors paid overtime?"));

        Assert.Null(response.CorrectedFrom);
        Assert.Equal("Are contractors paid overtime?", response.Parsed.Raw);
        Assert.Equal("Are contracted paid overtime?", response.Suggestion);
    }

    [Fact]
    public async Task Without_auto_correct_the_correction_is_only_suggested()
    {
        await IngestAsync();

        var response = await _search.SearchAsync(new SearchRequest("parentel") { AutoCorrect = false });

        Assert.Null(response.CorrectedFrom);
        Assert.Empty(response.Hits);
        Assert.Equal("parental", response.Suggestion);
    }

    [Fact]
    public async Task Document_scoped_semantic_search_is_not_crowded_out_by_better_matches_elsewhere()
    {
        // 60 documents that match the query better than the target, more than the 50-vector candidate pool.
        var chunking = new ChunkingOptions { Strategy = ChunkingStrategy.Sentence, ChunkSize = 200, ChunkOverlap = 0 };
        for (var i = 0; i < 60; i++)
        {
            await _ingestion.IngestAsync(new IngestionRequest($"Distractor {i}",
                $"Annual leave allowance for team {i}: annual leave allowance details.", "test", chunking));
        }

        var target = await _ingestion.IngestAsync(new IngestionRequest("Target",
            "The leave allowance can be discussed with your manager at any time.", "test", chunking));

        var response = await _search.SearchAsync(new SearchRequest("annual leave allowance")
        {
            Mode = SearchMode.Semantic,
            DocumentIds = new HashSet<Guid> { target.Document.Id },
        });

        var hit = Assert.Single(response.Hits);
        Assert.Equal(target.Document.Id, hit.Chunk.DocumentId);
    }

    [Fact]
    public async Task Facets_count_results_per_document_and_the_filter_limits_results()
    {
        await IngestAsync();
        var security = _documents.GetAll().Single(d => d.Title == "IT Security");

        var all = await _search.SearchAsync(new SearchRequest("password laptop hotel"));
        var filtered = await _search.SearchAsync(new SearchRequest("password laptop hotel") { DocumentIds = new HashSet<Guid> { security.Id } });

        Assert.Contains(all.Facets, f => f.Title == "Travel Policy");
        Assert.Contains(all.Facets, f => f.Title == "IT Security");
        Assert.All(filtered.Hits, h => Assert.Equal(security.Id, h.Chunk.DocumentId));
        Assert.Equal(all.Facets.Count, filtered.Facets.Count);
    }

    [Fact]
    public async Task Unrelated_queries_return_nothing_instead_of_noise()
    {
        await IngestAsync();

        var response = await _search.SearchAsync(new SearchRequest("quarterly stock price"));

        Assert.Empty(response.Hits);
    }

    [Fact]
    public async Task Highlights_point_at_the_query_words_in_the_passage()
    {
        await IngestAsync();

        var hit = (await _search.SearchAsync(new SearchRequest("laptop stolen"))).Hits[0];

        var highlighted = hit.Highlights.Select(h => hit.Chunk.Text.Substring(h.Start, h.Length)).ToList();
        Assert.Contains("laptop", highlighted);
        Assert.Contains("stolen", highlighted);
    }

    [Theory]
    [InlineData(SearchMode.Keyword)]
    [InlineData(SearchMode.Semantic)]
    public async Task Single_signal_modes_still_find_the_obvious_passage(SearchMode mode)
    {
        await IngestAsync();

        var response = await _search.SearchAsync(new SearchRequest("hotel costs per night") { Mode = mode });

        Assert.Equal(mode, response.Mode);
        Assert.Contains("Hotel", response.Hits[0].Chunk.Text, StringComparison.Ordinal);
    }
}
