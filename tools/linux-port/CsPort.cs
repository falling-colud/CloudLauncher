using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace LinuxPort;

/// <summary>Rewrites the Windows code-behind so it compiles against CloudLauncher.Linux/Wpf. Works on the meaning of
/// the code (a WPF compilation of the whole project), and edits the text in place so comments and layout stay.</summary>
internal sealed class CsPort
{
    private static readonly HashSet<string> WpfAssemblies =
        ["PresentationFramework", "PresentationCore", "WindowsBase", "System.Xaml", "Microsoft.Web.WebView2.Wpf", "Microsoft.Web.WebView2.Core"];

    /// <summary>Shared files whose Windows half is only WPF drawing, which the layer has.</summary>
    /// <summary>Calls into Windows, by name, and what is called instead. One that is not here is a warning: it would only fail on Linux itself.</summary>
    private static readonly Dictionary<string, string> Natives = new()
    {
        ["GetCursorPos"] = "Native.Cursor(out point.X, out point.Y)",
        ["GetSystemPowerStatus"] = "Native.Unknown(out status)",
        ["PowerGetEffectiveOverlayScheme"] = "Native.Unknown(out overlay) ? 0u : 1u"
    };

    private static readonly HashSet<string> KeepsWindows = ["Views/AccentPalette.cs", "Services/PriorityPalette.cs"];

    private readonly string _win;
    private readonly CSharpCompilation _compilation;
    private readonly Dictionary<string, SyntaxTree> _trees = new(StringComparer.OrdinalIgnoreCase);

    public CsPort(string win, string? also = null)
    {
        _win = win;
        // Without WINDOWS: the Linux half of every #if is what gets ported.
        var options = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview)
            .WithPreprocessorSymbols("NET", "NET10_0", "NET10_0_OR_GREATER", "NET9_0_OR_GREATER", "NET8_0_OR_GREATER", "CL_LINUX");
        foreach (var file in Sources(win, "*.cs").Concat(also is null ? [] : Sources(also, "*.cs")))
        {
            var text = File.ReadAllText(file);
            if (KeepsWindows.Contains(Path.GetRelativePath(win, file).Replace('\\', '/'))) text = Regex.Replace(text, @"^#(if WINDOWS|endif).*$", "", RegexOptions.Multiline);
            _trees[file] = CSharpSyntaxTree.ParseText(text, options, file);
        }
        var trees = _trees.Values.ToList();
        trees.Add(CSharpSyntaxTree.ParseText(string.Join("\n", new[] { "System", "System.Collections.Generic", "System.Linq",
            "System.Threading", "System.Threading.Tasks" }.Select(n => $"global using global::{n};")), options));
        foreach (var file in Sources(win, "*.xaml"))
            if (NamedFields(file) is { } stub) trees.Add(CSharpSyntaxTree.ParseText(stub, options));
        _compilation = CSharpCompilation.Create("windows", trees, References(win),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true));
    }

    private static IEnumerable<string> Sources(string root, string pattern) =>
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]"));

    /// <summary>What WPF generates for a page: its x:Name fields and InitializeComponent.</summary>
    private static string? NamedFields(string file)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var root = XDocument.Load(file).Root!;
        if (root.Attribute(x + "Class")?.Value is not { } cls) return null;
        var sb = new StringBuilder();
        foreach (var ns in new[] { "System.Windows", "System.Windows.Controls", "System.Windows.Controls.Primitives", "System.Windows.Media",
                     "System.Windows.Media.Effects", "System.Windows.Shapes", "System.Windows.Documents", "System.Windows.Data" })
            sb.AppendLine($"using {ns};");
        var dot = cls.LastIndexOf('.');
        sb.AppendLine($"namespace {cls[..dot]} {{ public partial class {cls[(dot + 1)..]} : {TypeName(root.Name)} {{ public void InitializeComponent() {{ }}");
        foreach (var e in root.Descendants())
        {
            if (e.Ancestors().Any(a => a.Name.LocalName is "DataTemplate" or "ControlTemplate" or "ItemsPanelTemplate")) continue;
            var name = e.Attribute(x + "Name")?.Value ?? (e.Name.NamespaceName.EndsWith("presentation") ? e.Attribute("Name")?.Value : null);
            if (name is not null) sb.AppendLine($"internal {TypeName(e.Name)} {name} = null!;");
        }
        return sb.Append("} }").ToString();

        static string TypeName(XName n)
        {
            var m = Regex.Match(n.NamespaceName, "^clr-namespace:([^;]+)");
            return m.Success ? $"global::{m.Groups[1].Value}.{n.LocalName}" : n.LocalName;
        }
    }

    private static IEnumerable<MetadataReference> References(string win)
    {
        var packs = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath is { } p && p.Contains("dotnet") ? p : @"C:\Program Files\dotnet\dotnet.exe")!, "packs");
        string Ref(string pack) => Path.Combine(Directory.GetDirectories(Path.Combine(packs, pack), "10.*").OrderBy(d => d).Last(), "ref", "net10.0");
        var bin = new[] { "Release", "Debug" }.Select(c => Path.Combine(win, "bin", c, "net10.0-windows")).Where(Directory.Exists)
            .OrderByDescending(d => Directory.GetLastWriteTime(d)).First();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dll in Directory.GetFiles(Ref("Microsoft.WindowsDesktop.App.Ref"), "*.dll")
                     .Concat(Directory.GetFiles(Ref("Microsoft.NETCore.App.Ref"), "*.dll"))
                     .Concat(Directory.GetFiles(bin, "*.dll")))
        {
            if (Path.GetFileName(dll) == "CloudLauncher.dll" || !seen.Add(Path.GetFileName(dll))) continue;
            try { System.Reflection.AssemblyName.GetAssemblyName(dll); } catch (BadImageFormatException) { continue; }
            yield return MetadataReference.CreateFromFile(dll);
        }
    }

    public string Convert(string file)
    {
        var path = Path.GetFullPath(Path.Combine(_win, file));
        var tree = _trees[path];
        var model = _compilation.GetSemanticModel(tree);
        var root = tree.GetRoot();
        var edits = new List<TextChange>();
        var used = new HashSet<string>();

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case QualifiedNameSyntax q when q.Parent is not QualifiedNameSyntax && !InUsing(q) && TypeOf(model, q) is { } t:
                    Shorten(q, q.Right, t);
                    break;
                case MemberAccessExpressionSyntax m when m.Expression is not PredefinedTypeSyntax && TypeOf(model, m) is { } t
                    && m.Expression.ToString().StartsWith("System.Windows", StringComparison.Ordinal):
                    Shorten(m, m.Name, t);
                    break;
                case MethodDeclarationSyntax { Identifier.Text: "OnRender" } d when d.Modifiers.Any(SyntaxKind.OverrideKeyword):
                    edits.Add(new TextChange(d.Modifiers.First(x => x.IsKind(SyntaxKind.ProtectedKeyword)).Span, "public"));
                    edits.Add(new TextChange(d.Identifier.Span, "Render"));
                    break;
                case MethodDeclarationSyntax { Identifier.Text: "OnRenderSizeChanged" } d when d.Modifiers.Any(SyntaxKind.OverrideKeyword):
                    edits.Add(new TextChange(d.Identifier.Span, "OnSizeChanged"));
                    break;
                case MethodDeclarationSyntax { Identifier.Text: "OnToggle" } d when d.Modifiers.Any(SyntaxKind.OverrideKeyword):
                    edits.Add(new TextChange(d.Identifier.Span, "Toggle"));
                    break;
                case MethodDeclarationSyntax { AttributeLists: { Count: > 0 } marks } d when marks.ToString().Contains("DllImport"):
                    if (Natives.GetValueOrDefault(d.Identifier.Text) is not { } instead) { Program.Warnings.Add($"{file}: {d.Identifier.Text} is a call into Windows; CsPort.Natives has nothing for it"); break; }
                    edits.Add(new TextChange(TextSpan.FromBounds(marks[0].SpanStart, d.Modifiers[0].SpanStart), ""));
                    edits.Add(new TextChange(d.Modifiers.First(x => x.IsKind(SyntaxKind.ExternKeyword)).FullSpan, ""));
                    edits.Add(new TextChange(d.SemicolonToken.Span, $" => {instead};"));
                    break;
                // Avalonia keeps the list of child visuals itself.
                case PropertyDeclarationSyntax { Identifier.Text: "VisualChildrenCount" } d when d.Modifiers.Any(SyntaxKind.OverrideKeyword):
                    edits.Add(new TextChange(d.FullSpan, ""));
                    break;
                case MethodDeclarationSyntax { Identifier.Text: "GetVisualChild" } d when d.Modifiers.Any(SyntaxKind.OverrideKeyword):
                    edits.Add(new TextChange(d.FullSpan, ""));
                    break;
                // Hit testing of an element's own is an interface there.
                case MethodDeclarationSyntax { Identifier.Text: "HitTestCore" } d when d.Modifiers.Any(SyntaxKind.OverrideKeyword):
                    edits.Add(new TextChange(TextSpan.FromBounds(d.Modifiers[0].SpanStart, d.ReturnType.SpanStart), "private "));
                    if (d.ParameterList.Parameters[0].Type?.ToString() == "PointHitTestParameters")
                    {
                        edits.Add(new TextChange(new TextSpan(d.Span.End, 0), "\n\n    bool Avalonia.Rendering.ICustomHitTest.HitTest(Avalonia.Point point) => HitTestCore(new PointHitTestParameters(point)) is not null;"));
                        if (d.Parent is ClassDeclarationSyntax { BaseList: { } bases }) edits.Add(new TextChange(new TextSpan(bases.Span.End, 0), ", Avalonia.Rendering.ICustomHitTest"));
                    }
                    break;
                case InvocationExpressionSyntax call when RegisterTyped(call, model) is { } typed:
                    edits.AddRange(typed);
                    break;
                // What draws does not know there which element it draws.
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "PushGuidelineSet" } } lines:
                    edits.Add(new TextChange(new TextSpan(lines.ArgumentList.OpenParenToken.Span.End, 0), "this, ")); break;
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax on } when model.GetSymbolInfo(on).Symbol is IMethodSymbol method && IsWpf(method.ContainingType):
                    // WPF's points and rectangles change in place, Avalonia's hand back a new one.
                    if (method is { IsStatic: false, ReturnsVoid: true, ContainingType.IsValueType: true }) edits.Add(new TextChange(on.Name.Span, "Wpf" + method.Name));
                    else if (method.Name == "Refresh" && on.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Items" } items)
                        edits.Add(new TextChange(TextSpan.FromBounds(items.Name.SpanStart, on.Name.Span.End), "RefreshItems"));
                    break;
                case MemberAccessExpressionSyntax { Name.Identifier.Text: "Extended" } mode when model.GetSymbolInfo(mode).Symbol is IFieldSymbol { ContainingType.Name: "SelectionMode" }:
                    edits.Add(new TextChange(mode.Span, "Avalonia.Controls.SelectionMode.Multiple"));
                    break;
                case AssignmentExpressionSyntax set:
                    Assignment(set);
                    break;
                // Avalonia looks a control's theme up by its exact class.
                case ClassDeclarationSyntax { OpenBraceToken: var brace } made when model.GetDeclaredSymbol(made)?.BaseType is { Name: not ("UserControl" or "Page" or "Window" or "Control") } from
                        && IsWpf(from) && IsControl(from):
                    // A class of the launcher's own does not get its style for lists, but the system's.
                    edits.Add(new TextChange(new TextSpan(brace.Span.End, 0), $"\n    protected override Type StyleKeyOverride => typeof({(from.Name == "ListBox" ? "System.Windows.Controls.PlainListBox" : from.Name)});\n"));
                    break;
                case BaseObjectCreationExpressionSyntax made when model.GetTypeInfo(made).Type is INamedTypeSymbol newType && IsWpf(newType):
                    Creation(made, newType.Name);
                    break;
                case IdentifierNameSyntax id:
                    Identifier(id);
                    break;
            }
        }

        var text = tree.GetText().WithChanges(Merge(edits)).ToString();
        // The Windows half of an #if is dropped: it would only confuse a reader of the ported file.
        text = DropWindowsHalf(text);
        if (file.EndsWith(".xaml.cs", StringComparison.Ordinal) && File.Exists(path[..^3])) text = text.TrimEnd() + "\n" + NamedParts.Members(path[..^3]) + LoaderConstructor(root, model);
        return Header(file, text, used, root) + text;

        // A type written with its whole name: Avalonia's name for it, or left alone when the layer has a class of that name.
        void Shorten(SyntaxNode whole, SimpleNameSyntax name, INamedTypeSymbol type)
        {
            if (Aliases.Map.TryGetValue(type.Name, out var full)) edits.Add(new TextChange(whole.Span, full));
        }

        // "p.X += 4" on a WPF point; and points that Avalonia counts relative to the element.
        void Assignment(AssignmentExpressionSyntax set)
        {
            if (model.GetSymbolInfo(set.Left).Symbol is not IPropertySymbol property || !IsWpf(property.ContainingType)) return;
            if (property.ContainingType.IsValueType && set.Left is MemberAccessExpressionSyntax { Expression: var target } && set.Parent is not InitializerExpressionSyntax)
            {
                var old = set.IsKind(SyntaxKind.SimpleAssignmentExpression) ? "" : $"{target}.{property.Name} {set.OperatorToken.Text[..^1]} ";
                edits.Add(new TextChange(TextSpan.FromBounds(set.SpanStart, set.Right.SpanStart), $"{target} = {target}.With{property.Name}({old}"));
                edits.Add(new TextChange(new TextSpan(set.Right.Span.End, 0), ")"));
            }
            else if (property.Name is "RenderTransformOrigin" or "StartPoint" or "EndPoint" && property.Type.Name == "Point" && property.ContainingType.Name is "UIElement" or "LinearGradientBrush")
            {
                edits.Add(new TextChange(new TextSpan(set.Right.SpanStart, 0), "Make.Relative("));
                edits.Add(new TextChange(new TextSpan(set.Right.Span.End, 0), ")"));
            }
        }

        // Constructors Avalonia's class of the name lacks.
        void Creation(BaseObjectCreationExpressionSyntax made, string type)
        {
            if (made.ArgumentList is not { Arguments.Count: > 0 and var count } args) return;
            // Windows' font names, as what a Linux desktop has.
            // A style of the layer's texts is one of Avalonia's texts.
            if (type == "Style" && args.Arguments[0].Expression is TypeOfExpressionSyntax { Type: IdentifierNameSyntax { Identifier.Text: "TextBlock" } text }) edits.Add(new TextChange(text.Span, "Avalonia.Controls.TextBlock"));
            if (type == "FontFamily") { edits.Add(new TextChange(TextSpan.FromBounds(made.NewKeyword.SpanStart, args.SpanStart), "WpfFonts.Make")); return; }
            if (type is "ImageBrush" or "DrawingBrush" && count == 1)
            {
                var property = type == "ImageBrush" ? "Source = Make.Source(" : "Drawing = (";
                edits.Add(new TextChange(new TextSpan(made.NewKeyword.SpanStart, 0), ""));
                edits.Add(new TextChange(TextSpan.FromBounds(made.NewKeyword.SpanStart, args.Arguments[0].SpanStart), $"new {Aliases.Map[type]} {{ {property}"));
                edits.Add(new TextChange(made.Initializer is { } more ? TextSpan.FromBounds(args.CloseParenToken.SpanStart, more.OpenBraceToken.Span.End) : args.CloseParenToken.Span,
                    made.Initializer is null ? ") }" : "),"));
                return;
            }
            // Two corners in any order, as a box is dragged.
            if (type == "Rect" && count == 2 && model.GetTypeInfo(args.Arguments[1].Expression).Type?.Name == "Point") type = "Corners";
            var make = (type, count) switch
            {
                ("Corners", _) => type,
                ("KeyBinding", 3) or ("LinearGradientBrush", _) or ("GeometryDrawing", 3) => type,
                ("EllipseGeometry" or "RectangleGeometry", > 1) or ("BezierSegment" or "QuadraticBezierSegment" or "LineSegment", > 1) => type,
                ("Style", 2) => type,
                _ => null
            };
            if (make is not null) edits.Add(new TextChange(TextSpan.FromBounds(made.NewKeyword.SpanStart, args.SpanStart), "Make." + make));
        }

        void Identifier(IdentifierNameSyntax id)
        {
            if (InUsing(id)) return;
            var symbol = model.GetSymbolInfo(id).Symbol ?? model.GetSymbolInfo(id).CandidateSymbols.FirstOrDefault();
            if (symbol?.ContainingAssembly is null || !WpfAssemblies.Contains(symbol.ContainingAssembly.Name)) return;
            if (symbol is INamedTypeSymbol type)
            {
                // Its short name is System.IO's here too.
                if (type is { Name: "Path", ContainingNamespace.Name: "Shapes" }) { edits.Add(new TextChange(id.Span, Aliases.Map["Path"])); return; }
                // Brushes from XAML and the named ones are not SolidColorBrush objects there, only that interface.
                if (type.Name == "SolidColorBrush" && id.Parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression or (int)SyntaxKind.IsExpression }
                        or RecursivePatternSyntax or DeclarationPatternSyntax or TypePatternSyntax or ConstantPatternSyntax or CastExpressionSyntax)
                { edits.Add(new TextChange(id.Span, "Avalonia.Media.ISolidColorBrush")); return; }
                // A window has a property of this name there.
                if (type.Name == "Clipboard") { edits.Add(new TextChange(id.Span, "System.Windows.Clipboard")); return; }
                used.Add(type.Name);
                if (type.Name == "DependencyProperty" && id.Parent is MemberAccessExpressionSyntax { Name.Identifier.Text: var call } && call.StartsWith("Register", StringComparison.Ordinal))
                    edits.Add(new TextChange(id.Span, "Dp"));
                return;
            }
            var isName = id.Parent is MemberAccessExpressionSyntax ma && ma.Name == id || id.Parent is MemberBindingExpressionSyntax;
            if (!isName && symbol.IsStatic && symbol.Name is "StyleProperty" or "HorizontalContentAlignmentProperty" or "VerticalContentAlignmentProperty" or "VisibilityProperty" or "ToolTipProperty"
                && symbol is IFieldSymbol && Aliases.Map.TryGetValue(symbol.ContainingType.Name, out var declaring) && !isName)
            { edits.Add(new TextChange(id.Span, declaring + "." + symbol.Name)); return; }
            var inInitializer = id.Parent is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } asg && asg.Left == id
                || id.Parent is NameEqualsSyntax or NameColonSyntax || id.Parent?.Parent is SubpatternSyntax
                || id.Ancestors().TakeWhile(a => a is MemberAccessExpressionSyntax or ExpressionColonSyntax).Any(a => a is ExpressionColonSyntax);
            var replacement = symbol.Name switch
            {
                "IsVisible" when symbol is IPropertySymbol { ContainingType.Name: "UIElement" } => "IsEffectivelyVisible",
                "OnRender" when symbol is IMethodSymbol => "Render",
                "OnRenderSizeChanged" when symbol is IMethodSymbol => "OnSizeChanged",
                "OnToggle" when symbol is IMethodSymbol => "Toggle",
                "ContextMenu" when symbol is IPropertySymbol { ContainingType.Name: "FrameworkElement" } => "WpfMenu",
                // An empty text is "" in WPF and null there.
                "Text" when symbol is IPropertySymbol { ContainingType.Name: "TextBox" or "TextBlock" or "ComboBox" } && IsRead(id) => "WpfText",
                "ItemsSource" when symbol is IPropertySymbol { ContainingType.Name: "ItemsControl" } => "WpfItemsSource",
                "TextChanged" when symbol is IEventSymbol { ContainingType.Name: "TextBoxBase" } => "TextChangedNow",
                "SelectionChanged" when symbol is IEventSymbol && id.Parent is MemberAccessExpressionSyntax { Expression: var from } && model.GetTypeInfo(from).Type?.Name == "TabControl" => "TabChanged",
                _ => null
            };
            var member = symbol is IPropertySymbol or IEventSymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary };
            if (member && !isName && !inInitializer && !symbol.IsStatic && id.Parent is not AttributeArgumentSyntax)
                edits.Add(new TextChange(id.Span, "this." + (replacement ?? id.Identifier.Text)));
            else if (replacement is not null)
                edits.Add(new TextChange(id.Span, replacement));
        }
    }

    /// <summary>Avalonia's XAML loader wants a constructor it could call, also for a page that is only ever made in code. This is the
    /// kind it takes that no code of the launcher's can mean by mistake.</summary>
    private static string LoaderConstructor(SyntaxNode root, SemanticModel model)
    {
        var page = root.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault(c => c.Modifiers.Any(SyntaxKind.PartialKeyword));
        if (page is null || model.GetDeclaredSymbol(page) is not INamedTypeSymbol type) return "";
        if (type.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public)) return "";
        var primary = page.ParameterList is { } own ? " : this(" + string.Join(", ", own.Parameters.Select(_ => "default!")) + ")" : "";
        return $"\npartial class {type.Name}\n{{\n    /// <summary>For the XAML loader only.</summary>\n    public {type.Name}(System.IServiceProvider _){primary} {{ }}\n}}\n";
    }

    /// <summary>DependencyProperty.Register("X", typeof(T), typeof(Owner), ...) becomes Dp.Register&lt;T&gt;("X", typeof(Owner), ...) and
    /// its field StyledProperty&lt;T&gt;: Avalonia's XAML reads the type off the field.</summary>
    private static List<TextChange>? RegisterTyped(InvocationExpressionSyntax call, SemanticModel model)
    {
        if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol { ContainingType.Name: "DependencyProperty" } method
            || !method.Name.StartsWith("Register", StringComparison.Ordinal)
            || call.ArgumentList.Arguments is not [var name, { Expression: TypeOfExpressionSyntax type } typeArgument, ..]) return null;
        var kind = method.Name == "Register" ? "StyledProperty" : "AttachedProperty";
        var edits = new List<TextChange>
        {
            new(call.Expression.Span, $"Dp.{method.Name}<{type.Type}>"),
            new(TextSpan.FromBounds(name.Span.End, typeArgument.Span.End), "")
        };
        if (!method.Name.EndsWith("ReadOnly", StringComparison.Ordinal)
            && call.Ancestors().OfType<VariableDeclarationSyntax>().FirstOrDefault() is { Parent: FieldDeclarationSyntax } field && field.Variables.Count == 1)
            edits.Add(new TextChange(field.Type.Span, $"Avalonia.{kind}<{type.Type}>"));
        return edits;
    }

    private static bool IsRead(IdentifierNameSyntax id)
    {
        SyntaxNode whole = id.Parent is MemberAccessExpressionSyntax m && m.Name == id ? m : id;
        return whole.Parent is not AssignmentExpressionSyntax set || set.Left != whole;
    }

    private static bool InUsing(SyntaxNode node) => node.IsPartOfStructuredTrivia() || node.Ancestors().Any(a =>
        a is UsingDirectiveSyntax
        || a is NamespaceDeclarationSyntax n && n.Name.Span.Contains(node.Span)
        || a is FileScopedNamespaceDeclarationSyntax f && f.Name.Span.Contains(node.Span));

    private static bool IsControl(INamedTypeSymbol? type)
    {
        for (; type is not null; type = type.BaseType) if (type is { Name: "Control", ContainingNamespace.Name: "Controls" }) return true;
        return false;
    }

    private static bool IsWpf(ISymbol? symbol) => symbol?.ContainingAssembly is { } a && WpfAssemblies.Contains(a.Name);

    private static INamedTypeSymbol? TypeOf(SemanticModel model, SyntaxNode node) =>
        model.GetSymbolInfo(node).Symbol is INamedTypeSymbol t && t.ContainingAssembly is { } a && WpfAssemblies.Contains(a.Name)
        && t.ContainingType is null ? t : null;

    /// <summary>Edits can nest (a qualified name holds identifiers): the outer one wins.</summary>
    private static List<TextChange> Merge(List<TextChange> edits)
    {
        var result = new List<TextChange>();
        foreach (var e in edits.Distinct().OrderBy(e => e.Span.Start).ThenBy(e => e.Span.Length == 0 ? 0 : 1).ThenByDescending(e => e.Span.Length))
            if (result.Count == 0 || e.Span.Start >= result[^1].Span.End) result.Add(e);
        return result;
    }

    private static string DropWindowsHalf(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var kept = new List<string>();
        var stack = new Stack<(bool Windows, bool Keep)>();
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (t.StartsWith("#if", StringComparison.Ordinal))
            {
                var not = t is "#if !WINDOWS"; var win = not || t is "#if WINDOWS";
                stack.Push((win, !win || not));
                if (win) continue;
            }
            else if (t.StartsWith("#else", StringComparison.Ordinal) && stack.Count > 0 && stack.Peek().Windows)
            {
                var top = stack.Pop(); stack.Push((true, !top.Keep));
                continue;
            }
            else if (t.StartsWith("#endif", StringComparison.Ordinal) && stack.Count > 0 && stack.Pop().Windows) continue;
            if (stack.All(s => s.Keep)) kept.Add(line);
        }
        return string.Join("\n", kept);
    }

    /// <summary>The aliases a file needs: WPF names Avalonia has under another namespace, only the ones used.</summary>
    private static string Header(string file, string text, HashSet<string> used, SyntaxNode root)
    {
        var own = root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Alias is not null).Select(u => u.Alias!.Name.Identifier.Text).ToHashSet();
        var sb = new StringBuilder($"// Ported from CloudLauncher/{file} by tools/linux-port. Do not edit: change that file and run the tool.\n");
        sb.Append("#pragma warning disable\n#nullable enable annotations\n");
        sb.Append("using CloudLauncher.Wpf;\n");
        foreach (var name in used.Where(n => n != "Path" && Aliases.Map.ContainsKey(n) && !own.Contains(n)).OrderBy(n => n, StringComparer.Ordinal))
            // Pictures are read and turned on worker threads, where Avalonia's own transforms may not be made.
            sb.Append($"using {name} = {(used.Contains("TransformedBitmap") && name.Contains("Transform") ? "CloudLauncher.Wpf.Pictures." + name : Aliases.Map[name])};\n");
        return sb.ToString();
    }
}
