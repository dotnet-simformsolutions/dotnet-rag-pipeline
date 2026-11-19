using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using System.Xml;

namespace RagPoc.Infrastructure.Documents;

/// <summary>
/// Reads Word (.docx) files without any Office dependency: a .docx is a ZIP archive whose body lives in
/// <c>word/document.xml</c>. Paragraphs become lines, headings become Markdown headings, and table rows become
/// self-describing sentences; the title comes from the document properties or the first "Title" / "Heading 1" paragraph.
/// Headers, footers, footnotes and comments are not read.
/// Before reading, the whole package is checked: every part must decompress to its declared size with a matching
/// checksum (.NET does not verify ZIP checksums itself), and active or external content (macros, ActiveX, embedded
/// programs, remote templates, DDE and include fields) is refused. The upload limit only applies to the compressed file, so the reader also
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
            var parts = ValidatePackage(archive, cancellationToken);

            var body = parts.GetValueOrDefault("word/document.xml")
                ?? throw new InvalidDataException("This file is not a valid Word document.");

            var (text, headingTitle) = ReadBody(body, cancellationToken);
            var title = ReadPropertiesTitle(parts.GetValueOrDefault("docProps/core.xml")) ?? headingTitle;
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
    /// and no active or external content. Returns the parts by name; OPC part names are case-insensitive.
    /// </summary>
    private static Dictionary<string, ZipArchiveEntry> ValidatePackage(ZipArchive archive, CancellationToken cancellationToken)
    {
        var parts = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Two parts with the same name are ambiguous: tools may disagree about which one is "the" document.
            if (!parts.TryAdd(entry.FullName, entry))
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

        if (!parts.TryGetValue("[Content_Types].xml", out var contentTypes) || !parts.ContainsKey("word/document.xml"))
        {
            throw new InvalidDataException("Required parts of the Word package are missing.");
        }

        // A macro-enabled document (.docm) renamed to .docx still declares its macro content type. The XML is parsed, so
        // character references ("macro&#69;nabled") can't hide it, and the declared types count whatever a part is named.
        EnsureNoActiveContentTypes(contentTypes);

        foreach (var (name, entry) in parts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
            {
                EnsureNoActiveRelationships(entry);
            }
            else if (name.StartsWith("word/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                EnsureNoActiveFields(entry);
            }
        }

        return parts;
    }

    /// <summary>Macros, ActiveX controls and embedded OLE programs. (Embedded charts are .xlsx parts and stay allowed.)</summary>
    private static bool IsActiveContent(string partName) =>
        partName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)
        || partName.EndsWith("vbaData.xml", StringComparison.OrdinalIgnoreCase)
        || partName.Contains("/activeX/", StringComparison.OrdinalIgnoreCase)
        || (partName.Contains("/embeddings/", StringComparison.OrdinalIgnoreCase) && partName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase));

    /// <summary>Content types of macro projects, ActiveX controls and OLE objects, and the macro-enabled document types.</summary>
    private static bool IsActiveContentType(string contentType) =>
        contentType.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("vbaProject", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("vbaData", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("activeX", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("oleObject", StringComparison.OrdinalIgnoreCase);

    /// <summary>Relationship types that attach macros, ActiveX controls or OLE objects, wherever the target part is.</summary>
    private static readonly string[] ActiveRelationshipTypes = ["/vbaProject", "/wordVbaData", "/control", "/activeXControlBinary", "/oleObject"];

    /// <summary>
    /// Field codes that make Word run a program (DDE) or fetch content from another file or address when the document is
    /// opened or its fields are updated.
    /// </summary>
    private static readonly HashSet<string> ActiveFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "DDE", "DDEAUTO", "INCLUDEPICTURE", "INCLUDETEXT", "LINK", "IMPORT",
    };

    private static void EnsureNoActiveContentTypes(ZipArchiveEntry contentTypes)
    {
        using var xml = OpenXml(contentTypes);
        while (xml.Read())
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName is "Default" or "Override"
                && IsActiveContentType(xml.GetAttribute("ContentType") ?? string.Empty))
            {
                throw DocumentRejection.Create(ActiveContentMessage);
            }
        }
    }

    /// <summary>
    /// Macro, ActiveX and OLE relationships are refused whatever the part is called. Hyperlinks to web pages are normal;
    /// any other relationship that points outside the file (a remote template, a linked OLE object, an external frame)
    /// makes Word fetch content when the document is opened, so it is refused.
    /// </summary>
    private static void EnsureNoActiveRelationships(ZipArchiveEntry relationships)
    {
        using var xml = OpenXml(relationships);
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "Relationship")
            {
                continue;
            }

            var type = xml.GetAttribute("Type") ?? string.Empty;
            if (ActiveRelationshipTypes.Any(t => type.EndsWith(t, StringComparison.OrdinalIgnoreCase)))
            {
                throw DocumentRejection.Create(ActiveContentMessage);
            }

            if (string.Equals(xml.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)
                && !type.EndsWith("/hyperlink", StringComparison.OrdinalIgnoreCase))
            {
                throw DocumentRejection.Create(ExternalContentMessage);
            }
        }
    }

    /// <summary>
    /// Looks at the field codes in a part: simple fields (<c>w:fldSimple w:instr</c>) and complex fields, whose code is
    /// spread over the <c>w:instrText</c> runs between a "begin" and a "separate" or "end" field character.
    /// </summary>
    private static void EnsureNoActiveFields(ZipArchiveEntry part)
    {
        using var xml = OpenXml(part);
        var instruction = new StringBuilder();
        var inInstruction = false;
        while (xml.Read())
        {
            switch (xml.NodeType)
            {
                case XmlNodeType.Element when xml.NamespaceURI == WordNamespace && xml.LocalName == "fldSimple":
                    CheckField(xml.GetAttribute("instr", WordNamespace));
                    break;

                // Any field character ends the code collected so far: "begin" starts a new field, "separate" and "end" close it.
                case XmlNodeType.Element when xml.NamespaceURI == WordNamespace && xml.LocalName == "fldChar":
                    CheckField(instruction.ToString());
                    instruction.Clear();
                    break;

                case XmlNodeType.Element when xml.NamespaceURI == WordNamespace && xml.LocalName == "instrText":
                    inInstruction = !xml.IsEmptyElement;
                    break;

                case XmlNodeType.EndElement when xml.NamespaceURI == WordNamespace && xml.LocalName == "instrText":
                    inInstruction = false;
                    break;

                case XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when inInstruction:
                    // Only the first word matters, so a very long code can be checked and dropped.
                    instruction.Append(xml.Value);
                    if (instruction.Length > 64 * 1024)
                    {
                        CheckField(instruction.ToString());
                        instruction.Clear();
                    }

                    break;
            }
        }

        CheckField(instruction.ToString());
    }

    /// <summary>A field's first word is its type: " DDEAUTO c:\\…" is a DDEAUTO field.</summary>
    private static void CheckField(string? code)
    {
        var words = code?.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        if (words is { Length: > 0 } && ActiveFields.Contains(words[0]))
        {
            throw DocumentRejection.Create(ActiveContentMessage);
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

    /// <summary>
    /// Paragraphs become lines. Headings become Markdown headings ("## Parental leave"), so each chunk can be told which
    /// section it belongs to. Tables become one sentence per row that repeats the column names
    /// ("Plan: Business; Price: $12."), as the CSV reader does, so a row keeps its meaning when it ends up in a chunk on its own.
    /// </summary>
    private static (string Text, string? HeadingTitle) ReadBody(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        using var xml = OpenXml(entry);
        var body = new BodyWriter();
        var paragraph = new StringBuilder();
        var inText = false;
        var headingLevel = 0;
        string? headingTitle = null;

        // Only the outermost table is split into rows and cells; a table nested in a cell becomes part of that cell's text.
        var tableDepth = 0;
        var table = new List<List<string>>();
        List<string>? row = null;
        List<string>? cell = null;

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
                            headingLevel = HeadingLevel(xml.GetAttribute("val", WordNamespace));
                            break;
                        case "tbl" when !xml.IsEmptyElement:
                            tableDepth++;
                            break;
                        case "tr" when tableDepth == 1:
                            row = [];
                            if (xml.IsEmptyElement)
                            {
                                table.Add(row);
                            }

                            break;
                        case "tc" when tableDepth == 1 && xml.IsEmptyElement:
                            row?.Add(string.Empty);
                            break;
                        case "tc" when tableDepth == 1:
                            cell = [];
                            break;
                    }

                    break;

                case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace when inText:
                    paragraph.Append(xml.Value);
                    break;

                case XmlNodeType.EndElement when xml.NamespaceURI == WordNamespace:
                    switch (xml.LocalName)
                    {
                        case "t":
                            inText = false;
                            break;

                        case "p":
                            var line = paragraph.ToString().Trim();
                            if (line.Length > 0 && tableDepth > 0)
                            {
                                cell?.Add(line);
                            }
                            else if (line.Length > 0)
                            {
                                body.AppendLine(headingLevel > 0 ? $"{new string('#', headingLevel)} {line}" : line);
                                if (headingLevel == 1)
                                {
                                    headingTitle ??= line;
                                }
                            }

                            paragraph.Clear();
                            headingLevel = 0;
                            break;

                        case "tc" when tableDepth == 1 && cell is not null:
                            row?.Add(string.Join(' ', cell).Replace('\n', ' '));
                            cell = null;
                            break;

                        case "tr" when tableDepth == 1 && row is not null:
                            table.Add(row);
                            row = null;
                            break;

                        case "tbl" when tableDepth > 0:
                            if (--tableDepth == 0)
                            {
                                foreach (var sentence in TableRows(table))
                                {
                                    body.AppendLine(sentence);
                                }

                                table.Clear();
                            }

                            break;
                    }

                    break;
            }
        }

        return (body.ToString(), headingTitle);
    }

    /// <summary>"Title" and "Heading1" are level 1, "Heading2" level 2, …; anything else is not a heading (0).</summary>
    private static int HeadingLevel(string? style) =>
        style switch
        {
            "Title" => 1,
            ['H', 'e', 'a', 'd', 'i', 'n', 'g', var digit] when digit is >= '1' and <= '6' => digit - '0',
            _ => 0,
        };

    /// <summary>
    /// One sentence per row. The first row is taken as the header when the table has more than one row:
    /// "Plan: Business; Price: $12; Storage: 2 TB." Empty cells are left out.
    /// </summary>
    internal static IEnumerable<string> TableRows(IReadOnlyList<List<string>> rows)
    {
        var nonEmpty = rows.Where(r => r.Any(c => c.Length > 0)).ToList();
        if (nonEmpty.Count == 0)
        {
            yield break;
        }

        if (nonEmpty.Count == 1)
        {
            yield return string.Join("; ", nonEmpty[0].Where(c => c.Length > 0)) + ".";
            yield break;
        }

        var header = nonEmpty[0].Select((name, i) => name.Length > 0 ? name : $"Column {i + 1}").ToList();
        foreach (var row in nonEmpty.Skip(1))
        {
            var fields = row
                .Select((value, i) => (Name: i < header.Count ? header[i] : $"Column {i + 1}", Value: value))
                .Where(f => f.Value.Length > 0)
                .Select(f => $"{f.Name}: {f.Value}");
            yield return string.Join("; ", fields) + ".";
        }
    }

    /// <summary>Collects the extracted lines and enforces <see cref="MaxTextCharacters"/>.</summary>
    private sealed class BodyWriter
    {
        private readonly StringBuilder _text = new();

        public void AppendLine(string line)
        {
            if (_text.Length + line.Length > MaxTextCharacters)
            {
                throw DocumentRejection.Create(TooLargeMessage);
            }

            _text.Append(line).Append('\n');
        }

        public override string ToString() => _text.ToString();
    }

    private static string? ReadPropertiesTitle(ZipArchiveEntry? entry)
    {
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
