// The style sheet of a description page, as far as descriptions need one: the page's own <style> blocks are read and applied, so
// the text looks as the Windows launcher's page says, whatever that sheet says next.
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Media;

namespace CloudLauncher.Html;

internal sealed class CssSheet
{
    /// <summary>One "tag#id.class[attr]:state" of a selector.</summary>
    private sealed class Compound
    {
        public string? Tag, Id;
        public readonly List<string> Classes = [], Attributes = [];
        public readonly List<Compound> Not = [];
        public bool Hover, First, Last, Never;
        /// <summary>Whether what follows must be a child of this, not just somewhere in it.</summary>
        public bool Child;
        public string Pseudo = "";

        public int Specificity => (Id is null ? 0 : 100) + 10 * (Classes.Count + Attributes.Count + Not.Count + (Hover ? 1 : 0) + (First ? 1 : 0) + (Last ? 1 : 0))
                                  + (Tag is null ? 0 : 1) + (Pseudo.Length > 0 ? 1 : 0);

        public bool Matches(HtmlNode node, bool hover)
        {
            if (Never || node.IsText || (Hover && !hover)) return false;
            if (Tag is not null && Tag != node.Tag) return false;
            if (Id is not null && node["id"] != Id) return false;
            foreach (var c in Classes) if (!node.HasClass(c)) return false;
            foreach (var a in Attributes)
            {
                var eq = a.IndexOf('=');
                if (eq < 0 ? node[a] is null : node[a[..eq]] != a[(eq + 1)..].Trim('"', '\'')) return false;
            }
            if (First && node.Parent?.Children.FirstOrDefault(c => !c.IsText) != node) return false;
            if (Last && node.Parent?.Children.LastOrDefault(c => !c.IsText) != node) return false;
            return Not.All(n => !n.Matches(node, hover));
        }
    }

    private sealed record Rule(Compound[] Chain, int Weight, List<(string Name, string Value)> Declarations)
    {
        public Compound Last => Chain[^1];

        public bool Matches(HtmlNode node, bool hover) => Last.Matches(node, hover) && Above(Chain.Length - 2, node.Parent, hover);

        private bool Above(int i, HtmlNode? node, bool hover)
        {
            if (i < 0) return true;
            for (; node is not null; node = node.Parent)
            {
                if (Chain[i].Matches(node, hover) && Above(i - 1, node.Parent, hover)) return true;
                if (Chain[i].Child) return false;
            }
            return false;
        }
    }

    private readonly Dictionary<string, List<Rule>> _rules = new(StringComparer.Ordinal) { [""] = [], ["before"] = [], ["after"] = [] };
    private int _count;
    public Color? Selection { get; private set; }

    public CssSheet Add(string css, int origin = 1)
    {
        var i = 0;
        css = Strip(css);
        while (i < css.Length)
        {
            var open = css.IndexOf('{', i);
            if (open < 0) break;
            var head = css[i..open].Trim();
            if (head.StartsWith('@'))
            {
                var depth = 1;
                for (i = open + 1; i < css.Length && depth > 0; i++) depth += css[i] switch { '{' => 1, '}' => -1, _ => 0 };
                continue;
            }
            var close = css.IndexOf('}', open);
            if (close < 0) close = css.Length;
            var declarations = Declarations(css[(open + 1)..close]);
            foreach (var selector in head.Split(','))
            {
                if (selector.Trim() == "::selection")
                    Selection = declarations.Where(d => d.Name == "background-color").Select(d => Css.ParseColor(d.Value)).LastOrDefault();
                else if (Chain(selector) is { Length: > 0 } chain)
                    _rules[chain[^1].Pseudo].Add(new Rule(chain, origin * Author + chain.Sum(c => c.Specificity) * 1000 + Math.Min(999, _count++), declarations));
            }
            i = close + 1;
        }
        return this;
    }

    private static string Strip(string css)
    {
        for (int at; (at = css.IndexOf("/*", StringComparison.Ordinal)) >= 0;)
        {
            var end = css.IndexOf("*/", at + 2, StringComparison.Ordinal);
            css = css[..at] + (end < 0 ? "" : css[(end + 2)..]);
        }
        return css;
    }

    private static Compound[] Chain(string selector)
    {
        var chain = new List<Compound>();
        var child = false;
        foreach (var part in selector.Replace(">", " > ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ">") { if (chain.Count > 0) chain[^1].Child = true; child = true; continue; }
            chain.Add(Read(part));
            child = false;
        }
        return child ? [] : [.. chain];
    }

    private static Compound Read(string s)
    {
        var c = new Compound();
        var i = 0;
        string Name() { var from = i; while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '-' or '_')) i++; return s[from..i]; }
        while (i < s.Length)
        {
            switch (s[i])
            {
                case '*': i++; break;
                case '.': i++; c.Classes.Add(Name()); break;
                case '#': i++; c.Id = Name(); break;
                case '[': var end = s.IndexOf(']', i); if (end < 0) end = s.Length - 1; c.Attributes.Add(s[(i + 1)..end]); i = end + 1; break;
                case ':':
                    while (i < s.Length && s[i] == ':') i++;
                    var name = Name();
                    var argument = "";
                    if (i < s.Length && s[i] == '(') { var stop = s.IndexOf(')', i); if (stop < 0) stop = s.Length; argument = s[(i + 1)..stop]; i = Math.Min(s.Length, stop + 1); }
                    switch (name)
                    {
                        case "hover": c.Hover = true; break;
                        case "first-child": c.First = true; break;
                        case "last-child": c.Last = true; break;
                        case "before" or "after": c.Pseudo = name; break;
                        case "not": c.Not.Add(Read(argument.Trim())); break;
                        default: c.Never = true; break;
                    }
                    break;
                default:
                    if (!char.IsLetter(s[i])) { c.Never = true; return c; }
                    c.Tag = Name().ToLowerInvariant();
                    break;
            }
        }
        return c;
    }

    private const int Author = 1_000_000;

    /// <summary>What the sheet says about an element, longhand properties only; the later and the more particular rule wins.
    /// <paramref name="hints"/> are what the element's own attributes ask for (align, width, ...): any rule of the page goes over them.</summary>
    public Dictionary<string, string> For(HtmlNode node, string pseudo = "", bool hover = false, IEnumerable<(string Name, string Value)>? hints = null)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        List<Rule>? hits = null;
        foreach (var rule in _rules[pseudo]) if (rule.Matches(node, hover)) (hits ??= []).Add(rule);
        hits?.Sort((a, b) => a.Weight.CompareTo(b.Weight));
        foreach (var hit in hits ?? [])
        {
            if (hit.Weight >= Author) Hint();
            foreach (var (name, value) in hit.Declarations) found[name] = value;
        }
        Hint();
        return found;

        void Hint()
        {
            foreach (var (name, value) in hints ?? []) found[name] = value;
            hints = null;
        }
    }

    private static readonly string[] Sides = ["top", "right", "bottom", "left"];

    /// <summary>"a: b; c: d", with the shorthands taken apart.</summary>
    public static List<(string Name, string Value)> Declarations(string block)
    {
        var list = new List<(string, string)>();
        foreach (var part in Split(block, ';'))
        {
            var colon = part.IndexOf(':');
            if (colon < 0) continue;
            var name = part[..colon].Trim().ToLowerInvariant();
            var value = part[(colon + 1)..].Replace("!important", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (value.Length == 0) continue;
            switch (name)
            {
                case "margin" or "padding": Four(name + "-{0}", value); break;
                case "border-width" or "border-style" or "border-color": Four("border-{0}-" + name["border-".Length..], value); break;
                case "border-radius":
                    var corners = Words(value.Split('/')[0]);
                    string Corner(int i) => corners[corners.Count > i ? i : corners.Count > i - 2 && i >= 2 ? i - 2 : corners.Count > 1 && i == 3 ? 1 : 0];
                    for (var i = 0; i < 4 && corners.Count > 0; i++) list.Add(("border-radius-" + i, Corner(i)));
                    break;
                case "border": foreach (var side in Sides) Border(side, value); break;
                case "border-top" or "border-right" or "border-bottom" or "border-left": Border(name["border-".Length..], value); break;
                case "background":
                    foreach (var word in Words(value)) if (Css.ParseColor(word) is not null) list.Add(("background-color", word));
                    if (value is "none") list.Add(("background-color", "transparent"));
                    break;
                case "text-decoration" or "text-decoration-line": list.Add(("text-decoration", value.ToLowerInvariant())); break;
                case "list-style" or "list-style-type": list.Add(("list-style-type", Words(value).FirstOrDefault() ?? "disc")); break;
                case "overflow": list.Add(("overflow-x", value)); break;
                case "flex": list.Add(("flex-grow", value is "none" or "auto" ? "0" : Words(value)[0])); break;
                default: list.Add((name, value)); break;
            }
        }
        return list;

        void Four(string pattern, string value)
        {
            var words = Words(value);
            if (words.Count == 0) return;
            string At(int i) => words.Count > i ? words[i] : i == 3 && words.Count > 1 ? words[1] : words[0];
            for (var i = 0; i < 4; i++) list.Add((string.Format(CultureInfo.InvariantCulture, pattern, Sides[i]), i == 2 && words.Count < 3 ? words[0] : At(i)));
        }

        void Border(string side, string value)
        {
            var (width, style, color) = ("3px", "none", "");
            foreach (var word in Words(value))
            {
                if (word is "none" or "hidden" or "solid" or "dashed" or "dotted" or "double" or "groove" or "ridge" or "inset" or "outset") style = word;
                else if (char.IsDigit(word[0]) || word[0] == '.') width = word;
                else if (Css.ParseColor(word) is not null) color = word;
            }
            list.Add(($"border-{side}-width", width));
            list.Add(($"border-{side}-style", style));
            if (color.Length > 0) list.Add(($"border-{side}-color", color));
        }
    }

    /// <summary>Words of a value; brackets and quotes hold theirs together.</summary>
    public static List<string> Words(string value) => Split(value, ' ');

    private static List<string> Split(string text, char by)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        var depth = 0;
        var quote = '\0';
        foreach (var ch in text)
        {
            if (quote != '\0') { if (ch == quote) quote = '\0'; }
            else if (ch is '"' or '\'') quote = ch;
            else if (ch == '(') depth++;
            else if (ch == ')') depth--;
            else if (depth <= 0 && (ch == by || (by == ' ' && char.IsWhiteSpace(ch)))) { if (sb.Length > 0) parts.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(ch);
        }
        if (sb.Length > 0) parts.Add(sb.ToString());
        return parts;
    }

    /// <summary>What a browser does without being told, for the tags descriptions use.</summary>
    public static CssSheet ForPage(string pageCss) => new CssSheet().Add("""
        address,article,aside,blockquote,center,details,dialog,dd,dir,div,dl,dt,fieldset,figcaption,figure,footer,form,h1,h2,h3,h4,h5,h6,header,hgroup,hr,
        html,body,legend,listing,main,menu,nav,ol,p,pre,search,section,summary,ul{display:block}
        li{display:list-item}
        head,style,script,title,meta,link,template,area,base,datalist,param,rp,noscript{display:none}
        table{display:table;margin:0} tr{display:table-row} td,th{display:table-cell;padding:1px} thead,tbody,tfoot{display:table-row-group}
        caption{display:table-caption;text-align:-webkit-center} col,colgroup{display:none}
        th{font-weight:bold;text-align:center}
        p{margin:1em 0}
        h1{font-size:2em;margin:0.67em 0;font-weight:bold} h2{font-size:1.5em;margin:0.83em 0;font-weight:bold} h3{font-size:1.17em;margin:1em 0;font-weight:bold}
        h4{margin:1.33em 0;font-weight:bold} h5{font-size:0.83em;margin:1.67em 0;font-weight:bold} h6{font-size:0.67em;margin:2.33em 0;font-weight:bold}
        blockquote,figure{margin:1em 40px} dl{margin:1em 0} dd{margin-left:40px}
        ul,ol,menu,dir{margin:1em 0;padding-left:40px} ul,menu,dir{list-style-type:disc} ol{list-style-type:decimal}
        ul ul,ol ul{list-style-type:circle} ul ul ul,ul ol ul,ol ul ul,ol ol ul{list-style-type:square}
        b,strong{font-weight:bold} i,em,cite,var,dfn,address{font-style:italic}
        u,ins{text-decoration:underline} s,strike,del{text-decoration:line-through}
        small,sub,sup{font-size:smaller} big{font-size:larger} sub{vertical-align:sub} sup{vertical-align:super}
        code,kbd,samp,tt,pre,listing,xmp{font-family:monospace} kbd,samp,tt,pre,listing{font-size:0.8125em}
        pre,listing,xmp{white-space:pre;margin:1em 0} nobr{white-space:nowrap}
        mark{background:yellow;color:black} center{text-align:-webkit-center} hr{border:1px solid gray;margin:0.5em 0}
        fieldset{border:2px solid gray;margin:0 2px;padding:0.35em 0.75em 0.625em}
        button{font-family:sans-serif;text-align:center}
        """, origin: 0).Add(pageCss);
}

internal enum Alignment { Left, Center, Right, Justify, BlocksCenter, BlocksRight }
internal enum Shown { None, Inline, Block, ListItem, Table, Flex, Other }

/// <summary>A length that may be a share of the room there is, or left to the layout.</summary>
internal readonly record struct Length(double Value, bool Percent)
{
    public static readonly Length Auto = new(double.NaN, false);
    public bool IsAuto => double.IsNaN(Value);
    public double In(double room) => Percent ? room * Value / 100 : Value;
    public double Or(double room, double otherwise) => IsAuto ? otherwise : In(room);
}

internal struct Edges { public double Top, Right, Bottom, Left; public readonly bool Any => Top > 0 || Right > 0 || Bottom > 0 || Left > 0; }

/// <summary>The style of one element, worked out.</summary>
internal sealed class Css
{
    // handed down to what is inside
    public Color Color = Colors.Black;
    public double FontSize = 16;
    public bool Mono, Italic;
    public int Weight = 400;
    /// <summary>A multiple of the font size, or pixels when negative.</summary>
    public double LineHeight = 1.2;
    public Alignment Align;
    public bool KeepSpaces, NoWrap, BreakAnywhere;
    public string ListStyle = "disc";
    public bool Underline, Strike;

    // its own
    public Shown Display = Shown.Inline;
    public Length MarginTop, MarginRight, MarginBottom, MarginLeft;
    public Edges Padding, Border;
    public readonly Color[] BorderColors = new Color[4];
    public CornerRadius Radius;
    public Color? Background;
    public Length Width = Length.Auto, Height = Length.Auto, MaxWidth = Length.Auto, MinWidth = Length.Auto;
    public bool BorderBox, Scrolls, Hidden, Pointer;
    public string VerticalAlign = "baseline";
    public double Gap, Grow, Opacity = 1;
    public string AlignItems = "stretch", Justify = "flex-start";
    public bool Wraps;
    public string Content = "";

    /// <summary>The pages ask for "Segoe UI", which a browser takes as the older of the two.</summary>
    public FontFamily Family => Mono ? Wpf.WpfFonts.Mono : Wpf.WpfFonts.Plain;
    public Typeface Typeface => new(Family, Italic ? FontStyle.Italic : FontStyle.Normal, (FontWeight)Weight);
    public double Leading => LineHeight < 0 ? -LineHeight : LineHeight * FontSize;
    public bool HasPlate => Background is { A: > 0 } || Border.Any;

    public Css With(Color background)
    {
        var copy = (Css)MemberwiseClone();
        copy.Background = background;
        return copy;
    }

    public static Css Compute(Css? parent, Dictionary<string, string> say)
    {
        parent ??= new Css();
        var css = new Css
        {
            Color = parent.Color, FontSize = parent.FontSize, Mono = parent.Mono, Italic = parent.Italic, Weight = parent.Weight, LineHeight = parent.LineHeight,
            Align = parent.Align, KeepSpaces = parent.KeepSpaces, NoWrap = parent.NoWrap, BreakAnywhere = parent.BreakAnywhere, ListStyle = parent.ListStyle,
            Underline = parent.Underline, Strike = parent.Strike, Pointer = parent.Pointer,
        };
        string? Get(string name) => say.TryGetValue(name, out var v) ? v : null;

        if (Get("font-size") is { } size) css.FontSize = Size(size, parent.FontSize);
        if (Get("color") is { } color && ParseColor(color) is { } c) css.Color = c;
        if (Get("font-family") is { } family)
            css.Mono = family.Contains("mono", StringComparison.OrdinalIgnoreCase) || family.Contains("Consolas", StringComparison.OrdinalIgnoreCase) || family.Contains("Courier", StringComparison.OrdinalIgnoreCase);
        if (Get("font-weight") is { } weight)
            css.Weight = weight switch { "bold" => 700, "normal" => 400, "bolder" => Math.Max(700, parent.Weight), "lighter" => 400, _ => int.TryParse(weight, out var w) ? w : css.Weight };
        if (Get("font-style") is { } style) css.Italic = style is "italic" or "oblique";
        if (Get("line-height") is { } leading)
            css.LineHeight = double.TryParse(leading, NumberStyles.Float, CultureInfo.InvariantCulture, out var factor) ? factor
                : leading == "normal" ? 1.35 : -Math.Max(0, css.Px(leading, css.FontSize));
        if (Get("text-align") is { } align)
            css.Align = align switch
            {
                "center" => Alignment.Center, "right" or "end" => Alignment.Right, "justify" => Alignment.Justify,
                "-webkit-center" => Alignment.BlocksCenter, "-webkit-right" => Alignment.BlocksRight, "inherit" => css.Align, _ => Alignment.Left,
            };
        if (Get("white-space") is { } white) (css.KeepSpaces, css.NoWrap) = (white is "pre" or "pre-wrap" or "break-spaces", white is "pre" or "nowrap");
        if (Get("word-break") is "break-word" or "break-all" || Get("overflow-wrap") is "anywhere") css.BreakAnywhere = true;
        if (Get("list-style-type") is { } bullet) css.ListStyle = bullet;
        if (Get("cursor") is { } cursor) css.Pointer = cursor == "pointer";
        if (Get("text-decoration") is { } decoration)
        {
            if (decoration.Contains("underline", StringComparison.Ordinal)) css.Underline = true;
            if (decoration.Contains("line-through", StringComparison.Ordinal)) css.Strike = true;
        }

        css.Display = (Get("display") ?? "inline") switch
        {
            "none" => Shown.None, "inline" or "inline-block" or "inline-flex" or "contents" or "ruby" => Shown.Inline, "list-item" => Shown.ListItem,
            "table" or "inline-table" => Shown.Table, "flex" or "grid" => Shown.Flex, "table-row" or "table-cell" or "table-row-group" or "table-caption" => Shown.Other,
            _ => Shown.Block,
        };
        css.MarginTop = css.Len(Get("margin-top"));
        css.MarginRight = css.Len(Get("margin-right"));
        css.MarginBottom = css.Len(Get("margin-bottom"));
        css.MarginLeft = css.Len(Get("margin-left"));
        css.Padding = new Edges { Top = P("padding-top"), Right = P("padding-right"), Bottom = P("padding-bottom"), Left = P("padding-left") };
        css.Border = new Edges { Top = B("top", 0), Right = B("right", 1), Bottom = B("bottom", 2), Left = B("left", 3) };
        css.Radius = new CornerRadius(P("border-radius-0"), P("border-radius-1"), P("border-radius-2"), P("border-radius-3"));
        if (Get("background-color") is { } back && ParseColor(back) is { } bg) css.Background = bg;
        css.Width = css.Len(Get("width"), Length.Auto);
        css.Height = css.Len(Get("height"), Length.Auto);
        css.MaxWidth = css.Len(Get("max-width"), Length.Auto);
        css.MinWidth = css.Len(Get("min-width"), Length.Auto);
        css.BorderBox = Get("box-sizing") == "border-box";
        css.Scrolls = Get("overflow-x") is "auto" or "scroll";
        css.Hidden = Get("visibility") == "hidden";
        css.VerticalAlign = Get("vertical-align") ?? "baseline";
        css.Gap = P("gap");
        css.Grow = double.TryParse(Get("flex-grow"), NumberStyles.Float, CultureInfo.InvariantCulture, out var grow) ? grow : 0;
        css.Wraps = Get("flex-wrap") == "wrap";
        css.AlignItems = Get("align-items") ?? "stretch";
        css.Justify = Get("justify-content") ?? "flex-start";
        if (double.TryParse(Get("opacity"), NumberStyles.Float, CultureInfo.InvariantCulture, out var opacity)) css.Opacity = Math.Clamp(opacity, 0, 1);
        css.Content = Unquote(Get("content") ?? "");
        return css;

        double P(string name) => Get(name) is { } v ? Math.Max(0, css.Px(v, css.FontSize)) : 0;
        double B(string side, int i)
        {
            if (Get($"border-{side}-style") is not { } kind || kind is "none" or "hidden") return 0;
            css.BorderColors[i] = Get($"border-{side}-color") is { } c1 && ParseColor(c1) is { } c2 ? c2 : css.Color;
            return Get($"border-{side}-width") is { } v ? Math.Max(0, css.Px(v, css.FontSize)) : 3;
        }
    }

    private Length Len(string? value, Length? otherwise = null)
    {
        if (value is null) return otherwise ?? new Length(0, false);
        if (value is "auto" or "none" or "fit-content" or "max-content" or "min-content" or "initial" or "unset") return Length.Auto;
        if (value.EndsWith('%') && Number(value[..^1]) is { } share) return new Length(share, true);
        var px = Px(value, FontSize);
        return double.IsNaN(px) ? otherwise ?? new Length(0, false) : new Length(px, false);
    }

    private double Px(string value, double em)
    {
        value = value.Trim().ToLowerInvariant();
        if (value is "thin") return 1;
        if (value is "medium") return 3;
        if (value is "thick") return 5;
        (string Unit, double Factor)[] units = [("rem", 16), ("em", em), ("px", 1), ("pt", 4 / 3.0), ("%", em / 100), ("vw", 9), ("vh", 7), ("ch", em * 0.55), ("ex", em * 0.5), ("cm", 37.8), ("mm", 3.78), ("in", 96)];
        foreach (var (unit, factor) in units)
            if (value.EndsWith(unit, StringComparison.Ordinal)) return Number(value[..^unit.Length]) is { } n ? n * factor : double.NaN;
        return Number(value) ?? double.NaN;
    }

    private static double Size(string value, double parent) => value switch
    {
        "smaller" => parent / 1.2, "larger" => parent * 1.2, "xx-small" => 9, "x-small" => 10, "small" => 13, "medium" => 16, "large" => 18, "x-large" => 24,
        "xx-large" => 32, "xxx-large" => 48, _ => new Css().Px(value, parent) is var px && px is > 0 and < 400 ? px : parent,
    };

    private static double? Number(string text) => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    public static Color? ParseColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (value[0] == '#')
        {
            var hex = value[1..];
            if (hex.Length is 3 or 4) hex = string.Concat(hex.Select(ch => new string(ch, 2)));
            if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n)) return null;
            return hex.Length == 6 ? Color.FromUInt32(0xFF000000 | n) : Color.FromUInt32((n >> 8) | (n << 24));
        }
        var bracket = value.IndexOf('(');
        if (bracket > 0)
        {
            var kind = value[..bracket].ToLowerInvariant();
            var parts = value[(bracket + 1)..].TrimEnd(')').Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || kind is not ("rgb" or "rgba" or "hsl" or "hsla")) return null;
            double Part(int i, double full) => Number(parts[i].TrimEnd('%').Replace("deg", "")) is { } v ? parts[i].EndsWith('%') ? v / 100 * full : v : 0;
            var alpha = parts.Length > 3 ? Math.Clamp(Part(3, 1), 0, 1) : 1;
            if (kind.StartsWith("hsl", StringComparison.Ordinal)) return new HslColor(alpha, (Part(0, 360) % 360 + 360) % 360, Part(1, 1), Part(2, 1)).ToRgb();
            byte Channel(int i) => (byte)Math.Clamp(Math.Round(Part(i, 255)), 0, 255);
            return Color.FromArgb((byte)Math.Round(alpha * 255), Channel(0), Channel(1), Channel(2));
        }
        if (value is "transparent") return Colors.Transparent;
        return value.All(char.IsAsciiLetter) && Color.TryParse(value, out var named) ? named : null;
    }

    /// <summary>The text of a CSS string; "\25BE " is a character and takes the space after it with it.</summary>
    private static string Unquote(string value)
    {
        if (value.Length < 2 || value[0] is not ('"' or '\'')) return "";
        value = value[1..^1];
        var sb = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\') { sb.Append(value[i]); continue; }
            var from = ++i;
            while (i < value.Length && i - from < 6 && char.IsAsciiHexDigit(value[i])) i++;
            if (i > from) { sb.Append(char.ConvertFromUtf32(int.Parse(value[from..i], NumberStyles.HexNumber, CultureInfo.InvariantCulture))); if (i < value.Length && value[i] != ' ') i--; }
            else if (i < value.Length) sb.Append(value[i]);
        }
        return sb.ToString();
    }
}
