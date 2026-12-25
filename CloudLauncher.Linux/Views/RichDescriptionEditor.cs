using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Html;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>The description on an instance's Overview: shown as a page, or written as Markdown.</summary>
public sealed class RichDescriptionEditor : System.Windows.Controls.UserControl, IDisposable
{
    private readonly HtmlView _view = new();
    private readonly TextBox _text = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = Wpf.WpfFonts.Mono, FontSize = 14, BorderThickness = default, Padding = new Thickness(20, 18) };
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private PackText.HtmlPalette? _palette;
    private string? _content;
    private bool _isMarkdown, _disposed;
    private RichDescriptionOptions? _options;
    private Action? _onChanged;
    private string _shown = "";

    /// <summary>True while the control is showing the editor rather than the rendered description.</summary>
    public bool IsEditing { get; private set; }

    public RichDescriptionEditor()
    {
        _view.Surface.LinkClicked += address => RichDescriptionView.Follow(_view, address, _options);
        _settle.Tick += (_, _) => { _settle.Stop(); _onChanged?.Invoke(); };
        _text.TextChanged += (_, _) => { if (IsEditing && _text.Text != _shown) { _settle.Stop(); _settle.Start(); } };
        ShowViewer(null, false);
    }

    public void ShowEditor(string? content, bool isMarkdown, Action? onChanged = null)
    {
        (_content, _isMarkdown, _onChanged, IsEditing) = (content, isMarkdown, onChanged, true);
        _settle.Stop();
        _shown = string.IsNullOrWhiteSpace(content) ? "" : isMarkdown || !PackText.LooksLikeHtml(content) ? content
            : PackText.DescriptionHtmlToMarkdown(PackText.NormalizeEditorHtmlForSave(PackText.SanitizeDescriptionHtml(content) ?? content));
        _text.Text = _shown;
        Content = _text;
        Paint();
    }

    public void ShowViewer(string? content, bool isMarkdown, RichDescriptionOptions? options = null)
    {
        (_content, _isMarkdown, _options, _onChanged, IsEditing) = (content, isMarkdown, options, null, false);
        _settle.Stop();
        var runnable = options?.EnableCommandRun == true;
        _view.Load(HtmlView.DocumentOf(content, isMarkdown, runnable), runnable);
        Content = _view;
        Paint();
    }

    /// <summary>The description as written, ready to save. What was opened and left alone goes back as it came.</summary>
    public bool TryGetHtml(out string html)
    {
        var text = _text.Text ?? "";
        html = text == _shown && !_isMarkdown && _content is not null && PackText.LooksLikeHtml(_content) ? PackText.NormalizeEditorHtmlForSave(PackText.SanitizeDescriptionHtml(_content) ?? _content)
            : PackText.NormalizeEditorHtmlForSave(PackText.MarkdownLiteToHtml(text));
        return IsEditing && text.Length > 0;
    }

    private void Paint()
    {
        _palette = PackText.HtmlPalette.Current;
        Background = new SolidColorBrush(Color.Parse(_palette.Background));
        _text.Background = Background;
        _text.Foreground = new SolidColorBrush(Color.Parse(_palette.TextSoft));
    }

    private void OnThemeChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed || _palette == PackText.HtmlPalette.Current) return;
        if (IsEditing) Paint();
        else ShowViewer(_content, _isMarkdown, _options);
    });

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
