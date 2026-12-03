param(
    [ValidateSet('webview2', 'cef')][string]$Engine = 'webview2',
    [ValidateSet('widevine', 'playready')][string]$ProtectedSample,
    [string]$AppDir
)

$ErrorActionPreference = 'Stop'
if (!$AppDir) { $AppDir = "$PSScriptRoot/../../.build/windows/media-$Engine-host" }
$entry = if ($Engine -eq 'cef') { 'YabCef.exe' } else { 'YabWindows.exe' }
if (!(Test-Path -LiteralPath "$AppDir/$entry" -PathType Leaf)) {
    throw "Build the media host with Windows/build.ps1 -MediaTrial -Engine $Engine."
}
$AppDir = (Resolve-Path -LiteralPath $AppDir).Path
. "$PSScriptRoot/isolated-desktop.ps1"

$bundledPython = Join-Path $env:LOCALAPPDATA 'Programs/Swift/Python-3.10.1/usr/bin/python.exe'
$python = if ($env:YAB_PYTHON) { $env:YAB_PYTHON }
          elseif (Test-Path -LiteralPath $bundledPython -PathType Leaf) { $bundledPython }
          else { 'python.exe' }
$kind = if ($ProtectedSample) { $ProtectedSample } else { 'clear' }
$name = "yab-media-$Engine-$kind-$([Guid]::NewGuid().ToString('N'))"
$evidence = (New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) $name)).FullName
Write-Output "Media probe evidence $evidence"
$site = (New-Item -ItemType Directory "$evidence/site").FullName
if ($ProtectedSample) {
    $player = 'https://cdn.jsdelivr.net/npm/shaka-player@5.3.6/dist/shaka-player.compiled.js'
    $library = "$site/shaka-player.compiled.js"
    & curl.exe --fail --silent --show-error --location --proto '=https' --max-time 30 --output $library $player
    if ($LASTEXITCODE -or (Get-FileHash -LiteralPath $library -Algorithm SHA256).Hash -ne
        '9E8560C7265B520AB9D08E6BC2F946F7C22BEBC3C6B77EC860541C670093CC0B') {
        throw "Could not obtain the pinned Shaka Player. See $evidence."
    }
    Copy-Item -LiteralPath "$PSScriptRoot/media-encrypted.js" -Destination $site
    @"
<!doctype html>
<html lang="en">
<meta charset="utf-8">
<meta name="fixture" content="$ProtectedSample">
<title>Public encrypted media fixture</title>
<video controls></video>
<script src="shaka-player.compiled.js"></script>
<script src="media-encrypted.js"></script>
</html>
"@ | Set-Content -LiteralPath "$site/media.html" -Encoding ASCII
} else {
    Copy-Item -LiteralPath "$PSScriptRoot/media.html", "$PSScriptRoot/media.js" -Destination $site
    $source = 'https://chromium.googlesource.com/chromium/src/+/refs/tags/158.0.8127.89/media/test/data/bear-320x240.webm?format=TEXT'
    $encoded = & curl.exe --fail --silent --show-error --location --max-time 30 $source
    if ($LASTEXITCODE) { throw "Could not download the public Chromium media control. See $evidence." }
    $control = "$site/bear-320x240.webm"
    [IO.File]::WriteAllBytes($control, [Convert]::FromBase64String($encoded -join ''))
    $hash = (Get-FileHash -LiteralPath $control -Algorithm SHA256).Hash
    if ($hash -ne '834DBADAB368D6DBDEAF973D8F2398A36D6FE584965781877EE46FFCC570ED59') {
        throw "The public Chromium media control changed. See $evidence."
    }
    "Source $source`nSHA-256 $hash`nContainer WebM, video VP8, audio Vorbis" |
        Set-Content -LiteralPath "$evidence/control.txt"
}

$originalEnvironment = @{
    YAB_WINDOWS_MEDIA_ROOT = $env:YAB_WINDOWS_MEDIA_ROOT
    YAB_WINDOWS_MEDIA_ORIGIN = $env:YAB_WINDOWS_MEDIA_ORIGIN
    YAB_WINDOWS_MEDIA_SERVICE_URL = $env:YAB_WINDOWS_MEDIA_SERVICE_URL
    DOTNET_ROOT = $env:DOTNET_ROOT
    Path = $env:Path
}
$desktop = [FixtureDesktopLaunch]::Create($name)
$server = $null
$hostProcess = $null
try {
    $server = Start-Process -FilePath $python -ArgumentList @(
        "`"$PSScriptRoot/serve.py`"", "`"$evidence/port.txt`"", "`"$site`""
    ) -WindowStyle Hidden -RedirectStandardError "$evidence/http.log" -PassThru
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    while (!(Test-Path -LiteralPath "$evidence/port.txt")) {
        if ($server.HasExited -or [DateTime]::UtcNow -gt $deadline) {
            throw "The media HTTP fixture did not start. See $evidence."
        }
        Start-Sleep -Milliseconds 50
    }
    $env:YAB_WINDOWS_MEDIA_ROOT = $evidence
    $env:YAB_WINDOWS_MEDIA_ORIGIN = "http://127.0.0.1:$((Get-Content -LiteralPath "$evidence/port.txt" -Raw).Trim())"
    Remove-Item Env:YAB_WINDOWS_MEDIA_SERVICE_URL -ErrorAction SilentlyContinue
    $env:DOTNET_ROOT = (Get-Content -LiteralPath "$AppDir/dotnet-root.txt" -Raw).Trim()
    $swiftRoot = (Get-Content -LiteralPath "$AppDir/swift-runtime.txt" -Raw).Trim()
    $env:Path = "$swiftRoot;$env:Path"

    $hostProcess = [FixtureDesktopLaunch]::Launch($name, (Join-Path $AppDir $entry), $AppDir, '')
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    while (!(Test-Path -LiteralPath "$evidence/media.json")) {
        if ($hostProcess.HasExited -or [DateTime]::UtcNow -gt $deadline) {
            throw "The media host did not publish its report. See $evidence."
        }
        Start-Sleep -Milliseconds 100
    }
    $report = Get-Content -LiteralPath "$evidence/media.json" -Raw | ConvertFrom-Json
    $expectedHost = if ($Engine -eq 'cef') {
        'CEF .*windowed Chrome-style child HWND.*CEF bootstrap broker'
    } else { 'WebView2 .*WinUI WebView2 composition control' }
    if ($report.runtime -notmatch $expectedHost -or $report.observations.url -ne "$env:YAB_WINDOWS_MEDIA_ORIGIN/media.html" -or
        !$report.observations.secureContext) {
        throw "Expected the real $Engine host and the secure loopback fixture. See $evidence."
    }
    if ($Engine -eq 'cef') {
        $renderer = Get-CimInstance Win32_Process -Filter "ParentProcessId=$($hostProcess.Id)" |
            Where-Object { $_.ExecutablePath -eq (Join-Path $AppDir $entry) -and $_.CommandLine -match '(?:^|\s)--type=renderer(?:\s|$)' } |
            Select-Object -First 1
        if (!$renderer -or $renderer.CommandLine -match '(?:^|\s)--no-sandbox(?:\s|$)') {
            throw "Expected the stock sandboxed CEF renderer. See $evidence."
        }
        $integrity = [FixtureDesktopLaunch]::IntegritySid((Get-Process -Id $renderer.ProcessId))
        "Renderer pid=$($renderer.ProcessId), integrity=$integrity`n$($renderer.CommandLine)" |
            Set-Content -LiteralPath "$evidence/renderer.txt"
        if ([int]($integrity.Split('-')[-1]) -gt 4096) {
            throw "Expected a low-integrity or untrusted renderer. See $evidence."
        }
    }
    New-Item -ItemType File "$evidence/probe.done" | Out-Null
    if (!$hostProcess.WaitForExit(12000) -or $hostProcess.ExitCode -ne 0 -or
        (Test-Path -LiteralPath "$evidence/profile/shutdown-failure.txt")) {
        throw "The media host did not exit cleanly. See $evidence."
    }
    if ($ProtectedSample) {
        $observation = $report.observations
        if ($observation.sample -ne $ProtectedSample -or (!$observation.failure -and
            (!$observation.keySystem -or !$observation.mediaKeysAttached -or
             ($observation.endTime - $observation.startTime) -lt 1 -or $observation.decodedFrames -lt 5 -or
             $observation.muted -or $observation.videoError -or
             (!$report.webView2DocumentPlayingAudio -and $observation.decodedAudioBytes -le 0)))) {
            throw "The protected sample returned inconclusive evidence. See $evidence."
        }
        if ($observation.failure) {
            Write-Output "$Engine $ProtectedSample did not play. See $evidence/media.json."
        } else {
            Write-Output "$Engine $ProtectedSample advanced with $($observation.keySystem). See $evidence/media.json."
        }
        return
    }
    $media = $report.observations.playback
    if ($media.error -or $media.play -ne 'started' -or $media.muted -or
        ($media.currentTime - $media.startTime) -lt 0.8 -or $media.decodedFrames -lt 5 -or $media.peakAudioRms -le 0.001) {
        throw "Expected the clear control to advance, decode video, and produce a measurable audio signal. See $evidence."
    }
    $systems = $report.observations.keySystems
    foreach ($id in 'com.widevine.alpha', 'com.microsoft.playready', 'com.microsoft.playready.recommendation', 'com.apple.fps', 'com.apple.fps.1_0') {
        $attempts = @($systems | Where-Object keySystem -eq $id)
        if (!$attempts.Count -or @($attempts | Where-Object { $_.status -notin 'granted', 'rejected', 'unavailable' }).Count) {
            throw "Missing or inconclusive EME result for $id. See $evidence."
        }
    }
    Write-Output "$Engine media probe passed."
}
finally {
    if ($hostProcess -and !$hostProcess.HasExited) {
        New-Item -ItemType File -Force "$evidence/probe.done" | Out-Null
        if (!$hostProcess.WaitForExit(8000)) { Stop-Process -Id $hostProcess.Id }
    }
    if ($server -and !$server.HasExited) { Stop-Process -Id $server.Id }
    [FixtureDesktopLaunch]::CloseDesktop($desktop) | Out-Null
    foreach ($entry in $originalEnvironment.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
    }
}
