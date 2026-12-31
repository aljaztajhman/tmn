using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Tmn
{
    /// <summary>One of the last days, as a button above the chart.</summary>
    public sealed class DayPill : Notifier { public DateTime Day; public string Name { get; set; } private bool _on; public bool On { get { return _on; } set { Set(ref _on, value, "On"); } } }

    public sealed class PartRow : Notifier
    {
        public string Name { get; set; } public bool Ready { get; set; }
        public string Size { get; private set; } public string Why { get; private set; } public double Wide { get; private set; }
        public void Show(MemoryPart p, double total)
        {
            string size = Fmt.Bytes(p.Bytes); double wide = Math.Round(Math.Max(2, p.Bytes / total * 300));
            if (size != Size) { Size = size; Raise("Size"); } if (p.Why != Why) { Why = p.Why; Raise("Why"); } if (wide != Wide) { Wide = wide; Raise("Wide"); }
        }
    }

    /// <summary>Look back: any minute of the last 7 days, and what was running in it. And where the memory is now.</summary>
    public partial class MainWindow
    {
        private volatile PastLog _past;
        private readonly ObservableCollection<DayPill> _days = new ObservableCollection<DayPill>(); private readonly ObservableCollection<WhoRow> _then = new ObservableCollection<WhoRow>();
        private DateTime _day, _pastShown; private DateTime? _moment; private bool _thenAll, _loadingPast; private int _momentAsk; private const int ThenFew = 8;

        private void StartPast()
        {
            _past = new PastLog(Settings.Folder); PastDays.ItemsSource = _days; ThenList.ItemsSource = _then; _day = DateTime.Today;
            PastChart.Chosen += ShowMoment;
        }

        /// <summary>Called with every sample while the page is open. New minutes appear at the end, and nothing else moves.</summary>
        private async void UpdatePast(bool now = false)
        {
            if (_past == null || PagePerformance.Visibility != Visibility.Visible) return;
            foreach (var w in _then) { ProgramRow p; w.Row = _rows.TryGetValue(w.Key, out p) ? p : null; }
            if (_loadingPast || !now && ((DateTime.Now - _pastShown).TotalSeconds < 30 || _day != DateTime.Today && _days.Count > 0 || PastChart.IsMouseOver)) return;
            _loadingPast = true; _pastShown = DateTime.Now;
            try
            {
                var today = DateTime.Today; var day = _day; if ((today - day).TotalDays >= PastLog.Days) day = _day = today;
                DateTime from = day.ToUniversalTime(), to = day.AddDays(1).ToUniversalTime();
                var got = await Task.Run(() => new { Minutes = _past.Between(from, to), Days = _past.DaysSeen() });
                if (_closed || day != _day) return;
                var days = Enumerable.Range(0, PastLog.Days).Select(i => today.AddDays(-i)).Where(d => d == today || got.Days.Contains(d)).ToList();
                if (!days.SequenceEqual(_days.Select(d => d.Day))) { _days.Clear(); foreach (var d in days) _days.Add(new DayPill { Day = d, Name = (today - d).TotalDays < 2 ? DayOf(d) : Fmt.Weekday(d) }); }
                foreach (var d in _days) d.On = d.Day == day;
                PastChart.Show(from, to, got.Minutes, _slow.All());
                bool none = got.Minutes.Count == 0; PastChart.Visibility = PastLegend.Visibility = none ? Visibility.Collapsed : Visibility.Visible; PastNone.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
                PastClear.Visibility = none && _days.Count < 2 ? Visibility.Collapsed : Visibility.Visible;
                PastNone.Text = day == today ? L.T("Nothing yet. TMN writes down every minute from now on.") : L.T("TMN wasn\u2019t watching on this day.");
                if (none) ThenPart.Visibility = Visibility.Collapsed;
                else if (_moment.HasValue) PastChart.Choose(_moment.Value); else PastChart.Choose(got.Minutes[got.Minutes.Count - 1].Utc);
            }
            finally { _loadingPast = false; }
        }

        private async void ShowMoment(DateTime utc, PastMinute m)
        {
            _moment = utc; int ask = ++_momentAsk; var when = utc.ToLocalTime();
            string at = L.F("{0} at {1}", DayOf(when), when.ToString("t"));
            var who = m == null ? new List<PastUse>() : await Task.Run(() => _past.Who(m)); if (ask != _momentAsk || _closed) return;
            ThenPart.Visibility = Visibility.Visible; ThenTitle.Text = at;
            ThenText.Text = m == null ? L.T("TMN wasn\u2019t watching at that moment.") : L.F("Processor {0}%, memory {1}%, graphics {2}%, disk {3}%, network {4}.", m.Cpu, m.Mem, m.Gpu, m.Disk, Fmt.Rate(m.Net));
            var slow = _slow.All().Find(d => d.From < utc.AddMinutes(1) && d.To > utc);
            if (slow != null) { var r = new SlowRow(); r.Update(slow); ThenText.Text += " " + r.Title + "."; }
            System.Windows.Automation.AutomationProperties.SetHelpText(PastChart, at + ". " + ThenText.Text);
            _use = who; _others = m == null ? 0 : Math.Max(0, m.Programs - who.Count); ShowThen();
        }
        private List<PastUse> _use = new List<PastUse>(); private int _others;

        private void ShowThen()
        {
            var some = _thenAll ? _use : _use.Take(ThenFew).ToList();
            for (int i = 0; i < some.Count; i++)
            {
                var u = some[i]; var w = i < _then.Count ? _then[i] : null;
                if (w == null || w.Key != u.Key)
                {
                    var fresh = new WhoRow { Key = u.Key, Name = u.Name, Path = u.Path, AppId = u.AppId }; if (w == null) _then.Add(fresh); else _then[i] = fresh; w = fresh;
                    Shell.Icon(u.AppId, u.Path, x => fresh.Icon = x);
                }
                w.Cpu = Fmt.Pct(u.Cpu); w.Mem = Fmt.Bytes(u.Memory); w.Gpu = Fmt.Pct(u.Gpu); w.Io = Fmt.Rate(u.Io); w.Net = Fmt.Rate(u.Net); ProgramRow p; w.Row = _rows.TryGetValue(u.Key, out p) ? p : null;
            }
            while (_then.Count > some.Count) _then.RemoveAt(_then.Count - 1);
            ThenTable.Visibility = _use.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ThenMore.Visibility = _use.Count > ThenFew ? Visibility.Visible : Visibility.Collapsed; ThenMore.Content = _thenAll ? L.T("Show fewer") : L.F("Show all {0}", _use.Count);
            ThenRest.Text = _others > 0 ? L.F("{0} used next to nothing and had no window.", L.N(_others, "more program", "more programs")) : ""; ThenRest.Visibility = _others > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PastDay_Click(object s, RoutedEventArgs e) { var d = ((FrameworkElement)s).DataContext as DayPill; if (d == null) return; _day = d.Day; _moment = null; _loadingPast = false; UpdatePast(true); }
        private void ThenMore_Click(object s, RoutedEventArgs e) { _thenAll = !_thenAll; ShowThen(); }
        private async void PastClear_Click(object s, RoutedEventArgs e) { await Task.Run(() => _past.Clear()); _moment = null; _day = DateTime.Today; _loadingPast = false; UpdatePast(true); }
        /// <summary>From a slowdown in the list to its minute.</summary>
        private void SlowTime_Click(object s, RoutedEventArgs e)
        {
            var r = ((FrameworkElement)s).DataContext as SlowRow; if (r == null) return;
            // Its middle: at the very start the program behind it had often only just begun.
            _moment = r.Data.From.AddTicks((r.Data.To - r.Data.From).Ticks / 2); _moment = new DateTime(_moment.Value.Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, DateTimeKind.Utc);
            _day = _moment.Value.ToLocalTime().Date; _loadingPast = false; UpdatePast(true); PastTitle.BringIntoView(new Rect(0, 0, 10, 460)); PastChart.Focus();
        }

        // ------------------------------------------------------------------ where the memory is
        private void UpdateMemory(Snapshot snap)
        {
            if (PagePerformance.Visibility != Visibility.Visible || snap.Stats.MemTotal == 0) return;
            var parts = MemoryParts.Of(snap); double total = snap.Stats.MemTotal;
            // The same rows stay and only their numbers change: rebuilt every second, they would slip away from a screen reader.
            var rows = MemoryList.ItemsSource as List<PartRow>;
            if (rows == null || !rows.Select(r => r.Name).SequenceEqual(parts.Select(p => p.Name))) MemoryList.ItemsSource = rows = parts.Select(p => new PartRow { Name = p.Name, Ready = p.Ready }).ToList();
            for (int i = 0; i < rows.Count; i++) rows[i].Show(parts[i], total);
            MemoryText.Text = L.F("{0} of {1} is in use. The rest can be used at once.", Fmt.Bytes(snap.Stats.MemUsed), Fmt.Bytes(total));
        }
    }
}
