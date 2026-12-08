using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Views;

namespace CloudLauncher.Views;

/// <summary>A chosen colour, where a null <see cref="Hex"/> means "clear it". Cancel returns no
/// choice at all.</summary>
public readonly record struct ColorChoice(string? Hex);

/// <summary>
/// HSV colour picker (saturation/value square, hue strip, hex entry, preset swatches) shown as an
/// in-page card: the Windows launcher's ColorPickerDialog. Used for category and tag colours, where the
/// fixed eight-colour menu runs out fast.
/// </summary>
public sealed class ColorPickerCard : UserControl
{
    private readonly TaskCompletionSource<ColorChoice?> _tcs = new();

    private double _hue;          // 0-360
    private double _sat = 1;      // 0-1
    private double _val = 1;      // 0-1
    private bool _syncing;        // guards the hex box <-> sliders round trip
    private bool _draggingShade, _draggingHue;

    private readonly Panel _shade = new() { Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Cross) };
    private readonly Border _hueFill = new();
    private readonly Ellipse _shadeThumb = new()
    {
        Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2, Fill = Brushes.Transparent,
        IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
    };
    private readonly Panel _hueStrip = new() { Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Cross) };
    private readonly Border _hueThumb = new()
    {
        Height = 4, CornerRadius = new CornerRadius(2), Background = Brushes.White,
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0)), BorderThickness = new Thickness(1),
        IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top
    };
    private readonly Border _preview = new() { Width = 40, Height = 34, CornerRadius = new CornerRadius(4), Margin = new(0, 0, 10, 0) };
    private readonly TextBox _hex = new() { MaxLength = 7, FontFamily = new FontFamily("monospace"), Padding = new(10, 6) };

    /// <param name="allowNone">False leaves "No colour" out, for something that always has one.</param>
    public ColorPickerCard(string title, string? initial, IEnumerable<string>? presets = null, bool allowNone = true)
    {
        Focusable = true;
        var start = ParseHex(initial) ?? Color.FromRgb(0x5B, 0x9D, 0xF9);
        (_hue, _sat, _val) = ToHsv(start);

        var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 14) };
        heading.Classes.Add("h2");

        // Pure hue, then white across, then black down.
        _shade.Children.Add(_hueFill);
        _shade.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(255, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1) }
            }
        });
        _shade.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Color.FromArgb(255, 0, 0, 0), 1) }
            }
        });
        _shade.Children.Add(_shadeThumb);
        var shadeFrame = Framed(_shade, 8);
        shadeFrame.Margin = new(0, 0, 12, 0);

        _hueStrip.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromRgb(255, 0, 0), 0.00), new GradientStop(Color.FromRgb(255, 255, 0), 0.17),
                    new GradientStop(Color.FromRgb(0, 255, 0), 0.33), new GradientStop(Color.FromRgb(0, 255, 255), 0.50),
                    new GradientStop(Color.FromRgb(0, 0, 255), 0.67), new GradientStop(Color.FromRgb(255, 0, 255), 0.83),
                    new GradientStop(Color.FromRgb(255, 0, 0), 1.00)
                }
            },
            IsHitTestVisible = false
        });
        _hueStrip.Children.Add(_hueThumb);
        var hueFrame = Framed(_hueStrip, 8);
        hueFrame.Width = 26;

        var squares = new Grid { Height = 170, Margin = new(0, 0, 0, 14), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        squares.Children.Add(shadeFrame);
        Grid.SetColumn(hueFrame, 1);
        squares.Children.Add(hueFrame);

        _preview.BorderThickness = new Thickness(1);
        _preview.BorderBrush = (IBrush?)Application.Current?.FindResource("BorderStrongBrush") ?? Brushes.Gray;
        ToolTip.SetTip(_hex, "Type or paste a #RRGGBB value");
        var hexRow = new Grid { Margin = new(0, 0, 0, 14), ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        hexRow.Children.Add(_preview);
        Grid.SetColumn(_hex, 1);
        hexRow.Children.Add(_hex);

        var presetsLabel = new TextBlock { Text = "PRESETS", Margin = new(2, 0, 0, 6) };
        presetsLabel.Classes.Add("caption");
        var swatches = new WrapPanel { Margin = new(0, 0, 0, 16) };
        BuildSwatches(swatches, presets);

        var clear = new Button { Content = "No Colour", HorizontalAlignment = HorizontalAlignment.Left, IsVisible = allowNone };
        clear.Classes.Add("ghost");
        clear.Click += (_, _) => _tcs.TrySetResult(new ColorChoice(null));
        var cancel = new Button { Content = "Cancel", HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Classes.Add("ghost");
        cancel.Click += (_, _) => _tcs.TrySetResult(null);
        var accept = new Button { Content = "Use Colour", HorizontalContentAlignment = HorizontalAlignment.Center };
        accept.Classes.Add("primary");
        accept.Click += (_, _) => Accept();
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, accept }
        };
        var footer = new Grid();
        footer.Children.Add(clear);
        footer.Children.Add(right);

        var card = new Border
        {
            Width = 380,
            Child = new StackPanel { Children = { heading, squares, hexRow, presetsLabel, swatches, footer } }
        };
        card.Classes.Add("dialog");
        Content = card;

        _shade.PointerPressed += (_, e) => { _draggingShade = true; e.Pointer.Capture(_shade); UpdateShade(e.GetPosition(_shade)); };
        _shade.PointerMoved += (_, e) => { if (_draggingShade) UpdateShade(e.GetPosition(_shade)); };
        _shade.PointerReleased += (_, e) => { _draggingShade = false; e.Pointer.Capture(null); };
        _hueStrip.PointerPressed += (_, e) => { _draggingHue = true; e.Pointer.Capture(_hueStrip); UpdateHue(e.GetPosition(_hueStrip)); };
        _hueStrip.PointerMoved += (_, e) => { if (_draggingHue) UpdateHue(e.GetPosition(_hueStrip)); };
        _hueStrip.PointerReleased += (_, e) => { _draggingHue = false; e.Pointer.Capture(null); };
        _shade.SizeChanged += (_, _) => SyncAll(skipHexBox: true);
        _hueStrip.SizeChanged += (_, _) => SyncAll(skipHexBox: true);
        _hex.TextChanged += OnHexChanged;
        AddHandler(KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        AttachedToVisualTree += (_, _) =>
        {
            SyncAll();
            Dispatcher.UIThread.Post(() => _hex.Focus(), DispatcherPriority.Background);
        };
        SyncAll();
    }

    public Task<ColorChoice?> Result => _tcs.Task;
    public void Cancel() => _tcs.TrySetResult(null);

    /// <summary>Shows the picker over the page. Null means cancelled; a result with a null hex means the
    /// user chose "No Colour" (never, with <paramref name="allowNone"/> false).</summary>
    public static async Task<ColorChoice?> ShowAsync(MainWindow host, string title, string? initial,
        IEnumerable<string>? presets = null, bool allowNone = true)
    {
        var card = new ColorPickerCard(title, initial, presets, allowNone);
        await host.ShowCardAsync(card, card.Result, card.Cancel);
        return card.Result.Result;
    }

    private static Border Framed(Control child, double radius)
    {
        var frame = new Border
        {
            CornerRadius = new CornerRadius(radius), ClipToBounds = true, BorderThickness = new Thickness(1),
            BorderBrush = (IBrush?)Application.Current?.FindResource("BorderStrongBrush") ?? Brushes.Gray,
            Child = child
        };
        return frame;
    }

    // ── swatches ────────────────────────────────────────────────────────────────

    private void BuildSwatches(WrapPanel panel, IEnumerable<string>? extra)
    {
        // Shared accents, then a broader grid so there is always an unused colour, then the colours
        // already used in this pack.
        var hexes = AccentPalette.Colors.Select(c => c.Hex)
            .Concat(ExtendedPalette())
            .Concat(extra ?? Array.Empty<string>())
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var border = (IBrush?)Application.Current?.FindResource("BorderStrongBrush") ?? Brushes.Gray;
        foreach (var hex in hexes)
        {
            if (ParseHex(hex) is not { } color) continue;
            var swatch = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(5), Margin = new(0, 0, 6, 6),
                Background = new SolidColorBrush(color), BorderBrush = border, BorderThickness = new Thickness(1),
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            ToolTip.SetTip(swatch, hex);
            var captured = color;
            swatch.PointerReleased += (_, _) =>
            {
                (_hue, _sat, _val) = ToHsv(captured);
                SyncAll();
            };
            panel.Children.Add(swatch);
        }
    }

    /// <summary>Ten hues x four shades, generated instead of listing 40 constants.</summary>
    private static IEnumerable<string> ExtendedPalette()
    {
        double[] hues = [0, 25, 45, 95, 160, 195, 220, 265, 300, 330];
        (double s, double v)[] shades = [(0.72, 0.98), (0.85, 0.78), (0.45, 0.95), (0.60, 0.55)];
        foreach (var h in hues)
            foreach (var (s, v) in shades)
                yield return ToHex(FromHsv(h, s, v));
    }

    // ── interaction ─────────────────────────────────────────────────────────────

    private void UpdateShade(Point p)
    {
        var w = Math.Max(1, _shade.Bounds.Width);
        var h = Math.Max(1, _shade.Bounds.Height);
        _sat = Math.Clamp(p.X / w, 0, 1);
        _val = Math.Clamp(1 - p.Y / h, 0, 1);
        SyncAll();
    }

    private void UpdateHue(Point p)
    {
        var h = Math.Max(1, _hueStrip.Bounds.Height);
        _hue = Math.Clamp(p.Y / h, 0, 1) * 360;
        SyncAll();
    }

    private void OnHexChanged(object? sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        if (ParseHex(_hex.Text) is not { } color) return;   // ignore partial input until it parses
        (_hue, _sat, _val) = ToHsv(color);
        SyncAll(skipHexBox: true);
    }

    /// <summary>Pushes the current HSV to every control: the square's hue backdrop, both thumbs, the
    /// preview and the hex box.</summary>
    private void SyncAll(bool skipHexBox = false)
    {
        _syncing = true;
        try
        {
            var color = FromHsv(_hue, _sat, _val);
            _hueFill.Background = new SolidColorBrush(FromHsv(_hue, 1, 1));
            _preview.Background = new SolidColorBrush(color);
            if (!skipHexBox && _hex.Text != ToHex(color)) _hex.Text = ToHex(color);

            // Thumbs sit on top of the value they point at, so both are offset by half their size.
            var w = _shade.Bounds.Width;
            var h = _shade.Bounds.Height;
            if (w > 0 && h > 0)
                _shadeThumb.Margin = new Thickness(_sat * w - _shadeThumb.Width / 2, (1 - _val) * h - _shadeThumb.Height / 2, 0, 0);
            var hh = _hueStrip.Bounds.Height;
            if (hh > 0)
                _hueThumb.Margin = new Thickness(0, _hue / 360 * hh - _hueThumb.Height / 2, 0, 0);
        }
        finally { _syncing = false; }
    }

    private void Accept() => _tcs.TrySetResult(new ColorChoice(ToHex(FromHsv(_hue, _sat, _val))));

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { _tcs.TrySetResult(null); e.Handled = true; }
        else if (e.Key == Key.Enter && e.Source is not Button) { Accept(); e.Handled = true; }
    }

    // ── colour maths ────────────────────────────────────────────────────────────

    public static Color? ParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        var s = hex.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        if (s.Length != 7) return null;
        if (!byte.TryParse(s.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
            || !byte.TryParse(s.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
            || !byte.TryParse(s.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            return null;
        return Color.FromRgb(r, g, b);
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static (double h, double s, double v) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;

        double h = 0;
        if (d > 0)
        {
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
        }
        if (h < 0) h += 360;
        return (h, max <= 0 ? 0 : d / max, max);
    }

    private static Color FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
