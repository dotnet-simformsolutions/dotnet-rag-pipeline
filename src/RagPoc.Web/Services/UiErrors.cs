using RagPoc.Infrastructure;

namespace RagPoc.Web.Services;

/// <summary>
/// Error handling at UI boundaries: the full exception goes to the log, and the user gets a message without
/// internal details (endpoints, model names, SDK internals). Catching everything here also keeps one failure
/// from tearing down the user's Blazor circuit.
/// </summary>
public static partial class UiErrors
{
    public const string Unexpected = "Something went wrong. Please try again; the details have been logged.";

    /// <summary>For operations that embed text: search, indexing and uploads.</summary>
    public static string Embedding(ILogger logger, Exception exception, string operation, AiProviderInfo providers)
    {
        LogFailed(logger, exception, operation);
        return exception is HttpRequestException
            ? $"Could not reach the embedding provider ({providers.EmbeddingProvider}). Check that it is running, then try again."
            : Unexpected;
    }

    /// <summary>For operations that also call the chat model: answering questions.</summary>
    public static string Answer(ILogger logger, Exception exception, string operation, AiProviderInfo providers)
    {
        LogFailed(logger, exception, operation);
        return exception is HttpRequestException
            ? $"Could not reach the AI provider ({providers.EmbeddingProvider} / {providers.ChatProvider}). Check that it is running and configured, then try again."
            : Unexpected;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "{Operation} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, string operation);
}
