using System.Text.RegularExpressions;

namespace RagPoc.Core.Chunking;

/// <summary>
/// Splits text into sentences. A sentence ends at '.', '!' or '?' followed by whitespace,
/// or at a line break (so headings and list items become their own "sentences").
/// Deliberately simple: good enough for a POC, not a full NLP sentence tokenizer.
/// </summary>
internal static partial class SentenceSplitter
{
    public static IReadOnlyList<TextSpan> Split(string text)
    {
        var spans = new List<TextSpan>();
        foreach (Match match in SentencePattern().Matches(text))
        {
            var end = match.Index + match.Length;
            while (end > match.Index && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }

            spans.Add(new TextSpan(match.Index, end));
        }

        return spans;
    }

    [GeneratedRegex(@"\S[^\n]*?(?:[.!?]+(?=\s|$)|$)", RegexOptions.Multiline)]
    private static partial Regex SentencePattern();
}
