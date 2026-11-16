using System.IO.Compression;
using System.Text;
using RagPoc.Infrastructure.Documents;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace RagPoc.Tests.Infrastructure;

public class DocumentTextExtractorTests
{
    private readonly DocumentTextExtractor _extractor = new();

    private static MemoryStream Utf8(string text) => new(Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task Reads_text_from_a_pdf_and_rejoins_wrapped_lines()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        page.AddText("Hotel costs are reimbursed up to", 12, new PdfPoint(50, 700), font);
        page.AddText("200 dollars per night.", 12, new PdfPoint(50, 685), font);
        using var pdf = new MemoryStream(builder.Build());

        var document = await _extractor.ExtractAsync(pdf, "travel-policy.pdf");

        Assert.Equal("PDF", document.Format);
        Assert.Equal(1, document.PageCount);
        Assert.Equal("Travel policy", document.Title);
        Assert.Contains("reimbursed up to 200 dollars per night.", document.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reads_paragraphs_and_the_title_from_a_word_document()
    {
        using var docx = new MemoryStream(TestDocuments.Docx(("word/document.xml",
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
            <w:p><w:pPr><w:pStyle w:val="Title"/></w:pPr><w:r><w:t>Onboarding Guide</w:t></w:r></w:p>
            <w:p><w:r><w:t xml:space="preserve">New joiners get a laptop </w:t></w:r><w:r><w:t>on day one.</w:t></w:r></w:p>
            </w:body></w:document>
            """)));

        var document = await _extractor.ExtractAsync(docx, "onboarding.docx");

        Assert.Equal("Word", document.Format);
        Assert.Equal("Onboarding Guide", document.Title);
        Assert.Equal("# Onboarding Guide\nNew joiners get a laptop on day one.", document.Text);
    }

    [Fact]
    public async Task Word_headings_become_markdown_headings_and_table_rows_keep_their_column_names()
    {
        using var docx = new MemoryStream(TestDocuments.Docx(("word/document.xml",
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
            <w:p><w:pPr><w:pStyle w:val="Heading2"/></w:pPr><w:r><w:t>Plans</w:t></w:r></w:p>
            <w:tbl>
              <w:tr><w:tc><w:p><w:r><w:t>Plan</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Price</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Storage</w:t></w:r></w:p></w:tc></w:tr>
              <w:tr><w:tc><w:p><w:r><w:t>Starter</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>$6</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>100 GB</w:t></w:r></w:p></w:tc></w:tr>
              <w:tr><w:tc><w:p><w:r><w:t>Business</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>$12</w:t></w:r></w:p><w:p><w:r><w:t>per user</w:t></w:r></w:p></w:tc><w:tc/></w:tr>
            </w:tbl>
            <w:p><w:r><w:t>All plans can be billed yearly.</w:t></w:r></w:p>
            </w:body></w:document>
            """)));

        var document = await _extractor.ExtractAsync(docx, "plans.docx");

        Assert.Equal(
            "## Plans\nPlan: Starter; Price: $6; Storage: 100 GB.\nPlan: Business; Price: $12 per user.\nAll plans can be billed yearly.",
            document.Text);
    }

    [Fact]
    public async Task Html_headings_become_markdown_headings()
    {
        using var html = Utf8("<html><body><h2 class=\"x\">\n  Parental <b>leave</b>\n</h2><p>Up to 16 weeks.</p></body></html>");

        var document = await _extractor.ExtractAsync(html, "leave.html");

        Assert.Contains("## Parental leave", document.Text, StringComparison.Ordinal);
        Assert.Contains("Up to 16 weeks.", document.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_word_document_that_decompresses_far_beyond_its_size_is_rejected()
    {
        // ~20 MB of identical XML compresses to a few KB: the shape of a zip bomb.
        using var docx = new MemoryStream(TestDocuments.Docx(CompressionLevel.SmallestSize,
            ("word/document.xml", TestDocuments.WordBody(new string('a', 20 * 1024 * 1024)))));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => _extractor.ExtractAsync(docx, "bomb.docx"));

        Assert.Equal(DocxDocumentReader.TooLargeMessage, error.Message);
    }

    [Fact]
    public async Task Html_with_thousands_of_unclosed_tags_fails_fast_instead_of_stalling()
    {
        using var html = Utf8(string.Concat(Enumerable.Repeat("<script", 300_000)));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAsync<InvalidDataException>(() => _extractor.ExtractAsync(html, "evil.html"));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), $"Took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task Csv_rows_become_self_describing_sentences()
    {
        using var csv = Utf8("Name,Team,Days\nAlice,Finance,12\n\"Bob, Jr.\",IT,\"8\"\n");

        var document = await _extractor.ExtractAsync(csv, "leave-balances.csv");

        Assert.Equal("Name: Alice; Team: Finance; Days: 12.\nName: Bob, Jr.; Team: IT; Days: 8.", document.Text);
    }

    [Fact]
    public async Task Html_keeps_visible_text_and_the_title_only()
    {
        using var html = Utf8("<html><head><title>FAQ</title><style>p { color: red }</style></head>" +
                              "<body><h1>Plans</h1><p>Tom &amp; Jerry pay $6.</p><script>track()</script></body></html>");

        var document = await _extractor.ExtractAsync(html, "faq.html");

        Assert.Equal("FAQ", document.Title);
        Assert.Equal("# Plans\nTom & Jerry pay $6.", document.Text);
    }

    [Fact]
    public async Task Markdown_uses_its_first_heading_as_the_title()
    {
        using var markdown = Utf8("# Leave Policy\n\nEveryone gets 24 days.");

        var document = await _extractor.ExtractAsync(markdown, "leave.md");

        Assert.Equal("Leave Policy", document.Title);
    }

    [Fact]
    public async Task Unsupported_and_empty_files_are_rejected_with_a_clear_reason()
    {
        await Assert.ThrowsAsync<NotSupportedException>(() => _extractor.ExtractAsync(Utf8("MZ"), "setup.exe"));
        await Assert.ThrowsAsync<InvalidDataException>(() => _extractor.ExtractAsync(Utf8("   \n "), "empty.txt"));
        await Assert.ThrowsAsync<InvalidDataException>(() => _extractor.ExtractAsync(Utf8("not a pdf"), "broken.pdf"));
    }

    [Theory]
    [InlineData("contract.pdf")]
    [InlineData("contract.docx")]
    [InlineData("notes.txt")]
    [InlineData("page.html")]
    public async Task A_renamed_binary_is_rejected_whatever_its_extension(string fileName)
    {
        // The start of a Windows executable: "MZ" followed by binary data with NUL bytes.
        using var executable = new MemoryStream([0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00]);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => _extractor.ExtractAsync(executable, fileName));

        Assert.Contains("doesn't match", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Utf16_text_with_a_byte_order_mark_is_accepted()
    {
        using var text = new MemoryStream(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Hotel costs are capped.")).ToArray());

        var document = await _extractor.ExtractAsync(text, "notes.txt");

        Assert.Equal("Hotel costs are capped.", document.Text);
    }

    [Theory]
    [InlineData("Expenses must be\nsubmitted in time.", "Expenses must be submitted in time.")]
    [InlineData("A docu-\nment here.", "A document here.")]
    [InlineData("General Rules\nClaims are due.", "General Rules\nClaims are due.")]
    [InlineData("First sentence.\nsecond line", "First sentence.\nsecond line")]
    public void Pdf_reflow_joins_only_lines_that_continue_a_sentence(string input, string expected) =>
        Assert.Equal(expected, PdfDocumentReader.Reflow(input));
}
