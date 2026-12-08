using Avalonia.Controls;
using Avalonia.Threading;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the store browsers (resource packs, shader packs, data packs, worlds) and the
/// instance's resource pack explorer: "rp-browser", "rp-browser-offline", "rp-explorer", "shader-browser",
/// "shader-browser-offline", "shader-install-card", "datapack-browser", "world-browser".</summary>
/// <remarks>The fake server cannot reach the stores, so the populated pages are fed through
/// <see cref="StoreFeed"/>; the "-offline" ones show what the real stores' failure looks like. Nothing here
/// contacts a store.</remarks>
public static class ShotsBrowsers
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");

    public static bool TryRun(string name)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        switch (name)
        {
            case "rp-browser": Browser("rp-browser", () => new ResourcePackBrowserPage(), "ResourcePackBrowserPage", "Faithful Pack"); return true;
            case "rp-browser-offline": Offline("rp-browser-offline", () => new ResourcePackBrowserPage()); return true;
            case "rp-explorer": Browser("rp-explorer", () => new ResourcePackExplorerPage(Pack(Hearthstone)), "ResourcePackExplorerPage", "Faithful Pack"); return true;
            case "shader-browser": Browser("shader-browser", () => new ShaderBrowserPage(Packs(), Hearthstone), "shader-browser", "Bliss Shaders"); return true;
            case "shader-browser-offline": Offline("shader-browser-offline", () => new ShaderBrowserPage(Packs(), Hearthstone)); return true;
            case "shader-install-card": InstallCard(); return true;
            case "datapack-browser": Browser("datapack-browser", () => new DataPackBrowserPage(Packs(), Hearthstone), "datapack-browser", "Vein Miner Pack"); return true;
            case "world-browser": Browser("world-browser", () => new WorldBrowserPage(), "WorldBrowserPage", "Skyblock Remix"); return true;
            default: return false;
        }
    }

    private static PackDetail Pack(Guid id) => Await(App.State.Api.GetPackAsync(id), 8000)
        ?? throw new InvalidOperationException("The fake server did not answer for " + id);

    private static List<PackSummary> Packs() => Await(App.State.Api.ListPacksAsync(), 8000) ?? [];

    private static T? Await<T>(Task<T> task, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump(50);
        return task.IsCompletedSuccessfully ? task.Result : default;
    }

    private static void Offline(string shot, Func<Control> make)
    {
        StoreFeed.Pages = null;
        StoreFeed.Details = null;
        Shell.Navigate(make(), clearHistory: true);
        Pump(9000);
        Shoot(shot);
    }

    private static ModSummary Mod(string id, string name, string author, long downloads, string summary, ModSource source) =>
        new(id, name.ToLowerInvariant().Replace(' ', '-'), name, author, summary, downloads, null, source, []);

    private static ModVersion Version(string number, string channel, string mc, long size, int daysAgo, ModSource source) =>
        new($"1:{number}", number, number, [mc, "1.20.4"], [], channel, DateTimeOffset.UtcNow.AddDays(-daysAgo), 100, null,
            source, [new ModVersionFile(number + ".zip", "http://127.0.0.1:1/x.zip", size, null, true)], []);

    private static void Browser(string shot, Func<Control> make, string key, string pick)
    {
        var mods = new[]
        {
            Mod("1", "Faithful Pack", "Faithful Team", 48_200_000, "The classic look in a higher resolution.", ModSource.CurseForge),
            Mod("2", "Bliss Shaders", "Bliss Team", 3_100_000, "Soft light, painted skies and gentle water.", ModSource.Modrinth),
            Mod("3", "Vein Miner Pack", "Pack Author", 912_000, "Break a whole vein with one swing.", ModSource.Modrinth),
            Mod("4", "Skyblock Remix", "Island Maker", 128_400, "Start on one tree on one island.", ModSource.CurseForge),
            Mod("5", "Dokucraft Light", "Doku", 842_000, "Illustrated, warm and a little bit fantasy.", ModSource.CurseForge),
            Mod("6", "Complementary Reimagined", "EminGT", 9_900_000, "A shader with a vanilla feel.", ModSource.Modrinth)
        };
        StoreFeed.Pages = (k, chip, q, offset) =>
            k != key || offset > 0 ? new StorePage([], 0, false)
            : new StorePage(mods.Select(m => StoreRow.ForListing(m, "https://example.invalid/" + m.Slug)).ToList(), mods.Length, false);
        StoreFeed.Details = (k, row) => k != key ? null : new StoreDetail(
            "A resource pack, shader or save as its author describes it.\n\n- Works on 1.20.1 and 1.20.4\n- Optional add-ons are listed on the project page\n\nThe description here is plain text; the page itself is on the store.",
            [new ModMediaItem("http://127.0.0.1:1/a.png", null, "Plains at noon", null),
             new ModMediaItem("http://127.0.0.1:1/b.png", null, "The nether", null)],
            new ModProjectLinks("https://example.invalid/page", "https://example.invalid/issues", null, null, null),
            [StoreVersionRow.From(Version("2.4.1", "release", "1.20.1", 12_400_000, 9, ModSource.CurseForge)),
             StoreVersionRow.From(Version("2.4.0-beta.2", "beta", "1.20.1", 12_100_000, 31, ModSource.CurseForge)),
             StoreVersionRow.From(Version("2.3.0", "release", "1.19.4", 11_800_000, 140, ModSource.CurseForge))]);
        try
        {
            var page = make();
            Shell.Navigate(page, clearHistory: true);
            Pump(2500);
            var list = Find<ListBox>(page).FirstOrDefault(l => l.Name == "ResultsList");
            Log("CHECK rows=" + list?.Items.Count + " (want 6 or 0 for a hosted-only chip)");
            var row = list?.Items.OfType<StoreRow>().FirstOrDefault(r => r.Title == pick) ?? list?.Items.OfType<StoreRow>().FirstOrDefault();
            if (list is not null && row is not null) list.SelectedItem = row;
            Pump(1500);
            Shoot(shot);
            if (shot == "rp-browser")
            {
                var (w, h) = (Shell.Width, Shell.Height);
                Shell.Width = 820; Shell.Height = 540;
                Pump(800);
                Shoot("rp-browser-narrow");
                Shell.Width = w; Shell.Height = h;
                Pump(300);
            }
        }
        finally
        {
            StoreFeed.Pages = null;
            StoreFeed.Details = null;
        }
    }

    private static void InstallCard()
    {
        var packs = Packs();
        _ = StoreInstallCard.ShowAsync("Install Bliss Shaders", "Bliss_v1.2.zip",
            "Tick the instances that get it - or none, and the launcher keeps it for later.", packs, Hearthstone,
            p => p.Name.StartsWith("V") ? "Needs Iris (or Oculus) before a shader will load." : null);
        Pump(1200);
        Shoot("shader-install-card");
        Shell.RaiseEvent(new Avalonia.Input.KeyEventArgs
        {
            RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape
        });
        Pump(300);
    }
}
