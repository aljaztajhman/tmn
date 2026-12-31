using System;
using System.Collections.Generic;

namespace Tmn
{
    /// <summary>One program that takes a noticeable share of the PC, in numbers measured over the last several seconds.</summary>
    public sealed class Burden
    {
        public string Key, Name;
        public double Cpu, Gpu, DiskRate;   // percent, percent, bytes per second. 0 when not worth mentioning
        public long Memory;                 // bytes, 0 when not worth mentioning
        public double Score;
        public TimeSpan Busy;               // how long it has kept the processor busy without a break
        public bool Hung;
    }

    /// <summary>
    /// Answers one question in words: what is slowing this PC down? Works on averages, so a spike of a second is not a verdict,
    /// and it names nobody for more than was measured.
    /// </summary>
    public sealed class LoadWatch
    {
        private sealed class Avg { public double Cpu, Gpu, Io; public long Memory; public string Name; public bool Hung, Self; public DateTime BusySince; public int Seen; }
        private readonly Dictionary<string, Avg> _all = new Dictionary<string, Avg>();
        private DateTime _last, _start;
        private double _cpu, _mem, _disk, _gpu, _diskBytes, _memTotal, _commit;
        private int _samples;
        private int _sCpu, _sMem, _sRam, _sCommit, _sDisk, _sGpu;   // 0 fine, 1 busy, 2 full

        public bool Ready { get { return _samples > 1 && (_last - _start).TotalSeconds >= 4; } }
        /// <summary>Seconds without a sample after which the old averages are forgotten.</summary>
        public double MostGap = 20;
        /// <summary>For the list of slowdowns. Memory that is only promised doesn't slow a PC down, and nobody in that list would explain it.</summary>
        public bool Strains(Strain k) { return Ready && (k == Strain.Cpu ? _sCpu : k == Strain.Memory ? _sRam : k == Strain.Disk ? _sDisk : k == Strain.Gpu ? _sGpu : 0) > 0; }
        /// <summary>Nothing is short and nothing is stuck. If the PC feels slow all the same, the cause is something else.</summary>
        public bool Calm { get { if (!Ready || Strained) return false; foreach (var v in _all.Values) if (v.Hung) return false; return true; } }
        public bool Strained { get { return _sCpu + _sMem + _sDisk + _sGpu > 0; } }

        /// <summary>Busy with more than graphics. A graphics card at its limit is how games and video are meant to run.</summary>
        public bool Short { get { return _sCpu + _sMem + _sDisk > 0; } }
        /// <summary>What is still short, in a sentence. Empty when nothing is.</summary>
        public string Still { get { return _sMem > 0 ? L.T("Memory is still almost full.") : _sCpu > 0 ? L.T("The processor is still busy.") : _sDisk > 0 ? L.T("The disk is still busy.") : _sGpu > 0 ? L.T("The graphics card is still busy.") : ""; } }

        /// <summary>After a pause old averages say nothing about now.</summary>
        public void Reset() { _all.Clear(); _samples = 0; _sCpu = _sMem = _sRam = _sCommit = _sDisk = _sGpu = 0; }

        public void Add(SystemStats s, List<Program> programs, DateTime now)
        {
            if (_samples > 0 && ((now - _last).TotalSeconds > MostGap || now < _last)) Reset();
            if (_samples == 0) _start = now;
            // The first sample of a run has nothing to compare with: its rates are always zero and would only dilute the average.
            double a = _samples <= 1 ? 1 : 1 - Math.Exp(-Math.Max(.1, (now - _last).TotalSeconds) / 8);
            _last = now; _samples++;
            _memTotal = s.MemTotal;
            _cpu += (s.Cpu - _cpu) * a; _disk += (s.DiskActive - _disk) * a; _gpu += (s.Gpu - _gpu) * a; _diskBytes += (s.DiskBytes - _diskBytes) * a;
            _mem = s.MemTotal == 0 ? 0 : 100.0 * s.MemUsed / s.MemTotal; _commit = s.CommitLimit == 0 ? 0 : 100.0 * s.CommitUsed / s.CommitLimit;

            var there = new HashSet<string>();
            foreach (var p in programs)
            {
                there.Add(p.Key);
                Avg v; if (!_all.TryGetValue(p.Key, out v)) _all[p.Key] = v = new Avg();
                double b = v.Seen <= 1 ? 1 : a; v.Seen++;
                v.Cpu += (p.Cpu - v.Cpu) * b; v.Gpu += (p.Gpu - v.Gpu) * b; v.Io += (p.IoRate - v.Io) * b;
                v.Memory = p.Memory; v.Name = p.Name; v.Hung = p.Hung; v.Self = p.IsSelf;
                if (v.Cpu < 10) v.BusySince = DateTime.MinValue; else if (v.BusySince == DateTime.MinValue) v.BusySince = now;
            }
            var gone = new List<string>(); foreach (var k in _all.Keys) if (!there.Contains(k)) gone.Add(k);
            foreach (var k in gone) _all.Remove(k);

            _sCpu = Level(_sCpu, _cpu, 75, 92); _sDisk = Level(_sDisk, _disk, 75, 95); _sGpu = Level(_sGpu, _gpu, 85, 97);
            _sRam = Level(_sRam, _mem, 86, 94); _sCommit = Level(_sCommit, _commit, 90, 96); _sMem = Math.Max(_sRam, _sCommit);
        }

        /// <summary>Goes up at the limit and down a little below it, so the words don't flicker.</summary>
        private static int Level(int was, double v, double busy, double full)
        {
            if (v >= full || (was == 2 && v >= full - 4)) return 2;
            return v >= busy || (was >= 1 && v >= busy - 6) ? 1 : 0;
        }

        public List<Burden> Top(int most)
        {
            var res = new List<Burden>();
            foreach (var kv in _all)
            {
                var v = kv.Value;
                if (v.Self && (_last - _start).TotalSeconds < 15) continue;   // opening TMN costs something, but it isn't why you opened it
                var b = new Burden { Key = kv.Key, Name = v.Name, Hung = v.Hung };
                if (v.Cpu >= 2) b.Cpu = v.Cpu;
                if (v.Gpu >= 5) b.Gpu = v.Gpu;
                if (_memTotal > 0 && (v.Memory >= _memTotal * .03 || v.Memory >= 1L << 30)) b.Memory = v.Memory;
                // What a program reads can come from memory. Nobody is named for more than the disk really did.
                if (v.Io >= 5e6 && _disk >= 5 && v.Io <= _diskBytes * 1.3) b.DiskRate = v.Io;
                b.Score = b.Cpu / 100 * Weight(_sCpu, _cpu) + b.Gpu / 100 * Weight(_sGpu, _gpu)
                        + (_memTotal > 0 ? b.Memory / _memTotal * Weight(_sMem, _mem) : 0)
                        + (_diskBytes > 0 ? Math.Min(1, b.DiskRate / _diskBytes) * _disk / 100 * Weight(_sDisk, _disk) : 0) + (b.Hung ? 10 : 0);
                if (b.Score <= 0) continue;
                if (v.BusySince != DateTime.MinValue) b.Busy = _last - v.BusySince;
                res.Add(b);
            }
            res.Sort((x, y) => { int c = y.Score.CompareTo(x.Score); return c != 0 ? c : string.CompareOrdinal(x.Key, y.Key); });
            if (res.Count > most) res.RemoveRange(most, res.Count - most);
            return res;
        }
        /// <summary>The one program that can honestly be called the cause: it takes most of what is short, or it is stuck. Null when
        /// several share the blame. A busy graphics card is how games are meant to run, so nobody is blamed for that alone.</summary>
        public Burden Cause(out Strain of, out double share)
        {
            of = Strain.Cpu; share = 0; if (!Ready) return null;
            var all = Top(int.MaxValue);
            foreach (var b in all) if (b.Hung) return b;
            if (!Strained) return null;
            Burden best = null;
            foreach (var b in all)
            {
                double c = _sCpu > 0 && b.Cpu >= Math.Max(25, _cpu * .4) ? b.Cpu / 100 : 0;
                double m = _sMem > 0 && _memTotal > 0 && b.Memory >= _memTotal * .25 ? b.Memory / _memTotal : 0;
                double d = _sDisk > 0 && _diskBytes > 0 && b.DiskRate >= _diskBytes * .5 ? Math.Min(1, b.DiskRate / _diskBytes) * _disk / 100 : 0;
                double most = Math.Max(c, Math.Max(m, d)); if (most <= share) continue;
                best = b; share = most; of = most == c ? Strain.Cpu : most == m ? Strain.Memory : Strain.Disk;
            }
            return best;
        }
        /// <summary>How full the thing is that is short, 0 to 1.</summary>
        public double Used(Strain k) { return (k == Strain.Memory ? _mem : k == Strain.Disk ? _disk : k == Strain.Gpu ? _gpu : _cpu) / 100; }

        /// <summary>A share of something that is running out matters more than the same share of something there is plenty of.</summary>
        private static double Weight(int level, double used) { return level == 2 ? 4 : level == 1 ? 2 : .4 + used / 200; }

        public string Headline
        {
            get
            {
                if (!Ready) return L.T("Taking a look\u2026");
                var busy = new List<string>();
                if (_sCpu > 0) busy.Add(L.T("processor")); if (_sDisk > 0) busy.Add(L.T("disk")); if (_sGpu > 0) busy.Add(L.T("graphics card"));
                bool one = busy.Count == 1; string all = Fmt.Join(busy);
                if (_sMem > 0) return busy.Count == 0 ? L.T("Memory is almost full") : L.F(one ? "Memory is almost full, and the {0} is very busy" : "Memory is almost full, and the {0} are very busy", all);
                if (busy.Count > 0) return L.F(one ? "The {0} is very busy" : "The {0} are very busy", all);
                string stuck = null; int n = 0;
                foreach (var v in _all.Values) if (v.Hung) { n++; stuck = v.Name; }
                return n == 1 ? L.F("{0} is not responding", stuck) : n > 1 ? L.F("{0} not responding", L.N(n, "program is", "programs are")) : L.T("Nothing is slowing this PC down");
            }
        }

        public string Meaning
        {
            get
            {
                if (!Ready) return L.T("This takes a few seconds.");
                if (_sMem > 0) return L.T("Windows now moves data to the disk to make room, and that slows everything down.");
                if (_sCpu > 0) return L.T("Programs have to wait for their turn.");
                if (_sDisk > 0) return L.T("Opening programs and files takes longer.");
                if (_sGpu > 0) return L.T("That is normal in games and video. Otherwise, see what is using it.");
                foreach (var v in _all.Values) if (v.Hung) return L.T("The rest of the PC can keep up.");
                return L.T("The processor, memory and disk can all keep up.");
            }
        }
    }
}
