using System.Text;
using System.Text.RegularExpressions;
using RagPoc.Core.Text;

namespace RagPoc.Core.Models;

/// <summary>
/// A parsed search query. Supports the two operators people expect from a search box:
/// <c>"quoted phrases"</c> (must appear word for word) and <c>-word</c> (must not appear).
/// </summary>
/// <param name="Raw">The query exactly as typed.</param>
/// <param name="Text">The query without operators: what is embedded for vector search.</param>
/// <param name="Terms">Distinct normalised search terms, in the order they were typed.</param>
/// <param name="Phrases">Quoted phrases; a result must contain every one of them.</param>
/// <param name="ExcludedTerms">Normalised terms that a result must not contain.</param>
public sealed partial record SearchQuery(
    string Raw,
    string Text,
    IReadOnlyList<string> Terms,
    IReadOnlyList<string> Phrases,
    IReadOnlyList<string> ExcludedTerms)
{
    public bool IsEmpty => Terms.Count == 0 && Phrases.Count == 0;

    public static SearchQuery Parse(string? query)
    {
        var raw = (query ?? string.Empty).Trim();

        var phrases = QuotedPhrase().Matches(raw)
            .Select(m => Whitespace().Replace(m.Groups[1].Value, " ").Trim())
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var withoutPhrases = QuotedPhrase().Replace(raw, " ");
        var excluded = ExcludedWord().Matches(withoutPhrases)
            .SelectMany(m => TextTokenizer.Tokenize(m.Groups[1].Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // The text keeps the phrase words in place, in the order they were typed.
        var text = Whitespace().Replace(ExcludedWord().Replace(raw, " ").Replace("\"", " ", StringComparison.Ordinal), " ").Trim();

        var terms = TextTokenizer.Tokenize(text)
            .Where(term => !excluded.Contains(term))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new SearchQuery(raw, text, terms, phrases, excluded);
    }

    /// <summary>Maps each term to the word as typed ("leav" → "leave"), for showing matched and missing words.</summary>
    public IReadOnlyDictionary<string, string> GetTermLabels()
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in TextTokenizer.TokenizeWithOffsets(Text))
        {
            labels.TryAdd(token.Term, Text.Substring(token.Start, token.Length));
        }

        return labels;
    }

    /// <summary>
    /// Rewrites the raw query, replacing every word whose term has a correction with the corrected spelling.
    /// Operators and the rest of the query are kept as typed.
    /// </summary>
    public string ApplyCorrections(IReadOnlyDictionary<string, string> corrections)
    {
        ArgumentNullException.ThrowIfNull(corrections);

        var result = new StringBuilder(Raw);
        foreach (var token in TextTokenizer.TokenizeWithOffsets(Raw).Reverse())
        {
            if (corrections.TryGetValue(token.Term, out var replacement))
            {
                result.Remove(token.Start, token.Length).Insert(token.Start, replacement);
            }
        }

        return result.ToString();
    }

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex QuotedPhrase();

    [GeneratedRegex(@"(?<=^|\s)-([\p{L}\p{N}]+)")]
    private static partial Regex ExcludedWord();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
