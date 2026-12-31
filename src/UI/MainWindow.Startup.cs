using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Tmn
{
    /// <summary>What weighs on the PC now, and what starts by itself.</summary>
    public partial class MainWindow
    {
        // ------------------------------------------------------------------ nothing is busy, but it feels slow
        private DateTime _factsAt; private string _worth = "";
        private void Feels_Click(object s, RoutedEventArgs e) { FactsPopup.IsOpen = true; }
        private void ShowFacts()
        {
            if (!_load.Calm || (DateTime.UtcNow - _factsAt).TotalSeconds < 60) return;
            _factsAt = DateTime.UtcNow;
            var pc = PcFacts.Read(); var worth = pc.Worth(_slow == null ? new List<Slowdown>() : _slow.All(), DateTime.UtcNow);
            _worth = string.Join(" ", worth.Select(f => f.Title + ".")); var there = FactList.ItemsSource as List<Fact>;
            if (there == null || !there.Select(f => f.Title + f.Why).SequenceEqual(worth.Select(f => f.Title + f.Why))) FactList.ItemsSource = worth;
            FactsFine.Text = pc.Fine; FactsFine.Visibility = worth.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        private void Fact_Click(object s, RoutedEventArgs e)
        {
            var f = ((FrameworkElement)s).DataContext as Fact; if (f == null) return;
            FactsPopup.IsOpen = false; if (f.Go == "earlier") { Earlier_Click(s, e); return; }
            try { using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f.Go) { UseShellExecute = true })) { } }
            catch (System.ComponentModel.Win32Exception) { ShowToast(L.T("Windows couldn\u2019t open its settings."), null, null); }
        }

        // ------------------------------------------------------------------ startup page
        private List<StartupRow> _startup = new List<StartupRow>();
        private SignInRecord _signIn, _signInBefore; private bool _measuring; private int _startupAsk; private DateTime _startupLive; private bool _startupDue;
        private readonly Dictionary<string, HashSet<string>> _offWith = new Dictionary<string, HashSet<string>>();   // what switching a whole program off really changed

        /// <summary>When TMN itself opens early in a sign-in, it measures that one without being asked.</summary>
        private void WatchSignIn()
        {
            if (Environment.GetEnvironmentVariable("TMN_INSTANCE") != null && Environment.GetEnvironmentVariable("TMN_SIGNIN") == null) return;
            new Thread(() =>
            {
                if (!SignInRecord.Fresh) return;
                _measuring = true;
                bool ok = SignInRecord.Run(() => _stop);
                _measuring = false;
                if (!_stop) Dispatcher.BeginInvoke(new Action(() => { _startupDue = ok; ShowMeasuring(); }));
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Sign-in" }.Start();
        }

        // ------------------------------------------------------------------ something new starts by itself
        private StartupNews _news;   // null in --check, which must leave no trace
        private string _newsText; private DateTime _newsNext;
        private void WatchNews()
        {
            _news = new StartupNews(System.IO.Path.Combine(Settings.Folder, "startup.txt"));
            int wait; if (!int.TryParse(Environment.GetEnvironmentVariable("TMN_NEWS"), out wait)) wait = 60;   // seconds; not while the PC is still busy starting
            _newsNext = DateTime.Now.AddSeconds(wait);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Min(wait, 30)) };
            t.Tick += (s, e) =>
            {
                // Told when someone can see it, and never over another message.
                if (_newsText != null && !_gone && IsVisible && WindowState != WindowState.Minimized && Toast.Visibility != Visibility.Visible)
                {
                    if (PageStartup.Visibility != Visibility.Visible) ShowToast(_newsText, L.T("Show"), () => TabStartup.IsChecked = true);
                    else _startupDue = true;   // not under someone's pointer
                    _newsText = null;
                }
                if (DateTime.Now >= _newsNext) LookNow();
            };
            t.Start(); _newsEvery = wait == 60 ? 6 : wait / 3600.0;
        }
        private double _newsEvery;
        private void LookNow()
        {
            _newsNext = DateTime.Now.AddHours(_newsEvery);
            new Thread(() =>
            {
                Pacer.StepAside();
                try { var groups = Startup.Groups(); Know(groups); var fresh = LookForNews(groups); if (fresh != null) Dispatcher.BeginInvoke(new Action(() => _newsText = fresh)); }
                catch (Exception ex) { Log.Write(ex); }
                _tidy = true;   // the list takes some 15 MB to read. Not cleaned up here: everyone would wait for this thread, which gets no time on a busy PC
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = L.T("Startup news") }.Start();
        }

        // ------------------------------------------------------------------ does the selected program start by itself?
        private volatile List<StartupGroup> _starters; private bool _startersAsked;
        /// <summary>Kept from every reading that happens anyway. Reading the list takes a second of processor time, so nothing is read twice for this.</summary>
        private void Know(List<StartupGroup> groups) { _starters = groups.FindAll(g => g.Zone == Zone.Programs); }
        private void ShowStarter(ProgramRow r)
        {
            var known = _starters; StartupGroup g = null;
            if (known != null && r.Program.Section != Section.Windows && !r.Program.IsShell) g = known.Find(x => x.Items.Exists(i => SignInRecord.IsFrom(i, r.Program.Main)));
            // The first program someone looks at brings the regular look forward, instead of adding one.
            else if (known == null && !_startersAsked && _news != null) { _startersAsked = true; LookNow(); }
            DStart.Visibility = g == null ? Visibility.Collapsed : Visibility.Visible; if (g == null) { DStart.DataContext = null; return; }
            var row = DStart.DataContext as StartupRow; if (row == null || row.Group != g) DStart.DataContext = row = new StartupRow(g, null);
            string how = row.HasMany ? L.F("In {0} ways. The Startup page lists them.", row.Items.Count) : row.How + "."; if (row.HasAdvice) how += " " + row.Advice; if (DStartText.Text != how) DStartText.Text = how;
        }
        private string LookForNews(List<StartupGroup> groups)
        {
            if (_news == null || Startup.TasksUnread) return null;   // half a list would make the other half look new later
            var fresh = _news.Look(groups, DateTime.Now, System.Reflection.Assembly.GetExecutingAssembly().Location);
            return fresh.Count == 0 ? null : fresh.Count == 1 ? L.F("{0} now starts by itself.", fresh[0].Name) : L.F("{0} more programs now start by themselves.", fresh.Count);
        }

        private async void LoadStartup()
        {
            int ask = ++_startupAsk; _startupDue = false;
            if (_startup.Count == 0) StartupWait.Visibility = Visibility.Visible;
            List<StartupGroup> groups = null; SignInRecord rec = null, old = null;
            try { await Task.Run(() => { groups = Startup.Groups(); Know(groups); LookForNews(groups); rec = SignInRecord.Load(SignInRecord.FilePath); old = SignInRecord.Load(SignInRecord.BeforePath); }); }
            catch (Exception e) { Log.Write(e); }
            if (ask != _startupAsk) return;   // asked again meanwhile
            StartupWait.Visibility = Visibility.Collapsed;
            if (groups == null) { ShowToast(L.T("The list of startup programs couldn\u2019t be read."), null, null); return; }
            _signIn = rec; _signInBefore = old;
            var open = new HashSet<string>(_startup.Where(r => r.Open).Select(r => r.Key));
            var rows = groups.Select(g => new StartupRow(g, rec) { Open = open.Contains(g.Key) }).ToList();
            if (_news != null) foreach (var r in rows) if (r.Zone == Zone.Programs) r.Since = _news.Since(r.Group, DateTime.Now);
            _newsText = null;   // it is on the page now
            FillNow(rows);
            // Sorted when the page opens, and only then: a row must not run away from the switch being pressed.
            _startup = rows.Where(r => r.Zone == Zone.Programs).OrderBy(r => r.Enabled ? 0 : 1).ThenBy(r => r.IsNew ? 0 : 1).ThenByDescending(r => r.Weight).ThenByDescending(r => r.Memory).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            StartupList.ItemsSource = _startup;
            foreach (var r in _startup) { var row = r; var i = row.Items[0].Item; Shell.Icon(i.AppId, i.Target ?? i.Path, img => row.Icon = img); }
            var seen = rec == null ? new List<SeenRow>() : rec.Items.Where(kv => kv.Value.Name != null).Select(kv => new SeenRow(kv.Value)).OrderByDescending(x => x.Weight).ToList();
            SeenList.ItemsSource = seen; SeenPart.Visibility = seen.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FillPart(HardwareList, HardwareButton, rows, Zone.Hardware, L.T("Your hardware\u2019s own helpers and drivers"));
            FillPart(WindowsList, WindowsButton, rows, Zone.Windows, L.T("Part of Windows"));
            ShowMeasuring();
            if (Startup.TasksUnread) ShowToast(L.T("Windows didn\u2019t give its list of scheduled tasks, so those are missing here."), null, null);
        }

        private static void FillPart(ItemsControl list, ToggleButton head, List<StartupRow> rows, Zone zone, string title)
        {
            var part = rows.Where(r => r.Zone == zone).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            list.Tag = part; head.Tag = title; head.Content = title + ", " + part.Count;
            if (head.IsChecked == true) list.ItemsSource = part;
        }
        private void Part_Click(object s, RoutedEventArgs e)
        {
            var list = s == HardwareButton ? HardwareList : WindowsList;
            list.ItemsSource = ((ToggleButton)s).IsChecked == true ? (List<StartupRow>)list.Tag : null;
        }

        private void UpdateStartup()
        {
            // A new measurement sorts the list again. Never while someone is at it.
            if (_startupDue && PageStartup.Visibility == Visibility.Visible && !PageStartup.IsMouseOver && !StartupList.IsKeyboardFocusWithin) { LoadStartup(); return; }
            if (PageStartup.Visibility != Visibility.Visible || _startup.Count == 0 || (DateTime.Now - _startupLive).TotalSeconds < 5) return;
            FillNow(_startup);
        }
        private void FillNow(List<StartupRow> rows)
        {
            _startupLive = DateTime.Now;
            if (_snap == null) return;
            foreach (var r in rows) if (r.Zone == Zone.Programs) r.Now(SignInRecord.Belonging(r.Group, _snap.ByPid.Values));
        }

        private void ShowMeasuring()
        {
            bool planned = SignInRecord.Planned, busy = _measuring || SignInRecord.Busy;
            if (busy) MeasureText.Text = L.T("TMN is measuring this sign-in. The result shows here a few minutes after you signed in.");
            else if (planned) MeasureText.Text = L.T("TMN will measure your next sign-in. Restart the PC when it suits you, then open this page about five minutes later. What you open yourself before that can count too.");
            else if (_signIn == null) MeasureText.Text = L.T("How much each of these slows down startup isn\u2019t known yet. TMN can measure it the next time you sign in.");
            else
            {
                double cpu = _signIn.Items.Values.Sum(c => c.Cpu); long bytes = _signIn.Items.Values.Sum(c => c.Bytes);
                string ready = !_signIn.Timed ? "" : _signIn.Ready > 0 ? L.F("This PC was busy for {0} after you signed in.", Fmt.Seconds(_signIn.Ready)) + " " : L.T("This PC was still busy five minutes after you signed in.") + " ";
                MeasureText.Text = ready + L.F("Measured when you signed in on {0} at {1}. Together these used {2} of processor time and read or wrote {3}.", Fmt.Day(_signIn.SignedIn), _signIn.SignedIn.ToString("t"), StartupRow.Seconds(cpu), Fmt.Bytes(bytes));
            }
            ShowStartupTip(busy, planned); MeasureButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            MeasureButton.Content = planned ? L.T("Don\u2019t measure") : _signIn == null ? L.T("Measure next sign-in") : L.T("Measure again");
        }
        /// <summary>What to do next, and what the last change brought.</summary>
        private void ShowStartupTip(bool busy, bool planned)
        {
            string won = _signIn == null || busy ? "" : _signIn.Against(_signInBefore, Fmt.Seconds);
            StartupWon.Text = won; StartupWon.Visibility = won.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            string tip = ""; _tipped = new List<StartupRow>();
            if (_signIn != null && !busy && _startup.Count > 0)
            {
                var off = _startup.Where(r => !r.Enabled && _signIn.On.Contains(r.Key)).Select(r => r.Name).ToList(); var big = _startup.Where(r => r.Enabled && r.Big).ToList();
                _tipped = big.Where(r => Killer.Limited ? r.Name.StartsWith("Tmn") : StartupAdvice.MayGo(r.Group)).ToList();   // a test copy never offers to switch a real program
                if (off.Count > 0) tip = L.F("Switched off since then: {0}.", Few3(off)) + (planned ? "" : " " + L.T("Measure again to see what that saved."));
                if (_tipped.Count > 0) tip += (tip.Length > 0 ? " " : "") + L.F(_tipped.Count == 1 ? "{0} slows startup and can be opened when you need it. That took {1} of processor time." : "{0} slow startup and can be opened when you need them. Together they took {1} of processor time.", Few3(_tipped.Select(r => r.Name).ToList()), StartupRow.Seconds(_tipped.Sum(r => r.CpuSeconds)));
                else if (big.Count > 0 && off.Count == 0) tip = L.T(big.Count == 1 ? "TMN can\u2019t tell whether you need it right after signing in, so that is up to you." : "TMN can\u2019t tell whether you need them right after signing in, so that is up to you.");
                else if (big.Count == 0 && off.Count == 0) tip = L.T("No program that starts by itself slows startup much. There is little to win here.");
            }
            var heavy = _startup.Where(r => r.Enabled && r.Big).OrderByDescending(r => r.Weight).ToList(); double most = _startup.Count == 0 ? 1 : Math.Max(.1, _startup.Max(r => r.Weight));
            foreach (var r in _startup) { r.Worst = heavy.Count > 0 && r == heavy[0]; r.Long = r.Weight / most; }
            StartupTitle.Text = heavy.Count == 1 ? L.F("{0} slows your sign-in the most", heavy[0].Name) : heavy.Count > 1 ? L.F("{0} slow your sign-in the most", Fmt.Join(heavy.Take(2).Select(r => r.Name).ToList()))
                : _signIn != null && _startup.Count > 0 ? L.T("Nothing slows your sign-in much") : L.T("What starts by itself");
            StartupTip.Text = tip; StartupTipPart.Visibility = tip.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            StartupTipButton.Visibility = _tipped.Count > 0 ? Visibility.Visible : Visibility.Collapsed; StartupTipButton.Content = _tipped.Count == 1 ? L.T("Switch it off") : L.F("Switch off these {0}", _tipped.Count);
        }
        private List<StartupRow> _tipped = new List<StartupRow>();
        private async void StartupTip_Click(object s, RoutedEventArgs e)
        {
            var rows = _tipped; var ways = rows.SelectMany(r => r.Items).Where(w => w.Enabled).ToList(); if (ways.Count == 0) return;
            _startupAsk++; StartupTipButton.IsEnabled = false; await Switch(ways, false); StartupTipButton.IsEnabled = true;
            var changed = ways.Where(w => !w.Enabled).ToList(); Action look = () => { foreach (var r in rows) { r.Refresh(); foreach (var w in r.Items) w.Refresh(); } ShowMeasuring(); }; look();
            foreach (var r in rows) _offWith[r.Key] = new HashSet<string>(r.Items.Where(changed.Contains).Select(w => w.Item.Id));
            var names = rows.Where(r => !r.Enabled).Select(r => r.Name).ToList(); if (names.Count == 0) { ShowToast(L.T("Nothing was changed."), null, null); return; }
            ShowToast(L.F(names.Count == 1 ? "{0} won\u2019t start by itself any more." : "{0} won\u2019t start by themselves any more.", Few3(names)), L.T("Undo"), async () => { await Switch(changed, true); look(); });
        }
        private void Measure_Click(object s, RoutedEventArgs e)
        {
            try { SignInRecord.Planned = !SignInRecord.Planned; } catch (Exception ex) { Log.Write(ex); ShowToast(L.T("Windows didn\u2019t allow that."), null, null); }
            ShowMeasuring();
        }

        private void Startup_Open(object s, RoutedEventArgs e) { var r = (StartupRow)((FrameworkElement)s).DataContext; r.Open = !r.Open; }

        private async void Startup_Click(object s, RoutedEventArgs e)
        {
            var box = (CheckBox)s; var group = box.DataContext as StartupRow; var one = box.DataContext as StartupWay;
            if (group == null) group = _startup.First(r => r.Items.Contains(one));   // the side panel only shows whole programs
            bool on = one != null ? !one.Enabled : !group.Enabled;
            var ways = (one != null ? new List<StartupWay> { one } : group.Items).Where(w => w.Enabled != on).ToList();
            HashSet<string> with = null;
            if (one == null && on && _offWith.TryGetValue(group.Key, out with)) { var same = ways.Where(w => with.Contains(w.Item.Id)).ToList(); if (same.Count > 0) ways = same; }   // what was off before stays off
            _startupAsk++;   // a list that is still being read was read before this change
            bool had = box.IsKeyboardFocused;
            string name = one != null && group.Items.Count > 1 ? one.Name : group.Name;
            box.IsEnabled = false;
            int code = await Switch(ways, on);
            box.IsEnabled = true; if (had) box.Focus();
            var changed = ways.Where(w => w.Enabled == on).ToList();
            if (one == null && !on) _offWith[group.Key] = new HashSet<string>(changed.Select(w => w.Item.Id));
            group.Refresh();
            foreach (var w in group.Items) w.Refresh();
            ShowMeasuring();
            if (changed.Count > 0)
                ShowToast(changed.Count < ways.Count ? L.F("Only {0} of {1} ways {2} starts could be changed.", changed.Count, ways.Count, name) : L.F(on ? "{0} will start by itself again." : "{0} won\u2019t start by itself any more.", name),
                    L.T("Undo"), async () => { await Switch(changed, !on); group.Refresh(); foreach (var w in group.Items) w.Refresh(); ShowMeasuring(); });
            else ShowToast(code == Elevated.Cancelled ? L.T("Nothing was changed.") : L.F("Windows didn\u2019t allow changing {0}.", name), null, null);
        }

        /// <summary>Switches what it can by itself, and asks Windows once for all the rest.</summary>
        private static async Task<int> Switch(List<StartupWay> ways, bool on)
        {
            var later = new List<StartupWay>(); int code = Elevated.Ok;
            await Task.Run(() =>
            {
                foreach (var w in ways)
                {
                    if (w.Item.NeedsAdmin && !w.Item.TryFirst && !Elevated.IsAdmin) { later.Add(w); continue; }
                    try { Startup.Set(w.Item.Id, on); w.Item.Enabled = on; }
                    catch (UnauthorizedAccessException ex) { if (w.Item.NeedsAdmin && !Elevated.IsAdmin) later.Add(w); else { Log.Write(ex); code = Elevated.Failed; } }
                    catch (Exception ex) { Log.Write(ex); code = Elevated.Failed; }
                }
                if (later.Count == 0) return;
                code = Elevated.Run("--startup " + string.Join(",", later.Select(w => Uri.EscapeDataString(w.Item.Id))) + " " + (on ? "on" : "off"));
                if (code == Elevated.Ok) foreach (var w in later) w.Item.Enabled = on;
                else if (code == Elevated.Partly) { var now = Startup.Everything(); foreach (var w in later) { var i = now.Find(x => x.Id == w.Item.Id); if (i != null) w.Item.Enabled = i.Enabled; } }
            });
            return code;
        }
    }
}
