using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Chunking;
using RagPoc.Core.Models;

namespace RagPoc.Infrastructure.Documents;

/// <summary>Picks the right reader for a file by its extension, then cleans the text and works out a title.</summary>
public sealed partial class DocumentTextExtractor : IDocumentTextExtractor
{
    private readonly FrozenDictionary<string, IDocumentReader> _readers;

    public DocumentTextExtractor()
        : this(
        [
            new PdfDocumentReader(),
            new DocxDocumentReader(),
            new PlainTextDocumentReader("Markdown", ".md", ".markdown"),
            new PlainTextDocumentReader("Text", ".txt", ".log"),
            new HtmlDocumentReader(),
            new CsvDocumentReader(),
        ])
    {
    }

    internal DocumentTextExtractor(IEnumerable<IDocumentReader> readers)
    {
        var list = readers.ToList();
        _readers = list
            .SelectMany(reader => reader.Extensions.Select(extension => (extension, reader)))
            .ToFrozenDictionary(x => x.extension, x => x.reader, StringComparer.OrdinalIgnoreCase);
        SupportedExtensions = list.SelectMany(r => r.Extensions).ToList();
    }

    public IReadOnlyList<string> SupportedExtensions { get; }

    public bool CanExtract(string fileName) => _readers.ContainsKey(Path.GetExtension(fileName));

    public async Task<ExtractedDocument> ExtractAsync(Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        if (!_readers.TryGetValue(Path.GetExtension(fileName), out var reader))
        {
            throw new NotSupportedException(
                $"\"{Path.GetExtension(fileName)}\" files are not supported. Use one of: {string.Join(", ", SupportedExtensions)}.");
        }

        if (content.CanSeek)
        {
            await EnsureContentMatchesExtensionAsync(content, Path.GetExtension(fileName), cancellationToken);
            return await ExtractAsync(reader, content, fileName, cancellationToken);
        }

        // ZIP (.docx) and PDF parsing need random access; browser upload streams are forward-only.
        await using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        buffer.Position = 0;
        await EnsureContentMatchesExtensionAsync(buffer, Path.GetExtension(fileName), cancellationToken);
        return await ExtractAsync(reader, buffer, fileName, cancellationToken);
    }

    /// <summary>
    /// The extension is chosen by whoever uploads the file, so the first bytes are checked too: a PDF must carry the
    /// PDF header, a .docx must be a ZIP archive, and text formats must not contain binary data. A renamed executable
    /// or archive is rejected before any parser sees it.
    /// </summary>
    private static async Task EnsureContentMatchesExtensionAsync(Stream stream, string extension, CancellationToken cancellationToken)
    {
        var start = stream.Position;
        var head = new byte[Math.Min(SignatureBytes, stream.Length - start)];
        await stream.ReadExactlyAsync(head, cancellationToken);
        stream.Position = start;

        var matches = extension.ToLowerInvariant() switch
        {
            ".pdf" => head.AsSpan(0, Math.Min(head.Length, 1024)).IndexOf("%PDF-"u8) >= 0,
            ".docx" => head.AsSpan().StartsWith("PK\u0003\u0004"u8),
            _ => IsText(head),
        };

        if (!matches)
        {
            throw new InvalidDataException($"The file's content doesn't match its \"{extension}\" extension.");
        }
    }

    /// <summary>Text has no NUL bytes, except UTF-16 / UTF-32 text, which announces itself with a byte-order mark.</summary>
    private static bool IsText(ReadOnlySpan<byte> head) =>
        head.StartsWith(Utf16LittleEndianBom) || head.StartsWith(Utf16BigEndianBom) || head.IndexOf((byte)0) < 0;

    private static ReadOnlySpan<byte> Utf16LittleEndianBom => [0xFF, 0xFE];

    private static ReadOnlySpan<byte> Utf16BigEndianBom => [0xFE, 0xFF];

    private const int SignatureBytes = 8 * 1024;

    private static async Task<ExtractedDocument> ExtractAsync(IDocumentReader reader, Stream stream, string fileName, CancellationToken cancellationToken)
    {
        var result = await reader.ReadAsync(stream, cancellationToken);
        var text = Clean(result.Text);

        if (text.Length == 0)
        {
            throw new InvalidDataException(reader.Format == "PDF"
                ? "No text was found in this PDF. It is probably a scanned image; OCR is not part of this demo."
                : "The file does not contain any text.");
        }

        var title = result.Title ?? MarkdownHeading(text) ?? TitleFromFileName(fileName);
        return new ExtractedDocument(title, text, reader.Format, result.PageCount);
    }

    /// <summary>Removes control characters and runs of spaces, then applies the standard ingestion normalisation.</summary>
    private static string Clean(string text)
    {
        var cleaned = ControlCharacters().Replace(text, string.Empty);
        cleaned = RepeatedSpaces().Replace(cleaned, " ");
        cleaned = SpacesAroundLineBreaks().Replace(cleaned, "\n");
        return TextNormalizer.Normalize(cleaned);
    }

    private static string? MarkdownHeading(string text)
    {
        var firstLine = text.AsSpan(0, Math.Min(text.Length, 300)).ToString().Split('\n')[0].Trim();
        return firstLine.StartsWith("# ", StringComparison.Ordinal) ? firstLine[2..].Trim() : null;
    }

    /// <summary>"remote_work-policy-2026.pdf" → "Remote work policy 2026".</summary>
    private static string TitleFromFileName(string fileName)
    {
        var name = FileNameSeparators().Replace(Path.GetFileNameWithoutExtension(fileName), " ").Trim();
        if (name.Length == 0)
        {
            return "Untitled document";
        }

        return name.Any(char.IsUpper) ? name : char.ToUpper(name[0], CultureInfo.InvariantCulture) + name[1..];
    }

    [GeneratedRegex(@"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F�]")]
    private static partial Regex ControlCharacters();

    [GeneratedRegex(@"[ \t ]{2,}")]
    private static partial Regex RepeatedSpaces();

    [GeneratedRegex(@"[ \t]*\n[ \t]*")]
    private static partial Regex SpacesAroundLineBreaks();

    [GeneratedRegex(@"[\s_\-]+")]
    private static partial Regex FileNameSeparators();
}
