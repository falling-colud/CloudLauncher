using Avalonia.Controls;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.ContentLibraryUi;

namespace CloudLauncher.Views;

/// <summary>
/// Every resource pack on this PC, in a list, grouped into folders you make. Each row has one switch,
/// the pack's "on by default" bit: on means every compatible instance gets it. Port of the Windows
/// launcher's ResourcePacksView over <see cref="ContentLibraryPage"/>; the scan, the row facts and the
/// menus are the Windows page's, the same service calls with the same checks.
/// </summary>
public sealed class ResourcePacksPage : ContentLibraryPage
{
    private RpModel _model = new();

    public ResourcePacksPage()
    {
        Build();
    }

    public override ShellNav Nav => ShellNav.ResourcePacks;

    // ── what this kind says ──────────────────────────────────────────────────

    protected override string LogName => nameof(ResourcePacksPage);
    protected override string Title => "Resource packs";
    protected override string Subtitle =>
        "Every pack on this PC, across all your instances. File them into folders, and switch one on to hand it to every compatible instance.";
    protected override string Noun => "resource pack";
    protected override string CountNoun => "resource pack(s)";
    protected override string FilterPlaceholder => "Filter Packs";
    protected override string ImportTip =>
        "Bring a .zip in. You can also drop a .zip or an unpacked pack folder onto this page.";
    protected override string RefreshTip => "Re-read every instance's resourcepacks folder and your own packs (F5)";
    protected override string LoadingLine => "Opening each instance's resourcepacks folder.";
    protected override string EmptyTitle => "No resource packs yet";
    protected override string EmptyBody =>
        "Import a pack you already have, or find one in the store. Anything an instance already has shows up here too, and one switch is all it takes to have it handed to every compatible instance.";
    protected override string FilteredBody =>
        "Every resource pack is still there. The search, folder or instance filter is hiding them.";
    protected override string ReadFailed => "Your resource packs could not be read.";
    protected override string OfflineNote => "The server is not answering. The packs themselves are on this PC.";
    protected override string StaleLead => "Showing packs for your last known instances";
    protected override string FolderEmptyBody =>
        "Right-click a pack on the All chip and pick 'Add to Folder' to file it here. Nothing moves on disk: a folder is a saved view.";
    protected override ImportContentKind? ImportKind => ImportContentKind.ResourcePack;
    protected override LibraryKind Kind => LibraryKind.ResourcePack;
    protected override ContentLibraryControl RowControl => ContentLibraryControl.Toggle;
    protected override string SortLabel => "Sort Resource Packs";
    protected override IReadOnlyList<(string Label, string Tag)> SortModes { get; } =
    [
        ("Last Modified", "Modified"), ("Name", "Name"), ("Size", "Size"), ("Instances Using It", "Pack")
    ];

    protected override string SortTag
    {
        get => (App.State.Settings.ResourcePackSortMode == ResourcePackSortMode.Manual
            ? ResourcePackSortMode.Modified
            : App.State.Settings.ResourcePackSortMode).ToString();
        set
        {
            if (Enum.TryParse<ResourcePackSortMode>(value, out var parsed))
                App.State.Settings.ResourcePackSortMode = parsed;
        }
    }

    protected override Dictionary<string, List<string>> FolderMap => App.State.Settings.ResourcePackFolders;
    protected override void CreateFolderInSettings(string name) => App.State.Settings.CreateResourcePackFolder(name);
    protected override void AddToFolderInSettings(string folder, string key) =>
        App.State.Settings.AddResourcePackToFolder(folder, key);
    protected override bool RenameFolderInSettings(string oldName, string newName) =>
        App.State.Settings.RenameResourcePackFolder(oldName, newName);
    protected override void DeleteFolderInSettings(string name) => App.State.Settings.DeleteResourcePackFolder(name);

    protected override (string Label, string Url)[] StoreSites =>
    [
        ("Modrinth", "https://modrinth.com/resourcepacks"),
        ("CurseForge", "https://www.curseforge.com/minecraft/texture-packs")
    ];

    protected override bool OpenStoreBrowser()
    {
        MainWindow.Current.Navigate(new ResourcePackBrowserPage());
        return true;
    }

    protected override bool IsDroppable(string path) =>
        (File.Exists(path) && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        || (Directory.Exists(path) && File.Exists(Path.Combine(path, "pack.mcmeta")));

    protected override string FolderMenuLabel(string instanceName) => $"Resource Packs in {instanceName}";

    protected override string OpenFolderTip(PackSummary? pack) =>
        pack is null
            ? "Open an instance's resourcepacks folder: pick which one"
            : $"Open {pack.Name}'s resourcepacks folder";

    protected override void OpenFolderOf(PackSummary pack)
    {
        var dir = Path.Combine(App.State.Packs.GameDir(pack.Id, pack.Name), "resourcepacks");
        Directory.CreateDirectory(dir);
        if (!SafeLaunch.OpenFolder(dir)) Fail("That folder could not be opened.");
    }

    // ── the model ────────────────────────────────────────────────────────────

    private sealed class RpModel
    {
        public List<LibraryItem> Library { get; init; } = [];
        public List<RpInstalled> Installed { get; init; } = [];
        public Dictionary<Guid, InstanceContentOverrides> Overrides { get; init; } = new();
        public Dictionary<string, ContentLibraryFacts> Facts { get; } = new(StringComparer.Ordinal);
        public int Failed { get; init; }
        public List<RpAlwaysOn> AlwaysOn { get; init; } = [];
        public Dictionary<Guid, GlobalPackFolder> AlwaysOnTargets { get; init; } = new();
    }

    /// <summary>One pack in an instance's always-on folder, by its row key.</summary>
    private sealed record RpAlwaysOn(PackSummary Pack, GlobalPackEntry Entry)
    {
        public string Key => $"{Pack.Id:N}:always/{Entry.Folder.RelativeDir}/{Entry.FileName}";
    }

    /// <summary>One pack found inside one instance.</summary>
    private sealed record RpInstalled(PackSummary Pack, ResourcePackInfo Info, ResourcePackMeta Meta);

    protected override void ModelFailedCount(out int failed) => failed = _model.Failed;

    // ── the scan ─────────────────────────────────────────────────────────────

    protected override List<ContentLibraryRow> Scan(CancellationToken ct)
    {
        var packs = Packs.ToList();
        var library = SafeLibraryScan();
        var installed = new List<RpInstalled>();
        var failed = 0;

        foreach (var pack in packs)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var info in ScanOneInstance(pack))
                    installed.Add(new RpInstalled(pack, info, ResourcePackService.ReadMeta(info.FilePath, info.IsFolder)));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failed++;
                AppLog.LogError(LogName, ex);
            }
        }

        var (alwaysOn, targets) = ScanAlwaysOn(packs, ct);
        var model = new RpModel
        {
            Library = library,
            Installed = installed,
            Overrides = LoadOverrides(packs),
            Failed = failed,
            AlwaysOn = alwaysOn,
            AlwaysOnTargets = targets
        };

        // A pass superseded during the last instance must not publish its model over the newer one.
        ct.ThrowIfCancellationRequested();
        _model = model;
        ExtraNote = ConflictNote(ct);
        var rows = BuildRows(model);
        Facts = model.Facts;
        return rows;
    }

    private (List<RpAlwaysOn>, Dictionary<Guid, GlobalPackFolder>) ScanAlwaysOn(
        IReadOnlyList<PackSummary> packs, CancellationToken ct)
    {
        var found = new List<RpAlwaysOn>();
        var targets = new Dictionary<Guid, GlobalPackFolder>();
        foreach (var pack in packs)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var folders = App.State.GlobalPacks.FoldersFor(pack.Id, pack.Name, pack.MinecraftVersion,
                    GlobalPackKind.Resource);
                if (folders.Count == 0) continue;
                if (GlobalPackService.DefaultTarget(folders) is { } target) targets[pack.Id] = target;
                foreach (var entry in GlobalPackService.Scan(App.State.Packs.GameDir(pack.Id), folders))
                    found.Add(new RpAlwaysOn(pack, entry));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { AppLog.LogError(LogName, ex); }
        }
        return (found, targets);
    }

    /// <summary>One instance's packs, including the local/ folder, minus the copies the launch overlay
    /// links into game/. An instance's own same-named pack is a different file and keeps its own row.</summary>
    private static List<ResourcePackInfo> ScanOneInstance(PackSummary pack)
    {
        var all = App.State.ResourcePacks.ScanPack(pack.Id, pack.Name, includeLocal: true);
        var game = all.Where(r => !r.IsLocal).ToList();

        return all.Where(r =>
            {
                if (!r.IsLocal) return true;
                var twin = game.FirstOrDefault(g =>
                    string.Equals(g.FileName, r.FileName, StringComparison.OrdinalIgnoreCase));
                return twin is null || !PackFolderService.EntriesReferToSameContent(r.FilePath, twin.FilePath);
            })
            .ToList();
    }

    private static List<LibraryItem> SafeLibraryScan()
    {
        try { return App.State.Library.Scan(LibraryKind.ResourcePack); }
        catch (Exception ex) { AppLog.LogError(nameof(ResourcePacksPage), ex); return []; }
    }

    private static Dictionary<Guid, InstanceContentOverrides> LoadOverrides(IReadOnlyList<PackSummary> packs)
    {
        var map = new Dictionary<Guid, InstanceContentOverrides>();
        foreach (var pack in packs)
        {
            try { map[pack.Id] = App.State.ContentDefaults.OverridesFor(pack.Id); }
            catch (Exception ex) { AppLog.LogError(nameof(ResourcePacksPage), ex); }
        }
        return map;
    }

    /// <summary>Reads pack.png for rows that have no icon yet (usually instance rows).</summary>
    protected override async Task AfterLoadAsync(CancellationToken ct)
    {
        var pending = All.Where(r => r.Icon is null && r.Path is { Length: > 0 })
            .Select(r => (Row: r, Path: r.Path!)).ToList();
        foreach (var chunk in pending.Chunk(24))
        {
            if (ct.IsCancellationRequested) return;
            var work = chunk.ToList();
            var read = await Task.Run(
                () => work.Select(w => (w.Row, Meta: ResourcePackService.ReadMeta(w.Path, Directory.Exists(w.Path)))).ToList(),
                ct);
            if (ct.IsCancellationRequested) return;
            foreach (var (row, meta) in read) row.SetIcon(meta.Icon);
        }
    }

    /// <summary>One line naming the packs that override each other in the scoped instance. Null with no
    /// instance in scope: overriding only makes sense within one instance's stack.</summary>
    private string? ConflictNote(CancellationToken ct)
    {
        if (ScopePackId is not Guid id) return null;
        var scope = Packs.FirstOrDefault(p => p.Id == id);
        if (scope is null) return null;

        try
        {
            var stack = App.State.ResourcePacks.ActiveFor(scope.Id, scope.Name);
            var files = new List<(string FileName, string Path)>();
            foreach (var name in stack)
            {
                var hit = _model.Installed.FirstOrDefault(i =>
                    i.Pack.Id == scope.Id
                    && string.Equals(i.Info.FileName, name, StringComparison.OrdinalIgnoreCase));
                if (hit is not null) files.Add((hit.Info.FileName, hit.Info.FilePath));
            }
            return ResourcePackConflicts.Describe(files, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { AppLog.LogError("resourcepacks.conflicts", ex); return null; }
    }

    // ── building the rows ────────────────────────────────────────────────────

    private List<ContentLibraryRow> BuildRows(RpModel model)
    {
        var rows = new List<ContentLibraryRow>();
        var folded = new HashSet<string>(StringComparer.Ordinal);
        var scope = ScopedPack();

        foreach (var item in model.Library)
        {
            var present = new List<RpInstalled>();
            var shadowing = new List<RpInstalled>();
            foreach (var installed in model.Installed)
            {
                if (!string.Equals(installed.Info.FileName, item.FileName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (SameFile(item.Path, installed.Info.FilePath))
                {
                    present.Add(installed);
                    folded.Add(installed.Info.Key);
                }
                else shadowing.Add(installed);
            }
            rows.Add(new ContentLibraryRow(LibraryState(item, present, shadowing, model, scope)));
        }

        // Every instance's own non-library packs, one row per instance and file. A scope narrows this
        // to one instance.
        foreach (var installed in model.Installed)
        {
            if (scope is not null && installed.Pack.Id != scope.Id) continue;
            if (folded.Contains(installed.Info.Key)) continue;
            rows.Add(new ContentLibraryRow(InstanceState(installed, model)));
        }

        // Always-on packs last: they are in no stack, so they never fold into a library row.
        foreach (var always in model.AlwaysOn)
        {
            if (scope is not null && always.Pack.Id != scope.Id) continue;
            rows.Add(new ContentLibraryRow(AlwaysOnState(always, model)));
        }

        return rows;
    }

    private ContentLibraryRowState AlwaysOnState(RpAlwaysOn always, RpModel model)
    {
        var entry = always.Entry;
        var folder = FolderOf(always.Key);
        model.Facts[always.Key] = new ContentLibraryFacts(1, entry.SizeBytes, entry.Modified);
        var order = entry.Folder.CanOrder && entry.Order > 0 ? $"#{entry.Order} in {entry.Folder.ModName}'s order" : null;
        return new ContentLibraryRowState
        {
            Key = always.Key,
            DisplayName = entry.DisplayName,
            Item = null,
            PackId = always.Pack.Id,
            Path = entry.FilePath,
            MetaLine = $"{entry.FileName}  ·  {SizeLabel(entry.SizeBytes)}  ·  in {always.Pack.Name}"
                     + $"  ·  {entry.Folder.RelativeDir}/",
            CoverageLine = order ?? "always on",
            CoverageTip = entry.Folder.OrderNote,
            Tooltip = $"{entry.DisplayName}\n{entry.AlwaysOnLabel} in {always.Pack.Name}, whatever options.txt "
                    + $"says.\n{entry.Folder.OrderNote}\nIts menu moves it back into resourcepacks/.",
            AlwaysOnLabel = $"ALWAYS ON · {entry.Folder.LoadedByLabel.ToUpperInvariant()}",
            AlwaysOnTip = $"{entry.Folder.LoadedByLabel} loads it in every world from {entry.Folder.RelativeDir}/. "
                        + "It isn't in options.txt, so it can't be switched off here. Move it back into "
                        + "resourcepacks/ from its menu to do that.",
            FolderLabel = folder ?? "",
            FolderTip = folder is null ? "" : $"Filed under {folder}",
            ToggleOn = true,
            CanToggle = false,
            ToggleTip = $"Always on: {entry.Folder.LoadedByLabel} loads it in every world.",
            CanOpen = false
        };
    }

    private static bool SameFile(string libraryPath, string instancePath)
    {
        try { return PackFolderService.EntriesReferToSameContent(libraryPath, instancePath); }
        catch (Exception ex) { AppLog.LogError(nameof(ResourcePacksPage), ex); return false; }
    }

    private ContentLibraryRowState LibraryState(
        LibraryItem item, List<RpInstalled> present, List<RpInstalled> shadowing,
        RpModel model, PackSummary? scope)
    {
        var meta = MetaFor(item, present);
        var format = meta.PackFormat;
        var on = present.Count(p => p.Info.Enabled);
        var isDefault = item.AutoApply;

        // The same call the engine uses, so the count matches what will really be placed.
        var reach = ContentLibraryPlacement.Reach(item, Packs, model.Overrides);

        var here = scope is null ? null : present.FirstOrDefault(p => p.Pack.Id == scope.Id);
        var excludedHere = scope is not null
                           && !ContentLibraryPlacement.GoesInto(item, scope, model.Overrides.GetValueOrDefault(scope.Id))
                           && isDefault;

        var advisory = scope is not null ? ResourcePackFormats.Advisory(format, scope.MinecraftVersion) : null;

        model.Facts[item.Key] = new ContentLibraryFacts(present.Count, item.SizeBytes, item.LastModified);

        var folder = FolderOf(item.Key);

        var tooltip = new List<string> { item.DisplayName, item.FileName };
        tooltip.Add(isDefault
            ? $"On: every compatible instance gets it. {reach} of your {Packs.Count} right now. "
              + "Open its page to narrow that."
            : "Off: nothing places it anywhere until you switch it on or put it into an instance "
              + "yourself.");
        tooltip.Add(present.Count == 0
            ? isDefault
                ? "No instance holds a copy yet. Each one takes its own the next time it starts."
                : "Not in any instance yet."
            : $"In {present.Count} instance(s), switched on in {on}: "
              + string.Join(", ", present.Select(p => p.Info.Enabled
                  ? $"{p.Pack.Name} (on, #{p.Info.Priority})"
                  : $"{p.Pack.Name} (off)"))
              + (on > 0 ? ". #1 is the pack that wins in that instance." : ""));
        if (shadowing.Count > 0)
            tooltip.Add($"{string.Join(", ", shadowing.Select(s => s.Pack.Name))} "
                      + "has its own file of that name, which wins at launch.");
        if (format is int f) tooltip.Add(ResourcePackFormats.Describe(f));
        if (advisory is { Length: > 0 }) tooltip.Add(advisory);
        if (meta.Description is { Length: > 0 } description) tooltip.Add(description.ReplaceLineEndings(" "));

        return new ContentLibraryRowState
        {
            Key = item.Key,
            DisplayName = item.DisplayName,
            Item = item,
            Path = item.Path,
            MetaLine = $"{item.FileName}  ·  {item.SizeLabel}  ·  added {TimeFormat.Date(item.AddedAt)}",
            CoverageLine =
                present.Count > 0  ? $"on in {on} of {present.Count}"
                : !isDefault       ? "in no instance"
                : Packs.Count == 0 ? "no instances yet"
                : reach == 0       ? "no instance ticked"
                :                    $"due in {reach} at launch",
            CoverageTip = (present.Count == 0
                              ? "No instance holds a copy of this yet. "
                              : $"In {present.Count} of your {Packs.Count} instance(s), switched on in {on}. ")
                        + (isDefault
                            ? $"It is on, so {reach} instance(s) are due a copy. Each one takes its "
                              + "own the next time it starts, or use \"Place everything that is on\" "
                              + "on this row's menu to do it now."
                            : "It is off, so nothing places it for you."),
            Tooltip = string.Join("\n", tooltip),
            IsDefault = isDefault,
            HasOwnCopy = shadowing.Count > 0,
            OwnCopyTip = shadowing.Count == 0
                ? ""
                : $"{string.Join(", ", shadowing.Select(s => s.Pack.Name))} has its own copy of "
                  + $"{item.FileName}; the shared one is not in use there. The launch overlay never "
                  + "overwrites, so that copy is the one the game loads.",
            FolderLabel = folder ?? "",
            FolderTip = folder is null ? "" : $"Filed under {folder}",
            IsLocalOnly = item.KeepLocal,
            LocalTip = "Kept on this machine: never uploaded when a shared instance syncs, so nobody "
                     + "else on that instance gets it.",
            OffHere = scope is not null && (excludedHere || (here is not null && !here.Info.Enabled)),
            OffHereTip = scope is null
                ? ""
                : excludedHere
                    ? $"{scope.Name} is unticked on this pack's own page, so it is left alone there."
                    : $"It is in {scope.Name} but not switched on, so the game is not loading it.",
            FormatLabel = format is int pf ? $"pack_format {pf}" : "",
            FormatTip = format is int pf2
                ? ResourcePackFormats.Describe(pf2)
                  + (advisory is { Length: > 0 } ? "\n\n" + advisory : "")
                  + "\n\nAdvisory only. The launcher never refuses a pack over this, because the table "
                  + "it comes from goes out of date every time Mojang changes the asset layout."
                : "",
            ToggleOn = isDefault,
            CanToggle = true,
            ToggleTip = isDefault
                ? $"Stop handing {item.DisplayName} out. Copies already in your instances stay where "
                  + "they are."
                : $"Hand {item.DisplayName} to every compatible instance, and switch it on there.",
            CanOpen = true,
            Icon = meta.Icon
        };
    }

    private ContentLibraryRowState InstanceState(RpInstalled installed, RpModel model)
    {
        var info = installed.Info;
        var meta = installed.Meta;
        var folder = FolderOf(info.Key);
        model.Facts[info.Key] = new ContentLibraryFacts(1, info.SizeBytes, info.LastModified);
        var advisory = ResourcePackFormats.Advisory(meta.PackFormat, installed.Pack.MinecraftVersion);

        var tooltip = new List<string> { info.DisplayName, info.FileName };
        tooltip.Add(info.Enabled
            ? $"On in {installed.Pack.Name} · #{info.Priority} in its stack. #1 is the pack that wins"
            : $"Off in {installed.Pack.Name}: the game is not loading it");
        tooltip.Add("Only in this instance so far. Switch it on here and every compatible instance gets it.");
        if (meta.PackFormat is int f) tooltip.Add(ResourcePackFormats.Describe(f));
        if (advisory is { Length: > 0 }) tooltip.Add(advisory);
        if (meta.Description is { Length: > 0 } description) tooltip.Add(description.ReplaceLineEndings(" "));

        return new ContentLibraryRowState
        {
            Key = info.Key,
            DisplayName = info.DisplayName,
            Item = null,
            PackId = info.SourcePackId,
            Path = info.FilePath,
            MetaLine = $"{info.FileName}  ·  {SizeLabel(info.SizeBytes)}  ·  only in {installed.Pack.Name}"
                     + $"  ·  changed {TimeFormat.Date(info.LastModified)}",
            CoverageLine = "in 1 instance",
            CoverageTip = $"Only in {installed.Pack.Name}"
                        + (info.Enabled ? $", switched on at #{info.Priority} in its stack." : ", switched off."),
            Tooltip = string.Join("\n", tooltip),
            FolderLabel = folder ?? "",
            FolderTip = folder is null ? "" : $"Filed under {folder}",
            IsLocalOnly = info.IsLocal,
            LocalTip = $"In {installed.Pack.Name}'s unsynced local/ folder, so nobody else on that "
                     + "instance gets it.",
            OffHere = !info.Enabled,
            OffHereTip = $"Not switched on in {installed.Pack.Name}.",
            FormatLabel = meta.PackFormat is int pf ? $"pack_format {pf}" : "",
            FormatTip = meta.PackFormat is int pf2
                ? ResourcePackFormats.Describe(pf2) + (advisory is { Length: > 0 } ? "\n\n" + advisory : "")
                : "",
            ToggleOn = false,
            CanToggle = true,
            ToggleTip = $"Hand {info.DisplayName} to every compatible instance. The launcher takes its "
                      + $"own copy so it has something to place; {installed.Pack.Name} keeps the file it has.",
            CanOpen = true,
            Icon = meta.Icon
        };
    }

    private static ResourcePackMeta MetaFor(LibraryItem item, List<RpInstalled> present)
    {
        try
        {
            var own = ResourcePackService.ReadMeta(item.Path, item.IsFolder);
            if (own.HasAnything) return own;
        }
        catch (Exception ex) { AppLog.LogError(nameof(ResourcePacksPage), ex); }
        return present.Count > 0 ? present[0].Meta : ResourcePackMeta.Empty;
    }

    // ── row callbacks ────────────────────────────────────────────────────────

    /// <summary>Clicking a row opens the pack's own page. An always-on pack has no page, so it is shown
    /// in its folder.</summary>
    protected override void OpenRow(ContentLibraryRow row)
    {
        if (_model.AlwaysOn.Any(a => a.Key == row.Key)) { Reveal(row, null); return; }
        if (row.Item is { } item)
        {
            MainWindow.Current.Navigate(new ContentLibraryDetailPage(LibraryKind.ResourcePack, item));
            return;
        }
        if (FirstInstalled(row) is { } installed)
        {
            MainWindow.Current.Navigate(new ContentLibraryDetailPage(LibraryKind.ResourcePack, row.DisplayName,
                installed.Info.Key, installed.Info.FilePath, installed.Pack.Name));
            return;
        }
        Reveal(row, null);
    }

    private RpInstalled? FirstInstalled(ContentLibraryRow row)
    {
        if (row.Item is null)
            return _model.Installed.FirstOrDefault(i => i.Info.Key == row.Key);

        var scope = ScopePackId;
        return _model.Installed
            .Where(i => string.Equals(i.Info.FileName, row.Item.FileName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => scope is Guid id && i.Pack.Id == id)
            .FirstOrDefault(i => SameFile(row.Item.Path, i.Info.FilePath));
    }

    /// <summary>The row's switch: whether this pack goes to every compatible instance. A row with no
    /// library copy is promoted first.</summary>
    protected override async Task ToggleRowAsync(ContentLibraryRow row, bool wanted)
    {
        try
        {
            if (row.RowClass == ContentLibraryRowClass.Library) { await SetDefaultAsync(row, wanted); return; }

            if (!wanted) return;
            if (await PromoteAsync(row) is not { } item) return;
            if (RowFor(item.Key) is { } promoted) await SetDefaultAsync(promoted, true);
        }
        catch (Exception ex) { Fail("That pack could not be switched.", ex); }
    }

    private async Task SetDefaultAsync(ContentLibraryRow row, bool wanted)
    {
        try
        {
            if (row.Item is not { } item) return;

            var policy = App.State.Library.GetDefaults(item.Key);
            policy.Enabled = wanted;
            if (wanted) policy.Activate = true;

            // Placed packs stay on this machine unless the user says otherwise: resourcepacks/ is a
            // synced folder, so otherwise one switch would push a personal pack to everyone.
            var keepLocal = policy.KeepLocal || wanted;
            policy.KeepLocal = keepLocal;
            App.State.Library.SetDefaults(item.Key, policy);
            if (keepLocal) App.State.Library.SetKeepLocal(item.Key, true);

            await LoadAsync(force: true);
            Note(wanted
                ? $"{row.DisplayName} is on: every compatible instance gets it, kept on this machine. "
                  + (FirstInstalled(row) is null
                      ? "Each one takes a copy the next time it starts."
                      : "Copies already in your instances stay as they are.")
                : $"{row.DisplayName} is off. Copies already in your instances stay where they are.");
        }
        catch (Exception ex) { Fail("That pack could not be switched.", ex); }
    }

    private async Task SetEnabledAsync(RpInstalled installed, bool wanted)
    {
        if (!await ConfirmStackWriteAsync(installed.Pack)) return;

        var info = installed.Info;
        App.State.ResourcePacks.SetEnabled(info.SourcePackId, info.SourcePackName, info.FileName,
            wanted, installed.Pack.MinecraftVersion);

        await LoadAsync(force: true);
        Note(wanted
            ? $"{info.DisplayName} is on, at the top of {info.SourcePackName}'s stack."
            : $"{info.DisplayName} is off in {info.SourcePackName}.");
    }

    /// <summary>Minecraft rewrites options.txt when it closes, so a change made under a running
    /// instance is thrown away.</summary>
    private static async Task<bool> ConfirmStackWriteAsync(PackSummary pack)
    {
        if (!App.State.Instances.IsBusy(pack.Id)) return true;
        return await MainWindow.Current.ConfirmAsync("Minecraft Is Running",
            $"{pack.Name} is open. Minecraft rewrites options.txt when it closes, so this change would "
            + "be lost. Do it anyway?",
            "Do It Anyway", "Cancel", danger: true);
    }

    // ── the row menu ─────────────────────────────────────────────────────────

    private const int IcDefault = 0xE73E, IcOn = 0xE768, IcRename = 0xE8AC, IcFile = 0xE8A5;
    private const int IcReveal = 0xE838, IcShare = 0xE72D, IcCopy = 0xE8C8, IcLocal = 0xE8D7;
    private const int IcDelete = 0xE74D, IcMore = 0xE712, IcApply = 0xE895, IcAlways = 0xE718, IcOrder = 0xE8CB;

    private MenuFlyout BuildAlwaysOnMenu(ContentLibraryRow row, RpAlwaysOn always)
    {
        var entry = always.Entry;
        var menu = NewMenu(row.DisplayName, $"{entry.AlwaysOnLabel} in {always.Pack.Name}");
        menu.Items.Add(Item("Move to Resource Packs (Switched On There)",
            () => _ = AlwaysOnWriteAsync(always, () =>
            {
                var name = App.State.GlobalPacks.MoveToResourcePacks(always.Pack.Id, always.Pack.Name,
                    always.Pack.MinecraftVersion, entry);
                return $"{name} is in {always.Pack.Name}'s resourcepacks/ now, switched on at the top.";
            }), IcOn));
        if (entry.Folder.CanOrder)
        {
            var sameFolder = _model.AlwaysOn
                .Where(a => a.Pack.Id == always.Pack.Id && a.Entry.Folder.RelativeDir == entry.Folder.RelativeDir)
                .Select(a => a.Entry)
                .ToList();
            menu.Items.Add(Item($"Move Up in {entry.Folder.ModName}'s Order",
                () => _ = AlwaysOnWriteAsync(always, () =>
                {
                    App.State.GlobalPacks.Move(always.Pack.Id, always.Pack.Name, entry, sameFolder, -1);
                    return $"Moved {entry.DisplayName} up.";
                }), IcOrder));
            menu.Items.Add(Item($"Move Down in {entry.Folder.ModName}'s Order",
                () => _ = AlwaysOnWriteAsync(always, () =>
                {
                    App.State.GlobalPacks.Move(always.Pack.Id, always.Pack.Name, entry, sameFolder, +1);
                    return $"Moved {entry.DisplayName} down.";
                }), IcOrder));
        }
        menu.Items.Add(BuildFolderMenu(row));
        menu.Items.Add(Item("Show in Folder", () => Reveal(row, null), IcReveal));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item($"Delete from {always.Pack.Name}...", () => _ = DeleteAlwaysOnAsync(always), IcDelete));
        return menu;
    }

    private async Task AlwaysOnWriteAsync(RpAlwaysOn always, Func<string> work)
    {
        try
        {
            var message = await Task.Run(work);
            ScanCaches.InvalidatePack(always.Pack.Id, ScanScope.ResourcePacks);
            await ReloadThenSayAsync(message);
        }
        catch (GlobalPackRefusedException refused) { Fail(refused.Message); }
        catch (Exception ex) { Fail("That didn't work.", ex); }
    }

    private async Task DeleteAlwaysOnAsync(RpAlwaysOn always)
    {
        var entry = always.Entry;
        if (!await MainWindow.Current.ConfirmAsync("Delete This Pack?",
                $"{entry.FileName} will be deleted from {entry.Folder.RelativeDir}/ in {always.Pack.Name}, and "
                + $"{entry.Folder.LoadedByLabel} stops loading it. This can't be undone.",
                "Delete", danger: true))
            return;
        await AlwaysOnWriteAsync(always, () =>
        {
            App.State.GlobalPacks.Remove(always.Pack.Id, always.Pack.Name, entry);
            return $"Deleted {entry.FileName}.";
        });
    }

    private async Task MakeAlwaysOnAsync(RpInstalled installed, GlobalPackFolder target)
    {
        try
        {
            await Task.Run(() => App.State.GlobalPacks.MoveFromResourcePacks(
                installed.Pack.Id, installed.Pack.Name, installed.Info, target));
            ScanCaches.InvalidatePack(installed.Pack.Id, ScanScope.ResourcePacks);
            await ReloadThenSayAsync($"{installed.Info.DisplayName} is always on in {installed.Pack.Name} now, "
                                     + $"loaded by {target.LoadedByLabel}.");
        }
        catch (GlobalPackRefusedException refused) { Fail(refused.Message); }
        catch (Exception ex) { Fail("That didn't work.", ex); }
    }

    /// <summary>The row's menu, built when it is opened: the short list on the "..." button, everything
    /// on right-click.</summary>
    protected override MenuFlyout? BuildRowMenu(ContentLibraryRow row, bool full)
    {
        if (_model.AlwaysOn.FirstOrDefault(a => a.Key == row.Key) is { } always)
            return BuildAlwaysOnMenu(row, always);

        var scope = ScopedPack();
        var installed = FirstInstalled(row);
        var menu = NewMenu(row.DisplayName,
            row.Item is null
                ? $"only in {installed?.Pack.Name ?? "one instance"}"
                : row.IsDefault
                    ? "on: every compatible instance gets it"
                    : "off: put in by hand");

        if (installed is not null || row.Item is not null)
            menu.Items.Add(Item("Open Pack Page", () => OpenRow(row), 0xE7C3));

        menu.Items.Add(Toggle("On Everywhere", row.IsDefault, () =>
        {
            _ = ToggleRowAsync(row, !row.IsDefault);
            return !row.IsDefault;
        }, IcDefault));

        // Per-instance on/off needs a single instance: the scope, or the row's own instance.
        if (installed is not null && (scope is null || installed.Pack.Id == scope.Id))
            menu.Items.Add(Item(
                installed.Info.Enabled
                    ? $"Turn Off in {installed.Pack.Name}"
                    : $"Turn On in {installed.Pack.Name}",
                () => _ = SetEnabledAsync(installed, !installed.Info.Enabled), IcOn));

        menu.Items.Add(BuildFolderMenu(row));

        if (!full)
        {
            if (row.Path is { Length: > 0 })
                menu.Items.Add(Item("Show in Folder", () => Reveal(row, null), IcReveal));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("More Options...",
                () => ShowInstead(menu, (Avalonia.Controls.Control?)menu.Target ?? this,
                    () => BuildRowMenu(row, full: true)!), IcMore));
            return menu;
        }

        // ── everything ──────────────────────────────────────────────────────
        if (installed is { Info.Enabled: true })
        {
            menu.Items.Add(Item("Move to Top of Stack", () => _ = MoveAsync(installed, toTop: true)));
            menu.Items.Add(Item("Move to Bottom of Stack", () => _ = MoveAsync(installed, toTop: false)));
        }
        if (installed is not null)
            menu.Items.Add(Item($"Load order is in {installed.Pack.Name}'s Resources tab", () =>
                Note($"{installed.Pack.Name}'s Resources tab holds its load order."), IcOrder,
                enabled: false));

        menu.Items.Add(new Separator());

        if (row.Item is { } libraryItem)
        {
            // The reconciler has no single-item mode, so this places every pack that is on.
            menu.Items.Add(Item("Place Everything That Is On", () => _ = ApplyOneAsync(row), IcApply,
                note: row.IsDefault ? null : "switched off", enabled: row.IsDefault));
            menu.Items.Add(BuildInstancesMenu(libraryItem));
            menu.Items.Add(Toggle("Keep on This Machine", libraryItem.KeepLocal, () =>
            {
                var wanted = !libraryItem.KeepLocal;
                App.State.Library.SetKeepLocal(libraryItem.Key, wanted);
                _ = ReloadThenSayAsync(wanted
                    ? $"{row.DisplayName} will never be uploaded from a shared instance."
                    : $"{row.DisplayName} will be uploaded with any shared instance it is in.");
                return wanted;
            }, IcLocal));
        }

        menu.Items.Add(Item("Rename...", () => _ = RenameRowAsync(row), IcRename, note: "F2"));
        if (installed is not null)
            menu.Items.Add(Item("Rename File on Disk...", () => _ = RenameFileAsync(installed), IcFile));
        if (installed is not null)
            menu.Items.Add(Item("Copy to Another Instance...", () => _ = CopyElsewhereAsync(row), IcCopy));
        if (installed is not null && _model.AlwaysOnTargets.GetValueOrDefault(installed.Pack.Id) is { } alwaysTarget)
            menu.Items.Add(Item($"Make Always On in {installed.Pack.Name} ({alwaysTarget.LoadedByLabel})",
                () => _ = MakeAlwaysOnAsync(installed, alwaysTarget), IcAlways));
        menu.Items.Add(Item("Show in Folder", () => Reveal(row, FirstInstalled(row)?.Info.FilePath), IcReveal));
        menu.Items.Add(Item("Copy Key", () => _ = CopyKeyAsync(row.Key)));

        menu.Items.Add(new Separator());
        if (row.Item is not null)
            menu.Items.Add(Item("Stop Handing This Out...", () => _ = RemoveFromLibraryAsync(row), IcDelete,
                danger: true));
        if (installed is not null)
            menu.Items.Add(Item($"Delete from {installed.Pack.Name}...",
                () => _ = DeleteFromInstanceAsync(installed), IcDelete, danger: true));

        return menu;
    }

    /// <summary>The per-instance submenu: who has it, who could, and what is in the way. A one-off "put
    /// it there now"; read from disk when the menu is built.</summary>
    private MenuItem BuildInstancesMenu(LibraryItem item)
    {
        var parent = Parent("Put It in...", IcShare);
        if (Packs.Count == 0)
        {
            parent.Items.Add(Item("(no instances)", () => { }, enabled: false));
            return parent;
        }

        List<LibraryTargetState> states;
        try { states = Packs.Select(p => App.State.Library.Inspect(item, p)).ToList(); }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ResourcePacksPage), ex);
            parent.Items.Add(Item("(those instances could not be read)", () => { }, enabled: false));
            return parent;
        }

        foreach (var state in states.OrderBy(s => s.PackName, StringComparer.CurrentCultureIgnoreCase))
        {
            var target = Packs.First(p => p.Id == state.PackId);
            var applied = state.Applied;
            parent.Items.Add(Toggle($"{state.PackName} - {state.StateLabel}", applied, () =>
            {
                _ = applied ? UnapplyAsync(item, [target]) : ApplyAsync(item, [target], replaceOwnCopy: false);
                applied = !applied;
                return applied;
            }));
        }

        parent.Items.Add(new Separator());
        parent.Items.Add(Item("Every Instance", () => _ = ApplyAsync(item, Packs, replaceOwnCopy: false)));
        if (states.Any(s => s.HasOwnCopy))
            parent.Items.Add(Item("Replace the Instances' Own Copies...", () => _ = ReplaceOwnAsync(item, states)));
        if (!item.IsFolder && states.Any(s => s.Diverged))
            parent.Items.Add(Item("Re-link the Instances That Drifted", () => _ = RelinkAsync(item, states)));
        return parent;
    }

    // ── row actions ──────────────────────────────────────────────────────────

    /// <summary>Gives the launcher its own copy of a pack that only exists in one instance, leaving that
    /// instance on the same file. Returns the new library item, or null.</summary>
    private async Task<LibraryItem?> PromoteAsync(ContentLibraryRow row)
    {
        try
        {
            var installed = FirstInstalled(row);
            if (installed is null) { Fail("That pack is no longer where it was. Try Refresh."); return null; }

            Begin(App.State.Library.SupportsHardLinks
                ? $"Turning on {installed.Info.DisplayName}..."
                : $"Turning on {installed.Info.DisplayName}, copying it because this drive cannot "
                  + "share one file between instances...");
            var result = await App.State.ContentDefaults.AddFromInstanceAsync(
                installed.Pack,
                [new ContentAddRequest(installed.Info.FilePath, LibraryKind.ResourcePack,
                    installed.Info.DisplayName, PackFormat: installed.Meta.PackFormat)],
                makeDefault: false, policyTemplate: null,
                new Progress<string>(Progress), ScanCts?.Token ?? default);

            await LoadAsync(force: true);
            if (result.Refused is { Length: > 0 } refused) { Fail(refused); return null; }
            Note(result.Summary());
            return result.Items.FirstOrDefault()?.Item;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) { Fail("That pack could not be switched on.", ex); return null; }
    }

    private async Task ApplyOneAsync(ContentLibraryRow row)
    {
        if (row.Item is null) return;
        try
        {
            Begin($"Placing everything that is on, {row.DisplayName} included...");
            var result = await App.State.ContentDefaults.ReconcileAllAsync(
                Packs, activate: true, new Progress<string>(Progress), ScanCts?.Token ?? default);
            await LoadAsync(force: true);
            Note(result.Summary());
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Fail("Those packs could not be placed.", ex); }
    }

    private async Task ApplyAsync(LibraryItem item, IReadOnlyList<PackSummary> targets, bool replaceOwnCopy)
    {
        try
        {
            Begin($"Putting {item.FileName} into {targets.Count} instance(s)...");
            var result = await App.State.Library.ApplyAsync([item], targets, replaceOwnCopy);
            await LoadAsync(force: true);
            Note(result.Summary());
        }
        catch (Exception ex) { Fail("That pack could not be shared.", ex); }
    }

    private async Task UnapplyAsync(LibraryItem item, IReadOnlyList<PackSummary> targets)
    {
        try
        {
            var result = await App.State.Library.UnapplyAsync([item], targets);
            await LoadAsync(force: true);
            Note(result.Summary());
        }
        catch (Exception ex) { Fail("That pack could not be taken out of the instance.", ex); }
    }

    private async Task ReplaceOwnAsync(LibraryItem item, List<LibraryTargetState> states)
    {
        var shadowed = states.Where(s => s.HasOwnCopy).Select(s => Packs.First(p => p.Id == s.PackId)).ToList();
        if (shadowed.Count == 0) return;

        if (!await MainWindow.Current.ConfirmAsync("Use the Shared Copy",
                $"{shadowed.Count} instance(s) have their own copy of {item.FileName}, and that copy is the "
                + "one the game loads.\n\nDelete those copies so the shared one is used instead? If other "
                + "people are on one of those instances, this removes the file for them too.",
                "Use the Shared Copy", "Cancel", danger: true))
            return;
        await ApplyAsync(item, shadowed, replaceOwnCopy: true);
    }

    private async Task RelinkAsync(LibraryItem item, List<LibraryTargetState> states)
    {
        var drifted = states.Where(s => s.Diverged).Select(s => Packs.First(p => p.Id == s.PackId)).ToList();
        if (drifted.Count == 0) return;
        try
        {
            var result = await App.State.Library.RelinkAsync(item, drifted);
            await LoadAsync(force: true);
            Note(result.Summary());
        }
        catch (Exception ex) { Fail("Those copies could not be re-linked.", ex); }
    }

    private async Task RemoveFromLibraryAsync(ContentLibraryRow row)
    {
        if (row.Item is not { } item) return;
        try
        {
            if (!await MainWindow.Current.ConfirmAsync("Stop Handing This Out",
                    $"Stop the launcher handing {item.DisplayName} to your instances?\n\n"
                    + $"The {item.AppliedTo.Count} instance(s) using it keep working. The file survives as "
                    + "long as any instance still holds it. Nothing will place it in a new instance again.",
                    "Stop Handing It Out", "Cancel", danger: true))
                return;

            await App.State.Library.RemoveAsync(item.Key);
            ForgetFolderMembership(item.Key);
            App.State.Settings.Save();
            await LoadAsync(force: true);
            Note($"{item.DisplayName} is no longer handed to your instances.");
        }
        catch (Exception ex) { Fail("That item could not be removed.", ex); }
    }

    private async Task MoveAsync(RpInstalled installed, bool toTop)
    {
        try
        {
            if (!installed.Info.Enabled) return;
            if (!await ConfirmStackWriteAsync(installed.Pack)) return;

            // A delta past either end is clamped by the service, so "very far" is how you say top.
            App.State.ResourcePacks.MoveInStack(installed.Info.SourcePackId, installed.Info.SourcePackName,
                installed.Info.FileName, toTop ? -9999 : 9999);
            await LoadAsync(force: true);
            Note(toTop
                ? $"{installed.Info.DisplayName} now overrides everything else in {installed.Pack.Name}."
                : $"{installed.Info.DisplayName} is now the first thing everything else overrides.");
        }
        catch (Exception ex) { Fail("That stack could not be rewritten.", ex); }
    }

    /// <summary>Renames the label the launcher shows. The file keeps its name.</summary>
    protected override async Task RenameRowAsync(ContentLibraryRow row)
    {
        try
        {
            var name = (await PromptAsync("Rename Resource Pack", "Display name", row.DisplayName))?.Trim();
            if (string.IsNullOrEmpty(name)) return;

            if (row.Item is { } item) App.State.Library.Rename(item.Key, name);
            else App.State.ResourcePacks.Rename(row.Key, name);
            await LoadAsync(force: true);
            Note($"Renamed to {name}.");
        }
        catch (Exception ex) { Fail("That pack could not be renamed.", ex); }
    }

    /// <summary>Renames the zip (or pack folder), carrying the launcher's entry and the instance's
    /// options.txt line with it.</summary>
    private async Task RenameFileAsync(RpInstalled installed)
    {
        try
        {
            var typed = await PromptAsync("Rename File on Disk", "File name", installed.Info.FileName);
            if (typed is null) return;

            var wanted = ResourcePackService.SanitizeFileName(typed, installed.Info.IsFolder);
            if (string.Equals(wanted, installed.Info.FileName, StringComparison.Ordinal)) return;
            if (!PathSafety.IsSafeFileName(wanted))
            {
                Fail($"'{wanted}' cannot be used as a file name.");
                return;
            }
            if (installed.Info.Enabled && !await ConfirmStackWriteAsync(installed.Pack)) return;

            var info = installed.Info;
            await Task.Run(() => App.State.ResourcePacks.RenameFileOnDisk(info, wanted));
            await LoadAsync(force: true);
            Note($"Renamed to {wanted}.");
        }
        catch (Exception ex) { Fail("That file could not be renamed.", ex); }
    }

    private async Task CopyElsewhereAsync(ContentLibraryRow row)
    {
        try
        {
            var path = row.Path ?? FirstInstalled(row)?.Info.FilePath;
            if (path is null) { Fail("That file is no longer there."); return; }

            var from = FirstInstalled(row)?.Pack.Id;
            var targets = Packs.Where(p => p.Id != from).ToList();
            if (targets.Count == 0) { Fail("There is no other instance to copy it into."); return; }

            var target = await PickInstanceAsync("Copy Resource Pack", row.DisplayName, targets, "Copy");
            if (target is null) return;
            await CopyIntoAsync(path, target);
        }
        catch (Exception ex) { Fail("That pack could not be copied.", ex); }
    }

    private async Task DeleteFromInstanceAsync(RpInstalled installed)
    {
        try
        {
            var info = installed.Info;
            var what = info.IsFolder ? "pack folder" : "zip";
            var extra = info.Enabled
                ? "\n\nIt is turned on, so it will be removed from that instance's stack too."
                : "";
            var fromLibrary = _model.Library.Any(i =>
                string.Equals(i.FileName, info.FileName, StringComparison.OrdinalIgnoreCase)
                && SameFile(i.Path, info.FilePath));
            if (fromLibrary)
                extra += "\n\nThis is the shared copy, linked in here. The pack itself stays and every "
                       + "other instance using it is unaffected.";

            if (!await MainWindow.Current.ConfirmAsync("Delete Resource Pack",
                    $"Permanently delete the {what} '{info.FileName}' from {info.SourcePackName}?{extra}",
                    "Delete", "Cancel", danger: true))
                return;

            await Task.Run(() => App.State.ResourcePacks.DeleteFromDisk(info));
            ForgetFolderMembership(info.Key);
            App.State.Settings.Save();
            await LoadAsync(force: true);
            Note($"Deleted {info.FileName} from {info.SourcePackName}.");
        }
        catch (Exception ex) { Fail("That pack could not be deleted.", ex); }
    }

    protected override async Task DeleteKeyAsync(ContentLibraryRow row)
    {
        if (row.Item is not null) await RemoveFromLibraryAsync(row);
        else if (FirstInstalled(row) is { } installed) await DeleteFromInstanceAsync(installed);
    }

    /// <summary>Copies a pack straight into one instance's resourcepacks folder.</summary>
    private async Task CopyIntoAsync(string source, PackSummary target)
    {
        Begin($"Copying into {target.Name}...");
        await Task.Run(() =>
        {
            var dir = RpFolder(target);
            var isFolder = Directory.Exists(source);
            var dest = BumpPath(dir, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar)), isFolder);
            if (isFolder) CopyDirectory(source, dest);
            else File.Copy(source, dest);
        });

        await LoadAsync(force: true);
        Note($"Copied the pack into {target.Name}. Turn it on from its row.");
    }

    private static string RpFolder(PackSummary p)
    {
        App.State.Packs.EnsurePackFolder(p.Id, p.Name, p.IsShared);
        var dir = Path.Combine(App.State.Packs.GameDir(p.Id, p.Name), "resourcepacks");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>A destination path that collides with nothing, for a zip or an unpacked pack folder.</summary>
    private static string BumpPath(string dir, string name, bool isFolder)
    {
        var clean = ResourcePackService.SanitizeFileName(Path.GetFileName(name), isFolder);
        var candidate = Path.Combine(dir, clean);
        var stem = isFolder ? clean : Path.GetFileNameWithoutExtension(clean);
        var suffix = isFolder ? "" : ".zip";

        var n = 2;
        while (File.Exists(candidate) || Directory.Exists(candidate))
            candidate = Path.Combine(dir, $"{stem}-{n++}{suffix}");
        return candidate;
    }

    private static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(source, dest, StringComparison.Ordinal));
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(source, dest, StringComparison.Ordinal), overwrite: true);
    }
}
