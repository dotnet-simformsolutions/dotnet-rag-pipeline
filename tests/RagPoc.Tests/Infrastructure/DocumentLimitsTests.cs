using System.Diagnostics;
using System.Text;
using RagPoc.Infrastructure.Documents;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using static RagPoc.Tests.Infrastructure.TestDocuments;

namespace RagPoc.Tests.Infrastructure;

/// <summary>
/// Review findings RPOC-007 and RPOC-008: a small file must not make extraction run for ever or exhaust memory. Each
/// crafted file here is a few kilobytes and used to take minutes or gigabytes; it must now be answered at once.
/// </summary>
public class DocumentLimitsTests
{
    private static readonly TimeSpan Quickly = TimeSpan.FromSeconds(10);

    private readonly DocumentTextExtractor _extractor = new();

    private async Task<Exception?> ExtractQuicklyAsync(byte[] bytes, string fileName)
    {
        var stopwatch = Stopwatch.StartNew();
        var error = await Record.ExceptionAsync(() => _extractor.ExtractAsync(new MemoryStream(bytes), fileName).WaitAsync(Quickly));
        Assert.IsNotType<TimeoutException>(error);
        Assert.True(stopwatch.Elapsed < Quickly, $"Took {stopwatch.Elapsed}.");
        return error;
    }

    [Fact]
    public async Task An_action_chain_that_lists_itself_many_times_is_checked_at_once()
    {
        // Object 6 is a harmless action whose "Next" lists itself ten times: about 10^17 steps for a naive recursive walk.
        var pdf = Pdf(TextPdfObjects("/OpenAction 6 0 R"), Latin1($"<< /S /GoTo /D [3 0 R /Fit] /Next [{string.Join(' ', Enumerable.Repeat("6 0 R", 10))}] >>"));

        var error = await ExtractQuicklyAsync(pdf, "next.pdf");

        Assert.Null(error);
    }

    [Fact]
    public async Task A_harmless_action_chain_that_ends_in_javascript_is_still_found()
    {
        var pdf = Pdf(TextPdfObjects("/OpenAction 6 0 R"),
            Latin1("<< /S /GoTo /D [3 0 R /Fit] /Next [6 0 R 7 0 R] >>"),
            Latin1("<< /S /JavaScript /JS (app.alert\\(1\\)) >>"));

        var error = await ExtractQuicklyAsync(pdf, "next.pdf");

        Assert.Equal(PdfDocumentReader.ActiveContentMessage, error?.Message);
    }

    [Fact]
    public async Task A_compressed_page_that_expands_beyond_the_content_budget_is_rejected()
    {
        // 16 MB of drawing operators that compress to a few kilobytes.
        var operators = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("0 0 m 1 1 l S\n", 16 * 1024 * 1024 / 14)));
        var objects = TextPdfObjects();
        objects[4] = StreamObject("/Filter /FlateDecode", Flate(operators));

        var error = await ExtractQuicklyAsync(Pdf(objects), "flate.pdf");

        Assert.Equal(PdfDocumentReader.TooLargeMessage, error?.Message);
    }

    [Fact]
    public async Task A_page_with_far_more_text_than_a_real_page_is_rejected_before_layout()
    {
        // About 1 MB of text-showing operators: PdfPig needed over 400 MB to lay this page out.
        var line = "(Hotel costs are reimbursed up to 200 dollars per night.) Tj\n";
        var content = "BT /F1 12 Tf 50 700 Td\n" + string.Concat(Enumerable.Repeat(line, 1024 * 1024 / line.Length)) + "ET";
        var objects = TextPdfObjects();
        objects[4] = StreamObject("/Filter /FlateDecode", Flate(Encoding.ASCII.GetBytes(content)));

        var error = await ExtractQuicklyAsync(Pdf(objects), "text.pdf");

        Assert.Equal(PdfDocumentReader.TooLargeMessage, error?.Message);
    }

    [Theory]
    [InlineData(10, 7)] // a million draws of a small form
    [InlineData(2, 30)] // nesting deeper than any real document
    public async Task Forms_that_draw_other_forms_are_counted_each_time_they_are_drawn(int fanOut, int depth)
    {
        var objects = TextPdfObjects(content: "/X Do", resourceEntries: "/XObject << /X 6 0 R >>");
        var forms = new List<byte[]>();
        for (var i = 0; i < depth; i++)
        {
            var self = 6 + i;
            var last = i == depth - 1;
            var body = last ? "BT /F1 12 Tf 50 700 Td (Hello world.) Tj ET" : string.Concat(Enumerable.Repeat("/X Do\n", fanOut));
            var resources = last ? "/Resources << /Font << /F1 4 0 R >> >>" : $"/Resources << /XObject << /X {self + 1} 0 R >> /Font << /F1 4 0 R >> >>";
            forms.Add(StreamObject($"/Type /XObject /Subtype /Form /BBox [0 0 612 792] {resources}", Latin1(body)));
        }

        var error = await ExtractQuicklyAsync(Pdf(objects, [.. forms]), "forms.pdf");

        Assert.Equal(PdfDocumentReader.TooLargeMessage, error?.Message);
    }

    [Fact]
    public async Task A_form_that_draws_itself_is_rejected()
    {
        var pdf = Pdf(TextPdfObjects(content: "/X Do", resourceEntries: "/XObject << /X 6 0 R >>"),
            StreamObject("/Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /XObject << /X 6 0 R >> >>", Latin1("/X Do")));

        var error = await ExtractQuicklyAsync(pdf, "loop.pdf");

        Assert.IsType<InvalidDataException>(error);
    }

    [Fact]
    public async Task A_long_ordinary_pdf_is_still_accepted()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var page = 1; page <= 300; page++)
        {
            var pdfPage = builder.AddPage(PageSize.A4);
            for (var line = 0; line < 40; line++)
            {
                pdfPage.AddText($"Page {page}, line {line}: hotel costs are reimbursed up to 200 dollars per night.", 10, new PdfPoint(40, 800 - (line * 18)), font);
            }
        }

        var document = await _extractor.ExtractAsync(new MemoryStream(builder.Build()), "handbook.pdf").WaitAsync(TimeSpan.FromMinutes(2));

        Assert.Equal(300, document.PageCount);
        Assert.Contains("Page 300, line 39", document.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_csv_whose_repeated_header_multiplies_its_size_is_rejected()
    {
        // 30 KB on disk: a 10,000-character column name and 10,000 one-letter rows became 100 million characters.
        var csv = new StringBuilder(new string('H', 10_000)).Append('\n');
        for (var i = 0; i < 10_000; i++)
        {
            csv.Append("a\n");
        }

        var error = await ExtractQuicklyAsync(Encoding.UTF8.GetBytes(csv.ToString()), "data.csv");

        Assert.Equal(CsvDocumentReader.TooLargeMessage, error?.Message);
    }

    [Fact]
    public async Task A_csv_row_with_an_absurd_number_of_columns_is_rejected()
    {
        var csv = "name\n" + new string(',', CsvDocumentReader.MaxColumns + 10);

        var error = await ExtractQuicklyAsync(Encoding.UTF8.GetBytes(csv), "data.csv");

        Assert.Contains("columns", error?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_ordinary_csv_is_still_read_row_by_row()
    {
        var document = await _extractor.ExtractAsync(new MemoryStream(Encoding.UTF8.GetBytes("Name,Days\nAlice,12\nBob,\"3, maybe 4\"\n")), "leave.csv");

        Assert.Contains("Name: Alice; Days: 12.", document.Text, StringComparison.Ordinal);
        Assert.Contains("Name: Bob; Days: 3, maybe 4.", document.Text, StringComparison.Ordinal);
    }
}
