# Everything at once: build, then the engine tests and the UI tests side by side. -X86 adds the UI tests on a 32-bit build.
param([string]$Shots, [switch]$X86, [switch]$Brief)
& "$PSScriptRoot\build.ps1"; if (-not $?) { exit 1 }
$engine = Start-Job { param($r) & "$r\test.ps1" -Parts rules, kill, windows, hang, lookups; "code $LASTEXITCODE" } -ArgumentList $PSScriptRoot
$out = @(& "$PSScriptRoot\uitest.ps1" -Shots $Shots); $bad = $LASTEXITCODE
$out += Receive-Job $engine -Wait -AutoRemoveJob
$out += & "$PSScriptRoot\test.ps1" -Parts live; $bad += $LASTEXITCODE   # speed is measured with nothing else running
if ($X86) { $out += & "$PSScriptRoot\uitest.ps1" -X86; $bad += $LASTEXITCODE }
if ($Brief) { $out | Where-Object { $_ -match 'FAIL|failed|error|not |At ' -and $_ -notmatch ' ok ' } } else { $out | Where-Object { $_ -notmatch '^code' } }
if ($bad -or -not ($out -match '^code 0')) { exit 1 }
