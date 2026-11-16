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
public sealed record UploadOutcome(SourceDocument Document, UploadedFile File, bool ReplacedExisting, TimeSpan Duration)
{
    /// <summary>Titles of other documents with exactly the same content (not counting a replaced earlier version).</summary>
    public IReadOnlyList<string> DuplicateOf { get; init; } = [];
}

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
    private const int MaxFileNameLength = 255;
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

    /// <summary>
    /// Validates and indexes one file. Everything is checked here on the server, whatever the browser claims: the name
    /// and extension, the real number of bytes received, and (in the extractor) that the content matches the extension.
    /// </summary>
    public async Task<UploadOutcome> UploadAsync(Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ValidateFileName(fileName);
        var stopwatch = Stopwatch.StartNew();

        ExtractedDocument extracted;
        long sizeBytes;
        await _extractionSlots.WaitAsync(cancellationToken);
        try
        {
            await using var buffer = await ReadWithinLimitAsync(content, cancellationToken);
            sizeBytes = buffer.Length;
            extracted = await extractor.ExtractAsync(buffer, fileName, cancellationToken);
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
                new IngestionRequest(extracted.Title, extracted.Text, source, chunkingDefaults.Value with { }) { Replaces = previousVersions },
                cancellationToken);

            foreach (var id in previousVersions)
            {
                await DeleteAsync(id, CancellationToken.None);
            }

            var file = new UploadedFile(fileName, extracted.Format, sizeBytes, extracted.PageCount);
            _files[result.Document.Id] = file;

            var duplicates = result.Duplicates.Where(d => !previousVersions.Contains(d.Id)).Select(d => d.Title).ToList();
            return new UploadOutcome(result.Document, file, previousVersions.Count > 0, stopwatch.Elapsed) { DuplicateOf = duplicates };
        }
        finally
        {
            nameLock.Release();
        }
    }

    private void ValidateFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > MaxFileNameLength || fileName.Any(char.IsControl))
        {
            throw new InvalidDataException("The file name is empty, too long or contains invalid characters.");
        }

        if (!IsSupported(fileName))
        {
            throw new NotSupportedException($"Unsupported file type. Use {string.Join(", ", SupportedExtensions)}.");
        }
    }

    /// <summary>Copies the upload into memory, counting the bytes actually received, and stops once it exceeds the limit.</summary>
    private static async Task<MemoryStream> ReadWithinLimitAsync(Stream content, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxFileSize)
            {
                await buffer.DisposeAsync();
                throw new InvalidDataException($"The file is larger than {MaxFileSize / 1024 / 1024} MB.");
            }

            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        return buffer;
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
