using RagPoc.Web.Services;

namespace RagPoc.Tests.Web;

/// <summary>
/// Which links in an AI answer stay clickable (review findings RPOC-001 and RPOC-004). Hosts come from configuration only:
/// an injected document always mentions the link it wants, so the passages can't be trusted to vouch for a host.
/// </summary>
public class AnswerLinkPolicyTests
{
    private static readonly AnswerLinkPolicy Northwind = new(["northwind.example"]);

    [Theory]
    [InlineData("https://northwind.example/leave", true)]
    [InlineData("https://intranet.northwind.example/leave", true)]   // subdomain
    [InlineData("HTTPS://Intranet.Northwind.Example./x", true)]      // case and trailing dot
    [InlineData("https://evil.example/login", false)]
    [InlineData("https://northwind.example.evil.example/", false)]   // allowed name as a prefix of another host
    [InlineData("https://evilnorthwind.example/", false)]            // allowed name as a suffix without a dot
    [InlineData("https://northwind.example@evil.example/", false)]   // user-info trick: the host is evil.example
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ftp://northwind.example/file", false)]
    [InlineData("/relative/link", false)]
    [InlineData("", false)]
    public void Web_links_are_allowed_only_for_configured_hosts(string href, bool expected) =>
        Assert.Equal(expected, Northwind.IsAllowed(href));

    [Theory]
    [InlineData("mailto:hr@northwind.example", true)]
    [InlineData("mailto:hr@northwind.example?subject=Leave%20request", true)]
    [InlineData("mailto:hr@northwind.example?cc=security@northwind.example", true)]
    [InlineData("mailto:user+tag@northwind.example", true)]
    [InlineData("mailto:attacker@evil.example?cc=hr@northwind.example", false)]  // RPOC-004: the recipient counts, not the cc
    [InlineData("mailto:hr@northwind.example?cc=attacker@evil.example", false)]  // every extra recipient must be allowed
    [InlineData("mailto:hr@northwind.example?bcc=a@northwind.example,b@evil.example", false)]
    [InlineData("mailto:hr@northwind.example,attacker@evil.example", false)]     // address list in the path
    [InlineData("mailto:attacker%40evil.example@northwind.example", false)]       // encoded '@' hiding a second address
    public void Mail_links_check_every_recipient(string href, bool expected) =>
        Assert.Equal(expected, Northwind.IsAllowed(href));

    [Fact]
    public void Without_configured_hosts_no_link_is_allowed() =>
        Assert.False(AnswerLinkPolicy.None.IsAllowed("https://northwind.example/"));

    [Fact]
    public void Configured_hosts_are_normalised()
    {
        var policy = new AnswerLinkPolicy([" *.Northwind.Example. ", "", "northwind.example"]);

        Assert.Equal(["northwind.example"], policy.AllowedHosts);
        Assert.True(policy.IsAllowed("https://www.northwind.example/"));
    }
}
