# What needs admin rights, checked for real. Windows asks three times: once for this script's helper, twice for TMN itself.
# Touches only a service, a task and programs made here, and the Task Manager setting, which goes back to what it was.
param([string]$Stage, [string]$Dir)
$ErrorActionPreference = 'Stop'
$ifeo = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe'; $home2 = "$env:ProgramFiles\TMN"; $qa = "$env:ProgramFiles\TmnQa"
$tmn = "$PSScriptRoot\..\bin\TMN.exe"; $dummy = "$PSScriptRoot\..\build\tests\TmnTestDummy.exe"
function Wait-Flag($n, $s = 180) { $end = (Get-Date).AddSeconds($s); while (-not (Test-Path "$Dir\$n")) { if ((Get-Date) -gt $end) { throw "waited too long for '$n'" }; Start-Sleep -Milliseconds 300 } }
function Flag($n) { New-Item -ItemType File -Force "$Dir\$n" | Out-Null }
if ($Stage -eq 'helper') {   # the part with admin rights
  $bad = 0; $log = "$Dir\admin.txt"
  function Check($what, $ok) { if (-not $ok) { $script:bad++ }; $(if ($ok) { "  ok    $what" } else { "  FAIL  $what" }) | Out-File $log -Append -Encoding utf8 }
  function Tmn { $p = Start-Process $tmn $args -PassThru; $null = $p.Handle; if (-not $p.WaitForExit(60000)) { $p.Kill(); return 'stuck' }; $p.ExitCode }
  function Svc($n) { $k = Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\$n"; "$($k.Start)/$([int]$k.DelayedAutostart)" }
  $made = $false; $kept = 'HKLM:\SOFTWARE\TMN\Services'
  try {
    $a = Start-Process "$Dir\TmnQaAdmin.exe" 'sleep' -PassThru; Flag 'running';
    if ((Test-Path $home2) -or (Get-ItemProperty $ifeo -ErrorAction SilentlyContinue).Debugger) { Check 'Task Manager part skipped: something already replaces it' $false }
    else {
      $made = $true; $r = Tmn '--replace-taskmgr' 'on'; Check "replaces Task Manager (answer $r)" ($r -eq 0 -and (Get-ItemProperty $ifeo).Debugger -eq "`"$home2\TMN.exe`"" -and (Test-Path "$home2\TMN.exe"))
      $acl = (Get-Acl "$home2\TMN.exe").Access | Where-Object { $_.IdentityReference -match 'Users' -and "$($_.FileSystemRights)" -match 'Write|Modify|FullControl' }; Check 'only admins can change that copy' (-not $acl)
      Start-Process taskmgr.exe; $end = (Get-Date).AddSeconds(15); do { Start-Sleep -Milliseconds 300; $t = @(Get-Process TMN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$home2\TMN.exe" }) } while (-not $t -and (Get-Date) -lt $end)
      Check 'starting Task Manager opens TMN instead' $t; Start-Sleep 3; $t | ForEach-Object { [void]$_.CloseMainWindow(); if (-not $_.WaitForExit(5000)) { $_.Kill() } }
      Flag 'replaced'
    }
    Wait-Flag 'ended'; Wait-Flag 'updated' 240
    Check 'its program that runs as admin is gone' ($a.WaitForExit(2000)); if (-not $a.HasExited) { $a.Kill() }
    if ($made) {
      $r = Tmn '--replace-taskmgr' 'off'; Check "gives Task Manager back (answer $r)" ($r -eq 0 -and -not (Get-ItemProperty $ifeo -ErrorAction SilentlyContinue).Debugger); Check 'and leaves no copy behind' (-not (Test-Path "$home2\TMN.exe"))
    }
    New-Item -ItemType Directory -Force $qa | Out-Null; Copy-Item $dummy "$qa\TmnQaService.exe"
    $null = sc.exe create TmnQaDelayed binPath= "`"$qa\TmnQaService.exe`" sleep" start= delayed-auto; $null = sc.exe create TmnQaPlain binPath= "`"$qa\TmnQaService.exe`" sleep" start= auto
    $null = sc.exe create TmnQaTrigger binPath= "`"$qa\TmnQaService.exe`" sleep" start= demand; $null = sc.exe triggerinfo TmnQaTrigger start/networkon
    $names = 'TmnQaDelayed', 'TmnQaPlain', 'TmnQaTrigger'; $before = ($names | ForEach-Object { Svc $_ }) -join ' '; $ids = ($names | ForEach-Object { "svc%7C$_" }) -join ','
    Check "makes three services of its own ($before)" ($before -eq '2/1 2/0 3/0')
    $r = Tmn '--startup' $ids 'off'; $off = ($names | ForEach-Object { Svc $_ }) -join ' '; Check "switches services off (answer $r, now $off)" ($r -eq 0 -and $off -match '^3/\d 3/\d 4/\d$')
    $r = Tmn '--startup' $ids 'off'; $r = Tmn '--startup' $ids 'on'; $on = ($names | ForEach-Object { Svc $_ }) -join ' '; Check "puts each back exactly, also after a second off (answer $r, now $on)" ($r -eq 0 -and $on -eq $before)
    Check 'and forgets what it had to remember' (-not ($names | Where-Object { (Get-ItemProperty $kept -ErrorAction SilentlyContinue).$_ -ne $null }))
    $null = sc.exe create TmnQaRoom binPath= "`"$qa\TmnQaService.exe`" service" start= auto; Start-Service TmnQaRoom; $was = Svc 'TmnQaRoom'
    $r = Tmn '--services' 'stop' 'TmnQaRoom'; Check "stops a service to make room, without changing how it starts (answer $r)" ($r -eq 1001 -and "$((Get-Service TmnQaRoom).Status)" -eq 'Stopped' -and (Svc 'TmnQaRoom') -eq $was)
    $r = Tmn '--services' 'start' 'TmnQaRoom'; Check "and starts it again (answer $r)" ($r -eq 1001 -and "$((Get-Service TmnQaRoom).Status)" -eq 'Running')
    $r = Tmn '--services' 'stop' 'Spooler'; Check "refuses to stop a part of Windows (answer $r)" ($r -eq 1000 -and "$((Get-Service Spooler).Status)" -eq 'Running')
    $spool = Svc 'Spooler'; $r = Tmn '--startup' 'svc%7CSpooler' 'off'; Check "refuses a part of Windows (answer $r)" ($r -eq 3 -and (Svc 'Spooler') -eq $spool)
    $null = schtasks.exe /create /f /tn TmnQaTask /tr "`"$qa\TmnQaService.exe`" sleep" /sc onlogon /rl highest /ru SYSTEM
    $r = Tmn '--startup' 'task%7C%5CTmnQaTask' 'off'; $s1 = (Get-ScheduledTask TmnQaTask).State; $r2 = Tmn '--startup' 'task%7C%5CTmnQaTask' 'on'; $s2 = (Get-ScheduledTask TmnQaTask).State; Check "switches an admin task off and on ($s1, $s2)" ($r -eq 0 -and $r2 -eq 0 -and "$s1" -eq 'Disabled' -and "$s2" -eq 'Ready')
  }
  catch { Check "no crash: $_ $($_.ScriptStackTrace)" $false }
  finally {
    Stop-Service TmnQaRoom -Force -ErrorAction SilentlyContinue
    foreach ($n in 'TmnQaDelayed', 'TmnQaPlain', 'TmnQaTrigger', 'TmnQaRoom') { $null = sc.exe delete $n; Remove-ItemProperty $kept $n -ErrorAction SilentlyContinue }
    $null = schtasks.exe /delete /f /tn TmnQaTask 2>$null
    if ($made) { if ((Get-ItemProperty $ifeo -ErrorAction SilentlyContinue).Debugger -like '*\TMN\TMN.exe*') { Remove-ItemProperty $ifeo Debugger }; Remove-Item "$home2\TMN.*" -Force -ErrorAction SilentlyContinue; if ((Test-Path $home2) -and -not (Get-ChildItem $home2)) { Remove-Item $home2 } }
    Remove-Item $qa -Recurse -Force -ErrorAction SilentlyContinue
    "$bad failed" | Out-File $log -Append -Encoding utf8; Flag 'done'
  }
  exit
}
. "$PSScriptRoot\..\tools\Ui.ps1"; $bad = 0
function Check($what, $ok) { if (-not $ok) { $script:bad++ }; "{0} {1}" -f $(if ($ok) { '  ok   ' } else { '  FAIL ' }), $what }
function Wait-For([scriptblock]$Test, [double]$Seconds = 8) { $end = (Get-Date).AddSeconds($Seconds); do { $r = & $Test; if ($r) { return $r }; Start-Sleep -Milliseconds 150 } while ((Get-Date) -lt $end) }
$Dir = "$env:TEMP\tmn-ui\admin$PID"; New-Item -ItemType Directory -Force $Dir | Out-Null; Copy-Item $dummy "$Dir\TmnQaAdmin.exe"; $app = $web = $null
try {
  try { $null = Start-Process powershell.exe "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$PSCommandPath`" -Stage helper -Dir `"$Dir`"" -Verb RunAs -PassThru } catch { 'Windows was not allowed to start the helper, so nothing was tested or changed.'; exit 2 }
  Wait-Flag 'running'; $app = Start-Tmn; Set-UiText (Wait-For { Find-Ui $app -Id Search }) 'TmnQaAdmin'
  Invoke-Ui (Wait-For { Find-Ui $app 'End: TmnQaAdmin' }); $b = Wait-For { Find-Ui $app 'End as admin' }; Check 'says that the program runs with admin rights' $b
  if ($b) { Invoke-Ui $b; Check 'ends it once Windows allows it' (Wait-For { -not (Get-Process TmnQaAdmin -ErrorAction SilentlyContinue) } 90) }; Flag 'ended'
  [void]$app.CloseMainWindow(); if (-not $app.WaitForExit(4000)) { $app.Kill() }; $app = $null
  Wait-Flag 'replaced'; $real = (Get-Item $tmn).VersionInfo.FileVersion -replace '\.\d+$', ''; $port = 53000 + $PID % 9000; $site = "$Dir\web"; New-Item -ItemType Directory -Force "$site\latest\download", "$site\download\v$real" | Out-Null
  $good = "$site\download\v$real\TMN.exe"; Copy-Item $tmn $good; [IO.File]::AppendAllText($good, 'newer'); $hash = (Get-FileHash $good).Hash
  "version=$real`nsha256=$hash`nsize=$((Get-Item $good).Length)`nnotes=Test notes." | Out-File "$site\latest\download\latest.txt" -Encoding ascii
  $web = Start-Process $dummy "serve `"$site`" $port" -PassThru; $env:TMN_UPDATES = "http://127.0.0.1:$port"; $env:TMN_AS = '0.9.0'; $app = Start-Tmn -Exe "$home2\TMN.exe"; $env:TMN_UPDATES = $env:TMN_AS = $null
  $null = Wait-For { Find-Ui $app "TMN $real is out. Test notes." } 20; Invoke-Ui (Wait-For { Find-Ui $app 'Update' }); Check 'the shared copy makes way for the newer one' ($app.WaitForExit(120000)); Check 'and the new file is in Program Files' ((Get-FileHash "$home2\TMN.exe").Hash -eq $hash)
  $new = Wait-For { Get-Process TMN -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$home2\TMN.exe" -and $_.MainWindowHandle -ne 0 } } 15; Check 'which is open' $new
  if ($new) { [void]$new.CloseMainWindow(); if (-not $new.WaitForExit(5000)) { $new.Kill() } }
}
catch { Check "no crash: $_ $($_.ScriptStackTrace)" $false }
finally { Flag 'ended'; Flag 'updated'; if ($app -and -not $app.HasExited) { $app.Kill() }; if ($web -and -not $web.HasExited) { $web.Kill() } }
try { Wait-Flag 'done' 60 } catch { Check 'the helper finished' $false }; 'With admin rights:'; Get-Content "$Dir\admin.txt" -ErrorAction SilentlyContinue; "$bad failed here"
