using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Tmn
{
    /// <summary>How a process was set before it was slowed down. This is what it gets back.</summary>
    public sealed class Pace
    {
        public uint Priority = Killer.Normal;
        public ulong Cores;              // 0: Windows didn't say, so TMN leaves it alone
        public uint SpeedMask, SpeedState;
        public int Memory = 5, Io = 2;   // normal

        public string Encode() { return string.Join(",", new[] { Priority.ToString(I), Cores.ToString(I), SpeedMask.ToString(I), SpeedState.ToString(I), Memory.ToString(I), Io.ToString(I) }); }
        public static Pace Decode(string s)
        {
            var v = s.Split(',');
            uint p = uint.Parse(v[0], I); if (p == 0x100) p = Killer.High;   // a file must not be able to give anything real-time priority
            return new Pace { Priority = p, Cores = ulong.Parse(v[1], I), SpeedMask = uint.Parse(v[2], I), SpeedState = uint.Parse(v[3], I), Memory = int.Parse(v[4], I), Io = int.Parse(v[5], I) };
        }
        private static readonly CultureInfo I = CultureInfo.InvariantCulture;
    }

    /// <summary>One program that is held back.</summary>
    public sealed class Slowed
    {
        public string Key, Name, Path, AppId;
        public bool Always;              // also the next time it runs
        public bool Refused;             // Windows didn't let TMN change some of it
        internal bool Fresh = true;      // read from the file and not yet compared with what runs
        internal Pace Base;              // for its processes that started slow because their parent was
        internal readonly Dictionary<string, Pace> Was = new Dictionary<string, Pace>();
        internal DateTime Since = DateTime.UtcNow;
        public bool Running { get { return Was.Count > 0; } }
    }

    /// <summary>Holds programs back without closing them: last in line for processor, disk and memory, on a few processor
    /// threads only, and at the frugal clock speed where Windows has one. Needs no admin rights, and everything is put back
    /// the way it was. What it was is kept in a file, because the program stays slow when TMN is closed.</summary>
    public sealed class Slower
    {
        private readonly string _file; private readonly object _lock = new object();
        private readonly Dictionary<string, Slowed> _all = new Dictionary<string, Slowed>();
        private bool _dirty;

        // Programs hand their pace down to what they start. A game must not stay slow because its launcher was.
        private sealed class Parent { public long Start, Gone, Freed; public Pace Was; }
        private readonly Dictionary<int, Parent> _parents = new Dictionary<int, Parent>();

        public Slower(string file) { _file = file; Refresh(); }

        // Another TMN, opened with admin rights, may use the same file. What it changed counts here too, or the two would undo each other.
        private long _stamp = -1; private bool _unread;
        private long Stamp() { return File.Exists(_file) ? File.GetLastWriteTimeUtc(_file).Ticks : 0; }
        private void Refresh()
        {
            if (_file == null) return;
            try { long now = Stamp(); if (now == _stamp) return; Load(now != 0); _stamp = now; _unread = false; }
            catch (IOException) { _unread = true; } catch (UnauthorizedAccessException) { _unread = true; }   // tried again with the next sample
        }

        public static readonly int Threads = Math.Max(1, (int)Math.Round(Environment.ProcessorCount / 4.0, MidpointRounding.AwayFromZero));
        private static readonly bool OneGroup = Native.GetActiveProcessorGroupCount() == 1;
        /// <summary>The most it can use of the processor, in percent. 100 when TMN can't limit it on this PC.</summary>
        public static int Most { get { return OneGroup ? (int)Math.Round(100.0 * Threads / Environment.ProcessorCount) : 100; } }

        public List<Slowed> All() { lock (_lock) return _all.Values.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); }
        public Slowed Find(string key) { lock (_lock) { Slowed s; return _all.TryGetValue(key, out s) ? s : null; } }

        public static bool MaySlow(Program p) { return p.Section != Section.Windows && !p.IsShell && !p.IsSelf && p.Safety != Safety.Locked; }

        /// <returns>false if Windows didn't allow it for all of the program. What could be slowed is slowed, unless nothing could.</returns>
        public bool Slow(Program p)
        {
            lock (_lock)
            {
                Refresh(); Slowed s;
                if (!_all.TryGetValue(p.Key, out s)) s = new Slowed { Key = p.Key };
                s.Name = p.Name; s.Path = p.Path; s.AppId = p.AppId; s.Fresh = false;
                Hold(s, p);
                if (s.Running) _all[p.Key] = s;
                _dirty = true; Save();
                return !s.Refused;
            }
        }

        /// <summary>Puts everything back and forgets the program.</summary>
        public bool Release(string key)
        {
            lock (_lock)
            {
                Refresh(); Slowed s; if (!_all.TryGetValue(key, out s)) return true;
                bool ok = true;
                foreach (var kv in s.Was.ToList())
                {
                    int pid; long start; Split(kv.Key, out pid, out start);
                    if (!Restore(pid, start, kv.Value)) { ok = false; continue; }
                    s.Was.Remove(kv.Key); Parent a; if (_parents.TryGetValue(pid, out a) && a.Start == start) a.Freed = DateTime.UtcNow.ToFileTimeUtc();
                }
                // What Windows refuses stays on the list, so it can be tried again with admin rights.
                if (ok) _all.Remove(key); else s.Always = false;
                _dirty = true; Save();
                return ok;
            }
        }

        public void SetAlways(string key, bool on) { lock (_lock) { Refresh(); Slowed s; if (_all.TryGetValue(key, out s)) { s.Always = on; if (!on && !s.Running) _all.Remove(key); _dirty = true; Save(); } } }

        /// <summary>Called for every sample: catches new processes, ones that changed their own pace, and programs to always slow down.</summary>
        public void Tick(Snapshot snap)
        {
            lock (_lock)
            {
                Refresh();
                if (_all.Count == 0 && _parents.Count == 0) return;
                var when = snap.When.ToUniversalTime();
                var running = new Dictionary<string, Program>();
                foreach (var p in snap.Programs) running[p.Key] = p;
                foreach (var s in _all.Values.ToList())
                {
                    Program p; running.TryGetValue(s.Key, out p);
                    foreach (string id in s.Was.Keys.ToList())
                    {
                        int pid; long start; Split(id, out pid, out start); Proc now;
                        if (when > s.Since && !(snap.ByPid.TryGetValue(pid, out now) && now.CreateTime == start)) { s.Was.Remove(id); _dirty = true; }
                    }
                    if (p != null && MaySlow(p))
                    {
                        // It ran on while TMN was closed, or it was closed and opened again. Only the first is still slow.
                        bool still = s.Always || !s.Fresh || s.Running || p.Procs.Exists(LooksSlow);
                        s.Fresh = false;
                        if (still && (s.Always || s.Running || p.Procs.Exists(LooksSlow))) Hold(s, p);
                    }
                    if (!s.Running && !s.Always && when > s.Since) { _all.Remove(s.Key); _dirty = true; }
                }
                FreeOthers(snap);
                Save();
            }
        }

        private void Hold(Slowed s, Program p)
        {
            bool refused = false;
            var order = new List<Proc>(p.Procs); if (p.Main != null && order.Remove(p.Main)) order.Insert(0, p.Main);
            foreach (var proc in order)
            {
                string why; int err, id = proc.Pid;
                if (!Killer.MayTouch(proc) || Grouper.SafetyOf(proc, out why) == Safety.Locked) { refused = true; continue; }
                IntPtr h = Native.OpenExact(id, proc.CreateTime, Native.PROCESS_SET_INFORMATION, out err);
                if (h == IntPtr.Zero) { if (err == Native.ERROR_ACCESS_DENIED) refused = true; continue; }
                try
                {
                    string k = Id(proc); Pace was; bool known = s.Was.TryGetValue(k, out was);
                    if (!known)
                    {
                        was = Read(h);
                        // Slow already: its parent handed that down, or an earlier TMN did it. But someone may also have set a low priority by hand, and then that is what it gets back.
                        if (IsSlow(was)) was = s.Base ?? InheritedFrom(proc) ?? (Most < 100 && was.Cores == Few(SystemCores(h), SystemCores(h)) ? new Pace { Cores = SystemCores(h) } : was);
                        if (s.Base == null) s.Base = was;
                    }
                    if (!known || Native.GetPriorityClass(h) != Killer.Low || CoresOf(h) != Few(was.Cores, SystemCores(h)))
                    {
                        if (!Apply(h, SlowPace(was, SystemCores(h)))) { refused = true; if (!known) { Apply(h, was); continue; } }   // half slowed and not on the list would be slow for good
                    }
                    if (!known) { s.Was[k] = was; _parents[id] = new Parent { Start = proc.CreateTime, Was = was }; _dirty = true; }
                }
                finally { Native.CloseHandle(h); }
            }
            s.Refused = refused;
        }

        private Pace InheritedFrom(Proc p) { Parent a; return _parents.TryGetValue(p.ParentPid, out a) && a.Start < p.CreateTime && (a.Gone == 0 || p.CreateTime <= a.Gone) ? a.Was : null; }

        /// <summary>What a slow program started, but isn't part of it, gets the pace its parent had before.</summary>
        private void FreeOthers(Snapshot snap)
        {
            long now = snap.When.ToFileTimeUtc(), boot = now - (long)((double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency * 1e7);
            foreach (int pid in _parents.Keys.ToList())
            {
                Proc p; var a = _parents[pid];
                if (snap.ByPid.TryGetValue(pid, out p) && p.CreateTime == a.Start) continue;
                if (a.Start < boot - 600000000L) _parents.Remove(pid);   // from before Windows started: its number belongs to someone else now
                else if (a.Gone == 0) { if (a.Start < now) a.Gone = now; } else if (now - a.Gone > 600000000L) _parents.Remove(pid);   // a minute
            }
            if (_parents.Count == 0) return;
            foreach (var g in snap.Programs)
            {
                if (_all.ContainsKey(g.Key)) continue;
                foreach (var p in g.Procs.OrderBy(x => x.CreateTime))
                {
                    Parent own; if (_parents.TryGetValue(p.Pid, out own) && own.Start == p.CreateTime) continue;
                    var was = InheritedFrom(p);
                    if (was == null || !Killer.MayTouch(p)) continue;
                    if (!LooksSlow(p) || Restore(p.Pid, p.CreateTime, was)) _parents[p.Pid] = new Parent { Start = p.CreateTime, Was = was };
                }
            }
            // Back at full speed, and what it had started was looked after once more: from now on its children are its own business.
            foreach (int pid in _parents.Keys.ToList()) if (_parents[pid].Freed != 0 && now > _parents[pid].Freed) _parents.Remove(pid);
        }

        // ------------------------------------------------------------------ one process
        private static bool LooksSlow(Proc p)
        {
            int err; IntPtr h = Native.OpenExact(p.Pid, p.CreateTime, 0, out err); if (h == IntPtr.Zero) return false;
            try { return IsSlow(new Pace { Priority = Native.GetPriorityClass(h), Cores = CoresOf(h) }); } finally { Native.CloseHandle(h); }
        }
        private static bool IsSlow(Pace p) { return p.Priority == Killer.Low && (!OneGroup || Most == 100 || Count(p.Cores) <= Threads); }

        private static bool Restore(int pid, long start, Pace was)
        {
            int err; IntPtr h = Native.OpenExact(pid, start, Native.PROCESS_SET_INFORMATION, out err);
            if (h == IntPtr.Zero) return err != Native.ERROR_ACCESS_DENIED;   // gone is fine
            try { return Apply(h, was) || Native.WaitForSingleObject(h, 0) == 0; } finally { Native.CloseHandle(h); }
        }

        private static Pace SlowPace(Pace was, ulong system) { return new Pace { Priority = Killer.Low, Cores = Few(was.Cores, system), SpeedMask = 1, SpeedState = 1, Memory = Math.Min(was.Memory, 2), Io = 0 }; }

        /// <summary>The last threads: on processors with fast and frugal cores, those are the frugal ones.</summary>
        internal static ulong Few(ulong was, ulong system)
        {
            if (was == 0 || system == 0 || !OneGroup || Count(was) <= Threads) return was;
            ulong r = 0; int n = 0;
            for (int i = 63; i >= 0 && n < Threads; i--) if ((was & 1UL << i) != 0) { r |= 1UL << i; n++; }
            return r;
        }
        private static int Count(ulong m) { int n = 0; for (; m != 0; m &= m - 1) n++; return n; }

        private static ulong CoresOf(IntPtr h) { UIntPtr a, b; return Native.GetProcessAffinityMask(h, out a, out b) ? a.ToUInt64() : 0; }
        private static ulong SystemCores(IntPtr h) { UIntPtr a, b; return Native.GetProcessAffinityMask(h, out a, out b) ? b.ToUInt64() : 0; }

        internal static Pace Read(IntPtr h)
        {
            var p = new Pace { Priority = Native.GetPriorityClass(h), Cores = CoresOf(h) };
            if (p.Priority == 0) p.Priority = Killer.Normal;
            var t = new Native.Throttling { Version = 1 }; int m = 0, io = 0, got;
            try
            {
                if (Native.GetProcessInformation(h, 4, ref t, Marshal.SizeOf(t))) { p.SpeedMask = t.Mask; p.SpeedState = t.State; }
                if (Native.GetProcessInformation(h, 0, ref m, 4)) p.Memory = m;
            }
            catch (EntryPointNotFoundException) { }
            if (Native.NtQueryInformationProcess(h, 33, ref io, 4, out got) == 0) p.Io = io;
            return p;
        }

        /// <summary>Priority and threads must work. The rest is a bonus that older Windows versions don't have.</summary>
        private static bool Apply(IntPtr h, Pace p)
        {
            bool ok = Native.SetPriorityClass(h, p.Priority);
            if (p.Cores != 0 && CoresOf(h) != p.Cores && !Native.SetProcessAffinityMask(h, new UIntPtr(p.Cores))) ok = false;
            var t = new Native.Throttling { Version = 1, Mask = p.SpeedMask, State = p.SpeedState }; int m = p.Memory, io = p.Io;
            try { Native.SetProcessInformation(h, 4, ref t, Marshal.SizeOf(t)); Native.SetProcessInformation(h, 0, ref m, 4); }
            catch (EntryPointNotFoundException) { }
            Native.NtSetInformationProcess(h, 33, ref io, 4);
            return ok;
        }

        // ------------------------------------------------------------------ the file
        private static string Id(Proc p) { return p.Pid.ToString(CultureInfo.InvariantCulture) + ":" + p.CreateTime.ToString(CultureInfo.InvariantCulture); }
        private static void Split(string id, out int pid, out long start)
        {
            var v = id.Split(':'); pid = int.Parse(v[0], CultureInfo.InvariantCulture); start = long.Parse(v[1], CultureInfo.InvariantCulture);
        }

        private void Load(bool exists)
        {
            string[] lines = exists ? File.ReadAllLines(_file) : new string[0];
            _all.Clear(); _dirty = false; Slowed s = null;
            foreach (string line in lines)
            {
                var v = line.Split('\t');
                try
                {
                    if (v[0] == "H" && v.Length >= 7)
                    {
                        s = null;
                        var n = new Slowed { Key = v[1], Name = v[2], Path = v[3].Length > 0 ? v[3] : null, AppId = v[4].Length > 0 ? v[4] : null, Always = v[5] == "1", Base = v[6].Length > 0 ? Pace.Decode(v[6]) : null };
                        _all[n.Key] = s = n;
                    }
                    else if (v[0] == "P" && v.Length >= 3 && s != null)
                    {
                        int pid; long start; Split(v[1], out pid, out start); var was = Pace.Decode(v[2]);
                        s.Was[v[1]] = was; _parents[pid] = new Parent { Start = start, Was = was };
                    }
                }
                catch (FormatException) { } catch (OverflowException) { } catch (IndexOutOfRangeException) { }   // a damaged line costs only itself
            }
        }

        private void Save()
        {
            if (!_dirty || _file == null || _unread) return;
            var lines = new List<string> { "TMN slowed 1" };
            foreach (var s in _all.Values)
            {
                lines.Add(string.Join("\t", new[] { "H", s.Key, Fmt.Line(s.Name), Fmt.Line(s.Path), Fmt.Line(s.AppId), s.Always ? "1" : "0", s.Base == null ? "" : s.Base.Encode() }));
                foreach (var kv in s.Was) lines.Add("P\t" + kv.Key + "\t" + kv.Value.Encode());
            }
            try
            {
                if (_all.Count == 0) File.Delete(_file);
                else Disk.Write(_file, string.Join("\r\n", lines) + "\r\n");
                _dirty = false; _stamp = Stamp();
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }   // tried again with the next sample
        }
    }
}
