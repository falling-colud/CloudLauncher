using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.HostedUi;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>What the card hands back: a zip to upload and the metadata to file it under.</summary>
/// <param name="TemporaryZip">True when the launcher built the zip itself, so the caller deletes it
/// once the upload is done.</param>
public sealed record HostedBundleDraft(string ZipPath, CreateBundleVersionRequest Meta, bool TemporaryZip);

/// <summary>One candidate file while composing a bundle out of an instance.</summary>
public sealed class HostedComposeFile(string relativePath, string entryPath, long size)
{
    /// <summary>Game-relative, e.g. config/jei/jei-client.ini.</summary>
    public string RelativePath { get; } = relativePath;

    /// <summary>The path inside the zip, relative to the bundle's target folder.</summary>
    public string EntryPath { get; } = entryPath;

    public long Size { get; } = size;
    public bool IsChecked { get; set; }
}

/// <summary>
/// Publishes a version of a content bundle, either from a zip on disk or by building one out of an
/// instance's own files. The Windows launcher's UploadBundleVersionDialog.
/// </summary>
public sealed class UploadBundleVersionCard : UserControl
{
    /// <summary>Cap on listed files; the note under the list says how many were left out.</summary>
    private const int MaxListedFiles = 4000;

    private readonly TaskCompletionSource<HostedBundleDraft?> _tcs = new();
    private readonly string _targetRoot;
    private bool _filling;

    private List<PackSummary> _packs = [];
    private List<HostedComposeFile> _allFiles = [];
    private string? _zipPath;
    private CancellationTokenSource? _scanCts;
    private bool _working;

    private readonly RadioButton _zipMode = new() { Content = "A zip I already have", GroupName = "BundleSource", IsChecked = true, Margin = new Thickness(0, 0, 18, 0) };
    private readonly RadioButton _composeMode = new() { Content = "Build one from an instance", GroupName = "BundleSource" };
    private readonly Border _zipPanel = new();
    private readonly Border _composePanel = new() { IsVisible = false };
    private readonly TextBlock _zipLabel = Text("No file chosen yet.", "caption", trim: true);
    private readonly ComboBox _instanceBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _fileSearch = Search("Filter these files...", 220);
    private readonly ListBox _fileList = new() { Height = 190 };
    private readonly TextBlock _fileNote = Text("", "caption", wrap: true);
    private readonly TextBlock _picked = Text("", "caption");
    private readonly TextBox _version = Box(64);
    private readonly ComboBox _channel = ChannelBox();
    private readonly TextBox _mcVersions = Box(256);
    private readonly TextBox _changelog = Box(4096, multiline: true, minHeight: 70, maxHeight: 120);
    private readonly TextBlock _status = Text("", "caption", wrap: true);
    private readonly Button _publish = new() { Content = "Publish" };

    private UploadBundleVersionCard(BundleKind kind, string targetRoot, string suggestedVersion, string? mcVersionsCsv)
    {
        _targetRoot = (targetRoot ?? "").Trim('/');
        _version.Text = suggestedVersion;
        _mcVersions.Text = mcVersionsCsv ?? "";
        Build(kind);
        UpdatePublishButton();
        Dispatcher.UIThread.Post(() => _ = LoadInstancesAsync(), DispatcherPriority.Background);
    }

    public Task<HostedBundleDraft?> Result => _tcs.Task;

    public void Cancel()
    {
        _scanCts?.Cancel();
        _tcs.TrySetResult(null);
    }

    /// <param name="targetRoot">The bundle's stored target folder: it decides what the compose list
    /// offers and what zip entries are relative to.</param>
    public static async Task<HostedBundleDraft?> ShowAsync(BundleKind kind, string targetRoot, string suggestedVersion, string? mcVersionsCsv)
    {
        var card = new UploadBundleVersionCard(kind, targetRoot, suggestedVersion, mcVersionsCsv);
        await MainWindow.Current.ShowCardAsync(card, card.Result, card.Cancel);
        return card.Result.Result;
    }

    private void Build(BundleKind kind)
    {
        var title = Text("Publish a version", "h2");
        var sub = Text(_targetRoot.Length == 0
            ? $"{ContentBundleService.KindLabel(kind)} · unpacks into the instance folder"
            : $"{ContentBundleService.KindLabel(kind)} · unpacks into {_targetRoot}/ inside each instance", "muted", wrap: true);
        sub.Margin = new Thickness(0, 2, 0, 14);

        var modes = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 10),
            Children = { _zipMode, _composeMode }
        };

        // (a) a zip on disk
        var browse = Btn("Choose a zip...", null, () => _ = BrowseZipAsync());
        browse.Padding = new Thickness(12, 5);
        DockPanel.SetDock(browse, Dock.Right);
        _zipPanel.Classes.Add("well");
        _zipPanel.Padding = new Thickness(12);
        _zipPanel.Margin = new Thickness(0, 0, 0, 12);
        _zipPanel.Child = new DockPanel { Children = { browse, _zipLabel } };

        // (b) built out of one instance's files
        _fileSearch.TextChanged += (_, _) => RenderFiles();
        Grid.SetColumn(_fileSearch, 1);
        _instanceBox.Margin = new Thickness(0, 0, 8, 0);
        ToolTip.SetTip(_instanceBox, "Which instance's files to take");
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(_instanceBox);
        top.Children.Add(_fileSearch);

        _fileList.ItemTemplate = new FuncDataTemplate<HostedComposeFile>((row, _) =>
        {
            var check = new CheckBox { IsChecked = row?.IsChecked ?? false, VerticalAlignment = VerticalAlignment.Center };
            check.IsCheckedChanged += (_, _) =>
            {
                if (row is not null) row.IsChecked = check.IsChecked == true;
                UpdatePicked();
            };
            var path = new TextBlock
            {
                Text = row?.EntryPath ?? "",
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (row is not null) ToolTip.SetTip(path, row.RelativePath);
            var size = Text(row is null ? "" : ContentBundleService.FormatSize(row.Size), "caption");
            size.Width = 70;
            size.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(size, Dock.Right);
            return new DockPanel { Children = { size, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { check, path } } } };
        });
        _fileNote.HorizontalAlignment = HorizontalAlignment.Center;
        _fileNote.VerticalAlignment = VerticalAlignment.Center;
        _fileNote.TextAlignment = TextAlignment.Center;
        _fileNote.MaxWidth = 420;
        _fileNote.IsVisible = false;
        _fileNote.IsHitTestVisible = false;
        var listWell = new Border { Padding = new Thickness(6), Child = new Grid { Children = { _fileList, _fileNote } } };
        listWell.Classes.Add("well");

        var selectAll = Tiny("Select all", null, () => SetAllFiles(true));
        var clear = Tiny("Clear", null, () => SetAllFiles(false));
        DockPanel.SetDock(_picked, Dock.Right);
        var pickRow = new DockPanel
        {
            Margin = new Thickness(0, 8, 0, 0),
            Children = { _picked, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { selectAll, clear } } }
        };
        _composePanel.Classes.Add("well");
        _composePanel.Padding = new Thickness(12);
        _composePanel.Margin = new Thickness(0, 0, 0, 12);
        _composePanel.Child = new StackPanel { Children = { top, listWell, pickRow } };

        _zipMode.IsCheckedChanged += (_, _) => OnModeChanged();
        _composeMode.IsCheckedChanged += (_, _) => OnModeChanged();
        _instanceBox.SelectionChanged += (_, _) => { if (!_filling) _ = ScanSelectedInstanceAsync(); };

        ToolTip.SetTip(_version, "What collaborators see in the version list, e.g. 1.2.0");
        ToolTip.SetTip(_channel, "Beta and alpha are still downloadable - the label is how somebody knows what they are taking");
        var versionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,190") };
        var channelField = Field("Release channel", _channel);
        Grid.SetColumn(channelField, 2);
        versionRow.Children.Add(Field("Version", _version));
        versionRow.Children.Add(channelField);

        var form = new StackPanel
        {
            Children =
            {
                modes, _zipPanel, _composePanel, versionRow,
                Field("Minecraft versions", _mcVersions, "Comma-separated, e.g. 1.21.1, 1.21 - decides which instances are offered this version"),
                Field("What changed", _changelog, "Optional, but it is the only thing that tells somebody whether to take this version", new Thickness(0))
            }
        };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 520, Content = form };

        var cancel = new Button { Content = "Cancel" };
        cancel.Classes.Add("ghost");
        cancel.Click += (_, _) => Cancel();
        _publish.Classes.Add("primary");
        _publish.Click += (_, _) => _ = PublishAsync();
        _version.TextChanged += (_, _) => UpdatePublishButton();
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, _publish }
        };
        _status.MaxWidth = 380;
        _status.HorizontalAlignment = HorizontalAlignment.Left;
        var footer = new Grid { Margin = new Thickness(0, 14, 0, 0), Children = { _status, buttons } };

        Content = new Border
        {
            Width = 680,
            Classes = { "dialog" },
            Child = new StackPanel { Children = { title, sub, scroll, footer } }
        };
    }

    // ── mode ──

    private bool ComposeMode => _composeMode.IsChecked == true;

    private void OnModeChanged()
    {
        _zipPanel.IsVisible = !ComposeMode;
        _composePanel.IsVisible = ComposeMode;
        // Scan lazily, so opening the card to upload a zip does not walk an instance's config tree.
        if (ComposeMode && _allFiles.Count == 0 && _packs.Count > 0) _ = ScanSelectedInstanceAsync();
        UpdatePublishButton();
    }

    // ── a zip on disk ──

    private async Task BrowseZipAsync()
    {
        try
        {
            var path = await PickFileAsync(this, "Pick the zip to publish", "Zip archive", "*.zip");
            if (path is null) return;
            _zipPath = path;
            long size = 0;
            try { size = new FileInfo(path).Length; } catch { /* the label is not worth an error */ }
            _zipLabel.Text = size > 0 ? $"{Path.GetFileName(path)} · {ContentBundleService.FormatSize(size)}" : Path.GetFileName(path);

            if (size > ContentBundleService.MaxBundleBytes)
                SetLine(_status, $"That zip is {ContentBundleService.FormatSize(size)}. The server accepts up to "
                                 + $"{ContentBundleService.FormatSize(ContentBundleService.MaxBundleBytes)}.", true);
            else
                SetLine(_status, "", false);
            UpdatePublishButton();
        }
        catch (Exception ex)
        {
            AppLog.LogError("UploadBundleVersionCard", ex);
            SetLine(_status, "Could not open the file picker.", true);
        }
    }

    // ── building one out of an instance ──

    private async Task LoadInstancesAsync()
    {
        try { _packs = await App.State.Api.ListPacksAsync(); }
        catch (Exception ex)
        {
            AppLog.LogError("UploadBundleVersionCard", ex);
            _packs = [];
        }

        _filling = true;
        try
        {
            _instanceBox.Items.Clear();
            foreach (var pack in _packs.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                _instanceBox.Items.Add(new ComboBoxItem { Content = pack.Name, Tag = pack });
            if (_instanceBox.Items.Count > 0) _instanceBox.SelectedIndex = 0;
        }
        finally { _filling = false; }

        if (_packs.Count == 0)
        {
            _composeMode.IsEnabled = false;
            ToolTip.SetTip(_composeMode, "You have no instances to take files from yet.");
        }
        else
        {
            ToolTip.SetTip(_composeMode, _targetRoot.Length == 0
                ? "Tick files from one of your instances and the launcher zips them for you"
                : $"Tick files under {_targetRoot}/ in one of your instances and the launcher zips them for you");
            if (ComposeMode) await ScanSelectedInstanceAsync();
        }
    }

    private PackSummary? SelectedPack => (_instanceBox.SelectedItem as ComboBoxItem)?.Tag as PackSummary;

    private async Task ScanSelectedInstanceAsync()
    {
        if (SelectedPack is not { } pack) return;

        _scanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        var ct = cts.Token;

        _allFiles = [];
        _fileList.ItemsSource = null;

        // The target folder comes from the server, so validate it before listing anything under it.
        if (_targetRoot.Length > 0 && !PathSafety.IsSafeRelativePath(_targetRoot))
        {
            AppLog.Log("UploadBundleVersionCard", $"Not listing files: the bundle's target folder is not a path inside an instance: {_targetRoot}");
            ShowListNote("This bundle's target folder is not a folder inside an instance, so there is nothing to pick from.");
            UpdatePicked();
            return;
        }

        ShowListNote($"Reading {pack.Name}...");
        try
        {
            var files = await Task.Run(() => ScanInstance(pack, ct), ct);
            if (ct.IsCancellationRequested) return;
            _allFiles = files;
            RenderFiles();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            AppLog.LogError("UploadBundleVersionCard", ex);
            ShowListNote($"{pack.Name} could not be read. The details are in the launcher log.");
        }
    }

    /// <summary>Every file under the bundle's target folder in one instance. config, kubejs and
    /// defaultconfigs go through ConfigHubService.Scan to reuse its cache and skip list; other roots are
    /// walked directly.</summary>
    private List<HostedComposeFile> ScanInstance(PackSummary pack, CancellationToken ct)
    {
        var gameDir = App.State.Packs.GameDir(pack.Id);
        var prefix = _targetRoot.Length == 0 ? "" : _targetRoot + "/";
        var rows = new List<HostedComposeFile>();

        var viaConfigHub = _targetRoot.StartsWith("config", StringComparison.OrdinalIgnoreCase)
                           || _targetRoot.StartsWith("kubejs", StringComparison.OrdinalIgnoreCase)
                           || _targetRoot.StartsWith("defaultconfigs", StringComparison.OrdinalIgnoreCase);

        if (viaConfigHub)
        {
            foreach (var entry in ConfigHubService.Scan([pack], App.State.Packs, App.State.Settings, false, null, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (prefix.Length > 0 && !entry.RelativePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (ConfigHubService.IsBackup(entry.FileName)) continue; // never publish our own .bak files
                Add(entry.RelativePath, entry.Size);
            }
        }
        else
        {
            var root = prefix.Length == 0 ? gameDir : PathSafety.ResolveInside(gameDir, _targetRoot);
            if (root is not null && Directory.Exists(root))
            {
                foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var relative = Path.GetRelativePath(gameDir, file).Replace('\\', '/');
                    long size = 0;
                    try { size = new FileInfo(file).Length; } catch { /* a size is a label */ }
                    if (ConfigHubService.IsBackup(Path.GetFileName(file))) continue;
                    Add(relative, size);
                    if (rows.Count >= MaxListedFiles) break;
                }
            }
        }

        rows.Sort((a, b) => string.Compare(a.EntryPath, b.EntryPath, StringComparison.OrdinalIgnoreCase));
        return rows;

        void Add(string relative, long size)
        {
            if (rows.Count >= MaxListedFiles) return;
            var entryPath = prefix.Length == 0 ? relative : relative[prefix.Length..];
            if (entryPath.Length == 0) return;
            // Apply the install-side rules now, so files the server or installer would refuse can't be ticked.
            if (BundleSafePath.ValidateEntryUnder(_targetRoot, entryPath) is not null) return;
            rows.Add(new HostedComposeFile(relative, entryPath, size));
        }
    }

    private void RenderFiles()
    {
        var query = (_fileSearch.Text ?? "").Trim();
        var visible = query.Length == 0
            ? _allFiles
            : _allFiles.Where(f => f.EntryPath.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        _fileList.ItemsSource = visible;

        if (_allFiles.Count == 0)
            ShowListNote(_targetRoot.Length == 0
                ? "That instance has no files to take."
                : $"That instance has no {_targetRoot}/ folder yet. It appears once the instance has been launched or synced once.");
        else if (visible.Count == 0)
            ShowListNote("Nothing in this instance matched that filter.");
        else
            ShowListNote(null);

        UpdatePicked();
    }

    private void ShowListNote(string? text)
    {
        _fileNote.Text = text ?? "";
        _fileNote.IsVisible = text is not null;
    }

    private void SetAllFiles(bool value)
    {
        // Only the rows the filter shows, so Select all never ticks files the user can't see.
        if (_fileList.ItemsSource is not IEnumerable<HostedComposeFile> visible) return;
        var rows = visible.ToList();
        foreach (var row in rows) row.IsChecked = value;
        _fileList.ItemsSource = null;
        _fileList.ItemsSource = rows;
        UpdatePicked();
    }

    private void UpdatePicked()
    {
        var picked = _allFiles.Where(f => f.IsChecked).ToList();
        var bytes = picked.Sum(f => f.Size);
        _picked.Text = picked.Count == 0
            ? _allFiles.Count == 0 ? "" : $"{_allFiles.Count:N0} file(s) · none ticked"
            : $"{picked.Count:N0} of {_allFiles.Count:N0} ticked · {ContentBundleService.FormatSize(bytes)}";
        UpdatePublishButton();
    }

    // ── publish ──

    private void UpdatePublishButton()
    {
        var version = (_version.Text ?? "").Trim();
        string? why = null;
        if (_working) why = "Building the zip...";
        else if (version.Length == 0) why = "Give the version a name first, e.g. 1.2.0.";
        else if (ComposeMode)
        {
            if (_allFiles.Count(f => f.IsChecked) == 0) why = "Tick at least one file to put in the bundle.";
        }
        else if (_zipPath is null) why = "Choose the zip to publish first.";

        _publish.IsEnabled = why is null;
        ToolTip.SetTip(_publish, why ?? "Upload this version");
    }

    private async Task PublishAsync()
    {
        var version = (_version.Text ?? "").Trim();
        if (version.Length == 0) { SetLine(_status, "A version needs a name.", true); return; }

        string zipPath;
        bool temporary;

        if (ComposeMode)
        {
            var picked = _allFiles.Where(f => f.IsChecked).Select(f => f.RelativePath).ToList();
            if (picked.Count == 0) { SetLine(_status, "Tick at least one file.", true); return; }
            if (SelectedPack is not { } pack) { SetLine(_status, "Pick the instance to take the files from.", true); return; }

            _working = true;
            UpdatePublishButton();
            SetLine(_status, $"Building a zip out of {picked.Count:N0} file(s)...", false);
            try
            {
                var gameDir = App.State.Packs.GameDir(pack.Id);
                var result = await Task.Run(() =>
                    ContentBundleService.Compose(gameDir, _targetRoot, picked, null, CancellationToken.None));

                if (result.Files == 0)
                {
                    _working = false;
                    UpdatePublishButton();
                    SetLine(_status, "None of those files could be read, so there is nothing to publish.", true);
                    return;
                }

                var built = new FileInfo(result.ZipPath).Length;
                if (built > ContentBundleService.MaxBundleBytes)
                {
                    try { File.Delete(result.ZipPath); } catch { /* nothing to do */ }
                    _working = false;
                    UpdatePublishButton();
                    SetLine(_status, $"That comes to {ContentBundleService.FormatSize(built)}, and the server accepts up "
                                     + $"to {ContentBundleService.FormatSize(ContentBundleService.MaxBundleBytes)}. Untick some files.", true);
                    return;
                }

                if (result.Skipped.Count > 0)
                    AppLog.Log("bundles", $"{result.Skipped.Count} file(s) were left out of the bundle: {result.Skipped[0]}...");

                zipPath = result.ZipPath;
                temporary = true;
            }
            catch (Exception ex)
            {
                AppLog.LogError("UploadBundleVersionCard", ex);
                _working = false;
                UpdatePublishButton();
                SetLine(_status, "The zip could not be built. The details are in the launcher log.", true);
                return;
            }
            finally { _working = false; }
        }
        else
        {
            if (_zipPath is null) { SetLine(_status, "Choose a zip first.", true); return; }
            zipPath = _zipPath;
            temporary = false;
        }

        var meta = new CreateBundleVersionRequest(
            version,
            (_changelog.Text ?? "").Trim() is { Length: > 0 } log ? log : null,
            ChannelOf(_channel),
            Path.GetFileName(zipPath),
            (_mcVersions.Text ?? "").Trim() is { Length: > 0 } mc ? mc : null,
            null);

        _tcs.TrySetResult(new HostedBundleDraft(zipPath, meta, temporary));
    }
}
