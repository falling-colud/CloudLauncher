// WPF's shapes (System.Windows.Shapes in dotnet/wpf, MIT licence). Avalonia's measure a stretched shape without its line and pin it to the left
// upper corner of its place. WPF keeps the line inside, and what the shape then really takes up is placed by its alignment.
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Media;
using CloudLauncher.Wpf;

namespace System.Windows.Shapes;

public abstract class Shape : Control
{
    public static readonly StyledProperty<IBrush?> FillProperty = Avalonia.Controls.Shapes.Shape.FillProperty.AddOwner<Shape>();
    public static readonly StyledProperty<Stretch> StretchProperty = Avalonia.Controls.Shapes.Shape.StretchProperty.AddOwner<Shape>();
    public static readonly StyledProperty<IBrush?> StrokeProperty = Avalonia.Controls.Shapes.Shape.StrokeProperty.AddOwner<Shape>();
    public static readonly StyledProperty<AvaloniaList<double>?> StrokeDashArrayProperty = Avalonia.Controls.Shapes.Shape.StrokeDashArrayProperty.AddOwner<Shape>();
    public static readonly StyledProperty<double> StrokeDashOffsetProperty = Avalonia.Controls.Shapes.Shape.StrokeDashOffsetProperty.AddOwner<Shape>();
    public static readonly StyledProperty<double> StrokeThicknessProperty = Avalonia.Controls.Shapes.Shape.StrokeThicknessProperty.AddOwner<Shape>(new(1.0));
    public static readonly StyledProperty<PenLineCap> StrokeLineCapProperty = Avalonia.Controls.Shapes.Shape.StrokeLineCapProperty.AddOwner<Shape>();
    public static readonly StyledProperty<PenLineJoin> StrokeJoinProperty = Avalonia.Controls.Shapes.Shape.StrokeJoinProperty.AddOwner<Shape>();
    public static readonly StyledProperty<double> StrokeMiterLimitProperty = Avalonia.Controls.Shapes.Shape.StrokeMiterLimitProperty.AddOwner<Shape>();

    static Shape()
    {
        AffectsMeasure<Shape>(StretchProperty, StrokeProperty, StrokeThicknessProperty);
        AffectsRender<Shape>(FillProperty, StretchProperty, StrokeProperty, StrokeDashArrayProperty, StrokeDashOffsetProperty, StrokeThicknessProperty, StrokeLineCapProperty,
            StrokeJoinProperty, StrokeMiterLimitProperty);
    }

    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Stretch Stretch { get => GetValue(StretchProperty); set => SetValue(StretchProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public AvaloniaList<double>? StrokeDashArray { get => GetValue(StrokeDashArrayProperty); set => SetValue(StrokeDashArrayProperty, value); }
    public double StrokeDashOffset { get => GetValue(StrokeDashOffsetProperty); set => SetValue(StrokeDashOffsetProperty, value); }
    public double StrokeThickness { get => GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public PenLineCap StrokeLineCap { get => GetValue(StrokeLineCapProperty); set => SetValue(StrokeLineCapProperty, value); }
    public PenLineJoin StrokeJoin { get => GetValue(StrokeJoinProperty); set => SetValue(StrokeJoinProperty, value); }
    public double StrokeMiterLimit { get => GetValue(StrokeMiterLimitProperty); set => SetValue(StrokeMiterLimitProperty, value); }

    private WpfLayout _layout;
    protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
    protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);

    /// <summary>How thick the line round the shape is, 0 without one.</summary>
    protected double Line => Stroke is null || double.IsNaN(StrokeThickness) ? 0 : Math.Abs(StrokeThickness);

    protected Pen? Pen(bool dashes = true) => Line is not 0 and var line
        ? new Pen(Stroke, line, dashes && StrokeDashArray is { Count: > 0 } dash ? new DashStyle(dash, StrokeDashOffset) : null, StrokeLineCap, StrokeJoin, StrokeMiterLimit)
        : null;
}

/// <summary>What a rectangle and an ellipse share: they fill their place, the line inside it.</summary>
public abstract class Filled : Shape
{
    static Filled() => StretchProperty.OverrideDefaultValue<Filled>(Stretch.Fill);

    /// <summary>The middle of the line round the shape.</summary>
    protected Rect Middle { get; private set; }

    protected override Size MeasureOverride(Size room)
    {
        if (Stretch != Stretch.UniformToFill || double.IsInfinity(room.Width) && double.IsInfinity(room.Height)) return new Size(Line, Line);
        var side = double.IsInfinity(room.Width) || double.IsInfinity(room.Height) ? Math.Min(room.Width, room.Height) : Math.Max(room.Width, room.Height);
        return new Size(side, side);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double line = Line, w = Math.Max(0, size.Width - line), h = Math.Max(0, size.Height - line);
        (w, h) = Stretch switch
        {
            Stretch.None => (0, 0),
            Stretch.Uniform => (Math.Min(w, h), Math.Min(w, h)),
            Stretch.UniformToFill => (Math.Max(w, h), Math.Max(w, h)),
            _ => (w, h)
        };
        var middle = new Rect(line / 2, line / 2, w, h);
        if (middle != Middle) { Middle = middle; InvalidateVisual(); }
        return size;
    }
}

public class Rectangle : Filled
{
    public static readonly StyledProperty<double> RadiusXProperty = Avalonia.Controls.Shapes.Rectangle.RadiusXProperty.AddOwner<Rectangle>();
    public static readonly StyledProperty<double> RadiusYProperty = Avalonia.Controls.Shapes.Rectangle.RadiusYProperty.AddOwner<Rectangle>();
    static Rectangle() => AffectsRender<Rectangle>(RadiusXProperty, RadiusYProperty);

    public double RadiusX { get => GetValue(RadiusXProperty); set => SetValue(RadiusXProperty, value); }
    public double RadiusY { get => GetValue(RadiusYProperty); set => SetValue(RadiusYProperty, value); }

    public override void Render(DrawingContext context) =>
        context.DrawRectangle(Fill, Pen(), Middle, Math.Min(Math.Abs(RadiusX), Middle.Width / 2), Math.Min(Math.Abs(RadiusY), Middle.Height / 2));
}

public class Ellipse : Filled
{
    public override void Render(DrawingContext context) => context.DrawEllipse(Fill, Pen(), Middle);
}

public class Path : Shape
{
    public static readonly StyledProperty<Geometry?> DataProperty = Avalonia.Controls.Shapes.Path.DataProperty.AddOwner<Path>();
    static Path()
    {
        AffectsMeasure<Path>(DataProperty);
        AffectsRender<Path>(DataProperty);
    }

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    /// <summary>Where a stretched shape's own places go.</summary>
    private Matrix _fit = Matrix.Identity;

    protected override Size MeasureOverride(Size room)
    {
        if (Data is not { } data) return default;
        if (Stretch != Stretch.None) return Fit(room, data.Bounds).Size;
        var takes = Pen(dashes: false) is { } pen ? data.GetRenderBounds(pen) : data.Bounds;
        return new Size(Math.Max(takes.Right, 0), Math.Max(takes.Bottom, 0));
    }

    protected override Size ArrangeOverride(Size size)
    {
        var (takes, fit) = Data is { } data && Stretch != Stretch.None ? Fit(size, data.Bounds) : (size, Matrix.Identity);
        if (fit != _fit) { _fit = fit; InvalidateVisual(); }
        return takes;
    }

    private (Size Size, Matrix Fit) Fit(Size room, Rect own)
    {
        double line = Line, x = Math.Max(room.Width - line, 0), y = Math.Max(room.Height - line, 0);
        x = own.Width > x * double.Epsilon ? x / own.Width : 1;
        y = own.Height > y * double.Epsilon ? y / own.Height : 1;
        if (Stretch != Stretch.Fill && own is { Width: not 0, Height: not 0 }) x = y = Stretch == Stretch.Uniform ? Math.Min(x, y) : Math.Max(x, y);
        return (new Size(own.Width * x + line, own.Height * y + line), Matrix.CreateTranslation(-own.X, -own.Y) * Matrix.CreateScale(x, y) * Matrix.CreateTranslation(line / 2, line / 2));
    }

    public override void Render(DrawingContext context)
    {
        if (Data is not { } data) return;
        if (_fit.IsIdentity) { context.DrawGeometry(Fill, Pen(), data); return; }
        // The line keeps its thickness, so the shape is made larger, not what it is drawn into.
        var shape = data.Clone();
        shape.Transform = new MatrixTransform(data.Transform is { } own ? own.Value * _fit : _fit);
        context.DrawGeometry(Fill, Pen(), shape);
    }

    // A shape that changes in place is drawn again.
    private Geometry? _heard;

    private void Hear(Geometry? data)
    {
        if (_heard == data) return;
        if (_heard is not null) _heard.Changed -= Again;
        _heard = data;
        if (_heard is not null) _heard.Changed += Again;
    }

    private void Again(object? sender, EventArgs e)
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataProperty && _seen) Hear(Data);
    }

    private bool _seen;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _seen = true;
        Hear(Data);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _seen = false;
        Hear(null);
    }
}
