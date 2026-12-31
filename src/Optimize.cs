using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Tmn
{
    /// <summary>A Windows service that runs right now.</summary>
    public sealed class RunningService { public string Name, Display; public int Pid; public bool CanStop; public Zone Zone; }

    /// <summary>Something that could make room for the programs someone needs now.</summary>
    public sealed class Candidate
    {
        public string Key, Name, Why;
        public Program Program;            // null for a service of Windows itself
        public List<Proc> Procs = new List<Proc>();                       // what is closed. Its services are stopped, never killed
        public List<RunningService> Services = new List<RunningService>();
        public bool Suggested;             // what TMN would do by itself
        public bool Blocked;               // can't be closed from here at all
        public long Memory; public double Cpu;
    }

    /// <summary>Decides what the chosen programs don't need. When it can't tell, it leaves the program open and says why.</summary>
    public static class Optimizer
    {
        public const long Heavy = 50L << 20;
        private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static Regex R(string s) { return new Regex(s, Loose); }

        internal static readonly Regex Guards = R(@"avast|\bavg\b|bitdefender|\beset\b|kaspersky|mcafee|norton|gen digital|symantec|malwarebytes|sophos|trend micro|f-secure|withsecure|crowdstrike|sentinelone|webroot|avira|panda security|check point|palo alto|easyanticheat|easy anti-cheat|battleye|riot vanguard|faceit");
        private static readonly Regex GuardFiles = R(@"^(easyanticheat.*|beservice.*|vgc|vgtray|faceit.*)\.exe$");
        private static readonly Regex Hardware = R(@"msi co\b|rivatuner|afterburner|fan ?control|throttlestop|voicemeeter|vb-audio|creative tech|signalrgb|openrgb|nzxt|huion|xp-?pen|samsung|realtek|nvidia|advanced micro devices|\bamd\b|\bintel\b|synaptics|\belan\b|elantech|logitech|\blogi\b|razer|corsair|steelseries|dolby|\bdts\b|a-volute|nahimic|wacom|waves audio|conexant|qualcomm|mediatek|lenovo|\bdell\b|\bhp inc|hewlett|asus|\bacer\b|micro-star|gigabyte|elgato|focusrite|displaylink");
        private static readonly Regex Launchers = R(@"^(steam|steamwebhelper|epicgameslauncher|epicwebhelper|battle\.net|agent|eadesktop|eabackgroundservice|origin|upc|ubisoftconnect|uplaywebcore|galaxyclient|riotclient.*|rockstar.*launcher|launcher|xboxpcapp|gamingservices|playnite.*|minecraftlauncher|robloxplayerlauncher)\.exe$");
        private static readonly Regex Backups = R(@"macrium|acronis|backblaze|veeam|carbonite|duplicati|crashplan|backup");
        private static readonly Regex Firefoxes = R(@"^(firefox|librewolf|waterfox|floorp|zen)\.exe$");
        /// <summary>false while TMN has admin rights: then Windows opens programs again without telling them anything.</summary>
        public static bool TabsReturn = true;
        private static readonly Regex Sync = R(@"^(onedrive|dropbox|googledrivefs|icloud.*|megasync|nextcloud|owncloud|pcloud|syncthing|box|protondrive)\.exe$");
        private static readonly Regex Vpn = R(@"vpn|surfshark|windscribe|cyberghost|^pia-|privateinternetaccess|forticlient|fortitray|zscaler|zsatray|clash|v2ray|xray|sing-box|nekoray|shadowsocks|outline|psiphon|adguard|hamachi|globalprotect|pangpa|openconnect|proton\.?vpn|^(wireguard|tailscale.*|zerotier.*|cloudflare warp|warp-svc|nordlayer|mullvad.*)\.exe$");
        private static readonly Regex Remote = R(@"^(teamviewer.*|anydesk|parsecd|rustdesk|sunshine|remoting_host|splashtop.*)\.exe$");
        private static readonly Regex Helping = R(@"^(nvda|jfw|autohotkey.*|zoomtext.*|1password.*|bitwarden|keepass.*|lastpass.*|dashlane.*|keeper.*|nordpass|roboform.*|protonpass|enpass|powertoys.*|f\.lux|flux)\.exe$");
        private static readonly Regex Terminals = R(@"^(windowsterminal|alacritty|wezterm.*|mintty|putty|kitty|tabby|docker desktop|com\.docker.*|vmware-vmx|vmware|virtualbox.*|vmmem.*)\.exe$");
        private static readonly Regex Installing = R(@"setup|^msiexec|^install|installer\.exe$|uninst");
        private static readonly Regex Updating = R(@"updat(e|er|ing)\b|update service|updater");
        public static readonly Regex Chromium = R(@"^(chrome|msedge|brave|vivaldi|opera)\.exe$");

        /// <summary>Services of Windows that use a lot and that nothing needs to be there all the time. They are stopped, not switched off.</summary>
        internal static readonly Dictionary<string, string> Spare = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "WSearch", L.T("Lists your files so that searching is fast. Searching is slower until it runs again.") },
            { "SysMain", L.T("Loads programs you often use before you open them. They may open a little slower until it runs again.") },
            { "DiagTrack", L.T("Sends usage data to Microsoft.") }
        };

        /// <param name="links">pairs of processes that talk to each other on this PC</param>
        /// <param name="recording">processes that use the microphone or camera now</param>
        /// <param name="mayClose">false when Windows wouldn't let TMN close it</param>
        public static List<Candidate> Plan(Snapshot snap, ICollection<string> chosen, List<RunningService> services, List<KeyValuePair<int, int>> links, Func<Program, bool> recording, Func<Proc, bool> mayClose)
        {
            var res = new List<Candidate>();
            var needed = snap.Programs.Where(p => chosen.Contains(p.Key)).ToList();
            if (needed.Count == 0) return res;
            var tied = Tied(snap, needed, links);
            var byPid = services.ToLookup(s => s.Pid);
            foreach (var p in snap.Programs)
            {
                if (chosen.Contains(p.Key) || p.IsSelf || p.IsShell || p.Section == Section.Windows || p.Safety != Safety.Free || p.Frozen || p.Main == null || !p.Procs.TrueForAll(Killer.MayTouch)) continue;
                if (p.Memory < Heavy && p.Cpu < 1 && p.Gpu < 1 && p.IoRate < 1e6) continue;   // closing it would change nothing
                string about = p.Publisher + " " + p.Name;
                if (Guards.IsMatch(about) || p.Procs.Exists(x => GuardFiles.IsMatch(x.Name))) continue;
                var c = new Candidate { Key = p.Key, Name = p.Name, Program = p, Memory = p.Memory, Cpu = p.Cpu };
                foreach (var proc in p.Procs) if (byPid.Contains(proc.Pid)) c.Services.AddRange(byPid[proc.Pid]); else c.Procs.Add(proc);
                if (c.Services.Exists(s => s.Zone != Zone.Programs)) continue;
                if (c.Procs.Count == 0 && c.Services.Exists(s => !s.CanStop)) continue;
                if (c.Procs.Count > 0) c.Services.RemoveAll(s => !s.CanStop);
                Judge(c, p, needed, tied, recording, mayClose);
                res.Add(c);
            }
            foreach (var s in services)
            {
                string what; Proc host;
                if (!Spare.TryGetValue(s.Name, out what) || !s.CanStop || byPid[s.Pid].Count() != 1 || !snap.ByPid.TryGetValue(s.Pid, out host) || host.PrivateBytes < Heavy && host.Cpu < 1) continue;
                res.Add(new Candidate { Key = "svc|" + s.Name, Name = s.Display, Why = what, Services = { s }, Suggested = true, Memory = host.PrivateBytes, Cpu = host.Cpu });
            }
            return res.OrderByDescending(c => c.Suggested).ThenByDescending(c => c.Memory).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static void Judge(Candidate c, Program p, List<Program> needed, Dictionary<string, string> tied, Func<Program, bool> recording, Func<Proc, bool> mayClose)
        {
            string s; string file = p.Main.Name;
            if (c.Procs.Exists(x => !mayClose(x))) { c.Blocked = true; c.Why = L.T("Runs with admin rights, so TMN can\u2019t ask it to close. Reopen TMN with admin rights to include it."); return; }
            if (tied.TryGetValue(p.Key, out s)) { c.Why = s; return; }
            if (p.UnsavedTitle != null) { c.Why = L.T("Has unsaved changes."); return; }
            if (recording(p)) { c.Why = L.T("Uses your microphone or camera right now."); return; }
            if (p.Procs.Exists(x => Installing.IsMatch(x.Name))) { c.Why = L.T("May be installing something."); return; }
            if (p.Separate > 1 || Grouper.RunsScripts(file) || p.Procs.Exists(x => Terminals.IsMatch(x.Name)) || c.Procs.Count > 0 && !p.Windows.Any() && IsCommandLine(p.Path)) { c.Why = L.T("May be in the middle of a job, and closing it would cut that off."); return; }
            if (p.IoRate > 5e6) { c.Why = L.T("Is busy with files right now."); return; }
            var maker = p.Publisher.Length == 0 || p.Publisher.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) ? null : needed.Find(n => string.Equals(n.Publisher, p.Publisher, StringComparison.OrdinalIgnoreCase));
            if (maker != null) { c.Why = L.F("From the same maker as {0}, which may need it.", maker.Name); return; }
            if (p.Procs.Exists(x => Launchers.IsMatch(x.Name))) { c.Why = L.T("A game may need it to run or to save online."); return; }
            if (Hardware.IsMatch(p.Publisher + " " + p.Name)) { c.Why = L.T("Belongs to your hardware. Something like sound, lights or extra keys may stop without it."); return; }
            if (Sync.IsMatch(file)) { c.Why = L.T("Keeps your files in sync. Some of them may only be online."); return; }
            if (Backups.IsMatch(p.Publisher + " " + p.Name)) { c.Why = L.T("Keeps a backup of your files."); return; }
            if (p.Procs.Exists(x => Vpn.IsMatch(x.Name)) || Vpn.IsMatch(p.Name)) { c.Why = L.T("Your internet connection may go through it."); return; }
            if (Remote.IsMatch(file)) { c.Why = L.T("Someone may be connected to this PC through it."); return; }
            if (Helping.IsMatch(file)) { c.Why = L.T("Helps you while you use other programs."); return; }
            if (c.Procs.Count == 0 && !c.Services.TrueForAll(x => Updating.IsMatch(x.Name + " " + x.Display))) { c.Why = L.T("Runs as a service. TMN can\u2019t tell whether something needs it."); return; }
            if (Firefoxes.IsMatch(file)) { c.Why = L.T("TMN can\u2019t get its tabs back. It only opens them again if its own settings say so."); return; }
            if (Chromium.IsMatch(file) && !TabsReturn && p.Windows.Any()) { c.Why = L.T("TMN can\u2019t get its tabs back while TMN runs with admin rights."); return; }
            c.Suggested = true;
            int open = p.Windows.Count();
            c.Why = c.Procs.Count == 0 ? L.T("Looks for updates. That can wait.") : Chromium.IsMatch(file) && open > 0 ? L.T("TMN asks it to open your tabs again afterwards. Private windows and what you typed on a page are lost.")
                : open > 0 ? L.T("It can ask you to save first.") : L.T("Runs in the background, without a window.");
        }

        /// <summary>Made for a command line. Without a window of its own, that is something someone or something started to get a job done.</summary>
        internal static bool IsCommandLine(string path)
        {
            if (path == null) return false;
            try
            {
                using (var f = new FileStream(Identities.OnDisk(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var r = new BinaryReader(f))
                {
                    f.Position = 0x3C; int pe = r.ReadInt32(); f.Position = pe; if (r.ReadInt32() != 0x4550) return false;
                    f.Position = pe + 24 + 68; return r.ReadInt16() == 3;   // the same place in 32-bit and 64-bit programs
                }
            }
            catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; } catch (ArgumentException) { return false; } catch (NotSupportedException) { return false; }
        }

        public const string CameBack = "Was open again within a minute the last time, so closing it gained nothing.", TooSmall = "Closing it gained almost nothing the last time.";
        /// <summary>What turned out to gain nothing isn't suggested again.</summary>
        public static List<Candidate> Learned(List<Candidate> plan, Dictionary<string, bool> futile)
        {
            bool back; foreach (var c in plan) if (c.Suggested && futile.TryGetValue(c.Key, out back)) { c.Suggested = false; c.Why = back ? L.T(CameBack) : L.T(TooSmall); }
            return plan.OrderByDescending(c => c.Suggested).ThenByDescending(c => c.Memory).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Did closing it gain something?</summary>
        /// <param name="now">what it uses again, or null when it is still closed</param>
        /// <returns>null when it did, true when it came back, false when it was too small to matter</returns>
        public static bool? Futile(Use before, Use? now)
        {
            if (now != null && now.Value.Memory * 2 >= before.Memory) return true;
            return before.Memory < Heavy / 2 && before.Cpu < .5 ? false : (bool?)null;
        }

        /// <summary>Who the chosen programs were started by, what they started, and who they talk to.</summary>
        private static Dictionary<string, string> Tied(Snapshot snap, List<Program> needed, List<KeyValuePair<int, int>> links)
        {
            var res = new Dictionary<string, string>(); var home = new Dictionary<int, Program>();
            foreach (var g in snap.Programs) foreach (var p in g.Procs) home[p.Pid] = g;
            Action<Program, string> tie = (g, why) => { if (!needed.Contains(g) && !res.ContainsKey(g.Key)) res[g.Key] = why; };
            foreach (var g in snap.Programs)
                foreach (var p in g.Procs)
                {
                    Proc q = p, up; Program of;
                    for (int i = 0; i < 16 && snap.ByPid.TryGetValue(q.ParentPid, out up) && up != q && up.CreateTime <= q.CreateTime && home.TryGetValue(up.Pid, out of) && !of.IsShell && of.Section != Section.Windows; i++)
                    {
                        if (needed.Contains(g)) tie(of, L.F("Started {0}.", g.Name));
                        else if (needed.Contains(of)) tie(g, L.F("Was started by {0}.", of.Name));
                        q = up;
                    }
                }
            foreach (var l in links)
            {
                Program a, b; if (!home.TryGetValue(l.Key, out a) || !home.TryGetValue(l.Value, out b) || a == b) continue;
                if (needed.Contains(a)) tie(b, L.F("Is connected to {0} right now.", a.Name)); else if (needed.Contains(b)) tie(a, L.F("Is connected to {0} right now.", b.Name));
            }
            return res;
        }

        /// <summary>Would Windows let this TMN close it? Programs with admin rights are out of reach for one without.</summary>
        public static bool MayClose(Proc p)
        {
            int err; IntPtr h = Native.OpenExact(p.Pid, p.CreateTime, Native.PROCESS_TERMINATE, out err);
            if (h == IntPtr.Zero) return err != Native.ERROR_ACCESS_DENIED;
            Native.CloseHandle(h); return true;
        }

        /// <summary>Windows notes for each program when it last let go of the microphone and the camera. Zero means it hasn't.</summary>
        public static Func<Program, bool> Recording()
        {
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var families = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string what in new[] { "microphone", "webcam" })
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + what))
                    {
                        if (k == null) continue;
                        foreach (string n in k.GetSubKeyNames()) if (n != "NonPackaged" && Going(k, n)) families.Add(n);
                        using (var d = k.OpenSubKey("NonPackaged")) if (d != null) foreach (string n in d.GetSubKeyNames()) if (Going(d, n)) files.Add(n.Replace('#', '\\'));
                    }
                }
                catch (System.Security.SecurityException) { } catch (UnauthorizedAccessException) { } catch (IOException) { }
            return p => p.Procs.Exists(x => x.Id.Path != null && files.Contains(x.Id.Path) || x.Id.PackageFamily != null && families.Contains(x.Id.PackageFamily));
        }
        private static bool Going(RegistryKey k, string name)
        {
            using (var a = k.OpenSubKey(name)) { if (a == null) return false; object from = a.GetValue("LastUsedTimeStart"), to = a.GetValue("LastUsedTimeStop"); return from is long && to is long && (long)from != 0 && (long)to == 0; }
        }

        /// <summary>How to open a program again. A browser that had windows is asked for its tabs, in the same profile.</summary>
        public static string ArgsFor(string file, string args, bool hadWindow)
        {
            if (!hadWindow || !Chromium.IsMatch(file)) return args;
            var keep = Regex.Matches(args, "\"--(user-data-dir|profile-directory)=[^\"]*\"|--(user-data-dir|profile-directory)=(\"[^\"]*\"|\\S+)", RegexOptions.IgnoreCase).Cast<Match>().Select(m => m.Value);
            return string.Join(" ", keep.Concat(new[] { "--restore-last-session" }));
        }
    }

    public sealed class ClosedProgram
    {
        public string Key, Name, AppId, Path, Args;
        internal bool Judged;   // whether closing it gained anything is known by now
        internal DateTime At;   // UTC. A look at the PC from before that says nothing about it

        /// <summary>Is the program itself there again? A service of the same program that kept running all along doesn't count.</summary>
        public bool Runs(Snapshot s)
        {
            if (s == null || s.When.ToUniversalTime() <= At) return false;
            var p = s.Programs.Find(x => x.Key == Key); if (p == null) return false;
            return Path == null ? p.Windows.Any() : p.Procs.Exists(x => string.Equals(x.Id.Path, Path, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>What the mode closed and stopped, and what the person decided. Kept in a file, so everything can still be brought back
    /// after TMN or the PC was restarted.</summary>
    public sealed class Mode
    {
        private readonly string _file;
        public bool On { get { return Since != DateTime.MinValue; } }
        public DateTime Since = DateTime.MinValue;       // UTC
        public readonly List<KeyValuePair<string, string>> For = new List<KeyValuePair<string, string>>();   // key, name
        public readonly List<ClosedProgram> Closed = new List<ClosedProgram>();
        public readonly List<KeyValuePair<string, string>> Stopped = new List<KeyValuePair<string, string>>();   // services: name, what it is called
        public readonly Dictionary<string, bool> Choices = new Dictionary<string, bool>();
        public readonly List<string> Last = new List<string>();   // what was chosen the last time
        public bool BackByItself;
        public readonly List<Setup> Setups = new List<Setup>();
        public readonly Dictionary<string, bool> Futile = new Dictionary<string, bool>();   // see Optimizer.Futile
        public readonly Dictionary<string, Use> Used = new Dictionary<string, Use>();       // what each closed program and stopped service ("svc|" and its name) used
        public readonly HashSet<string> Returned = new HashSet<string>();                  // was open again soon after
        public string SetupName = "";    // the setup that started this by itself
        public string Said = "";     // what the whole PC gained
        public bool BackNow;         // for this time: bring everything back when it is over
        /// <summary>What is free now because of it: only what is still closed counts.</summary>
        public Use Gained
        {
            get
            {
                var g = new Use(); Use u;
                foreach (string k in Closed.Select(c => c.Key).Concat(Stopped.Select(s => "svc|" + s.Key))) if (!Returned.Contains(k) && Used.TryGetValue(k, out u)) { g.Memory += u.Memory; g.Cpu += u.Cpu; }
                return g;
            }
        }
        public bool Over;            // finished, but something is still closed or stopped
        public bool Restarted;       // the PC was restarted since: nobody is in the middle of anything now

        public Mode(string file) { _file = file; Load(); }

        public void Begin(IEnumerable<KeyValuePair<string, string>> chosen, string setup = "")
        {
            For.Clear(); For.AddRange(chosen); if (setup.Length == 0) { Last.Clear(); Last.AddRange(For.Select(f => f.Key)); }
            SetupName = setup; BackNow = setup.Length > 0 || BackByItself; Said = ""; Used.Clear(); Returned.Clear(); Over = Restarted = false; Since = DateTime.UtcNow; Save();
        }
        public void Add(ClosedProgram c) { c.At = DateTime.UtcNow; Closed.RemoveAll(x => x.Key == c.Key); Closed.Add(c); Save(); }
        public void End() { For.Clear(); Closed.Clear(); Stopped.Clear(); Used.Clear(); Returned.Clear(); SetupName = Said = ""; BackNow = false; Since = DateTime.MinValue; Over = Restarted = false; Save(); }
        public string Names { get { return Fmt.Join(For.Select(f => f.Value).ToList()); } }

        private static string None(string s) { return s.Length > 0 ? s : null; }

        private void Load()
        {
            string[] lines; bool now = false; if (_file == null) return;
            try { lines = File.ReadAllLines(_file); } catch (IOException) { return; } catch (UnauthorizedAccessException) { return; }
            foreach (string line in lines)
            {
                var v = line.Split('\t'); long t;
                if (v[0] == "on" && v.Length >= 2 && long.TryParse(v[1], NumberStyles.None, CultureInfo.InvariantCulture, out t) && t > 0 && t < DateTime.MaxValue.Ticks) Since = new DateTime(t, DateTimeKind.Utc);
                else if (v[0] == "over") Over = true;
                else if (v[0] == "for" && v.Length >= 3) For.Add(new KeyValuePair<string, string>(v[1], v[2]));
                else if (v[0] == "closed" && v.Length >= 6) Closed.Add(new ClosedProgram { Key = v[1], Name = v[2], AppId = None(v[3]), Path = None(v[4]), Args = v[5] });
                else if (v[0] == "stopped" && v.Length >= 3) Stopped.Add(new KeyValuePair<string, string>(v[1], v[2]));
                else if (v[0] == "choice" && v.Length >= 3) Choices[v[1]] = v[2] == "1";
                else if (v[0] == "setup" && v.Length >= 5) { var s = new Setup { Name = v[1], Auto = v[2] == "1" }; for (int i = 3; i + 1 < v.Length; i += 2) s.For.Add(new KeyValuePair<string, string>(v[i], v[i + 1])); Setups.Add(s); }
                else if (v[0] == "futile" && v.Length >= 3) Futile[v[1]] = v[2] == "1";
                else if (v[0] == "used" && v.Length >= 5) { Use u; if (long.TryParse(v[2], NumberStyles.None, CultureInfo.InvariantCulture, out u.Memory) & double.TryParse(v[3], NumberStyles.Float, CultureInfo.InvariantCulture, out u.Cpu)) { Used[v[1]] = u; if (v[4] == "1") Returned.Add(v[1]); } }
                else if (v[0] == "now" && v.Length >= 4) { BackNow = v[1] == "1"; SetupName = v[2]; Said = v[3]; now = true; }
                else if (v[0] == "last" && v.Length >= 2) Last.Add(v[1]);
                else if (v[0] == "back" && v.Length >= 2) BackByItself = v[1] == "1";
            }
            if (!now) BackNow = BackByItself;   // written by an older TMN
            // Nothing about a service was changed but that it was stopped, so Windows started them all again with the PC.
            if (On && Since < DateTime.UtcNow.AddMilliseconds(-(double)Native.GetTickCount64())) { Stopped.Clear(); Restarted = true; }
            if (On && (For.Count == 0 || Closed.Count + Stopped.Count == 0)) End();
        }

        public void Save()
        {
            if (_file == null) return;
            var l = new List<string> { "TMN optimize 1", "back\t" + (BackByItself ? 1 : 0) };
            if (On) l.Add("on\t" + Since.Ticks.ToString(CultureInfo.InvariantCulture));
            if (Over) l.Add("over");
            if (On) l.Add("now\t" + (BackNow ? 1 : 0) + "\t" + Fmt.Line(SetupName) + "\t" + Fmt.Line(Said));
            l.AddRange(Used.Select(u => "used\t" + u.Key + "\t" + u.Value.Memory.ToString(CultureInfo.InvariantCulture) + "\t" + u.Value.Cpu.ToString("0.0", CultureInfo.InvariantCulture) + "\t" + (Returned.Contains(u.Key) ? 1 : 0)));
            l.AddRange(Setups.Select(s => "setup\t" + Fmt.Line(s.Name) + "\t" + (s.Auto ? 1 : 0) + "\t" + string.Join("\t", s.For.Select(f => f.Key + "\t" + Fmt.Line(f.Value)))));
            l.AddRange(Futile.Select(f => "futile\t" + f.Key + "\t" + (f.Value ? 1 : 0)));
            l.AddRange(For.Select(f => "for\t" + f.Key + "\t" + Fmt.Line(f.Value)));
            l.AddRange(Closed.Select(c => string.Join("\t", new[] { "closed", c.Key, Fmt.Line(c.Name), Fmt.Line(c.AppId), Fmt.Line(c.Path), Fmt.Line(c.Args) })));
            l.AddRange(Stopped.Select(s => "stopped\t" + s.Key + "\t" + Fmt.Line(s.Value)));
            l.AddRange(Last.Select(k => "last\t" + k));
            l.AddRange(Choices.Select(c => "choice\t" + c.Key + "\t" + (c.Value ? 1 : 0)));
            try { Disk.Write(_file, string.Join("\r\n", l) + "\r\n"); } catch (IOException e) { Log.Write(e); } catch (UnauthorizedAccessException e) { Log.Write(e); }
        }
    }

    /// <summary>Stopping and starting services. Whether and when Windows starts them by itself is never changed.</summary>
    internal static class ServiceControl
    {
        public static List<RunningService> Running()
        {
            var res = new List<RunningService>();
            Services.Each(Services.Programs, (s, name, display) =>
            {
                if (s.ProcessId != 0) res.Add(new RunningService { Name = name, Display = display, Pid = (int)s.ProcessId, CanStop = (s.ControlsAccepted & 1) != 0, Zone = Startup.ZoneOfService(name) });
            });
            return res;
        }

        /// <summary>The admin helper refuses anything else, whoever asks.</summary>
        internal static bool Allowed(string name)
        {
            string about; return Optimizer.Spare.ContainsKey(name) || Startup.ZoneOfService(name, out about) == Zone.Programs && !Optimizer.Guards.IsMatch(about);
        }

        public const int Answer = 1000, Most = 16;   // the helper's exit code is this plus one bit for each service it changed

        /// <returns>one bit for each service that this changed</returns>
        public static int Set(IList<string> names, bool run)
        {
            int done = 0; if (Killer.Limited) return 0;
            for (int i = 0; i < names.Count && i < Most; i++) try { if (Allowed(names[i]) && One(names[i], run)) done |= 1 << i; } catch (Win32Exception e) { Log.Write(e); }
            return done;
        }

        private static bool One(string name, bool run)
        {
            IntPtr m = Native.OpenSCManager(null, null, 1), s = IntPtr.Zero; if (m == IntPtr.Zero) throw new Win32Exception();
            try
            {
                s = OpenServiceW(m, name, 4u | (run ? 0x10u : 0x20u)); if (s == IntPtr.Zero) throw new Win32Exception();
                var st = new Status(); int want = run ? 4 : 1;
                if (QueryServiceStatus(s, ref st) && st.State == want) return run;   // stopped already, but not by TMN, so TMN won't start it later either
                // Refused when another service that is running needs it. Then it stays.
                if (!(run ? StartServiceW(s, 0, IntPtr.Zero) : ControlService(s, 1, ref st)) && Marshal.GetLastWin32Error() != 1056) throw new Win32Exception();
                for (int i = 0; i < 75; i++) { if (QueryServiceStatus(s, ref st) && st.State == want) return true; Thread.Sleep(200); }
                return st.State == (run ? 2 : 3);   // slow, but on its way
            }
            finally { if (s != IntPtr.Zero) Native.CloseServiceHandle(s); Native.CloseServiceHandle(m); }
        }

        [StructLayout(LayoutKind.Sequential)] private struct Status { public int Type, State, Accepts, Exit, Specific, Check, Wait; }
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenServiceW(IntPtr m, string name, uint access);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool QueryServiceStatus(IntPtr s, ref Status st);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool ControlService(IntPtr s, int control, ref Status st);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool StartServiceW(IntPtr s, int n, IntPtr args);
    }
}
