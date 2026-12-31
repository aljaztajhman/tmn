# Draws pages of the built TMN into pictures without showing a window. Works on a hidden desktop, where photographs of a window come out white.
# The settings folder given is read, and slowdowns.txt in it decides which slowdowns the Performance page shows.
# -Hide leaves out every program whose name doesn't start with -Only, for pictures that others will see.
param([Parameter(Mandatory)][string]$Out, [string]$Folder = "$env:TEMP\tmn-ui\render", [string]$Theme = 'Dark', [int]$W = 1160, [int]$H = 780, [string[]]$Tabs = @('TabPrograms', 'TabPerformance', 'TabStartup', 'TabOptimize'), [int]$Seconds = 6, [string]$Need, [string]$Select, [switch]$Slow, [string]$Only = 'Tmn', [switch]$Hide, [int]$Tall, [int]$Scroll, [string]$Language = 'en', [string]$Busy, [string]$Full, [switch]$End, [switch]$Ask, [string]$Still, [switch]$Numbers, [string]$Tag = '', [double]$Scale = 1, [string]$To)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out, $Folder | Out-Null
$env:TMN_SETTINGS = $Folder; $env:TMN_INSTANCE = 'render'; $env:TMN_ONLY = $Only
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml
$a = [Reflection.Assembly]::LoadFrom($(if ($env:TMN_EXE) { $env:TMN_EXE } else { "$PSScriptRoot\..\bin\TMN.exe" })); $any = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
# Without this, what the window does after waiting for something would run on the wrong thread.
[Threading.SynchronizationContext]::SetSynchronizationContext((New-Object Windows.Threading.DispatcherSynchronizationContext))
$app = New-Object Windows.Application; $app.ShutdownMode = 'OnExplicitShutdown'; [Windows.Application]::ResourceAssembly = $a
$a.GetType('Tmn.Settings').GetField('Theme', $any).SetValue($null, $Theme)
$a.GetType('Tmn.L').GetMethod('Choose').Invoke($null, @($Language)); function Tr([string]$en) { $a.GetType('Tmn.L').GetMethod('T').Invoke($null, @($en)) }; $themes = $a.GetType('Tmn.Themes')
foreach ($n in 'Theme.Dark', 'Styles') { $app.Resources.MergedDictionaries.Add($themes.GetMethod('Load', $any).Invoke($null, @($n))) }
$themes.GetMethod('Apply', $any).Invoke($null, $null)
$t = $a.GetType('Tmn.MainWindow'); $win = [Activator]::CreateInstance($t)
$win.ShowActivated = $false; $win.ShowInTaskbar = $false; $win.WindowStartupLocation = 'Manual'; $win.Left = $win.Top = -32000; $win.Width = $W; $win.Height = $H
$t.GetMethod('StartSlowdowns', $any).Invoke($win, $null); $t.GetMethod('WatchNews', $any).Invoke($win, $null); $win.Show()
# -Busy and -Full write a load into the measurements that isn't there, so that pictures of a slow PC need no slow PC.
$script:calm = $false
function Set-Load($snap) {
  if (-not $Busy -and -not $Full) { return }
  if ($script:calm -and $Still) { $q = $snap.Programs | Where-Object { $_.Name -like $Still } | Select-Object -First 1; $snap.Stats.Cpu = 96; if ($q) { $q.Cpu = $q.Main.Cpu = 58 }; return }
  if ($script:calm) { $snap.Stats.Cpu = 27; $snap.Stats.MemUsed = [uint64](.55 * $snap.Stats.MemTotal); return }
  $p = $snap.Programs | Where-Object { $_.Name -like "$Busy$Full" } | Select-Object -First 1
  if ($Busy) { $snap.Stats.Cpu = 98; if ($p) { $p.Cpu = $p.Main.Cpu = 61 } } else { $snap.Stats.MemUsed = [uint64](.96 * $snap.Stats.MemTotal); if ($p) { $p.Memory = [long](.42 * $snap.Stats.MemTotal) } }
}
# With -To, what the programs that are left out use is counted for the made-up ones, so that the sum stays what this PC really has.
function Hide-Others($snap) {
  $else = 0.0; foreach ($x in @($snap.Programs)) { if ($x.Main.Name -notlike "$Only*") { if ($To -and "$($x.Section)" -eq 'Windows') { $x.Cpu = 0; continue }; $else += $x.Memory; [void]$snap.Programs.Remove($x) } }
  if ($To) { foreach ($k in @('*video export', .4), @('*photo editor', .3), @('*game store', .2), @('*chat', .1)) { $x = $snap.Programs | Where-Object { $_.Name -like $k[0] } | Select-Object -First 1; if ($x) { $x.Memory += [long]($else * $k[1]); $x.Main.PrivateBytes += [long]($else * $k[1]) } } }
}
function Settle { $win.Dispatcher.Invoke([Action] { }, [Windows.Threading.DispatcherPriority]::ContextIdle) }
$s = [Activator]::CreateInstance($a.GetType('Tmn.Sampler')); $apply = $t.GetMethod('Apply', $any); $keep = $t.GetMethods($any) | Where-Object { $_.Name -eq 'Remember' -and $_.GetParameters()[0].ParameterType.Name -eq 'Snapshot' }
for ($i = 0; $i -lt $Seconds; $i++) { $snap = $s.Take(); if ($Hide) { Hide-Others $snap }; Set-Load $snap; [void]$keep.Invoke($win, @($snap)); $t.GetField('_slower', $any).GetValue($win).Tick($snap); [void]$apply.Invoke($win, @($snap)); Settle; Start-Sleep 1 }
# -Select opens a program in the side panel. -Slow also slows it down, which TMN_ONLY limits to test programs.
if ($Select) { $list = $win.FindName('List'); $row = $list.Items | Where-Object { $_.Name -eq $Select } | Select-Object -First 1; $list.SelectedItem = $row; if ($Slow) { $t.GetMethod('ToggleSlow', $any).Invoke($win, [object[]]@($row.PSObject.BaseObject)) }; Settle }
# The Startup page lists what this PC starts. With -Hide, made-up programs take its place.
function Show-MadeUp {
  $new = { param($type) [Activator]::CreateInstance($a.GetType("Tmn.$type")) }
  $rec = & $new 'SignInRecord'; $rec.SignedIn = (Get-Date).Date.AddHours(8).AddMinutes(12); $rec.Ready = 74; $rec.Timed = $true; $rec.Cold = $true
  $row = $a.GetType('Tmn.StartupRow'); $rows = New-Object ("System.Collections.Generic.List[$($row.FullName)]" -as [type]); if (-not $rows) { $rows = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($row)) }
  foreach ($p in @('My chat', 9.4, 6.1e8, 1, (Tr 'When you sign in')), @('My game store', 7.2, 4.4e8, 1, (Tr 'When you sign in')), @('My file sync', 2.6, 1.2e8, 1, (Tr 'When you sign in')), @('My music player', 1.3, 6e7, 1, (Tr 'When you sign in')), @('My printer helper', 0.4, 2e7, 1, (Tr 'Service, about two minutes after Windows starts')), @('My video export', 0, 0, 0, (Tr 'When you sign in')), @('My old updater', 0, 0, 0, (Tr 'Task, on a schedule'))) {
    $g = & $new 'StartupGroup'; $g.Key = $g.Name = $p[0]; $i = & $new 'StartupItem'; $i.Id = "user|$($p[0])"; $i.Name = $p[0]; $i.Path = "$Folder\$($p[0]).exe"; $i.Command = $i.Path; $i.Enabled = [bool]$p[3]; $i.How = $p[4]; $g.Items.Add($i)
    if ($p[1]) { $c = & $new 'SignInCost'; $c.Cpu = $p[1]; $c.Bytes = $p[2]; $rec.Items[$g.Key] = $c; $rec.On.Add($g.Key) }
    $r = [Activator]::CreateInstance($row, @($g, $rec)); $like = $win.FindName('List').Items | Where-Object { $_.Icon } | Select-Object -First 1; if ($like) { $r.Icon = $like.Icon }; $rows.Add($r) }
  $t.GetField('_startup', $any).SetValue($win, $rows); $t.GetField('_signIn', $any).SetValue($win, $rec); $win.FindName('StartupList').ItemsSource = $rows
  $win.FindName('SeenPart').Visibility = 'Collapsed'; $win.FindName('HardwareButton').Content = "Your hardware$([char]0x2019)s own helpers and drivers, 24"; $win.FindName('WindowsButton').Content = 'Part of Windows, 180'
  [void]$t.GetMethod('ShowMeasuring', $any).Invoke($win, $null); Settle
}
if ($Numbers) { $win.FindName('NumbersButton').IsChecked = $true; $t.GetMethod('Numbers_Click', $any).Invoke($win, @($null, $null)) }
# -End really ends the program that is to blame, and shows what that brought.
if ($End -or $Ask) {
  $row = $t.GetField('_about', $any).GetValue($win); $rows = [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($a.GetType('Tmn.LiveRow'))); $rows.Add($row)
  [void]$t.GetMethod('EndRows', $any).Invoke($win, @(,$rows)); for ($i = 0; $i -lt 10; $i++) { Settle; Start-Sleep -Milliseconds 200 }
  $script:calm = [bool]$End; for ($i = 0; $i -lt 14; $i++) { $snap = $s.Take(); if ($Hide) { Hide-Others $snap }; Set-Load $snap; [void]$apply.Invoke($win, @($snap)); Settle; Start-Sleep 1 }
}
foreach ($tab in $Tabs -split ',') {
  $win.FindName($tab).IsChecked = $true; Settle; if ($tab -eq 'TabStartup') { for ($i = 0; $i -lt 20; $i++) { Settle; Start-Sleep -Milliseconds 200 }; if ($Hide) { Show-MadeUp } }
  # -Need chooses a program on the Optimize page. Nothing is closed.
  if ($tab -eq 'TabOptimize' -and $Need) { $c = $win.FindName('OptPills').Items | Where-Object { $_.Name -like $Need } | Select-Object -First 1; if ($c) { $c.On = $true; $t.GetMethod('PlanRoom', $any).Invoke($win, [object[]]@($false)) }; for ($i = 0; $i -lt 10; $i++) { Settle; Start-Sleep -Milliseconds 200 } }
  # -Tall draws a page longer than the window, so that nothing is hidden below the edge.
  if ($Tall -and $tab -eq 'TabPerformance') { $win.Height = $Tall; for ($i = 0; $i -lt 8; $i++) { Settle; Start-Sleep -Milliseconds 250 } }
  if ($Scroll -and $tab -eq 'TabPerformance') { for ($i = 0; $i -lt 6; $i++) { Settle; Start-Sleep -Milliseconds 250 }; $win.FindName('PagePerformance').ScrollToVerticalOffset($Scroll) }
  # -To scrolls the Performance page to one of its parts. -Scale 2 draws twice as many pixels.
  if ($To -and $tab -eq 'TabPerformance') { for ($i = 0; $i -lt 6; $i++) { Settle; Start-Sleep -Milliseconds 250 }; $pg = $win.FindName('PagePerformance'); $pg.ScrollToVerticalOffset($win.FindName($To).TransformToAncestor($pg).Transform((New-Object Windows.Point 0, 0)).Y - 48) }
  Start-Sleep 1; Settle; $root = $win.FindName('Root'); $root.UpdateLayout()
  $v = New-Object Windows.Media.DrawingVisual; $dc = $v.RenderOpen(); $r = New-Object Windows.Rect 0, 0, $root.ActualWidth, $root.ActualHeight
  $dc.DrawRectangle($win.Background, $null, $r); $vb = New-Object Windows.Media.VisualBrush $root; $vb.ViewboxUnits = $vb.ViewportUnits = "Absolute"; $vb.Viewbox = $vb.Viewport = $r; $vb.Stretch = "None"; $dc.DrawRectangle($vb, $null, $r); $dc.Close()
  $b = New-Object Windows.Media.Imaging.RenderTargetBitmap ([int]($root.ActualWidth * $Scale)), ([int]($root.ActualHeight * $Scale)), (96 * $Scale), (96 * $Scale), ([Windows.Media.PixelFormats]::Pbgra32); $b.Render($v)
  $e = New-Object Windows.Media.Imaging.PngBitmapEncoder; $e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b)); $f = [IO.File]::Create("$Out\$tab-$Theme-$W$Tag.png"); $e.Save($f); $f.Close()
}
$win.Hide(); $s.Dispose(); "drawn into $Out"
