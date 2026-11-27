param(
    [string]$ProfileRoot,
    [ValidateRange(1024, 65535)][int]$FixturePort = 8765,
    [ValidateSet('Default', 'Light', 'Dark')][string]$Theme = 'Default',
    [switch]$BuildOnly
)

$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:WINAPP_CLI_TELEMETRY_OPTOUT = '1'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$build = Join-Path $PSScriptRoot '.build'
New-Item -ItemType Directory -Path $build -Force | Out-Null

$swift = Join-Path $env:LOCALAPPDATA 'Programs/Swift'
$toolchain = Join-Path $swift 'Toolchains/6.4.3+Asserts/usr/bin'
$runtime = Join-Path $swift 'Runtimes/6.4.3/usr/bin'
$sdk = Join-Path $swift 'Platforms/6.4.3/Windows.platform/Developer/SDKs/Windows.sdk'
$installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer'
$installer = (Resolve-Path $installer).Path
$vs = & (Join-Path $installer 'vswhere.exe') -latest -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Visual Studio with x64 C++ build tools is required.' }
$dev = Join-Path $vs 'Common7/Tools/VsDevCmd.bat'

$address = Join-Path $repo 'Sources/Fast/Address.swift'
$idn = Join-Path $repo 'Sources/Fast/IDN.swift'
$bridge = Join-Path $PSScriptRoot 'native/AddressBridge.swift'
$exports = Join-Path $PSScriptRoot 'native/YabAddress.def'
$job = Join-Path $build 'bridge.cmd'
@"
@echo off
cd /d "%~dp0"
set "PATH=$installer;$toolchain;$runtime;%PATH%"
call "$dev" -arch=x64 -host_arch=x64
if errorlevel 1 exit /b 1
set "SDKROOT=$sdk"
swiftc -emit-library -module-name YabAddress "$address" "$idn" "$bridge" -Xlinker "/DEF:$exports" -o YabAddress.dll
if errorlevel 1 exit /b 1
dumpbin /exports /dependents YabAddress.dll
"@ | Set-Content -Encoding Ascii -LiteralPath $job
cmd.exe /d /c $job
if ($LASTEXITCODE -ne 0) { throw "Swift DLL build failed ($LASTEXITCODE)." }

$dotnet = (Get-Command dotnet.exe -ErrorAction SilentlyContinue).Source
if (!$dotnet) { $dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft/dotnet/dotnet.exe' }
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$appDir = Join-Path $build 'host'
& $dotnet build (Join-Path $PSScriptRoot 'YabWindowsTrial.csproj') -r win-x64 -o $appDir
if ($LASTEXITCODE -ne 0) { throw "WinUI build failed ($LASTEXITCODE)." }
Copy-Item -LiteralPath (Join-Path $build 'YabAddress.dll') -Destination $appDir -Force
if ($BuildOnly) { return }

if (!$ProfileRoot) {
    $ProfileRoot = Join-Path $env:TEMP ('yab-windows-trial-' + [Guid]::NewGuid().ToString('N'))
}
$env:YAB_TRIAL_PROFILE = [IO.Path]::GetFullPath($ProfileRoot)
$env:YAB_TRIAL_FIXTURE = "http://127.0.0.1:$FixturePort/"
$env:YAB_TRIAL_THEME = $Theme
$env:Path = $runtime + ';' + (($env:Path -split ';' | Where-Object { $_ -notmatch '\\Swift\\Toolchains\\' }) -join ';')
$python = Join-Path $swift 'Python-3.10.1/usr/bin/python.exe'
$fixtureDir = Join-Path $PSScriptRoot 'fixtures'
$fixture = Start-Process -FilePath $python -ArgumentList @(
    '-m', 'http.server', $FixturePort, '--bind', '127.0.0.1', '--directory', ('"' + $fixtureDir + '"')
) -WindowStyle Hidden -PassThru
try {
    $listening = $false
    for ($attempt = 0; $attempt -lt 25 -and !$fixture.HasExited; $attempt++) {
        try {
            $response = Invoke-WebRequest -UseBasicParsing -Uri $env:YAB_TRIAL_FIXTURE -TimeoutSec 1
            $listening = $response.Content -match '<title>Navigation fixture</title>'
        } catch {
            Start-Sleep -Milliseconds 100
        }
        if ($listening) { break }
    }
    if (!$listening -or $fixture.HasExited) { throw 'The loopback fixture server failed to start.' }
    Write-Output "Fixture $env:YAB_TRIAL_FIXTURE"
    Write-Output "Disposable profile $env:YAB_TRIAL_PROFILE"
    $app = Start-Process (Join-Path $appDir 'YabWindowsTrial.exe') -PassThru
    $app.WaitForExit()
    if ($app.ExitCode -ne 0) { throw "WinUI host exited with $($app.ExitCode)." }
} finally {
    if (!$fixture.HasExited) { Stop-Process -InputObject $fixture }
}
