using System.Net;
using System.Text.RegularExpressions;

namespace RagPoc.Infrastructure.Documents;

/// <summary>Reads HTML pages: drops scripts, styles and markup, keeps block structure as line breaks and the &lt;title&gt;.</summary>
internal sealed partial class HtmlDocumentReader : IDocumentReader
{
    public string Format => "HTML";

    public IReadOnlyList<string> Extensions { get; } = [".html", ".htm"];

    public async Task<DocumentContent> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var html = await reader.ReadToEndAsync(cancellationToken);

        var titleMatch = TitleTag().Match(html);
        var title = titleMatch.Success ? WebUtility.HtmlDecode(titleMatch.Groups[1].Value).Trim() : null;

        var text = NonContent().Replace(html, " ");
        text = BlockTag().Replace(text, "\n");
        text = AnyTag().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);

        return new DocumentContent(text, string.IsNullOrWhiteSpace(title) ? null : title);
    }

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleTag();

    [GeneratedRegex(@"<(script|style|head|noscript|template|svg)\b[^>]*>.*?</\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NonContent();

    [GeneratedRegex(@"<(br|/p|/div|/li|/tr|/h[1-6]|/section|/article|/header|/footer|/blockquote|/pre|/table)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTag();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex AnyTag();
}
