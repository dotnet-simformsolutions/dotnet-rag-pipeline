using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Parser.Parts;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace RagPoc.Infrastructure.Documents;

/// <summary>
/// Reads the text layer of a PDF with PdfPig, page by page in reading order. PDFs store text as positioned
/// lines, so lines that continue a sentence are re-joined (and words hyphenated across lines are mended);
/// otherwise every line would become its own "sentence" during chunking.
/// Parsing is strict (no repair of damaged files), and PDFs carrying active content are refused: JavaScript, actions
/// that launch programs, open other files or submit data, embedded files, multimedia and XFA forms.
/// Before any page is laid out, the work it needs is bounded (<see cref="PdfContentBudget"/>), because a small PDF can
/// expand to gigabytes of content; the extracted text is capped like a Word document's.
/// </summary>
internal sealed class PdfDocumentReader : IDocumentReader
{
    internal const string EncryptedMessage = "This PDF is encrypted or password-protected. Remove the protection and upload it again.";

    internal const string ActiveContentMessage =
        "This PDF contains active content (JavaScript, actions that launch programs or send data, embedded files or XFA forms). It was rejected for safety.";

    internal const string TooLargeMessage =
        "This PDF is too large or too complex to index: its pages expand to more text or drawing instructions than this demo reads.";

    /// <summary>Most extracted text kept (about 2,000 pages), the same cap as for Word documents.</summary>
    internal const int MaxTextCharacters = DocxDocumentReader.MaxTextCharacters;

    /// <summary>Largest size one compressed stream (a font, page content, an object stream) may expand to.</summary>
    internal const long MaxStreamBytes = 32 * 1024 * 1024;

    /// <summary>Largest size all compressed streams other than images may expand to together.</summary>
    internal const long MaxDecodedBytes = 512 * 1024 * 1024;

    /// <summary>Action types that run code, start programs, open other or embedded files, play media or send data somewhere.</summary>
    private static readonly HashSet<string> DangerousActions = new(StringComparer.Ordinal)
    {
        "JavaScript", "Launch", "ImportData", "SubmitForm", "RichMediaExecute", "GoToE", "GoToR", "Rendition", "Sound", "Movie",
    };

    /// <summary>Entries that only exist to hold scripts, automatic actions, embedded files or XFA forms.</summary>
    private static readonly string[] ActiveKeys = ["JS", "JavaScript", "AA", "EF", "EmbeddedFiles", "XFA", "RichMediaContent"];

    /// <summary>Annotation types that carry files or play media.</summary>
    private static readonly HashSet<string> ActiveSubtypes = new(StringComparer.Ordinal) { "FileAttachment", "RichMedia", "Movie", "Sound", "Screen" };

    public string Format => "PDF";

    public IReadOnlyList<string> Extensions { get; } = [".pdf"];

    public Task<DocumentContent> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            using var pdf = PdfDocument.Open(stream, ParsingOptions.LenientParsingOff);
            if (pdf.IsEncrypted)
            {
                throw DocumentRejection.Create(EncryptedMessage);
            }

            ScanObjects(pdf, cancellationToken);
            PdfContentBudget.Check(pdf, cancellationToken);

            // The page count in the file is not trusted for sizing: it is just a number the file states.
            var pages = new List<string>();
            long characters = 0;
            foreach (var page in pdf.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = Reflow(ContentOrderTextExtractor.GetText(page));
                characters += text.Length + 2;
                if (characters > MaxTextCharacters)
                {
                    throw DocumentRejection.Create(TooLargeMessage);
                }

                pages.Add(text);
            }

            var title = pdf.Information.Title?.Trim();
            return Task.FromResult(new DocumentContent(
                string.Join("\n\n", pages.Where(p => p.Length > 0)),
                string.IsNullOrWhiteSpace(title) ? null : title,
                pdf.NumberOfPages));
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !DocumentRejection.Is(ex))
        {
            // PdfPig throws many specific exception types (encrypted, malformed xref, bad font…); the user needs one answer.
            throw new InvalidDataException("This PDF could not be read. It may be damaged or password-protected.", ex);
        }
    }

    /// <summary>
    /// Visits every object the cross-reference table lists, rather than only the usual places (catalog, pages,
    /// annotations): an action can also hang off an outline item, a page's additional actions, a form field or another
    /// action's "Next" chain. Each object is visited once and references are not followed, so the scan is linear in the
    /// size of the file and a chain that refers back to itself can't make it loop.
    /// It also checks that no compressed stream other than an image expands to more than PdfPig should decode.
    /// </summary>
    private static void ScanObjects(PdfDocument pdf, CancellationToken cancellationToken)
    {
        var scanner = pdf.Structure.TokenScanner;
        long decoded = 0;
        var visited = 0;

        foreach (var reference in pdf.Structure.CrossReferenceTable.ObjectOffsets.Keys)
        {
            if (++visited % 256 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var value = scanner.Get(reference)?.Data;
            if (value is null)
            {
                continue;
            }

            if (HasActiveContent(value, scanner))
            {
                throw DocumentRejection.Create(ActiveContentMessage);
            }

            if (value is StreamToken stream && Resolve<NameToken>(stream.StreamDictionary, "Subtype", scanner)?.Data != "Image")
            {
                var length = PdfStreams.DecodedLength(stream, Math.Min(MaxStreamBytes, MaxDecodedBytes - decoded), scanner)
                    ?? throw DocumentRejection.Create(TooLargeMessage);
                decoded += length;
            }
        }
    }

    /// <summary>
    /// Walks one object's direct values (nested dictionaries and arrays) without recursion, looking for active entries,
    /// dangerous action types and media annotations.
    /// </summary>
    private static bool HasActiveContent(IToken value, IPdfTokenScanner scanner)
    {
        var pending = new Stack<IToken>();
        pending.Push(value);
        while (pending.Count > 0)
        {
            switch (pending.Pop())
            {
                case StreamToken stream:
                    pending.Push(stream.StreamDictionary);
                    break;

                case ArrayToken array:
                    foreach (var item in array.Data)
                    {
                        pending.Push(item);
                    }

                    break;

                case DictionaryToken dictionary:
                    if (ActiveKeys.Any(dictionary.Data.ContainsKey)
                        || (Resolve<NameToken>(dictionary, "S", scanner)?.Data is { } action && DangerousActions.Contains(action))
                        || (Resolve<NameToken>(dictionary, "Subtype", scanner)?.Data is { } subtype && ActiveSubtypes.Contains(subtype)))
                    {
                        return true;
                    }

                    foreach (var item in dictionary.Data.Values)
                    {
                        pending.Push(item);
                    }

                    break;
            }
        }

        return false;
    }

    /// <summary>Reads a dictionary entry, following an indirect reference ("12 0 R") to the object it points at.</summary>
    private static T? Resolve<T>(DictionaryToken dictionary, string key, IPdfTokenScanner scanner)
        where T : class, IToken =>
        dictionary.Data.TryGetValue(key, out var token) && DirectObjectFinder.TryGet(token, scanner, out T? value) ? value : null;

    /// <summary>Joins wrapped lines back into paragraphs; keeps real line breaks (after punctuation, before capitals, blank lines).</summary>
    internal static string Reflow(string pageText)
    {
        var lines = pageText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.Trim()).ToList();
        var result = new StringBuilder();

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            result.Append(line);
            if (i == lines.Count - 1)
            {
                break;
            }

            var next = lines[i + 1];
            var continues = line.Length > 0 && next.Length > 0 && !".!?:;".Contains(line[^1], StringComparison.Ordinal)
                            && (char.IsLower(next[0]) || char.IsDigit(next[0]));

            if (continues && line[^1] == '-' && line.Length > 1 && char.IsLetter(line[^2]) && char.IsLower(next[0]))
            {
                result.Length--; // "docu-" + "ment" → "document"
            }
            else
            {
                result.Append(continues ? ' ' : '\n');
            }
        }

        return result.ToString().Trim();
    }
}
