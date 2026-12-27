namespace FreeExtend.Host.Display;

public readonly record struct DisplayMode(int Width, int Height, int RefreshHz);

public sealed class NoSuitableModeException(string message) : Exception(message);

/// <summary>
/// Turns the frame rate the user asked for into a monitor refresh and a sending rate. The driver offers 60 and 90 Hz only, so below 60 the
/// monitor stays at 60 Hz and the encoder skips frames.
/// </summary>
public static class FrameRatePlan
{
    public static int DisplayHz(int requestedFps, int tabletHz) => Math.Min(tabletHz, Math.Max(requestedFps, 60));

    public static int EncodeFps(int requestedFps, int displayHz) => Math.Min(requestedFps, displayHz);

    /// <summary>
    /// Largest picture that keeps up with the refresh. Above 60 Hz an integrated card (AMD, Intel) is limited to 1920x1200: measured on an AMD
    /// integrated encoder, 2304x1440 takes 10.5 ms a frame, too close to the 11 ms that 90 fps allows.
    /// </summary>
    public static long MaxPixels(int displayHz, string? virtualGpu) =>
        displayHz > 60 && !GpuPreference.IsNeededFor(virtualGpu) ? 1920L * 1200 : long.MaxValue;
}

public static class ModeSelector
{
    /// <summary>
    /// Sceglie il modo del monitor virtuale piu vicino a quello chiesto dal tablet: quello esatto se esiste; altrimenti, tra i modi con
    /// lo stesso rapporto d'aspetto, risoluzione e refresh non superiori al richiesto, il piu grande (poi il refresh piu alto).
    /// Mai un rapporto d'aspetto diverso: il tablet non deve mostrare bande nere ne immagini deformate.
    /// </summary>
    public static DisplayMode Choose(DisplayMode requested, IReadOnlyList<DisplayMode> supported)
    {
        foreach (var m in supported)
            if (m == requested) return m;

        DisplayMode? best = null;
        foreach (var m in supported)
        {
            bool sameAspect = (long)m.Width * requested.Height == (long)requested.Width * m.Height;
            if (!sameAspect || m.Width > requested.Width || m.Height > requested.Height || m.RefreshHz > requested.RefreshHz) continue;
            if (best is null || Better(m, best.Value)) best = m;
        }
        return best ?? throw new NoSuitableModeException(
            $"No driver mode fits {requested.Width}x{requested.Height}@{requested.RefreshHz} (same aspect ratio, not larger, refresh not higher).");
    }

    /// <summary>Like <see cref="Choose(DisplayMode, IReadOnlyList{DisplayMode})"/>, preferring modes of at most <paramref name="maxPixels"/>.</summary>
    public static DisplayMode Choose(DisplayMode requested, IReadOnlyList<DisplayMode> supported, long maxPixels)
    {
        var small = supported.Where(m => (long)m.Width * m.Height <= maxPixels).ToList();
        try { return Choose(requested, small); }
        catch (NoSuitableModeException) { return Choose(requested, supported); }
    }

    private static bool Better(DisplayMode a, DisplayMode b)
    {
        long areaA = (long)a.Width * a.Height, areaB = (long)b.Width * b.Height;
        return areaA != areaB ? areaA > areaB : a.RefreshHz > b.RefreshHz;
    }
}
