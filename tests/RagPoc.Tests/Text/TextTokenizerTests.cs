using RagPoc.Core.Text;

namespace RagPoc.Tests.Text;

public class TextTokenizerTests
{
    [Theory]
    [InlineData("policies", "policy")]
    [InlineData("leaves", "leaving")]
    [InlineData("leave", "leaving")]
    [InlineData("days", "day")]
    [InlineData("reported", "reporting")]
    [InlineData("travelling", "travel")]
    [InlineData("stopped", "stop")]
    [InlineData("classes", "class")]
    [InlineData("carried", "carry")]
    [InlineData("files", "file")]
    public void Word_forms_with_the_same_meaning_share_a_term(string a, string b) =>
        Assert.Equal(TextTokenizer.Stem(a), TextTokenizer.Stem(b));

    [Theory]
    [InlineData("bring")]
    [InlineData("status")]
    [InlineData("analysis")]
    [InlineData("pass")]
    public void Words_that_only_look_inflected_are_left_alone(string word) =>
        Assert.Equal(word, TextTokenizer.Stem(word));

    [Fact]
    public void Tokens_keep_their_position_in_the_original_text()
    {
        const string text = "The Annual Leave policy";

        var tokens = TextTokenizer.TokenizeWithOffsets(text);

        Assert.Equal(["annual", "leav", "policy"], tokens.Select(t => t.Term));
        Assert.Equal(["Annual", "Leave", "policy"], tokens.Select(t => text.Substring(t.Start, t.Length)));
    }

    [Fact]
    public void Stop_words_and_single_letters_are_dropped_but_numbers_are_kept()
    {
        Assert.Equal(["24", "day"], TextTokenizer.Tokenize("I get 24 of the days"));
    }
}
