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
        return exception switch
        {
            HttpRequestException => $"Could not reach the embedding provider ({providers.EmbeddingProvider}). Check that it is running, then try again.",
            _ when IsTimeout(exception) => $"The embedding provider ({providers.EmbeddingProvider}) did not respond in time. Please try again.",
            _ => Unexpected,
        };
    }

    /// <summary>For operations that also call the chat model: answering questions.</summary>
    public static string Answer(ILogger logger, Exception exception, string operation, AiProviderInfo providers)
    {
        LogFailed(logger, exception, operation);
        return exception switch
        {
            HttpRequestException => $"Could not reach the AI provider ({providers.EmbeddingProvider} / {providers.ChatProvider}). Check that it is running and configured, then try again.",
            _ when IsTimeout(exception) => $"The AI provider ({providers.ChatProvider}) did not answer in time. Please try again; a long question or a slow machine can need longer.",
            _ => Unexpected,
        };
    }

    /// <summary>HttpClient reports its timeout as a cancellation with a <see cref="TimeoutException"/> inside.</summary>
    private static bool IsTimeout(Exception exception) =>
        exception is TimeoutException || exception is OperationCanceledException { InnerException: TimeoutException };

    [LoggerMessage(Level = LogLevel.Error, Message = "{Operation} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, string operation);
}
