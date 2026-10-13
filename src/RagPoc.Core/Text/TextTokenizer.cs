using System.Buffers;
using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace RagPoc.Core.Text;

/// <summary>A word found in a text: its normalised search term plus where it sits in the original string.</summary>
/// <param name="Term">Lower-cased, stemmed form used for matching.</param>
/// <param name="Start">Offset of the word in the original text.</param>
/// <param name="Length">Length of the word in the original text.</param>
public readonly record struct TextToken(string Term, int Start, int Length);

/// <summary>
/// A small English word tokenizer shared by the offline embedder, the offline responder, the keyword (BM25)
/// index and the search highlighter. It lower-cases, drops stop words and applies light suffix stripping so
/// "policies" and "policy", or "leave", "leaves" and "leaving", become the same term. Because every component
/// uses the same tokenizer, a query term always matches the document term it was derived from.
/// </summary>
public static partial class TextTokenizer
{
    private static readonly FrozenSet<string> StopWords = new[]
    {
        "a", "an", "and", "are", "as", "at", "be", "been", "but", "by", "can", "could", "do", "does", "for",
        "from", "had", "has", "have", "how", "i", "if", "in", "into", "is", "it", "its", "me", "my", "of",
        "on", "or", "our", "should", "so", "than", "that", "the", "their", "them", "then", "there", "these",
        "they", "this", "to", "was", "we", "were", "what", "when", "where", "which", "who", "why", "will",
        "with", "would", "you", "your", "about", "any", "all", "also", "each", "get", "much", "many", "may",
        "over", "up", "per",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly SearchValues<char> Vowels = SearchValues.Create("aeiouy");
    private static readonly SearchValues<char> KeepDoubled = SearchValues.Create("aeiouylsz");

    /// <summary>Returns the search terms of <paramref name="text"/>, in order.</summary>
    public static IReadOnlyList<string> Tokenize(string text) =>
        TokenizeWithOffsets(text).Select(token => token.Term).ToList();

    /// <summary>Returns the search terms of <paramref name="text"/> together with their position in it.</summary>
    public static IReadOnlyList<TextToken> TokenizeWithOffsets(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var tokens = new List<TextToken>();
        foreach (Match match in WordPattern().Matches(text))
        {
            var word = match.Value.ToLowerInvariant();
            var isNoise = word.Length < 2 && !char.IsDigit(word[0]);
            if (isNoise || StopWords.Contains(word))
            {
                continue;
            }

            tokens.Add(new TextToken(Stem(word), match.Index, match.Length));
        }

        return tokens;
    }

    /// <summary>
    /// Light, precision-first suffix stripping (a much simplified Porter stemmer). It only merges forms
    /// that almost always mean the same thing: plurals, -ed / -ing, and a silent final "e".
    /// </summary>
    internal static string Stem(string word)
    {
        if (word.Length < 3 || char.IsDigit(word[0]))
        {
            return word;
        }

        var stem = word switch
        {
            { Length: > 4 } when word.EndsWith("ies", StringComparison.Ordinal) => word[..^3] + "y",
            { Length: > 4 } when word.EndsWith("ied", StringComparison.Ordinal) => word[..^3] + "y",
            _ when word.EndsWith("sses", StringComparison.Ordinal) => word[..^2],
            { Length: > 5 } when word.EndsWith("ing", StringComparison.Ordinal) && IsStem(word[..^3]) => Undouble(word[..^3]),
            { Length: > 4 } when word.EndsWith("ed", StringComparison.Ordinal) && IsStem(word[..^2]) => Undouble(word[..^2]),
            { Length: > 3 } when word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal)
                                 && !word.EndsWith("us", StringComparison.Ordinal) && !word.EndsWith("is", StringComparison.Ordinal) => word[..^1],
            _ => word,
        };

        // Applied to every word, so both spellings meet: "travelling" / "travel", "leave" / "leav(ing)".
        if (stem.Length > 5 && stem.EndsWith("ll", StringComparison.Ordinal))
        {
            stem = stem[..^1];
        }

        return stem.Length > 3 && stem[^1] == 'e' ? stem[..^1] : stem;
    }

    /// <summary>A remainder only counts as a stem if it is long enough and has a vowel ("bring" is not "br" + "ing").</summary>
    private static bool IsStem(string candidate) => candidate.Length >= 3 && candidate.AsSpan().IndexOfAny(Vowels) >= 0;

    /// <summary>"stopp" → "stop", "runn" → "run"; but "fall" and "pass" keep their double letter.</summary>
    private static string Undouble(string stem) =>
        stem.Length >= 3 && stem[^1] == stem[^2] && !KeepDoubled.Contains(stem[^1])
            ? stem[..^1]
            : stem;

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordPattern();
}
