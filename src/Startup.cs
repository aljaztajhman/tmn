using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace Tmn
{
    public sealed class StartupItem
    {
        public string Id;            // where|name, stable: used to talk to the elevated helper
        public string Name, Command, Path, AppId;
        public string Publisher = "";
        public bool Enabled;
        public bool NeedsAdmin, Missing;
        public bool TryFirst;        // may need admin rights: only trying tells
        public string Product = "", How = L.T("When you sign in");
        public Zone Zone;
        public string Target, TargetCommand;   // what a shortcut opens
    }

    /// <summary>
    /// Programs that start with Windows. Switching one off writes the same "StartupApproved" flag Windows
    /// Task Manager writes, so both always agree and nothing is deleted.
    /// </summary>
    public static partial class Startup
    {
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        private const string Packaged = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

        private static RegistryKey Root(bool machine)
        {
            return RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser,
                Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);
        }

        public static List<StartupItem> List()
        {
            var res = new List<StartupItem>();
            FromRun(res, false, Run, "Run", "user");
            FromRun(res, true, Run, "Run", "pc");
            if (Environment.Is64BitOperatingSystem) FromRun(res, true, Run32, "Run32", "pc32");
            FromFolder(res, false, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "folder");
            FromFolder(res, true, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "pcfolder");
            FromPackages(res);
            res.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return res;
        }

        private static void FromRun(List<StartupItem> res, bool machine, string key, string approvedKind, string where)
        {
            using (var root = Root(machine))
            using (var k = root.OpenSubKey(key))
            {
                if (k == null) return;
                foreach (string name in k.GetValueNames())
                {
                    if (name.Length == 0) continue;
                    string cmd = Convert.ToString(k.GetValue(name));
                    var it = new StartupItem { Id = where + "|" + name, Name = name, Command = cmd, NeedsAdmin = machine, Path = ExeOf(cmd) };
                    // A 32-bit program that says System32 gets SysWOW64.
                    if (approvedKind == "Run32" && it.Path != null && it.Path.StartsWith(WinDir + "System32\\", StringComparison.OrdinalIgnoreCase)) it.Path = WinDir + "SysWOW64\\" + it.Path.Substring(WinDir.Length + 9);
                    it.Enabled = IsEnabled(root, approvedKind, name);
                    Describe(it);
                    res.Add(it);
                }
            }
        }

        private static void FromFolder(List<StartupItem> res, bool machine, string dir, string where)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            using (var root = Root(machine))
                foreach (string f in Directory.GetFiles(dir))
                {
                    string file = System.IO.Path.GetFileName(f);
                    if (file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    var it = new StartupItem
                    {
                        Id = where + "|" + file, Name = System.IO.Path.GetFileNameWithoutExtension(f), Command = f, Path = f,
                        NeedsAdmin = machine, Enabled = IsEnabled(root, "StartupFolder", file)
                    };
                    FollowShortcut(it); res.Add(it);
                }
        }

        private static void FromPackages(List<StartupItem> res)
        {
            try
            {
                using (var root = Root(false))
                using (var all = root.OpenSubKey(Packaged))
                {
                    if (all == null) return;
                    foreach (string fam in all.GetSubKeyNames())
                        using (var pk = all.OpenSubKey(fam))
                        {
                            if (pk == null) continue;
                            foreach (string task in pk.GetSubKeyNames())
                                using (var t = pk.OpenSubKey(task))
                                {
                                    object st = t == null ? null : t.GetValue("State");
                                    if (!(st is int) || t.GetValue("UserEnabledStartupOnce") == null && t.GetValue("LastDisabledTime") == null) continue;
                                    string app = AppIdFor(fam);
                                    string nm = app == null ? null : Shell.AppName(app);
                                    if (string.IsNullOrEmpty(nm)) continue;   // uninstalled leftovers
                                    int s = (int)st;
                                    res.Add(new StartupItem { Id = "app|" + fam + "\\" + task, Name = nm, Command = "Microsoft Store app", AppId = app, Enabled = s == 2 || s == 4 });
                                }
                        }
                }
            }
            catch (System.Security.SecurityException) { }
        }

        private static string AppIdFor(string family)
        {
            // Packages list their apps here; most have exactly one, usually called "App".
            using (var root = Root(false))
            using (var k = root.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Families\" + family))
            {
                if (k == null) return null;
                foreach (string full in k.GetSubKeyNames())
                    using (var p = root.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages\" + full))
                    {
                        if (p == null) continue;
                        foreach (string app in p.GetSubKeyNames()) if (!string.IsNullOrEmpty(Shell.AppName(family + "!" + app))) return family + "!" + app;
                    }
            }
            return null;
        }

        private static bool IsEnabled(RegistryKey root, string kind, string name)
        {
            using (var k = root.OpenSubKey(Approved + kind))
            {
                var b = k == null ? null : k.GetValue(name) as byte[];
                return b == null || b.Length == 0 || (b[0] & 1) == 0;
            }
        }

        internal static bool IsMachineItem(string id) { return AreMachineItems(new[] { id }); }
        /// <summary>The admin copy changes only what really is on the list, belongs to a program, and needs it.</summary>
        internal static bool AreMachineItems(string[] ids)
        {
            var all = Everything();
            return ids.Length > 0 && Array.TrueForAll(ids, id => (id.StartsWith("svc|") || id.StartsWith("task|") || id.StartsWith("pc|") || id.StartsWith("pc32|") || id.StartsWith("pcfolder|"))
                && all.Exists(i => i.Id == id && i.Zone == Zone.Programs));
        }

        /// <summary>Throws UnauthorizedAccessException / SecurityException when admin rights are needed.</summary>
        public static void Set(string id, bool on)
        {
            int bar = id.IndexOf('|');
            string where = id.Substring(0, bar), name = id.Substring(bar + 1);
            if (where == "svc") { SetService(name, on); return; }
            if (where == "task") { SetTask(name, on); return; }
            if (where == "app")
            {
                using (var root = Root(false))
                using (var k = root.OpenSubKey(Packaged + "\\" + name, true))
                {
                    if (k == null) throw new InvalidOperationException(L.T("That app is no longer installed."));
                    k.SetValue("State", on ? 2 : 1, RegistryValueKind.DWord);
                }
                return;
            }
            bool machine = where.StartsWith("pc");
            string kind = where == "pc32" ? "Run32" : where.EndsWith("folder") ? "StartupFolder" : "Run";
            var data = new byte[12];
            data[0] = (byte)(on ? 2 : 3);
            if (!on) Array.Copy(BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()), 0, data, 4, 8);
            using (var root = Root(machine))
            using (var k = root.CreateSubKey(Approved + kind))
                k.SetValue(name, data, RegistryValueKind.Binary);
        }

        private static void FollowShortcut(StartupItem it)
        {
            if (!it.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                object shell = Com.New("WScript.Shell"), link = Com.Call(shell, "CreateShortcut", it.Path);
                string to = Usable(Com.Get(link, "TargetPath") as string), with = Com.Get(link, "Arguments") as string; Com.Done(link); Com.Done(shell);
                if (string.IsNullOrEmpty(to)) return;
                it.Target = to; it.TargetCommand = "\"" + to + "\" " + with; Facts(it, to);
            }
            catch (System.Runtime.InteropServices.COMException) { }
        }

        private static void Describe(StartupItem it)
        {
            if (it.Path == null) return;
            if (!File.Exists(Identities.OnDisk(it.Path))) { it.Missing = System.IO.Path.IsPathRooted(it.Path); return; }
            try
            {
                var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(Identities.OnDisk(it.Path));
                it.Publisher = (v.CompanyName ?? "").Trim(); it.Product = (v.ProductName ?? "").Trim();
                string d = (v.FileDescription ?? "").Trim();
                // An updater stub's own description says nothing about what it starts.
                if (d.Length > 0 && d.Length < 50 && d.IndexOf("update", StringComparison.OrdinalIgnoreCase) < 0) it.Name = d;
            }
            catch { }
        }

        internal static string ExeOf(string cmd)
        {
            if (string.IsNullOrEmpty(cmd)) return null;
            string s = Environment.ExpandEnvironmentVariables(cmd.Trim());
            if (s.Length > 2 && s.StartsWith("\"\"") && s[2] != ' ') s = s.Substring(1);   // Realtek's task has two
            if (s.StartsWith("\"")) { int e = s.IndexOf('"', 1); return e > 1 ? Usable(s.Substring(1, e - 1)) : null; }
            // Without quotes a space may belong to the name. Windows tries the short one first, then longer ones.
            for (int sp = s.IndexOf(' '); sp > 0; sp = s.IndexOf(' ', sp + 1))
                foreach (string end in new[] { "", ".exe" })
                { string t = s.Substring(0, sp) + end; if (t.IndexOf('\\') > 0 && Usable(t) != null && File.Exists(Identities.OnDisk(t))) return t; }
            int x = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return (x > 0 ? Usable(s.Substring(0, x + 4)) : null) ?? Usable(File.Exists(Identities.OnDisk(s)) ? s : s.Split(' ')[0]);
        }

        /// <summary>null for text that can't be a file name. Windows' path functions throw on those.</summary>
        internal static string Usable(string path) { return path == null || path.IndexOfAny(System.IO.Path.GetInvalidPathChars()) >= 0 ? null : path; }
    }
}
