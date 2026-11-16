using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RagPoc.Evaluation;

/// <summary>The settings a run used, recorded with its results so runs can be compared.</summary>
public sealed record RunSettings(
    string Label,
    DateTimeOffset StartedAt,
    string EmbeddingProvider,
    string EmbeddingModel,
    string ChatProvider,
    string ChatModel,
    string QueryPrefix,
    string DocumentPrefix,
    float MinRetrievalScore,
    int RetrievalTopK,
    float MinSemanticScore,
    int MaxPromptTokens,
    bool Generated);

/// <summary>Writes the results of a run as a Markdown table (for people) and JSON (for comparing runs).</summary>
public static class EvaluationReport
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static async Task<string> WriteAsync(string directory, RunSettings settings, IReadOnlyList<CaseResult> results)
    {
        Directory.CreateDirectory(directory);
        var name = $"{settings.StartedAt:yyyy-MM-dd-HHmm}-{settings.Label}";
        var markdownPath = Path.Combine(directory, name + ".md");

        await File.WriteAllTextAsync(markdownPath, ToMarkdown(settings, results));
        await File.WriteAllTextAsync(
            Path.Combine(directory, name + ".json"),
            JsonSerializer.Serialize(new { settings, results }, EvaluationCase.JsonOptions));

        return markdownPath;
    }

    public static string Summary(IReadOnlyList<CaseResult> results, RunSettings settings)
    {
        var text = new StringBuilder();
        foreach (var (metric, value) in Metrics(results, settings))
        {
            text.Append(CultureInfo.InvariantCulture, $"{metric,-58} {value}\n");
        }

        return text.ToString();
    }

    private static List<(string Metric, string Value)> Metrics(IReadOnlyList<CaseResult> results, RunSettings settings)
    {
        var inScope = results.Where(r => r.Case.ExpectedSource is not null).ToList();
        var outOfScope = results.Where(r => r.Case.Expect == Expectation.Refusal).ToList();
        var metrics = new List<(string, string)>
        {
            ("Demo recall@5 (expected source among the passages)", Ratio(inScope.Count(r => r.RecallAt5 == true), inScope.Count)),
            ("Demo: out-of-scope questions with no model call", Ratio(outOfScope.Count(r => !r.ModelCalled), outOfScope.Count)),
            ($"Learning: expected source passes Top-{settings.RetrievalTopK} and min score {settings.MinRetrievalScore.ToString("0.00", Invariant)}",
                Ratio(inScope.Count(r => r.LearningRecall == true), inScope.Count)),
            ("Learning: out-of-scope questions with zero relevant chunks", Ratio(outOfScope.Count(r => r.LearningRelevantChunks == 0), outOfScope.Count)),
        };

        var inScopeScores = inScope.Where(r => r.ExpectedSourceScore is not null).Select(r => r.ExpectedSourceScore!.Value).ToList();
        var outOfScopeScores = outOfScope.Select(r => r.TopVectorScore).ToList();
        var lowestInScope = inScopeScores.DefaultIfEmpty().Min();
        var highestOutOfScope = outOfScopeScores.DefaultIfEmpty().Max();

        // Threshold-free: how often the expected source of an answerable question outscores the best match of an
        // unanswerable one. 100% means some threshold separates them perfectly.
        var pairs = inScopeScores.SelectMany(i => outOfScopeScores, (i, o) => i > o).ToList();
        metrics.Add(("Separation: in-scope source scores above out-of-scope top scores", Ratio(pairs.Count(p => p), pairs.Count)));
        metrics.Add(("Mean score: in-scope expected source / out-of-scope top",
            $"{inScopeScores.DefaultIfEmpty().Average():0.000} / {outOfScopeScores.DefaultIfEmpty().Average():0.000}".ToString(Invariant)));
        metrics.Add(("Lowest best score of an expected source (in scope)", lowestInScope.ToString("0.000", Invariant)));
        metrics.Add(("Highest top score of an out-of-scope question", highestOutOfScope.ToString("0.000", Invariant)));
        metrics.Add(("Suggested min score (midpoint, if they separate)", lowestInScope > highestOutOfScope
            ? ((lowestInScope + highestOutOfScope) / 2).ToString("0.00", Invariant)
            : "they overlap: no threshold separates them"));

        if (settings.Generated)
        {
            var answered = results.Where(r => r.Answer is not null).ToList();
            var refusalCases = results.Where(r => r.Case.Expect != Expectation.Either).ToList();
            var withAnswer = answered.Where(r => r.IsRefusal != true && r.ModelCalled).ToList();
            var latencies = answered.Select(r => (r.RetrievalTime + (r.GenerationTime ?? TimeSpan.Zero)).TotalSeconds).Order().ToList();

            var refusals = answered.Where(r => r.IsRefusal == true).ToList();
            metrics.Add(("Refusal accuracy (refuses exactly when it should)", Ratio(
                refusalCases.Count(r => (r.IsRefusal == true) == (r.Case.Expect == Expectation.Refusal)), refusalCases.Count)));
            metrics.Add(("Not-found replies worded exactly as instructed", Ratio(refusals.Count(r => r.IsExactRefusal == true), refusals.Count)));
            metrics.Add(("Citation validity (answers citing only given passages, at least one)", Ratio(
                withAnswer.Count(r => r.InvalidCitations.Count == 0 && r.ValidCitations.Count > 0), withAnswer.Count)));
            metrics.Add(("Cases passing every automatic check", Ratio(results.Count(r => r.Passed), results.Count)));
            metrics.Add(("Latency p50 / p95 (retrieval + generation)", $"{Percentile(latencies, 0.5):0.0} s / {Percentile(latencies, 0.95):0.0} s"));
            metrics.Add(("Tokens per answer with a model call: prompt / completion (mean)",
                $"{Mean(answered.Where(r => r.ModelCalled).Select(r => r.InputTokens))} / {Mean(answered.Where(r => r.ModelCalled).Select(r => r.OutputTokens))}"));
        }
        else
        {
            metrics.Add(("Cases passing the retrieval checks", Ratio(results.Count(r => r.Passed), results.Count)));
        }

        return metrics;
    }

    private static string ToMarkdown(RunSettings s, IReadOnlyList<CaseResult> results)
    {
        var md = new StringBuilder();
        md.Append(Invariant, $"# Evaluation run: {s.Label}\n\n");
        md.Append(Invariant, $"Run {s.StartedAt:yyyy-MM-dd HH:mm} UTC over the bundled Northwind Labs samples with `tools/RagPoc.Evaluation/cases.json`.\n\n");
        md.Append("| Setting | Value |\n|---|---|\n");
        md.Append(Invariant, $"| Embeddings | {s.EmbeddingProvider} · `{s.EmbeddingModel}` |\n");
        md.Append(Invariant, $"| Task prefixes (query / document) | `{Show(s.QueryPrefix)}` / `{Show(s.DocumentPrefix)}` |\n");
        md.Append(Invariant, $"| Chat model | {(s.Generated ? $"{s.ChatProvider} · `{s.ChatModel}`" : "not called (retrieval only)")} |\n");
        md.Append(Invariant, $"| Learning portal: Top-K / min score | {s.RetrievalTopK} / {s.MinRetrievalScore:0.00} |\n");
        md.Append(Invariant, $"| Demo search: min semantic score | {s.MinSemanticScore:0.00} |\n");
        md.Append(Invariant, $"| Prompt budget | {s.MaxPromptTokens:N0} tokens |\n\n");

        md.Append("## Summary\n\n| Metric | Result |\n|---|---|\n");
        foreach (var (metric, value) in Metrics(results, s))
        {
            md.Append(Invariant, $"| {metric} | {value} |\n");
        }

        md.Append("\n## Cases\n\n");
        md.Append("Scores are cosine similarities from the learning portal's vector search. *Faithful* is for a person to fill in after reading the answers below.\n\n");
        md.Append("| Case | Type | Expected | Recall@5 | Model called | Top score | Expected source score | Learning chunks | Answer check | Citations | Time | Faithful |\n");
        md.Append("|---|---|---|---|---|---|---|---|---|---|---|---|\n");
        foreach (var r in results)
        {
            var citations = r.Answer is null ? "–" : r.InvalidCitations.Count > 0
                ? $"invalid {string.Join(' ', r.InvalidCitations.Select(n => $"[{n}]"))}"
                : string.Join(' ', r.ValidCitations.Select(n => $"[{n}]"));
            var time = (r.RetrievalTime + (r.GenerationTime ?? TimeSpan.Zero)).TotalSeconds;
            md.Append(Invariant,
                $"| {r.Case.Id} | {r.Case.Type} | {r.Case.Expect.ToString().ToLowerInvariant()} | {YesNo(r.RecallAt5)} | {YesNo(r.ModelCalled)} | " +
                $"{r.TopVectorScore:0.000} | {(r.ExpectedSourceScore is { } e ? e.ToString("0.000", Invariant) : "–")} | {r.LearningRelevantChunks} | " +
                $"{(r.Passed ? "pass" : "FAIL: " + string.Join("; ", r.Failures))} | {(citations.Length == 0 ? "none" : citations)} | {time:0.0} s | |\n");
        }

        if (s.Generated)
        {
            md.Append("\n## Answers\n");
            foreach (var r in results)
            {
                md.Append(Invariant, $"\n### {r.Case.Id}\n\n**Q:** {r.Case.Question}\n\n");
                md.Append(Invariant, $"**Passages:** {string.Join("; ", r.PassageSources.Select((t, i) => $"[{i + 1}] {t}"))}\n\n");
                if (r.Case.Notes is not null)
                {
                    md.Append(Invariant, $"**Check:** {r.Case.Notes}\n\n");
                }

                md.Append("```text\n").Append(r.Answer?.Trim()).Append("\n```\n");
            }
        }

        return md.ToString();
    }

    private static string Show(string prefix) => prefix.Length == 0 ? "(none)" : prefix;

    private static string YesNo(bool? value) => value switch { true => "yes", false => "**no**", null => "–" };

    private static string Ratio(int count, int total) =>
        total == 0 ? "–" : $"{count}/{total} ({100.0 * count / total:0}%)".ToString(Invariant);

    private static string Mean(IEnumerable<long?> values)
    {
        var known = values.Where(v => v is not null).Select(v => v!.Value).ToList();
        return known.Count == 0 ? "–" : known.Average().ToString("0", Invariant);
    }

    private static double Percentile(List<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];
}
