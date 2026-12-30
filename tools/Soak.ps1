# Leaves a private copy of TMN open for a while and reports whether it grows. Default six minutes: shorter runs can't tell a leak from warm-up.
param([int]$Minutes = 6, [string]$Exe = "$PSScriptRoot\..\bin\TMN.exe", [int]$Every = 1)
. "$PSScriptRoot\Ui.ps1"
Add-Type 'using System; using System.Runtime.InteropServices; public static class G { [DllImport("user32.dll")] public static extern int GetGuiResources(IntPtr h, int f); }'
$copy = "$env:TEMP\tmn-ui\soak-$PID.exe"; Copy-Item $Exe $copy
$p = Start-Tmn -Exe $copy
try {
  for ($i = 0; $i -le $Minutes; $i += $Every) {
    $p.Refresh()
    "{0,2} min  private {1,4:0} MB  handles {2,5}  GDI {3,4}  USER {4,4}  threads {5,3}  cpu {6:0.0} s" -f $i, ($p.PrivateMemorySize64 / 1MB), $p.HandleCount, [G]::GetGuiResources($p.Handle, 0), [G]::GetGuiResources($p.Handle, 1), $p.Threads.Count, $p.TotalProcessorTime.TotalSeconds
    if ($i -lt $Minutes) { Start-Sleep (60 * $Every) }
  }
} finally { $w = [Diagnostics.Stopwatch]::StartNew(); [void]$p.CloseMainWindow(); if (-not $p.WaitForExit(15000)) { $p.Kill() }; "closed after $($w.ElapsedMilliseconds) ms"; Remove-Item $copy -ErrorAction SilentlyContinue }
if (Test-Path "$($p.Dir)\errors.log") { Get-Content "$($p.Dir)\errors.log" -TotalCount 20 }
