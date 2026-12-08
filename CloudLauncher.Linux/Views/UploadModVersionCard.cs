using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.HostedUi;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>
/// The card for publishing a new version of a hosted mod: pick (or drop) the jar, then the version
/// string, release channel, changelog and this build's compatibility. With a version given it edits that
/// version's details instead and leaves the jar alone. The Windows launcher's UploadModVersionDialog.
/// </summary>
/// <remarks>The card does the upload itself, since the progress bar, byte counter, Cancel and the
/// error line all live here. Callers get the finished version, or null when the user backed out.</remarks>
public sealed class UploadModVersionCard : UserControl
{
    private readonly Guid _modId;
    private readonly TaskCompletionSource<HostedModVersionInfo?> _tcs = new();
    private readonly HostedModVersionInfo? _editing;
    private string? _filePath;
    private CancellationTokenSource? _uploadCts;

    private readonly TextBlock _fileName = Text("Drop a .jar here", null, trim: true);
    private readonly TextBlock _fileMeta = Text("or use Browse to pick the file to publish", "caption", trim: true);
    private readonly Button _browse = new() { Content = "Browse...", VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _dropZone = new();
    private readonly TextBox _version = Box(64);
    private readonly ComboBox _channel = ChannelBox();
    private readonly TextBox _changelog = Box(4096, multiline: true, minHeight: 86, maxHeight: 140);
    private readonly TextBox _mcVersions = Box(256);
    private readonly LoaderBoxes _loaders = new();
    private readonly TextBlock _status = Text("", "caption", trim: true);
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Height = 3, IsVisible = false, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _cancel = new() { Content = "Cancel" };
    private readonly Button _upload = new() { Content = "Upload", IsEnabled = false };

    private UploadModVersionCard(HostedModDetail mod, string? initialFilePath, HostedModVersionInfo? editing)
    {
        _modId = mod.Id;
        _editing = editing;
        Build(mod);

        if (editing is null)
        {
            _mcVersions.Text = mod.McVersionsCsv ?? "";
            _loaders.Set(mod.LoadersCsv);
            if (initialFilePath is not null && File.Exists(initialFilePath)) SetFile(initialFilePath);
        }
        else
        {
            _version.Text = editing.VersionString;
            _changelog.Text = editing.Changelog ?? "";
            _mcVersions.Text = editing.McVersionsCsv ?? mod.McVersionsCsv ?? "";
            _loaders.Set(editing.LoadersCsv ?? mod.LoadersCsv);
            SelectChannel(_channel, editing.ReleaseChannel);
        }
        UpdateUploadButton();
    }

    public Task<HostedModVersionInfo?> Result => _tcs.Task;

    /// <summary>Backdrop and Escape cancel. Ignored while an upload runs, so a stray click can't leave
    /// a half-sent jar with no UI attached to it.</summary>
    public void Cancel()
    {
        if (_uploadCts is not null) return;
        _tcs.TrySetResult(null);
    }

    public static async Task<HostedModVersionInfo?> ShowAsync(HostedModDetail mod, string? initialFilePath = null)
    {
        var card = new UploadModVersionCard(mod, initialFilePath, null);
        await MainWindow.Current.ShowCardAsync(card, card.Result, card.Cancel);
        return card.Result.Result;
    }

    /// <summary>Opens the card to correct an existing version's details. The file is untouched.</summary>
    public static async Task<HostedModVersionInfo?> ShowEditAsync(HostedModDetail mod, HostedModVersionInfo version)
    {
        var card = new UploadModVersionCard(mod, null, version);
        await MainWindow.Current.ShowCardAsync(card, card.Result, card.Cancel);
        return card.Result.Result;
    }

    private void Build(HostedModDetail mod)
    {
        var title = Text(_editing is null ? "Upload version" : "Edit version", "h2");
        var sub = Text(_editing is null
            ? $"Publishing to {mod.Name}"
            : $"{_editing.VersionString} of {mod.Name} · {_editing.FileName}", "muted", trim: true);
        sub.Margin = new Thickness(0, 2, 0, 14);

        // Jar drop zone: dropping is the fast path, Browse the discoverable one.
        var icon = Glyph("", 22);
        icon.Margin = new Thickness(0, 0, 14, 0);
        ContentLibraryUi.Res(icon, TextBlock.ForegroundProperty, "TextTertiaryBrush");
        _fileName.FontWeight = Avalonia.Media.FontWeight.SemiBold;
        _fileMeta.Margin = new Thickness(0, 2, 0, 0);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _fileName, _fileMeta } };
        var dropGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(names, 1);
        Grid.SetColumn(_browse, 2);
        dropGrid.Children.Add(icon);
        dropGrid.Children.Add(names);
        dropGrid.Children.Add(_browse);
        _dropZone.Classes.Add("well");
        _dropZone.Padding = new Thickness(18);
        _dropZone.MinHeight = 96;
        _dropZone.Margin = new Thickness(0, 0, 0, 14);
        _dropZone.Child = dropGrid;
        _dropZone.IsVisible = _editing is null;
        DragDrop.SetAllowDrop(_dropZone, true);
        _dropZone.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = FileDropped(e, ".jar") is null ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        });
        _dropZone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            e.Handled = true;
            if (_uploadCts is null && FileDropped(e, ".jar") is { } path) SetFile(path);
        });
        _browse.Click += async (_, _) =>
        {
            try
            {
                var path = await PickFileAsync(this, "Pick mod jar to upload", "Mod jars", "*.jar");
                if (path is not null) SetFile(path);
            }
            catch (Exception ex) { AppLog.LogError("UploadModVersionCard", ex); SetLine(_status, "Could not open the file picker.", true); }
        };

        ToolTip.SetTip(_version, "The version string collaborators will see, e.g. 1.2.0 or 0.5.8+mc1.20.1");
        var versionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,14,150"), Margin = new Thickness(0, 0, 0, 12) };
        var versionField = Field("Version", _version, margin: new Thickness(0));
        var channelField = Field("Channel", _channel, margin: new Thickness(0));
        Grid.SetColumn(channelField, 2);
        versionRow.Children.Add(versionField);
        versionRow.Children.Add(channelField);

        var changelog = Field("Changelog", _changelog,
            "What changed in this build - shown next to the version everywhere it is listed");
        var mc = Field("Minecraft versions", _mcVersions,
            "Comma-separated, e.g. 1.20.1, 1.21.1 - this build is only offered to matching instances");
        var loaders = Field("Loaders", _loaders.Row, margin: new Thickness(0));

        var form = new StackPanel
        {
            Margin = new Thickness(0, 0, 4, 0),
            Children = { _dropZone, versionRow, changelog, mc, loaders }
        };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = form, MaxHeight = 470 };

        if (_editing is not null) _upload.Content = "Save changes";
        _upload.Classes.Add("primary");
        _cancel.Classes.Add("ghost");
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _cancel, _upload }
        };
        _status.MaxWidth = 280;
        _status.HorizontalAlignment = HorizontalAlignment.Left;
        var footer = new Grid { Margin = new Thickness(0, 14, 0, 0), Children = { _status, buttons } };

        Content = new Border
        {
            Width = 560,
            Classes = { "dialog" },
            Child = new StackPanel { Children = { title, sub, scroll, _progress, footer } }
        };

        _version.TextChanged += (_, _) => UpdateUploadButton();
        _mcVersions.TextChanged += (_, _) => UpdateUploadButton();
        _loaders.Changed += UpdateUploadButton;
        _cancel.Click += (_, _) =>
        {
            // During an upload the same button aborts it and keeps the card open for a retry.
            if (_uploadCts is { } cts) { cts.Cancel(); return; }
            _tcs.TrySetResult(null);
        };
        _upload.Click += async (_, _) => await OnUploadAsync();
    }

    private void SetFile(string path)
    {
        _filePath = path;
        var info = new FileInfo(path);
        _fileName.Text = info.Name;
        _fileMeta.Text = FormatSize(info.Length);
        if (string.IsNullOrWhiteSpace(_version.Text)) _version.Text = GuessVersion(info.Name);
        SetLine(_status, "", false);
        UpdateUploadButton();
    }

    /// <summary>Best-effort version string from a jar's file name: everything from the first
    /// digit-led token onwards. Only saves typing; the user can correct it.</summary>
    private static string GuessVersion(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var match = Regex.Match(stem, @"[-_](\d[^-_]*(?:[-_]\d[^-_]*)*)$");
        return match.Success ? match.Groups[1].Value : "";
    }

    private void UpdateUploadButton() =>
        _upload.IsEnabled = _uploadCts is null
            && (_editing is not null || _filePath is not null)
            && !string.IsNullOrWhiteSpace(_version.Text)
            && !string.IsNullOrWhiteSpace(_mcVersions.Text)
            && _loaders.Csv() is not null;

    private async Task OnUploadAsync()
    {
        if (_uploadCts is not null) return;
        if (_editing is not null) { await SaveEditAsync(); return; }
        if (_filePath is null) return;

        var file = new FileInfo(_filePath);
        if (!file.Exists)
        {
            SetLine(_status, "That file is no longer there - pick it again.", true);
            return;
        }

        var meta = new CreateModVersionRequest(
            _version.Text!.Trim(),
            string.IsNullOrWhiteSpace(_changelog.Text) ? null : _changelog.Text.Trim(),
            ChannelOf(_channel),
            file.Name,
            NormalizeCsv(_mcVersions.Text),
            _loaders.Csv());

        _uploadCts = new CancellationTokenSource();
        SetBusy(true);
        var total = file.Length;
        var progress = new Progress<long>(sent =>
        {
            _progress.Value = total <= 0 ? 0 : Math.Min(100, sent * 100.0 / total);
            SetLine(_status, $"{FormatSize(sent)} of {FormatSize(total)}", false);
        });

        try
        {
            var created = await App.State.Api.UploadModVersionAsync(_modId, file.FullName, meta, _uploadCts.Token, progress);
            SetBusy(false);
            _tcs.TrySetResult(created);
        }
        catch (OperationCanceledException)
        {
            SetBusy(false);
            SetLine(_status, "Upload cancelled.", false);
            _progress.Value = 0;
        }
        catch (Exception ex)
        {
            AppLog.LogError("UploadModVersionCard", ex);
            SetBusy(false);
            SetLine(_status, "Upload failed: " + ex.Message, true);
            _progress.Value = 0;
        }
    }

    /// <summary>Sends the edited details as a patch. An empty changelog is sent as an empty string,
    /// which clears it; null would mean "leave it alone".</summary>
    private async Task SaveEditAsync()
    {
        if (_editing is null) return;
        var req = new UpdateModVersionRequest(
            _version.Text!.Trim(),
            (_changelog.Text ?? "").Trim(),
            ChannelOf(_channel),
            NormalizeCsv(_mcVersions.Text) ?? "",
            _loaders.Csv() ?? "");

        _upload.IsEnabled = false;
        SetLine(_status, "Saving...", false);
        try
        {
            var saved = await App.State.Api.UpdateModVersionAsync(_modId, _editing.Id, req);
            _tcs.TrySetResult(saved);
        }
        catch (Exception ex)
        {
            AppLog.LogError("UploadModVersionCard", ex);
            SetLine(_status, "Could not save: " + ex.Message, true);
            UpdateUploadButton();
        }
    }

    private void SetBusy(bool busy)
    {
        if (!busy)
        {
            _uploadCts?.Dispose();
            _uploadCts = null;
        }
        _progress.IsVisible = busy;
        _cancel.Content = busy ? "Cancel upload" : "Cancel";
        _browse.IsEnabled = !busy;
        DragDrop.SetAllowDrop(_dropZone, !busy);
        _version.IsEnabled = !busy;
        _channel.IsEnabled = !busy;
        _changelog.IsEnabled = !busy;
        _mcVersions.IsEnabled = !busy;
        UpdateUploadButton();
    }
}
