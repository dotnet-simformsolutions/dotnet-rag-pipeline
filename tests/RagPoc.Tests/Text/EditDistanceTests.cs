using RagPoc.Core.Text;

namespace RagPoc.Tests.Text;

public class EditDistanceTests
{
    [Theory]
    [InlineData("laptop", "laptop", 0)]
    [InlineData("laptp", "laptop", 1)]
    [InlineData("polciy", "policy", 1)]
    [InlineData("parentel", "parental", 1)]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("", "abc", 3)]
    public void Computes_insertions_deletions_substitutions_and_swaps(string a, string b, int expected) =>
        Assert.Equal(expected, EditDistance.Compute(a, b));

    [Fact]
    public void Stops_early_once_the_maximum_is_exceeded() =>
        Assert.Equal(2, EditDistance.Compute("completely", "different", maxDistance: 1));

    [Fact]
    public void A_swap_late_in_the_word_is_still_found_within_the_maximum() =>
        Assert.Equal(1, EditDistance.Compute("abdc", "abcd", maxDistance: 1));
}
