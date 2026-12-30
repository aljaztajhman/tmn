using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Tmn
{
    internal static class Identities
    {
        private sealed class FileFacts { public string Description, Product, Company; }
        private static readonly ConcurrentDictionary<string, FileFacts> Files = new ConcurrentDictionary<string, FileFacts>(StringComparer.OrdinalIgnoreCase);
        private static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
        private static List<KeyValuePair<string, string>> _drives;

        public static Identity Lookup(Proc p)
        {
            var id = new Identity { ExeName = p.Name };
            IntPtr h = p.Pid == 4 ? IntPtr.Zero : Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Pid);
            string family = null;
            if (h != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(1024);
                    int n = sb.Capacity;
                    if (Native.QueryFullProcessImageName(h, 0, sb, ref n)) id.Path = sb.ToString();
                    sb = new StringBuilder(256); n = 256;
                    if (Native.GetPackageFamilyName(h, ref n, sb) == 0) family = sb.ToString();
                    sb = new StringBuilder(256); n = 256;
                    if (family != null && Native.GetApplicationUserModelId(h, ref n, sb) == 0) id.AppId = sb.ToString();
                    bool crit;
                    if (Native.IsProcessCritical(h, out crit)) id.Critical = crit;
                    id.CommandLine = CommandLine(h);
                }
                finally { Native.CloseHandle(h); }
            }
            if (id.Path == null && p.Pid > 4) id.Path = PathWithoutHandle(p.Pid);
            // Minimal processes (Registry, Memory Compression) report a bare name, not a file.
            if (id.Path != null && id.Path.IndexOf('\\') < 0) id.Path = null;

            if (id.Path != null)
            {
                id.InWindowsDir = id.Path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase);
                if (Files.Count > 600) Files.Clear();   // installers and build tools run from ever new paths
                var f = Files.GetOrAdd(id.Path, ReadFile);
                id.Description = f.Description; id.Product = f.Product; id.Company = f.Company;
                // A program started by a store app inherits its identity. Only trust it if the exe is really inside the package.
                if (family != null && (id.Path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    id.Path.IndexOf("\\SystemApps\\", StringComparison.OrdinalIgnoreCase) >= 0)) id.PackageFamily = family;
                else id.AppId = null;
            }
            id.BaseKey = MakeKey(id);
            return id;
        }

        private static string MakeKey(Identity id)
        {
            if (id.PackageFamily != null) return "pkg:" + id.PackageFamily.ToLowerInvariant();
            string name = id.ExeName.ToLowerInvariant();
            if (id.Path == null) return "exe:" + name;
            if (id.Company.Length > 0) return "exe:" + name + "|" + id.Company.ToLowerInvariant();
            return "path:" + id.Path.ToLowerInvariant();
        }

        private static FileFacts ReadFile(string path)
        {
            var f = new FileFacts { Description = "", Product = "", Company = "" };
            try
            {
                var v = FileVersionInfo.GetVersionInfo(OnDisk(path));
                f.Description = Clean(v.FileDescription); f.Product = Clean(v.ProductName); f.Company = Clean(v.CompanyName);
            }
            catch { }
            return f;
        }

        private static string Clean(string s) { return Fmt.Line(s).Trim(' ', '\0'); }

        /// <summary>In a 32-bit build, Windows quietly redirects System32. Ask for the real one.</summary>
        public static string OnDisk(string path)
        {
            if (path != null && Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess)
            {
                string sys = WinDir + "System32\\";
                if (path.StartsWith(sys, StringComparison.OrdinalIgnoreCase)) return WinDir + "Sysnative\\" + path.Substring(sys.Length);
            }
            return path;
        }

        private static string CommandLine(IntPtr h)
        {
            int need;
            Native.NtQueryInformationProcess(h, 60, IntPtr.Zero, 0, out need);
            if (need <= 0 || need > 1 << 20) return null;
            IntPtr b = Marshal.AllocHGlobal(need);
            try
            {
                if (Native.NtQueryInformationProcess(h, 60, b, need, out need) != 0) return null;
                int len = (ushort)Marshal.ReadInt16(b);
                IntPtr s = Marshal.ReadIntPtr(b, IntPtr.Size);
                return s == IntPtr.Zero ? null : Marshal.PtrToStringUni(s, len / 2);
            }
            finally { Marshal.FreeHGlobal(b); }
        }

        /// <summary>The path of a process we may not open (services of other users, for example).</summary>
        private static string PathWithoutHandle(int pid)
        {
            const int cap = 2048;
            IntPtr b = Marshal.AllocHGlobal(cap);
            IntPtr info = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Native.SYSTEM_PROCESS_ID_INFORMATION)));
            try
            {
                var q = new Native.SYSTEM_PROCESS_ID_INFORMATION { ProcessId = new IntPtr(pid), Length = 0, MaximumLength = cap, Buffer = b };
                Marshal.StructureToPtr(q, info, false);
                int got;
                if (Native.NtQuerySystemInformation(88, info, Marshal.SizeOf(q), out got) != 0) return null;
                q = (Native.SYSTEM_PROCESS_ID_INFORMATION)Marshal.PtrToStructure(info, typeof(Native.SYSTEM_PROCESS_ID_INFORMATION));
                return ToDosPath(Marshal.PtrToStringUni(b, q.Length / 2));
            }
            finally { Marshal.FreeHGlobal(b); Marshal.FreeHGlobal(info); }
        }

        private static string ToDosPath(string nt)
        {
            if (string.IsNullOrEmpty(nt)) return null;
            if (_drives == null)
            {
                var d = new List<KeyValuePair<string, string>>();
                foreach (string drive in Environment.GetLogicalDrives())
                {
                    var sb = new StringBuilder(512);
                    if (Native.QueryDosDevice(drive.Substring(0, 2), sb, 512) > 0) d.Add(new KeyValuePair<string, string>(sb + "\\", drive));
                }
                _drives = d;
            }
            foreach (var kv in _drives) if (nt.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase)) return kv.Value + nt.Substring(kv.Key.Length);
            return nt;
        }
    }
}
