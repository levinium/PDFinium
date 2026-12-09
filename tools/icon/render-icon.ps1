# Renders the PDFinium app icon (a white page with a form field and a ticked box on a red tile)
# and writes
#   src/PDFinium.App/Assets/pdfinium.ico       Windows executable and window icon (16-256 px)
#   src/PDFinium.App/Assets/pdfinium-256.png   window icon on macOS/Linux
#   src/PDFinium.App/Assets/pdfinium-1024.png  master for macOS/Linux packaging
# Run with PowerShell 7 on Windows (uses System.Drawing):
#   pwsh -File tools/icon/render-icon.ps1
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

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bmp)
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.Clear([System.Drawing.Color]::Transparent)
    $red = [System.Drawing.ColorTranslator]::FromHtml('#B4232A')

    # Background: rounded tile with a diagonal red gradient.
    $tile = New-RoundRect 0 0 $size $size ($size * 0.22)
    $top = [System.Drawing.ColorTranslator]::FromHtml('#D8393F')
    $bottom = [System.Drawing.ColorTranslator]::FromHtml('#8A161C')
    $gradient = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $size, $size), $top, $bottom
    $graphics.FillPath($gradient, $tile)

    # The page, with its top-right corner folded.
    $left = 0.24 * $size; $right = 0.76 * $size; $pageTop = 0.15 * $size; $pageBottom = 0.85 * $size
    $fold = 0.15 * $size
    $page = New-Object System.Drawing.Drawing2D.GraphicsPath
    $page.AddLines([System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF $left, $pageTop),
            (New-Object System.Drawing.PointF ($right - $fold), $pageTop),
            (New-Object System.Drawing.PointF $right, ($pageTop + $fold)),
            (New-Object System.Drawing.PointF $right, $pageBottom),
            (New-Object System.Drawing.PointF $left, $pageBottom)))
    $page.CloseFigure()
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $graphics.FillPath($white, $page)
    $foldBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#F2C4C6'))
    $graphics.FillPolygon($foldBrush, [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF ($right - $fold), $pageTop),
            (New-Object System.Drawing.PointF ($right - $fold), ($pageTop + $fold)),
            (New-Object System.Drawing.PointF $right, ($pageTop + $fold))))

    # A text field (outlined box) and a ticked check box below it.
    $stroke = [Math]::Max(1, $size * 0.035)
    $pen = New-Object System.Drawing.Pen $red, $stroke
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $field = New-RoundRect (0.32 * $size) (0.38 * $size) (0.36 * $size) (0.13 * $size) (0.025 * $size)
    $graphics.DrawPath($pen, $field)
    $box = New-RoundRect (0.32 * $size) (0.60 * $size) (0.14 * $size) (0.14 * $size) (0.025 * $size)
    $graphics.DrawPath($pen, $box)
    $graphics.DrawLines($pen, [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF (0.345 * $size), (0.67 * $size)),
            (New-Object System.Drawing.PointF (0.38 * $size), (0.705 * $size)),
            (New-Object System.Drawing.PointF (0.445 * $size), (0.625 * $size))))
    $lineBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#D9D9DD'))
    $graphics.FillRectangle($lineBrush, (0.50 * $size), (0.655 * $size), (0.18 * $size), (0.035 * $size))

    $lineBrush.Dispose(); $box.Dispose(); $field.Dispose(); $pen.Dispose(); $foldBrush.Dispose()
    $white.Dispose(); $page.Dispose(); $gradient.Dispose(); $tile.Dispose(); $graphics.Dispose()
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
foreach ($size in 256, 1024) {
    [System.IO.File]::WriteAllBytes((Join-Path $assets "pdfinium-$size.png"), (Get-PngBytes $size))
}
"wrote icon assets to $((Resolve-Path $assets).Path)"
