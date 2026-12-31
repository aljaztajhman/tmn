using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Tmn
{
    /// <summary>Reads the whole process table in one system call and turns it into programs.</summary>
    public sealed unsafe class Sampler : IDisposable
    {
        private struct Prev { public long Create, Cpu, Io, Net; public double SmoothCpu, SmoothNet; public bool NetAsked; }

        private IntPtr _buf;
        private int _bufSize = 1 << 20;
        private Dictionary<int, Prev> _prev = new Dictionary<int, Prev>();
        private long _prevStamp;
        private readonly Dictionary<long, Identity> _ids = new Dictionary<long, Identity>();
        private long[] _coreIdle, _coreTotal;
        private long _sysIdle, _sysTotal;
        private Dictionary<int, string> _services = new Dictionary<int, string>();
        private long _servicesAt;
        private readonly Counters _counters = new Counters();
        private readonly int _cpus = Math.Max(Environment.ProcessorCount, Native.GetActiveProcessorCount(0xFFFF));   // all groups: big PCs have more than 64

        public Sampler() { _buf = Marshal.AllocHGlobal(_bufSize); }

        public Snapshot Take()
        {
            var when = DateTime.Now;
            var procs = ReadProcesses();
            var stats = ReadSystem(procs);
            Dictionary<int, double> gpu = _counters.Read(stats);
            foreach (var p in procs) { double g; if (gpu.TryGetValue(p.Pid, out g)) p.Gpu = Math.Min(100, g); }

            var byPid = new Dictionary<int, Proc>(procs.Count);
            foreach (var p in procs) byPid[p.Pid] = p;

            AttachIdentities(procs);
            AttachWindows(byPid);
            RefreshServices();
            var programs = Grouper.Group(procs, byPid, _services);
            return new Snapshot { Programs = programs, ByPid = byPid, Stats = stats, When = when };
        }

        /// <summary>Just pid, start time, parent and name. Used by the kill path, which needs the truth now.</summary>
        public static List<Proc> QuickList()
        {
            using (var s = new Sampler(true)) return s.ReadProcesses();
        }
        private Sampler(bool quick) { _counters = null; _buf = Marshal.AllocHGlobal(_bufSize); }

        private List<Proc> ReadProcesses()
        {
            int needed;
            uint st;
            while ((st = Native.NtQuerySystemInformation(5, _buf, _bufSize, out needed)) == Native.STATUS_INFO_LENGTH_MISMATCH)
            {
                Marshal.FreeHGlobal(_buf);
                _bufSize = Math.Max(needed, _bufSize) + (256 << 10);
                _buf = Marshal.AllocHGlobal(_bufSize);
            }
            if (st != 0) throw new InvalidOperationException(L.F("Windows refused to list processes (0x{0}).", st.ToString("X8")));

            long now = Stopwatch.GetTimestamp();
            double secs = _prevStamp == 0 ? 0 : (now - _prevStamp) / (double)Stopwatch.Frequency;
            _prevStamp = now;

            var list = new List<Proc>(300);
            var next = new Dictionary<int, Prev>(300);
            byte* p = (byte*)_buf;
            while (true)
            {
                var spi = (Native.SYSTEM_PROCESS_INFORMATION*)p;
                int pid = (int)spi->UniqueProcessId.ToInt64();
                if (pid != 0)
                {
                    var pr = new Proc
                    {
                        Pid = pid,
                        ParentPid = (int)spi->InheritedFromUniqueProcessId.ToInt64(),
                        CreateTime = spi->CreateTime,
                        Name = spi->NameBuffer == IntPtr.Zero ? "System" : new string((char*)spi->NameBuffer, 0, spi->NameLength / 2),
                        PrivateBytes = spi->WorkingSetPrivateSize,
                        Threads = (int)spi->NumberOfThreads,
                        Handles = (int)spi->HandleCount,
                        Session = (int)spi->SessionId,
                        CpuTicks = spi->UserTime + spi->KernelTime,
                        IoBytes = spi->ReadTransferCount + spi->WriteTransferCount
                    };
                    pr.Frozen = AllSuspended(spi);
                    Prev old;
                    var cur = new Prev { Create = pr.CreateTime, Cpu = pr.CpuTicks, Io = pr.IoBytes, Net = -1 };
                    bool known = _prev.TryGetValue(pid, out old) && old.Create == pr.CreateTime;
                    // A process Windows wouldn't open once isn't asked again.
                    if (_counters != null && !(known && old.NetAsked && old.Net < 0)) { cur.Net = NetBytes(pid); if (cur.Net > 0) _hasNet = true; }
                    cur.NetAsked = true;
                    if (secs > 0 && known)
                    {
                        double cpu = Math.Max(0, (pr.CpuTicks - old.Cpu) / (secs * 1e7 * _cpus) * 100);
                        // A light average: numbers you can read, still quick to react.
                        pr.Cpu = Math.Min(100, cpu * 0.65 + old.SmoothCpu * 0.35);
                        pr.IoRate = Math.Max(0, (pr.IoBytes - old.Io) / secs);
                        // Windows adds these up in lumps every second or two, so they need more smoothing than the rest.
                        if (cur.Net >= 0 && old.Net >= 0) { pr.NetRate = Math.Max(0, (cur.Net - old.Net) / secs) * .4 + old.SmoothNet * .6; if (pr.NetRate < 50) pr.NetRate = 0; }
                    }
                    if (cur.Net >= 0 && pr.NetRate < 0) pr.NetRate = 0;
                    cur.SmoothCpu = pr.Cpu; cur.SmoothNet = Math.Max(0, pr.NetRate);
                    next[pid] = cur;
                    list.Add(pr);
                }
                if (spi->NextEntryOffset == 0) break;
                p += spi->NextEntryOffset;
            }
            _prev = next;
            // Where Windows doesn't count, every number is 0. Saying nothing is honest, "0" would not be.
            if (!_hasNet) foreach (var x in list) x.NetRate = -1;
            return list;
        }

        private bool _hasNet; private IntPtr _energy;
        private static readonly bool Counts = Native.GetProcAddress(Native.GetModuleHandle("kernel32.dll"), "SetThreadDescription") != IntPtr.Zero;   // Windows 10 or later, whatever the manifest says
        /// <summary>Everything this process has sent and received, from what Windows keeps to work out energy use. Needs no admin rights for your own
        /// programs. Traffic that stays inside the PC isn't in it. Below 0 when Windows doesn't say.</summary>
        private long NetBytes(int pid)
        {
            if (!Counts || pid <= 4) return -1;
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid); if (h == IntPtr.Zero) return -1;
            try
            {
                const int size = 1024; int got;
                if (_energy == IntPtr.Zero) _energy = Marshal.AllocHGlobal(size);
                return Native.NtQueryInformationProcess(h, 76, _energy, size, out got) == 0 && got >= 0x90 ? Math.Max(0, Marshal.ReadInt64(_energy, 0x58)) : -1;
            }
            finally { Native.CloseHandle(h); }
        }

        private static bool AllSuspended(Native.SYSTEM_PROCESS_INFORMATION* spi)
        {
            if (spi->NumberOfThreads == 0) return false;
            var t = (Native.SYSTEM_THREAD_INFORMATION*)(spi + 1);
            for (uint i = 0; i < spi->NumberOfThreads; i++)
                if (t[i].ThreadState != 5 || t[i].WaitReason != 5) return false;
            return true;
        }

        private SystemStats ReadSystem(List<Proc> procs)
        {
            var s = new SystemStats { HasNet = _hasNet, Processes = procs.Count, Uptime = TimeSpan.FromMilliseconds(Native.GetTickCount64()) };
            foreach (var p in procs) { s.Threads += p.Threads; s.Handles += p.Handles; }

            long idle, kernel, user;
            if (Native.GetSystemTimes(out idle, out kernel, out user))
            {
                long total = kernel + user;
                if (_sysTotal != 0 && total > _sysTotal)
                    s.Cpu = Clamp(100.0 * (1 - (idle - _sysIdle) / (double)(total - _sysTotal)));
                _sysIdle = idle; _sysTotal = total;
            }

            int size = sizeof(Native.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION), got;
            IntPtr b = Marshal.AllocHGlobal(size * _cpus);
            try
            {
                if (Native.NtQuerySystemInformation(8, b, size * _cpus, out got) == 0)
                {
                    int n = got / size;
                    var info = (Native.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION*)b;
                    bool first = _coreIdle == null || _coreIdle.Length != n;
                    if (first) { _coreIdle = new long[n]; _coreTotal = new long[n]; }
                    s.Cores = new double[n];
                    for (int i = 0; i < n; i++)
                    {
                        long tot = info[i].KernelTime + info[i].UserTime;
                        if (!first && tot > _coreTotal[i])
                            s.Cores[i] = Clamp(100.0 * (1 - (info[i].IdleTime - _coreIdle[i]) / (double)(tot - _coreTotal[i])));
                        _coreIdle[i] = info[i].IdleTime; _coreTotal[i] = tot;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(b); }

            var m = new Native.MEMORYSTATUSEX(); m.Length = (uint)sizeof(Native.MEMORYSTATUSEX);
            if (Native.GlobalMemoryStatusEx(ref m)) { s.MemTotal = m.TotalPhys; s.MemUsed = m.TotalPhys - m.AvailPhys; }
            var pi = new Native.PERFORMANCE_INFORMATION(); pi.Size = (uint)sizeof(Native.PERFORMANCE_INFORMATION);
            if (Native.GetPerformanceInfo(ref pi, pi.Size))
            {
                ulong page = pi.PageSize.ToUInt64();
                s.CommitUsed = pi.CommitTotal.ToUInt64() * page;
                s.CommitLimit = pi.CommitLimit.ToUInt64() * page;
                s.MemCached = pi.SystemCache.ToUInt64() * page;
            }
            return s;
        }

        private static double Clamp(double v) { return v < 0 ? 0 : v > 100 ? 100 : v; }

        private void AttachIdentities(List<Proc> procs)
        {
            var missing = new List<Proc>();
            var alive = new HashSet<long>();
            foreach (var p in procs)
            {
                long k = Key(p);
                alive.Add(k);
                Identity id;
                if (_ids.TryGetValue(k, out id)) p.Id = id; else missing.Add(p);
            }
            if (missing.Count > 8) Parallel.ForEach(missing, p => { p.Id = Identities.Lookup(p); });
            else foreach (var p in missing) p.Id = Identities.Lookup(p);
            foreach (var p in missing) _ids[Key(p)] = p.Id;

            if (_ids.Count > alive.Count + 64)
                foreach (var k in new List<long>(_ids.Keys)) if (!alive.Contains(k)) _ids.Remove(k);
        }

        private static long Key(Proc p) { return p.CreateTime * 31 + p.Pid; }

        private static void AttachWindows(Dictionary<int, Proc> byPid)
        {
            EachWindow(byPid.ContainsKey, (pid, w) =>
            {
                var p = byPid[pid];
                if (p.Windows == null) p.Windows = new List<WindowInfo>();
                p.Windows.Add(w);
            });
        }

        /// <summary>The windows these processes have at this moment. The list on screen can be a second old, and ending a program
        /// must not overlook a window that opened since.</summary>
        internal static List<WindowInfo> WindowsNow(IEnumerable<Proc> procs)
        {
            var pids = new HashSet<int>(); foreach (var p in procs) pids.Add(p.Pid);
            var res = new List<WindowInfo>();
            EachWindow(pids.Contains, (pid, w) => res.Add(w));
            return res;
        }

        private static void EachWindow(Predicate<int> wanted, Action<int, WindowInfo> found)
        {
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h)) return true;
                if (Native.GetWindow(h, 4) != IntPtr.Zero) return true;            // owned: a dialog of another window
                if ((Native.GetWindowLong(h, -20) & 0x80) != 0) return true;       // tool window
                string cls = Native.ClassName(h);
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return true;
                int cloaked;
                // 1 = the app hid itself, 2 = the shell did (suspended store app). Other desktops also report 2,
                // so a plain desktop window cloaked by the shell still counts as a window.
                bool frame = cls == "ApplicationFrameWindow";
                if (Native.DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0 &&
                    (frame || cls == "Windows.UI.Core.CoreWindow" || cloaked == 1)) return true;
                string title = Native.WindowText(h);
                if (title.Length == 0) return true;

                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (frame)
                {
                    // Store apps draw inside a frame owned by another process. Find the real owner.
                    uint framePid = pid, real = 0;
                    Native.EnumChildWindows(h, (c, l2) =>
                    {
                        uint cp; Native.GetWindowThreadProcessId(c, out cp);
                        if (cp != framePid) { real = cp; return false; }
                        return true;
                    }, IntPtr.Zero);
                    if (real == 0) return true;
                    pid = real;
                }
                if (wanted((int)pid)) found((int)pid, new WindowInfo { Handle = h, Title = title, Hung = Native.IsHungAppWindow(h), Class = cls });
                return true;
            }, IntPtr.Zero);
        }

        private void RefreshServices()
        {
            long now = (long)Native.GetTickCount64();
            if (_servicesAt != 0 && now - _servicesAt < 10000) return;
            _servicesAt = now;
            _services = Services.RunningByPid();
        }

        public void Dispose()
        {
            if (_buf != IntPtr.Zero) { Marshal.FreeHGlobal(_buf); _buf = IntPtr.Zero; }
            if (_energy != IntPtr.Zero) { Marshal.FreeHGlobal(_energy); _energy = IntPtr.Zero; }
            if (_counters != null) _counters.Dispose();
        }
    }

    internal static class Services
    {
        /// <summary>Processes Windows shields from everyone, admins included. Security software runs like that.</summary>
        public static volatile HashSet<int> Shielded = new HashSet<int>();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Known = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        private static bool IsShielded(string service)
        {
            return Known.GetOrAdd(service, n =>
            {
                try { using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + n)) { object v = k == null ? null : k.GetValue("LaunchProtected"); return v is int && (int)v > 0; } }
                catch (System.Security.SecurityException) { return false; } catch (UnauthorizedAccessException) { return false; }
            });
        }

        public const uint Programs = 0x30, Drivers = 0x0B;

        /// <summary>Every service or driver that is running, with its name and the name people see. False if Windows doesn't say.</summary>
        internal static bool Each(uint kind, Action<Native.ENUM_SERVICE_STATUS_PROCESS, string, string> found)
        {
            IntPtr m = Native.OpenSCManager(null, null, 4), buf = IntPtr.Zero;
            if (m == IntPtr.Zero) return false;
            try
            {
                uint need, n, resume = 0;
                Native.EnumServicesStatusEx(m, 0, kind, 1, IntPtr.Zero, 0, out need, out n, ref resume, null);
                uint size = need + 8192; buf = Marshal.AllocHGlobal((int)size); resume = 0;
                if (!Native.EnumServicesStatusEx(m, 0, kind, 1, buf, size, out need, out n, ref resume, null)) return false;
                var t = typeof(Native.ENUM_SERVICE_STATUS_PROCESS); int step = Marshal.SizeOf(t);
                for (int i = 0; i < n; i++)
                {
                    var s = (Native.ENUM_SERVICE_STATUS_PROCESS)Marshal.PtrToStructure(IntPtr.Add(buf, i * step), t);
                    string name = Marshal.PtrToStringUni(s.ServiceName) ?? "";
                    found(s, name, Marshal.PtrToStringUni(s.DisplayName) ?? name);
                }
                return true;
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); Native.CloseServiceHandle(m); }
        }

        public static Dictionary<int, string> RunningByPid()
        {
            var map = new Dictionary<int, string>(); var shielded = new HashSet<int>();
            if (Each(Programs, (s, name, display) =>
            {
                int pid = (int)s.ProcessId; string old;
                if (pid == 0) return;
                if (IsShielded(name)) shielded.Add(pid);
                map[pid] = map.TryGetValue(pid, out old) ? old + ", " + display : display;
            })) Shielded = shielded;
            return map;
        }
    }

    /// <summary>GPU, disk and network totals from the performance counters. No admin rights needed.</summary>
    internal sealed class Counters : IDisposable
    {
        private IntPtr _q, _gpu, _diskIdle, _diskBytes, _down, _up, _free; private readonly IntPtr[] _kernel = new IntPtr[4];
        private Dictionary<int, double> _lastGpu = new Dictionary<int, double>();
        private readonly object _lock = new object();
        private SystemStats _last = new SystemStats();
        private int _busy;

        /// <summary>Counters can be slow to answer, so they are read on their own thread and the latest answer is used.</summary>
        public Dictionary<int, double> Read(SystemStats into)
        {
            if (Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
                ThreadPool.QueueUserWorkItem(_ => { try { Collect(); } catch { } finally { _busy = 0; } });
            lock (_lock)
            {
                into.DiskActive = _last.DiskActive; into.DiskBytes = _last.DiskBytes;
                into.NetDown = _last.NetDown; into.NetUp = _last.NetUp;
                into.MemKernel = _last.MemKernel; into.MemFree = _last.MemFree;
                into.Gpu = _last.Gpu; into.HasGpu = _last.HasGpu;
                return _lastGpu;
            }
        }

        private void Collect()
        {
            if (_q == IntPtr.Zero)
            {
                if (Native.PdhOpenQuery(null, IntPtr.Zero, out _q) != 0) return;
                Native.PdhAddEnglishCounter(_q, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _gpu);
                Native.PdhAddEnglishCounter(_q, @"\PhysicalDisk(*)\% Idle Time", IntPtr.Zero, out _diskIdle);
                Native.PdhAddEnglishCounter(_q, @"\PhysicalDisk(_Total)\Disk Bytes/sec", IntPtr.Zero, out _diskBytes);
                Native.PdhAddEnglishCounter(_q, @"\Network Interface(*)\Bytes Received/sec", IntPtr.Zero, out _down);
                Native.PdhAddEnglishCounter(_q, @"\Network Interface(*)\Bytes Sent/sec", IntPtr.Zero, out _up);
                string[] held = { "Pool Paged Resident Bytes", "Pool Nonpaged Bytes", "System Driver Resident Bytes", "System Code Resident Bytes" };
                for (int i = 0; i < held.Length; i++) Native.PdhAddEnglishCounter(_q, @"\Memory\" + held[i], IntPtr.Zero, out _kernel[i]);
                Native.PdhAddEnglishCounter(_q, @"\Memory\Free & Zero Page List Bytes", IntPtr.Zero, out _free);
                Native.PdhCollectQueryData(_q);
                return;
            }
            if (Native.PdhCollectQueryData(_q) != 0) return;
            var s = new SystemStats();
            var perPid = new Dictionary<int, double>();
            var perEngine = new Dictionary<string, double>();
            var perPidEngine = new Dictionary<string, double>();
            var gpuRows = Values(_gpu);
            s.HasGpu = gpuRows.Count > 0;
            foreach (var kv in gpuRows)
            {
                // pid_1234_luid_0x..._phys_0_eng_3_engtype_3D : a program's load is its busiest engine type, not the sum.
                if (!kv.Key.StartsWith("pid_")) continue;
                int us = kv.Key.IndexOf('_', 4), pid;
                if (us < 0 || !int.TryParse(kv.Key.Substring(4, us - 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out pid)) continue;
                string engine = kv.Key.Substring(us);
                double v;
                perEngine.TryGetValue(engine, out v); perEngine[engine] = v + kv.Value;
                if (perPid.TryGetValue(pid, out v)) { if (kv.Value > v) perPid[pid] = kv.Value; } else perPid[pid] = kv.Value;
            }
            foreach (var v in perEngine.Values) if (v > s.Gpu) s.Gpu = v;
            if (s.Gpu > 100) s.Gpu = 100;
            s.DiskActive = Busiest(Values(_diskIdle));
            foreach (var kv in Values(_diskBytes)) s.DiskBytes = kv.Value;
            // The busiest adapter, not the sum: a VPN would otherwise count every byte twice.
            foreach (var kv in Values(_down)) s.NetDown = Math.Max(s.NetDown, kv.Value);
            foreach (var kv in Values(_up)) s.NetUp = Math.Max(s.NetUp, kv.Value);
            foreach (var c in _kernel) foreach (var kv in Values(c)) s.MemKernel += kv.Value;
            foreach (var kv in Values(_free)) s.MemFree = kv.Value;
            lock (_lock) { _last = s; _lastGpu = perPid; }
        }

        /// <summary>One disk that can't keep up slows the PC down, however idle the others are. The total would hide that.</summary>
        internal static double Busiest(List<KeyValuePair<string, double>> idle)
        {
            double most = 0;
            foreach (var kv in idle) if (kv.Key != "_Total" || idle.Count == 1) most = Math.Max(most, Math.Min(100, 100 - kv.Value));
            return most;
        }

        private static List<KeyValuePair<string, double>> Values(IntPtr counter)
        {
            var res = new List<KeyValuePair<string, double>>();
            if (counter == IntPtr.Zero) return res;
            int size = 0, count;
            const uint fmt = 0x200;
            if (Native.PdhGetFormattedCounterArray(counter, fmt, ref size, out count, IntPtr.Zero) != 0x800007D2 || size == 0) return res;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (Native.PdhGetFormattedCounterArray(counter, fmt, ref size, out count, buf) != 0) return res;
                int step = Marshal.SizeOf(typeof(Native.PDH_FMT_COUNTERVALUE_ITEM));
                for (int i = 0; i < count; i++)
                {
                    var it = (Native.PDH_FMT_COUNTERVALUE_ITEM)Marshal.PtrToStructure(IntPtr.Add(buf, i * step), typeof(Native.PDH_FMT_COUNTERVALUE_ITEM));
                    if (it.Value.Status > 1 || double.IsNaN(it.Value.Double)) continue;
                    res.Add(new KeyValuePair<string, double>(Marshal.PtrToStringUni(it.Name) ?? "", it.Value.Double));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return res;
        }

        public void Dispose() { if (_q != IntPtr.Zero) { Native.PdhCloseQuery(_q); _q = IntPtr.Zero; } }
    }
}
