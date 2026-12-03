param(
    [switch]$SkipBuild,
    [Alias('Field')][switch]$VerifyField,
    [switch]$Spaces,
    [switch]$Session,
    [switch]$Private,
    [switch]$Recovery,
    [switch]$Hosting,
    [ValidateSet('snap', 'dpi', 'theme', 'screen-reader')][string[]]$HostingCapture,
    [string]$StorePackage,
    [ValidateSet('webview2', 'cef')][string]$Engine = 'webview2'
)

$ErrorActionPreference = 'Stop'
if ($VerifyField -and $Engine -ne 'webview2') { throw 'Run the field fixture with WebView2 to exercise the drive path.' }
if ($Session -and ($Engine -ne 'webview2' -or $VerifyField -or $Spaces)) {
    throw 'Run -Session by itself with WebView2.'
}
if ($Private -and ($Session -or $Spaces -or $VerifyField)) {
    throw 'Run -Private by itself with either engine.'
}
if ($Recovery -and ($Session -or $Spaces -or $VerifyField -or $Private)) {
    throw 'Run -Recovery by itself with either engine.'
}
if ($Hosting -and ($Session -or $Spaces -or $VerifyField -or $Private -or $Recovery)) {
    throw 'Run -Hosting by itself with either engine.'
}
if ($HostingCapture -and !$Hosting) { throw 'Use -HostingCapture with -Hosting.' }
if ($StorePackage) {
    if ($Engine -ne 'webview2' -or $Session -or $Spaces -or $VerifyField -or $Private -or $Recovery -or $Hosting) {
        throw 'Use -StorePackage by itself with WebView2.'
    }
    $StorePackage = (Resolve-Path -LiteralPath $StorePackage).Path
    if (!(Test-Path -LiteralPath $StorePackage -PathType Leaf) -or [IO.Path]::GetExtension($StorePackage) -ne '.crx') {
        throw '-StorePackage requires a downloaded CRX file.'
    }
}
$build = Join-Path $PSScriptRoot '../.build/windows'
if (!$SkipBuild) { & "$PSScriptRoot/build.ps1" -Fixture -Engine $Engine }
$app = Join-Path $build 'fixture-host/YabWindows.exe'
if (!(Test-Path $app)) { throw 'The native Windows fixture host is missing. Run build.ps1 -Fixture.' }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, System.Drawing, System.Windows.Forms
Add-Type -ReferencedAssemblies System.Drawing @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class FixtureDesktop {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect rect, int size);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window, ref Point point);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetClassNameW(IntPtr window, StringBuilder name, int length);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr window, ChildCallback callback, IntPtr data);
    delegate bool ChildCallback(IntPtr window, IntPtr data);

    public static string DescribeWindows(IntPtr window) {
        var result = new StringBuilder();
        ChildCallback describe = (child, data) => {
            var name = new StringBuilder(256);
            GetClassNameW(child, name, name.Capacity);
            Rect rect;
            GetWindowRect(child, out rect);
            result.AppendFormat("{0} {1} visible={2} rect=({3},{4},{5},{6}) style={7:x8} ex={8:x8}\r\n",
                child, name, IsWindowVisible(child), rect.Left, rect.Top, rect.Right, rect.Bottom,
                GetWindowLongPtrW(child, -16).ToInt64(), GetWindowLongPtrW(child, -20).ToInt64());
            return true;
        };
        describe(window, IntPtr.Zero);
        EnumChildWindows(window, describe, IntPtr.Zero);
        return result.ToString();
    }
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    public static void PressEnter() {
        keybd_event(13, 0, 0, UIntPtr.Zero);
        keybd_event(13, 0, 2, UIntPtr.Zero);
    }

    public static Rect Frame(IntPtr window) {
        const int ExtendedFrameBounds = 9;
        Rect rect;
        int result = DwmGetWindowAttribute(window, ExtendedFrameBounds, out rect, Marshal.SizeOf(typeof(Rect)));
        if (result != 0)
            Marshal.ThrowExceptionForHR(result);
        return rect;
    }

    // Raise only the fixture, then let an ordinary click activate it.
    public static IntPtr Click(IntPtr window, int x, int y) {
        return Click(window, x, y, true);
    }

    public static IntPtr Click(IntPtr window, int x, int y, bool restorePointer) {
        return Click(window, x, y, restorePointer, false);
    }

    public static IntPtr Click(IntPtr window, int x, int y, bool restorePointer, bool contextMenu) {
        return Click(window, x, y, restorePointer, contextMenu, true);
    }

    public static IntPtr Click(IntPtr window, int x, int y, bool restorePointer, bool contextMenu, bool topmost) {
        const uint NoMoveOrSizeOrActivate = 0x0013;
        if (!SetWindowPos(window, new IntPtr(topmost ? -1 : 0), 0, 0, 0, 0, NoMoveOrSizeOrActivate))
            throw new InvalidOperationException("Could not raise the fixture window.");
        IntPtr target = WindowFromPoint(new Point { X = x, Y = y });
        if (GetAncestor(target, 3) != window)
            throw new InvalidOperationException(string.Format("The fixture input at ({0}, {1}) is covered by window {2}.", x, y, target));
        Point cursor;
        GetCursorPos(out cursor);
        if (!SetCursorPos(x, y))
            throw new InvalidOperationException("Could not reach the address field.");
        try {
            mouse_event(contextMenu ? 0x0008u : 0x0002u, 0, 0, 0, UIntPtr.Zero);
            mouse_event(contextMenu ? 0x0010u : 0x0004u, 0, 0, 0, UIntPtr.Zero);
        } finally {
            if (restorePointer)
                SetCursorPos(cursor.X, cursor.Y);
        }
        return target;
    }

    static Point PagePoint(IntPtr window, int x, int y) {
        Point point = new Point { X = x, Y = y };
        if (!ClientToScreen(window, ref point))
            throw new InvalidOperationException("Could not locate the fixture page.");
        return point;
    }

    public static IntPtr ClickPage(IntPtr window, int x, int y) {
        Point point = PagePoint(window, x, y);
        return Click(window, point.X, point.Y);
    }

    public static System.Drawing.Point ClientOrigin(IntPtr window) {
        Point point = PagePoint(window, 0, 0);
        return new System.Drawing.Point(point.X, point.Y);
    }

    public static bool OwnsForeground(IntPtr window) {
        return GetAncestor(GetForegroundWindow(), 3) == window;
    }

    public static bool IsPagePainted(IntPtr window, int x, int y) {
        Point point = PagePoint(window, x, y);
        if (GetAncestor(WindowFromPoint(point), 3) != window)
            return false;
        using (var sample = new System.Drawing.Bitmap(1, 1))
        using (var graphics = System.Drawing.Graphics.FromImage(sample)) {
            graphics.CopyFromScreen(point.X, point.Y, 0, 0, sample.Size);
            var pixel = sample.GetPixel(0, 0);
            return pixel.R < 50 && pixel.G > 150 && pixel.B > 70 && pixel.B < 130;
        }
    }

    public static bool DevToolsHasPainted(IntPtr window) {
        const uint NoMoveSizeActivateOrOwnerZOrder = 0x0213;
        SetWindowPos(window, new IntPtr(-1), 0, 0, 0, 0, NoMoveSizeActivateOrOwnerZOrder);
        var frame = Frame(window);
        var width = frame.Right - frame.Left - 32;
        var height = frame.Bottom - frame.Top - 80;
        if (width <= 0 || height <= 0)
            return false;
        // Check the inspector's interior beyond native window chrome.
        var point = new Point { X = frame.Left + 16 + width / 2, Y = frame.Top + 64 + height / 2 };
        if (GetAncestor(WindowFromPoint(point), 2) != window)
            return false;
        using (var sample = new System.Drawing.Bitmap(width, height))
        using (var graphics = System.Drawing.Graphics.FromImage(sample)) {
            graphics.CopyFromScreen(frame.Left + 16, frame.Top + 64, 0, 0, sample.Size);
            var colors = new System.Collections.Generic.HashSet<int>();
            for (int y = 0; y < sample.Height; y += 4)
                for (int x = 0; x < sample.Width; x += 4)
                    if (colors.Add(sample.GetPixel(x, y).ToArgb()) && colors.Count > 24)
                        return true;
            return false;
        }
    }
}
'@
[void][FixtureDesktop]::SetProcessDpiAwarenessContext([IntPtr](-4))
if ($Hosting) {
    [void][FixtureDesktop]::SetThreadDpiAwarenessContext([IntPtr](-4))
    Add-Type -Path "$PSScriptRoot/Tests/HostingPaint.cs" -ReferencedAssemblies System.Drawing
    . "$PSScriptRoot/Tests/verify-hosting.ps1"
}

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

$fixtureCaptureInset = 8

function Save-Window($Window, $Name) {
    $bounds = [FixtureDesktop]::Frame($Window)
    # Crop the rounded corners to keep the capture inside the fixture window.
    $inset = $fixtureCaptureInset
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

function Click-Page($Stage) {
    $null = Wait-For $Stage { Test-Path "$evidence/$Stage.ready" }
    $point = Get-Content "$evidence/$Stage.ready"
    $targetWindow = [FixtureDesktop]::ClickPage($browser.MainWindowHandle, [int]$point[0], [int]$point[1])
    "$Stage hit HWND $targetWindow" | Add-Content "$evidence/windows.txt"
}

function Send-FixtureKeys([string]$Keys) {
    if (![FixtureDesktop]::OwnsForeground($browser.MainWindowHandle)) {
        throw 'The fixture no longer owns keyboard input.'
    }
    [Windows.Forms.SendKeys]::SendWait($Keys)
}

function Get-AddressEditor {
    $condition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, 'Address')
    $window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition) |
        Where-Object { $_.Current.IsEnabled -and !$_.Current.IsOffscreen } | Select-Object -First 1
}

function Focus-Address([bool]$Topmost = $true) {
    $editor = Get-AddressEditor
    if (!$editor -or !$editor.Current.HasKeyboardFocus) {
        $handle = [IntPtr]$window.Current.NativeWindowHandle
        $target = if ($editor) { $editor } else { Find-VisibleControl 'OpenAddress' }
        $bounds = $target.Current.BoundingRectangle
        [void][FixtureDesktop]::Click($handle, [int]($bounds.Left + $bounds.Width / 2),
            [int]($bounds.Top + $bounds.Height / 2), $true, $false, $Topmost)
    }
    $script:field = Wait-For 'Address has keyboard focus' {
        $focused = Get-AddressEditor
        if ($focused -and $focused.Current.HasKeyboardFocus) { $focused }
    }
    $script:value = $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
}

function Find-VisibleControl([string]$Value, [switch]$ByName, [string]$Type) {
    $property = if ($ByName) { [Windows.Automation.AutomationElement]::NameProperty }
                else { [Windows.Automation.AutomationElement]::AutomationIdProperty }
    $condition = [Windows.Automation.PropertyCondition]::new($property, $Value)
    Wait-For $Value {
        $window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition) |
            Where-Object { !$_.Current.IsOffscreen -and $_.Current.IsEnabled -and
                (!$Type -or $_.Current.ControlType.ProgrammaticName -eq "ControlType.$Type") } |
            Select-Object -First 1
    }
}

function Invoke-NativeControl($Element) {
    $pattern = $null
    if ($Element.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
        $pattern.Invoke()
    } else {
        $bounds = $Element.Current.BoundingRectangle
        [void][FixtureDesktop]::Click($browser.MainWindowHandle, [int]($bounds.Left + $bounds.Width / 2),
            [int]($bounds.Top + $bounds.Height / 2))
    }
}

function Select-FixtureSpace([string]$Name) {
    $picker = Find-VisibleControl 'SpacePicker'
    $expand = $picker.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    $choice = Find-VisibleControl $Name -ByName -Type 'ListItem'
    $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    if ($expand.Current.ExpandCollapseState -eq [Windows.Automation.ExpandCollapseState]::Expanded) {
        $expand.Collapse()
    }
}

function Submit-FixtureAddress([string]$Text) {
    Focus-Address
    $value.SetValue($Text)
    $null = Wait-For 'entered address has keyboard focus' {
        $field.Current.HasKeyboardFocus -and $value.Current.Value -eq $Text
    }
    if (![FixtureDesktop]::OwnsForeground($browser.MainWindowHandle)) {
        throw 'The fixture no longer owns keyboard input.'
    }
    [FixtureDesktop]::PressEnter()
}

function Select-NamedMenuItem([string]$Parent, [string]$Name) {
    $branch = Find-VisibleControl $Parent -ByName -Type 'MenuItem'
    $branch.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Invoke-NativeControl (Find-VisibleControl $Name -ByName -Type 'MenuItem')
}

function Save-FixtureStage([string]$Stage) {
    $null = Wait-For $Stage { Test-Path "$evidence/$Stage.ready" }
    Save-Window $browser.MainWindowHandle $Stage
    New-Item -ItemType File "$evidence/$Stage.continue" | Out-Null
}

function Verify-SpaceMoves {
    $null = Wait-For 'new split tab' { Test-Path "$evidence/new-split-tab.ready" }
    Invoke-NativeControl (Find-VisibleControl 'NewTab')
    $null = Wait-For 'new native tab ready' { Test-Path "$evidence/partner-address.ready" }
    Submit-FixtureAddress "127.0.0.1:$port/profile.html?mode=partner"
    $null = Wait-For 'split command' { Test-Path "$evidence/split-tabs.ready" }
    Submit-FixtureAddress 'split with'
    Select-NamedMenuItem 'Split with' 'Shared website profile'
    Save-FixtureStage 'before-space-move'

    $null = Wait-For 'same-profile move' { Test-Path "$evidence/move-to-shared.ready" }
    Submit-FixtureAddress 'move to space'
    Select-NamedMenuItem 'Move to Space' 'Shared'
    $null = Wait-For 'moved tab in Shared' { Test-Path "$evidence/shared-tab.ready" }
    Select-FixtureSpace 'Shared'
    Invoke-NativeControl (Find-VisibleControl ("Tab-" + (Get-Content "$evidence/shared-tab.ready" -Raw).Trim()))
    Save-FixtureStage 'shared-split'

    $null = Wait-For 'cross-profile move' { Test-Path "$evidence/move-to-separate.ready" }
    Submit-FixtureAddress 'move to space'
    Select-NamedMenuItem 'Move to Space' 'Separate'
    $null = Wait-For 'moved tab in Separate' { Test-Path "$evidence/separate-tab.ready" }
    Select-FixtureSpace 'Separate'
    Invoke-NativeControl (Find-VisibleControl ("Tab-" + (Get-Content "$evidence/separate-tab.ready" -Raw).Trim()))
    Save-FixtureStage 'separate-split'

    $null = Wait-For 'undo move fixture' { Test-Path "$evidence/undo-space-move.ready" }
    Invoke-NativeControl (Find-VisibleControl 'UndoMove')
    $null = Wait-For 'delete profile origin' { Test-Path "$evidence/delete-origin.ready" }
    Select-FixtureSpace 'Work'
    Invoke-NativeControl (Find-VisibleControl 'SpaceOptions')
    Invoke-NativeControl (Find-VisibleControl 'DeleteSpaceMenuItem')
    Invoke-NativeControl (Find-VisibleControl 'Delete Space' -ByName -Type 'Button')
    $null = Wait-For 'reopen Shared after deletion' { Test-Path "$evidence/reopen-shared.ready" }
    Invoke-NativeControl (Find-VisibleControl 'NewTab')
    $null = Wait-For 'new Shared tab ready' { Test-Path "$evidence/shared-address.ready" }
    Submit-FixtureAddress "127.0.0.1:$port/profile.html?mode=partner"
    Save-FixtureStage 'shared-after-delete'
    $null = Wait-For 'create another shared Space' { Test-Path "$evidence/new-space-after-delete.ready" }
    Invoke-NativeControl (Find-VisibleControl 'NewSpace')
    $spaceName = Find-VisibleControl 'SpaceName'
    $spaceName.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('Still shared')
    Invoke-NativeControl (Find-VisibleControl 'Create' -ByName -Type 'Button')
    $null = Wait-For 'new shared Space ready' { Test-Path "$evidence/new-space-address.ready" }
    Submit-FixtureAddress "127.0.0.1:$port/profile.html?mode=read"
}

function Open-FixtureContext($Element) {
    $bounds = $Element.Current.BoundingRectangle
    [void][FixtureDesktop]::Click($browser.MainWindowHandle, [int]($bounds.Left + $bounds.Width / 2),
        [int]($bounds.Top + $bounds.Height / 2), $true, $true)
}

function Read-SessionStage([string]$Stage) {
    Wait-For $Stage {
        if (Test-Path "$evidence/$Stage.ready") { (Get-Content "$evidence/$Stage.ready" -Raw).Trim() }
    }
}

function Name-FixtureFolder([string]$Name) {
    $nameField = Find-VisibleControl 'FolderName'
    $nameField.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($Name)
    Invoke-NativeControl (Find-VisibleControl 'Create' -ByName -Type 'Button')
}

function Invoke-SessionControls {
    $pin = Read-SessionStage 'session-pin'
    $browser.Refresh()
    $window = [Windows.Automation.AutomationElement]::FromHandle($browser.MainWindowHandle)
    Open-FixtureContext (Find-VisibleControl "Tab-$pin")
    Invoke-NativeControl (Find-VisibleControl 'Pin Tab' -ByName -Type 'MenuItem')
    $null = Read-SessionStage 'session-keep'
    Submit-FixtureAddress 'keep tab'
    $null = Read-SessionStage 'session-folder'
    Submit-FixtureAddress 'new folder'
    Name-FixtureFolder 'Reading'
    $folder = Read-SessionStage 'session-nested'
    Open-FixtureContext (Find-VisibleControl "Folder-$folder")
    Invoke-NativeControl (Find-VisibleControl ("New Folder Inside" + [char]0x2026) -ByName -Type 'MenuItem')
    Name-FixtureFolder 'Later'
    $null = Read-SessionStage 'session-move-folder'
    Submit-FixtureAddress 'move to folder'
    Invoke-NativeControl (Find-VisibleControl 'Reading / Later' -ByName -Type 'MenuItem')
    $nested = Read-SessionStage 'session-collapse'
    Invoke-NativeControl (Find-VisibleControl "Folder-$nested")
    $null = Read-SessionStage 'session-new-window'
    Focus-Address
    Send-FixtureKeys '^n'
}

function Invoke-PrivateControls {
    $mainHandle = [IntPtr]([long](Read-SessionStage 'private-open-root'))
    $browser.Refresh()
    $window = [Windows.Automation.AutomationElement]::FromHandle($mainHandle)
    Invoke-NativeControl (Find-VisibleControl 'SpaceOptions')
    Invoke-NativeControl (Find-VisibleControl 'NewPrivateTabMenuItem')
    $rootTab = Read-SessionStage 'private-related-control'
    Focus-Address
    if ($field.Current.Name -ne 'Private address') { throw 'The private tab must identify its Address field.' }
    Open-FixtureContext (Find-VisibleControl "Tab-$rootTab")
    Invoke-NativeControl (Find-VisibleControl 'New Related Private Tab' -ByName -Type 'MenuItem')

    $null = Read-SessionStage 'private-paint'
    $paint = Get-Content "$evidence/private-paint.ready"
    $null = Wait-For 'the private source page to paint' {
        [FixtureDesktop]::IsPagePainted($mainHandle, [int]$paint[0], [int]$paint[1])
    }
    Save-Window $mainHandle 'private-tab'
    Click-Page 'private-link'

    $null = Read-SessionStage 'private-close-last'
    Focus-Address
    Send-FixtureKeys '^w'

    if ($Engine -eq 'webview2') {
        $null = Read-SessionStage 'private-window-open'
        Focus-Address
        Send-FixtureKeys '^+n'
        $null = Read-SessionStage 'private-window-close'
        $privateFrame = Get-Content "$evidence/private-window-close.ready"
        $privateHandle = [IntPtr]([long]$privateFrame[0])
        $window = [Windows.Automation.AutomationElement]::FromHandle($privateHandle)
        Focus-Address
        $null = Wait-For 'private window focus' {
            $field.Current.HasKeyboardFocus -and [FixtureDesktop]::OwnsForeground($privateHandle)
        }
        $null = Wait-For 'the private window page to paint' {
            [FixtureDesktop]::IsPagePainted($privateHandle, [int]$privateFrame[1], [int]$privateFrame[2])
        }
        Save-Window $privateHandle 'private-window'
        if (![FixtureDesktop]::OwnsForeground($privateHandle)) { throw 'The private window lost keyboard focus.' }
        [Windows.Forms.SendKeys]::SendWait('^w')
    }
}

$evidence = (New-Item -ItemType Directory -Path (Join-Path $build ("verify-$Engine-" + [Guid]::NewGuid().ToString('N')))).FullName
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
    $env:YAB_WINDOWS_ENGINE = $Engine
    $env:YAB_WINDOWS_VERIFY_FIELD = if ($VerifyField) { '1' } else { '0' }
    $env:YAB_WINDOWS_VERIFY_SPACES = if ($Spaces) { '1' } else { '0' }
    $env:YAB_WINDOWS_VERIFY_SESSION = if ($Session) { '1' } else { '0' }
    $env:YAB_WINDOWS_VERIFY_PRIVATE = if ($Private) { '1' } else { '0' }
    $env:YAB_WINDOWS_VERIFY_RECOVERY = if ($Recovery) { '1' } else { '0' }
    $env:YAB_WINDOWS_VERIFY_HOSTING = if ($Hosting) { '1' } else { '0' }
    $env:YAB_WINDOWS_WEBVIEW2_CRX = if ($StorePackage) { $StorePackage } else { $null }
    $appDir = Split-Path $app -Parent
    $runtime = (Get-Content "$appDir/swift-runtime.txt" -Raw).Trim()
    $env:DOTNET_ROOT = (Get-Content "$appDir/dotnet-root.txt" -Raw).Trim()
    $env:Path = $runtime + ';' + (($env:Path -split ';' | Where-Object { $_ -notmatch '\\Swift\\Toolchains\\' }) -join ';')

    if ($StorePackage) {
        $browser = Start-Process -FilePath $app -WorkingDirectory $appDir -PassThru
        if ($env:YAB_WINDOWS_WEBVIEW2_CRASH_CLEANUP -eq '1') {
            $null = Wait-For 'the persisted mixed split crash fixture' { Test-Path "$evidence/crash-cleanup-ready.json" }
            Copy-Item -LiteralPath "$evidence/windows-session.json" -Destination "$evidence/before-crash-session.json"
            $originalPID = $browser.Id
            Stop-Process -InputObject $browser -Force
            if (!$browser.WaitForExit(10000)) { throw 'The disposable Yab process did not terminate.' }
            Set-Content "$evidence/forced-termination.txt" "Terminated disposable Yab PID $originalPID."
            $browser = Start-Process -FilePath $app -WorkingDirectory $appDir -PassThru
            $null = Wait-For 'orphan cleanup and regular session restore' { Test-Path "$evidence/crash-cleanup-pass.txt" }
            if (!$browser.CloseMainWindow() -or !$browser.WaitForExit(15000) -or $browser.ExitCode -ne 0) {
                throw 'The restored disposable Yab process did not close cleanly.'
            }
            Get-Content "$evidence/crash-cleanup-pass.txt"
            return
        }
        if ($env:YAB_WINDOWS_WEBVIEW2_EXTENSION_PROTOTYPE) {
            [void][FixtureDesktop]::SetThreadDpiAwarenessContext([IntPtr](-4))
            foreach ($stage in 'hosted-popup-active-tab', 'hosted-popup-with-grant', 'hosted-popup-after-tab-switch', 'bitwarden-popup') {
                $prior = if ($stage -eq 'hosted-popup-after-tab-switch') { 'hosted-popup-with-grant' } else { $stage }
                $ready = "$evidence/$stage.ready"
                $null = Wait-For $stage { (Test-Path $ready) -or (Test-Path "$evidence/$prior.skipped") }
                if (!(Test-Path $ready)) { continue }
                if ($stage -eq 'bitwarden-popup') {
                    $handle = [IntPtr]([long](Get-Content "$evidence/$stage.hwnd"))
                    $paintDeadline = [DateTime]::UtcNow.AddSeconds(3)
                    do {
                        $painted = [FixtureDesktop]::DevToolsHasPainted($handle) -and [FixtureDesktop]::OwnsForeground($handle)
                        if (!$painted) { Start-Sleep -Milliseconds 100 }
                    } until ($painted -or [DateTime]::UtcNow -ge $paintDeadline)
                    if ($painted) { Save-Window $handle 'bitwarden-popup' }
                    New-Item -ItemType File -Path "$evidence/$stage.continue" | Out-Null
                } else {
                    $point = Get-Content $ready
                    $handle = [IntPtr]([long]$point[0])
                    $client = [FixtureDesktop]::ClientOrigin($handle)
                    if (![FixtureDesktop]::Click($handle, $client.X + [int]$point[1], $client.Y + [int]$point[2])) {
                        throw "Could not click the test vault in $stage."
                    }
                    $result = "$stage-result"
                    $null = Wait-For $result { (Test-Path "$evidence/$result.ready") -or (Test-Path "$evidence/$prior.skipped") }
                    if (Test-Path "$evidence/$result.ready") {
                        if ([FixtureDesktop]::OwnsForeground($handle)) { Save-Window $handle $result }
                        New-Item -ItemType File -Path "$evidence/$result.continue" | Out-Null
                    }
                }
            }
        }
        $null = Wait-For 'the WebView2 extension fixture' { Test-Path "$evidence/store-pass.txt" }
        if (!$browser.CloseMainWindow() -or !$browser.WaitForExit(15000) -or $browser.ExitCode -ne 0) {
            throw 'The WebView2 extension fixture did not close cleanly.'
        }
        Get-Content "$evidence/store-pass.txt"
        return
    }

    if ($Recovery) {
        $browser = Start-Process -FilePath $app -WorkingDirectory $appDir -PassThru
        foreach ($stage in 'devtools-before', 'renderer-failed', 'renderer-recovered', 'devtools-after') {
            if ($stage -like 'devtools-*') {
                $null = Read-SessionStage "$stage-request"
                $request = Get-Content "$evidence/$stage-request.ready"
                $browser.Refresh()
                $window = [Windows.Automation.AutomationElement]::FromHandle([IntPtr]([long]$request[0]))
                if ($stage -eq 'devtools-before') {
                    Open-FixtureContext (Find-VisibleControl "Tab-$($request[1])")
                    Invoke-NativeControl (Find-VisibleControl 'DeveloperToolsMenuItem')
                } else {
                    Focus-Address
                    Send-FixtureKeys '^+i'
                }
            }
            $handle = Wait-For $stage {
                if (Test-Path "$evidence/$stage.ready") { Get-Content "$evidence/$stage.ready" }
            }
            $handle = [IntPtr]([long]$handle)
            if ($stage -eq 'renderer-recovered') {
                $paint = Get-Content "$evidence/renderer-recovered-paint.txt"
                $null = Wait-For 'the recovered pane to paint' {
                    [FixtureDesktop]::IsPagePainted($handle, [int]$paint[0], [int]$paint[1])
                }
            } elseif ($stage -like 'devtools-*') {
                try {
                    if ($Engine -eq 'webview2') {
                        $bounds = [FixtureDesktop]::Frame($handle)
                        [void][FixtureDesktop]::Click($handle, $bounds.Left + 32, $bounds.Top + 14)
                    }
                    $null = Wait-For "painted $stage" { [FixtureDesktop]::DevToolsHasPainted($handle) }
                } catch {
                    [FixtureDesktop]::DescribeWindows($handle) | Set-Content "$evidence/$stage-windows.txt"
                    Save-Window $handle "$stage-unpainted"
                    throw
                }
            }
            Save-Window $handle $stage
            New-Item -ItemType File "$evidence/$stage.continue" | Out-Null
            if ($stage -eq 'renderer-failed') {
                Click-Page 'renderer-reload'
            }
        }
        $null = Wait-For 'renderer recovery' { Test-Path "$evidence/recovery-pass.txt" }
        if (!$browser.CloseMainWindow() -or !$browser.WaitForExit(15000) -or $browser.ExitCode -ne 0) {
            throw 'The recovery fixture host did not close cleanly.'
        }
        Get-Content "$evidence/recovery-pass.txt"
        return
    }

    if ($Private) {
        foreach ($stage in 'private-seeded', 'private-pass') {
            $browser = Start-Process -FilePath $app -WorkingDirectory $appDir -PassThru
            if ($stage -eq 'private-seeded') { Invoke-PrivateControls }
            if (!$browser.WaitForExit(15000)) { throw "The $stage host timed out." }
            if (Test-Path "$evidence/failure.txt") { throw (Get-Content -Raw "$evidence/failure.txt") }
            if (Test-Path "$evidence/profile/shutdown-failure.txt") {
                throw (Get-Content -Raw "$evidence/profile/shutdown-failure.txt")
            }
            if ($browser.ExitCode -ne 0 -or !(Test-Path "$evidence/$stage.txt")) {
                throw "The $stage host exited without completing the fixture (code $($browser.ExitCode))."
            }
            Get-Content "$evidence/$stage.txt"
        }
        $sessionText = Get-Content -Raw "$evidence/windows-session.json"
        if ($sessionText -match 'private-marker|mode=related|mode=independent|mode=window|privateSessionID') {
            throw 'The Windows session file contains private state.'
        }
        Get-Content "$evidence/private-runtime.txt"
        return
    }

    if ($Session) {
        foreach ($stage in 'session-saved', 'session-restored') {
            $browser = Start-Process -FilePath $app -WorkingDirectory $appDir -PassThru
            if ($stage -eq 'session-saved') { Invoke-SessionControls }
            $frame = Wait-For $stage {
                if (Test-Path "$evidence/$stage.ready") {
                    $lines = @(Get-Content "$evidence/$stage.ready")
                    if ($lines.Length -eq 3) { ,$lines }
                }
            }
            $handle = [IntPtr]([long]$frame[0])
            foreach ($location in $frame[1..2]) {
                $x, $y = $location.Split(',')
                $null = Wait-For "$stage pane paint at $location" {
                    [FixtureDesktop]::IsPagePainted($handle, [int]$x, [int]$y)
                }
            }
            Save-Window $handle $stage
            New-Item -ItemType File "$evidence/$stage.continue" | Out-Null
            if (!$browser.WaitForExit(15000) -or $browser.ExitCode -ne 0) {
                throw "The $stage host did not close cleanly."
            }
            if (Test-Path "$evidence/failure.txt") { throw (Get-Content -Raw "$evidence/failure.txt") }
        }
        Get-Content "$evidence/session-pass.txt"
        return
    }

    $browser = Start-Process -FilePath $app -WorkingDirectory $appDir -PassThru
    $window = Wait-For 'Yab Dev window' {
        $browser.Refresh()
        if ($browser.MainWindowHandle -ne [IntPtr]::Zero -and $browser.MainWindowTitle -eq 'Yab Dev') {
            [Windows.Automation.AutomationElement]::FromHandle($browser.MainWindowHandle)
        }
    }
    if ($Hosting) {
        Invoke-HostingMatrix -Captures $HostingCapture
        return
    }
    Focus-Address
    $typed = "127.0.0.1:$port/profile.html?mode=write"
    $value.SetValue($typed)
    Send-FixtureKeys '{ENTER}'

    $null = Wait-For 'typed fixture navigation and website state' { Test-Path "$evidence/work.ready" }
    if ((Find-VisibleControl 'OpenAddress').Current.HelpText -ne "http://$typed") {
        throw 'The address button did not expose the committed URL.'
    }
    [FixtureDesktop]::DescribeWindows($browser.MainWindowHandle) | Set-Content "$evidence/windows.txt"
    $point = Get-Content "$evidence/paint.ready"
    $null = Wait-For 'visible fixture pixels' {
        [FixtureDesktop]::IsPagePainted($browser.MainWindowHandle, [int]$point[0], [int]$point[1])
    }
    Save-Window $browser.MainWindowHandle 'typed-navigation'
    New-Item -ItemType File "$evidence/work.continue" | Out-Null

    $null = Wait-For 'shared website state' { Test-Path "$evidence/shared.ready" }
    Save-Window $browser.MainWindowHandle 'shared-profile'
    New-Item -ItemType File "$evidence/shared.continue" | Out-Null

    $null = Wait-For 'retired navigation rejection' { Test-Path "$evidence/replacement.ready" }
    Save-Window $browser.MainWindowHandle 'replacement'
    New-Item -ItemType File "$evidence/replacement.continue" | Out-Null
    Click-Page 'link'
    Click-Page 'focus'
    $null = Wait-For 'page window foreground' { [FixtureDesktop]::OwnsForeground($browser.MainWindowHandle) }
    Send-FixtureKeys 'x'
    $null = Wait-For 'typing in the original web input' { Test-Path "$evidence/page-focus.ready" }
    Save-Window $browser.MainWindowHandle 'page-focus'
    Send-FixtureKeys '^l'
    $null = Wait-For 'Ctrl+L result' {
        (Test-Path "$evidence/address-focus.ready") -or (Test-Path "$evidence/click-address.ready")
    }
    if (Test-Path "$evidence/click-address.ready") { Focus-Address }
    $null = Wait-For 'Address has keyboard focus' { (Get-AddressEditor).Current.HasKeyboardFocus }
    Save-Window $browser.MainWindowHandle 'address-focus'
    Send-FixtureKeys '{ESC}'
    $null = Wait-For 'original webpage input to regain focus' { Test-Path "$evidence/page-return.ready" }
    Send-FixtureKeys 'y'
    if ($VerifyField) {
        $null = Wait-For 'field fixture' { Test-Path "$evidence/field.ready" }
        Focus-Address
        $value.SetValue('full screen')
        $null = Wait-For 'visible offer order' { Test-Path "$evidence/field-offers.ready" }
        Save-Window $browser.MainWindowHandle 'field-offers'
        New-Item -ItemType File "$evidence/field-offers.continue" | Out-Null
        Send-FixtureKeys '{DOWN}{ENTER}'
        $null = Wait-For 'entered full screen' { Test-Path "$evidence/entered-full-screen.ready" }
        Focus-Address
        $value.SetValue('full screen')
        $null = Wait-For 'Exit Full Screen offer' { Test-Path "$evidence/exit-offer.ready" }
        Send-FixtureKeys '{F11}'
        $null = Wait-For 'reload fixture' { Test-Path "$evidence/reload-ready.txt" }
        Focus-Address
        Send-FixtureKeys '^r'
        $null = Wait-For 'reload alias fixture' { Test-Path "$evidence/reload-alias.ready" }
        Focus-Address
        $value.SetValue('refresh')
        $null = Wait-For 'reload offer' { Test-Path "$evidence/reload-offer.ready" }
        $reload = Wait-For 'accessible Reload Page offer' {
            $condition = [Windows.Automation.PropertyCondition]::new(
                [Windows.Automation.AutomationElement]::NameProperty, 'Reload Page')
            $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
        }
        $bounds = $reload.Current.BoundingRectangle
        $cursor = [Windows.Forms.Cursor]::Position
        try {
            [void][FixtureDesktop]::Click($browser.MainWindowHandle, [int]($bounds.Left + $bounds.Width / 2),
                [int]($bounds.Top + $bounds.Height / 2), $false)
            $null = Wait-For 'search fixture' { Test-Path "$evidence/search-ready.txt" }
        } finally {
            [Windows.Forms.Cursor]::Position = $cursor
        }
        Focus-Address
        $value.SetValue('C++ local fixture')
        Send-FixtureKeys '{ENTER}'
        $null = Wait-For 'local file fixture' { Test-Path "$evidence/file-ready.txt" }
        Focus-Address
        $value.SetValue((Get-Content -LiteralPath "$evidence/file-ready.txt" -Raw))
        Send-FixtureKeys '{ENTER}'
        $null = Wait-For 'UNC fixture' { Test-Path "$evidence/unc.ready" }
        Focus-Address
        $value.SetValue('\\localhost\fixture share\local.html')
        $null = Wait-For 'UNC file offer' { Test-Path "$evidence/unc-offer.ready" }
        Send-FixtureKeys '{ESC}'
    }
    if ($Spaces) { Verify-SpaceMoves }
    $null = Wait-For 'focus comparison' { Test-Path "$evidence/result.txt" }
    if ($VerifyField -and @(Select-String -LiteralPath "$evidence/http.log" -SimpleMatch 'GET /profile.html?mode=search&q=').Count -ne 1) {
        throw 'Expected exactly one request to the selected search route.'
    }
    if (!$browser.CloseMainWindow() -or !$browser.WaitForExit(8000)) {
        throw 'The fixture host did not close cleanly.'
    }
    $shutdownFailure = "$evidence/profile/shutdown-failure.txt"
    if (Test-Path $shutdownFailure) { throw (Get-Content -Raw $shutdownFailure) }
    if ($browser.ExitCode -ne 0) { throw "The fixture host exited with code $($browser.ExitCode)." }
    Get-Content "$evidence/result.txt"
    if ($VerifyField) { Get-Content "$evidence/field-pass.txt" }
    if ($Spaces) { Get-Content "$evidence/spaces-pass.txt" }
} finally {
    if ($browser -and !$browser.HasExited) {
        [void]$browser.CloseMainWindow()
        if (!$browser.WaitForExit(4000)) { Stop-Process -InputObject $browser }
    }
    if (!$server.HasExited) { Stop-Process -InputObject $server }
}
