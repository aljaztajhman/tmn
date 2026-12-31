using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Tmn
{
    /// <summary>One program behind a slowdown. Its End button is the same one as in the list, as long as the program runs.</summary>
    public sealed class WhoRow : Notifier
    {
        public string Key, Path, AppId; public bool Slowable;
        public string Name { get; set; }
        private string _share = ""; public string Share { get { return _share; } set { Set(ref _share, value, "Share"); } }
        private ImageSource _icon; public ImageSource Icon { get { return _icon; } set { Set(ref _icon, value, "Icon"); } }
        private ProgramRow _row; public ProgramRow Row { get { return _row; } set { if (Set(ref _row, value, "Row")) { Raise("Runs"); Raise("Gone"); } } }
        /// <summary>Slowing down frees the processor and the disk, but no memory, so it is only offered where it helps.</summary>
        private bool _offer; public bool Offer { get { return _offer; } set { Set(ref _offer, value, "Offer"); } }
        public void Look(ProgramRow r, Strain k) { Row = r; Offer = r != null && r.CanSlow && (r.Slowed || k == Strain.Cpu || k == Strain.Disk); }
        // What it used at a moment in the past.
        private string _cpu, _mem, _gpu, _io, _net;
        public string Cpu { get { return _cpu; } set { Set(ref _cpu, value, "Cpu"); } } public string Mem { get { return _mem; } set { Set(ref _mem, value, "Mem"); } } public string Gpu { get { return _gpu; } set { Set(ref _gpu, value, "Gpu"); } }
        public string Io { get { return _io; } set { Set(ref _io, value, "Io"); } } public string Net { get { return _net; } set { Set(ref _net, value, "Net"); } }
        public bool Runs { get { return _row != null; } }
        public bool Gone { get { return _row == null; } }
    }

    /// <summary>One slowdown on the Performance page.</summary>
    public sealed class SlowRow : Notifier
    {
        public Slowdown Data;
        public ObservableCollection<WhoRow> Who { get; private set; }
        private string _day = "", _time = "", _title = "", _detail = "", _rest = "";
        public string Day { get { return _day; } set { if (Set(ref _day, value, "Day")) Raise("HasDay"); } }   // only on the first one of a day
        public bool HasDay { get { return _day.Length > 0; } }
        public string Time { get { return _time; } set { Set(ref _time, value, "Time"); } }
        public string Title { get { return _title; } set { Set(ref _title, value, "Title"); } }
        public string Detail { get { return _detail; } set { Set(ref _detail, value, "Detail"); } }
        public string Rest { get { return _rest; } set { if (Set(ref _rest, value, "Rest")) Raise("HasRest"); } }
        public bool HasRest { get { return _rest.Length > 0; } }
        private bool _worst; public bool Worst { get { return _worst; } set { Set(ref _worst, value, "Worst"); } }
        /// <summary>How long it lasted, beside the longest one.</summary>
        private double _long; public double Long { get { return _long; } set { Set(ref _long, value, "Long"); } }
        public SlowRow() { Who = new ObservableCollection<WhoRow>(); }

        public bool Is(Slowdown d) { return Data.Kind == d.Kind && Data.From == d.From && (d.Kind != Strain.Stuck || Data.Who[0].Key == d.Who[0].Key); }

        public void Update(Slowdown d)
        {
            Data = d;
            bool on = d.Going; string length = on ? Fmt.Span(d.Length) : Fmt.About(d.Length);
            Time = d.From.ToLocalTime().ToString("t");
            switch (d.Kind)
            {
                case Strain.Cpu: Title = L.F(on ? "The processor has been very busy for {0} now" : "The processor was very busy for {0}", length); Detail = L.F("{0} in use on average", Fmt.Pct(d.Total)); break;
                case Strain.Memory: Title = L.F(on ? "Memory has been almost full for {0} now" : "Memory was almost full for {0}", length); Detail = L.F("{0} in use on average", Fmt.Bytes(d.Total)); break;
                case Strain.Disk: Title = L.F(on ? "The disk has been very busy for {0} now" : "The disk was very busy for {0}", length); Detail = L.F("{0} on average", Fmt.Rate(d.Total)); break;
                case Strain.Gpu: Title = L.F(on ? "The graphics card has been very busy for {0} now" : "The graphics card was very busy for {0}", length); Detail = L.F("{0} in use on average. Normal in games and video", Fmt.Pct(d.Total)); break;
                default: Title = L.F(on ? "{0} has not been responding for {1} now" : "{0} was not responding for {1}", d.Who[0].Name, length); Detail = ""; break;
            }
            Rest = d.Unclear && d.Who.Count == 0 ? L.T("No single program stood out. It was shared by many, or by ones that closed too quickly to be seen.") : "";
            if (!Who.Select(w => w.Key).SequenceEqual(d.Who.Select(c => c.Key)))
            {
                Who.Clear();
                foreach (var c in d.Who)
                {
                    var w = new WhoRow { Key = c.Key, Name = c.Name, Path = c.Path, AppId = c.AppId };
                    Who.Add(w); Shell.Icon(c.AppId, c.Path, i => w.Icon = i);
                }
            }
            for (int i = 0; i < d.Who.Count; i++) Who[i].Share = ShareOf(d.Kind, d.Who[i].Value);
        }

        private static string ShareOf(Strain k, double v)
        {
            return k == Strain.Cpu ? L.F("{0} of the processor", Fmt.Pct(v)) : k == Strain.Memory ? L.F("{0} of memory", Fmt.Bytes(v)) : k == Strain.Disk ? L.F("{0} read and written", Fmt.Rate(v))
                : k == Strain.Gpu ? L.F("{0} of the graphics card", Fmt.Pct(v)) : L.T("Its window didn\u2019t react");
        }
    }

    /// <summary>What slowed this PC down earlier.</summary>
    public partial class MainWindow
    {
        private volatile SlowdownLog _slow;
        private readonly ObservableCollection<SlowRow> _slowRows = new ObservableCollection<SlowRow>();
        private const int Few = 5; private bool _slowAll;   // the graphs below shouldn't be a long scroll away
        private DateTime _slowShown, _watchingSince; private long _awake;

        private void StartSlowdowns()
        {
            _watchingSince = DateTime.Now;
            _slow = new SlowdownLog(System.IO.Path.Combine(Settings.Folder, "slowdowns.txt")) { Aside = true };
            StartPast();
            SlowList.ItemsSource = _slowRows; HeldList.ItemsSource = _heldRows; OftenList.ItemsSource = _often;
            _slower = new Slower(System.IO.Path.Combine(Settings.Folder, "slowed.txt"));
        }

        /// <summary>Called for every sample, on the sampling thread, also while the window is closed or minimized.</summary>
        private void Remember(Snapshot snap)
        {
            long now; Native.QueryUnbiasedInterruptTime(out now);
            double awake = _awake == 0 ? 0 : (now - _awake) / 1e7; _awake = now;
            _slow.Add(snap.Stats, snap.Programs, snap.When.ToUniversalTime(), awake);
            if (!_gone) _past.Add(snap.Stats, snap.Programs, snap.When.ToUniversalTime());
            if (_asleep && !_gone && Settings.Alarm) Warn(snap);
        }

        // ------------------------------------------------------------------ told without opening TMN
        private readonly Alarm _alarm = new Alarm();
        private readonly string _alarmTest = Environment.GetEnvironmentVariable("TMN_ALARM");   // tests: seconds instead of minutes, and written to a file instead of shown
        private Forms.NotifyIcon _balloon; private string _alarmKey;
        /// <summary>On the sampling thread, only while the window is closed or minimized: with it open, the verdict already says so.</summary>
        private void Warn(Snapshot snap)
        {
            int test; if (int.TryParse(_alarmTest, out test)) _alarm.Lasting = TimeSpan.FromSeconds(test);
            var now = snap.When.ToUniversalTime();
            var d = _alarm.Worth(_slow.Now(), now, x =>
            {
                string key = x.Who[0].Key; var p = snap.Programs.Find(g => g.Key == key);
                return p != null && !p.IsSelf && p.Safety == Safety.Free && Alarm.Still(x, p) && !Alarm.InUse(p, snap) && _slower.Find(key) == null;
            });
            if (d == null || _alarmTest == null && !Alarm.Welcome) return;   // not welcome now: it may be later, if it still goes on
            _alarm.Told(d, now);
            string title = Alarm.Title(d), text = Alarm.Text(d, b => Fmt.Bytes(b), Fmt.Span);
            if (_alarmTest != null) { System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.Folder, "alarm.txt"), title + "|" + text + "\r\n"); return; }
            Dispatcher.BeginInvoke(new Action(() => Tell(title, text, d.Who[0].Key)));
        }
        private void Tell(string title, string text, string key)
        {
            if (_closed || !_asleep) return;
            _alarmKey = key;
            if (_balloon == null)
            {
                _balloon = _tray ?? new Forms.NotifyIcon { Text = "TMN", Icon = OwnIcon(), Visible = true };   // only minimized: there is no icon yet to speak from
                if (_balloon != _tray) _balloon.MouseClick += Balloon_Icon;
                _balloon.BalloonTipClicked += Balloon_Click; _balloon.BalloonTipClosed += Balloon_Closed;
            }
            _balloon.ShowBalloonTip(10000, title.Length > 63 ? title.Substring(0, 62) + "\u2026" : title, text, Forms.ToolTipIcon.None);
        }
        private void Balloon_Click(object s, EventArgs e)
        {
            string key = _alarmKey; EndBalloon(); BringUp();
            if (key == BalloonOptimize) { TabOptimize.IsChecked = true; return; }
            ProgramRow r; if (key != null && _rows.TryGetValue(key, out r)) Reveal(r);   // End and Slow down are right there
        }
        private void Balloon_Icon(object s, Forms.MouseEventArgs e) { Balloon_Click(s, e); }
        private void Balloon_Closed(object s, EventArgs e) { EndBalloon(); }
        private void EndBalloon()
        {
            var b = _balloon; if (b == null) return;
            _balloon = null; _alarmKey = null; b.BalloonTipClicked -= Balloon_Click; b.BalloonTipClosed -= Balloon_Closed;
            if (b != _tray) { var i = b.Icon; b.Visible = false; b.Dispose(); if (i != null) i.Dispose(); }   // only there for the message
        }

        /// <summary>Seconds between two looks while nobody is looking. Half as often on battery.</summary>
        private static int QuietPause { get { return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline ? 10000 : 5000; } }

        private void UpdateSlowdowns(bool now = false)
        {
            if (_slow == null || PagePerformance.Visibility != Visibility.Visible) return;
            foreach (var r in _slowRows) foreach (var w in r.Who) { ProgramRow p; w.Look(_rows.TryGetValue(w.Key, out p) ? p : null, r.Data.Kind); }
            foreach (var w in _often) { ProgramRow p; w.Look(_rows.TryGetValue(w.Key, out p) ? p : null, w.Slowable ? Strain.Cpu : Strain.Memory); }
            if (now || !HeldList.IsMouseOver) UpdateHeld();
            // Same promise as everywhere: nothing moves under the pointer, or while a button waits for an answer.
            if (!now && ((DateTime.Now - _slowShown).TotalSeconds < 5 || SlowList.IsMouseOver || SlowList.IsKeyboardFocusWithin || OftenList.IsMouseOver || OftenList.IsKeyboardFocusWithin
                || _often.Concat(_slowRows.SelectMany(r => r.Who)).Any(w => w.Row != null && w.Row.State != EndState.None && w.Row.State != EndState.Ended && w.Row.State != EndState.Closed))) return;
            _slowShown = DateTime.Now;
            var all = _slow.All(); int count = all.Count; ShowOften(SlowdownLog.Offenders(all)); double most = count == 0 ? 1 : Math.Max(1, all.Max(d => d.Length.TotalSeconds));
            SlowTitle.Text = count == 0 ? L.T("Nothing slowed this PC down") : L.F("{0} in 7 days", L.N(count, "slowdown", "slowdowns"));
            // The one that lasted longest must not sink below many short ones.
            var worst = count < 2 ? null : all.OrderByDescending(d => d.Length).First();
            if (!_slowAll && count > Few) { all = all.GetRange(0, Few); if (!all.Contains(worst)) all.Add(worst); }
            for (int i = _slowRows.Count - 1; i >= 0; i--) if (!all.Exists(_slowRows[i].Is)) _slowRows.RemoveAt(i);
            string day = "";
            for (int i = 0; i < all.Count; i++)
            {
                int at = -1; for (int j = i; j < _slowRows.Count; j++) if (_slowRows[j].Is(all[i])) { at = j; break; }
                if (at < 0) _slowRows.Insert(i, new SlowRow()); else if (at != i) _slowRows.Move(at, i);
                var r = _slowRows[i]; r.Update(all[i]); r.Worst = all[i] == worst; r.Long = all[i].Length.TotalSeconds / most;
                string d = DayOf(all[i].From.ToLocalTime()); r.Day = d == day ? "" : d; day = d;
                foreach (var w in r.Who) { ProgramRow p; w.Look(_rows.TryGetValue(w.Key, out p) ? p : null, r.Data.Kind); }
            }
            SlowNone.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SlowClear.Visibility = all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            SlowNone.Text = _watchingSince.Date == DateTime.Today ? L.F("Nothing has slowed this PC down since TMN began watching at {0}.", _watchingSince.ToString("t")) : L.F("Nothing has slowed this PC down since TMN began watching on {0} at {1}.", Fmt.Day(_watchingSince), _watchingSince.ToString("t"));
            SlowMore.Visibility = count > Few ? Visibility.Visible : Visibility.Collapsed; SlowMore.Content = _slowAll ? L.F("Show only the last {0}", Few) : L.F("Show all {0}", count);
            SlowText.Text = (count == 0 ? "" : L.T("With the programs that were behind them.") + " ") + L.T(Settings.Tray ? "TMN keeps watching after you close its window." : "TMN only sees what happens while it is open or minimized.") + " " + L.T("The list stays on this PC.");
        }

        private readonly ObservableCollection<WhoRow> _often = new ObservableCollection<WhoRow>();
        private void ShowOften(List<Offender> all)
        {
            if (!all.Select(o => o.Who.Key).SequenceEqual(_often.Select(w => w.Key)))
            {
                _often.Clear();
                foreach (var o in all) { var w = new WhoRow { Key = o.Who.Key, Name = o.Who.Name, Path = o.Who.Path, AppId = o.Who.AppId }; _often.Add(w); Shell.Icon(w.AppId, w.Path, i => w.Icon = i); }
            }
            for (int i = 0; i < all.Count; i++)
            {
                var w = _often[i]; w.Share = L.F(_slowRows.Any(r => r.Data.Kind == Strain.Gpu) ? "Behind {0} of {1} slowdowns, not counting graphics" : "Behind {0} of {1} slowdowns", all[i].Times, all[i].Of); w.Slowable = all[i].Slowable;
                ProgramRow p; w.Look(_rows.TryGetValue(w.Key, out p) ? p : null, w.Slowable ? Strain.Cpu : Strain.Memory);
            }
            OftenPart.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static string DayOf(DateTime t)
        {
            return t.Date == DateTime.Today ? L.T("Today") : t.Date == DateTime.Today.AddDays(-1) ? L.T("Yesterday") : Fmt.Day(t, true);
        }

        /// <summary>One line beside the verdict about now: it was slow a moment ago, and this is where to see why.</summary>
        private bool _hasEarlier;
        private void ShowEarlier()
        {
            if (_slow == null) return;
            var past = _slow.All().FindAll(d => !d.Going && d.To > DateTime.UtcNow.AddDays(-1));
            bool any = past.Count > 0; EarlierButton.Visibility = any && ActualWidth >= 900 ? Visibility.Visible : Visibility.Collapsed; _hasEarlier = any;
            if (any) EarlierText.Text = L.F("{0} in 24 hours", L.N(past.Count, "slowdown", "slowdowns"));
        }
        private void Earlier_Click(object s, RoutedEventArgs e) {
            TabPerformance.IsChecked = true; PagePerformance.ScrollToTop();
        }

        private void SlowOther_Click(object s, RoutedEventArgs e) { PastTitle.BringIntoView(new Rect(0, 0, 10, 460)); }
        private void SlowMore_Click(object s, RoutedEventArgs e) { _slowAll = !_slowAll; UpdateSlowdowns(true); }
        private void SlowClear_Click(object s, RoutedEventArgs e) { _slow.Clear(); UpdateSlowdowns(true); ShowEarlier(); }
        private void Who_Click(object s, RoutedEventArgs e) { var w = ((FrameworkElement)s).DataContext as WhoRow; if (w != null && w.Row != null && w.Row.State == EndState.None) Reveal(w.Row); }
    }
}
