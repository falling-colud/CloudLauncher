// Where everything on a description page goes: blocks under each other with their margins collapsed, lines of text, lists, tables
// and the few flex rows the page's own style sheet uses. The rules are CSS's, cut down to what descriptions hold.
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;

namespace CloudLauncher.Html;

/// <summary>Something with a place on the page, in the order it is painted.</summary>
internal abstract class Item
{
    public Rect Bounds;
    public HtmlNode? Node;
    public virtual void Move(double dx, double dy) => Bounds = Bounds.Translate(new Vector(dx, dy));
}

/// <summary>A block's background and borders.</summary>
internal sealed class Plate(Css css) : Item { public Css Css => css; }

/// <summary>Takes a click: a spoiler's title, a command's arrow.</summary>
internal sealed class Area : Item;

/// <summary>The mark in front of a list item: a shape, or the number as text.</summary>
internal sealed class Bullet(string kind, IBrush brush, TextLayout? number) : Item
{
    public string Kind => kind;
    public IBrush Brush => brush;
    public TextLayout? Number => number;
}

/// <summary>The tick in a checklist's box.</summary>
internal sealed class Tick(IBrush brush) : Item { public IBrush Brush => brush; }

internal sealed class Picture(WebPicture source, Css css, HtmlNode? link) : Item
{
    public WebPicture Source => source;
    public Css Css => css;
    public HtmlNode? Link => link;
}

/// <summary>A code block wider than the page: it scrolls by itself.</summary>
internal sealed class Scroller(HtmlNode node) : Item
{
    public readonly HtmlNode Owner = node;
    public readonly List<Item> Inside = [];
    public double Full;
    public override void Move(double dx, double dy)
    {
        base.Move(dx, dy);
        foreach (var item in Inside) item.Move(dx, dy);
    }
}

internal sealed record Run(int Start, int Length, Css Css, HtmlNode Node, HtmlNode? Link, TextRunProperties Properties, DrawableTextRun? Drawn, double Raise)
{
    public int End => Start + Length;
}

internal sealed record Line(TextLine Text, int Start, double Top, double Height, double Base);

/// <summary>Text that flows together, broken into lines.</summary>
internal sealed class Words(string text, int[] offsets, List<Run> runs, List<(int Start, int End, Css Css)> plates, Css css) : Item, ITextSource
{
    public string Text => text;
    /// <summary>For each character, its place in the text of the node its run came from.</summary>
    public int[] Offsets => offsets;
    public List<Run> Runs => runs;
    public List<(int Start, int End, Css Css)> Plates => plates;
    public Css Css => css;
    public readonly List<Line> Lines = [];
    /// <summary>Set when it stands in a block that scrolls sideways.</summary>
    public Scroller? Within;

    public Run RunAt(int index)
    {
        foreach (var run in runs) if (index < run.End) return run;
        return runs[^1];
    }

    public TextRun GetTextRun(int index)
    {
        if (index >= text.Length) return new TextEndOfParagraph();
        var run = RunAt(index);
        return run.Drawn ?? (TextRun)new TextCharacters(text.AsMemory(index, run.End - index), run.Properties);
    }

    public Line? LineAt(double y)
    {
        foreach (var line in Lines) if (y < Bounds.Y + line.Top + line.Height) return line;
        return Lines.LastOrDefault();
    }

    /// <summary>The place in the text nearest to a point of the page: before the character, or after it from its middle on.</summary>
    public int IndexAt(Point point)
    {
        if (LineAt(point.Y) is not { } line) return 0;
        var hit = line.Text.GetCharacterHitFromDistance(point.X - Bounds.X);
        var index = hit.FirstCharacterIndex + hit.TrailingLength;
        var last = line.Start + line.Text.Length;
        // The end of a line that breaks is before the break, not at the start of the next line.
        if (index >= last && last < text.Length) index = last - 1;
        return Math.Clamp(index, 0, text.Length);
    }

    /// <summary>The run under a point, or null beside the text.</summary>
    public Run? RunUnder(Point point)
    {
        if (LineAt(point.Y) is not { } line || point.Y < Bounds.Y + line.Top) return null;
        var x = point.X - Bounds.X;
        if (x < line.Text.Start || x > line.Text.Start + line.Text.Width) return null;
        return RunAt(line.Text.GetCharacterHitFromDistance(x).FirstCharacterIndex);
    }

    public IEnumerable<(Line Line, Rect Rect)> RectsOf(int from, int to)
    {
        foreach (var line in Lines)
        {
            var (a, b) = (Math.Max(from, line.Start), Math.Min(to, line.Start + line.Text.Length));
            if (a >= b) continue;
            foreach (var bounds in line.Text.GetTextBounds(a, b - a))
                yield return (line, new Rect(Bounds.X + bounds.Rectangle.X, Bounds.Y + line.Top, bounds.Rectangle.Width, line.Height));
        }
    }
}

/// <summary>Room inside a line: the padding of inline code, or a picture that stands in the text.</summary>
internal sealed class Room(double width, double height = 0) : DrawableTextRun
{
    public override Size Size => new(width, height);
    public override double Baseline => height;
    public override void Draw(DrawingContext drawingContext, Point origin) { }
}

internal sealed class Flow
{
    private enum Mode { Place, Widest, Narrowest }
    private const double Endless = 100_000;
    private static readonly Dictionary<Color, IBrush> Brushes = [];

    private readonly HtmlPage _page;
    private readonly Mode _mode;
    private List<Item> _items = [];
    private double _y, _marginUp, _marginDown;
    /// <summary>How wide the block being laid out would like to be.</summary>
    private double _used;
    private Gathering? _text;

    private sealed class Gathering
    {
        public readonly StringBuilder Text = new();
        public readonly List<int> Offsets = [];
        public readonly List<Run> Runs = [];
        public readonly List<(int Start, int End, Css Css)> Plates = [];
        public bool AfterSpace = true;
    }

    private Flow(HtmlPage page, Mode mode) => (_page, _mode) = (page, mode);

    public static IBrush BrushOf(Color color) => Brushes.TryGetValue(color, out var b) ? b : Brushes[color] = new ImmutableSolidColorBrush(color);

    public static (List<Item> Items, double Height) Lay(HtmlPage page, double width)
    {
        var flow = new Flow(page, Mode.Place);
        flow.Inside(page.Body, page.StyleOf(page.Body), null, 0, width);
        flow.Settle();
        return (flow._items, flow._y);
    }

    // ── margins ──────────────────────────────────────────────────────────────

    /// <summary>Margins that touch become the largest of them.</summary>
    private void Margin(double m)
    {
        if (m >= 0) _marginDown = Math.Max(_marginDown, m);
        else _marginUp = Math.Min(_marginUp, m);
    }

    private void Settle() { _y += _marginDown + _marginUp; _marginDown = _marginUp = 0; }

    // ── one element ──────────────────────────────────────────────────────────

    private void Inside(HtmlNode node, Css css, HtmlNode? link, double x, double width)
    {
        if (_page.Before(node, css) is { } before) AddText(node, before.Content, before, link, literal: true);
        foreach (var child in node.Children)
        {
            if (node.Tag == "details" && child.Tag != "summary" && node["open"] is null) continue;
            Place(child, css, css, link, x, width);
        }
        EndText(css, x, width);
    }

    private void Place(HtmlNode node, Css parent, Css block, HtmlNode? link, double x, double width)
    {
        if (node.IsText) { AddText(node, node.Text, parent, link); return; }
        var css = _page.StyleOf(node);
        if (css.Display == Shown.None) return;
        if (node.Tag == "a" && node["href"] is not null) link = node;
        switch (node.Tag)
        {
            case "br": AddBreak(node, parent, link); return;
            case "wbr": AddText(node, "\u200B", parent, link, literal: true); return;
            case "img": PlacePicture(node, css, block, link, x, width); return;
            case "video" or "audio" or "canvas" or "svg" or "map" or "object" or "embed" or "iframe": return;
        }
        if (css.Display is Shown.Inline or Shown.Other)
        {
            var from = Start(css.Padding.Left + css.Border.Left + css.MarginLeft.Or(width, 0), node, css, link);
            if (_page.Before(node, css) is { } before) AddText(node, before.Content, before, link, literal: true);
            foreach (var child in node.Children) Place(child, css, block, link, x, width);
            Finish(from, css.Padding.Right + css.Border.Right + css.MarginRight.Or(width, 0), node, css, link);
            return;
        }
        EndText(block, x, width);
        Block(node, css, block, link, x, width);
    }

    private void Block(HtmlNode node, Css css, Css around, HtmlNode? link, double x, double width, bool alone = false)
    {
        var frame = css.Border.Left + css.Border.Right + css.Padding.Left + css.Padding.Right;
        var (left, w) = Fit(css, around, width, frame);
        var used = _used;
        _used = 0;
        Margin(css.MarginTop.Or(0, 0));
        var closed = alone || css.HasPlate || css.Padding.Top > 0 || css.Scrolls || css.Display is Shown.Table or Shown.Flex || !css.Height.IsAuto;
        Plate? plate = null;
        Area? area = null;
        var first = _items.Count;
        if (closed) Settle();
        if (css.HasPlate) _items.Add(plate = new Plate(css) { Node = node });
        if (node.Tag is "summary" or "button") _items.Add(area = new Area { Node = node });
        var top = _y + (closed ? 0 : _marginDown + _marginUp);
        _y += css.Border.Top + css.Padding.Top;
        var (innerX, inner) = (x + left + css.Border.Left + css.Padding.Left, Math.Max(0, w - frame));

        if (node.HasClass("task-box") && node.Closest(n => n.HasClass("done")) is not null)
            _items.Add(new Tick(BrushOf(_page.Background)) { Bounds = new Rect(x + left, top, w, css.Height.Or(0, w)) });
        switch (css.Display)
        {
            case Shown.Table: Table(node, css, link, innerX, inner); break;
            case Shown.Flex: Row(node, css, link, innerX, inner); break;
            default:
                if (css.Scrolls && _mode == Mode.Place) Sideways(node, css, link, innerX, inner);
                else Inside(node, css, link, innerX, inner);
                break;
        }

        if (closed || css.Padding.Bottom > 0) Settle();
        _y += css.Padding.Bottom + css.Border.Bottom;
        if (!css.Height.IsAuto && !css.Height.Percent) _y = Math.Max(_y, top + css.Height.Value + (css.BorderBox ? 0 : css.Border.Top + css.Border.Bottom + css.Padding.Top + css.Padding.Bottom));
        var box = new Rect(x + left, top, w, Math.Max(0, _y - top));
        if (plate is not null) plate.Bounds = box;
        if (area is not null) area.Bounds = box;
        if (css.Display == Shown.ListItem && _mode == Mode.Place) Mark(node, css, first, innerX, top);
        Margin(css.MarginBottom.Or(0, 0));

        var own = css.Width is { IsAuto: false, Percent: false } fix ? fix.Value + (css.BorderBox ? 0 : frame) : _used + frame;
        _used = Math.Max(used, own + css.MarginLeft.Or(0, 0) + css.MarginRight.Or(0, 0));
    }

    /// <summary>How far in a box starts and how wide it is, borders and padding included.</summary>
    private static (double Left, double Width) Fit(Css css, Css around, double width, double frame, double natural = double.NaN)
    {
        var (left, right) = (css.MarginLeft.Or(width, 0), css.MarginRight.Or(width, 0));
        var extra = css.BorderBox ? 0 : frame;
        var w = !css.Width.IsAuto && !(css.Width.Percent && width >= Endless) ? css.Width.In(width) + extra : double.IsNaN(natural) ? width - left - right : natural;
        if (!css.MaxWidth.IsAuto && !(css.MaxWidth.Percent && width >= Endless)) w = Math.Min(w, css.MaxWidth.In(width) + extra);
        if (!css.MinWidth.IsAuto && !css.MinWidth.Percent) w = Math.Max(w, css.MinWidth.Value + extra);
        w = Math.Max(w, frame);
        var free = width - left - right - w;
        if (free > 0 && width < Endless)
        {
            if (css.MarginLeft.IsAuto) left += css.MarginRight.IsAuto ? free / 2 : free;
            else if (!css.MarginRight.IsAuto) left += around.Align switch { Alignment.BlocksCenter => free / 2, Alignment.BlocksRight => free, _ => 0 };
        }
        return (left, w);
    }

    /// <summary>Lays something out on its own, as a table cell or a flex item is, and returns how tall it came out.</summary>
    private double Apart(double y, Action lay)
    {
        var (oldY, up, down, text, used) = (_y, _marginUp, _marginDown, _text, _used);
        (_y, _marginUp, _marginDown, _text, _used) = (y, 0, 0, null, 0);
        lay();
        Settle();
        var height = _y - y;
        (_y, _marginUp, _marginDown, _text, _used) = (oldY, up, down, text, used);
        return height;
    }

    /// <summary>The narrowest and the widest an element would like to be.</summary>
    private double Wish(HtmlNode node, bool narrowest, bool insideOnly = false)
    {
        var trial = new Flow(_page, narrowest ? Mode.Narrowest : Mode.Widest);
        var css = _page.StyleOf(node);
        var room = narrowest ? 1 : Endless;
        if (insideOnly) trial.Inside(node, css, null, 0, room);
        else trial.Block(node, css, css, null, 0, room, alone: true);
        return trial._used;
    }

    // ── text ─────────────────────────────────────────────────────────────────

    private void AddText(HtmlNode node, string text, Css css, HtmlNode? link, bool literal = false)
    {
        var p = _text ??= new Gathering();
        var start = p.Text.Length;
        void Add(char ch, int at) { p.Text.Append(ch); p.Offsets.Add(at); }
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (css.KeepSpaces || literal)
            {
                if (ch == '\r') continue;
                if (ch == '\t')
                {
                    var column = 0;
                    for (var k = p.Text.Length - 1; k >= 0 && p.Text[k] != '\n'; k--) column++;
                    for (var n = 8 - column % 8; n > 0; n--) Add(' ', i);
                }
                else Add(ch, i);
                p.AfterSpace = literal && ch == ' ';
            }
            else if (ch is ' ' or '\t' or '\n' or '\r' or '\f')
            {
                if (!p.AfterSpace) Add(' ', i);
                p.AfterSpace = true;
            }
            else { Add(ch, i); p.AfterSpace = false; }
        }
        if (p.Text.Length > start) p.Runs.Add(new Run(start, p.Text.Length - start, css, node, link, _page.PropertiesOf(css, link), null, Raise(css)));
    }

    private void AddBreak(HtmlNode node, Css css, HtmlNode? link)
    {
        var p = _text ??= new Gathering();
        p.Runs.Add(new Run(p.Text.Length, 1, css, node, link, _page.PropertiesOf(css, link), null, 0));
        p.Text.Append('\n');
        p.Offsets.Add(0);
        p.AfterSpace = true;
    }

    private void AddRoom(double width, double height, HtmlNode node, Css css, HtmlNode? link)
    {
        var p = _text ??= new Gathering();
        p.Runs.Add(new Run(p.Text.Length, 1, css, node, link, _page.PropertiesOf(css, link), new Room(width, height), 0));
        p.Text.Append('\uFFFC');
        p.Offsets.Add(0);
    }

    private static double Raise(Css css) => css.VerticalAlign switch { "super" => css.FontSize * 1.2 / 3 + 1, "sub" => -(css.FontSize * 1.2 / 5 + 1), _ => 0 };

    private int Start(double room, HtmlNode node, Css css, HtmlNode? link)
    {
        var from = _text?.Text.Length ?? 0;
        if (room > 0) AddRoom(room, 0, node, css, link);
        return from;
    }

    private void Finish(int from, double room, HtmlNode node, Css css, HtmlNode? link)
    {
        if (_text is null) return;
        if (room > 0) AddRoom(room, 0, node, css, link);
        // A picture or a block in between has already ended the text this began in.
        if (css.HasPlate && _text.Text.Length > from) _text.Plates.Add((from, _text.Text.Length, css));
    }

    private void EndText(Css block, double x, double width)
    {
        if (_text is not { } p) return;
        _text = null;
        if (!block.KeepSpaces && p.Text.Length > 0 && p.Text[^1] == ' ' && p.Runs[^1] is { Drawn: null } last && !last.Css.KeepSpaces)
        {
            p.Text.Length--;
            p.Offsets.RemoveAt(p.Offsets.Count - 1);
            if (last.Length == 1) p.Runs.RemoveAt(p.Runs.Count - 1);
            else p.Runs[^1] = last with { Length = last.Length - 1 };
        }
        if (p.Text.Length == 0) return;
        Settle();
        var words = new Words(p.Text.ToString(), [.. p.Offsets], p.Runs, p.Plates, block) { Node = p.Runs[0].Node };
        var align = _mode != Mode.Place ? TextAlignment.Left
            : block.Align switch { Alignment.Center or Alignment.BlocksCenter => TextAlignment.Center, Alignment.Right or Alignment.BlocksRight => TextAlignment.Right, _ => TextAlignment.Left };
        var wrap = block.NoWrap || _mode == Mode.Widest ? TextWrapping.NoWrap : _mode == Mode.Narrowest ? TextWrapping.WrapWithOverflow : TextWrapping.Wrap;
        var paragraph = new GenericTextParagraphProperties(FlowDirection.LeftToRight, align, true, false, _page.PropertiesOf(block, null), wrap, double.NaN, 0, 0);
        var narrow = _mode == Mode.Narrowest && p.Runs.All(r => r.Css.BreakAnywhere);
        var room = narrow ? 24 : _mode == Mode.Narrowest ? 1 : Math.Max(1, width);
        var (at, top, widest) = (0, 0.0, 0.0);
        TextLineBreak? before = null;
        while (at < words.Text.Length)
        {
            var line = TextFormatter.Current.FormatLine(words, at, room, paragraph, before);
            if (line is null || line.Length == 0) break;
            var (up, down) = Reach(block, 0);
            foreach (var run in p.Runs)
            {
                if (run.End <= at || run.Start >= at + line.Length) continue;
                var (u, d) = run.Drawn is Room { Size.Height: > 0 } picture ? (picture.Size.Height, 0) : Reach(run.Css, run.Raise);
                (up, down) = (Math.Max(up, u), Math.Max(down, d));
            }
            words.Lines.Add(new Line(line, at, top, up + down, up));
            widest = Math.Max(widest, line.Width);
            top += up + down;
            at += line.Length;
            before = line.TextLineBreak;
            if (narrow) break;
        }
        words.Bounds = new Rect(x, _y, width, top);
        _items.Add(words);
        _y += top;
        _used = Math.Max(_used, Math.Ceiling(widest));
    }

    /// <summary>How far a font reaches over and under the line it stands on, with the leading CSS gives it.</summary>
    private (double Up, double Down) Reach(Css css, double raise)
    {
        var (ascent, descent) = _page.MetricsOf(css);
        var half = (css.Leading - ascent - descent) / 2;
        return (ascent + half + raise, descent + half - raise);
    }

    // ── pictures ─────────────────────────────────────────────────────────────

    private void PlacePicture(HtmlNode node, Css css, Css block, HtmlNode? link, double x, double width)
    {
        if (WebPicture.For(node["src"]) is not { } source || source.Failed)
        {
            if (node["alt"] is { Length: > 0 } alt) AddText(node, alt, css, link, literal: true);
            return;
        }
        if (_mode == Mode.Place) _page.Uses(source);
        var natural = source.Size;
        static double Attribute(string? value) => double.TryParse(value?.TrimEnd('p', 'x', ' '), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;
        // Until it is here, a picture holds the place its attributes promise.
        if (natural.Width <= 0) natural = new Size(Attribute(node["width"]), Attribute(node["height"]));
        var ratio = natural is { Width: > 0, Height: > 0 } ? natural.Width / natural.Height : 0;
        var fixedHeight = css.Height is { IsAuto: false, Percent: false } h ? h.Value : double.NaN;
        var wish = source.Stretches && css.Width.IsAuto && double.IsNaN(fixedHeight) ? width >= Endless ? 300 : width
            : css.Width.IsAuto && !double.IsNaN(fixedHeight) && ratio > 0 ? fixedHeight * ratio : natural.Width;

        if (css.Display == Shown.Inline)
        {
            var wide = css.Width.IsAuto ? wish : css.Width.Percent && width >= Endless ? wish : css.Width.In(width);
            wide = Math.Min(wide, Math.Max(1, width));
            var tall = !double.IsNaN(fixedHeight) ? fixedHeight : ratio > 0 ? wide / ratio : natural.Height;
            AddRoom(wide, tall, node, css, link);
            return;
        }
        EndText(block, x, width);
        var (left, w) = Fit(css, block, width, 0, wish);
        if (_mode != Mode.Place && css.MaxWidth.Percent) w = _mode == Mode.Narrowest ? 0 : w;
        var height = !double.IsNaN(fixedHeight) ? fixedHeight : ratio > 0 ? w / ratio : 0;
        Margin(css.MarginTop.Or(0, 0));
        Settle();
        _items.Add(new Picture(source, css, link) { Node = node, Bounds = new Rect(x + left, _y, w, height) });
        _y += height;
        Margin(css.MarginBottom.Or(0, 0));
        _used = Math.Max(_used, w + css.MarginLeft.Or(0, 0) + css.MarginRight.Or(0, 0));
    }

    // ── lists ────────────────────────────────────────────────────────────────

    private void Mark(HtmlNode item, Css css, int first, double x, double top)
    {
        var kind = css.ListStyle;
        if (kind == "none") return;
        var line = _items.Skip(first).OfType<Words>().FirstOrDefault();
        var (ascent, _) = _page.MetricsOf(css);
        var stands = line is { Lines: [var l, ..] } ? line.Bounds.Y + l.Top + l.Base : top + Reach(css, 0).Up;
        var brush = BrushOf(css.Color);
        if (kind is "disc" or "circle" or "square")
        {
            var offset = Math.Floor(ascent * 2 / 3);
            var size = Math.Floor((offset + 1) / 2);
            _items.Add(new Bullet(kind, brush, null) { Bounds = new Rect(x - offset - 7, stands - ascent + Math.Floor(3 * (ascent - offset) / 2), size, size) });
            return;
        }
        var text = new TextLayout(Numeral(NumberOf(item), kind) + ". ", css.Typeface, css.FontSize, brush);
        _items.Add(new Bullet(kind, brush, text) { Bounds = new Rect(x - text.WidthIncludingTrailingWhitespace, stands - text.Baseline, text.WidthIncludingTrailingWhitespace, text.Height) });
    }

    private static int NumberOf(HtmlNode item)
    {
        var list = item.Parent;
        var number = int.TryParse(list?["start"], out var start) ? start : 1;
        foreach (var other in list?.Children.Where(c => c.Tag == "li") ?? [])
        {
            if (int.TryParse(other["value"], out var own)) number = own;
            if (other == item) return number;
            number++;
        }
        return number;
    }

    private static string Numeral(int n, string kind)
    {
        if (kind is "lower-alpha" or "lower-latin" or "upper-alpha" or "upper-latin" && n > 0)
        {
            var letters = "";
            for (var k = n; k > 0; k = (k - 1) / 26) letters = (char)('a' + (k - 1) % 26) + letters;
            return kind[0] == 'u' ? letters.ToUpperInvariant() : letters;
        }
        if (kind is "lower-roman" or "upper-roman" && n is > 0 and < 4000)
        {
            var roman = "";
            foreach (var (value, sign) in new[] { (1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"), (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i") })
                for (; n >= value; n -= value) roman += sign;
            return kind[0] == 'u' ? roman.ToUpperInvariant() : roman;
        }
        return n.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // ── a block that scrolls sideways, a flex row, a table ───────────────────

    private void Sideways(HtmlNode node, Css css, HtmlNode? link, double x, double width)
    {
        var full = Wish(node, narrowest: false, insideOnly: true);
        if (full <= width + 0.5) { Inside(node, css, link, x, width); return; }
        var outside = _items;
        var scroller = new Scroller(node) { Node = node, Full = full };
        _items = scroller.Inside;
        var top = _y;
        Inside(node, css, link, x, full);
        Settle();
        _items = outside;
        // Its own bar takes room under the text.
        _y += 12;
        scroller.Bounds = new Rect(x, top, width, _y - top);
        foreach (var words in scroller.Inside.OfType<Words>()) words.Within = scroller;
        _items.Add(scroller);
    }

    private void Row(HtmlNode node, Css css, HtmlNode? link, double x, double width)
    {
        var parts = node.Children.Where(c => c.IsText ? !string.IsNullOrWhiteSpace(c.Text) : _page.StyleOf(c).Display != Shown.None).ToList();
        if (parts.Count == 0) return;
        var wishes = parts.Select(p => p.IsText ? TextWidth(p, css) : _page.StyleOf(p).Grow > 0 ? 0 : Wish(p, false)).ToArray();
        var rows = new List<List<int>> { new() };
        var taken = 0.0;
        for (var i = 0; i < parts.Count; i++)
        {
            if (css.Wraps && rows[^1].Count > 0 && taken + css.Gap + wishes[i] > width) { rows.Add([]); taken = 0; }
            taken += wishes[i] + (rows[^1].Count > 0 ? css.Gap : 0);
            rows[^1].Add(i);
        }
        var y = _y;
        foreach (var row in rows)
        {
            var total = row.Sum(i => wishes[i]);
            var free = width - total - css.Gap * (row.Count - 1);
            var grows = row.Sum(i => parts[i].IsText ? 0 : _page.StyleOf(parts[i]).Grow);
            _used = Math.Max(_used, total + css.Gap * (row.Count - 1) + (grows > 0 && _mode == Mode.Widest ? row.Where(i => wishes[i] == 0).Sum(i => Wish(parts[i], false)) : 0));
            var at = x + (grows > 0 || free <= 0 ? 0 : css.Justify switch { "center" => free / 2, "flex-end" or "end" or "right" => free, _ => 0 });
            var between = css.Gap + (grows <= 0 && free > 0 && row.Count > 1 && css.Justify == "space-between" ? free / (row.Count - 1) : 0);
            var laid = new List<(int From, int To, double Height)>();
            foreach (var i in row)
            {
                var part = parts[i];
                var w = wishes[i];
                if (free > 0 && grows > 0 && !part.IsText) w += free * _page.StyleOf(part).Grow / grows;
                else if (free < 0 && total > 0) w = Math.Max(8, w + free * w / total);
                var from = _items.Count;
                var (left, partWidth) = (at, Math.Min(w, width));
                var height = Apart(y, () =>
                {
                    if (part.IsText) { AddText(part, part.Text, css, link); EndText(css, left, partWidth + 1); }
                    else Block(part, _page.StyleOf(part), css, link, left, partWidth, alone: true);
                });
                laid.Add((from, _items.Count, height));
                at += w + between;
            }
            var tall = laid.Max(l => l.Height);
            foreach (var (from, to, height) in laid)
            {
                var down = css.AlignItems switch { "center" => (tall - height) / 2, "flex-end" or "end" => tall - height, _ => 0 };
                if (down > 0) for (var k = from; k < to; k++) _items[k].Move(0, down);
            }
            y += tall + (row == rows[^1] ? 0 : css.Gap);
        }
        _y = y;
    }

    private double TextWidth(HtmlNode text, Css css)
    {
        var trial = new Flow(_page, Mode.Widest);
        trial.AddText(text, text.Text, css, null);
        trial.EndText(css, 0, Endless);
        return trial._used;
    }

    private sealed class Cell(HtmlNode node, Css css, int row, int column, int rows, int columns)
    {
        public readonly HtmlNode Node = node;
        public readonly Css Css = css;
        public readonly int Row = row, Column = column, Rows = rows, Columns = columns;
        public int From, To;
        public double Height;
        public Plate? Plate;
        public double Frame => Css.Padding.Left + Css.Padding.Right + Css.Border.Left + Css.Border.Right;
    }

    private void Table(HtmlNode table, Css css, HtmlNode? link, double x, double width)
    {
        foreach (var caption in table.Children.Where(c => c.Tag == "caption").ToArray()) Block(caption, _page.StyleOf(caption), css, link, x, width, alone: true);
        Settle();

        // Every row in its place: heads first, feet last, whatever order they were written in.
        var rows = new List<HtmlNode>();
        void Take(HtmlNode part) { foreach (var c in part.Children) if (c.Tag == "tr" && _page.StyleOf(c).Display != Shown.None) rows.Add(c); }
        foreach (var part in table.Children.Where(c => c.Tag == "thead")) Take(part);
        foreach (var part in table.Children.Where(c => c.Tag is "tbody" or "tr")) if (part.Tag == "tr") rows.Add(part); else Take(part);
        foreach (var part in table.Children.Where(c => c.Tag == "tfoot")) Take(part);

        var cells = new List<Cell>();
        var filled = new HashSet<(int, int)>();
        var columns = 0;
        for (var r = 0; r < rows.Count; r++)
        {
            var c = 0;
            foreach (var node in rows[r].Children.Where(n => n.Tag is "td" or "th"))
            {
                while (filled.Contains((r, c))) c++;
                int Span(string name, int most) => int.TryParse(node[name], out var n) ? Math.Clamp(n, 1, most) : 1;
                var cell = new Cell(node, _page.StyleOf(node), r, c, Span("rowspan", rows.Count - r), Span("colspan", 60));
                for (var i = 0; i < cell.Rows; i++) for (var k = 0; k < cell.Columns; k++) filled.Add((r + i, c + k));
                cells.Add(cell);
                c += cell.Columns;
                columns = Math.Max(columns, c);
            }
        }
        if (columns == 0) return;

        // Neighbours share a border, so a column is one border narrower than its cells.
        var line = cells.Max(c => c.Css.Border.Right);
        var least = new double[columns];
        var most = new double[columns];
        foreach (var cell in cells.OrderBy(c => c.Columns))
        {
            var set = cell.Css.Width is { IsAuto: false, Percent: false } w ? w.Value : cell.Css.Width is { Percent: true } p && width < Endless ? p.In(width) : 0;
            var min = Wish(cell.Node, true, insideOnly: true) + cell.Frame - line;
            var max = Math.Max(min, Math.Max(set, Wish(cell.Node, false, insideOnly: true)) + cell.Frame - line);
            Spread(least, cell, min);
            Spread(most, cell, max);
        }
        var room = width - line;
        var (sumLeast, sumMost) = (least.Sum(), Math.Max(1, most.Sum()));
        _used = Math.Max(_used, (_mode == Mode.Narrowest ? sumLeast : sumMost) + line);
        var wide = !css.Width.IsAuto && width < Endless;
        var sizes = new double[columns];
        for (var i = 0; i < columns; i++)
            sizes[i] = sumMost <= room ? wide ? most[i] * room / sumMost : most[i]
                : sumLeast >= room ? least[i] * room / Math.Max(1, sumLeast)
                : least[i] + (most[i] - least[i]) * (room - sumLeast) / Math.Max(1, sumMost - sumLeast);
        var lefts = new double[columns + 1];
        for (var i = 0; i < columns; i++) lefts[i + 1] = lefts[i] + sizes[i];

        var heights = new double[rows.Count];
        foreach (var cell in cells)
        {
            var w = lefts[Math.Min(columns, cell.Column + cell.Columns)] - lefts[cell.Column] + line;
            cell.From = _items.Count;
            if (cell.Css.HasPlate || _page.StyleOf(rows[cell.Row]).Background is not null) _items.Add(cell.Plate = new Plate(Backed(cell, rows)) { Node = cell.Node });
            var (left, inner) = (x + lefts[cell.Column] + cell.Css.Border.Left + cell.Css.Padding.Left, Math.Max(1, w - cell.Frame));
            cell.Height = Apart(0, () => Inside(cell.Node, cell.Css, link, left, inner))
                + cell.Css.Padding.Top + cell.Css.Padding.Bottom + cell.Css.Border.Top + cell.Css.Border.Bottom;
            cell.To = _items.Count;
            if (cell.Rows == 1) heights[cell.Row] = Math.Max(heights[cell.Row], cell.Height - line);
        }
        foreach (var cell in cells.Where(c => c.Rows > 1))
        {
            var short_ = cell.Height - line - heights.Skip(cell.Row).Take(cell.Rows).Sum();
            if (short_ > 0) heights[cell.Row + cell.Rows - 1] += short_;
        }
        var tops = new double[rows.Count + 1];
        for (var r = 0; r < rows.Count; r++) tops[r + 1] = tops[r] + heights[r];
        foreach (var cell in cells)
        {
            var (top, tall) = (_y + tops[cell.Row], tops[cell.Row + cell.Rows] - tops[cell.Row] + line);
            var align = cell.Css.VerticalAlign is "baseline" ? _page.StyleOf(rows[cell.Row]).VerticalAlign : cell.Css.VerticalAlign;
            var down = align switch { "top" => 0, "bottom" => tall - cell.Height, _ => (tall - cell.Height) / 2 };
            for (var i = cell.From; i < cell.To; i++)
                if (_items[i] != cell.Plate) _items[i].Move(0, top + cell.Css.Border.Top + cell.Css.Padding.Top + down);
            if (cell.Plate is not null)
                cell.Plate.Bounds = new Rect(x + lefts[cell.Column], top, lefts[Math.Min(columns, cell.Column + cell.Columns)] - lefts[cell.Column] + line, tall);
        }
        _y += tops[^1] + line;
    }

    private Css Backed(Cell cell, List<HtmlNode> rows)
    {
        if (cell.Css.Background is not null || _page.StyleOf(rows[cell.Row]).Background is not { } back) return cell.Css;
        return _page.WithBackground(cell.Node, back);
    }

    private static void Spread(double[] columns, Cell cell, double want)
    {
        var have = 0.0;
        for (var i = 0; i < cell.Columns; i++) have += columns[cell.Column + i];
        if (want <= have) return;
        for (var i = 0; i < cell.Columns; i++) columns[cell.Column + i] += (want - have) / cell.Columns;
    }
}
