// How letters and cut edges are drawn. Two things make the same letters look different from Windows, and Avalonia has no setting for either:
//   * it asks Skia for full hinting, which on Linux moves every stem onto whole pixel columns, so strokes grow thicker and the gaps between
//     letters uneven. Windows fits letters from top to bottom only, which Skia calls slight hinting;
//   * Skia makes light letters heavier and dark ones thinner, by the brightness of their colour. Windows draws both alike.
// So the drawing of a run of letters is made here, and what the windows are drawn into is wrapped to paint it in a colour whose brightness
// Skia cannot tell. The wrapping also cuts off what stands over an edge as WPF does: an edge between two pixels fades, where Avalonia takes
// the nearer one. Everything else goes on to Avalonia's own drawing unchanged.
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using Avalonia.Skia;
using SkiaSharp;

namespace CloudLauncher.Wpf;

internal sealed class Letters(IPlatformRenderInterface inner) : IPlatformRenderInterface
{
    public static void Install()
    {
        if (AvaloniaLocator.Current.GetService<IPlatformRenderInterface>() is { } drawing and not Letters)
            AvaloniaLocator.CurrentMutable.Bind<IPlatformRenderInterface>().ToConstant(new Letters(drawing));
    }

    // ── the letters ──────────────────────────────────────────────────────────
    private const int Slot = (int)SKFontEdging.Antialias;
    /// <summary>False once an Avalonia with other insides was met: then letters are drawn its way. On Windows Skia draws them well by itself.</summary>
    private static bool _works = !OperatingSystem.IsWindows();

    public IGlyphRunImpl CreateGlyphRun(IGlyphTypeface glyphTypeface, double fontRenderingEmSize, IReadOnlyList<GlyphInfo> glyphInfos, Point baselineOrigin)
    {
        var run = inner.CreateGlyphRun(glyphTypeface, fontRenderingEmSize, glyphInfos, baselineOrigin);
        if (_works && glyphInfos.Count > 0)
            try { Fit(run, glyphTypeface, (float)fontRenderingEmSize); }
            catch (Exception ex) when (ex is MissingMemberException or TypeLoadException or InvalidCastException) { _works = false; }
        return run;
    }

    private static void Fit(IGlyphRunImpl run, IGlyphTypeface face, float size)
    {
        using var font = MakeFont(face, size);
        // The pixel fonts and the icons are drawn on a grid of their own.
        font.Hinting = face.FamilyName is "Slate Icons" or "CloudLauncher Signs" or "Monocraft" or "Pixeloid Sans" || face.FamilyName.StartsWith("Pixelify", StringComparison.Ordinal)
            ? SKFontHinting.None : SKFontHinting.Slight;
        font.Subpixel = true;
        font.Edging = SKFontEdging.Antialias;
        var letters = Indices(run);
        using var builder = new SKTextBlobBuilder();
        var buffer = builder.AllocatePositionedRun(font, letters.Length);
        buffer.SetPositions(Positions(run));
        buffer.SetGlyphs(letters);
        Drawings(run)[Slot] = builder.Build();
    }

    private const string Run = "Avalonia.Skia.GlyphRunImpl, Avalonia.Skia", Face = "Avalonia.Skia.GlyphTypefaceImpl, Avalonia.Skia";
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_textBlobCache")] private static extern ref SKTextBlob?[] Drawings([UnsafeAccessorType(Run)] object run);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_glyphIndices")] private static extern ref ushort[] Indices([UnsafeAccessorType(Run)] object run);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_glyphPositions")] private static extern ref SKPoint[] Positions([UnsafeAccessorType(Run)] object run);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateSKFont")] private static extern SKFont MakeFont([UnsafeAccessorType(Face)] object face, float size);

    [ThreadStatic] private static SKPaint? _paint;
    private static readonly ConcurrentDictionary<uint, SKShader> Colours = new();

    /// <summary>A colour Skia has to run through a filter, so that it takes the text for middle grey when it corrects the edges.</summary>
    private static SKShader Colour(Color colour)
    {
        if (Colours.Count > 512) Colours.Clear();   // fading texts pass through many
        return Colours.GetOrAdd(colour.ToUInt32() | 0xFF000000, static argb =>
        {
            using var any = SKShader.CreateColor(SKColors.Gray);
            using var filter = SKColorFilter.CreateBlendMode((SKColor)argb, SKBlendMode.Src);
            return SKShader.CreateColorFilter(any, filter);
        });
    }

    private static bool Draw(IDrawingContextImpl to, IBrush? brush, IGlyphRunImpl run)
    {
        if (!_works || brush is not ISolidColorBrush solid || Drawings(run)[Slot] is not { } letters
            || to.GetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature skia) return false;
        using var lease = skia.Lease();
        var paint = _paint ??= new SKPaint { IsAntialias = true };
        paint.Shader = Colour(solid.Color);
        paint.Color = new SKColor(0, 0, 0, (byte)(solid.Color.A * solid.Opacity * lease.CurrentOpacity));
        lease.SkCanvas.DrawText(letters, (float)run.BaselineOrigin.X, (float)run.BaselineOrigin.Y, paint);
        return true;
    }

    // ── what windows are drawn into ──────────────────────────────────────────
    public IPlatformRenderInterfaceContext CreateBackendContext(IPlatformGraphicsContext? graphicsApiContext) => new Backend(inner.CreateBackendContext(graphicsApiContext));

    private sealed class Backend(IPlatformRenderInterfaceContext inner) : IPlatformRenderInterfaceContext
    {
        public bool IsLost => inner.IsLost;
        public IReadOnlyDictionary<Type, object> PublicFeatures => inner.PublicFeatures;
        public object? TryGetFeature(Type featureType) => inner.TryGetFeature(featureType);
        public IDrawingContextLayerImpl CreateOffscreenRenderTarget(PixelSize pixelSize, double scaling) => inner.CreateOffscreenRenderTarget(pixelSize, scaling);
        public IRenderTarget CreateRenderTarget(IEnumerable<object> surfaces) => inner.CreateRenderTarget(surfaces) switch
        {
            IRenderTarget2 target => new Target2(target),
            var target => new Target(target),
        };
        public void Dispose() => inner.Dispose();
    }

    private class Target(IRenderTarget inner) : IRenderTarget
    {
        public bool IsCorrupted => inner.IsCorrupted;
        public IDrawingContextImpl CreateDrawingContext(bool useScaledDrawing) => new Drawing(inner.CreateDrawingContext(useScaledDrawing));
        public void Dispose() => inner.Dispose();
    }

    private sealed class Target2(IRenderTarget2 inner) : Target(inner), IRenderTarget2
    {
        public RenderTargetProperties Properties => inner.Properties;
        public IDrawingContextImpl CreateDrawingContext(PixelSize expectedPixelSize, out RenderTargetDrawingContextProperties properties) =>
            new Drawing(inner.CreateDrawingContext(expectedPixelSize, out properties));
    }

    /// <summary>The picture a window is put together in before it goes to the screen.</summary>
    private sealed class Layer(IDrawingContextLayerImpl inner) : Target(inner), IDrawingContextLayerImpl
    {
        public IDrawingContextLayerImpl Inner => inner;
        public bool CanBlit => inner.CanBlit;
        public void Blit(IDrawingContextImpl context) => inner.Blit(context is Drawing own ? own.Inner : context);
        public Vector Dpi => inner.Dpi;
        public PixelSize PixelSize => inner.PixelSize;
        public int Version => inner.Version;
        public void Save(string fileName, int? quality = null) => inner.Save(fileName, quality);
        public void Save(Stream stream, int? quality = null) => inner.Save(stream, quality);
    }

    private sealed class Drawing(IDrawingContextImpl inner) : IDrawingContextImplWithEffects, IDrawingContextWithAcrylicLikeSupport
    {
        public IDrawingContextImpl Inner => inner;
        public void DrawGlyphRun(IBrush? foreground, IGlyphRunImpl glyphRun) { if (!Draw(inner, foreground, glyphRun)) inner.DrawGlyphRun(foreground, glyphRun); }
        public IDrawingContextLayerImpl CreateLayer(PixelSize size) => new Layer(inner.CreateLayer(size));
        private static IBitmapImpl Own(IBitmapImpl picture) => picture is Layer layer ? layer.Inner : picture;
        public void DrawBitmap(IBitmapImpl source, double opacity, Rect sourceRect, Rect destRect) => inner.DrawBitmap(Own(source), opacity, sourceRect, destRect);
        public void DrawBitmap(IBitmapImpl source, IBrush opacityMask, Rect opacityMaskRect, Rect destRect) => inner.DrawBitmap(Own(source), opacityMask, opacityMaskRect, destRect);

        public Matrix Transform { get => inner.Transform; set => inner.Transform = value; }
        public void Clear(Color color) => inner.Clear(color);
        public void DrawLine(IPen? pen, Point p1, Point p2) => inner.DrawLine(pen, p1, p2);
        public void DrawGeometry(IBrush? brush, IPen? pen, IGeometryImpl geometry) => inner.DrawGeometry(brush, pen, geometry);
        public void DrawRectangle(IBrush? brush, IPen? pen, RoundedRect rect, BoxShadows boxShadows = default)
        {
            if (pen is null && !rect.IsRounded && boxShadows.Count == 0)
            {
                Straight(rect.Rect, out var edges);
                rect = new RoundedRect(edges);
            }
            inner.DrawRectangle(brush, pen, rect, boxShadows);
        }
        public void DrawRectangle(IExperimentalAcrylicMaterial material, RoundedRect rect) => (inner as IDrawingContextWithAcrylicLikeSupport)?.DrawRectangle(material, rect);
        public void DrawRegion(IBrush? brush, IPen? pen, IPlatformRenderInterfaceRegion region) => inner.DrawRegion(brush, pen, region);
        public void DrawEllipse(IBrush? brush, IPen? pen, Rect rect) => inner.DrawEllipse(brush, pen, rect);
        public void PushClip(Rect clip)
        {
            // A clip with corners, round or not, is the one Skia draws soft.
            if (Straight(clip, out var edges)) inner.PushClip(edges);
            else inner.PushClip(new RoundedRect(edges));
        }

        /// <summary>WPF divides a pixel into eighths each way and takes the ones that start inside a shape. That is how strong an edge between
        /// two pixels is drawn.</summary>
        /// <returns>Whether all edges are whole pixels.</returns>
        private bool Straight(Rect rect, out Rect edges)
        {
            edges = rect;
            var at = inner.Transform;
            if (at.M12 != 0 || at.M21 != 0 || at.M11 <= 0 || at.M22 <= 0 || !double.IsFinite(rect.Width + rect.Height)) return false;
            double x = Eighth(rect.X * at.M11 + at.M31), y = Eighth(rect.Y * at.M22 + at.M32), r = Eighth(rect.Right * at.M11 + at.M31), b = Eighth(rect.Bottom * at.M22 + at.M32);
            edges = new Rect(new Point((x - at.M31) / at.M11, (y - at.M32) / at.M22), new Point((r - at.M31) / at.M11, (b - at.M32) / at.M22));
            return x == Math.Floor(x) && y == Math.Floor(y) && r == Math.Floor(r) && b == Math.Floor(b);

            static double Eighth(double edge) => Math.Ceiling(Math.Round(edge * 128) / 16) / 8;
        }
        public void PushClip(RoundedRect clip) => inner.PushClip(clip);
        public void PushClip(IPlatformRenderInterfaceRegion region) => inner.PushClip(region);
        public void PopClip() => inner.PopClip();
        public void PushLayer(Rect bounds) => inner.PushLayer(bounds);
        public void PopLayer() => inner.PopLayer();
        public void PushOpacity(double opacity, Rect? bounds) => inner.PushOpacity(opacity, bounds);
        public void PopOpacity() => inner.PopOpacity();
        public void PushOpacityMask(IBrush mask, Rect bounds) => inner.PushOpacityMask(mask, bounds);
        public void PopOpacityMask() => inner.PopOpacityMask();
        public void PushGeometryClip(IGeometryImpl clip) => inner.PushGeometryClip(clip);
        public void PopGeometryClip() => inner.PopGeometryClip();
        public void PushRenderOptions(RenderOptions renderOptions) => inner.PushRenderOptions(renderOptions);
        public void PopRenderOptions() => inner.PopRenderOptions();
        public void PushEffect(Rect? clipRect, IEffect effect) => (inner as IDrawingContextImplWithEffects)?.PushEffect(clipRect, effect);
        public void PopEffect() => (inner as IDrawingContextImplWithEffects)?.PopEffect();
        public object? GetFeature(Type t) => inner.GetFeature(t);
        public void Dispose() => inner.Dispose();
    }

    // ── the rest is handed on ────────────────────────────────────────────────
    public bool SupportsIndividualRoundRects => inner.SupportsIndividualRoundRects;
    public AlphaFormat DefaultAlphaFormat => inner.DefaultAlphaFormat;
    public PixelFormat DefaultPixelFormat => inner.DefaultPixelFormat;
    public bool SupportsRegions => inner.SupportsRegions;
    public IGeometryImpl CreateEllipseGeometry(Rect rect) => inner.CreateEllipseGeometry(rect);
    public IGeometryImpl CreateLineGeometry(Point p1, Point p2) => inner.CreateLineGeometry(p1, p2);
    public IGeometryImpl CreateRectangleGeometry(Rect rect) => inner.CreateRectangleGeometry(rect);
    public IStreamGeometryImpl CreateStreamGeometry() => inner.CreateStreamGeometry();
    public IGeometryImpl CreateGeometryGroup(FillRule fillRule, IReadOnlyList<IGeometryImpl> children) => inner.CreateGeometryGroup(fillRule, children);
    public IGeometryImpl CreateCombinedGeometry(GeometryCombineMode combineMode, IGeometryImpl g1, IGeometryImpl g2) => inner.CreateCombinedGeometry(combineMode, g1, g2);
    public IGeometryImpl BuildGlyphRunGeometry(GlyphRun glyphRun) => inner.BuildGlyphRunGeometry(glyphRun);
    public IRenderTargetBitmapImpl CreateRenderTargetBitmap(PixelSize size, Vector dpi) => inner.CreateRenderTargetBitmap(size, dpi);
    public IWriteableBitmapImpl CreateWriteableBitmap(PixelSize size, Vector dpi, PixelFormat format, AlphaFormat alphaFormat) => inner.CreateWriteableBitmap(size, dpi, format, alphaFormat);
    public IBitmapImpl LoadBitmap(string fileName) => inner.LoadBitmap(fileName);
    public IBitmapImpl LoadBitmap(Stream stream) => inner.LoadBitmap(stream);
    public IBitmapImpl LoadBitmap(PixelFormat format, AlphaFormat alphaFormat, nint data, PixelSize size, Vector dpi, int stride) => inner.LoadBitmap(format, alphaFormat, data, size, dpi, stride);
    public IWriteableBitmapImpl LoadWriteableBitmapToWidth(Stream stream, int width, BitmapInterpolationMode interpolationMode) => inner.LoadWriteableBitmapToWidth(stream, width, interpolationMode);
    public IWriteableBitmapImpl LoadWriteableBitmapToHeight(Stream stream, int height, BitmapInterpolationMode interpolationMode) => inner.LoadWriteableBitmapToHeight(stream, height, interpolationMode);
    public IWriteableBitmapImpl LoadWriteableBitmap(string fileName) => inner.LoadWriteableBitmap(fileName);
    public IWriteableBitmapImpl LoadWriteableBitmap(Stream stream) => inner.LoadWriteableBitmap(stream);
    public IBitmapImpl LoadBitmapToWidth(Stream stream, int width, BitmapInterpolationMode interpolationMode) => inner.LoadBitmapToWidth(stream, width, interpolationMode);
    public IBitmapImpl LoadBitmapToHeight(Stream stream, int height, BitmapInterpolationMode interpolationMode) => inner.LoadBitmapToHeight(stream, height, interpolationMode);
    public IBitmapImpl ResizeBitmap(IBitmapImpl bitmapImpl, PixelSize destinationSize, BitmapInterpolationMode interpolationMode) => inner.ResizeBitmap(bitmapImpl, destinationSize, interpolationMode);
    public bool IsSupportedBitmapPixelFormat(PixelFormat format) => inner.IsSupportedBitmapPixelFormat(format);
    public IPlatformRenderInterfaceRegion CreateRegion() => inner.CreateRegion();
}
