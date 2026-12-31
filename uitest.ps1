# Runs the UI tests side by side. Each part has its own copy of TMN and its own test program.
param([string]$Shots, [string[]]$Parts = @('end', 'unsaved', 'polite', 'late', 'optimize', 'room', 'setups', 'helpers', 'beside', 'saving', 'actions', 'search', 'tabs', 'fence', 'newer', 'second', 'slow', 'open', 'update', 'load', 'past', 'back', 'pace', 'alarm', 'weight', 'startup'), [switch]$X86)
if ($X86) {   # the same program, forced to run as 32-bit
  & "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe" "$PSScriptRoot\TMN.csproj" /nologo /v:q /t:Rebuild /p:PlatformTarget=x86 /p:OutputPath=build\x86\ /p:IntermediateOutputPath=build\x86obj\ | Where-Object { $_ -notmatch 'MSB3644|MSB3270' }
  if ($LASTEXITCODE) { exit 1 }
  $env:TMN_EXE = "$PSScriptRoot\build\x86\TMN.exe"
}
New-Item -ItemType Directory -Force "$PSScriptRoot\build\tests" | Out-Null; if ($Shots) { New-Item -ItemType Directory -Force $Shots | Out-Null }
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"; if (-not (Test-Path $fw)) { $fw = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319" }
& "$fw\csc.exe" /nologo /target:winexe /out:"$PSScriptRoot\build\tests\TmnTestDummy.exe" "$PSScriptRoot\tests\Dummy.cs"; if ($LASTEXITCODE) { exit 1 }
$fail = 0; $count = 0
# Six at a time: with more, a laptop is too busy to say anything about TMN. 'actions' and 'tabs' go alone: they open a popup or a
# menu, which rightly closes when another window takes the focus. 'optimize', 'room' and 'setups' close whatever test programs they find.
$rounds = New-Object Collections.ArrayList; $together = @($Parts | Where-Object { $_ -notin 'tabs', 'actions', 'alarm', 'weight', 'optimize', 'room', 'setups' })
for ($i = 0; $i -lt $together.Count; $i += 6) { [void]$rounds.Add(@($together | Select-Object -Skip $i -First 6)) }
foreach ($p in 'actions', 'tabs', 'optimize', 'room', 'setups', 'alarm', 'weight') { if ($p -in $Parts) { [void]$rounds.Add(@($p)) } }
foreach ($round in $rounds) {
  $jobs = @(foreach ($p in $round) { Start-Job { param($f, $p, $s) & $f -Part $p -Shots $s; "exit $LASTEXITCODE" } -ArgumentList "$PSScriptRoot\tests\UiTests.ps1", $p, $Shots -Name $p })
  foreach ($j in $jobs) { $count++; $null = Wait-Job $j -Timeout 480; "== $($j.Name)"; $o = Receive-Job $j 2>&1; $o | Where-Object { $_ -notmatch '^exit' }; if (-not ($o -match 'exit 0')) { $fail++ }; Remove-Job $j -Force }
}
$env:TMN_EXE = $null
"$fail of $count parts failed"; exit $fail
