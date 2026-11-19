using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace RagPoc.Web.Services;

/// <summary>Cost and abuse limits. Bound from the "Rag:Limits" configuration section.</summary>
public sealed class UsageLimitOptions
{
    public const string SectionName = "Rag:Limits";

    /// <summary>Longest question or search accepted; every question is sent to the model.</summary>
    public int MaxQuestionLength { get; set; } = 1000;

    /// <summary>AI answers one browser tab may request per minute (each one is an LLM call).</summary>
    public int AnswersPerMinute { get; set; } = 10;

    /// <summary>Searches one browser tab may run per minute (search-as-you-type embeds the query on each pause).</summary>
    public int SearchesPerMinute { get; set; } = 120;

    /// <summary>Most bytes one upload (all selected files together) may contain.</summary>
    public long MaxUploadBytes { get; set; } = 100 * 1024 * 1024;

    /// <summary>Files read at the same time across all users; each is buffered in memory while it is read.</summary>
    public int MaxConcurrentExtractions { get; set; } = 2;

    /// <summary>
    /// Longest time reading one file (extracting its text) may take. A file that takes longer is refused, so a damaged or
    /// crafted file can't hold one of the <see cref="MaxConcurrentExtractions"/> slots for ever.
    /// </summary>
    public TimeSpan ExtractionTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Page loads and connections per minute from one IP address.</summary>
    public int RequestsPerMinutePerIp { get; set; } = 120;
}

/// <summary>
/// Per-tab rate limits for searches and AI answers (scoped to the Blazor circuit). A Blazor Server UI talks over
/// one long-lived connection, so HTTP rate limiting alone can't see these actions; the IP-based HTTP limiter in
/// Program.cs caps how many tabs one client can open.
/// </summary>
public sealed class UsageLimiter : IDisposable
{
    private readonly TokenBucketRateLimiter _answers;
    private readonly TokenBucketRateLimiter _searches;

    public UsageLimiter(IOptions<UsageLimitOptions> options)
    {
        Options = options.Value;
        _answers = PerMinute(Options.AnswersPerMinute);
        _searches = PerMinute(Options.SearchesPerMinute);
    }

    public UsageLimitOptions Options { get; }

    public const string TooManyAnswersMessage = "You've asked a lot of questions in a short time. Please wait a minute and try again.";

    public const string TooManySearchesMessage = "Too many searches in a short time. Please wait a moment and try again.";

    public string QuestionTooLongMessage => $"Please keep questions under {Options.MaxQuestionLength:N0} characters.";

    public bool IsTooLong(string? text) => text is not null && text.Length > Options.MaxQuestionLength;

    public bool TryStartAnswer() => TryAcquire(_answers);

    public bool TryStartSearch() => TryAcquire(_searches);

    public void Dispose()
    {
        _answers.Dispose();
        _searches.Dispose();
    }

    private static bool TryAcquire(RateLimiter limiter)
    {
        using var lease = limiter.AttemptAcquire();
        return lease.IsAcquired;
    }

    private static TokenBucketRateLimiter PerMinute(int count) => new(new TokenBucketRateLimiterOptions
    {
        TokenLimit = Math.Max(1, count),
        TokensPerPeriod = Math.Max(1, count),
        ReplenishmentPeriod = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
        AutoReplenishment = true,
    });
}
