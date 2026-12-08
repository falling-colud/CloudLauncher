using Avalonia.Controls;
using Avalonia.Layout;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// "Download shader packs": CurseForge and Modrinth paged side by side (one store failing does not lose the
/// other's results), the destination asked after the download. Opened with the instances a pack may go to
/// and the one to tick first. The Windows launcher's ShaderBrowserView.
/// </summary>
public sealed class ShaderBrowserPage : StoreBrowserPage
{
    private readonly List<PackSummary> _packs;
    private readonly CheckBox _anyVersion = new() { Content = "Any Minecraft version" };
    private readonly TextBlock _versionHint = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new(0, 6, 0, 10) };
    private int _off;
    private bool _modrinthDone;
    private bool _curseDone;

    /// <param name="preferredTarget">The instance the Shaders page was filtered to. It starts ticked and
    /// sets the Minecraft version filter.</param>
    public ShaderBrowserPage(IReadOnlyList<PackSummary> packs, Guid? preferredTarget)
    {
        _packs = packs.ToList();
        LastTargetPackId = preferredTarget is { } id && _packs.Any(p => p.Id == id) ? id : null;
        ToolTip.SetTip(_anyVersion, "Off: only packs listed for the target instance's Minecraft version");
        _versionHint.Classes.Add("caption");
    }

    /// <summary>The instance the user last chose here, so the page that opened this does not ask again.</summary>
    public Guid? LastTargetPackId { get; private set; }

    private Guid? DisplayTargetPackId => LastTargetPackId ?? (_packs.Count == 1 ? _packs[0].Id : null);

    private string NameOf(Guid? id) =>
        id is null ? "an instance you pick" : _packs.FirstOrDefault(p => p.Id == id)?.Name ?? "the instance";

    private string? TargetMcVersion() => _packs.FirstOrDefault(p => p.Id == DisplayTargetPackId)?.MinecraftVersion;

    protected override string PageTitle => "Download Shader Packs";
    protected override string PageSubtitle =>
        "CurseForge and Modrinth, searched together - a pack listed on only one of them still shows up.";
    protected override string SearchWatermark => "Search Shader Packs";
    protected override string PlaceholderLine =>
        "Pick a result to see its screenshots, description, links and versions - a shader pack is chosen on how it looks.";
    protected override string LogName => "shader-browser";
    public override ShellNav Nav => ShellNav.Shaders;
    protected override bool SearchLive => false;
    protected override bool HasMcFilter => false;
    protected override bool ScreenshotsFirst => true;
    protected override string EmptyTitle => "No shader packs matched";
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
        // A store the chip leaves out counts as done before the first page.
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
                    projectType: "shader", ct: ct);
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
                    classId: CurseForgeService.ClassIdShaders, ct: ct);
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
        if (rows.Count > 0) notes.Add(hasMore ? "Scroll for more." : "");
        var note = string.Join("  ", notes.Where(n => n.Length > 0));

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
        StoreFiles.ProjectUrl(m, "shaders", "shader"), "Install",
        "Download the newest version, then tick the instances that get it - or none, and the launcher keeps it for later. Right-click for Choose Version...",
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
        SetLinks(detail.Links);

        var versions = await App.State.ModVersions.GetVersionsAsync(mod, ct: ct);
        SetVersions(versions.OrderByDescending(v => v.DatePublished).Select(v => StoreVersionRow.From(v)),
            ModText.Count(versions.Count, "version", "versions"));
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
            // Shaders depend on the Minecraft version, not the loader; a pack that does not tag its versions
            // can still be installed from the unfiltered list.
            var matching = await App.State.ModVersions.GetVersionsAsync(mod, TargetMcVersion(), null, ct: ct);
            version = matching.FirstOrDefault() ?? (await App.State.ModVersions.GetVersionsAsync(mod, ct: ct)).FirstOrDefault();
        }
        if (version is null) { Say("That pack has no downloadable version."); return; }

        var file = await StoreFiles.ResolveFileAsync(mod, version);
        if (file is null || string.IsNullOrWhiteSpace(file.DownloadUrl))
        {
            Say("No download link for that pack - install it from its site instead.");
            return;
        }

        // The store's file name: Iris writes it into iris.properties and the Shaders page lists it.
        using var staged = StagedFile.For(LibraryKind.ShaderPack, Path.GetFileName(file.Filename));
        if (!PathSafety.IsSafeFileName(staged.FileName))
        {
            Say("Download failed: the store gave a file name that cannot be used.", danger: true);
            return;
        }
        await DownloadAsync(file.DownloadUrl, staged.FilePath, $"Downloading {row.Title}...", ct);
        EndDownloadUi();

        var outcome = await ImportContentCard.ShowAsync(MainWindow.Current, new ImportRequest(
            ImportContentKind.ShaderPack, _packs, PreferredPackId: DisplayTargetPackId,
            PrePickedPath: staged.FilePath, SourceIsFixed: true,
            OriginSource: version.Source, OriginProjectId: mod.Id,
            OriginVersionId: version.Id, OriginVersionNumber: version.VersionNumber));
        if (outcome is null) { Say("Nothing was installed - the download was thrown away."); return; }

        var targets = _packs.Where(p => outcome.Targets.Contains(p.Id)).ToList();
        var summary = outcome.Summary;
        if (!outcome.AddedToLibrary)
            // No library copy: the card put it straight into each instance, so the provenance goes here.
            foreach (var target in targets)
                App.State.Shaders.RecordProvenance(target.Id, staged.FileName, version.Source, mod.Id, version.Id,
                    version.VersionNumber);

        if (targets.Count > 0)
        {
            LastTargetPackId = targets[0].Id;
            foreach (var t in targets) RaiseInstalled(t.Id);
        }
        Say(summary + LoaderWarning(targets));
    }

    private string LoaderWarning(IReadOnlyList<PackSummary> targets)
    {
        if (targets.Count == 0) return "";
        var without = targets.Where(p => SafeLoader(p.Id, p.Name) == ShaderLoader.None).Select(p => p.Name).ToList();
        return without.Count == 0
            ? "  ·  Use it from the Shaders page."
            : $"  ·  {string.Join(", ", without)} still needs Iris (or Oculus) before a shader will load.";
    }

    private static ShaderLoader SafeLoader(Guid packId, string packName)
    {
        try { return App.State.Shaders.DetectLoader(packId, packName); }
        catch { return ShaderLoader.Iris; }   // unknown is not "none": never warn on a guess
    }
}
