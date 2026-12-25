// The containers WPF has and Avalonia builds differently: Window (blocking ShowDialog, DialogResult, Owner), Page, UserControl,
// Frame, Border (one that a control can draw over), ContextMenu, Popup, PasswordBox, ToolTip.
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Wpf;

namespace System.Windows
{
    public enum ResizeMode { NoResize, CanMinimize, CanResize, CanResizeWithGrip }
    public enum WindowStyle { None, SingleBorderWindow, ThreeDBorderWindow, ToolWindow }

    public class Window : Avalonia.Controls.Window
    {
        public static readonly StyledProperty<WindowStyle> WindowStyleProperty =
            AvaloniaProperty.Register<Window, WindowStyle>(nameof(WindowStyle), WindowStyle.SingleBorderWindow);
        public static readonly StyledProperty<ResizeMode> ResizeModeProperty =
            AvaloniaProperty.Register<Window, ResizeMode>(nameof(ResizeMode), ResizeMode.CanResize);
        public static readonly StyledProperty<bool> AllowsTransparencyProperty =
            AvaloniaProperty.Register<Window, bool>(nameof(AllowsTransparency));

        public WindowStyle WindowStyle { get => GetValue(WindowStyleProperty); set => SetValue(WindowStyleProperty, value); }
        public ResizeMode ResizeMode { get => GetValue(ResizeModeProperty); set => SetValue(ResizeModeProperty, value); }
        public bool AllowsTransparency { get => GetValue(AllowsTransparencyProperty); set => SetValue(AllowsTransparencyProperty, value); }

        protected override Type StyleKeyOverride => GetType() == typeof(Window) ? typeof(PlainWindow) : typeof(Window);

        public Window()
        {
            Opened += (_, e) => { SourceInitialized?.Invoke(this, e); ContentRendered?.Invoke(this, e); };
            Activated += (_, _) => WindowList.Touch(this);
        }

        public event EventHandler? SourceInitialized, ContentRendered, StateChanged;

        private Avalonia.Controls.Window? _owner;
        public new Avalonia.Controls.Window? Owner { get => _owner ?? base.Owner as Avalonia.Controls.Window; set => _owner = value; }

        public IEnumerable<Window> WpfOwnedWindows => OwnedWindows.OfType<Window>();

        public bool? DialogResult
        {
            get => _result;
            set
            {
                _result = value;
                if (_modal) Close();
            }
        }
        private bool? _result;
        private bool _modal;

        /// <summary>Shows the window and waits for it, as WPF does: the launcher goes on running underneath.</summary>
        public new bool? ShowDialog()
        {
            var owner = Owner ?? Avalonia.Application.Current?.OpenWindows().LastOrDefault(w => w != this && w.IsVisible);
            var frame = new DispatcherFrame();
            _modal = true;
            _result = null;
            Closed += (_, _) => frame.Continue = false;
            if (owner is { IsVisible: true })
            {
                if (WindowStartupLocation == WindowStartupLocation.Manual && !IsSet(PositionSet)) WindowStartupLocation = WindowStartupLocation.CenterOwner;
                _ = ShowDialog(owner);
            }
            else Show();
            Avalonia.Threading.Dispatcher.UIThread.PushFrame(frame);
            _modal = false;
            return _result ?? false;
        }

        private static readonly AttachedProperty<bool> PositionSet = AvaloniaProperty.RegisterAttached<Window, bool>("PositionSet", typeof(Window));

        public new void Show()
        {
            if (!_modal && Owner is { IsVisible: true } owner && !IsVisible) Show(owner);
            else base.Show();
        }

        public double Left { get => Position.X / DesktopScaling; set { SetValue(PositionSet, true); Position = new PixelPoint((int)(value * DesktopScaling), Position.Y); } }
        public double Top { get => Position.Y / DesktopScaling; set { SetValue(PositionSet, true); Position = new PixelPoint(Position.X, (int)(value * DesktopScaling)); } }

        /// <summary>The size and place the window goes back to from maximized.</summary>
        public Rect RestoreBounds => _restore ?? new Rect(Left, Top, Width, Height);
        private Rect? _restore;

        /// <summary>The window an element is in, or null.</summary>
        public static Window? GetWindow(AvaloniaObject element) => element is Visual v ? TopOf(v) as Window : null;

        private static TopLevel? TopOf(Visual v)
        {
            var top = TopLevel.GetTopLevel(v);
            // A popup is a top level of its own; the window is the one it belongs to.
            while (top is PopupRoot popup) top = popup.ParentTopLevel;
            return top ?? (v as Control)?.FindLogicalWindow();
        }

        public bool DragMove()
        {
            if (Mouse.LastPress is not { } press) return false;
            BeginMoveDrag(press);
            return true;
        }

        /// <summary>A window as large as its content gets whole pixels, rounded up as Windows does it. Avalonia leaves the part of a pixel, and X11 cuts it off.</summary>
        protected override Size MeasureOverride(Size available)
        {
            var size = base.MeasureOverride(available);
            return new Size(SizeToContent.HasFlag(SizeToContent.Width) ? Up(size.Width) : size.Width, SizeToContent.HasFlag(SizeToContent.Height) ? Up(size.Height) : size.Height);

            double Up(double value)
            {
                double scale = RenderScaling, pixels = Math.Ceiling(value * scale - 1e-6), up = pixels / scale;
                // The way back to pixels cuts as well.
                while (up * scale < pixels) up = Math.BitIncrement(up);
                return up;
            }
        }

        protected virtual void OnClosing(CancelEventArgs e) { }
        protected override void OnClosing(WindowClosingEventArgs e)
        {
            OnClosing((CancelEventArgs)e);
            base.OnClosing(e);
        }

        protected virtual void OnPreviewKeyDown(KeyEventArgs e) { }
        protected virtual void OnSourceInitialized(EventArgs e) { }

        protected override void OnOpened(EventArgs e)
        {
            OnSourceInitialized(e);
            base.OnOpened(e);
        }

        static Window()
        {
            KeyDownEvent.AddClassHandler<Window>((w, e) => w.OnPreviewKeyDown(e), RoutingStrategies.Tunnel);
            WindowStyleProperty.Changed.AddClassHandler<Window>((w, _) => w.Decorate());
            ResizeModeProperty.Changed.AddClassHandler<Window>((w, _) => w.Decorate());
            AllowsTransparencyProperty.Changed.AddClassHandler<Window>((w, _) =>
                w.TransparencyLevelHint = w.AllowsTransparency ? [WindowTransparencyLevel.Transparent] : [WindowTransparencyLevel.None]);
            WindowStateProperty.Changed.AddClassHandler<Window>((w, e) =>
            {
                if (e.NewValue is WindowState.Maximized && e.OldValue is WindowState.Normal) w._restore = new Rect(w.Left, w.Top, w.Bounds.Width, w.Bounds.Height);
                w.StateChanged?.Invoke(w, EventArgs.Empty);
            });
        }

        private void Decorate()
        {
            SystemDecorations = WindowStyle == WindowStyle.None || System.Windows.Shell.WindowChrome.GetWindowChrome(this) is not null
                ? SystemDecorations.None : SystemDecorations.Full;
            CanResize = ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
            CanMaximize = CanResize;
            CanMinimize = ResizeMode != ResizeMode.NoResize;
        }

        internal void ChromeChanged() => Decorate();
    }

    /// <summary>Only a name for the theme: a window made with "new Window" and not a class of its own.</summary>
    public sealed class PlainWindow : Window;

    /// <summary>The inside of a window. Where the window is as large as its content, its last pixel is only partly the content's own: the content
    /// keeps the size it asked for, as on Windows, and does not stretch into it.</summary>
    public sealed class WindowRoom : Decorator
    {
        protected override Size ArrangeOverride(Size size)
        {
            var own = size;
            if (Child is { } child && TemplatedParent is Window window)
            {
                var (wish, pixel) = (child.DesiredSize, 1 / window.RenderScaling);
                if (window.SizeToContent.HasFlag(SizeToContent.Width) && size.Width - wish.Width is > 0 and var w && w < pixel) own = own.WithWidth(wish.Width);
                if (window.SizeToContent.HasFlag(SizeToContent.Height) && size.Height - wish.Height is > 0 and var h && h < pixel) own = own.WithHeight(wish.Height);
            }
            base.ArrangeOverride(own);
            return size;
        }
    }

    public static class SystemCommands
    {
        public static void RestoreWindow(Avalonia.Controls.Window window) => window.WindowState = WindowState.Normal;
        public static void MinimizeWindow(Avalonia.Controls.Window window) => window.WindowState = WindowState.Minimized;
        public static void MaximizeWindow(Avalonia.Controls.Window window) => window.WindowState = WindowState.Maximized;
        public static void CloseWindow(Avalonia.Controls.Window window) => window.Close();
    }
}

namespace System.Windows.Shell
{
    /// <summary>A window with a title bar of its own: the top strip drags it (a double click maximizes), its edges resize it.</summary>
    public class WindowChrome : AvaloniaObject
    {
        public static readonly AttachedProperty<WindowChrome?> WindowChromeProperty =
            AvaloniaProperty.RegisterAttached<WindowChrome, System.Windows.Window, WindowChrome?>("WindowChrome");
        public static readonly AttachedProperty<bool> IsHitTestVisibleInChromeProperty =
            AvaloniaProperty.RegisterAttached<WindowChrome, Control, bool>("IsHitTestVisibleInChrome", inherits: true);
        public static readonly AttachedProperty<string?> ResizeGripDirectionProperty =
            AvaloniaProperty.RegisterAttached<WindowChrome, Control, string?>("ResizeGripDirection");

        public static WindowChrome? GetWindowChrome(AvaloniaObject w) => w.GetValue(WindowChromeProperty);
        public static void SetWindowChrome(AvaloniaObject w, WindowChrome? value) => w.SetValue(WindowChromeProperty, value);
        public static bool GetIsHitTestVisibleInChrome(AvaloniaObject c) => c.GetValue(IsHitTestVisibleInChromeProperty);
        public static void SetIsHitTestVisibleInChrome(AvaloniaObject c, bool value) => c.SetValue(IsHitTestVisibleInChromeProperty, value);
        public static string? GetResizeGripDirection(AvaloniaObject c) => c.GetValue(ResizeGripDirectionProperty);
        public static void SetResizeGripDirection(AvaloniaObject c, string? value) => c.SetValue(ResizeGripDirectionProperty, value);

        public double CaptionHeight { get; set; } = 30;
        public Thickness ResizeBorderThickness { get; set; } = new(6);
        public Thickness GlassFrameThickness { get; set; }
        public CornerRadius CornerRadius { get; set; }
        public bool UseAeroCaptionButtons { get; set; }
        public string? NonClientFrameEdges { get; set; }

        static WindowChrome()
        {
            WindowChromeProperty.Changed.AddClassHandler<System.Windows.Window>((w, e) =>
            {
                if (e.NewValue is null) return;
                w.ChromeChanged();
                if (e.OldValue is not null) return;
                w.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
                w.AddHandler(InputElement.PointerPressedEvent, OnPressedCaption, RoutingStrategies.Bubble);
                w.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, true);
            });
        }

        private static WindowEdge? EdgeAt(System.Windows.Window w, Point p)
        {
            if (GetWindowChrome(w) is not { } chrome || !w.CanResize || w.WindowState != WindowState.Normal) return null;
            var b = chrome.ResizeBorderThickness;
            bool left = p.X < b.Left, right = p.X >= w.Bounds.Width - b.Right, top = p.Y < b.Top, bottom = p.Y >= w.Bounds.Height - b.Bottom;
            return (left, right, top, bottom) switch
            {
                (true, _, true, _) => WindowEdge.NorthWest, (_, true, true, _) => WindowEdge.NorthEast,
                (true, _, _, true) => WindowEdge.SouthWest, (_, true, _, true) => WindowEdge.SouthEast,
                (true, _, _, _) => WindowEdge.West, (_, true, _, _) => WindowEdge.East,
                (_, _, true, _) => WindowEdge.North, (_, _, _, true) => WindowEdge.South, _ => null
            };
        }

        private static void OnPressed(object? sender, PointerPressedEventArgs e)
        {
            var w = (System.Windows.Window)sender!;
            if (!e.GetCurrentPoint(w).Properties.IsLeftButtonPressed || EdgeAt(w, e.GetPosition(w)) is not { } edge) return;
            w.BeginResizeDrag(edge, e);
            e.Handled = true;
        }

        private static void OnPressedCaption(object? sender, PointerPressedEventArgs e)
        {
            var w = (System.Windows.Window)sender!;
            if (e.Handled || GetWindowChrome(w) is not { } chrome || !e.GetCurrentPoint(w).Properties.IsLeftButtonPressed) return;
            if (e.GetPosition(w).Y > chrome.CaptionHeight + chrome.ResizeBorderThickness.Top) return;
            if (e.Source is Visual v && v.Up().OfType<Control>().Any(c => c.IsSet(IsHitTestVisibleInChromeProperty) && GetIsHitTestVisibleInChrome(c))) return;
            if (e.ClickCount == 2 && w.CanResize) w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else w.BeginMoveDrag(e);
            e.Handled = true;
        }

        private static void OnMoved(object? sender, PointerEventArgs e)
        {
            var w = (System.Windows.Window)sender!;
            var edge = EdgeAt(w, e.GetPosition(w));
            if (edge == w.GetValue(LastEdge)) return;
            w.SetValue(LastEdge, edge);
            w.Cursor = edge switch
            {
                WindowEdge.West or WindowEdge.East => Cursors.SizeWE,
                WindowEdge.North or WindowEdge.South => Cursors.SizeNS,
                WindowEdge.NorthWest => new Cursor(StandardCursorType.TopLeftCorner), WindowEdge.NorthEast => new Cursor(StandardCursorType.TopRightCorner),
                WindowEdge.SouthWest => new Cursor(StandardCursorType.BottomLeftCorner), WindowEdge.SouthEast => new Cursor(StandardCursorType.BottomRightCorner),
                _ => Cursor.Default
            };
        }

        private static readonly AttachedProperty<WindowEdge?> LastEdge = AvaloniaProperty.RegisterAttached<WindowChrome, System.Windows.Window, WindowEdge?>("LastEdge");
    }
}

namespace System.Windows.Controls
{
    public class UserControl : Avalonia.Controls.UserControl
    {
        protected override Type StyleKeyOverride => typeof(UserControl);
        protected virtual void OnPreviewKeyDown(KeyEventArgs e) { }
        static UserControl() => KeyDownEvent.AddClassHandler<UserControl>((c, e) => c.OnPreviewKeyDown(e), RoutingStrategies.Tunnel);
    }

    public class Page : Avalonia.Controls.UserControl
    {
        public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<Page, string?>(nameof(Title));
        public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
        public bool KeepAlive { get; set; }
        protected override Type StyleKeyOverride => GetType() == typeof(Page) ? typeof(PlainPage) : typeof(Page);
        protected virtual void OnPreviewKeyDown(KeyEventArgs e) { }
        static Page() => KeyDownEvent.AddClassHandler<Page>((c, e) => c.OnPreviewKeyDown(e), RoutingStrategies.Tunnel);
    }

    /// <summary>Only a name for the theme, as with <see cref="PlainWindow"/>.</summary>
    public sealed class PlainPage : Page;

    /// <summary>Shows one page at a time. There is no journal: the launcher keeps its own way back.</summary>
    public class Frame : ContentControl
    {
        public string? NavigationUIVisibility { get; set; }
        public string? JournalOwnership { get; set; }
        protected override Type StyleKeyOverride => typeof(Frame);
        public event EventHandler<Navigation.NavigationEventArgs>? Navigated;
        public bool CanGoBack => false;
        public bool CanGoForward => false;
        public object? RemoveBackEntry() => null;

        public bool Navigate(object? page)
        {
            Content = page;
            Navigated?.Invoke(this, new Navigation.NavigationEventArgs(page));
            return true;
        }
    }

    /// <summary>WPF's border: Avalonia's draws itself where a subclass cannot reach, and the pixel-cornered one must.</summary>
    public class Border : Decorator
    {
        public static readonly StyledProperty<IBrush?> BackgroundProperty = Avalonia.Controls.Border.BackgroundProperty.AddOwner<Border>();
        public static readonly StyledProperty<IBrush?> BorderBrushProperty = Avalonia.Controls.Border.BorderBrushProperty.AddOwner<Border>();
        public static readonly StyledProperty<Thickness> BorderThicknessProperty = Avalonia.Controls.Border.BorderThicknessProperty.AddOwner<Border>();
        public static readonly StyledProperty<CornerRadius> CornerRadiusProperty = Avalonia.Controls.Border.CornerRadiusProperty.AddOwner<Border>();

        static Border()
        {
            AffectsRender<Border>(BackgroundProperty, BorderBrushProperty, BorderThicknessProperty, CornerRadiusProperty);
            AffectsMeasure<Border>(BorderThicknessProperty);
        }

        public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
        public IBrush? BorderBrush { get => GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }
        public Thickness BorderThickness { get => GetValue(BorderThicknessProperty); set => SetValue(BorderThicknessProperty, value); }
        public CornerRadius CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }

        /// <summary>The size it is drawn with: its edges on whole pixels.</summary>
        public Size RenderSize => CloudLauncher.Wpf.Exact.DrawnSize(this);

        protected override Size MeasureOverride(Size availableSize) => LayoutHelper.MeasureChild(Child, availableSize, Padding, BorderThickness);
        protected override Size ArrangeOverride(Size finalSize) => LayoutHelper.ArrangeChild(Child, finalSize, Padding, BorderThickness);

        private WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);

        public override void Render(DrawingContext context)
        {
            var size = RenderSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            Thickness t = BorderThickness;
            var r = CornerRadius;
            var brush = BorderBrush;
            var bordered = brush is not null && t != default;
            if (t.IsUniform && r.IsUniform)
            {
                var half = t.Left / 2;
                var pen = bordered ? new Pen(brush, t.Left) : null;
                // The stroke sits inside the element: its middle line is half a border in.
                context.DrawRectangle(Background, pen, new RoundedRect(new Rect(size).Deflate(half), bordered ? Math.Max(0, r.TopLeft - half) : r.TopLeft));
                return;
            }
            var outer = new RoundedRect(new Rect(size), r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft);
            if (Background is { } fill) context.DrawRectangle(fill, null, outer);
            if (!bordered) return;
            var inside = new Rect(size).Deflate(t);
            static double In(double radius, double by) => Math.Max(0, radius - by);
            var inner = new RoundedRect(inside, new Vector(In(r.TopLeft, t.Left), In(r.TopLeft, t.Top)), new Vector(In(r.TopRight, t.Right), In(r.TopRight, t.Top)),
                new Vector(In(r.BottomRight, t.Right), In(r.BottomRight, t.Bottom)), new Vector(In(r.BottomLeft, t.Left), In(r.BottomLeft, t.Bottom)));
            context.DrawGeometry(brush, null, new CombinedGeometry(GeometryCombineMode.Exclude, Shapes2D.Rounded(outer), Shapes2D.Rounded(inner)));
        }
    }

    public class ContextMenu : Avalonia.Controls.ContextMenu
    {
        protected override Type StyleKeyOverride => typeof(ContextMenu);

        // The menu knows what it was opened on: its entries say what the card under it says.
        static ContextMenu() => ContextRequestedEvent.AddClassHandler<Control>((owner, e) => { if (!e.Handled && owner.ContextMenu is ContextMenu menu) menu.PlacementTarget = owner; });

        public ContextMenu()
        {
            Opening += (_, _) => { if (Placement is PlacementMode.Bottom) SetCurrentValue(PlacementProperty, PlacementMode.BottomEdgeAlignedLeft); };
        }

        /// <summary>Settable, as in WPF: true opens the menu at its target.</summary>
        public new bool IsOpen
        {
            get => base.IsOpen;
            set
            {
                if (value == base.IsOpen) return;
                if (!value) { Close(); return; }
                var target = PlacementTarget ?? Parent as Control ?? Mouse.LastOver;
                if (target is not null) OpenAt(target);
            }
        }

        internal void OpenAt(Control target)
        {
            // Avalonia opens a menu only on the control that owns it.
            var had = target.ContextMenu;
            if (!ReferenceEquals(had, this)) { target.ContextMenu = null; target.ContextMenu = this; Closed += PutBack; }
            Open(target);

            void PutBack(object? s, RoutedEventArgs e)
            {
                Closed -= PutBack;
                if (ReferenceEquals(target.ContextMenu, this)) target.ContextMenu = had;
            }
        }
    }

    public class PasswordBox : TextBox
    {
        protected override Type StyleKeyOverride => typeof(PasswordBox);
        public PasswordBox() { PasswordChar = '●'; TextChanged += (_, e) => PasswordChanged?.Invoke(this, e); }
        public string Password { get => Text ?? ""; set => Text = value; }
        public event EventHandler<RoutedEventArgs>? PasswordChanged;
    }

    public class ToolTip : Avalonia.Controls.ToolTip
    {
        protected override Type StyleKeyOverride => typeof(ToolTip);
    }

    public static class ToolTipService
    {
        public static void SetShowOnDisabled(AvaloniaObject o, bool value) => Avalonia.Controls.ToolTip.SetShowOnDisabled((Control)o, value);
        public static void SetInitialShowDelay(AvaloniaObject o, int value) => Avalonia.Controls.ToolTip.SetShowDelay((Control)o, value);
        public static void SetPlacement(AvaloniaObject o, PlacementMode value) => Avalonia.Controls.ToolTip.SetPlacement((Control)o, value);
        public static void SetIsEnabled(AvaloniaObject o, bool value) => Avalonia.Controls.ToolTip.SetServiceEnabled((Control)o, value);
        public static void SetToolTip(AvaloniaObject o, object? value) => Avalonia.Controls.ToolTip.SetTip((Control)o, value);
        public static object? GetToolTip(AvaloniaObject o) => Avalonia.Controls.ToolTip.GetTip((Control)o);
    }
}

namespace System.Windows.Controls.Primitives
{
    public enum PopupAnimation { None, Fade, Slide, Scroll }

    public class Popup : Avalonia.Controls.Primitives.Popup
    {
        public bool StaysOpen { get => !IsLightDismissEnabled; set => IsLightDismissEnabled = !value; }
        public bool AllowsTransparency { get; set; }
        public PopupAnimation PopupAnimation { get; set; }

        static Popup()
        {
            PlacementProperty.OverrideDefaultValue<Popup>(PlacementMode.BottomEdgeAlignedLeft);
            PlacementProperty.Changed.AddClassHandler<Popup>((p, e) =>
            {
                if (e.NewValue is PlacementMode.Bottom) p.SetCurrentValue(PlacementProperty, PlacementMode.BottomEdgeAlignedLeft);
            });
        }
    }
}

namespace System.Windows.Navigation
{
    public class NavigationEventArgs(object? content) : EventArgs
    {
        public object? Content { get; } = content;
    }
}

namespace CloudLauncher.Wpf
{
    /// <summary>The launcher's windows, the last used one last.</summary>
    public static class WindowList
    {
        private static readonly List<Avalonia.Controls.Window> Order = [];

        internal static void Touch(Avalonia.Controls.Window window)
        {
            Order.Remove(window);
            Order.Add(window);
        }

        public static IReadOnlyList<Avalonia.Controls.Window> OpenWindows(this Avalonia.Application app)
        {
            if (app.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop) return Order.Where(w => w.IsVisible).ToList();
            var open = desktop.Windows;
            Order.RemoveAll(w => !open.Contains(w));
            return open.Where(w => !Order.Contains(w)).Concat(Order).ToList();
        }
    }

    internal static class Shapes2D
    {
        /// <summary>A rounded rectangle as a shape: Avalonia has no geometry with four different corners.</summary>
        public static Geometry Rounded(RoundedRect r)
        {
            var g = new StreamGeometry();
            using var c = g.Open();
            var b = r.Rect;
            c.BeginFigure(new Point(b.X + r.RadiiTopLeft.X, b.Y), true);
            c.LineTo(new Point(b.Right - r.RadiiTopRight.X, b.Y));
            Corner(new Point(b.Right, b.Y + r.RadiiTopRight.Y), r.RadiiTopRight);
            c.LineTo(new Point(b.Right, b.Bottom - r.RadiiBottomRight.Y));
            Corner(new Point(b.Right - r.RadiiBottomRight.X, b.Bottom), r.RadiiBottomRight);
            c.LineTo(new Point(b.X + r.RadiiBottomLeft.X, b.Bottom));
            Corner(new Point(b.X, b.Bottom - r.RadiiBottomLeft.Y), r.RadiiBottomLeft);
            c.LineTo(new Point(b.X, b.Y + r.RadiiTopLeft.Y));
            Corner(new Point(b.X + r.RadiiTopLeft.X, b.Y), r.RadiiTopLeft);
            c.EndFigure(true);
            return g;

            void Corner(Point to, Vector radius)
            {
                if (radius.X > 0 && radius.Y > 0) c.ArcTo(to, new Size(radius.X, radius.Y), 0, false, SweepDirection.Clockwise);
            }
        }
    }
}
