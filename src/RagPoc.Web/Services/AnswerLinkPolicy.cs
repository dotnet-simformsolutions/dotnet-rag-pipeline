using System.Globalization;

namespace RagPoc.Web.Services;

/// <summary>Which sites links in AI answers may point to. Bound from the "Rag:Answers" configuration section.</summary>
public sealed class AnswerLinkOptions
{
    public const string SectionName = "Rag:Answers";

    /// <summary>
    /// Host names whose links stay clickable in an AI answer, subdomains included ("northwind.example" also allows
    /// "intranet.northwind.example"). Typically your organisation's own domains. A link to any other site is shown as
    /// text, with its address, so the reader sees where it would go. Empty: no link in an answer is clickable.
    /// </summary>
    public IList<string> AllowedLinkHosts { get; init; } = [];
}

/// <summary>
/// Decides whether a link in an AI answer stays clickable. The allowed hosts come from configuration, never from the
/// documents: uploaded documents are untrusted (prompt injection), and a document that asks the model to add a link
/// always mentions that link itself, so an allow-list built from the passages would let it vouch for its own address.
/// </summary>
public sealed class AnswerLinkPolicy
{
    private static readonly IdnMapping Idn = new();
    private static readonly string[] RecipientFields = ["to", "cc", "bcc"];

    private readonly string[] _hosts;

    public AnswerLinkPolicy(IEnumerable<string> allowedHosts)
    {
        ArgumentNullException.ThrowIfNull(allowedHosts);
        _hosts = allowedHosts
            .Select(host => ToAsciiHost(host.Trim().TrimStart('*', '.')))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>A policy that allows no link: every link in an answer is shown as text.</summary>
    public static AnswerLinkPolicy None { get; } = new([]);

    public IReadOnlyList<string> AllowedHosts => _hosts;

    /// <summary>
    /// True for an http, https or mailto link whose host is allowed. For mailto, the recipient's domain counts (not text
    /// in the query string), and every extra recipient (to, cc, bcc) must be allowed too.
    /// </summary>
    public bool IsAllowed(string? href)
    {
        if (_hosts.Length == 0 || string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(href, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        {
            return IsAllowedHost(uri.IdnHost);
        }

        if (uri.Scheme != Uri.UriSchemeMailto)
        {
            return false;
        }

        // An encoded '@' in the user part ("attacker%40evil.example@allowed.example") hides a second address.
        return !Uri.UnescapeDataString(uri.UserInfo).Contains('@', StringComparison.Ordinal)
            && IsAllowedHost(uri.IdnHost)
            && QueryRecipients(uri.Query).All(IsAllowedAddress);
    }

    private bool IsAllowedHost(string? host)
    {
        var normalized = ToAsciiHost(host);
        return normalized is not null
            && _hosts.Any(allowed => normalized == allowed || normalized.EndsWith("." + allowed, StringComparison.Ordinal));
    }

    private bool IsAllowedAddress(string address)
    {
        var at = address.LastIndexOf('@');
        return at > 0 && address.IndexOf('@', StringComparison.Ordinal) == at && IsAllowedHost(address[(at + 1)..]);
    }

    private static IEnumerable<string> QueryRecipients(string query)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            var name = separator < 0 ? pair : pair[..separator];
            if (separator < 0 || !RecipientFields.Contains(Uri.UnescapeDataString(name), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            // RFC 6068: mailto queries are percent-encoded; '+' is a literal plus (user+tag@example.org), not a space.
            foreach (var address in Uri.UnescapeDataString(pair[(separator + 1)..]).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                yield return address;
            }
        }
    }

    /// <summary>Lower-case ASCII (punycode) form without a trailing dot, or null when it is not a valid host name.</summary>
    private static string? ToAsciiHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        try
        {
            return Idn.GetAscii(host.Trim().TrimEnd('.')).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
