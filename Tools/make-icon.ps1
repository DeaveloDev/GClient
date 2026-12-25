# Generates Assets/gclient.ico - a glowing glass orb snapped into six
# slash-cut glass shards, each coloured from one of GClient's six themes.
Add-Type -AssemblyName System.Drawing

$outDir = Join-Path $PSScriptRoot '..\Assets'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$outFile = Join-Path $outDir 'gclient.ico'

# Read top-left -> bottom-right. Neighbouring shards are deliberately from
# different ends of the palette so every "/" cut stays readable at 16 px.
$themes = @(
    [pscustomobject]@{ Name = 'Ember';    A = '#FFB35C'; Mid = '#FF9A6B'; B = '#FF6F91' },
    [pscustomobject]@{ Name = 'Frost';    A = '#6FE3FF'; Mid = '#8FBEFF'; B = '#9D8CFF' },
    [pscustomobject]@{ Name = 'Rose';     A = '#FF8FC7'; Mid = '#FF9FB6'; B = '#C08CFF' },
    [pscustomobject]@{ Name = 'Mint';     A = '#5AF0C0'; Mid = '#63E8D8'; B = '#45D6FF' },
    [pscustomobject]@{ Name = 'Graphite'; A = '#D7E2F2'; Mid = '#AFBED4'; B = '#8C9CB4' },
    [pscustomobject]@{ Name = 'Ocean';    A = '#4FD1FF'; Mid = '#4FA9FF'; B = '#5C7CFF' }
)

function Col([string]$hex, [int]$alpha = 255) {
    $c = [System.Drawing.ColorTranslator]::FromHtml($hex)
    return [System.Drawing.Color]::FromArgb($alpha, $c.R, $c.G, $c.B)
}

function Make-Blend([single[]]$positions, [single[]]$factors) {
    $b = New-Object System.Drawing.Drawing2D.Blend
    $b.Positions = $positions
    $b.Factors = $factors
    return $b
}

function New-Orb([int]$size) {
    # Draw large and downsample so the clipped shard edges and 45-degree cuts
    # stay smooth at every icon size.
    $ss = if ($size -le 48) { 8 } else { 4 }
    $px = $size * $ss
    $pxF = [single]$px

    $master = New-Object System.Drawing.Bitmap($px, $px, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($master)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $radius = [single]0.405
    $orbRect = New-Object System.Drawing.RectangleF(
        ([single]((0.5 - $radius) * $pxF)), ([single]((0.5 - $radius) * $pxF)),
        ([single](2.0 * $radius * $pxF)), ([single](2.0 * $radius * $pxF)))

    $circle = New-Object System.Drawing.Drawing2D.GraphicsPath
    $circle.AddEllipse($orbRect)

    # ---- Soft pale halo, drawn only outside the orb so the slash gaps
    #      remain genuinely cut through to the background. ----
    $outside = New-Object System.Drawing.Region((New-Object System.Drawing.Rectangle(0, 0, $px, $px)))
    $orbRegion = New-Object System.Drawing.Region($circle)
    $outside.Exclude($orbRegion)
    $g.SetClip($outside, [System.Drawing.Drawing2D.CombineMode]::Replace)

    $haloR = [single]0.497
    $haloRect = New-Object System.Drawing.RectangleF(
        ([single]((0.5 - $haloR) * $pxF)), ([single]((0.5 - $haloR) * $pxF)),
        ([single](2.0 * $haloR * $pxF)), ([single](2.0 * $haloR * $pxF)))
    $haloPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $haloPath.AddEllipse($haloRect)
    $halo = New-Object System.Drawing.Drawing2D.PathGradientBrush($haloPath)
    $halo.CenterPoint = New-Object System.Drawing.PointF(([single](0.5 * $pxF)), ([single](0.5 * $pxF)))
    $halo.CenterColor = [System.Drawing.Color]::FromArgb(150, 198, 232, 255)
    $halo.SurroundColors = [System.Drawing.Color[]]@([System.Drawing.Color]::FromArgb(0, 198, 232, 255))
    $halo.Blend = Make-Blend ([single[]]@(0.0, 0.07, 0.185, 1.0)) ([single[]]@(0.0, 0.40, 0.90, 1.0))
    $g.FillEllipse($halo, $haloRect)
    $halo.Dispose(); $haloPath.Dispose(); $outside.Dispose(); $orbRegion.Dispose()
    $g.ResetClip()

    # ---- Shared lighting geometry ----
    $n = [single][Math]::Sqrt(0.5)          # normal to a "/" slash
    $dx = [single]$n; $dy = [single](-$n)   # along a "/" slash
    $sliceWidth = [single]((2.0 * $radius) / 6.0)
    # Slightly wider cuts on small icons keep all six parts legible.
    $gap = if ($size -le 24) { [single]0.046 } elseif ($size -le 32) { [single]0.042 } else { [single]0.036 }

    $sheenRect = New-Object System.Drawing.RectangleF(
        ([single](0.06 * $pxF)), ([single](0.06 * $pxF)),
        ([single](0.60 * $pxF)), ([single](0.50 * $pxF)))
    $sheenPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $sheenPath.AddEllipse($sheenRect)

    $glintRect = New-Object System.Drawing.RectangleF(
        ([single](0.265 * $pxF)), ([single](0.205 * $pxF)),
        ([single](0.185 * $pxF)), ([single](0.125 * $pxF)))
    $glintPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glintPath.AddEllipse($glintRect)

    $rimW = [single]([Math]::Max(1.0, $size * 0.012) * $ss)
    $bevelW = [single]([Math]::Max(1.0, $size * 0.0032) * $ss)
    $big = [single]1.5

    for ($i = 0; $i -lt 6; $i++) {
        $tLo = [single](-$radius + $i * $sliceWidth + $gap / 2.0)
        $tHi = [single](-$radius + ($i + 1) * $sliceWidth - $gap / 2.0)

        $loX = [single](0.5 + $tLo * $n); $loY = [single](0.5 + $tLo * $n)
        $hiX = [single](0.5 + $tHi * $n); $hiY = [single](0.5 + $tHi * $n)

        # A long strip around the slice; the circle clip trims it to a shard.
        $slab = New-Object System.Drawing.Drawing2D.GraphicsPath
        $slab.AddPolygon([System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF(([single](($loX + $big * $dx) * $pxF)), ([single](($loY + $big * $dy) * $pxF)))),
            (New-Object System.Drawing.PointF(([single](($loX - $big * $dx) * $pxF)), ([single](($loY - $big * $dy) * $pxF)))),
            (New-Object System.Drawing.PointF(([single](($hiX - $big * $dx) * $pxF)), ([single](($hiY - $big * $dy) * $pxF)))),
            (New-Object System.Drawing.PointF(([single](($hiX + $big * $dx) * $pxF)), ([single](($hiY + $big * $dy) * $pxF))))
        ))

        $g.SetClip($circle, [System.Drawing.Drawing2D.CombineMode]::Replace)
        $g.SetClip($slab, [System.Drawing.Drawing2D.CombineMode]::Intersect)

        $theme = $themes[$i]

        # 1. Theme glass gradient (A -> Mid -> B across the orb).
        $body = New-Object System.Drawing.Drawing2D.LinearGradientBrush($orbRect, (Col $theme.A), (Col $theme.B), [single]45.0)
        $cb = New-Object System.Drawing.Drawing2D.ColorBlend
        $cb.Colors = [System.Drawing.Color[]]@((Col $theme.A), (Col $theme.Mid), (Col $theme.B))
        $cb.Positions = [single[]]@(0.0, 0.55, 1.0)
        $body.InterpolationColors = $cb
        $g.FillRectangle($body, 0, 0, $px, $px)
        $body.Dispose()

        # 2. Soft white sheen from the upper-left.
        $sheen = New-Object System.Drawing.Drawing2D.PathGradientBrush($sheenPath)
        $sheen.CenterPoint = New-Object System.Drawing.PointF(([single](0.37 * $pxF)), ([single](0.31 * $pxF)))
        $sheen.CenterColor = [System.Drawing.Color]::FromArgb(150, 255, 255, 255)
        $sheen.SurroundColors = [System.Drawing.Color[]]@([System.Drawing.Color]::FromArgb(0, 255, 255, 255))
        $sheen.Blend = Make-Blend ([single[]]@(0.0, 0.24, 0.62, 1.0)) ([single[]]@(0.0, 0.16, 0.58, 1.0))
        $g.FillEllipse($sheen, $sheenRect)
        $sheen.Dispose()

        # 3. Spherical falloff: clear at the top-left, deep glass shade at the
        #    bottom-right.
        $shade = New-Object System.Drawing.Drawing2D.LinearGradientBrush($orbRect, [System.Drawing.Color]::FromArgb(0, 5, 10, 26), [System.Drawing.Color]::FromArgb(92, 5, 10, 26), [single]45.0)
        $scb = New-Object System.Drawing.Drawing2D.ColorBlend
        $scb.Colors = [System.Drawing.Color[]]@(
            [System.Drawing.Color]::FromArgb(0, 5, 10, 26),
            [System.Drawing.Color]::FromArgb(0, 5, 10, 26),
            [System.Drawing.Color]::FromArgb(92, 5, 10, 26))
        $scb.Positions = [single[]]@(0.0, 0.40, 1.0)
        $shade.InterpolationColors = $scb
        $g.FillRectangle($shade, 0, 0, $px, $px)
        $shade.Dispose()

        # 4. Crisp specular glint.
        $glint = New-Object System.Drawing.Drawing2D.PathGradientBrush($glintPath)
        $glint.CenterPoint = New-Object System.Drawing.PointF(([single](0.3575 * $pxF)), ([single](0.2675 * $pxF)))
        $glint.CenterColor = [System.Drawing.Color]::FromArgb(205, 255, 255, 255)
        $glint.SurroundColors = [System.Drawing.Color[]]@([System.Drawing.Color]::FromArgb(0, 255, 255, 255))
        $glint.Blend = Make-Blend ([single[]]@(0.0, 0.52, 1.0)) ([single[]]@(0.0, 0.42, 1.0))
        $g.FillEllipse($glint, $glintRect)
        $glint.Dispose()

        # 5. Light-catching bevels along both sides of each slash cut.
        if ($size -ge 48) {
            $loPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(118, 255, 255, 255), $bevelW)
            $hiPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(56, 255, 255, 255), $bevelW)
            $g.DrawLine($loPen,
                ([single](($loX - $big * $dx) * $pxF)), ([single](($loY - $big * $dy) * $pxF)),
                ([single](($loX + $big * $dx) * $pxF)), ([single](($loY + $big * $dy) * $pxF)))
            $g.DrawLine($hiPen,
                ([single](($hiX - $big * $dx) * $pxF)), ([single](($hiY - $big * $dy) * $pxF)),
                ([single](($hiX + $big * $dx) * $pxF)), ([single](($hiY + $big * $dy) * $pxF)))
            $loPen.Dispose(); $hiPen.Dispose()
        }

        # 6. Glass rim, per shard, so the cuts also break the outline.
        $rimPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(185, 240, 249, 255), $rimW)
        $g.DrawEllipse($rimPen, ([single]($rimW / 2.0)), ([single]($rimW / 2.0)), ([single]($pxF - $rimW)), ([single]($pxF - $rimW)))
        $rimPen.Dispose()

        $g.ResetClip()
        $slab.Dispose()
    }

    $sheenPath.Dispose(); $glintPath.Dispose(); $circle.Dispose()

    # Downsample to the target frame.
    $outBmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $og = [System.Drawing.Graphics]::FromImage($outBmp)
    $og.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
    $og.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $og.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $og.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $og.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $attr = New-Object System.Drawing.Imaging.ImageAttributes
    $attr.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
    $dst = New-Object System.Drawing.Rectangle(0, 0, $size, $size)
    $og.DrawImage($master, $dst, 0, 0, $px, $px, [System.Drawing.GraphicsUnit]::Pixel, $attr)
    $og.Dispose(); $attr.Dispose(); $g.Dispose(); $master.Dispose()
    return $outBmp
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$entries = @()

foreach ($s in $sizes) {
    $bmp = New-Orb $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $entries += [pscustomobject]@{ Size = $s; Bytes = $ms.ToArray() }
    $ms.Dispose(); $bmp.Dispose()
}

$fs = [System.IO.File]::Create($outFile)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0)                 # reserved
$bw.Write([UInt16]1)                 # type = icon
$bw.Write([UInt16]$entries.Count)    # count

$offset = 6 + (16 * $entries.Count)
foreach ($e in $entries) {
    $dim = if ($e.Size -ge 256) { 0 } else { $e.Size }
    $bw.Write([Byte]$dim)            # width
    $bw.Write([Byte]$dim)            # height
    $bw.Write([Byte]0)               # palette
    $bw.Write([Byte]0)               # reserved
    $bw.Write([UInt16]1)             # planes
    $bw.Write([UInt16]32)            # bpp
    $bw.Write([UInt32]$e.Bytes.Length)
    $bw.Write([UInt32]$offset)
    $offset += $e.Bytes.Length
}
foreach ($e in $entries) { $bw.Write($e.Bytes) }
$bw.Flush(); $bw.Close(); $fs.Close()

Write-Output "wrote $outFile ($((Get-Item $outFile).Length) bytes, $($entries.Count) sizes)"

