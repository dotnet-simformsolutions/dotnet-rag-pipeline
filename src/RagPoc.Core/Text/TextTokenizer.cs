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
    /// Light, precision-first suffix stripping (a simplified Porter stemmer). It only merges forms that almost always
    /// mean the same thing: plurals, -ed / -ing, and a silent final "e". Porter's guards keep different words apart: a
    /// final "e" after a short syllable stays ("care" is not "car", "note" is not "not"), and "-eed" verbs keep their
    /// "ee" ("exceed", "exceeds", "exceeded" and "exceeding" meet; "agree" and "agreed" meet).
    /// </summary>
    internal static string Stem(string word)
    {
        if (word.Length < 3 || char.IsDigit(word[0]))
        {
            return word;
        }

        // Plurals: "policies" → "policy", "classes" → "class", "days" → "day".
        var stem = word switch
        {
            { Length: > 4 } when word.EndsWith("ies", StringComparison.Ordinal) => word[..^3] + "y",
            _ when word.EndsWith("sses", StringComparison.Ordinal) => word[..^2],
            { Length: > 3 } when word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal)
                                 && !word.EndsWith("us", StringComparison.Ordinal) && !word.EndsWith("is", StringComparison.Ordinal) => word[..^1],
            _ => word,
        };

        // -ed and -ing ("meetings" → "meeting" → "meet"). A word ending in "eed" is a verb's own "ee" ("agreed"), not "-ed".
        var removed = false;
        var undoubled = false;
        if (stem.EndsWith("eed", StringComparison.Ordinal))
        {
            // handled below
        }
        else if (stem.Length > 4 && stem.EndsWith("ied", StringComparison.Ordinal))
        {
            stem = stem[..^3] + "y";
        }
        else if (stem.Length > 5 && stem.EndsWith("ing", StringComparison.Ordinal) && IsStem(stem[..^3]))
        {
            (stem, undoubled) = Undouble(stem[..^3]);
            removed = true;
        }
        else if (stem.Length > 4 && stem.EndsWith("ed", StringComparison.Ordinal) && IsStem(stem[..^2]))
        {
            (stem, undoubled) = Undouble(stem[..^2]);
            removed = true;
        }

        if (stem.EndsWith("eed", StringComparison.Ordinal) && Shape(stem.AsSpan(0, stem.Length - 3)).Measure > 0)
        {
            stem = stem[..^1]; // "exceed" → "excee", "agreed" → "agree"; "need" and "speed" stay
        }
        else if (removed && !undoubled && Shape(stem) is (1, true))
        {
            stem += "e"; // "caring" / "cared" → "care", "hoping" → "hope" (but "hopping" → "hop")
        }

        // Applied to every word, so both spellings meet: "travelling" / "travel".
        if (stem.Length > 5 && stem.EndsWith("ll", StringComparison.Ordinal))
        {
            stem = stem[..^1];
        }

        // A silent final "e" goes ("leave" → "leav", "include" → "includ"), except after a short syllable, where it changes
        // the word: "care", "note", "plane", "rate", "code".
        if (stem.Length > 3 && stem[^1] == 'e')
        {
            var shape = Shape(stem.AsSpan(0, stem.Length - 1));
            if (shape.Measure > 1 || (shape.Measure == 1 && !shape.EndsWithShortSyllable))
            {
                stem = stem[..^1];
            }
        }

        return stem;
    }

    /// <summary>A remainder only counts as a stem if it is long enough and has a vowel ("bring" is not "br" + "ing").</summary>
    private static bool IsStem(string candidate) => candidate.Length >= 3 && candidate.AsSpan().IndexOfAny(Vowels) >= 0;

    /// <summary>"stopp" → "stop", "runn" → "run"; but "fall" and "pass" keep their double letter.</summary>
    private static (string Stem, bool Undoubled) Undouble(string stem) =>
        stem.Length >= 3 && stem[^1] == stem[^2] && !KeepDoubled.Contains(stem[^1])
            ? (stem[..^1], true)
            : (stem, false);

    /// <summary>
    /// Porter's measure (the number of vowel-consonant sequences: "tr" 0, "car" 1, "travel" 2) and whether the word ends in
    /// a short syllable (consonant, vowel, consonant other than w, x or y: "car", "hop", "plan"). "y" after a consonant
    /// counts as a vowel. One pass, no recursion, so very long "words" are cheap.
    /// </summary>
    private static (int Measure, bool EndsWithShortSyllable) Shape(ReadOnlySpan<char> word)
    {
        var measure = 0;
        bool third = false, second = false, last = false; // whether the last three letters are vowels
        var previousIsVowel = false;
        for (var i = 0; i < word.Length; i++)
        {
            var c = word[i];
            var isVowel = c is 'a' or 'e' or 'i' or 'o' or 'u' || (c == 'y' && i > 0 && !previousIsVowel);
            if (!isVowel && previousIsVowel)
            {
                measure++;
            }

            previousIsVowel = isVowel;
            (third, second, last) = (second, last, isVowel);
        }

        var shortSyllable = word.Length >= 3 && !third && second && !last && word[^1] is not ('w' or 'x' or 'y');
        return (measure, shortSyllable);
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordPattern();
}
