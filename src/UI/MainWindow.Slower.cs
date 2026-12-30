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
        public string State { get { return _runs ? "Slowed down now" : "Not running now"; } }
        public string Action { get { return _runs ? "Full speed" : "Stop slowing"; } }
        public string Help { get { return Action + ": " + Name.Replace("_", "__"); } }
        public string AlwaysHelp { get { return "Every time it runs: " + Name.Replace("_", "__"); } }
    }

    /// <summary>Slowing programs down instead of ending them.</summary>
    public partial class MainWindow
    {
        private volatile Slower _slower = new Slower(null);   // knows nothing until the window really starts: the try-out before an update must touch no files
        private readonly ObservableCollection<HeldRow> _heldRows = new ObservableCollection<HeldRow>();

        /// <summary>What slowing down means on this PC.</summary>
        private static string Means { get { return (Slower.Most < 100 ? "at most " + Slower.Most + "% of the processor, and only " : "the processor only ") + "when other programs don\u2019t need it"; } }

        private void Slow_Click(object s, RoutedEventArgs e)
        {
            var c = ((FrameworkElement)s).DataContext; var w = c as WhoRow; var b = c as BurdenRow;
            var r = w != null ? w.Row : b != null ? b.Row : Picked;
            if (r != null) ToggleSlow(r);
        }

        private void ToggleSlow(ProgramRow r)
        {
            if (!r.CanSlow) return;
            if (r.Slowed) { FullSpeed(r.Key, r.Name); return; }
            _relief.Began("slowing down " + r.Name, _relief.Now(), _load.Strained, DateTime.UtcNow, true);
            bool all = _slower.Slow(r.Program); var held = _slower.Find(r.Key);
            r.Slowed = held != null; HideToast();
            string who = (r.Separate > 1 ? "Everything that runs on " : "") + r.Name;
            if (!all)
            {
                string what = held == null ? "Windows didn\u2019t let TMN slow down " + r.Name + "." : "Windows let TMN slow down only a part of " + r.Name + ".";
                if (Elevated.IsAdmin) ShowToast(what, null, null); else ShowToast(what + " The rest needs admin rights.", "Reopen as admin", () => Admin_Click(null, null));
            }
            else ShowToast(who + " now gets " + Means + ". It stays open and keeps its memory.", "Undo", () => FullSpeed(r.Key, r.Name));
            AfterSlow();
        }

        private void FullSpeed(string key, string name)
        {
            HideToast();
            if (_slower.Release(key)) ShowToast(name + " runs at full speed again.", null, null);
            else if (Elevated.IsAdmin) ShowToast("Windows didn\u2019t let TMN put " + name + " back to full speed. It is when you open it again.", null, null);
            else ShowToast("A part of " + name + " needs admin rights to get back to full speed.", "Reopen as admin", () => Admin_Click(null, null));
            ProgramRow r; if (_rows.TryGetValue(key, out r)) r.Slowed = _slower.Find(key) != null;
            AfterSlow();
        }

        private void AfterSlow() { UpdateHeld(); UpdateDetails(); _wake.Set(); }

        private void Always_Click(object s, RoutedEventArgs e)
        {
            var box = (CheckBox)s; var h = box.DataContext as HeldRow; string key = h != null ? h.Key : Picked != null ? Picked.Key : null;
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
            HeldText.Text = "They stay open, but get " + Means + "." + (all.Exists(h => h.Always) ? " TMN has to be running to slow them down when they start." : "");
        }

        private void ShowSlowed(ProgramRow r)
        {
            DSlow.Visibility = Slower.MaySlow(r.Program) ? Visibility.Visible : Visibility.Collapsed;
            DSlow.IsEnabled = r.CanSlow; DSlow.Content = r.Slowed ? "Back to full speed" : "Slow down";
            DSlow.ToolTip = r.Slowed ? "Gives it back what it had before." : "Gives it " + Means + ". It stays open.";
            var h = _slower.Find(r.Key); DSlowed.Visibility = h != null && r.Slowed ? Visibility.Visible : Visibility.Collapsed;
            if (h == null) return;
            DAlways.IsChecked = h.Always;
            DSlowedText.Text = "It gets " + Means + "." + (h.Refused ? " A part of it needs admin rights and still runs at full speed." : "") + (h.Always ? " TMN has to be running to slow it down when it starts." : "");
        }
    }
}
