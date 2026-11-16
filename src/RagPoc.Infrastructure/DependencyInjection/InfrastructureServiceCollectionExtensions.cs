using Anthropic;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OllamaSharp;
using OllamaSharp.Models;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Options;
using RagPoc.Core.Retrieval;
using RagPoc.Infrastructure.Chat;
using RagPoc.Infrastructure.Configuration;
using RagPoc.Infrastructure.Documents;
using RagPoc.Infrastructure.Embeddings;

namespace RagPoc.Infrastructure.DependencyInjection;

public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// The token estimate assumes about 4 characters per token, which holds for English prose. Other languages,
    /// numbers and code need more tokens per character, so a quarter of the space left for the prompt is kept free.
    /// </summary>
    internal const double PromptBudgetShare = 0.75;

    /// <summary>First wait before an embedding request is retried; doubled for every further attempt.</summary>
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Registers the <see cref="IEmbeddingGenerator{TInput,TEmbedding}"/> and <see cref="IChatClient"/>
    /// selected in the "AI" configuration section. RagPoc.Core only sees the abstractions, so
    /// switching providers is a configuration change, not a code change.
    /// Also sets what depends on the providers: the embedding input format (task prefixes), the similarity
    /// thresholds of the embedding model, and the prompt token budget of the chat model. Call it <em>before</em> binding
    /// the "Rag" configuration sections, so values set explicitly there override these defaults.
    /// </summary>
    public static IServiceCollection AddRagAiProviders(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(AiOptions.SectionName);
        var options = section.Get<AiOptions>() ?? new AiOptions();
        Validate(options);
        services.Configure<AiOptions>(section);

        var embeddings = services.AddEmbeddingGenerator(_ => CreateEmbeddingGenerator(options));
        if (options.EmbeddingProvider == EmbeddingProvider.Ollama && options.Ollama.EmbeddingRetries > 0)
        {
            embeddings.Use(inner => new RetryingEmbeddingGenerator(inner, options.Ollama.EmbeddingRetries, FirstRetryDelay));
        }

        embeddings.UseLogging();
        services.AddSingleton<IEmbeddingInputFormatter>(CreateInputFormatter(options));

        var chat = services.AddChatClient(_ => CreateChatClient(options));
        if (options.ChatProvider == ChatProvider.Ollama)
        {
            // OllamaSharp reads these from ChatOptions.AdditionalProperties and sends them to Ollama.
            chat.ConfigureOptions(chatOptions =>
            {
                if (options.Ollama.Think is { } think)
                {
                    (chatOptions.AdditionalProperties ??= new())["think"] = think;
                }

                chatOptions.AddOllamaOption(OllamaOption.NumCtx, options.Ollama.ContextWindow);
                chatOptions.AddOllamaOption(OllamaOption.NumPredict, options.Ollama.MaxOutputTokens);
            });
        }

        chat.UseLogging();

        IRelevanceThresholds thresholds = options.EmbeddingProvider == EmbeddingProvider.Ollama ? options.Ollama : options.Local;
        services.Configure<RetrievalOptions>(retrieval => retrieval.MinScore = thresholds.MinRetrievalScore);
        services.Configure<SearchOptions>(search => search.MinSemanticScore = thresholds.MinSemanticScore);
        services.Configure<PromptOptions>(prompt => prompt.MaxPromptTokens = MaxPromptTokens(options));

        services.AddSingleton(Describe(options));

        return services;
    }

    /// <summary>Registers the <see cref="IDocumentTextExtractor"/> that reads uploaded PDF, Word, HTML, CSV, Markdown and text files.</summary>
    public static IServiceCollection AddRagDocumentReaders(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentTextExtractor, DocumentTextExtractor>();
        return services;
    }

    /// <summary>
    /// Fails at startup on settings that can't work, instead of misbehaving later. In particular, the Ollama answer is
    /// generated inside the context window: a window no larger than the answer would leave a prompt budget of zero or
    /// less, and a budget of zero means "no limit", so Ollama would silently cut the prompt.
    /// </summary>
    internal static void Validate(AiOptions options)
    {
        var errors = new List<string>();
        if (options.EmbeddingProvider == EmbeddingProvider.Local && options.Local.Dimensions < 1)
        {
            errors.Add($"AI:Local:Dimensions must be positive (is {options.Local.Dimensions}).");
        }

        if (options.EmbeddingProvider == EmbeddingProvider.Ollama || options.ChatProvider == ChatProvider.Ollama)
        {
            if (options.Ollama.RequestTimeout <= TimeSpan.Zero)
            {
                errors.Add($"AI:Ollama:RequestTimeout must be positive (is {options.Ollama.RequestTimeout}).");
            }

            if (options.Ollama.EmbeddingRetries < 0)
            {
                errors.Add($"AI:Ollama:EmbeddingRetries must be zero or more (is {options.Ollama.EmbeddingRetries}).");
            }
        }

        if (options.ChatProvider == ChatProvider.Ollama)
        {
            if (options.Ollama.MaxOutputTokens < 1)
            {
                errors.Add($"AI:Ollama:MaxOutputTokens must be positive (is {options.Ollama.MaxOutputTokens}).");
            }

            if (options.Ollama.ContextWindow <= options.Ollama.MaxOutputTokens)
            {
                errors.Add(
                    $"AI:Ollama:ContextWindow ({options.Ollama.ContextWindow}) must be larger than AI:Ollama:MaxOutputTokens " +
                    $"({options.Ollama.MaxOutputTokens}): the answer is generated inside the context window, and the prompt gets " +
                    $"{PromptBudgetShare * 100:0}% of what is left.");
            }
        }

        if (options.ChatProvider == ChatProvider.Anthropic)
        {
            if (options.Anthropic.MaxOutputTokens < 1)
            {
                errors.Add($"AI:Anthropic:MaxOutputTokens must be positive (is {options.Anthropic.MaxOutputTokens}).");
            }

            if (options.Anthropic.MaxPromptTokens < 1)
            {
                errors.Add($"AI:Anthropic:MaxPromptTokens must be positive (is {options.Anthropic.MaxPromptTokens}).");
            }
        }

        if (errors.Count > 0)
        {
            throw new InvalidOperationException("Invalid AI configuration: " + string.Join(" ", errors));
        }
    }

    /// <summary>
    /// The prompt budget of the chat model. With Ollama the prompt and the answer share the context window, and a prompt
    /// that does not fit is cut without an error, so the budget is what is left after the answer, minus a safety margin.
    /// </summary>
    internal static int MaxPromptTokens(AiOptions options) =>
        options.ChatProvider switch
        {
            ChatProvider.Ollama => (int)((options.Ollama.ContextWindow - options.Ollama.MaxOutputTokens) * PromptBudgetShare),
            ChatProvider.Anthropic => options.Anthropic.MaxPromptTokens,
            _ => PromptOptions.DefaultMaxPromptTokens,
        };

    /// <summary>
    /// An HttpClient for Ollama with an explicit timeout. The client lives as long as the app (the AI clients are
    /// singletons), so connections are recycled periodically to pick up DNS changes.
    /// </summary>
    internal static HttpClient CreateOllamaHttpClient(OllamaOptions options, HttpMessageHandler? handler = null) =>
        new(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            BaseAddress = options.Endpoint,
            Timeout = options.RequestTimeout,
        };

    /// <summary>Task prefixes of embedding models trained with them (from their model cards), unless configured otherwise.</summary>
    internal static EmbeddingInputFormatter CreateInputFormatter(AiOptions options)
    {
        if (options.EmbeddingProvider != EmbeddingProvider.Ollama || !options.Ollama.UseTaskPrefixes)
        {
            return EmbeddingInputFormatter.None;
        }

        var (query, document) = options.Ollama.EmbeddingModel.StartsWith("nomic-embed-text", StringComparison.OrdinalIgnoreCase)
            ? ("search_query: ", "search_document: ")
            : (string.Empty, string.Empty);

        return new EmbeddingInputFormatter(options.Ollama.QueryPrefix ?? query, options.Ollama.DocumentPrefix ?? document);
    }

    private static IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiOptions options) =>
        options.EmbeddingProvider switch
        {
            EmbeddingProvider.Local => new LocalHashingEmbeddingGenerator(options.Local.Dimensions),
            EmbeddingProvider.Ollama => new OllamaApiClient(CreateOllamaHttpClient(options.Ollama), options.Ollama.EmbeddingModel),
            _ => throw new NotSupportedException($"Unknown embedding provider '{options.EmbeddingProvider}'."),
        };

    private static IChatClient CreateChatClient(AiOptions options) =>
        options.ChatProvider switch
        {
            ChatProvider.Offline => new OfflineExtractiveChatClient(),
            ChatProvider.Ollama => new OllamaApiClient(CreateOllamaHttpClient(options.Ollama), options.Ollama.ChatModel),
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
