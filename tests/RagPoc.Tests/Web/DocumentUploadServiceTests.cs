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
