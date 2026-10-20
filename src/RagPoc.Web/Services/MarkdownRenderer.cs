using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Ganss.Xss;
using Markdig;
using Microsoft.AspNetCore.Components;

namespace RagPoc.Web.Services;

/// <summary>
/// Renders LLM output (Markdown) to HTML and turns citations like [2] into styled badges.
/// Model output is untrusted: an uploaded document can steer what the model writes (prompt injection), so the HTML
/// is sanitized. Only http, https and mailto links survive, and images are dropped, because the browser would load
/// them automatically and they could carry data to another server.
/// </summary>
public sealed partial class MarkdownRenderer
{
    private static readonly string[] BlockedTags = ["img", "picture", "source", "video", "audio", "track", "iframe", "object", "embed"];

    // Only the extensions an answer needs, with raw HTML disabled. UseAdvancedExtensions() would also enable
    // generic attributes ({onclick=…}) and media links (iframes).
    private readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras()
        .UseListExtras()
        .UsePipeTables()
        .UseGridTables()
        .UseTaskLists()
        .UseAutoLinks()
        .DisableHtml()
        .Build();

    private readonly HtmlSanitizer _sanitizer = CreateSanitizer();

    public MarkupString Render(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return default;
        }

        var html = Markdown.ToHtml(markdown, _pipeline);
        return new MarkupString(_sanitizer.Sanitize(html));
    }

    /// <summary>Returns the distinct citation numbers used in a piece of text, in order of appearance.</summary>
    public static IReadOnlyList<int> ExtractCitations(string text) =>
        Citation().Matches(text)
            .Select(m => int.Parse(m.Groups[1].ValueSpan, provider: CultureInfo.InvariantCulture))
            .Distinct()
            .ToList();

    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer();

        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.UnionWith(["http", "https", "mailto"]);
        sanitizer.AllowedTags.ExceptWith(BlockedTags);

        // Tables use text-align; every other CSS property (background-image: url(…) included) is removed.
        sanitizer.AllowedCssProperties.Clear();
        sanitizer.AllowedCssProperties.Add("text-align");

        // Runs on the already-sanitized DOM, so the elements added here are ours, not the model's.
        sanitizer.PostProcessDom += (_, e) => Decorate(e.Document);
        return sanitizer;
    }

    private static void Decorate(IHtmlDocument document)
    {
        if (document.Body is not { } body)
        {
            return;
        }

        foreach (var link in body.QuerySelectorAll("a[href]"))
        {
            link.SetAttribute("target", "_blank");
            link.SetAttribute("rel", "noopener noreferrer nofollow");
        }

        // Only text nodes are rewritten, so "[1]" inside code, a link's text or its URL is left alone.
        var textNodes = body.Descendants<IText>()
            .Where(t => !t.Ancestors<IElement>().Any(e => e.LocalName is "code" or "pre" or "a"))
            .ToList();

        foreach (var text in textNodes)
        {
            ReplaceCitations(document, text);
        }
    }

    private static void ReplaceCitations(IDocument document, IText text)
    {
        var value = text.Data;
        var matches = Citation().Matches(value);
        if (matches.Count == 0 || text.Parent is not { } parent)
        {
            return;
        }

        var fragment = document.CreateDocumentFragment();
        var last = 0;
        foreach (Match match in matches)
        {
            fragment.AppendChild(document.CreateTextNode(value[last..match.Index]));

            var badge = document.CreateElement("sup");
            badge.ClassName = "cite";
            badge.TextContent = match.Groups[1].Value;
            fragment.AppendChild(badge);

            last = match.Index + match.Length;
        }

        fragment.AppendChild(document.CreateTextNode(value[last..]));
        parent.ReplaceChild(fragment, text);
    }

    [GeneratedRegex(@"\[(\d{1,2})\]")]
    private static partial Regex Citation();
}
