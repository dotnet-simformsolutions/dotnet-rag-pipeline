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
    IOptions<ChunkingOptions> chunkingDefaults,
    IOptions<UsageLimitOptions> limits) : IDisposable
{
    public const long MaxFileSize = 25 * 1024 * 1024;
    public const int MaxFilesPerUpload = 20;
    private const string SourcePrefix = "Upload · ";

    private readonly ConcurrentDictionary<Guid, UploadedFile> _files = new();

    // One lock per file name, so two uploads of the same file can't both miss each other's version and leave a duplicate.
    // Entries are a few bytes each and are kept for the app's lifetime.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _nameLocks = new(StringComparer.OrdinalIgnoreCase);

    // Files are buffered in memory while they are read; this caps how many are buffered at once across all users.
    private readonly SemaphoreSlim _extractionSlots = new(limits.Value.MaxConcurrentExtractions);

    public IReadOnlyList<string> SupportedExtensions => extractor.SupportedExtensions;

    /// <summary>Value for the HTML "accept" attribute of a file input.</summary>
    public string AcceptAttribute => string.Join(',', extractor.SupportedExtensions);

    /// <summary>The most bytes one upload (all selected files together) may contain.</summary>
    public long MaxUploadBytes => limits.Value.MaxUploadBytes;

    public bool IsSupported(string fileName) => extractor.CanExtract(fileName);

    public UploadedFile? GetFileInfo(Guid documentId) => _files.GetValueOrDefault(documentId);

    public async Task<UploadOutcome> UploadAsync(Stream content, string fileName, long sizeBytes, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        ExtractedDocument extracted;
        await _extractionSlots.WaitAsync(cancellationToken);
        try
        {
            extracted = await extractor.ExtractAsync(content, fileName, cancellationToken);
        }
        finally
        {
            _extractionSlots.Release();
        }

        var source = SourcePrefix + fileName;
        var nameLock = _nameLocks.GetOrAdd(source, _ => new SemaphoreSlim(1, 1));
        await nameLock.WaitAsync(cancellationToken);
        try
        {
            var previousVersions = documentStore.GetAll()
                .Where(d => string.Equals(d.Source, source, StringComparison.OrdinalIgnoreCase))
                .Select(d => d.Id)
                .ToList();

            // Index the new version first, so the document is never missing from search while it is replaced.
            var result = await ingestion.IngestAsync(
                new IngestionRequest(extracted.Title, extracted.Text, source, chunkingDefaults.Value with { }), cancellationToken);

            foreach (var id in previousVersions)
            {
                await DeleteAsync(id, CancellationToken.None);
            }

            var file = new UploadedFile(fileName, extracted.Format, sizeBytes, extracted.PageCount);
            _files[result.Document.Id] = file;
            return new UploadOutcome(result.Document, file, previousVersions.Count > 0, stopwatch.Elapsed);
        }
        finally
        {
            nameLock.Release();
        }
    }

    /// <summary>Removes a document from the knowledge base, together with what is known about its uploaded file.</summary>
    public async Task DeleteAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        await ingestion.DeleteAsync(documentId, cancellationToken);
        _files.TryRemove(documentId, out _);
    }

    /// <summary>Empties the knowledge base and forgets every uploaded file.</summary>
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await ingestion.ClearAsync(cancellationToken);
        _files.Clear();
    }

    public void Dispose()
    {
        _extractionSlots.Dispose();
        foreach (var nameLock in _nameLocks.Values)
        {
            nameLock.Dispose();
        }
    }
}
