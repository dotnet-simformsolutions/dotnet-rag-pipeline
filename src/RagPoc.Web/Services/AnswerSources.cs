using System.Text.RegularExpressions;
using RagPoc.Core.Models;

namespace RagPoc.Web.Services;

/// <summary>
/// What an AI answer may refer to: how many passages the model was given (so citation [n] is valid for 1 ≤ n ≤ that
/// count), and which web hosts and mail domains those passages mention (so the answer can only link to those).
/// </summary>
public sealed partial record AnswerSources(int PassageCount, IReadOnlySet<string> LinkHosts)
{
    public static AnswerSources None { get; } = new(0, new HashSet<string>());

    public static AnswerSources From(IReadOnlyList<RetrievedChunk> passages)
    {
        ArgumentNullException.ThrowIfNull(passages);

        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var passage in passages)
        {
            foreach (Match match in UrlHost().Matches(passage.Chunk.Text))
            {
                hosts.Add(NormalizeHost(match.Groups["host"].Value));
            }

            foreach (Match match in MailDomain().Matches(passage.Chunk.Text))
            {
                hosts.Add(NormalizeHost(match.Groups["host"].Value));
            }
        }

        return new AnswerSources(passages.Count, hosts);
    }

    public bool IsValidCitation(int number) => number >= 1 && number <= PassageCount;

    /// <summary>True when the link points to a host (or, for mailto, a mail domain) that one of the passages mentions.</summary>
    public bool AllowsLink(string? href)
    {
        if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(href, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.Scheme == Uri.UriSchemeMailto
            ? href[(href.LastIndexOf('@') + 1)..].Split('?')[0]
            : uri.Host;

        return host.Length > 0 && LinkHosts.Contains(NormalizeHost(host));
    }

    private static string NormalizeHost(string host)
    {
        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    [GeneratedRegex(@"\bhttps?://(?<host>[A-Za-z0-9.-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex UrlHost();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@(?<host>[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+)")]
    private static partial Regex MailDomain();
}
