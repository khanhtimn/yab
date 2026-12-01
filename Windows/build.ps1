param(
    [switch]$Test,
    [switch]$Fixture,
    [switch]$CefStoreTrial,
    [switch]$MediaTrial,
    [uri]$MediaServiceUrl,
    [string]$CefStoreEvidence,
    [switch]$Run,
    [ValidateSet('webview2', 'cef')][string]$Engine = 'webview2',
    [string]$SwiftVersion = '6.4.3'
)

$ErrorActionPreference = 'Stop'
if ($CefStoreEvidence -and (!$CefStoreTrial -or !$Run)) {
    throw 'Use -CefStoreEvidence with -CefStoreTrial -Run to reopen a Store trial.'
}
if ($MediaServiceUrl -and (!$MediaTrial -or !$Run -or !$MediaServiceUrl.IsAbsoluteUri -or
    $MediaServiceUrl.Scheme -ne 'https' -or $MediaServiceUrl.UserInfo)) {
    throw 'Use -MediaServiceUrl with -MediaTrial -Run and supply an absolute HTTPS URL.'
}
if ($CefStoreTrial) {
    if ($MediaTrial) { throw 'Build the Store and media trials separately.' }
    $Fixture = $true
    $Engine = 'cef'
}
if ($MediaTrial) { $Fixture = $true }
if ($Engine -eq 'cef' -and !$Fixture) {
    throw 'Use Windows/verify.ps1 -Engine cef to run the loopback-only CEF trial.'
}
$repo = (Resolve-Path "$PSScriptRoot/..").Path
$build = Join-Path $repo '.build/windows'
New-Item -ItemType Directory -Force $build | Out-Null

$swift = $env:YAB_SWIFT_ROOT
if (!$swift) { $swift = Join-Path $env:LOCALAPPDATA 'Programs/Swift' }
$toolchain = Join-Path $swift "Toolchains/$SwiftVersion+Asserts/usr/bin"
if (!(Test-Path "$toolchain/swift.exe")) { $toolchain = Join-Path $swift "Toolchains/$SwiftVersion/usr/bin" }
$runtime = Join-Path $swift "Runtimes/$SwiftVersion/usr/bin"
$sdk = Join-Path $swift "Platforms/$SwiftVersion/Windows.platform/Developer/SDKs/Windows.sdk"
if (!(Test-Path "$toolchain/swift.exe") -or !(Test-Path $sdk) -or !(Test-Path "$runtime/swiftCore.dll")) {
    throw "Install the x64 Swift $SwiftVersion toolchain, SDK, and runtime under $swift or set YAB_SWIFT_ROOT."
}

$installer = Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Microsoft Visual Studio/Installer'
$vs = & "$installer/vswhere.exe" -latest -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Visual Studio with x64 C++ build tools is required.' }
$exports = Join-Path $PSScriptRoot 'Bridge/YabBrowserBridge.def'
$testCommand = if ($Test) { "swift test$([Environment]::NewLine)if errorlevel 1 exit /b 1" } else { '' }

$job = Join-Path $build 'build-swift.cmd'
@"
@echo off
cd /d "$repo"
set "PATH=$installer;$toolchain;$runtime;%PATH%"
call "$vs\Common7\Tools\VsDevCmd.bat" -arch=x64 -host_arch=x64 -no_logo
if errorlevel 1 exit /b 1
set "SDKROOT=$sdk"
$testCommand
swift build --product YabBrowserBridge -Xlinker "/DEF:$exports"
if errorlevel 1 exit /b 1
swift build --show-bin-path > "$build\swift-bin.txt"
if errorlevel 1 exit /b 1
"@ | Set-Content -Encoding Ascii -LiteralPath $job
cmd.exe /d /c $job
if ($LASTEXITCODE -ne 0) { throw "Swift build or tests failed ($LASTEXITCODE)." }

$swiftBin = (Get-Content "$build/swift-bin.txt" -Raw).Trim()
$bridge = Join-Path $swiftBin 'YabBrowserBridge.dll'
if (!(Test-Path $bridge)) { throw "SwiftPM did not produce $bridge." }

$dotnet = (Get-Command dotnet.exe -ErrorAction SilentlyContinue).Source
if (!$dotnet) { $dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft/dotnet/dotnet.exe' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$fixtureValue = if ($Fixture) { 'true' } else { 'false' }
$sandboxedCef = $CefStoreTrial -or ($MediaTrial -and $Engine -eq 'cef')
$appDir = Join-Path $build $(if ($MediaTrial) { "media-$Engine-host" } elseif ($CefStoreTrial) { 'cef-store-host' } elseif ($Fixture) { 'fixture-host' } else { 'host' })
$trialProperties = @()
if ($CefStoreTrial) { $trialProperties += '-p:YabCefStoreTrial=true' }
if ($MediaTrial) { $trialProperties += "-p:YabMediaTrial=$Engine" }
if ($sandboxedCef) { $trialProperties += '-p:UseAppHost=false' }
& $dotnet build "$PSScriptRoot/Host/YabWindows.csproj" -r win-x64 -o $appDir --artifacts-path "$appDir/artifacts" "-p:YabFixture=$fixtureValue" @trialProperties
if ($LASTEXITCODE -ne 0) { throw "WinUI build failed ($LASTEXITCODE)." }
Copy-Item -LiteralPath $bridge -Destination $appDir -Force
Set-Content -LiteralPath "$appDir/swift-runtime.txt" -Value $runtime -Encoding UTF8
Set-Content -LiteralPath "$appDir/dotnet-root.txt" -Value (Split-Path -Parent $dotnet) -Encoding UTF8
if ($Engine -eq 'cef') {
    & "$PSScriptRoot/Cef/build.ps1" -BuildRoot $build -AppDir $appDir -Sandbox:$sandboxedCef
}
Write-Output "Windows host $appDir"
if ($Run) {
    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    $env:Path = "$runtime;$env:Path"
    $executable = 'YabWindows.exe'
    if ($sandboxedCef) { $executable = 'YabCef.exe' }
    if ($MediaTrial) {
        $env:YAB_WINDOWS_MEDIA_ROOT = Join-Path ([IO.Path]::GetTempPath()) "yab-media-$Engine-$([Guid]::NewGuid().ToString('N'))"
        New-Item -ItemType Directory $env:YAB_WINDOWS_MEDIA_ROOT | Out-Null
        Remove-Item Env:YAB_WINDOWS_MEDIA_ORIGIN -ErrorAction SilentlyContinue
        $env:YAB_WINDOWS_MEDIA_SERVICE_URL = if ($MediaServiceUrl) { $MediaServiceUrl.AbsoluteUri } else { $null }
        Write-Output "Media trial profile $env:YAB_WINDOWS_MEDIA_ROOT"
    }
    if ($CefStoreTrial) {
        if ($CefStoreEvidence) {
            $env:YAB_CEF_STORE_ROOT = (Resolve-Path -LiteralPath $CefStoreEvidence).Path
            if (!(Test-Path -LiteralPath (Join-Path $env:YAB_CEF_STORE_ROOT 'store-spaces.json') -PathType Leaf)) {
                throw 'The requested directory is missing the Store trial Space IDs.'
            }
        } else {
            # Chromium moves the unpacked CRX from its temp directory into the profile.
            $env:YAB_CEF_STORE_ROOT = Join-Path ([IO.Path]::GetTempPath()) "yab-cef-store-$([Guid]::NewGuid().ToString('N'))"
            New-Item -ItemType Directory $env:YAB_CEF_STORE_ROOT | Out-Null
        }
        Write-Output "CEF Store trial evidence $env:YAB_CEF_STORE_ROOT"
    }
    Start-Process -FilePath "$appDir/$executable" -WorkingDirectory $appDir
}
