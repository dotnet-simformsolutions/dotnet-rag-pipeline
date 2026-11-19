using RagPoc.Core.Models;

namespace RagPoc.Tests.Search;

public class SearchQueryTests
{
    [Fact]
    public void Quoted_phrases_and_excluded_words_are_parsed_out()
    {
        var query = SearchQuery.Parse("\"annual leave\" carry over -sick");

        Assert.Equal(["annual leave"], query.Phrases);
        Assert.Equal(["sick"], query.ExcludedTerms);
        Assert.Equal("annual leave carry over", query.Text);
        Assert.Equal(["annual", "leav", "carry"], query.Terms);
    }

    /// <summary>Review finding RPOC-016.</summary>
    [Fact]
    public void A_minus_before_a_quoted_phrase_excludes_the_phrase()
    {
        var query = SearchQuery.Parse("leave -\"sick leave\"");

        Assert.Equal(["sick leave"], query.ExcludedPhrases);
        Assert.Empty(query.Phrases);
        Assert.Empty(query.ExcludedTerms);
        Assert.Equal("leave", query.Text);
        Assert.Equal(["leav"], query.Terms);
    }

    [Fact]
    public void Inside_quotes_a_minus_sign_is_part_of_the_phrase()
    {
        var query = SearchQuery.Parse("\"paid -sick leave\" policy");

        Assert.Equal(["paid -sick leave"], query.Phrases);
        Assert.Empty(query.ExcludedTerms);
        Assert.Equal("paid -sick leave policy", query.Text);
    }

    [Fact]
    public void A_hyphen_inside_a_word_is_not_an_exclusion()
    {
        var query = SearchQuery.Parse("remote-first roles");

        Assert.Empty(query.ExcludedTerms);
        Assert.Contains("remot", query.Terms);
    }

    [Fact]
    public void Corrections_rewrite_only_the_misspelled_word()
    {
        var query = SearchQuery.Parse("Parentel leave \"for caregivers\"");

        var corrected = query.ApplyCorrections(new Dictionary<string, string> { ["parentel"] = "parental" });

        Assert.Equal("parental leave \"for caregivers\"", corrected);
    }

    [Fact]
    public void Term_labels_show_the_words_as_typed()
    {
        var labels = SearchQuery.Parse("Leaving policies").GetTermLabels();

        Assert.Equal("Leaving", labels["leav"]);
        Assert.Equal("policies", labels["policy"]);
    }
}
