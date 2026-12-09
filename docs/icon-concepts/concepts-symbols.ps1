# PDFinium icon concepts without text: the Levinium element frame on the red tile, with a
# symbol inside instead of letters. Writes pdfinium-icon-concepts-symbols.png next to this script.
#   pwsh -File docs/icon-concepts/concepts-symbols.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function C([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
function P([double]$x, [double]$y) { New-Object System.Drawing.PointF ([float]$x), ([float]$y) }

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

function New-Pen([double]$width) {
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([float][Math]::Max(1, $width))
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    return $pen
}

# The shared tile and frame, as in tools/icon/render-icon.ps1.
function Draw-Base($g, [int]$s) {
    $tile = New-RoundRect 0 0 $s $s ($s * 0.2)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (P 0 0), (P $s $s), (C '#C62F35'), (C '#8E161C')
    $g.FillPath($grad, $tile)
    $grad.Dispose(); $tile.Dispose()
    if ($s -ge 96) { $stroke = $s * 0.022; $inset = $s * 0.17 }
    else {
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
        $stroke = [Math]::Max(1, [Math]::Round($s * 0.03)); $inset = [Math]::Round($s * 0.17) + $stroke / 2
    }
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([float]$stroke)
    $g.DrawRectangle($pen, [float]$inset, [float]$inset, [float]($s - 2 * $inset), [float]($s - 2 * $inset))
    $pen.Dispose()
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Default
}

$white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)

$concepts = [ordered]@{
    # A white page with a folded corner: "a document".
    'A  Page' = {
        param($g, $s)
        $l = 0.36 * $s; $r = 0.64 * $s; $t = 0.29 * $s; $b = 0.71 * $s; $f = 0.09 * $s
        $page = New-Object System.Drawing.Drawing2D.GraphicsPath
        $page.AddLines([System.Drawing.PointF[]]@((P $l $t), (P ($r - $f) $t), (P $r ($t + $f)), (P $r $b), (P $l $b)))
        $page.CloseFigure()
        $g.FillPath($white, $page)
        $fold = New-Object System.Drawing.SolidBrush (C '#E9A9AC')
        $g.FillPolygon($fold, [System.Drawing.PointF[]]@((P ($r - $f) $t), (P ($r - $f) ($t + $f)), (P $r ($t + $f))))
        $fold.Dispose(); $page.Dispose()
    }
    # A form in miniature: a text field, then a ticked box beside a line.
    'B  Form' = {
        param($g, $s)
        $pen = New-Pen ($s * 0.03)
        $g.DrawRectangle($pen, [float](0.30 * $s), [float](0.31 * $s), [float](0.40 * $s), [float](0.13 * $s))
        $g.DrawRectangle($pen, [float](0.30 * $s), [float](0.55 * $s), [float](0.14 * $s), [float](0.14 * $s))
        $g.DrawLines($pen, [System.Drawing.PointF[]]@((P (0.325 * $s) (0.62 * $s)), (P (0.36 * $s) (0.655 * $s)), (P (0.415 * $s) (0.585 * $s))))
        $g.DrawLine($pen, (P (0.51 * $s) (0.62 * $s)), (P (0.70 * $s) (0.62 * $s)))
        $pen.Dispose()
    }
    # The frame becomes a check box: one bold tick.
    'C  Tick' = {
        param($g, $s)
        $pen = New-Pen ($s * 0.075)
        $g.DrawLines($pen, [System.Drawing.PointF[]]@((P (0.32 * $s) (0.52 * $s)), (P (0.45 * $s) (0.65 * $s)), (P (0.69 * $s) (0.36 * $s))))
        $pen.Dispose()
    }
    # The element theme taken literally: three electron orbits around a page as the nucleus.
    'D  Atom' = {
        param($g, $s)
        $pen = New-Pen ($s * 0.022)
        $cx = 0.5 * $s; $cy = 0.5 * $s
        foreach ($angle in 0, 60, 120) {
            $state = $g.Save()
            $g.TranslateTransform([float]$cx, [float]$cy)
            $g.RotateTransform([float]$angle)
            $g.DrawEllipse($pen, [float](-0.27 * $s), [float](-0.1 * $s), [float](0.54 * $s), [float](0.2 * $s))
            $g.Restore($state)
        }
        $g.FillRectangle($white, [float]($cx - 0.055 * $s), [float]($cy - 0.07 * $s), [float](0.11 * $s), [float](0.14 * $s))
        $pen.Dispose()
    }
    # A text field with a typing cursor: "fill it in".
    'E  Field + cursor' = {
        param($g, $s)
        $pen = New-Pen ($s * 0.032)
        $g.DrawRectangle($pen, [float](0.27 * $s), [float](0.40 * $s), [float](0.46 * $s), [float](0.20 * $s))
        $g.DrawLine($pen, (P (0.42 * $s) (0.33 * $s)), (P (0.42 * $s) (0.67 * $s)))
        $g.DrawLine($pen, (P (0.38 * $s) (0.33 * $s)), (P (0.46 * $s) (0.33 * $s)))
        $g.DrawLine($pen, (P (0.38 * $s) (0.67 * $s)), (P (0.46 * $s) (0.67 * $s)))
        $pen.Dispose()
    }
    # A pen nib signing on a line: "sign it".
    'F  Pen nib' = {
        param($g, $s)
        $state = $g.Save()
        $g.TranslateTransform([float](0.5 * $s), [float](0.47 * $s))
        $g.RotateTransform(45)
        $nib = New-Object System.Drawing.Drawing2D.GraphicsPath
        $nib.AddLines([System.Drawing.PointF[]]@((P 0 (-0.2 * $s)), (P (0.085 * $s) (-0.06 * $s)), (P (0.05 * $s) (0.12 * $s)), (P (-0.05 * $s) (0.12 * $s)), (P (-0.085 * $s) (-0.06 * $s))))
        $nib.CloseFigure()
        $g.FillPath($white, $nib)
        $red = New-Object System.Drawing.SolidBrush (C '#A9222A')
        $g.FillEllipse($red, [float](-0.02 * $s), [float](-0.06 * $s), [float](0.04 * $s), [float](0.04 * $s))
        $g.FillRectangle($red, [float](-0.006 * $s), [float](-0.2 * $s), [float](0.012 * $s), [float](0.15 * $s))
        $g.Restore($state)
        $pen = New-Pen ($s * 0.025)
        $g.DrawLine($pen, (P (0.28 * $s) (0.71 * $s)), (P (0.72 * $s) (0.71 * $s)))
        $red.Dispose(); $nib.Dispose(); $pen.Dispose()
    }
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$labelW = 190; $bandH = 150
$W = $labelW + ($sizes | ForEach-Object { [Math]::Min($_, 128) + 26 } | Measure-Object -Sum).Sum
$H = 30 + $concepts.Count * 2 * $bandH
$sheet = New-Object System.Drawing.Bitmap ([int]$W), ([int]$H)
$sg = [System.Drawing.Graphics]::FromImage($sheet)
$sg.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAlias
$sg.Clear((C '#FFFFFF'))
$labelFont = New-Object System.Drawing.Font 'Segoe UI', 12
$small = New-Object System.Drawing.Font 'Segoe UI', 9
$x = $labelW
foreach ($sz in $sizes) {
    $sg.DrawString($(if ($sz -eq 256) { '256px (shown at 128)' } else { "${sz}px" }), $small, (New-Object System.Drawing.SolidBrush (C '#777777')), $x, 8)
    $x += [Math]::Min($sz, 128) + 26
}
$y = 30
foreach ($name in $concepts.Keys) {
    foreach ($band in 0, 1) {
        $bg = if ($band -eq 0) { '#F3F3F5' } else { '#202024' }
        $fg = if ($band -eq 0) { '#222222' } else { '#DDDDDD' }
        $sg.FillRectangle((New-Object System.Drawing.SolidBrush (C $bg)), 0, $y, $W, $bandH)
        $sg.DrawString($(if ($band -eq 0) { $name } else { 'on dark' }), $labelFont, (New-Object System.Drawing.SolidBrush (C $fg)), 12, ($y + 10))
        $x = $labelW
        foreach ($sz in $sizes) {
            $bmp = New-Object System.Drawing.Bitmap $sz, $sz, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $g.Clear([System.Drawing.Color]::Transparent)
            Draw-Base $g $sz
            & $concepts[$name] $g $sz
            $g.Dispose()
            $drawn = [Math]::Min($sz, 128)
            $sg.DrawImage($bmp, [int]$x, [int]($y + ($bandH - $drawn) / 2), $drawn, $drawn)
            $bmp.Dispose()
            $x += $drawn + 26
        }
        $y += $bandH
    }
}
$sheet.Save((Join-Path $PSScriptRoot 'pdfinium-icon-concepts-symbols.png'), [System.Drawing.Imaging.ImageFormat]::Png)
'ok'
