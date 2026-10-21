using System.Globalization;
using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace RagPoc.Tests.Infrastructure;

/// <summary>Builds small Word and PDF files in memory, valid or deliberately unsafe, for the document reader tests.</summary>
internal static class TestDocuments
{
    public const string ContentTypes =
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
        <Default Extension="xml" ContentType="application/xml"/>
        <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
        </Types>
        """;

    public static string WordBody(params string[] paragraphs) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>"
        + string.Concat(paragraphs.Select(p => $"<w:p><w:r><w:t xml:space=\"preserve\">{p}</w:t></w:r></w:p>"))
        + "</w:body></w:document>";

    /// <summary>A .docx with the given parts, plus [Content_Types].xml and a body unless the parts provide them.</summary>
    public static byte[] Docx(params (string Name, string Content)[] parts) => Docx(CompressionLevel.Optimal, parts);

    public static byte[] Docx(CompressionLevel compression, params (string Name, string Content)[] parts)
    {
        var all = parts.ToList();
        if (all.All(p => p.Name != "[Content_Types].xml"))
        {
            all.Insert(0, ("[Content_Types].xml", ContentTypes));
        }

        if (all.All(p => p.Name != "word/document.xml"))
        {
            all.Add(("word/document.xml", WordBody("New joiners get a laptop on day one.")));
        }

        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in all)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name, compression).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }

        return stream.ToArray();
    }

    /// <summary>A normal one-page PDF with real text, as produced by PDF software.</summary>
    public static byte[] TextPdf(string text = "Hotel costs are reimbursed up to 200 dollars per night.")
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(PageSize.A4).AddText(text, 12, new PdfPoint(50, 700), font);
        return builder.Build();
    }

    /// <summary>
    /// A minimal hand-written one-page PDF with correct cross-reference offsets, so strict parsing accepts it.
    /// <paramref name="catalogEntries"/> and <paramref name="pageEntries"/> are added to the catalog and page
    /// dictionaries; <paramref name="extraObjects"/> become objects 4, 5, ….
    /// </summary>
    public static byte[] RawPdf(string catalogEntries = "", string pageEntries = "", params string[] extraObjects)
    {
        string[] objects =
        [
            $"<< /Type /Catalog /Pages 2 0 R {catalogEntries} >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> {pageEntries} >>",
            .. extraObjects,
        ];

        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
