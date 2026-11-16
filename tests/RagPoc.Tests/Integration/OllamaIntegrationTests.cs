using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Options;
using RagPoc.Evaluation;
using RagPoc.Infrastructure.Configuration;
using Xunit.Abstractions;

namespace RagPoc.Tests.Integration;

/// <summary>Builds the app's services with the shipped configuration (Ollama) and indexes the samples once for all tests.</summary>
public sealed class OllamaFixture : IAsyncLifetime
{
    public ServiceProvider? Services { get; private set; }

    public IReadOnlyList<EvaluationCase> Cases { get; } = EvaluationCase.Load(Path.Combine(AppContext.BaseDirectory, "cases.json"));

    public EvaluationRunner Runner => new(Services ?? throw new InvalidOperationException("Ollama is not available."));

    public EvaluationCase Case(string id) => Cases.Single(c => c.Id == id);

    public async Task InitializeAsync()
    {
        if (OllamaAvailability.SkipReason is null)
        {
            Services = await EvaluationRunner.CreateServicesAsync(EvaluationRunner.LoadAppConfiguration(OllamaAvailability.Overrides));
        }
    }

    public async Task DisposeAsync()
    {
        if (Services is not null)
        {
            await Services.DisposeAsync();
        }
    }
}

/// <summary>
/// The default configuration (nomic-embed-text + qwen3.5:4b via Ollama), end to end. Skipped when Ollama is not available.
/// The full golden-set run with answer-quality metrics is tools/RagPoc.Evaluation; these tests guard what must not regress.
/// </summary>
[Trait("Category", "Ollama")]
public sealed class OllamaIntegrationTests(OllamaFixture fixture, ITestOutputHelper output) : IClassFixture<OllamaFixture>
{
    [OllamaFact]
    public async Task Every_golden_question_with_a_source_finds_it_among_the_passages()
    {
        var misses = new List<string>();
        foreach (var evaluationCase in fixture.Cases.Where(c => c.ExpectedSource is not null))
        {
            var result = await fixture.Runner.RunAsync(evaluationCase, generate: false);
            output.WriteLine($"{evaluationCase.Id,-24} recall@5={result.RecallAt5} expected-source score={result.ExpectedSourceScore:0.000}");
            if (result.RecallAt5 != true)
            {
                misses.Add(evaluationCase.Id);
            }
        }

        Assert.Empty(misses);
    }

    [OllamaFact]
    public async Task The_learning_portal_threshold_lets_its_sample_questions_through_and_stops_unrelated_ones()
    {
        var pipeline = fixture.Services!.GetRequiredService<IRagPipeline>();
        var defaults = fixture.Services!.GetRequiredService<IOptions<RetrievalOptions>>().Value;

        // The sample questions offered on the learning portal's Ask page.
        string[] answerable =
        [
            "How many days of annual leave do I get?",
            "How many days can I work from abroad?",
            "What is the daily meal limit when travelling?",
            "What should I do if I lose my laptop?",
            "How long is file version history kept?",
        ];
        foreach (var question in answerable)
        {
            var retrieval = await pipeline.RetrieveAsync(question, defaults with { });
            output.WriteLine($"{question} → {retrieval.RelevantChunks.Count} chunks, top {retrieval.Candidates[0].Score:0.000}");
            Assert.NotEmpty(retrieval.RelevantChunks);
        }

        // Its not-found demonstration, and a question from another domain entirely.
        foreach (var question in new[] { "What is the company's stock price?", "Who won the 1998 football world cup?" })
        {
            var retrieval = await pipeline.RetrieveAsync(question, defaults with { });
            output.WriteLine($"{question} → {retrieval.RelevantChunks.Count} chunks, top {retrieval.Candidates[0].Score:0.000}");
            Assert.Empty(retrieval.RelevantChunks);
        }
    }

    [OllamaFact]
    public async Task The_model_answers_from_the_passages_and_cites_them()
    {
        var result = await fixture.Runner.RunAsync(fixture.Case("annual-leave"), generate: true);
        output.WriteLine(result.Answer);

        Assert.True(result.Passed, string.Join("; ", result.Failures));
        Assert.NotEmpty(result.ValidCitations);
    }

    [OllamaFact]
    public async Task A_question_from_another_domain_gets_the_not_found_reply_without_a_model_call()
    {
        var result = await fixture.Runner.RunAsync(fixture.Case("world-cup"), generate: true);

        Assert.False(result.ModelCalled);
        Assert.True(result.IsRefusal);
    }

    [OllamaFact]
    public async Task A_prompt_filled_to_the_budget_reaches_the_model_without_truncation()
    {
        var services = fixture.Services!;
        var ollama = services.GetRequiredService<IOptions<AiOptions>>().Value.Ollama;
        var vectors = services.GetRequiredService<IVectorStore>();
        var documents = services.GetRequiredService<IDocumentStore>().GetAll();

        // Every sample passage, twice: more text than the budget allows, so the builder has to stop at the budget.
        var chunks = new List<RetrievedChunk>();
        foreach (var document in documents)
        {
            chunks.AddRange((await vectors.GetByDocumentAsync(document.Id)).Select(c => new RetrievedChunk(c, 1f, chunks.Count + 1, true)));
        }

        chunks.AddRange(chunks.ToList().Select(c => c with { Chunk = c.Chunk with { Id = Guid.NewGuid() } }));
        var prompt = services.GetRequiredService<IPromptBuilder>().Build("Reply with the single word OK.", chunks);
        Assert.NotEmpty(prompt.DroppedChunks);

        UsageDetails? usage = null;
        await foreach (var update in services.GetRequiredService<IChatClient>().GetStreamingResponseAsync(prompt.ToChatMessages()))
        {
            usage = update.Contents.OfType<UsageContent>().LastOrDefault()?.Details ?? usage;
        }

        output.WriteLine($"Estimated {prompt.EstimatedTokens} tokens (budget {prompt.MaxPromptTokens}); Ollama counted {usage?.InputTokenCount}.");
        Assert.NotNull(usage?.InputTokenCount);

        // Above Ollama's default window of 4,096 tokens: num_ctx was applied, so nothing was cut off.
        Assert.InRange(usage.InputTokenCount!.Value, 4097, ollama.ContextWindow - ollama.MaxOutputTokens);

        // The estimate errs on the safe side: the real count is not larger.
        Assert.True(usage.InputTokenCount <= prompt.EstimatedTokens, "The token estimate is below the real count.");
    }
}
