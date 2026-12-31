using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using Microsoft.Win32;

namespace Tmn
{
    /// <summary>Whose it is. Only programs can be switched off: the PC may need the rest.</summary>
    public enum Zone { Programs, Hardware, Windows }

    /// <summary>One program and all the ways it starts by itself.</summary>
    public sealed class StartupGroup
    {
        public string Key, Name;
        public Zone Zone;
        public readonly List<StartupItem> Items = new List<StartupItem>();
    }

    /// <summary>The ways to start that aren't in the usual lists: services, scheduled tasks and drivers.</summary>
    public static partial class Startup
    {
        private const string Services = @"SYSTEM\CurrentControlSet\Services";
        private const string Kept = @"SOFTWARE\TMN\Services";   // how a service started before TMN switched it off. Only admins can write here
        private static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

        /// <summary>Everything that starts by itself, together under the program it belongs to.</summary>
        public static List<StartupGroup> Groups() { return Group(Everything()); }

        /// <summary>The task list didn't answer the last time, so it is missing from the page.</summary>
        internal static volatile bool TasksUnread;
        internal static List<StartupItem> Everything()
        {
            var all = List();
            using (var root = Root(true)) FromServices(all, root, Services, Kept);
            TasksUnread = false; try { FromTasks(all); } catch (Exception e) { Log.Write(e); TasksUnread = true; }
            return all;
        }

        internal static List<StartupGroup> Group(List<StartupItem> items)
        {
            var by = new Dictionary<string, StartupGroup>(StringComparer.OrdinalIgnoreCase); var res = new List<StartupGroup>();
            foreach (var i in items)
            {
                // The product name is what ties an updater service to the program it updates. Windows' own says nothing: every tool has it.
                string product = i.Zone == Zone.Programs && i.AppId == null && !string.IsNullOrEmpty(i.Product) && i.Product.IndexOf("Operating System", StringComparison.OrdinalIgnoreCase) < 0 && !(i.Path ?? "").StartsWith(WinDir, StringComparison.OrdinalIgnoreCase) && !SignInRecord.Shared(i.Path ?? "") ? Family(i.Product) : null;
                string key = product != null ? "product|" + i.Publisher + "|" + product : i.AppId != null ? "app|" + i.AppId : i.Id;
                StartupGroup g;
                if (!by.TryGetValue(key, out g)) { by[key] = g = new StartupGroup { Key = key, Name = i.Name, Zone = i.Zone }; res.Add(g); }
                else if (product != null) g.Name = product;
                g.Items.Add(i);
            }
            return res;
        }

        /// <summary>One suite under several product names is still one thing to switch.</summary>
        private static string Family(string product)
        {
            if (product.IndexOf("Office", StringComparison.Ordinal) >= 0 && product.IndexOf("Libre", StringComparison.Ordinal) < 0 && product.IndexOf("Open", StringComparison.Ordinal) < 0 && product.IndexOf("WPS", StringComparison.Ordinal) < 0) return "Microsoft Office";
            return product.Replace(" (x64)", "").Replace(" (64-bit)", "").Trim();
        }

        // ------------------------------------------------------------------ services and drivers
        internal static void FromServices(List<StartupItem> res, RegistryKey root, string services, string kept)
        {
            using (var all = root.OpenSubKey(services))
            using (var was = root.OpenSubKey(kept))
            {
                if (all == null) return;
                var loaded = Loaded();   // Windows carries drivers for hardware this PC doesn't have. Those never start
                foreach (string name in all.GetSubKeyNames())
                    try
                    {
                        using (var k = all.OpenSubKey(name))
                        {
                            if (k == null) continue;
                            int type = Int(k, "Type"), start = Int(k, "Start");
                            bool driver = (type & 0x0B) != 0, service = (type & 0x30) != 0 && (type & 0x40) == 0;
                            if (!driver && !service || driver && loaded != null && !loaded.Contains(name)) continue;
                            bool trigger, delayed = Int(k, "DelayedAutostart") == 1; using (var t = k.OpenSubKey("TriggerInfo")) trigger = t != null && t.SubKeyCount > 0;
                            bool off = service && was != null && was.GetValue(name) is int && start > 2;
                            bool on = driver ? start >= 0 && start <= 2 : start == 2 || start == 3 && trigger;
                            if (!on && !off) continue;

                            string image = Convert.ToString(k.GetValue("ImagePath")), dll = null;
                            if (service && image.IndexOf("svchost.exe", StringComparison.OrdinalIgnoreCase) >= 0)
                                using (var pars = k.OpenSubKey("Parameters")) dll = pars == null ? null : Convert.ToString(pars.GetValue("ServiceDll"));
                            string path = driver && image.Length == 0 ? WinDir + @"System32\drivers\" + name + ".sys" : ServiceFile(image);
                            var i = new StartupItem { Id = (driver ? "drv|" : "svc|") + name, Name = Words(Convert.ToString(k.GetValue("DisplayName"))) ?? name, Command = image, Path = path, NeedsAdmin = true, Enabled = on && !off };
                            i.How = driver ? L.T("Driver") : off || start == 3 ? L.T("Service, when something asks for it") : delayed ? L.T("Service, about two minutes after Windows starts") : L.T("Service, when Windows starts");
                            string about = string.IsNullOrEmpty(dll) ? path : Usable(Environment.ExpandEnvironmentVariables(dll));
                            Facts(i, about);
                            i.Zone = driver ? (Microsoft(i) || i.Publisher.Length == 0 ? Zone.Windows : Zone.Hardware) : ZoneOf(i, about, Int(k, "LaunchProtected") > 0);
                            res.Add(i);
                        }
                    }
                    catch (System.Security.SecurityException) { }   // Windows hides a few of its own
                    catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>Whose service this is. Anything unclear counts as part of Windows, which is left alone.</summary>
        internal static Zone ZoneOfService(string name) { string about; return ZoneOfService(name, out about); }
        internal static Zone ZoneOfService(string name, out string about)
        {
            about = "";
            try
            {
                using (var root = Root(true))
                using (var k = root.OpenSubKey(Services + "\\" + name))
                {
                    if (k == null) return Zone.Windows;
                    string image = Convert.ToString(k.GetValue("ImagePath")), file = ServiceFile(image);
                    if (file == null || image.IndexOf("svchost.exe", StringComparison.OrdinalIgnoreCase) >= 0) return Zone.Windows;
                    var i = new StartupItem { Id = "svc|" + name }; Facts(i, file); about = i.Publisher + " " + i.Product + " " + name; return ZoneOf(i, file, Int(k, "LaunchProtected") > 0);
                }
            }
            catch (System.Security.SecurityException) { return Zone.Windows; } catch (UnauthorizedAccessException) { return Zone.Windows; } catch (ArgumentException) { return Zone.Windows; }
        }

        private static int Int(RegistryKey k, string name) { object v = k.GetValue(name); return v is int ? (int)v : -1; }

        /// <summary>Service paths come as "C:\x.exe" -arg, \SystemRoot\..., \??\C:\... or relative to the Windows folder.</summary>
        internal static string ServiceFile(string image)
        {
            if (string.IsNullOrEmpty(image)) return null;
            string s = image.Trim();
            if (s.StartsWith(@"\??\")) s = s.Substring(4);
            if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = WinDir + s.Substring(12);
            if (s.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase)) s = WinDir + s;
            if (s.EndsWith(".sys", StringComparison.OrdinalIgnoreCase)) return Usable(Environment.ExpandEnvironmentVariables(s.Trim('"')));
            return ExeOf(s);
        }

        /// <summary>Hardware makers put their helpers in Windows' own folder; programs live in theirs.</summary>
        private static Zone ZoneOf(StartupItem i, string file, bool guarded)
        {
            bool inside = file == null || file.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase);
            if (guarded) return Zone.Windows;   // Windows and security software protect these from everyone, admins included
            if (inside) return Microsoft(i) || i.Publisher.Length == 0 ? Zone.Windows : Zone.Hardware;
            return file.IndexOf(@"\Windows Defender", StringComparison.OrdinalIgnoreCase) >= 0 ? Zone.Windows : Zone.Programs;
        }
        private static bool Microsoft(StartupItem i) { return i.Publisher.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase); }

        private static void Facts(StartupItem i, string file)
        {
            if (file == null || !File.Exists(Identities.OnDisk(file))) return;
            try
            {
                var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(Identities.OnDisk(file));
                i.Publisher = (v.CompanyName ?? "").Trim(); i.Product = (v.ProductName ?? "").Trim();
            }
            catch (IOException) { }
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int SHLoadIndirectString(string source, StringBuilder text, int size, IntPtr reserved);
        /// <summary>Names like @%SystemRoot%\x.dll,-100 point to a text in a file, in the language of this PC.</summary>
        private static string Words(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            if (s[0] != '@') return s;
            var b = new StringBuilder(512);
            return SHLoadIndirectString(s, b, b.Capacity, IntPtr.Zero) == 0 && b.Length > 0 ? b.ToString() : s.IndexOf(';') > 0 ? s.Substring(s.LastIndexOf(';') + 1) : null;
        }

        // ------------------------------------------------------------------ scheduled tasks
        private static object Scheduler() { object s = Com.New("Schedule.Service"); Com.Call(s, "Connect"); return s; }

        private static void FromTasks(List<StartupItem> res)
        {
            object s = Scheduler(), top = null;
            try { top = Com.Call(s, "GetFolder", "\\"); Walk(res, top); } finally { Com.Done(top); Com.Done(s); }
        }
        private static void Walk(List<StartupItem> res, object folder)
        {
            foreach (object t in (System.Collections.IEnumerable)Com.Call(folder, "GetTasks", 1))   // 1: hidden ones too
                try { var i = FromTask((string)Com.Get(t, "Path"), (string)Com.Get(t, "Name"), (string)Com.Get(t, "Xml"), (bool)Com.Get(t, "Enabled")); if (i != null) res.Add(i); }
                catch (Exception) { }   // one task that can't be read must not hide the others
                finally { Com.Done(t); }
            foreach (object f in (System.Collections.IEnumerable)Com.Call(folder, "GetFolders", 0)) try { Walk(res, f); } catch (UnauthorizedAccessException) { } catch (COMException) { } finally { Com.Done(f); }
        }

        /// <returns>null for a task that only runs when someone starts it.</returns>
        internal static StartupItem FromTask(string path, string name, string xml, bool enabled)
        {
            var d = new XmlDocument { XmlResolver = null }; d.LoadXml(xml);
            bool boot = false, logon = false, session = false, time = false, other = false;
            foreach (XmlNode t in d.SelectNodes("/*[local-name()='Task']/*[local-name()='Triggers']/*"))
            {
                var on = t.SelectSingleNode("*[local-name()='Enabled']"); if (on != null && on.InnerText.Trim().ToLowerInvariant() == "false") continue;
                switch (t.LocalName) { case "BootTrigger": boot = true; break; case "LogonTrigger": logon = true; break; case "SessionStateChangeTrigger": session = true; break; case "TimeTrigger": case "CalendarTrigger": time = true; break; default: other = true; break; }
            }
            if (!boot && !logon && !session && !time && !other) return null;
            bool windows = path.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase);
            if (windows && !boot && !logon) return null;   // Windows' upkeep on a schedule is endless and nobody's business
            var c = d.SelectSingleNode("//*[local-name()='Exec']/*[local-name()='Command']"); var a = d.SelectSingleNode("//*[local-name()='Exec']/*[local-name()='Arguments']");
            string said = c == null ? null : Environment.ExpandEnvironmentVariables(c.InnerText.Trim()), exe = said == null ? null : said.IndexOf('"') >= 0 ? ExeOf(said) : Usable(said);   // some have the arguments in the same field
            // Task names often end in the person's account number.
            int sid = name.IndexOf("-S-1-", StringComparison.Ordinal); if (sid > 0) name = name.Substring(0, sid);
            var i = new StartupItem { Id = "task|" + path, Name = name.Replace('_', ' ').Trim(), Path = exe, Command = c == null ? L.T("Part of Windows") : (exe == null || said.Length > exe.Length + 2 ? said : "\"" + exe + "\"") + (a == null ? "" : " " + a.InnerText), NeedsAdmin = true, TryFirst = true, Enabled = enabled };
            i.How = logon ? L.T("Task, when you sign in") : boot ? L.T("Task, when Windows starts") : session ? L.T("Task, when you lock or unlock the PC") : time ? L.T("Task, on a schedule") : L.T("Task, when something happens on the PC");
            Facts(i, exe);
            bool inside = exe != null && exe.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase);
            i.Zone = windows || c == null || path.StartsWith(@"\Microsoft\XblGameSave", StringComparison.OrdinalIgnoreCase) ? Zone.Windows
                : inside && i.Publisher.Length > 0 && !Microsoft(i) ? Zone.Hardware : Zone.Programs;
            int up = path.LastIndexOf('\\'); if (i.Product.Length == 0 && up > 0) { i.Product = path.Substring(path.LastIndexOf('\\', up - 1) + 1, up - path.LastIndexOf('\\', up - 1) - 1); if (path.StartsWith("\\Microsoft\\")) i.Publisher = "Microsoft Corporation"; }
            return i;
        }

        // ------------------------------------------------------------------ switching
        private static void SetTask(string path, bool on)
        {
            int cut = path.LastIndexOf('\\');
            object t = Com.Call(Com.Call(Scheduler(), "GetFolder", cut <= 0 ? "\\" : path.Substring(0, cut)), "GetTask", path.Substring(cut + 1));
            Com.Set(t, "Enabled", on);
        }

        private struct ServiceStart { public uint Start; public bool Delayed; }

        /// <summary>
        /// Off keeps the service installed and able to run when its program asks for it. Only one that Windows itself would
        /// keep starting on some event has to be blocked completely. How it was before is written down first.
        /// </summary>
        private static void SetService(string name, bool on)
        {
            using (var root = Root(true))
            using (var k = root.OpenSubKey(Services + "\\" + name))
            {
                if (k == null) throw new InvalidOperationException(L.T("That service is no longer installed."));
                bool trigger; using (var t = k.OpenSubKey("TriggerInfo")) trigger = t != null && t.SubKeyCount > 0;
                using (var kept = root.CreateSubKey(Kept))
                {
                    int start = Int(k, "Start");
                    if (!on)
                    {
                        if (start != 2 && start != 3) return;
                        if (start == 3 && !trigger && kept.GetValue(name) != null) return;   // TMN switched it off before: keep remembering how it was then
                        kept.SetValue(name, start | (Int(k, "DelayedAutostart") == 1 ? 16 : 0), RegistryValueKind.DWord);
                        try { Configure(name, new ServiceStart { Start = trigger ? 4u : 3u }); }
                        catch { kept.DeleteValue(name, false); throw; }   // nothing changed, so there is nothing to remember
                        return;
                    }
                    object was = kept.GetValue(name); int w = was is int ? (int)was : 2;
                    Configure(name, new ServiceStart { Start = (uint)(w & 15), Delayed = (w & 16) != 0 });
                    kept.DeleteValue(name, false);
                }
            }
        }

        /// <summary>Names of the drivers that are running, or null if Windows doesn't say.</summary>
        private static HashSet<string> Loaded()
        {
            var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return Tmn.Services.Each(Tmn.Services.Drivers, (s, name, display) => res.Add(name)) ? res : null;
        }

        private static void Configure(string name, ServiceStart to)
        {
            IntPtr m = Native.OpenSCManager(null, null, 1), s = IntPtr.Zero;
            if (m == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            try
            {
                s = OpenServiceW(m, name, 2);   // change configuration, nothing else
                if (s == IntPtr.Zero || !ChangeServiceConfigW(s, 0xFFFFFFFF, to.Start, 0xFFFFFFFF, null, null, IntPtr.Zero, null, null, null, null)) throw new System.ComponentModel.Win32Exception();
                int d = 1; if (to.Start == 2 && to.Delayed && !ChangeServiceConfig2W(s, 3, ref d)) throw new System.ComponentModel.Win32Exception();
            }
            finally { if (s != IntPtr.Zero) Native.CloseServiceHandle(s); Native.CloseServiceHandle(m); }
        }
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenServiceW(IntPtr m, string name, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ChangeServiceConfigW(IntPtr s, uint type, uint start, uint error, string path, string group, IntPtr tag, string deps, string user, string password, string display);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ChangeServiceConfig2W(IntPtr s, uint level, ref int info);
    }
}
