// The small remainders of WPF the pages mention: window handles, class-wide event handlers, sounds, tooltips about to open,
// and namespaces whose types are all Avalonia's own here.
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using CloudLauncher.Wpf;

namespace System.Windows.Interop
{
    public delegate IntPtr HwndSourceHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled);

    /// <summary>There are no window messages here, so there is never a source to hook.</summary>
    public sealed class HwndSource
    {
        private HwndSource() { }
        public static HwndSource? FromHwnd(IntPtr handle) => null;
        public void AddHook(HwndSourceHook hook) { }
        public void RemoveHook(HwndSourceHook hook) { }
    }

    public sealed class WindowInteropHelper(Avalonia.Controls.Window window)
    {
        public IntPtr Handle => window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
    }
}

namespace System.Windows
{
    public static class LogicalTreeHelper
    {
        public static AvaloniaObject? GetParent(AvaloniaObject? o) => (o as StyledElement)?.Parent;
        public static System.Collections.IEnumerable GetChildren(AvaloniaObject o) => ((Avalonia.LogicalTree.ILogical)o).LogicalChildren;
    }
}

namespace System.Windows.Controls
{
    public enum VirtualizationMode { Standard, Recycling }
}

namespace System.Windows.Input
{
    /// <summary>Windows' own numbers for the keys, by which the launcher tells whether a key can be used as a shortcut.</summary>
    public static class KeyInterop
    {
        public static int VirtualKeyFromKey(Avalonia.Input.Key key) => key switch
        {
            >= Avalonia.Input.Key.A and <= Avalonia.Input.Key.Z => 0x41 + (key - Avalonia.Input.Key.A),
            >= Avalonia.Input.Key.D0 and <= Avalonia.Input.Key.D9 => 0x30 + (key - Avalonia.Input.Key.D0),
            >= Avalonia.Input.Key.NumPad0 and <= Avalonia.Input.Key.NumPad9 => 0x60 + (key - Avalonia.Input.Key.NumPad0),
            >= Avalonia.Input.Key.F1 and <= Avalonia.Input.Key.F24 => 0x70 + (key - Avalonia.Input.Key.F1),
            Avalonia.Input.Key.None => 0,
            _ => 1
        };
    }
}

namespace System.IO
{
    public class FileFormatException(string message) : FormatException(message);
}

namespace Microsoft.Win32
{
    public enum PowerModes { Resume = 1, StatusChange, Suspend }
    public sealed class PowerModeChangedEventArgs(PowerModes mode) : EventArgs { public PowerModes Mode { get; } = mode; }
    public delegate void PowerModeChangedEventHandler(object sender, PowerModeChangedEventArgs e);

    /// <summary>Told of nothing here: what listens works around how Windows numbers pens after sleep.</summary>
    public static class SystemEvents
    {
        public static event PowerModeChangedEventHandler? PowerModeChanged { add { } remove { } }
    }
}

namespace System.Windows.Shapes { internal static class Here; }
namespace System.Windows.Media.Effects { internal static class Here; }
namespace System.Windows.Media.Media3D { public abstract class Visual3D : AvaloniaObject; }
namespace System.Windows.Markup { internal static class Here; }
namespace System.Windows.Automation { internal static class Here; }

namespace System.Windows
{
    public sealed class SessionEndingCancelEventArgs : ComponentModel.CancelEventArgs;
    public delegate void SessionEndingCancelEventHandler(object sender, SessionEndingCancelEventArgs e);

    public static class EventManager
    {
        /// <summary>One handler for every element of a type, in every window.</summary>
        public static void RegisterClassHandler(Type type, RoutedEvent routedEvent, Delegate handler, bool handledEventsToo = false) =>
            routedEvent.AddClassHandler(type, (s, e) => handler.DynamicInvoke(s, e), RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo);
    }
}

namespace System.Windows.Controls
{
    public sealed class ToolTipEventArgs : RoutedEventArgs;
    public delegate void ToolTipEventHandler(object sender, ToolTipEventArgs e);
}

namespace System.Media
{
    /// <summary>Plays a short WAV through whichever of the desktop's own players is installed (PipeWire, PulseAudio, ALSA).
    /// Without one it stays quiet.</summary>
    public sealed class SoundPlayer(Stream wav) : IDisposable
    {
        private static readonly Lazy<string?> Player = new(() => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':')
            .SelectMany(dir => new[] { "pw-play", "paplay", "aplay" }.Select((name, rank) => (Path: Path.Combine(dir, name), rank)))
            .Where(p => File.Exists(p.Path)).OrderBy(p => p.rank).Select(p => p.Path).FirstOrDefault());

        private string? _file;

        public void Load()
        {
            var folder = Path.Combine(Path.GetTempPath(), "cloudlauncher-sounds-" + Environment.ProcessId);
            Directory.CreateDirectory(folder);
            _file = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".wav");
            using (var file = File.Create(_file)) wav.CopyTo(file);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Dispose();
        }

        public void Play()
        {
            if (_file is null || Player.Value is not { } player) return;
            var file = _file;
            Task.Run(() =>
            {
                var start = new ProcessStartInfo(player) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
                if (player.EndsWith("aplay", StringComparison.Ordinal)) start.ArgumentList.Add("-q");
                start.ArgumentList.Add(file);
                using var run = Process.Start(start);
                run?.WaitForExit(2000);
            });
        }

        public void Dispose()
        {
            try { if (_file is not null) { File.Delete(_file); Directory.Delete(Path.GetDirectoryName(_file)!, false); } }
            catch (IOException) { /* the other sound is still in there */ }
            _file = null;
        }
    }
}

namespace CloudLauncher.Wpf
{
    using System.Windows.Controls;

    /// <summary>What the pages ask Windows itself about (tools/linux-port writes these in place of the calls).</summary>
    internal static class Native
    {
        public static bool Cursor(out int x, out int y)
        {
            (x, y) = System.Windows.Input.Mouse.OnScreen is { } at ? (at.X, at.Y) : (0, 0);
            return System.Windows.Input.Mouse.OnScreen is not null;
        }

        /// <summary>Something only Windows can tell.</summary>
        public static bool Unknown<T>(out T? value) { value = default; return false; }
    }

    public static class ToolTipMembers
    {
        /// <summary>Raised before an element's tooltip is shown, so the page can fill it in.</summary>
        internal static readonly WpfEvent<ToolTipEventHandler> Opening = new("ToolTipOpening", (c, h, _) =>
        {
            void On(object? s, CancelRoutedEventArgs e) => h(c, new ToolTipEventArgs { Source = c });
            c.AddHandler(Avalonia.Controls.ToolTip.ToolTipOpeningEvent, On);
            return () => c.RemoveHandler(Avalonia.Controls.ToolTip.ToolTipOpeningEvent, On);
        }, (h, s, e) => h(s, (ToolTipEventArgs)e));

        extension(Control c)
        {
            public EventSlot<ToolTipEventHandler> ToolTipOpening { get => new(c, Opening); set { } }
        }
    }
}
