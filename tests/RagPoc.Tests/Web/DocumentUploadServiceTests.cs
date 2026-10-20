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
    private readonly InMemoryDocumentStore _documents = new();
    private readonly InMemoryVectorStore _vectors = new();
    private readonly DocumentUploadService _uploads;

    public DocumentUploadServiceTests()
    {
        var chunkers = new TextChunkerFactory([new FixedSizeChunker(), new SentenceChunker()]);
        var ingestion = new DocumentIngestionService(
            chunkers, new LocalHashingEmbeddingGenerator(), _vectors, new InMemoryKeywordIndex(), _documents,
            NullLogger<DocumentIngestionService>.Instance);
        _uploads = new DocumentUploadService(
            new DocumentTextExtractor(), ingestion, _documents, Opts.Create(new ChunkingOptions()), Opts.Create(new UsageLimitOptions()));
    }

    private Task<UploadOutcome> UploadAsync(string fileName, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return _uploads.UploadAsync(new MemoryStream(bytes), fileName, bytes.Length);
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
