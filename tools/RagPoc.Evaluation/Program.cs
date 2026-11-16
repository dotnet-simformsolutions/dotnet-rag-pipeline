using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Options;
using RagPoc.Core.Retrieval;
using RagPoc.Evaluation;
using RagPoc.Infrastructure;

// Usage: dotnet run -c Release --project tools/RagPoc.Evaluation -- [--retrieval-only] [--label <name>] [--out <folder>] [--Section:Key=value ...]
//   --retrieval-only   score retrieval only; the chat model is not called (fast)
//   --label <name>     name for the result files
//   --out <folder>     where to write the result files (default: docs/evaluation in the repository)
//   --AI:...=value     any configuration override, e.g. --AI:Ollama:UseTaskPrefixes=false
var generate = !args.Contains("--retrieval-only");
var label = ArgumentAfter(args, "--label");
var outputDirectory = ArgumentAfter(args, "--out") is { } custom
    ? Path.GetFullPath(custom)
    : Path.Combine(EvaluationRunner.FindRepositoryRoot(), "docs", "evaluation");
var overrides = args
    .Where(a => a.StartsWith("--", StringComparison.Ordinal) && a.Contains('=', StringComparison.Ordinal))
    .Select(a => a[2..].Split('=', 2))
    .Select(parts => new KeyValuePair<string, string?>(parts[0], parts[1]))
    .ToList();

var configuration = EvaluationRunner.LoadAppConfiguration(overrides);
var cases = EvaluationCase.Load(Path.Combine(AppContext.BaseDirectory, "cases.json"));

Console.WriteLine("Indexing the sample documents…");
await using var services = await EvaluationRunner.CreateServicesAsync(configuration);

var providers = services.GetRequiredService<AiProviderInfo>();
var formatter = services.GetRequiredService<IEmbeddingInputFormatter>() as EmbeddingInputFormatter;
var retrieval = services.GetRequiredService<IOptions<RetrievalOptions>>().Value;
var settings = new RunSettings(
    label ?? $"{providers.EmbeddingProvider}-{providers.ChatProvider}{(generate ? string.Empty : "-retrieval")}".ToLowerInvariant(),
    DateTimeOffset.UtcNow,
    providers.EmbeddingProvider, providers.EmbeddingModel, providers.ChatProvider, providers.ChatModel,
    formatter?.QueryPrefix ?? string.Empty, formatter?.DocumentPrefix ?? string.Empty,
    retrieval.MinScore, retrieval.TopK,
    services.GetRequiredService<IOptions<SearchOptions>>().Value.MinSemanticScore,
    services.GetRequiredService<IOptions<PromptOptions>>().Value.MaxPromptTokens,
    generate);

var runner = new EvaluationRunner(services);
var results = new List<CaseResult>();
foreach (var evaluationCase in cases)
{
    Console.Write($"{evaluationCase.Id,-24}");
    var result = await runner.RunAsync(evaluationCase, generate);
    results.Add(result);
    Console.WriteLine(result.Passed ? "pass" : "FAIL: " + string.Join("; ", result.Failures));
}

var path = await EvaluationReport.WriteAsync(outputDirectory, settings, results);
Console.WriteLine();
Console.WriteLine(EvaluationReport.Summary(results, settings));
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Results written to {path}"));

static string? ArgumentAfter(string[] args, string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
