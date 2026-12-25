using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LinuxPort;

/// <summary>Turns a Windows page (WPF XAML) into Avalonia XAML against CloudLauncher.Linux/Wpf. See README.md for the rules.</summary>
internal sealed class XamlPort(string win, System.Collections.Concurrent.ConcurrentDictionary<string, int> slots, IReadOnlyDictionary<string, HashSet<string>> ownEvents)
{
    private static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace C = "using:CloudLauncher.Wpf";

    /// <summary>The Wpf layer's own controls, by the prefix they get.</summary>
    private static readonly Dictionary<string, (string Prefix, string Namespace)> Own = new()
    {
        ["Window"] = ("ww", "System.Windows"),
        ["Page"] = ("w", "System.Windows.Controls"), ["UserControl"] = ("w", "System.Windows.Controls"),
        ["Frame"] = ("w", "System.Windows.Controls"), ["Border"] = ("w", "System.Windows.Controls"),
        ["Grid"] = ("w", "System.Windows.Controls"), ["StackPanel"] = ("w", "System.Windows.Controls"), ["DockPanel"] = ("w", "System.Windows.Controls"),
        ["WrapPanel"] = ("w", "System.Windows.Controls"), ["Canvas"] = ("w", "System.Windows.Controls"), ["Image"] = ("w", "System.Windows.Controls"),
        ["ContentPresenter"] = ("w", "System.Windows.Controls"), ["VirtualizingStackPanel"] = ("w", "System.Windows.Controls"), ["UniformGrid"] = ("wp", "System.Windows.Controls.Primitives"),
        ["ContextMenu"] = ("w", "System.Windows.Controls"), ["PasswordBox"] = ("w", "System.Windows.Controls"),
        ["Popup"] = ("wp", "System.Windows.Controls.Primitives"), ["AnyPicture"] = ("wmi", "System.Windows.Media.Imaging"), ["Hyperlink"] = ("wd", "System.Windows.Documents"),
        ["DataGrid"] = ("w", "System.Windows.Controls"), ["DataGridRow"] = ("w", "System.Windows.Controls"), ["DataGridCell"] = ("w", "System.Windows.Controls"),
        ["DataGridColumnHeader"] = ("w", "System.Windows.Controls"), ["DataGridTextColumn"] = ("w", "System.Windows.Controls"),
        ["DataGridCheckBoxColumn"] = ("w", "System.Windows.Controls"), ["DataGridComboBoxColumn"] = ("w", "System.Windows.Controls"),
        ["DataGridTemplateColumn"] = ("w", "System.Windows.Controls"), ["ToolTip"] = ("w", "System.Windows.Controls"),
        ["Path"] = ("wsh", "System.Windows.Shapes"), ["Rectangle"] = ("wsh", "System.Windows.Shapes"), ["Ellipse"] = ("wsh", "System.Windows.Shapes"),
    };

    private static readonly HashSet<string> Events = [.. ("Click SelectionChanged TextChanged KeyDown PreviewKeyDown KeyUp PreviewKeyUp "
        + "MouseLeftButtonDown MouseLeftButtonUp MouseRightButtonDown MouseRightButtonUp MouseDown MouseUp MouseMove MouseEnter MouseLeave MouseWheel "
        + "PreviewMouseLeftButtonDown PreviewMouseLeftButtonUp PreviewMouseRightButtonDown PreviewMouseRightButtonUp PreviewMouseDown PreviewMouseUp "
        + "PreviewMouseMove PreviewMouseWheel MouseDoubleClick PreviewMouseDoubleClick LostMouseCapture Checked Unchecked ValueChanged DragOver Drop DragLeave "
        + "DragEnter PreviewDragOver PreviewDrop Opened Closed Closing Loaded Unloaded SizeChanged LostKeyboardFocus GotKeyboardFocus LostFocus GotFocus "
        + "PasswordChanged StateChanged LocationChanged Expanded Collapsed SubmenuOpened Sorting CellEditEnding SelectedItemChanged ScrollChanged "
        + "PreviewTextInput TextInput DropDownOpened DropDownClosed ContextMenuOpening ToolTipOpening RequestNavigate").Split(' ')];

    /// <summary>Attributes with no meaning on Linux.</summary>
    private static readonly HashSet<string> Dropped = [.. ("OverridesDefaultStyle NavigationUIVisibility AllowsTransparencyPopup "
        + "TextOptions.TextRenderingMode TextOptions.TextFormattingMode TextOptions.TextHintingMode CanContentScroll ScrollViewer.CanContentScroll "
        + "VirtualizingPanel.IsVirtualizing VirtualizingPanel.VirtualizationMode VirtualizingPanel.ScrollUnit VirtualizingPanel.IsVirtualizingWhenGrouping "
        + "VirtualizingStackPanel.IsVirtualizing VirtualizingStackPanel.VirtualizationMode "
        + "SelectionOpacity PopupAnimation IsItemsHost EnableRowVirtualization EnableColumnVirtualization StaysOpenPopup ToolTipService.ShowDuration "
        + "ToolTipService.BetweenShowDelay SpellCheck.IsEnabled Stylus.IsFlicksEnabled Stylus.IsPressAndHoldEnabled PanningMode ScrollViewer.PanningMode "
        + "RenderOptions.ClearTypeHint RenderOptions.EdgeMode IsMainMenu Validation.ErrorTemplate SelectionTextBrush HasDropShadow ContentTemplateSelector").Split(' ')];

    private static readonly HashSet<string> Untemplated = ["TextBlock", "Border", "SlateBorder", "Grid", "StackPanel", "DockPanel", "WrapPanel", "Image",
        "Canvas", "Rectangle", "Ellipse", "Path", "Run", "Panel", "UniformGrid"];

    /// <summary>The theme's styles that are written by hand in CloudLauncher.Linux/Wpf/Themes, by key or, without one, by type.</summary>
    private static readonly HashSet<string> ByHand = [.. ("Label ComboBoxToggleStyle ComboBox ComboBoxItem CheckBox RadioButton ScrollBarRepeatButton ScrollBarThumb ScrollBar "
        + "ScrollViewer ListBox ListBoxItem DataGrid DataGridColumnHeader DataGridRow DataGridCell TabControl TabItem ContextMenu MenuItem Separator ToolTip ProgressBar "
        + "PlayProgressBar DetailProgressBar SliderThumbStyle Slider Expander").Split(' ')];

    private string _file = "";
    private Dictionary<string, string> _prefixes = [];
    /// <summary>How many data trigger slots each keyed style takes: one based on it goes on counting from there. The theme's
    /// are shared by every page.</summary>
    private readonly Dictionary<string, int> _slots = new(slots);

    private void Warn(string text) => Program.Warnings.Add($"{Path.GetFileName(_file)}: {text}");

    public string Convert(string file)
    {
        _file = file;
        var doc = XDocument.Load(Path.Combine(win, file), LoadOptions.PreserveWhitespace);
        var root = doc.Root!;
        NamedParts.Take(doc);
        Fades(root);
        Halve(root);
        _prefixes = root.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration && a.Name.LocalName != "xmlns")
            .GroupBy(a => a.Value).ToDictionary(g => g.Key, g => g.First().Name.LocalName);
        // The theme calls one namespace by two names, and selectors and setters use both.
        var prefixes = root.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration && a.Name.LocalName != "xmlns")
            .Select(a => (Namespace: a.Value, Prefix: a.Name.LocalName)).Distinct().ToList();

        var converted = Element(root)!;
        converted.Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
        var declared = new List<XAttribute> { new("xmlns", A.NamespaceName), new(XNamespace.Xmlns + "x", X.NamespaceName), new(XNamespace.Xmlns + "c", C.NamespaceName) };
        foreach (var (prefix, ns) in Own.Values.Distinct()) declared.Add(new(XNamespace.Xmlns + prefix, "using:" + ns));
        foreach (var (ns, prefix) in prefixes)
            if (ns != X.NamespaceName && !ns.Contains("expression/blend") && !ns.Contains("markup-compatibility") && declared.All(d => d.Name.LocalName != prefix))
                declared.Add(new(XNamespace.Xmlns + prefix, ClrNamespace(ns)));
        if (root.Name.LocalName != "ResourceDictionary" || root.Attribute(X + "Class") is not null) declared.Add(new(X + "CompileBindings", "False"));
        converted.ReplaceAttributes(declared.Concat(converted.Attributes()).ToArray<object>());

        var note = new XComment($" Ported from CloudLauncher/{file} by tools/linux-port. Do not edit: change that file and run the tool. ");
        return note + "\n" + converted.ToString(SaveOptions.DisableFormatting) + "\n";
    }

    /// <summary>An element's own style that fades it in and out by trigger: a setter with a transition does the same there. The value
    /// the element starts from moves into the style too, or it would win over the setter.</summary>
    private static void Fades(XElement root)
    {
        foreach (var enter in root.Descendants(P + "DataTrigger.EnterActions").ToList())
        {
            if (enter.Descendants(P + "DoubleAnimation").ToList() is not [var move] || enter.Ancestors(P + "Style").First() is not { Parent: { Parent: { } owner } slot } style
                || !slot.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal)) continue;
            var property = move.Attribute("Storyboard.TargetProperty")!.Value;
            var trigger = enter.Parent!;
            trigger.Elements(P + "DataTrigger.ExitActions").Remove();
            enter.Remove();
            trigger.Add(new XElement(P + "Setter", new XAttribute("Property", property), new XAttribute("Value", move.Attribute("To")!.Value)));
            var first = new XElement(P + "Setter", new XAttribute("Property", "Transitions"), new XElement(P + "Setter.Value", new XElement(P + "Transitions",
                new XElement(P + "DoubleTransition", new XAttribute("Property", property), new XAttribute("Duration", move.Attribute("Duration")!.Value)))));
            style.AddFirst(first);
            if (owner.Attribute(property) is not { } local) continue;
            first.AddAfterSelf(new XElement(P + "Setter", new XAttribute("Property", property), new XAttribute("Value", local.Value)));
            local.Remove();
        }
    }

    private static HashSet<string>? _halved;

    /// <summary>The styles another style takes over and gives a template of its own. In WPF the first one's template triggers go with
    /// its template; a theme based on another keeps them all. So these are written in two halves, the second with only the template
    /// and its triggers, and the other style is based on the first.</summary>
    private HashSet<string> Halved => _halved ??= [.. Directory.EnumerateFiles(win, "*.xaml", SearchOption.AllDirectories).Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]"))
        .SelectMany(f => XDocument.Load(f).Descendants(P + "Style")).Where(s => TemplateOf(s) is not null).Select(BaseOf).OfType<string>()];

    private static XElement? TemplateOf(XElement style) => style.Elements(P + "Setter").FirstOrDefault(s => s.Attribute("Property")?.Value == "Template");
    private static string? BaseOf(XElement style) => Regex.Match(style.Attribute("BasedOn")?.Value ?? "", @"^\{StaticResource\s+(\w+)\}$") is { Success: true } m ? m.Groups[1].Value : null;

    private void Halve(XElement root)
    {
        foreach (var style in root.Descendants(P + "Style").ToList())
        {
            if (TemplateOf(style) is not { } template) continue;
            if (BaseOf(style) is { } from) style.SetAttributeValue("BasedOn", $"{{StaticResource {from}{Half}}}");
            if (style.Attribute(X + "Key")?.Value is not { } key || !Halved.Contains(key)) continue;
            var first = new XElement(style);
            first.SetAttributeValue(X + "Key", key + Half);
            TemplateOf(first)!.Remove();
            style.AddBeforeSelf(first);
            style.SetAttributeValue("BasedOn", $"{{StaticResource {key}{Half}}}");
            style.Elements().Where(s => s != template).Remove();
        }
    }

    private const string Half = "WithoutTemplate";

    private static string ClrNamespace(string ns)
    {
        var m = Regex.Match(ns, "^clr-namespace:([^;]+)(?:;assembly=(.*))?$");
        if (!m.Success) return ns;
        var name = m.Groups[1].Value;
        return name == "System" ? "clr-namespace:System;assembly=System.Runtime" : "using:" + name;
    }

    // ── names ────────────────────────────────────────────────────────────────

    private static XName TypeName(XNamespace ns, string local)
    {
        // A text of the layer's takes exactly the room it needs. Its styles are still those of Avalonia's.
        if (ns == P && local is "TextBlock" or "AccessText") return XNamespace.Get("using:System.Windows.Controls") + local;
        if (ns == P) return Own.TryGetValue(local, out var own) ? XNamespace.Get("using:" + own.Namespace) + local : A + local;
        return ns == X ? X + local : XNamespace.Get(ClrNamespace(ns.NamespaceName)) + local;
    }

    /// <summary>A type name inside an attribute value: "Border" -> "w:Border", "{x:Type Button}" -> "Button".</summary>
    private static string TypeText(string text)
    {
        var m = Regex.Match(text.Trim(), @"^\{x:Type\s+(?:TypeName=)?([^}]+)\}$");
        var name = (m.Success ? m.Groups[1].Value : text).Trim();
        return Own.TryGetValue(name, out var own) ? own.Prefix + ":" + name : name;
    }

    private static string Short(string type) => type[(type.IndexOf(':') + 1)..];

    // ── elements ─────────────────────────────────────────────────────────────

    private XElement? Element(XElement e)
    {
        var local = e.Name.LocalName;
        if (local.Contains('.')) return Property(e);
        switch (local)
        {
            case "Style" when _file.StartsWith("Themes/", StringComparison.Ordinal) && e.Parent == e.Document?.Root
                    && ByHand.Contains(e.Attribute(X + "Key") is { } own ? own.Value : e.Attribute("TargetType")!.Value) || e.Attribute(X + "Key")?.Value.StartsWith("{x:Static", StringComparison.Ordinal) == true: return null;
            case "Style": return Style(e, null);
            case "ControlTemplate": return Template(e, out _);
            case "HierarchicalDataTemplate": return Copy(e, A + "TreeDataTemplate");
            case "ResourceDictionary" when e.Attribute("Source") is { } source:
                return new XElement(A + "ResourceInclude", new XAttribute("Source", Regex.Replace(source.Value, @"\.xaml$", ".axaml")));
            case "DropShadowEffect": return Copy(e, A + "DropShadowDirectionEffect");
            // Must say the same as CloudLauncher.Linux/Wpf/Fonts.cs.
            case "FontFamily" when e.Attribute(X + "Key") is { } font:
                return new XElement(A + "FontFamily", new XAttribute(X + "Key", font.Value), font.Value switch
                {
                    "IconFont" => "avares://cloudlauncher/Assets/Fonts#Slate Icons",
                    "MonoFont" => "avares://cloudlauncher/Assets/Fonts#CloudLauncher Mono, DejaVu Sans Mono, Liberation Mono, Noto Sans Mono, $Default",
                    "HeadingFont" => "avares://cloudlauncher/Assets/Fonts#CloudLauncher Display, avares://cloudlauncher/Assets/Fonts#CloudLauncher Text, $Default",
                    _ => "avares://cloudlauncher/Assets/Fonts#CloudLauncher Text, $Default"
                });
            case "BeginStoryboard" or "Storyboard" or "StopStoryboard": Warn("a storyboard was left out"); return null;
        }
        // A closed list has no items there yet to say which of them is the chosen one.
        if (local == "ComboBox" && e.Elements(P + "ComboBoxItem").ToList() is { } choices && choices.FindIndex(c => (string?)c.Attribute("IsSelected") == "True") is >= 0 and var chosen)
        {
            choices[chosen].Attribute("IsSelected")!.Remove();
            e.SetAttributeValue("SelectedIndex", chosen);
        }
        var result = Copy(e, TypeName(e.Name.Namespace, local));
        if (local == "ContentPresenter" && (string?)e.Attribute("RecognizesAccessKey") == "True")
            result.Add(new XElement(result.Name + ".DataTemplates", new XElement(C + "AccessWords")));
        if (local == "SolidColorBrush" && e.Attribute(X + "Key")?.Value.StartsWith("{x:Static", StringComparison.Ordinal) == true) return null;
        return result;
    }

    private XElement Copy(XElement e, XName name)
    {
        var result = new XElement(name);
        var inRow = InRow(e);
        foreach (var a in e.Attributes())
            foreach (var mapped in Attribute(e, a))
                if (result.Attribute(mapped.Name) is null) result.Add(inRow && mapped.Value.StartsWith("{DynamicResource ", StringComparison.Ordinal) ? new XAttribute(mapped.Name, "{c:Res " + mapped.Value[17..]) : mapped);
        InlineRules(result, e);
        AddChildren(result, e);
        return result;
    }

    /// <summary>What a data template gives an element beats that element's own style in WPF. Avalonia ranks a theme's resource there below
    /// the style's states, so it is asked for in another way (c:Res).</summary>
    private static bool InRow(XElement e) =>
        e.Ancestors().FirstOrDefault(a => a.Name.LocalName is "ControlTemplate" or "DataTemplate" or "HierarchicalDataTemplate" or "Style")?.Name.LocalName is "DataTemplate" or "HierarchicalDataTemplate";

    /// <summary>The rules of a template written straight onto an element: styles the element carries do what a theme's would.</summary>
    private void InlineRules(XElement result, XElement e)
    {
        if (e.Elements().FirstOrDefault(t => t.Name.LocalName == e.Name.LocalName + ".Template")?.Element(P + "ControlTemplate") is not { } template) return;
        var rules = template.Elements(P + "ControlTemplate.Triggers").Elements().ToList();
        if (rules.Count == 0) return;
        if ((e.Attribute(X + "Name") ?? e.Attribute("Name"))?.Value is not { } name) { Warn($"{e.Name.LocalName}: the rules of its own template were left out, it has no name"); return; }
        Template(template, out var names);
        var (theme, slot) = (new XElement("rules"), 0);
        foreach (var rule in rules) Trigger(theme, rule, e.Name.LocalName, names, ref slot);
        if (slot > 0) Warn($"{name}: a data trigger in its own template was left out");
        var styles = theme.Elements(A + "Style").Select(s => new XElement(s)).ToList();
        foreach (var s in styles) s.SetAttributeValue("Selector", $"{TypeText(e.Name.LocalName).Replace(':', '|')}#{name}{s.Attribute("Selector")!.Value[1..]}");
        result.Add(new XElement(result.Name + ".Styles", styles));
    }

    private void AddChildren(XElement result, XElement source)
    {
        foreach (var node in source.Nodes())
        {
            switch (node)
            {
                case XElement child: if (Element(child) is { } c) result.Add(c); break;
                case XComment: break;
                case XText text: result.Add(new XText(text.Value)); break;
            }
        }
    }

    private XElement? Property(XElement e)
    {
        var dot = e.Name.LocalName.IndexOf('.');
        string owner = e.Name.LocalName[..dot], prop = e.Name.LocalName[(dot + 1)..];
        var type = TypeName(e.Name.Namespace, owner);
        XElement With(string p) { var r = new XElement(type.Namespace + (type.LocalName + "." + p)); AddChildren(r, e); return r; }
        switch (prop)
        {
            // A template without a key is for a type of data; Avalonia keeps those in a collection of their own.
            case "Resources" when e.Elements().Any(Keyless):
            {
                var r = new XElement(type.Namespace + (type.LocalName + ".DataTemplates"));
                foreach (var template in e.Elements().Where(Keyless).ToList()) { r.Add(Element(template)); template.Remove(); }
                if (!e.HasElements) return r;
                Warn("templates by type beside other resources: only the templates were kept");
                return r;
            }
            case "Style" or "ItemContainerStyle" or "RowStyle" or "CellStyle" or "ColumnHeaderStyle" or "HeaderStyle" or "ElementStyle" or "EditingElementStyle":
            {
                var r = new XElement(type.Namespace + (type.LocalName + "." + ThemeProperty(prop)));
                foreach (var style in e.Elements()) r.Add(Style(style, null));
                return r;
            }
            // The headers of a grouped list: the layer puts them between the rows (El.GroupHeader).
            case "GroupStyle":
            {
                var r = new XElement(C + "El.GroupHeader");
                foreach (var template in e.Descendants().Where(d => d.Name.LocalName == "GroupStyle.HeaderTemplate").Elements()) r.Add(Element(template));
                return r;
            }
            case "Triggers": Warn($"{owner}.Triggers left out"); return null;
            case "ToolTip": { var r = new XElement(A + "ToolTip.Tip"); AddChildren(r, e); return r; }
            case "LayoutTransform": { var r = new XElement(C + "El.LayoutTransform"); AddChildren(r, e); return r; }
            case "ContextMenu": return With("ContextMenu");
            case "Clip": return With("Clip");
        }
        return With(prop);
    }

    private static bool Keyless(XElement e) => e.Name.LocalName == "DataTemplate" && e.Attribute(X + "Key") is null && e.Attribute("DataType") is not null;

    private static string ThemeProperty(string style) => style switch
    {
        "Style" => "Theme", "ItemContainerStyle" => "ItemContainerTheme", "RowStyle" => "RowTheme", "CellStyle" => "CellTheme",
        "ColumnHeaderStyle" => "ColumnHeaderTheme", "HeaderStyle" => "HeaderTheme", "ElementStyle" => "ElementTheme", "EditingElementStyle" => "EditingElementTheme", _ => style
    };

    // ── attributes ───────────────────────────────────────────────────────────

    private IEnumerable<XAttribute> Attribute(XElement owner, XAttribute a)
    {
        if (a.IsNamespaceDeclaration) yield break;
        var ns = a.Name.Namespace;
        if (ns.NamespaceName.Contains("expression/blend") || ns.NamespaceName.Contains("markup-compatibility")) yield break;
        var value = a.Value;
        if (ns == X)
        {
            if (a.Name.LocalName == "Key" && value.StartsWith("{x:Type", StringComparison.Ordinal)) value = $"{{x:Type {TypeText(value)}}}";
            yield return new XAttribute(a.Name, value);
            yield break;
        }
        var type = owner.Name.LocalName;
        if (ns != XNamespace.None && ns != P)
        {
            // An attached property of the launcher's own (anim:Animate.SmoothScroll) or of the shell.
            yield return new XAttribute(XNamespace.Get(ClrNamespace(ns.NamespaceName)) + a.Name.LocalName, Value(value));
            yield break;
        }
        var (name, mapped) = Map(type, a.Name.LocalName, value, owner);
        if (name is null) yield break;
        yield return new XAttribute(name, mapped);
    }

    /// <summary>One WPF property and its value as Avalonia's; a null name drops it.</summary>
    private (XName? Name, string Value) Map(string type, string name, string raw, XElement? owner)
    {
        var value = Value(raw);
        if (Dropped.Contains(name)) return (null, "");
        var bare = name.StartsWith("ScrollViewer.", StringComparison.Ordinal) && name.EndsWith("ScrollChanged", StringComparison.Ordinal) ? "ScrollChanged"
            : name.StartsWith("ButtonBase.", StringComparison.Ordinal) || name.StartsWith("Button.", StringComparison.Ordinal) ? name[(name.IndexOf('.') + 1)..] : name;
        if (ownEvents.TryGetValue(type, out var own) && own.Contains(name)) return (name, raw);
        if (Events.Contains(bare) && !raw.StartsWith('{')) return (C + ("On." + bare), raw);
        switch (name)
        {
            case "Style": return ("Theme", value);
            case "ItemContainerStyle" or "RowStyle" or "CellStyle" or "ColumnHeaderStyle" or "HeaderStyle" or "ElementStyle" or "EditingElementStyle": return (ThemeProperty(name), value);
            case "Visibility": return (C + "El.Visibility", value);
            case "SnapsToDevicePixels": return (C + "El.Snaps", value.Replace("SnapsToDevicePixels", "(c:El.Snaps)"));
            case "ToolTip" when type is not ("ToolTip" or "Hyperlink"): return ("ToolTip.Tip", value);
            case "ToolTipService.ShowOnDisabled": return ("ToolTip.ShowOnDisabled", value);
            case "ToolTipService.InitialShowDelay": return ("ToolTip.ShowDelay", value);
            case "ToolTipService.Placement": return ("ToolTip.Placement", value);
            // Rows of a list are as wide as the list there anyway.
            case "HorizontalContentAlignment" when type is "ListBox" or "TreeView" or "ItemsControl": return (null, "");
            case "FocusVisualStyle": return raw == "{x:Null}" ? ("FocusAdorner", value) : (null, "");
            case "Panel.ZIndex" or "Canvas.ZIndex": return ("ZIndex", value);
            case "AllowDrop": return ("DragDrop.AllowDrop", value);
            case "Cursor": return ("Cursor", CursorName(value));
            case "RenderOptions.BitmapScalingMode": return ("RenderOptions.BitmapInterpolationMode", value switch { "NearestNeighbor" => "None", "Fant" => "HighQuality", _ => value });
            case "SelectionMode" when value == "Extended": return ("SelectionMode", "Multiple");
            case "StartPoint" or "EndPoint" or "RenderTransformOrigin": return (name, Relative(value));
            case "DisplayMemberPath": return (C + "El.DisplayMember", value);
            // WPF makes a picture of an address by itself.
            case "Source" when type == "Image" && value.StartsWith("{Binding", StringComparison.Ordinal) && !value.Contains("Converter="):
                return (name, value[..^1] + (value == "{Binding}" ? " " : ", ") + "Converter={x:Static wmi:AnyPicture.Instance}}");
            case "SelectedValuePath": return ("SelectedValueBinding", $"{{Binding {value}}}");
            case "InputGestureText": return (C + "El.InputGestureText", value);
            case "IsCheckable": return value == "True" ? ("ToggleType", "CheckBox") : (null, "");
            case "StrokeStartLineCap" or "StrokeEndLineCap": return ("StrokeLineCap", value);
            case "StrokeLineJoin": return ("StrokeJoin", value);
            case "IsInactiveSelectionHighlightEnabled": return ("ClearSelectionOnLostFocus", value == "True" ? "False" : "True");
            case "VerticalScrollBarVisibility" or "HorizontalScrollBarVisibility" when type is "TextBox": return ("ScrollViewer." + name, value);
            case "Width" or "Height" when raw == "Auto" && type is not ("ColumnDefinition" or "RowDefinition") && !type.StartsWith("DataGrid", StringComparison.Ordinal): return (name, "NaN");
            case "IsMouseOver": return ("IsPointerOver", value);
            case "AllowsTransparency" or "StaysOpen" or "Placement" or "PlacementTarget" when type == "Popup": return name == "AllowsTransparency" ? (null, "") : (name, value);
            case "FontFamily" when value == "Segoe UI Emoji": return ("FontFamily", "avares://cloudlauncher/Assets/Fonts#CloudLauncher Signs, $Default");
            case "FontFamily" when value.StartsWith("Segoe", StringComparison.Ordinal): return ("FontFamily", value.Contains("MDL2") || value.Contains("Icons") ? "{DynamicResource IconFont}" : "{DynamicResource UiFont}");
            case "FontFamily" when value.StartsWith("Cascadia", StringComparison.Ordinal): return ("FontFamily", "{DynamicResource MonoFont}");
            case "FontFamily" when value.StartsWith("Consolas", StringComparison.Ordinal): return ("FontFamily", "avares://cloudlauncher/Assets/Fonts#CloudLauncher Console, DejaVu Sans Mono, Liberation Mono, Noto Sans Mono, $Default");
            case "TargetType": return ("TargetType", TypeText(raw));
        }
        // Text properties read as attached ones on the presenters.
        return (name, value);
    }

    private static string CursorName(string v) => v switch
    {
        "SizeWE" => "SizeWestEast", "SizeNS" => "SizeNorthSouth", "SizeNWSE" => "BottomRightCorner", "SizeNESW" => "BottomLeftCorner",
        "IBeam" => "Ibeam", "ScrollAll" => "SizeAll", _ => v
    };

    /// <summary>"0,1" counts in the element's size in WPF, in pixels in Avalonia.</summary>
    private static string Relative(string v) =>
        v.StartsWith('{') || v.Contains('%') ? v : string.Join(",", v.Split(',').Select(p => (double.Parse(p, System.Globalization.CultureInfo.InvariantCulture) * 100).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%"));

    private static string Value(string v)
    {
        if (!v.StartsWith('{') || v.StartsWith("{}", StringComparison.Ordinal)) return v;
        v = Regex.Replace(v, @"\{x:Type\s+([A-Za-z:]+)\}", m => $"{{x:Type {TypeText(m.Groups[1].Value)}}}");
        v = Regex.Replace(v, @"\{x:Static\s+(\w+)\.", m => $"{{x:Static {TypeText(m.Groups[1].Value)}.");
        v = Regex.Replace(v, @"AncestorType=([A-Za-z:]+)", m => "AncestorType=" + TypeText(m.Groups[1].Value));
        if (v.StartsWith("{Binding", StringComparison.Ordinal) && (v.Contains("ElementName") || v.Contains("RelativeSource")))
        {
            v = Regex.Replace(v, @"(?<=^\{Binding\s+(?:Path=)?|Path=)Visibility\b", "(c:El.Visibility)");
            v = Regex.Replace(v, @"\bIsMouseOver\b", "IsPointerOver");
            v = Regex.Replace(v, @"\bActualWidth\b", "Bounds.Width");
            v = Regex.Replace(v, @"\bActualHeight\b", "Bounds.Height");
        }
        return v;
    }

    // ── styles ───────────────────────────────────────────────────────────────

    private XElement Style(XElement e, string? key)
    {
        if (e.Name.LocalName != "Style") return Element(e)!;
        var target = TypeText(e.Attribute("TargetType")?.Value ?? "Control");
        var theme = new XElement(A + "ControlTheme");
        key ??= e.Attribute(X + "Key")?.Value;
        var inResources = e.Parent?.Name.LocalName is { } p && (p.EndsWith(".Resources", StringComparison.Ordinal) || p == "ResourceDictionary");
        if (key is not null) theme.Add(new XAttribute(X + "Key", key.StartsWith("{x:Type", StringComparison.Ordinal) ? $"{{x:Type {TypeText(key)}}}" : key));
        else if (inResources) theme.Add(new XAttribute(X + "Key", $"{{x:Type {target}}}"));
        theme.Add(new XAttribute("TargetType", target));

        var setters = e.Elements().Where(s => s.Name.LocalName == "Setter").Concat(e.Elements().Where(s => s.Name.LocalName == "Style.Setters").Elements()).ToList();
        var hasTemplate = setters.Any(s => s.Attribute("Property")?.Value == "Template");
        var based = e.Attribute("BasedOn")?.Value;
        var baseSlots = 0;
        if (based is not null)
        {
            theme.Add(new XAttribute("BasedOn", Value(based)));
            if (Regex.Match(based, @"StaticResource\s+(\w+)") is { Success: true } b) baseSlots = _slots.GetValueOrDefault(b.Groups[1].Value);
        }
        else if (!hasTemplate && key?.EndsWith(Half, StringComparison.Ordinal) != true && !Untemplated.Contains(Short(target)) && !(key is null && inResources && _file.StartsWith("Themes/", StringComparison.Ordinal)))
            // WPF puts a style that names no base on the system's own look, not on the launcher's.
            theme.Add(new XAttribute("BasedOn", target is "ListBoxItem" or "CheckBox" ? $"{{StaticResource System.{target}}}" : $"{{StaticResource {{x:Type {target}}}}}"));

        var triggers = new List<XElement>();
        triggers.AddRange(e.Elements().Where(t => t.Name.LocalName == "Style.Triggers").Elements());
        var names = new Dictionary<string, string>();
        foreach (var s in setters)
        {
            if (s.Attribute("Property")?.Value == "Template" && s.Descendants().FirstOrDefault(d => d.Name.LocalName == "ControlTemplate") is { } template)
            {
                var converted = Template(template, out names);
                triggers.AddRange(template.Elements().Where(t => t.Name.LocalName == "ControlTemplate.Triggers").Elements());
                theme.Add("\n", new XElement(A + "Setter", new XAttribute("Property", "Template"), converted));
                continue;
            }
            if (Setter(s, Short(target)) is { } c) theme.Add("\n", c);
        }
        // The menu every WPF text box has.
        if (hasTemplate && Short(target) is "TextBox" or "PasswordBox") theme.Add("\n", new XElement(A + "Setter", new XAttribute("Property", "ContextFlyout"), new XAttribute("Value", "{DynamicResource TextMenu}")));
        foreach (var s in e.Elements().Where(s => s.Name.LocalName == "EventSetter"))
            theme.Add("\n", new XElement(A + "Setter", new XAttribute("Property", "c:On." + s.Attribute("Event")!.Value), new XAttribute("Value", s.Attribute("Handler")!.Value)));
        var slot = baseSlots;
        foreach (var t in triggers) Trigger(theme, t, Short(target), names, ref slot);
        if (key is not null) _slots[key] = slot;
        if (key is not null && _file.StartsWith("Themes/", StringComparison.Ordinal)) slots[key] = slot;
        if (slot > 12) Warn($"{key ?? target} needs {slot} data trigger slots, there are 12");
        theme.Add("\n");
        return theme;
    }

    private XElement? Setter(XElement s, string type)
    {
        var prop = s.Attribute("Property")!.Value;
        var raw = s.Attribute("Value")?.Value;
        if (Events.Contains(prop)) { Warn($"setter for event {prop} left out"); return null; }
        var colon = prop.Contains(':');
        XName? name; string value;
        if (colon) { name = prop.Replace(':', '_'); value = Value(raw ?? ""); }
        else (name, value) = Map(type, prop, raw ?? "", null);
        if (name is null) return null;
        var text = colon ? prop : name.Namespace == C ? "c:" + name.LocalName : name.LocalName;
        var result = new XElement(A + "Setter", new XAttribute("Property", text));
        if (raw is not null) result.Add(new XAttribute("Value", value));
        else foreach (var child in s.Elements().Where(v => v.Name.LocalName == "Setter.Value").Elements())
        {
            // A value of its own type (sys:Double, Thickness) or an object (a brush, a template).
            // A control as a value is made afresh for each element the style reaches.
            if (Element(child) is { } c) result.Add(child.Name.LocalName == "ToolTip" ? new XElement(A + "Template", c) : c);
        }
        return result;
    }

    private void Trigger(XElement theme, XElement t, string type, Dictionary<string, string> names, ref int slot)
    {
        string? condition = "";
        var conditions = t.Name.LocalName switch
        {
            "Trigger" or "DataTrigger" => [t],
            "MultiTrigger" or "MultiDataTrigger" => t.Elements().Where(c => c.Name.LocalName.EndsWith(".Conditions", StringComparison.Ordinal)).Elements().ToList(),
            _ => new List<XElement>()
        };
        if (conditions.Count == 0) { Warn($"trigger {t.Name.LocalName} left out"); return; }
        foreach (var c in conditions)
        {
            var value = c.Attribute("Value")?.Value ?? "";
            if (c.Attribute("Property")?.Value is { } prop) condition += Pseudo(prop, value);
            else if (c.Attribute("Binding")?.Value is { } binding)
            {
                if (binding.Contains("RelativeSource Self") && Regex.Match(binding, @"\b(IsMouseOver|IsEnabled|IsChecked|IsSelected|IsPressed)\b") is { Success: true } self)
                { condition += Pseudo(self.Value, value); continue; }
                theme.Add("\n", new XElement(A + "Setter", new XAttribute("Property", $"c:Dt.B{slot}"), new XAttribute("Value", Value(binding))));
                theme.Add("\n", new XElement(A + "Setter", new XAttribute("Property", $"c:Dt.V{slot}"), new XAttribute("Value", value)));
                condition += $":d{slot}";
                slot++;
            }
            else Warn("a trigger condition with a binding element was left out");
        }
        if (t.Elements().Any(a => a.Name.LocalName is "Trigger.EnterActions" or "DataTrigger.EnterActions")) Warn($"{type}: an animated trigger lost its animation");

        var setters = t.Elements().Where(s => s.Name.LocalName == "Setter")
            .Concat(t.Elements().Where(s => s.Name.LocalName.EndsWith(".Setters", StringComparison.Ordinal)).Elements()).ToList();
        foreach (var group in setters.GroupBy(s => s.Attribute("TargetName")?.Value))
        {
            var selector = "^" + condition;
            var targetType = type;
            if (group.Key is { } targetName)
            {
                if (!names.TryGetValue(targetName, out var element)) { Warn($"trigger target {targetName} is not a control: left out"); continue; }
                selector += " /template/ " + element;
                targetType = Short(element.Split('#')[0].Replace('|', ':'));
            }
            var style = new XElement(A + "Style", new XAttribute("Selector", selector));
            foreach (var s in group) if (Setter(s, targetType) is { } c) style.Add(c);
            if (style.HasElements) theme.Add("\n", style);
        }
    }

    private string Pseudo(string property, string value)
    {
        var on = value == "True";
        string Is(string name) => on ? name : $":not({name})";
        switch (property)
        {
            case "IsMouseOver": return Is(":pointerover");
            case "IsPressed": return Is(":pressed");
            case "IsEnabled": return on ? ":not(:disabled)" : ":disabled";
            case "IsChecked": return value == "{x:Null}" ? ":indeterminate" : Is(":checked");
            case "IsSelected": return Is(":selected");
            case "IsHighlighted": return Is(":selected");
            case "IsKeyboardFocused" or "IsFocused": return Is(":focus");
            case "IsKeyboardFocusWithin": return Is(":focus-within");
            case "IsDropDownOpen": return Is(":dropdownopen");
            case "IsIndeterminate": return Is(":indeterminate");
            case "IsExpanded": return Is(":expanded");
            case "Orientation": return value == "Horizontal" ? ":horizontal" : ":vertical";
        }
        return property.Contains('.') ? $"[({property.Replace(':', '|')})={value}]" : $"[{property}={value}]";
    }

    // ── templates ────────────────────────────────────────────────────────────

    /// <summary>A control template, and its named parts as selectors ("border" -> "slate|SlateBorder#border").</summary>
    private XElement Template(XElement e, out Dictionary<string, string> names)
    {
        var target = Short(TypeText(e.Attribute("TargetType")?.Value ?? "Control"));
        var result = new XElement(A + "ControlTemplate");
        if (e.Attribute(X + "Key") is { } key) result.Add(new XAttribute(X + "Key", key.Value));
        result.Add(new XAttribute("TargetType", TypeText(e.Attribute("TargetType")?.Value ?? "Control")));
        var body = new XElement(e);
        body.Elements().Where(t => t.Name.LocalName == "ControlTemplate.Triggers").Remove();

        var rename = new Dictionary<string, string>();
        foreach (var part in body.Descendants().ToList())
        {
            var name = part.Attribute(X + "Name") ?? part.Attribute("Name");
            switch (part.Name.LocalName)
            {
                case "ContentPresenter":
                    var source = part.Attribute("ContentSource")?.Value ?? "Content";
                    part.Attribute("ContentSource")?.Remove();
                    if (part.Attribute("Content") is null)
                    {
                        part.SetAttributeValue("Content", $"{{TemplateBinding {source}}}");
                        part.SetAttributeValue("ContentTemplate", $"{{TemplateBinding {source}Template}}");
                    }
                    if (source == "Content" && part.Ancestors().All(a => a.Name.LocalName is not ("DataTemplate" or "ItemsPanelTemplate")))
                    {
                        if (name is not null) rename[name.Value] = "PART_ContentPresenter";
                        name?.Remove();
                        part.SetAttributeValue(X + "Name", "PART_ContentPresenter");
                    }
                    break;
                case "ItemsPresenter":
                    name?.Remove();
                    part.SetAttributeValue(X + "Name", "PART_ItemsPresenter");
                    part.SetAttributeValue("ItemsPanel", "{TemplateBinding ItemsPanel}");
                    break;
                case "ScrollViewer" when name?.Value == "PART_ContentHost" && target is "TextBox" or "PasswordBox":
                    TextHost(part, target);
                    rename["PART_ContentHost"] = "PART_ScrollViewer";
                    break;
            }
        }

        names = [];
        foreach (var part in body.Descendants())
        {
            if (part.Name.LocalName.Contains('.') || (part.Attribute(X + "Name") ?? part.Attribute("Name"))?.Value is not { } name) continue;
            if (part.Name.LocalName.EndsWith("Transform", StringComparison.Ordinal) || part.Name.LocalName.EndsWith("Brush", StringComparison.Ordinal)) continue;
            var type = part.Name.Namespace == P || part.Name.Namespace == A ? TypeText(part.Name.LocalName) : (part.Name.Namespace == C ? "c" : _prefixes[part.Name.NamespaceName]) + ":" + part.Name.LocalName;
            var selector = type.Replace(':', '|') + "#" + name;
            names[name] = selector;
            foreach (var (old, now) in rename) if (now == name) names[old] = selector;
        }
        AddChildren(result, body);
        return result;
    }

    /// <summary>WPF puts the text into a scroll viewer by name; Avalonia wants its text presenter there. WPF hands the box's padding to that
    /// scroll viewer (a template that gives it to its border too has it twice), and keeps two units free on each side for the caret.</summary>
    private static void TextHost(XElement host, string target)
    {
        (host.Attribute(X + "Name") ?? host.Attribute("Name"))!.Remove();
        host.SetAttributeValue(X + "Name", "PART_ScrollViewer");
        host.SetAttributeValue("Padding", "{TemplateBinding Padding}");
        host.SetAttributeValue("HorizontalScrollBarVisibility", "{TemplateBinding (ScrollViewer.HorizontalScrollBarVisibility)}");
        host.SetAttributeValue("VerticalScrollBarVisibility", "{TemplateBinding (ScrollViewer.VerticalScrollBarVisibility)}");
        var text = new XElement(C + "TextLines", new XAttribute(X + "Name", "PART_TextPresenter"), new XAttribute("Margin", "2,0"));
        foreach (var p in ("CaretIndex SelectionStart SelectionEnd TextAlignment TextWrapping LineHeight LetterSpacing PasswordChar RevealPassword SelectionBrush "
                 + "SelectionForegroundBrush CaretBrush").Split(' ')) text.SetAttributeValue(p, $"{{TemplateBinding {p}}}");
        text.SetAttributeValue("SelectionBrush", "{TemplateBinding SelectionBrush, Converter={x:Static c:Half.Text}}");
        text.SetAttributeValue("Text", "{TemplateBinding Text, Mode=TwoWay}");
        text.SetAttributeValue("VerticalAlignment", "{TemplateBinding VerticalContentAlignment}");
        text.SetAttributeValue("HorizontalAlignment", "{TemplateBinding HorizontalContentAlignment}");
        host.Add(text);
    }
}
