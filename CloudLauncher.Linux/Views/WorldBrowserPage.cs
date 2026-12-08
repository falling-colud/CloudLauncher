using Avalonia.Controls;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// "Download a world": CurseForge worlds and the CloudLauncher catalog (public, personal, shared with you,
/// teams), each download going into the instances you tick as its own copy. Can be opened on one hosted
/// world, whose Manage Access and Leave buttons show for whoever may use them. The Windows launcher's
/// WorldBrowserView.
/// </summary>
public sealed class WorldBrowserPage : StoreBrowserPage
{
    private readonly Guid? _focusWorldId;
    private readonly Button _manageButton = new() { Content = "Manage Access...", Margin = new(0, 0, 10, 6), IsVisible = false };
    private readonly Button _leaveButton = new() { Content = "Leave...", Margin = new(0, 0, 10, 6), IsVisible = false };
    private HashSet<Guid> _myTeamIds = new();
    private SharedWorldDetail? _hosted;
    private bool _focusDone;

    public WorldBrowserPage()
    {
        ToolTip.SetTip(_manageButton, "Choose who can see, download, upload to or manage this world");
        _manageButton.Click += OnManageAccess;
        _leaveButton.Click += OnLeaveWorld;
        DetailActions.Children.Add(_manageButton);
        DetailActions.Children.Add(_leaveButton);
    }

    /// <summary>The browser, opened straight onto one hosted world.</summary>
    public WorldBrowserPage(Guid focusWorldId) : this() => _focusWorldId = focusWorldId;

    protected override string PageTitle => "Download a World";
    protected override string PageSubtitle =>
        "Browse CurseForge worlds and the CloudLauncher catalog. Single-click a result to read about it, double-click to download it.";
    protected override string SearchWatermark => "Search Worlds";
    protected override string PlaceholderLine =>
        "Select a world to see its description, screenshots, links, versions, and download options.";
    protected override string LogName => nameof(WorldBrowserPage);
    public override ShellNav Nav => ShellNav.Worlds;
    protected override string[]? SortLabels => ["Popularity", "Downloads", "Last updated", "Name"];
    protected override string EmptyTitle => "No worlds found";
    protected override string NoScreenshotsLine => "No screenshots are available for this world.";

    protected override string EmptyBody => ActiveChip?.Kind switch
    {
        "shared" => "Nobody has shared a world with you yet.",
        "personal" => "You haven't shared any worlds yet.",
        "team" => ActiveChip?.TeamId is null ? "No team worlds are available yet." : "This team has no shared worlds yet.",
        _ => "Try a different search or pick another source."
    };

    protected override async Task<List<StoreChip>> BuildChipsAsync()
    {
        var chips = new List<StoreChip>
        {
            new("CurseForge", "curseforge"), new("", "", null, true),
            new("CloudLauncher", "public"), new("Personal Worlds", "personal"),
            new("Shared With Me", "shared"), new("All Teams", "team")
        };
        try
        {
            var teams = await App.State.Api.ListTeamsAsync();
            _myTeamIds = teams.Select(t => t.Id).ToHashSet();
            foreach (var t in teams.OrderBy(t => t.Name)) chips.Add(new StoreChip(t.Name, "team", t.Id));
        }
        catch { /* teams are a nicety */ }
        return chips;
    }

    // ── opened on one hosted world ───────────────────────────────────────────

    /// <summary>Which list a hosted world belongs in, for this person (decided from its access list).</summary>
    private StoreChip? ChipFor(SharedWorldDetail detail, IReadOnlyList<StoreChip> chips)
    {
        var me = App.State.Settings.UserId;
        var kind =
            me is { } owner && detail.OwnerId == owner ? "personal"
            : me is { } person && detail.Collaborators.Any(c => c.UserId == person) ? "shared"
            : detail.Teams.Any(t => _myTeamIds.Contains(t.TeamId)) ? "team"
            : detail.Visibility == PackVisibility.Public ? "public"
            : "shared";
        return chips.FirstOrDefault(c => !c.Divider && c.Kind == kind && c.TeamId is null);
    }

    private SharedWorldDetail? _focusDetail;

    protected override async Task<StoreChip?> OpenedOnAsync(IReadOnlyList<StoreChip> chips)
    {
        if (_focusWorldId is not { } id) return null;
        try
        {
            _focusDetail = await App.State.Api.GetSharedWorldAsync(id);
            return ChipFor(_focusDetail, chips);
        }
        catch (Exception ex)
        {
            AppLog.LogError(LogName, ex);
            Say("That world could not be opened: " + ContentBundleService.Explain(ex, ex.Message), danger: true);
            return null;
        }
    }

    protected override Task AfterFirstLoadAsync()
    {
        if (_focusDone || _focusDetail is not { } d) return Task.CompletedTask;
        _focusDone = true;
        if (!PickRow(r => r.Tag is SharedWorldSummary s && s.Id == d.Id))
            PickRowAtTop(HostedRow(new SharedWorldSummary(d.Id, d.Slug, d.Name, d.Summary, d.OwnerId, d.OwnerUsername,
                d.Visibility, d.IconBlobHash, d.McVersion, d.CreatedAt, d.UpdatedAt, d.EffectivePermissions, d.Versions.Count)));
        return Task.CompletedTask;
    }

    // ── searching ────────────────────────────────────────────────────────────

    protected override async Task<StorePage> FetchAsync(StoreChip chip, StoreQuery q, int offset, CancellationToken ct)
    {
        if (chip.Kind == "curseforge")
        {
            var hits = await App.State.CurseForge.SearchAsync(q.Text, q.Mc, loader: null, limit: PageSize, offset: offset,
                classId: CurseForgeService.ClassIdWorlds, sortField: q.Sort switch { 1 => 6, 2 => 3, _ => 2 }, ct: ct);
            // CurseForge has no name sort, so the page it gave is sorted here (per page, with endless paging).
            var ordered = q.Sort == 3 ? hits.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList() : hits;
            return new StorePage(ordered.Select(Row).ToList(), hits.Count, hits.Count > 0);
        }

        var source = chip.Kind switch
        {
            "personal" => WorldBrowseSource.Personal,
            "shared" => WorldBrowseSource.Shared,
            "team" => WorldBrowseSource.Team,
            _ => WorldBrowseSource.Public
        };
        var page = await App.State.Api.BrowseWorldsAsync(source, chip.TeamId, q.Text, q.Mc,
            offset: offset, limit: PageSize, ct: ct);
        // The hosted catalog has no sort parameter, so the page is ordered here.
        IEnumerable<SharedWorldSummary> items = page.Items;
        items = q.Sort switch
        {
            2 => items.OrderByDescending(w => w.UpdatedAt),
            3 => items.OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => items
        };
        return new StorePage(items.Select(HostedRow).ToList(), page.Items.Count, offset + page.Items.Count < page.Total);
    }

    private static StoreRow Row(ModSummary m) => StoreRow.ForListing(m,
        StoreFiles.ProjectUrl(m, "worlds", "datapack"), "Download",
        "Download it, then tick the instances that should get a copy - or none, and keep it as a template for new instances");

    private static StoreRow HostedRow(SharedWorldSummary w)
    {
        var hasFile = w.VersionCount > 0;
        var may = w.EffectivePermissions.HasFlag(PackPermissions.Download);
        var lines = new List<string> { w.Name, $"by {w.OwnerUsername}{(w.McVersion is null ? "" : " · MC " + w.McVersion)}" };
        if (!string.IsNullOrWhiteSpace(w.Summary)) lines.Insert(1, w.Summary!);
        lines.Add($"{w.VersionCount} version{(w.VersionCount == 1 ? "" : "s")} uploaded");
        return new StoreRow
        {
            Tag = w,
            Title = w.Name,
            Summary = w.Summary ?? "",
            Meta = $"by {w.OwnerUsername}{(w.McVersion is null ? "" : " · MC " + w.McVersion)}",
            Badge = "CloudLauncher",
            ActionLabel = hasFile ? "Download" : "No file",
            CanAct = hasFile && may,
            ActionTip = !hasFile ? "The owner has published this world's page but has not uploaded a save to it yet."
                : !may ? $"You can see this world but not download it. Ask {w.OwnerUsername} for download access."
                : "Download it, then tick the instances that should get a copy - or none, and keep it as a template for new instances",
            RowTip = string.Join("\n", lines)
        };
    }

    protected override IEnumerable<MenuItem> RowMenuExtras(StoreRow row) => [];

    // ── the picked world ─────────────────────────────────────────────────────

    protected override void OnDetailShown(StoreRow row) => HideHostedActions();
    protected override void OnDetailCleared() => HideHostedActions();

    private void HideHostedActions()
    {
        _hosted = null;
        _manageButton.IsVisible = false;
        _leaveButton.IsVisible = false;
    }

    protected override async Task LoadDetailAsync(StoreRow row, CancellationToken ct)
    {
        if (row.Tag is SharedWorldSummary world)
        {
            SetLinks(new ModProjectLinks(null, null, null, null, null));
            SetShots([], "CloudLauncher world screenshots are not supported yet.");
            var detail = await App.State.Api.GetSharedWorldAsync(world.Id, ct);
            if (ct.IsCancellationRequested) return;
            var text = ModText.Plain(detail.Description ?? detail.Summary, true);
            SetOverview(text.Length > 0 ? text : "(no overview)");
            var may = detail.EffectivePermissions.HasFlag(PackPermissions.Download);
            var hint = may ? "Download this version"
                : $"You can see this world but not download it. Ask {detail.OwnerUsername} for download access.";
            SetVersions(detail.Versions.OrderByDescending(v => v.PublishedAt).Select(v => new StoreVersionRow
            {
                Tag = v,
                VersionNumber = v.VersionString,
                Meta = string.Join("  ·  ", new[] { v.McVersion ?? "", TimeFormat.Date(v.PublishedAt),
                    StoreVersionRow.SizeText(v.FileSize) }.Where(s => s.Length > 0)),
                CanDownload = may,
                Hint = hint
            }), ModText.Count(detail.Versions.Count, "version", "versions"));
            ShowHostedActions(detail);
            return;
        }

        var mod = row.Project!;
        SetLinks(new ModProjectLinks(row.PageUrl, null, null, null, null));
        var info = await App.State.CurseForge.GetProjectDetailAsync(int.TryParse(mod.Id, out var cid) ? cid : 0, ct);
        var overview = ModText.Plain(info.Description ?? mod.Description, info.IsMarkdown);
        SetOverview(overview.Length > 0 ? overview : "(no overview)");
        SetShots(info.Screenshots);
        SetLinks(info.Links with { WebsiteUrl = info.Links.WebsiteUrl ?? row.PageUrl });
        var versions = await App.State.CurseForge.GetVersionsAsync(cid, ct);
        SetVersions(versions.OrderByDescending(v => v.DatePublished).Select(v => StoreVersionRow.From(v)),
            ModText.Count(versions.Count, "version", "versions"));
    }

    /// <summary>Manage Access for whoever may manage the world, Leave for somebody it was shared with directly.</summary>
    private void ShowHostedActions(SharedWorldDetail detail)
    {
        _hosted = detail;
        var me = App.State.Settings.UserId;
        var isOwner = me is { } owner && detail.OwnerId == owner;
        var canManage = isOwner || detail.EffectivePermissions.HasFlag(PackPermissions.ManageCollaborators);
        var direct = !isOwner && me is { } person && detail.Collaborators.Any(c => c.UserId == person);
        _manageButton.IsVisible = canManage;
        _leaveButton.IsVisible = direct;
        ToolTip.SetTip(_leaveButton,
            $"Give back the access {detail.OwnerUsername} gave you. Saves you already downloaded stay where they are.");
    }

    private async void OnManageAccess(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_hosted is not { } shown) return;
        try
        {
            // Read again first: the card edits the list it is handed, and the one on screen may be minutes old.
            var detail = await App.State.Api.GetSharedWorldAsync(shown.Id);
            await PermissionsCard.ShowAsync(PermissionsCard.ForWorld(detail));
            if (CurrentRow is { Tag: SharedWorldSummary w } && w.Id == shown.Id)
            {
                var again = await App.State.Api.GetSharedWorldAsync(shown.Id);
                ShowHostedActions(again);
            }
        }
        catch (Exception ex)
        {
            Say("Its access list could not be opened: " + ContentBundleService.Explain(ex, ex.Message), danger: true);
        }
    }

    private async void OnLeaveWorld(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_hosted is not { } detail || App.State.Settings.UserId is not { } me) return;
        try
        {
            if (!await MainWindow.Current.ConfirmAsync("Leave World",
                    $"Leave '{detail.Name}'? You lose the access {detail.OwnerUsername} gave you, and only they "
                    + "can give it back. Saves you already downloaded stay on this PC. If one of your teams "
                    + "also has the world, you keep what the team gives.", "Leave", "Cancel", danger: true))
                return;
            _leaveButton.IsEnabled = false;
            await App.State.Api.RemoveSharedWorldCollaboratorAsync(detail.Id, me);
        }
        catch (Exception ex)
        {
            Say("Could not leave: " + ContentBundleService.Explain(ex, ex.Message), danger: true);
            return;
        }
        finally { _leaveButton.IsEnabled = true; }

        var stillVisible = true;
        try { await App.State.Api.GetSharedWorldAsync(detail.Id); }
        catch (Exception) { stillVisible = false; }

        if (!stillVisible)
        {
            // Saves on this PC linked to it are unlinked, so their pages stop offering controls for it.
            foreach (var key in App.State.Settings.Worlds.Where(kv => kv.Value.SharedWorldId == detail.Id)
                         .Select(kv => kv.Key).ToList())
            {
                App.State.Worlds.UnlinkSharedWorld(key);
                App.State.Worlds.SetSharingEnabled(key, false);
            }
        }
        Say(stillVisible
            ? $"You left {detail.Name}. What is left comes from a team or from it being public."
            : $"You left {detail.Name}. Saves you downloaded stay on this PC as ordinary local worlds.");
        await ReloadAsync();
    }

    // ── downloading ──────────────────────────────────────────────────────────

    protected override async Task InstallAsync(StoreRow row, StoreVersionRow? version)
    {
        var ct = InstallToken;
        var packs = await App.State.Api.ListPacksAsync();
        // What each instance's saves/ held before the card writes anything, to tell its copies from old saves.
        var before = row.Tag is SharedWorldSummary ? await Task.Run(() => SaveFoldersByInstance(packs)) : null;

        using var staged = StagedFile.For(LibraryKind.World, ZipNameFor(row.Title));
        if (row.Tag is SharedWorldSummary hosted)
            await DownloadHostedAsync(hosted, version?.Tag as SharedWorldVersionInfo, staged.FilePath, ct);
        else if (row.Project is { } mod)
            await DownloadCurseAsync(mod, version?.Tag as ModVersion, staged.FilePath, ct);
        else throw new InvalidOperationException("Download failed.");
        EndDownloadUi();

        var outcome = await ImportContentCard.ShowAsync(MainWindow.Current, new ImportRequest(
            ImportContentKind.World, packs, PrePickedPath: staged.FilePath, SourceIsFixed: true));
        if (outcome is null) { Say("Nothing was imported - the download was thrown away."); return; }

        foreach (var targetId in outcome.Targets)
        {
            try
            {
                var target = packs.FirstOrDefault(p => p.Id == targetId);
                var saves = target is null ? null : App.State.Worlds.SavesDir(target.Id, target.Name);
                if (saves is not null && Directory.Exists(saves)) foreach (var dir in Directory.GetDirectories(saves)) WorldService.Invalidate(dir);
            }
            catch { /* the Worlds page reads from disk next time anyway */ }
            RaiseInstalled(targetId);
        }
        if (row.Tag is SharedWorldSummary world && before is not null)
            await LinkCopiesAsync(world.Id, outcome.Targets.ToList(), before);
        Say(outcome.Summary);
    }

    private static string ZipNameFor(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((title ?? "").Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray()).Trim();
        if (PathSafety.IsSafeFileName(cleaned + ".zip")) return $"{title}.zip";
        AppLog.Log(nameof(WorldBrowserPage), $"A listing title does not make a usable file name, so the download is named world.zip: {title}");
        return "world.zip";
    }

    private static Dictionary<Guid, HashSet<string>> SaveFoldersByInstance(IEnumerable<PackSummary> packs)
    {
        var map = new Dictionary<Guid, HashSet<string>>();
        foreach (var pack in packs) map[pack.Id] = SaveFolders(pack.Id);
        return map;
    }

    private static HashSet<string> SaveFolders(Guid packId)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var dir = App.State.Worlds.SavesDir(packId);
            if (Directory.Exists(dir))
                foreach (var sub in Directory.EnumerateDirectories(dir)) names.Add(Path.GetFileName(sub));
        }
        catch (Exception) { /* no folder for this instance yet, so no saves in it */ }
        return names;
    }

    /// <summary>Links every save the import just made to the hosted world it came from, so the save's page
    /// publishes new versions to that world instead of uploading a separate copy.</summary>
    private static async Task LinkCopiesAsync(Guid worldId, IReadOnlyList<Guid> targets, Dictionary<Guid, HashSet<string>> before)
    {
        var made = await Task.Run(() => targets.Distinct()
            .SelectMany(packId => SaveFolders(packId)
                .Where(folder => !before.TryGetValue(packId, out var had) || !had.Contains(folder))
                .Select(folder => (packId, folder)))
            .ToList());
        foreach (var (packId, folder) in made)
            App.State.Worlds.LinkSharedWorld(WorldService.Key(packId, folder), worldId);
        if (made.Count > 0)
            AppLog.Log("worlds", $"Linked {made.Count} downloaded save(s) to hosted world {worldId}.");
    }

    private async Task DownloadCurseAsync(ModSummary mod, ModVersion? selected, string dest, CancellationToken ct)
    {
        Say($"Fetching '{mod.Name}'...");
        if (!int.TryParse(mod.Id, out var modId)) throw new InvalidOperationException("Bad CurseForge id.");
        var latest = selected;
        if (latest is null)
        {
            var versions = await App.State.CurseForge.GetVersionsAsync(modId, ct);
            latest = versions.OrderByDescending(v => v.DatePublished).FirstOrDefault()
                     ?? throw new InvalidOperationException("No versions available.");
        }
        var parts = latest.Id.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[1], out var fileId))
            throw new InvalidOperationException("Unexpected CurseForge file id format.");
        var url = await App.State.CurseForge.GetDownloadUrlAsync(modId, fileId);
        if (string.IsNullOrEmpty(url)) throw new InvalidOperationException("No download URL.");
        await DownloadAsync(url, dest, $"Downloading '{mod.Name}'", ct);
    }

    private async Task DownloadHostedAsync(SharedWorldSummary w, SharedWorldVersionInfo? selected, string dest, CancellationToken ct)
    {
        var detail = await App.State.Api.GetSharedWorldAsync(w.Id, ct);
        var version = selected ?? detail.Versions.OrderByDescending(v => v.PublishedAt).FirstOrDefault()
            ?? throw new InvalidOperationException("This world has no versions yet.");
        Say($"Downloading '{w.Name}'...");
        await using var stream = await App.State.Api.DownloadSharedWorldVersionAsync(w.Id, version.Id, ct);
        await using var fs = File.Create(dest);
        var buffer = new byte[81920];
        long done = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
            done += read;
            Say($"Downloading '{w.Name}' - {StoreVersionRow.SizeText(done)} of {StoreVersionRow.SizeText(version.FileSize)}");
        }
    }
}
