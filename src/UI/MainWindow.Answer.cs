using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Tmn
{
    /// <summary>The top of the window: which program slows the PC down, what it takes, whose work it is, and what to do about it.</summary>
    public partial class MainWindow
    {
        private readonly LoadWatch _load = new LoadWatch(); private readonly Relief _relief = new Relief();
        private ProgramRow _about, _blame, _asker; private object _iconOf; private bool _loadReady;
        private DateTime _loadShown, _changedAt = DateTime.MinValue; private string _shownAs = ""; private Action _live;

        /// <summary>What was just closed. Stays until Done, a new action, or a minute after the result.</summary>
        private sealed class Aftermath { public string Name, Text, First = ""; public bool Strained, Frozen, Done, Told, Helped; public Strain Of; public double Was; public List<ProgramRow> Again; public DateTime At; }
        private Aftermath _after;

        private void ShowClosed(string name, string text, List<ProgramRow> again, bool strained, bool frozen, Relief.Mark mark)
        {
            if (_after != null && !_after.Done && (DateTime.UtcNow - _after.At).TotalSeconds < 15) { again = _after.Again.Concat(again).ToList(); strained |= _after.Strained; frozen |= _after.Frozen; }
            Strain of; double share; _load.Cause(out of, out share); if (!strained) of = Strain.Cpu;
            _after = new Aftermath { Name = name, Text = text, Again = again, Strained = strained, Frozen = frozen, Of = of, At = DateTime.UtcNow,
                Was = !mark.Known || !strained ? 0 : of == Strain.Memory ? mark.Memory / Math.Max(1, LiveRow.TotalMemory) : (of == Strain.Disk ? mark.Disk : mark.Cpu) / 100 };
            HideToast(); Answer(true);
        }

        private void ShowRelief(DateTime now)
        {
            bool waited = _relief.Waiting; string said = _relief.Result(now, _load.Still, b => Fmt.Bytes(b));
            if (said != null && _mode.On && _optimizedLast) { _mode.Said = said; _mode.Save(); }
            if (said != null && !PagePrograms.IsVisible && Toast.Visibility != Visibility.Visible) ShowToast(said, null, null);
            else if (said != null && _after == null) _after = new Aftermath { Name = "", Text = "", Again = new List<ProgramRow>(), Strained = true, Of = _trouble ?? Strain.Cpu };   // slowed down, not closed
            var a = _after; if (a == null) return;
            double age = (now - a.At).TotalSeconds;
            if (!a.Done && !_relief.Waiting && (waited || a.Frozen && age > 3))
            {
                a.Done = true; a.Told = said != null; a.At = now; var stuck = _rows.Values.FirstOrDefault(r => r.Hung && r.State == EndState.None);
                a.Helped = !_load.Short && (said != null && _relief.Helped || a.Frozen && stuck == null);
                if (a.Frozen) a.First = L.F("{0} was frozen and is closed.", a.Name) + (said != null ? " " : " " + (stuck == null ? L.T("Nothing else is frozen.") : L.F("{0} still isn\u2019t responding.", stuck.Name)));
                Answer(true); if (LoadAfter.IsVisible) Voice.Say(LoadAfter);
            }
            // Without a result there is nothing left to wait for. And help that didn't last isn't worth keeping on the screen.
            else if (!Reading && (age > (!a.Done && !_relief.Waiting ? 8 : 60) || a.Done && a.Helped && _load.Short)) { _after = null; Answer(true); }
        }

        /// <summary>Someone is about to press something up there. What it is about must not change now.</summary>
        private bool Reading { get { return AnswerArea.IsMouseOver && IsActive || AnswerArea.IsKeyboardFocusWithin && (DateTime.UtcNow - _lastKey).TotalSeconds < 10 || FactsPopup.IsOpen; } }

        private void UpdateLoad(Snapshot snap)
        {
            _load.Add(snap.Stats, snap.Programs, snap.When); _relief.Add(snap.Stats, snap.When.ToUniversalTime()); ShowRelief(DateTime.UtcNow);
            if (_load.Ready) ShowFacts();
            Answer(false); Follow();
        }

        private Strain? _trouble; private string _own; private bool _picked;
        /// <summary>The large figure and the rows show the reading the answer is about. Only what is shown changes, never the order. The
        /// reading the person had comes back when the trouble is over, and one they pick meanwhile stands.</summary>
        private void Follow()
        {
            if (Reading) return;
            if (_trouble == null) _picked = false;
            string want = _trouble == null || _picked ? _own : _trouble == Strain.Memory ? "Memory" : _trouble == Strain.Disk ? "Io" : _trouble == Strain.Gpu ? "Gpu" : "Cpu";
            if (_trouble == null || _picked) _own = null; else if (_own == null) _own = LiveRow.Measure;
            if (want != null && want != LiveRow.Measure) Show(want);
        }
        private void Show(string reading)
        {
            LiveRow.Measure = reading; foreach (var r in _rows.Values) { r.Remeasure(); foreach (var c in r.Children) c.Remeasure(); }
            ShowSortHeads();
        }

        /// <summary>A program that was asked to close and waits for its user, or that can't save any more. It goes before everything else.</summary>
        private static bool Asks(ProgramRow r) { return r.State == EndState.Closing && r.Asking || r.State == EndState.Confirming && r.Unsaved; }
        private void FollowQuestions()
        {
            var a = _asker != null && Asks(_asker) ? _asker : _rows.Values.FirstOrDefault(Asks);
            if (a == null && _asker == null) return;
            _asker = a; Answer(true);
        }

        /// <summary>The figure under the bar, the bar, the sentence and the row all come from the same sample.</summary>
        private double Used(Strain k) { var s = _snap.Stats; return k == Strain.Memory ? s.MemUsed / Math.Max(1.0, s.MemTotal) : (k == Strain.Disk ? s.DiskActive : k == Strain.Gpu ? s.Gpu : s.Cpu) / 100; }
        private double Takes(ProgramRow r, Strain k)
        {
            var p = r.Program; if (r.State == EndState.Ended || r.State == EndState.Closed) return 0;
            return k == Strain.Memory ? p.Memory / LiveRow.TotalMemory : k == Strain.Disk ? Math.Min(1, p.IoRate / Math.Max(1, _snap.Stats.DiskBytes)) * _snap.Stats.DiskActive / 100 : k == Strain.Gpu ? p.Gpu / 100 : p.Cpu / 100;
        }

        private void Answer(bool now)
        {
            if (_snap == null) return;
            bool gone = _about != null && (_about.State == EndState.Ended || _about.State == EndState.Closed);
            bool busy = _about != null && (_about.State == EndState.Confirming || _about.State == EndState.Closing || _about.State == EndState.Ending);
            // Same promise as the list: nothing changes under the pointer, or while a question waits for an answer.
            if (!now && _loadReady && !gone && (Reading || busy || (DateTime.UtcNow - _loadShown).TotalSeconds < 5)) { if (_live != null) _live(); return; }
            _loadReady = _load.Ready; _loadShown = DateTime.UtcNow;
            ShowEarlier();

            Strain of; double part; var cause = _load.Cause(out of, out part); ProgramRow r = null;
            if (cause != null && (!_rows.TryGetValue(cause.Key, out r) || r.Program.IsSelf || r.State == EndState.Ended || r.State == EndState.Closed)) r = null;
            Blame(r != null && !cause.Hung && !r.Slowed ? r : null);

            if (_asker != null)
            {
                var q = _asker; bool stuck = q.State == EndState.Confirming; string doc = q.Unsaved ? L.F("\u201C{0}\u201D isn\u2019t saved.", Document(q)) + " " : "";
                Say(stuck ? L.F("{0} has unsaved work", q.Name) : L.F("{0} wants to ask you something", q.Name), q,
                    () => stuck ? L.T("It isn\u2019t responding, so it can\u2019t save now. It may still recover.") : L.T("It was asked to close, and it is still open."),
                    doc + (stuck ? "" : L.T("It is probably waiting for you to save. Answer it in its window.")), _trouble ?? Strain.Cpu, null, 0, _trouble != null);
                Buttons(show: !stuck, force: true, leave: true); return;
            }
            if (!_load.Ready) { Say(L.T("Taking a first look\u2026"), null, () => L.T("This takes a few seconds."), "", Strain.Cpu, null); Buttons(); return; }

            var a = _after;
            if (a != null)
            {
                string title = a.Name.Length == 0 ? L.T(a.Helped ? "That helped" : "Here is what changed") : a.Done && a.Helped ? L.T("That helped") : a.Done && a.Strained && r != null ? L.F("{0} wasn\u2019t the only cause", a.Name) : L.F("{0} is closed", a.Name);
                Say(title, a.Done && !a.Helped ? r : null, () => a.Text, !a.Done && (a.Strained || a.Frozen) ? L.T("Checking whether that helped\u2026") : a.Done && !a.Helped && r != null ? L.F("Now {0} takes the most. {1}", r.Name, Work(r, false)).TrimEnd() : "", a.Of,
                    a.Done && (a.Told || a.First.Length > 0) ? () => a.First + (a.Told ? _relief.Again(_snap.Stats, _load.Still, b => Fmt.Bytes(b)) : "") : (Func<string>)null, a.Done && !a.Helped ? 0 : a.Was, a.Strained);
                Buttons(again: a.Again.Count > 0, end: _about != null && !_about.Unsaved, close: _about != null && _about.Unsaved, done: a.Done); if (_about != null) AnswerEnd.Content = L.F("End {0}", _about.Name); return;
            }
            if (r != null && cause.Hung)
            {
                Say(L.F("{0} is not responding", r.Name), r, () => L.T("The rest of the PC can keep up."), Work(r, false), Strain.Cpu, null); AnswerBar.Share = 0;
                Buttons(end: !r.Unsaved, force: r.Unsaved, main: true); return;
            }
            if (r != null && r.Slowed) { Held(r, of); return; }
            if (r != null)
            {
                bool slow = of != Strain.Memory && r.CanSlow && !r.Unsaved; var row = r;
                Say(L.F("{0} is slowing this PC down", r.Name), r,
                    () => of == Strain.Memory ? L.F("It takes {0} of memory, and there is almost none left.", Fmt.Bytes(row.Program.Memory))
                        : of == Strain.Disk ? L.F("It keeps the disk busy with {0}, so opening programs and files takes longer.", Fmt.Rate(row.Program.IoRate))
                        : L.F("It takes {0} of the processor, so everything else has to wait.", Fmt.Pct(row.Program.Cpu)),
                    Work(r, slow), of, null, 0, true);
                Buttons(slow: slow, end: !r.Unsaved, close: r.Unsaved, force: r.Unsaved, main: !slow); return;
            }
            bool calm = _load.Calm;
            if (_load.Strained)
            {
                var k = _load.Strains(Strain.Memory) ? Strain.Memory : _load.Strains(Strain.Cpu) ? Strain.Cpu : _load.Strains(Strain.Disk) ? Strain.Disk : Strain.Gpu;
                Say(_load.Headline, null, () => _load.Meaning, k == Strain.Gpu ? "" : L.T("No single program is behind it."), k, null, 0, true); Buttons(choose: true); return;
            }
            var held = calm ? _rows.Values.FirstOrDefault(x => x.Slowed && x.State == EndState.None && x.CanSlow) : null;
            if (held != null) { Held(held, Strain.Cpu); return; }
            Say(_load.Headline, null, () => _load.Meaning, calm ? _worth : "", Strain.Cpu, null); Buttons(feels: calm);
        }

        private void Held(ProgramRow r, Strain of)
        {
            Say(L.F("{0} is held back", r.Name), r, () => L.T("It stays open and only gets what the other programs leave over."), "", of, null, 0, _load.Strained); AnswerBar.Hot = false;
            Buttons(slow: true, end: !r.Unsaved, close: r.Unsaved);
        }

        /// <summary>The name of what isn't saved, without the marks editors put in front of it.</summary>
        private static string Document(ProgramRow r) { string t = (r.Program.UnsavedTitle ?? "").Trim('*', '\u25CF', '\u2022', ' '); return Short(t.Length > 0 ? t : r.Name); }
        private static string Short(string t) { return t.Length > 44 ? t.Substring(0, 43).TrimEnd() + "\u2026" : t; }

        /// <summary>Whose work it is, before End is pressed. Only what is certain: its window's title is, a guess about it isn't.</summary>
        private string Work(ProgramRow r, bool slow)
        {
            var p = r.Program;
            if (p.UnsavedTitle != null) return L.F("\u201C{0}\u201D isn\u2019t saved.", Document(r)) + " " + (p.Hung ? L.T("It can\u2019t ask you to save now. It may still recover.") : L.T("Close normally lets it ask you to save first."));
            string known = Explain.For(p.Main); if (known != null) return known;
            var titles = p.Windows.Select(w => (w.Title ?? "").Trim()).Where(t => t.Length > 0 && !string.Equals(t, p.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (titles.Count == 1) return L.F("Its window says \u201C{0}\u201D.", Short(titles[0])) + (slow ? " " + L.T("If that is your work, slow it down. It keeps going.") : "");
            if (p.Windows.Any()) return slow ? L.T("If you are working in it, slow it down. It keeps going.") : "";
            return slow ? L.T("TMN can\u2019t tell what it is doing. It may be working for you, so try Slow down first. It keeps going.") : L.T("TMN can\u2019t tell what it is doing.");
        }

        private void Say(string title, ProgramRow r, Func<string> text, string work, Strain of, Func<string> result, double was = 0, bool trouble = false)
        {
            _trouble = trouble ? of : (Strain?)null;
            string key = title + "|" + (r == null ? "" : r.Key);
            if (key != _shownAs) { _shownAs = key; _changedAt = DateTime.UtcNow; }
            if (LoadTitle.Text != title) { LoadTitle.Text = title; Voice.Say(LoadTitle); }
            LoadWork.Text = work; Show(LoadWork, work.Length > 0); Show(LoadAfter, result != null); Show(LoadText, result == null);
            _about = r; AnswerButtons.DataContext = r;
            if (r == null) { AnswerIcon.Source = null; AnswerIcon.Visibility = Visibility.Collapsed; _iconOf = null; }
            else if (_iconOf != (object)r) { _iconOf = r; AnswerIcon.Source = r.Icon; AnswerIcon.Visibility = Visibility.Visible; Shell.Icon(r.Program.AppId, r.Program.Path, i => { if (_iconOf == (object)r) AnswerIcon.Source = i; }, Shell.Big); }
            _live = () =>
            {
                if (result != null) LoadAfter.Text = result(); else LoadText.Text = text();
                AnswerBar.Share = r == null ? 0 : Takes(r, of); AnswerBar.Used = Used(of);
            };
            AnswerBar.Hot = true; AnswerBar.Was = was; _live();
        }

        /// <param name="main">The first button is End, because slowing it down wouldn't help.</param>
        private void Buttons(bool show = false, bool slow = false, bool close = false, bool end = false, bool again = false, bool force = false, bool leave = false, bool done = false, bool choose = false, bool feels = false, bool main = false)
        {
            AnswerEnd.SetBinding(ContentControl.ContentProperty, "EndText"); Show(AnswerShow, show); Show(AnswerSlow, slow); Show(AnswerClose, close); Show(AnswerEnd, end && _about.ShowEnd); Show(AnswerAgain, again); Show(AnswerForce, force); Show(AnswerLeave, leave);
            Show(AnswerDone, done); Show(AnswerChoose, choose); Show(AnswerFeels, feels); Show(AnswerEarlier, feels && _hasEarlier);
            AnswerEnd.Style = (Style)FindResource(main ? "Main" : (object)typeof(Button)); AnswerForce.Style = (Style)FindResource(show || close ? "Tool" : (object)typeof(Button));
        }
        private static void Show(UIElement e, bool on) { e.Visibility = on ? Visibility.Visible : Visibility.Collapsed; }

        private void Blame(ProgramRow r) { if (r == _blame) return; if (_blame != null) _blame.Blamed = false; _blame = r; if (r != null) r.Blamed = true; }

        /// <summary>What it says has just changed, so this press was meant for something else.</summary>
        private bool TooSoon { get { return (DateTime.UtcNow - _changedAt).TotalMilliseconds < 500; } }
        private void Answer_Press(object s, MouseButtonEventArgs e) { if (TooSoon) e.Handled = true; }
        private void AnswerShow_Click(object s, RoutedEventArgs e) { if (_about != null) ShowWindowOf(_about); }
        private void AnswerForce_Click(object s, RoutedEventArgs e) { if (_about != null && !TooSoon) Force(new List<LiveRow> { _about }); }
        private void AnswerLeave_Click(object s, RoutedEventArgs e) { var r = _about; if (r == null) return; r.State = EndState.None; r.Note = ""; UpdateDetails(); Answer(true); }
        private void AnswerAgain_Click(object s, RoutedEventArgs e) { var a = _after; if (a == null) return; _after = null; OpenAgain(a.Again); Answer(true); }
        private void AnswerDone_Click(object s, RoutedEventArgs e) { _after = null; Answer(true); }
        private void AnswerChoose_Click(object s, RoutedEventArgs e) { TabOptimize.IsChecked = true; }
        private void ManyForce_Click(object s, RoutedEventArgs e) { Force(List.SelectedItems.OfType<ProgramRow>().Cast<LiveRow>().ToList()); }

        /// <summary>"End without saving". Its own button with its own words, so that work is never lost by pressing End twice.</summary>
        private void Force(List<LiveRow> rows)
        {
            rows = rows.Where(r => r.CanEnd && !(r is ProgramRow && ((ProgramRow)r).Program.IsSelf) && ProcsOf(r).TrueForAll(Killer.MayTouch)).ToList();
            foreach (var r in rows.Where(r => r.State == EndState.Closing).ToList()) { r.State = EndState.Ending; rows.Remove(r); }   // whoever waits for it does the rest
            foreach (var r in rows) { r.Restarting = false; r.State = EndState.Confirming; }
            if (rows.Count > 0) EndNow(rows);
        }
    }
}
