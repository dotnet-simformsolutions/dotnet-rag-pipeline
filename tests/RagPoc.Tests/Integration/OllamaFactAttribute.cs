using System.Text.Json;
using RagPoc.Evaluation;

namespace RagPoc.Tests.Integration;

/// <summary>
/// A test against the real default configuration (Ollama). It runs only when Ollama is reachable at the configured
/// endpoint and both configured models are pulled; otherwise it is reported as skipped, with the reason.
/// Run just these with <c>dotnet test --filter Category=Ollama</c>, or leave them out with <c>Category!=Ollama</c>.
/// </summary>
public sealed class OllamaFactAttribute : FactAttribute
{
    public OllamaFactAttribute()
    {
        if (OllamaAvailability.SkipReason is { } reason)
        {
            Skip = reason;
        }
    }
}

internal static class OllamaAvailability
{
    private static readonly Lazy<string?> Reason = new(Probe);

    /// <summary>Null when Ollama and the configured models are available.</summary>
    public static string? SkipReason => Reason.Value;

    /// <summary>The shipped configuration, with both providers pinned to Ollama.</summary>
    public static Dictionary<string, string?> Overrides { get; } = new()
    {
        ["AI:EmbeddingProvider"] = "Ollama",
        ["AI:ChatProvider"] = "Ollama",
    };

    private static string? Probe()
    {
        var configuration = EvaluationRunner.LoadAppConfiguration(Overrides);
        var endpoint = configuration["AI:Ollama:Endpoint"] ?? "http://localhost:11434";
        string?[] required = [configuration["AI:Ollama:EmbeddingModel"], configuration["AI:Ollama:ChatModel"]];

        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(endpoint), Timeout = TimeSpan.FromSeconds(3) };
            using var tags = JsonDocument.Parse(http.GetStringAsync(new Uri("/api/tags", UriKind.Relative)).GetAwaiter().GetResult());
            var pulled = tags.RootElement.GetProperty("models").EnumerateArray()
                .Select(m => m.GetProperty("name").GetString() ?? string.Empty)
                .ToList();

            var missing = required.Where(model => !pulled.Any(name => name == model || name == $"{model}:latest")).ToList();
            return missing.Count == 0 ? null : $"Ollama is running but these models are not pulled: {string.Join(", ", missing)}";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return $"Ollama is not reachable at {endpoint}";
        }
    }
}
