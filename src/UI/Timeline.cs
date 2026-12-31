using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;

namespace Tmn
{
    /// <summary>One day, minute by minute: how busy the processor was and how full memory. A click or the arrow keys choose a moment.</summary>
    public sealed class Timeline : FrameworkElement
    {
        private static DependencyProperty Paint(string name) { return DependencyProperty.Register(name, typeof(Brush), typeof(Timeline), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender)); }
        public static readonly DependencyProperty StrokeProperty = Paint("Stroke"), SecondProperty = Paint("Second"), LineProperty = Paint("Line"), InkProperty = Paint("Ink"), FaintProperty = Paint("Faint"), SurfaceProperty = Paint("Surface"), MarkProperty = Paint("Mark");
        public Brush Stroke { get { return (Brush)GetValue(StrokeProperty); } set { SetValue(StrokeProperty, value); } }
        public Brush Second { get { return (Brush)GetValue(SecondProperty); } set { SetValue(SecondProperty, value); } }
        public Brush Line { get { return (Brush)GetValue(LineProperty); } set { SetValue(LineProperty, value); } }
        public Brush Ink { get { return (Brush)GetValue(InkProperty); } set { SetValue(InkProperty, value); } }
        public Brush Faint { get { return (Brush)GetValue(FaintProperty); } set { SetValue(FaintProperty, value); } }
        public Brush Surface { get { return (Brush)GetValue(SurfaceProperty); } set { SetValue(SurfaceProperty, value); } }
        public Brush Mark { get { return (Brush)GetValue(MarkProperty); } set { SetValue(MarkProperty, value); } }

        private DateTime _from; private int _length = 1440; private PastMinute[] _at = new PastMinute[1440]; private List<Slowdown> _slow = new List<Slowdown>(); private int _chosen = -1;
        /// <summary>Someone chose a minute. Null: TMN wasn't watching then.</summary>
        public event Action<DateTime, PastMinute> Chosen;

        /// <param name="from">Midnight where the person is, in UTC. A day in which the clock changes is 23 or 25 hours long.</param>
        public void Show(DateTime from, DateTime to, List<PastMinute> minutes, List<Slowdown> slow)
        {
            if (from != _from) _chosen = -1;
            _from = from; _length = Math.Max(1, (int)Math.Round((to - from).TotalMinutes)); _at = new PastMinute[_length]; _slow = slow;
            foreach (var m in minutes) { int i = IndexOf(m.Utc); if (i >= 0 && i < _length) _at[i] = m; }
            InvalidateVisual();
        }
        private int IndexOf(DateTime utc) { return (int)Math.Floor((utc - _from).TotalMinutes); }

        public void Choose(DateTime utc) { Choose(IndexOf(utc), 0); }
        /// <param name="slack">A narrow gap or a hand that isn't steady: a minute this close counts as the one that was meant.</param>
        private void Choose(int i, int slack)
        {
            i = Math.Max(0, Math.Min(_length - 1, i));
            for (int d = 1; d <= slack && _at[i] == null; d++) if (i >= d && _at[i - d] != null) i -= d; else if (i + d < _length && _at[i + d] != null) i += d;
            _chosen = i; InvalidateVisual();
            var peer = UIElementAutomationPeer.FromElement(this); if (peer != null) peer.RaisePropertyChangedEvent(System.Windows.Automation.RangeValuePatternIdentifiers.ValueProperty, -1.0, (double)i);
            if (Chosen != null) Chosen(_from.AddMinutes(i), _at[i]);
        }
        /// <summary>The next minute that was seen, so that a night without TMN is one key press and not five hundred.</summary>
        private void Step(int way, int by)
        {
            if (_chosen < 0) { for (int l = _length - 1; l >= 0; l--) if (_at[l] != null) { Choose(l, 0); return; } return; }
            int i = _chosen + way * by; while (i >= 0 && i < _length && _at[i] == null) i += way; if (i >= 0 && i < _length) Choose(i, 0);
        }

        public Timeline() { Focusable = true; Cursor = Cursors.Hand; Height = 132; }
        private int Under(MouseEventArgs e) { return (int)(e.GetPosition(this).X / Math.Max(1, ActualWidth) * _length); }
        private int Slack { get { return (int)Math.Ceiling(3 * _length / Math.Max(1, ActualWidth)); } }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Focus(); CaptureMouse(); Choose(Under(e), Slack); e.Handled = true; }
        protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) { int i = Under(e); if (i != _chosen) Choose(i, 0); } else InvalidateVisual(); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); }
        protected override void OnMouseLeave(MouseEventArgs e) { InvalidateVisual(); }
        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { InvalidateVisual(); }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { InvalidateVisual(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            e.Handled = true;
            switch (e.Key)
            {
                case Key.Left: Step(-1, 1); break; case Key.Right: Step(1, 1); break;
                case Key.PageUp: case Key.Down: Step(-1, 60); break; case Key.PageDown: case Key.Up: Step(1, 60); break;
                case Key.Home: _chosen = 0; Step(1, 0); break; case Key.End: _chosen = _length - 1; Step(-1, 0); break;
                default: e.Handled = false; break;
            }
        }

        private const double Foot = 20;   // the hours under the chart
        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight - Foot; if (w < 20 || h < 20) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight));
            var line = new Pen(Line, 1); for (int i = 0; i <= 2; i++) { double y = Math.Round((h - 1) * i / 2) + .5; dc.DrawLine(line, new Point(0, y), new Point(w, y)); }
            double step = w / _length;
            int every = w < 700 ? 240 : 180;
            for (int m = 0; m < _length; m += every)
            {
                var t = Text(_from.AddMinutes(m).ToLocalTime().ToString("t"), Faint, 12); double x = m * step;
                if (m > 0) dc.DrawLine(line, new Point(Math.Round(x) + .5, h), new Point(Math.Round(x) + .5, h + 4));
                dc.DrawText(t, new Point(m == 0 ? 0 : x - t.Width / 2, h + 4));
            }
            // What slowed the PC down, as a band along the bottom: that is where to click first.
            foreach (var d in _slow)
            {
                double a = (d.From - _from).TotalMinutes, b = (d.To - _from).TotalMinutes; if (b < 0 || a > _length) continue;
                double x = Math.Max(0, a * step); dc.DrawRectangle(Mark, null, new Rect(x, h - 4, Math.Max(3, Math.Min(w, b * step) - x), 4));
            }
            Draw(dc, m => m.Mem, Second, 1.5, false, w, h); Draw(dc, m => m.Cpu, Stroke, 1.5, true, w, h);

            if (_chosen >= 0) { double x = Math.Round((_chosen + .5) * step) + .5; dc.DrawLine(new Pen(Ink, 2), new Point(x, 0), new Point(x, h)); if (_at[_chosen] != null) dc.DrawEllipse(Stroke, new Pen(Surface, 2), new Point(x, Y(_at[_chosen].Cpu, h)), 5, 5); }
            if (IsMouseOver && !IsMouseCaptured)
            {
                int i = Math.Max(0, Math.Min(_length - 1, (int)(Mouse.GetPosition(this).X / step))); double x = Math.Round((i + .5) * step) + .5; var m = _at[i];
                dc.DrawLine(new Pen(Faint, 1), new Point(x, 0), new Point(x, h));
                string time = _from.AddMinutes(i).ToLocalTime().ToString("t");
                var t = Text(m == null ? L.F("{0}: TMN wasn\u2019t watching", time) : L.F("{0}: processor {1}%, memory {2}%", time, m.Cpu, m.Mem), Ink, 12.5);
                double tx = x + 10; if (tx + t.Width + 12 > w) tx = x - t.Width - 22;
                dc.DrawRoundedRectangle(Surface, line, new Rect(tx, 4, t.Width + 12, t.Height + 6), 4, 4); dc.DrawText(t, new Point(tx + 6, 7));
            }
            if (IsKeyboardFocused && InputManager.Current.MostRecentInputDevice is KeyboardDevice) dc.DrawRectangle(null, new Pen(Ink, 2), new Rect(1, 1, w - 2, ActualHeight - 2));
        }
        private static double Y(double percent, double h) { return h - 1 - percent / 100 * (h - 3); }

        /// <summary>One point for every dot of width, the highest of its minutes: a short peak must not disappear because the window is small.</summary>
        private void Draw(DrawingContext dc, Func<PastMinute, double> of, Brush brush, double thick, bool fill, double w, double h)
        {
            int dots = Math.Max(1, Math.Min(_length, (int)w)); var line = new StreamGeometry(); var area = new StreamGeometry(); double last = 0;
            using (var c = line.Open()) using (var a = area.Open())
            {
                bool on = false; int gap = 0;
                for (int d = 0; d < dots; d++)
                {
                    double most = -1; for (int i = (int)((long)d * _length / dots); i < (int)((long)(d + 1) * _length / dots) || i == (int)((long)d * _length / dots); i++) if (_at[i] != null) most = Math.Max(most, of(_at[i]));
                    double x = (d + .5) * w / dots;
                    if (most < 0) { if (on && ++gap > 1) { on = false; a.LineTo(new Point(last, h), false, false); } continue; }
                    var p = new Point(x, Y(most, h)); gap = 0;
                    if (!on) { on = true; c.BeginFigure(p, false, false); c.LineTo(new Point(x + 1, p.Y), true, true); a.BeginFigure(new Point(x, h), true, true); } else c.LineTo(p, true, true);
                    a.LineTo(p, false, false); last = x;
                }
                if (on) a.LineTo(new Point(last, h), false, false);
            }
            line.Freeze(); area.Freeze();
            if (fill) { dc.PushOpacity(.16); dc.DrawGeometry(brush, null, area); dc.Pop(); }
            dc.DrawGeometry(null, new Pen(brush, thick) { LineJoin = PenLineJoin.Round }, line);
        }

        private static FormattedText Text(string s, Brush b, double size)
        {
#pragma warning disable 618
            return new FormattedText(s, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, b);
#pragma warning restore 618
        }

        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        /// <summary>For screen readers it is a slider over the minutes of the day.</summary>
        private sealed class Peer : FrameworkElementAutomationPeer, IRangeValueProvider
        {
            private readonly Timeline _t;
            public Peer(Timeline t) : base(t) { _t = t; }
            protected override AutomationControlType GetAutomationControlTypeCore() { return AutomationControlType.Slider; }
            protected override string GetClassNameCore() { return "Timeline"; }
            public override object GetPattern(PatternInterface p) { return p == PatternInterface.RangeValue ? this : base.GetPattern(p); }
            public bool IsReadOnly { get { return false; } } public double LargeChange { get { return 60; } } public double SmallChange { get { return 1; } }
            public double Maximum { get { return _t._length - 1; } } public double Minimum { get { return 0; } } public double Value { get { return Math.Max(0, _t._chosen); } }
            public void SetValue(double v) { _t.Choose((int)v, 0); }
        }
    }
}
