# PDFinium icon concepts in the Levinium element style; writes concepts.png next to this script.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function C([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
function P([float]$x, [float]$y) { New-Object System.Drawing.PointF $x, $y }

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

# Draws text centred on (cx, cy) with the glyphs' ink (not the line box) centred.
function Draw-Centered($g, [string]$text, [string]$family, [System.Drawing.FontStyle]$style, [float]$px, [System.Drawing.Color]$color, [float]$cx, [float]$cy) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $fam = New-Object System.Drawing.FontFamily $family
    $path.AddString($text, $fam, [int]$style, $px, (P 0 0), [System.Drawing.StringFormat]::GenericTypographic)
    $b = $path.GetBounds()
    $m = New-Object System.Drawing.Drawing2D.Matrix
    $m.Translate($cx - $b.X - $b.Width / 2, $cy - $b.Y - $b.Height / 2)
    $path.Transform($m)
    $brush = New-Object System.Drawing.SolidBrush $color
    $g.FillPath($brush, $path)
    $brush.Dispose(); $path.Dispose(); $fam.Dispose(); $m.Dispose()
}

function Fill-Tile($g, [float]$s, [string]$top, [string]$bottom) {
    $tile = New-RoundRect 0 0 $s $s ($s * 0.2)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (P 0 0), (P $s $s), (C $top), (C $bottom)
    $g.FillPath($grad, $tile)
    $grad.Dispose(); $tile.Dispose()
}

function New-Pen([float]$s, [float]$k, [string]$hex = '#FFFFFF') {
    $pen = New-Object System.Drawing.Pen (C $hex), ([Math]::Max(1, $s * $k))
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Miter
    return $pen
}

# Page outline with a folded top-right corner, as a closed path.
function New-Page([float]$s, [float]$l, [float]$t, [float]$r, [float]$b, [float]$fold) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddLines([System.Drawing.PointF[]]@((P ($l*$s) ($t*$s)), (P (($r-$fold)*$s) ($t*$s)), (P ($r*$s) (($t+$fold)*$s)), (P ($r*$s) ($b*$s)), (P ($l*$s) ($b*$s))))
    $p.CloseFigure()
    return $p
}

$white = C '#FFFFFF'
$bold = [System.Drawing.FontStyle]::Bold
$regular = [System.Drawing.FontStyle]::Regular

$concepts = [ordered]@{
    # 1. Twin of Levinium Messages: the outline takes the shape of the app's object (a page).
    'A  Page outline, Pf' = {
        param($g, $s)
        Fill-Tile $g $s '#C62F35' '#8E161C'
        $pen = New-Pen $s 0.028
        $page = New-Page $s 0.25 0.17 0.75 0.83 0.13
        $g.DrawPath($pen, $page)
        $g.DrawLines($pen, [System.Drawing.PointF[]]@((P (0.62*$s) (0.17*$s)), (P (0.62*$s) (0.30*$s)), (P (0.75*$s) (0.30*$s))))
        Draw-Centered $g 'Pf' 'Segoe UI' $bold ($s * 0.25) $white ($s * 0.5) ($s * 0.53)
        $pen.Dispose(); $page.Dispose()
    }
    # 2. Periodic-table cell like the avatar: number, symbol, name.
    'B  Element cell' = {
        param($g, $s)
        Fill-Tile $g $s '#C62F35' '#8E161C'
        $pen = New-Pen $s 0.022
        $g.DrawRectangle($pen, ($s*0.17), ($s*0.17), ($s*0.66), ($s*0.66))
        if ($s -ge 48) {
            Draw-Centered $g '32000' 'Segoe UI' $regular ($s * 0.075) $white ($s * 0.31) ($s * 0.25)
            Draw-Centered $g 'pdfinium' 'Segoe UI' $regular ($s * 0.085) $white ($s * 0.5) ($s * 0.72)
            Draw-Centered $g 'Pf' 'Segoe UI' $bold ($s * 0.30) $white ($s * 0.5) ($s * 0.48)
        } else {
            Draw-Centered $g 'Pf' 'Segoe UI' $bold ($s * 0.34) $white ($s * 0.5) ($s * 0.5)
        }
        $pen.Dispose()
    }
    # 3. Three-letter symbol (as unconfirmed elements have), in the page outline.
    'C  Page outline, Pdf' = {
        param($g, $s)
        Fill-Tile $g $s '#C62F35' '#8E161C'
        $pen = New-Pen $s 0.028
        $page = New-Page $s 0.2 0.17 0.8 0.83 0.13
        $g.DrawPath($pen, $page)
        $g.DrawLines($pen, [System.Drawing.PointF[]]@((P (0.67*$s) (0.17*$s)), (P (0.67*$s) (0.30*$s)), (P (0.8*$s) (0.30*$s))))
        Draw-Centered $g 'Pdf' 'Segoe UI' $bold ($s * 0.22) $white ($s * 0.5) ($s * 0.53)
        $pen.Dispose(); $page.Dispose()
    }
    # 4. Page outline with the symbol and a form field line: says "forms".
    'D  Page + field, Pf' = {
        param($g, $s)
        Fill-Tile $g $s '#C62F35' '#8E161C'
        $pen = New-Pen $s 0.028
        $page = New-Page $s 0.25 0.15 0.75 0.85 0.13
        $g.DrawPath($pen, $page)
        $g.DrawLines($pen, [System.Drawing.PointF[]]@((P (0.62*$s) (0.15*$s)), (P (0.62*$s) (0.28*$s)), (P (0.75*$s) (0.28*$s))))
        Draw-Centered $g 'Pf' 'Segoe UI' $bold ($s * 0.22) $white ($s * 0.5) ($s * 0.45)
        $thin = New-Pen $s 0.022
        $g.DrawRectangle($thin, ($s*0.34), ($s*0.62), ($s*0.32), ($s*0.1))
        $thin.Dispose(); $pen.Dispose(); $page.Dispose()
    }
    # 5. Avatar colours (near-black, white frame) with a red folded corner as the PDF cue.
    'E  Avatar style, red corner' = {
        param($g, $s)
        Fill-Tile $g $s '#1E1E1E' '#121212'
        $pen = New-Pen $s 0.024
        $page = New-Page $s 0.2 0.17 0.8 0.83 0.16
        $g.DrawPath($pen, $page)
        $corner = New-Object System.Drawing.SolidBrush (C '#D8393F')
        $g.FillPolygon($corner, [System.Drawing.PointF[]]@((P (0.64*$s) (0.17*$s)), (P (0.8*$s) (0.33*$s)), (P (0.64*$s) (0.33*$s))))
        Draw-Centered $g 'Pf' 'Segoe UI' $bold ($s * 0.27) $white ($s * 0.5) ($s * 0.54)
        $corner.Dispose(); $pen.Dispose(); $page.Dispose()
    }
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$labelW = 230; $cell = 280; $rowH = 290
$W = $labelW + ($sizes | ForEach-Object { [Math]::Max($_, 40) + 24 } | Measure-Object -Sum).Sum
$H = 40 + $concepts.Count * 2 * $rowH / 2 + 20
$sheet = New-Object System.Drawing.Bitmap ([int]$W), ([int]($H + $concepts.Count * 0)), ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$sg = [System.Drawing.Graphics]::FromImage($sheet)
$sg.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAlias
$sg.Clear((C '#FFFFFF'))
$y = 40
$labelFont = New-Object System.Drawing.Font 'Segoe UI', 13
$small = New-Object System.Drawing.Font 'Segoe UI', 9
$x = $labelW
foreach ($sz in $sizes) { $sg.DrawString("${sz}px", $small, (New-Object System.Drawing.SolidBrush (C '#777777')), $x, 12); $x += [Math]::Max($sz, 40) + 24 }
$i = 0
foreach ($name in $concepts.Keys) {
    $bg = if ($i % 2 -eq 0) { '#F3F3F5' } else { '#202024' }
    foreach ($band in 0, 1) {
        $bandBg = if ($band -eq 0) { '#F3F3F5' } else { '#202024' }
        $bandH = 140
        $sg.FillRectangle((New-Object System.Drawing.SolidBrush (C $bandBg)), 0, $y, $W, $bandH)
        $fg = if ($band -eq 0) { '#222222' } else { '#EEEEEE' }
        $sg.DrawString(($(if ($band -eq 0) { $name } else { 'on dark' })), $labelFont, (New-Object System.Drawing.SolidBrush (C $fg)), 14, ($y + 10))
        $x = $labelW
        foreach ($sz in $sizes) {
            $bmp = New-Object System.Drawing.Bitmap $sz, $sz, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $g.Clear([System.Drawing.Color]::Transparent)
            & $concepts[$name] $g $sz
            $g.Dispose()
            $drawn = [Math]::Min($sz, 128)
            $sg.DrawImage($bmp, [int]$x, [int]($y + ($bandH - $drawn) / 2), $drawn, $drawn)
            if ($sz -eq 256) { $bmp.Save((Join-Path $PSScriptRoot ("concept-" + $name.Substring(0,1) + ".png")), [System.Drawing.Imaging.ImageFormat]::Png) }
            $bmp.Dispose()
            $x += [Math]::Max($sz, 40) + 24
        }
        $y += $bandH
    }
    $i++
}
$out = New-Object System.Drawing.Bitmap ([int]$W), ([int]$y)
$og = [System.Drawing.Graphics]::FromImage($out)
$og.DrawImage($sheet, 0, 0)
$og.Dispose()
$out.Save((Join-Path $PSScriptRoot 'concepts.png'), [System.Drawing.Imaging.ImageFormat]::Png)
"ok $W x $y"
