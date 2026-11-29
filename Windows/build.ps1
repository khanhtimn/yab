param(
    [switch]$Test,
    [switch]$Fixture,
    [switch]$Run,
    [ValidateSet('webview2', 'cef')][string]$Engine = 'webview2',
    [string]$SwiftVersion = '6.4.3'
)

$ErrorActionPreference = 'Stop'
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
$appDir = Join-Path $build $(if ($Fixture) { 'fixture-host' } else { 'host' })
& $dotnet build "$PSScriptRoot/Host/YabWindows.csproj" -r win-x64 -o $appDir --artifacts-path "$appDir/artifacts" "-p:YabFixture=$fixtureValue"
if ($LASTEXITCODE -ne 0) { throw "WinUI build failed ($LASTEXITCODE)." }
Copy-Item -LiteralPath $bridge -Destination $appDir -Force
Set-Content -LiteralPath "$appDir/swift-runtime.txt" -Value $runtime -Encoding UTF8
Set-Content -LiteralPath "$appDir/dotnet-root.txt" -Value (Split-Path -Parent $dotnet) -Encoding UTF8
if ($Engine -eq 'cef') {
    & "$PSScriptRoot/Cef/build.ps1" -BuildRoot $build -AppDir $appDir
}
Write-Output "Windows host $appDir"
if ($Run) {
    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    $env:Path = "$runtime;$env:Path"
    Start-Process -FilePath "$appDir/YabWindows.exe" -WorkingDirectory $appDir
}
