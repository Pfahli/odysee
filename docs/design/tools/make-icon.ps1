param([string]$Out = "$PSScriptRoot\..\..\..\src\OdySee.Hub\Assets\odysee.ico")
# Renders the OdySee logo (screen with two "eyes" on a dark rounded tile, cyan glow) into a multi-size PNG-in-ICO.
Add-Type -AssemblyName System.Drawing
function Render([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  function RR($x, $y, $w, $h, $r) { $p = New-Object System.Drawing.Drawing2D.GraphicsPath; $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90); $p.CloseFigure(); return $p }
  $cyan = [System.Drawing.Color]::FromArgb(255, 0, 229, 240)
  # tile
  $tile = RR (0.03*$s) (0.03*$s) (0.94*$s) (0.94*$s) (0.22*$s)
  $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 14, 20, 27))), $tile)
  # glow ring
  $glowPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(70, 0, 229, 240)), ([Math]::Max(1, 0.09*$s))
  $scr = RR (0.17*$s) (0.24*$s) (0.66*$s) (0.44*$s) (0.10*$s)
  $g.DrawPath($glowPen, $scr)
  # screen outline
  $pen = New-Object System.Drawing.Pen $cyan, ([Math]::Max(1.2, 0.055*$s))
  $g.DrawPath($pen, $scr)
  # stand
  $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
  $g.DrawLine($pen, (0.36*$s), (0.80*$s), (0.64*$s), (0.80*$s))
  # eyes (left bright, right dimmer = stereo)
  $r = [Math]::Max(1.2, 0.065*$s)
  $g.FillEllipse((New-Object System.Drawing.SolidBrush $cyan), (0.40*$s - $r), (0.46*$s - $r), 2*$r, 2*$r)
  $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(150, 0, 229, 240))), (0.60*$s - $r), (0.46*$s - $r), 2*$r, 2*$r)
  $g.Dispose()
  $ms = New-Object System.IO.MemoryStream
  if ($s -ge 256) { $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png) }
  else {
    # classic 32-bit DIB frame (BITMAPINFOHEADER + bottom-up BGRA + empty AND mask): readable by every icon API
    $w = New-Object System.IO.BinaryWriter $ms
    $w.Write([UInt32]40); $w.Write([Int32]$s); $w.Write([Int32]($s * 2)); $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]0); $w.Write([UInt32]0); $w.Write([Int32]0); $w.Write([Int32]0); $w.Write([UInt32]0); $w.Write([UInt32]0)
    for ($y = $s - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $s; $x++) { $c = $bmp.GetPixel($x, $y); $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A) } }
    $maskStride = [int]([Math]::Ceiling($s / 32.0) * 4)
    $w.Write((New-Object byte[] ($maskStride * $s)))
    $w.Flush()
  }
  $bmp.Dispose()
  return ,$ms.ToArray()
}
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pngs = foreach ($s in $sizes) { ,(Render $s) }
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$fs = [System.IO.File]::Create($Out); $bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $s = $sizes[$i]; $len = $pngs[$i].Length
  $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
  $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([UInt16]1); $bw.Write([UInt16]32)
  $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset); $offset += $len
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Close()
"wrote $Out"
