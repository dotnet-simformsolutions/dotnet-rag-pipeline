namespace RagPoc.Core.Chunking;

/// <summary>
/// Slides a fixed-size window over a range of text. Window edges are snapped to whitespace
/// so words are never cut in half (unless a single "word" is longer than half the window).
/// </summary>
internal static class FixedWindowSplitter
{
    public static IReadOnlyList<TextSpan> Split(string text, TextSpan range, int size, int overlap)
    {
        var spans = new List<TextSpan>();
        var start = SkipWhitespace(text, range.Start, range.End);

        while (start < range.End)
        {
            var end = Math.Min(start + size, range.End);
            if (end < range.End)
            {
                end = SnapBackToWhitespace(text, start, end, minLength: size / 2);
            }

            spans.Add(new TextSpan(start, TrimEnd(text, start, end)));

            if (end >= range.End)
            {
                break;
            }

            // Step back by the overlap, but always move forward by at least one character.
            var next = Math.Max(end - overlap, start + 1);
            next = SnapForwardToWordStart(text, next, end);
            start = SkipWhitespace(text, next, range.End);
        }

        return spans;
    }

    /// <summary>Finds the last whitespace at or before <paramref name="end"/>; falls back to a hard cut.</summary>
    private static int SnapBackToWhitespace(string text, int start, int end, int minLength)
    {
        for (var i = end; i > start + minLength; i--)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                return i;
            }
        }

        return end;
    }

    /// <summary>If <paramref name="position"/> is in the middle of a word, moves it to the end of that word.</summary>
    private static int SnapForwardToWordStart(string text, int position, int limit)
    {
        var isMidWord = position > 0 && !char.IsWhiteSpace(text[position - 1]);
        while (isMidWord && position < limit && !char.IsWhiteSpace(text[position]))
        {
            position++;
        }

        return position;
    }

    private static int SkipWhitespace(string text, int position, int limit)
    {
        while (position < limit && char.IsWhiteSpace(text[position]))
        {
            position++;
        }

        return position;
    }

    private static int TrimEnd(string text, int start, int end)
    {
        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        return end;
    }
}
