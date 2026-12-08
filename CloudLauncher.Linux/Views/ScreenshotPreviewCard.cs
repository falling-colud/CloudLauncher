using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>
/// Full-size viewer for one picture, as a card over the page (the Windows launcher's
/// ScreenshotPreviewWindow): the instance's Screenshots tab, a pack's gallery. It gets the whole set, so
/// the arrow keys step through it without going back to the grid. A local file also gets clipboard, copy
/// and folder actions; a web address gets Open in Browser.
/// </summary>
public sealed class ScreenshotPreviewCard : Border
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly List<(string Url, string Title)> _items = new();
    private readonly TaskCompletionSource<bool> _done = new();
    private readonly TextBlock _title = new();
    private readonly TextBlock _hint = new();
    private readonly TextBlock _where = new();
    private readonly TextBlock _status = new();
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly Button _previous = new() { Content = "" };
    private readonly Button _next = new() { Content = "" };
    private readonly Button _copy = new() { Content = "Copy Image" };
    private readonly Button _save = new() { Content = "Save a Copy..." };
    private readonly Button _external = new();
    private int _index;
    private int _loadStamp;

    /// <summary>Shows the card over the page and returns when it is closed.</summary>
    public static Task ShowAsync(IReadOnlyList<(string Url, string Title)> items, int index = 0)
    {
        if (items.Count == 0 || string.IsNullOrWhiteSpace(items[Math.Clamp(index, 0, items.Count - 1)].Url))
            return Task.CompletedTask;
        var card = new ScreenshotPreviewCard(items, index);
        return MainWindow.Current.ShowCardAsync(card, card._done.Task, () => card._done.TrySetResult(true));
    }

    private ScreenshotPreviewCard(IReadOnlyList<(string Url, string Title)> items, int index)
    {
        _items.AddRange(items);
        _index = index >= 0 && index < items.Count ? index : 0;
        Classes.Add("dialog");
        Focusable = true;
        var window = MainWindow.Current.Bounds;
        var width = Math.Clamp(window.Width * 0.88, 520, 1120);
        Width = width;
        var imageHeight = Math.Clamp(window.Height - 250, 220, 760);

        _title.Classes.Add("h2");
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _hint.Classes.Add("caption");
        _hint.Margin = new Thickness(0, 3, 0, 0);
        _where.Classes.Add("caption");
        _where.VerticalAlignment = VerticalAlignment.Center;
        _where.TextTrimming = TextTrimming.CharacterEllipsis;
        _status.Classes.Add("muted");
        _status.TextWrapping = TextWrapping.Wrap;
        _status.TextAlignment = TextAlignment.Center;
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.MaxWidth = 520;

        _previous.Classes.Add("icon");
        _next.Classes.Add("icon");
        ToolTip.SetTip(_previous, "Previous screenshot (Left arrow)");
        ToolTip.SetTip(_next, "Next screenshot (Right arrow)");
        _previous.Click += (_, _) => Step(-1);
        _next.Click += (_, _) => Step(1);
        var close = new Button { Content = "Close", MinWidth = 78 };
        close.Click += (_, _) => _done.TrySetResult(true);

        var arrows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
            Children = { _previous, _next } };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
            Children = { arrows, close } };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(right, Dock.Right);
        head.Children.Add(right);
        head.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 14, 0), Children = { _title, _hint } });

        var well = new Border
        {
            Background = Res("Surface0Brush"),
            BorderBrush = Res("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Height = imageHeight,
            Child = new Panel { Children = { _image, _status } }
        };

        _copy.Click += async (_, _) => await CopyImageAsync();
        _save.Click += async (_, _) => await SaveCopyAsync();
        _external.Click += (_, _) => OpenExternally();
        ToolTip.SetTip(_copy, "Put the picture on the clipboard, ready to paste");
        ToolTip.SetTip(_save, "Write a copy of this image somewhere else");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(12, 0, 0, 0),
            Children = { _copy, _save, _external } };
        var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Right);
        foot.Children.Add(actions);
        foot.Children.Add(_where);

        Child = new StackPanel { Children = { head, well, foot } };
        KeyDown += OnKeyDown;
        ApplyCurrent();
    }

    private IBrush Res(string key) =>
        Application.Current is { } app && app.TryFindResource(key, app.ActualThemeVariant, out var v) && v is IBrush b
            ? b : Brushes.Gray;

    private string CurrentUrl => _items[_index].Url;

    /// <summary>The local file behind the current image, or null for a web address. The file actions
    /// are gated on this.</summary>
    private string? CurrentFilePath =>
        !CurrentUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) && File.Exists(CurrentUrl) ? CurrentUrl : null;

    private void ApplyCurrent()
    {
        var (url, title) = _items[_index];
        var shown = string.IsNullOrWhiteSpace(title) ? "Screenshot" : title.Trim();
        _title.Text = shown;
        _where.Text = CurrentFilePath ?? url;
        _status.Text = "";
        var siblings = _items.Count > 1;
        _previous.IsVisible = _next.IsVisible = siblings;
        _previous.IsEnabled = _index > 0;
        _next.IsEnabled = _index < _items.Count - 1;
        _hint.Text = siblings
            ? $"{_index + 1} of {_items.Count} · arrow keys to step through · Esc to close"
            : "Press Esc or click outside the image to close.";
        var local = CurrentFilePath is not null;
        _copy.IsEnabled = local;
        _save.IsEnabled = local;
        // A web browser is no use for a local picture, so a local file gets its folder instead.
        _external.Content = local ? "Show in Folder" : "Open in Browser";
        ToolTip.SetTip(_external, local ? "Open the containing folder" : "Open this image in your browser");
        _ = LoadImageAsync();
    }

    private async Task LoadImageAsync()
    {
        var stamp = ++_loadStamp;
        var url = CurrentUrl;
        var local = CurrentFilePath;
        _status.Text = "Loading...";
        try
        {
            var bitmap = await Task.Run(async () =>
            {
                if (local is not null)
                {
                    // Read at once and close the file, so no handle is left to block a delete or rename.
                    return new Bitmap(new MemoryStream(await File.ReadAllBytesAsync(local)));
                }
                if (!SafeLaunch.IsWebUrl(url, out _)) throw new InvalidOperationException("this is not a picture address");
                return new Bitmap(new MemoryStream(await Http.GetByteArrayAsync(url)));
            });
            if (stamp != _loadStamp) { bitmap.Dispose(); return; }
            var old = _image.Source as Bitmap;
            _image.Source = bitmap;
            old?.Dispose();
            _status.Text = "";
        }
        catch (Exception ex)
        {
            if (stamp != _loadStamp) return;
            _image.Source = null;
            _status.Text = "Couldn't load screenshot: " + ex.Message;
        }
    }

    private void Step(int delta)
    {
        var next = _index + delta;
        if (next < 0 || next >= _items.Count) return;
        _index = next;
        ApplyCurrent();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left or Key.Up or Key.PageUp:
                Step(-1);
                break;
            case Key.Right or Key.Down or Key.PageDown or Key.Space:
                Step(1);
                break;
            case Key.Home when _items.Count > 1:
                _index = 0;
                ApplyCurrent();
                break;
            case Key.End when _items.Count > 1:
                _index = _items.Count - 1;
                ApplyCurrent();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private async Task CopyImageAsync()
    {
        try
        {
            if (CurrentFilePath is not { } path) return;
            await InstanceTabHelp.CopyImageFileAsync(this, path);
            _status.Text = "";
            InstanceTabHelp.Say($"Copied {Path.GetFileName(path)} to the clipboard.");
        }
        catch (Exception ex)
        {
            _status.Text = "Couldn't load screenshot: " + ex.Message;
        }
    }

    private async Task SaveCopyAsync()
    {
        try
        {
            if (CurrentFilePath is not { } path) return;
            var extension = Path.GetExtension(path);
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save a Copy",
                SuggestedFileName = Path.GetFileName(path),
                DefaultExtension = extension.TrimStart('.'),
                FileTypeChoices =
                [
                    new FilePickerFileType("Image") { Patterns = [$"*{extension}"] },
                    FilePickerFileTypes.All
                ]
            });
            if (file?.TryGetLocalPath() is not { } target) return;
            File.Copy(path, target, overwrite: true);
            _where.Text = "Saved a copy to " + target;
        }
        catch (Exception ex)
        {
            _status.Text = "Couldn't load screenshot: " + ex.Message;
        }
    }

    private void OpenExternally()
    {
        if (CurrentFilePath is { } path)
        {
            if (!SafeLaunch.RevealFile(path)) _status.Text = "Couldn't show this file in the folder.";
            return;
        }
        // Gallery URLs come from store listings or other people's uploads, so only web links are opened.
        if (!SafeLaunch.OpenUrl(CurrentUrl)) _status.Text = "Couldn't open this image in your browser.";
    }
}
