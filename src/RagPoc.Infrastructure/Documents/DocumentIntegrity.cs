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
        var offset = CrossReferenceOffset(data, end);
        if (offset < 0)
        {
            throw DocumentRejection.Create("This PDF is damaged: its internal index points to the wrong place.");
        }

        // An edited PDF has one section per revision, each ending in "%%EOF", and the final index belongs to the last one.
        // An index that points back before the previous "%%EOF" means the last section is not a revision at all: data was
        // appended after the real end and closed with a copied "startxref … %%EOF" so that the file still opens.
        // Linearized ("fast web view") files are the exception: their final index is the first-page index near the start,
        // and its /Prev entry points on to the main index, which is in the last section.
        var previousEnd = data[..end].LastIndexOf("%%EOF"u8);
        if (previousEnd >= 0 && offset < previousEnd && PreviousIndexOffset(data, offset) < previousEnd)
        {
            throw DocumentRejection.Create(AppendedDataMessage("PDF"));
        }
    }

    /// <summary>
    /// The /Prev offset in the trailer (classic table) or dictionary (index stream) of the index at <paramref name="offset"/>,
    /// or -1 when there is none.
    /// </summary>
    private static long PreviousIndexOffset(ReadOnlySpan<byte> data, long offset)
    {
        var section = data[(int)offset..];
        var trailerEnd = section.IndexOf("startxref"u8);
        var streamStart = section.IndexOf("stream"u8);
        var end = (trailerEnd, streamStart) switch
        {
            ( < 0, < 0) => section.Length,
            ( < 0, _) => streamStart,
            (_, < 0) => trailerEnd,
            _ => Math.Min(trailerEnd, streamStart),
        };

        var prev = section[..end].LastIndexOf("/Prev"u8);
        if (prev < 0)
        {
            return -1;
        }

        var value = section[(prev + "/Prev".Length)..end];
        value = value[Math.Max(0, value.IndexOfAnyExcept(PdfPadding))..];
        return Utf8Parser.TryParse(value, out long previous, out _) ? previous : -1;
    }

    /// <summary>The offset in the last "startxref", or -1 when it is missing or does not point at a cross-reference section.</summary>
    private static long CrossReferenceOffset(ReadOnlySpan<byte> data, int endMarker)
    {
        var keyword = data[..endMarker].LastIndexOf("startxref"u8);
        if (keyword < 0)
        {
            return -1;
        }

        var between = data[(keyword + "startxref".Length)..endMarker];
        var first = between.IndexOfAnyExcept(PdfPadding);
        if (first < 0)
        {
            return -1;
        }

        var digits = between[first..(between.LastIndexOfAnyExcept(PdfPadding) + 1)];
        if (!Utf8Parser.TryParse(digits, out long offset, out var consumed) || consumed != digits.Length || offset <= 0 || offset >= keyword)
        {
            return -1;
        }

        // A classic table starts with "xref"; a cross-reference stream is an object: "12 0 obj".
        var target = data[(int)offset..];
        return target.StartsWith("xref"u8) || ObjectHeader().IsMatch(Encoding.ASCII.GetString(target[..Math.Min(target.Length, 32)]))
            ? offset
            : -1;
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

        // The end record says where the central directory (the archive's index) starts and how long it is. ZIP readers
        // only follow that index, so bytes in a gap between the parts, or between the last part and the index, are
        // invisible to them: the parts must fill the archive exactly, up to the index, and the index must end at the record.
        var entryCount = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(record + 10, 2));
        var directorySize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(record + 12, 4));
        var directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(record + 16, 4));
        if (entryCount == ushort.MaxValue || directorySize == uint.MaxValue || directoryOffset == uint.MaxValue)
        {
            return; // ZIP64 values; never needed for files within the upload limit, and checked by the ZIP reader itself.
        }

        if ((long)directoryOffset + directorySize != record || !PartsFillArchive(data, (int)directoryOffset, record, entryCount))
        {
            throw DocumentRejection.Create(HiddenDataMessage("Word document"));
        }
    }

    /// <summary>
    /// True when the parts the central directory lists sit back to back from the start of the file to the directory.
    /// Each part is its local header, its compressed data and, when bit 3 of its flags is set, a data descriptor
    /// (12–24 bytes, depending on the optional signature and 64-bit sizes).
    /// </summary>
    private static bool PartsFillArchive(ReadOnlySpan<byte> data, int directoryOffset, int directoryEnd, int entryCount)
    {
        var parts = new List<(long Start, long DataEnd, bool HasDescriptor)>(entryCount);
        var position = directoryOffset;
        for (var i = 0; i < entryCount; i++)
        {
            if (position + 46 > directoryEnd || !data.Slice(position, 4).SequenceEqual("PK\u0001\u0002"u8))
            {
                return false;
            }

            var flags = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(position + 8, 2));
            var compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(position + 20, 4));
            var localOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(position + 42, 4));
            var directoryNameLength = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(position + 28, 2));
            position += 46 + directoryNameLength
                        + BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(position + 30, 2))
                        + BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(position + 32, 2));

            if (localOffset + 30L > directoryOffset || !data.Slice((int)localOffset, 4).SequenceEqual("PK\u0003\u0004"u8))
            {
                return false;
            }

            var localHeaderEnd = localOffset + 30L
                                 + BinaryPrimitives.ReadUInt16LittleEndian(data.Slice((int)localOffset + 26, 2))
                                 + BinaryPrimitives.ReadUInt16LittleEndian(data.Slice((int)localOffset + 28, 2));
            parts.Add((localOffset, localHeaderEnd + compressedSize, (flags & 0x0008) != 0));
        }

        if (position != directoryEnd)
        {
            return false;
        }

        parts.Sort((a, b) => a.Start.CompareTo(b.Start));
        long expectedStart = 0;
        foreach (var (start, dataEnd, hasDescriptor) in parts)
        {
            if (start != expectedStart)
            {
                return false;
            }

            expectedStart = dataEnd;
            if (hasDescriptor)
            {
                expectedStart = DescriptorEnd(data, dataEnd);
                if (expectedStart < 0)
                {
                    return false;
                }
            }
        }

        return expectedStart == directoryOffset;
    }

    /// <summary>Where a data descriptor that starts at <paramref name="start"/> ends: 12 or 20 bytes, plus 4 for a signature.</summary>
    private static long DescriptorEnd(ReadOnlySpan<byte> data, long start)
    {
        var hasSignature = start + 4 <= data.Length && data.Slice((int)start, 4).SequenceEqual("PK\u0007\u0008"u8);
        var length = hasSignature ? 16 : 12;

        // 64-bit sizes make it 8 bytes longer; the next part (or the directory) then starts after it.
        if (start + length + 8 + 4 <= data.Length && !IsRecordStart(data[(int)(start + length)..]) && IsRecordStart(data[(int)(start + length + 8)..]))
        {
            length += 8;
        }

        return start + length <= data.Length ? start + length : -1;
    }

    private static bool IsRecordStart(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && (data[..4].SequenceEqual("PK\u0003\u0004"u8) || data[..4].SequenceEqual("PK\u0001\u0002"u8));

    private static void ValidateText(ReadOnlySpan<byte> data, string extension)
    {
        // UTF-32 starts with what looks like a UTF-16 byte-order mark followed by two zero bytes.
        if (data.StartsWith(Utf32LittleEndianBom) || data.StartsWith(Utf32BigEndianBom))
        {
            throw DocumentRejection.Create(InvalidTextMessage);
        }

        // Binary data (executables, archives) is full of NULs and control characters that text never contains. The rule
        // applies anywhere in the file, not just at the start, so binary data appended to a text file is rejected too.
        if (data.StartsWith(Utf16LittleEndianBom) || data.StartsWith(Utf16BigEndianBom))
        {
            // UTF-16 text announces itself with a byte-order mark; it must then decode cleanly, and is checked after decoding.
            var encoding = new UnicodeEncoding(bigEndian: data[0] == 0xFE, byteOrderMark: true, throwOnInvalidBytes: true);
            string text;
            try
            {
                text = encoding.GetString(data[2..]);
            }
            catch (Exception ex) when (ex is DecoderFallbackException or ArgumentException)
            {
                throw DocumentRejection.Create(InvalidTextMessage);
            }

            if (text.AsSpan().IndexOfAny(BinaryCharacters) >= 0)
            {
                throw Mismatch(extension);
            }

            return;
        }

        // In UTF-8 these characters are single bytes that never occur inside a multi-byte character, so bytes are checked.
        if (data.IndexOfAny(BinaryBytes) >= 0)
        {
            throw Mismatch(extension);
        }

        if (!Utf8.IsValid(data))
        {
            throw DocumentRejection.Create(InvalidTextMessage);
        }
    }

    /// <summary>
    /// Control characters that don't occur in text. Tab, line feed, vertical tab, form feed and carriage return are text;
    /// so are SUB (an old end-of-file marker) and ESC (colour codes in log files).
    /// </summary>
    private const string BinaryControlCharacters =
        "\u0000\u0001\u0002\u0003\u0004\u0005\u0006\u0007\u0008\u000E\u000F\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001C\u001D\u001E\u001F";

    private static readonly SearchValues<char> BinaryCharacters = SearchValues.Create(BinaryControlCharacters);

    private static readonly SearchValues<byte> BinaryBytes = SearchValues.Create(BinaryControlCharacters.Select(c => (byte)c).ToArray());

    private static ReadOnlySpan<byte> Utf32LittleEndianBom => [0xFF, 0xFE, 0x00, 0x00];

    private static ReadOnlySpan<byte> Utf32BigEndianBom => [0x00, 0x00, 0xFE, 0xFF];

    private const string InvalidTextMessage =
        "This file is not valid UTF-8 text: it may be damaged or use an old encoding. Save it as UTF-8 and upload it again.";

    private static string HiddenDataMessage(string kind) =>
        $"This {kind} has extra data hidden inside it, outside its parts. It was rejected because content can be smuggled this way.";

    private static string AppendedDataMessage(string kind) =>
        $"This {kind} has extra data hidden after its end. It was rejected because content can be smuggled this way.";

    private static InvalidDataException Mismatch(string extension) =>
        DocumentRejection.Create($"The file's content doesn't match its \"{extension}\" extension.");
}
