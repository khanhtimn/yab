# Dot-sourced by verify.ps1. Only -Hosting drives this matrix.
function Get-HostingProbe {
    $name = 'hosting-' + [Guid]::NewGuid().ToString('N')
    New-Item -ItemType File -Path "$evidence/$name.request" | Out-Null
    Wait-For 'the live hosting probe' {
        $response = "$evidence/$name.json"
        if (Test-Path -LiteralPath $response) {
            $probe = Get-Content -Raw -LiteralPath $response | ConvertFrom-Json
            Remove-Item -LiteralPath $response
            $probe
        }
    }
}

function Wait-HostingProbe([scriptblock]$Check) {
    $deadline = [DateTime]::UtcNow.AddSeconds(4)
    do {
        $probe = Get-HostingProbe
        if (& $Check $probe) { return $probe }
    } while ([DateTime]::UtcNow -lt $deadline)
    $probe
}

function Write-HostingResult($Stage, $Check, $Status, $Observed) {
    $entry = [ordered]@{ engine = $Engine; stage = $Stage; check = $Check; status = $Status; observed = $Observed }
    $entry | ConvertTo-Json -Compress -Depth 12 | Add-Content -Encoding UTF8 "$evidence/hosting-results.jsonl"
    Write-Host "$Status $Stage/$Check"
}

function Write-HostingCheck($Stage, $Check, [bool]$Passed, $Observed) {
    $status = if ($Passed) { 'Pass' } else { 'Fail' }
    Write-HostingResult $Stage $Check $status $Observed
}

function Click-HostingPoint([int]$X, [int]$Y, [bool]$RestorePointer = $true) {
    [FixtureDesktop]::Click($browser.MainWindowHandle, $X, $Y, $RestorePointer, $false, $false)
}

function Get-HostingScreenPoint($Point) {
    $client = [FixtureDesktop]::ClientOrigin($browser.MainWindowHandle)
    [Windows.Point]::new($client.X + $Point.X, $client.Y + $Point.Y)
}

function Focus-HostingAddress {
    $bounds = $field.Current.BoundingRectangle
    [void](Click-HostingPoint ($bounds.Left + $bounds.Width / 2) ($bounds.Top + $bounds.Height / 2))
    Wait-HostingProbe { param($state) $state.AddressFocused }
}

function Get-HostingUiaElement($Element) {
    $current = $Element.Current
    $bounds = $current.BoundingRectangle
    [pscustomobject]@{
        name = $current.Name; id = $current.AutomationId; type = $current.ControlType.ProgrammaticName
        process = $current.ProcessId; framework = $current.FrameworkId; keyboardFocus = $current.HasKeyboardFocus
        bounds = if (!$bounds.IsEmpty) { @($bounds.Left, $bounds.Top, $bounds.Width, $bounds.Height) }
    }
}

function Test-HostingUiaFocus($Kind, $Point) {
    $deadline = [DateTime]::UtcNow.AddSeconds(3)
    do {
        $matched = $false
        try {
            $element = [Windows.Automation.AutomationElement]::FocusedElement
            $focused = Get-HostingUiaElement $element
            if ($Kind -eq 'Address') {
                $matched = $focused.keyboardFocus -and [Windows.Automation.Automation]::Compare($element, $field)
            } else {
                $matched = $focused.keyboardFocus -and $focused.name -eq 'Hosting page input' -and
                    $focused.type -eq 'ControlType.Edit' -and $element.Current.BoundingRectangle.Contains($Point)
            }
            $matched = $matched -and [FixtureDesktop]::OwnsForeground($browser.MainWindowHandle)
        } catch {
            $focused = @{ error = $_.Exception.Message }
        }
        if (!$matched) { Start-Sleep -Milliseconds 100 }
    } until ($matched -or [DateTime]::UtcNow -ge $deadline)
    [pscustomobject]@{ matched = $matched; focused = $focused }
}

function Get-HostingUiaHit($Point) {
    $path = @()
    try {
        $element = [Windows.Automation.AutomationElement]::FromPoint($Point)
        $walker = [Windows.Automation.TreeWalker]::RawViewWalker
        for ($i = 0; $element -and $i -lt 16; $i++) {
            $path += Get-HostingUiaElement $element
            if ($path[-1].id -eq 'AddressOffers') { break }
            $element = $walker.GetParent($element)
        }
    } catch {
        $path += @{ error = $_.Exception.Message }
    }
    $path
}

function Save-HostingWindow($Name) {
    if (![FixtureDesktop]::OwnsForeground($browser.MainWindowHandle)) {
        throw 'The hosting fixture lost the foreground before capture.'
    }
    $frame = [FixtureDesktop]::Frame($browser.MainWindowHandle)
    Save-Window $browser.MainWindowHandle $Name
    [pscustomobject]@{ path = "$evidence/$Name.png"; frame = @($frame.Left, $frame.Top, $frame.Right, $frame.Bottom) }
}

function Compare-HostingPaint($Before, $After, $Probe) {
    if (($Before.frame -join ',') -ne ($After.frame -join ',')) { throw 'The window moved between paired captures.' }
    $topLeft = Get-HostingScreenPoint $Probe.Row
    $reference = Get-HostingScreenPoint $Probe.Reference
    $x = $Before.frame[0] + $fixtureCaptureInset
    $y = $Before.frame[1] + $fixtureCaptureInset
    $row = [Drawing.Rectangle]::new(($topLeft.X - $x), ($topLeft.Y - $y), $Probe.Row.Width, $Probe.Row.Height)
    $referencePixel = [Drawing.Point]::new(($reference.X - $x), ($reference.Y - $y))
    $baseline = [Drawing.Bitmap]::new($Before.path)
    try {
        $capture = [Drawing.Bitmap]::new($After.path)
        try { [HostingPaint]::Compare($baseline, $capture, $row, $referencePixel) }
        finally { $capture.Dispose() }
    } finally { $baseline.Dispose() }
}

function Open-HostingOffers {
    # Keep the exact command independent of the desktop's current IME.
    $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('refresh')
    Wait-HostingProbe { param($state) $state.Row -and $state.OfferTitles[0] -eq 'Reload Page' }
}

function Test-HostingEscape($Stage) {
    $initial = Get-HostingProbe
    if (!$initial.Input) { throw 'The live page input has no usable coordinates.' }
    $point = Get-HostingScreenPoint $initial.Input
    $hit = Click-HostingPoint $point.X $point.Y
    $page = Wait-HostingProbe { param($state) $state.Page.focused }
    Write-HostingCheck $Stage 'page-pointer-focus' $page.Page.focused @{ hwnd = "$hit"; page = $page.Page }
    $uia = Test-HostingUiaFocus Page $point
    Write-HostingCheck $Stage 'uia-page' $uia.matched $uia.focused
    if (!$page.Page.focused) { throw 'The webpage input did not receive the real click.' }
    Send-FixtureKeys '^ax'
    $page = Wait-HostingProbe { param($state) $state.Page.focused -and $state.Page.value -eq 'x' }
    Write-HostingCheck $Stage 'page-typing' ($page.Page.value -eq 'x') $page.Page
    $baseline = Save-HostingWindow "$Stage-before"

    Send-FixtureKeys '^l'
    $address = Wait-HostingProbe { param($state) $state.AddressFocused -or $state.Page.shortcuts -ne $page.Page.shortcuts }
    $shortcutWorked = $address.AddressFocused -and $address.Page.shortcuts -eq $page.Page.shortcuts
    Write-HostingCheck $Stage 'ctrl-l' $shortcutWorked @{ addressFocused = $address.AddressFocused; page = $address.Page }
    $entry = 'Ctrl+L'
    if (!$address.AddressFocused) {
        $entry = 'click'
        $address = Focus-HostingAddress
    }
    $uia = Test-HostingUiaFocus Address
    Write-HostingCheck $Stage 'uia-address' $uia.matched @{ entry = $entry; focused = $uia.focused }
    if (!$address.AddressFocused) { throw 'The Address field could not receive input.' }

    $offer = Open-HostingOffers
    Write-HostingCheck $Stage 'offer-layout' ($offer.Row -and $offer.OfferTitles[0] -eq 'Reload Page') $offer
    $overlay = Save-HostingWindow "$Stage-overlay"
    if ($offer.Row -and $offer.Reference) {
        $paint = Compare-HostingPaint $baseline $overlay $offer
        Write-HostingCheck $Stage 'overlay-paint' ($paint.Status -eq 'Painted') $paint
        $center = Get-HostingScreenPoint @{ X = $offer.Row.X + $offer.Row.Width / 2; Y = $offer.Row.Y + $offer.Row.Height / 2 }
        $path = @(Get-HostingUiaHit $center)
        Write-HostingCheck $Stage 'uia-overlay-at-point' ($path.id -contains 'AddressOffers') $path
        $offerName = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::NameProperty, 'Reload Page')
        $named = @($window.FindAll([Windows.Automation.TreeScope]::Descendants, $offerName) |
            Where-Object { !$_.Current.IsOffscreen } | ForEach-Object { Get-HostingUiaElement $_ })
        Write-HostingCheck $Stage 'uia-overlay-tree' ($named.Count -gt 0) $named
    }

    if ($offer.Row) {
        Send-FixtureKeys '{DOWN}'
        $selection = Wait-HostingProbe { param($state) $state.SelectedOffer -eq 'Reload Page' }
        Write-HostingCheck $Stage 'keyboard-offer-selection' ($selection.SelectedOffer -eq 'Reload Page') $selection.SelectedOffer
    }
    Send-FixtureKeys '{ESC}'
    $dismissed = Wait-HostingProbe { param($state) $state.Page.focused -and !$state.OfferTitles.Count }
    $restored = $dismissed.Page.focused -and $dismissed.Page.value -eq 'x' -and !$dismissed.OfferTitles.Count
    Write-HostingCheck $Stage 'escape-focus-return' $restored @{ entry = $entry; state = $dismissed }
    $after = Save-HostingWindow "$Stage-escape"
    if ($offer.Row -and $offer.Reference) {
        $paint = Compare-HostingPaint $baseline $after $offer
        $uncovered = $paint.Status -eq 'RowStillShowsPage' -and $paint.PageSamplesAfter -eq $paint.Samples
        Write-HostingCheck $Stage 'escape-uncover' $uncovered $paint
    }
    $uia = Test-HostingUiaFocus Page $point
    Write-HostingCheck $Stage 'uia-page-return' $uia.matched $uia.focused
    if ($dismissed.Page.focused) {
        Send-FixtureKeys 'y'
        $typed = Wait-HostingProbe { param($state) $state.Page.value -eq 'xy' }
        Write-HostingCheck $Stage 'typing-after-escape' ($typed.Page.focused -and $typed.Page.value -eq 'xy') $typed.Page
    }
}

function Test-HostingOfferClick($Stage) {
    $address = Focus-HostingAddress
    if (!$address.AddressFocused) { throw 'The Address field could not receive input.' }
    $offer = Open-HostingOffers
    if (!$offer.Row -or $offer.OfferTitles[0] -ne 'Reload Page') {
        Write-HostingCheck $Stage 'offer-pointer' $false $offer
        return
    }
    $point = Get-HostingScreenPoint @{ X = $offer.Row.X + $offer.Row.Width / 2; Y = $offer.Row.Y + $offer.Row.Height / 2 }
    $cursor = [Windows.Forms.Cursor]::Position
    try {
        $hit = Click-HostingPoint $point.X $point.Y $false
        $after = Wait-HostingProbe { param($state) $state.Page.loads -gt $offer.Page.loads -or
                                                $state.Page.presses -gt $offer.Page.presses }
    } finally {
        [Windows.Forms.Cursor]::Position = $cursor
    }
    $accepted = $after.Page.loads -eq ($offer.Page.loads + 1) -and $after.Page.presses -eq $offer.Page.presses -and
        !$after.OfferTitles.Count
    Write-HostingCheck $Stage 'offer-pointer' $accepted @{ point = @($point.X, $point.Y); hwnd = "$hit"; before = $offer; after = $after }
    $null = Save-HostingWindow "$Stage-click"
}

function Get-HostingEnvironment {
    $probe = Get-HostingProbe
    $handle = $browser.MainWindowHandle
    $screen = [Windows.Forms.Screen]::FromHandle($handle)
    $frame = [FixtureDesktop]::Frame($handle)
    [pscustomobject]@{
        dpi = [FixtureDesktop]::GetDpiForWindow($handle); xamlScale = $probe.Scale; monitor = $screen.DeviceName
        frame = @($frame.Left, $frame.Top, $frame.Right, $frame.Bottom)
        workArea = @($screen.WorkingArea.Left, $screen.WorkingArea.Top, $screen.WorkingArea.Right, $screen.WorkingArea.Bottom)
        nativeTheme = $probe.Theme; pageDark = $probe.Page.dark; pageScale = $probe.Page.devicePixelRatio
        viewport = $probe.Page.viewport
    }
}

function Invoke-HostingRound($Stage) {
    Write-HostingResult $Stage 'environment' 'Captured' (Get-HostingEnvironment)
    try { Test-HostingEscape $Stage } catch { Write-HostingResult $Stage 'focus-and-overlay' 'Fail' $_.Exception.Message }
    try { Test-HostingOfferClick $Stage } catch { Write-HostingResult $Stage 'offer-pointer' 'Fail' $_.Exception.Message }
    [FixtureDesktop]::DescribeWindows($browser.MainWindowHandle) | Set-Content "$evidence/$Stage-windows.txt"
}

function Invoke-HostingCapture([string]$Kind) {
    $before = Get-HostingEnvironment
    $instructions = switch ($Kind) {
        'snap' { 'Activate Yab and snap it to a left or right half using Windows+Left/Right. Type the side or skip' }
        'dpi' { 'Move Yab to a monitor with a different scaling setting. Type a description or skip' }
        'theme' { 'Change the Windows default app mode between Light and Dark. Type the new mode or skip' }
        'screen-reader' { 'With a screen reader running, click Hosting page input, then press Ctrl+L (click Address if it misses). Paste refresh, press Down, then Escape. Type pass or fail followed by what was announced, or skip' }
    }
    $note = Read-Host $instructions
    if (!$note -or $note -eq 'skip') {
        Write-HostingResult $Kind 'operator-capture' 'Incomplete' $note
        return
    }
    if ($Kind -eq 'screen-reader') {
        $status = if ($note -match '^pass\s+\S') { 'Pass' } elseif ($note -match '^fail\s+\S') { 'Fail' } else { 'Incomplete' }
        Write-HostingResult $Kind 'operator-capture' $status $note
        return
    }

    $after = Get-HostingEnvironment
    $changed = switch ($Kind) {
        'snap' {
            $frame = $after.frame
            $area = $after.workArea
            # DWM can report a small inset around a snapped window.
            $tolerance = [Math]::Max(16, $after.dpi / 6)
            $width = $area[2] - $area[0]
            $frameWidth = $frame[2] - $frame[0]
            $edge = if ($note -eq 'left') { [Math]::Abs($frame[0] - $area[0]) -le $tolerance }
                    else { $note -eq 'right' -and [Math]::Abs($frame[2] - $area[2]) -le $tolerance }
            $edge -and [Math]::Abs($frameWidth - $width / 2) -le $tolerance -and
                [Math]::Abs($frame[1] - $area[1]) -le $tolerance -and [Math]::Abs($frame[3] - $area[3]) -le $tolerance
        }
        'dpi' { $after.monitor -ne $before.monitor -and $after.dpi -ne $before.dpi -and $after.xamlScale -ne $before.xamlScale }
        'theme' { $after.nativeTheme -ne $before.nativeTheme -and $after.nativeTheme -eq $note }
    }
    $status = if ($changed) { 'Captured' } else { 'Incomplete' }
    Write-HostingResult $Kind 'operator-capture' $status @{ note = $note; before = $before; after = $after }
    if ($Kind -eq 'dpi' -and $changed) {
        Write-HostingCheck $Kind 'page-scale' ([Math]::Abs($after.pageScale - $after.xamlScale) -lt 0.01) $after
    }
    if ($Kind -eq 'theme' -and $changed) {
        Write-HostingCheck $Kind 'page-color-scheme' ($after.pageDark -eq ($after.nativeTheme -eq 'Dark')) $after
    }
    Invoke-HostingRound $Kind
}

function Invoke-HostingMatrix([string[]]$Captures) {
    $address = $field.Current.BoundingRectangle
    [void](Click-HostingPoint ($address.Left + $address.Width / 2) ($address.Top + $address.Height / 2))
    $null = Wait-For 'hosting Address focus' { $field.Current.HasKeyboardFocus }
    $value = $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $value.SetValue("127.0.0.1:$port/hosting.html")
    Send-FixtureKeys '{ENTER}'
    $null = Wait-For 'hosting navigation and runtime' { Test-Path "$evidence/hosting.ready" }
    Invoke-HostingRound 'baseline'
    foreach ($kind in 'snap', 'dpi', 'theme', 'screen-reader') {
        if ($kind -in $Captures) { Invoke-HostingCapture $kind }
        else { Write-HostingResult $kind 'operator-capture' 'Skipped' 'Capture was not requested.' }
    }

    if (!$browser.CloseMainWindow() -or !$browser.WaitForExit(8000) -or $browser.ExitCode -ne 0) {
        throw 'The hosting fixture host did not close cleanly.'
    }
    if (Test-Path "$evidence/profile/shutdown-failure.txt") { throw (Get-Content -Raw "$evidence/profile/shutdown-failure.txt") }
    $results = @(Get-Content "$evidence/hosting-results.jsonl" | ForEach-Object { ConvertFrom-Json $_ })
    $summary = $results | Group-Object status | ForEach-Object { "$($_.Name)=$($_.Count)" }
    $summary -join ' '
    if ($results.status -contains 'Fail' -or $results.status -contains 'Incomplete') {
        throw "The $Engine hosting matrix has failed or incomplete checks. See $evidence/hosting-results.jsonl."
    }
}
