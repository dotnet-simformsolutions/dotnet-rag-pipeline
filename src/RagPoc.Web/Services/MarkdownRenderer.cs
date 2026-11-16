using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp;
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
/// For an answer (when <see cref="AnswerSources"/> are given), two more rules apply: only citation numbers of passages
/// the model was actually given become badges, and links survive only to hosts that the passages themselves mention.
/// </summary>
public sealed partial class MarkdownRenderer
{
    public const string InvalidCitationTitle = "No passage has this number: the model was not given such a source.";
    public const string RemovedLinkTitle = "Link removed: its address does not appear in the sources.";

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

    /// <param name="markdown">The text to render.</param>
    /// <param name="sources">For an AI answer: the passages it was given. Null renders every [n] as a citation and keeps all safe links.</param>
    public MarkupString Render(string? markdown, AnswerSources? sources = null)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return default;
        }

        var html = Markdown.ToHtml(markdown, _pipeline);
        using var document = _sanitizer.SanitizeDom(html);
        if (document.Body is not { } body)
        {
            return default;
        }

        // Runs on the already-sanitized DOM, so the elements added here are ours, not the model's.
        Decorate(document, body, sources);
        return new MarkupString(body.ChildNodes.ToHtml(_sanitizer.OutputFormatter));
    }

    /// <summary>The distinct citation numbers in a text, in order of appearance; with a passage count, only valid ones.</summary>
    public static IReadOnlyList<int> ExtractCitations(string text, int? passageCount = null) =>
        AllCitations(text).Where(n => passageCount is null || IsValid(n, passageCount.Value)).ToList();

    /// <summary>Citation numbers in a text that do not match any of the <paramref name="passageCount"/> passages.</summary>
    public static IReadOnlyList<int> FindInvalidCitations(string text, int passageCount) =>
        AllCitations(text).Where(n => !IsValid(n, passageCount)).ToList();

    private static IEnumerable<int> AllCitations(string text) =>
        Citation().Matches(text)
            .Select(m => int.Parse(m.Groups[1].ValueSpan, provider: CultureInfo.InvariantCulture))
            .Distinct();

    private static bool IsValid(int number, int passageCount) => number >= 1 && number <= passageCount;

    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer();

        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.UnionWith(["http", "https", "mailto"]);
        sanitizer.AllowedTags.ExceptWith(BlockedTags);

        // Tables use text-align; every other CSS property (background-image: url(…) included) is removed.
        sanitizer.AllowedCssProperties.Clear();
        sanitizer.AllowedCssProperties.Add("text-align");
        return sanitizer;
    }

    private static void Decorate(IHtmlDocument document, IHtmlElement body, AnswerSources? sources)
    {
        foreach (var link in body.QuerySelectorAll("a[href]").ToList())
        {
            if (sources is not null && !sources.AllowsLink(link.GetAttribute("href")))
            {
                // An injected document can ask the model to add a link; the passages never mentioned this address.
                var text = document.CreateElement("span");
                text.ClassName = "link-removed";
                text.SetAttribute("title", RemovedLinkTitle);
                text.TextContent = link.TextContent;
                link.Parent?.ReplaceChild(text, link);
                continue;
            }

            link.SetAttribute("target", "_blank");
            link.SetAttribute("rel", "noopener noreferrer nofollow");
        }

        // Only text nodes are rewritten, so "[1]" inside code, a link's text or its URL is left alone.
        var textNodes = body.Descendants<IText>()
            .Where(t => !t.Ancestors<IElement>().Any(e => e.LocalName is "code" or "pre" or "a"))
            .ToList();

        foreach (var text in textNodes)
        {
            ReplaceCitations(document, text, sources);
        }
    }

    private static void ReplaceCitations(IDocument document, IText text, AnswerSources? sources)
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

            var number = int.Parse(match.Groups[1].ValueSpan, provider: CultureInfo.InvariantCulture);
            if (sources is null || sources.IsValidCitation(number))
            {
                var badge = document.CreateElement("sup");
                badge.ClassName = "cite";
                badge.TextContent = match.Groups[1].Value;
                fragment.AppendChild(badge);
            }
            else
            {
                // An invented (or copied) number must not look like a real source.
                var invalid = document.CreateElement("span");
                invalid.ClassName = "cite-invalid";
                invalid.SetAttribute("title", InvalidCitationTitle);
                invalid.TextContent = match.Value;
                fragment.AppendChild(invalid);
            }

            last = match.Index + match.Length;
        }

        fragment.AppendChild(document.CreateTextNode(value[last..]));
        parent.ReplaceChild(fragment, text);
    }

    [GeneratedRegex(@"\[(\d{1,2})\]")]
    private static partial Regex Citation();
}
