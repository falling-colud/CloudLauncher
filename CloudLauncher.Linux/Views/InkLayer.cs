using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>What is drawn on a planning board, over the cards: every stroke (highlighter under the pen's
/// lines), the line being drawn right now, and the little marks that stand in for a pointer while drawing
/// (the eraser's ring, the pen's dot). Covers the board's viewport; strokes are in board units and drawn
/// through the pan and zoom, and only the ones on screen are drawn. Each stroke's shape is built once and
/// kept until the stroke is replaced (strokes never change in place, see <see cref="PlanStroke"/>).</summary>
internal sealed class InkLayer : Control
{
    private sealed class Entry
    {
        public required StreamGeometry Shape;
        public Rect Bounds;
    }

    private readonly Dictionary<PlanStroke, Entry> _cache = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string?, bool), IBrush> _brushes = new();
    private Color _text;
    private double _panX, _panY, _zoom = 1;

    public InkLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    /// <summary>The board's strokes, oldest first. Set again after any change to the board's list.</summary>
    public IReadOnlyList<PlanStroke>? Strokes { get; private set; }

    public bool Hidden { get; set; }

    public void SetStrokes(IReadOnlyList<PlanStroke>? strokes)
    {
        Strokes = strokes;
        if (_cache.Count > (strokes?.Count ?? 0) * 3 + 400)
        {
            var keep = new HashSet<PlanStroke>(strokes ?? [], ReferenceEqualityComparer.Instance);
            foreach (var s in _cache.Keys.Where(s => !keep.Contains(s)).ToList()) _cache.Remove(s);
        }
        InvalidateVisual();
    }

    public void SetView(double panX, double panY, double zoom)
    {
        _panX = panX;
        _panY = panY;
        _zoom = Math.Max(0.05, zoom);
        InvalidateVisual();
    }

    // ── the line being drawn ────────────────────────────────────────────────────

    private List<InkPoint>? _wet;
    private string? _wetColor;
    private double _wetWidth;
    private bool _wetHighlighter;
    private Point? _ring;
    private double _ringPx;
    private Point? _dot;
    private double _dotPx;

    public void ShowWet(List<InkPoint>? points, string? color, double widthBoard, bool highlighter)
    {
        _wet = points;
        _wetColor = color;
        _wetWidth = widthBoard;
        _wetHighlighter = highlighter;
        InvalidateVisual();
    }

    /// <summary>The eraser's ring (a screen point and its diameter in pixels), or null to hide it.</summary>
    public void ShowRing(Point? screen, double diameterPx)
    {
        _ring = screen;
        _ringPx = diameterPx;
        InvalidateVisual();
    }

    /// <summary>A dot where the pen or the mouse will draw, in the line's colour and width.</summary>
    public void ShowDot(Point? screen, double diameterPx, string? color, bool highlighter)
    {
        _dot = screen;
        _dotPx = diameterPx;
        
        _dotColor = color;
        _dotHighlighter = highlighter;
        InvalidateVisual();
    }

    private string? _dotColor;
    private bool _dotHighlighter;

    // ── the lasso and the selected lines

    public HashSet<string> SelectedIds { get; } = new();
    public List<Point>? Lasso { get; private set; }
    public Vector Shift { get; private set; }

    public void ShowLasso(List<Point>? points)
    {
        Lasso = points;
        InvalidateVisual();
    }

    public void SetShift(Vector shift)
    {
        Shift = shift;
        InvalidateVisual();
    }

    /// <summary>The selected lines as one rectangle in board units (null when none).</summary>
    public Rect? SelectionBounds()
    {
        Rect? all = null;
        foreach (var s in Strokes ?? [])
        {
            if (!SelectedIds.Contains(s.Id)) continue;
            var b = EntryOf(s).Bounds;
            all = all is null ? b : all.Value.Union(b);
        }
        return all;
    }

    // ── bounds and lookup ───────────────────────────────────────────────────────

    private static Entry Make(PlanStroke s)
    {
        var pts = PlanInkCodec.Decode(s.Points);
        var w = Math.Max(0.05, s.Width);
        return new Entry { Shape = InkShapes.Build(pts, w, s.Highlighter), Bounds = InkShapes.Bounds(pts, w, s.Highlighter) };
    }

    private Entry EntryOf(PlanStroke s)
    {
        if (!_cache.TryGetValue(s, out var e)) _cache[s] = e = Make(s);
        return e;
    }

    public Rect BoundsOf(PlanStroke s) => EntryOf(s).Bounds;

    /// <summary>Everything drawn, as one rectangle in board units (empty when nothing is).</summary>
    public Rect? AllBounds()
    {
        Rect? all = null;
        foreach (var s in Strokes ?? [])
        {
            var b = EntryOf(s).Bounds;
            all = all is null ? b : all.Value.Union(b);
        }
        return all;
    }

    // ── drawing ─────────────────────────────────────────────────────────────────

    private Color TextInk =>
        this.TryFindResource("TextPrimaryBrush", ActualThemeVariant, out var v) && v is ISolidColorBrush b
            ? b.Color
            : Color.FromRgb(0xEC, 0xEA, 0xE4);

    private IBrush BrushFor(string? hex, bool highlighter)
    {
        var text = TextInk;
        if (text != _text) { _brushes.Clear(); _text = text; }
        var key = (hex?.ToUpperInvariant(), highlighter);
        if (_brushes.TryGetValue(key, out var b)) return b;
        var c = text;
        if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var parsed)) c = parsed;
        return _brushes[key] = new SolidColorBrush(Color.FromArgb(highlighter ? (byte)128 : (byte)255, c.R, c.G, c.B));
    }

    public override void Render(DrawingContext context)
    {
        var view = new Rect(-_panX / _zoom, -_panY / _zoom, Bounds.Width / _zoom, Bounds.Height / _zoom);
        if (!Hidden && Strokes is { Count: > 0 } strokes)
        {
            using (context.PushTransform(new Matrix(_zoom, 0, 0, _zoom, _panX, _panY)))
            {
                foreach (var highlighters in new[] { true, false })
                    foreach (var s in strokes)
                    {
                        if (s.Highlighter != highlighters) continue;
                        var e = EntryOf(s);
                        if (!e.Bounds.Intersects(view)) continue;
                        if (Shift != default && SelectedIds.Contains(s.Id))
                        {
                            using (context.PushTransform(Matrix.CreateTranslation(Shift.X, Shift.Y)))
                                context.DrawGeometry(BrushFor(s.Color, s.Highlighter), null, e.Shape);
                            continue;
                        }
                        context.DrawGeometry(BrushFor(s.Color, s.Highlighter), null, e.Shape);
                    }
            }
        }
        if (SelectedIds.Count > 0 && SelectionBounds() is { } sel)
        {
            var accent = this.TryFindResource("AccentBrush", ActualThemeVariant, out var av) && av is IBrush ab ? ab : Brushes.DodgerBlue;
            var box = sel.Translate(Shift).Inflate(6 / _zoom);
            var tl = new Point(box.X * _zoom + _panX, box.Y * _zoom + _panY);
            context.DrawRectangle(null, new Pen(accent, 1.2, new DashStyle(new double[] { 4, 3 }, 0)),
                new Rect(tl, new Size(box.Width * _zoom, box.Height * _zoom)));
        }
        if (Lasso is { Count: > 1 } lasso)
        {
            var accent = this.TryFindResource("AccentTextBrush", ActualThemeVariant, out var lv) && lv is IBrush lb ? lb : Brushes.DodgerBlue;
            var pen = new Pen(accent, 1.5, new DashStyle(new double[] { 4, 3 }, 0));
            for (var i = 1; i < lasso.Count; i++)
                context.DrawLine(pen, new Point(lasso[i - 1].X * _zoom + _panX, lasso[i - 1].Y * _zoom + _panY),
                    new Point(lasso[i].X * _zoom + _panX, lasso[i].Y * _zoom + _panY));
        }
        if (_wet is { Count: > 0 } wet)
        {
            using (context.PushTransform(new Matrix(_zoom, 0, 0, _zoom, _panX, _panY)))
                context.DrawGeometry(BrushFor(_wetColor, _wetHighlighter), null,
                    InkShapes.Build(wet, _wetWidth, _wetHighlighter, smooth: false));
        }
        if (_dot is { } dot && _wet is null)
            context.DrawEllipse(BrushFor(_dotColor, _dotHighlighter), null, dot, _dotPx / 2, _dotPx / 2);
        if (_ring is { } ring)
        {
            var edge = this.TryFindResource("TextPrimaryBrush", ActualThemeVariant, out var v) && v is IBrush eb ? eb : Brushes.White;
            context.DrawEllipse(null, new Pen(edge, 1.2), ring, _ringPx / 2, _ringPx / 2);
        }
    }
}
