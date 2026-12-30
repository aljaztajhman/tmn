using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Tmn
{
    /// <summary>Tells the person about a newer TMN and installs it when they say so. Never by itself.</summary>
    public partial class MainWindow
    {
        private Release _newer;
        private bool _looking; private volatile bool _updating;
        private bool _asked; private string _said = ""; private DateTime _saidAt;
        private DispatcherTimer _lookTimer;
        private static bool ByWinget { get { return Updates.ByWinget(Elevated.ExePath); } }

        private void StartUpdates(bool justUpdated)
        {
            if (justUpdated) ShowToast("TMN is now version " + Entry.Mine + ".", null, null);
            ShowUpdateState("");
            string exe = Elevated.ExePath;
            Task.Delay(8000).ContinueWith(t => { if (!_updating) Updates.Tidy(exe); });   // by then the older copy has closed. Never during an update: its files are the ones Tidy removes
            if (ByWinget) return;
            // A test copy only looks when the test gives it something to find.
            bool test = Environment.GetEnvironmentVariable("TMN_INSTANCE") != null;
            if (test && Environment.GetEnvironmentVariable("TMN_UPDATES") == null) return;
            _lookTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(test ? 2 : 30) };
            _lookTimer.Tick += (s, e) =>
            {
                _lookTimer.Interval = TimeSpan.FromHours(1);
                if (Settings.Updates && Math.Abs((DateTime.UtcNow - Settings.LastLook).TotalHours) >= 24) Look(false);
                else if (_newer != null) TellAboutUpdate(false);
            };
            _lookTimer.Start();
        }

        private async void Look(bool asked)
        {
            _asked |= asked;   // pressed while the daily look is under way: that look answers
            if (_looking || _updating) return;
            _looking = true; ShowUpdateState("Looking\u2026");
            string said = "";
            try
            {
                var r = await Task.Run(() => Updates.Latest());
                Settings.LastLook = DateTime.UtcNow; Settings.Save();
                _newer = r.Version > Entry.Mine ? r : null;
                if (_newer == null) said = "This is the newest version.";
            }
            catch (Exception e)
            {
                if (!Expected(e)) Log.Write(e);
                said = "Couldn\u2019t reach the download page.";
            }
            _looking = false; asked = _asked; _asked = false;
            _said = asked ? said : ""; _saidAt = DateTime.UtcNow;
            ShowUpdateState(_said);
            // The settings close by themselves when another window is used. Who asked still gets the answer.
            if (asked && !SettingsPopup.IsOpen) { if (_newer != null) TellAboutUpdate(true); else ShowToast(said, null, null); }
            if (_newer != null && !asked) TellAboutUpdate(false);
        }

        /// <summary>Opening the settings again right after asking must not wipe the answer.</summary>
        private string RecentAnswer { get { return _looking ? "Looking\u2026" : (DateTime.UtcNow - _saidAt).TotalSeconds < 60 ? _said : ""; } }

        private static bool Expected(Exception e) { return e is WebException || e is IOException || e is InvalidDataException || e is UnauthorizedAccessException; }

        /// <summary>Once per version, and never over something else TMN is saying. The dot on the settings button stays.</summary>
        private void TellAboutUpdate(bool again)
        {
            if (_newer == null || _updating || Toast.Visibility == Visibility.Visible || (!again && Settings.Told == _newer.Version.ToString(3))) return;
            Settings.Told = _newer.Version.ToString(3); Settings.Save();
            ShowToast("TMN " + _newer.Version.ToString(3) + " is out. " + _newer.Notes, "Update", InstallUpdate);
        }

        private void ShowUpdateState(string said)
        {
            VersionText.Text = "TMN " + Entry.Mine + (Elevated.IsAdmin ? ", running with admin rights" : "");
            UpdateButton.Content = _newer != null ? "Update to " + _newer.Version.ToString(3) : "Check for updates";
            UpdateButton.IsEnabled = !_looking && !_updating;
            if (ByWinget) { UpdateButton.Visibility = SetUpdates.Visibility = Visibility.Collapsed; said = "Installed with winget, which also updates it."; }
            UpdateSaid.Text = _newer != null && said.Length == 0 ? _newer.Notes : said;
            UpdateSaid.Visibility = UpdateSaid.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; Voice.Say(UpdateSaid);
            UpdateDot.Visibility = _newer != null ? Visibility.Visible : Visibility.Collapsed;
            System.Windows.Automation.AutomationProperties.SetName(SettingsButton, _newer != null ? "Settings, a new version is out" : "Settings");
        }

        private void Update_Click(object s, RoutedEventArgs e)
        {
            if (_newer == null) { Look(true); return; }
            SettingsPopup.IsOpen = false; InstallUpdate();
        }

        private static string DoesntOpen(string name) { return name + " doesn\u2019t open on this PC, so this version stays."; }

        private async void InstallUpdate()
        {
            var r = _newer; if (r == null || _updating) return;
            var busy = _rows.Values.FirstOrDefault(x => x.State == EndState.Closing || x.State == EndState.Ending);
            if (busy != null) { ShowToast("TMN is still closing " + busy.Name + ". Update when that is done.", "Update", InstallUpdate); return; }
            string exe = Elevated.ExePath, name = "TMN " + r.Version.ToString(3);
            bool shared = exe.Equals(Elevated.InstalledPath, StringComparison.OrdinalIgnoreCase), direct = Updates.CanWrite(Path.GetDirectoryName(exe));
            if (!direct && !shared)
            {
                ShowToast("TMN isn\u2019t allowed to change files in its own folder. Download " + name + " and open it instead.", "Open the page", () => Shell.Open(Updates.Home + "/latest"));
                return;
            }
            _updating = true; ShowUpdateState("Updating\u2026");
            string failed = null; bool swapped = false;
            try
            {
                // It may be days since it was told about, and there may be a better one by now.
                r = await Task.Run(() => Updates.Latest());
                if (r.Version <= Entry.Mine) { _newer = null; _updating = false; ShowUpdateState(""); ShowToast("That version was taken back. This is the newest one.", null, null); return; }
                _newer = r; name = "TMN " + r.Version.ToString(3);
                string fresh = exe + ".new";
                ShowToast("Getting " + name + "\u2026", null, null); _toastTimer.Stop();
                if (direct) await Task.Run(() => Updates.Download(r, fresh, null));
                bool opens = direct && await Task.Run(() => Updates.Opens(fresh));
                if (direct && !opens) { failed = DoesntOpen(name); await Task.Run(() => Updates.Drop(fresh)); }
                else if (direct) { await Task.Run(() => Updates.Swap(exe, fresh)); swapped = true; }
                else
                {
                    // This copy belongs to everyone on the PC, so Windows asks first. The helper does the rest where only admins can write.
                    int code = await Task.Run(() => Elevated.Run("--update"));
                    if (code != Elevated.Ok) failed = code == Elevated.Cancelled ? "Nothing was changed." : code == Elevated.NotOpening ? DoesntOpen(name) : "The update didn\u2019t finish. TMN keeps working as it is.";
                }
                if (failed == null)
                {
                    var start = new ProcessStartInfo(exe, "--updated") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
                    start.EnvironmentVariables.Remove("TMN_AS");
                    bool opened = await Task.Run(() =>
                    {
                        // It asks this copy to leave, so normally this wait never ends. If it does, the new one didn't work.
                        using (var p = Process.Start(start))
                        {
                            if (!p.WaitForExit(25000)) try { p.Kill(); p.WaitForExit(3000); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                            return false;
                        }
                    });
                    if (!opened && !_closed)
                    {
                        bool back = !direct && await Task.Run(() => Elevated.Run("--update-copy", Elevated.Aside(exe))) == Elevated.Ok;   // this copy, from where it was moved to
                        if (direct) { await Task.Run(() => Updates.Undo(exe)); swapped = false; }
                        failed = direct || back ? DoesntOpen(name) : name + " is in place but didn\u2019t open. Don\u2019t close this window before it does.";
                    }
                }
            }
            catch (Exception e)
            {
                if (!Expected(e)) Log.Write(e);
                string lost = null;
                if (swapped) try { Updates.Undo(exe); } catch (Exception x) { Log.Write(x); lost = "The update went wrong and couldn\u2019t be taken back. Download TMN again before you close this window."; }
                failed = lost ?? (e is InvalidDataException ? e.Message + " Nothing was changed." : e is WebException ? "The download didn\u2019t work. Nothing was changed." : "The new version couldn\u2019t be put in place: " + e.Message);
            }
            if (_closed) return;
            _updating = false; ShowUpdateState("");
            ShowToast(failed, "Try again", InstallUpdate);
        }
    }
}
