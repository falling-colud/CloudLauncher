using System.IO.Compression;
using Avalonia.Controls;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the instance page's Resources, Shaders and Worlds tabs: "tab-resources",
/// "tab-shaders", "tab-worlds", "tab-datapacks". Each puts a few files into the fake instance
/// "Hearthstone Valley" inside the harness profile first.</summary>
public static class ShotsInstanceTabsB
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");
    private const string Name = "Hearthstone Valley";

    public static bool TryRun(string name)
    {
        Action? scenario = name switch
        {
            "tab-resources" => Resources,
            "tab-shaders" => Shaders,
            "tab-worlds" => Worlds,
            "tab-datapacks" => DataPacks,
            _ => null
        };
        if (scenario is null) return false;
        scenario();
        return true;
    }

    private static string GameDir => App.State.Packs.GameDir(Hearthstone, Name);

    private static void Zip(string path, params (string Entry, string Text)[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, text) in entries)
        {
            using var w = new StreamWriter(zip.CreateEntry(entry).Open());
            w.Write(text);
        }
    }

    private static TabControl OpenTab(int index)
    {
        Shell.NavigateToInstances();
        Pump(1000);
        var page = new InstancePage(Hearthstone, Name);
        Shell.Navigate(page);
        Pump(2000);
        var tabs = page.FindControl<TabControl>("Tabs")!;
        tabs.SelectedIndex = index;
        Pump(1500);
        return tabs;
    }

    private static void Resources()
    {
        var dir = Path.Combine(GameDir, "resourcepacks");
        string Meta(string d) => "{\"pack\":{\"pack_format\":34,\"description\":\"" + d + "\"}}";
        Zip(Path.Combine(dir, "Faithful 64x.zip"), ("pack.mcmeta", Meta("A calm 64x upgrade")));
        Zip(Path.Combine(dir, "Soft Grass.zip"), ("pack.mcmeta", Meta("Softer grass and leaves")));
        Zip(Path.Combine(dir, "Dark Mode UI.zip"), ("pack.mcmeta", Meta("Dark menus")));
        Directory.CreateDirectory(Path.Combine(dir, "Unpacked Pack"));
        File.WriteAllText(Path.Combine(dir, "Unpacked Pack", "pack.mcmeta"), Meta("A folder pack"));
        App.State.ResourcePacks.SetActive(Hearthstone, Name, ["Faithful 64x.zip", "Dark Mode UI.zip"], "1.21.1");

        OpenTab(2);
        Shoot("tab-resources");

        // The same list filtered to what is on.
        if (Shell.CurrentPage is Control page && Find<TextBox>(page).FirstOrDefault(t => t.Name == "SearchBox") is { } search)
        {
            search.Text = "on";
            Pump(500);
            Shoot("tab-resources-on");
            search.Text = "";
            Pump(300);
        }

        // More than one row selected: the bulk bar.
        if (Shell.CurrentPage is Control p2 && Find<ListBox>(p2).FirstOrDefault(l => l.Name == "PackList") is { } list)
        {
            list.SelectAll();
            Pump(500);
            Shoot("tab-resources-selected");
        }
    }

    private static void Shaders()
    {
        var dir = App.State.Shaders.FolderFor(Hearthstone);
        Zip(Path.Combine(dir, "BSL v8.zip"), ("shaders/final.fsh", "// shader"));
        Zip(Path.Combine(dir, "Complementary Reimagined.zip"), ("shaders/final.fsh", "// shader"));
        Directory.CreateDirectory(Path.Combine(dir, "Seus Folder", "shaders"));
        File.WriteAllText(Path.Combine(dir, "Seus Folder", "shaders", "final.fsh"), "// shader");
        OpenTab(3);
        Shoot("tab-shaders");

        // One switched on, as a loader's config would say.
        try { App.State.Shaders.SetActiveShader(Hearthstone, "BSL v8.zip"); }
        catch (Exception ex) { Log("SetActiveShader: " + ex.Message); }
        if (Shell.CurrentPage is Control page && Find<Button>(page).FirstOrDefault(b => b.Name == "RefreshButton") is { } refresh)
        {
            refresh.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(800);
            Shoot("tab-shaders-active");
        }
    }

    private static void Worlds()
    {
        var saves = Path.Combine(GameDir, "saves");
        foreach (var w in new[] { "Mara's Island", "Creative Test", "Hardcore Run" })
        {
            Directory.CreateDirectory(Path.Combine(saves, w));
            File.WriteAllText(Path.Combine(saves, w, "session.lock"), "x");
        }
        OpenTab(5);
        Shoot("tab-worlds");
    }

    private static void DataPacks()
    {
        var world = Path.Combine(GameDir, "saves", "Mara's Island");
        Directory.CreateDirectory(world);
        Zip(Path.Combine(world, "datapacks", "Better Loot.zip"), ("pack.mcmeta", "{\"pack\":{\"pack_format\":48,\"description\":\"Loot tweaks\"}}"));
        Zip(Path.Combine(world, "datapacks", "No Meta.zip"), ("data/x.txt", "x"));
        OpenTab(5);
        var detail = App.State.Api.PeekPackDetail(Hearthstone)!;
        var pack = new Func<PackDetail, PackSummary>(d => new PackSummary(d.Id, d.Name, d.Description, d.OwnerId, d.OwnerUsername,
            d.Visibility, d.IsShared, d.IsEmpty, d.MinecraftVersion, d.Loader, d.LoaderVersion, d.CreatedAt, d.UpdatedAt,
            d.EffectivePermissions, d.Summary))(detail);
        var info = App.State.Worlds.ScanPack(Hearthstone, Name).First(w => w.FolderName == "Mara's Island");
        var panel = new DataPacksPanel { MaxHeight = 560 };
        _ = panel.LoadAsync(pack, info);
        var card = new Border { Width = 720, Child = panel };
        card.Classes.Add("dialog");
        var done = new TaskCompletionSource<bool>();
        _ = Shell.ShowCardAsync(card, done.Task, () => done.TrySetResult(true));
        Pump(1500);
        Shoot("tab-datapacks");
        done.TrySetResult(true);
        Pump(300);
    }
}
