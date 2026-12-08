using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;
using static CloudLauncher.Views.ContentLibraryUi;
using Entry = CloudLauncher.Services.ConfigHubService.Entry;

namespace CloudLauncher.Views;

/// <summary>How big the config cards are: the Windows card's size, kept inside the window.</summary>
internal static class ConfigCardSize
{
    public static (double Width, double Height) For(double wantedWidth, double wantedHeight)
    {
        var bounds = MainWindow.Current.Bounds;
        return (Math.Clamp(bounds.Width - 120, 560, wantedWidth), Math.Clamp(bounds.Height - 120, 360, wantedHeight));
    }
}

/// <summary>
/// The launcher's text editor for one config or script, as a card (the Windows launcher's file editor
/// window, for one file): Save, Revert, a line and column readout, and a question before anything unsaved
/// is thrown away. Saves go back in the file's own encoding, byte order mark and line endings, through a
/// temporary file, and the edit tracker is told first so the save shows as an edit.
/// </summary>
internal sealed class ConfigEditorCard : UserControl
{
    private readonly Entry _entry;
    private readonly TaskCompletionSource<bool> _done = new();
    private readonly TextBox _editor = new();
    private readonly Button _save = new() { Content = "Save", MinWidth = 90 };
    private readonly Button _revert = new() { Content = "Revert", MinWidth = 90 };
    private readonly TextBlock _dirtyDot = new() { Text = "●", FontSize = 10, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _cursor = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _syntax = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 14, 0) };

    private TextFileService.TextFile? _original;
    private bool _loading;
    private bool _savedAny;
    private bool _closing;

    private ConfigEditorCard(Entry entry)
    {
        _entry = entry;
        var (width, height) = ConfigCardSize.For(940, 660);
        Width = width;
        Height = height;

        var title = new TextBlock { Text = entry.FileName, TextTrimming = TextTrimming.CharacterEllipsis };
        title.Classes.Add("h2");
        var path = new TextBlock { Text = $"{entry.PackName}  ·  {entry.RelativePath}", TextWrapping = TextWrapping.Wrap,
            Margin = new(0, 2, 0, 0) };
        path.Classes.Add("caption");
        Res(path, TextBlock.ForegroundProperty, "TextTertiaryBrush");

        _save.Classes.Add("primary");
        _save.IsEnabled = false;
        _save.Click += async (_, _) => await SaveAsync();
        _revert.Click += (_, _) => _ = ReloadAsync(quiet: false);
        var show = new Button { Content = "" };
        show.Classes.Add("icon");
        show.Classes.Add("ghost");
        ToolTip.SetTip(show, "Show in Folder");
        show.Click += (_, _) =>
        {
            if (!SafeLaunch.RevealFile(entry.FullPath)) SetStatus("The folder could not be opened at that file.", true);
        };
        var close = new Button { Content = "Close", MinWidth = 90 };
        close.Click += async (_, _) => await TryCloseAsync();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { show, _revert, _save, close }
        };
        var head = new DockPanel { Margin = new(0, 0, 0, 12) };
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        head.Children.Add(new StackPanel { Children = { title, path }, Margin = new(0, 0, 12, 0) });

        // Editing while the game runs is allowed, but the game rewrites its configs on exit.
        var running = false;
        try { running = App.State.Instances.GetStatus(entry.PackId) != MinecraftInstanceStatus.Idle; } catch { }
        var banner = new Border { IsVisible = running, Padding = new(12, 9), CornerRadius = new(4), Margin = new(0, 0, 0, 10),
            BorderThickness = new(1) };
        Res(banner, Border.BackgroundProperty, "Surface3Brush");
        Res(banner, Border.BorderBrushProperty, "WarningBrush");
        var bannerText = new TextBlock
        {
            Text = "This instance is running. Minecraft read its configs at startup and writes them back when it " +
                   "exits, so an edit made now is likely to be overwritten.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12
        };
        banner.Child = bannerText;

        _editor.AcceptsReturn = true;
        _editor.AcceptsTab = true;
        _editor.TextWrapping = TextWrapping.NoWrap;
        _editor.FontFamily = InstancePage.MonoFont;
        _editor.FontSize = 12;
        _editor.Padding = new(12, 10);
        _editor.BorderThickness = new(0);
        _editor.CornerRadius = new(0);
        ScrollViewer.SetHorizontalScrollBarVisibility(_editor, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_editor, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        Res(_editor, TextBox.BackgroundProperty, "Surface1Brush");
        _editor.TextChanged += (_, _) => { if (!_loading) UpdateDirty(); };
        _editor.PropertyChanged += (_, e) => { if (e.Property == TextBox.CaretIndexProperty) UpdateCursor(); };
        var well = new Border { Child = _editor, BorderThickness = new(1), CornerRadius = new(4), ClipToBounds = true };
        Res(well, Border.BorderBrushProperty, "BorderSubtleBrush");

        _status.Classes.Add("caption");
        _cursor.Classes.Add("caption");
        _syntax.Classes.Add("caption");
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _syntax, _dirtyDot, _cursor } };
        var foot = new DockPanel { Margin = new(0, 10, 0, 0) };
        DockPanel.SetDock(right, Dock.Right);
        foot.Children.Add(right);
        foot.Children.Add(_status);

        var layout = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(banner, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        layout.Children.Add(head);
        layout.Children.Add(banner);
        layout.Children.Add(foot);
        layout.Children.Add(well);
        var dialog = new Border { Child = layout, Width = Width, Height = Height };
        dialog.Classes.Add("dialog");
        Content = dialog;

        _syntax.Text = TextFileService.SyntaxLabel(TextFileService.DetectSyntax(entry.FullPath));
        SetStatus("Reading the file...", false);
    }

    /// <summary>Opens the editor over the page and waits for it to close. True when something was saved.</summary>
    public static async Task<bool> ShowAsync(Entry entry)
    {
        if (TextFileService.WhyNotEditable(entry.FullPath) is { } why)
        {
            await MainWindow.Current.AlertAsync("Cannot edit this file", why);
            return false;
        }
        var card = new ConfigEditorCard(entry);
        Dispatcher.UIThread.Post(() => _ = card.LoadAsync(), DispatcherPriority.Background);
        return await MainWindow.Current.ShowCardAsync(card, card._done.Task, () => _ = card.TryCloseAsync());
    }

    private async Task LoadAsync()
    {
        await ReloadAsync(quiet: true);
        _editor.Focus();
    }

    private async Task ReloadAsync(bool quiet)
    {
        try
        {
            var path = _entry.FullPath;
            var file = await Task.Run(() => TextFileService.Read(path));
            _original = file;
            _loading = true;
            _editor.Text = file.Text;
            _editor.CaretIndex = 0;
            _loading = false;
            UpdateDirty();
            UpdateCursor();
            SetStatus(quiet ? $"{TextFileService.FormatBytes(_entry.Size)} · {file.Encoding.WebName}" : $"Reloaded {_entry.FileName} from disk.", false);
        }
        catch (Exception ex)
        {
            _loading = false;
            AppLog.LogError("editor", ex);
            SetStatus($"Could not read {_entry.FileName}: {ex.Message}", true);
        }
    }

    private bool IsDirty =>
        _original is not null && Normalize(_editor.Text ?? "") != Normalize(_original.Text);

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    private void UpdateDirty()
    {
        var dirty = IsDirty;
        _save.IsEnabled = dirty;
        _dirtyDot.IsVisible = dirty;
    }

    private void UpdateCursor()
    {
        var text = _editor.Text ?? "";
        var index = Math.Min(_editor.CaretIndex, text.Length);
        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < index; i++)
        {
            if (text[i] != '\n') continue;
            line++;
            lineStart = i + 1;
        }
        _cursor.Text = $"Ln {line}, Col {index - lineStart + 1}";
    }

    private void SetStatus(string text, bool danger)
    {
        _status.Text = text;
        if (danger) { if (!_status.Classes.Contains("danger")) _status.Classes.Add("danger"); }
        else _status.Classes.Remove("danger");
    }

    private async Task<bool> SaveAsync()
    {
        if (_original is null) return false;
        var text = _editor.Text ?? "";
        if (!IsDirty) return true;

        // Someone (the game, another editor, a sync) rewrote it while it was open here.
        if (TextFileService.ChangedOnDisk(_entry.FullPath, _original))
        {
            var overwrite = await MainWindow.Current.ConfirmAsync("File changed on disk",
                $"{_entry.FileName} has changed on disk since you opened it. " +
                "Save anyway and overwrite those changes?", "Overwrite", "Cancel", danger: true);
            if (!overwrite) return false;
        }

        try
        {
            var path = _entry.FullPath;
            var original = _original;
            // Before the write, so a config never seen by the Config page still has its original recorded
            // and this save shows as an edit.
            var writtenAt = await Task.Run(() =>
            {
                ConfigEditTracker.RememberBeforeWrite(App.State.Packs, _entry.PackId, path);
                return TextFileService.Write(path, text, original);
            });
            _original = original with { Text = text, WrittenAtUtc = writtenAt };
            _savedAny = true;
            UpdateDirty();
            SetStatus($"Saved {_entry.FileName} at {TimeFormat.TimeWithSeconds(DateTimeOffset.Now)}", false);
            AppLog.Log("editor", $"Saved {path}");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.LogError("editor", ex);
            SetStatus($"Could not save {_entry.FileName}: {ex.Message}", true);
            return false;
        }
    }

    /// <summary>Closes the card. Offers only Save and Cancel for unsaved changes, and points at Revert for
    /// discarding, so neither Escape nor a stray click on the backdrop can lose an edit.</summary>
    private async Task TryCloseAsync()
    {
        if (_closing) return;
        _closing = true;
        try
        {
            if (IsDirty)
            {
                var save = await MainWindow.Current.ConfirmAsync("Unsaved changes",
                    $"{_entry.FileName} has changes that are not saved.\n\n" +
                    "Save them now? To throw them away instead, cancel and use Revert.", "Save", "Cancel");
                if (!save || !await SaveAsync()) return;
            }
            _done.TrySetResult(_savedAny);
        }
        finally { _closing = false; }
    }
}
