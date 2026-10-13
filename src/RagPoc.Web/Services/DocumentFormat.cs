using System.Globalization;
using RagPoc.Core.Models;

namespace RagPoc.Web.Services;

/// <summary>How a document's file type is shown in the demo portal (badge label and colour).</summary>
public sealed record DocumentFormat(string Label, string CssClass)
{
    private static readonly DocumentFormat Sample = new("Sample", "fmt-sample");
    private static readonly DocumentFormat Text = new("Text", "fmt-txt");

    /// <summary>Works out the format from the document's source ("Upload · report.pdf", "Sample · leave-policy.md", …).</summary>
    public static DocumentFormat From(SourceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (document.Source.StartsWith("Sample", StringComparison.Ordinal))
        {
            return Sample;
        }

        return Path.GetExtension(document.Source).ToLowerInvariant() switch
        {
            ".pdf" => new("PDF", "fmt-pdf"),
            ".docx" => new("Word", "fmt-word"),
            ".md" or ".markdown" => new("Markdown", "fmt-md"),
            ".html" or ".htm" => new("HTML", "fmt-html"),
            ".csv" => new("CSV", "fmt-csv"),
            _ => Text,
        };
    }

    public static string FileSize(long bytes) => bytes switch
    {
        < 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes} B"),
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.#} MB"),
    };

    public static string Ago(DateTimeOffset moment)
    {
        var elapsed = DateTimeOffset.UtcNow - moment;
        return elapsed.TotalMinutes switch
        {
            < 1 => "just now",
            < 60 => $"{(int)elapsed.TotalMinutes} min ago",
            < 60 * 24 => $"{(int)elapsed.TotalHours} h ago",
            _ => $"{(int)elapsed.TotalDays} d ago",
        };
    }
}
