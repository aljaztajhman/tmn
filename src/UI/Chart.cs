using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Tmn
{
    /// <summary>A quiet line-and-fill history. With Interactive set, pointing at it reads out the value at that moment.</summary>
    public sealed class Chart : FrameworkElement
    {
        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register("Stroke", typeof(Brush), typeof(Chart), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register("GridBrush", typeof(Brush), typeof(Chart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty InkProperty = DependencyProperty.Register("Ink", typeof(Brush), typeof(Chart), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty SurfaceProperty = DependencyProperty.Register("Surface", typeof(Brush), typeof(Chart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty HistoryProperty = DependencyProperty.Register("History", typeof(History), typeof(Chart), new FrameworkPropertyMetadata(null, (d, e) => ((Chart)d).Hook(e)));
        public Brush Stroke { get { return (Brush)GetValue(StrokeProperty); } set { SetValue(StrokeProperty, value); } }
        public Brush GridBrush { get { return (Brush)GetValue(GridBrushProperty); } set { SetValue(GridBrushProperty, value); } }
        public Brush Ink { get { return (Brush)GetValue(InkProperty); } set { SetValue(InkProperty, value); } }
        public Brush Surface { get { return (Brush)GetValue(SurfaceProperty); } set { SetValue(SurfaceProperty, value); } }
        public History History { get { return (History)GetValue(HistoryProperty); } set { SetValue(HistoryProperty, value); } }
        /// <summary>Fixed top of the scale; 0 fits the data.</summary>
        public static readonly DependencyProperty MaxProperty = DependencyProperty.Register("Max", typeof(double), typeof(Chart), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public double Max { get { return (double)GetValue(MaxProperty); } set { SetValue(MaxProperty, value); } }
        /// <summary>Smallest top a fitted scale may have, so idle noise doesn't look like a mountain.</summary>
        public double MinTop { get; set; }
        /// <summary>How many of the latest samples fill the width; 0 shows all the history holds.</summary>
        public int Span { get; set; }
        public bool Interactive { get; set; }
        public bool ShowGrid { get; set; }

        private void Hook(DependencyPropertyChangedEventArgs e)
        {
            var o = e.OldValue as History; if (o != null) o.Changed -= InvalidateVisual;
            var n = e.NewValue as History; if (n != null) n.Changed += InvalidateVisual;
            InvalidateVisual();
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (Interactive) InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { if (Interactive) InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 4 || h < 4) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            if (ShowGrid && GridBrush != null)
                for (int i = 0; i <= 2; i++)
                {
                    double y = Math.Round((h - 1) * i / 2) + .5;
                    dc.DrawLine(new Pen(GridBrush, 1), new Point(0, y), new Point(w, y));
                }
            var his = History;
            if (his == null || his.Count < 2) return;

            double top = Max;
            if (top <= 0) { top = MinTop; for (int i = 0; i < his.Count; i++) top = Math.Max(top, his[i] * 1.15); if (top <= 0) top = 1; }
            int span = Span > 0 ? Math.Min(Span, his.Capacity) : his.Capacity, from = Math.Max(0, his.Count - span);
            double step = w / (span - 1), x0 = w - (his.Count - 1) * step;
            Func<int, Point> at = i => new Point(x0 + i * step, h - 1 - Math.Min(1, his[i] / top) * (h - 3));

            var line = new StreamGeometry(); var area = new StreamGeometry();
            using (var c = line.Open()) { c.BeginFigure(at(from), false, false); for (int i = from + 1; i < his.Count; i++) c.LineTo(at(i), true, true); }
            using (var c = area.Open())
            {
                c.BeginFigure(new Point(at(from).X, h), true, true);
                for (int i = from; i < his.Count; i++) c.LineTo(at(i), false, false);
                c.LineTo(new Point(w, h), false, false);
            }
            line.Freeze(); area.Freeze();
            dc.PushOpacity(.16); dc.DrawGeometry(Stroke, null, area); dc.Pop();
            dc.DrawGeometry(null, new Pen(Stroke, ShowGrid ? 2 : 1.5) { LineJoin = PenLineJoin.Round }, line);

            if (Interactive && IsMouseOver && his.Format != null)
            {
                int i = (int)Math.Round((Mouse.GetPosition(this).X - x0) / step);
                if (i < from || i >= his.Count) return;
                Point p = at(i);
                dc.DrawLine(new Pen(Ink, 1), new Point(p.X, 0), new Point(p.X, h));
                dc.DrawEllipse(Stroke, new Pen(Surface, 2), p, 5, 5);
                double ago = his.SecondsAgo(i);
                string t = his.Format(his[i]) + (ago < 1 ? ", now" : ", " + (ago < 90 ? L.F("{0} s ago", ago.ToString("0")) : L.F("{0} min ago", (ago / 60).ToString("0.0"))));
#pragma warning disable 618
                var ft = new FormattedText(t, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12.5, Ink);
#pragma warning restore 618
                double tx = p.X + 10; if (tx + ft.Width + 12 > w) tx = p.X - ft.Width - 22;
                dc.DrawRoundedRectangle(Surface, new Pen(GridBrush, 1), new Rect(tx, 4, ft.Width + 12, ft.Height + 6), 4, 4);
                dc.DrawText(ft, new Point(tx + 6, 7));
            }
        }
    }

    public sealed class History
    {
        private readonly double[] _v; private readonly DateTime[] _t; private int _start, _count;
        public Func<double, string> Format;
        public event Action Changed;
        public History(int capacity, Func<double, string> format = null) { _v = new double[capacity]; _t = new DateTime[capacity]; Format = format; }
        public int Capacity { get { return _v.Length; } }
        public int Count { get { return _count; } }
        public double this[int i] { get { return _v[(_start + i) % _v.Length]; } }
        public double SecondsAgo(int i) { return (_t[(_start + _count - 1) % _v.Length] - _t[(_start + i) % _v.Length]).TotalSeconds; }
        public void Add(double v)
        {
            int at = (_start + _count) % _v.Length;
            _v[at] = v; _t[at] = DateTime.UtcNow;
            if (_count < _v.Length) _count++; else _start = (_start + 1) % _v.Length;
            if (Changed != null) Changed();
        }
    }
}
