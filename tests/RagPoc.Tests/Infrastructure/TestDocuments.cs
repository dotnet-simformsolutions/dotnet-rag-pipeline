using System.Buffers.Binary;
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
        // Part names are case-insensitive in a Word package.
        var all = parts.ToList();
        if (all.All(p => !p.Name.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase)))
        {
            all.Insert(0, ("[Content_Types].xml", ContentTypes));
        }

        if (all.All(p => !p.Name.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase)))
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

    public static byte[] Latin1(string text) => Encoding.Latin1.GetBytes(text);

    /// <summary>A PDF stream object body: "&lt;&lt; dictionary /Length n &gt;&gt; stream … endstream".</summary>
    public static byte[] StreamObject(string dictionary, byte[] data) =>
        [.. Latin1($"<< {dictionary} /Length {data.Length} >>\nstream\n"), .. data, .. Latin1("\nendstream")];

    /// <summary>Compresses with zlib, as a PDF FlateDecode filter expects.</summary>
    public static byte[] Flate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>
    /// The objects of a one-page PDF with real text: catalog (1), pages (2), page (3), font (4), content stream (5).
    /// Objects passed to <see cref="Pdf(List{byte[]}, byte[][])"/> as extras become 6, 7, ….
    /// </summary>
    public static List<byte[]> TextPdfObjects(
        string catalogEntries = "",
        string pageEntries = "",
        string content = "BT /F1 12 Tf 50 700 Td (Hotel costs are reimbursed up to 200 dollars per night.) Tj ET",
        string resourceEntries = "") =>
    [
        Latin1($"<< /Type /Catalog /Pages 2 0 R {catalogEntries} >>"),
        Latin1("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
        Latin1($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> {resourceEntries} >> /Contents 5 0 R {pageEntries} >>"),
        Latin1("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
        StreamObject(string.Empty, Latin1(content)),
    ];

    /// <summary>A PDF from object bodies (numbered from 1) with a correct cross-reference table.</summary>
    public static byte[] Pdf(List<byte[]> objects, params byte[][] extraObjects) => PdfWithTrailer(objects, string.Empty, extraObjects);

    /// <summary>As <see cref="Pdf(List{byte[]}, byte[][])"/>, with extra trailer entries ("/Info 6 0 R").</summary>
    public static byte[] PdfWithTrailer(List<byte[]> objects, string trailerEntries, params byte[][] extraObjects)
    {
        using var pdf = new MemoryStream();
        void Write(string text) => pdf.Write(Latin1(text));

        var all = objects.Concat(extraObjects).ToList();
        Write("%PDF-1.7\n");
        var offsets = new List<long>();
        for (var i = 0; i < all.Count; i++)
        {
            offsets.Add(pdf.Length);
            Write($"{i + 1} 0 obj\n");
            pdf.Write(all[i]);
            Write("\nendobj\n");
        }

        var xref = pdf.Length;
        Write($"xref\n0 {all.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Write($"{offset:D10} 00000 n \n");
        }

        Write($"trailer\n<< /Size {all.Count + 1} /Root 1 0 R {trailerEntries} >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    /// <summary>Inserts bytes between the last part of a ZIP and its central directory, and fixes the directory offset.</summary>
    public static byte[] InsertBeforeCentralDirectory(byte[] zip, byte[] hidden)
    {
        var end = zip.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        var directory = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(end + 16));
        byte[] result = [.. zip[..directory], .. hidden, .. zip[directory..]];
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(end + hidden.Length + 16), (uint)(directory + hidden.Length));
        return result;
    }

    /// <summary>
    /// A ZIP holding one stored file, made to be appended after <paramref name="prefixLength"/> bytes of another file:
    /// its offsets count from the start of the combined file, and <paramref name="comment"/> becomes its archive comment.
    /// </summary>
    public static byte[] ZipToAppend(int prefixLength, string name, byte[] content, byte[] comment)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            entry.Write(content);
        }

        var bytes = stream.ToArray();
        var end = bytes.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        var directory = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(end + 16));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(directory + 42), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(directory + 42)) + (uint)prefixLength);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(end + 16), (uint)(directory + prefixLength));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(end + 20), (ushort)comment.Length);
        return [.. bytes, .. comment];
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
