using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.ContentLibraryUi;

namespace CloudLauncher.Views;

/// <summary>
/// The master page the Resource packs and Shader packs pages share: header, actions, divider, folder
/// strip, list, status line. Lists every pack of its kind on this PC (the launcher's library plus what
/// each instance holds) with one control per row for the "on by default" bit, and files them into
/// folders you make (a saved view; nothing moves on disk). The subclass scans, builds the rows and
/// their menus; this class does everything the two pages have in common.
/// </summary>
public abstract class ContentLibraryPage : UserControl, IShellPage, IRefreshable
{
    // ── what a kind supplies ─────────────────────────────────────────────────

    protected abstract string LogName { get; }
    protected abstract string Title { get; }
    protected abstract string Subtitle { get; }
    /// <summary>"resource pack", for sentences.</summary>
    protected abstract string Noun { get; }
    /// <summary>"resource pack(s)", for the count.</summary>
    protected abstract string CountNoun { get; }
    protected abstract string FilterPlaceholder { get; }
    protected abstract string ImportTip { get; }
    /// <summary>The import card's kind for this page, or null to copy straight into the library.</summary>
    protected virtual ImportContentKind? ImportKind => null;
    protected abstract string RefreshTip { get; }
    protected abstract string LoadingLine { get; }
    protected abstract string EmptyTitle { get; }
    protected abstract string EmptyBody { get; }
    protected abstract string FilteredBody { get; }
    protected abstract string ReadFailed { get; }
    protected abstract string OfflineNote { get; }
    protected abstract string StaleLead { get; }
    protected abstract string FolderEmptyBody { get; }
    protected abstract LibraryKind Kind { get; }
    protected abstract ContentLibraryControl RowControl { get; }
    protected abstract string SortLabel { get; }
    protected abstract IReadOnlyList<(string Label, string Tag)> SortModes { get; }

    /// <summary>Whether switched-on rows come first whatever the sort. Worlds says no: Windows sorts
    /// them by the chosen sort alone.</summary>
    protected virtual bool DefaultsFirst => true;
    protected abstract string SortTag { get; set; }
    protected abstract Dictionary<string, List<string>> FolderMap { get; }
    protected abstract void CreateFolderInSettings(string name);
    protected abstract void AddToFolderInSettings(string folder, string key);
    protected abstract bool RenameFolderInSettings(string oldName, string newName);
    protected abstract void DeleteFolderInSettings(string name);
    protected abstract void OpenFolderOf(PackSummary pack);
    protected abstract string FolderMenuLabel(string instanceName);
    protected abstract string OpenFolderTip(PackSummary? pack);
    protected abstract (string Label, string Url)[] StoreSites { get; }

    /// <summary>Opens the launcher's own store browser for this kind and returns true; false (the default)
    /// falls back to the menu of store websites.</summary>
    protected virtual bool OpenStoreBrowser() => false;
    protected abstract bool IsDroppable(string path);

    /// <summary>The scan, on a worker thread: reads every instance and the library, keeps its model,
    /// fills <see cref="Facts"/> and returns one row per item.</summary>
    protected abstract List<ContentLibraryRow> Scan(CancellationToken ct);

    protected abstract MenuFlyout? BuildRowMenu(ContentLibraryRow row, bool full);
    protected abstract Task ToggleRowAsync(ContentLibraryRow row, bool wanted);
    protected abstract void OpenRow(ContentLibraryRow row);
    protected abstract void ModelFailedCount(out int failed);
    protected abstract Task DeleteKeyAsync(ContentLibraryRow row);
    protected abstract Task RenameRowAsync(ContentLibraryRow row);

    /// <summary>Row key to the numbers the sort uses. Replaced by the subclass at the end of a scan.</summary>
    protected Dictionary<string, ContentLibraryFacts> Facts { get; set; } = new();

    /// <summary>A second note after the age note, for the conflict line.</summary>
    protected string? ExtraNote { get; set; }

    /// <summary>Called after the rows are in, for work that opens files (icons).</summary>
    protected virtual Task AfterLoadAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>The scope or the list of instances changed; the subclass can refresh banners.</summary>
    protected virtual void OnFilteredChanged() { }

    /// <summary>The one instance row actions can open a folder for.</summary>
    protected PackSummary? ScopedPack() =>
        _scopePackId is Guid id ? Packs.FirstOrDefault(p => p.Id == id) : null;

    protected PackSummary? SoleInstance() => Packs.Count == 1 ? Packs[0] : null;
    protected Guid? ScopePackId => _scopePackId;

    // ── state ────────────────────────────────────────────────────────────────

    protected List<PackSummary> Packs { get; private set; } = new();
    protected readonly ObservableCollection<ContentLibraryRow> All = new();
    protected ContentLibraryList PackList { get; } = new();
    protected ContentControl BannerSlot { get; } = new();
    protected CancellationTokenSource? ScanCts { get; private set; }

    private readonly ModStatePanel _panel = new();
    private readonly TextBox _search = new() { Width = 220 };
    private readonly Button _importButton = new();
    private readonly Button _openFolderButton = new() { Content = "" };
    private readonly Button _refreshButton = new() { Content = "" };
    private readonly Button _sortButton = new() { Content = "" };
    private readonly ComboBox _scopeBox = new() { Width = 240 };
    private readonly StackPanel _chipStrip = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
    private readonly ProgressBar _busyBar = new() { IsIndeterminate = true, Width = 140, Height = 4, IsVisible = false,
        VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
    private readonly Button _cancelButton = new() { Content = "Cancel", IsVisible = false, Padding = new(10, 2), MinHeight = 0,
        Margin = new(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    private bool _filling;
    private Guid? _scopePackId;
    private string? _activeFolder;
    private string? _staleNote;
    private bool _busy;
    private int _lastCount = -1;
    private List<ContentLibraryChip> _chips = new();

    private const string NewFolderChipId = ":new";

    protected ContentLibraryPage()
    {
        _importButton.Classes.Add("primary");
        _importButton.Click += OnImport;
        _openFolderButton.Click += OnOpenFolder;
        _refreshButton.Click += async (_, _) => await LoadSafeAsync(force: true);
        _sortButton.Click += OnSortClick;
        _scopeBox.SelectionChanged += OnScopeChanged;
        _cancelButton.Click += (_, _) =>
        {
            ScanCts?.Cancel();
            Busy(false);
            Note("Scan stopped.");
        };
        foreach (var b in new[] { _openFolderButton, _refreshButton, _sortButton })
        {
            b.Classes.Add("icon");
            b.Classes.Add("ghost");
        }
        _status.Classes.Add("caption");
        _count.Classes.Add("caption");
        _panel.RetryRequested += () => _ = LoadSafeAsync(force: true);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(KeyDownEvent, OnKeys, RoutingStrategies.Tunnel);

        AttachedToVisualTree += (_, _) => App.State.ConnectivityChanged += OnConnectivityChanged;
        DetachedFromVisualTree += (_, _) =>
        {
            App.State.ConnectivityChanged -= OnConnectivityChanged;
            ScanCts?.Cancel();
        };
    }

    /// <summary>Builds the controls. The subclass constructor calls this once, after its own fields
    /// are set (the abstract text properties are read here).</summary>
    protected void Build()
    {
        PackList.Configure(new ContentLibraryHost
        {
            Open = OpenRow,
            Toggled = ToggleRowAsync,
            RowControl = RowControl,
            Menu = BuildRowMenu
        });

        var title = new TextBlock { Text = Title };
        title.Classes.Add("h1");
        var sub = new TextBlock { Text = Subtitle, TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 0) };
        sub.Classes.Add("muted");
        var header = new StackPanel { Margin = new(28, 22, 28, 14), Children = { title, sub } };

        // Actions: the one accent button, Browse, then the filter and the utilities.
        _importButton.Content = IconText("", "Import");
        ToolTip.SetTip(_importButton, ImportTip);
        var browse = new Button { Content = IconText("", "Browse"), Margin = new(8, 0, 0, 0) };
        browse.Classes.Add("ghost");
        browse.Click += (_, _) => { if (!OpenStoreBrowser()) ShowStoresMenu(browse); };
        _search.Watermark = FilterPlaceholder;
        _search.InnerLeftContent = new TextBlock { Text = "", FontSize = 13, Margin = new(10, 0, 2, 0),
            Classes = { "icon" } };
        _search.TextChanged += (_, _) => ApplyFilter();
        ToolTip.SetTip(_search, "Filter by name, file or instance (Ctrl+F)");
        ToolTip.SetTip(_refreshButton, RefreshTip);
        UpdateScopeDependentTips();
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
            Children = { _search, _openFolderButton, _refreshButton }
        };
        var actions = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new(28, 0, 28, 12) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { _importButton, browse } };
        actions.Children.Add(left);
        Grid.SetColumn(right, 1);
        actions.Children.Add(right);

        var divider = new Avalonia.Controls.Shapes.Rectangle();
        divider.Classes.Add("divider");

        // Sort, instance scope, folders.
        ToolTip.SetTip(_sortButton, SortLabel);
        ToolTip.SetTip(_scopeBox, "Narrow the page to one instance: only that instance's packs are listed");
        var strip = new Grid { ColumnDefinitions = new("Auto,*"), Margin = new(28, 12, 28, 14) };
        var sortArea = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center, Children = { _sortButton, _scopeBox }
        };
        var chipScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalAlignment = VerticalAlignment.Center,
            Content = _chipStrip
        };
        Grid.SetColumn(chipScroll, 1);
        strip.Children.Add(sortArea);
        strip.Children.Add(chipScroll);

        // Content: an optional banner over the list, with the state panel on top of the list.
        var listArea = new Grid { Children = { PackList, _panel } };
        var content = new Grid { RowDefinitions = new("Auto,*"), Margin = new(28, 0, 28, 16) };
        BannerSlot.Margin = new(0, 0, 0, 10);
        content.Children.Add(BannerSlot);
        Grid.SetRow(listArea, 1);
        content.Children.Add(listArea);

        // Status line: the sentence, then the count and the progress.
        var statusBar = new DockPanel { Margin = new(28, 8, 28, 10) };
        DockPanel.SetDock(_count, Dock.Right);
        DockPanel.SetDock(_cancelButton, Dock.Right);
        DockPanel.SetDock(_busyBar, Dock.Right);
        statusBar.Children.Add(_count);
        statusBar.Children.Add(_cancelButton);
        statusBar.Children.Add(_busyBar);
        statusBar.Children.Add(_status);

        var root = new Grid { RowDefinitions = new("Auto,Auto,Auto,Auto,*,Auto") };
        root.Children.Add(header);
        Grid.SetRow(actions, 1);
        Grid.SetRow(divider, 2);
        Grid.SetRow(strip, 3);
        Grid.SetRow(content, 4);
        Grid.SetRow(statusBar, 5);
        root.Children.Add(actions);
        root.Children.Add(divider);
        root.Children.Add(strip);
        root.Children.Add(content);
        root.Children.Add(statusBar);
        Content = root;
    }

    private static StackPanel IconText(string glyph, string text)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 13, Margin = new(0, 0, 6, 0), Classes = { "icon" } };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { icon, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } }
        };
    }

    public abstract ShellNav Nav { get; }

    public void OnShown() => _ = LoadSafeAsync();

    public Task RefreshAsync() => LoadAsync(force: true);

    // ── loading ──────────────────────────────────────────────────────────────

    private async Task LoadSafeAsync(bool force = false)
    {
        try { await LoadAsync(force); }
        catch (Exception ex) { Fail(ReadFailed, ex); }
    }

    /// <summary>Reads the instance list, then scans on a worker, then puts the rows in place without
    /// replacing the ones already on screen.</summary>
    protected async Task LoadAsync(bool force = false)
    {
        ScanCts?.Cancel();
        var cts = ScanCts = new CancellationTokenSource();
        var ct = cts.Token;

        var first = All.Count == 0;
        Busy(true);
        if (first)
        {
            _panel.Loading(LoadingLine);
            SetStatus(LoadingLine, false);
        }
        else SetStatus("Re-reading every instance...", false);

        try
        {
            await PrepareAsync(ct);
            var rows = await Task.Run(() => Scan(ct), ct);
            ct.ThrowIfCancellationRequested();
            Sync(All, rows, copyOver: true);
            Busy(false);
            ApplyFilter(announce: true);

            ModelFailedCount(out var failed);
            if (failed > 0) Note($"{failed} instance(s) could not be read. See the launcher log.");
            else if (_staleNote is { Length: > 0 } why) Note(why);

            await AfterLoadAsync(ct);
        }
        catch (OperationCanceledException) { if (ReferenceEquals(ScanCts, cts)) Busy(false); }
        catch (Exception ex)
        {
            Busy(false);
            AppLog.LogError(LogName, ex);
            if (All.Count == 0) _panel.Error(ReadFailed, "Try again, or see the launcher log.");
            SetStatus(ReadFailed, true);
        }
    }

    private async Task PrepareAsync(CancellationToken ct)
    {
        _staleNote = null;
        try
        {
            Packs = await App.State.Api.ListPacksQuickAsync(ct);
            _staleNote = App.State.Api.PackListStale is { Length: > 0 } why
                ? $"{StaleLead} - {why}."
                : null;
        }
        catch (OperationCanceledException) { throw; }
        catch (OfflineException ox)
        {
            _staleNote = ox.Reason is { Length: > 0 } reason ? $"{StaleLead} - {reason}." : $"{StaleLead}.";
        }
        catch (Exception ex)
        {
            AppLog.LogError(LogName, ex);
            _staleNote = "The instance list could not be refreshed; scanning the instances already known.";
        }
        RebuildScopeBox();
    }

    private void OnConnectivityChanged()
    {
        if (App.State.IsOffline && !_busy) Note(OfflineNote);
    }

    // ── the scope box ────────────────────────────────────────────────────────

    private void RebuildScopeBox()
    {
        try
        {
            _filling = true;
            var items = new List<ContentLibraryScope> { new(null, "All Instances") };
            items.AddRange(Packs.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => new ContentLibraryScope(p.Id, p.Name)));
            var keep = items.FirstOrDefault(i => i.Id == _scopePackId) ?? items[0];
            _scopePackId = keep.Id;
            _scopeBox.ItemsSource = items;
            _scopeBox.SelectedItem = keep;
        }
        catch (Exception ex) { AppLog.LogError(LogName + ".scope-box", ex); }
        finally { _filling = false; }
        UpdateScopeDependentTips();
    }

    private void OnScopeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        _scopePackId = (_scopeBox.SelectedItem as ContentLibraryScope)?.Id;
        ExtraNote = null;
        UpdateScopeDependentTips();
        _ = LoadSafeAsync();
    }

    private void UpdateScopeDependentTips() =>
        ToolTip.SetTip(_openFolderButton, OpenFolderTip(ScopedPack() ?? SoleInstance()));

    // ── sort ─────────────────────────────────────────────────────────────────

    private void OnSortClick(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var (label, tag) in SortModes)
        {
            var chosen = tag;
            var item = new MenuItem
            {
                Header = label, ToggleType = MenuItemToggleType.Radio, GroupName = "sort",
                IsChecked = string.Equals(SortTag, tag, StringComparison.Ordinal)
            };
            item.Click += (_, _) =>
            {
                SortTag = chosen;
                App.State.Settings.Save();
                ToolTip.SetTip(_sortButton, $"{SortLabel}: {label}");
                ApplyFilter();
            };
            menu.Items.Add(item);
        }
        menu.ShowAt(_sortButton);
    }

    private IEnumerable<ContentLibraryRow> Sorted(IEnumerable<ContentLibraryRow> rows)
    {
        var ordered = rows.OrderByDescending(r => DefaultsFirst && r.IsDefault);
        var tag = SortTag;
        return tag switch
        {
            "Name" => ordered.ThenBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            "Size" => ordered.ThenByDescending(r => FactsFor(r).SizeBytes)
                .ThenBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            "Pack" or "Instance" => ordered.ThenByDescending(r => FactsFor(r).Present)
                .ThenBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            _ => ordered.ThenByDescending(r => FactsFor(r).Modified)
                .ThenBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase)
        };
    }

    private ContentLibraryFacts FactsFor(ContentLibraryRow row) =>
        Facts.TryGetValue(row.Key, out var facts)
            ? facts
            : new ContentLibraryFacts(0, row.Item?.SizeBytes ?? 0, row.Item?.LastModified ?? DateTimeOffset.MinValue);

    // ── folders ──────────────────────────────────────────────────────────────

    private static readonly StringComparer MemberComparer = StringComparer.OrdinalIgnoreCase;

    private static bool IsReservedFolderName(string name) =>
        name.StartsWith(':') || name.StartsWith("team:", StringComparison.OrdinalIgnoreCase);

    protected string? FolderOf(string key)
    {
        foreach (var (name, members) in FolderMap)
            if (members.Contains(key)) return name;
        return null;
    }

    protected List<string>? MemberKeys(string? folder) =>
        folder is { Length: > 0 } && FolderMap.TryGetValue(folder, out var list) ? list : null;

    protected bool IsMember(string folder, string key) =>
        MemberKeys(folder) is { } members && members.Any(k => MemberComparer.Equals(k, key));

    protected void ForgetFolderMembership(string key)
    {
        foreach (var members in FolderMap.Values) members.RemoveAll(k => MemberComparer.Equals(k, key));
    }

    private string? ActiveUserFolder() =>
        _activeFolder is { Length: > 0 } folder && !IsReservedFolderName(folder) && FolderMap.ContainsKey(folder)
            ? folder
            : null;

    private void RebuildFolders()
    {
        try
        {
            var known = All.Select(r => r.Key).ToHashSet(MemberComparer);
            var chips = new List<ContentLibraryChip>
            {
                new("", "All", "", All.Count, _activeFolder is null, "Every pack on this page")
            };
            foreach (var name in FolderMap.Keys.OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase))
            {
                var count = FolderMap[name].Distinct(MemberComparer).Count(known.Contains);
                chips.Add(new ContentLibraryChip(name, name, "", count, _activeFolder == name,
                    $"Packs you filed under {name}. Folders are a saved view: nothing moves on disk."));
            }
            chips.Add(new ContentLibraryChip(NewFolderChipId, "New Folder", "", 0, false,
                "Create a folder to file packs under"));

            if (_activeFolder is { Length: > 0 } active && !FolderMap.ContainsKey(active))
            {
                _activeFolder = null;
                chips[0] = new ContentLibraryChip("", "All", "", All.Count, true, chips[0].Tip);
            }

            // Only repaint when something a chip shows changed.
            if (_chips.Count == chips.Count && _chips.Zip(chips).All(p =>
                    p.First.Id == p.Second.Id && p.First.Count == p.Second.Count && p.First.IsActive == p.Second.IsActive))
                return;
            _chips = chips;
            _chipStrip.Children.Clear();
            foreach (var chip in chips) _chipStrip.Children.Add(MakeChip(chip));
        }
        catch (Exception ex)
        {
            AppLog.LogError(LogName + ".folder-chips", ex);
            _chipStrip.Children.Clear();
        }
    }

    private Button MakeChip(ContentLibraryChip chip)
    {
        var inner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (chip.Icon.Length > 0)
            inner.Children.Add(new TextBlock { Text = chip.Icon, FontSize = 12, Classes = { "icon" } });
        inner.Children.Add(new TextBlock
        {
            Text = chip.Label, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = chip.IsActive ? FontWeight.SemiBold : FontWeight.Normal
        });
        if (chip.Count > 0)
        {
            var n = new TextBlock { Text = $"({chip.Count})", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            Res(n, TextBlock.ForegroundProperty, "TextTertiaryBrush");
            inner.Children.Add(n);
        }
        var button = new Button { Content = inner, Padding = new(13, 5) };
        Res(button, Button.BackgroundProperty, chip.IsActive ? "AccentSoftBrush" : "Surface2Brush");
        Res(button, Button.BorderBrushProperty, chip.IsActive ? "AccentBrush" : "BorderBrush");
        Res(button, TemplatedControl.ForegroundProperty, chip.IsActive ? "TextPrimaryBrush" : "TextSecondaryBrush");
        ToolTip.SetTip(button, chip.Tip);
        button.Click += (_, _) =>
        {
            if (chip.Id == NewFolderChipId) { _ = CreateFolderAsync(null); return; }
            _activeFolder = chip.Id.Length == 0 ? null : chip.Id;
            ApplyFilter();
        };
        if (chip.IsUserFolder)
        {
            var menu = new ContextMenu();
            menu.Items.Add(Item("Rename Folder...", () => _ = RenameFolderAsync(chip.Id)));
            menu.Items.Add(Item("Delete Folder...", () => _ = DeleteFolderAsync(chip.Id)));
            button.ContextMenu = menu;
        }
        return button;
    }

    protected async Task CreateFolderAsync(ContentLibraryRow? addThis)
    {
        var name = (await PromptAsync("Create Folder", "Folder name"))?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        if (IsReservedFolderName(name))
        {
            Fail("Names starting with ':' or 'team:' are reserved for the launcher's own chips.");
            return;
        }
        if (FolderMap.ContainsKey(name)) { Fail("A folder with that name already exists."); return; }

        CreateFolderInSettings(name);
        if (addThis is not null) AddToFolderInSettings(name, addThis.Key);
        App.State.Settings.Save();

        _activeFolder = name;
        ApplyFilter();
        Note(addThis is null
            ? $"Created the folder '{name}'."
            : $"Created the folder '{name}' and filed {addThis.DisplayName} in it.");
    }

    private async Task RenameFolderAsync(string id)
    {
        try
        {
            var fresh = (await PromptAsync("Rename Folder", "New name", id))?.Trim();
            if (string.IsNullOrEmpty(fresh) || fresh == id) return;
            if (IsReservedFolderName(fresh))
            {
                Fail("Names starting with ':' or 'team:' are reserved for the launcher's own chips.");
                return;
            }
            if (!RenameFolderInSettings(id, fresh)) { Fail("A folder with that name already exists."); return; }
            if (_activeFolder == id) _activeFolder = fresh;
            App.State.Settings.Save();
            ApplyFilter();
            Note($"Renamed the folder to '{fresh}'.");
        }
        catch (Exception ex) { Fail("That folder could not be renamed.", ex); }
    }

    private async Task DeleteFolderAsync(string id)
    {
        try
        {
            var count = FolderMap.TryGetValue(id, out var members) ? members.Count : 0;
            if (!await MainWindow.Current.ConfirmAsync("Delete Folder",
                    $"Delete the folder '{id}'?"
                    + (count > 0
                        ? $"\n\nThe {count} pack(s) filed in it stay exactly where they are. Only the grouping goes."
                        : ""),
                    "Delete Folder", danger: true))
                return;
            DeleteFolderInSettings(id);
            if (_activeFolder == id) _activeFolder = null;
            App.State.Settings.Save();
            ApplyFilter();
            Note($"Deleted the folder '{id}'.");
        }
        catch (Exception ex) { Fail("That folder could not be deleted.", ex); }
    }

    /// <summary>Files this pack under a folder, or takes it out. Only the folder list in settings
    /// changes.</summary>
    protected void FileIntoFolder(ContentLibraryRow row, string folder, bool wanted)
    {
        try
        {
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(row.Key)) return;
            if (wanted)
            {
                if (!IsMember(folder, row.Key)) AddToFolderInSettings(folder, row.Key);
            }
            else MemberKeys(folder)?.RemoveAll(k => MemberComparer.Equals(k, row.Key));
            App.State.Settings.Save();
            ApplyFilter();
            Note(wanted
                ? $"{row.DisplayName} is filed under {folder}. Nothing moved on disk: a folder is a saved view."
                : $"{row.DisplayName} is no longer filed under {folder}.");
        }
        catch (Exception ex) { Fail("That folder could not be changed.", ex); }
    }

    /// <summary>The "Add to folder" submenu, built when it opens.</summary>
    protected MenuItem BuildFolderMenu(ContentLibraryRow row)
    {
        var parent = Parent("Add to Folder", 0xE8F1);
        void Fill()
        {
            parent.Items.Clear();
            foreach (var name in FolderMap.Keys.OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase))
            {
                var folder = name;
                var inside = IsMember(folder, row.Key);
                parent.Items.Add(Toggle(folder, inside, () =>
                {
                    FileIntoFolder(row, folder, !inside);
                    inside = !inside;
                    return inside;
                }));
            }
            if (FolderMap.Count == 0)
                parent.Items.Add(Item("(no folders: create one first)", () => { }, enabled: false));
            parent.Items.Add(new Separator());
            parent.Items.Add(Item("Create New Folder...", () => _ = CreateFolderAsync(row)));
        }
        Fill();
        return parent;
    }

    // ── filtering ────────────────────────────────────────────────────────────

    /// <summary>Narrows <see cref="All"/> into the visible list and writes the count.</summary>
    protected void ApplyFilter(bool announce = false)
    {
        RebuildFolders();

        IEnumerable<ContentLibraryRow> seq = All;
        var filtered = false;

        var folder = ActiveUserFolder();
        if (MemberKeys(folder) is { } members)
        {
            var set = new HashSet<string>(members, MemberComparer);
            seq = seq.Where(r => set.Contains(r.Key));
            filtered = true;
        }

        var query = (_search.Text ?? "").Trim();
        if (query.Length > 0)
        {
            filtered = true;
            var q = query.ToLowerInvariant();
            seq = seq.Where(r => r.DisplayName.ToLowerInvariant().Contains(q)
                                 || r.MetaLine.ToLowerInvariant().Contains(q)
                                 || r.Tooltip.ToLowerInvariant().Contains(q));
        }

        Sync(PackList.Rows, Sorted(seq).ToList(), copyOver: false);
        if (_scopePackId is not null) filtered = true;
        OnFilteredChanged();

        // Only the load path changes the page's state; a keystroke mid-scan must not replace the
        // "Scanning" line with a count from a half-filled list.
        if (!announce && _busy) return;

        if (PackList.Rows.Count == 0)
        {
            if (filtered && All.Count > 0)
            {
                if (folder is { Length: > 0 } active && query.Length == 0)
                    _panel.Empty($"Nothing in {active} yet", FolderEmptyBody, "");
                else
                    _panel.Empty("Nothing matched", FilteredBody, "");
            }
            else _panel.Empty(EmptyTitle, EmptyBody, "");
        }
        else _panel.Hide();

        _lastCount = PackList.Rows.Count;
        _count.Text = _lastCount == 0 ? "" : $"{_lastCount:N0} {CountNoun}";
        var lead = _staleNote;
        var note = string.Join("  -  ", new[] { lead, ExtraNote }.Where(s => s is { Length: > 0 }));
        SetStatus(note, false);
    }

    // ── header actions ───────────────────────────────────────────────────────

    private void ShowStoresMenu(Control anchor)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var (label, url) in StoreSites)
        {
            var target = url;
            menu.Items.Add(Item(label, () =>
            {
                if (!SafeLaunch.OpenUrl(target)) Fail("Your browser could not be opened.");
                else Note($"Opened {label} in your browser. Download a .zip, then use Import.");
            }, 0xE8A7));
        }
        menu.ShowAt(anchor);
    }

    private void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        var pack = ScopedPack() ?? SoleInstance();
        if (pack is not null) { OpenFolderSafe(pack); return; }
        if (Packs.Count == 0) { Fail("There is no instance to open yet."); return; }

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var candidate in Packs.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var target = candidate;
            menu.Items.Add(Item(FolderMenuLabel(target.Name), () => OpenFolderSafe(target)));
        }
        menu.ShowAt(_openFolderButton);
    }

    private void OpenFolderSafe(PackSummary pack)
    {
        try { OpenFolderOf(pack); }
        catch (Exception ex) { Fail("That folder could not be opened.", ex); }
    }

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (ImportKind is not null) { await ImportViaCardAsync(null); return; }
            var top = TopLevel.GetTopLevel(this);
            if (top is null) return;
            var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"Import {Noun}",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType($"{Title}") { Patterns = ["*.zip"] }, FilePickerFileTypes.All]
            });
            var paths = picked.Select(f => f.TryGetLocalPath()).Where(p => p is { Length: > 0 }).Select(p => p!).ToList();
            if (paths.Count > 0) await ImportAsync(paths);
        }
        catch (Exception ex) { Fail("That import did not finish.", ex); }
    }

    /// <summary>Copies each file or folder into the launcher's library. Handing it to instances is the
    /// row's switch.</summary>
    protected async Task ImportAsync(IReadOnlyList<string> paths)
    {
        if (ImportKind is not null)
        {
            foreach (var dropped in paths) await ImportViaCardAsync(dropped);
            return;
        }
        Busy(true);
        SetStatus($"Importing {Path.GetFileName(paths[0].TrimEnd(Path.DirectorySeparatorChar))}...", false);
        var added = new List<string>();
        try
        {
            foreach (var path in paths)
            {
                var item = await App.State.Library.AddAsync(path, Kind);
                added.Add(item.DisplayName);
            }
        }
        catch (Exception ex) { Fail("That import did not finish.", ex); }
        await LoadSafeAsync(force: true);
        if (added.Count > 0)
            Note(added.Count == 1
                ? $"Imported {added[0]}. Switch it on to hand it to every compatible instance."
                : $"Imported {added.Count} {Noun}s. Switch one on to hand it to every compatible instance.");
    }

    /// <summary>The shared Import flow: pick the file, pick instances or none, optionally publish.</summary>
    protected async Task ImportViaCardAsync(string? prePickedPath)
    {
        if (ImportKind is not { } kind) return;
        try
        {
            var outcome = await ImportContentCard.ShowAsync(MainWindow.Current, new ImportRequest(kind, Packs,
                PreferredPackId: ScopedPack()?.Id ?? SoleInstance()?.Id, PrePickedPath: prePickedPath));
            if (outcome is null) return;
            await LoadSafeAsync(force: true);
            Note(outcome.Summary);
        }
        catch (Exception ex) { Fail("That import did not finish.", ex); }
    }

    private static List<string> DroppedRaw(DragEventArgs e)
    {
        var list = new List<string>();
#pragma warning disable CS0618
        if (e.Data.GetFiles() is { } files)
            foreach (var f in files)
                if (f.TryGetLocalPath() is { Length: > 0 } p) list.Add(p);
#pragma warning restore CS0618
        return list;
    }

    private List<string> DroppedPacks(DragEventArgs e) => DroppedRaw(e).Where(IsDroppable).ToList();

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DroppedPacks(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        try
        {
            var files = DroppedPacks(e);
            if (files.Count == 0) return;
            await ImportAsync(files);
        }
        catch (Exception ex) { Fail("Those files could not be imported.", ex); }
    }

    // ── keyboard ─────────────────────────────────────────────────────────────

    private async void OnKeys(object? sender, KeyEventArgs e)
    {
        if (!IsVisible || MainWindow.Current.IsCardOpen) return;
        var typing = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;

        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            _search.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            await LoadSafeAsync(force: true);
            return;
        }
        if (typing || PackList.Focused is not { } row) return;

        try
        {
            switch (e.Key)
            {
                case Key.Delete:
                    e.Handled = true;
                    await DeleteKeyAsync(row);
                    break;
                case Key.F2:
                    e.Handled = true;
                    await RenameRowAsync(row);
                    break;
                case Key.Enter:
                    e.Handled = true;
                    OpenRow(row);
                    break;
            }
        }
        catch (Exception ex) { Fail("That did not work.", ex); }
    }

    // ── status line ──────────────────────────────────────────────────────────

    protected void Note(string message) => SetStatus(message, false);

    /// <summary>Shows a short error and logs the exception.</summary>
    protected void Fail(string message, Exception? ex = null)
    {
        if (ex is not null) AppLog.LogError(LogName, ex);
        Busy(false);
        SetStatus(message, true);
    }

    /// <summary>A write started: show the line and the bar over the rows already there.</summary>
    protected void Begin(string message)
    {
        Busy(true);
        SetStatus(message, false);
    }

    protected void Progress(string message) => SetStatus(message, false);

    private void SetStatus(string? text, bool danger)
    {
        _status.Text = text ?? "";
        _status.Classes.Set("danger", danger);
    }

    private void Busy(bool on)
    {
        _busy = on;
        _busyBar.IsVisible = on;
        _cancelButton.IsVisible = on;
        _refreshButton.IsEnabled = !on;
        _sortButton.IsEnabled = !on;
        _scopeBox.IsEnabled = !on;
    }

    /// <summary>Reloads, then says what the action did (a load resets the status line).</summary>
    protected async Task ReloadThenSayAsync(string message)
    {
        try { await LoadAsync(force: true); }
        finally { Note(message); }
    }

    protected ContentLibraryRow? RowFor(string key) =>
        All.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.Ordinal));

    protected static string SizeLabel(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / 1024.0 / 1024:0.#} MB"
        : bytes > 0 ? $"{bytes / 1024} KB" : "-";

    protected void Reveal(ContentLibraryRow row, string? fallbackPath)
    {
        try
        {
            var path = row.Path ?? fallbackPath;
            if (path is null || (!File.Exists(path) && !Directory.Exists(path)))
            {
                Fail("That file is no longer there.");
                return;
            }
            if (!SafeLaunch.RevealFile(path)) Fail("The folder could not be opened.");
        }
        catch (Exception ex) { Fail("The folder could not be opened.", ex); }
    }

    protected async Task CopyKeyAsync(string key)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(key);
                Note("Copied key.");
            }
        }
        catch (Exception ex) { Fail("The key could not be copied.", ex); }
    }
}

/// <summary>The numbers behind a row, for the sort.</summary>
public sealed record ContentLibraryFacts(int Present, long SizeBytes, DateTimeOffset Modified);
