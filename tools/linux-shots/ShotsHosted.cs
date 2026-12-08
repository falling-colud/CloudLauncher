using Avalonia.Controls;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the hosted content pages: "hosted-mod", "hosted-mod-viewer", "hosted-mod-upload",
/// "hosted-mod-edit", "hosted-rp", "hosted-rp-upload", "hosted-bundle", "hosted-bundle-viewer",
/// "hosted-bundle-upload". The fake server answers the details with no versions, so the scenarios read
/// the detail and hand the page a copy with a few versions.</summary>
public static class ShotsHosted
{
    private static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    public static bool TryRun(string name)
    {
        switch (name)
        {
            case "hosted-mod": Mod(name, G(300), upload: false, edit: false); return true;
            case "hosted-mod-viewer": Mod(name, G(303), upload: false, edit: false); return true;
            case "hosted-mod-upload": Mod(name, G(300), upload: true, edit: false); return true;
            case "hosted-mod-edit": Mod(name, G(300), upload: false, edit: true); return true;
            case "hosted-rp": ResourcePack(name, upload: false); return true;
            case "hosted-rp-upload": ResourcePack(name, upload: true); return true;
            case "hosted-bundle": Bundle(name, G(330), upload: false); return true;
            case "hosted-bundle-viewer": Bundle(name, G(331), upload: false); return true;
            case "hosted-bundle-upload": Bundle(name, G(330), upload: true); return true;
            case "hosted-mod-versions": Mod(name, G(300), upload: false, edit: false, scroll: true); return true;
            case "hosted-rp-versions": ResourcePack(name, upload: false, scroll: true); return true;
            case "hosted-bundle-access": Bundle(name, G(330), upload: false, scroll: true); return true;
            default: return false;
        }
    }

    private static void Mod(string name, Guid id, bool upload, bool edit, bool scroll = false)
    {
        Shell.Navigate(new ModDetailPage(id), clearHistory: true);
        Pump(2500);
        var detail = Await(CloudLauncher.App.State.Api.GetModAsync(id), 15000);
        if (detail is null) { Log("no mod " + id); return; }
        var versions = new List<HostedModVersionInfo>
        {
            new(G(9001), "1.4.0", "Lanterns hang from chains again.\n- fixed the glow on soul lanterns", "release", "ab12cd34ef56", 184_320, "lantern-tweaks-1.4.0.jar", "1.21.1", "neoforge", Now - TimeSpan.FromHours(9)),
            new(G(9002), "1.4.0-beta.2", null, "beta", "99ff00aa", 183_000, "lantern-tweaks-1.4.0-beta.2.jar", "1.21.1", "neoforge,fabric", Now - TimeSpan.FromDays(3)),
            new(G(9003), "1.3.2", "Small fixes.", "release", "00aa11bb", 170_000, "lantern-tweaks-1.3.2.jar", "1.21", "neoforge", Now - TimeSpan.FromDays(30))
        };
        var page = (ModDetailPage)Shell.CurrentPage!;
        page.Show(detail with { Versions = versions });
        Pump(800);
        if (upload)
        {
            _ = UploadModVersionCard.ShowAsync(detail with { Versions = versions });
            Pump(800);
        }
        else if (edit)
        {
            _ = UploadModVersionCard.ShowEditAsync(detail with { Versions = versions }, versions[0]);
            Pump(800);
        }
        if (scroll) ScrollDown();
        Shoot(name);
        if (upload || edit) Escape();
    }

    private static void ResourcePack(string name, bool upload, bool scroll = false)
    {
        var id = G(320);
        Shell.Navigate(new HostedResourcePackPage(id), clearHistory: true);
        Pump(2500);
        var detail = Await(CloudLauncher.App.State.Api.GetResourcePackAsync(id), 15000);
        if (detail is null) { Log("no pack " + id); return; }
        var versions = new List<HostedResourcePackVersionInfo>
        {
            new(G(9101), "2.0", "Brighter deepslate ores.", "release", "ab12", 4_400_000, "soft-ores-2.0.zip", "1.21.1", Now - TimeSpan.FromDays(5)),
            new(G(9102), "1.9", null, "beta", "cd34", 4_100_000, "soft-ores-1.9.zip", "1.21", Now - TimeSpan.FromDays(40))
        };
        ((HostedResourcePackPage)Shell.CurrentPage!).Show(detail with { Versions = versions });
        Pump(800);
        if (upload)
        {
            var tmp = Path.Combine(Path.GetTempPath(), "soft-ores-2.1.zip");
            File.WriteAllBytes(tmp, new byte[2_000_000]);
            _ = UploadResourcePackVersionCard.ShowAsync(tmp, "2.0", "1.21.1");
            Pump(800);
        }
        if (scroll) ScrollDown();
        Shoot(name);
        if (upload) Escape();
    }

    private static void Bundle(string name, Guid id, bool upload, bool scroll = false)
    {
        Shell.Navigate(new BundleDetailPage(id, "Bundle"), clearHistory: true);
        Pump(3500);
        var service = new ContentBundleService(CloudLauncher.App.State.Api, CloudLauncher.App.State.Settings, CloudLauncher.App.State.Packs);
        var detail = Await(service.GetAsync(id), 15000);
        if (detail is null) { Log("no bundle " + id); return; }
        var versions = new List<ContentBundleVersionInfo>
        {
            new(G(9201), "1.2.0", "Dusk tuned a little warmer.", "release", "ab12", 2_300_000, "valley-shaders-1.2.0.zip", "1.21.1", null, Now - TimeSpan.FromHours(12)),
            new(G(9202), "1.1.0", null, "release", "cd34", 2_200_000, "valley-shaders-1.1.0.zip", "1.21.1", null, Now - TimeSpan.FromDays(9))
        };
        ((BundleDetailPage)Shell.CurrentPage!).Show(detail with { Versions = versions });
        Pump(1500);
        if (upload)
        {
            _ = UploadBundleVersionCard.ShowAsync(detail.Kind, detail.TargetPathRoot, "1.3.0", "1.21.1");
            Pump(1500);
        }
        if (scroll) ScrollDown();
        Shoot(name);
        if (upload) Escape();
    }

    private static void ScrollDown()
    {
        if (Shell.CurrentPage is Control page && Find<ScrollViewer>(page).FirstOrDefault() is { } sv) sv.ScrollToEnd();
        Pump(400);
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

    private static T? Await<T>(Task<T> task, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump(50);
        return task.IsCompletedSuccessfully ? task.Result : default;
    }
}
