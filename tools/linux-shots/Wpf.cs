// What only the scenarios use of WPF, not the launcher.
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace System.Windows.Threading
{
    /// <summary>The headless platform has put its own in place already; this one does the same.</summary>
    public sealed class DispatcherSynchronizationContext(Dispatcher dispatcher) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => Avalonia.Threading.Dispatcher.UIThread.Post(() => d(state));
        public override void Send(SendOrPostCallback d, object? state) => Avalonia.Threading.Dispatcher.UIThread.Invoke(() => d(state));
        public override SynchronizationContext CreateCopy() => new DispatcherSynchronizationContext(dispatcher);
    }
}

namespace System.Windows.Navigation
{
    public static class NavigationUIVisibility { public const string Hidden = "Hidden"; }
}

namespace Showcase
{
    public enum MenuItemRole { TopLevelItem, TopLevelHeader, SubmenuItem, SubmenuHeader }

    internal static class ForScenarios
    {
        extension(MenuItem m)
        {
            public MenuItemRole Role => m.HasSubMenu ? MenuItemRole.SubmenuHeader : MenuItemRole.SubmenuItem;
            public bool IsSubmenuOpen { get => m.IsSubMenuOpen; set => m.IsSubMenuOpen = value; }
        }
        extension(ImageBrush b)
        {
            public System.Windows.Media.Imaging.BitmapSource? ImageSource =>
                CloudLauncher.Services.BackgroundImageService.Preview(CloudLauncher.App.State.Settings.BackgroundImage) is { } sharp && sharp.Bitmap == b.Source ? sharp
                : b.Source as Avalonia.Media.Imaging.Bitmap;
        }
        extension(System.Windows.Controls.ToolTipService) { public static bool GetShowOnDisabled(Control c) => ToolTip.GetShowOnDisabled(c); }
    }
}
