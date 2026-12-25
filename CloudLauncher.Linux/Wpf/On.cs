// The converted XAML's event handlers: c:On.MouseLeftButtonUp="OnRowClick" on any element. The handler is a method of the page
// (or window, or card) the element is in, found when the event comes: an element in a list row or a menu has no page yet when
// its template is built.
using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Reactive;
using Avalonia.VisualTree;

namespace CloudLauncher.Wpf;

public static class On
{
    private static AttachedProperty<string?> E(string name)
    {
        var property = AvaloniaProperty.RegisterAttached<StyledElement, string?>(name, typeof(On));
        var ev = WpfEvents.ByName[name];
        property.Changed.Subscribe(new AnonymousObserver<AvaloniaPropertyChangedEventArgs<string?>>(e =>
        {
            if (e.NewValue.GetValueOrDefault() is not { Length: > 0 } method) return;
            if (e.Sender is System.Windows.Documents.Hyperlink link)
            {
                link.Click += (sender, args) => { if (Owner(link, method) is { } page) Call(page.Method, page.Page, sender!, args); };
                return;
            }
            var control = (Control)e.Sender;
            WeakReference<object>? owner = null;
            // Leaving events come when the element has already lost its place, so its page is looked up while it has one.
            if (name is "Unloaded" or "LostFocus" or "LostKeyboardFocus" or "Closed")
                control.AttachedToVisualTree += (_, _) => { if (Owner(control, method) is { } o) owner = new WeakReference<object>(o.Page); };
            (name == "SelectionChanged" && control is TextBox ? WpfEvents.TextSelectionChanged : ev).Attach(control, (sender, args) =>
            {
                var target = owner is not null && owner.TryGetTarget(out var known) ? (known, Method(known.GetType(), method)!) : Owner(control, method);
                if (target is not { } t) return;
                owner = new WeakReference<object>(t.Item1);
                Call(t.Item2, t.Item1, sender, args);
            }, false);
        }));
        return property;
    }

    private static readonly ConcurrentDictionary<(Type, string), MethodInfo?> Methods = new();

    private static MethodInfo? Method(Type type, string name) => Methods.GetOrAdd((type, name), k =>
    {
        for (var t = k.Item1; t is not null && t.Assembly == typeof(On).Assembly; t = t.BaseType)
            if (t.GetMethod(k.Item2, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is { } m) return m;
        return null;
    });

    private static (object Page, MethodInfo Method)? Owner(StyledElement from, string method)
    {
        for (StyledElement? at = from; at is not null; at = Above(at))
            if (Method(at.GetType(), method) is { } m) return (at, m);
        return null;
    }

    private static StyledElement? Above(StyledElement at) =>
        at.Parent ?? at.TemplatedParent as StyledElement ?? (at as Visual)?.GetVisualParent() as StyledElement
        ?? (at as Popup)?.PlacementTarget ?? (at as ContextMenu)?.PlacementTarget;

    /// <summary>The named parts of a page a handler finds while the page is still being read: WPF hands them out one by one as they are
    /// read, Avalonia all together at the end.</summary>
    private static void NameParts(StyledElement page)
    {
        for (var type = page.GetType(); type is not null && type.Assembly == typeof(On).Assembly; type = type.BaseType)
        {
            var empty = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(f => typeof(StyledElement).IsAssignableFrom(f.FieldType) && f.GetValue(page) is null).ToDictionary(f => f.Name);
            if (empty.Count == 0) continue;
            foreach (var part in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(page).OfType<StyledElement>())
                if (part.Name is { } name && empty.TryGetValue(name, out var field) && field.FieldType.IsInstanceOfType(part)) field.SetValue(page, part);
        }
    }

    private static void Call(MethodInfo method, object page, object sender, object args)
    {
        if (page is StyledElement { IsInitialized: false } early) NameParts(early);
        try { method.Invoke(method.IsStatic ? null : page, method.GetParameters().Length == 2 ? [sender, args] : []); }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
        }
    }

    public static readonly AttachedProperty<string?> ClickProperty = E("Click");
    public static void SetClick(AvaloniaObject o, string? handler) => o.SetValue(ClickProperty, handler);
    public static readonly AttachedProperty<string?> SelectionChangedProperty = E("SelectionChanged");
    public static void SetSelectionChanged(AvaloniaObject o, string? handler) => o.SetValue(SelectionChangedProperty, handler);
    public static readonly AttachedProperty<string?> TextChangedProperty = E("TextChanged");
    public static void SetTextChanged(AvaloniaObject o, string? handler) => o.SetValue(TextChangedProperty, handler);
    public static readonly AttachedProperty<string?> KeyDownProperty = E("KeyDown");
    public static void SetKeyDown(AvaloniaObject o, string? handler) => o.SetValue(KeyDownProperty, handler);
    public static readonly AttachedProperty<string?> PreviewKeyDownProperty = E("PreviewKeyDown");
    public static void SetPreviewKeyDown(AvaloniaObject o, string? handler) => o.SetValue(PreviewKeyDownProperty, handler);
    public static readonly AttachedProperty<string?> KeyUpProperty = E("KeyUp");
    public static void SetKeyUp(AvaloniaObject o, string? handler) => o.SetValue(KeyUpProperty, handler);
    public static readonly AttachedProperty<string?> PreviewKeyUpProperty = E("PreviewKeyUp");
    public static void SetPreviewKeyUp(AvaloniaObject o, string? handler) => o.SetValue(PreviewKeyUpProperty, handler);
    public static readonly AttachedProperty<string?> MouseLeftButtonDownProperty = E("MouseLeftButtonDown");
    public static void SetMouseLeftButtonDown(AvaloniaObject o, string? handler) => o.SetValue(MouseLeftButtonDownProperty, handler);
    public static readonly AttachedProperty<string?> MouseLeftButtonUpProperty = E("MouseLeftButtonUp");
    public static void SetMouseLeftButtonUp(AvaloniaObject o, string? handler) => o.SetValue(MouseLeftButtonUpProperty, handler);
    public static readonly AttachedProperty<string?> MouseRightButtonDownProperty = E("MouseRightButtonDown");
    public static void SetMouseRightButtonDown(AvaloniaObject o, string? handler) => o.SetValue(MouseRightButtonDownProperty, handler);
    public static readonly AttachedProperty<string?> MouseRightButtonUpProperty = E("MouseRightButtonUp");
    public static void SetMouseRightButtonUp(AvaloniaObject o, string? handler) => o.SetValue(MouseRightButtonUpProperty, handler);
    public static readonly AttachedProperty<string?> MouseDownProperty = E("MouseDown");
    public static void SetMouseDown(AvaloniaObject o, string? handler) => o.SetValue(MouseDownProperty, handler);
    public static readonly AttachedProperty<string?> MouseUpProperty = E("MouseUp");
    public static void SetMouseUp(AvaloniaObject o, string? handler) => o.SetValue(MouseUpProperty, handler);
    public static readonly AttachedProperty<string?> MouseMoveProperty = E("MouseMove");
    public static void SetMouseMove(AvaloniaObject o, string? handler) => o.SetValue(MouseMoveProperty, handler);
    public static readonly AttachedProperty<string?> MouseEnterProperty = E("MouseEnter");
    public static void SetMouseEnter(AvaloniaObject o, string? handler) => o.SetValue(MouseEnterProperty, handler);
    public static readonly AttachedProperty<string?> MouseLeaveProperty = E("MouseLeave");
    public static void SetMouseLeave(AvaloniaObject o, string? handler) => o.SetValue(MouseLeaveProperty, handler);
    public static readonly AttachedProperty<string?> MouseWheelProperty = E("MouseWheel");
    public static void SetMouseWheel(AvaloniaObject o, string? handler) => o.SetValue(MouseWheelProperty, handler);
    public static readonly AttachedProperty<string?> PreviewMouseLeftButtonDownProperty = E("PreviewMouseLeftButtonDown");
    public static void SetPreviewMouseLeftButtonDown(AvaloniaObject o, string? handler) => o.SetValue(PreviewMouseLeftButtonDownProperty, handler);
    public static readonly AttachedProperty<string?> PreviewMouseLeftButtonUpProperty = E("PreviewMouseLeftButtonUp");
    public static void SetPreviewMouseLeftButtonUp(AvaloniaObject o, string? handler) => o.SetValue(PreviewMouseLeftButtonUpProperty, handler);
    public static readonly AttachedProperty<string?> PreviewMouseRightButtonDownProperty = E("PreviewMouseRightButtonDown");
    public static void SetPreviewMouseRightButtonDown(AvaloniaObject o, string? handler) => o.SetValue(PreviewMouseRightButtonDownProperty, handler);
    public static readonly AttachedProperty<string?> PreviewMouseRightButtonUpProperty = E("PreviewMouseRightButtonUp");
    public static void SetPreviewMouseRightButtonUp(AvaloniaObject o, string? handler) => o.SetValue(PreviewMouseRightButtonUpProperty, handler);
    public static readonly AttachedProperty<string?> PreviewMouseDownProperty = E("PreviewMouseDown");
    public static void SetPreviewMouseDown(AvaloniaObject o, string? handler) => o.SetValue(PreviewMouseDownProperty, handler);
    public static readonly AttachedProperty<string?> PreviewMouseUpProperty = E("PreviewMouseUp");
    public static void SetPreviewMouseUp(AvaloniaObject o, string? handler) => o.SetValue(PreviewMouseUpProperty, handler);
    public static readonly AttachedProperty<string?> PreviewMouseMoveProperty = E("PreviewMouseMove");
    public static void SetPreviewMouseMove(AvaloniaObject o, string? handler) => o.SetValue(PreviewMouseMoveProperty, handler);
    public static readonly AttachedProperty<string?> PreviewMouseWheelProperty = E("PreviewMouseWheel");
    public static void SetPreviewMouseWheel(AvaloniaObject o, string? handler) => o.SetValue(PreviewMouseWheelProperty, handler);
    public static readonly AttachedProperty<string?> MouseDoubleClickProperty = E("MouseDoubleClick");
    public static void SetMouseDoubleClick(AvaloniaObject o, string? handler) => o.SetValue(MouseDoubleClickProperty, handler);
    public static readonly AttachedProperty<string?> LostMouseCaptureProperty = E("LostMouseCapture");
    public static void SetLostMouseCapture(AvaloniaObject o, string? handler) => o.SetValue(LostMouseCaptureProperty, handler);
    public static readonly AttachedProperty<string?> CheckedProperty = E("Checked");
    public static void SetChecked(AvaloniaObject o, string? handler) => o.SetValue(CheckedProperty, handler);
    public static readonly AttachedProperty<string?> UncheckedProperty = E("Unchecked");
    public static void SetUnchecked(AvaloniaObject o, string? handler) => o.SetValue(UncheckedProperty, handler);
    public static readonly AttachedProperty<string?> ValueChangedProperty = E("ValueChanged");
    public static void SetValueChanged(AvaloniaObject o, string? handler) => o.SetValue(ValueChangedProperty, handler);
    public static readonly AttachedProperty<string?> DragOverProperty = E("DragOver");
    public static void SetDragOver(AvaloniaObject o, string? handler) => o.SetValue(DragOverProperty, handler);
    public static readonly AttachedProperty<string?> DropProperty = E("Drop");
    public static void SetDrop(AvaloniaObject o, string? handler) => o.SetValue(DropProperty, handler);
    public static readonly AttachedProperty<string?> DragLeaveProperty = E("DragLeave");
    public static void SetDragLeave(AvaloniaObject o, string? handler) => o.SetValue(DragLeaveProperty, handler);
    public static readonly AttachedProperty<string?> DragEnterProperty = E("DragEnter");
    public static void SetDragEnter(AvaloniaObject o, string? handler) => o.SetValue(DragEnterProperty, handler);
    public static readonly AttachedProperty<string?> PreviewDragOverProperty = E("PreviewDragOver");
    public static void SetPreviewDragOver(AvaloniaObject o, string? handler) => o.SetValue(PreviewDragOverProperty, handler);
    public static readonly AttachedProperty<string?> PreviewDropProperty = E("PreviewDrop");
    public static void SetPreviewDrop(AvaloniaObject o, string? handler) => o.SetValue(PreviewDropProperty, handler);
    public static readonly AttachedProperty<string?> OpenedProperty = E("Opened");
    public static void SetOpened(AvaloniaObject o, string? handler) => o.SetValue(OpenedProperty, handler);
    public static readonly AttachedProperty<string?> ClosedProperty = E("Closed");
    public static void SetClosed(AvaloniaObject o, string? handler) => o.SetValue(ClosedProperty, handler);
    public static readonly AttachedProperty<string?> ClosingProperty = E("Closing");
    public static void SetClosing(AvaloniaObject o, string? handler) => o.SetValue(ClosingProperty, handler);
    public static readonly AttachedProperty<string?> LoadedProperty = E("Loaded");
    public static void SetLoaded(AvaloniaObject o, string? handler) => o.SetValue(LoadedProperty, handler);
    public static readonly AttachedProperty<string?> UnloadedProperty = E("Unloaded");
    public static void SetUnloaded(AvaloniaObject o, string? handler) => o.SetValue(UnloadedProperty, handler);
    public static readonly AttachedProperty<string?> SizeChangedProperty = E("SizeChanged");
    public static void SetSizeChanged(AvaloniaObject o, string? handler) => o.SetValue(SizeChangedProperty, handler);
    public static readonly AttachedProperty<string?> LostKeyboardFocusProperty = E("LostKeyboardFocus");
    public static void SetLostKeyboardFocus(AvaloniaObject o, string? handler) => o.SetValue(LostKeyboardFocusProperty, handler);
    public static readonly AttachedProperty<string?> GotKeyboardFocusProperty = E("GotKeyboardFocus");
    public static void SetGotKeyboardFocus(AvaloniaObject o, string? handler) => o.SetValue(GotKeyboardFocusProperty, handler);
    public static readonly AttachedProperty<string?> LostFocusProperty = E("LostFocus");
    public static void SetLostFocus(AvaloniaObject o, string? handler) => o.SetValue(LostFocusProperty, handler);
    public static readonly AttachedProperty<string?> GotFocusProperty = E("GotFocus");
    public static void SetGotFocus(AvaloniaObject o, string? handler) => o.SetValue(GotFocusProperty, handler);
    public static readonly AttachedProperty<string?> PasswordChangedProperty = E("PasswordChanged");
    public static void SetPasswordChanged(AvaloniaObject o, string? handler) => o.SetValue(PasswordChangedProperty, handler);
    public static readonly AttachedProperty<string?> StateChangedProperty = E("StateChanged");
    public static void SetStateChanged(AvaloniaObject o, string? handler) => o.SetValue(StateChangedProperty, handler);
    public static readonly AttachedProperty<string?> LocationChangedProperty = E("LocationChanged");
    public static void SetLocationChanged(AvaloniaObject o, string? handler) => o.SetValue(LocationChangedProperty, handler);
    public static readonly AttachedProperty<string?> ExpandedProperty = E("Expanded");
    public static void SetExpanded(AvaloniaObject o, string? handler) => o.SetValue(ExpandedProperty, handler);
    public static readonly AttachedProperty<string?> CollapsedProperty = E("Collapsed");
    public static void SetCollapsed(AvaloniaObject o, string? handler) => o.SetValue(CollapsedProperty, handler);
    public static readonly AttachedProperty<string?> SelectedItemChangedProperty = E("SelectedItemChanged");
    public static void SetSelectedItemChanged(AvaloniaObject o, string? handler) => o.SetValue(SelectedItemChangedProperty, handler);
    public static readonly AttachedProperty<string?> SubmenuOpenedProperty = E("SubmenuOpened");
    public static void SetSubmenuOpened(AvaloniaObject o, string? handler) => o.SetValue(SubmenuOpenedProperty, handler);
    public static readonly AttachedProperty<string?> SortingProperty = E("Sorting");
    public static void SetSorting(AvaloniaObject o, string? handler) => o.SetValue(SortingProperty, handler);
    public static readonly AttachedProperty<string?> CellEditEndingProperty = E("CellEditEnding");
    public static void SetCellEditEnding(AvaloniaObject o, string? handler) => o.SetValue(CellEditEndingProperty, handler);
    public static readonly AttachedProperty<string?> ScrollChangedProperty = E("ScrollChanged");
    public static void SetScrollChanged(AvaloniaObject o, string? handler) => o.SetValue(ScrollChangedProperty, handler);
    public static readonly AttachedProperty<string?> DropDownOpenedProperty = E("DropDownOpened");
    public static void SetDropDownOpened(AvaloniaObject o, string? handler) => o.SetValue(DropDownOpenedProperty, handler);
    public static readonly AttachedProperty<string?> DropDownClosedProperty = E("DropDownClosed");
    public static void SetDropDownClosed(AvaloniaObject o, string? handler) => o.SetValue(DropDownClosedProperty, handler);
    public static readonly AttachedProperty<string?> ContextMenuOpeningProperty = E("ContextMenuOpening");
    public static void SetContextMenuOpening(AvaloniaObject o, string? handler) => o.SetValue(ContextMenuOpeningProperty, handler);
}
