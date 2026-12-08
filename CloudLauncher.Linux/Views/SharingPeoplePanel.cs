using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>
/// Teams, end to end: create one, invite people, decide what each of them may do, and see everything
/// the team can reach. The Windows launcher's SharingPeoplePanel: it is the sharing page's People and
/// teams tab, and the Teams page wraps the same panel.
/// </summary>
/// <remarks>Actions the viewer's role forbids are hidden. Actions that need the server stay visible but
/// are disabled offline, with the reason on them. Filtering is local; the open team stays open even
/// when the filter hides its row.</remarks>
public sealed class SharingPeoplePanel : UserControl, ISharingHubTab
{
    private const int InviteDays = 14;

    private readonly TeamsApi _teams = new(App.State.Settings, App.State.Api);
    private readonly PanelFrame _frame;

    private readonly Button _newTeam;
    private readonly Button _join;
    private readonly TextBlock _count = Text("", "caption");
    private readonly TextBox _search = Search("Filter teams", 200);
    private readonly Button _refresh;
    private readonly Border _staleBanner = new() { IsVisible = false };
    private readonly TextBlock _staleText = Text("", "caption", wrap: true);
    private readonly Border _myInvitesCard = new() { IsVisible = false };
    private readonly TextBlock _myInvitesHeadline = Text("", "h3");
    private readonly StackPanel _myInvitesList = new();

    private readonly StackPanel _teamList = new();
    private readonly StackPanel _detailStack = new() { IsVisible = false };
    private readonly Control _noSelection;
    private readonly Border _detailColour = new() { Width = 8, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 12, 0) };
    private readonly TextBlock _detailName = Text("", "h3", trim: true);
    private readonly TextBlock _detailSub = Text("", "caption", wrap: true);
    private readonly Border _detailRole = Pill("");
    private readonly WrapPanel _detailButtons = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _inviteButton;
    private readonly Button _transferButton;
    private readonly Button _renameButton;
    private readonly Button _leaveButton;
    private readonly Button _deleteButton;
    private readonly Button _copyIdButton;
    private readonly Button _newLinkButton;
    private readonly TextBlock _membersCount = Text("", "caption");
    private readonly StackPanel _membersList = new();
    private readonly TextBlock _membersNote = Text("", "muted", wrap: true);
    private readonly Border _invitesCard;
    private readonly StackPanel _invitesList = new();
    private readonly TextBlock _invitesNote = Text("", "muted", wrap: true);
    private readonly TextBlock _sharedCount = Text("", "caption");
    private readonly StackPanel _sharedList = new();
    private readonly TextBlock _sharedNote = Text("", "muted", wrap: true);

    private List<TeamSummary> _all = [];
    private readonly List<TeamMemberRow> _memberRows = [];
    private TeamDetail? _selected;
    private TeamRole _myRole = TeamRole.Member;
    private bool _offline;
    private string _offlineReason = "the server is not answering";
    private int _sort;
    private CancellationTokenSource? _detailCts;
    private bool _started;

    /// <summary>True when a host draws its own primary New Team button.</summary>
    public bool HostProvidesPrimaryAction { get; set; }

    public SharingPeoplePanel()
    {
        _newTeam = IconLabel("", "New Team", "primary", () => _ = CreateTeamAsync(), "Create a team. The name only has to be unique among your own teams.");
        _join = IconLabel("", "Join with a Code", null, () => _ = JoinWithCodeAsync(), "Join a team somebody sent you an invite code for");
        _refresh = IconBtn("", "Refresh your teams (F5)", () => _ = LoadAsync());
        var sort = IconBtn("", "How the team list is ordered", () => { });
        sort.Click += (_, _) => OpenMenu(sort,
        [
            MenuRow("Name", () => SetSort(0), _sort == 0 ? "" : null),
            MenuRow("Members", () => SetSort(1), _sort == 1 ? "" : null),
            MenuRow("Shared items", () => SetSort(2), _sort == 2 ? "" : null),
            MenuRow("Teams I own first", () => SetSort(3), _sort == 3 ? "" : null)
        ]);
        _search.TextChanged += (_, _) => ApplyFilter();

        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 10), ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var leftTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _newTeam, _join } };
        var rightTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { _count, sort, _search, _refresh } };
        Grid.SetColumn(rightTools, 2);
        toolbar.Children.Add(leftTools);
        toolbar.Children.Add(rightTools);

        // invitations waiting for me
        _myInvitesCard.Classes.Add("card");
        _myInvitesCard.Margin = new Thickness(0, 12, 0, 10);
        _myInvitesCard.Child = new StackPanel { Children = { _myInvitesHeadline, _myInvitesList } };

        _staleBanner.Classes.Add("well");
        _staleBanner.Padding = new Thickness(12, 8);
        _staleBanner.Margin = new Thickness(0, 0, 0, 10);
        var retry = Btn("Retry", "link", () => _ = LoadAsync(), "Ask the server for your teams again");
        var stale = new DockPanel();
        DockPanel.SetDock(retry, Dock.Right);
        stale.Children.Add(retry);
        stale.Children.Add(_staleText);
        _staleBanner.Child = stale;

        // detail buttons
        _inviteButton = IconLabel("", "Invite People", null, () => _ = InviteAsync(), "Invite somebody by username, or mint a code anybody can use");
        _transferButton = IconLabel("", "Transfer Ownership", null, () => _ = TransferAsync(), "Hand the team to another member. You stay on it as an admin.");
        _renameButton = IconLabel("", "Rename", null, () => { if (_selected is { } t) _ = RenameAsync(t.Id, t.Name); }, "Rename the team (F2). Only has to be unique among your own.");
        _leaveButton = IconLabel("", "Leave Team", null, () => _ = LeaveAsync(), "Take yourself off this team. You lose whatever it shares with you.");
        _deleteButton = Btn("Delete Team", "danger", () => _ = DeleteAsync(), "Delete the team. Everything shared with it loses that access.");
        _copyIdButton = IconBtn("", "Copy this team's ID - works offline", () => _ = CopyAsync(_selected?.Id.ToString(), "Team ID copied."));
        _newLinkButton = Btn("New Invite Code", null, () => _ = MintLinkAsync(), "Mint a code anybody can use to join, until you revoke it");
        foreach (var b in new Control[] { _inviteButton, _transferButton, _renameButton, _leaveButton, _deleteButton, _copyIdButton })
        {
            b.Margin = new Thickness(0, 0, 8, 6);
            _detailButtons.Children.Add(b);
        }

        var headerCard = Card(new StackPanel
        {
            Children =
            {
                new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                    Children =
                    {
                        _detailColour,
                        Place(new StackPanel { Children = { _detailName, _detailSub } }, 1),
                        Place(_detailRole, 2)
                    }
                },
                _detailButtons
            }
        });
        headerCard.Margin = new Thickness(0, 0, 0, 12);

        _membersNote.IsVisible = false;
        var membersTitle = SectionTitle("Members", out _membersCount);
        var membersCard = Card(new StackPanel { Children = { membersTitle, _membersList, _membersNote } });
        membersCard.Margin = new Thickness(0, 0, 0, 12);

        var invHead = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(_newLinkButton, Dock.Right);
        invHead.Children.Add(_newLinkButton);
        invHead.Children.Add(Text("Invitations", "h3"));
        _invitesNote.IsVisible = false;
        _invitesCard = Card(new StackPanel { Children = { invHead, _invitesList, _invitesNote } });
        _invitesCard.Margin = new Thickness(0, 0, 0, 12);
        _invitesCard.IsVisible = false;

        _sharedNote.IsVisible = false;
        var sharedTitle = SectionTitle("Shared with this team", out _sharedCount);
        var sharedCard = Card(new StackPanel { Children = { sharedTitle, _sharedList, _sharedNote } });
        sharedCard.Margin = new Thickness(0, 0, 0, 12);

        _detailStack.Children.Add(headerCard);
        _detailStack.Children.Add(membersCard);
        _detailStack.Children.Add(_invitesCard);
        _detailStack.Children.Add(sharedCard);

        var pick = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 8,
            MaxWidth = 340,
            Children =
            {
                Glyph("", 30),
                new TextBlock { Text = "Pick a Team", Classes = { "h2" }, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Choose a team to see who is on it, who has been invited, and everything it can reach.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center }
            }
        };
        _noSelection = pick;

        var listWell = new Border { Child = new ScrollViewer { VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = _teamList }, Margin = new Thickness(0, 0, 12, 0), Padding = new Thickness(4) };
        listWell.Classes.Add("well");
        var detailPane = new Grid
        {
            Children =
            {
                new ScrollViewer { VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = new Border { Padding = new Thickness(0, 0, 10, 0), Child = _detailStack } },
                _noSelection
            }
        };
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("340,*") };
        Grid.SetColumn(detailPane, 1);
        content.Children.Add(listWell);
        content.Children.Add(detailPane);

        _frame = new PanelFrame(content);
        _frame.RetryRequested += () => _ = LoadAsync();

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") };
        Grid.SetRow(_staleBanner, 1);
        Grid.SetRow(toolbar, 2);
        Grid.SetRow(_frame, 3);
        root.Children.Add(_myInvitesCard);
        root.Children.Add(_staleBanner);
        root.Children.Add(toolbar);
        root.Children.Add(_frame);
        Content = root;

        AttachedToVisualTree += (_, _) =>
        {
            _newTeam.IsVisible = !HostProvidesPrimaryAction;
            App.State.ConnectivityChanged -= OnConnectivityChanged;
            App.State.ConnectivityChanged += OnConnectivityChanged;
            if (!_started) _ = LoadAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            App.State.ConnectivityChanged -= OnConnectivityChanged;
            _detailCts?.Cancel();
        };
    }

    private static T Place<T>(T control, int column) where T : Control
    {
        Grid.SetColumn(control, column);
        return control;
    }

    private Guid Me => App.State.Settings.UserId ?? Guid.Empty;

    public Task RefreshAsync() => LoadAsync();

    /// <summary>Raised whenever a host's own New Team button should be switched on or off.</summary>
    public event Action<bool, string?>? PrimaryActionAvailabilityChanged;

    public void BeginCreateTeam() => _ = CreateTeamAsync();

    private void OnConnectivityChanged()
    {
        if (!App.State.IsOffline && _offline)
        {
            _ = LoadAsync();
            return;
        }
        if (App.State.IsOffline && !_offline)
        {
            _offline = true;
            _offlineReason = App.State.OfflineReason ?? "the server is not answering";
        }
        ApplyGates();
    }

    // ── loading the list ──

    private async Task LoadAsync(Guid? selectId = null)
    {
        var keep = selectId ?? _selected?.Id;
        _started = true;
        if (!App.State.Settings.IsLoggedIn)
        {
            _frame.Empty("Sign in to use teams", "Teams live on the server, so it has to know who you are. Sign in from the Account page and your teams show up here.", "");
            _newTeam.IsEnabled = false;
            _join.IsEnabled = false;
            return;
        }
        _frame.Loading("Asking the server which teams you are on.");
        _refresh.IsEnabled = false;
        try
        {
            var teams = await App.State.Api.ListTeamsAsync();
            _all = teams;
            TeamListCache.SaveTeams(teams);
            _offline = false;
            _staleBanner.IsVisible = false;
            ApplyFilter();
            PaintState();
        }
        catch (Exception ex) when (IsTransport(ex))
        {
            _offline = true;
            _offlineReason = ReasonFor(ex);
            _all = TeamListCache.LoadTeams() ?? [];
            ApplyFilter();
            var age = TeamListCache.AgeInWords();
            _staleText.Text = age is null
                ? $"Offline - {_offlineReason}. Teams live on the server, so nothing here can be changed until it answers again."
                : $"Offline - showing your teams as of {age}. Membership, invitations and sharing can't be changed until the server answers again.";
            _staleBanner.IsVisible = true;
            PaintState();
            AppLog.Log("teams", $"Team list unavailable ({_offlineReason}); showing the last known {_all.Count}.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("teams", ex);
            _frame.Error("Could not load your teams", TeamsApi.Explain(ex, "the server would not answer for them."));
        }
        finally { _refresh.IsEnabled = true; }

        ApplyGates();
        await AfterListAsync(keep);
    }

    private async Task AfterListAsync(Guid? keep)
    {
        var visible = VisibleTeams().ToList();
        if (visible.Count > 0)
        {
            var pick = keep is { } id ? visible.FirstOrDefault(t => t.Id == id) : null;
            await SelectAsync((pick ?? visible[0]).Id);
        }
        else ApplyDetail(null, null);
        await LoadMyInvitesAsync();
    }

    private void PaintState()
    {
        var visible = VisibleTeams().ToList();
        _count.Text = $"{Plural(visible.Count, "team")}{(_all.Count > visible.Count ? $" · {_all.Count - visible.Count:N0} hidden" : "")}";
        if (_all.Count == 0)
        {
            if (_offline)
                _frame.Offline("Showing your last known teams",
                    $"The server is not answering ({_offlineReason}). Nothing has been cached from this server yet, so there is nothing to show.");
            else
                _frame.Empty("You are not on any team yet",
                    "A team is a group you can share instances, mods, worlds and packs with in one go. Make one, or join with a code somebody sent you.");
            return;
        }
        if (visible.Count == 0)
        {
            _frame.Empty("Nothing matched", "Every team is still there - the filter is hiding them. Clear it to see them all.", "");
            return;
        }
        var age = TeamListCache.AgeInWords();
        _frame.Ready(_offline
            ? (age is null ? "Nothing has been cached from this server yet." : $"Last answer from the server: {age}.")
            : null);
    }

    private IEnumerable<TeamSummary> VisibleTeams()
    {
        var q = (_search.Text ?? "").Trim();
        IEnumerable<TeamSummary> teams = _all;
        if (q.Length > 0)
            teams = teams.Where(t => t.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                                     || t.OwnerUsername.Contains(q, StringComparison.OrdinalIgnoreCase));
        return _sort switch
        {
            1 => teams.OrderByDescending(t => t.MemberCount).ThenBy(t => t.Name),
            2 => teams.OrderByDescending(TeamRow.SharedTotal).ThenBy(t => t.Name),
            3 => teams.OrderByDescending(t => t.OwnerId == Me).ThenBy(t => t.Name),
            _ => teams.OrderBy(t => t.Name)
        };
    }

    private void ApplyFilter()
    {
        _teamList.Children.Clear();
        foreach (var t in VisibleTeams())
        {
            var row = new TeamRow(t, Me);
            _teamList.Children.Add(BuildTeamRow(row));
        }
        if (_started && _frame is not null && (_all.Count > 0 || _offline)) PaintState();
    }

    private void SetSort(int sort)
    {
        _sort = sort;
        ApplyFilter();
    }

    private Control BuildTeamRow(TeamRow row)
    {
        var selected = _selected?.Id == row.Id;
        var dot = new Border { Width = 6, CornerRadius = new CornerRadius(2), Background = row.ColourBrush, Margin = new Thickness(0, 0, 10, 0) };
        var texts = new StackPanel { Children = { Text(row.Name, null, trim: true), Text(row.SubLabel, "caption", trim: true) } };
        var pill = Pill(row.RoleLabel);
        pill.Margin = new Thickness(8, 0, 0, 0);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(pill, 2);
        grid.Children.Add(dot);
        grid.Children.Add(texts);
        grid.Children.Add(pill);
        var border = new Border { Padding = new Thickness(8, 7), CornerRadius = new CornerRadius(3), Child = grid, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        if (selected) border.Bind(Border.BackgroundProperty, border.GetResourceObservable("AccentSoftBrush"));
        ToolTip.SetTip(border, row.RowTooltip);
        border.PointerPressed += async (_, e) =>
        {
            if (!e.GetCurrentPoint(border).Properties.IsLeftButtonPressed) return;
            await SelectAsync(row.Id);
        };

        // the right-click menu, by role
        var menu = new ContextMenu();
        if (row.CanRename) menu.Items.Add(MenuRow("Rename...", () => _ = RenameAsync(row.Id, row.Name), "", !_offline));
        if (row.Role == TeamRole.Owner) menu.Items.Add(MenuRow("Transfer ownership...", () => _ = OpenThenAsync(row.Id, TransferAsync), "", !_offline));
        if (row.Role is TeamRole.Owner or TeamRole.Admin) menu.Items.Add(MenuRow("Invite people...", () => _ = OpenThenAsync(row.Id, InviteAsync), "", !_offline));
        menu.Items.Add(MenuRow("Copy team ID", () => _ = CopyAsync(row.Id.ToString(), "Team ID copied."), ""));
        if (row.Role != TeamRole.Owner) menu.Items.Add(MenuRow("Leave team", () => _ = OpenThenAsync(row.Id, () => LeaveAsync(row.Id, row.Name)), "", !_offline));
        if (row.Role == TeamRole.Owner) menu.Items.Add(MenuRow("Delete team...", () => _ = OpenThenAsync(row.Id, DeleteAsync), "", !_offline));
        border.ContextMenu = menu;
        return border;
    }

    // ── one team ──

    private async Task SelectAsync(Guid teamId)
    {
        _detailCts?.Cancel();
        var cts = new CancellationTokenSource();
        _detailCts = cts;

        _noSelection.IsVisible = false;
        _detailStack.IsVisible = true;
        _membersList.Children.Clear();
        _invitesList.Children.Clear();
        _sharedList.Children.Clear();
        SetNote(_membersNote, "Loading the member list...");
        SetNote(_sharedNote, "Loading what this team can reach...");
        SetNote(_invitesNote, null);
        _membersCount.Text = "";
        _sharedCount.Text = "";
        RefreshTeamRowHighlights(teamId);

        TeamDetail? detail;
        var fromCache = false;
        try
        {
            detail = await App.State.Api.GetTeamAsync(teamId, cts.Token);
            TeamListCache.SaveDetail(detail);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            detail = TeamListCache.LoadDetail(teamId);
            fromCache = detail is not null;
            if (IsTransport(ex))
            {
                _offline = true;
                _offlineReason = ReasonFor(ex);
            }
            else if (!fromCache)
            {
                ApplyDetail(null, TeamsApi.Explain(ex, "that team could not be opened."));
                return;
            }
        }
        if (cts.IsCancellationRequested) return;
        if (detail is null)
        {
            ApplyDetail(null, _offline
                ? $"Offline - {_offlineReason}. This team's members were never read on this PC, so there is nothing cached to show."
                : "That team could not be opened.");
            return;
        }
        ApplyDetail(detail, fromCache ? "Showing the last copy of this team from this PC." : null);
        if (fromCache || _offline) return;
        await LoadInvitesAsync(detail, cts.Token);
        await LoadSharedAsync(detail, cts.Token);
    }

    private void RefreshTeamRowHighlights(Guid selectedId)
    {
        _selected = _selected?.Id == selectedId ? _selected : null;
        var visible = VisibleTeams().ToList();
        for (var i = 0; i < _teamList.Children.Count && i < visible.Count; i++)
        {
            if (_teamList.Children[i] is not Border b) continue;
            if (visible[i].Id == selectedId) b.Bind(Border.BackgroundProperty, b.GetResourceObservable("AccentSoftBrush"));
            else b.Background = Brushes.Transparent;
        }
    }

    private void ApplyDetail(TeamDetail? detail, string? note)
    {
        _selected = detail;
        _memberRows.Clear();
        _membersList.Children.Clear();
        if (detail is null)
        {
            _detailStack.IsVisible = false;
            _noSelection.IsVisible = true;
            if (note is { Length: > 0 }) Fail(note);
            return;
        }
        _noSelection.IsVisible = false;
        _detailStack.IsVisible = true;

        var isOwner = detail.OwnerId == Me;
        _myRole = isOwner ? TeamRole.Owner : detail.MyRole == TeamRole.Owner ? TeamRole.Admin : detail.MyRole;

        var entries = detail.MemberDetails is { Count: > 0 }
            ? detail.MemberDetails
            : detail.Members
                .Select(m => new TeamMemberEntry(m.Id, m.Username, m.EmailConfirmed, detail.CreatedAt,
                    m.Id == detail.OwnerId, m.Id == detail.OwnerId ? TeamRole.Owner : TeamRole.Member))
                .ToList();
        foreach (var entry in entries)
        {
            var row = new TeamMemberRow(entry, _myRole, entry.UserId == Me, _offline, _offlineReason);
            _memberRows.Add(row);
        }
        BuildMemberRows();

        _detailColour.Background = TeamColour(detail.Id);
        _detailName.Text = detail.Name;
        ((TextBlock)_detailRole.Child!).Text = RoleWord(_myRole);
        _detailSub.Text = DescribeTeam(detail, isOwner);
        _membersCount.Text = Plural(entries.Count, "member");
        SetNote(_membersNote, entries.Count == 0 ? "Nobody is on this team yet - invite somebody with the button above." : null);
        _invitesCard.IsVisible = _myRole is TeamRole.Owner or TeamRole.Admin;
        ApplyGates();
        if (note is { Length: > 0 }) Okay(note);
    }

    private void BuildMemberRows()
    {
        _membersList.Children.Clear();
        foreach (var m in _memberRows) _membersList.Children.Add(BuildMember(m));
    }

    private Control BuildMember(TeamMemberRow m)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 3) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

        var menuButton = IconBtn("", "What you can do with this member", () => { });
        menuButton.Click += (_, _) =>
        {
            var items = new List<Control>();
            if (_myRole == TeamRole.Owner && !m.IsMe && !m.IsOwner && m.Role == TeamRole.Member)
                items.Add(MenuRow("Make an admin", () => _ = SetRoleAsync(m, TeamRole.Admin), enabled: !_offline));
            if (_myRole == TeamRole.Owner && !m.IsMe && !m.IsOwner && m.Role == TeamRole.Admin)
                items.Add(MenuRow("Make an ordinary member", () => _ = SetRoleAsync(m, TeamRole.Member), enabled: !_offline));
            if (_myRole == TeamRole.Owner && !m.IsMe && !m.IsOwner)
                items.Add(MenuRow("Hand the team over...", () => _ = TransferToAsync(m), "", !_offline));
            items.Add(MenuRow("Copy user ID", () => _ = CopyAsync(m.UserId.ToString(), "User ID copied."), ""));
            OpenMenu(menuButton, items);
        };
        right.Children.Add(Pill(m.RoleLabel));
        var joined = Text(m.JoinedLabel, "caption");
        joined.Margin = new Thickness(6, 0, 0, 0);
        right.Children.Add(joined);
        if (m.CanRemove)
        {
            var remove = Btn("Remove", "danger", () => _ = RemoveMemberAsync(m), m.RemoveTip);
            remove.IsEnabled = !_offline;
            right.Children.Add(remove);
        }
        if (m.IsMe && !m.IsOwner)
        {
            var leave = Btn("Leave Team", null, () => _ = LeaveAsync(), m.LeaveTip);
            leave.IsEnabled = !_offline;
            right.Children.Add(leave);
        }
        right.Children.Add(menuButton);
        DockPanel.SetDock(right, Dock.Right);

        var g = Glyph("");
        g.Margin = new Thickness(0, 0, 10, 0);
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { g, Text(m.Username, null, trim: true) } };
        if (m.IsMe) { var you = Text("you", "caption"); you.Margin = new Thickness(8, 0, 0, 0); left.Children.Add(you); }
        if (!m.EmailConfirmed) { var un = Text("unverified email", "caption"); un.Margin = new Thickness(8, 0, 0, 0); left.Children.Add(un); }
        dock.Children.Add(right);
        dock.Children.Add(left);
        ToolTip.SetTip(dock, m.RowTooltip);
        return dock;
    }

    private void ApplyGates()
    {
        var owner = _myRole == TeamRole.Owner;
        var manager = _myRole is TeamRole.Owner or TeamRole.Admin;
        var have = _selected is not null;
        _renameButton.IsVisible = have && owner;
        _deleteButton.IsVisible = have && owner;
        _transferButton.IsVisible = have && owner;
        _inviteButton.IsVisible = have && manager;
        _leaveButton.IsVisible = have && !owner;
        _copyIdButton.IsVisible = have;

        var reason = OfflineTipFor(_offlineReason);
        Gate(_newTeam, !_offline, reason, "Create a team. The name only has to be unique among your own teams.");
        Gate(_join, !_offline, reason, "Join a team somebody sent you an invite code for");
        Gate(_inviteButton, !_offline, reason, "Invite somebody by username, or mint a code anybody can use");
        Gate(_transferButton, !_offline, reason, "Hand the team to another member. You stay on it as an admin.");
        Gate(_renameButton, !_offline, reason, "Rename the team (F2). Only has to be unique among your own.");
        Gate(_leaveButton, !_offline, reason, "Take yourself off this team. You lose whatever it shares with you.");
        Gate(_deleteButton, !_offline, reason, "Delete the team. Everything shared with it loses that access.");
        Gate(_newLinkButton, !_offline, reason, "Mint a code anybody can use to join, until you revoke it");
        if (_selected is not null) BuildMemberRows();
        PrimaryActionAvailabilityChanged?.Invoke(!_offline, _offline ? reason : null);
    }

    private static void Gate(Control c, bool enabled, string reason, string own)
    {
        c.IsEnabled = enabled;
        ToolTip.SetTip(c, enabled ? own : reason);
    }

    internal static string OfflineTipFor(string reason) => $"Offline - {reason}. This needs the server.";

    private static string DescribeTeam(TeamDetail d, bool isOwner)
    {
        var shared = SharedParts(d.SharedPackCount, d.SharedModCount, d.SharedWorldCount, d.SharedResourcePackCount, d.SharedBundleCount);
        var whose = isOwner ? "Yours" : $"Owned by {d.OwnerUsername}";
        var created = $"created {TimeFormat.Date(d.CreatedAt)}";
        return shared.Count == 0
            ? $"{whose} · {created} · nothing is shared with it yet"
            : $"{whose} · {created} · shares {string.Join(", ", shared)}";
    }

    // ── invitations this team has sent ──

    private async Task LoadInvitesAsync(TeamDetail detail, CancellationToken ct)
    {
        if (_myRole is not (TeamRole.Owner or TeamRole.Admin)) return;
        SetNote(_invitesNote, "Loading invitations...");
        try
        {
            var invites = await _teams.ListInvitationsAsync(detail.Id, ct);
            if (ct.IsCancellationRequested) return;
            _invitesList.Children.Clear();
            foreach (var entry in invites.OrderBy(i => InviteState(i) != "Pending").ThenByDescending(i => i.CreatedAt))
                _invitesList.Children.Add(BuildInvite(new TeamInviteRow(entry, !_offline, _offlineReason)));
            SetNote(_invitesNote, _invitesList.Children.Count == 0
                ? "Nobody has been invited yet. Invite People sends one by username, or mint a code anybody can use."
                : null);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            AppLog.LogError("teams", ex);
            SetNote(_invitesNote, "The invitation list could not be read. " + TeamsApi.Explain(ex, "The server refused it."));
        }
    }

    private Control BuildInvite(TeamInviteRow row)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 3) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (row.CopyVisible)
            right.Children.Add(Btn("Copy Code", null, () => _ = CopyAsync(row.Token, "Invite code copied. Send it however you like - the person pastes it into Join with a Code."), "Copy the code so you can send it however you like"));
        if (row.ResendVisible)
        {
            var resend = Btn("Send Again", null, () => _ = ResendAsync(row), row.ResendTip);
            resend.IsEnabled = !_offline;
            right.Children.Add(resend);
        }
        if (row.RevokeVisible)
        {
            var revoke = Btn("Revoke", "danger", () => _ = RevokeInviteAsync(row), row.RevokeTip);
            revoke.IsEnabled = !_offline;
            right.Children.Add(revoke);
        }
        DockPanel.SetDock(right, Dock.Right);
        var pill = Pill(row.StateLabel);
        pill.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(pill, Dock.Left);
        dock.Children.Add(right);
        dock.Children.Add(pill);
        dock.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(row.Who, null, trim: true), Text(row.Detail, "caption", trim: true) } });
        ToolTip.SetTip(dock, row.RowTooltip);
        return dock;
    }

    // ── what the team can reach ──

    private async Task LoadSharedAsync(TeamDetail detail, CancellationToken ct)
    {
        SetNote(_sharedNote, "Loading what this team can reach...");
        try
        {
            var shared = await _teams.GetSharedAsync(detail.Id, ct);
            if (ct.IsCancellationRequested) return;
            _sharedList.Children.Clear();
            foreach (var item in shared.Items) _sharedList.Children.Add(BuildShared(new TeamSharedRow(item, !_offline, _offlineReason)));
            _sharedCount.Text = _sharedList.Children.Count == 0 ? "" : Plural(_sharedList.Children.Count, "item");
            SetNote(_sharedNote, _sharedList.Children.Count == 0
                ? "Nothing has been shared with this team yet. Share an instance, mod, world or pack with it from that thing's own sharing page."
                : null);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            AppLog.LogError("teams", ex);
            _sharedCount.Text = "";
            SetNote(_sharedNote, "This team's shared list could not be read. " + TeamsApi.Explain(ex, "The server refused it."));
        }
    }

    private Control BuildShared(TeamSharedRow row)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 3) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(Pill(row.PermissionLabel));
        if (row.CanUnshare)
        {
            var un = Btn("Unshare", "danger", () => _ = UnshareAsync(row), row.UnshareTip);
            un.IsEnabled = !_offline;
            right.Children.Add(un);
        }
        DockPanel.SetDock(right, Dock.Right);
        var kind = Pill(row.KindLabel);
        kind.MinWidth = 96;
        kind.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(kind, Dock.Left);
        dock.Children.Add(right);
        dock.Children.Add(kind);
        dock.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(row.Name, null, trim: true), Text(row.Detail, "caption", trim: true) } });
        ToolTip.SetTip(dock, row.RowTooltip);
        return dock;
    }

    // ── invitations waiting for me ──

    private async Task LoadMyInvitesAsync()
    {
        if (_offline)
        {
            _myInvitesCard.IsVisible = false;
            return;
        }
        try
        {
            var mine = await _teams.ListMyInvitationsAsync();
            _myInvitesList.Children.Clear();
            foreach (var entry in mine.OrderByDescending(i => i.CreatedAt))
            {
                var row = new MyInviteRow(entry);
                var dock = new DockPanel { Margin = new Thickness(0, 4) };
                var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                right.Children.Add(Btn("Join", "primary", () => _ = AcceptMyInviteAsync(row), row.JoinTip));
                right.Children.Add(Btn("Decline", null, () => _ = DeclineMyInviteAsync(row), row.DeclineTip));
                DockPanel.SetDock(right, Dock.Right);
                dock.Children.Add(right);
                dock.Children.Add(new StackPanel { Children = { Text(row.Title, null, trim: true), Text(row.Detail, "caption", trim: true) } });
                _myInvitesList.Children.Add(dock);
            }
            _myInvitesHeadline.Text = _myInvitesList.Children.Count == 1
                ? "One team is waiting for your answer"
                : $"{_myInvitesList.Children.Count} teams are waiting for your answer";
            _myInvitesCard.IsVisible = _myInvitesList.Children.Count > 0;
        }
        catch (Exception ex)
        {
            AppLog.LogError("teams", ex);
            _myInvitesCard.IsVisible = false;
        }
    }

    private async Task AcceptMyInviteAsync(MyInviteRow row)
    {
        try
        {
            var joined = await _teams.AcceptAsync(row.Token);
            await LoadAsync(joined.TeamId);
            Okay($"You joined {row.TeamName}.");
        }
        catch (Exception ex) { await ReportAsync("Could not join that team", ex); }
    }

    private async Task DeclineMyInviteAsync(MyInviteRow row)
    {
        if (!await MainWindow.Current.ConfirmAsync("Decline Invitation",
                $"Turn down the invitation to '{row.TeamName}'?\n\n{row.InvitedBy} can send you another one if it was a mistake.",
                "Decline", "Keep It"))
            return;
        try
        {
            await _teams.DeclineAsync(row.Token);
            await LoadMyInvitesAsync();
            Okay($"Declined the invitation to {row.TeamName}.");
        }
        catch (Exception ex) { await ReportAsync("Could not decline that invitation", ex); }
    }

    // ── create / join ──

    private async Task CreateTeamAsync()
    {
        var name = await InstanceTabsUi.PromptAsync("New Team", "Team name", "", "Create");
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            var created = await App.State.Api.CreateTeamAsync(new CreateTeamRequest(name.Trim()));
            await LoadAsync(created.Id);
            Okay($"Created {created.Name}. Invite somebody with the button on the right.");
        }
        catch (Exception ex) { await ReportAsync("Could not create the team", ex); }
    }

    private async Task JoinWithCodeAsync()
    {
        var code = await InstanceTabsUi.PromptAsync("Join a Team", "Invite code", "", "Join");
        if (string.IsNullOrWhiteSpace(code)) return;
        var token = SharingHubService.ParseInviteToken(code) ?? code.Trim();
        try
        {
            var joined = await _teams.AcceptAsync(token);
            await LoadAsync(joined.TeamId);
            Okay($"You joined {joined.TeamName}.");
        }
        catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound)
        {
            await MainWindow.Current.AlertAsync("That isn't a team code",
                "If it's a link to an instance, a shader pack or anything else somebody shared, use Redeem a Link at the top of the Sharing page.");
        }
        catch (Exception ex) { await ReportAsync("Could not use that code", ex); }
    }

    // ── invite ──

    private async Task InviteAsync()
    {
        if (_selected is null) return;
        var already = _memberRows.Select(m => m.Username).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pick = await TeamMemberPickerCard.InviteAsync(_teams, _selected.Name, already, canPickAdmin: _myRole == TeamRole.Owner);
        if (pick is null) return;
        try
        {
            await _teams.InviteAsync(_selected.Id, new CreateTeamInvitationRequest(pick.Username, pick.Role, null, InviteDays));
            Okay($"Invited {pick.Username}. They decide whether to join - nobody is added without saying yes.");
            await ReloadDetailAsync();
        }
        catch (Exception ex) { await ReportAsync("Could not send that invitation", ex); }
    }

    private async Task MintLinkAsync()
    {
        if (_selected is null) return;
        try
        {
            var invite = await _teams.InviteAsync(_selected.Id, new CreateTeamInvitationRequest(null, TeamRole.Member, null, InviteDays));
            var copied = invite.Token is { Length: > 0 } && await SharingUi.CopyAsync(this, invite.Token);
            Okay(copied
                ? $"Invite code copied. Anyone with it can join {_selected.Name} for the next {InviteDays} days - revoke it below to stop that."
                : $"Invite code minted for {_selected.Name}. Use Copy Code on the row below.");
            await ReloadDetailAsync();
        }
        catch (Exception ex) { await ReportAsync("Could not mint an invite code", ex); }
    }

    private async Task ResendAsync(TeamInviteRow row)
    {
        if (_selected is null || row.Username is not { Length: > 0 } username) return;
        try
        {
            await _teams.InviteAsync(_selected.Id, new CreateTeamInvitationRequest(username, row.Role, null, InviteDays));
            Okay($"Sent {username} another invitation.");
            await ReloadDetailAsync();
        }
        catch (Exception ex) { await ReportAsync("Could not send that invitation again", ex); }
    }

    private async Task RevokeInviteAsync(TeamInviteRow row)
    {
        if (_selected is null) return;
        var what = row.IsLink ? "this invite code" : $"{row.Username}'s invitation";
        if (!await MainWindow.Current.ConfirmAsync("Revoke Invitation",
                $"Withdraw {what}?\n\n"
                + (row.IsLink
                    ? "Anyone who still has the code will no longer be able to join."
                    : "They will no longer be able to accept it. You can invite them again at any time."),
                "Revoke", "Cancel", danger: true))
            return;
        try
        {
            await _teams.RevokeInvitationAsync(_selected.Id, row.Id);
            Okay("Invitation revoked.");
            await ReloadDetailAsync();
        }
        catch (Exception ex) { await ReportAsync("Could not revoke that invitation", ex); }
    }

    // ── members ──

    private async Task SetRoleAsync(TeamMemberRow row, TeamRole role)
    {
        if (_selected is null) return;
        try
        {
            await _teams.SetRoleAsync(_selected.Id, row.UserId, role);
            Okay(role == TeamRole.Admin
                ? $"{row.Username} can now invite people and remove ordinary members."
                : $"{row.Username} is an ordinary member again.");
            await ReloadDetailAsync();
        }
        catch (Exception ex) { await ReportAsync("Could not change that role", ex); }
    }

    private async Task RemoveMemberAsync(TeamMemberRow row)
    {
        if (_selected is null || !row.CanRemove) return;
        var shared = SharedParts(_selected.SharedPackCount, _selected.SharedModCount, _selected.SharedWorldCount,
            _selected.SharedResourcePackCount, _selected.SharedBundleCount);
        var consequence = shared.Count == 0
            ? "This team shares nothing yet, so they lose nothing today."
            : $"They immediately lose access to {string.Join(", ", shared)}.";
        if (!await MainWindow.Current.ConfirmAsync("Remove Member",
                $"Take {row.Username} off '{_selected.Name}'?\n\n{consequence}", "Remove", "Cancel", danger: true))
            return;
        try
        {
            await App.State.Api.RemoveTeamMemberAsync(_selected.Id, row.UserId);
            await ReloadDetailAsync();
            Okay($"Removed {row.Username}.");
        }
        catch (Exception ex) { await ReportAsync("Could not remove that member", ex); }
    }

    // ── leave / rename / transfer / delete ──

    private Task LeaveAsync() => _selected is null ? Task.CompletedTask : LeaveAsync(_selected.Id, _selected.Name);

    private async Task LeaveAsync(Guid teamId, string name)
    {
        var shared = _selected is { } open && open.Id == teamId
            ? SharedParts(open.SharedPackCount, open.SharedModCount, open.SharedWorldCount, open.SharedResourcePackCount, open.SharedBundleCount)
            : [];
        var consequence = shared.Count == 0
            ? "You lose nothing today - this team shares nothing yet."
            : $"You immediately lose access to {string.Join(", ", shared)}.";
        if (!await MainWindow.Current.ConfirmAsync("Leave Team",
                $"Leave '{name}'?\n\n{consequence} Somebody on the team has to invite you back.", "Leave", "Cancel", danger: true))
            return;
        try
        {
            await App.State.Api.LeaveTeamAsync(teamId);
            _selected = null;
            await LoadAsync(Guid.Empty);
            Okay($"You left {name}.");
        }
        catch (Exception ex) { await ReportAsync("Could not leave the team", ex); }
    }

    private async Task RenameAsync(Guid teamId, string current)
    {
        var name = await InstanceTabsUi.PromptAsync("Rename Team", "New name", current, "Rename");
        if (string.IsNullOrWhiteSpace(name) || name.Trim() == current) return;
        try
        {
            await App.State.Api.RenameTeamAsync(teamId, new RenameTeamRequest(name.Trim()));
            await LoadAsync(teamId);
            Okay($"Renamed to {name.Trim()}.");
        }
        catch (Exception ex) { await ReportAsync("Could not rename the team", ex); }
    }

    private async Task OpenThenAsync(Guid teamId, Func<Task> action)
    {
        if (_selected?.Id != teamId) await SelectAsync(teamId);
        if (_selected?.Id != teamId) return; // the fetch failed; don't act on the wrong team
        await action();
    }

    private async Task TransferAsync()
    {
        if (_selected is null || _myRole != TeamRole.Owner) return;
        var candidates = _memberRows.Where(m => !m.IsMe && !m.IsOwner).ToList();
        if (candidates.Count == 0)
        {
            await MainWindow.Current.AlertAsync("Nobody to Hand It To",
                "Invite somebody and wait for them to join before handing the team over.");
            return;
        }
        var pick = await TeamMemberPickerCard.PickAsync(candidates, "Transfer Ownership",
            $"Choose who takes over '{_selected.Name}'. You stay on the team as an admin.", "Hand It Over");
        if (pick is null) return;
        var target = candidates.FirstOrDefault(m => m.UserId == pick.UserId);
        if (target is null) return;
        await TransferToAsync(target);
    }

    private async Task TransferToAsync(TeamMemberRow target)
    {
        if (_selected is null || target.IsMe || _myRole != TeamRole.Owner) return;
        if (!await MainWindow.Current.ConfirmAsync("Transfer Ownership",
                $"{target.Username} will be able to rename '{_selected.Name}', change everyone's role, and delete it. You will not.\n\nYou stay on the team as an admin.",
                "Hand It Over", "Cancel", danger: true))
            return;
        try
        {
            await App.State.Api.TransferTeamOwnershipAsync(_selected.Id, new TransferTeamOwnershipRequest(target.UserId));
            await LoadAsync(_selected.Id);
            Okay($"{target.Username} now owns this team. You are an admin on it.");
        }
        catch (Exception ex) { await ReportAsync("Could not transfer ownership", ex); }
    }

    private async Task DeleteAsync()
    {
        if (_selected is null || _myRole != TeamRole.Owner) return;
        var shared = SharedParts(_selected.SharedPackCount, _selected.SharedModCount, _selected.SharedWorldCount,
            _selected.SharedResourcePackCount, _selected.SharedBundleCount);
        var others = Math.Max(0, _memberRows.Count - 1);
        var consequence = shared.Count == 0
            ? $"{Plural(others, "member")} will be removed from the team. Nothing is shared with it."
            : $"{Plural(others, "member")} lose access to {string.Join(", ", shared)}.";
        if (!await MainWindow.Current.ConfirmAsync("Delete Team",
                $"Delete '{_selected.Name}'?\n\n{consequence}\n\nThis cannot be undone.", "Delete", "Cancel", danger: true))
            return;
        var name = _selected.Name;
        try
        {
            await App.State.Api.DeleteTeamAsync(_selected.Id);
            _selected = null;
            await LoadAsync(Guid.Empty);
            Okay($"Deleted {name}.");
        }
        catch (Exception ex) { await ReportAsync("Could not delete the team", ex); }
    }

    // ── shared content ──

    private async Task UnshareAsync(TeamSharedRow row)
    {
        if (_selected is null) return;
        if (!await MainWindow.Current.ConfirmAsync("Stop Sharing",
                $"Take '{row.Name}' away from {_selected.Name}?\n\nEveryone on the team loses the access this grant gave them. Anything you shared with them personally is untouched.",
                "Unshare", "Cancel", danger: true))
            return;
        try
        {
            var api = App.State.Api;
            switch (row.Kind)
            {
                case TeamSharedKind.Pack: await api.RemovePackTeamAsync(row.Id, _selected.Id); break;
                case TeamSharedKind.Mod: await api.RemoveModTeamAsync(row.Id, _selected.Id); break;
                case TeamSharedKind.World: await api.RemoveSharedWorldTeamAsync(row.Id, _selected.Id); break;
                case TeamSharedKind.ResourcePack: await api.RemoveResourcePackTeamAsync(row.Id, _selected.Id); break;
                default: await _teams.RemoveBundleTeamAsync(row.Id, _selected.Id); break;
            }
            Okay($"{_selected.Name} no longer has {row.Name}.");
            await ReloadDetailAsync();
        }
        catch (Exception ex) { await ReportAsync("Could not stop sharing that", ex); }
    }

    // ── status and errors ──

    private async Task CopyAsync(string? text, string done)
    {
        if (string.IsNullOrEmpty(text)) return;
        Okay(await SharingUi.CopyAsync(this, text) ? done : "The clipboard is in use by another program.");
    }

    private void Okay(string message) => _frame.Note(message);

    private void Fail(string message)
    {
        _frame.Note(message);
        AppLog.Log("teams", message);
    }

    private async Task ReportAsync(string title, Exception ex)
    {
        AppLog.LogError("teams", ex);
        var sentence = TeamsApi.Explain(ex, "The server would not do that.");
        _frame.Note(title + " - " + sentence);
        await MainWindow.Current.AlertAsync(title, sentence);
    }

    private static void SetNote(TextBlock label, string? text)
    {
        label.Text = text ?? "";
        label.IsVisible = !string.IsNullOrEmpty(text);
    }

    private async Task ReloadDetailAsync()
    {
        if (_selected is null) return;
        var id = _selected.Id;
        await LoadAsync(id);
    }

    private static bool IsTransport(Exception ex) =>
        ex is OfflineException || Connectivity.IsTransportFailure(ex, CancellationToken.None);

    private static string ReasonFor(Exception ex) =>
        ex is OfflineException { Reason: { Length: > 0 } reason }
            ? reason
            : Connectivity.DescribeTransportFailure(ex, CancellationToken.None) ?? "the server is not answering";

    // ── shared wording ──

    internal static List<string> SharedParts(int packs, int mods, int worlds, int resourcePacks, int bundles)
    {
        var parts = new List<string>();
        if (packs > 0) parts.Add(Plural(packs, "instance"));
        if (mods > 0) parts.Add(Plural(mods, "mod"));
        if (worlds > 0) parts.Add(Plural(worlds, "world"));
        if (resourcePacks > 0) parts.Add(Plural(resourcePacks, "resource pack"));
        if (bundles > 0) parts.Add(Plural(bundles, "bundle"));
        return parts;
    }

    internal static string RoleWord(TeamRole role) => role switch
    {
        TeamRole.Owner => "Owner",
        TeamRole.Admin => "Admin",
        _ => "Member"
    };

    internal static string InviteState(TeamInvitationEntry entry) =>
        entry.AcceptedAt is not null ? "Accepted"
        : entry.RevokedAt is not null ? "Revoked"
        : entry.ExpiresAt is { } expires && expires <= DateTimeOffset.UtcNow ? "Expired"
        : "Pending";

    internal static IBrush TeamColour(Guid id)
    {
        var bytes = id.ToByteArray();
        var index = (bytes[0] * 31 + bytes[15] * 7 + bytes[7]) % AccentPalette.Colors.Length;
        return Swatch(AccentPalette.Colors[index].Hex);
    }

    internal static string PermissionWords(PackPermissions permissions)
    {
        if (permissions.HasFlag(PackPermissions.ManageCollaborators)) return "Full access";
        if (permissions.HasFlag(PackPermissions.UploadShared)) return "Can upload";
        if (permissions.HasFlag(PackPermissions.Download)) return "Read only";
        if (permissions.HasFlag(PackPermissions.View)) return "Can see it";
        return "No access";
    }

    internal static string KindWord(TeamSharedKind kind, BundleKind? bundle) => kind switch
    {
        TeamSharedKind.Pack => "Instance",
        TeamSharedKind.Mod => "Mod",
        TeamSharedKind.World => "World",
        TeamSharedKind.ResourcePack => "Resource pack",
        _ => bundle switch
        {
            BundleKind.ShaderPack => "Shader pack",
            BundleKind.ConfigBundle => "Config bundle",
            BundleKind.KubeJsBundle => "KubeJS bundle",
            BundleKind.DataPack => "Data pack",
            _ => "Bundle"
        }
    };
}

// ══ row view-models ═════════════════════════════════════════════════════════

public sealed class TeamRow
{
    public TeamSummary Source { get; }

    public TeamRow(TeamSummary source, Guid me)
    {
        Source = source;
        IsMine = source.OwnerId == me;
        // Team.OwnerId is the source of truth: a cached row from before a transfer would otherwise keep
        // offering owner-only actions the server has already stopped accepting.
        Role = IsMine ? TeamRole.Owner : source.MyRole == TeamRole.Owner ? TeamRole.Admin : source.MyRole;
    }

    public Guid Id => Source.Id;
    public string Name => Source.Name;
    public bool IsMine { get; }
    public TeamRole Role { get; }
    public IBrush ColourBrush => SharingPeoplePanel.TeamColour(Source.Id);
    public string RoleLabel => SharingPeoplePanel.RoleWord(Role);
    public bool CanRename => Role == TeamRole.Owner;

    public string SubLabel
    {
        get
        {
            var whose = IsMine ? "Yours" : $"by {Source.OwnerUsername}";
            var members = SharingUi.Plural(Source.MemberCount, "member");
            var total = SharedTotal(Source);
            return total == 0 ? $"{whose} · {members}" : $"{whose} · {members} · {SharingUi.Plural(total, "shared item")}";
        }
    }

    public static int SharedTotal(TeamSummary t) =>
        t.SharedPackCount + t.SharedModCount + t.SharedWorldCount + t.SharedResourcePackCount + t.SharedBundleCount;

    public string RowTooltip
    {
        get
        {
            var parts = SharingPeoplePanel.SharedParts(Source.SharedPackCount, Source.SharedModCount,
                Source.SharedWorldCount, Source.SharedResourcePackCount, Source.SharedBundleCount);
            var shared = parts.Count == 0 ? "Nothing is shared with it yet." : "Shares " + string.Join(", ", parts) + ".";
            var whose = IsMine ? "You own it" : $"Owned by {Source.OwnerUsername}";
            return $"{Source.Name}\n{whose} · you are {RoleLabel.ToLowerInvariant()} · {SharingUi.Plural(Source.MemberCount, "member")}\n{shared}";
        }
    }
}

public sealed class TeamMemberRow
{
    private readonly bool _online;
    private readonly string _reason;

    public TeamMemberRow(TeamMemberEntry entry, TeamRole viewerRole, bool isMe, bool offline, string offlineReason)
    {
        UserId = entry.UserId;
        Username = entry.Username;
        IsOwner = entry.IsOwner || entry.Role == TeamRole.Owner;
        Role = IsOwner ? TeamRole.Owner : entry.Role;
        EmailConfirmed = entry.EmailConfirmed;
        JoinedAt = entry.JoinedAt;
        IsMe = isMe;
        ViewerRole = viewerRole;
        _online = !offline;
        _reason = offlineReason;
    }

    public Guid UserId { get; }
    public string Username { get; }
    public bool IsOwner { get; }
    public bool IsMe { get; }
    public TeamRole Role { get; }
    public TeamRole ViewerRole { get; }
    public DateTimeOffset JoinedAt { get; }
    public bool EmailConfirmed { get; }

    public bool CanRemove => !IsMe && !IsOwner
        && (ViewerRole == TeamRole.Owner || (ViewerRole == TeamRole.Admin && Role == TeamRole.Member));

    public string RoleLabel => SharingPeoplePanel.RoleWord(Role);
    public string JoinedLabel => $"joined {TimeFormat.Date(JoinedAt)}";
    public string RemoveTip => _online ? "Take this person off the team" : SharingPeoplePanel.OfflineTipFor(_reason);
    public string LeaveTip => _online ? "Remove yourself from this team" : SharingPeoplePanel.OfflineTipFor(_reason);

    public string RowTooltip =>
        $"{Username} · {RoleLabel.ToLowerInvariant()}{(IsMe ? " · you" : "")}\n{JoinedLabel}"
        + (EmailConfirmed ? "" : "\nTheir email address has never been confirmed.")
        + (_online ? "" : $"\nOffline - {_reason}.");
}

public sealed class TeamInviteRow
{
    private readonly bool _online;
    private readonly string _reason;

    public TeamInviteRow(TeamInvitationEntry entry, bool online, string offlineReason)
    {
        Source = entry;
        State = SharingPeoplePanel.InviteState(entry);
        _online = online;
        _reason = offlineReason;
    }

    public TeamInvitationEntry Source { get; }
    public Guid Id => Source.Id;
    public string? Username => Source.InvitedUsername;
    public string? Token => Source.Token;
    public bool IsLink => Source.IsLink;
    public TeamRole Role => Source.Role;
    public string State { get; }
    public string Who => IsLink ? "Anyone with the code" : Source.InvitedUsername ?? "Somebody";
    public string StateLabel => State;

    public string Detail
    {
        get
        {
            var sent = $"sent {TimeFormat.MonthDay(Source.CreatedAt)}";
            var by = $"by {Source.InvitedByUsername}";
            var role = SharingPeoplePanel.RoleWord(Source.Role).ToLowerInvariant();
            var expiry = Source.ExpiresAt is { } when ? State == "Pending" ? $" · expires {TimeFormat.MonthDay(when)}" : "" : "";
            return $"joins as {role} · {sent} {by}{expiry}";
        }
    }

    public bool CopyVisible => IsLink && State == "Pending" && Token is { Length: > 0 };
    public bool ResendVisible => !IsLink && State is "Revoked" or "Expired" && Username is { Length: > 0 };
    public bool RevokeVisible => State == "Pending";
    public string ResendTip => _online ? "Issue a fresh invitation to the same person" : SharingPeoplePanel.OfflineTipFor(_reason);
    public string RevokeTip => _online ? "Withdraw it. The code stops working immediately." : SharingPeoplePanel.OfflineTipFor(_reason);
    public string RowTooltip => $"{Who} · {State.ToLowerInvariant()}\n{Detail}" + (_online ? "" : $"\nOffline - {_reason}.");
}

public sealed class TeamSharedRow
{
    private readonly bool _online;
    private readonly string _reason;

    public TeamSharedRow(TeamSharedItem item, bool online, string offlineReason)
    {
        Source = item;
        _online = online;
        _reason = offlineReason;
    }

    public TeamSharedItem Source { get; }
    public Guid Id => Source.Id;
    public string Name => Source.Name;
    public TeamSharedKind Kind => Source.Kind;
    public string KindLabel => SharingPeoplePanel.KindWord(Source.Kind, Source.Bundle);
    public string PermissionLabel => SharingPeoplePanel.PermissionWords(Source.Permissions);
    public string Detail => $"owned by {Source.OwnerUsername} · updated {TimeFormat.Date(Source.UpdatedAt)}";
    public bool CanUnshare => Source.CanRevoke;

    public string UnshareTip => _online
        ? "Drop this team's access. Anything shared with people individually is untouched."
        : SharingPeoplePanel.OfflineTipFor(_reason);

    public string RowTooltip =>
        $"{Source.Name} ({KindLabel.ToLowerInvariant()})\n{PermissionLabel} · {Detail}"
        + (Source.Summary is { Length: > 0 } s ? $"\n{s}" : "")
        + (Source.CanRevoke ? "" : "\nOnly its owner can take this team's access away.")
        + (_online ? "" : $"\nOffline - {_reason}.");
}

public sealed class MyInviteRow
{
    public MyInviteRow(TeamInvitationEntry entry) => Source = entry;

    public TeamInvitationEntry Source { get; }
    public string TeamName => Source.TeamName;
    public string Token => Source.Token ?? "";
    public string InvitedBy => Source.InvitedByUsername;
    public string Title => Source.TeamName;
    public string JoinTip => "Accept the invitation and join this team";
    public string DeclineTip => "Turn this invitation down. Whoever sent it can send another.";

    public string Detail
    {
        get
        {
            var role = SharingPeoplePanel.RoleWord(Source.Role).ToLowerInvariant();
            var note = Source.Message is { Length: > 0 } m ? $" - '{m}'" : "";
            var expiry = Source.ExpiresAt is { } when ? $" · expires {TimeFormat.MonthDay(when)}" : "";
            return $"{Source.InvitedByUsername} invited you as {role}{expiry}{note}";
        }
    }
}
