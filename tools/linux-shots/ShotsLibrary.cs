using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the library pages: "resource-packs" (zips seeded into two fake instances and
/// the library, a folder, one pack switched on), "resource-packs-toggle" (the switch of a library row
/// clicked: the default bit flips and the row follows), "resource-packs-filter" (a search that matches
/// nothing), "shader-packs" (zips in two instances, one chosen in the library) and
/// "shader-packs-choose" (the circle of another row clicked: the slot moves).</summary>
/// <remarks>Everything is written under the harness profile's own data folder (the fake instances live
/// there), never the real one.</remarks>
public static class ShotsLibrary
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");
    private static readonly Guid Skyline = new("00000000-0000-4000-8000-000000000101");

    public static bool TryRun(string name)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        switch (name)
        {
            case "resource-packs": ResourcePacks(); return true;
            case "resource-packs-toggle": ResourcePacksToggle(); return true;
            case "resource-packs-filter": ResourcePacksFilter(); return true;
            case "shader-packs": ShaderPacks(); return true;
            case "shader-packs-choose": ShaderPacksChoose(); return true;
            default: return false;
        }
    }

    // ── resource packs ───────────────────────────────────────────────────────

    private static void SeedResourcePacks()
    {
        var game = Path.Combine(App.State.Packs.GameDir(Hearthstone), "resourcepacks");
        Directory.CreateDirectory(game);
        var other = Path.Combine(App.State.Packs.GameDir(Skyline), "resourcepacks");
        Directory.CreateDirectory(other);

        // Two in an instance, one of them only there; two in the library.
        MakePack(Path.Combine(game, "Faithful 32x.zip"), "Faithful, but twice the pixels.", 34);
        MakePack(Path.Combine(game, "Bare Bones.zip"), "Vanilla with the texture detail stripped.", 34);
        MakePack(Path.Combine(other, "Stay True.zip"), "Keeps the feel of the original textures.", 32);

        var tmp = Path.Combine(Out, "_seed");
        Directory.CreateDirectory(tmp);
        var fresh = MakePack(Path.Combine(tmp, "Mizunos 16 Craft.zip"), "A soft, hand drawn look.", 34);
        var other2 = MakePack(Path.Combine(tmp, "Programmer Art.zip"), "The old textures, back again.", 15);
        if (App.State.Library.Find(ContentLibraryService.KeyFor(LibraryKind.ResourcePack, "Mizunos 16 Craft.zip")) is null)
        {
            App.State.Library.Add(fresh, LibraryKind.ResourcePack);
            App.State.Library.Add(other2, LibraryKind.ResourcePack);
        }
        var key = ContentLibraryService.KeyFor(LibraryKind.ResourcePack, "Mizunos 16 Craft.zip");
        var policy = App.State.Library.GetDefaults(key);
        policy.Enabled = true;
        App.State.Library.SetDefaults(key, policy);

        App.State.Settings.CreateResourcePackFolder("Favourites");
        App.State.Settings.AddResourcePackToFolder("Favourites", key);
        App.State.Settings.Save();
    }

    private static string MakePack(string path, string description, int format)
    {
        if (File.Exists(path)) return path;
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var meta = zip.CreateEntry("pack.mcmeta");
        using (var w = new StreamWriter(meta.Open()))
            w.Write($"{{\"pack\":{{\"pack_format\":{format},\"description\":\"{description}\"}}}}");
        var asset = zip.CreateEntry("assets/minecraft/textures/block/stone.png");
        using (var s = asset.Open()) s.Write(new byte[2048 + path.Length * 31]);
        return path;
    }

    private static ResourcePacksPage OpenResourcePacks()
    {
        SeedResourcePacks();
        var page = new ResourcePacksPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(5000);
        return page;
    }

    private static void ResourcePacks()
    {
        var page = OpenResourcePacks();
        Log($"CHECK resource rows={Rows(page).Count} (want 5+)");
        Shoot("resource-packs");
    }

    private static void ResourcePacksToggle()
    {
        var page = OpenResourcePacks();
        var row = Rows(page).FirstOrDefault(r => r.DisplayName.StartsWith("Programmer"));
        if (row is null) { Log("FAIL no Programmer Art row"); return; }
        var before = row.IsDefault;
        var toggle = Find<ToggleSwitch>(page).FirstOrDefault(t => t.IsVisible
            && ToolTip.GetTip(t) is string tip && tip.Contains("Programmer Art"));
        Log($"CHECK switch found {toggle is not null}, default before {before}");
        toggle?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(5000);
        row = Rows(page).FirstOrDefault(r => r.DisplayName.StartsWith("Programmer"));
        Log($"CHECK default after {row?.IsDefault} (want {!before})");
        Shoot("resource-packs-toggled");
    }

    private static void ResourcePacksFilter()
    {
        var page = OpenResourcePacks();
        var box = Find<TextBox>(page).FirstOrDefault(t => t.Watermark == "Filter Packs");
        if (box is null) { Log("FAIL no search box"); return; }
        box.Text = "zzzz";
        Pump(800);
        Log($"CHECK filtered rows={Rows(page).Count} (want 0)");
        Shoot("resource-packs-filtered");
    }

    // ── shader packs ─────────────────────────────────────────────────────────

    private static void SeedShaders()
    {
        var game = App.State.Shaders.FolderFor(Hearthstone);
        Directory.CreateDirectory(game);
        var other = App.State.Shaders.FolderFor(Skyline);
        Directory.CreateDirectory(other);
        MakeShader(Path.Combine(game, "ComplementaryReimagined_r5.2.zip"));
        MakeShader(Path.Combine(other, "BSL_v8.2.zip"));

        var tmp = Path.Combine(Out, "_seed");
        Directory.CreateDirectory(tmp);
        var a = MakeShader(Path.Combine(tmp, "Photon-v1.2.zip"));
        var b = MakeShader(Path.Combine(tmp, "Rethinking Voxels.zip"));
        if (App.State.Library.Find(ContentLibraryService.KeyFor(LibraryKind.ShaderPack, "Photon-v1.2.zip")) is null)
        {
            App.State.Library.Add(a, LibraryKind.ShaderPack);
            App.State.Library.Add(b, LibraryKind.ShaderPack);
        }
        var key = ContentLibraryService.KeyFor(LibraryKind.ShaderPack, "Photon-v1.2.zip");
        var policy = App.State.Library.GetDefaults(key);
        policy.Enabled = true;
        App.State.Library.SetDefaults(key, policy);
    }

    private static string MakeShader(string path)
    {
        if (File.Exists(path)) return path;
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var e = zip.CreateEntry("shaders/gbuffers_terrain.fsh");
        using (var s = e.Open()) s.Write(new byte[6000 + path.Length * 97]);
        return path;
    }

    private static ShaderPacksPage OpenShaders()
    {
        SeedShaders();
        var page = new ShaderPacksPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(5000);
        return page;
    }

    private static void ShaderPacks()
    {
        var page = OpenShaders();
        Log($"CHECK shader rows={Rows(page).Count} (want 4+)");
        Shoot("shader-packs");
    }

    private static void ShaderPacksChoose()
    {
        var page = OpenShaders();
        var target = Rows(page).FirstOrDefault(r => r.DisplayName.StartsWith("Rethinking"));
        if (target is null) { Log("FAIL no Rethinking row"); return; }
        var choice = Find<RadioButton>(page).FirstOrDefault(t => ToolTip.GetTip(t) is string tip && tip.Contains("Rethinking"));
        Log($"CHECK circle found {choice is not null}");
        choice?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(5000);
        var chosen = Rows(page).Where(r => r.IsDefault).Select(r => r.DisplayName).ToList();
        Log($"CHECK chosen now: {string.Join(", ", chosen)} (want only Rethinking Voxels)");
        Shoot("shader-packs-chosen");
    }

    private static List<ContentLibraryRow> Rows(Control page) =>
        Find<ContentLibraryList>(page).FirstOrDefault()?.Rows.ToList() ?? [];
}
