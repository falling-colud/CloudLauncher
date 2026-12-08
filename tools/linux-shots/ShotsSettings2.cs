using Avalonia;
using Avalonia.Controls;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the Settings page's Display scale, Appearance, Mods, Storage and local-only files
/// sections, and for the look they change: "s2-page" (the page top to bottom), "s2-accent" (a non-default
/// accent on the instances page, an instance and the page), "s2-radius0", "s2-pixeltext" (also Monocraft),
/// "s2-zoom130" and "s2-zoom80" (also an open drop-down), "s2-default" (the default look, for the
/// before-and-after pair). Each puts the look back to the defaults when it is done.</summary>
public static class ShotsSettings2
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");

    public static bool TryRun(string name)
    {
        Action? scenario = name switch
        {
            "s2-page" => () => { Page("s2-page"); },
            "s2-default" => Default,
            "s2-accent" => Accent,
            "s2-radius0" => Radius0,
            "s2-pixeltext" => PixelText,
            "s2-zoom130" => () => Zoom(1.3, "s2-zoom130"),
            "s2-zoom80" => () => Zoom(0.8, "s2-zoom80"),
            _ => null
        };
        if (scenario is null) return false;
        try { scenario(); }
        finally { Reset(); }
        return true;
    }

    private static AppSettings Settings => App.State.Settings;

    /// <summary>The defaults again, in the settings and on screen.</summary>
    private static void Reset()
    {
        Settings.Look = new LookSettings();
        LinuxLook.Apply(Settings);
        LauncherZoom.SetLauncher(1.0);
        Pump(300);
    }

    private static void Look(Action<LookSettings> change)
    {
        change(Settings.Look ??= new LookSettings());
        LinuxLook.Apply(Settings);
        Pump(300);
    }

    /// <summary>The settings page, one window-full at a time from the top.</summary>
    private static SettingsPage Page(string prefix)
    {
        var page = new SettingsPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(2500);
        var scroller = page.FindControl<ScrollViewer>("Scroller")!;
        var step = Math.Max(200, scroller.Viewport.Height - 80);
        var max = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
        Log($"{prefix}: extent {scroller.Extent.Height:0}, viewport {scroller.Viewport.Height:0}");
        var part = 1;
        for (double y = 0; ; y += step)
        {
            scroller.Offset = new Vector(0, Math.Min(y, max));
            Pump(400);
            Shoot($"{prefix}-{part++}");
            if (y >= max) break;
        }
        return page;
    }

    private static void Pages(string prefix)
    {
        Shell.NavigateToInstances();
        Pump(2000);
        Shoot(prefix + "-instances");
        Shell.Navigate(new InstancePage(Hearthstone, "Hearthstone Valley"));
        Pump(2500);
        Shoot(prefix + "-instance");
    }

    /// <summary>Scrolls the settings page until a named control is in view.</summary>
    private static void ShootAppearance(string name)
    {
        var page = new SettingsPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(1500);
        var scroller = page.FindControl<ScrollViewer>("Scroller")!;
        var target = page.FindControl<Control>("RadiusSlider")!;
        var at = target.TranslatePoint(new Point(0, 0), scroller.Content as Visual ?? scroller) ?? default;
        scroller.Offset = new Vector(0, Math.Max(0, at.Y - 260));
        Pump(500);
        Shoot(name);
    }

    private static void Default()
    {
        Pages("s2-default");
        var page = new SettingsPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(2500);
        Shoot("s2-default-settings");
    }

    private static void Accent()
    {
        Look(l => l.Accent = "#5C7CFA");   // Cobalt
        Pages("s2-accent");
        ShootAppearance("s2-accent-settings");
        Look(l => l.Accent = "#D9A441");   // a custom one, bright
        ShootAppearance("s2-accent-custom");
    }

    private static void Radius0()
    {
        Look(l => l.Radius = 0);
        Pages("s2-radius0");
        ShootAppearance("s2-radius0-settings");
    }

    private static void PixelText()
    {
        Look(l => l.PixelText = true);
        Pages("s2-pixeltext");
        ShootAppearance("s2-pixeltext-settings");
        Look(l => l.PixelFont = LookSettings.MonocraftFont);
        ShootAppearance("s2-monocraft-settings");
        Look(l => { l.PixelFont = LookSettings.PixelifyFont; l.PixelText = false; });
        ShootAppearance("s2-pixelify-settings");
        Look(l => l.PixelHeadings = false);
        ShootAppearance("s2-noheadings-settings");
    }

    private static void Zoom(double scale, string prefix)
    {
        LauncherZoom.SetLauncher(scale);
        Pump(500);
        Log($"{prefix}: scale {LauncherZoom.Launcher}");
        Pages(prefix);
        var page = Page(prefix + "-settings");
        // A drop-down open, to see whether the popup layer scales with the page.
        var java = page.FindControl<ComboBox>("ModChannelBox");
        if (java is not null)
        {
            var scroller = page.FindControl<ScrollViewer>("Scroller")!;
            var at = java.TranslatePoint(new Point(0, 0), scroller.Content as Visual ?? scroller) ?? default;
            scroller.Offset = new Vector(0, Math.Max(0, at.Y - 200));
            Pump(400);
            java.IsDropDownOpen = true;
            Pump(800);
            if (Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(Shell) is { } overlay)
                foreach (var child in overlay.Children)
                    Log($"{prefix}: overlay {child.GetType().Name} width {child.Width} min {child.MinWidth} bounds {child.Bounds} transform {child.RenderTransform}"
                        + (child is ContentControl { Content: Control inner } ? $" inner {inner.GetType().Name} min {inner.MinWidth} bounds {inner.Bounds}" : ""));
            Log($"{prefix}: combo bounds {java.Bounds}");
            Shoot(prefix + "-dropdown");
            java.IsDropDownOpen = false;
            Pump(300);
        }
    }
}
