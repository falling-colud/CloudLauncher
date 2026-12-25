// WPF's dependency properties over Avalonia's: registration with a metadata object, change callbacks, and the
// attached helpers the converted XAML uses (Visibility, data triggers). See tools/linux-port/README.md.
using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Reactive;

namespace System.Windows
{
    public enum Visibility : byte { Visible, Hidden, Collapsed }

    [Flags]
    public enum FrameworkPropertyMetadataOptions
    {
        None = 0, AffectsMeasure = 1, AffectsArrange = 2, AffectsParentMeasure = 4, AffectsParentArrange = 8, AffectsRender = 16,
        Inherits = 32, OverridesInheritanceBehavior = 64, NotDataBindable = 128, BindsTwoWayByDefault = 256, Journal = 1024
    }

    public readonly struct DependencyPropertyChangedEventArgs(AvaloniaProperty property, object? oldValue, object? newValue)
    {
        public AvaloniaProperty Property { get; } = property;
        public object? OldValue { get; } = oldValue;
        public object? NewValue { get; } = newValue;
    }

    public delegate void PropertyChangedCallback(AvaloniaObject d, DependencyPropertyChangedEventArgs e);
    public delegate void DependencyPropertyChangedEventHandler(object sender, DependencyPropertyChangedEventArgs e);

    public class PropertyMetadata
    {
        public PropertyMetadata() { }
        public PropertyMetadata(object? defaultValue) => DefaultValue = defaultValue;
        public PropertyMetadata(PropertyChangedCallback changed) => PropertyChangedCallback = changed;
        public PropertyMetadata(object? defaultValue, PropertyChangedCallback? changed) { DefaultValue = defaultValue; PropertyChangedCallback = changed; }
        public object? DefaultValue { get; set; }
        public PropertyChangedCallback? PropertyChangedCallback { get; set; }
        internal virtual FrameworkPropertyMetadataOptions Options => FrameworkPropertyMetadataOptions.None;
    }

    public class FrameworkPropertyMetadata : PropertyMetadata
    {
        private readonly FrameworkPropertyMetadataOptions _options;
        public FrameworkPropertyMetadata() { }
        public FrameworkPropertyMetadata(object? defaultValue) : base(defaultValue) { }
        public FrameworkPropertyMetadata(PropertyChangedCallback changed) : base(changed) { }
        public FrameworkPropertyMetadata(object? defaultValue, PropertyChangedCallback? changed) : base(defaultValue, changed) { }
        public FrameworkPropertyMetadata(object? defaultValue, FrameworkPropertyMetadataOptions options, PropertyChangedCallback? changed = null)
            : base(defaultValue, changed) => _options = options;
        internal override FrameworkPropertyMetadataOptions Options => _options;
    }

    /// <summary>A read-only property's key; here the property itself, writable by whoever holds the key.</summary>
    public sealed class DependencyPropertyKey(AvaloniaProperty property)
    {
        public AvaloniaProperty DependencyProperty { get; } = property;
    }
}

namespace CloudLauncher.Wpf
{
    using System.Windows;

    /// <summary>DependencyProperty.Register and friends. The converter turns the typeof(T) argument into the type
    /// parameter, because Avalonia's XAML needs the property's type on the field.</summary>
    public static class Dp
    {
        private static readonly System.Reflection.MethodInfo RegisterStyled = typeof(AvaloniaProperty).GetMethods()
            .Single(m => m.Name == nameof(AvaloniaProperty.Register) && m.GetGenericArguments().Length == 2 && m.ReturnType.Name.StartsWith("StyledProperty"));

        public static StyledProperty<T> Register<T>(string name, Type owner, PropertyMetadata? metadata = null)
        {
            var args = RegisterStyled.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
            args[0] = name;
            args[1] = Default<T>(metadata);
            var options = metadata?.Options ?? 0;
            Set(args, "inherits", options.HasFlag(FrameworkPropertyMetadataOptions.Inherits));
            Set(args, "defaultBindingMode", options.HasFlag(FrameworkPropertyMetadataOptions.BindsTwoWayByDefault) ? BindingMode.TwoWay : BindingMode.OneWay);
            var property = (StyledProperty<T>)RegisterStyled.MakeGenericMethod(owner, typeof(T)).Invoke(null, args)!;
            Hook(property, metadata);
            return property;

            static void Set(object?[] args, string name, object value)
            {
                var i = Array.FindIndex(RegisterStyled.GetParameters(), p => p.Name == name);
                if (i >= 0) args[i] = value;
            }
        }

        public static AttachedProperty<T> RegisterAttached<T>(string name, Type owner, PropertyMetadata? metadata = null)
        {
            var options = metadata?.Options ?? 0;
            var property = AvaloniaProperty.RegisterAttached<AvaloniaObject, T>(name, owner, Default<T>(metadata),
                options.HasFlag(FrameworkPropertyMetadataOptions.Inherits),
                options.HasFlag(FrameworkPropertyMetadataOptions.BindsTwoWayByDefault) ? BindingMode.TwoWay : BindingMode.OneWay);
            Hook(property, metadata);
            return property;
        }

        public static DependencyPropertyKey RegisterReadOnly<T>(string name, Type owner, PropertyMetadata? metadata = null) =>
            new(Register<T>(name, owner, metadata));

        public static DependencyPropertyKey RegisterAttachedReadOnly<T>(string name, Type owner, PropertyMetadata? metadata = null) =>
            new(RegisterAttached<T>(name, owner, metadata));

        private static T Default<T>(PropertyMetadata? metadata) => metadata?.DefaultValue is { } v
            ? v is T t ? t : (T)Convert.ChangeType(v, typeof(T), System.Globalization.CultureInfo.InvariantCulture) : default!;

        private static void Hook<T>(AvaloniaProperty<T> property, PropertyMetadata? metadata)
        {
            if (metadata is null) return;
            var render = metadata.Options.HasFlag(FrameworkPropertyMetadataOptions.AffectsRender);
            var measure = metadata.Options.HasFlag(FrameworkPropertyMetadataOptions.AffectsMeasure);
            if (metadata.PropertyChangedCallback is not { } callback)
            {
                if (!render && !measure) return;
                callback = (_, _) => { };
            }
            property.Changed.Subscribe(new AnonymousObserver<AvaloniaPropertyChangedEventArgs<T>>(e =>
            {
                if (measure) (e.Sender as Avalonia.Layout.Layoutable)?.InvalidateMeasure();
                if (render) (e.Sender as Visual)?.InvalidateVisual();
                callback(e.Sender, new DependencyPropertyChangedEventArgs(property, e.OldValue.GetValueOrDefault(), e.NewValue.GetValueOrDefault()));
            }));
        }
    }

    /// <summary>Attached stand-ins for element properties Avalonia does not have.</summary>
    public static class El
    {
        /// <summary>WPF's Visibility. Hidden keeps its place in the layout, so it is drawn at no opacity and takes no clicks.</summary>
        public static readonly AttachedProperty<Visibility> VisibilityProperty =
            AvaloniaProperty.RegisterAttached<StyledElement, Visibility>("Visibility", typeof(El));

        /// <summary>WPF's SnapsToDevicePixels: the element, and what stands in it, is drawn on whole pixels. The rest is drawn where layout put it,
        /// its edges soft; see <see cref="Exact"/>.</summary>
        public static readonly AttachedProperty<bool> SnapsProperty = AvaloniaProperty.RegisterAttached<StyledElement, bool>("Snaps", typeof(El), inherits: true);

        public static readonly AttachedProperty<string?> InputGestureTextProperty =
            AvaloniaProperty.RegisterAttached<Control, string?>("InputGestureText", typeof(El));

        /// <summary>A transform that takes part in layout; see <see cref="LayoutScale"/>.</summary>
        public static readonly AttachedProperty<Avalonia.Media.Transform?> LayoutTransformProperty =
            AvaloniaProperty.RegisterAttached<Control, Avalonia.Media.Transform?>("LayoutTransform", typeof(El));

        /// <summary>WPF's GroupStyle.HeaderTemplate; see <see cref="GroupedTemplate"/>.</summary>
        public static readonly AttachedProperty<Avalonia.Controls.Templates.IDataTemplate?> GroupHeaderProperty =
            AvaloniaProperty.RegisterAttached<ItemsControl, Avalonia.Controls.Templates.IDataTemplate?>("GroupHeader", typeof(El));

        /// <summary>WPF's DisplayMemberPath: a list shows this property of its items, in a text of the layer's.</summary>
        public static readonly AttachedProperty<string?> DisplayMemberProperty =
            AvaloniaProperty.RegisterAttached<ItemsControl, string?>("DisplayMember", typeof(El));

        private static void ShowMember(ItemsControl list, string? path)
        {
            if (string.IsNullOrEmpty(path)) { list.ClearValue(ItemsControl.ItemTemplateProperty); return; }
            list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<object?>((_, _) =>
            {
                var text = new System.Windows.Controls.TextBlock();
                text.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(path));
                return text;
            });
            Avalonia.Controls.Primitives.TextSearch.SetTextBinding(list, new Avalonia.Data.Binding(path));
        }

        private static void Group(ItemsControl list)
        {
            if (list.GetValue(GroupHeaderProperty) is { } header && list.ItemTemplate is not GroupedTemplate) list.ItemTemplate = new GroupedTemplate(header, list.ItemTemplate);
        }

        static El()
        {
            DisplayMemberProperty.Changed.AddClassHandler<ItemsControl>((list, e) => ShowMember(list, e.NewValue as string));
            GroupHeaderProperty.Changed.AddClassHandler<ItemsControl>((list, _) => Group(list));
            ItemsControl.ItemTemplateProperty.Changed.AddClassHandler<ItemsControl>((list, _) => Group(list));
            VisibilityProperty.Changed.Subscribe(new AnonymousObserver<AvaloniaPropertyChangedEventArgs<Visibility>>(e =>
            {
                var now = e.NewValue.GetValueOrDefault();
                if (e.Sender is System.Windows.Controls.DataGridColumn column) { column.Visibility = now; return; }
                var visual = (Visual)e.Sender;
                visual.SetCurrentValue(Visual.IsVisibleProperty, now != Visibility.Collapsed);
                if (now == Visibility.Hidden || e.OldValue.GetValueOrDefault() == Visibility.Hidden)
                {
                    visual.Opacity = now == Visibility.Hidden ? 0 : 1;
                    if (visual is Avalonia.Input.InputElement input) input.IsHitTestVisible = now != Visibility.Hidden;
                }
            }));
            LayoutTransformProperty.Changed.Subscribe(new AnonymousObserver<AvaloniaPropertyChangedEventArgs<Avalonia.Media.Transform?>>(e =>
                LayoutScale.Apply((Control)e.Sender, e.NewValue.GetValueOrDefault())));
        }

        public static bool GetSnaps(AvaloniaObject o) => o.GetValue(SnapsProperty);
        public static void SetSnaps(AvaloniaObject o, bool value) => o.SetValue(SnapsProperty, value);
        public static Avalonia.Controls.Templates.IDataTemplate? GetGroupHeader(AvaloniaObject o) => o.GetValue(GroupHeaderProperty);
        public static void SetGroupHeader(AvaloniaObject o, Avalonia.Controls.Templates.IDataTemplate? value) => o.SetValue(GroupHeaderProperty, value);
        public static string? GetDisplayMember(AvaloniaObject o) => o.GetValue(DisplayMemberProperty);
        public static void SetDisplayMember(AvaloniaObject o, string? value) => o.SetValue(DisplayMemberProperty, value);
        public static Visibility GetVisibility(AvaloniaObject o) => o.GetValue(VisibilityProperty);
        public static void SetVisibility(AvaloniaObject o, Visibility value) => o.SetValue(VisibilityProperty, value);
        public static string? GetInputGestureText(AvaloniaObject o) => o.GetValue(InputGestureTextProperty);
        public static void SetInputGestureText(AvaloniaObject o, string? value) => o.SetValue(InputGestureTextProperty, value);
        public static Avalonia.Media.Transform? GetLayoutTransform(AvaloniaObject o) => o.GetValue(LayoutTransformProperty);
        public static void SetLayoutTransform(AvaloniaObject o, Avalonia.Media.Transform? value) => o.SetValue(LayoutTransformProperty, value);
    }

    /// <summary>WPF's LayoutTransform: the element is put into Avalonia's <see cref="LayoutTransformControl"/>, which takes its
    /// place (and its grid cell or dock side) in the parent.</summary>
    public static class LayoutScale
    {
        public static void Apply(Control element, Avalonia.Media.Transform? transform)
        {
            if (element.Parent is LayoutTransformControl host) { host.LayoutTransform = transform; return; }
            if (transform is null) return;
            if (element.Parent is null)
            {
                void Later(object? s, VisualTreeAttachmentEventArgs e) { element.AttachedToVisualTree -= Later; Avalonia.Threading.Dispatcher.UIThread.Post(() => Apply(element, El.GetLayoutTransform(element))); }
                element.AttachedToVisualTree += Later;
                return;
            }
            var wrap = new LayoutTransformControl { LayoutTransform = transform };
            foreach (var p in new AvaloniaProperty[] { Grid.RowProperty, Grid.ColumnProperty, Grid.RowSpanProperty, Grid.ColumnSpanProperty, DockPanel.DockProperty })
                if (element.IsSet(p)) wrap.SetValue(p, element.GetValue(p));
            switch (element.Parent)
            {
                case Panel panel: { var i = panel.Children.IndexOf(element); panel.Children[i] = wrap; break; }
                case Decorator d: d.Child = wrap; break;
                case ContentControl c: c.Content = wrap; break;
                default: return;
            }
            wrap.Child = element;
        }
    }

    /// <summary>{c:Res Key}: a theme's resource on an element inside a data template. What the template says there beats the element's own
    /// style, whatever state it is in; {DynamicResource Key} would count for less than the style's states, as in a control's template.</summary>
    public sealed class ResExtension(object key) : Avalonia.Markup.Xaml.MarkupExtension
    {
        public override object ProvideValue(IServiceProvider services) => new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(key).ProvideValue(new NotInATemplate(services));

        private sealed class NotInATemplate(IServiceProvider services) : IServiceProvider
        {
            public object? GetService(Type type) => type == typeof(Avalonia.Markup.Xaml.XamlIl.Runtime.IAvaloniaXamlIlControlTemplateProvider) ? null : services.GetService(type);
        }
    }

    /// <summary>Data triggers: a converted style binds B0..B11 to what the trigger watches and puts the wanted value in V0..V11;
    /// the element carries the pseudo-class :d0..:d11 while the two are equal, and the trigger's setters hang on that.</summary>
    public static class Dt
    {
        private sealed class NotSet { public static readonly NotSet Value = new(); }

        private static readonly AttachedProperty<object?>[] Watched = new AttachedProperty<object?>[12];
        private static readonly AttachedProperty<object?>[] Wanted = new AttachedProperty<object?>[12];

        private static AttachedProperty<object?> B(int i) => Watched[i] = Slot("B" + i, i);
        private static AttachedProperty<object?> V(int i) => Wanted[i] = Slot("V" + i, i);

        private static AttachedProperty<object?> Slot(string name, int i)
        {
            var property = AvaloniaProperty.RegisterAttached<StyledElement, object?>(name, typeof(Dt), NotSet.Value);
            property.Changed.Subscribe(new AnonymousObserver<AvaloniaPropertyChangedEventArgs<object?>>(e => Update((StyledElement)e.Sender, i)));
            return property;
        }

        public static readonly AttachedProperty<object?> B0Property = B(0), B1Property = B(1), B2Property = B(2), B3Property = B(3), B4Property = B(4), B5Property = B(5),
            B6Property = B(6), B7Property = B(7), B8Property = B(8), B9Property = B(9), B10Property = B(10), B11Property = B(11);
        public static readonly AttachedProperty<object?> V0Property = V(0), V1Property = V(1), V2Property = V(2), V3Property = V(3), V4Property = V(4), V5Property = V(5),
            V6Property = V(6), V7Property = V(7), V8Property = V(8), V9Property = V(9), V10Property = V(10), V11Property = V(11);

        /// <summary>Slot <paramref name="i"/>'s own property, for a trigger made in code.</summary>
        internal static AvaloniaProperty Slot(char kind, int i) => (kind == 'B' ? Watched : Wanted)[i];

        private static void Update(StyledElement element, int i)
        {
            if (Watched[i] is null || Wanted[i] is null) return;
            object? have = element.GetValue(Watched[i]), want = element.GetValue(Wanted[i]);
            ((IPseudoClasses)element.Classes).Set(":d" + i, have is not NotSet && want is not NotSet && Same(have, want));
        }

        private static readonly ConcurrentDictionary<(Type, string), object?> Parsed = new();

        /// <summary>The trigger's value is text in the XAML: read it as the watched value's type, the way WPF does.</summary>
        private static bool Same(object? have, object? want)
        {
            if (have is null || have == AvaloniaProperty.UnsetValue) return want is null;
            if (want is null) return false;
            if (have.Equals(want)) return true;
            if (want is not string text) return false;
            return have.Equals(Parsed.GetOrAdd((have.GetType(), text), key =>
            {
                try
                {
                    if (key.Item1.IsEnum) return Enum.Parse(key.Item1, key.Item2, ignoreCase: true);
                    return Convert.ChangeType(key.Item2, key.Item1, System.Globalization.CultureInfo.InvariantCulture);
                }
                catch (Exception e) when (e is FormatException or InvalidCastException or ArgumentException or OverflowException) { return null; }
            }));
        }
    }
}
