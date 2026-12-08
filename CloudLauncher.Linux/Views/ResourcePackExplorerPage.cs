using Avalonia.Controls;
using Avalonia.Layout;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// "Browse resource packs" for one instance, from the Resources tab: the same stores and hosted lists as the
/// launcher-wide browser, but a download goes straight into the instance's resourcepacks folder (no
/// question), and the search starts on the instance's Minecraft version. The Windows launcher's
/// ResourcePackExplorerPage.
/// </summary>
public sealed class ResourcePackExplorerPage : StoreBrowserPage
{
    private readonly PackDetail _pack;
    private readonly CheckBox _showAll = new() { Content = "Show All Versions", Margin = new(0, 0, 10, 0) };
    private readonly ComboBox _target = new() { Width = 190, SelectedIndex = 0, ItemsSource = new[] { "game/resourcepacks/", "local/resourcepacks/" } };
    private List<ModVersion> _allVersions = new();

    public ResourcePackExplorerPage(PackDetail pack)
    {
        _pack = pack;
        ToolTip.SetTip(_showAll, "Off: only versions listed for this instance's Minecraft version");
        ToolTip.SetTip(_target, "Which of the instance's resourcepacks folders a download goes into");
        _showAll.IsCheckedChanged += (_, _) => ShowVersions();
        VersionExtras.Children.Add(_showAll);
        VersionExtras.Children.Add(_target);
    }

    private string PackMc => _pack.MinecraftVersion?.Trim() ?? "";

    private string PackVersionLabel()
    {
        var mc = string.IsNullOrWhiteSpace(_pack.MinecraftVersion) ? "(no MC version)" : $"MC {_pack.MinecraftVersion}";
        return _pack.Loader == LoaderKind.None ? mc : $"{mc} · {_pack.Loader}";
    }

    private bool CanInstall => !_pack.IsEmpty && !string.IsNullOrWhiteSpace(_pack.MinecraftVersion);

    protected override string PageTitle => "Browse Resource Packs";
    protected override string PageSubtitle =>
        $"Downloads land in this instance's resourcepacks/ folders · {PackVersionLabel()}";
    protected override string SearchWatermark => "Search Resource Packs";
    protected override string PlaceholderLine => "Pick a resource pack to see its overview, screenshots and versions.";
    protected override string LogName => nameof(ResourcePackExplorerPage);
    public override ShellNav Nav => ShellNav.Instances;
    protected override string[]? SortLabels => ["Relevance", "Latest", "Downloads"];
    protected override string EmptyTitle => "No results";
    protected override string EmptyBody => "Try a different search or filter.";
    protected override string NoScreenshotsLine => "No screenshots.";
    protected override string? McForQuery() => FilterMc ?? (PackMc.Length > 0 ? PackMc : null);

    protected override async Task<List<StoreChip>> BuildChipsAsync()
    {
        var chips = new List<StoreChip>
        {
            new("CurseForge", "curseforge"), new("Modrinth", "modrinth"), new("", "", null, true),
            new("Personal", "personal"), new("Shared", "shared"), new("Public", "public")
        };
        try
        {
            foreach (var t in await App.State.Api.ListTeamsAsync()) chips.Add(new StoreChip(t.Name, "team", t.Id));
        }
        catch { /* teams unavailable: proceed without */ }
        return chips;
    }

    protected override async Task<List<ModBrowseCategory>> CategoriesAsync(StoreChip chip) => chip.Kind switch
    {
        "curseforge" => await App.State.CurseForge.GetCategoriesAsync(CurseForgeService.ClassIdResourcePacks),
        "modrinth" => await App.State.Modrinth.GetCategoriesAsync("resourcepack"),
        _ => []
    };

    // ── searching ────────────────────────────────────────────────────────────

    protected override async Task<StorePage> FetchAsync(StoreChip chip, StoreQuery q, int offset, CancellationToken ct)
    {
        if (chip.Kind == "curseforge")
        {
            var ids = q.Categories.Select(v => int.TryParse(v, out var id) ? id : 0).Where(id => id > 0).ToList();
            var hits = await App.State.CurseForge.SearchAsync(q.Text, q.Mc, loader: null, limit: PageSize, offset: offset,
                classId: CurseForgeService.ClassIdResourcePacks, sortField: q.Sort switch { 1 => 3, 2 => 6, _ => 2 },
                categoryIds: ids.Count > 0 ? ids : null, ct: ct);
            return new StorePage(hits.Select(Row).ToList(), hits.Count, hits.Count > 0);
        }
        if (chip.Kind == "modrinth")
        {
            var hits = await App.State.Modrinth.SearchAsync(q.Text, q.Mc, loader: null,
                categories: q.Categories.Count > 0 ? q.Categories.ToList() : null, limit: PageSize, offset: offset,
                projectType: "resourcepack", index: q.Sort switch { 1 => "newest", 2 => "downloads", _ => "relevance" }, ct: ct);
            return new StorePage(hits.Select(Row).ToList(), hits.Count, hits.Count > 0);
        }
        var source = chip.Kind switch
        {
            "personal" => ResourcePackBrowseSource.Personal,
            "shared" => ResourcePackBrowseSource.Shared,
            "team" => ResourcePackBrowseSource.Team,
            _ => ResourcePackBrowseSource.Public
        };
        var page = await App.State.Api.BrowseResourcePacksAsync(source, chip.TeamId, q.Text, q.Mc,
            offset: offset, limit: PageSize, ct: ct);
        return new StorePage(page.Items.Select(HostedRow).ToList(), page.Items.Count, offset + page.Items.Count < page.Total);
    }

    private static StoreRow Row(ModSummary m) => StoreRow.ForListing(m,
        StoreFiles.ProjectUrl(m, "texture-packs", "resourcepack"), "Download",
        "Download the newest version for this instance into its resourcepacks folder");

    private static StoreRow HostedRow(HostedResourcePackSummary w)
    {
        var may = w.EffectivePermissions.HasFlag(PackPermissions.Download);
        return new StoreRow
        {
            Tag = w,
            Title = w.Name,
            Summary = w.Summary ?? "",
            Meta = $"by {w.OwnerUsername}  ·  CloudLauncher  ·  {w.Visibility}",
            Badge = "CloudLauncher",
            ActionLabel = "Download",
            CanAct = w.VersionCount > 0 && may,
            ActionTip = w.VersionCount == 0 ? "The owner has not uploaded a zip to this pack yet."
                : !may ? $"You can see {w.Name} but not download it. Ask {w.OwnerUsername} for download access."
                : "Download the newest version into the instance's resourcepacks folder",
            RowTip = w.Name
        };
    }

    // ── the picked pack ──────────────────────────────────────────────────────

    protected override void OnDetailShown(StoreRow row) => _allVersions = new();

    protected override async Task LoadDetailAsync(StoreRow row, CancellationToken ct)
    {
        if (row.Tag is HostedResourcePackSummary hosted)
        {
            SetLinks(new ModProjectLinks(null, null, null, null, null));
            SetShots([], "Screenshots are not supported for hosted resource packs yet.");
            SetOverview(hosted.Summary ?? "No summary.");
            var detail = await App.State.Api.GetResourcePackAsync(hosted.Id, ct);
            var text = ModText.Plain(detail.Description ?? detail.Summary, true);
            SetOverview(text.Length > 0 ? text : "(no overview)");
            var may = detail.EffectivePermissions.HasFlag(PackPermissions.Download);
            var hint = may ? "Download this version"
                : $"You can see this pack but not download it. Ask {detail.OwnerUsername} for download access.";
            SetVersions(detail.Versions.OrderByDescending(v => v.PublishedAt).Select(v => new StoreVersionRow
            {
                Tag = v,
                VersionNumber = v.VersionString,
                Channel = v.ReleaseChannel,
                Meta = string.Join("  ·  ", new[] { v.McVersionsCsv ?? "", TimeFormat.Date(v.PublishedAt),
                    StoreVersionRow.SizeText(v.FileSize) }.Where(s => s.Length > 0)),
                CanDownload = may,
                Hint = hint
            }), $"{detail.Versions.Count} version(s)");
            return;
        }

        var mod = row.Project!;
        SetLinks(new ModProjectLinks(row.PageUrl, null, null, null, null));
        var info = mod.Source == ModSource.CurseForge
            ? await App.State.CurseForge.GetProjectDetailAsync(int.TryParse(mod.Id, out var cid) ? cid : 0, ct)
            : await App.State.Modrinth.GetProjectDetailAsync(mod.Id, ct);
        var overview = ModText.Plain(info.Description ?? mod.Description, info.IsMarkdown);
        SetOverview(overview.Length > 0 ? overview : "(no overview)");
        SetShots(info.Screenshots);
        SetLinks(info.Links with { WebsiteUrl = info.Links.WebsiteUrl ?? row.PageUrl });

        _allVersions = mod.Source == ModSource.CurseForge
            ? await App.State.CurseForge.GetVersionsAsync(int.TryParse(mod.Id, out var id2) ? id2 : 0, ct)
            : await App.State.Modrinth.GetVersionsAsync(mod.Id, PackMc.Length > 0 ? PackMc : null, loader: null, ct);
        ShowVersions();
    }

    private void ShowVersions()
    {
        if (CurrentRow?.Tag is not ModSummary) return;
        var all = _showAll.IsChecked == true;
        var filtered = all ? _allVersions : _allVersions.Where(v => MatchesFilters(v, PackMc)).ToList();
        SetVersions(filtered.OrderByDescending(v => v.DatePublished).Select(v => StoreVersionRow.From(v)),
            all ? $"(all {_allVersions.Count})" : $"(filtered {filtered.Count}/{_allVersions.Count})");
    }

    private static bool MatchesFilters(ModVersion version, string mc) =>
        mc.Length == 0 || version.GameVersions.Contains(mc, StringComparer.OrdinalIgnoreCase);

    // ── downloading ──────────────────────────────────────────────────────────

    protected override async Task InstallAsync(StoreRow row, StoreVersionRow? version)
    {
        var ct = InstallToken;
        if (row.Tag is HostedResourcePackSummary hosted)
        {
            await DownloadHostedAsync(hosted, version?.Tag as HostedResourcePackVersionInfo, ct);
            return;
        }
        var mod = row.Project!;
        if (!CanInstall)
        {
            Say("Set a Minecraft version on this profile before installing resource packs.", danger: true);
            return;
        }

        var pick = version?.Tag as ModVersion;
        if (pick is null)
        {
            Say($"Finding latest compatible file for {mod.Name}...");
            var versions = mod.Source == ModSource.CurseForge
                ? await App.State.CurseForge.GetVersionsAsync(int.TryParse(mod.Id, out var cid) ? cid : 0, ct)
                : await App.State.Modrinth.GetVersionsAsync(mod.Id, PackMc, loader: null, ct);
            var compatible = versions.Where(v => MatchesFilters(v, PackMc)).ToList();
            pick = compatible.FirstOrDefault(v => string.Equals(v.ReleaseChannel, "release", StringComparison.OrdinalIgnoreCase))
                   ?? compatible.FirstOrDefault();
            if (pick is null) { Say($"No compatible versions found for {PackVersionLabel()}."); return; }
        }
        else if (!MatchesFilters(pick, PackMc))
        {
            Say($"{pick.VersionNumber} does not support {PackVersionLabel()}.");
            return;
        }

        var folder = TargetFolder();
        Directory.CreateDirectory(folder);
        var file = pick.Files.FirstOrDefault(f => f.IsPrimary) ?? pick.Files.FirstOrDefault();
        if (file is null) { Say("No downloadable file found."); return; }

        // A CurseForge file the store will not hand out (the author's opt-out) goes to the download-by-hand card.
        try { file = await StoreFiles.ResolveFileAsync(mod, pick, file) ?? file; }
        catch (StoreRequestException ex) when (ex.Failure == StoreFailure.NotDistributable && pick.Source == ModSource.CurseForge)
        {
            Say(await QueueByHandAsync(mod, pick, file));
            return;
        }
        if (string.IsNullOrWhiteSpace(file.DownloadUrl)) { Say("No download URL available."); return; }

        var dest = UniqueZipPath(folder, file.Filename);
        if (dest is null) { Say("Download failed: the store gave a file name that cannot be used.", danger: true); return; }
        await DownloadAsync(file.DownloadUrl, dest, $"Downloading {file.Filename}...", ct);

        // Which listing this file came from, so it can be matched back to the store and offered an update.
        var key = ResourcePackService.Key(_pack.Id, Path.GetFileName(dest), OriginOfTarget());
        App.State.ResourcePacks.SetProvenance(key, mod.Source, mod.Id, pick.Id, pick.VersionNumber);
        App.State.ResourcePacks.Rename(key, mod.Name);
        Say($"Saved to {dest}");
        RaiseInstalled(_pack.Id);
    }

    private async Task DownloadHostedAsync(HostedResourcePackSummary hosted, HostedResourcePackVersionInfo? picked, CancellationToken ct)
    {
        var detail = await App.State.Api.GetResourcePackAsync(hosted.Id, ct);
        if (!detail.EffectivePermissions.HasFlag(PackPermissions.Download))
        {
            Say($"You can see {hosted.Name} but not download it. Ask {hosted.OwnerUsername} for download access.", danger: true);
            return;
        }
        var version = picked ?? detail.Versions.OrderByDescending(v => v.PublishedAt).FirstOrDefault();
        if (version is null) { Say("This hosted pack has no uploads yet."); return; }

        var folder = TargetFolder();
        Directory.CreateDirectory(folder);
        var dest = UniqueZipPath(folder, string.IsNullOrWhiteSpace(version.FileName) ? "resourcepack.zip" : version.FileName);
        if (dest is null) { Say("Download failed: the upload has a file name that cannot be used.", danger: true); return; }
        Say($"Downloading {version.FileName}...");
        await using (var stream = await App.State.Api.DownloadResourcePackVersionAsync(hosted.Id, version.Id))
        await using (var fs = File.Create(dest))
            await stream.CopyToAsync(fs, ct);

        // The hosting link lets the launcher recognise the zip on disk as a copy of this hosted pack.
        App.State.ResourcePacks.LinkHostedResourcePack(
            ResourcePackService.Key(_pack.Id, Path.GetFileName(dest), OriginOfTarget()), hosted.Id);
        Say($"Saved to {dest}");
        RaiseInstalled(_pack.Id);
    }

    /// <summary>Lists a pack CurseForge will not hand over for the user to download with the browser, and
    /// brings up the card for it. Returns the status line.</summary>
    private async Task<string> QueueByHandAsync(ModSummary mod, ModVersion version, ModVersionFile file)
    {
        var origin = OriginOfTarget();
        try
        {
            var queued = await App.State.ManualDownloads.QueueAsync(_pack.Id, _pack.Name, App.State.CurseForge,
                [new ManualDownloadWant(mod, version, file with { DownloadUrl = "" }, "resourcepacks",
                    Local: origin == ResourcePackOrigin.Local)]);
            if (queued.Count == 0)
                return $"{mod.Name} can't be downloaded by the launcher, and CurseForge gave no file to list.";
            var key = ResourcePackService.Key(_pack.Id, queued[0].FileName, origin);
            App.State.ResourcePacks.SetProvenance(key, mod.Source, mod.Id, version.Id, version.VersionNumber);
            App.State.ResourcePacks.Rename(key, mod.Name);
            return queued[0].State == ManualDownloadState.Added
                ? $"{queued[0].FileName} is already in the instance."
                : $"{mod.Name} has to come from CurseForge's website: click Download in the window that opened.";
        }
        catch (Exception ex)
        {
            AppLog.LogError(LogName, ex);
            return $"{mod.Name} could not be listed for a download by hand: {ex.Message}";
        }
    }

    private ResourcePackOrigin OriginOfTarget() =>
        _target.SelectedItem as string == "local/resourcepacks/" ? ResourcePackOrigin.Local : ResourcePackOrigin.Game;

    private string TargetFolder() =>
        _target.SelectedItem as string == "local/resourcepacks/"
            ? Path.Combine(App.State.Packs.LocalDir(_pack.Id), "resourcepacks")
            : Path.Combine(App.State.Packs.GameDir(_pack.Id), "resourcepacks");

    /// <summary>A free path in the folder for the listing's file name, or null when it is not a plain name.</summary>
    private static string? UniqueZipPath(string folder, string fileName)
    {
        var clean = string.IsNullOrWhiteSpace(fileName) ? "resourcepack.zip" : fileName;
        if (!clean.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) clean += ".zip";
        var candidate = PathSafety.ResolveFileName(folder, clean);
        if (candidate is null)
        {
            AppLog.Log(nameof(ResourcePackExplorerPage), $"Skipped a download whose file name is not a plain name: {fileName}");
            return null;
        }
        var stem = Path.GetFileNameWithoutExtension(clean);
        var n = 2;
        while (File.Exists(candidate)) candidate = Path.Combine(folder, $"{stem}-{n++}.zip");
        return candidate;
    }
}
