using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Chunking;
using RagPoc.Core.Ingestion;
using RagPoc.Core.Options;
using RagPoc.Core.Pipeline;
using RagPoc.Core.Prompting;
using RagPoc.Core.Retrieval;
using RagPoc.Core.Search;
using RagPoc.Core.Storage;
using RagPoc.Infrastructure.Chat;
using RagPoc.Infrastructure.Embeddings;
using RagPoc.Web.Services;
using Opts = Microsoft.Extensions.Options.Options;

namespace RagPoc.Tests;

/// <summary>
/// An in-memory RAG stack wired like the app (ingestion, hybrid search, pipeline, answer service), with the offline
/// providers unless others are given, so tests need no network.
/// </summary>
internal sealed class TestRag
{
    public TestRag(
        IEmbeddingGenerator<string, Embedding<float>>? embeddings = null,
        IChatClient? chat = null,
        SearchOptions? search = null,
        PromptOptions? prompt = null,
        IEmbeddingInputFormatter? inputFormatter = null,
        LibraryLimitOptions? library = null)
    {
        Embeddings = embeddings ?? new LocalHashingEmbeddingGenerator();
        Chat = chat ?? new OfflineExtractiveChatClient();
        var formatter = inputFormatter ?? EmbeddingInputFormatter.None;

        Ingestion = new DocumentIngestionService(
            new TextChunkerFactory([new FixedSizeChunker(), new SentenceChunker()]), Embeddings, formatter,
            Vectors, Keywords, Documents, NullLogger<DocumentIngestionService>.Instance, Opts.Create(library ?? new LibraryLimitOptions()));
        Search = new HybridSearchService(Embeddings, formatter, Vectors, Keywords, Opts.Create(search ?? new SearchOptions()));
        Pipeline = new RagPipeline(Embeddings, formatter, Vectors, new RagPromptBuilder(Opts.Create(prompt ?? new PromptOptions())), Chat);
        Answers = new AnswerService(Search, Pipeline, Opts.Create(new UsageLimitOptions()));
    }

    public IEmbeddingGenerator<string, Embedding<float>> Embeddings { get; }

    public IChatClient Chat { get; }

    public InMemoryVectorStore Vectors { get; } = new();

    public InMemoryKeywordIndex Keywords { get; } = new();

    public InMemoryDocumentStore Documents { get; } = new();

    public DocumentIngestionService Ingestion { get; }

    public HybridSearchService Search { get; }

    public RagPipeline Pipeline { get; }

    public AnswerService Answers { get; }

    /// <summary>Ingests the five Northwind Labs sample documents that the app loads at startup.</summary>
    public async Task LoadSamplesAsync(ChunkingOptions? chunking = null)
    {
        var loader = new SampleDocumentLoader(Ingestion, Documents, Opts.Create(chunking ?? new ChunkingOptions()));
        var added = await loader.LoadIntoKnowledgeBaseAsync();
        Assert.Equal(5, added);
    }
}
