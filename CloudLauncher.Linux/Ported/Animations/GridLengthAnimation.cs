// Ported from CloudLauncher/Animations/GridLengthAnimation.cs by tools/linux-port. Do not edit: change that file and run the tool.
#pragma warning disable
#nullable enable annotations
using CloudLauncher.Wpf;
using DependencyProperty = Avalonia.AvaloniaProperty;
using GridLength = Avalonia.Controls.GridLength;
using GridUnitType = Avalonia.Controls.GridUnitType;
using System.Windows;
using System.Windows.Media.Animation;

namespace CloudLauncher.Animations;

/// <summary>
/// Animates a <see cref="GridLength"/> (e.g. a <c>ColumnDefinition.Width</c> or
/// <c>RowDefinition.Height</c>) between two values. WPF has no built-in animation for
/// <see cref="GridLength"/>, so the sidebar expand/collapse needs this. Only absolute
/// (pixel) lengths are interpolated; Star/Auto are snapped to <see cref="To"/> at the end.
/// </summary>
public sealed class GridLengthAnimation : AnimationTimeline
{
    public static readonly Avalonia.StyledProperty<GridLength> FromProperty =
        Dp.Register<GridLength>(nameof(From), typeof(GridLengthAnimation));

    public static readonly Avalonia.StyledProperty<GridLength> ToProperty =
        Dp.Register<GridLength>(nameof(To), typeof(GridLengthAnimation));

    public static readonly Avalonia.StyledProperty<IEasingFunction> EasingFunctionProperty =
        Dp.Register<IEasingFunction>(nameof(EasingFunction), typeof(GridLengthAnimation));

    public GridLength? From
    {
        get => (GridLength?)this.GetValue(FromProperty);
        set => this.SetValue(FromProperty, value);
    }

    public GridLength To
    {
        get => (GridLength)this.GetValue(ToProperty);
        set => this.SetValue(ToProperty, value);
    }

    public IEasingFunction? EasingFunction
    {
        get => (IEasingFunction?)this.GetValue(EasingFunctionProperty);
        set => this.SetValue(EasingFunctionProperty, value);
    }

    public override Type TargetPropertyType => typeof(GridLength);

    protected override Freezable CreateInstanceCore() => new GridLengthAnimation();

    public override object GetCurrentValue(object defaultOriginValue, object defaultDestinationValue, AnimationClock clock)
    {
        var fromVal = (From ?? (GridLength)defaultOriginValue);
        var toVal = To;

        // Only pixel lengths interpolate meaningfully; anything else snaps to the target.
        if (!fromVal.IsAbsolute || !toVal.IsAbsolute)
            return toVal;

        double progress = clock.CurrentProgress ?? 0d;
        if (EasingFunction is { } ease)
            progress = ease.Ease(progress);

        double value = fromVal.Value + (toVal.Value - fromVal.Value) * progress;
        return new GridLength(value, GridUnitType.Pixel);
    }
}
