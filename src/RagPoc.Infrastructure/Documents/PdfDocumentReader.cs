using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace RagPoc.Infrastructure.Documents;

/// <summary>
/// Reads the text layer of a PDF with PdfPig, page by page in reading order. PDFs store text as positioned
/// lines, so lines that continue a sentence are re-joined (and words hyphenated across lines are mended);
/// otherwise every line would become its own "sentence" during chunking.
/// </summary>
internal sealed class PdfDocumentReader : IDocumentReader
{
    public string Format => "PDF";

    public IReadOnlyList<string> Extensions { get; } = [".pdf"];

    public Task<DocumentContent> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            using var pdf = PdfDocument.Open(stream);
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // PdfPig throws many specific exception types (encrypted, malformed xref, bad font…); the user needs one answer.
            throw new InvalidDataException("This PDF could not be read. It may be damaged or password-protected.", ex);
        }
    }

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
