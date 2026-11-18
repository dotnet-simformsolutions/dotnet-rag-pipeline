using RagPoc.Web.Services;
using Opts = Microsoft.Extensions.Options.Options;

namespace RagPoc.Tests.Web;

public class UsageLimiterTests
{
    [Fact]
    public void Answers_beyond_the_per_minute_limit_are_refused()
    {
        using var limiter = new UsageLimiter(Opts.Create(new UsageLimitOptions { AnswersPerMinute = 2 }));

        Assert.True(limiter.TryStartAnswer());
        Assert.True(limiter.TryStartAnswer());
        Assert.False(limiter.TryStartAnswer());
        Assert.True(limiter.TryStartSearch()); // separate budget
    }

    [Fact]
    public void Questions_longer_than_the_limit_are_rejected()
    {
        using var limiter = new UsageLimiter(Opts.Create(new UsageLimitOptions { MaxQuestionLength = 10 }));

        Assert.False(limiter.IsTooLong("short"));
        Assert.True(limiter.IsTooLong(new string('a', 11)));
    }
}
