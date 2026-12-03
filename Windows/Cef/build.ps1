param(
    [Parameter(Mandatory = $true)][string]$BuildRoot,
    [Parameter(Mandatory = $true)][string]$AppDir,
    [Alias('StoreTrial')][switch]$Sandbox
)

$ErrorActionPreference = 'Stop'
$version = '158.0.6+g23f1736+chromium-158.0.8127.89'
$name = "cef_binary_${version}_windows64_minimal"
$archive = Join-Path $BuildRoot "$name.tar.bz2"
$sdk = Join-Path $BuildRoot $name
$expected = '2ABB78FCD3B07EA0FB2014E3867A0902F19F1731'
$cmake = $env:YAB_CMAKE
if (!$cmake) { $cmake = (Get-Command cmake.exe -ErrorAction SilentlyContinue).Source }
if (!$cmake) { throw 'Install CMake 3.21 or newer or set YAB_CMAKE to its executable.' }

if (!(Test-Path "$sdk/Release/libcef.lib") -or !(Test-Path "$sdk/include/cef_version.h")) {
    if (!(Test-Path $archive)) {
        curl.exe --fail --location "https://cef-builds.spotifycdn.com/$name.tar.bz2" --output "$archive.download"
        if ($LASTEXITCODE) { throw 'The pinned official CEF download failed.' }
        if ((Get-FileHash "$archive.download" -Algorithm SHA1).Hash -ne $expected) {
            throw 'CEF download does not match the official distribution checksum.'
        }
        Move-Item -LiteralPath "$archive.download" -Destination $archive
    }
    if ((Get-FileHash $archive -Algorithm SHA1).Hash -ne $expected) {
        throw 'The local CEF archive does not match the official distribution checksum.'
    }
    tar.exe -xf $archive -C $BuildRoot
    if ($LASTEXITCODE) { throw 'Could not extract the pinned CEF SDK.' }
}
if (!(Select-String -LiteralPath "$sdk/include/cef_version.h" -SimpleMatch ('#define CEF_VERSION "' + $version + '"') -Quiet)) {
    throw 'The local CEF SDK version differs from the development pin.'
}

$nativeBuild = Join-Path $BuildRoot $(if ($Sandbox) { 'cef-store-native' } else { 'cef-native' })
$sandboxOptions = @('-DUSE_SANDBOX=OFF')
if ($Sandbox) {
    $dotnetRoot = (Get-Content -LiteralPath "$AppDir/dotnet-root.txt" -Raw).Trim()
    $hostPack = Get-ChildItem "$dotnetRoot/packs/Microsoft.NETCore.App.Host.win-x64" -Directory |
        Where-Object Name -Match '^10\.\d+\.\d+$' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$hostPack) { throw 'The x64 .NET 10 SDK hosting pack is required for the CEF bootstrap.' }
    $sandboxOptions = @('-DUSE_SANDBOX=ON', "-DDOTNET_HOST_NATIVE=$($hostPack.FullName)/runtimes/win-x64/native")
}
& $cmake -S $PSScriptRoot -B $nativeBuild -G 'Visual Studio 17 2022' -A x64 "-DCEF_ROOT=$sdk" @sandboxOptions
if ($LASTEXITCODE) { throw 'CEF CMake configuration failed.' }
& $cmake --build $nativeBuild --config Release --parallel 4
if ($LASTEXITCODE) { throw 'CEF native build failed.' }
& $cmake --install $nativeBuild --config Release --prefix $AppDir
if ($LASTEXITCODE) { throw 'CEF installation into the development host failed.' }
if ($Sandbox) {
    # Stock CEF's LPAC subprocesses need read and execute access to the staged binaries.
    icacls.exe $AppDir /grant '*S-1-15-2-2:(OI)(CI)(RX)' | Out-Null
    if ($LASTEXITCODE) { throw 'Could not set the CEF bootstrap host LPAC permissions.' }
}
