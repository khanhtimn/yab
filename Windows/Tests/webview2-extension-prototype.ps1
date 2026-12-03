param(
    [Parameter(Mandatory)][string]$PreviousUblock,
    [Parameter(Mandatory)][string]$CurrentUblock,
    [Parameter(Mandatory)][string]$Bitwarden,
    [string]$OpenSsl = 'C:/Program Files/Git/usr/bin/openssl.exe',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$windowsRoot = (Resolve-Path "$PSScriptRoot/..").Path
$build = (New-Item -ItemType Directory -Force "$windowsRoot/../.build/windows").FullName
$packages = Join-Path $build "webview2-extension-packages-$([guid]::NewGuid().ToString('N'))"
$python = $env:YAB_PYTHON
if (!$python) { $python = Join-Path $env:LOCALAPPDATA 'Programs/Swift/Python-3.10.1/usr/bin/python.exe' }

& $python "$PSScriptRoot/webview2-extension-packages.py" $OpenSsl $PreviousUblock $CurrentUblock $Bitwarden $packages
if ($LASTEXITCODE -ne 0) { throw 'Staging verified trial packages failed.' }
Write-Output "Verified trial packages $packages"
$originalPrototype = $env:YAB_WINDOWS_WEBVIEW2_EXTENSION_PROTOTYPE
try {
    $env:YAB_WINDOWS_WEBVIEW2_EXTENSION_PROTOTYPE = Join-Path $packages 'packages.json'
    & "$windowsRoot/verify.ps1" -StorePackage $CurrentUblock -SkipBuild:$SkipBuild
} finally {
    $env:YAB_WINDOWS_WEBVIEW2_EXTENSION_PROTOTYPE = $originalPrototype
}
