using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>The tabs of the sharing page, in the order they appear.</summary>
public enum SharingTab
{
    Overview = 0,
    People = 1,
    Activity = 2,
    CloudStorage = 3
}

/// <summary>
/// Sharing: everything the launcher shares, who it is shared with, what changed lately and what it
/// costs on the server. The Windows launcher's SharingHubView, with the same four tabs, the Share menu
/// and Redeem a link.
/// </summary>
/// <remarks>Each tab is built the first time it is shown, so opening the page does not make every tab's
/// server calls.</remarks>
public sealed class SharingPage : UserControl, IShellPage, IRefreshable
{
    private static readonly string[] TabNames = ["Overview", "People & teams", "Activity", "Cloud storage"];

    private readonly SharingHubService _sharing = new();
    private readonly TabControl _tabs;
    private readonly Grid[] _hosts;
    private readonly Control?[] _panels = new Control?[4];
    private readonly bool[] _announced = new bool[4];
    private readonly TextBlock _status = Text("Overview", "caption");
    private readonly TextBlock _connectionNote = Text("Offline - sharing lives on the server, so this is its last known state.", "muted");
    private readonly Button _shareButton;
    private readonly Button _redeemButton;
    private bool _ready;

    public SharingPage()
    {
        var header = new StackPanel
        {
            Margin = new Thickness(28, 22, 28, 0),
            Children =
            {
                Text("Sharing", "h1"),
                Text("What you share, what other people share with you, and who can reach it.", "muted")
            }
        };

        _shareButton = IconLabel("", "Share", "primary", OnShare, "Share an instance, or something you host, with other people");
        _redeemButton = IconLabel("", "Redeem a Link", null, () => _ = RedeemAsync(), "Paste a share link or invite code somebody sent you");
        _connectionNote.IsVisible = false;
        _connectionNote.Margin = new Thickness(0, 0, 8, 0);
        var refresh = IconBtn("", "Reload this tab", () => _ = RefreshAsync());
        var actions = new Grid { Margin = new Thickness(28, 16, 28, 0), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        actions.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _shareButton, _redeemButton } });
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _connectionNote, refresh } };
        Grid.SetColumn(right, 1);
        actions.Children.Add(right);

        var divider = Divider();
        divider.Margin = new Thickness(28, 16, 28, 0);

        _hosts = Enumerable.Range(0, 4).Select(_ => new Grid()).ToArray();
        _tabs = new TabControl { Margin = new Thickness(28, 0, 28, 8) };
        for (var i = 0; i < 4; i++)
        {
            _hosts[i].Children.Add(new TextBlock { Text = "Open this tab to load it.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } });
            _tabs.Items.Add(new TabItem { Header = TabNames[i], Content = _hosts[i] });
        }
        _tabs.SelectionChanged += OnTabChanged;

        var statusBar = new Border { Padding = new Thickness(28, 6), Child = _status };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto") };
        void Place(Control c, int row) { Grid.SetRow(c, row); root.Children.Add(c); }
        Place(header, 0);
        Place(actions, 1);
        Place(divider, 2);
        Place(_tabs, 3);
        Place(statusBar, 4);
        Content = root;

        _ready = true;
        AttachedToVisualTree += (_, _) =>
        {
            App.State.ConnectivityChanged -= UpdateConnectionNote;
            App.State.ConnectivityChanged += UpdateConnectionNote;
            UpdateConnectionNote();
            var i = CurrentIndex;
            if (!_announced[i]) Announce();
            else if (_panels[i] is ISharingHubTab live) _ = live.ReopenAsync();
        };
        DetachedFromVisualTree += (_, _) => App.State.ConnectivityChanged -= UpdateConnectionNote;
    }

    public ShellNav Nav => ShellNav.Sharing;

    private int CurrentIndex => Math.Clamp(_tabs.SelectedIndex, 0, 3);

    private void UpdateConnectionNote() => _connectionNote.IsVisible = App.State.IsOffline;

    private void OnTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        // A ComboBox inside a tab raises the same event; only the tab strip counts.
        if (e.Source is not TabControl || !_ready) return;
        Announce();
    }

    private void Announce()
    {
        var i = CurrentIndex;
        _status.Text = TabNames[i];
        if (_announced[i]) return;
        _announced[i] = true;
        Control panel;
        try
        {
            panel = BuildPanel((SharingTab)i);
        }
        catch (Exception ex)
        {
            AppLog.LogError($"sharing.{(SharingTab)i}", ex);
            panel = new TextBlock
            {
                Text = "That tab could not be opened. The error is in the launcher log.",
                Classes = { "muted" },
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        _hosts[i].Children.Clear();
        _hosts[i].Children.Add(panel);
        _panels[i] = panel;
    }

    private Control BuildPanel(SharingTab tab) => tab switch
    {
        SharingTab.Overview => new SharingOverviewPanel(_sharing),
        SharingTab.People => BuildPeople(),
        SharingTab.Activity => new SharingActivityPanel(),
        _ => new SharingCloudStoragePanel()
    };

    private Control BuildPeople() => new SharingPeoplePanel();

    public Task RefreshAsync()
    {
        var i = CurrentIndex;
        if (_panels[i] is ISharingHubTab live) return live.RefreshAsync();
        _announced[i] = false;
        Announce();
        return Task.CompletedTask;
    }

    // ── header actions ──

    /// <summary>The Share menu: an instance, or something this account hosts.</summary>
    private void OnShare()
    {
        var items = new List<Control>();
        items.Add(MenuRow("An instance...", () => _ = ShareInstanceAsync(), "",
            tip: "Pick one of your instances and go straight to its Share and sync page"));

        var hosted = new MenuItem { Header = "Something you host" };
        var g = new TextBlock { Text = "", FontSize = 12 };
        g.Classes.Add("icon");
        hosted.Icon = g;
        var last = _sharing.Last;
        if (last is null)
            hosted.Items.Add(DisabledRow("Still reading what you host - try again in a moment"));
        else if (last.HostedMine.Count == 0)
            hosted.Items.Add(DisabledRow("Nothing hosted yet. Host a mod, world, resource pack or shader pack from its own page first."));
        else
            foreach (var row in last.HostedMine
                         .OrderBy(r => r.Kind, StringComparer.CurrentCulture)
                         .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                         .Take(60))
            {
                var picked = row;
                hosted.Items.Add(MenuRow($"{row.Name}  ({row.Kind})", () => _ = ShareHostedAsync(picked)));
            }
        items.Add(hosted);
        OpenMenu(_shareButton, items);
    }

    private async Task ShareInstanceAsync()
    {
        // Held down for the life of the card: a second click would stack a second picker.
        _shareButton.IsEnabled = false;
        try
        {
            if (await SharingPickInstanceCard.ShowAsync(MainWindow.Current, _sharing) is not { } pick) return;
            SharingOpen.ShareInstance(pick.Pack.Id, pick.Pack.Name, pick.Detail);
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.share", ex);
            _status.Text = "That could not be opened. The error is in the launcher log.";
        }
        finally { _shareButton.IsEnabled = true; }
    }

    private async Task ShareHostedAsync(SharingRow row)
    {
        try
        {
            if (await SharingOpen.ManageAccessAsync(row, _sharing.Last)) await RefreshOverviewAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.share", ex);
            _status.Text = $"Who can reach '{row.Name}' could not be opened: {SharingHubService.Explain(ex)}";
        }
    }

    // ── redeeming a link ──

    /// <summary>The receiving end of a share link: paste it, see who is sharing what, accept. Team
    /// invite codes work here too.</summary>
    private async Task RedeemAsync()
    {
        _redeemButton.IsEnabled = false;
        try
        {
            var shell = MainWindow.Current;
            var pasted = await InstanceTabsUi.PromptAsync("Redeem a Link", "Share link or invite code", "", "Redeem");
            if (string.IsNullOrWhiteSpace(pasted)) return;
            if (SharingHubService.ParseInviteToken(pasted) is not { } token)
            {
                _status.Text = "That doesn't look like a CloudLauncher share link or invite code.";
                return;
            }

            InvitationPreview? preview = null;
            try { preview = await _sharing.PreviewInvitationAsync(token, CancellationToken.None); }
            catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound) { }
            catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.Forbidden)
            {
                _status.Text = "That invitation was sent to somebody else by name, so it only works for them.";
                return;
            }

            if (preview is null)
            {
                var join = await shell.ConfirmAsync("Join a Team",
                    "That isn't a link to an instance or to anything hosted. If it was sent to you as a "
                    + "team invite code, you can join the team with it.",
                    "Join the Team", "Cancel");
                if (!join) return;
                var team = await _sharing.RedeemTeamCodeAsync(token, CancellationToken.None);
                _status.Text = $"You joined {team.Name}. What it shares shows up on the Overview.";
                await RefreshOverviewAsync();
                return;
            }

            if (preview.Revoked)
            {
                _status.Text = $"{preview.InvitedByUsername} took that link to '{preview.SubjectName}' back. Ask them for a new one.";
                return;
            }
            if (preview.Expired)
            {
                _status.Text = $"That link to '{preview.SubjectName}' has expired. Ask {preview.InvitedByUsername} for a new one.";
                return;
            }

            var message = preview.Message is { Length: > 0 } m ? $"\n\n'{m}'" : "";
            var again = preview.AlreadyAccepted
                ? "\n\nYou have used this invitation before; accepting again changes nothing."
                : "";
            var ok = await shell.ConfirmAsync("Redeem This Link",
                $"{preview.InvitedByUsername} is sharing '{preview.SubjectName}' with you "
                + $"({SharingHubService.DescribePermissions(preview.Permissions)}).{message}{again}",
                "Accept", "Cancel");
            if (!ok) return;

            var redeemed = await _sharing.RedeemAsync(token, CancellationToken.None);
            _status.Text = redeemed.Family == SharedFamily.Instance
                ? $"'{redeemed.Name}' is in your instances now. Download it from its page to play it."
                : $"You can reach '{redeemed.Name}' now.";
            await RefreshOverviewAsync();
            SharingOpen.Open(redeemed.Family, redeemed.Id, redeemed.Name);
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.redeem", ex);
            _status.Text = "That link could not be redeemed: " + SharingHubService.Explain(ex) + ".";
        }
        finally { _redeemButton.IsEnabled = true; }
    }

    private Task RefreshOverviewAsync()
    {
        if (_tabs.SelectedIndex != (int)SharingTab.Overview)
            _tabs.SelectedIndex = (int)SharingTab.Overview; // announces it, which builds and loads it
        return _panels[(int)SharingTab.Overview] is ISharingHubTab overview
            ? overview.RefreshAsync()
            : Task.CompletedTask;
    }
}

/// <summary>What a shared item's buttons do, for every family: open its page, and manage who can
/// reach it (the Windows launcher's SharingActions).</summary>
internal static class SharingOpen
{
    public static void Open(SharingRow row) => Open(row.Family, row.Id, row.Name);

    /// <summary>Opens the thing's own page. An instance has its page; the hosted kinds have no page of
    /// their own on Linux yet, so they open the page that lists that kind.</summary>
    public static void Open(SharedFamily family, Guid id, string name)
    {
        var shell = MainWindow.Current;
        switch (family)
        {
            case SharedFamily.Mod:
                shell.Navigate(new ModsPage());
                shell.Toast($"'{name}' is a hosted mod. Its page is not in the Linux launcher yet.");
                break;
            case SharedFamily.ResourcePack:
                shell.Navigate(new ResourcePacksPage());
                shell.Toast($"'{name}' is a hosted resource pack. Its page is not in the Linux launcher yet.");
                break;
            case SharedFamily.World:
                shell.Navigate(new WorldsPage());
                shell.Toast($"'{name}' is a hosted world. Its page is not in the Linux launcher yet.");
                break;
            case SharedFamily.Bundle:
                shell.Navigate(new ShaderPacksPage());
                shell.Toast($"'{name}' is a bundle. Its page is not in the Linux launcher yet.");
                break;
            default:
                shell.Navigate(new InstancePage(id, name));
                break;
        }
    }

    /// <summary>An instance's sharing page: the Share and sync page when the detail is known,
    /// otherwise the instance's own page, which can fetch it.</summary>
    public static void ShareInstance(Guid id, string name, PackDetail? detail)
    {
        if (detail is not null) MainWindow.Current.Navigate(new InstanceSharePage(detail));
        else MainWindow.Current.Navigate(new InstancePage(id, name));
    }

    /// <summary>Opens access management: an instance's sharing page, the people card for a hosted
    /// mod, world or resource pack, or a bundle's own page.</summary>
    /// <returns>True when a card closed and the list may be stale; false when this navigated away.</returns>
    public static async Task<bool> ManageAccessAsync(SharingRow row, SharingSnapshot? snapshot)
    {
        var shell = MainWindow.Current;
        switch (row.Family)
        {
            case SharedFamily.Mod:
            {
                var detail = await App.State.Api.GetModAsync(row.Id);
                await PermissionsCard.ShowAsync(PermissionsCard.ForMod(detail));
                return true;
            }
            case SharedFamily.World:
            {
                var detail = await App.State.Api.GetSharedWorldAsync(row.Id);
                await PermissionsCard.ShowAsync(PermissionsCard.ForWorld(detail));
                return true;
            }
            case SharedFamily.ResourcePack:
            {
                var detail = await App.State.Api.GetResourcePackAsync(row.Id);
                await PermissionsCard.ShowAsync(PermissionsCard.ForResourcePack(detail));
                return true;
            }
            case SharedFamily.Bundle:
                Open(row);
                return false;
            default:
                if (snapshot?.Details.TryGetValue(row.Id, out var pack) == true) shell.Navigate(new InstanceSharePage(pack));
                else shell.Navigate(new InstancePage(row.Id, row.Name));
                return false;
        }
    }
}
