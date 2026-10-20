using System.IO.Compression;
using System.Text;
using System.Xml;

namespace RagPoc.Infrastructure.Documents;

/// <summary>
/// Reads Word (.docx) files without any Office dependency: a .docx is a ZIP archive whose body lives in
/// <c>word/document.xml</c>. Paragraphs become lines; the title comes from the document properties or the
/// first "Title" / "Heading 1" paragraph.
/// The upload limit only applies to the compressed file, so the reader also guards against "zip bombs": small
/// files whose XML decompresses to gigabytes.
/// </summary>
internal sealed class DocxDocumentReader : IDocumentReader
{
    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    /// <summary>Largest decompressed size accepted for one XML part.</summary>
    internal const long MaxEntryBytes = 50 * 1024 * 1024;

    /// <summary>Real Word XML compresses roughly 5–20×; far beyond that the file was crafted to expand.</summary>
    internal const int MaxCompressionRatio = 100;

    /// <summary>Most extracted text kept (about 2,000 pages).</summary>
    internal const int MaxTextCharacters = 5_000_000;

    // Kept as is by the catch below, which rewords every other read failure as "damaged".
    internal const string TooLargeMessage = "This Word document is too large to index.";

    // The size in a ZIP header can lie, so the XML reader also stops after this many characters, however the entry is labelled.
    private static readonly XmlReaderSettings XmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxEntryBytes,
    };

    public string Format => "Word";

    public IReadOnlyList<string> Extensions { get; } = [".docx"];

    public Task<DocumentContent> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var body = archive.GetEntry("word/document.xml")
                ?? throw new InvalidDataException("This file is not a valid Word document.");

            var (text, headingTitle) = ReadBody(body, cancellationToken);
            var title = ReadPropertiesTitle(archive) ?? headingTitle;
            return Task.FromResult(new DocumentContent(text, title));
        }
        catch (Exception ex) when (ex is XmlException || (ex is InvalidDataException && ex.Message != TooLargeMessage))
        {
            // ZIP and XML errors both mean a damaged (or mislabelled) file; report one friendly message.
            throw new InvalidDataException("This Word document could not be read. It may be damaged or not a real .docx file.", ex);
        }
    }

    /// <summary>Rejects an entry whose declared size, or compression ratio, is beyond what a real document needs.</summary>
    internal static void EnsureReasonableSize(ZipArchiveEntry entry)
    {
        var ratio = entry.CompressedLength == 0 ? 0 : entry.Length / entry.CompressedLength;
        if (entry.Length > MaxEntryBytes || ratio > MaxCompressionRatio)
        {
            throw new InvalidDataException(TooLargeMessage);
        }
    }

    private static XmlReader OpenXml(ZipArchiveEntry entry)
    {
        EnsureReasonableSize(entry);
        return XmlReader.Create(entry.Open(), XmlSettings);
    }

    private static (string Text, string? HeadingTitle) ReadBody(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        using var xml = OpenXml(entry);
        var text = new StringBuilder();
        var paragraph = new StringBuilder();
        var inText = false;
        var isTitleParagraph = false;
        string? headingTitle = null;

        while (xml.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (xml.NodeType)
            {
                case XmlNodeType.Element when xml.NamespaceURI == WordNamespace:
                    switch (xml.LocalName)
                    {
                        case "t":
                            inText = !xml.IsEmptyElement;
                            break;
                        case "tab":
                            paragraph.Append('\t');
                            break;
                        case "br" or "cr":
                            paragraph.Append('\n');
                            break;
                        case "pStyle":
                            var style = xml.GetAttribute("val", WordNamespace) ?? string.Empty;
                            isTitleParagraph = style is "Title" or "Heading1";
                            break;
                    }

                    break;

                case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace when inText:
                    paragraph.Append(xml.Value);
                    break;

                case XmlNodeType.EndElement when xml.NamespaceURI == WordNamespace && xml.LocalName == "t":
                    inText = false;
                    break;

                case XmlNodeType.EndElement when xml.NamespaceURI == WordNamespace && xml.LocalName == "p":
                    var line = paragraph.ToString().Trim();
                    if (line.Length > 0)
                    {
                        if (text.Length + line.Length > MaxTextCharacters)
                        {
                            throw new InvalidDataException(TooLargeMessage);
                        }

                        text.Append(line).Append('\n');
                        if (isTitleParagraph)
                        {
                            headingTitle ??= line;
                        }
                    }

                    paragraph.Clear();
                    isTitleParagraph = false;
                    break;
            }
        }

        return (text.ToString(), headingTitle);
    }

    private static string? ReadPropertiesTitle(ZipArchive archive)
    {
        var entry = archive.GetEntry("docProps/core.xml");
        if (entry is null)
        {
            return null;
        }

        using var xml = OpenXml(entry);
        while (xml.Read())
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "title")
            {
                var title = xml.ReadElementContentAsString().Trim();
                return title.Length > 0 ? title : null;
            }
        }

        return null;
    }
}
