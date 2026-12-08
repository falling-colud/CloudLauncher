using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the instance page's Overview, Screenshots, Files and Logs tabs: "tab-overview",
/// "tab-screenshots", "tab-files", "tab-logs". Each puts a few files into the fake instance
/// "Hearthstone Valley" inside the harness profile first.</summary>
public static class ShotsInstanceTabsA
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");
    private const string Name = "Hearthstone Valley";

    public static bool TryRun(string name)
    {
        Action? scenario = name switch
        {
            "tab-overview" => Overview,
            "tab-screenshots" => Screenshots,
            "tab-files" => Files,
            "tab-logs" => Logs,
            _ => null
        };
        if (scenario is null) return false;
        scenario();
        return true;
    }

    private static string GameDir => App.State.Packs.GameDir(Hearthstone, Name);

    private static InstancePage OpenTab(int index)
    {
        Shell.NavigateToInstances();
        Pump(1000);
        var page = new InstancePage(Hearthstone, Name);
        Shell.Navigate(page);
        Pump(2000);
        page.FindControl<TabControl>("Tabs")!.SelectedIndex = index;
        Pump(1500);
        return page;
    }

    /// <summary>Escape on the window: the card on top cancels.</summary>
    private static void Escape()
    {
        Shell.RaiseEvent(new Avalonia.Input.KeyEventArgs
        {
            RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
            Key = Avalonia.Input.Key.Escape
        });
        Pump(400);
    }

    private static void Write(string relative, string text, DateTime? at = null)
    {
        var path = Path.Combine(GameDir, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        if (at is { } t) File.SetLastWriteTime(path, t);
    }

    // ── overview ─────────────────────────────────────────────────────────────

    private static void Overview()
    {
        OpenTab(0);
        Shoot("tab-overview");
    }

    // ── screenshots ──────────────────────────────────────────────────────────

    private static void Picture(string path, string sky, string ground, DateTime at)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var bitmap = new RenderTargetBitmap(new PixelSize(480, 270), new Vector(96, 96)))
        {
            using (var ctx = bitmap.CreateDrawingContext())
            {
                void Fill(string colour, double x, double y, double w, double h) =>
                    ctx.FillRectangle(new SolidColorBrush(Color.Parse(colour)), new Rect(x, y, w, h));
                Fill(sky, 0, 0, 480, 170);
                Fill(ground, 0, 170, 480, 100);
                Fill("#F2C14E", 380, 30, 40, 40);
                Fill("#3C2F2F", 120, 110, 60, 60);
                Fill("#6B4F3A", 130, 80, 40, 30);
            }
            bitmap.Save(path);
        }
        File.SetLastWriteTime(path, at);
    }

    private static void Screenshots()
    {
        var dir = Path.Combine(GameDir, "screenshots");
        var now = DateTime.Now;
        Picture(Path.Combine(dir, "2026-12-07_21.04.12.png"), "#2E5C8A", "#5E8C3A", now.AddHours(-3));
        Picture(Path.Combine(dir, "2026-12-07_21.19.40.png"), "#7A4E8A", "#3D5A2A", now.AddHours(-2));
        Picture(Path.Combine(dir, "2026-12-06_18.30.02.png"), "#C97B3A", "#6B5A3A", now.AddDays(-1));
        Picture(Path.Combine(dir, "lighthouse.png"), "#1E3A5A", "#2C4A3A", now.AddDays(-2));
        Picture(Path.Combine(dir, "2026-12-01_09.12.55.png"), "#4A7A9A", "#7A8A4A", now.AddDays(-7));

        var page = OpenTab(4);
        Pump(1500);
        Shoot("tab-screenshots");

        // The right-click menu of the first card.
        if (Find<Border>(page).FirstOrDefault(b => b.Classes.Contains("shot")) is { } card && card.ContextMenu is { } menu)
        {
            menu.Open(card);
            Pump(500);
            Shoot("tab-screenshots-menu");
            menu.Close();
            Pump(200);
        }

        // The preview over the page.
        var items = Directory.GetFiles(dir, "*.png").OrderBy(f => f).Select(f => (f, Path.GetFileNameWithoutExtension(f))).ToList();
        _ = ScreenshotPreviewCard.ShowAsync(items, 1);
        Pump(1200);
        Shoot("tab-screenshots-preview");
        Escape();
    }

    // ── files ────────────────────────────────────────────────────────────────

    private static void Files()
    {
        var now = DateTime.Now;
        Write("options.txt", "version:3955\nfov:70.0\n", now.AddDays(-1));
        Write("servers.dat", "dat", now.AddDays(-3));
        Write("config/sodium-options.json", "{\n  \"quality\": {}\n}\n", now.AddHours(-5));
        Write("config/iris.properties", "enableShaders=true\n", now.AddHours(-9));
        Write("config/jei/jei-client.ini", "[advanced]\n", now.AddDays(-2));
        Write("mods/sodium-neoforge-0.6.5.jar", new string('x', 4000), now.AddDays(-6));
        Write("mods/iris-neoforge-1.8.0.jar", new string('x', 9000), now.AddDays(-6));
        Write("mods/create-6.0.4.jar", new string('x', 20000), now.AddDays(-8));
        Write("saves/Valley/level.dat", "dat", now.AddHours(-1));
        Write("saves/Valley/region/r.0.0.mca", new string('r', 12000), now.AddHours(-1));
        Write("logs/latest.log", "[21:04:12] [main/INFO] started\n", now.AddHours(-2));
        Write("scripts/startup.zs", "print(\"hi\");\n", now.AddDays(-4));

        var packRoot = App.State.Packs.PackRoot(Hearthstone, Name);
        App.State.Rules.Save(packRoot,
        [
            new PackRule { Pattern = "options.txt", Action = RuleAction.Local },
            new PackRule { Pattern = "saves/", Action = RuleAction.Ignored },
            new PackRule { Pattern = "logs/", Action = RuleAction.Ignored },
            new PackRule { Pattern = "config/", Action = RuleAction.Shared },
            new PackRule { Pattern = "mods/", Action = RuleAction.Shared },
            new PackRule { Pattern = "servers.dat", Action = RuleAction.Local }
        ]);

        var page = OpenTab(6);
        Pump(1500);
        Shoot("tab-files");

        // Into a folder, and the find box.
        if (Find<InstanceFilesList>(page).FirstOrDefault() is { } game)
        {
            game.GoTo("config");
            Pump(500);
            Shoot("tab-files-folder");
            game.GoTo("");
            if (Find<TextBox>(game).FirstOrDefault(t => t.Name == "FilterBox") is { } filter)
            {
                filter.Text = "jar";
                Pump(800);
                Shoot("tab-files-search");
                filter.Text = "";
                Pump(400);
            }
        }

        // The rules card.
        _ = InstanceFilesRulesCard.ShowAsync(packRoot, Name, null, true);
        Pump(1800);
        Shoot("tab-files-rules");
        Escape();
    }

    // ── logs ─────────────────────────────────────────────────────────────────

    private static void Logs()
    {
        var now = DateTime.Now;
        Write("logs/latest.log", string.Join("\n",
            "[21:04:12] [main/INFO] [net.neoforged.fml.loading.FMLLoader/]: Loading 212 mods",
            "[21:04:13] [main/DEBUG] [net.neoforged.fml.loading.moddiscovery.ModDiscoverer/]: Found mod file sodium-neoforge-0.6.5.jar",
            "[21:04:19] [Render thread/INFO] [net.minecraft.client.Minecraft/]: Setting user: mara",
            "[21:04:21] [Worker-Main-3/WARN] [net.minecraft.server.packs.resources.ResourceManager/]: Missing texture for block create:cogwheel",
            "[21:04:25] [Render thread/ERROR] [com.example.badmod.Init/]: Failed to register recipes",
            "java.lang.IllegalStateException: Registry is already frozen",
            "\tat com.example.badmod.Init.register(Init.java:41)",
            "\tat net.neoforged.fml.javafmlmod.FMLModContainer.lambda$constructMod$0(FMLModContainer.java:92)",
            "Caused by: java.lang.NullPointerException: recipe",
            "\tat com.example.badmod.Recipes.build(Recipes.java:18)",
            "[21:04:31] [Render thread/INFO] [net.minecraft.client.sounds.SoundEngine/]: Sound engine started") + "\n",
            now.AddMinutes(-40));
        Write("logs/debug.log", "[20:11:04] [main/INFO] debug\n", now.AddDays(-1));
        var gz = Path.Combine(GameDir, "logs", "2026-12-06-1.log.gz");
        using (var fs = File.Create(gz))
        using (var z = new GZipStream(fs, CompressionMode.Compress))
        using (var w = new StreamWriter(z))
            w.Write("[18:02:11] [main/INFO] an older session\n[18:02:14] [main/WARN] something small\n");
        File.SetLastWriteTime(gz, now.AddDays(-1));
        Write("crash-reports/crash-2026-12-05_20.11.03-client.txt",
            "---- Minecraft Crash Report ----\nDescription: Rendering overlay\n\njava.lang.NullPointerException: Cannot invoke \"Object.toString()\"\n\tat net.minecraft.client.Minecraft.run(Minecraft.java:800)\n",
            now.AddDays(-2));

        // Something this session printed, so the Game Output row has lines.
        foreach (var line in new[]
                 {
                     "Launching pack 'Hearthstone Valley' (1.21.1, NeoForge)",
                     "Resolving Minecraft version...",
                     "Minecraft started (PID 48213).",
                     "[minecraft] [21:04:12] [main/INFO] [net.neoforged.fml.loading.FMLLoader/]: Loading 212 mods",
                     "[minecraft] [21:04:25] [Render thread/WARN] [net.minecraft.client.Minecraft/]: Texture is large"
                 })
            InstanceLog.Append(Hearthstone, line);

        var page = OpenTab(8);
        Pump(1000);
        Shoot("tab-logs-game");

        var list = Find<ListBox>(page).First(l => l.Name == "LogList");
        if (list.Items.OfType<InstanceLogRow>().FirstOrDefault(r => r.Name == "latest.log") is { } latest)
        {
            list.SelectedItem = latest;
            Pump(1500);
            Shoot("tab-logs-file");

            // Only the problems, then a find.
            if (Find<ComboBox>(page).FirstOrDefault(c => c.Name == "LevelBox") is { } level)
            {
                level.SelectedIndex = 1;
                Pump(700);
                Shoot("tab-logs-problems");
                level.SelectedIndex = 0;
            }
            if (Find<TextBox>(page).FirstOrDefault(t => t.Name == "FilterBox") is { } find)
            {
                find.Text = "sodium";
                Pump(700);
                Shoot("tab-logs-find");
                find.Text = "";
            }
        }
        if (list.Items.OfType<InstanceLogRow>().FirstOrDefault(r => r.Kind == InstanceLogKind.CrashReport) is { } crash)
        {
            list.SelectedItem = crash;
            Pump(1200);
            Shoot("tab-logs-crash");
        }

        // A narrow window: the find row drops under the title.
        Narrow(() => Shoot("tab-logs-narrow"));
    }

    private static void Narrow(Action shoot)
    {
        var width = Shell.Width;
        Shell.Width = 900;
        Pump(700);
        shoot();
        Shell.Width = width;
        Pump(500);
    }
}
