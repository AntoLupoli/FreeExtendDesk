namespace FreeExtend.Host.Encode;

/// <summary>
/// Lets through at most <paramref name="fps"/> frames per second on average. It follows a timetable instead of asking a minimum gap between
/// frames: with a minimum gap the output snaps to a divisor of the source rate (a 120 Hz desktop capped at 90 would give 60).
/// </summary>
public sealed class FrameRateLimiter(int fps)
{
    private readonly long _intervalUs = 1_000_000L / fps;
    private long _nextUs = long.MinValue / 2;

    public bool IsDue(long nowUs) => nowUs + _intervalUs / 4 >= _nextUs;          // a little early is fine: the timetable keeps the average

    public void Accept(long nowUs) =>
        _nextUs = Math.Max(_nextUs, nowUs - _intervalUs / 2) + _intervalUs;       // after a pause, restart from now instead of catching up
}
