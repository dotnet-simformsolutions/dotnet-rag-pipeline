using System.Text.RegularExpressions;
using RagPoc.Core.Prompting;

namespace RagPoc.Core.Chunking;

/// <summary>
/// The Markdown heading structure of a text (<c># Title</c>, <c>## Section</c>, …), used to tell each chunk which section
/// it belongs to. Without it, a chunk from the middle of a section loses its subject: "This applies for up to 16 weeks."
/// The Word and HTML readers turn their headings into Markdown headings, so this works for them too.
/// </summary>
public sealed partial class SectionOutline
{
    private readonly List<Heading> _headings;

    private SectionOutline(List<Heading> headings) => _headings = headings;

    public static SectionOutline Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var headings = HeadingLine().Matches(text)
            .Select(m => new Heading(m.Index, m.Groups["marks"].Length, m.Groups["title"].Value.Trim()))
            .Where(h => h.Title.Length > 0)
            .ToList();

        return new SectionOutline(headings);
    }

    /// <summary>
    /// The heading path in effect at <paramref name="offset"/> ("Travel › Hotels"), or null outside any heading.
    /// A top-level heading that repeats the document title is left out, because the title is shown anyway.
    /// </summary>
    public string? PathAt(int offset, string? documentTitle = null)
    {
        var path = new List<Heading>();
        foreach (var heading in _headings)
        {
            if (heading.Offset > offset)
            {
                break;
            }

            path.RemoveAll(h => h.Level >= heading.Level);
            path.Add(heading);
        }

        var titles = path
            .Where(h => !(h.Level == 1 && string.Equals(h.Title, documentTitle?.Trim(), StringComparison.OrdinalIgnoreCase)))
            .Select(h => h.Title)
            .ToList();

        return titles.Count == 0 ? null : string.Join($" {RagPromptFormat.SectionSeparator} ", titles);
    }

    private sealed record Heading(int Offset, int Level, string Title);

    [GeneratedRegex(@"^(?<marks>#{1,6})[ \t]+(?<title>[^\n]+?)[ \t#]*$", RegexOptions.Multiline)]
    private static partial Regex HeadingLine();
}
