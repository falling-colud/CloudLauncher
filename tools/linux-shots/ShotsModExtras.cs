using Avalonia.Controls;
using Avalonia.Interactivity;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the last Modpack Management pieces: "extras-review" (the Update All review card),
/// "extras-progress" (the progress card), "extras-configs-tab" (the pinned Configs tab),
/// "extras-graph-mgmt" and "extras-graph-hub" (the dependency graph canvas), "extras-changelog" (the
/// version changelog card).</summary>
/// <remarks>The stores are out of reach, so the updates are fed to the mods by hand and their changelogs
/// ride on the versions themselves.</remarks>
public static class ShotsModExtras
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");

    public static bool TryRun(string name)
    {
        Avalonia.Threading.AvaloniaSynchronizationContext.InstallIfNeeded();
        switch (name)
        {
            case "extras-review": Review(progress: false); return true;
            case "extras-progress": Review(progress: true); return true;
            case "extras-configs-tab": ConfigsTab(); return true;
            case "extras-graph-mgmt": GraphMgmt(); return true;
            case "extras-graph-hub": GraphHub(); return true;
            case "extras-changelog": Changelog(); return true;
            default: return false;
        }
    }

    private static T? Await<T>(Task<T> task, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump(50);
        return task.IsCompletedSuccessfully ? task.Result : default;
    }

    private static PackDetail Pack() => Await(App.State.Api.GetPackAsync(Hearthstone), 8000)
        ?? throw new InvalidOperationException("The fake server has no instance " + Hearthstone);

    // ── seeded mods ──────────────────────────────────────────────────────────

    private sealed record Installed(string File, ModSummary? Mod, string Version, bool Enabled = true);

    private static ModSummary MR(string id, string slug, string name, string author) =>
        new(id, slug, name, author, null, 0, null, ModSource.Modrinth, []);

    private static ModSummary CF(string id, string slug, string name, string author) =>
        new(id, slug, name, author, null, 0, null, ModSource.CurseForge, []);

    private static readonly Installed[] FakeInstalled =
    [
        new("farmersdelight-1.21.1-1.2.7.jar", CF("398521", "farmers-delight", "Farmer's Delight", "vectorwing"), "1.2.7"),
        new("supplementaries-1.21-3.1.21-neoforge.jar", MR("fFEIiSDQ", "supplementaries", "Supplementaries", "MehVahdJukaar"), "1.21-3.1.21"),
        new("Jade-1.21.1-NeoForge-15.10.0.jar", MR("nvQzSEkH", "jade", "Jade", "Snownee"), "15.10.0+neoforge"),
        new("create-1.21.1-6.0.4.jar", CF("328085", "create", "Create", "simibubi"), "6.0.4"),
        new("sophisticatedbackpacks-1.21.1-3.23.4.jar", CF("422301", "sophisticated-backpacks", "Sophisticated Backpacks", "P3pp3rF1y"), "3.23.4.1197"),
        new("appleskin-neoforge-mc1.21-3.0.6.jar", MR("EsAfCjCV", "appleskin", "AppleSkin", "squeek502"), "3.0.6+mc1.21"),
        new("jei-1.21.1-neoforge-19.21.0.247.jar", CF("238222", "jei", "Just Enough Items (JEI)", "mezz"), "19.21.0.247"),
        new("lanterntweaks-0.4.jar", null, ""),
    ];

    private static ModVersion Version(ModSummary mod, string number, int daysAgo, string? changelog = null,
        string channel = "release", params ModSummary[] needs) =>
        new(mod.Source == ModSource.CurseForge ? $"{mod.Id}:{5_000_000 + Math.Abs(number.GetHashCode()) % 900_000}" : mod.Id + "-" + number,
            number, number, ["1.21.1"], ["neoforge"], channel, DateTimeOffset.UtcNow.AddDays(-daysAgo), 1000, changelog, mod.Source,
            [new ModVersionFile($"{mod.Slug}-{number}.jar", "", 180_000, null, true)],
            needs.Select(n => new ModDependency(n.Id, null, n.Source, "required", null)).ToList());

    /// <summary>Who needs whom among the seeded mods, so the graph has links to draw.</summary>
    private static ModSummary[] Needs(string slug) => slug switch
    {
        "supplementaries" => [Mod("jade")],
        "appleskin" => [Mod("jade")],
        "create" => [Mod("jei")],
        "sophisticated-backpacks" => [Mod("jei"), Mod("create")],
        "farmers-delight" => [Mod("create")],
        _ => []
    };

    private static ModSummary Mod(string slug) => FakeInstalled.First(f => f.Mod?.Slug == slug).Mod!;

    private static void Seed(Guid packId)
    {
        var dir = Path.Combine(App.State.Packs.GameDir(packId), "mods");
        Directory.CreateDirectory(dir);
        var n = 0;
        foreach (var m in FakeInstalled)
        {
            var path = Path.Combine(dir, m.Enabled ? m.File : m.File + ".disabled");
            if (!File.Exists(path))
            {
                var bytes = new byte[4096 + 977 * n++];
                new Random(m.File.GetHashCode()).NextBytes(bytes);
                File.WriteAllBytes(path, bytes);
            }
            if (m.Mod is not { } mod) continue;
            var (sha512, fingerprint) = ModFingerprintCache.ComputeHashes(path);
            App.State.ModFingerprints.Store(path, sha512, fingerprint, new CachedModMatch { Mod = mod, Version = Version(mod, m.Version, 40, null, "release", Needs(mod.Slug)) });
        }
        App.State.ModFingerprints.Flush();
    }

    private static List<PackMod> Rows(Control page) =>
        page.FindControl<ItemsControl>("ModItems")?.ItemsSource?.Cast<object>().OfType<PackMod>().ToList() ?? [];

    // ── update review and progress ───────────────────────────────────────────

    private static void Review(bool progress)
    {
        var pack = Pack();
        Seed(pack.Id);
        var page = new ModManagementPage(pack);
        Shell.Navigate(page, clearHistory: true);
        Pump(4000);
        var rows = Rows(page);
        Log("CHECK rows=" + rows.Count);
        var notes = new Dictionary<string, (string From, string To, string Notes, string Channel)>
        {
            ["Jade"] = ("15.10.0+neoforge", "15.10.2+neoforge", "## 15.10.2\n- Fixed the tooltip flicker on moving blocks.\n- Added a **compact** mode for the health bar.\n\n## 15.10.1\n- Fixed a crash with Create contraptions.", "release"),
            ["Create"] = ("6.0.4", "6.0.6", "<p>Fixed belts dropping items on chain conveyors.</p><ul><li>Smoother train acceleration</li><li>New wrench tooltip</li></ul>", "release"),
            ["AppleSkin"] = ("3.0.6+mc1.21", "3.0.7+mc1.21", "Saturation overlay now respects the HUD scale.", "beta"),
            ["Supplementaries"] = ("1.21-3.1.21", "1.21-3.2.0", "Added the Wind Vane rework.", "release"),
        };
        foreach (var mod in rows)
        {
            if (!notes.TryGetValue(mod.DisplayName, out var n) || mod.PrimaryMod is null) continue;
            mod.LatestVersion = Version(mod.PrimaryMod, n.To, 2, n.Notes, n.Channel);
        }
        // One locked, one marked risky: both start unticked.
        var supp = rows.FirstOrDefault(m => m.DisplayName == "Supplementaries");
        if (supp is not null) supp.Meta.UpdateLocked = true;
        var apple = rows.FirstOrDefault(m => m.DisplayName == "AppleSkin");
        if (apple is not null) apple.Meta.UpdateIncompatible = true;
        Pump(500);

        if (page.FindControl<Button>("UpdateAllButton") is not { } button) { Log("FAIL no UpdateAllButton"); return; }
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(1800);
        Log("CHECK card open=" + Shell.IsCardOpen);
        Shoot("review-card");
        if (!progress) { Escape(); return; }

        // Run it: the stores are out of reach, so the rows fail fast, but the card is the one a run shows.
        var go = Find<Button>(Shell).FirstOrDefault(b => b.Content is string t && t.StartsWith("Update ") && t.EndsWith("Selected"));
        if (go is null) { Log("FAIL no Update Selected button"); return; }
        go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(500);
        Shoot("progress-card");
        Pump(6000);
        Shoot("progress-card-done");
        // As on Windows, a finished run with failures waits for Close (no Escape, no backdrop click).
        var close = Find<Button>(Shell).FirstOrDefault(b => b.IsVisible && b.Content is "Close");
        if (close is null) { Log("FAIL no Close button on the finished progress card"); Escape(); return; }
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(400);
        if (Shell.IsCardOpen) Log("FAIL the progress card stayed open after Close");
    }

    private static void Press(Avalonia.Input.Key key)
    {
        Shell.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = key });
        Pump(100);
    }

    private static void Escape()
    {
        Press(Avalonia.Input.Key.Escape);
        Pump(400);
    }

    // ── the pinned Configs tab ───────────────────────────────────────────────

    private static void ConfigsTab()
    {
        var pack = Pack();
        Seed(pack.Id);
        var cfg = Path.Combine(App.State.Packs.GameDir(pack.Id), "config");
        Directory.CreateDirectory(cfg);
        var file = Path.Combine(cfg, "jade.json");
        if (!File.Exists(file)) File.WriteAllText(file, "{\n  \"general\": { \"show_blocks\": true }\n}\n");
        var page = new ModManagementPage(pack);
        Shell.Navigate(page, clearHistory: true);
        Pump(2500);
        if (page.FindControl<TabControl>("Tabs") is { } tabs)
        {
            var index = tabs.Items.OfType<TabItem>().ToList().FindIndex(t => t.Header as string == "Configs");
            Log("CHECK Configs tab index=" + index);
            tabs.SelectedIndex = index;
            Pump(6000);
        }
        Shoot("configs-tab");
    }

    private static void Dress(IEnumerable<PackMod> rows)
    {
        // Categories, a priority and a note, so the graph shows what a real pack's would.
        foreach (var m in rows)
        {
            m.Meta.Categories.Clear();
            switch (m.DisplayName)
            {
                case "Create": case "Sophisticated Backpacks": m.Meta.Categories.Add("Tech"); m.Meta.ContentSize = 3; break;
                case "Farmer's Delight": m.Meta.Categories.Add("Food"); m.Meta.ContentSize = 2; break;
                case "Jade": case "AppleSkin": m.Meta.Categories.Add("Quality of Life"); m.Meta.ContentSize = 1; break;
            }
            if (m.DisplayName == "Create") m.Meta.Priority = 2;
        }
    }

    private static void GraphMgmt()
    {
        var pack = Pack();
        Seed(pack.Id);
        var page = new ModManagementPage(pack);
        Shell.Navigate(page, clearHistory: true);
        Pump(4000);
        Dress(Rows(page));
        var tabs = page.FindControl<TabControl>("Tabs");
        if (tabs is null) { Log("FAIL no Tabs"); return; }
        tabs.SelectedIndex = 1;
        Pump(2500);
        Shoot("graph-mgmt-categories");

        var tab = Find<ModGraphTab>(page).FirstOrDefault();
        var combo = tab is null ? null : Find<ComboBox>(tab).FirstOrDefault();
        var find = tab is null ? null : Find<TextBox>(tab).FirstOrDefault();
        if (combo is null || find is null) { Log("FAIL no graph toolbar"); return; }
        combo.SelectedIndex = 1;
        Pump(1500);
        Shoot("graph-mgmt-dependencies");
        combo.SelectedIndex = 2;
        Pump(1500);
        Shoot("graph-mgmt-circles");
        combo.SelectedIndex = 0;
        Pump(800);
        find.Text = "jade";
        Pump(800);
        Shoot("graph-mgmt-find");
        find.Text = "";
        Pump(300);
    }

    private static void GraphHub()
    {
        var pack = Pack();
        Seed(pack.Id);
        var page = new ModsPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(7000);
        if (page.FindControl<TabControl>("Tabs") is { } tabs) tabs.SelectedIndex = 2;
        Pump(3500);
        Shoot("graph-hub");
        var tab = Find<ModGraphTab>(page).FirstOrDefault();
        if (tab is not null && Find<ComboBox>(tab).FirstOrDefault() is { } combo)
        {
            combo.SelectedIndex = 1;
            Pump(1500);
            Shoot("graph-hub-dependencies");
            combo.SelectedIndex = 0;
            Pump(500);
        }
    }
    private static void Changelog()
    {
        var pack = Pack();
        var page = new ModBrowserPage(pack, new ChangelogCatalog());
        Shell.Navigate(page, clearHistory: true);
        Pump(3000);
        var results = Find<ListBox>(page).FirstOrDefault(l => l.Name == "ResultsList");
        if (results is null) { Log("changelog: no results list"); return; }
        results.SelectedIndex = 0;
        Pump(2500);
        var versions = Find<ListBox>(page).FirstOrDefault(l => l.Name == "VersionsList");
        if (versions is null) { Log("changelog: no versions list"); return; }
        Log("CHECK versions=" + versions.ItemCount);
        versions.SelectedIndex = 0;
        Pump(1500);
        Shoot("changelog-pane");
        versions.SelectedIndex = 3;
        Pump(1500);
        Shoot("changelog-pane-empty");
        versions.SelectedIndex = 1;
        Pump(1500);
        // The card, as the context menu's View Changelog brings it up.
        var vs = versions.Items.OfType<ModBrowseVersionRow>().Select(r => r.Source).ToList();
        var mod = Mod("jade");
        var shown = VersionChangelogCard.ShowAsync("Jade", vs, 1, mod); shown.ContinueWith(t => Log("card task: " + t.Status + " " + t.Exception?.GetBaseException().Message));
        Pump(1500);
        Shoot("changelog-card");
        Press(Avalonia.Input.Key.Right);
        Pump(800);
        Shoot("changelog-card-next");
    }

    private sealed class ChangelogCatalog : ModCatalog
    {
        private static readonly ModSummary Jade = Mod("jade");

        public override Task<List<ModSummary>> SearchAsync(ModSource store, string query, string? mc, string? loader,
            ModSort sort, int offset, int limit, bool modpacks, CancellationToken ct) =>
            Task.FromResult(new List<ModSummary> { Jade });

        public override Task<IReadOnlyList<ModVersion>> VersionsAsync(ModSummary mod, string? mc, string? loader, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ModVersion>>(
            [
                Version(mod, "15.10.2", 2, "## Fixed\n\n- The tooltip no longer flickers on moving blocks\n- Waystones show their name again\n\n## Changed\n\n- Faster block entity scans"),
                Version(mod, "15.10.1-beta", 6, "Beta build: tries the new overlay layout.\n\n- Overlay can sit at the top\n- More colours", "beta"),
                Version(mod, "15.10.0", 20, "First release for 1.21.1.\n\n- Ported from 1.20.1\n- New config screen"),
                Version(mod, "15.9.4", 41),
            ]);

        public override Task<ModProjectDetail> DetailAsync(ModSummary mod, CancellationToken ct) =>
            Task.FromResult(new ModProjectDetail("## Jade\n\nShows what you are looking at.", new ModProjectLinks(null, null, null, null, null), [], IsMarkdown: true));

        public override Task<ModSummary?> CounterpartAsync(ModSummary mod, CancellationToken ct) => Task.FromResult<ModSummary?>(null);
    }
}
