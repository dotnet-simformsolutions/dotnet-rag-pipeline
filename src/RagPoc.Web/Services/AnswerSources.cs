using RagPoc.Core.Models;

namespace RagPoc.Web.Services;

/// <summary>
/// What an AI answer may cite: how many passages the model was given, so citation [n] is valid for 1 ≤ n ≤ that count.
/// Which sites an answer may link to is decided by <see cref="AnswerLinkPolicy"/> (configuration), not by the passages.
/// </summary>
public sealed record AnswerSources(int PassageCount)
{
    public static AnswerSources None { get; } = new(0);

    public static AnswerSources From(IReadOnlyList<RetrievedChunk> passages)
    {
        ArgumentNullException.ThrowIfNull(passages);
        return new AnswerSources(passages.Count);
    }

    public bool IsValidCitation(int number) => number >= 1 && number <= PassageCount;
}
