using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using Microsoft.Win32;

namespace Tmn
{
    /// <summary>
    /// TMN runs without admin rights. When one action needs them, a second copy starts for that action only,
    /// Windows asks the person, the copy does the one thing and exits.
    /// </summary>
    internal static class Elevated
    {
        public const int Ok = 0, Partly = 2, Failed = 3, Taken = 4, NotOpening = 5, Cancelled = -1;
        private const string Ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe";

        public static readonly bool IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        public static string ExePath { get { return Assembly.GetEntryAssembly().Location; } }

        public static int Run(string args, string exe = null)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(exe ?? ExePath, args) { UseShellExecute = true, Verb = "runas" }))
                {
                    if (p == null) return Failed;
                    p.WaitForExit();
                    return p.ExitCode;
                }
            }
            catch (Win32Exception e) { return e.NativeErrorCode == 1223 ? Cancelled : Failed; }
            catch (InvalidOperationException) { return Failed; }
        }

        /// <summary>The helper copy's whole life. Returns null if these are not helper arguments.</summary>
        public static int? Handle(string[] a)
        {
            if (a.Length == 0) return null;
            if (IsAdmin && (a[0] == "--end" || a[0] == "--startup" || a[0] == "--services" || a[0] == "--replace-taskmgr" || a[0] == "--update" || a[0] == "--update-copy")) Log.Off = true;
            try
            {
                switch (a[0])
                {
                    case "--end":
                        if (a.Length != 2) return Failed;
                        return Killer.End(Killer.Decode(a[1])).AllGone ? Ok : Partly;
                    case "--startup":
                        if (a.Length != 3) return Failed;
                        var ids = Array.ConvertAll(a[1].Split(','), Uri.UnescapeDataString);
                        if (!Startup.AreMachineItems(ids)) return Failed;   // the helper only does what needs it
                        int done = 0;
                        foreach (string id in ids) try { Startup.Set(id, a[2] == "on"); done++; } catch (Exception e) { Log.Write(e); }
                        return done == ids.Length ? Ok : done > 0 ? Partly : Failed;
                    case "--services":
                        if (a.Length != 3 || a[1] != "stop" && a[1] != "start") return Failed;
                        return ServiceControl.Answer + ServiceControl.Set(Array.ConvertAll(a[2].Split(','), Uri.UnescapeDataString), a[1] == "start");
                    case "--replace-taskmgr":
                        if (a.Length != 2) return Failed;
                        return ReplaceTaskManager(RegistryHive.LocalMachine, InstalledPath, a[1] == "on");
                    case "--update":
                        return a.Length == 1 && ExePath.Equals(InstalledPath, StringComparison.OrdinalIgnoreCase) ? Update(InstalledPath) : Failed;
                    case "--update-copy":   // a copy that has to go back to its place, or one that an older TMN downloaded
                        return a.Length == 1 && File.Exists(InstalledPath) && PutInPlace(InstalledPath) ? Ok : Failed;   // whatever Ctrl+Shift+Esc opens stays as it is
                }
            }
            catch { return Failed; }
            return null;
        }

        /// <summary>Gets the newest version for the copy everyone on this PC uses. The admin helper downloads and checks it itself, straight into
        /// the folder only admins can change, so no other program can put something else in its place on the way.</summary>
        internal static int Update(string installed)
        {
            string fresh = installed + ".new";
            var r = Updates.Latest();
            if (r.Version <= Entry.Mine) return Failed;
            Updates.Download(r, fresh, null);
            if (!Updates.Opens(fresh)) { Updates.Drop(fresh); return NotOpening; }
            MoveIn(fresh, installed);
            return Ok;
        }

        internal static RegistryKey Hive(RegistryHive h)
        {
            return RegistryKey.OpenBaseKey(h, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);
        }

        /// <summary>Everyone on this PC will run this copy, so it lives where only admins can change it.</summary>
        internal static string InstalledPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TMN", "TMN.exe"); } }

        /// <summary>The documented Windows hook Process Explorer also uses: taskmgr.exe starts this program instead.</summary>
        internal static int ReplaceTaskManager(RegistryHive hive, string installed, bool on)
        {
            string now = ReplacementFor(hive);
            bool ours = IsOurs(now, installed);
            if (now != null && !ours) return on ? Taken : Ok;   // another tool's setting is not ours to change
            if (on)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(installed));
                if (!IsNewer(installed)) PutInPlace(installed);
            }
            SetHook(hive, on, installed);
            if (!on)
                foreach (string f in new[] { installed, Aside(installed), installed + ".old" })
                    try { File.Delete(f); } catch (UnauthorizedAccessException) { } catch (IOException) { }   // still running: harmless leftovers
            return Ok;
        }

        /// <summary>Where the previous copy waits. Still a program by name, so Windows can run it to put itself back.</summary>
        internal static string Aside(string installed) { return Path.ChangeExtension(installed, ".old.exe"); }

        /// <summary>Makes the shared copy the same as this one. Throws if it can't, with the old one still there.</summary>
        internal static bool PutInPlace(string installed)
        {
            if (installed.Equals(ExePath, StringComparison.OrdinalIgnoreCase)) return true;
            string fresh = installed + ".new";
            File.Copy(ExePath, fresh, true);   // everything that can fail on a full disk fails here, before anything is replaced
            MoveIn(fresh, installed);
            return true;
        }

        private static void MoveIn(string fresh, string installed)
        {
            // A running program can't be overwritten, but it can be moved aside.
            string old = Aside(installed);
            if (!old.Equals(ExePath, StringComparison.OrdinalIgnoreCase)) try { File.Delete(old); } catch (UnauthorizedAccessException) { } catch (IOException) { }
            if (File.Exists(installed)) { if (File.Exists(old)) File.Delete(installed); else File.Move(installed, old); }
            try { File.Move(fresh, installed); }
            catch { if (!File.Exists(installed) && File.Exists(old)) File.Move(old, installed); throw; }
            try { File.Delete(old); } catch (UnauthorizedAccessException) { } catch (IOException) { }
        }

        private static bool IsNewer(string exe) { return File.Exists(exe) && VersionOf(exe) > Entry.Mine; }
        private static Version VersionOf(string exe)
        {
            var v = FileVersionInfo.GetVersionInfo(exe); return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
        }

        private static bool IsOurs(string hook, string installed)
        {
            return hook != null && hook.Trim('"').Equals(installed, StringComparison.OrdinalIgnoreCase);
        }

        private static void SetHook(RegistryHive hive, bool on, string exe)
        {
            using (var root = Hive(hive))
            {
                if (on)
                {
                    using (var k = root.CreateSubKey(Ifeo)) k.SetValue("Debugger", "\"" + exe + "\"");
                }
                else
                {
                    using (var k = root.OpenSubKey(Ifeo, true)) if (k != null) k.DeleteValue("Debugger", false);
                }
            }
        }

        /// <summary>The version Ctrl+Shift+Esc opens, if that is our own copy and it is older than this one. Otherwise null.</summary>
        internal static Version OlderCopy(RegistryHive hive, string installed, Version mine)
        {
            try
            {
                string hook = ReplacementFor(hive);
                if (!IsOurs(hook, installed)) return null;
                string exe = hook.Trim('"');
                if (!File.Exists(exe) || exe.Equals(ExePath, StringComparison.OrdinalIgnoreCase)) return null;
                var v = VersionOf(exe);
                return v < mine ? v : null;
            }
            catch { return null; }
        }

        internal static string ReplacementFor(RegistryHive hive)
        {
            try
            {
                using (var root = Hive(hive))
                using (var k = root.OpenSubKey(Ifeo)) return k == null ? null : k.GetValue("Debugger") as string;
            }
            catch { return null; }
        }

        public static bool ReplacesTaskManager
        {
            get
            {
                string v = ReplacementFor(RegistryHive.LocalMachine);
                return IsOurs(v, InstalledPath);
            }
        }
    }
}
