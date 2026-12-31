using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Tmn
{
    /// <summary>A saved setup on the Optimize page.</summary>
    public sealed class SetupRow : Notifier
    {
        public Setup It;
        public string Name { get { return It.Name; } }
        public bool On { get { return It.Auto; } }
        public string Fate { get { return On ? L.T("Starts by itself") : L.T("Only when you choose it"); } }
        public string When { get { return !On ? L.F("Switch it on to start it when {0} opens.", It.When) : L.F(It.For.Count == 1 ? "When {0} opens. When it closes, everything comes back." : "When {0} opens. When all of them have closed, everything comes back.", It.When); } }
        public string Choose { get { return L.F("Choose: {0}", It.Name); } }
        public string Remove { get { return L.F("Remove: {0}", It.Name); } }
        public void Look() { Raise("On"); Raise("Fate"); Raise("When"); }
    }

    /// <summary>Saved setups, which can start by themselves, and what closing the programs gained.</summary>
    public partial class MainWindow
    {
        private readonly ObservableCollection<SetupRow> _setups = new ObservableCollection<SetupRow>();
        private readonly SetupWatch _setupWatch = new SetupWatch();
        private volatile bool _autos;   // any that starts by itself. Only then TMN looks for programs that open while nobody looks at it
        private Notice _notice;

        private void LoadSetups()
        {
            _setups.Clear(); foreach (var s in _mode.Setups.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)) _setups.Add(new SetupRow { It = s });
            ShowSetups();
        }
        private void ShowSetups()
        {
            _autos = _mode.Setups.Exists(s => s.Auto);
            SetupPart.Visibility = _setups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool tray = Settings.Tray, ask = _autos && !(tray && Settings.Boot);
            SetupKeep.Visibility = ask ? Visibility.Visible : Visibility.Collapsed;
            SetupKeepText.Text = tray ? L.T("This works while TMN runs. After a restart of the PC, TMN has to be opened first.") : L.T("This works while TMN is open or minimized, not after you close it.");
            SetupKeepButton.Content = tray ? L.T("Start TMN with Windows") : L.T("Keep TMN running after I close it");
        }
        private void SetupKeep_Click(object s, RoutedEventArgs e)
        {
            if (!Settings.Tray) { Settings.Tray = true; SetUpTray(); Settings.Save(); } else Settings.Boot = true;
            ShowSetups();
        }

        private void Setup_Click(object s, RoutedEventArgs e)
        {
            var r = (SetupRow)((FrameworkElement)s).DataContext; r.It.Auto = ((CheckBox)s).IsChecked == true; r.Look(); _mode.Save(); ShowSetups();
        }
        private void SetupChoose_Click(object s, RoutedEventArgs e)
        {
            var it = ((SetupRow)((FrameworkElement)s).DataContext).It; var open = _rows.Values.Where(r => MayNeed(r) && it.For.Exists(f => f.Key == r.Key)).ToList();
            if (open.Count == 0) { ShowToast(L.F("Open {0} first. Then TMN can see what isn\u2019t needed.", it.When), null, null); return; }
            _choices.Clear(); LoadOptimize(open);
        }
        private void SetupRemove_Click(object s, RoutedEventArgs e)
        {
            var it = ((SetupRow)((FrameworkElement)s).DataContext).It; _mode.Setups.Remove(it); _mode.Save(); LoadSetups(); ShowOptimize();
            ShowToast(L.F("Removed the setup {0}.", it.Name), L.T("Undo"), () => { _mode.Setups.RemoveAll(x => x.Name == it.Name); _mode.Setups.Add(it); _mode.Save(); LoadSetups(); ShowOptimize(); });
        }

        // ------------------------------------------------------------------ saving one
        private void SetupSave_Click(object s, RoutedEventArgs e)
        {
            var n = _choices.Where(c => c.On).Select(c => c.Name).ToList(); string name = Fmt.Join(n);
            SetupName.Text = name.Length > 40 ? n[0] : name; SaveSetup.Visibility = Visibility.Collapsed; NameSetup.Visibility = Visibility.Visible; SetupName.Focus(); SetupName.SelectAll();
        }
        private void SetupName_KeyDown(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; SetupDone_Click(null, null); } else if (e.Key == Key.Escape) { e.Handled = true; SetupCancel_Click(null, null); }
        }
        private void SetupCancel_Click(object s, RoutedEventArgs e) { NameSetup.Visibility = Visibility.Collapsed; ShowOptimize(); }
        private void SetupDone_Click(object s, RoutedEventArgs e)
        {
            string name = SetupName.Text.Trim(); var on = _choices.Where(c => c.On).ToList(); if (name.Length == 0 || on.Count == 0) return;
            var old = _mode.Setups.Find(x => x.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)); var it = new Setup { Name = name, Auto = old != null && old.Auto };
            it.For.AddRange(on.Select(c => new KeyValuePair<string, string>(c.Key, c.Name))); if (old != null) _mode.Setups.Remove(old); _mode.Setups.Add(it); _mode.Save();
            NameSetup.Visibility = Visibility.Collapsed; LoadSetups(); ShowOptimize();
            Action undo = null; if (old != null) undo = () => { _mode.Setups.Remove(it); _mode.Setups.Add(old); _mode.Save(); LoadSetups(); ShowOptimize(); };
            ShowToast(L.F(old != null ? "Replaced the setup {0}." : "Saved {0}.", name) + (it.Auto ? "" : " " + L.T("Switch it on at the top to start it by itself.")), old != null ? L.T("Undo") : null, undo);
        }
        /// <summary>Offered only when it would add something.</summary>
        private void ShowSaving()
        {
            var on = Chosen; if (on.Count == 0) NameSetup.Visibility = Visibility.Collapsed;
            SaveSetup.Visibility = on.Count > 0 && NameSetup.Visibility != Visibility.Visible && !_mode.Setups.Exists(s => s.Same(on)) ? Visibility.Visible : Visibility.Collapsed;
        }

        // ------------------------------------------------------------------ starting by itself
        private void WatchSetups(Snapshot snap)
        {
            var opened = _setupWatch.Look(snap.Programs.Where(p => p.Section == Section.Apps).Select(p => p.Key), DateTime.UtcNow);
            if (_notice != null && !snap.Programs.Exists(p => _notice.It.For.Exists(f => f.Key == p.Key))) _notice.Close();   // closed again before the time was up
            if (opened.Count == 0 || !_autos || _gone || _optimizing || _notice != null) return;
            var it = _mode.Setups.Find(s => s.Auto && s.For.Exists(f => opened.Contains(f.Key))); if (it == null) return;
            // What couldn't be opened after the last time was told then. It doesn't stand in the way for ever.
            if (_mode.On && !(_mode.Over && _mode.Stopped.Count == 0)) return;
            Announce(it, snap, it.For.First(f => opened.Contains(f.Key)).Value);
        }

        private async void Announce(Setup it, Snapshot snap, string opened)
        {
            var n = _notice = new Notice(it);
            try
            {
                var go = Alone(await Judged(snap, it.For.Select(f => f.Key).ToList())); if (_closed || _notice != n) return;
                if (go.Count == 0) return;
                n.Tell(L.F("{0} opened", opened), L.F(go.Count == 1 ? "TMN closes {0}, which uses {1} of memory. Everything comes back afterwards." : "TMN closes {0}, which use {1} of memory. Everything comes back afterwards.", Few3(go.Select(c => c.Name).ToList()), Fmt.Bytes(go.Sum(c => (double)c.Memory))));
                bool yes = await n.Wait(); _notice = null; if (!yes || _closed || _optimizing || !it.Auto || !_mode.Setups.Contains(it)) return;
                if (_mode.On) { if (!(_mode.Over && _mode.Stopped.Count == 0)) return; _mode.End(); }
                var look = _modeSnap ?? snap; go = Alone(await Judged(look, it.For.Select(f => f.Key).ToList()));
                if (go.Count == 0 || _closed || _optimizing || _mode.On) return;
                _choices.Clear(); await MakeRoomFor(it.For.ToList(), go.Select(c => new RoomRow { It = c, On = true }).ToList(), it.Name);
            }
            catch (Exception ex) { Log.Write(ex); }
            finally { if (_notice == n) { _notice = null; n.Close(); } }
        }
        private static string Few3(List<string> n) { return n.Count <= 3 ? Fmt.Join(n) : L.F("{0}, {1} and {2} others", n[0], n[1], n.Count - 2); }

        /// <summary>What may go without anyone there to say so: what TMN suggests and nobody switched off. Services only when Windows needn't ask for admin rights.</summary>
        private List<Candidate> Alone(List<Candidate> plan)
        {
            return plan.Where(c => c.Suggested && !c.Blocked && !_mode.Choices.ContainsKey(c.Key) && (c.Procs.Count > 0 || Elevated.IsAdmin)).ToList();
        }

        // ------------------------------------------------------------------ did it gain anything?
        private DateTime _judgeServices = DateTime.MaxValue;
        /// <summary>Some programs are started again at once by something else. Three quarters of a minute later that is clear.</summary>
        private async void JudgeGain(Snapshot snap)
        {
            var now = DateTime.UtcNow; bool changed = false;
            foreach (var c in _mode.Closed)
            {
                Use was; if (c.Judged || c.At == DateTime.MinValue || (now - c.At).TotalSeconds < 45 || snap.When.ToUniversalTime() <= c.At || !_mode.Used.TryGetValue(c.Key, out was)) continue;
                c.Judged = changed = true; Use? again = null;
                if ((now - c.At).TotalSeconds < 90 && c.Runs(snap)) { var p = snap.Programs.Find(x => x.Key == c.Key); again = new Use { Memory = p.Memory, Cpu = p.Cpu }; _mode.Returned.Add(c.Key); }
                Learn(c.Key, Optimizer.Futile(was, again));
            }
            if (now >= _judgeServices)
            {
                _judgeServices = DateTime.MaxValue; var names = _mode.Stopped.Select(s => s.Key).ToList();
                var run = await Task.Run(() => ServiceControl.Running()); if (_closed || !_mode.On || _optimizing) return;
                foreach (string n in names) { bool back = run.Exists(r => r.Name == n); if (back) _mode.Returned.Add("svc|" + n); Learn("svc|" + n, back ? true : (bool?)null); changed = true; }
            }
            if (!changed) return;
            _mode.Save(); if (PageOptimize.Visibility == Visibility.Visible && !_asleep) ShowAway();
        }
        private void Learn(string key, bool? futile) { if (futile == null) _mode.Futile.Remove(key); else _mode.Futile[key] = futile.Value; }

        /// <summary>Only what is measured: what the closed programs used themselves, less what came back.</summary>
        private bool Gained { get { var g = _mode.Gained; return GainText.Length > 0 && (g.Memory >= Optimizer.Heavy / 2 || g.Cpu >= 1); } }
        private string GainText
        {
            get
            {
                var g = _mode.Gained; if (_mode.Closed.Count + _mode.Stopped.Count == 0 || _mode.Used.Count == 0 || _mode.Restarted) return "";
                return g.Memory < Optimizer.Heavy / 2 && g.Cpu < 1 ? L.T("That gained almost nothing") : g.Cpu >= 1 ? L.F("Freed {0} of memory and {1} of the processor", Fmt.Bytes(g.Memory), Fmt.Pct(g.Cpu)) : L.F("Freed {0} of memory", Fmt.Bytes(g.Memory));
            }
        }
    }

    /// <summary>The last moment to say no: a small window in the corner that doesn't take the keyboard from anyone.</summary>
    internal sealed class Notice : Window
    {
        public readonly Setup It;
        private const int Seconds = 15; private int _left = Seconds; private bool _yes, _open;
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly TaskCompletionSource<bool> _done = new TaskCompletionSource<bool>();
        private readonly TextBlock _title = new TextBlock { FontSize = 16, TextWrapping = TextWrapping.Wrap }, _text = new TextBlock { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, Margin = new Thickness(0, 6, 0, 14) };
        private readonly Button _now = new Button { Margin = new Thickness(10, 0, 0, 0) }, _no = new Button { Content = L.T("Not now") };

        public Notice(Setup it)
        {
            It = it; Title = "TMN: " + it.Name; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowActivated = false; ShowInTaskbar = false; Topmost = true; AllowsTransparency = true; Background = null;
            Width = 380; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.Manual; FontSize = 13.5; UseLayoutRounding = true;
            SetResourceReference(FontFamilyProperty, "Body"); SetResourceReference(ForegroundProperty, "Ink"); _title.SetResourceReference(TextBlock.FontFamilyProperty, "Gauge"); _text.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
            var buttons = new StackPanel { Orientation = Orientation.Horizontal }; buttons.Children.Add(_no); buttons.Children.Add(_now);
            _now.SetResourceReference(BackgroundProperty, "Panel"); _no.SetResourceReference(StyleProperty, "Main"); _no.Height = 32;
            var all = new StackPanel(); all.Children.Add(_title); all.Children.Add(_text); all.Children.Add(buttons);
            var b = new Border { Padding = new Thickness(18, 14, 18, 16), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = all };
            b.SetResourceReference(Border.BackgroundProperty, "Raised"); b.SetResourceReference(Border.BorderBrushProperty, "Line"); Content = b; Voice.Watch(_title);
            _no.Click += (s, e) => Close(); _now.Click += (s, e) => { _yes = true; Close(); };
            _timer.Tick += (s, e) => { if (IsMouseOver && _left <= 3) return; if (--_left <= 0) { _yes = true; Close(); } else Count(); };
            SizeChanged += (s, e) => Place();
        }

        private void Count() { _now.Content = L.F("Close them now ({0})", _left); System.Windows.Automation.AutomationProperties.SetName(_now, L.T("Close them now")); }
        private void Place() { var a = SystemParameters.WorkArea; Left = a.Right - ActualWidth - 16; Top = a.Bottom - ActualHeight - 16; }

        public void Tell(string title, string text)
        {
            _title.Text = title; _text.Text = text; Count(); _timer.Start();
            if (Alarm.FullScreen) return;   // a window on top could throw a game out of full screen. The time runs all the same
            var a = SystemParameters.WorkArea; Left = a.Right - Width - 16; Top = a.Bottom - 180; _open = true; Show(); Voice.Say(_title);
        }
        public Task<bool> Wait() { return _done.Task; }
        protected override void OnClosed(EventArgs e) { _timer.Stop(); base.OnClosed(e); _done.TrySetResult(_yes); }
        /// <summary>Works for one that was never shown too.</summary>
        public new void Close() { if (_open) { base.Close(); return; } _timer.Stop(); base.Close(); _done.TrySetResult(_yes); }
    }
}
