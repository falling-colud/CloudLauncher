using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using CloudLauncher.Controls;
using CloudLauncher.Views;

namespace Showcase;

/// <summary>Where an element stands and what it is drawn with, in the log, to compare the Windows launcher and the Linux one by
/// numbers: CL_SHOTS_PROBE names the elements (x:Name, or part of a text), separated by commas, and every shot writes them.</summary>
public static class ScenarioProbe
{
    private static readonly string[] Wanted = (Environment.GetEnvironmentVariable("CL_SHOTS_PROBE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>With CL_SHOTS_TREE set, every shot also writes a list of all it shows: each text, picture and named element, where it stands,
    /// how large it is and what it is written with. The two launchers' lists can then be compared line by line.</summary>
    private static readonly bool Tree = Environment.GetEnvironmentVariable("CL_SHOTS_TREE") is { Length: > 0 };

    /// <summary>Places and sizes to a hundredth of a pixel, or to the last digit with CL_SHOTS_TREE=exact: what falls between two pixels goes
    /// one way or the other for less.</summary>
    private static string Place(double value) =>
        value.ToString(Environment.GetEnvironmentVariable("CL_SHOTS_TREE") == "exact" ? "0.######" : "0.##", System.Globalization.CultureInfo.InvariantCulture);

    public static void WriteTree(FrameworkElement root, string file)
    {
        if (!Tree) return;
        var lines = new List<string>();
        foreach (var e in Program.Find<FrameworkElement>(root))
        {
            if (!e.IsVisible || e.ActualWidth <= 0 || e.ActualHeight <= 0) continue;
            var type = e.GetType().Name;
            if (e is Border area && Painted(area) is { } painted && Shows(e, root))
            {
                var spot = e.TranslatePoint(new Point(0, 0), root);
                lines.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"fill\t{painted}\t{Place(spot.X)}\t{Place(spot.Y)}\t{Place(e.ActualWidth)}\t{Place(e.ActualHeight)}\t0\tNormal\t-\t{e.Opacity:0.##}"));
            }
            var plain = e is TextBlock || type == "AccessText";
            var text = plain ? WordsOf(e) : e is TextBox b ? b.Text ?? "" : "";
            var name = e.Name ?? "";
            var kind = plain ? "text" : IsPage(e) ? "web" : e is TextBox && type != "PasswordBox" ? "box" : e is Image ? "image" : name.Length > 0 && !name.StartsWith("PART_") ? "part" : "";
            if (kind.Length == 0 || kind == "text" && text.Length == 0 || type == "Popup" || !Shows(e, root)) continue;
            var at = e.TranslatePoint(new Point(0, 0), root);
            var brush = kind == "part" ? null : TextElement.GetForeground(e) as SolidColorBrush;
            var colour = brush is null ? "-" : $"{brush.Color.A:X2}{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}";
            var label = kind == "text" || kind == "box" ? text.Replace("\n", " ").Replace("\r", "").Replace("\t", " ") : kind == "web" ? Named(e) : name;
            lines.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{kind}\t{label}\t{Place(at.X)}\t{Place(at.Y)}\t{Place(e.ActualWidth)}\t{Place(e.ActualHeight)}\t{TextElement.GetFontSize(e):0.##}\t{TextElement.GetFontWeight(e)}\t{colour}\t{e.Opacity:0.##}"));
        }
        var plainNumbers = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var s in Program.Find<ScrollViewer>(root))
        {
            if (!s.IsVisible || s.ActualWidth <= 0 || s.ActualHeight <= 0 || !Shows(s, root) || s.ExtentHeight <= s.ViewportHeight && s.ExtentWidth <= s.ViewportWidth) continue;
            var at = s.TranslatePoint(new Point(0, 0), root);
            lines.Add(string.Create(plainNumbers, $"scroll\t{Named(s)}\t{Place(at.X)}\t{Place(at.Y)}\t{s.ViewportWidth:0.##}\t{s.ViewportHeight:0.##}\t{s.ExtentWidth:0.##} x {s.ExtentHeight:0.##}\t{s.HorizontalOffset:0.##} , {s.VerticalOffset:0.##}\t-\t1"));
        }
        foreach (var g in Program.Find<DataGrid>(root))
        {
            if (!g.IsVisible || g.ActualWidth <= 0) continue;
            lines.Add(string.Create(plainNumbers, $"table\t{Named(g)}\t0\t0\t{g.ActualWidth:0.##}\t{g.ActualHeight:0.##}\t{g.Items.Count}\t{string.Join(" | ", g.Columns.Select(c => c.ActualWidth.ToString("0.##", plainNumbers)))}\t-\t1"));
        }
        System.IO.File.WriteAllLines(file, lines);
    }

    /// <summary>With CL_SHOTS_STATES set, every shot is taken again with all its controls under the mouse, then pressed, then holding the
    /// keyboard: what a style does then shows at no other time.</summary>
    private static readonly string[] States = Environment.GetEnvironmentVariable("CL_SHOTS_STATES") is { Length: > 0 } ? ["hover", "pressed", "focus"] : [];

    public static void InEachState(FrameworkElement root, Action<string> shoot)
    {
        if (States.Length == 0 || !Tree) return;
        var all = Program.Find<FrameworkElement>(root).Where(e => e.IsVisible && e.IsEnabled && !IsPage(e)).ToList();
        foreach (var state in States)
        {
            foreach (var e in all) Program.Put(e, state, true);
            Program.Pump(350);
            shoot(state);
            foreach (var e in all) Program.Put(e, state, false);
        }
        Program.Pump(350);
    }

    /// <summary>What an area is painted with: ground, edge, their measures and the launcher's own touches. Null when nothing of it shows.</summary>
    private static string? Painted(Border b)
    {
        string ground = Paint(b.Background), edge = b.BorderThickness is { Left: 0, Top: 0, Right: 0, Bottom: 0 } ? "-" : Paint(b.BorderBrush);
        var shadow = b is SlateBorder { Shadow: true };
        if (ground == "-" && edge == "-" && !shadow) return null;
        var (t, c) = (b.BorderThickness, b.CornerRadius);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{ground} {(edge == "-" ? edge : $"{edge} {t.Left:0.##},{t.Top:0.##},{t.Right:0.##},{t.Bottom:0.##}")} round {c.TopLeft:0.##},{c.TopRight:0.##},{c.BottomRight:0.##},{c.BottomLeft:0.##}{(shadow ? " shadow" : "")}{(b is SlateBorder s ? " " + s.Role : "")}");
    }

#if WINDOWS
    private static string Paint(Brush? brush) => brush is null ? "-" : brush is SolidColorBrush s ? Shade(s.Color.A, s.Color.R, s.Color.G, s.Color.B, s.Opacity) : brush.GetType().Name;
#else
    private static string Paint(Avalonia.Media.IBrush? brush) => brush is null ? "-" : brush is Avalonia.Media.ISolidColorBrush s ? Shade(s.Color.A, s.Color.R, s.Color.G, s.Color.B, s.Opacity) : brush.GetType().Name.Replace("Immutable", "");
#endif
    private static string Shade(byte a, byte r, byte g, byte b, double opacity)
    {
        var strength = (byte)Math.Round(a * opacity);
        return strength == 0 ? "-" : $"{strength:X2}{r:X2}{g:X2}{b:X2}";
    }

    /// <summary>The element's own name or that of the nearest one around it that has any.</summary>
    private static string Named(FrameworkElement e)
    {
        for (DependencyObject? at = e; at is not null; at = VisualTreeHelper.GetParent(at))
            if (at is FrameworkElement { Name: { Length: > 0 } name } && char.IsUpper(name[0]) && !name.StartsWith("PART_") && !name.StartsWith("DG_")) return name;
        return e.GetType().Name;
    }

    /// <summary>A description: Windows shows it in a browser, the Linux launcher draws it itself.</summary>
    private static bool IsPage(FrameworkElement e) => e is RichDescriptionView or RichDescriptionEditor;

    /// <summary>Whether a pixel of it at least can be seen: it is not faded out, nothing around it cuts it off, and it is not inside a description.</summary>
    private static bool Shows(FrameworkElement e, FrameworkElement root)
    {
        double left = double.NegativeInfinity, top = double.NegativeInfinity, right = double.PositiveInfinity, bottom = double.PositiveInfinity;
        void Within(FrameworkElement f, Rect area)
        {
            Point a = f.TranslatePoint(new Point(area.X, area.Y), root), b = f.TranslatePoint(new Point(area.X + area.Width, area.Y + area.Height), root);
            (left, top) = (Math.Max(left, Math.Min(a.X, b.X)), Math.Max(top, Math.Min(a.Y, b.Y)));
            (right, bottom) = (Math.Min(right, Math.Max(a.X, b.X)), Math.Min(bottom, Math.Max(a.Y, b.Y)));
        }
        Within(e, new Rect(0, 0, e.ActualWidth, e.ActualHeight));
        for (DependencyObject? at = e; at is not null && at != root; at = VisualTreeHelper.GetParent(at))
        {
            if (at is not FrameworkElement f) continue;
            if (f.Opacity < 0.01 || f != e && IsPage(f)) return false;
            if (f.ClipToBounds) Within(f, new Rect(0, 0, f.ActualWidth, f.ActualHeight));
            if (f.Clip is { } own) Within(f, own.Bounds);
#if WINDOWS
            if (f is ScrollContentPresenter) Within(f, new Rect(0, 0, f.ActualWidth, f.ActualHeight));
            if (System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(f) is { } cut) { if (cut.IsEmpty()) return false; Within(f, cut.Bounds); }
#endif
            if (right - left < 1 || bottom - top < 1) return false;
        }
        return true;
    }

#if WINDOWS
    // (A TextBlock with links or bold words in it says only its first run in Text.)
    private static string WordsOf(FrameworkElement e) =>
        e is TextBlock { Inlines.Count: > 0 } t ? new TextRange(t.ContentStart, t.ContentEnd).Text : e.GetType().GetProperty("Text")?.GetValue(e) as string ?? "";
#else
    private static string WordsOf(FrameworkElement e) =>
        e is TextBlock { Inlines: { Count: > 0 } parts } ? parts.Text ?? "" : e.GetType().GetProperty("Text")?.GetValue(e) as string ?? "";
#endif

    public static void Write(FrameworkElement root)
    {
        foreach (var name in Wanted)
            foreach (var e in Program.Find<FrameworkElement>(root).Where(e => e.Name == name || e is TextBlock t && t.Text.Contains(name)).Take(3).ToList())
            {
                var depth = 0;
                for (DependencyObject? at = e; at is FrameworkElement f && depth < 9; at = VisualTreeHelper.GetParent(at), depth++)
                {
                    var p = f.TranslatePoint(new Point(0, 0), root);
                    Program.Log($"probe {name} {new string(' ', depth)}{f.GetType().Name} '{f.Name}' at {p.X:0.##},{p.Y:0.##} is {f.ActualWidth:0.##}x{f.ActualHeight:0.##}"
                        + $" wants {f.DesiredSize.Width:0.##}x{f.DesiredSize.Height:0.##} margin {f.Margin.Left},{f.Margin.Top},{f.Margin.Right},{f.Margin.Bottom}"
                        + $" text {TextElement.GetFontSize(f):0.##} {TextElement.GetFontWeight(f)} {TextElement.GetFontFamily(f)}");
                }
            }
    }
}
