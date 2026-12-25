// The tree of a description page: a small HTML parser that nests tags the way a browser does, and the way back to text.
// Windows shows descriptions in a WebView2; there is no browser to embed here, so the launcher draws the same page itself.
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace CloudLauncher.Html;

/// <summary>An element, or a piece of text.</summary>
internal sealed class HtmlNode(string tag)
{
    public const string TextTag = "#text";

    /// <summary>Lower case; <see cref="TextTag"/> for text.</summary>
    public string Tag { get; set; } = tag;
    public string Text = "";
    public HtmlNode? Parent;
    public readonly List<HtmlNode> Children = [];
    public Dictionary<string, string>? Attributes;

    public static HtmlNode OfText(string text) => new(TextTag) { Text = text };

    public bool IsText => Tag == TextTag;
    public string? this[string name]
    {
        get => Attributes is not null && Attributes.TryGetValue(name, out var v) ? v : null;
        set
        {
            if (value is null) Attributes?.Remove(name);
            else (Attributes ??= new(StringComparer.Ordinal))[name] = value;
        }
    }

    public IEnumerable<string> Classes => (this["class"] ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    public bool HasClass(string name) => this["class"] is { } all && all.Contains(name, StringComparison.Ordinal) && Classes.Contains(name);

    public int Index => Parent?.Children.IndexOf(this) ?? -1;

    public HtmlNode Add(HtmlNode child) { Insert(Children.Count, child); return child; }

    public void Insert(int index, HtmlNode child)
    {
        child.Remove();
        Children.Insert(Math.Min(index, Children.Count), child);
        child.Parent = this;
    }

    public void Remove() { Parent?.Children.Remove(this); Parent = null; }

    public HtmlNode CloneEmpty() => new(Tag) { Text = Text, Attributes = Attributes is null ? null : new(Attributes, StringComparer.Ordinal) };

    public HtmlNode Clone()
    {
        var copy = CloneEmpty();
        foreach (var child in Children) copy.Add(child.Clone());
        return copy;
    }

    /// <summary>This node and everything in it, in document order.</summary>
    public IEnumerable<HtmlNode> All()
    {
        yield return this;
        foreach (var child in Children.ToArray())
            foreach (var inner in child.All()) yield return inner;
    }

    public HtmlNode? Closest(Func<HtmlNode, bool> match)
    {
        for (var at = this; at is not null; at = at.Parent) if (match(at)) return at;
        return null;
    }

    public string InnerText()
    {
        if (IsText) return Text;
        var sb = new StringBuilder();
        foreach (var node in All()) if (node.IsText) sb.Append(node.Text);
        return sb.ToString();
    }

    public string OuterHtml() { var sb = new StringBuilder(); Write(sb); return sb.ToString(); }
    public string InnerHtml() { var sb = new StringBuilder(); foreach (var c in Children) c.Write(sb); return sb.ToString(); }

    private void Write(StringBuilder sb)
    {
        if (IsText) { sb.Append(Escape(Text)); return; }
        sb.Append('<').Append(Tag);
        if (Attributes is not null)
            foreach (var (name, value) in Attributes)
                sb.Append(' ').Append(name).Append("=\"").Append(value.Replace("&", "&amp;").Replace("\u00a0", "&nbsp;").Replace("\"", "&quot;")).Append('"');
        sb.Append('>');
        if (HtmlParser.Void.Contains(Tag)) return;
        foreach (var c in Children) c.Write(sb);
        sb.Append("</").Append(Tag).Append('>');
    }

    public static string Escape(string text) => text.Replace("&", "&amp;").Replace("\u00a0", "&nbsp;").Replace("<", "&lt;").Replace(">", "&gt;");
}

internal sealed partial class HtmlParser
{
    public static readonly HashSet<string> Void = new(StringComparer.Ordinal)
        { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr", "keygen" };

    /// <summary>Starting one of these ends an open paragraph.</summary>
    public static readonly HashSet<string> Block = new(StringComparer.Ordinal)
    {
        "address", "article", "aside", "blockquote", "center", "details", "dialog", "dir", "div", "dl", "dd", "dt", "fieldset", "figcaption", "figure",
        "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hgroup", "hr", "li", "listing", "main", "menu", "nav", "ol", "p", "pre",
        "search", "section", "summary", "table", "ul",
    };

    /// <summary>Reopened after a block that was closed over them, as a browser does: bold runs on into the next paragraph.</summary>
    private static readonly HashSet<string> Formatting = new(StringComparer.Ordinal)
        { "a", "b", "big", "code", "em", "font", "i", "nobr", "s", "small", "strike", "strong", "tt", "u" };

    private static readonly HashSet<string> RawText = new(StringComparer.Ordinal) { "script", "style", "title", "textarea", "xmp", "noembed", "noframes", "iframe" };
    private static readonly HashSet<string> TableParts = new(StringComparer.Ordinal) { "caption", "colgroup", "col", "tbody", "thead", "tfoot", "tr", "td", "th" };

    private readonly HtmlNode _root = new("#root");
    private readonly List<HtmlNode> _open = [];
    private readonly List<HtmlNode> _formatting = [];

    private HtmlParser() => _open.Add(_root);

    /// <summary>The nodes of <paramref name="html"/>, under a root of their own.</summary>
    public static HtmlNode Parse(string html)
    {
        var parser = new HtmlParser();
        parser.Read(html);
        return parser._root;
    }

    private HtmlNode Current => _open[^1];

    private void Read(string s)
    {
        var i = 0;
        while (i < s.Length)
        {
            var lt = s.IndexOf('<', i);
            if (lt < 0) { AddText(s[i..]); return; }
            var next = lt + 1 < s.Length ? s[lt + 1] : '\0';
            var isEnd = next == '/';
            if (!char.IsAsciiLetter(isEnd && lt + 2 < s.Length ? s[lt + 2] : next))
            {
                if (next == '!' || next == '?' || isEnd)
                {
                    if (lt > i) AddText(s[i..lt]);
                    var comment = string.CompareOrdinal(s, lt, "<!--", 0, 4) == 0;
                    var close = s.IndexOf(comment ? "-->" : ">", lt + 2, StringComparison.Ordinal);
                    i = close < 0 ? s.Length : close + (comment ? 3 : 1);
                }
                else { AddText(s[i..(lt + 1)]); i = lt + 1; }
                continue;
            }
            if (lt > i) AddText(s[i..lt]);
            i = ReadTag(s, lt + (isEnd ? 2 : 1), isEnd);
        }
    }

    private int ReadTag(string s, int i, bool isEnd)
    {
        var start = i;
        while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('>' or '/')) i++;
        var tag = s[start..i].ToLowerInvariant();
        Dictionary<string, string>? attributes = null;
        while (true)
        {
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == '/')) i++;
            if (i >= s.Length) return i;   // a tag that never ends is dropped
            if (s[i] == '>') { i++; break; }
            var from = i;
            i++;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('>' or '/' or '=')) i++;
            var name = s[from..i].ToLowerInvariant();
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            var value = "";
            if (i < s.Length && s[i] == '=')
            {
                i++;
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                if (i < s.Length && s[i] is '"' or '\'')
                {
                    var end = s.IndexOf(s[i], i + 1);
                    if (end < 0) return s.Length;
                    value = s[(i + 1)..end];
                    i = end + 1;
                }
                else
                {
                    from = i;
                    while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '>') i++;
                    value = s[from..i];
                }
            }
            (attributes ??= new(StringComparer.Ordinal)).TryAdd(name, WebUtility.HtmlDecode(value));
        }

        if (isEnd) { End(tag); return i; }
        Start(tag, attributes);
        if (!RawText.Contains(tag)) return i;
        var stop = s.IndexOf("</" + tag, i, StringComparison.OrdinalIgnoreCase);
        if (stop < 0) stop = s.Length;
        Current.Add(HtmlNode.OfText(s[i..stop]));
        return stop;
    }

    private void AddText(string raw)
    {
        // The line break right after <pre> only makes the source readable.
        if (Current is { Tag: "pre" or "listing", Children.Count: 0 }) raw = raw.StartsWith("\r\n", StringComparison.Ordinal) ? raw[2..] : raw.StartsWith('\n') ? raw[1..] : raw;
        var text = WebUtility.HtmlDecode(raw);
        if (text.Length == 0) return;
        // Text between a table's rows or cells is only the source's own indentation.
        if (Current.Tag is "table" or "tbody" or "thead" or "tfoot" or "tr" or "colgroup" && string.IsNullOrWhiteSpace(text)) return;
        if (!string.IsNullOrWhiteSpace(text)) Reopen();
        if (Current.Children is [.., { IsText: true } last]) last.Text += text;
        else Current.Add(HtmlNode.OfText(text));
    }

    private void Start(string tag, Dictionary<string, string>? attributes)
    {
        if (Block.Contains(tag)) CloseWithin("p", "button");
        switch (tag)
        {
            case "li": CloseItem(["li"], ["ul", "ol", "menu", "dir"]); CloseWithin("p", "button"); break;
            case "dd" or "dt": CloseItem(["dd", "dt"], ["dl"]); CloseWithin("p", "button"); break;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6" when IsHeading(Current.Tag): Pop(); break;
            case "a": if (_formatting.FirstOrDefault(n => n.Tag == "a") is not null) End("a"); break;
            case "tr": CloseItem(["tr"], ["table"]); if (_open.All(n => n.Tag != "table")) return; break;
            case "td" or "th":
                CloseItem(["td", "th"], ["table", "tr"]);
                if (_open.All(n => n.Tag != "table")) return;
                if (Current.Tag is "table" or "tbody" or "thead" or "tfoot") Push(new HtmlNode("tr"));
                break;
            case "tbody" or "thead" or "tfoot" or "caption" or "colgroup":
                CloseItem(["tbody", "thead", "tfoot", "caption", "colgroup"], ["table"]);
                if (_open.All(n => n.Tag != "table")) return;
                break;
            case "option": if (Current.Tag == "option") Pop(); break;
        }
        if (!Block.Contains(tag) && !TableParts.Contains(tag)) Reopen();
        var node = new HtmlNode(tag) { Attributes = attributes };
        if (Void.Contains(tag)) { Current.Add(node); return; }
        Push(node);
        if (Formatting.Contains(tag)) _formatting.Add(node);
    }

    private void Push(HtmlNode node) { Current.Add(node); _open.Add(node); }
    private void Pop() { if (_open.Count > 1) _open.RemoveAt(_open.Count - 1); }
    private static bool IsHeading(string tag) => tag is ['h', >= '1' and <= '6'];

    private void PopTo(int index) { while (_open.Count > Math.Max(1, index)) Pop(); }

    /// <summary>Closes the innermost open <paramref name="tag"/>, unless a table cell or <paramref name="wall"/> stands between.</summary>
    private void CloseWithin(string tag, string wall)
    {
        for (var i = _open.Count - 1; i > 0; i--)
        {
            if (_open[i].Tag == tag) { PopTo(i); return; }
            if (_open[i].Tag == wall || _open[i].Tag is "td" or "th" or "table" or "caption") return;
        }
    }

    /// <summary>A new item ends the one before it in the same list or table, but not one of a list around it.</summary>
    private void CloseItem(string[] items, string[] owners)
    {
        for (var i = _open.Count - 1; i > 0; i--)
        {
            if (items.Contains(_open[i].Tag)) { PopTo(i); return; }
            if (owners.Contains(_open[i].Tag) || _open[i].Tag is "table" or "td" or "th") return;
        }
    }

    private void Reopen()
    {
        for (var i = 0; i < _formatting.Count; i++)
        {
            if (_open.Contains(_formatting[i])) continue;
            var again = _formatting[i].CloneEmpty();
            Push(again);
            _formatting[i] = again;
        }
    }

    private void End(string tag)
    {
        if (tag == "br") { Reopen(); Current.Add(new HtmlNode("br")); return; }
        if (tag == "p" && _open.All(n => n.Tag != "p")) { Current.Add(new HtmlNode("p")); return; }
        if (IsHeading(tag))
        {
            var heading = _open.FindLastIndex(n => IsHeading(n.Tag));
            if (heading > 0) PopTo(heading);
            return;
        }
        if (Formatting.Contains(tag))
        {
            if (_formatting.FindLast(n => n.Tag == tag) is not { } node) return;
            _formatting.Remove(node);
            var at = _open.IndexOf(node);
            if (at < 0) return;
            var block = _open.FindIndex(at + 1, n => Block.Contains(n.Tag) || TableParts.Contains(n.Tag));
            if (block < 0) { PopTo(at); return; }
            // <b><p>one</b> two</p>: the paragraph comes out of the bold, and what it holds so far stays bold.
            if (block != _open.Count - 1 || block != at + 1) return;
            var paragraph = _open[block];
            node.Parent!.Insert(node.Index + 1, paragraph);
            var inside = node.CloneEmpty();
            foreach (var child in paragraph.Children.ToArray()) inside.Add(child);
            paragraph.Add(inside);
            _open.RemoveAt(at);
            return;
        }
        for (var i = _open.Count - 1; i > 0; i--)
        {
            if (_open[i].Tag == tag) { PopTo(i); return; }
            if (_open[i].Tag is "td" or "th" && !TableParts.Contains(tag) && tag != "table") return;
        }
    }

    // ── what the page's own scripts do ───────────────────────────────────────

    [GeneratedRegex(@"<(?:img|a|br|hr|b|i|u|strong|em|sup|sub|span|kbd|small)\b[^<]*>", RegexOptions.IgnoreCase)]
    private static partial Regex EscapedTag();
    [GeneratedRegex(@"<(/?)(script|iframe|object|embed|link|meta|base)", RegexOptions.IgnoreCase)]
    private static partial Regex Unwanted();

    private static readonly HashSet<string> Dropped = new(StringComparer.Ordinal)
    {
        "script", "style", "iframe", "object", "embed", "applet", "noscript", "noembed", "noframes", "template", "title", "link", "meta", "base", "form",
        "input", "button", "frame", "frameset", "portal", "fencedframe", "isindex", "keygen", "param", "bgsound", "xmp", "textarea", "plaintext",
    };

    /// <summary>The stores ship the inside of a spoiler escaped, and some descriptions carry escaped pictures and links: both are
    /// read again as tags, as the script of the Windows page does. Every spoiler starts open.</summary>
    public static void Revive(HtmlNode body)
    {
        foreach (var node in body.All().Where(n => n.Tag == "details" || (n["class"] ?? "").Contains("spoiler", StringComparison.Ordinal)).ToArray())
        {
            var inner = node.InnerHtml();
            if (inner.Contains("&lt;", StringComparison.Ordinal))
                Replace(node, inner.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&#39;", "'"));
        }
        foreach (var text in body.All().Where(n => n.IsText && n.Text.Contains('<') && EscapedTag().IsMatch(n.Text)
                     && n.Closest(p => p.Tag is "code" or "pre" or "style" or "script") is null).ToArray())
        {
            var span = new HtmlNode("span");
            text.Parent!.Insert(text.Index, span);
            text.Remove();
            Replace(span, text.Text);
        }
        foreach (var details in body.All().Where(n => n.Tag == "details")) details["open"] = "";
    }

    private static void Replace(HtmlNode node, string html)
    {
        var fresh = Parse(Unwanted().Replace(html, "&lt;$1$2"));
        foreach (var bad in fresh.All().Where(n => Dropped.Contains(n.Tag)).ToArray()) bad.Remove();
        foreach (var old in node.Children.ToArray()) old.Remove();
        foreach (var child in fresh.Children.ToArray()) node.Add(child);
    }
}
