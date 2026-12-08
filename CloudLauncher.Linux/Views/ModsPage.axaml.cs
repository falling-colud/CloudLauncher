using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// Mods: the launcher-wide mod page, the Windows launcher's ModsView. It mirrors Modpack Management's
/// tabs (List View, Mod Browsing, Graph View, Categories) over <see cref="GlobalModSet"/>, with
/// <see cref="ModMetadataService.GlobalScope"/> in place of a pack id, one filter strip above all four
/// tabs, the folder chips (<see cref="ModFolderStore"/>), and the scan with its progress line. A row is
/// one mod wherever it lives; an action on it goes to every instance that has it. There is no global
/// Update All: one row can span instances with different versions and loaders.
/// </summary>
/// <remarks>Left out: the in-page store browser (Mod Browsing opens the instance mod browser for the
/// instance picked here), the browse filter fields, and the Windows launcher's import card with its
/// publish step (Import adds a jar to instances or to the defaults).</remarks>
public partial class ModsPage : UserControl, IShellPage, IRefreshable
{
    private const int TabList = 0, TabBrowse = 1, TabGraph = 2, TabCategories = 3;
    private const int GraphNodeCap = 3000;

    private readonly GlobalModSet _modSet = new(App.State.ModInventory, App.State.ModMetadata, App.State.TestScope);
    private readonly ModFolderStore _folders = new();
    private readonly Progress<string> _scanProgress;

    private CancellationTokenSource? _scanCts;
    private GlobalModSnapshot? _snapshot;
    private IReadOnlyList<PackSummary> _instances = [];
    private readonly List<GlobalModRow> _all = new();
    private List<GlobalModRow> _filtered = new();
    private List<object> _rendered = new();
    private readonly Dictionary<PackMod, GlobalModRow> _rowOf = new();
    private string? _note;
    private string _sort = SortName;
    private bool _reverseSort;
    private Guid? _scopeId;
    private string _searchText = "";
    private GlobalModRow? _anchor;
    private bool _shiftDown;
    private bool _ready;
    private bool _filling;
    private bool _loaded;
    private Action? _stateAction;

    private ModCategoriesTab? _categories;
    private ModGraphTab? _graph;
    private bool _categoriesDirty = true, _graphDirty = true;

    private const string SortName = "name", SortPriority = "priority", SortInstances = "instances",
        SortAdded = "added", SortSize = "size";

    /// <summary>One entry of the scope box. <paramref name="Id"/> is null for every instance.</summary>
    private sealed record ScopeRow(Guid? Id, string Label)
    {
        public override string ToString() => Label;
    }

    public ModsPage()
    {
        InitializeComponent();
        _scanProgress = new Progress<string>(line => { ListStatus.Text = line; });
        AddHandler(PointerPressedEvent, (_, e) => _shiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => _scanCts?.Cancel();
        ApplyStripForTab(TabList);
        RebuildFolderStrip();
        _ready = true;
    }

    public ShellNav Nav => ShellNav.Mods;

    public void OnShown()
    {
        _ = LoadAsync(force: false);
    }

    /// <summary>F5: reads every instance's mods folder again.</summary>
    public Task RefreshAsync() => LoadAsync(force: true);

    // ── keyboard ─────────────────────────────────────────────────────────────

    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (MainWindow.Current.IsCardOpen) return;
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox)
        {
            if (_all.Any(r => r.IsSelected)) { OnClearSelection(null, new RoutedEventArgs()); e.Handled = true; }
        }
        else if (e.Key == Key.A && e.KeyModifiers == KeyModifiers.Control && Tabs.SelectedIndex == TabList
                 && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox)
        {
            OnSelectAll(null, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    // ── loading ──────────────────────────────────────────────────────────────

    /// <summary>Reads every instance's mods folder: the remembered scan paints at once, a fresh one
    /// follows, and store identities are resolved after that.</summary>
    private async Task LoadAsync(bool force)
    {
        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        var ct = cts.Token;
        if (force) _modSet.Invalidate();

        var cached = force ? null : _modSet.Cached;
        if (cached is not null)
        {
            _snapshot = cached;
            SetRows(cached.Rows);
            _note = $"From the last scan, {TimeAgo(cached.ScannedUtc)}. Reading again...";
            ApplyFilter();
        }
        else if (!_loaded || force)
        {
            ShowState("Reading Mods", "Reading the mods folder in each instance.", null, null);
        }
        BusyBar.IsVisible = true;

        try
        {
            _instances = await InstancesAsync(ct);
            RebuildScopeBox();
            var libraryMods = await Task.Run(() => App.State.ModLibrary.Items(), ct);
            var snapshot = await Task.Run(() => _modSet.Build(_instances, libraryMods, _scanProgress, ct), ct);
            if (ct.IsCancellationRequested) return;

            _snapshot = snapshot;
            _note = null;
            SetRows(snapshot.Rows);
            _loaded = true;
            ApplyFilter();
            RebuildFolderStrip();
            InvalidateSecondary();

            // Identity resolution (hashing, store round trips) is the expensive half: after the list is up.
            var enriched = await Task.Run(() => _modSet.EnrichAsync(snapshot, libraryMods, _scanProgress, ct), ct);
            if (ct.IsCancellationRequested) return;
            _snapshot = enriched;
            SetRows(enriched.Rows);
            ApplyFilter();
            RebuildFolderStrip();
            InvalidateSecondary();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ModsPage), ex);
            if (_all.Count == 0)
                ShowState("Could Not Read Mods", "The instances' mods folders could not be read.", "Retry", () => _ = LoadAsync(true));
            else
                _note = "Some mods could not be read - the launcher log says why.";
        }
        finally
        {
            if (_scanCts == cts) BusyBar.IsVisible = false;
        }
    }

    private static string TimeAgo(DateTimeOffset when)
    {
        var span = DateTimeOffset.UtcNow - when;
        return span.TotalMinutes < 1 ? "just now"
            : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min ago"
            : span.TotalDays < 1 ? $"{(int)span.TotalHours} h ago"
            : $"{(int)span.TotalDays} d ago";
    }

    private static async Task<IReadOnlyList<PackSummary>> InstancesAsync(CancellationToken ct)
    {
        try { return await App.State.Api.ListPacksQuickAsync(ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ModsPage), ex);
            return [];
        }
    }

    /// <summary>Folds a fresh scan into the rows on screen, so the selection and the rows' own state survive.</summary>
    private void SetRows(IReadOnlyList<GlobalModRow> fresh)
    {
        var existing = _all.ToDictionary(r => r.Key, StringComparer.Ordinal);
        var next = new List<GlobalModRow>(fresh.Count);
        foreach (var row in fresh)
        {
            if (existing.TryGetValue(row.Key, out var old))
            {
                old.CopyFrom(row);
                next.Add(old);
            }
            else next.Add(row);
        }
        _all.Clear();
        _all.AddRange(next);
        _rowOf.Clear();
        foreach (var row in _all)
        {
            _rowOf[row.Mod] = row;
            foreach (var copy in row.Copies) _rowOf[copy.Mod] = row;
        }
        if (_anchor is not null && !_all.Contains(_anchor)) _anchor = null;
    }

    // ── states ───────────────────────────────────────────────────────────────

    private void ShowState(string? title, string? body, string? button, Action? action)
    {
        StatePanel.IsVisible = title is not null;
        ModItems.IsVisible = title is null;
        StateTitle.Text = title ?? "";
        StateBody.Text = body ?? "";
        StateButton.IsVisible = button is not null;
        StateButton.Content = button;
        _stateAction = action;
    }

    private void OnStateButton(object? sender, RoutedEventArgs e) => _stateAction?.Invoke();

    private void Note(string text)
    {
        _note = text;
        ListStatus.Text = text;
        MainWindow.Current.Toast(text);
    }

    private void Fail(string text, Exception? ex = null)
    {
        if (ex is not null) AppLog.LogError(nameof(ModsPage), ex);
        _note = text;
        ListStatus.Text = text;
        MainWindow.Current.Toast(text, danger: true);
    }

    // ── filtering, sorting, counting ─────────────────────────────────────────

    private bool Passes(GlobalModRow row, string query, HashSet<string>? members)
    {
        if (DefaultsOnlyButton.IsChecked == true && !row.IsDefault) return false;
        if (FilterShadowedOnly.IsChecked == true && !row.AnyShadowed) return false;
        if (FilterNotesOnly.IsChecked == true && !row.Mod.HasNote) return false;
        if (FilterHideDisabled.IsChecked == true && !row.EnabledEverywhere && !row.MixedEnabled) return false;
        if (members is not null && !members.Contains(row.Key)) return false;
        if (_scopeId is { } id && row.Copies.All(c => c.Instance.Id != id)) return false;
        var store = FilterSourceBox.SelectedIndex;
        if (store > 0 && !MatchesStore(row, store)) return false;
        return query.Length == 0 || MatchesQuery(row, query);
    }

    private static bool MatchesStore(GlobalModRow row, int index) => index switch
    {
        1 => row.Mod.PrimarySource == ModSource.CurseForge,
        2 => row.Mod.PrimarySource == ModSource.Modrinth,
        3 => row.Mod.IsExternal,
        _ => true
    };

    private static bool MatchesQuery(GlobalModRow row, string query)
    {
        var mod = row.Mod;
        return mod.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || mod.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || mod.VersionLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
            || mod.SourceLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
            || mod.CategoriesLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (mod.Note is { } note && note.Contains(query, StringComparison.OrdinalIgnoreCase))
            || row.Copies.Any(c => c.Instance.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private Comparison<GlobalModRow> Comparer()
    {
        var reverse = _reverseSort ? -1 : 1;
        var sort = _sort;
        return (a, b) =>
        {
            var primary = sort switch
            {
                SortPriority => b.Mod.Priority.CompareTo(a.Mod.Priority),
                SortInstances => b.InstanceCount.CompareTo(a.InstanceCount),
                SortAdded => b.Mod.AddedAt.CompareTo(a.Mod.AddedAt),
                SortSize => b.Mod.ContentSize.CompareTo(a.Mod.ContentSize),
                _ => string.Compare(a.Mod.DisplayName, b.Mod.DisplayName, StringComparison.CurrentCultureIgnoreCase)
            };
            if (primary != 0) return primary * reverse;
            var priority = b.Mod.Priority.CompareTo(a.Mod.Priority);
            if (priority != 0) return priority;
            var size = b.Mod.ContentSize.CompareTo(a.Mod.ContentSize);
            if (size != 0) return size;
            return string.Compare(a.Mod.DisplayName, b.Mod.DisplayName, StringComparison.CurrentCultureIgnoreCase);
        };
    }

    /// <summary>Narrows and orders the rows, renders them, and writes the count line.</summary>
    private void ApplyFilter()
    {
        var query = _searchText.Trim();
        var folder = _folders.Active;
        var members = folder is null ? null : new HashSet<string>(_folders.Members(folder), StringComparer.OrdinalIgnoreCase);

        _filtered = _all.Where(r => Passes(r, query, members)).ToList();
        _filtered.Sort(Comparer());

        _rendered = new List<object>();
        if (GroupByCategoryButton.IsChecked == true)
        {
            var fallback = this.FindResource("TextSecondaryBrush") as IBrush ?? Brushes.Gray;
            var cmp = StringComparer.CurrentCultureIgnoreCase;
            var groups = _filtered.GroupBy(r => r.PrimaryCategory, cmp)
                .OrderBy(g => string.IsNullOrEmpty(g.Key) || g.Key == "Uncategorized" ? 1 : 0)
                .ThenBy(g => g.Key, cmp);
            foreach (var g in groups)
            {
                var brush = ModLook.BrushOf(App.State.ModMetadata.CategoryColor(ModMetadataService.GlobalScope, g.Key)) ?? fallback;
                _rendered.Add(new ModGroupHeader(g.Key, g.Count(), brush));
                _rendered.AddRange(g);
            }
        }
        else _rendered.AddRange(_filtered);
        ModItems.ItemsSource = _rendered;

        var total = _all.Count;
        var shown = _filtered.Count;
        if (!_loaded && total == 0 && StatePanel.IsVisible && StateButton.IsVisible) { UpdateSelectionBar(); return; }
        if (total == 0 && _loaded)
            ShowState("No Mods Yet", "Nothing in any instance's mods folder, and nothing in your defaults. Import a jar you already have, or use Mod Browsing to find some.", "Import", () => OnImport(null, new RoutedEventArgs()));
        else if (shown == 0 && total > 0)
            ShowState("No Matches", "No mod matches the filters above. Clear one, or pick another instance.", null, null);
        else if (total > 0 || _loaded)
            ShowState(null, null, null, null);

        var defaults = _all.Count(r => r.IsDefault);
        var count = shown == total ? $"{total:N0} mod{(total == 1 ? "" : "s")}" : $"{shown:N0} of {total:N0} mods";
        if (defaults > 0) count += $"  ·  {defaults:N0} default{(defaults == 1 ? "" : "s")}";
        var note = _note ?? _snapshot?.Note;
        ListStatus.Text = note is null ? count : count + "  ·  " + note;
        SubtitleLabel.Text = _instances.Count == 0
            ? "Every mod in every instance, and the defaults the launcher keeps"
            : $"{count}  ·  {_instances.Count} instance{(_instances.Count == 1 ? "" : "s")}";
        UpdateSelectionBar();
    }

    /// <summary>A strip control moved: redraw the list, and mark the other tabs stale (the visible one is rebuilt).</summary>
    private void FilterChanged()
    {
        if (!_ready) return;
        ApplyFilter();
        InvalidateSecondary();
    }

    private void OnSearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        _searchText = SearchBox.Text ?? "";
        FilterChanged();
    }

    private void OnFilterChanged(object? sender, RoutedEventArgs e) => FilterChanged();
    private void OnDefaultsOnlyClick(object? sender, RoutedEventArgs e) => FilterChanged();
    private void OnGroupClick(object? sender, RoutedEventArgs e) => ApplyFilter();

    private void OnClearFilters(object? sender, RoutedEventArgs e)
    {
        _ready = false;
        FilterHideDisabled.IsChecked = false;
        FilterShadowedOnly.IsChecked = false;
        FilterNotesOnly.IsChecked = false;
        FilterSourceBox.SelectedIndex = 0;
        _ready = true;
        FilterChanged();
    }

    // ── sort ─────────────────────────────────────────────────────────────────

    private void OnSortClick(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        void Radio(string header, string key)
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, GroupName = "mods-sort", IsChecked = _sort == key };
            item.Click += (_, _) => { _sort = key; ApplyFilter(); InvalidateSecondary(); };
            menu.Items.Add(item);
        }
        Radio("Name", SortName);
        Radio("Priority", SortPriority);
        Radio("Instances", SortInstances);
        Radio("Add Date", SortAdded);
        Radio("Content Size", SortSize);
        menu.Items.Add(new Separator());
        var reverse = new MenuItem { Header = "Reverse", ToggleType = MenuItemToggleType.CheckBox, IsChecked = _reverseSort };
        reverse.Click += (_, _) => { _reverseSort = !_reverseSort; ApplyFilter(); InvalidateSecondary(); };
        menu.Items.Add(reverse);
        menu.ShowAt((Control)sender!);
    }

    // ── scope ────────────────────────────────────────────────────────────────

    private void RebuildScopeBox()
    {
        _filling = true;
        try
        {
            var wanted = _scopeId;
            var rows = new List<ScopeRow> { new(null, $"All instances ({_instances.Count})") };
            rows.AddRange(_instances.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(p => new ScopeRow(p.Id, p.Name)));
            PackScopeBox.ItemsSource = rows;
            var match = rows.FirstOrDefault(s => s.Id == wanted) ?? rows[0];
            _scopeId = match.Id;
            PackScopeBox.SelectedItem = match;

            var targets = _instances.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            BrowseTargetBox.ItemsSource = targets.Select(p => new ScopeRow(p.Id, p.Name)).ToList();
            BrowseTargetBox.SelectedItem = ((IEnumerable<ScopeRow>)BrowseTargetBox.ItemsSource).FirstOrDefault(s => s.Id == _scopeId)
                ?? ((IEnumerable<ScopeRow>)BrowseTargetBox.ItemsSource).FirstOrDefault();
        }
        finally { _filling = false; }
    }

    private void OnScopeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_filling || !_ready) return;
        _scopeId = (PackScopeBox.SelectedItem as ScopeRow)?.Id;
        FilterChanged();
        if (_scopeId is { } id && BrowseTargetBox.ItemsSource is IEnumerable<ScopeRow> rows)
            BrowseTargetBox.SelectedItem = rows.FirstOrDefault(s => s.Id == id) ?? BrowseTargetBox.SelectedItem;
    }

    private string InstanceName(Guid id) => _instances.FirstOrDefault(p => p.Id == id)?.Name ?? "That instance";

    // ── tabs ─────────────────────────────────────────────────────────────────

    private void OnTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || !ReferenceEquals(e.Source, Tabs)) return;
        ApplyStripForTab(Tabs.SelectedIndex);
        LoadSecondaryIfShown();
    }

    /// <summary>Points the filter strip at the tab now on screen: what does not apply is disabled and
    /// faded in place, with the reason in its tooltip.</summary>
    private void ApplyStripForTab(int tab)
    {
        static void Live(Control control, bool live, string tip)
        {
            control.IsEnabled = live;
            control.Opacity = live ? 1 : 0.4;
            ToolTip.SetTip(control, tip);
        }
        Live(SortButton, tab == TabList, tab switch
        {
            TabList => "Sort mods",
            TabBrowse => "The stores answer in their own relevance order.",
            TabGraph => "A canvas has no row order.",
            _ => "The board orders each category's mods by priority and size."
        });
        Live(GroupByCategoryButton, tab == TabList, tab == TabList ? "Group the list by category" : "Only the list groups by category.");
        Live(DefaultsOnlyButton, tab != TabBrowse, tab == TabBrowse ? "Store results are not yours yet." : "Show only your defaults");
        Live(FolderScroller, tab != TabBrowse, tab == TabBrowse ? "Folders file the mods already on this PC." : "Filter by folder");
        ToolTip.SetTip(PackScopeBox, tab == TabBrowse ? "Which instance to browse and install for" : "Narrow to one instance");
    }

    private void InvalidateSecondary()
    {
        _categoriesDirty = _graphDirty = true;
        LoadSecondaryIfShown();
    }

    private void LoadSecondaryIfShown()
    {
        if (Tabs.SelectedIndex == TabCategories) LoadCategories();
        else if (Tabs.SelectedIndex == TabGraph) LoadGraph();
    }

    /// <summary>An edit made inside the Categories or Graph tab: the list and the chips follow; the tab
    /// that raised it has already redrawn.</summary>
    private void OnSecondaryEdited()
    {
        App.State.ModMetadata.SyncManagedCategories(ModMetadataService.GlobalScope);
        ApplyFilter();
        RebuildFolderStrip();
        _categoriesDirty = Tabs.SelectedIndex != TabCategories;
        _graphDirty = Tabs.SelectedIndex != TabGraph;
    }

    private string? BoardScopeNote(bool includeScope = true)
    {
        var parts = new List<string>();
        if (includeScope && _scopeId is { } id) parts.Add($"in {InstanceName(id)}");
        if (_folders.Active is { } folder) parts.Add($"filed under '{folder}'");
        if (DefaultsOnlyButton.IsChecked == true) parts.Add("your defaults only");
        if (_searchText.Trim() is { Length: > 0 } query) parts.Add($"matching '{query}'");
        if (FilterHideDisabled.IsChecked == true) parts.Add("enabled only");
        if (FilterShadowedOnly.IsChecked == true) parts.Add("where an instance has its own copy");
        if (FilterNotesOnly.IsChecked == true) parts.Add("with a note");
        if (FilterSourceBox.SelectedIndex > 0 && FilterSourceBox.SelectedItem is ComboBoxItem { Content: string store })
            parts.Add($"from {store}");
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private void LoadCategories()
    {
        if (_categories is null)
        {
            _categories = new ModCategoriesTab(ModMetadataService.GlobalScope) { HostOwnsSearch = true };
            CategoriesHost.Content = _categories;
            _categoriesDirty = true;
        }
        if (!_categoriesDirty) return;
        _categoriesDirty = false;
        _categories.ScopeNote = BoardScopeNote();
        _categories.UnfilteredMods = _all.Select(r => r.Mod).ToList();
        _categories.Load(_filtered.Select(r => r.Mod).ToList(), BuildCtx, OnSecondaryEdited, () => _ = LoadAsync(true));
    }

    private void LoadGraph()
    {
        if (_snapshot is null)
        {
            GraphNotice.Text = "";
            ShowGraphHint("Nothing to Graph", "There are no instances to graph yet. Make one, and its mods appear here.");
            return;
        }
        var scope = _scopeId;
        var mods = scope is { } id
            ? _filtered.SelectMany(r => r.Copies.Where(c => c.Instance.Id == id).Select(c => c.Mod)).ToList()
            : _filtered.Select(r => r.Mod).ToList();
        if (mods.Count == 0)
        {
            GraphNotice.Text = "";
            ShowGraphHint("Nothing to Graph", _all.Count == 0
                ? "Nothing in any instance's mods folder yet."
                : "No mod matches the filters above. Clear one, or pick another instance.");
            return;
        }
        var dropped = Math.Max(0, mods.Count - GraphNodeCap);
        if (dropped > 0) mods = mods.Take(GraphNodeCap).ToList();
        GraphNotice.Text = GraphNoticeText(scope, mods.Count, dropped);
        GraphHint.IsVisible = false;
        GraphHost.IsVisible = true;
        if (_graph is null)
        {
            _graph = new ModGraphTab();
            GraphHost.Content = _graph;
            _graphDirty = true;
        }
        if (!_graphDirty) return;
        _graphDirty = false;
        var graph = _graph;
        Dispatcher.UIThread.Post(() =>
        {
            try { graph.Load(scope ?? ModMetadataService.GlobalScope, mods, BuildCtx, OnSecondaryEdited, false); }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(ModsPage), ex);
                _graphDirty = true;
                ShowGraphHint("That Graph Could Not Be Drawn", "The launcher log says why.");
            }
        }, DispatcherPriority.Background);
    }

    private string GraphNoticeText(Guid? scope, int drawn, int dropped)
    {
        var filters = BoardScopeNote(includeScope: false);
        var where = scope is { } id ? $"in {InstanceName(id)}" : "from every instance";
        var text = $"Graphing {drawn:N0} mod{(drawn == 1 ? "" : "s")} {where}" + (filters is null ? "." : $", {filters}.");
        if (scope is null)
            text += " One node per mod, so a link here can join two mods that no single instance loads together - pick an instance for the graph it really has.";
        if (dropped > 0)
            text += $" {dropped:N0} more {(dropped == 1 ? "is" : "are")} left out: the graph stops at {GraphNodeCap:N0} mods.";
        return text;
    }

    private void ShowGraphHint(string title, string body)
    {
        GraphHost.IsVisible = false;
        GraphHint.IsVisible = true;
        GraphHintTitle.Text = title;
        GraphHintBody.Text = body;
    }

    // ── the options menu on this page ────────────────────────────────────────

    private ModOptionsContext BuildCtx() => BuildCtx(null);

    private ModOptionsContext BuildCtx(Action? onChanged) => new()
    {
        // The one field that makes the shared options menu global: every flag edit ends at
        // SaveMeta(PackId, mod), so this writes the default instead of one instance's override.
        PackId = ModMetadataService.GlobalScope,
        Inventory = App.State.ModInventory,
        AllMods = _all.Select(r => r.Mod).ToList(),
        OnChanged = onChanged ?? OnPaneEdited,
        OnOpenPage = mod => { if (mod.PageUrl is { } url) ModOptionsMenu.OpenUrl(url); },
        OnReveal = mod => { if (RowFor(mod) is { } row) Reveal(row); },
        OnSetEnabled = (mods, enabled) => _ = SetEnabledAsync(RowsFor(mods), enabled),
        OnDelete = mods => _ = DeleteEverywhereAsync(RowsFor(mods)),
        OnRecheckUpdates = null
    };

    private GlobalModRow? RowFor(PackMod mod) => _rowOf.TryGetValue(mod, out var row) ? row : null;

    private IReadOnlyList<GlobalModRow> RowsFor(IEnumerable<PackMod> mods) =>
        mods.Select(RowFor).OfType<GlobalModRow>().Distinct().ToList();

    private void OnPaneEdited()
    {
        App.State.ModMetadata.SyncManagedCategories(ModMetadataService.GlobalScope);
        ApplyFilter();
        RebuildFolderStrip();
        _categoriesDirty = _graphDirty = true;
    }

    /// <summary>The shared options menu on a row set, with this page's own items after it.</summary>
    private MenuFlyout BuildMenu(IReadOnlyList<GlobalModRow> rows)
    {
        var menu = ModOptionsMenu.Build(rows.Select(r => r.Mod).ToList(), BuildCtx());
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Put in Instances...", () => _ = PutInAsync(rows)));
        if (rows.Any(r => !r.InLibrary && r.Copies.Count > 0))
            menu.Items.Add(Item("Make Default", () => _ = MakeDefaultAsync(rows)));
        if (rows.Any(r => r.InLibrary))
            menu.Items.Add(Item("Stop Being a Default", () => _ = StopBeingDefaultAsync(rows)));
        if (rows.Count == 1 && rows[0].Library is not null)
            menu.Items.Add(Item("Default Rules...", () => _ = EditRulesAsync(rows[0])));

        var folder = new MenuItem { Header = "Folder" };
        foreach (var name in _folders.Names())
        {
            var all = rows.All(r => _folders.Contains(name, r.Key));
            var captured = name;
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.CheckBox, IsChecked = all };
            item.Click += (_, _) => SetFolderMembership(rows, captured, !all);
            folder.Items.Add(item);
        }
        if (folder.Items.Count > 0) folder.Items.Add(new Separator());
        folder.Items.Add(Item("New Folder...", () => _ = CreateFolderAsync(rows)));
        menu.Items.Add(folder);
        return menu;
    }

    private static MenuItem Item(string header, Action onClick, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        mi.Click += (_, _) => onClick();
        return mi;
    }

    // ── rows ─────────────────────────────────────────────────────────────────

    private static GlobalModRow? RowOf(object? sender) => (sender as Control)?.DataContext as GlobalModRow;

    private IReadOnlyList<GlobalModRow> TargetsFor(GlobalModRow row)
    {
        var selected = _all.Where(r => r.IsSelected).ToList();
        return selected.Contains(row) ? selected : new[] { row };
    }

    private void OnRowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        if (!e.GetCurrentPoint(sender as Visual).Properties.IsLeftButtonPressed) return;
        var modifiers = e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift);
        if (e.ClickCount == 1 && modifiers != KeyModifiers.None)
        {
            var extend = modifiers.HasFlag(KeyModifiers.Shift);
            row.IsSelected = extend || !row.IsSelected;
            ApplySelectionClick(row, extend);
            e.Handled = true;
            return;
        }
        if (e.ClickCount == 2)
        {
            if (row.Mod.PageUrl is { } url) ModOptionsMenu.OpenUrl(url);
            e.Handled = true;
        }
    }

    private void OnRowContext(object? sender, ContextRequestedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        BuildMenu(TargetsFor(row)).ShowAt((Control)sender!, e.TryGetPosition(null, out _));
        e.Handled = true;
    }

    private void OnOptions(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        BuildMenu(TargetsFor(row)).ShowAt((Control)sender!);
    }

    private void OnModNamePressed(object? sender, PointerPressedEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0) return;
        if (e.ClickCount != 1 || !e.GetCurrentPoint(sender as Visual).Properties.IsLeftButtonPressed) return;
        if (RowOf(sender) is not { Mod.PageUrl: { } url }) return;
        ModOptionsMenu.OpenUrl(url);
        e.Handled = true;
    }

    private async void OnToggleEnabled(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row || sender is not ToggleSwitch toggle) return;
        var wanted = toggle.IsChecked == true;
        try { await SetEnabledAsync(new[] { row }, wanted); }
        catch (Exception ex) { Fail("That mod could not be switched.", ex); }
        finally { row.Refresh(); }
    }

    // ── selection ────────────────────────────────────────────────────────────

    private void OnSelectToggle(object? sender, RoutedEventArgs e) => ApplySelectionClick(RowOf(sender), _shiftDown);

    private void ApplySelectionClick(GlobalModRow? clicked, bool extend)
    {
        if (clicked is not null && extend && _anchor is not null && _anchor != clicked)
        {
            var order = _rendered.OfType<GlobalModRow>().ToList();
            var from = order.IndexOf(_anchor);
            var to = order.IndexOf(clicked);
            if (from >= 0 && to >= 0)
            {
                var state = clicked.IsSelected;
                for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++) order[i].IsSelected = state;
            }
        }
        else if (clicked is not null) _anchor = clicked;
        UpdateSelectionBar();
    }

    private void OnClearSelection(object? sender, RoutedEventArgs e)
    {
        foreach (var r in _all) r.IsSelected = false;
        _anchor = null;
        UpdateSelectionBar();
    }

    private void OnSelectAll(object? sender, RoutedEventArgs e)
    {
        foreach (var r in _rendered.OfType<GlobalModRow>()) r.IsSelected = true;
        UpdateSelectionBar();
    }

    private IReadOnlyList<GlobalModRow> Selected() => _all.Where(r => r.IsSelected).ToList();

    private void UpdateSelectionBar()
    {
        var n = _all.Count(r => r.IsSelected);
        SelectionBar.IsVisible = n > 0;
        if (n > 0) SelectionLabel.Text = $"{n} selected · Shift-click for a range · Ctrl+A all · Esc clear";
    }

    private async void OnBulkEnable(object? sender, RoutedEventArgs e) => await SetEnabledAsync(Selected(), true);
    private async void OnBulkDisable(object? sender, RoutedEventArgs e) => await SetEnabledAsync(Selected(), false);
    private async void OnBulkPutIn(object? sender, RoutedEventArgs e) => await PutInAsync(Selected());

    private void OnBulkOptions(object? sender, RoutedEventArgs e)
    {
        var rows = Selected();
        if (rows.Count == 0 || sender is not Control anchor) return;
        BuildMenu(rows).ShowAt(anchor);
    }

    // ── folders ──────────────────────────────────────────────────────────────

    private void RebuildFolderStrip()
    {
        var active = _folders.Active;
        FolderStrip.Children.Clear();
        Button Chip(string label, string count, bool isActive, string tip)
        {
            var b = new Button
            {
                Content = count.Length == 0 ? label : $"{label}  {count}"
            };
            b.Classes.Add("chip");
            if (isActive) b.Classes.Add("active");
            ToolTip.SetTip(b, tip);
            FolderStrip.Children.Add(b);
            return b;
        }

        var all = Chip("All Mods", _all.Count.ToString("N0"), active is null, "Every mod, in every folder");
        all.Click += (_, _) => { _folders.Active = null; RebuildFolderStrip(); FilterChanged(); };

        foreach (var name in _folders.Names())
        {
            var count = _folders.Count(name);
            var chip = Chip(name, count.ToString("N0"), string.Equals(active, name, StringComparison.Ordinal),
                $"{count} mod{(count == 1 ? "" : "s")} in {name} - right-click to rename or delete");
            var captured = name;
            chip.Click += (_, _) => { _folders.Active = captured; RebuildFolderStrip(); FilterChanged(); };
            chip.ContextRequested += (_, e) =>
            {
                var menu = new MenuFlyout();
                menu.Items.Add(Item("Rename Folder", () => _ = RenameFolderAsync(captured)));
                menu.Items.Add(Item("Delete Folder", () => _ = DeleteFolderAsync(captured)));
                menu.ShowAt(chip, true);
                e.Handled = true;
            };
        }

        var add = Chip("New Folder", "", false, "Make a folder to file mods under");
        add.Click += (_, _) => _ = CreateFolderAsync(null);
    }

    private async Task CreateFolderAsync(IReadOnlyList<GlobalModRow>? file)
    {
        try
        {
            var name = await InstanceTabsUi.PromptAsync("New Folder", "Folder name", "", "Create");
            if (string.IsNullOrWhiteSpace(name)) return;
            if (ModFolderStore.ReservedReason(name) is { Length: > 0 } why) { Note(why); return; }
            if (!_folders.Create(name)) { Note($"There is already a folder called '{name.Trim()}'."); return; }
            if (file is { Count: > 0 }) SetFolderMembership(file, name.Trim(), true);
            else { RebuildFolderStrip(); Note($"Created the folder '{name.Trim()}'."); }
        }
        catch (Exception ex) { Fail("That folder could not be created.", ex); }
    }

    private async Task RenameFolderAsync(string oldName)
    {
        try
        {
            var name = await InstanceTabsUi.PromptAsync("Rename Folder", "New folder name", oldName, "Rename");
            if (string.IsNullOrWhiteSpace(name) || name.Trim() == oldName) return;
            if (ModFolderStore.ReservedReason(name) is { Length: > 0 } why) { Note(why); return; }
            if (!_folders.Rename(oldName, name)) { Note($"There is already a folder called '{name.Trim()}'."); return; }
            RebuildFolderStrip();
            FilterChanged();
        }
        catch (Exception ex) { Fail("That folder could not be renamed.", ex); }
    }

    private async Task DeleteFolderAsync(string name)
    {
        try
        {
            var count = _folders.Count(name);
            var ok = await MainWindow.Current.ConfirmAsync("Delete Folder",
                count == 0
                    ? $"Delete the folder '{name}'?"
                    : $"Delete '{name}'? The {count} mod{(count == 1 ? "" : "s")} in it stay exactly where they are - only the folder goes.",
                "Delete", "Cancel", danger: true);
            if (!ok) return;
            _folders.Delete(name);
            RebuildFolderStrip();
            FilterChanged();
        }
        catch (Exception ex) { Fail("That folder could not be deleted.", ex); }
    }

    private void SetFolderMembership(IReadOnlyList<GlobalModRow> rows, string folder, bool member)
    {
        foreach (var row in rows) _folders.SetMembership(folder, row.Key, member);
        RebuildFolderStrip();
        FilterChanged();
        Note(member
            ? $"Filed {rows.Count} mod{(rows.Count == 1 ? "" : "s")} under '{folder}'."
            : $"Took {rows.Count} mod{(rows.Count == 1 ? "" : "s")} out of '{folder}'.");
    }

    // ── actions on mods ──────────────────────────────────────────────────────

    private void Reveal(GlobalModRow row)
    {
        try
        {
            var path = row.Library?.Path ?? row.Copies.FirstOrDefault()?.Mod.FilePath ?? row.Mod.FilePath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            if (!SafeLaunch.RevealFile(path)) Fail("That file could not be shown.");
        }
        catch (Exception ex) { Fail("That file could not be shown.", ex); }
    }

    /// <summary>Turns mods on or off in every instance that has them. A rename on disk, so the library
    /// copy is untouched and a default stays a default.</summary>
    private async Task SetEnabledAsync(IReadOnlyList<GlobalModRow> rows, bool enabled)
    {
        try
        {
            var copies = rows.SelectMany(r => r.Copies).Where(c => c.Mod.Enabled != enabled).ToList();
            if (copies.Count == 0)
            {
                Note(rows.Count == 1 && rows[0].Copies.Count == 0
                    ? "That mod is in your defaults and in no instance yet, so there is nothing to switch."
                    : $"Already {(enabled ? "on" : "off")} everywhere.");
                return;
            }
            var instances = copies.Select(c => c.Instance.Id).Distinct().Count();
            if (instances > 1 || copies.Count > 1)
            {
                var verb = enabled ? "Enable" : "Disable";
                var what = rows.Count == 1 ? rows[0].Mod.DisplayName : $"{rows.Count} mods";
                var ok = await MainWindow.Current.ConfirmAsync($"{verb} in {instances} Instances",
                    $"{verb} {what} in {instances} instance{(instances == 1 ? "" : "s")}? This renames the jar in each one; nothing is downloaded or deleted.",
                    verb, "Cancel");
                if (!ok) return;
            }
            var failed = 0;
            foreach (var copy in copies)
                if (!App.State.ModInventory.SetEnabled(copy.Mod, enabled)) failed++;
            foreach (var row in rows) { row.Mod.Refresh(); row.Refresh(); }
            FilterChanged();
            Note(failed == 0
                ? $"{(enabled ? "Enabled" : "Disabled")} {copies.Count} file{(copies.Count == 1 ? "" : "s")}."
                : $"{copies.Count - failed} changed, {failed} could not be renamed - the game may be running.");
        }
        catch (Exception ex) { Fail("Those mods could not be switched.", ex); }
    }

    private async Task DeleteEverywhereAsync(IReadOnlyList<GlobalModRow> rows)
    {
        try
        {
            var copies = rows.SelectMany(r => r.Copies).ToList();
            if (copies.Count == 0)
            {
                Note("That mod is not in any instance - Stop Being a Default is what removes the shared copy.");
                return;
            }
            var instances = copies.Select(c => c.Instance.Id).Distinct().Count();
            var what = rows.Count == 1 ? rows[0].Mod.DisplayName : $"{rows.Count} mods";
            var defaults = rows.Count(r => r.InLibrary);
            var keeps = defaults > 0
                ? $" The launcher keeps {(defaults == 1 ? "its copy" : "their copies")}, so {(defaults == 1 ? "it" : "they")} can be placed again."
                : "";
            var ok = await MainWindow.Current.ConfirmAsync("Delete from Every Instance",
                $"Delete {what} from {instances} instance{(instances == 1 ? "" : "s")}? {copies.Count} file{(copies.Count == 1 ? "" : "s")} will be removed.{keeps}",
                "Delete", "Cancel", danger: true);
            if (!ok) return;

            var deleted = 0;
            var failed = 0;
            foreach (var copy in copies)
            {
                try { File.Delete(copy.Mod.FilePath); deleted++; }
                catch (Exception ex) { failed++; AppLog.LogError(nameof(ModsPage), ex); }
            }
            foreach (var row in rows.Where(r => !r.InLibrary)) _folders.Forget(row.Key);
            Note(failed == 0
                ? $"Deleted {deleted} file{(deleted == 1 ? "" : "s")}."
                : $"Deleted {deleted}, {failed} could not be deleted - the game may be running.");
            await LoadAsync(force: true);
        }
        catch (Exception ex) { Fail("Those mods could not be deleted.", ex); }
    }

    /// <summary>Takes mods into the library with a rule seeded from the instances they are in.</summary>
    private async Task MakeDefaultAsync(IReadOnlyList<GlobalModRow> rows)
    {
        try
        {
            var candidates = rows.Where(r => !r.InLibrary && r.Copies.Count > 0).ToList();
            if (candidates.Count == 0) { Note("Those are already in your defaults."); return; }

            var versions = ContentDefaults.Join(candidates.SelectMany(r => r.Copies)
                .Select(c => c.Instance.MinecraftVersion).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()));
            var loaders = ContentDefaults.Join(candidates.SelectMany(r => r.Copies)
                .Where(c => c.Instance.Loader != LoaderKind.None).Select(c => c.Instance.Loader.ToString()));

            var what = candidates.Count == 1 ? candidates[0].Mod.DisplayName : $"{candidates.Count} mods";
            var rule = $"Minecraft {versions ?? "any"} · {loaders ?? "any loader"}";
            var ok = await MainWindow.Current.ConfirmAsync("Make Default",
                $"Have the launcher keep {what} and put {(candidates.Count == 1 ? "it" : "them")} in every instance that matches {rule}?\n\n"
                + $"The instances that already have {(candidates.Count == 1 ? "it" : "them")} keep their own copy - nothing there is moved or deleted. "
                + "You can narrow the rule afterwards from the row's own menu.",
                "Make Default", "Cancel");
            if (!ok) return;

            BusyBar.IsVisible = true;
            var added = 0;
            var problems = new List<string>();
            foreach (var row in candidates)
            {
                var donor = row.Copies[0].Mod;
                var policy = new ContentDefaultPolicy { Enabled = true, McVersionsCsv = versions, LoadersCsv = loaders, KeepLocal = true };
                try
                {
                    ListStatus.Text = $"Adding {donor.DisplayName}...";
                    await App.State.ModLibrary.AddFromFileAsync(donor.FilePath, policy, donor.PrimarySource, donor.PrimaryMod?.Id,
                        donor.PrimaryVersion?.Id, donor.PrimaryVersion?.VersionNumber, row.Key);
                    added++;
                }
                catch (Exception ex)
                {
                    AppLog.LogError(nameof(ModsPage), ex);
                    problems.Add(donor.DisplayName);
                }
            }
            Note(problems.Count == 0
                ? $"{added} mod{(added == 1 ? " is" : "s are")} now a default - {rule}."
                : $"{added} added, {problems.Count} failed ({string.Join(", ", problems.Take(3))}).");
            await ReconcileAllAsync();
        }
        catch (Exception ex) { Fail("Those mods could not be made defaults.", ex); }
    }

    private async Task StopBeingDefaultAsync(IReadOnlyList<GlobalModRow> rows)
    {
        try
        {
            var defaults = rows.Where(r => r.Library is not null).ToList();
            if (defaults.Count == 0) return;
            var what = defaults.Count == 1 ? defaults[0].Mod.DisplayName : $"{defaults.Count} mods";
            var held = defaults.Sum(r => r.Copies.Count);
            var ok = await MainWindow.Current.ConfirmAsync("Stop Being a Default",
                $"Stop the launcher keeping {what}?\n\n"
                + (held > 0
                    ? $"The {held} instance cop{(held == 1 ? "y" : "ies")} keep working and are not deleted - the launcher just stops putting this in new instances."
                    : "Nothing is deleted from any instance."),
                "Stop", "Cancel");
            if (!ok) return;
            foreach (var row in defaults) await App.State.ModLibrary.RemoveAsync(row.Library!.Key);
            Note($"{defaults.Count} mod{(defaults.Count == 1 ? " is" : "s are")} no longer a default.");
            await LoadAsync(force: true);
        }
        catch (Exception ex) { Fail("Those defaults could not be removed.", ex); }
    }

    private async Task EditRulesAsync(GlobalModRow row)
    {
        try
        {
            var policy = await ModsHubCards.RulesAsync(row, _instances);
            if (policy is null || row.Library is not { } item) return;
            App.State.ModLibrary.SetRules(item.Key, policy);
            await ReconcileAllAsync();
        }
        catch (Exception ex) { Fail("Those rules could not be saved.", ex); }
    }

    /// <summary>Brings every instance in line with the defaults, after telling the user about a
    /// same-mod-different-file-name collision.</summary>
    private async Task ReconcileAllAsync()
    {
        if (await CollisionsBlockAsync()) return;
        BusyBar.IsVisible = true;
        ListStatus.Text = "Applying your defaults...";
        var changed = 0;
        var refused = 0;
        var problems = new List<string>();
        foreach (var instance in _instances)
        {
            try
            {
                var result = await App.State.ModLibrary.ReconcileAsync(instance);
                if (result.Refused) { refused++; continue; }
                if (result.DidAnything) changed++;
            }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(ModsPage), ex);
                problems.Add(instance.Name);
            }
        }
        var parts = new List<string> { changed == 0 ? "Everything is already as your defaults ask." : $"{changed} instance{(changed == 1 ? "" : "s")} updated." };
        if (refused > 0) parts.Add($"{refused} skipped - the game is running there.");
        if (problems.Count > 0) parts.Add($"{problems.Count} failed ({string.Join(", ", problems.Take(3))}).");
        Note(string.Join(" ", parts));
        await LoadAsync(force: true);
    }

    private async Task<bool> CollisionsBlockAsync()
    {
        if (_snapshot is null) return false;
        var byInstance = _snapshot.Rows.SelectMany(r => r.Copies).GroupBy(c => c.Instance.Id)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<PackMod>)g.Select(c => c.Mod).ToList());
        var clashes = new List<string>();
        foreach (var item in App.State.ModLibrary.Items())
            foreach (var instance in _instances)
            {
                if (!App.State.ModLibrary.Admits(item, instance, out _)) continue;
                if (!byInstance.TryGetValue(instance.Id, out var installed)) continue;
                if (ModLibraryService.ConflictsWithInstalled(item, installed, out var why))
                    clashes.Add($"{instance.Name} - {item.DisplayName}: {why}");
            }
        if (clashes.Count == 0) return false;

        var go = await MainWindow.Current.ConfirmAsync("Two Copies of the Same Mod",
            $"{clashes.Count} instance{(clashes.Count == 1 ? "" : "s")} would end up with two file names for one mod, which stops the game starting:\n\n"
            + string.Join("\n", clashes.Take(5)) + (clashes.Count > 5 ? $"\n...and {clashes.Count - 5} more" : "")
            + "\n\nNarrow the rule, or delete the instance's own copy first.",
            "Apply Anyway", "Stop", danger: true);
        if (go) return false;
        Note("Nothing was placed. Narrow the rule, or remove the instance's own copy of that mod.");
        return true;
    }

    // ── putting a mod in chosen instances ────────────────────────────────────

    private async Task PutInAsync(IReadOnlyList<GlobalModRow> rows)
    {
        try
        {
            if (rows.Count == 0) return;
            if (_instances.Count == 0) { Note("There are no instances to put a mod in yet."); return; }
            var picks = _instances.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(instance =>
            {
                var have = rows.Count(r => r.Copies.Any(c => c.Instance.Id == instance.Id));
                var all = have == rows.Count;
                return new ModsHubCards.Pick
                {
                    Instance = instance,
                    Detail = DescribePickTarget(instance, rows, have),
                    Tip = all ? "Already here. Taking it back out is Delete, or Stop Being a Default - not a tick box." : $"Put it in {instance.Name}",
                    CanChoose = !all,
                    Chosen = all
                };
            }).ToList();

            var heading = rows.Count == 1 ? $"Put {rows[0].Mod.DisplayName} in..." : $"Put {rows.Count} mods in...";
            var chosen = await ModsHubCards.PickInstancesAsync(heading,
                "Ticked instances get the shared copy - one copy of the bytes, however many instances hold it. An instance that already has its own copy keeps it.",
                picks, "Add to Instances",
                n => n == 0
                    ? $"Tick the instances that should have {(rows.Count == 1 ? "it" : "them")}."
                    : $"{rows.Count} mod{(rows.Count == 1 ? "" : "s")} into {n} instance{(n == 1 ? "" : "s")}.");
            if (chosen is null || chosen.Count == 0) return;
            await AddToInstancesAsync(rows, chosen);
        }
        catch (Exception ex) { Fail("Those mods could not be added.", ex); }
    }

    private static string DescribePickTarget(PackSummary instance, IReadOnlyList<GlobalModRow> rows, int have)
    {
        var parts = new List<string>
        {
            $"Minecraft {(string.IsNullOrWhiteSpace(instance.MinecraftVersion) ? "unknown" : instance.MinecraftVersion)}"
            + (instance.Loader == LoaderKind.None ? "" : $" · {instance.Loader}")
        };
        if (have == rows.Count) parts.Add("already here");
        else if (have > 0) parts.Add($"{have} of {rows.Count} already here");
        if (MismatchNote(instance, rows) is { Length: > 0 } warning) parts.Add(warning);
        return string.Join("  ·  ", parts);
    }

    private static string MismatchNote(PackSummary instance, IReadOnlyList<GlobalModRow> rows)
    {
        var already = rows.SelectMany(r => r.Copies).Select(c => c.Instance).ToList();
        var many = rows.Count > 1 ? "these" : "this";
        var loaders = already.Select(i => i.Loader).Where(l => l != LoaderKind.None).Distinct().ToList();
        if (instance.Loader != LoaderKind.None && loaders.Count > 0 && !loaders.Contains(instance.Loader))
            return $"you only run {many} on {string.Join("/", loaders)}";
        var versions = already.Select(i => i.MinecraftVersion).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (instance.MinecraftVersion is { Length: > 0 } mc && versions.Count > 0
            && !versions.Contains(mc.Trim(), StringComparer.OrdinalIgnoreCase))
            return $"you only run {many} on {string.Join(", ", versions.Take(3))}";
        return "";
    }

    /// <summary>Uses the defaults engine: an allowlist rule or an instance's Forced answer, after which
    /// the reconcile links the files in. Always additive.</summary>
    private async Task AddToInstancesAsync(IReadOnlyList<GlobalModRow> rows, IReadOnlyList<PackSummary> targets)
    {
        BusyBar.IsVisible = true;
        var ids = targets.Select(t => t.Id).ToList();
        var ruled = 0;
        var forced = 0;
        var problems = new List<string>();

        foreach (var row in rows)
        {
            try
            {
                ListStatus.Text = $"Adding {row.Mod.DisplayName}...";
                var item = row.Library;
                if (item is null)
                {
                    if (row.Copies.Count == 0) { problems.Add(row.Mod.DisplayName); continue; }
                    var donor = row.Copies[0].Mod;
                    item = await App.State.ModLibrary.AddFromFileAsync(donor.FilePath,
                        new ContentDefaultPolicy { Enabled = true, IncludePackIds = [.. ids], KeepLocal = true },
                        donor.PrimarySource, donor.PrimaryMod?.Id, donor.PrimaryVersion?.Id, donor.PrimaryVersion?.VersionNumber, row.Key);
                    ruled++;
                }
                else
                {
                    var policy = App.State.ModLibrary.Rules(item.Key);
                    if (!policy.Enabled) { policy.Enabled = true; AddIds(policy, ids); ruled++; }
                    else if (policy.IncludePackIds.Count > 0) { AddIds(policy, ids); ruled++; }
                    else forced++;
                    policy.ExcludePackIds.RemoveAll(ids.Contains);
                    App.State.ModLibrary.SetRules(item.Key, policy);
                }
                foreach (var id in ids) App.State.ContentDefaults.SetChoice(id, item.Key, ContentDefaultChoice.Forced);
            }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(ModsPage), ex);
                problems.Add(row.Mod.DisplayName);
            }
        }

        var place = targets.Count == 1 ? targets[0].Name : $"{targets.Count} instances";
        var said = new List<string>();
        if (ruled > 0) said.Add($"{ruled} mod{(ruled == 1 ? " is" : "s are")} now set for {place}");
        if (forced > 0)
            said.Add($"{forced} already {(forced == 1 ? "has a rule, so it is" : "have rules, so they are")} switched on for {place} without changing {(forced == 1 ? "it" : "them")}");
        if (problems.Count > 0) said.Add($"{problems.Count} failed ({string.Join(", ", problems.Take(3))})");
        Note(said.Count == 0 ? "Nothing to add." : string.Join(". ", said) + ".");
        await ReconcileAllAsync();
    }

    private static void AddIds(ContentDefaultPolicy policy, IReadOnlyList<Guid> ids)
    {
        foreach (var id in ids)
            if (!policy.IncludePackIds.Contains(id)) policy.IncludePackIds.Add(id);
    }

    // ── header buttons ───────────────────────────────────────────────────────

    /// <summary>Picks jars, then the instances that should get them. No instance ticked keeps the jar in
    /// your library only.</summary>
    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await MainWindow.Current.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import mods",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("Mod jars") { Patterns = ["*.jar"] }]
            });
            var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            if (paths.Count == 0) return;

            var picks = _instances.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(i => new ModsHubCards.Pick
            {
                Instance = i,
                Detail = $"Minecraft {(string.IsNullOrWhiteSpace(i.MinecraftVersion) ? "unknown" : i.MinecraftVersion)}"
                         + (i.Loader == LoaderKind.None ? "" : $" · {i.Loader}"),
                Tip = $"Copy into {i.Name}",
                Chosen = i.Id == _scopeId
            }).ToList();
            var heading = paths.Count == 1 ? $"Import {Path.GetFileName(paths[0])}" : $"Import {paths.Count} Mods";
            var chosen = await ModsHubCards.PickInstancesAsync(heading,
                "Pick the instances that get a copy. With none ticked the jar goes to your library only.",
                picks, "Import",
                n => n == 0 ? "Library only." : $"Into {n} instance{(n == 1 ? "" : "s")}.", allowNone: true);
            if (chosen is null) return;

            var done = 0;
            foreach (var path in paths)
            {
                if (chosen.Count == 0)
                {
                    await App.State.ModLibrary.AddFromFileAsync(path, ContentDefaultPolicy.Off());
                    done++;
                    continue;
                }
                foreach (var instance in chosen)
                {
                    App.State.Packs.EnsurePackFolder(instance.Id, instance.Name, instance.IsShared);
                    var dir = Path.Combine(App.State.Packs.GameDir(instance.Id, instance.Name), "mods");
                    Directory.CreateDirectory(dir);
                    File.Copy(path, UniqueFilePath(dir, Path.GetFileName(path)), overwrite: false);
                    done++;
                }
            }
            Note($"Imported {paths.Count} mod{(paths.Count == 1 ? "" : "s")}"
                 + (chosen.Count == 0 ? " into your library." : $" into {chosen.Count} instance{(chosen.Count == 1 ? "" : "s")}."));
            await LoadAsync(force: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Fail("That import could not be finished.", ex); }
    }

    private static string UniqueFilePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        if (!File.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var n = 2; ; n++)
        {
            path = Path.Combine(folder, $"{stem} ({n}){ext}");
            if (!File.Exists(path)) return path;
        }
    }

    private void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            string folder;
            if (_scopeId is { } id && _instances.FirstOrDefault(p => p.Id == id) is { } instance)
            {
                App.State.Packs.EnsurePackFolder(instance.Id, instance.Name, instance.IsShared);
                folder = Path.Combine(App.State.Packs.GameDir(instance.Id, instance.Name), "mods");
            }
            else folder = App.State.Library.FolderFor(LibraryKind.Mod);
            Directory.CreateDirectory(folder);
            if (!SafeLaunch.OpenFolder(folder)) Fail("That folder could not be opened.");
        }
        catch (Exception ex) { Fail("That folder could not be opened.", ex); }
    }

    private async void OnRefresh(object? sender, RoutedEventArgs e)
    {
        try { await LoadAsync(force: true); }
        catch (OperationCanceledException) { }
    }

    // ── mod browsing ─────────────────────────────────────────────────────────

    private async void OnOpenBrowser(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (BrowseTargetBox.SelectedItem is not ScopeRow { Id: { } id })
            {
                Note("Make an instance first, then pick it here.");
                return;
            }
            var pack = await App.State.Api.GetPackAsync(id);
            MainWindow.Current.Navigate(new ModBrowserPage(pack));
        }
        catch (Exception ex) { Fail("The mod browser could not be opened.", ex); }
    }
}
