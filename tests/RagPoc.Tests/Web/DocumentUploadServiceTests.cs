using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RagPoc.Core.Chunking;
using RagPoc.Core.Ingestion;
using RagPoc.Core.Options;
using RagPoc.Core.Storage;
using RagPoc.Infrastructure.Documents;
using RagPoc.Infrastructure.Embeddings;
using RagPoc.Web.Services;
using Opts = Microsoft.Extensions.Options.Options;

namespace RagPoc.Tests.Web;

public class DocumentUploadServiceTests
{
    private readonly InMemoryDocumentStore _documents;
    private readonly InMemoryVectorStore _vectors;
    private readonly DocumentUploadService _uploads;

    public DocumentUploadServiceTests()
    {
        var rag = new TestRag();
        _documents = rag.Documents;
        _vectors = rag.Vectors;
        _uploads = new DocumentUploadService(
            new DocumentTextExtractor(), rag.Ingestion, _documents, Opts.Create(new ChunkingOptions()), Opts.Create(new UsageLimitOptions()));
    }

    [Fact]
    public async Task The_same_content_under_another_name_is_reported_as_a_duplicate()
    {
        const string Policy = "Every employee receives 24 days of paid annual leave per year.";
        var original = await UploadAsync("leave-policy.md", Policy);

        var copy = await UploadAsync("leave-policy-copy.md", Policy);
        var replaced = await UploadAsync("leave-policy-copy.md", Policy);

        Assert.Empty(original.DuplicateOf);
        Assert.Equal([original.Document.Title], copy.DuplicateOf);
        Assert.True(replaced.ReplacedExisting);
        Assert.Equal([original.Document.Title], replaced.DuplicateOf); // the original, not the version it replaced
    }

    private Task<UploadOutcome> UploadAsync(string fileName, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return _uploads.UploadAsync(new MemoryStream(bytes), fileName);
    }

    /// <summary>Review finding RPOC-003: a full library still takes a new version of a file it holds, but no new file.</summary>
    [Fact]
    public async Task A_full_library_accepts_a_new_version_of_a_file_but_not_another_file()
    {
        var rag = new TestRag(library: new LibraryLimitOptions { MaxDocuments = 1 });
        using var uploads = new DocumentUploadService(
            new DocumentTextExtractor(), rag.Ingestion, rag.Documents, Opts.Create(new ChunkingOptions()), Opts.Create(new UsageLimitOptions()));

        await uploads.UploadAsync(new MemoryStream(Encoding.UTF8.GetBytes("Version one: 24 days of annual leave.")), "policy.md");
        var replaced = await uploads.UploadAsync(new MemoryStream(Encoding.UTF8.GetBytes("Version two: 26 days of annual leave.")), "policy.md");
        var error = await Assert.ThrowsAsync<KnowledgeBaseFullException>(
            () => uploads.UploadAsync(new MemoryStream(Encoding.UTF8.GetBytes("Another document.")), "other.md"));

        Assert.True(replaced.ReplacedExisting);
        Assert.Contains("Version two", Assert.Single(rag.Documents.GetAll()).Content, StringComparison.Ordinal);
        Assert.Contains("other", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_real_size_is_enforced_whatever_the_browser_reports()
    {
        // A forward-only stream, like a browser upload, that delivers more than the limit.
        using var oversized = new ForwardOnlyStream(new byte[DocumentUploadService.MaxFileSize + 1]);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => _uploads.UploadAsync(oversized, "big.txt"));

        Assert.Contains("larger than", error.Message, StringComparison.Ordinal);
        Assert.Empty(_documents.GetAll());
    }

    [Theory]
    [InlineData("setup.exe", typeof(NotSupportedException))]
    [InlineData("", typeof(InvalidDataException))]
    [InlineData("bad\nname.txt", typeof(InvalidDataException))]
    public async Task Unsupported_or_malformed_file_names_are_rejected(string fileName, Type expected)
    {
        var error = await Record.ExceptionAsync(() => UploadAsync(fileName, "Some text."));

        Assert.IsType(expected, error);
    }

    [Fact]
    public async Task The_size_shown_is_the_number_of_bytes_received()
    {
        var outcome = await UploadAsync("notes.txt", "Twelve bytes");

        Assert.Equal(12, outcome.File.SizeBytes);
    }

    private sealed class ForwardOnlyStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public async Task Concurrent_uploads_of_the_same_file_leave_one_document()
    {
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => UploadAsync("policy.md", $"# Policy\n\nVersion {i} of the leave policy.")));

        var document = Assert.Single(_documents.GetAll());
        Assert.NotNull(_uploads.GetFileInfo(document.Id));
    }

    [Fact]
    public async Task Deleting_a_document_also_forgets_its_file()
    {
        var outcome = await UploadAsync("notes.txt", "Hotel costs are reimbursed up to 200 dollars per night.");

        await _uploads.DeleteAsync(outcome.Document.Id);

        Assert.Empty(_documents.GetAll());
        Assert.Equal(0, _vectors.Count);
        Assert.Null(_uploads.GetFileInfo(outcome.Document.Id));
    }

    /// <summary>Review finding RPOC-007: a file whose reading never ends must not keep an extraction slot.</summary>
    [Fact]
    public async Task Reading_that_takes_too_long_is_stopped_and_frees_its_slot()
    {
        var rag = new TestRag();
        var limits = new UsageLimitOptions { MaxConcurrentExtractions = 1, ExtractionTimeout = TimeSpan.FromMilliseconds(300) };
        using var uploads = new DocumentUploadService(new SlowExtractor(), rag.Ingestion, rag.Documents, Opts.Create(new ChunkingOptions()), Opts.Create(limits));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => uploads.UploadAsync(new MemoryStream("hang"u8.ToArray()), "stuck.txt"));
        var next = await uploads.UploadAsync(new MemoryStream("Employees receive 24 days of paid annual leave."u8.ToArray()), "leave.txt")
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Contains("took longer than", error.Message, StringComparison.Ordinal);
        Assert.Equal("leave.txt", next.File.FileName);
    }

    [Fact]
    public async Task Cancelling_an_upload_frees_its_slot()
    {
        var rag = new TestRag();
        var limits = new UsageLimitOptions { MaxConcurrentExtractions = 1, ExtractionTimeout = TimeSpan.FromMinutes(5) };
        using var uploads = new DocumentUploadService(new SlowExtractor(), rag.Ingestion, rag.Documents, Opts.Create(new ChunkingOptions()), Opts.Create(limits));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => uploads.UploadAsync(new MemoryStream("hang"u8.ToArray()), "stuck.txt", cancellation.Token));
        var next = await uploads.UploadAsync(new MemoryStream("Employees receive 24 days of paid annual leave."u8.ToArray()), "leave.txt")
            .WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal("leave.txt", next.File.FileName);
    }

    /// <summary>Review finding RPOC-021: the per-upload total counts real bytes, not the sizes the browser reports.</summary>
    [Fact]
    public async Task The_total_of_one_upload_counts_the_bytes_really_received()
    {
        var rag = new TestRag();
        using var uploads = new DocumentUploadService(
            new DocumentTextExtractor(), rag.Ingestion, rag.Documents, Opts.Create(new ChunkingOptions()), Opts.Create(new UsageLimitOptions { MaxUploadBytes = 1000 }));
        var batch = uploads.StartUpload();
        var file = Encoding.UTF8.GetBytes(string.Join(' ', Enumerable.Repeat("Annual leave is 24 days.", 12))); // about 300 bytes

        for (var i = 0; i < 3; i++)
        {
            await uploads.UploadAsync(new ForwardOnlyStream(file), $"part{i}.txt", batch);
        }

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => uploads.UploadAsync(new ForwardOnlyStream(file), "part3.txt", batch));

        Assert.Contains("in total", error.Message, StringComparison.Ordinal);
        Assert.Equal(3, rag.Documents.GetAll().Count);
    }

    /// <summary>Returns only after the extraction is cancelled, like a reader stuck on a crafted file.</summary>
    private sealed class SlowExtractor : RagPoc.Core.Abstractions.IDocumentTextExtractor
    {
        private readonly DocumentTextExtractor _real = new();

        public IReadOnlyList<string> SupportedExtensions => _real.SupportedExtensions;

        public bool CanExtract(string fileName) => _real.CanExtract(fileName);

        public async Task<RagPoc.Core.Models.ExtractedDocument> ExtractAsync(Stream content, string fileName, CancellationToken cancellationToken = default)
        {
            if (fileName.StartsWith("stuck", StringComparison.Ordinal))
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return await _real.ExtractAsync(content, fileName, cancellationToken);
        }
    }

    [Fact]
    public async Task Clearing_the_library_forgets_every_file()
    {
        var first = await UploadAsync("a.txt", "Employees receive 24 days of paid annual leave.");
        var second = await UploadAsync("b.txt", "Passwords must be at least 14 characters long.");

        await _uploads.ClearAsync();

        Assert.Null(_uploads.GetFileInfo(first.Document.Id));
        Assert.Null(_uploads.GetFileInfo(second.Document.Id));
    }
}
