using System;
using System.Collections.Generic;

namespace Tmn
{
    public enum Section { Apps = 0, Background = 1, Windows = 2 }

    /// <summary>What may be done to a program.</summary>
    public enum Safety
    {
        Free,      // end it with one click
        Confirm,   // part of Windows, but Windows survives without it: ask once
        Locked     // ending it would crash or sign out the PC: never offered
    }

    public sealed class WindowInfo
    {
        public IntPtr Handle;
        public string Title;
        public bool Hung;
        public string Class;
    }

    /// <summary>Facts that never change during a process's life. Looked up once and cached.</summary>
    public sealed class Identity
    {
        public string ExeName = "";
        public string Path;            // null when Windows won't tell us
        public string CommandLine;
        public string PackageFamily;   // only when the exe really lives in the package
        public string AppId;           // AUMID
        public string Description = "";
        public string Product = "";
        public string Company = "";
        public bool Critical;
        public bool InWindowsDir;
        public string BaseKey;
        public string Script;          // what a script runtime is running, worked out once
    }

    public sealed class Proc
    {
        public int Pid, ParentPid, Threads, Handles, Session;
        public long CreateTime;
        public string Name;
        public long PrivateBytes;      // private working set, same number Windows Task Manager shows
        public double Cpu;             // percent of the whole machine
        public double IoRate;          // bytes per second
        public double NetRate = -1;    // bytes per second sent and received, -1 when Windows doesn't say
        public double Gpu;
        public bool Frozen;
        public Identity Id;
        public string GroupKey;
        public string Label;           // what this one process is, in words
        public List<WindowInfo> Windows;
        public long CpuTicks, IoBytes;

        public DateTime Started { get { try { return DateTime.FromFileTime(CreateTime); } catch { return DateTime.MinValue; } } }
    }

    /// <summary>One program: everything that belongs to it, as one entry.</summary>
    public sealed class Program
    {
        public string Key;
        public string Name;
        public string Publisher = "";
        public string Path;
        public string AppId;
        public Section Section;
        public Safety Safety;
        public string SafetyReason;
        public bool IsShell;           // explorer.exe: "restart" instead of "end"
        public bool IsSelf;
        public Proc Main;
        public List<Proc> Procs = new List<Proc>();
        public double Cpu, IoRate, Gpu, NetRate = -1;
        public long Memory;
        public bool Hung, Frozen, Asleep;
        public int Separate = 1;       // how many unrelated scripts share this runtime (two node servers are two things to lose)
        public string UnsavedTitle;    // a window title that says there are unsaved changes

        public IEnumerable<WindowInfo> Windows
        {
            get { foreach (var p in Procs) if (p.Windows != null) foreach (var w in p.Windows) yield return w; }
        }
    }

    public sealed class SystemStats
    {
        public double Cpu;
        public double[] Cores = new double[0];
        public ulong MemTotal, MemUsed, MemCached, CommitUsed, CommitLimit;
        public double MemKernel, MemFree;   // held by Windows itself and drivers, and empty. 0 when Windows doesn't say
        public double DiskActive, DiskBytes, NetDown, NetUp, Gpu;
        public bool HasGpu, HasNet;    // HasNet: Windows counts network use per program here
        public int Processes, Threads, Handles;
        public TimeSpan Uptime;
    }

    public sealed class Snapshot
    {
        public List<Program> Programs;
        public Dictionary<int, Proc> ByPid;
        public SystemStats Stats;
        public DateTime When;
    }
}
