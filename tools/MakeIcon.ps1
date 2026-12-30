# Draws the TMN icon: a list that holds still, with the one row you came for.
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot
function Get-RoundRect($x, $y, $w, $h, $r) {
  $p = New-Object Drawing.Drawing2D.GraphicsPath; $d = 2 * $r
  $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90); $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
  $p.CloseFigure(); $p
}
function Get-Png($n) {
  $b = New-Object Drawing.Bitmap $n, $n; $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'; $u = $n / 32
  $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(33, 60, 70))), (Get-RoundRect $u $u (30 * $u) (30 * $u) (7 * $u)))
  foreach ($bar in @(8, 16, 169, 200, 208), @(14, 20, 232, 89, 95), @(20, 12, 169, 200, 208)) {
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb($bar[2], $bar[3], $bar[4]))), (Get-RoundRect (6 * $u) ($bar[0] * $u) ($bar[1] * $u) (4 * $u) (1.6 * $u)))
  }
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
