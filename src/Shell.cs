using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Tmn
{
    /// <summary>Names and icons as Windows itself shows them, and launching things.</summary>
    internal static class Shell
    {
        private static readonly ConcurrentDictionary<string, string> Names = new ConcurrentDictionary<string, string>();

        public static string AppName(string appId)
        {
            return Names.GetOrAdd(appId, id =>
            {
                try
                {
                    var iid = typeof(Native.IShellItem).GUID;
                    object o;
                    if (Native.SHCreateItemFromParsingName("shell:AppsFolder\\" + id, IntPtr.Zero, ref iid, out o) != 0) return "";
                    IntPtr s;
                    ((Native.IShellItem)o).GetDisplayName(0, out s);
                    string n = Marshal.PtrToStringUni(s);
                    Marshal.FreeCoTaskMem(s);
                    Marshal.ReleaseComObject(o);
                    return n;
                }
                catch { return ""; }
            });
        }

        // Icons load one at a time on their own thread so the list never waits for a slow disk.
        private static readonly BlockingCollection<Tuple<string, Action<ImageSource>>> Queue = new BlockingCollection<Tuple<string, Action<ImageSource>>>();
        private static readonly ConcurrentDictionary<string, ImageSource> Icons = new ConcurrentDictionary<string, ImageSource>();
        private static Thread _thread;

        /// <summary>Real pixels per unit of the window. Icons are asked for in exactly the size they are drawn in, because every other size blurs.</summary>
        public static double Scale = 1;
        public const int Small = 24, Big = 48;

        public static void Icon(string appId, string path, Action<ImageSource> done, int size = Small)
        {
            string key = appId != null ? "shell:AppsFolder\\" + appId : path;
            if (key == null) return;
            key = (int)Math.Round(size * Scale) + "|" + key;
            ImageSource hit;
            if (Icons.TryGetValue(key, out hit)) { if (hit != null) done(hit); return; }
            if (_thread == null)
            {
                _thread = new Thread(Work) { IsBackground = true, Name = "Icons", Priority = ThreadPriority.BelowNormal };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
            }
            Queue.Add(Tuple.Create(key, done));
        }

        private static void Work()
        {
            foreach (var job in Queue.GetConsumingEnumerable())
            {
                var dispatcher = Application.Current == null ? null : Application.Current.Dispatcher;
                if (Icons.Count > 200) Icons.Clear();   // rows keep their own icon, so nothing on screen changes
                var img = Icons.GetOrAdd(job.Item1, k => { try { return Load(k); } catch { return null; } });
                if (img != null && dispatcher != null) dispatcher.BeginInvoke(job.Item2, img);
            }
        }

        private static ImageSource Load(string key)
        {
            var iid = typeof(Native.IShellItemImageFactory).GUID;
            int cut = key.IndexOf('|'), px = int.Parse(key.Substring(0, cut)); key = key.Substring(cut + 1);
            object o;
            if (Native.SHCreateItemFromParsingName(Identities.OnDisk(key), IntPtr.Zero, ref iid, out o) != 0) return null;
            IntPtr bmp;
            int hr = ((Native.IShellItemImageFactory)o).GetImage(new Native.SIZE { Cx = px, Cy = px }, 4, out bmp);
            Marshal.ReleaseComObject(o);
            if (hr != 0) return null;
            try { return FromBitmap(bmp); } finally { Native.DeleteObject(bmp); }
        }

        /// <summary>WPF's own conversion drops transparency, so copy the pixels.</summary>
        private static ImageSource FromBitmap(IntPtr bmp)
        {
            Native.BITMAP b;
            Native.GetObject(bmp, Marshal.SizeOf(typeof(Native.BITMAP)), out b);
            var bi = new Native.BITMAPINFOHEADER { Size = 40, Width = b.Width, Height = -b.Height, Planes = 1, BitCount = 32 };
            var px = new byte[b.Width * b.Height * 4];
            IntPtr dc = Native.GetDC(IntPtr.Zero);
            Native.GetDIBits(dc, bmp, 0, (uint)b.Height, px, ref bi, 0);
            Native.ReleaseDC(IntPtr.Zero, dc);
            var src = BitmapSource.Create(b.Width, b.Height, 96, 96, FormatOf(px), null, px, b.Width * 4);
            src.Freeze();
            return src;
        }

        /// <summary>Windows doesn't say how an icon's edges are stored. A colour brighter than its own opacity can only be the plain kind;
        /// reading that as the other kind gives every icon a jagged, bright rim.</summary>
        internal static PixelFormat FormatOf(byte[] px)
        {
            bool alpha = false;
            for (int i = 0; i + 3 < px.Length; i += 4)
            {
                byte a = px[i + 3]; if (a != 0) alpha = true;
                if (a != 0 && (px[i] > a + 2 || px[i + 1] > a + 2 || px[i + 2] > a + 2)) return PixelFormats.Bgra32;
            }
            return alpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32;
        }

        /// <summary>By its full path: by name alone, Windows would first look in the folder TMN was opened from.</summary>
        public static void Explorer(string args)
        {
            Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), args);
        }

        /// <summary>Starts a program again, always without admin rights even if TMN has them.</summary>
        public static bool Launch(string appId, string path, string args)
        {
            try
            {
                if (appId != null) { Explorer("shell:AppsFolder\\" + appId); return true; }
                if (path == null || !File.Exists(Identities.OnDisk(path))) return false;
                if (Elevated.IsAdmin) { Explorer("\"" + path + "\""); return true; }
                Process.Start(new ProcessStartInfo(path, args ?? "") { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(path) });
                return true;
            }
            catch { return false; }
        }

        /// <summary>Finds what "regedit", "services.msc" or "C:\\x\\y.exe -a" would open. Null if that is nothing we know.</summary>
        public static Tuple<string, string> Resolve(string typed)
        {
            string s = (typed ?? "").Trim();
            if (s.Length < 2 || s[0] == ':') return null;
            string whole = FindExe(s.Trim('"'));
            if (whole != null) return Tuple.Create(whole, "");
            int cut = s[0] == '"' ? s.IndexOf('"', 1) + 1 : s.IndexOf(' ');
            if (cut <= 1) return null;
            string exe = FindExe(s.Substring(0, cut).Trim('"'));
            return exe == null ? null : Tuple.Create(exe, s.Substring(cut).Trim());
        }

        private static readonly string[] Runnable = { ".exe", ".msc", ".cmd", ".bat", ".com" };
        private static string FindExe(string name)
        {
            try
            {
                if (name.Length < 2 || name.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || name.IndexOfAny(new[] { '*', '?', '/' }) >= 0) return null;
                bool typed = Array.IndexOf(Runnable, Path.GetExtension(name).ToLowerInvariant()) >= 0;
                var names = typed ? new[] { name } : Array.ConvertAll(Runnable, x => name + x);
                // Only full paths on this PC's own drives: asking a network that doesn't answer would stall the window while someone types.
                if (name.IndexOf('\\') >= 0) return name.Length > 3 && name[1] == ':' && name[2] == '\\' && IsLocal(name) ? Array.Find(names, File.Exists) : null;
                // Windows' own programs first, so that nothing else can take the name of one.
                string found = InFolders(Environment.SystemDirectory + ";" + Environment.GetFolderPath(Environment.SpecialFolder.Windows), names);
                if (found != null) return found;
                foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
                    using (var k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + names[0]))
                    {
                        string v = k == null ? null : k.GetValue(null) as string;
                        if (v != null && File.Exists(v = Environment.ExpandEnvironmentVariables(v).Trim('"'))) return v;
                    }
                return InFolders(Environment.GetEnvironmentVariable("PATH") ?? "", names);
            }
            catch (ArgumentException) { } catch (NotSupportedException) { } catch (System.Security.SecurityException) { } catch (UnauthorizedAccessException) { } catch (IOException) { }
            return null;
        }

        private static string InFolders(string folders, string[] names)
        {
            foreach (string dir in folders.Split(';'))
            {
                string d = dir.Trim().Trim('"');
                if (d.Length < 3 || d[1] != ':' || !IsLocal(d)) continue;
                foreach (string n in names) { string f = d.TrimEnd('\\') + "\\" + n; if (File.Exists(f)) return f; }
            }
            return null;
        }

        private static bool IsLocal(string path) { return char.IsLetter(path[0]) && new DriveInfo(path.Substring(0, 1)).DriveType != DriveType.Network; }

        /// <summary>Opens what the person typed. Null when it worked, otherwise what to tell them.</summary>
        public static string Run(string path, string args, bool admin)
        {
            try { Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = true, Verb = admin ? "runas" : "", WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) }); return null; }
            catch (System.ComponentModel.Win32Exception e) { return e.NativeErrorCode == 1223 ? L.T("Nothing was opened.") : L.F("Windows couldn\u2019t open it: {0}", e.Message); }
        }

        private static readonly string Pretend = Environment.GetEnvironmentVariable("TMN_NOSHELL");   // for the tests
        /// <summary>The desktop and taskbar are gone. PCs set up to run something else instead of Explorer don't count.</summary>
        public static bool DesktopMissing()
        {
            if (Pretend != null) return Pretend == "1";
            if (Native.GetShellWindow() != IntPtr.Zero) return false;
            // PCs without a desktop on purpose would otherwise pay for this every second.
            if ((DateTime.UtcNow - _asked).TotalSeconds < 10) return _missing;
            _missing = NoShellWanted() == false; _asked = DateTime.UtcNow; return _missing;
        }
        private static DateTime _asked; private static bool _missing;
        /// <summary>True when this PC is set up to have no Windows desktop.</summary>
        private static bool NoShellWanted()
        {
            // A single remote program over Remote Desktop has no desktop either, on purpose.
            foreach (var p in Process.GetProcessesByName("rdpshell")) using (p) if (p.SessionId == Grouper.MySession) return true;
            // Policy first: that is how managed PCs choose something else.
            foreach (string key in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon" })
                foreach (var hive in new[] { Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryHive.LocalMachine })
                    using (var root = Elevated.Hive(hive))
                    using (var k = root.OpenSubKey(key))
                    {
                        string v = k == null ? null : k.GetValue("Shell") as string;
                        if (!string.IsNullOrEmpty(v)) return v.IndexOf("explorer.exe", StringComparison.OrdinalIgnoreCase) < 0;
                    }
            return false;
        }

        public static void ShowInFolder(string path) { try { Explorer("/select,\"" + path + "\""); } catch { } }
        public static void Open(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }
    }
}
