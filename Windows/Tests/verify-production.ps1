function Get-ProductionWindow([IntPtr]$Exclude = [IntPtr]::Zero, [string]$Title = 'Yab Dev') {
    $process = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$browser.Id)
    Wait-For 'a Yab Dev window' {
        [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $process) |
            Where-Object { $_.Current.Name -eq $Title -and $_.Current.NativeWindowHandle -ne $Exclude.ToInt64() } |
            Select-Object -First 1
    }
}

function Visit-ProductionProfile([string]$Stage, [string]$State, [switch]$Seed, [switch]$Private) {
    $address = "http://127.0.0.1:$port/engine-profile.html?stage=$Stage"
    if ($Seed) { $address += '&seed=1' }
    Focus-ProductionAddress
    Submit-FixtureAddress $address
    $prefix = if ($Private) { "Private $([char]0x00b7) " } else { '' }
    $null = Find-VisibleControl "$prefix$Stage $State" -ByName
    "$Stage $State" | Add-Content -LiteralPath "$evidence/production-results.txt"
}

function Focus-ProductionAddress {
    $handle = [IntPtr]$window.Current.NativeWindowHandle
    $null = Wait-For 'the production address field to take focus' {
        $editor = Get-AddressEditor
        if ($editor -and $editor.Current.HasKeyboardFocus -and [FixtureDesktop]::OwnsForeground($handle)) {
            return $true
        }
        $target = if ($editor) { $editor } else { Find-VisibleControl 'OpenAddress' }
        $bounds = $target.Current.BoundingRectangle
        [void][FixtureDesktop]::Click($handle, [int]($bounds.Left + $bounds.Width / 2),
            [int]($bounds.Top + $bounds.Height / 2))
        $false
    }
}

function Add-ProductionSpace([string]$Name, [switch]$Separate) {
    Invoke-NativeControl (Find-VisibleControl 'NewSpace')
    $nameBox = Find-VisibleControl 'SpaceName'
    $nameBox.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($Name)
    if ($Separate) { Invoke-NativeControl (Find-VisibleControl 'Separate sign-ins' -ByName -Type 'RadioButton') }
    Invoke-NativeControl (Find-VisibleControl 'Create' -ByName -Type 'Button')
    $null = Wait-For 'the Space dialog to close' {
        $names = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::AutomationIdProperty, 'SpaceName')
        !$window.FindFirst([Windows.Automation.TreeScope]::Descendants, $names)
    }
}

function Close-ProductionWindow([IntPtr]$Handle) {
    $target = [Windows.Automation.AutomationElement]::FromHandle($Handle)
    $target.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
}

function Invoke-ProductionCheck {
    $previousDataRoot = $env:YAB_WINDOWS_DEV_DATA_ROOT
    $env:YAB_WINDOWS_DEV_DATA_ROOT = (New-Item -ItemType Directory "$evidence/normal-dev-data").FullName
    try {
        $script:browser = Start-Process -FilePath $app -WorkingDirectory $appDir -PassThru
        $script:window = Get-ProductionWindow
        $firstHandle = [IntPtr]$window.Current.NativeWindowHandle
        Visit-ProductionProfile 'seed' 'present present' -Seed

        Add-ProductionSpace 'Shared'
        Visit-ProductionProfile 'shared' 'present present'
        Add-ProductionSpace 'Independent' -Separate
        Visit-ProductionProfile 'independent' 'empty empty'
        Select-FixtureSpace 'Shared'
        Visit-ProductionProfile 'returned' 'present present'

        Focus-ProductionAddress
        [Windows.Forms.SendKeys]::SendWait('^n')
        $script:window = Get-ProductionWindow $firstHandle
        $secondHandle = [IntPtr]$window.Current.NativeWindowHandle
        Select-FixtureSpace 'Shared'
        Visit-ProductionProfile 'second-window' 'present present'
        Select-FixtureSpace 'Independent'
        Visit-ProductionProfile 'second-independent' 'empty empty'
        Close-ProductionWindow $secondHandle
        $null = Wait-For 'Yab to save its remaining window' {
            $saved = Join-Path $env:YAB_WINDOWS_DEV_DATA_ROOT 'windows-session.json'
            if (Test-Path -LiteralPath $saved) {
                ((Get-Content -LiteralPath $saved -Raw | ConvertFrom-Json).windows).Count -eq 1
            }
        }

        $script:window = [Windows.Automation.AutomationElement]::FromHandle($firstHandle)
        Focus-ProductionAddress
        [Windows.Forms.SendKeys]::SendWait('^+n')
        $script:window = Get-ProductionWindow -Title 'Yab Dev (Private)'
        Visit-ProductionProfile 'private-window' 'empty empty' -Private
        Close-ProductionWindow ([IntPtr]$window.Current.NativeWindowHandle)

        $modules = @($browser.Modules.ModuleName)
        if ('Microsoft.Web.WebView2.Core.dll' -notin $modules -or 'YabBrowserBridge.dll' -notin $modules -or
            'libcef.dll' -in $modules) { throw 'The normal host must load the Swift bridge and WebView2 without CEF.' }
        Close-ProductionWindow $firstHandle
        if (!$browser.WaitForExit(12000) -or $browser.ExitCode -ne 0) { throw 'The normal host did not exit cleanly.' }

        $script:browser = Start-Process -FilePath $app -WorkingDirectory $appDir -PassThru
        $script:window = Get-ProductionWindow
        $null = Find-VisibleControl 'returned present present' -ByName
        Visit-ProductionProfile 'after-restart' 'present present'
        Close-ProductionWindow ([IntPtr]$window.Current.NativeWindowHandle)
        if (!$browser.WaitForExit(12000) -or $browser.ExitCode -ne 0) { throw 'The restored host did not exit cleanly.' }
        Get-Content -LiteralPath "$evidence/production-results.txt"
    } finally {
        $env:YAB_WINDOWS_DEV_DATA_ROOT = $previousDataRoot
    }
}
