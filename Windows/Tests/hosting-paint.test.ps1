$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -Path "$PSScriptRoot/HostingPaint.cs" -ReferencedAssemblies System.Drawing

$before = [Drawing.Bitmap]::new(100, 100)
$after = [Drawing.Bitmap]::new(100, 100)
$graphics = [Drawing.Graphics]::FromImage($after)
$fixtureGreen = [Drawing.Color]::FromArgb(23, 173, 98)
$row = [Drawing.Rectangle]::new(5, 10, 75, 25)
$reference = [Drawing.Point]::new(10, 85)

function Assert-Paint($Expected, [string]$Case) {
    $observed = [HostingPaint]::Compare($before, $after, $row, $reference)
    if ($observed.Status -ne $Expected) { throw "$Case produced $observed" }
}

try {
    $source = [Drawing.Graphics]::FromImage($before)
    try { $source.Clear($fixtureGreen) } finally { $source.Dispose() }
    $graphics.Clear($fixtureGreen)
    Assert-Paint 'RowStillShowsPage' 'Popup behind the page'
    $graphics.FillRectangle([Drawing.Brushes]::White, 45, 10, 2, 25)
    Assert-Paint 'RowStillShowsPage' 'An incidental pixel change'
    $graphics.FillRectangle([Drawing.Brushes]::White, $row)
    Assert-Paint 'Painted' 'Opaque native row over the live page'
    $graphics.Clear([Drawing.Color]::White)
    Assert-Paint 'PageReferenceMissing' 'The uncovered part of the page disappeared'
    $before.SetPixel($reference.X, $reference.Y, [Drawing.Color]::White)
    Assert-Paint 'BaselineMissing' 'The fixture was covered before opening offers'
} finally {
    $graphics.Dispose()
    $after.Dispose()
    $before.Dispose()
}
'Hosting paint classifications passed.'
