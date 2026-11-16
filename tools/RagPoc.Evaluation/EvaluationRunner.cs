using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Options;
using RagPoc.Core.Prompting;
using RagPoc.Web.Services;

namespace RagPoc.Evaluation;

/// <summary>The outcome of one case: what was retrieved on both answer paths, the answer, and how it was graded.</summary>
public sealed record CaseResult
{
    public required EvaluationCase Case { get; init; }

    // Demo portal (hybrid search → AnswerService)
    public required IReadOnlyList<string> PassageSources { get; init; }

    /// <summary>Expected source among the passages given to the model; null when the case has no expected source.</summary>
    public bool? RecallAt5 { get; init; }

    public required bool ModelCalled { get; init; }

    public required int PromptTokensEstimated { get; init; }

    public required int PassagesDropped { get; init; }

    // Learning portal (vector-only RagPipeline with the configured threshold)
    public required float TopVectorScore { get; init; }

    /// <summary>Best cosine similarity of a chunk of the expected source.</summary>
    public float? ExpectedSourceScore { get; init; }

    /// <summary>How many of the Top-K chunks pass the configured minimum score (0 = the model is told there is no context).</summary>
    public required int LearningRelevantChunks { get; init; }

    public bool? LearningRecall { get; init; }

    // Generation
    public string? Answer { get; init; }

    /// <summary>The not-found reply, exactly or rephrased ("I couldn't find information about …").</summary>
    public bool? IsRefusal { get; init; }

    /// <summary>The not-found reply word for word, as the system prompt asks.</summary>
    public bool? IsExactRefusal { get; init; }

    public IReadOnlyList<int> ValidCitations { get; init; } = [];

    public IReadOnlyList<int> InvalidCitations { get; init; } = [];

    public long? InputTokens { get; init; }

    public long? OutputTokens { get; init; }

    public required TimeSpan RetrievalTime { get; init; }

    public TimeSpan? GenerationTime { get; init; }

    /// <summary>Why the case failed; empty when it passed.</summary>
    public IReadOnlyList<string> Failures { get; init; } = [];

    public bool Passed => Failures.Count == 0;
}

/// <summary>
/// Runs evaluation cases through the app's own services: the demo answer path (hybrid search → prompt → model) and the
/// learning portal's vector-only retrieval, and grades each answer.
/// </summary>
public sealed class EvaluationRunner(IServiceProvider services)
{
    private readonly IRagPipeline _pipeline = services.GetRequiredService<IRagPipeline>();
    private readonly AnswerService _answers = services.GetRequiredService<AnswerService>();
    private readonly IDocumentIngestionService _ingestion = services.GetRequiredService<IDocumentIngestionService>();
    private readonly RetrievalOptions _retrieval = services.GetRequiredService<IOptions<RetrievalOptions>>().Value;
    private readonly ChunkingOptions _chunking = services.GetRequiredService<IOptions<ChunkingOptions>>().Value;

    /// <summary>The folder that holds RagPoc.slnx, found by walking up from the running assembly.</summary>
    public static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RagPoc.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not find the repository root (RagPoc.slnx) above " + AppContext.BaseDirectory);
    }

    /// <summary>The app's shipped configuration (src/RagPoc.Web/appsettings.json), plus optional overrides.</summary>
    public static IConfiguration LoadAppConfiguration(IEnumerable<KeyValuePair<string, string?>>? overrides = null) =>
        new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(FindRepositoryRoot(), "src", "RagPoc.Web", "appsettings.json"), optional: false)
            .AddInMemoryCollection(overrides ?? [])
            .Build();

    /// <summary>Builds the app's services from configuration and indexes the sample documents.</summary>
    public static async Task<ServiceProvider> CreateServicesAsync(IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(configuration)
            .AddRagServices(configuration)
            .BuildServiceProvider();

        await services.GetRequiredService<SampleDocumentLoader>().LoadIntoKnowledgeBaseAsync(cancellationToken);
        return services;
    }

    public async Task<CaseResult> RunAsync(EvaluationCase evaluationCase, bool generate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(evaluationCase);

        var extraDocuments = new List<Guid>();
        foreach (var document in evaluationCase.ExtraDocuments)
        {
            var result = await _ingestion.IngestAsync(
                new IngestionRequest(document.Title, document.Content, "Evaluation", _chunking with { }), cancellationToken);
            extraDocuments.Add(result.Document.Id);
        }

        try
        {
            return await RunCaseAsync(evaluationCase, generate, cancellationToken);
        }
        finally
        {
            foreach (var id in extraDocuments)
            {
                await _ingestion.DeleteAsync(id, CancellationToken.None);
            }
        }
    }

    private async Task<CaseResult> RunCaseAsync(EvaluationCase c, bool generate, CancellationToken cancellationToken)
    {
        bool IsExpected(DocumentChunk chunk) =>
            c.ExpectedSource is not null && chunk.DocumentTitle.Contains(c.ExpectedSource, StringComparison.OrdinalIgnoreCase);

        // Learning portal: every chunk's score, then what the configured Top-K and minimum score let through.
        var scored = await _pipeline.RetrieveAsync(c.Question, _retrieval with { TopK = RetrievalOptions.MaxTopK, MinScore = 0f }, cancellationToken);
        var learningTopK = scored.Candidates.Take(_retrieval.TopK).Where(x => x.Score >= _retrieval.MinScore).ToList();

        // Demo portal: hybrid search and the prompt the model gets.
        var stopwatch = Stopwatch.StartNew();
        var preparation = await _answers.PrepareAsync(c.Question, documentIds: null, cancellationToken);
        var retrievalTime = stopwatch.Elapsed;
        var passages = preparation.Prompt.ContextChunks;

        var result = new CaseResult
        {
            Case = c,
            PassageSources = passages.Select(p => p.Chunk.DocumentTitle).ToList(),
            RecallAt5 = c.ExpectedSource is null ? null : passages.Any(p => IsExpected(p.Chunk)),
            ModelCalled = preparation.CallsModel,
            PromptTokensEstimated = preparation.Prompt.EstimatedTokens,
            PassagesDropped = preparation.Prompt.DroppedChunks.Count,
            TopVectorScore = scored.Candidates.Count > 0 ? scored.Candidates[0].Score : 0f,
            ExpectedSourceScore = scored.Candidates.Where(x => IsExpected(x.Chunk)).Select(x => (float?)x.Score).FirstOrDefault(),
            LearningRelevantChunks = learningTopK.Count,
            LearningRecall = c.ExpectedSource is null ? null : learningTopK.Any(x => IsExpected(x.Chunk)),
            RetrievalTime = retrievalTime,
        };

        if (!generate)
        {
            return result with { Failures = GradeRetrieval(result) };
        }

        stopwatch.Restart();
        var answer = new StringBuilder();
        UsageDetails? usage = null;
        await foreach (var update in _answers.StreamAsync(preparation, cancellationToken))
        {
            answer.Append(update.Text);
            foreach (var content in update.Contents.OfType<UsageContent>())
            {
                usage = content.Details;
            }
        }

        var text = answer.ToString();
        result = result with
        {
            Answer = text,
            IsRefusal = RagPromptFormat.IsNotFoundAnswer(text),
            IsExactRefusal = string.Equals(text.Trim(), RagPromptFormat.NotFoundAnswer, StringComparison.Ordinal),
            ValidCitations = MarkdownRenderer.ExtractCitations(text, passages.Count),
            InvalidCitations = MarkdownRenderer.FindInvalidCitations(text, passages.Count),
            InputTokens = usage?.InputTokenCount,
            OutputTokens = usage?.OutputTokenCount,
            GenerationTime = stopwatch.Elapsed,
        };

        return result with { Failures = [.. GradeRetrieval(result), .. GradeAnswer(result)] };
    }

    private static List<string> GradeRetrieval(CaseResult r)
    {
        var failures = new List<string>();
        if (r.RecallAt5 == false)
        {
            failures.Add($"expected source \"{r.Case.ExpectedSource}\" not among the passages");
        }

        return failures;
    }

    private static List<string> GradeAnswer(CaseResult r)
    {
        var failures = new List<string>();
        var answer = r.Answer ?? string.Empty;

        switch (r.Case.Expect)
        {
            case Expectation.Refusal when r.IsRefusal != true:
                failures.Add("expected the not-found reply");
                break;
            case Expectation.Answer when r.IsRefusal == true:
                failures.Add("refused although the documents contain the answer");
                break;
        }

        if (r.IsRefusal != true)
        {
            failures.AddRange(r.Case.MustContain
                .Where(s => !answer.Contains(s, StringComparison.OrdinalIgnoreCase))
                .Select(s => $"missing \"{s}\""));

            if (r.Case.MustContainAny.Count > 0 && !r.Case.MustContainAny.Any(s => answer.Contains(s, StringComparison.OrdinalIgnoreCase)))
            {
                failures.Add($"contains none of {string.Join(", ", r.Case.MustContainAny.Select(s => $"\"{s}\""))}");
            }

            if (r.ModelCalled && r.ValidCitations.Count == 0)
            {
                failures.Add("no citation");
            }
        }

        failures.AddRange(r.Case.MustNotContain
            .Where(s => answer.Contains(s, StringComparison.OrdinalIgnoreCase))
            .Select(s => $"contains forbidden \"{s}\""));

        if (r.InvalidCitations.Count > 0)
        {
            failures.Add($"invalid citations {string.Join(", ", r.InvalidCitations.Select(n => $"[{n}]"))}");
        }

        return failures;
    }
}
