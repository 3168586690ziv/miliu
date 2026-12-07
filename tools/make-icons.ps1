# make-icons.ps1 — generate Rip icon candidates (4 concepts x 7 sizes)
# Usage: powershell -File make-icons.ps1 [outDir]
# Vector-drawn with System.Drawing then downscaled with HighQualityBicubic; no PIL needed.
Add-Type -AssemblyName System.Drawing

$dir = $args[0]
if (-not $dir) { $dir = 'D:\Projects\miliu-windows\build\icons' }
New-Item -ItemType Directory -Force -Path $dir | Out-Null

function New-RoundedRectPath([int]$w, [int]$h, [int]$r, [int]$off = 0) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($off, $off, $d, $d, 180, 90)
    $p.AddArc($off + $w - $d, $off, $d, $d, 270, 90)
    $p.AddArc($off + $w - $d, $off + $h - $d, $d, $d, 0, 90)
    $p.AddArc($off, $off + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-Poly([float[]]$coords) {
    $pts = New-Object 'System.Collections.Generic.List[System.Drawing.PointF]'
    for ($i = 0; $i -lt $coords.Count; $i += 2) {
        $pts.Add((New-Object System.Drawing.PointF($coords[$i], $coords[$i + 1])))
    }
    return $pts.ToArray()
}

function Save-Icon([string]$name, [scriptblock]$draw, [string]$bg, [string]$border = '', [int]$borderW = 0) {
    $S = 512
    $bmp = New-Object System.Drawing.Bitmap($S, $S)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    $path = New-RoundedRectPath $S $S 112
    $brush = New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml($bg))
    $g.FillPath($brush, $path)
    $brush.Dispose()
    if ($border -ne '' -and $borderW -gt 0) {
        $half = [int]($borderW / 2)
        $bpath = New-RoundedRectPath ($S - $borderW) ($S - $borderW) (112 - $half) $half
        $bpen = New-Object System.Drawing.Pen([System.Drawing.ColorTranslator]::FromHtml($border), $borderW)
        $g.DrawPath($bpen, $bpath)
        $bpen.Dispose()
        $bpath.Dispose()
    }
    & $draw $g $S
    $g.Dispose()

    foreach ($sz in 512, 256, 128, 64, 48, 32, 16) {
        $small = New-Object System.Drawing.Bitmap($sz, $sz)
        $g2 = [System.Drawing.Graphics]::FromImage($small)
        $g2.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g2.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g2.Clear([System.Drawing.Color]::Transparent)
        $g2.DrawImage($bmp, 0, 0, $sz, $sz)
        $g2.Dispose()
        $small.Save((Join-Path $dir ($name + '-' + $sz + '.png')), [System.Drawing.Imaging.ImageFormat]::Png)
        $small.Dispose()
    }
    $bmp.Dispose()
    Write-Output ('wrote ' + $name)
}

# E: download arrow dropping into water ripples (download + Rip)
$drawArrowRipple = {
    param($g, $S)
    $w = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $g.FillRectangle($w, 234, 88, 44, 170)
    $g.FillPolygon($w, (New-Poly @(176, 248, 336, 248, 256, 342)))
    $w.Dispose()
    $p1 = New-Object System.Drawing.Pen([System.Drawing.Color]::White, 18)
    $g.DrawEllipse($p1, 91, 354, 330, 100)
    $p2 = New-Object System.Drawing.Pen([System.Drawing.Color]::White, 14)
    $g.DrawEllipse($p2, 171, 380, 170, 48)
    $p1.Dispose()
    $p2.Dispose()
}

# F: classic download (arrow + tray bar)
$drawClassic = {
    param($g, $S)
    $w = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $g.FillRectangle($w, 226, 84, 60, 176)
    $g.FillPolygon($w, (New-Poly @(152, 248, 360, 248, 256, 358)))
    $g.FillRectangle($w, 136, 398, 240, 40)
    $w.Dispose()
}

# G: video download (play triangle + down arrow)
$drawVideoDl = {
    param($g, $S)
    $w = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $g.FillPolygon($w, (New-Poly @(196, 100, 196, 310, 372, 205)))
    $g.FillRectangle($w, 236, 334, 40, 80)
    $g.FillPolygon($w, (New-Poly @(194, 404, 318, 404, 256, 470)))
    $w.Dispose()
}

# H: probe and capture (magnifier with a play triangle in the lens)
$drawProbe = {
    param($g, $S)
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, 26)
    $g.DrawEllipse($pen, 96, 96, 264, 264)
    $pen2 = New-Object System.Drawing.Pen([System.Drawing.Color]::White, 32)
    $pen2.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen2.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawLine($pen2, 328, 328, 414, 414)
    $pen.Dispose()
    $pen2.Dispose()
    $w = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $g.FillPolygon($w, (New-Poly @(190, 172, 190, 284, 288, 228)))
    $w.Dispose()
}

# G in black glyph (for the white-background variants the owner asked for)
$drawVideoDlBlack = {
    param($g, $S)
    $w = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(26, 26, 26))
    $g.FillPolygon($w, (New-Poly @(196, 100, 196, 310, 372, 205)))
    $g.FillRectangle($w, 236, 334, 40, 80)
    $g.FillPolygon($w, (New-Poly @(194, 404, 318, 404, 256, 470)))
    $w.Dispose()
}

Save-Icon 'concept-e' $drawArrowRipple '#1A1A1A'
Save-Icon 'concept-f' $drawClassic '#1A1A1A'
Save-Icon 'concept-g' $drawVideoDl '#1A1A1A'
Save-Icon 'concept-h' $drawProbe '#1A1A1A'
Save-Icon 'concept-g2' $drawVideoDlBlack '#FFFFFF'
Save-Icon 'concept-g3' $drawVideoDlBlack '#FFFFFF' '#D5D9DE' 8
