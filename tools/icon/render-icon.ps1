# Renders the PDFinium app icon, a Levinium-style element tile: the symbol "Pdf" and the name
# "pdfinium" in a white frame on a red tile (small sizes drop the name), and writes
#   src/PDFinium.App/Assets/pdfinium.ico       Windows executable and window icon (16-256 px)
#   src/PDFinium.App/Assets/pdfinium-256.png   window icon on macOS/Linux
#   src/PDFinium.App/Assets/pdfinium-1024.png  master for macOS/Linux packaging
# Run with PowerShell 7 on Windows (uses System.Drawing and the Segoe UI font):
#   pwsh -File tools/icon/render-icon.ps1 [-PreviewDir <folder for one PNG per size>]
param([string]$PreviewDir)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $PSScriptRoot '..\..\src\PDFinium.App\Assets'
New-Item -ItemType Directory -Force $assets | Out-Null

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min($r * 2, [Math]::Min($w, $h))
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

# Fills text as outlines, its ink scaled to $inkHeight (cap height for "Pdf") but no wider than
# $maxWidth, centred on (cx, cy).
function Add-Text($graphics, [string]$text, [System.Drawing.FontStyle]$style, [float]$inkHeight, [float]$maxWidth, [float]$cx, [float]$cy) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $family = New-Object System.Drawing.FontFamily 'Segoe UI'
    $path.AddString($text, $family, [int]$style, 100, (New-Object System.Drawing.PointF 0, 0), [System.Drawing.StringFormat]::GenericTypographic)
    $bounds = $path.GetBounds()
    $scale = [Math]::Min($inkHeight / $bounds.Height, $maxWidth / $bounds.Width)
    $matrix = New-Object System.Drawing.Drawing2D.Matrix
    $matrix.Translate($cx, $cy)
    $matrix.Scale($scale, $scale)
    $matrix.Translate(-($bounds.X + $bounds.Width / 2), -($bounds.Y + $bounds.Height / 2))
    $path.Transform($matrix)
    $brush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $graphics.FillPath($brush, $path)
    $brush.Dispose(); $matrix.Dispose(); $family.Dispose(); $path.Dispose()
}

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bmp)
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.Clear([System.Drawing.Color]::Transparent)

    # Background: rounded tile with a diagonal red gradient.
    $tile = New-RoundRect 0 0 $size $size ($size * 0.2)
    $top = [System.Drawing.ColorTranslator]::FromHtml('#C62F35')
    $bottom = [System.Drawing.ColorTranslator]::FromHtml('#8E161C')
    $gradient = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $size, $size), $top, $bottom
    $graphics.FillPath($gradient, $tile)

    # The element cell: symbol over the name in a frame. Smaller sizes drop the name (96 px and
    # up only), then the frame (under 28 px), and snap the frame to whole pixels.
    $bold = [System.Drawing.FontStyle]::Bold
    $stroke = 0
    if ($size -ge 96) {
        $stroke = $size * 0.022
        $inset = $size * 0.17
        Add-Text $graphics 'Pdf' $bold ($size * 0.215) $size ($size / 2) ($size * 0.455)
        Add-Text $graphics 'pdfinium' ([System.Drawing.FontStyle]::Regular) ($size * 0.068) $size ($size / 2) ($size * 0.70)
    } elseif ($size -ge 28) {
        $stroke = [Math]::Max(2, [Math]::Round($size / 20))
        $inset = [Math]::Round($size * 0.12) + $stroke / 2
        $inner = $size - 2 * $inset - $stroke
        Add-Text $graphics 'Pdf' $bold ($size * 0.30) ($inner * 0.8) ($size / 2) ($size / 2)
    } else {
        Add-Text $graphics 'Pdf' $bold ($size * 0.5) ($size * 0.84) ($size / 2) ($size / 2)
    }

    if ($stroke -gt 0) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $stroke
        $graphics.DrawRectangle($pen, $inset, $inset, $size - 2 * $inset, $size - 2 * $inset)
        $pen.Dispose()
    }

    $gradient.Dispose(); $tile.Dispose(); $graphics.Dispose()
    return $bmp
}

function Get-PngBytes([int]$size) {
    $bmp = New-IconBitmap $size
    $stream = New-Object System.IO.MemoryStream
    $bmp.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $stream.ToArray()
}

# .ico with PNG-compressed entries (supported since Windows Vista), one per size.
function Write-Ico([string]$path, [int[]]$sizes) {
    $images = foreach ($size in $sizes) { , (Get-PngBytes $size) }
    $file = [System.IO.File]::Create($path)
    $writer = New-Object System.IO.BinaryWriter $file
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
        $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
        $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($image in $images) { $writer.Write([byte[]]$image) }
    $writer.Dispose()
}

Write-Ico (Join-Path $assets 'pdfinium.ico') @(16, 20, 24, 32, 40, 48, 64, 128, 256)
if ($PreviewDir) {
    New-Item -ItemType Directory -Force $PreviewDir | Out-Null
    foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
        [System.IO.File]::WriteAllBytes((Join-Path $PreviewDir "icon-$size.png"), (Get-PngBytes $size))
    }
}

foreach ($size in 256, 1024) {
    [System.IO.File]::WriteAllBytes((Join-Path $assets "pdfinium-$size.png"), (Get-PngBytes $size))
}
"wrote icon assets to $((Resolve-Path $assets).Path)"
