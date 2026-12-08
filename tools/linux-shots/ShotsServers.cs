using Avalonia.Controls;
using Avalonia.Interactivity;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the Servers page: "servers" (the list), "servers-add" (the add card),
/// "servers-edit", "servers-console-setup" (RCON details), "servers-copy" (pick an instance) and
/// "servers-console" (the console pane, not connected).</summary>
/// <remarks>The servers are written into two of the fake instances' servers.dat with the shared
/// ServerListService. Every address is on 127.0.0.1 with a port nothing listens on, so a ping shows the
/// offline state and nothing leaves this machine.</remarks>
public static class ShotsServers
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");
    private static readonly Guid Skyline = new("00000000-0000-4000-8000-000000000101");

    public static bool TryRun(string name)
    {
        Avalonia.Threading.AvaloniaSynchronizationContext.InstallIfNeeded();
        switch (name)
        {
            case "servers": Open(); Shoot("servers"); return true;
            case "servers-add": Open(); Click(ButtonWithText("Add Server")); Pump(1200); Log($"CHECK card open {Shell.IsCardOpen}"); Shoot("servers-add"); return true;
            case "servers-edit": Open(); Click(ButtonWithTip("Rename or re-address this entry")); Pump(1200); Log($"CHECK card open {Shell.IsCardOpen}"); Shoot("servers-edit"); return true;
            case "servers-copy": Open(); Click(ButtonWithTip("Copy this server into another instance")); Pump(1200); Log($"CHECK card open {Shell.IsCardOpen}"); Shoot("servers-copy"); return true;
            case "servers-console-setup":
                Open();
                Click(Find<Button>(Shell).First(b => b.IsVisible && ToolTip.GetTip(b) is string t && t.StartsWith("Set up an RCON console")));
                Pump(1200);
                Log($"CHECK card open {Shell.IsCardOpen}");
                Shoot("servers-console-setup");
                return true;
            case "servers-console":
                Open();
                Click(Find<Button>(Shell).First(b => b.IsVisible && ToolTip.GetTip(b) is string t && t == "Open this server's RCON console"));
                Pump(3000);
                Shoot("servers-console");
                return true;
            case "servers-host": HostShot(0, "servers-host"); return true;
            case "servers-host-settings": HostShot(1, "servers-host-settings"); return true;
            case "servers-host-players": HostShot(2, "servers-host-players"); return true;
            case "servers-host-files": HostShot(3, "servers-host-files"); return true;
            default: return false;
        }
    }

    /// <summary>Escape on the window, so a card a previous scenario left open does not sit over this one.</summary>
    private static void CloseCards()
    {
        for (var i = 0; i < 4 && Shell.IsCardOpen; i++)
        {
            Shell.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape });
            Pump(300);
        }
    }

    /// <summary>The hosting page for the first fake instance, on the given tab. Its server folder gets an
    /// operator and two whitelisted names so the Players tab has rows; nothing is started.</summary>
    private static void HostShot(int tab, string shot)
    {
        CloseCards();
        var run = App.State.Packs.ServerRunDir(Hearthstone);
        Directory.CreateDirectory(run);
        ServerAccessListService.AddOp(run, "mara", null);
        ServerAccessListService.AddToWhitelist(run, "alex", null);
        ServerAccessListService.AddToWhitelist(run, "sam", null);
        var load = App.State.Api.GetPackAsync(Hearthstone);
        while (!load.IsCompleted) Pump(100);
        var page = new ServerHostingPage(load.Result);
        Shell.Navigate(page, clearHistory: true);
        Pump(5000);
        Find<TabControl>(page).First().SelectedIndex = tab;
        Pump(1500);
        Shoot(shot);
    }

    private static ServersPage Open()
    {
        CloseCards();
        var servers = new ServerListService(App.State.Packs);
        foreach (var pack in new[] { Hearthstone, Skyline })
        {
            Directory.CreateDirectory(App.State.Packs.GameDir(pack));
            // The Files tab scenario leaves a three-byte stand-in servers.dat behind, which the service
            // rightly refuses to overwrite: start these instances' lists from nothing.
            var dat = Path.Combine(App.State.Packs.GameDir(pack), "servers.dat");
            if (File.Exists(dat) && Nbt.ReadFile(dat, out _) is null) File.Delete(dat);
        }
        servers.Add(Hearthstone, "Test Realm", "127.0.0.1:25999");
        servers.Add(Hearthstone, "Build Server", "127.0.0.1:25998");
        servers.Add(Skyline, "Test Realm", "127.0.0.1:25999");
        servers.Add(Skyline, "Creative Plots", "127.0.0.1:25997");
        // One server that already has console details, so the console opens without the setup card.
        var admin = App.State.Settings.GetOrCreateServerAdmin("127.0.0.1:25998");
        admin.RconHost = "127.0.0.1";
        admin.RconPort = 25575;
        admin.RconPassword = "test-only";
        admin.Label = "Build Server";

        var page = new ServersPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(5000);
        var list = Find<ListBox>(page).First();
        Log($"CHECK rows={list.ItemCount} (want 3: Test Realm in two instances, Build Server, Creative Plots)");
        return page;
    }

    private static Button ButtonWithTip(string tip) =>
        Find<Button>(Shell).FirstOrDefault(b => b.IsVisible && ToolTip.GetTip(b) is string t && t == tip)
        ?? throw new InvalidOperationException("no button with the tip " + tip);

    private static Button ButtonWithText(string text) =>
        Find<Button>(Shell).FirstOrDefault(b => b.IsVisible && b.Content is StackPanel sp
            && sp.Children.OfType<TextBlock>().Any(t => t.Text == text))
        ?? throw new InvalidOperationException("no button " + text);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
