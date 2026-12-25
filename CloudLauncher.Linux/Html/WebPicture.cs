// The pictures of a description: fetched once, shared by everything that shows them, moving if they move. PNG, JPEG, GIF and WebP
// come from Skia, SVG (most badges) from SvgPicture.
using System.Net.Http;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CloudLauncher.Services;
using SkiaSharp;

namespace CloudLauncher.Html;

internal sealed class WebPicture
{
    private const int LargestDownload = 48 << 20;
    /// <summary>Wider than any description is shown: a bigger picture only costs memory.</summary>
    private const int WidestDecode = 2000;

    private static readonly HttpClient Http = MakeHttp();
    private static readonly SemaphoreSlim Slots = new(6);
    private static readonly Dictionary<string, WeakReference<WebPicture>> Known = new(StringComparer.Ordinal);
    /// <summary>The last ones shown stay in memory, so going back to a page does not fetch them again.</summary>
    private static readonly LinkedList<WebPicture> Recent = new();

    private static HttpClient MakeHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40), MaxResponseContentBufferSize = LargestDownload };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Mozilla/5.0 (X11; Linux x86_64) CloudLauncher/{AppVersion.CurrentString}");
        http.DefaultRequestHeaders.Accept.ParseAdd("image/webp,image/png,image/svg+xml,image/*;q=0.8,*/*;q=0.5");
        return http;
    }

    /// <summary>Raised on the UI thread when the picture has arrived, or will not, or shows its next frame.</summary>
    public event Action<WebPicture>? Changed;

    /// <summary>In pixels; nothing until it is here.</summary>
    public Size Size { get; private set; }
    public bool Failed { get; private set; }
    /// <summary>Whether a page has made room for it since it arrived.</summary>
    public bool Placed { get; set; }
    /// <summary>A drawing with a shape but no size of its own: it fills the width it is given.</summary>
    public bool Stretches { get; private set; }

    private Bitmap? _still;
    private SvgPicture? _drawing;
    private Movie? _movie;

    /// <summary>The picture at an address, or null when it is none the page may load.</summary>
    public static WebPicture? For(string? address)
    {
        address = address?.Trim();
        if (string.IsNullOrEmpty(address)) return null;
        if (address.StartsWith("//", StringComparison.Ordinal)) address = "https:" + address;
        var inline = address.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase);
        if (!inline && !(Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")) return null;
        if (Known.TryGetValue(address, out var weak) && weak.TryGetTarget(out var known)) { known.Touch(); return known; }
        var picture = new WebPicture();
        Known[address] = new WeakReference<WebPicture>(picture);
        picture.Touch();
        _ = picture.Load(address, inline);
        return picture;
    }

    private void Touch()
    {
        if (Recent.First?.Value == this) return;
        Recent.Remove(this);
        Recent.AddFirst(this);
        if (Recent.Count > 80) Recent.RemoveLast();
        if (Known.Count <= 600) return;
        foreach (var gone in Known.Where(k => !k.Value.TryGetTarget(out _)).Select(k => k.Key).ToArray()) Known.Remove(gone);
    }

    private async Task Load(string address, bool inline)
    {
        try
        {
            if (inline) await Task.Run(() => Decode(BytesOf(address)));
            else
            {
                await Slots.WaitAsync();
                try { await Task.Run(async () => Decode(await Http.GetByteArrayAsync(address))); }
                finally { Slots.Release(); }
            }
        }
        catch (Exception ex)
        {
            Failed = true;
            AppLog.Log("description", $"A picture did not load ({(inline ? "embedded" : new Uri(address).Host)}): {ex.Message}");
        }
        Dispatcher.UIThread.Post(() => Changed?.Invoke(this));
    }

    private static byte[] BytesOf(string data)
    {
        var comma = data.IndexOf(',');
        if (comma < 0) throw new FormatException("no data");
        return data[..comma].Contains(";base64", StringComparison.OrdinalIgnoreCase)
            ? Convert.FromBase64String(Uri.UnescapeDataString(data[(comma + 1)..]).Replace(" ", "").Replace("\n", "").Replace("\r", ""))
            : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(data[(comma + 1)..]));
    }

    private void Decode(byte[] bytes)
    {
        if (SvgPicture.Looks(bytes))
        {
            var drawing = SvgPicture.Parse(bytes);
            (_drawing, Size, Stretches) = (drawing, drawing.Size, drawing.Stretches);
            return;
        }
        using (var probe = SKCodec.Create(new SKMemoryStream(bytes)) ?? throw new InvalidDataException("not a picture"))
        {
            var size = new Size(probe.Info.Width, probe.Info.Height);
            if (probe.FrameCount > 1) _movie = new Movie(this, bytes);
            else
            {
                using var stream = new MemoryStream(bytes);
                _still = size.Width > WidestDecode ? Bitmap.DecodeToWidth(stream, WidestDecode) : new Bitmap(stream);
            }
            Size = size;
        }
    }

    public void Draw(DrawingContext g, Rect rect)
    {
        if (_drawing is not null) { _drawing.Draw(g, rect); return; }
        if ((_movie?.Frame ?? _still) is { } bitmap) g.DrawImage(bitmap, new Rect(bitmap.Size), rect);
    }

    /// <summary>Tells a moving picture that someone is looking at it, or no longer is.</summary>
    public void Watched(bool now) => _movie?.Watched(now);

    /// <summary>An animated picture. Frames are decoded one at a time, just before they are shown, and only while it is on screen.</summary>
    private sealed class Movie
    {
        private readonly WebPicture _owner;
        private readonly SKCodec _codec;
        private readonly SKImageInfo _info;
        private readonly SKCodecFrameInfo[] _frames;
        /// <summary>The last frame others may build on, and which one it is.</summary>
        private readonly byte[] _base, _work;
        private int _baseFrame = -1, _next, _watchers;
        private bool _decoding;
        private readonly WriteableBitmap[] _pages;
        private int _page;
        private DispatcherTimer? _clock;

        public Movie(WebPicture owner, byte[] bytes)
        {
            _owner = owner;
            _codec = SKCodec.Create(new SKMemoryStream(bytes));
            _frames = _codec.FrameInfo;
            _info = new SKImageInfo(_codec.Info.Width, _codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            _base = new byte[_info.BytesSize];
            _work = new byte[_info.BytesSize];
            _pages = [Blank(), Blank()];
            Advance();
            _page = 1 - _page;
        }

        private WriteableBitmap Blank() => new(new PixelSize(_info.Width, _info.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

        public Bitmap Frame => _pages[_page];

        public void Watched(bool now)
        {
            _watchers += now ? 1 : -1;
            if (_watchers > 0 && _clock is null)
            {
                _clock = new DispatcherTimer(DispatcherPriority.Background) { Interval = Hold(0) };
                _clock.Tick += (_, _) => Step();
                _clock.Start();
            }
            else if (_watchers <= 0) { _clock?.Stop(); _clock = null; }
        }

        /// <summary>Browsers show a frame that asks for next to no time for a tenth of a second.</summary>
        private TimeSpan Hold(int frame) => TimeSpan.FromMilliseconds(_frames[frame].Duration is var ms && ms <= 10 ? 100 : ms);

        private async void Step()
        {
            if (_decoding) return;
            _decoding = true;
            var shown = _next;
            try { await Task.Run(Advance); }
            catch (Exception ex) { AppLog.Log("description", "A moving picture stopped: " + ex.Message); _clock?.Stop(); return; }
            finally { _decoding = false; }
            _page = 1 - _page;
            if (_clock is not null) _clock.Interval = Hold(shown);
            _owner.Changed?.Invoke(_owner);
        }

        /// <summary>Decodes the next frame into the page that is not on show.</summary>
        private void Advance()
        {
            var i = _next;
            _next = (i + 1) % _frames.Length;
            var needs = _frames[i].RequiredFrame;
            var prior = needs >= 0 && _baseFrame >= needs && _baseFrame < i ? _baseFrame : -1;
            if (prior >= 0) Buffer.BlockCopy(_base, 0, _work, 0, _work.Length);
            else Array.Clear(_work);
            var pin = GCHandle.Alloc(_work, GCHandleType.Pinned);
            try
            {
                var result = _codec.GetPixels(_info, pin.AddrOfPinnedObject(), new SKCodecOptions(i, prior));
                if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput or SKCodecResult.ErrorInInput)) throw new InvalidDataException(result.ToString());
            }
            finally { pin.Free(); }
            if (_frames[i].DisposalMethod != SKCodecAnimationDisposalMethod.RestorePrevious)
            {
                Buffer.BlockCopy(_work, 0, _base, 0, _work.Length);
                _baseFrame = i;
            }
            using var page = _pages[1 - _page].Lock();
            for (var y = 0; y < _info.Height; y++) Marshal.Copy(_work, y * _info.RowBytes, page.Address + y * page.RowBytes, _info.RowBytes);
        }
    }
}
