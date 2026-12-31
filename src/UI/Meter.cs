using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Tmn
{
    /// <summary>The line under a program: how much of the PC it takes. Three flat rectangles, so a list full of them costs next to nothing to draw.</summary>
    public sealed class Meter : FrameworkElement
    {
        private static DependencyProperty Reg(string name, Type type, object first) { return DependencyProperty.Register(name, type, typeof(Meter), new FrameworkPropertyMetadata(first, FrameworkPropertyMetadataOptions.AffectsRender)); }
        public static readonly DependencyProperty ShareProperty = Reg("Share", typeof(double), 0.0), UsedProperty = Reg("Used", typeof(double), 0.0), WasProperty = Reg("Was", typeof(double), 0.0),
            HotProperty = Reg("Hot", typeof(bool), false), BareProperty = Reg("Bare", typeof(bool), false), RuleProperty = Reg("Rule", typeof(Visibility), Visibility.Collapsed), TrackProperty = Reg("Track", typeof(Brush), null), FillProperty = Reg("Fill", typeof(Brush), null), HeatProperty = Reg("Heat", typeof(Brush), null), EdgeProperty = Reg("Edge", typeof(Brush), null), LineProperty = Reg("Line", typeof(Brush), null);
        /// <summary>0 to 1: this program, everything together, and how much it was before something was closed.</summary>
        public double Share { get { return (double)GetValue(ShareProperty); } set { SetValue(ShareProperty, value); } }
        public double Used { get { return (double)GetValue(UsedProperty); } set { SetValue(UsedProperty, value); } }
        public double Was { get { return (double)GetValue(WasProperty); } set { SetValue(WasProperty, value); } }
        /// <summary>This is the cause, so it is yellow. Nothing else ever is.</summary>
        public bool Hot { get { return (bool)GetValue(HotProperty); } set { SetValue(HotProperty, value); } }
        /// <summary>In the list only what is used is drawn. With all numbers on, a thin rule leads the eye along the row.</summary>
        public bool Bare { get { return (bool)GetValue(BareProperty); } set { SetValue(BareProperty, value); } }
        public Visibility Rule { get { return (Visibility)GetValue(RuleProperty); } set { SetValue(RuleProperty, value); } }
        public Brush Track { get { return (Brush)GetValue(TrackProperty); } set { SetValue(TrackProperty, value); } }
        public Brush Fill { get { return (Brush)GetValue(FillProperty); } set { SetValue(FillProperty, value); } }
        public Brush Heat { get { return (Brush)GetValue(HeatProperty); } set { SetValue(HeatProperty, value); } }
        public Brush Line { get { return (Brush)GetValue(LineProperty); } set { SetValue(LineProperty, value); } }
        public Brush Edge { get { return (Brush)GetValue(EdgeProperty); } set { SetValue(EdgeProperty, value); } }
        public Meter()
        {
            IsHitTestVisible = false; SnapsToDevicePixels = true;
            SetResourceReference(TrackProperty, "Track"); SetResourceReference(FillProperty, "Fill"); SetResourceReference(HeatProperty, "Heat"); SetResourceReference(EdgeProperty, "HeatEdge"); SetResourceReference(LineProperty, "Line");
        }
        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight; if (w < 1 || h < 1) return;
            double tall = Hot || h > 6 ? h : Math.Min(4, h), top = h - tall;
            if (!Bare) dc.DrawRectangle(Track, null, new Rect(0, top, w, tall)); else if (Rule == Visibility.Visible) dc.DrawRectangle(Line, null, new Rect(0, h - 1, w, 1));
            double share = Math.Round(w * Math.Max(0, Math.Min(1, Share))), used = Math.Round(w * Math.Max(0, Math.Min(1, Used))), was = Math.Round(w * Math.Max(0, Math.Min(1, Was)));
            if (used > 0) dc.DrawRectangle(Fill, null, new Rect(0, top, used, tall));
            if (share > 0)
            {
                dc.DrawRectangle(Hot ? Heat : Fill, null, new Rect(0, top, share, tall));
                if (Hot && Edge != null && share > 2) dc.DrawRectangle(null, new Pen(Edge, 1), new Rect(.5, top + .5, share - 1, tall - 1));
            }
            if (was > 3) dc.DrawRectangle(null, new Pen(Fill, 1.5), new Rect(.75, top + .75, was - 1.5, tall - 1.5));
        }
    }

    /// <summary>Where the details of the opened program are. There is one set of them, and it moves to whichever row shows it.</summary>
    public sealed class Slot : Decorator
    {
        public static Slot Shelf; private static UIElement _it;
        public static void Keep(Slot shelf) { Shelf = shelf; _it = shelf.Child; }
        public Slot() { Loaded += (s, e) => { if (this != Shelf) Take(); }; Unloaded += (s, e) => { if (this != Shelf && Child != null && Shelf != null) { Child = null; Shelf.Child = _it; } }; }
        private void Take()
        {
            if (Child != null || _it == null) return;
            var old = VisualTreeHelper.GetParent(_it) as Slot; if (old != null) old.Child = null;
            Child = _it;
        }
        protected override Size MeasureOverride(Size s) { if (IsLoaded && this != Shelf) Take(); return base.MeasureOverride(s); }
    }

    /// <summary>The wheel moves a list by whole jumps of 48 units, and the eye loses its place at every one. This glides there instead,
    /// in about an eighth of a second and always on whole pixels, so text stays sharp on the way.</summary>
    internal static class Glide
    {
        private sealed class Ride { public ScrollViewer View; public double From, To; public DateTime Since; }
        private static Ride _now; private const double Took = 130, Line = 32;
        public static void Watch(Window w) { w.PreviewMouseWheel += Wheel; w.PreviewMouseDown += (s, e) => Stop(); w.PreviewKeyDown += (s, e) => Stop(); }
        private static void Wheel(object s, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            var d = e.OriginalSource as DependencyObject; ScrollViewer v = null;
            while (d != null && (v = d as ScrollViewer) == null || v != null && v.ScrollableHeight <= 0)
            {
                v = null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            if (v == null) return;
            e.Handled = true; int lines = SystemParameters.WheelScrollLines;
            double by = -e.Delta / 120.0 * (lines < 0 ? v.ViewportHeight * .9 : lines * Line);
            bool notch = e.Delta % 120 == 0;   // a touchpad sends many small steps, and those are smooth already
            Move(v, by, notch && SystemParameters.ClientAreaAnimation);
        }
        internal static void Move(ScrollViewer v, double by, bool smooth)
        {
            double from = v.VerticalOffset, goal = (_now != null && _now.View == v ? _now.To : from) + by;
            goal = Math.Round(Math.Max(0, Math.Min(v.ScrollableHeight, goal)));
            if (!smooth) { Stop(); v.ScrollToVerticalOffset(goal); return; }
            if (_now == null) CompositionTarget.Rendering += Step;
            _now = new Ride { View = v, From = from, To = goal, Since = DateTime.UtcNow };
        }
        private static void Step(object s, EventArgs e)
        {
            var r = _now; if (r == null) return;
            double t = Math.Min(1, (DateTime.UtcNow - r.Since).TotalMilliseconds / Took), k = 1 - (1 - t) * (1 - t);
            r.View.ScrollToVerticalOffset(Math.Round(r.From + (r.To - r.From) * k));
            if (t >= 1) Stop();
        }
        private static void Stop() { if (_now == null) return; _now = null; CompositionTarget.Rendering -= Step; }
    }
}
