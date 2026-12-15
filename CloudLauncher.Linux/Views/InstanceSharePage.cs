using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>
/// Share and sync for one instance: publish it, decide who can find it, give people and teams a role,
/// invite by name, mint a share link, see what will sync, upload and download, and hand it to somebody
/// else. The Windows launcher's PackSharePanel (the instance's Share and sync tab), as a page of its
/// own. Open it with <c>MainWindow.Current.Navigate(new InstanceSharePage(detail))</c>; Back returns.
/// </summary>
/// <remarks>Left out: the file rules editor (Rules...), which is a separate dialog of the Windows
/// launcher with no Linux counterpart yet.</remarks>
public sealed class InstanceSharePage : UserControl, IShellPage, IRefreshable
{
    private const int FileRowCap = 25;
    private const int ConflictRowCap = 20;
    private const int ActivityRows = 12;

    private sealed record Role(string Label, PackPermissions Value)
    {
        public static readonly Role[] All =
        [
            new("Can view", PackPermissions.View),
            new("Can view and download", PackPermissions.ReadOnly),
            new("Can upload changes", PackPermissions.Contributor),
            new("Can manage sharing", PackPermissions.Full)
        ];

        public static Role For(PackPermissions v) => All.FirstOrDefault(r => r.Value == v) ?? new Role("Custom: " + PermissionsCard.Describe(v), v);
    }

    private static readonly (string Label, int? Days)[] Expiries =
    [
        ("Never expires", null), ("Expires in 7 days", 7), ("Expires in 30 days", 30), ("Expires in 90 days", 90)
    ];

    private readonly SharingHubService _sharing = new();
    private readonly PanelFrame _frame;
    private PackDetail _pack;
    private readonly Guid _packId;
    private bool _isOwner, _canManage, _canUpload, _canDownload;
    private List<TeamSummary> _teams = [];
    private bool _busy;
    private bool _applying;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _transferCts;
    private CancellationTokenSource? _searchCts;
    private UserSummary? _invitee;
    private bool _started;

    // controls
    private readonly TextBlock _sub = Text("", "muted", wrap: true);
    private readonly Button _primary;
    private readonly Button _download;
    private readonly TextBlock _offlineLabel = Text("", "caption");
    private readonly Border _publishPill = Pill("");
    private readonly CheckBox _publishBox = new() { Content = "Publish this instance to CloudLauncher" };
    private readonly TextBlock _publishEffect = Text("", "caption", wrap: true);
    private readonly Border _unlistedNote;
    private readonly Button _listPublicly;
    private readonly RadioButton _visPrivate = new() { GroupName = "vis", Content = "Private" };
    private readonly RadioButton _visTeam = new() { GroupName = "vis", Content = "My teams" };
    private readonly RadioButton _visPublic = new() { GroupName = "vis", Content = "Everyone on this CloudLauncher server" };
    private readonly Border _teamWarn;
    private readonly ComboBox _availableTeams = new() { MinWidth = 240 };
    private readonly ComboBox _teamRole = new() { MinWidth = 196 };
    private readonly Button _addTeam;
    private readonly TextBlock _teamsHint = Text("", "caption", wrap: true);
    private readonly TextBlock _accessCount = Text("", "caption");
    private readonly StackPanel _accessList = new();
    private readonly TextBlock _accessEmpty = Text("Nobody else has been given access yet.", "caption");
    private readonly Button _advanced;
    private readonly TextBox _userBox = new() { Watermark = "Username", MinWidth = 240 };
    private readonly ComboBox _inviteRole = new() { MinWidth = 196 };
    private readonly ComboBox _inviteExpiry = new() { MinWidth = 150 };
    private readonly Button _sendInvite;
    private readonly StackPanel _userResults = new() { IsVisible = false };
    private readonly TextBlock _invitePick = Text("", "caption", wrap: true);
    private readonly StackPanel _inviteList = new();
    private readonly TextBlock _inviteEmpty = Text("No invitation is waiting for an answer.", "caption");
    private readonly TextBlock _shareLinkLabel = Text("", "caption", wrap: true);
    private readonly Button _copyLink;
    private readonly Button _revokeLink;
    private readonly TextBlock _syncTotal = Text("", "caption");
    private readonly TextBlock _syncExplain = Text("", "caption", wrap: true);
    private readonly StackPanel _fileList = new();
    private readonly TextBlock _filesMore = Text("", "caption");
    private readonly Border _privatePanel;
    private readonly TextBlock _privateLabel = Text("", "caption", wrap: true);
    private readonly TextBlock _lastUpload = Text("", "caption", wrap: true);
    private readonly TextBlock _syncState = Text("", "caption", wrap: true);
    private readonly Border _conflictPanel;
    private readonly TextBlock _conflictSummary = Text("", "caption", wrap: true);
    private readonly StackPanel _conflictList = new();
    private readonly TextBlock _conflictMore = Text("", "caption");
    private readonly TextBlock _conflictAdvice = Text("", "caption", wrap: true);
    private readonly Button _conflictDownload;
    private readonly Expander _logExpander = new() { Header = "Transfer log", IsVisible = false, Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBox _log = new() { IsReadOnly = true, MaxHeight = 160, FontFamily = new Avalonia.Media.FontFamily("monospace"), FontSize = 11 };
    private readonly StackPanel _activityList = new();
    private readonly TextBlock _activityEmpty = Text("", "caption", wrap: true);
    private readonly ComboBox _transferTarget = new() { MinWidth = 220 };
    private readonly Button _transfer;

    /// <param name="embedded">Shown as File Management's Share &amp; Sync tab: the tab strip says where
    /// you are, so the panel heads itself as the Windows PackSharePanel does, with no Back and no page
    /// title.</param>
    public InstanceSharePage(PackDetail pack, bool embedded = false)
    {
        _pack = pack;
        _packId = pack.Id;

        var back = IconBtn("", "Back", () => MainWindow.Current.GoBack());
        _primary = IconLabel("", "Upload Changes", "primary", OnPrimary);
        _download = IconLabel("", "Download Latest", null, () => _ = DownloadAsync(), "Pull the shared copy onto this PC");
        var refresh = IconBtn("", "Re-read the sharing state from the server (F5)", () => _ = LoadAsync());
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { _offlineLabel, _primary, _download, refresh } };
        var head = new DockPanel { Margin = embedded ? new Thickness(0, 4, 0, 0) : new Thickness(28, 22, 28, 0) };
        DockPanel.SetDock(tools, Dock.Right);
        head.Children.Add(tools);
        if (embedded)
            head.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children = { Text("Share this instance with other people", "h3") }
            });
        else
            head.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { back, new StackPanel { Children = { Text("Share and Sync", "h1", trim: true), _sub } } }
            });
        var divider = Divider();
        divider.Margin = embedded ? new Thickness(0, 10, 0, 0) : new Thickness(28, 14, 28, 0);

        foreach (var r in Role.All) { _teamRole.Items.Add(r.Label); _inviteRole.Items.Add(r.Label); }
        _teamRole.SelectedIndex = 1;
        _inviteRole.SelectedIndex = 1;
        foreach (var e in Expiries) _inviteExpiry.Items.Add(e.Label);
        _inviteExpiry.SelectedIndex = 0;

        _unlistedNote = Note("", "Published, but not listed",
            "Its files are on CloudLauncher, but it is private: only you and the people below can find it. It does not show up in Browse.");
        _listPublicly = Btn("Also List It Publicly", null, () => _ = ListPubliclyAsync(), "Everyone on this server can then find it in Browse");
        ((DockPanel)_unlistedNote.Child!).Children.Insert(0, _listPublicly);
        DockPanel.SetDock(_listPublicly, Dock.Right);
        _teamWarn = Note("", "", "No team has been given access yet, so \"My teams\" currently grants nothing. Add one below.");
        _privatePanel = Note("", "", "");
        _privatePanel.Child = new StackPanel { Children = { _privateLabel } };
        _conflictPanel = Note("", "This instance changed on the server", "");
        _conflictPanel.Child = new StackPanel
        {
            Children =
            {
                Text("This instance changed on the server", "h3"), _conflictSummary, _conflictList, _conflictMore, _conflictAdvice,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0),
                    Children =
                    {
                        (_conflictDownload = Btn("Download the Server's Copy First", null, () => _ = ResolveConflictAsync())),
                        Btn("Dismiss", null, HideConflict)
                    }
                }
            }
        };
        _conflictPanel.IsVisible = false;
        _unlistedNote.IsVisible = false;
        _teamWarn.IsVisible = false;
        _privatePanel.IsVisible = false;

        _publishBox.IsCheckedChanged += (_, _) => { if (!_applying) _ = PublishToggledAsync(); };
        foreach (var r in new[] { _visPrivate, _visTeam, _visPublic })
            r.IsCheckedChanged += (_, _) => { if (!_applying && r.IsChecked == true) _ = VisibilityPickedAsync(); };

        _addTeam = Btn("Give Access", null, () => _ = AddTeamAsync());
        _advanced = Btn("Advanced...", null, () => _ = OpenAdvancedAsync(), "The per-permission grid: view, download, upload and manage, one tick box each");
        _sendInvite = Btn("Send Invite", "primary", () => _ = SendInviteAsync());
        _copyLink = IconLabel("", "Copy Share Link", null, () => _ = CopyShareLinkAsync());
        _revokeLink = Btn("Revoke Link", "danger", () => _ = RevokeShareLinkAsync());
        _transfer = IconLabel("", "Transfer...", null, () => _ = TransferAsync());
        _userBox.TextChanged += (_, _) => OnUserTyped();

        // sections
        var publishing = Section("Publishing",
            "Publishing puts a copy of this instance's files on CloudLauncher, so the people below can download it and stay in step with your changes. It does not make it public.",
            _publishPill,
            _publishBox, _publishEffect, _unlistedNote,
            Text(embedded
                ? "This has nothing to do with running a Minecraft server. That lives on the Hosting tab; this is about sharing the instance's files with people."
                : "This has nothing to do with running a Minecraft server. That lives under Servers > Host Server; this is about sharing the instance's files with people.", "caption", wrap: true));

        var find = Section("Who Can Find It",
            "This is about who can come across the instance on their own. Anyone you invite below gets in whatever this says.", null,
            _visPrivate, Caption("Only you and the people and teams listed below."),
            _visTeam, Caption("Everyone on the teams listed below can find it and download it, even the members you never added by name."),
            _visPublic, Caption("Anyone with an account can find it in Browse, and download it once it is published. They cannot change it."),
            _teamWarn,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0), Children = { _availableTeams, _teamRole, _addTeam } },
            _teamsHint);

        var accessHead = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(_advanced, Dock.Right);
        DockPanel.SetDock(_accessCount, Dock.Right);
        _accessCount.Margin = new Thickness(0, 0, 12, 0);
        accessHead.Children.Add(_advanced);
        accessHead.Children.Add(_accessCount);
        accessHead.Children.Add(Text("Who Has Access", "h3"));
        var access = Card(new StackPanel
        {
            Children =
            {
                accessHead,
                Caption("A role, not a row of tick boxes. Upload lets somebody push their own changes to everyone else; manage lets them share it further."),
                _accessList, _accessEmpty
            }
        });
        access.Margin = new Thickness(0, 0, 0, 14);

        var invitePanel = new StackPanel
        {
            Children =
            {
                Text("Invite Someone", "h3"),
                Caption("Start typing a username and pick them from the list. They get an invitation they can accept or decline - nothing lands in their launcher until they do."),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { _userBox, _inviteRole, _inviteExpiry, _sendInvite } },
                _userResults, _invitePick,
                Pad(Text("Pending Invitations", "h3"), 16), _inviteList, _inviteEmpty,
                Pad(new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { Text("Share link", "h3"), _copyLink, _revokeLink }
                }, 16),
                _shareLinkLabel
            }
        };
        var invite = Card(invitePanel);
        invite.Margin = new Thickness(0, 0, 0, 14);

        var syncHead = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(_syncTotal, Dock.Right);
        syncHead.Children.Add(_syncTotal);
        syncHead.Children.Add(Text("What Will Sync", "h3"));
        var sync = Card(new StackPanel { Children = { syncHead, _syncExplain, _fileList, _filesMore, _privatePanel } });
        sync.Margin = new Thickness(0, 0, 0, 14);

        var transfers = Card(new StackPanel
        {
            Children = { Text("Upload and Download", "h3"), _lastUpload, _syncState, _conflictPanel, _logExpander }
        });
        transfers.Margin = new Thickness(0, 0, 0, 14);
        _logExpander.Content = _log;

        var activity = Card(new StackPanel
        {
            Children =
            {
                Text("Recent Activity", "h3"),
                Caption("Who shared this with whom, who uploaded, and when. Downloads are not recorded."),
                _activityList, _activityEmpty
            }
        });
        activity.Margin = new Thickness(0, 0, 0, 14);

        var handOver = Card(new StackPanel
        {
            Children =
            {
                Text("Hand This Instance to Someone Else", "h3"),
                Caption("The new owner takes over its files, its storage quota and who may change it. You stay on with full access. They have to be on the list above already."),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { _transferTarget, _transfer } }
            }
        });

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = new StackPanel { Margin = new Thickness(0, 0, 10, 0), Children = { publishing, find, access, invite, sync, transfers, activity, handOver } }
        };
        _frame = new PanelFrame(scroll) { Margin = embedded ? new Thickness(0, 12, 0, 0) : new Thickness(28, 14, 28, 8) };
        _frame.RetryRequested += () => _ = LoadAsync();
        _frame.StopRequested += () =>
        {
            try { _transferCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _loadCts?.Cancel(); } catch (ObjectDisposedException) { }
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        Grid.SetRow(divider, 1);
        Grid.SetRow(_frame, 2);
        root.Children.Add(head);
        root.Children.Add(divider);
        root.Children.Add(_frame);
        Content = root;

        ApplyPack(pack);
        AttachedToVisualTree += (_, _) =>
        {
            App.State.ConnectivityChanged -= OnConnectivityChanged;
            App.State.ConnectivityChanged += OnConnectivityChanged;
            if (!_started) _ = LoadAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            App.State.ConnectivityChanged -= OnConnectivityChanged;
            try { _loadCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _searchCts?.Cancel(); } catch (ObjectDisposedException) { }
        };
    }

    public ShellNav Nav => ShellNav.Instances;

    public Task RefreshAsync() => LoadAsync();

    // ── small builders ──

    private static TextBlock Caption(string text) => Text(text, "caption", wrap: true);

    private static Control Pad(Control c, double top)
    {
        c.Margin = new Thickness(0, top, 0, 0);
        return c;
    }

    private static Border Note(string glyph, string title, string text)
    {
        var g = Glyph(glyph, 14);
        g.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(g, Dock.Left);
        var texts = new StackPanel();
        if (title.Length > 0) texts.Children.Add(new TextBlock { Text = title, FontWeight = Avalonia.Media.FontWeight.SemiBold });
        if (text.Length > 0) texts.Children.Add(Text(text, "caption", wrap: true));
        var dock = new DockPanel { Children = { g, texts } };
        var b = new Border { Padding = new Thickness(12, 8), Margin = new Thickness(0, 8, 0, 0), Child = dock };
        b.Classes.Add("well");
        return b;
    }

    private static Border Section(string title, string? help, Control? pill, params Control[] body)
    {
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        if (pill is not null) { DockPanel.SetDock(pill, Dock.Right); head.Children.Add(pill); }
        head.Children.Add(Text(title, "h3"));
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(head);
        if (help is not null) stack.Children.Add(Caption(help));
        foreach (var c in body) stack.Children.Add(c);
        var card = Card(stack);
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    private static void Gate(Control c, bool enabled, string reason, string? enabledTip = null)
    {
        c.IsEnabled = enabled;
        ToolTip.SetTip(c, enabled ? enabledTip : reason);
    }

    // ── state ──

    private void OnConnectivityChanged()
    {
        ApplyGates();
        if (!App.State.IsOffline) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        _started = true;
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        _frame.Busy("Asking the server who this instance is shared with.", stoppable: true);
        try
        {
            var pack = await App.State.Api.GetPackAsync(_packId, cts.Token);
            if (cts.IsCancellationRequested) return;
            _pack = pack;
            ApplyPack(pack);
            await LoadTeamsAsync(cts.Token);
            _accessCount.Text = AccessSummary();
            var note = App.State.IsOffline
                ? $"Showing what the launcher last knew ({App.State.OfflineReason ?? "the server is not answering"})."
                : null;
            _frame.Ready(note);
            await ScanOutgoingFilesAsync(cts.Token);
            await LoadSyncStateAsync(cts.Token);
            await LoadActivityAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _frame.Ready("Stopped.");
        }
        catch (OfflineException ex)
        {
            AppLog.Log("share", "Sharing state unavailable: " + ex.Message);
            _frame.Ready($"Showing what the launcher last knew. The server is not answering ({ex.Reason ?? "it is not answering"}); who has access is shown from the last answer it gave, and changing any of it needs the server.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("share", ex);
            _frame.Ready("The server would not say who this instance is shared with: " + SharingHubService.Explain(ex));
        }
        finally
        {
            _busy = false;
            _loadCts = null;
            cts.Dispose();
            ApplyGates();
        }
    }

    private async Task LoadTeamsAsync(CancellationToken ct)
    {
        try { _teams = await App.State.Api.ListTeamsAsync(ct); }
        catch (Exception ex)
        {
            AppLog.LogError("share.teams", ex);
            _teams = [];
        }
        var granted = new HashSet<Guid>(_pack.Teams.Select(t => t.TeamId));
        _availableTeams.Items.Clear();
        foreach (var t in _teams.Where(t => !granted.Contains(t.Id)))
            _availableTeams.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t });
        if (_availableTeams.Items.Count > 0) _availableTeams.SelectedIndex = 0;
        _teamsHint.Text = _teams.Count switch
        {
            0 => "You are not on a team yet. Teams live on Sharing's \"People & teams\" tab; a team is the way to share several instances with the same group of people at once.",
            _ when _availableTeams.Items.Count == 0 => $"Every one of your {Plural(_teams.Count, "team")} already has access.",
            _ => $"You are on {Plural(_teams.Count, "team")}. Everyone on the team you pick gets the role beside it, including people who join it later."
        };
    }

    private void ApplyPack(PackDetail pack)
    {
        _applying = true;
        try
        {
            var me = App.State.Settings.UserId;
            _isOwner = me is not null && pack.OwnerId == me;
            _canManage = _isOwner || pack.EffectivePermissions.HasFlag(PackPermissions.ManageCollaborators);
            _canUpload = _isOwner || pack.EffectivePermissions.HasFlag(PackPermissions.UploadShared);
            _canDownload = _isOwner || pack.EffectivePermissions.HasFlag(PackPermissions.Download);

            _sub.Text = pack.Name + " - share this instance with other people";
            _publishBox.IsChecked = pack.IsShared;
            ((TextBlock)_publishPill.Child!).Text = pack.IsShared ? "Published" : "Not published";
            _publishEffect.Text = pack.IsShared
                ? "Turning this off stops the syncing. The people below keep the copy already on their PC - nothing is deleted from anyone's machine - but they stop receiving your changes and cannot download it again."
                : pack.Visibility == PackVisibility.Public
                    ? "Until this is on, this instance has no files on CloudLauncher. It is listed for everyone, but anyone who adds it gets an empty instance."
                    : "Until this is on, this instance has no files on CloudLauncher. People you invite can see that it exists and nothing else.";
            _unlistedNote.IsVisible = pack.IsShared && pack.Visibility == PackVisibility.Private && _canManage;
            _visPrivate.IsChecked = pack.Visibility == PackVisibility.Private;
            _visTeam.IsChecked = pack.Visibility == PackVisibility.Team;
            _visPublic.IsChecked = pack.Visibility == PackVisibility.Public;
            _teamWarn.IsVisible = pack.Visibility == PackVisibility.Team && pack.Teams.Count == 0;

            BuildAccessRows(pack);
            BuildInviteRows(pack);
            BuildShareLink(pack);
            _transferTarget.Items.Clear();
            foreach (var c in pack.Collaborators.OrderBy(c => c.Username, StringComparer.OrdinalIgnoreCase))
                _transferTarget.Items.Add(new ComboBoxItem { Content = c.Username, Tag = c });
            if (_transferTarget.Items.Count > 0) _transferTarget.SelectedIndex = 0;

            _lastUpload.Text = pack.LastUploadedAt is { } when
                ? $"Last upload: {pack.LastUploadedByUsername ?? "somebody"}, {Ago(when)}."
                : pack.IsShared
                    ? "Nothing has been uploaded yet - the shared copy is empty until you press Upload."
                    : "Nothing has been uploaded: this instance is not published.";
            _syncExplain.Text = _isOwner
                ? "The file rules decide this. Everything under .cloudlauncher/ always goes; everything else goes when a rule says shared and no private-file rule holds it back."
                : "The file rules are the owner's and are the same for everyone who has this instance. You can read them here; only the owner can change them.";
            UpdatePrimaryButton();
            ApplyGates();
        }
        finally { _applying = false; }
    }

    private string AccessSummary()
    {
        var people = _pack.Collaborators.Count;
        var teams = _pack.Teams.Count;
        var bits = new List<string>();
        if (people > 0) bits.Add(Plural(people, "person", "people"));
        if (teams > 0) bits.Add(Plural(teams, "team"));
        if (_pack.Visibility == PackVisibility.Public) bits.Add("everyone on this server");
        return bits.Count == 0 ? "nobody else yet" : "shared with " + string.Join(" and ", bits);
    }

    private void BuildAccessRows(PackDetail pack)
    {
        var offline = App.State.IsOffline;
        var me = App.State.Settings.UserId;
        _accessList.Children.Clear();
        _accessList.Children.Add(AccessRow(Guid.Empty, "", pack.OwnerUsername + (me is not null && pack.OwnerId == me ? " (you)" : ""),
            "Owns this instance. Can do everything, including deleting it.", null, false, false, "Owner", false));
        foreach (var c in pack.Collaborators.OrderBy(c => c.Username, StringComparer.OrdinalIgnoreCase))
            _accessList.Children.Add(AccessRow(c.UserId, "", c.Username + (me is not null && c.UserId == me ? " (you)" : ""),
                "Invited by name · can " + PermissionsCard.Describe(c.Permissions), Role.For(c.Permissions), false, _canManage && !offline, null, true));
        foreach (var t in pack.Teams.OrderBy(t => t.TeamName, StringComparer.OrdinalIgnoreCase))
        {
            var members = t.MemberCount > 0 ? Plural(t.MemberCount, "member") : "members";
            var names = t.MemberUsernames is { Count: > 0 } list ? " · " + string.Join(", ", list) + (t.MemberCount > list.Count ? ", ..." : "") : "";
            _accessList.Children.Add(AccessRow(t.TeamId, "", t.TeamName, $"Team · {members}{names}", Role.For(t.Permissions), true, _canManage && !offline, null, true));
        }
        if (pack.Visibility == PackVisibility.Public)
            _accessList.Children.Add(AccessRow(Guid.Empty, "", "Everyone on this server",
                "Anyone with an account can find this instance and download its files.", null, false, false, "Can view and download", false));
        _accessEmpty.IsVisible = _accessList.Children.Count <= 1;
        _accessCount.Text = AccessSummary();
    }

    private Control AccessRow(Guid id, string glyph, string title, string subtitle, Role? role, bool isTeam, bool canEdit, string? fixedRole, bool removable)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 4) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (role is not null)
        {
            var combo = new ComboBox { MinWidth = 196, IsEnabled = canEdit };
            var roles = Role.All.Contains(role) ? Role.All : [.. Role.All, role];
            foreach (var r in roles) combo.Items.Add(r.Label);
            combo.SelectedIndex = Array.IndexOf(roles, role);
            var saved = role;
            combo.SelectionChanged += async (_, _) =>
            {
                if (_applying || combo.SelectedIndex < 0 || combo.SelectedIndex >= roles.Length) return;
                var picked = roles[combo.SelectedIndex];
                if (picked == saved) return;
                var previous = Array.IndexOf(roles, saved);
                await MutateAsync($"Changing what {title} can do...",
                    async ct =>
                    {
                        if (isTeam) await App.State.Api.UpdatePackTeamAsync(_packId, id, new UpdatePackTeamRequest(picked.Value), ct);
                        else await App.State.Api.UpdateCollaboratorAsync(_packId, id, new UpdateCollaboratorRequest(picked.Value), ct);
                        saved = picked;
                    },
                    $"{title} can now {PermissionsCard.Describe(picked.Value)}.",
                    () => { _applying = true; combo.SelectedIndex = previous; _applying = false; });
            };
            ToolTip.SetTip(combo, canEdit ? (isTeam ? $"What every member of {title} may do with this instance" : $"What {title} may do with this instance") : OfflineOrPermission("change what somebody may do"));
            right.Children.Add(combo);
        }
        else if (fixedRole is not null) right.Children.Add(Pill(fixedRole));
        if (removable)
        {
            var remove = IconBtn("", canEdit ? (isTeam ? $"Take {title}'s access away" : $"Remove {title}'s access") : OfflineOrPermission("remove somebody"), () => _ = RemoveAccessAsync(id, title, isTeam));
            remove.IsEnabled = canEdit;
            right.Children.Add(remove);
        }
        DockPanel.SetDock(right, Dock.Right);
        var g = Glyph(glyph);
        g.Margin = new Thickness(2, 0, 12, 0);
        DockPanel.SetDock(g, Dock.Left);
        dock.Children.Add(right);
        dock.Children.Add(g);
        dock.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(title, null, trim: true), Text(subtitle, "caption", trim: true) } });
        return dock;
    }

    private string OfflineOrPermission(string what) => App.State.IsOffline
        ? "The server is not answering, so sharing can be read here but not changed."
        : $"You need permission to manage sharing to {what}.";

    private void BuildInviteRows(PackDetail pack)
    {
        var offline = App.State.IsOffline;
        var pending = (pack.PendingInvitations ?? [])
            .Where(i => !i.IsLink && i.AcceptedAt is null && i.RevokedAt is null)
            .Where(i => i.ExpiresAt is null || i.ExpiresAt > DateTimeOffset.UtcNow)
            .OrderByDescending(i => i.CreatedAt)
            .ToList();
        _inviteList.Children.Clear();
        foreach (var i in pending)
        {
            var expiry = i.ExpiresAt is { } at ? $" · expires {TimeFormat.Date(at)}" : " · does not expire";
            var title = i.InvitedUsername is { Length: > 0 } n ? n : "Anyone with the link";
            var dock = new DockPanel { Margin = new Thickness(0, 3) };
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            if (i.Token is { Length: > 0 } token)
                right.Children.Add(IconBtn("", "Copy this invitation's link", () => _ = CopyTextAsync(SharingHubService.LinkFor(token),
                    "Invitation link copied. They paste it into Sharing > Redeem a Link and get the access on this row.")));
            if (i.InvitedUsername is { Length: > 0 } name)
            {
                var resend = Btn("Resend", null, () => _ = ResendInviteAsync(name, i.Permissions));
                resend.IsEnabled = _canManage && !offline;
                right.Children.Add(resend);
            }
            var revoke = Btn("Revoke", "danger", () => _ = RevokeInviteAsync(i));
            revoke.IsEnabled = _canManage && !offline;
            right.Children.Add(revoke);
            DockPanel.SetDock(right, Dock.Right);
            dock.Children.Add(right);
            dock.Children.Add(new StackPanel
            {
                Children = { Text(title, null, trim: true), Text($"Can {PermissionsCard.Describe(i.Permissions)}{expiry}", "caption", trim: true) }
            });
            _inviteList.Children.Add(dock);
        }
        _inviteEmpty.IsVisible = pending.Count == 0;
        _inviteEmpty.Text = _canManage ? "No invitation is waiting for an answer." : "Only someone who can manage sharing sees the pending invitations.";
    }

    private void BuildShareLink(PackDetail pack)
    {
        var link = (pack.PendingInvitations ?? []).FirstOrDefault(i => i.IsLink && i.RevokedAt is null
            && pack.ShareToken is { Length: > 0 } && i.Token == pack.ShareToken);
        if (pack.ShareToken is { Length: > 0 })
        {
            var role = link is null ? null : PermissionsCard.Describe(link.Permissions);
            var expiry = link?.ExpiresAt is { } at ? $" It stops working {Ago(at)}." : "";
            _shareLinkLabel.Text = role is null
                ? "A share link is live. Anyone who has it can redeem it in their launcher." + expiry
                : $"A share link is live: whoever redeems it can {role}." + expiry;
        }
        else
        {
            _shareLinkLabel.Text = _canManage
                ? "No link yet. Copying one mints it with the role picked above, and it works for anybody who has it until you revoke it."
                : "Only someone who can manage sharing can mint a link.";
        }
        _revokeLink.IsVisible = pack.ShareToken is { Length: > 0 };
    }

    private void UpdatePrimaryButton()
    {
        var running = _transferCts is not null;
        var label = running ? "Stop" : !_pack.IsShared ? "Publish This Instance" : "Upload Changes";
        if (_primary.Content is StackPanel sp && sp.Children.Count == 2 && sp.Children[1] is TextBlock t) t.Text = label;
    }

    private void ApplyGates()
    {
        var offline = App.State.IsOffline;
        var why = "The server is not answering" + (App.State.OfflineReason is { Length: > 0 } r ? $" ({r})" : "") + ", so sharing can be read here but not changed.";
        _offlineLabel.Text = offline ? "Offline - read-only" : "";
        var shared = _pack.IsShared;
        var transferring = _transferCts is not null;
        var perm = "You need permission to manage sharing to change this.";
        Gate(_publishBox, _isOwner && !offline && !transferring, offline ? why : transferring ? "Wait for the transfer to finish." : "Only the owner can publish this instance or take it down.");
        foreach (var radio in new[] { _visPrivate, _visTeam, _visPublic })
            Gate(radio, _canManage && !offline, offline ? why : perm);
        Gate(_listPublicly, _canManage && !offline, offline ? why : perm, "Everyone on this server can then find it in Browse");
        var hasTeams = _availableTeams.Items.Count > 0;
        var teamWhy = offline ? why : !_canManage ? "You need permission to manage sharing to add a team." : "Every team you are on already has access.";
        Gate(_availableTeams, _canManage && !offline && hasTeams, teamWhy);
        Gate(_teamRole, _canManage && !offline, offline ? why : "You need permission to manage sharing to add a team.", "What every member of the team will be able to do");
        Gate(_addTeam, _canManage && !offline && hasTeams, teamWhy);
        Gate(_userBox, !offline, why, "Find someone by username");
        Gate(_inviteRole, _canManage && !offline, offline ? why : "You need permission to manage sharing to invite people.", "What they will be able to do");
        Gate(_inviteExpiry, _canManage && !offline, offline ? why : "You need permission to manage sharing to invite people.", "How long the invitation stays open");
        Gate(_sendInvite, _canManage && !offline, offline ? why : "You need permission to manage sharing to invite people.");
        Gate(_copyLink, _canManage && !offline, offline ? why : "You need permission to manage sharing to mint a link.");
        Gate(_revokeLink, _canManage && !offline, offline ? why : "You need permission to manage sharing to revoke the link.");
        Gate(_primary, !offline && (transferring || (_isOwner || _canUpload)),
            offline ? why : !shared ? "Only the owner can publish this instance." : "You have read-only access to this instance, so you cannot upload changes to it.");
        Gate(_download, !offline && shared && _canDownload && !transferring,
            offline ? why : !shared ? "This instance is not published, so there is nothing to download." : transferring ? "Wait for the transfer to finish." : "You do not have permission to download this instance's files.",
            "Pull the shared copy onto this PC");
        Gate(_conflictDownload, !offline && _canDownload && !transferring, offline ? why : "You do not have permission to download this instance's files.");
        var canTransfer = _isOwner && !offline && _transferTarget.Items.Count > 0;
        var tWhy = offline ? why : !_isOwner ? "Only the owner can hand this instance to somebody else."
            : "Add the person as a collaborator first - an instance can only be handed to someone who already has access.";
        Gate(_transferTarget, canTransfer, tWhy);
        Gate(_transfer, canTransfer, tWhy);
    }

    // ── what will sync ──

    private async Task ScanOutgoingFilesAsync(CancellationToken ct)
    {
        _syncTotal.Text = "Measuring...";
        try
        {
            var gameDir = App.State.Packs.GameDir(_packId);
            var rules = App.State.Rules.Load(App.State.Packs.PackRoot(_packId));
            var settings = App.State.Settings;
            var scan = await Task.Run(() =>
            {
                var shared = new List<(string Path, long Size)>();
                var held = new List<(string Path, long Size)>();
                if (!Directory.Exists(gameDir)) return (shared, held);
                foreach (var abs in Directory.EnumerateFiles(gameDir, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(gameDir, abs).Replace('\\', '/');
                    long size;
                    try { size = new FileInfo(abs).Length; } catch { size = 0; }
                    if (rel.StartsWith(".cloudlauncher/", StringComparison.OrdinalIgnoreCase)) { shared.Add((rel, size)); continue; }
                    if (!App.State.Rules.Match(rel, rules).IsAutoShared) continue;
                    if (PrivateAssetPolicy.IsPrivate(rel, settings)) held.Add((rel, size));
                    else shared.Add((rel, size));
                }
                return (shared, held);
            }, ct);
            if (ct.IsCancellationRequested) return;
            var (sharedFiles, heldFiles) = scan;
            _syncTotal.Text = sharedFiles.Count == 0 ? "nothing to upload yet" : $"{sharedFiles.Count:N0} files · {ConfigHubService.FormatSize(sharedFiles.Sum(f => f.Size))}";
            _fileList.Children.Clear();
            foreach (var f in sharedFiles.OrderByDescending(f => f.Size).Take(FileRowCap))
                _fileList.Children.Add(FileRow(f.Path, ConfigHubService.FormatSize(f.Size)));
            _filesMore.Text = $"...and {sharedFiles.Count - FileRowCap:N0} more, biggest first.";
            _filesMore.IsVisible = sharedFiles.Count > FileRowCap;
            if (heldFiles.Count > 0)
            {
                var describe = PrivateAssetPolicy.Describe(heldFiles.Select(f => f.Path).ToList(), App.State.Settings);
                _privateLabel.Text = $"Held back on this PC and never uploaded: {describe} ({ConfigHubService.FormatSize(heldFiles.Sum(f => f.Size))}). Private paths are set in Settings; a sync can neither upload nor overwrite them.";
                _privatePanel.IsVisible = true;
            }
            else _privatePanel.IsVisible = false;
        }
        catch (OperationCanceledException) { _syncTotal.Text = ""; }
        catch (Exception ex)
        {
            AppLog.LogError("share.scan", ex);
            _syncTotal.Text = "";
            _frame.Note("The instance folder could not be measured, so what will sync is not known.");
        }
    }

    private static Control FileRow(string path, string size)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 2) };
        var s = Text(size, "caption");
        DockPanel.SetDock(s, Dock.Right);
        dock.Children.Add(s);
        var p = Text(path, "caption", trim: true);
        p.FontFamily = new Avalonia.Media.FontFamily("monospace");
        ToolTip.SetTip(p, path);
        dock.Children.Add(p);
        return dock;
    }

    private async Task LoadSyncStateAsync(CancellationToken ct)
    {
        if (!_pack.IsShared) { _syncState.Text = ""; return; }
        var local = App.State.Settings.PackSyncedVersion.TryGetValue(_packId, out var v) ? v : 0;
        try
        {
            var manifest = await App.State.Api.GetManifestAsync(_packId, ct);
            _syncState.Text = manifest.Version <= local
                ? $"You have the shared copy as it stands (version {manifest.Version:N0}, {Plural(manifest.Entries.Count, "file")})."
                : $"The server is on version {manifest.Version:N0}; you last synced {local:N0}. Download before you upload, or the server will refuse the upload to protect whoever made those changes.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.LogError("share.manifest", ex);
            _syncState.Text = local > 0
                ? $"Last synced version {local:N0} on this PC. The server's current version could not be read."
                : "The server's current version could not be read.";
        }
    }

    private async Task LoadActivityAsync(CancellationToken ct)
    {
        try
        {
            var feed = new ActivityFeedService(App.State.Api, App.State.Settings);
            var page = await feed.ForSubjectAsync(ActivitySubjectType.Pack, _packId, 0, ActivityRows, ct);
            _activityList.Children.Clear();
            foreach (var e in page.Items)
            {
                var dock = new DockPanel { Margin = new Thickness(0, 3) };
                var when = Text(ActivityFeedService.When(e.CreatedAt), "caption");
                DockPanel.SetDock(when, Dock.Right);
                dock.Children.Add(when);
                dock.Children.Add(Text(ActivityFeedService.Describe(e), null, wrap: true));
                _activityList.Children.Add(dock);
            }
            _activityEmpty.Text = "Nothing has happened to this instance's sharing yet.";
            _activityEmpty.IsVisible = page.Items.Count == 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.LogError("share.activity", ex);
            _activityList.Children.Clear();
            _activityEmpty.Text = App.State.IsOffline
                ? "The activity feed is only on the server, so it is not available offline."
                : "The activity feed could not be read. " + SharingHubService.Explain(ex);
            _activityEmpty.IsVisible = true;
        }
    }

    // ── changes ──

    private async Task PublishToggledAsync()
    {
        var wanted = _publishBox.IsChecked == true;
        if (wanted == _pack.IsShared) return;
        if (!wanted)
        {
            var ok = await MainWindow.Current.ConfirmAsync("Stop Publishing This Instance",
                $"'{_pack.Name}' stops syncing with CloudLauncher.\n\n"
                + "Everyone you shared it with keeps the copy already on their PC - nothing is deleted from anybody's machine - but they stop getting your changes and cannot download it again until you publish it once more.",
                "Stop Publishing", "Keep It Published", danger: true);
            if (!ok) { _applying = true; _publishBox.IsChecked = true; _applying = false; return; }
        }
        await MutateAsync(wanted ? "Publishing..." : "Taking it down...",
            ct => _sharing.SetPublishedAsync(_packId, wanted, ct),
            wanted ? "Published. Nothing has been uploaded yet - press Upload Changes when you are ready." : "Taken down. Nobody new can download it.",
            () => { _applying = true; _publishBox.IsChecked = !wanted; _applying = false; });
    }

    private async Task VisibilityPickedAsync()
    {
        var wanted = _visPublic.IsChecked == true ? PackVisibility.Public : _visTeam.IsChecked == true ? PackVisibility.Team : PackVisibility.Private;
        if (wanted == _pack.Visibility) return;
        var previous = _pack.Visibility;
        await MutateAsync("Changing who can find it...",
            ct => _sharing.SetVisibilityAsync(_packId, wanted, ct),
            wanted switch
            {
                PackVisibility.Public => "Anyone on this server can now find and download it.",
                PackVisibility.Team => "Everyone on the teams below can now find and download it.",
                _ => "Only the people and teams listed below can see it now."
            },
            () =>
            {
                _applying = true;
                _visPrivate.IsChecked = previous == PackVisibility.Private;
                _visTeam.IsChecked = previous == PackVisibility.Team;
                _visPublic.IsChecked = previous == PackVisibility.Public;
                _applying = false;
            });
    }

    private Task ListPubliclyAsync() => MutateAsync("Listing it for everyone...",
        ct => _sharing.SetVisibilityAsync(_packId, PackVisibility.Public, ct),
        "Listed. Everyone on this server can now find it in Browse.");

    private async Task RemoveAccessAsync(Guid id, string title, bool isTeam)
    {
        var body = isTeam
            ? $"Everyone on {title} loses access to this instance.\n\nAnybody who was also invited by name keeps the access they were given individually."
            : $"{title} loses access to this instance.\n\nThe copy already on their PC stays where it is; they stop receiving changes and cannot download it again.";
        if (!await MainWindow.Current.ConfirmAsync("Remove Access", body, "Remove", "Cancel", danger: true)) return;
        await MutateAsync($"Removing {title}...",
            ct => isTeam ? App.State.Api.RemovePackTeamAsync(_packId, id, ct) : App.State.Api.RemoveCollaboratorAsync(_packId, id, ct),
            $"{title} no longer has access.");
    }

    private async Task AddTeamAsync()
    {
        if ((_availableTeams.SelectedItem as ComboBoxItem)?.Tag is not TeamSummary team) return;
        var role = Role.All[Math.Max(0, _teamRole.SelectedIndex)];
        await MutateAsync($"Sharing with {team.Name}...",
            ct => App.State.Api.AddPackTeamAsync(_packId, new AddPackTeamRequest(team.Id, role.Value), ct),
            $"{team.Name} ({Plural(team.MemberCount, "member")}) can now {PermissionsCard.Describe(role.Value)}.");
    }

    private async Task OpenAdvancedAsync()
    {
        try { await PermissionsCard.ShowAsync(PermissionsCard.ForInstance(_pack)); }
        catch (Exception ex)
        {
            AppLog.LogError("share.permissions", ex);
            _frame.Note("The permission grid could not be opened. The details are in the launcher log.");
            return;
        }
        await LoadAsync();
    }

    private void OnUserTyped()
    {
        if (_applying) return;
        _invitee = null;
        var q = (_userBox.Text ?? "").Trim();
        _ = SearchUsersAsync(q);
    }

    private async Task SearchUsersAsync(string query)
    {
        try { _searchCts?.Cancel(); } catch (ObjectDisposedException) { }
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        if (query.Length < 2)
        {
            _userResults.Children.Clear();
            _userResults.IsVisible = false;
            return;
        }
        try
        {
            await Task.Delay(450, cts.Token);
            var users = await _sharing.SearchUsersAsync(query, cts.Token);
            if (cts.IsCancellationRequested) return;
            var items = users.Where(u => u.Id != App.State.Settings.UserId).ToList();
            _userResults.Children.Clear();
            foreach (var u in items.Take(8))
            {
                var user = u;
                var b = Btn(user.Username, "ghost", () =>
                {
                    _invitee = user;
                    _applying = true;
                    _userBox.Text = user.Username;
                    _applying = false;
                    _userResults.IsVisible = false;
                    _invitePick.Text = $"Inviting {user.Username} - pick what they may do, then send it.";
                });
                _userResults.Children.Add(b);
            }
            _userResults.IsVisible = items.Count > 0;
            if (items.Count == 0) _invitePick.Text = $"Nobody on this server has a name starting with '{query}'.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.LogError("share.usersearch", ex);
            _userResults.IsVisible = false;
            _invitePick.Text = "Could not search for people. " + SharingHubService.Explain(ex);
        }
    }

    private async Task SendInviteAsync()
    {
        var name = (_invitee?.Username ?? _userBox.Text ?? "").Trim();
        if (name.Length == 0)
        {
            _invitePick.Text = "Type the username of the person you want to invite.";
            return;
        }
        var role = Role.All[Math.Max(0, _inviteRole.SelectedIndex)];
        var days = Expiries[Math.Max(0, _inviteExpiry.SelectedIndex)].Days;
        var copied = false;
        await MutateAsync($"Inviting {name}...",
            async ct =>
            {
                var invite = await _sharing.InviteAsync(_packId, name, role.Value, days, null, ct);
                if (invite.Token is { Length: > 0 }) copied = await CopyAsync(this, SharingHubService.LinkFor(invite.Token));
            },
            $"Invited {name} - they can {PermissionsCard.Describe(role.Value)} once they accept."
            + (copied ? " The invitation's link is on your clipboard if you would rather send it to them yourself." : ""),
            () => { });
        _invitee = null;
        _applying = true;
        _userBox.Text = "";
        _applying = false;
        _userResults.IsVisible = false;
    }

    private Task ResendInviteAsync(string name, PackPermissions permissions)
    {
        var days = Expiries[Math.Max(0, _inviteExpiry.SelectedIndex)].Days;
        return MutateAsync($"Re-sending to {name}...",
            async ct =>
            {
                var invite = await _sharing.InviteAsync(_packId, name, permissions, days, null, ct);
                if (invite.Token is { Length: > 0 }) await CopyAsync(this, SharingHubService.LinkFor(invite.Token));
            },
            $"Sent again to {name}. The new link is on your clipboard; the old one no longer works.");
    }

    private Task RevokeInviteAsync(PackInvitationEntry invite) => MutateAsync("Withdrawing the invitation...",
        ct => SharingApi.DeleteAsync($"packs/{_packId}/invitations/{invite.Id}", ct),
        invite.InvitedUsername is { Length: > 0 } name ? $"{name}'s invitation has been withdrawn." : "That invitation has been withdrawn.");

    private async Task CopyTextAsync(string text, string done) =>
        _frame.Note(await CopyAsync(this, text) ? done : "The clipboard is busy - try the copy again in a moment.");

    private async Task CopyShareLinkAsync()
    {
        if (_pack.ShareToken is { Length: > 0 } existing)
        {
            await CopyTextAsync(SharingHubService.LinkFor(existing), "Share link copied. It keeps working until you revoke it.");
            return;
        }
        var role = Role.All[Math.Max(0, _inviteRole.SelectedIndex)];
        var days = Expiries[Math.Max(0, _inviteExpiry.SelectedIndex)].Days;
        await MutateAsync("Making a share link...",
            async ct =>
            {
                var link = await _sharing.CreateShareLinkAsync(_packId, role.Value, days, ct);
                await CopyAsync(this, SharingHubService.LinkFor(link.Token));
            },
            $"Share link copied. Anyone who redeems it can {PermissionsCard.Describe(role.Value)}.");
    }

    private async Task RevokeShareLinkAsync()
    {
        if (!await MainWindow.Current.ConfirmAsync("Revoke the Share Link",
                "The link stops working for everybody who has it.\n\nPeople who already redeemed it keep the access it gave them - remove them from the access list if that is what you meant.",
                "Revoke", "Cancel", danger: true))
            return;
        await MutateAsync("Revoking the link...", ct => _sharing.RevokeShareLinkAsync(_packId, ct), "The share link no longer works.");
    }

    private async Task TransferAsync()
    {
        if ((_transferTarget.SelectedItem as ComboBoxItem)?.Tag is not PackCollaboratorEntry target) return;
        if (!await MainWindow.Current.ConfirmAsync("Hand This Instance Over",
                $"{target.Username} becomes the owner of '{_pack.Name}'.\n\n"
                + "Its files start counting against their storage, they decide who may see it from then on, and only they can delete it. You stay on the list with full access, but you cannot take it back on your own.",
                "Transfer", "Cancel", danger: true))
            return;
        await MutateAsync($"Handing it to {target.Username}...",
            ct => SharingApi.PostAsync($"packs/{_packId}/transfer", new TransferPackOwnershipRequest(target.UserId), ct),
            $"{target.Username} owns this instance now. You are still on it with full access.");
    }

    // ── upload and download ──

    private void OnPrimary()
    {
        if (_transferCts is not null)
        {
            _frame.Note("Stopping...");
            try { _transferCts.Cancel(); } catch (ObjectDisposedException) { }
            return;
        }
        if (!_pack.IsShared)
        {
            _applying = true;
            _publishBox.IsChecked = true;
            _applying = false;
            _ = PublishToggledAsync();
            return;
        }
        _ = UploadAsync();
    }

    private async Task UploadAsync()
    {
        if (_transferCts is not null) return;
        if (PackJobs.IsRunning(_packId))
        {
            _frame.Note("A transfer is already running for this instance - use Pause or Stop on it first.");
            return;
        }
        var cts = new CancellationTokenSource();
        _transferCts = cts;
        BeginTransferUi("Uploading the shared files.");
        try
        {
            App.State.PackAssets.MirrorToSharedFolder(_packId);
            var gameDir = App.State.Packs.GameDir(_packId);
            var rules = App.State.Rules.Load(App.State.Packs.PackRoot(_packId));
            var paths = await Task.Run(() => CollectSharedPaths(gameDir, rules), cts.Token);
            var baseVersion = App.State.Settings.PackSyncedVersion.TryGetValue(_packId, out var v) ? v : 0;
            var newVersion = await App.State.Packs.UploadSharedAsync(_packId, baseVersion, paths, TransferLog(), cts.Token);
            App.State.Settings.PackSyncedVersion[_packId] = newVersion;
            App.State.Settings.Save();
            HideConflict();
            _frame.Note($"Uploaded. Everyone with access gets {Plural(paths.Count, "file")} at version {newVersion:N0} the next time they open this instance.");
        }
        catch (ApiException ex) when (ex.Status == HttpStatusCode.Conflict)
        {
            AppLog.LogError("share.upload", ex);
            ShowConflict(ParseConflict(ex));
        }
        catch (OperationCanceledException)
        {
            ProgressHub.Clear(_packId);
            _frame.Note("Upload stopped - nothing on the server changed.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("share.upload", ex);
            _frame.Note("The upload did not finish - " + SharingHubService.Explain(ex));
        }
        finally
        {
            _transferCts = null;
            cts.Dispose();
            EndTransferUi();
            await LoadAsync();
        }
    }

    private async Task DownloadAsync()
    {
        if (_transferCts is not null) return;
        if (PackJobs.IsRunning(_packId))
        {
            _frame.Note("A transfer is already running for this instance - use Pause or Stop on it first.");
            return;
        }
        var job = PackJobs.Start(_packId, PackJobKind.Sync, _pack.Name);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(job.Token);
        _transferCts = cts;
        BeginTransferUi("Downloading the shared files.");
        try
        {
            var result = await App.State.Packs.DownloadSharedAsync(_packId, TransferLog(), cts.Token, job);
            HideConflict();
            var kept = result.KeptHere.Count + result.SwitchedHere.Count;
            _frame.Note(kept == 0
                ? "This instance now matches the shared copy."
                : $"Up to date. Your own changes to {kept:N0} files were kept.");
        }
        catch (OperationCanceledException)
        {
            var removed = job.RollbackCreatedFiles();
            ProgressHub.Clear(_packId);
            _frame.Note(removed > 0 ? $"Download stopped - the {removed} files it had added were removed." : "Download stopped.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("share.download", ex);
            _frame.Note("The download did not finish - " + SharingHubService.Explain(ex));
        }
        finally
        {
            PackJobs.Finish(job);
            _transferCts = null;
            cts.Dispose();
            EndTransferUi();
            await LoadAsync();
        }
    }

    private static List<string> CollectSharedPaths(string gameDir, List<PackRule> rules)
    {
        var result = new List<string>();
        if (!Directory.Exists(gameDir)) return result;
        foreach (var abs in Directory.EnumerateFiles(gameDir, "*", SearchOption.AllDirectories).OrderBy(s => s, StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(gameDir, abs).Replace('\\', '/');
            if (rel.StartsWith(".cloudlauncher/", StringComparison.OrdinalIgnoreCase)) { result.Add(rel); continue; }
            if (App.State.Rules.Match(rel, rules).IsAutoShared && !PrivateAssetPolicy.IsPrivate(rel, App.State.Settings))
                result.Add(rel);
        }
        return result;
    }

    private IProgress<string> TransferLog() => new Progress<string>(line =>
    {
        _frame.Note(line);
        _log.Text += line + Environment.NewLine;
        _log.CaretIndex = _log.Text.Length;
    });

    private void BeginTransferUi(string what)
    {
        _log.Text = "";
        _logExpander.IsVisible = true;
        _frame.Busy(what, stoppable: false);
        UpdatePrimaryButton();
        ApplyGates();
    }

    private void EndTransferUi()
    {
        UpdatePrimaryButton();
        ApplyGates();
    }

    private static ManifestConflict? ParseConflict(ApiException ex)
    {
        var brace = ex.Message.IndexOf('{');
        if (brace < 0) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<ManifestConflict>(ex.Message[brace..], new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)); }
        catch { return null; }
    }

    private void ShowConflict(ManifestConflict? conflict)
    {
        _conflictList.Children.Clear();
        if (conflict is null)
        {
            _conflictSummary.Text = "Somebody uploaded to this instance after you last synced, so the server refused your upload rather than overwriting their work. It did not say which files differ. Download the shared copy, then upload again.";
            _conflictMore.IsVisible = false;
            _conflictAdvice.Text = "Nothing was uploaded and nothing on the server changed.";
            _conflictPanel.IsVisible = true;
            return;
        }
        var who = conflict.LastUploadedByUsername is { Length: > 0 } name
            ? $"{name} uploaded {Ago(conflict.LastUploadedAt ?? conflict.ServerUpdatedAt)}"
            : $"somebody uploaded {Ago(conflict.ServerUpdatedAt)}";
        _conflictSummary.Text = $"{who}, taking it to version {conflict.CurrentVersion:N0}; you were working from {conflict.BaseVersion:N0}. Nothing was uploaded and nothing on the server changed. {conflict.TotalDifferences:N0} paths differ between the shared copy and what you were sending.";
        foreach (var p in conflict.Paths.Take(ConflictRowCap))
            _conflictList.Children.Add(FileRow(p.RelativePath, p.Change switch
            {
                ManifestConflictChange.OnlyOnServer => "only on the server",
                ManifestConflictChange.OnlyInUpload => "only in your copy",
                _ => "different contents"
            }));
        _conflictMore.Text = $"...and {Math.Max(0, conflict.TotalDifferences - ConflictRowCap):N0} more.";
        _conflictMore.IsVisible = conflict.TotalDifferences > ConflictRowCap || conflict.PathsTruncated;
        var overwrite = conflict.Paths.Count(p => p.Change == ManifestConflictChange.HashDiffers);
        _conflictAdvice.Text = overwrite > 0
            ? $"Downloading keeps your changes to files nobody else changed. Of the {overwrite} files marked 'different contents', one that also changed on the server takes the server's copy: if you changed it on purpose, copy it somewhere else first - the launcher does not keep a backup of a file a sync replaces."
            : "Downloading is safe here: none of the differing files exists on both sides with different contents.";
        _conflictPanel.IsVisible = true;
    }

    private void HideConflict() => _conflictPanel.IsVisible = false;

    private async Task ResolveConflictAsync()
    {
        await DownloadAsync();
        if (_conflictPanel.IsVisible && _transferCts is null)
            _frame.Note("Downloaded. Check the files you had changed, then press Upload Changes again.");
    }

    private async Task MutateAsync(string busy, Func<CancellationToken, Task> work, string done, Action? undo = null)
    {
        if (_busy) { _frame.Note("One change at a time - wait for the last one to finish."); undo?.Invoke(); return; }
        _busy = true;
        _frame.Busy(busy);
        var cts = new CancellationTokenSource();
        try
        {
            await work(cts.Token);
            _busy = false;
            await LoadAsync();
            _frame.Note(done);
        }
        catch (Exception ex)
        {
            AppLog.LogError("share", ex);
            undo?.Invoke();
            _busy = false;
            _frame.Ready(SharingHubService.Explain(ex));
        }
        finally
        {
            _busy = false;
            cts.Dispose();
        }
    }

    private static string Ago(DateTimeOffset when) => TimeFormat.Ago(when) ?? TimeFormat.Date(when);
}
