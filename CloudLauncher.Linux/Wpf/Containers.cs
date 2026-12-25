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

        /// <summary>The size it is drawn with; its edges are on whole pixels when it asks for that.</summary>
        public Size RenderSize => CloudLauncher.Wpf.Exact.DrawnSize(this);

        protected override Size MeasureOverride(Size availableSize) => LayoutHelper.MeasureChild(Child, availableSize, Padding, BorderThickness);
        protected override Size ArrangeOverride(Size finalSize) => LayoutHelper.ArrangeChild(Child, finalSize, Padding, BorderThickness);

        private WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);

        public override void Render(DrawingContext context)
        {
            var size = RenderSize;
            var (w, h) = (size.Width, size.Height);
            if (w <= 0 || h <= 0) return;
            var t = BorderThickness;
            var r = CornerRadius;
            var (line, fill) = (BorderBrush, Background);
            var ground = new Rect(t.Left, t.Top, Math.Max(0, w - t.Left - t.Right), Math.Max(0, h - t.Top - t.Bottom));
            var room = ground.Width > 0 && ground.Height > 0;

            // First the edge, then the ground inside it, as WPF does: where the two share a pixel, the order shows.
            if (!r.IsUniform || line is not null && (line is not ISolidColorBrush plain || !t.IsUniform && (plain.Color.A < 255 || r.TopLeft > 0)))
            {
                if (line is not null) context.DrawGeometry(line, null, CloudLauncher.Wpf.Shapes2D.Ring(new Rect(size), room ? ground : null, r, t));
                if (room && fill is not null) context.DrawGeometry(fill, null, CloudLauncher.Wpf.Shapes2D.Ground(ground, r, t));
                return;
            }
            if (line is not null && t != default)
            {
                if (t.IsUniform)
                    context.DrawRectangle(null, new Pen(line, t.Left), CloudLauncher.Wpf.Shapes2D.Round(new Rect(size).Deflate(t.Left / 2), r.TopLeft));
                else
                {
                    if (t.Left > 0) context.DrawLine(new Pen(line, t.Left), new Point(t.Left / 2, 0), new Point(t.Left / 2, h));
                    if (t.Right > 0) context.DrawLine(new Pen(line, t.Right), new Point(w - t.Right / 2, 0), new Point(w - t.Right / 2, h));
                    if (t.Top > 0) context.DrawLine(new Pen(line, t.Top), new Point(0, t.Top / 2), new Point(w, t.Top / 2));
                    if (t.Bottom > 0) context.DrawLine(new Pen(line, t.Bottom), new Point(0, h - t.Bottom / 2), new Point(w, h - t.Bottom / 2));
                }
            }
            if (room && fill is not null) context.DrawRectangle(fill, null, CloudLauncher.Wpf.Shapes2D.Round(ground, Math.Max(0, r.TopLeft - t.Left / 2)));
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
        /// <summary>A rectangle with round corners as WPF draws it: a corner is no larger than half the rectangle, each way for itself.</summary>
        public static RoundedRect Round(Rect rect, double radius)
        {
            var corner = new Vector(Math.Min(radius, rect.Width / 2), Math.Min(radius, rect.Height / 2));
            return new RoundedRect(rect, corner, corner, corner, corner);
        }

        /// <summary>A border's edge as one shape. WPF's corner radius is that of the edge's middle: its outer side is rounder, its inner one less.</summary>
        public static Geometry Ring(Rect outer, Rect? inner, CornerRadius r, Thickness t)
        {
            static double Out(double radius, double by) => radius == 0 ? 0 : radius + by / 2;
            var ring = new StreamGeometry();
            using var c = ring.Open();
            c.SetFillRule(FillRule.EvenOdd);
            Outline(c, outer, new Vector(Out(r.TopLeft, t.Left), Out(r.TopLeft, t.Top)), new Vector(Out(r.TopRight, t.Right), Out(r.TopRight, t.Top)),
                new Vector(Out(r.BottomRight, t.Right), Out(r.BottomRight, t.Bottom)), new Vector(Out(r.BottomLeft, t.Left), Out(r.BottomLeft, t.Bottom)));
            if (inner is { } ground) Inside(c, ground, r, t);
            return ring;
        }

        /// <summary>What a border's edge leaves for its ground.</summary>
        public static Geometry Ground(Rect inner, CornerRadius r, Thickness t)
        {
            var ground = new StreamGeometry();
            using var c = ground.Open();
            Inside(c, inner, r, t);
            return ground;
        }

        private static void Inside(StreamGeometryContext c, Rect inner, CornerRadius r, Thickness t)
        {
            static double In(double radius, double by) => Math.Max(0, radius - by / 2);
            Outline(c, inner, new Vector(In(r.TopLeft, t.Left), In(r.TopLeft, t.Top)), new Vector(In(r.TopRight, t.Right), In(r.TopRight, t.Top)),
                new Vector(In(r.BottomRight, t.Right), In(r.BottomRight, t.Bottom)), new Vector(In(r.BottomLeft, t.Left), In(r.BottomLeft, t.Bottom)));
        }

        /// <summary>Two corners that do not fit on one side share it by their size.</summary>
        private static void Outline(StreamGeometryContext c, Rect b, Vector tl, Vector tr, Vector br, Vector bl)
        {
            static (double, double) Share(double a, double z, double room) => a + z <= room ? (a, room - z) : (a / (a + z) * room, a / (a + z) * room);
            var (top0, top1) = Share(tl.X, tr.X, b.Width);
            var (right0, right1) = Share(tr.Y, br.Y, b.Height);
            var (bottom0, bottom1) = Share(bl.X, br.X, b.Width);
            var (left0, left1) = Share(tl.Y, bl.Y, b.Height);
            c.BeginFigure(new Point(b.X + top0, b.Y), true);
            c.LineTo(new Point(b.X + top1, b.Y));
            Corner(new Point(b.Right, b.Y + right0), b.Width - top1, right0);
            c.LineTo(new Point(b.Right, b.Y + right1));
            Corner(new Point(b.X + bottom1, b.Bottom), b.Width - bottom1, b.Height - right1);
            c.LineTo(new Point(b.X + bottom0, b.Bottom));
            Corner(new Point(b.X, b.Y + left1), bottom0, b.Height - left1);
            c.LineTo(new Point(b.X, b.Y + left0));
            Corner(new Point(b.X + top0, b.Y), top0, left0);
            c.EndFigure(true);

            void Corner(Point to, double x, double y)
            {
                if (x > 0 && y > 0) c.ArcTo(to, new Size(x, y), 0, false, SweepDirection.Clockwise);
            }
        }
    }
}
