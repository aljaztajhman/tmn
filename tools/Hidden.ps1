# Runs a command of this project on a Windows desktop of its own, so its windows never appear on, or take the focus from, the screen someone is using.
# Example: tools\Hidden.ps1 '.\verify.ps1 -X86'
param([Parameter(Mandatory)][string]$Command, [int]$Minutes = 60)
Add-Type @'
using System; using System.Runtime.InteropServices; using System.Text;
public static class Desk {
  [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr sa);
  [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr d);
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr env, string dir, ref SI si, out PI pi);
  [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
  [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
  [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint code);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SI { public int cb; public string r, desktop, title; public int x, y, w, h, cx, cy, fill, flags; public short show, r2; public IntPtr r3, i, o, e; }
  struct PI { public IntPtr p, t; public int pid, tid; }
  public static int Run(string name, string cmd, string dir, uint ms) {
    IntPtr d = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01FF, IntPtr.Zero); if (d == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
    try {
      var si = new SI { desktop = "winsta0\\" + name }; si.cb = Marshal.SizeOf(typeof(SI)); PI pi;
      if (!CreateProcessW(null, new StringBuilder(cmd), IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, dir, ref si, out pi)) throw new System.ComponentModel.Win32Exception();
      int code = -1; if (WaitForSingleObject(pi.p, ms) != 0) TerminateProcess(pi.p, 1); GetExitCodeProcess(pi.p, out code); CloseHandle(pi.p); CloseHandle(pi.t); return code;
    } finally { CloseDesktop(d); }
  }
}
'@
$root = Split-Path $PSScriptRoot; $out = "$env:TEMP\tmn-hidden-$PID.txt"
$env:TMN_NOSHELL = '0'   # a desktop of its own has no taskbar, and that is fine here
$text = "Set-Location '$root'; & { $Command } *>&1 | Out-File '$out' -Encoding utf8 -Width 400; exit `$LASTEXITCODE"
$code = [Desk]::Run("TmnTests$PID", "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand $([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($text)))", $root, $Minutes * 60000)
$env:TMN_NOSHELL = $null; Get-Content $out -Encoding utf8; Remove-Item $out -ErrorAction SilentlyContinue; exit $code
