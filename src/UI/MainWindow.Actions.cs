using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Tmn
{
    public partial class MainWindow
    {
        // ------------------------------------------------------------------ ending
        private void End_Click(object s, RoutedEventArgs e)
        {
            var r = ((FrameworkElement)s).DataContext as LiveRow;
            if (r != null) RequestEnd(new List<LiveRow> { r });
        }
        private void PanelEnd_Click(object s, RoutedEventArgs e) { EndSelected(); }
        private void EndSelected()
        {
            var picked = List.SelectedItems.OfType<LiveRow>().ToList();
            // A process whose whole program is also selected is covered already.
            picked.RemoveAll(r => r is ProcRow && picked.Contains(((ProcRow)r).Owner));
            RequestEnd(picked);
        }

        private void RequestEnd(List<LiveRow> rows)
        {
            var self = rows.OfType<ProgramRow>().FirstOrDefault(r => r.Program.IsSelf);
            if (self != null && rows.Count == 1) { Quit(); return; }
            rows = rows.Where(r => r.CanEnd && r != self && ProcsOf(r).TrueForAll(Killer.MayTouch)).ToList();
            if (rows.Count == 0) return;

            var admin = rows.Where(r => r.State == EndState.NeedsAdmin).ToList();
            if (admin.Count > 0) { EndAsAdmin(admin); rows = rows.Except(admin).ToList(); if (rows.Count == 0) return; }

            // Pressing again while it closes politely means: now. The second half of a double-click doesn't.
            foreach (var r in rows.Where(r => r.State == EndState.Closing).ToList())
            {
                if (IsNewPress(r)) r.State = EndState.Ending;
                rows.Remove(r);
            }
            // The second half of a double-click is not an answer to a question that just appeared.
            rows = rows.Where(r => r.State != EndState.Confirming || IsNewPress(r)).ToList();
            if (rows.Count == 0) return;

            // Risky ones ask once, on the button itself. Nothing in the batch ends until that is answered.
            var ask = rows.Where(r => r.State != EndState.Confirming && Risky(r)).ToList();
            if (ask.Count > 0) { Ask(ask, false); return; }
            var again = rows.Where(r => r.State == EndState.Confirming && r.Restarting).OfType<ProgramRow>().ToList();
            foreach (var r in again) { rows.Remove(r); RestartNow(r); }
            if (rows.Count > 0) EndNow(rows);
        }

        private void Ask(List<LiveRow> rows, bool restart)
        {
            var asked = DateTime.UtcNow;
            foreach (var r in rows) { r.Restarting = restart; r.AskedAt = asked; r.State = EndState.Confirming; WaitUntilSeen(r); }
            // Show why it asks.
            if (rows.Count == 1 && !List.SelectedItems.Contains(rows[0])) { List.SelectedItems.Clear(); List.SelectedItem = rows[0]; }
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            t.Tick += (a, b) => { t.Stop(); foreach (var r in rows) if (r.State == EndState.Confirming && r.AskedAt == asked) r.State = EndState.None; UpdateDetails(); };
            t.Start();
            UpdateDetails();
        }

        private bool CancelQuestions()
        {
            var open = _shown.OfType<LiveRow>().Where(r => r.State == EndState.Confirming).ToList();
            foreach (var r in open) r.State = EndState.None;
            if (open.Count > 0) UpdateDetails();
            return open.Count > 0;
        }

        /// <summary>A press only counts as an answer once the button has shown what it now means. On a busy PC the second half of a
        /// double-click can be handled a full second late, so the clock starts when everything clicked before that is behind us.</summary>
        private void WaitUntilSeen(LiveRow r)
        {
            var pressed = r.PressedAt = DateTime.UtcNow; r.SeenAt = DateTime.MaxValue;
            Dispatcher.BeginInvoke(new Action(() => { if (r.PressedAt == pressed) r.SeenAt = DateTime.UtcNow; }), DispatcherPriority.Background);   // runs right after input that was already waiting
        }
        private static bool IsNewPress(LiveRow r)
        {
            var now = DateTime.UtcNow;
            return (r.SeenAt != DateTime.MaxValue && (now - r.SeenAt).TotalMilliseconds > Forms.SystemInformation.DoubleClickTime + 150) || (now - r.PressedAt).TotalSeconds > 5;
        }

        private static bool Risky(LiveRow r)
        {
            var p = r as ProgramRow;
            if (p != null && !p.Unsaved)   // typed something a moment ago?
            {
                var w = Sampler.WindowsNow(p.Program.Procs).Find(x => Grouper.LooksUnsaved(x.Title));
                if (w != null) p.Program.UnsavedTitle = w.Title;
            }
            return p != null ? p.NeedsConfirm : r.Safety == Safety.Confirm;
        }

        private static List<Proc> ProcsOf(LiveRow r)
        {
            var p = r as ProgramRow;
            if (r.Scope != null) return r.Scope;
            return p != null ? p.Program.Procs.ToList() : new List<Proc> { ((ProcRow)r).Proc };
        }

        private async void EndNow(List<LiveRow> rows) { await EndRows(rows); }

        private async Task EndRows(List<LiveRow> rows)
        {
            bool quiet = rows.TrueForAll(r => r is ProgramRow && _leaving.ContainsKey(((ProgramRow)r).Key));   // closed for the Optimize page, which says itself what happened
            long before = rows.Sum(r => ProcsOf(r).Sum(p => p.PrivateBytes));
            int count = 0; var mark = _relief.Now(); bool strained = _load.Strained;
            var denied = new List<LiveRow>(); var stuck = new List<LiveRow>(); var kept = new List<LiveRow>(); var done = new List<LiveRow>();
            // Programs with windows are asked to leave first, so they can save their settings and files.
            // Hung ones, and ones the person has already confirmed, are not.
            var polite = rows.OfType<ProgramRow>().Where(r => r.State == EndState.None && r.Program.Section != Section.Windows && r.Safety == Safety.Free && !r.Program.Frozen && CanAnswer(r)).ToList();
            foreach (var r in rows) { r.State = polite.Contains(r) ? EndState.Closing : EndState.Ending; WaitUntilSeen(r); }
            UpdateDetails();
            var leaving = polite.Select(r => new { Row = r, Task = LeavePolitely(r, false) }).ToList();
            foreach (var l in leaving)
                if (!await l.Task) { rows.Remove(l.Row); if (rows.Count == 0) return; }
                else l.Row.State = EndState.Ending;
            var started = DateTime.Now;
            var jobs = rows.Select(r => { var procs = ProcsOf(r); r.EndedScope = r.Scope; r.Scope = null; return new { Row = r, Task = Task.Run(() => Killer.End(procs, r is ProgramRow)) }; }).ToList();
            foreach (var j in jobs)
            {
                EndResult res;
                try { res = await j.Task; } catch (Exception ex) { Log.Write(ex); j.Row.State = EndState.None; if (quiet) StaysOpen((ProgramRow)j.Row, "Still open"); continue; }
                count += res.Ended;
                j.Row.EndedAt = started; j.Row.EndDone = DateTime.Now;   // anything started in between is a comeback, not a leftover
                if (res.AllGone) { j.Row.State = EndState.Ended; done.Add(j.Row); _lastEnd = DateTime.Now; if (quiet && _leaving.ContainsKey(((ProgramRow)j.Row).Key)) MadeRoom((ProgramRow)j.Row); else Remember(j.Row as ProgramRow); }
                else if (quiet) { j.Row.State = EndState.None; StaysOpen((ProgramRow)j.Row, "Windows didn\u2019t let TMN close all of it"); }
                else if (res.Denied.Count > 0 && !Elevated.IsAdmin) { j.Row.State = EndState.NeedsAdmin; denied.Add(j.Row); }
                else { j.Row.State = EndState.None; (res.Stuck.Count > 0 ? stuck : kept).Add(j.Row); }
            }
            foreach (var shell in done.OfType<ProgramRow>().Where(r => r.Program.IsShell)) RestartShell();

            if (quiet) { }
            else if (denied.Count > 0)
                ShowToast("Only an admin may end " + Names(denied) + ", so Windows has to ask you first.", "End as admin", () => EndAsAdmin(denied));
            else if (stuck.Count > 0)
                ShowToast(Names(stuck) + " can\u2019t be ended right now. Windows or a driver is holding on to it. Restarting the PC clears it.", null, null);
            else if (kept.Count > 0)
                ShowToast("Windows needs a part of " + Names(kept) + ", so that part was left running.", null, null);
            else if (done.Count > 0)
            {
                var again = done.OfType<ProgramRow>().Where(r => !r.Program.IsShell && !Grouper.IsOthers(r.Program.Main) && r.Separate == 1 && r.Section != Section.Windows).ToList();
                bool shell = done.OfType<ProgramRow>().Any(r => r.Program.IsShell);
                _relief.Began((shell ? "restarting " : "ending ") + Names(done), mark, strained, DateTime.UtcNow);
                string text = shell && done.Count == 1 ? "Windows Explorer is restarting. The taskbar comes back in a moment."
                    : "Ended " + Names(done) + ". " + (count > 1 ? Fmt.Count(count, "process", "processes") + " closed, " : "") + Fmt.Bytes(before) + " freed.";
                if (again.Count > 0 && !shell) ShowToast(text, "Open again", () => { foreach (var r in again) { var x = _recent.FirstOrDefault(y => y.Row == r); if (x != null) ReopenRecent(x); else Relaunch(r); } });
                else ShowToast(text, null, null);
            }
            Refresh(); UpdateDetails();
            _wake.Set();
        }

        /// <summary>Has a window to ask, and isn't hanging. Looks again, because the list can be a second old, and Windows calls every
        /// window that opened a moment ago "not responding". Only what hung then and still hangs now isn't worth asking.</summary>
        private static bool CanAnswer(ProgramRow r)
        {
            var now = Sampler.WindowsNow(r.Program.Procs);
            return now.Count > 0 && !(r.Hung && now.TrueForAll(w => w.Hung));
        }

        /// <summary>Asks a program to close and gives it two seconds.</summary>
        /// <returns>true if it may be ended now. false if it is still open and working, most likely because it is asking
        /// its user something; then Linger looks after it.</returns>
        private async Task<bool> LeavePolitely(ProgramRow r, bool restart)
        {
            var pids = new HashSet<int>(r.Program.Procs.Select(p => p.Pid));
            var procs = ProcsOf(r);
            var before = Dialogs.WindowsOf(pids);
            var writes = await Task.Run(() => new WriteWatch(procs));
            var targets = Sampler.WindowsNow(procs);
            r.Note = "Closing";
            await Task.Run(() => Killer.CloseNormally(targets));
            var until = DateTime.UtcNow.AddSeconds(2);
            bool dialog = false;
            while (DateTime.UtcNow < until && r.State == EndState.Closing && !dialog)
            {
                await Task.Delay(100);
                if (!await Task.Run(() => procs.Exists(Killer.IsRunning))) { r.Scope = procs; return true; }
                await Task.Run(() => writes.Busy());
                var asking = await Task.Run(() => Dialogs.WindowsOf(pids).FirstOrDefault(w => !before.Contains(w)));
                if (asking == IntPtr.Zero) continue;
                await Task.Delay(250);   // splash and "saving" windows come and go; a question stays
                dialog = Native.IsWindow(asking) && Native.IsWindowVisible(asking);
            }
            if (r.State != EndState.Closing) return true;
            // Many programs ask inside their own window, where nobody can see it from outside. But a window that is still
            // there and still answering after being told to close has a reason, and guessing wrong would cost someone their work.
            if (!dialog && !StillOpen(targets))
            {
                // Its windows are gone but it is still writing: a program that saves on its way out. Let it finish.
                var enough = DateTime.UtcNow.AddSeconds(60);
                while (DateTime.UtcNow < enough && r.State == EndState.Closing && await Task.Run(() => writes.Busy() && procs.Exists(Killer.IsRunning))) await Task.Delay(250);
                if (r.State == EndState.Closing) r.Scope = procs;   // not an instance opened in the meantime
                return true;
            }
            Linger(r, procs, targets, before, restart, dialog, writes);
            return false;
        }

        private static bool StillOpen(List<WindowInfo> windows)
        {
            return windows.Exists(w => Native.IsWindow(w.Handle) && Native.IsWindowVisible(w.Handle) && !Native.IsHungAppWindow(w.Handle));
        }

        /// <summary>The button says "End now" while the program waits for its user. Whatever happens first decides.</summary>
        private async void Linger(ProgramRow r, List<Proc> procs, List<WindowInfo> targets, HashSet<IntPtr> before, bool restart, bool dialog, WriteWatch writes)
        {
            var pids = new HashSet<int>(procs.Select(p => p.Pid));
            r.Note = "Waiting for you";
            bool quiet = _leaving.ContainsKey(r.Key);
            if (!quiet && List.SelectedItems.Count == 0) List.SelectedItem = r;   // puts "Show window" within reach
            if (!quiet) ShowToast(r.Name + (dialog ? " is asking you something, probably about unsaved work." : " is still open. It may be asking you to save something."), "Show window", () => ShowWindowOf(r));
            UpdateDetails();
            var until = DateTime.UtcNow.AddSeconds(45);
            DateTime? leaving = null, answered = null, left = null;
            while (true)
            {
                await Task.Delay(200);
                if (!await Task.Run(() => procs.Exists(Killer.IsRunning))) break;      // gone by itself
                if (r.State == EndState.Ending) break;                                 // "End now" was pressed
                if (r.State != EndState.Closing) return;                               // something else took over this row
                var now = DateTime.UtcNow;
                if (!targets.Exists(w => Native.IsWindow(w.Handle) && Native.IsWindowVisible(w.Handle)))
                {
                    // Answered and on its way out. This is when it writes the file, so it gets time to finish.
                    if (left == null) left = now;
                    bool asks = await Task.Run(() => Dialogs.WindowsOf(pids).Any(w => !before.Contains(w)));   // a second question, or a progress window
                    if (r.State != EndState.Closing) continue;
                    bool busy = await Task.Run(() => writes.Busy()) && now < left.Value.AddSeconds(60);
                    if (r.State != EndState.Closing) continue;
                    r.Note = asks ? "Waiting for you" : "Closing";
                    if (asks && now > until) { r.State = EndState.None; r.Note = ""; StaysOpen(r, "Still open"); UpdateDetails(); return; }
                    if (leaving == null || asks || busy) leaving = now.AddSeconds(10);
                    if (now > leaving) break;
                    continue;
                }
                leaving = left = null;
                if (dialog && !await Task.Run(() => Dialogs.WindowsOf(pids).Any(w => !before.Contains(w))))
                {
                    // The question is gone but the window isn't: still saving, or the person pressed Cancel. Time tells.
                    if (answered == null) answered = now.AddSeconds(5);
                }
                else answered = null;
                if ((answered == null || now < answered) && now < until) continue;
                if (r.State != EndState.Closing) continue;
                r.State = EndState.None; r.Note = ""; StaysOpen(r, "You kept it open"); UpdateDetails();                 // they chose to keep it open
                return;
            }
            // "End now" means the whole row as it is. Otherwise only what was asked to close: someone may have opened another
            // window of the same program while this one was waiting.
            r.Scope = r.State == EndState.Ending ? null : procs;
            r.State = EndState.Confirming; r.Restarting = false;
            if (restart) RestartNow(r); else EndNow(new List<LiveRow> { r });
        }

        private async void EndAsAdmin(List<LiveRow> rows)
        {
            HideToast();
            var procs = rows.SelectMany(ProcsOf).ToList();
            foreach (var r in rows) r.State = EndState.Ending;
            int code = await Task.Run(() => Elevated.Run("--end " + Killer.Encode(procs)));
            foreach (var r in rows) { r.EndedAt = r.EndDone = DateTime.Now; r.State = code == Elevated.Ok ? EndState.Ended : EndState.None; }
            if (code == Elevated.Ok) ShowToast("Ended " + Names(rows) + ".", null, null);
            else if (code == Elevated.Cancelled) ShowToast("Nothing was ended.", null, null);
            else if (code == Elevated.Partly) ShowToast("Not all of " + Names(rows) + " could be ended, even with admin rights. Security software protects itself like that.", null, null);
            else ShowToast("The admin part of TMN didn\u2019t work, so " + Names(rows) + " may still be running.", null, null);
            Refresh(); UpdateDetails();
        }

        private static string Names(IList<LiveRow> rows)
        {
            Func<LiveRow, string> n = r => { var c = r as ProcRow; return c == null ? r.Name : c.Name + " (" + c.Owner.Name + ")"; };
            if (rows.Count == 1) return n(rows[0]);
            if (rows.Count == 2) return n(rows[0]) + " and " + n(rows[1]);
            return rows.Count + " programs";
        }

        private async void RestartShell()
        {
            await Task.Delay(2500);   // Windows normally brings it back itself
            int mine = Process.GetCurrentProcess().SessionId;
            if (!Process.GetProcessesByName("explorer").Any(p => p.SessionId == mine))
            {
                // From an admin copy the desktop could end up with admin rights too, so there the person decides.
                Action start = () => { try { Shell.Explorer(""); } catch (System.ComponentModel.Win32Exception ex) { Log.Write(ex); } };
                if (Elevated.IsAdmin) ShowToast("Windows hasn\u2019t brought Explorer back.", "Start Explorer", start); else start();
            }
        }

        // The last few things that were ended, so one wrong press is never a problem.
        private DateTime _lastEnd = DateTime.MinValue;
        private readonly System.Collections.ObjectModel.ObservableCollection<RecentEnd> _recent = new System.Collections.ObjectModel.ObservableCollection<RecentEnd>();
        private void Remember(ProgramRow r)
        {
            if (r == null || r.Program.IsShell || r.Separate > 1 || r.Section == Section.Windows || (r.Program.Path == null && r.Program.AppId == null)) return;
            var old = _recent.FirstOrDefault(x => x.Row.Key == r.Key); if (old != null) _recent.Remove(old);
            _recent.Insert(0, new RecentEnd { Row = r, Name = r.Name, Icon = r.Icon, When = "ended " + DateTime.Now.ToString("t") });
            while (_recent.Count > 5) _recent.RemoveAt(5);
            RecentTitle.Visibility = Visibility.Visible;
        }
        private void ReopenRecent(RecentEnd x)
        {
            _recent.Remove(x); if (_recent.Count == 0) RecentTitle.Visibility = Visibility.Collapsed;
            Relaunch(x.Row); ShowToast("Opening " + x.Name + " again.", null, null);
        }
        private void Recent_Click(object s, RoutedEventArgs e) { ReopenRecent((RecentEnd)((FrameworkElement)s).DataContext); }

        // A program that stops responding is the most common reason to open a task manager. Offer it.
        private readonly HashSet<string> _hungTold = new HashSet<string>();
        private readonly Dictionary<string, int> _hungFor = new Dictionary<string, int>();
        private void WatchHung()
        {
            foreach (var r in _rows.Values)
            {
                if (!r.Hung || r.State != EndState.None) { _hungFor.Remove(r.Key); if (!r.Hung) _hungTold.Remove(r.Key); continue; }
                int n; _hungFor.TryGetValue(r.Key, out n); _hungFor[r.Key] = ++n;
                if (n < 4 || Toast.Visibility == Visibility.Visible || !_hungTold.Add(r.Key)) continue;
                var row = r;
                ShowToast(r.Name + " is not responding.", "End it", () => { if (row.Hung) row.State = EndState.Confirming; var it = new List<LiveRow> { row }; if (row.Hung) EndNow(it); else RequestEnd(it); });   // it may have recovered meanwhile
            }
        }

        // Without Explorer there is no taskbar and no Start menu, so this may be the only window that can bring it back.
        private int _desktopGone; private DateTime _desktopTold = DateTime.MinValue;
        private void WatchDesktop()
        {
            if (!Shell.DesktopMissing()) { _desktopGone = 0; _desktopTold = DateTime.MinValue; return; }
            // Windows usually restarts it within a few seconds. After that, ask again every minute: there is no taskbar to come back from.
            if (++_desktopGone < 5 || (DateTime.UtcNow - _desktopTold).TotalSeconds < 60 || Toast.Visibility == Visibility.Visible) return;
            _desktopTold = DateTime.UtcNow;
            ShowToast("The Windows desktop and taskbar aren\u2019t running." + (Elevated.IsAdmin ? " TMN has admin rights, so they might get them too. Signing out and in again avoids that." : ""), "Start them", async () =>
            {
                await Task.Run(() => { try { Shell.Explorer(""); } catch (System.ComponentModel.Win32Exception ex) { Log.Write(ex); } });
            });
        }

        private Tuple<string, string> _typed; private string _typedFor;
        private void OfferToOpen(string q)
        {
            if (q == _typedFor) return;
            _typedFor = q; _typed = Shell.Resolve(q);
            OpenTyped.Visibility = _typed == null ? Visibility.Hidden : Visibility.Visible;   // hidden keeps its place, so nothing moves
            if (_typed == null) return;
            string args = _typed.Item2.Length > 40 ? _typed.Item2.Substring(0, 40) + "\u2026" : _typed.Item2;
            // A TextBlock, because a plain string would lose its underscores.
            OpenTyped.Content = new TextBlock { Text = "Open " + System.IO.Path.GetFileName(_typed.Item1) + (args.Length > 0 ? " " + args : "") + (Elevated.IsAdmin ? " with admin rights" : "") };
            System.Windows.Automation.AutomationProperties.SetName(OpenTyped, ((TextBlock)OpenTyped.Content).Text);
        }
        private void OpenTyped_Click(object s, RoutedEventArgs e) { OpenTypedNow(false); }
        private async void OpenTypedNow(bool admin)
        {
            var t = _typed;
            if (t == null || Empty.Visibility != Visibility.Visible) return;
            string q = Search.Text;
            string wrong = await Task.Run(() => Shell.Run(t.Item1, t.Item2, admin));   // Windows may ask something first, and the list goes on meanwhile
            if (wrong != null) ShowToast(wrong, null, null); else if (Search.Text == q) ClearSearch();
        }
        private void Run_Click(object s, RoutedEventArgs e)
        {
            Native.RunFileDlg(_source.Handle, IntPtr.Zero, null, null, null, 0);
            _wake.Set();
        }

        private void Relaunch(ProgramRow r)
        {
            r.Relaunched = true; _reveal = r.Key; _revealUntil = DateTime.UtcNow.AddSeconds(15);
            var m = r.Starter.Id;
            // It would open here, as the person using TMN, and not for the one it belonged to.
            if (Grouper.IsOthers(r.Starter) || !Shell.Launch(m.AppId, m.Path, Killer.ArgsOf(m.CommandLine, m.Path)))
                ShowToast("TMN couldn\u2019t open " + r.Name + " again. Start it the way you usually do.", null, null);
            _wake.Set();
        }

        // ------------------------------------------------------------------ other actions
        private ProgramRow Picked { get { return List.SelectedItems.Count == 1 ? List.SelectedItem as ProgramRow : null; } }

        private async void CloseNormally_Click(object s, RoutedEventArgs e)
        {
            var r = Picked; if (r == null || !r.Program.Procs.TrueForAll(Killer.MayTouch)) return;
            Killer.CloseNormally(r.Program.Windows.ToList());
            await Task.Delay(2500);
            if (r.State == EndState.None && _rows.ContainsKey(r.Key) && r.Program.Windows.Any())
                ShowToast(r.Name + " is still open. It may be asking you to save something.", "Show window", () => ShowWindowOf(r));
        }

        /// <summary>What belongs to someone else who is signed in would open again here, for the wrong person.</summary>
        private static bool CanRestart(ProgramRow r)
        {
            return r.Separate == 1 && (r.Program.Path != null || r.Program.AppId != null) && !Grouper.IsOthers(r.Program.Main);
        }

        private void Restart_Click(object s, RoutedEventArgs e)
        {
            var r = Picked; if (r == null || !CanRestart(r)) return;
            // The second half of a double-click must not answer the question, nor turn a polite goodbye into a forced one.
            if (r.State == EndState.Closing || r.State == EndState.Ending || (r.State == EndState.Confirming && !IsNewPress(r))) return;
            if (r.NeedsConfirm && r.State != EndState.Confirming) { Ask(new List<LiveRow> { r }, true); return; }
            RestartNow(r);
        }

        private async void RestartNow(ProgramRow r)
        {
            if (!r.Program.Procs.TrueForAll(Killer.MayTouch)) return;
            if (r.State == EndState.None && !r.Program.Frozen && CanAnswer(r))
            {
                r.State = EndState.Closing; WaitUntilSeen(r); UpdateDetails();
                if (!await LeavePolitely(r, true)) return;
            }
            var procs = ProcsOf(r); r.EndedScope = r.Scope; r.Scope = null; r.State = EndState.Ending; UpdateDetails();
            r.EndedAt = DateTime.Now;
            var res = await Task.Run(() => Killer.End(procs, true));
            r.EndDone = DateTime.Now;
            if (!res.AllGone) { r.State = res.Denied.Count > 0 ? EndState.NeedsAdmin : EndState.None; ShowToast(r.Name + " couldn\u2019t be ended, so it was not restarted.", null, null); return; }
            r.State = EndState.Ended;
            await Task.Delay(600);
            Relaunch(r);
            ShowToast("Restarting " + r.Name + ".", null, null);
        }

        private void Freeze_Click(object s, RoutedEventArgs e)
        {
            var r = Picked; if (r == null) return;
            bool freeze = !r.Program.Frozen;
            bool ok = Killer.SetFrozen(r.Program.Procs, freeze);
            HideToast();   // it may still say the opposite
            if (!ok) ShowToast("Windows didn\u2019t allow that for " + r.Name + ".", null, null);
            else if (r.Program.Asleep) ShowToast("If " + r.Name + " stays asleep, Windows paused it because it is out of sight. Open it and it wakes up.", null, null);
            else if (freeze) ShowToast(r.Name + " is frozen. Its windows won\u2019t react until you resume it.", "Resume", () => { Killer.SetFrozen(r.Program.Procs, false); _wake.Set(); });
            _wake.Set();
        }

        private static readonly Tuple<string, uint>[] Priorities = { Tuple.Create("High", Killer.High), Tuple.Create("Normal", Killer.Normal), Tuple.Create("Low", Killer.Low) };
        private void AddPriorities(ItemsControl menu, LiveRow r)
        {
            uint now = Killer.PriorityOf(MainOf(r));
            foreach (var o in Priorities)
            {
                uint cls = o.Item2;
                var i = new MenuItem { Header = o.Item1, IsCheckable = true, IsChecked = now == cls };
                i.Click += (a, b) => SetPriority(r, cls);
                menu.Items.Add(i);
            }
        }
        private static Proc MainOf(LiveRow r) { var p = r as ProgramRow; return p != null ? p.Program.Main : ((ProcRow)r).Proc; }
        private static string PriorityText(uint cls)
        {
            return cls == 0x100 ? "Realtime" : cls == Killer.High ? "High" : cls == 0x8000 ? "Above normal" : cls == Killer.Normal ? "Normal" : cls == 0x4000 ? "Below normal" : cls == Killer.Low ? "Low" : "Unknown";
        }
        private void Priority_Click(object s, RoutedEventArgs e)
        {
            var r = Picked; if (r == null) return;
            var m = new ContextMenu(); AddPriorities(m, r);   // new every time, so it can never belong to another program
            m.PlacementTarget = DPriority; m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; m.IsOpen = true;
        }

        private void SetPriority(LiveRow r, uint cls)
        {
            var p = r as ProgramRow;
            var procs = p != null ? p.Program.Procs.ToList() : new List<Proc> { ((ProcRow)r).Proc };
            string name = (p != null && p.Separate > 1 ? "Everything that runs on " : "") + Names(new[] { r });
            if (!Killer.SetPriority(procs, cls, MainOf(r)))
            {
                if (Elevated.IsAdmin) ShowToast("Windows didn\u2019t allow that for " + name + ".", null, null);
                else ShowToast(name + " runs with admin rights, at least partly. TMN needs them too to change that.", "Reopen as admin", () => Admin_Click(null, null));
            }
            else if (cls == Killer.Normal) ShowToast(name + " has its normal priority.", null, null);
            else ShowToast(cls == Killer.Low ? name + " now only gets the processor time other programs leave over." : name + " now goes before other programs. If the PC feels slow, set it back.", "Back to normal", () => SetPriority(r, Killer.Normal));
            UpdateDetails();
        }

        private void ShowWindow_Click(object s, RoutedEventArgs e) { if (Picked != null) ShowWindowOf(Picked); }
        private static void ShowWindowOf(ProgramRow r)
        {
            var w = r.Program.Windows.FirstOrDefault();
            if (w == null) return;
            if (Native.IsIconic(w.Handle)) Native.ShowWindow(w.Handle, 9);
            Native.SetForegroundWindow(w.Handle);
        }
        private void Folder_Click(object s, RoutedEventArgs e) { if (Picked != null && Picked.Program.Path != null) Shell.ShowInFolder(Picked.Program.Path); }
        private void Web_Click(object s, RoutedEventArgs e)
        {
            var r = Picked; if (r == null) return;
            Shell.Open("https://www.google.com/search?q=" + Uri.EscapeDataString(r.Program.Main.Name + " " + r.Name));
        }

        // ------------------------------------------------------------------ details panel
        private void List_SelectionChanged(object s, SelectionChangedEventArgs e)
        {
            // Section headings are not things you can select.
            foreach (var h in List.SelectedItems.OfType<SectionRow>().ToList()) List.SelectedItems.Remove(h);
            UpdateDetails();
        }

        private void UpdateDetails()
        {
            var sel = List.SelectedItems.OfType<LiveRow>().ToList();
            var one = sel.Count == 1 ? sel[0] as ProgramRow : null;
            PanelNone.Visibility = sel.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PanelOne.Visibility = one != null ? Visibility.Visible : Visibility.Collapsed;
            PanelMany.Visibility = sel.Count > 0 && one == null ? Visibility.Visible : Visibility.Collapsed;
            if (one != null) { FillOne(one); return; }
            if (sel.Count == 0) return;

            var proc = sel.Count == 1 ? sel[0] as ProcRow : null;
            bool asking = sel.Any(r => r.State == EndState.Confirming);
            ManyOptimize.Visibility = sel.TrueForAll(r => r is ProgramRow && MayNeed((ProgramRow)r)) ? Visibility.Visible : Visibility.Collapsed;
            if (proc != null)
            {
                ManyTitle.Text = proc.Name;
                ManyText.Text = "One process of " + proc.Owner.Name + ": " + proc.PidText + ". Uses " + proc.MemText + " and has run for " + Fmt.Span(DateTime.Now - proc.Proc.Started) + "."
                    + (proc.Why != null ? "\n\n" + proc.Why : "") + (proc.Proc.Id.CommandLine != null ? "\n\nStarted with:\n" + proc.Proc.Id.CommandLine : "");
                ManyEnd.Content = asking ? "End anyway?" : "End this process";
            }
            else
            {
                ManyTitle.Text = sel.Count + " selected";
                ManyText.Text = "Together they use " + Fmt.Bytes(sel.Sum(r => ProcsOf(r).Sum(p => p.PrivateBytes))) + " of memory." + (asking ? "\n\nSome have unsaved work or belong to Windows. End them anyway?" : "");
                ManyEnd.Content = asking ? "Yes, end all" : "End all " + sel.Count;
            }
            ManyEnd.IsEnabled = sel.Any(r => r.CanEnd);
        }

        private void FillOne(ProgramRow r)
        {
            var p = r.Program;
            DIcon.Source = r.Icon; DName.Text = r.Name;
            DPublisher.Text = p.Publisher.Length > 0 ? p.Publisher : "Publisher unknown";
            string what = Explain.For(p.Main);
            DExplain.Text = what ?? ""; DExplain.Visibility = what == null ? Visibility.Collapsed : Visibility.Visible;
            var by = _snap != null ? Plain.Starter(p, _snap) : null; DBy.Text = by != null ? by.Name : ""; DBy.Visibility = DByLabel.Visibility = by != null ? Visibility.Visible : Visibility.Collapsed;
            string cost = r.State == EndState.None && r.Safety == Safety.Free ? Plain.Cost(p) : null; DCost.Text = cost ?? ""; DCost.Visibility = cost == null ? Visibility.Collapsed : Visibility.Visible;
            string why = r.State == EndState.Confirming && r.Unsaved ? "A window says it has unsaved changes: " + p.UnsavedTitle : p.IsShell && what != null ? "TMN restarts it instead of ending it." : r.Why;
            DWhy.Text = why ?? ""; DWhy.Visibility = why == null ? Visibility.Collapsed : Visibility.Visible;

            DEnd.IsEnabled = r.CanEnd;
            DEnd.Visibility = r.ShowEnd ? Visibility.Visible : Visibility.Collapsed;
            DEnd.Content = p.IsSelf ? "Quit TMN" : r.State != EndState.None ? r.EndText : p.IsShell ? "Restart" : "End " + (p.Procs.Count > 1 ? "all " + p.Procs.Count + " processes" : "program");
            bool alive = r.State == EndState.None || r.State == EndState.Confirming || r.State == EndState.NeedsAdmin;
            if (r.State == EndState.Confirming && r.Restarting) alive = false;
            bool windowed = p.Windows.Any(), mine = p.Section != Section.Windows && !p.IsShell && !p.IsSelf;
            DActions.Visibility = mine && r.Safety != Safety.Locked ? Visibility.Visible : Visibility.Collapsed;
            DClose.IsEnabled = alive && windowed && !p.Frozen; DShow.IsEnabled = (alive || r.State == EndState.Closing) && windowed; DFreeze.IsEnabled = alive;
            DRestart.IsEnabled = alive && CanRestart(r);
            DFreeze.Content = p.Frozen ? "Resume" : "Freeze";
            if (DCpu.History != r.CpuHistory) { DCpu.History = r.CpuHistory; DMem.History = r.MemHistory; }
            DSince.Text = p.Main.CreateTime == 0 ? "Since Windows started" : Fmt.Span(DateTime.Now - p.Main.Started) + ", since " + p.Main.Started.ToString(p.Main.Started.Date == DateTime.Today ? "t" : "g");
            DProcs.Text = Fmt.Count(p.Procs.Count, "process", "processes") + ", " + Fmt.Count(p.Procs.Sum(x => x.Threads), "thread", "threads");
            ShowSlowed(r); ShowStarter(r);
            DPriority.Visibility = DPriorityLabel.Visibility = r.Slowed ? Visibility.Collapsed : DActions.Visibility;   // slowed down says it better
            string level = PriorityText(Killer.PriorityOf(p.Main)); DPriority.Content = level; DPriority.IsEnabled = alive;
            System.Windows.Automation.AutomationProperties.SetName(DPriority, "Priority: " + level);
            DPath.Text = p.Path ?? ""; DPath.Visibility = DPathLabel.Visibility = DFolder.Visibility = p.Path == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private static void Copy(string text) { try { Clipboard.SetText(text); } catch (System.Runtime.InteropServices.COMException) { } }

        private void List_ContextMenuOpening(object s, ContextMenuEventArgs e)
        {
            var m = List.ContextMenu; m.Items.Clear();
            var sel = List.SelectedItems.OfType<LiveRow>().ToList();
            if (sel.Count == 0) { e.Handled = true; return; }
            Action<string, string, bool, RoutedEventHandler> add = (h, key, on, go) => { var i = new MenuItem { Header = h, InputGestureText = key, IsEnabled = on }; i.Click += go; m.Items.Add(i); };
            var r = Picked;
            add(sel.Count > 1 ? "End all " + sel.Count : r != null && r.Program.IsShell ? "Restart" : "End", "Del", sel.Any(x => x.CanEnd), PanelEnd_Click);
            var one = sel.Count == 1 ? sel[0] as ProcRow : null;
            if (one != null)
            {
                if (one.Safety != Safety.Locked && one.Owner.Section != Section.Windows && !one.Owner.Program.IsShell && !one.Owner.Program.IsSelf && !one.Owner.Slowed)
                {
                    var level = new MenuItem { Header = "Priority", IsEnabled = one.State == EndState.None };
                    AddPriorities(level, one); m.Items.Add(level);
                }
                if (one.Proc.Id.CommandLine != null) add("Copy command line", "", true, (a, b) => Copy(one.Proc.Id.CommandLine));
                add("Copy process number", "", true, (a, b) => Copy(one.Proc.Pid.ToString()));
            }
            var some = sel.OfType<ProgramRow>().Where(MayNeed).ToList();
            if (some.Count > 0 && some.Count == sel.Count) add(some.Count > 1 ? "Optimize for these\u2026" : "Optimize for this\u2026", "", true, (a, b) => OptimizeThese(some));
            if (r == null) return;
            bool mine = r.Program.Section != Section.Windows && !r.Program.IsShell && !r.Program.IsSelf && r.Safety != Safety.Locked;
            if (mine)
            {
                bool alive = r.State == EndState.None || r.State == EndState.NeedsAdmin;
                add("Close normally", "", alive && r.Program.Windows.Any(), CloseNormally_Click);
                add("Restart", "", alive && CanRestart(r), Restart_Click);
                add(r.Slowed ? "Back to full speed" : "Slow down", "", r.CanSlow, (a, b) => ToggleSlow(r));
                add(r.Program.Frozen ? "Resume" : "Freeze", "", alive, Freeze_Click);
                add("Show window", "", r.Program.Windows.Any(), ShowWindow_Click);
                if (!r.Slowed) { var speed = new MenuItem { Header = "Priority", IsEnabled = alive }; AddPriorities(speed, r); m.Items.Add(speed); }
            }
            if (r.HasMany) add(r.Open ? "Hide processes" : "Show processes", "Enter", true, (a, b) => SetOpen(r, !r.Open));
            if (r.Program.Path != null)
            {
                add("Show in folder", "", true, Folder_Click);
                add("Copy location", "", true, (a, b) => Copy(r.Program.Path));
            }
            add("Search the web", "", true, Web_Click);
        }

        // ------------------------------------------------------------------ messages
        private Action _toastDo; private DispatcherTimer _toastTimer;
        private void ShowToast(string text, string action, Action go)
        {
            ToastText.Text = text; _toastDo = go; Voice.Say(ToastText);
            ToastAction.Content = action; ToastAction.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
            Toast.Visibility = Visibility.Visible;
            if (_toastTimer == null)
            {
                _toastTimer = new DispatcherTimer();
                _toastTimer.Tick += (s, e) => { if (Toast.IsMouseOver) return; HideToast(); };
            }
            _toastTimer.Stop(); _toastTimer.Interval = TimeSpan.FromSeconds(action == null ? 6 : 12); _toastTimer.Start();
        }
        private void HideToast() { Toast.Visibility = Visibility.Collapsed; if (_toastTimer != null) _toastTimer.Stop(); }
        private void ToastClose_Click(object s, RoutedEventArgs e) { HideToast(); }
        private void ToastAction_Click(object s, RoutedEventArgs e) { var go = _toastDo; HideToast(); if (go != null) go(); }

        // ------------------------------------------------------------------ settings
        private void Settings_Click(object s, RoutedEventArgs e)
        {
            SetTop.IsChecked = Settings.Top; SetTray.IsChecked = Settings.Tray; SetBoot.IsChecked = Settings.Boot; SetReplace.IsChecked = Elevated.ReplacesTaskManager;
            AdminButton.Visibility = Elevated.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
            SetAlarm.IsChecked = Settings.Alarm; SetUpdates.IsChecked = Settings.Updates; ShowUpdateState(RecentAnswer);
            MarkTheme();
            SettingsPopup.IsOpen = true;
        }

        private void MarkTheme()
        {
            foreach (var b in new[] { ThemeAuto, ThemeLight, ThemeDark })
            {
                bool on = (string)b.Tag == Settings.Theme;
                b.SetResourceReference(BackgroundProperty, on ? "Selected" : "Panel"); b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        private void Theme_Click(object s, RoutedEventArgs e) { Settings.Theme = (string)((Button)s).Tag; Themes.Apply(); MarkTheme(); Settings.Save(); }

        private async void Setting_Click(object s, RoutedEventArgs e)
        {
            bool on = ((CheckBox)s).IsChecked == true;
            if (s == SetTop) { Settings.Top = on; Topmost = on; }
            else if (s == SetAlarm) Settings.Alarm = on;
            else if (s == SetUpdates) Settings.Updates = on;
            else if (s == SetTray) { Settings.Tray = on; SetUpTray(); if (!on && Settings.Boot) { Settings.Boot = false; SetBoot.IsChecked = false; } }   // or the whole window would open at every sign-in
            else if (s == SetBoot)
            {
                Settings.Boot = on;
                if (on && !Settings.Tray) { Settings.Tray = true; SetTray.IsChecked = true; SetUpTray(); }   // starting with Windows means waiting quietly
            }
            else if (s == SetReplace)
            {
                SettingsPopup.IsOpen = false;
                int code = await Task.Run(() => Elevated.Run("--replace-taskmgr " + (on ? "on" : "off")));
                if (code == Elevated.Ok && !on) Settings.LeaveCopy(Elevated.InstalledPath);
                if (code == Elevated.Ok) ShowToast(on ? "Ctrl+Shift+Esc now opens TMN." : "Ctrl+Shift+Esc opens Windows Task Manager again.", null, null);
                else if (code == Elevated.Taken) ShowToast("Another program already replaces Windows Task Manager. Switch it off there first.", null, null);
                else ShowToast("Nothing was changed.", null, null);
            }
            Settings.Save();
        }

        private async void UpdateCopy()
        {
            int code = await Task.Run(() => Elevated.Run("--replace-taskmgr on"));
            ShowToast(code == Elevated.Ok ? "Ctrl+Shift+Esc now opens TMN " + Entry.Mine + "." : code == Elevated.Cancelled ? "Nothing was changed." : "The older copy couldn\u2019t be replaced.", null, null);
        }

        private void Admin_Click(object s, RoutedEventArgs e)
        {
            SettingsPopup.IsOpen = false;
            try { Process.Start(new ProcessStartInfo(Elevated.ExePath) { UseShellExecute = true, Verb = "runas" }); Quit(); }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }
}
