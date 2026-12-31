using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Tmn
{
    public partial class MainWindow : Window, IDisposable
    {
        private readonly HeldOrder<ProgramRow> _order = new HeldOrder<ProgramRow>();
        private readonly Dictionary<string, ProgramRow> _rows = new Dictionary<string, ProgramRow>();
        private readonly ObservableCollection<Row> _shown = new ObservableCollection<Row>();
        private readonly SectionRow[] _sections =
        {
            new SectionRow { Section = Section.Apps, Title = L.T("Apps"), Open = true },
            new SectionRow { Section = Section.Background, Title = L.T("In the background"), Open = true },
            new SectionRow { Section = Section.Windows, Title = L.T("Windows"), Open = false }
        };
        private readonly Readout _cpu, _mem, _gpu, _disk, _down, _up, _net;
        private readonly DispatcherTimer _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        private Snapshot _snap;
        private Thread _worker;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private volatile bool _stop, _asleep, _tidy, _gone;   // away: the PC is locked, or someone else is using it
        private DateTime _lastOver = DateTime.MinValue, _lastMove = DateTime.MinValue, _lastKey = DateTime.MinValue, _sortedAt = DateTime.Now;
        private bool _held;
        private Point _lastPoint;
        private HashSet<int> _onlyPids; private string _onlyWhy;   // set by port search, file lookup
        private Forms.NotifyIcon _tray;
        private bool _reallyClose, _closed;
        private HwndSource _source;

        public MainWindow()
        {
            InitializeComponent(); Voice.Watch(LoadTitle, LoadAfter, ToastText, UpdateSaid);
            _cpu = Gauge(L.T("Processor"), 100, Fmt.Pct); _mem = Gauge(L.T("Memory"), 100, Fmt.Pct); _gpu = Gauge(L.T("Graphics"), 100, Fmt.Pct); _net = Gauge(L.T("Network"), 0, Fmt.Rate);
            _disk = Gauge(L.T("Disk"), 100, Fmt.Pct); _down = Gauge(L.T("Download"), 0, Fmt.Rate); _up = Gauge(L.T("Upload"), 0, Fmt.Rate);
            _cpu.Key = "Cpu"; _mem.Key = "Memory"; _gpu.Key = "Gpu"; _disk.Key = "Io"; _net.Key = "Net";
            Gauges.ItemsSource = new[] { _cpu, _mem, _gpu, _disk, _net };
            Graphs.ItemsSource = new[] { _cpu, _mem, _gpu, _disk, _down, _up };
            List.ItemsSource = _shown; Recent.ItemsSource = _recent; OptPills.ItemsSource = _choices; RoomList.ItemsSource = _room; SparedList.ItemsSource = _spared; AwayList.ItemsSource = _away; SetupList.ItemsSource = _setups;
            Width = Math.Min(Settings.Width, SystemParameters.WorkArea.Width); Height = Math.Min(Settings.Height, SystemParameters.WorkArea.Height);
            Topmost = Settings.Top;
            Slot.Keep(Shelf); Glide.Watch(this); NumbersButton.IsChecked = Settings.Numbers; if (Settings.Sort != "Name") LiveRow.Measure = Settings.Sort;
            ShowSortHeads();
            _holdTimer.Tick += (s, e) => CheckHold();
            // Any movement inside the window holds the list, so nothing shifts while the pointer is on its way to a row.
            PreviewMouseMove += (s, e) => { var p = e.GetPosition(this); if (p != _lastPoint) { _lastPoint = p; _lastMove = DateTime.UtcNow; if (!_held) CheckHold(); } };
            StateChanged += (s, e) => OnStateChanged();
            SizeChanged += (s, e) => FitColumns();
            PreviewKeyDown += Window_KeyDown;
            PreviewTextInput += Window_TextInput;
            DragOver += (s, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            Drop += (s, e) => { var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null) FindFileUsers(f); };
            Closing += OnClosing;
            Closed += (s, e) => { _closed = true; if (_reallyClose || !Settings.Tray) Application.Current.Shutdown(); };
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += PreferenceChanged; Microsoft.Win32.SystemEvents.SessionSwitch += SessionSwitched;
        }

        private static Readout Gauge(string label, double max, Func<double, string> f)
        {
            return new Readout { Label = label, Max = max, History = new History(150, f) };
        }

        // ------------------------------------------------------------------ life of the window
        public void Start(bool quiet, bool justUpdated = false)
        {
            new WindowInteropHelper(this).EnsureHandle();
            _source = (HwndSource)PresentationSource.FromVisual(this) ?? HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            _source.AddHook(Hook); Shell.Scale = _source.CompositionTarget.TransformToDevice.M11;
            DpiChanged += (s, e) => { Shell.Scale = e.NewDpi.DpiScaleX; foreach (var r in _rows.Values) r.AskIcon(); _iconOf = null; };
            int round = 2; Native.DwmSetWindowAttribute(_source.Handle, 33, ref round, 4);
            StartSlowdowns(); StartOptimize();
            _worker = new Thread(Work) { IsBackground = true, Name = "Sampler", Priority = ThreadPriority.AboveNormal };
            _worker.SetApartmentState(ApartmentState.STA);
            _asleep = quiet;
            _worker.Start();
            _holdTimer.Start();
            SetUpTray();
            if (!quiet) { Show(); Activate(); }
            StartUpdates(justUpdated);
            WatchSignIn();
            WatchNews();
        }

        /// <summary>For --check: draws the whole window with real data, far outside the screen.</summary>
        internal void TryOut()
        {
            ShowActivated = false; ShowInTaskbar = false; Topmost = false; WindowStartupLocation = WindowStartupLocation.Manual; Left = Top = -32000;
            Show();
            using (var sampler = new Sampler()) Apply(sampler.Take());
            foreach (var tab in new[] { TabPerformance, TabStartup, TabOptimize, TabPrograms }) { tab.IsChecked = true; Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ContextIdle); }
            Hide();
        }

        public void BringUp()
        {
            if (_closed) return;
            _gone = _asleep = false; Pacer.Hurry(true);   // in this order: the sampler lowers TMN again whenever it finds it asleep
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            EndBalloon(); _wake.Set();
            if (_snap != null) { Resort(); }
            _desktopTold = DateTime.MinValue;
        }

        private void OnStateChanged()
        {
            bool min = WindowState == WindowState.Minimized;
            bool wasAsleep = _asleep;
            _asleep = min || _gone;
            if (!_asleep && wasAsleep) { Pacer.Hurry(true); EndBalloon(); _wake.Set(); Resort(); }
            // A maximized borderless window hangs over the screen edge by the border size.
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + SystemParameters.WindowNonClientFrameThickness.Left - 1) : new Thickness(0);
            MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            System.Windows.Automation.AutomationProperties.SetName(MaxButton, WindowState == WindowState.Maximized ? L.T("Restore") : L.T("Maximize"));
        }

        private void OnClosing(object s, System.ComponentModel.CancelEventArgs e)
        {
            if (WindowState == WindowState.Normal) { Settings.Width = ActualWidth; Settings.Height = ActualHeight; }
            Settings.Save();
            if (Settings.Tray && !_reallyClose)
            {
                e.Cancel = true; Hide(); _asleep = true;
                if (!Settings.SeenTray && _tray != null)
                {
                    Settings.SeenTray = true; Settings.Save();
                    _tray.ShowBalloonTip(4000, L.T("TMN is still ready"), _hotKey ? L.T("Press Ctrl+Alt+Esc to open it.") : L.T("Click its icon to open it."), Forms.ToolTipIcon.None);
                }
            }
        }

        /// <summary>A window nobody can see needs no fresh numbers every second, all night long.</summary>
        private void SessionSwitched(object s, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            switch (e.Reason)
            {
                case Microsoft.Win32.SessionSwitchReason.SessionLock: case Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect: case Microsoft.Win32.SessionSwitchReason.RemoteDisconnect:
                    Dispatcher.BeginInvoke(new Action(() => Leave(true))); break;
                case Microsoft.Win32.SessionSwitchReason.SessionUnlock: case Microsoft.Win32.SessionSwitchReason.ConsoleConnect: case Microsoft.Win32.SessionSwitchReason.RemoteConnect:
                    Dispatcher.BeginInvoke(new Action(() => Leave(false))); break;
            }
        }
        internal void Leave(bool away)
        {
            if (_closed) return;
            _gone = away; bool was = _asleep; _asleep = away || !IsVisible || WindowState == WindowState.Minimized;
            if (was && !_asleep) { Pacer.Hurry(true); EndBalloon(); _wake.Set(); Resort(); }
        }

        private void PreferenceChanged(object s, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(Themes.Apply));   // always: a contrast theme may have come or gone
        }

        public void Dispose()
        {
            _stop = true; _wake.Set();
            if (_slow != null) _slow.Finish(); if (_past != null) _past.Finish(); if (_notice != null) _notice.Close();
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= PreferenceChanged; Microsoft.Win32.SystemEvents.SessionSwitch -= SessionSwitched;
            if (_source != null) Native.UnregisterHotKey(_source.Handle, 1);
            EndBalloon(); if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        }

        private IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x0312 && w.ToInt32() == 1) { handled = true; if (IsActive && IsVisible) Close(); else BringUp(); }
            return IntPtr.Zero;
        }

        private bool _hotKey;
        private static System.Drawing.Icon OwnIcon()
        {
            try { return System.Drawing.Icon.ExtractAssociatedIcon(Elevated.ExePath); }
            catch (ArgumentException) { return System.Drawing.SystemIcons.Application; }   // opened from a network folder
        }

        private void SetUpTray()
        {
            if (_source == null) return;
            Native.UnregisterHotKey(_source.Handle, 1);
            if (!Settings.Tray) { if (_tray != null) { EndBalloon(); _tray.Visible = false; _tray.Dispose(); _tray = null; } return; }
            _hotKey = Native.RegisterHotKey(_source.Handle, 1, 0x4003, 0x1B);   // Ctrl+Alt+Esc, no repeat. Not Ctrl+Alt+End: Remote Desktop needs that one.
            if (_tray != null) return;
            _tray = new Forms.NotifyIcon { Text = "TMN", Visible = true, Icon = OwnIcon() };
            _tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) BringUp(); };
            var m = new Forms.ContextMenuStrip();
            m.Items.Add(L.T("Open TMN"), null, (s, e) => BringUp());
            m.Items.Add(L.T("Quit"), null, (s, e) => Quit());
            _tray.ContextMenuStrip = m;
        }

        internal void Quit() { if (_closed) return; _reallyClose = true; Close(); Application.Current.Shutdown(); }

        // ------------------------------------------------------------------ sampling
        private void Work()
        {
            using (var sampler = new Sampler())
            {
                bool first = true; int quiets = 0;
                while (!_stop)
                {
                    Pacer.Hurry(!_asleep);
                    // Nobody is looking: rest, and look only now and then, to remember what slows the PC down.
                    if (_asleep)
                    {
                        _wake.WaitOne(QuietPause); if (_stop) return;
                        if (_asleep)
                        {
                            try { var quiet = sampler.Take(); Remember(quiet); _slower.Tick(quiet); if (_mode.On || _autos) Dispatcher.Invoke(new Action(() => { WatchSetups(quiet); WatchMode(quiet); })); } catch (Exception e) { Log.Write(e); }
                            // What each look leaves behind must not pile up. Only the newest part is cleaned: a full cleanup reads everything, and so brings it all back into memory.
                            if (++quiets == 2 || _tidy) { _tidy = false; GiveBack(); } else if (quiets % 6 == 0) GC.Collect(0);
                            continue;
                        }
                        quiets = 0; first = true;   // the first sample after waking has a stale baseline, so take a quick second one
                    }
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        var snap = sampler.Take();
                        if (_stop) return;
                        Remember(snap); _slower.Tick(snap);
                        Dispatcher.Invoke(new Action(() => Apply(snap)), DispatcherPriority.Background);
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception e) { Log.Write(e); }
                    int rest = first ? 350 : (int)Math.Max(200, 1000 - sw.ElapsedMilliseconds);
                    first = false;
                    _wake.WaitOne(rest);
                }
            }
        }

        /// <summary>Nobody is looking, so what only the window needed goes back to Windows. Once per rest: doing it often would cost more than it gives.</summary>
        private static void GiveBack()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using (var me = Process.GetCurrentProcess()) Native.SetProcessWorkingSetSize(me.Handle, new IntPtr(-1), new IntPtr(-1));
        }

        private int _young = 3;
        private void Apply(Snapshot snap)
        {
            bool firstTime = _snap == null;
            _snap = snap;
            LiveRow.TotalMemory = snap.Stats.MemTotal;
            if (snap.Stats.HasNet && !_hasNet) { _hasNet = true; FitColumns(); }
            foreach (var p in snap.Programs)
            {
                ProgramRow row;
                if (!_rows.TryGetValue(p.Key, out row)) _rows[p.Key] = row = new ProgramRow(p);
                if (row.State == EndState.Ended || row.State == EndState.Closed)
                {
                    // A sample taken before the end can arrive after it. Only truly newer processes bring a row back.
                    if (snap.When < row.EndDone || !p.Procs.Exists(row.IsComeback)) continue;
                    bool ended = row.State == EndState.Ended;
                    row.State = EndState.None;
                    if (ended && (snap.When - row.EndedAt).TotalSeconds < 4 && !row.Relaunched)   // nobody reopens something by hand that fast
                        ShowToast(L.F("{0} started again by itself. Another program or a Windows service is restarting it.", p.Name), null, null);
                    row.Relaunched = false;
                }
                var held = _slower.Find(p.Key); row.Slowed = held != null && held.Running;
                row.Update(p);
            }
            // The first sample can't know yet how busy anyone is. Once it is known the list is put in order, unless someone already points at it.
            if (_young > 0 && --_young == 0 && !_held && !List.IsMouseOver && List.SelectedItems.Count == 0) Resort();
            Refresh(firstTime);
            if (firstTime)
            {
                // A newer TMN was downloaded, but Ctrl+Shift+Esc opens the copy made when that was switched on.
                var older = Elevated.OlderCopy(Microsoft.Win32.RegistryHive.LocalMachine, Elevated.InstalledPath, Entry.Mine);
                if (older != null) ShowToast(L.F("Ctrl+Shift+Esc still opens the older TMN {0}.", older.ToString(3)), L.T("Update it"), UpdateCopy);
            }
            UpdateGauges(snap);
            UpdateLoad(snap);
            UpdateStartup();
            UpdateSlowdowns(); UpdatePast(); UpdateMemory(snap);
            WatchSetups(snap); WatchMode(snap); UpdateOptimize();
            WatchHung();
            WatchDesktop();
            UpdateDetails();
        }

        /// <summary>Decides what the list shows. The only place rows may appear, leave or move.</summary>
        private void Refresh(bool force = false)
        {
            if (_snap == null) return;
            bool hold = (_held || List.IsMouseOver) && !force;
            var live = new HashSet<ProgramRow>();
            var known = new HashSet<ProgramRow>(_order.Items);
            foreach (var p in _snap.Programs)
            {
                ProgramRow r;
                if (!_rows.TryGetValue(p.Key, out r) || r.State == EndState.Ended) continue;
                // A program that has only just started hasn't opened its window yet. Listing it now would put it in the
                // background and make it hop to Apps a second later, so it waits until its place is clear.
                if (!known.Contains(r) && !force && p.Section == Section.Background && p.Procs.TrueForAll(x => (_snap.When - x.Started).TotalSeconds < 2.5)) continue;
                live.Add(r);
            }
            foreach (var r in _order.Items)
            {
                if (live.Contains(r)) continue;
                if (r.State != EndState.Ended && r.State != EndState.Closed) { r.State = EndState.Closed; r.EndedAt = _snap.When; r.EndedScope = null; }   // by the sample's clock: it may have started again since
            }
            if (!hold)
                foreach (var r in live) if (r.Section != r.Program.Section) { r.Section = r.Program.Section; _order.Remove(r); }
            _order.Update(live, hold, Compare);
            if (!hold)
            {
                // Rows that ended are remembered a little longer: a sample from before the end may still arrive, and
                // something may start the program again.
                var there = new HashSet<string>(_snap.Programs.Select(p => p.Key));
                foreach (var k in _rows.Where(kv => !there.Contains(kv.Key) && !live.Contains(kv.Value) && (DateTime.Now - (kv.Value.EndDone > kv.Value.EndedAt ? kv.Value.EndDone : kv.Value.EndedAt)).TotalSeconds > 20).Select(kv => kv.Key).ToList()) _rows.Remove(k);
            }

            foreach (var r in _order.Items) if (r.Open && live.Contains(r)) r.UpdateChildren(hold);
            // The search found something, the person ended it, and nothing else matches: that search is done.
            if (!hold && (Search.Text.Length > 0 || _onlyPids != null) && (DateTime.Now - _lastEnd).TotalSeconds < 15 && !_order.Items.Any(r => Matches(r, Search.Text.Trim())))
            { _lastEnd = DateTime.MinValue; ClearSearch(); }
            int at = List.SelectedIndex; bool focus = List.IsKeyboardFocusWithin;
            Lay();
            if (focus && at >= 0 && List.SelectedIndex < 0)
            {
                // The selected row left. Keep the keyboard where it was instead of throwing it back to the top.
                var next = _shown.Skip(Math.Min(at, _shown.Count)).Concat(_shown.Take(at).Reverse()).FirstOrDefault(r => r is LiveRow && ((LiveRow)r).State == EndState.None);
                if (next != null) FocusRow(next);   // focused, not selected: a second Del must not end a neighbour
            }
            // Something TMN opened again on request: show where it landed.
            if (_reveal != null && !hold)
            {
                var back = _shown.OfType<ProgramRow>().FirstOrDefault(r => r.Key == _reveal && r.State == EndState.None);
                if (back != null)
                {
                    _reveal = null;
                    if (List.SelectedItems.Count == 0) List.SelectedItem = back;
                    List.ScrollIntoView(back);
                }
                else if (DateTime.UtcNow > _revealUntil) _reveal = null;
            }
            UpdateFooter();
        }
        private string _reveal; private DateTime _revealUntil;

        private void Lay()
        {
            string q = Search.Text.Trim();
            bool filtering = q.Length > 0 || _onlyPids != null;
            var target = new List<Row>(_shown.Count + 16);
            int found = 0;
            foreach (var s in _sections)
            {
                var rows = _order.Items.Where(r => r.Section == s.Section && (!filtering || Matches(r, q))).ToList();
                int alive = rows.Count(r => r.State != EndState.Ended && r.State != EndState.Closed);
                s.Forced = filtering;
                s.Count = s.Section == Section.Windows ? L.N(rows.Sum(r => r.Program.Procs.Count), "process", "processes") : L.N(alive, "program", "programs");
                if (rows.Count == 0) continue;
                found += rows.Count;
                target.Add(s);
                if (!s.Open && !filtering) continue;
                foreach (var r in rows) { target.Add(r); if (r != _opened) continue; target.Add(_detail); if (r.HasMany) target.AddRange(r.Children); }
            }
            if (_opened != null && !target.Contains(_opened)) { _opened.Open = false; _opened = null; }
            Sync(target);
            Empty.Visibility = found == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (found == 0) OfferToOpen(_onlyPids == null ? q : "");
            if (found == 0) EmptyText.Text = _onlyWhy ?? L.F("Nothing running matches \u201C{0}\u201D.", q);
        }

        private bool Matches(ProgramRow r, string q)
        {
            r.Match = "";
            if (_onlyPids != null) return r.Program.Procs.Exists(p => _onlyPids.Contains(p.Pid));
            foreach (string word in q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string w = word;
                Func<string, bool> has = s => s != null && s.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0;
                if (has(r.Name) || has(r.Program.Publisher)) continue;
                int pid; bool isNum = int.TryParse(w, out pid);
                var hit = r.Program.Procs.Find(p => has(p.Name) || has(p.Label) || (isNum && p.Pid == pid));
                if (hit != null) { r.Match = has(hit.Name) ? hit.Name : has(hit.Label) ? hit.Label : hit.Name + ", " + hit.Pid; continue; }
                return false;
            }
            return true;
        }

        /// <summary>Makes the visible collection equal the target with the fewest changes, so selection and scroll survive.</summary>
        private void Sync(List<Row> target)
        {
            var want = new HashSet<Row>(target);
            for (int i = _shown.Count - 1; i >= 0; i--) if (!want.Contains(_shown[i])) _shown.RemoveAt(i);
            for (int i = 0; i < target.Count; i++)
            {
                if (i < _shown.Count && ReferenceEquals(_shown[i], target[i])) continue;
                int at = -1;
                for (int j = i + 1; j < _shown.Count; j++) if (ReferenceEquals(_shown[j], target[i])) { at = j; break; }
                if (at >= 0) _shown.Move(at, i); else _shown.Insert(i, target[i]);
            }
        }

        // ------------------------------------------------------------------ holding still
        private void CheckHold()
        {
            var now = DateTime.UtcNow;
            bool over = IsVisible && List.IsMouseOver && (IsActive || (now - _lastMove).TotalSeconds < 15);
            if (over || (List.ContextMenu != null && List.ContextMenu.IsOpen)) _lastOver = now;
            if (List.IsKeyboardFocusWithin && (now - _lastKey).TotalSeconds < 5) _lastOver = now;
            bool hold = (now - _lastOver).TotalMilliseconds < 900 || (IsMouseOver && (now - _lastMove).TotalMilliseconds < 1500);
            if (hold == _held) return;
            _held = hold;
            Refresh();
        }

        private int Compare(ProgramRow a, ProgramRow b)
        {
            int c = a.Section.CompareTo(b.Section);
            if (c != 0) return c;
            if (a.Hung != b.Hung) return a.Hung ? -1 : 1;   // stuck programs first: they are why you came
            switch (Settings.Sort)
            {
                case "Cpu": c = b.AvgCpu.CompareTo(a.AvgCpu); break;
                case "Memory": c = b.Program.Memory.CompareTo(a.Program.Memory); break;
                case "Gpu": c = b.AvgGpu.CompareTo(a.AvgGpu); break;
                case "Io": c = b.AvgIo.CompareTo(a.AvgIo); break;
                case "Net": c = b.AvgNet.CompareTo(a.AvgNet); break;
            }
            if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
        }

        private void Resort()
        {
            _order.Resort(Compare);
            _sortedAt = DateTime.Now;
            Refresh();
        }

        private void Sort_Click(object s, RoutedEventArgs e)
        {
            Settings.Sort = (string)((FrameworkElement)s).Tag;
            if (Settings.Sort != "Name") { _own = null; _picked = _trouble != null; Show(Settings.Sort); } else ShowSortHeads();
            Resort();
            if (_shown.Count > 0) List.ScrollIntoView(_shown[0]);
        }
        private void Resort_Click(object s, RoutedEventArgs e) { Resort(); }

        private void ShowSortHeads()
        {
            foreach (var g in new[] { _cpu, _mem, _gpu, _disk, _net }) g.Chosen = g.Key == LiveRow.Measure;
            foreach (var h in new[] { Tuple.Create(HeadName, L.T("Name")), Tuple.Create(HeadCpu, L.T("Processor")), Tuple.Create(HeadMem, L.T("Memory")), Tuple.Create(HeadGpu, L.T("Graphics")), Tuple.Create(HeadIo, L.T("Read/write")), Tuple.Create(HeadNet, L.T("Network")) })
            {
                bool on = (string)h.Item1.Tag == Settings.Sort;
                h.Item1.Content = h.Item2;
                h.Item1.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                if (on) h.Item1.SetResourceReference(ForegroundProperty, "Ink"); else h.Item1.ClearValue(ForegroundProperty);
                System.Windows.Automation.AutomationProperties.SetName(h.Item1, L.F(on ? "Sort by {0}, current" : "Sort by {0}", h.Item2.ToLower()));
            }
        }

        private void UpdateFooter()
        {
            string by = Settings.Sort == "Name" ? L.T("name") : Settings.Sort == "Cpu" ? L.T("processor use") : Settings.Sort == "Memory" ? L.T("memory") : Settings.Sort == "Gpu" ? L.T("graphics use") : Settings.Sort == "Net" ? L.T("network use") : L.T("reading and writing");
            string t = L.F("Sorted by {0} at {1}. Nothing moves until you sort again.", by, _sortedAt.ToString("t"));
            if (_held && (_order.WaitingCount > 0 || _order.GoneCount > 0))
            {
                var parts = new List<string>();
                if (_order.WaitingCount > 0) parts.Add(L.N(_order.WaitingCount, "new program", "new programs"));
                if (_order.GoneCount > 0) parts.Add(L.F("{0} closed", _order.GoneCount));
                t = L.F("Holding still while you point. {0} will update when you move away.", string.Join(", ", parts));
            }
            if (Footer.Text != t) Footer.Text = t;
            ResortButton.IsEnabled = _order.OutOfPlace(Compare) > 0;
        }

        // ------------------------------------------------------------------ gauges
        private void UpdateGauges(Snapshot snap)
        {
            var s = snap.Stats;
            _cpu.History.Add(s.Cpu); _cpu.Value = s.Cpu.ToString("0") + "%"; _cpu.Hot = s.Cpu >= 85;
            double mem = s.MemTotal == 0 ? 0 : 100.0 * s.MemUsed / s.MemTotal;
            _mem.History.Add(mem); _mem.Value = mem.ToString("0") + "%"; _mem.Hot = mem >= 88;
            _gpu.History.Add(s.Gpu); _gpu.Value = s.HasGpu ? s.Gpu.ToString("0") + "%" : L.T("None"); _gpu.Hot = s.Gpu >= 90;
            _disk.History.Add(s.DiskActive); _disk.Value = s.DiskActive.ToString("0") + "%"; _disk.Hot = s.DiskActive >= 90;
            _down.History.Add(s.NetDown); _down.Value = Fmt.Rate(s.NetDown); _up.History.Add(s.NetUp); _up.Value = Fmt.Rate(s.NetUp);

            Blame(_cpu, r => r.AvgCpu, 2, Fmt.Pct, L.F("{0} processes", s.Processes));
            Blame(_mem, r => r.Program.Memory, 1, v => Fmt.Bytes(v), L.F("{0} of {1}", Fmt.Bytes(s.MemUsed), Fmt.Bytes(s.MemTotal)));
            Blame(_gpu, r => r.AvgGpu, 2, Fmt.Pct, s.HasGpu ? "" : L.T("No graphics counters here"));
            // What a program reads can come from memory without touching the disk. Nobody is named for more than the disk really did.
            _diskAvg += (s.DiskBytes - _diskAvg) * .2;
            Blame(_disk, r => r.AvgIo <= _diskAvg * 1.3 ? r.AvgIo : 0, 2e6, Fmt.Rate, L.F("{0} in total", Fmt.Rate(s.DiskBytes)));
            Blame(_down, r => r.AvgNet, 20e3, Fmt.Rate, "");
            _down.Detail = L.F("{0} upload", Fmt.Rate(s.NetUp)); _up.Story = L.T("Everything this PC sends"); _down.Story = _down.Culprit == null ? L.T("Everything this PC receives") : L.F("{0} sends and receives the most, {1}", _down.Culprit.Name, Fmt.Rate(_down.Culprit.AvgNet));
            foreach (Readout g in Graphs.Items) g.Tick();
            _cpu.Short = _cpu.Value; _mem.Short = Fmt.Bytes(s.MemUsed); _gpu.Short = _gpu.Value; _disk.Short = _disk.Value; _net.Short = Fmt.Rate(s.NetDown + s.NetUp);
            _net.Detail = L.F("{0} download, {1} upload", Fmt.Rate(s.NetDown), Fmt.Rate(s.NetUp));
            // Reading and network have no fixed top, so the longest line is the one who does the most.
            LiveRow.FullIo = Math.Max(20e6, _rows.Values.Max(r => r.State == EndState.None ? r.Program.IoRate : 0)); LiveRow.FullNet = Math.Max(1e6, _rows.Values.Max(r => r.State == EndState.None ? r.Program.NetRate : 0));

            if (PagePerformance.Visibility == Visibility.Visible && CoresButton.IsChecked == true)
            {
                Cores.ItemsSource = s.Cores.Select((c, i) => new { Height = Math.Max(1, c * .64), Tip = L.F("Core {0}: {1}", i + 1, Fmt.Pct(c)) }).ToList();
                PerfFacts.Text = L.F("{0}, {1} and {2}. This PC has been on for {3}.\nWindows has promised {4} of memory to programs, out of {5} it could. It keeps {6} of recent files in memory and gives that back when needed.", L.N(s.Processes, "process", "processes"), L.N(s.Threads, "thread", "threads"), L.N(s.Handles, "handle", "handles"), Fmt.Span(s.Uptime), Fmt.Bytes(s.CommitUsed), Fmt.Bytes(s.CommitLimit), Fmt.Bytes(s.MemCached));
            }
        }

        private double _diskAvg;
        private void Blame(Readout g, Func<ProgramRow, double> by, double least, Func<double, string> show, string detail)
        {
            ProgramRow top = null; double best = least;
            foreach (var r in _rows.Values)
            {
                if (r.State == EndState.Ended || r.State == EndState.Closed) continue;
                if (r.Program.IsSelf && r.CpuHistory.Count < 12) continue;   // our own start-up isn't news
                double v = by(r); if (v > best) { best = v; top = r; }
            }
            // Don't flip between two programs that are neck and neck.
            if (g.Culprit != null && top != null && g.Culprit != top && _rows.ContainsKey(g.Culprit.Key) && g.Culprit.State == EndState.None && by(g.Culprit) > best * .8) { top = g.Culprit; best = by(top); }
            g.Culprit = top;
            g.Detail = detail.Length > 0 ? detail : null;
            g.Story = top == null ? (detail.Length > 0 ? detail : L.T("Nothing heavy")) : g == _mem ? L.F("{0} uses {1}, {2} in use", top.Name, show(best), detail) : L.F("{0} uses {1}, the most", top.Name, show(best));
        }

        private void Reveal(ProgramRow r)
        {
            TabPrograms.IsChecked = true;
            if (Search.Text.Length > 0 || _onlyPids != null) ClearSearch();
            var sec = _sections.First(x => x.Section == r.Section);
            if (!sec.Open) { sec.Open = true; Lay(); }
            if (!_shown.Contains(r)) return;
            List.SelectedItems.Clear(); List.SelectedItem = r;
            Open(r); List.ScrollIntoView(r);
        }

        // ------------------------------------------------------------------ search
        private void Search_TextChanged(object s, TextChangedEventArgs e)
        {
            string q = Search.Text.Trim();
            SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _onlyPids = null; _onlyWhy = null;
            string num = q.StartsWith(":") ? q.Substring(1) : q.StartsWith("port ", StringComparison.OrdinalIgnoreCase) ? q.Substring(5).Trim() : null;
            int port;
            if (num != null)
            {
                _onlyPids = new HashSet<int>();
                if (int.TryParse(num, out port) && port > 0 && port < 65536) { _onlyPids = Ports.PidsOn(port); _onlyWhy = L.F("Nothing is using port {0}.", port); }
                else _onlyWhy = L.T("Type a port number after the colon, like :3000.");
            }
            SearchClear.Visibility = Search.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            TabPrograms.IsChecked = true;
            Lay();
        }

        private void ClearSearch() { _onlyPids = null; _onlyWhy = null; if (Search.Text.Length > 0) Search.Text = ""; else Lay(); SearchClear.Visibility = Visibility.Collapsed; }
        private void SearchClear_Click(object s, RoutedEventArgs e) { ClearSearch(); }

        private void Search_KeyDown(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { ClearSearch(); e.Handled = true; }
            if (e.Key == Key.Down || e.Key == Key.Enter)
            {
                var first = _shown.OfType<ProgramRow>().FirstOrDefault();
                if (first != null) { List.SelectedItems.Clear(); List.SelectedItem = first; FocusRow(first); }
                else if (e.Key == Key.Enter && !e.IsRepeat) OpenTypedNow(Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift));   // the same keys as in the Start menu
                e.Handled = true;
            }
        }

        private void FocusRow(object row)
        {
            List.ScrollIntoView(row); List.UpdateLayout();
            var c = List.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;
            if (c != null) c.Focus();
        }

        private void FileLock_Click(object s, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = L.T("Which file is stuck?"), CheckFileExists = true, Multiselect = true };
            if (d.ShowDialog(this) == true) FindFileUsers(d.FileNames);
        }

        private const int MostFiles = 20000;
        private int _fileSearch;
        private async void FindFileUsers(string[] paths)
        {
            int mine = ++_fileSearch;   // only the last thing dropped counts
            string name = paths.Length == 1 ? System.IO.Path.GetFileName(paths[0].TrimEnd('\\')) : L.F("{0} files", paths.Length);
            if (name.Length == 0) name = paths[0];   // a whole drive
            ShowToast(L.F("Looking for what is using {0}\u2026", name), null, null); _toastTimer.Stop();
            int count = 0; bool all = true; HashSet<int> pids = null;
            try
            {
                // Big folders and slow drives take a while, so none of this happens on the window's own thread.
                pids = await System.Threading.Tasks.Task.Run(() =>
                {
                    var files = new List<string>();
                    foreach (string p in paths)
                    {
                        if (System.IO.File.Exists(p)) { files.Add(p); continue; }
                        bool whole; files.AddRange(FileLocks.FilesIn(p, Math.Max(0, MostFiles - files.Count), out whole)); all &= whole;
                    }
                    count = files.Count;
                    return count == 0 ? new HashSet<int>() : FileLocks.PidsHolding(files.ToArray());
                });
            }
            catch (Exception e) { Log.Write(e); }
            if (mine != _fileSearch || _closed) return;
            if (pids == null) { ShowToast(L.F("Windows couldn\u2019t say what is using {0}.", name), null, null); return; }
            if (pids.Count == 0)
            {
                ShowToast(count == 0 ? (all ? L.F("There are no files in {0} to check.", name) : L.F("TMN may not look inside {0}.", name))
                    : all ? L.F("Nothing is using {0}.", name) : L.F("Nothing is using the {0} files TMN could check in {1}. It couldn\u2019t check all of them.", count.ToString("N0"), name), null, null);
                return;
            }
            TabPrograms.IsChecked = true;
            Search.Text = "";
            _onlyPids = pids; _onlyWhy = L.F("The program using {0} has closed.", name);
            SearchClear.Visibility = Visibility.Visible;
            Lay();
            ShowToast(L.F("Showing what is using {0}.", name), L.T("Show all programs"), ClearSearch);
        }

        // Drag the target onto any window to find its program.
        private void Pick_Down(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Mouse.OverrideCursor = Cursors.Cross;
            PickButton.CaptureMouse();
            int self = Process.GetCurrentProcess().Id;
            ProgramRow over = null;
            MouseEventHandler move = null; MouseButtonEventHandler up = null; MouseEventHandler lost = null;
            Action done = () => { PickButton.MouseMove -= move; PickButton.MouseLeftButtonUp -= up; PickButton.LostMouseCapture -= lost; Mouse.OverrideCursor = null; PickHint.Text = ""; };
            move = (a, b) =>
            {
                int pid = WindowPick.PidUnderPointer();
                over = pid == self ? null : _order.Items.FirstOrDefault(r => r.Program.Procs.Exists(p => p.Pid == pid));
                PickHint.Text = over == null ? L.T("Let go over a window.") : over.Name;
            };
            up = (a, b) => { done(); PickButton.ReleaseMouseCapture(); if (over != null) { Reveal(over); Activate(); } };
            lost = (a, b) => done();
            PickButton.MouseMove += move; PickButton.MouseLeftButtonUp += up; PickButton.LostMouseCapture += lost;
        }

        // ------------------------------------------------------------------ keyboard and small clicks
        private void Window_KeyDown(object s, KeyEventArgs e)
        {
            // Windows reports AltGr as Ctrl+Alt, and on many keyboards AltGr with a letter types a character.
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0 && (Keyboard.Modifiers & ModifierKeys.Alt) == 0;
            if (ctrl && e.Key == Key.F) { TabPrograms.IsChecked = true; Search.Focus(); Search.SelectAll(); e.Handled = true; }
            else if (ctrl && e.Key == Key.Z && !Search.IsKeyboardFocused && _recent.Count > 0) { ReopenRecent(_recent[0]); e.Handled = true; }
            else if (ctrl && e.Key == Key.N) { Run_Click(null, null); e.Handled = true; }
            else if (e.Key == Key.F5) { Resort(); e.Handled = true; }
            else if (ctrl && (e.Key == Key.D1 || e.Key == Key.NumPad1)) TabPrograms.IsChecked = true;
            else if (ctrl && (e.Key == Key.D2 || e.Key == Key.NumPad2)) TabPerformance.IsChecked = true;
            else if (ctrl && (e.Key == Key.D3 || e.Key == Key.NumPad3)) TabStartup.IsChecked = true;
            else if (ctrl && (e.Key == Key.D4 || e.Key == Key.NumPad4)) TabOptimize.IsChecked = true;
            else if (e.Key == Key.Escape && !Search.IsKeyboardFocused)
            {
                if (CancelQuestions()) { }
                else if (Toast.Visibility == Visibility.Visible) HideToast();
                else if (_onlyPids != null || Search.Text.Length > 0) ClearSearch();
                else if (List.SelectedItems.Count > 0) List.SelectedItems.Clear(); else Open(null);
            }
        }

        private void Window_TextInput(object s, TextCompositionEventArgs e)
        {
            // Just start typing: it goes to the search box.
            if (Search.IsKeyboardFocused || PagePrograms.Visibility != Visibility.Visible || e.Text.Length == 0 || char.IsControl(e.Text[0]) || e.Text == " ") return;
            Search.Focus(); Search.Text += e.Text; Search.CaretIndex = Search.Text.Length; e.Handled = true;
        }

        private void List_KeyDown(object s, KeyEventArgs e)
        {
            _lastKey = DateTime.UtcNow; if (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.PageUp || e.Key == Key.PageDown || e.Key == Key.Home || e.Key == Key.End) _walked = DateTime.UtcNow;
            var prog = List.SelectedItem as ProgramRow;
            if (e.Key == Key.Delete) { if (!e.IsRepeat) EndSelected(); e.Handled = true; }
            else if (prog != null && (e.Key == Key.Right || e.Key == Key.Left || e.Key == Key.Enter))
            {
                if (e.OriginalSource is ButtonBase) return;   // a button in the details
                SetOpen(prog, e.Key == Key.Enter ? !prog.Open : e.Key == Key.Right);
                e.Handled = true;
            }
        }

        private void Expand_Click(object s, RoutedEventArgs e) { var r = ((FrameworkElement)s).DataContext as ProgramRow; if (r != null) SetOpen(r, !r.Open); }
        private void SetOpen(ProgramRow r, bool open)
        {
            if (r.Open == open) return;
            if (open && (List.SelectedItems.Count != 1 || List.SelectedItem != r)) { _walked = DateTime.UtcNow; List.SelectedItems.Clear(); List.SelectedItem = r; }
            Open(open ? r : null);
        }

        // ------------------------------------------------------------------ one program at a time shows its details, under its row
        private ProgramRow _opened; private readonly DetailRow _detail = new DetailRow(); private DateTime _walked = DateTime.MinValue;
        private void Open(ProgramRow r)
        {
            if (r == _opened) { UpdateDetails(); return; }
            // What was open above this row closes, and everything below it would jump up. The list is scrolled by as much, so the row stays under the pointer.
            var view = r == null ? null : ViewOf(List); double before = view == null ? 0 : TopOf(r, view);
            if (_opened != null) _opened.Open = false;
            _opened = r;
            if (r != null) { r.Open = true; r.Children.Clear(); r.UpdateChildren(false); FillOne(r); }
            Lay(); UpdateDetails();
            if (view == null) return;
            List.UpdateLayout(); double after = TopOf(r, view);
            if (!double.IsNaN(before) && !double.IsNaN(after) && Math.Abs(after - before) > .5) { view.ScrollToVerticalOffset(view.VerticalOffset + after - before); List.UpdateLayout(); }
            // Bring the details into view, but never so far that the row itself leaves its place at the top.
            double top = TopOf(r, view); var c = List.ItemContainerGenerator.ContainerFromItem(_detail) as FrameworkElement; if (double.IsNaN(top)) return;
            double need = c == null ? 120 : top + 46 + c.ActualHeight - view.ViewportHeight;
            if (need > 0 && !List.IsMouseOver) view.ScrollToVerticalOffset(view.VerticalOffset + Math.Min(need, top)); else if (need > 0) Glide.Move(view, Math.Min(need, top), SystemParameters.ClientAreaAnimation);
        }
        private double TopOf(ProgramRow r, ScrollViewer view)
        {
            var c = List.ItemContainerGenerator.ContainerFromItem(r) as FrameworkElement;
            return c == null || !c.IsVisible ? double.NaN : c.TranslatePoint(new Point(0, 0), view).Y;
        }
        private static ScrollViewer ViewOf(DependencyObject d)
        {
            var v = d as ScrollViewer; if (v != null) return v;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) { v = ViewOf(VisualTreeHelper.GetChild(d, i)); if (v != null) return v; }
            return null;
        }
        /// <summary>A click on the details is not a click on a row of the list.</summary>
        private void Detail_Down(object s, MouseButtonEventArgs e) { e.Handled = true; }

        private void Numbers_Click(object s, RoutedEventArgs e) { Settings.Numbers = NumbersButton.IsChecked == true; FitColumns(); }
        private void ChooseNone_Click(object s, RoutedEventArgs e) { List.SelectedItems.Clear(); }

        private void Section_Click(object s, RoutedEventArgs e) { var r = ((FrameworkElement)s).DataContext as SectionRow; if (r != null) { r.Open = !r.Open; Lay(); } }

        private void Tab_Checked(object s, RoutedEventArgs e)
        {
            if (PageOptimize == null) return;
            PagePrograms.Visibility = TabPrograms.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PagePerformance.Visibility = TabPerformance.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageStartup.Visibility = TabStartup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageOptimize.Visibility = TabOptimize.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (TabOptimize.IsChecked == true) LoadOptimize();
            if (TabStartup.IsChecked == true) LoadStartup();
            if (TabPerformance.IsChecked == true) { UpdateSlowdowns(true); UpdatePast(true); if (_snap != null) UpdateMemory(_snap); Cores.ItemsSource = null; }
        }

        private bool _hasNet;
        private void FitColumns()
        {
            double w = ActualWidth; bool all = Settings.Numbers, small = w < 1000, tiny = w < 900;
            Resources["Headline"] = w < 860 ? 22.0 : small ? 26.0 : 30.0; AnswerArea.Height = ActualHeight < 620 ? 150 : 172;
            Resources["OneVis"] = all ? Visibility.Collapsed : Visibility.Visible; Resources["ManyVis"] = Heads.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
            GridLength none = new GridLength(0), one = new GridLength(1, GridUnitType.Star);
            Resources["WName"] = new GridLength(small ? 172 : 212); Resources["WCtl"] = new GridLength(small ? 126 : 132); Resources["WOne"] = all ? none : new GridLength(small ? 86 : 90);
            Resources["WWords"] = all ? none : one; Resources["WordsMax"] = Math.Max(120, w - (small ? 610 : 680));
            Resources["WCpu"] = Resources["WMem"] = Resources["WGpu"] = Resources["WIo"] = all ? one : none; Resources["WNet"] = all && _hasNet ? one : none; HeadNet.Visibility = _hasNet ? Visibility.Visible : Visibility.Collapsed;
            Footer.Visibility = tiny ? Visibility.Collapsed : Visibility.Visible; ShowEarlier();
            SearchBox.Width = tiny ? 146 : small ? 240 : 290; SearchHint.Text = L.T(tiny ? "Find a program" : "Find a program, or a port like :3000");
            foreach (var t in new[] { TabPrograms, TabPerformance, TabStartup, TabOptimize }) t.FontSize = tiny ? 17 : 19;
        }

        private void Minimize_Click(object s, RoutedEventArgs e) { WindowState = WindowState.Minimized; }
        private void Maximize_Click(object s, RoutedEventArgs e) { WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }
        private void Close_Click(object s, RoutedEventArgs e) { Close(); }
    }
}
