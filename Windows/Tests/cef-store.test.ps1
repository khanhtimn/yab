param(
    [string]$AppDir = "$PSScriptRoot/../../.build/windows/cef-store-host",
    [uri]$StoreUrl
)

$ErrorActionPreference = 'Stop'
$bootstrap = Join-Path $AppDir 'YabCef.exe'
if (!(Test-Path -LiteralPath $bootstrap)) {
    throw 'The Store trial must stage CEF bootstrap as YabCef.exe.'
}
$AppDir = (Resolve-Path -LiteralPath $AppDir).Path
$bootstrap = Join-Path $AppDir 'YabCef.exe'
if ($StoreUrl -and (!$StoreUrl.IsAbsoluteUri -or $StoreUrl.Scheme -ne 'https' -or
    $StoreUrl.Host -ne 'chromewebstore.google.com' -or $StoreUrl.Port -ne 443 -or $StoreUrl.UserInfo)) {
    throw 'Supply an HTTPS Chrome Web Store item URL.'
}

. "$PSScriptRoot/isolated-desktop.ps1"

$name = "yab-cef-$([Guid]::NewGuid().ToString('N'))"
$evidence = (New-Item -ItemType Directory (Join-Path (Split-Path -Parent $AppDir) $name)).FullName
$dotnetRoot = (Get-Content -LiteralPath "$AppDir/dotnet-root.txt" -Raw).Trim()
$swiftRoot = (Get-Content -LiteralPath "$AppDir/swift-runtime.txt" -Raw).Trim()
$originalEnvironment = @{
    YAB_CEF_STORE_ROOT = $env:YAB_CEF_STORE_ROOT
    YAB_CEF_STORE_PROBE = $env:YAB_CEF_STORE_PROBE
    DOTNET_ROOT = $env:DOTNET_ROOT
    Path = $env:Path
}
$desktop = [FixtureDesktopLaunch]::Create($name)
$hostProcess = $null
$rejected = $null
try {
    $env:YAB_CEF_STORE_ROOT = $evidence
    $env:YAB_CEF_STORE_PROBE = '1'
    $env:DOTNET_ROOT = $dotnetRoot
    $env:Path = "$swiftRoot;$env:Path"

    $rejected = [FixtureDesktopLaunch]::Launch($name, $bootstrap, $AppDir, '--no-sandbox')
    if (!$rejected.WaitForExit(10000) -or $rejected.ExitCode -eq 0 -or
        !(Select-String -LiteralPath "$evidence/bootstrap-failure.txt" -SimpleMatch 'requires sandboxed subprocesses' -Quiet)) {
        throw "Expected the bootstrap to reject --no-sandbox. Exit code $($rejected.ExitCode). See $evidence."
    }
    Move-Item -LiteralPath "$evidence/bootstrap-failure.txt" -Destination "$evidence/rejected-no-sandbox.txt"

    $hostProcess = [FixtureDesktopLaunch]::Launch($name, $bootstrap, $AppDir, '')
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while (!(Test-Path -LiteralPath "$evidence/runtime.txt")) {
        if ($hostProcess.HasExited) { throw "Bootstrap exited with $($hostProcess.ExitCode). See $evidence." }
        if ([DateTime]::UtcNow -gt $deadline) { throw "CEF child did not become ready. See $evidence." }
        Start-Sleep -Milliseconds 100
    }
    $runtime = Get-Content -LiteralPath "$evidence/runtime.txt" -Raw
    if ($runtime -notmatch 'windowed Chrome-style child HWND in a page slot owned by the WinUI HWND' -or
        $runtime -notmatch "host pid=$($hostProcess.Id)\b") {
        throw "The bootstrap must contain the actual WinUI-hosted Chrome-style child. See $evidence."
    }
    if ($runtime -notmatch 'chrome://extensions/ rendered extensions-manager') {
        throw "Direct navigation must render the extensions management page in that child. See $evidence."
    }
    $renderer = Get-CimInstance Win32_Process -Filter "ParentProcessId=$($hostProcess.Id)" |
        Where-Object { $_.ExecutablePath -eq $bootstrap -and $_.CommandLine -match '(?:^|\s)--type=renderer(?:\s|$)' -and
                       $_.CommandLine -notmatch '(?:^|\s)--extension-process(?:\s|$)' } |
        Select-Object -First 1
    if (!$renderer -or $renderer.CommandLine -match '(?:^|\s)--no-sandbox(?:\s|$)') {
        throw "Expected a renderer re-entering the bootstrap with sandboxing enabled. See $evidence."
    }
    $integrity = [FixtureDesktopLaunch]::IntegritySid((Get-Process -Id $renderer.ProcessId))
    "Renderer pid=$($renderer.ProcessId), integrity=$integrity`n$($renderer.CommandLine)" |
        Set-Content -LiteralPath "$evidence/renderer.txt"
    if ([int]($integrity.Split('-')[-1]) -gt 4096) {
        throw "Expected a low-integrity or untrusted renderer token. See $evidence."
    }
    if ($StoreUrl) {
        # The live page is requested only after observing the real sandboxed renderer.
        Set-Content -LiteralPath "$evidence/store-url.pending" -Value $StoreUrl.AbsoluteUri
        Move-Item -LiteralPath "$evidence/store-url.pending" -Destination "$evidence/store-url.txt"
    } else {
        New-Item -ItemType File "$evidence/probe.done" | Out-Null
    }
    if (!$hostProcess.WaitForExit(30000) -or $hostProcess.ExitCode -ne 0 -or
        (Test-Path -LiteralPath "$evidence/failure.txt") -or
        (Test-Path -LiteralPath "$evidence/profile/shutdown-failure.txt")) {
        throw "The WinUI / CEF host did not exit cleanly. See $evidence."
    }
    if ($StoreUrl -and !(Select-String -LiteralPath "$evidence/store.txt" -Pattern 'Store document rendered: https://chromewebstore\.google\.com/' -Quiet)) {
        throw "The signed fixture's Store document did not render in that child. See $evidence."
    }
    Write-Output "CEF Store bootstrap probe passed. Evidence $evidence"
}
finally {
    if ($rejected -and !$rejected.HasExited) { Stop-Process -Id $rejected.Id }
    if ($hostProcess -and !$hostProcess.HasExited) {
        New-Item -ItemType File -Force "$evidence/probe.done" | Out-Null
        if (!$hostProcess.WaitForExit(8000)) { Stop-Process -Id $hostProcess.Id }
    }
    [FixtureDesktopLaunch]::CloseDesktop($desktop) | Out-Null
    foreach ($entry in $originalEnvironment.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
    }
}
