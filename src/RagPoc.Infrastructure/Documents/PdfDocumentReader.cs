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
/// that launch programs or submit data, embedded files and XFA forms.
/// </summary>
internal sealed class PdfDocumentReader : IDocumentReader
{
    internal const string EncryptedMessage = "This PDF is encrypted or password-protected. Remove the protection and upload it again.";

    internal const string ActiveContentMessage =
        "This PDF contains active content (JavaScript, actions that launch programs or send data, embedded files or XFA forms). It was rejected for safety.";

    /// <summary>Action types that run code, start programs, open embedded files or send data somewhere.</summary>
    private static readonly HashSet<string> DangerousActions =
        new(StringComparer.Ordinal) { "JavaScript", "Launch", "ImportData", "SubmitForm", "RichMediaExecute", "GoToE" };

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

            EnsureNoActiveContent(pdf);

            var pages = new List<string>(pdf.NumberOfPages);
            foreach (var page in pdf.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();
                pages.Add(Reflow(ContentOrderTextExtractor.GetText(page)));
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
    /// Looks where a PDF declares active content: the document catalog (open action, document-level actions,
    /// JavaScript and embedded-file name trees, XFA forms), the embedded files, and every page's annotations.
    /// </summary>
    private static void EnsureNoActiveContent(PdfDocument pdf)
    {
        var scanner = pdf.Structure.TokenScanner;
        var catalog = pdf.Structure.Catalog.CatalogDictionary;

        var names = Resolve<DictionaryToken>(catalog, "Names", scanner);
        var acroForm = Resolve<DictionaryToken>(catalog, "AcroForm", scanner);
        if (catalog.Data.ContainsKey("AA")
            || IsDangerousAction(Resolve<DictionaryToken>(catalog, "OpenAction", scanner), scanner)
            || names?.Data.ContainsKey("JavaScript") == true
            || names?.Data.ContainsKey("EmbeddedFiles") == true
            || acroForm?.Data.ContainsKey("XFA") == true
            || (pdf.Advanced.TryGetEmbeddedFiles(out var files) && files.Count > 0))
        {
            throw DocumentRejection.Create(ActiveContentMessage);
        }

        foreach (var page in pdf.GetPages())
        {
            foreach (var annotation in page.GetAnnotations())
            {
                var dictionary = annotation.AnnotationDictionary;
                var subtype = Resolve<NameToken>(dictionary, "Subtype", scanner)?.Data;
                if (dictionary.Data.ContainsKey("AA")
                    || subtype is "FileAttachment" or "RichMedia" or "Movie" or "Sound" or "Screen"
                    || IsDangerousAction(Resolve<DictionaryToken>(dictionary, "A", scanner), scanner))
                {
                    throw DocumentRejection.Create(ActiveContentMessage);
                }
            }
        }
    }

    /// <summary>An action is dangerous by type, or because one of the actions chained after it ("Next") is.</summary>
    private static bool IsDangerousAction(DictionaryToken? action, IPdfTokenScanner scanner, int depth = 0)
    {
        if (action is null || depth > 16)
        {
            return false;
        }

        if (Resolve<NameToken>(action, "S", scanner)?.Data is { } type && DangerousActions.Contains(type))
        {
            return true;
        }

        if (!action.Data.TryGetValue("Next", out var next))
        {
            return false;
        }

        if (DirectObjectFinder.TryGet(next, scanner, out DictionaryToken? single))
        {
            return IsDangerousAction(single, scanner, depth + 1);
        }

        return DirectObjectFinder.TryGet(next, scanner, out ArrayToken? chain)
            && chain.Data.Any(item => DirectObjectFinder.TryGet(item, scanner, out DictionaryToken? linked)
                                      && IsDangerousAction(linked, scanner, depth + 1));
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
