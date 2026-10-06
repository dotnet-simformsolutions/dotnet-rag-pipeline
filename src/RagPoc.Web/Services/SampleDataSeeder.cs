namespace RagPoc.Web.Services;

/// <summary>Ingests the sample documents in the background at startup, so the app is ready to query.</summary>
public sealed partial class SampleDataSeeder(
    SampleDocumentLoader loader,
    IConfiguration configuration,
    ILogger<SampleDataSeeder> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Rag:SeedSampleDocuments", defaultValue: true))
        {
            return;
        }

        try
        {
            var added = await loader.LoadIntoKnowledgeBaseAsync(stoppingToken);
            LogSeeded(added);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Typically the embedding provider is unreachable (e.g. Ollama not running). The app still starts.
            LogSeedFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded {Count} sample documents into the knowledge base")]
    private partial void LogSeeded(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not seed sample documents. Check the embedding provider configuration")]
    private partial void LogSeedFailed(Exception exception);
}
