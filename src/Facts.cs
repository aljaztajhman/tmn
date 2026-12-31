using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Tmn
{
    /// <summary>Something worth knowing when the PC feels slow although nothing is busy.</summary>
    public sealed class Fact
    {
        public string Title { get; set; }
        public string Why { get; set; }
        public string Action { get; set; }   // the words on the button, or null
        public string Go;                    // a page of Windows' settings, or "earlier" for TMN's own list
        public bool Can { get { return Action != null; } }
    }

    /// <summary>What was read about this PC. Null or below zero is "Windows didn't say", and then nothing is said about it.</summary>
    public sealed class PcFacts
    {
        public string Drive = "C:";
        public long Free = -1, Size = -1;
        public TimeSpan? Uptime;
        public bool? Saver, UpdateWaits; public bool NoBattery;

        [StructLayout(LayoutKind.Sequential)] private struct Power { public byte Line, Battery, Percent, Saver; public int Left, Full; }
        [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out Power p);

        /// <summary>A handful of cheap questions to Windows. None needs admin rights, wakes a disk or leaves the PC.</summary>
        public static PcFacts Read()
        {
            string test = Environment.GetEnvironmentVariable("TMN_FACTS"); if (test != null) return Parse(test);
            var f = new PcFacts { Uptime = TimeSpan.FromMilliseconds(Native.GetTickCount64()) };
            try
            {
                f.Drive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).TrimEnd('\\');
                var d = new DriveInfo(f.Drive); f.Free = d.AvailableFreeSpace; f.Size = d.TotalSize;
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { } catch (ArgumentException) { }
            Power p; if (GetSystemPowerStatus(out p)) { f.Saver = p.Saver == 1; f.NoBattery = p.Battery == 128; }
            try
            {
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default))
                using (var k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")) f.UpdateWaits = k != null;
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { } catch (System.Security.SecurityException) { }
            return f;
        }

        /// <summary>Tests: "free=2e9;size=5e11;days=23;saver=1;update=1".</summary>
        internal static PcFacts Parse(string s)
        {
            var f = new PcFacts();
            foreach (var part in s.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('='); double v = double.Parse(kv[1], CultureInfo.InvariantCulture);
                if (kv[0] == "free") f.Free = (long)v; else if (kv[0] == "size") f.Size = (long)v; else if (kv[0] == "days") f.Uptime = TimeSpan.FromDays(v);
                else if (kv[0] == "saver") f.Saver = v > 0; else if (kv[0] == "nobattery") f.NoBattery = v > 0; else if (kv[0] == "update") f.UpdateWaits = v > 0;
            }
            return f;
        }

        public bool DiskFull { get { return Free >= 0 && Size > 0 && Free < 15e9 && Free < Size * .15; } }
        public bool LongOn { get { return Uptime != null && Uptime.Value.TotalDays >= 14; } }

        /// <summary>Only what stands out, the most telling first.</summary>
        public List<Fact> Worth(List<Slowdown> past, DateTime utc)
        {
            var res = new List<Fact>();
            if (DiskFull) res.Add(new Fact { Title = L.F("Drive {0} is almost full", Drive), Why = L.F("{0} of {1} is free. Windows needs room there to work and to update.", Fmt.Bytes(Free), Fmt.Bytes(Size)), Action = L.T("See what takes up space"), Go = "ms-settings:storagesense" });
            if (LongOn || UpdateWaits == true)
                res.Add(new Fact
                {
                    Title = LongOn ? L.F("Windows hasn\u2019t restarted for {0}", L.N((int)Uptime.Value.TotalDays, "day", "days")) : L.T("Windows is waiting for a restart"),
                    Why = (UpdateWaits == true ? L.T("It has an update to finish.") + " " : "") + L.T("Choosing Restart often helps. Shutting down may not count, because Windows can save its state and pick it up again."),
                    Action = UpdateWaits == true ? L.T("Open Windows Update") : null, Go = "ms-settings:windowsupdate"
                });
            if (Saver == true && NoBattery) res.Add(new Fact { Title = L.T("Energy saver is on"), Why = L.T("Windows holds the PC back to use less power."), Action = L.T("Power settings"), Go = "ms-settings:powersleep" });
            else if (Saver == true) res.Add(new Fact { Title = L.T("Battery saver is on"), Why = L.T("Windows holds the PC back to make the battery last longer."), Action = L.T("Battery settings"), Go = "ms-settings:batterysaver" });
            int full = 0; var by = new Dictionary<string, int>();
            foreach (var d in past)
            {
                if (d.Kind != Strain.Memory || d.Going || d.To < utc.AddDays(-7)) continue;
                full++; if (d.Who.Count > 0) { int n; by.TryGetValue(d.Who[0].Name, out n); by[d.Who[0].Name] = n + 1; }
            }
            if (full >= 2)
            {
                string who = null; int most = 0; foreach (var kv in by) if (kv.Value > most) { who = kv.Key; most = kv.Value; }
                res.Add(new Fact { Title = L.F("Memory was almost full {0} times in the last 7 days", full), Why = (most * 2 > full ? (most == full ? L.F("{0} used the most every time.", who) : L.F("{0} used the most {1} of those times.", who, most)) + " " : "") + L.T("Keeping fewer programs open helps."), Action = L.T("See when"), Go = "earlier" });
            }
            return res;
        }

        /// <summary>When nothing stands out: what was looked at, and what TMN can't see. Only names what Windows really told us.</summary>
        public string Fine
        {
            get
            {
                var ok = new List<string>();
                if (Free >= 0 && Size > 0 && !DiskFull) ok.Add(L.F("free space on {0}", Drive)); if (Uptime != null && !LongOn && UpdateWaits != true) ok.Add(L.T("the time since the last restart")); if (Saver == false && !NoBattery) ok.Add(L.T("battery saver"));
                return (ok.Count == 0 ? "" : L.F("TMN also checked {0}. Nothing stands out.", Fmt.Join(ok)) + " ") + L.T("If only one program or website is slow, the cause is probably there or in the internet connection, which TMN doesn\u2019t test.");
            }
        }
    }
}
