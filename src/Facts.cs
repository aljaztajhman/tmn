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
            if (DiskFull) res.Add(new Fact { Title = "Drive " + Drive + " is almost full", Why = Fmt.Bytes(Free) + " of " + Fmt.Bytes(Size) + " is free. Windows needs room there to work and to update.", Action = "See what takes up space", Go = "ms-settings:storagesense" });
            if (LongOn || UpdateWaits == true)
                res.Add(new Fact
                {
                    Title = LongOn ? "Windows hasn\u2019t restarted for " + (int)Uptime.Value.TotalDays + " days" : "Windows is waiting for a restart",
                    Why = (UpdateWaits == true ? "It has an update to finish. " : "") + "Choosing Restart often helps. Shutting down may not count, because Windows can save its state and pick it up again.",
                    Action = UpdateWaits == true ? "Open Windows Update" : null, Go = "ms-settings:windowsupdate"
                });
            if (Saver == true && NoBattery) res.Add(new Fact { Title = "Energy saver is on", Why = "Windows holds the PC back to use less power.", Action = "Power settings", Go = "ms-settings:powersleep" });
            else if (Saver == true) res.Add(new Fact { Title = "Battery saver is on", Why = "Windows holds the PC back to make the battery last longer.", Action = "Battery settings", Go = "ms-settings:batterysaver" });
            int full = 0; var by = new Dictionary<string, int>();
            foreach (var d in past)
            {
                if (d.Kind != Strain.Memory || d.Going || d.To < utc.AddDays(-7)) continue;
                full++; if (d.Who.Count > 0) { int n; by.TryGetValue(d.Who[0].Name, out n); by[d.Who[0].Name] = n + 1; }
            }
            if (full >= 2)
            {
                string who = null; int most = 0; foreach (var kv in by) if (kv.Value > most) { who = kv.Key; most = kv.Value; }
                res.Add(new Fact { Title = "Memory was almost full " + full + " times in the last 7 days", Why = (most * 2 > full ? who + " used the most " + (most == full ? "every time" : most + " of those times") + ". " : "") + "Keeping fewer programs open helps.", Action = "See when", Go = "earlier" });
            }
            return res;
        }

        /// <summary>When nothing stands out: what was looked at, and what TMN can't see. Only names what Windows really told us.</summary>
        public string Fine
        {
            get
            {
                var ok = new List<string>();
                if (Free >= 0 && Size > 0 && !DiskFull) ok.Add("free space on " + Drive); if (Uptime != null && !LongOn && UpdateWaits != true) ok.Add("the time since the last restart"); if (Saver == false && !NoBattery) ok.Add("battery saver");
                string s = ok.Count == 0 ? "" : "TMN also checked " + Fmt.Join(ok) + ". Nothing stands out. ";
                return s + "If only one program or website is slow, the cause is probably there or in the internet connection, which TMN doesn\u2019t test.";
            }
        }
    }
}
