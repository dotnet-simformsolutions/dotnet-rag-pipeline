using Microsoft.Extensions.Logging.Abstractions;
using RagPoc.Infrastructure;
using RagPoc.Web.Services;

namespace RagPoc.Tests.Web;

/// <summary>Provider failures reach the user as safe, specific messages, never as internal details.</summary>
public class UiErrorsTests
{
    private static readonly AiProviderInfo Providers = new("Ollama", "nomic-embed-text", "", true, "Ollama", "qwen3.5:4b", "", true);

    [Fact]
    public void An_unreachable_provider_is_named_without_internal_details()
    {
        var message = UiErrors.Answer(NullLogger.Instance, new HttpRequestException("Connection refused (localhost:11434)"), "test", Providers);

        Assert.Contains("Could not reach the AI provider (Ollama / Ollama)", message, StringComparison.Ordinal);
        Assert.DoesNotContain("11434", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_timeout_is_reported_as_a_timeout_not_as_a_cancellation()
    {
        // HttpClient reports its own timeout as a TaskCanceledException wrapping a TimeoutException.
        var timeout = new TaskCanceledException("The request was canceled.", new TimeoutException("100 seconds elapsed"));

        Assert.Contains("did not answer in time", UiErrors.Answer(NullLogger.Instance, timeout, "test", Providers), StringComparison.Ordinal);
        Assert.Contains("did not respond in time", UiErrors.Embedding(NullLogger.Instance, timeout, "test", Providers), StringComparison.Ordinal);
    }

    [Fact]
    public void Anything_else_gets_the_generic_message()
    {
        Assert.Equal(UiErrors.Unexpected, UiErrors.Answer(NullLogger.Instance, new InvalidOperationException("secret detail"), "test", Providers));
    }
}
