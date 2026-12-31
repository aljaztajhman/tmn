using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Tmn
{
    /// <summary>What one startup program cost during a sign-in.</summary>
    public sealed class SignInCost
    {
        public double Cpu;          // seconds of processor time
        public long Bytes;          // read and written
        public double After;        // seconds between signing in and its start
        public int Processes;
        public string Name, By;     // only for what is on no list: what it is and what started it
    }

    /// <summary>Finds the moment from which the PC was free to use: ten seconds in a row in which neither the processor nor the disk was busy.</summary>
    public sealed class CalmWatch
    {
        private double _since = -1, _last = -1;
        public double Ready { get; private set; }   // seconds after signing in. 0: not yet
        public void Add(double at, double cpu, double disk)
        {
            if (Ready > 0) return;
            if (cpu >= 30 || disk >= 50 || _last >= 0 && at - _last > 8) { _since = -1; _last = at; return; }
            // A look tells about the time before it, so the calm began at the look before.
            if (_since < 0) _since = _last < 0 ? at : _last;
            _last = at; if (at - _since >= 10) Ready = Math.Max(1, _since);
        }
    }

    /// <summary>
    /// Windows measures sign-ins too, but shows that only to admins. So TMN measures one itself: during the first five minutes it adds up
    /// what every startup program, and the processes it started, used in the first minute of its life. Windows counts that from each process's own start, so
    /// nothing is lost when TMN comes a little later. Only a program that is already gone before TMN starts can be missed.
    /// </summary>
    public sealed class SignInRecord
    {
        public const int Seconds = 300;       // delayed services come about two minutes after Windows starts
        private const int First = 60;         // what a program does later is use, not starting
        public DateTime SignedIn;
        public Dictionary<string, SignInCost> Items = new Dictionary<string, SignInCost>();   // by StartupGroup.Key, or "seen|" and a file

        public double Ready;       // seconds after signing in until the PC was calm. 0: it wasn't within the measured time, or it isn't known
        public bool Timed, Cold;   // Cold: Windows itself had just started
        public List<string> On = new List<string>();   // the programs that were switched on

        /// <summary>Can the two tell what switching programs on or off did?</summary>
        public bool Comparable(SignInRecord before) { return before != null && Timed && before.Timed && Cold == before.Cold && !new HashSet<string>(On).SetEquals(before.On); }

        /// <summary>One sentence on what changed since then. Two sign-ins are never quite the same, so a few seconds are nothing.</summary>
        public string Against(SignInRecord before, Func<double, string> time)
        {
            if (!Comparable(before) || Ready <= 0 && before.Ready <= 0) return "";
            if (before.Ready <= 0) return L.F("Ready {0} after you sign in. Before, it was still busy after five minutes.", time(Ready));
            if (Ready <= 0) return L.F("Still busy after five minutes. Before, it was ready after {0}.", time(before.Ready));
            double d = before.Ready - Ready; string now = time(Ready), by = time(Math.Abs(d));
            return Math.Abs(d) < 5 ? L.F("Ready {0} after you sign in, about as fast as before", now) : L.F(d > 0 ? "Ready {0} after you sign in, {1} sooner than before" : "Ready {0} after you sign in, {1} later than before", now, by);
        }

        // ------------------------------------------------------------------ measuring
        public static SignInRecord Measure(DateTime signedIn, int seconds, Func<List<StartupGroup>> groups, Func<bool> stop)
        {
            var seen = new Dictionary<string, Proc>(); var calm = new CalmWatch(); bool first = true;
            using (var sampler = new Sampler())
                while (true)
                {
                    var now = DateTime.Now;
                    // Windows counts from each process's start. What ends in between keeps its last numbers.
                    var look = sampler.Take(); if (!first) calm.Add((now - signedIn).TotalSeconds, look.Stats.Cpu, look.Stats.DiskActive); first = false;
                    foreach (var p in look.ByPid.Values)
                    {
                        string k = p.Pid + "|" + p.CreateTime;
                        if (!seen.ContainsKey(k) || (now - p.Started).TotalSeconds <= First) seen[k] = p;
                    }
                    double left = seconds - (now - signedIn).TotalSeconds;
                    if (left <= 0) break;
                    for (int i = 0; i < 8 && left > 0; i++, left -= .25) { if (stop()) return null; Thread.Sleep(250); }
                }
            // Services start with Windows, a little before the person signs in.
            var boot = DateTime.Now.AddMilliseconds(-(double)Native.GetTickCount64());
            bool cold = (signedIn - boot).TotalMinutes < 10 && boot < signedIn; var all = groups();
            var rec = Attribute(signedIn, cold ? boot : signedIn.AddSeconds(-5), seconds, all, new List<Proc>(seen.Values));
            rec.Timed = true; rec.Ready = calm.Ready; rec.Cold = cold; foreach (var g in all) if (g.Zone == Zone.Programs && g.Items.Exists(i => i.Enabled)) rec.On.Add(g.Key);
            return rec;
        }

        /// <summary>Gives each startup program what it and everything it started has used.</summary>
        internal static SignInRecord Attribute(DateTime signedIn, DateTime from, int seconds, List<StartupGroup> groups, List<Proc> procs)
        {
            var rec = new SignInRecord { SignedIn = signedIn };
            // Older ones are left over from before. Those didn't start now.
            var fresh = procs.FindAll(p => p.CreateTime != 0 && p.Id != null && p.Started >= from && p.Started <= signedIn.AddSeconds(seconds + 5));
            fresh.Sort((a, b) => a.CreateTime.CompareTo(b.CreateTime));
            var owner = new Dictionary<Proc, string>(); var root = new Dictionary<Proc, DateTime>(); var had = new HashSet<StartupItem>();
            foreach (var p in fresh)
            {
                string key = null, by = null, name = null, again = null; DateTime began = p.Started;
                // Each way to start opens its program once. The same program again was opened by hand, or by the first one.
                foreach (var x in groups)
                {
                    var ways = x.Items.FindAll(i => i.Enabled && IsFrom(i, p)); if (ways.Count == 0) continue;
                    var way = ways.Find(i => !had.Contains(i)); if (way == null) { again = x.Key; continue; }
                    had.Add(way); key = x.Key; break;
                }
                if (key == null)
                {
                    // Not on the list itself, but started by something that is. A parent is always older than its child;
                    // a younger one only has the same number by coincidence.
                    Proc parent = null;
                    foreach (var q in procs) if (q.Pid == p.ParentPid && q.CreateTime <= p.CreateTime && q != p && (parent == null || q.CreateTime > parent.CreateTime)) parent = q;
                    if (parent != null && owner.TryGetValue(parent, out key) && root.TryGetValue(parent, out began) && (p.Started - began).TotalSeconds > First) key = ByHand;   // by then it is being used
                    // What Explorer starts, and isn't on a list, was opened by hand, and so was everything it starts in turn.
                    if (key == null && parent != null && parent.Name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) key = ByHand;
                    if (key == null) key = again;   // Windows started it once more, as it does with a service that stopped
                    // On no list at all, and a part of Windows opened it: worth telling.
                    if (key == null && p.Id.Path != null && !p.Id.InWindowsDir && p.Id.PackageFamily == null && parent != null && parent.Id != null && parent.Id.InWindowsDir && !p.Id.Path.Equals(Own, StringComparison.OrdinalIgnoreCase))
                    { key = "seen|" + p.Id.Path; by = parent.Id != null && parent.Id.Description.Length > 0 ? parent.Id.Description : parent.Name; name = p.Id.Description.Length > 0 ? p.Id.Description : p.Name; }
                }
                if (key == null) continue;
                owner[p] = key; root[p] = began == default(DateTime) ? p.Started : began; if (key == ByHand) continue;
                SignInCost c; if (!rec.Items.TryGetValue(key, out c)) rec.Items[key] = c = new SignInCost { After = (p.Started - signedIn).TotalSeconds, By = by, Name = name };
                c.Cpu += p.CpuTicks / 1e7; c.Bytes += p.IoBytes; c.Processes++;
            }
            return rec;
        }

        private const string ByHand = "";
        private static readonly string Own = Assembly.GetExecutingAssembly().Location;

        /// <summary>Is this process what that startup entry opens?</summary>
        internal static bool IsFrom(StartupItem i, Proc p)
        {
            if (p.Id == null) return false;
            if (i.AppId != null) return p.Id.PackageFamily != null && i.AppId.StartsWith(p.Id.PackageFamily + "!", StringComparison.OrdinalIgnoreCase);
            if (i.Path == null || p.Id.Path == null) return false;
            string target = i.Target ?? i.Path;
            if (SameFile(target, p.Id.Path)) return !Shared(target) || SameCommand(i.TargetCommand ?? i.Command, p.Id.CommandLine);
            // Many entries start an updater that opens the real program and leaves: "Update.exe --processStart Discord.exe".
            string real = After(i.Command, "--processStart");
            return real != null && p.Name.Equals(Path.GetFileName(real), StringComparison.OrdinalIgnoreCase)
                && p.Id.Path.StartsWith(Path.GetDirectoryName(i.Path) + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Programs that run other things. Sharing one says nothing: the whole command has to match.</summary>
        internal static bool Shared(string path)
        {
            string n = Path.GetFileName(path).ToLowerInvariant(); if (n.Length > 0 && n.IndexOf('.') < 0) n += ".exe";
            return n == "svchost.exe" || n == "dllhost.exe" || n == "rundll32.exe" || n == "cmd.exe" || n == "powershell.exe" || n == "pwsh.exe" || n == "wscript.exe" || n == "cscript.exe" || n == "mshta.exe" || n == "explorer.exe"
                || n == "python.exe" || n == "pythonw.exe" || n == "node.exe" || n == "java.exe" || n == "javaw.exe" || n == "conhost.exe" || n == "msiexec.exe" || n == "regsvr32.exe";
        }
        /// <summary>Scripts and the like: another program runs them, so no process can be called theirs.</summary>
        internal static bool Untold(StartupItem i)
        {
            if (i.AppId != null) return false;
            string f = i.Target ?? i.Path; if (f == null || Shared(f)) return true;
            string end = Path.GetExtension(f); return end.Length > 0 && !end.Equals(".exe", StringComparison.OrdinalIgnoreCase);
        }
        private static bool SameFile(string a, string b)
        {
            // Tasks may name a program without saying where it is.
            if (a.IndexOf('\\') < 0) return (a.IndexOf('.') < 0 ? a + ".exe" : a).Equals(Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);
            return Identities.OnDisk(a).Equals(Identities.OnDisk(b), StringComparison.OrdinalIgnoreCase);
        }
        private static bool SameCommand(string a, string b) { return a != null && b != null && Plain(ArgsOf(a)) == Plain(ArgsOf(b)); }
        /// <summary>The program itself can be written in many ways; what comes after it can't.</summary>
        private static string ArgsOf(string cmd)
        {
            string s = cmd.Trim(); if (s.StartsWith("\"")) { int e = s.IndexOf('"', 1); return e < 0 ? "" : s.Substring(e + 1); }
            int x = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); if (x > 0) return s.Substring(x + 4);
            int sp = s.IndexOf(' '); return sp < 0 ? "" : s.Substring(sp);
        }
        private static string Plain(string s) { return Environment.ExpandEnvironmentVariables(s).Replace("\"", "").Replace(" ", "").ToLowerInvariant(); }
        private static string After(string cmd, string flag)
        {
            int i = cmd == null ? -1 : cmd.IndexOf(flag, StringComparison.OrdinalIgnoreCase); if (i < 0) return null;
            string s = cmd.Substring(i + flag.Length).Trim(' ', '='); if (s.Length == 0) return null;
            if (s[0] == '"') { int e = s.IndexOf('"', 1); return e > 1 ? Startup.Usable(s.Substring(1, e - 1)) : null; }
            int sp = s.IndexOf(' '); return Startup.Usable(sp < 0 ? s : s.Substring(0, sp));
        }

        /// <summary>Where the last measurement is.</summary>
        internal static string FilePath { get { return Path.Combine(Settings.Folder, "signin.txt"); } }

        /// <summary>The last one from before something was switched on or off.</summary>
        internal static string BeforePath { get { return Path.Combine(Settings.Folder, "signin-before.txt"); } }
        internal void Keep()
        {
            var old = Load(FilePath); if (Comparable(old)) old.Save(BeforePath);   // the same programs as last time: then the older one from before the change stays
            Save(FilePath);
        }

        /// <summary>Is there a sign-in going on that TMN is early enough for?</summary>
        public static bool Fresh { get { return Since(90); } }
        private static bool Since(int most) { var t = Time(); double s = (DateTime.Now - t).TotalSeconds; return t != DateTime.MinValue && s >= -5 && s < most; }
        private static string OneName { get { return "Local\\TMN-measuring" + Environment.GetEnvironmentVariable("TMN_INSTANCE"); } }
        /// <summary>Is any copy measuring right now?</summary>
        public static bool Busy { get { Mutex m; if (!Mutex.TryOpenExisting(OneName, out m)) return false; m.Dispose(); return true; } }

        /// <summary>Measures this sign-in and keeps the result. Takes minutes; call it from a thread of its own.</summary>
        /// <param name="asked">The person asked for it. On a slow PC Windows gets to it late, and late is better than not at all.</param>
        public static bool Run(Func<bool> stop, bool asked = false)
        {
            try
            {
                if (!Since(asked ? 240 : 90)) return false;
                using (var one = new Mutex(false, OneName))
                {
                    bool mine; try { mine = one.WaitOne(0); } catch (AbandonedMutexException) { mine = true; }
                    if (!mine) return false;   // another copy is at it
                    try { var r = Measure(Time(), Length, Startup.Groups, stop); if (r == null) return false; r.Keep(); return true; }
                    finally { one.ReleaseMutex(); }
                }
            }
            catch (Exception e) { Log.Write(e); return false; }
        }
        /// <summary>The tests can't sign anyone out, so they can say when the sign-in was and use a short one.</summary>
        private static int Length { get { int n; return int.TryParse(Environment.GetEnvironmentVariable("TMN_MEASURE"), out n) ? n : Seconds; } }

        /// <summary>The processes that belong to one startup program right now: what it opened, and what those started.</summary>
        internal static List<Proc> Belonging(StartupGroup g, ICollection<Proc> all)
        {
            var mine = new Dictionary<int, Proc>(); var sorted = new List<Proc>(all); sorted.Sort((a, b) => a.CreateTime.CompareTo(b.CreateTime));
            foreach (var p in sorted)
            {
                Proc parent;
                if (g.Items.Exists(i => IsFrom(i, p)) || mine.TryGetValue(p.ParentPid, out parent) && parent.CreateTime <= p.CreateTime) mine[p.Pid] = p;
            }
            return new List<Proc>(mine.Values);
        }

        // ------------------------------------------------------------------ remembering
        public void Save(string file)
        {
            var inv = CultureInfo.InvariantCulture; var s = new StringBuilder("signin\t" + SignedIn.ToString("s", inv) + "\n");
            if (Timed) s.Append("pc\t").Append(Ready.ToString("0.#", inv)).Append('\t').Append(Cold ? 1 : 0).Append('\n');
            foreach (string k in On) s.Append("on\t").Append(Uri.EscapeDataString(k)).Append('\n');
            foreach (var kv in Items) s.Append(Uri.EscapeDataString(kv.Key)).Append('\t').Append(kv.Value.Cpu.ToString("0.###", inv)).Append('\t').Append(kv.Value.Bytes.ToString(inv)).Append('\t').Append(kv.Value.After.ToString("0.#", inv)).Append('\t').Append(kv.Value.Processes.ToString(inv)).Append('\t').Append(Uri.EscapeDataString(kv.Value.Name ?? "")).Append('\t').Append(Uri.EscapeDataString(kv.Value.By ?? "")).Append('\n');
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            Disk.Write(file, s.ToString());
        }

        /// <returns>null when nothing has been measured, or the file can't be read.</returns>
        public static SignInRecord Load(string file)
        {
            try
            {
                var inv = CultureInfo.InvariantCulture; var r = new SignInRecord(); bool ok = false;
                foreach (string line in File.ReadAllLines(file))
                {
                    var a = line.Split('\t');
                    if (a.Length == 2 && a[0] == "signin") ok = DateTime.TryParse(a[1], inv, DateTimeStyles.None, out r.SignedIn);
                    if (a.Length == 2 && a[0] == "on") r.On.Add(Uri.UnescapeDataString(a[1]));
                    if (a.Length == 3 && a[0] == "pc" && double.TryParse(a[1], NumberStyles.Float, inv, out r.Ready)) { r.Timed = true; r.Cold = a[2] == "1"; }
                    var c = new SignInCost();
                    if (a.Length == 7 && double.TryParse(a[1], NumberStyles.Float, inv, out c.Cpu) && long.TryParse(a[2], NumberStyles.Integer, inv, out c.Bytes)
                        && double.TryParse(a[3], NumberStyles.Float, inv, out c.After) && int.TryParse(a[4], NumberStyles.Integer, inv, out c.Processes)) { c.Name = Uri.UnescapeDataString(a[5]); c.By = Uri.UnescapeDataString(a[6]); r.Items[Uri.UnescapeDataString(a[0])] = c; }
                }
                return ok ? r : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        // ------------------------------------------------------------------ asking Windows to run it once
        private const string Once = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
        internal static string OnceName = "TMN measures startup" + Environment.GetEnvironmentVariable("TMN_INSTANCE");
        /// <summary>Windows removes this entry by itself when it runs it.</summary>
        public static bool Planned
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(Once)) return k != null && k.GetValue(OnceName) != null; }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Once))
                    if (value) k.SetValue(OnceName, "\"" + Elevated.ExePath + "\" --measure"); else k.DeleteValue(OnceName, false);
            }
        }

        // ------------------------------------------------------------------ when was that?
        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int what, out IntPtr buffer, out int bytes);
        [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr p);

        /// <summary>When this person signed in. MinValue when Windows won't say.</summary>
        public static DateTime Time()
        {
            DateTime pretend; if (DateTime.TryParse(Environment.GetEnvironmentVariable("TMN_SIGNIN"), CultureInfo.InvariantCulture, DateTimeStyles.None, out pretend)) return pretend;
            IntPtr b; int n;
            if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, 24, out b, out n)) return DateTime.MinValue;
            try
            {
                long t = n >= 208 ? Marshal.ReadInt64(b, 200) : 0;   // WTSINFOW.LogonTime
                return t <= 0 ? DateTime.MinValue : DateTime.FromFileTime(t);
            }
            catch (ArgumentOutOfRangeException) { return DateTime.MinValue; }
            finally { WTSFreeMemory(b); }
        }
    }
}
