// WPF's code-behind animations over Avalonia: "element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time))".
// The animated value sits above the element's own one (Avalonia's Animation priority), so ending an animation with
// BeginAnimation(property, null) lets the own value show again, exactly as in WPF.
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Data;

namespace System.Windows
{
    public readonly struct Duration(TimeSpan time) : IEquatable<Duration>
    {
        public TimeSpan TimeSpan { get; } = time;
        public bool HasTimeSpan => true;
        public static implicit operator Duration(TimeSpan time) => new(time);
        public bool Equals(Duration other) => TimeSpan == other.TimeSpan;
        public override bool Equals(object? obj) => obj is Duration d && Equals(d);
        public override int GetHashCode() => TimeSpan.GetHashCode();
    }

    /// <summary>Freezing makes a WPF object read-only and shareable between threads; nothing here needs it.</summary>
    public abstract class Freezable : AvaloniaObject
    {
        public void Freeze() { }
        public bool IsFrozen => false;
        public bool CanFreeze => true;
        protected virtual Freezable? CreateInstanceCore() => null;
    }
}

namespace System.Windows.Media.Animation
{
    public enum EasingMode { EaseIn, EaseOut, EaseInOut }
    public enum FillBehavior { HoldEnd, Stop }

    public interface IEasingFunction { double Ease(double normalizedTime); }

    public abstract class EasingFunctionBase : Freezable, IEasingFunction
    {
        public EasingMode EasingMode { get; set; } = EasingMode.EaseOut;
        protected abstract double EaseInCore(double normalizedTime);
        public double Ease(double t) => EasingMode switch
        {
            EasingMode.EaseIn => EaseInCore(t),
            EasingMode.EaseOut => 1 - EaseInCore(1 - t),
            _ => t < 0.5 ? EaseInCore(t * 2) / 2 : (1 - EaseInCore((1 - t) * 2)) / 2 + 0.5
        };
    }

    public sealed class CubicEase : EasingFunctionBase { protected override double EaseInCore(double t) => t * t * t; }
    public sealed class QuadraticEase : EasingFunctionBase { protected override double EaseInCore(double t) => t * t; }
    public sealed class SineEase : EasingFunctionBase { protected override double EaseInCore(double t) => 1 - Math.Sin(Math.PI / 2 * (1 - t)); }
    public sealed class BackEase : EasingFunctionBase
    {
        public double Amplitude { get; set; } = 1;
        protected override double EaseInCore(double t) => t * t * t - t * Math.Max(0, Amplitude) * Math.Sin(Math.PI * t);
    }

    public readonly struct RepeatBehavior(double count)
    {
        public double Count { get; } = count;
        public static RepeatBehavior Forever => new(double.PositiveInfinity);
    }

    public sealed class AnimationClock { public double? CurrentProgress { get; internal set; } }

    /// <summary>One animation of one property. A subclass computes the value (see GridLengthAnimation).</summary>
    public abstract class AnimationTimeline : Freezable
    {
        public Duration Duration { get; set; } = TimeSpan.FromSeconds(1);
        public TimeSpan? BeginTime { get; set; }
        public RepeatBehavior RepeatBehavior { get; set; } = new(1);
        public bool AutoReverse { get; set; }
        public FillBehavior FillBehavior { get; set; }
        public double? DesiredFrameRate { get; set; }
        public virtual Type TargetPropertyType => typeof(double);
        public event EventHandler? Completed;
        internal void RaiseCompleted() => Completed?.Invoke(this, EventArgs.Empty);
        public abstract object GetCurrentValue(object defaultOriginValue, object defaultDestinationValue, AnimationClock animationClock);
    }

    public class DoubleAnimation : AnimationTimeline
    {
        public DoubleAnimation() { }
        public DoubleAnimation(double to, Duration duration) { To = to; Duration = duration; }
        public DoubleAnimation(double to, Duration duration, FillBehavior fill) : this(to, duration) => FillBehavior = fill;
        public DoubleAnimation(double from, double to, Duration duration) { From = from; To = to; Duration = duration; }
        public DoubleAnimation(double from, double to, Duration duration, FillBehavior fill) : this(from, to, duration) => FillBehavior = fill;
        public double? From { get; set; }
        public double? To { get; set; }
        public double? By { get; set; }
        public IEasingFunction? EasingFunction { get; set; }
        public DoubleAnimation Clone() => (DoubleAnimation)Copy();
        private object Copy() => new DoubleAnimation
        {
            From = From, To = To, By = By, EasingFunction = EasingFunction, Duration = Duration, BeginTime = BeginTime,
            RepeatBehavior = RepeatBehavior, AutoReverse = AutoReverse, FillBehavior = FillBehavior
        };

        public override object GetCurrentValue(object origin, object destination, AnimationClock clock)
        {
            var from = From ?? (double)origin;
            var to = To ?? (By is { } by ? from + by : (double)destination);
            if (double.IsNaN(from)) from = to;
            var t = clock.CurrentProgress ?? 1;
            if (EasingFunction is { } ease) t = ease.Ease(t);
            return from + (to - from) * t;
        }
    }

    /// <summary>Runs every animation of the launcher from one timer, which only ticks while something moves.</summary>
    public static class AnimationRunner
    {
        private sealed class Run(AvaloniaObject target, AvaloniaProperty property, AnimationTimeline timeline, object origin, object destination)
        {
            public readonly AvaloniaObject Target = target;
            public readonly AvaloniaProperty Property = property;
            public readonly AnimationTimeline Timeline = timeline;
            public readonly object Origin = origin, Destination = destination;
            public readonly long Started = Diagnostics.Stopwatch.GetTimestamp();
            public readonly AnimationClock Clock = new();
            public IDisposable? Value;
        }

        private static readonly ConditionalWeakTable<AvaloniaObject, Dictionary<AvaloniaProperty, Run>> Held = new();
        private static readonly List<Run> Running = [];
        private static Avalonia.Threading.DispatcherTimer? _timer;

        /// <summary>Raised before every frame while someone listens (WPF's CompositionTarget.Rendering).</summary>
        public static event EventHandler? Frame { add { _frame += value; Wake(); } remove => _frame -= value; }
        private static EventHandler? _frame;

        public static void Begin(AvaloniaObject target, AvaloniaProperty property, AnimationTimeline? timeline)
        {
            var map = Held.GetOrCreateValue(target);
            map.Remove(property, out var old);
            if (old is not null) Running.Remove(old);
            if (timeline is null) { old?.Value?.Dispose(); return; }

            // The new one starts from what is on screen now; the old value stays until it has one of its own.
            var origin = target.GetValue(property)!;
            var destination = Own(target, property) ?? origin;
            var run = new Run(target, property, timeline, origin, destination);
            map[property] = run;
            Running.Add(run);
            if (timeline.BeginTime is null or { Ticks: <= 0 }) Step(run);
            old?.Value?.Dispose();
            Wake();
        }

        /// <summary>The value under a running animation, for the property types the launcher animates.</summary>
        private static object? Own(AvaloniaObject target, AvaloniaProperty property) => property switch
        {
            StyledProperty<double> p => target.GetBaseValue(p) is { HasValue: true } v ? v.Value : null,
            StyledProperty<Avalonia.Controls.GridLength> p => target.GetBaseValue(p) is { HasValue: true } v ? v.Value : null,
            _ => null
        };

        private static void Wake()
        {
            _timer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(8), Avalonia.Threading.DispatcherPriority.Render, (_, _) => Tick());
            _timer.Start();
        }

        private static void Tick()
        {
            _frame?.Invoke(null, EventArgs.Empty);
            foreach (var run in Running.ToArray()) if (Running.Contains(run)) Step(run);
            if (Running.Count == 0 && _frame is null) _timer!.Stop();
        }

        private static void Step(Run run)
        {
            var t = run.Timeline;
            var at = Diagnostics.Stopwatch.GetElapsedTime(run.Started) - (t.BeginTime ?? TimeSpan.Zero);
            if (at < TimeSpan.Zero) return;
            var length = Math.Max(0.001, t.Duration.TimeSpan.TotalMilliseconds);
            var turns = at.TotalMilliseconds / length;
            var total = t.RepeatBehavior.Count * (t.AutoReverse ? 2 : 1);
            var done = turns >= total;
            var turn = done ? total : turns;
            var phase = done && turn == Math.Floor(turn) && turn > 0 ? 1 : turn - Math.Floor(turn);
            if (t.AutoReverse && (int)(done ? turn - 1 : Math.Floor(turn)) % 2 == 1) phase = 1 - phase;
            run.Clock.CurrentProgress = phase;

            var value = t.GetCurrentValue(run.Origin, run.Destination, run.Clock);
            var before = run.Value;
            run.Value = run.Target.SetValue(run.Property, value, BindingPriority.Animation);
            before?.Dispose();
            if (!done) return;
            Running.Remove(run);
            if (t.FillBehavior == FillBehavior.Stop) { run.Value?.Dispose(); run.Value = null; }
            t.RaiseCompleted();
        }
    }
}

namespace System.Windows.Media
{
    public static class CompositionTarget
    {
        public static event EventHandler? Rendering
        {
            add => Animation.AnimationRunner.Frame += value;
            remove => Animation.AnimationRunner.Frame -= value;
        }
    }
}

namespace CloudLauncher.Wpf
{
    /// <summary>WPF's BackEase for the theme's own animations: a little past the end, then back.</summary>
    public class BackOut : Easing
    {
        public double Amplitude { get; set; } = 1;
        public override double Ease(double t) => 1 - ((1 - t) * (1 - t) * (1 - t) - (1 - t) * Amplitude * Math.Sin(Math.PI * (1 - t)));
    }

    /// <summary>WPF draws the selection over the text at part of its strength (0.4 unless a style says otherwise, and the launcher's
    /// text boxes say 0.5); Avalonia draws the brush as it is.</summary>
    public sealed class Half(double strength) : Avalonia.Data.Converters.IValueConverter
    {
        public static readonly Half Strength = new(0.4), Text = new(0.5);
        public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            value is Avalonia.Media.ISolidColorBrush b ? new Avalonia.Media.Immutable.ImmutableSolidColorBrush(b.Color, b.Opacity * strength) : value;
        public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => value;
    }
}
