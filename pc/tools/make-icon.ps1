# Draws the app icon (ink tile, subtitle bubble, blade slash) at every size Windows uses and packs them into
# Assets\app.ico. Run from the project folder: powershell -File tools\make-icon.ps1
param([string]$OutDir = (Join-Path $PSScriptRoot '..\Assets'))

Add-Type -AssemblyName System.Drawing
$sizes = 16, 24, 32, 48, 64, 256
New-Item -ItemType Directory -Force $OutDir | Out-Null

function New-RoundedRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = $r * 2
  $p.AddArc($x, $y, $d, $d, 180, 90)
  $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
  $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
  $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
  $p.CloseFigure()
  return $p
}

function Draw-Icon([int]$size) {
  $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'
  $g.Clear([System.Drawing.Color]::Transparent)
  $s = $size / 256.0

  # Ink tile with a deep red bloom low left
  $tile = New-RoundedRect (6 * $s) (6 * $s) (244 * $s) (244 * $s) (52 * $s)
  $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.PointF]::new(0, 0)), ([System.Drawing.PointF]::new($size, $size)), ([System.Drawing.Color]::FromArgb(255, 26, 18, 20)), ([System.Drawing.Color]::FromArgb(255, 8, 7, 6))
  $g.FillPath($bg, $tile)
  $bloom = New-Object System.Drawing.Drawing2D.PathGradientBrush $tile
  $bloom.CenterPoint = [System.Drawing.PointF]::new(40 * $s, 220 * $s)
  $bloom.CenterColor = [System.Drawing.Color]::FromArgb(110, 164, 22, 26)
  $bloom.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 164, 22, 26))
  $g.FillPath($bloom, $tile)
  if ($size -ge 32) {
    $edge = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(150, 201, 162, 75)), ([Math]::Max(1, 5 * $s))
    $g.DrawPath($edge, $tile)
  }

  # Subtitle bubble with its tail drawn as one shape
  $bubble = New-Object System.Drawing.Drawing2D.GraphicsPath
  $x0 = 40 * $s; $y0 = 50 * $s; $x1 = 216 * $s; $y1 = 168 * $s; $r = 26 * $s
  $bubble.AddArc($x0, $y0, 2 * $r, 2 * $r, 180, 90)
  $bubble.AddArc($x1 - 2 * $r, $y0, 2 * $r, 2 * $r, 270, 90)
  $bubble.AddArc($x1 - 2 * $r, $y1 - 2 * $r, 2 * $r, 2 * $r, 0, 90)
  $bubble.AddLine(112 * $s, $y1, 104 * $s, $y1)
  $bubble.AddLine(104 * $s, $y1, 64 * $s, 208 * $s)
  $bubble.AddLine(64 * $s, 208 * $s, 74 * $s, $y1)
  $bubble.AddArc($x0, $y1 - 2 * $r, 2 * $r, 2 * $r, 90, 90)
  $bubble.CloseFigure()
  $ivory = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 243, 233, 210))
  $glass = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(55, 243, 233, 210))
  $g.FillPath($glass, $bubble)
  $outline = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 243, 233, 210)), ([Math]::Max(1.2, 9 * $s))
  $outline.LineJoin = 'Round'
  $g.DrawPath($outline, $bubble)

  # Two subtitle lines
  $g.FillPath($ivory, (New-RoundedRect (66 * $s) (88 * $s) (124 * $s) (18 * $s) (9 * $s)))
  $g.FillPath($ivory, (New-RoundedRect (66 * $s) (120 * $s) (84 * $s) (18 * $s) (9 * $s)))

  # Blade slash: a crescent sword trail, thin at both ends, bowing up across the bubble
  $slash = New-Object System.Drawing.Drawing2D.GraphicsPath
  $a = [System.Drawing.PointF]::new(22 * $s, 214 * $s)
  $b = [System.Drawing.PointF]::new(236 * $s, 30 * $s)
  $slash.AddBezier($a, [System.Drawing.PointF]::new(70 * $s, 120 * $s), [System.Drawing.PointF]::new(150 * $s, 60 * $s), $b)
  $slash.AddBezier($b, [System.Drawing.PointF]::new(160 * $s, 76 * $s), [System.Drawing.PointF]::new(82 * $s, 134 * $s), $a)
  $slash.CloseFigure()
  $blade = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.PointF]::new(30 * $s, 230 * $s)), ([System.Drawing.PointF]::new(230 * $s, 26 * $s)), ([System.Drawing.Color]::FromArgb(255, 155, 17, 30)), ([System.Drawing.Color]::FromArgb(255, 233, 196, 106))
  $blend = New-Object System.Drawing.Drawing2D.ColorBlend 3
  $blend.Colors = @([System.Drawing.Color]::FromArgb(255, 155, 17, 30), [System.Drawing.Color]::FromArgb(255, 230, 57, 70), [System.Drawing.Color]::FromArgb(255, 233, 196, 106))
  $blend.Positions = @(0.0, 0.55, 1.0)
  $blade.InterpolationColors = $blend
  if ($size -ge 32) {
    $shadow = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(140, 0, 0, 0))
    $m = New-Object System.Drawing.Drawing2D.Matrix
    $m.Translate(3 * $s, 4 * $s)
    $shadowPath = $slash.Clone()
    $shadowPath.Transform($m)
    $g.FillPath($shadow, $shadowPath)
  }
  $g.FillPath($blade, $slash)
  if ($size -ge 48) {
    # bright edge along the cutting side
    $core = New-Object System.Drawing.Drawing2D.GraphicsPath
    $core.AddBezier([System.Drawing.PointF]::new(36 * $s, 196 * $s), [System.Drawing.PointF]::new(76 * $s, 122 * $s), [System.Drawing.PointF]::new(152 * $s, 64 * $s), [System.Drawing.PointF]::new(228 * $s, 36 * $s))
    $shine = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(190, 255, 240, 215)), (3 * $s)
    $shine.StartCap = 'Round'; $shine.EndCap = 'Round'
    $g.DrawPath($shine, $core)
  }

  $g.Dispose()
  return $bmp
}

# 32-bit DIB as stored inside .ico: BITMAPINFOHEADER (height doubled), bottom-up BGRA pixels, then a 1-bit AND mask.
function ConvertTo-IconDib([System.Drawing.Bitmap]$bmp) {
  $n = $bmp.Width
  $ms = New-Object System.IO.MemoryStream
  $w = New-Object System.IO.BinaryWriter $ms
  $w.Write([UInt32]40); $w.Write([Int32]$n); $w.Write([Int32]($n * 2)); $w.Write([UInt16]1); $w.Write([UInt16]32)
  $w.Write([UInt32]0); $w.Write([UInt32]0); $w.Write([Int32]0); $w.Write([Int32]0); $w.Write([UInt32]0); $w.Write([UInt32]0)
  for ($y = $n - 1; $y -ge 0; $y--) {
    for ($x = 0; $x -lt $n; $x++) {
      $c = $bmp.GetPixel($x, $y)
      $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A)
    }
  }
  $maskRow = [int]([Math]::Ceiling($n / 32.0) * 4)
  $w.Write((New-Object byte[] ($maskRow * $n)))   # all zero: the alpha channel decides transparency
  $w.Flush()
  return , $ms.ToArray()
}

# ICO file: header, one directory entry per size, then the images (DIB for small sizes, PNG for 256 px).
$pngs = foreach ($size in $sizes) {
  $bmp = Draw-Icon $size
  if ($size -ge 256) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Save((Join-Path $OutDir 'app-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $data = $ms.ToArray()
  }
  else {
    $data = ConvertTo-IconDib $bmp
  }

  $bmp.Dispose()
  , $data
}

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
  $w.Write([UInt16]1); $w.Write([UInt16]32)
  $w.Write([UInt32]$pngs[$i].Length); $w.Write([UInt32]$offset)
  $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $w.Write($png) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $OutDir 'app.ico'), $out.ToArray())
"wrote $(Join-Path $OutDir 'app.ico') ($($sizes -join ', ') px)"
