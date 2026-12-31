# How long does a task manager take to open, and to end a program? Measured from outside, the same way for any of them:
# photographs of its window say when the list is there, keys are sent as window messages, and the program that is ended says when it is gone.
# Runs on a desktop of its own:  tools\Hidden.ps1 ".\tools\Race.ps1 -Runs 5"
# With -Load every processor thread is kept busy meanwhile. That makes the PC hard to use, so it only starts when nobody has touched it for a while and stops when someone does.
param([string]$Exe = "$PSScriptRoot\..\bin\TMN.exe", [int]$Runs = 5, [switch]$Load, [int]$IdleSeconds = 300, [string]$Shots)
. "$PSScriptRoot\Ui.ps1"
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Collections.Generic; using System.Diagnostics; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices; using System.Threading;
public static class Eye {
  delegate bool W(IntPtr h, IntPtr l); public struct R { public int l, t, r, b; }
  [DllImport("user32.dll")] static extern bool EnumWindows(W f, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint ms, out IntPtr res);
  public static IntPtr Window(int pid) {
    IntPtr best = IntPtr.Zero; int area = 0;
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p != pid || !IsWindowVisible(h)) return true; R r; GetWindowRect(h, out r); int a = (r.r - r.l) * (r.b - r.t); if (a > area) { area = a; best = h; } return true; }, IntPtr.Zero);
    return area > 100000 ? best : IntPtr.Zero;
  }
  /// How much there is to see where the list is, the lower left of the window (panels beside it may fill later): places where the picture changes from one dot to the next.
  public static int Detail(IntPtr h, string file) {
    R r; GetWindowRect(h, out r); int w = r.r - r.l, t = r.b - r.t; if (w < 50 || t < 50) return 0;
    using (var b = new Bitmap(w, t, PixelFormat.Format32bppRgb)) {
      using (var g = Graphics.FromImage(b)) { var dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); }
      if (file != null) b.Save(file);
      var d = b.LockBits(new Rectangle(0, 0, w, t), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb); int n = 0;
      try { var row = new int[w]; for (int y = t / 3; y < t; y += 2) { Marshal.Copy(IntPtr.Add(d.Scan0, y * d.Stride), row, 0, w); for (int x = 1; x < w * 6 / 10; x++) if (Math.Abs((row[x] & 255) - (row[x - 1] & 255)) > 24) n++; } }
      finally { b.UnlockBits(d); }
      return n;
    }
  }
  /// Opens it and photographs it for a while. Returns: ms until a window was there, ms until its list was there, the process id.
  public static double[] Open(string exe, string args, double seconds, string file) {
    var sw = Stopwatch.StartNew(); var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
    IntPtr h = IntPtr.Zero; double window = 0; var at = new List<double>(); var much = new List<int>(); int n0 = 0;
    while (sw.Elapsed.TotalSeconds < seconds && !p.HasExited) {
      if (h == IntPtr.Zero) { h = Window(p.Id); if (h == IntPtr.Zero) { Thread.Sleep(5); continue; } window = sw.Elapsed.TotalMilliseconds; }
      double t = sw.Elapsed.TotalMilliseconds; int n = Detail(h, file != null && n0 < 40 && ++n0 % 2 == 0 ? file.Replace(".png", "-at" + (int)t + ".png") : null); at.Add(t); much.Add(n); Thread.Sleep(much.Count < 60 ? 15 : 60);
    }
    int last = h == IntPtr.Zero ? 0 : Detail(h, file); double list = 0; for (int i = 0; i < at.Count; i++) if (much[i] >= last * .7 && last > 500) { list = at[i]; break; }
    return new double[] { window, list, p.Id };
  }
  public static void Key(IntPtr h, int k) { PostMessage(h, 0x100, (IntPtr)k, (IntPtr)1); PostMessage(h, 0x101, (IntPtr)k, (IntPtr)0xC0000001L); }
  [StructLayout(LayoutKind.Sequential)] struct L { public uint cb, t; } [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref L l);
  public static volatile bool Back; static Timer _guard;
  /// Ends the programs that keep the PC busy the moment someone touches the mouse or the keyboard.
  public static void Guard(Process[] busy) {
    var a = new L(); a.cb = 8; GetLastInputInfo(ref a); uint was = a.t;
    _guard = new Timer(_ => { var b = new L(); b.cb = 8; GetLastInputInfo(ref b); if (b.t == was || Back) return; Back = true; foreach (var p in busy) try { p.Kill(); } catch (Exception) { } }, null, 0, 200);
  }
  /// The longest and the middle time the window took to answer Windows during these seconds: what someone waits after a click.
  public static double[] Answer(IntPtr h, double seconds) {
    var all = new List<double>(); var end = Stopwatch.StartNew(); IntPtr res;
    while (end.Elapsed.TotalSeconds < seconds) { var s = Stopwatch.StartNew(); SendMessageTimeout(h, 0, IntPtr.Zero, IntPtr.Zero, 0, 20000, out res); all.Add(s.Elapsed.TotalMilliseconds); Thread.Sleep(20); }
    all.Sort(); return new double[] { all[all.Count / 2], all[all.Count * 95 / 100], all[all.Count - 1] };
  }
}
'@
$tmn = (Split-Path $Exe -Leaf) -like 'TMN*'; $dummy = "$PSScriptRoot\..\build\tests\TmnTestDummy.exe"; $busy = @(); $times = @(); $work = "$env:TEMP\tmn-race\$PID"; New-Item -ItemType Directory -Force $work | Out-Null
(Get-Process -Id $PID).PriorityClass = 'High'   # the stopwatch must not wait for the runners
function Middle($a) { $a = @($a | Sort-Object); $a[[int][Math]::Floor($a.Count / 2)] }
function Someone { $Load -and [U]::Idle() -lt $IdleSeconds }
try {
  if (Someone) { "Someone used the PC $([int][U]::Idle()) s ago, so it is not kept busy now."; exit 2 }
  if ($Load) { $busy = @(1..([Environment]::ProcessorCount) | ForEach-Object { $p = Start-Process $dummy burn -PassThru; $p.PriorityClass = 'Normal'; $p }); [Eye]::Guard($busy); Start-Sleep 2 }
  foreach ($i in 1..$Runs) {
    if ([Eye]::Back) { 'Someone came back, so this stops.'; break }
    $env:TMN_INSTANCE = "race$i$PID"; $env:TMN_SETTINGS = "$work\own"; $env:TMN_ONLY = 'Tmn'
    $o = [Eye]::Open((Resolve-Path $Exe).Path, '', $(if ($Load) { 12 } else { 6 }), $(if ($Shots) { "$Shots\race-$(Split-Path $Exe -Leaf)-$i.png" }))
    $env:TMN_INSTANCE = $env:TMN_SETTINGS = $env:TMN_ONLY = $null; $p = Get-Process -Id $o[2] -ErrorAction SilentlyContinue
    if (-not $p) { "run ${i}: it closed by itself"; continue }
    try {
      $h = [Eye]::Window($p.Id); $a = [Eye]::Answer($h, 4); $end = 0
      if ($tmn) {
        # Found by its name, chosen with Enter, ended with Delete.
        $name = "TmnRace$i"; Copy-Item $dummy "$work\$name.exe" -Force; $victim = Start-Process "$work\$name.exe" memory -PassThru; $app = $p | Add-Member Win ([Windows.Automation.AutomationElement]::FromHandle($h)) -PassThru; Set-UiText (Find-Ui $app -Id Search) $name
        $b = $null; $stop = (Get-Date).AddSeconds(20); while (-not $b -and (Get-Date) -lt $stop) { $b = Find-Ui $app "End: $name"; Start-Sleep -Milliseconds 100 }
        if ($b) { (Find-Ui $app -Id Search).SetFocus(); Start-Sleep 1; [Eye]::Key($h, 13); Start-Sleep 1; $s = [Diagnostics.Stopwatch]::StartNew(); [Eye]::Key($h, 0x2E); if ($victim.WaitForExit(15000)) { $end = $s.Elapsed.TotalMilliseconds } else { "    (focus: $([Windows.Automation.AutomationElement]::FocusedElement.Current.Name))" } }
        if (-not $victim.HasExited) { $victim.Kill() }
      }
      $p.Refresh(); $mem = (Get-CimInstance Win32_PerfRawData_PerfProc_Process -Filter "IDProcess=$($p.Id)").WorkingSetPrivate / 1MB
      if ([Eye]::Back) { 'Someone came back, so this stops.'; break }
      $t = New-Object PSObject -Property @{ Window = $o[0]; List = $o[1]; Answer = $a[0]; Slowest = $a[2]; End = $end; Memory = $mem; Used = $p.TotalProcessorTime.TotalMilliseconds }; $times += $t
      'run {0}: window {1:0} ms, list {2:0} ms, answers in {3:0.0} ms (slowest {4:0}), End {5:0} ms, {6:0} MB, {7:0} ms of processor time' -f $i, $t.Window, $t.List, $t.Answer, $t.Slowest, $t.End, $t.Memory, $t.Used
    } finally { if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() } }
  }
  if ($times) { 'middle: window {0:0} ms, list {1:0} ms, slowest answer {2:0} ms, End {3:0} ms, {4:0} MB' -f (Middle $times.Window), (Middle $times.List), (Middle $times.Slowest), (Middle $times.End), (Middle $times.Memory) }
} finally { $busy | Where-Object { -not $_.HasExited } | ForEach-Object { $_.Kill() }; Start-Sleep 1; Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
