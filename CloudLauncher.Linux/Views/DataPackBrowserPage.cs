using Avalonia.Controls;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// "Download data packs": CurseForge and Modrinth paged side by side, then the worlds asked after the
/// download (<see cref="DataPackTargetCard"/>). A data pack belongs to a world, not an instance, and
/// there is no launcher-kept copy. The Windows launcher's DataPackBrowserView, a twin of the shader browser.
/// </summary>
public sealed class DataPackBrowserPage : StoreBrowserPage
{
    /// <summary>Modrinth's loader name for the data pack build of a project.</summary>
    private const string DataPackLoader = "datapack";

    private readonly List<PackSummary> _packs;
    private readonly string? _preferredWorldDir;
    private readonly CheckBox _anyVersion = new() { Content = "Any Minecraft version" };
    private readonly TextBlock _versionHint = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new(0, 6, 0, 10) };
    private int _off;
    private bool _modrinthDone;
    private bool _curseDone;

    /// <param name="preferredTarget">The instance the page was opened from; it starts selected in the
    /// target card and sets the Minecraft version filter.</param>
    /// <param name="preferredWorldDir">The save the page was opened from (the world page's Data Packs tab).</param>
    public DataPackBrowserPage(IReadOnlyList<PackSummary> packs, Guid? preferredTarget, string? preferredWorldDir = null)
    {
        _packs = packs.ToList();
        LastTargetPackId = preferredTarget is { } id && _packs.Any(p => p.Id == id) ? id : null;
        _preferredWorldDir = LastTargetPackId is null ? null : preferredWorldDir;
        ToolTip.SetTip(_anyVersion, "Off: only packs listed for the target instance's Minecraft version");
        _versionHint.Classes.Add("caption");
    }

    /// <summary>The instance the user last installed into here.</summary>
    public Guid? LastTargetPackId { get; private set; }

    private Guid? DisplayTargetPackId => LastTargetPackId ?? (_packs.Count == 1 ? _packs[0].Id : null);

    private string? TargetMcVersion() => _packs.FirstOrDefault(p => p.Id == DisplayTargetPackId)?.MinecraftVersion;

    protected override string PageTitle => "Download Data Packs";
    protected override string PageSubtitle =>
        "CurseForge and Modrinth, searched together. A data pack lives inside a world, so you pick the worlds after the download.";
    protected override string SearchWatermark => "Search Data Packs";
    protected override string PlaceholderLine => "Pick a result to see its description, screenshots, links and versions.";
    protected override string LogName => "datapack-browser";
    public override ShellNav Nav => ShellNav.Worlds;
    protected override bool SearchLive => false;
    protected override bool HasMcFilter => false;
    protected override string EmptyTitle => "No data packs matched";
    protected override string EmptyBody =>
        "Try a shorter search, or turn on 'Any Minecraft version' if this instance is on an older Minecraft than the packs list.";
    protected override string SearchingLine => "Searching CurseForge and Modrinth...";
    protected override string InstallLabel => "Install";
    protected override string NoScreenshotsLine => "This pack published no screenshots.";
    protected override string NoLinksLine => "This project exposes no extra links.";

    protected override Control? FilterExtras => new StackPanel { Children = { _anyVersion, _versionHint } };

    protected override void OnFiltersOpening() =>
        _versionHint.Text = TargetMcVersion() is { Length: > 0 } mc
            ? $"Off: only packs listed for Minecraft {mc}."
            : "No target instance yet, so nothing is filtered by Minecraft version.";

    protected override string? McForQuery() => _anyVersion.IsChecked == true ? null : TargetMcVersion();

    protected override Task<List<StoreChip>> BuildChipsAsync() => Task.FromResult(new List<StoreChip>
    {
        new("Both Stores", "both"), new("Modrinth", "modrinth"), new("CurseForge", "curseforge")
    });

    protected override void OnReset()
    {
        _off = 0;
        _modrinthDone = ActiveChip?.Kind == "curseforge";
        _curseDone = ActiveChip?.Kind == "modrinth";
    }

    // ── searching ────────────────────────────────────────────────────────────

    protected override async Task<StorePage> FetchAsync(StoreChip chip, StoreQuery q, int offset, CancellationToken ct)
    {
        var rows = new List<StoreRow>();
        var problems = new List<string>();
        var offline = new List<string>();

        void Blame(string store, Exception ex)
        {
            AppLog.LogError(LogName, ex);
            var why = ex is OfflineException off
                ? off.Reason ?? "the server is unreachable"
                : Connectivity.DescribeTransportFailure(ex, ct);
            if (why is { Length: > 0 }) offline.Add($"{store}: {why}");
            else problems.Add(store);
        }

        if (!_modrinthDone)
        {
            try
            {
                var chunk = await App.State.Modrinth.SearchAsync(q.Text, q.Mc, null, limit: PageSize, offset: _off,
                    projectType: "datapack", ct: ct);
                rows.AddRange(chunk.Select(Row));
                _modrinthDone = chunk.Count < PageSize;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _modrinthDone = true; Blame("Modrinth", ex); }
        }
        if (!_curseDone)
        {
            try
            {
                var chunk = await App.State.CurseForge.SearchAsync(q.Text, q.Mc, null, limit: PageSize, offset: _off,
                    classId: CurseForgeService.ClassIdDataPacks, ct: ct);
                rows.AddRange(chunk.Select(Row));
                _curseDone = chunk.Count < PageSize;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _curseDone = true; Blame("CurseForge", ex); }
        }
        _off += PageSize;

        var hasMore = !(_modrinthDone && _curseDone);
        var notes = new List<string>();
        if (offline.Count > 0) notes.Add(string.Join("  ·  ", offline));
        if (problems.Count > 0) notes.Add($"{string.Join(" and ", problems)} did not answer.");
        if (rows.Count > 0 && hasMore) notes.Add("Scroll for more.");
        var note = string.Join("  ", notes);

        string? offlineWhy = null, errorWhy = null;
        if (rows.Count == 0)
        {
            if (offline.Count > 0 && problems.Count == 0) offlineWhy = string.Join("  ·  ", offline);
            else if (problems.Count > 0 || offline.Count > 0)
                errorWhy = problems.Count + offline.Count == 2
                    ? "Neither store answered."
                    : $"{string.Join(" and ", problems.Concat(offline.Select(o => o.Split(':')[0])))} did not answer.";
        }
        return new StorePage(rows, PageSize, hasMore, note.Length > 0 ? note : null, offlineWhy, errorWhy);
    }

    private static StoreRow Row(ModSummary m) => StoreRow.ForListing(m,
        m.Source == ModSource.CurseForge
            ? $"https://www.curseforge.com/minecraft/data-packs/{(string.IsNullOrWhiteSpace(m.Slug) ? m.Id : m.Slug)}"
            : $"https://modrinth.com/datapack/{(string.IsNullOrWhiteSpace(m.Slug) ? m.Id : m.Slug)}",
        "Install",
        "Download the newest version, then pick the worlds that get it. Right-click for Choose Version...",
        $"{m.Name}\n{ModText.Store(m.Source)}\nDouble-click to install the newest version");

    // ── the picked pack ──────────────────────────────────────────────────────

    protected override async Task LoadDetailAsync(StoreRow row, CancellationToken ct)
    {
        var mod = row.Project!;
        var detail = mod.Source == ModSource.CurseForge
            ? await App.State.CurseForge.GetProjectDetailAsync(int.TryParse(mod.Id, out var cid) ? cid : 0, ct)
            : await App.State.Modrinth.GetProjectDetailAsync(mod.Id, ct);
        var text = ModText.Plain(detail.Description ?? mod.Description, detail.IsMarkdown);
        SetOverview(text.Length > 0 ? text : "(no overview)");
        SetShots(detail.Screenshots);
        // Modrinth's own detail link points at /mod/, which redirects; the row knows the data pack address.
        SetLinks(detail.Links with { WebsiteUrl = row.PageUrl });

        var versions = await DataPackVersionsAsync(mod, null, ct);
        SetVersions(versions.OrderByDescending(v => v.DatePublished).Select(v => StoreVersionRow.From(v)),
            ModText.Count(versions.Count, "version", "versions"));
    }

    /// <summary>The project's data pack builds: Modrinth's <c>datapack</c> loader, else every version
    /// (CurseForge has no loader for data packs, and some Modrinth packs do not tag one).</summary>
    private static async Task<IReadOnlyList<ModVersion>> DataPackVersionsAsync(ModSummary project, string? mc, CancellationToken ct)
    {
        if (project.Source == ModSource.Modrinth)
        {
            var tagged = await App.State.ModVersions.GetVersionsAsync(project, mc, DataPackLoader, ct: ct);
            if (tagged.Count > 0) return tagged;
        }
        return await App.State.ModVersions.GetVersionsAsync(project, mc, null, ct: ct);
    }

    protected override IEnumerable<MenuItem> RowMenuExtras(StoreRow row)
    {
        var choose = new MenuItem { Header = "Choose Version..." };
        choose.Click += (_, _) =>
        {
            ResultsList.SelectedItem = row;
            DetailTabs.SelectedItem = TabVersions;
        };
        yield return choose;
    }

    // ── installing ───────────────────────────────────────────────────────────

    protected override async Task InstallAsync(StoreRow row, StoreVersionRow? pinned)
    {
        var ct = InstallToken;
        var mod = row.Project!;
        Say($"Finding {row.Title}...");

        var version = pinned?.Tag as ModVersion;
        if (version is null)
        {
            var matching = await DataPackVersionsAsync(mod, TargetMcVersion(), ct);
            version = matching.FirstOrDefault(v => ZipOf(v) is not null)
                      ?? (await DataPackVersionsAsync(mod, null, ct)).FirstOrDefault(v => ZipOf(v) is not null);
        }
        if (version is null) { Say("That pack has no downloadable data pack (.zip) version."); return; }

        var zip = ZipOf(version);
        if (zip is null)
        {
            Say($"{version.VersionNumber} has no .zip file - it may be the mod build. Pick another version.");
            return;
        }
        var file = await StoreFiles.ResolveFileAsync(mod, version, zip);
        if (file is null || string.IsNullOrWhiteSpace(file.DownloadUrl))
        {
            Say("No download link for that pack - install it from its site instead.");
            return;
        }
        var fileName = Path.GetFileName(file.Filename);
        if (!PathSafety.IsSafeFileName(fileName))
        {
            AppLog.Log(LogName, $"Skipped {row.Title}: its file name is not a plain name: {file.Filename}");
            Say("Download failed: the store gave a file name that cannot be used.", danger: true);
            return;
        }

        // The store's file name: it becomes the pack's id in level.dat ("file/<name>") and in /datapack commands.
        using var staged = StagedFile.Plain(fileName);
        await DownloadAsync(file.DownloadUrl, staged.FilePath, $"Downloading {row.Title}...", ct);
        EndDownloadUi();

        var target = await DataPackTargetCard.ShowAsync(MainWindow.Current, new DataPackTargetRequest(
            _packs, DisplayTargetPackId, _preferredWorldDir, row.Title, staged.FilePath, version.GameVersions));
        if (target is null) { Say("Nothing was installed - the download was thrown away."); return; }

        var summary = await Task.Run(() => DataPackTargetCard.Place(target, staged.FilePath), ct);
        LastTargetPackId = target.Pack.Id;
        Say(summary);
        RaiseInstalled(target.Pack.Id);
    }

    /// <summary>The version's zip: the primary file when it is one, else the first zip listed.</summary>
    private static ModVersionFile? ZipOf(ModVersion version)
    {
        static bool IsZip(ModVersionFile f) => f.Filename.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        return version.Files.FirstOrDefault(f => f.IsPrimary && IsZip(f)) ?? version.Files.FirstOrDefault(IsZip);
    }
}
