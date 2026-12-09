#Requires -Version 5.1
<#
.SYNOPSIS
    Draws the cVa Encoder for Plex icon (dark tile, gradient progress ring, play symbol) and writes EncodeMedia.ico (16, 20, 24, 32, 40, 48, 64, 128, 256 px) plus a 256 px PNG preview.
    Run it again after changing the drawing; Build-Installer.bat uses the .ico for the exe, the shortcuts and the installer.
#>
param([string]$OutDir = $PSScriptRoot)

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-RoundedRect {
    param([float]$X, [float]$Y, [float]$W, [float]$H, [float]$R)
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $R * 2
    $p.AddArc($X, $Y, $d, $d, 180, 90)
    $p.AddArc($X + $W - $d, $Y, $d, $d, 270, 90)
    $p.AddArc($X + $W - $d, $Y + $H - $d, $d, $d, 0, 90)
    $p.AddArc($X, $Y + $H - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# Everything is drawn on a 256 x 256 design grid and scaled, so every size is rendered from vectors (no resampling).
function New-IconBitmap {
    param([int]$Size)
    $bmp = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform($Size / 256.0, $Size / 256.0)
    $small = $Size -le 24

    $C = { param($a, $r, $gr, $b) [System.Drawing.Color]::FromArgb($a, $r, $gr, $b) }
    $P = { param($x, $y) New-Object System.Drawing.PointF($x, $y) }

    # background tile: near-black slate, lighter at the top left
    $tile = New-RoundedRect 8 8 240 240 56
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush((& $P 8 8), (& $P 248 248), (& $C 255 30 35 52), (& $C 255 8 10 16))
    $g.FillPath($bg, $tile)

    # soft violet glow behind the ring
    if (-not $small) {
        $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
        $glowPath.AddEllipse(24, 24, 208, 208)
        $glow = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
        $glow.CenterColor = (& $C 70 124 58 237)
        $glow.SurroundColors = @((& $C 0 124 58 237))
        $g.SetClip($tile)
        $g.FillPath($glow, $glowPath)
        $g.ResetClip()
        # hairline edge so the tile stands out on dark taskbars
        $edge = New-Object System.Drawing.Pen((& $C 40 255 255 255), 3)
        $g.DrawPath($edge, (New-RoundedRect 9.5 9.5 237 237 55))
    }

    # progress ring: faint track plus a 3/4 arc, cyan -> violet -> pink
    $ringW = 15; if ($small) { $ringW = 24 }
    $rx = 52; $rw = 152
    if ($small) { $rx = 46; $rw = 164 }
    $track = New-Object System.Drawing.Pen((& $C 34 255 255 255), $ringW)
    $g.DrawEllipse($track, $rx, $rx, $rw, $rw)
    $arcBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush((& $P 40 40), (& $P 216 216), (& $C 255 34 211 238), (& $C 255 236 72 153))
    $blend = New-Object System.Drawing.Drawing2D.ColorBlend(3)
    $blend.Colors = @((& $C 255 34 211 238), (& $C 255 139 92 246), (& $C 255 236 72 153))
    $blend.Positions = @(0.0, 0.5, 1.0)
    $arcBrush.InterpolationColors = $blend
    $arc = New-Object System.Drawing.Pen($arcBrush, $ringW)
    $arc.StartCap = 'Round'; $arc.EndCap = 'Round'
    $g.DrawArc($arc, $rx, $rx, $rw, $rw, -90, 270)

    # play triangle with rounded corners (fill + a round-joined outline of the same colour)
    $tri = New-Object System.Drawing.Drawing2D.GraphicsPath
    if ($small) { $tri.AddPolygon(@((& $P 108 96), (& $P 108 160), (& $P 162 128))) }
    else        { $tri.AddPolygon(@((& $P 114 102), (& $P 114 154), (& $P 158 128))) }
    $tb = New-Object System.Drawing.Drawing2D.LinearGradientBrush((& $P 100 96), (& $P 166 160), (& $C 255 255 255 255), (& $C 255 199 210 254))
    $g.FillPath($tb, $tri)
    $tp = New-Object System.Drawing.Pen($tb, 12)
    $tp.LineJoin = 'Round'
    $g.DrawPath($tp, $tri)

    $g.Dispose()
    return $bmp
}

# One ICO entry as a 32-bit BMP (DIB): BITMAPINFOHEADER, bottom-up BGRA pixels, empty AND mask.
function Get-DibBytes {
    param([System.Drawing.Bitmap]$Bmp)
    $s = $Bmp.Width
    $ms = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter($ms)
    $w.Write([int32]40); $w.Write([int32]$s); $w.Write([int32]($s * 2)); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int32]0); $w.Write([int32]0); $w.Write([int32]0); $w.Write([int32]0); $w.Write([int32]0); $w.Write([int32]0)
    for ($y = $s - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $s; $x++) {
            $c = $Bmp.GetPixel($x, $y)
            $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A)
        }
    }
    $maskRow = [int]([math]::Ceiling($s / 32.0) * 4)
    $w.Write((New-Object byte[] ($maskRow * $s)))
    $w.Flush()
    return $ms.ToArray()
}

function Get-PngBytes {
    param([System.Drawing.Bitmap]$Bmp)
    $ms = New-Object System.IO.MemoryStream
    $Bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    return $ms.ToArray()
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$images = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    # the 256 px image is stored as PNG (standard since Vista); smaller ones as BMP for the widest compatibility
    if ($s -eq 256) { $bytes = Get-PngBytes $bmp; $bmp.Save((Join-Path $OutDir 'EncodeMedia-256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    else            { $bytes = Get-DibBytes $bmp }
    $bmp.Dispose()
    $images += ,@{ Size = $s; Bytes = $bytes }
}

$icoPath = Join-Path $OutDir 'EncodeMedia.ico'
$fs = [System.IO.File]::Create($icoPath)
$w = New-Object System.IO.BinaryWriter($fs)
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($im in $images) {
    $d = $im.Size; if ($d -ge 256) { $d = 0 }
    $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int32]$im.Bytes.Length); $w.Write([int32]$offset)
    $offset += $im.Bytes.Length
}
foreach ($im in $images) { $w.Write([byte[]]$im.Bytes) }
$w.Close()
Write-Host "Wrote $icoPath"
