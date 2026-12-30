using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FolderAtlas
{
    public static class Palette
    {
        // Three hues that stay distinguishable with colour-blindness, stepped for each background; the rest is neutral.
        static readonly Brush[] light = { Make("#C2C2C2"), Make("#257DE0"), Make("#F47230"), Make("#00B894"), Make("#FFFFFF") };
        static readonly Brush[] dark = { Make("#5C5C5C"), Make("#338CED"), Make("#E76624"), Make("#00A888"), Make("#191919") };
        static readonly string[] names = { "Everything else", "Video, photos & audio", "Programs & game data", "Archives & disk images", "Free space" };
        static readonly Brush black = Make("#0B0B0B"), white = Make("#FFFFFF");
        static bool isDark;

        public static Brush Ink, Surface, Frame, Line;
        static Palette() { Use(false); }

        public static void Use(bool dark)
        {
            isDark = dark;
            Ink = Make(dark ? "#EFEFEF" : "#191919");
            Surface = Make(dark ? "#191919" : "#FFFFFF");
            Frame = Make(dark ? "#262626" : "#EFEFEF");
            Line = Make(dark ? "#474747" : "#C2C2C2");
        }

        public static Brush Fill(Category c) { return (isDark ? dark : light)[(int)c]; }
        public static string Name(Category c) { return names[(int)c]; }
        public static Brush Label(Category c)
        {
            if (c == Category.Media) return white;
            return isDark && (c == Category.Other || c == Category.Free) ? white : black;
        }

        public static Brush Make(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }

    /// <summary>A picture of one folder's contents. Hover, select and double-click are reported to the window.</summary>
    public abstract class ContentsView : FrameworkElement
    {
        protected static readonly Typeface Face = new Typeface("Segoe UI"), Bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        readonly DrawingVisual picture = new DrawingVisual(), overlay = new DrawingVisual();
        protected IList<Node> items = Node.None;
        Node hover, selected;

        public event Action<Node, Point> Hovered;
        public event Action<Node> Picked, Opened;

        protected ContentsView()
        {
            AddVisualChild(picture);
            AddVisualChild(overlay);
            SizeChanged += delegate { Redraw(); };
        }

        protected override int VisualChildrenCount { get { return 2; } }
        protected override Visual GetVisualChild(int i) { return i == 0 ? picture : overlay; }
        protected override HitTestResult HitTestCore(PointHitTestParameters p) { return new PointHitTestResult(this, p.HitPoint); }

        protected abstract void Draw(DrawingContext dc);
        protected abstract void Outline(DrawingContext dc, Node n, double thick);
        public abstract Node At(Point p);

        public void Show(IList<Node> nodes)
        {
            items = nodes;
            hover = selected = null;
            Redraw();
        }

        public void Select(Node n) { selected = n; DrawOverlay(); }

        public void Redraw()
        {
            using (DrawingContext dc = picture.RenderOpen()) if (ActualWidth > 0 && ActualHeight > 0) Draw(dc);
            DrawOverlay();
        }

        void DrawOverlay()
        {
            using (DrawingContext dc = overlay.RenderOpen())
            {
                if (hover != null && hover != selected) Outline(dc, hover, 2);
                if (selected != null) Outline(dc, selected, 3);
            }
        }

        protected static void Ring(DrawingContext dc, Geometry g, double thick)
        {
            dc.DrawGeometry(null, new Pen(Palette.Surface, thick + 2), g);
            dc.DrawGeometry(null, new Pen(Palette.Ink, thick), g);
        }

        protected FormattedText Make(string s, double width, bool bold, double size, Brush ink)
        {
            var f = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? Bold : Face, size, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            f.MaxTextWidth = Math.Max(1, width);
            f.MaxLineCount = 1;
            f.Trimming = TextTrimming.CharacterEllipsis;
            return f;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Point p = e.GetPosition(this);
            Node n = At(p);
            if (n != hover) { hover = n; DrawOverlay(); }
            if (Hovered != null) Hovered(n, p);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            hover = null;
            DrawOverlay();
            if (Hovered != null) Hovered(null, new Point());
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            Node n = At(e.GetPosition(this));
            if (n == null) return;
            if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) { if (Opened != null) Opened(n); }
            else if (Picked != null) Picked(n);
        }
    }

    public sealed class TreemapView : ContentsView
    {
        List<Tile> tiles = new List<Tile>();
        public int TileCount { get { return tiles.Count; } }

        public override Node At(Point p)
        {
            // Contents come after their folder, so the last match is the innermost.
            for (int i = tiles.Count - 1; i >= 0; i--) if (tiles[i].Bounds.Contains(p)) return tiles[i].Node;
            return null;
        }

        protected override void Draw(DrawingContext dc)
        {
            tiles = Treemap.Layout(items, new Rect(RenderSize));
            foreach (Tile t in tiles)
            {
                Rect r = t.Bounds;
                double gap = Math.Min(r.Width, r.Height) >= 6 ? 1 : 0.25;
                r = new Rect(r.X + gap / 2, r.Y + gap / 2, Math.Max(0, r.Width - gap), Math.Max(0, r.Height - gap));
                if (t.Container)
                {
                    dc.DrawRectangle(Palette.Frame, new Pen(Palette.Line, 1), r);
                    if (t.Header >= Treemap.HeaderHeight) Label(dc, t.Node, r.X + 5, r.Y + 2, r.Width - 10, true, Palette.Ink);
                }
                else
                {
                    dc.DrawRectangle(Palette.Fill(t.Node.Category), t.Node.Category == Category.Free ? new Pen(Palette.Line, 1) : null, r);
                    if (r.Width >= 48 && r.Height >= 20) Label(dc, t.Node, r.X + 4, r.Y + 2, r.Width - 8, false, Palette.Label(t.Node.Category));
                }
            }
        }

        void Label(DrawingContext dc, Node n, double x, double y, double width, bool folder, Brush ink)
        {
            dc.DrawText(Make(width > 130 ? n.Name + "  " + Format.Size(n.Size) : n.Name, width, folder, 11.5, ink), new Point(x, y));
        }

        protected override void Outline(DrawingContext dc, Node n, double thick)
        {
            foreach (Tile t in tiles)
                if (t.Node == n)
                {
                    Rect r = t.Bounds;
                    Ring(dc, new RectangleGeometry(new Rect(r.X + thick / 2, r.Y + thick / 2, Math.Max(0, r.Width - thick), Math.Max(0, r.Height - thick))), thick);
                }
        }
    }
}
