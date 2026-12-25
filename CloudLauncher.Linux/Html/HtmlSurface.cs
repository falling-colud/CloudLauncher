// Draws a description page and answers the mouse on it: links, spoilers, text to select and copy.
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CloudLauncher.Services;

namespace CloudLauncher.Html;

internal class HtmlSurface : Control
{
    /// <summary>A place in the page's text.</summary>
    protected readonly record struct Spot(int Words, int Index) : IComparable<Spot>
    {
        public int CompareTo(Spot other) => Words != other.Words ? Words.CompareTo(other.Words) : Index.CompareTo(other.Index);
    }

    private static readonly Cursor Hand = new(StandardCursorType.Hand), Beam = new(StandardCursorType.Ibeam);

    private HtmlPage? _page;
    private List<Item> _items = [];
    private double _laidWidth = -1;
    private readonly Dictionary<HtmlNode, PictureView> _pictures = [];
    private readonly Dictionary<HtmlNode, double> _sideways = [];
    private HashSet<WebPicture> _watched = [];

    /// <summary>All text of the page, in reading order.</summary>
    protected List<Words> Texts { get; private set; } = [];
    protected Spot Anchor, Focus;
    private bool _selecting;
    private HtmlNode? _overLink;
    private object? _tip;
    private Scroller? _dragged;
    private double _dragFrom;

    /// <summary>A link was clicked: its address as written.</summary>
    public event Action<string>? LinkClicked;

    public HtmlSurface()
    {
        Focusable = true;
        ClipToBounds = true;
        FocusAdorner = null;
        Cursor = Beam;
    }

    public HtmlPage? Page
    {
        get => _page;
        set
        {
            _page = value;
            _overLink = null;
            _sideways.Clear();
            Anchor = Focus = default;
            Relayout();
        }
    }

    public void Relayout()
    {
        _laidWidth = -1;
        InvalidateMeasure();
        InvalidateVisual();
    }

    // ── layout ───────────────────────────────────────────────────────────────

    private double _height;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 600;
        if (_page is null) return default;
        if (Math.Abs(width - _laidWidth) > 0.5) Lay(width);
        return new Size(width, _height);
    }

    private void Lay(double width)
    {
        _laidWidth = width;
        _page!.Pictures.Clear();
        (_items, _height) = Flow.Lay(_page, width);
        Texts = [.. Flatten(_items).OfType<Words>()];
        Clamp(ref Anchor);
        Clamp(ref Focus);

        foreach (var picture in _watched.Except(_page.Pictures)) picture.Changed -= OnPicture;
        foreach (var picture in _page.Pictures.Except(_watched)) picture.Changed += OnPicture;
        _watched = [.. _page.Pictures];

        var shown = new HashSet<HtmlNode>();
        foreach (var (node, source, rect, css) in Placed())
        {
            shown.Add(node);
            if (!_pictures.TryGetValue(node, out var view)) { _pictures[node] = view = new PictureView(); VisualChildren.Add(view); LogicalChildren.Add(view); }
            view.Show(source, rect, css.Radius);
        }
        foreach (var gone in _pictures.Keys.Where(k => !shown.Contains(k)).ToArray())
        {
            VisualChildren.Remove(_pictures[gone]);
            LogicalChildren.Remove(_pictures[gone]);
            _pictures.Remove(gone);
        }
        AfterLayout();
        InvalidateVisual();
    }

    protected virtual void AfterLayout() { }

    private void Clamp(ref Spot spot)
    {
        var words = Math.Clamp(spot.Words, 0, Math.Max(0, Texts.Count - 1));
        spot = Texts.Count == 0 ? default : new Spot(words, Math.Clamp(spot.Index, 0, Texts[words].Text.Length));
    }

    private static IEnumerable<Item> Flatten(IEnumerable<Item> items)
    {
        foreach (var item in items)
        {
            yield return item;
            if (item is Scroller s) foreach (var inner in s.Inside) yield return inner;
        }
    }

    /// <summary>Every picture and where it goes: blocks of their own, and those standing in a line of text.</summary>
    private IEnumerable<(HtmlNode Node, WebPicture Source, Rect Rect, Css Css)> Placed()
    {
        foreach (var item in Flatten(_items))
        {
            if (item is Picture p) yield return (p.Node!, p.Source, p.Bounds, p.Css);
            if (item is not Words words) continue;
            foreach (var run in words.Runs)
            {
                if (run.Drawn is not Room { Size: { Height: > 0 } size } || WebPicture.For(run.Node["src"]) is not { } source) continue;
                foreach (var (line, rect) in words.RectsOf(run.Start, run.End).Take(1))
                    yield return (run.Node, source, new Rect(rect.X, words.Bounds.Y + line.Top + line.Base - size.Height, size.Width, size.Height), run.Css);
            }
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var view in _pictures.Values) view.Arrange(view.Place);
        return finalSize;
    }

    private void OnPicture(WebPicture picture)
    {
        // A frame of a moving picture changes nothing around it; one that has just arrived may need its room.
        if (picture.Placed) { foreach (var view in _pictures.Values) if (view.Source == picture) view.InvalidateVisual(); return; }
        picture.Placed = true;
        Relayout();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        foreach (var picture in _watched) picture.Changed -= OnPicture;
        _watched = [];
        _laidWidth = -1;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>One picture on the page. It is a control of its own so that a moving one does not draw the whole page again.</summary>
    private sealed class PictureView : Control
    {
        private CornerRadius _radius;
        private bool _watching;
        public WebPicture? Source { get; private set; }
        public Rect Place { get; private set; }

        public PictureView() => IsHitTestVisible = false;

        public void Show(WebPicture source, Rect place, CornerRadius radius)
        {
            if (source != Source) { Watch(false); Source = source; if (this.IsAttachedToVisualTree()) Watch(true); }
            (Place, _radius) = (place, radius);
            InvalidateArrange();
            InvalidateVisual();
        }

        private void Watch(bool now) { if (_watching == now) return; _watching = now; Source?.Watched(now); }
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); EffectiveViewportChanged += OnViewport; Watch(true); }
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { base.OnDetachedFromVisualTree(e); EffectiveViewportChanged -= OnViewport; Watch(false); }
        private void OnViewport(object? sender, Avalonia.Layout.EffectiveViewportChangedEventArgs e) => Watch(e.EffectiveViewport.Intersects(new Rect(Bounds.Size)));

        protected override Size MeasureOverride(Size availableSize) => Place.Size;

        public override void Render(DrawingContext context)
        {
            var rect = new Rect(Bounds.Size);
            if (Source is null || rect.Width <= 0 || rect.Height <= 0) return;
            using (context.PushClip(new RoundedRect(rect, _radius))) Source.Draw(context, rect);
        }
    }

    // ── drawing ──────────────────────────────────────────────────────────────

    public override void Render(DrawingContext context)
    {
        // The whole surface takes the mouse, not just the letters.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        if (_page is null) return;
        var words = 0;
        foreach (var item in _items) Paint(context, item, ref words);
    }

    private void Paint(DrawingContext g, Item item, ref int words)
    {
        switch (item)
        {
            case Plate plate: Paint(g, plate.Css, plate.Bounds); break;
            case Words text: Paint(g, text, words++); break;
            case Bullet { Number: { } number } bullet: number.Draw(g, bullet.Bounds.Position); break;
            case Bullet bullet:
                var dot = bullet.Bounds;
                if (bullet.Kind == "square") g.DrawRectangle(bullet.Brush, null, dot);
                else if (bullet.Kind == "circle") g.DrawEllipse(null, new Pen(bullet.Brush), dot.Deflate(0.5));
                else g.DrawEllipse(bullet.Brush, null, dot);
                break;
            case Tick tick:
                var pen = new Pen(tick.Brush, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                Point At(double x, double y) => new(tick.Bounds.X + tick.Bounds.Width * x, tick.Bounds.Y + tick.Bounds.Height * y);
                g.DrawLine(pen, At(0.24, 0.54), At(0.42, 0.72));
                g.DrawLine(pen, At(0.42, 0.72), At(0.76, 0.30));
                break;
            case Scroller scroller:
                var offset = OffsetOf(scroller);
                using (g.PushClip(scroller.Bounds)) using (g.PushTransform(Matrix.CreateTranslation(-offset, 0)))
                    foreach (var inner in scroller.Inside) Paint(g, inner, ref words);
                g.DrawRectangle(Flow.BrushOf(Color.FromArgb(0x30, 0x80, 0x80, 0x80)), null, new RoundedRect(TrackOf(scroller), 3));
                g.DrawRectangle(Flow.BrushOf(Color.FromArgb(0x90, 0x80, 0x80, 0x80)), null, new RoundedRect(ThumbOf(scroller), 3));
                break;
        }
    }

    private double Snap(double v) => TopLevel.GetTopLevel(this)?.RenderScaling is { } s ? Math.Round(v * s) / s : Math.Round(v);

    private void Paint(DrawingContext g, Css css, Rect r)
    {
        var (left, top) = (Snap(r.X), Snap(r.Y));
        r = new Rect(left, top, Math.Max(0, Snap(r.Right) - left), Math.Max(0, Snap(r.Bottom) - top));
        var b = css.Border;
        var even = b.Any && b.Top == b.Right && b.Top == b.Bottom && b.Top == b.Left && css.BorderColors.All(c => c == css.BorderColors[0]);
        var back = css.Background is { A: > 0 } color ? Flow.BrushOf(color) : null;
        if (even)
        {
            var half = b.Top / 2;
            static double Less(double radius, double by) => Math.Max(0, radius - by);
            g.DrawRectangle(back, new Pen(Flow.BrushOf(css.BorderColors[0]), b.Top),
                new RoundedRect(r.Deflate(half), Less(css.Radius.TopLeft, half), Less(css.Radius.TopRight, half), Less(css.Radius.BottomRight, half), Less(css.Radius.BottomLeft, half)));
            return;
        }
        if (back is not null) g.DrawRectangle(back, null, new RoundedRect(r, css.Radius));
        if (b.Top > 0) g.DrawRectangle(Flow.BrushOf(css.BorderColors[0]), null, r.WithHeight(b.Top));
        if (b.Right > 0) g.DrawRectangle(Flow.BrushOf(css.BorderColors[1]), null, new Rect(r.Right - b.Right, r.Y, b.Right, r.Height));
        if (b.Bottom > 0) g.DrawRectangle(Flow.BrushOf(css.BorderColors[2]), null, new Rect(r.X, r.Bottom - b.Bottom, r.Width, b.Bottom));
        if (b.Left > 0) g.DrawRectangle(Flow.BrushOf(css.BorderColors[3]), null, r.WithWidth(b.Left));
    }

    private void Paint(DrawingContext g, Words words, int index)
    {
        foreach (var (start, end, css) in words.Plates)
        {
            var (ascent, descent) = _page!.MetricsOf(css);
            foreach (var part in words.RectsOf(start, end).GroupBy(p => p.Line))
            {
                var stands = words.Bounds.Y + part.Key.Top + part.Key.Base;
                var all = part.Select(p => p.Rect).Aggregate((a, c) => a.Union(c));
                var (up, down) = (ascent + css.Padding.Top + css.Border.Top, descent + css.Padding.Bottom + css.Border.Bottom);
                Paint(g, css, new Rect(all.X, stands - up, all.Width, up + down));
            }
        }
        var (from, to) = Selected(index);
        if (from < to)
            foreach (var (_, rect) in words.RectsOf(from, to)) g.DrawRectangle(Flow.BrushOf(_page!.Selection), null, new Rect(rect.X, Snap(rect.Y), rect.Width, Snap(rect.Bottom) - Snap(rect.Y)));
        foreach (var line in words.Lines)
        {
            var x = words.Bounds.X + line.Text.Start;
            var y = Snap(words.Bounds.Y + line.Top + line.Base);
            foreach (var run in line.Text.TextRuns)
            {
                if (run is not DrawableTextRun drawn) continue;
                var raise = drawn.Properties?.BaselineAlignment switch
                {
                    BaselineAlignment.Superscript => drawn.Properties.FontRenderingEmSize * 1.2 / 3 + 1, BaselineAlignment.Subscript => -(drawn.Properties.FontRenderingEmSize * 1.2 / 5 + 1), _ => 0
                };
                drawn.Draw(g, new Point(x, y - drawn.Baseline - raise));
                x += drawn.Size.Width;
            }
        }
        if (_overLink is not null && _page!.Hovered(_overLink).Underline)
            foreach (var run in words.Runs.Where(r => r.Link == _overLink && r.Drawn is null))
                foreach (var (line, rect) in words.RectsOf(run.Start, run.End))
                {
                    var m = run.Css.Typeface.GlyphTypeface.Metrics;
                    var scale = run.Css.FontSize / m.DesignEmHeight;
                    var thick = Math.Max(1, Math.Round(Math.Abs(m.UnderlineThickness) * scale));
                    var y = Snap(words.Bounds.Y + line.Top + line.Base) + Math.Max(1, Math.Round(Math.Abs(m.UnderlinePosition) * scale));
                    g.DrawRectangle(_page.BrushOf(_overLink), null, new Rect(rect.X, y, rect.Width, thick));
                }
    }

    // ── the bar under a wide code block ──────────────────────────────────────

    private double OffsetOf(Scroller s) => Math.Clamp(_sideways.GetValueOrDefault(s.Owner), 0, Math.Max(0, s.Full - s.Bounds.Width));
    private static Rect TrackOf(Scroller s) => new(s.Bounds.X, s.Bounds.Bottom - 7, s.Bounds.Width, 6);
    private Rect ThumbOf(Scroller s)
    {
        var track = TrackOf(s);
        var wide = Math.Max(24, track.Width * s.Bounds.Width / s.Full);
        return new Rect(track.X + (track.Width - wide) * OffsetOf(s) / Math.Max(1, s.Full - s.Bounds.Width), track.Y, wide, track.Height);
    }

    private void Slide(Scroller s, double to)
    {
        _sideways[s.Owner] = Math.Clamp(to, 0, Math.Max(0, s.Full - s.Bounds.Width));
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var sideways = e.Delta.X != 0 ? e.Delta.X : e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? e.Delta.Y : 0;
        if (sideways != 0 && _items.OfType<Scroller>().FirstOrDefault(s => s.Bounds.Contains(e.GetPosition(this))) is { } scroller)
        {
            Slide(scroller, OffsetOf(scroller) - sideways * 60);
            e.Handled = true;
        }
        base.OnPointerWheelChanged(e);
    }

    // ── what is under the mouse ──────────────────────────────────────────────

    private Point Inside(Words words, Point p) => words.Within is { } s ? p.WithX(p.X + OffsetOf(s)) : p;

    private (HtmlNode? Link, HtmlNode? Node, Area? Area) Under(Point p)
    {
        var area = _items.OfType<Area>().LastOrDefault(a => a.Bounds.Contains(p));
        foreach (var item in Flatten(_items).Reverse())
        {
            if (item is Picture picture && picture.Bounds.Contains(p)) return (picture.Link, picture.Node, area);
            if (item is not Words words || !words.Bounds.Contains(Inside(words, p)) || (words.Within is { } s && !s.Bounds.Contains(p))) continue;
            if (words.RunUnder(Inside(words, p)) is { } run) return (run.Link, run.Node, area);
        }
        return (null, null, area);
    }

    private Spot Nearest(Point p)
    {
        if (Texts.Count == 0) return default;
        var best = -1;
        var distance = double.MaxValue;
        for (var i = 0; i < Texts.Count; i++)
        {
            var b = Texts[i].Bounds;
            var q = Inside(Texts[i], p);
            var dy = q.Y < b.Y ? b.Y - q.Y : q.Y > b.Bottom ? q.Y - b.Bottom : 0;
            var dx = q.X < b.X ? b.X - q.X : q.X > b.Right ? q.X - b.Right : 0;
            var d = dy * 1000 + dx;
            if (d < distance) (best, distance) = (i, d);
        }
        var words = Texts[best];
        var at = Inside(words, p);
        if (at.Y < words.Bounds.Y) return new Spot(best, 0);
        return at.Y > words.Bounds.Bottom ? new Spot(best, words.Text.Length) : new Spot(best, words.IndexAt(at));
    }

    private void Hover(Point? p)
    {
        var (link, node, area) = p is { } at ? Under(at) : default;
        Cursor = link is not null || area is not null ? Hand : node is not null || p is null ? Beam : null;
        if (link != _overLink)
        {
            if (_overLink is not null && _page is not null) _page.BrushOf(_overLink).Color = _page.StyleOf(_overLink).Color;
            _overLink = link;
            if (link is not null) _page!.BrushOf(link).Color = _page.Hovered(link).Color;
            InvalidateVisual();
        }
        var tip = node?.Closest(n => n["title"] is { Length: > 0 })?["title"];
        if (Equals(tip, _tip)) return;
        _tip = tip;
        ToolTip.SetIsOpen(this, false);
        ToolTip.SetTip(this, tip);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_dragged is { } bar)
        {
            var track = TrackOf(bar);
            Slide(bar, _dragFrom + (p.X - _pressedAt.X) * (bar.Full - bar.Bounds.Width) / Math.Max(1, track.Width - ThumbOf(bar).Width));
            return;
        }
        if (!_selecting) { Hover(p); return; }
        Focus = Nearest(p);
        InvalidateVisual();
        SelectionMoved();
        // Past the edge of what is visible the page follows the mouse.
        if (this.FindAncestorOfType<ScrollViewer>() is { } view && e.GetPosition(view) is var q && (q.Y < 0 || q.Y > view.Bounds.Height))
            view.Offset = view.Offset.WithY(Math.Clamp(view.Offset.Y + (q.Y < 0 ? Math.Max(-40, q.Y) : Math.Min(40, q.Y - view.Bounds.Height)), 0, Math.Max(0, view.Extent.Height - view.Viewport.Height)));
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); if (!_selecting) Hover(null); }

    private Point _pressedAt;
    private HtmlNode? _pressedLink;
    private Area? _pressedArea;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        var point = e.GetCurrentPoint(this).Properties;
        var (link, node, area) = Under(p);
        (_pressedAt, _pressedLink, _pressedArea) = (p, link, area);
        if (point.IsMiddleButtonPressed && link?["href"] is { } middle) { LinkClicked?.Invoke(middle); e.Handled = true; return; }
        if (!point.IsLeftButtonPressed) return;
        Focus();
        if (_items.OfType<Scroller>().FirstOrDefault(s => TrackOf(s).Inflate(new Thickness(0, 3)).Contains(p)) is { } bar)
        {
            _dragged = bar;
            if (!ThumbOf(bar).Contains(p.WithY(ThumbOf(bar).Center.Y))) Slide(bar, (p.X - bar.Bounds.X) / bar.Bounds.Width * bar.Full - bar.Bounds.Width / 2);
            _dragFrom = OffsetOf(bar);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (Pressed(e, p, node)) { e.Handled = true; return; }
        var at = Nearest(p);
        if (e.ClickCount == 1 || Texts.Count == 0)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Focus = at;
            else Anchor = Focus = at;
            _selecting = area is null || CanWrite;
        }
        else if (e.ClickCount == 2) (Anchor, Focus) = WordAt(at);
        else (Anchor, Focus) = (new Spot(at.Words, 0), new Spot(at.Words, Texts[at.Words].Text.Length));
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
        SelectionMoved();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var (wasBar, link, area) = (_dragged is not null, _pressedLink, _pressedArea);
        (_selecting, _dragged, _pressedLink, _pressedArea) = (false, null, null, null);
        e.Pointer.Capture(null);
        var p = e.GetPosition(this);
        if (wasBar || e.InitialPressMouseButton != MouseButton.Left || Math.Abs(p.X - _pressedAt.X) + Math.Abs(p.Y - _pressedAt.Y) > 6) return;
        var now = Under(p);
        if (link is not null && now.Link == link && link["href"] is { } address) { if (!CanWrite || e.KeyModifiers.HasFlag(KeyModifiers.Control)) LinkClicked?.Invoke(address); }
        else if (area is not null && now.Area?.Node == area.Node && !CanWrite && _page!.Press(area.Node!)) Relayout();
    }

    /// <summary>Whether this surface is being written on: links and spoilers then take the caret, not the click.</summary>
    protected virtual bool CanWrite => false;
    /// <summary>First refusal of a press, for the editor.</summary>
    protected virtual bool Pressed(PointerPressedEventArgs e, Point p, HtmlNode? node) => false;
    protected virtual void SelectionMoved() { }

    // ── selection ────────────────────────────────────────────────────────────

    protected (Spot From, Spot To) Range => Anchor.CompareTo(Focus) <= 0 ? (Anchor, Focus) : (Focus, Anchor);
    protected bool HasSelection => Anchor != Focus;

    private (int From, int To) Selected(int words)
    {
        var (from, to) = Range;
        if (from == to || words < from.Words || words > to.Words) return (0, 0);
        return (words == from.Words ? from.Index : 0, words == to.Words ? to.Index : Texts[words].Text.Length);
    }

    private (Spot, Spot) WordAt(Spot at)
    {
        var text = Texts[at.Words].Text;
        if (text.Length == 0) return (at, at);
        static int Kind(char c) => char.IsLetterOrDigit(c) || c is '_' or '\'' ? 0 : char.IsWhiteSpace(c) ? 1 : 2;
        var i = Math.Min(at.Index, text.Length - 1);
        if (i > 0 && at.Index == i && Kind(text[i]) == 1 && Kind(text[i - 1]) == 0) i--;
        var kind = Kind(text[i]);
        var (from, to) = (i, i + 1);
        while (from > 0 && Kind(text[from - 1]) == kind) from--;
        while (to < text.Length && Kind(text[to]) == kind) to++;
        return (new Spot(at.Words, from), new Spot(at.Words, to));
    }

    public string SelectedText()
    {
        var sb = new StringBuilder();
        var (from, to) = Range;
        for (var i = from.Words; i <= to.Words && i < Texts.Count; i++)
        {
            var (a, b) = Selected(i);
            if (i > from.Words) sb.Append(Between(Texts[i - 1], Texts[i]));
            if (a < b) sb.Append(Texts[i].Text, a, b - a);
        }
        return sb.ToString().Replace("\uFFFC", "").Replace("\u200B", "").Replace('\u00a0', ' ');
    }

    /// <summary>Cells of a row are copied with a tab between them, paragraphs with an empty line.</summary>
    private static string Between(Words before, Words after)
    {
        static HtmlNode? Row(Words w) => w.Node?.Closest(n => n.Tag == "tr");
        static bool Paragraph(Words w) => w.Node?.Closest(n => n.Tag is "p" or "h1" or "h2" or "h3" or "h4" or "li" or "td" or "th") is { Tag: "p" or "h1" or "h2" or "h3" or "h4" };
        if (Row(before) is { } row && row == Row(after)) return "\t";
        return Paragraph(before) || Paragraph(after) ? "\n\n" : "\n";
    }

    public void SelectAll()
    {
        if (Texts.Count == 0) return;
        (Anchor, Focus) = (default, new Spot(Texts.Count - 1, Texts[^1].Text.Length));
        InvalidateVisual();
        SelectionMoved();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.C)
        {
            if (HasSelection) ClipboardHelper.TrySetText(SelectedText());
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.A) { SelectAll(); e.Handled = true; }
    }

    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }

    /// <summary>Where the element with that id or name starts, for a link within the page.</summary>
    public double? TopOf(string id)
    {
        if (_page?.Body.All().FirstOrDefault(n => n["id"] == id || (n.Tag == "a" && n["name"] == id)) is not { } target) return null;
        var inside = target.All().ToHashSet();
        return Flatten(_items).FirstOrDefault(i => i.Node is { } n && inside.Contains(n)) is { } item ? item.Bounds.Y : null;
    }
}
