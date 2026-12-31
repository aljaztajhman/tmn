using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Tmn
{
    /// <summary>
    /// Decides when a slowdown is worth interrupting someone for. Rarely: it must have lasted, one program must be behind it,
    /// that program can be ended, it isn't the one being used, and it wasn't mentioned a short while ago.
    /// </summary>
    public sealed class Alarm
    {
        public TimeSpan Lasting = TimeSpan.FromMinutes(3);
        public static readonly TimeSpan Again = TimeSpan.FromHours(4), Between = TimeSpan.FromMinutes(30);
        private readonly Dictionary<string, DateTime> _told = new Dictionary<string, DateTime>();
        private DateTime _last = DateTime.MinValue;

        /// <param name="mayTell">false for a program that is in use, protected, already slowed down, or not behind it any more.</param>
        public Slowdown Worth(List<Slowdown> going, DateTime utc, Func<Slowdown, bool> mayTell)
        {
            if (_last != DateTime.MinValue && utc >= _last && utc - _last < Between) return null;
            foreach (var d in going)
            {
                // A busy graphics card is what games are for, and a stuck window speaks for itself.
                if (!d.Going || d.Length < Lasting || d.Who.Count == 0 || d.Kind == Strain.Gpu || d.Kind == Strain.Stuck) continue;
                var c = d.Who[0]; DateTime t;
                if (c.Value < d.Total * (d.Kind == Strain.Memory ? .25 : .5)) continue;   // nobody is blamed for less
                if (_told.TryGetValue(c.Key, out t) && utc >= t && utc - t < Again || !mayTell(d)) continue;
                return d;
            }
            return null;
        }
        public void Told(Slowdown d, DateTime utc) { _last = utc; _told[d.Who[0].Key] = utc; }

        public static string Title(Slowdown d)
        {
            return d.Kind == Strain.Memory ? L.T("Memory is almost full") : L.F(d.Kind == Strain.Cpu ? "{0} keeps the processor busy" : "{0} keeps the disk busy", d.Who[0].Name);
        }
        public static string Text(Slowdown d, Func<double, string> bytes, Func<TimeSpan, string> span)
        {
            var c = d.Who[0];
            return d.Kind == Strain.Memory ? L.F("{0} uses {1}, the most. Click to see it in TMN.", c.Name, bytes(c.Value))
                : L.F("{0} for {1}. Click to end it or slow it down.", d.Kind == Strain.Cpu ? L.F("{0}% of the processor", c.Value.ToString("0")) : bytes(c.Value) + "/s", span(d.Length));
        }

        [StructLayout(LayoutKind.Sequential)] private struct Input { public int Size; public uint Time; }
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref Input i);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
        /// <summary>Someone is at the PC, and Windows says that a message is welcome: no game, film, presentation or quiet time.</summary>
        public static bool Welcome
        {
            get
            {
                var i = new Input { Size = 8 }; int state;
                if (GetLastInputInfo(ref i) && unchecked((uint)Environment.TickCount - i.Time) > 5 * 60 * 1000) return false;
                return SHQueryUserNotificationState(out state) == 0 && state == 5;
            }
        }

        public static bool FullScreen { get { int state; return SHQueryUserNotificationState(out state) == 0 && state == 3; } }

        /// <summary>The first one named is the average since it began. Is it still the one?</summary>
        public static bool Still(Slowdown d, Program p)
        {
            double v = d.Who[0].Value; return d.Kind == Strain.Cpu ? p.Cpu >= v / 2 : d.Kind == Strain.Disk ? p.IoRate >= v / 4 : p.Memory >= v / 2;
        }

        /// <summary>Its window is in front, or it runs in the terminal that is.</summary>
        public static bool InUse(Program p, Snapshot snap)
        {
            var h = GetForegroundWindow(); if (h == IntPtr.Zero) return false;
            uint id; Native.GetWindowThreadProcessId(h, out id); return InUse(p, snap, h, (int)id);
        }
        internal static bool InUse(Program p, Snapshot snap, IntPtr h, int front)
        {
            if (p.Procs.Exists(x => x.Pid == front)) return true;
            foreach (var w in p.Windows) if (w.Handle == h) return true;   // a Store app: Windows itself owns the frame around it
            var f = snap.Programs.Find(g => g.Procs.Exists(x => x.Pid == front));
            if (f == null || f.IsShell || f.Section == Section.Windows) return false;   // Explorer started nearly everything
            foreach (var x in p.Procs)
            {
                Proc q = x, up;
                for (int i = 0; i < 16 && snap.ByPid.TryGetValue(q.ParentPid, out up) && up.CreateTime <= q.CreateTime; i++) { if (up.Pid == front) return true; q = up; }
            }
            return false;
        }
    }
}
