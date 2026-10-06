using System.Text.RegularExpressions;

namespace RagPoc.Core.Chunking;

/// <summary>
/// Cleans raw text before chunking: unifies line endings and collapses runs of blank lines.
/// Chunk offsets always refer to the normalized text.
/// </summary>
public static partial class TextNormalizer
{
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        normalized = ExcessBlankLines().Replace(normalized, "\n\n");
        return normalized.Trim();
    }

    [GeneratedRegex(@"\n[ \t]*\n(?:[ \t]*\n)+")]
    private static partial Regex ExcessBlankLines();
}
