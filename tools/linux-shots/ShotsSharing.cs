using Avalonia.Controls;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenarios for the Sharing page (its four tabs), the Storage page and the Teams page:
/// "sharing", "sharing-people", "sharing-activity", "sharing-cloud", "storage", "teams",
/// "sharing-share-menu" (the instance picker card), "sharing-redeem" (the paste card).</summary>
public static class ShotsSharing
{
    public static bool TryRun(string name)
    {
        switch (name)
        {
            case "sharing":
                Shell.Navigate(new SharingPage(), clearHistory: true);
                Pump(4000);
                Shoot(name);
                return true;

            case "sharing-people":
                Tab(1, 4000, name);
                return true;

            case "sharing-activity":
                Tab(2, 3000, name);
                return true;

            case "sharing-cloud":
                Tab(3, 3000, name);
                return true;

            case "storage":
                Shell.Navigate(new StoragePage(), clearHistory: true);
                Pump(8000);
                Shoot(name);
                return true;

            case "teams":
                Shell.Navigate(new TeamsPage(), clearHistory: true);
                Pump(4000);
                Shoot(name);
                return true;

            case "sharing-pick":
                _ = SharingPickInstanceCard.ShowAsync(Shell, new CloudLauncher.Services.SharingHubService());
                Pump(3000);
                Shoot(name);
                Shell.RaiseEvent(new Avalonia.Input.KeyEventArgs
                {
                    RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                    Key = Avalonia.Input.Key.Escape
                });
                Pump(300);
                return true;

            case "instance-share":
                InstanceShare(name);
                return true;

            default:
                return false;
        }
    }

    private static void Tab(int index, int wait, string name)
    {
        var page = new SharingPage();
        Shell.Navigate(page, clearHistory: true);
        Pump(600);
        var tabs = Find<TabControl>(page).First();
        tabs.SelectedIndex = index;
        Pump(wait);
        Shoot(name);
    }

    private static void InstanceShare(string name)
    {
        var pack = Await(CloudLauncher.App.State.Api.ListPacksAsync(), 15000)?.FirstOrDefault();
        if (pack is null) { Log("instance-share: no instance"); return; }
        var detail = Await(CloudLauncher.App.State.Api.GetPackAsync(pack.Id), 15000);
        if (detail is null) { Log("instance-share: pack not read"); return; }
        Shell.Navigate(new InstanceSharePage(detail), clearHistory: true);
        Pump(4000);
        Shoot(name);
    }

    private static T? Await<T>(Task<T> task, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump(50);
        return task.IsCompletedSuccessfully ? task.Result : default;
    }
}
