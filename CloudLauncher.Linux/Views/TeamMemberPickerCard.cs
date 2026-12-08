using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

public sealed record PeoplePick(Guid? UserId, string Username, TeamRole Role);

public sealed record PeopleRow(Guid? UserId, string Username, string Detail);

/// <summary>
/// A card to pick a person: one of a team's members (to hand the team over) or any account found by
/// searching its name (to invite). The Windows launcher's TeamMemberPickerDialog.
/// </summary>
public sealed class TeamMemberPickerCard : Border
{
    private const int SearchDebounceMs = 450;

    private readonly TaskCompletionSource<PeoplePick?> _tcs = new();
    private readonly List<PeopleRow> _local = [];
    private readonly TeamsApi? _teams;
    private readonly HashSet<string> _exclude;
    private readonly bool _searchMode;
    private readonly TextBox _search;
    private readonly ListBox _list = new() { MaxHeight = 260, MinHeight = 120 };
    private readonly TextBlock _note = Text("", "muted", wrap: true);
    private readonly ComboBox? _role;
    private readonly bool _showRole;
    private DispatcherTimer? _debounce;
    private CancellationTokenSource? _searchCts;
    private string _lastQuery = "";

    private TeamMemberPickerCard(string title, string description, string actionText, string placeholder,
        IEnumerable<PeopleRow>? people, TeamsApi? teams, ISet<string>? exclude, bool showRole, bool canPickAdmin)
    {
        _teams = teams;
        _searchMode = teams is not null;
        _showRole = showRole;
        _exclude = new HashSet<string>(exclude ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
        if (people is not null) _local.AddRange(people);
        Width = 480;
        Classes.Add("dialog");

        _search = new TextBox { Watermark = placeholder, Margin = new Thickness(0, 14, 0, 8) };
        _search.TextChanged += (_, _) =>
        {
            if (_searchMode) RestartDebounce();
            else ApplyLocalFilter();
        };
        _search.KeyDown += OnSearchKeyDown;
        _list.DoubleTapped += (_, _) => Accept();
        _list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<PeopleRow>((row, _) =>
        {
            if (row is null) return new TextBlock();
            var texts = new StackPanel
            {
                Children = { Text(row.Username, null, trim: true), Text(row.Detail, "caption", trim: true) }
            };
            var g = Glyph("");
            g.Margin = new Thickness(0, 0, 10, 0);
            return new StackPanel { Orientation = Orientation.Horizontal, Children = { g, texts } };
        });
        _note.Margin = new Thickness(4, 8);
        var well = new Border { Child = new StackPanel { Children = { _list, _note } } };
        well.Classes.Add("well");

        var panel = new StackPanel();
        panel.Children.Add(Text(title, "h2", wrap: true));
        panel.Children.Add(Text(description, "muted", wrap: true));
        panel.Children.Add(_search);
        panel.Children.Add(well);
        if (showRole)
        {
            _role = new ComboBox { SelectedIndex = 0, MinWidth = 280 };
            _role.Items.Add(new ComboBoxItem { Content = "Member - can see what the team can see" });
            _role.Items.Add(new ComboBoxItem { Content = "Admin - can also invite and remove members", IsEnabled = canPickAdmin });
            ToolTip.SetTip(_role, canPickAdmin
                ? "An admin can invite people and remove ordinary members. Ownership is handed over separately."
                : "Only the team's owner can make somebody an admin.");
            var roleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0), Children = { Text("Joins as", "caption"), _role } };
            panel.Children.Add(roleRow);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(Btn("Cancel", "ghost", () => _tcs.TrySetResult(null)));
        buttons.Children.Add(Btn(actionText, "primary", Accept));
        panel.Children.Add(buttons);
        Child = panel;

        AttachedToVisualTree += (_, _) =>
        {
            Dispatcher.UIThread.Post(() => _search.Focus(), DispatcherPriority.Background);
            if (_searchMode) ShowNote("Start typing a username. Two letters is enough.");
            else ApplyLocalFilter();
        };
        DetachedFromVisualTree += (_, _) => { _debounce?.Stop(); _searchCts?.Cancel(); };
    }

    private Task<PeoplePick?> Result => _tcs.Task;

    private void Cancel() => _tcs.TrySetResult(null);

    /// <summary>Picks one of a team's members.</summary>
    public static async Task<PeoplePick?> PickAsync(IReadOnlyList<TeamMemberRow> members, string title,
        string description, string actionText)
    {
        var rows = members
            .OrderBy(m => m.Username, StringComparer.OrdinalIgnoreCase)
            .Select(m => new PeopleRow(m.UserId, m.Username, $"{SharingPeoplePanel.RoleWord(m.Role).ToLowerInvariant()} · {m.JoinedLabel}"))
            .ToList();
        var card = new TeamMemberPickerCard(title, description, actionText, "Filter members", rows,
            teams: null, exclude: null, showRole: false, canPickAdmin: false);
        return await MainWindow.Current.ShowCardAsync(card, card.Result, card.Cancel);
    }

    /// <summary>Searches accounts to invite to a team.</summary>
    public static async Task<PeoplePick?> InviteAsync(TeamsApi teams, string teamName, ISet<string> alreadyOn, bool canPickAdmin)
    {
        var card = new TeamMemberPickerCard($"Invite to {teamName}",
            "They get an invitation and decide for themselves. Nobody is added to a team without saying yes.",
            "Send Invitation", "Search for a username", people: null, teams: teams, exclude: alreadyOn,
            showRole: true, canPickAdmin: canPickAdmin);
        return await MainWindow.Current.ShowCardAsync(card, card.Result, card.Cancel);
    }

    private void RestartDebounce()
    {
        if (_debounce is null)
        {
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SearchDebounceMs) };
            _debounce.Tick += (_, _) => { _debounce.Stop(); _ = SearchAsync(); };
        }
        _debounce.Stop();
        _debounce.Start();
    }

    private void ApplyLocalFilter()
    {
        var q = (_search.Text ?? "").Trim();
        var rows = q.Length == 0 ? _local : _local.Where(r => r.Username.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        Show(rows, q.Length == 0 ? "Nobody else is on this team yet." : "Nobody on this team matches that.");
    }

    private async Task SearchAsync()
    {
        if (_teams is null) return;
        var q = (_search.Text ?? "").Trim();
        if (string.Equals(q, _lastQuery, StringComparison.Ordinal)) return;
        _lastQuery = q;
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        if (q.Length < 2)
        {
            _list.ItemsSource = null;
            ShowNote("Start typing a username. Two letters is enough.");
            return;
        }
        ShowNote("Searching...");
        try
        {
            var page = await _teams.SearchUsersAsync(q, cts.Token);
            if (cts.IsCancellationRequested) return;
            var rows = page.Items
                .Select(u => new PeopleRow(u.Id, u.Username, _exclude.Contains(u.Username) ? "already on this team" : "CloudLauncher account"))
                .ToList();
            Show(rows, $"No account starts with '{q}'. Usernames are matched from the start, so try fewer letters.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            AppLog.LogError("teams", ex);
            _list.ItemsSource = null;
            ShowNote("That search did not work. " + TeamsApi.Explain(ex, "The server did not answer.")
                     + " You can still type the username exactly and send the invitation.");
        }
    }

    private void Show(IReadOnlyList<PeopleRow> rows, string emptyText)
    {
        _list.ItemsSource = rows;
        _list.SelectedIndex = rows.Count > 0 ? 0 : -1;
        if (rows.Count == 0) ShowNote(emptyText);
        else _note.IsVisible = false;
    }

    private void ShowNote(string text)
    {
        _note.Text = text;
        _note.IsVisible = true;
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && _list.ItemCount > 0)
        {
            if (_list.SelectedIndex < 0) _list.SelectedIndex = 0;
            _list.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            // Enter must not wait out the debounce, or the first press searches and the second picks.
            _debounce?.Stop();
            if (_searchMode && _list.SelectedItem is null) { _ = SearchAsync(); return; }
            Accept();
        }
    }

    private void Accept()
    {
        var role = _showRole && _role?.SelectedIndex == 1 ? TeamRole.Admin : TeamRole.Member;
        if (_list.SelectedItem is PeopleRow row)
        {
            _tcs.TrySetResult(new PeoplePick(row.UserId, row.Username, role));
            return;
        }
        // Nothing matched: send what was typed and let the server say whether that account exists.
        if (!_searchMode) return;
        var typed = (_search.Text ?? "").Trim();
        if (typed.Length == 0) return;
        _tcs.TrySetResult(new PeoplePick(null, typed, role));
    }
}
