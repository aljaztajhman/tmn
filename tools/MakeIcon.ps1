# Draws the TMN icon: three lines, the long yellow one is what you came for. Every edge is on a whole pixel at every size.
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot
function Get-RoundRect($x, $y, $w, $h, $r) {
  $p = New-Object Drawing.Drawing2D.GraphicsPath; $d = 2 * $r
  $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90); $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
  $p.CloseFigure(); $p
}
# Per size: corner, left edge, then top, height and right edge of the three lines.
$shape = @{ 16 = 3,3, 3,2,9, 7,3,16, 12,2,12; 20 = 4,4, 4,2,11, 8,4,20, 14,2,15; 24 = 4,4, 5,3,13, 10,4,24, 16,3,18; 32 = 6,6, 6,4,17, 13,6,32, 22,4,24; 40 = 7,7, 8,5,21, 16,8,40, 27,5,30
  48 = 8,9, 9,6,26, 19,9,48, 32,6,36; 64 = 11,12, 12,8,34, 25,13,64, 43,8,48; 128 = 22,24, 24,16,68, 50,26,128, 86,16,96; 256 = 44,48, 48,32,136, 100,52,256, 172,32,192 }
function Get-Png($n) {
  $s = $shape[$n]; $flat = New-Object Drawing.Bitmap $n, $n; $g = [Drawing.Graphics]::FromImage($flat); $g.Clear([Drawing.Color]::FromArgb(27, 35, 41))
  foreach ($k in 0..2) { $c = if ($k -eq 1) { [Drawing.Color]::FromArgb(255, 212, 92) } else { [Drawing.Color]::FromArgb(234, 239, 241) }; $g.FillRectangle((New-Object Drawing.SolidBrush $c), $s[1], $s[2 + 3 * $k], $s[4 + 3 * $k] - $s[1], $s[3 + 3 * $k]) }
  $g.Dispose(); $b = New-Object Drawing.Bitmap $n, $n; $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'Half'
  $g.FillPath((New-Object Drawing.TextureBrush $flat), (Get-RoundRect 0 0 $n $n $s[0]))
  $g.Dispose(); $m = New-Object IO.MemoryStream; $b.Save($m, [Drawing.Imaging.ImageFormat]::Png); , $m.ToArray()
}
New-Item -ItemType Directory -Force "$root\assets" | Out-Null
[IO.File]::WriteAllBytes("$root\assets\tmn.png", (Get-Png 256))
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256; $pngs = foreach ($s in $sizes) { , (Get-Png $s) }
$o = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $o
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count); $at = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $w.Write([byte]($sizes[$i] % 256)); $w.Write([byte]($sizes[$i] % 256)); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$at); $at += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
[IO.File]::WriteAllBytes("$root\assets\tmn.ico", $o.ToArray())
