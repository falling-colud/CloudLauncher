// Drawings kept as visuals of their own, cached as pictures: DrawingVisual, VisualCollection and BitmapCache, and the picture
// tools (header only reads, turning, format changes) over Skia.
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CloudLauncher.Platform;
using SkiaSharp;

namespace System.Windows.Media
{
    /// <summary>Asks for an element's drawing to be kept as a picture and drawn from that.</summary>
    public sealed class BitmapCache
    {
        public BitmapCache() { }
        public BitmapCache(double renderAtScale) => RenderAtScale = renderAtScale;
        public double RenderAtScale { get; set; } = 1;
        public bool SnapsToDevicePixels { get; set; }
        public bool EnableClearType { get; set; }
        public void Freeze() { }
    }

    /// <summary>A drawing without an element around it: what RenderOpen recorded, shown inside its parent.</summary>
    public sealed class DrawingVisual : Control
    {
        private DrawingGroup _drawing = new();
        private RenderTargetBitmap? _picture;
        private Rect _area;

        public DrawingVisual() { IsHitTestVisible = false; ClipToBounds = false; }

        public BitmapCache? CacheMode { get; set; }

        public DrawingContext RenderOpen()
        {
            _drawing = new DrawingGroup();
            Drop();
            // The recording is complete when the caller closes it, which is before the next dispatcher turn.
            Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Send);
            return _drawing.Open();
        }

        private void Drop() { _picture?.Dispose(); _picture = null; }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { Drop(); base.OnDetachedFromVisualTree(e); }

        public override void Render(DrawingContext context)
        {
            if (CacheMode is not { } cache) { _drawing.Draw(context); return; }
            if (_picture is null)
            {
                var bounds = _drawing.GetBounds();
                if (bounds.Width <= 0 || bounds.Height <= 0) return;
                var scale = Math.Max(0.01, cache.RenderAtScale) * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
                // On whole pixels of the picture, so neighbouring tiles meet without a seam.
                double x0 = Math.Floor(bounds.X * scale), y0 = Math.Floor(bounds.Y * scale), x1 = Math.Ceiling(bounds.Right * scale), y1 = Math.Ceiling(bounds.Bottom * scale);
                if (x1 - x0 > 8192 || y1 - y0 > 8192) { _drawing.Draw(context); return; }
                _area = new Rect(x0 / scale, y0 / scale, (x1 - x0) / scale, (y1 - y0) / scale);
                _picture = new RenderTargetBitmap(new PixelSize((int)(x1 - x0), (int)(y1 - y0)), new Vector(96 * scale, 96 * scale));
                using var into = _picture.CreateDrawingContext();
                using (into.PushTransform(Matrix.CreateTranslation(-_area.X, -_area.Y))) _drawing.Draw(into);
            }
            context.DrawImage(_picture, new Rect(_picture.Size), _area);
        }
    }

    /// <summary>The child visuals of an element that draws itself.</summary>
    public sealed class VisualCollection(Visual owner)
    {
        private readonly List<Visual> _items = [];
        public int Count => _items.Count;
        public Visual this[int index] => _items[index];
        public void Add(Visual visual) { _items.Add(visual); Children(owner).Add(visual); }
        public void Remove(Visual visual) { if (_items.Remove(visual)) Children(owner).Remove(visual); }
        public void Clear() { foreach (var v in _items) Children(owner).Remove(v); _items.Clear(); }

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_VisualChildren")]
        internal static extern Avalonia.Collections.IAvaloniaList<Visual> Children(Visual v);
    }
}

namespace System.Windows.Media.Imaging
{
    /// <summary>A picture file's first frame, read as far as its header.</summary>
    public sealed class BitmapFrame
    {
        internal BitmapFrame(Stream stream)
        {
            using var codec = SKCodec.Create(stream) ?? throw new NotSupportedException("That file is not a picture the launcher can read.");
            (PixelWidth, PixelHeight) = (codec.Info.Width, codec.Info.Height);
            Metadata = new BitmapMetadata((ushort)codec.EncodedOrigin);
        }

        public int PixelWidth { get; }
        public int PixelHeight { get; }
        public object? Metadata { get; }
        public static BitmapFrame Create(Stream stream, BitmapCreateOptions options, BitmapCacheOption cache) => new(stream);
    }

    public sealed class BitmapMetadata(ushort orientation)
    {
        public object? GetQuery(string query) => query == "System.Photo.Orientation" ? orientation : null;
    }

    public sealed class BitmapDecoder
    {
        private BitmapDecoder(BitmapFrame frame) => Frames = [frame];
        public IReadOnlyList<BitmapFrame> Frames { get; }
        public static BitmapDecoder Create(Stream stream, BitmapCreateOptions options, BitmapCacheOption cache) => new(new BitmapFrame(stream));
    }

    /// <summary>Every picture here is premultiplied BGRA already.</summary>
    public sealed class FormatConvertedBitmap(BitmapSource source, PixelFormat format, object? palette, double alphaThreshold) : BitmapSource(source.Bitmap!);

    public sealed class TransformedBitmap(BitmapSource source, CloudLauncher.Wpf.Pictures.Transform transform) : BitmapSource(Turn(source, transform.Value))
    {
        private static Bitmap Turn(BitmapSource source, Matrix m)
        {
            int w = source.PixelWidth, h = source.PixelHeight;
            var area = new Rect(0, 0, w, h).TransformToAABB(m);
            var info = new SKImageInfo(Math.Max(1, (int)Math.Round(area.Width)), Math.Max(1, (int)Math.Round(area.Height)), SKColorType.Bgra8888, SKAlphaType.Premul);
            var pixels = new byte[w * h * 4];
            source.CopyPixels(pixels, w * 4, 0);
            m *= Matrix.CreateTranslation(-area.X, -area.Y);
            using var target = new SKBitmap(info);
            using (var picture = SKImage.FromPixelCopy(info.WithSize(w, h), pixels, w * 4))
            using (var canvas = new SKCanvas(target))
            using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High })
            {
                canvas.Clear();
                canvas.SetMatrix(new SKMatrix((float)m.M11, (float)m.M21, (float)m.M31, (float)m.M12, (float)m.M22, (float)m.M32, 0, 0, 1));
                canvas.DrawImage(picture, 0, 0, paint);
            }
            return new Bitmap(Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul, target.GetPixels(),
                new PixelSize(info.Width, info.Height), new Vector(96, 96), target.RowBytes);
        }
    }

    public sealed class BitmapSizeOptions { public static BitmapSizeOptions FromEmptyOptions() => new(); }

    /// <summary>The launcher's own icon: a file next to the program here, not a resource in it.</summary>
    public static class Imaging;
}

// How a TransformedBitmap turns its picture. Avalonia's transforms belong to the UI thread; pictures are read on others.
namespace CloudLauncher.Wpf.Pictures
{
    public abstract class Transform { public abstract Matrix Value { get; } }
    public sealed class RotateTransform(double angle) : Transform { public override Matrix Value => Matrix.CreateRotation(angle * Math.PI / 180); }
    public sealed class ScaleTransform(double x, double y) : Transform { public override Matrix Value => Matrix.CreateScale(x, y); }

    public sealed class TransformGroup : Transform
    {
        public List<Transform> Children { get; } = [];
        public override Matrix Value => Children.Aggregate(Matrix.Identity, (m, t) => m * t.Value);
    }
}
