// Styles, triggers and templates built in code, and WPF's constructors that Avalonia's classes lack (the converter writes
// "new KeyBinding(a, b, c)" as Make.KeyBinding(a, b, c)).
using System.Windows.Media.Imaging;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Media;
using Avalonia.Styling;

namespace CloudLauncher.Wpf
{
    public static class Make
    {
        public static RelativePoint Relative(Point p) => new(p, RelativeUnit.Relative);
        public static Rect Corners(Point a, Point b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

        public static IImageBrushSource? Source(IImage? picture) => picture is BitmapSource own ? own.Bitmap : picture as IImageBrushSource;

        public static KeyBinding KeyBinding(System.Windows.Input.ICommand command, Key key, KeyModifiers modifiers) =>
            new() { Command = command, Gesture = new KeyGesture(key, modifiers) };

        public static LinearGradientBrush LinearGradientBrush(Color start, Color end, Point from, Point to) => new()
        {
            StartPoint = Relative(from), EndPoint = Relative(to), GradientStops = { new GradientStop(start, 0), new GradientStop(end, 1) }
        };

        public static GeometryDrawing GeometryDrawing(IBrush? brush, IPen? pen, Geometry geometry) => new() { Brush = brush, Pen = pen, Geometry = geometry };
        public static EllipseGeometry EllipseGeometry(Point center, double radiusX, double radiusY) => new(new Rect(center.X - radiusX, center.Y - radiusY, radiusX * 2, radiusY * 2));
        public static RectangleGeometry RectangleGeometry(Rect rect, double radiusX, double radiusY) => new(rect, radiusX, radiusY);
        public static LineSegment LineSegment(Point to, bool isStroked) => new() { Point = to, IsStroked = isStroked };
        public static BezierSegment BezierSegment(Point point1, Point point2, Point point3, bool isStroked) => new() { Point1 = point1, Point2 = point2, Point3 = point3, IsStroked = isStroked };
        public static QuadraticBezierSegment QuadraticBezierSegment(Point point1, Point point2, bool isStroked) => new() { Point1 = point1, Point2 = point2, IsStroked = isStroked };
        public static ControlTheme Style(Type targetType, ControlTheme basedOn) => new(targetType) { BasedOn = basedOn };

        /// <summary>A brush of its own with the same look, free to change.</summary>
        internal static Brush Copy(IBrush brush) => brush switch
        {
            ISolidColorBrush b => new SolidColorBrush(b.Color, b.Opacity),
            ILinearGradientBrush b => new LinearGradientBrush { StartPoint = b.StartPoint, EndPoint = b.EndPoint, SpreadMethod = b.SpreadMethod, Opacity = b.Opacity, GradientStops = Stops(b) },
            IImageBrush b => new ImageBrush
            {
                Source = b.Source, AlignmentX = b.AlignmentX, AlignmentY = b.AlignmentY, DestinationRect = b.DestinationRect, SourceRect = b.SourceRect,
                Stretch = b.Stretch, TileMode = b.TileMode, Opacity = b.Opacity
            },
            _ => throw new NotSupportedException($"No copy of a {brush.GetType().Name}")
        };

        private static GradientStops Stops(IGradientBrush brush)
        {
            var stops = new GradientStops();
            foreach (var s in brush.GradientStops) stops.Add(new GradientStop(s.Color, s.Offset));
            return stops;
        }
    }

    public static class StyleMembers
    {
        extension(ControlTheme theme)
        {
            public System.Windows.TriggerCollection Triggers => new(theme);
        }

        extension(DataTemplate template)
        {
            public System.Windows.FrameworkElementFactory VisualTree { set => template.Content = new Built(value); }
        }

        private sealed class Built(System.Windows.FrameworkElementFactory factory) : IDeferredContent
        {
            public object Build(IServiceProvider? services) => new TemplateResult<Control>(factory.Make(), new NameScope());
        }

        extension(IControlTemplate template)
        {
            /// <summary>The part of that name in the control the template was applied to.</summary>
            public object? FindName(string name, TemplatedControl control) => control.GetTemplateChildren().FirstOrDefault(c => c.Name == name);
        }

        extension(TemplatedControl)
        {
            public static StyledProperty<Avalonia.Layout.HorizontalAlignment> HorizontalContentAlignmentProperty => ContentControl.HorizontalContentAlignmentProperty;
            public static StyledProperty<Avalonia.Layout.VerticalAlignment> VerticalContentAlignmentProperty => ContentControl.VerticalContentAlignmentProperty;
        }

        extension(Avalonia.Data.Binding)
        {
            public static object DoNothing => BindingOperations.DoNothing;
        }

        extension(StyledElement e)
        {
            public void SetBinding(AvaloniaProperty property, BindingBase binding) => e.Bind(property, binding);
        }
    }
}

namespace System.Windows
{
    public abstract class TriggerBase { public List<Setter> Setters { get; } = []; }

    public sealed class Trigger : TriggerBase
    {
        public AvaloniaProperty? Property { get; set; }
        public object? Value { get; set; }
    }

    public sealed class DataTrigger : TriggerBase
    {
        public BindingBase? Binding { get; set; }
        public object? Value { get; set; }
    }

    /// <summary>A style's triggers, each turned into a nested style when it is added.</summary>
    public readonly struct TriggerCollection(ControlTheme theme)
    {
        public void Add(TriggerBase trigger)
        {
            Avalonia.Styling.Style style;
            if (trigger is DataTrigger data)
            {
                var slot = theme.Setters.OfType<Setter>().Count(s => s.Property is { Name: ['B', ..] } p && p.OwnerType == typeof(CloudLauncher.Wpf.Dt));
                theme.Setters.Add(new Setter(CloudLauncher.Wpf.Dt.Slot('B', slot), data.Binding));
                theme.Setters.Add(new Setter(CloudLauncher.Wpf.Dt.Slot('V', slot), data.Value));
                style = new Avalonia.Styling.Style(x => x.Nesting().Class(":d" + slot));
            }
            else
            {
                var plain = (Trigger)trigger;
                style = new Avalonia.Styling.Style(x => x.Nesting().PropertyEquals(plain.Property!, plain.Value));
            }
            foreach (var setter in trigger.Setters) style.Setters.Add(setter);
            theme.Children.Add(style);
        }
    }

    /// <summary>An element described step by step, for a template made in code.</summary>
    public sealed class FrameworkElementFactory(Type type)
    {
        private readonly List<Action<Control>> _steps = [];
        public void SetValue(AvaloniaProperty property, object? value) => _steps.Add(c => c.SetValue(property, value));
        public void SetBinding(AvaloniaProperty property, BindingBase binding) => _steps.Add(c => c.Bind(property, binding));
        public void SetResourceReference(AvaloniaProperty property, object key) => _steps.Add(c => c.Bind(property, new DynamicResourceExtension(key)));
        public void AppendChild(FrameworkElementFactory child) => _steps.Add(c =>
        {
            if (c is Panel panel) panel.Children.Add(child.Make());
            else if (c is Decorator decorator) decorator.Child = child.Make();
            else ((ContentControl)c).Content = child.Make();
        });

        internal Control Make()
        {
            var made = (Control)Activator.CreateInstance(type)!;
            foreach (var step in _steps) step(made);
            return made;
        }
    }
}
