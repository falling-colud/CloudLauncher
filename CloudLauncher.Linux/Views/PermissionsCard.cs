using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>What the permissions card edits: who may do what with one hosted thing or one instance.
/// The Windows launcher's PermissionTarget.</summary>
public sealed record PermissionTarget(
    string DisplayName,
    Guid Id,
    IReadOnlyList<PackCollaboratorEntry> Collaborators,
    IReadOnlyList<PackTeamEntry> Teams,
    Func<string, PackPermissions, Task<PackCollaboratorEntry>> AddCollaboratorAsync,
    Func<Guid, PackPermissions, Task> UpdateCollaboratorAsync,
    Func<Guid, Task> RemoveCollaboratorAsync,
    Func<Guid, PackPermissions, Task<PackTeamEntry>> AddTeamAsync,
    Func<Guid, PackPermissions, Task> UpdateTeamAsync,
    Func<Guid, Task> RemoveTeamAsync);

/// <summary>
/// The permissions card: who can see, download from, or upload to one item, with a tick box per right
/// that saves as it is ticked. Used for hosted mods, worlds and resource packs, and for an instance's
/// people. The Windows launcher's PermissionsDialog.
/// </summary>
public sealed class PermissionsCard : Border
{
    private static readonly (string Label, PackPermissions Value)[] Choices =
    [
        ("Can view", PackPermissions.View),
        ("Can view and download", PackPermissions.ReadOnly),
        ("Can upload changes", PackPermissions.Contributor),
        ("Can manage sharing", PackPermissions.Full)
    ];

    private sealed class PermRow
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = "";
        public bool IsTeam { get; init; }
        public int MemberCount { get; set; }
        public PackPermissions Saved { get; set; }
    }

    private readonly PermissionTarget _target;
    private readonly TaskCompletionSource<bool> _done = new();
    private readonly List<PermRow> _people = [];
    private readonly List<PermRow> _teamRows = [];
    private readonly StackPanel _peopleList = new();
    private readonly StackPanel _teamList = new();
    private readonly TextBlock _peopleEmpty = Text("Nobody else has been given access yet.", "muted");
    private readonly TextBlock _teamsEmpty = Text("No team has been given access yet.", "muted");
    private readonly TextBox _newPerson = new() { Watermark = "Username", MinWidth = 180 };
    private readonly ComboBox _newPersonPerm = new() { MinWidth = 190 };
    private readonly WrapPanel _suggestions = new() { IsVisible = false, Margin = new Thickness(0, 6, 0, 0) };
    private readonly ComboBox _teamBox = new() { MinWidth = 180 };
    private readonly ComboBox _newTeamPerm = new() { MinWidth = 190 };
    private readonly TextBlock _status = Text("", "caption", wrap: true);
    private readonly Border _offlineNote;
    private readonly TextBlock _offlineText = Text("", "caption", wrap: true);
    private readonly List<Control> _gated = [];
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly SharingHubService _search = new();
    private List<TeamSummary> _availableTeams = [];
    private DispatcherTimer? _suggestTimer;
    private CancellationTokenSource? _suggestCts;

    private PermissionsCard(PermissionTarget target)
    {
        _target = target;
        Width = 680;
        MaxHeight = 700;
        Classes.Add("dialog");

        foreach (var (label, _) in Choices)
        {
            _newPersonPerm.Items.Add(new ComboBoxItem { Content = label });
            _newTeamPerm.Items.Add(new ComboBoxItem { Content = label });
        }
        _newPersonPerm.SelectedIndex = 1;
        _newTeamPerm.SelectedIndex = 1;

        foreach (var c in target.Collaborators)
            _people.Add(new PermRow { Id = c.UserId, Name = c.Username, Saved = c.Permissions });
        foreach (var t in target.Teams)
            _teamRows.Add(new PermRow { Id = t.TeamId, Name = t.TeamName, IsTeam = true, MemberCount = t.MemberCount, Saved = t.Permissions });

        _offlineNote = new Border { IsVisible = false, Padding = new Thickness(12, 8), Margin = new Thickness(0, 10, 0, 0), Child = _offlineText };
        _offlineNote.Classes.Add("well");

        var addPerson = Btn("Add", "primary", () => _ = AddPersonAsync(), "Grants this person the access chosen on the left");
        _newPerson.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = AddPersonAsync(); } };
        _newPerson.TextChanged += (_, _) => OnPersonTextChanged();
        var addTeam = Btn("Add", "primary", () => _ = AddTeamAsync(), "Grants every member of the chosen team this access");
        _gated.AddRange([_newPerson, _newPersonPerm, addPerson, _teamBox, _newTeamPerm, addTeam]);

        var addRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0),
            Children = { Text("Add by username", "caption"), _newPerson, _newPersonPerm, addPerson }
        };
        var teamAddRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0),
            Children = { Text("Grant team access", "caption"), _teamBox, _newTeamPerm, addTeam }
        };

        var body = new StackPanel
        {
            Margin = new Thickness(0, 12, 8, 0),
            Children =
            {
                Text("Collaborators", "h3"), HeaderRow("Username"), _peopleList, _peopleEmpty, addRow, _suggestions,
                Pad(Text("Teams", "h3"), 18), HeaderRow("Team"), _teamList, _teamsEmpty, teamAddRow
            }
        };
        var close = Btn("Close", "ghost", () => _done.TrySetResult(true));
        var bottom = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(close);
        bottom.Children.Add(_status);

        Child = new StackPanel
        {
            Children =
            {
                Text($"{Capitalise(target.DisplayName)} Permissions", "h2", wrap: true),
                Text("Control who can see, download from, or upload to this item. Every change is saved as you make it.", "muted", wrap: true),
                _offlineNote,
                new ScrollViewer { MaxHeight = 480, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = body },
                bottom
            }
        };

        RebuildLists();
        AttachedToVisualTree += async (_, _) =>
        {
            App.State.ConnectivityChanged -= ApplyConnectivity;
            App.State.ConnectivityChanged += ApplyConnectivity;
            ApplyConnectivity();
            if (!App.State.IsOffline) await LoadTeamsAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            App.State.ConnectivityChanged -= ApplyConnectivity;
            _suggestTimer?.Stop();
            try { _suggestCts?.Cancel(); } catch (ObjectDisposedException) { }
        };
    }

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static Control Pad(Control c, double top)
    {
        c.Margin = new Thickness(0, top, 0, 0);
        return c;
    }

    private static Control HeaderRow(string first)
    {
        var g = new Grid { Margin = new Thickness(0, 8, 0, 2), ColumnDefinitions = new ColumnDefinitions("*,70,90,70,70,90") };
        g.Children.Add(Text(first, "caption"));
        var i = 1;
        foreach (var h in new[] { "View", "Download", "Upload", "Manage" })
        {
            var t = Text(h, "caption");
            t.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(t, i++);
            g.Children.Add(t);
        }
        return g;
    }

    // ── entry points ──

    public static PermissionTarget ForInstance(PackDetail pack) => new(
        "instance", pack.Id, pack.Collaborators, pack.Teams,
        (username, p) => App.State.Api.AddCollaboratorAsync(pack.Id, new AddCollaboratorRequest(username, p)),
        (userId, p) => App.State.Api.UpdateCollaboratorAsync(pack.Id, userId, new UpdateCollaboratorRequest(p)),
        userId => App.State.Api.RemoveCollaboratorAsync(pack.Id, userId),
        (teamId, p) => App.State.Api.AddPackTeamAsync(pack.Id, new AddPackTeamRequest(teamId, p)),
        (teamId, p) => App.State.Api.UpdatePackTeamAsync(pack.Id, teamId, new UpdatePackTeamRequest(p)),
        teamId => App.State.Api.RemovePackTeamAsync(pack.Id, teamId));

    public static PermissionTarget ForMod(HostedModDetail mod) => new(
        "mod", mod.Id, mod.Collaborators, mod.Teams,
        (username, p) => App.State.Api.AddModCollaboratorAsync(mod.Id, new AddCollaboratorRequest(username, p)),
        (userId, p) => App.State.Api.UpdateModCollaboratorAsync(mod.Id, userId, new UpdateCollaboratorRequest(p)),
        userId => App.State.Api.RemoveModCollaboratorAsync(mod.Id, userId),
        (teamId, p) => App.State.Api.AddModTeamAsync(mod.Id, new AddPackTeamRequest(teamId, p)),
        (teamId, p) => App.State.Api.UpdateModTeamAsync(mod.Id, teamId, new UpdatePackTeamRequest(p)),
        teamId => App.State.Api.RemoveModTeamAsync(mod.Id, teamId));

    public static PermissionTarget ForWorld(SharedWorldDetail world) => new(
        "world", world.Id, world.Collaborators, world.Teams,
        (username, p) => App.State.Api.AddSharedWorldCollaboratorAsync(world.Id, new AddCollaboratorRequest(username, p)),
        (userId, p) => App.State.Api.UpdateSharedWorldCollaboratorAsync(world.Id, userId, new UpdateCollaboratorRequest(p)),
        userId => App.State.Api.RemoveSharedWorldCollaboratorAsync(world.Id, userId),
        (teamId, p) => App.State.Api.AddSharedWorldTeamAsync(world.Id, new AddPackTeamRequest(teamId, p)),
        (teamId, p) => App.State.Api.UpdateSharedWorldTeamAsync(world.Id, teamId, new UpdatePackTeamRequest(p)),
        teamId => App.State.Api.RemoveSharedWorldTeamAsync(world.Id, teamId));

    public static PermissionTarget ForResourcePack(HostedResourcePackDetail rp) => new(
        "resource pack", rp.Id, rp.Collaborators, rp.Teams,
        (username, p) => App.State.Api.AddResourcePackCollaboratorAsync(rp.Id, new AddCollaboratorRequest(username, p)),
        (userId, p) => App.State.Api.UpdateResourcePackCollaboratorAsync(rp.Id, userId, new UpdateCollaboratorRequest(p)),
        userId => App.State.Api.RemoveResourcePackCollaboratorAsync(rp.Id, userId),
        (teamId, p) => App.State.Api.AddResourcePackTeamAsync(rp.Id, new AddPackTeamRequest(teamId, p)),
        (teamId, p) => App.State.Api.UpdateResourcePackTeamAsync(rp.Id, teamId, new UpdatePackTeamRequest(p)),
        teamId => App.State.Api.RemoveResourcePackTeamAsync(rp.Id, teamId));

    /// <summary>Shows the card until it is closed.</summary>
    public static async Task ShowAsync(PermissionTarget target)
    {
        var card = new PermissionsCard(target);
        await MainWindow.Current.ShowCardAsync(card, card._done.Task, () => card._done.TrySetResult(true));
    }

    // ── offline ──

    private void ApplyConnectivity()
    {
        var offline = App.State.IsOffline;
        var why = OfflineTip(App.State.OfflineReason).Replace("and sharing changes have to reach it.", "so permissions can be read here but not changed.");
        _offlineText.Text = why + " The rows below are the last answer the server gave.";
        _offlineNote.IsVisible = offline;
        foreach (var c in _gated) c.IsEnabled = !offline;
        RebuildLists();
        if (offline) _suggestions.IsVisible = false;
        else if (_availableTeams.Count == 0) _ = LoadTeamsAsync();
    }

    // ── rows ──

    private void RebuildLists()
    {
        _peopleList.Children.Clear();
        foreach (var r in _people) _peopleList.Children.Add(BuildRow(r));
        _peopleEmpty.IsVisible = _people.Count == 0;
        _teamList.Children.Clear();
        foreach (var r in _teamRows) _teamList.Children.Add(BuildRow(r));
        _teamsEmpty.IsVisible = _teamRows.Count == 0;
    }

    private Control BuildRow(PermRow row)
    {
        var offline = App.State.IsOffline;
        var grid = new Grid { Margin = new Thickness(0, 3), ColumnDefinitions = new ColumnDefinitions("*,70,90,70,70,90") };
        var name = row.IsTeam && row.MemberCount > 0 ? $"{row.Name}  ·  {Plural(row.MemberCount, "member")}" : row.Name;
        grid.Children.Add(Text(name, null, trim: true));

        var flags = new[] { PackPermissions.View, PackPermissions.Download, PackPermissions.UploadShared, PackPermissions.ManageCollaborators };
        var boxes = new List<CheckBox>();
        for (var i = 0; i < flags.Length; i++)
        {
            var flag = flags[i];
            var box = new CheckBox { IsChecked = row.Saved.HasFlag(flag), HorizontalAlignment = HorizontalAlignment.Center, IsEnabled = !offline };
            Grid.SetColumn(box, i + 1);
            grid.Children.Add(box);
            boxes.Add(box);
        }
        foreach (var box in boxes)
            box.IsCheckedChanged += (_, _) => _ = OnEditedAsync(row, boxes, flags);

        var remove = Btn("Remove", "danger", () => _ = RemoveAsync(row),
            row.IsTeam ? "Revokes access for every member of this team" : "Revokes this person's access completely");
        remove.IsEnabled = !offline;
        Grid.SetColumn(remove, 5);
        remove.HorizontalAlignment = HorizontalAlignment.Right;
        grid.Children.Add(remove);
        return grid;
    }

    private bool _revert;

    private async Task OnEditedAsync(PermRow row, List<CheckBox> boxes, PackPermissions[] flags)
    {
        if (_revert) return;
        var wanted = PackPermissions.None;
        for (var i = 0; i < flags.Length; i++)
            if (boxes[i].IsChecked == true) wanted |= flags[i];
        if (wanted == row.Saved) return;

        // A grant without View gives no usable access, and the server refuses it.
        if (!wanted.HasFlag(PackPermissions.View))
        {
            Fail($"{row.Name} needs at least View to have any access. To take their access away, use Remove instead.");
            Revert(row, boxes, flags);
            return;
        }
        await _saveGate.WaitAsync();
        try
        {
            if (row.IsTeam) await _target.UpdateTeamAsync(row.Id, wanted);
            else await _target.UpdateCollaboratorAsync(row.Id, wanted);
            row.Saved = wanted;
            Okay($"{row.Name} can {Describe(wanted)}.");
        }
        catch (Exception ex)
        {
            Revert(row, boxes, flags);
            Report(ex, row.Name);
        }
        finally { _saveGate.Release(); }
    }

    private void Revert(PermRow row, List<CheckBox> boxes, PackPermissions[] flags)
    {
        _revert = true;
        try
        {
            for (var i = 0; i < flags.Length; i++) boxes[i].IsChecked = row.Saved.HasFlag(flags[i]);
        }
        finally { _revert = false; }
    }

    // ── people ──

    private void OnPersonTextChanged()
    {
        if (_suggestTimer is null)
        {
            _suggestTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _suggestTimer.Tick += (_, _) => { _suggestTimer.Stop(); _ = SuggestAsync((_newPerson.Text ?? "").Trim()); };
        }
        _suggestTimer.Stop();
        if ((_newPerson.Text ?? "").Trim().Length < 2)
        {
            _suggestions.IsVisible = false;
            return;
        }
        _suggestTimer.Start();
    }

    private async Task SuggestAsync(string query)
    {
        if (query.Length < 2 || App.State.IsOffline) return;
        try { _suggestCts?.Cancel(); } catch (ObjectDisposedException) { }
        var cts = new CancellationTokenSource();
        _suggestCts = cts;
        try
        {
            var users = await _search.SearchUsersAsync(query, cts.Token);
            if (cts.IsCancellationRequested) return;
            var already = new HashSet<string>(_people.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
            var matches = users
                .Where(u => !already.Contains(u.Username))
                .Where(u => !string.Equals(u.Username, query, StringComparison.OrdinalIgnoreCase))
                .Take(8).ToList();
            _suggestions.Children.Clear();
            foreach (var u in matches)
            {
                var name = u.Username;
                var b = Btn(name, null, () =>
                {
                    _newPerson.Text = name;
                    _newPerson.CaretIndex = name.Length;
                    _suggestions.IsVisible = false;
                    _newPerson.Focus();
                }, "Put this name in the box");
                b.Margin = new Thickness(0, 0, 6, 4);
                _suggestions.Children.Add(b);
            }
            _suggestions.IsVisible = matches.Count > 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // A failed lookup must not stop somebody typing a name they already know.
            AppLog.LogError("permissions.usersearch", ex);
            _suggestions.IsVisible = false;
        }
    }

    private async Task AddPersonAsync()
    {
        var name = (_newPerson.Text ?? "").Trim();
        if (name.Length == 0) return;
        if (_people.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            Fail($"{name} already has access - change the tick boxes on their row instead.");
            return;
        }
        var permissions = Choices[Math.Max(0, _newPersonPerm.SelectedIndex)].Value;
        try
        {
            var added = await _target.AddCollaboratorAsync(name, permissions);
            _people.Add(new PermRow { Id = added.UserId, Name = added.Username, Saved = added.Permissions });
            _newPerson.Text = "";
            RebuildLists();
            Okay($"{added.Username} can now {Describe(added.Permissions)}.");
        }
        catch (Exception ex) { Report(ex, "Could not add " + name); }
    }

    private async Task RemoveAsync(PermRow row)
    {
        if (row.IsTeam)
        {
            var members = _availableTeams.FirstOrDefault(t => t.Id == row.Id)?.MemberCount ?? row.MemberCount;
            var who = members > 0
                ? $"All {Plural(members, "member")} of {row.Name} lose access"
                : $"Every member of {row.Name} loses access";
            if (!await MainWindow.Current.ConfirmAsync("Remove Team Access",
                    $"{who} to this {_target.DisplayName}.\n\nAnyone who was also added individually keeps that access.",
                    "Remove", "Cancel", danger: true))
                return;
            try
            {
                await _target.RemoveTeamAsync(row.Id);
                _teamRows.Remove(row);
                RebuildLists();
                await LoadTeamsAsync();
                Okay($"Removed {row.Name}.");
            }
            catch (Exception ex) { Report(ex, $"Could not remove {row.Name}"); }
            return;
        }
        if (!await MainWindow.Current.ConfirmAsync("Remove Collaborator",
                $"Remove {row.Name}'s access to this {_target.DisplayName}?\n\nThey will no longer be able to see or download it.",
                "Remove", "Cancel", danger: true))
            return;
        try
        {
            await _target.RemoveCollaboratorAsync(row.Id);
            _people.Remove(row);
            RebuildLists();
            Okay($"Removed {row.Name}.");
        }
        catch (Exception ex) { Report(ex, "Could not remove " + row.Name); }
    }

    // ── teams ──

    private async Task LoadTeamsAsync()
    {
        try
        {
            _availableTeams = await App.State.Api.ListTeamsAsync();
            foreach (var row in _teamRows)
                if (_availableTeams.FirstOrDefault(t => t.Id == row.Id) is { } known && known.MemberCount > 0)
                    row.MemberCount = known.MemberCount;
            var taken = new HashSet<Guid>(_teamRows.Select(t => t.Id));
            _teamBox.Items.Clear();
            foreach (var t in _availableTeams.Where(t => !taken.Contains(t.Id)))
                _teamBox.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t });
            if (_teamBox.Items.Count > 0) _teamBox.SelectedIndex = 0;
            RebuildLists();
        }
        catch (Exception ex) { Report(ex, "Could not list your teams"); }
    }

    private async Task AddTeamAsync()
    {
        if ((_teamBox.SelectedItem as ComboBoxItem)?.Tag is not TeamSummary t)
        {
            Fail("Choose a team first.");
            return;
        }
        var permissions = Choices[Math.Max(0, _newTeamPerm.SelectedIndex)].Value;
        try
        {
            var added = await _target.AddTeamAsync(t.Id, permissions);
            _teamRows.Add(new PermRow { Id = added.TeamId, Name = added.TeamName, IsTeam = true, Saved = added.Permissions, MemberCount = added.MemberCount > 0 ? added.MemberCount : t.MemberCount });
            await LoadTeamsAsync();
            Okay($"{added.TeamName} ({Plural(t.MemberCount, "member")}) can now {Describe(added.Permissions)}.");
        }
        catch (Exception ex) { Report(ex, $"Could not share with {t.Name}"); }
    }

    // ── status ──

    private void Okay(string message)
    {
        _status.Text = message;
        _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable("TextSecondaryBrush"));
    }

    private void Fail(string message)
    {
        _status.Text = message;
        _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable("DangerBrush"));
    }

    private void Report(Exception ex, string? what)
    {
        AppLog.LogError("permissions", ex);
        var sentence = SharingHubService.Explain(ex);
        Fail(what is { Length: > 0 } w ? $"{w}: {sentence}" : sentence);
    }

    internal static string Describe(PackPermissions p)
    {
        var parts = new List<string>();
        if (p.HasFlag(PackPermissions.View)) parts.Add("view");
        if (p.HasFlag(PackPermissions.Download)) parts.Add("download");
        if (p.HasFlag(PackPermissions.UploadShared)) parts.Add("upload");
        if (p.HasFlag(PackPermissions.ManageCollaborators)) parts.Add("manage sharing");
        return parts.Count == 0 ? "do nothing" : string.Join(", ", parts);
    }
}
