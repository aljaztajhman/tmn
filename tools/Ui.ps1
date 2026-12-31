# Helpers for driving a private copy of TMN: start it, press its buttons through UI Automation, photograph its window.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class U {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out P p);
  [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref L l);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int hh, uint f);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  delegate bool W(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(W f, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
  [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr h, int id);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  /// <summary>Presses button number id in a dialog of that process. False if there is no such dialog.</summary>
  public static bool Answer(int pid, int id) {
    bool done = false;
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p != pid || !IsWindowVisible(h)) return true; IntPtr b = GetDlgItem(h, id); if (b == IntPtr.Zero) return true; SendMessage(h, 0x111, (IntPtr)id, b); done = true;   /* a real click (BM_CLICK) can get lost while another window is active */ return false; }, IntPtr.Zero);
    return done;
  }
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
  /// <summary>An ordinary Windows dialog that process has open, or zero.</summary>
  public static IntPtr Dialog(int pid) {
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p != pid || !IsWindowVisible(h)) return true; var s = new System.Text.StringBuilder(32); GetClassName(h, s, 32); if (s.ToString() != "#32770") return true; found = h; return false; }, IntPtr.Zero);
    return found;
  }
  public struct R { public int l, t, r, b; } public struct P { public int x, y; } public struct L { public uint cb, t; }
  public static double Idle() { var l = new L(); l.cb = 8; GetLastInputInfo(ref l); return (Environment.TickCount - (int)l.t) / 1000.0; }
}
'@
[void][U]::SetProcessDPIAware()
$script:Root = Split-Path $PSScriptRoot
function Start-Tmn([string]$Theme = 'Dark', [string]$Exe = $(if ($env:TMN_EXE) { $env:TMN_EXE } else { "$script:Root\bin\TMN.exe" }), [int]$W = 1160, [int]$H = 780, [string]$Dir) {
  if ((New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run the tests without admin rights: an admin copy of TMN uses your own settings.' }
  $id = if ($Dir) { Split-Path $Dir -Leaf } else { "t$([Guid]::NewGuid().ToString('N').Substring(0,6))" }; $dir = "$env:TEMP\tmn-ui\$id"; New-Item -ItemType Directory -Force $dir | Out-Null
  "theme=$Theme", "sort=Memory", "width=$W", "height=$H" | Out-File "$dir\settings.txt" -Encoding ascii
  $env:TMN_INSTANCE = $id; $env:TMN_SETTINGS = $dir; $env:TMN_ONLY = 'Tmn'; if (-not $env:TMN_LANGUAGE) { $env:TMN_LANGUAGE = 'en' }   # a test copy can end test programs and nothing else
  $p = Start-Process $Exe -PassThru; $env:TMN_INSTANCE = $null; $env:TMN_SETTINGS = $null; $env:TMN_ONLY = $null
  $end = (Get-Date).AddSeconds(60); while ((Get-Date) -lt $end) { $p.Refresh(); if ($p.MainWindowHandle -ne 0) { break }; Start-Sleep -Milliseconds 50 }
  if ($p.HasExited -or $p.MainWindowHandle -eq 0) { if (-not $p.HasExited) { $p.Kill() }; throw 'TMN showed no window within 60 seconds' }
  $p | Add-Member Dir $dir -PassThru | Add-Member Win ([Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)) -PassThru
}
function Save-Shot($p, [string]$File) {
  $r = New-Object U+R; [void][U]::GetWindowRect($p.MainWindowHandle, [ref]$r)
  $b = New-Object Drawing.Bitmap ($r.r - $r.l), ($r.b - $r.t); $g = [Drawing.Graphics]::FromImage($b); $dc = $g.GetHdc()
  [void][U]::PrintWindow($p.MainWindowHandle, $dc, 2); $g.ReleaseHdc($dc); $g.Dispose(); $b.Save($File); $b.Dispose()
}
function Find-Ui($p, [string]$Name, [string]$Id) {
  $c = if ($Id) { New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::AutomationIdProperty), $Id }
       else { New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $Name }
  $p.Win.FindFirst('Descendants', $c)
}
# Menus are windows of their own. The normal desktop shows them inside the main window too, a desktop of its own doesn't.
function Find-Any($p, [string]$Name) {
  $r = Find-Ui $p $Name; if ($r) { return $r }
  $mine = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $p.Id
  $named = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $Name
  foreach ($w in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $mine)) { $r = $w.FindFirst('Descendants', $named); if ($r) { return $r } }
}
function Invoke-Ui($e) {
  $x = $null
  if ($e.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$x)) { $x.Invoke() }
  elseif ($e.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$x)) { $x.Select() }
  elseif ($e.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern, [ref]$x)) { $x.Toggle() }
}
# On a desktop of its own, a press takes two seconds to return. These presses are sent without waiting for that, at the pace of a real hand.
Add-Type -ReferencedAssemblies UIAutomationClient, UIAutomationTypes, WindowsBase @'
using System.Threading; using System.Windows.Automation;
public static class Hand {
  public static string Lost = "";   // presses that never arrived
  public static void Press(AutomationElement e, int times, int gap) {
    var p = (InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern);
    for (int i = 0; i < times; i++) { if (i > 0) Thread.Sleep(gap); var t = new Thread(() => { try { p.Invoke(); } catch (System.Exception x) { Lost += x.GetType().Name + " "; } }); t.IsBackground = true; t.Start(); }
  }
}
'@
function Press-Ui($e, [int]$Times = 1) { [Hand]::Press($e, $Times, 120) }
function Set-UiText($e, [string]$Text) { $e.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($Text) }
