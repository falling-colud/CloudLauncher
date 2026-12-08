using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The instance page's Resources tab: every resource pack the instance has, which are turned on, and in
/// what order they override each other (the Windows launcher's ResourcePackListView).
/// </summary>
/// <remarks>A pack in <c>resourcepacks/</c> also has to be listed in options.txt's ordered
/// <c>resourcePacks</c> stack to load; this view manages both. The stack is shown highest priority
/// first, like the game's screen. The file stores it reversed, and <see cref="ResourcePackService"/>
/// handles the flip.</remarks>
public partial class InstanceResourcesView : UserControl
{
    private readonly PackDetail _pack;
    private readonly List<InstanceResourcePackRow> _rows = new();
    private List<InstanceResourcePackRow> _shown = new();
    private int _scanGeneration;
    private string _searchText = "";
    private string? _activeFolder;
    private ResourcePackSortMode _sortMode;
    private bool _warnedAboutRunningGame;
    private bool _scanned;
    private readonly ContextMenu _fullMenu = new();

    /// <summary>For the XAML previewer only.</summary>
    public InstanceResourcesView()
    {
        InitializeComponent();
        _pack = null!;
    }

    public InstanceResourcesView(PackDetail pack)
    {
        InitializeComponent();
        _pack = pack;
        _sortMode = App.State.Settings.ResourcePackSortMode;

        SearchBox.TextChanged += (_, _) =>
        {
            _searchText = SearchBox.Text ?? "";
            ApplyView();
        };
        PackList.SelectionChanged += OnSelectionChanged;
        PackList.ContextMenu = _fullMenu;
        _fullMenu.Opening += OnFullMenuOpening;
        StatePanel.RetryRequested += () => _ = ScanAsync();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

        ListBorder.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        ListBorder.AddHandler(DragDrop.DragLeaveEvent, (_, _) => ListBorder.Classes.Set("dropTarget", false));
        ListBorder.AddHandler(DragDrop.DropEvent, OnDrop);

        AlwaysOnPanel.Configure(GlobalPackKind.Resource, "Move to resourcepacks (switched on there)", MoveOutOfAlwaysOnAsync);
        AlwaysOnPanel.Changed += () => _ = ScanAsync();

        AttachedToVisualTree += (_, _) => _ = ScanAsync(quiet: _scanned);
    }

    // ── scanning ─────────────────────────────────────────────────────────────

    private async Task ScanAsync(bool quiet = false)
    {
        var generation = ++_scanGeneration;
        if (!quiet)
        {
            StatusLabel.Text = "Scanning resource packs...";
            if (_rows.Count == 0) StatePanel.Loading("Scanning resource packs...");
        }
        BusyBar.IsVisible = true;
        var pack = _pack;
        try
        {
            // Directory walks, zip opens and an options.txt parse. An unpacked pack can be thousands of
            // files, so keep it off the UI thread.
            var scanned = await Task.Run(() =>
            {
                // Always include local/, even for unshared instances: library items applied to a
                // private instance land there, and would otherwise be invisible until the first launch.
                var found = App.State.ResourcePacks.ScanPack(pack.Id, pack.Name, includeLocal: true);
                var game = found.Where(r => !r.IsLocal).ToList();

                // After a launch the overlay has hard-linked local/ packs into game/, so one file shows
                // up twice. An instance's own same-named pack is a different file and keeps its row, so
                // the collision is visible.
                found = found.Where(r =>
                {
                    if (!r.IsLocal) return true;
                    var twin = game.FirstOrDefault(g =>
                        string.Equals(g.FileName, r.FileName, StringComparison.OrdinalIgnoreCase));
                    return twin is null || !PackFolderService.EntriesReferToSameContent(r.FilePath, twin.FilePath);
                }).ToList();

                var library = SafeLibraryItems();
                return found
                    .Select(info =>
                    {
                        var item = library.FirstOrDefault(i =>
                            string.Equals(i.FileName, info.FileName, StringComparison.OrdinalIgnoreCase));
                        var same = item is not null
                                   && PackFolderService.EntriesReferToSameContent(item.Path, info.FilePath);
                        return (info,
                                meta: ResourcePackService.ReadMeta(info.FilePath, info.IsFolder),
                                fromLibrary: same,
                                shadows: item is not null && !same);
                    })
                    .ToList();
            });
            if (generation != _scanGeneration) return;

            var previous = SelectedRows().Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
            _rows.Clear();
            foreach (var (info, meta, fromLibrary, shadows) in scanned)
                _rows.Add(new InstanceResourcePackRow(info, meta, fromLibrary, shadows));
            _scanned = true;
            ApplyView(previous);

            // Its own section: these packs are not in options.txt, so the list's switch and arrows
            // would mean nothing for them.
            await AlwaysOnPanel.LoadAsync(pack.Id, pack.Name, pack.MinecraftVersion);
            if (generation == _scanGeneration) AlwaysOnHost.IsVisible = AlwaysOnPanel.HasFolders;
        }
        catch (Exception ex)
        {
            if (generation != _scanGeneration) return;
            AppLog.LogError(nameof(InstanceResourcesView), ex);
            StatusLabel.Text = "Scan failed: " + ex.Message;
            if (_rows.Count == 0) StatePanel.Error("Could not scan the resource packs", "The full error is in the launcher log.");
        }
        finally
        {
            if (generation == _scanGeneration) BusyBar.IsVisible = false;
        }
    }

    /// <summary>The library's resource packs, or none when the folder can't be read, so a library
    /// problem never fails the instance scan.</summary>
    private static List<LibraryItem> SafeLibraryItems()
    {
        try { return App.State.Library.Scan(LibraryKind.ResourcePack); }
        catch (Exception ex) { AppLog.LogError(nameof(InstanceResourcesView), ex); return []; }
    }

    /// <summary>Re-reads only the enabled stack and repaints the rows from it. Used after a toggle or
    /// move instead of a full rescan, which keeps the selection and scroll position.</summary>
    private void RefreshStackState()
    {
        var active = App.State.ResourcePacks.ActiveFor(_pack.Id, _pack.Name);
        foreach (var row in _rows)
            row.ApplyStackIndex(active.FindIndex(n => string.Equals(n, row.FileName, StringComparison.OrdinalIgnoreCase)));
        ApplyView(SelectedRows().Select(r => r.Key).ToHashSet(StringComparer.Ordinal));
    }

    private bool RowFilter(InstanceResourcePackRow row)
    {
        if (!string.IsNullOrEmpty(_activeFolder)
            && App.State.Settings.ResourcePackFolders.TryGetValue(_activeFolder, out var members)
            && !members.Contains(row.Key))
            return false;

        if (string.IsNullOrWhiteSpace(_searchText)) return true;
        var needle = _searchText.Trim().ToLowerInvariant();

        // "on" and "off" filter by enabled state.
        if (needle == "on") return row.Enabled;
        if (needle == "off") return !row.Enabled;

        return row.DisplayName.ToLowerInvariant().Contains(needle)
            || row.FileName.ToLowerInvariant().Contains(needle)
            || row.Folder.ToLowerInvariant().Contains(needle)
            || (row.PackDescription?.ToLowerInvariant().Contains(needle) ?? false);
    }

    /// <summary>Filters, orders (the enabled stack first, then the chosen sort) and shows the rows.</summary>
    private void ApplyView(IReadOnlySet<string>? keepSelected = null)
    {
        keepSelected ??= SelectedRows().Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        _shown = _rows.Where(RowFilter).ToList();
        _shown.Sort(new StackOrderComparer(() => _sortMode));
        PackList.ItemsSource = _shown;
        if (keepSelected.Count > 0)
            foreach (var row in _shown.Where(r => keepSelected.Contains(r.Key)))
                PackList.SelectedItems?.Add(row);
        RebuildFolderChips();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var shown = _shown.Count;
        var on = _rows.Count(r => r.Enabled);

        if (!_scanned) { }
        else if (shown == 0)
        {
            if (_rows.Count > 0)
                StatePanel.Empty("Nothing matches", "Clear the search or pick a different folder chip.");
            else
                StatePanel.Empty("No resource packs yet", "Drop a .zip here, use Import, or browse the catalog to install one.", "");
        }
        else StatePanel.Hide();

        StatusLabel.Text = _rows.Count == 0
            ? (_scanned ? "No resource packs in this instance." : StatusLabel.Text)
            : $"{_rows.Count} pack{(_rows.Count == 1 ? "" : "s")} · {on} on"
              + (shown == _rows.Count ? "" : $" · {shown} shown");
    }

    private void Say(string text) => StatusLabel.Text = text;

    // ── folder chips ─────────────────────────────────────────────────────────

    private void RebuildFolderChips()
    {
        FolderStrip.Children.Clear();
        var keys = _rows.Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        var chips = new List<(string Id, string Label, string Count)>
        {
            ("", "All", _rows.Count > 0 ? $"({_rows.Count})" : "")
        };
        // Only folders holding something from this instance; the global folders span every instance.
        foreach (var (name, members) in App.State.Settings.ResourcePackFolders.OrderBy(k => k.Key))
        {
            var count = members.Count(keys.Contains);
            if (count == 0 && !string.Equals(name, _activeFolder, StringComparison.Ordinal)) continue;
            chips.Add((name, name, count > 0 ? $"({count})" : ""));
        }
        FolderHost.IsVisible = chips.Count > 1;
        foreach (var (id, label, count) in chips)
        {
            var active = string.IsNullOrEmpty(id) ? string.IsNullOrEmpty(_activeFolder)
                : string.Equals(id, _activeFolder, StringComparison.Ordinal);
            var glyph = new TextBlock { Text = string.IsNullOrEmpty(id) ? "" : "", FontSize = 12, IsVisible = id.Length > 0 };
            glyph.Classes.Add("icon");
            var text = new TextBlock { Text = label, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            var number = new TextBlock { Text = count };
            number.Classes.Add("caption");
            var chip = new Border
            {
                Child = new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    Spacing = 6,
                    Children = { glyph, text, number }
                }
            };
            chip.Classes.Add("fchip");
            chip.Classes.Set("active", active);
            var captured = id;
            chip.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                _activeFolder = string.IsNullOrEmpty(captured) ? null : captured;
                ApplyView();
            };
            FolderStrip.Children.Add(chip);
        }
    }

    // ── keyboard ─────────────────────────────────────────────────────────────

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        try
        {
            if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.F5)
            {
                e.Handled = true;
                await ScanAsync();
            }
            else if (e.Key == Key.Delete && PackList.IsKeyboardFocusWithin && SelectedRows().Count > 0)
            {
                e.Handled = true;
                await DeleteAsync(SelectedRows());
            }
            else if (e.Key == Key.F2 && SelectedRows() is [var one] && !SearchBox.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                await RenameDisplayNameAsync(one);
            }
        }
        catch (Exception ex) { Say(ex.Message); }
    }

    // ── sort ─────────────────────────────────────────────────────────────────

    private void OnSortButtonClick(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        foreach (var (mode, label) in new[]
                 {
                     (ResourcePackSortMode.Modified, "Last Modified"), (ResourcePackSortMode.Name, "Name"),
                     (ResourcePackSortMode.Size, "Size"), (ResourcePackSortMode.Pack, "Folder")
                 })
        {
            var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.Radio, GroupName = "sort", IsChecked = _sortMode == mode };
            var captured = mode;
            item.Click += (_, _) =>
            {
                // Shared with the global Resource packs screen: one preference for both lists.
                _sortMode = captured;
                App.State.Settings.ResourcePackSortMode = captured;
                App.State.Settings.Save();
                ApplyView();
            };
            menu.Items.Add(item);
        }
        menu.ShowAt(SortButton);
    }

    // ── selection ────────────────────────────────────────────────────────────

    private List<InstanceResourcePackRow> SelectedRows() =>
        PackList.SelectedItems?.OfType<InstanceResourcePackRow>().ToList() ?? [];

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var count = PackList.SelectedItems?.Count ?? 0;
        SelectionBar.IsVisible = count > 1;
        SelectionLabel.Text = $"{count} selected";
        BulkDeleteButton.Content = $"Delete {count} Files";
        BulkCopyButton.Content = $"Copy {count} To...";
    }

    private void OnSelectAll(object? sender, RoutedEventArgs e) => PackList.SelectAll();

    private void OnClearSelection(object? sender, RoutedEventArgs e) => PackList.UnselectAll();

    /// <summary>Makes one row the selection, unless it is already part of a multi-row one, so
    /// "Delete 5 files" means what it says.</summary>
    private void Select(InstanceResourcePackRow row)
    {
        if (PackList.SelectedItems?.Contains(row) == true) return;
        PackList.UnselectAll();
        PackList.SelectedItem = row;
    }

    // ── enable / order ───────────────────────────────────────────────────────

    /// <summary>Warns once when the instance is running: Minecraft rewrites options.txt from memory on
    /// exit, so a change made now would be lost.</summary>
    private async Task<bool> ConfirmStackWriteAsync()
    {
        if (_warnedAboutRunningGame || !App.State.Instances.IsBusy(_pack.Id)) return true;
        var go = await MainWindow.Current.ConfirmAsync("Minecraft is running",
            $"{_pack.Name} is open. Minecraft rewrites options.txt when it closes, so resource pack "
            + "changes made now will be lost. Change it anyway?",
            "Change Anyway", "Cancel", danger: true);
        if (go) _warnedAboutRunningGame = true;
        return go;
    }

    private async void OnEnabledToggle(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not ToggleSwitch { DataContext: InstanceResourcePackRow row } toggle) return;
            var want = toggle.IsChecked == true;
            // Equal means the binding is catching up, not a click.
            if (want == row.Enabled) return;
            // The switch is bound one way: it shows what the file says, never an unsaved wish.
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, row.Enabled);
            await SetEnabledAsync([row], want);
        }
        catch (Exception ex) { Say(ex.Message); }
    }

    private async void OnBulkEnable(object? sender, RoutedEventArgs e)
    {
        try { await SetEnabledAsync(SelectedRows(), true); }
        catch (Exception ex) { Say(ex.Message); }
    }

    private async void OnBulkDisable(object? sender, RoutedEventArgs e)
    {
        try { await SetEnabledAsync(SelectedRows(), false); }
        catch (Exception ex) { Say(ex.Message); }
    }

    private async Task SetEnabledAsync(IReadOnlyList<InstanceResourcePackRow> rows, bool enabled)
    {
        if (rows.Count == 0) return;
        if (!await ConfirmStackWriteAsync()) return;

        var stack = App.State.ResourcePacks.ActiveFor(_pack.Id, _pack.Name);
        var names = rows.Select(r => r.FileName).ToList();
        stack.RemoveAll(n => names.Any(x => string.Equals(x, n, StringComparison.OrdinalIgnoreCase)));

        // Newly enabled packs go on top in selection order. InsertRange rather than inserting each at
        // index 0, which would reverse them (and this list is highest priority first).
        if (enabled) stack.InsertRange(0, names);

        // The instance's version decides how entries are spelled when options.txt has none to copy
        // from yet: "file/Name.zip" from 1.13 on, the bare name before that.
        App.State.ResourcePacks.SetActive(_pack.Id, _pack.Name, stack, _pack.MinecraftVersion);
        RefreshStackState();
        Say(rows.Count == 1
            ? $"{rows[0].DisplayName} turned {(enabled ? "on" : "off")}."
            : $"{rows.Count} packs turned {(enabled ? "on" : "off")}.");
    }

    private async void OnMoveUp(object? sender, RoutedEventArgs e) => await MoveAsync(sender, -1);

    private async void OnMoveDown(object? sender, RoutedEventArgs e) => await MoveAsync(sender, +1);

    private async Task MoveAsync(object? sender, int delta)
    {
        try
        {
            if (sender is not Control { DataContext: InstanceResourcePackRow row } || !row.Enabled) return;
            if (!await ConfirmStackWriteAsync()) return;

            App.State.ResourcePacks.MoveInStack(_pack.Id, _pack.Name, row.FileName, delta);
            RefreshStackState();
            PackList.SelectedItem = row;
            Say($"{row.DisplayName} is now #{row.Priority} in the stack.");
        }
        catch (Exception ex) { Say(ex.Message); }
    }

    private async Task MoveToEndAsync(bool toTop)
    {
        try
        {
            var rows = SelectedRows().Where(r => r.Enabled).ToList();
            if (rows.Count == 0) return;
            if (!await ConfirmStackWriteAsync()) return;

            var stack = App.State.ResourcePacks.ActiveFor(_pack.Id, _pack.Name);
            var names = rows.Select(r => r.FileName).ToList();
            stack.RemoveAll(n => names.Any(x => string.Equals(x, n, StringComparison.OrdinalIgnoreCase)));
            if (toTop) stack.InsertRange(0, names);
            else stack.AddRange(names);

            App.State.ResourcePacks.SetActive(_pack.Id, _pack.Name, stack, _pack.MinecraftVersion);
            RefreshStackState();
            Say(toTop ? "Moved to the top of the stack." : "Moved to the bottom of the stack.");
        }
        catch (Exception ex) { Say(ex.Message); }
    }

    // ── import / drag and drop ───────────────────────────────────────────────

    private async void OnRefresh(object? sender, RoutedEventArgs e)
    {
        try { await ScanAsync(); }
        catch (Exception ex) { Say(ex.Message); }
    }

    /// <summary>The Linux launcher has no resource pack browser yet: the store's website opens for
    /// this instance's Minecraft version.</summary>
    private void OnBrowseResourcePacks(object? sender, RoutedEventArgs e)
    {
        if (!SafeLaunch.OpenUrl(InstanceTabsUi.StoreUrl("resourcepacks", _pack.MinecraftVersion)))
            Say("Your browser could not be opened.");
    }

    private async void OnImportZip(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await InstanceTabsUi.PickZipsAsync(this, "Select resource pack zips");
            if (files.Count > 0) await ImportAsync(files);
        }
        catch (Exception ex) { Say("Import failed: " + ex.Message); }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var ok = InstanceTabsUi.CarriesFiles(e);
        e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        ListBorder.Classes.Set("dropTarget", ok);
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        ListBorder.Classes.Set("dropTarget", false);
        e.Handled = true;
        try
        {
            var files = DroppedPacks(InstanceTabsUi.DroppedPaths(e));
            if (files.Count > 0) await ImportAsync(files);
        }
        catch (Exception ex) { Say("Import failed: " + ex.Message); }
    }

    /// <summary>The resource packs in a drag payload: zips, and folders that look like an unpacked
    /// pack. Anything else is ignored rather than copied into resourcepacks/.</summary>
    private static List<string> DroppedPacks(IEnumerable<string> paths) => paths
        .Where(p => (File.Exists(p) && p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    || (Directory.Exists(p) && File.Exists(Path.Combine(p, "pack.mcmeta"))))
        .ToList();

    private async Task ImportAsync(IReadOnlyList<string> sources)
    {
        if (sources.Count == 0) return;
        BusyBar.IsVisible = true;
        Say(sources.Count == 1 ? "Importing..." : $"Importing {sources.Count} packs...");
        var destDir = Path.Combine(App.State.Packs.GameDir(_pack.Id), "resourcepacks");
        try
        {
            var copied = await Task.Run(() =>
            {
                Directory.CreateDirectory(destDir);
                var names = new List<string>();
                foreach (var source in sources)
                {
                    if (Directory.Exists(source))
                    {
                        var dest = UniquePath(destDir, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar)), isFolder: true);
                        CopyDirectory(source, dest);
                        names.Add(Path.GetFileName(dest));
                    }
                    else
                    {
                        var dest = UniquePath(destDir, Path.GetFileName(source), isFolder: false);
                        File.Copy(source, dest);
                        names.Add(Path.GetFileName(dest));
                    }
                }
                return names;
            });

            await ScanAsync();
            Say(copied.Count == 1
                ? $"Imported {copied[0]}. Turn it on with the switch on the right."
                : $"Imported {copied.Count} packs.");
        }
        finally { BusyBar.IsVisible = false; }
    }

    private static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dest, Path.GetRelativePath(source, dir)));
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(dest, Path.GetRelativePath(source, file)), overwrite: true);
    }

    /// <summary>A destination path that does not collide, for a zip or an unpacked pack folder.</summary>
    private static string UniquePath(string folder, string fileName, bool isFolder)
    {
        var clean = ResourcePackService.SanitizeFileName(fileName, isFolder);
        var candidate = Path.Combine(folder, clean);
        var stem = isFolder ? clean : Path.GetFileNameWithoutExtension(clean);
        var suffix = isFolder ? "" : ".zip";

        var n = 2;
        while (File.Exists(candidate) || Directory.Exists(candidate))
            candidate = Path.Combine(folder, $"{stem}-{n++}{suffix}");
        return candidate;
    }

    // ── menus ────────────────────────────────────────────────────────────────

    /// <summary>Left-click on the "...": the short menu.</summary>
    private void OnRowOptions(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: InstanceResourcePackRow row } button) return;
        Select(row);

        var menu = new MenuFlyout();
        menu.Items.Add(InstanceTabsUi.MenuItem(row.Enabled ? "Turn Off" : "Turn On",
            () => _ = SetEnabledAsync([row], !row.Enabled), ""));
        if (row.Enabled)
            menu.Items.Add(InstanceTabsUi.MenuItem("Move to Top of Stack", () => _ = MoveToEndAsync(toTop: true), ""));
        menu.Items.Add(InstanceTabsUi.MenuItem("Show in Folder", () => Reveal(row), ""));
        menu.Items.Add(InstanceTabsUi.MenuItem("Delete File", () => _ = DeleteAsync([row]), ""));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabsUi.MenuItem("More Options...", () =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _fullMenu.Open(button)), ""));
        menu.ShowAt(button);
    }

    /// <summary>Right-click on the "...": the full menu the list already carries.</summary>
    private void OnRowOptionsContext(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: InstanceResourcePackRow row } button) return;
        e.Handled = true;
        Select(row);
        _fullMenu.Open(button);
    }

    /// <summary>Fills the full menu for what is selected. No selection, no menu.</summary>
    private void OnFullMenuOpening(object? sender, CancelEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0)
        {
            e.Cancel = true;
            return;
        }

        var single = rows.Count == 1;
        var allOn = rows.All(r => r.Enabled);
        var anyOn = rows.Any(r => r.Enabled);
        var items = _fullMenu.Items;
        items.Clear();

        items.Add(InstanceTabsUi.MenuItem(allOn
            ? single ? "Turn Off" : $"Turn Off {rows.Count} Packs"
            : single ? "Turn On" : $"Turn On {rows.Count} Packs",
            () => _ = SetEnabledAsync(rows, !allOn), ""));
        if (anyOn)
        {
            items.Add(InstanceTabsUi.MenuItem("Move to Top of Stack", () => _ = MoveToEndAsync(toTop: true), ""));
            items.Add(InstanceTabsUi.MenuItem("Move to Bottom of Stack", () => _ = MoveToEndAsync(toTop: false), ""));
        }
        items.Add(new Separator());
        if (single)
        {
            items.Add(InstanceTabsUi.MenuItem("Rename...", () => _ = RenameDisplayNameAsync(rows[0]), ""));
            items.Add(InstanceTabsUi.MenuItem("Rename File on Disk...", () => _ = RenameFileAsync(rows[0]), ""));
        }
        items.Add(BuildFolderMenu(rows));
        items.Add(new Separator());
        items.Add(InstanceTabsUi.MenuItem(single ? "Copy to Instance..." : $"Copy {rows.Count} to Instance...",
            () => _ = CopyToInstanceAsync(rows), ""));

        // Only when the instance has a mod such as Paxi; the label names it.
        if (GlobalPackService.DefaultTarget(AlwaysOnPanel.Folders) is { } alwaysOn)
            items.Add(InstanceTabsUi.MenuItem(single
                ? $"Make Always On ({alwaysOn.LoadedByLabel})"
                : $"Make {rows.Count} Always On ({alwaysOn.LoadedByLabel})",
                () => _ = MakeAlwaysOnAsync(rows, alwaysOn), ""));

        // Hosting uploads a single zip; an unpacked folder has nothing to upload.
        if (single && !rows[0].IsFolder && File.Exists(rows[0].FilePath))
            items.Add(InstanceTabsUi.MenuItem("Create Hosted Resource Pack From Zip", () => _ = CreateHostedAsync(rows[0]), ""));
        if (single)
            items.Add(InstanceTabsUi.MenuItem("Copy File Path", () => _ = InstanceTabsUi.CopyTextAsync(this, rows[0].FilePath), ""));
        items.Add(new Separator());
        items.Add(InstanceTabsUi.MenuItem("Show in Folder", () =>
        {
            foreach (var row in rows.Take(5)) Reveal(row);
        }, ""));
        items.Add(InstanceTabsUi.MenuItem(single ? "Delete File" : $"Delete {rows.Count} Files",
            () => _ = DeleteAsync(rows), "", danger: true));
    }

    private MenuItem BuildFolderMenu(IReadOnlyList<InstanceResourcePackRow> rows)
    {
        var root = new MenuItem { Header = "Add to Folder" };
        var icon = new TextBlock { Text = "", FontSize = 12 };
        icon.Classes.Add("icon");
        root.Icon = icon;

        foreach (var folder in App.State.Settings.ResourcePackFolders.Keys.OrderBy(s => s))
        {
            var members = App.State.Settings.ResourcePackFolders[folder];
            var allInside = rows.All(r => members.Contains(r.Key));
            var item = new MenuItem { Header = folder, ToggleType = MenuItemToggleType.CheckBox, IsChecked = allInside };
            var captured = folder;
            item.Click += (_, _) =>
            {
                // The click already flipped the tick.
                foreach (var row in rows)
                {
                    if (item.IsChecked) App.State.Settings.AddResourcePackToFolder(captured, row.Key);
                    else App.State.Settings.RemoveResourcePackFromFolder(captured, row.Key);
                }
                App.State.Settings.Save();
                ApplyView();
            };
            root.Items.Add(item);
        }

        if (root.Items.Count > 0) root.Items.Add(new Separator());
        var create = new MenuItem { Header = "Create Folder..." };
        create.Click += async (_, _) =>
        {
            var answer = await InstanceTabsUi.PromptAsync("New folder", "Name", "", "Create");
            var name = (answer ?? "").Trim();
            if (name.Length == 0) return;
            App.State.Settings.CreateResourcePackFolder(name);
            foreach (var row in rows) App.State.Settings.AddResourcePackToFolder(name, row.Key);
            App.State.Settings.Save();
            _activeFolder = name;
            ApplyView();
        };
        root.Items.Add(create);
        return root;
    }

    // ── row actions ──────────────────────────────────────────────────────────

    private async void OnBulkCopyTo(object? sender, RoutedEventArgs e)
    {
        try { await CopyToInstanceAsync(SelectedRows()); }
        catch (Exception ex) { Say(ex.Message); }
    }

    private async void OnBulkDelete(object? sender, RoutedEventArgs e)
    {
        try { await DeleteAsync(SelectedRows()); }
        catch (Exception ex) { Say(ex.Message); }
    }

    private async Task CopyToInstanceAsync(IReadOnlyList<InstanceResourcePackRow> rows)
    {
        if (rows.Count == 0) return;
        try
        {
            var packs = await App.State.Api.ListPacksAsync();
            var targets = packs.Where(p => p.Id != _pack.Id).ToList();
            if (targets.Count == 0)
            {
                Say("There is no other instance to copy into.");
                return;
            }

            var target = await InstanceTabsUi.PickInstanceAsync(targets, "Copy resource packs",
                rows.Count == 1 ? rows[0].DisplayName : $"{rows.Count} packs", "Copy");
            if (target is null) return;

            BusyBar.IsVisible = true;
            Say($"Copying to {target.Name}...");
            var sources = rows.Select(r => (r.FilePath, r.FileName, r.IsFolder)).ToList();
            var count = await Task.Run(() =>
            {
                App.State.Packs.EnsurePackFolder(target.Id, target.Name, target.IsShared);
                var dir = Path.Combine(App.State.Packs.GameDir(target.Id, target.Name), "resourcepacks");
                Directory.CreateDirectory(dir);

                var done = 0;
                foreach (var (path, name, isFolder) in sources)
                {
                    var dest = UniquePath(dir, name, isFolder);
                    if (isFolder) CopyDirectory(path, dest);
                    else File.Copy(path, dest);
                    done++;
                }
                return done;
            });
            Say($"Copied {count} pack{(count == 1 ? "" : "s")} to {target.Name}.");
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(InstanceResourcesView), ex);
            Say("Copy failed: " + ex.Message);
        }
        finally { BusyBar.IsVisible = false; }
    }

    private void Reveal(InstanceResourcePackRow row)
    {
        if (!SafeLaunch.RevealFile(row.FilePath)) Say("The folder could not be opened.");
    }

    private async Task DeleteAsync(IReadOnlyList<InstanceResourcePackRow> rows)
    {
        if (rows.Count == 0) return;

        var message = rows.Count == 1
            ? $"Delete {rows[0].FileName} from {_pack.Name}? This removes the file from disk."
            : $"Delete these {rows.Count} resource packs from {_pack.Name}?\n\n"
              + string.Join("\n", rows.Take(8).Select(r => "• " + r.FileName))
              + (rows.Count > 8 ? $"\n...and {rows.Count - 8} more" : "");

        if (!await MainWindow.Current.ConfirmAsync("Delete resource packs", message,
                rows.Count == 1 ? "Delete" : $"Delete {rows.Count} Files", "Cancel", danger: true))
            return;

        BusyBar.IsVisible = true;
        Say("Deleting...");
        var failures = new List<string>();
        try
        {
            var infos = rows.Select(r => r.Info).ToList();
            await Task.Run(() =>
            {
                foreach (var info in infos)
                {
                    try { App.State.ResourcePacks.DeleteFromDisk(info); }
                    catch (Exception ex) { lock (failures) failures.Add($"{info.FileName}: {ex.Message}"); }
                }
            });
            App.State.Settings.Save();

            await ScanAsync();
            Say(failures.Count == 0
                ? $"Deleted {rows.Count - failures.Count} pack{(rows.Count - failures.Count == 1 ? "" : "s")}."
                : $"Deleted {rows.Count - failures.Count}, failed {failures.Count}: {failures[0]}");
        }
        finally { BusyBar.IsVisible = false; }
    }

    // ── rename ───────────────────────────────────────────────────────────────

    /// <summary>Renames the label the launcher shows. The file keeps its name; "Rename File on Disk"
    /// does that.</summary>
    private async Task RenameDisplayNameAsync(InstanceResourcePackRow row)
    {
        var answer = await InstanceTabsUi.PromptAsync("Rename resource pack", "Display name", row.DisplayName, "Rename");
        if (answer is null) return;
        var name = answer.Trim();
        if (name.Length == 0) { Say("Name cannot be empty."); return; }

        App.State.ResourcePacks.Rename(row.Key, name);
        row.ApplyDisplayName(name);
        ApplyView();
        Say($"Renamed to {name}.");
    }

    private async Task RenameFileAsync(InstanceResourcePackRow row)
    {
        try
        {
            var answer = await InstanceTabsUi.PromptAsync("Rename file on disk", "File name", row.FileName, "Rename");
            if (answer is null) return;

            var wanted = ResourcePackService.SanitizeFileName(answer, row.IsFolder);
            if (string.Equals(wanted, row.FileName, StringComparison.Ordinal)) return;
            if (!PathSafety.IsSafeFileName(wanted))
            {
                Say($"Rename failed: '{wanted}' cannot be used as a file name.");
                return;
            }

            // Renaming rewrites the options.txt entry too, so a pack that was on stays on.
            if (row.Enabled && !await ConfirmStackWriteAsync()) return;

            App.State.ResourcePacks.RenameFileOnDisk(row.Info, wanted);
            await ScanAsync();
            Say($"Renamed to {wanted}.");
        }
        catch (Exception ex) { Say("Rename failed: " + ex.Message); }
    }

    // ── always on ────────────────────────────────────────────────────────────

    /// <summary>Moves the packs into the always-on folder of the instance's global-pack mod, which
    /// takes them out of <c>resourcepacks/</c> and options.txt so the game doesn't load them twice.</summary>
    private async Task MakeAlwaysOnAsync(IReadOnlyList<InstanceResourcePackRow> rows, GlobalPackFolder target)
    {
        if (rows.Count == 0) return;
        try
        {
            await Task.Run(() =>
            {
                foreach (var row in rows)
                    App.State.GlobalPacks.MoveFromResourcePacks(_pack.Id, _pack.Name, row.Info, target);
            });
            Say(rows.Count == 1
                ? $"{rows[0].DisplayName} is always on now, loaded by {target.LoadedByLabel}."
                : $"{rows.Count} packs are always on now, loaded by {target.LoadedByLabel}.");
        }
        catch (GlobalPackRefusedException refused) { Say(refused.Message); }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(InstanceResourcesView), ex);
            Say("That didn't work: " + ex.Message);
        }
        await ScanAsync();
    }

    /// <summary>The always-on panel's "move out": back into <c>resourcepacks/</c>, switched on at the
    /// top so it keeps loading.</summary>
    private async Task<string> MoveOutOfAlwaysOnAsync(GlobalPackEntry entry)
    {
        var name = await Task.Run(() =>
            App.State.GlobalPacks.MoveToResourcePacks(_pack.Id, _pack.Name, _pack.MinecraftVersion, entry));
        return $"{name} is in resourcepacks/ now, switched on at the top.";
    }

    // ── hosted copy ──────────────────────────────────────────────────────────

    private async Task CreateHostedAsync(InstanceResourcePackRow row)
    {
        if (!File.Exists(row.FilePath))
        {
            Say("Zip file no longer exists.");
            return;
        }

        var nameAnswer = await InstanceTabsUi.PromptAsync("Create hosted resource pack", "Name", row.DisplayName, "Next");
        if (nameAnswer is null) return;
        var name = nameAnswer.Trim();
        if (string.IsNullOrWhiteSpace(name)) { Say("Name cannot be empty."); return; }

        var versionAnswer = await InstanceTabsUi.PromptAsync("Upload first version", "Version string", "1.0.0", "Upload");
        if (versionAnswer is null) return;
        var version = versionAnswer.Trim();
        if (string.IsNullOrWhiteSpace(version)) { Say("Version string cannot be empty."); return; }

        Say($"Creating hosted resource pack for {row.FileName}...");
        BusyBar.IsVisible = true;
        try
        {
            var created = await App.State.Api.CreateResourcePackAsync(new CreateResourcePackRequest(
                name,
                $"Created from {row.FileName}",
                null,
                PackVisibility.Private,
                _pack.MinecraftVersion));

            await App.State.Api.UploadResourcePackVersionAsync(created.Id, row.FilePath,
                new CreateResourcePackVersionRequest(
                    version,
                    null,
                    "release",
                    row.FileName,
                    _pack.MinecraftVersion));

            App.State.ResourcePacks.LinkHostedResourcePack(row.Key, created.Id);
            await ScanAsync();
            Say($"Created hosted resource pack '{created.Name}'.");
        }
        catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound)
        {
            Say("Hosted resource pack support is not deployed on the server yet.");
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(InstanceResourcesView), ex);
            Say("Create failed: " + ex.Message);
        }
        finally { BusyBar.IsVisible = false; }
    }

    /// <summary>Orders the list: the enabled stack first, in priority order, then everything else by
    /// the user's chosen sort. The stack order is data, so it always shows as it is.</summary>
    private sealed class StackOrderComparer(Func<ResourcePackSortMode> mode) : IComparer<InstanceResourcePackRow>
    {
        public int Compare(InstanceResourcePackRow? a, InstanceResourcePackRow? b)
        {
            if (a is null || b is null) return 0;
            if (a.Enabled != b.Enabled) return a.Enabled ? -1 : 1;
            if (a.Enabled && b.Enabled) return a.StackIndex.CompareTo(b.StackIndex);

            return mode() switch
            {
                ResourcePackSortMode.Name => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase),
                ResourcePackSortMode.Size => b.SizeBytes.CompareTo(a.SizeBytes),
                ResourcePackSortMode.Pack => string.Compare(a.Folder, b.Folder, StringComparison.Ordinal) is var f and not 0
                    ? f
                    : string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase),
                _ => b.Modified.CompareTo(a.Modified)
            };
        }
    }
}

/// <summary>One installed resource pack, as the list shows it. Enabled state and stack position
/// change without a rescan (which would lose the selection and scroll position), so they are the
/// only mutable, notifying properties.</summary>
public sealed class InstanceResourcePackRow : INotifyPropertyChanged
{
    public InstanceResourcePackRow(ResourcePackInfo info, ResourcePackMeta meta,
                                   bool fromLibrary = false, bool shadowsLibrary = false)
    {
        Info = info;
        DisplayName = info.DisplayName;
        StackIndex = info.StackIndex;
        IconSource = meta.Icon;
        PackDescription = meta.Description;
        PackFormat = meta.PackFormat;
        IsFromLibrary = fromLibrary;
        ShadowsLibrary = shadowsLibrary;
    }

    /// <summary>This file is the one copy kept in the launcher's library, hard-linked in here.</summary>
    public bool IsFromLibrary { get; }

    /// <summary>A same-named library item exists but this is a different file. The launch overlay never
    /// overwrites, so this copy is the one the game loads and the library version is inert here.</summary>
    public bool ShadowsLibrary { get; }

    public ResourcePackInfo Info { get; private set; }
    public string Key => Info.Key;
    public string FilePath => Info.FilePath;
    public string FileName => Info.FileName;
    public bool IsFolder => Info.IsFolder;
    public long SizeBytes => Info.SizeBytes;
    public DateTimeOffset Modified => Info.LastModified;

    /// <summary>"game" or "local": which of the instance's two resourcepacks/ folders this is in.</summary>
    public string Folder => Info.IsLocal ? "local" : "game";

    public string DisplayName { get; private set; }
    public IImage? IconSource { get; }
    public string? PackDescription { get; }
    public int? PackFormat { get; }
    public bool HasDescription => !string.IsNullOrWhiteSpace(PackDescription);

    public int StackIndex { get; private set; }
    public bool Enabled => StackIndex >= 0;
    public int Priority => StackIndex >= 0 ? StackIndex + 1 : 0;

    /// <summary>Rank in the stack, or a dash when the pack is off.</summary>
    public string PriorityLabel => Enabled ? Priority.ToString() : "-";

    public string Initial => string.IsNullOrWhiteSpace(DisplayName) ? "?"
        : DisplayName.Trim()[..1].ToUpperInvariant();

    public string SizeLabel => SizeBytes switch
    {
        >= 1024L * 1024 => $"{SizeBytes / (1024.0 * 1024):F1} MB",
        >= 1024 => $"{SizeBytes / 1024.0:F0} KB",
        _ => $"{SizeBytes} B"
    };

    public string RowTooltip
    {
        get
        {
            var lines = new List<string>
            {
                DisplayName,
                Enabled ? $"On · priority {Priority} (higher rows override lower ones)" : "Off - not loaded by the game",
                $"{FileName} · {SizeLabel} · modified {Modified.LocalDateTime:g}"
            };
            if (IsFromLibrary) lines.Add("The shared copy - one file, used by every instance you put it in");
            if (ShadowsLibrary) lines.Add("This instance has its own copy of this file; the shared one is not in use here");
            if (PackFormat is int pf) lines.Add($"pack_format {pf}");
            if (HasDescription) lines.Add(PackDescription!);
            return string.Join("\n", lines);
        }
    }

    public void ApplyStackIndex(int stackIndex)
    {
        if (StackIndex == stackIndex) return;
        StackIndex = stackIndex;
        Raise(nameof(StackIndex));
        Raise(nameof(Enabled));
        Raise(nameof(Priority));
        Raise(nameof(PriorityLabel));
        Raise(nameof(RowTooltip));
    }

    public void ApplyDisplayName(string name)
    {
        DisplayName = name;
        Raise(nameof(DisplayName));
        Raise(nameof(Initial));
        Raise(nameof(RowTooltip));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
