// A description page: its tree, its style sheet, and what the layout and the drawing ask of both.
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace CloudLauncher.Html;

internal sealed class HtmlPage
{
    private readonly CssSheet _sheet;
    private readonly Dictionary<HtmlNode, Css> _styles = [];
    private readonly Dictionary<HtmlNode, Css?> _befores = [];
    private readonly Dictionary<HtmlNode, SolidColorBrush> _links = [];
    private readonly Dictionary<(Css, HtmlNode?), TextRunProperties> _properties = [];
    private readonly Dictionary<(Typeface, double), (double, double)> _metrics = [];

    public HtmlNode Document { get; }
    /// <summary>What is laid out: the page's body, or the writing surface of the editor's page.</summary>
    public HtmlNode Body { get; }
    public Color Background { get; }
    public Color Selection { get; }
    /// <summary>The pictures the last layout asked for.</summary>
    public HashSet<WebPicture> Pictures { get; } = [];

    public HtmlPage(string html, string? bodyId = null)
    {
        Document = HtmlParser.Parse(html);
        _sheet = CssSheet.ForPage(string.Concat(Document.All().Where(n => n.Tag == "style").Select(n => n.InnerText())));
        var body = Document.All().FirstOrDefault(n => n.Tag == "body") ?? Document;
        Background = StyleOf(body).Background ?? Colors.Transparent;
        Selection = _sheet.Selection ?? Color.FromArgb(0x66, 0x33, 0x8F, 0xFF);
        Body = bodyId is null ? body : body.All().FirstOrDefault(n => n["id"] == bodyId) ?? body;
        HtmlParser.Revive(Body);
    }

    /// <summary>Forgets what was worked out from the tree, after the tree changed.</summary>
    public void Changed()
    {
        _styles.Clear();
        _befores.Clear();
        _properties.Clear();
        _links.Clear();
    }

    public void Uses(WebPicture picture) => Pictures.Add(picture);

    public Css StyleOf(HtmlNode node)
    {
        if (_styles.TryGetValue(node, out var known)) return known;
        var parent = node.Parent is { Tag: not "#root" } above ? StyleOf(above) : null;
        var say = _sheet.For(node, hints: Hints(node));
        if (node["style"] is { Length: > 0 } own) foreach (var (name, value) in CssSheet.Declarations(own)) say[name] = value;
        return _styles[node] = Css.Compute(parent, say);
    }

    public Css? Before(HtmlNode node, Css css)
    {
        if (_befores.TryGetValue(node, out var known)) return known;
        var say = _sheet.For(node, "before");
        var before = say.Count == 0 ? null : Css.Compute(css, say);
        return _befores[node] = before is { Content.Length: > 0 } ? before : null;
    }

    public Css WithBackground(HtmlNode node, Color background) => StyleOf(node).With(background);

    /// <summary>What a tag's old-style attributes mean in CSS.</summary>
    private static IEnumerable<(string, string)>? Hints(HtmlNode node)
    {
        if (node.Attributes is null) return null;
        var hints = new List<(string, string)>();
        foreach (var (name, raw) in node.Attributes)
        {
            var value = raw.Trim().ToLowerInvariant();
            switch (name)
            {
                case "hidden": hints.Add(("display", "none")); break;
                case "align" when node.Tag == "table":
                    if (value is "center" or "right") hints.Add(("margin-left", "auto"));
                    if (value is "center") hints.Add(("margin-right", "auto"));
                    break;
                case "align" when node.Tag is not ("img" or "iframe" or "hr"):
                    // Paragraphs, divs and cells centre the blocks in them too, a heading only its text.
                    var blocks = node.Tag is "p" or "div" or "td" or "th" or "tr" or "tbody" or "thead" or "tfoot";
                    hints.Add(("text-align", value is "center" or "middle" ? blocks ? "-webkit-center" : "center" : value is "right" && blocks ? "-webkit-right" : value));
                    break;
                case "valign": hints.Add(("vertical-align", value)); break;
                case "bgcolor": hints.Add(("background-color", raw.Trim())); break;
                case "color" when node.Tag == "font": hints.Add(("color", raw.Trim())); break;
                case "size" when node.Tag == "font":
                    hints.Add(("font-size", value.TrimStart('+') switch { "1" when value[0] != '+' => "x-small", "2" when value[0] != '+' => "small", "3" => "medium", "4" or "1" => "large", "5" or "2" => "x-large", "6" => "xx-large", "7" => "xxx-large", _ => "smaller" }));
                    break;
                case "width" or "height" when node.Tag is "img" or "table" or "td" or "th" or "hr" or "col": hints.Add((name, value)); break;
                case "nowrap": hints.Add(("white-space", "nowrap")); break;
                case "type" when node.Tag is "ol" or "ul" or "li":
                    hints.Add(("list-style-type", raw switch { "a" => "lower-alpha", "A" => "upper-alpha", "i" => "lower-roman", "I" => "upper-roman", "1" => "decimal", _ => value }));
                    break;
            }
        }
        return hints.Count == 0 ? null : hints;
    }

    // ── text ─────────────────────────────────────────────────────────────────

    /// <summary>A link has a brush of its own, so it can light up under the mouse without the page being laid out again.</summary>
    public SolidColorBrush BrushOf(HtmlNode link) => _links.TryGetValue(link, out var brush) ? brush : _links[link] = new SolidColorBrush(StyleOf(link).Color);

    /// <summary>What the page says about a link while the mouse is over it.</summary>
    public (Color Color, bool Underline) Hovered(HtmlNode link)
    {
        var css = StyleOf(link);
        var over = Css.Compute(link.Parent is { Tag: not "#root" } p ? StyleOf(p) : null, _sheet.For(link, hover: true));
        return (over.Color, over.Underline && !css.Underline);
    }

    public TextRunProperties PropertiesOf(Css css, HtmlNode? link)
    {
        if (_properties.TryGetValue((css, link), out var known)) return known;
        IBrush brush = link is not null && StyleOf(link).Color == css.Color ? BrushOf(link) : Flow.BrushOf(css.Color);
        TextDecorationCollection? lines = null;
        if (css.Underline) lines = [.. TextDecorations.Underline];
        if (css.Strike) lines = [.. lines ?? [], .. TextDecorations.Strikethrough];
        var stands = css.VerticalAlign switch { "super" => BaselineAlignment.Superscript, "sub" => BaselineAlignment.Subscript, _ => BaselineAlignment.Baseline };
        return _properties[(css, link)] = new GenericTextRunProperties(css.Typeface, null, css.FontSize, lines, brush, null, stands, CultureInfo.InvariantCulture);
    }

    /// <summary>How far the font reaches over and under its line, in whole pixels as a browser counts them.</summary>
    public (double Ascent, double Descent) MetricsOf(Css css)
    {
        var key = (css.Typeface, css.FontSize);
        if (_metrics.TryGetValue(key, out var known)) return known;
        var m = css.Typeface.GlyphTypeface.Metrics;
        var scale = css.FontSize / m.DesignEmHeight;
        return _metrics[key] = (Math.Round(-m.Ascent * scale), Math.Round(m.Descent * scale));
    }

    // ── what the page's buttons do ───────────────────────────────────────────

    /// <summary>Where commands can be run, a command block is a link that runs it.</summary>
    public void MakeCommandsRun()
    {
        foreach (var block in Body.All().Where(n => n.Tag == "div" && n.HasClass("mc-cmd")).ToArray())
        {
            var label = block.All().FirstOrDefault(n => n.HasClass("mc-cmd-label"))?.InnerText().Trim();
            var command = block.All().FirstOrDefault(n => n.Tag == "code")?.InnerText().Trim();
            if (label is null || string.IsNullOrEmpty(command) || block.Parent is not { } around) continue;
            if (command[0] != '/') command = "/" + command;
            var link = new HtmlNode("a") { ["href"] = Shared.PackText.CommandRunUri(command), ["class"] = "mc-cmd-run", ["title"] = command };
            link.Add(HtmlNode.OfText(label.Length == 0 ? command : label));
            var line = new HtmlNode("p");
            line.Add(link);
            around.Insert(block.Index, line);
            block.Remove();
        }
        Changed();
    }

    /// <summary>A spoiler's title opens and closes it, a command's arrow shows and hides the command.</summary>
    public bool Press(HtmlNode node)
    {
        if (node.Tag == "summary" && node.Parent is { Tag: "details" } details)
        {
            details["open"] = details["open"] is null ? "" : null;
            Changed();
            return true;
        }
        if (node.HasClass("mc-cmd-toggle") && node.Parent is { } head && head.Parent?.Children.Skip(head.Index + 1).FirstOrDefault(c => !c.IsText) is { } body)
        {
            var open = body["style"] is not { } style || !style.Contains("display", StringComparison.Ordinal) || style.Contains("none", StringComparison.Ordinal);
            body["style"] = open ? "display:block" : "display:none";
            foreach (var old in node.Children.ToArray()) old.Remove();
            node.Add(HtmlNode.OfText(open ? "\u25BC" : "\u25B6"));
            Changed();
            return true;
        }
        return false;
    }
}
