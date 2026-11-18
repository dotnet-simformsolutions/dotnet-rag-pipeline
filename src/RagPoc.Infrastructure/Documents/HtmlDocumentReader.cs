using System.Net;
using System.Text.RegularExpressions;

namespace RagPoc.Infrastructure.Documents;

/// <summary>Reads HTML pages: drops scripts, styles and markup, keeps block structure as line breaks and the &lt;title&gt;.</summary>
internal sealed partial class HtmlDocumentReader : IDocumentReader
{
    /// <summary>
    /// Every pattern below scans ahead for a closing "&gt;" or tag. On crafted input (thousands of unclosed
    /// &lt;script or &lt; characters) each attempt scans to the end of the file, which is quadratic work on up to 25 MB,
    /// so every regex gets a time limit.
    /// </summary>
    private const int RegexTimeoutMilliseconds = 2000;

    public string Format => "HTML";

    public IReadOnlyList<string> Extensions { get; } = [".html", ".htm"];

    public async Task<DocumentContent> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var html = await reader.ReadToEndAsync(cancellationToken);

        try
        {
            var titleMatch = TitleTag().Match(html);
            var title = titleMatch.Success ? WebUtility.HtmlDecode(titleMatch.Groups[1].Value).Trim() : null;

            var text = NonContent().Replace(html, " ");

            // Headings become Markdown headings ("## Parental leave"), so each chunk can be told which section it is in.
            text = HeadingElement().Replace(text, m =>
                $"\n{new string('#', m.Groups[1].Value[0] - '0')} {Whitespace().Replace(AnyTag().Replace(m.Groups[2].Value, " "), " ").Trim()}\n");
            text = BlockTag().Replace(text, "\n");
            text = AnyTag().Replace(text, " ");
            text = WebUtility.HtmlDecode(text);

            return new DocumentContent(text, string.IsNullOrWhiteSpace(title) ? null : title);
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new InvalidDataException("This HTML page could not be read. Its markup is malformed or too complex.", ex);
        }
    }

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeoutMilliseconds)]
    private static partial Regex TitleTag();

    [GeneratedRegex(@"<(script|style|head|noscript|template|svg)\b[^>]*>.*?</\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeoutMilliseconds)]
    private static partial Regex NonContent();

    [GeneratedRegex(@"<h([1-6])\b[^>]*>(.*?)</h\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeoutMilliseconds)]
    private static partial Regex HeadingElement();

    [GeneratedRegex(@"\s+", RegexOptions.None, RegexTimeoutMilliseconds)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"<(br|/p|/div|/li|/tr|/h[1-6]|/section|/article|/header|/footer|/blockquote|/pre|/table)\b[^>]*>", RegexOptions.IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex BlockTag();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.None, RegexTimeoutMilliseconds)]
    private static partial Regex AnyTag();
}
