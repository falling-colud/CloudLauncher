using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>The planning page's "Show in Discord": the channels a pack's boards are posted to, and
/// linking a new one, through a pasted channel webhook or (when the server has the app) a /plan link
/// code. The server does the posting and keeps the messages current; this card only manages the links.</summary>
public sealed class PlanDiscordCard : UserControl
{
    private readonly TaskCompletionSource<bool> _done = new();
    private readonly Guid _packId;
    private readonly string _boardId;
    private readonly IReadOnlyList<(string Id, string Name)> _keptOut;
    private PackDiscordInfo? _info;
    private bool _busy;

    private readonly StackPanel _linkList = new();
    private readonly Border _linkBox = new() { IsVisible = false, Padding = new Thickness(4), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
    private readonly TextBlock _empty = new() { Text = "Loading..." };
    private readonly TextBlock _keptOutLabel = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 8, 0, 0), IsVisible = false };
    private readonly TextBox _webhook = new() { Watermark = "https://discord.com/api/webhooks/..." };
    private readonly Button _link = new() { Content = "Link", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(16, 5) };
    private readonly CheckBox _onlyBoard = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _botPanel = new() { IsVisible = false, Margin = new Thickness(0, 14, 0, 0) };
    private readonly Button _code = new() { Content = "Get a code", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 5) };
    private readonly Border _codePanel = new() { IsVisible = false, Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
    private readonly TextBlock _command = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _statusLabel = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };

    public PlanDiscordCard(Guid packId, string boardId, string boardName, IReadOnlyList<(string Id, string Name)>? keptOut = null)
    {
        _packId = packId;
        _boardId = boardId;
        _keptOut = keptOut ?? [];
        _onlyBoard.Content = $"Only this board ({boardName})";
        var shell = new Border { Width = 560 };
        shell.Classes.Add("dialog");
        Content = shell;

        TextBlock Cap(string text, Thickness margin)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin };
            t.Classes.Add("caption");
            return t;
        }
        var heading = new TextBlock { Text = "Show in Discord" };
        heading.Classes.Add("h2");
        var intro = new TextBlock
        {
            Text = "Every board becomes a message in the channel: a picture of it and how far along each section is. The messages follow every change to the boards by themselves, and link to a live view anyone there can zoom around.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0)
        };
        intro.Classes.Add("muted");
        var channels = new TextBlock { Text = "Channels", Margin = new Thickness(0, 18, 0, 6) };
        channels.Classes.Add("h3");
        _linkBox.Child = _linkList;
        _empty.Classes.Add("caption");
        _keptOutLabel.Classes.Add("caption");
        var add = new TextBlock { Text = "Add a channel", Margin = new Thickness(0, 18, 0, 6) };
        add.Classes.Add("h3");

        var webhookRow = new Grid { Margin = new Thickness(0, 8, 0, 0), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        webhookRow.Children.Add(_webhook);
        Grid.SetColumn(_link, 1);
        _link.Classes.Add("primary");
        webhookRow.Children.Add(_link);

        var invite = new Button { Content = "Add the app to a server", Padding = new Thickness(12, 5) };
        var botButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { invite, _code } };
        var copy = new Button { Content = "Copy", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        copy.Classes.Add("link");
        var codeRow = new DockPanel();
        DockPanel.SetDock(copy, Dock.Right);
        codeRow.Children.Add(copy);
        codeRow.Children.Add(_command);
        _codePanel.Child = codeRow;
        _botPanel.Children.Add(Cap("Or use the CloudLauncher app: add it to the server, get a code, and type the command in the channel. Boards the app posts have a button that opens them right inside Discord.", new Thickness(0)));
        _botPanel.Children.Add(botButtons);
        _botPanel.Children.Add(_codePanel);

        var close = new Button { Content = "Close", Padding = new Thickness(14, 5) };
        var bottom = new Grid { Margin = new Thickness(0, 18, 0, 0), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _statusLabel.Classes.Add("caption");
        bottom.Children.Add(_statusLabel);
        Grid.SetColumn(close, 1);
        bottom.Children.Add(close);

        shell.Child = new StackPanel
        {
            Children =
            {
                heading, intro, channels, _linkBox, _empty, _keptOutLabel, add,
                Cap("In Discord, open the channel's settings, then Integrations, Webhooks, New Webhook, Copy Webhook URL. Paste it here.", new Thickness(0)),
                webhookRow, _onlyBoard, _botPanel, bottom
            }
        };

        _link.Click += (_, _) => _ = LinkWebhookAsync();
        _code.Click += (_, _) => _ = GetCodeAsync();
        invite.Click += (_, _) => { if (_info?.BotInviteUrl is { } url && !SafeLaunch.OpenUrl(url)) Status("That link can't be opened."); };
        copy.Click += async (_, _) =>
        {
            try
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb) { await cb.SetTextAsync(_command.Text ?? ""); Status("Copied."); }
                else Status("The clipboard is busy; try again.");
            }
            catch { Status("The clipboard is busy; try again."); }
        };
        close.Click += (_, _) => Cancel();
        _webhook.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = LinkWebhookAsync(); } };
        AttachedToVisualTree += async (_, _) => await LoadAsync();
    }

    public Task<bool> Completion => _done.Task;
    public void Cancel() => _done.TrySetResult(true);

    private static ApiClient Api => App.State.Api;

    private async Task LoadAsync()
    {
        try
        {
            _info = await Api.GetPackDiscordAsync(_packId);
        }
        catch (Exception ex) when (ex is ApiException or OfflineException or HttpRequestException)
        {
            _empty.Text = "";
            Status(Describe(ex));
            return;
        }
        if (_info is null)
        {
            _empty.Text = "";
            Status("This server can't post boards to Discord yet.");
            _webhook.IsEnabled = _link.IsEnabled = _onlyBoard.IsEnabled = false;
            return;
        }
        _botPanel.IsVisible = _info.BotAvailable;
        RenderLinks();
    }

    private void RenderLinks()
    {
        var links = _info?.Links ?? [];
        _linkList.Children.Clear();
        foreach (var link in links) _linkList.Children.Add(Row(link));
        _linkBox.IsVisible = links.Count > 0;
        _empty.Text = links.Count > 0 ? "" : "Not shown in any channel yet.";
        _empty.IsVisible = links.Count == 0;
        _keptOutLabel.Text = KeptOutLine();
        _keptOutLabel.IsVisible = links.Count > 0;
    }

    private string KeptOutLine()
    {
        const string how = "To leave a board out of Discord, untick Discord at the top of the board.";
        if (_keptOut.Count == 0) return how;
        var names = _keptOut.Select(b => b.Name).ToList();
        var list = names.Count <= 4 ? string.Join(", ", names) : string.Join(", ", names.Take(3)) + $" and {names.Count - 3} more";
        return $"{how} Left out now: {list}.";
    }

    private int KeptOutOf(PackDiscordLinkDto link) =>
        _keptOut.Count(b => link.BoardId is null || b.Id == link.BoardId);

    private Control Row(PackDiscordLinkDto link)
    {
        var row = new DockPanel { Margin = new Thickness(8, 6, 6, 6) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (link.ViewUrl is { } view)
            buttons.Children.Add(LinkButtonFor("Open", "Open the live boards in your browser", () => SafeLaunch.OpenUrl(view)));
        if (link.State != "pending")
            buttons.Children.Add(LinkButtonFor("Redraw", "Post every board again now", () => _ = RefreshAsync(link)));
        buttons.Children.Add(LinkButtonFor("Remove", "Stop showing the boards there and take their messages down", () => _ = RemoveAsync(link)));
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = link.Label is { Length: > 0 } label ? label : link.Mode == "bot" ? "Discord channel" : "Discord webhook";
        if (link.BoardName is { } board) title += "  ·  " + board;
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var state = new TextBlock { Text = StateLine(link), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        state.Classes.Add("caption");
        if (link.State == "broken") state.Classes.Add("danger");
        text.Children.Add(state);
        row.Children.Add(text);
        return row;
    }

    private string StateLine(PackDiscordLinkDto link) => link.State switch
    {
        "pending" => $"Waiting for /plan link code:{link.Code} in a channel"
                     + (link.CodeExpiresAt is { } at ? $" (until {at.ToLocalTime():t})" : ""),
        "broken" => "Stopped: " + (link.LastError ?? "the channel can't be posted to any more."),
        _ when link.BoardId is not null && KeptOutOf(link) > 0 =>
            "Its board is kept out of Discord: tick Discord at the top of the board to show it here",
        _ when link.PublishedAt is null => "Posting the boards...",
        _ when link.LastError is { } error => error,
        _ when link.BoardId is not null => "Kept up to date",
        _ => KeptOutOf(link) switch
        {
            0 => "Every board, kept up to date",
            1 => "Every board but one, kept up to date",
            var n => $"Every board but {n}, kept up to date"
        }
    };

    private Button LinkButtonFor(string text, string tip, Action click)
    {
        var button = new Button { Content = text, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        button.Classes.Add("link");
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => { if (!_busy) click(); };
        return button;
    }

    private async Task LinkWebhookAsync()
    {
        var url = (_webhook.Text ?? "").Trim();
        if (url.Length == 0)
        {
            Status("Paste the channel's webhook URL first.");
            _webhook.Focus();
            return;
        }
        await RunAsync(async () =>
        {
            await Api.CreatePackDiscordLinkAsync(_packId, url, _onlyBoard.IsChecked == true ? _boardId : null);
            _webhook.Text = "";
            Status("Linked. The boards show up in the channel in a few seconds.");
        });
    }

    private async Task GetCodeAsync()
    {
        await RunAsync(async () =>
        {
            var link = await Api.CreatePackDiscordLinkAsync(_packId, null, _onlyBoard.IsChecked == true ? _boardId : null);
            _command.Text = $"/plan link code:{link.Code}";
            _codePanel.IsVisible = true;
            Status("Type the command in the channel within 30 minutes. It needs the Manage Channels permission.");
        });
    }

    private Task RefreshAsync(PackDiscordLinkDto link) => RunAsync(async () =>
    {
        await Api.RefreshPackDiscordLinkAsync(_packId, link.Id);
        Status("Redrawing the boards there now.");
    });

    private async Task RemoveAsync(PackDiscordLinkDto link)
    {
        if (!await MainWindow.Current.ConfirmAsync("Stop showing the boards there?",
                "Their messages are taken down from the channel. You can link it again any time.", "Remove", "Cancel", danger: true))
            return;
        await RunAsync(async () =>
        {
            await Api.DeletePackDiscordLinkAsync(_packId, link.Id);
            Status("Removed.");
        });
    }

    /// <summary>One change at a time: runs it, then shows the list as the server has it now.</summary>
    private async Task RunAsync(Func<Task> change)
    {
        if (_busy) return;
        _busy = true;
        _link.IsEnabled = _code.IsEnabled = false;
        try
        {
            await change();
            _info = await Api.GetPackDiscordAsync(_packId) ?? _info;
            RenderLinks();
        }
        catch (Exception ex) when (ex is ApiException or OfflineException or HttpRequestException)
        {
            Status(Describe(ex));
        }
        finally
        {
            _busy = false;
            _link.IsEnabled = _code.IsEnabled = true;
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        ApiException api => ApiClient.ServerSentence(api) ?? api.Message,
        OfflineException off => off.Message,
        _ => "Couldn't reach the server."
    };

    private void Status(string text) => _statusLabel.Text = text;
}
