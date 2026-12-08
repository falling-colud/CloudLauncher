using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using Kind = CloudLauncher.Services.ConfigHubService.FileKind;
using Entry = CloudLauncher.Services.ConfigHubService.Entry;
using GroupState = CloudLauncher.Services.ConfigHubService.GroupState;
using static CloudLauncher.Views.ContentLibraryUi;

namespace CloudLauncher.Views;

/// <summary>
/// Config &amp; scripts: read, edit, compare and copy the config files and KubeJS scripts inside each
/// instance from one place (the Windows launcher's ConfigHubView).
/// </summary>
/// <remarks>
/// <para>Each row is a game-relative path (<c>config/jei/jei-client.ini</c>) with the instances that have a
/// file there and whether their copies match. All disk work runs in <see cref="Task.Run"/> behind
/// <see cref="_workCts"/>; <see cref="ConfigHubService"/> remembers scans across launches so the first frame
/// shows the last results. Every scan also asks <see cref="ConfigEditTracker"/> which files have been edited
/// since the launcher first saw them, which drives the Edited chip and the defaultconfigs actions.</para>
/// <para>The actions are in ConfigsPage.Actions.cs; the cards are ConfigEditorCard, ConfigCompareCard and
/// ConfigCopyCard.</para>
/// </remarks>
public partial class ConfigsPage : UserControl, IShellPage, IRefreshable
{
    private readonly ObservableCollection<ConfigFileRow> _rows = new();
    private readonly ObservableCollection<ConfigCopyRow> _copies = new();
    private readonly ObservableCollection<ConfigHitRow> _hits = new();
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(200) };

    /// <summary>Which files are edited and how they stand against defaultconfigs. Replaced by every scan.</summary>
    private ConfigEditTracker.Snapshot _edits = ConfigEditTracker.Snapshot.Empty;

    private bool _editedOnly;
    private bool _filling;
    private bool _scanned;
    private bool _loading;
    private string? _note;
    private Guid? _restoredPackId;

    private List<PackSummary> _packs = new();
    private List<Entry> _scan = new();
    private Dictionary<string, GroupState> _groupStates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>KubeJS error lines per instance, keyed by script file name. Filled by the scan.</summary>
    private Dictionary<Guid, Dictionary<string, List<string>>> _kubeErrors = new();

    /// <summary>Content-search hits keyed by full path, or null when no content search is active. Non-null
    /// with zero entries for a search that matched nothing, which is a different state.</summary>
    private Dictionary<string, List<ConfigHubService.SearchHit>>? _contentHits;

    private Kind? _kindFilter;
    private SortMode _sort = SortMode.Path;
    private bool _differsOnly;

    /// <summary>Cancels the page's background work. Only one job runs at a time, since a scan and a copy
    /// racing over the same tree could lose a config.</summary>
    private CancellationTokenSource? _workCts;

    /// <summary>Guards the async detail load against a stale result arriving after the user has moved on.</summary>
    private int _detailToken;

    private string _emptyTitle = "";
    private string _emptyBody = "";
    private string _emptyGlyph = "";

    private enum SortMode { Name, Path, Modified, Size, Diff }

    private readonly ModStatePanelHost _state;

    /// <summary>The instance this page is pinned to (the Configs tab of its Modpack Management), or null
    /// for the whole-launcher page. It still scans every instance, so compare and "copy to other
    /// instance" keep working; only the list, the edit tracking and the wording are about one.</summary>
    private readonly PackSummary? _scope;

    /// <summary>The loading line of the pinned page ("this instance" instead of "each instance").</summary>
    private string? _loadingLine;

    public ConfigsPage() : this(scope: null) { }

    /// <summary>The page pinned to one instance, for the Configs tab of its Modpack Management.</summary>
    public ConfigsPage(PackDetail pack) : this(ScopeOf(pack)) { }

    private static PackSummary ScopeOf(PackDetail pack) => new(
        pack.Id, pack.Name, pack.Description, pack.OwnerId, pack.OwnerUsername, pack.Visibility,
        pack.IsShared, pack.IsEmpty, pack.MinecraftVersion, pack.Loader, pack.LoaderVersion,
        pack.CreatedAt, pack.UpdatedAt, pack.EffectivePermissions, pack.Summary);

    private ConfigsPage(PackSummary? scope)
    {
        InitializeComponent();
        _scope = scope;
        _state = new ModStatePanelHost(StatePanel, StatusLabel, CountLabel, BusyBar, BusyCancelButton);
        FileList.ItemsSource = _rows;
        CopiesList.ItemsSource = _copies;
        HitsList.ItemsSource = _hits;
        StatePanel.RetryRequested += () => _ = LoadAsync(force: true);

        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            Refresh();
        };
        SearchBox.TextChanged += (_, _) =>
        {
            _searchDebounce.Stop();
            _searchDebounce.Start();
        };
        ContentQueryBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            OnRunContentSearch(this, e);
            e.Handled = true;
        };
        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);
        FileList.AddHandler(KeyDownEvent, OnFileListKeyDown, RoutingStrategies.Tunnel);

        // The instance tab starts on the plain list: the hub's remembered filter belongs to the hub.
        if (scope is null) RestoreFilter();
        else ApplyScopedLayout(scope);
        MarkToggle(DiffersToggle, _differsOnly);
        RebuildKindChips(null, null);
        RebuildEditedChip(0);

        // A tab is not shown through the shell, so it loads itself when it comes on screen.
        if (scope is not null) AttachedToVisualTree += (_, _) => _ = LoadAsync(force: false);
        DetachedFromVisualTree += (_, _) => _workCts?.Cancel();
    }

    public ShellNav Nav => ShellNav.Configs;

    /// <summary>Fits the page into a tab: no page title (the tab says it), no instance picker, and the
    /// side margins dropped, since the tab's own page already has them. The defaultconfigs button is
    /// hidden where the loader never reads that folder.</summary>
    private void ApplyScopedLayout(PackSummary scope)
    {
        _loadingLine = "Reading this instance's config, kubejs and defaultconfigs folders.";
        HeaderPanel.IsVisible = false;
        Divider.IsVisible = false;
        PackFilterBox.IsVisible = false;
        FilterBar.Margin = new Thickness(0, 0, 0, 6);
        ChipRow.Margin = new Thickness(0, 4, 0, 12);
        ContentSearchBar.Margin = new Thickness(0, 0, 0, 12);
        ListArea.Margin = new Thickness(0, 0, 0, 12);
        ToolTip.SetTip(SearchInFilesButton, "Search inside every config and script in this instance");
        if (ConfigHubService.NoDefaultConfigsReason(scope.Loader) is not null) DefaultsButton.IsVisible = false;
    }

    public void OnShown()
    {
        // The shell may show the page again after a visit elsewhere: re-read quietly, keep the rows.
        _ = LoadAsync(force: false);
    }

    public Task RefreshAsync()
    {
        ConfigHubService.InvalidateAll();
        return LoadAsync(force: true);
    }

    // ── loading ──────────────────────────────────────────────────────────────

    private async Task LoadAsync(bool force, string? note = null)
    {
        if (_loading) return;
        _loading = true;
        _workCts?.Cancel();
        _workCts = new CancellationTokenSource();
        var ct = _workCts.Token;

        try
        {
            // Shows the remembered scan first (first load only), then re-reads every instance. Without
            // force (a reopen) this is quiet: nothing moves unless the walk runs long or finds a change.
            _state.Begin(_loadingLine, quiet: !force, rowsOnScreen: _rows.Count > 0);

            // ListPacksAsync falls back to its cache or the folders on this PC when the server is
            // unreachable, so this works offline.
            var listed = (await (force ? App.State.Api.ListPacksAsync(ct) : App.State.Api.ListPacksQuickAsync(ct)))
                .Where(p => !App.State.Settings.IsPackHidden(p.Id) || p.Id == _scope?.Id)
                .ToList();
            // The instance a tab was opened for is listed even when the list does not have it yet.
            if (_scope is { } pinned && listed.All(p => p.Id != pinned.Id)) listed.Add(pinned);
            _packs = listed.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            RebuildPackFilter();

            var packs = _packs;
            var settings = App.State.Settings;
            var folders = App.State.Packs;
            // A tab shows one instance's edits, so only that one is hashed.
            var tracked = _scope is { } only ? packs.Where(p => p.Id == only.Id).ToList() : packs;

            // First load only; later loads already have rows on screen.
            if (!force && !_scanned)
            {
                await ConfigHubService.WarmAsync();
                ct.ThrowIfCancellationRequested();
                if (ConfigHubService.Cached(packs, folders) is { } remembered)
                {
                    // Stored answers only: nothing is hashed or written before the first frame.
                    var rememberedEdits = await Task.Run(() => ConfigEditTracker.Evaluate(
                        tracked, remembered.Files, folders, rehash: false, null, ct), ct);
                    Apply(remembered, rememberedEdits);
                    _note = remembered.ScannedUtc is { } when && PackListCache.Describe(when) is { } age
                        ? $"Scanned {age}. Re-reading every instance now."
                        : null;
                    Refresh();
                    _state.Begin(_loadingLine, quiet: true, rowsOnScreen: true);
                }
            }

            var progress = new Progress<string>(name => _state.Progress($"Scanning {name}..."));
            var editProgress = new Progress<string>(name => _state.Progress($"Checking {name} for edited files..."));
            var (result, edits) = await Task.Run(() =>
            {
                var scan = ConfigHubService.Rescan(packs, folders, settings, force, progress, ct);
                return (scan, ConfigEditTracker.Evaluate(tracked, scan.Files, folders, rehash: true, editProgress, ct));
            }, ct);

            Apply(result, edits);
            var stale = App.State.Api.PackListStale is { Length: > 0 } why
                ? $"Showing your last known instances - the server is not answering ({why}). " +
                  "The files on this PC are still readable and editable."
                : null;
            _note = JoinNotes(note, stale);
            Refresh();
        }
        catch (OperationCanceledException) { _state.Cancelled("Scan cancelled."); }
        catch (OfflineException ex)
        {
            _state.Offline("Showing your last known instances",
                $"The server is not answering ({ex.Reason ?? "the server is not answering"}). " +
                "The files on this PC are still readable and editable.");
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ConfigsPage), ex);
            _state.Error("Could not read the config folders",
                "The config, kubejs and defaultconfigs folders could not be read. Try again, or see the launcher log.");
        }
        finally { _loading = false; }
    }

    private void Apply(ConfigHubService.ScanResult result, ConfigEditTracker.Snapshot edits)
    {
        _scan = result.Files;
        _edits = edits;
        _groupStates = result.Groups;
        _kubeErrors = result.KubeErrors;
        _contentHits = null;
        _scanned = true;
    }

    private static string? JoinNotes(params string?[] notes)
    {
        var joined = string.Join("  ·  ", notes.Where(n => !string.IsNullOrEmpty(n)));
        return joined.Length == 0 ? null : joined;
    }

    /// <summary>Fills the instance box. The selection it raises is not the user picking one.</summary>
    private void RebuildPackFilter()
    {
        var items = new List<ConfigPackItem> { new(null, "All instances") };
        items.AddRange(_packs.Select(p => new ConfigPackItem(p.Id, p.Name)));
        var previous = SelectedPackId ?? _restoredPackId;
        _restoredPackId = null;
        _filling = true;
        try
        {
            PackFilterBox.ItemsSource = items;
            PackFilterBox.SelectedItem = items.FirstOrDefault(i => i.Id == previous) ?? items[0];
        }
        finally { _filling = false; }
    }

    /// <summary>The instance whose files are listed, or null for all of them.</summary>
    private Guid? SelectedPackId => _scope?.Id ?? (PackFilterBox.SelectedItem as ConfigPackItem)?.Id;

    /// <summary>The instance a new file is created in, or whose folder the toolbar opens: the filtered one,
    /// or the first instance when the filter is on "All".</summary>
    private Guid? TargetPackId => SelectedPackId ?? _packs.FirstOrDefault()?.Id;

    private string PackName(Guid id) => _packs.FirstOrDefault(p => p.Id == id)?.Name ?? "an instance";

    // ── building the list ────────────────────────────────────────────────────

    /// <summary>Rebuilds the rows from the scan in memory. No disk access, so it is safe to call on every
    /// filter, sort and search change. Does nothing until a scan has completed.</summary>
    private void Refresh()
    {
        if (!_scanned) return;

        var previous = SelectedRow is { } sel ? (sel.PackId, sel.RelativePath) : ((Guid, string)?)null;

        var scope = SelectedPackId is { } packId
            ? _scan.Where(e => e.PackId == packId).ToList()
            : _scan;

        // Group across the whole scan even with one instance selected, so "in 5 instances, 2 differ"
        // still shows.
        var byPath = _scan.GroupBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
                          .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var query = SearchBox.Text?.Trim() ?? "";
        var pins = App.State.Settings.ConfigHubPins;

        // With "All instances", one row per relative path: the first instance alphabetically is the row's
        // copy and the rest appear in the detail pane. A content search lists every hit, and so does the
        // Edited chip: an edit belongs to one instance's copy, which may not be the first.
        var candidates = scope;
        if (SelectedPackId is null && _contentHits is null && !_editedOnly)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            candidates = scope.Where(e => seen.Add(e.RelativePath)).ToList();
        }
        if (_editedOnly) candidates = candidates.Where(IsEdited).ToList();

        // Chip counts are taken after de-duplication and the Edited chip, and before the kind and search
        // filters, so they match the rows each chip would show.
        var counts = candidates.GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => g.Count());
        var editedCount = scope.Count(IsEdited);

        var rows = new List<ConfigFileRow>();
        foreach (var entry in candidates)
        {
            if (_kindFilter is { } kind && entry.Kind != kind) continue;
            if (query.Length > 0 && !MatchesQuery(entry, query)) continue;

            var copies = byPath.GetValueOrDefault(entry.RelativePath) ?? [entry];
            var state = copies.Count < 2
                ? GroupState.Unique
                : _groupStates.GetValueOrDefault(entry.RelativePath, GroupState.Unknown);
            if (_differsOnly && state != GroupState.Differs) continue;

            var hits = _contentHits?.GetValueOrDefault(entry.FullPath);
            if (_contentHits is not null && (hits is null || hits.Count == 0)) continue;

            rows.Add(new ConfigFileRow(entry, copies, state,
                pinned: pins.Contains(ConfigHubService.PinKey(entry.PackId, entry.RelativePath)),
                errorCount: ErrorsFor(entry).Count,
                hitCount: hits?.Count ?? 0,
                edit: _edits.For(entry)));
        }

        // A pin whose file is gone is shown greyed rather than dropped; the instance may be mid-sync.
        if (!_differsOnly && !_editedOnly && _contentHits is null) rows.AddRange(MissingPinRows(rows, query));

        Sort(rows);
        FileList.SelectedItems?.Clear();
        _rows.Clear();
        foreach (var row in rows) _rows.Add(row);

        RebuildKindChips(counts, candidates.Count);
        RebuildEditedChip(editedCount);
        if (_rows.Count == 0) ChooseEmptyCopy(query);
        _state.Content(_rows.Count, _emptyTitle, _emptyBody, _emptyGlyph,
            countText: ScopeLabel(candidates.Count),
            note: _editedOnly ? JoinNotes(_note, TrackingNote()) : _note);

        if (previous is { } key)
        {
            var restored = _rows.FirstOrDefault(r => r.PackId == key.Item1 && r.RelativePath == key.Item2);
            if (restored is not null) FileList.SelectedItem = restored;
            else ShowDetail(null);
        }
        else ShowDetail(null);
    }

    private bool IsEdited(Entry entry) => _edits.For(entry)?.Edited == true;

    /// <summary>The honest limit of edit tracking, for the status line while the Edited chip is on:
    /// tracking starts the first time the launcher scans an instance, and nothing earlier can be known.</summary>
    private string? TrackingNote()
    {
        if (SelectedPackId is { } id)
            return _edits.TrackingSince.TryGetValue(id, out var since)
                ? $"Edits are tracked from {TimeFormat.DateTime(since)}. Anything changed before then " +
                  "isn't known - compare with defaultconfigs where there is a copy."
                : null;
        if (_edits.TrackingSince.Count == 0) return null;
        var latest = _edits.TrackingSince.Values.Max();
        return "Edits are tracked from the first time each instance was scanned " +
               $"(the latest on {TimeFormat.DateTime(latest)}). Anything changed before then isn't known.";
    }

    private static bool MatchesQuery(Entry entry, string query) =>
        entry.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.PackName.Contains(query, StringComparison.OrdinalIgnoreCase);

    private IEnumerable<ConfigFileRow> MissingPinRows(List<ConfigFileRow> present, string query)
    {
        var have = present.Select(r => ConfigHubService.PinKey(r.PackId, r.RelativePath))
                          .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var pin in App.State.Settings.ConfigHubPins)
        {
            if (have.Contains(pin)) continue;
            var slash = pin.IndexOf('/');
            if (slash <= 0 || !Guid.TryParseExact(pin[..slash], "N", out var packId)) continue;
            var rel = pin[(slash + 1)..];
            if (SelectedPackId is { } only && only != packId) continue;
            if (_kindFilter is not null) continue;
            if (query.Length > 0 && !rel.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            // The file is gone from the scan, so there is nothing to size or date.
            var ghost = new Entry(packId, PackName(packId), rel, "", 0, DateTime.MinValue, Kind.Config);
            yield return new ConfigFileRow(ghost, [], GroupState.Unique, pinned: true, errorCount: 0,
                hitCount: 0, missing: true);
        }
    }

    private void Sort(List<ConfigFileRow> rows)
    {
        // Pins always go to the top, whatever the sort.
        Comparison<ConfigFileRow> comparison = _sort switch
        {
            SortMode.Name => (a, b) => string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase),
            SortMode.Modified => (a, b) => b.Entry.ModifiedUtc.CompareTo(a.Entry.ModifiedUtc),
            SortMode.Size => (a, b) => b.Entry.Size.CompareTo(a.Entry.Size),
            SortMode.Diff => (a, b) => DiffRank(a).CompareTo(DiffRank(b)),
            _ => (a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase)
        };
        rows.Sort((a, b) =>
        {
            if (a.Pinned != b.Pinned) return a.Pinned ? -1 : 1;
            var primary = comparison(a, b);
            return primary != 0
                ? primary
                : string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static int DiffRank(ConfigFileRow row) => row.State switch
    {
        GroupState.Differs => 0,
        GroupState.Unknown => 1,
        GroupState.Identical => 2,
        _ => 3
    };

    // ── chips ────────────────────────────────────────────────────────────────

    /// <summary>The kind strip. Null counts mean not counted yet and show as a dash, not 0.</summary>
    private void RebuildKindChips(Dictionary<Kind, int>? counts, int? total)
    {
        int? For(Kind kind) => counts?.GetValueOrDefault(kind);
        var chips = new List<ConfigKindChip>
        {
            new(null, "All", total, _kindFilter is null, "Every config file, script and default config"),
            new(Kind.Config, "Config", For(Kind.Config), _kindFilter == Kind.Config,
                "game/config - the mod settings for this instance"),
            new(Kind.KubeJs, "KubeJS", For(Kind.KubeJs), _kindFilter == Kind.KubeJs,
                "game/kubejs - startup, server and client scripts, plus the data and assets they generate"),
            new(Kind.DefaultConfigs, "Defaults", For(Kind.DefaultConfigs), _kindFilter == Kind.DefaultConfigs,
                "game/defaultconfigs - what the pack copies into each NEW world, not what the game is using now"),
            new(Kind.ServerConfig, "World server", For(Kind.ServerConfig), _kindFilter == Kind.ServerConfig,
                "game/saves/<world>/serverconfig - one world's server settings"),
            new(Kind.KubeJsLog, "KubeJS logs", For(Kind.KubeJsLog), _kindFilter == Kind.KubeJsLog,
                "game/logs/kubejs - where a script error is reported")
        };
        _kindChips = chips;
        RepaintChips();
    }

    private List<ConfigKindChip> _kindChips = new();
    private ConfigKindChip _editedChip = new(null, "Edited", 0, false, "");

    /// <summary>The Edited chip: drawn with the kind chips' look but on its own, since it combines with
    /// any kind.</summary>
    private void RebuildEditedChip(int count)
    {
        var since = SelectedPackId is { } id && _edits.TrackingSince.TryGetValue(id, out var when)
            ? $" Tracked since {TimeFormat.DateTime(when)}; earlier edits aren't known."
            : "";
        _editedChip = new ConfigKindChip(null, "Edited", count, _editedOnly,
            "Only files changed since the launcher first saw them: in the game, in the editor or by hand. " +
            "A mod update that adds settings changes its config too." + since);
        RepaintChips();
    }

    private void RepaintChips()
    {
        ChipStrip.Children.Clear();
        foreach (var chip in _kindChips)
        {
            var captured = chip;
            ChipStrip.Children.Add(MakeChip(chip, "", () =>
            {
                _kindFilter = captured.Kind;
                Refresh();
                SaveFilter();
            }));
        }
        ChipStrip.Children.Add(MakeChip(_editedChip, "", () =>
        {
            _editedOnly = !_editedOnly;
            Refresh();
            SaveFilter();
        }));
    }

    private static Button MakeChip(ConfigKindChip chip, string icon, Action click)
    {
        var inner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (icon.Length > 0)
            inner.Children.Add(new TextBlock { Text = icon, FontSize = 11, Classes = { "icon" },
                VerticalAlignment = VerticalAlignment.Center });
        inner.Children.Add(new TextBlock
        {
            Text = chip.Label, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = chip.IsSelected ? FontWeight.SemiBold : FontWeight.Normal
        });
        var n = new TextBlock { Text = chip.CountLabel, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        Res(n, TextBlock.ForegroundProperty, "TextTertiaryBrush");
        inner.Children.Add(n);
        var button = new Button { Content = inner, Padding = new(13, 5), Margin = new(0, 2, 6, 2) };
        Res(button, Button.BackgroundProperty, chip.IsSelected ? "AccentSoftBrush" : "Surface2Brush");
        Res(button, Button.BorderBrushProperty, chip.IsSelected ? "AccentBrush" : "BorderBrush");
        Res(button, TemplatedControl.ForegroundProperty, chip.IsSelected ? "TextPrimaryBrush" : "TextSecondaryBrush");
        ToolTip.SetTip(button, chip.Hint);
        button.Click += (_, _) => click();
        return button;
    }

    private static void MarkToggle(Button button, bool on)
    {
        Res(button, Button.BackgroundProperty, on ? "AccentSoftBrush" : "Surface2Brush");
        Res(button, Button.BorderBrushProperty, on ? "AccentBrush" : "BorderBrush");
        Res(button, TemplatedControl.ForegroundProperty, on ? "AccentTextBrush" : "TextSecondaryBrush");
    }

    /// <summary>The count slot text for the current filter. Only called with counts from a completed scan.</summary>
    private string ScopeLabel(int scopeCount)
    {
        if (_packs.Count == 0) return "";
        if (_scope is { } pinned)
        {
            // Only this instance's paths: a difference between two other instances is not news here.
            var mine = _scan.Where(e => e.PackId == pinned.Id).Select(e => e.RelativePath)
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var differs = mine.Count(rel => _groupStates.GetValueOrDefault(rel) == GroupState.Differs);
            return $"{scopeCount:N0} file(s) in this instance" +
                   (differs > 0 ? $" · {differs:N0} differ from another instance" : "");
        }
        var differing = _groupStates.Count(kv => kv.Value == GroupState.Differs);
        return (SelectedPackId is { } id
                   ? $"{scopeCount:N0} file(s) in {PackName(id)}"
                   : $"{scopeCount:N0} distinct path(s) across {_packs.Count} instances") +
               (differing > 0
                   ? $" · {differing:N0} path(s) differ between instances"
                   : _groupStates.Count > 0 ? " · every shared path matches" : "");
    }

    /// <summary>Picks the empty-state wording for this pass, so "nothing matched that filter" doesn't
    /// linger after the filter is cleared.</summary>
    private void ChooseEmptyCopy(string query)
    {
        _emptyGlyph = "";
        if (_packs.Count == 0)
        {
            _emptyTitle = "No instances yet";
            _emptyBody = "Create or download an instance and its config files and KubeJS scripts appear here.";
        }
        else if (_contentHits is not null)
        {
            _emptyTitle = "Nothing matched";
            _emptyBody = $"No config or script contains '{ContentQueryBox.Text?.Trim()}'. " +
                         "Very large files are skipped - the status line says how many.";
        }
        else if (_differsOnly)
        {
            _emptyTitle = "Everything matches";
            _emptyBody = "No file at the same path differs between your instances. " +
                         "Turn the differences filter off to see them all.";
        }
        else if (_editedOnly && _kindFilter is null && query.Length == 0)
        {
            _emptyTitle = "Nothing edited";
            _emptyBody = "Every file is still as the launcher first saw it. Edits made in the game, in the editor " +
                         "or by hand show up here after the next scan.";
        }
        else if (query.Length > 0 || _kindFilter is not null)
        {
            _emptyTitle = "Nothing matched";
            _emptyBody = "No file matched that filter. Clear the search or pick a different kind.";
        }
        else
        {
            _emptyTitle = "No config files here yet";
            _emptyBody = _scope is not null
                ? "This instance has no config, kubejs or defaultconfigs folder yet. That is normal until it has been launched once."
                : "None of your instances has a config, kubejs or defaultconfigs folder yet. " +
                         "That is normal until an instance has been launched or synced once.";
        }
    }

    private List<string> ErrorsFor(Entry entry)
    {
        if (entry.Kind != Kind.KubeJs) return [];
        if (!_kubeErrors.TryGetValue(entry.PackId, out var byScript)) return [];
        return byScript.GetValueOrDefault(entry.FileName) ?? [];
    }

    // ── the detail pane ──────────────────────────────────────────────────────

    private ConfigFileRow? SelectedRow => FileList.SelectedItems?.Count == 1
        ? FileList.SelectedItem as ConfigFileRow
        : null;

    private List<ConfigFileRow> SelectedRows() =>
        FileList.SelectedItems?.OfType<ConfigFileRow>().ToList() ?? [];

    private void ShowDetail(ConfigFileRow? row)
    {
        var token = ++_detailToken;
        _copies.Clear();
        _hits.Clear();

        if (row is null || row.Missing)
        {
            DetailPanel.IsVisible = false;
            DetailPlaceholder.IsVisible = true;
            return;
        }

        DetailPanel.IsVisible = true;
        DetailPlaceholder.IsVisible = false;

        DetailName.Text = row.FileName;
        DetailPath.Text = row.Entry.FullPath;
        DetailMeta.Text = $"{ConfigHubService.KindLabel(row.Entry.Kind)} · " +
                          $"{ConfigHubService.FormatSize(row.Entry.Size)} · " +
                          $"modified {ConfigHubService.FormatAge(row.Entry.ModifiedUtc)} · in {row.Entry.PackName}";
        DetailCompareButton.IsEnabled = row.Copies.Count > 1;

        var errors = ErrorsFor(row.Entry);
        ErrorPanel.IsVisible = errors.Count > 0;
        ErrorText.Text = string.Join("\n", errors);

        ShowEditDetail(row);

        CopiesHeader.Text = row.Copies.Count > 1
            ? $"ACROSS INSTANCES - {row.Copies.Count}"
            : "ACROSS INSTANCES - ONLY THIS ONE";

        if (_contentHits?.GetValueOrDefault(row.Entry.FullPath) is { Count: > 0 } hits)
        {
            HitsPanel.IsVisible = true;
            HitsHeader.Text = $"MATCHES - {hits.Count}";
            foreach (var hit in hits) _hits.Add(new ConfigHitRow(hit));
        }
        else
        {
            HitsPanel.IsVisible = false;
        }

        _ = LoadDetailAsync(row, token);
    }

    /// <summary>The detail pane's edit box: whether the file is edited, how it stands against its
    /// defaultconfigs copy, and the buttons that go with that. Says plainly what can't be known and why an
    /// action is missing, rather than leaving a button out without a word.</summary>
    private void ShowEditDetail(ConfigFileRow row)
    {
        var entry = row.Entry;
        if (!ConfigEditTracker.IsTracked(entry.Kind))
        {
            EditPanel.IsVisible = false;
            return;
        }
        EditPanel.IsVisible = true;

        var edit = row.Edit;
        EditHeader.Text = edit switch
        {
            null => "Not checked for edits yet",
            { Created: true } => "Edited - created in the launcher",
            { Edited: true } => "Edited since the launcher first saw it",
            _ => "Not edited"
        };
        EditText.Text = edit switch
        {
            null => "The next scan records this file as it is now and checks it from then on.",
            { Created: true } => "No mod wrote this file, so it counts as edited until you mark it otherwise.",
            _ => $"Compared with the copy first seen {TimeFormat.DateTime(edit!.FirstSeenUtc ?? DateTimeOffset.UtcNow)}. " +
                 "Edits made before then aren't known."
        };

        var loader = _packs.FirstOrDefault(p => p.Id == entry.PackId)?.Loader;
        var noLoader = loader is { } l ? ConfigHubService.NoDefaultConfigsReason(l) : null;
        var counterpart = DefaultsCounterpart(entry);
        string defaults;
        if (entry.Kind == Kind.DefaultConfigs)
        {
            defaults = counterpart is null
                ? "FML copies this into config when the file there is missing. This instance has no copy in use."
                : $"FML copies this into place when {counterpart.RelativePath} is missing.";
        }
        else if (noLoader is not null) defaults = noLoader;
        else if (ConfigHubService.DefaultConfigsPath(entry) is not { } target)
            defaults = entry.Kind is Kind.Config or Kind.ServerConfig
                ? $"FML never reads this from defaultconfigs: {ConfigHubService.WhyNotDefaultConfigs(entry)}."
                : "";
        else defaults = row.Edit?.DefaultState switch
        {
            ConfigEditTracker.DefaultCopyState.Same => $"{target} is identical.",
            ConfigEditTracker.DefaultCopyState.Differs => $"{target} holds a different version.",
            ConfigEditTracker.DefaultCopyState.Unknown => $"{target} exists but could not be read to compare.",
            _ => $"Not in defaultconfigs yet ({target})."
        };
        DefaultsText.Text = defaults;
        DefaultsText.IsVisible = defaults.Length > 0;

        EditCompareDefaultsButton.IsVisible = counterpart is not null;
        EditToDefaultsButton.IsVisible =
            noLoader is null && ConfigHubService.DefaultConfigsPath(entry) is not null
                             && row.Edit?.DefaultState != ConfigEditTracker.DefaultCopyState.Same;
        EditToDefaultsButton.Content =
            row.Edit?.DefaultState is ConfigEditTracker.DefaultCopyState.Differs or ConfigEditTracker.DefaultCopyState.Unknown
                ? "Update defaultconfigs"
                : "Copy to defaultconfigs";
        EditResetButton.IsVisible = row.IsEdited;
    }

    /// <summary>The other half of a config / defaultconfigs pair in the same instance: a config's default,
    /// or the config a default fills in. Null when there is none in the scan. A default can fill in both
    /// <c>config/</c> and a world's <c>serverconfig/</c>; the <c>config/</c> copy is preferred.</summary>
    private Entry? DefaultsCounterpart(Entry entry)
    {
        if (entry.Kind == Kind.DefaultConfigs)
        {
            return _scan.Where(e => e.PackId == entry.PackId && e.Kind is Kind.Config or Kind.ServerConfig
                                    && string.Equals(ConfigHubService.DefaultConfigsPath(e), entry.RelativePath,
                                                     StringComparison.OrdinalIgnoreCase))
                        .OrderBy(e => e.Kind == Kind.Config ? 0 : 1)
                        .ThenBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
        }
        if (ConfigHubService.DefaultConfigsPath(entry) is not { } target) return null;
        return _scan.FirstOrDefault(e => e.PackId == entry.PackId
                                         && string.Equals(e.RelativePath, target, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Fills in the per-instance comparison and the preview. Both read the disk, so both happen
    /// off the UI thread; <paramref name="token"/> drops the result if the user has since picked another row.</summary>
    private async Task LoadDetailAsync(ConfigFileRow row, int token)
    {
        var copies = row.Copies;
        var selfPath = row.Entry.FullPath;
        try
        {
            var (rows, preview, note) = await Task.Run(() =>
            {
                var selfHash = ConfigHubService.HashOrNull(selfPath);
                var list = copies
                    .OrderBy(c => c.PackName, StringComparer.OrdinalIgnoreCase)
                    .Select(c => new ConfigCopyRow(c,
                        isSelf: c.FullPath == selfPath,
                        same: c.FullPath == selfPath
                            ? true
                            : selfHash is not null && c.Size <= ConfigHubService.MaxInspectBytes
                                ? ConfigHubService.HashOrNull(c.FullPath) == selfHash
                                : null))
                    .ToList();

                return (list, ReadPreview(selfPath), PreviewNoteFor(selfPath));
            });

            if (token != _detailToken) return;
            foreach (var copy in rows) _copies.Add(copy);
            PreviewBox.Text = preview;
            PreviewNote.Text = note ?? "";
            PreviewNote.IsVisible = note is not null;
            PreviewBox.IsVisible = note is null;
        }
        catch (Exception ex)
        {
            if (token != _detailToken) return;
            PreviewBox.IsVisible = false;
            PreviewNote.IsVisible = true;
            PreviewNote.Text = "Could not read this file: " + ex.Message;
        }
    }

    /// <summary>How much of a file the preview shows. Bigger files belong in the editor.</summary>
    private const int PreviewCharCap = 200_000;

    private static string ReadPreview(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length > ConfigHubService.MaxInspectBytes) return "";
            var text = File.ReadAllText(path);
            return text.Length > PreviewCharCap
                ? text[..PreviewCharCap] + "\n\n... preview truncated - open it in the editor to see the rest."
                : text;
        }
        catch { return ""; }
    }

    private static string? PreviewNoteFor(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return "This file is no longer on disk.";
            if (info.Length > ConfigHubService.MaxInspectBytes)
                return $"{ConfigHubService.FormatSize(info.Length)} - too large to preview. " +
                       "This is almost always generated data rather than something to hand-edit.";
            if (info.Length == 0) return "This file is empty.";
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    // ── filters, sort, search ────────────────────────────────────────────────

    private void OnPackFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        Refresh();
        SaveFilter();
    }

    private void OnSortClick(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var (label, mode) in new[]
                 {
                     ("Name", SortMode.Name), ("Folder, then name", SortMode.Path),
                     ("Last modified", SortMode.Modified), ("Size", SortMode.Size),
                     ("Differences first", SortMode.Diff)
                 })
        {
            var chosen = mode;
            var item = new MenuItem
            {
                Header = label, ToggleType = MenuItemToggleType.Radio, GroupName = "configsort",
                IsChecked = _sort == mode
            };
            item.Click += (_, _) =>
            {
                _sort = chosen;
                Refresh();
                SaveFilter();
            };
            menu.Items.Add(item);
        }
        menu.ShowAt(SortButton);
    }

    private void OnDiffersOnlyClick(object? sender, RoutedEventArgs e)
    {
        _differsOnly = !_differsOnly;
        MarkToggle(DiffersToggle, _differsOnly);
        Refresh();
        SaveFilter();
    }

    // ── content search ───────────────────────────────────────────────────────

    private void OnToggleContentSearch(object? sender, RoutedEventArgs? e)
    {
        var opening = !ContentSearchBar.IsVisible;
        ContentSearchBar.IsVisible = opening;
        SearchInFilesLabel.Text = opening ? "Close file search" : "Search in files";
        if (opening) { ContentQueryBox.Focus(); return; }

        if (_contentHits is null) return;
        _contentHits = null;
        Refresh();
    }

    private async void OnRunContentSearch(object? sender, RoutedEventArgs? e)
    {
        var query = ContentQueryBox.Text?.Trim() ?? "";
        if (query.Length < 2)
        {
            Say("Type at least two characters to search inside files.");
            return;
        }

        _workCts?.Cancel();
        _workCts = new CancellationTokenSource();
        var ct = _workCts.Token;
        // A new search, not a refresh: the rows on screen don't answer it, so they aren't kept.
        _state.Begin($"Searching {_scan.Count:N0} file(s) for '{query}'...", quiet: false, rowsOnScreen: false);
        ContentSearchGoButton.IsVisible = false;
        ContentSearchCancelButton.IsVisible = true;

        try
        {
            var files = SelectedPackId is { } packId
                ? _scan.Where(f => f.PackId == packId).ToList()
                : _scan;
            var total = files.Count;
            var progress = new Progress<int>(done => _state.Progress($"{done:N0} of {total:N0} files read"));

            var result = await Task.Run(
                () => ConfigHubService.SearchContents(files, query, maxHits: 2000, progress, ct), ct);

            _contentHits = result.Hits
                .GroupBy(h => h.File.FullPath)
                .ToDictionary(g => g.Key, g => g.ToList());

            _note =
                $"{result.Hits.Count:N0} match(es) in {_contentHits.Count:N0} file(s) " +
                $"of {result.FilesRead:N0} read" +
                (result.Skipped > 0
                    ? $" · {result.Skipped:N0} skipped (too large, unreadable, or past the 2,000-match limit)"
                    : "");
            Refresh();
        }
        catch (OperationCanceledException) { _state.Cancelled("Search cancelled."); }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ConfigsPage), ex);
            _state.Error("Search failed", "Those files could not be searched.");
        }
        finally
        {
            ContentSearchGoButton.IsVisible = true;
            ContentSearchCancelButton.IsVisible = false;
        }
    }

    private void OnCancelContentSearch(object? sender, RoutedEventArgs e) => _workCts?.Cancel();

    private void OnBusyCancel(object? sender, RoutedEventArgs e) => _workCts?.Cancel();

    // ── list events ──────────────────────────────────────────────────────────

    private void OnFileSelected(object? sender, SelectionChangedEventArgs e) => ShowDetail(SelectedRow);

    private async void OnFileDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (SelectedRow is { Missing: false } row) await OpenInEditorAsync(row.Entry);
    }

    private async void OnFileListKeyDown(object? sender, KeyEventArgs e)
    {
        try
        {
            switch (e.Key)
            {
                case Key.Enter when SelectedRow is { Missing: false } row:
                    e.Handled = true;
                    await OpenInEditorAsync(row.Entry);
                    break;
                case Key.Delete when SelectedRows().Count > 0:
                    e.Handled = true;
                    await DeleteAsync(SelectedRows());
                    break;
            }
        }
        catch (Exception ex) { Failed("That did not work.", ex); }
    }

    /// <summary>Page shortcuts: Ctrl+F opens the name filter, Ctrl+Shift+F the content search.</summary>
    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (ctrl && shift && e.Key == Key.F)
        {
            if (!ContentSearchBar.IsVisible) OnToggleContentSearch(this, null);
            ContentQueryBox.Focus();
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.F)
        {
            SearchBox.Focus();
            e.Handled = true;
        }
    }

    // ── the right-click menu ─────────────────────────────────────────────────

    private void OnFileContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is not ConfigFileRow row) return;
        // A right-click inside the selection acts on the whole selection, outside it on that row alone.
        if (FileList.SelectedItems?.Contains(row) != true)
        {
            FileList.SelectedItems?.Clear();
            FileList.SelectedItems?.Add(row);
        }
        e.Handled = true;

        var missing = row.Missing;
        var menu = new ContextMenu();
        menu.Items.Add(Item("Edit", () => OnRowEdit(null, null), 0xE70F, enabled: !missing));
        menu.Items.Add(Item("Compare across instances...", () => OnRowCompare(null, null), 0xE8EC,
            enabled: row.CanCompare));
        menu.Items.Add(Item("Copy to other instances...", () => OnRowCopyTo(null, null), 0xE8C8, enabled: !missing));
        menu.Items.Add(Item("Copy the whole folder to other instances...", () => OnRowCopyFolder(null, null),
            enabled: !missing));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy to defaultconfigs...", () => OnRowCopyToDefaults(null, null), 0xE74E,
            enabled: !missing));
        menu.Items.Add(Item("Compare with defaultconfigs...", () => OnRowCompareDefaults(null, null),
            enabled: !missing));
        menu.Items.Add(Item("Mark as not edited", () => OnRowMarkNotEdited(null, null), enabled: !missing));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Pin / unpin", () => OnRowPin(null, null), 0xE718));
        menu.Items.Add(Item("Show in Folder", () => OnRowReveal(null, null), 0xE8DA, enabled: !missing));
        menu.Items.Add(Item("Copy full path", () => OnRowCopyPath(null, null), enabled: !missing));
        menu.Items.Add(Item("Restore a backup...", () => OnRowRestoreBackup(null, null), enabled: !missing));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Rename...", () => OnRowRename(null, null), 0xE8AC, enabled: !missing));
        menu.Items.Add(Item("Delete...", () => OnRowDelete(null, null), 0xE74D, danger: true));
        menu.Open(item);
    }

    // ── the standing filter ──────────────────────────────────────────────────

    /// <summary>Restores the filter the page was left on, stored as
    /// <c>kind|packId|sort|differsOnly|editedOnly</c>. Anything that doesn't parse falls back to the default.</summary>
    private void RestoreFilter()
    {
        var saved = App.State.Settings.ConfigHubLastFilter;
        if (string.IsNullOrWhiteSpace(saved)) return;
        var parts = saved.Split('|');
        if (parts.Length > 0 && Enum.TryParse<Kind>(parts[0], out var kind)) _kindFilter = kind;
        if (parts.Length > 1 && Guid.TryParseExact(parts[1], "N", out var packId)) _restoredPackId = packId;
        if (parts.Length > 2 && Enum.TryParse<SortMode>(parts[2], out var sort)) _sort = sort;
        if (parts.Length > 3) _differsOnly = parts[3] == "1";
        if (parts.Length > 4) _editedOnly = parts[4] == "1";
    }

    private void SaveFilter()
    {
        if (_scope is not null) return;
        try
        {
            App.State.Settings.ConfigHubLastFilter =
                $"{(_kindFilter is { } k ? k.ToString() : "")}|" +
                $"{(SelectedPackId is { } id ? id.ToString("N") : "")}|" +
                $"{_sort}|{(_differsOnly ? "1" : "0")}|{(_editedOnly ? "1" : "0")}";
            App.State.Settings.Save();
        }
        catch { /* a settings write that fails must not break the filter the user just clicked */ }
    }
}

/// <summary>
/// The page's loading, empty, error and offline panel, its status line, count and busy bar (the Windows
/// launcher's PageState, in short).
/// </summary>
internal sealed class ModStatePanelHost(ModStatePanel panel, TextBlock status, TextBlock count,
    ProgressBar busyBar, Button cancel)
{
    /// <summary>Work starts. With rows on screen (and nothing new asked) the rows stay and only the bar
    /// shows; otherwise the loading panel covers the list.</summary>
    public void Begin(string? line, bool quiet, bool rowsOnScreen)
    {
        var text = line ?? "Reading the config, kubejs and defaultconfigs folders in each instance.";
        busyBar.IsVisible = true;
        cancel.IsVisible = true;
        if (!rowsOnScreen) panel.Loading(text);
        SetStatus(quiet && rowsOnScreen ? "" : text, false);
    }

    public void Progress(string text) => SetStatus(text, false);

    /// <summary>The work finished and rows (or an empty panel) show.</summary>
    public void Content(int rows, string emptyTitle, string emptyBody, string emptyGlyph, string countText, string? note)
    {
        busyBar.IsVisible = false;
        cancel.IsVisible = false;
        if (rows == 0) panel.Empty(emptyTitle, emptyBody, emptyGlyph);
        else panel.Hide();
        count.Text = countText;
        SetStatus(note ?? "", false);
    }

    public void Cancelled(string text)
    {
        busyBar.IsVisible = false;
        cancel.IsVisible = false;
        SetStatus(text, false);
    }

    public void Error(string title, string body)
    {
        busyBar.IsVisible = false;
        cancel.IsVisible = false;
        panel.Error(title, body);
        SetStatus(body, true);
    }

    public void Offline(string title, string body)
    {
        busyBar.IsVisible = false;
        cancel.IsVisible = false;
        panel.Offline(title, body);
        SetStatus(title, false);
    }

    public void Note(string text, bool danger = false) => SetStatus(text, danger);

    private void SetStatus(string text, bool danger)
    {
        status.Text = text;
        if (danger) { if (!status.Classes.Contains("danger")) status.Classes.Add("danger"); }
        else status.Classes.Remove("danger");
    }
}
