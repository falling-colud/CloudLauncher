using System.IO.Compression;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the import card and the ways into hosted content: "import-library",
/// "import-where", "import-store", "import-host", "hosted-mod-hub", "hosted-mod-menu", "hosted-bundle-new".</summary>
public static class ShotsImport
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");

    public static bool TryRun(string name)
    {
        switch (name)
        {
            case "import-library": Library(name, null); return true;
            case "import-where": Library(name, MakeZip("Soft Ores")); return true;
            case "import-store": Store(name); return true;
            case "import-host": Host(name); return true;
            case "hosted-mod-hub": Hub(name); return true;
            case "hosted-mod-menu": Menu(name); return true;
            case "hosted-bundle-new": NewBundle(name); return true;
            default: return false;
        }
    }

    private static string MakeZip(string stem, bool shader = false)
    {
        var dir = Path.Combine(Path.GetTempPath(), "import-shots");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, stem.Replace(' ', '-') + ".zip");
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var w = new StreamWriter(zip.CreateEntry(shader ? "shaders/final.fsh" : "pack.mcmeta").Open()))
            w.Write(shader ? "// shader" : "{\"pack\":{\"pack_format\":34,\"description\":\"x\"}}");
        return path;
    }

    private static string MakeJar(string file)
    {
        var dir = Path.Combine(Path.GetTempPath(), "import-shots");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, file);
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var w = new StreamWriter(zip.CreateEntry("META-INF/neoforge.mods.toml").Open())) w.Write("modLoader=\"javafml\"");
        return path;
    }

    private static T? Await<T>(Task<T> task, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump(50);
        return task.IsCompletedSuccessfully ? task.Result : default;
    }

    private static void Click(string text)
    {
        var button = Find<Button>(Shell).FirstOrDefault(b => b.IsVisible && b.IsEnabled && (b.Content as string) == text);
        if (button is null) { Log("no button " + text); return; }
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(600);
    }

    private static void Escape()
    {
        Shell.RaiseEvent(new Avalonia.Input.KeyEventArgs
        {
            RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
            Key = Avalonia.Input.Key.Escape
        });
        Pump(300);
    }

    /// <summary>The card from a library page, through the page's own import wiring.</summary>
    private static void Library(string name, string? picked)
    {
        var page = new ResourcePacksPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(3500);
        var method = typeof(ContentLibraryPage).GetMethod("ImportViaCardAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        _ = (Task)method.Invoke(page, [picked])!;
        Pump(1500);
        Shoot(name);
        Escape();
    }

    /// <summary>The card as a store browser opens it: the download is the file, its origin is recorded.</summary>
    private static void Store(string name)
    {
        var zip = MakeZip("Valley Shaders", shader: true);
        var packs = Await(CloudLauncher.App.State.Api.ListPacksAsync(), 8000) ?? [];
        _ = ImportContentCard.ShowAsync(Shell, new ImportRequest(ImportContentKind.ShaderPack, packs,
            PreferredPackId: Hearthstone, PrePickedPath: zip, SourceIsFixed: true,
            OriginSource: ModSource.Modrinth, OriginProjectId: "valley", OriginVersionId: "v1", OriginVersionNumber: "1.2.0"));
        Pump(2000);
        Shoot(name);
        Escape();
    }

    /// <summary>With "Also publish this to CloudLauncher" ticked, on the publish step.</summary>
    private static void Host(string name)
    {
        var jar = MakeJar("lantern-tweaks-1.4.0.jar");
        var packs = Await(CloudLauncher.App.State.Api.ListPacksAsync(), 8000) ?? [];
        _ = ImportContentCard.ShowAsync(Shell, new ImportRequest(ImportContentKind.Mod, packs,
            PreferredPackId: Hearthstone, PrePickedPath: jar));
        Pump(1500);
        Click("Publish It Online...");
        if (Find<CheckBox>(Shell).FirstOrDefault(c => (c.Content as string) == "Also publish this to CloudLauncher") is { } box)
            box.IsChecked = true;
        Pump(800);
        Shoot(name);
        Escape();
    }

    /// <summary>The mod browser's CloudLauncher chip: mods people host.</summary>
    private static void Hub(string name)
    {
        var pack = Await(CloudLauncher.App.State.Api.GetPackAsync(Hearthstone), 8000)!;
        var page = new ModBrowserPage(pack);
        Shell.Navigate(page, clearHistory: true);
        Pump(2500);
        if (Find<Button>(page).FirstOrDefault(b => b.Name == "CloudChip") is { } chip)
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(3000);
        if (Find<ListBox>(page).FirstOrDefault(l => l.Name == "ResultsList") is { } list)
        {
            Log("CHECK hosted rows=" + list.Items.OfType<ModBrowseRow>().Count(r => r.Hosted is not null));
            list.SelectedIndex = 0;
        }
        Pump(1200);
        Shoot(name);
    }

    private sealed class Host2 : UserControl, IShellPage
    {
        public Host2(Control body) => Content = body;
        public ShellNav Nav => ShellNav.Instances;
    }

    /// <summary>The right-click menu on a jar no store knows: "Create Hosted Mod From Jar".</summary>
    private static void Menu(string name)
    {
        var pack = Await(CloudLauncher.App.State.Api.GetPackAsync(Hearthstone), 8000)!;
        var dir = Path.Combine(CloudLauncher.App.State.Packs.GameDir(pack.Id), "mods");
        Directory.CreateDirectory(dir);
        File.Copy(MakeJar("mystery-mod-1.0.jar"), Path.Combine(dir, "mystery-mod-1.0.jar"), true);
        var view = new InstanceModsView(pack);
        Shell.Navigate(new Host2(view), clearHistory: true);
        Pump(4000);
        var mod = (Find<ListBox>(view).FirstOrDefault()?.ItemsSource?.Cast<PackMod>() ?? []).FirstOrDefault(m => m.FileName.StartsWith("mystery"));
        if (mod is null) { Log("no mystery mod"); return; }
        var ctx = new ModOptionsContext
        {
            PackId = pack.Id,
            Inventory = CloudLauncher.App.State.ModInventory,
            OnReveal = _ => { },
            OnDelete = _ => { },
            OnCreateHostedMod = _ => { }
        };
        var anchor = Find<ListBox>(view).First();
        ModOptionsMenu.Build(mod, ctx).ShowAt(anchor);
        Pump(900);
        Shoot(name);
        Escape();
    }

    private static void NewBundle(string name)
    {
        Shell.Navigate(BundleDetailPage.ForNew(BundleKind.ShaderPack), clearHistory: true);
        Pump(1500);
        Shoot(name);
    }
}
