using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.ContentLibraryUi;

namespace CloudLauncher.Views;

/// <summary>
/// The Servers page: the multiplayer servers across every instance, their live status, and a console
/// for the ones the user administers (the Windows launcher's ServersView).
/// </summary>
/// <remarks>
/// <para>Minecraft keeps a server list per instance in <c>servers.dat</c>. This page reads all of them,
/// merges entries with the same address into one row, pings them, and lets servers be added, edited,
/// copied between instances, joined directly and driven over RCON.</para>
/// <para><c>servers.dat</c> is ignored by the pack rules, so nothing written here is synced to a shared
/// pack. Scans, pings and RCON run off the UI thread, and an unreachable server is a row state, never a
/// dialog. The lists are local files and pings go to the game servers, so nothing here is disabled when
/// CloudLauncher's own server is offline. The console is in ServersPage.Console.cs.</para>
/// </remarks>
public partial class ServersPage : UserControl, IShellPage, IRefreshable
{
    /// <summary>How many servers are pinged at once.</summary>
    private const int PingConcurrency = 8;

    /// <summary>The width every favicon is decoded at (the protocol's favicon size).</summary>
    private const int FaviconPixelSize = 64;

    /// <summary>The largest source image decoded, on either side.</summary>
    private const int MaxFaviconSourcePixels = 1024;

    private readonly ServerListService _servers = new(App.State.Packs);
    private readonly ObservableCollection<ServerRow> _rows = new();
    private readonly ModStatePanelHost _state;
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(200) };

    /// <summary>Held while the instance ComboBox is being filled, so the SelectionChanged it raises is
    /// not mistaken for the user picking an instance.</summary>
    private bool _filling;

    /// <summary>True once the server lists have actually been read.</summary>
    private bool _scanned;

    /// <summary>The standing note under the list: an unreadable instance, or why the instance list is
    /// stale. Re-stated on every rebuild so a filter change can't drop it.</summary>
    private string? _note;

    private List<PackSummary> _packs = new();
    private List<ServerEntry> _entries = new();

    /// <summary>Last ping per address, so re-filtering and re-sorting keep the statuses already gathered.</summary>
    private readonly Dictionary<string, ServerPingResult> _pings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Bitmap> _icons = new(StringComparer.Ordinal);

    private string _scanWarning = "";
    private CancellationTokenSource? _pingCts;
    private ServerSort _sort = ServerSort.List;
    private bool _showHidden;
    private bool _loading;
    private DateTimeOffset _lastPingSweep = DateTimeOffset.MinValue;

    /// <summary>How long a sweep's answers are treated as still true when the page is reopened.</summary>
    private static readonly TimeSpan PingFreshFor = TimeSpan.FromSeconds(45);

    private enum ServerSort { List, Name, Address, Status, Players }

    private sealed record PackFilterItem(Guid? Id, string Label)
    {
        public override string ToString() => Label;
    }

    public ServersPage()
    {
        InitializeComponent();
        _state = new ModStatePanelHost(StatePanel, StatusLabel, CountLabel, BusyBar, new Button());
        ServerList.ItemsSource = _rows;
        StatePanel.RetryRequested += () => _ = LoadAsync();

        // Filters rows already read out of servers.dat, so every keystroke is affordable.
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
        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);
        CommandBox.AddHandler(KeyDownEvent, OnCommandKeyDown, RoutingStrategies.Tunnel);

        // Both hold a socket, so both are torn down when the page goes away.
        DetachedFromVisualTree += (_, _) =>
        {
            _pingCts?.Cancel();
            CloseConsoleConnection();
        };
    }

    public ShellNav Nav => ShellNav.Servers;

    /// <summary>A reopen is a quiet refresh: nothing on screen moves unless the rescan finds a change.</summary>
    public void OnShown() => _ = LoadAsync(quiet: true);

    public Task RefreshAsync() => LoadAsync();

    // ── loading ──

    /// <summary>Reads the instance list, then every instance's <c>servers.dat</c>, and pings what it
    /// found. The scan runs even when the instance list can't be fetched, since the server lists are
    /// local files.</summary>
    /// <param name="quiet">True when nobody asked (the page opening or reopening): nothing shows unless
    /// it runs long, and the instance list another page just fetched is reused.</param>
    private async Task LoadAsync(bool quiet = false)
    {
        if (_loading) return;
        _loading = true;
        SetBusy(true);
        try
        {
            _state.Begin("Reading each instance's multiplayer list.", quiet, rowsOnScreen: _rows.Count > 0);

            Exception? listFailed = null;
            try
            {
                _packs = (await (quiet ? App.State.Api.ListPacksQuickAsync() : App.State.Api.ListPacksAsync()))
                    .Where(p => !App.State.Settings.IsPackHidden(p.Id))
                    .ToList();
            }
            catch (Exception ex) { listFailed = ex; }

            RebuildPackFilter();
            await ScanAsync(allowSkipPing: true, failure: listFailed);
        }
        finally
        {
            _loading = false;
            SetBusy(false);
        }
    }

    /// <summary>Disabled while a load runs, so two writers never race over the rows.</summary>
    private void SetBusy(bool busy)
    {
        foreach (var c in new Control[] { RefreshButton, SortButton, HiddenToggle, PackFilterBox, AddServerButton, HostServerButton, OpenFolderButton })
            c.IsEnabled = !busy;
    }

    /// <summary>Re-reads every instance's server list off the UI thread, then rebuilds and re-pings.
    /// Unreadable instances are skipped but counted in the note.</summary>
    /// <param name="note">What the triggering action did ("Added Foo to MyPack"). Goes into the standing
    /// note, since the ping sweep would overwrite the status line.</param>
    /// <param name="allowSkipPing">Lets the sweep be skipped while the answers on screen are fresh.</param>
    /// <param name="failure">Why the instance list could not be fetched, if it could not.</param>
    private async Task ScanAsync(string? note = null, bool allowSkipPing = false, Exception? failure = null)
    {
        var packs = _packs.ToList();
        var unreadable = new List<string>();
        try
        {
            _entries = await Task.Run(() =>
            {
                var found = _servers.ScanAll(packs, out var skipped);
                unreadable = skipped;
                return found;
            });
            _scanWarning = unreadable.Count == 0
                ? ""
                : $"Could not read the server list for {unreadable.Count} instance(s): " +
                  $"{string.Join(", ", unreadable)}. Their servers are not shown.";
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ServersPage), ex);
            _scanWarning = "The multiplayer lists could not be read. The launcher log has the detail.";
            _entries = new List<ServerEntry>();
        }
        _scanned = true;

        string? listNote = null;
        if (failure is OfflineException offline)
            listNote = $"Showing your last known instances - the server is not answering ({offline.Reason ?? "the server is not answering"}).";
        else if (failure is not null)
        {
            AppLog.LogError(nameof(ServersPage), failure);
            listNote = "Your instance list could not be refreshed - these servers come from the instances this page already knew about.";
        }
        else if (App.State.Api.PackListStale is { Length: > 0 } why)
            listNote = $"Showing your last known instances - the server is not answering ({why}). Pinging the servers themselves still works.";

        var parts = new[] { note, _scanWarning, listNote }.Where(p => !string.IsNullOrEmpty(p)).ToList();
        _note = parts.Count == 0 ? null : string.Join("  ·  ", parts);
        Refresh();
        SetBusy(false);

        if (failure is not null && _entries.Count == 0 && _packs.Count == 0)
        {
            if (failure is OfflineException off)
                _state.Offline("The server is not answering",
                    $"CloudLauncher could not reach the server ({off.Reason ?? "the server is not answering"}), so there is no instance list to read multiplayer lists from.");
            else
                _state.Error("Could not read the server lists",
                    "Your instance list could not be read, so there is no multiplayer list to open.");
            return;
        }

        // Skip the sweep when the answers on screen are seconds old (in practice, a page reopen).
        if (allowSkipPing && DateTimeOffset.UtcNow - _lastPingSweep < PingFreshFor && _rows.Count > 0)
        {
            Say($"{_rows.Count} server(s) · pinged {TimeFormat.Ago(_lastPingSweep)}");
            return;
        }

        await PingVisibleAsync();
    }

    /// <summary>Fills the instance ComboBox, keeping the choice.</summary>
    private void RebuildPackFilter()
    {
        var items = new List<PackFilterItem> { new(null, "All instances") };
        items.AddRange(_packs.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                             .Select(p => new PackFilterItem(p.Id, p.Name)));
        var previous = (PackFilterBox.SelectedItem as PackFilterItem)?.Id;
        _filling = true;
        try
        {
            PackFilterBox.ItemsSource = items;
            PackFilterBox.SelectedItem = items.FirstOrDefault(i => i.Id == previous) ?? items[0];
        }
        finally { _filling = false; }
    }

    private Guid? SelectedPackId => (PackFilterBox.SelectedItem as PackFilterItem)?.Id;

    /// <summary>Rebuilds the rows from the entries already read, applying the instance filter, the
    /// search box, the hidden toggle and the sort. Entries that share an address become one row.</summary>
    private void Refresh()
    {
        if (!_scanned) return;

        var keepSelected = (ServerList.SelectedItem as ServerRow)?.Key;
        var query = SearchBox.Text?.Trim() ?? "";
        var packFilter = SelectedPackId;

        var visible = _entries.Where(e => packFilter is null || e.SourcePackId == packFilter);
        var grouped = visible
            .GroupBy(e => e.Key, StringComparer.Ordinal)
            .Select(g => new ServerRow(g.Key, g.ToList()))
            .ToList();

        foreach (var row in grouped)
        {
            // Cached icons only; the ping sweep decodes favicons off the UI thread.
            if (_pings.TryGetValue(row.Key, out var cached)) row.Apply(cached, CachedIcon(row.Key));
            else row.ApplyIcon(CachedIcon(row.Key));
        }

        IEnumerable<ServerRow> filtered = grouped;
        if (!_showHidden) filtered = filtered.Where(r => !r.IsHidden);
        if (query.Length > 0) filtered = filtered.Where(r => r.Matches(query));

        var sorted = _sort switch
        {
            ServerSort.Name => filtered.OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase),
            ServerSort.Address => filtered.OrderBy(r => r.Address, StringComparer.OrdinalIgnoreCase),
            // Online first, then the ones still being asked, then never-asked, then offline.
            ServerSort.Status => filtered.OrderBy(r => r.State switch
                                         {
                                             ServerPingState.Online => 0,
                                             ServerPingState.Pinging => 1,
                                             ServerPingState.Unknown => 2,
                                             _ => 3
                                         })
                                         .ThenBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase),
            ServerSort.Players => filtered.OrderByDescending(r => r.PlayersOnline)
                                          .ThenBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase),
            // The game's own order, which is the order the player arranged in the multiplayer screen.
            _ => filtered.OrderBy(r => r.Primary.SourcePackName, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(r => r.Primary.Index)
        };

        _rows.Clear();
        foreach (var row in sorted) _rows.Add(row);

        if (keepSelected is not null)
            ServerList.SelectedItem = _rows.FirstOrDefault(r => r.Key == keepSelected);

        RestateCount(query);
    }

    /// <summary>Writes the count slot, the empty panel and the standing note without rebuilding the
    /// list, for a ping landing, which changes how many are online but not which rows exist.</summary>
    private void RestateCount(string? query = null)
    {
        query ??= SearchBox.Text?.Trim() ?? "";
        var (title, body, glyph) = EmptyCopy(query);
        _state.Content(_rows.Count, title, body, glyph, ScopeLabel(_rows.Count), _note);
    }

    private string ScopeLabel(int total)
    {
        if (total == 0) return "";
        var online = _rows.Count(r => r.State == ServerPingState.Online);
        var instances = SelectedPackId is null
            ? _entries.Select(e => e.SourcePackId).Distinct().Count()
            : 1;
        var consoles = _rows.Count(r => r.HasConsole);
        return $"{total} server(s) across {instances} instance(s) · {online} online" +
               (consoles > 0 ? $" · {consoles} with a console" : "");
    }

    /// <summary>The empty-state wording for this pass.</summary>
    private (string Title, string Body, string Glyph) EmptyCopy(string query)
    {
        const string glyph = "";
        if (_packs.Count == 0)
            return ("No instances yet",
                "Servers are read from each instance's multiplayer list, so there is nothing to show until you have an instance.",
                glyph);
        if (query.Length > 0)
            return ("Nothing matches that",
                "No server matches that search. The search looks at the name, the address, the MOTD and the instance it came from.",
                glyph);
        if (_entries.Count > 0 && !_showHidden)
            return ("Only hidden entries here",
                "Every server here is a hidden direct-connect entry - one Minecraft keeps but never draws. The filter button above shows them.",
                glyph);
        return ("No servers yet",
            "Servers come from each instance's own multiplayer list. Use 'Add Server' to put one in, or add it in-game and refresh.",
            glyph);
    }

    // ── pinging ──

    /// <summary>Pings every row on screen, concurrently but capped, and paints each result as it lands.
    /// A previous sweep is cancelled first so two sweeps never write over each other.</summary>
    private async Task PingVisibleAsync()
    {
        _pingCts?.Cancel();
        _pingCts = new CancellationTokenSource();
        var ct = _pingCts.Token;

        var rows = _rows.ToList();
        if (rows.Count == 0) return;
        foreach (var row in rows) row.SetPinging();
        Say($"Pinging {rows.Count} server(s)...");

        using var gate = new SemaphoreSlim(PingConcurrency);
        var tasks = rows.Select(async row =>
        {
            try
            {
                await gate.WaitAsync(ct);
                try
                {
                    var result = await MinecraftServerPing.PingAsync(row.Address, ct: ct);
                    var icon = await Task.Run(() => DecodeFavicon(result.FaviconBase64)
                                                    ?? DecodeFavicon(row.Primary.IconBase64), ct);
                    if (ct.IsCancellationRequested) return;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        _pings[row.Key] = result;
                        if (icon is not null) _icons[row.Key] = icon;
                        var shown = icon ?? CachedIcon(row.Key);
                        row.Apply(result, shown);
                        // Refresh() (typing in the search box, say) replaces the ServerRow objects,
                        // so also paint the live row with this address.
                        foreach (var live in _rows)
                            if (!ReferenceEquals(live, row) && live.Key == row.Key)
                                live.Apply(result, shown);
                    });
                }
                finally { gate.Release(); }
            }
            catch (OperationCanceledException) { /* the page moved on; the row keeps its last state */ }
            catch (Exception ex)
            {
                // An unexpected failure on one row becomes its offline reason, not a dialog.
                await Dispatcher.UIThread.InvokeAsync(() => row.Apply(ServerPingResult.Failed(ex.Message), null));
            }
        });

        await Task.WhenAll(tasks);
        if (ct.IsCancellationRequested) return;

        // Only stamped when the sweep completes. A cancelled one leaves rows unpinged.
        _lastPingSweep = DateTimeOffset.UtcNow;
        if (_sort == ServerSort.Status || _sort == ServerSort.Players) Refresh();
        else RestateCount();
    }

    private Bitmap? CachedIcon(string key) => _icons.TryGetValue(key, out var icon) ? icon : null;

    /// <summary>Turns a base64 PNG into a bitmap, or null for anything that is not one. Both sources (a
    /// server's favicon, servers.dat) are other people's data, so every failure is "no icon". The input
    /// is capped, the header is checked against <see cref="MaxFaviconSourcePixels"/> before decoding,
    /// and the decode is capped at <see cref="FaviconPixelSize"/> on the longer side.</summary>
    private static Bitmap? DecodeFavicon(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return null;
        if (base64.Length > MinecraftServerPing.MaxFaviconLength) return null;
        try
        {
            var bytes = Convert.FromBase64String(base64.Trim());
            // PNG signature, then IHDR's width and height at offsets 16 and 20.
            if (bytes.Length < 24 || bytes[0] != 0x89 || bytes[1] != 'P' || bytes[2] != 'N' || bytes[3] != 'G') return null;
            int Be(int at) => (bytes[at] << 24) | (bytes[at + 1] << 16) | (bytes[at + 2] << 8) | bytes[at + 3];
            var w = Be(16);
            var h = Be(20);
            if (w <= 0 || h <= 0 || w > MaxFaviconSourcePixels || h > MaxFaviconSourcePixels) return null;
            using var stream = new MemoryStream(bytes);
            return h > w
                ? Bitmap.DecodeToHeight(stream, FaviconPixelSize)
                : Bitmap.DecodeToWidth(stream, FaviconPixelSize);
        }
        catch (Exception) { return null; }
    }

    // ── toolbar ──

    private async void OnRefresh(object? sender, RoutedEventArgs? e)
    {
        // The ping sweep carries on after the load is done, so say what's happening.
        if (_loading) { Say("Still working on the last refresh - the servers are being pinged."); return; }
        await LoadAsync();
    }

    private async void OnPackFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        try
        {
            Refresh();
            await PingVisibleAsync();
        }
        catch (Exception ex) { Failed("That instance's servers could not be shown.", ex); }
    }

    /// <summary>Opens the folder the selected instance's <c>servers.dat</c> lives in. With the filter on
    /// "All instances" that is the first one, the same rule the Config page uses.</summary>
    private void OnOpenFolder(object? sender, RoutedEventArgs? e)
    {
        if ((SelectedPackId ?? _packs.FirstOrDefault()?.Id) is not { } packId)
        {
            Say("There is no instance to open.");
            return;
        }
        try
        {
            var dir = App.State.Packs.GameDir(packId);
            if (!Directory.Exists(dir))
            {
                var name = _packs.FirstOrDefault(p => p.Id == packId)?.Name ?? "That instance";
                Say($"{name} has no game folder yet - launch or sync it once.");
                return;
            }
            if (!SafeLaunch.OpenFolder(dir)) Say("That folder could not be opened.");
        }
        catch (Exception ex) { Failed("That folder could not be opened.", ex); }
    }

    private void OnSortClick(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var (label, mode) in new[]
                 {
                     ("Order in the game's list", ServerSort.List), ("Name", ServerSort.Name),
                     ("Address", ServerSort.Address), ("Status - online first", ServerSort.Status),
                     ("Players online", ServerSort.Players)
                 })
        {
            var chosen = mode;
            var item = new MenuItem
            {
                Header = label, ToggleType = MenuItemToggleType.Radio, GroupName = "serversort",
                IsChecked = _sort == mode
            };
            item.Click += (_, _) =>
            {
                _sort = chosen;
                Refresh();
            };
            menu.Items.Add(item);
        }
        menu.ShowAt(SortButton);
    }

    private void OnToggleHidden(object? sender, RoutedEventArgs e)
    {
        _showHidden = !_showHidden;
        MarkHiddenToggle();
        Refresh();
    }

    private void MarkHiddenToggle()
    {
        var on = _showHidden;
        Res(HiddenToggle, Button.BackgroundProperty, on ? "AccentSoftBrush" : "Surface2Brush");
        Res(HiddenToggle, Button.BorderBrushProperty, on ? "AccentBrush" : "BorderBrush");
        Res(HiddenToggle, TemplatedControl.ForegroundProperty, on ? "AccentTextBrush" : "TextSecondaryBrush");
        ToolTip.SetTip(HiddenToggle, on
            ? "Hide the direct-connect entries again"
            : "Show the hidden direct-connect entries Minecraft keeps but never draws");
    }

    /// <summary>Page-level shortcuts: Ctrl+F opens the search, Delete removes the selected rows (ignored
    /// while a text box has focus). F5 is the shell's.</summary>
    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        var typing = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            SearchBox.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && !typing && ServerList.SelectedItems?.Count > 0)
        {
            _ = RemoveSelectedAsync();
            e.Handled = true;
        }
    }

    // ── row actions ──

    private static ServerRow? RowOf(object? sender) => (sender as Control)?.DataContext as ServerRow;

    private async void OnServerDoubleTapped(object? sender, TappedEventArgs e)
    {
        try
        {
            // Only a double tap on a row, not on its buttons.
            if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
            if (ServerList.SelectedItem is ServerRow row) await JoinAsync(row, ServerList);
        }
        catch (Exception ex) { Failed("That server could not be joined.", ex); }
    }

    private async void OnAddServer(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_packs.Count == 0) { Say("Create an instance first - a server list lives inside one."); return; }
            var result = await ServerEditCard.AddAsync(MainWindow.Current, _packs, SelectedPackId ?? _packs[0].Id);
            if (result is null) return;

            await Task.Run(() => _servers.Add(result.PackId, result.Name, result.Address));
            var into = _packs.FirstOrDefault(p => p.Id == result.PackId)?.Name ?? "the instance";
            await ScanAsync($"Added {result.Name} to {into}.");
        }
        catch (Exception ex) { Failed("That server could not be added.", ex); }
    }

    /// <summary>Opens the hosting page for one instance: pick it (the selected one when the page is
    /// filtered to one), then Install, Start and the rest happen there.</summary>
    private async void OnHostServer(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_packs.Count == 0) { Say("Create an instance first - a server runs from one."); return; }
            var packId = SelectedPackId;
            if (packId is null)
            {
                packId = _packs.Count == 1
                    ? _packs[0].Id
                    : await ServerPickInstanceCard.ShowAsync(MainWindow.Current, _packs, "Host Server",
                        "Pick the instance to run as a dedicated server on this PC.", "Host");
                if (packId is null) return;
            }
            var pack = await App.State.Api.GetPackAsync(packId.Value);
            MainWindow.Current.Navigate(new ServerHostingPage(pack));
        }
        catch (OfflineException)
        {
            Say("That instance has never been downloaded on this PC and the server is not answering, so it cannot be hosted yet.");
        }
        catch (Exception ex) { Failed("That instance could not be opened for hosting.", ex); }
    }

    private async void OnJoin(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (RowOf(sender) is { } row) await JoinAsync(row, (Control)sender!);
        }
        catch (Exception ex) { Failed("That server could not be joined.", ex); }
    }

    /// <summary>Launches an instance straight into this server, asking which instance when the address
    /// is in more than one and the page is not already filtered to one.</summary>
    private async Task JoinAsync(ServerRow row, Control anchor)
    {
        var candidates = row.Sources.Select(s => s.SourcePackId).Distinct().ToList();
        if (SelectedPackId is { } filtered && candidates.Contains(filtered))
        {
            await JoinWithAsync(row, filtered);
            return;
        }
        if (candidates.Count == 1)
        {
            await JoinWithAsync(row, candidates[0]);
            return;
        }

        var menu = new ContextMenu();
        foreach (var packId in candidates)
        {
            var name = _packs.FirstOrDefault(p => p.Id == packId)?.Name ?? "instance";
            var id = packId;
            menu.Items.Add(Item($"Join with {name}", () => _ = JoinSafeAsync(row, id)));
        }
        menu.Open(anchor);
    }

    private async Task JoinSafeAsync(ServerRow row, Guid packId)
    {
        try { await JoinWithAsync(row, packId); }
        catch (Exception ex) { Failed("That server could not be joined.", ex); }
    }

    private async Task JoinWithAsync(ServerRow row, Guid packId)
    {
        // The address goes on the game's command line. If ParseAddress rejects it the game would just
        // stop at the title screen, so say why here.
        if (MinecraftServerPing.ParseAddress(row.Address).Host.Length == 0)
        {
            Say("That address cannot be joined directly. Edit the entry to a plain host name or IP.");
            return;
        }

        if (App.State.MinecraftAccounts.Current is null)
        {
            if (!await InstancePlay.OfferMinecraftAccountAsync((text, _) => Say(text))) return;
        }

        Say($"Launching into {row.DisplayName}...");
        try
        {
            // GetPackAsync falls back to cached details, so this works offline for an instance on this PC.
            var pack = await App.State.Api.GetPackAsync(packId);
            if (App.State.Instances.IsBusy(pack.Id))
            {
                Say("Minecraft is already running from this instance.");
                return;
            }
            if (pack.IsEmpty || string.IsNullOrEmpty(pack.MinecraftVersion))
            {
                Say("This instance is empty, so there is no Minecraft to start.");
                return;
            }
            if (!await InstancePlay.ConfirmManualDownloadsAsync(pack.Id, pack.Name))
            {
                Say("");
                return;
            }
            var (javaOk, javaMessage) = await LaunchService.CheckJavaAsync(
                pack.MinecraftVersion, App.State.Settings.GetJavaPathFor(pack.Id));
            if (!javaOk)
            {
                Say(javaMessage);
                await MainWindow.Current.AlertAsync("Java Check", javaMessage);
                return;
            }

            InstanceLog.Clear(pack.Id);
            App.State.Packs.EnsurePackFolder(pack.Id, pack.Name, pack.IsShared);
            var process = await App.State.Launcher.LaunchTrackedAsync(
                pack, InstanceLog.ProgressFor(pack.Id), joinServerAddress: row.Address);
            InstanceLog.Append(pack.Id, $"PID {process.Id} - running.");
            Say($"{pack.Name} is starting and will connect to {row.Address}.");
        }
        catch (OperationCanceledException) { Say("Launch cancelled."); }
        catch (OfflineException)
        {
            Say("That instance has never been downloaded on this PC and the server is not answering, so there "
              + "is nothing to launch yet. The instances you already have still start normally.");
        }
        catch (Exception ex) { Failed("That instance could not be launched.", ex); }
    }

    private async void OnEdit(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (RowOf(sender) is { } row) await EditAsync(row);
        }
        catch (Exception ex) { Failed("That entry could not be edited.", ex); }
    }

    /// <summary>Edits the entry in one instance. A row can cover several instances; only this
    /// instance's copy changes, and the status line says which.</summary>
    private async Task EditAsync(ServerRow row)
    {
        var entry = row.Primary;
        var result = await ServerEditCard.EditAsync(MainWindow.Current, _packs, entry);
        if (result is null) return;

        var changed = await Task.Run(() => _servers.Update(entry, result.Name, result.Address));
        await ScanAsync(changed
            ? $"Updated {result.Name} in {entry.SourcePackName}." +
              (row.Sources.Count > 1 ? $" The other {row.Sources.Count - 1} instance(s) still have the old entry." : "")
            : "That entry is no longer in the instance's list - refreshed.");
    }

    private async void OnRemove(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (RowOf(sender) is { } row) await RemoveAsync(new[] { row });
        }
        catch (Exception ex) { Failed("That server could not be removed.", ex); }
    }

    private async Task RemoveSelectedAsync()
    {
        try
        {
            var rows = ServerList.SelectedItems?.OfType<ServerRow>().ToList() ?? new();
            if (rows.Count > 0) await RemoveAsync(rows);
        }
        catch (Exception ex) { Failed("Those servers could not be removed.", ex); }
    }

    /// <summary>Removes the rows' entries from their instances' lists, after one confirmation covering
    /// all of them. A row covering several instances removes every copy; the confirmation names them.</summary>
    private async Task RemoveAsync(IReadOnlyList<ServerRow> rows)
    {
        var entries = rows.SelectMany(r => r.Sources).ToList();
        var instances = entries.Select(e => e.SourcePackName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var what = rows.Count == 1 ? $"'{rows[0].DisplayName}'" : $"{rows.Count} servers";
        var where = instances.Count == 1 ? instances[0] : $"{instances.Count} instances ({string.Join(", ", instances)})";

        if (!await MessageCard.ConfirmAsync(MainWindow.Current, "Remove Server",
                $"Remove {what} from {where}?\n\n" +
                "This only edits your own copy of the multiplayer list - servers.dat is never synced to a " +
                "shared pack. Nothing on the server itself changes.",
                "Remove", "Cancel", danger: true))
            return;

        var removed = await Task.Run(() => entries.Count(entry => _servers.Remove(entry)));
        await ScanAsync(removed == 0
            ? "Nothing was removed - those entries were already gone."
            : $"Removed {removed} entr{(removed == 1 ? "y" : "ies")}.");
    }

    private async void OnCopyTo(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (RowOf(sender) is { } row) await CopyToAsync(row);
        }
        catch (Exception ex) { Failed("That server could not be copied.", ex); }
    }

    /// <summary>Copies the entry (name, address and favicon) into another instance's list.</summary>
    private async Task CopyToAsync(ServerRow row)
    {
        var already = row.Sources.Select(s => s.SourcePackId).ToHashSet();
        var targets = _packs.Where(p => !already.Contains(p.Id)).ToList();
        if (targets.Count == 0)
        {
            Say("Every instance already has this server.");
            return;
        }

        if (await ServerPickInstanceCard.ShowAsync(MainWindow.Current, targets, "Copy Server To...",
                $"Pick the instance to add {row.DisplayName} to. Its name and icon come with it.", "Copy")
            is not { } targetId) return;

        var entry = row.Primary;
        var copied = await Task.Run(() => _servers.CopyTo(entry, targetId));
        var name = targets.First(p => p.Id == targetId).Name;
        await ScanAsync(copied
            ? $"Copied {row.DisplayName} into {name}."
            : $"{name} already lists that address.");
    }

    private async Task CopyAddressAsync(ServerRow row)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) { Say("The clipboard is not available."); return; }
        await clipboard.SetTextAsync(row.Address);
        Say($"Copied {row.Address}.");
    }

    private async Task PingNowAsync(ServerRow row)
    {
        try
        {
            row.SetPinging();
            var result = await MinecraftServerPing.PingAsync(row.Address);
            _pings[row.Key] = result;
            var icon = await Task.Run(() => DecodeFavicon(result.FaviconBase64) ?? DecodeFavicon(row.Primary.IconBase64));
            if (icon is not null) _icons[row.Key] = icon;
            row.Apply(result, icon ?? CachedIcon(row.Key));
            RestateCount();
            Say(result.Online
                ? $"{row.DisplayName}: {result.PlayersOnline}/{result.PlayersMax} online, {result.LatencyMs} ms."
                : $"{row.DisplayName}: {result.Error}.");
        }
        catch (Exception ex) { Failed("That server could not be pinged.", ex); }
    }

    /// <summary>Moves the entry within its instance's list, which is the order the multiplayer screen
    /// shows. Only meaningful while the page is sorted that way, so it says so when it is not.</summary>
    private async Task MoveAsync(ServerRow row, int delta)
    {
        try
        {
            var entry = row.Primary;
            var moved = await Task.Run(() => _servers.Move(entry, delta));
            if (!moved) { Say("That entry is already at the end of the list."); return; }
            await ScanAsync(_sort == ServerSort.List
                ? $"Moved {row.DisplayName} in {entry.SourcePackName}'s list."
                : $"Moved {row.DisplayName} in {entry.SourcePackName}'s list - sort by 'Order in the game's list' to see it.");
        }
        catch (Exception ex) { Failed("That entry could not be moved.", ex); }
    }

    // ── the right-click menu ──

    private void OnServerContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is not ServerRow row) return;
        e.Handled = true;

        async void Run(Func<Task> work)
        {
            try { await work(); }
            catch (Exception ex) { Failed("That did not work.", ex); }
        }

        var menu = new ContextMenu();
        menu.Items.Add(Item("Join", () => Run(() => JoinAsync(row, item)), 0xE768));
        menu.Items.Add(Item("Ping now", () => Run(() => PingNowAsync(row)), 0xE895));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Open console", () => Run(() => OpenConsoleAsync(row)), 0xE756));
        menu.Items.Add(Item(row.ConsoleSetupLabel, () => Run(async () => await ConfigureConsoleAsync(row)), 0xE713));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy address", () => Run(() => CopyAddressAsync(row)), 0xE8C8));
        menu.Items.Add(Item("Copy to instance...", () => Run(() => CopyToAsync(row)), 0xE8C8));
        menu.Items.Add(Item("Move up", () => Run(() => MoveAsync(row, -1)), 0xE74A));
        menu.Items.Add(Item("Move down", () => Run(() => MoveAsync(row, +1)), 0xE74B));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Edit...", () => Run(() => EditAsync(row)), 0xE70F));
        menu.Items.Add(Item("Remove...", () => Run(() => RemoveAsync(new[] { row })), 0xE74D, danger: true));
        menu.Open(item);
    }

    // ── saying things ──

    /// <summary>A one-line note about what just happened, under the list. The next rebuild replaces it
    /// with the standing note.</summary>
    private void Say(string? text) => _state.Note(text ?? "");

    /// <summary>A user action failed. They get one sentence they can act on; the exception goes to the
    /// launcher log.</summary>
    private void Failed(string plain, Exception ex)
    {
        AppLog.LogError(nameof(ServersPage), ex);
        Say(plain);
    }
}
