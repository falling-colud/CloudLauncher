using Avalonia;
using Avalonia.Threading;
using CloudLauncher.Html;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>Shows a mod's, pack's or world's description. Windows gives the page to a web view; here the launcher lays the same
/// page out and draws it itself (Html/), so nothing needs to be installed for it.</summary>
public sealed class RichDescriptionView : System.Windows.Controls.UserControl, IDisposable
{
    private readonly HtmlView _view = new();
    private PackText.HtmlPalette? _palette;
    private string? _content;
    private bool _isMarkdown, _disposed;
    private RichDescriptionOptions? _options;

    public RichDescriptionView()
    {
        Content = _view;
        _view.Surface.LinkClicked += address => Follow(_view, address, _options);
        Render();
    }

    /// <summary>Render a description (HTML or markdown) into the view.</summary>
    public void Show(string? content, bool isMarkdown = false, RichDescriptionOptions? options = null)
    {
        (_content, _isMarkdown, _options) = (content, isMarkdown, options);
        Render();
    }

    private void Render()
    {
        if (_disposed) return;
        _palette = PackText.HtmlPalette.Current;
        var runnable = _options?.EnableCommandRun == true;
        _view.Load(HtmlView.DocumentOf(_content, _isMarkdown, runnable), runnable);
        Background = Flow.BrushOf(_view.Surface.Page!.Background);
    }

    /// <summary>A command is run by whoever shows the description, a link opens in the browser, and one within the page scrolls to it.</summary>
    internal static void Follow(HtmlView view, string address, RichDescriptionOptions? options)
    {
        if (address.StartsWith('#')) { view.ScrollTo(address[1..]); return; }
        if (PackText.TryParseCommandRunUri(address, out var command))
        {
            if (options?.EnableCommandRun == true) options.OnCommandRun?.Invoke(command);
            return;
        }
        SafeLaunch.OpenUrl(address);
    }

    // The colours are part of the page, so a new theme means a new page.
    private void OnThemeChanged() => Dispatcher.UIThread.Post(() => { if (_palette != PackText.HtmlPalette.Current) Render(); });

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ThemeService.Changed -= OnThemeChanged;
        ThemeService.Changed += OnThemeChanged;
        OnThemeChanged();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ThemeService.Changed -= OnThemeChanged;
    }

    public void Dispose()
    {
        _disposed = true;
        ThemeService.Changed -= OnThemeChanged;
    }
}
