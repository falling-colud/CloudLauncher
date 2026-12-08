using Avalonia.Controls.Primitives;
using Avalonia.Controls;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the launcher-wide Mods page: "mods-hub" (the list over three instances, a
/// folder chip, a search, a selection with its bar), "mods-hub-categories", "mods-hub-graph" and
/// "mods-hub-browse".</summary>
/// <remarks>Jars are seeded into three of the fake instances with store identities, so the Jade jar is
/// one row in two instances at two versions. The stores are out of reach, so nothing updates.</remarks>
public static class ShotsModsHub
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");
    private static readonly Guid Skyline = new("00000000-0000-4000-8000-000000000101");
    private static readonly Guid DeepDark = new("00000000-0000-4000-8000-000000000102");

    public static bool TryRun(string name)
    {
        Avalonia.Threading.AvaloniaSynchronizationContext.InstallIfNeeded();
        switch (name)
        {
            case "mods-hub": Open(0); return true;
            case "mods-hub-browse": Open(1); return true;
            case "mods-hub-graph": Open(2); return true;
            case "mods-hub-categories": Open(3); return true;
            default: return false;
        }
    }

    private static T? Await<T>(Task<T> task, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump(50);
        return task.IsCompletedSuccessfully ? task.Result : default;
    }

    private sealed record Seed(string File, ModSummary? Mod, string Version, bool Enabled = true);

    private static ModSummary MR(string id, string slug, string name, string author) =>
        new(id, slug, name, author, null, 0, "", ModSource.Modrinth, []);

    private static ModSummary CF(string id, string slug, string name, string author) =>
        new(id, slug, name, author, null, 0, "", ModSource.CurseForge, []);

    private static ModVersion Version(ModSummary mod, string number) =>
        new(mod.Source == ModSource.CurseForge ? $"{mod.Id}:{5_000_000 + Math.Abs(number.GetHashCode() % 900_000)}" : mod.Id + "-" + number,
            number, number, ["1.21.1"], ["neoforge"], "release", DateTimeOffset.UtcNow.AddDays(-40), 1000, null, mod.Source,
            [new ModVersionFile($"{mod.Slug}-{number}.jar", "", 180_000, null, true)], []);

    private static void SeedInstance(Guid packId, params Seed[] seeds)
    {
        var dir = Path.Combine(App.State.Packs.GameDir(packId), "mods");
        Directory.CreateDirectory(dir);
        var n = 0;
        foreach (var s in seeds)
        {
            var path = Path.Combine(dir, s.Enabled ? s.File : s.File + ".disabled");
            if (!File.Exists(path))
            {
                var bytes = new byte[4096 + 977 * n++];
                new Random(s.File.GetHashCode()).NextBytes(bytes);
                File.WriteAllBytes(path, bytes);
            }
            if (s.Mod is not { } mod) continue;
            var (sha512, fingerprint) = ModFingerprintCache.ComputeHashes(path);
            App.State.ModFingerprints.Store(path, sha512, fingerprint, new CachedModMatch { Mod = mod, Version = Version(mod, s.Version) });
        }
        App.State.ModFingerprints.Flush();
    }

    private static void SeedAll()
    {
        var jade = MR("nvQzSEkH", "jade", "Jade", "Snownee");
        var create = CF("328085", "create", "Create", "simibubi");
        var jei = CF("238222", "jei", "Just Enough Items (JEI)", "mezz");
        var apple = MR("EsAfCjCV", "appleskin", "AppleSkin", "squeek502");
        var farmers = CF("398521", "farmers-delight", "Farmer's Delight", "vectorwing");
        var ambient = MR("fM515JnW", "ambientsounds", "AmbientSounds", "CreativeMD");
        SeedInstance(Hearthstone,
            new("Jade-1.21.1-NeoForge-15.10.0.jar", jade, "15.10.0"),
            new("create-1.21.1-6.0.4.jar", create, "6.0.4"),
            new("farmersdelight-1.21.1-1.2.7.jar", farmers, "1.2.7"),
            new("jei-1.21.1-neoforge-19.21.0.247.jar", jei, "19.21.0.247"),
            new("lanterntweaks-0.4.jar", null, ""));
        SeedInstance(Skyline,
            new("Jade-1.21.1-NeoForge-15.9.0.jar", jade, "15.9.0"),
            new("jei-1.21.1-neoforge-19.21.0.247.jar", jei, "19.21.0.247"),
            new("appleskin-neoforge-mc1.21-3.0.6.jar", apple, "3.0.6"));
        SeedInstance(DeepDark,
            new("create-1.21.1-6.0.4.jar", create, "6.0.4", Enabled: false),
            new("AmbientSounds_NEOFORGE_v6.1.4.jar", ambient, "6.1.4"));
    }

    private static void Open(int tab)
    {
        SeedAll();
        var meta = App.State.ModMetadata;
        if (tab == 3 && meta.Categories(ModMetadataService.GlobalScope).Count(c => !c.Builtin) == 0)
        {
            meta.AddCategory(ModMetadataService.GlobalScope, "Tech", "#4FC3F7");
            meta.AddCategory(ModMetadataService.GlobalScope, "Quality of Life", "#81C784");
        }
        var folders = new ModFolderStore();
        if (folders.Names().Count == 0) folders.Create("Core");

        var page = new ModsPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(7000);
        if (tab == 0)
        {
            Shoot("mods-hub");
            if (page.FindControl<TextBox>("SearchBox") is { } search)
            {
                search.Text = "jade";
                Pump(600);
                Shoot("mods-hub-search");
                search.Text = "";
                Pump(400);
            }
            if (page.FindControl<ToggleButton>("GroupByCategoryButton") is { } group)
            {
                group.IsChecked = true;
                Pump(400);
                Shoot("mods-hub-grouped");
                group.IsChecked = false;
            }
            return;
        }
        if (page.FindControl<TabControl>("Tabs") is { } tabs)
        {
            tabs.SelectedIndex = tab;
            Pump(3000);
        }
        Shoot(tab switch { 1 => "mods-hub-browse", 2 => "mods-hub-graph", _ => "mods-hub-categories" });
    }
}
