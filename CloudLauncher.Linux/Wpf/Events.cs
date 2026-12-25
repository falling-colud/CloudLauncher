// WPF's input events over Avalonia's pointer and key events. "element.MouseLeftButtonUp += Handler" compiles through an
// extension property that hands out an EventSlot; the converted XAML's c:On.MouseLeftButtonUp="Handler" uses the same events.
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Reactive;
using CloudLauncher.Wpf;
using Av = Avalonia.Input.InputElement;
using ContextMenu = System.Windows.Controls.ContextMenu;

namespace CloudLauncher.Wpf
{
    /// <summary>One WPF event: how to listen for it on a control, whatever Avalonia calls it.</summary>
    public abstract class WpfEvent(string name)
    {
        public string Name { get; } = name;

        /// <summary>Listens; the returned action stops listening.</summary>
        internal abstract Action Attach(Control owner, Action<object, object> handler, bool handledToo);

        private static readonly ConditionalWeakTable<Control, List<(WpfEvent Event, Delegate Handler, Action Detach)>> Attached = new();

        internal void Add(Control owner, Delegate handler, Action<object, object> call, bool handledToo) =>
            Attached.GetOrCreateValue(owner).Add((this, handler, Attach(owner, call, handledToo)));

        internal void Remove(Control owner, Delegate handler)
        {
            if (!Attached.TryGetValue(owner, out var list)) return;
            var i = list.FindLastIndex(x => x.Event == this && x.Handler == handler);
            if (i < 0) return;
            list[i].Detach();
            list.RemoveAt(i);
        }
    }

    public sealed class WpfEvent<T>(string name, Func<Control, Action<object, object>, bool, Action> attach, Action<T, object, object> call) : WpfEvent(name)
        where T : Delegate
    {
        internal override Action Attach(Control owner, Action<object, object> handler, bool handledToo) => attach(owner, handler, handledToo);
        internal void Add(Control owner, T handler, bool handledToo = false) => Add(owner, handler, (s, e) => call(handler, s, e), handledToo);
    }

    /// <summary>What "element.SomeEvent" is for an event Avalonia lacks: += and -= work on it, nothing else.</summary>
    public readonly struct EventSlot<T>(Control owner, WpfEvent<T> wpfEvent) where T : Delegate
    {
        private readonly Control _owner = owner;
        private readonly WpfEvent<T> _event = wpfEvent;
        public static EventSlot<T> operator +(EventSlot<T> slot, T handler) { slot._event.Add(slot._owner, handler); return slot; }
        public static EventSlot<T> operator -(EventSlot<T> slot, T handler) { slot._event.Remove(slot._owner, handler); return slot; }
    }

    public static class WpfEvents
    {
        private static Action Listen<TArgs>(Control c, RoutedEvent<TArgs> ev, EventHandler<TArgs> h, RoutingStrategies how, bool handledToo) where TArgs : RoutedEventArgs
        {
            c.AddHandler(ev, h, how, handledToo);
            return () => c.RemoveHandler(ev, h);
        }

        /// <summary>Runs a WPF handler with its own arguments and carries Handled back to Avalonia's.</summary>
        private static void Pass(Action<object, object> h, Control c, RoutedEventArgs inner, RoutedEventArgs wrapped)
        {
            wrapped.Source = inner.Source;
            wrapped.Handled = inner.Handled;
            h(c, wrapped);
            if (wrapped.Handled) inner.Handled = true;
        }

        private static MouseButton? Changed(PointerEventArgs e, Control c) => e.GetCurrentPoint(c).Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => MouseButton.Left,
            PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => MouseButton.Right,
            PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => MouseButton.Middle,
            PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton1Released => MouseButton.XButton1,
            PointerUpdateKind.XButton2Pressed or PointerUpdateKind.XButton2Released => MouseButton.XButton2,
            _ => e.Pointer.Type == PointerType.Mouse ? null : MouseButton.Left
        };

        private static WpfEvent<MouseButtonEventHandler> Press(string name, MouseButton? button, RoutingStrategies how) => new(name, (c, h, too) =>
            Listen(c, Av.PointerPressedEvent, (_, e) =>
            {
                if (Changed(e, c) is { } b && (button is null || b == button))
                    Pass(h, c, e, new MouseButtonEventArgs(e, b, e.ClickCount, MouseButtonState.Pressed));
            }, how, too), (h, s, e) => h(s, (MouseButtonEventArgs)e));

        /// <summary>Avalonia sends the release to whatever took the press; WPF to what is under the mouse, so a release
        /// outside the element counts only while the page holds the mouse capture.</summary>
        private static WpfEvent<MouseButtonEventHandler> Release(string name, MouseButton? button, RoutingStrategies how) => new(name, (c, h, too) =>
            Listen(c, Av.PointerReleasedEvent, (_, e) =>
            {
                if (Changed(e, c) is not { } b || button is not null && b != button) return;
                if (Mouse.Captured is null && !new Rect(c.Bounds.Size).Contains(e.GetPosition(c))) return;
                Pass(h, c, e, new MouseButtonEventArgs(e, b, 1, MouseButtonState.Released));
            }, how, too), (h, s, e) => h(s, (MouseButtonEventArgs)e));

        private static WpfEvent<MouseEventHandler> Move<TArgs>(string name, RoutedEvent<TArgs> ev, RoutingStrategies how) where TArgs : PointerEventArgs => new(name, (c, h, too) =>
            Listen(c, ev, (_, e) => Pass(h, c, e, new MouseEventArgs(e)), how, too), (h, s, e) => h(s, (MouseEventArgs)e));

        private static WpfEvent<MouseWheelEventHandler> Wheel(string name, RoutingStrategies how) => new(name, (c, h, too) =>
            Listen(c, Av.PointerWheelChangedEvent, (_, e) => Pass(h, c, e, new MouseWheelEventArgs(e)), how, too), (h, s, e) => h(s, (MouseWheelEventArgs)e));

        private static WpfEvent<System.Windows.Input.KeyEventHandler> KeyOf(string name, RoutedEvent<KeyEventArgs> ev, RoutingStrategies how) => new(name, (c, h, too) =>
            Listen(c, ev, (_, e) => h(c, e), how, too), (h, s, e) => h(s, (KeyEventArgs)e));

        internal static WpfEvent<EventHandler<RoutedEventArgs>> Plain<TArgs>(string name, RoutedEvent<TArgs> ev) where TArgs : RoutedEventArgs => new(name, (c, h, too) =>
            Listen(c, ev, (_, e) => h(c, e), RoutingStrategies.Bubble | RoutingStrategies.Direct, too), (h, s, e) => h(s, (RoutedEventArgs)e));

        private static WpfEvent<DependencyPropertyChangedEventHandler> Property(string name, AvaloniaProperty<bool> property) => new(name, (c, h, _) =>
        {
            var on = property.Changed.Subscribe(new AnonymousObserver<AvaloniaPropertyChangedEventArgs<bool>>(e =>
            {
                if (ReferenceEquals(e.Sender, c)) h(c, new DependencyPropertyChangedEventArgs(property, e.OldValue.GetValueOrDefault(), e.NewValue.GetValueOrDefault()));
            }));
            return on.Dispose;
        }, (h, s, e) => h(s, (DependencyPropertyChangedEventArgs)e));

        private const RoutingStrategies Bubble = RoutingStrategies.Bubble, Tunnel = RoutingStrategies.Tunnel, Direct = RoutingStrategies.Direct;

        public static readonly WpfEvent<MouseButtonEventHandler>
            MouseDown = Press("MouseDown", null, Bubble), PreviewMouseDown = Press("PreviewMouseDown", null, Tunnel),
            MouseLeftButtonDown = Press("MouseLeftButtonDown", MouseButton.Left, Bubble), PreviewMouseLeftButtonDown = Press("PreviewMouseLeftButtonDown", MouseButton.Left, Tunnel),
            MouseRightButtonDown = Press("MouseRightButtonDown", MouseButton.Right, Bubble), PreviewMouseRightButtonDown = Press("PreviewMouseRightButtonDown", MouseButton.Right, Tunnel),
            MouseUp = Release("MouseUp", null, Bubble), PreviewMouseUp = Release("PreviewMouseUp", null, Tunnel),
            MouseLeftButtonUp = Release("MouseLeftButtonUp", MouseButton.Left, Bubble), PreviewMouseLeftButtonUp = Release("PreviewMouseLeftButtonUp", MouseButton.Left, Tunnel),
            MouseRightButtonUp = Release("MouseRightButtonUp", MouseButton.Right, Bubble), PreviewMouseRightButtonUp = Release("PreviewMouseRightButtonUp", MouseButton.Right, Tunnel),
            MouseDoubleClick = new("MouseDoubleClick", (c, h, _) => Listen(c, Av.PointerPressedEvent, (_, e) =>
            {
                if (e.ClickCount == 2 && Changed(e, c) is { } b) Pass(h, c, e, new MouseButtonEventArgs(e, b, 2, MouseButtonState.Pressed));
            }, Bubble, true), (h, s, e) => h(s, (MouseButtonEventArgs)e));

        public static readonly WpfEvent<MouseEventHandler>
            MouseMove = Move("MouseMove", Av.PointerMovedEvent, Bubble), PreviewMouseMove = Move("PreviewMouseMove", Av.PointerMovedEvent, Tunnel),
            MouseEnter = Move("MouseEnter", Av.PointerEnteredEvent, Direct), MouseLeave = Move("MouseLeave", Av.PointerExitedEvent, Direct),
            LostMouseCapture = new("LostMouseCapture", (c, h, too) => Listen(c, Av.PointerCaptureLostEvent, (_, e) =>
            {
                Mouse.CaptureLost(c);
                Pass(h, c, e, new MouseEventArgs(null));
            }, Bubble | Direct, too), (h, s, e) => h(s, (MouseEventArgs)e));

        public static readonly WpfEvent<MouseWheelEventHandler> MouseWheel = Wheel("MouseWheel", Bubble), PreviewMouseWheel = Wheel("PreviewMouseWheel", Tunnel);

        public static readonly WpfEvent<System.Windows.Input.KeyEventHandler>
            KeyDown = KeyOf("KeyDown", Av.KeyDownEvent, Bubble), PreviewKeyDown = KeyOf("PreviewKeyDown", Av.KeyDownEvent, Tunnel),
            KeyUp = KeyOf("KeyUp", Av.KeyUpEvent, Bubble), PreviewKeyUp = KeyOf("PreviewKeyUp", Av.KeyUpEvent, Tunnel);

        public static readonly WpfEvent<KeyboardFocusChangedEventHandler>
            GotKeyboardFocus = new("GotKeyboardFocus", (c, h, too) => Listen(c, Av.GotFocusEvent, (_, e) => h(c, new KeyboardFocusChangedEventArgs(e.Source as IInputElement) { Source = e.Source }), Bubble, too),
                (h, s, e) => h(s, (KeyboardFocusChangedEventArgs)e)),
            // WPF tells the handler where the focus went; Avalonia has moved it by the next dispatcher turn at the latest.
            LostKeyboardFocus = new("LostKeyboardFocus", (c, h, too) => Listen(c, Av.LostFocusEvent, (_, e) =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => h(c, new KeyboardFocusChangedEventArgs(Keyboard.FocusedElement) { Source = e.Source }), Avalonia.Threading.DispatcherPriority.Send), Bubble, too),
                (h, s, e) => h(s, (KeyboardFocusChangedEventArgs)e));

        public static readonly WpfEvent<EventHandler<RoutedEventArgs>>
            Click = new("Click", (c, h, too) => c switch
            {
                MenuItem => Listen(c, MenuItem.ClickEvent, (_, e) => h(c, e), Bubble, too),
                _ => Listen(c, Button.ClickEvent, (_, e) => h(c, e), Bubble, too)
            }, (h, s, e) => h(s, (RoutedEventArgs)e)),
            Checked = Toggled("Checked", true), Unchecked = Toggled("Unchecked", false),
            Loaded = Plain("Loaded", Control.LoadedEvent), Unloaded = Plain("Unloaded", Control.UnloadedEvent),
            GotFocus = Plain("GotFocus", Av.GotFocusEvent), LostFocus = Plain("LostFocus", Av.LostFocusEvent),
            Expanded = Plain("Expanded", Expander.ExpandedEvent), Collapsed = Plain("Collapsed", Expander.CollapsedEvent),
            SubmenuOpened = Plain("SubmenuOpened", MenuItem.SubmenuOpenedEvent);

        private static WpfEvent<EventHandler<RoutedEventArgs>> Toggled(string name, bool on) => new(name, (c, h, too) => c is MenuItem item
            ? Watch(item, MenuItem.IsCheckedProperty, v => { if (v is bool b && b == on) h(c, new RoutedEventArgs { Source = c }); })
            : Listen(c, ToggleButton.IsCheckedChangedEvent, (_, e) => { if (e.Source is ToggleButton { IsChecked: { } now } && now == on) h(c, e); }, Bubble | Direct, too),
            (h, s, e) => h(s, (RoutedEventArgs)e));

        internal static Action Watch(AvaloniaObject o, AvaloniaProperty property, Action<object?> changed)
        {
            void On(object? s, AvaloniaPropertyChangedEventArgs e) { if (e.Property == property) changed(e.NewValue); }
            o.PropertyChanged += On;
            return () => o.PropertyChanged -= On;
        }

        /// <summary>From nothing to an empty text is no change (see <see cref="WpfRules"/>).</summary>
        private static Action WatchText(Control box, Action changed)
        {
            void On(object? s, AvaloniaPropertyChangedEventArgs e) { if (e.Property == TextBox.TextProperty && ((string?)e.OldValue ?? "") != ((string?)e.NewValue ?? "")) changed(); }
            box.PropertyChanged += On;
            return () => box.PropertyChanged -= On;
        }

        public static readonly WpfEvent<DependencyPropertyChangedEventHandler>
            IsKeyboardFocusWithinChanged = Property("IsKeyboardFocusWithinChanged", Av.IsKeyboardFocusWithinProperty),
            IsVisibleChanged = new("IsVisibleChanged", (c, h, _) =>
            {
                var was = c.IsEffectivelyVisible && c.GetVisualRootOrNull() is not null;
                void Check()
                {
                    var now = c.IsEffectivelyVisible && c.GetVisualRootOrNull() is not null;
                    if (now == was) return;
                    was = now;
                    h(c, new DependencyPropertyChangedEventArgs(Visual.IsVisibleProperty, !now, now));
                }
                var own = Visual.IsVisibleProperty.Changed.Subscribe(new AnonymousObserver<AvaloniaPropertyChangedEventArgs<bool>>(e =>
                {
                    // An ancestor going away hides the element too.
                    if (e.Sender == c || e.Sender is Visual v && c.IsUnder(v)) Check();
                }));
                void Attached(object? s, VisualTreeAttachmentEventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(Check, Avalonia.Threading.DispatcherPriority.Send);
                c.AttachedToVisualTree += Attached;
                c.DetachedFromVisualTree += Attached;
                return () => { own.Dispose(); c.AttachedToVisualTree -= Attached; c.DetachedFromVisualTree -= Attached; };
            }, (h, s, e) => h(s, (DependencyPropertyChangedEventArgs)e));

        public static readonly WpfEvent<EventHandler<TextChangedEventArgs>> TextChanged = new("TextChanged", (c, h, _) => c is TextBox
                ? WatchText(c, () => h(c, new TextChangedEventArgs(TextBox.TextChangedEvent, c)))
                : Listen(c, TextBox.TextChangedEvent, (_, e) => h(c, e), Bubble, true), (h, s, e) => h(s, (TextChangedEventArgs)e));

        /// <summary>Tabs choose their first one when they are first laid out, once the page has all its parts; here they do it while it is
        /// still being read.</summary>
        private static Action Tabs(TabControl tabs, Action<object, object> h, bool too)
        {
            var before = !Avalonia.VisualTree.VisualExtensions.GetVisualChildren(tabs).Any();
            void On(object? s, SelectionChangedEventArgs e)
            {
                if (before && e.Source == tabs) { if (e.RemovedItems.Count == 0) return; before = false; }
                h(tabs, e);
            }
            void LaidOut(object? s, TemplateAppliedEventArgs e)
            {
                if (!before) return;
                before = false;
                if (tabs.SelectedItem is { } first) h(tabs, new SelectionChangedEventArgs(SelectingItemsControl.SelectionChangedEvent, Array.Empty<object>(), new[] { first }) { Source = tabs });
            }
            tabs.AddHandler(SelectingItemsControl.SelectionChangedEvent, On, Bubble, too);
            tabs.TemplateApplied += LaidOut;
            return () => { tabs.RemoveHandler(SelectingItemsControl.SelectionChangedEvent, On); tabs.TemplateApplied -= LaidOut; };
        }

        /// <summary>A text box says so when its caret or its selection moves, once for all that changed together, and when it gets another text.</summary>
        private static Action WatchSelection(TextBox box, Action<object, object> h)
        {
            var told = false;
            void On(object? s, AvaloniaPropertyChangedEventArgs e)
            {
                if (told || e.Property != TextBox.CaretIndexProperty && e.Property != TextBox.SelectionStartProperty && e.Property != TextBox.SelectionEndProperty && e.Property != TextBox.TextProperty) return;
                told = true;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { told = false; h(box, new RoutedEventArgs { Source = box }); }, Avalonia.Threading.DispatcherPriority.Loaded);
            }
            box.PropertyChanged += On;
            return () => box.PropertyChanged -= On;
        }

        public static readonly WpfEvent<EventHandler<RoutedEventArgs>> TextSelectionChanged = new("SelectionChanged", (c, h, _) => c is TextBox box ? WatchSelection(box, h) : () => { },
            (h, s, e) => h(s, (RoutedEventArgs)e));

        public static readonly WpfEvent<EventHandler<SelectionChangedEventArgs>> SelectionChanged = new("SelectionChanged", (c, h, too) => c is TabControl tabs ? Tabs(tabs, h, too) : c is DataGrid
                ? Listen(c, DataGrid.SelectionChangedEvent, (_, e) => h(c, e), Bubble, too)
                : Listen(c, SelectingItemsControl.SelectionChangedEvent, (_, e) => h(c, e), Bubble, too), (h, s, e) => h(s, (SelectionChangedEventArgs)e));

        public static readonly WpfEvent<EventHandler<SizeChangedEventArgs>> SizeChanged = new("SizeChanged", (c, h, too) =>
            Listen(c, Control.SizeChangedEvent, (_, e) => h(c, e), Bubble | Direct, too), (h, s, e) => h(s, (SizeChangedEventArgs)e));

        public static readonly WpfEvent<EventHandler<ScrollChangedEventArgs>> ScrollChanged = new("ScrollChanged", (c, h, too) =>
            Listen(c, ScrollViewer.ScrollChangedEvent, (_, e) => h(c, e), Bubble, too), (h, s, e) => h(s, (ScrollChangedEventArgs)e));

        /// <summary>Events that are plain .NET ones on the control: opened, closed, a window's.</summary>
        private static WpfEvent<EventHandler<EventArgs>> Clr(string name, Func<Control, Action<object, object>, Action?> attach) => new(name, (c, h, _) =>
            attach(c, h) ?? throw new NotSupportedException($"{c.GetType().Name} has no {name} event here"), (h, s, e) => h(s, (EventArgs)e));

        private static readonly WpfEvent<EventHandler<EventArgs>>
            Opened = Clr("Opened", (c, h) =>
            {
                switch (c)
                {
                    case ContextMenu m: { EventHandler<RoutedEventArgs> on = (_, e) => h(c, e); m.Opened += on; return () => m.Opened -= on; }
                    case Popup p: { EventHandler on = (_, e) => h(c, e); p.Opened += on; return () => p.Opened -= on; }
                    default: return null;
                }
            }),
            Closed = Clr("Closed", (c, h) =>
            {
                switch (c)
                {
                    case ContextMenu m: { EventHandler<RoutedEventArgs> on = (_, e) => h(c, e); m.Closed += on; return () => m.Closed -= on; }
                    case Popup p: { EventHandler<EventArgs> on = (_, e) => h(c, e); p.Closed += on; return () => p.Closed -= on; }
                    case Avalonia.Controls.Window w: { EventHandler on = (_, e) => h(c, e); w.Closed += on; return () => w.Closed -= on; }
                    default: return null;
                }
            }),
            Closing = Clr("Closing", (c, h) =>
            {
                if (c is not Avalonia.Controls.Window w) return null;
                EventHandler<WindowClosingEventArgs> on = (_, e) => h(c, e);
                w.Closing += on;
                return () => w.Closing -= on;
            }),
            StateChanged = Clr("StateChanged", (c, h) =>
            {
                if (c is not System.Windows.Window w) return null;
                EventHandler on = (_, e) => h(c, e);
                w.StateChanged += on;
                return () => w.StateChanged -= on;
            }),
            LocationChanged = Clr("LocationChanged", (c, h) =>
            {
                if (c is not Avalonia.Controls.Window w) return null;
                EventHandler<PixelPointEventArgs> on = (_, _) => h(c, EventArgs.Empty);
                w.PositionChanged += on;
                return () => w.PositionChanged -= on;
            }),
            PasswordChanged = Clr("PasswordChanged", (c, h) =>
            {
                if (c is not System.Windows.Controls.PasswordBox b) return null;
                EventHandler<RoutedEventArgs> on = (_, e) => h(c, e);
                b.PasswordChanged += on;
                return () => b.PasswordChanged -= on;
            }),
            DropDownOpened = Clr("DropDownOpened", (c, h) =>
            {
                if (c is not ComboBox b) return null;
                EventHandler on = (_, e) => h(c, e);
                b.DropDownOpened += on;
                return () => b.DropDownOpened -= on;
            }),
            DropDownClosed = Clr("DropDownClosed", (c, h) =>
            {
                if (c is not ComboBox b) return null;
                EventHandler on = (_, e) => h(c, e);
                b.DropDownClosed += on;
                return () => b.DropDownClosed -= on;
            }),
            Sorting = Clr("Sorting", (c, h) =>
            {
                if (c is not DataGrid g) return null;
                EventHandler<DataGridColumnEventArgs> on = (_, e) => h(c, e);
                g.Sorting += on;
                return () => g.Sorting -= on;
            }),
            CellEditEnding = Clr("CellEditEnding", (c, h) =>
            {
                if (c is not DataGrid g) return null;
                EventHandler<DataGridCellEditEndingEventArgs> on = (_, e) => h(c, e);
                g.CellEditEnding += on;
                return () => g.CellEditEnding -= on;
            }),
            ContextMenuOpening = Clr("ContextMenuOpening", (c, h) =>
            {
                EventHandler<ContextRequestedEventArgs> on = (_, e) => h(c, e);
                c.ContextRequested += on;
                return () => c.ContextRequested -= on;
            });

        public static readonly WpfEvent<RoutedPropertyChangedEventHandler<double>> ValueChanged = new("ValueChanged", (c, h, too) =>
            Listen(c, RangeBase.ValueChangedEvent, (_, e) => Pass(h, c, e, new RoutedPropertyChangedEventArgs<double>(e.OldValue, e.NewValue)), Bubble | Direct, too),
            (h, s, e) => h(s, (RoutedPropertyChangedEventArgs<double>)e));

        public static readonly WpfEvent<RoutedPropertyChangedEventHandler<object>> SelectedItemChanged = new("SelectedItemChanged", (c, h, too) =>
            Listen(c, SelectingItemsControl.SelectionChangedEvent, (_, e) => Pass(h, c, e, new RoutedPropertyChangedEventArgs<object>(e.RemovedItems.Count > 0 ? e.RemovedItems[0]! : null!, e.AddedItems.Count > 0 ? e.AddedItems[0]! : null!)), Bubble, too),
            (h, s, e) => h(s, (RoutedPropertyChangedEventArgs<object>)e));

        private static WpfEvent<System.Windows.DragEventHandler> Drag(string name, RoutedEvent<Avalonia.Input.DragEventArgs> ev, RoutingStrategies how) => new(name, (c, h, too) =>
            Listen(c, ev, (_, e) =>
            {
                var wrapped = new System.Windows.DragEventArgs(e);
                Pass(h, c, e, wrapped);
                if (wrapped.Handled) e.DragEffects = (Avalonia.Input.DragDropEffects)(int)wrapped.Effects & (Avalonia.Input.DragDropEffects)7;
            }, how, too), (h, s, e) => h(s, (System.Windows.DragEventArgs)e));

        public static readonly WpfEvent<System.Windows.DragEventHandler>
            DragEnter = Drag("DragEnter", Avalonia.Input.DragDrop.DragEnterEvent, Bubble), DragOver = Drag("DragOver", Avalonia.Input.DragDrop.DragOverEvent, Bubble),
            Drop = Drag("Drop", Avalonia.Input.DragDrop.DropEvent, Bubble), PreviewDragOver = Drag("PreviewDragOver", Avalonia.Input.DragDrop.DragOverEvent, Tunnel),
            PreviewDrop = Drag("PreviewDrop", Avalonia.Input.DragDrop.DropEvent, Tunnel),
            DragLeave = new("DragLeave", (c, h, too) => Listen(c, Avalonia.Input.DragDrop.DragLeaveEvent, (_, e) => Pass(h, c, e, new System.Windows.DragEventArgs(e)), Bubble, too),
                (h, s, e) => h(s, (System.Windows.DragEventArgs)e));

        /// <summary>Every event above by its WPF name, for c:On.</summary>
        internal static readonly Dictionary<string, WpfEvent> ByName = typeof(WpfEvents)
            .GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Where(f => typeof(WpfEvent).IsAssignableFrom(f.FieldType)).ToDictionary(f => f.Name, f => (WpfEvent)f.GetValue(null)!);
    }
}

namespace System.Windows
{
    
    public delegate void RoutedPropertyChangedEventHandler<T>(object sender, RoutedPropertyChangedEventArgs<T> e);
    public delegate void DragEventHandler(object sender, DragEventArgs e);

    public class RoutedPropertyChangedEventArgs<T>(T oldValue, T newValue) : RoutedEventArgs
    {
        public T OldValue { get; } = oldValue;
        public T NewValue { get; } = newValue;
    }
}

namespace System.Windows.Input
{
    public enum MouseButtonState { Released, Pressed }

    public delegate void MouseButtonEventHandler(object sender, MouseButtonEventArgs e);
    public delegate void MouseEventHandler(object sender, MouseEventArgs e);
    public delegate void MouseWheelEventHandler(object sender, MouseWheelEventArgs e);
    public delegate void KeyEventHandler(object sender, KeyEventArgs e);
    public delegate void KeyboardFocusChangedEventHandler(object sender, KeyboardFocusChangedEventArgs e);

    public class InputEventArgs : RoutedEventArgs
    {
        public int Timestamp { get; init; } = Environment.TickCount;
    }

    public class MouseEventArgs(PointerEventArgs? pointer) : InputEventArgs
    {
        /// <summary>The Avalonia event behind this one; null when there is none (a lost capture).</summary>
        public PointerEventArgs? Pointer { get; } = pointer;

        public Point GetPosition(IInputElement? relativeTo) => Pointer?.GetPosition(relativeTo as Avalonia.Visual) ?? Mouse.GetPosition(relativeTo);
        private PointerPointProperties? Now => Pointer?.GetCurrentPoint(null).Properties;
        public MouseButtonState LeftButton => Now?.IsLeftButtonPressed == true ? MouseButtonState.Pressed : MouseButtonState.Released;
        public MouseButtonState RightButton => Now?.IsRightButtonPressed == true ? MouseButtonState.Pressed : MouseButtonState.Released;
        public MouseButtonState MiddleButton => Now?.IsMiddleButtonPressed == true ? MouseButtonState.Pressed : MouseButtonState.Released;
    }

    public class MouseButtonEventArgs(PointerEventArgs pointer, MouseButton button, int clicks, MouseButtonState state) : MouseEventArgs(pointer)
    {
        public MouseButton ChangedButton { get; } = button;
        public int ClickCount { get; } = clicks;
        public MouseButtonState ButtonState { get; } = state;
    }

    public class MouseWheelEventArgs(PointerWheelEventArgs pointer) : MouseEventArgs(pointer)
    {
        /// <summary>In WPF's units: 120 for one notch.</summary>
        public int Delta { get; } = (int)Math.Round(pointer.Delta.Y * Mouse.MouseWheelDeltaForOneLine);
    }

    public class KeyboardFocusChangedEventArgs(IInputElement? newFocus) : RoutedEventArgs
    {
        public IInputElement? NewFocus { get; } = newFocus;
    }

    /// <summary>The mouse as the pages ask about it: where it is, who holds it, the cursor over everything.</summary>
    public static class Mouse
    {
        public const int MouseWheelDeltaForOneLine = 120;
        private static IPointer? _pointer;
        private static Point _at;
        private static TopLevel? _in;

        /// <summary>The element the page captured the mouse with. Avalonia's own capture (every press takes one) does not count.</summary>
        public static Control? Captured { get; private set; }

        /// <summary>The press that started what is going on: Avalonia wants it to move a window or start a drag.</summary>
        public static PointerPressedEventArgs? LastPress { get; private set; }
        /// <summary>The element last under the mouse, where a menu without a target opens.</summary>
        public static Control? LastOver { get; private set; }

        internal static void Track(TopLevel top, PointerEventArgs e)
        {
            (_pointer, _in, _at) = (e.Pointer, top, e.GetPosition(top));
            if (e is PointerPressedEventArgs press) LastPress = press;
            LastOver = e.Source as Control ?? LastOver;
        }

        /// <summary>While something is dragged only the elements it could be dropped on hear of the mouse.</summary>
        internal static void Track(TopLevel top, Avalonia.Input.DragEventArgs e) => (_in, _at) = (top, e.GetPosition(top));

        /// <summary>Where the mouse is, in the screen's pixels.</summary>
        internal static PixelPoint? OnScreen => _in is { } top ? Avalonia.VisualExtensions.PointToScreen(top, _at) : null;

        public static Point GetPosition(IInputElement? relativeTo) =>
            _in is null || relativeTo is not Avalonia.Visual v ? _at : Avalonia.VisualExtensions.TranslatePoint(_in, _at, v) ?? _at;

        public static bool Capture(Control? element)
        {
            if (_pointer is null) return false;
            Captured = element;
            _pointer.Capture(element);
            return true;
        }

        internal static void CaptureLost(Control element) { if (Captured == element) Captured = null; }

        private static Cursor? _override;
        /// <summary>The cursor over the whole launcher while something runs.</summary>
        public static Cursor? OverrideCursor
        {
            get => _override;
            set
            {
                _override = value;
                foreach (var window in Avalonia.Application.Current?.OpenWindows() ?? []) window.Cursor = value ?? Cursor.Default;
            }
        }

        public static void SetCursor(Cursor cursor) { if (_in is not null) _in.Cursor = cursor; }

        public static void AddMouseMoveHandler(Control element, MouseEventHandler handler) => WpfEvents.MouseMove.Add(element, handler);
        public static void RemoveMouseMoveHandler(Control element, MouseEventHandler handler) => WpfEvents.MouseMove.Remove(element, handler);
        public static void AddMouseUpHandler(Control element, MouseButtonEventHandler handler) => WpfEvents.MouseUp.Add(element, handler);
        public static void RemoveMouseUpHandler(Control element, MouseButtonEventHandler handler) => WpfEvents.MouseUp.Remove(element, handler);
    }

    public static class Keyboard
    {
        /// <summary>Ctrl, Shift and Alt as they were at the last key or mouse event.</summary>
        public static KeyModifiers Modifiers { get; private set; }

        public static IInputElement? FocusedElement => Avalonia.Application.Current?.OpenWindows().FirstOrDefault(w => w.IsActive)?.FocusManager?.GetFocusedElement()
            ?? Avalonia.Application.Current?.OpenWindows().Select(w => w.FocusManager?.GetFocusedElement()).FirstOrDefault(f => f is not null);

        public static IInputElement? Focus(IInputElement? element) { element?.Focus(); return element; }
        public static void ClearFocus() { foreach (var w in Avalonia.Application.Current?.OpenWindows() ?? []) w.FocusManager?.ClearFocus(); }
        public static bool IsKeyDown(Key key) => Down.Contains(key);

        private static readonly HashSet<Key> Down = [];

        /// <summary>Follows the keyboard and the mouse for every window. Called once, before the first window opens.</summary>
        internal static void Watch()
        {
            const RoutingStrategies how = RoutingStrategies.Tunnel;
            Avalonia.Input.InputElement.KeyDownEvent.AddClassHandler<TopLevel>((_, e) => { Down.Add(e.Key); Modifiers = e.KeyModifiers | Of(e.Key); }, how, true);
            Avalonia.Input.InputElement.KeyUpEvent.AddClassHandler<TopLevel>((_, e) => { Down.Remove(e.Key); Modifiers = e.KeyModifiers & ~Of(e.Key); }, how, true);
            Avalonia.Input.InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((t, e) => { Modifiers = e.KeyModifiers; Mouse.Track(t, e); }, how, true);
            Avalonia.Input.InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>((t, e) => { Modifiers = e.KeyModifiers; Mouse.Track(t, e); }, how, true);
            Avalonia.Input.InputElement.PointerMovedEvent.AddClassHandler<TopLevel>((t, e) => { Modifiers = e.KeyModifiers; Mouse.Track(t, e); }, how, true);
            Avalonia.Input.InputElement.PointerWheelChangedEvent.AddClassHandler<TopLevel>((t, e) => { Modifiers = e.KeyModifiers; Mouse.Track(t, e); }, how, true);
            Avalonia.Input.DragDrop.DragEnterEvent.AddClassHandler<TopLevel>((t, e) => { Modifiers = e.KeyModifiers; Mouse.Track(t, e); }, RoutingStrategies.Bubble, true);
            Avalonia.Input.DragDrop.DragOverEvent.AddClassHandler<TopLevel>((t, e) => { Modifiers = e.KeyModifiers; Mouse.Track(t, e); }, RoutingStrategies.Bubble, true);
        }

        private static KeyModifiers Of(Key key) => key switch
        {
            Key.LeftCtrl or Key.RightCtrl => KeyModifiers.Control,
            Key.LeftShift or Key.RightShift => KeyModifiers.Shift,
            Key.LeftAlt or Key.RightAlt => KeyModifiers.Alt,
            _ => KeyModifiers.None
        };
    }

    public static class Cursors
    {
        private static Cursor Of(StandardCursorType type) => new(type);
        public static readonly Cursor Hand = Of(StandardCursorType.Hand), Arrow = Of(StandardCursorType.Arrow), SizeAll = Of(StandardCursorType.SizeAll),
            Cross = Of(StandardCursorType.Cross), Wait = Of(StandardCursorType.Wait), None = Of(StandardCursorType.None), IBeam = Of(StandardCursorType.Ibeam),
            SizeNWSE = Of(StandardCursorType.BottomRightCorner), SizeWE = Of(StandardCursorType.SizeWestEast), SizeNS = Of(StandardCursorType.SizeNorthSouth),
            AppStarting = Of(StandardCursorType.AppStarting), No = Of(StandardCursorType.No), Help = Of(StandardCursorType.Help);
    }
}
