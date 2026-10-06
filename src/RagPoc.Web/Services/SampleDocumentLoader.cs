using Microsoft.Extensions.Options;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Options;

namespace RagPoc.Web.Services;

/// <summary>A bundled sample document.</summary>
public sealed record SampleDocument(string FileName, string Title, string Content);

/// <summary>Reads the bundled sample documents and ingests them into the knowledge base.</summary>
public sealed class SampleDocumentLoader(
    IDocumentIngestionService ingestionService,
    IDocumentStore documentStore,
    IOptions<ChunkingOptions> chunkingDefaults)
{
    private static readonly string SampleDirectory = Path.Combine(AppContext.BaseDirectory, "SampleData");

    public async Task<IReadOnlyList<SampleDocument>> GetSamplesAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(SampleDirectory))
        {
            return [];
        }

        var samples = new List<SampleDocument>();
        foreach (var path in Directory.EnumerateFiles(SampleDirectory, "*.md").Order(StringComparer.Ordinal))
        {
            var content = await File.ReadAllTextAsync(path, cancellationToken);
            samples.Add(new SampleDocument(Path.GetFileName(path), ExtractTitle(content, path), content));
        }

        return samples;
    }

    /// <summary>Ingests every sample that is not already in the knowledge base. Returns how many were added.</summary>
    public async Task<int> LoadIntoKnowledgeBaseAsync(CancellationToken cancellationToken = default)
    {
        var existingTitles = documentStore.GetAll().Select(d => d.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;

        foreach (var sample in await GetSamplesAsync(cancellationToken))
        {
            if (existingTitles.Contains(sample.Title))
            {
                continue;
            }

            var request = new IngestionRequest(sample.Title, sample.Content, $"Sample · {sample.FileName}", chunkingDefaults.Value with { });
            await ingestionService.IngestAsync(request, cancellationToken);
            added++;
        }

        return added;
    }

    /// <summary>Uses the first Markdown "# heading" as the title, falling back to the file name.</summary>
    private static string ExtractTitle(string content, string path)
    {
        var heading = content
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("# ", StringComparison.Ordinal));

        return heading is not null ? heading[2..].Trim() : Path.GetFileNameWithoutExtension(path);
    }
}
