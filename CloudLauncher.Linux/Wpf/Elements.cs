// The members WPF elements have and Avalonia's do not, as C# extension members, so the launcher's Windows code compiles
// against Avalonia controls unchanged.
using System.Collections;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Generators;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DragDrop = Avalonia.Input.DragDrop;
using VisualExtensions = Avalonia.VisualExtensions;

namespace CloudLauncher.Wpf;

public static class WpfMembers
{
    // ── every object ─────────────────────────────────────────────────────────

    extension(AvaloniaObject o)
    {
        public Dispatcher Dispatcher => Dispatcher.UI;
        public void BeginAnimation(AvaloniaProperty property, AnimationTimeline? animation) => AnimationRunner.Begin(o, property, animation);
        public void Freeze() { }
        public bool CanFreeze => true;
        public bool IsFrozen => false;
    }

    // ── elements ─────────────────────────────────────────────────────────────

    extension(Visual v)
    {
        public double ActualWidth => v.Bounds.Width;
        public double ActualHeight => v.Bounds.Height;
        public Size RenderSize => v.Bounds.Size;

        public Point TranslatePoint(Point point, Visual relativeTo) =>
            VisualExtensions.TransformToVisual(v, relativeTo) is { } m ? point.Transform(m) : point;

        public GeneralTransform TransformToAncestor(Visual ancestor) =>
            new MatrixGeneralTransform(VisualExtensions.TransformToVisual(v, ancestor) ?? throw new InvalidOperationException("The visual is not under that ancestor."));
        public GeneralTransform TransformToDescendant(Visual descendant) => TransformToVisual(v, descendant);

        /// <summary>In the screen's own units, as every place that asks compares two of these or hands one to a window.</summary>
        public Point PointToScreen(Point point) { var p = VisualExtensions.PointToScreen(v, point); return new Point(p.X, p.Y); }
        public Point PointFromScreen(Point point) => VisualExtensions.PointToClient(v, new PixelPoint((int)point.X, (int)point.Y));
        public bool IsAncestorOf(AvaloniaObject? other) => other is Visual o && v.IsVisualAncestorOf(o);
        public bool IsDescendantOf(AvaloniaObject? other) => other is Visual o && o.IsVisualAncestorOf(v);
    }

    public static GeneralTransform TransformToVisual(this Visual from, Visual to) =>
        new MatrixGeneralTransform(VisualExtensions.TransformToVisual(from, to) ?? throw new InvalidOperationException("The two visuals are not in one window."));

    /// <summary>Sets a property only its owner may set.</summary>
    public static void SetValue(this AvaloniaObject o, DependencyPropertyKey key, object? value) => o.SetValue(key.DependencyProperty, value);

    // An empty text is "" in WPF, never null. The converter reads "x.Text" as these.
    extension(TextBlock t) { public string WpfText { get => t.Text ?? ""; set => t.Text = value; } }
    extension(TextBox t) { public string WpfText { get => t.Text ?? ""; set => t.Text = value; } }
    extension(ComboBox b) { public string WpfText { get => b.Text ?? ""; set => b.Text = value; } }

    extension(Avalonia.Application a)
    {
        public object FindResource(object key) => Resources.Find(null, key) ?? throw new KeyNotFoundException($"'{key}' resource not found.");
        public object? TryFindResource(object key) => Resources.Find(null, key);
    }

    extension(StyledElement e)
    {
        public ControlTheme? Style { get => e.Theme; set => e.Theme = value; }
        public static StyledProperty<ControlTheme?> StyleProperty => StyledElement.ThemeProperty;
        /// <summary>Transforms and brushes have no place in a name scope here: the page has a member for each instead.</summary>
        public object? FindName(string name) => e.FindNameScope()?.Find(name)
            ?? e.GetType().GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly)?.GetValue(e);
        public void SetResourceReference(AvaloniaProperty property, object key) => e.Bind(property, new DynamicResourceExtension(key));
        public object? TryFindResource(object key) => Resources.Find(e, key);
        public object FindResource(object key) => Resources.Find(e, key) ?? throw new KeyNotFoundException($"'{key}' resource not found.");
    }

    extension(Control c)
    {
        public Visibility Visibility { get => El.GetVisibility(c); set => El.SetVisibility(c, value); }
        public static AttachedProperty<Visibility> VisibilityProperty => El.VisibilityProperty;
        public object? ToolTip { get => Avalonia.Controls.ToolTip.GetTip(c); set => Avalonia.Controls.ToolTip.SetTip(c, value); }
        public static AttachedProperty<object?> ToolTipProperty => Avalonia.Controls.ToolTip.TipProperty;
        public Transform? LayoutTransform { get => El.GetLayoutTransform(c); set => El.SetLayoutTransform(c, value); }
        public bool SnapsToDevicePixels { get => El.GetSnaps(c); set => El.SetSnaps(c, value); }
        public bool ForceCursor { get => false; set { } }
        public bool AllowDrop { get => DragDrop.GetAllowDrop(c); set => DragDrop.SetAllowDrop(c, value); }
        public object? FocusVisualStyle { get => c.FocusAdorner; set { if (value is null) c.FocusAdorner = null; } }

        /// <summary>The element's menu with WPF's settable IsOpen. The converter reads "x.ContextMenu" as this.</summary>
        public System.Windows.Controls.ContextMenu? WpfMenu
        {
            get => c.ContextMenu as System.Windows.Controls.ContextMenu;
            set => c.ContextMenu = value;
        }

        public bool IsMouseOver => c.IsPointerOver;
        public bool IsKeyboardFocused => c.IsFocused;
        public bool IsMouseCaptured => Mouse.Captured == c;
        public bool CaptureMouse() => Mouse.Capture(c);
        public void ReleaseMouseCapture() { if (Mouse.Captured == c) Mouse.Capture(null); }
        public IInputElement? InputHitTest(Point point) => c.HitAt(point);
        public IList<KeyBinding> InputBindings => c.KeyBindings;
        public void ApplyTemplateNow() => c.ApplyTemplate();
        public FeedbackSlot GiveFeedback { get => new(c); set { } }
        public void BringIntoView() => ControlExtensions.BringIntoView(c);
        public void BringIntoView(Rect area) => ControlExtensions.BringIntoView(c, area);
        /// <summary>Avalonia keeps what an element drew until it changes, so there is nothing to ask for.</summary>
        public BitmapCache? CacheMode { get => null; set { } }
        public void AddVisualChild(Visual child) => VisualCollection.Children(c).Add(child);
        public void RemoveVisualChild(Visual child) => VisualCollection.Children(c).Remove(child);

        public void AddHandler<T>(WpfEvent<T> ev, T handler, bool handledEventsToo = false) where T : Delegate => ev.Add(c, handler, handledEventsToo);
        public void RemoveHandler<T>(WpfEvent<T> ev, T handler) where T : Delegate => ev.Remove(c, handler);
        public void AddHandler(RoutedEvent ev, Delegate handler, bool handledEventsToo) =>
            c.AddHandler(ev, handler, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo);

        public static WpfEvent<MouseButtonEventHandler> MouseLeftButtonDownEvent => WpfEvents.MouseLeftButtonDown;
        public static WpfEvent<MouseButtonEventHandler> MouseLeftButtonUpEvent => WpfEvents.MouseLeftButtonUp;
        public static WpfEvent<MouseButtonEventHandler> MouseRightButtonUpEvent => WpfEvents.MouseRightButtonUp;
        public static WpfEvent<MouseButtonEventHandler> MouseDownEvent => WpfEvents.MouseDown;
        public static WpfEvent<MouseButtonEventHandler> MouseUpEvent => WpfEvents.MouseUp;
        public static WpfEvent<MouseButtonEventHandler> PreviewMouseDownEvent => WpfEvents.PreviewMouseDown;
        public static WpfEvent<MouseButtonEventHandler> PreviewMouseUpEvent => WpfEvents.PreviewMouseUp;
        public static WpfEvent<MouseButtonEventHandler> PreviewMouseLeftButtonDownEvent => WpfEvents.PreviewMouseLeftButtonDown;
        public static WpfEvent<MouseButtonEventHandler> PreviewMouseLeftButtonUpEvent => WpfEvents.PreviewMouseLeftButtonUp;
        public static WpfEvent<MouseWheelEventHandler> MouseWheelEvent => WpfEvents.MouseWheel;
        public static WpfEvent<MouseWheelEventHandler> PreviewMouseWheelEvent => WpfEvents.PreviewMouseWheel;
        public static WpfEvent<MouseEventHandler> MouseMoveEvent => WpfEvents.MouseMove;
        public static WpfEvent<MouseEventHandler> PreviewMouseMoveEvent => WpfEvents.PreviewMouseMove;
        public static WpfEvent<System.Windows.Input.KeyEventHandler> PreviewKeyDownEvent => WpfEvents.PreviewKeyDown;

        public EventSlot<MouseButtonEventHandler> MouseDown { get => new(c, WpfEvents.MouseDown); set { } }
        public EventSlot<MouseButtonEventHandler> MouseUp { get => new(c, WpfEvents.MouseUp); set { } }
        public EventSlot<MouseButtonEventHandler> PreviewMouseDown { get => new(c, WpfEvents.PreviewMouseDown); set { } }
        public EventSlot<MouseButtonEventHandler> PreviewMouseUp { get => new(c, WpfEvents.PreviewMouseUp); set { } }
        public EventSlot<MouseButtonEventHandler> MouseLeftButtonDown { get => new(c, WpfEvents.MouseLeftButtonDown); set { } }
        public EventSlot<MouseButtonEventHandler> MouseLeftButtonUp { get => new(c, WpfEvents.MouseLeftButtonUp); set { } }
        public EventSlot<MouseButtonEventHandler> MouseRightButtonDown { get => new(c, WpfEvents.MouseRightButtonDown); set { } }
        public EventSlot<MouseButtonEventHandler> MouseRightButtonUp { get => new(c, WpfEvents.MouseRightButtonUp); set { } }
        public EventSlot<MouseButtonEventHandler> PreviewMouseLeftButtonDown { get => new(c, WpfEvents.PreviewMouseLeftButtonDown); set { } }
        public EventSlot<MouseButtonEventHandler> PreviewMouseLeftButtonUp { get => new(c, WpfEvents.PreviewMouseLeftButtonUp); set { } }
        public EventSlot<MouseButtonEventHandler> PreviewMouseRightButtonDown { get => new(c, WpfEvents.PreviewMouseRightButtonDown); set { } }
        public EventSlot<MouseButtonEventHandler> PreviewMouseRightButtonUp { get => new(c, WpfEvents.PreviewMouseRightButtonUp); set { } }
        public EventSlot<MouseButtonEventHandler> MouseDoubleClick { get => new(c, WpfEvents.MouseDoubleClick); set { } }
        public EventSlot<MouseEventHandler> MouseMove { get => new(c, WpfEvents.MouseMove); set { } }
        public EventSlot<MouseEventHandler> PreviewMouseMove { get => new(c, WpfEvents.PreviewMouseMove); set { } }
        public EventSlot<MouseEventHandler> MouseEnter { get => new(c, WpfEvents.MouseEnter); set { } }
        public EventSlot<MouseEventHandler> MouseLeave { get => new(c, WpfEvents.MouseLeave); set { } }
        public EventSlot<MouseEventHandler> LostMouseCapture { get => new(c, WpfEvents.LostMouseCapture); set { } }
        public EventSlot<MouseWheelEventHandler> MouseWheel { get => new(c, WpfEvents.MouseWheel); set { } }
        public EventSlot<MouseWheelEventHandler> PreviewMouseWheel { get => new(c, WpfEvents.PreviewMouseWheel); set { } }
        public EventSlot<System.Windows.Input.KeyEventHandler> PreviewKeyDown { get => new(c, WpfEvents.PreviewKeyDown); set { } }
        public EventSlot<System.Windows.Input.KeyEventHandler> PreviewKeyUp { get => new(c, WpfEvents.PreviewKeyUp); set { } }
        public EventSlot<KeyboardFocusChangedEventHandler> GotKeyboardFocus { get => new(c, WpfEvents.GotKeyboardFocus); set { } }
        public EventSlot<KeyboardFocusChangedEventHandler> LostKeyboardFocus { get => new(c, WpfEvents.LostKeyboardFocus); set { } }
        public EventSlot<DependencyPropertyChangedEventHandler> IsVisibleChanged { get => new(c, WpfEvents.IsVisibleChanged); set { } }
        public EventSlot<DependencyPropertyChangedEventHandler> IsKeyboardFocusWithinChanged { get => new(c, WpfEvents.IsKeyboardFocusWithinChanged); set { } }
        public EventSlot<System.Windows.DragEventHandler> DragEnter { get => new(c, WpfEvents.DragEnter); set { } }
        public EventSlot<System.Windows.DragEventHandler> DragOver { get => new(c, WpfEvents.DragOver); set { } }
        public EventSlot<System.Windows.DragEventHandler> DragLeave { get => new(c, WpfEvents.DragLeave); set { } }
        public EventSlot<System.Windows.DragEventHandler> Drop { get => new(c, WpfEvents.Drop); set { } }
        public EventSlot<System.Windows.DragEventHandler> PreviewDragOver { get => new(c, WpfEvents.PreviewDragOver); set { } }
        public EventSlot<System.Windows.DragEventHandler> PreviewDrop { get => new(c, WpfEvents.PreviewDrop); set { } }
    }

    // ── controls ─────────────────────────────────────────────────────────────

    extension(ToggleButton b)
    {
        public EventSlot<EventHandler<RoutedEventArgs>> Checked { get => new(b, WpfEvents.Checked); set { } }
        public EventSlot<EventHandler<RoutedEventArgs>> Unchecked { get => new(b, WpfEvents.Unchecked); set { } }
    }

    extension(MenuItem m)
    {
        public string InputGestureText { get => El.GetInputGestureText(m) ?? ""; set => El.SetInputGestureText(m, value); }
        public bool IsCheckable { get => m.ToggleType != MenuItemToggleType.None; set => m.ToggleType = value ? MenuItemToggleType.CheckBox : MenuItemToggleType.None; }
        public EventSlot<EventHandler<RoutedEventArgs>> Checked { get => new(m, WpfEvents.Checked); set { } }
        public EventSlot<EventHandler<RoutedEventArgs>> Unchecked { get => new(m, WpfEvents.Unchecked); set { } }
    }

    extension(Panel p)
    {
        public static void SetZIndex(Control element, int value) => element.ZIndex = value;
        public static int GetZIndex(Control element) => element.ZIndex;
    }

    extension(ItemsControl i)
    {
        public ControlTheme? ItemContainerStyle
        {
            get => i.ItemContainerTheme;
            set
            {
                // A style that names no other one stands on the system's.
                if (value is { BasedOn: null } own && own.TargetType == typeof(ListBoxItem)) own.BasedOn = Avalonia.Application.Current?.FindResource("System.ListBoxItem") as ControlTheme;
                i.ItemContainerTheme = value;
            }
        }
        public string DisplayMemberPath { get => i.GetValue(El.DisplayMemberProperty) ?? ""; set => i.SetValue(El.DisplayMemberProperty, value); }
        public bool HasItems => i.ItemCount > 0;

        /// <summary>The row an element inside this list belongs to.</summary>
        public Control? ContainerFromElement(AvaloniaObject? element)
        {
            for (var v = element as Visual; v is not null && v != i; v = v.GetVisualParent())
                if (v is Control c && i.IndexFromContainer(c) >= 0) return c;
            return null;
        }

        public static ItemsControl? GetItemsOwner(AvaloniaObject panel) => (panel as Panel)?.Up().OfType<ItemsControl>().FirstOrDefault();
        public static ItemsControl? ItemsControlFromItemContainer(AvaloniaObject container) => ItemsControl.ItemsControlFromItemContainer((Control)container);
    }

    extension(ScrollViewer s)
    {
        public double VerticalOffset => s.Offset.Y;
        public double HorizontalOffset => s.Offset.X;
        public double ViewportHeight => s.Viewport.Height;
        public double ViewportWidth => s.Viewport.Width;
        public double ExtentHeight => s.Extent.Height;
        public double ExtentWidth => s.Extent.Width;
        public double ScrollableHeight => Math.Max(0, s.Extent.Height - s.Viewport.Height);
        public double ScrollableWidth => Math.Max(0, s.Extent.Width - s.Viewport.Width);
        public void ScrollToVerticalOffset(double y) => s.Offset = s.Offset.WithY(Math.Clamp(y, 0, Math.Max(0, s.Extent.Height - s.Viewport.Height)));
        public void ScrollToHorizontalOffset(double x) => s.Offset = s.Offset.WithX(Math.Clamp(x, 0, Math.Max(0, s.Extent.Width - s.Viewport.Width)));
        public void ScrollToTop() => s.Offset = s.Offset.WithY(0);
        public void ScrollToBottom() => s.ScrollToEnd();
    }

    extension(ScrollChangedEventArgs e)
    {
        private ScrollViewer? Viewer => e.Source as ScrollViewer;
        public double VerticalChange => e.OffsetDelta.Y;
        public double HorizontalChange => e.OffsetDelta.X;
        public double ExtentHeightChange => e.ExtentDelta.Y;
        public double ExtentWidthChange => e.ExtentDelta.X;
        public double ViewportHeightChange => e.ViewportDelta.Y;
        public double ViewportWidthChange => e.ViewportDelta.X;
        public double VerticalOffset => e.Viewer?.Offset.Y ?? 0;
        public double ExtentHeight => e.Viewer?.Extent.Height ?? 0;
        public double ViewportHeight => e.Viewer?.Viewport.Height ?? 0;
    }

    extension(TextBox t)
    {
        public int SelectionLength
        {
            get => Math.Abs(t.SelectionEnd - t.SelectionStart);
            set { var start = Math.Min(t.SelectionStart, t.SelectionEnd); t.SelectionStart = start; t.SelectionEnd = start + value; }
        }
        public void Select(int start, int length) { t.CaretIndex = start + length; t.SelectionStart = start; t.SelectionEnd = start + length; }
        public void AppendText(string text) => t.Text += text;
        public void ScrollToEnd() => t.Viewer()?.ScrollToEnd();
        public void ScrollToHome() => t.Viewer()?.ScrollToHome();
        public ScrollBarVisibility VerticalScrollBarVisibility { get => ScrollViewer.GetVerticalScrollBarVisibility(t); set => ScrollViewer.SetVerticalScrollBarVisibility(t, value); }
        public ScrollBarVisibility HorizontalScrollBarVisibility { get => ScrollViewer.GetHorizontalScrollBarVisibility(t); set => ScrollViewer.SetHorizontalScrollBarVisibility(t, value); }
        public double VerticalOffset => t.Viewer()?.Offset.Y ?? 0;
        public void ScrollToVerticalOffset(double y) { if (t.Viewer() is { } v) v.Offset = v.Offset.WithY(y); }

        public int LineCount => t.Lines()?.Count ?? 1;
        public int GetLineIndexFromCharacterIndex(int index) => t.Layout()?.GetLineIndexFromCharacterIndex(index, false) ?? 0;
        public int GetCharacterIndexFromLineIndex(int line) => t.Lines() is { } l && line >= 0 && line < l.Count ? l[line].FirstTextSourceIndex : -1;
        public string GetLineText(int line)
        {
            if (t.Lines() is not { } l || line < 0 || line >= l.Count) return "";
            var text = t.Text ?? "";
            var start = Math.Min(l[line].FirstTextSourceIndex, text.Length);
            return text.Substring(start, Math.Min(l[line].Length, text.Length - start));
        }
        public int GetFirstVisibleLineIndex()
        {
            if (t.Lines() is not { } l || t.Viewer() is not { } v) return 0;
            var y = 0.0;
            for (var i = 0; i < l.Count; i++) { y += l[i].Height; if (y > v.Offset.Y + 0.5) return i; }
            return Math.Max(0, l.Count - 1);
        }
        public Rect GetRectFromCharacterIndex(int index)
        {
            if (t.Presenter() is not { } p || p.TextLayout is not { } layout) return default;
            var r = layout.HitTestTextPosition(Math.Clamp(index, 0, (t.Text ?? "").Length));
            return VisualExtensions.TransformToVisual(p, t) is { } m ? r.TransformToAABB(m) : r;
        }
        public int GetCharacterIndexFromPoint(Point point, bool snapToText)
        {
            if (t.Presenter() is not { } p || p.TextLayout is not { } layout) return -1;
            var at = VisualExtensions.TransformToVisual(t, p) is { } m ? point.Transform(m) : point;
            var hit = layout.HitTestPoint(at);
            return !snapToText && !hit.IsInside ? -1 : hit.TextPosition;
        }

        /// <summary>Raised as the text changes, like WPF's. Avalonia's own TextChanged comes a dispatcher turn later, after
        /// any "I am filling this in myself" flag has been cleared again.</summary>
        public EventSlot<EventHandler<TextChangedEventArgs>> TextChangedNow { get => new(t, WpfEvents.TextChanged); set { } }
        public static WpfEvent<EventHandler<TextChangedEventArgs>> TextChangedNowEvent => WpfEvents.TextChanged;
    }

    extension(TabControl t)
    {
        public EventSlot<EventHandler<SelectionChangedEventArgs>> TabChanged { get => new(t, WpfEvents.SelectionChanged); set { } }
    }

    private static TextPresenter? Presenter(this TextBox t) => t.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
    internal static ScrollViewer? Viewer(this TextBox t) => t.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
    private static TextLayout? Layout(this TextBox t) => t.Presenter()?.TextLayout;
    private static IReadOnlyList<TextLine>? Lines(this TextBox t) => t.Layout()?.TextLines;

    extension(TextBlock t)
    {
        public LineStackingStrategy LineStackingStrategy { get => LineStackingStrategy.MaxHeight; set { } }
    }

    extension(KeyEventArgs e)
    {
        /// <summary>The key pressed together with Alt; Avalonia hands it out as the key itself.</summary>
        public Key SystemKey => e.Key;
        public int Timestamp => Environment.TickCount;
    }

    extension(RoutedEventArgs e)
    {
        /// <summary>The element the event started on (Avalonia's Source; WPF's own Source is the same for the launcher's uses).</summary>
        public object? OriginalSource => e.Source;
    }

    extension(Avalonia.Controls.PlacementMode p)
    {
        public static Avalonia.Controls.PlacementMode Mouse => Avalonia.Controls.PlacementMode.Pointer;
        public static Avalonia.Controls.PlacementMode MousePoint => Avalonia.Controls.PlacementMode.Pointer;
        public static Avalonia.Controls.PlacementMode RelativePoint => Avalonia.Controls.PlacementMode.AnchorAndGravity;
    }

    // ── geometry and colour ──────────────────────────────────────────────────

    extension(IImage i)
    {
        public double Width => i.Size.Width;
        public double Height => i.Size.Height;
        public void Freeze() { }
    }

    extension(IBrush b)
    {
        public void Freeze() { }
        public bool CanFreeze => true;
        public bool IsFrozen => b is not AvaloniaObject;
        public Brush Clone() => Make.Copy(b);
        public Brush CloneCurrentValue() => Make.Copy(b);
    }

    extension(Brush b)
    {
        public void Freeze() { }
        public bool CanFreeze => true;
        public bool IsFrozen => false;
    }

    extension(TileBrush b)
    {
        /// <summary>Only ever used with absolute units, which is what these set.</summary>
        public Rect Viewport { get => b.DestinationRect.Rect; set => b.DestinationRect = new RelativeRect(value, RelativeUnit.Absolute); }
        public BrushMappingMode ViewportUnits { get => BrushMappingMode.Absolute; set { } }
        public Rect Viewbox { get => b.SourceRect.Rect; set => b.SourceRect = new RelativeRect(value, RelativeUnit.Absolute); }
        public BrushMappingMode ViewboxUnits { get => BrushMappingMode.Absolute; set { } }
    }

    extension(Pen p)
    {
        /// <summary>A dash ends the way the line does here.</summary>
        public PenLineCap DashCap { get => p.LineCap; set => p.LineCap = value; }
        public Pen Clone() => new(p.Brush, p.Thickness, p.DashStyle, p.LineCap, p.LineJoin, p.MiterLimit);
    }

    extension(FillRule)
    {
        public static FillRule Nonzero => FillRule.NonZero;
    }

    extension(SelectionMode)
    {
        /// <summary>Several rows, with Ctrl and Shift.</summary>
        public static SelectionMode Extended => SelectionMode.Multiple;
    }

    extension(VirtualizingStackPanel)
    {
        public static void SetIsVirtualizing(AvaloniaObject list, bool value) { }
        public static void SetVirtualizationMode(AvaloniaObject list, System.Windows.Controls.VirtualizationMode mode) { }
    }

    extension(Transform t)
    {
        public static Transform Identity => new MatrixTransform(Matrix.Identity);
    }

    extension(FontFamily f)
    {
        public string Source => f.Name;
    }

    extension(DrawingContext dc)
    {
        public void PushClip(Geometry clip) => Pushed(dc).Push(dc.PushGeometryClip(clip));
        public void PushOpacityLevel(double opacity) => Pushed(dc).Push(dc.PushOpacity(opacity));
        public void PushTransform(Transform transform) => Pushed(dc).Push(dc.PushTransform(transform.Value));
        /// <summary>From here on the element is drawn on whole pixels, though it stands and is cut off where layout put it.</summary>
        public void PushGuidelineSet(Visual drawn, GuidelineSet set) => Pushed(dc).Push(dc.PushTransform(Matrix.CreateTranslation(CloudLauncher.Wpf.Exact.Shift(drawn))));
        public void Pop() { if (Pushed(dc).TryPop(out var state)) state?.Dispose(); }
        public void DrawRoundedRectangle(IBrush? brush, IPen? pen, Rect rect, double rx, double ry) => dc.DrawRectangle(brush, pen, rect, rx, ry);
    }

    private static readonly ConditionalWeakTable<DrawingContext, Stack<DrawingContext.PushedState?>> PushStates = new();
    private static Stack<DrawingContext.PushedState?> Pushed(DrawingContext dc) => PushStates.GetOrCreateValue(dc);

    // ── small helpers the layer itself uses ──────────────────────────────────

    /// <summary>The element and everything above it.</summary>
    public static IEnumerable<Visual> Up(this Visual v)
    {
        for (var at = v; at is not null; at = at.GetVisualParent()) yield return at;
    }

    internal static bool IsUnder(this Visual v, Visual ancestor) => ancestor.IsVisualAncestorOf(v);
    internal static TopLevel? GetVisualRootOrNull(this Visual v) => TopLevel.GetTopLevel(v);
    internal static IInputElement? HitAt(this InputElement e, Point point) => InputExtensions.InputHitTest(e, point);
    internal static TopLevel? FindLogicalWindow(this Control c) => c.GetLogicalAncestors().OfType<TopLevel>().FirstOrDefault();
}

public static class ItemsControlStatics
{
    extension(ItemsControl)
    {
        public static Control? ContainerFromElement(ItemsControl? list, AvaloniaObject element)
        {
            list ??= (element as Visual)?.Up().OfType<ItemsControl>().FirstOrDefault();
            return list is null ? null : WpfMembers.ContainerFromElement(list, element);
        }
    }
}

/// <summary>Resource lookup the way WPF does it: up from the element, then the application's, also for one not on screen yet.</summary>
public static class Resources
{
    public static object? Find(StyledElement? element, object key)
    {
        var theme = Avalonia.Application.Current?.ActualThemeVariant;
        if (element is not null && ResourceNodeExtensions.TryFindResource(element, key, theme, out var found)) return found;
        return Avalonia.Application.Current is { } app && ResourceNodeExtensions.TryFindResource(app, key, theme, out found) ? found : null;
    }
}
