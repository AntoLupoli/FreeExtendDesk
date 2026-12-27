using FreeExtend.Host.Display;

namespace FreeExtend.Host;

/// <summary>
/// Comando <c>setup-gpu</c>: imposta "Prestazioni elevate" (Impostazioni > Sistema > Schermo > Grafica) solo per questo eseguibile.
/// Serve su un portatile con due schede: senza, l'encoder NVIDIA non si attiva. Si annulla con <c>setup-gpu --remove</c>.
/// </summary>
internal static class SetupGpu
{
    /// <summary>
    /// Exit code 0 if the preference of this executable matches what the virtual monitor's card needs, 1 otherwise (used by
    /// Start-FreeExtend.ps1 and Setup.ps1, which then run <c>setup-gpu</c>).
    /// </summary>
    public static int Status()
    {
        string? exe = Environment.ProcessPath;
        bool set = exe != null && new GpuPreference().IsHighPerformance(exe);
        bool needed = GpuPreference.IsNeededFor(DriverModes.ReadInstalledGpu());
        Console.WriteLine(set ? $"High performance: set for {exe}" : $"High performance: NOT set for {exe}");
        Console.WriteLine($"Needed for the virtual monitor's graphics card: {(needed ? "yes" : "no")}");
        return set == needed ? 0 : 1;
    }

    public static int Run(bool remove = false)
    {
        string? exe = Environment.ProcessPath;
        if (exe == null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Run this command from FreeExtend.Host.exe (not with 'dotnet ...'): the preference is bound to the exe path.");
            return 2;
        }
        var pref = new GpuPreference();
        if (remove)
        {
            pref.Remove(exe);
            Console.WriteLine($"Graphics preference removed for: {exe}");
            return 0;
        }
        string? gpu = DriverModes.ReadInstalledGpu();
        if (!GpuPreference.IsNeededFor(gpu))
        {
            pref.Remove(exe);
            Console.WriteLine($"Not needed: the virtual monitor is on '{gpu}'. Made sure no preference is set for: {exe}");
            return 0;
        }
        bool was = pref.IsHighPerformance(exe);
        pref.SetHighPerformance(exe);
        Console.WriteLine(was ? $"Already set: {exe}" : $"Set 'High performance' only for: {exe}");
        Console.WriteLine("Undo with: setup-gpu --remove  (or in Settings > System > Display > Graphics). Now restart FreeExtend.");
        return 0;
    }
}
