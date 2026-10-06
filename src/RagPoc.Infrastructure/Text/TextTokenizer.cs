using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace RagPoc.Infrastructure.Text;

/// <summary>
/// A tiny word tokenizer for the offline components: lower-cases, drops stop words and
/// applies naive suffix stripping so "policies" and "policy" become the same term.
/// </summary>
internal static partial class TextTokenizer
{
    private static readonly FrozenSet<string> StopWords = new[]
    {
        "a", "an", "and", "are", "as", "at", "be", "been", "but", "by", "can", "could", "do", "does", "for",
        "from", "had", "has", "have", "how", "i", "if", "in", "into", "is", "it", "its", "me", "my", "of",
        "on", "or", "our", "should", "so", "than", "that", "the", "their", "them", "then", "there", "these",
        "they", "this", "to", "was", "we", "were", "what", "when", "where", "which", "who", "why", "will",
        "with", "would", "you", "your", "about", "any", "all", "also", "each", "get", "much", "many", "may",
    }.ToFrozenSet(StringComparer.Ordinal);

    public static IReadOnlyList<string> Tokenize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var tokens = new List<string>();
        foreach (Match match in WordPattern().Matches(text.ToLowerInvariant()))
        {
            var word = match.Value;
            var isNoise = word.Length < 2 && !char.IsDigit(word[0]);
            if (isNoise || StopWords.Contains(word))
            {
                continue;
            }

            tokens.Add(Stem(word));
        }

        return tokens;
    }

    internal static string Stem(string word) => word switch
    {
        { Length: > 4 } when word.EndsWith("ies", StringComparison.Ordinal) => word[..^3] + "y",
        { Length: > 5 } when word.EndsWith("ing", StringComparison.Ordinal) => word[..^3],
        { Length: > 4 } when word.EndsWith("ed", StringComparison.Ordinal) => word[..^2],
        { Length: > 3 } when word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) => word[..^1],
        _ => word,
    };

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordPattern();
}
