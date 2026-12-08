using Avalonia.Controls;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// "Download a resource pack": CurseForge, Modrinth and CloudLauncher's hosted packs in one list, from the
/// Resource packs page. A download asks which instances get it (none is fine: the launcher keeps it).
/// The Windows launcher's ResourcePackBrowserView.
/// </summary>
public sealed class ResourcePackBrowserPage : StoreBrowserPage
{
    private HashSet<string> _installedNames = new(StringComparer.OrdinalIgnoreCase);

    public ResourcePackBrowserPage() { }

    protected override string PageTitle => "Download a Resource Pack";
    protected override string PageSubtitle =>
        "Browse texture packs from CurseForge, Modrinth, and CloudLauncher. A download asks which instances should get it - tick as many as you like, or none and the launcher keeps it for later.";
    protected override string SearchWatermark => "Search Resource Packs";
    protected override string PlaceholderLine =>
        "Pick a listing to browse overview, screenshots and versions, and download one into as many instances as you want.";
    protected override string LogName => nameof(ResourcePackBrowserPage);
    public override ShellNav Nav => ShellNav.ResourcePacks;
    protected override string[]? SortLabels => ["Relevance", "Latest", "Downloads"];
    protected override string EmptyTitle => "No resource packs found";
    protected override string NoScreenshotsLine => "No screenshots are available for this pack.";

    protected override string EmptyBody => ActiveChip?.Kind switch
    {
        "shared" => "Nobody has shared a hosted pack with you yet.",
        "personal" => "Create a hosted pack from CloudLauncher to browse it here.",
        "team" => ActiveChip?.TeamId is null ? "Pick a specific team chip to browse hosted packs." : "This team has no hosted packs yet.",
        _ => "Try another search chip or widen the Minecraft filter."
    };

    protected override async Task<List<StoreChip>> BuildChipsAsync()
    {
        _ = RefreshInstalledAsync();
        var chips = new List<StoreChip>
        {
            new("CurseForge", "curseforge"), new("", "", null, true), new("Modrinth", "modrinth"),
            new("", "", null, true),
            new("CloudLauncher", "public"), new("Personal Packs", "personal"),
            new("Shared With Me", "shared"), new("All Teams", "team")
        };
        try
        {
            foreach (var t in (await App.State.Api.ListTeamsAsync()).OrderBy(t => t.Name))
                chips.Add(new StoreChip(t.Name, "team", t.Id));
        }
        catch { /* teams are a nicety */ }
        return chips;
    }

    protected override async Task<List<ModBrowseCategory>> CategoriesAsync(StoreChip chip) => chip.Kind switch
    {
        "curseforge" => await App.State.CurseForge.GetCategoriesAsync(CurseForgeService.ClassIdResourcePacks),
        "modrinth" => await App.State.Modrinth.GetCategoriesAsync("resourcepack"),
        _ => []
    };

    // ── installed marker ─────────────────────────────────────────────────────

    /// <summary>The names of every pack installed anywhere, so a row can say "Installed". Scans each
    /// instance with the local folder included, where this page's downloads land.</summary>
    private async Task RefreshInstalledAsync()
    {
        try
        {
            var packs = await App.State.Api.ListPacksAsync();
            _installedNames = await Task.Run(() => packs
                .SelectMany(p =>
                {
                    try { return App.State.ResourcePacks.ScanPack(p.Id, p.Name, includeLocal: true); }
                    catch { return new List<ResourcePackInfo>(); }
                })
                .SelectMany(i => new[] { i.DisplayName, Path.GetFileNameWithoutExtension(i.FileName) })
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToHashSet(StringComparer.OrdinalIgnoreCase));
            foreach (var row in Rows) ApplyInstalled(row);
        }
        catch { /* the marker is a nicety, never a blocker */ }
    }

    private void ApplyInstalled(StoreRow row)
    {
        var has = row.ActionLabel != "No file";
        if (!has) return;
        var installed = _installedNames.Contains(row.Title);
        row.ActionLabel = installed ? "Installed" : "Download";
        row.ActionTip = installed
            ? "Already installed - downloading again adds a second copy"
            : "Download it, then tick the instances that should get it - or none, and the launcher keeps it for later";
    }

    // ── searching ────────────────────────────────────────────────────────────

    protected override async Task<StorePage> FetchAsync(StoreChip chip, StoreQuery q, int offset, CancellationToken ct)
    {
        var cats = q.Categories;
        if (chip.Kind == "curseforge")
        {
            var ids = cats.Select(v => int.TryParse(v, out var id) ? id : 0).Where(id => id > 0).ToList();
            var hits = await App.State.CurseForge.SearchAsync(q.Text, q.Mc, loader: null, limit: PageSize, offset: offset,
                classId: CurseForgeService.ClassIdResourcePacks, sortField: q.Sort switch { 1 => 3, 2 => 6, _ => 2 },
                categoryIds: ids.Count > 0 ? ids : null, ct: ct);
            return new StorePage(hits.Select(Row).ToList(), hits.Count, hits.Count > 0);
        }
        if (chip.Kind == "modrinth")
        {
            var hits = await App.State.Modrinth.SearchAsync(q.Text, q.Mc, loader: null,
                categories: cats.Count > 0 ? cats.ToList() : null, limit: PageSize, offset: offset,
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
        return new StorePage(page.Items.Select(HostedRow).ToList(), page.Items.Count,
            offset + page.Items.Count < page.Total);
    }

    private StoreRow Row(ModSummary m)
    {
        var row = StoreRow.ForListing(m, StoreFiles.ProjectUrl(m, "texture-packs", "resourcepack"));
        ApplyInstalled(row);
        return row;
    }

    private StoreRow HostedRow(HostedResourcePackSummary w)
    {
        var hasFile = w.VersionCount > 0;
        var may = w.EffectivePermissions.HasFlag(PackPermissions.Download);
        return new StoreRow
        {
            Tag = w,
            Title = w.Name,
            Summary = w.Summary ?? "",
            Meta = $"by {w.OwnerUsername}"
                   + (string.IsNullOrWhiteSpace(w.McVersionsCsv) ? "" : $" · MC {w.McVersionsCsv.Split(',').FirstOrDefault()?.Trim()}"),
            Badge = w.Visibility.ToString(),
            ActionLabel = !hasFile ? "No file" : _installedNames.Contains(w.Name) ? "Installed" : "Download",
            CanAct = hasFile && may,
            ActionTip = !hasFile ? "The owner has published this pack's page but has not uploaded a zip to it yet."
                : !may ? $"You can see this pack but not download it. Ask {w.OwnerUsername} for download access."
                : "Download it, then tick the instances that should get it - or none, and the launcher keeps it for later",
            RowTip = w.Name
        };
    }

    // ── the picked pack ──────────────────────────────────────────────────────

    protected override async Task LoadDetailAsync(StoreRow row, CancellationToken ct)
    {
        if (row.Tag is HostedResourcePackSummary hosted)
        {
            SetLinks(new ModProjectLinks(null, null, null, null, null));
            SetShots([], "Hosted thumbnails are uploaded from CloudLauncher.");
            var detail = await App.State.Api.GetResourcePackAsync(hosted.Id, ct);
            var may = detail.EffectivePermissions.HasFlag(PackPermissions.Download);
            var hint = may ? "Download this version"
                : $"You can see this pack but not download it. Ask {detail.OwnerUsername} for download access.";
            SetOverview(ModText.Plain(detail.Description ?? detail.Summary, true) is { Length: > 0 } text ? text : "(no overview)");
            SetVersions(detail.Versions.OrderByDescending(v => v.PublishedAt).Select(v => new StoreVersionRow
            {
                Tag = v,
                VersionNumber = v.VersionString,
                Channel = v.ReleaseChannel,
                Meta = string.Join("  ·  ", new[] { v.McVersionsCsv ?? "", TimeFormat.Date(v.PublishedAt),
                    StoreVersionRow.SizeText(v.FileSize) }.Where(s => s.Length > 0)),
                CanDownload = may,
                Hint = hint
            }), ModText.Count(detail.Versions.Count, "version", "versions"));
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

        var all = await StoreFiles.AllVersionsAsync(mod, ct);
        var mc = McForQuery();
        var shown = string.IsNullOrWhiteSpace(mc)
            ? all
            : all.Where(v => v.GameVersions.Any(g => string.Equals(g, mc, StringComparison.OrdinalIgnoreCase))).ToList();
        SetVersions(shown.OrderByDescending(v => v.DatePublished).Select(v => StoreVersionRow.From(v)),
            ModText.Count(shown.Count, "version", "versions"));
    }

    // ── downloading ──────────────────────────────────────────────────────────

    protected override async Task InstallAsync(StoreRow row, StoreVersionRow? version)
    {
        var ct = InstallToken;
        var packs = await App.State.Api.ListPacksAsync();
        using var staged = StagedFile.For(LibraryKind.ResourcePack, SafeBase(row.Title) + ".zip");

        ModVersion? fetched = null;
        if (row.Tag is HostedResourcePackSummary hosted)
            await DownloadHostedAsync(hosted, version?.Tag as HostedResourcePackVersionInfo, staged.FilePath, ct);
        else if (row.Project is { } mod)
            fetched = await DownloadExternalAsync(mod, version?.Tag as ModVersion, staged.FilePath, ct);
        else throw new InvalidOperationException("Download failed.");
        EndDownloadUi();

        // The listing's title, so the library entry carries it to every instance.
        var outcome = await ImportContentCard.ShowAsync(MainWindow.Current, new ImportRequest(
            ImportContentKind.ResourcePack, packs, PrePickedPath: staged.FilePath, SourceIsFixed: true,
            DisplayName: row.Title,
            OriginSource: row.Project?.Source, OriginProjectId: row.Project?.Id,
            OriginVersionId: fetched?.Id, OriginVersionNumber: fetched?.VersionNumber));
        if (outcome is null) { Say("Nothing was installed - the download was thrown away."); return; }

        foreach (var packId in outcome.Targets)
        {
            if (row.Tag is HostedResourcePackSummary link)
                foreach (var origin in new[] { ResourcePackOrigin.Local, ResourcePackOrigin.Game })
                    App.State.ResourcePacks.LinkHostedResourcePack(
                        ResourcePackService.Key(packId, staged.FileName, origin), link.Id);
            RaiseInstalled(packId);
        }
        await RefreshInstalledAsync();
        Say(outcome.Summary);
    }

    private async Task<ModVersion> DownloadExternalAsync(ModSummary mod, ModVersion? pinned, string dest, CancellationToken ct)
    {
        Say($"Fetching '{mod.Name}'...");
        var latest = pinned ?? await LatestCompatibleAsync(mod, ct)
            ?? throw new InvalidOperationException("No downloadable version matched the filter.");
        var file = await StoreFiles.ResolveFileAsync(mod, latest)
                   ?? throw new InvalidOperationException("No file attachment.");
        if (string.IsNullOrWhiteSpace(file.DownloadUrl)) throw new InvalidOperationException("No download URL.");
        await DownloadAsync(file.DownloadUrl, dest, $"Downloading '{mod.Name}'...", ct);
        return latest;
    }

    private async Task<ModVersion?> LatestCompatibleAsync(ModSummary mod, CancellationToken ct)
    {
        var ordered = (await StoreFiles.AllVersionsAsync(mod, ct)).OrderByDescending(v => v.DatePublished).ToList();
        static bool Release(ModVersion v) => string.Equals(v.ReleaseChannel, "release", StringComparison.OrdinalIgnoreCase);
        var mc = McForQuery();
        if (string.IsNullOrWhiteSpace(mc)) return ordered.FirstOrDefault(Release);
        var filtered = ordered.Where(v => v.GameVersions.Any(g => string.Equals(g, mc, StringComparison.OrdinalIgnoreCase))).ToList();
        return filtered.FirstOrDefault(Release) ?? filtered.FirstOrDefault() ?? ordered.FirstOrDefault(Release) ?? ordered.FirstOrDefault();
    }

    private async Task DownloadHostedAsync(HostedResourcePackSummary summary, HostedResourcePackVersionInfo? picked,
                                           string dest, CancellationToken ct)
    {
        var detail = await App.State.Api.GetResourcePackAsync(summary.Id, ct);
        var version = picked ?? detail.Versions.OrderByDescending(v => v.PublishedAt).FirstOrDefault()
            ?? throw new InvalidOperationException("This hosted pack has no uploads yet.");
        Say($"Downloading '{summary.Name}'...");
        await using var stream = await App.State.Api.DownloadResourcePackVersionAsync(summary.Id, version.Id);
        await using var fs = File.Create(dest);
        await stream.CopyToAsync(fs, ct);
    }

    private static string SafeBase(string name)
    {
        var clean = StagedFile.CleanName(name, "resource-pack.zip");
        var stem = Path.GetFileNameWithoutExtension(clean);
        return stem.Length == 0 ? "resource-pack" : stem;
    }
}
