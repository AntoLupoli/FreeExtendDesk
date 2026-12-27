# Installs the parts of the Android SDK needed to build the tablet app (command-line tools, platform 35, build tools, platform-tools),
# without Android Studio. You read and accept Google's licenses yourself when sdkmanager asks.
#
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\get-android-sdk.ps1 [-SdkRoot folder]
# Needs a JDK 17 (JAVA_HOME or java in PATH). Folder: -SdkRoot, else ANDROID_HOME, else %LOCALAPPDATA%\Android\Sdk.
param([string]$SdkRoot = '')
$ErrorActionPreference = 'Stop'
if (-not $SdkRoot) { $SdkRoot = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { Join-Path $env:LOCALAPPDATA 'Android\Sdk' } }

# Official Google download, accepted only if it matches the pinned SHA-1 (the one Google publishes in its repository index).
$url = 'https://dl.google.com/android/repository/commandlinetools-win-17093898_latest.zip'
$sha1 = '967ec3b35648fec8bb5720e2745b04073767a1ce'
$sdkmanager = Join-Path $SdkRoot 'cmdline-tools\latest\bin\sdkmanager.bat'

if (-not (Test-Path $sdkmanager)) {
    $work = Join-Path $env:TEMP ('freeextend-sdk-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force $work | Out-Null
    try {
        $zip = Join-Path $work 'cmdline-tools.zip'
        Write-Host 'Downloading the Android command-line tools (about 150 MB)...'
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $ProgressPreference = 'SilentlyContinue'                      # the progress bar makes the download many times slower
        Invoke-WebRequest $url -OutFile $zip -UseBasicParsing
        if ((Get-FileHash $zip -Algorithm SHA1).Hash.ToLower() -ne $sha1) { throw 'The downloaded file does not match its SHA-1: discarded.' }
        Expand-Archive $zip (Join-Path $work 'x')
        New-Item -ItemType Directory -Force (Join-Path $SdkRoot 'cmdline-tools') | Out-Null
        Move-Item (Join-Path $work 'x\cmdline-tools') (Join-Path $SdkRoot 'cmdline-tools\latest')
    } finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
}

$parts = @{ 'platforms;android-35' = 'platforms\android-35'; 'build-tools;35.0.0' = 'build-tools\35.0.0'; 'platform-tools' = 'platform-tools' }
$missing = @($parts.Keys | Where-Object { -not (Test-Path (Join-Path $SdkRoot $parts[$_])) })
if ($missing.Count -gt 0) {
    Write-Host 'Android SDK licenses: read them and answer y to accept (needed to build the app).'
    & $sdkmanager "--sdk_root=$SdkRoot" --licenses
    if ($LASTEXITCODE -ne 0) { throw 'sdkmanager could not record the licenses.' }
    # The inner quotes matter: without them cmd.exe (sdkmanager is a .bat) splits "platforms;android-35" at the semicolon.
    $quoted = @($missing | ForEach-Object { '"' + $_ + '"' })
    & $sdkmanager "--sdk_root=$SdkRoot" @quoted
    if ($LASTEXITCODE -ne 0) { throw 'sdkmanager could not install the Android packages.' }
}
$env:ANDROID_HOME = $SdkRoot
Write-Host "Android SDK ready: $SdkRoot"
