using Avalonia.Controls;
using Avalonia.Interactivity;
using CloudLauncher;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the Config &amp; scripts page: "configs" (the list with a differing file picked),
/// "configs-differs" (only files that differ), "configs-search" (a search inside the files),
/// "configs-compare", "configs-copy" and "configs-editor" (the three cards).</summary>
/// <remarks>Files are written into two of the fake instances under the harness profile's own data folder:
/// <c>create-common.toml</c> differs between them, <c>sodium.json</c> and a default config exist in one,
/// the KubeJS script is the same in both.</remarks>
public static class ShotsConfigs
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");
    private static readonly Guid Skyline = new("00000000-0000-4000-8000-000000000101");

    public static bool TryRun(string name)
    {
        Avalonia.Threading.AvaloniaSynchronizationContext.InstallIfNeeded();
        switch (name)
        {
            case "configs": Open(); Shoot("configs"); return true;
            case "configs-differs":
                Open();
                Click(ButtonWithTip("Show only files that differ between instances"));
                Pump(1200);
                Shoot("configs-differs");
                return true;
            case "configs-search": Search(); return true;
            case "configs-compare": Card("Compare this file across instances", "configs-compare"); return true;
            case "configs-copy": Card("Copy into other instances", "configs-copy"); return true;
            case "configs-editor": Editor(); return true;
            default: return false;
        }
    }

    private static void Write(Guid pack, string relative, string text)
    {
        var path = Path.Combine(App.State.Packs.GameDir(pack), relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void Seed()
    {
        App.State.Settings.ConfigHubLastFilter = null;
        const string script = "ServerEvents.recipes(event => {\n  event.remove({ output: 'minecraft:stick' })\n  // magic sticks only\n});\n";
        Write(Hearthstone, "config/create-common.toml",
            "[kinetics]\n  stressMultiplier = 1.0\n  maxRotationSpeed = 256\n[logistics]\n  fluidPipeRange = 8\n");
        Write(Skyline, "config/create-common.toml",
            "[kinetics]\n  stressMultiplier = 0.5\n  maxRotationSpeed = 256\n[logistics]\n  fluidPipeRange = 12\n  extraSetting = true\n");
        Write(Hearthstone, "config/jei/jei-client.json", "{\n  \"bookmarks\": true,\n  \"magic\": \"none\"\n}\n");
        Write(Skyline, "config/sodium-options.json", "{\n  \"quality\": { \"cloud_quality\": \"FANCY\" }\n}\n");
        Write(Hearthstone, "kubejs/server_scripts/recipes.js", script);
        Write(Skyline, "kubejs/server_scripts/recipes.js", script);
        Write(Hearthstone, "defaultconfigs/create-common.toml", "[kinetics]\n  stressMultiplier = 2.0\n");
    }

    private static ConfigsPage Open()
    {
        Seed();
        var page = new ConfigsPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(6000);
        // The differing file, so the detail pane and its copies list have something to show.
        var list = Find<ListBox>(page).First();
        var index = RowIndex(list, "config/create-common.toml");
        Log($"CHECK rows={list.ItemCount} (want 4+), differing row at {index}");
        if (index >= 0) list.SelectedIndex = index;
        Pump(1500);
        return page;
    }

    private static int RowIndex(ListBox list, string relative)
    {
        var i = 0;
        foreach (var row in list.Items)
        {
            if (row?.GetType().GetProperty("RelativePath")?.GetValue(row) as string == relative) return i;
            i++;
        }
        return -1;
    }

    private static Button ButtonWithTip(string tip) =>
        Find<Button>(Shell).FirstOrDefault(b => b.IsVisible && ToolTip.GetTip(b) is string t && t == tip)
        ?? throw new InvalidOperationException("no button with the tip " + tip);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Card(string detailTip, string shot)
    {
        Open();
        Click(ButtonWithTip(detailTip));
        Pump(2500);
        Log($"CHECK card open {Shell.IsCardOpen}");
        Shoot(shot);
    }

    private static void Editor()
    {
        Open();
        var edit = Find<Button>(Shell).First(b => b.IsVisible && b.Content as string == "Edit");
        Click(edit);
        Pump(2500);
        Log($"CHECK card open {Shell.IsCardOpen}");
        Shoot("configs-editor");
    }

    private static void Search()
    {
        var page = Open();
        Click(Find<Button>(page).First(b => b.Classes.Contains("primary")));
        Pump(300);
        var box = Find<TextBox>(page).First(t => t.Watermark == "Text to look for");
        box.Text = "magic";
        Click(Find<Button>(page).First(b => b.IsVisible && b.Content as string == "Search"));
        Pump(3000);
        var list = Find<ListBox>(page).First();
        Log($"CHECK search rows={list.ItemCount} (want 3: both scripts and the jei file)");
        if (list.ItemCount > 0) list.SelectedIndex = 0;
        Pump(1000);
        Shoot("configs-search");
    }
}
