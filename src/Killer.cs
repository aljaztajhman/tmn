using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Tmn
{
    public sealed class EndResult
    {
        public int Ended;
        public List<Proc> Denied = new List<Proc>();
        public List<Proc> Stuck = new List<Proc>();
        public int Refused;
        public bool AllGone { get { return Denied.Count == 0 && Stuck.Count == 0 && Refused == 0; } }
    }

    /// <summary>Notices a program that is busy saving. A log line now and then doesn't count.</summary>
    internal sealed class WriteWatch
    {
        private readonly List<Proc> _procs; private ulong _last; private DateTime _moved = DateTime.MinValue;
        public WriteWatch(List<Proc> procs) { _procs = procs; _last = Killer.Written(procs); }
        public bool Busy()
        {
            ulong now = Killer.Written(_procs);
            if (now >= _last + 65536) { _last = now; _moved = DateTime.UtcNow; }
            else if (now < _last) _last = now;   // one of them has left
            return (DateTime.UtcNow - _moved).TotalSeconds < 2;
        }
    }

    /// <summary>Ends, freezes and closes programs. Every process is checked by pid AND start time, so a reused pid is never hit.</summary>
    public static class Killer
    {
        // Test copies of TMN run on real PCs. With this set, they can't touch anything but the test programs.
        private static readonly string Only = Environment.GetEnvironmentVariable("TMN_ONLY");
        /// <summary>A copy for testing, which may only touch the test's own programs. It leaves services alone altogether.</summary>
        internal static bool Limited { get { return !string.IsNullOrEmpty(Only); } }
        public static bool MayTouch(Proc p) { return string.IsNullOrEmpty(Only) || p.Name.StartsWith(Only, StringComparison.OrdinalIgnoreCase); }

        // What this copy of TMN froze, so it isn't mistaken for a store app Windows put to sleep.
        private static readonly HashSet<string> _froze = new HashSet<string>();
        private static string FrozeKey(Proc p) { return p.Pid + ":" + p.CreateTime; }
        public static bool FrozeAny(List<Proc> procs) { lock (_froze) { if (_froze.Count == 0) return false; foreach (var p in procs) if (_froze.Contains(FrozeKey(p))) return true; return false; } }

        private const int Patience = 12000;

        /// <summary>Ends these processes now, without asking them.</summary>
        /// <param name="whole">The entire program is ending, so every copy it started goes too. When only one process was
        /// chosen, its existing children stay: nobody asked to end those. Copies it starts while dying never survive.</param>
        public static EndResult End(IList<Proc> procs, bool whole = false)
        {
            long began = DateTime.UtcNow.ToFileTimeUtc();
            var r = new EndResult();
            var ended = new Dictionary<int, long>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var todo = new List<Proc>(procs);
            for (int pass = 0; pass < 4 && todo.Count > 0; pass++)
            {
                var waits = new List<KeyValuePair<IntPtr, Proc>>();
                foreach (var p in todo)
                {
                    string why;
                    if (!MayTouch(p) || Grouper.SafetyOf(p, out why) == Safety.Locked) { r.Refused++; continue; }
                    int err;
                    IntPtr h = Native.OpenExact(p.Pid, p.CreateTime, Native.PROCESS_TERMINATE | Native.SYNCHRONIZE, out err);
                    if (h == IntPtr.Zero)
                    {
                        if (err == Native.ERROR_ACCESS_DENIED) r.Denied.Add(p); else ended[p.Pid] = p.CreateTime;   // already gone
                        continue;
                    }
                    if (Native.TerminateProcess(h, 1) || Native.WaitForSingleObject(h, 0) == 0) waits.Add(new KeyValuePair<IntPtr, Proc>(h, p));
                    else { r.Denied.Add(p); Native.CloseHandle(h); }
                }
                // Most are gone at once. On a busy PC, or with a lot of memory to give back, one can need several seconds. That isn't stuck.
                var clock = System.Diagnostics.Stopwatch.StartNew();
                foreach (var w in waits)
                {
                    if (Native.WaitForSingleObject(w.Key, (uint)Math.Max(100, Patience - clock.ElapsedMilliseconds)) == 0) { r.Ended++; ended[w.Value.Pid] = w.Value.CreateTime; names.Add(w.Value.Name); }
                    else r.Stuck.Add(w.Value);
                    Native.CloseHandle(w.Key);
                }
                // Some programs spawn a copy while being ended. Catch those: same exe, child of something we just ended.
                todo = new List<Proc>();
                if (waits.Count == 0) break;
                foreach (var p in Sampler.QuickList())
                {
                    long parentStart;
                    if (!names.Contains(p.Name) || !ended.TryGetValue(p.ParentPid, out parentStart) || p.CreateTime < (whole ? parentStart : began)) continue;
                    if (r.Denied.Exists(d => d.Pid == p.Pid) || r.Stuck.Exists(d => d.Pid == p.Pid)) continue;
                    p.Id = Identities.Lookup(p);
                    todo.Add(p);
                }
            }
            return r;
        }

        public static bool IsRunning(Proc p)
        {
            int err;
            IntPtr h = Native.OpenExact(p.Pid, p.CreateTime, Native.SYNCHRONIZE, out err);
            if (h == IntPtr.Zero) return err == Native.ERROR_ACCESS_DENIED;
            bool alive = Native.WaitForSingleObject(h, 0) != 0;
            Native.CloseHandle(h);
            return alive;
        }

        /// <summary>Everything these processes have written so far, in bytes.</summary>
        public static ulong Written(IEnumerable<Proc> procs)
        {
            ulong sum = 0;
            foreach (var p in procs)
            {
                int err;
                IntPtr h = Native.OpenExact(p.Pid, p.CreateTime, Native.PROCESS_QUERY_LIMITED_INFORMATION, out err);
                if (h == IntPtr.Zero) continue;
                Native.IO_COUNTERS c; if (Native.GetProcessIoCounters(h, out c)) sum += c.Written;
                Native.CloseHandle(h);
            }
            return sum;
        }

        /// <summary>Tells a program what Windows tells every program before it shuts down: save your things, you are about to be closed. This also
        /// reaches those that only have an icon beside the clock. Then waits until it is gone or has had its time to finish.</summary>
        /// <returns>null if it may be ended now, otherwise why it stays open. A program that gives no answer may be asking its user something.</returns>
        public static string AskToLeave(IList<Proc> procs)
        {
            var pids = new HashSet<int>(); foreach (var p in procs) { if (!MayTouch(p)) return L.T("Still open"); if (IsRunning(p)) pids.Add(p.Pid); }
            var windows = new List<IntPtr>();
            Native.EnumWindows((h, l) => { uint pid; Native.GetWindowThreadProcessId(h, out pid); if (pids.Contains((int)pid)) windows.Add(h); return true; }, IntPtr.Zero);
            if (windows.Count == 0) return null;
            var writes = new WriteWatch(new List<Proc>(procs)); var asked = new List<IntPtr>(); IntPtr says; string stays = null;
            foreach (var w in windows)
            {
                bool answered = Native.SendMessageTimeout(w, 0x11, IntPtr.Zero, new IntPtr(1), 0, 10000, out says) != IntPtr.Zero;
                if (!answered && !Native.IsWindow(w)) continue;   // gone meanwhile
                asked.Add(w); if (!answered) { stays = L.T("It didn\u2019t answer. It may be asking you something"); break; }
                if (says == IntPtr.Zero) { stays = L.T("It said it can\u2019t close now"); break; }
            }
            foreach (var w in asked) Native.SendMessageTimeout(w, 0x16, new IntPtr(stays != null ? 0 : 1), new IntPtr(1), 2, 5000, out says);
            if (stays != null) return stays;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 60000 && (clock.ElapsedMilliseconds < 8000 || writes.Busy()))
            {
                writes.Busy(); bool any = false; foreach (var p in procs) if (IsRunning(p)) { any = true; break; }
                if (!any) break; System.Threading.Thread.Sleep(150);
            }
            return null;
        }

        /// <summary>Asks the program to close, exactly like pressing its X. It may ask to save.</summary>
        public static int CloseNormally(IEnumerable<WindowInfo> windows)
        {
            int n = 0;
            foreach (var w in windows) if (Native.PostMessage(w.Handle, 0x0010, IntPtr.Zero, IntPtr.Zero)) n++;
            return n;
        }

        /// <returns>true if every process could be frozen or resumed. On failure nothing is left half-frozen.</returns>
        public static bool SetFrozen(IList<Proc> procs, bool freeze)
        {
            var done = new List<Proc>();
            bool ok = true;
            foreach (var p in procs)
            {
                string why;
                int err;
                if (!MayTouch(p) || Grouper.SafetyOf(p, out why) == Safety.Locked) { ok = false; break; }
                IntPtr h = Native.OpenExact(p.Pid, p.CreateTime, Native.PROCESS_SUSPEND_RESUME, out err);
                if (h == IntPtr.Zero) { if (err == Native.ERROR_ACCESS_DENIED) { ok = false; break; } continue; }
                uint st = freeze ? Native.NtSuspendProcess(h) : Native.NtResumeProcess(h);
                Native.CloseHandle(h);
                if (st != 0) { ok = false; break; }
                done.Add(p);
                lock (_froze) { if (freeze) _froze.Add(FrozeKey(p)); else _froze.Remove(FrozeKey(p)); }
            }
            if (!ok && freeze && done.Count > 0) SetFrozen(done, false);
            return ok;
        }

        public const uint Low = 0x40, Normal = 0x20, High = 0x80;
        // What each process had before TMN lowered or raised it. Browsers give their parts different priorities themselves.
        private static readonly Dictionary<string, uint> _priorities = new Dictionary<string, uint>();

        /// <summary>Low only gets the processor time others leave over. Normal puts back what each process had before. If TMN
        /// changed nothing here, it only touches the ones that are as low or high as the main one: the others were set that
        /// way by the program itself.</summary>
        public static bool SetPriority(IList<Proc> procs, uint cls, Proc main)
        {
            bool ok = true, changed = false;
            uint mains = cls == Normal ? PriorityOf(main) : 0;
            lock (_priorities) foreach (var p in procs) if (_priorities.ContainsKey(FrozeKey(p))) changed = true;
            foreach (var p in procs)
            {
                string why; int err;
                if (!MayTouch(p) || Grouper.SafetyOf(p, out why) == Safety.Locked) { ok = false; continue; }
                IntPtr h = Native.OpenExact(p.Pid, p.CreateTime, Native.PROCESS_SET_INFORMATION, out err);
                if (h == IntPtr.Zero) { if (err == Native.ERROR_ACCESS_DENIED) ok = false; continue; }
                lock (_priorities)
                {
                    uint now = Native.GetPriorityClass(h), want = cls, before;
                    bool known = _priorities.TryGetValue(FrozeKey(p), out before);
                    if (cls == Normal && known) want = before;
                    else if (cls == Normal && (changed || now != mains)) want = now;
                    if (!Native.SetPriorityClass(h, want)) ok = false;
                    else if (cls == Normal) _priorities.Remove(FrozeKey(p));
                    else if (!known) _priorities[FrozeKey(p)] = now;
                }
                Native.CloseHandle(h);
            }
            return ok;
        }

        /// <summary>The priority of one process, or 0 if Windows doesn't say.</summary>
        public static uint PriorityOf(Proc p)
        {
            int err;
            IntPtr h = Native.OpenExact(p.Pid, p.CreateTime, Native.PROCESS_QUERY_LIMITED_INFORMATION, out err);
            if (h == IntPtr.Zero) return 0;
            uint c = Native.GetPriorityClass(h);
            Native.CloseHandle(h);
            return c;
        }

        public static string Encode(IEnumerable<Proc> procs)
        {
            var parts = new List<string>();
            foreach (var p in procs) parts.Add(p.Pid.ToString(CultureInfo.InvariantCulture) + ":" + p.CreateTime.ToString(CultureInfo.InvariantCulture));
            return string.Join(",", parts);
        }

        /// <summary>Turns "pid:start,pid:start" back into live processes. Anything that no longer matches is dropped.</summary>
        public static List<Proc> Decode(string s)
        {
            var want = new Dictionary<int, long>();
            foreach (var part in s.Split(','))
            {
                var kv = part.Split(':');
                int pid; long t;
                if (kv.Length == 2 && int.TryParse(kv[0], NumberStyles.None, CultureInfo.InvariantCulture, out pid) &&
                    long.TryParse(kv[1], NumberStyles.None, CultureInfo.InvariantCulture, out t)) want[pid] = t;
            }
            var res = new List<Proc>();
            foreach (var p in Sampler.QuickList())
            {
                long t;
                if (want.TryGetValue(p.Pid, out t) && t == p.CreateTime) { p.Id = Identities.Lookup(p); res.Add(p); }
            }
            return res;
        }

        /// <summary>The arguments a process was started with, without the exe itself.</summary>
        /// <param name="path">Where the exe is. Windows also starts C:\Program Files\x.exe without quotes, and then only this tells where it ends.</param>
        public static string ArgsOf(string commandLine, string path = null)
        {
            if (string.IsNullOrEmpty(commandLine)) return "";
            string s = commandLine.TrimStart();
            int i;
            if (s.StartsWith("\"")) { i = s.IndexOf('"', 1); return i < 0 ? "" : s.Substring(i + 1).Trim(); }
            if (!string.IsNullOrEmpty(path))
                foreach (string exe in new[] { path, path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path.Substring(0, path.Length - 4) : path })
                    if (s.StartsWith(exe, StringComparison.OrdinalIgnoreCase) && (s.Length == exe.Length || s[exe.Length] == ' ')) return s.Substring(exe.Length).Trim();
            i = s.IndexOf(' ');
            return i < 0 ? "" : s.Substring(i + 1).Trim();
        }
    }
}
