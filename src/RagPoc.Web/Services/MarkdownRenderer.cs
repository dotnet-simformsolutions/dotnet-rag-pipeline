using System.Text.RegularExpressions;
using Markdig;
using Microsoft.AspNetCore.Components;

namespace RagPoc.Web.Services;

/// <summary>Renders LLM output (Markdown) to HTML and turns citations like [2] into styled badges.</summary>
public sealed partial class MarkdownRenderer
{
    // Raw HTML is disabled so model output can never inject markup into the page.
    private readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    public MarkupString Render(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return default;
        }

        var html = Markdown.ToHtml(markdown, _pipeline);
        return new MarkupString(Citation().Replace(html, """<sup class="cite">$1</sup>"""));
    }

    /// <summary>Returns the distinct citation numbers used in a piece of text, in order of appearance.</summary>
    public static IReadOnlyList<int> ExtractCitations(string text) =>
        Citation().Matches(text)
            .Select(m => int.Parse(m.Groups[1].ValueSpan, provider: System.Globalization.CultureInfo.InvariantCulture))
            .Distinct()
            .ToList();

    [GeneratedRegex(@"\[(\d{1,2})\]")]
    private static partial Regex Citation();
}
