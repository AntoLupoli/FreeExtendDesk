# One-time setup of a PC, start to finish (double-click Setup.cmd in the project folder). Safe to run again: what is already there is kept.
#
#   1. .NET 8 SDK and adb (installed with winget if missing)
#   2. builds the PC program and the control window
#   3. installs or reconfigures the virtual monitor driver (administrator prompt)
#   4. aligns the graphics preference with the virtual monitor's card
#   5. installs the app on the tablet (if no prebuilt APK can be downloaded: JDK 17 and Android SDK, then builds it)
#   6. opens the control window
#
# -Check only reports what is present, and changes nothing.
param([switch]$Check, [switch]$NoStart)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

function Update-Path {
    $env:PATH = [Environment]::GetEnvironmentVariable('PATH', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('PATH', 'User')
}

function Install-WithWinget([string]$id) {
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) { throw "winget is missing: install '$id' by hand, then run Setup.cmd again." }
    Write-Host "Installing $id (winget may ask you to accept the terms)..."
    winget install --id $id --exact --source winget
    if ($LASTEXITCODE -ne 0) { throw "winget could not install $id (code $LASTEXITCODE)." }
    Update-Path
}

function Test-DotnetSdk { (Get-Command dotnet -ErrorAction SilentlyContinue) -and ((dotnet --list-sdks) -match '^([89]|\d\d)\.') }

function Test-Adb {
    try { . "$PSScriptRoot\env.ps1" 6>$null } catch { }     # only a probe: keep its "adb ready" line quiet
    [bool](Get-Command adb -ErrorAction SilentlyContinue) -or (Test-Path (Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'))
}

# A JDK 17 to 21: what the Android build of this project accepts.
function Find-Jdk {
    $candidates = @($env:JAVA_HOME)
    $candidates += @(Get-ChildItem (Join-Path $env:ProgramFiles 'Eclipse Adoptium') -Filter 'jdk-*' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
    $candidates += Join-Path $env:ProgramFiles 'Android\Android Studio\jbr'
    foreach ($dir in $candidates) {
        if (-not $dir -or -not (Test-Path (Join-Path $dir 'bin\javac.exe'))) { continue }
        $release = Get-Content (Join-Path $dir 'release') -Raw -ErrorAction SilentlyContinue
        if ($release -match 'JAVA_VERSION="(17|18|19|20|21)\b') { return $dir }
    }
    return $null
}

function Test-Driver {
    [bool](Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -like '*Virtual Display Driver*' })
}

Update-Path
if ($Check) {
    Write-Host ".NET 8 SDK:      $(if (Test-DotnetSdk) { 'found' } else { 'missing' })"
    Write-Host "adb:             $(if (Test-Adb) { 'found' } else { 'missing' })"
    Write-Host "Virtual monitor: $(if (Test-Driver) { 'installed' } else { 'not installed' })"
    Write-Host "JDK 17-21:       $(Find-Jdk)"
    return
}

# Running programs keep their files locked, so the build would fail halfway.
if (Get-Process FreeExtend, FreeExtend.Host -ErrorAction SilentlyContinue) { throw 'Close the FreeExtend window first, then run Setup.cmd again.' }

Write-Host '== 1/6 Tools'
if (-not (Test-DotnetSdk)) { Install-WithWinget 'Microsoft.DotNet.SDK.8' }
if (-not (Test-Adb)) { Install-WithWinget 'Google.PlatformTools' }
. "$PSScriptRoot\env.ps1" | Out-Null

Write-Host '== 2/6 Building the PC programs'
foreach ($project in 'FreeExtend.Host', 'FreeExtend.Gui') {
    dotnet build "$root\host\src\$project" -c Debug --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Building $project failed." }
}

Write-Host '== 3/6 Virtual monitor (Windows asks for administrator permission)'
$install = Join-Path $PSScriptRoot 'virtual-display\install.ps1'
$p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$install`""
if ($p.ExitCode -ne 0 -or -not (Test-Driver)) { throw "The driver installation failed. To see why, run as administrator: $install" }

Write-Host '== 4/6 Graphics preference'
$exe = Join-Path $root 'host\src\FreeExtend.Host\bin\Debug\net8.0-windows\FreeExtend.Host.exe'
$gpuCount = @(Get-CimInstance Win32_VideoController |
    Where-Object { $_.Name -and $_.Name -notmatch 'Microsoft Basic|Remote|Virtual Display|Parsec|Meta Virtual|Mirage' }).Count
if ($gpuCount -ge 2) {
    & $exe gpu-status | Out-Null
    if ($LASTEXITCODE -ne 0) { & $exe setup-gpu }
}

Write-Host '== 5/6 App on the tablet'
Write-Host 'Connect the tablet with the USB-C cable, turn on USB debugging and accept the prompt on the tablet.'
$ready = $false
while (-not ($ready = [bool]((& adb devices) -match '\tdevice$'))) {
    if ((Read-Host 'Tablet not found. Press Enter to check again, or type s to skip') -eq 's') { break }
}
if ($ready) {
    $installApp = Join-Path $PSScriptRoot 'install-app.ps1'
    try { & $installApp }
    catch {
        # Only a missing build chain is fixed here: with an APK already present the problem is something else.
        if (Test-Path (Join-Path $root 'android\app\build\outputs\apk\debug\app-debug.apk')) { throw }
        Write-Host "$($_.Exception.Message)`nInstalling what is needed to build the app..."
        $jdk = Find-Jdk
        if (-not $jdk) { Install-WithWinget 'EclipseAdoptium.Temurin.17.JDK'; $jdk = Find-Jdk }
        if (-not $jdk) { throw 'No JDK 17 found after the installation.' }
        $env:JAVA_HOME = $jdk
        & (Join-Path $PSScriptRoot 'get-android-sdk.ps1')
        & $installApp
    }
} else {
    Write-Host 'Skipped: run Setup.cmd again with the tablet connected to install the app.'
}

Write-Host '== 6/6 Done'
if (-not $NoStart) { Start-Process (Join-Path $root 'host\src\FreeExtend.Gui\bin\Debug\net8.0-windows\FreeExtend.exe') -WorkingDirectory $root }
