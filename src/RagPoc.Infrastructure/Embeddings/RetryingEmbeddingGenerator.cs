using System.Net;
using Microsoft.Extensions.AI;

namespace RagPoc.Infrastructure.Embeddings;

/// <summary>
/// Retries embedding requests that failed for a transient reason: the server could not be reached, or answered
/// HTTP 5xx or 429. Embedding is idempotent, so a retry is safe. Timeouts are not retried (each attempt would wait the
/// full timeout again), and neither is chat generation: a half-streamed answer can't be resumed, so the user asks again.
/// </summary>
internal sealed class RetryingEmbeddingGenerator(
    IEmbeddingGenerator<string, Embedding<float>> innerGenerator,
    int maxRetries,
    TimeSpan firstDelay) : DelegatingEmbeddingGenerator<string, Embedding<float>>(innerGenerator)
{
    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);

        // Materialised once, so every attempt sends the same inputs.
        var inputs = values as IReadOnlyCollection<string> ?? values.ToList();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await base.GenerateAsync(inputs, options, cancellationToken);
            }
            catch (HttpRequestException ex) when (attempt < maxRetries && IsTransient(ex))
            {
                await Task.Delay(Backoff(firstDelay, attempt), cancellationToken);
            }
        }
    }

    /// <summary>
    /// Exponential backoff with jitter: between half and all of <c>firstDelay · 2^attempt</c>, so clients that failed
    /// together (e.g. when Ollama restarts) don't all retry at the same moment.
    /// </summary>
    internal static TimeSpan Backoff(TimeSpan firstDelay, int attempt)
    {
        var full = firstDelay * Math.Pow(2, attempt);
#pragma warning disable CA5394 // Jitter for retry timing, not security: a predictable random source is fine.
        return full * (0.5 + (Random.Shared.NextDouble() / 2));
#pragma warning restore CA5394
    }

    internal static bool IsTransient(HttpRequestException exception) =>
        exception.StatusCode is null or HttpStatusCode.TooManyRequests || (int)exception.StatusCode >= 500;
}
