using System.IO.Compression;
using System.Text;
using Avalonia.Controls;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the Worlds page and a world's own page: "worlds", "worlds-menu", "worlds-import",
/// "world-detail", "world-tabs". Each seeds a few saves (a real gzip level.dat, a backup) into two fake
/// instances inside the harness profile first.</summary>
public static class ShotsWorlds
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");
    private static readonly Guid Skyline = new("00000000-0000-4000-8000-000000000101");

    public static bool TryRun(string name)
    {
        Action? scenario = name switch
        {
            "worlds" => Worlds,
            "worlds-menu" => Menu,
            "worlds-import" => Import,
            "world-detail" => Detail,
            "world-tabs" => Tabs,
            _ => null
        };
        if (scenario is null) return false;
        scenario();
        return true;
    }

    // ── seeding ──────────────────────────────────────────────────────────────

    private static void Str(BinaryWriter w, string s)
    {
        var b = Encoding.UTF8.GetBytes(s);
        w.Write((byte)(b.Length >> 8)); w.Write((byte)b.Length); w.Write(b);
    }
    private static void Tag(BinaryWriter w, byte type, string name) { w.Write(type); Str(w, name); }
    private static void I32(BinaryWriter w, int v) { w.Write((byte)(v >> 24)); w.Write((byte)(v >> 16)); w.Write((byte)(v >> 8)); w.Write((byte)v); }
    private static void I64(BinaryWriter w, long v) { I32(w, (int)(v >> 32)); I32(w, (int)v); }

    /// <summary>A minimal gzip level.dat the launcher's NBT reader understands.</summary>
    private static void LevelDat(string dir, string levelName, long seed, int gameType, bool hardcore, DateTimeOffset played)
    {
        Directory.CreateDirectory(dir);
        using var raw = new MemoryStream();
        using (var w = new BinaryWriter(raw, Encoding.UTF8, leaveOpen: true))
        {
            Tag(w, 10, "");
            Tag(w, 10, "Data");
            Tag(w, 8, "LevelName"); Str(w, levelName);
            Tag(w, 4, "RandomSeed"); I64(w, seed);
            Tag(w, 3, "GameType"); I32(w, gameType);
            Tag(w, 3, "Difficulty"); I32(w, 2);
            Tag(w, 1, "hardcore"); w.Write((byte)(hardcore ? 1 : 0));
            Tag(w, 1, "allowCommands"); w.Write((byte)0);
            Tag(w, 4, "LastPlayed"); I64(w, played.ToUnixTimeMilliseconds());
            Tag(w, 10, "Version"); Tag(w, 8, "Name"); Str(w, "1.21.1"); w.Write((byte)0);
            w.Write((byte)0);
            w.Write((byte)0);
        }
        using var file = File.Create(Path.Combine(dir, "level.dat"));
        using var gz = new GZipStream(file, CompressionLevel.Fastest);
        raw.Position = 0;
        raw.CopyTo(gz);
        File.WriteAllText(Path.Combine(dir, "session.lock"), "x");
        File.WriteAllBytes(Path.Combine(dir, "region.bin"), new byte[300_000]);
    }

    private static string Saves(Guid id, string name) => App.State.Worlds.SavesDir(id, name);

    private static void Seed()
    {
        var now = DateTimeOffset.UtcNow;
        LevelDat(Path.Combine(Saves(Hearthstone, "Hearthstone Valley"), "Mara's Island"), "Mara's Island", 4815162342, 0, false, now.AddHours(-3));
        LevelDat(Path.Combine(Saves(Skyline, "Skyline Engineering"), "Mara's Island"), "Mara's Island", 4815162342, 0, false, now.AddDays(-2));
        LevelDat(Path.Combine(Saves(Hearthstone, "Hearthstone Valley"), "Creative Test"), "Creative Test", 99, 1, false, now.AddDays(-5));
        LevelDat(Path.Combine(Saves(Skyline, "Skyline Engineering"), "Hardcore Run"), "Hardcore Run", -7, 0, true, now.AddHours(-30));
        try { App.State.Settings.CreateWorldFolder("Survival"); } catch { }
        try { App.State.Settings.AddWorldToFolder("Survival", WorldService.Key(Hearthstone, "Mara's Island")); } catch { }
    }

    private static T? Await<T>(Task<T> task, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump(50);
        return task.IsCompletedSuccessfully ? task.Result : default;
    }

    private static T? Named<T>(Control root, string name) where T : Control =>
        Find<T>(root).FirstOrDefault(c => c.Name == name);

    // ── scenarios ────────────────────────────────────────────────────────────

    private static void Worlds()
    {
        Seed();
        Shell.Navigate(new WorldsPage(), clearHistory: true);
        Pump(3500);
        Shoot("worlds");
    }

    private static void Menu()
    {
        Seed();
        var page = new WorldsPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(3500);
        // Right-click equivalent: the page's own menu builder, shown on a row's "..." button.
        var more = Find<Button>(page).FirstOrDefault(b => b.Classes.Contains("icon") && b.Content as string == "");
        if (more is null) { Log("FAIL no row menu button"); return; }
        more.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(800);
        Shoot("worlds-menu");
    }

    private static void Import()
    {
        Seed();
        var page = new WorldsPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(2500);
        var zip = Path.Combine(Path.GetTempPath(), "Frozen Peaks.zip");
        if (File.Exists(zip)) File.Delete(zip);
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            z.CreateEntry("Frozen Peaks/level.dat").Open().Dispose();
        _ = WorldImportCard.ShowAsync(new WorldImportRequest((Await(App.State.Api.ListPacksAsync(), 5000) ?? new List<PackSummary>()), Hearthstone, zip));
        Pump(1200);
        Shoot("worlds-import");
        Shell.RaiseEvent(new Avalonia.Input.KeyEventArgs
        {
            RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape
        });
        Pump(400);
    }

    private static WorldDetailPage Open()
    {
        Seed();
        var page = new WorldDetailPage(WorldService.Key(Hearthstone, "Mara's Island"), "Mara's Island");
        Shell.Navigate(page, clearHistory: true);
        Pump(3500);
        return page;
    }

    private static void Detail()
    {
        Open();
        Shoot("world-detail");
    }

    private static void Tabs()
    {
        var page = Open();
        // A backup, so the Backups tab has a row.
        try
        {
            var world = App.State.Worlds.ScanPack(Hearthstone, "Hearthstone Valley").First(w => w.FolderName == "Mara's Island");
            Await(App.State.Worlds.BackupAsync(world), 20000);
        }
        catch (Exception ex) { Log("backup: " + ex.Message); }
        page = Open();
        var tabs = Find<TabControl>(page).First();
        foreach (var (i, label) in new[] { (1, "versions"), (2, "datapacks"), (3, "backups"), (4, "playerdata"), (5, "instances") })
        {
            tabs.SelectedIndex = i;
            Pump(1200);
            Shoot("world-tab-" + label);
        }
    }
}
