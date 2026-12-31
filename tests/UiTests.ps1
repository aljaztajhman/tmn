# Drives a real, private copy of TMN through its own buttons. Only ends test programs started here.
param([Parameter(Mandatory)][string]$Part, [string]$Shots)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\tools\Ui.ps1"
$script:bad = 0
function Check($what, $ok) { if (-not $ok) { $script:bad++; try { Shot "fail-$PID" } catch { } }; "{0} {1}" -f $(if ($ok) { '  ok   ' } else { '  FAIL ' }), $what }
# While a window redraws, Windows' own test interface now and then answers 'Unrecognized error'. That is a reason to look again, not a result.
function Wait-For([scriptblock]$Test, [double]$Seconds = 6) { $end = (Get-Date).AddSeconds($Seconds); do { $r = $null; try { $r = & $Test } catch { if ("$_" -notmatch 'Unrecognized error') { throw } }; if ($r) { return $r }; Start-Sleep -Milliseconds 120 } while ((Get-Date) -lt $end); return $null }
$dir = "$env:TEMP\tmn-ui\d$PID"; if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }   # Windows reuses process numbers
New-Item -ItemType Directory -Force $dir | Out-Null
$name = "TmnUiTest$PID"; $exe = "$dir\$name.exe"; Copy-Item "$PSScriptRoot\..\build\tests\TmnTestDummy.exe" $exe
# Slow and broken are different things. A busy PC may need longer than this, and then the time is shown; what never happens fails.
function Check-Soon($what, [scriptblock]$Test) { $t = [Diagnostics.Stopwatch]::StartNew(); $r = Wait-For $Test 25; $s = $t.Elapsed.TotalSeconds; Check $(if ($r -and $s -gt 4) { "$what (took $([math]::Round($s, 1)) s)" } else { $what }) $r }
function Get-Mine { @(Get-Process $name -ErrorAction SilentlyContinue) }
function Shot($n) { if ($Shots) { try { Save-Shot $app "$Shots\$Part-$n.png" } catch { } } }   # two copies of one part may want the same file
$app = $null
try {
  switch ($Part) {
    'end' {
      $null = Start-Process $exe family; $app = Start-Tmn
      $box = Find-Ui $app -Id Search; Set-UiText $box $name
      $end = Wait-For { Find-Ui $app "End: $name" }; Check 'finds the test program, one row for 5 processes' ($end -and (Find-Ui $app '5 processes'))
      $row = $app.Win.FindAll('Descendants', (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::ListItem))) | Where-Object { $_.Current.Name -eq $name }
      Check 'a screen reader hears the numbers too' ($row -and $row.Current.HelpText -match 'memory, .* processor, 5 processes')
      Shot 'found'; Invoke-Ui $end; Check 'one press ends all of it' (Wait-For { (Get-Mine).Count -eq 0 })
      Check 'says what it did' (Wait-For { Find-Ui $app 'Open again' }); Start-Sleep -Milliseconds 300; Shot 'ended'
      Invoke-Ui (Wait-For { Find-Ui $app 'Open again' }); Check-Soon 'opens it again when asked' { (Get-Mine).Count -eq 5 }; if ((Get-Mine).Count -ne 5) { "         (saw $((Get-Mine).Count) processes, Open again still offered: $([bool](Find-Ui $app 'Open again')))" }
      $row = Wait-For { Find-Ui $app $name }; Check 'the row is back' $row
    }
    'unsaved' {
      # Its title says it isn't saved, and it asks when it is closed. However often End is pressed, the work must survive.
      $null = Start-Process $exe 'dialog','"title:*Bled, winter"'; $app = Start-Tmn 'Light'; Start-Sleep 1
      Set-UiText (Wait-For { Find-Ui $app -Id Search }) $name
      Press-Ui (Wait-For { Find-Ui $app "End: $name" }) 2; $show = Wait-For { Find-Ui $app "Show window: $name" }
      Check 'End asks the program to close and says so' ($show -and (Wait-For { Find-Ui $app "$name wants to ask you something" }))
      Shot 'asking'; foreach ($i in 1..3) { $b = Find-Ui $app "Show window: $name"; if ($b) { Invoke-Ui $b }; Start-Sleep -Milliseconds 900 }
      Start-Sleep 4; Check 'more presses never end it' ((Get-Mine).Count -eq 1 -and (Find-Ui $app "Show window: $name"))
      Invoke-Ui (Wait-For { Find-Ui $app 'Leave it open' }); Check 'it can be left open' ((Wait-For { Find-Ui $app "End: $name" }) -and (Get-Mine).Count -eq 1)
      $null = [U]::Answer((Get-Mine)[0].Id, 2); Start-Sleep 7; Invoke-Ui (Wait-For { Find-Ui $app "End: $name" }); $null = Wait-For { Find-Ui $app "Show window: $name" }; Start-Sleep 1
      Invoke-Ui (Wait-For { Find-Ui $app 'End without saving' }); Check 'only "End without saving" ends it' (Wait-For { (Get-Mine).Count -eq 0 })
      # Frozen, so it can't ask any more. End must not throw the work away either.
      $null = Start-Process $exe 'hang','"title:*Bled, winter"'; $stuck = Wait-For { Find-Ui $app 'Not responding' } 40; Check 'sees that it hangs' $stuck
      Invoke-Ui (Wait-For { Find-Ui $app "End: $name" }); Check 'a frozen one with unsaved work is not ended' ((Wait-For { Find-Ui $app "$name has unsaved work" }) -and (Get-Mine).Count -eq 1); Shot 'stuck'
      Start-Sleep 1; Invoke-Ui (Wait-For { Find-Ui $app 'End without saving' }); Check 'until that is what was asked for' (Wait-For { (Get-Mine).Count -eq 0 })
    }
    'polite' {
      $null = Start-Process $exe dialog; $app = Start-Tmn; Set-UiText (Wait-For { Find-Ui $app -Id Search }) $name
      Invoke-Ui (Wait-For { Find-Ui $app "End: $name" })
      Check 'waits when the program asks about unsaved work' ((Wait-For { Find-Ui $app 'Waiting for you' }) -and (Get-Mine).Count -eq 1); Shot 'asks'
      Start-Sleep 3; Check 'and does not force it' ((Get-Mine).Count -eq 1)
      Invoke-Ui (Wait-For { Find-Ui $app 'End without saving' }); Check 'forces it when told to' (Wait-For { (Get-Mine).Count -eq 0 })
      $null = Start-Process $exe asks; $e = Wait-For { $x = Find-Ui $app "End: $name"; if ($x -and $x.Current.IsEnabled) { $x } } 10; Start-Sleep 1
      # Automation can hold on to a button whose row was just replaced, which a mouse can't. Only then is the press repeated:
      # a press that TMN itself loses leaves the same row behind, and still fails below.
      foreach ($try in 1..3) {
        $b = Wait-For { Find-Ui $app "End: $name" } 15
        if (-not $b) { "         (no End button on try $try; End now: $([bool](Find-Ui $app "End now: $name")), waiting: $([bool](Find-Ui $app 'Waiting for you')), row: $([bool](Find-Ui $app $name)), running: $((Get-Mine).Count))"; break }
        $id = $b.GetRuntimeId() -join '.'; $up = "$((Get-Mine | ForEach-Object { "started $([int]((Get-Date) - $_.StartTime).TotalMilliseconds) ms ago, window $($_.MainWindowHandle)" }))"; $gap = [Diagnostics.Stopwatch]::StartNew(); Press-Ui $b 2; $gap = "both sent after $($gap.ElapsedMilliseconds) ms, program $up"
        if (Wait-For { Find-Ui $app "Show window: $name" } 8) { break }
        $n = Find-Ui $app "End: $name"; if (-not $n -or -not $n.Current.IsEnabled -or ($n.GetRuntimeId() -join '.') -eq $id) { break }
        '         (the row was replaced during the press, pressing the new one)'
      }
      $seen = foreach ($k in 1..6) { $x = Find-Ui $app "End: $name"; "$(if ($x) { "End$(if (-not $x.Current.IsEnabled) { ' (off)' })" })$(if (Find-Ui $app "End now: $name") { 'End now' })$(if (Find-Ui $app 'Waiting for you') { ', waiting' })"; Start-Sleep -Milliseconds 500 }
      Check 'waits for a window that stays open, and a double-click changes nothing' ((Get-Mine).Count -eq 1); if ((Get-Mine).Count -ne 1) { "         ($gap)" }
      $b = Wait-For { Find-Ui $app 'End without saving' }; if (-not $b) { "         ($gap; try $try; the row said: $($seen -join ' / '); toasts: $((Find-Ui $app -Id ToastText).Current.Name))" }
      $id = $b.GetRuntimeId() -join '.'; Invoke-Ui $b; Start-Sleep 1
      if ((Get-Mine).Count) { $n = Find-Ui $app 'End without saving'; "         (still there after 1 s; button now: $(if (-not $n) { 'gone' } elseif (($n.GetRuntimeId() -join '.') -eq $id) { 'the same one' } else { 'a new row' }))"; if ($n -and ($n.GetRuntimeId() -join '.') -ne $id) { Invoke-Ui $n } }
      Check-Soon '"End without saving" ends it' { (Get-Mine).Count -eq 0 }
      Check 'lists it under Ended recently' (Wait-For { Find-Ui $app 'Ended recently' }); Start-Sleep 2; Shot 'recent'
    }
    'helpers' {
      # Halfway through ending, only helpers are left. "Open again" must still open the program, not a helper.
      $null = Start-Process $exe helpers; $app = Start-Tmn; Set-UiText (Wait-For { Find-Ui $app -Id Search }) $name
      $null = Wait-For { Find-Ui $app '3 processes' }; Start-Sleep -Milliseconds 1500; Invoke-Ui (Wait-For { Find-Ui $app "End: $name" })
      Check 'ends the program and its helpers' (Wait-For { (Get-Mine).Count -eq 0 } 12)
      Invoke-Ui (Wait-For { Find-Ui $app 'Open again' }); Check-Soon 'opens the program again, not a helper' { (Get-Mine).Count -eq 3 }
    }
    'beside' {
      # TMN often sits in Downloads. A file there that is named like a part of Windows must never be loaded instead of the real one.
      $tmn = if ($env:TMN_EXE) { $env:TMN_EXE } else { "$PSScriptRoot\..\bin\TMN.exe" }; $sys = if ($tmn -like '*\x86\*') { 'SysWOW64' } else { 'System32' }
      New-Item -ItemType Directory "$dir\d" | Out-Null; Copy-Item $tmn "$dir\d\$name-b.exe"
      foreach ($d in 'pdh', 'psapi', 'shlwapi', 'wtsapi32', 'dwmapi', 'iphlpapi', 'rstrtmgr', 'version', 'bcrypt', 'cryptsp', 'cryptbase', 'profapi', 'sspicli', 'd3d9', 'uxtheme', 'dwrite', 'windowscodecs', 'winmm') { $from = "$env:WINDIR\$sys\$d.dll"; if (Test-Path $from) { Copy-Item $from "$dir\d" } }
      # Only a PowerShell with as many bits as TMN sees everything it loads.
      $look = '$p = Start-Process "' + "$dir\d\$name-b.exe" + '" "--check" -PassThru; $null = $p.Handle; while (-not $p.HasExited) { try { $p.Refresh(); foreach ($m in $p.Modules) { $m.FileName } } catch { }; Start-Sleep -Milliseconds 40 }; "exit $($p.ExitCode)"'
      $seen = @(& "$env:WINDIR\$sys\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command $look.Replace('"', '\"') | Select-Object -Unique)
      $wrong = @($seen | Where-Object { $_ -like "$dir\d\*.dll" } | ForEach-Object { Split-Path $_ -Leaf })
      Check "loads nothing that lies beside it$(if ($wrong) { ': ' + ($wrong -join ', ') })" ($seen.Count -gt 20 -and -not $wrong); Check 'and opens as usual' ($seen -contains 'exit 0'); $app = Start-Tmn   # the end of every part closes one
    }
    'late' {
      # A window that opened a moment ago deserves the same question as an old one.
      $app = Start-Tmn; $p = Start-Process $exe late -PassThru; Set-UiText (Wait-For { Find-Ui $app -Id Search }) $name
      $b = Wait-For { $x = Find-Ui $app "End: $name"; if ($x -and $x.Current.IsEnabled) { $x } }; $early = [IntPtr]::Zero -eq $p.MainWindowHandle
      $end = (Get-Date).AddSeconds(25); while ((Get-Date) -lt $end) { $p.Refresh(); if ($p.MainWindowHandle -ne [IntPtr]::Zero) { break }; Start-Sleep -Milliseconds 5 }
      Start-Sleep -Milliseconds 200; Invoke-Ui $b; Start-Sleep 3; Check 'the row was there before the window' $early; Check 'asks a window that has only just opened' ((Get-Mine).Count -eq 1)
      Check 'and says it is waiting' (Wait-For { Find-Ui $app 'Waiting for you' })
    }
    'saving' {
      # Answers the program's own question by its button number: 6 is Yes, 2 is Cancel, in every language.
      function Answer($id) { if (-not (Wait-For { [U]::Answer((Get-Mine)[0].Id, $id) })) { throw "the test program never asked (button $id); TMN waiting: $([bool](Find-Ui $app 'Waiting for you'))" } }
      $null = Start-Process $exe "saves `"$dir\saved.txt`""; $app = Start-Tmn; Set-UiText (Wait-For { Find-Ui $app -Id Search }) $name
      Invoke-Ui (Wait-For { Find-Ui $app "End: $name" }); $null = Wait-For { Find-Ui $app 'Waiting for you' }
      Answer '2'; Start-Sleep 7; Check 'Cancel in the program keeps it open' ((Get-Mine).Count -eq 1 -and (Find-Ui $app "End: $name"))
      Invoke-Ui (Wait-For { Find-Ui $app "End: $name" }); $null = Wait-For { Find-Ui $app 'Waiting for you' }
      Answer '6'; Check 'Save in the program ends it' (Wait-For { (Get-Mine).Count -eq 0 } 12); Check 'and the file was finished first' (Test-Path "$dir\saved.txt")
    }
    'actions' {
      $w = Start-Process $exe window -PassThru; $app = Start-Tmn; Start-Sleep 1
      Set-UiText (Wait-For { Find-Ui $app -Id Search }) $name; Invoke-Ui (Wait-For { Find-Ui $app $name })
      Start-Sleep 2; Shot 'details'
      Invoke-Ui (Wait-For { Find-Ui $app 'Freeze' }); Check 'freezes' (Wait-For { Find-Ui $app 'Frozen' })
      Invoke-Ui (Wait-For { Find-Ui $app -Id DFreeze }); Check 'resumes' (Wait-For { -not (Find-Ui $app 'Frozen') }); Check 'and no longer says it is frozen' (Wait-For { $t = Find-Ui $app "$name is frozen. Its windows won$([char]0x2019)t react until you resume it."; -not $t -or $t.Current.IsOffscreen } 3)
      "         (started with priority $((Get-Mine)[0].PriorityClass))"; (Get-Mine)[0].PriorityClass = 'Normal'   # programs inherit a low one
      Invoke-Ui (Wait-For { Find-Ui $app 'Priority: Normal' })
      $mine = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $app.Id; $low = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), 'Low'
      $i = Wait-For { foreach ($x in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $mine)) { $x.FindFirst('Descendants', $low) | Where-Object { $_ } } }; if ($i) { Invoke-Ui $i }
      Check 'lowers the priority' (Wait-For { "$((Get-Mine)[0].PriorityClass)" -eq 'Idle' }); Check 'and shows it' (Wait-For { Find-Ui $app 'Priority: Low' }); Shot 'priority'
      Invoke-Ui (Wait-For { Find-Ui $app 'Back to normal' }); Check 'puts it back' (Wait-For { "$((Get-Mine)[0].PriorityClass)" -eq 'Normal' })
      Invoke-Ui (Wait-For { Find-Ui $app 'Restart' }); Check 'restarts' (Wait-For { $m = Get-Mine; $m.Count -eq 1 -and $m[0].Id -ne $w.Id })
      Check-Soon 'selects it again once it is back' { $b = Find-Ui $app -Id DClose; $b -and $b.Current.IsEnabled }
      Invoke-Ui (Wait-For { Find-Ui $app -Id DClose }); Check 'closes normally' (Wait-For { (Get-Mine).Count -eq 0 })
    }
    'second' {
      # While a program asks about saving, the person opens it a second time. Answering the first must not cost them the second.
      $one = Start-Process $exe "saves `"$dir\one.txt`"" -PassThru; $app = Start-Tmn; Set-UiText (Wait-For { Find-Ui $app -Id Search }) $name
      Invoke-Ui (Wait-For { Find-Ui $app "End: $name" }); $null = Wait-For { Find-Ui $app 'Waiting for you' }
      $two = Start-Process $exe window -PassThru; Start-Sleep 3
      $null = Wait-For { [U]::Answer($one.Id, 6) }; Check 'the first one ends' ($one.WaitForExit(12000)); Check 'its file was finished' (Test-Path "$dir\one.txt")
      Start-Sleep 5; Check 'the second one is left alone' (-not $two.HasExited)
      Check-Soon 'and can still be ended' { $x = Find-Ui $app "End: $name"; $x -and $x.Current.IsEnabled }; $b = Find-Ui $app "End: $name"; if (-not $b) { "         (End now: $([bool](Find-Ui $app "End now: $name")), waiting: $([bool](Find-Ui $app 'Waiting for you')), row: $([bool](Find-Ui $app $name)), running: $((Get-Mine).Count))" }
      Invoke-Ui $b; Check 'when asked to' ($two.WaitForExit(8000))
    }
    'slow' {
      # Saving takes longer than TMN would normally wait. As long as it is writing, it is not cut off.
      $p = Start-Process $exe "slow `"$dir\slow.txt`"" -PassThru; $app = Start-Tmn; Set-UiText (Wait-For { Find-Ui $app -Id Search }) $name
      Invoke-Ui (Wait-For { Find-Ui $app "End: $name" }); $null = Wait-For { Find-Ui $app 'Waiting for you' }; $null = Wait-For { [U]::Answer($p.Id, 6) }
      $ok = $p.WaitForExit(25000); Check 'a slow save after a question ends' $ok; if (-not $ok) { "         (still asking: $([U]::Dialog($p.Id) -ne [IntPtr]::Zero), files: $((Get-ChildItem $dir -Filter slow* | ForEach-Object { "$($_.Name) $($_.Length)" }) -join ', '))" }; Check 'and is complete' (Test-Path "$dir\slow.txt")
      Start-Sleep 2; $p = Start-Process $exe "autosave `"$dir\auto.txt`"" -PassThru
      Invoke-Ui (Wait-For { $x = Find-Ui $app "End: $name"; if ($x -and $x.Current.IsEnabled) { $x } } 10)
      Check 'a slow save without a question ends' ($p.WaitForExit(25000)); Check 'and is complete too' (Test-Path "$dir\auto.txt")
    }
    'newer' {
      # An older copy is open. Starting a newer one must replace it, and starting the older one again must not.
      $env:TMN_AS = '0.9.0'; $old = Start-Tmn; $env:TMN_AS = $null; $app = $old
      $bin = $(if ($env:TMN_EXE) { $env:TMN_EXE } else { "$PSScriptRoot\..\bin\TMN.exe" })
      function Again { $env:TMN_INSTANCE = Split-Path $old.Dir -Leaf; $env:TMN_SETTINGS = $old.Dir; $env:TMN_ONLY = 'Tmn'; $p = Start-Process $bin -PassThru; $null = $p.Handle; $env:TMN_INSTANCE = $env:TMN_SETTINGS = $env:TMN_ONLY = $null; $p }
      Start-Sleep 3; $new = Again; Check-Soon 'the older copy makes way' { $old.HasExited }
      Check-Soon 'the newer one is open' { $new.Refresh(); -not $new.HasExited -and $new.MainWindowHandle -ne 0 }; Start-Sleep 2; Check 'and stays open' (-not $new.HasExited)
      $app = $new | Add-Member Dir $old.Dir -PassThru
      $env:TMN_AS = '0.9.0'; $back = Again; $env:TMN_AS = $null
      Check 'an older one hands over to it' ($back.WaitForExit(8000) -and -not $new.HasExited); if (-not $back.HasExited) { $back.Kill() }
    }
    'fence' {
      # The safety net under all of these tests: a test copy must not be able to end anything that isn't a test program.
      $other = "$dir\Bystander$PID.exe"; Copy-Item $exe $other; $o = Start-Process $other window -PassThru; $app = Start-Tmn; Set-UiText (Wait-For { Find-Ui $app -Id Search }) "Bystander$PID"
      $b = Wait-For { Find-Ui $app "End: Bystander$PID" }; Invoke-Ui $b; Start-Sleep 4; Check 'a test copy cannot end other programs' ($b -and -not $o.HasExited)
      if (-not $o.HasExited) { $o.Kill() }
    }
    'search' {
      $port = 41000 + $PID % 9000; $null = Start-Process $exe "listen $port"; $app = Start-Tmn; Start-Sleep 2; Shot 'main'
      Set-UiText (Wait-For { Find-Ui $app -Id Search }) ":$port"; Check 'finds a program by its port' (Wait-For { Find-Ui $app "End: $name" })
      $odd = "Tmn_odd _name & $PID"; Copy-Item $exe "$dir\$odd.exe"; $o = Start-Process "$dir\$odd.exe" sleep -PassThru
      try { Set-UiText (Wait-For { Find-Ui $app -Id Search }) "odd $PID"; $b = Wait-For { Find-Ui $app "End: $odd" } 10; Check 'says a name with underscores as it is' $b; if ($b) { Invoke-Ui $b; Check 'and ends that program' ($o.WaitForExit(8000)) } } finally { if (-not $o.HasExited) { $o.Kill() } }
      Set-UiText (Wait-For { Find-Ui $app -Id Search }) 'zzqqy'; Check 'says so when nothing matches' (Wait-For { Find-Ui $app 'Clear search' }); Shot 'empty'
      Set-UiText (Wait-For { Find-Ui $app -Id Search }) 'csrss'; Start-Sleep -Milliseconds 400
      Check 'never offers to end csrss' (($e = Find-Ui $app 'End: Client Server Runtime Process') -eq $null -or (-not $e.Current.IsEnabled -and $e.Current.BoundingRectangle.Width -in 0, [double]::PositiveInfinity, [double]::NegativeInfinity)); Shot 'locked'
    }
    'open' {
      # Opening a program that isn't running, and noticing that the desktop is gone (pretended: the real one is left alone).
      $env:TMN_NOSHELL = '1'; $app = Start-Tmn; $env:TMN_NOSHELL = $null
      Check 'offers to bring the desktop back' (Wait-For { Find-Ui $app 'Start them' } 15); Shot 'desktop'
      Set-UiText (Wait-For { Find-Ui $app -Id Search }) 'zzqqy'; $null = Wait-For { Find-Ui $app 'Clear search' }
      $b = Find-Ui $app -Id OpenTyped; Check 'offers to open only what exists' (-not $b -or $b.Current.IsOffscreen)
      Set-UiText (Find-Ui $app -Id Search) "`"$exe`" window"; $b = Wait-For { Find-Ui $app "Open $name.exe window" }; Check 'offers to open a program that is not running' $b; Shot 'offer'
      Invoke-Ui $b; Check 'opens it' (Wait-For { (Get-Mine).Count -eq 1 }); Check 'and clears the search' (Wait-For { (Find-Ui $app -Id Search).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq '' })
      Invoke-Ui (Wait-For { Find-Ui $app 'Open a program' }); $dlg = Wait-For { $d = [U]::Dialog($app.Id); if ($d -ne [IntPtr]::Zero) { $d } }; Check 'Open a program shows the Run window' $dlg
      if ($dlg) { [void][U]::SendMessage($dlg, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) }; Check 'which closes again' (Wait-For { [U]::Dialog($app.Id) -eq [IntPtr]::Zero })
    }
    'update' {
      # A private folder with an older TMN in it, and a download page on this PC that offers a newer one.
      $web = "$dir\web"; $mine = "$dir\app"; $port = 51000 + $PID % 9000; New-Item -ItemType Directory -Force $mine, "$web\latest\download", "$web\download\v7.7.7" | Out-Null
      $bin = $(if ($env:TMN_EXE) { $env:TMN_EXE } else { "$PSScriptRoot\..\bin\TMN.exe" }); $src = Get-Content "$PSScriptRoot\..\src\AssemblyInfo.cs" -Raw
      $real = [regex]::Match($src, 'FileVersion\("(\d+\.\d+\.\d+)').Groups[1].Value; $exe2 = "$mine\TMN.exe"; Copy-Item $bin $exe2
      function Publish($version, $file, [switch]$Wrong) {
        New-Item -ItemType Directory -Force "$web\download\v$version" | Out-Null; Copy-Item $file "$web\download\v$version\TMN.exe" -Force
        $hash = $(if ($Wrong) { '0' * 64 } else { (Get-FileHash $file).Hash }); "version=$version`nsha256=$hash`nsize=$((Get-Item $file).Length)`nnotes=Test notes." | Out-File "$web\latest\download\latest.txt" -Encoding ascii
      }
      function Hash { (Get-FileHash $exe2).Hash }
      $null = Start-Process $exe "serve `"$web`" $port"; $env:TMN_UPDATES = "http://127.0.0.1:$port"; $env:TMN_AS = '0.9.0'; $before = Hash
      # 1: a file that isn't what was promised
      Publish $real $bin -Wrong; $app = Start-Tmn -Exe $exe2
      Check 'tells about a newer version by itself' (Wait-For { Find-Ui $app "TMN $real is out. Test notes." } 15); Shot 'offer'
      Invoke-Ui (Wait-For { Find-Ui $app 'Update' }); Check 'refuses a file that was tampered with' (Wait-For { Find-Ui $app "The download isn$([char]0x2019)t the file that was published. Nothing was changed." } 15); Shot 'refused'
      Check 'and leaves everything as it was' ((Hash) -eq $before -and @(Get-ChildItem $mine).Count -eq 1 -and -not $app.HasExited)
      # 2: a new version that doesn't open, and one that opens once and then never again
      foreach ($kind in 'never', 'once') {
        $broken = "$dir\$kind.exe"; "[assembly:System.Reflection.AssemblyProduct(`"TMN`")][assembly:System.Reflection.AssemblyFileVersion(`"$real.0`")] static class X { static int Main(string[] a) { return `"$kind`" == `"once`" && a[0] == `"--check`" ? 0 : 1; } }" | Out-File "$dir\$kind.cs" -Encoding ascii
        $null = & "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo /out:$broken "$dir\$kind.cs"; Publish $real $broken
        Invoke-Ui (Wait-For { Find-Ui $app 'Try again' }); Start-Sleep 1; Check "keeps the old one when the new version opens $kind" (Wait-For { Find-Ui $app "TMN $real doesn$([char]0x2019)t open on this PC, so this version stays." } 30)
        Check 'with the old file in its place' (Wait-For { (Hash) -eq $before -and -not $app.HasExited -and @(Get-ChildItem $mine).Count -eq 1 })
      }
      # 3: a good one. A few extra bytes at the end make it a different file that works the same.
      $good = "$dir\good.exe"; Copy-Item $bin $good; [IO.File]::AppendAllText($good, 'newer'); Publish $real $good; $env:TMN_AS = $null
      Invoke-Ui (Wait-For { Find-Ui $app 'Try again' }); Check 'the older TMN makes way' ($app.WaitForExit(30000)); Check 'the new file is in its place' ((Hash) -eq (Get-FileHash $good).Hash)
      $new = Wait-For { Get-Process TMN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe2 -and $_.MainWindowHandle -ne 0 } }; Check 'and it is open' $new
      $app = $new | Add-Member Dir $app.Dir -PassThru | Add-Member Win ([Windows.Automation.AutomationElement]::FromHandle($new.MainWindowHandle)) -PassThru; $null = $app.Handle
      Check 'says so' (Wait-For { Find-Ui $app "TMN is now version $real." }); Shot 'updated'
      Check 'cleans up after itself' (Wait-For { @(Get-ChildItem $mine).Count -eq 1 } 20)
      # 4: asking by hand
      # The settings close when someone uses another window meanwhile, so open them as often as it takes.
      # On a busy PC the menu needs a while to open. Pressing again before it has would close it.
      function Ask { $script:presses = @(); $null = Wait-For { $b = Find-Any $app 'Check for updates'
          if ($b -and $b.Current.IsEnabled) { try { Press-Ui $b; $script:presses += 'check'; return $true } catch { $script:presses += 'lost' } }
          elseif (-not $b) { $s = Find-Ui $app 'Settings'; if ($s) { Press-Ui $s; $script:presses += 'settings'; $null = Wait-For { Find-Any $app 'Check for updates' } 6 } } } 30 }
      $asked = (Get-Date).ToUniversalTime(); Ask; $said = Wait-For { Find-Any $app 'This is the newest version.' } 15; Check 'says when there is nothing newer' $said
      if (-not $said) { "         (pressed $($script:presses -join ', '); lost: $([Hand]::Lost); asked $($asked.ToString('HH:mm:ss')), given up $((Get-Date).ToUniversalTime().ToString('HH:mm:ss')), settings open: $([bool](Find-Any $app 'Check for updates')), toast button: $([bool](Find-Ui $app 'Update')), page up: $((Get-Mine).Count), $((Get-Content "$($app.Dir)\settings.txt" | Where-Object { $_ -match 'look|told' }) -join ' '))" }
      Press-Ui (Find-Ui $app 'Settings'); Start-Sleep 1; Check 'and still says so when the settings open again' (Find-Any $app 'This is the newest version.')
      Get-Mine | Stop-Process -Force; Start-Sleep 1
      Ask; $said = Wait-For { Find-Any $app "Couldn$([char]0x2019)t reach the download page." } 25; Check 'says when it cannot look' $said; if (-not $said) { "         (settings open: $([bool](Find-Any $app 'Check for updates')))" }
    }
    'load' {
      # A program that keeps the processor busy and fills memory must show up beside the verdict, with an End button that works.
      $env:TMN_FACTS = 'free=2e9;size=5e11;days=23;saver=0;update=0'; $app = Start-Tmn; $env:TMN_FACTS = $null
      # Only a calm PC gets the facts. On a busy one there is something better to say.
      $calm = Wait-For { $t = Find-Ui $app -Id LoadTitle; if ($t -and $t.Current.Name -notmatch 'look') { $t.Current.Name } } 20
      if ($calm -like 'Nothing is slowing*') { Check 'says what else to check when nothing is busy' (Wait-For { (Find-Ui $app -Id LoadWork).Current.Name -like 'Drive C: is almost full*' }); Shot 'facts' } else { "         (not calm, so no facts: $calm)" }
      # Someone who looks at memory sees the processor as soon as that is the trouble. The order they chose stays.
      function Shows($like) { @((Find-Ui $app -Id List).FindAll('Descendants', (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::Text))) | Where-Object { $_.Current.Name -match $like }).Count -gt 2 }
      function Footer { (Find-Ui $app -Id Footer).Current.Name }
      Invoke-Ui (@($app.Win.FindAll('Descendants', (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::Button)))) | Where-Object { $_.Current.Name -like 'Memory, *' })[0]; Check 'the rows show the reading that was pressed' (Wait-For { Shows '^[\d.,]+ [MG]B$' } 10); $sorted = Footer
      $null = Start-Process $exe hog; $title = Wait-For { $t = Find-Ui $app -Id LoadTitle; if ($t -and $t.Current.Name -notmatch 'look') { $t } } 20
      Check 'says in words how the PC is doing' $title; if ($title) { "         ($($title.Current.Name))" }
      function Beside { $all = @($app.Win.FindAll('Descendants', $mine)); $edge = (Find-Ui $app -Id LoadTitle).Current.BoundingRectangle.X; $all | Where-Object { $_.Current.BoundingRectangle.X -gt $edge -and -not [double]::IsInfinity($_.Current.BoundingRectangle.X) } | Select-Object -First 1 }
      $mine = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), "End: $name"
      $b = Wait-For { Beside } 30; Check 'names the program that uses the most' $b; Shot 'hog'
      Check 'the rows show what is short' (Wait-For { Shows '^\d+%$' } 10); Check 'and are still sorted as before' ($sorted -match 'memory' -and (Footer) -eq $sorted)
      if ($b) { Invoke-Ui (Wait-For { Beside } 30); Check 'End beside it ends it' (Wait-For { (Get-Mine).Count -eq 0 } 10); $after = Wait-For { $t = Find-Ui $app -Id LoadAfter; if ($t -and $t.Current.Name) { $t } } 30; if ($after) { "         ($($after.Current.Name))" }; Check 'and says whether it helped' ($after -and $after.Current.Name -like "*After ending $name*"); Check 'and it leaves the list' (Wait-For { -not (Beside) } 25); Shot 'after' }
    }
    'back' {
      # A made-up week, with a video export between 14:00 and 15:12 every day. The chart is a slider over the minutes of the day.
      $dir = "$env:TEMP\tmn-ui\b$([Guid]::NewGuid().ToString('N').Substring(0,6))"; New-Item -ItemType Directory -Force $dir | Out-Null; & "$PSScriptRoot\..\build\tests\Tests-x64.exe" make-past $dir
      $null = Wait-For { (Get-ChildItem $dir -Filter past-*.dat).Count -ge 6 } 30; Start-Sleep 1
      $app = Start-Tmn -Dir $dir; Invoke-Ui (Wait-For { Find-Ui $app 'Performance' })
      function Chart { Wait-For { Find-Ui $app -Id PastChart } }; function Go-To([int]$minute) { (Chart).GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern).SetValue($minute) }
      function Then-Has($n) { $l = Find-Ui $app $n; $l -and (Find-Ui $app -Id ThenTitle) }
      Check 'shows today, up to now' (Wait-For { (Find-Ui $app -Id ThenTitle).Current.Name -match '^Today at ' } 20)
      Invoke-Ui (Wait-For { Find-Ui $app 'Yesterday' }); Start-Sleep 1; Go-To 870
      Check 'a click on a moment says what was running then' (Wait-For { (Find-Ui $app -Id ThenTitle).Current.Name -match '^Yesterday at ' -and (Then-Has 'My video export') } 15); Shot 'then'
      Check 'with the numbers of that moment' ((Find-Ui $app -Id ThenText).Current.Name -match '^Processor [6-9]\d%, memory \d\d%')
      Go-To 60; Check 'a night without TMN is a gap, not a zero' (Wait-For { (Find-Ui $app -Id ThenText).Current.Name -match 'watching at that moment' })
      Go-To 600; Check 'another moment, other programs' (Wait-For { (Then-Has 'My browser') -and -not (Find-Ui $app 'My video export') })
      Check 'the memory list is there' (Wait-For { Find-Ui $app 'Windows itself and drivers' })
      # What it saw itself is written when it closes.
      $before = (Get-ChildItem $dir -Filter past-*.dat | Measure-Object Length -Sum).Sum; Start-Sleep 62; Invoke-Ui (Find-Ui $app 'Forget all of it')
      Check 'forgets when asked' (Wait-For { (Get-ChildItem $dir -Filter past-*.dat).Count -eq 0 -and (Find-Ui $app -Id PastNone).Current.Name -match '^Nothing yet' } 10)
      Start-Sleep 5; [void]$app.CloseMainWindow(); Check 'and writes down what it sees from then on' ($app.WaitForExit(10000) -and @(Get-ChildItem $dir -Filter past-*.dat).Count -ge 1)
    }
    'past' {
      # A test program that really stops responding for a while must still be there when it has passed, with End for as long as it runs.
      # Windows gives a window five seconds before it calls it stuck, and TMN wants to see that for another five.
      function Stuck { $h = Start-Process $exe hang -PassThru; Start-Sleep 22; $h.Kill(); [void]$h.WaitForExit(5000) }
      $app = Start-Tmn; Invoke-Ui (Wait-For { Find-Ui $app 'Performance' }); Check 'says that nothing happened yet' (Wait-For { (Find-Ui $app -Id SlowNone).Current.Name -match '^Nothing has slowed this PC down since TMN began watching at ' })
      Stuck; $was = "$name was not responding for "; function Entries { @($app.Win.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) | Where-Object { "$($_.Current.Name)".StartsWith($was) }) }
      Check-Soon 'remembers a program that was stuck' { (Entries).Count -eq 1 }; Check 'says that it no longer runs' (Wait-For { Find-Ui $app 'Not running now' } 30); Shot 'one'
      # It runs again: the same entry can end it.
      $null = Start-Process $exe family; $b = Wait-For { Find-Ui $app "End: $name" } 20; Check 'offers End when it runs' $b
      if ($b) { Invoke-Ui $b; Check 'which ends all of it' (Wait-For { (Get-Mine).Count -eq 0 } 15) }
      # Minimized, TMN looks less often but goes on watching.
      $look = $app.Win.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern); $look.SetWindowVisualState('Minimized'); Start-Sleep 7
      Stuck; Start-Sleep 11; $look.SetWindowVisualState('Normal'); Check-Soon 'watches while it is minimized' { (Entries).Count -eq 2 }; Shot 'two'
      Invoke-Ui (Find-Ui $app 'Programs'); $e = Wait-For { $x = Find-Ui $app -Id EarlierButton; if ($x -and -not $x.Current.IsOffscreen) { $x } } 25; Check 'points to it beside the verdict' $e
      if ($e) { Invoke-Ui $e; Check 'and leads there' (Wait-For { $k = Find-Ui $app -Id KeepButton; $k -and -not $k.Current.IsOffscreen }) }
      $file = "$($app.Dir)\slowdowns.txt"; Check 'keeps them for next time' ((Get-Content $file | Where-Object { $_ -match '^S\tStuck' }).Count -eq 2)
      Press-Ui (Find-Ui $app -Id KeepButton); $keep = Wait-For { Find-Any $app 'Keep watching after I close the window' }; Invoke-Ui $keep; Check 'can keep watching when the window is closed' (Wait-For { (Get-Content "$($app.Dir)\settings.txt") -contains 'tray=1' })
      Invoke-Ui $keep; Check 'and stops that again' (Wait-For { (Get-Content "$($app.Dir)\settings.txt") -contains 'tray=0' })
      Invoke-Ui (Find-Ui $app 'Clear the list'); Check 'forgets when asked' (Wait-For { (Entries).Count -eq 0 -and -not ((Get-Content $file) -match '^[SP]\t') })
    }
    'alarm' {
      # Busy for a while with nobody looking. Something else on this PC may be busier for a moment, and TMN rightly doesn't name the test then: hence the long wait. The message goes to a file: a test must not talk to the person at the PC.
      $env:TMN_ALARM = '15'; $app = Start-Tmn; $env:TMN_ALARM = $null; $said = "$($app.Dir)\alarm.txt"
      $m = @(1..([Environment]::ProcessorCount) | ForEach-Object { $p = Start-Process $exe burn -PassThru; $p.PriorityClass = 'Idle'; $p })
      Start-Sleep 40; Check 'says nothing while its window is open' (-not (Test-Path $said))
      $look = $app.Win.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern); $look.SetWindowVisualState('Minimized')
      Check 'tells when nobody is looking' (Wait-For { Test-Path $said } 90); if (Test-Path $said) { "         ($(Get-Content $said))" } else { $all = ($m | ForEach-Object { $_.Refresh(); $_.TotalProcessorTime.TotalSeconds } | Measure-Object -Sum).Sum; $t = ((Get-Date) - $m[0].StartTime).TotalSeconds * [Environment]::ProcessorCount; "         (the test programs got $([int](100 * $all / $t))% of the processor; TMN wrote: $((Get-Content "$($app.Dir)\slowdowns.txt" -ErrorAction SilentlyContinue) -join ' / '))" }
      Check 'names the program' ((Get-Content $said -ErrorAction SilentlyContinue) -match "^$name keeps the processor busy\|\d+% of the processor for "); Start-Sleep 15
      Check 'and only once' (@(Get-Content $said -ErrorAction SilentlyContinue).Count -eq 1); $m | ForEach-Object { $_.Kill() }; $look.SetWindowVisualState('Normal')
      Press-Ui (Wait-For { Find-Ui $app 'Settings' }); Start-Sleep 1; $sw = Wait-For { Find-Any $app 'Tell me what slows the PC down' }; Check 'can be switched off' $sw; if ($sw) { Invoke-Ui $sw }
      Check 'and remembers that' (Wait-For { (Get-Content "$($app.Dir)\settings.txt") -contains 'alarm=0' })
    }
    'weight' {
      # TMN must stay light. These limits are the promise: raise one only for a very good reason. It runs alone, so the numbers mean something.
      $app = Start-Tmn; Start-Sleep 15
      function Weigh([int]$sec) { $app.Refresh(); $a = $app.TotalProcessorTime.TotalMilliseconds; Start-Sleep $sec; $app.Refresh(); $c = ($app.TotalProcessorTime.TotalMilliseconds - $a) / ($sec * 10) / [Environment]::ProcessorCount
        @{ Cpu = $c; Mem = (Get-CimInstance Win32_PerfRawData_PerfProc_Process -Filter "IDProcess=$($app.Id)").WorkingSetPrivate / 1MB } }
      $w = Weigh 20; $said = '{0:0.00}% of the processor, {1:0.0} MB' -f $w.Cpu, $w.Mem; Check "open: $said" ($w.Cpu -lt 1 -and $w.Mem -lt 45); Check 'goes first while it is open' ("$($app.PriorityClass)" -eq 'High')
      $look = $app.Win.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern); $look.SetWindowVisualState('Minimized')
      # The look for new startup programs costs about a second of processor time, a minute after opening and then every six hours. What counts is what is left after it.
      Check 'looks what is new at startup' (Wait-For { Test-Path "$($app.Dir)\startup.txt" } 90); Start-Sleep 15
      $w = Weigh 30; $said = '{0:0.00}% of the processor, {1:0.0} MB' -f $w.Cpu, $w.Mem; Check "minimized: $said" ($w.Cpu -lt .15 -and $w.Mem -lt 25); Check 'and waits its turn while minimized' ("$($app.PriorityClass)" -eq 'Normal')
      $look.SetWindowVisualState('Normal'); Check-Soon 'comes back at once' { $t = Find-Ui $app -Id Search; $t -and -not $t.Current.IsOffscreen }; Check-Soon 'and goes first again' { $app.Refresh(); "$($app.PriorityClass)" -eq 'High' }
      # Beside programs that take everything, TMN must still open quickly. Six of them share two processors with it; the PC keeps the rest.
      if ([Environment]::ProcessorCount -ge 4) {
        $m = @(1..6 | ForEach-Object { $p = Start-Process $exe burn -PassThru; $p.ProcessorAffinity = [IntPtr]3; $p }); $me = Get-Process -Id $PID; $mask = $me.ProcessorAffinity
        try {
          $me.ProcessorAffinity = [IntPtr]3; $me.PriorityClass = 'High'; $t = [Diagnostics.Stopwatch]::StartNew(); $two = Start-Tmn; $me.ProcessorAffinity = $mask
          $row = Wait-For { (Find-Ui $two -Id List).FindFirst('Children', [Windows.Automation.Condition]::TrueCondition) } 40; $sec = $t.Elapsed.TotalSeconds
          Check ('opens beside heavy programs in {0:0.0} s' -f $sec) ($row -and $two.ProcessorAffinity -eq 3 -and $sec -lt 6)
        } finally { $me.ProcessorAffinity = $mask; $me.PriorityClass = 'Normal'; $m | ForEach-Object { $_.Kill() }; if ($two -and -not $two.HasExited) { $two.Kill() } }
      }
    }
    'pace' {
      # A program that hogs the PC is slowed down, stays open, and gets back exactly what it had.
      $hog = Start-Process $exe burn -PassThru; $hog.PriorityClass = 'BelowNormal'; $mask = [long]$hog.ProcessorAffinity
      function Slow { $hog.Refresh(); "$($hog.PriorityClass)" -eq 'Idle' -and [long]$hog.ProcessorAffinity -ne $mask }
      function Full { $hog.Refresh(); "$($hog.PriorityClass)" -eq 'BelowNormal' -and [long]$hog.ProcessorAffinity -eq $mask }
      $app = Start-Tmn; Set-UiText (Wait-For { Find-Ui $app -Id Search }) $name; Invoke-Ui (Wait-For { Find-Ui $app $name })
      Invoke-Ui (Wait-For { Find-Ui $app -Id DSlow }); Check 'slows it down' (Wait-For { Slow }); Check 'says so in the list' (Wait-For { Find-Ui $app 'Slowed down' }); Shot 'slowed'
      Invoke-Ui (Wait-For { Find-Ui $app 'Undo' }); Check 'undo puts it back' (Wait-For { Full }); Check-Soon 'and the list no longer says it' { -not (Find-Ui $app 'Slowed down') }
      Invoke-Ui (Wait-For { Find-Ui $app -Id DSlow }); $null = Wait-For { Slow }; Invoke-Ui (Wait-For { Find-Ui $app -Id DAlways })
      $file = "$($app.Dir)\slowed.txt"; Check 'remembers it for every time' (Wait-For { (Get-Content $file) -match "^H\t.*\t1\t" })
      # Closed and opened again, TMN still knows how to put it back.
      [void]$app.CloseMainWindow(); [void]$app.WaitForExit(15000); Check 'it stays slow without TMN' (Slow)
      $app = Start-Tmn -Dir $app.Dir; Invoke-Ui (Wait-For { Find-Ui $app 'Performance' }); Check 'the Performance page lists it' (Wait-For { Find-Ui $app 'Slowed down now' } 20); Shot 'page'
      $hog.Kill(); [void]$hog.WaitForExit(5000); Check 'also when it is closed' (Wait-For { Find-Ui $app 'Not running now' } 20)
      $hog = Start-Process $exe burn -PassThru; $hog.PriorityClass = 'BelowNormal'; Check 'slows it down when it opens again' (Wait-For { Slow } 20)
      $b = Wait-For { Find-Ui $app "Full speed: $name" } 20; Check 'offers full speed there' $b; if ($b) { Invoke-Ui $b }
      Check 'which works' (Wait-For { $hog.Refresh(); "$($hog.PriorityClass)" -ne 'Idle' -and [long]$hog.ProcessorAffinity -eq $mask }); Check 'and forgets it' (Wait-For { -not (Test-Path $file) })
      $hog.Kill()
    }
    'optimize' {
      # Five programs of our own: one that is needed, and four in its way.
      $keep = "TmnKeep$PID"; $away = @{}; foreach ($n in "TmnKeep$PID", "TmnBack$PID", "TmnWin$PID", "TmnAsk$PID", "TmnText$PID") { Copy-Item $exe "$dir\$n.exe" }
      function Up($n) { @(Get-Process "Tmn$n$PID" -ErrorAction SilentlyContinue).Count }
      function Line($n) { $c = New-Object Windows.Automation.AndCondition (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), "Tmn$n$PID"), (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::CheckBox)); $app.Win.FindFirst('Descendants', $c) }
      function On($n) { $l = Line $n; if ($l) { "$($l.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)" } }
      $file = "$dir\TmnBack.saved"
      foreach ($x in @('Keep', 'window'), @('Back', "tray `"$file`" big"), @('Win', 'window big'), @('Ask', 'dialog big'), @('Text', 'unsaved big')) { $null = Start-Process "$dir\Tmn$($x[0])$PID.exe" $x[1] }
      try {
        $app = Start-Tmn; Invoke-Ui (Wait-For { Find-Ui $app 'Optimize' })
        $pill = Wait-For { Find-Ui $app "Need $keep" } 15; Check 'offers the open programs to choose from' $pill; Check 'nothing is listed before one is chosen' (-not (Line 'Win')); Shot 'choose'
        Invoke-Ui $pill; $null = Wait-For { Line 'Win' } 15
        Check 'would close the others' ((On 'Win') -eq 'On' -and (On 'Back') -eq 'On' -and (On 'Ask') -eq 'On'); Check 'but not one with unsaved work' ((On 'Text') -eq 'Off'); Check 'and never lists the chosen one' (-not (Line 'Keep'))
        Check 'says what that frees' (Wait-For { (Find-Ui $app -Id OptSum).Current.Name -match '^Closing 3 programs frees ' }); "         ($((Find-Ui $app -Id OptSum).Current.Name))"; Shot 'plan'
        Invoke-Ui (Line 'Win'); Check 'leaves one open when told to' (Wait-For { (On 'Win') -eq 'Off' -and (Find-Ui $app -Id OptSum).Current.Name -match '^Closing 2' })
        Invoke-Ui (Find-Ui $app 'Programs'); Invoke-Ui (Find-Ui $app 'Optimize'); Check 'and remembers it' (Wait-For { (On 'Win') -eq 'Off' -and (On 'Back') -eq 'On' } 10)
        Invoke-Ui (Line 'Win'); $null = Wait-For { (On 'Win') -eq 'On' }; Press-Ui (Find-Ui $app -Id OptButton)
        Check-Soon 'closes them' { (Up 'Win') -eq 0 -and (Up 'Back') -eq 0 }; Check 'one without a window could save first' (Test-Path $file)
        Check 'the one that is needed and the unsaved one stay' ((Up 'Keep') -eq 1 -and (Up 'Text') -eq 1)
        Check-Soon 'waits for the one that asks' { (Find-Ui $app "Show window: Tmn$('Ask')$PID") -and (Up 'Ask') -eq 1 }; Shot 'waiting'
        Check-Soon 'says that the mode is on' { (Find-Ui $app -Id OptOnTitle).Current.Name -eq "Optimized for $keep" -and (Find-Ui $app -Id OptOnText).Current.Name -match 'Closed 2 programs' }
        # Closing TMN in the middle must not lose what was closed.
        [void]$app.CloseMainWindow(); $null = $app.WaitForExit(15000); $app = Start-Tmn -Dir $app.Dir; Invoke-Ui (Wait-For { Find-Ui $app 'Optimize' })
        $one = Wait-For { Find-Ui $app "Open again: TmnWin$PID" } 15; Check 'still knows it after TMN was closed' $one; Shot 'on'
        Press-Ui $one; Check-Soon 'opens one again' { (Up 'Win') -eq 1 }; Check 'and only that one' ((Up 'Back') -eq 0)
        # When the program it was all for closes, TMN offers to bring the rest back.
        Start-Sleep 3; Get-Process $keep | Stop-Process -Force; $b = Wait-For { $x = Find-Ui $app -Id ToastAction; if ($x -and $x.Current.Name -eq 'Bring everything back') { $x } } 45; Check 'offers to bring everything back when it is no longer needed' $b
        if (-not $b) { $b = Find-Ui $app -Id BackButton }; Press-Ui $b; Check-Soon 'brings everything back' { (Up 'Back') -eq 1 -and (Up 'Win') -eq 1 }
        Check 'and is off again' (Wait-For { Find-Ui $app "Need TmnWin$PID" } 15); Shot 'back'
      } finally { 'Keep', 'Back', 'Win', 'Ask', 'Text' | ForEach-Object { Get-Process "Tmn$_$PID" -ErrorAction SilentlyContinue | Where-Object Path -like "$dir\*" | Stop-Process -Force } }
    }
    'room' {
      # The awkward moments of Optimize: changing one's mind, and a needed program that closes while nobody looks at TMN.
      foreach ($n in 'Keep', 'Back', 'Ask') { Copy-Item $exe "$dir\Tmn$n$PID.exe" }
      function Up($n) { @(Get-Process "Tmn$n$PID" -ErrorAction SilentlyContinue).Count }
      function Go { Invoke-Ui (Wait-For { Find-Ui $app 'Optimize' }); $null = Wait-For { Find-Ui $app "Need TmnKeep$PID" } 15; $n = Find-Ui $app "Need TmnKeep$PID"; if ($n.Current.HelpText -ne 'Chosen') { Invoke-Ui $n }; $null = Wait-For { Find-Ui $app "TmnBack$PID" } 15; Press-Ui (Find-Ui $app -Id OptButton) }
      function Title { $t = Find-Ui $app -Id OptOnTitle; if ($t) { $t.Current.Name } }
      function Look($state) { $app.Win.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState($state) }
      try {
        foreach ($x in @('Keep', 'window'), @('Back', 'memory'), @('Ask', 'dialog big')) { $null = Start-Process "$dir\Tmn$($x[0])$PID.exe" $x[1] }
        $app = Start-Tmn; Go; $null = Wait-For { Find-Ui $app "Show window: TmnAsk$PID" } 25; $null = Wait-For { (Up 'Back') -eq 0 } 25
        $b = Wait-For { $x = Find-Ui $app -Id BackButton; if ($x -and $x.Current.IsEnabled) { $x } } 30; Press-Ui $b; Check-Soon 'can be taken back while a program is still asking' { (Up 'Back') -eq 1 -and (Find-Ui $app "Need TmnKeep$PID") }
        if ((Up 'Back') -ne 1) { "         (Back $(Up 'Back'), title $(Title), $((Find-Ui $app -Id ToastText).Current.Name))" }; Start-Sleep 14; Check 'and then leaves that program alone' ((Up 'Ask') -eq 1); Get-Process "TmnAsk$PID" | Stop-Process -Force
        # Nobody looks at TMN when the needed program closes.
        Start-Sleep 2; Go; Check-Soon 'makes room again' { (Up 'Back') -eq 0 -and (Title) -eq "Optimized for TmnKeep$PID" }; $null = Wait-For { $x = Find-Ui $app -Id BackButton; $x -and $x.Current.IsEnabled } 30
        "         ($(Title); $((Find-Ui $app -Id OptSum).Current.Name); Back $(Up 'Back'))"; Shot 'again'; Start-Sleep 3; Look 'Minimized'; Get-Process "TmnKeep$PID" | Stop-Process -Force; Start-Sleep 70; Check 'opens nothing by itself unless told to' ((Up 'Back') -eq 0); Look 'Normal'
        $b = Wait-For { $x = Find-Ui $app -Id ToastAction; if ($x -and $x.Current.Name -eq 'Bring everything back') { $x } } 25; Check 'offers it once someone looks at TMN again' $b
        # The same after TMN was closed and opened.
        [void]$app.CloseMainWindow(); $null = $app.WaitForExit(15000); $app = Start-Tmn -Dir $app.Dir
        $b = Wait-For { $x = Find-Ui $app -Id ToastAction; if ($x -and $x.Current.Name -eq 'Bring everything back') { $x } } 45; Check 'and after TMN was closed and opened' $b
        if ($b) { Press-Ui $b }; Check-Soon 'which brings it back' { (Up 'Back') -eq 1 }
      } finally { 'Keep', 'Back', 'Ask' | ForEach-Object { Get-Process "Tmn$_$PID" -ErrorAction SilentlyContinue | Where-Object Path -like "$dir\*" | Stop-Process -Force } }
    }
    'setups' {
      # A saved setup that starts with its program while TMN is minimized, can be stopped, and ends with it.
      foreach ($n in 'Keep', 'Back', 'Win') { Copy-Item $exe "$dir\Tmn$n$PID.exe" }
      function Up($n) { @(Get-Process "Tmn$n$PID" -ErrorAction SilentlyContinue).Count }
      function Seen($n) { $x = Find-Ui $app $n; $x -and -not $x.Current.IsOffscreen }
      function Run($n, $how) { $null = Start-Process "$dir\Tmn$n$PID.exe" $how }
      function Gone($n) { Get-Process "Tmn$n$PID" -ErrorAction SilentlyContinue | Stop-Process -Force }
      function Look($state) { $app.Win.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState($state) }
      try {
        Run 'Keep' 'window'; Run 'Back' 'memory'; Run 'Win' 'window big'; $app = Start-Tmn; Invoke-Ui (Wait-For { Find-Ui $app 'Optimize' })
        Check 'shows no setups before there are any' (-not (Seen 'Your setups')); Invoke-Ui (Wait-For { Find-Ui $app "Need TmnKeep$PID" } 15); $b = Wait-For { Find-Ui $app 'Save as a setup' } 15; Check 'offers to save the choice' $b
        Invoke-Ui $b; $t = Wait-For { Find-Ui $app -Id SetupName }; Check 'suggests a name' ($t.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq "TmnKeep$PID"); Set-UiText $t 'Evening'; Shot 'naming'; Invoke-Ui (Find-Ui $app 'Save the setup')
        $sw = Wait-For { Find-Ui $app 'Start by itself: Evening' }; Check 'keeps it, switched off' ($sw -and "$($sw.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)" -eq 'Off'); Check 'and offers no second one' (Wait-For { -not (Seen 'Save as a setup') })
        Invoke-Ui $sw; Check 'says when it works' (Wait-For { Find-Ui $app 'Keep TMN running after I close it' }); Shot 'saved'; Start-Sleep 3; Check 'an open program starts nothing' ((Up 'Back') -eq 1 -and -not (Find-Any $app 'Not now'))
        Look 'Minimized'; Gone 'Keep'; Start-Sleep 28; Run 'Keep' 'window'; $no = Wait-For { Find-Any $app 'Not now' } 25; Check 'asks when its program opens, also while minimized' $no
        if ($Shots) { $h = [Windows.Automation.AutomationElement]::RootElement.FindFirst('Children', (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), 'TMN: Evening')); if ($h) { Save-Shot ([pscustomobject]@{ MainWindowHandle = [IntPtr]$h.Current.NativeWindowHandle }) "$Shots\setups-notice.png" } }
        Press-Ui $no; Start-Sleep 20; Check 'not now means not now' ((Up 'Back') -eq 1 -and (Up 'Win') -eq 1 -and -not (Find-Any $app 'Not now'))
        Gone 'Keep'; Start-Sleep 28; Run 'Keep' 'window'; $null = Wait-For { Find-Any $app 'Not now' } 25; Check 'waits before it closes anything' ((Up 'Back') -eq 1); $s = [Diagnostics.Stopwatch]::StartNew()
        Check 'closes the others when the time is up' (Wait-For { (Up 'Back') -eq 0 -and (Up 'Win') -eq 0 } 45); "         (after $([int]$s.Elapsed.TotalSeconds) s)"; Check 'and not its own program' ((Up 'Keep') -eq 1)
        Start-Sleep 8; Gone 'Keep'; Check 'brings everything back when its program closes' (Wait-For { (Up 'Back') -eq 1 -and (Up 'Win') -eq 1 } 60)
        Start-Sleep 5; Look 'Normal'; Check 'and is over' (Wait-For { Seen 'Your setups' } 15)
        # By hand, with one program that something opens again at once.
        Run 'Keep' 'window'; Invoke-Ui (Wait-For { Find-Any $app 'Not now' } 30); $c = Wait-For { Find-Ui $app 'Choose: Evening' }; Invoke-Ui $c; $null = Wait-For { Find-Ui $app "TmnBack$PID" } 15; Press-Ui (Find-Ui $app -Id OptButton)
        $null = Wait-For { (Up 'Back') -eq 0 } 25; Start-Sleep 3; Run 'Back' 'memory'; Check 'says what it freed' (Wait-For { (Find-Ui $app -Id OptGain).Current.Name -match '^Freed .* of memory' } 25); "         ($((Find-Ui $app -Id OptGain).Current.Name))"; Shot 'gained'
        $will = "Was open again within a minute. TMN won$([char]0x2019)t suggest it next time"; Check 'says what gained nothing' (Wait-For { Find-Ui $app $will } 75); "         ($((Find-Ui $app -Id OptGain).Current.Name) | $((Find-Ui $app -Id OptOnText).Current.Name))"; Shot 'judged'
        Press-Ui (Find-Ui $app -Id BackButton); $null = Wait-For { Find-Ui $app 'Your setups' } 30; $l = Wait-For { Find-Ui $app "Was open again within a minute the last time, so closing it gained nothing." } 25; Check 'and leaves it open the next time' $l; Shot 'learned'
        Invoke-Ui (Find-Ui $app 'Remove: Evening'); Check 'a setup can be removed' (Wait-For { -not (Seen 'Your setups') }); Invoke-Ui (Wait-For { Find-Ui $app 'Undo' }); Check 'and put back' (Wait-For { Seen 'Your setups' })
      } finally { 'Keep', 'Back', 'Win' | ForEach-Object { Get-Process "Tmn$_$PID" -ErrorAction SilentlyContinue | Where-Object Path -like "$dir\*" | Stop-Process -Force } }
    }
    'startup' {
      # A startup entry of our own, a sign-in that is only pretended, and switches that touch nothing else.
      $run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'; $ok = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'; $once = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce'
      function State { $v = (Get-ItemProperty $ok -ErrorAction SilentlyContinue).$name; if ($v) { $v[0] } }
      function Switch-Of($n) { $c = New-Object Windows.Automation.AndCondition (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $n), (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::CheckBox)); $app.Win.FindFirst('Descendants', $c) }
      New-ItemProperty $run $name -Value "`"$exe`" hog" | Out-Null
      try {
        $env:TMN_SIGNIN = (Get-Date).ToString('s'); $env:TMN_MEASURE = '40'; $env:TMN_NEWS = '10'; $null = Start-Process $exe hog; $app = Start-Tmn; $env:TMN_SIGNIN = $env:TMN_MEASURE = $env:TMN_NEWS = $null
        Invoke-Ui (Wait-For { Find-Ui $app 'Startup' }); $sw = Wait-For { Switch-Of $name } 25; Check 'lists a startup program' $sw
        Check 'says that it is measuring' (Wait-For { (Find-Ui $app -Id MeasureText).Current.Name -match 'is measuring' })
        $cost = [Diagnostics.Stopwatch]::StartNew(); Check 'shows what it cost' (Wait-For { $s = Switch-Of $name; $s -and $s.Current.HelpText -match 'At sign-in: .* (s|min) of processor time' } 60); $sw = Switch-Of $name; "         (after $([int]$cost.Elapsed.TotalSeconds) s: $($sw.Current.HelpText) | $((Find-Ui $app -Id MeasureText).Current.Name) | test program used $([math]::Round((Get-Mine | Measure-Object CPU -Sum).Sum, 1)) s)"; Check 'says that it slows startup' (Find-Ui $app 'Slows your sign-in'); Shot 'measured'
        Invoke-Ui $sw; Check 'switches it off' (Wait-For { (State) -eq 3 }); Check 'says so' (Wait-For { Find-Ui $app "$name won$([char]0x2019)t start by itself any more." })
        Invoke-Ui (Wait-For { Find-Ui $app 'Undo' }); Check 'and takes it back' (Wait-For { (State) -eq 2 })
        # What it recommends, and what the next sign-in without it shows.
        $tip = Wait-For { $b = Find-Ui $app -Id StartupTipButton; if ($b -and $b.Current.Name -eq 'Switch it off') { $b } } 15; Check 'recommends what slows startup' $tip; Shot 'recommends'
        if ($tip) { Press-Ui $tip; Check 'switches it off with one press' (Wait-For { (State) -eq 3 }); Check 'says what to do next' (Wait-For { (Find-Ui $app -Id StartupTip).Current.Name -match '^Switched off since then: .*Measure again' }); Invoke-Ui (Wait-For { Find-Ui $app 'Undo' }); $null = Wait-For { (State) -eq 2 } }
        $f = Get-ChildItem $app.Dir -Recurse -Filter signin.txt | Select-Object -First 1; $r = @(Get-Content $f.FullName -Encoding UTF8); Check 'remembers when the PC was ready, and what was on' (($r -match '^pc\t') -and ($r -match "^on\t.*$name"))
        # The same sign-in as if it had been slower and with one program more: the page has to say what was won.
        $r | ForEach-Object { if ($_ -match '^pc\t') { "pc`t95`t$($_.Split("`t")[2])"; "on`tTmnGoneNow" } else { $_ } } | Set-Content (Join-Path $f.DirectoryName 'signin-before.txt') -Encoding UTF8
        $r | ForEach-Object { if ($_ -match '^pc\t') { "pc`t61`t$($_.Split("`t")[2])" } else { $_ } } | Set-Content $f.FullName -Encoding UTF8
        Invoke-Ui (Find-Ui $app 'Programs'); Invoke-Ui (Find-Ui $app 'Startup'); Check 'shows the time that was won' (Wait-For { (Find-Ui $app -Id StartupWon).Current.Name -match ' sooner than before$' } 15); "         ($((Find-Ui $app -Id StartupWon).Current.Name) | $((Find-Ui $app -Id StartupTip).Current.Name))"; Shot 'won'
        # The same switch stands beside the program itself.
        Invoke-Ui (Find-Ui $app 'Programs'); Set-UiText (Wait-For { Find-Ui $app -Id Search }) $name; Invoke-Ui (Wait-For { Find-Ui $app $name })
        $side = Wait-For { Find-Ui $app -Id DStartSwitch } 15; Check 'the side panel says that it starts by itself' $side; Shot 'side'
        if ($side) { Invoke-Ui $side; Check 'and can switch it off there' (Wait-For { (State) -eq 3 }); Invoke-Ui (Wait-For { Find-Ui $app 'Undo' }); Check 'and back on' (Wait-For { (State) -eq 2 }) }
        Invoke-Ui (Find-Ui $app 'Startup'); $null = Wait-For { Switch-Of $name } 25
        # One program that starts in two ways, one of them already off: switching the program off and on must leave that one alone.
        $two = "TmnTwo$PID"; $twoExe = "$dir\$two.exe"
        Add-Type -TypeDefinition "[assembly: System.Reflection.AssemblyProduct(`"$two`")] public static class P { public static void Main() { } }" -OutputAssembly $twoExe -OutputType ConsoleApplication
        function Two($n) { $v = (Get-ItemProperty $ok -ErrorAction SilentlyContinue)."$two-$n"; if ($v) { $v[0] } }
        foreach ($n in 'a', 'b') { New-ItemProperty $run "$two-$n" -Value "`"$twoExe`" $n" | Out-Null }; New-ItemProperty $ok "$two-b" -PropertyType Binary -Value ([byte[]](3,0,0,0,0,0,0,0,0,0,0,0)) | Out-Null
        New-ItemProperty $run "$name-3" -Value 'cmd /c start "" "C:\TmnNothing\app.exe"' | Out-Null   # used to take the whole page down
        Invoke-Ui (Find-Ui $app 'Programs'); Invoke-Ui (Find-Ui $app 'Startup'); Check 'lists an entry that is not a plain file name' (Wait-For { Switch-Of "$name-3" } 15)
        $sw = Wait-For { Switch-Of $two }; Check 'shows two ways as one program' ($sw -and (Find-Ui $app "Ways $two starts"))
        Invoke-Ui $sw; $was = Wait-For { (Two 'a') -eq 3 }; Start-Sleep 1; Invoke-Ui (Switch-Of $two); Check 'off and on again leaves alone what was off before' ($was -and (Wait-For { (Two 'a') -eq 2 }) -and (Two 'b') -eq 3)
        # Something adds itself while TMN is open.
        Invoke-Ui (Find-Ui $app 'Programs'); New-ItemProperty $run "$name-new" -Value "`"$dir\TmnNew$PID.exe`"" | Out-Null
        Check 'tells about a program that added itself' (Wait-For { Find-Ui $app "$name-new now starts by itself." } 40)
        Invoke-Ui (Wait-For { Find-Ui $app 'Show' }); Check 'and marks it on the page' (Wait-For { $s = Switch-Of "$name-new"; $s -and $s.Current.HelpText -match '^New, first seen today' } 15); Check 'but not what was there before' (($old = Switch-Of $name) -and $old.Current.HelpText -notmatch 'New,')
        $plan = "TMN measures startup$(Split-Path $app.Dir -Leaf)"
        Invoke-Ui (Wait-For { Find-Ui $app 'Measure again' }); Check 'asks Windows to run it at the next sign-in' (Wait-For { (Get-ItemProperty $once -ErrorAction SilentlyContinue).$plan -match '--measure$' }); Shot 'planned'
        Invoke-Ui (Wait-For { Find-Ui $app -Id MeasureButton }); Check 'and takes that back too' (Wait-For { -not (Get-ItemProperty $once -ErrorAction SilentlyContinue).$plan })
        foreach ($id in 'HardwareButton', 'WindowsButton') { Invoke-Ui (Wait-For { Find-Ui $app -Id $id }) }; Start-Sleep 2; Check "shows Windows' own, without switches" ((Find-Ui $app 'Windows Event Log') -or $app.Win.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition).Count -gt 200); Shot 'all'
      }
      finally { foreach ($k in $run, $ok) { foreach ($n in $name, "$name-3", "$two-a", "$two-b", "$name-new") { Remove-ItemProperty $k $n -ErrorAction SilentlyContinue } }; if ($plan) { Remove-ItemProperty $once $plan -ErrorAction SilentlyContinue } }
    }
    'tabs' {
      # Three slowdowns with the same made-up program in front: it must be named on top.
      $seed = "$env:TEMP\tmn-ui\s$PID"; [void](New-Item -ItemType Directory -Force $seed); $at = (Get-Date).ToUniversalTime()
      ("TMN slowdowns 1`r`n" + (-join (1..3 | ForEach-Object { "S`tCpu`t$($at.AddHours(-$_).ToString('o'))`t$($at.AddHours(-$_).AddMinutes(2).ToString('o'))`t95`r`nP`tx9`tMade-up program`t80`t`t`r`n" }))) | Out-File "$seed\slowdowns.txt" -Encoding utf8
      $app = Start-Tmn -Dir $seed
      Invoke-Ui (Wait-For { Find-Ui $app 'Performance' }); Start-Sleep 6; Shot 'performance'; Check 'shows performance' (Find-Ui $app -Id CoresButton); Check 'names who is behind most slowdowns' (Find-Ui $app 'Behind 3 of 3 slowdowns')
      Invoke-Ui (Wait-For { Find-Ui $app 'Startup' }); Start-Sleep 1; Shot 'startup'
      Invoke-Ui (Wait-For { Find-Ui $app 'Settings' }); 
      $mine = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $app.Id
      $named = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), 'Keep watching after I close the window'
      Check 'opens settings' (Wait-For { foreach ($w in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $mine)) { $w.FindFirst('Descendants', $named) } })
      $env:TMN_INSTANCE = Split-Path $app.Dir -Leaf; $env:TMN_SETTINGS = $app.Dir
      $two = Start-Process $(if ($env:TMN_EXE) { $env:TMN_EXE } else { "$PSScriptRoot\..\bin\TMN.exe" }) -PassThru; $null = $two.Handle; $env:TMN_INSTANCE = $env:TMN_SETTINGS = $null
      Check 'a second start hands over to the open window' ($two.WaitForExit(6000) -and $two.ExitCode -eq 0); if (-not $two.HasExited) { $two.Kill() }
    }
  }
  # Closing is part of the test: errors on the way out count too.
  [void]$app.CloseMainWindow(); Check-Soon 'closes' { $app.HasExited }
  $log = "$($app.Dir)\errors.log"; $clean = -not (Test-Path $log); Check 'no errors logged' $clean; if (-not $clean) { Get-Content $log | Select-Object -First 15 }
}
catch { Check "no crash: $_ $($_.ScriptStackTrace)" $false; Shot "crash" }
finally { if ($app -and -not $app.HasExited) { [void]$app.CloseMainWindow(); if (-not $app.WaitForExit(3000)) { $app.Kill() } }; Get-Mine | Where-Object Path -eq $exe | Stop-Process -Force }
exit $script:bad
