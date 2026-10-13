using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Options;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Options;

namespace RagPoc.Web.Services;

/// <summary>Facts about an uploaded file that the knowledge base itself does not keep.</summary>
public sealed record UploadedFile(string FileName, string Format, long SizeBytes, int? PageCount);

/// <summary>The result of uploading one file.</summary>
public sealed record UploadOutcome(SourceDocument Document, UploadedFile File, bool ReplacedExisting, TimeSpan Duration);

/// <summary>
/// Demo-portal upload flow: read the file (PDF, Word, …) → index it with the standard ingestion pipeline.
/// Uploading a file with the same name again replaces the earlier version instead of duplicating it.
/// </summary>
public sealed class DocumentUploadService(
    IDocumentTextExtractor extractor,
    IDocumentIngestionService ingestion,
    IDocumentStore documentStore,
    IOptions<ChunkingOptions> chunkingDefaults)
{
    public const long MaxFileSize = 25 * 1024 * 1024;
    public const int MaxFilesPerUpload = 20;
    private const string SourcePrefix = "Upload · ";

    private readonly ConcurrentDictionary<Guid, UploadedFile> _files = new();

    public IReadOnlyList<string> SupportedExtensions => extractor.SupportedExtensions;

    /// <summary>Value for the HTML "accept" attribute of a file input.</summary>
    public string AcceptAttribute => string.Join(',', extractor.SupportedExtensions);

    public bool IsSupported(string fileName) => extractor.CanExtract(fileName);

    public UploadedFile? GetFileInfo(Guid documentId) => _files.GetValueOrDefault(documentId);

    public async Task<UploadOutcome> UploadAsync(Stream content, string fileName, long sizeBytes, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var extracted = await extractor.ExtractAsync(content, fileName, cancellationToken);

        var source = SourcePrefix + fileName;
        var previousVersions = documentStore.GetAll()
            .Where(d => string.Equals(d.Source, source, StringComparison.OrdinalIgnoreCase))
            .Select(d => d.Id)
            .ToList();

        // Index the new version first, so the document is never missing from search while it is replaced.
        var result = await ingestion.IngestAsync(
            new IngestionRequest(extracted.Title, extracted.Text, source, chunkingDefaults.Value with { }), cancellationToken);

        foreach (var id in previousVersions)
        {
            await ingestion.DeleteAsync(id, cancellationToken);
            _files.TryRemove(id, out _);
        }

        var file = new UploadedFile(fileName, extracted.Format, sizeBytes, extracted.PageCount);
        _files[result.Document.Id] = file;
        return new UploadOutcome(result.Document, file, previousVersions.Count > 0, stopwatch.Elapsed);
    }
}
