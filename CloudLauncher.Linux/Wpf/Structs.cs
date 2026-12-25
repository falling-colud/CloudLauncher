// WPF's points, rectangles and colours change in place; Avalonia's are read-only values. The converter turns "p.X = 3" into
// "p = p.WithX(3)" and "r.Union(other)" into "r.WpfUnion(other)", which these answer.
using Avalonia;
using Avalonia.Media;

namespace CloudLauncher.Wpf;

public static class WpfStructs
{
    extension(Rect r)
    {
        /// <summary>The rectangle that holds nothing; joining it with another gives the other.</summary>
        public static Rect Empty => new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
        public bool IsEmpty => r.Width < 0;
        /// <summary>True also when the two only touch.</summary>
        public bool IntersectsWith(Rect o) => !r.IsEmpty && !o.IsEmpty && o.X <= r.Right && o.Right >= r.X && o.Y <= r.Bottom && o.Bottom >= r.Y;
        public static Rect Offset(Rect rect, double x, double y) => rect.Translate(new Vector(x, y));
        public static Rect Union(Rect a, Rect b) { a.WpfUnion(b); return a; }
        public static Rect Intersect(Rect a, Rect b) { a.WpfIntersect(b); return a; }
        public static Rect Inflate(Rect rect, double x, double y) { rect.WpfInflate(x, y); return rect; }
    }

    public static void WpfUnion(this ref Rect r, Rect o)
    {
        if (o.IsEmpty) return;
        if (r.IsEmpty) { r = o; return; }
        double x = Math.Min(r.X, o.X), y = Math.Min(r.Y, o.Y);
        r = new Rect(x, y, Math.Max(r.Right, o.Right) - x, Math.Max(r.Bottom, o.Bottom) - y);
    }

    public static void WpfUnion(this ref Rect r, Point p) => r.WpfUnion(new Rect(p, default(Size)));

    public static void WpfIntersect(this ref Rect r, Rect o)
    {
        if (!r.IntersectsWith(o)) { r = Rect.Empty; return; }
        double x = Math.Max(r.X, o.X), y = Math.Max(r.Y, o.Y);
        r = new Rect(x, y, Math.Max(0, Math.Min(r.Right, o.Right) - x), Math.Max(0, Math.Min(r.Bottom, o.Bottom) - y));
    }

    public static void WpfInflate(this ref Rect r, double x, double y)
    {
        double w = r.Width + 2 * x, h = r.Height + 2 * y;
        r = w < 0 || h < 0 ? Rect.Empty : new Rect(r.X - x, r.Y - y, w, h);
    }

    public static void WpfOffset(this ref Rect r, double x, double y) => r = r.Translate(new Vector(x, y));

    public static void WpfNormalize(this ref Vector v) => v = v / v.Length;
    public static void WpfNormalize(this ref Point p) => p = p / p.Length;

    extension(Point p)
    {
        /// <summary>Two points' difference is a vector in WPF; here it stays a point.</summary>
        public double Length => Math.Sqrt(p.X * p.X + p.Y * p.Y);
        public double LengthSquared => p.X * p.X + p.Y * p.Y;
    }

    public static Color WithA(this Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
}
