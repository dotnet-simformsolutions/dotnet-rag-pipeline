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
