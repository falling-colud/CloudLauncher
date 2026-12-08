using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>A heading row in the List view when it is sorted by category.</summary>
public sealed record ModGroupHeader(string Name, int Count, IBrush Brush);

/// <summary>
/// The small converters the mod rows bind through (the Windows launcher's ModConverters), for the
/// Modpack Management list, graph and categories views.
/// </summary>
public static class ModLook
{
    /// <summary>A hex colour as a brush, or null when it is empty or malformed.</summary>
    public static IBrush? BrushOf(string? hex, byte alpha = 255)
    {
        if (string.IsNullOrWhiteSpace(hex) || !Color.TryParse(hex, out var c)) return null;
        return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    /// <summary>The colour of a priority band: the accent palette in order, grey below zero.</summary>
    public static Color PriorityColor(int priority)
    {
        if (priority < 0) return Color.FromRgb(0x7C, 0x85, 0x97);
        var palette = AccentPalette.Colors;
        return Color.Parse(palette[(Math.Max(priority, 1) - 1) % 6].Hex);
    }

    public static readonly IValueConverter PriorityBrush =
        new FuncValueConverter<int, IBrush?>(p => new SolidColorBrush(PriorityColor(p)));

    public static readonly IValueConverter NonZero = new FuncValueConverter<int, bool>(p => p != 0);

    public static readonly IValueConverter SideLabel = new FuncValueConverter<ModSide, string>(s => s switch
    {
        ModSide.Client => "CLIENT",
        ModSide.Server => "SERVER",
        _ => ""
    });

    /// <summary>A tag's pill: its colour at low strength behind, the colour itself on the text.</summary>
    public static readonly IValueConverter TagBack = new FuncValueConverter<string?, IBrush?>(hex => BrushOf(hex, 0x33));

    public static readonly IValueConverter TagFore = new FuncValueConverter<string?, IBrush?>(hex => BrushOf(hex));

    /// <summary>"1 mod", "3 mods".</summary>
    public static readonly IValueConverter InstancesLabel = new FuncValueConverter<int, string>(n =>
        n == 0 ? "Not in an instance" : n == 1 ? "In 1 instance" : $"In {n} instances");

    public static string Mods(int n) => n == 1 ? "1 mod" : $"{n} mods";
}

/// <summary>The three-bar meter a mod's content size is drawn with (none, small, medium or large lit).</summary>
public sealed class ModSizeMeter : Control
{
    public static readonly StyledProperty<int> SizeProperty = AvaloniaProperty.Register<ModSizeMeter, int>(nameof(Size));

    static ModSizeMeter()
    {
        AffectsRender<ModSizeMeter>(SizeProperty);
    }

    public ModSizeMeter()
    {
        Width = 14;
        Height = 12;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        IsHitTestVisible = false;
    }

    public int Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Size <= 0) return;
        var on = this.FindResource("AccentBrush") as IBrush ?? Brushes.Gray;
        var off = this.FindResource("BorderStrongBrush") as IBrush ?? Brushes.DimGray;
        for (var i = 0; i < 3; i++)
        {
            var h = 4 + i * 4;
            context.FillRectangle(i < Size ? on : off, new Rect(i * 5, Height - h, 4, h));
        }
    }
}
