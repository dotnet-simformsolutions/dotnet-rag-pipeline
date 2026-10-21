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

        // The whole file is needed in memory: the integrity checks look at its end as well as its start, and ZIP (.docx)
        // and PDF parsing need random access, which browser upload streams don't offer. Callers cap the size.
        var buffer = content as MemoryStream;
        if (buffer is null || !buffer.TryGetBuffer(out _))
        {
            buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            buffer.Position = 0;
        }

        try
        {
            buffer.TryGetBuffer(out var bytes);
            DocumentIntegrity.Validate(Path.GetExtension(fileName), bytes.AsSpan((int)buffer.Position));
            return await ExtractAsync(reader, buffer, fileName, cancellationToken);
        }
        finally
        {
            if (!ReferenceEquals(buffer, content))
            {
                await buffer.DisposeAsync();
            }
        }
    }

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

        var title = CleanTitle(result.Title) ?? MarkdownHeading(text) ?? TitleFromFileName(fileName);
        return new ExtractedDocument(title, text, reader.Format, result.PageCount);
    }

    /// <summary>
    /// Titles from file metadata (PDF info, Word properties) are set by whoever made the file and are shown in the UI
    /// and the prompt, so they are cut to one short line with no control characters.
    /// </summary>
    private static string? CleanTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var cleaned = RepeatedSpaces().Replace(ControlCharacters().Replace(LineBreaks().Replace(title, " "), string.Empty), " ").Trim();
        return cleaned.Length switch
        {
            0 => null,
            > MaxTitleLength => cleaned[..MaxTitleLength].TrimEnd() + "…",
            _ => cleaned,
        };
    }

    private const int MaxTitleLength = 200;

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

    [GeneratedRegex(@"[\r\n\t]+")]
    private static partial Regex LineBreaks();
}
