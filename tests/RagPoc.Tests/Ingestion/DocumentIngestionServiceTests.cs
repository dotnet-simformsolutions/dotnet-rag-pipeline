using RagPoc.Core.Chunking;
using RagPoc.Core.Ingestion;
using RagPoc.Core.Models;
using RagPoc.Core.Options;
using RagPoc.Core.Retrieval;

namespace RagPoc.Tests.Ingestion;

/// <summary>What the indexing pipeline stores, and what it refuses to store when the embedding provider misbehaves.</summary>
public class DocumentIngestionServiceTests
{
    private static readonly ChunkingOptions SmallChunks = new() { Strategy = ChunkingStrategy.Sentence, ChunkSize = 100, ChunkOverlap = 0 };

    private const string LeavePolicy =
        """
        # Leave Policy

        ## Annual Leave
        Every full-time employee receives 24 days of paid annual leave per calendar year.
        Up to 5 unused days may be carried over into the next year.

        ## Parental Leave
        Primary caregivers receive 16 weeks of fully paid leave.
        This may be split into up to two blocks within the first year.
        """;

    private static IngestionRequest Leave(string title = "Leave Policy") => new(title, LeavePolicy, "test", SmallChunks);

    /// <summary>Review finding RPOC-003: the library had no size limit. A document that would exceed it is refused before embedding.</summary>
    [Fact]
    public async Task A_document_that_would_exceed_the_passage_limit_is_refused_before_it_is_embedded()
    {
        var embeddings = new FakeEmbeddingGenerator();
        var rag = new TestRag(embeddings, library: new LibraryLimitOptions { MaxChunks = 3 });

        var error = await Assert.ThrowsAsync<KnowledgeBaseFullException>(() => rag.Ingestion.IngestAsync(Leave()));

        Assert.Contains("Rag:Limits:MaxChunks", error.Message, StringComparison.Ordinal);
        Assert.Empty(embeddings.Inputs);
        Assert.Empty(rag.Documents.GetAll());
        Assert.Equal(0, rag.Vectors.Count);
        Assert.Equal(0, rag.Keywords.Count);
    }

    [Fact]
    public async Task The_document_limit_does_not_count_the_version_being_replaced()
    {
        var rag = new TestRag(library: new LibraryLimitOptions { MaxDocuments = 1 });
        var first = await rag.Ingestion.IngestAsync(Leave("First"));

        var error = await Assert.ThrowsAsync<KnowledgeBaseFullException>(() => rag.Ingestion.IngestAsync(Leave("Second")));
        var replacement = await rag.Ingestion.IngestAsync(Leave("First, version 2") with { Replaces = [first.Document.Id] });

        Assert.Contains("Rag:Limits:MaxDocuments", error.Message, StringComparison.Ordinal);
        Assert.Equal(["First", "First, version 2"], rag.Documents.GetAll().Select(d => d.Title)); // the caller then deletes the old one
        Assert.NotEqual(first.Document.Id, replacement.Document.Id);
    }

    [Fact]
    public async Task Concurrent_ingestions_cannot_overfill_the_library()
    {
        var rag = new TestRag(library: new LibraryLimitOptions { MaxDocuments = 3 });

        var attempts = await Task.WhenAll(Enumerable.Range(0, 10).Select(async i =>
        {
            try
            {
                await Task.Run(() => rag.Ingestion.IngestAsync(Leave($"Copy {i}")));
                return true;
            }
            catch (KnowledgeBaseFullException)
            {
                return false;
            }
        }));

        Assert.Equal(3, attempts.Count(added => added));
        Assert.Equal(3, rag.Documents.GetAll().Count);
    }

    [Fact]
    public async Task A_provider_that_returns_too_few_vectors_fails_the_ingestion_and_nothing_is_stored()
    {
        var rag = new TestRag(new FakeEmbeddingGenerator { DropLastVector = true });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => rag.Ingestion.IngestAsync(Leave()));

        Assert.Contains("vectors for", error.Message, StringComparison.Ordinal);
        Assert.Empty(rag.Documents.GetAll());
        Assert.Equal(0, rag.Vectors.Count);
        Assert.Equal(0, rag.Keywords.Count);
    }

    [Fact]
    public async Task A_provider_that_returns_vectors_of_mixed_sizes_fails_the_ingestion()
    {
        var rag = new TestRag(new FakeEmbeddingGenerator { ResizeTo = 768, ResizeAfter = 1 });

        await Assert.ThrowsAsync<InvalidOperationException>(() => rag.Ingestion.IngestAsync(Leave()));

        Assert.Empty(rag.Documents.GetAll());
        Assert.Equal(0, rag.Vectors.Count);
    }

    [Fact]
    public async Task A_document_of_another_dimension_is_rejected_and_existing_search_keeps_working()
    {
        var embeddings = new FakeEmbeddingGenerator();
        var rag = new TestRag(embeddings);
        await rag.Ingestion.IngestAsync(Leave());
        var stored = rag.Vectors.Count;

        // The model behind the same name changes: every vector of the next document has 768 dimensions.
        embeddings.ResizeTo = 768;
        embeddings.ResizeAfter = embeddings.Inputs.Count;
        await Assert.ThrowsAsync<InvalidOperationException>(() => rag.Ingestion.IngestAsync(Leave("Leave Policy v2")));
        embeddings.ResizeTo = null;

        Assert.Single(rag.Documents.GetAll());
        Assert.Equal(stored, rag.Vectors.Count);
        var response = await rag.Search.SearchAsync(new SearchRequest("parental leave weeks"));
        Assert.NotEmpty(response.Hits);
    }

    [Fact]
    public async Task A_chunk_from_the_middle_of_a_section_knows_its_heading_and_is_embedded_with_it()
    {
        var embeddings = new FakeEmbeddingGenerator();
        var rag = new TestRag(embeddings);

        var result = await rag.Ingestion.IngestAsync(Leave());

        var blocks = result.Chunks.Single(c => c.Text.StartsWith("This may be split", StringComparison.Ordinal));
        Assert.Equal("Parental Leave", blocks.Section);
        Assert.StartsWith("This may be split", blocks.Text, StringComparison.Ordinal);
        Assert.Contains(embeddings.Inputs, input => input.StartsWith("Parental Leave\nThis may be split", StringComparison.Ordinal));
        Assert.Null(result.Chunks[0].Section); // "# Leave Policy" repeats the title
    }

    [Fact]
    public async Task The_document_prefix_is_embedded_but_the_stored_text_stays_as_written()
    {
        var embeddings = new FakeEmbeddingGenerator();
        var rag = new TestRag(embeddings, inputFormatter: new EmbeddingInputFormatter("search_query: ", "search_document: "));

        var result = await rag.Ingestion.IngestAsync(Leave());
        await rag.Search.SearchAsync(new SearchRequest("parental leave"));

        Assert.All(embeddings.Inputs.Take(result.Chunks.Count), input => Assert.StartsWith("search_document: ", input, StringComparison.Ordinal));
        Assert.Equal("search_query: parental leave", embeddings.Inputs[^1]);
        Assert.DoesNotContain(result.Chunks, c => c.Text.Contains("search_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_same_content_under_another_title_is_reported_as_a_duplicate()
    {
        var rag = new TestRag();
        var first = await rag.Ingestion.IngestAsync(Leave("a.md"));

        var second = await rag.Ingestion.IngestAsync(Leave("b.md"));

        Assert.Empty(first.Duplicates);
        Assert.Equal(first.Document.Id, Assert.Single(second.Duplicates).Id);
    }

    /// <summary>
    /// Review finding RPOC-015: a chunk whose first sentence is overlap carried over from the previous section is labelled
    /// with the section its own text belongs to.
    /// </summary>
    [Fact]
    public async Task A_chunk_is_labelled_by_its_own_text_not_by_the_overlap_it_repeats()
    {
        const string Text =
            "# Expense Policy\n## Training and Conferences\nConference fees are covered after approval by your manager and the finance team together. " +
            "Training budgets are reviewed every year in January.\n## Non-Reimbursable Expenses\n" +
            "Personal entertainment is never reimbursed. Traffic fines are the employee's own responsibility. " +
            "Upgrades to business class are not covered unless approved in advance.";
        var rag = new TestRag();

        var result = await rag.Ingestion.IngestAsync(new IngestionRequest("Expense Policy", Text, "test",
            new ChunkingOptions { Strategy = ChunkingStrategy.Sentence, ChunkSize = 200, ChunkOverlap = 80 }));

        var overlapping = result.Chunks.Where(c => c.Text.Contains("Training budgets", StringComparison.Ordinal)
                                                   && c.Text.Contains("Personal entertainment", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(overlapping); // the setting really carries the Training sentence over
        Assert.All(overlapping, c => Assert.Equal("Non-Reimbursable Expenses", c.Section));
    }

    [Theory]
    [InlineData("Intro", null)]
    [InlineData("Book", "Travel")]
    [InlineData("Up to $200", "Travel › Hotels")]
    [InlineData("Up to $60", "Meals")]
    public void The_section_outline_tracks_nested_headings(string passageStart, string? expected)
    {
        const string Text = "# Expense Policy\nIntro text here.\n## Travel\nBook flights early.\n### Hotels\nUp to $200.\n## Meals\nUp to $60 per day.";

        var section = SectionOutline.Parse(Text).PathAt(Text.IndexOf(passageStart, StringComparison.Ordinal), "Expense Policy");

        Assert.Equal(expected, section);
    }
}
