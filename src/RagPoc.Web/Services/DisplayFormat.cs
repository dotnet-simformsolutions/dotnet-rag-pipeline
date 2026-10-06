using System.Globalization;
using RagPoc.Core.Models;

namespace RagPoc.Web.Services;

/// <summary>Small formatting helpers shared by the UI.</summary>
public static class DisplayFormat
{
    public static string Duration(TimeSpan duration) => duration.TotalMilliseconds switch
    {
        < 1 => $"{duration.TotalMilliseconds:F2} ms",
        < 1000 => $"{duration.TotalMilliseconds:F1} ms",
        _ => $"{duration.TotalSeconds:F2} s",
    };

    /// <summary>Formats a number for CSS (always '.' as decimal separator, whatever the server culture).</summary>
    public static string Css(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Score(float score) => score.ToString("F3", CultureInfo.InvariantCulture);

    /// <summary>How many leading characters of <paramref name="current"/> repeat the end of <paramref name="previous"/>.</summary>
    public static int OverlapLength(TextChunk? previous, TextChunk current) =>
        previous is null ? 0 : Math.Clamp(previous.EndOffset - current.StartOffset, 0, current.Length);

    public static int OverlapLength(DocumentChunk? previous, DocumentChunk current) =>
        previous is null ? 0 : Math.Clamp(previous.EndOffset - current.StartOffset, 0, current.Text.Length);
}
