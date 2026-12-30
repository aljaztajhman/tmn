# Runs TMN next to another build while many short-lived programs come and go, and compares what each holds on to.
param([string]$Old, [int]$Batches = 12, [int]$Each = 20)
. "$PSScriptRoot\Ui.ps1"
$dummy = "$PSScriptRoot\..\build\tests\TmnTestDummy.exe"; $dir = "$env:TEMP\tmn-ui\churn$PID"; New-Item -ItemType Directory -Force $dir | Out-Null
$copies = @([pscustomobject]@{ Name = 'this build'; P = Start-Tmn }); if ($Old) { $copies += [pscustomobject]@{ Name = 'old build'; P = Start-Tmn -Exe $Old } }
function Show($at) { foreach ($c in $copies) { $c.P.Refresh(); '{0,-9} {1,-11} private {2,4:0} MB  handles {3,5}  cpu {4,6:0.0} s' -f $at, $c.Name, ($c.P.PrivateMemorySize64 / 1MB), $c.P.HandleCount, $c.P.TotalProcessorTime.TotalSeconds } }
Start-Sleep 8; Show 'start'
$n = 0
foreach ($b in 1..$Batches) {
  $run = foreach ($i in 1..$Each) { $n++; $e = "$dir\TmnChurn$n.exe"; Copy-Item $dummy $e; Start-Process $e window -PassThru -WindowStyle Minimized }
  Start-Sleep 5; $run | ForEach-Object { if (-not $_.HasExited) { $_.Kill() } }; Start-Sleep 1
  if ($b % 3 -eq 0) { Show "$n seen" }
}
Start-Sleep 25; Show 'after'
foreach ($c in $copies) { [void]$c.P.CloseMainWindow(); if (-not $c.P.WaitForExit(3000)) { $c.P.Kill() } }
Remove-Item -Recurse -Force $dir
