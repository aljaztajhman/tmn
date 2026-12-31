using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace Tmn
{
    // The engine needs only these two from the app.
    static class Settings { public static string Folder { get { return Path.Combine(Path.GetTempPath(), "tmn-tests"); } } }
    static class Entry { public static readonly Version Mine = new Version(0, 0, 0); }
    static class Log { public static bool Off; public static void Write(Exception e) { Console.WriteLine("  note  " + e.Message); } }

    /// <summary>Runs against the live PC. Only ever ends processes it started itself (tests\Dummy.cs).</summary>
    static class Tests
    {
        static int _pass, _fail;
        static string _dummy;
        static readonly List<Process> Mine = new List<Process>();

        static void Check(string what, bool ok, string extra = "")
        {
            if (ok) _pass++; else _fail++;
            Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what + (extra.Length > 0 ? "  [" + extra + "]" : ""));
        }
        static Process Start(string args, string exe = null)
        {
            var p = Process.Start(new ProcessStartInfo(exe ?? _dummy, args) { UseShellExecute = false, CreateNoWindow = true });
            Mine.Add(p); return p;
        }
        static Program Find(Snapshot s, Process p) { return s.Programs.Find(g => g.Procs.Exists(x => x.Pid == p.Id)); }
        static bool Alive(int pid) { try { using (var p = Process.GetProcessById(pid)) return !p.HasExited; } catch { return false; } }

        [STAThread]
        static int Main(string[] a)
        {
            string part = a.Length > 0 ? a[0] : "";
            if (part == "make-past") { MakePast(a[1]); return 0; }
            var parts = new Dictionary<string, Action> { { "rules", () => { Order(); Rules(); UpdateRules(); LoadRules(); SlowdownRules(); PastRules(); MemoryRules(); Languages(); ReliefRules(); NewsRules(); AlarmRules(); FactRules(); OffenderRules(); OptimizeRules(); SetupRules(); StartupLeak(); SignInRules(); AutostartRules(); } }, { "live", Live }, { "kill", () => { Killing(); Leaving(); } }, { "windows", KillingWindows },
                { "hang", Hanging }, { "lookups", () => { LookupTests(); StartupTests(); } } };
            // Each part gets its own copy of the test program, so parts can run side by side.
            string dir = Path.Combine(Path.GetTempPath(), "tmn-tests", Process.GetCurrentProcess().Id + "");
            Directory.CreateDirectory(dir);
            _dummy = Path.Combine(dir, "TmnTestDummy.exe");
            File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TmnTestDummy.exe"), _dummy, true);
            Console.WriteLine("== " + part + ", " + (IntPtr.Size * 8) + "-bit");
            try { parts[part](); }
            catch (Exception e) { Check("no crash", false, e.ToString()); }
            finally { foreach (var p in Mine) try { if (!p.HasExited) p.Kill(); p.WaitForExit(2000); } catch { } }
            foreach (var p in Process.GetProcessesByName("TmnTestDummy")) try { if (p.MainModule.FileName == _dummy) { p.Kill(); p.WaitForExit(2000); } } catch { }
            try { Directory.Delete(dir, true); } catch { }
            Console.WriteLine(_pass + " passed, " + _fail + " failed");
            return _fail == 0 ? 0 : 1;
        }

        // ---------------------------------------------------------------- the list holds still
        sealed class Row { public string N; public double V; public override string ToString() { return N; } }
        static string Seq(HeldOrder<Row> h) { return string.Concat(h.Items.Select(r => r.N)); }

        static void Order()
        {
            Console.WriteLine("List order");
            Comparison<Row> byValue = (x, y) => y.V.CompareTo(x.V);
            Row A = new Row { N = "a", V = 9 }, B = new Row { N = "b", V = 7 }, C = new Row { N = "c", V = 5 }, D = new Row { N = "d", V = 3 };
            var h = new HeldOrder<Row>();
            h.Update(new HashSet<Row> { A, B, C, D }, false, byValue);
            Check("starts sorted", Seq(h) == "abcd", Seq(h));
            D.V = 100; A.V = 0;
            h.Update(new HashSet<Row> { A, B, C, D }, false, byValue);
            Check("changing numbers never move a row", Seq(h) == "abcd", Seq(h));
            Check("knows the order is out of date", h.OutOfPlace(byValue) > 0);
            var E = new Row { N = "e", V = 6 };
            h.Update(new HashSet<Row> { A, C, D, E }, true, byValue);
            Check("held: closed row keeps its place, new row waits", Seq(h) == "abcd" && h.IsGone(B) && h.WaitingCount == 1, Seq(h));
            h.Update(new HashSet<Row> { A, C, D, E }, false, byValue);
            Check("released: closed leaves, new arrives, others keep order", Seq(h).Replace("e", "") == "acd" && Seq(h).Contains("e"), Seq(h));
            h.Resort(byValue);
            Check("sorts when asked", Seq(h) == "deca", Seq(h));
            var rnd = new Random(7); bool stable = true;
            var all = Enumerable.Range(0, 60).Select(i => new Row { N = ((char)(200 + i)).ToString(), V = rnd.NextDouble() }).ToList();
            var h2 = new HeldOrder<Row>(); var live = new HashSet<Row>(all.Take(40)); h2.Update(live, false, byValue);
            for (int t = 0; t < 500; t++)
            {
                var before = h2.Items.ToList();
                foreach (var r in all) r.V = rnd.NextDouble();
                var x = all[rnd.Next(60)]; if (!live.Remove(x)) live.Add(x);
                bool hold = rnd.Next(2) == 0;
                h2.Update(live, hold, byValue);
                if (hold) stable &= before.SequenceEqual(h2.Items);
                else
                {
                    var kept = before.Where(live.Contains).ToList();
                    stable &= kept.SequenceEqual(h2.Items.Where(kept.Contains)) && new HashSet<Row>(h2.Items).SetEquals(live);
                }
            }
            Check("500 random changes: rows never swapped, none lost", stable);
        }

        // ---------------------------------------------------------------- grouping and safety rules
        static Proc Fake(int pid, int parent, string path, string company, string cl = null)
        {
            var id = new Identity { ExeName = Path.GetFileName(path), Path = path, Company = company, CommandLine = cl, InWindowsDir = path.StartsWith(@"C:\Windows\") };
            id.BaseKey = company.Length > 0 ? "exe:" + id.ExeName.ToLower() + "|" + company.ToLower() : "path:" + path.ToLower();
            return new Proc { Pid = pid, ParentPid = parent, Name = id.ExeName, CreateTime = pid, Id = id, Session = Grouper.MySession };
        }
        static List<Program> G(params Proc[] p) { return Grouper.Group(p.ToList(), p.ToDictionary(x => x.Pid), null); }

        static SystemStats Stats(double cpu, double mem, double disk) { return new SystemStats { Cpu = cpu, MemTotal = 16000000000, MemUsed = (ulong)(mem * 160000000), DiskActive = disk, DiskBytes = disk * 1e6, CommitLimit = 100, CommitUsed = 40 }; }
        static LoadWatch Watch(int seconds, Func<int, SystemStats> s, Func<int, List<Program>> p)
        {
            var w = new LoadWatch(); var t = new DateTime(2026, 1, 1);
            for (int i = 0; i <= seconds; i++) w.Add(s(i), p(i), t.AddSeconds(i));
            return w;
        }
        static Program Prog(string name, double cpu, long mem, double io = 0, bool hung = false) { return new Program { Key = name, Name = name, Cpu = cpu, Memory = mem, IoRate = io, Hung = hung }; }

        static void LoadRules()
        {
            Console.WriteLine("What is slowing this PC down");
            var calm = Watch(30, i => Stats(5, 40, 1), i => new List<Program> { Prog("A", 1, 2000000000), Prog("B", .5, 100000000) });
            Check("a calm PC is called calm", calm.Headline == "Nothing is slowing this PC down" && !calm.Strained, calm.Headline);
            Check("and still names what uses the most", calm.Top(4).Count == 1 && calm.Top(4)[0].Key == "A" && calm.Top(4)[0].Cpu == 0);
            var spike = Watch(30, i => Stats(i == 30 ? 100 : 5, 40, 1), i => new List<Program> { Prog("A", i == 30 ? 95 : 1, 1000) });
            Check("one busy second is not a verdict", !spike.Strained);
            var busy = Watch(90, i => Stats(97, 40, 1), i => new List<Program> { Prog("Big", 2, 4000000000), Prog("Busy", 80, 1000) });
            Check("a busy processor is named", busy.Headline == "The processor is very busy", busy.Headline);
            Check("and the busy program comes before the big one", busy.Top(4)[0].Key == "Busy" && busy.Top(4)[0].Busy.TotalSeconds > 80);
            var full = Watch(30, i => Stats(5, 95, 1), i => new List<Program> { Prog("Big", 2, 4000000000), Prog("Busy", 30, 1000) });
            Check("full memory is named, and who fills it", full.Headline == "Memory is almost full" && full.Top(4)[0].Key == "Big", full.Headline);
            var both = Watch(30, i => Stats(99, 95, 1), i => new List<Program>());
            Check("two problems at once", both.Headline == "Memory is almost full, and the processor is very busy", both.Headline);
            var disk = Watch(30, i => Stats(5, 40, 90), i => new List<Program> { Prog("Cache", 0, 1000, 900e6), Prog("Copy", 0, 1000, 80e6) });
            Strain of; double share; var c = busy.Cause(out of, out share); Check("the one program behind it is named", c != null && c.Key == "Busy" && of == Strain.Cpu && share > .7);
            Check("nobody is blamed on a calm PC", calm.Cause(out of, out share) == null);
            Check("nor when many share it", Watch(90, i => Stats(97, 40, 1), i => new List<Program> { Prog("A", 20, 1000), Prog("B", 20, 1000), Prog("C", 20, 1000) }).Cause(out of, out share) == null);
            Check("nobody is blamed for more than the disk did", disk.Top(4).Count == 1 && disk.Top(4)[0].Key == "Copy", disk.Headline);
            var hung = Watch(30, i => Stats(5, 40, 1), i => new List<Program> { Prog("Stuck", 0, 1000, 0, true) });
            Check("a stuck program is named", hung.Headline == "Stuck is not responding" && hung.Top(4)[0].Hung);
            var eased = Watch(200, i => { var s = Stats(5, 81, 1); s.CommitUsed = i < 100 ? 92u : 60u; return s; }, i => new List<Program>()); Check("one kind of memory pressure doesn't keep the other alive", !eased.Strained, eased.Headline);
            Check("one full disk isn't hidden by an idle one", Counters.Busiest(new List<KeyValuePair<string, double>> { new KeyValuePair<string, double>("0 C:", 2), new KeyValuePair<string, double>("1 D:", 100), new KeyValuePair<string, double>("_Total", 51) }) == 98);
            var edge = Watch(200, i => Stats(5, i < 100 ? 87 : 84, 1), i => new List<Program>()); Check("the verdict doesn't flicker at the edge", edge.Strained);
        }

        /// <summary>Feeds a log one sample every "every" seconds. Times are recent, because old slowdowns are thrown away.</summary>
        static DateTime Feed(SlowdownLog log, DateTime t, int samples, double every, SystemStats s, List<Program> p, double awake = -1)
        {
            for (int i = 0; i < samples; i++) { t = t.AddSeconds(every); log.Add(s, p, t, awake < 0 ? every : awake); }
            return t;
        }

        static string Helped(double cpu0, double mem0, double cpu1, double mem1, bool strained, string still, bool act = true)
        {
            var r = new Relief(); var t = new DateTime(2026, 1, 1); string said = null;
            for (int i = 0; i < 10; i++) r.Add(new SystemStats { Cpu = cpu0, MemUsed = (ulong)mem0 }, t.AddSeconds(i));
            if (act) r.Began("ending Hog", r.Now(), strained, t.AddSeconds(9));
            for (int i = 10; i < 30; i++) { r.Add(new SystemStats { Cpu = i < 12 ? 100 : cpu1, MemUsed = (ulong)mem1 }, t.AddSeconds(i)); said = said ?? r.Result(t.AddSeconds(i), still, b => (b / 1e9).ToString("0") + " GB"); }
            return said;
        }
        static void AlarmRules()
        {
            Console.WriteLine("When to say something");
            var t = new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc); Func<Slowdown, bool> any = k => true;
            Func<Strain, double, double, double, List<Slowdown>> D = (kind, minutes, share, total) => new List<Slowdown> { new Slowdown { Kind = kind, From = t.AddMinutes(-minutes), To = t, Total = total, Going = true, Who = new List<Culprit> { new Culprit { Key = "hog", Name = "Hog", Value = share } } } };
            var a = new Alarm(); Check("not for a short one", a.Worth(D(Strain.Cpu, 2, 80, 98), t, any) == null);
            Check("not when nobody is clearly behind it", a.Worth(D(Strain.Cpu, 9, 30, 98), t, any) == null);
            Check("not for a game's graphics or a stuck window", a.Worth(D(Strain.Gpu, 9, 90, 98), t, any) == null && a.Worth(D(Strain.Stuck, 9, 90, 98), t, any) == null);
            Check("not about a program in use", a.Worth(D(Strain.Cpu, 9, 80, 98), t, k => false) == null);
            var over = D(Strain.Cpu, 9, 80, 98); over[0].Going = false; Check("not when it has passed", a.Worth(over, t, any) == null);
            var d = a.Worth(D(Strain.Cpu, 4, 80, 98), t, any); Check("but for one that lasts", d != null); a.Told(d, t);
            Check("once, not again and again", a.Worth(D(Strain.Cpu, 40, 80, 98), t.AddMinutes(31), any) == null && a.Worth(D(Strain.Cpu, 300, 80, 98), t.AddHours(5), any) != null);
            string s = Alarm.Title(d) + "|" + Alarm.Text(d, b => b + " B", x => x.TotalMinutes + " min"); Check("names it, with the numbers", s == "Hog keeps the processor busy|80% of the processor for 4 min. Click to end it or slow it down.", s);
            Check("not about one that has calmed down", Alarm.Still(d, Prog("Hog", 45, 1000)) && !Alarm.Still(d, Prog("Hog", 3, 1000)));
            // Explorer opened a terminal, the terminal a build. A Store app sits in a frame that belongs to Windows.
            Func<int, int, string, Program> P = (id, parent, key) => { var g = new Program { Key = key, Name = key, Section = Section.Apps }; g.Procs.Add(new Proc { Pid = id, ParentPid = parent, CreateTime = id }); return g; };
            var shell = P(1, 0, "Explorer"); shell.IsShell = true; var term = P(2, 1, "Terminal"); var build = P(4, 3, "Build"); var sh = P(3, 2, "Shell"); var store = P(5, 1, "Store"); store.Procs[0].Windows = new List<WindowInfo> { new WindowInfo { Handle = new IntPtr(77) } };
            var snap = new Snapshot { Programs = new List<Program> { shell, term, sh, build, store }, ByPid = new Dictionary<int, Proc>() }; foreach (var g in snap.Programs) snap.ByPid[g.Procs[0].Pid] = g.Procs[0];
            Check("a build in the terminal in front is in use", Alarm.InUse(build, snap, new IntPtr(5), 2) && !Alarm.InUse(store, snap, new IntPtr(5), 2));
            Check("a Store app in its frame is in use", Alarm.InUse(store, snap, new IntPtr(77), 99));
            Check("a folder window in front uses nothing", !Alarm.InUse(build, snap, new IntPtr(5), 1));
        }

        static void FactRules()
        {
            Console.WriteLine("What to check when nothing is busy");
            var now = DateTime.UtcNow; var none = new List<Slowdown>();
            Func<string, List<Slowdown>, string> say = (pc, past) => string.Join(" | ", PcFacts.Parse(pc).Worth(past, now).Select(f => f.Title));
            Check("a healthy PC has nothing to report", say("free=2e11;size=5e11;days=3;saver=0;update=0", none) == "");
            Check("a full drive", say("free=2e9;size=5e11;days=3", none) == "Drive C: is almost full");
            Check("but not a small one with room", say("free=1.2e10;size=6e10", none) == "" && say("free=5e10;size=4e12", none) == "");
            Check("weeks without a restart", say("days=23.9", none) == "Windows hasn\u2019t restarted for 23 days" && say("days=13.9", none) == "");
            Check("an update that waits, said once with the restart", say("days=2;update=1", none) == "Windows is waiting for a restart" && say("days=20;update=1", none) == "Windows hasn\u2019t restarted for 20 days");
            Check("battery saver", say("saver=1", none) == "Battery saver is on");
            Func<Strain, double, string, Slowdown> d = (k, days, who) => { var s = new Slowdown { Kind = k, From = now.AddDays(-days), To = now.AddDays(-days).AddMinutes(2) }; s.Who.Add(new Culprit { Key = who, Name = who }); return s; };
            var full = new List<Slowdown> { d(Strain.Memory, 1, "A"), d(Strain.Memory, 2, "A"), d(Strain.Memory, 3, "B"), d(Strain.Memory, 9, "B"), d(Strain.Cpu, 1, "B") };
            var m = PcFacts.Parse("saver=0").Worth(full, now);
            Check("memory that kept filling up", m.Count == 1 && m[0].Title == "Memory was almost full 3 times in the last 7 days" && m[0].Why.StartsWith("A used the most 2 of those times."), m.Count > 0 ? m[0].Why : "");
            Check("once is not a habit", say("saver=0", full.GetRange(0, 1)) == "");
            Check("says what was looked at", PcFacts.Parse("free=2e11;size=5e11;days=3;saver=0").Fine.StartsWith("TMN also checked free space on C:, the time since the last restart and battery saver. Nothing stands out."));
            Check("speaks of a battery only when there is one", !PcFacts.Parse("free=2e11;size=5e11;saver=0;nobattery=1").Fine.Contains("battery") && PcFacts.Parse("saver=1;nobattery=1").Worth(new List<Slowdown>(), DateTime.UtcNow)[0].Title == "Energy saver is on");
            Check("and claims nothing it couldn\u2019t read", PcFacts.Parse("").Fine.StartsWith("If only one"));
            var here = PcFacts.Read(); Check("reads this PC", here.Free > 0 && here.Size > here.Free && here.Uptime != null && here.Saver != null && here.UpdateWaits != null, Fmt.Bytes(here.Free) + " free, on for " + Fmt.Span(here.Uptime ?? TimeSpan.Zero) + ", update waits: " + here.UpdateWaits);
        }

        static void OffenderRules()
        {
            Console.WriteLine("Programs that keep slowing the PC down");
            Func<Strain, string, double, double, Slowdown> d = (k, who, v, total) => { var s = new Slowdown { Kind = k, Total = total }; if (who != null) s.Who.Add(new Culprit { Key = who, Name = who, Value = v }); return s; };
            var all = new List<Slowdown> { d(Strain.Cpu, "A", 70, 90), d(Strain.Stuck, "A", 0, 0), d(Strain.Memory, "A", 5e9, 15e9), d(Strain.Cpu, "B", 60, 90), d(Strain.Cpu, "A", 20, 90), d(Strain.Gpu, "G", 99, 99) };
            var o = SlowdownLog.Offenders(all);
            Check("names the one behind most of them", o.Count == 1 && o[0].Who.Key == "A" && o[0].Times == 3 && o[0].Of == 5 && o[0].Slowable, o.Count + "");
            Check("a small part in it doesn\u2019t count", o.Count == 1 && o[0].Times == 3);
            all.Add(d(Strain.Cpu, "B", 60, 90)); all.Add(d(Strain.Cpu, null, 0, 90)); Check("less than half is not most", SlowdownLog.Offenders(all).Count == 0);
            Check("twice is not a habit", SlowdownLog.Offenders(all.GetRange(0, 2)).Count == 0);
            Check("games are left alone", SlowdownLog.Offenders(new List<Slowdown> { d(Strain.Gpu, "G", 99, 99), d(Strain.Gpu, "G", 99, 99), d(Strain.Gpu, "G", 99, 99) }).Count == 0);
            Check("memory alone can\u2019t be slowed away", !SlowdownLog.Offenders(new List<Slowdown> { d(Strain.Memory, "A", 5e9, 9e9), d(Strain.Memory, "A", 5e9, 9e9), d(Strain.Memory, "A", 5e9, 9e9) })[0].Slowable);
        }

        static void OptimizeRules()
        {
            Console.WriteLine("Making room for one program");
            var snap = new Snapshot { Programs = new List<Program>(), ByPid = new Dictionary<int, Proc>() }; int id = 100000;
            Func<string, string, string, long, Program> add = (name, exe, maker, mb) =>
            {
                var g = new Program { Key = name, Name = name, Publisher = maker, Memory = mb << 20, Section = Section.Background }; id++;
                g.Main = new Proc { Pid = id, CreateTime = id, Name = exe, PrivateBytes = mb << 20, Id = new Identity { ExeName = exe } }; g.Procs.Add(g.Main); snap.ByPid[id] = g.Main; snap.Programs.Add(g); return g;
            };
            var game = add("Game", "game.exe", "Studio", 900); game.Section = Section.Apps;
            var store = add("Store", "store.exe", "Shop", 300); game.Main.ParentPid = store.Main.Pid; store.Main.CreateTime = 1;
            var help = add("Overlay", "overlay.exe", "Other", 200); help.Main.ParentPid = game.Main.Pid;
            var old = add("Reused", "reused.exe", "Other", 200); old.Main.ParentPid = game.Main.Pid; old.Main.CreateTime = 5;
            var chat = add("Chat", "chat.exe", "Talk", 400); chat.Section = Section.Apps; chat.Main.Windows = new List<WindowInfo> { new WindowInfo { Title = "Chat" } };
            var web = add("Browser", "chrome.exe", "Google LLC", 1500); web.Main.Windows = new List<WindowInfo> { new WindowInfo { Title = "News" } };
            var text = add("Text", "text.exe", "Pen", 100); text.UnsavedTitle = "*letter"; var tiny = add("Tiny", "tiny.exe", "Small", 9);
            var link = add("Linked", "linked.exe", "Cable", 120); var same = add("Same maker", "same.exe", "Studio", 120); var rec = add("Recorder", "rec.exe", "Tape", 120);
            var gpu = add("Driver panel", "panel.exe", "NVIDIA Corporation", 120); var sync = add("Sync", "onedrive.exe", "Microsoft Corporation", 120); var node = add("Server", "node.exe", "Node.js", 120);
            add("Games", "steam.exe", "Valve", 500); add("Tunnel", "Surfshark.exe", "Surfshark B.V.", 200); add("Fox", "firefox.exe", "Mozilla", 900).Main.Windows = web.Main.Windows;
            var guard = add("Guard", "guard.exe", "Malwarebytes Inc", 300); var cheat = add("Fair play", "EasyAntiCheat_EOS.exe", "Epic", 300); var admin = add("Raised", "raised.exe", "Up", 300);
            var os = add("Part of Windows", "part.exe", "Microsoft Corporation", 300); os.Section = Section.Windows; var ask = add("Careful", "careful.exe", "Microsoft Corporation", 300); ask.Safety = Safety.Confirm;
            var upd = add("Updater", "upd.exe", "Up", 80); var svc = add("Engine", "engine.exe", "Up2", 80); var mix = add("Mixed", "mixed.exe", "Mix", 80); var half = new Proc { Pid = 777777, CreateTime = 5, Name = "mixedsvc.exe", Id = new Identity() }; mix.Procs.Add(half);
            var search = add("Search index", "searchindexer.exe", "Microsoft Corporation", 200); search.Section = Section.Windows; var spool = add("Spooler", "spoolsv.exe", "Microsoft Corporation", 200); spool.Section = Section.Windows;
            Func<string, int, bool, Zone, RunningService> s = (n, pid, can, z) => new RunningService { Name = n, Display = n, Pid = pid, CanStop = can, Zone = z };
            var services = new List<RunningService> { s("UpdUpdater", upd.Main.Pid, true, Zone.Programs), s("Engine", svc.Main.Pid, true, Zone.Programs), s("MixSvc", half.Pid, true, Zone.Programs), s("WSearch", search.Main.Pid, true, Zone.Windows), s("Spooler", spool.Main.Pid, true, Zone.Windows) };
            var links = new List<KeyValuePair<int, int>> { new KeyValuePair<int, int>(link.Main.Pid, game.Main.Pid) };
            Func<string[], List<Candidate>> plan = keys => Optimizer.Plan(snap, keys, services, links, p => p == rec, p => p != admin.Main);
            var all = plan(new[] { "Game" }); Func<string, Candidate> of = n => all.Find(c => c.Key == n);
            Func<string, bool> goes = n => of(n) != null && of(n).Suggested, stays = n => of(n) != null && !of(n).Suggested && of(n).Why.Length > 0;
            Check("the chosen program is never on the list", of("Game") == null && plan(new string[0]).Count == 0);
            Check("a chat and a browser can go", goes("Chat") && goes("Browser") && goes("Reused"));
            Check("what started it, and what it started, stays", stays("Store") && stays("Overlay") && of("Store").Why.StartsWith("Started Game"), of("Store").Why);
            Check("what it talks to, and its own maker, stays", stays("Linked") && stays("Same maker"));
            Check("unsaved work, a recording, a job stay", stays("Text") && stays("Recorder") && stays("Server"));
            Check("hardware, file sync, game stores, VPNs and Firefox stay", stays("Driver panel") && stays("Sync") && stays("Games") && stays("Tunnel") && stays("Fox"));
            Check("security, Windows and small things aren\u2019t listed", of("Guard") == null && of("Fair play") == null && of("Part of Windows") == null && of("Careful") == null && of("Tiny") == null);
            Check("what runs with admin rights can\u2019t be chosen", of("Raised").Blocked && !of("Raised").Suggested);
            Check("an updater goes, an unknown service stays, both only as services", goes("Updater") && stays("Engine") && of("Updater").Procs.Count == 0 && of("Updater").Services.Count == 1);
            Check("a program with a service has both", goes("Mixed") && of("Mixed").Procs.Count == 1 && of("Mixed").Services.Count == 1);
            Check("of Windows only the known spare services", goes("svc|WSearch") && of("svc|Spooler") == null && of("Spooler") == null);
            all = plan(new[] { "Game", "Browser" }); Check("two can be chosen", of("Browser") == null && of("Game") == null && goes("Chat"));
            Check("a browser gets its tabs back, in the same profile", Optimizer.ArgsFor("chrome.exe", "--profile-directory=\"Profile 2\" --single-argument https://x.com", true) == "--profile-directory=\"Profile 2\" --restore-last-session", Optimizer.ArgsFor("chrome.exe", "--profile-directory=\"Profile 2\" --single-argument https://x.com", true));
            Check("others start as they did", Optimizer.ArgsFor("chat.exe", "--quiet", true) == "--quiet" && Optimizer.ArgsFor("chrome.exe", "--no-startup-window", false) == "--no-startup-window");
            Check("the admin helper refuses services of Windows", !ServiceControl.Allowed("Spooler") && !ServiceControl.Allowed("WinDefend") && !ServiceControl.Allowed("no such service") && !ServiceControl.Allowed("..\\Services\\Spooler") && ServiceControl.Allowed("WSearch"));
            Check("reads the running services", ServiceControl.Running().Exists(x => x.Name.Equals("EventLog", StringComparison.OrdinalIgnoreCase) && x.Zone == Zone.Windows));

            string file = Path.Combine(Path.GetTempPath(), "tmn-tests", "mode-" + Process.GetCurrentProcess().Id + ".txt"); Directory.CreateDirectory(Path.GetDirectoryName(file));
            var m = new Mode(file); m.Begin(new[] { new KeyValuePair<string, string>("k", "Game\twith tab") }); m.Add(new ClosedProgram { Key = "c", Name = "Chat", Path = @"C:\x\chat.exe", Args = "--a \"b c\"" }); m.Stopped.Add(new KeyValuePair<string, string>("WSearch", "Windows Search")); m.Choices["z"] = false; m.BackByItself = true; m.Save();
            var seen = new Snapshot { When = DateTime.Now.AddSeconds(5), Programs = new List<Program> { new Program { Key = "c", Procs = { new Proc { Id = new Identity { Path = @"C:\x\chatservice.exe" } } } } } };
            Check("a service that is left is not the program", !m.Closed[0].Runs(seen)); seen.Programs[0].Procs.Add(new Proc { Id = new Identity { Path = @"c:\X\Chat.exe" } }); Check("but the program itself is", m.Closed[0].Runs(seen)); seen.When = DateTime.Now.AddSeconds(-60); Check("an older look says nothing", !m.Closed[0].Runs(seen));
            var r = new Mode(file); Check("what was closed survives closing TMN", r.On && r.For.Count == 1 && r.Closed.Count == 1 && r.Closed[0].Path == @"C:\x\chat.exe" && r.Closed[0].AppId == null && r.Closed[0].Args == "--a \"b c\"" && r.Stopped.Count == 1 && !r.Choices["z"] && r.BackByItself);
            r.Since = DateTime.UtcNow.AddDays(-400); r.Save(); r = new Mode(file); Check("a restart brings the services back by itself, not the programs", r.On && r.Stopped.Count == 0 && r.Closed.Count == 1);
            r.End(); r = new Mode(file); Check("and it ends completely, but keeps what was decided", !r.On && r.Closed.Count == 0 && r.Choices.Count == 1 && r.Last.Count == 1); File.Delete(file);
            File.WriteAllText(file, "on\tnonsense\nclosed\t1\nfor\non\t99999999999999999999\n\tx\n"); r = new Mode(file); Check("a broken file is no problem", !r.On && r.Closed.Count == 0); File.Delete(file);
        }

        static void SetupRules()
        {
            Console.WriteLine("Setups that start by themselves");
            var t = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc); var w = new SetupWatch(); Func<double, string[], string> look = (s, open) => string.Join(",", w.Look(open, t.AddSeconds(s)));
            Check("what was open before TMN didn\u2019t open", look(0, new[] { "a" }) == ""); Check("a program that opens is noticed, once", look(5, new[] { "a", "b" }) == "b" && look(10, new[] { "a", "b" }) == "");
            Check("one that only starts itself anew is not", look(15, new[] { "a" }) == "" && look(25, new[] { "a", "b" }) == ""); Check("one that was closed for longer is", look(30, new[] { "a" }) == "" && look(40, new[] { "a" }) == "" && look(50, new[] { "a", "b" }) == "b");
            Check("a long sleep of the PC opens nothing", look(40000, new[] { "a", "b" }) == ""); w.Expect("c", t.AddSeconds(40001)); Check("what TMN opens itself doesn\u2019t count", look(40010, new[] { "a", "b", "c" }) == "");
            look(40020, new[] { "a", "b" }); Check("but only that one time", look(40060, new[] { "a", "b" }) == "" && look(40065, new[] { "a", "b", "c" }) == "c");

            Func<long, double, Use> u = (mb, cpu) => new Use { Memory = mb << 20, Cpu = cpu };
            Check("closing something big gained something", Optimizer.Futile(u(300, 0), null) == null); Check("not when it came back as big", Optimizer.Futile(u(300, 0), u(200, 0)) == true); Check("but when it came back small", Optimizer.Futile(u(300, 0), u(60, 0)) == null);
            Check("something small gained nothing", Optimizer.Futile(u(10, .1), null) == false && Optimizer.Futile(u(10, 8), null) == null);
            var plan = Optimizer.Learned(new List<Candidate> { new Candidate { Key = "x", Name = "X", Suggested = true }, new Candidate { Key = "y", Name = "Y", Suggested = true }, new Candidate { Key = "z", Name = "Z", Why = "Has unsaved changes." } }, new Dictionary<string, bool> { { "x", true }, { "z", true } });
            Check("what gained nothing isn\u2019t suggested again, and says why", plan[0].Key == "y" && plan.Find(c => c.Key == "x").Why == Optimizer.CameBack && !plan.Find(c => c.Key == "x").Suggested && plan.Find(c => c.Key == "z").Why == "Has unsaved changes.");

            string file = Path.Combine(Path.GetTempPath(), "tmn-tests", "setups-" + Process.GetCurrentProcess().Id + ".txt"); Directory.CreateDirectory(Path.GetDirectoryName(file)); var k = new KeyValuePair<string, string>("k1", "Game"); var k2 = new KeyValuePair<string, string>("k2", "Other");
            var m = new Mode(file); var s1 = new Setup { Name = "Even\ting", Auto = true }; s1.For.Add(k); s1.For.Add(k2); m.Setups.Add(s1); m.Futile["x"] = true; m.Last.Add("mine"); m.Begin(new[] { k }, "Evening"); m.Add(new ClosedProgram { Key = "c", Name = "Chat", Path = "x" }); m.Add(new ClosedProgram { Key = "d", Name = "Back", Path = "y" });
            m.Used["c"] = u(300, 12.5); m.Used["d"] = u(500, 1); m.Returned.Add("d"); m.Stopped.Add(new KeyValuePair<string, string>("S", "Service")); m.Used["svc|S"] = u(100, 0); m.Said = "After"; m.Save(); var r = new Mode(file);
            Check("a setup is remembered", r.Setups.Count == 1 && r.Setups[0].Name == "Even ing" && r.Setups[0].Auto && r.Setups[0].Same(new[] { "k2", "k1" }) && !r.Setups[0].Same(new[] { "k1" }) && r.Setups[0].When == "Game or Other" && r.Futile["x"]);
            Check("so is what was gained, without what came back", r.Gained.Memory == 400L << 20 && r.Gained.Cpu == 12.5 && r.SetupName == "Evening" && r.Said == "After"); Check("a setup brings everything back by itself, and leaves the choice of the person alone", r.BackNow && !r.BackByItself && r.Last.Count == 1 && r.Last[0] == "mine");
            r.End(); r = new Mode(file); Check("the end keeps the setups", r.Setups.Count == 1 && !r.On && r.Used.Count == 0 && r.SetupName == ""); File.Delete(file);
        }

        static void Leaving()
        {
            Console.WriteLine("Asking a program without a window to leave");
            string file = Path.Combine(Path.GetDirectoryName(_dummy), "tray.txt"); var tray = Start("tray \"" + file + "\""); var no = Start("tray no"); Thread.Sleep(1500);
            var s = new Sampler(); s.Take(); Thread.Sleep(300); var snap = s.Take(); Func<Process, List<Proc>> only = p => Find(snap, p).Procs.Where(x => x.Pid == p.Id).ToList();
            Check("it may save first and goes by itself", Killer.AskToLeave(only(tray)) == null && tray.WaitForExit(2000) && File.Exists(file));
            Check("and may say no", Killer.AskToLeave(only(no)) != null && Alive(no.Id));
            var asks = Start("tray ask"); Thread.Sleep(1500); s.Take(); Thread.Sleep(300); snap = s.Take(); var time = Stopwatch.StartNew();
            Check("one that asks its user something is never forced", Killer.AskToLeave(only(asks)) != null && Alive(asks.Id), time.Elapsed.TotalSeconds.ToString("0") + " s");
            int port; var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop();
            var a = Start("listen " + port); Soon(() => System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(x => x.Port == port)); var b = Start("talk " + port);
            Check("sees who talks to whom", Soon(() => Ports.Links().Exists(x => x.Key == b.Id || x.Value == b.Id)), string.Join(" ", Ports.Links().Select(x => x.Key + "-" + x.Value).Take(5)) + ", own " + a.Id + " " + b.Id);
            s.Dispose();
        }

        static void StartupLeak()
        {
            Console.WriteLine("Reading the startup list again and again");
            for (int i = 0; i < 3; i++) Startup.Groups(); long before = GC.GetTotalMemory(true); for (int i = 0; i < 6; i++) Startup.Groups(); double kept = (GC.GetTotalMemory(true) - before) / 1048576.0;
            Check("leaves nothing behind", kept < .5, kept.ToString("0.00") + " MB");
        }

        static void NewsRules()
        {
            Console.WriteLine("What is new at startup");
            string file = Path.Combine(Path.GetTempPath(), "TmnNews" + Process.GetCurrentProcess().Id + ".txt"); var t = new DateTime(2026, 1, 1, 9, 0, 0);
            Func<string, bool, StartupGroup> G = (n, on) => { var g = new StartupGroup { Key = "k|" + n, Name = n }; g.Items.Add(new StartupItem { Id = "i|" + n, Name = n, Path = @"C:\P\" + n + ".exe", Enabled = on }); return g; };
            try
            {
                Check("the first look only learns", new StartupNews(file).Look(new List<StartupGroup> { G("a", true) }, t, null).Count == 0);
                var news = new StartupNews(file); var all = new List<StartupGroup> { G("a", true), G("b", true), G("c", false), G("me", true) };
                var got = news.Look(all, t, @"C:\P\ME.exe"); Check("then names what was added, but not what is off or TMN itself", got.Count == 1 && got[0].Name == "b");
                Check("only once", news.Look(all, t.AddHours(1), null).Count == 0 && new StartupNews(file).Look(all, t.AddHours(1), null).Count == 0);
                Check("stays marked for a week", news.Since(all[1], t.AddDays(6)) == t && news.Since(all[1], t.AddDays(8)) == null && news.Since(all[0], t) == null);
                var renamed = G("a", true); renamed.Key = "k|a 2.0"; Check("a new name for a known entry isn't new", news.Look(new List<StartupGroup> { renamed }, t, null).Count == 0);
                Check("gone for a while and back isn't new", news.Look(new List<StartupGroup>(), t, null).Count == 0 && news.Look(all, t, null).Count == 0);
                var win = G("w", true); win.Zone = Zone.Windows; Check("Windows' own is never news", news.Look(new List<StartupGroup> { win }, t, null).Count == 0);
            }
            finally { File.Delete(file); }
            var od = G("x", true); od.Items[0].Path = @"C:\Program Files\Microsoft OneDrive\OneDrive.exe"; Check("says what you miss", StartupAdvice.For(od).Contains("stop syncing")); Check("and nothing about what it doesn't know", StartupAdvice.For(G("a", true)) == null);
        }

        static void ReliefRules()
        {
            Console.WriteLine("Did it help?");
            string s = Helped(98, 8e9, 30, 8e9, true, ""); Check("says what got better, and the ending itself doesn't count", s == "After ending Hog, the processor went from 98% to 30%. The PC can keep up again.", s);
            s = Helped(98, 15e9, 95, 12e9, true, "The processor is still busy."); Check("says what is still busy", s == "After ending Hog, memory in use went from 15 GB to 12 GB. The processor is still busy.", s);
            s = Helped(98, 8e9, 97, 8e9, true, "The processor is still busy."); Check("admits when it didn't help", s == "After ending Hog not much changed. Something else is slowing the PC down.", s);
            Check("says nothing about small things", Helped(12, 8e9, 10, 8e9, false, "") == null && Helped(12, 8e9, 40, 8e9, false, "") == null);
            Check("says nothing when nothing was ended", Helped(98, 8e9, 30, 8e9, true, "", false) == null);
            var p = new Program { Main = Fake(5, 0, @"C:\P\x.exe", "X") }; p.Procs.Add(p.Main); Check("nothing on screen is said so", Plain.Cost(p) == "It has no window open.");
            p.Main.Windows = new List<WindowInfo> { new WindowInfo { Title = "a" }, new WindowInfo { Title = "b" } }; Check("counts its windows", Plain.Cost(p) == "Ending it closes its 2 windows.");
            p.Main.Windows = new List<WindowInfo> { new WindowInfo { Title = "Exporting video" } }; Check("says what its only window is about", Plain.Cost(p) == "Ending it closes its window: Exporting video");
            p.Main.Windows[0].Title = new string('a', 200); Check("a long title is cut", Plain.Cost(p).Length < 120);
            p.Main.Windows[0].Title = " "; Check("a window without a title stays plain", Plain.Cost(p) == "Ending it closes its window.");
            Check("a slowdown says how long it took", Fmt.About(TimeSpan.FromSeconds(228)) == "3 min 48 s" && Fmt.About(TimeSpan.FromSeconds(120)) == "2 min" && Fmt.About(TimeSpan.FromSeconds(59)) == "59 s" && Fmt.About(TimeSpan.FromSeconds(3595)) == "1 h 0 min", Fmt.About(TimeSpan.FromSeconds(228)) + ", " + Fmt.About(TimeSpan.FromSeconds(3595)));
            Check("a title that says nothing is left out beside the number", Plain.Words(p, null) == "" ); p.Main.Windows[0].Title = "Exporting video, 41%"; Check("one that says something is shown", Plain.Words(p, null) == "Exporting video, 41%");
            Check("what is known goes first, one sentence of it", Plain.Words(p, "Sends documents to the printer. More.") == "Sends documents to the printer");
            p.UnsavedTitle = "*a"; Check("unsaved work comes first", Plain.Cost(p).StartsWith("It has unsaved") && Plain.Words(p, null) == "Has unsaved changes"); p.Safety = Safety.Locked; Check("what can't be ended costs nothing", Plain.Cost(p) == null);
        }

        static void SlowdownRules()
        {
            Console.WriteLine("What slowed this PC down earlier");
            var begin = DateTime.UtcNow.AddHours(-20); var calm = Stats(5, 40, 1); var busy = Stats(97, 40, 1);
            var idle = new List<Program> { Prog("A", 1, 2000000000), Prog("Hog", 0, 1000) }; var hog = new List<Program> { Prog("A", 5, 2000000000), Prog("Hog", 80, 1000), Prog("Tiny", 1, 1000) };
            string file = Path.Combine(Path.GetTempPath(), "tmn-tests", "slow" + Process.GetCurrentProcess().Id + ".txt"); File.Delete(file);
            var log = new SlowdownLog(file); var t = Feed(log, begin, 30, 1, calm, idle);
            Check("a calm PC leaves nothing", log.All().Count == 0);
            t = Feed(log, t, 60, 1, busy, hog); var now = log.All();
            Check("a slowdown shows while it is going on", now.Count == 1 && now[0].Going && now[0].Kind == Strain.Cpu);
            var end = t; t = Feed(log, t, 120, 5, calm, idle); var one = log.All();
            Check("and stays when it has passed", one.Count == 1 && !one[0].Going);
            Check("with the right length", Math.Abs(one[0].Length.TotalSeconds - 60) < 20 && Math.Abs((one[0].To - end).TotalSeconds) < 10, one[0].Length.TotalSeconds + " s");
            Check("and who was behind it", one[0].Who.Count == 2 && one[0].Who[0].Key == "Hog" && Math.Abs(one[0].Who[0].Value - 80) < 1 && one[0].Who[1].Key == "A" && !one[0].Unclear);
            t = Feed(log, t, 8, 1, busy, hog); t = Feed(log, t, 60, 1, calm, idle);
            Check("a few busy seconds are not a slowdown", log.All().Count == 1);
            t = Feed(log, t, 60, 1, busy, hog); t = Feed(log, t, 15, 1, calm, idle); t = Feed(log, t, 60, 1, busy, hog); t = Feed(log, t, 60, 1, calm, idle);
            Check("a short pause doesn't make two of one", log.All().Count == 2 && log.All()[0].Length.TotalSeconds > 110, log.All().Count + "");
            t = Feed(log, t, 30, 10, Stats(97, 40, 1), new List<Program> { Prog("Small", 4, 1000) }); t = Feed(log, t, 10, 10, calm, idle);
            Check("works when it looks every ten seconds", log.All().Count == 3 && log.All()[0].Length.TotalSeconds > 280);
            Check("says when the programs don't explain it", log.All()[0].Unclear && log.All()[0].Who.Count == 1);
            t = Feed(log, t, 8, 40, busy, hog); t = Feed(log, t, 20, 5, calm, idle);
            Check("sees it through a PC too busy to look often", log.All().Count == 4 && log.All()[0].Length.TotalSeconds > 250, log.All()[0].Length.TotalSeconds + " s");
            t = Feed(log, t, 40, 1, busy, hog); end = t; t = Feed(log, t, 1, 3600, busy, hog, 1); t = Feed(log, t, 40, 1, busy, hog); t = Feed(log, t, 60, 1, calm, idle);
            Check("an hour asleep is not an hour slow", log.All().Count == 6 && log.All()[1].To <= end && log.All()[0].Length.TotalSeconds < 60, log.All().Count + "");
            t = Feed(log, t, 2, 1, calm, new List<Program> { Prog("Blink", 0, 1000, 0, true) }); t = Feed(log, t, 20, 1, calm, new List<Program> { Prog("Stuck", 0, 1000, 0, true) }); t = Feed(log, t, 5, 1, calm, idle);
            Check("remembers a program that was stuck, not one that blinked", log.All().Count == 7 && log.All()[0].Kind == Strain.Stuck && log.All()[0].Who[0].Key == "Stuck");
            var frozen = Prog("Ice", 0, 1000, 0, true); frozen.Frozen = true; t = Feed(log, t, 20, 1, calm, new List<Program> { frozen }); t = Feed(log, t, 5, 1, calm, idle);
            Check("frozen on purpose isn't stuck", log.All().Count == 7);
            var twice = Stats(97, 95, 1); t = Feed(log, t, 60, 1, twice, new List<Program> { Prog("Big", 2, 8000000000), Prog("Hog", 80, 1000) }); t = Feed(log, t, 60, 1, calm, idle); var two = log.All();
            Check("two problems at once are two entries, each with its own culprit", two.Count == 9 && two.Exists(d => d.Kind == Strain.Memory && d.Who[0].Key == "Big") && two[0].Who.Count > 0 && two.Find(d => d.Kind == Strain.Cpu).Who[0].Key == "Hog");
            t = Feed(log, t, 60, 1, Stats(5, 40, 99), new List<Program> { Prog("Cache", 0, 1000, 900e6), Prog("Copy", 0, 1000, 80e6) }); t = Feed(log, t, 60, 1, calm, idle);
            Check("nobody is blamed for more than the disk did", log.All()[0].Kind == Strain.Disk && log.All()[0].Who.Count == 1 && log.All()[0].Who[0].Key == "Copy");

            var again = new SlowdownLog(file).All(); var old = log.All();
            Check("another start still knows them", again.Count == old.Count && again.Count == 10 && again[0].From == old[0].From && again[0].To == old[0].To && again[3].Who.Count == old[3].Who.Count && again[0].Who[0].Value == old[0].Who[0].Value, again.Count + "");
            t = Feed(log, t, 90, 1, busy, hog); Check("a PC switched off in the middle of one still knows it", new SlowdownLog(file).All().Count == 11);
            log.Finish(); Check("closing TMN keeps what is going on", new SlowdownLog(file).All()[0].Length.TotalSeconds > 75 && new SlowdownLog(file).All().Count == 11);
            var other = new SlowdownLog(null); Feed(other, begin, 5, 1, calm, idle); Check("works without a file", other.All().Count == 0);
            File.AppendAllText(file, "S\tNonsense\t1\t2\t3\r\nP\tx\r\nS\tStuck\t" + begin.ToString("o") + "\t" + begin.AddSeconds(9).ToString("o") + "\t0\r\ngarbage\r\n");
            Check("a damaged file costs only the damaged lines", new SlowdownLog(file).All().Count == 11);
            var late = new SlowdownLog(null); Feed(late, DateTime.UtcNow.AddDays(-9), 60, 1, busy, hog); late.Finish(); Check("a week later it is forgotten", late.All().Count == 0);
            var twin = new SlowdownLog(file); log.Clear(); Check("cleared is cleared", log.All().Count == 0 && new SlowdownLog(file).All().Count == 0);
            twin.Finish(); var t2 = Feed(twin, DateTime.UtcNow.AddMinutes(1), 60, 1, busy, hog); Feed(twin, t2, 60, 1, calm, idle); Check("another TMN doesn't bring the old list back", new SlowdownLog(file).All().Count == 1 && twin.All().Count == 1, twin.All().Count + "");
            var full = new SlowdownLog(null); var promised = Stats(5, 40, 1); promised.CommitLimit = 100; promised.CommitUsed = 99; Feed(full, begin, 60, 1, promised, idle); Check("memory that is only promised is not a slowdown", full.All().Count == 0);
            File.Delete(file);
        }

        static void PastRules()
        {
            Console.WriteLine("Any moment of the last 7 days");
            foreach (double v in new[] { 600.0, 5e3, 1e5, 3e6, 9e8, 4e10 }) Check("a rate of " + Fmt.Rate(v) + " survives in one byte", Math.Abs(PastLog.Rate(PastLog.Rate(v)) - v) <= Math.Max(300, v * .05), Fmt.Rate(PastLog.Rate(PastLog.Rate(v))));
            foreach (long v in new[] { 0L, 7L << 20, 900L << 20, 31L << 30, 90L << 30 }) Check("and " + Fmt.Bytes(v) + " in two", Math.Abs(PastLog.Memory(PastLog.Memory(v)) - v) <= 16 << 20);
            string dir = Path.Combine(Path.GetTempPath(), "tmn-tests", "past" + Process.GetCurrentProcess().Id); if (Directory.Exists(dir)) Directory.Delete(dir, true);
            var from = DateTime.UtcNow.Date.AddDays(-1).AddHours(23).AddMinutes(30); var log = new PastLog(dir) { Batch = int.MaxValue };
            Func<int, List<Program>> run = i => { var a = Prog("A", 40, 2000000000, 5e6); a.NetRate = 2e6; a.Path = @"C:\A\a.exe"; var w = Prog("W", 0, 1000); w.Section = Section.Apps; var small = Prog("Small", .1, 1000); small.Section = Section.Background; a.Section = Section.Background; var l = new List<Program> { small, w, a }; if (i >= 30) { var b = Prog("B", 90, 60000000); b.Section = Section.Background; l.Add(b); } return l; };
            Action<PastLog, int, int> feed = (l, a, b) => { for (int i = a; i < b; i++) for (int s = 0; s < 60; s += 10) l.Add(Stats(i >= 30 ? 90 : 10, 50, 3), run(i), from.AddMinutes(i).AddSeconds(s)); };
            feed(log, 0, 60); feed(log, 75, 90); log.Finish();
            var all = log.Between(from, from.AddHours(3));
            Check("every minute is there, across midnight, and a pause stays a gap", all.Count == 75 && all[0].Utc == from && all[59].Utc == from.AddMinutes(59) && all[60].Utc == from.AddMinutes(75) && Directory.GetFiles(dir).Length == 2, all.Count + " minutes, " + Directory.GetFiles(dir).Length + " files");
            Check("with its numbers", all[5].Cpu == 10 && all[5].Mem == 50 && all[5].Disk == 3 && all[40].Cpu == 90 && all[5].Programs == 3);
            var who = log.Who(all[5]); Check("and who was running: the heavy ones and those with a window", who.Count == 2 && who[0].Key == "A" && who[0].Cpu == 40 && Math.Abs(who[0].Memory - 2e9) < 2e6 && Math.Abs(who[0].Net - 2e6) < 1e5 && who[0].Path == @"C:\A\a.exe" && who[1].Key == "W" && who[1].Path == null, string.Join(", ", who.Select(w => w.Name)));
            Check("a program that started later is only there later", log.Who(all[40])[0].Key == "B" && !who.Exists(w => w.Key == "B"));
            var again = new PastLog(dir) { Batch = int.MaxValue }; feed(again, 85, 95); again.Finish(); all = again.Between(from, from.AddHours(3));
            Check("another start goes on where the last one stopped, no minute twice", all.Count == 80 && all.Select(m => m.Utc).Distinct().Count() == 80 && again.Who(all[79])[0].Key == "B", all.Count + "");
            feed(log, 95, 97); log.Finish(); feed(again, 97, 99); again.Finish(); all = again.Between(from, from.AddHours(3)); Check("two TMNs can share the files", all.Count == 84 && log.Who(all[83])[0].Name == "B" && again.Who(all[81])[0].Name == "B", all.Count + "");
            string file = Directory.GetFiles(dir).OrderBy(f => f).Last(); using (var f = File.OpenWrite(file)) f.SetLength(f.Length - 7);
            Check("a file cut off by a power cut loses one minute", new PastLog(dir).Between(from, from.AddHours(3)).Count == 83);
            var third = new PastLog(dir) { Batch = int.MaxValue }; feed(third, 99, 101); third.Finish(); Check("and goes on after it", third.Between(from, from.AddHours(3)).Count == 85);
            File.WriteAllText(Path.Combine(dir, "past-2020-01-01.dat"), "old"); feed(third, 101, 102); third.Finish(); Check("a week later it is forgotten", !File.Exists(Path.Combine(dir, "past-2020-01-01.dat")));
            using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { feed(third, 102, 103); Log.Off = true; third.Finish(); Log.Off = false; }
            third.Flush(); Check("a file in use is written later", third.Between(from, from.AddHours(3)).Count == 87);
            third.Clear(); Check("cleared is cleared", third.Between(from, from.AddHours(3)).Count == 0 && Directory.GetFiles(dir).Length == 0);
            var day = new PastLog(dir) { Batch = int.MaxValue }; var many = Enumerable.Range(0, 80).Select(i => Prog("Program number " + i, i % 4, (i % 30) * 10000000L)).ToList(); var start = DateTime.UtcNow.Date.AddDays(-1);
            for (int i = 0; i < 1440; i++) { day.Add(Stats(20, 50, 3), many, start.AddMinutes(i)); if (i % 200 == 199) day.Flush(); } day.Finish(); long size = new FileInfo(Directory.GetFiles(dir)[0]).Length;
            var sw = Stopwatch.StartNew(); int n = day.Between(start, start.AddDays(1)).Count; Check("a whole day is small and quick to read", n == 1440 && size < 700000 && sw.ElapsedMilliseconds < 1500, size / 1024 + " KB, " + sw.ElapsedMilliseconds + " ms");
            Directory.Delete(dir, true);
        }

        /// <summary>A made-up week for pictures and window tests: a working day each day, a heavy hour, and nights without TMN.</summary>
        static void MakePast(string dir)
        {
            var log = new PastLog(dir) { Batch = int.MaxValue }; var r = new Random(5); double cpu = 10, mem = 40; DateTime now = DateTime.UtcNow, t = now.Date.AddDays(-6);
            string[] names = { "My browser", "My chat", "My music player", "My editor", "My mail", "My file sync", "My game store", "My notes", "My printer helper", "My backup" };
            for (; t < now; t = t.AddMinutes(1))
            {
                var l = t.ToLocalTime(); double h = l.TimeOfDay.TotalHours; if (h < 7.5 + l.Day % 3 && l.Date != DateTime.Today || h > 23 && l.Date != DateTime.Today) continue;
                bool heavy = h > 14 && h < 15.2; cpu += (heavy ? 85 - cpu : 14 - cpu) * .2 + r.Next(-6, 7); mem += ((heavy ? 82 : 38 + 6 * Math.Sin(h)) - mem) * .05; cpu = Math.Max(2, Math.Min(99, cpu));
                var who = new List<Program>(); for (int i = 0; i < names.Length; i++) { var p = Prog(names[i], i < 4 ? cpu / (6 + i * 3) : .2, (long)(2.4e9 / (i + 1)), i * 20e3); p.NetRate = i == 0 ? 400e3 : i * 1500; p.Section = i < 5 ? Section.Apps : Section.Background; p.Key = "made|" + p.Name; who.Add(p); }
                if (heavy) { var v = Prog("My video export", cpu * .8, 6100000000, 42e6); v.Section = Section.Apps; v.Key = "made|export"; who.Add(v); }
                var s = Stats(cpu, mem, heavy ? 35 : 3); s.Gpu = heavy ? 40 : 4; s.NetDown = 600e3; log.Add(s, who, t); if (t.Minute == 0) log.Flush();
            }
            log.Finish();
        }

        static void MemoryRules()
        {
            Console.WriteLine("Where the memory is");
            Func<double, double, double, List<MemoryPart>> parts = (used, kernel, free) =>
            {
                var a = Prog("A", 0, 3000000000); a.Procs.Add(new Proc { Name = "a.exe", PrivateBytes = 3000000000 }); a.Section = Section.Background; var w = Prog("W", 0, 500000000); w.Section = Section.Windows; w.Procs.Add(new Proc { Name = "w.exe", PrivateBytes = 400000000 }); w.Procs.Add(new Proc { Name = "Memory Compression", PrivateBytes = 100000000 });
                return MemoryParts.Of(new Snapshot { Programs = new List<Program> { a, w }, Stats = new SystemStats { MemTotal = 16000000000, MemUsed = (ulong)used, MemKernel = kernel, MemFree = free } });
            };
            var p = parts(8e9, 1.5e9, 2e9); Check("adds up to all the memory there is", Math.Abs(p.Sum(x => x.Bytes) - 16e9) < 1 && p.Count == 7, string.Join(", ", p.Select(x => x.Name + " " + Fmt.Bytes(x.Bytes))));
            Check("and what is in use to what is in use", Math.Abs(p.Where(x => !x.Ready).Sum(x => x.Bytes) - 8e9) < 1);
            p = parts(3.2e9, 1.5e9, 20e9); Check("numbers that don't fit together never go below zero or above the total", p.TrueForAll(x => x.Bytes >= 0) && Math.Abs(p.Sum(x => x.Bytes) - 16e9) < 1);
            p = parts(8e9, 0, 0); Check("adds up where Windows says less, too", Math.Abs(p.Sum(x => x.Bytes) - 16e9) < 1 && p.Count == 5);
        }

        static void Languages()
        {
            Console.WriteLine("Languages");
            L.Use("sl", "a note\n= Memory\n> Pomnilnik\n= {0} of {1}\n> {1}, od tega {0}\n= Broken {0}\n> Zlomljeno {3}\n= day|days\n> dan|dneva|dnevi|dni\n= Empty\n> \n= Two\\nlines\n> Dve\\nvrstici\n");
            Check("says what the file says", L.T("Memory") == "Pomnilnik" && L.T("Two\nlines") == "Dve\nvrstici"); Check("and English for what it leaves out", L.T("Disk") == "Disk" && L.T("Empty") == "Empty");
            Check("words can change places", L.F("{0} of {1}", 1, 2) == "2, od tega 1"); Check("a mistake in the braces breaks nothing", L.F("Broken {0}", 5) == "Broken 5");
            Check("four forms in Slovene", string.Join(" ", new[] { 1, 2, 3, 5, 101, 102, 11 }.Select(n => L.N(n, "day", "days"))) == "1 dan 2 dneva 3 dnevi 5 dni 101 dan 102 dneva 11 dni"); Check("and two where nothing is translated", L.N(1, "disk", "disks") == "1 disk" && L.N(2, "disk", "disks") == "2 disks");
            L.Use("sl", "= d MMMM\n> d. MMMM\n= dddd, d MMMM\n> dddd, d. MMMM\n"); var last = new DateTime(2026, 12, 31); Check("a date in a sentence and one above a list", Fmt.Day(last) == "31. decembra" && Fmt.Day(last, true).EndsWith(", 31. december"), Fmt.Day(last) + ", " + Fmt.Day(last, true));
            L.Use("en", null); Check("and back to English", L.T("Memory") == "Memory" && L.N(2, "day", "days") == "2 days");
        }

        static void SignInRules()
        {
            Console.WriteLine("What each program costs at sign-in");
            var t0 = new DateTime(2026, 1, 1, 8, 0, 0);
            Func<int, int, string, double, double, long, Proc> P = (pid, parent, path, after, cpu, io) => { var p = Fake(pid, parent, path, "X"); p.CreateTime = t0.AddSeconds(after).ToFileTime(); p.CpuTicks = (long)(cpu * 1e7); p.IoBytes = io; return p; };
            Func<string, string, StartupItem> I = (id, cmd) => new StartupItem { Id = id, Name = id, Command = cmd, Path = Startup.ExeOf(cmd), Enabled = true };
            var g = Startup.Group(new List<StartupItem> { I("a", @"""C:\P\Chat\chat.exe"" --tray"), I("b", @"C:\P\Disc\Update.exe --processStart Disc.exe"), I("c", @"C:\Windows\System32\cmd.exe /c C:\x.cmd"), I("d", @"C:\P\Gone\gone.exe") });
            var cmdMine = P(30, 2, @"C:\Windows\System32\cmd.exe", 4, 1, 0); cmdMine.Id.CommandLine = @"""C:\Windows\System32\cmd.exe"" /c C:\x.cmd";
            var cmdOther = P(31, 2, @"C:\Windows\System32\cmd.exe", 5, 9, 0); cmdOther.Id.CommandLine = "cmd.exe /k";
            var r = SignInRecord.Attribute(t0, t0.AddSeconds(-30), 300, g, new List<Proc> {
                P(1, 0, @"C:\Windows\System32\services.exe", -20, 1, 0), P(2, 0, @"C:\Windows\explorer.exe", 1, 5, 0),
                P(10, 2, @"C:\P\Chat\chat.exe", 3, 2, 1000), P(11, 10, @"C:\P\Chat\helper.exe", 5, 1.5, 500), P(12, 10, @"C:\P\Chat\chat.exe", -500, 50, 0),
                P(20, 2, @"C:\P\Disc\app-1\Disc.exe", 6, .5, 0), cmdMine, cmdOther,
                P(40, 2, @"C:\P\Hand\hand.exe", 9, 3, 0), P(41, 40, @"C:\P\Hand\child.exe", 10, 3, 0),
                P(50, 1, @"C:\P\Late\late.exe", 130, 4, 7), P(60, 2, @"C:\P\Chat\chat.exe", 900, 4, 7) });
            Func<string, SignInCost> C = k => r.Items.ContainsKey(k) ? r.Items[k] : null;
            Check("adds up a program and what it started", C("a") != null && Math.Abs(C("a").Cpu - 3.5) < .01 && C("a").Bytes == 1500 && C("a").Processes == 2 && Math.Abs(C("a").After - 3) < .1);
            Check("follows an updater to the real program", C("b") != null && C("b").Processes == 1);
            Check("tells two copies of cmd apart", C("c") != null && C("c").Processes == 1);
            var con = P(70, 1, @"C:\Windows\System32\conhost.exe", 4, 1, 0); con.Id.CommandLine = "conhost.exe --headless run.cmd"; var con2 = P(71, 1, @"C:\Windows\System32\conhost.exe", 4, 1, 0); con2.Id.CommandLine = @"\??\C:\Windows\System32\conhost.exe 0x4";
            var conItem = I("e", "\"conhost.exe\" --headless run.cmd"); Check("finds a program that is named without its folder", SignInRecord.IsFrom(conItem, con) && !SignInRecord.IsFrom(conItem, con2));
            Check("says nothing about what didn't start", C("d") == null);
            var used = SignInRecord.Attribute(t0, t0.AddSeconds(-30), 300, g, new List<Proc> { P(2, 0, @"C:\Windows\explorer.exe", 1, 5, 0), P(10, 2, @"C:\P\Chat\chat.exe", 3, 2, 0), P(11, 10, @"C:\P\Chat\chat.exe", 5, 1, 0), P(13, 10, @"C:\P\Chat\chat.exe", 120, 9, 0), P(14, 2, @"C:\P\Chat\chat.exe", 130, 9, 0) });
            Check("doesn't count using a program later as starting it", Math.Abs(used.Items["a"].Cpu - 3) < .01, used.Items["a"].Cpu.ToString());
            Check("notices what is on no list, minutes later", C(@"seen|C:\P\Late\late.exe") != null && C(@"seen|C:\P\Late\late.exe").By == "services.exe" && C(@"seen|C:\P\Late\late.exe").After > 129);
            Check("doesn't blame startup for what was opened by hand", !r.Items.Keys.Any(k => k.Contains("Hand")) && r.Items.Count == 4, string.Join(", ", r.Items.Keys));
            string f = Path.Combine(Path.GetDirectoryName(_dummy), "s", "signin.txt"); r.Save(f); var again = SignInRecord.Load(f);
            Check("remembers it", again != null && again.SignedIn == t0 && again.Items.Count == 4 && Math.Abs(again.Items["a"].Cpu - 3.5) < .01 && again.Items[@"seen|C:\P\Late\late.exe"].Name == "late.exe");
            var calm = new CalmWatch(); for (int i = 4; i <= 40; i += 2) calm.Add(i, i < 21 ? 80 : 10, 5); Check("finds the moment the PC is free to use", Math.Abs(calm.Ready - 20) < .1, calm.Ready.ToString());
            calm = new CalmWatch(); for (int i = 4; i <= 60; i += 2) calm.Add(i, 5, i % 10 == 0 ? 90 : 5); Check("not while the disk keeps coming back", calm.Ready == 0);
            Func<double, bool, string[], SignInRecord> Rec = (ready, cold, on) => new SignInRecord { SignedIn = t0, Timed = true, Ready = ready, Cold = cold, On = on.ToList() }; Func<double, string> sec = x => x.ToString("0") + " s";
            var was = Rec(74, true, new[] { "a", "b" }); Check("says how much sooner", Rec(41, true, new[] { "a" }).Against(was, sec) == "Ready 41 s after you sign in, 33 s sooner than before"); Check("and when it is later", Rec(94, true, new[] { "a", "c" }).Against(was, sec).EndsWith("20 s later than before"));
            Check("a few seconds are nothing", Rec(71, true, new[] { "a" }).Against(was, sec).EndsWith("about as fast as before")); Check("compares only what can be compared", Rec(41, false, new[] { "a" }).Against(was, sec) == "" && Rec(41, true, new[] { "b", "a" }).Against(was, sec) == "" && Rec(41, true, new[] { "a" }).Against(again, sec) == "");
            was.Save(f); again = SignInRecord.Load(f); Check("remembers that too", again.Timed && again.Cold && again.Ready == 74 && again.On.Count == 2 && Rec(41, true, new[] { "a" }).Comparable(again));
            Func<string, StartupGroup> grp = path => new StartupGroup { Key = path, Name = "x", Zone = Zone.Programs, Items = { I("z", path) } };
            Check("recommends only what is known and not needed", StartupAdvice.MayGo(grp(@"C:\P\steam.exe")) && !StartupAdvice.MayGo(grp(@"C:\P\onedrive.exe")) && !StartupAdvice.MayGo(grp(@"C:\P\unknown.exe")) && !StartupAdvice.MayGo(grp(@"C:\P\officeclicktorun.exe")));
            File.WriteAllText(f, "broken"); Check("a broken file counts as not measured", SignInRecord.Load(f) == null && SignInRecord.Load(f + "x") == null);
            var real = SignInRecord.Time(); Check("knows when this person signed in", real < DateTime.Now && real > DateTime.Now.AddYears(-1), real.ToString("s"));
        }

        static void AutostartRules()
        {
            Console.WriteLine("Everything that starts by itself");
            Func<string, string, StartupItem> T = (path, trig) => Startup.FromTask(path, path.Substring(path.LastIndexOf('\\') + 1), "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Triggers>" + trig + "</Triggers><Actions><Exec><Command>\"" + _dummy + "\"</Command><Arguments>x</Arguments></Exec></Actions></Task>", true);
            Check("a task at sign-in", T(@"\Mine", "<LogonTrigger/>").How == "Task, when you sign in" && T(@"\Mine", "<LogonTrigger/>").Zone == Zone.Programs);
            // Entries that aren't a plain file name. One of these used to take the whole page down.
            var odd = new[] { "cmd /c start \"\" \"C:\\Program Files\\App\\app.exe\"", "powershell -Command \"& 'C:\\x\\y.exe'\"", "\"C:\\a|b.exe\"", "<none>", "\"", "x\"y", "" }.Select((c, n) => new StartupItem { Id = "odd|" + n, Name = "odd", Command = c, Product = "P", Path = Startup.ExeOf(c), Enabled = true }).ToList();
            odd.Add(Startup.FromTask(@"\Odd", "Odd", "<Task><Triggers><LogonTrigger/></Triggers><Actions><Exec><Command>\"" + _dummy + "\" /silent</Command></Exec></Actions></Task>", true));
            var other = Fake(5, 1, @"C:\P\x.exe", "X");
            foreach (var gr in Startup.Group(odd)) { SignInRecord.Belonging(gr, new[] { other }); foreach (var it in gr.Items) SignInRecord.Untold(it); }
            Check("copes with entries that aren't a file name", odd[0].Path == "cmd" && odd[2].Path == null && odd[7].Path == _dummy && odd[7].Zone == Zone.Programs, odd[0].Path + ", " + odd[7].Path);
            string spaced = Path.Combine(Path.GetDirectoryName(_dummy), "with space"); Directory.CreateDirectory(spaced); File.WriteAllText(Path.Combine(spaced, "run.bat"), "");
            var twice = Startup.FromTask(@"\Twice", "Twice", "<Task><Triggers><LogonTrigger/></Triggers><Actions><Exec><Command>\"\"" + _dummy + "\"\"</Command><Arguments>-b</Arguments></Exec></Actions></Task>", true);
            Check("reads a path in two pairs of quotes", twice.Path == _dummy, twice.Path);
            Check("finds a script whose folder has a space", Startup.ExeOf(Path.Combine(spaced, "run.bat") + " arg") == Path.Combine(spaced, "run.bat"));
            Func<string, StartupItem> W = n => new StartupItem { Id = n, Name = n, Command = n, Path = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\System32\\" + n, Publisher = "Microsoft Corporation", Product = "Betriebssystem Microsoft Windows" };
            Check("Windows' own tools stay apart in every language", Startup.Group(new List<StartupItem> { W("robocopy.exe"), W("shutdown.exe") }).Count == 2);
            Check("a task that only runs by hand is left out", T(@"\Mine", "") == null && T(@"\Mine", "<LogonTrigger><Enabled>false</Enabled></LogonTrigger>") == null);
            Check("Windows' own tasks are set apart", T(@"\Microsoft\Windows\X\Y", "<BootTrigger/>").Zone == Zone.Windows && T(@"\Microsoft\Windows\X\Y", "<TimeTrigger/>") == null);
            Check("understands every way a service is written", Startup.ServiceFile(@"\SystemRoot\System32\drivers\a.sys").EndsWith(@"\System32\drivers\a.sys") && Startup.ServiceFile(@"\??\C:\b c\d.sys") == @"C:\b c\d.sys" && Startup.ServiceFile("\"C:\\e f\\g.exe\" -h") == @"C:\e f\g.exe" && Startup.ServiceFile("") == null);
            string key = @"Software\TmnSelfTest" + Process.GetCurrentProcess().Id;
            try
            {
                Action<string, int, int, string, bool, bool> S = (n, type, start, img, delayed, trigger) =>
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(key + @"\S\" + n)) { k.SetValue("Type", type); k.SetValue("Start", start); k.SetValue("ImagePath", img); if (delayed) k.SetValue("DelayedAutostart", 1); if (trigger) k.CreateSubKey(@"TriggerInfo\0").Dispose(); }
                };
                S("auto", 16, 2, "\"" + _dummy + "\" run", false, false); S("later", 16, 2, _dummy, true, false); S("asked", 16, 3, _dummy, false, true); S("manual", 16, 3, _dummy, false, false); S("dead", 16, 4, _dummy, false, false);
                S("offbytmn", 16, 3, _dummy, false, false); S("nodriver", 1, 0, "", false, false); S("win", 32, 2, @"%SystemRoot%\system32\svchost.exe -k x", false, false);
                using (var k = Registry.CurrentUser.CreateSubKey(key + @"\K")) k.SetValue("offbytmn", 2);
                var l = new List<StartupItem>(); Startup.FromServices(l, Registry.CurrentUser, key + @"\S", key + @"\K");
                Func<string, StartupItem> F = n => l.Find(i => i.Id == "svc|" + n);
                Check("services: automatic, delayed and on request", F("auto").How == "Service, when Windows starts" && F("later").How.Contains("two minutes") && F("asked").How.Contains("asks") && F("auto").Zone == Zone.Programs);
                Check("not those that only start by hand, or drivers that aren't loaded", F("manual") == null && F("dead") == null && !l.Exists(i => i.Id.StartsWith("drv|")));
                Check("one TMN switched off stays on the list, as off", F("offbytmn") != null && !F("offbytmn").Enabled);
                Check("Windows' own service is set apart", F("win").Zone == Zone.Windows);
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(key, false); }
        }

        static void UpdateRules()
        {
            Console.WriteLine("Updates");
            string h = new string('a', 64);
            Func<string, bool> bad = t => { try { Updates.Parse(t); return false; } catch (InvalidDataException) { return true; } };
            var r = Updates.Parse("\uFEFFversion=1.10.0\r\nsha256=" + h.ToUpper() + "\r\nsize=123\r\nnotes=a=b\r\nlater=x\r\n");
            Check("reads the list of versions", r.Version == new Version(1, 10, 0) && r.Sha256 == h && r.Size == 123 && r.Notes == "a=b");
            Check("1.10 is newer than 1.9", r.Version > new Version(1, 9, 5));
            Check("refuses a page that is something else", bad("<html>Sign in to the hotel Wi-Fi</html>") && bad(""));
            Check("refuses a list without a checksum, or with half of one", bad("version=1.2.0\nsize=5") && bad("version=1.2.0\nsize=5\nsha256=abc"));
            Check("refuses silly sizes", bad("version=1.2.0\nsize=0\nsha256=" + h) && bad("version=1.2.0\nsize=99999999999\nsha256=" + h));
            string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            string hash; using (var sha = System.Security.Cryptography.SHA256.Create()) using (var f = File.OpenRead(exe)) hash = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
            Func<Release, bool> no = x => { try { Updates.Verify(x, exe); return false; } catch (InvalidDataException) { return true; } };
            Check("refuses a different program even with the right checksum", no(new Release { Version = new Version(1, 2, 0), Sha256 = hash, Size = new FileInfo(exe).Length }));
        }

        /// <summary>What the admin helper does for the copy everyone uses, from a server on this PC and in an ordinary folder.</summary>
        static void UpdateShared(string inst)
        {
            string tmn = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\bin\TMN.exe"));
            if (!File.Exists(tmn)) { Console.WriteLine("  skip  TMN.exe isn't built"); return; }
            byte[] exe = File.ReadAllBytes(tmn); string hash; using (var sha = System.Security.Cryptography.SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(exe)).Replace("-", "");
            var v = FileVersionInfo.GetVersionInfo(tmn); string version = v.FileMajorPart + "." + v.FileMinorPart + "." + v.FileBuildPart; bool wrong = true;
            var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); server.Start();
            new Thread(() =>
            {
                try
                {
                    while (true)
                        using (var c = server.AcceptTcpClient())
                        using (var s = c.GetStream())
                        {
                            var ask = new StreamReader(s); string first = ask.ReadLine() ?? ""; while (!string.IsNullOrEmpty(ask.ReadLine())) { }
                            byte[] body = first.Contains("latest.txt") ? System.Text.Encoding.ASCII.GetBytes("version=" + version + "\nsha256=" + (wrong ? new string('0', 64) : hash) + "\nsize=" + exe.Length + "\n") : exe;
                            byte[] head = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                            s.Write(head, 0, head.Length); s.Write(body, 0, body.Length);
                        }
                }
                catch (System.Net.Sockets.SocketException) { } catch (IOException) { }
            }) { IsBackground = true }.Start();
            Environment.SetEnvironmentVariable("TMN_UPDATES", "http://127.0.0.1:" + ((System.Net.IPEndPoint)server.LocalEndpoint).Port);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(inst)); File.WriteAllText(inst, "old"); bool refused = false;
                try { Elevated.Update(inst); } catch (InvalidDataException) { refused = true; }
                Check("the shared copy stays when the download isn't what was published", refused && File.ReadAllText(inst) == "old" && !File.Exists(inst + ".new"));
                wrong = false;
                Check("and is replaced when it is", Elevated.Update(inst) == Elevated.Ok && new FileInfo(inst).Length == exe.Length && !File.Exists(inst + ".new") && !File.Exists(Elevated.Aside(inst)));
            }
            finally { Environment.SetEnvironmentVariable("TMN_UPDATES", null); server.Stop(); File.Delete(inst); }
        }

        static void Rules()
        {
            Console.WriteLine("Grouping and safety");
            var g = G(Fake(10, 1, @"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google LLC"),
                      Fake(11, 10, @"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google LLC", "chrome.exe --type=renderer --x"),
                      Fake(12, 1, @"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google LLC"));
            Check("many copies of one program are one entry", g.Count == 1 && g[0].Procs.Count == 3);
            Check("a browser tab process is named in words", g[0].Procs[1].Label == "Page or tab", g[0].Procs[1].Label);
            g = G(Fake(10, 1, @"C:\Apps\Vendor\Teams\teams.exe", "Vendor"),
                  Fake(11, 10, @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\140\msedgewebview2.exe", "Microsoft Corporation"),
                  Fake(12, 11, @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\140\msedgewebview2.exe", "Microsoft Corporation"));
            Check("embedded web views count towards their app", g.Count == 1 && g[0].Procs.Count == 3);
            g = G(Fake(10, 1, @"C:\Program Files (x86)\Steam\steam.exe", "Valve"),
                  Fake(11, 10, @"C:\Program Files (x86)\Steam\bin\cef\steamwebhelper.exe", "Valve"),
                  Fake(12, 10, @"C:\Program Files (x86)\Steam\steamapps\common\Game\game.exe", ""));
            Check("a launcher's helper joins it, a game does not", g.Count == 2 && g.Exists(x => x.Procs.Count == 2));
            g = G(Fake(10, 1, @"C:\Windows\explorer.exe", "Microsoft Corporation"), Fake(11, 10, @"C:\Tools\App\app.exe", "X"));
            Check("programs opened from Explorer are their own", g.Count == 2);

            string why;
            foreach (var n in new[] { "csrss.exe", "lsass.exe", "winlogon.exe", "services.exe", "smss.exe", "wininit.exe", "dwm.exe", "svchost.exe" })
                Check(n + " can't be ended", Grouper.SafetyOf(Fake(50, 1, @"C:\Windows\System32\" + n, "Microsoft Corporation"), out why) == Safety.Locked);
            Check("a fake csrss.exe in Temp can be ended", Grouper.SafetyOf(Fake(50, 1, @"C:\Users\x\AppData\Local\Temp\csrss.exe", ""), out why) == Safety.Free);
            var nodes = G(Fake(60, 1, @"C:\Program Files\nodejs\node.exe", "Node.js"), Fake(61, 1, @"C:\Program Files\nodejs\node.exe", "Node.js"), Fake(62, 61, @"C:\Program Files\nodejs\node.exe", "Node.js"));
            string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
            var mineToo = Fake(70, 1, chrome, "Google"); var theirs = Fake(71, 1, chrome, "Google"); theirs.Session = Grouper.MySession + 5;
            var theirChild = Fake(72, 71, chrome, "Google"); theirChild.Session = theirs.Session;
            var two = G(mineToo, theirs, theirChild);
            Check("another user's Chrome is not mine", two.Count == 2 && two.Any(x => x.Procs.Count == 1 && x.Main.Pid == 70 && x.Safety == Safety.Free) && two.Any(x => x.Procs.Count == 2 && x.Safety == Safety.Confirm && x.Name.EndsWith("(another user)")));
            var svc = Fake(73, 1, @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", "Microsoft Corporation"); svc.Session = 0;
            Check("a service's PowerShell is not mine", G(svc, Fake(74, 1, svc.Id.Path, "Microsoft Corporation")).Count == 2);
            Check("two unrelated scripts count as two things to end", nodes.Count == 1 && nodes[0].Separate == 2);
            Check("a script with its own child is one thing", G(Fake(61, 1, @"C:\Program Files\nodejs\node.exe", "Node.js"), Fake(62, 61, @"C:\Program Files\nodejs\node.exe", "Node.js"))[0].Separate == 1);
            Check("unsaved marks are noticed", Grouper.LooksUnsaved("*notes.txt - Notepad") && Grouper.LooksUnsaved("\u25CF app.js - Code") && !Grouper.LooksUnsaved("Inbox - Mail"));
            Check("scripts are named", Grouper.Script("\"C:\\Program Files\\nodejs\\node.exe\" --inspect C:\\web\\site\\server.js --port 3000") == "site\\server.js --port 3000");
            Check("arguments are split from the exe", Killer.ArgsOf("\"C:\\a b\\c.exe\" --x \"y z\"") == "--x \"y z\"" && Killer.ArgsOf("c.exe") == "");
            Check("also when the path has spaces and no quotes", Killer.ArgsOf("C:\\a b\\c.exe --x 1", "C:\\A b\\c.exe") == "--x 1" && Killer.ArgsOf("C:\\a b\\c --x 1", "C:\\a b\\c.exe") == "--x 1" && Killer.ArgsOf("C:\\a b\\c.exe", "C:\\a b\\c.exe") == "" && Killer.ArgsOf("c.exe -y", "C:\\a b\\c.exe") == "-y");
        }

        // ---------------------------------------------------------------- the real PC
        static void Live()
        {
            Console.WriteLine("Reading this PC");
            var burn = Start("burn"); var mem = Start("memory");
            using (var s = new Sampler())
            {
                var sw = Stopwatch.StartNew(); s.Take(); long first = sw.ElapsedMilliseconds;
                Thread.Sleep(1000); s.Take(); Thread.Sleep(1000); s.Take(); Thread.Sleep(1000);
                sw.Restart(); var snap = s.Take(); long next = sw.ElapsedMilliseconds;
                int real = Process.GetProcesses().Length;
                Check("sees every process", Math.Abs(snap.ByPid.Count + 1 - real) <= 6, snap.ByPid.Count + " vs " + real);
                Check("groups them", snap.Programs.Count < snap.ByPid.Count, snap.ByPid.Count + " processes, " + snap.Programs.Count + " programs");
                Check("fast enough", next < 150, "first " + first + " ms, then " + next + " ms");
                int noPath = snap.ByPid.Values.Count(p => p.Id.Path == null);
                Check("knows where almost everything runs from", noPath <= 8, noPath + " without a path: " + string.Join(", ", snap.ByPid.Values.Where(p => p.Id.Path == null).Select(p => p.Name).Take(9)));
                double expect = 100.0 / Environment.ProcessorCount, got = snap.ByPid[burn.Id].Cpu;
                Check("measures CPU", got > expect * 0.5 && got < expect * 1.3, got.ToString("0.0") + "% for one busy core, expected about " + expect.ToString("0.0"));
                double mb = snap.ByPid[mem.Id].PrivateBytes / 1048576.0;
                Check("measures memory", mb > 195 && mb < 260, mb.ToString("0") + " MB for a 200 MB block");
                Check("system numbers make sense", snap.Stats.Cpu > 0 && snap.Stats.MemUsed > 0 && snap.Stats.MemUsed < snap.Stats.MemTotal && snap.Stats.Cores.Length == Environment.ProcessorCount,
                    "cpu " + snap.Stats.Cpu.ToString("0") + "%, gpu " + snap.Stats.Gpu.ToString("0") + "%, disk " + snap.Stats.DiskActive.ToString("0") + "%");
                // Needs the internet. Without it the rate stays 0, which is right too, and only that is checked.
                var get = Start("fetch https://github.com/aljaztajhman/tmn-downloads/releases/download/v2.0.0/TMN.exe"); Snapshot net = null; double most = -1;
                for (int i = 0; i < 12; i++) { Thread.Sleep(1000); net = s.Take(); Proc g; if (net.ByPid.TryGetValue(get.Id, out g)) most = Math.Max(most, g.NetRate); }
                bool online = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable();
                if (net.Stats.HasNet) Check("measures network use per program", online ? most > 50e3 : most == 0, Fmt.Rate(most) + " at most, whole PC " + Fmt.Rate(net.Stats.NetDown) + ", " + net.ByPid.Values.Count(p => p.NetRate >= 0) + " of " + net.ByPid.Count + " processes readable");
                else Check("says nothing about the network where Windows doesn't", net.ByPid.Values.All(p => p.NetRate < 0));
                Check("a program that sends nothing shows 0", net.ByPid[burn.Id].NetRate == (net.Stats.HasNet ? 0 : -1));
                sw.Restart(); s.Take(); Check("and it stays fast", sw.ElapsedMilliseconds < 150, sw.ElapsedMilliseconds + " ms");
                foreach (var n in new[] { "csrss.exe", "lsass.exe", "wininit.exe", "services.exe", "System" })
                    foreach (var pg in snap.Programs.Where(x => x.Procs.Exists(p => p.Name == n))) Check("live " + n + " is locked", pg.Safety == Safety.Locked);
                if (Environment.GetCommandLineArgs().Contains("--list"))
                    foreach (var pg in snap.Programs.OrderBy(x => x.Section).ThenBy(x => x.Name))
                        Console.WriteLine("    {0,-10} {1,-8} {2,-44} x{3,-3} {4,6:0} MB  {5}", pg.Section, pg.Safety, pg.Name, pg.Procs.Count, pg.Memory / 1048576.0, pg.Main.Name);
            }
        }

        static void Killing()
        {
            Console.WriteLine("Ending programs (test programs only)");
            using (var s = new Sampler())
            {
                var fam = Start("family"); var g = WholeFamily(s, fam);
                Check("a family of 5 is one entry", g != null && g.Procs.Count == 5, g == null ? "none" : g.Procs.Count + "");
                if (g == null || g.Procs.Any(p => p.Name != "TmnTestDummy.exe")) { Check("only test programs in the entry", false); return; }
                using (var second = Process.GetProcessById(g.Procs[1].Pid)) second.PriorityClass = ProcessPriorityClass.BelowNormal;
                Func<uint, int> having = c => g.Procs.Count(p => Killer.PriorityOf(p) == c);
                Check("lowers the priority of all five", Killer.SetPriority(g.Procs, Killer.Low, g.Main) && having(Killer.Low) == 5);
                Check("raises it too", Killer.SetPriority(g.Procs, Killer.High, g.Main) && having(Killer.High) == 5);
                Check("normal puts back what each one had", Killer.SetPriority(g.Procs, Killer.Normal, g.Main) && having(Killer.Normal) == 4 && having(0x4000) == 1);
                Check("normal again changes nothing the program chose itself", Killer.SetPriority(g.Procs, Killer.Normal, g.Main) && having(Killer.Normal) == 4 && having(0x4000) == 1);
                var sw = Stopwatch.StartNew(); var r = Killer.End(g.Procs); sw.Stop();
                if (sw.ElapsedMilliseconds > 2000) Console.WriteLine("  note  ending five took " + sw.ElapsedMilliseconds + " ms");
                Check("one End ends all five", r.AllGone && r.Ended == 5 && g.Procs.All(p => !Alive(p.Pid)), r.Ended + " in " + sw.ElapsedMilliseconds + " ms");

                Slowing(s);

                fam = Start("family"); g = WholeFamily(s, fam); r = Killer.End(new[] { g.Procs.First(p => p.Pid == fam.Id) });
                Check("ending one process leaves its children alone", r.Ended == 1 && g.Procs.Count(p => Alive(p.Pid)) == 4, r.Ended + " ended");
                Killer.End(g.Procs);

                var one = Start("sleep"); Thread.Sleep(500);
                var pr = s.Take().ByPid[one.Id];
                var wrong = new Proc { Pid = pr.Pid, CreateTime = pr.CreateTime + 1, Name = pr.Name, Id = pr.Id };
                Killer.End(new[] { wrong });
                Check("a reused process number is never ended by mistake", Alive(one.Id));
                Check("saved targets decode back", Killer.Decode(Killer.Encode(new[] { pr })).Count == 1 && Killer.Decode(Killer.Encode(new[] { wrong })).Count == 0);

                bool froze = Killer.SetFrozen(new[] { pr }, true); Thread.Sleep(400);   // threads stop at their next safe point
                Check("freezes", froze && s.Take().ByPid[one.Id].Frozen);
                Check("resumes", Killer.SetFrozen(new[] { pr }, false) && !s.Take().ByPid[one.Id].Frozen);
                Check("a frozen program can still be ended", Killer.SetFrozen(new[] { pr }, true) && Killer.End(new[] { pr }).AllGone && !Alive(one.Id));

                var sys = s.Take().ByPid.Values.First(p => p.Name == "csrss.exe");
                r = Killer.End(new Proc[] { });
                Check("ending nothing does nothing", r.Ended == 0 && r.AllGone);
                string wd; var shield = s.Take().ByPid.Values.Where(p => Services.Shielded.Contains(p.Pid)).ToList();
                Check("what Windows shields can't be ended (" + shield.Count + ")", shield.TrueForAll(p => Grouper.SafetyOf(p, out wd) == Safety.Locked));
                string why; Check("the kill path itself checks the lock", Grouper.SafetyOf(sys, out why) == Safety.Locked);
            }
        }

        static string Look(int pid)
        {
            int err; var p = Process.GetProcessById(pid); IntPtr h = Native.OpenExact(pid, p.StartTime.ToFileTimeUtc(), 0, out err);
            if (h == IntPtr.Zero) return "closed"; try { return Slower.Read(h).Encode(); } finally { Native.CloseHandle(h); }
        }

        /// <summary>Starting and ending takes longer on a busy PC, and these tests run beside others.</summary>
        static bool Soon(Func<bool> ok) { for (int i = 0; i < 40; i++) { Thread.Sleep(250); if (ok()) return true; } return false; }

        static void Slowing(Sampler s)
        {
            string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tmn-slower-" + Process.GetCurrentProcess().Id + ".txt"); System.IO.File.Delete(file);
            var fam = Start("family"); var g = WholeFamily(s, fam); if (g == null) { Check("found the family to slow down", false); return; }
            using (var second = Process.GetProcessById(g.Procs[1].Pid)) second.PriorityClass = ProcessPriorityClass.BelowNormal;
            var before = g.Procs.ToDictionary(p => p.Pid, p => Look(p.Pid));
            Func<int, bool> slow = pid => { var v = Look(pid).Split(','); return v[0] == "64" && Convert.ToString(long.Parse(v[1]), 2).Count(c => c == '1') == Slower.Threads; };
            var it = new Slower(file); bool did = it.Slow(g);
            Check("slows down all five", did && g.Procs.All(p => slow(p.Pid)), before[g.Procs[0].Pid] + " to " + Look(g.Procs[0].Pid));
            using (var one = Process.GetProcessById(g.Procs[2].Pid)) one.PriorityClass = ProcessPriorityClass.Normal;
            it.Tick(s.Take()); Check("a program can't speed itself up again", slow(g.Procs[2].Pid));
            it = new Slower(file); it.Tick(s.Take()); Check("a new TMN still knows it", it.Find(g.Key) != null && it.Find(g.Key).Running);
            Check("puts back exactly what each one had", it.Release(g.Key) && g.Procs.All(p => Look(p.Pid) == before[p.Pid]), Look(g.Procs[1].Pid));
            Check("and forgets it", it.All().Count == 0 && !System.IO.File.Exists(file));
            // Two TMNs, one of them opened as admin.
            it.Slow(g); var two = new Slower(file); two.Tick(s.Take()); two.Release(g.Key); Thread.Sleep(50); it.Tick(s.Take());
            Check("full speed in one TMN isn't undone by another", it.All().Count == 0 && g.Procs.All(p => Look(p.Pid) == before[p.Pid]), Look(g.Procs[0].Pid));
            two.Slow(g); it.Tick(s.Take()); Check("and one knows what the other slowed down", it.Find(g.Key) != null && it.Release(g.Key) && g.Procs.All(p => Look(p.Pid) == before[p.Pid]), Look(g.Procs[0].Pid));
            using (var low = Process.GetProcessById(g.Procs[3].Pid)) { low.PriorityClass = ProcessPriorityClass.Idle; string own = Look(low.Id); it.Slow(g); it.Release(g.Key); Check("a low priority someone chose comes back", Look(low.Id) == own, own + " to " + Look(low.Id)); low.PriorityClass = ProcessPriorityClass.Normal; }
            it.Slow(g); it.SetAlways(g.Key, true); Killer.End(g.Procs);
            Check("remembers one to always slow down", Soon(() => { it.Tick(s.Take()); return it.Find(g.Key) != null && !it.Find(g.Key).Running; }));
            it = new Slower(file); var again = Start("sleep"); Check("slows it down when it comes back", Soon(() => { it.Tick(s.Take()); return slow(again.Id); }));
            it.SetAlways(g.Key, false); Killer.End(new[] { s.Take().ByPid[again.Id] }); Check("otherwise it ends with the program", Soon(() => { it.Tick(s.Take()); return it.All().Count == 0; }));
            // A launcher is slow, and what it opens belongs to another program.
            string other = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TmnTestGame" + (Environment.Is64BitProcess ? 64 : 32) + ".exe"); System.IO.File.Copy(_dummy, other, true);
            var launcher = Start("launch \"" + other + "\""); Thread.Sleep(600); var lp = Find(s.Take(), launcher); it.Slow(lp);
            Process game = null; for (int i = 0; i < 400 && game == null; i++) { Thread.Sleep(100); game = Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(other)).FirstOrDefault(); }
            Check("what it opens starts out slow", game != null && slow(game.Id)); if (game == null) { launcher.Kill(); return; }
            Thread.Sleep(300); it.Tick(s.Take()); Check("and gets full speed at once, though its launcher stays slow", !slow(game.Id) && slow(launcher.Id), Look(game.Id));
            game.Kill(); game.WaitForExit(20000); launcher.Kill(); launcher.WaitForExit(20000); it.Release(lp.Key); System.IO.File.Delete(other); System.IO.File.Delete(file);
        }

        /// <summary>On a busy PC five processes can take many seconds to start.</summary>
        static Program WholeFamily(Sampler s, Process fam)
        {
            Program g = null; var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 20000) { Thread.Sleep(500); g = Find(s.Take(), fam); if (g != null && g.Procs.Count >= 5) break; }
            Thread.Sleep(500); return Find(s.Take(), fam) ?? g;
        }

        static void KillingWindows()
        {
            Console.WriteLine("Closing programs with windows");
            using (var s = new Sampler())
            {
                var win = Start("window"); var uns = Start("unsaved"); Thread.Sleep(2000);
                var snap = s.Take(); var g = Find(snap, win);
                Check("a program with a window is an app", g != null && g.Section == Section.Apps);
                Check("unsaved work is noticed", g != null && g.UnsavedTitle != null);
                Killer.CloseNormally(snap.ByPid[win.Id].Windows ?? new List<WindowInfo>()); win.WaitForExit(4000);
                Check("closes normally", win.HasExited);
                Killer.End(new[] { snap.ByPid[uns.Id] });

                var asks = Start("asks"); Thread.Sleep(1500); snap = s.Take();
                Killer.CloseNormally(snap.ByPid[asks.Id].Windows ?? new List<WindowInfo>()); Thread.Sleep(1000);
                Check("a program that refuses to close stays", !asks.HasExited);
                Check("but End ends it", Killer.End(new[] { snap.ByPid[asks.Id] }).AllGone && !Alive(asks.Id));
            }
        }

        static void Hanging()
        {
            Console.WriteLine("Programs that stopped responding");
            using (var s = new Sampler())
            {
                var hang = Start("hang"); Thread.Sleep(1500);
                // Windows calls a window hung once input has gone unanswered for 5 seconds.
                var snap = s.Take(); if (snap.ByPid[hang.Id].Windows != null) Killer.CloseNormally(snap.ByPid[hang.Id].Windows);
                Thread.Sleep(6500); snap = s.Take(); var g = Find(snap, hang);
                Check("shows as not responding", g != null && g.Hung);
                var sw = Stopwatch.StartNew(); Killer.End(new[] { snap.ByPid[hang.Id] });
                Check("and ends at once", !Alive(hang.Id), sw.ElapsedMilliseconds + " ms");
            }
        }

        /// <summary>One folder nobody may read must not hide what is in the others.</summary>
        static void FolderSearch()
        {
            string root = Path.Combine(Path.GetTempPath(), "tmn-folders-" + Process.GetCurrentProcess().Id), shut = Path.Combine(root, "a"), open = Path.Combine(root, "b");
            Directory.CreateDirectory(shut); Directory.CreateDirectory(open); File.WriteAllText(Path.Combine(open, "x.txt"), "x"); File.WriteAllText(Path.Combine(open, "y.txt"), "y");
            var rule = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
            var acl = Directory.GetAccessControl(shut); acl.AddAccessRule(rule); Directory.SetAccessControl(shut, acl);
            try
            {
                bool all; var got = FileLocks.FilesIn(root, 100, out all);
                Check("a locked folder doesn't end the search", got.Count == 2 && !all, got.Count + " files, all " + all);
                got = FileLocks.FilesIn(open, 100, out all); Check("and a folder without one is searched completely", got.Count == 2 && all);
                got = FileLocks.FilesIn(open, 1, out all); Check("a search that is cut short says so", got.Count == 1 && !all);
            }
            finally { acl.RemoveAccessRule(rule); Directory.SetAccessControl(shut, acl); Directory.Delete(root, true); }
        }

        static void LookupTests()
        {
            Console.WriteLine("Lookups");
            int port = 40000 + Process.GetCurrentProcess().Id % 20000;
            var l = Start("listen " + port); string f = Path.Combine(Path.GetDirectoryName(_dummy), "locked.txt");
            var k = Start("lock \"" + f + "\""); Thread.Sleep(1200);
            var on = Ports.PidsOn(port); for (int i = 0; i < 40 && on.Count == 0; i++) { Thread.Sleep(200); on = Ports.PidsOn(port); }   // a busy PC starts programs slowly
            Check("finds who uses a port", on.Count == 1 && on.Contains(l.Id));
            var h = FileLocks.PidsHolding(new[] { f });
            FolderSearch();
            Check("finds who holds a file", h.Count == 1 && h.Contains(k.Id));
            l.Kill(); k.Kill(); k.WaitForExit(); File.Delete(f);
            Func<string, string> opens = q => { var t = Shell.Resolve(q); return t == null ? "" : Path.GetFileName(t.Item1).ToLower() + "|" + t.Item2; };
            Check("knows what typed names open", opens("regedit") == "regedit.exe|" && opens("cmd /k dir") == "cmd.exe|/k dir" && opens("services.msc") == "services.msc|" && opens("\"" + _dummy + "\" window") == "tmntestdummy.exe|window", opens("regedit") + " " + opens("cmd /k dir") + " " + opens("services.msc"));
            Check("and what they don't", new[] { "", "a", ":3000", "zzqqy", "zz qq", "\"", "\"x", "*.exe", "C:", "C:\\", "C:\\Windows", @"\\server\x\y.exe", "..\\cmd", new string('x', 40000) }.All(q => Shell.Resolve(q) == null));
            Check("sees that the desktop is there", !Shell.DesktopMissing());
            Func<string, string, bool, Proc> N = (name, path, win) => new Proc { Name = name, Id = new Identity { Path = path, InWindowsDir = win } };
            Check("explains svchost", Explain.For(N("svchost.exe", @"C:\Windows\System32\svchost.exe", true)).StartsWith("Runs the services") && Explain.For(N("zzz.exe", @"C:\zzz.exe", false)) == null);
            Check("but not one that only borrows the name", Explain.For(N("svchost.exe", @"C:\Users\Me\svchost.exe", false)) == Explain.Borrowed && Explain.For(N("chrome.exe", @"C:\P\chrome.exe", false)) != Explain.Borrowed);
            Check("and doesn\u2019t suspect one whose place can\u2019t be read", Explain.For(N("csrss.exe", null, false)) != Explain.Borrowed);
        }

        /// <summary>A task of our own that would run in the year 2099, switched off and on again, then deleted.</summary>
        static void TaskSwitch(string name)
        {
            Func<string, int> sch = args => { using (var p = Process.Start(new ProcessStartInfo("schtasks.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); return p.ExitCode; } };
            string xml = Path.Combine(Path.GetDirectoryName(_dummy), "task.xml");
            File.WriteAllText(xml, "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Triggers><TimeTrigger><StartBoundary>2099-01-01T00:00:00</StartBoundary></TimeTrigger></Triggers><Actions><Exec><Command>" + _dummy + "</Command><Arguments>sleep</Arguments></Exec></Actions></Task>", System.Text.Encoding.Unicode);
            if (sch("/create /tn " + name + " /xml \"" + xml + "\"") != 0) { Console.WriteLine("  skip  this account may not make tasks"); return; }
            try
            {
                string id = "task|\\" + name; Func<StartupItem> get = () => Startup.Everything().Find(i => i.Id == id);
                Check("lists a scheduled task", get() != null && get().Enabled && get().How == "Task, on a schedule");
                Startup.Set(id, false); Check("switches a task off", !get().Enabled); Startup.Set(id, true); Check("and on again", get().Enabled);
            }
            finally { sch("/delete /f /tn " + name); }
        }

        static void StartupTests()
        {
            Console.WriteLine("Startup");
            const string run = @"Software\Microsoft\Windows\CurrentVersion\Run", ap = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", prefix = "TmnSelfTest";
            string name = prefix + Process.GetCurrentProcess().Id;
            using (var k = Registry.CurrentUser.CreateSubKey(run)) k.SetValue(name, "\"" + _dummy + "\" sleep");
            try
            {
                Func<StartupItem> get = () => Startup.List().Find(i => i.Id == "user|" + name);
                Check("lists startup programs", get() != null && get().Enabled, Startup.List().Count + " on this PC");
                Check("the admin helper refuses anything else", !Startup.IsMachineItem("user|" + name) && !Startup.IsMachineItem("pc|" + name) && !Startup.IsMachineItem("nonsense"));
                // The Task Manager switch, tried in the current user's registry, where Windows ignores it.
                const string hook = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe";
                // The 64-bit and 32-bit runs use the same key at the same time, so they take turns.
                using (var turn = new Mutex(false, "Local\\TmnSelfTestHook")) { try { turn.WaitOne(60000); } catch (AbandonedMutexException) { }
                using (var had = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(hook))
                    if (had == null)
                        try
                        {
                            var hive = Microsoft.Win32.RegistryHive.CurrentUser;
                            string inst = Path.Combine(Path.GetDirectoryName(_dummy), "inst", "TMN.exe");
                            Check("replacing Task Manager installs a copy", Elevated.ReplaceTaskManager(hive, inst, true) == Elevated.Ok && File.Exists(inst) && Elevated.ReplacementFor(hive) == "\"" + inst + "\"");
                            Check("knows when that copy is older", Elevated.OlderCopy(hive, inst, new Version(99, 0, 0)) != null && Elevated.OlderCopy(hive, inst, new Version(0, 0, 0)) == null);
                            Check("doing it again updates the copy", Elevated.ReplaceTaskManager(hive, inst, true) == Elevated.Ok && File.Exists(inst) && !File.Exists(inst + ".old") && !File.Exists(Elevated.Aside(inst)));
                            Check("switching it off removes both", Elevated.ReplaceTaskManager(hive, inst, false) == Elevated.Ok && !File.Exists(inst) && Elevated.ReplacementFor(hive) == null);
                            File.Copy(Path.Combine(Environment.SystemDirectory, "notepad.exe"), inst);   // any program with a higher version
                            long size = new FileInfo(inst).Length;
                            Check("a newer copy is not replaced by an older one", Elevated.ReplaceTaskManager(hive, inst, true) == Elevated.Ok && new FileInfo(inst).Length == size);
                            Elevated.ReplaceTaskManager(hive, inst, false);
                            UpdateShared(inst);
                            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(hook)) k.SetValue("Debugger", "other.exe");
                            Check("another tool's setting is left alone", Elevated.ReplaceTaskManager(hive, inst, true) == Elevated.Taken && Elevated.ReplaceTaskManager(hive, inst, false) == Elevated.Ok && Elevated.ReplacementFor(hive) == "other.exe" && Elevated.OlderCopy(hive, inst, new Version(99, 0, 0)) == null);
                        }
                        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(hook, false); }
                    else Console.WriteLine("  skip  this account already has a Task Manager setting of its own");
                turn.ReleaseMutex(); }
                SignInRecord.OnceName = name;
                SignInRecord.Planned = true; Check("plans a measurement", SignInRecord.Planned); SignInRecord.Planned = false; Check("and takes it back", !SignInRecord.Planned);
                var everything = Startup.Everything(); var groups = Startup.Group(everything);
                Check("finds services, tasks and drivers on this PC", everything.Exists(i => i.Id.StartsWith("svc|")) && everything.Exists(i => i.Id.StartsWith("task|")) && everything.Exists(i => i.Id.StartsWith("drv|")), everything.Count + " in " + groups.Count + " groups");
                Check("the admin helper won't touch Windows' own", !Startup.IsMachineItem("svc|RpcSs") && !Startup.IsMachineItem("svc|WinDefend") && !Startup.IsMachineItem(everything.Find(i => i.Id.StartsWith("drv|")).Id));
                TaskSwitch(name);
                Startup.Set("user|" + name, false); Check("switches one off", !get().Enabled);
                Startup.Set("user|" + name, true); Check("switches it back on", get().Enabled);
            }
            finally
            {
                using (var k = Registry.CurrentUser.OpenSubKey(run, true)) k.DeleteValue(name, false);
                using (var k = Registry.CurrentUser.OpenSubKey(ap, true)) if (k != null) k.DeleteValue(name, false);
            }
            if (Environment.GetCommandLineArgs().Contains("--list")) foreach (var i in Startup.List()) Console.WriteLine("    " + (i.Enabled ? "on  " : "off ") + i.Name + "  (" + i.Id.Split('|')[0] + ")");
        }
    }
}
