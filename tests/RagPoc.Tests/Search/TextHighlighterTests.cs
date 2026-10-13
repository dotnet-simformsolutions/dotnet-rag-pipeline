using RagPoc.Core.Search;

namespace RagPoc.Tests.Search;

public class TextHighlighterTests
{
    [Theory]
    [InlineData("You get 24 days of annual leave.", true)]
    [InlineData("Annual\nleave accrues monthly.", true)]
    [InlineData("annual-leave requests", true)]
    [InlineData("annual sick leave", false)]
    [InlineData("biannual leave", false)]
    public void Phrase_patterns_match_the_words_in_order(string text, bool expected) =>
        Assert.Equal(expected, TextHighlighter.BuildPhrasePattern("annual leave").IsMatch(text));

    [Fact]
    public void Matches_cover_inflected_words_and_merge_when_they_touch()
    {
        const string text = "Leaving early? Annual leave rules apply.";

        var matches = TextHighlighter.FindMatches(text, new HashSet<string> { "leav" }, [TextHighlighter.BuildPhrasePattern("annual leave")]);

        Assert.Equal(["Leaving", "Annual leave"], matches.Select(m => text.Substring(m.Start, m.Length)));
    }

    [Fact]
    public void Snippets_prefer_the_part_with_different_query_words_over_repeats()
    {
        var text = "Sick leave, leave carry-over and leave requests are handled here. " +
                   string.Join(' ', Enumerable.Repeat("filler", 60)) +
                   " Primary caregivers receive 16 weeks of parental leave.";
        var matches = TextHighlighter.FindMatches(text, new HashSet<string> { "parental", "leav" }, []);

        var snippet = TextHighlighter.BuildSnippet(text, matches, maxLength: 120);

        Assert.Contains(snippet.Segments, s => s.IsMatch && s.Text == "parental");
    }

    [Fact]
    public void Snippets_are_cut_around_the_matches_on_word_boundaries()
    {
        var text = string.Join(' ', Enumerable.Repeat("filler", 80)) + " the laptop must be reported " + string.Join(' ', Enumerable.Repeat("filler", 80));
        var start = text.IndexOf("laptop", StringComparison.Ordinal);

        var snippet = TextHighlighter.BuildSnippet(text, [new(start, "laptop".Length)], maxLength: 120);

        Assert.True(snippet.StartsMidText);
        Assert.True(snippet.EndsMidText);
        Assert.Contains(snippet.Segments, s => s.IsMatch && s.Text == "laptop");
        var joined = string.Concat(snippet.Segments.Select(s => s.Text));
        Assert.True(joined.Length <= 120);
        Assert.StartsWith("filler", joined.TrimStart(), StringComparison.Ordinal);
    }
}
