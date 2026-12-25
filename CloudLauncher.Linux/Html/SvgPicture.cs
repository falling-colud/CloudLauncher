// Scalable pictures, as far as badges and logos go: shapes, paths, gradients, clips, text, pictures inside. No scripts, no filters,
// no animation, nothing fetched from elsewhere.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using CloudLauncher.Services;

namespace CloudLauncher.Html;

internal sealed partial class SvgPicture
{
    /// <summary>What is handed down from group to shape.</summary>
    private sealed record Look(
        string Fill = "black", string Stroke = "none", double Width = 1, double FillOpacity = 1, double StrokeOpacity = 1, bool EvenOdd = false,
        string Cap = "butt", string Join = "miter", double Miter = 4, string Dashes = "none", double DashOffset = 0,
        string Family = "", double Size = 16, int Weight = 400, bool Italic = false, string Anchor = "start", string Baseline = "auto", double Spacing = 0,
        string Color = "black", bool Visible = true);

    private readonly HtmlNode _root;
    private readonly CssSheet _sheet = new();
    private readonly Dictionary<string, HtmlNode> _ids = new(StringComparer.Ordinal);
    private readonly Dictionary<HtmlNode, Geometry?> _shapes = [];
    private readonly Rect _view;
    private readonly bool _squash;

    public Size Size { get; }
    public bool Stretches { get; }

    public static bool Looks(byte[] bytes)
    {
        var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 600)).TrimStart('\uFEFF', ' ', '\n', '\r', '\t');
        return head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
               || (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) || head.StartsWith("<!", StringComparison.Ordinal)) && Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 6000)).Contains("<svg", StringComparison.OrdinalIgnoreCase);
    }

    public static SvgPicture Parse(byte[] bytes)
    {
        using var reader = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersFromEntities = 1 << 20 });
        return new SvgPicture(Read(XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root!));
    }

    private static HtmlNode Read(XElement element)
    {
        var node = new HtmlNode(element.Name.LocalName.ToLowerInvariant());
        foreach (var a in element.Attributes())
            if (!a.IsNamespaceDeclaration && node[a.Name.LocalName.ToLowerInvariant()] is null) node[a.Name.LocalName.ToLowerInvariant()] = a.Value;
        foreach (var child in element.Nodes())
            if (child is XElement e) node.Add(Read(e));
            else if (child is XText t) node.Add(HtmlNode.OfText(t.Value));
        return node;
    }

    private SvgPicture(HtmlNode root)
    {
        _root = root;
        foreach (var node in root.All())
        {
            if (node["id"] is { } id) _ids.TryAdd(id, node);
            if (node.Tag == "style") _sheet.Add(node.InnerText());
        }
        var box = Numbers(root["viewbox"]);
        double? Side(string name) => root[name] is { } v && !v.Contains('%') ? Length(v, 0) is > 0 and var n ? n : null : null;
        var (w, h) = (Side("width"), Side("height"));
        if (box is [_, _, > 0, > 0])
        {
            Stretches = w is null && h is null;
            Size = new Size(w ?? (h is { } tall ? tall * box[2] / box[3] : box[2]), h ?? (w is { } wide ? wide * box[3] / box[2] : box[3]));
            _view = new Rect(box[0], box[1], box[2], box[3]);
        }
        else
        {
            Size = new Size(w ?? 300, h ?? 150);
            _view = new Rect(Size);
        }
        _squash = (root["preserveaspectratio"] ?? "").StartsWith("none", StringComparison.Ordinal);
    }

    public void Draw(DrawingContext g, Rect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        try
        {
            using (g.PushClip(rect)) using (g.PushTransform(Fit(_view, rect, _squash)))
                foreach (var child in _root.Children) Paint(g, child, Change(_root, new Look()), 0);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or InvalidCastException or ArgumentException)
        {
            AppLog.Log("description", "A drawing could not be shown whole: " + ex.Message);
        }
    }

    private static Matrix Fit(Rect view, Rect rect, bool squash)
    {
        var (sx, sy) = (rect.Width / view.Width, rect.Height / view.Height);
        if (!squash) sx = sy = Math.Min(sx, sy);
        return Matrix.CreateTranslation(-view.X, -view.Y) * Matrix.CreateScale(sx, sy)
               * Matrix.CreateTranslation(rect.X + (rect.Width - view.Width * sx) / 2, rect.Y + (rect.Height - view.Height * sy) / 2);
    }

    // ── style ────────────────────────────────────────────────────────────────

    private Dictionary<string, string> Say(HtmlNode node)
    {
        var say = new Dictionary<string, string>(node.Attributes ?? [], StringComparer.Ordinal);
        foreach (var (name, value) in _sheet.For(node)) say[name] = value;
        if (node["style"] is { } own) foreach (var (name, value) in CssSheet.Declarations(own)) say[name] = value;
        return say;
    }

    private Look Change(HtmlNode node, Look look)
    {
        var say = Say(node);
        string Get(string name, string old) => say.TryGetValue(name, out var v) && v.Trim() is var t && t != "inherit" ? t : old;
        double Number(string name, double old) => say.TryGetValue(name, out var v) && v != "inherit" ? v.EndsWith('%') && name.EndsWith("opacity", StringComparison.Ordinal) ? Length(v[..^1], 100) / 100 : Length(v, old) : old;
        return new Look(
            Get("fill", look.Fill), Get("stroke", look.Stroke), Number("stroke-width", look.Width), Number("fill-opacity", look.FillOpacity), Number("stroke-opacity", look.StrokeOpacity),
            Get("fill-rule", look.EvenOdd ? "evenodd" : "nonzero") == "evenodd", Get("stroke-linecap", look.Cap), Get("stroke-linejoin", look.Join), Number("stroke-miterlimit", look.Miter),
            Get("stroke-dasharray", look.Dashes), Number("stroke-dashoffset", look.DashOffset), Get("font-family", look.Family), Number("font-size", look.Size),
            Get("font-weight", "") switch { "" => look.Weight, "bold" or "bolder" => 700, "normal" or "lighter" => 400, var w => int.TryParse(w, out var n) ? n : look.Weight },
            Get("font-style", look.Italic ? "italic" : "normal") is "italic" or "oblique", Get("text-anchor", look.Anchor), Get("dominant-baseline", look.Baseline), Number("letter-spacing", look.Spacing),
            Get("color", look.Color), Get("visibility", look.Visible ? "visible" : "hidden") == "visible");
    }

    private HtmlNode? Target(string? reference)
    {
        if (reference is null) return null;
        var hash = reference.IndexOf('#');
        return hash < 0 ? null : _ids.GetValueOrDefault(reference[(hash + 1)..].TrimEnd(')', '"', '\'', ' '));
    }

    // ── drawing ──────────────────────────────────────────────────────────────

    private void Paint(DrawingContext g, HtmlNode node, Look look, int depth)
    {
        if (node.IsText || depth > 40) return;
        if (node.Tag is "defs" or "clippath" or "mask" or "lineargradient" or "radialgradient" or "symbol" or "title" or "desc" or "metadata" or "style" or "filter" or "marker" or "pattern" or "script") return;
        var say = Say(node);
        if (say.GetValueOrDefault("display") == "none") return;
        look = Change(node, look);
        var opacity = say.TryGetValue("opacity", out var o) ? o.EndsWith('%') ? Length(o[..^1], 100) / 100 : Length(o, 1) : 1;
        if (opacity <= 0) return;

        using var moved = say.TryGetValue("transform", out var transform) ? g.PushTransform(Transform(transform)) : default(IDisposable);
        using var faded = opacity < 1 ? g.PushOpacity(opacity) : default(IDisposable);
        var clip = Target(say.GetValueOrDefault("clip-path")) ?? Target(say.GetValueOrDefault("mask"));
        using var cut = clip is not null && ClipOf(clip) is { } hole ? g.PushGeometryClip(hole) : default(IDisposable);

        switch (node.Tag)
        {
            case "g" or "a" or "switch":
                foreach (var child in node.Children) Paint(g, child, look, depth + 1);
                break;
            case "svg":
                using (g.PushTransform(Inner(node, node)))
                    foreach (var child in node.Children) Paint(g, child, look, depth + 1);
                break;
            case "use" when Target(node["href"]) is { } used && used != node:
                using (g.PushTransform(Matrix.CreateTranslation(Length(node["x"], 0), Length(node["y"], 0))))
                    if (used.Tag == "symbol")
                        using (g.PushTransform(Inner(used, node)))
                            foreach (var child in used.Children) Paint(g, child, Change(used, look), depth + 1);
                    else Paint(g, used, look, depth + 1);
                break;
            case "text": if (look.Visible) Text(g, node, look, new Spot(Length(node["x"], 0) + Length(node["dx"], 0), Length(node["y"], 0) + Length(node["dy"], 0))); break;
            case "image":
                if (WebPicture.For(node["href"] is { } data && data.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? data : null) is { Size.Width: > 0 } inside)
                {
                    var room = new Rect(Length(node["x"], 0), Length(node["y"], 0), Length(node["width"], inside.Size.Width), Length(node["height"], inside.Size.Height));
                    var scale = Math.Min(room.Width / inside.Size.Width, room.Height / inside.Size.Height);
                    inside.Draw(g, room.CenterRect(new Rect(inside.Size * scale)));
                }
                break;
            default:
                if (!look.Visible || ShapeOf(node, look.EvenOdd) is not { } shape) break;
                var bounds = shape.Bounds;
                var brush = node.Tag == "line" ? null : BrushFor(look.Fill, look.FillOpacity, bounds, look);
                g.DrawGeometry(brush, PenFor(look, bounds), shape);
                break;
        }
    }

    /// <summary>The coordinates inside a nested picture or a symbol, sized by the element that places it.</summary>
    private static Matrix Inner(HtmlNode inner, HtmlNode placed)
    {
        var (x, y) = inner == placed ? (Length(inner["x"], 0), Length(inner["y"], 0)) : (0, 0);
        var box = Numbers(inner["viewbox"]);
        if (box is not [_, _, > 0, > 0]) return Matrix.CreateTranslation(x, y);
        double Side(string name, double own) => placed[name] is { } v && !v.EndsWith('%') ? Length(v, own) : own;
        return Fit(new Rect(box[0], box[1], box[2], box[3]), new Rect(x, y, Side("width", box[2]), Side("height", box[3])), false);
    }

    private Geometry? ClipOf(HtmlNode clip)
    {
        if (_shapes.TryGetValue(clip, out var known)) return known;
        _shapes[clip] = null;   // a clip that uses itself ends here
        Geometry? all = null;
        foreach (var child in clip.Children.Where(c => !c.IsText))
        {
            if ((child.Tag == "use" ? Target(child["href"]) : child) is not { } node) continue;
            var say = Say(node);
            // What a mask paints black it hides.
            if (clip.Tag == "mask" && Css.ParseColor(say.GetValueOrDefault("fill")) is { R: 0, G: 0, B: 0 }) continue;
            if ((node.Tag == "g" ? ClipOf(node) : ShapeOf(node, say.GetValueOrDefault("clip-rule") == "evenodd")) is not { } shape) continue;
            if (child["transform"] is { } t) { shape = shape.Clone(); shape.Transform = new MatrixTransform(Transform(t) * (shape.Transform?.Value ?? Matrix.Identity)); }
            all = all is null ? shape : new CombinedGeometry(GeometryCombineMode.Union, all, shape);
        }
        return _shapes[clip] = all;
    }

    private Geometry? ShapeOf(HtmlNode node, bool evenOdd)
    {
        if (_shapes.TryGetValue(node, out var known)) return known;
        double A(string name, double otherwise = 0) => Length(node[name], otherwise);
        Geometry? shape = null;
        switch (node.Tag)
        {
            case "path" when node["d"] is { Length: > 0 } d: shape = Geometry.Parse((evenOdd ? "F0 " : "F1 ") + d.Trim()); break;
            case "rect":
                var (rx, ry) = (A("rx", double.NaN), A("ry", double.NaN));
                if (double.IsNaN(rx)) rx = double.IsNaN(ry) ? 0 : ry;
                if (double.IsNaN(ry)) ry = rx;
                var (w, h) = (Share("width", _view.Width), Share("height", _view.Height));
                if (w > 0 && h > 0) shape = new RectangleGeometry(new Rect(A("x"), A("y"), w, h), Math.Min(rx, w / 2), Math.Min(ry, h / 2));
                break;
            case "circle" when A("r") > 0: shape = new EllipseGeometry(new Rect(A("cx") - A("r"), A("cy") - A("r"), 2 * A("r"), 2 * A("r"))); break;
            case "ellipse" when A("rx") > 0 && A("ry") > 0: shape = new EllipseGeometry(new Rect(A("cx") - A("rx"), A("cy") - A("ry"), 2 * A("rx"), 2 * A("ry"))); break;
            case "line": shape = new LineGeometry(new Point(A("x1"), A("y1")), new Point(A("x2"), A("y2"))); break;
            case "polygon" or "polyline":
                var n = Numbers(node["points"]);
                if (n.Length < 4) break;
                var sb = new StringBuilder(evenOdd ? "F0 M" : "F1 M");
                for (var i = 0; i + 1 < n.Length; i += 2) sb.Append(CultureInfo.InvariantCulture, $"{(i > 0 ? "L" : "")}{n[i]},{n[i + 1]} ");
                shape = Geometry.Parse(sb.Append(node.Tag == "polygon" ? "Z" : "").ToString());
                break;
        }
        return _shapes[node] = shape;

        double Share(string name, double whole) => node[name] is { } v && v.EndsWith('%') ? Length(v[..^1], 0) * whole / 100 : A(name);
    }

    private IBrush? BrushFor(string paint, double opacity, Rect bounds, Look look)
    {
        if (paint is "none" or "transparent" || opacity <= 0) return null;
        if (paint.StartsWith("url(", StringComparison.Ordinal))
        {
            if (Target(paint) is { } gradient && Gradient(gradient, opacity, bounds) is { } made) return made;
            paint = paint[(paint.IndexOf(')') + 1)..].Trim();
            if (paint.Length == 0) return null;
        }
        if (paint.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) paint = look.Color;
        return Css.ParseColor(paint) is { } color ? new Avalonia.Media.Immutable.ImmutableSolidColorBrush(color, opacity) : null;
    }

    private Pen? PenFor(Look look, Rect bounds)
    {
        if (look.Width <= 0 || BrushFor(look.Stroke, look.StrokeOpacity, bounds, look) is not { } brush) return null;
        var dashes = look.Dashes == "none" ? [] : Numbers(look.Dashes);
        return new Pen(brush, look.Width, dashes.Length == 0 || dashes.All(d => d <= 0) ? null : new DashStyle(dashes.Select(d => d / look.Width), look.DashOffset / look.Width),
            look.Cap switch { "round" => PenLineCap.Round, "square" => PenLineCap.Square, _ => PenLineCap.Flat },
            look.Join switch { "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, _ => PenLineJoin.Miter }, look.Miter);
    }

    private IBrush? Gradient(HtmlNode node, double opacity, Rect bounds)
    {
        if (node.Tag is not ("lineargradient" or "radialgradient")) return null;
        // What a gradient does not say itself it takes from the one it refers to.
        string? Get(string name) { for (var (at, left) = (node, 8); at is not null && left > 0; at = Target(at["href"]), left--) if (at[name] is { } v) return v; return null; }
        var stopsOf = node;
        for (var left = 8; left > 0 && stopsOf is not null && stopsOf.Children.All(c => c.Tag != "stop"); left--) stopsOf = Target(stopsOf["href"]);
        var stops = new GradientStops();
        foreach (var stop in stopsOf?.Children.Where(c => c.Tag == "stop") ?? [])
        {
            var say = Say(stop);
            var color = Css.ParseColor(say.GetValueOrDefault("stop-color")) ?? Colors.Black;
            var faint = Length(say.GetValueOrDefault("stop-opacity"), 1);
            var at = say.GetValueOrDefault("offset") ?? "0";
            stops.Add(new GradientStop(new Color((byte)Math.Round(color.A * Math.Clamp(faint, 0, 1)), color.R, color.G, color.B), at.EndsWith('%') ? Length(at[..^1], 0) / 100 : Length(at, 0)));
        }
        if (stops.Count == 0) return null;
        var absolute = Get("gradientunits") == "userSpaceOnUse";
        var matrix = Get("gradienttransform") is { } t ? Transform(t) : Matrix.Identity;
        double Part(string name, double otherwise, double whole) => Get(name) is not { } v ? otherwise * whole : v.EndsWith('%') ? Length(v[..^1], 0) / 100 * whole : Length(v, 0);
        // Everything ends up as shares of the shape's own box, which is what a brush counts in.
        RelativePoint Place(Point p)
        {
            p = p.Transform(matrix);
            return absolute ? new RelativePoint((p.X - bounds.X) / Math.Max(1e-6, bounds.Width), (p.Y - bounds.Y) / Math.Max(1e-6, bounds.Height), RelativeUnit.Relative) : new RelativePoint(p, RelativeUnit.Relative);
        }
        var (wide, tall) = absolute ? (_view.Width, _view.Height) : (1.0, 1.0);
        var spread = Get("spreadmethod") switch { "reflect" => GradientSpreadMethod.Reflect, "repeat" => GradientSpreadMethod.Repeat, _ => GradientSpreadMethod.Pad };
        if (node.Tag == "lineargradient")
            return new LinearGradientBrush
            {
                StartPoint = Place(new Point(Part("x1", 0, wide), Part("y1", 0, tall))), EndPoint = Place(new Point(Part("x2", 1, wide), Part("y2", 0, tall))),
                GradientStops = stops, SpreadMethod = spread, Opacity = opacity,
            };
        var center = new Point(Part("cx", 0.5, wide), Part("cy", 0.5, tall));
        var r = Part("r", 0.5, absolute ? Math.Sqrt((wide * wide + tall * tall) / 2) : 1);
        var (rx, ry) = (r * Math.Sqrt(matrix.M11 * matrix.M11 + matrix.M12 * matrix.M12), r * Math.Sqrt(matrix.M21 * matrix.M21 + matrix.M22 * matrix.M22));
        if (absolute) (rx, ry) = (rx / Math.Max(1e-6, bounds.Width), ry / Math.Max(1e-6, bounds.Height));
        return new RadialGradientBrush
        {
            Center = Place(center), GradientOrigin = Place(new Point(Get("fx") is null ? center.X : Part("fx", 0.5, wide), Get("fy") is null ? center.Y : Part("fy", 0.5, tall))),
            RadiusX = new RelativeScalar(rx, RelativeUnit.Relative), RadiusY = new RelativeScalar(ry, RelativeUnit.Relative), GradientStops = stops, SpreadMethod = spread, Opacity = opacity,
        };
    }

    /// <summary>Where the next letters go.</summary>
    private sealed class Spot(double x, double y) { public double X = x, Y = y; }

    private void Text(DrawingContext g, HtmlNode node, Look look, Spot pen)
    {
        foreach (var child in node.Children)
        {
            if (child.Tag is "tspan" or "a")
            {
                if (child["x"] is { } x) pen.X = Length(x, pen.X);
                if (child["y"] is { } y) pen.Y = Length(y, pen.Y);
                pen.X += Length(child["dx"], 0);
                pen.Y += Length(child["dy"], 0);
                Text(g, child, Change(child, look), pen);
                continue;
            }
            if (!child.IsText || Spaces().Replace(child.Text, " ") is not { } text || string.IsNullOrWhiteSpace(text)) continue;
            if (child.Index == 0) text = text.TrimStart();
            if (child == node.Children[^1]) text = text.TrimEnd();
            var family = string.Join(", ", look.Family.Split(',').Select(f => f.Trim(' ', '"', '\'')).Where(f => f.Length > 0 && f is not ("sans-serif" or "serif" or "monospace" or "system-ui")));
            var brush = BrushFor(look.Fill, look.FillOpacity, default, look);
            var typeface = new Typeface(family.Length == 0 ? Wpf.WpfFonts.Page : new FontFamily(family + ", " + Wpf.WpfFonts.PageName), look.Italic ? FontStyle.Italic : FontStyle.Normal, (FontWeight)look.Weight);
            using var layout = new TextLayout(text, typeface, look.Size, brush, letterSpacing: look.Spacing);
            var width = layout.WidthIncludingTrailingWhitespace;
            var asked = Length(node["textlength"], 0);
            var stretch = asked > 0 && width > 0 ? asked / width : 1;
            var left = pen.X - width * stretch * (look.Anchor switch { "middle" => 0.5, "end" => 1, _ => 0 });
            var down = look.Baseline switch { "middle" => look.Size * 0.27, "central" => look.Size * 0.35, "hanging" or "text-before-edge" => look.Size * 0.8, _ => 0 };
            using (g.PushTransform(Matrix.CreateScale(stretch, 1) * Matrix.CreateTranslation(left, pen.Y + down - layout.Baseline))) layout.Draw(g, default);
            pen.X = look.Anchor == "start" ? left + width * stretch : pen.X;
        }
    }

    // ── numbers ──────────────────────────────────────────────────────────────

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"[+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?")] private static partial Regex Number();
    [GeneratedRegex(@"(matrix|translate|scale|rotate|skewX|skewY)\s*\(([^)]*)\)", RegexOptions.IgnoreCase)] private static partial Regex Move();

    private static double[] Numbers(string? text) =>
        text is null ? [] : [.. Number().Matches(text).Select(m => double.Parse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture))];

    private static double Length(string? text, double otherwise)
    {
        if (text is null || Number().Match(text) is not { Success: true, Index: var at } match || text[..at].Trim().Length > 0) return otherwise;
        var n = double.Parse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
        return text[(at + match.Length)..].Trim() switch { "pt" => n * 4 / 3, "em" or "rem" => n * 16, "mm" => n * 3.7795, "cm" => n * 37.795, "in" => n * 96, _ => n };
    }

    private static Matrix Transform(string text)
    {
        var all = Matrix.Identity;
        foreach (Match match in Move().Matches(text))
        {
            var n = Numbers(match.Groups[2].Value);
            double N(int i, double otherwise = 0) => n.Length > i ? n[i] : otherwise;
            var one = match.Groups[1].Value.ToLowerInvariant() switch
            {
                "matrix" when n.Length >= 6 => new Matrix(n[0], n[1], n[2], n[3], n[4], n[5]),
                "translate" => Matrix.CreateTranslation(N(0), N(1)),
                "scale" => Matrix.CreateScale(N(0, 1), N(1, N(0, 1))),
                "rotate" => Matrix.CreateTranslation(-N(1), -N(2)) * Matrix.CreateRotation(N(0) * Math.PI / 180) * Matrix.CreateTranslation(N(1), N(2)),
                "skewx" => new Matrix(1, 0, Math.Tan(N(0) * Math.PI / 180), 1, 0, 0),
                "skewy" => new Matrix(1, Math.Tan(N(0) * Math.PI / 180), 0, 1, 0, 0),
                _ => Matrix.Identity,
            };
            all = one * all;
        }
        return all;
    }
}
