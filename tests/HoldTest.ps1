# The promise that matters most, checked with the real mouse pointer: while you point at the list, nothing moves.
# Waits until nobody has touched the PC for a while, borrows the pointer for about 20 seconds, puts it back, and gives up if someone returns.
param([int]$IdleMinutes = 10, [int]$GiveUpHours = 7)
. "$PSScriptRoot\..\tools\Ui.ps1"
$stop = (Get-Date).AddHours($GiveUpHours)
while ([U]::Idle() -lt $IdleMinutes * 60) { if ((Get-Date) -gt $stop) { 'Nobody left the PC alone long enough. Not tested.'; exit 2 }; Start-Sleep 20 }
$dir = "$env:TEMP\tmn-ui\h$PID"; New-Item -ItemType Directory -Force $dir | Out-Null
$name = "TmnHoldTest$PID"; $exe = "$dir\$name.exe"; Copy-Item "$PSScriptRoot\..\build\tests\TmnTestDummy.exe" $exe
$copy = "$dir\TMN.exe"; Copy-Item "$PSScriptRoot\..\bin\TMN.exe" $copy
$was = New-Object U+P; [void][U]::GetCursorPos([ref]$was)
$app = $null; $bad = 0
function Check($what, $ok) { if (-not $ok) { $script:bad++ }; "{0} {1}" -f $(if ($ok) { '  ok   ' } else { '  FAIL ' }), $what }
$ends = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ClassNameProperty), 'ListBoxItem'
# Where each End button is, by name. Its position is what a person aims at.
function Rows { $app.Win.FindAll('Descendants', $ends) | ForEach-Object { $r = $_.Current.BoundingRectangle; "$([int]$r.Y) $($_.Current.Name)" } }
try {
  $app = Start-Tmn -Exe $copy; [void][U]::SetWindowPos($app.MainWindowHandle, [IntPtr](-1), 60, 60, 0, 0, 1); Start-Sleep 5
  $r = $app.Win.Current.BoundingRectangle; $x = [int]($r.X + $r.Width * .3); $y = [int]($r.Y + $r.Height * .6)
  [void][U]::SetCursorPos($x, $y); Start-Sleep -Milliseconds 300; [void][U]::SetCursorPos($x + 3, $y); Start-Sleep 1
  $first = @(Rows); Check "sees the rows ($($first.Count))" ($first.Count -gt 5)
  $null = Start-Process $exe family; $null = Start-Process $exe memory; $null = Start-Process $exe window
  $moved = 0; $polls = 0; $end = (Get-Date).AddSeconds(8)
  while ((Get-Date) -lt $end) { $polls++; if ((@(Rows) -join '|') -ne ($first -join '|')) { $moved++ }; Start-Sleep -Milliseconds 150 }
  Check "nothing moved, appeared or left while pointing ($polls looks)" ($moved -eq 0)
  $foot = Find-Ui $app -Id Footer; Check 'says it is holding still' ($foot.Current.Name -like 'Holding still*')
  [void][U]::SetCursorPos($was.x, $was.y)
  if ($was.x -ge $r.Left -and $was.x -le $r.Right -and $was.y -ge $r.Top -and $was.y -le $r.Bottom) { [void][U]::SetCursorPos([int]$r.Right + 40, $y) }
  Start-Sleep 4; Check 'catches up after the pointer leaves' ((@(Rows) -join '|') -ne ($first -join '|'))
  if ([U]::Idle() -lt 15) { 'Someone used the PC during the test, so the result may not count.' }
} catch { Check "no crash: $_" $false }
finally {
  [void][U]::SetCursorPos($was.x, $was.y)
  if ($app -and -not $app.HasExited) { [void]$app.CloseMainWindow(); if (-not $app.WaitForExit(3000)) { $app.Kill() } }
  Get-Process $name -ErrorAction SilentlyContinue | Where-Object Path -eq $exe | Stop-Process -Force
}
"$bad failed"; exit $bad
