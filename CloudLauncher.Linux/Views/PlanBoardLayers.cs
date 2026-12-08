using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace CloudLauncher.Views;

/// <summary>The ruled backdrop of a planning board, drawn in screen space: every line one pixel wide on a
/// whole pixel at any zoom, every fourth a shade stronger, and the minor lines fading out as cells shrink
/// before they get dense enough to shimmer.</summary>
internal sealed class PlanGridLayer : Control
{
    private const double MinorAlpha = 0.11, MajorAlpha = 0.2;
    private double _panX, _panY, _zoom = 1;
    private bool _on = true;

    public double Cell { get; set; } = 24;
    public int MajorEvery { get; set; } = 4;

    public PlanGridLayer() => IsHitTestVisible = false;

    public void Follow(double panX, double panY, double zoom, bool on)
    {
        _panX = panX;
        _panY = panY;
        _zoom = Math.Max(0.05, zoom);
        _on = on;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (!_on || Bounds.Width <= 0) return;
        var ink = this.TryFindResource("TextTertiaryBrush", ActualThemeVariant, out var v) && v is ISolidColorBrush b
            ? b.Color
            : Color.FromRgb(0x8A, 0x94, 0xA6);
        var cell = Cell * _zoom;
        var minorFade = Math.Clamp((cell - 6) / 8, 0, 1);
        var minor = new Pen(new SolidColorBrush(Color.FromArgb((byte)Math.Round(MinorAlpha * minorFade * 255), ink.R, ink.G, ink.B)), 1);
        var major = new Pen(new SolidColorBrush(Color.FromArgb((byte)Math.Round(MajorAlpha * 255), ink.R, ink.G, ink.B)), 1);

        // Line k is at k cells from the board's origin, which sits on a major line.
        var first = (int)Math.Floor(-_panX / cell);
        for (var k = first; k * cell + _panX <= Bounds.Width; k++)
        {
            var isMajor = ((k % MajorEvery) + MajorEvery) % MajorEvery == 0;
            if (!isMajor && minorFade <= 0) continue;
            var x = Math.Floor(k * cell + _panX) + 0.5;
            context.DrawLine(isMajor ? major : minor, new Point(x, 0), new Point(x, Bounds.Height));
        }
        first = (int)Math.Floor(-_panY / cell);
        for (var k = first; k * cell + _panY <= Bounds.Height; k++)
        {
            var isMajor = ((k % MajorEvery) + MajorEvery) % MajorEvery == 0;
            if (!isMajor && minorFade <= 0) continue;
            var y = Math.Floor(k * cell + _panY) + 0.5;
            context.DrawLine(isMajor ? major : minor, new Point(0, y), new Point(Bounds.Width, y));
        }
    }
}

/// <summary>Every link of a board: its line and arrowhead, in board units (the layer sits in the board's
/// canvas, under the cards and over the sections).</summary>
internal sealed class PlanEdgeLayer : Control
{
    private readonly List<(Geometry Shape, IBrush? Fill, IPen? Pen)> _items = new();

    public PlanEdgeLayer()
    {
        IsHitTestVisible = false;
        Width = 1;
        Height = 1;
    }

    public void SetItems(IEnumerable<(Geometry, IBrush?, IPen?)> items)
    {
        _items.Clear();
        _items.AddRange(items);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        foreach (var (shape, fill, pen) in _items) context.DrawGeometry(fill, pen, shape);
    }
}

/// <summary>A selected card's marquee while shift-dragging, and the pending arrow's dashed line, in board
/// units.</summary>
internal sealed class PlanOverlayLayer : Control
{
    public Rect? Marquee { get; private set; }
    public (Point From, Point To)? Preview { get; private set; }
    private Geometry? _linkShape;
    private Point? _dot, _marker;
    private double _dotSize, _markerSize;

    /// <summary>The dashed arrow being dragged out, shaped like the final one.</summary>
    public void SetLink(Geometry? shape) { _linkShape = shape; InvalidateVisual(); }

    /// <summary>The connector dot on a hovered card's edge (centre and diameter, board units).</summary>
    public void SetDot(Point? centre, double size) { _dot = centre; _dotSize = size; InvalidateVisual(); }

    /// <summary>Where an arrow end would pin on a card's outline.</summary>
    public void SetMarker(Point? centre, double size) { _marker = centre; _markerSize = size; InvalidateVisual(); }

    public PlanOverlayLayer()
    {
        IsHitTestVisible = false;
        Width = 1;
        Height = 1;
    }

    public void Set(Rect? marquee, (Point, Point)? preview)
    {
        Marquee = marquee;
        Preview = preview;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var accent = this.TryFindResource("AccentBrush", ActualThemeVariant, out var v) && v is ISolidColorBrush b
            ? b.Color
            : Color.FromRgb(0x5B, 0x9D, 0xF9);
        if (Marquee is { } m)
            context.DrawRectangle(new SolidColorBrush(accent, 0.12), new Pen(new SolidColorBrush(accent), 1), m);
        if (Preview is { } p)
            context.DrawLine(new Pen(new SolidColorBrush(accent), 1.8, new DashStyle(new double[] { 5, 4 }, 0)), p.From, p.To);
        var dashed = new Pen(new SolidColorBrush(accent), 1.8, new DashStyle(new double[] { 5, 4 }, 0));
        if (_linkShape is not null) context.DrawGeometry(null, dashed, _linkShape);
        var halo = this.TryFindResource("Surface1Brush", ActualThemeVariant, out var hv) && hv is IBrush hb ? hb : Brushes.Black;
        if (_dot is { } d) context.DrawEllipse(new SolidColorBrush(accent), new Pen(halo, _dotSize / 6.5), d, _dotSize / 2, _dotSize / 2);
        if (_marker is { } mk) context.DrawEllipse(new SolidColorBrush(accent), new Pen(halo, _markerSize / 5.5), mk, _markerSize / 2, _markerSize / 2);
    }
}
