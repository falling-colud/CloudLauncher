// The panels the pages are built of, measured and placed by WPF's rules (FrameworkElement in dotnet/wpf, MIT licence). They differ from
// Avalonia's where something does not fit: WPF remembers how large an element would like to be, gives it that size all the same, places it
// by its alignment, over the edge if need be, and cuts it off there. Avalonia squeezes it into its place.
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Wpf;

namespace CloudLauncher.Wpf
{
    /// <summary>An element's part in WPF's layout: what MeasureCore and ArrangeCore do around the element's own measuring and placing.</summary>
    internal struct WpfLayout
    {
        /// <summary>The size the element would like to have, where it did not get it.</summary>
        private Size? _wants;

        public Size Measure(Layoutable e, Size available, Func<Size, Size> measure)
        {
            if (!e.IsVisible) return default;
            e.ApplyStyling();
            e.ApplyTemplate();
            var m = e.Margin;
            double sides = m.Left + m.Right, ends = m.Top + m.Bottom;
            var (minW, maxW) = Limits(e.Width, e.MinWidth, e.MaxWidth);
            var (minH, maxH) = Limits(e.Height, e.MinHeight, e.MaxHeight);
            var size = measure(new Size(Math.Max(minW, Math.Min(Math.Max(available.Width - sides, 0), maxW)), Math.Max(minH, Math.Min(Math.Max(available.Height - ends, 0), maxH))));
            size = new Size(Math.Max(size.Width, minW), Math.Max(size.Height, minH));
            double w = Math.Min(size.Width, maxW) + sides, h = Math.Min(size.Height, maxH) + ends;
            var cut = size.Width > maxW || size.Height > maxH || w > available.Width || h > available.Height || w < 0 || h < 0;
            _wants = cut ? size : null;
            return new Size(Math.Max(0, Math.Min(w, available.Width)), Math.Max(0, Math.Min(h, available.Height)));
        }

        public void Arrange(Layoutable e, Rect place, Func<Size, Size> arrange)
        {
            if (!e.IsVisible) return;
            var m = e.Margin;
            double sides = m.Left + m.Right, ends = m.Top + m.Bottom;
            var room = new Size(Math.Max(0, place.Width - sides), Math.Max(0, place.Height - ends));
            var wants = _wants ?? new Size(Math.Max(0, e.DesiredSize.Width - sides), Math.Max(0, e.DesiredSize.Height - ends));
            double w = Math.Max(room.Width, wants.Width), h = Math.Max(room.Height, wants.Height);
            if (e.HorizontalAlignment != HorizontalAlignment.Stretch) w = wants.Width;
            if (e.VerticalAlignment != VerticalAlignment.Stretch) h = wants.Height;
            var (_, maxW) = Limits(e.Width, e.MinWidth, e.MaxWidth);
            var (_, maxH) = Limits(e.Height, e.MinHeight, e.MaxHeight);
            var size = arrange(new Size(Math.Min(w, Math.Max(wants.Width, maxW)), Math.Min(h, Math.Max(wants.Height, maxH))));
            double seenW = Math.Min(size.Width, maxW), seenH = Math.Min(size.Height, maxH);
            var x = e.HorizontalAlignment switch
            {
                HorizontalAlignment.Left => 0,
                HorizontalAlignment.Right => room.Width - seenW,
                HorizontalAlignment.Stretch when seenW > room.Width => 0,
                _ => (room.Width - seenW) / 2
            };
            var y = e.VerticalAlignment switch
            {
                VerticalAlignment.Top => 0,
                VerticalAlignment.Bottom => room.Height - seenH,
                VerticalAlignment.Stretch when seenH > room.Height => 0,
                _ => (room.Height - seenH) / 2
            };
            Exact.SetBounds(e, new Rect(place.X + m.Left + x, place.Y + m.Top + y, size.Width, size.Height));
        }

        /// <summary>The least and the most an element may measure one way.</summary>
        public static (double Min, double Max) Limits(double size, double min, double max)
        {
            max = Math.Max(Math.Min(double.IsNaN(size) ? double.PositiveInfinity : size, max), min);
            return (Math.Max(Math.Min(max, double.IsNaN(size) ? 0 : size), min), max);
        }
    }
}

namespace System.Windows.Controls
{
    /// <summary>The key of the system's own look of a list, which a class made from it has.</summary>
    public sealed class PlainListBox : ListBox;

    public class Panel : Avalonia.Controls.Panel
    {
        private WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);
    }

    public class Grid : Avalonia.Controls.Grid
    {
        private WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);
    }

    public class StackPanel : Avalonia.Controls.StackPanel
    {
        private WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);
    }

    public class DockPanel : Avalonia.Controls.DockPanel
    {
        private WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);
    }

    public class WrapPanel : Avalonia.Controls.WrapPanel
    {
        private WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);
    }

    public class Canvas : Avalonia.Controls.Canvas
    {
        private WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);
    }

    public class ContentPresenter : Avalonia.Controls.Presenters.ContentPresenter
    {
        private WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);
    }

    /// <summary>A picture that fills its place and runs over it keeps its left upper corner in view, not its middle.</summary>
    public class Image : Avalonia.Controls.Image
    {
        private WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);
        protected override Size MeasureOverride(Size available) => Scaled(available);
        protected override Size ArrangeOverride(Size size) => Scaled(size);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property != SourceProperty) return;
            if (change.OldValue is System.Windows.Media.Imaging.BitmapImage before) before.Arrived -= Show;
            if (change.NewValue is System.Windows.Media.Imaging.BitmapImage { IsDownloading: true } coming) coming.Arrived += Show;
        }

        private void Show()
        {
            InvalidateMeasure();
            InvalidateVisual();
        }

        private Size Scaled(Size room)
        {
            if (Source is not { Size: var own }) return default;
            bool wide = !double.IsPositiveInfinity(room.Width), high = !double.IsPositiveInfinity(room.Height);
            if (Stretch == Stretch.None || !wide && !high) return own;
            double x = own.Width == 0 ? 0 : room.Width / own.Width, y = own.Height == 0 ? 0 : room.Height / own.Height;
            if (!wide) x = y;
            else if (!high) y = x;
            else if (Stretch == Stretch.Uniform) x = y = Math.Min(x, y);
            else if (Stretch == Stretch.UniformToFill) x = y = Math.Max(x, y);
            if (StretchDirection == StretchDirection.UpOnly) (x, y) = (Math.Max(x, 1), Math.Max(y, 1));
            else if (StretchDirection == StretchDirection.DownOnly) (x, y) = (Math.Min(x, 1), Math.Min(y, 1));
            return new Size(own.Width * x, own.Height * y);
        }
    }
}

namespace System.Windows.Controls.Primitives
{
    public class UniformGrid : Avalonia.Controls.Primitives.UniformGrid
    {
        private WpfLayout _layout;
        protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
        protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);
    }
}
