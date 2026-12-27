using FreeExtend.Host.Encode;
using Xunit;

namespace FreeExtend.Host.Tests;

public class FrameRateLimiterTests
{
    /// <summary>Feeds ten seconds of frames at <paramref name="sourceHz"/> and returns how many pass per second.</summary>
    private static double Passed(int targetFps, double sourceHz, int jitterUs = 0)
    {
        var limiter = new FrameRateLimiter(targetFps);
        var rnd = new Random(1);
        int accepted = 0, frames = (int)(sourceHz * 10);
        for (int i = 0; i < frames; i++)
        {
            long t = (long)(i * 1_000_000 / sourceHz) + (jitterUs == 0 ? 0 : rnd.Next(-jitterUs, jitterUs + 1));
            if (!limiter.IsDue(t)) continue;
            limiter.Accept(t);
            accepted++;
        }
        return accepted / 10.0;
    }

    [Theory]
    [InlineData(90, 120)]     // a 120 Hz desktop: a minimum-gap limiter lets only every other frame through (60)
    [InlineData(60, 120)]
    [InlineData(30, 120)]
    [InlineData(30, 60)]
    [InlineData(90, 90)]
    [InlineData(60, 60)]
    public void Average_rate_matches_the_target(int target, int source) => Assert.InRange(Passed(target, source), target - 1, target + 1);

    [Theory]
    [InlineData(60)]
    [InlineData(90)]
    public void Jitter_on_a_source_at_the_target_rate_loses_almost_nothing(int fps) =>
        Assert.InRange(Passed(fps, fps, jitterUs: 2000), fps * 0.97, fps + 1);

    [Fact]
    public void No_burst_after_a_pause()
    {
        var limiter = new FrameRateLimiter(60);
        limiter.Accept(0);
        Assert.True(limiter.IsDue(1_000_000));
        limiter.Accept(1_000_000);
        Assert.False(limiter.IsDue(1_001_000));
    }
}
