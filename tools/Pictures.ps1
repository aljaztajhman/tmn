# Makes the pictures in docs from test programs with made-up names. Nothing else that runs on the PC is in them. Run it on a hidden desktop:
# .\tools\Hidden.ps1 .\tools\Pictures.ps1
param([string]$Out, [string]$Which = '.')
$root = Split-Path $PSScriptRoot; $d = "$env:TEMP\tmn-ui\pictures$PID"; New-Item -ItemType Directory -Force $d | Out-Null; $mine = @(); if (-not $Out) { $Out = "$root\docs" }
try {
  foreach ($x in @('video export', 'window', 'Exporting summer film, 41%'), @('photo editor', 'window', 'Beach.jpg'), @('chat', 'window', 'Family'), @('music player', 'window', 'Evening list'), @('letter', 'dialog', '*Bled, winter'), @('file sync', 'memory'), @('game store', 'family'), @('printer helper', 'sleep')) {
    $file = "$d\My $($x[0]).exe"; Copy-Item "$root\build\tests\TmnTestDummy.exe" $file; $a = @($x[1]); if ($x[2]) { $a += "`"title:$($x[2])`"" }
    $p = Start-Process $file $a -PassThru; $p.PriorityClass = 'Idle'; $mine += $p }
  # What the Performance page remembers: made up too.
  $now = [DateTime]::UtcNow; $l = @()
  foreach ($e in @(1.2, .3, 'Cpu', 84, 'My game store', 41), @(2.1, .6, 'Cpu', 88, 'My chat', 37), @(3, .2, 'Cpu', 86, 'My video export', 52), @(4, .4, 'Cpu', 81, 'My game store', 38), @(5, .5, 'Memory', 15.1e9, 'My photo editor', 2600000000), @(6, .3, 'Cpu', 83, 'My chat', 40), @(26, 9.4, 'Cpu', 96, 'My video export', 81)) {
    $f = $now.AddHours(-$e[0]); $l += "S`t$($e[2])`t$($f.ToString('o'))`t$($f.AddMinutes($e[1]).ToString('o'))`t$($e[3])"; $l += "P`t$("path:$d\$($e[4]).exe".ToLowerInvariant())`t$($e[4])`t$($e[5])`t$d\$($e[4]).exe`t" }
  [IO.File]::WriteAllLines("$d\slowdowns.txt", $l); Start-Sleep 3
  $env:TMN_FACTS = 'free=2e11;size=5e11;days=1;saver=0;update=0'
  function Draw($name, $rest, $Tab = 'TabPrograms', $Theme = 'Dark') {
    if ($name -notmatch $Which) { return }
    Start-Process powershell "-STA -NoProfile -ExecutionPolicy Bypass -File `"$PSScriptRoot\Render.ps1`" -Out `"$d\out`" -Folder `"$d`" -Theme $Theme -W 1180 -H 740 -Scale 2 -Only `"My `" -Hide -Tabs $Tab -Seconds 8 $rest" -NoNewWindow -Wait
    Move-Item "$d\out\$Tab-$Theme-1180.png" "$Out\$name.png" -Force }
  New-Item -ItemType Directory -Force $Out | Out-Null
  Draw main '-Busy "My video export"'; Draw light '-Busy "My video export"' TabPrograms Light; Draw contrast '-Busy "My video export"' TabPrograms Contrast
  Draw numbers '-Numbers -Busy "My video export"'; Draw performance '' TabPerformance; Draw memory '-To MemoryText' TabPerformance
  Draw startup '' TabStartup; Draw optimize '-Need "My photo*"' TabOptimize; Draw helped '-Busy "My file sync" -End'
}
finally { $mine | ForEach-Object { if (-not $_.HasExited) { $_.Kill() } }; Get-Process 'My *' -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$d\*" } | ForEach-Object { $_.Kill() }; Start-Sleep 1; Remove-Item -Recurse -Force $d -ErrorAction SilentlyContinue }
