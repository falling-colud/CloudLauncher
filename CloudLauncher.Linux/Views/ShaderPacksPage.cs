using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.ContentLibraryUi;

namespace CloudLauncher.Views;

/// <summary>
/// Every shader pack on this PC, grouped into folders you make, each row with a selection circle: the
/// chosen pack is on by default in every compatible instance. A circle rather than a switch because an
/// instance has one shader slot, so choosing a pack unchooses the previous one, and clicking the chosen
/// pack again means no shader. Port of the Windows launcher's ShaderPacksView over
/// <see cref="ContentLibraryPage"/>.
/// </summary>
public sealed class ShaderPacksPage : ContentLibraryPage
{
    private ShaderModel _model = new();
    private readonly Border _loaderBanner = new() { IsVisible = false, Padding = new(12, 9), CornerRadius = new(4),
        BorderThickness = new(1) };
    private readonly TextBlock _loaderText = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center };
    private Guid? _loaderPackId;

    public ShaderPacksPage()
    {
        Build();

        // Shown when an instance has no Iris, Oculus or OptiFine: turning a shader on there changes
        // nothing in game and the game gives no hint, so the page says so.
        Res(_loaderBanner, Border.BackgroundProperty, "Surface2Brush");
        Res(_loaderBanner, Border.BorderBrushProperty, "WarningBrush");
        var icon = new TextBlock { Text = "", FontSize = 14, Margin = new(0, 0, 10, 0), Classes = { "icon" } };
        Res(icon, TextBlock.ForegroundProperty, "WarningBrush");
        _loaderText.Classes.Add("caption");
        var open = new Button { Content = "Open Mods", Padding = new(12, 4), Margin = new(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(open, "Open that instance's mods so you can install Iris (or Oculus on Forge)");
        open.Click += OnOpenModsForLoader;
        var dock = new DockPanel();
        DockPanel.SetDock(open, Dock.Right);
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(open);
        dock.Children.Add(icon);
        dock.Children.Add(_loaderText);
        _loaderBanner.Child = dock;
        BannerSlot.Content = _loaderBanner;
    }

    public override ShellNav Nav => ShellNav.Shaders;

    // ── what this kind says ──────────────────────────────────────────────────

    protected override string LogName => nameof(ShaderPacksPage);
    protected override string Title => "Shaders";
    protected override string Subtitle =>
        "Every shader pack on this PC, across all your instances. File them into folders, and choose the one you want everywhere.";
    protected override string Noun => "shader pack";
    protected override string CountNoun => "shader pack(s)";
    protected override string FilterPlaceholder => "Filter Shaders";
    protected override string ImportTip =>
        "Bring a shader zip in. You can also drop a zip or an unpacked shader folder onto this page.";
    protected override string RefreshTip => "Re-read every instance's shaderpacks folder and your own packs (F5)";
    protected override string LoadingLine => "Reading the shaderpacks folder in each instance.";
    protected override string EmptyTitle => "No shader packs yet";
    protected override string EmptyBody =>
        "Import a shader zip you already have, or find one in the store. Anything an instance already has shows up here too, and one click is all it takes to have it handed to every compatible instance. A shader pack needs Iris (or Oculus on Forge) in the instance to do anything at all.";
    protected override string FilteredBody =>
        "Every shader pack is still there. The search, folder or instance filter is hiding them.";
    protected override string ReadFailed => "Your shader packs could not be read.";
    protected override string OfflineNote => "The server is not answering. The shader packs themselves are on this PC.";
    protected override string StaleLead => "Showing shaders for your last known instances";
    protected override string FolderEmptyBody =>
        "Right-click a shader pack on the All chip and pick 'Add to Folder' to file it here. Nothing moves on disk: a folder is a saved view.";
    protected override ImportContentKind? ImportKind => ImportContentKind.ShaderPack;
    protected override LibraryKind Kind => LibraryKind.ShaderPack;
    protected override ContentLibraryControl RowControl => ContentLibraryControl.Choice;
    protected override string SortLabel => "Sort Shader Packs";
    protected override IReadOnlyList<(string Label, string Tag)> SortModes { get; } =
    [
        ("Recently Added", "RecentlyAdded"), ("Name", "Name"), ("Size", "Size"), ("Instances Using It", "Instance")
    ];

    protected override string SortTag
    {
        get => App.State.Settings.ShaderSortMode.ToString();
        set
        {
            if (Enum.TryParse<ShaderSortMode>(value, out var parsed)) App.State.Settings.ShaderSortMode = parsed;
        }
    }

    protected override Dictionary<string, List<string>> FolderMap => App.State.Settings.ShaderFolders;
    protected override void CreateFolderInSettings(string name) => App.State.Settings.CreateShaderFolder(name);
    protected override void AddToFolderInSettings(string folder, string key) =>
        App.State.Settings.AddShaderToFolder(folder, key);
    protected override bool RenameFolderInSettings(string oldName, string newName) =>
        App.State.Settings.RenameShaderFolder(oldName, newName);
    protected override void DeleteFolderInSettings(string name) => App.State.Settings.DeleteShaderFolder(name);

    protected override (string Label, string Url)[] StoreSites =>
    [
        ("Modrinth", "https://modrinth.com/shaders"),
        ("CurseForge", "https://www.curseforge.com/minecraft/shaders")
    ];

    protected override bool OpenStoreBrowser()
    {
        MainWindow.Current.Navigate(new ShaderBrowserPage(Packs, ScopedPack()?.Id ?? SoleInstance()?.Id));
        return true;
    }

    protected override bool IsDroppable(string path) =>
        Directory.Exists(path)
        || (File.Exists(path) && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

    protected override string FolderMenuLabel(string instanceName) => $"Shader Packs in {instanceName}";

    protected override string OpenFolderTip(PackSummary? pack) =>
        pack is null
            ? "Open an instance's shaderpacks folder: pick which one"
            : $"Open {pack.Name}'s shaderpacks folder";

    protected override void OpenFolderOf(PackSummary pack)
    {
        var dir = App.State.Shaders.FolderFor(pack.Id);
        Directory.CreateDirectory(dir);
        if (!SafeLaunch.OpenFolder(dir)) Fail("That folder could not be opened.");
    }

    // ── the model ────────────────────────────────────────────────────────────

    private sealed class ShaderModel
    {
        public List<LibraryItem> Library { get; init; } = [];
        public List<ShaderInstalled> Installed { get; init; } = [];
        public Dictionary<Guid, InstanceContentOverrides> Overrides { get; init; } = new();
        /// <summary>Which shader loader each instance has. A missing instance means unknown, not "no
        /// loader".</summary>
        public Dictionary<Guid, ShaderLoader> Loaders { get; init; } = new();
        /// <summary>The pack each instance is set to load (from the loader's config), or null.</summary>
        public Dictionary<Guid, string?> Active { get; init; } = new();
        public Dictionary<string, ContentLibraryFacts> Facts { get; } = new(StringComparer.Ordinal);
        public int Failed { get; init; }
    }

    private sealed record ShaderInstalled(PackSummary Pack, ShaderPackInfo Info);

    protected override void ModelFailedCount(out int failed) => failed = _model.Failed;

    // ── the scan ─────────────────────────────────────────────────────────────

    protected override List<ContentLibraryRow> Scan(CancellationToken ct)
    {
        var packs = Packs.ToList();
        var library = SafeLibraryScan();
        var installed = new List<ShaderInstalled>();
        var loaders = new Dictionary<Guid, ShaderLoader>();
        var active = new Dictionary<Guid, string?>();
        var failed = 0;

        foreach (var pack in packs)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                loaders[pack.Id] = App.State.Shaders.DetectLoader(pack.Id, pack.Name);
                // From the loader's config, not the rows: the config may name a pack that has since
                // been deleted, and the page has to show that.
                active[pack.Id] = App.State.Shaders.ActiveShader(pack.Id, pack.Name);
                foreach (var info in App.State.Shaders.ScanPack(pack.Id, pack.Name))
                    installed.Add(new ShaderInstalled(pack, info));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // A never-launched instance has no shaderpacks folder. Count a failure only when the
                // folder exists and could not be read.
                AppLog.LogError(LogName, ex);
                if (HasShaderFolder(pack)) failed++;
            }
        }

        var model = new ShaderModel
        {
            Library = library,
            Installed = installed,
            Overrides = LoadOverrides(packs),
            Loaders = loaders,
            Active = active,
            Failed = failed
        };

        ct.ThrowIfCancellationRequested();
        _model = model;
        var rows = BuildRows(model);
        Facts = model.Facts;
        return rows;
    }

    private static bool HasShaderFolder(PackSummary pack)
    {
        try
        {
            return RootFingerprint.Shallow(App.State.Shaders.FolderFor(pack.Id)).Exists
                   || RootFingerprint.Shallow(App.State.Shaders.LocalFolderFor(pack.Id)).Exists;
        }
        catch { return false; }
    }

    private static List<LibraryItem> SafeLibraryScan()
    {
        try { return App.State.Library.Scan(LibraryKind.ShaderPack); }
        catch (Exception ex) { AppLog.LogError(nameof(ShaderPacksPage), ex); return []; }
    }

    private static Dictionary<Guid, InstanceContentOverrides> LoadOverrides(IReadOnlyList<PackSummary> packs)
    {
        var map = new Dictionary<Guid, InstanceContentOverrides>();
        foreach (var pack in packs)
        {
            try { map[pack.Id] = App.State.ContentDefaults.OverridesFor(pack.Id); }
            catch (Exception ex) { AppLog.LogError(nameof(ShaderPacksPage), ex); }
        }
        return map;
    }

    // ── building the rows ────────────────────────────────────────────────────

    private List<ContentLibraryRow> BuildRows(ShaderModel model)
    {
        var rows = new List<ContentLibraryRow>();
        var folded = new HashSet<string>(StringComparer.Ordinal);
        var scope = ScopedPack();

        foreach (var item in model.Library)
        {
            var present = new List<ShaderInstalled>();
            var shadowing = new List<ShaderInstalled>();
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

        // Instances' own un-libraried packs: one row per instance and file.
        foreach (var installed in model.Installed)
        {
            if (scope is not null && installed.Pack.Id != scope.Id) continue;
            if (folded.Contains(installed.Info.Key)) continue;
            rows.Add(new ContentLibraryRow(InstanceState(installed, model)));
        }

        return rows;
    }

    private static bool SameFile(string libraryPath, string instancePath)
    {
        try { return PackFolderService.EntriesReferToSameContent(libraryPath, instancePath); }
        catch (Exception ex) { AppLog.LogError(nameof(ShaderPacksPage), ex); return false; }
    }

    private ContentLibraryRowState LibraryState(
        LibraryItem item, List<ShaderInstalled> present, List<ShaderInstalled> shadowing,
        ShaderModel model, PackSummary? scope)
    {
        var chosen = item.Defaults is { Enabled: true };

        var loaded = present.Count(p => LoadsThis(model, p.Pack.Id, item.FileName));
        var blind = present.Count(p => IsBlind(model, p.Pack.Id));
        var reach = ContentLibraryPlacement.Reach(item, Packs, model.Overrides, p => LoaderOf(model, p));

        var here = scope is null ? null : present.FirstOrDefault(p => p.Pack.Id == scope.Id);
        var excludedHere = scope is not null && chosen
                           && !ContentLibraryPlacement.GoesInto(item, scope,
                                   model.Overrides.GetValueOrDefault(scope.Id), LoaderOf(model, scope));
        var loadedHere = scope is not null && LoadsThis(model, scope.Id, item.FileName);
        var otherHere = scope is null ? null : model.Active.GetValueOrDefault(scope.Id);

        // With a scope: does that instance lack a loader? Without: do any instances holding this pack?
        var loaderMissing = scope is not null ? IsBlind(model, scope.Id) : blind > 0;
        var blindNames = present.Where(p => IsBlind(model, p.Pack.Id)).Select(p => p.Pack.Name).ToList();

        model.Facts[item.Key] = new ContentLibraryFacts(present.Count, item.SizeBytes, item.LastModified);

        var folder = FolderOf(item.Key);
        var tooltip = new List<string> { item.DisplayName, item.FileName };
        tooltip.Add(chosen
            ? $"The shader pack you want everywhere: {reach} of your {Packs.Count} instance(s) get it "
              + "and load it. Open its page to narrow that."
            : "Off: nothing places it anywhere until you choose it or put it into an instance "
              + "yourself.");
        tooltip.Add(present.Count == 0
            ? chosen
                ? "No instance holds a copy yet. Each one takes its own the next time it starts."
                : "Not in any instance yet."
            : $"In {present.Count} instance(s), loaded by {loaded}: "
              + string.Join(", ", present.Select(p => LoadsThis(model, p.Pack.Id, item.FileName)
                  ? $"{p.Pack.Name} (loading it)"
                  : $"{p.Pack.Name} (present)")));
        if (shadowing.Count > 0)
            tooltip.Add($"{string.Join(", ", shadowing.Select(s => s.Pack.Name))} "
                      + "has its own file of that name, which wins at launch.");
        if (blindNames.Count > 0)
            tooltip.Add($"{string.Join(", ", blindNames)} cannot load a shader pack at all (no Iris, "
                      + "Oculus or OptiFine), so this file does nothing there.");

        return new ContentLibraryRowState
        {
            Key = item.Key,
            DisplayName = item.DisplayName,
            Item = item,
            Path = item.Path,
            MetaLine = $"{item.FileName}  ·  {item.SizeLabel}  ·  added {TimeFormat.Date(item.AddedAt)}",
            CoverageLine =
                present.Count > 0  ? $"loaded in {loaded} of {present.Count}"
                : !chosen          ? "in no instance"
                : Packs.Count == 0 ? "no instances yet"
                : reach == 0       ? "no instance ticked"
                :                    $"due in {reach} at launch",
            CoverageTip = (present.Count == 0
                              ? "No instance holds a copy of this yet. "
                              : $"In {present.Count} of your {Packs.Count} instance(s); {loaded} of them "
                                + "are set to load it. An instance can hold a dozen shader packs and "
                                + "load exactly one. ")
                        + (chosen
                            ? $"It is the one you chose, so {reach} instance(s) are due it. Each one "
                              + "takes its copy the next time it starts, or use \"Place everything that "
                              + "is on\" on this row's menu to do it now."
                            : "It is not chosen, so nothing places it for you."),
            Tooltip = string.Join("\n", tooltip),
            IsDefault = chosen,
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
            OffHere = scope is not null && (excludedHere || (here is not null && !loadedHere)),
            OffHereTip = scope is null
                ? ""
                : excludedHere
                    ? $"{scope.Name} is unticked on this pack's own page, so it is left alone there."
                    : otherHere is { Length: > 0 } other
                        ? $"It is in {scope.Name}, but {scope.Name} is set to load "
                          + $"{ShaderPackService.PrettyName(other)} instead."
                        : $"It is in {scope.Name}, but {scope.Name} is not loading any shader pack.",
            NeedsLoader = loaderMissing,
            LoaderLabel = "NEEDS IRIS",
            LoaderTip = scope is not null
                ? $"{scope.Name} has no Iris, Oculus or OptiFine, so a shader pack there does nothing "
                  + "at all. The game just renders vanilla and never says why."
                : blindNames.Count > 0
                    ? $"{string.Join(", ", blindNames)} cannot load a shader pack. Install Iris "
                      + "(Fabric/NeoForge) or Oculus (Forge) there first."
                    : "",
            ToggleOn = chosen,
            CanToggle = true,
            ToggleTip = chosen
                ? $"{item.DisplayName} is the shader you want everywhere. Click to stop offering any "
                  + "shader. The copies already in your instances stay where they are."
                : $"Make {item.DisplayName} the shader every compatible instance gets and loads. "
                  + "Whichever pack holds that now gives it up, because an instance loads one.",
            CanOpen = true
        };
    }

    private ContentLibraryRowState InstanceState(ShaderInstalled installed, ShaderModel model)
    {
        var info = installed.Info;
        var pack = installed.Pack;
        var loadsIt = LoadsThis(model, pack.Id, info.FileName);
        var blind = IsBlind(model, pack.Id);
        var folder = FolderOf(info.Key);

        model.Facts[info.Key] = new ContentLibraryFacts(1, info.SizeBytes, SafeStamp(info.LastModified));

        var tooltip = new List<string> { info.DisplayName, info.FileName, info.FilePath };
        tooltip.Add(loadsIt
            ? $"{pack.Name} is set to load this one."
            : $"In {pack.Name}'s folder, but {pack.Name} is not loading it.");
        tooltip.Add("Only in this instance so far. Choose it and every compatible instance gets the "
                  + "file and loads it.");
        if (info.ProvenanceLabel is { Length: > 0 } provenance) tooltip.Add(provenance);
        if (info.HasSettings) tooltip.Add("Has tuned Iris settings, which travel with it when you copy it.");
        if (blind) tooltip.Add($"{pack.Name} has no Iris, Oculus or OptiFine, so this does nothing there.");

        return new ContentLibraryRowState
        {
            Key = info.Key,
            DisplayName = info.DisplayName,
            Item = null,
            PackId = info.SourcePackId,
            Path = info.FilePath,
            MetaLine = $"{info.FileName}  ·  {info.SizeLabel}  ·  only in {pack.Name}"
                     + $"  ·  changed {ModifiedLabel(info.LastModified)}",
            CoverageLine = loadsIt ? "loading it" : "not loading it",
            CoverageTip = loadsIt
                ? $"{pack.Name}'s shader config names this pack, so it is the one the game loads."
                : $"In {pack.Name}'s shaderpacks folder but not in its shader config, so the game "
                  + "is not loading it.",
            Tooltip = string.Join("\n", tooltip),
            FolderLabel = folder ?? "",
            FolderTip = folder is null ? "" : $"Filed under {folder}",
            IsLocalOnly = info.IsLocal,
            LocalTip = $"In {pack.Name}'s unsynced local/ folder, so nobody else on that instance gets it.",
            OffHere = !loadsIt,
            OffHereTip = $"Not the shader {pack.Name} loads.",
            NeedsLoader = blind,
            LoaderLabel = "NEEDS IRIS",
            LoaderTip = $"{pack.Name} has no Iris, Oculus or OptiFine, so this pack does nothing there "
                      + "at all. The game just renders vanilla and never says why.",
            FormatLabel = info.HasSettings ? "TUNED" : "",
            FormatTip = info.HasSettings
                ? "Iris keeps this pack's tuned options beside it as a .txt, and they travel with the "
                  + "pack when you copy it into another instance."
                : "",
            ToggleOn = false,
            CanToggle = true,
            ToggleTip = $"Make {info.DisplayName} the shader every compatible instance gets and "
                      + $"loads. {pack.Name} keeps the file it has.",
            CanOpen = true
        };
    }

    private static bool LoadsThis(ShaderModel model, Guid packId, string fileName) =>
        model.Active.TryGetValue(packId, out var active)
        && active is { Length: > 0 }
        && string.Equals(active, fileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>True only when the scan found that nothing in that instance can load a shader. An
    /// instance missing from the map is unknown, which doesn't count.</summary>
    private static bool IsBlind(ShaderModel model, Guid packId) =>
        model.Loaders.TryGetValue(packId, out var loader) && loader == ShaderLoader.None;

    private static ShaderLoader LoaderOf(ShaderModel model, PackSummary pack) =>
        model.Loaders.TryGetValue(pack.Id, out var known) ? known : ShaderLoader.Iris;

    private static DateTimeOffset SafeStamp(DateTime local) =>
        local == default ? DateTimeOffset.MinValue : TimeFormat.FromLocal(local);

    private static string ModifiedLabel(DateTime local) =>
        local == default ? "date unknown" : TimeFormat.Date(TimeFormat.FromLocal(local));

    // ── the loader banner ────────────────────────────────────────────────────

    /// <summary>Warns when an instance can't load shader packs at all. Scoped, it is about that
    /// instance; on "All Instances" it names the first instance holding packs with no loader.</summary>
    protected override void OnFilteredChanged()
    {
        if (_model.Loaders.Count == 0)
        {
            _loaderBanner.IsVisible = false;
            _loaderPackId = null;
            return;
        }

        if (_model.Loaders.Values.All(l => l == ShaderLoader.None))
        {
            _loaderPackId = ScopedPack()?.Id ?? _model.Loaders.Keys.First();
            _loaderText.Text =
                "No instance can load a shader pack yet: none of them has Iris, Oculus or OptiFine. "
                + "Whatever you choose here is stored and will do nothing in game until one of them "
                + "does. The launcher never switches a shader on where nothing can read it.";
            _loaderBanner.IsVisible = true;
            return;
        }

        Guid? blind = null;
        if (ScopedPack() is { } scope)
        {
            if (IsBlind(_model, scope.Id)) blind = scope.Id;
        }
        else
        {
            foreach (var candidate in _model.Installed.Select(i => i.Pack.Id).Distinct())
            {
                if (!IsBlind(_model, candidate)) continue;
                blind = candidate;
                break;
            }
        }

        if (blind is null)
        {
            _loaderBanner.IsVisible = false;
            _loaderPackId = null;
            return;
        }

        _loaderPackId = blind;
        _loaderText.Text =
            $"{NameOf(blind)} has no shader loader installed. A shader pack there does nothing until "
            + "Iris (Fabric/NeoForge) or Oculus (Forge) is added to its mods. Nothing is switched on "
            + "there, by you or by the launcher, until then.";
        _loaderBanner.IsVisible = true;
    }

    private async void OnOpenModsForLoader(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_loaderPackId is not Guid packId) return;
            var detail = await App.State.Api.GetPackAsync(packId);
            MainWindow.Current.Navigate(new ModBrowserPage(detail));
        }
        catch (Exception ex) { Fail("That instance's mods could not be opened.", ex); }
    }

    private string NameOf(Guid? packId) =>
        packId is null ? "that instance" : Packs.FirstOrDefault(p => p.Id == packId)?.Name ?? "that instance";

    // ── row callbacks ────────────────────────────────────────────────────────

    /// <summary>Clicking a row opens the pack's own page.</summary>
    protected override void OpenRow(ContentLibraryRow row)
    {
        if (row.Item is { } item)
        {
            MainWindow.Current.Navigate(new ContentLibraryDetailPage(LibraryKind.ShaderPack, item));
            return;
        }
        if (Installed(row) is { } installed)
        {
            MainWindow.Current.Navigate(new ContentLibraryDetailPage(LibraryKind.ShaderPack, row.DisplayName,
                installed.Info.Key, installed.Info.FilePath, installed.Pack.Name));
            return;
        }
        Reveal(row, null);
    }

    /// <summary>The instance copy behind a row: the row's own file, or the library item's copy in the
    /// scoped instance.</summary>
    private ShaderInstalled? Installed(ContentLibraryRow row)
    {
        if (row.Item is null)
            return _model.Installed.FirstOrDefault(i => i.Info.Key == row.Key);

        var scope = ScopePackId;
        return _model.Installed
            .Where(i => string.Equals(i.Info.FileName, row.Item.FileName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => scope is Guid id && i.Pack.Id == id)
            .FirstOrDefault(i => SameFile(row.Item.Path, i.Info.FilePath));
    }

    /// <summary>True when this file in this instance is the library's copy rather than the instance's
    /// own. Compares content, not names.</summary>
    private bool IsLibraryCopy(ShaderInstalled installed) =>
        _model.Library.Any(i =>
            string.Equals(i.FileName, installed.Info.FileName, StringComparison.OrdinalIgnoreCase)
            && SameFile(i.Path, installed.Info.FilePath));

    protected override async Task ToggleRowAsync(ContentLibraryRow row, bool wanted)
    {
        try
        {
            if (row.RowClass == ContentLibraryRowClass.Library) { await SetChosenAsync(row, wanted); return; }

            if (!wanted) return;
            if (await PromoteAsync(row) is not { } item) return;
            if (RowFor(item.Key) is { } promoted) await SetChosenAsync(promoted, true);
        }
        catch (Exception ex) { Fail("That shader pack could not be switched.", ex); }
    }

    /// <summary>Makes this the shader pack every compatible instance gets and loads, or stops offering
    /// one. An instance has one shader slot, so choosing a pack unchooses the previous one.</summary>
    private async Task SetChosenAsync(ContentLibraryRow row, bool wanted)
    {
        try
        {
            if (row.Item is not { } item) return;

            var previous = _model.Library.FirstOrDefault(i =>
                i.Defaults is { Enabled: true }
                && !string.Equals(i.Key, item.Key, StringComparison.Ordinal));

            if (wanted && previous is not null)
            {
                var off = App.State.Library.GetDefaults(previous.Key);
                off.Enabled = false;
                off.Activate = false;
                App.State.Library.SetDefaults(previous.Key, off);
            }

            var policy = App.State.Library.GetDefaults(item.Key);
            policy.Enabled = wanted;
            policy.Activate = wanted;

            // shaderpacks/ syncs on shared instances, and one click shouldn't push a personal pack to
            // every collaborator.
            var keepLocal = policy.KeepLocal || wanted;
            policy.KeepLocal = keepLocal;
            App.State.Library.SetDefaults(item.Key, policy);
            if (keepLocal) App.State.Library.SetKeepLocal(item.Key, true);

            await LoadAsync(force: true);
            Note(wanted
                ? $"{row.DisplayName} is the shader every compatible instance gets, kept on this machine"
                  + (previous is not null ? $". {previous.DisplayName} gave up the slot." : ".")
                  + (Installed(row) is null
                      ? " Each instance takes a copy the next time it starts."
                      : "")
                : "No shader pack is being handed out now. Copies already in your instances stay where "
                  + "they are, and each one carries on loading whatever it loads.");
        }
        catch (Exception ex) { Fail("That shader pack could not be switched.", ex); }
    }

    // ── the row menu ─────────────────────────────────────────────────────────

    private const int IcDefault = 0xE73E, IcOn = 0xE768, IcRename = 0xE8AC, IcReveal = 0xE838, IcShare = 0xE72D;
    private const int IcCopy = 0xE8C8, IcLocal = 0xE8D7, IcDelete = 0xE74D, IcMore = 0xE712, IcApply = 0xE895;
    private const int IcSettings = 0xE713;

    protected override MenuFlyout? BuildRowMenu(ContentLibraryRow row, bool full)
    {
        var scope = ScopedPack();
        var installed = Installed(row);
        var menu = NewMenu(row.DisplayName,
            row.Item is null
                ? $"only in {installed?.Pack.Name ?? "one instance"}"
                : row.IsDefault
                    ? "the shader every compatible instance gets"
                    : "off: put in by hand");

        if (installed is not null || row.Item is not null)
            menu.Items.Add(Item("Open Shader Page", () => OpenRow(row), 0xE7C3));

        menu.Items.Add(Toggle("The One I Want Everywhere", row.IsDefault, () =>
        {
            _ = ToggleRowAsync(row, !row.IsDefault);
            return !row.IsDefault;
        }, IcDefault));

        // The per-instance slot needs one instance: the scope, or the instance an un-libraried row
        // belongs to.
        if (installed is not null && (scope is null || installed.Pack.Id == scope.Id))
        {
            var loadsIt = LoadsThis(_model, installed.Pack.Id, installed.Info.FileName);
            menu.Items.Add(Item(
                loadsIt ? $"Stop {installed.Pack.Name} Loading a Shader" : $"Use It in {installed.Pack.Name}",
                () => _ = SetActiveAsync(installed, !loadsIt), IcOn));
        }

        menu.Items.Add(BuildFolderMenu(row));

        if (!full)
        {
            if (row.Path is { Length: > 0 })
                menu.Items.Add(Item("Show in Folder", () => Reveal(row, null), IcReveal));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("More Options...",
                () => ShowInstead(menu, (Control?)menu.Target ?? this, () => BuildRowMenu(row, full: true)!), IcMore));
            return menu;
        }

        // ── everything ──────────────────────────────────────────────────────
        menu.Items.Add(new Separator());

        if (row.Item is { } libraryItem)
        {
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
        {
            // Iris keeps tuned options beside each instance's copy. They are never shared, so these
            // items are about one instance.
            menu.Items.Add(Item($"Open Its Settings in {installed.Pack.Name}",
                () => OpenSettingsFile(installed), IcSettings,
                note: installed.Info.HasSettings ? null : "none yet", enabled: installed.Info.HasSettings));
            menu.Items.Add(Item("Reset Its Tuned Settings...", () => _ = ResetSettingsAsync(installed),
                enabled: installed.Info.HasSettings));
            menu.Items.Add(Item("Copy to Another Instance...", () => _ = CopyElsewhereAsync(installed), IcCopy));
        }

        menu.Items.Add(Item("Show in Folder", () => Reveal(row, installed?.Info.FilePath), IcReveal));
        menu.Items.Add(Item("Copy Key", () => _ = CopyKeyAsync(row.Key)));

        menu.Items.Add(new Separator());
        if (installed is not null)
            menu.Items.Add(Item(
                IsLibraryCopy(installed)
                    ? $"Take It out of {installed.Pack.Name}..."
                    : $"Delete from {installed.Pack.Name}...",
                () => _ = RemoveFromInstanceAsync(row, installed), IcDelete, danger: true));
        if (row.Item is not null)
            menu.Items.Add(Item("Stop Handing This Out...", () => _ = RemoveFromLibraryAsync(row), IcDelete,
                danger: true));

        return menu;
    }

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
            AppLog.LogError(nameof(ShaderPacksPage), ex);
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

    /// <summary>Copies a pack that is only in one instance into the library, leaving that instance on
    /// the same bytes. Returns the new library item, or null.</summary>
    private async Task<LibraryItem?> PromoteAsync(ContentLibraryRow row)
    {
        try
        {
            if (Installed(row) is not { } installed)
            {
                Fail("That shader pack is no longer where it was. Try Refresh.");
                return null;
            }

            Begin(App.State.Library.SupportsHardLinks
                ? $"Choosing {installed.Info.DisplayName}..."
                : $"Choosing {installed.Info.DisplayName}, copying it because this drive cannot "
                  + "share one file between instances...");
            var result = await App.State.ContentDefaults.AddFromInstanceAsync(
                installed.Pack,
                [new ContentAddRequest(installed.Info.FilePath, LibraryKind.ShaderPack, installed.Info.DisplayName)],
                makeDefault: false, policyTemplate: null,
                new Progress<string>(Progress), ScanCts?.Token ?? default);

            await LoadAsync(force: true);
            if (result.Refused is { Length: > 0 } refused) { Fail(refused); return null; }
            Note(result.Summary());
            return result.Items.FirstOrDefault()?.Item;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) { Fail("That shader pack could not be chosen.", ex); return null; }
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

    /// <summary>Takes one shader pack out of one instance: through the library when it is the library's
    /// copy, otherwise by deleting the instance's own file.</summary>
    private async Task RemoveFromInstanceAsync(ContentLibraryRow row, ShaderInstalled installed)
    {
        try
        {
            var info = installed.Info;
            var loadsIt = LoadsThis(_model, installed.Pack.Id, info.FileName);

            if (IsLibraryCopy(installed))
            {
                var item = row.Item ?? _model.Library.FirstOrDefault(i =>
                    string.Equals(i.FileName, info.FileName, StringComparison.OrdinalIgnoreCase)
                    && SameFile(i.Path, info.FilePath));
                if (item is null) { Fail("That shader pack could not be found. Try Refresh."); return; }

                if (!await MainWindow.Current.ConfirmAsync("Take It out of This Instance",
                        $"Remove {item.DisplayName} from {installed.Pack.Name}?\n\n"
                        + "The pack itself stays and every other instance using it carries on working. "
                        + "Only this instance's link goes."
                        + (loadsIt
                            ? $"\n\n{installed.Pack.Name} is set to load it, so it will fall back to no shader "
                              + "at all until you pick another."
                            : "")
                        + (row.IsDefault
                            ? "\n\nIt is the pack you want everywhere, so untick this instance on its own "
                              + "page or the next reconcile puts it straight back."
                            : ""),
                        "Take It Out", "Cancel", danger: true))
                    return;

                await UnapplyAsync(item, [installed.Pack]);
                return;
            }

            var what = info.IsFolder ? "shader folder" : "zip";
            if (!await MainWindow.Current.ConfirmAsync("Delete Shader Pack",
                    $"Permanently delete the {what} '{info.FileName}' from {installed.Pack.Name}?\n\n"
                    + "This is that instance's own copy, and it goes from disk along with any settings you "
                    + "tuned for it."
                    + (loadsIt ? " It is the pack that instance loads, so shaders there are switched off." : ""),
                    "Delete", "Cancel", danger: true))
                return;

            await App.State.Shaders.DeleteAsync(info);
            ForgetFolderMembership(info.Key);
            App.State.Settings.Save();
            await LoadAsync(force: true);
            Note($"Deleted {info.FileName} from {installed.Pack.Name}.");
        }
        catch (Exception ex) { Fail("That shader pack could not be removed.", ex); }
    }

    /// <summary>Points one instance's shader loader at this pack, or switches shaders off there.</summary>
    private async Task SetActiveAsync(ShaderInstalled installed, bool wanted)
    {
        try
        {
            var pack = installed.Pack;
            var info = installed.Info;

            if (wanted && IsBlind(_model, pack.Id))
            {
                if (!await MainWindow.Current.ConfirmAsync("Nothing Here Can Load a Shader Pack",
                        $"{pack.Name} has no Iris, Oculus or OptiFine, so nothing there reads a shader "
                        + "config.\n\nThe launcher can still write the setting. It will start working the "
                        + "moment you install Iris (Fabric/NeoForge) or Oculus (Forge), but until then the "
                        + "game renders vanilla and never says why.",
                        "Set It Anyway", "Cancel"))
                    return;
            }

            if (App.State.Instances.IsBusy(pack.Id)
                && !await MainWindow.Current.ConfirmAsync("Minecraft Is Running",
                        $"{pack.Name} is open. The shader loader reads its config when the game starts and "
                        + "writes to it when you change shaders in game, so this change may not apply until "
                        + "a restart and may be written over.\n\nDo it anyway?",
                        "Do It Anyway", "Cancel", danger: true))
                return;

            App.State.Shaders.SetActiveShader(pack.Id, wanted ? info.FileName : null);

            await LoadAsync(force: true);
            Note(wanted
                ? $"{info.DisplayName} is now the shader pack {pack.Name} loads. It applies the next time "
                  + "that instance starts."
                : $"Shaders are off for {pack.Name}.");
        }
        catch (Exception ex) { Fail("The shader could not be changed.", ex); }
    }

    /// <summary>Renames the label the launcher shows. The file keeps its name, since the loader's config
    /// points at it.</summary>
    protected override async Task RenameRowAsync(ContentLibraryRow row)
    {
        try
        {
            var name = (await PromptAsync("Rename Shader Pack", "Display name", row.DisplayName))?.Trim();
            if (string.IsNullOrEmpty(name)) return;

            if (row.Item is { } item) App.State.Library.Rename(item.Key, name);
            else App.State.Shaders.Rename(row.Key, name);
            await LoadAsync(force: true);
            Note($"Renamed to {name}.");
        }
        catch (Exception ex) { Fail("That shader pack could not be renamed.", ex); }
    }

    private void OpenSettingsFile(ShaderInstalled installed)
    {
        var info = installed.Info;
        if (!info.HasSettings || info.SettingsPath is not { Length: > 0 } path)
        {
            Note($"{info.DisplayName} has no saved settings yet. Tune it in game once and Iris writes "
               + "them beside the pack.");
            return;
        }
        if (!SafeLaunch.OpenFile(path)) Fail("That file could not be opened.");
    }

    private async Task ResetSettingsAsync(ShaderInstalled installed)
    {
        try
        {
            var info = installed.Info;
            if (!info.HasSettings)
            {
                Note($"{info.DisplayName} is already at the author's defaults.");
                return;
            }
            if (!await MainWindow.Current.ConfirmAsync("Reset Shader Settings",
                    $"Throw away the settings you tuned for {info.DisplayName} in {installed.Pack.Name}?"
                    + "\n\nThe pack itself stays; it goes back to the author's defaults.",
                    "Reset", "Cancel", danger: true))
                return;

            var done = await Task.Run(() => App.State.Shaders.ResetSettings(info));
            await LoadAsync(force: true);
            Note(done ? $"Reset {info.DisplayName} to its defaults." : "There were no settings to reset.");
        }
        catch (Exception ex) { Fail("Those settings could not be reset.", ex); }
    }

    /// <summary>Copies one instance's pack into another instance (an independent copy; sharing one file
    /// goes through "Put It in...").</summary>
    private async Task CopyElsewhereAsync(ShaderInstalled installed)
    {
        try
        {
            var targets = Packs.Where(p => p.Id != installed.Pack.Id).ToList();
            if (targets.Count == 0) { Fail("There is no other instance to copy it into."); return; }

            var pack = await PickInstanceAsync("Copy Shader Pack",
                $"Pick the instance to copy {installed.Info.DisplayName} into.", targets, "Copy");
            if (pack is null) return;
            if (App.State.Shaders.Exists(pack.Id, installed.Info.FileName, includeLocal: true))
            {
                Note($"{pack.Name} already has a shader pack called {installed.Info.FileName}.");
                return;
            }

            Begin($"Copying into {pack.Name}...");
            await App.State.Shaders.CopyToAsync(installed.Info, pack.Id);
            await LoadAsync(force: true);
            Note($"Copied {installed.Info.DisplayName} into {pack.Name}. Its tuned settings came across, "
               + "and nothing there was switched on.");
        }
        catch (Exception ex) { Fail("That shader pack could not be copied.", ex); }
    }

    protected override async Task DeleteKeyAsync(ContentLibraryRow row)
    {
        if (row.Item is not null) await RemoveFromLibraryAsync(row);
        else if (Installed(row) is { } installed) await RemoveFromInstanceAsync(row, installed);
    }
}
