using System.Text.RegularExpressions;
using RagPoc.Core.Models;
using RagPoc.Core.Text;

namespace RagPoc.Core.Search;

/// <summary>A piece of text that is either a query match (to highlight) or plain text.</summary>
public sealed record TextSegment(string Text, bool IsMatch);

/// <summary>A short excerpt of a longer text, centred on the query matches.</summary>
public sealed record Snippet(IReadOnlyList<TextSegment> Segments, bool StartsMidText, bool EndsMidText);

/// <summary>Finds query matches in a text and cuts readable, highlighted snippets around them.</summary>
public static partial class TextHighlighter
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// A pattern that matches <paramref name="phrase"/> word for word, ignoring case, punctuation and line breaks
    /// between the words ("annual leave" matches "Annual\nleave" and "annual-leave", but not "annual leaves").
    /// </summary>
    public static Regex BuildPhrasePattern(string phrase)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phrase);

        var words = Word().Matches(phrase).Select(m => Regex.Escape(m.Value));
        var body = string.Join(@"[^\p{L}\p{N}]+", words);
        return new Regex($@"(?<![\p{{L}}\p{{N}}]){body}(?![\p{{L}}\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
    }

    /// <summary>Ranges of every word whose term is in <paramref name="terms"/>, plus every phrase match, merged and sorted.</summary>
    public static IReadOnlyList<TextRange> FindMatches(string text, IReadOnlySet<string> terms, IReadOnlyList<Regex> phrasePatterns)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(phrasePatterns);

        var ranges = TextTokenizer.TokenizeWithOffsets(text)
            .Where(token => terms.Contains(token.Term))
            .Select(token => new TextRange(token.Start, token.Length))
            .ToList();

        foreach (var pattern in phrasePatterns)
        {
            ranges.AddRange(pattern.Matches(text).Select(m => new TextRange(m.Index, m.Length)));
        }

        return Merge(ranges);
    }

    /// <summary>Sorts ranges and merges the ones that overlap or touch.</summary>
    public static IReadOnlyList<TextRange> Merge(IEnumerable<TextRange> ranges)
    {
        var merged = new List<TextRange>();
        foreach (var range in ranges.Where(r => r.Length > 0).OrderBy(r => r.Start))
        {
            if (merged.Count > 0 && range.Start <= merged[^1].End)
            {
                var last = merged[^1];
                merged[^1] = new TextRange(last.Start, Math.Max(last.End, range.End) - last.Start);
            }
            else
            {
                merged.Add(range);
            }
        }

        return merged;
    }

    /// <summary>Splits <c>text[start..end]</c> into plain and highlighted segments.</summary>
    public static IReadOnlyList<TextSegment> Segment(string text, IReadOnlyList<TextRange> highlights, int start = 0, int? end = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(highlights);

        var stop = Math.Clamp(end ?? text.Length, 0, text.Length);
        var position = Math.Clamp(start, 0, stop);
        var segments = new List<TextSegment>();

        foreach (var highlight in highlights.Where(h => h.End > position && h.Start < stop).OrderBy(h => h.Start))
        {
            var from = Math.Max(highlight.Start, position);
            var to = Math.Min(highlight.End, stop);
            if (from > position)
            {
                segments.Add(new TextSegment(text[position..from], IsMatch: false));
            }

            segments.Add(new TextSegment(text[from..to], IsMatch: true));
            position = to;
        }

        if (position < stop)
        {
            segments.Add(new TextSegment(text[position..stop], IsMatch: false));
        }

        return segments;
    }

    /// <summary>
    /// Cuts the window of at most <paramref name="maxLength"/> characters that contains the most highlights,
    /// snapped to word boundaries, so a long passage shows the part that actually matched.
    /// </summary>
    public static Snippet BuildSnippet(string text, IReadOnlyList<TextRange> highlights, int maxLength = 320)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(highlights);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 40);

        if (text.Length <= maxLength)
        {
            return new Snippet(Segment(text, highlights), StartsMidText: false, EndsMidText: false);
        }

        var start = BestWindowStart(text, highlights, maxLength);
        var end = Math.Min(text.Length, start + maxLength);

        start = SnapStartToWord(text, start);
        end = SnapEndToWord(text, start, end);

        return new Snippet(Segment(text, highlights, start, end), StartsMidText: start > 0, EndsMidText: end < text.Length);
    }

    /// <summary>
    /// The best window shows the most DIFFERENT matched words (a phrase counts as one), then the most matches:
    /// for "parental leave", the sentence with both words beats a paragraph that repeats "leave" five times.
    /// </summary>
    private static int BestWindowStart(string text, IReadOnlyList<TextRange> highlights, int maxLength)
    {
        // Leave a little lead-in context before the first highlight of the window.
        var leadIn = maxLength / 5;
        var bestStart = 0;
        var bestScore = 0;

        foreach (var anchor in highlights)
        {
            var start = Math.Clamp(anchor.Start - leadIn, 0, Math.Max(0, text.Length - maxLength));
            var inWindow = highlights.Where(h => h.Start >= start && h.End <= start + maxLength).ToList();
            var distinct = inWindow.Select(h => text.Substring(h.Start, h.Length).ToLowerInvariant()).Distinct(StringComparer.Ordinal).Count();
            var score = distinct * 1000 + inWindow.Count;
            if (score > bestScore)
            {
                bestScore = score;
                bestStart = start;
            }
        }

        return bestStart;
    }

    private static int SnapStartToWord(string text, int start)
    {
        if (start == 0)
        {
            return 0;
        }

        while (start < text.Length && !char.IsWhiteSpace(text[start - 1]))
        {
            start++;
        }

        return start;
    }

    private static int SnapEndToWord(string text, int start, int end)
    {
        if (end >= text.Length)
        {
            return text.Length;
        }

        var snapped = end;
        while (snapped > start && !char.IsWhiteSpace(text[snapped]))
        {
            snapped--;
        }

        return snapped > start ? snapped : end;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
