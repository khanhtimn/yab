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

# The real WinUI window can activate on this desktop while the user's desktop stays active.
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Diagnostics;
using System.Text;

public static class CefStoreProbe
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short ShowWindow, ReservedBytes;
        public IntPtr ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, int access, IntPtr security);
    [DllImport("user32.dll")]
    public static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inherit, int flags, IntPtr environment, string currentDirectory,
        ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int info, IntPtr data, int length, out int needed);

    public static IntPtr Create(string name)
    {
        var desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero); // GENERIC_ALL
        if (desktop == IntPtr.Zero) throw new Win32Exception();
        return desktop;
    }

    public static Process Launch(string desktop, string path, string directory, string arguments)
    {
        var startup = new StartupInfo { Desktop = desktop, Size = Marshal.SizeOf(typeof(StartupInfo)) };
        var commandLine = new StringBuilder("\"" + path + "\" " + arguments);
        ProcessInfo process;
        if (!CreateProcess(path, commandLine, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, directory, ref startup, out process))
            throw new Win32Exception();
        try
        {
            var launched = Process.GetProcessById(process.ProcessId);
            var handle = launched.Handle;
            return launched;
        }
        finally { CloseHandle(process.Thread); CloseHandle(process.Process); }
    }

    public static string IntegritySid(Process process)
    {
        IntPtr token;
        if (!OpenProcessToken(process.Handle, 8, out token)) throw new Win32Exception(); // TOKEN_QUERY
        try
        {
            const int TokenIntegrityLevel = 25;
            int size;
            GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out size);
            var label = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetTokenInformation(token, TokenIntegrityLevel, label, size, out size)) throw new Win32Exception();
                return new SecurityIdentifier(Marshal.ReadIntPtr(label)).Value;
            }
            finally { Marshal.FreeHGlobal(label); }
        }
        finally { CloseHandle(token); }
    }
}
'@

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
$desktop = [CefStoreProbe]::Create($name)
$hostProcess = $null
$rejected = $null
try {
    $env:YAB_CEF_STORE_ROOT = $evidence
    $env:YAB_CEF_STORE_PROBE = '1'
    $env:DOTNET_ROOT = $dotnetRoot
    $env:Path = "$swiftRoot;$env:Path"

    $rejected = [CefStoreProbe]::Launch($name, $bootstrap, $AppDir, '--no-sandbox')
    if (!$rejected.WaitForExit(10000) -or $rejected.ExitCode -eq 0 -or
        !(Select-String -LiteralPath "$evidence/bootstrap-failure.txt" -SimpleMatch 'requires sandboxed subprocesses' -Quiet)) {
        throw "Expected the bootstrap to reject --no-sandbox. Exit code $($rejected.ExitCode). See $evidence."
    }
    Move-Item -LiteralPath "$evidence/bootstrap-failure.txt" -Destination "$evidence/rejected-no-sandbox.txt"

    $hostProcess = [CefStoreProbe]::Launch($name, $bootstrap, $AppDir, '')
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
    $integrity = [CefStoreProbe]::IntegritySid((Get-Process -Id $renderer.ProcessId))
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
    [CefStoreProbe]::CloseDesktop($desktop) | Out-Null
    foreach ($entry in $originalEnvironment.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
    }
}
