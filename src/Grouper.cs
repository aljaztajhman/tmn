using System;
using System.Collections.Generic;
using System.IO;

namespace Tmn
{
    /// <summary>Decides which processes are one program, what to call it, and whether ending it is safe.</summary>
    public static class Grouper
    {
        // Processes that never stand on their own: they belong to whoever started them.
        private static readonly HashSet<string> Helpers = Set("msedgewebview2.exe", "conhost.exe", "openconsole.exe", "crashpad_handler.exe",
            "chrome_crashpad_handler.exe", "crashpad-handler.exe", "crashreporter.exe", "crashhelper.exe", "crashsender.exe", "cefsharp.browsersubprocess.exe");

        private static readonly HashSet<string> LockedNames = Set("system", "registry", "memory compression", "memcompression", "secure system", "smss.exe", "csrss.exe",
            "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "lsaiso.exe", "svchost.exe", "dwm.exe", "fontdrvhost.exe", "logonui.exe");

        // Tools that ship in the Windows folder but run because the user (or their programs) started them.
        private static readonly HashSet<string> UserTools = Set("cmd.exe", "powershell.exe", "powershell_ise.exe", "wscript.exe", "cscript.exe", "mshta.exe", "notepad.exe",
            "mspaint.exe", "calc.exe", "regedit.exe", "msiexec.exe", "robocopy.exe", "xcopy.exe", "ping.exe", "ssh.exe", "curl.exe", "tar.exe", "bash.exe", "wsl.exe",
            "mstsc.exe", "timeout.exe", "waitfor.exe", "ssh-agent.exe", "csc.exe", "msbuild.exe");

        private static readonly HashSet<string> ScriptHosts = Set("node.exe", "python.exe", "pythonw.exe", "python3.exe", "py.exe", "java.exe", "javaw.exe", "ruby.exe",
            "php.exe", "perl.exe", "dart.exe", "deno.exe", "bun.exe", "powershell.exe", "pwsh.exe", "cmd.exe", "wscript.exe", "cscript.exe", "bash.exe", "dotnet.exe", "rundll32.exe");

        internal static bool RunsScripts(string exe) { return ScriptHosts.Contains(exe); }
        private static HashSet<string> Set(params string[] s) { return new HashSet<string>(s, StringComparer.OrdinalIgnoreCase); }

        public static List<Program> Group(List<Proc> procs, Dictionary<int, Proc> byPid, Dictionary<int, string> services)
        {
            foreach (var p in procs) p.GroupKey = null;
            var map = new Dictionary<string, Program>();
            foreach (var p in procs)
            {
                string key = KeyOf(p, byPid, 0);
                Program g;
                if (!map.TryGetValue(key, out g)) map[key] = g = new Program { Key = key };
                g.Procs.Add(p);
            }
            foreach (var g in map.Values) Finish(g, services);
            return new List<Program>(map.Values);
        }

        private static string KeyOf(Proc p, Dictionary<int, Proc> byPid, int depth)
        {
            if (p.GroupKey != null) return p.GroupKey;
            string key = OwnKey(p);
            Proc parent;
            if (depth < 32 && byPid.TryGetValue(p.ParentPid, out parent) && parent != p && parent.CreateTime <= p.CreateTime && BelongsTo(p, parent))
                key = KeyOf(parent, byPid, depth + 1);
            return p.GroupKey = key;
        }

        internal static readonly int MySession = System.Diagnostics.Process.GetCurrentProcess().SessionId;

        /// <summary>Someone else is signed in to this PC too, and this is theirs. Session 0 is where services live.</summary>
        internal static bool IsOthers(Proc p) { return p.Session != MySession && p.Session != 0; }

        /// <summary>Another person's Chrome is not my Chrome, and a service's PowerShell is not the one I opened.</summary>
        private static string OwnKey(Proc p)
        {
            if (p.Session == MySession || (p.Id.InWindowsDir && LockedNames.Contains(p.Name))) return p.Id.BaseKey;
            if (p.Session == 0 && !ScriptHosts.Contains(p.Name) && !UserTools.Contains(p.Name)) return p.Id.BaseKey;
            return p.Id.BaseKey + "|session" + p.Session;
        }

        internal static bool BelongsTo(Proc child, Proc parent)
        {
            if (child.Session != parent.Session && (IsOthers(child) || IsOthers(parent) || ScriptHosts.Contains(child.Name) || ScriptHosts.Contains(parent.Name))) return false;
            if (Eq(parent.Name, "explorer.exe") || Eq(parent.Name, "svchost.exe") || Eq(parent.Name, "services.exe")) return false;
            if (Helpers.Contains(child.Name)) return true;
            string c = Dir(child.Id.Path), q = Dir(parent.Id.Path);
            if (c == null || q == null || child.Id.InWindowsDir || parent.Id.InWindowsDir) return false;
            // Games live inside their launcher's folder but are programs of their own.
            if (c.IndexOf("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase) >= 0 && q.IndexOf("\\steamapps\\", StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (ScriptHosts.Contains(parent.Name) && ScriptHosts.Contains(child.Name) && !Eq(parent.Name, child.Name)) return false;
            bool nested = c.StartsWith(q, StringComparison.OrdinalIgnoreCase) || q.StartsWith(c, StringComparison.OrdinalIgnoreCase);
            if (!nested) return false;
            string shorter = c.Length < q.Length ? c : q;
            if (Depth(shorter) < 3 || IsSharedFolder(shorter)) return false;
            return child.Id.Company.Length == 0 || parent.Id.Company.Length == 0 || Eq(child.Id.Company, parent.Id.Company) || Eq(c, q);
        }

        private static bool IsSharedFolder(string dir)
        {
            string d = dir.TrimEnd('\\');
            return d.EndsWith("\\Downloads", StringComparison.OrdinalIgnoreCase) || d.EndsWith("\\Desktop", StringComparison.OrdinalIgnoreCase) ||
                   d.EndsWith("\\Temp", StringComparison.OrdinalIgnoreCase) || d.EndsWith("\\AppData\\Local", StringComparison.OrdinalIgnoreCase) ||
                   d.EndsWith("\\AppData\\Roaming", StringComparison.OrdinalIgnoreCase) || d.EndsWith("\\AppData\\Local\\Programs", StringComparison.OrdinalIgnoreCase) ||
                   d.EndsWith("\\WindowsApps", StringComparison.OrdinalIgnoreCase);
        }

        private static int Depth(string dir) { int n = 0; foreach (char ch in dir) if (ch == '\\') n++; return n; }
        private static bool Eq(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        private static string Dir(string path)
        {
            if (path == null) return null;
            int i = path.LastIndexOf('\\');
            return i < 0 ? null : path.Substring(0, i + 1);
        }

        private static void Finish(Program g, Dictionary<int, string> services)
        {
            g.Procs.Sort((a, b) => { int c = a.CreateTime.CompareTo(b.CreateTime); return c != 0 ? c : a.Pid.CompareTo(b.Pid); });
            Proc main = null;
            foreach (var p in g.Procs)
            {
                if (OwnKey(p) != g.Key) continue;
                if (main == null || (main.Id.AppId == null && p.Id.AppId != null)) main = p;
            }
            if (main == null) main = g.Procs[0];
            g.Main = main;
            var id = main.Id;
            g.Path = id.Path; g.AppId = id.AppId; g.Publisher = id.Company;

            int frozen = 0; double net = 0; bool unread = false;
            foreach (var p in g.Procs)
            {
                g.Cpu += p.Cpu; g.Memory += p.PrivateBytes; g.IoRate += p.IoRate;
                g.Gpu += p.Gpu;
                if (p.NetRate > 0) net += p.NetRate; else if (p.NetRate < 0) unread = true;
                if (p.Frozen) frozen++;
                if (p.Windows != null)
                    foreach (var w in p.Windows)
                    {
                        if (w.Hung) g.Hung = true;
                        if (LooksUnsaved(w.Title)) g.UnsavedTitle = w.Title;
                    }
            }
            g.NetRate = net > 0 || !unread ? net : -1;   // a 0 would be a guess when Windows keeps part of the program to itself
            g.Gpu = Math.Min(100, g.Gpu); g.Cpu = Math.Min(100, g.Cpu);
            g.Frozen = frozen == g.Procs.Count;
            // Windows puts store apps to sleep by itself when they are out of sight. Nobody froze those.
            g.Asleep = g.Frozen && id.PackageFamily != null && !Killer.FrozeAny(g.Procs);

            g.IsShell = Eq(main.Name, "explorer.exe") && id.InWindowsDir && !IsOthers(main);
            g.IsSelf = false;
            foreach (var p in g.Procs) if (p.Pid == SelfPid) g.IsSelf = true;
            g.Section = SectionOf(g);
            g.Safety = SafetyOf(g, out g.SafetyReason);
            g.Name = NameOf(g);
            if (g.Key.EndsWith("|session" + main.Session)) g.Name = L.F(main.Session == 0 ? "{0} (service)" : "{0} (another user)", g.Name);
            if (ScriptHosts.Contains(main.Name) && g.Procs.Count > 1)
            {
                var pids = new HashSet<int>();
                foreach (var p in g.Procs) pids.Add(p.Pid);
                int roots = 0;
                foreach (var p in g.Procs) if (p.Name == main.Name && !pids.Contains(p.ParentPid)) roots++;
                g.Separate = Math.Max(1, roots);
                if (roots > 1 && g.SafetyReason == null)
                    g.SafetyReason = L.F("{0} separate things run on {1}. Open the row to end just one of them.", roots, g.Name);
            }
            foreach (var p in g.Procs) p.Label = LabelOf(p, g, services);
        }

        private static readonly int SelfPid = System.Diagnostics.Process.GetCurrentProcess().Id;

        internal static bool LooksUnsaved(string title)
        {
            if (string.IsNullOrEmpty(title)) return false;
            return title[0] == '*' || title[0] == '\u25CF' || title.EndsWith("*");
        }

        private static Section SectionOf(Program g)
        {
            var id = g.Main.Id;
            if (g.IsShell)
            {
                foreach (var w in g.Windows) if (w.Class == "CabinetWClass") return Section.Apps;
                return Section.Windows;
            }
            foreach (var w in g.Windows) return Section.Apps;
            if (id.Path == null) return LockedNames.Contains(g.Main.Name) ? Section.Windows : Section.Background;
            if (id.InWindowsDir && !UserTools.Contains(g.Main.Name) && (id.Company.Length == 0 || id.Company.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)))
                return Section.Windows;
            if (id.Path.IndexOf("\\ProgramData\\Microsoft\\Windows Defender\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                id.Path.IndexOf("\\Program Files\\Windows Defender\\", StringComparison.OrdinalIgnoreCase) >= 0) return Section.Windows;
            return Section.Background;
        }

        public static Safety SafetyOf(Proc p, out string reason)
        {
            reason = null;
            if (p.Pid <= 4 || p.Id.Critical)
            {
                reason = L.T("Windows stops working the moment this ends, so TMN won't end it.");
                return Safety.Locked;
            }
            // A stranger using a Windows name from another folder gets no protection.
            if (LockedNames.Contains(p.Name) && (p.Id.Path == null || p.Id.InWindowsDir))
            {
                reason = Eq(p.Name, "svchost.exe")
                    ? L.T("This runs Windows services such as sound, network and updates, so TMN won't end it.")
                    : L.T("Ending this would crash Windows or sign you out, so TMN won't end it.");
                return Safety.Locked;
            }
            if (p.Session == 0 && Services.Shielded.Contains(p.Pid))
            {
                reason = L.T("Windows protects this from being ended, even by an admin. Security software often runs like that.");
                return Safety.Locked;
            }
            if (IsOthers(p))
            {
                reason = L.T("This belongs to another person who is signed in to this PC. They would lose what they haven't saved.");
                return Safety.Confirm;
            }
            if (p.Id.InWindowsDir && !UserTools.Contains(p.Name) && p.Windows == null)
            {
                reason = p.Id.Company.Length == 0 || p.Id.Company.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)
                    ? L.T("This is part of Windows. It usually starts again by itself.")
                    : L.T("This belongs to a device driver. Something like sound or the touchpad may stop until you restart.");
                return Safety.Confirm;
            }
            return Safety.Free;
        }

        private static Safety SafetyOf(Program g, out string reason)
        {
            reason = null;
            if (g.IsShell)
            {
                reason = L.T("The taskbar, the desktop and your folder windows. TMN restarts it instead of ending it.");
                return Safety.Confirm;
            }
            var worst = Safety.Free;
            foreach (var p in g.Procs)
            {
                string r;
                var s = SafetyOf(p, out r);
                if (s == Safety.Confirm && p != g.Main) continue;   // a console window or web view doesn't make its program part of Windows
                if (s > worst) { worst = s; reason = r; }
            }
            if (g.Section == Section.Windows && worst == Safety.Free) { worst = Safety.Confirm; reason = L.T("This is part of Windows. It usually starts again by itself."); }
            if (g.Section == Section.Apps && worst == Safety.Confirm) { worst = Safety.Free; reason = null; }
            return worst;
        }

        private static string NameOf(Program g)
        {
            var id = g.Main.Id;
            if (g.IsShell) return L.T("Windows Explorer");
            if (Eq(g.Main.Name, "svchost.exe") && id.InWindowsDir) return L.T("Windows services");
            if (g.Main.Pid == 4) return L.T("Windows kernel");
            if (id.AppId != null)
            {
                string n = Shell.AppName(id.AppId);
                if (!string.IsNullOrEmpty(n)) return n;
            }
            string d = id.Description;
            if (d.Length > 0 && d.Length <= 60 && !Eq(d, "electron") && !d.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return d;
            if (id.Product.Length > 0 && id.Product.Length <= 60 && !id.Product.StartsWith("Microsoft® Windows", StringComparison.OrdinalIgnoreCase)) return id.Product;
            string e = g.Main.Name;
            return e.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? e.Substring(0, e.Length - 4) : e;
        }

        private static string LabelOf(Proc p, Program g, Dictionary<int, string> services)
        {
            string s;
            if (services != null && services.TryGetValue(p.Pid, out s)) return s;
            if (p.Windows != null && p.Windows.Count > 0) return p.Windows[0].Title;
            string cl = p.Id.CommandLine;
            if (cl != null)
            {
                string t = Arg(cl, "--type=");
                if (t != null)
                {
                    switch (t)
                    {
                        case "renderer": return cl.IndexOf("--extension-process", StringComparison.Ordinal) >= 0 ? L.T("Extension") : L.T("Page or tab");
                        case "gpu-process": return L.T("Graphics");
                        case "crashpad-handler": return L.T("Crash reporter");
                        case "utility":
                            string sub = Arg(cl, "--utility-sub-type=");
                            if (sub != null)
                            {
                                if (sub.IndexOf("Network", StringComparison.Ordinal) >= 0) return L.T("Network");
                                if (sub.IndexOf("Audio", StringComparison.Ordinal) >= 0) return L.T("Sound");
                                if (sub.IndexOf("Storage", StringComparison.Ordinal) >= 0) return L.T("Storage");
                                if (sub.IndexOf("Video", StringComparison.Ordinal) >= 0) return L.T("Video");
                            }
                            return L.T("Helper");
                        default: return L.T("Helper");
                    }
                }
                if (ScriptHosts.Contains(p.Name)) { string script = p.Id.Script ?? (p.Id.Script = Script(cl) ?? ""); if (script.Length > 0) return script; }
            }
            if (p == g.Main) return g.Procs.Count > 1 ? L.T("Main process") : p.Name;
            if (p.Id.Description.Length > 0 && !Eq(p.Id.Description, g.Name)) return p.Id.Description;
            return p.Name;
        }

        private static string Arg(string cl, string name)
        {
            int i = cl.IndexOf(name, StringComparison.Ordinal);
            if (i < 0) return null;
            i += name.Length;
            int e = cl.IndexOfAny(new[] { ' ', '"' }, i);
            return e < 0 ? cl.Substring(i) : cl.Substring(i, e - i);
        }

        /// <summary>"node C:\site\server.js --port 3000" becomes "site\server.js --port 3000".</summary>
        internal static string Script(string cl)
        {
            var parts = Split(cl);
            for (int i = 1; i < parts.Count; i++)
            {
                string a = parts[i];
                if (a.Length == 0 || a[0] == '-' || (a[0] == '/' && a.Length < 4)) continue;
                string shown = a;
                int cut = a.LastIndexOfAny(new[] { '\\', '/' });
                if (cut > 0)
                {
                    int cut2 = a.LastIndexOfAny(new[] { '\\', '/' }, cut - 1);
                    if (cut2 >= 0) shown = a.Substring(cut2 + 1);
                }
                for (int j = i + 1; j < parts.Count; j++) shown += " " + parts[j];
                return shown.Length > 120 ? shown.Substring(0, 120) : shown;
            }
            return null;
        }

        internal static List<string> Split(string cl)
        {
            var res = new List<string>();
            var cur = new System.Text.StringBuilder();
            bool quoted = false, any = false;
            foreach (char ch in cl)
            {
                if (ch == '"') { quoted = !quoted; any = true; }
                else if (char.IsWhiteSpace(ch) && !quoted) { if (any) { res.Add(cur.ToString()); cur.Clear(); any = false; } }
                else { cur.Append(ch); any = true; }
            }
            if (any) res.Add(cur.ToString());
            return res;
        }
    }
}
