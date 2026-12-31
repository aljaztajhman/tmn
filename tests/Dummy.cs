// A harmless program the tests start and end. Behaviour is chosen by the first argument.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

static class Dummy
{
    [STAThread]
    static void Main(string[] a)
    {
        string mode = a.Length > 0 ? a[0] : "sleep";
        string self = Assembly.GetExecutingAssembly().Location;
        // Big enough for TMN to think that closing it makes room.
        if (a.Length > 0 && a[a.Length - 1] == "big") { var big = new byte[90 << 20]; for (int i = 0; i < big.Length; i += 4096) big[i] = 1; AppDomain.CurrentDomain.SetData("big", big); }
        // Never outlive a forgotten test run.
        new Thread(() => { Thread.Sleep(15 * 60 * 1000); Environment.Exit(0); }) { IsBackground = true }.Start();
        if (mode == "family") for (int i = 0; i < 4; i++) Start(self, "sleep");
        // The program itself closes at once when asked; its two helpers stay behind.
        if (mode == "helpers") { Start(self, "sleep"); Start(self, "sleep"); mode = "window"; }
        // Two busy cores and 1,5 GB: heavy enough to be noticed on any PC.
        if (mode == "hog") { var b = new byte[1500 << 20]; for (int i = 0; i < b.Length; i += 4096) b[i] = 1; new Thread(() => { while (true) { } }) { IsBackground = true }.Start(); while (true) GC.KeepAlive(b); }
        if (mode == "launch") { Thread.Sleep(3000); Start(a[1], "sleep"); Thread.Sleep(-1); }
        if (mode == "burn") { while (true) { } }
        // Works hard behind a window that says what it is doing.
        if (mode == "work") { new Thread(() => { while (true) { } }) { IsBackground = true, Priority = ThreadPriority.Lowest }.Start(); mode = "window"; }
        if (mode == "memory") { var b = new byte[200 << 20]; for (int i = 0; i < b.Length; i += 4096) b[i] = 1; Thread.Sleep(-1); GC.KeepAlive(b); }
        if (mode == "lock") { var f = System.IO.File.Open(a[1], System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); Thread.Sleep(-1); GC.KeepAlive(f); }
        // The download page, in miniature: serves the files of one folder to this PC only.
        if (mode == "serve")
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, int.Parse(a[2])); l.Start();
            while (true) using (var c = l.AcceptTcpClient()) try
            {
                var s = c.GetStream(); var r = new System.IO.StreamReader(s); string first = r.ReadLine(), line; while (!string.IsNullOrEmpty(line = r.ReadLine())) { }
                string f = System.IO.Path.Combine(a[1], first.Split(' ')[1].TrimStart('/').Replace('/', '\\'));
                bool has = System.IO.File.Exists(f); var body = has ? System.IO.File.ReadAllBytes(f) : new byte[0];
                var head = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 " + (has ? "200 OK" : "404 Not Found") + "\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                s.Write(head, 0, head.Length); s.Write(body, 0, body.Length); s.Flush();
            }
            catch (System.IO.IOException) { }
        }
        // Lives beside the clock: no visible window, saves when Windows says it is about to be closed.
        if (mode == "tray") { Application.Run(new Tray(a[1])); return; }
        if (mode == "service") { System.ServiceProcess.ServiceBase.Run(new System.ServiceProcess.ServiceBase { ServiceName = "TmnQaRoom" }); return; }
        if (mode == "talk") { var c = new System.Net.Sockets.TcpClient(); c.Connect(System.Net.IPAddress.Loopback, int.Parse(a[1])); Thread.Sleep(-1); GC.KeepAlive(c); }
        // Fetches one file over and over, slowly enough to be watched.
        if (mode == "fetch") { System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)3072; while (true) { using (var c = new System.Net.WebClient()) c.DownloadData(a[1]); Thread.Sleep(300); } }
        if (mode == "listen") { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, int.Parse(a[1])); l.Start(); Thread.Sleep(-1); }
        if (mode == "late") { Thread.Sleep(12000); mode = "asks"; }   // no window at first, then one that stays open
        if (mode == "window" || mode == "unsaved" || mode == "hang" || mode == "asks" || mode == "dialog" || mode == "saves" || mode == "slow" || mode == "autosave")
        {
            var form = new Form { Text = (mode == "unsaved" ? "*" : "") + (a.Length > 1 && a[1].StartsWith("title:") ? a[1].Substring(6) : "TMN test window"), StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), Size = new Size(320, 160), ShowInTaskbar = true };
            if (mode == "asks") form.FormClosing += (s, e) => e.Cancel = true;
            if (mode == "dialog") form.FormClosing += (s, e) => { e.Cancel = MessageBox.Show(form, "Save your changes?", "TMN test", MessageBoxButtons.YesNoCancel) == DialogResult.Cancel; };
            // Saves like a real program: the window goes first, the file is finished a while later.
            if (mode == "saves") form.FormClosing += (s, e) =>
            {
                if (MessageBox.Show(form, "Save your changes?", "TMN test", MessageBoxButtons.YesNoCancel) != DialogResult.Yes) { e.Cancel = true; return; }
                form.Hide(); Thread.Sleep(4000); System.IO.File.WriteAllText(a[1], "saved");
            };
            // Takes 14 seconds to write its file after its window is gone; "slow" asks first, "autosave" doesn't.
            if (mode == "slow" || mode == "autosave") form.FormClosing += (s, e) =>
            {
                if (mode == "slow" && MessageBox.Show(form, "Save your changes?", "TMN test", MessageBoxButtons.YesNoCancel) != DialogResult.Yes) { e.Cancel = true; return; }
                form.Hide();
                using (var f = System.IO.File.Create(a[1] + ".part")) for (int i = 0; i < 28; i++) { f.Write(new byte[200000], 0, 200000); f.Flush(); Thread.Sleep(500); }
                System.IO.File.Move(a[1] + ".part", a[1]);
            };
            if (mode == "hang") form.Shown += (s, e) => Thread.Sleep(-1);
            Application.Run(form);
            return;
        }
        Thread.Sleep(-1);
    }
    sealed class Tray : Form
    {
        readonly string _file;
        public Tray(string file) { _file = file; ShowInTaskbar = false; var h = Handle; }
        protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x11 && _file == "ask") MessageBox.Show("Save?", "TMN test");
            if (m.Msg == 0x11 && _file == "no") { m.Result = IntPtr.Zero; return; }
            if (m.Msg == 0x16 && m.WParam != IntPtr.Zero) { System.IO.File.WriteAllText(_file, "saved"); Environment.Exit(0); }
            base.WndProc(ref m);
        }
    }
    static void Start(string exe, string arg) { Process.Start(new ProcessStartInfo(exe, arg) { UseShellExecute = false, CreateNoWindow = true }); }
}
