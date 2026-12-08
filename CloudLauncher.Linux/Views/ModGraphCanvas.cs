using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The zoomable, pannable canvas of the dependency graph (the Windows launcher's ModGraphView): the
/// installed mods laid out clustered by category (grid boxes), by dependency layer (barycenter ordered),
/// as dependency circles (each library in the middle of a wheel of the mods that need it), or as a free
/// custom layout whose node positions are saved to the pack. Dependency edges are curved, arrow-headed
/// links behind the nodes.
/// </summary>
/// <remarks>
/// One control draws everything and hit-tests by hand, instead of an element per node: only what is on
/// screen is drawn, so a big pack costs no more to pan than a small one. The layouts are in
/// ModGraphCanvas.Layout.cs, the pointer handling in ModGraphCanvas.Input.cs.
/// </remarks>
public sealed partial class ModGraphCanvas : Control
{
    internal const double NodeW = 184;
    internal const double NodeH = 58;
    private const double HGap = 30;
    private const double VGap = 22;
    private const double Origin = 24;
    private const double HeaderH = 28;
    private const double InnerPad = 12;

    /// <summary>Horizontal space between two content-size bands inside a category cluster, with the
    /// dividing rule down the middle of it.</summary>
    private const double BandDividerGap = 26;

    private const double MinZoom = 0.2, MaxZoom = 3.0;

    private Guid _packId;
    private IReadOnlyList<PackMod> _mods = Array.Empty<PackMod>();
    private Func<Action?, ModOptionsContext>? _ctx;
    private Action? _onEdited;
    private ModGraph? _graph;

    private readonly List<GNode> _nodes = new();
    private readonly Dictionary<PackMod, GNode> _byMod = new();
    private readonly List<GCluster> _clusters = new();
    private readonly List<GWheel> _wheels = new();
    private readonly List<GBox> _boxes = new();
    private List<GEdge> _edges = new();

    private double _contentW, _contentH;
    private double _zoom = 1, _panX, _panY;
    private bool _userInteracted;
    private bool _everLaidOut;
    private string _find = "";
    private GraphTheme? _theme;

    /// <summary>The status line text changed.</summary>
    public event Action<string>? StatusChanged;

    /// <summary>The hint under the toolbar changed (it depends on the layout mode).</summary>
    public event Action<string>? HintChanged;

    /// <summary>The Collapse all button should be shown or relabelled.</summary>
    public event Action? ToolbarStateChanged;

    private ModClusterMode _mode = ModClusterMode.Category;
    private bool _showLines = true;

    public ModClusterMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            Relayout(refit: true);
        }
    }

    public bool ShowLines
    {
        get => _showLines;
        set
        {
            if (_showLines == value) return;
            _showLines = value;
            InvalidateVisual();
        }
    }

    /// <summary>Sets the layout mode and the lines without laying out: the next <see cref="Load"/> does.</summary>
    public void Configure(ModClusterMode mode, bool showLines)
    {
        _mode = mode;
        _showLines = showLines;
    }

    private bool IsCategoryMode => _mode == ModClusterMode.Category;
    private bool IsCirclesMode => _mode == ModClusterMode.Circles;
    private bool IsCustomMode => _mode == ModClusterMode.CustomTree;

    /// <summary>True when the Categories layout is on and at least one category is shown.</summary>
    public bool CanCollapseAll => IsCategoryMode && _mods.Count > 0;

    /// <summary>"Expand all" once every category is folded, otherwise "Collapse all".</summary>
    public string CollapseAllLabel =>
        CategoryKeys().Any(k => !App.State.ModMetadata.IsCategoryCollapsed(_packId, k)) ? "Collapse All" : "Expand All";

    public ModGraphCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Arrow);
        InitInput();
        ActualThemeVariantChanged += (_, _) => { _theme = null; InvalidateVisual(); };
        PropertyChanged += (_, e) =>
        {
            if (e.Property != BoundsProperty) return;
            // Re-fits while the viewport settles its size during the tab transition, until the user moves it.
            TryFit();
        };
    }

    // ── model ────────────────────────────────────────────────────────────────

    private sealed class GNode
    {
        public required PackMod Mod { get; init; }
        public double X, Y;
        public double Thickness = 1;
        public Pen? Pen;
        public IBrush? PenBrush;
        public FormattedText? Name, Version, Initial;
        public Image? Icon;
        public double MarkersX;
        public int Size;
        public bool Note;
        public Rect Rect => new(X, Y, NodeW, NodeH);
    }

    private sealed class GRule
    {
        public double X, Y, H;
    }

    /// <summary>One category cluster, moved as a whole when its header is dragged.</summary>
    private sealed class GCluster
    {
        public string Key = "";
        public double X, Y, W, H;
        public bool Collapsed;
        public int Count;
        public IBrush? Tint;
        public readonly List<GNode> Nodes = new();
        public readonly List<GRule> Dividers = new();
        public FormattedText? Title, CountText;
        public Rect Box => new(X, Y, W, H);
        public Rect Header => new(X, Y, W, HeaderH);
    }

    private sealed class GWheel
    {
        public double Cx, Cy, Radius;
        public bool HasRings;
        public List<double> Rings = new();
    }

    /// <summary>A plain filled box with an optional label (the "No dependencies" block of the circles layout).</summary>
    private sealed class GBox
    {
        public Rect Rect;
        public string? Label;
        public FormattedText? Text;
    }

    private sealed class GEdge
    {
        public required Geometry Line { get; init; }
        public required Geometry Head { get; init; }
        public Rect Bounds;
    }

    // ── theme ────────────────────────────────────────────────────────────────

    /// <summary>The brushes, pens and typefaces every node draws with, resolved once per theme.</summary>
    private sealed class GraphTheme
    {
        public readonly IBrush Surface3, Surface2, TextPrimary, TextSecondary, TextTertiary, Accent, BorderStrong, BorderSubtle, Border;
        public readonly FontFamily Ui, Icon;
        public readonly Pen IconPen, DiscPen, EdgePen, RingPen, AccentPen;
        public readonly IBrush ArrowBrush;
        public readonly FormattedText NoteGlyph;
        private readonly Dictionary<int, IBrush> _priority = new();
        private readonly Dictionary<string, FormattedText> _initials = new(StringComparer.Ordinal);

        public GraphTheme(Control owner)
        {
            IBrush R(string key) =>
                owner.TryFindResource(key, owner.ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;
            Surface3 = R("Surface3Brush");
            Surface2 = R("Surface2Brush");
            TextPrimary = R("TextPrimaryBrush");
            TextSecondary = R("TextSecondaryBrush");
            TextTertiary = R("TextTertiaryBrush");
            Accent = R("AccentBrush");
            BorderStrong = R("BorderStrongBrush");
            BorderSubtle = R("BorderSubtleBrush");
            Border = R("BorderBrush");
            Ui = TextElement.GetFontFamily(owner);
            Icon = owner.TryFindResource("IconFont", owner.ActualThemeVariant, out var f) && f is FontFamily family ? family : Ui;
            IconPen = new Pen(Border, 1);
            DiscPen = new Pen(BorderSubtle, 1);
            EdgePen = new Pen(BorderStrong, 1.5);
            ArrowBrush = TextTertiary;
            RingPen = new Pen(BorderStrong, 1, new DashStyle([4, 6], 0));
            AccentPen = new Pen(Accent, 1);
            NoteGlyph = Text(char.ConvertFromUtf32(0xE70B), Icon, 11, FontWeight.Normal, Accent);
        }

        public IBrush PriorityBrush(int priority)
        {
            if (!PriorityPalette.IsEmphasized(priority)) return BorderStrong;
            if (_priority.TryGetValue(priority, out var b)) return b;
            return _priority[priority] = new SolidColorBrush(ModLook.PriorityColor(priority));
        }

        public FormattedText InitialFor(string initial)
        {
            if (_initials.TryGetValue(initial, out var ft)) return ft;
            return _initials[initial] = Text(initial, Ui, 12, FontWeight.SemiBold, TextSecondary);
        }

        public static FormattedText Text(string text, FontFamily family, double size, FontWeight weight, IBrush brush,
            double maxWidth = double.PositiveInfinity)
        {
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(family, FontStyle.Normal, weight), size, brush);
            if (!double.IsPositiveInfinity(maxWidth))
            {
                ft.MaxTextWidth = Math.Max(1, maxWidth);
                ft.MaxLineCount = 1;
                ft.Trimming = TextTrimming.CharacterEllipsis;
            }
            return ft;
        }
    }

    private GraphTheme T => _theme ??= new GraphTheme(this);

    // ── loading ──────────────────────────────────────────────────────────────

    /// <param name="packId">The instance whose document holds this layout, or
    /// <see cref="ModMetadataService.GlobalScope"/> for the Mods page's "All instances" scope.</param>
    /// <param name="refit">Fit the new layout to the viewport even if this control has drawn before.</param>
    public void Load(Guid packId, IReadOnlyList<PackMod> mods, Func<Action?, ModOptionsContext> ctx, Action? onEdited, bool refit)
    {
        _packId = packId;
        _mods = mods;
        _ctx = ctx;
        _onEdited = onEdited;
        // Fit only the first time we lay this pack out; later data refreshes keep the user's view.
        var first = !_everLaidOut;
        _everLaidOut = true;
        Relayout(first || refit);
    }

    /// <summary>Re-lays the graph out from the mods and the saved positions.</summary>
    public void Relayout(bool refit)
    {
        _nodes.Clear();
        _byMod.Clear();
        _clusters.Clear();
        _wheels.Clear();
        _boxes.Clear();
        _edges = new List<GEdge>();
        _theme = null;
        CancelDrags();

        HintChanged?.Invoke(IsCustomMode
            ? "Drag nodes to arrange · scroll to zoom · drag background to pan"
            : IsCategoryMode
                ? "Drag a category header to move it · right-click it to rename · scroll to zoom"
                : IsCirclesMode
                    ? "Each dependency sits in the middle of the mods that need it · scroll to zoom · drag background to pan"
                    : "Scroll to zoom · drag background to pan");

        if (_mods.Count == 0)
        {
            _contentW = _contentH = 0;
            StatusChanged?.Invoke("No mods to graph.");
            ToolbarStateChanged?.Invoke();
            InvalidateVisual();
            return;
        }

        // Built once, up front: two of the layouts and the edges all use it.
        _graph = ModGraph.Build(_mods);

        var (w, h) = _mode switch
        {
            ModClusterMode.Dependencies => LayoutDependencies(),
            ModClusterMode.Circles => LayoutCircles(),
            ModClusterMode.CustomTree => LayoutCustom(),
            _ => LayoutCategories()
        };
        _contentW = Math.Max(w, 50);
        _contentH = Math.Max(h, 50);

        var links = RebuildEdges();
        StatusChanged?.Invoke($"{_mods.Count} mod(s)" + (links > 0 ? $"  ·  {links} link(s)" : ""));
        ToolbarStateChanged?.Invoke();

        // Only recentre on a full (re)layout, never on a mod edit, so the user's view is kept.
        if (refit) { _userInteracted = false; TryFit(); }
        if (_find.Length > 0) ApplyFind(centerSingle: false);
        InvalidateVisual();
    }

    // ── edges ────────────────────────────────────────────────────────────────

    /// <summary>Redraws every dependency line from the nodes' current places. Returns how many there are.</summary>
    private int RebuildEdges()
    {
        var graph = _graph ??= ModGraph.Build(_mods);
        var edges = new List<GEdge>();
        foreach (var m in _mods)
        {
            if (!_byMod.TryGetValue(m, out var a)) continue;
            foreach (var dep in graph.DependenciesOf(m))
            {
                if (!_byMod.TryGetValue(dep, out var b)) continue;
                // The arrow points from the dependency to the mod that needs it (dep -> dependent).
                if (MakeEdge(b.Rect, a.Rect) is { } edge) edges.Add(edge);
            }
        }
        _edges = edges;
        return edges.Count;
    }

    private static GEdge? MakeEdge(Rect from, Rect to)
    {
        var ca = from.Center;
        var cb = to.Center;
        var start = BorderPoint(from, cb);
        var end = BorderPoint(to, ca);

        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 2) return null; // nodes overlapping; an edge here would just be noise

        double px = -dy, py = dx;
        var pl = Math.Sqrt(px * px + py * py);
        if (pl > 0) { px /= pl; py /= pl; }
        // Straighten short edges (a big bow between close nodes looks bad); bow longer ones gently.
        var offset = len < 90 ? 0 : Math.Min(34, len * 0.14);
        var ctrl = new Point((start.X + end.X) / 2 + px * offset, (start.Y + end.Y) / 2 + py * offset);

        var line = new StreamGeometry();
        using (var c = line.Open())
        {
            c.BeginFigure(start, false);
            c.QuadraticBezierTo(ctrl, end);
            c.EndFigure(false);
        }

        // Small, sleek arrowhead at the target end, scaled down on short edges.
        var arrowLen = Math.Clamp(len * 0.3, 4, 8);
        var arrowW = arrowLen * 0.5;
        double tx = offset == 0 ? dx : end.X - ctrl.X, ty = offset == 0 ? dy : end.Y - ctrl.Y;
        var tl = Math.Sqrt(tx * tx + ty * ty);
        if (tl > 0) { tx /= tl; ty /= tl; }
        var back = new Point(end.X - tx * arrowLen, end.Y - ty * arrowLen);
        double ax = -ty, ay = tx;
        var head = new StreamGeometry();
        using (var c = head.Open())
        {
            c.BeginFigure(end, true);
            c.LineTo(new Point(back.X + ax * arrowW, back.Y + ay * arrowW));
            c.LineTo(new Point(back.X - ax * arrowW, back.Y - ay * arrowW));
            c.EndFigure(true);
        }

        var bounds = new Rect(Math.Min(start.X, Math.Min(end.X, ctrl.X)), Math.Min(start.Y, Math.Min(end.Y, ctrl.Y)), 0, 0)
            .Union(new Rect(Math.Max(start.X, Math.Max(end.X, ctrl.X)), Math.Max(start.Y, Math.Max(end.Y, ctrl.Y)), 0, 0))
            .Inflate(10);
        return new GEdge { Line = line, Head = head, Bounds = bounds };
    }

    private static Point BorderPoint(Rect r, Point toward)
    {
        var c = r.Center;
        double dx = toward.X - c.X, dy = toward.Y - c.Y;
        if (dx == 0 && dy == 0) return c;
        var tx = dx != 0 ? (r.Width / 2 + 2) / Math.Abs(dx) : double.MaxValue;
        var ty = dy != 0 ? (r.Height / 2 + 2) / Math.Abs(dy) : double.MaxValue;
        var t = Math.Min(tx, ty);
        return new Point(c.X + dx * t, c.Y + dy * t);
    }

    // ── drawing ──────────────────────────────────────────────────────────────

    private Rect ViewInCanvas => new(-_panX / _zoom, -_panY / _zoom, Bounds.Width / _zoom, Bounds.Height / _zoom);

    public override void Render(DrawingContext dc)
    {
        // A transparent fill so the empty background takes pointer presses.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        if (_mods.Count == 0 || Bounds.Width < 2) return;

        var t = T;
        var view = ViewInCanvas.Inflate(40);
        using var _ = dc.PushTransform(Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_panX, _panY));

        // Behind everything: the wheel discs and their guide rings, the cluster boxes.
        foreach (var wheel in _wheels)
        {
            var box = new Rect(wheel.Cx - wheel.Radius, wheel.Cy - wheel.Radius, wheel.Radius * 2, wheel.Radius * 2);
            if (!box.Intersects(view)) continue;
            using (dc.PushOpacity(wheel.HasRings ? 0.6 : 0.35))
                dc.DrawEllipse(t.Surface2, t.DiscPen, new Point(wheel.Cx, wheel.Cy), wheel.Radius, wheel.Radius);
            using (dc.PushOpacity(0.5))
                foreach (var ring in wheel.Rings)
                    dc.DrawEllipse(null, t.RingPen, new Point(wheel.Cx, wheel.Cy), ring, ring);
        }
        foreach (var box in _boxes)
        {
            if (!box.Rect.Intersects(view)) continue;
            DrawBox(dc, t, box.Rect);
            if (box.Label is null) continue;
            box.Text ??= GraphTheme.Text(box.Label, t.Ui, 12, FontWeight.SemiBold, t.TextSecondary);
            dc.DrawText(box.Text, new Point(box.Rect.X + InnerPad, box.Rect.Y + 6));
        }
        foreach (var cv in _clusters)
        {
            if (!cv.Box.Intersects(view)) continue;
            DrawBox(dc, t, cv.Box);
            if (cv.Collapsed) continue;
            using (dc.PushOpacity(0.75))
                foreach (var rule in cv.Dividers)
                    dc.DrawRectangle(t.BorderStrong, null, new Rect(rule.X, rule.Y, 1, rule.H));
        }

        // Dependency lines, above the boxes and below the nodes.
        if (_showLines)
        {
            foreach (var edge in _edges)
            {
                if (!edge.Bounds.Intersects(view)) continue;
                using (dc.PushOpacity(0.7)) dc.DrawGeometry(null, t.EdgePen, edge.Line);
                dc.DrawGeometry(t.ArrowBrush, null, edge.Head);
            }
        }

        var finding = _find.Length > 0;
        foreach (var node in _nodes)
        {
            if (!node.Rect.Intersects(view)) continue;
            var hit = finding && Matches(node.Mod);
            var opacity = finding ? (hit ? 1.0 : 0.15) : (node.Mod.Enabled ? 1.0 : 0.45);
            DrawNode(dc, t, node, opacity, hit ? t.Accent : t.PriorityBrush(node.Mod.Priority));
        }

        // Headers last: the grab handle and fold control of each category.
        foreach (var cv in _clusters)
            if (cv.Box.Intersects(view)) DrawHeader(dc, t, cv);
    }

    private static void DrawBox(DrawingContext dc, GraphTheme t, Rect rect)
    {
        using (dc.PushOpacity(0.6))
            dc.DrawRectangle(t.Surface2, new Pen(t.BorderSubtle, 1), rect.Deflate(0.5), 10, 10);
    }

    private void DrawHeader(DrawingContext dc, GraphTheme t, GCluster cv)
    {
        cv.Tint ??= ModLook.BrushOf(App.State.ModMetadata.CategoryColor(_packId, cv.Key)) ?? t.TextSecondary;
        // ▸ when folded, ▾ when open, like every tree in the app.
        var caret = GraphTheme.Text(cv.Collapsed ? "\uE76C" : "\uE70D", t.Icon, 9, FontWeight.Normal, cv.Tint);
        dc.DrawText(caret, new Point(cv.X + InnerPad, cv.Y + (HeaderH - caret.Height) / 2 + 1.5));

        var count = cv.Count > 0 ? cv.Count.ToString() : "";
        cv.CountText ??= GraphTheme.Text(count, t.Ui, 11, FontWeight.Normal, t.TextTertiary);
        var textLeft = InnerPad + 9 + 6;
        var avail = cv.W - textLeft - InnerPad - (count.Length > 0 ? cv.CountText.Width + 6 : 0);
        cv.Title ??= GraphTheme.Text(cv.Key, t.Ui, 12, FontWeight.SemiBold, cv.Tint, avail);
        dc.DrawText(cv.Title, new Point(cv.X + textLeft, cv.Y + (HeaderH - cv.Title.Height) / 2 + 1.5));
        if (count.Length > 0)
            dc.DrawText(cv.CountText, new Point(cv.X + cv.W - InnerPad - cv.CountText.Width, cv.Y + (HeaderH - cv.CountText.Height) / 2 + 1.5));
    }

    private void DrawNode(DrawingContext dc, GraphTheme t, GNode node, double opacity, IBrush stroke)
    {
        EnsureFilled(node, t);
        if (!ReferenceEquals(node.PenBrush, stroke) || node.Pen is null)
        {
            node.PenBrush = stroke;
            node.Pen = new Pen(stroke, node.Thickness);
        }
        var th = node.Thickness;
        var half = th / 2;
        double x = node.X, y = node.Y;
        using var _ = dc.PushOpacity(opacity);
        dc.DrawRectangle(t.Surface3, node.Pen, new Rect(x + half, y + half, NodeW - th, NodeH - th), 8 - half, 8 - half);

        // Content sits inside the border thickness with an 8px horizontal margin.
        double cx = x + th + 8, cy = y + th, ch = NodeH - 2 * th;
        var iy = cy + (ch - 28) / 2;

        // Icon well: a 1px border drawn inside a 28-square, so the stroke is inset by half.
        dc.DrawRectangle(t.Surface2, t.IconPen, new Rect(cx + 0.5, iy + 0.5, 27, 27), 5.5, 5.5);
        if (node.Initial is { } initial)
            dc.DrawText(initial, new Point(cx + 14 - initial.Width / 2, iy + 14 - initial.Height / 2));
        if (node.Icon?.Source is { } image && image.Size is { Width: > 0, Height: > 0 } size)
        {
            // Cover the 26-square, centred and cropped.
            var s = Math.Max(26 / size.Width, 26 / size.Height);
            var cw = 26 / s;
            var chh = 26 / s;
            dc.DrawImage(image, new Rect((size.Width - cw) / 2, (size.Height - chh) / 2, cw, chh), new Rect(cx + 1, iy + 1, 26, 26));
        }

        if (node.Name is null) return;
        var tx = cx + 36;
        var textH = node.Name.Height + (node.Version?.Height ?? 0);
        var ty = cy + (ch - textH) / 2;
        dc.DrawText(node.Name, new Point(tx, ty));
        if (node.Version is not null) dc.DrawText(node.Version, new Point(tx, ty + node.Name.Height));

        if (node.MarkersX <= 0) return;
        // The marker row sits 9px down, with its items centred vertically in it.
        var rowH = Math.Max(node.Size > 0 ? 10 : 0, node.Note ? t.NoteGlyph.Height : 0);
        var my = cy + 9;
        var mx = x + node.MarkersX;
        if (node.Size > 0)
        {
            // 3-wide bars, 2 apart, 4 tall rising by 3, lit up to the mod's content size.
            var top = my + (rowH - 10) / 2;
            for (var i = 0; i < ModContentSize.Max; i++)
            {
                var h = 4 + i * 3;
                dc.DrawRectangle(i < node.Size ? t.Accent : t.BorderStrong, null, new Rect(mx + i * 5, top + 10 - h, 3, h), 1, 1);
            }
            mx += 13 + 5;
        }
        if (node.Note) dc.DrawText(t.NoteGlyph, new Point(mx, my + (rowH - t.NoteGlyph.Height) / 2));
    }

    /// <summary>Measures a node's text once, the first time it is on screen.</summary>
    private void EnsureFilled(GNode node, GraphTheme t)
    {
        if (node.Name is not null) return;
        node.Size = ModContentSize.Clamp(node.Mod.ContentSize);
        node.Note = node.Mod.HasNote;

        // Layout: [icon 28 + 8 gap][text][markers]. The marker column is the meter (13 wide when set),
        // the note glyph, and the 6px gap before them.
        var markers = (node.Size > 0 ? 13.0 : 0) + (node.Note ? (node.Size > 0 ? 5 : 0) + t.NoteGlyph.Width : 0);
        var content = NodeW - 2 * node.Thickness - 16;
        var star = content - 36 - (markers > 0 ? markers + 6 : 0);
        node.MarkersX = markers > 0 ? node.Thickness + 8 + 36 + star + 6 : 0;

        node.Name = GraphTheme.Text(node.Mod.DisplayName, t.Ui, 13, FontWeight.SemiBold, t.TextPrimary, star);
        node.Version = GraphTheme.Text(node.Mod.VersionLabel, t.Ui, 11, FontWeight.Normal, t.TextSecondary, star);
        node.Initial = t.InitialFor(node.Mod.Initial);

        if (node.Mod.IconUrl is { Length: > 0 } url)
        {
            var image = new Image();
            ModIconLoader.SetDecodeWidth(image, 28);
            // A cached icon arrives at once, while this node is being drawn, and a redraw asked for
            // inside the render pass throws ("Visual was invalidated during the render pass"): queue it.
            image.PropertyChanged += (_, e) =>
            {
                if (e.Property == Image.SourceProperty) Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Background);
            };
            ModIconLoader.SetUrl(image, url);
            node.Icon = image;
        }
    }

    // ── find ─────────────────────────────────────────────────────────────────

    private bool Matches(PackMod m) =>
        m.DisplayName.Contains(_find, StringComparison.OrdinalIgnoreCase)
        || m.FileName.Contains(_find, StringComparison.OrdinalIgnoreCase);

    /// <summary>Dims every node whose name does not match and outlines the ones that do; an empty text puts
    /// every node back. Dims rather than hides, so the layout being read doesn't change. A single match is
    /// also scrolled into view, since on a big pack it is likely off screen.</summary>
    public void SetFind(string text)
    {
        _find = text.Trim();
        ApplyFind(centerSingle: true);
    }

    private void ApplyFind(bool centerSingle)
    {
        if (_nodes.Count == 0) return;
        if (_find.Length == 0)
        {
            StatusChanged?.Invoke($"{_mods.Count} mod(s)");
            InvalidateVisual();
            return;
        }
        PackMod? only = null;
        var hits = 0;
        foreach (var node in _nodes)
            if (Matches(node.Mod)) { hits++; only = node.Mod; }
        StatusChanged?.Invoke(hits switch
        {
            0 => $"No mod matches '{_find}'",
            1 => $"1 match  ·  {_mods.Count} mod(s)",
            _ => $"{hits} matches  ·  {_mods.Count} mod(s)"
        });
        if (centerSingle && hits == 1 && only is not null) CenterOn(only);
        InvalidateVisual();
    }

    /// <summary>Pans (without zooming) so a node sits in the middle of the viewport.</summary>
    private void CenterOn(PackMod mod)
    {
        if (!_byMod.TryGetValue(mod, out var node) || Bounds.Width < 10) return;
        _userInteracted = true;   // an explicit move: don't let a later auto-fit undo it
        _panX = Bounds.Width / 2 - (node.X + NodeW / 2) * _zoom;
        _panY = Bounds.Height / 2 - (node.Y + NodeH / 2) * _zoom;
        InvalidateVisual();
    }

    // ── view ─────────────────────────────────────────────────────────────────

    public void ZoomAtCenter(double factor) => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), factor);

    private void ZoomAt(Point at, double factor)
    {
        _userInteracted = true;
        var newZoom = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        var cx = (at.X - _panX) / _zoom;
        var cy = (at.Y - _panY) / _zoom;
        _zoom = newZoom;
        _panX = at.X - newZoom * cx;
        _panY = at.Y - newZoom * cy;
        InvalidateVisual();
    }

    /// <summary>Fit the whole graph to the view and keep fitting until the user moves it.</summary>
    public void Fit()
    {
        _userInteracted = false;
        FitToView();
    }

    private void TryFit()
    {
        if (!_userInteracted && Bounds.Width > 10 && _contentW > 0) FitToView();
    }

    private void FitToView()
    {
        if (_contentW <= 0 || _contentH <= 0) return;
        double vw = Math.Max(10, Bounds.Width), vh = Math.Max(10, Bounds.Height);
        var s = Math.Clamp(Math.Min((vw - 40) / _contentW, (vh - 40) / _contentH), 0.15, 1.4);
        _zoom = s;
        _panX = (vw - _contentW * s) / 2;
        _panY = (vh - _contentH * s) / 2;
        InvalidateVisual();
    }

    // ── folding categories (Categories mode) ─────────────────────────────────

    /// <summary>Folds or unfolds one category and relays out. The state lives with the pack, so it survives
    /// switching tabs, reopening the launcher, and syncs to whoever else works on the pack.</summary>
    private void ToggleCategoryCollapsed(string key)
    {
        var collapsed = App.State.ModMetadata.IsCategoryCollapsed(_packId, key);
        App.State.ModMetadata.SetCategoryCollapsed(_packId, key, !collapsed);
        Relayout(refit: false);
    }

    /// <summary>Folds every category at once, or opens them all when they already are folded.</summary>
    public void CollapseAll()
    {
        var keys = CategoryKeys();
        if (keys.Count == 0) return;
        var collapse = keys.Any(k => !App.State.ModMetadata.IsCategoryCollapsed(_packId, k));
        App.State.ModMetadata.SetCategoriesCollapsed(_packId, keys, collapse);
        Relayout(refit: false);
    }

    /// <summary>Every category the graph currently shows a cluster for, including "Uncategorized".</summary>
    private List<string> CategoryKeys() =>
        _mods.Select(m => m.Meta.Categories.FirstOrDefault() ?? "Uncategorized")
             .Distinct(StringComparer.OrdinalIgnoreCase)
             .ToList();

    private void Edited() => _onEdited?.Invoke();
}
