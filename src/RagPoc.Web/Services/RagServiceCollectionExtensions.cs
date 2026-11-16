using Microsoft.Extensions.Options;
using RagPoc.Core.DependencyInjection;
using RagPoc.Core.Options;
using RagPoc.Infrastructure.DependencyInjection;

namespace RagPoc.Web.Services;

public static class RagServiceCollectionExtensions
{
    /// <summary>
    /// Everything the app needs to index documents and answer questions, wired from configuration: the RAG pipeline,
    /// the configured AI providers, the document readers and the demo's answer service. Used by the web app and by the
    /// evaluation tool and integration tests, so they exercise exactly the app's configuration.
    /// </summary>
    public static IServiceCollection AddRagServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // RAG pipeline (provider-agnostic) + the AI providers selected in configuration + file readers for uploads.
        // The providers also set what depends on them: similarity thresholds (per embedding model) and the prompt token
        // budget (per chat model). They are registered first, so anything set explicitly in the "Rag" section overrides them.
        services.AddRagCore();
        services.AddRagAiProviders(configuration);
        services.AddRagDocumentReaders();

        // RAG defaults (overridable per request from the UI)
        services.Configure<ChunkingOptions>(configuration.GetSection(ChunkingOptions.SectionName));
        services.Configure<RetrievalOptions>(configuration.GetSection(RetrievalOptions.SectionName));
        services.Configure<SearchOptions>(configuration.GetSection(SearchOptions.SectionName));
        services.Configure<UsageLimitOptions>(configuration.GetSection(UsageLimitOptions.SectionName));
        services.Configure<LibraryLimitOptions>(configuration.GetSection(LibraryLimitOptions.SectionName));

        // The prompt budget must hold the instructions, the longest allowed question and a passage; checked at startup.
        services.AddSingleton<IValidateOptions<PromptOptions>, PromptBudgetValidator>();
        services.AddOptions<PromptOptions>().ValidateOnStart();

        // Links in AI answers stay clickable only for configured hosts, never for hosts a (possibly injected) document names.
        services.Configure<AnswerLinkOptions>(configuration.GetSection(AnswerLinkOptions.SectionName));
        services.AddSingleton(provider => new AnswerLinkPolicy(provider.GetRequiredService<IOptions<AnswerLinkOptions>>().Value.AllowedLinkHosts));

        services.AddSingleton<MarkdownRenderer>();
        services.AddSingleton<SampleDocumentLoader>();
        services.AddSingleton<DocumentUploadService>();
        services.AddSingleton<AnswerService>();

        return services;
    }
}
