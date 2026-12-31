using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Tmn
{
    /// <summary>A program to choose at the top of the Optimize page.</summary>
    public sealed class ChoiceRow : Notifier
    {
        public string Key { get; set; }
        public string Name { get; set; }
        private ImageSource _icon; public ImageSource Icon { get { return _icon; } set { Set(ref _icon, value, "Icon"); } }
        private bool _on; public bool On { get { return _on; } set { if (Set(ref _on, value, "On")) Raise("Said"); } }
        public string Said { get { return _on ? L.T("Chosen") : L.T("Not chosen"); } }   // a screen reader can’t see the check mark
    }

    /// <summary>Something the mode would close, with a switch.</summary>
    public sealed class RoomRow : Notifier
    {
        public Candidate It;
        public string Name { get { return It.Name; } }
        public string Why { get { return It.Why; } }
        public bool Can { get { return !It.Blocked; } }
        public string Uses { get { return Fmt.Bytes(It.Memory) + (It.Cpu >= 1 ? L.F(", {0} processor", Fmt.Pct(It.Cpu)) : ""); } }
        public string Admin { get { return It.Services.Count == 0 ? "" : It.Procs.Count == 0 ? L.T("Service, needs admin rights") : L.T("Its service needs admin rights"); } }
        public string Help { get { return L.F("On closes it. {0}. {1}", Uses, Why); } }
        private ImageSource _icon; public ImageSource Icon { get { return _icon; } set { Set(ref _icon, value, "Icon"); } }
        private bool _on; public bool On { get { return _on; } set { if (Set(ref _on, value, "On")) Raise("Fate"); } }
        public string Fate { get { return On ? L.T("Will be closed") : L.T("Stays open"); } }
    }

    /// <summary>Something the mode closed, or is still waiting for.</summary>
    public sealed class AwayRow : Notifier
    {
        public string Key { get; set; }
        public string Name { get; set; }
        private ImageSource _icon; public ImageSource Icon { get { return _icon; } set { Set(ref _icon, value, "Icon"); } }
        private string _state = ""; public string State { get { return _state; } set { Set(ref _state, value, "State"); } }
        private string _action = ""; public string Action { get { return _action; } set { if (Set(ref _action, value, "Action")) { Raise("Can"); Raise("Help"); } } }
        public bool Can { get { return _action.Length > 0; } }
        public string Help { get { return _action + ": " + Name.Replace("_", "__"); } }
    }

    /// <summary>"Optimize for": choose what you need now, and TMN closes what it doesn't need. Everything can be brought back.</summary>
    public partial class MainWindow
    {
        private Mode _mode = new Mode(null);   // like the slowed programs: no files until the window really starts
        private readonly ObservableCollection<ChoiceRow> _choices = new ObservableCollection<ChoiceRow>();
        private readonly ObservableCollection<RoomRow> _room = new ObservableCollection<RoomRow>(), _spared = new ObservableCollection<RoomRow>();
        private readonly ObservableCollection<AwayRow> _away = new ObservableCollection<AwayRow>();
        private readonly Dictionary<string, Leaver> _leaving = new Dictionary<string, Leaver>();   // asked to close by the mode and not gone yet
        private sealed class Leaver { public ProgramRow Row; public bool HadWindow; public Use Used; public List<Proc> Kept = new List<Proc>(); }   // Kept: its services, which are never ended
        private readonly HashSet<string> _stayed = new HashSet<string>();
        private bool _optimizing, _neededSeen, _neededTold, _offer; private DateTime _neededGone; private int _planning;
        private DateTime _planned; private Snapshot _modeSnap;   // the newest look at the PC, also while nobody looks at TMN
        private readonly HashSet<string> _family = new HashSet<string>();                       // the chosen programs, and what they started since
        private readonly Dictionary<int, long> _familyPids = new Dictionary<int, long>();

        private void StartOptimize()
        {
            _mode = new Mode(System.IO.Path.Combine(Settings.Folder, "optimize.txt")); Optimizer.TabsReturn = !Elevated.IsAdmin;
            _neededSeen = _mode.On;   // it was there when the mode began
            LoadSetups();
        }

        private List<string> Chosen { get { return _choices.Where(c => c.On).Select(c => c.Key).ToList(); } }

        /// <summary>The page was opened, or chosen for some programs from the list.</summary>
        private void LoadOptimize(List<ProgramRow> picks = null)
        {
            ShowOptimize(); if (_mode.On || _snap == null) return;
            var on = picks != null ? picks.Select(p => p.Key).ToList() : _choices.Count > 0 ? Chosen : _mode.Last.ToList();
            _choices.Clear();
            foreach (var r in _rows.Values.Where(r => MayNeed(r) && (r.Program.Section == Section.Apps || on.Contains(r.Key))).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)) AddChoice(r, on.Contains(r.Key));
            PlanRoom();
        }
        private static bool MayNeed(ProgramRow r) { return r.Program != null && !r.Program.IsSelf && !r.Program.IsShell && r.Program.Section != Section.Windows && r.State != EndState.Ended && r.State != EndState.Closed; }
        private void AddChoice(ProgramRow r, bool on)
        {
            var c = new ChoiceRow { Key = r.Key, Name = r.Name, Icon = r.Icon, On = on }; if (c.Icon == null) Shell.Icon(r.Program.AppId, r.Program.Path, i => c.Icon = i);
            _choices.Add(c);
        }

        private void Choice_Click(object s, RoutedEventArgs e)
        {
            var c = (ChoiceRow)((FrameworkElement)s).DataContext; c.On = !c.On; PlanRoom();
        }

        /// <summary>Works out what could be closed. The rows then stay where they are until something else is chosen, or something opens or
        /// closes while nobody points at the page.</summary>
        private async void PlanRoom(bool again = false)
        {
            _planned = DateTime.UtcNow; int mine = ++_planning; var chosen = Chosen; var snap = _snap;
            if (chosen.Count == 0) { _room.Clear(); _spared.Clear(); ShowOptimize(); return; }
            List<Candidate> plan;
            plan = await Judged(snap, chosen);
            if (mine != _planning || _closed || _optimizing || _mode.On) return;
            var were = _room.Concat(_spared).ToDictionary(x => x.It.Key);
            if (again && (PageOptimize.IsMouseOver || plan.Count == were.Count && plan.TrueForAll(c => were.ContainsKey(c.Key) && were[c.Key].It.Why == c.Why && were[c.Key].It.Suggested == c.Suggested))) return;
            _room.Clear(); _spared.Clear();
            foreach (var c in plan)
            {
                var row = new RoomRow { It = c, On = c.Suggested && !_mode.Choices.ContainsKey(c.Key) }; RoomRow was;
                if (again && !c.Blocked && were.TryGetValue(c.Key, out was) && was.It.Why == c.Why) row.On = was.On;
                if (c.Program != null) Shell.Icon(c.Program.AppId, c.Program.Path, i => row.Icon = i);
                (c.Suggested ? _room : _spared).Add(row);
            }
            ShowOptimize();
        }

        private Task<List<Candidate>> Judged(Snapshot snap, List<string> chosen)
        {
            var futile = new Dictionary<string, bool>(_mode.Futile);
            return Task.Run(() =>
            {
                try { return Optimizer.Learned(Optimizer.Plan(snap, chosen, ServiceControl.Running(), Ports.Links(), Optimizer.Recording(), Optimizer.MayClose), futile); }
                catch (Exception ex) { Log.Write(ex); return new List<Candidate>(); }
            });
        }

        private void Room_Click(object s, RoutedEventArgs e)
        {
            var box = (CheckBox)s; var r = (RoomRow)box.DataContext; r.On = box.IsChecked == true;
            if (r.It.Suggested) { if (r.On) _mode.Choices.Remove(r.It.Key); else _mode.Choices[r.It.Key] = false; _mode.Save(); }   // only what stays open is remembered, never what gets closed against a reason
            ShowOptimize();
        }

        private List<RoomRow> Ticked { get { return _room.Concat(_spared).Where(r => r.On && !r.It.Blocked).ToList(); } }

        private void ShowOptimize()
        {
            bool away = _mode.On; OptChoose.Visibility = away ? Visibility.Collapsed : Visibility.Visible; OptAway.Visibility = away ? Visibility.Visible : Visibility.Collapsed;
            if (away)
            {
                OptOnTitle.Text = _mode.Over ? L.T("Not everything is back yet") : L.F("Optimized for {0}", _mode.Names);
                BackButton.Content = _mode.Over ? L.T("Try again") : L.T("Bring everything back"); LeaveButton.Content = _mode.Over ? L.T("Leave it like this") : L.T("Leave them closed");
                BackSwitch.Visibility = _mode.Over ? Visibility.Collapsed : Visibility.Visible;
                BackSwitch.IsChecked = _mode.BackNow; BackSwitch.Content = _mode.For.Count == 1 ? L.F("Bring everything back by itself when {0} closes", _mode.Names) : L.T("Bring everything back by itself when they have all closed");
                BackButton.IsEnabled = LeaveButton.IsEnabled = !_optimizing; ShowAway(); return;
            }
            var chosen = _choices.Where(c => c.On).Select(c => c.Name).ToList(); var go = Ticked;
            OptNone.Text = _choices.Count == 0 ? L.T("Open the program first. Then it can be chosen here.") : L.T("Choose at least one program to see what would be closed.");
            OptNone.Visibility = chosen.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            OptPlan.Visibility = chosen.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            int programs = go.Count(r => r.It.Procs.Count > 0), services = go.Count(r => r.It.Procs.Count == 0);
            string some = L.N(programs, "program", "programs"), them = L.N(services, "service", "services"), room = Fmt.Bytes(go.Sum(r => (double)r.It.Memory)); double cpu = go.Sum(r => r.It.Cpu);
            if (cpu >= 1) room = L.F("{0} and {1} of the processor", room, Fmt.Pct(cpu));
            OptSum.Text = go.Count == 0 ? L.T("Nothing to close") : services == 0 ? L.F("Closing {0} frees {1}", some, room) : programs == 0 ? L.F("Stopping {0} frees {1}", them, room) : L.F("Closing {0} and stopping {1} frees {2}", some, them, room);
            bool admin = !Elevated.IsAdmin && go.Exists(r => r.It.Services.Count > 0);
            OptHow.Text = go.Count == 0 ? L.T("Switch something on below to close it.") : L.T("Programs are asked to close, so they can save or ask you first. You can bring everything back with one press.") + (admin ? " " + L.T("Windows asks for admin rights for the services. If you say no, only the programs are closed.") : "");
            OptButton.IsEnabled = go.Count > 0 && !_optimizing;
            OptButton.Content = new TextBlock { Text = L.F("Optimize for {0}", chosen.Count > 2 ? L.N(chosen.Count, "program", "programs") : Fmt.Join(chosen)), MaxWidth = 420, Foreground = OptButton.Foreground };
            System.Windows.Automation.AutomationProperties.SetName(OptButton, L.T("Optimize now"));
            ShowSaving(); RoomPart.Visibility = _room.Count > 0 ? Visibility.Visible : Visibility.Collapsed; SparedPart.Visibility = _spared.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OptimizeThese(List<ProgramRow> picks)
        {
            if (_mode.On && !EndIfEmpty()) { TabOptimize.IsChecked = true; ShowToast(L.F("TMN is already optimized for {0}. Bring everything back first, then choose again.", _mode.Names), null, null); return; }
            _choices.Clear(); TabOptimize.IsChecked = true; LoadOptimize(picks.Where(MayNeed).ToList());
        }
        private void ManyOptimize_Click(object s, RoutedEventArgs e) { OptimizeThese(List.SelectedItems.OfType<ProgramRow>().ToList()); }

        // ------------------------------------------------------------------ closing
        private async void Optimize_Click(object s, RoutedEventArgs e)
        {
            var ticked = Ticked; if (ticked.Count == 0) return; if (_notice != null) _notice.Close();
            await MakeRoomFor(_choices.Where(c => c.On).Select(c => new KeyValuePair<string, string>(c.Key, c.Name)).ToList(), ticked, "");
        }

        private bool _optimizedLast;   // the next result to be told is about this mode
        /// <param name="setup">the setup that starts this by itself, or nothing when someone pressed the button</param>
        private async Task MakeRoomFor(List<KeyValuePair<string, string>> needed, List<RoomRow> ticked, string setup)
        {
            if (_optimizing || _mode.On) return; bool alone = setup.Length > 0;
            if (alone && _asleep && _modeSnap != null) Apply(_modeSnap);   // the list is as old as the last time someone looked at it
            if (_optimizing || _mode.On) return;
            _optimizing = true; _planning++; _leaving.Clear(); _stayed.Clear(); _away.Clear(); _neededSeen = _neededTold = _offer = false; _neededGone = DateTime.MinValue; _family.Clear(); _familyPids.Clear();
            OptButton.IsEnabled = false; HideToast(); string note = "";
            try
            {
                // The list may be minutes old. A call, an installer or unsaved work that came since then counts.
                var plan = await Judged(alone ? _modeSnap ?? _snap : _snap, needed.Select(n => n.Key).ToList()); var go = new List<Candidate>(); var stay = new List<KeyValuePair<RoomRow, string>>();
                foreach (var t in ticked)
                {
                    var now = plan.Find(x => x.Key == t.It.Key); if (now == null) continue;   // closed by itself, or small by now
                    if (!now.Blocked && (now.Suggested || !t.It.Suggested && now.Why == t.It.Why)) go.Add(now); else stay.Add(new KeyValuePair<RoomRow, string>(t, now.Why));
                }
                var mark = _relief.Now(); bool strained = _load.Strained;
                _mode.Begin(needed, setup);
                foreach (var x in stay) Stays(x.Key.It.Key, x.Key.Name, x.Key.Icon, x.Value);
                ShowOptimize();
                // Windows asks first, while the person is still here. A no only keeps the services.
                var services = go.SelectMany(x => x.Services).Take(ServiceControl.Most).ToList();
                if (services.Count > 0 && !(alone && !Elevated.IsAdmin)) note = await StopServices(services);
                var jobs = new List<Task>();
                foreach (var c in go.Where(x => x.Procs.Count > 0))
                {
                    ProgramRow r; if (!_rows.TryGetValue(c.Key, out r) || r.State == EndState.Ended || r.State == EndState.Closed) continue;   // closed by itself meanwhile
                    if (r.State != EndState.None && r.State != EndState.NeedsAdmin && r.State != EndState.Confirming) continue;   // being ended already
                    var own = new HashSet<int>(c.Services.Select(x => x.Pid)); var kept = r.Program.Procs.Where(p => own.Contains(p.Pid)).ToList();
                    _leaving[r.Key] = new Leaver { Row = r, HadWindow = r.Program.Windows.Any(), Kept = kept, Used = new Use { Memory = c.Procs.Sum(p => p.PrivateBytes), Cpu = kept.Count == 0 && !_asleep ? r.AvgCpu : c.Procs.Sum(p => p.Cpu) } }; r.State = EndState.None;
                    if (kept.Count > 0) r.Scope = r.Program.Procs.Except(kept).ToList();
                    jobs.Add(MakeRoom(r, c.Program.UnsavedTitle != null));
                }
                await Task.WhenAny(Task.WhenAll(jobs), Task.Delay(20000)); NoteGone();
                if (!alone && _mode.Closed.Count + _mode.Stopped.Count > 0) { _relief.Began(L.F("optimizing for {0}", _mode.Names), mark, strained, DateTime.UtcNow); _optimizedLast = true; }
            }
            catch (Exception ex) { Log.Write(ex); }
            finally { _optimizing = false; }
            _room.Clear(); _spared.Clear();
            int waits = _leaving.Count, closed = _mode.Closed.Count; string said = closed > 0 ? L.F("Closed {0}.", L.N(closed, "program", "programs")) : waits == 0 && _mode.Stopped.Count == 0 ? L.T("Nothing was closed.") : "";
            if (closed > 0 && Gained) said += " " + GainText + ".";
            if (waits > 0) said += (said.Length > 0 ? " " : "") + (waits == 1 ? L.F("{0} is still open and may be asking you something.", _leaving.Values.First().Row.Name) : L.F("{0} programs are still open and may be asking you something.", waits));
            else if (closed + _mode.Stopped.Count == 0) { var a = _away.FirstOrDefault(x => _stayed.Contains(x.Key)); if (a != null) said += " " + L.F("{0} stays open: {1}.", a.Name, a.State.TrimEnd('.')); }
            if (!EndIfEmpty()) ShowOptimize();
            ShowToast((said + " " + note).Trim(), null, null); _wake.Set();
        }

        /// <summary>Nothing closed, stopped or waited for: then there is nothing to be in, and nothing to bring back.</summary>
        private bool EndIfEmpty()
        {
            if (!_mode.On || _optimizing || _mode.Closed.Count + _mode.Stopped.Count + _leaving.Count > 0) return false;
            _mode.End(); _stayed.Clear(); _choices.Clear(); if (PageOptimize.Visibility == Visibility.Visible) LoadOptimize(); return true;
        }

        private async Task<string> StopServices(List<RunningService> services)
        {
            int done = await SetServices(services.Select(x => x.Name).ToList(), false);
            if (done < 0) return L.T("The services keep running.");
            int n = 0; for (int i = 0; i < services.Count; i++) if ((done >> i & 1) == 1) { _mode.Stopped.Add(new KeyValuePair<string, string>(services[i].Name, services[i].Display)); n++; }
            foreach (var g in services.Where(x => _mode.Stopped.Exists(k => k.Key == x.Name)).GroupBy(x => x.Pid)) { Proc h; if (_snap != null && _snap.ByPid.TryGetValue(g.Key, out h)) _mode.Used["svc|" + g.First().Name] = new Use { Memory = h.PrivateBytes, Cpu = h.Cpu }; }
            _judgeServices = DateTime.UtcNow.AddSeconds(45); _mode.Save();
            return n == services.Count ? "" : L.F("{0} couldn\u2019t be stopped.", L.N(services.Count - n, "service", "services"));
        }

        /// <returns>one bit for each service that was changed, or -1 if Windows was not allowed to</returns>
        private static async Task<int> SetServices(List<string> names, bool run)
        {
            if (Killer.Limited) return -1;
            if (Elevated.IsAdmin) return await Task.Run(() => ServiceControl.Set(names, run));
            int code = await Task.Run(() => Elevated.Run("--services " + (run ? "start " : "stop ") + string.Join(",", names.Select(Uri.EscapeDataString))));
            return code >= ServiceControl.Answer ? code - ServiceControl.Answer : code == Elevated.Cancelled ? -1 : 0;
        }

        /// <summary>Asks one program to leave. Nothing that answers no, or asks its user something, is closed.</summary>
        private async Task MakeRoom(ProgramRow r, bool known)
        {
            try
            {
                if (Risky(r) && !(known && CanAnswer(r))) { StaysOpen(r, L.T("Has unsaved changes")); return; }   // typed since the list was made. Known and switched on anyway: it gets to ask
                bool seen = CanAnswer(r); var procs = ProcsOf(r);
                r.State = EndState.Closing; WaitUntilSeen(r);
                // A browser that closes one window after the other only remembers the last one. Told that Windows closes it, it remembers them all.
                if (seen && !Optimizer.Chromium.IsMatch(r.Program.Main.Name) && !await LeavePolitely(r, false)) return;   // it is asking something. Linger looks after it
                if (r.State == EndState.Closing)
                {
                    r.Note = L.T("Closing");
                    string no = await Task.Run(() => Killer.AskToLeave(procs));
                    if (no != null && r.State == EndState.Closing) { r.State = EndState.None; r.Note = ""; StaysOpen(r, no); return; }
                    if (r.State != EndState.Closing && r.State != EndState.Ending) return;   // the person did something else with it
                    if (r.Scope == null) r.Scope = procs;
                }
                await EndRows(new List<LiveRow> { r });
            }
            catch (Exception ex) { Log.Write(ex); r.State = EndState.None; StaysOpen(r, L.T("Still open")); }
        }

        /// <summary>Some are gone before anyone had to end them, and some once their user has answered.</summary>
        private void NoteGone() { foreach (var l in _leaving.Values.ToList()) if (l.Row.State == EndState.Ended || l.Row.State == EndState.Closed) MadeRoom(l.Row); }

        private void StaysOpen(ProgramRow r, string why)
        {
            if (_leaving.Remove(r.Key)) { r.Scope = null; Stays(r.Key, r.Name, r.Icon, why); }
        }
        private void Stays(string key, string name, ImageSource icon, string why)
        {
            _stayed.Add(key); var a = _away.FirstOrDefault(x => x.Key == key);
            if (a == null) { a = new AwayRow { Key = key, Name = name, Icon = icon }; _away.Add(a); }
            a.State = why; a.Action = "";
        }

        /// <summary>One of the programs the mode asked to close is gone. What is needed to open it again is written down at once.</summary>
        private void MadeRoom(ProgramRow r)
        {
            Leaver l; if (!_leaving.TryGetValue(r.Key, out l)) return;
            _leaving.Remove(r.Key); if (!_mode.On) return; bool hadWindow = l.HadWindow;
            if (l.Kept.Exists(Killer.IsRunning)) r.State = EndState.None;   // its service still runs, and belongs in the list
            var m = r.Starter.Id; _mode.Used[r.Key] = l.Used; _mode.Returned.Remove(r.Key);
            _mode.Add(new ClosedProgram { Key = r.Key, Name = r.Name, AppId = m.AppId, Path = m.Path, Args = Optimizer.ArgsFor(m.ExeName.Length > 0 ? m.ExeName : r.Starter.Name, Killer.ArgsOf(m.CommandLine, m.Path), hadWindow) });
        }

        // ------------------------------------------------------------------ bringing back
        private void ShowAway()
        {
            var want = new List<string>();
            Func<string, string, ProgramRow, AwayRow> row = (key, name, r) =>
            {
                want.Add(key); var a = _away.FirstOrDefault(x => x.Key == key);
                if (a == null) { a = new AwayRow { Key = key, Name = name }; _away.Add(a); }
                if (a.Icon == null && r != null) a.Icon = r.Icon;
                return a;
            };
            foreach (var l in _leaving) { var r = l.Value.Row; var a = row(l.Key, r.Name, r); bool asks = r.Note == L.T("Waiting for you"); a.State = asks ? L.T("Still open, waiting for you") : L.T("Closing"); a.Action = asks ? L.T("Show window") : ""; }
            foreach (string k in _stayed) want.Add(k);
            foreach (var c in _mode.Closed)
            {
                ProgramRow r; _rows.TryGetValue(c.Key, out r); bool runs = c.Runs(_modeSnap);
                var a = row(c.Key, c.Name, r); if (a.Icon == null && !_iconAsked.Contains(c.Key)) { _iconAsked.Add(c.Key); Shell.Icon(c.AppId, c.Path, i => a.Icon = i); }
                a.State = runs ? _mode.Returned.Contains(c.Key) ? L.T("Was open again within a minute") + (_mode.Futile.ContainsKey(c.Key) ? ". " + L.T("TMN won\u2019t suggest it next time") : "") : L.T("Running again") : L.T("Closed"); a.Action = runs ? "" : L.T("Open again");
            }
            foreach (var s in _mode.Stopped) { var a = row("svc|" + s.Key, s.Value, null); a.State = _mode.Returned.Contains("svc|" + s.Key) ? L.T("Service, Windows started it again. TMN won\u2019t suggest it next time") : L.T("Service, stopped"); }
            for (int i = _away.Count - 1; i >= 0; i--) if (!want.Contains(_away[i].Key)) _away.RemoveAt(i);
            string t = _mode.Over ? (_mode.Stopped.Count > 0 ? L.F("{0} still stopped. Trying again asks for admin rights. They also start again when you restart the PC.", L.N(_mode.Stopped.Count, "service is", "services are")) : L.T("These couldn\u2019t be opened. Start them the way you usually do.")) : L.F(_mode.Stopped.Count == 0 ? "Closed {0}, at {2}." : _mode.Closed.Count == 0 ? "No program closed and stopped {1}, at {2}." : "Closed {0} and stopped {1}, at {2}.", L.N(_mode.Closed.Count, "program", "programs"), L.N(_mode.Stopped.Count, "service", "services"), _mode.Since.ToLocalTime().ToString("t")) + (_mode.Stopped.Count > 0 ? " " + L.T("Services also come back when you restart the PC.") : "");
            if (_mode.SetupName.Length > 0 && !_mode.Over) t += " " + L.F("It started by itself, from your setup {0}.", _mode.SetupName);
            if (_mode.Said.Length > 0 && !_mode.Over) t += "\n" + _mode.Said;
            if (OptOnText.Text != t) OptOnText.Text = t;
            string gain = _mode.Over ? "" : GainText; if (OptGain.Text != gain) OptGain.Text = gain; OptGain.Visibility = gain.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        private readonly HashSet<string> _iconAsked = new HashSet<string>();

        private void Away_Click(object s, RoutedEventArgs e)
        {
            var a = (AwayRow)((FrameworkElement)s).DataContext; ProgramRow r;
            if (_leaving.ContainsKey(a.Key)) { if (_rows.TryGetValue(a.Key, out r)) ShowWindowOf(r); return; }
            var c = _mode.Closed.Find(x => x.Key == a.Key); if (c == null) return;
            if (!OpenAgain(c)) { ShowToast(L.F("TMN couldn\u2019t open {0} again. Start it the way you usually do.", c.Name), null, null); return; }
            _mode.Closed.Remove(c); _mode.Save(); ShowAway(); _wake.Set();
        }

        private bool OpenAgain(ClosedProgram c) { ProgramRow r; if (_rows.TryGetValue(c.Key, out r)) r.Relaunched = true; _setupWatch.Expect(c.Key, DateTime.UtcNow); return Shell.Launch(c.AppId, c.Path, c.Args); }

        private void Back_Click(object s, RoutedEventArgs e) { BringBack(false); }
        private void Leave_Click(object s, RoutedEventArgs e) { BringBack(false, false); }
        private void BackSwitch_Click(object s, RoutedEventArgs e) { _mode.BackNow = BackSwitch.IsChecked == true; if (_mode.SetupName.Length == 0) _mode.BackByItself = _mode.BackNow; _mode.Save(); }

        /// <summary>Asked again at the last moment, because the newest look can be a minute old while TMN is minimized.</summary>
        private bool RunsNow(ClosedProgram c)
        {
            if (c.Runs(_modeSnap)) return true; if (c.Path == null) return false;
            int mine = System.Diagnostics.Process.GetCurrentProcess().SessionId; bool any = false;
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(c.Path))) using (p) any |= p.SessionId == mine;
            return any;
        }

        /// <param name="alone">nobody pressed anything, so Windows must not suddenly ask for admin rights</param>
        /// <param name="open">false: only the services come back, the programs stay closed</param>
        private async void BringBack(bool alone, bool open = true)
        {
            if (_optimizing || !_mode.On) return;
            if (!open && _mode.Over) { _mode.End(); _choices.Clear(); LoadOptimize(); return; }   // it stays as it is
            _optimizing = true; _offer = false; ShowOptimize(); int opened = 0;
            try
            {
                // What is still being asked to close is left alone from here on. What is already being ended is written down first.
                foreach (var l in _leaving.Values.ToList()) if (l.Row.State == EndState.Closing) { l.Row.State = EndState.None; l.Row.Note = ""; l.Row.Scope = null; _leaving.Remove(l.Row.Key); }
                for (int i = 0; i < 50 && _leaving.Values.Any(l => l.Row.State == EndState.Ending); i++) await Task.Delay(200);
                NoteGone(); _leaving.Clear(); _stayed.Clear();
                if (_mode.Stopped.Count > 0 && !(alone && !Elevated.IsAdmin))
                {
                    int done = await SetServices(_mode.Stopped.Select(x => x.Key).ToList(), true);
                    if (done > 0) for (int i = Math.Min(_mode.Stopped.Count, 31) - 1; i >= 0; i--) if ((done >> i & 1) == 1) _mode.Stopped.RemoveAt(i);
                }
                if (!open) _mode.Closed.Clear();
                foreach (var c in _mode.Closed.ToList())
                {
                    if (!RunsNow(c)) { if (!OpenAgain(c)) continue; opened++; await Task.Delay(400); }   // not all at the same moment
                    _mode.Closed.Remove(c); _mode.Save();
                }
            }
            catch (Exception ex) { Log.Write(ex); }
            _optimizing = false; int left = _mode.Stopped.Count, failed = _mode.Closed.Count;
            string text = opened > 0 ? L.F("Opening {0} again.", L.N(opened, "program", "programs")) : left + failed == 0 ? open ? L.T("Everything is back.") : L.T("They stay closed.") : "";
            if (failed > 0) text += " " + L.F("TMN couldn\u2019t open {0}.", Fmt.Join(_mode.Closed.Select(c => c.Name).ToList()));
            if (left > 0) text += " " + L.F("{0} still stopped.", L.N(left, "service is", "services are"));
            if (left + failed > 0) { _mode.Over = true; _mode.Save(); } else { _mode.End(); _choices.Clear(); }
            ShowToast(text.Trim(), left > 0 ? L.T("Start now") : null, () => BringBack(false));
            if (!_mode.On && PageOptimize.Visibility == Visibility.Visible) LoadOptimize(); else ShowOptimize();
            _wake.Set();
        }

        /// <summary>With every sample, also while nobody looks: have the programs this is all for closed?</summary>
        private void WatchMode(Snapshot snap)
        {
            _modeSnap = snap;
            if (!_mode.On || _optimizing) return;
            NoteGone(); if (_mode.Over || EndIfEmpty()) return; JudgeGain(snap);
            if (_offer && !_asleep) { _offer = false; Offer(); }
            if (Needed(snap)) { _neededSeen = true; _neededTold = _offer = false; _neededGone = DateTime.MinValue; return; }
            if (!_neededSeen || _neededTold) return;
            var now = DateTime.UtcNow; if (_neededGone == DateTime.MinValue) { _neededGone = now; return; }
            if ((now - _neededGone).TotalSeconds < 15) return;   // some close for a moment to open again as something else
            _neededTold = true;
            if (_mode.BackNow && !_mode.Restarted) { BringBack(true); return; }
            if (_gone) { _offer = true; return; }
            if (_asleep) { _offer = true; Tell(OfferText, L.T("TMN can open again what it closed. Click here."), BalloonOptimize); } else Offer();
        }
        private const string BalloonOptimize = "*optimize";
        private string OfferText { get { return _mode.Restarted ? L.T("TMN closed programs before the restart") : L.F(_mode.For.Count == 1 ? "{0} has closed" : "{0} have closed", _mode.Names); } }
        private void Offer() { ShowToast(OfferText + ". TMN can open again what it closed.", L.T("Bring everything back"), () => BringBack(false)); }

        /// <summary>A launcher that starts a game and leaves is still needed: as the game. So whatever the chosen programs start counts too.</summary>
        private bool Needed(Snapshot snap)
        {
            foreach (var f in _mode.For) _family.Add(f.Key);
            bool more = true;
            while (more)
            {
                more = false;
                foreach (var g in snap.Programs)
                {
                    if (!_family.Contains(g.Key))
                    {
                        long t; if (g.IsShell || g.IsSelf || g.Section == Section.Windows || _mode.Closed.Exists(c => c.Key == g.Key) || !g.Procs.Exists(p => _familyPids.TryGetValue(p.ParentPid, out t) && t <= p.CreateTime)) continue;
                        _family.Add(g.Key);
                    }
                    foreach (var p in g.Procs) if (!_familyPids.ContainsKey(p.Pid) || _familyPids[p.Pid] != p.CreateTime) { _familyPids[p.Pid] = p.CreateTime; more = true; }
                }
            }
            return snap.Programs.Exists(g => _mode.For.Exists(f => f.Key == g.Key) || g.Section == Section.Apps && _family.Contains(g.Key));
        }

        /// <summary>New programs join the choices at the end, and closed ones lose their mark. Nothing changes its place.</summary>
        private void UpdateOptimize()
        {
            if (PageOptimize.Visibility != Visibility.Visible) return;
            if (_mode.On) { ShowAway(); return; }
            if (_choices.Count == 0 && _planning == 0) { LoadOptimize(); return; }
            bool changed = false;
            foreach (var c in _choices.ToList()) { ProgramRow r; if (_rows.TryGetValue(c.Key, out r) && r.State != EndState.Ended && r.State != EndState.Closed) continue; if (c.On) changed = true; if (!OptPills.IsMouseOver) _choices.Remove(c); else c.On = false; }
            foreach (var r in _rows.Values) if (MayNeed(r) && r.Program.Section == Section.Apps && !_choices.Any(c => c.Key == r.Key)) { AddChoice(r, false); changed = true; }
            if (changed && Chosen.Count == 0) PlanRoom(); else if (changed) ShowOptimize();
            if (!_optimizing && Chosen.Count > 0 && (DateTime.UtcNow - _planned).TotalSeconds > 5 && !PageOptimize.IsMouseOver && !PageOptimize.IsKeyboardFocusWithin) PlanRoom(true);
        }
    }
}
