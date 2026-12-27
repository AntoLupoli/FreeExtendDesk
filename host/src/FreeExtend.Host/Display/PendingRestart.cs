using Microsoft.Win32;

namespace FreeExtend.Host.Display;

/// <summary>Is Windows waiting for a restart to finish an update? Seen to leave screen capture delivering no frames until the restart.</summary>
public static class PendingRestart
{
    public static bool Check()
    {
        foreach (var path in new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
        })
        {
            try { using var key = Registry.LocalMachine.OpenSubKey(path); if (key != null) return true; }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { }
        }
        return false;
    }
}
