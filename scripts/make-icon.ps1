# Draws PackDeck's icon (an amber rounded square with a white box, its lid and a zipper down the middle) as icon-256.png
# + a multi-size icon.ico.
param([string]$Out = (Join-Path $PSScriptRoot '..\PackDeck\Assets'))
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-Frame([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $f = $s / 256.0
  function RoundRect($x, $y, $w, $h, $r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc([float]$x, [float]$y, [float]($r * 2), [float]($r * 2), 180, 90)
    $p.AddArc([float]($x + $w - $r * 2), [float]$y, [float]($r * 2), [float]($r * 2), 270, 90)
    $p.AddArc([float]($x + $w - $r * 2), [float]($y + $h - $r * 2), [float]($r * 2), [float]($r * 2), 0, 90)
    $p.AddArc([float]$x, [float]($y + $h - $r * 2), [float]($r * 2), [float]($r * 2), 90, 90)
    $p.CloseFigure(); $p
  }
  $back = RoundRect (10 * $f) (10 * $f) (236 * $f) (236 * $f) (48 * $f)
  $p0 = New-Object System.Drawing.PointF 0, 0
  $p1 = New-Object System.Drawing.PointF 0, ([float](256 * $f))
  $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $p0, $p1, ([System.Drawing.Color]::FromArgb(255, 0xFF, 0xB8, 0x4D)), ([System.Drawing.Color]::FromArgb(255, 0xE8, 0x6A, 0x1E))
  $g.FillPath($grad, $back)
  $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xF7, 0xF4, 0xEE))
  $shade = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xE3, 0xDB, 0xCE))
  $dark = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x8A, 0x3C, 0x0C))
  # the box body and its lid (a little wider, a shade darker)
  $g.FillPath($white, (RoundRect (62 * $f) (104 * $f) (132 * $f) (100 * $f) (12 * $f)))
  $g.FillPath($shade, (RoundRect (52 * $f) (66 * $f) (152 * $f) (44 * $f) (12 * $f)))
  # the zipper: a dark stripe down the middle with teeth at bigger sizes, and its pull
  $g.FillRectangle($dark, [float](120 * $f), [float](66 * $f), [float](16 * $f), [float](138 * $f))
  if ($s -ge 48) {
    for ($y = 74; $y -lt 196; $y += 14) {
      $g.FillRectangle($white, [float](124 * $f), [float]($y * $f), [float](8 * $f), [float](5 * $f))
    }
  }
  $g.FillPath($dark, (RoundRect (112 * $f) (132 * $f) (32 * $f) (40 * $f) (8 * $f)))
  $g.FillEllipse($white, [float](121 * $f), [float](150 * $f), [float](14 * $f), [float](14 * $f))
  $g.Dispose(); $bmp
}

$big = New-Frame 256; $big.Save((Join-Path $Out 'icon-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $ms = New-Object IO.MemoryStream; (New-Frame $s).Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); ,$ms.ToArray() }
$fs = [IO.File]::Create((Join-Path $Out 'icon.ico')); $w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"icon written to $Out"
