using Anthropic;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OllamaSharp;
using RagPoc.Core.Abstractions;
using RagPoc.Infrastructure.Chat;
using RagPoc.Infrastructure.Configuration;
using RagPoc.Infrastructure.Documents;
using RagPoc.Infrastructure.Embeddings;

namespace RagPoc.Infrastructure.DependencyInjection;

public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="IEmbeddingGenerator{TInput,TEmbedding}"/> and <see cref="IChatClient"/>
    /// selected in the "AI" configuration section. RagPoc.Core only sees the abstractions, so
    /// switching providers is a configuration change, not a code change.
    /// </summary>
    public static IServiceCollection AddRagAiProviders(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(AiOptions.SectionName);
        var options = section.Get<AiOptions>() ?? new AiOptions();
        services.Configure<AiOptions>(section);

        services.AddEmbeddingGenerator(_ => CreateEmbeddingGenerator(options)).UseLogging();

        var chat = services.AddChatClient(_ => CreateChatClient(options));
        if (options.ChatProvider == ChatProvider.Ollama && options.Ollama.Think is { } think)
        {
            // OllamaSharp sends the "think" option to Ollama; it is read from ChatOptions.AdditionalProperties.
            chat.ConfigureOptions(chatOptions => (chatOptions.AdditionalProperties ??= new())["think"] = think);
        }

        chat.UseLogging();
        services.AddSingleton(Describe(options));

        return services;
    }

    /// <summary>Registers the <see cref="IDocumentTextExtractor"/> that reads uploaded PDF, Word, HTML, CSV, Markdown and text files.</summary>
    public static IServiceCollection AddRagDocumentReaders(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentTextExtractor, DocumentTextExtractor>();
        return services;
    }

    private static IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiOptions options) =>
        options.EmbeddingProvider switch
        {
            EmbeddingProvider.Local => new LocalHashingEmbeddingGenerator(options.Local.Dimensions),
            EmbeddingProvider.Ollama => new OllamaApiClient(options.Ollama.Endpoint, options.Ollama.EmbeddingModel),
            _ => throw new NotSupportedException($"Unknown embedding provider '{options.EmbeddingProvider}'."),
        };

    private static IChatClient CreateChatClient(AiOptions options) =>
        options.ChatProvider switch
        {
            ChatProvider.Offline => new OfflineExtractiveChatClient(),
            ChatProvider.Ollama => new OllamaApiClient(options.Ollama.Endpoint, options.Ollama.ChatModel),
            ChatProvider.Anthropic => CreateAnthropicChatClient(options.Anthropic),
            _ => throw new NotSupportedException($"Unknown chat provider '{options.ChatProvider}'."),
        };

    private static IChatClient CreateAnthropicChatClient(AnthropicOptions options)
    {
        // With no explicit key the SDK falls back to the ANTHROPIC_API_KEY environment variable.
        AnthropicClient client = string.IsNullOrWhiteSpace(options.ApiKey) ? new() : new() { ApiKey = options.ApiKey };
        return client.AsIChatClient(options.Model, options.MaxOutputTokens);
    }

    private static AiProviderInfo Describe(AiOptions options)
    {
        var (embeddingModel, embeddingDescription, isSemantic) = options.EmbeddingProvider switch
        {
            EmbeddingProvider.Ollama => (
                options.Ollama.EmbeddingModel,
                "Neural embedding model served locally by Ollama. Captures meaning, so \"vacation\" lands close to \"annual leave\".",
                true),
            _ => (
                $"{LocalHashingEmbeddingGenerator.ModelId} ({options.Local.Dimensions} dims)",
                "In-process feature-hashing embedder. Matches shared words, not meaning. Zero setup, ideal for learning.",
                false),
        };

        var (chatModel, chatDescription, isLlm) = options.ChatProvider switch
        {
            ChatProvider.Ollama => (
                options.Ollama.ChatModel,
                "Open-weight LLM running locally via Ollama.",
                true),
            ChatProvider.Anthropic => (
                options.Anthropic.Model,
                "Claude via the official Anthropic .NET SDK, consumed through the IChatClient abstraction.",
                true),
            _ => (
                OfflineExtractiveChatClient.ModelId,
                "Extractive demo responder: picks the best-matching context sentences. No LLM, no API key.",
                false),
        };

        return new AiProviderInfo(
            options.EmbeddingProvider.ToString(), embeddingModel, embeddingDescription, isSemantic,
            options.ChatProvider.ToString(), chatModel, chatDescription, isLlm);
    }
}
