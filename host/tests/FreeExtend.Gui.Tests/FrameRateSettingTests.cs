namespace FreeExtend.Gui.Tests;

public class FrameRateSettingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-test-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "fps.txt");

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }

    [Fact]
    public void Default_is_60_when_nothing_was_saved() => Assert.Equal(60, new FrameRateSetting(File_).Load());

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(90)]
    public void Saved_choice_is_read_back(int fps)
    {
        new FrameRateSetting(File_).Save(fps);
        Assert.Equal(fps, new FrameRateSetting(File_).Load());
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("45")]
    [InlineData("")]
    public void Unusable_content_falls_back_to_60(string content)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(File_, content);
        Assert.Equal(60, new FrameRateSetting(File_).Load());
    }

    [Fact]
    public void Host_gets_the_chosen_frame_rate() =>
        Assert.Equal("stream --status --stop-on-stdin --fps 90", StreamSession.BuildArguments(90));
}
