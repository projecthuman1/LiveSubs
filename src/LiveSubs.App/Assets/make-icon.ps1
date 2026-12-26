# Draws LiveSubs.ico: a speech bubble with two subtitle lines, the lower one brighter (the translation).
# Run once by hand after changing the drawing. Usage: powershell -File make-icon.ps1 [-Preview folder]
param([string]$Preview)
Add-Type -AssemblyName System.Drawing

function New-RoundPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min(2 * $r, [Math]::Min($w, $h))
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return , $p
}

function New-Frame([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($size / 256.0, $size / 256.0)

    # Bubble with a tail at the lower left. Small sizes use the whole square so the lines stay readable.
    $small = $size -le 24
    $top = if ($small) { 8 } else { 20 }
    $height = if ($small) { 200 } else { 180 }
    $rect = New-Object System.Drawing.RectangleF 0, 0, 256, 256
    $fill = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 66, 133, 255)), ([System.Drawing.Color]::FromArgb(255, 98, 60, 226)), 55.0
    $bubble = New-RoundPath 8 $top 240 $height 52
    $tail = New-Object System.Drawing.Drawing2D.GraphicsPath
    $bottom = $top + $height
    $tail.AddPolygon([System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF 52, ($bottom - 30)),
        (New-Object System.Drawing.PointF 52, 250),
        (New-Object System.Drawing.PointF 124, ($bottom - 6))))
    $g.FillPath($fill, $tail)
    $g.FillPath($fill, $bubble)

    $dim = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(165, 255, 255, 255))
    $bright = [System.Drawing.Brushes]::White
    if ($small) {
        $g.FillPath($dim, (New-RoundPath 56 60 112 30 15))
        $g.FillPath($bright, (New-RoundPath 40 118 176 40 20))
    } else {
        $g.FillPath($dim, (New-RoundPath 68 70 120 22 11))
        $g.FillPath($bright, (New-RoundPath 46 114 164 32 16))
    }
    $g.Dispose()
    return $bmp
}

# 256 px is stored as PNG, the rest as plain 32-bit bitmaps, which every part of Windows can read.
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = foreach ($s in $sizes) {
    $bmp = New-Frame $s
    if ($Preview) { $bmp.Save((Join-Path $Preview "icon-$s.png"), [System.Drawing.Imaging.ImageFormat]::Png) }
    $m = New-Object System.IO.MemoryStream
    if ($s -eq 256) { $bmp.Save($m, [System.Drawing.Imaging.ImageFormat]::Png) }
    else {
        $w = New-Object System.IO.BinaryWriter $m
        $w.Write([int]40); $w.Write([int]$s); $w.Write([int](2 * $s)); $w.Write([int16]1); $w.Write([int16]32)
        0..5 | ForEach-Object { $w.Write([int]0) }
        for ($y = $s - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $s; $x++) { $w.Write($bmp.GetPixel($x, $y).ToArgb()) } }
        # The old 1-bit mask must be there but is ignored for 32-bit images.
        $w.Write((New-Object byte[] ([int]([Math]::Ceiling($s / 32.0) * 4) * $s)))
    }
    , $m.ToArray()
}
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $b = [byte]($sizes[$i] % 256)
    $w.Write($b); $w.Write($b); $w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]$images[$i].Length); $w.Write([int]$offset)
    $offset += $images[$i].Length
}
foreach ($d in $images) { $w.Write([byte[]]$d) }
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'LiveSubs.ico'), $out.ToArray())
