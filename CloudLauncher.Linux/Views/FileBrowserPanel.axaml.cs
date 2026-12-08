using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>One chip in the shortcut and filter strips.</summary>
public sealed class FileChip
{
    public string Label { get; init; } = "";
    public string Hint { get; init; } = "";
    /// <summary>The folder a shortcut opens, "" for the root.</summary>
    public string Path { get; init; } = "";
    public bool IsServer { get; init; }
    public FileKind? Kind { get; init; }
    public int? Sync { get; init; }
    public bool IsSelected { get; init; }
}

/// <summary>
/// The file manager for one instance (the Windows launcher's FileBrowserPanel): both panes, every file
/// operation, and the filters that show what syncs. Both panes show <c>game/</c>: the left is the folder tree,
/// the right is what the Shared rules cover. Moving a file to Shared writes a rule and never moves bytes.
/// Deletes move files to <c>.trash</c> beside <c>game/</c>, the launcher's only undo.
/// </summary>
public partial class FileBrowserPanel : UserControl
{
    private PackDetail _pack = null!;
    private Guid _packId;
    private bool _isOwner;
    private bool _canWrite;
    private bool _working;
    private CancellationTokenSource? _workCts;
    private bool _serverMode;
    private FileFolderPane _activePane = null!;
    private InstanceFilesIndex? _gameIndex;
    private InstanceFilesIndex? _serverIndex;
    private int _refreshPass;
    private int _readsInFlight;
    private FileSystemWatcher? _watcher;
    private bool _heldWhileRunning;
    private readonly DispatcherTimer _watchDebounce = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private FileKind? _kindFilter;
    private SyncFilterKind _syncFilter = SyncFilterKind.Any;
    private InstanceFilesSort _sortField = InstanceFilesSort.Name;
    private bool _sortDescending;
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private bool _loaded;

    /// <summary>The page hooks this to open a file in its Editor tab. Without it files open in the desktop's own app.</summary>
    public Action<string>? OpenInEditorTab { get; set; }

    private const int MaxContentHits = 400;

    private enum SyncFilterKind { Any, Shared, Local, Ignored, Private, Unruled }

    /// <summary>For the XAML previewer only.</summary>
    public FileBrowserPanel()
    {
        InitializeComponent();
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); ApplySearchText(); };
        _watchDebounce.Tick += (_, _) => { _watchDebounce.Stop(); ApplyWatchedChanges(); };
        SearchBox.TextChanged += (_, _) => { _searchDebounce.Stop(); _searchDebounce.Start(); };
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { SearchBox.Text = ""; ApplySearchText(); e.Handled = true; }
            else if (e.Key == Key.Enter) { _searchDebounce.Stop(); ApplySearchText(); e.Handled = true; }
        };
        ContentQueryBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { OnRunContentSearch(this, new RoutedEventArgs()); e.Handled = true; }
            else if (e.Key == Key.Escape) { OnToggleContentSearch(this, new RoutedEventArgs()); e.Handled = true; }
        };
        TrashList.SelectionChanged += (_, _) => UpdateTrashSelectionState();
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
    }

    /// <summary>Points the panel at one instance and does the first read. Call once.</summary>
    public void Load(PackDetail pack)
    {
        _pack = pack;
        _packId = pack.Id;
        _isOwner = App.State.OwnsPack(pack.Id, pack.OwnerId);
        _canWrite = _isOwner || pack.EffectivePermissions.HasFlag(PackPermissions.UploadShared);
        _activePane = GameView;
        _loaded = true;

        // Dragging between panes changes a rule: onto Shared shares, onto Game unshares. Only a drop onto a
        // folder within the Game pane moves files.
        GameView.ExternalFilesDropped += paths => OnExternalFilesDropped(GameView, paths);
        SharedView.ExternalFilesDropped += paths => OnExternalFilesDropped(SharedView, paths);
        GameView.PaneDropped += (source, paths) => OnPaneDropped(source, GameView, paths);
        SharedView.PaneDropped += (source, paths) => OnPaneDropped(source, SharedView, paths);
        GameView.MoveIntoFolderRequested += (paths, folder) => _ = MoveEntriesAsync(GameView, paths, folder);
        GameView.Activated += e => OpenInEditor(e.RelativePath, GameView);
        SharedView.Activated += e => OpenInEditor(e.RelativePath, SharedView);
        GameView.DeleteRequested += () => { _activePane = GameView; OnBulkDelete(this, new RoutedEventArgs()); };
        SharedView.DeleteRequested += () => { _activePane = SharedView; OnBulkDelete(this, new RoutedEventArgs()); };
        GameView.RenameRequested += () => _ = RenameSelectedAsync(GameView);
        SharedView.RenameRequested += () => _ = RenameSelectedAsync(SharedView);
        GameView.SelectionChanged += () => { if (!_refreshing) { _activePane = GameView; UpdateSelectionBar(); } };
        SharedView.SelectionChanged += () => { if (!_refreshing) { _activePane = SharedView; UpdateSelectionBar(); } };
        GameView.Navigated += _ => { BuildShortcutStrip(); UpdateSelectionBar(); };
        GameView.SortChanged += (field, desc) => { _sortField = field; _sortDescending = desc; ApplySort(); };
        SharedView.SortChanged += (field, desc) => { _sortField = field; _sortDescending = desc; ApplySort(); };
        GameView.MenuNeeded += FillGameMenu;
        SharedView.MenuNeeded += FillSharedMenu;

        // One search box serves both panes, so hide each pane's own.
        GameView.ShowSearchBox = false;
        SharedView.ShowSearchBox = false;
        GameView.MeasureFolderSizes = true;
        SharedView.MeasureFolderSizes = true;
        GameView.ShowIgnored = true;   // dimmed and badged, or the logs/ and saves/ shortcuts would open folders the rules hide
        GameView.EntryFilter = PassesFilters;
        SharedView.EntryFilter = PassesFilters;
        SharedView.ShowOnlyShared = true;
        GameView.RootLabel = "game";
        SharedView.RootLabel = "game";

        BuildFilterStrip();
        BuildSortMenu();
        BuildNewMenu();
        ApplyPermissions();
        if (VisualRoot is not null) StartAttached();
        _ = RefreshAsync();
    }

    private bool _refreshing;
    private bool _started;

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_loaded) StartAttached();
    }

    private void StartAttached()
    {
        if (_started) return;
        _started = true;
        if (TopLevel.GetTopLevel(this) is { } top) top.AddHandler(KeyDownEvent, OnShellKeyDown, RoutingStrategies.Tunnel);
        StartWatching();
        App.State.Instances.StateChanged += OnInstanceStateChanged;
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (!_started) return;
        _started = false;
        if (e.Root is TopLevel top) top.RemoveHandler(KeyDownEvent, OnShellKeyDown);
        StopWatching();
        _searchDebounce.Stop();
        App.State.Instances.StateChanged -= OnInstanceStateChanged;
        _workCts?.Cancel();
    }

    private void OnShellKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsEffectivelyVisible) return;
        if (e.Key == Key.F5) { _ = RefreshAsync(); e.Handled = true; return; }
        if (e.Key == Key.F && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            if (!ContentSearchBar.IsVisible) OnToggleContentSearch(this, new RoutedEventArgs());
            ContentQueryBox.Focus();
            ContentQueryBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && (SearchResultsPanel.IsVisible || TrashPanel.IsVisible)) { ShowPanes(); e.Handled = true; }
    }

    // ── permissions ──────────────────────────────────────────────────────────

    private const string WhyReadOnly = "This instance belongs to someone else and you have read-only access.";

    /// <summary>Disables everything that writes when this instance is someone else's and the user has no upload
    /// rights. Disabled rather than hidden, with the reason on the tooltip.</summary>
    private void ApplyPermissions()
    {
        if (_canWrite) return;
        foreach (var control in new Control[] { ImportButton, NewButton, ApplyRulesButton, ShareButton, BulkDeleteButton,
                     BulkMoveButton, BulkZipButton, TrashRestoreButton, TrashPurgeButton })
        {
            control.IsEnabled = false;
            ToolTip.SetTip(control, WhyReadOnly);
        }
    }

    // ── refresh ──────────────────────────────────────────────────────────────

    private void OnRefresh(object? sender, RoutedEventArgs e) => _ = RefreshAsync();

    private string GameDir() => App.State.Packs.GameDir(_packId, _pack.Name);
    private string PackRoot() => App.State.Packs.PackRoot(_packId, _pack.Name);
    private string ServerOverrideDir() => Path.Combine(PackRoot(), "server");
    private string TrashDir() => Path.Combine(PackRoot(), ".trash");

    private string PaneRoot(FileFolderPane pane) => ReferenceEquals(pane, GameView) && _serverMode ? ServerOverrideDir() : GameDir();

    /// <summary>Absolute path of a row in a pane, or null when the relative path would not stay inside the pane's folder.</summary>
    private string? AbsolutePathFor(FileFolderPane pane, string relativePath) => PathSafety.ResolveInside(PaneRoot(pane), relativePath);

    private static string? FolderInside(string root, string relativeDir) =>
        relativeDir.Length == 0 ? root : PathSafety.ResolveInside(root, relativeDir);

    private void Status(string message) => StatusLabel.Text = message;

    /// <summary>Re-reads the rules and the whole instance folder, then re-lists both panes. Rows on screen stay;
    /// only an empty pane shows a reading state.</summary>
    public async Task RefreshAsync()
    {
        var pass = ++_refreshPass;
        string packRoot, gameDir;
        try
        {
            packRoot = PackRoot();
            gameDir = GameDir();
            Directory.CreateDirectory(gameDir);
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.refresh", ex);
            Status("Could not read the instance folder. The details are in the launcher log.");
            return;
        }
        PackRootHint.Text = "Instance root: " + packRoot;
        var serverMode = _serverMode;
        BuildShortcutStrip();
        UpdateTrashButton();
        if (GameView.VisibleEntries.Count == 0) GameView.BeginRead();
        if (SharedView.VisibleEntries.Count == 0) SharedView.BeginRead();

        BeginReading();
        try
        {
            var started = Stopwatch.GetTimestamp();
            var settings = App.State.Settings;
            var ruleService = App.State.Rules;
            var serverDir = ServerOverrideDir();
            var (game, server) = await Task.Run(() =>
            {
                var rules = ruleService.Load(packRoot);
                var g = InstanceFilesIndex.Scan(gameDir, rules, ruleService, settings, CancellationToken.None);
                // The server-override folder isn't part of the sync tree, so game/'s rules don't apply to it.
                var s = serverMode ? InstanceFilesIndex.Scan(serverDir, [], ruleService, settings, CancellationToken.None) : null;
                return (g, s);
            });
            if (pass != _refreshPass) return;

            _gameIndex = game;
            _serverIndex = server;
            RelistPanes();
            var seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
            Status($"Read {game.FileCount:N0} file(s) in {seconds:0.0} s · {game.SharedFileCount:N0} shared.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.refresh", ex);
            Status("Could not read the instance folder. The details are in the launcher log.");
        }
        finally { EndReading(); }
    }

    /// <summary>Re-lists both panes from what is in memory. Selection, scroll and sort stay put.</summary>
    private void RelistPanes()
    {
        _refreshing = true;
        try
        {
            GameView.ShowIgnored = !_serverMode;
            GameView.Show(_serverMode ? _serverIndex : _gameIndex);
            SharedView.Show(_gameIndex);
        }
        finally { _refreshing = false; }
        UpdateSelectionBar();
    }

    private void BeginReading()
    {
        _readsInFlight++;
        ScanBar.IsVisible = true;
    }

    private void EndReading()
    {
        _readsInFlight = Math.Max(0, _readsInFlight - 1);
        if (_readsInFlight == 0) ScanBar.IsVisible = false;
    }

    private void SetBusy(bool busy, string? line = null, bool cancellable = false)
    {
        _working = busy;
        BusyBar.IsVisible = busy;
        BusyCancelButton.IsVisible = busy && cancellable;
        ContentSearchStopButton.IsVisible = busy && cancellable;
        ContentSearchGoButton.IsEnabled = !busy;
        if (line is not null) Status(line);
    }

    private void OnStopWork(object? sender, RoutedEventArgs e) => OnStopWorkRequested();

    private void OnStopWorkRequested()
    {
        _workCts?.Cancel();
        PackJobs.For(_packId)?.Stop();
        Status("Stopping...");
    }

    // ── watching the folder ──────────────────────────────────────────────────

    /// <summary>Picks up changes made outside this page (an editor saving, a file dropped in by the file
    /// manager, the game writing its own files). Events are coalesced and applied after a pause; while the game
    /// runs they are only noted, and applied when it stops or on Refresh.</summary>
    private void StartWatching()
    {
        StopWatching();
        string gameDir;
        try { gameDir = GameDir(); }
        catch { return; }
        if (!Directory.Exists(gameDir)) return;
        try
        {
            var watcher = new FileSystemWatcher(gameDir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024
            };
            void Note() => Dispatcher.UIThread.Post(() => { _dirty = true; _watchDebounce.Stop(); _watchDebounce.Start(); });
            watcher.Created += (_, _) => Note();
            watcher.Deleted += (_, _) => Note();
            watcher.Changed += (_, _) => Note();
            watcher.Renamed += (_, _) => Note();
            watcher.Error += (_, _) => Note();
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) { AppLog.LogError("files.watch", ex); }
    }

    private bool _dirty;

    private void StopWatching()
    {
        _watchDebounce.Stop();
        if (_watcher is null) return;
        try { _watcher.EnableRaisingEvents = false; _watcher.Dispose(); }
        catch { /* already gone */ }
        _watcher = null;
    }

    private void ApplyWatchedChanges()
    {
        if (!_dirty) return;
        if (_gameIndex is null) { _dirty = false; return; }
        if (_working) { _watchDebounce.Start(); return; }
        if (App.State.Instances.GetStatus(_packId) != MinecraftInstanceStatus.Idle)
        {
            if (!_heldWhileRunning) Status("Minecraft is running. The file list catches up when it stops, or press Refresh.");
            _heldWhileRunning = true;
            return;
        }
        _heldWhileRunning = false;
        _dirty = false;
        _ = RefreshAsync();
    }

    private void OnInstanceStateChanged(Guid packId)
    {
        if (packId != _packId || !_heldWhileRunning) return;
        if (App.State.Instances.GetStatus(packId) != MinecraftInstanceStatus.Idle) return;
        _watchDebounce.Stop();
        _watchDebounce.Start();
    }

    // ── shortcut chips ───────────────────────────────────────────────────────

    private static readonly (string Folder, string Hint)[] ShortcutFolders =
    [
        ("mods", "The jars this instance loads"),
        ("config", "Per-mod settings"),
        ("kubejs", "KubeJS scripts"),
        ("defaultconfigs", "What a new world copies its config from"),
        ("saves", "Worlds"),
        ("screenshots", "Screenshots"),
        ("logs", "Game logs"),
        ("crash-reports", "Crash reports"),
        ("resourcepacks", "Resource packs"),
        ("shaderpacks", "Shader packs"),
    ];

    private void BuildShortcutStrip()
    {
        string gameDir;
        try { gameDir = GameDir(); }
        catch { return; }
        var chips = new List<FileChip>
        {
            new() { Label = "Instance root", Hint = "Everything this instance launches with", Path = "",
                    IsSelected = !_serverMode && GameView.CurrentRelativeDir.Length == 0 }
        };
        foreach (var (folder, hint) in ShortcutFolders)
        {
            if (!Directory.Exists(Path.Combine(gameDir, folder))) continue;
            chips.Add(new FileChip
            {
                Label = folder, Hint = hint, Path = folder,
                IsSelected = !_serverMode && string.Equals(GameView.CurrentRelativeDir, folder, StringComparison.OrdinalIgnoreCase)
            });
        }
        chips.Add(new FileChip
        {
            Label = "server override", IsServer = true, IsSelected = _serverMode,
            Hint = "Files laid over the mirror when you host a server from this instance: server-only mods, server.properties, ops.json."
        });
        ShortcutStrip.ItemsSource = chips;
    }

    private void OnShortcutClick(object? sender, PointerReleasedEventArgs e)
    {
        if ((sender as Control)?.Tag is not FileChip chip) return;
        if (chip.IsServer)
        {
            var dir = ServerOverrideDir();
            Directory.CreateDirectory(dir);
            _serverMode = true;
            GameHeaderTitle.Text = "Server Override";
            GameHeaderSub.Text = "Laid over the server mirror at launch";
            GameHeaderGlyph.Text = "";
            GameView.RootLabel = "server";
            GameView.GoTo("");
            _ = RefreshAsync();
            Status("Showing " + dir);
            return;
        }
        if (_serverMode)
        {
            _serverMode = false;
            GameHeaderTitle.Text = "Game";
            GameHeaderSub.Text = "Every file in this instance";
            GameHeaderGlyph.Text = "";
            GameView.RootLabel = "game";
            _ = LeaveServerModeAsync(chip.Path);
            return;
        }
        GameView.GoTo(chip.Path);
        BuildShortcutStrip();
    }

    private async Task LeaveServerModeAsync(string folder)
    {
        await RefreshAsync();
        if (_serverMode) return;
        GameView.GoTo(folder);
        BuildShortcutStrip();
    }

    // ── filter chips ─────────────────────────────────────────────────────────

    private void BuildFilterStrip()
    {
        FileChip K(string label, string hint, FileKind? kind) => new() { Label = label, Hint = hint, Kind = kind, IsSelected = _kindFilter == kind };
        FileChip S(string label, string hint, SyncFilterKind sync) => new() { Label = label, Hint = hint, Sync = (int)sync, IsSelected = _syncFilter == sync };
        FilterStrip.ItemsSource = new List<FileChip>
        {
            K("all", "Every kind of file", null),
            K("text", "Configs, scripts, anything the built-in editor opens", FileKind.Text),
            K("jars", "Mods and archives", FileKind.Jar),
            K("images", "Textures and screenshots", FileKind.Image),
            K("world data", "Region files, level data, NBT", FileKind.WorldData),
            K("logs", "Logs and crash reports", FileKind.Log),
            K("other", "Everything else", FileKind.Other),
            S("any state", "No sync filter", SyncFilterKind.Any),
            S("shared", "Uploaded with this instance", SyncFilterKind.Shared),
            S("local", "A rule keeps these on this computer", SyncFilterKind.Local),
            S("ignored", "Never uploaded, never downloaded", SyncFilterKind.Ignored),
            S("private", "Held back from upload by policy, whatever the rules say", SyncFilterKind.Private),
            S("unruled", "No rule matches these at all", SyncFilterKind.Unruled),
        };
    }

    private void OnFilterChipClick(object? sender, PointerReleasedEventArgs e)
    {
        if ((sender as Control)?.Tag is not FileChip chip) return;
        if (chip.Sync is { } sync) _syncFilter = (SyncFilterKind)sync;
        else _kindFilter = chip.Kind;
        BuildFilterStrip();
        // A chip only filters what is shown: re-list, don't re-read.
        RelistPanes();
    }

    private bool PassesFilters(InstanceFileEntry entry)
    {
        if (_kindFilter is { } kind && FileKinds.KindOf(entry.RelativePath) != kind) return false;
        return _syncFilter switch
        {
            SyncFilterKind.Shared => entry.IsShared,
            SyncFilterKind.Local => entry.IsLocal,
            SyncFilterKind.Ignored => entry.IsIgnored,
            SyncFilterKind.Private => entry.IsPrivate,
            SyncFilterKind.Unruled => !entry.IsShared && !entry.IsLocal && !entry.IsIgnored,
            _ => true
        };
    }

    // ── sorting ──────────────────────────────────────────────────────────────

    private MenuItem? _sortName, _sortDate, _sortSize, _sortDesc;

    private void BuildSortMenu()
    {
        MenuItem Pick(string header, InstanceFilesSort field)
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, GroupName = "filesort" };
            item.Click += (_, _) =>
            {
                _sortField = field;
                // Biggest and newest first is what someone switching to those columns is asking for.
                _sortDescending = field != InstanceFilesSort.Name;
                ApplySort();
            };
            return item;
        }
        _sortName = Pick("Name", InstanceFilesSort.Name);
        _sortDate = Pick("Last Modified", InstanceFilesSort.Date);
        _sortSize = Pick("Size (folders measured)", InstanceFilesSort.Size);
        _sortDesc = new MenuItem { Header = "Largest / Newest First", ToggleType = MenuItemToggleType.CheckBox };
        _sortDesc.Click += (_, _) => { _sortDescending = !_sortDescending; ApplySort(); };
        SortMenu.Items.Clear();
        SortMenu.Items.Add(_sortName);
        SortMenu.Items.Add(_sortDate);
        SortMenu.Items.Add(_sortSize);
        SortMenu.Items.Add(new Separator());
        SortMenu.Items.Add(_sortDesc);
        UpdateSortMenu();
    }

    private void UpdateSortMenu()
    {
        if (_sortName is null) return;
        _sortName.IsChecked = _sortField == InstanceFilesSort.Name;
        _sortDate!.IsChecked = _sortField == InstanceFilesSort.Date;
        _sortSize!.IsChecked = _sortField == InstanceFilesSort.Size;
        _sortDesc!.IsChecked = _sortDescending;
    }

    private void ApplySort()
    {
        GameView.SetSort(_sortField, _sortDescending);
        SharedView.SetSort(_sortField, _sortDescending);
        UpdateSortMenu();
    }

    // ── search box ───────────────────────────────────────────────────────────

    private void ApplySearchText()
    {
        var text = (SearchBox.Text ?? "").Trim();
        GameView.SetFilterText(text);
        SharedView.SetFilterText(text);
        UpdateSelectionBar();
    }

    // ── content search (grep) ────────────────────────────────────────────────

    private void OnToggleContentSearch(object? sender, RoutedEventArgs e)
    {
        var showing = ContentSearchBar.IsVisible;
        ContentSearchBar.IsVisible = !showing;
        if (showing) { ShowPanes(); return; }
        ContentQueryBox.Focus();
    }

    private async void OnRunContentSearch(object? sender, RoutedEventArgs e)
    {
        var query = (ContentQueryBox.Text ?? "").Trim();
        if (query.Length < 2) { Status("Type at least two characters to search inside files."); return; }
        if (_working) { Status("Something else is still running."); return; }

        _workCts?.Cancel();
        _workCts = new CancellationTokenSource();
        var ct = _workCts.Token;

        SearchResultsList.ItemsSource = null;
        ShowSearchResults();
        SearchStateLabel.Text = $"Reading every text file in {_pack.Name} for '{query}'.";
        SearchResultsSub.Text = "Searching...";
        SetBusy(true, $"Searching every file for '{query}'...", cancellable: true);
        try
        {
            var gameDir = GameDir();
            var packName = _pack.Name;
            var packId = _packId;
            var result = await Task.Run(() =>
            {
                var entries = CollectSearchableFiles(gameDir, packId, packName, ct);
                return (Files: entries.Count, Hits: ConfigHubService.SearchContents(entries, query, MaxContentHits, null, ct));
            }, ct);

            var rows = result.Hits.Hits.Select(h => new FileContentHit
            {
                RelativePath = h.File.RelativePath, FullPath = h.File.FullPath, Line = h.Line, LineNumber = h.LineNumber
            }).ToList();
            SearchResultsList.ItemsSource = rows;
            SearchStateLabel.Text = rows.Count == 0
                ? "Nothing contains that. No text file in this instance has that in it. Binary files (jars, images, region files) are never read."
                : "";
            SearchResultsSub.Text = $"{rows.Count} hit(s) for '{query}' in {result.Hits.FilesRead} file(s)" +
                                    (result.Hits.Skipped > 0 ? $" · {result.Hits.Skipped} skipped (too large or unreadable)" : "");
            Status($"{rows.Count} hit(s) across {result.Files} searchable file(s).");
            AppLog.Log("files", $"Content search for '{query}' in {_pack.Name}: {rows.Count} hit(s).");
        }
        catch (OperationCanceledException)
        {
            SearchStateLabel.Text = "Search stopped.";
            SearchResultsSub.Text = "";
            Status("Search stopped.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.search", ex);
            SearchStateLabel.Text = "The instance could not be read to the end.";
            Status("The search could not finish. The details are in the launcher log.");
        }
        finally { SetBusy(false); }
    }

    /// <summary>Every text file in the instance worth searching, as Config hub entries so its searcher works
    /// unchanged. Binary files are dropped up front; grepping a 40 MB region file finds nothing and takes ages.</summary>
    private static List<ConfigHubService.Entry> CollectSearchableFiles(string gameDir, Guid packId, string packName, CancellationToken ct)
    {
        var entries = new List<ConfigHubService.Entry>();
        if (!Directory.Exists(gameDir)) return entries;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(gameDir, "*", SearchOption.AllDirectories); }
        catch { return entries; }
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            string rel;
            try { rel = Path.GetRelativePath(gameDir, file).Replace('\\', '/'); }
            catch { continue; }
            if (FileKinds.KindOf(rel) != FileKind.Text) continue;
            var top = rel.Split('/')[0];
            if (top is "libraries" or "versions" or "assets" or ".mixin.out" or "node_modules") continue;
            FileInfo fi;
            try { fi = new FileInfo(file); } catch { continue; }
            if (fi.Length > ConfigHubService.MaxInspectBytes) continue;
            var kind = top.ToLowerInvariant() switch
            {
                "kubejs" => ConfigHubService.FileKind.KubeJs,
                "defaultconfigs" => ConfigHubService.FileKind.DefaultConfigs,
                "logs" => ConfigHubService.FileKind.KubeJsLog,
                _ => ConfigHubService.FileKind.Config
            };
            entries.Add(new ConfigHubService.Entry(packId, packName, rel, file, fi.Length, fi.LastWriteTimeUtc, kind));
        }
        return entries;
    }

    private void OnSearchResultActivated(object? sender, TappedEventArgs e)
    {
        if (SearchResultsList.SelectedItem is not FileContentHit row) return;
        OpenInEditor(row.RelativePath, GameView);
    }

    private void ShowSearchResults()
    {
        PaneGrid.IsVisible = false;
        TrashPanel.IsVisible = false;
        SearchResultsPanel.IsVisible = true;
    }

    private void ShowPanes()
    {
        SearchResultsPanel.IsVisible = false;
        TrashPanel.IsVisible = false;
        PaneGrid.IsVisible = true;
    }

    // ── selection bar ────────────────────────────────────────────────────────

    private void UpdateSelectionBar()
    {
        var entries = _activePane.SelectedEntries;
        if (entries.Count == 0) { SelectionBar.IsVisible = false; return; }
        var files = entries.Count(en => !en.IsFolder);
        var folders = entries.Count - files;
        var bytes = entries.Sum(en => en.Size);
        var parts = new List<string>();
        if (files > 0) parts.Add($"{files} file(s)");
        if (folders > 0) parts.Add($"{folders} folder(s)");
        // Only show a byte total once every selected row has a size; a partial sum would mislead.
        var sizeKnown = entries.All(en => !en.IsFolder || en.Size > 0);
        var label = string.Join(" and ", parts) + " selected";
        if (sizeKnown && bytes > 0) label += $" · {ConfigHubService.FormatSize(bytes)}";
        SelectionLabel.Text = label;
        UpdateShareButton(entries);
        SelectionBar.IsVisible = true;
    }

    /// <summary>Share (accent) while anything selected is unshared; once everything is shared the button reads
    /// Unshare in the plain style. In the Shared pane it is always Unshare.</summary>
    private void UpdateShareButton(IReadOnlyList<InstanceFileEntry> entries)
    {
        if (_serverMode) { ShareButton.IsVisible = false; return; }   // rules do not reach the server-override folder
        var unshare = ReferenceEquals(_activePane, SharedView) || entries.All(en => en.IsShared);
        var n = entries.Count;
        ShareButton.Content = (unshare ? "Unshare" : "Share") + (n == 1 ? "" : $" {n} Items");
        ShareButton.Classes.Set("primary", !unshare);
        ShareButton.Classes.Set("ghost", unshare);
        if (_canWrite)
            ToolTip.SetTip(ShareButton, unshare
                ? "Stop sharing the selection. The files stay on this computer."
                : "Mark the selection shared. It uploads with this instance. Nothing moves.");
        ShareButton.IsVisible = true;
    }

    private void OnShareButton(object? sender, RoutedEventArgs e)
    {
        if (!RequireWrite()) return;
        if (ReferenceEquals(_activePane, SharedView)) { OnMoveSharedToGame(); return; }
        var entries = GameView.SelectedEntries;
        if (entries.Count == 0) { Status("Select a file first."); return; }
        if (entries.All(en => en.IsShared))
            WriteRules(entries.Select(en => en.RelativePath).ToList(), RuleAction.Local,
                $"Removed {entries.Count} item(s) from sync. They stay on this computer.");
        else
            AddQuickRule(RuleAction.Shared, folderMode: false);
    }

    private void OnSelectAll(object? sender, RoutedEventArgs e) => _activePane.SelectAll();
    private void OnClearSelection(object? sender, RoutedEventArgs e) => _activePane.ClearSelection();

    // ── context menus ────────────────────────────────────────────────────────

    private void FillGameMenu(ContextMenu menu)
    {
        _activePane = GameView;
        UpdateSelectionBar();
        var selection = GameView.SelectedEntries;
        var any = selection.Count > 0;
        var single = selection.Count == 1 ? selection[0] : null;
        var w = _canWrite;
        string? why = w ? null : WhyReadOnly;
        var ruleOk = w && any && !_serverMode;
        menu.Items.Add(InstanceTabHelp.Item("Edit File", () => EditFirstSelected(GameView), "", enabled: single is { IsFolder: false }));
        menu.Items.Add(InstanceTabHelp.Item("Open with Desktop", () => OnOpenWithShell(), enabled: single is not null));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Share", () => AddQuickRule(RuleAction.Shared, false), enabled: ruleOk, tip: why ?? "Mark the selection shared. It uploads with this instance. Nothing moves."));
        menu.Items.Add(InstanceTabHelp.Item("Add Rule: > Shared", () => AddQuickRule(RuleAction.Shared, false), enabled: ruleOk, tip: why));
        menu.Items.Add(InstanceTabHelp.Item("Add Rule: Ignored", () => AddQuickRule(RuleAction.Ignored, false), enabled: ruleOk, tip: why));
        menu.Items.Add(InstanceTabHelp.Item("Add Rule for Parent Folder", () => AddQuickRule(RuleAction.Shared, true), enabled: ruleOk, tip: why));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("New File...", () => OnNewFile(), "", enabled: w, tip: why));
        menu.Items.Add(InstanceTabHelp.Item("New Folder...", () => OnNewFolder(), "", enabled: w, tip: why));
        menu.Items.Add(InstanceTabHelp.Item("Rename...", () => _ = RenameSelectedAsync(GameView), "", enabled: w && any, tip: why, gesture: "F2"));
        menu.Items.Add(InstanceTabHelp.Item("Copy Full Path", () => _ = CopySelectedPathAsync(GameView), "", enabled: any));
        menu.Items.Add(InstanceTabHelp.Item("Show in Folder", () => RevealSelected(GameView), ""));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Zip Selection...", () => OnBulkZip(null, new RoutedEventArgs()), enabled: any));
        if (single is { IsFolder: false } z && z.RelativePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            menu.Items.Add(InstanceTabHelp.Item("Extract Here...", () => OnExtractHere(), enabled: w, tip: why));
        menu.Items.Add(InstanceTabHelp.Item("Copy to Other Instances...", () => OnBulkCopyToInstances(null, new RoutedEventArgs()), "", enabled: any));
        menu.Items.Add(InstanceTabHelp.Item("Move to Folder...", () => OnBulkMove(null, new RoutedEventArgs()), enabled: w && any, tip: why));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Delete...", () => OnBulkDelete(null, new RoutedEventArgs()), "", danger: true, enabled: w && any, tip: why, gesture: "Delete"));
    }

    private void FillSharedMenu(ContextMenu menu)
    {
        _activePane = SharedView;
        UpdateSelectionBar();
        var any = SharedView.SelectedEntries.Count > 0;
        var w = _canWrite;
        string? why = w ? null : WhyReadOnly;
        menu.Items.Add(InstanceTabHelp.Item("Unshare", () => OnMoveSharedToGame(), enabled: w && any, tip: why ?? "Stop uploading this file. It stays on this computer."));
        menu.Items.Add(InstanceTabHelp.Item("Edit File", () => EditFirstSelected(SharedView), "", enabled: SharedView.SelectedEntry is { IsFolder: false }));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Rename...", () => _ = RenameSelectedAsync(SharedView), "", enabled: w && any, tip: why, gesture: "F2"));
        menu.Items.Add(InstanceTabHelp.Item("Copy Full Path", () => _ = CopySelectedPathAsync(SharedView), "", enabled: any));
        menu.Items.Add(InstanceTabHelp.Item("Show in Folder", () => RevealSelected(SharedView), ""));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Zip Selection...", () => OnBulkZip(null, new RoutedEventArgs()), "", enabled: any));
        menu.Items.Add(InstanceTabHelp.Item("Copy to Other Instances...", () => OnBulkCopyToInstances(null, new RoutedEventArgs()), "", enabled: any));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Delete from Disk...", () => OnBulkDelete(null, new RoutedEventArgs()), "", danger: true,
            enabled: w && any, tip: why ?? "Deletes the file itself, not just its shared rule", gesture: "Delete"));
    }

    private MenuFlyout SortMenu => (MenuFlyout)SortButton.Flyout!;
    private MenuFlyout NewMenu => (MenuFlyout)NewButton.Flyout!;

    private void BuildNewMenu()
    {
        NewMenu.Items.Clear();
        NewMenu.Items.Add(InstanceTabHelp.Item("New File...", () => { _activePane = _activePane ?? GameView; OnNewFile(); }, ""));
        NewMenu.Items.Add(InstanceTabHelp.Item("New Folder...", () => { _activePane = _activePane ?? GameView; OnNewFolder(); }, ""));
    }

    // ── opening things ───────────────────────────────────────────────────────

    private void EditFirstSelected(FileFolderPane view)
    {
        var selected = view.SelectedEntries.FirstOrDefault(e => !e.IsFolder);
        if (selected is null) { Status("Select a file to edit."); return; }
        OpenInEditor(selected.RelativePath, view);
    }

    private void OpenInEditor(string relativePath, FileFolderPane view)
    {
        try
        {
            var full = AbsolutePathFor(view, relativePath);
            if (full is null) { Status("That path is not inside this instance."); return; }
            if (!File.Exists(full)) { Status("That file is no longer there."); return; }
            if (TextFileService.IsKnownBinary(full) || OpenInEditorTab is null)
            {
                // Not editable here: images open in their viewer, anything runnable is shown in the file manager.
                if (!SafeLaunch.OpenFile(full)) Status("The desktop would not open that.");
                return;
            }
            OpenInEditorTab(full);
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.open", ex);
            Status("Could not open that file. The details are in the launcher log.");
        }
    }

    private void OnOpenWithShell()
    {
        var entry = _activePane.SelectedEntry;
        if (entry is null) { Status("Select a file first."); return; }
        var full = AbsolutePathFor(_activePane, entry.RelativePath);
        if (full is null || !SafeLaunch.OpenFile(full)) Status("The desktop would not open that.");
    }

    private void OnOpenGameFolder(object? sender, RoutedEventArgs e)
    {
        // The right pane has no folder of its own, so its button opens the instance folder; the left one
        // opens the folder it is showing.
        var dir = ReferenceEquals(sender, OpenSharedButton)
            ? GameDir()
            : FolderInside(PaneRoot(GameView), GameView.CurrentRelativeDir) ?? GameDir();
        OpenInFileManager(dir);
    }

    private void RevealSelected(FileFolderPane view)
    {
        var entry = view.SelectedEntry;
        if (entry is null) { OpenInFileManager(FolderInside(PaneRoot(view), view.CurrentRelativeDir) ?? GameDir()); return; }
        var full = AbsolutePathFor(view, entry.RelativePath);
        if (full is null || !SafeLaunch.RevealFile(full)) Status("Could not open the file manager there.");
    }

    private void OpenInFileManager(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            if (!SafeLaunch.OpenFolder(path)) Status("Could not open that folder.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.explorer", ex);
            Status("Could not open that folder.");
        }
    }

    private async Task CopySelectedPathAsync(FileFolderPane view)
    {
        var entry = view.SelectedEntry;
        if (entry is null) { Status("Select a file first."); return; }
        var full = AbsolutePathFor(view, entry.RelativePath);
        if (full is null) { Status("That path is not inside this instance."); return; }
        Status(await InstanceTabHelp.CopyTextAsync(this, full) ? "Path copied." : "Could not reach the clipboard.");
    }

    // ── rules ────────────────────────────────────────────────────────────────

    private async void OnEditRules(object? sender, RoutedEventArgs e)
    {
        try
        {
            await InstanceFilesRulesCard.ShowAsync(PackRoot(), _pack.Name, _pack.IsShared ? _packId : null, _isOwner);
            // The card may have rewritten the rules; the files did not change, but the index holds the rule matches.
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.rules", ex);
            Status("The rules could not be shown. The details are in the launcher log.");
        }
    }

    private async void OnApplyRules(object? sender, RoutedEventArgs e)
    {
        SetBusy(true, "Checking every file against the rules...");
        try
        {
            await RefreshAsync();
            var matched = _gameIndex?.SharedFileCount ?? 0;
            Status(matched > 0
                ? $"{matched} file(s) match a shared rule and go up with the next upload."
                : "No file matches a shared rule, so an upload would send nothing.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.apply-rules", ex);
            Status("Could not read the instance. The details are in the launcher log.");
        }
        finally { SetBusy(false); }
    }

    private void OnMoveSharedToGame()
    {
        if (!RequireWrite()) return;
        var paths = SharedView.SelectedEntries.Select(en => en.RelativePath).ToList();
        if (paths.Count == 0) { Status("Select a file first."); return; }
        WriteRules(paths, RuleAction.Local, $"Removed {paths.Count} item(s) from sync.");
    }

    private void AddQuickRule(RuleAction action, bool folderMode)
    {
        if (!RequireWrite()) return;
        if (_serverMode) { Status("The server-override folder is outside the sync tree. Rules do not apply to it."); return; }
        var entries = GameView.SelectedEntries;
        if (entries.Count == 0) { Status("Select a file first."); return; }
        var patterns = new List<string>();
        foreach (var entry in entries)
        {
            var path = entry.RelativePath;
            if (folderMode)
            {
                var parts = path.Split('/');
                patterns.Add(parts.Length > 1 ? parts[0] + "/" : path);
            }
            // A folder rule needs a trailing '/' so the matcher expands it to '/**' and covers the folder's
            // contents; without it only the folder name itself matches.
            else patterns.Add(entry.IsFolder ? path.TrimEnd('/') + "/" : path);
        }
        var what = action switch
        {
            RuleAction.Shared => $"Marked {entries.Count} item(s) as shared.",
            RuleAction.Ignored => $"Marked {entries.Count} item(s) as ignored.",
            _ => $"Added a rule for {entries.Count} item(s)."
        };
        WriteRules(patterns, action, what);
    }

    /// <summary>Writes one rule per path, replacing any rule already covering it. Nothing on disk changed, so the
    /// panes just re-classify.</summary>
    private void WriteRules(IReadOnlyList<string> paths, RuleAction action, string message)
    {
        try
        {
            var packRoot = PackRoot();
            var gameDir = GameDir();
            var rules = App.State.Rules.Load(packRoot);
            foreach (var rel in paths)
            {
                // Rules travel with a shared instance, so only paths inside it become rules.
                if (PathSafety.ResolveInside(gameDir, rel.TrimEnd('/')) is not { } full)
                {
                    AppLog.Log("files", $"Skipped a rule for '{rel}': it is not a path inside the instance.");
                    continue;
                }
                var isDir = Directory.Exists(full);
                var pattern = isDir ? rel.TrimEnd('/') + "/" : rel;
                rules.RemoveAll(r => string.Equals(r.Pattern.TrimEnd('/'), pattern.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
                rules.Insert(0, new PackRule { Pattern = pattern, Action = action });
            }
            App.State.Rules.Save(packRoot, rules);
            Status(message);
            _ = RefreshAsync().ContinueWith(_ => Dispatcher.UIThread.Post(() => Status(message)));
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.rules", ex);
            Status("Could not save the rules. The details are in the launcher log.");
        }
    }

    // ── plumbing ─────────────────────────────────────────────────────────────

    private bool RequireWrite()
    {
        if (_canWrite) return true;
        Status("You have read-only access to this instance.");
        return false;
    }

    private bool RequireIdle()
    {
        if (_working) { Status("Something else is still running here."); return false; }
        if (PackJobs.IsRunning(_packId))
        {
            Status("This instance is busy with a transfer. Wait for it to finish.");
            return false;
        }
        return true;
    }

    /// <summary>Runs one long file operation as a pack job, so it shows up and can be stopped wherever
    /// transfers do, and reports through ProgressHub.</summary>
    private async Task RunLongAsync(string label, Func<PackJob, IProgress<string>, Task> work)
    {
        var job = PackJobs.Start(_packId, PackJobKind.Sync, label);
        SetBusy(true, label + "...", cancellable: true);
        ProgressHub.Indeterminate(_packId, label);
        var report = new Progress<string>(line =>
        {
            Status($"{label} · {line}");
            ProgressHub.Indeterminate(_packId, label, line);
        });
        try { await work(job, report); }
        catch (OperationCanceledException) { Status(label + " stopped. Anything already written was left in place."); }
        catch (Exception ex)
        {
            AppLog.LogError("files.job", ex);
            Status(label + " failed. The details are in the launcher log.");
        }
        finally
        {
            PackJobs.Finish(job);
            ProgressHub.Clear(_packId);
            SetBusy(false);
        }
    }

    private static string Slug(string name)
    {
        var chars = name.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-').ToArray();
        return new string(chars).Trim('-');
    }
}
