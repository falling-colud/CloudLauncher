using Avalonia.Controls;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the File Management page: "files-page" (Files tab and the instance's own entry
/// point), "files-editor", "files-cleanup", "files-compare", "files-share" and "files-hosting".</summary>
public static class ShotsFileManagement
{
    private static readonly Guid Hearthstone = G(100);
    private const string Name = "Hearthstone Valley";

    private static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");

    public static bool TryRun(string name)
    {
        Action? scenario = name switch
        {
            "files-page" => Files,
            "files-editor" => Editor,
            "files-cleanup" => Cleanup,
            "files-compare" => Compare,
            "files-share" => () => OneTab("files-share", FileManagementTab.Share),
            "files-hosting" => () => OneTab("files-hosting", FileManagementTab.Hosting),
            "files-share-local" => ShareLocal,
            _ => null
        };
        if (scenario is null) return false;
        scenario();
        return true;
    }

    private static PackDetail Pack() => Await(App.State.Api.GetPackAsync(Hearthstone), 8000)
        ?? throw new InvalidOperationException("The fake server did not answer.");

    private static T? Await<T>(Task<T> task, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump(50);
        return task.IsCompletedSuccessfully ? task.Result : default;
    }

    private static string GameDir => App.State.Packs.GameDir(Hearthstone, Name);

    private static void Write(string rel, string text)
    {
        var path = Path.Combine(GameDir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Files an instance would have: configs, scripts, some leftovers for the Cleanup tab.</summary>
    private static void Seed()
    {
        Write("config/create-common.toml", "# Create\n[server]\nstressMultiplier = 1.0\nmaxRotationSpeed = 256\n\n[client]\nrenderDistance = 12\n");
        Write("config/sodium-options.json", "{\n  \"quality\": {\n    \"weather_quality\": \"DEFAULT\",\n    \"leaves_quality\": \"DEFAULT\"\n  },\n  \"advanced\": {\n    \"enable_memory_tracing\": false\n  }\n}\n");
        Write("config/sodium-options.json.bak-20261201-101500", "{ \"quality\": {} }\n");
        Write("config/sodium-options.json.bak-20261203-093000", "{ \"quality\": { \"weather_quality\": \"FAST\" } }\n");
        Write("kubejs/server_scripts/recipes.js", "ServerEvents.recipes(event => {\n  event.remove({ output: 'minecraft:hopper' })\n  event.shaped('minecraft:hopper', ['I I', 'ICI', ' I '], { I: 'minecraft:iron_ingot', C: 'minecraft:chest' })\n})\n");
        Write("options.txt", "version:3955\nfov:70.0\nrenderDistance:12\n");
        Write("logs/latest.log", new string('x', 4000));
        Write("logs/2026-12-05-1.log", new string('y', 9000));
        Write("crash-reports/crash-2026-12-02_20.11.04-client.txt", new string('z', 6000));
        Write("config/copy-a.txt", "same content here, long enough to be worth a duplicate scan\n");
        Write("config/copy-b.txt", "same content here, long enough to be worth a duplicate scan\n");
    }

    private static FileManagementPage Open(FileManagementTab tab)
    {
        Seed();
        Shell.NavigateToInstances();
        Pump(900);
        var page = new FileManagementPage(Pack(), tab);
        Shell.Navigate(page);
        Pump(2500);
        return page;
    }

    private static void Files()
    {
        var page = Open(FileManagementTab.Files);
        Shoot("files-page");
        _ = page;
    }

    private static void Editor()
    {
        var page = Open(FileManagementTab.Editor);
        Shoot("files-editor-empty");
        var editor = Find<FileEditorPanel>(page).FirstOrDefault();
        if (editor is null) { Log("no editor panel"); return; }
        editor.OpenFile(Path.Combine(GameDir, "config", "sodium-options.json"));
        editor.OpenFile(Path.Combine(GameDir, "kubejs", "server_scripts", "recipes.js"));
        Pump(900);
        Shoot("files-editor");
        editor.OpenFile(Path.Combine(GameDir, "config", "create-common.toml"));
        Pump(600);
        Shoot("files-editor-toml");
    }

    private static void Cleanup()
    {
        Open(FileManagementTab.Cleanup);
        Pump(2500);
        Shoot("files-cleanup");
    }

    private static void Compare()
    {
        Open(FileManagementTab.Compare);
        Pump(3500);
        Shoot("files-compare");
    }

    private static void ShareLocal()
    {
        var id = Guid.Parse("5a5a5a5a-0000-4000-8000-00000000c10d");
        var local = Await(App.State.Api.GetPackAsync(id), 8000)
            ?? App.State.Api.PeekPackDetail(id)
            ?? throw new InvalidOperationException("No PC-only instance here: run with -SignedOut.");
        Shell.NavigateToInstances();
        Pump(900);
        Shell.Navigate(new FileManagementPage(local, FileManagementTab.Share));
        Pump(2000);
        Shoot("files-share-local");
    }

    private static void OneTab(string shot, FileManagementTab tab)
    {
        Open(tab);
        Pump(1500);
        Shoot(shot);
    }
}
