using System.Collections.Concurrent;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// Modpack Management: the Windows launcher's ModManagementView for one instance. The List view (sorts,
/// filters, shift-click ranges, a multi-select bar, every mod option on right-click), the Graph view,
/// Categories and the pack's Advanced settings, all over one <see cref="PackModInventory"/> so a change
/// in one shows in the others. Opened from the instance page.
/// </summary>
/// <remarks>Left out: the mod browsing tab (Add Mods opens the mod browser page), the planning boards and
/// the Configs tab (the Config and scripts page has its own entry).</remarks>
public partial class ModManagementPage : UserControl, IShellPage
{
    private readonly PackDetail _pack;
    private List<PackMod> _all = new();
    private int _gen;
    private bool _identifying;
    private bool _ready;
    private bool _firstLoadDone;
    private bool _reverseSort;
    private bool _rebuildingFilters;
    private bool _readingLicences;
    private bool _launchButtonStops;
    private int _refreshing;
    private CancellationTokenSource? _checkCts;
    private IReadOnlyList<object> _rendered = Array.Empty<object>();
    private PackMod? _selectionAnchor;

    private ModGraphTab? _graph;
    private ModCategoriesTab? _categories;
    private bool _graphDirty = true, _categoriesDirty = true;
    private ModPlanBoard? _plan;
    private ConfigsPage? _configs;
    private bool _planDirty = true;

    private static readonly object EarlyAccessFilter = new();
    private int _fixedFlagFilters = -1;

    /// <summary>For the XAML previewer only.</summary>
    public ModManagementPage()
    {
        InitializeComponent();
        _pack = null!;
    }

    public ModManagementPage(PackDetail pack)
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, (_, e) => _shiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift), Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        _pack = pack;
        PackNameLabel.Text = pack.Name;
        BackText.Text = pack.Name;

        FlagFilterBox.ItemsSource = new[] { "All Mods", "Library", "Testing", "Extra", "Locked", "Has Note", "Conflicts", "Client-Only", "Server-Only" }
            .Select(t => new ComboBoxItem { Content = t }).ToList();
        FlagFilterBox.SelectedIndex = 0;
        RestoreListPreferences();
        LoadAdvancedSettings();
        _ready = true;

        ListWell.AddHandler(DragDrop.DragOverEvent, OnListDragOver);
        ListWell.AddHandler(DragDrop.DropEvent, OnListDrop);
        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);

        AttachedToVisualTree += (_, _) =>
        {
            App.State.Instances.StateChanged -= OnInstanceStateChanged;
            App.State.Instances.StateChanged += OnInstanceStateChanged;
            UpdateLaunchButton();
            SyncLauncherDefaults();
            if (!_firstLoadDone) { _firstLoadDone = true; _ = ReloadAsync(); }
        };
        DetachedFromVisualTree += (_, _) =>
        {
            App.State.Instances.StateChanged -= OnInstanceStateChanged;
            _checkCts?.Cancel();
        };
    }

    public ShellNav Nav => ShellNav.Instances;

    private void OnBack(object? sender, RoutedEventArgs e) => MainWindow.Current.GoBack();

    // ── keyboard ────────────────────────────────────────────────────────────────

    /// <summary>Ctrl+F searches, F5 refreshes, Esc backs out of a search and then the selection, Delete
    /// removes the selected jars, Ctrl+A selects everything the filters show. Delete and Ctrl+A only on
    /// the List tab, and not while typing.</summary>
    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (MainWindow.Current.IsCardOpen) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var onList = Tabs.SelectedIndex == 0;
        var typing = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;

        if (ctrl && e.Key == Key.F && onList)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            OnRefresh(RefreshButton, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && onList)
        {
            if (!string.IsNullOrEmpty(SearchBox.Text)) { SearchBox.Text = ""; e.Handled = true; }
            else if (_all.Any(m => m.IsSelected)) { OnClearSelection(this, e); e.Handled = true; }
        }
        else if (e.Key == Key.Delete && onList && !typing)
        {
            var selected = _all.Where(m => m.IsSelected).ToList();
            if (selected.Count == 0) return;
            _ = DeleteManyAsync(selected);   // asks before it deletes anything
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.A && onList && !typing)
        {
            OnSelectAll(this, e);
            e.Handled = true;
        }
    }

    // ── sticky list preferences ─────────────────────────────────────────────────

    private void RestoreListPreferences()
    {
        var s = App.State.Settings;
        // Clamped: settings.json may come from a newer build or be hand-edited.
        SortBox.SelectedIndex = Math.Clamp((int)s.ModListSortMode, 0, SortBox.ItemCount - 1);
        _reverseSort = s.ModListSortReversed;
        SortDirButton.Opacity = _reverseSort ? 1 : 0.7;
        ToolTip.SetTip(SortDirButton, _reverseSort ? "Reverse sort direction (reversed)" : "Reverse sort direction");
        HideDisabled.IsChecked = s.ModListHideDisabled;
        SourceFilterBox.SelectedIndex = Math.Clamp((int)s.ModListSourceFilter, 0, SourceFilterBox.ItemCount - 1);
        // "Only updates" isn't restored: a pack that opens looking empty is alarming.
    }

    private void SaveListPreferences()
    {
        var s = App.State.Settings;
        var sort = (ModListSortMode)Math.Max(0, SortBox.SelectedIndex);
        var source = (ModListSourceFilter)Math.Max(0, SourceFilterBox.SelectedIndex);
        var hide = HideDisabled.IsChecked == true;
        if (s.ModListSortMode == sort && s.ModListSortReversed == _reverseSort
            && s.ModListSourceFilter == source && s.ModListHideDisabled == hide) return;
        s.ModListSortMode = sort;
        s.ModListSortReversed = _reverseSort;
        s.ModListSourceFilter = source;
        s.ModListHideDisabled = hide;
        s.Save();
    }

    /// <summary>Re-reads the launcher-wide channel whenever the page is shown; a pack that follows it
    /// re-checks when it changed.</summary>
    private void SyncLauncherDefaults()
    {
        AdvChannelDefaultItem.Content = $"Launcher Default ({ModUpdateChannel.Label(App.State.ModMetadata.LauncherUpdateChannel)})";
        if (_all.Count == 0) return;
        var before = _all[0].DefaultUpdateChannel;
        App.State.ModInventory.ApplyPackDefaults(_pack.Id, _all);
        if (!string.Equals(before, _all[0].DefaultUpdateChannel, StringComparison.OrdinalIgnoreCase))
            _ = RecheckUpdatesAsync(_all.Where(m => m.Meta.UpdateChannel is null).ToList());
    }

    // ── launch ──────────────────────────────────────────────────────────────────

    private void OnInstanceStateChanged(Guid packId)
    {
        if (packId == _pack.Id) Dispatcher.UIThread.Post(UpdateLaunchButton);
    }

    private void UpdateLaunchButton()
    {
        var status = App.State.Instances.GetStatus(_pack.Id);
        _launchButtonStops = status != MinecraftInstanceStatus.Idle;
        LaunchButton.IsEnabled = status != MinecraftInstanceStatus.Launching;
        LaunchButton.Content = status switch
        {
            MinecraftInstanceStatus.Running => "Stop",
            MinecraftInstanceStatus.Launching => "Launching...",
            _ => "Launch"
        };
        LaunchButton.Classes.Set("destructive", status == MinecraftInstanceStatus.Running);
        LaunchButton.Classes.Set("primary", status != MinecraftInstanceStatus.Running);
    }

    private void Say(string text, bool danger = false)
    {
        ListStatus.Text = text;
        ListStatus.Classes.Set("danger", danger);
    }

    private async void OnLaunch(object? sender, RoutedEventArgs e)
    {
        var clickedStop = _launchButtonStops;
        if (App.State.Instances.IsBusy(_pack.Id)) { InstancePlay.Stop(_pack.Id, Say); UpdateLaunchButton(); return; }
        // The button said Stop but the game has already gone: a Stop click must never launch.
        if (clickedStop) { UpdateLaunchButton(); return; }

        LaunchButton.IsEnabled = false;
        try { await InstancePlay.PlayAsync(_pack, Say); }
        catch (Exception ex) { AppLog.LogError(nameof(ModManagementPage), ex); Say("Launch failed: " + ex.Message, true); }
        finally { UpdateLaunchButton(); }
    }

    // ── load ────────────────────────────────────────────────────────────────────

    private Task _enrichTask = Task.CompletedTask;

    private async Task ReloadAsync(bool forceUpdateCheck = false)
    {
        var gen = ++_gen;
        // Undo a leftover test scope from a launcher that was killed mid Run as Test (only when nothing
        // is running, so a live game's mods are never reshuffled).
        if (App.State.Instances.GetStatus(_pack.Id) == MinecraftInstanceStatus.Idle)
            App.State.TestScope.RestoreIfPending(_pack.Id);

        Say("Scanning mods...");
        try
        {
            // Always includes local/: library defaults land in local/mods and only reach game/ at launch.
            var mods = await App.State.ModInventory.LoadAsync(_pack.Id, includeLocal: true);
            if (gen != _gen) return;
            _all = mods;
            App.State.ModMetadata.SyncManagedCategories(_pack.Id);   // library mods -> the managed Library category
            PackModInventory.ResolveConflicts(_all);                 // recorded clashes -> the CONFLICT pill
            _identifying = true;
            ApplyFilterSort();                                       // at once: file names and saved flags
            InvalidateSecondaryViews();
            _enrichTask = EnrichAsync(gen, forceUpdateCheck);        // background: identities, icons, updates
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ModManagementPage), ex);
            Say("Could not scan the mods: " + ex.Message, true);
        }
    }

    private async Task EnrichAsync(int gen, bool forceUpdateCheck)
    {
        try { await App.State.ModInventory.ResolveIdentitiesAsync(_pack.Id, _all); }
        catch { /* offline: keep the file-name view */ }
        if (gen != _gen) return;
        _identifying = false;
        UpdateStoreAutoLabel();
        ApplyFilterSort();
        InvalidateSecondaryViews();
        await CheckUpdatesAsync(gen, forceUpdateCheck);
    }

    private async Task CheckUpdatesAsync(int gen, bool forceRefresh)
    {
        if (forceRefresh) Say($"Re-checking {_all.Count} mod(s) with the stores...");
        _checkCts?.Cancel();
        var cts = _checkCts = new CancellationTokenSource();
        var summary = await RunUpdateCheckAsync(_all.ToList(), () => gen != _gen, forceRefresh, report: forceRefresh, cts.Token);
        if (gen != _gen) return;
        ListEdited();
        AppendCheckNote(summary, withTiming: forceRefresh);
    }

    private async Task RecheckUpdatesAsync(IReadOnlyList<PackMod> mods)
    {
        var gen = _gen;
        Say(mods.Count == 1 ? $"Re-checking {mods[0].DisplayName}..." : $"Re-checking {mods.Count} mod(s)...");
        var summary = await RunUpdateCheckAsync(mods.ToList(), () => gen != _gen, forceRefresh: true);
        if (gen != _gen) return;
        ListEdited();
        AppendCheckNote(summary, withTiming: false);
    }

    /// <summary>The update check: a few bulk requests answer most mods, the rest go one at a time at the
    /// pace set in Settings. Answers reach the rows ten times a second.</summary>
    private async Task<ModUpdateCheckSummary?> RunUpdateCheckAsync(List<PackMod> mods, Func<bool> stale,
        bool forceRefresh = false, bool report = false, CancellationToken ct = default)
    {
        var mc = _pack.MinecraftVersion;
        var loader = ModUpdater.LoaderTag(_pack);
        var answers = new ConcurrentQueue<(PackMod Mod, ModVersion? Latest)>();
        var progress = new ModUpdateCheckProgress();
        void Drain()
        {
            var old = stale();
            while (answers.TryDequeue(out var a))
                if (!old) a.Mod.LatestVersion = a.Latest;
            if (!old && report) Say(progress.Describe());
        }

        var pump = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        pump.Tick += (_, _) => Drain();
        pump.Start();
        try
        {
            return await ModUpdater.CheckManyAsync(mods, mc, loader, forceRefresh, progress,
                (mod, latest) => answers.Enqueue((mod, latest)), ct);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ModManagementPage), ex);
            return null;
        }
        finally
        {
            pump.Stop();
            Drain();
        }
    }

    /// <summary>Appends how long a refresh took and how many mods could not be checked, so a throttled
    /// check does not look like an up-to-date pack.</summary>
    private void AppendCheckNote(ModUpdateCheckSummary? summary, bool withTiming)
    {
        if (summary is null || _all.Count == 0) return;
        var parts = new List<string>();
        if (withTiming) parts.Add($"checked in {ModUpdater.Duration(summary.Elapsed)}");
        if (summary.CouldNotCheck is { } failed) parts.Add(failed + ", try again later");
        if (parts.Count > 0) ListStatus.Text += "  ·  " + string.Join("  ·  ", parts);
    }

    private async void OnRefresh(object? s, RoutedEventArgs e)
    {
        if (Interlocked.Exchange(ref _refreshing, 1) != 0) return;
        RefreshButton.IsEnabled = false;
        try
        {
            await ReloadAsync(forceUpdateCheck: true);
            await _enrichTask;   // identities and the forced update check
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ModManagementPage), ex);
            Say("Refresh failed: " + ex.Message, true);
        }
        finally
        {
            RefreshButton.IsEnabled = true;
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    // ── the other tabs ──────────────────────────────────────────────────────────

    private void OnTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, Tabs)) return;   // a ComboBox inside a tab bubbles its own
        LoadSecondaryIfShown();
    }

    private void InvalidateSecondaryViews()
    {
        _graphDirty = _categoriesDirty = true;
        _planDirty = true;
        LoadSecondaryIfShown();
    }

    /// <summary>The graph and categories are built on first view and rebuilt only when stale.</summary>
    private void LoadSecondaryIfShown()
    {
        switch (Tabs.SelectedIndex)
        {
            case 3:
                if (_plan is null) { _plan = new ModPlanBoard(); PlanHost.Content = _plan; }
                if (_planDirty)
                {
                    _planDirty = false;
                    var plan = _plan;
                    Dispatcher.UIThread.Post(() => plan.Load(_pack.Id, _all, BuildCtx, null, NoteSecondaryViewEdit, _pack.MinecraftVersion, ModUpdater.LoaderTag(_pack)), DispatcherPriority.Background);
                }
                break;
            case 4:
                // Built on first view: it scans the config folders, which the other tabs never need.
                if (_configs is null) { _configs = new ConfigsPage(_pack); ConfigsHost.Content = _configs; }
                break;
            case 1:
                if (_graph is null) { _graph = new ModGraphTab(); GraphHost.Content = _graph; }
                if (_graphDirty)
                {
                    _graphDirty = false;
                    var graph = _graph;
                    Dispatcher.UIThread.Post(() => graph.Load(_pack.Id, _all, BuildCtx, NoteSecondaryViewEdit,
                        App.State.ModMetadata.Advanced(_pack.Id).ShowDependencyLines), DispatcherPriority.Background);
                }
                break;
            case 2:
                if (_categories is null) { _categories = new ModCategoriesTab(_pack); CategoriesHost.Content = _categories; }
                if (_categoriesDirty)
                {
                    _categoriesDirty = false;
                    var categories = _categories;
                    Dispatcher.UIThread.Post(() => categories.Load(_all, BuildCtx, NoteSecondaryViewEdit, () => _ = ReloadAsync()),
                        DispatcherPriority.Background);
                }
                break;
        }
    }

    /// <summary>An edit made inside the graph or categories view: that view has re-rendered, so the other
    /// is marked stale and the list model follows.</summary>
    private void NoteSecondaryViewEdit()
    {
        _graphDirty = _categoriesDirty = _planDirty = true;
        switch (Tabs.SelectedIndex)
        {
            case 1: _graphDirty = false; break;
            case 2: _categoriesDirty = false; break;
            case 3: _planDirty = false; break;
        }
        ApplyFilterSort();
    }

    // ── filter + sort ───────────────────────────────────────────────────────────

    /// <summary>Keeps the end of the flag filter in step with the pack's tags: "Tag: name" for each, then
    /// Early access. A pack without tags gets neither.</summary>
    private void SyncTagFilter()
    {
        if (_fixedFlagFilters < 0) _fixedFlagFilters = FlagFilterBox.ItemCount;
        var tags = App.State.ModMetadata.TagDefs(_pack.Id);
        var wanted = tags.Select(t => (Label: "Tag: " + t.Name, Key: (object)t.Name)).ToList();
        if (tags.Count > 0) wanted.Add((ModMetadataService.EarlyAccessTagName, EarlyAccessFilter));

        var items = FlagFilterBox.Items.OfType<ComboBoxItem>().ToList();
        if (items.Skip(_fixedFlagFilters).Select(i => i.Tag).SequenceEqual(wanted.Select(w => w.Key))) return;

        var picked = (FlagFilterBox.SelectedItem as ComboBoxItem)?.Tag;
        var was = _rebuildingFilters;
        _rebuildingFilters = true;   // the box's SelectionChanged must not start a second re-sort
        try
        {
            var list = items.Take(_fixedFlagFilters).ToList();
            foreach (var (label, key) in wanted) list.Add(new ComboBoxItem { Content = label, Tag = key });
            FlagFilterBox.ItemsSource = list;
            FlagFilterBox.SelectedItem = picked is null ? list[0] : list.FirstOrDefault(i => Equals(i.Tag, picked)) ?? list[0];
        }
        finally { _rebuildingFilters = was; }
    }

    /// <summary>Reads every mod's licence off the UI thread, then sorts again and redraws the rows.</summary>
    private async Task ReadLicencesThenSortAsync()
    {
        if (_readingLicences) return;
        _readingLicences = true;
        bool read;
        try { read = await PackModInventory.ReadLicencesAsync(_all.ToList()); }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ModManagementPage), ex);
            return;
        }
        finally { _readingLicences = false; }
        if (!read) return;
        foreach (var m in _all) m.Refresh();
        ApplyFilterSort();
    }

    private void OnSearchChanged(object? s, TextChangedEventArgs e) { if (_ready) ApplyFilterSort(); }

    private void OnFilterChanged(object? s, RoutedEventArgs e)
    {
        if (!_ready || _rebuildingFilters) return;
        SaveListPreferences();
        ApplyFilterSort();
    }

    private void OnToggleSortDir(object? s, RoutedEventArgs e)
    {
        _reverseSort = !_reverseSort;
        ToolTip.SetTip(SortDirButton, _reverseSort ? "Reverse sort direction (reversed)" : "Reverse sort direction");
        SortDirButton.Opacity = _reverseSort ? 1 : 0.7;
        SaveListPreferences();
        ApplyFilterSort();
    }

    private void ApplyFilterSort()
    {
        SyncTagFilter();
        IEnumerable<PackMod> q = _all;

        var query = SearchBox.Text?.Trim();
        if (!string.IsNullOrEmpty(query))
            q = q.Where(m =>
                m.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || m.VersionLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
                || m.SourceLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
                || m.CategoriesLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
                || m.TagsLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
                // so typing "large" narrows to the pack-defining mods
                || (m.ContentSize > 0 && m.ContentSizeLabel.Contains(query, StringComparison.OrdinalIgnoreCase))
                || (m.Note is { } note && note.Contains(query, StringComparison.OrdinalIgnoreCase))
                // the jar's name, which is often all a crash log gives you
                || m.FileName.Contains(query, StringComparison.OrdinalIgnoreCase));

        if (HideDisabled.IsChecked == true) q = q.Where(m => m.Enabled);
        if (OnlyUpdates.IsChecked == true) q = q.Where(m => m.HasUpdate);
        q = SourceFilterBox.SelectedIndex switch
        {
            1 => q.Where(m => m.PrimarySource == ModSource.CurseForge),
            2 => q.Where(m => m.PrimarySource == ModSource.Modrinth),
            3 => q.Where(m => m.IsExternal),
            _ => q
        };
        // The same flags the planning board can query.
        q = FlagFilterBox.SelectedIndex switch
        {
            1 => q.Where(m => m.IsLibrary),
            2 => q.Where(m => m.IsTesting),
            3 => q.Where(m => m.IsExtra),
            4 => q.Where(m => m.IsUpdateLocked),
            5 => q.Where(m => m.HasNote),
            6 => q.Where(m => m.HasConflict),
            7 => q.Where(m => m.Side == ModSide.Client),
            8 => q.Where(m => m.Side == ModSide.Server),
            _ => q
        };
        // Past the fixed flags the box lists the pack's tags.
        var tagFilter = (FlagFilterBox.SelectedItem as ComboBoxItem)?.Tag;
        if (ReferenceEquals(tagFilter, EarlyAccessFilter)) q = q.Where(m => m.IsEarlyAccess);
        else if (tagFilter is string tagName) q = q.Where(m => m.HasTag(tagName));

        var cmp = StringComparer.OrdinalIgnoreCase;
        var rev = _reverseSort;
        List<object> items;
        List<PackMod> list;
        var groups = 0;

        if (SortBox.SelectedIndex == (int)ModListSortMode.Category)
        {
            (list, items, groups) = CategoryGrouping(q, rev);
        }
        else
        {
            // The licences come out of the jars, so they are read off the UI thread and the list sorts
            // again once they are in. Until then every mod counts as naming none.
            if (SortBox.SelectedIndex == (int)ModListSortMode.Licence && _all.Any(m => m.LicenceIfRead is null))
                _ = ReadLicencesThenSortAsync();

            IOrderedEnumerable<PackMod> ordered = SortBox.SelectedIndex switch
            {
                1 => rev ? q.OrderByDescending(m => m.DisplayName, cmp) : q.OrderBy(m => m.DisplayName, cmp),
                2 => rev ? q.OrderBy(m => m.AddedAt) : q.OrderByDescending(m => m.AddedAt),
                3 => rev ? q.OrderBy(m => m.HasUpdate) : q.OrderByDescending(m => m.HasUpdate),
                4 => rev ? q.OrderByDescending(m => m.Enabled) : q.OrderBy(m => m.Enabled),
                5 => rev ? q.OrderBy(m => m.ContentSize) : q.OrderByDescending(m => m.ContentSize),
                7 => rev ? q.OrderByDescending(m => m.SideOrder) : q.OrderBy(m => m.SideOrder),
                8 => rev
                    ? q.OrderBy(m => string.IsNullOrEmpty(m.LicenceIfRead) ? 1 : 0).ThenByDescending(m => m.LicenceIfRead, cmp)
                    : q.OrderBy(m => string.IsNullOrEmpty(m.LicenceIfRead) ? 1 : 0).ThenBy(m => m.LicenceIfRead, cmp),
                _ => rev ? q.OrderBy(m => m.Priority) : q.OrderByDescending(m => m.Priority),
            };
            // Content size ranks below priority as a tiebreaker, and above the name.
            list = ordered.ThenByDescending(m => m.Priority)
                          .ThenByDescending(m => m.ContentSize)
                          .ThenBy(m => m.DisplayName, cmp)
                          .ToList();
            items = list.Cast<object>().ToList();
        }

        // Only a different order replaces the source, so a toggle on a row does not scroll the list.
        if (!items.SequenceEqual(_rendered)) SetItems(items);
        _rendered = items;
        UpdateSelectionStatus();
        ModCountLabel.Text = $"  ·  {_all.Count} mod{(_all.Count == 1 ? "" : "s")}";

        var updates = _all.Count(m => m.HasUpdate);
        UpdateAllButton.Content = $"Update All ({updates})";
        UpdateAllButton.IsVisible = updates > 0;
        UpdateEmptyStates(list.Count);

        if (_all.Count == 0) { Say("No mods installed."); return; }
        var disabled = _all.Count(m => !m.Enabled);
        var status = $"{_all.Count} mod(s)";
        if (groups > 0) status += $"  ·  {groups} categor{(groups == 1 ? "y" : "ies")}";
        if (disabled > 0) status += $"  ·  {disabled} disabled";
        if (updates > 0) status += $"  ·  {updates} update(s)";
        if (list.Count != _all.Count) status += $"  ·  showing {list.Count}";
        if (_identifying) status += "  ·  identifying...";
        Say(status);
    }

    /// <summary>Puts the rows in the list, keeping the scroll position when the same rows are still
    /// there.</summary>
    private void SetItems(List<object> items)
    {
        var scroll = ModItems.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var offset = scroll?.Offset ?? default;
        ModItems.ItemsSource = items;
        if (scroll is not null && offset.Y > 0)
            Dispatcher.UIThread.Post(() => scroll.Offset = offset, DispatcherPriority.Background);
    }

    /// <summary>The category sort: one heading per category in the Categories page's order, with
    /// "Uncategorized" last in both directions.</summary>
    private (List<PackMod> Mods, List<object> Items, int Groups) CategoryGrouping(IEnumerable<PackMod> filtered, bool reverse)
    {
        var declared = App.State.ModMetadata.Categories(_pack.Id).Select(c => c.Name).ToList();
        int Rank(string name)
        {
            var i = declared.FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? int.MaxValue : i;   // a category with no entry on the page trails the declared ones
        }
        static bool IsUncategorized(string name) =>
            string.Equals(name, PackMod.UncategorizedName, StringComparison.OrdinalIgnoreCase);

        var cmp = StringComparer.OrdinalIgnoreCase;
        var byCategory = filtered.OrderBy(m => IsUncategorized(m.PrimaryCategory) ? 1 : 0);
        byCategory = reverse
            ? byCategory.ThenByDescending(m => Rank(m.PrimaryCategory)).ThenByDescending(m => m.PrimaryCategory, cmp)
            : byCategory.ThenBy(m => Rank(m.PrimaryCategory)).ThenBy(m => m.PrimaryCategory, cmp);
        var list = byCategory.ThenByDescending(m => m.Priority).ThenByDescending(m => m.ContentSize)
            .ThenBy(m => m.DisplayName, cmp).ToList();

        var fallback = this.FindResource("TextSecondaryBrush") as IBrush ?? Brushes.Gray;
        var items = new List<object>();
        var groups = 0;
        foreach (var group in list.GroupBy(m => m.PrimaryCategory, cmp))
        {
            groups++;
            var brush = ModLook.BrushOf(App.State.ModMetadata.CategoryColor(_pack.Id, group.Key)) ?? fallback;
            items.Add(new ModGroupHeader(group.Key, group.Count(), brush));
            items.AddRange(group);
        }
        return (list, items, groups);
    }

    /// <summary>Shows whichever empty state applies and names the filters doing the hiding.</summary>
    private void UpdateEmptyStates(int shown)
    {
        var packEmpty = _all.Count == 0;
        var filteredOut = !packEmpty && shown == 0;
        EmptyState.IsVisible = packEmpty && !_identifying;
        EmptyFilterState.IsVisible = filteredOut;
        if (!filteredOut) return;

        var active = new List<string>();
        if (!string.IsNullOrWhiteSpace(SearchBox.Text)) active.Add($"the search '{SearchBox.Text!.Trim()}'");
        if (HideDisabled.IsChecked == true) active.Add("'Hide Disabled'");
        if (OnlyUpdates.IsChecked == true) active.Add("'Only Updates'");
        if (SourceFilterBox.SelectedIndex > 0) active.Add($"the {(SourceFilterBox.SelectedItem as ComboBoxItem)?.Content} filter");
        if (FlagFilterBox.SelectedIndex > 0) active.Add($"the {(FlagFilterBox.SelectedItem as ComboBoxItem)?.Content} filter");

        EmptyFilterDetail.Text = active.Count == 0
            ? $"None of this pack's {_all.Count} mods are showing."
            : $"All {_all.Count} mods are hidden by {Join(active)}.";

        static string Join(List<string> parts) => parts.Count switch
        {
            1 => parts[0],
            2 => parts[0] + " and " + parts[1],
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1]
        };
    }

    private void OnClearFilters(object? sender, RoutedEventArgs e)
    {
        _rebuildingFilters = true;   // one re-sort at the end, not one per control
        try
        {
            SearchBox.Text = "";
            HideDisabled.IsChecked = false;
            OnlyUpdates.IsChecked = false;
            SourceFilterBox.SelectedIndex = 0;
            FlagFilterBox.SelectedIndex = 0;
        }
        finally { _rebuildingFilters = false; }
        SaveListPreferences();
        ApplyFilterSort();
    }

    // ── adding jars ─────────────────────────────────────────────────────────────

    private void OnAddMods(object? sender, RoutedEventArgs e) => MainWindow.Current.Navigate(new ModBrowserPage(_pack));

    private async void OnAddFile(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Add Mods to " + _pack.Name,
                AllowMultiple = true,
                FileTypeFilter =
                [
                    new FilePickerFileType("Mod jars") { Patterns = ["*.jar", "*.jar.disabled"] },
                    FilePickerFileTypes.All
                ]
            });
            var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            if (paths.Count > 0) await AddFilesAsync(paths);
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ModManagementPage), ex);
            Say("Could not add files: " + ex.Message, true);
        }
    }

    private void OnListDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = InstanceTabsUi.CarriesFiles(e) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnListDrop(object? sender, DragEventArgs e)
    {
        var files = InstanceTabsUi.DroppedPaths(e).Where(f => File.Exists(f)).ToList();
        e.Handled = true;
        if (files.Count > 0) await AddFilesAsync(files);
    }

    private static bool IsJar(string path) =>
        path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);

    /// <summary>Copies the given jars into <c>game/mods</c> and re-scans. Existing files are only replaced
    /// if the user confirms.</summary>
    private async Task AddFilesAsync(IReadOnlyList<string> files)
    {
        var jars = files.Where(IsJar).ToList();
        var ignored = files.Count - jars.Count;
        if (jars.Count == 0)
        {
            Say(ignored > 0 ? "Only .jar files can be added to mods/." : "Nothing to add.");
            return;
        }

        var added = 0;
        var skipped = 0;
        var failed = new List<string>();
        try
        {
            var folder = Path.Combine(App.State.Packs.GameDir(_pack.Id), "mods");
            Directory.CreateDirectory(folder);
            foreach (var source in jars)
            {
                var name = Path.GetFileName(source);
                var dest = Path.Combine(folder, name);

                // The pack's own jar: nothing to do. Checked before the replace prompt, since replacing
                // would delete the source file.
                if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                {
                    skipped++;
                    continue;
                }

                // Both spellings of the same jar count as already present.
                var enabled = dest.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                    ? dest[..^".disabled".Length]
                    : dest;
                var existing = File.Exists(enabled) ? enabled
                    : File.Exists(enabled + ".disabled") ? enabled + ".disabled"
                    : null;
                if (existing is not null)
                {
                    var replace = await MainWindow.Current.ConfirmAsync("Add File",
                        Path.GetFileName(existing) + " is already in this pack.\n\nReplace it with the file you picked?",
                        "Replace", "Skip");
                    if (!replace) { skipped++; continue; }
                    try { File.Delete(existing); }
                    catch (Exception ex) { failed.Add($"{name} ({ex.Message})"); continue; }
                }

                try { File.Copy(source, dest, overwrite: true); added++; }
                catch (Exception ex) { failed.Add($"{name} ({ex.Message})"); }
            }
        }
        catch (Exception ex)
        {
            Say("Could not add files: " + ex.Message, true);
            return;
        }

        // Re-scan first: it writes its own summary to the status line.
        if (added > 0) await ReloadAsync();

        var parts = new List<string>();
        if (added > 0) parts.Add($"Added {added} mod(s)");
        if (skipped > 0) parts.Add($"skipped {skipped}");
        if (ignored > 0) parts.Add($"ignored {ignored} non-jar file(s)");
        if (failed.Count > 0) parts.Add("failed: " + string.Join(", ", failed));
        Say(parts.Count == 0 ? "Nothing to add." : string.Join(" · ", parts) + ".", failed.Count > 0);

        if (failed.Count > 0)
            await MainWindow.Current.AlertAsync("Add File", "These files could not be added:\n\n" + string.Join("\n", failed));
        else if (ignored > 0 && added == 0)
            await MainWindow.Current.AlertAsync("Add File", "Nothing was added: only .jar files belong in a pack's mods folder.");
    }

    // ── run as test ─────────────────────────────────────────────────────────────

    private async void OnRunTest(object? s, RoutedEventArgs e)
    {
        var testMods = _all.Where(m => m.IsTesting).ToList();
        if (testMods.Count == 0)
        {
            await MainWindow.Current.AlertAsync("Run as Test",
                "No mods are marked as testing. Right-click a mod and choose Testing to add it to the test set.");
            return;
        }
        if (App.State.Instances.GetStatus(_pack.Id) != MinecraftInstanceStatus.Idle)
        {
            await MainWindow.Current.AlertAsync("Run as Test", "Close the running instance before starting a test launch.");
            return;
        }

        // The test closure: the test-marked mods plus everything they depend on.
        var closure = ModGraph.Build(_all).Closure(testMods);
        var testNames = new HashSet<string>(closure.Select(m => m.FileName), StringComparer.OrdinalIgnoreCase);
        var depCount = closure.Count - testMods.Count;

        var confirm = await MainWindow.Current.ConfirmAsync("Run as Test",
            $"Launch with only {testMods.Count} test mod(s)" + (depCount > 0 ? $" and {depCount} dependency(ies)" : "")
            + "?\n\nYour full mod set is restored automatically when the game closes.", "Launch", "Cancel");
        if (!confirm) return;

        RunTestButton.IsEnabled = false;
        try
        {
            App.State.TestScope.Apply(_pack.Id, testNames);
            Say("Launching test set...");
            var started = await InstancePlay.PlayAsync(_pack, Say);
            if (!started) { RestoreAfterTest(finished: false); return; }

            // Put the full set back once the game has gone.
            var watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            watch.Tick += (_, _) =>
            {
                if (App.State.Instances.GetStatus(_pack.Id) != MinecraftInstanceStatus.Idle) return;
                watch.Stop();
                RestoreAfterTest(finished: true);
            };
            watch.Start();
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ModManagementPage), ex);
            RestoreAfterTest(finished: false);
            Say("Test launch failed: " + ex.Message, true);
        }
    }

    private void RestoreAfterTest(bool finished)
    {
        App.State.TestScope.Restore(_pack.Id);
        RunTestButton.IsEnabled = true;
        if (finished) Say("Test run finished. The full mod set is restored.");
        _ = ReloadAsync();
    }

    // ── advanced settings ───────────────────────────────────────────────────────

    private void LoadAdvancedSettings()
    {
        var was = _ready;
        _ready = false;   // setting the controls must not save a change nobody made
        var adv = App.State.ModMetadata.Advanced(_pack.Id);
        AdvAutoDeps.IsChecked = adv.AutoDownloadDependencies;
        AdvCascadeDependents.IsChecked = adv.CascadeDisableDependents;
        AdvCascadeLibraries.IsChecked = adv.CascadeDisableLibraries;
        AdvWarnUpdate.IsChecked = adv.WarnOnUpdateIncompatible;
        AdvShowLines.IsChecked = adv.ShowDependencyLines;
        AdvStoreBox.SelectedIndex = adv.PreferredSource switch { ModSource.CurseForge => 1, ModSource.Modrinth => 2, _ => 0 };
        AdvChannelDefaultItem.Content = $"Launcher Default ({ModUpdateChannel.Label(App.State.ModMetadata.LauncherUpdateChannel)})";
        AdvChannelBox.SelectedIndex = ModUpdateChannel.Normalize(adv.UpdateChannel) switch
        {
            ModUpdateChannel.Release => 1,
            ModUpdateChannel.Beta => 2,
            ModUpdateChannel.Alpha => 3,
            _ => 0   // null = follow the launcher-wide channel
        };
        _ready = was;
    }

    /// <summary>Spells out what "Automatic" currently means for this pack, with the counts behind it.</summary>
    private void UpdateStoreAutoLabel()
    {
        var (cfOnly, mrOnly) = App.State.ModInventory.ExclusiveCounts(_all);
        var inferred = App.State.ModInventory.InferredSource(_pack.Id);
        AdvStoreAutoItem.Content = inferred switch
        {
            ModSource.CurseForge => "Automatic (CurseForge)",
            ModSource.Modrinth => "Automatic (Modrinth)",
            _ => "Automatic (Modrinth first)"
        };
        AdvStoreAutoNote.Text = inferred switch
        {
            ModSource.CurseForge => $"Automatic picks CurseForge for this pack: {cfOnly} of its mods are only on CurseForge, {mrOnly} only on Modrinth.",
            ModSource.Modrinth => $"Automatic picks Modrinth for this pack: {mrOnly} of its mods are only on Modrinth, {cfOnly} only on CurseForge.",
            _ => "Automatic falls back to Modrinth first: this pack has no clear home store yet."
        };
    }

    /// <summary>The pack-wide default store changed: re-stamp it on the loaded mods and re-check updates
    /// for the cross-listed ones, whose version identity moved.</summary>
    private void OnAdvStoreChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var adv = App.State.ModMetadata.Advanced(_pack.Id);
        adv.PreferredSource = AdvStoreBox.SelectedIndex switch { 1 => ModSource.CurseForge, 2 => ModSource.Modrinth, _ => null };
        App.State.ModMetadata.SaveAdvanced(_pack.Id);
        App.State.ModInventory.ApplyPackDefaults(_pack.Id, _all);
        ListEdited();
        _ = RecheckUpdatesAsync(_all.Where(m => m.IsCrossListed && m.Meta.PreferredSource is null).ToList());
    }

    private void OnAdvChannelChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var adv = App.State.ModMetadata.Advanced(_pack.Id);
        adv.UpdateChannel = AdvChannelBox.SelectedIndex switch
        {
            1 => ModUpdateChannel.Release,
            2 => ModUpdateChannel.Beta,
            3 => ModUpdateChannel.Alpha,
            _ => null
        };
        App.State.ModMetadata.SaveAdvanced(_pack.Id);
        App.State.ModInventory.ApplyPackDefaults(_pack.Id, _all);
        _ = RecheckUpdatesAsync(_all.Where(m => m.Meta.UpdateChannel is null).ToList());
    }

    private void OnAdvChanged(object? sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var adv = App.State.ModMetadata.Advanced(_pack.Id);
        adv.AutoDownloadDependencies = AdvAutoDeps.IsChecked == true;
        adv.CascadeDisableDependents = AdvCascadeDependents.IsChecked == true;
        adv.CascadeDisableLibraries = AdvCascadeLibraries.IsChecked == true;
        adv.WarnOnUpdateIncompatible = AdvWarnUpdate.IsChecked == true;
        adv.ShowDependencyLines = AdvShowLines.IsChecked == true;
        App.State.ModMetadata.SaveAdvanced(_pack.Id);
    }

    // ── tools menu ──────────────────────────────────────────────────────────────

    private void OnTools(object? s, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();

        MenuItem Add(string header, Action action, bool enabled = true, string? tip = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (tip is not null) ToolTip.SetTip(mi, tip);
            mi.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception ex) { AppLog.LogError(nameof(ModManagementPage), ex); Say(ex.Message, true); }
            };
            menu.Items.Add(mi);
            return mi;
        }

        var toLocal = _all.Count(m => m.Side == ModSide.Server && !m.IsLocal);
        var toGame = _all.Count(m => m.IsLocal);
        Add(toLocal == 0 ? "Route Server-Only Mods to local/" : $"Route {toLocal} Server-Only Mod(s) to local/",
            () => _ = RouteServerToLocalAsync(), toLocal > 0,
            "Move server-marked jars out of the synced game/mods folder so they never ship to clients.");
        Add(toGame == 0 ? "Bring Local Mods Back to game/" : $"Bring {toGame} Local Mod(s) Back to game/",
            () => _ = RouteLocalToGameAsync(), toGame > 0,
            "Move jars in local/mods back into the synced game/mods folder.");

        menu.Items.Add(new Separator());
        Add("Enable All Extra Mods", () => SetExtras(true));
        Add("Disable All Extra Mods", () => SetExtras(false));

        menu.Items.Add(new Separator());
        Add("Import Mod Settings...", () => _ = ImportModSettingsAsync(), _all.Count > 0,
            "Copy categories, priorities, sizes, sides, notes and locks from another instance onto the mods this pack shares with it.");

        menu.Items.Add(new Separator());
        Add("Copy Mod List", CopyModList, _all.Count > 0);
        Add("Export Mod List...", () => _ = ExportModListAsync(), _all.Count > 0);
        Add("Export as a Modpack...", () => _ = ExportPackCard.ShowAsync(_pack));

        menu.Items.Add(new Separator());
        Add("Export Server + Client Mod Folder", ExportSideFolder, _pack.IsShared,
            _pack.IsShared ? null : "Needs 'Host this instance on the server': the split only means something for a pack collaborators download.");
        menu.ShowAt((Control)s!);
    }

    private async Task RouteServerToLocalAsync()
    {
        var targets = _all.Where(m => m.Side == ModSide.Server && !m.IsLocal).ToList();
        if (targets.Count == 0) { Say("No server-only mods in game/ to route."); return; }
        if (!await MainWindow.Current.ConfirmAsync("Route Server-Only Mods",
                $"Move {targets.Count} server-only mod(s) out of game/mods into local/mods?\n\n"
                + "They stop syncing to collaborators. You can move them back from this menu.", "Move", "Cancel"))
            return;
        await MoveModsAsync(targets, Path.Combine(App.State.Packs.LocalDir(_pack.Id), "mods"), "local/");
    }

    private async Task RouteLocalToGameAsync()
    {
        var targets = _all.Where(m => m.IsLocal).ToList();
        if (targets.Count == 0) { Say("No mods in local/ to move."); return; }
        if (!await MainWindow.Current.ConfirmAsync("Bring Local Mods Back",
                $"Move {targets.Count} mod(s) from local/mods back into game/mods?\n\n"
                + "They start syncing to collaborators again.", "Move", "Cancel"))
            return;
        await MoveModsAsync(targets, Path.Combine(App.State.Packs.GameDir(_pack.Id), "mods"), "game/");
    }

    private async Task MoveModsAsync(IReadOnlyList<PackMod> mods, string destDir, string label)
    {
        var failed = new List<string>();
        var moved = 0;
        try
        {
            Directory.CreateDirectory(destDir);
            foreach (var m in mods)
            {
                var name = Path.GetFileName(m.FilePath);
                try
                {
                    var dest = Path.Combine(destDir, name);
                    if (File.Exists(dest)) File.Delete(dest);
                    File.Move(m.FilePath, dest);
                    moved++;
                }
                catch (Exception ex) { failed.Add($"{name} ({ex.Message})"); }
            }
        }
        catch (Exception ex)
        {
            Say("Could not move mods: " + ex.Message, true);
            return;
        }

        await ReloadAsync();   // writes its own summary, so report after it
        Say($"Moved {moved} mod(s) to {label}" + (failed.Count > 0 ? $" · {failed.Count} could not be moved." : "."), failed.Count > 0);
        if (failed.Count > 0)
            await MainWindow.Current.AlertAsync("Move Mods",
                "These files could not be moved. They may be open in a running game:\n\n" + string.Join("\n", failed));
    }

    /// <summary>Copies another instance's categories and per-mod settings onto the mods this pack shares
    /// with it. Mods match by store id, so different versions still line up; the import only adds.</summary>
    private async Task ImportModSettingsAsync()
    {
        var onDone = new Action(ListEdited);
        await ImportFromInstanceAsync(_pack, _all, "Import Mod Settings",
            "Pick the instance to copy categories and per-mod settings from. Mods are matched across instances by their store id, so the same mod at a different version still lines up.",
            Say, onDone);
    }

    /// <summary>The import flow shared with the Categories tab: pick an instance, preview the plan, apply it.</summary>
    internal static Task ImportFromInstanceAsync(PackDetail pack, IReadOnlyList<PackMod> mods, string title,
        string subject, Action<string, bool> say, Action onDone) =>
        ImportFromInstanceAsync(pack.Id, mods, title, subject, say, onDone);

    internal static async Task ImportFromInstanceAsync(Guid packId, IReadOnlyList<PackMod> mods, string title,
        string subject, Action<string, bool> say, Action onDone)
    {
        try
        {
            var packs = (await App.State.Api.ListPacksAsync())
                .Where(p => p.Id != packId && !App.State.Settings.IsPackHidden(p.Id))
                .ToList();
            if (packs.Count == 0) { say("There is no other instance to import from.", false); return; }

            var source = await InstanceTabsUi.PickInstanceAsync(packs, title, subject, "Preview");
            if (source is null) return;

            var plan = App.State.ModMetadata.PlanCategoryImport(source.Id, packId, mods);
            if (plan.IsEmpty)
            {
                say($"Nothing to import from {source.Name}: this already has its categories and settings.", false);
                return;
            }
            if (!await MainWindow.Current.ConfirmAsync($"Import from {source.Name}", DescribePlan(plan, source.Name), "Import", "Cancel"))
                return;

            App.State.ModMetadata.ApplyCategoryImport(packId, plan);
            say($"Imported {plan.NewCategories.Count} categor{(plan.NewCategories.Count == 1 ? "y" : "ies")}, "
                + $"tagged {plan.TaggedMods} mod(s)"
                + (plan.FlaggedMods > 0 ? $" and copied settings onto {plan.FlaggedMods}" : "")
                + $" from {source.Name}.", false);
            onDone();
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ModManagementPage), ex);
            say("Import failed: " + ex.Message, true);
        }
    }

    /// <summary>The confirm text for a category and settings import.</summary>
    internal static string DescribePlan(ModMetadataService.CategoryImportPlan plan, string sourceName)
    {
        var lines = new List<string>
        {
            plan.NewCategories.Count > 0
                ? $"Add {plan.NewCategories.Count} categor{(plan.NewCategories.Count == 1 ? "y" : "ies")}: "
                  + string.Join(", ", plan.NewCategories.Take(8).Select(c => c.Name))
                  + (plan.NewCategories.Count > 8 ? $" and {plan.NewCategories.Count - 8} more" : "")
                : "No new categories: this pack already has all of them."
        };
        if (plan.SharedCategories.Count > 0)
            lines.Add($"{plan.SharedCategories.Count} categor{(plan.SharedCategories.Count == 1 ? "y is" : "ies are")} "
                      + "already here and will be reused as they are.");
        lines.Add(plan.TaggedMods > 0
            ? $"Tag {plan.TaggedMods} mod(s) in this pack the way {sourceName} has them."
            : "No mods to tag: the ones this pack shares with it are already tagged.");
        if (plan.FlaggedMods > 0)
            lines.Add($"Copy priority, content size, side, library, note and lock onto {plan.FlaggedMods} mod(s) "
                      + "that have no settings of their own here.");
        if (plan.UnmatchedSourceMods > 0)
            lines.Add($"{plan.UnmatchedSourceMods} mod(s) {sourceName} categorises are not installed here and are skipped.");
        lines.Add("");
        lines.Add("Nothing is removed or re-coloured. This only adds.");
        return string.Join("\n", lines);
    }

    // ── exporting the mod set ───────────────────────────────────────────────────

    /// <summary>The mod set as Markdown, one line per mod with version, store, state and page link,
    /// grouped by category when the list is sorted that way.</summary>
    private string BuildModListText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {_pack.Name}");
        sb.AppendLine($"{_pack.MinecraftVersion} · {_pack.Loader} · {_all.Count} mod(s), {_all.Count(m => m.Enabled)} enabled");
        sb.AppendLine();

        void Write(PackMod m)
        {
            var bits = new List<string> { m.VersionLabel, m.SourceLabel };
            if (!m.Enabled) bits.Add("disabled");
            if (m.IsLibrary) bits.Add("library");
            if (m.IsTesting) bits.Add("testing");
            if (m.IsExtra) bits.Add("extra");
            if (m.IsSideRestricted) bits.Add(m.Side == ModSide.Client ? "client-only" : "server-only");
            var line = $"- {m.DisplayName} ({string.Join(", ", bits)})";
            if (m.PageUrl is { } url) line += $" - {url}";
            sb.AppendLine(line);
        }

        var cmp = StringComparer.OrdinalIgnoreCase;
        if (SortBox.SelectedIndex == (int)ModListSortMode.Category)
        {
            foreach (var group in _all.GroupBy(m => m.PrimaryCategory, cmp).OrderBy(g => g.Key, cmp))
            {
                sb.AppendLine($"## {group.Key}");
                foreach (var m in group.OrderBy(m => m.DisplayName, cmp)) Write(m);
                sb.AppendLine();
            }
        }
        else
        {
            foreach (var m in _all.OrderBy(m => m.DisplayName, cmp)) Write(m);
        }
        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    private string BuildModListCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Name,Version,Source,Enabled,Categories,Priority,Content size,Side,File,Page");
        static string Q(string? v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
        foreach (var m in _all.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase))
            sb.AppendLine(string.Join(",",
                Q(m.DisplayName), Q(m.VersionLabel), Q(m.SourceLabel), Q(m.Enabled ? "yes" : "no"),
                Q(m.CategoriesLabel), Q(m.Priority.ToString()), Q(m.ContentSizeLabel),
                Q(m.Side.ToString()), Q(m.FileName), Q(m.PageUrl)));
        return sb.ToString();
    }

    private async void CopyModList()
    {
        if (_all.Count == 0) { Say("Nothing to copy."); return; }
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) { Say("Could not reach the clipboard. Try again.", true); return; }
        await clipboard.SetTextAsync(BuildModListText());
        Say($"Copied {_all.Count} mod(s) to the clipboard.");
    }

    private async Task ExportModListAsync()
    {
        if (_all.Count == 0) { Say("Nothing to export."); return; }
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Mod List",
            SuggestedFileName = SafeFileName(_pack.Name) + " mods.md",
            DefaultExtension = "md",
            FileTypeChoices =
            [
                new FilePickerFileType("Markdown") { Patterns = ["*.md"] },
                new FilePickerFileType("Text file") { Patterns = ["*.txt"] },
                new FilePickerFileType("CSV") { Patterns = ["*.csv"] }
            ]
        });
        if (file?.TryGetLocalPath() is not { } path) return;

        var text = path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? BuildModListCsv() : BuildModListText();
        try
        {
            await File.WriteAllTextAsync(path, text);
            Say($"Exported {_all.Count} mod(s) to {Path.GetFileName(path)}.");
        }
        catch (Exception ex)
        {
            Say("Export failed: " + ex.Message, true);
            await MainWindow.Current.AlertAsync("Export Mod List", "Could not write that file:\n\n" + ex.Message);
        }
    }

    private static string SafeFileName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    private async void SetExtras(bool enabled)
    {
        var n = 0;
        foreach (var m in _all.Where(m => m.IsExtra && m.Enabled != enabled))
        {
            App.State.ModInventory.SetEnabled(m, enabled);
            n++;
        }
        await ReloadAsync();
        Say(n == 0 ? "No extra mods to change." : $"{(enabled ? "Enabled" : "Disabled")} {n} extra mod(s).");
    }

    /// <summary>Copies every side-marked mod into a side-mods/ folder split by side. Only when sharing
    /// is on.</summary>
    private void ExportSideFolder()
    {
        if (!_pack.IsShared) { Say("Enable sharing for this pack before exporting side folders."); return; }
        var root = Path.Combine(App.State.Packs.PackRoot(_pack.Id), "side-mods");
        var serverDir = Path.Combine(root, "server");
        var clientDir = Path.Combine(root, "client");
        Directory.CreateDirectory(serverDir);
        Directory.CreateDirectory(clientDir);

        var n = 0;
        foreach (var m in _all.Where(m => m.IsSideRestricted && m.Enabled))
        {
            try
            {
                var dir = m.Side == ModSide.Server ? serverDir : clientDir;
                File.Copy(m.FilePath, Path.Combine(dir, Path.GetFileName(m.FilePath)), overwrite: true);
                n++;
            }
            catch { /* skip locked */ }
        }
        Say($"Exported {n} side-marked mod(s) to side-mods/.");
        SafeLaunch.OpenFolder(root);
    }

    // ── row handlers ────────────────────────────────────────────────────────────

    private static PackMod? ModOf(object? sender) => (sender as Control)?.DataContext as PackMod;

    /// <summary>Double-click opens the mod's page. Ctrl-click puts the mod in the selection or takes it
    /// out, and Shift-click selects every row from the last one picked, as in a file manager. The row's
    /// own buttons and checkbox handle their presses first.</summary>
    private void OnRowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ModOf(sender) is not { } mod) return;
        if (!e.GetCurrentPoint(sender as Visual).Properties.IsLeftButtonPressed) return;

        var modifiers = e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift);
        if (e.ClickCount == 1 && modifiers != KeyModifiers.None)
        {
            var extend = modifiers.HasFlag(KeyModifiers.Shift);
            mod.IsSelected = extend || !mod.IsSelected;
            ApplySelectionClick(mod, extend);
            e.Handled = true;
            return;
        }
        if (e.ClickCount == 2)
        {
            OpenModPage(mod);
            e.Handled = true;
        }
    }

    private void OnRowContext(object? sender, ContextRequestedEventArgs e)
    {
        if (ModOf(sender) is not { } mod) return;
        ModOptionsMenu.Build(TargetsFor(mod), BuildCtx()).ShowAt((Control)sender!, e.TryGetPosition(null, out _));
        e.Handled = true;
    }

    /// <summary>A click on a mod's name opens its store page. A mod with no page (an external jar) falls
    /// through to the normal row click.</summary>
    private void OnModNamePressed(object? sender, PointerPressedEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0) return;
        if (e.ClickCount != 1 || !e.GetCurrentPoint(sender as Visual).Properties.IsLeftButtonPressed) return;
        if (ModOf(sender) is not { PageUrl: { } url }) return;
        ModOptionsMenu.OpenUrl(url);
        e.Handled = true;
    }

    /// <summary>The store page. The Windows launcher opens its own detail page here; the Linux launcher
    /// has none, so the website opens.</summary>
    private void OpenModPage(PackMod mod)
    {
        if (mod.PageUrl is { } url) ModOptionsMenu.OpenUrl(url);
        else Say($"{mod.DisplayName} has no store page.");
    }

    private void OnOptions(object? sender, RoutedEventArgs e)
    {
        if (ModOf(sender) is not { } mod || sender is not Control anchor) return;
        ModOptionsMenu.BuildQuick(TargetsFor(mod), BuildCtx(), anchor).ShowAt(anchor);
    }

    /// <summary>Right-click on the "...": every option. Handled, or it bubbles to the row and opens a
    /// second menu.</summary>
    private void OnOptionsContext(object? sender, ContextRequestedEventArgs e)
    {
        if (ModOf(sender) is not { } mod || sender is not Control anchor) return;
        ModOptionsMenu.Build(TargetsFor(mod), BuildCtx()).ShowAt(anchor);
        e.Handled = true;
    }

    private void OnNoteClick(object? sender, RoutedEventArgs e)
    {
        if (ModOf(sender) is not { } mod) return;
        _ = EditNoteAsync(mod);
    }

    private async Task EditNoteAsync(PackMod mod)
    {
        var text = await ModOptionsCards.NoteAsync(mod.DisplayName, mod.Meta.Note ?? "");
        if (text is null) return;
        text = text.Trim();
        mod.Meta.Note = text.Length == 0 ? null : text;
        App.State.ModInventory.SaveMeta(_pack.Id, mod);
        ListEdited();
    }

    private void OnUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (ModOf(sender) is { } mod)
            ModOptionsMenu.RunUpdateButton(mod, m => _ = UpdateModAsync(m), m => _ = UpdateToVersionAsync(m));
    }

    /// <summary>Right-click on the Update button: the other kind of update. Handled, or it bubbles to the
    /// row and opens the full menu instead.</summary>
    private void OnUpdateContext(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is Control button && ModOf(sender) is { } mod)
            e.Handled = ModOptionsMenu.OpenUpdateButtonMenu(button, mod, m => _ = UpdateModAsync(m), m => _ = UpdateToVersionAsync(m));
    }

    private void OnToggleEnabled(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch tb || ModOf(tb) is not { } mod) return;
        var want = tb.IsChecked == true;
        if (want == mod.Enabled) return;   // equal means the binding is catching up, not a click
        _ = SetEnabledAsync(mod, want);
    }

    private ModOptionsContext BuildCtx() => BuildCtx(null);

    /// <summary>The menu's context. The secondary views pass their own refresh as <paramref name="onChanged"/>.</summary>
    internal ModOptionsContext BuildCtx(Action? onChanged) => new()
    {
        PackId = _pack.Id,
        Inventory = App.State.ModInventory,
        AllMods = _all,
        OnChanged = onChanged ?? ListEdited,
        OnOpenPage = OpenModPage,
        OnUpdate = list => _ = UpdateManyAsync(list),
        OnUpdateToVersion = m => _ = UpdateToVersionAsync(m),
        OnDelete = list => _ = DeleteManyAsync(list),
        OnReveal = Reveal,
        OnSetEnabled = (list, en) => _ = SetEnabledManyAsync(list, en),
        OnRecheckUpdates = list => _ = RecheckUpdatesAsync(list),
        OnCreateHostedMod = m => _ = HostFromList.CreateModAsync(m, _pack, (text, danger) => Say(text, danger), () => ReloadAsync()),
    };

    // ── multi-select ────────────────────────────────────────────────────────────

    /// <summary>The mods a right-click acts on: the whole selection when the clicked mod is part of it,
    /// otherwise just the clicked mod.</summary>
    private IReadOnlyList<PackMod> TargetsFor(PackMod mod)
    {
        var selected = _all.Where(m => m.IsSelected).ToList();
        return selected.Count > 0 && mod.IsSelected ? selected : new List<PackMod> { mod };
    }

    /// <summary>Ticking a row's checkbox. Shift-click gives every row from the last plain click to this
    /// one this checkbox's new state.</summary>
    private void OnSelectToggle(object? sender, RoutedEventArgs e) =>
        ApplySelectionClick(ModOf(sender), TopLevelShift());

    private bool TopLevelShift() => _shiftDown;
    private bool _shiftDown;

    private void ApplySelectionClick(PackMod? clicked, bool extend)
    {
        if (clicked is not null && extend && _selectionAnchor is not null && _selectionAnchor != clicked)
        {
            var order = _rendered.OfType<PackMod>().ToList();
            var from = order.IndexOf(_selectionAnchor);
            var to = order.IndexOf(clicked);
            if (from >= 0 && to >= 0)
            {
                var state = clicked.IsSelected;
                for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
                    order[i].IsSelected = state;
            }
        }
        else if (clicked is not null)
        {
            _selectionAnchor = clicked;
        }
        UpdateSelectionStatus();
    }

    private void OnClearSelection(object? sender, RoutedEventArgs e)
    {
        foreach (var m in _all) m.IsSelected = false;
        _selectionAnchor = null;
        UpdateSelectionStatus();
    }

    private void OnSelectAll(object? sender, RoutedEventArgs e)
    {
        foreach (var m in _rendered.OfType<PackMod>()) m.IsSelected = true;
        UpdateSelectionStatus();
    }

    private void UpdateSelectionStatus()
    {
        var selected = _all.Where(m => m.IsSelected).ToList();
        var n = selected.Count;
        SelectionBar.IsVisible = n > 0;
        if (n == 0) return;

        SelectionLabel.Text = $"{n} selected · Shift-click for a range · Ctrl+A all · Esc clear · Del delete";
        var updatable = selected.Count(m => m.HasUpdate);
        BulkUpdateButton.Content = updatable > 0 ? $"Update ({updatable})" : "Update";
        BulkUpdateButton.IsEnabled = updatable > 0;
        BulkEnableButton.IsEnabled = selected.Any(m => !m.Enabled);
        BulkDisableButton.IsEnabled = selected.Any(m => m.Enabled);
    }

    private IReadOnlyList<PackMod> Selected() => _all.Where(m => m.IsSelected).ToList();

    private async void OnBulkEnable(object? sender, RoutedEventArgs e)
    {
        try { await SetEnabledManyAsync(Selected(), true); }
        catch (Exception ex) { Say("Could not enable: " + ex.Message, true); }
    }

    private async void OnBulkDisable(object? sender, RoutedEventArgs e)
    {
        try { await SetEnabledManyAsync(Selected(), false); }
        catch (Exception ex) { Say("Could not disable: " + ex.Message, true); }
    }

    private async void OnBulkUpdate(object? sender, RoutedEventArgs e)
    {
        try { await UpdateManyAsync(Selected()); }
        catch (Exception ex) { Say("Update failed: " + ex.Message, true); }
    }

    private async void OnBulkDelete(object? sender, RoutedEventArgs e)
    {
        try { await DeleteManyAsync(Selected()); }
        catch (Exception ex) { Say("Delete failed: " + ex.Message, true); }
    }

    private void OnBulkOptions(object? sender, RoutedEventArgs e)
    {
        var targets = Selected();
        if (targets.Count == 0 || sender is not Control anchor) return;
        ModOptionsMenu.Build(targets, BuildCtx()).ShowAt(anchor);
    }

    // ── actions on mods ─────────────────────────────────────────────────────────

    private async Task SetEnabledManyAsync(IReadOnlyList<PackMod> mods, bool enabled)
    {
        var list = mods.ToList();
        // Ask once up front, not once per mod part-way through the run.
        if (enabled)
        {
            var clashing = list.Where(m => EnabledConflictsFor(m).Count > 0).ToList();
            if (clashing.Count > 0 && !await MainWindow.Current.ConfirmAsync("Marked Incompatible",
                    $"{NameList(clashing)} {(clashing.Count == 1 ? "is" : "are")} marked incompatible with "
                    + "mods that are already enabled.\n\nEnable the whole selection anyway?",
                    "Enable Anyway", "Cancel", danger: true))
                return;
        }
        foreach (var m in list) await SetEnabledAsync(m, enabled, confirmConflicts: false);
        ListEdited();
    }

    /// <param name="confirmConflicts">Ask before enabling a mod recorded as incompatible with something
    /// already on. Off for bulk runs, which ask once up front.</param>
    private async Task SetEnabledAsync(PackMod mod, bool enabled, bool confirmConflicts = true)
    {
        var adv = App.State.ModMetadata.Advanced(_pack.Id);
        var inv = App.State.ModInventory;

        if (enabled && confirmConflicts && EnabledConflictsFor(mod) is { Count: > 0 } clashes)
        {
            var go = await MainWindow.Current.ConfirmAsync("Marked Incompatible",
                $"{mod.DisplayName} is marked incompatible with {NameList(clashes)}, "
                + $"which {(clashes.Count == 1 ? "is" : "are")} enabled.\n\nEnable it anyway?",
                "Enable Anyway", "Cancel", danger: true);
            if (!go) { mod.Refresh(); return; }   // Refresh puts the switch back
        }

        if (!enabled)
        {
            // Disable the mod and everything that depends on it, plus library dependencies nothing else
            // still needs.
            var also = adv.CascadeDisableDependents
                ? ModGraphService.PlanDisable(_all, mod, adv.CascadeDisableLibraries).AlsoDisable
                : Array.Empty<PackMod>();
            if (!inv.SetEnabled(mod, false))
            {
                Say($"Could not disable {mod.DisplayName}.", true);
                mod.Refresh();
                return;
            }
            foreach (var m in also) inv.SetEnabled(m, false);
            Say(also.Count == 0 ? $"Disabled {mod.DisplayName}." : $"Disabled {mod.DisplayName} and {also.Count} dependent(s).");
        }
        else
        {
            var deps = adv.AutoDownloadDependencies ? ModGraphService.PlanEnable(_all, mod) : Array.Empty<PackMod>();
            if (!inv.SetEnabled(mod, true))
            {
                Say($"Could not enable {mod.DisplayName}.", true);
                mod.Refresh();
                return;
            }
            foreach (var m in deps) inv.SetEnabled(m, true);
            Say(deps.Count == 0 ? $"Enabled {mod.DisplayName}." : $"Enabled {mod.DisplayName} and {deps.Count} dependency(ies).");
        }
        if (confirmConflicts) ListEdited();
    }

    /// <summary>The enabled mods <paramref name="mod"/> is recorded as incompatible with, in either
    /// direction, since metadata from older builds may only record one side.</summary>
    private List<PackMod> EnabledConflictsFor(PackMod mod)
    {
        var keys = new HashSet<string>(mod.CandidateKeys, StringComparer.OrdinalIgnoreCase);
        var mine = new HashSet<string>(mod.Meta.IncompatibleWith, StringComparer.OrdinalIgnoreCase);
        return _all
            .Where(o => !ReferenceEquals(o, mod) && o.Enabled
                        && (o.Meta.IncompatibleWith.Any(keys.Contains) || o.CandidateKeys.Any(mine.Contains)))
            .ToList();
    }

    private static string NameList(IReadOnlyList<PackMod> mods)
    {
        var names = mods.Select(m => m.DisplayName).ToList();
        if (names.Count > 3) return string.Join(", ", names.Take(2)) + $" and {names.Count - 2} more";
        return names.Count switch
        {
            0 => "",
            1 => names[0],
            2 => names[0] + " and " + names[1],
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1]
        };
    }

    private async void OnUpdateAll(object? sender, RoutedEventArgs e)
    {
        try
        {
            var updatable = _all.Where(m => m.HasUpdate && m.LatestVersion is not null).ToList();
            if (updatable.Count == 0) { Say("Everything is up to date."); return; }

            // Like Windows: pick the mods in the review card, then run them with per-mod progress.
            var chosen = await ModUpdateReviewCard.ShowAsync(_pack, updatable);
            if (chosen is null || chosen.Count == 0) return;

            var summary = await ModUpdateProgressCard.RunAsync(_pack, chosen);
            await ReloadAsync();
            Say(summary.Describe());
        }
        catch (Exception ex) { Say("Update failed: " + ex.Message, true); }
    }

    private async Task UpdateManyAsync(IReadOnlyList<PackMod> mods)
    {
        var updatable = mods.Where(m => m.HasUpdate && m.LatestVersion is not null).ToList();
        if (updatable.Count == 0) { Say("No updates available for the selection."); return; }

        // Update-locked mods sit out a bulk run. Updating a single locked mod offers the override.
        var held = updatable.Where(m => m.Meta.UpdateLocked).ToList();
        var run = updatable.Where(m => !m.Meta.UpdateLocked).ToList();
        if (run.Count == 0)
        {
            if (held.Count > 1)
            {
                Say($"All {held.Count} mods with updates are locked: unlock them to update.");
                return;
            }
            if (!await ConfirmLockedUpdateAsync(held[0])) { Say(""); return; }
            run = held;
            held = new List<PackMod>();
        }

        var done = 0;
        var byHand = 0;
        foreach (var m in run)
        {
            Say($"Updating {m.DisplayName}... ({done + byHand + 1} of {run.Count})");
            try { if (await ModUpdater.InstallVersionAsync(m, m.LatestVersion!)) done++; }
            catch (ManualDownloadQueuedException) { byHand++; }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(ModManagementPage), ex);
                Say($"Updating {m.DisplayName} failed: {ex.Message}", true);
            }
        }
        await ReloadAsync();
        Say($"Updated {done} mod(s)" + (held.Count > 0 ? $", skipped {held.Count} locked." : ".")
            + (byHand == 0 ? "" : $" {byHand} to download by hand from CurseForge's website: see the window that opened."));
    }

    /// <summary>Asks before updating past a lock the user set. The lock stays on afterwards.</summary>
    private Task<bool> ConfirmLockedUpdateAsync(PackMod mod) =>
        MainWindow.Current.ConfirmAsync("Mod Is Locked",
            $"{mod.DisplayName} is locked to its current version, so bulk updates skip it.\n\n"
            + "Update it anyway? It stays locked afterwards.", "Update Anyway", "Keep Locked");

    private async Task UpdateModAsync(PackMod mod)
    {
        if (mod.LatestVersion is null) { Say($"{mod.DisplayName} is up to date."); return; }
        if (mod.Meta.UpdateLocked && !await ConfirmLockedUpdateAsync(mod)) { Say(""); return; }

        if (mod.Meta.UpdateIncompatible && App.State.ModMetadata.Advanced(_pack.Id).WarnOnUpdateIncompatible)
        {
            var go = await MainWindow.Current.ConfirmAsync("Update Warning",
                $"{mod.DisplayName} is marked as update-incompatible: updating it may break your setup.\n\nUpdate anyway?",
                "Update", "Cancel", danger: true);
            if (!go) return;
        }

        Say($"Updating {mod.DisplayName}...");
        try
        {
            // Keeps a disabled mod disabled, writes only a plain file name, and hands a file CurseForge
            // will not give out to the download-by-hand card.
            if (!await ModUpdater.InstallVersionAsync(mod, mod.LatestVersion)) { Say("No downloadable file."); return; }
            await ReloadAsync();
            Say($"Updated {mod.DisplayName}.");
        }
        catch (ManualDownloadQueuedException ex) { Say(ex.Message); }
        catch (Exception ex) { Say("Update failed: " + ex.Message, true); }
    }

    /// <summary>Picks a specific version (any channel, beta and alpha too) and installs it.</summary>
    private async Task UpdateToVersionAsync(PackMod mod)
    {
        if (mod.PrimaryMod is null) { Say($"{mod.DisplayName} isn't identified yet."); return; }

        Say($"Loading versions for {mod.DisplayName}...");
        IReadOnlyList<ModVersion> versions;
        try { versions = await ModUpdater.FetchVersionsAsync(mod.PrimaryMod); }
        catch (Exception ex) { Say("Could not load the versions: " + ex.Message, true); return; }
        if (versions.Count == 0) { Say($"No versions found for {mod.DisplayName}."); return; }

        var loader = _pack.Loader == LoaderKind.None ? null : _pack.Loader.ToString().ToLowerInvariant();
        var chosen = await ModOptionsCards.PickVersionAsync(mod.DisplayName, versions, _pack.MinecraftVersion, loader,
            mod.PrimaryVersion?.Id, mod.PrimaryVersion?.VersionNumber, mod.Meta.UpdateLocked);
        if (chosen is null) { Say(""); return; }

        // A lock holds the mod at its version in either direction, unless "Keep This Version" is ticked,
        // which already says where the lock should go.
        if (mod.Meta.UpdateLocked && !chosen.KeepVersion && !await ConfirmLockedUpdateAsync(mod)) { Say(""); return; }

        if (mod.Meta.UpdateIncompatible && App.State.ModMetadata.Advanced(_pack.Id).WarnOnUpdateIncompatible)
        {
            var go = await MainWindow.Current.ConfirmAsync("Update Warning",
                $"{mod.DisplayName} is marked as update-incompatible: changing its version may break your setup.\n\nContinue?",
                "Install", "Cancel", danger: true);
            if (!go) return;
        }

        Say($"Installing {mod.DisplayName} {chosen.Version.VersionNumber}...");
        try
        {
            if (await ModUpdater.InstallVersionAsync(mod, chosen.Version))
            {
                // After the install, so a failed download never leaves the mod pinned to a version it is not on.
                ModOptionsCards.ApplyKeepVersion(_pack.Id, mod, chosen);
                await ReloadAsync();
                Say($"Installed {mod.DisplayName} {chosen.Version.VersionNumber}" + (chosen.KeepVersion ? " and locked it there." : "."));
            }
            else Say("That version has no downloadable file.");
        }
        catch (ManualDownloadQueuedException ex) { Say(ex.Message); }
        catch (Exception ex) { Say("Install failed: " + ex.Message, true); }
    }

    private async Task DeleteManyAsync(IReadOnlyList<PackMod> mods)
    {
        if (mods.Count == 0) return;
        var msg = mods.Count == 1 ? $"Delete {Path.GetFileName(mods[0].FilePath)}?" : $"Delete {mods.Count} mods?";
        if (!await MainWindow.Current.ConfirmAsync("Delete Mods", msg, "Delete", "Cancel", danger: true)) return;

        var adv = App.State.ModMetadata.Advanced(_pack.Id);
        var failed = 0;
        foreach (var m in mods)
        {
            if (adv.CascadeDisableDependents)
                foreach (var dep in ModGraphService.PlanDisable(_all, m, adv.CascadeDisableLibraries).AlsoDisable)
                    App.State.ModInventory.SetEnabled(dep, false);
            try { File.Delete(m.FilePath); } catch { failed++; }
        }
        await ReloadAsync();
        Say(failed == 0 ? $"Deleted {mods.Count} mod(s)." : $"Deleted {mods.Count - failed} of {mods.Count}; {failed} could not be removed (in use?).", failed > 0);
    }

    private void Reveal(PackMod mod)
    {
        if (!SafeLaunch.RevealFile(mod.FilePath)) Say("The folder could not be opened.", true);
    }

    /// <summary>Re-renders the list and marks the heavy views stale. Used wherever a List action changes
    /// mod data (flags, categories, enable and disable, notes, updates).</summary>
    private void ListEdited()
    {
        // A flag edit can be the one that creates (or clears) a conflict, and the pill has to follow.
        PackModInventory.ResolveConflicts(_all);
        ApplyFilterSort();
        InvalidateSecondaryViews();
    }
}
