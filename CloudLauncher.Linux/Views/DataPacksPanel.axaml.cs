using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>One of a world's data packs, as a row.</summary>
public sealed class DataPackRow(DataPackInfo info, IImage? icon, bool canToggle)
{
    public DataPackInfo Info { get; } = info;
    public string Name => Info.DisplayName;
    public IImage? Icon { get; } = icon;

    public string Initial => string.IsNullOrWhiteSpace(Info.DisplayName)
        ? "?"
        : char.ToUpperInvariant(Info.DisplayName[0]).ToString();

    /// <summary>A "New" pack shows as on: the game switches it on by itself at the next load.</summary>
    public bool IsOn => Info.State != DataPackState.Off;

    public bool CanToggle { get; } = canToggle;

    public string StateLabel => Info.State switch
    {
        DataPackState.On => $"#{Info.Priority}",
        DataPackState.New => "New",
        _ => "Off"
    };

    public bool HasWarning => !Info.HasPackMeta;

    public string WarningTip =>
        "There is no pack.mcmeta at the top of this pack, so the game will skip it without a word. "
        + "A zip that holds one folder with the pack inside it is the usual cause: unzip it and zip "
        + "what is inside the folder.";

    public string Meta => string.Join("  ·  ", new[]
    {
        Info.IsFolder ? "folder" : Info.FileName,
        SizeText(Info.SizeBytes),
        Info.PackFormat is int f ? $"pack_format {f}" : null,
        Info.Description is { Length: > 0 } d ? d.ReplaceLineEndings(" ") : null
    }.Where(s => !string.IsNullOrEmpty(s)));

    public string Tooltip => $"{Info.DisplayName}\n{Info.PackId}\n" + Info.State switch
    {
        DataPackState.On => $"On - #{Info.Priority} counting the game's own packs; #1 wins where two packs change the same thing.",
        DataPackState.New => "New - the game switches it on by itself the next time this world loads.",
        _ => "Off - the file is here but the game leaves it out."
    };

    public string ToggleTip => Info.State == DataPackState.Off
        ? "Switch it on. It goes to the top, as /datapack enable does"
        : "Switch it off. The file stays, the game leaves it out";

    private static string SizeText(long bytes) => bytes switch
    {
        <= 0 => "",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.#} MB"
    };
}

/// <summary>
/// One world's data packs (the Windows launcher's DataPacksPanel): the packs in its <c>datapacks/</c>
/// folder with the game's own on/off switch, adding (store, file, drag and drop) and removing, and
/// below them the packs a mod such as Paxi loads in every world, or a note on why there are none.
/// </summary>
/// <remarks>The writes all go through <see cref="DataPackService"/>, which refuses while the world is
/// open and backs up level.dat first; this control only reports what it said. The Linux launcher has
/// no data pack browser yet, so Browse opens the store's website.</remarks>
public partial class DataPacksPanel : UserControl
{
    private PackSummary? _pack;
    private WorldInfo? _world;
    private int _generation;

    public DataPacksPanel()
    {
        InitializeComponent();
        GlobalPanel.Configure(GlobalPackKind.Data, "Move Into This World Only", MoveIntoWorldAsync);
        GlobalPanel.Changed += ReloadQuietly;
        WorldCard.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        WorldCard.AddHandler(DragDrop.DragLeaveEvent, (_, _) => WorldCard.Classes.Set("dropTarget", false));
        WorldCard.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    /// <summary>Points the panel at one save and reads it. Never throws; a failure is said on the
    /// panel.</summary>
    public async Task LoadAsync(PackSummary pack, WorldInfo world)
    {
        _pack = pack;
        _world = world;
        try { await ReloadAsync(); }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(DataPacksPanel), ex);
            Say("This world's data packs could not be read: " + ex.Message, danger: true);
        }
    }

    /// <summary><see cref="ReloadAsync"/> for event handlers, which have nowhere to send a failure.</summary>
    private async void ReloadQuietly()
    {
        try { await ReloadAsync(); }
        catch (Exception ex) { AppLog.LogError(nameof(DataPacksPanel), ex); }
    }

    private bool VersionOk => DataPackService.VersionHasDataPacks(_pack?.MinecraftVersion);

    /// <summary>Re-reads the world's packs and the always-on folders.</summary>
    public async Task ReloadAsync()
    {
        if (_pack is not { } pack || _world is not { } world) return;
        var generation = ++_generation;

        if (!VersionOk)
        {
            HintText.Text = $"Data packs arrived in Minecraft 1.13, and {pack.Name} runs {pack.MinecraftVersion}.";
            PackList.ItemsSource = null;
            EmptyText.IsVisible = false;
            BrowseButton.IsEnabled = AddButton.IsEnabled = false;
            GlobalPanel.IsVisible = NoGlobalCard.IsVisible = false;
            return;
        }

        var (listing, icons) = await Task.Run(() =>
        {
            var found = App.State.DataPacks.List(world.FolderPath);
            var art = found.Packs.Select(p => ResourcePackService.ReadMeta(p.FilePath, p.IsFolder).Icon).ToList();
            return (found, art);
        });
        if (generation != _generation) return;

        PackList.ItemsSource = listing.Packs.Select((p, i) => new DataPackRow(p, icons[i], listing.Readable)).ToList();
        EmptyText.IsVisible = listing.Packs.Count == 0;
        HintText.Text = !listing.Readable
            ? "This world's level.dat could not be read, so the packs can't be switched on or off here."
            : "Loaded when the world opens. A change here takes effect the next time it loads."
              + (listing.BuiltInOn > 0
                  ? $" {listing.BuiltInOn} more come from the game and your mods, and aren't listed."
                  : "");

        await GlobalPanel.LoadAsync(pack.Id, pack.Name, pack.MinecraftVersion);
        if (generation != _generation) return;
        GlobalPanel.IsVisible = GlobalPanel.HasFolders;
        NoGlobalCard.IsVisible = !GlobalPanel.HasFolders;
    }

    private void Say(string text, bool danger = false)
    {
        StatusText.Text = text;
        StatusText.Classes.Set("danger", danger);
        StatusText.IsVisible = !string.IsNullOrEmpty(text);
    }

    /// <summary>Runs one write off the UI thread, reports it, and re-reads.</summary>
    private async Task RunAsync(Func<string> work)
    {
        try
        {
            var message = await Task.Run(work);
            await ReloadAsync();
            Say(message);
        }
        catch (DataPackWriteRefusedException refused) { Say(refused.Message, danger: true); }
        catch (GlobalPackRefusedException refused) { Say(refused.Message, danger: true); }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(DataPacksPanel), ex);
            Say("That didn't work: " + ex.Message, danger: true);
            await ReloadAsync();
        }
    }

    // ── switching ────────────────────────────────────────────────────────────

    private async void OnToggle(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { DataContext: DataPackRow row } toggle || _pack is not { } pack || _world is not { } world) return;
        var wanted = row.Info.State == DataPackState.Off;
        // Equal means the binding is catching up, not a click.
        if ((toggle.IsChecked == true) == row.IsOn) return;
        // The binding is one way; the reload paints the real state, including after a refusal.
        toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, row.IsOn);
        await RunAsync(() =>
        {
            App.State.DataPacks.SetEnabled(pack.Id, world.FolderPath, row.Info.FileName, wanted);
            return wanted
                ? $"{row.Name} is on, at the top. It loads the next time the world opens."
                : $"{row.Name} is off. The file stays, the game leaves it out from the next load.";
        });
    }

    // ── adding ───────────────────────────────────────────────────────────────

    private void OnBrowse(object? sender, RoutedEventArgs e)
    {
        if (_pack is not { } pack || _world is not { } world) return;
        var page = new DataPackBrowserPage([pack], pack.Id, world.FolderPath);
        page.Installed += id => { if (id == pack.Id) ReloadQuietly(); };
        MainWindow.Current.Navigate(page);
    }

    private async void OnAdd(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await InstanceTabsUi.PickZipsAsync(this, "Add data packs to this world");
            if (files.Count > 0) await AddAsync(files);
        }
        catch (Exception ex) { AppLog.LogError(nameof(DataPacksPanel), ex); }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var ok = VersionOk && InstanceTabsUi.CarriesFiles(e);
        e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        WorldCard.Classes.Set("dropTarget", ok);
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        WorldCard.Classes.Set("dropTarget", false);
        e.Handled = true;
        var paths = InstanceTabsUi.DroppedPaths(e);
        if (paths.Count > 0) await AddAsync(paths);
    }

    /// <summary>Copies zips and pack folders into the world, skipping anything else with a note.</summary>
    public async Task AddAsync(IReadOnlyList<string> paths)
    {
        if (_pack is not { } pack || _world is not { } world || !VersionOk) return;
        var usable = paths.Where(p => Directory.Exists(p) || p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
        var skipped = paths.Count - usable.Count;
        if (usable.Count == 0)
        {
            Say("Only .zip files and pack folders can be added as data packs.", danger: true);
            return;
        }
        await RunAsync(() =>
        {
            var added = usable.Select(p => Path.GetFileName(App.State.DataPacks.Add(pack.Id, world.FolderPath, p))).ToList();
            var missingMeta = added.Count(name =>
            {
                var path = Path.Combine(DataPackService.FolderFor(world.FolderPath), name);
                return !DataPackService.HasPackMetaFile(path, Directory.Exists(path));
            });
            return (added.Count == 1 ? $"Added {added[0]}" : $"Added {added.Count} data packs")
                   + ". It loads the next time the world opens."
                   + (skipped > 0 ? $" {skipped} other file(s) were not packs and were left out." : "")
                   + (missingMeta > 0 ? $" {missingMeta} of them has no pack.mcmeta at the top, so the game will skip it." : "");
        });
    }

    // ── moving and removing ──────────────────────────────────────────────────

    private void OnRowMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: DataPackRow row } anchor) return;
        var menu = new MenuFlyout();
        if (GlobalPackService.DefaultTarget(GlobalPanel.Folders) is { } target)
            menu.Items.Add(InstanceTabsUi.MenuItem($"Move to Every World ({target.LoadedByLabel})",
                () => _ = MoveToEveryWorldAsync(row, target)));
        menu.Items.Add(InstanceTabsUi.MenuItem("Show in Folder", () =>
        {
            if (!SafeLaunch.RevealFile(row.Info.FilePath)) Say("The folder could not be opened there.", danger: true);
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabsUi.MenuItem("Remove From This World...", () => _ = RemoveAsync(row), danger: true));
        menu.ShowAt(anchor);
    }

    private async Task RemoveAsync(DataPackRow row)
    {
        if (_pack is not { } pack || _world is not { } world) return;
        var ok = await MainWindow.Current.ConfirmAsync("Remove this data pack?",
            $"{row.Info.FileName} will be deleted from {world.DisplayName}'s datapacks folder. What it already "
            + "added to the world (blocks, advancements, scoreboards) stays in the save. This can't be undone.",
            "Remove", "Cancel", danger: true);
        if (!ok) return;
        await RunAsync(() =>
        {
            App.State.DataPacks.Remove(pack.Id, world.FolderPath, row.Info);
            return $"Removed {row.Info.FileName}.";
        });
    }

    /// <summary>Moves a world's pack into the always-on folder, so every world gets it. Moved rather
    /// than copied: with both, this world would load it twice, and a pack's functions would run twice.</summary>
    private async Task MoveToEveryWorldAsync(DataPackRow row, GlobalPackFolder target)
    {
        if (_pack is not { } pack || _world is not { } world) return;
        await RunAsync(() =>
        {
            App.State.DataPacks.EnsureWritable(pack.Id, world.FolderPath);
            App.State.GlobalPacks.Install(pack.Id, pack.Name, target, row.Info.FilePath);
            App.State.DataPacks.Remove(pack.Id, world.FolderPath, row.Info);
            return $"{row.Name} loads in every world of {pack.Name} now, through {target.LoadedByLabel}.";
        });
    }

    /// <summary>The always-on panel's "move out": into this world's own folder, and out of the
    /// always-on one.</summary>
    private async Task<string> MoveIntoWorldAsync(GlobalPackEntry entry)
    {
        if (_pack is not { } pack || _world is not { } world) return "";
        return await Task.Run(() =>
        {
            App.State.DataPacks.Add(pack.Id, world.FolderPath, entry.FilePath);
            App.State.GlobalPacks.Remove(pack.Id, pack.Name, entry);
            return $"{entry.DisplayName} is only in {world.DisplayName} now; other worlds stop loading it.";
        });
    }

    private void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        if (_world is not { } world) return;
        try
        {
            var dir = DataPackService.FolderFor(world.FolderPath);
            Directory.CreateDirectory(dir);
            if (!SafeLaunch.OpenFolder(dir)) Say("The folder could not be opened there.", danger: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say("That folder could not be made: " + ex.Message, danger: true);
        }
    }

    private async void OnRefresh(object? sender, RoutedEventArgs e)
    {
        try { await ReloadAsync(); Say(""); }
        catch (Exception ex) { Say("The list could not be read: " + ex.Message, danger: true); }
    }
}
