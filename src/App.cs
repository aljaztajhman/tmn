using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Tmn
{
    public static class Entry
    {
        [STAThread]
        public static int Main(string[] args)
        {
            // TMN often sits in Downloads. Nothing beside it may be loaded in place of a part of Windows, so this comes before anything else is needed.
            Native.SetDefaultDllDirectories(0x800);
            return Open(args);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Open(string[] args)
        {
            int? helper = Elevated.Handle(args);
            if (helper.HasValue) return helper.Value;

            if (args.Length == 1 && args[0] == "--check") return Check();
            if (args.Length == 1 && args[0] == "--measure")
            {
                // Windows may wait for what it runs once. Never hold up the sign-in that is being measured.
                using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Elevated.ExePath, "--measuring") { UseShellExecute = false })) return 0;
            }
            if (args.Length == 1 && args[0] == "--measuring") return SignInRecord.Run(() => false, true) ? 0 : 1;

            bool first;
            string scope = Elevated.IsAdmin ? "admin" : "user";
            string test = Environment.GetEnvironmentVariable("TMN_INSTANCE") ?? "";   // lets the UI tests run beside a normal copy
            using (var mutex = OnlyOne("Local\\TMN-" + scope + test, out first))
            using (var show = Signal(EventResetMode.ManualReset, "Local\\TMN-show-" + scope + test))
            using (var here = Signal(EventResetMode.ManualReset, "Local\\TMN-here-" + scope + test))
            using (var leave = Signal(EventResetMode.AutoReset, "Local\\TMN-leave-" + scope + test))
            {
                string card = "Local\\TMN-version-" + scope + test;
                bool tried = !first && (Running(card) < Mine || Array.IndexOf(args, "--updated") >= 0 || Array.IndexOf(args, "--again") >= 0);   // a copy that has just been updated, or speaks another language now, asked for this
                if (tried)
                {
                    // This is a newer TMN than the one that is open. Showing the old window would look as if the update did nothing.
                    leave.Set();
                    try { first = mutex.WaitOne(6000); } catch (AbandonedMutexException) { first = true; }
                    leave.Reset(); show.Reset();
                }
                if (!first && !tried)   // one that was told to leave and didn't is stuck: no point in waiting for it again
                {
                    // Hand over to the copy that is already open. If it doesn't answer it is stuck, and a stuck
                    // task manager must never be the reason you can't open one.
                    Native.AllowSetForegroundWindow(-1);
                    here.Reset(); show.Set();
                    if (here.WaitOne(6000)) return 0;
                }
                // .NET notes which code opening TMN needs, and prepares it on a second core next time.
                try { Directory.CreateDirectory(Settings.Folder); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                System.Runtime.ProfileOptimization.SetProfileRoot(Settings.Folder); System.Runtime.ProfileOptimization.StartProfile("start.profile");
                Settings.Load(); Speak();
                bool quiet = Array.IndexOf(args, "--background") >= 0 && Settings.Tray;
                Pacer.Hurry(!quiet);
                MemoryMappedFile mark = null;
                try { mark = MemoryMappedFile.CreateOrOpen(card, 64); using (var v = mark.CreateViewAccessor()) { v.Write(0, Mine.Major); v.Write(4, Mine.Minor); v.Write(8, Mine.Build); } } catch (IOException) { }
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (s, e) => { Log.Write(e.Exception); e.Handled = true; };
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write(e.ExceptionObject as Exception);
                // Loading the graphics driver takes 20 MB or more, for a window that hardly moves. Without it TMN also opens when that driver is the problem.
                RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                app.Resources.MergedDictionaries.Add(Themes.Load("Theme.Dark"));
                app.Resources.MergedDictionaries.Add(Themes.Load("Styles"));
                Themes.Apply();
                var w = new MainWindow();
                app.MainWindow = w;
                var bell = new Thread(() =>
                {
                    try
                    {
                        var bells = new WaitHandle[] { show, leave };
                        while (true)
                        {
                            if (WaitHandle.WaitAny(bells) == 1) { app.Dispatcher.BeginInvoke(new Action(w.Quit)); return; }
                            show.Reset(); app.Dispatcher.BeginInvoke(new Action(() => { here.Set(); w.BringUp(); }));
                        }
                    }
                    catch (ObjectDisposedException) { }   // TMN is closing
                }) { IsBackground = true, Name = "Bell" };
                bell.Start();
                try { w.Start(quiet, Array.IndexOf(args, "--updated") >= 0); }
                catch (Exception e)
                {
                    Log.Write(e);
                    MessageBox.Show(L.F("TMN couldn\u2019t start: {0}\n\nDetails are in {1}", e.Message, Settings.Folder + "\\errors.log"), "TMN");
                    return 1;
                }
                int code = app.Run();
                w.Dispose();
                GC.KeepAlive(mutex); if (mark != null) mark.Dispose();
                return code;
            }
        }

        // Another program may have taken one of these names. Then this copy does without: a task manager has to open.
        private static Mutex OnlyOne(string name, out bool first)
        {
            try { return new Mutex(true, name, out first); }
            catch (WaitHandleCannotBeOpenedException) { } catch (UnauthorizedAccessException) { } catch (IOException) { }
            first = true; return new Mutex(true);
        }
        private static EventWaitHandle Signal(EventResetMode mode, string name)
        {
            try { return new EventWaitHandle(false, mode, name); }
            catch (WaitHandleCannotBeOpenedException) { } catch (UnauthorizedAccessException) { } catch (IOException) { }
            return new EventWaitHandle(false, mode);
        }

        /// <summary>Opens everything once where nobody sees it, reads the PC once, and leaves. 0 means this copy works here.
        /// It touches no settings and no other copy, so it can run while an older TMN is open.</summary>
        private static int Check()
        {
            try
            {
                Exception wrong = null;
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (s, e) => { wrong = e.Exception; e.Handled = true; };
                Settings.Load(); Speak();
                app.Resources.MergedDictionaries.Add(Themes.Load("Theme.Dark"));
                app.Resources.MergedDictionaries.Add(Themes.Load("Styles"));
                Themes.Apply();
                var w = new MainWindow();
                w.TryOut();
                if (wrong != null) throw wrong;
                return 0;
            }
            catch (Exception e) { Log.Write(e); return 1; }
        }

        private static void Speak() { L.Choose((Elevated.IsAdmin ? null : Environment.GetEnvironmentVariable("TMN_LANGUAGE")) ?? Settings.Language); }

        /// <summary>This copy's version. The tests can pretend to be an older one.</summary>
        internal static readonly Version Mine = Clean(Elevated.IsAdmin ? null : Environment.GetEnvironmentVariable("TMN_AS"));
        private static Version Clean(string pretend)
        {
            Version v;
            if (pretend == null || !Version.TryParse(pretend, out v)) v = Assembly.GetExecutingAssembly().GetName().Version;
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        /// <summary>The version of the copy that is open. One that doesn't say counts as current.</summary>
        private static Version Running(string card)
        {
            try
            {
                using (var m = MemoryMappedFile.OpenExisting(card, MemoryMappedFileRights.Read))
                using (var v = m.CreateViewAccessor(0, 12, MemoryMappedFileAccess.Read)) return new Version(v.ReadInt32(0), v.ReadInt32(4), v.ReadInt32(8));
            }
            catch (IOException) { return Mine; }
            catch (UnauthorizedAccessException) { return Mine; }
            catch (ArgumentException) { return Mine; }   // someone else wrote that
        }
    }

    /// <summary>TMN is needed most when other programs take all of the processor. While its window is open it goes first, like
    /// Windows Task Manager does. It needs very little, so nobody else notices. Minimized, it waits its turn like everyone.</summary>
    internal static class Pacer
    {
        private static readonly object Lock = new object(); private static bool? _now;
        public static void Hurry(bool on)
        {
            lock (Lock) { if (_now == on) return; _now = on; Native.SetPriorityClass(Native.GetCurrentProcess(), on ? 0x80u : 0x20u); }
        }
        /// <summary>For a thread whose work can wait: it only gets processor and disk time that nobody else wants, however high TMN itself stands.</summary>
        public static void StepAside() { Native.SetThreadPriority(Native.GetCurrentThread(), 0x10000); }
    }

    internal static class Log
    {
        /// <summary>The admin helper writes nothing: where the log goes is up to whoever started it.</summary>
        public static bool Off;
        public static void Write(Exception e)
        {
            if (Off) return;
            try { Directory.CreateDirectory(Settings.Folder); string f = Path.Combine(Settings.Folder, "errors.log"); if (File.Exists(f) && new FileInfo(f).Length > 1 << 20) File.Delete(f); File.AppendAllText(f, DateTime.Now.ToString("s") + " " + e + "\r\n\r\n"); } catch { }
        }
    }

    internal static class Themes
    {
        public static ResourceDictionary Load(string name)
        {
            return new ResourceDictionary { Source = new Uri("pack://application:,,,/TMN;component/src/UI/" + name + ".xaml") };
        }
        public static bool Dark
        {
            get
            {
                if (Settings.Theme != "Auto") return Settings.Theme == "Dark";
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
                return v is int && (int)v == 0;
            }
        }
        public static void Apply()
        {
            // A Windows contrast theme is a need, not a taste, so it wins over TMN's own setting.
            Application.Current.Resources.MergedDictionaries[0] =
                SystemParameters.HighContrast ? Contrast(SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HotTrackColor) :
                Settings.Theme == "Contrast" ? Contrast(Colors.Black, Colors.White, Color.FromRgb(0x80, 0x80, 0xFF)) :   // only for looking at it without switching Windows over
                Load(Dark ? "Theme.Dark" : "Theme.Light");
        }

        /// <summary>The person's own colours. Nothing is said with a shade: all text is full strength and every edge is drawn.</summary>
        private static ResourceDictionary Contrast(Color back, Color ink, Color link)
        {
            Func<double, Color> mix = t => Color.FromRgb((byte)(back.R + (ink.R - back.R) * t), (byte)(back.G + (ink.G - back.G) * t), (byte)(back.B + (ink.B - back.B) * t));
            var d = new ResourceDictionary();
            foreach (string k in new[] { "Bg", "Panel", "Pop", "Knob", "Track" }) d[k] = new SolidColorBrush(back);
            foreach (string k in new[] { "Ink", "Ink2", "Ink3", "Line", "Thumb", "HeatText", "EndText", "Fill" }) d[k] = new SolidColorBrush(ink);
            foreach (string k in new[] { "Raised", "Hover", "End", "EndHover" }) d[k] = new SolidColorBrush(mix(.15));
            d["Selected"] = new SolidColorBrush(mix(.25)); d["Accent"] = new SolidColorBrush(link); d["Heat"] = new SolidColorBrush(link); d["HeatEdge"] = new SolidColorBrush(ink);
            return d;
        }
    }

    /// <summary>Lets a screen reader say what changed. That came with .NET 4.7.1, and TMN also has to open with 4.6.2: so it is looked up, not required.</summary>
    internal static class Voice
    {
        private static readonly System.Reflection.FieldInfo Live = typeof(System.Windows.Automation.AutomationProperties).GetField("LiveSettingProperty");
        public static void Watch(params FrameworkElement[] all)
        {
            var p = Live == null ? null : (DependencyProperty)Live.GetValue(null); if (p == null) return;
            foreach (var e in all) e.SetValue(p, Enum.Parse(p.PropertyType, "Polite"));
        }
        public static void Say(FrameworkElement e)
        {
            System.Windows.Automation.Peers.AutomationEvents changed;
            var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(e);   // only there when someone listens
            if (peer != null && Enum.TryParse("LiveRegionChanged", out changed)) peer.RaiseAutomationEvent(changed);
        }
    }

    internal static class Settings
    {
        public static string Theme = "Auto", Sort = "Cpu", Language = "";   // empty: English
        public static bool Numbers, Top, Tray, SeenTray, Updates = true, Alarm = true;
        public static DateTime LastLook = DateTime.MinValue;   // when it last asked for a newer version, and which one it already told about
        public static string Told = "";
        public static double Width = 1240, Height = 780;
        public static string Folder { get { return (Elevated.IsAdmin ? null : Environment.GetEnvironmentVariable("TMN_SETTINGS")) ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TMN"); } }
        private static string FilePath { get { return Path.Combine(Folder, "settings.txt"); } }

        public static void Load()
        {
            try
            {
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('='); if (i < 1) continue;
                    string k = line.Substring(0, i), v = line.Substring(i + 1);
                    double d;
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    switch (k)
                    {
                        case "theme": if (v == "Auto" || v == "Light" || v == "Dark" || v == "Contrast") Theme = v; break;
                        case "sort": if (Array.IndexOf(new[] { "Name", "Cpu", "Memory", "Gpu", "Io", "Net" }, v) >= 0) Sort = v; break;
                        case "language": Language = v; break;
                        case "top": Top = v == "1"; break;
                        case "numbers": Numbers = v == "1"; break;
                        case "tray": Tray = v == "1"; break;
                        case "updates": Updates = v != "0"; break;
                        case "alarm": Alarm = v != "0"; break;
                        case "told": Told = v; break;
                        case "lastlook": DateTime t; if (DateTime.TryParse(v, inv, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out t)) LastLook = t; break;
                        case "seentray": SeenTray = v == "1"; break;
                        case "width": if (double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out d) && d >= 400 && d < 20000) Width = d == 1160 ? 1240 : d; break;   // 1160 was the size of a new window before there was a Network column
                        case "height": if (double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out d) && d >= 300 && d < 20000) Height = d; break;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            _last = Lines();
        }

        // Two TMNs can be open, one of them as admin. Each writes only what was changed in it, or the last one closed would undo the other.
        private static string[] _last;
        private static string[] Lines() { var inv = System.Globalization.CultureInfo.InvariantCulture; return new[] { "theme=" + Theme, "language=" + Language, "sort=" + Sort, "top=" + (Top ? 1 : 0), "numbers=" + (Numbers ? 1 : 0), "tray=" + (Tray ? 1 : 0), "seentray=" + (SeenTray ? 1 : 0), "updates=" + (Updates ? 1 : 0), "alarm=" + (Alarm ? 1 : 0), "told=" + Told, "lastlook=" + LastLook.ToString("s", inv), "width=" + Width.ToString("0", inv), "height=" + Height.ToString("0", inv) }; }
        private static string[] Merge(string[] mine)
        {
            var res = (string[])mine.Clone();
            if (_last != null && File.Exists(FilePath))
                foreach (string line in File.ReadAllLines(FilePath))
                    for (int i = 0; i < mine.Length; i++)
                        if (mine[i] == _last[i] && line.StartsWith(mine[i].Substring(0, mine[i].IndexOf('=') + 1), StringComparison.Ordinal)) res[i] = line;
            _last = mine; return res;
        }

        public static void Save()
        {
            try
            {
                Disk.Write(FilePath, string.Join("\r\n", Merge(Lines())) + "\r\n");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>The shared copy is gone. What Windows should open at sign-in has to be this copy from now on.</summary>
        public static void LeaveCopy(string gone)
        {
            if (gone.Equals(Elevated.ExePath, StringComparison.OrdinalIgnoreCase)) return;
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) if (k != null && Convert.ToString(k.GetValue("TMN")).IndexOf(gone, StringComparison.OrdinalIgnoreCase) >= 0) Boot = true;
            if (SignInRecord.Planned) SignInRecord.Planned = true;
        }

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static bool Boot
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("TMN") != null; }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (value) k.SetValue("TMN", "\"" + Elevated.ExePath + "\" --background"); else k.DeleteValue("TMN", false);
            }
        }
    }
}
