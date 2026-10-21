using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using System.Xml;

namespace RagPoc.Infrastructure.Documents;

/// <summary>
/// Reads Word (.docx) files without any Office dependency: a .docx is a ZIP archive whose body lives in
/// <c>word/document.xml</c>. Paragraphs become lines; the title comes from the document properties or the
/// first "Title" / "Heading 1" paragraph.
/// Before reading, the whole package is checked: every part must decompress to its declared size with a matching
/// checksum (.NET does not verify ZIP checksums itself), and active or external content (macros, ActiveX, embedded
/// programs, remote templates) is refused. The upload limit only applies to the compressed file, so the reader also
/// guards against "zip bombs": small files whose XML decompresses to gigabytes.
/// </summary>
internal sealed class DocxDocumentReader : IDocumentReader
{
    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    /// <summary>Most bytes all parts together may decompress to.</summary>
    internal const long MaxPackageBytes = 2 * MaxEntryBytes;

    /// <summary>Parts below this size are too small to be a zip bomb, however well they compress.</summary>
    private const long RatioCheckThreshold = 1024 * 1024;

    internal const string ActiveContentMessage =
        "This Word document contains macros or other active content (ActiveX controls or embedded programs). Only plain .docx documents are accepted.";

    internal const string ExternalContentMessage =
        "This Word document loads content from outside the file (for example a remote template). It was rejected for safety.";

    /// <summary>Largest decompressed size accepted for one XML part.</summary>
    internal const long MaxEntryBytes = 50 * 1024 * 1024;

    /// <summary>Real Word XML compresses roughly 5–20×; far beyond that the file was crafted to expand.</summary>
    internal const int MaxCompressionRatio = 100;

    /// <summary>Most extracted text kept (about 2,000 pages).</summary>
    internal const int MaxTextCharacters = 5_000_000;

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
            ValidatePackage(archive, cancellationToken);

            var body = archive.GetEntry("word/document.xml")
                ?? throw new InvalidDataException("This file is not a valid Word document.");

            var (text, headingTitle) = ReadBody(body, cancellationToken);
            var title = ReadPropertiesTitle(archive) ?? headingTitle;
            return Task.FromResult(new DocumentContent(text, title));
        }
        catch (Exception ex) when (ex is XmlException || (ex is InvalidDataException && !DocumentRejection.Is(ex)))
        {
            // ZIP, checksum and XML errors all mean a damaged (or mislabelled) file; report one friendly message.
            // Deliberate rejections (too large, active content) keep their own message.
            throw new InvalidDataException("This Word document could not be read. It may be damaged or not a real .docx file.", ex);
        }
    }

    /// <summary>
    /// Checks every part of the package before any of it is used: unique names, sizes, checksums, required parts,
    /// and no active or external content.
    /// </summary>
    private static void ValidatePackage(ZipArchive archive, CancellationToken cancellationToken)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Two parts with the same name are ambiguous: tools may disagree about which one is "the" document.
            if (!names.Add(entry.FullName))
            {
                throw new InvalidDataException($"The package contains the part \"{entry.FullName}\" twice.");
            }

            if (IsActiveContent(entry.FullName))
            {
                throw DocumentRejection.Create(ActiveContentMessage);
            }

            EnsureReasonableSize(entry);
            totalBytes += entry.Length;
            if (totalBytes > MaxPackageBytes)
            {
                throw DocumentRejection.Create(TooLargeMessage);
            }

            VerifyChecksum(entry);
        }

        if (!names.Contains("[Content_Types].xml") || !names.Contains("word/document.xml"))
        {
            throw new InvalidDataException("Required parts of the Word package are missing.");
        }

        // A macro-enabled document (.docm) renamed to .docx still declares its macro content type.
        if (ReadAllText(archive.GetEntry("[Content_Types].xml")!).Contains("macroEnabled", StringComparison.OrdinalIgnoreCase))
        {
            throw DocumentRejection.Create(ActiveContentMessage);
        }

        foreach (var relationships in archive.Entries.Where(e => e.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
        {
            EnsureNoExternalContent(relationships);
        }
    }

    /// <summary>Macros, ActiveX controls and embedded OLE programs. (Embedded charts are .xlsx parts and stay allowed.)</summary>
    private static bool IsActiveContent(string partName) =>
        partName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)
        || partName.EndsWith("vbaData.xml", StringComparison.OrdinalIgnoreCase)
        || partName.Contains("/activeX/", StringComparison.OrdinalIgnoreCase)
        || (partName.Contains("/embeddings/", StringComparison.OrdinalIgnoreCase) && partName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Hyperlinks to web pages are normal. Any other relationship that points outside the file (a remote template,
    /// a linked OLE object, an external frame) makes Word fetch content when the document is opened, so it is refused.
    /// </summary>
    private static void EnsureNoExternalContent(ZipArchiveEntry relationships)
    {
        using var xml = OpenXml(relationships);
        while (xml.Read())
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "Relationship"
                && string.Equals(xml.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)
                && !(xml.GetAttribute("Type") ?? string.Empty).EndsWith("/hyperlink", StringComparison.OrdinalIgnoreCase))
            {
                throw DocumentRejection.Create(ExternalContentMessage);
            }
        }
    }

    /// <summary>
    /// Decompresses a part completely and compares its size and CRC-32 with the values in the archive, which detects
    /// damaged or altered content. The byte count is enforced while reading, because the declared size can lie.
    /// </summary>
    private static void VerifyChecksum(ZipArchiveEntry entry)
    {
        var crc = new Crc32();
        var buffer = new byte[81920];
        long length = 0;

        using var content = entry.Open();
        int read;
        while ((read = content.Read(buffer)) > 0)
        {
            length += read;
            if (length > MaxEntryBytes)
            {
                throw DocumentRejection.Create(TooLargeMessage);
            }

            crc.Append(buffer.AsSpan(0, read));
        }

        if (length != entry.Length || crc.GetCurrentHashAsUInt32() != entry.Crc32)
        {
            throw new InvalidDataException($"The part \"{entry.FullName}\" is damaged: its checksum does not match.");
        }
    }

    private static string ReadAllText(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    /// <summary>Rejects an entry whose declared size, or compression ratio, is beyond what a real document needs.</summary>
    internal static void EnsureReasonableSize(ZipArchiveEntry entry)
    {
        var ratio = entry.CompressedLength == 0 ? 0 : entry.Length / entry.CompressedLength;
        if (entry.Length > MaxEntryBytes || (entry.Length > RatioCheckThreshold && ratio > MaxCompressionRatio))
        {
            throw DocumentRejection.Create(TooLargeMessage);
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
                            throw DocumentRejection.Create(TooLargeMessage);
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
