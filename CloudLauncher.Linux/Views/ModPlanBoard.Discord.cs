using Avalonia;
using Avalonia.Controls;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

// The board's Discord tick. While one of the pack's Discord channels shows the open board, a "Discord"
// box sits beside its name at the top: untick it and the server keeps that board out of every channel,
// and out of the live view and the Activity their messages open (PlanDocData.ShownIn on the server).
// The tick is the board's ShowInDiscord, so it saves and syncs with the boards the way their names do,
// and like a name it isn't a step Ctrl+Z goes back through: undoing a card move must never put a board
// back in Discord. Which channels there are comes from the server, the same list Tools > Show in Discord
// manages, looked up when the page opens and again after that card closes.
public sealed partial class ModPlanBoard
{
    private static readonly Dictionary<Guid, (IReadOnlyList<PackDiscordLinkDto> Links, DateTimeOffset At)> SeenDiscordLinks = new();
    private static readonly TimeSpan DiscordLinksFresh = TimeSpan.FromSeconds(30);

    private readonly CheckBox _discordToggle = new() { Content = "Discord", IsVisible = false, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private IReadOnlyList<PackDiscordLinkDto>? _discordLinks;
    private Guid _discordLinksPack;
    private bool _discordLinksLoading, _discordLinksAgain, _discordUpdating;

    private void InitDiscordToggle()
    {
        _discordToggle.IsCheckedChanged += (_, _) => OnDiscordToggled();
    }

    private bool InDiscordChannel(PlanBoard board) =>
        _discordLinksPack == _packId && _discordLinks is { Count: > 0 } links
        && links.Any(l => l.BoardId is null || l.BoardId == board.Id);

    private async Task LoadDiscordLinksAsync(bool force = false)
    {
        var packId = _packId;
        if (packId == Guid.Empty) return;
        var api = App.State.Api;
        if (!api.IsSignedIn || api.IsLocalPack(packId))
        {
            ShowDiscordLinks(packId, null);
            return;
        }
        if (SeenDiscordLinks.TryGetValue(packId, out var seen))
        {
            ShowDiscordLinks(packId, seen.Links);
            if (!force && DateTimeOffset.UtcNow - seen.At < DiscordLinksFresh) return;
        }
        if (_discordLinksLoading)
        {
            _discordLinksAgain |= force;
            return;
        }

        _discordLinksLoading = true;
        try
        {
            var info = await api.GetPackDiscordAsync(packId);
            IReadOnlyList<PackDiscordLinkDto> links = info?.Links ?? [];
            SeenDiscordLinks[packId] = (links, DateTimeOffset.UtcNow);
            ShowDiscordLinks(packId, links);
        }
        catch (Exception ex)
        {
            AppLog.Log("plans", $"Discord channels of {packId:N} not looked up: {ex.Message}");
        }
        finally
        {
            _discordLinksLoading = false;
        }
        if (_discordLinksAgain)
        {
            _discordLinksAgain = false;
            await LoadDiscordLinksAsync(force: true);
        }
    }

    private void ShowDiscordLinks(Guid packId, IReadOnlyList<PackDiscordLinkDto>? links)
    {
        if (packId != _packId) return; // answered for a pack that is no longer open
        var before = _discordLinksPack == packId ? Coverage(_discordLinks) : "";
        _discordLinks = links;
        _discordLinksPack = packId;
        // The rail marks the boards kept out of Discord, so it is redrawn when the boards a channel shows change.
        if (Coverage(links) != before) RefreshBoardRail();
        else UpdateDiscordToggle();
    }

    private static string Coverage(IReadOnlyList<PackDiscordLinkDto>? links) =>
        links is null ? "" : string.Join(",", links.Select(l => l.BoardId ?? "*").Order(StringComparer.Ordinal));

    /// <summary>Only someone whose changes reach the server can change what Discord shows.</summary>
    private bool CanChangeDiscordTick =>
        App.State.PlanSync.StateOf(_packId) != PlanSyncState.ViewOnly
        && (App.State.Api.PeekPackDetail(_packId)?.EffectivePermissions.HasFlag(PackPermissions.UploadShared) ?? true);

    private void UpdateDiscordToggle()
    {
        try
        {
            var board = _board;
            if (board is null || !InDiscordChannel(board))
            {
                _discordToggle.IsVisible = false;
                return;
            }
            _discordUpdating = true;
            _discordToggle.IsVisible = true;
            _discordToggle.IsChecked = board.ShowInDiscord;
            _discordUpdating = false;
            var canChange = CanChangeDiscordTick;
            _discordToggle.IsEnabled = canChange;
            var where = ChannelNames(board);
            ToolTip.SetTip(_discordToggle, !canChange
                ? $"{(board.ShowInDiscord ? "Shown in" : "Kept out of")} {where}. Only the pack's editors can change that."
                : board.ShowInDiscord
                    ? $"Shown in {where}. Untick to keep this board out of Discord: it comes down from there, "
                      + "and the live view the messages link to stops showing it."
                    : $"Kept out of {where}. Tick to show this board there again.");
        }
        catch (Exception ex) { _discordUpdating = false; AppLog.LogError(nameof(ModPlanBoard), ex); }
    }

    private string ChannelNames(PlanBoard board)
    {
        var names = (_discordLinks ?? [])
            .Where(l => l.BoardId is null || l.BoardId == board.Id)
            .Select(l => l.Label is { Length: > 1 } label && label[0] == '#' ? label : "a Discord channel")
            .ToList();
        return names.Count switch
        {
            0 => "Discord",
            1 => names[0],
            2 when names[0] != names[1] => $"{names[0]} and {names[1]}",
            _ => $"{names.Count} Discord channels"
        };
    }

    private void OnDiscordToggled()
    {
        if (_board is null || _discordUpdating) return;
        var show = _discordToggle.IsChecked == true;
        if (_board.ShowInDiscord == show) return;
        _board.ShowInDiscord = show;
        Save(); // saved and synced, but no undo step (see the top of this file)
        RefreshBoardRail();

        var offline = App.State.PlanSync.StateOf(_packId) == PlanSyncState.Offline;
        _status.Text = show ? "Shown in Discord again." : "Kept out of Discord.";
        ToolTip.SetTip(_status, (show
            ? "The board goes back up in the pack's Discord channels"
            : "The board comes down from the pack's Discord channels, and the live view their messages link to stops showing it")
            + (offline ? " once the server can be reached." : " within half a minute."));
    }

    /// <summary>The channels this pack's boards are posted to in Discord. The server posts from its own
    /// copy of the boards, so this needs the account the pack lives on.</summary>
    private async Task ShowInDiscordAsync()
    {
        if (_board is null) return;
        if (!App.State.Api.IsSignedIn || App.State.Api.IsLocalPack(_packId))
        {
            _status.Text = "Boards can be shown in Discord once this instance is on your account.";
            return;
        }
        var keptOut = Plans.Boards(_packId).Where(b => !b.ShowInDiscord).Select(b => (b.Id, b.Name)).ToList();
        var card = new PlanDiscordCard(_packId, _board.Id, _board.Name, keptOut);
        await MainWindow.Current.ShowCardAsync(card, card.Completion, card.Cancel);
        await LoadDiscordLinksAsync(force: true); // a channel may have been linked or removed there
    }
}
