using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Tmn
{
    /// <summary>One minute of the past, for the whole PC. Percent, and bytes per second for the network.</summary>
    public sealed class PastMinute { public DateTime Utc; public byte Cpu, Mem, Gpu, Disk; public double Net; public int Programs; internal string File; internal long At; }

    /// <summary>What one program used in that minute.</summary>
    public sealed class PastUse { public string Key, Name, Path, AppId; public double Cpu, Gpu, Memory, Io, Net; }

    /// <summary>
    /// Remembers every minute of the last week: how busy the PC was and which programs were running. One small file a day, about 300 KB, on this PC only.
    /// Nothing of it stays in memory: the minute is written down, and read again when someone asks.
    /// </summary>
    public sealed class PastLog
    {
        public const int Days = 7; private const int Most = 40;
        private static readonly byte[] Head = Encoding.ASCII.GetBytes("TMNpast1");
        private sealed class Sum { public Program P; public double Cpu, Gpu, Io, Net; public long Memory; }

        private readonly string _folder; private readonly object _lock = new object(), _disk = new object();
        private readonly Dictionary<string, Sum> _by = new Dictionary<string, Sum>();
        private long _minute; private int _n, _programs; private double _cpu, _gpu, _diskSum, _net, _mem; private int _writing;
        private sealed class Ready { public long Minute; public byte[] Totals; public List<Sum> Who; }
        private readonly List<Ready> _ready = new List<Ready>(); private long _wrote;
        /// <summary>How many minutes wait in memory before the disk is used.</summary>
        public int Batch = 5;

        public PastLog(string folder) { _folder = folder; }

        public void Add(SystemStats s, List<Program> programs, DateTime utc)
        {
            bool due;
            lock (_lock)
            {
                long m = utc.Ticks / TimeSpan.TicksPerMinute;
                if (m != _minute) { Close(); _minute = m; }
                _n++; _cpu += s.Cpu; _gpu += s.Gpu; _diskSum += s.DiskActive; _net += s.NetDown + s.NetUp; _mem += s.MemTotal == 0 ? 0 : 100.0 * s.MemUsed / s.MemTotal; _programs = programs.Count;
                foreach (var p in programs)
                {
                    Sum x; if (!_by.TryGetValue(p.Key, out x)) _by[p.Key] = x = new Sum();
                    // Only what is written later is kept of a program, or a minute would hold on to every process it saw.
                    if (x.P == null || x.P.Name != p.Name || x.P.Section != p.Section) x.P = new Program { Key = p.Key, Name = p.Name, Path = p.Path, AppId = p.AppId, Section = p.Section };
                    x.Cpu += p.Cpu; x.Gpu += p.Gpu; x.Io += p.IoRate; x.Net += Math.Max(0, p.NetRate); x.Memory = Math.Max(x.Memory, p.Memory);
                }
                due = _ready.Count >= Batch && m - _wrote >= Batch;
                if (due) _wrote = m;
            }
            if (due && Interlocked.CompareExchange(ref _writing, 1, 0) == 0) ThreadPool.QueueUserWorkItem(_ => { try { Flush(); } finally { _writing = 0; } });
        }

        /// <summary>The minute is over: keep its averages, and of the programs those that matter or have a window.</summary>
        private void Close()
        {
            if (_n > 0)
            {
                double n = _n; var who = new List<Sum>();
                foreach (var x in _by.Values)
                {
                    x.Cpu /= n; x.Gpu /= n; x.Io /= n; x.Net /= n;
                    if (x.P.Section == Section.Apps || x.Cpu >= .5 || x.Gpu >= 1 || x.Memory >= 50 << 20 || x.Io >= 100e3 || x.Net >= 10e3) who.Add(x);
                }
                who.Sort((a, b) => Weight(b).CompareTo(Weight(a))); if (who.Count > Most) who.RemoveRange(Most, who.Count - Most);
                var t = new MemoryStream(); var w = new BinaryWriter(t);
                w.Write(Percent(_cpu / n)); w.Write(Percent(_mem / n)); w.Write(Percent(_gpu / n)); w.Write(Percent(_diskSum / n)); w.Write(Rate(_net / n)); w.Write((byte)Math.Min(255, _programs));
                _ready.Add(new Ready { Minute = _minute, Totals = t.ToArray(), Who = who });
                if (_ready.Count > 240) _ready.RemoveAt(0);   // the disk is full or can't be written to: never collect without end
            }
            _by.Clear(); _n = 0; _cpu = _gpu = _diskSum = _net = _mem = 0;
        }
        private static double Weight(Sum x) { return x.Cpu * 20 + x.Gpu * 10 + x.Memory / 1048576.0 / 10 + (x.Io + x.Net) / 1e5 + (x.P.Section == Section.Apps ? 50 : 0); }

        // ------------------------------------------------------------------ numbers, small
        private static byte Percent(double v) { return (byte)Math.Max(0, Math.Min(100, Math.Round(v))); }
        /// <summary>From 1 KB/s to anything, never more than 5% off, in one byte.</summary>
        internal static byte Rate(double b) { return b < 512 ? (byte)0 : (byte)Math.Min(255, Math.Max(1, Math.Round(8 * Math.Log(b / 1024 + 1, 2)))); }
        internal static double Rate(byte c) { return c == 0 ? 0 : (Math.Pow(2, c / 8.0) - 1) * 1024; }
        internal static ushort Memory(long b) { long mb = (b + (1 << 19)) >> 20; return mb < 0x8000 ? (ushort)mb : (ushort)(0x8000 | Math.Min(0x7FFF, mb / 32)); }
        internal static double Memory(ushort m) { return (m < 0x8000 ? m : (m & 0x7FFF) * 32.0) * 1048576; }

        // ------------------------------------------------------------------ the files
        private string FileOf(long minute) { return Path.Combine(_folder, "past-" + new DateTime(minute * TimeSpan.TicksPerMinute, DateTimeKind.Utc).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".dat"); }

        private string _file; private long _length, _last; private Dictionary<string, ushort> _names;
        public void Flush()
        {
            lock (_disk)
            {
                List<Ready> all; lock (_lock) { all = new List<Ready>(_ready); }
                if (all.Count == 0) return;
                try
                {
                    Directory.CreateDirectory(_folder);
                    for (int i = 0; i < all.Count; )
                    {
                        string file = FileOf(all[i].Minute);
                        using (var f = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
                        {
                            // Written by another TMN since, or cut off by a power cut: read again what is there and go on after the last whole piece.
                            if (file != _file || f.Length != _length) { _names = new Dictionary<string, ushort>(); _last = 0; _length = Scan(f, file, (id, u) => _names[u.Key] = id, m => _last = m.Utc.Ticks / TimeSpan.TicksPerMinute); _file = file; f.SetLength(_length); }
                            var o = new MemoryStream(); var w = new BinaryWriter(o, Encoding.UTF8);
                            if (_length == 0) w.Write(Head);
                            for (; i < all.Count && FileOf(all[i].Minute) == file; i++) if (all[i].Minute > _last) { Put(w, all[i]); _last = all[i].Minute; }
                            f.Position = _length; f.Write(o.GetBuffer(), 0, (int)o.Length); _length = f.Length;
                        }
                    }
                    lock (_lock) _ready.RemoveAll(all.Contains);
                    Tidy();
                }
                catch (IOException e) { _file = null; Log.Write(e); }
                catch (UnauthorizedAccessException e) { _file = null; Log.Write(e); }
            }
        }

        private static void Piece(BinaryWriter w, char kind, Action<BinaryWriter> body)
        {
            var m = new MemoryStream(); body(new BinaryWriter(m, Encoding.UTF8)); if (m.Length > ushort.MaxValue) return;
            w.Write((byte)kind); w.Write((ushort)m.Length); w.Write(m.GetBuffer(), 0, (int)m.Length); w.Write((byte)'.');
        }
        private void Put(BinaryWriter w, Ready r)
        {
            var who = new List<KeyValuePair<ushort, Sum>>();
            foreach (var x in r.Who)
            {
                ushort id;
                if (!_names.TryGetValue(x.P.Key, out id))
                {
                    if (_names.Count >= ushort.MaxValue) continue;
                    _names[x.P.Key] = id = (ushort)_names.Count; var p = x.P;
                    Piece(w, 'N', b => { b.Write(id); b.Write(p.Key); b.Write(p.Name ?? ""); b.Write(p.Path ?? ""); b.Write(p.AppId ?? ""); });
                }
                who.Add(new KeyValuePair<ushort, Sum>(id, x));
            }
            Piece(w, 'M', b =>
            {
                b.Write((uint)(r.Minute - Epoch)); b.Write(r.Totals); b.Write((byte)who.Count);
                foreach (var kv in who) { var x = kv.Value; b.Write(kv.Key); b.Write((byte)Math.Min(200, Math.Round(x.Cpu * 2))); b.Write(Percent(x.Gpu)); b.Write(Memory(x.Memory)); b.Write(Rate(x.Io)); b.Write(Rate(x.Net)); }
            });
        }
        private static readonly long Epoch = new DateTime(2020, 1, 1).Ticks / TimeSpan.TicksPerMinute;

        /// <summary>Reads whole pieces until the end or the first broken one, and returns where that is.</summary>
        private static long Scan(Stream f, string file, Action<ushort, PastUse> name, Action<PastMinute> minute)
        {
            f.Position = 0; var r = new BinaryReader(new BufferedStream(f, 1 << 16), Encoding.UTF8); long good = 0;
            try
            {
                var h = r.ReadBytes(Head.Length); if (h.Length < Head.Length) return 0; for (int i = 0; i < h.Length; i++) if (h[i] != Head[i]) return 0;
                good = Head.Length;
                while (good < f.Length)
                {
                    char kind = (char)r.ReadByte(); int n = r.ReadUInt16(); var b = r.ReadBytes(n); if (b.Length < n || r.ReadByte() != '.') break;
                    var p = new BinaryReader(new MemoryStream(b), Encoding.UTF8);
                    if (kind == 'N') { ushort id = p.ReadUInt16(); var u = new PastUse { Key = p.ReadString(), Name = p.ReadString(), Path = p.ReadString(), AppId = p.ReadString() }; if (name != null) name(id, u); }
                    else if (kind == 'M' && minute != null)
                    {
                        var m = new PastMinute { File = file, At = good + 3 }; m.Utc = new DateTime((p.ReadUInt32() + Epoch) * TimeSpan.TicksPerMinute, DateTimeKind.Utc);
                        m.Cpu = p.ReadByte(); m.Mem = p.ReadByte(); m.Gpu = p.ReadByte(); m.Disk = p.ReadByte(); m.Net = Rate(p.ReadByte()); m.Programs = p.ReadByte(); minute(m);
                    }
                    good += n + 4;
                }
            }
            catch (EndOfStreamException) { } catch (ArgumentException) { } catch (FormatException) { }
            return good;
        }

        private static FileStream Look(string file) { return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }

        /// <summary>The minutes TMN saw between these two moments, the oldest first. Also those not written down yet.</summary>
        public List<PastMinute> Between(DateTime from, DateTime to)
        {
            Flush(); var res = new List<PastMinute>();
            for (var d = from.Date; d <= to; d = d.AddDays(1))
            {
                string file = FileOf(d.Ticks / TimeSpan.TicksPerMinute);
                try { if (File.Exists(file)) using (var f = Look(file)) Scan(f, file, null, m => { if (m.Utc >= from && m.Utc < to) res.Add(m); }); }
                catch (IOException e) { Log.Write(e); } catch (UnauthorizedAccessException e) { Log.Write(e); }
            }
            return res;
        }

        /// <summary>Who was running in that minute, the heaviest first.</summary>
        public List<PastUse> Who(PastMinute m)
        {
            var res = new List<PastUse>(); var names = new Dictionary<ushort, PastUse>();
            try
            {
                using (var f = Look(m.File))
                {
                    Scan(f, m.File, (id, u) => names[id] = u, null);
                    f.Position = m.At + 10; var r = new BinaryReader(f);
                    for (int n = r.ReadByte(); n > 0; n--)
                    {
                        ushort id = r.ReadUInt16(); double cpu = r.ReadByte() / 2.0, gpu = r.ReadByte(), mem = Memory(r.ReadUInt16()), io = Rate(r.ReadByte()), net = Rate(r.ReadByte()); PastUse u;
                        if (names.TryGetValue(id, out u)) res.Add(new PastUse { Key = u.Key, Name = u.Name, Path = u.Path.Length > 0 ? u.Path : null, AppId = u.AppId.Length > 0 ? u.AppId : null, Cpu = cpu, Gpu = gpu, Memory = mem, Io = io, Net = net });
                    }
                }
            }
            catch (EndOfStreamException) { } catch (IOException e) { Log.Write(e); } catch (UnauthorizedAccessException e) { Log.Write(e); }
            return res;
        }

        /// <summary>The days, where the person is, that may have something in them.</summary>
        public HashSet<DateTime> DaysSeen()
        {
            var res = new HashSet<DateTime>(); DateTime d;
            foreach (string f in Files())
                if (DateTime.TryParseExact(Path.GetFileName(f).Substring(5, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out d)) { res.Add(d.ToLocalTime().Date); res.Add(d.AddHours(23.9).ToLocalTime().Date); }
            return res;
        }
        private string[] Files() { return Directory.Exists(_folder) ? Directory.GetFiles(_folder, "past-????-??-??.dat") : new string[0]; }
        private void Tidy()
        {
            string oldest = FileOf(DateTime.UtcNow.AddDays(-Days - 1).Ticks / TimeSpan.TicksPerMinute);
            foreach (string f in Files()) if (string.CompareOrdinal(Path.GetFileName(f), Path.GetFileName(oldest)) < 0) File.Delete(f);
        }
        public void Clear()
        {
            lock (_disk)
            {
                lock (_lock) { _ready.Clear(); _by.Clear(); _n = 0; }
                _file = null;
                try { foreach (string f in Files()) File.Delete(f); } catch (IOException e) { Log.Write(e); } catch (UnauthorizedAccessException e) { Log.Write(e); }
            }
        }
        /// <summary>TMN is closing.</summary>
        public void Finish() { lock (_lock) { Close(); _minute = 0; } Flush(); }
    }
}
