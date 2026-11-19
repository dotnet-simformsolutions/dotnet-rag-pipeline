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
/// Counts the bytes really received across all files of one upload, so the per-upload limit does not depend on the
/// file sizes the browser reports. Create one per upload with <see cref="DocumentUploadService.StartUpload"/>.
/// </summary>
public sealed class UploadBatch
{
    private long _received;

    internal UploadBatch(long maxBytes) => MaxBytes = maxBytes;

    public long MaxBytes { get; }

    internal void Add(long bytes)
    {
        if (Interlocked.Add(ref _received, bytes) > MaxBytes)
        {
            throw new InvalidDataException(
                $"This upload is larger than {MaxBytes / 1024 / 1024} MB in total. Upload fewer files at a time.");
        }
    }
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

    /// <summary>Starts counting the bytes of one upload of several files against <see cref="MaxUploadBytes"/>.</summary>
    public UploadBatch StartUpload() => new(MaxUploadBytes);

    /// <summary>
    /// Validates and indexes one file. Everything is checked here on the server, whatever the browser claims: the name
    /// and extension, the real number of bytes received, and (in the extractor) that the content matches the extension.
    /// </summary>
    public Task<UploadOutcome> UploadAsync(Stream content, string fileName, CancellationToken cancellationToken = default) =>
        UploadAsync(content, fileName, batch: null, cancellationToken);

    /// <inheritdoc cref="UploadAsync(Stream, string, CancellationToken)"/>
    /// <param name="batch">The upload this file belongs to, whose total size is limited; null for a single file.</param>
    public async Task<UploadOutcome> UploadAsync(Stream content, string fileName, UploadBatch? batch, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var (extracted, sizeBytes) = await ReadFileAsync(content, fileName, MaxFileSize, batch, cancellationToken);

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

    /// <summary>
    /// Reads a file's text without indexing it (the learning portal shows it first). The same checks and limits apply as
    /// for uploads: file name, real bytes received, one of the shared extraction slots, and the extraction time limit.
    /// </summary>
    public async Task<ExtractedDocument> ExtractAsync(Stream content, string fileName, long maxBytes, CancellationToken cancellationToken = default)
    {
        var (extracted, _) = await ReadFileAsync(content, fileName, Math.Min(maxBytes, MaxFileSize), batch: null, cancellationToken);
        return extracted;
    }

    private async Task<(ExtractedDocument Document, long SizeBytes)> ReadFileAsync(
        Stream content, string fileName, long maxBytes, UploadBatch? batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ValidateFileName(fileName);

        await _extractionSlots.WaitAsync(cancellationToken);
        try
        {
            await using var buffer = await ReadWithinLimitAsync(content, maxBytes, batch, cancellationToken);
            return (await ExtractWithinTimeLimitAsync(buffer, fileName, cancellationToken), buffer.Length);
        }
        finally
        {
            _extractionSlots.Release();
        }
    }

    /// <summary>
    /// Runs the extractor on a worker thread (the PDF reader works synchronously, which would otherwise block the user's
    /// connection) and cancels it after <see cref="UsageLimitOptions.ExtractionTimeout"/>. The readers check the token
    /// between pages and parts, so the slot is released soon after the limit.
    /// </summary>
    private async Task<ExtractedDocument> ExtractWithinTimeLimitAsync(MemoryStream buffer, string fileName, CancellationToken cancellationToken)
    {
        var timeout = limits.Value.ExtractionTimeout > TimeSpan.Zero ? limits.Value.ExtractionTimeout : TimeSpan.FromSeconds(60);
        using var timeLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeLimit.CancelAfter(timeout);
        try
        {
            return await Task.Run(() => extractor.ExtractAsync(buffer, fileName, timeLimit.Token), CancellationToken.None);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidDataException(
                $"Reading \"{fileName}\" took longer than {timeout.TotalSeconds:0} seconds, so it was stopped. The file may be too large or complex for this demo.");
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

    /// <summary>
    /// Copies the upload into memory, counting the bytes actually received (for the file and for its whole upload), and
    /// stops once either exceeds its limit.
    /// </summary>
    private static async Task<MemoryStream> ReadWithinLimitAsync(Stream content, long maxBytes, UploadBatch? batch, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        try
        {
            var chunk = new byte[81920];
            int read;
            while ((read = await content.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    throw new InvalidDataException($"The file is larger than {DisplaySize(maxBytes)}.");
                }

                batch?.Add(read);
                buffer.Write(chunk, 0, read);
            }
        }
        catch
        {
            await buffer.DisposeAsync();
            throw;
        }

        buffer.Position = 0;
        return buffer;
    }

    private static string DisplaySize(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024 / 1024} MB" : $"{bytes / 1024} KB";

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
