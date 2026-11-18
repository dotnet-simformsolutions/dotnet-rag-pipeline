using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OllamaSharp;
using RagPoc.Core.Abstractions;
using RagPoc.Core.DependencyInjection;
using RagPoc.Core.Options;
using RagPoc.Infrastructure.Configuration;
using RagPoc.Infrastructure.DependencyInjection;
using RagPoc.Infrastructure.Embeddings;
using RagPoc.Web.Services;

namespace RagPoc.Tests.Infrastructure;

/// <summary>How the configured providers are wired: timeouts, retries, prompt budgets, task prefixes and thresholds.</summary>
public class AiProviderConfigurationTests
{
    /// <summary>A server that accepts the request and never answers.</summary>
    private sealed class StalledHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new UnreachableException();
        }
    }

    /// <summary>Fails the first <paramref name="failures"/> requests with the given status (null = connection refused).</summary>
    private sealed class FlakyEmbeddingGenerator(int failures, HttpStatusCode? status) : IEmbeddingGenerator<string, Embedding<float>>
    {
        private readonly LocalHashingEmbeddingGenerator _inner = new();

        public int Calls { get; private set; }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Calls <= failures
                ? throw new HttpRequestException("Ollama failed", null, status)
                : _inner.GenerateAsync(values, options, cancellationToken);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() => _inner.Dispose();
    }

    [Fact]
    public async Task A_stalled_Ollama_request_ends_after_the_configured_timeout()
    {
        var options = new OllamaOptions { RequestTimeout = TimeSpan.FromMilliseconds(300) };
        using var http = InfrastructureServiceCollectionExtensions.CreateOllamaHttpClient(options, new StalledHandler());
        IChatClient client = new OllamaApiClient(http, "qwen3.5:4b");
        var stopwatch = Stopwatch.StartNew();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetResponseAsync("Hello?"));

        Assert.IsType<TimeoutException>(error.InnerException);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Took {stopwatch.Elapsed}");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Transient_embedding_failures_are_retried(HttpStatusCode? status)
    {
        var inner = new FlakyEmbeddingGenerator(failures: 2, status);
        using var generator = new RetryingEmbeddingGenerator(inner, maxRetries: 2, TimeSpan.FromMilliseconds(1));

        var embeddings = await generator.GenerateAsync(["annual leave"]);

        Assert.Single(embeddings);
        Assert.Equal(3, inner.Calls);
    }

    [Fact]
    public async Task Permanent_failures_and_exhausted_retries_are_not_hidden()
    {
        var missingModel = new FlakyEmbeddingGenerator(failures: 1, HttpStatusCode.NotFound);
        using var once = new RetryingEmbeddingGenerator(missingModel, maxRetries: 2, TimeSpan.FromMilliseconds(1));
        var down = new FlakyEmbeddingGenerator(failures: 10, status: null);
        using var bounded = new RetryingEmbeddingGenerator(down, maxRetries: 2, TimeSpan.FromMilliseconds(1));

        await Assert.ThrowsAsync<HttpRequestException>(() => once.GenerateAsync(["x"]));
        await Assert.ThrowsAsync<HttpRequestException>(() => bounded.GenerateAsync(["x"]));

        Assert.Equal(1, missingModel.Calls);
        Assert.Equal(3, down.Calls);
    }

    [Fact]
    public void The_Ollama_prompt_budget_leaves_room_for_the_answer_and_a_safety_margin()
    {
        var ollama = new AiOptions { ChatProvider = ChatProvider.Ollama, Ollama = { ContextWindow = 8192, MaxOutputTokens = 1024 } };
        var anthropic = new AiOptions { ChatProvider = ChatProvider.Anthropic, Anthropic = { MaxPromptTokens = 16_000 } };

        Assert.Equal(5376, InfrastructureServiceCollectionExtensions.MaxPromptTokens(ollama));
        Assert.Equal(16_000, InfrastructureServiceCollectionExtensions.MaxPromptTokens(anthropic));
        Assert.Equal(PromptOptions.DefaultMaxPromptTokens, InfrastructureServiceCollectionExtensions.MaxPromptTokens(new AiOptions()));
    }

    [Theory]
    [InlineData("nomic-embed-text", true, "search_query: x", "search_document: x")]
    [InlineData("nomic-embed-text:latest", true, "search_query: x", "search_document: x")]
    [InlineData("nomic-embed-text", false, "x", "x")]
    [InlineData("mxbai-embed-large", true, "x", "x")]
    public void Nomic_embeddings_get_their_task_prefixes(string model, bool usePrefixes, string query, string document)
    {
        var options = new AiOptions { EmbeddingProvider = EmbeddingProvider.Ollama, Ollama = { EmbeddingModel = model, UseTaskPrefixes = usePrefixes } };

        var formatter = InfrastructureServiceCollectionExtensions.CreateInputFormatter(options);

        Assert.Equal(query, formatter.FormatQuery("x"));
        Assert.Equal(document, formatter.FormatDocument("x"));
    }

    [Fact]
    public void The_local_embedder_never_gets_prefixes()
    {
        var formatter = InfrastructureServiceCollectionExtensions.CreateInputFormatter(new AiOptions());

        Assert.Equal("x", formatter.FormatQuery("x"));
    }

    [Theory]
    [InlineData("Ollama", null, null, 0.61f, 0.62f)]
    [InlineData("Local", null, null, 0.10f, 0.15f)]
    [InlineData("Ollama", "0.3", "0.4", 0.3f, 0.4f)]
    public void Thresholds_come_from_the_embedding_provider_unless_the_Rag_section_sets_them(
        string embeddingProvider, string? minScore, string? minSemanticScore, float expectedMinScore, float expectedMinSemanticScore)
    {
        var settings = new Dictionary<string, string?>
        {
            ["AI:EmbeddingProvider"] = embeddingProvider,
            ["AI:Ollama:MinRetrievalScore"] = "0.61",
            ["AI:Ollama:MinSemanticScore"] = "0.62",
        };

        // Absent, not null: a key that is present without a value binds as 0.
        if (minScore is not null)
        {
            settings["Rag:Retrieval:MinScore"] = minScore;
        }

        if (minSemanticScore is not null)
        {
            settings["Rag:Search:MinSemanticScore"] = minSemanticScore;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        // Same order as Program.cs: providers first, then the "Rag" sections.
        var services = new ServiceCollection().AddRagCore().AddRagAiProviders(configuration);
        services.Configure<RetrievalOptions>(configuration.GetSection(RetrievalOptions.SectionName));
        services.Configure<SearchOptions>(configuration.GetSection(SearchOptions.SectionName));
        using var provider = services.BuildServiceProvider();

        Assert.Equal(expectedMinScore, provider.GetRequiredService<IOptions<RetrievalOptions>>().Value.MinScore);
        Assert.Equal(expectedMinSemanticScore, provider.GetRequiredService<IOptions<SearchOptions>>().Value.MinSemanticScore);
    }

    /// <summary>
    /// Review finding RPOC-002: a context window no larger than the answer left a prompt budget of zero or less, which
    /// meant "no limit", so Ollama silently cut the prompt. Such settings now stop the app at startup.
    /// </summary>
    [Theory]
    [InlineData("1024", "2048")]
    [InlineData("1024", "1024")]
    public void An_Ollama_context_window_no_larger_than_the_answer_stops_the_app_at_startup(string contextWindow, string maxOutputTokens)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:ChatProvider"] = "Ollama",
            ["AI:Ollama:ContextWindow"] = contextWindow,
            ["AI:Ollama:MaxOutputTokens"] = maxOutputTokens,
        }).Build();

        var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddRagCore().AddRagAiProviders(configuration));

        Assert.Contains("AI:Ollama:ContextWindow", error.Message, StringComparison.Ordinal);
        Assert.Contains("AI:Ollama:MaxOutputTokens", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Review finding RPOC-002: a positive budget that can't hold the instructions, the longest allowed question and a
    /// passage would turn every answer into "not found". The web app checks it at startup (ValidateOnStart); here the
    /// same validation runs on first use.
    /// </summary>
    [Fact]
    public void A_prompt_budget_too_small_for_a_question_and_a_passage_fails_validation()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:ChatProvider"] = "Ollama",
            ["AI:Ollama:ContextWindow"] = "1300", // 75% of (1300 − 1024) = 207 tokens
            ["AI:Ollama:MaxOutputTokens"] = "1024",
        }).Build();
        using var provider = new ServiceCollection().AddLogging().AddRagServices(configuration).BuildServiceProvider();

        var error = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<PromptOptions>>().Value);

        Assert.Contains("Rag:Limits:MaxQuestionLength", error.Message, StringComparison.Ordinal);
        Assert.Contains("207", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("8192", 5376)]
    [InlineData("2048", 768)]
    public void Usual_Ollama_context_windows_pass_the_budget_check(string contextWindow, int expectedBudget)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:ChatProvider"] = "Ollama",
            ["AI:Ollama:ContextWindow"] = contextWindow,
            ["AI:Ollama:MaxOutputTokens"] = "1024",
        }).Build();
        using var provider = new ServiceCollection().AddLogging().AddRagServices(configuration).BuildServiceProvider();

        Assert.Equal(expectedBudget, provider.GetRequiredService<IOptions<PromptOptions>>().Value.MaxPromptTokens);
    }

    [Fact]
    public void Retry_delays_grow_exponentially_with_jitter()
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var full = 500 * Math.Pow(2, attempt);
            var delays = Enumerable.Range(0, 50).Select(_ => RetryingEmbeddingGenerator.Backoff(TimeSpan.FromMilliseconds(500), attempt).TotalMilliseconds).ToList();

            Assert.All(delays, delay => Assert.InRange(delay, full / 2, full));
            Assert.True(delays.Distinct().Count() > 1, "The delays should vary (jitter).");
        }
    }

    [Fact]
    public void The_configured_providers_replace_the_default_input_formatter_and_set_the_prompt_budget()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:EmbeddingProvider"] = "Ollama",
            ["AI:ChatProvider"] = "Ollama",
        }).Build();

        using var provider = new ServiceCollection().AddLogging().AddRagCore().AddRagAiProviders(configuration).BuildServiceProvider();

        Assert.Equal("search_query: x", provider.GetRequiredService<IEmbeddingInputFormatter>().FormatQuery("x"));
        Assert.Equal(5376, provider.GetRequiredService<IOptions<PromptOptions>>().Value.MaxPromptTokens);
    }
}
