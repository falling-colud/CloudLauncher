// Ported from CloudLauncher/UiScale.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
using FrameworkElement = Avalonia.Controls.Control;
using ScaleTransform = Avalonia.Media.ScaleTransform;
using Transform = Avalonia.Media.Transform;
using System.Windows;
using System.Windows.Media;

namespace CloudLauncher;

/// <summary>
/// UI scale settings. The launcher scale zooms the whole main window; the mod-list scale is an
/// extra zoom on the mod entries in the list and browse views, on top of the launcher scale.
/// </summary>
public static class UiScale
{
    public const double Min = 0.7, Max = 1.6;

    public static double Launcher => Clamp(App.State.Settings.LauncherScale);
    public static double ModList  => Clamp(App.State.Settings.ModListScale);

    public static double Clamp(double v) => double.IsFinite(v) ? Math.Clamp(v, Min, Max) : 1.0;

    /// <summary>Raised after either scale changes so open views can re-apply it.</summary>
    public static event Action? Changed;
    public static void NotifyChanged() => Changed?.Invoke();

    /// <summary>One press of Ctrl + or Ctrl -, or one wheel notch with Ctrl held: 10%, the step browsers
    /// use. A multiple of the settings slider's 5% ticks, so the slider lands on one.</summary>
    public const double Step = 0.1;

    /// <summary>Zooms the launcher <paramref name="steps"/> steps in (positive) or out, within
    /// <see cref="Min"/>..<see cref="Max"/>, and saves it as the Launcher scale in Settings.</summary>
    /// <returns>False when it was already at the limit, so nothing changed.</returns>
    public static bool ZoomBy(int steps) => SetLauncher(Launcher + steps * Step);

    /// <summary>Back to 100% (Ctrl 0).</summary>
    public static bool ResetZoom() => SetLauncher(1.0);

    private static bool SetLauncher(double scale)
    {
        // Rounded to the slider's 5% grid, so repeated steps never drift off it.
        var v = Clamp(Math.Round(scale * 20) / 20);
        if (Math.Abs(v - Launcher) < 0.001) return false;
        App.State.Settings.LauncherScale = v;
        App.State.Settings.Save();
        NotifyChanged();
        return true;
    }

    /// <summary>Applies (or clears, at 100%) the mod-list scale as a uniform LayoutTransform.</summary>
    public static void ApplyModListScale(FrameworkElement? container)
    {
        if (container is null) return;
        var s = ModList;
        container.LayoutTransform = Math.Abs(s - 1.0) < 0.001 ? Transform.Identity : new ScaleTransform(s, s);
    }
}
