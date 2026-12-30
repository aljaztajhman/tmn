# Makes the pictures in docs from test programs with made-up names. Nothing else that runs on the PC is in them. Run it on a hidden desktop:
# .\tools\Hidden.ps1 .\tools\Pictures.ps1
$root = Split-Path $PSScriptRoot; $d = "$env:TEMP\tmn-ui\pictures$PID"; New-Item -ItemType Directory -Force $d | Out-Null; $mine = @()
try {
  foreach ($x in @('photo editor', 'window big'), @('chat', 'window'), @('music player', 'window'), @('letter', 'unsaved'), @('file sync', 'memory'), @('video export', 'burn')) {
    Copy-Item "$root\build\tests\TmnTestDummy.exe" "$d\My $($x[0]).exe"; $mine += Start-Process "$d\My $($x[0]).exe" $x[1] -PassThru }
  # What the Performance page remembers: made up too.
  $now = [DateTime]::UtcNow; $l = @()
  foreach ($e in @(26, 9, 'Cpu', 96, 'My video export', 81), @(5, 4, 'Cpu', 93, 'My video export', 77), @(3, 2, 'Memory', 15.1e9, 'My photo editor', 2600000000)) {
    $f = $now.AddHours(-$e[0]); $l += "S`t$($e[2])`t$($f.ToString('o'))`t$($f.AddMinutes($e[1]).ToString('o'))`t$($e[3])"; $l += "P`t$("path:$d\$($e[4]).exe".ToLowerInvariant())`t$($e[4])`t$($e[5])`t$d\$($e[4]).exe`t" }
  [IO.File]::WriteAllLines("$d\slowdowns.txt", $l); Start-Sleep 3
  $env:TMN_FACTS = 'free=2e11;size=5e11;days=1;saver=0;update=0'
  function Draw($Tabs, $Theme, $Out) { powershell -STA -NoProfile -File "$PSScriptRoot\Render.ps1" -Out $Out -Folder $d -Theme $Theme -H 640 -Only 'My ' -Hide -Tabs $Tabs -Need 'My photo*' -Seconds 12 }
  Draw 'TabPrograms,TabPerformance,TabStartup,TabOptimize' Dark "$root\docs"; Draw 'TabPrograms' Light "$root\docs"
  # For a moment, a program that really takes the whole processor. Everything else on the PC goes before it.
  $mine += foreach ($n in 2..([Environment]::ProcessorCount)) { $p = Start-Process "$d\My video export.exe" burn -PassThru; $p.PriorityClass = 'Idle'; $p }
  Draw 'TabPrograms' Dark "$d\busy"; Move-Item "$d\busy\TabPrograms-Dark-1160.png" "$root\docs\TabPrograms-Busy-Dark-1160.png" -Force
}
finally { $mine | ForEach-Object { if (-not $_.HasExited) { $_.Kill() } }; Start-Sleep 1; Remove-Item -Recurse -Force $d -ErrorAction SilentlyContinue }
