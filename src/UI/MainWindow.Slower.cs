using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Tmn
{
    /// <summary>One program that is slowed down, or will be when it runs.</summary>
    public sealed class HeldRow : Notifier
    {
        public string Key { get; set; }
        public string Name { get; set; }
        private ImageSource _icon; public ImageSource Icon { get { return _icon; } set { Set(ref _icon, value, "Icon"); } }
        private bool _always; public bool Always { get { return _always; } set { Set(ref _always, value, "Always"); } }
        private bool _runs; public bool Runs { get { return _runs; } set { if (Set(ref _runs, value, "Runs")) { Raise("State"); Raise("Action"); Raise("Help"); } } }
        public string State { get { return _runs ? L.T("Slowed down now") : L.T("Not running now"); } }
        public string Action { get { return _runs ? L.T("Full speed") : L.T("Stop slowing"); } }
        public string Help { get { return Action + ": " + Name.Replace("_", "__"); } }
        public string AlwaysHelp { get { return L.F("Every time it runs: {0}", Name.Replace("_", "__")); } }
    }

    /// <summary>Slowing programs down instead of ending them.</summary>
    public partial class MainWindow
    {
        private volatile Slower _slower = new Slower(null);   // knows nothing until the window really starts: the try-out before an update must touch no files
        private readonly ObservableCollection<HeldRow> _heldRows = new ObservableCollection<HeldRow>();

        /// <summary>What slowing down means on this PC.</summary>
        private static string Means { get { return Slower.Most < 100 ? L.F("at most {0}% of the processor, and only when other programs don\u2019t need it", Slower.Most) : L.T("the processor only when other programs don\u2019t need it"); } }

        private void Slow_Click(object s, RoutedEventArgs e)
        {
            var c = ((FrameworkElement)s).DataContext; var w = c as WhoRow;
            var r = w != null ? w.Row : c as ProgramRow ?? _opened ?? Picked;
            if (r != null) ToggleSlow(r);
        }

        private void ToggleSlow(ProgramRow r)
        {
            if (!r.CanSlow) return;
            if (r.Slowed) { FullSpeed(r.Key, r.Name); return; }
            _relief.Began(L.F("slowing down {0}", r.Name), _relief.Now(), _load.Strained, DateTime.UtcNow, true);
            bool all = _slower.Slow(r.Program); var held = _slower.Find(r.Key);
            r.Slowed = held != null; HideToast();
            string who = r.Separate > 1 ? L.F("Everything that runs on {0}", r.Name) : r.Name;
            if (!all)
            {
                string what = held == null ? L.F("Windows didn\u2019t let TMN slow down {0}.", r.Name) : L.F("Windows let TMN slow down only a part of {0}.", r.Name);
                if (Elevated.IsAdmin) ShowToast(what, null, null); else ShowToast(what + " " + L.T("The rest needs admin rights."), L.T("Reopen as admin"), () => Admin_Click(null, null));
            }
            else ShowToast(L.F("{0} now gets {1}. It stays open and keeps its memory.", who, Means), L.T("Undo"), () => FullSpeed(r.Key, r.Name));
            AfterSlow();
        }

        private void FullSpeed(string key, string name)
        {
            HideToast();
            if (_slower.Release(key)) ShowToast(L.F("{0} runs at full speed again.", name), null, null);
            else if (Elevated.IsAdmin) ShowToast(L.F("Windows didn\u2019t let TMN put {0} back to full speed. It is when you open it again.", name), null, null);
            else ShowToast(L.F("A part of {0} needs admin rights to get back to full speed.", name), L.T("Reopen as admin"), () => Admin_Click(null, null));
            ProgramRow r; if (_rows.TryGetValue(key, out r)) r.Slowed = _slower.Find(key) != null;
            AfterSlow();
        }

        private void AfterSlow() { UpdateHeld(); UpdateDetails(); _wake.Set(); }

        private void Always_Click(object s, RoutedEventArgs e)
        {
            var box = (CheckBox)s; var h = box.DataContext as HeldRow; string key = h != null ? h.Key : _opened != null ? _opened.Key : null;
            if (key != null) _slower.SetAlways(key, box.IsChecked == true);
            AfterSlow();
        }
        private void Held_Click(object s, RoutedEventArgs e) { var h = ((FrameworkElement)s).DataContext as HeldRow; if (h != null) FullSpeed(h.Key, h.Name); }

        private void UpdateHeld()
        {
            var all = _slower.All();
            for (int i = _heldRows.Count - 1; i >= 0; i--) if (!all.Exists(h => h.Key == _heldRows[i].Key)) _heldRows.RemoveAt(i);
            for (int i = 0; i < all.Count; i++)
            {
                var r = _heldRows.FirstOrDefault(x => x.Key == all[i].Key);
                if (r == null) { r = new HeldRow { Key = all[i].Key, Name = all[i].Name }; var row = r; _heldRows.Insert(Math.Min(i, _heldRows.Count), r); Shell.Icon(all[i].AppId, all[i].Path, x => row.Icon = x); }
                r.Always = all[i].Always; r.Runs = all[i].Running;
            }
            HeldPart.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            HeldText.Text = L.F("They stay open, but get {0}.", Means) + (all.Exists(h => h.Always) ? " " + L.T("TMN has to be running to slow them down when they start.") : "");
        }

        private void ShowSlowed(ProgramRow r)
        {
            DSlow.Visibility = Slower.MaySlow(r.Program) ? Visibility.Visible : Visibility.Collapsed;
            DSlow.IsEnabled = r.CanSlow; DSlow.Content = r.Slowed ? L.T("Back to full speed") : L.T("Slow down");
            DSlow.ToolTip = r.Slowed ? L.T("Gives it back what it had before.") : L.F("Gives it {0}. It stays open.", Means);
            var h = _slower.Find(r.Key); DSlowed.Visibility = h != null && r.Slowed ? Visibility.Visible : Visibility.Collapsed;
            if (h == null) return;
            DAlways.IsChecked = h.Always;
            DSlowedText.Text = L.F("It gets {0}.", Means) + (h.Refused ? " " + L.T("A part of it needs admin rights and still runs at full speed.") : "") + (h.Always ? " " + L.T("TMN has to be running to slow it down when it starts.") : "");
        }
    }
}
