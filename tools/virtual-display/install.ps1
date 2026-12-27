# Installs the Virtual Display Driver (the video driver only) with devcon, without VDD Control, and writes its configuration.
# Usage (PowerShell as administrator):
#   powershell -ExecutionPolicy Bypass -File .\tools\virtual-display\install.ps1
#   ... -Gpu "NVIDIA GeForce RTX 3050 Laptop GPU"   graphics card that hosts the virtual monitor (the same as the encoder); default: the one driving the main screen
#   ... -ExtraModes 1920x1080,2560x1440             extra resolutions for your tablet (the driver offers three by default, all 16:10)
#   ... -ConfigOnly [-OutFile file.xml]             only writes the configuration, without installing (no administrator needed)
#
# What it does, in order:
#   1. downloads the driver if missing (get-driver.ps1: SHA256 hash and SignPath signature verified);
#   2. picks the graphics card and writes the configuration to C:\VirtualDisplayDriver\vdd_settings.xml;
#   3. installs the Root\MttVDD device with devcon.exe (Microsoft-signed);
#   4. prints the resulting screens and device.
# It does not touch test signing, Secure Boot or the audio driver. To remove: remove.ps1.
param(
    [string]$Gpu = '',
    [string[]]$ExtraModes = @(),
    [switch]$ConfigOnly,
    [string]$OutFile = ''
)
$ErrorActionPreference = 'Stop'

$template = Join-Path $PSScriptRoot 'vdd_settings.freeextend.xml'
if (-not (Test-Path $template)) { throw "Missing file: $template" }

# --- graphics card ------------------------------------------------------------------------------
function Get-GraphicsAdapters {
    @(Get-CimInstance Win32_VideoController |
        Where-Object { $_.Name -and $_.Name -notmatch 'Microsoft Basic|Remote|Virtual Display|Parsec|Meta Virtual|Mirage' } |
        ForEach-Object { $_.Name } | Select-Object -Unique)
}

function Get-PrimaryAdapterName {
    if (-not ('FxPrimaryDisplay' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class FxPrimaryDisplay {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DisplayDevice {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice info, uint flags);
    public static string AdapterName() {
        for (uint i = 0; ; i++) {
            DisplayDevice d = new DisplayDevice();
            d.cb = Marshal.SizeOf(typeof(DisplayDevice));
            if (!EnumDisplayDevices(null, i, ref d, 0)) return null;
            if ((d.StateFlags & 4) != 0) return d.DeviceString;    // DISPLAY_DEVICE_PRIMARY_DEVICE
        }
    }
}
'@
    }
    [FxPrimaryDisplay]::AdapterName()
}

# The default is the card that drives the main screen. With the virtual monitor on another card (for example the NVIDIA card of a laptop),
# Windows has to copy every frame between the two: on battery that card is power limited and the tablet drops to a few frames per second.
function Select-Gpu([string]$wanted, [string[]]$adapters) {
    if ($wanted) { return $wanted }
    if ($adapters.Count -eq 0) { throw 'No graphics card found: name the one to use with -Gpu "name".' }
    $primary = Get-PrimaryAdapterName
    if ($primary -and ($adapters -contains $primary)) { return $primary }
    return $adapters[0]
}

$adapters = Get-GraphicsAdapters
$gpuName = Select-Gpu $Gpu $adapters
Write-Host "Graphics card for the virtual monitor: $gpuName"

# --- configuration ------------------------------------------------------------------------------
[xml]$xml = Get-Content $template -Raw
$xml.vdd_settings.gpu.friendlyname = [string]$gpuName
foreach ($m in $ExtraModes) {
    if ($m -notmatch '^(\d{3,5})x(\d{3,5})$') { throw "Invalid resolution '$m': use the format WIDTHxHEIGHT, for example 1920x1080." }
    $r = $xml.CreateElement('resolution')
    foreach ($pair in @(@('width', $Matches[1]), @('height', $Matches[2]), @('refresh_rate', '60'))) {
        $e = $xml.CreateElement($pair[0]); $e.InnerText = $pair[1]; [void]$r.AppendChild($e)
    }
    [void]$xml.vdd_settings.resolutions.AppendChild($r)
}

if ($ConfigOnly) {
    $target = if ($OutFile) { $OutFile } else { Join-Path $PSScriptRoot 'vdd_settings.generated.xml' }
    $xml.Save($target)
    Write-Host "Configuration written to $target (nothing installed)."
    return
}

# --- installation (needs administrator) ----------------------------------------------------------
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw 'PowerShell as administrator is required (right-click > Run as administrator).' }

& (Join-Path $PSScriptRoot 'get-driver.ps1')

$root   = Join-Path $PSScriptRoot 'vdd-download\extracted'
$drvDir = Join-Path $root 'SignedDrivers\x86\VDD'     # (the folder is called "x86" but holds the x64 driver, INF NTamd64)
$devcon = Join-Path $root 'Dependencies\devcon.exe'
$inf    = Join-Path $drvDir 'MttVDD.inf'
foreach ($p in $devcon, $inf) { if (-not (Test-Path $p)) { throw "Missing file: $p" } }

Write-Host '1) Checking signatures...'
foreach ($f in 'MttVDD.dll', 'mttvdd.cat') {
    $s = Get-AuthenticodeSignature (Join-Path $drvDir $f)
    if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch 'SignPath Foundation') {
        throw "Invalid signature on ${f}: $($s.Status) / $($s.SignerCertificate.Subject)"
    }
    Write-Host "   $f OK ($($s.SignerCertificate.Subject -replace ',.*$',''))"
}

Write-Host '2) Configuration in C:\VirtualDisplayDriver ...'
New-Item -ItemType Directory -Force 'C:\VirtualDisplayDriver' | Out-Null
$xml.Save('C:\VirtualDisplayDriver\vdd_settings.xml')

# devcon install always creates a NEW device: running this script twice would give two virtual monitors that fight over the output.
$existing = @(Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object {
    $_.InstanceId -like 'ROOT\DISPLAY\*' -and
    ((Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName DEVPKEY_Device_HardwareIds -ErrorAction SilentlyContinue).Data -contains 'Root\MttVDD')
})
if ($existing.Count -gt 0) {
    Write-Host "3) The Root\MttVDD device is already installed ($($existing[0].InstanceId)): not installing a second one."
    if ($existing.Count -gt 1) {
        Write-Host "   WARNING: $($existing.Count) copies found. Remove the extra ones (administrator): pnputil /remove-device `"$($existing[1].InstanceId)`""
    }
    # The installed device reads the new configuration only when reloaded.
    try { & (Join-Path $PSScriptRoot 'vdd-pipe.ps1') -Command 'RELOAD_DRIVER' | Out-Null }
    catch { Write-Host "   Could not reload the driver ($($_.Exception.Message)): restart the PC to apply the configuration." }
} else {
    Write-Host '3) Installing the Root\MttVDD device ...'
    & $devcon install $inf 'Root\MttVDD'
    if ($LASTEXITCODE -ne 0) { throw "devcon returned code $LASTEXITCODE (see the message above)" }
}

Write-Host '4) Result:'
Start-Sleep -Seconds 3
Add-Type -AssemblyName System.Windows.Forms
[System.Windows.Forms.Screen]::AllScreens | ForEach-Object { "   $($_.DeviceName) $($_.Bounds.Width)x$($_.Bounds.Height) primary=$($_.Primary)" }
Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Select-Object Status, FriendlyName | Format-Table -AutoSize | Out-String | Write-Host
Write-Host 'The new monitor shows up as "not attached": FreeExtend attaches it by itself when the tablet connects.'
