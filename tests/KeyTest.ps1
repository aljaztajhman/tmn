# TMN without a mouse, with real key presses. Every key goes out only while the test's own window is in front,
# so nothing can land in another program. Waits until nobody has touched the PC for a while.
param([int]$IdleMinutes = 5, [int]$GiveUpHours = 7)
. "$PSScriptRoot\..\tools\Ui.ps1"
Add-Type -AssemblyName System.Windows.Forms
Add-Type 'using System; using System.Runtime.InteropServices; public static class K {
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, UIntPtr e); }'
$stop = (Get-Date).AddHours($GiveUpHours)
while ([U]::Idle() -lt $IdleMinutes * 60) { if ((Get-Date) -gt $stop) { 'Nobody left the PC alone long enough. Not tested.'; exit 2 }; Start-Sleep 20 }
$dir = "$env:TEMP\tmn-ui\k$PID"; New-Item -ItemType Directory -Force $dir | Out-Null
$name = "TmnKeyTest$PID"; $exe = "$dir\$name.exe"; Copy-Item "$PSScriptRoot\..\build\tests\TmnTestDummy.exe" $exe
$was = New-Object U+P; [void][U]::GetCursorPos([ref]$was); $front = [K]::GetForegroundWindow()
$app = $null; $bad = 0
function Check($what, $ok) { if (-not $ok) { $script:bad++ }; "{0} {1}" -f $(if ($ok) { '  ok   ' } else { '  FAIL ' }), $what }
function Wait-For([scriptblock]$what, [double]$seconds = 8) { $end = (Get-Date).AddSeconds($seconds); do { $r = & $what; if ($r) { return $r }; Start-Sleep -Milliseconds 120 } while ((Get-Date) -lt $end) }
function Mine { @(Get-Process $name -ErrorAction SilentlyContinue) }
function Keys([string]$k) {
  if ([K]::GetForegroundWindow() -ne $app.MainWindowHandle) { throw "another window came to the front before '$k', so nothing was sent" }
  [Windows.Forms.SendKeys]::SendWait($k); Start-Sleep -Milliseconds 350
}
function Focus { [Windows.Automation.AutomationElement]::FocusedElement.Current }
try {
  $null = Start-Process $exe family; $app = Start-Tmn; [void][U]::SetWindowPos($app.MainWindowHandle, [IntPtr](-1), 60, 60, 0, 0, 1); Start-Sleep 4
  [void][K]::SetForegroundWindow($app.MainWindowHandle); Start-Sleep -Milliseconds 300
  if ([K]::GetForegroundWindow() -ne $app.MainWindowHandle) {   # Windows guards the foreground; a click on the empty part of the title row is always allowed
    $r = $app.Win.Current.BoundingRectangle; [void][U]::SetCursorPos([int]($r.X + $r.Width * .78), [int]($r.Y + 30))
    [K]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); [K]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 300
    [void][U]::SetCursorPos($was.x, $was.y)
  }
  Keys $name; Check 'typing anywhere searches' (Wait-For { (Find-Ui $app "End: $name") -and -not (Find-Ui $app 'End: Windows Explorer') })
  Keys '{DOWN}'; Check 'Down goes to the program' ((Focus).Name -eq $name)
  Check 'and a screen reader gets its numbers' ((Focus).HelpText -match 'memory')
  $rows = { $app.Win.FindAll('Descendants', (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::ListItem))).Count }
  $before = & $rows; Keys '{ENTER}'; Check 'Enter shows its processes' ((& $rows) -eq $before + 6)   # one of them holds the details
  Keys '{LEFT}'; Check 'Left hides them' ((& $rows) -eq $before)
  $all = { param($n) $c = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $app.Id
    foreach ($w in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $c)) { $w.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $n)) } }
  Keys '+{F10}'; Check 'Shift+F10 opens the menu' (Wait-For { & $all 'Close normally' })
  function Go($to) { foreach ($i in 1..14) { if ((Focus).Name -eq $to) { return }; Keys '{DOWN}' }; throw "the arrow keys never reached '$to'" }
  Go 'Priority'; Keys '{RIGHT}'; Go 'Low'; Keys '{ENTER}'
  Check 'and its Priority menu works' (Wait-For { @(Mine | Where-Object { $_.PriorityClass -eq 'Idle' }).Count -eq 5 } 3)
  Keys '^f'; Keys '{DOWN}'; if ((Focus).Name -ne $name) { throw 'the test program is not selected, so nothing more is pressed' }
  Keys '{DEL}'; Check 'Del ends it' (Wait-For { (Mine).Count -eq 0 })
  Start-Sleep 2; Keys '^z'; Check 'Ctrl+Z opens it again' (Wait-For { (Mine).Count -eq 5 })
  Keys '^2'; Check 'Ctrl+2 shows performance' (Wait-For { Find-Ui $app 'Processor cores' }); Keys '^3'; Start-Sleep 1; Keys '^1'
  # AltGr arrives as Ctrl+Alt. It types characters, so it must not count as Ctrl.
  Keys '^%n'; Start-Sleep 1; Check 'AltGr+N does not open the Run window' ([U]::Dialog($app.Id) -eq [IntPtr]::Zero)
  Keys '^f'; Check 'Ctrl+F goes to the search' ((Focus).AutomationId -eq 'Search'); Keys '{ESC}'
  $seen = @{}; foreach ($i in 1..25) { Keys '{TAB}'; $f = Focus; $seen["$($f.Name)|$($f.AutomationId)|$($f.ControlType.ProgrammaticName)"] = 1 }
  'Tab stops at:'; $seen.Keys | Sort-Object | ForEach-Object { "         $_" }
  Check 'Tab never lands on something without a name' (-not ($seen.Keys -match '^\|'))
} catch { Check "no crash: $_ $($_.ScriptStackTrace)" $false }
finally {
  [void][U]::SetCursorPos($was.x, $was.y)
  if ($app -and -not $app.HasExited) { [void]$app.CloseMainWindow(); if (-not $app.WaitForExit(3000)) { $app.Kill() } }
  Mine | Where-Object Path -eq $exe | Stop-Process -Force
  [void][K]::SetForegroundWindow($front)
}
if ($app -and (Test-Path "$($app.Dir)\errors.log")) { Check 'no errors logged' $false; Get-Content "$($app.Dir)\errors.log" -TotalCount 10 }
"$bad failed"; exit $bad
