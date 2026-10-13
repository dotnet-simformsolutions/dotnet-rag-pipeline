using Microsoft.Extensions.DependencyInjection;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Chunking;
using RagPoc.Core.Ingestion;
using RagPoc.Core.Pipeline;
using RagPoc.Core.Prompting;
using RagPoc.Core.Search;
using RagPoc.Core.Storage;

namespace RagPoc.Core.DependencyInjection;

public static class CoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers the provider-agnostic RAG services. An <c>IEmbeddingGenerator</c> and an
    /// <c>IChatClient</c> must be registered separately (see RagPoc.Infrastructure).
    /// </summary>
    public static IServiceCollection AddRagCore(this IServiceCollection services)
    {
        services.AddSingleton<ITextChunker, FixedSizeChunker>();
        services.AddSingleton<ITextChunker, SentenceChunker>();
        services.AddSingleton<ITextChunkerFactory, TextChunkerFactory>();

        // In-memory stores are singletons so the knowledge base is shared by every user/circuit.
        services.AddSingleton<IVectorStore, InMemoryVectorStore>();
        services.AddSingleton<IKeywordIndex, InMemoryKeywordIndex>();
        services.AddSingleton<IDocumentStore, InMemoryDocumentStore>();

        services.AddSingleton<IPromptBuilder, RagPromptBuilder>();
        services.AddSingleton<IDocumentIngestionService, DocumentIngestionService>();
        services.AddSingleton<IRagPipeline, RagPipeline>();
        services.AddSingleton<IHybridSearchService, HybridSearchService>();

        return services;
    }
}
