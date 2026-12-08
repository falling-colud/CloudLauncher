using Avalonia;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>Geometry for a planning board's pen strokes: the shape a stroke's points make (a line whose
/// width follows the pen's pressure), simplifying a finished line, and the eraser's maths. Strokes are
/// stored by <see cref="PlanInkCodec"/> exactly as the Windows launcher writes them (board units, the
/// pressure per point), so a board drawn on either opens the same on the other.</summary>
internal static class InkShapes
{
    /// <summary>Half the line's width at a point: the stroke's width at normal pressure times the pen's
    /// pressure factor (the same factor WPF's ink uses), or a plain half width for a highlighter.</summary>
    public static double Radius(double width, float pressure, bool uniform) =>
        Math.Max(0.025, width * (uniform ? 1 : PlanInkCodec.PressureScale(pressure)) / 2);

    /// <summary>The points with a Catmull-Rom curve through them, so a line of a few long steps still
    /// reads as a smooth pen stroke.</summary>
    public static List<InkPoint> Smooth(IReadOnlyList<InkPoint> pts)
    {
        var list = new List<InkPoint>(pts.Count * 2);
        if (pts.Count < 3) { list.AddRange(pts); return list; }
        for (var i = 0; i < pts.Count - 1; i++)
        {
            InkPoint p0 = pts[Math.Max(0, i - 1)], p1 = pts[i], p2 = pts[i + 1], p3 = pts[Math.Min(pts.Count - 1, i + 2)];
            var len = Math.Sqrt((p2.X - p1.X) * (p2.X - p1.X) + (p2.Y - p1.Y) * (p2.Y - p1.Y));
            var steps = (int)Math.Clamp(Math.Ceiling(len / 3), 1, 8);
            list.Add(p1);
            for (var s = 1; s < steps; s++)
            {
                var t = s / (double)steps;
                var t2 = t * t;
                var t3 = t2 * t;
                double Cr(double a, double b, double c, double d) =>
                    0.5 * (2 * b + (-a + c) * t + (2 * a - 5 * b + 4 * c - d) * t2 + (-a + 3 * b - 3 * c + d) * t3);
                list.Add(new InkPoint(Cr(p0.X, p1.X, p2.X, p3.X), Cr(p0.Y, p1.Y, p2.Y, p3.Y),
                    (float)(p1.Pressure + (p2.Pressure - p1.Pressure) * t)));
            }
        }
        list.Add(pts[^1]);
        return list;
    }

    /// <summary>The filled shape of a stroke: a round-ended segment between each pair of points, all
    /// wound the same way so the non-zero fill unites them into one line.</summary>
    public static StreamGeometry Build(IReadOnlyList<InkPoint> points, double width, bool uniform, bool smooth = true)
    {
        var pts = smooth ? Smooth(points) : points;
        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        ctx.SetFillRule(FillRule.NonZero);
        for (var i = 0; i < pts.Count; i++)
        {
            var p = pts[i];
            Circle(ctx, p.X, p.Y, Radius(width, p.Pressure, uniform));
            if (i == pts.Count - 1) break;
            var q = pts[i + 1];
            double dx = q.X - p.X, dy = q.Y - p.Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-6) continue;
            double nx = -dy / len, ny = dx / len;
            double r0 = Radius(width, p.Pressure, uniform), r1 = Radius(width, q.Pressure, uniform);
            ctx.BeginFigure(new Point(p.X + nx * r0, p.Y + ny * r0), true);
            ctx.LineTo(new Point(q.X + nx * r1, q.Y + ny * r1));
            ctx.LineTo(new Point(q.X - nx * r1, q.Y - ny * r1));
            ctx.LineTo(new Point(p.X - nx * r0, p.Y - ny * r0));
            ctx.EndFigure(true);
        }
        return geo;
    }

    private static void Circle(StreamGeometryContext ctx, double cx, double cy, double r)
    {
        var sides = r < 1.5 ? 8 : r < 6 ? 12 : 20;
        ctx.BeginFigure(new Point(cx + r, cy), true);
        for (var k = 1; k < sides; k++)
        {
            var t = -2 * Math.PI * k / sides; // decreasing angle: the same winding as the segments
            ctx.LineTo(new Point(cx + r * Math.Cos(t), cy + r * Math.Sin(t)));
        }
        ctx.EndFigure(true);
    }

    public static Rect Bounds(IReadOnlyList<InkPoint> pts, double width, bool uniform)
    {
        if (pts.Count == 0) return default;
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (var p in pts)
        {
            var r = Radius(width, p.Pressure, uniform);
            x0 = Math.Min(x0, p.X - r);
            y0 = Math.Min(y0, p.Y - r);
            x1 = Math.Max(x1, p.X + r);
            y1 = Math.Max(y1, p.Y + r);
        }
        return new Rect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>Drops points that sit within <paramref name="tolerance"/> of the line between their
    /// neighbours (and whose pressure barely differs), the way a finished line is thinned before it is
    /// stored.</summary>
    public static List<InkPoint> Simplify(IReadOnlyList<InkPoint> pts, double tolerance, float pressureTolerance)
    {
        if (pts.Count < 3) return pts.ToList();
        var keep = new bool[pts.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, pts.Count - 1));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            var worst = -1.0;
            var at = -1;
            for (var i = a + 1; i < b; i++)
            {
                var d = DistanceTo(pts[i], pts[a], pts[b]);
                var t = (i - a) / (double)(b - a);
                var expected = pts[a].Pressure + (pts[b].Pressure - pts[a].Pressure) * t;
                // A pressure change counts as distance so a line that only swells keeps its points.
                var score = Math.Max(d / Math.Max(tolerance, 1e-9),
                    Math.Abs(pts[i].Pressure - expected) / Math.Max(pressureTolerance, 1e-6));
                if (score > worst) { worst = score; at = i; }
            }
            if (at < 0 || worst <= 1) continue;
            keep[at] = true;
            stack.Push((a, at));
            stack.Push((at, b));
        }
        var result = new List<InkPoint>();
        for (var i = 0; i < pts.Count; i++) if (keep[i]) result.Add(pts[i]);
        return result;
    }

    private static double DistanceTo(InkPoint p, InkPoint a, InkPoint b) =>
        DistToSegment(new Point(p.X, p.Y), new Point(a.X, a.Y), new Point(b.X, b.Y));

    public static double DistToSegment(Point p, Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        var l2 = dx * dx + dy * dy;
        var t = l2 < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1);
        double ex = a.X + t * dx - p.X, ey = a.Y + t * dy - p.Y;
        return Math.Sqrt(ex * ex + ey * ey);
    }

    private static double Cross(Point o, Point a, Point b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    private static bool Crosses(Point a, Point b, Point c, Point d)
    {
        var d1 = Cross(a, b, c);
        var d2 = Cross(a, b, d);
        var d3 = Cross(c, d, a);
        var d4 = Cross(c, d, b);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    /// <summary>The distance between two segments (zero when they cross).</summary>
    public static double SegmentDistance(Point a, Point b, Point c, Point d)
    {
        if (Crosses(a, b, c, d)) return 0;
        return Math.Min(Math.Min(DistToSegment(a, c, d), DistToSegment(b, c, d)),
            Math.Min(DistToSegment(c, a, b), DistToSegment(d, a, b)));
    }

    /// <summary>What is left of a line after an eraser of radius <paramref name="reach"/> passes from
    /// <paramref name="from"/> to <paramref name="to"/>: the pieces on either side, or null when the
    /// eraser never touched it.</summary>
    public static List<List<InkPoint>>? Erase(IReadOnlyList<InkPoint> pts, double width, bool uniform,
        Point from, Point to, double reach)
    {
        var dead = new bool[pts.Count];
        var touched = false;
        for (var i = 0; i < pts.Count; i++)
        {
            var p = new Point(pts[i].X, pts[i].Y);
            if (DistToSegment(p, from, to) <= reach + Radius(width, pts[i].Pressure, uniform))
            {
                dead[i] = true;
                touched = true;
            }
        }
        var cut = new bool[pts.Count];
        for (var i = 0; i + 1 < pts.Count; i++)
        {
            if (dead[i] || dead[i + 1]) continue;
            var r = Math.Max(Radius(width, pts[i].Pressure, uniform), Radius(width, pts[i + 1].Pressure, uniform));
            if (SegmentDistance(new Point(pts[i].X, pts[i].Y), new Point(pts[i + 1].X, pts[i + 1].Y), from, to) <= reach + r)
            {
                cut[i] = true;
                touched = true;
            }
        }
        if (!touched) return null;

        var pieces = new List<List<InkPoint>>();
        List<InkPoint>? current = null;
        for (var i = 0; i < pts.Count; i++)
        {
            if (dead[i]) { current = null; continue; }
            if (current is null) { current = new List<InkPoint>(); pieces.Add(current); }
            current.Add(pts[i]);
            if (cut[i]) current = null;
        }
        return pieces;
    }
}
