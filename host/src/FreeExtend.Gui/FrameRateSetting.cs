namespace FreeExtend.Gui;

/// <summary>The frame rate chosen in the window, kept between runs in a small text file in the user profile.</summary>
internal sealed class FrameRateSetting(string path)
{
    public const int Default = 60;
    public static readonly int[] Choices = { 30, 60, 90 };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FreeExtend", "fps.txt");

    public int Load()
    {
        try { return int.TryParse(File.ReadAllText(path).Trim(), out int v) && Choices.Contains(v) ? v : Default; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Default; }
    }

    public void Save(int fps)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, fps.ToString());
    }

    public void Delete()
    {
        if (File.Exists(path)) File.Delete(path);
    }
}
