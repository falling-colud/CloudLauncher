using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.ContentLibraryUi;
using static CloudLauncher.Views.WorldUi;

namespace CloudLauncher.Views;

/// <summary>
/// Every world on this PC, across all instances, grouped into folders you make. One row per world: its
/// copies in several instances fold into one row, but the saves are never shared. The one switch on a
/// row means "copy me into every compatible instance". Port of the Windows launcher's WorldsView over
/// <see cref="ContentLibraryPage"/>; the scan, the row facts, the menus and the actions are the Windows
/// page's, the same service calls with the same checks.
/// </summary>
public sealed class WorldsPage : ContentLibraryPage
{
    private WorldModel _model = new();
    private CancellationTokenSource? _busyCts;
    private readonly HashSet<Guid> _running = new();

    public WorldsPage()
    {
        Build();
        WireOverrides();
        AttachedToVisualTree += (_, _) =>
        {
            App.State.Instances.StateChanged += OnInstanceStateChanged;
            AddHandler(DragDrop.DragOverEvent, OnWorldDragOver, RoutingStrategies.Tunnel);
            AddHandler(DragDrop.DropEvent, OnWorldDrop, RoutingStrategies.Tunnel);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            App.State.Instances.StateChanged -= OnInstanceStateChanged;
            RemoveHandler(DragDrop.DragOverEvent, OnWorldDragOver);
            RemoveHandler(DragDrop.DropEvent, OnWorldDrop);
            _busyCts?.Cancel();
        };
    }

    public override ShellNav Nav => ShellNav.Worlds;

    // ── what this kind says ──────────────────────────────────────────────────

    protected override string LogName => nameof(WorldsPage);
    protected override string Title => "Worlds";
    protected override string Subtitle =>
        "Every world on this PC, across all your instances. File them into folders, and click one to open its own page.";
    protected override string Noun => "world";
    protected override string CountNoun => "world(s)";
    protected override string FilterPlaceholder => "Filter Worlds";
    protected override string ImportTip =>
        "Bring a world in from a .zip or an unzipped save folder, into any instances you choose. You can also drop either onto this page.";
    protected override string RefreshTip =>
        "Re-read every instance's saves folder (F5). A remembered list can miss an edit that changed no file's size.";
    protected override string LoadingLine => "Opening each instance's saves folder.";
    protected override string EmptyTitle => "No worlds yet";
    protected override string EmptyBody =>
        "Import a world you already have, or find one in the store. It lands in the instances you pick, and each of those is that instance's own world from the moment it is played.";
    protected override string FilteredBody =>
        "Every world is still there. The search, folder or instance filter is hiding them.";
    protected override string ReadFailed => "The saves folders could not be read.";
    protected override string OfflineNote => "The server is not answering. The saves themselves are on this PC.";
    protected override string StaleLead => "Showing saves for your last known instances";
    protected override string FolderEmptyBody =>
        "Right-click a world on the All chip and pick 'Add to Folder' to file it here. Nothing moves on disk: a folder is a saved view, and an import while this chip is active is filed here automatically.";
    protected override LibraryKind Kind => LibraryKind.World;
    protected override ContentLibraryControl RowControl => ContentLibraryControl.Toggle;
    protected override string SortLabel => "Sort Worlds";
    protected override bool DefaultsFirst => false;
    protected override IReadOnlyList<(string Label, string Tag)> SortModes { get; } =
    [
        ("Last Played", "Modified"), ("Name", "Name"), ("Size", "Size"), ("Instance", "Pack")
    ];

    protected override string SortTag
    {
        get => App.State.Settings.WorldSortMode.ToString();
        set
        {
            if (Enum.TryParse<WorldSortMode>(value, out var parsed)) App.State.Settings.WorldSortMode = parsed;
        }
    }

    protected override (string Label, string Url)[] StoreSites =>
    [
        ("CurseForge", "https://www.curseforge.com/minecraft/worlds"),
        ("Planet Minecraft", "https://www.planetminecraft.com/projects/")
    ];

    /// <summary>Everything a drop may carry is judged by <see cref="WorldDropPaths"/> instead.</summary>
    protected override bool IsDroppable(string path) => false;

    protected override string FolderMenuLabel(string instanceName) => $"Saves in {instanceName}";

    protected override string OpenFolderTip(PackSummary? pack) =>
        pack is null ? "Open an instance's saves folder: pick which one" : $"Open {pack.Name}'s saves folder";

    protected override void OpenFolderOf(PackSummary pack)
    {
        // Create-then-open, so it never fails on an instance that has not been launched yet.
        var dir = App.State.Worlds.SavesDir(pack.Id, pack.Name);
        Directory.CreateDirectory(dir);
        if (!SafeLaunch.OpenFolder(dir)) Fail("That folder could not be opened.");
    }

    // ── folders: stored under each copy's save key, shown under the row's key ─

    private static readonly StringComparer MemberComparer = StringComparer.OrdinalIgnoreCase;

    /// <summary>Folder name to the row keys of the worlds filed in it. Membership is stored as a save key
    /// per copy in settings, and a world may be filed under only some of its copies, so any copy
    /// counts.</summary>
    protected override Dictionary<string, List<string>> FolderMap
    {
        get
        {
            var rowOf = new Dictionary<string, string>(MemberComparer);
            foreach (var (rowKey, group) in _model.Groups.ToArray())
                foreach (var saveKey in group.SaveKeys) rowOf[saveKey] = rowKey;

            var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (name, members) in App.State.Settings.WorldFolders)
            {
                var keys = new List<string>();
                foreach (var m in members)
                    if (rowOf.TryGetValue(m, out var rowKey) && !keys.Contains(rowKey, StringComparer.Ordinal))
                        keys.Add(rowKey);
                map[name] = keys;
            }
            return map;
        }
    }

    protected override void CreateFolderInSettings(string name) => App.State.Settings.CreateWorldFolder(name);

    protected override void AddToFolderInSettings(string folder, string key)
    {
        foreach (var saveKey in SaveKeysOf(key)) App.State.Settings.AddWorldToFolder(folder, saveKey);
    }

    protected override bool RenameFolderInSettings(string oldName, string newName) =>
        App.State.Settings.RenameWorldFolder(oldName, newName);

    protected override void DeleteFolderInSettings(string name) => App.State.Settings.DeleteWorldFolder(name);

    private IEnumerable<string> SaveKeysOf(string rowKey) =>
        _model.Groups.TryGetValue(rowKey, out var group) ? group.SaveKeys.ToList() : [rowKey];

    /// <summary>Files every copy of this world under a folder, or takes them all out, and saves.</summary>
    private void SetMemberRow(string folder, ContentLibraryRow row, bool wanted)
    {
        foreach (var key in SaveKeysOf(row.Key))
        {
            if (wanted)
            {
                if (!(App.State.Settings.WorldFolders.TryGetValue(folder, out var list)
                      && list.Any(k => MemberComparer.Equals(k, key))))
                    App.State.Settings.AddWorldToFolder(folder, key);
            }
            else if (App.State.Settings.WorldFolders.TryGetValue(folder, out var list))
                list.RemoveAll(k => MemberComparer.Equals(k, key));
        }
        App.State.Settings.Save();
    }

    private void FileRowIntoFolder(ContentLibraryRow row, string folder, bool wanted)
    {
        try
        {
            SetMemberRow(folder, row, wanted);
            ApplyFilter();
            Note(wanted
                ? $"{row.DisplayName} is filed under {folder}. Nothing moved on disk: a folder is a saved view."
                : $"{row.DisplayName} is no longer filed under {folder}.");
        }
        catch (Exception ex) { Fail("That folder could not be changed.", ex); }
    }

    private MenuItem BuildWorldFolderMenu(ContentLibraryRow row)
    {
        var parent = Parent("Add to Folder", 0xE8F1);
        var names = App.State.Settings.WorldFolders.Keys.OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToList();
        var group = _model.Groups.GetValueOrDefault(row.Key);
        foreach (var name in names)
        {
            var folder = name;
            var members = App.State.Settings.WorldFolders[folder];
            var inside = group is not null && group.SaveKeys.Any(k => members.Any(m => MemberComparer.Equals(m, k)));
            parent.Items.Add(Toggle(folder, inside, () =>
            {
                FileRowIntoFolder(row, folder, !inside);
                inside = !inside;
                return inside;
            }));
        }
        if (names.Count == 0) parent.Items.Add(Item("(no folders: create one first)", () => { }, enabled: false));
        parent.Items.Add(new Separator());
        parent.Items.Add(Item("Create New Folder...", () => _ = CreateFolderAsync(row)));
        return parent;
    }

    // ── the model ────────────────────────────────────────────────────────────

    /// <summary>What one pass of the scan found. Assigned once, at the end of the worker.</summary>
    private sealed class WorldModel
    {
        public List<WorldInfo> Saves { get; init; } = [];
        public int LibraryOnly { get; init; }
        public int Failed { get; init; }
        public Dictionary<string, ContentLibraryFacts> Facts { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, LibraryItem> Templates { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, WorldGroup> Groups { get; } = new(StringComparer.Ordinal);
        public Dictionary<Guid, InstanceContentOverrides> Overrides { get; init; } = new();
    }

    /// <summary>One world: the save of that name, plus every copy of it sitting in another instance.
    /// The library's copy is matched to saves by folder name only, so same-named saves in any instance
    /// share one switch and one row. <see cref="Primary"/> is the copy the row speaks for: the most
    /// recently played, or the scoped instance's.</summary>
    private sealed record WorldGroup(string Key, WorldInfo Primary, IReadOnlyList<WorldInfo> Copies)
    {
        public IEnumerable<string> SaveKeys => Copies.Select(c => c.Key);
        public WorldInfo? In(Guid packId) => Copies.FirstOrDefault(c => c.SourcePackId == packId);
        public IEnumerable<WorldInfo> Others => Copies.Where(c => c.Key != Primary.Key);
    }

    private static string WorldKeyOf(string folderName) => "world:" + folderName.ToLowerInvariant();

    protected override void ModelFailedCount(out int failed) => failed = _model.Failed;

    // ── the scan ─────────────────────────────────────────────────────────────

    protected override List<ContentLibraryRow> Scan(CancellationToken ct)
    {
        var packs = Packs.ToList();
        var saves = new List<WorldInfo>();
        var failed = 0;

        foreach (var pack in packs)
        {
            ct.ThrowIfCancellationRequested();
            try { saves.AddRange(App.State.Worlds.ScanPack(pack, ct)); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failed++;
                AppLog.LogError($"worlds.rescan:{pack.Name}", ex);
            }
        }

        var ordered = saves.OrderByDescending(w => w.LastModified).ToList();
        var model = new WorldModel
        {
            Saves = ordered,
            Failed = failed,
            LibraryOnly = CountLibraryOnly(ordered, packs),
            Templates = MapTemplates(ordered),
            Overrides = LoadOverrides(packs)
        };

        // A pass superseded during the last instance must not publish its model over the newer one.
        ct.ThrowIfCancellationRequested();
        var rows = BuildRows(model, packs);
        _model = model;
        Facts = model.Facts;
        ExtraNote = model.LibraryOnly > 0
            ? $"{model.LibraryOnly} world(s) have been brought in but are not in any instance, so they are not listed here. They are on disk at {App.State.Library.FolderFor(LibraryKind.World)}."
            : null;
        foreach (var pack in packs)
            if (App.State.Instances.IsBusy(pack.Id)) _running.Add(pack.Id);
        return rows;
    }

    /// <summary>Save key to the launcher's own copy of that save, for the saves it has one of. Matched by
    /// name: a world is copied into the library, not linked, so the files diverge once either side is
    /// played.</summary>
    private static Dictionary<string, LibraryItem> MapTemplates(List<WorldInfo> saves)
    {
        var map = new Dictionary<string, LibraryItem>(StringComparer.Ordinal);
        try
        {
            var library = App.State.Library.Scan(LibraryKind.World);
            if (library.Count == 0) return map;
            foreach (var save in saves)
            {
                var hit = library.FirstOrDefault(i =>
                    string.Equals(i.FileName, save.FolderName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileNameWithoutExtension(i.FileName), save.FolderName,
                                     StringComparison.OrdinalIgnoreCase));
                if (hit is not null) map[save.Key] = hit;
            }
        }
        catch (Exception ex) { AppLog.LogError(nameof(WorldsPage), ex); }
        return map;
    }

    private static Dictionary<Guid, InstanceContentOverrides> LoadOverrides(IReadOnlyList<PackSummary> packs)
    {
        var map = new Dictionary<Guid, InstanceContentOverrides>();
        foreach (var pack in packs)
        {
            try { map[pack.Id] = App.State.ContentDefaults.OverridesFor(pack.Id); }
            catch (Exception ex) { AppLog.LogError(nameof(WorldsPage), ex); }
        }
        return map;
    }

    /// <summary>Worlds the library holds that no instance has a copy of. A library world counts as placed
    /// if a save folder of its name exists somewhere, or if an instance records the launcher putting it
    /// there.</summary>
    private static int CountLibraryOnly(List<WorldInfo> saves, IReadOnlyList<PackSummary> packs)
    {
        try
        {
            var library = App.State.Library.Scan(LibraryKind.World);
            if (library.Count == 0) return 0;

            var overrides = new List<InstanceContentOverrides>();
            foreach (var pack in packs)
            {
                try { overrides.Add(App.State.ContentDefaults.OverridesFor(pack.Id)); }
                catch (Exception ex) { AppLog.LogError(nameof(WorldsPage), ex); }
            }

            return library.Count(item =>
            {
                var candidate = item.IsFolder
                    ? item.FileName
                    : WorldService.SafeFolderName(Path.GetFileNameWithoutExtension(item.FileName));
                return !overrides.Any(o => o.WorldFolderFor(item.Key) is not null)
                       && !saves.Any(w => string.Equals(w.FolderName, candidate, StringComparison.OrdinalIgnoreCase));
            });
        }
        catch (Exception ex) { AppLog.LogError(nameof(WorldsPage), ex); return 0; }
    }

    // ── building the rows ────────────────────────────────────────────────────

    /// <summary>One row per world (every copy of one save folded together), narrowed to the scoped
    /// instance when one is chosen. A scope narrows without regrouping.</summary>
    private List<ContentLibraryRow> BuildRows(WorldModel model, IReadOnlyList<PackSummary> packs)
    {
        var rows = new List<ContentLibraryRow>();
        var scope = ScopedPack();

        var order = new List<string>();
        var grouped = new Dictionary<string, List<WorldInfo>>(StringComparer.Ordinal);
        foreach (var save in model.Saves)
        {
            var key = WorldKeyOf(save.FolderName);
            if (grouped.TryGetValue(key, out var copies)) copies.Add(save);
            else { grouped[key] = [save]; order.Add(key); }
        }

        // The sort by instance reads a rank: names in order, so a higher number sorts first when the
        // page sorts "Present" descending.
        var instanceNames = model.Saves.Select(s => s.SourcePackName).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();

        model.Groups.Clear();
        foreach (var key in order)
        {
            var copies = grouped[key];
            var primary = copies[0];
            if (scope is not null)
            {
                var here = copies.FirstOrDefault(c => c.SourcePackId == scope.Id);
                if (here is null) continue;
                primary = here;
            }

            var group = new WorldGroup(key, primary, copies);
            model.Groups[key] = group;
            var rank = instanceNames.Count - instanceNames.FindIndex(n =>
                string.Equals(n, primary.SourcePackName, StringComparison.CurrentCultureIgnoreCase));
            rows.Add(new ContentLibraryRow(GroupState(group, model, packs, rank)));
        }
        return rows;
    }

    private ContentLibraryRowState GroupState(WorldGroup group, WorldModel model, IReadOnlyList<PackSummary> packs, int rank)
    {
        var save = group.Primary;
        var info = save.Info;
        var folder = FolderLabelOf(group);
        var others = group.Others.ToList();

        // Every instance this world sits in: the switch reaches all of them, so a game running in any
        // one of them is a reason not to write anything.
        var busy = group.Copies.Where(c => App.State.Instances.IsBusy(c.SourcePackId))
                               .Select(c => c.SourcePackName).Distinct().ToList();
        var running = busy.Count > 0;
        var totalBytes = group.Copies.Sum(c => c.SizeBytes);

        model.Facts[group.Key] = new ContentLibraryFacts(rank, totalBytes, group.Copies.Max(c => c.LastModified));

        var template = TemplateFor(group, model);
        var on = template?.AutoApply == true;
        var reach = template is null ? 0 : ContentLibraryPlacement.Reach(template, packs, model.Overrides);

        var when = info.LastPlayed is { } played
            ? $"played {TimeFormat.DateTime(played)}"
            : $"changed {TimeFormat.DateTime(save.LastModified)}";
        if (others.Count > 0) when += $" in {save.SourcePackName}";

        var tooltip = new List<string>
        {
            save.DisplayName,
            $"Folder: {save.FolderPath}",
            $"Instance: {save.SourcePackName}" + (others.Count > 0 ? "  (the copy this row opens)" : ""),
            $"Size: {FormatSize(save.SizeBytes)}",
            $"Mode: {info.GameModeLabel} · {info.DifficultyLabel}"
                + (info.Hardcore ? " · hardcore" : "") + (info.AllowCommands ? " · cheats on" : ""),
            $"Minecraft: {info.VersionLabel}",
            $"Seed: {info.SeedLabel}",
            info.LastPlayed is { } last
                ? $"Last played: {TimeFormat.LongDateTime(last)}"
                : $"Last modified: {TimeFormat.LongDateTime(save.LastModified)}"
        };
        if (others.Count > 0)
        {
            tooltip.Add($"{group.Copies.Count} instances have a save folder of this name. They are "
                      + $"{group.Copies.Count} separate saves with separate progress - a save is never shared:");
            foreach (var copy in group.Copies)
                tooltip.Add($"  · {copy.SourcePackName} - saves/{copy.FolderName}, {FormatSize(copy.SizeBytes)}, "
                          + (copy.Info.LastPlayed is { } at
                              ? $"played {TimeFormat.DateTime(at)}"
                              : $"changed {TimeFormat.DateTime(copy.LastModified)}")
                          + (copy.DisplayName == save.DisplayName ? "" : $", named '{copy.DisplayName}'"));
            tooltip.Add("They share one switch because the launcher holds one answer for that name: is this world "
                      + "offered to your instances. Everything that touches the files is per save and names "
                      + "which one: see the row's menu.");
        }
        if (running)
            tooltip.Add($"{JoinNames(busy)} {(busy.Count == 1 ? "is" : "are")} running - nothing may be "
                      + $"written inside {(busy.Count == 1 ? "that save" : "those saves")}.");

        var badges = new List<string> { info.GameType is null ? "world" : info.GameModeLabel.ToLowerInvariant() };
        if (info.Hardcore) badges.Add("hardcore");
        else if (info.AllowCommands) badges.Add("cheats");

        var one = busy.Count == 1;
        return new ContentLibraryRowState
        {
            Key = group.Key,
            DisplayName = save.DisplayName,
            Item = null,
            PackId = save.SourcePackId,
            Path = save.FolderPath,
            MetaLine = $"saves/{save.FolderName}"
                     + $"  ·  in {(others.Count == 0 ? save.SourcePackName : JoinNames(group.Copies.Select(c => c.SourcePackName)))}"
                     + $"  ·  {(others.Count == 0 ? FormatSize(save.SizeBytes) : $"{group.Copies.Count} separate saves, {FormatSize(totalBytes)} in total")}"
                     + $"  ·  {string.Join(" · ", badges)}  ·  {when}"
                     + (info.VersionName is { Length: > 0 } v ? $"  ·  MC {v}" : ""),
            CoverageLine = others.Count == 0 ? "in 1 instance" : $"in {group.Copies.Count} instances",
            CoverageTip = others.Count == 0
                ? $"Only in {save.SourcePackName}."
                : $"A save of this name is also in: {string.Join(", ", others.Select(o => o.SourcePackName))}. Those are separate "
                  + "worlds with separate progress - a save is never shared.",
            Tooltip = string.Join("\n", tooltip),
            IsDefault = on,
            FolderLabel = folder ?? "",
            FolderTip = folder is null ? "" : $"Filed under {folder}",
            OffHere = running,
            OffHereTip = running
                ? $"{JoinNames(busy)} {(one ? "is" : "are")} running. Minecraft holds {(one ? "this save" : "these saves")} "
                  + $"open and rewrites {(one ? "it" : "them")} continuously, so nothing on this page will touch "
                  + $"{(one ? "it" : "them")} until the game closes."
                : "",
            ToggleOn = on,
            CanToggle = !running,
            ToggleTip = running
                ? $"{JoinNames(busy)} {(one ? "is" : "are")} running - close Minecraft first."
                : on
                    ? $"Stop offering {save.DisplayName} to your instances. THE COPIES ALREADY MADE STAY: each one is "
                      + "that instance's own world from the moment it was played, and deleting one is on this row's menu."
                      + (others.Count > 0
                          ? $" {group.Copies.Count} instances have a save of this name already, and this is the one switch all of them answer to."
                          : "")
                    : $"Copy {save.DisplayName} into every compatible instance. Each copy is a separate world from the "
                      + "moment it is played - nothing is kept in step, and nothing is ever copied back over your progress."
                      + (reach > 0 ? $" {reach} instance(s) would get one." : ""),
            CanOpen = true,
            Icon = LoadWorldIcon(save.FolderPath)
        };
    }

    private static LibraryItem? TemplateFor(WorldGroup group, WorldModel model)
    {
        foreach (var key in group.SaveKeys)
            if (model.Templates.TryGetValue(key, out var item)) return item;
        return null;
    }

    /// <summary>The user folder this world is filed under, or null. Checks every copy's save key.</summary>
    private static string? FolderLabelOf(WorldGroup group)
    {
        foreach (var (name, members) in App.State.Settings.WorldFolders)
            if (group.SaveKeys.Any(k => members.Any(m => MemberComparer.Equals(m, k)))) return name;
        return null;
    }

    private WorldGroup? GroupOf(ContentLibraryRow row) => _model.Groups.GetValueOrDefault(row.Key);

    private int CopyCountOf(WorldInfo save) =>
        _model.Groups.GetValueOrDefault(WorldKeyOf(save.FolderName))?.Copies.Count ?? 1;

    // ── the page's own pieces in the base's layout ───────────────────────────

    /// <summary>The base's Import takes a .zip into the library; a world goes through its own card, which
    /// also asks for the instances. Swaps the button, adds a Data Packs button and lets the status bar's
    /// Cancel stop a copy as well as a scan.</summary>
    private void WireOverrides()
    {
        try
        {
            var buttons = this.GetLogicalDescendants().OfType<Button>().ToList();
            var import = buttons.FirstOrDefault(b => b.Classes.Contains("primary") && b.Content is StackPanel);
            if (import?.GetLogicalParent() is StackPanel bar)
            {
                var at = bar.Children.IndexOf(import);
                var content = import.Content;
                import.Content = null;
                bar.Children.Remove(import);
                var mine = new Button { Content = content };
                mine.Classes.Add("primary");
                ToolTip.SetTip(mine, ImportTip);
                mine.Click += async (_, _) =>
                {
                    try { await RunImportAsync(null); }
                    catch (Exception ex) { Fail("That import did not finish.", ex); }
                };
                bar.Children.Insert(at, mine);

                var data = new Button { Margin = new Thickness(8, 0, 0, 0), Content = ImportIcon("", "Data Packs") };
                data.Classes.Add("ghost");
                ToolTip.SetTip(data, "Find data packs on CurseForge and Modrinth, then pick the worlds that get them. A world's own page lists the packs it has.");
                data.Click += (_, _) => ShowDataPackSites(data);
                bar.Children.Add(data);
            }

            var cancel = buttons.FirstOrDefault(b => b.Content is string s && s == "Cancel");
            if (cancel is not null)
                cancel.Click += (_, _) => _busyCts?.Cancel();
        }
        catch (Exception ex) { AppLog.LogError(LogName + ".wire", ex); }
    }

    private static StackPanel ImportIcon(string glyph, string text) => new()
    {
        Orientation = Avalonia.Layout.Orientation.Horizontal,
        Children =
        {
            new TextBlock { Text = glyph, FontSize = 13, Margin = new Thickness(0, 0, 6, 0), Classes = { "icon" } },
            new TextBlock { Text = text, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }
        }
    };

    private void ShowDataPackSites(Control anchor)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var (label, url) in new[]
                 {
                     ("Modrinth", "https://modrinth.com/datapacks"),
                     ("CurseForge", "https://www.curseforge.com/minecraft/data-packs")
                 })
        {
            var target = url;
            menu.Items.Add(Item(label, () =>
            {
                if (!SafeLaunch.OpenUrl(target)) Fail("Your browser could not be opened.");
                else Note($"Opened {label} in your browser. Put the download into a world's own page, under Data Packs.");
            }, 0xE8A7));
        }
        menu.ShowAt(anchor);
    }

    // ── import ───────────────────────────────────────────────────────────────

    private async Task RunImportAsync(string? prePickedPath)
    {
        var outcome = await WorldImportCard.ShowAsync(new WorldImportRequest(
            Packs, ScopedPack()?.Id ?? SoleInstance()?.Id, prePickedPath));
        if (outcome is null) return;

        foreach (var target in outcome.Targets)
            foreach (var dir in WorldDirs(target)) WorldService.Invalidate(dir);
        await LoadAsync(force: true);

        Note(outcome.Summary);
    }

    private static IEnumerable<string> WorldDirs(PackSummary pack)
    {
        try
        {
            var saves = App.State.Worlds.SavesDir(pack.Id, pack.Name);
            return Directory.Exists(saves) ? Directory.GetDirectories(saves) : [];
        }
        catch { return []; }
    }

    private void OnWorldDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = WorldDropPaths(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnWorldDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        try
        {
            var paths = WorldDropPaths(e);
            if (paths.Count == 0) return;
            if (paths.Count > 1)
                Note($"Importing {Path.GetFileName(paths[0])}. Drop them one at a time to give each its own instances.");
            await RunImportAsync(paths[0]);
        }
        catch (Exception ex) { Fail("Those files could not be imported.", ex); }
    }

    /// <summary>The dropped paths that could plausibly be a world: a folder with a level.dat, or a .zip.</summary>
    private static List<string> WorldDropPaths(DragEventArgs e)
    {
        var list = new List<string>();
#pragma warning disable CS0618
        if (e.Data.GetFiles() is { } files)
            foreach (var f in files)
                if (f.TryGetLocalPath() is { Length: > 0 } p
                    && ((Directory.Exists(p) && WorldService.IsWorldFolder(p))
                        || (File.Exists(p) && Path.GetExtension(p).Equals(".zip", StringComparison.OrdinalIgnoreCase))))
                    list.Add(p);
#pragma warning restore CS0618
        return list;
    }

    // ── row callbacks ────────────────────────────────────────────────────────

    protected override void OpenRow(ContentLibraryRow row)
    {
        if (GroupOf(row)?.Primary is { } save)
            MainWindow.Current.Navigate(new WorldDetailPage(save.Key, save.DisplayName));
    }

    protected override async Task ToggleRowAsync(ContentLibraryRow row, bool wanted)
    {
        try
        {
            if (GroupOf(row) is not { } group)
            {
                Fail("That save is no longer where it was. Try Refresh.");
                return;
            }

            // Check every instance the world is in: switching on writes a copy to all of them, and
            // nothing may be written while the game is running.
            foreach (var copy in group.Copies)
                if (InUse(copy.SourcePackId, "changing what this world is offered to")) return;

            if (TemplateFor(group, _model) is { } known)
            {
                await SetOfferedAsync(known, row.DisplayName, wanted);
                return;
            }

            // Nothing to stop offering: without a library copy it was never handed out.
            if (!wanted) return;
            if (await PromoteAsync(group.Primary) is not { } item) return;
            await SetOfferedAsync(item, row.DisplayName, true);
        }
        catch (Exception ex) { Fail("That world could not be switched.", ex); }
    }

    /// <summary>Gives the launcher its own copy of a save so it has something to hand out. A full copy,
    /// which can be gigabytes, so it runs under the status bar's Cancel.</summary>
    private async Task<LibraryItem?> PromoteAsync(WorldInfo save)
    {
        var ct = BeginBusy($"Turning on {save.DisplayName}: copying it, because a save is never shared between instances...");
        try
        {
            var pack = Packs.First(p => p.Id == save.SourcePackId);
            var result = await App.State.ContentDefaults.AddFromInstanceAsync(
                pack, [new ContentAddRequest(save.FolderPath, LibraryKind.World, save.DisplayName)],
                makeDefault: false, policyTemplate: null, new Progress<string>(Progress), ct);

            EndBusy();
            await LoadAsync(force: true);
            // Refused outright (the game is running in that instance) is a failure.
            if (result.Refused is { Length: > 0 } refused) { Fail(refused); return null; }
            return result.Items.FirstOrDefault()?.Item;
        }
        catch (OperationCanceledException) { await ReloadThenSayAsync("Copy cancelled."); return null; }
        catch (Exception ex) { Fail("That world could not be copied.", ex); return null; }
        finally { EndBusy(); }
    }

    /// <summary>Starts or stops offering this world to every compatible instance. Off only stops
    /// offering it and deletes nothing, since removing the copies could delete someone's progress.</summary>
    private async Task SetOfferedAsync(LibraryItem item, string displayName, bool wanted)
    {
        try
        {
            var policy = App.State.Library.GetDefaults(item.Key);
            policy.Enabled = wanted;
            // Anything the launcher places is kept on this machine unless the user says otherwise.
            var keepLocal = policy.KeepLocal || wanted;
            policy.KeepLocal = keepLocal;
            App.State.Library.SetDefaults(item.Key, policy);
            if (keepLocal) App.State.Library.SetKeepLocal(item.Key, true);

            await ReloadThenSayAsync(wanted
                ? $"{displayName} goes into every compatible instance. Each copy is a separate world from the moment it is played."
                : $"{displayName} is no longer offered. The copies already in your instances stay exactly where they are: each one is that instance's own world now.");
        }
        catch (Exception ex) { Fail("That world could not be switched.", ex); }
    }

    // ── the row menu ─────────────────────────────────────────────────────────

    private const int IcOpen = 0xE8A5, IcPlay = 0xE768, IcCopy = 0xE8C8, IcExport = 0xE896;
    private const int IcBackup = 0xE74E, IcRename = 0xE8AC, IcReveal = 0xE838, IcDelete = 0xE74D, IcMore = 0xE712;

    protected override MenuFlyout? BuildRowMenu(ContentLibraryRow row, bool full)
    {
        var group = GroupOf(row);
        var save = group?.Primary;
        var menu = NewMenu(row.DisplayName,
            group is null || save is null ? "a save that is no longer there"
            : group.Copies.Count == 1 ? $"save in {save.SourcePackName}"
            : $"{group.Copies.Count} separate saves of this name, in {JoinNames(group.Copies.Select(c => c.SourcePackName))}");
        if (group is null || save is null) return menu;

        menu.Items.Add(BuildPlayMenu(group));
        menu.Items.Add(PerCopy(group, "Open World", IcOpen,
            copy => MainWindow.Current.Navigate(new WorldDetailPage(copy.Key, copy.DisplayName))));
        menu.Items.Add(BuildWorldFolderMenu(row));

        if (!full)
        {
            menu.Items.Add(PerCopy(group, "Show in Folder", IcReveal, copy => RevealPath(copy.FolderPath)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("More Options...",
                () => ShowInstead(menu, (Control?)menu.Target ?? this, () => BuildRowMenu(row, full: true)!), IcMore));
            return menu;
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(PerCopy(group, "Rename...", IcRename, copy => _ = RenameSaveAsync(copy)));
        menu.Items.Add(PerCopy(group, "Duplicate", IcCopy, copy => _ = DuplicateAsync(copy)));
        menu.Items.Add(PerCopy(group, "Copy to Instance...", IcCopy, copy => _ = CopyToInstanceAsync(copy)));
        menu.Items.Add(PerCopy(group, "Export as .zip...", IcExport, copy => _ = ExportZipAsync(copy)));
        menu.Items.Add(PerCopy(group, "Back Up Now", IcBackup, copy => _ = BackupAsync(copy)));
        menu.Items.Add(PerCopy(group, "Show in Folder", IcReveal, copy => RevealPath(copy.FolderPath)));

        menu.Items.Add(new Separator());
        // Not per copy: every copy has the same seed.
        menu.Items.Add(Item("Copy Seed", () => _ = CopySeedAsync(save), IcCopy,
            note: save.Info.HasSeed ? null : "not recorded", enabled: save.Info.HasSeed));
        // Per copy, unlike the seed: a world key names one save in one instance.
        menu.Items.Add(PerCopy(group, "Copy World Key", 0, copy => _ = CopyKeyAsync(copy.Key)));

        menu.Items.Add(new Separator());
        // The only destructive item. With several copies it becomes a submenu with one delete per
        // instance, each showing that copy's size. It always deletes a single save.
        menu.Items.Add(PerCopy(group, "Delete...", IcDelete, copy => _ = DeleteSaveAsync(copy),
            itemLabel: copy => $"Delete from {copy.SourcePackName}...", danger: true));
        return menu;
    }

    /// <summary>One menu item for a world that is in one instance; a submenu naming the instances when
    /// it is in more than one. Each copy's size is shown after its name to help tell them apart.</summary>
    private static MenuItem PerCopy(WorldGroup group, string label, int glyph, Action<WorldInfo> act,
                                    Func<WorldInfo, string>? itemLabel = null, bool danger = false)
    {
        if (group.Copies.Count == 1)
        {
            var only = group.Copies[0];
            return Item(itemLabel?.Invoke(only) ?? label, () => act(only), glyph, danger: danger);
        }

        var parent = Parent(label, glyph);
        foreach (var candidate in group.Copies)
        {
            var copy = candidate;
            parent.Items.Add(Item(itemLabel?.Invoke(copy) ?? copy.SourcePackName, () => act(copy),
                note: FormatSize(copy.SizeBytes), danger: danger));
        }
        return parent;
    }

    /// <summary>"Play with...": the instances come from the legacy per-save compatibility list. An
    /// instance that has its own copy plays that copy, so nothing asks to overwrite its progress.</summary>
    private MenuItem BuildPlayMenu(WorldGroup group)
    {
        var parent = Parent("Play With...", IcPlay);
        var compatible = App.State.Worlds.CompatiblePacks(group.Primary, Packs);
        if (compatible.Count == 0)
        {
            parent.Items.Add(Item("(no compatible instance: copy it into one from its own page)", () => { }, enabled: false));
            return parent;
        }
        foreach (var candidate in compatible)
        {
            var pack = candidate;
            var save = group.In(pack.Id) ?? group.Primary;
            parent.Items.Add(Item(pack.Name, () => _ = PlayWithAsync(save, pack.Id),
                note: group.Copies.Count > 1 && group.In(pack.Id) is not null ? "its own copy" : null));
        }
        return parent;
    }

    // ── save actions ─────────────────────────────────────────────────────────

    private async Task PlayWithAsync(WorldInfo save, Guid packId)
    {
        try
        {
            Note("Launching...");
            var pack = await App.State.Api.GetPackAsync(packId);

            if (packId != save.SourcePackId)
            {
                var targetSaves = Path.Combine(App.State.Packs.GameDir(pack.Id), "saves", save.FolderName);
                if (!Directory.Exists(targetSaves))
                {
                    if (InUse(pack.Id, "copying a save into it")) return;
                    var ct = BeginBusy($"Copying the save into {pack.Name}...");
                    try { await WorldService.CopyWorldAsync(save.FolderPath, targetSaves, Percent($"Copying into {pack.Name}"), ct); }
                    finally { EndBusy(); }
                    WorldService.Invalidate(targetSaves);
                }
                else if (await ConfirmReplaceExistingCopyAsync(save, pack.Name, targetSaves))
                {
                    if (InUse(pack.Id, "replacing a save inside it")) return;
                    var ct = BeginBusy($"Replacing the copy in {pack.Name}...");
                    try
                    {
                        // Not delete-then-copy: cancelling mid-copy would leave neither world. The swap only
                        // happens once the new copy is complete.
                        await WorldService.ReplaceWorldAsync(save.FolderPath, targetSaves, Percent($"Replacing in {pack.Name}"), ct);
                    }
                    finally { EndBusy(); }
                    WorldService.Invalidate(targetSaves);
                }
            }

            var said = "";
            var started = await InstancePlay.PlayAsync(pack, (text, _) => said = text);
            await ReloadThenSayAsync(started ? $"Launched {pack.Name}." : said);
        }
        catch (OperationCanceledException) { await ReloadThenSayAsync("Cancelled."); }
        catch (Exception ex) { Fail("That instance could not be launched.", ex); }
    }

    /// <summary>True to overwrite the copy already sitting in the target instance, false to play it as
    /// it is. Dismissing plays the existing copy, which can't lose progress.</summary>
    private async Task<bool> ConfirmReplaceExistingCopyAsync(WorldInfo save, string packName, string existingPath)
    {
        var mine = WorldService.ReadMeta(save.FolderPath).LastPlayed ?? save.LastModified;
        var theirs = WorldService.ReadMeta(existingPath).LastPlayed ?? (DateTimeOffset)Directory.GetLastWriteTime(existingPath);

        return await MainWindow.Current.ConfirmAsync(
            $"{save.DisplayName} is already in {packName}",
            "That instance already has a copy of this save.\n\n"
            + $"Copy in {packName}: last played {TimeFormat.DateTime(theirs)}\n"
            + $"This save in {save.SourcePackName}: last played {TimeFormat.DateTime(mine)}\n\n"
            + $"Replacing overwrites the copy in {packName} and everything done in it.",
            "Replace It With This Save", $"Play the Copy in {packName}", danger: true);
    }

    protected override async Task RenameRowAsync(ContentLibraryRow row)
    {
        if (PickOneCopy(row, "renamed") is { } save) await RenameSaveAsync(save);
    }

    protected override async Task DeleteKeyAsync(ContentLibraryRow row)
    {
        if (PickOneCopy(row, "deleted") is { } save) await DeleteSaveAsync(save);
    }

    /// <summary>The save a keyboard shortcut may write to, or null after showing why not. A world in
    /// several instances has several saves behind one key; the choice is made by name on the menu.</summary>
    private WorldInfo? PickOneCopy(ContentLibraryRow row, string verb)
    {
        if (GroupOf(row) is not { } group) return null;
        if (group.Copies.Count == 1) return group.Copies[0];
        if (ScopedPack() is not null) return group.Primary;

        Fail($"{group.Copies.Count} instances have a save of this name, and they are {group.Copies.Count} separate saves. "
           + $"Open the row's '...' menu and pick which one to have {verb}.");
        return null;
    }

    private async Task RenameSaveAsync(WorldInfo save)
    {
        try
        {
            if (InUse(save.SourcePackId, "renaming this world")) return;

            var name = (await PromptAsync("Rename World", "New name", save.DisplayName))?.Trim();
            if (string.IsNullOrEmpty(name) || name == save.DisplayName) return;

            await Task.Run(() => WorldService.SetLevelName(save, name));
            App.State.Worlds.Rename(save.Key, name);
            await ReloadThenSayAsync(CopyCountOf(save) > 1
                ? $"Renamed the save in {save.SourcePackName} to {name}. The other instances' saves of that folder name are untouched, and the row still lists them together."
                : $"Renamed to {name}.");
        }
        catch (IOException)
        {
            Fail("Close Minecraft before renaming this world: its level.dat is in use.");
        }
        catch (Exception ex) { Fail("That world could not be renamed.", ex); }
    }

    private async Task DuplicateAsync(WorldInfo save)
    {
        if (InUse(save.SourcePackId, "duplicating a world in it")) return;
        var ct = BeginBusy($"Duplicating {save.DisplayName}...");
        try
        {
            var folder = await App.State.Worlds.DuplicateAsync(save, Percent("Duplicating"), ct);
            EndBusy();
            await ReloadThenSayAsync($"Duplicated as saves/{folder}.");
        }
        catch (OperationCanceledException) { EndBusy(); await ReloadThenSayAsync("Duplicate cancelled."); }
        catch (Exception ex) { Fail("That world could not be duplicated.", ex); }
        finally { EndBusy(); }
    }

    private async Task CopyToInstanceAsync(WorldInfo save)
    {
        try
        {
            var targets = Packs.Where(p => p.Id != save.SourcePackId).ToList();
            if (targets.Count == 0)
            {
                Fail("There is no other instance to copy this world into.");
                return;
            }

            var pack = await PickInstanceAsync("Copy World To...",
                $"'{save.DisplayName}' will be copied into this instance's saves folder. The two copies are separate worlds from then on.",
                targets, "Copy");
            if (pack is null) return;
            if (InUse(pack.Id, "copying a world into it")) return;

            var ct = BeginBusy($"Copying {save.DisplayName} into {pack.Name}...");
            try
            {
                var folder = await App.State.Worlds.CopyToPackAsync(save, pack.Id, pack.Name,
                    Percent($"Copying into {pack.Name}"), ct);
                EndBusy();
                await ReloadThenSayAsync($"Copied to {pack.Name} as saves/{folder}.");
            }
            finally { EndBusy(); }
        }
        catch (OperationCanceledException) { await ReloadThenSayAsync("Copy cancelled."); }
        catch (Exception ex) { Fail("That world could not be copied.", ex); }
    }

    private async Task ExportZipAsync(WorldInfo save)
    {
        try
        {
            var path = await PickZipToSaveAsync(this, "Export World as .zip", WorldService.SafeFolderName(save.DisplayName) + ".zip");
            if (path is null) return;

            // Export and backup only read the save and skip the lock file, so they are safe while the
            // game is running and are not gated behind the in-use check.
            var ct = BeginBusy($"Zipping {save.DisplayName}...");
            try
            {
                await WorldService.ExportZipAsync(save, path, Percent("Zipping"), ct);
                EndBusy();
                await ReloadThenSayAsync($"Exported to {path}.");
            }
            finally { EndBusy(); }
        }
        catch (OperationCanceledException) { await ReloadThenSayAsync("Export cancelled."); }
        catch (Exception ex) { Fail("That world could not be exported.", ex); }
    }

    private async Task BackupAsync(WorldInfo save)
    {
        var ct = BeginBusy($"Backing up {save.DisplayName}...");
        try
        {
            var zip = await App.State.Worlds.BackupAsync(save, Percent("Backing up"), ct);
            EndBusy();
            await ReloadThenSayAsync($"Backed up to {Path.GetFileName(zip)}.");
        }
        catch (OperationCanceledException) { EndBusy(); await ReloadThenSayAsync("Backup cancelled."); }
        catch (Exception ex) { Fail("That world could not be backed up.", ex); }
        finally { EndBusy(); }
    }

    /// <summary>Deletes a save from disk after a confirmation that says how much is about to go.</summary>
    private async Task DeleteSaveAsync(WorldInfo save)
    {
        try
        {
            if (InUse(save.SourcePackId, "deleting this world")) return;

            var backups = App.State.Worlds.ListBackups(save).Count;
            var backupNote = backups == 0
                ? "\n\nThere are no backups of this world."
                : $"\n\n{backups} backup(s) of it will be kept in the instance's backups folder.";

            if (!await MainWindow.Current.ConfirmAsync("Delete World",
                    $"Delete '{save.DisplayName}' from disk?\n\n{FormatSize(save.SizeBytes)} in {save.FolderPath}\n"
                    + "This removes the save folder permanently." + backupNote,
                    "Delete World", "Cancel", danger: true))
                return;

            var ct = BeginBusy($"Deleting {save.DisplayName}...");
            try
            {
                await App.State.Worlds.DeleteAsync(save, ct);
                EndBusy();
                foreach (var members in App.State.Settings.WorldFolders.Values)
                    members.RemoveAll(k => MemberComparer.Equals(k, save.Key));
                App.State.Settings.Save();
                // Checked before the reload, which may change the group, so the message can say where
                // it was deleted from.
                var alsoElsewhere = CopyCountOf(save) > 1;
                await ReloadThenSayAsync(alsoElsewhere
                    ? $"Deleted {save.DisplayName} from {save.SourcePackName}. The other instances' saves of that folder name are untouched."
                    : $"Deleted {save.DisplayName}.");
            }
            finally { EndBusy(); }
        }
        catch (OperationCanceledException) { await ReloadThenSayAsync("Delete cancelled."); }
        catch (IOException) { Fail("Close Minecraft before deleting this world: its files are in use."); }
        catch (Exception ex) { Fail("That world could not be deleted.", ex); }
    }

    private async Task CopySeedAsync(WorldInfo save)
    {
        if (save.Info.Seed is not { } seed)
        {
            Fail("This world's level.dat does not record a seed.");
            return;
        }
        Note(await CopyTextAsync(this, seed.ToString()) ? $"Seed {seed} copied." : "The clipboard is busy. Try again.");
    }

    private void RevealPath(string? path)
    {
        try
        {
            if (path is null || !Directory.Exists(path)) { Fail("That folder is no longer there."); return; }
            if (!SafeLaunch.RevealFile(path)) Fail("The folder could not be opened.");
        }
        catch (Exception ex) { Fail("The folder could not be opened.", ex); }
    }

    // ── instance state ───────────────────────────────────────────────────────

    /// <summary>Keeps the running badges up to date: a game starting or closing re-reads the page.</summary>
    private void OnInstanceStateChanged(Guid packId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var busy = App.State.Instances.IsBusy(packId);
            var was = _running.Contains(packId);
            if (busy) _running.Add(packId); else _running.Remove(packId);
            if (was == busy || !IsVisible || !IsEffectivelyVisible) return;
            _ = ReloadQuietAsync();
        });
    }

    private async Task ReloadQuietAsync()
    {
        try { await LoadAsync(); }
        catch (Exception ex) { AppLog.LogError(LogName, ex); }
    }

    // ── busy state ───────────────────────────────────────────────────────────

    private CancellationToken BeginBusy(string label)
    {
        _busyCts?.Cancel();
        _busyCts = new CancellationTokenSource();
        Begin(label);
        return _busyCts.Token;
    }

    private void EndBusy()
    {
        _busyCts?.Dispose();
        _busyCts = null;
    }

    /// <summary>A percentage sink for the multi-gigabyte operations, reported into the status line.</summary>
    private IProgress<double> Percent(string what) => new Progress<double>(f => Progress($"{what}: {f:P0}"));

    /// <summary>True, with a message, when Minecraft currently has this instance open. Every path that
    /// writes inside a save checks this first.</summary>
    private bool InUse(Guid packId, string what)
    {
        if (!App.State.Instances.IsBusy(packId)) return false;
        var name = Packs.FirstOrDefault(p => p.Id == packId)?.Name ?? "That instance";
        Fail($"{name} is running. Close Minecraft before {what}.");
        return true;
    }
}
