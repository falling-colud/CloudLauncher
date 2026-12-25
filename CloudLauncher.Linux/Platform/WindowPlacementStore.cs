using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CloudLauncher.Services;

namespace CloudLauncher;

/// <summary>Opens the launcher window the way it was when it last closed, as the Windows launcher's class of this name does.</summary>
/// <remarks>Avalonia only reports the maximized bounds of a maximized window, so the normal ones are noted whenever the window
/// has settled in its normal state. A window that was maximized opens at its old normal bounds first and is maximized once it is
/// up: mapped maximized, some X11 window managers keep no normal bounds for it, and un-maximizing dropped it in the corner.</remarks>
internal static class WindowPlacementStore
{
    private static PixelPoint _position;
    private static Size _size;
    private static bool _known;
    private static WindowState _beforeMinimize = WindowState.Normal;
    private static DispatcherTimer? _settle;

    /// <summary>Call before the window is shown: a remembered placement replaces the centred start.</summary>
    public static void PrepareRestore(Window window, AppSettings settings)
    {
        _settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        // In between a maximize there are sizes that are neither, in no fixed order.
        _settle.Tick += (_, _) => { _settle.Stop(); Note(window); };
        void Soon() { _settle.Stop(); _settle.Start(); }
        window.PositionChanged += (_, _) => Soon();
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty)
            {
                if (e.NewValue is WindowState.Minimized && e.OldValue is WindowState before and not WindowState.Minimized) _beforeMinimize = before;
                Soon();
            }
            else if (e.Property == TopLevel.ClientSizeProperty) Soon();
        };
        if (settings.MainWindowPlacement is not { } saved || !saved.IsUsable()) return;
        window.Width = Math.Max(saved.Width, window.MinWidth);
        window.Height = Math.Max(saved.Height, window.MinHeight);
        PlaceOnScreen(window, saved);
    }

    /// <summary>Call when the window has opened.</summary>
    public static void Restore(Window window, AppSettings settings)
    {
        if (settings.MainWindowPlacement is not { } saved || !saved.IsUsable()) return;
        try
        {
            // Before it was shown there may have been no screens to place it on.
            if (!_known) PlaceOnScreen(window, saved);
            if (saved.Maximized) Dispatcher.UIThread.Post(() => window.WindowState = WindowState.Maximized, DispatcherPriority.Background);
        }
        catch (Exception ex) { AppLog.LogError("window", ex); }
    }

    /// <summary>Puts the window at the saved bounds, on a screen that is there now: an unplugged monitor or a lower resolution
    /// would otherwise open it out of reach. The size is kept when it fits.</summary>
    private static void PlaceOnScreen(Window window, WindowPlacementEntry saved)
    {
        var position = new PixelPoint((int)Math.Round(saved.Left), (int)Math.Round(saved.Top));
        var screen = window.Screens.ScreenFromPoint(position) ?? window.Screens.ScreenFromPoint(new PixelPoint(position.X + 40, position.Y + 20));
        if (screen is null) return;
        var work = screen.WorkingArea;
        var scale = screen.Scaling > 0 ? screen.Scaling : 1;
        var size = new Size(Math.Min(Math.Max(saved.Width, window.MinWidth), work.Width / scale), Math.Min(Math.Max(saved.Height, window.MinHeight), work.Height / scale));
        position = new PixelPoint(
            Math.Clamp(position.X, work.X, Math.Max(work.X, work.Right - (int)Math.Ceiling(size.Width * scale))),
            Math.Clamp(position.Y, work.Y, Math.Max(work.Y, work.Bottom - (int)Math.Ceiling(size.Height * scale))));
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = position;
        window.Width = size.Width;
        window.Height = size.Height;
        (_position, _size, _known) = (position, size, true);
    }

    private static void Note(Window window)
    {
        if (window.WindowState != WindowState.Normal || !window.IsVisible) return;
        (_position, _size, _known) = (window.Position, window.ClientSize, true);
    }

    /// <summary>Remembers the window's normal bounds and whether it is maximized. Call while it is still open (Closing).</summary>
    public static void Save(Window window, AppSettings settings)
    {
        try
        {
            _settle?.Stop();
            Note(window);
            if (!_known) return;
            var state = window.WindowState == WindowState.Minimized ? _beforeMinimize : window.WindowState;
            var entry = new WindowPlacementEntry
            {
                Left = _position.X, Top = _position.Y, Width = Math.Round(_size.Width), Height = Math.Round(_size.Height),
                Maximized = state is WindowState.Maximized or WindowState.FullScreen,
            };
            if (!entry.IsUsable()) return;
            if (settings.MainWindowPlacement is { } old && old.Left == entry.Left && old.Top == entry.Top && old.Width == entry.Width
                && old.Height == entry.Height && old.Maximized == entry.Maximized) return;
            settings.MainWindowPlacement = entry;
            settings.Save();
        }
        catch (Exception ex) { AppLog.LogError("window", ex); }
    }

    /// <summary>Shows the window again when the launcher was started a second time: a minimized one goes back to what it was.</summary>
    public static void ShowAgain(Window window)
    {
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = _beforeMinimize;
        window.Activate();
    }
}

/// <summary>Windows needs telling where a borderless window may maximize to; the desktop's window manager knows here.</summary>
internal static class WindowWorkArea
{
    public static bool TryHandleGetMinMaxInfo(IntPtr hwnd, int msg, IntPtr lParam, bool useFullMonitor = false) => false;
}
