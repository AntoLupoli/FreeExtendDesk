# Installs the FreeExtend app on the connected Android tablet (builds the APK first if it is missing).
#
# Usage: powershell -NoProfile -File .\tools\install-app.ps1            (skips if the app is already installed)
#        powershell -NoProfile -File .\tools\install-app.ps1 -Force     (rebuilds and reinstalls)
#
# Needs: adb (Android SDK platform-tools), a tablet with USB debugging authorized, and for the build a JDK 17 and the Android SDK.
param([switch]$Force)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. "$PSScriptRoot\env.ps1" | Out-Null

$devices = (& adb devices) -join "`n"
if ($devices -match 'unauthorized') { throw "The tablet has not authorized this PC: on the tablet, accept 'Allow USB debugging'." }
if ($devices -notmatch '\tdevice') { throw 'No tablet connected: check the USB-C cable and that USB debugging is on.' }

$package = 'it.freeextend.display'
$installed = [bool]((& adb shell pm list packages $package) -match "package:$([regex]::Escape($package))\s*$")
if ($installed -and -not $Force) { Write-Host 'App already installed.'; return }

$apk = Join-Path $root 'android\app\build\outputs\apk\debug\app-debug.apk'
function Get-ReleaseApk([string]$dest) {
    # Downloads the prebuilt APK from the latest GitHub release and checks it against the published SHA-256.
    # Returns $true on success; on any problem returns $false so the caller falls back to building.
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $rel = Invoke-RestMethod 'https://api.github.com/repos/AntoLupoli/FreeExtendDesk/releases/latest' -Headers @{ 'User-Agent' = 'FreeExtend-installer' }
        $apkAsset = $rel.assets | Where-Object name -eq 'app-debug.apk' | Select-Object -First 1
        $shaAsset = $rel.assets | Where-Object name -eq 'app-debug.apk.sha256' | Select-Object -First 1
        if (-not $apkAsset -or -not $shaAsset) { Write-Host 'No prebuilt APK in the latest release.'; return $false }
        $expected = ((Invoke-RestMethod $shaAsset.browser_download_url -Headers @{ 'User-Agent' = 'FreeExtend-installer' }) -split '\s+')[0].Trim().ToLower()
        New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
        $tmp = "$dest.download"
        Invoke-WebRequest $apkAsset.browser_download_url -OutFile $tmp -Headers @{ 'User-Agent' = 'FreeExtend-installer' }
        $actual = (Get-FileHash $tmp -Algorithm SHA256).Hash.ToLower()
        if ($actual -ne $expected) { Remove-Item $tmp -Force; Write-Host 'Downloaded APK does not match its SHA-256: discarded.'; return $false }
        Move-Item $tmp $dest -Force
        Write-Host "Prebuilt APK downloaded ($($rel.tag_name)), SHA-256 verified."
        return $true
    } catch { Write-Host "Could not download the prebuilt APK: $($_.Exception.Message)"; return $false }
}

$haveApk = Test-Path $apk
if (-not $Force -and -not $haveApk) { $haveApk = Get-ReleaseApk $apk }
if ($Force -or -not $haveApk) {
    Write-Host 'Building the Android app (Gradle)...'
    $localProps = Join-Path $root 'android\local.properties'
    if (-not (Test-Path $localProps)) {
        # local.properties is not in the repository: tell Gradle where this PC's Android SDK is.
        $sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, (Join-Path $env:LOCALAPPDATA 'Android\Sdk')) |
            Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
        if (-not $sdk) { throw "Android SDK not found: set ANDROID_HOME, install it in %LOCALAPPDATA%\Android\Sdk, or create android\local.properties with sdk.dir=..." }
        Set-Content $localProps ('sdk.dir=' + $sdk.Replace('\', '/')) -Encoding ascii
    }
    Push-Location (Join-Path $root 'android')
    try { & .\gradlew.bat assembleDebug --console=plain -q } finally { Pop-Location }
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $apk)) { throw 'Building the Android app failed (needs a JDK 17 and the Android SDK).' }
}
Write-Host "Installing the app on the tablet ($package)..."
$out = (& adb install -r $apk) -join "`n"
if ($out -notmatch 'Success') { throw "Installing on the tablet failed:`n$out" }
Write-Host 'App installed.'
