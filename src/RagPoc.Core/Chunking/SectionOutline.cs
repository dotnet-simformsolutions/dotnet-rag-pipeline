using System.Text.RegularExpressions;
using RagPoc.Core.Prompting;

namespace RagPoc.Core.Chunking;

/// <summary>
/// The Markdown heading structure of a text (<c># Title</c>, <c>## Section</c>, …), used to tell each chunk which section
/// it belongs to. Without it, a chunk from the middle of a section loses its subject: "This applies for up to 16 weeks."
/// The Word and HTML readers turn their headings into Markdown headings, so this works for them too.
/// The text is read line by line, as Markdown is: lines inside fenced code blocks are code, not headings (a shell or YAML
/// comment starts with "#"), and underlined ("setext") headings count as well.
/// </summary>
public sealed partial class SectionOutline
{
    private readonly List<Heading> _headings;

    private SectionOutline(List<Heading> headings) => _headings = headings;

    public static SectionOutline Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var headings = new List<Heading>();
        string? fence = null;                       // the opening fence ("```" or "~~~~") while inside a code block
        var paragraphStart = -1;                    // offset of the paragraph a setext underline would turn into a heading
        var paragraph = new List<string>();

        var offset = 0;
        while (offset <= text.Length)
        {
            var lineEnd = text.IndexOf('\n', offset);
            if (lineEnd < 0)
            {
                lineEnd = text.Length;
            }

            var line = text.AsSpan(offset, lineEnd - offset).TrimEnd('\r');
            var indent = line.Length - line.TrimStart(' ').Length;
            var body = indent <= 3 ? line[indent..] : ReadOnlySpan<char>.Empty;

            if (fence is not null)
            {
                // A closing fence uses the same character, at least as many of them, and nothing else.
                if (body.StartsWith(fence) && body.TrimStart(fence[0]).Trim().IsEmpty)
                {
                    fence = null;
                }
            }
            else if (FenceLength(body) is var fenceLength and > 0)
            {
                fence = new string(body[0], fenceLength);
                paragraph.Clear();
            }
            else if (indent <= 3 && AtxHeading().Match(body.ToString()) is { Success: true } atx)
            {
                AddHeading(headings, offset, atx.Groups["marks"].Length, atx.Groups["title"].Value);
                paragraph.Clear();
            }
            else if (indent <= 3 && paragraph.Count > 0 && SetextLevel(body) is var level and > 0)
            {
                AddHeading(headings, paragraphStart, level, string.Join(' ', paragraph));
                paragraph.Clear();
            }
            else if (line.IsWhiteSpace() || (indent >= 4 && paragraph.Count == 0) || IsBlockStart(body))
            {
                // A blank line, indented code or a list item / quote / table line can't be underlined into a heading.
                paragraph.Clear();
            }
            else
            {
                if (paragraph.Count == 0)
                {
                    paragraphStart = offset;
                }

                paragraph.Add(line.Trim().ToString());
            }

            offset = lineEnd + 1;
        }

        return new SectionOutline(headings);
    }

    private static void AddHeading(List<Heading> headings, int offset, int level, string title)
    {
        title = title.Trim();
        if (title.Length > 0)
        {
            headings.Add(new Heading(offset, level, title));
        }
    }

    /// <summary>The length of an opening code fence (three or more backticks or tildes), or 0.</summary>
    private static int FenceLength(ReadOnlySpan<char> line)
    {
        if (line.Length < 3 || line[0] is not ('`' or '~'))
        {
            return 0;
        }

        var length = line.Length - line.TrimStart(line[0]).Length;
        if (length < 3)
        {
            return 0;
        }

        // A backtick fence's info string ("```csharp") can't contain backticks; otherwise it is inline code.
        return line[0] == '`' && line[length..].Contains('`') ? 0 : length;
    }

    /// <summary>1 for a line of "=", 2 for a line of "-" (trailing spaces allowed), otherwise 0.</summary>
    private static int SetextLevel(ReadOnlySpan<char> line)
    {
        var trimmed = line.TrimEnd();
        if (trimmed.IsEmpty || trimmed[0] is not ('=' or '-') || trimmed.ContainsAnyExcept(trimmed[0]))
        {
            return 0;
        }

        return trimmed[0] == '=' ? 1 : 2;
    }

    /// <summary>Lines that start a list item, quote or table row, or are a horizontal rule ("***", "___"), rather than continue a paragraph.</summary>
    private static bool IsBlockStart(ReadOnlySpan<char> line) =>
        line.StartsWith("- ") || line.StartsWith("* ") || line.StartsWith("+ ") || line.StartsWith(">") || line.StartsWith("|")
        || OrderedListItem().IsMatch(line) || ThematicBreak().IsMatch(line);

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

    /// <summary>
    /// "## Title", optionally closed by "#"s after a space ("## Title ##"). A "#" that is part of the title ("## C#") stays,
    /// and "#hashtag" (no space) is not a heading.
    /// </summary>
    [GeneratedRegex(@"^(?<marks>#{1,6})(?:[ \t]+(?<title>.*?))?(?:[ \t]+#+)?[ \t]*$")]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"^\d{1,9}[.)]( |$)")]
    private static partial Regex OrderedListItem();

    [GeneratedRegex(@"^(?:(?:\*[ \t]*){3,}|(?:-[ \t]*){3,}|(?:_[ \t]*){3,})$")]
    private static partial Regex ThematicBreak();
}
