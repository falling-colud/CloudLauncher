// A description page that scrolls: the wheel glides as in a browser, the keyboard moves it, and links go to whoever shows the page.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using CloudLauncher.Shared;

namespace CloudLauncher.Html;

internal class HtmlView : Decorator
{
    /// <summary>What a browser scrolls for one notch of the wheel, and for an arrow key.</summary>
    private const double Notch = 100, Step = 40;

    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private double _goal;
    private TimeSpan? _last;
    private bool _gliding;

    public HtmlSurface Surface { get; }

    public HtmlView() : this(new HtmlSurface()) { }

    protected HtmlView(HtmlSurface surface)
    {
        Surface = surface;
        _scroll.Content = surface;
        Child = _scroll;
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Bubble, handledEventsToo: false);
        surface.AddHandler(KeyDownEvent, OnScrollKey, RoutingStrategies.Bubble, handledEventsToo: false);
    }

    /// <summary>Shows a whole document, from its top.</summary>
    public void Load(string html, bool runnable = false)
    {
        var page = new HtmlPage(html);
        if (runnable) page.MakeCommandsRun();
        _gliding = false;
        Surface.Page = page;
        _scroll.Offset = default;
    }

    public static string DocumentOf(string? content, bool isMarkdown, bool runnable) => string.IsNullOrWhiteSpace(content)
        ? PackText.WrapHtmlDocument("<p><em>No description.</em></p>", legacyIe: false)
        : PackText.WrapHtmlDocument(PackText.PrepareDescriptionHtml(content, isMarkdown, runnable), runnableCommands: runnable, legacyIe: false);

    /// <summary>Goes to the element a link within the page names.</summary>
    public void ScrollTo(string id)
    {
        if (Surface.TopOf(Uri.UnescapeDataString(id)) is { } top) { _gliding = false; _scroll.Offset = new Vector(0, Clamp(top)); }
        else if (id.Length == 0 || id == "top") { _gliding = false; _scroll.Offset = default; }
    }

    private double Clamp(double y) => Math.Clamp(y, 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height));

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        Glide(-e.Delta.Y * Notch);
        // The page keeps the wheel to itself, also at its end.
        e.Handled = true;
    }

    private void OnScrollKey(object? sender, KeyEventArgs e)
    {
        var page = _scroll.Viewport.Height * 0.875;
        var by = (e.Key, e.KeyModifiers) switch
        {
            (Key.Down, KeyModifiers.None) => Step, (Key.Up, KeyModifiers.None) => -Step,
            (Key.PageDown or Key.Space, KeyModifiers.None) => page, (Key.PageUp, KeyModifiers.None) or (Key.Space, KeyModifiers.Shift) => -page,
            (Key.End, KeyModifiers.None or KeyModifiers.Control) => double.MaxValue, (Key.Home, KeyModifiers.None or KeyModifiers.Control) => -double.MaxValue, _ => 0,
        };
        if (by == 0) return;
        Glide(by);
        e.Handled = true;
    }

    private void Glide(double by)
    {
        if (by == 0) return;
        _goal = Clamp((_gliding ? _goal : _scroll.Offset.Y) + by);
        if (_gliding || TopLevel.GetTopLevel(this) is not { } top) return;
        (_gliding, _last) = (true, null);
        top.RequestAnimationFrame(Frame);
    }

    private void Frame(TimeSpan now)
    {
        if (!_gliding) return;
        var passed = _last is { } before ? (now - before).TotalMilliseconds : 16;
        _last = now;
        _goal = Clamp(_goal);
        var left = _goal - _scroll.Offset.Y;
        var next = Math.Abs(left) < 0.75 ? _goal : _scroll.Offset.Y + left * (1 - Math.Exp(-passed / 42));
        _scroll.Offset = new Vector(0, next);
        if (next == _goal || TopLevel.GetTopLevel(this) is not { } top) { _gliding = false; return; }
        top.RequestAnimationFrame(Frame);
    }
}
