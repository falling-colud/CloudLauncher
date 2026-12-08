using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>
/// The Launcher scale of Settings > Display scale (70% to 160%): the whole window content as a layout zoom,
/// as the Windows launcher's RootScale does. Ctrl + and Ctrl - step it, Ctrl 0 goes back to 100%, and
/// Ctrl with the mouse wheel (a touchpad pinch arrives as one) or a pinch on a touch screen zooms too. The
/// value is <see cref="AppSettings.LauncherScale"/>, so it is the same setting on both launchers.
/// </summary>
/// <remarks>A layout zoom, not a bitmap one: text is laid out and drawn at the zoomed size, so it stays
/// crisp. Cards over the page live in the window content and scale with it; popups (menus, drop-downs) are
/// in a layer of their own beside the content, so each one is scaled as it opens.</remarks>
public static class LauncherZoom
{
    public const double Min = 0.7, Max = 1.6;

    /// <summary>One press of Ctrl + or Ctrl -, or one wheel notch: 10%, the step browsers use. A multiple of
    /// the settings slider's 5% ticks, so the slider lands on one.</summary>
    public const double Step = 0.1;

    public static double Launcher => Clamp(App.State.Settings.LauncherScale);

    public static double Clamp(double v) => double.IsFinite(v) ? Math.Clamp(v, Min, Max) : 1.0;

    /// <summary>Raised after the scale changed, from anywhere.</summary>
    public static event Action? Changed;

    /// <summary>Zooms <paramref name="steps"/> steps in (positive) or out and saves it as the Launcher scale.
    /// False when it was already at the limit.</summary>
    public static bool ZoomBy(int steps) => SetLauncher(Launcher + steps * Step);

    /// <summary>Back to 100% (Ctrl 0).</summary>
    public static bool ResetZoom() => SetLauncher(1.0);

    /// <summary>Sets the scale (from the settings slider too).</summary>
    public static bool SetLauncher(double scale)
    {
        // Rounded to the slider's 5% grid, so repeated steps never drift off it.
        var v = Clamp(Math.Round(scale * 20) / 20);
        if (Math.Abs(v - Launcher) < 0.001) return false;
        App.State.Settings.LauncherScale = v;
        try { App.State.Settings.Save(); }
        catch (Exception ex) { AppLog.LogError("settings", ex); }
        Changed?.Invoke();
        return true;
    }

    // ── on the window ─────────────────────────────────────────────────────────

    /// <summary>Puts the window's content under a layout zoom and listens for the zoom keys and wheel.
    /// Call once, after the window's XAML is loaded.</summary>
    public static void Attach(Window window)
    {
        if (window.Content is not Control content) return;
        var zoom = new LayoutTransformControl();
        window.Content = null;
        zoom.Child = content;
        window.Content = zoom;

        var hooked = false;
        void Apply()
        {
            var s = Launcher;
            // At 100% no transform at all, so the window draws exactly as it did before there was a zoom.
            zoom.LayoutTransform = Math.Abs(s - 1.0) < 0.001 ? null : new ScaleTransform(s, s);
            if (OverlayLayer.GetOverlayLayer(window) is not { } overlay) return;
            if (!hooked)
            {
                hooked = true;
                overlay.Children.CollectionChanged += (_, e) =>
                {
                    if (e.NewItems is null) return;
                    foreach (var item in e.NewItems)
                    {
                        if (item is not Control { } popup) continue;
                        ScalePopup(popup);
                        // A drop-down is made as wide as the control it opens from, as that control
                        // is drawn (already zoomed), and the popup is then zoomed on top of that.
                        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        {
                            if (popup is not IPopupHost || popup.MinWidth <= 0 || Math.Abs(Launcher - 1.0) < 0.001) return;
                            // It is centred under that control by its layout width, so it moves back by what
                            // the narrower (or wider) layout width shifted it.
                            var drawn = popup.MinWidth;
                            popup.MinWidth = drawn / Launcher;
                            popup.RenderTransform = new MatrixTransform(
                                Matrix.CreateScale(Launcher, Launcher) * Matrix.CreateTranslation(-(drawn - popup.MinWidth) / 2, 0));
                        }, Avalonia.Threading.DispatcherPriority.Loaded);
                    }
                };
            }
            foreach (var child in overlay.Children) ScalePopup(child);
        }

        Apply();
        Changed += Apply;
        window.Opened += (_, _) => Apply();
        window.Closed += (_, _) => Changed -= Apply;

        window.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        window.GestureRecognizers.Add(new PinchGestureRecognizer());
        window.AddHandler(Gestures.PinchEvent, OnPinch, RoutingStrategies.Bubble);
        window.AddHandler(Gestures.PinchEndedEvent, (_, _) => _pinchLast = 1, RoutingStrategies.Bubble);
    }

    /// <summary>Scales a popup (a menu, a drop-down, a tip) by the launcher scale, from its top-left corner,
    /// which is where the popup layer puts it.</summary>
    /// <remarks>The layer works in window coordinates and sizes a popup by its own layout, so a transform on
    /// the whole layer would scale the positions too (a drop-down opening at 130% of where it should).</remarks>
    private static void ScalePopup(Control? popup)
    {
        if (popup is not IPopupHost) return;
        var s = Launcher;
        popup.RenderTransformOrigin = RelativePoint.TopLeft;
        popup.RenderTransform = Math.Abs(s - 1.0) < 0.001 ? null : new ScaleTransform(s, s);
    }

    /// <summary>Ctrl + and Ctrl - zoom a step (main keyboard or keypad), Ctrl 0 goes back to 100%. Alt must
    /// be up: AltGr is Ctrl+Alt, and AltGr+0 types a brace on many layouts.</summary>
    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || (e.KeyModifiers & KeyModifiers.Control) == 0 || (e.KeyModifiers & KeyModifiers.Alt) != 0) return;
        switch (e.Key)
        {
            case Key.OemPlus or Key.Add: ZoomBy(1); break;
            case Key.OemMinus or Key.Subtract: ZoomBy(-1); break;
            case Key.D0 or Key.NumPad0: ResetZoom(); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Wheel travel with Ctrl held, kept until it makes a whole notch: a precision touchpad's pinch
    /// arrives as Ctrl and many small deltas.</summary>
    private static double _wheel;

    /// <summary>Ctrl + mouse wheel zooms like Ctrl + and Ctrl -, one step per notch. Not over a planning
    /// board or the dependency graph: their wheel (and a pinch) zooms the board itself.</summary>
    private static void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Handled || (e.KeyModifiers & KeyModifiers.Control) == 0 || (e.KeyModifiers & KeyModifiers.Alt) != 0)
        {
            _wheel = 0;
            return;
        }
        if (OverBoard(e.Source)) return;

        _wheel += e.Delta.Y;
        var notches = (int)_wheel;
        if (notches != 0)
        {
            _wheel -= notches;
            ZoomBy(notches);
        }
        e.Handled = true;
    }

    private static double _pinchLast = 1;

    /// <summary>A pinch on a touch screen: a step each time the fingers have moved a tenth apart or
    /// together.</summary>
    private static void OnPinch(object? sender, PinchEventArgs e)
    {
        if (e.Handled || OverBoard(e.Source)) return;
        var ratio = e.Scale / _pinchLast;
        if (ratio >= 1.1) { ZoomBy(1); _pinchLast = e.Scale; }
        else if (ratio <= 1 / 1.1) { ZoomBy(-1); _pinchLast = e.Scale; }
        e.Handled = true;
    }

    /// <summary>True when the event came from a planning board or the dependency graph, which zoom
    /// themselves. Matched by type name so the boards stay free of this file.</summary>
    private static bool OverBoard(object? source)
    {
        for (var v = source as Visual; v is not null; v = v.GetVisualParent())
        {
            var name = v.GetType().Name;
            if (name.StartsWith("ModPlan", StringComparison.Ordinal) || name.StartsWith("ModGraph", StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
