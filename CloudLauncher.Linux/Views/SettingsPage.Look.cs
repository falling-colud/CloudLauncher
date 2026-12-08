using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>The Display scale and Appearance sections of Settings, the same settings (and the same
/// <see cref="LookSettings"/> fields) as the Windows launcher's Settings > Display scale and Appearance.</summary>
public partial class SettingsPage
{
    private static LookSettings Look => Settings.Look ??= new LookSettings();

    // ── display scale ────────────────────────────────────────────────────────

    private static string ScaleText(double scale) => $"{scale * 100:0}%";

    private void ShowScale()
    {
        ScaleSlider.Value = LauncherZoom.Launcher;
        ScaleLabel.Text = ScaleText(LauncherZoom.Launcher);
    }

    private void OnScaleChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (ScaleLabel is null) return;
        ScaleLabel.Text = ScaleText(ScaleSlider.Value);
        if (_suppress) return;
        LauncherZoom.SetLauncher(ScaleSlider.Value);
    }

    /// <summary>Ctrl + / Ctrl - or the wheel changed the scale with this page open: the slider follows.</summary>
    private void OnZoomChanged()
    {
        if (Math.Abs(ScaleSlider.Value - LauncherZoom.Launcher) < 0.001) return;
        var was = _suppress;
        _suppress = true;
        try { ShowScale(); }
        finally { _suppress = was; }
    }

    // ── appearance ───────────────────────────────────────────────────────────

    private static string RadiusText(int steps) => steps <= 0 ? "Square" : $"{steps} px";

    private void ShowLook()
    {
        var look = Look;
        var accent = LinuxLook.ParseHex(look.Accent) ?? Color.Parse(LookSettings.DefaultAccent);

        AccentSwatches.Children.Clear();
        string? named = null;
        foreach (var (name, hex) in LinuxLook.SlateAccents)
        {
            var selected = LinuxLook.ParseHex(hex) == accent;
            if (selected) named = name;
            var swatch = new Button
            {
                Tag = hex,
                Content = new Border
                {
                    Background = new SolidColorBrush(Color.Parse(hex)).ToImmutable(),
                    CornerRadius = new CornerRadius(3),
                },
            };
            swatch.Classes.Add("swatch");
            if (selected) swatch.Classes.Add("selected");
            ToolTip.SetTip(swatch, name);
            swatch.Click += OnPickAccent;
            AccentSwatches.Children.Add(swatch);
        }
        AccentName.Text = named ?? $"Custom {LinuxLook.ToHex(accent)}";

        RadiusSlider.Value = Math.Clamp(look.Radius, 0, LookSettings.MaxRadius);
        RadiusLabel.Text = RadiusText((int)RadiusSlider.Value);

        BuildPixelFonts();
        var chosen = LinuxLook.PixelFontFor(look.PixelFont).Family;
        foreach (RadioButton option in PixelFontOptions.Children)
            option.IsChecked = (string?)option.Tag == chosen;

        PixelHeadingsBox.IsChecked = look.PixelHeadings;
        PixelTextBox.IsChecked = look.PixelText;
        ShadowsBox.IsChecked = look.Shadows;

        // Windows has two more styles; the Linux launcher keeps the choice but draws Slate Dark.
        LookHint.Text = !look.IsSlate || look.IsVanilla
            ? "The Classic and Vanilla looks are Windows only. This launcher draws Slate Dark, and your choice stays saved."
            : "";
        LookHint.IsVisible = LookHint.Text.Length > 0;
    }

    /// <summary>One segment per pixel font, labelled in that font; built once.</summary>
    private void BuildPixelFonts()
    {
        if (PixelFontOptions.Children.Count > 0) return;
        foreach (var spec in LinuxLook.PixelFonts)
        {
            var option = new RadioButton
            {
                GroupName = "PixelFont",
                Tag = spec.Family,
                Content = new TextBlock
                {
                    Text = spec.Family,
                    FontFamily = LinuxLook.PixelFamily(spec),
                    FontSize = spec.Brand,
                },
            };
            option.Classes.Add("segment");
            ToolTip.SetTip(option, spec.Family == LookSettings.PixeloidFont ? spec.Family + " (the default)" : spec.Family);
            option.IsCheckedChanged += OnPixelFontChecked;
            PixelFontOptions.Children.Add(option);
        }
    }

    /// <summary>Applies the look as it is now and keeps the controls in step with it.</summary>
    /// <param name="soon">A slider is being dragged: save a moment after the last step, not on every one.</param>
    private void ApplyLook(bool soon = false)
    {
        LinuxLook.Apply(Settings);
        if (soon) SaveSoon();
        else Save();
        var was = _suppress;
        _suppress = true;
        try { ShowLook(); }
        finally { _suppress = was; }
    }

    private void OnPickAccent(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string hex }) return;
        Look.Accent = hex;
        ApplyLook();
    }

    private async void OnCustomAccent(object? sender, RoutedEventArgs e)
    {
        try
        {
            var choice = await ColorPickerCard.ShowAsync(MainWindow.Current, "Accent Colour", Look.Accent,
                LinuxLook.SlateAccents.Select(a => a.Hex));
            if (choice is null) return;
            Look.Accent = choice.Value.Hex ?? LookSettings.DefaultAccent;
            ApplyLook();
        }
        catch (Exception ex)
        {
            AppLog.LogError("settings", ex);
            MainWindow.Current.Toast("Could not open the colour picker: " + ex.Message, danger: true);
        }
    }

    private void OnRadiusChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (RadiusLabel is null) return;
        RadiusLabel.Text = RadiusText((int)RadiusSlider.Value);
        if (_suppress) return;
        Look.Radius = (int)RadiusSlider.Value;
        ApplyLook(soon: true);
    }

    private void OnPixelFontChecked(object? sender, RoutedEventArgs e)
    {
        if (_suppress || sender is not RadioButton { Tag: string family, IsChecked: true }) return;
        Look.PixelFont = family;
        ApplyLook();
    }

    private void OnLookToggle(object? sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        var look = Look;
        look.PixelHeadings = PixelHeadingsBox.IsChecked == true;
        look.PixelText = PixelTextBox.IsChecked == true;
        look.Shadows = ShadowsBox.IsChecked == true;
        ApplyLook();
    }

    /// <summary>Back to the defaults of what this page shows. What only the Windows launcher shows (style,
    /// skin, motion, pixel icons, transitions, click sounds) stays as it is in the shared settings.</summary>
    private void OnResetLook(object? sender, RoutedEventArgs e)
    {
        var fresh = new LookSettings();
        var look = Look;
        look.Accent = fresh.Accent;
        look.Radius = fresh.Radius;
        look.PixelFont = fresh.PixelFont;
        look.PixelHeadings = fresh.PixelHeadings;
        look.PixelText = fresh.PixelText;
        look.Shadows = fresh.Shadows;
        ApplyLook();
        MainWindow.Current.Toast("The look is back to the defaults.");
    }
}
