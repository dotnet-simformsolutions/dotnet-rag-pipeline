using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace RagPoc.Infrastructure.Documents;

/// <summary>
/// Byte-level checks that run before any parser sees an upload. The file must really be what its extension says,
/// be complete, and have nothing hidden after its end: appending a second file (a ZIP, a script) after a valid PDF
/// or Word document is a common way to smuggle content past checks that only look at the start of a file.
/// </summary>
internal static partial class DocumentIntegrity
{
    private const int ZipEndRecordSize = 22;

    /// <summary>Bytes allowed after a PDF's final %%EOF: line endings, spaces and the NUL padding some tools add.</summary>
    private static readonly SearchValues<byte> PdfPadding = SearchValues.Create(" \t\r\n\f\0"u8);

    private static ReadOnlySpan<byte> Utf16LittleEndianBom => [0xFF, 0xFE];

    private static ReadOnlySpan<byte> Utf16BigEndianBom => [0xFE, 0xFF];

    public static void Validate(string extension, ReadOnlySpan<byte> data)
    {
        switch (extension.ToLowerInvariant())
        {
            case ".pdf":
                ValidatePdf(data);
                break;
            case ".docx":
                ValidateZip(data);
                break;
            default:
                ValidateText(data, extension);
                break;
        }
    }

    private static void ValidatePdf(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith("%PDF-"u8))
        {
            throw Mismatch(".pdf");
        }

        // A PDF ends with "%%EOF" (several times when it was edited incrementally; the last one is the real end).
        var end = data.LastIndexOf("%%EOF"u8);
        if (end < 0)
        {
            throw DocumentRejection.Create("This PDF is incomplete or damaged: its end marker is missing.");
        }

        if (data[(end + 5)..].IndexOfAnyExcept(PdfPadding) >= 0)
        {
            throw DocumentRejection.Create(AppendedDataMessage("PDF"));
        }

        // The last "startxref" gives the byte offset of the cross-reference table (or stream) that indexes every
        // object. PDF libraries quietly rebuild a broken index by scanning the file; a damaged file is refused instead.
        if (!CrossReferenceOffsetIsValid(data, end))
        {
            throw DocumentRejection.Create("This PDF is damaged: its internal index points to the wrong place.");
        }
    }

    private static bool CrossReferenceOffsetIsValid(ReadOnlySpan<byte> data, int endMarker)
    {
        var keyword = data[..endMarker].LastIndexOf("startxref"u8);
        if (keyword < 0)
        {
            return false;
        }

        var between = data[(keyword + "startxref".Length)..endMarker];
        var first = between.IndexOfAnyExcept(PdfPadding);
        if (first < 0)
        {
            return false;
        }

        var digits = between[first..(between.LastIndexOfAnyExcept(PdfPadding) + 1)];
        if (!Utf8Parser.TryParse(digits, out long offset, out var consumed) || consumed != digits.Length || offset <= 0 || offset >= keyword)
        {
            return false;
        }

        // A classic table starts with "xref"; a cross-reference stream is an object: "12 0 obj".
        var target = data[(int)offset..];
        return target.StartsWith("xref"u8) || ObjectHeader().IsMatch(Encoding.ASCII.GetString(target[..Math.Min(target.Length, 32)]));
    }

    [GeneratedRegex(@"^\d+\s+\d+\s+obj\b")]
    private static partial Regex ObjectHeader();

    private static void ValidateZip(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith("PK\u0003\u0004"u8))
        {
            throw Mismatch(".docx");
        }

        // A ZIP archive ends with its end-of-central-directory record: 22 bytes plus an optional comment.
        var searchFrom = Math.Max(0, data.Length - (ZipEndRecordSize + ushort.MaxValue));
        var record = data[searchFrom..].LastIndexOf("PK\u0005\u0006"u8);
        if (record < 0 || searchFrom + record + ZipEndRecordSize > data.Length)
        {
            throw DocumentRejection.Create("This Word document is incomplete or damaged.");
        }

        record += searchFrom;
        var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(record + 20, 2));

        // Word never writes an archive comment, so a comment, like bytes after the record, is hidden content.
        if (commentLength > 0 || record + ZipEndRecordSize != data.Length)
        {
            throw DocumentRejection.Create(AppendedDataMessage("Word document"));
        }
    }

    private static void ValidateText(ReadOnlySpan<byte> data, string extension)
    {
        // UTF-16 text announces itself with a byte-order mark; it must then decode cleanly.
        if (data.StartsWith(Utf16LittleEndianBom) || data.StartsWith(Utf16BigEndianBom))
        {
            var encoding = new UnicodeEncoding(bigEndian: data[0] == 0xFE, byteOrderMark: true, throwOnInvalidBytes: true);
            try
            {
                encoding.GetCharCount(data[2..]);
                return;
            }
            catch (DecoderFallbackException)
            {
                throw DocumentRejection.Create(InvalidTextMessage);
            }
        }

        // Anywhere in the file, not just at the start: binary data appended to a text file is rejected too.
        if (data.IndexOf((byte)0) >= 0)
        {
            throw Mismatch(extension);
        }

        if (!Utf8.IsValid(data))
        {
            throw DocumentRejection.Create(InvalidTextMessage);
        }
    }

    private const string InvalidTextMessage =
        "This file is not valid UTF-8 text: it may be damaged or use an old encoding. Save it as UTF-8 and upload it again.";

    private static string AppendedDataMessage(string kind) =>
        $"This {kind} has extra data hidden after its end. It was rejected because content can be smuggled this way.";

    private static InvalidDataException Mismatch(string extension) =>
        DocumentRejection.Create($"The file's content doesn't match its \"{extension}\" extension.");
}
