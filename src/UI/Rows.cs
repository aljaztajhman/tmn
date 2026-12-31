using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Media;

namespace Tmn
{
    public abstract class Notifier : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Raise(string p) { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(p)); }
        protected bool Set<T>(ref T field, T value, string p)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value; Raise(p); return true;
        }
    }

    public enum EndState { None, Confirming, Closing, Ending, Ended, Closed, NeedsAdmin }

    public abstract class Row : Notifier
    {
        /// <summary>What a screen reader adds after the name when someone moves to the row.</summary>
        public virtual string Spoken { get { return ""; } }
        /// <summary>Not something to point at or select: the headings and the details.</summary>
        public virtual bool Quiet { get { return false; } }
        public bool CanFocus { get { return !(this is DetailRow); } }
    }

    /// <summary>The details under the opened program.</summary>
    public sealed class DetailRow : Row
    {
        public string Name { get { return L.T("Details"); } }
        public override bool Quiet { get { return true; } }
    }

    public sealed class SectionRow : Row
    {
        public Section Section;
        public string Title { get; set; }
        public override bool Quiet { get { return true; } }
        public string Name { get { return Title; } }
        public override string Spoken { get { return L.F(ShownOpen ? "{0}, expanded" : "{0}, collapsed", _count); } }
        private string _count; public string Count { get { return _count; } set { if (Set(ref _count, value, "Count")) Raise("Spoken"); } }
        private bool _open; public bool Open { get { return _open; } set { if (Set(ref _open, value, "Open")) { Raise("ShownOpen"); Raise("Spoken"); } } }
        /// <summary>A search opens every section without forgetting which ones were closed.</summary>
        private bool _forced; public bool Forced { set { if (_forced != value) { _forced = value; Raise("ShownOpen"); Raise("Spoken"); } } }
        public bool ShownOpen { get { return _open || _forced; } }
    }

    /// <summary>Numbers and the End button, shared by a program and by a single process inside it.</summary>
    public abstract class LiveRow : Row
    {
        private string _name = "", _cpu = "0%", _mem = "", _gpu = "0%", _io = "0", _note = "";
        private EndState _state; private Safety _safety;
        public string Name { get { return _name; } set { if (Set(ref _name, value, "Name")) Raise("EndHelp"); } }
        public string CpuText { get { return _cpu; } set { Set(ref _cpu, value, "CpuText"); } }
        public string MemText { get { return _mem; } set { Set(ref _mem, value, "MemText"); } }
        public string GpuText { get { return _gpu; } set { Set(ref _gpu, value, "GpuText"); } }
        public string IoText { get { return _io; } set { Set(ref _io, value, "IoText"); } }
        private string _net = ""; public string NetText { get { return _net; } set { Set(ref _net, value, "NetText"); } }
        /// <summary>What the whole list measures right now, and how much of it there is.</summary>
        public static string Measure = "Cpu"; public static double FullIo = 50e6, FullNet = 5e6;
        private double _c, _m, _g, _i, _n;
        private string _one = ""; public string OneText { get { return _one; } set { Set(ref _one, value, "OneText"); } }
        private double _share; public double Share { get { return _share; } set { Set(ref _share, value, "Share"); } }
        public void Remeasure()
        {
            switch (Measure)
            {
                case "Memory": OneText = _mem; Share = Part(_m, TotalMemory); break;
                case "Gpu": OneText = _gpu; Share = Part(_g, 100); break;
                case "Io": OneText = _io; Share = Part(_i, FullIo); break;
                case "Net": OneText = _net; Share = Part(_n, FullNet); break;
                default: OneText = _cpu; Share = Part(_c, 100); break;
            }
        }
        /// <summary>In steps of a quarter percent: smaller ones nobody sees, and each one is a redraw.</summary>
        private static double Part(double v, double full) { return full <= 0 || v <= 0 ? 0 : Math.Round(Math.Min(1, v / full) * 400) / 400; }
        private string _match = ""; public string Match { get { return _match; } set { if (Set(ref _match, value, "Match")) Raise("HasMatch"); } }
        public bool HasMatch { get { return _match.Length > 0; } }
        public bool HasNote { get { return _note.Length > 0; } }
        public string Note { get { return _note; } set { if (Set(ref _note, value, "Note")) { Raise("HasNote"); Raise("Spoken"); } } }
        public Safety Safety { get { return _safety; } set { if (Set(ref _safety, value, "Safety")) EndChanged(); } }
        public EndState State { get { return _state; } set { if (value != EndState.Closing) _asking = false; if (Set(ref _state, value, "State")) EndChanged(); } }
        /// <summary>It was asked to close and may be waiting for its user to save. Pressing again must not end it now.</summary>
        private bool _asking; public bool Asking { get { return _asking; } set { if (_asking == value) return; _asking = value; EndChanged(); } }
        public DateTime EndedAt, AskedAt, PressedAt, SeenAt;
        public List<Proc> Scope;           // when set, ending is about these processes only, not what joined the row since
        public List<Proc> EndedScope;      // which processes the last ending was about; null means all there were
        public bool IsComeback(Proc p) { return EndedScope == null ? p.Started > EndedAt : !EndedScope.Exists(e => e.Pid == p.Pid && e.CreateTime == p.CreateTime); }
        public DateTime EndDone;           // samples older than this still show what was just ended
        public bool Restarting;            // the question on the button is about restarting, not ending
        private string _why; public string Why { get { return _why; } set { if (Set(ref _why, value, "Why")) Raise("EndTip"); } }

        protected void EndChanged() { Raise("Boxed"); Raise("EndText"); Raise("CanEnd"); Raise("Dim"); Raise("ShowLock"); Raise("ShowEnd"); Raise("EndHelp"); Raise("EndTip"); Raise("Spoken"); Raise("CanSlow"); }
        /// <summary>The button shows its edge without being pointed at: there is a reason to look at it.</summary>
        public virtual bool Boxed { get { return _state == EndState.Closing || _state == EndState.NeedsAdmin; } }
        protected virtual string Extra { get { return ""; } }
        public override string Spoken
        {
            get
            {
                string state = _state == EndState.None ? "" : _state == EndState.Closing ? "" : EndText + ", ";
                return (_note.Length > 0 ? _note + ", " : "") + state + L.F("{0} memory, {1} processor", _mem, _cpu) + Extra + (ShowLock ? ", " + L.T("part of Windows, can't be ended") : "");
            }
        }
        public virtual bool Unsaved { get { return false; } }
        public virtual int Separate { get { return 1; } }
        protected virtual string Verb { get { return L.T("End"); } }
        /// <summary>Is started again instead of ended.</summary>
        protected virtual bool Verbless { get { return false; } }
        public string EndText
        {
            get
            {
                switch (_state)
                {
                    case EndState.Confirming: return Unsaved ? L.T("Leave it open") : Separate > 1 && !Restarting ? L.F("End all {0}?", Separate) : L.T(Restarting || Verbless ? "Restart anyway?" : "End anyway?");
                    case EndState.Closing: return L.T(_asking ? "Show window" : "End now");
                    case EndState.Ending: return L.T("Ending");
                    case EndState.Ended: return L.T("Ended");
                    case EndState.Closed: return L.T("Closed");
                    case EndState.NeedsAdmin: return L.T("End as admin");
                    default: return Verb;
                }
            }
        }
        public bool CanEnd { get { return _safety != Safety.Locked && (_state == EndState.None || _state == EndState.Confirming || _state == EndState.Closing || _state == EndState.NeedsAdmin); } }
        public bool ShowLock { get { return _safety == Safety.Locked; } }
        public bool ShowEnd { get { return _safety != Safety.Locked; } }
        public double Dim { get { return _state == EndState.Ended || _state == EndState.Closed ? .55 : 1; } }
        public string EndHelp { get { return EndText + ": " + Name.Replace("_", "__"); } }   // a single underscore would mark a shortcut key and go unsaid by screen readers
        public string EndTip { get { return _state == EndState.NeedsAdmin ? L.T("Only an admin may end this. Windows will ask you first.") : _why; } }

        protected void Numbers(double cpu, double mem, double gpu, double io, double net)
        {
            _c = cpu; _m = mem; _g = gpu; _i = io; _n = net; NetText = net < 0 ? "" : Fmt.Rate(net);
            CpuText = Fmt.Pct(cpu); MemText = Fmt.Bytes(mem); GpuText = Fmt.Pct(gpu); IoText = Fmt.Rate(io);
            Raise("Spoken");
            Remeasure();
        }
        public static double TotalMemory = 16e9;
    }

    public sealed class ProcRow : LiveRow
    {
        public Proc Proc; public ProgramRow Owner; public bool Seen;
        private string _pid; public string PidText { get { return _pid; } set { Set(ref _pid, value, "PidText"); } }
        protected override string Extra { get { return ", " + L.F("process {0}", Proc.Pid); } }
        public void Update(Proc p)
        {
            Proc = p; Name = p.Label; PidText = p.Name + ", " + p.Pid;
            Numbers(p.Cpu, p.PrivateBytes, p.Gpu, p.IoRate, p.NetRate);
            string why; Safety = Grouper.SafetyOf(p, out why); Why = why;
            Note = p.Frozen ? L.T("Frozen") : "";
        }
    }

    public sealed class ProgramRow : LiveRow
    {
        public readonly string Key;
        public Program Program;
        public Proc Starter;               // what "Open again" opens. While a program ends, only its helpers may be left, and they are not it
        public Section Section;            // where it is shown; follows Program.Section only when the list is let go
        public readonly List<ProcRow> Children = new List<ProcRow>();
        public readonly History CpuHistory = new History(60, Fmt.Pct), MemHistory = new History(60, v => Fmt.Bytes(v));
        public double AvgCpu, AvgGpu, AvgIo, AvgNet;
        private ImageSource _icon; private bool _open; private string _count = "";
        private bool _iconAsked; private int _samples;
        private bool _blamed; public bool Blamed { get { return _blamed; } set { if (Set(ref _blamed, value, "Blamed")) Raise("Boxed"); } }
        public override bool Boxed { get { return _blamed || base.Boxed; } }
        public string OpenHelp { get { return L.T(_open ? "Hide details" : "Show details"); } }
        public string FullName { get { return Name; } }   // the one the answer on top is about
        private string _words = ""; public string Words { get { return _words; } set { if (Set(ref _words, value, "Words")) Raise("HasWords"); } }
        public bool HasWords { get { return _words.Length > 0; } }
        private string _known, _knownFor;
        public bool Relaunched;            // we opened it again, so its return is no surprise

        public ProgramRow(Program p) { Key = p.Key; Section = p.Section; }
        public ImageSource Icon { get { return _icon; } set { Set(ref _icon, value, "Icon"); } }
        public bool Open { get { return _open; } set { if (Set(ref _open, value, "Open")) Raise("OpenHelp"); } }
        public string CountText { get { return _count; } set { if (Set(ref _count, value, "CountText")) Raise("HasMany"); } }
        protected override string Extra { get { return HasMany ? ", " + _count : ""; } }
        public bool HasMany { get { return _count.Length > 0; } }
        private bool _hung; public bool Hung { get { return _hung; } set { Set(ref _hung, value, "Hung"); } }
        public override bool Unsaved { get { return Program != null && Program.UnsavedTitle != null; } }
        protected override string Verb { get { return L.T(Verbless ? "Restart" : "End"); } }
        protected override bool Verbless { get { return Program != null && Program.IsShell; } }
        public bool NeedsConfirm { get { return Safety == Safety.Confirm || Separate > 1; } }
        public override int Separate { get { return Program == null ? 1 : Program.Separate; } }

        private bool _slowed; public bool Slowed { get { return _slowed; } set { if (Set(ref _slowed, value, "Slowed")) { Raise("SlowText"); Raise("SlowHelp"); } } }
        public bool CanSlow { get { return Program != null && Slower.MaySlow(Program) && (State == EndState.None || State == EndState.NeedsAdmin || State == EndState.Confirming); } }
        public string SlowText { get { return _slowed ? L.T("Full speed") : L.T("Slow down"); } }
        public string SlowHelp { get { return SlowText + ": " + Name.Replace("_", "__"); } }

        public void Update(Program p)
        {
            bool first = Program == null;
            Program = p;
            if (Starter == null || State == EndState.None || State == EndState.Confirming) Starter = p.Main;
            Name = p.Name; Safety = p.Safety; Why = p.SafetyReason;
            Numbers(p.Cpu, p.Memory, p.Gpu, p.IoRate, p.NetRate);
            CountText = p.Procs.Count > 1 ? L.F("{0} processes", p.Procs.Count) : "";
            Hung = p.Hung;
            Note = State == EndState.Closing ? Note : p.Hung ? L.T("Not responding") : p.Asleep ? L.T("Asleep") : p.Frozen && p.Section != Section.Windows ? L.T("Frozen") : _slowed ? L.T("Slowed down") : "";
            Raise("CanSlow"); Raise("SlowHelp");
            if (_knownFor != p.Main.Name) { _knownFor = p.Main.Name; _known = Explain.For(p.Main); }
            Words = State == EndState.Closing && Asking ? L.T("Asked to close. It may be waiting for you to save") : State == EndState.Confirming && Why != null ? Why : Plain.Words(p, _known);
            // What sorting uses: an average over the last several seconds, not this instant's spike.
            // The very first sample has nothing to compare with and always says zero, so it doesn't count.
            double a = Math.Max(.2, 1.0 / Math.Max(1, _samples++));
            AvgCpu += (p.Cpu - AvgCpu) * a; AvgGpu += (p.Gpu - AvgGpu) * a; AvgIo += (p.IoRate - AvgIo) * a; AvgNet += (Math.Max(0, p.NetRate) - AvgNet) * a;
            CpuHistory.Add(p.Cpu); MemHistory.Add(p.Memory);
            if (first) EndChanged();
            if (!_iconAsked) { _iconAsked = true; AskIcon(); }
        }
        public void AskIcon() { if (Program != null) Shell.Icon(Program.AppId, Program.Path, i => Icon = i); }

        /// <summary>Same promise as the main list: while held, closed processes keep their place and new ones wait.</summary>
        public void UpdateChildren(bool hold)
        {
            foreach (var c in Children) c.Seen = false;
            foreach (var p in Program.Procs)
            {
                var c = Children.Find(x => x.Proc.Pid == p.Pid && x.Proc.CreateTime == p.CreateTime);
                if (c == null)
                {
                    if (hold && Children.Count > 0) continue;
                    c = new ProcRow { Owner = this };
                    Children.Add(c);
                }
                c.Seen = true; c.Update(p);
            }
            if (!hold) Children.RemoveAll(c => !c.Seen);
            // an ended process that is still in an older sample stays marked as ended
            else foreach (var c in Children) if (!c.Seen && c.State != EndState.Ended) c.State = EndState.Closed;
        }
    }

    /// <summary>One of the gauges along the top: a number and its last minute. Who is behind it is said under the graphs of the Performance page.</summary>
    public sealed class Readout : Notifier
    {
        public string Label { get; set; }
        public History History { get; set; }
        public double Max { get; set; }
        public ProgramRow Culprit;
        private string _value = "", _detail; private bool _hot;
        public string Value { get { return _value; } set { Set(ref _value, value, "Value"); } }
        public string Detail { get { return _detail; } set { Set(ref _detail, value, "Detail"); } }
        private bool _chosen; public bool Chosen { get { return _chosen; } set { Set(ref _chosen, value, "Chosen"); } }
        public string Key { get; set; }
        private string _short = ""; public string Short { get { return _short; } set { if (Set(ref _short, value, "Short")) Raise("Said"); } }
        public string Said { get { return Label + ", " + _short; } }
        private string _story = ""; public string Story { get { return _story; } set { Set(ref _story, value, "Story"); } }
        public bool Ready { get { return History.Count >= 8; } }
        public void Tick() { if (History.Count == 8) Raise("Ready"); }
        public bool Hot { get { return _hot; } set { Set(ref _hot, value, "Hot"); } }
    }

    public sealed class RecentEnd { public ProgramRow Row; public string Name { get; set; } public string When { get; set; } public ImageSource Icon { get; set; } }

    /// <summary>One way a program starts by itself.</summary>
    public sealed class StartupWay : Notifier
    {
        public StartupItem Item;
        public string Name { get { return Item.Name; } }
        public string How { get { return Item.How + (Item.Missing ? ". Its file is gone, so nothing opens" : ""); } }
        public string Tip { get { return Item.Command; } }
        public bool Enabled { get { return Item.Enabled; } }
        public void Refresh() { Raise("Enabled"); }
    }

    /// <summary>A program that starts by itself, in one way or in several.</summary>
    public sealed class StartupRow : Notifier
    {
        public readonly StartupGroup Group; private readonly SignInCost _cost; private readonly bool _measured;
        public List<StartupWay> Items { get; private set; }
        public StartupRow(StartupGroup g, SignInRecord rec)
        {
            Group = g; Items = g.Items.Select(i => new StartupWay { Item = i }).ToList();
            _measured = rec != null; if (rec != null) rec.Items.TryGetValue(g.Key, out _cost);
        }
        public string Key { get { return Group.Key; } }
        public Zone Zone { get { return Group.Zone; } }
        public string Name { get { return Group.Name; } }
        public bool HasMany { get { return Items.Count > 1; } }
        public string How
        {
            get
            {
                if (!HasMany) return Items[0].How;
                int off = Items.Count(i => !i.Enabled);
                return L.F("Starts in {0} ways", Items.Count) + (off > 0 && off < Items.Count ? ", " + L.F("{0} switched off", off) : "");
            }
        }
        public string Tip { get { var i = Group.Items[0]; return (i.Publisher.Length > 0 ? i.Publisher + "\n" : "") + i.Command; } }
        public bool Enabled { get { return Group.Items.Exists(i => i.Enabled); } }
        private bool _open; public bool Open { get { return _open; } set { Set(ref _open, value, "Open"); } }
        private System.Windows.Media.ImageSource _icon; public System.Windows.Media.ImageSource Icon { get { return _icon; } set { Set(ref _icon, value, "Icon"); } }

        public double CpuSeconds { get { return _cost == null ? 0 : _cost.Cpu; } }
        public double Weight { get { return WeightOf(_cost); } }
        public static double WeightOf(SignInCost c) { return c == null ? 0 : c.Cpu + c.Bytes / 100e6; }
        public string Level { get { return _cost == null ? "" : LevelOf(_cost); } }
        public string Took { get { return _cost == null ? "" : _cost.Cpu < 60 ? _cost.Cpu.ToString("0.0") + " s" : Fmt.Span(TimeSpan.FromSeconds(_cost.Cpu)); } }
        /// <summary>The words beside the switch: what it does to the sign-in, whether it is new, how it starts, and what is worth knowing about it.</summary>
        public string Slows { get { return Big && Enabled ? Level + ". " : ""; } }
        public string Fresh { get { return IsNew ? News + ". " : ""; } }
        public string Words { get { return (Level.Length > 0 && !(Big && Enabled) ? Level + ". " : "") + How + "." + (HasAdvice ? " " + Advice : ""); } }
        private double _long; public double Long { get { return _long; } set { Set(ref _long, value, "Long"); } }
        private bool _worst; public bool Worst { get { return _worst; } set { Set(ref _worst, value, "Worst"); } }
        public bool Big { get { return _cost != null && IsBig(_cost); } }
        public static bool IsBig(SignInCost c) { return c.Cpu >= 2 || c.Bytes >= 200e6; }
        /// <summary>Our own rough scale, on what was measured. The numbers are always next to it.</summary>
        public static string LevelOf(SignInCost c) { return IsBig(c) ? L.T("Slows your sign-in") : c.Cpu >= .5 || c.Bytes >= 30e6 ? L.T("Some effect on your sign-in") : L.T("Little effect on your sign-in"); }
        public static string Seconds(double s) { return s < .05 ? L.T("almost no time") : s < 60 ? s.ToString("0.0") + " s" : Fmt.Span(TimeSpan.FromSeconds(s)); }
        public static string CostText(SignInCost c)
        {
            string when = c.After >= 60 ? ", " + L.F("started {0} after you signed in", Fmt.Span(TimeSpan.FromSeconds(c.After))) : "";
            return L.F("At sign-in: {0}, {1} read or written", c.Cpu < .05 ? L.T("almost no processor time") : L.F("{0} of processor time", Seconds(c.Cpu)), Fmt.Bytes(c.Bytes)) + when;
        }

        public long Memory { get; private set; }
        private string _now = "";
        public void Now(List<Proc> procs)
        {
            Memory = procs.Sum(p => p.PrivateBytes); double cpu = procs.Sum(p => p.Cpu);
            _now = procs.Count == 0 ? (Group.Items.Exists(i => i.Enabled && SignInRecord.Untold(i)) ? L.T("It runs inside another program, so what it uses now can\u2019t be told apart") : L.T("Not running now")) : L.F("Now: {0} of memory", Fmt.Bytes(Memory)) + (cpu >= 1 ? ", " + L.F("{0} of the processor", Fmt.Pct(cpu)) : "");
            Raise("Effect"); Raise("Help");
        }
        public string Effect
        {
            get
            {
                string cost = _cost != null ? CostText(_cost) + ". " : _measured && Enabled && !Group.Items.Exists(i => i.Enabled && SignInRecord.Untold(i)) ? L.T("Not seen at the measured sign-in.") + " " : "";
                return cost + _now + (_now.Length > 0 ? "." : "");
            }
        }
        public string Advice { get { return StartupAdvice.For(Group) ?? ""; } }
        public bool HasAdvice { get { return Advice.Length > 0; } }
        /// <summary>When TMN first saw it, if that was only days ago.</summary>
        public DateTime? Since;
        public string News { get { return Since == null ? "" : Since.Value.Date == DateTime.Today ? L.F("New, first seen today at {0}", Since.Value.ToString("t")) : L.F("New, first seen on {0} at {1}", Fmt.Day(Since.Value), Since.Value.ToString("t")); } }
        public bool IsNew { get { return Since != null; } }
        public string Help { get { return ((IsNew ? News + ". " : "") + Effect + " " + Advice).Trim(); } }
        public void Refresh() { Raise("Enabled"); Raise("How"); Raise("Slows"); Raise("Words"); Raise("Effect"); Raise("Help"); }
    }

    /// <summary>Something that started by itself but is on no list: another program opened it.</summary>
    public sealed class SeenRow
    {
        private readonly SignInCost _c;
        public SeenRow(SignInCost c) { _c = c; }
        public double Weight { get { return StartupRow.WeightOf(_c); } }
        public string Name { get { return _c.Name; } }
        public string By { get { return L.F("Started by {0}", _c.By); } }
        public string Level { get { return StartupRow.LevelOf(_c); } }
        public bool Big { get { return StartupRow.IsBig(_c); } }
        public string Effect { get { return StartupRow.CostText(_c) + "."; } }
    }
}
