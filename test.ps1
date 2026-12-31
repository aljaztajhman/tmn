# Builds and runs the engine tests in 64-bit and 32-bit. Needs nothing but Windows.
param([switch]$List, [string[]]$Parts = @('rules', 'kill', 'windows', 'hang', 'lookups', 'live'))
$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"; if (-not (Test-Path $fw)) { $fw = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319" }
$out = "$PSScriptRoot\build\tests"; New-Item -ItemType Directory -Force $out | Out-Null
$engine = 'Native','Model','Sampler','Identities','Grouper','HeldOrder','Shell','Killer','Slower','Relief','Optimize','Setups','Lookups','Startup','Autostart','StartupNews','Load','Slowdowns','Past','MemoryParts','L','Alarm','Disk','Com','Facts','Fmt','SignIn','Elevated','Updates' | ForEach-Object { "$PSScriptRoot\src\$_.cs" }
& "$fw\csc.exe" /nologo /target:winexe /out:"$out\TmnTestDummy.exe" "$PSScriptRoot\tests\Dummy.cs"; if ($LASTEXITCODE) { exit 1 }
foreach ($bits in 'x64','x86') {
  & "$fw\csc.exe" /nologo /unsafe /optimize+ /platform:$bits /main:Tmn.Tests /out:"$out\Tests-$bits.exe" "/lib:$fw\WPF" /r:PresentationCore.dll /r:PresentationFramework.dll /r:WindowsBase.dll /r:System.Xaml.dll /r:System.Xml.dll $engine "$PSScriptRoot\tests\Tests.cs"
  if ($LASTEXITCODE) { exit 1 }
}
# The parts don't depend on each other, so they run side by side. 'live' measures speed, so it gets the PC to itself afterwards.
$failed = 0; $count = 0
foreach ($round in @($Parts | Where-Object { $_ -ne 'live' }), @($Parts | Where-Object { $_ -eq 'live' })) {
  $jobs = @(foreach ($bits in 'x64','x86') { foreach ($part in $round) {
    $log = "$out\$bits-$part.txt"; $a = @($part); if ($List -and $bits -eq 'x64') { $a += '--list' }
    $p = Start-Process "$out\Tests-$bits.exe" $a -NoNewWindow -PassThru -RedirectStandardOutput $log; $null = $p.Handle
    @{ P = $p; Log = $log }
  } })
  foreach ($j in $jobs) { $count++; $j.P.WaitForExit(); if ($j.P.ExitCode) { $failed++ }; Get-Content $j.Log }
}
"$failed of $count parts failed"
exit $failed
