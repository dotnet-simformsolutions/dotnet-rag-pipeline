using RagPoc.Core.Chunking;

namespace RagPoc.Tests.Chunking;

/// <summary>Review finding RPOC-011: section paths follow Markdown's own rules for headings.</summary>
public class SectionOutlineTests
{
    private static string? PathAt(string text, string passageStart, string? title = null) =>
        SectionOutline.Parse(text).PathAt(text.IndexOf(passageStart, StringComparison.Ordinal), title);

    [Fact]
    public void Comments_inside_fenced_code_blocks_are_not_headings()
    {
        const string Text =
            """
            # Install
            Run the installer.
            ```bash
            # install the dependencies first
            apt-get install curl
            ```
            After installation, restart the service.
            ~~~yaml
            # port settings
            port: 8080
            ~~~
            ## Configure
            Set the port in the settings file.
            """;

        Assert.Equal("Install", PathAt(Text, "After installation"));
        Assert.Equal("Install › Configure", PathAt(Text, "Set the port"));
    }

    [Theory]
    [InlineData("## C#", "C#")]
    [InlineData("## F# basics", "F# basics")]
    [InlineData("## Closed heading ##", "Closed heading")]
    [InlineData("### Spaces then hashes   ###  ", "Spaces then hashes")]
    public void A_hash_is_only_a_closing_sequence_after_a_space(string heading, string expected)
    {
        var text = $"{heading}\nBody text.";

        Assert.Equal(expected, PathAt(text, "Body"));
    }

    [Theory]
    [InlineData("#hashtag")]
    [InlineData("    # indented code")]
    public void Lines_that_only_look_like_headings_are_not_headings(string line)
    {
        var text = $"# Policy\n{line}\nBody text.";

        Assert.Equal("Policy", PathAt(text, "Body"));
    }

    [Fact]
    public void Underlined_headings_count()
    {
        const string Text = "Leave Policy\n============\nIntro.\n\nSick Leave\n----------\nTen days a year.";

        Assert.Equal("Leave Policy", PathAt(Text, "Intro"));
        Assert.Equal("Leave Policy › Sick Leave", PathAt(Text, "Ten days"));
    }

    [Fact]
    public void A_horizontal_rule_after_a_blank_line_is_not_an_underline()
    {
        const string Text = "# Policy\nFirst part.\n\n---\n\nSecond part.";

        Assert.Equal("Policy", PathAt(Text, "Second part"));
    }

    [Fact]
    public void A_list_item_followed_by_a_rule_is_not_a_heading()
    {
        const string Text = "# Policy\n- one item\n---\nAfter the list.";

        Assert.Equal("Policy", PathAt(Text, "After the list"));
    }
}
