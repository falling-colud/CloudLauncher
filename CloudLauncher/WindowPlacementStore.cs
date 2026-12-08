using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using CloudLauncher.Services;

namespace CloudLauncher;

/// <summary>
/// Opens the launcher window the way it was when it last closed: the same size and place, and
/// maximized again if it was maximized (also when it was minimized from maximized).
/// </summary>
/// <remarks>
/// <para>Uses GetWindowPlacement and SetWindowPlacement: they keep the normal bounds of a maximized
/// window and work in the coordinates Windows itself uses, so a taskbar on any edge and a second
/// monitor come back right.</para>
/// <para>WPF positions a new window from its own properties before it raises SourceInitialized, and
/// shows it only afterwards, with the show command its WindowState asks for. So the bounds are set
/// there, while the window is still hidden, and maximized goes through WindowState: the window is
/// shown once, already in place.</para>
/// </remarks>
internal static class WindowPlacementStore
{
    private const int SwHide = 0;
    private const int SwShowMinimized = 2;
    private const int SwShowMaximized = 3;
    private const int WpfRestoreToMaximized = 2;
    private const uint MonitorDefaultToNearest = 2;

    /// <summary>Call before the window is shown: a remembered placement replaces the centred start.</summary>
    public static void PrepareRestore(Window window, AppSettings settings)
    {
        if (settings.MainWindowPlacement is { } saved && saved.IsUsable())
            window.WindowStartupLocation = WindowStartupLocation.Manual;
    }

    /// <summary>Call from SourceInitialized, when the window has its handle and is not visible yet.</summary>
    public static void Restore(Window window, AppSettings settings)
    {
        if (settings.MainWindowPlacement is not { } saved || !saved.IsUsable()) return;
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
            if (!GetWindowPlacement(hwnd, ref placement)) return;

            placement.NormalPosition = OnAScreen(new Rect32
            {
                Left = (int)Math.Round(saved.Left),
                Top = (int)Math.Round(saved.Top),
                Right = (int)Math.Round(saved.Left + saved.Width),
                Bottom = (int)Math.Round(saved.Top + saved.Height),
            });
            placement.ShowCmd = SwHide;   // it stays hidden: WPF shows it
            placement.Flags = 0;
            SetWindowPlacement(hwnd, ref placement);
            // A move onto a monitor with another scale can resize the window on the way: set it again.
            SetWindowPlacement(hwnd, ref placement);

            if (saved.Maximized) window.WindowState = WindowState.Maximized;
        }
        catch (Exception ex)
        {
            AppLog.LogError("window", ex);
        }
    }

    /// <summary>Remembers the window's normal bounds and whether it is maximized. Call while it still
    /// has its handle (Closing).</summary>
    public static void Save(Window window, AppSettings settings)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
            if (!GetWindowPlacement(hwnd, ref placement)) return;

            var r = placement.NormalPosition;
            var entry = new WindowPlacementEntry
            {
                Left = r.Left,
                Top = r.Top,
                Width = r.Right - r.Left,
                Height = r.Bottom - r.Top,
                Maximized = placement.ShowCmd == SwShowMaximized
                            || (placement.ShowCmd == SwShowMinimized && (placement.Flags & WpfRestoreToMaximized) != 0),
            };
            if (!entry.IsUsable()) return;

            if (settings.MainWindowPlacement is { } old
                && old.Left == entry.Left && old.Top == entry.Top && old.Width == entry.Width
                && old.Height == entry.Height && old.Maximized == entry.Maximized)
                return;

            settings.MainWindowPlacement = entry;
            settings.Save();
        }
        catch (Exception ex)
        {
            AppLog.LogError("window", ex);
        }
    }

    /// <summary>Keeps remembered bounds on a screen that is there now: a monitor that was unplugged, or
    /// a resolution that went down, would otherwise open the window out of reach.</summary>
    /// <remarks>The placement's bounds are workspace coordinates: screen coordinates moved by the
    /// space a taskbar on the top or left edge of that monitor takes. The window keeps its size when it
    /// fits and is only moved as far as it takes to bring it fully onto the monitor nearest to it.</remarks>
    private static Rect32 OnAScreen(Rect32 r)
    {
        var monitor = MonitorFromRect(ref r, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return r;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return r;

        // The work area in the same coordinates as the placement.
        var dx = info.Work.Left - info.Monitor.Left;
        var dy = info.Work.Top - info.Monitor.Top;
        var work = new Rect32
        {
            Left = info.Work.Left - dx,
            Top = info.Work.Top - dy,
            Right = info.Work.Right - dx,
            Bottom = info.Work.Bottom - dy,
        };

        var width = Math.Min(r.Right - r.Left, work.Right - work.Left);
        var height = Math.Min(r.Bottom - r.Top, work.Bottom - work.Top);
        var left = Math.Clamp(r.Left, work.Left, work.Right - width);
        var top = Math.Clamp(r.Top, work.Top, work.Bottom - height);
        return new Rect32 { Left = left, Top = top, Right = left + width, Bottom = top + height };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Length;
        public int Flags;
        public int ShowCmd;
        public Point32 MinPosition;
        public Point32 MaxPosition;
        public Rect32 NormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect32 Monitor;
        public Rect32 Work;
        public uint Flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WindowPlacement lpwndpl);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPlacement(IntPtr hWnd, ref WindowPlacement lpwndpl);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref Rect32 lprc, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);
}
