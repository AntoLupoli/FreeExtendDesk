using FreeExtend.Host.Display;
using Xunit;

namespace FreeExtend.Host.Tests;

public class FrameRatePlanTests
{
    // The driver has no 30 Hz mode: at 30 fps the monitor stays at 60 Hz and only every other frame is sent.
    [Theory]
    [InlineData(30, 90, 60, 30)]
    [InlineData(60, 90, 60, 60)]
    [InlineData(90, 90, 90, 90)]
    [InlineData(90, 60, 60, 60)]     // a 60 Hz tablet cannot show 90
    [InlineData(30, 30, 30, 30)]
    public void Monitor_refresh_and_sent_frames(int fps, int tabletHz, int displayHz, int sentFps)
    {
        Assert.Equal(displayHz, FrameRatePlan.DisplayHz(fps, tabletHz));
        Assert.Equal(sentFps, FrameRatePlan.EncodeFps(fps, displayHz));
    }

    private static readonly DisplayMode[] Driver =
    {
        new(2304, 1440, 60), new(2304, 1440, 90), new(1920, 1200, 60), new(1920, 1200, 90), new(2560, 1600, 90),
    };

    // Measured: the AMD integrated encoder needs 10.5 ms for 2304x1440 (no margin at 90 fps) and 8.4 ms for 1920x1200.
    [Theory]
    [InlineData(90, "AMD Radeon(TM) Graphics", 1920, 1200)]
    [InlineData(90, "NVIDIA GeForce RTX 3050 Laptop GPU", 2304, 1440)]
    [InlineData(60, "AMD Radeon(TM) Graphics", 2304, 1440)]
    public void At_90_fps_an_integrated_card_gets_a_smaller_picture(int hz, string gpu, int width, int height)
    {
        var mode = ModeSelector.Choose(new(2304, 1440, hz), Driver, FrameRatePlan.MaxPixels(hz, gpu));
        Assert.Equal(new DisplayMode(width, height, hz), mode);
    }

    [Fact]
    public void Without_a_smaller_mode_of_the_same_shape_the_size_limit_is_ignored()
    {
        var only = new DisplayMode[] { new(2304, 1440, 90) };
        Assert.Equal(only[0], ModeSelector.Choose(new(2304, 1440, 90), only, FrameRatePlan.MaxPixels(90, "AMD Radeon(TM) Graphics")));
    }
}
