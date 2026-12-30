using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Tmn
{
    public enum Strain { Cpu, Memory, Disk, Gpu, Stuck }

    /// <summary>One program's share of a slowdown: percent for the processor and graphics card, bytes for memory, bytes per second for the disk.</summary>
    public sealed class Culprit { public string Key, Name, Path, AppId; public double Value; }

    /// <summary>A program that keeps coming back. Slowing it down can help when the processor or the disk was what ran out.</summary>
    public sealed class Offender { public Culprit Who; public int Times, Of; public bool Slowable; }

    /// <summary>A stretch of time in which one part of the PC was running out, or one program was stuck, and who was behind it.</summary>
    public sealed class Slowdown
    {
        public Strain Kind;
        public DateTime From, To;          // UTC
        public double Total;               // the whole PC's average meanwhile, in the same unit as the shares
        public bool Going;                 // not over yet
        public List<Culprit> Who = new List<Culprit>();
        public TimeSpan Length { get { return To - From; } }

        /// <summary>The programs named here explain less than half of it.</summary>
        public bool Unclear { get { if (Kind == Strain.Stuck) return false; double sum = 0; foreach (var c in Who) sum += c.Value; return sum < Total / 2; } }
        internal bool SameAs(Slowdown o) { return Kind == o.Kind && From <= o.To && o.From <= To && (Kind != Strain.Stuck || Who[0].Key == o.Who[0].Key); }
    }

    /// <summary>
    /// Remembers what slowed this PC down, so the answer is still there when the slowness has passed. It is fed every sample, also while
    /// nobody is looking, and keeps the last week in one small file on this PC.
    /// </summary>
    public sealed class SlowdownLog
    {
        private const int Most = 200, Days = 7;
        private static readonly TimeSpan Least = TimeSpan.FromSeconds(8);      // shorter than this is a hiccup, not a slowdown
        private static readonly TimeSpan Calm = TimeSpan.FromSeconds(30);      // a pause shorter than this doesn't end one
        private static readonly TimeSpan LeastStuck = TimeSpan.FromSeconds(5); // Windows itself waits five seconds before it calls a program stuck

        private sealed class Share { public string Name, Path, AppId; public double Sum; }
        private sealed class Open
        {
            public DateTime From, To; public double Seconds, Total, Disk;
            public readonly Dictionary<string, Share> By = new Dictionary<string, Share>();
        }

        private readonly object _lock = new object();
        private readonly string _file;
        private readonly LoadWatch _watch = new LoadWatch { MostGap = 150 };
        private readonly Open[] _open = new Open[4];
        private readonly Dictionary<string, Open> _stuck = new Dictionary<string, Open>();
        private readonly List<Slowdown> _done = new List<Slowdown>();
        private DateTime _last = DateTime.MinValue, _start = DateTime.MinValue, _saved = DateTime.MinValue, _newest = DateTime.MinValue;

        public SlowdownLog(string file) { _file = file; if (file != null) _done.AddRange(Load(file)); }

        /// <param name="awake">Seconds the PC was awake since the sample before. Less than the clock says when it slept.</param>
        public void Add(SystemStats s, List<Program> programs, DateTime utc, double awake)
        {
            lock (_lock) AddNow(s, programs, utc, awake);
            Flush();
        }

        private void AddNow(SystemStats s, List<Program> programs, DateTime utc, double awake)
        {
            {
                bool first = _last == DateTime.MinValue;
                double passed = first ? 0 : (utc - _last).TotalSeconds;
                // It slept, or the clock was changed: what was going on ended there. A PC that is badly stuck also leaves long gaps
                // between samples, but it is awake in them, and those are the ones that matter most.
                if (first || passed < 0 || passed - awake > 10 || awake > 120)
                {
                    CloseAll(); _watch.Reset(); _last = utc; if (_start == DateTime.MinValue || passed < 0) _start = utc;
                    _watch.Add(s, programs, utc); return;
                }
                _last = utc; bool ended = false;
                _watch.Add(s, programs, utc);

                for (int k = 0; k < 4; k++)
                {
                    var o = _open[k];
                    if (_watch.Strains((Strain)k))
                    {
                        if (o == null) _open[k] = o = new Open { From = utc.AddSeconds(-passed) };
                        o.To = utc; o.Seconds += passed; o.Total += TotalOf((Strain)k, s) * passed; o.Disk += s.DiskBytes * passed;
                        foreach (var p in programs)
                        {
                            if (p.IsSelf && (utc - _start).TotalSeconds < 20) continue;   // opening TMN costs something, but it isn't why
                            Give(o, p, ValueOf((Strain)k, p) * passed);
                        }
                    }
                    else if (o != null && utc - o.To > Calm) { ended |= Close((Strain)k, o); _open[k] = null; }
                }

                var stuck = new HashSet<string>();
                foreach (var p in programs)
                {
                    if (!p.Hung || p.Frozen || p.Asleep) continue;
                    stuck.Add(p.Key);
                    Open o; if (!_stuck.TryGetValue(p.Key, out o)) { _stuck[p.Key] = o = new Open { From = utc }; Give(o, p, 0); }
                    o.To = utc;
                }
                foreach (var key in new List<string>(_stuck.Keys))
                    if (!stuck.Contains(key)) { ended |= Close(Strain.Stuck, _stuck[key]); _stuck.Remove(key); }

                // Also in the middle of one: a PC that has to be switched off by force is exactly when this list is wanted.
                // A new one after a minute, then every five: memory can stay full all day, and that is no reason to write all day.
                double old = (utc - _saved).TotalSeconds;
                if (ended || (old >= 60 && Going().Exists(d => old >= 300 || d.From > _newest))) Due(utc);
            }
        }

        private static double TotalOf(Strain k, SystemStats s) { return k == Strain.Cpu ? s.Cpu : k == Strain.Memory ? s.MemUsed : k == Strain.Disk ? s.DiskBytes : s.Gpu; }
        private static double ValueOf(Strain k, Program p) { return k == Strain.Cpu ? p.Cpu : k == Strain.Memory ? p.Memory : k == Strain.Disk ? p.IoRate : p.Gpu; }
        private static void Give(Open o, Program p, double v)
        {
            if (v <= 0 && o.By.Count > 0) return;
            Share x; if (!o.By.TryGetValue(p.Key, out x)) o.By[p.Key] = x = new Share();
            x.Name = p.Name; x.Path = p.Path; x.AppId = p.AppId; x.Sum += v;
        }

        private bool Close(Strain k, Open o)
        {
            var d = Make(k, o, false); if (d == null) return false;
            _done.Add(d); Trim(_done); return true;
        }
        private void CloseAll()
        {
            bool any = false;
            for (int k = 0; k < 4; k++) if (_open[k] != null) { any |= Close((Strain)k, _open[k]); _open[k] = null; }
            foreach (var o in _stuck.Values) any |= Close(Strain.Stuck, o);
            _stuck.Clear();
            if (any) Due(_last);
        }

        private static Slowdown Make(Strain k, Open o, bool going)
        {
            var d = new Slowdown { Kind = k, From = o.From, To = o.To, Going = going };
            if (d.Length < (k == Strain.Stuck ? LeastStuck : Least)) return null;
            if (o.Seconds > 0) d.Total = o.Total / o.Seconds;
            double disk = o.Seconds > 0 ? o.Disk / o.Seconds : 0;
            foreach (var kv in o.By)
            {
                double v = o.Seconds > 0 ? kv.Value.Sum / o.Seconds : 0;
                bool worth = k == Strain.Stuck || (k == Strain.Cpu ? v >= 3 : k == Strain.Gpu ? v >= 5 : k == Strain.Memory ? v >= d.Total * .03
                    : v >= 1e6 && v >= disk * .05 && v <= disk * 1.3);   // what a program reads can come from memory; nobody is named for more than the disk really did
                if (worth) d.Who.Add(new Culprit { Key = kv.Key, Name = kv.Value.Name, Path = kv.Value.Path, AppId = kv.Value.AppId, Value = v });
            }
            d.Who.Sort((a, b) => { int c = b.Value.CompareTo(a.Value); return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key); });
            if (d.Who.Count > 3) d.Who.RemoveRange(3, d.Who.Count - 3);
            return d;
        }

        private List<Slowdown> Going()
        {
            var res = new List<Slowdown>();
            for (int k = 0; k < 4; k++) if (_open[k] != null) { var d = Make((Strain)k, _open[k], _last - _open[k].To <= TimeSpan.Zero); if (d != null) res.Add(d); }
            foreach (var o in _stuck.Values) { var d = Make(Strain.Stuck, o, true); if (d != null) res.Add(d); }
            return res;
        }

        /// <summary>Everything known, the newest first.</summary>
        public List<Slowdown> All()
        {
            lock (_lock) { var res = new List<Slowdown>(_done); res.AddRange(Going()); Trim(res); return res; }
        }

        /// <summary>
        /// Programs that were behind at least half of the slowdowns, and three or more of them. Only the first name of each counts,
        /// and only when it had a real part in it. Graphics don't count: games and video are meant to use the card.
        /// </summary>
        public static List<Offender> Offenders(List<Slowdown> all)
        {
            var by = new Dictionary<string, Offender>(); int of = 0;
            foreach (var d in all)
            {
                if (d.Kind == Strain.Gpu) continue;
                of++; if (d.Who.Count == 0) continue;
                var c = d.Who[0]; if (d.Kind != Strain.Stuck && c.Value < d.Total * (d.Kind == Strain.Memory ? .25 : .5)) continue;
                Offender o; if (!by.TryGetValue(c.Key, out o)) by[c.Key] = o = new Offender { Who = c };
                o.Times++; if (d.Kind == Strain.Cpu || d.Kind == Strain.Disk) o.Slowable = true;
            }
            var res = new List<Offender>(); foreach (var o in by.Values) if (o.Times >= 3 && o.Times * 2 >= of) { o.Of = of; res.Add(o); }
            res.Sort((a, b) => { int c = b.Times.CompareTo(a.Times); return c != 0 ? c : string.CompareOrdinal(a.Who.Key, b.Who.Key); });
            return res;
        }

        /// <summary>What is going on right now.</summary>
        public List<Slowdown> Now() { lock (_lock) return Going(); }

        public void Clear()
        {
            lock (_disk)
            {
                lock (_lock) { _done.Clear(); _stuck.Clear(); for (int k = 0; k < 4; k++) _open[k] = null; _due = false; }
                // Not just deleted: another TMN may still hold the old list, and would write it back.
                if (_file != null) try { Disk.Write(_file, Head(DateTime.UtcNow)); } catch (IOException e) { Log.Write(e); } catch (UnauthorizedAccessException e) { Log.Write(e); }
            }
        }

        /// <summary>TMN is closing. What is going on now is kept as far as it was seen.</summary>
        public void Finish() { lock (_lock) CloseAll(); Write(); }

        private static void Trim(List<Slowdown> all)
        {
            all.Sort((a, b) => { int c = b.From.CompareTo(a.From); return c != 0 ? c : a.Kind.CompareTo(b.Kind); });
            all.RemoveAll(d => d.To < DateTime.UtcNow.AddDays(-Days));
            if (all.Count > Most) all.RemoveRange(Most, all.Count - Most);
        }

        // ------------------------------------------------------------------ the file

        private static string Head(DateTime cleared) { return "TMN slowdowns 1\r\n" + (cleared == DateTime.MinValue ? "" : "C\t" + cleared.ToString("o", CultureInfo.InvariantCulture) + "\r\n"); }
        /// <summary>When someone last emptied the list.</summary>
        private static DateTime Cleared(string file)
        {
            DateTime t; if (!File.Exists(file)) return DateTime.MinValue;
            foreach (string line in File.ReadLines(file))
                if (line.StartsWith("C\t", StringComparison.Ordinal) && DateTime.TryParse(line.Substring(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t)) return t.ToUniversalTime();
                else if (line.StartsWith("S\t", StringComparison.Ordinal)) break;
            return DateTime.MinValue;
        }

        // The disk may be what is slow, so nobody who only wants to read the list ever waits for it. Always _disk first, then _lock.
        private readonly object _disk = new object(); private bool _due; private int _writing;
        /// <summary>Writes on a thread of its own, so a slow disk doesn't hold up the next look at the PC.</summary>
        public bool Aside;
        private void Due(DateTime utc) { _saved = utc; _due = true; foreach (var d in Going()) if (d.From > _newest) _newest = d.From; }
        private void Flush()
        {
            if (!Aside) { Write(); return; }
            lock (_lock) if (!_due) return;
            if (Interlocked.CompareExchange(ref _writing, 1, 0) == 0) ThreadPool.QueueUserWorkItem(_ => { try { Write(); } finally { _writing = 0; } });
        }

        private void Write() { lock (_disk) { lock (_lock) { if (!_due) return; _due = false; } if (_file != null) Save(); } }
        private void Save()
        {
            try
            {
                var cleared = Cleared(_file); List<Slowdown> all;
                lock (_lock) { _done.RemoveAll(d => d.To <= cleared); all = new List<Slowdown>(_done); all.AddRange(Going()); }
                // Another TMN, opened with admin rights, may keep the same file. The same slowdown seen twice is still one.
                foreach (var d in Load(_file)) if (!all.Exists(d.SameAs)) all.Add(d);
                Trim(all);
                var inv = CultureInfo.InvariantCulture; var s = new StringBuilder(Head(cleared));
                foreach (var d in all)
                {
                    s.Append(string.Join("\t", "S", d.Kind.ToString(), d.From.ToString("o", inv), d.To.ToString("o", inv), d.Total.ToString("R", inv))).Append("\r\n");
                    foreach (var c in d.Who) s.Append(string.Join("\t", "P", Fmt.Line(c.Key), Fmt.Line(c.Name), c.Value.ToString("R", inv), Fmt.Line(c.Path), Fmt.Line(c.AppId))).Append("\r\n");
                }
                Disk.Write(_file, s.ToString());
            }
            catch (IOException e) { Log.Write(e); }
            catch (UnauthorizedAccessException e) { Log.Write(e); }
        }

        /// <summary>Reads what it can. A damaged line costs that line, not the list.</summary>
        internal static List<Slowdown> Load(string file)
        {
            var res = new List<Slowdown>();
            try
            {
                if (!File.Exists(file)) return res;
                var inv = CultureInfo.InvariantCulture; Slowdown d = null;
                foreach (string line in File.ReadAllLines(file))
                {
                    var f = line.Split('\t'); double v; DateTime a, b; Strain k;
                    if (f[0] == "S")
                    {
                        d = null;
                        if (f.Length < 5 || !Enum.TryParse(f[1], out k) || !Enum.IsDefined(typeof(Strain), k) || !DateTime.TryParse(f[2], inv, DateTimeStyles.RoundtripKind, out a) || !DateTime.TryParse(f[3], inv, DateTimeStyles.RoundtripKind, out b) || b < a
                            || !double.TryParse(f[4], NumberStyles.Float, inv, out v)) continue;
                        d = new Slowdown { Kind = k, From = a.ToUniversalTime(), To = b.ToUniversalTime(), Total = v }; res.Add(d);
                    }
                    else if (f[0] == "P" && d != null && f.Length >= 6 && f[1].Length > 0 && double.TryParse(f[3], NumberStyles.Float, inv, out v))
                        d.Who.Add(new Culprit { Key = f[1], Name = f[2], Value = v, Path = f[4].Length > 0 ? f[4] : null, AppId = f[5].Length > 0 ? f[5] : null });
                }
            }
            catch (IOException e) { Log.Write(e); }
            catch (UnauthorizedAccessException e) { Log.Write(e); }
            res.RemoveAll(x => x.Kind == Strain.Stuck && x.Who.Count == 0);
            Trim(res);
            return res;
        }
    }
}
