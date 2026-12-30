using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FolderAtlas
{
    /// <summary>A folder's contents as bars or a pie, in the same colours as the map.</summary>
    public sealed class ChartView : ContentsView
    {
        sealed class Mark { public Node Node; public Geometry Shape; public Rect Row; }
        readonly List<Mark> marks = new List<Mark>();
        bool pie;

        public int MarkCount { get { return marks.Count; } }
        public bool Pie { get { return pie; } set { pie = value; Redraw(); } }

        /// <summary>The largest items, with everything after them added up as one.</summary>
        public static List<Node> Top(IList<Node> items, int most, double smallestShare)
        {
            var sized = items.Where(n => n.Size > 0).ToList();
            double least = sized.Sum(n => (double)n.Size) * smallestShare;
            int keep = Math.Min(most, sized.Count(n => n.Size >= least));
            if (sized.Count - keep == 1 && keep < most) keep++;
            if (keep >= sized.Count) return sized;
            keep = Math.Max(0, Math.Min(keep, most - 1));
            var rest = sized.Skip(keep).ToList();
            var main = rest.GroupBy(n => n.Category).OrderByDescending(g => g.Sum(n => n.Size)).First().Key;
            var result = sized.Take(keep).ToList();
            result.Add(new Node { Name = rest.Count.ToString("N0") + " smaller items", Parent = rest[0].Parent ?? rest[rest.Count - 1].Parent, IsGroup = true, Size = rest.Sum(n => n.Size), Files = rest.Sum(n => n.Files), Category = main });
            return result;
        }

        protected override void Draw(DrawingContext dc)
        {
            marks.Clear();
            if (pie) DrawPie(dc); else DrawBars(dc);
        }

        void DrawBars(DrawingContext dc)
        {
            const double step = 30;
            var top = Top(items, Math.Max(2, (int)(ActualHeight / step)), 0);
            if (top.Count == 0) return;
            double names = Math.Min(220, ActualWidth * .3), values = 130, room = Math.Max(10, ActualWidth - names - values - 20);
            double biggest = top.Max(n => n.Size), total = items.Sum(n => (double)n.Size);
            for (int i = 0; i < top.Count; i++)
            {
                Node n = top[i];
                double y = i * step + 4, length = Math.Max(2, room * n.Size / biggest);
                var label = Make(n.Name, names, n.IsFolder, 12.5, Palette.Ink);
                label.TextAlignment = TextAlignment.Right;
                dc.DrawText(label, new Point(0, y + 2));
                var bar = new RectangleGeometry(new Rect(names + 10, y, length, step - 8), 3, 3);
                dc.DrawGeometry(Palette.Fill(n.Category), n.Category == Category.Free ? new Pen(Palette.Line, 1) : null, bar);
                dc.DrawText(Make(Format.Size(n.Size) + "  ·  " + Percent(n.Size, total), values, false, 12, Palette.Ink), new Point(names + 18 + length, y + 2));
                marks.Add(new Mark { Node = n, Shape = bar, Row = new Rect(0, i * step, ActualWidth, step) });
            }
        }

        static string Percent(double part, double total)
        {
            double p = part * 100 / total;
            return p < 0.1 ? "<0.1%" : p.ToString("0.0") + "%";
        }

        sealed class Label { public Node Node; public double Angle, Y; public bool Right; }

        void DrawPie(DrawingContext dc)
        {
            var top = Top(items, 12, 0.02);
            if (top.Count == 0) return;
            double total = top.Sum(n => (double)n.Size);
            double side = Math.Min(230, ActualWidth * .28), radius = Math.Max(30, Math.Min(ActualHeight / 2 - 30, (ActualWidth - 2 * side) / 2 - 30));
            var centre = new Point(ActualWidth / 2, ActualHeight / 2);
            var labels = new List<Label>();
            double from = 0;
            foreach (Node n in top)
            {
                double sweep = n.Size / total * 2 * Math.PI;
                Geometry shape = top.Count == 1 ? new EllipseGeometry(centre, radius, radius) : Slice(centre, radius, from, from + sweep);
                dc.DrawGeometry(Palette.Fill(n.Category), new Pen(n.Category == Category.Free ? Palette.Line : Palette.Surface, 2), shape);
                marks.Add(new Mark { Node = n, Shape = shape });
                double middle = from + sweep / 2;
                labels.Add(new Label { Node = n, Angle = middle, Right = middle <= Math.PI, Y = centre.Y - Math.Cos(middle) * (radius + 16) });
                from += sweep;
            }
            const double step = 34;
            foreach (var half in labels.GroupBy(l => l.Right))
            {
                // Spread labels out so they never overlap, keeping them in order.
                var l = half.OrderBy(x => x.Y).ToList();
                double y = step / 2;
                foreach (Label x in l) { x.Y = y = Math.Max(y, x.Y); y += step; }
                y = ActualHeight - step / 2;
                for (int i = l.Count - 1; i >= 0; i--) { l[i].Y = y = Math.Min(y, l[i].Y); y -= step; }
                foreach (Label x in l)
                {
                    var edge = new Point(centre.X + Math.Sin(x.Angle) * (radius + 3), centre.Y - Math.Cos(x.Angle) * (radius + 3));
                    double end = centre.X + (half.Key ? 1 : -1) * (radius + 22);
                    var pen = new Pen(Palette.Line, 1);
                    dc.DrawLine(pen, edge, new Point(end, x.Y));
                    double left = half.Key ? end + 6 : end - 6 - side;
                    var name = Make(x.Node.Name, side, x.Node.IsFolder, 12.5, Palette.Ink);
                    var size = Make(Format.Size(x.Node.Size) + "  ·  " + Percent(x.Node.Size, total), side, false, 12, Palette.Ink);
                    if (!half.Key) name.TextAlignment = size.TextAlignment = TextAlignment.Right;
                    dc.DrawText(name, new Point(left, x.Y - 16));
                    dc.DrawText(size, new Point(left, x.Y));
                }
            }
        }

        static Geometry Slice(Point c, double r, double from, double to)
        {
            Func<double, Point> at = a => new Point(c.X + Math.Sin(a) * r, c.Y - Math.Cos(a) * r);
            var g = new StreamGeometry();
            using (var s = g.Open())
            {
                s.BeginFigure(c, true, true);
                s.LineTo(at(from), true, true);
                s.ArcTo(at(to), new Size(r, r), 0, to - from > Math.PI, SweepDirection.Clockwise, true, true);
            }
            g.Freeze();
            return g;
        }

        public override Node At(Point p)
        {
            Mark m = marks.FirstOrDefault(x => pie ? x.Shape.FillContains(p) : x.Row.Contains(p));
            return m == null ? null : m.Node;
        }

        protected override void Outline(DrawingContext dc, Node n, double thick)
        {
            Mark m = marks.FirstOrDefault(x => x.Node == n);
            if (m != null) Ring(dc, m.Shape, thick);
        }
    }

    /// <summary>One folder's size over time.</summary>
    public sealed class TrendView : FrameworkElement
    {
        public sealed class Point { public DateTime When; public long Size; public int Files; }
        static readonly Typeface Face = new Typeface("Segoe UI");
        IList<Point> points = new Point[0];
        List<System.Windows.Point> places = new List<System.Windows.Point>();
        int hover = -1;

        public void Show(IList<Point> p) { points = p; hover = -1; InvalidateVisual(); }

        FormattedText Text(string s, Brush ink)
        {
            return new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 12, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        /// <summary>Round steps in the unit people read, such as every 20 GB.</summary>
        public static double Step(double range)
        {
            double unit = 1;
            while (range / unit >= 1024) unit *= 1024;
            double raw = Math.Max(range, 1) / unit / 4, power = Math.Pow(10, Math.Floor(Math.Log10(raw))), m = raw / power;
            return Math.Max(1, (m <= 1 ? 1 : m <= 2 ? 2 : m <= 5 ? 5 : 10) * power * unit);
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // so the whole area reacts to the mouse
            places.Clear();
            if (points.Count == 0 || ActualWidth < 160 || ActualHeight < 90) return;
            Brush ink = Palette.Ink, muted = (Brush)FindResource("Muted"), accent = (Brush)FindResource("Accent"), hair = (Brush)FindResource("Hair");
            const double left = 84, right = 100, top = 14, bottom = 30;
            double w = ActualWidth - left - right, h = ActualHeight - top - bottom;

            double low = points.Min(p => p.Size), high = points.Max(p => p.Size);
            if (high - low < high * .02) { low = Math.Max(0, low - high * .01); high += Math.Max(1, high * .01); }
            double step = Step(high - low);
            low = Math.Floor(low / step) * step;
            high = Math.Ceiling(high / step) * step;
            for (double v = low; v <= high + step / 2; v += step)
            {
                double y = top + h - (v - low) / (high - low) * h;
                dc.DrawLine(new Pen(hair, 1), new System.Windows.Point(left, y), new System.Windows.Point(left + w, y));
                var t = Text(Format.Size((long)v), muted);
                dc.DrawText(t, new System.Windows.Point(left - 10 - t.Width, y - t.Height / 2));
            }

            DateTime first = points[0].When, last = points[points.Count - 1].When;
            double span = (last - first).TotalSeconds;
            foreach (Point p in points)
                places.Add(new System.Windows.Point(left + (span > 0 ? (p.When - first).TotalSeconds / span * w : w / 2), top + h - (p.Size - low) / (high - low) * h));
            string format = span < 2 * 86400 ? "g" : "d";
            var a = Text(first.ToString(format), muted);
            dc.DrawText(a, new System.Windows.Point(places[0].X - (span > 0 ? 0 : a.Width / 2), top + h + 8));
            var b = Text(last.ToString(format), muted);
            if (span > 0) dc.DrawText(b, new System.Windows.Point(left + w - b.Width, top + h + 8));

            var line = new Pen(accent, 2) { LineJoin = PenLineJoin.Round };
            for (int i = 1; i < places.Count; i++) dc.DrawLine(line, places[i - 1], places[i]);
            if (places.Count <= 60) foreach (var p in places) dc.DrawEllipse(accent, new Pen(Palette.Surface, 2), p, 5, 5);
            var end = places[places.Count - 1];
            var latest = Text(Format.Size(points[points.Count - 1].Size), ink);
            dc.DrawText(latest, new System.Windows.Point(end.X + 12, end.Y - latest.Height / 2));

            if (hover < 0 || hover >= places.Count) return;
            var at = places[hover];
            dc.DrawLine(new Pen(muted, 1), new System.Windows.Point(at.X, top), new System.Windows.Point(at.X, top + h));
            dc.DrawEllipse(accent, new Pen(Palette.Ink, 2), at, 6, 6);
            var tip = Text(points[hover].When.ToString("g") + "\n" + Format.Size(points[hover].Size) + "  ·  " + Format.Count(points[hover].Files, "file", "files"), ink);
            double x = at.X + 12 + tip.Width + 16 > ActualWidth ? at.X - tip.Width - 28 : at.X + 12, ty = Math.Max(0, Math.Min(at.Y - 50, ActualHeight - tip.Height - 12));
            dc.DrawRoundedRectangle(Palette.Surface, new Pen(Palette.Line, 1), new Rect(x, ty, tip.Width + 16, tip.Height + 10), 4, 4);
            dc.DrawText(tip, new System.Windows.Point(x + 8, ty + 5));
        }

        public void Hover(int i) { hover = i; InvalidateVisual(); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            double x = e.GetPosition(this).X;
            int best = -1;
            for (int i = 0; i < places.Count; i++) if (best < 0 || Math.Abs(places[i].X - x) < Math.Abs(places[best].X - x)) best = i;
            if (best != hover) Hover(best);
        }

        protected override void OnMouseLeave(MouseEventArgs e) { Hover(-1); }
    }
}
