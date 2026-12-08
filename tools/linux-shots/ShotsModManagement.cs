using Avalonia.Controls;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for Modpack Management and the export card: "mgmt-list" (the list, a search, a
/// multi-selection with its bar), "mgmt-categories", "mgmt-graph" and "export-card".</summary>
/// <remarks>The jars are seeded as ShotsMods does, in the Hearthstone Valley instance; the stores are out
/// of reach, so no update check or export plan ever answers.</remarks>
public static class ShotsModManagement
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");

    public static bool TryRun(string name)
    {
        Avalonia.Threading.AvaloniaSynchronizationContext.InstallIfNeeded();
        switch (name)
        {
            case "mgmt-list": Open(tab: 0); return true;
            case "mgmt-categories": Open(tab: 2); return true;
            case "mgmt-graph": Open(tab: 1); return true;
            case "export-card": ExportCard(); return true;
            default: return false;
        }
    }

    private static PackDetail Pack(Guid id) => Await(App.State.Api.GetPackAsync(id), 8000)
        ?? throw new InvalidOperationException("The fake server has no instance " + id);

    private static T? Await<T>(Task<T> task, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump(50);
        return task.IsCompletedSuccessfully ? task.Result : default;
    }

    private static void Seed(Guid packId)
    {
        var dir = Path.Combine(App.State.Packs.GameDir(packId), "mods");
        Directory.CreateDirectory(dir);
        string[] files =
        [
            "farmersdelight-1.21.1-1.2.7.jar", "supplementaries-1.21-3.1.21-neoforge.jar", "Jade-1.21.1-NeoForge-15.10.0.jar",
            "create-1.21.1-6.0.4.jar", "sophisticatedbackpacks-1.21.1-3.23.4.jar", "appleskin-neoforge-mc1.21-3.0.6.jar",
            "jei-1.21.1-neoforge-19.21.0.247.jar", "AmbientSounds_NEOFORGE_v6.1.4_mc1.21.1.jar.disabled", "lanterntweaks-0.4.jar"
        ];
        var n = 0;
        foreach (var f in files)
        {
            var path = Path.Combine(dir, f);
            if (File.Exists(path)) continue;
            var bytes = new byte[4096 + 977 * n++];
            new Random(f.GetHashCode()).NextBytes(bytes);
            File.WriteAllBytes(path, bytes);
        }
        // A folder or two beside mods, for the export tree.
        foreach (var d in new[] { "config", "saves", "shaderpacks", "resourcepacks" })
        {
            var folder = Path.Combine(App.State.Packs.GameDir(packId), d);
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "sample.txt");
            if (!File.Exists(file)) File.WriteAllText(file, d + " sample");
        }
    }

    private static void Open(int tab)
    {
        var pack = Pack(Hearthstone);
        Seed(pack.Id);
        var meta = App.State.ModMetadata;
        if (tab == 2 && meta.Categories(pack.Id).Count(c => !c.Builtin) == 0)
        {
            meta.AddCategory(pack.Id, "Tech", "#4FC3F7");
            meta.AddCategory(pack.Id, "Food", "#81C784");
        }
        var page = new ModManagementPage(pack);
        Shell.Navigate(page, clearHistory: true);
        Pump(3500);
        if (tab == 0)
        {
            Shoot("mgmt-list");
            if (page.FindControl<TextBox>("SearchBox") is { } search)
            {
                search.Text = "a";
                Pump(500);
                Shoot("mgmt-list-search");
                search.Text = "";
                Pump(300);
            }
            return;
        }
        if (page.FindControl<TabControl>("Tabs") is { } tabs)
        {
            tabs.SelectedIndex = tab;
            Pump(2500);
        }
        Shoot(tab == 1 ? "mgmt-graph" : "mgmt-categories");
    }

    private static void ExportCard()
    {
        var pack = Pack(Hearthstone);
        Seed(pack.Id);
        Shell.Navigate(new InstancePage(pack.Id, pack.Name), clearHistory: true);
        Pump(2500);
        _ = ExportPackCard.ShowAsync(pack);
        Pump(3500);
        Shoot("export-card");
    }
}
