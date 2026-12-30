using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Tmn
{
    /// <summary>Answers "what is using port 3000?".</summary>
    public static class Ports
    {
        public static HashSet<int> PidsOn(int port)
        {
            var res = new HashSet<int>();
            // (family, row size, offset of local port, offset of pid)
            Read(true, 2, 24, 8, 20, port, res);
            Read(true, 23, 56, 20, 52, port, res);
            Read(false, 2, 12, 4, 8, port, res);
            Read(false, 23, 28, 20, 24, port, res);
            return res;
        }

        /// <summary>Which processes talk to each other on this PC right now, through its own network address.</summary>
        public static List<KeyValuePair<int, int>> Links()
        {
            var ends = new List<int[]>();   // own port, other port, process
            foreach (bool six in new[] { false, true })
            {
                int size = 0, af = six ? 23 : 2, row = six ? 56 : 24;
                Native.GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, 4, 0); if (size <= 0) continue;   // 4: connections with their process
                size += 8192; IntPtr b = Marshal.AllocHGlobal(size);
                try
                {
                    if (Native.GetExtendedTcpTable(b, ref size, false, af, 4, 0) != 0) continue;
                    int n = Marshal.ReadInt32(b);
                    for (int i = 0; i < n; i++)
                    {
                        int at = 4 + i * row; Func<int, int> num = o => Marshal.ReadInt32(b, at + o); Func<int, int> port = o => ((num(o) & 0xFF) << 8) | ((num(o) >> 8) & 0xFF);
                        if (num(six ? 48 : 0) != 5) continue;   // established
                        bool own = six ? num(0) == 0 && num(4) == 0 && num(8) == 0 && num(12) == 0x01000000 : (num(4) & 0xFF) == 127;
                        if (own) ends.Add(new[] { port(six ? 20 : 8), port(six ? 44 : 16), num(six ? 52 : 20) });
                    }
                }
                finally { Marshal.FreeHGlobal(b); }
            }
            var res = new List<KeyValuePair<int, int>>();
            foreach (var a in ends) foreach (var c in ends) if (a[0] == c[1] && a[1] == c[0] && a[2] != c[2]) res.Add(new KeyValuePair<int, int>(a[2], c[2]));
            return res;
        }

        private static void Read(bool tcp, int af, int row, int portAt, int pidAt, int port, HashSet<int> into)
        {
            int size = 0;
            int cls = tcp ? 3 /* listeners with pid */ : 1;
            if (tcp) Native.GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, cls, 0);
            else Native.GetExtendedUdpTable(IntPtr.Zero, ref size, false, af, cls, 0);
            if (size <= 0) return;
            size += 4096;
            IntPtr b = Marshal.AllocHGlobal(size);
            try
            {
                uint err = tcp ? Native.GetExtendedTcpTable(b, ref size, false, af, cls, 0) : Native.GetExtendedUdpTable(b, ref size, false, af, cls, 0);
                if (err != 0) return;
                int n = Marshal.ReadInt32(b);
                for (int i = 0; i < n; i++)
                {
                    int at = 4 + i * row;
                    int raw = Marshal.ReadInt32(b, at + portAt);
                    int p = ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);
                    if (p == port) into.Add(Marshal.ReadInt32(b, at + pidAt));
                }
            }
            finally { Marshal.FreeHGlobal(b); }
        }
    }

    /// <summary>Answers "what is keeping this file open?" using Windows' own Restart Manager.</summary>
    public static class FileLocks
    {
        /// <summary>The files in a folder and everything below it. Folders that may not be read are skipped, not the end of the search.</summary>
        /// <param name="all">false if some folders couldn't be read or there were more files than max.</param>
        public static List<string> FilesIn(string folder, int max, out bool all)
        {
            var res = new List<string>(); var todo = new Stack<string>(); todo.Push(folder); all = true;
            while (todo.Count > 0)
            {
                string d = todo.Pop();
                try
                {
                    foreach (string f in System.IO.Directory.EnumerateFiles(d)) { if (res.Count >= max) { all = false; return res; } res.Add(f); }
                    foreach (string s in System.IO.Directory.EnumerateDirectories(d))
                        if ((System.IO.File.GetAttributes(s) & System.IO.FileAttributes.ReparsePoint) == 0) todo.Push(s);   // a link could lead round in circles
                }
                catch (UnauthorizedAccessException) { all = false; }
                catch (System.IO.IOException) { all = false; }
            }
            return res;
        }

        public static HashSet<int> PidsHolding(string[] files)
        {
            var res = new HashSet<int>();
            uint h;
            if (Native.RmStartSession(out h, 0, new StringBuilder(64)) != 0) return res;
            try
            {
                if (Native.RmRegisterResources(h, (uint)files.Length, files, 0, IntPtr.Zero, 0, null) != 0) return res;
                uint needed, count = 0, reasons = 0;
                int rc = Native.RmGetList(h, out needed, ref count, null, ref reasons);
                for (int tries = 0; rc == 234 && tries < 5; tries++)
                {
                    count = needed + 4;
                    var info = new Native.RM_PROCESS_INFO[count];
                    rc = Native.RmGetList(h, out needed, ref count, info, ref reasons);
                    if (rc == 0) for (int i = 0; i < count; i++) res.Add(info[i].Process.ProcessId);
                }
            }
            finally { Native.RmEndSession(h); }
            return res;
        }
    }

    public static class Dialogs
    {
        /// <summary>Every visible window of these processes that is big enough to be talking to someone, dialogs included.</summary>
        public static HashSet<IntPtr> WindowsOf(HashSet<int> pids)
        {
            var res = new HashSet<IntPtr>();
            Native.EnumWindows((h, l) =>
            {
                uint pid; Native.GetWindowThreadProcessId(h, out pid);
                if (!pids.Contains((int)pid) || !Native.IsWindowVisible(h)) return true;
                int cloaked; if (Native.DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                Native.RECT r; if (Native.GetWindowRect(h, out r) && r.Right - r.Left >= 160 && r.Bottom - r.Top >= 80) res.Add(h);
                return true;
            }, IntPtr.Zero);
            return res;
        }
    }

    /// <summary>Answers "which program does this window belong to?".</summary>
    public static class WindowPick
    {
        public static int PidUnderPointer()
        {
            Native.POINT pt;
            Native.GetCursorPos(out pt);
            IntPtr w = Native.WindowFromPoint(pt);
            if (w == IntPtr.Zero) return 0;
            IntPtr root = Native.GetAncestor(w, 2);
            if (root == IntPtr.Zero) root = w;
            uint pid;
            Native.GetWindowThreadProcessId(root, out pid);
            if (Native.ClassName(root) == "ApplicationFrameWindow")
            {
                uint frame = pid, real = 0;
                Native.EnumChildWindows(root, (c, l) =>
                {
                    uint cp; Native.GetWindowThreadProcessId(c, out cp);
                    if (cp != frame) { real = cp; return false; }
                    return true;
                }, IntPtr.Zero);
                if (real != 0) pid = real;
            }
            return (int)pid;
        }
    }

    /// <summary>Plain-language answers for the names people most often wonder about.</summary>
    public static class Explain
    {
        private static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "svchost.exe", "Runs the services Windows needs: network, sound, updates, printing and more. Many of these at once is normal." },
            { "dwm.exe", "Draws every window on your screen." },
            { "explorer.exe", "The taskbar, the desktop, the Start button and your folder windows." },
            { "lsass.exe", "Checks passwords and keeps you signed in." },
            { "csrss.exe", "A core part of Windows. The PC stops without it." },
            { "winlogon.exe", "Handles signing in and locking." },
            { "services.exe", "Starts and watches Windows services." },
            { "smss.exe", "Starts your Windows session." },
            { "wininit.exe", "Starts the core of Windows when the PC boots." },
            { "system", "The Windows kernel and its drivers. High use here usually points to a driver or disk activity." },
            { "registry", "Keeps the Windows settings database in memory." },
            { "memory compression", "Squeezes memory that isn't in use so more fits. High memory here is a good thing." },
            { "memcompression", "Squeezes memory that isn't in use so more fits. High memory here is a good thing." },
            { "fontdrvhost.exe", "Draws fonts in a protected space." },
            { "msmpeng.exe", "Microsoft Defender antivirus. It gets busy during scans and when many files change." },
            { "nissrv.exe", "Microsoft Defender's network protection." },
            { "searchindexer.exe", "Indexes your files so search is fast. Busy after many files change, then quiet." },
            { "searchhost.exe", "The search box in the taskbar and Start." },
            { "startmenuexperiencehost.exe", "The Start menu." },
            { "shellexperiencehost.exe", "Notification area, calendar and other taskbar pop-ups." },
            { "shellhost.exe", "Quick settings and other taskbar pop-ups." },
            { "runtimebroker.exe", "Checks permissions for Store apps." },
            { "sihost.exe", "Runs Start, the taskbar and notifications." },
            { "taskhostw.exe", "Runs scheduled Windows tasks." },
            { "ctfmon.exe", "Handles keyboard layouts and text input." },
            { "audiodg.exe", "Processes sound. High use often comes from sound effects or a driver." },
            { "spoolsv.exe", "Sends documents to your printer." },
            { "tiworker.exe", "Installs Windows updates. It finishes by itself; let it." },
            { "trustedinstaller.exe", "Installs Windows updates. It finishes by itself; let it." },
            { "wmiprvse.exe", "Answers questions about the PC for other programs. If it stays busy, another program keeps asking." },
            { "dllhost.exe", "Runs small Windows components, such as photo thumbnails." },
            { "conhost.exe", "Draws a console window for a command-line program." },
            { "applicationframehost.exe", "Draws the frame around Store apps." },
            { "textinputhost.exe", "The touch keyboard and emoji panel." },
            { "smartscreen.exe", "Checks downloads and apps before they run." },
            { "securityhealthservice.exe", "Reports the state of Windows Security." },
            { "compattelrunner.exe", "Collects compatibility data for Windows updates. Busy for a while, then it ends." },
            { "node.exe", "Runs JavaScript programs, often a developer tool or a local web server." },
            { "python.exe", "Runs a Python script." },
            { "powershell.exe", "A command line, or a script using it." },
            { "cmd.exe", "A command prompt, or a batch file." },
            { "msedgewebview2.exe", "Shows web content inside another program." },
            { "chrome.exe", "A web browser. Every tab and extension is a process of its own, so many are normal." },
            { "msedge.exe", "A web browser. Every tab and extension is a process of its own, so many are normal." },
            { "firefox.exe", "A web browser. It splits its tabs over several processes, so many are normal." },
            { "brave.exe", "A web browser. Every tab and extension is a process of its own, so many are normal." },
            { "opera.exe", "A web browser. Every tab and extension is a process of its own, so many are normal." },
            { "onedrive.exe", "Keeps your files the same on this PC and in OneDrive. Busy while it copies many files." },
            { "dropbox.exe", "Keeps your files the same on this PC and in Dropbox. Busy while it copies many files." },
            { "googledrivefs.exe", "Keeps your files the same on this PC and in Google Drive. Busy while it copies many files." },
            { "steam.exe", "The Steam game store and library. It downloads and unpacks games in the background." },
            { "steamwebhelper.exe", "Draws the pages of Steam." },
            { "epicgameslauncher.exe", "The Epic game store and library." },
            { "discord.exe", "Chat and voice calls." },
            { "ms-teams.exe", "Chat and meetings." },
            { "slack.exe", "Chat for work." },
            { "spotify.exe", "Plays music." },
            { "code.exe", "Visual Studio Code, an editor for programmers. Its extensions can keep it busy." },
            { "java.exe", "Runs a program written in Java." },
            { "javaw.exe", "Runs a program written in Java." },
            { "dart.exe", "Runs tools for apps made with Dart and Flutter." },
            { "flutter_tester.exe", "Runs tests of an app made with Flutter. It ends when they are done." },
            { "adb.exe", "Connects Android phones for developers." },
            { "docker desktop.exe", "Runs containers for developers." },
            { "vmmem", "The memory and processor of a virtual machine, such as Linux on Windows or Docker." },
            { "vmmemwsl", "The memory and processor of Linux on Windows." },
            { "git.exe", "Keeps versions of source code." },
            { "officeclicktorun.exe", "Keeps Microsoft Office up to date." },
            { "runner.listener.exe", "Waits for jobs from GitHub and runs them on this PC." },
            { "parsecd.exe", "Shows this PC's screen on another device." },
            { "obs64.exe", "Records or streams the screen." },
            { "winword.exe", "Microsoft Word." }, { "excel.exe", "Microsoft Excel. Large workbooks can keep it busy." }, { "powerpnt.exe", "Microsoft PowerPoint." },
            { "outlook.exe", "Microsoft Outlook, for mail and calendar." }, { "olk.exe", "The new Outlook, for mail and calendar." }, { "onenote.exe", "Microsoft OneNote." },
            { "zoom.exe", "Video meetings." }, { "whatsapp.exe", "Chat and calls." }, { "telegram.exe", "Chat and calls." }, { "skype.exe", "Chat and calls." }, { "signal.exe", "Chat and calls." },
            { "thunderbird.exe", "Mail and calendar." }, { "vlc.exe", "Plays video and music." }, { "acrobat.exe", "Opens PDF files." }, { "acrord32.exe", "Opens PDF files." },
            { "photoshop.exe", "Edits pictures. It uses a lot of memory by design." }, { "blender.exe", "Makes 3D pictures and films. Rendering uses everything the PC has." },
            { "devenv.exe", "Visual Studio, for programmers." }, { "eadesktop.exe", "The EA game store and library." }, { "battle.net.exe", "The Battle.net game store and library." }, { "upc.exe", "The Ubisoft game store and library." },
            { "phoneexperiencehost.exe", "Phone Link: connects your phone to this PC." }, { "widgets.exe", "The widgets board in the taskbar." }, { "gamebar.exe", "The Xbox Game Bar, opened with Windows+G." },
            { "nvcontainer.exe", "Background services of the NVIDIA graphics driver." }, { "rtkauduservice64.exe", "Part of the Realtek sound driver." },
            { "backgroundtaskhost.exe", "Runs short background work for Store apps." },
            { "searchprotocolhost.exe", "Reads files so that search can find them." },
            { "mousocoreworker.exe", "Looks for and downloads Windows updates." }
        };

        // These live in the Windows folder and nowhere else. Bad programs like to borrow their names.
        private static readonly HashSet<string> OfWindows = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "svchost.exe", "dwm.exe", "explorer.exe", "lsass.exe", "csrss.exe", "winlogon.exe", "services.exe", "smss.exe",
            "wininit.exe", "fontdrvhost.exe", "searchindexer.exe", "searchhost.exe", "startmenuexperiencehost.exe", "shellexperiencehost.exe", "runtimebroker.exe", "sihost.exe", "taskhostw.exe", "ctfmon.exe", "audiodg.exe", "spoolsv.exe",
            "tiworker.exe", "trustedinstaller.exe", "wmiprvse.exe", "dllhost.exe", "applicationframehost.exe", "smartscreen.exe" };
        public const string Borrowed = "Has the name of a part of Windows, but doesn\u2019t run from the Windows folder. If you don\u2019t know it, check it with your antivirus.";

        public static string For(Proc p)
        {
            string s; if (!Known.TryGetValue(p.Name, out s)) return null;
            return p.Id != null && p.Id.Path != null && !p.Id.InWindowsDir && OfWindows.Contains(p.Name) ? Borrowed : s;
        }
    }
}
