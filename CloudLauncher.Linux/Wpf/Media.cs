// WPF's drawing and picture types over Avalonia's: named brushes, colour parsing, text and shapes with WPF's arguments,
// pictures that load the way BitmapImage does, and the visual tree helper.
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using CloudLauncher.Wpf;

namespace CloudLauncher.Wpf
{
    public static class WpfBrushes
    {
        public static IBrush Transparent => Avalonia.Media.Brushes.Transparent;
        public static IBrush White => Avalonia.Media.Brushes.White;
        public static IBrush Black => Avalonia.Media.Brushes.Black;
        public static IBrush Gray => Avalonia.Media.Brushes.Gray;
        public static IBrush SeaGreen => Avalonia.Media.Brushes.SeaGreen;
        public static IBrush OrangeRed => Avalonia.Media.Brushes.OrangeRed;
        public static IBrush SteelBlue => Avalonia.Media.Brushes.SteelBlue;
        public static IBrush DarkRed => Avalonia.Media.Brushes.DarkRed;
        public static IBrush DarkOrange => Avalonia.Media.Brushes.DarkOrange;
        public static IBrush Gainsboro => Avalonia.Media.Brushes.Gainsboro;
        public static IBrush DodgerBlue => Avalonia.Media.Brushes.DodgerBlue;
    }
}

namespace System.Windows
{
    public static class FontWeights
    {
        public static FontWeight Light => FontWeight.Light;
        public static FontWeight Normal => FontWeight.Normal;
        public static FontWeight Medium => FontWeight.Medium;
        public static FontWeight SemiBold => FontWeight.SemiBold;
        public static FontWeight Bold => FontWeight.Bold;
    }

    public static class FontStyles
    {
        public static FontStyle Normal => FontStyle.Normal;
        public static FontStyle Italic => FontStyle.Italic;
        public static FontStyle Oblique => FontStyle.Oblique;
    }

    public static class FontStretches
    {
        public static FontStretch Normal => FontStretch.Normal;
    }

    public enum LineStackingStrategy { MaxHeight, BlockLineHeight }

    public readonly struct DpiScale(double scale)
    {
        public double DpiScaleX { get; } = scale;
        public double DpiScaleY { get; } = scale;
        public double PixelsPerDip => DpiScaleX;
    }

    public struct Int32Rect(int x, int y, int width, int height)
    {
        public int X = x, Y = y, Width = width, Height = height;
        public static Int32Rect Empty => default;
    }
}

namespace System.Windows.Media
{
    public static class ColorConverter
    {
        public static object ConvertFromString(string text) => Color.Parse(text);
    }

    public class FormattedText(string text, CultureInfo culture, FlowDirection flow, Typeface typeface, double size, IBrush? brush, double pixelsPerDip = 1)
        : Avalonia.Media.FormattedText(text, culture, flow, typeface, size, brush)
    {
        public double PixelsPerDip { get; } = pixelsPerDip;
    }

    /// <summary>WPF's figure calls: filled and closed are decided when the figure begins, stroked and joined per line.</summary>
    public sealed class StreamGeometry : Avalonia.Media.StreamGeometry
    {
        public FillRule FillRule { get; set; } = FillRule.EvenOdd;
        public new StreamGeometryContext Open() => new(base.Open(), FillRule);
    }

    public sealed class StreamGeometryContext : IDisposable
    {
        private readonly Avalonia.Media.StreamGeometryContext _inner;
        private bool _open, _closed;
        internal StreamGeometryContext(Avalonia.Media.StreamGeometryContext inner, FillRule rule) { _inner = inner; _inner.SetFillRule(rule); }

        public void BeginFigure(Point startPoint, bool isFilled, bool isClosed)
        {
            End();
            _inner.BeginFigure(startPoint, isFilled);
            (_open, _closed) = (true, isClosed);
        }

        public void LineTo(Point point, bool isStroked, bool isSmoothJoin) => _inner.LineTo(point, isStroked);
        public void BezierTo(Point point1, Point point2, Point point3, bool isStroked, bool isSmoothJoin) => _inner.CubicBezierTo(point1, point2, point3, isStroked);
        public void QuadraticBezierTo(Point point1, Point point2, bool isStroked, bool isSmoothJoin) => _inner.QuadraticBezierTo(point1, point2, isStroked);
        public void ArcTo(Point point, Size size, double rotationAngle, bool isLargeArc, SweepDirection sweepDirection, bool isStroked, bool isSmoothJoin) =>
            _inner.ArcTo(point, size, rotationAngle, isLargeArc, sweepDirection, isStroked);
        public void PolyLineTo(IList<Point> points, bool isStroked, bool isSmoothJoin) { foreach (var p in points) _inner.LineTo(p, isStroked); }

        private void End() { if (_open) _inner.EndFigure(_closed); _open = false; }
        public void Close() => Dispose();
        public void Dispose() { End(); _inner.Dispose(); }
    }

    public sealed class GuidelineSet
    {
        public GuidelineSet() { }
        public GuidelineSet(double[] x, double[] y) { }
        public List<double> GuidelinesX { get; } = [];
        public List<double> GuidelinesY { get; } = [];
    }

    public abstract class GeneralTransform
    {
        public abstract Point Transform(Point point);
        public Rect TransformBounds(Rect r) => new Rect(Transform(r.TopLeft), Transform(r.BottomRight)).Normalize();
    }

    public sealed class MatrixGeneralTransform(Matrix matrix) : GeneralTransform
    {
        public override Point Transform(Point point) => point.Transform(matrix);
    }

    /// <summary>A shape's dashes.</summary>
    public sealed class DoubleCollection : Avalonia.Collections.AvaloniaList<double>
    {
        public DoubleCollection() { }
        public DoubleCollection(IEnumerable<double> values) : base(values) { }
    }

    public enum BitmapScalingMode { Unspecified, LowQuality, HighQuality, Linear = LowQuality, Fant = HighQuality, NearestNeighbor = 3 }
    public enum EdgeMode { Unspecified, Aliased }
    public enum CachingHint { Unspecified, Cache }

    public static class RenderOptions
    {
        public static void SetBitmapScalingMode(AvaloniaObject o, BitmapScalingMode mode)
        {
            if (o is Visual v) Avalonia.Media.RenderOptions.SetBitmapInterpolationMode(v, mode switch
            {
                BitmapScalingMode.NearestNeighbor => BitmapInterpolationMode.None,
                BitmapScalingMode.HighQuality => BitmapInterpolationMode.HighQuality,
                BitmapScalingMode.LowQuality => BitmapInterpolationMode.LowQuality,
                _ => BitmapInterpolationMode.Unspecified
            });
        }

        public static void SetEdgeMode(AvaloniaObject o, EdgeMode mode)
        {
            if (o is Visual v) Avalonia.Media.RenderOptions.SetEdgeMode(v, mode == EdgeMode.Aliased ? Avalonia.Media.EdgeMode.Aliased : Avalonia.Media.EdgeMode.Unspecified);
        }

        public static void SetCachingHint(object o, CachingHint hint) { }
    }

    public static class RenderCapability { public static int Tier => 2 << 16; }

    public static class VisualTreeHelper
    {
        public static AvaloniaObject? GetParent(AvaloniaObject? o) => (o as Visual)?.GetVisualParent();
        public static int GetChildrenCount(AvaloniaObject o) => o is Visual v ? v.GetVisualChildren().Count() : 0;
        public static AvaloniaObject GetChild(AvaloniaObject o, int index) => ((Visual)o).GetVisualChildren().ElementAt(index);
        public static DpiScale GetDpi(Visual v) => new(TopLevel.GetTopLevel(v)?.RenderScaling ?? 1);
        public static HitTestResult? HitTest(Visual reference, Point point) =>
            (reference as Avalonia.Input.InputElement)?.HitAt(point) is Visual hit ? new HitTestResult(hit) : null;
    }

    public class HitTestResult(Visual hit) { public Visual VisualHit { get; } = hit; }
    public sealed class PointHitTestResult(Visual hit, Point point) : HitTestResult(hit) { public Point PointHit { get; } = point; }
    public sealed class PointHitTestParameters(Point point) { public Point HitPoint { get; } = point; }
    public sealed class GeometryHitTestParameters;
    public sealed class GeometryHitTestResult(Visual hit) : HitTestResult(hit);

    public sealed class ExceptionEventArgs(Exception e) : EventArgs { public Exception ErrorException { get; } = e; }

    public static class PixelFormats
    {
        public static PixelFormat Pbgra32 { get; } = new(true);
        public static PixelFormat Bgra32 { get; } = new(false);
    }

    /// <summary>32-bit BGRA, the only layout the launcher makes pictures in.</summary>
    public readonly record struct PixelFormat(bool Premultiplied) { public int BitsPerPixel => 32; }
}

namespace System.Windows.Media.Imaging
{
    public enum BitmapCacheOption { Default, OnDemand = 0, OnLoad, None }

    /// <summary>A picture with WPF's members, around an Avalonia bitmap that may arrive later.</summary>
    public class BitmapSource : IImage
    {
        private protected Bitmap? Picture;
        private protected BitmapSource() { }
        public BitmapSource(Bitmap picture) => Picture = picture;

        /// <summary>The Avalonia bitmap; null while the picture is still being fetched.</summary>
        public Bitmap? Bitmap => Picture;
        public Avalonia.Size Size => Picture?.Size ?? default;
        public int PixelWidth => Picture?.PixelSize.Width ?? 1;
        public int PixelHeight => Picture?.PixelSize.Height ?? 1;
        public double Width => Size.Width;
        public double Height => Size.Height;
        public double DpiX => Picture?.Dpi.X ?? 96;
        public double DpiY => Picture?.Dpi.Y ?? 96;
        public PixelFormat Format => PixelFormats.Pbgra32;
        public void Freeze() { }
        public bool CanFreeze => true;
        public bool IsFrozen => true;

        public event EventHandler? DownloadCompleted;
        public event EventHandler<ExceptionEventArgs>? DownloadFailed, DecodeFailed;
        private protected void Done() => DownloadCompleted?.Invoke(this, EventArgs.Empty);
        private protected void Failed(Exception e, bool decode) => (decode ? DecodeFailed : DownloadFailed)?.Invoke(this, new ExceptionEventArgs(e));

        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect) { if (Picture is { } p) ((IImage)p).Draw(context, sourceRect, destRect); }

        public static BitmapSource Create(int width, int height, double dpiX, double dpiY, PixelFormat format, object? palette, Array pixels, int stride)
        {
            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                return new BitmapSource(new Bitmap(Avalonia.Platform.PixelFormat.Bgra8888, format.Premultiplied ? AlphaFormat.Premul : AlphaFormat.Unpremul,
                    pin.AddrOfPinnedObject(), new PixelSize(width, height), new Vector(dpiX, dpiY), stride));
            }
            finally { pin.Free(); }
        }

        public void CopyPixels(Array pixels, int stride, int offset)
        {
            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try { Picture!.CopyPixels(new PixelRect(Picture.PixelSize), pin.AddrOfPinnedObject() + offset, pixels.Length * Marshal.SizeOf(pixels.GetType().GetElementType()!) - offset, stride); }
            finally { pin.Free(); }
        }

        public static implicit operator BitmapSource?(Bitmap? b) => b is null ? null : new BitmapSource(b);
    }

    public sealed class BitmapImage : BitmapSource
    {
        private static readonly HttpClient Http = new();
        public BitmapImage() { }
        public BitmapImage(Uri uri) { UriSource = uri; EndInit(); }
        internal BitmapImage(Bitmap picture) => Picture = picture;

        public BitmapCacheOption CacheOption { get; set; }
        public CloudLauncher.Platform.BitmapCreateOptions CreateOptions { get; set; }
        public int DecodePixelWidth { get; set; }
        public int DecodePixelHeight { get; set; }
        public Uri? UriSource { get; set; }
        public Stream? StreamSource { get; set; }
        public bool IsDownloading { get; private set; }

        public void BeginInit() { }

        public void EndInit()
        {
            if (StreamSource is { } stream) { Picture = Decode(stream); return; }
            if (UriSource is not { } uri) return;
            if (uri.IsAbsoluteUri && uri.IsFile) { using var file = File.OpenRead(uri.LocalPath); Picture = Decode(file); }
            else if (uri.IsAbsoluteUri && uri.Scheme is "http" or "https") _ = Download(uri);
            else using (var asset = AssetLoader.Open(AssetUri(uri))) Picture = Decode(asset);
        }

        /// <summary>"pack://application:,,,/Assets/x.png" is an embedded file here too, under another name.</summary>
        private static Uri AssetUri(Uri uri)
        {
            var path = uri.OriginalString.Replace("pack://application:,,,", "").TrimStart('/');
            return uri.IsAbsoluteUri && uri.Scheme == "avares" ? uri : new Uri("avares://cloudlauncher/" + path);
        }

        private async Task Download(Uri uri)
        {
            IsDownloading = true;
            byte[] bytes;
            try { bytes = await Http.GetByteArrayAsync(uri); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { IsDownloading = false; Failed(e, false); return; }
            IsDownloading = false;
            try { Picture = Decode(new MemoryStream(bytes)); }
            catch (Exception e) { Failed(e, true); return; }
            Done();
            // The elements showing this picture have measured an empty one.
            Arrived?.Invoke();
            Arrived = null;
        }

        /// <summary>For the elements that wait for it.</summary>
        internal event Action? Arrived;

        private Bitmap Decode(Stream stream) =>
            DecodePixelWidth > 0 ? Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, DecodePixelWidth, BitmapInterpolationMode.HighQuality)
            : DecodePixelHeight > 0 ? Avalonia.Media.Imaging.Bitmap.DecodeToHeight(stream, DecodePixelHeight, BitmapInterpolationMode.HighQuality)
            : new Bitmap(stream);

        public static implicit operator BitmapImage?(Bitmap? b) => b is null ? null : new BitmapImage(b);
    }

    /// <summary>What an Image's Source may be bound to: a picture, or the address of one as text, which WPF turns into a picture by
    /// itself. A picture is fetched once for all that show it at the same time, as WPF does.</summary>
    public sealed class AnyPicture : Avalonia.Data.Converters.IValueConverter
    {
        public static AnyPicture Instance { get; } = new();
        private static readonly Dictionary<string, WeakReference<BitmapImage>> Shown = [];

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is Uri address) value = address.OriginalString;
            if (value is not string text) return value;
            if (text.Length == 0) return null;
            lock (Shown) if (Shown.TryGetValue(text, out var known) && known.TryGetTarget(out var same)) return same;
            BitmapImage picture;
            try { picture = new BitmapImage(new Uri(text, UriKind.RelativeOrAbsolute)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or UriFormatException or NotSupportedException or InvalidOperationException) { return null; }
            lock (Shown)
            {
                if (Shown.Count > 512) foreach (var gone in Shown.Where(s => !s.Value.TryGetTarget(out _)).Select(s => s.Key).ToList()) Shown.Remove(gone);
                Shown[text] = new WeakReference<BitmapImage>(picture);
            }
            return picture;
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
