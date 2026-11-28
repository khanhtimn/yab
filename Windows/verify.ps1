param([switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
$build = Join-Path $PSScriptRoot '../.build/windows'
if (!$SkipBuild) { & "$PSScriptRoot/build.ps1" -Fixture }
$app = Join-Path $build 'fixture-host/YabWindows.exe'
if (!(Test-Path $app)) { throw 'The native Windows fixture host is missing. Run build.ps1 -Fixture.' }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, System.Drawing, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class FixtureDesktop {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect rect, int size);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);

    public static Rect Frame(IntPtr window) {
        const int ExtendedFrameBounds = 9;
        Rect rect;
        int result = DwmGetWindowAttribute(window, ExtendedFrameBounds, out rect, Marshal.SizeOf(typeof(Rect)));
        if (result != 0)
            Marshal.ThrowExceptionForHR(result);
        return rect;
    }

    // Raise only the fixture, then let an ordinary click activate it.
    public static void ClickAddress(IntPtr window, int x, int y) {
        const uint NoMoveOrSizeOrActivate = 0x0013;
        if (!SetWindowPos(window, new IntPtr(-1), 0, 0, 0, 0, NoMoveOrSizeOrActivate))
            throw new InvalidOperationException("Could not raise the fixture window.");
        uint fixture;
        uint target;
        GetWindowThreadProcessId(window, out fixture);
        GetWindowThreadProcessId(WindowFromPoint(new Point { X = x, Y = y }), out target);
        if (target != fixture)
            throw new InvalidOperationException("The address field is not visible on the interactive desktop.");
        Point cursor;
        GetCursorPos(out cursor);
        if (!SetCursorPos(x, y))
            throw new InvalidOperationException("Could not reach the address field.");
        try {
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
        } finally {
            SetCursorPos(cursor.X, cursor.Y);
        }
    }
}
'@
[void][FixtureDesktop]::SetProcessDpiAwarenessContext([IntPtr](-4))

function Wait-For($Description, [scriptblock]$Check) {
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    do {
        if ($browser -and $browser.HasExited) { throw "Yab exited while waiting for $Description." }
        if (Test-Path "$evidence/failure.txt") { throw (Get-Content -Raw "$evidence/failure.txt") }
        $value = & $Check
        if ($value) { return $value }
        Start-Sleep -Milliseconds 120
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $Description."
}

function Save-Window($Window, $Name) {
    $bounds = [FixtureDesktop]::Frame($Window)
    # Crop the rounded corners to keep the capture inside the fixture window.
    $inset = 8
    $bitmap = [Drawing.Bitmap]::new($bounds.Right - $bounds.Left - 2 * $inset,
        $bounds.Bottom - $bounds.Top - 2 * $inset)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($bounds.Left + $inset, $bounds.Top + $inset, 0, 0, $bitmap.Size)
        $bitmap.Save("$evidence/$Name.png")
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

$evidence = (New-Item -ItemType Directory -Path (Join-Path $build ('verify-' + [Guid]::NewGuid().ToString('N')))).FullName
Write-Output "Windows evidence $evidence"
$python = $env:YAB_PYTHON
if (!$python) { $python = Join-Path $env:LOCALAPPDATA 'Programs/Swift/Python-3.10.1/usr/bin/python.exe' }
$server = Start-Process -FilePath $python -ArgumentList @(
    ('"' + (Join-Path $PSScriptRoot 'Tests/serve.py') + '"'), ('"' + "$evidence/port.txt" + '"')
) -RedirectStandardError "$evidence/http.log" -WindowStyle Hidden -PassThru

try {
    $port = Wait-For 'loopback server' { if (Test-Path "$evidence/port.txt") { Get-Content "$evidence/port.txt" } }
    $env:YAB_WINDOWS_FIXTURE = $evidence
    $env:YAB_WINDOWS_FIXTURE_ORIGIN = "http://127.0.0.1:$port"
    $appDir = Split-Path $app -Parent
    $runtime = (Get-Content "$appDir/swift-runtime.txt" -Raw).Trim()
    $env:DOTNET_ROOT = (Get-Content "$appDir/dotnet-root.txt" -Raw).Trim()
    $env:Path = $runtime + ';' + (($env:Path -split ';' | Where-Object { $_ -notmatch '\\Swift\\Toolchains\\' }) -join ';')

    $browser = Start-Process -FilePath $app -WorkingDirectory $appDir -PassThru
    $window = Wait-For 'Yab Dev window' {
        $browser.Refresh()
        if ($browser.MainWindowHandle -ne [IntPtr]::Zero -and $browser.MainWindowTitle -eq 'Yab Dev') {
            [Windows.Automation.AutomationElement]::FromHandle($browser.MainWindowHandle)
        }
    }
    $field = Wait-For 'enabled Address field' {
        $condition = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::AutomationIdProperty, 'Address')
        $element = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
        if ($element -and $element.Current.IsEnabled) { $element }
    }
    $bounds = $field.Current.BoundingRectangle
    [FixtureDesktop]::ClickAddress($browser.MainWindowHandle, [int]($bounds.Left + $bounds.Width / 2),
        [int]($bounds.Top + $bounds.Height / 2))
    $null = Wait-For 'fixture keyboard focus' { [FixtureDesktop]::GetForegroundWindow() -eq $browser.MainWindowHandle }
    $value = $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $typed = "127.0.0.1:$port/profile.html?mode=write"
    $value.SetValue($typed)
    [Windows.Forms.SendKeys]::SendWait('{ENTER}')

    $null = Wait-For 'typed fixture navigation and website state' { Test-Path "$evidence/work.ready" }
    if ($value.Current.Value -ne "http://$typed") { throw 'The Address field did not show the committed URL.' }
    Save-Window $browser.MainWindowHandle 'typed-navigation'
    New-Item -ItemType File "$evidence/work.continue" | Out-Null

    $null = Wait-For 'shared website state' { Test-Path "$evidence/shared.ready" }
    Save-Window $browser.MainWindowHandle 'shared-profile'
    New-Item -ItemType File "$evidence/shared.continue" | Out-Null

    $null = Wait-For 'retired navigation rejection' { Test-Path "$evidence/replacement.ready" }
    Save-Window $browser.MainWindowHandle 'replacement'
    New-Item -ItemType File "$evidence/replacement.continue" | Out-Null
    $null = Wait-For 'isolated profile' { Test-Path "$evidence/pass.txt" }
    Get-Content "$evidence/pass.txt"
} finally {
    if ($browser -and !$browser.HasExited) {
        [void]$browser.CloseMainWindow()
        if (!$browser.WaitForExit(4000)) { Stop-Process -InputObject $browser }
    }
    if (!$server.HasExited) { Stop-Process -InputObject $server }
}
