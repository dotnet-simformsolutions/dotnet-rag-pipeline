using Microsoft.Extensions.Logging.Abstractions;
using RagPoc.Core.Chunking;
using RagPoc.Core.Ingestion;
using RagPoc.Core.Models;
using RagPoc.Core.Options;
using RagPoc.Core.Pipeline;
using RagPoc.Core.Prompting;
using RagPoc.Core.Storage;
using RagPoc.Infrastructure.Chat;
using RagPoc.Infrastructure.Embeddings;

namespace RagPoc.Tests.Pipeline;

/// <summary>End-to-end tests of indexing + querying, using the offline providers (no network needed).</summary>
public class RagPipelineTests
{
    private const string LeavePolicy =
        """
        # Leave Policy
        Every full-time employee receives 24 days of paid annual leave per calendar year.
        Up to 5 unused annual leave days may be carried over into the next year.
        Employees are entitled to 10 days of paid sick leave per year.
        """;

    private const string SecurityPolicy =
        """
        # IT Security
        Passwords must be at least 14 characters long.
        If a laptop is lost or stolen, report it to the IT service desk within 1 hour.
        """;

    private readonly InMemoryVectorStore _vectorStore = new();
    private readonly InMemoryKeywordIndex _keywordIndex = new();
    private readonly InMemoryDocumentStore _documentStore = new();
    private readonly LocalHashingEmbeddingGenerator _embeddings = new();
    private readonly DocumentIngestionService _ingestion;
    private readonly RagPipeline _pipeline;

    public RagPipelineTests()
    {
        var chunkers = new TextChunkerFactory([new FixedSizeChunker(), new SentenceChunker()]);
        _ingestion = new DocumentIngestionService(
            chunkers, _embeddings, _vectorStore, _keywordIndex, _documentStore, NullLogger<DocumentIngestionService>.Instance);
        _pipeline = new RagPipeline(_embeddings, _vectorStore, new RagPromptBuilder(), new OfflineExtractiveChatClient());
    }

    private async Task IngestSamplesAsync()
    {
        var chunking = new ChunkingOptions { Strategy = ChunkingStrategy.Sentence, ChunkSize = 120, ChunkOverlap = 0 };
        await _ingestion.IngestAsync(new IngestionRequest("Leave Policy", LeavePolicy, "test", chunking));
        await _ingestion.IngestAsync(new IngestionRequest("IT Security", SecurityPolicy, "test", chunking));
    }

    [Fact]
    public async Task Ingestion_chunks_embeds_and_stores_documents()
    {
        await IngestSamplesAsync();

        Assert.Equal(2, _documentStore.GetAll().Count);
        Assert.True(_vectorStore.Count >= 4);
        Assert.Equal(_vectorStore.Count, _documentStore.GetAll().Sum(d => d.ChunkCount));
    }

    [Fact]
    public async Task Retrieval_ranks_the_relevant_document_first()
    {
        await IngestSamplesAsync();

        var result = await _pipeline.RetrieveAsync("What should I do if my laptop is stolen?", new RetrievalOptions { TopK = 3, MinScore = 0f });

        Assert.Equal("IT Security", result.Candidates[0].Chunk.DocumentTitle);
        Assert.Contains("laptop", result.Candidates[0].Chunk.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Chunks_below_the_minimum_score_are_not_sent_to_the_model()
    {
        await IngestSamplesAsync();

        var retrieval = await _pipeline.RetrieveAsync("annual leave days", new RetrievalOptions { TopK = 5, MinScore = 0.99f });
        var prompt = _pipeline.BuildPrompt("annual leave days", retrieval);

        Assert.NotEmpty(retrieval.Candidates);
        Assert.Empty(retrieval.RelevantChunks);
        Assert.Contains(RagPromptFormat.EmptyContextNotice, prompt.UserPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ask_returns_a_grounded_answer_with_citations()
    {
        await IngestSamplesAsync();

        RagAnswer answer = await _pipeline.AskAsync("How many days of annual leave does an employee receive?", new RetrievalOptions { TopK = 3, MinScore = 0.05f });

        Assert.Contains("24 days", answer.Answer, StringComparison.Ordinal);
        Assert.Matches(@"\[\d\]", answer.Answer);
        Assert.NotEmpty(answer.Prompt.ContextChunks);
    }

    [Fact]
    public async Task Deleting_a_document_removes_it_from_retrieval()
    {
        await IngestSamplesAsync();
        var security = _documentStore.GetAll().Single(d => d.Title == "IT Security");

        await _ingestion.DeleteAsync(security.Id);
        var result = await _pipeline.RetrieveAsync("laptop stolen", new RetrievalOptions { TopK = 10, MinScore = 0f });

        Assert.DoesNotContain(result.Candidates, c => c.Chunk.DocumentId == security.Id);
    }
}
