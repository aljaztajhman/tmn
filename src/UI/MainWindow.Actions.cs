using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
            // One process of a program with unsaved work may be the one that holds it.
            rows = rows.Select(r => { var p = r as ProcRow; return p != null && p.Owner.Unsaved && (p.Proc == p.Owner.Program.Main || p.Proc.Windows.Count > 0) ? p.Owner : r; }).Distinct().ToList();
            var self = rows.OfType<ProgramRow>().FirstOrDefault(r => r.Program.IsSelf);
            if (self != null && rows.Count == 1) { Quit(); return; }
            rows = rows.Where(r => r.CanEnd && r != self && ProcsOf(r).TrueForAll(Killer.MayTouch)).ToList();
            if (rows.Count == 0) return;

            var admin = rows.Where(r => r.State == EndState.NeedsAdmin).ToList();
            if (admin.Count > 0) { EndAsAdmin(admin); rows = rows.Except(admin).ToList(); if (rows.Count == 0) return; }

            // Pressing again while it closes politely means: now. The second half of a double-click doesn't.
            foreach (var r in rows.Where(r => r.State == EndState.Closing || r.State == EndState.Confirming && r.Unsaved).ToList())
            {
                if (!IsNewPress(r)) { }
                else if (r.State == EndState.Confirming) { r.State = EndState.None; UpdateDetails(); }   // it said "Leave it open"
                else if (r.Asking) ShowWindowOf((ProgramRow)r);
                else r.State = EndState.Ending;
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
            foreach (var r in rows.OfType<ProgramRow>()) r.Update(r.Program);   // the words beside the button say why it asks
            var stuck = rows.FirstOrDefault(r => r.Unsaved); if (stuck != null) HideToast();
            if (stuck != null && !PagePrograms.IsVisible) ShowToast(L.F("{0} has unsaved work, but it can\u2019t save now. It may still recover.", stuck.Name), L.T("End without saving"), () => Force(new List<LiveRow> { stuck }));
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(stuck != null ? 20 : 6) };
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
            // Unsaved work that can't be asked about any more is never thrown away by End itself. That takes "End without saving".
            var lost = rows.Where(r => r.State == EndState.None && r.Unsaved && !polite.Contains(r)).ToList();
            if (lost.Count > 0)
            {
                foreach (var r in lost) rows.Remove(r);
                if (quiet) foreach (var r in lost.OfType<ProgramRow>()) StaysOpen(r, L.T("Still open")); else Ask(lost, false);
                if (rows.Count == 0) return;
            }
            bool frozen = rows.Exists(r => r is ProgramRow && ((ProgramRow)r).Hung);
            foreach (var r in rows) { r.State = polite.Contains(r) ? EndState.Closing : EndState.Ending; if (r.Unsaved) r.Asking = true; WaitUntilSeen(r); }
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
                try { res = await j.Task; } catch (Exception ex) { Log.Write(ex); j.Row.State = EndState.None; if (quiet) StaysOpen((ProgramRow)j.Row, L.T("Still open")); continue; }
                count += res.Ended;
                j.Row.EndedAt = started; j.Row.EndDone = DateTime.Now;   // anything started in between is a comeback, not a leftover
                if (res.AllGone) { j.Row.State = EndState.Ended; done.Add(j.Row); _lastEnd = DateTime.Now; if (quiet && _leaving.ContainsKey(((ProgramRow)j.Row).Key)) MadeRoom((ProgramRow)j.Row); else Remember(j.Row as ProgramRow); }
                else if (quiet) { j.Row.State = EndState.None; StaysOpen((ProgramRow)j.Row, L.T("Windows didn\u2019t let TMN close all of it")); }
                else if (res.Denied.Count > 0 && !Elevated.IsAdmin) { j.Row.State = EndState.NeedsAdmin; denied.Add(j.Row); }
                else { j.Row.State = EndState.None; (res.Stuck.Count > 0 ? stuck : kept).Add(j.Row); }
            }
            foreach (var shell in done.OfType<ProgramRow>().Where(r => r.Program.IsShell)) RestartShell();

            if (quiet) { }
            else if (denied.Count > 0)
                ShowToast(L.F("Only an admin may end {0}, so Windows has to ask you first.", Names(denied)), L.T("End as admin"), () => EndAsAdmin(denied));
            else if (stuck.Count > 0)
                ShowToast(L.F("{0} can\u2019t be ended right now. Windows or a driver is holding on to it. Restarting the PC clears it.", Names(stuck)), null, null);
            else if (kept.Count > 0)
                ShowToast(L.F("Windows needs a part of {0}, so that part was left running.", Names(kept)), null, null);
            else if (done.Count > 0)
            {
                var again = done.OfType<ProgramRow>().Where(r => !r.Program.IsShell && !Grouper.IsOthers(r.Program.Main) && r.Separate == 1 && r.Section != Section.Windows).ToList();
                bool shell = done.OfType<ProgramRow>().Any(r => r.Program.IsShell);
                _relief.Began(L.F(shell ? "restarting {0}" : "ending {0}", Names(done)), mark, strained, DateTime.UtcNow);
                string text = shell && done.Count == 1 ? L.T("Windows Explorer is restarting. The taskbar comes back in a moment.")
                    : count > 1 ? L.F("Ended {0}. {1} closed, {2} freed.", Names(done), L.N(count, "process", "processes"), Fmt.Bytes(before)) : L.F("Ended {0}. {1} freed.", Names(done), Fmt.Bytes(before));
                if (PagePrograms.IsVisible) ShowClosed(Names(done), text, shell ? new List<ProgramRow>() : again, strained, frozen, mark);
                else if (again.Count > 0 && !shell) ShowToast(text, L.T("Open again"), () => OpenAgain(again));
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
            r.Note = L.T("Closing");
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
            r.Note = L.T("Waiting for you"); r.Asking = true; if (r.Program != null) r.Update(r.Program);
            bool quiet = _leaving.ContainsKey(r.Key);
            if (!quiet && !PagePrograms.IsVisible) ShowToast(L.F(dialog ? "{0} is asking you something, probably about unsaved work." : "{0} is still open. It may be asking you to save something.", r.Name), L.T("Show window"), () => ShowWindowOf(r));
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
                    r.Note = asks ? L.T("Waiting for you") : L.T("Closing");
                    if (asks && now > until) { r.State = EndState.None; r.Note = ""; StaysOpen(r, L.T("Still open")); UpdateDetails(); return; }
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
                r.State = EndState.None; r.Note = ""; StaysOpen(r, L.T("You kept it open")); UpdateDetails();                 // they chose to keep it open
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
            if (code == Elevated.Ok) ShowToast(L.F("Ended {0}.", Names(rows)), null, null);
            else if (code == Elevated.Cancelled) ShowToast(L.T("Nothing was ended."), null, null);
            else if (code == Elevated.Partly) ShowToast(L.F("Not all of {0} could be ended, even with admin rights. Security software protects itself like that.", Names(rows)), null, null);
            else ShowToast(L.F("The admin part of TMN didn\u2019t work, so {0} may still be running.", Names(rows)), null, null);
            Refresh(); UpdateDetails();
        }

        private static string Names(IList<LiveRow> rows)
        {
            Func<LiveRow, string> n = r => { var c = r as ProcRow; return c == null ? r.Name : c.Name + " (" + c.Owner.Name + ")"; };
            if (rows.Count == 1) return n(rows[0]);
            if (rows.Count == 2) return L.F("{0} and {1}", n(rows[0]), n(rows[1]));
            return L.F("{0} programs", rows.Count);
        }

        private async void RestartShell()
        {
            await Task.Delay(2500);   // Windows normally brings it back itself
            int mine = Process.GetCurrentProcess().SessionId;
            if (!Process.GetProcessesByName("explorer").Any(p => p.SessionId == mine))
            {
                // From an admin copy the desktop could end up with admin rights too, so there the person decides.
                Action start = () => { try { Shell.Explorer(""); } catch (System.ComponentModel.Win32Exception ex) { Log.Write(ex); } };
                if (Elevated.IsAdmin) ShowToast(L.T("Windows hasn\u2019t brought Explorer back."), L.T("Start Explorer"), start); else start();
            }
        }

        // The last few things that were ended, so one wrong press is never a problem.
        private DateTime _lastEnd = DateTime.MinValue;
        private readonly System.Collections.ObjectModel.ObservableCollection<RecentEnd> _recent = new System.Collections.ObjectModel.ObservableCollection<RecentEnd>();
        private void Remember(ProgramRow r)
        {
            if (r == null || r.Program.IsShell || r.Separate > 1 || r.Section == Section.Windows || (r.Program.Path == null && r.Program.AppId == null)) return;
            var old = _recent.FirstOrDefault(x => x.Row.Key == r.Key); if (old != null) _recent.Remove(old);
            _recent.Insert(0, new RecentEnd { Row = r, Name = r.Name, Icon = r.Icon, When = L.F("ended {0}", DateTime.Now.ToString("t")) });
            while (_recent.Count > 5) _recent.RemoveAt(5);
            RecentButton.Visibility = Visibility.Visible;
        }
        private void ReopenRecent(RecentEnd x)
        {
            _recent.Remove(x); if (_recent.Count == 0) RecentButton.Visibility = Visibility.Collapsed; RecentPopup.IsOpen = false;
            Relaunch(x.Row); ShowToast(L.F("Opening {0} again.", x.Name), null, null);
        }
        private void OpenAgain(List<ProgramRow> again) { foreach (var r in again) { var x = _recent.FirstOrDefault(y => y.Row == r); if (x != null) ReopenRecent(x); else Relaunch(r); } }
        private void RecentShow_Click(object s, RoutedEventArgs e) { RecentPopup.IsOpen = true; }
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
                ShowToast(L.F("{0} is not responding.", r.Name), L.T("End it"), () => { if (row.Hung) row.State = EndState.Confirming; var it = new List<LiveRow> { row }; if (row.Hung) EndNow(it); else RequestEnd(it); });   // it may have recovered meanwhile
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
            ShowToast(L.T("The Windows desktop and taskbar aren\u2019t running.") + (Elevated.IsAdmin ? " " + L.T("TMN has admin rights, so they might get them too. Signing out and in again avoids that.") : ""), L.T("Start them"), async () =>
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
            OpenTyped.Content = new TextBlock { Text = L.F(Elevated.IsAdmin ? "Open {0} with admin rights" : "Open {0}", System.IO.Path.GetFileName(_typed.Item1) + (args.Length > 0 ? " " + args : "")) };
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
                ShowToast(L.F("TMN couldn\u2019t open {0} again. Start it the way you usually do.", r.Name), null, null);
            _wake.Set();
        }

        // ------------------------------------------------------------------ other actions
        /// <summary>The menu is about the selected row, the buttons in the details about the opened one.</summary>
        private ProgramRow About(object s) { return s is MenuItem ? Picked : _opened ?? Picked; }
        private ProgramRow Picked { get { return List.SelectedItems.Count == 1 ? List.SelectedItem as ProgramRow : null; } }

        private async void CloseNormally_Click(object s, RoutedEventArgs e)
        {
            var r = About(s); if (r == null || !r.Program.Procs.TrueForAll(Killer.MayTouch)) return;
            Killer.CloseNormally(r.Program.Windows.ToList());
            await Task.Delay(2500);
            if (r.State == EndState.None && _rows.ContainsKey(r.Key) && r.Program.Windows.Any())
                ShowToast(L.F("{0} is still open. It may be asking you to save something.", r.Name), L.T("Show window"), () => ShowWindowOf(r));
        }

        /// <summary>What belongs to someone else who is signed in would open again here, for the wrong person.</summary>
        private static bool CanRestart(ProgramRow r)
        {
            return r.Separate == 1 && (r.Program.Path != null || r.Program.AppId != null) && !Grouper.IsOthers(r.Program.Main);
        }

        private void Restart_Click(object s, RoutedEventArgs e)
        {
            var r = About(s); if (r == null || !CanRestart(r)) return;
            // The second half of a double-click must not answer the question, nor turn a polite goodbye into a forced one.
            if (r.State == EndState.Closing || r.State == EndState.Ending || (r.State == EndState.Confirming && !IsNewPress(r))) return;
            if (r.NeedsConfirm && r.State != EndState.Confirming) { Ask(new List<LiveRow> { r }, true); return; }
            RestartNow(r);
        }

        private async void RestartNow(ProgramRow r)
        {
            if (!r.Program.Procs.TrueForAll(Killer.MayTouch)) return;
            if (r.State == EndState.None && r.Unsaved && (r.Program.Frozen || !CanAnswer(r))) { Ask(new List<LiveRow> { r }, true); return; }
            if (r.State == EndState.None && !r.Program.Frozen && CanAnswer(r))
            {
                r.State = EndState.Closing; WaitUntilSeen(r); UpdateDetails();
                if (!await LeavePolitely(r, true)) return;
            }
            var procs = ProcsOf(r); r.EndedScope = r.Scope; r.Scope = null; r.State = EndState.Ending; UpdateDetails();
            r.EndedAt = DateTime.Now;
            var res = await Task.Run(() => Killer.End(procs, true));
            r.EndDone = DateTime.Now;
            if (!res.AllGone) { r.State = res.Denied.Count > 0 ? EndState.NeedsAdmin : EndState.None; ShowToast(L.F("{0} couldn\u2019t be ended, so it was not restarted.", r.Name), null, null); return; }
            r.State = EndState.Ended;
            await Task.Delay(600);
            Relaunch(r);
            ShowToast(L.F("Restarting {0}.", r.Name), null, null);
        }

        private void Freeze_Click(object s, RoutedEventArgs e)
        {
            var r = About(s); if (r == null) return;
            bool freeze = !r.Program.Frozen;
            bool ok = Killer.SetFrozen(r.Program.Procs, freeze);
            HideToast();   // it may still say the opposite
            if (!ok) ShowToast(L.F("Windows didn\u2019t allow that for {0}.", r.Name), null, null);
            else if (r.Program.Asleep) ShowToast(L.F("If {0} stays asleep, Windows paused it because it is out of sight. Open it and it wakes up.", r.Name), null, null);
            else if (freeze) ShowToast(L.F("{0} is frozen. Its windows won\u2019t react until you resume it.", r.Name), L.T("Resume"), () => { Killer.SetFrozen(r.Program.Procs, false); _wake.Set(); });
            _wake.Set();
        }

        private static readonly Tuple<string, uint>[] Priorities = { Tuple.Create(L.T("High"), Killer.High), Tuple.Create(L.T("Normal"), Killer.Normal), Tuple.Create(L.T("Low"), Killer.Low) };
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
            return cls == 0x100 ? L.T("Realtime") : cls == Killer.High ? L.T("High") : cls == 0x8000 ? L.T("Above normal") : cls == Killer.Normal ? L.T("Normal") : cls == 0x4000 ? L.T("Below normal") : cls == Killer.Low ? L.T("Low") : L.T("Unknown");
        }
        private void Priority_Click(object s, RoutedEventArgs e)
        {
            var r = About(s); if (r == null) return;
            var m = new ContextMenu(); AddPriorities(m, r);   // new every time, so it can never belong to another program
            m.PlacementTarget = DPriority; m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; m.IsOpen = true;
        }

        private void SetPriority(LiveRow r, uint cls)
        {
            var p = r as ProgramRow;
            var procs = p != null ? p.Program.Procs.ToList() : new List<Proc> { ((ProcRow)r).Proc };
            string name = Names(new[] { r }); if (p != null && p.Separate > 1) name = L.F("Everything that runs on {0}", name);
            if (!Killer.SetPriority(procs, cls, MainOf(r)))
            {
                if (Elevated.IsAdmin) ShowToast(L.F("Windows didn\u2019t allow that for {0}.", name), null, null);
                else ShowToast(L.F("{0} runs with admin rights, at least partly. TMN needs them too to change that.", name), L.T("Reopen as admin"), () => Admin_Click(null, null));
            }
            else if (cls == Killer.Normal) ShowToast(L.F("{0} has its normal priority.", name), null, null);
            else ShowToast(cls == Killer.Low ? L.F("{0} now only gets the processor time other programs leave over.", name) : L.F("{0} now goes before other programs. If the PC feels slow, set it back.", name), L.T("Back to normal"), () => SetPriority(r, Killer.Normal));
            UpdateDetails();
        }

        private void ShowWindow_Click(object s, RoutedEventArgs e) { if (About(s) != null) ShowWindowOf(About(s)); }
        private static void ShowWindowOf(ProgramRow r)
        {
            var w = r.Program.Windows.FirstOrDefault();
            if (w == null) return;
            if (Native.IsIconic(w.Handle)) Native.ShowWindow(w.Handle, 9);
            Native.SetForegroundWindow(w.Handle);
        }
        private void Folder_Click(object s, RoutedEventArgs e) { var r = About(s); if (r != null && r.Program.Path != null) Shell.ShowInFolder(r.Program.Path); }
        private void Web_Click(object s, RoutedEventArgs e)
        {
            var r = About(s); if (r == null) return;
            Shell.Open("https://www.google.com/search?q=" + Uri.EscapeDataString(r.Program.Main.Name + " " + r.Name));
        }

        // ------------------------------------------------------------------ details panel
        private void List_SelectionChanged(object s, SelectionChangedEventArgs e)
        {
            // Section headings are not things you can select.
            foreach (var h in List.SelectedItems.OfType<Row>().Where(r => r.Quiet).ToList()) List.SelectedItems.Remove(h);
            // A click opens what was clicked. Walking through the list with the keys, a right click and choosing several do not.
            var one = List.SelectedItems.Count == 1 ? List.SelectedItem as ProgramRow : null;
            if (one != null && e.AddedItems.Contains(one) && Mouse.RightButton != System.Windows.Input.MouseButtonState.Pressed && (DateTime.UtcNow - _walked).TotalMilliseconds > 300 && Keyboard.Modifiers == ModifierKeys.None) { Open(one); return; }
            UpdateDetails();
        }

        private void UpdateDetails()
        {
            var sel = List.SelectedItems.OfType<LiveRow>().ToList();
            var one = sel.Count == 1 ? sel[0] as ProgramRow : null;
            LoadPanel.Visibility = sel.Count == 0 || one != null ? Visibility.Visible : Visibility.Collapsed;
            PanelMany.Visibility = sel.Count > 0 && one == null ? Visibility.Visible : Visibility.Collapsed;
            if (_opened != null) FillOne(_opened);
            FollowQuestions(); if (one != null) return;
            if (sel.Count == 0) return;

            var proc = sel.Count == 1 ? sel[0] as ProcRow : null;
            bool asking = sel.Any(r => r.State == EndState.Confirming);
            ManyOptimize.Visibility = sel.TrueForAll(r => r is ProgramRow && MayNeed((ProgramRow)r)) ? Visibility.Visible : Visibility.Collapsed;
            if (proc != null)
            {
                ManyTitle.Text = proc.Name;
                ManyText.Text = L.F("One process of {0}: {1}. Uses {2} and has run for {3}.", proc.Owner.Name, proc.PidText, proc.MemText, Fmt.Span(DateTime.Now - proc.Proc.Started)) + (proc.Why != null ? " " + proc.Why : "") + (proc.Proc.Id.CommandLine != null ? "\n" + L.T("Started with:") + " " + proc.Proc.Id.CommandLine : "");
                ManyEnd.Content = asking ? L.T("End anyway?") : L.T("End this process");
            }
            else
            {
                ManyTitle.Text = L.F("{0} programs chosen", sel.Count); bool unsaved = sel.OfType<ProgramRow>().Any(r => r.Unsaved); Show(ManyForce, unsaved);
            ManyEnd.Content = unsaved ? L.F("Close all {0} normally", sel.Count) : L.F("End all {0}", sel.Count);
                ManyText.Text = L.F("Together they use {0} of memory.", Fmt.Bytes(sel.Sum(r => ProcsOf(r).Sum(p => p.PrivateBytes)))) + (asking ? " " + L.T("Some have unsaved work or belong to Windows. End them anyway?") : "");
                ManyEnd.Content = asking ? L.T("Yes, end all") : L.F("End all {0}", sel.Count);
            }
            ManyEnd.IsEnabled = sel.Any(r => r.CanEnd);
        }

        private void FillOne(ProgramRow r)
        {
            var p = r.Program;
            DPublisher.Text = p.Publisher.Length > 0 ? p.Publisher : L.T("Publisher unknown");
            string what = Explain.For(p.Main);
            DExplain.Text = what ?? ""; DExplain.Visibility = what == null ? Visibility.Collapsed : Visibility.Visible;
            var by = _snap != null ? Plain.Starter(p, _snap) : null; DBy.Text = by != null ? by.Name : ""; DBy.Visibility = DByLabel.Visibility = by != null ? Visibility.Visible : Visibility.Collapsed;
            string cost = r.State == EndState.None && r.Safety == Safety.Free ? Plain.Cost(p) : null; DCost.Text = cost ?? ""; DCost.Visibility = cost == null ? Visibility.Collapsed : Visibility.Visible;
            string why = r.State == EndState.Confirming && r.Unsaved ? L.F("A window says it has unsaved changes: {0}", p.UnsavedTitle) : p.IsShell && what != null ? L.T("TMN restarts it instead of ending it.") : r.Why;
            DWhy.Text = why ?? ""; DWhy.Visibility = why == null ? Visibility.Collapsed : Visibility.Visible;

            bool alive = r.State == EndState.None || r.State == EndState.Confirming || r.State == EndState.NeedsAdmin;
            if (r.State == EndState.Confirming && r.Restarting) alive = false;
            bool windowed = p.Windows.Any(), mine = p.Section != Section.Windows && !p.IsShell && !p.IsSelf;
            if (!windowed && DShow.Visibility == Visibility.Visible) DShow.Visibility = DClose.Visibility = Visibility.Collapsed; else if (windowed) DShow.Visibility = DClose.Visibility = Visibility.Visible;
            DActions.Visibility = mine && r.Safety != Safety.Locked ? Visibility.Visible : Visibility.Collapsed;
            DClose.IsEnabled = alive && windowed && !p.Frozen; DShow.IsEnabled = (alive || r.State == EndState.Closing) && windowed; DFreeze.IsEnabled = alive;
            DRestart.IsEnabled = alive && CanRestart(r);
            DFreeze.Content = p.Frozen ? L.T("Resume") : L.T("Freeze");
            if (DCpu.History != r.CpuHistory) { DCpu.History = r.CpuHistory; DMem.History = r.MemHistory; }
            DSince.Text = p.Main.CreateTime == 0 ? L.T("Since Windows started") : L.F("{0}, since {1}", Fmt.Span(DateTime.Now - p.Main.Started), p.Main.Started.ToString(p.Main.Started.Date == DateTime.Today ? "t" : "g"));
            DProcs.Text = L.N(p.Procs.Count, "process", "processes") + ", " + L.N(p.Procs.Sum(x => x.Threads), "thread", "threads");
            ShowSlowed(r); ShowStarter(r);
            DPriority.Visibility = DPriorityLabel.Visibility = r.Slowed ? Visibility.Collapsed : DActions.Visibility;   // slowed down says it better
            string level = PriorityText(Killer.PriorityOf(p.Main)); DPriority.Content = level; DPriority.IsEnabled = alive;
            System.Windows.Automation.AutomationProperties.SetName(DPriority, L.F("Priority: {0}", level));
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
            add(sel.Count > 1 ? L.F("End all {0}", sel.Count) : r != null && r.Program.IsShell ? L.T("Restart") : L.T("End"), "Del", sel.Any(x => x.CanEnd), PanelEnd_Click);
            var one = sel.Count == 1 ? sel[0] as ProcRow : null;
            if (one != null)
            {
                if (one.Safety != Safety.Locked && one.Owner.Section != Section.Windows && !one.Owner.Program.IsShell && !one.Owner.Program.IsSelf && !one.Owner.Slowed)
                {
                    var level = new MenuItem { Header = L.T("Priority"), IsEnabled = one.State == EndState.None };
                    AddPriorities(level, one); m.Items.Add(level);
                }
                if (one.Proc.Id.CommandLine != null) add(L.T("Copy command line"), "", true, (a, b) => Copy(one.Proc.Id.CommandLine));
                add(L.T("Copy process number"), "", true, (a, b) => Copy(one.Proc.Pid.ToString()));
            }
            var some = sel.OfType<ProgramRow>().Where(MayNeed).ToList();
            if (some.Count > 0 && some.Count == sel.Count) add(some.Count > 1 ? L.T("Optimize for these\u2026") : L.T("Optimize for this\u2026"), "", true, (a, b) => OptimizeThese(some));
            if (r == null) return;
            bool mine = r.Program.Section != Section.Windows && !r.Program.IsShell && !r.Program.IsSelf && r.Safety != Safety.Locked;
            if (mine)
            {
                bool alive = r.State == EndState.None || r.State == EndState.NeedsAdmin;
                add(L.T("Close normally"), "", alive && r.Program.Windows.Any(), CloseNormally_Click);
                add(L.T("Restart"), "", alive && CanRestart(r), Restart_Click);
                add(r.Slowed ? L.T("Back to full speed") : L.T("Slow down"), "", r.CanSlow, (a, b) => ToggleSlow(r));
                add(r.Program.Frozen ? L.T("Resume") : L.T("Freeze"), "", alive, Freeze_Click);
                add(L.T("Show window"), "", r.Program.Windows.Any(), ShowWindow_Click);
                if (!r.Slowed) { var speed = new MenuItem { Header = L.T("Priority"), IsEnabled = alive }; AddPriorities(speed, r); m.Items.Add(speed); }
            }
            if (r.HasMany) add(r.Open ? L.T("Hide processes") : L.T("Show processes"), "Enter", true, (a, b) => SetOpen(r, !r.Open));
            if (r.Program.Path != null)
            {
                add(L.T("Show in folder"), "", true, Folder_Click);
                add(L.T("Copy location"), "", true, (a, b) => Copy(r.Program.Path));
            }
            add(L.T("Search the web"), "", true, Web_Click);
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
            MarkTheme(); ShowLanguage();
            SettingsPopup.IsOpen = true;
        }

        private void MarkTheme()
        {
            foreach (var b in new[] { ThemeAuto, ThemeLight, ThemeDark })
            {
                bool on = (string)b.Tag == Settings.Theme;
                b.SetResourceReference(BorderBrushProperty, on ? "Ink" : "Line"); b.BorderThickness = new Thickness(on ? 2 : 1); b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        private void Theme_Click(object s, RoutedEventArgs e) { Settings.Theme = (string)((Button)s).Tag; Themes.Apply(); MarkTheme(); Settings.Save(); }

        private void ShowLanguage() { LanguagePart.Visibility = L.All().Count > 1 ? Visibility.Visible : Visibility.Collapsed; LanguageButton.Content = L.All().Where(l => l.Key == Settings.Language).Select(l => l.Value).FirstOrDefault() ?? "English"; LanguageButton.IsEnabled = !_optimizing && !_updating; }
        private void Language_Click(object s, RoutedEventArgs e)
        {
            var m = new ContextMenu { PlacementTarget = LanguageButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var l in L.All())
            {
                string code = l.Key; var i = new MenuItem { Header = l.Value, IsChecked = code == L.Code };
                i.Click += (a, b) => { if (code != L.Code) Speak(code); }; m.Items.Add(i);
            }
            m.IsOpen = true;
        }
        /// <summary>Every text is read when its part of the window is made, so TMN opens again. That takes a second, and the new copy asks this one to leave.</summary>
        private void Speak(string code)
        {
            Settings.Language = code; Settings.Save(); ShowLanguage(); if (_optimizing || _updating) return;
            try { using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Elevated.ExePath, "--again") { UseShellExecute = false })) { } }
            catch (System.ComponentModel.Win32Exception ex) { Log.Write(ex); ShowToast(L.T("TMN speaks the new language the next time you open it."), null, null); }
        }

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
                if (code == Elevated.Ok) ShowToast(on ? L.T("Ctrl+Shift+Esc now opens TMN.") : L.T("Ctrl+Shift+Esc opens Windows Task Manager again."), null, null);
                else if (code == Elevated.Taken) ShowToast(L.T("Another program already replaces Windows Task Manager. Switch it off there first."), null, null);
                else ShowToast(L.T("Nothing was changed."), null, null);
            }
            Settings.Save();
        }

        private async void UpdateCopy()
        {
            int code = await Task.Run(() => Elevated.Run("--replace-taskmgr on"));
            ShowToast(code == Elevated.Ok ? L.F("Ctrl+Shift+Esc now opens TMN {0}.", Entry.Mine) : code == Elevated.Cancelled ? L.T("Nothing was changed.") : L.T("The older copy couldn\u2019t be replaced."), null, null);
        }

        private void Admin_Click(object s, RoutedEventArgs e)
        {
            SettingsPopup.IsOpen = false;
            try { Process.Start(new ProcessStartInfo(Elevated.ExePath) { UseShellExecute = true, Verb = "runas" }); Quit(); }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }
}
