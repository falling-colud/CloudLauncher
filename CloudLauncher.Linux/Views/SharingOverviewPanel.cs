using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>
/// The sharing page's Overview tab: everything shared, both ways (your instances, mods, worlds,
/// resource packs and shader packs that others can reach, and theirs you have been let into), in one
/// list, with pending invitations in either direction on top. The Windows launcher's
/// SharingOverviewPanel.
/// </summary>
/// <remarks>A reload rebinds the rows already known (<see cref="Canonicalise"/>) so instances keep their
/// sync pill while it is recomputed. Sync pills are filled in after the rows are drawn, since each
/// needs a manifest read and a folder walk. Offline, rows come from the cache and every action is
/// disabled with the reason in its tooltip.</remarks>
public sealed class SharingOverviewPanel : UserControl, ISharingHubTab
{
    private const int SyncBudget = 40;

    private enum Direction { Both, Mine, Theirs }

    private enum KindFilter
    {
        Everything, Instances, Mods, Worlds, ResourcePacks, ShaderPacks, ConfigsAndScripts, DataPacks
    }

    private readonly SharingHubService _sharing;
    private readonly PanelFrame _frame;
    private readonly ComboBox _directionBox = Combo("Everything shared", "Shared by you", "Shared with you");
    private readonly ComboBox _kindBox = Combo("Every kind", "Instances", "Mods", "Worlds", "Resource packs",
        "Shader packs", "Configs & scripts", "Data packs");
    private readonly TextBlock _sub = Text("", "caption", trim: true);
    private readonly TextBox _search = Search("Search what's shared");
    private readonly StackPanel _invites = new();
    private readonly Border _invitesCard;
    private readonly StackPanel _incomingList = new();
    private readonly StackPanel _outgoingList = new() { IsVisible = false };
    private readonly TextBlock _incomingHeader = Text("Waiting for you", "caption");
    private readonly Button _outgoingHeader;
    private readonly TextBlock _outgoingCaret = Glyph("", 10);
    private readonly TextBlock _outgoingText = Text("", "caption");
    private readonly TextBlock _invitesCount;
    private readonly StackPanel _rowList = new();
    private readonly TextBlock _listNote = Text("", "muted", wrap: true);
    private readonly Border _listCard;

    private readonly Dictionary<(SharedFamily, Guid), SharingRow> _canonical = new();
    private CancellationTokenSource? _work;
    private SharingSnapshot? _snapshot;
    private bool _outgoingOpen;
    private bool _loaded;

    public SharingOverviewPanel(SharingHubService sharing)
    {
        _sharing = sharing;

        var filters = new Grid { Margin = new Thickness(0, 12, 0, 10), ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
        _directionBox.Width = 180;
        _kindBox.Width = 180;
        _directionBox.Margin = new Thickness(0, 0, 8, 0);
        ToolTip.SetTip(_directionBox, "Things you share, things shared with you, or both");
        ToolTip.SetTip(_kindBox, "Which kind of thing to list");
        _sub.Margin = new Thickness(14, 0, 12, 0);
        Grid.SetColumn(_kindBox, 1);
        Grid.SetColumn(_sub, 2);
        Grid.SetColumn(_search, 3);
        filters.Children.Add(_directionBox);
        filters.Children.Add(_kindBox);
        filters.Children.Add(_sub);
        filters.Children.Add(_search);
        _directionBox.SelectionChanged += (_, _) => Render();
        _kindBox.SelectionChanged += (_, _) => Render();
        _search.TextChanged += (_, _) => Render();
        ToolTip.SetTip(_search, "Search by name, person or kind");

        // invitations card
        _outgoingHeader = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            IsVisible = false,
            Margin = new Thickness(-2, 8, 0, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { _outgoingCaret, _outgoingText }
            }
        };
        _outgoingHeader.Classes.Add("link");
        ToolTip.SetTip(_outgoingHeader, "Show or hide the invitations and links you have sent");
        _outgoingHeader.Click += (_, _) =>
        {
            _outgoingOpen = !_outgoingOpen;
            if (_snapshot is { } snap) RenderInvitations(snap);
        };
        _incomingHeader.IsVisible = false;
        _incomingHeader.Margin = new Thickness(0, 4, 0, 0);
        _incomingHeader.FontWeight = Avalonia.Media.FontWeight.SemiBold;
        var title = SectionTitle("Invitations", out _invitesCount);
        _invites.Children.Add(title);
        _invites.Children.Add(_incomingHeader);
        _invites.Children.Add(_incomingList);
        _invites.Children.Add(_outgoingHeader);
        _invites.Children.Add(_outgoingList);
        _invitesCard = Card(_invites);
        _invitesCard.Margin = new Thickness(0, 0, 0, 14);
        _invitesCard.IsVisible = false;

        _listNote.Margin = new Thickness(16, 14);
        _listNote.IsVisible = false;
        _listCard = Card(new StackPanel { Children = { _rowList, _listNote } }, new Thickness(0));

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = new StackPanel { Margin = new Thickness(0, 0, 10, 0), Children = { _invitesCard, _listCard } }
        };
        _frame = new PanelFrame(scroll);
        _frame.RetryRequested += () => _ = LoadAsync(force: true);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(_frame, 1);
        root.Children.Add(filters);
        root.Children.Add(_frame);
        Content = root;

        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += (_, _) =>
        {
            App.State.ConnectivityChanged -= OnConnectivityChanged;
            _work?.Cancel();
        };
    }

    // ── loading ──

    private async void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        App.State.ConnectivityChanged -= OnConnectivityChanged;
        App.State.ConnectivityChanged += OnConnectivityChanged;
        if (!_loaded) await LoadAsync(force: false);
    }

    private void OnConnectivityChanged() => Render();

    private bool CanAct => !App.State.IsOffline;

    private string? ActionTip => App.State.IsOffline ? OfflineTip(App.State.OfflineReason) : null;

    public Task RefreshAsync() => LoadAsync(force: true);

    public Task ReopenAsync() => LoadAsync(force: true, quiet: true);

    public async Task LoadAsync(bool force, bool quiet = false)
    {
        _work?.Cancel();
        _work = new CancellationTokenSource();
        var ct = _work.Token;
        _loaded = true;

        if (!App.State.Settings.IsLoggedIn)
        {
            _frame.Empty("Sign in to share", "Sharing lives on the server, so it has to know who you are. Sign in from the Account page and what you share, and what is shared with you, shows up here.", "");
            return;
        }

        if (_snapshot is null || !quiet) _frame.Loading("Reading what you share and what is shared with you.");
        else _frame.Busy();
        try
        {
            var snap = await _sharing.LoadAsync(force, ct);
            if (ct.IsCancellationRequested) return;
            _snapshot = Canonicalise(snap);
            Render();
            await ApplySyncStatesAsync(ct);
        }
        catch (OperationCanceledException) { }
        catch (OfflineException ex)
        {
            var age = SharingHubCache.AgeInWords();
            _frame.Offline("Showing what you last saw",
                $"The server is not answering ({ex.Reason ?? "the server is unreachable"}). Sharing lives on the server, so this is a read-only picture and nothing here can be changed until it answers."
                + (age is null ? "" : $" Last read {age}."));
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.overview", ex);
            _frame.Error("Could not read your sharing", SharingHubService.Explain(ex));
        }
    }

    /// <summary>Swaps each fresh row for the object already standing for that thing, rebound to the
    /// fresh values, and forgets things that are no longer shared.</summary>
    private SharingSnapshot Canonicalise(SharingSnapshot snap)
    {
        SharingRow Take(SharingRow fresh)
        {
            var key = (fresh.Family, fresh.Id);
            if (_canonical.TryGetValue(key, out var existing) && !ReferenceEquals(existing, fresh))
            {
                existing.Rebind(fresh);
                return existing;
            }
            _canonical[key] = fresh;
            return fresh;
        }

        snap.SharedByMe = snap.SharedByMe.Select(Take).ToList();
        snap.SharedWithMe = snap.SharedWithMe.Select(Take).ToList();
        var live = snap.SharedByMe.Concat(snap.SharedWithMe).Select(r => (r.Family, r.Id)).ToHashSet();
        foreach (var gone in _canonical.Keys.Where(k => !live.Contains(k)).ToList())
            _canonical.Remove(gone);
        return snap;
    }

    // ── rendering ──

    private Direction CurrentDirection => (Direction)Math.Max(0, _directionBox.SelectedIndex);
    private KindFilter CurrentKind => (KindFilter)Math.Max(0, _kindBox.SelectedIndex);

    private void Render()
    {
        if (_snapshot is not { } snap) return;

        RenderInvitations(snap);

        var direction = CurrentDirection;
        var kind = CurrentKind;
        var query = (_search.Text ?? "").Trim();
        IEnumerable<SharingRow> rows = direction switch
        {
            Direction.Mine => snap.SharedByMe,
            Direction.Theirs => snap.SharedWithMe,
            _ => snap.SharedByMe.Concat(snap.SharedWithMe)
        };
        var all = rows.ToList();
        var visible = all
            .Where(r => Matches(r, kind))
            .Where(r => query.Length == 0 || Matches(r, query))
            .OrderByDescending(r => r.UpdatedAt)
            .ToList();

        _rowList.Children.Clear();
        foreach (var row in visible) _rowList.Children.Add(BuildRow(row));

        var total = snap.SharedByMe.Count + snap.SharedWithMe.Count;
        var invitations = snap.Incoming.Count + snap.Outgoing.Count;
        var filtered = visible.Count < all.Count || direction != Direction.Both;

        _listCard.IsVisible = visible.Count > 0 || invitations > 0;
        var noteText = visible.Count > 0 ? null
            : total == 0
                ? "Nothing is shared yet. Share an instance with Share above, or host a mod, world, resource pack or shader pack from its own page."
                : "Nothing here matches the filters above.";
        _listNote.Text = noteText ?? "";
        _listNote.IsVisible = noteText is not null;

        _sub.Text = ComposeCount(snap, visible.Count, filtered);

        if (visible.Count == 0 && invitations == 0)
        {
            if (total == 0)
                _frame.Empty("Nothing is shared yet",
                    "Share an instance with Share above, or host a mod, world, resource pack or shader pack from its own page and add people to it. Whatever somebody shares with you shows up here too.");
            else
                _frame.Empty("Nothing matched", "Everything is still there - the search or the two filters above are hiding it.", "");
            return;
        }
        var note = ComposeNote(snap);
        if (snap.FromCache && visible.Count + invitations > 0)
            note = (note is { Length: > 0 } n ? n + " " : "") + "Read-only until the server answers.";
        _frame.Ready(note);
    }

    private void RenderInvitations(SharingSnapshot snap)
    {
        _incomingList.Children.Clear();
        foreach (var i in snap.Incoming) _incomingList.Children.Add(BuildIncoming(i));
        _outgoingList.Children.Clear();
        foreach (var i in snap.Outgoing) _outgoingList.Children.Add(BuildOutgoing(i));

        _incomingHeader.IsVisible = snap.Incoming.Count > 0;
        _outgoingHeader.IsVisible = snap.Outgoing.Count > 0;
        _outgoingText.Text = $"Sent by you ({snap.Outgoing.Count:N0})";
        _outgoingList.IsVisible = _outgoingOpen && snap.Outgoing.Count > 0;
        _outgoingCaret.Text = _outgoingOpen ? "" : "";
        _invitesCard.IsVisible = snap.Incoming.Count + snap.Outgoing.Count > 0 || snap.Invites.Unsupported;
        _invitesCount.Text = snap.Invites.Ok
            ? $"{snap.Incoming.Count} waiting · {snap.Outgoing.Count} sent"
            : snap.Invites.Problem ?? "";
    }

    private static bool Matches(SharingRow row, KindFilter kind) => kind switch
    {
        KindFilter.Instances => row.Family == SharedFamily.Instance,
        KindFilter.Mods => row.Family == SharedFamily.Mod,
        KindFilter.Worlds => row.Family == SharedFamily.World,
        KindFilter.ResourcePacks => row.Family == SharedFamily.ResourcePack,
        KindFilter.ShaderPacks => row.Family == SharedFamily.Bundle && row.BundleKind == BundleKind.ShaderPack,
        KindFilter.ConfigsAndScripts => row.Family == SharedFamily.Bundle
                                        && row.BundleKind is BundleKind.ConfigBundle or BundleKind.KubeJsBundle,
        KindFilter.DataPacks => row.Family == SharedFamily.Bundle && row.BundleKind == BundleKind.DataPack,
        _ => true
    };

    private static bool Matches(SharingRow row, string query) =>
        row.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || row.OwnerUsername.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || row.Kind.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || row.GrantLabel.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || row.Access.Any(a => a.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase));

    private static string ComposeCount(SharingSnapshot snap, int shown, bool filtered)
    {
        var bits = new List<string>();
        if (filtered) bits.Add($"{shown:N0} shown");
        bits.Add($"{snap.SharedByMe.Count:N0} shared by you");
        bits.Add($"{snap.SharedWithMe.Count:N0} with you");
        if (snap.Incoming.Count > 0) bits.Add($"{snap.Incoming.Count:N0} waiting on you");
        return string.Join(" · ", bits);
    }

    private static string? ComposeNote(SharingSnapshot snap)
    {
        var bits = new List<string>();
        if (snap.FromCache)
            bits.Add("Last known picture" + (SharingHubCache.AgeInWords() is { } age ? $" from {age}" : "") + ".");
        var problems = snap.Problems;
        foreach (var problem in problems.Take(2))
            bits.Add(char.ToUpperInvariant(problem[0]) + problem[1..] + ".");
        if (problems.Count > 2) bits.Add($"{problems.Count - 2} more part(s) could not be read.");
        return bits.Count == 0 ? null : string.Join(" ", bits);
    }

    // ── rows ──

    private Control BuildRow(SharingRow row)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto"),
            Margin = new Thickness(14, 9)
        };

        var kindChip = Pill("", null);
        kindChip.MinWidth = 112;
        kindChip.Margin = new Thickness(0, 0, 14, 0);
        kindChip.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 6,
            Children = { Glyph(row.TypeGlyph.Length > 0 ? row.TypeGlyph : "", 11), new TextBlock { Text = row.Kind, VerticalAlignment = VerticalAlignment.Center } }
        };
        grid.Children.Add(kindChip);

        var name = Text(row.Name, "h3", trim: true);
        var sub = Text(row.SubLine, "caption", trim: true);
        sub.Margin = new Thickness(0, 1, 0, 0);
        ToolTip.SetTip(sub, row.SubLine);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, sub } };
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        var faces = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var f in row.Faces) faces.Children.Add(Face(f));
        if (row.MoreAccessLabel.Length > 0)
        {
            var more = Text(row.MoreAccessLabel, "caption");
            more.Margin = new Thickness(10, 0, 0, 0);
            faces.Children.Add(more);
        }
        Grid.SetColumn(faces, 2);
        grid.Children.Add(faces);

        var syncPill = Pill(row.SyncLabel);
        syncPill.Margin = new Thickness(10, 0, 0, 0);
        syncPill.IsVisible = row.HasSync;
        Grid.SetColumn(syncPill, 3);
        grid.Children.Add(syncPill);

        var visPill = row.IsPublic ? Pill("Public", "success") : row.IsTeamVisible ? Pill("Team", "accent") : null;
        if (visPill is not null)
        {
            visPill.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(visPill, 4);
            grid.Children.Add(visPill);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (row.CanManageAccess)
        {
            var manage = IconBtn("", "Who can reach this, and what they can do", () => _ = ManageAccessAsync(row));
            manage.IsEnabled = CanAct;
            if (!CanAct) ToolTip.SetTip(manage, ActionTip);
            buttons.Children.Add(manage);
        }
        var action = new Button { Content = row.ActionLabel, IsVisible = row.HasAction, IsEnabled = CanAct };
        action.Click += (_, _) => _ = RowActionAsync(row);
        if (!CanAct) ToolTip.SetTip(action, ActionTip);
        buttons.Children.Add(action);
        var open = Btn("Open", null, () => SharingOpen.Open(row), "Open its page");
        buttons.Children.Add(open);
        Grid.SetColumn(buttons, 5);
        grid.Children.Add(buttons);

        // The sync pill and the verb arrive after the row is drawn.
        void Changed(object? s, PropertyChangedEventArgs e)
        {
            SharingUi.OnUi(() =>
            {
                syncPill.IsVisible = row.HasSync;
                if (syncPill.Child is TextBlock t) t.Text = row.SyncLabel;
                action.Content = row.ActionLabel;
                action.IsVisible = row.HasAction;
            });
        }
        row.PropertyChanged += Changed;

        var border = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = grid
        };
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("BorderSubtleBrush"));
        border.DetachedFromVisualTree += (_, _) => row.PropertyChanged -= Changed;
        return border;
    }

    private Control BuildIncoming(PendingInvite invite)
    {
        var accept = Btn("Accept", "primary", () => _ = AcceptAsync(invite));
        var decline = Btn("Decline", null, () => _ = DeclineAsync(invite));
        foreach (var b in new[] { accept, decline })
        {
            b.IsEnabled = CanAct;
            if (!CanAct) ToolTip.SetTip(b, ActionTip);
        }
        return InviteRow("", invite, accept, decline);
    }

    private Control BuildOutgoing(PendingInvite invite)
    {
        var buttons = new List<Control>();
        if (invite.IsLink)
            buttons.Add(IconBtn("", "Copy the invitation link", () => _ = CopyInviteLinkAsync(invite)));
        var revoke = Btn("Revoke", "danger", () => _ = RevokeAsync(invite));
        revoke.IsEnabled = CanAct;
        if (!CanAct) ToolTip.SetTip(revoke, ActionTip);
        buttons.Add(revoke);
        return InviteRow("", invite, buttons.ToArray());
    }

    private static Control InviteRow(string glyph, PendingInvite invite, params Control[] buttons)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 7) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in buttons) right.Children.Add(b);
        DockPanel.SetDock(right, Dock.Right);
        var g = Glyph(glyph);
        g.Margin = new Thickness(2, 0, 12, 0);
        DockPanel.SetDock(g, Dock.Left);
        var sub = Text(invite.SubLine, "caption", trim: true);
        sub.Margin = new Thickness(0, 1, 0, 0);
        dock.Children.Add(right);
        dock.Children.Add(g);
        dock.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(invite.Headline, "h3", trim: true), sub } });
        var border = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = dock };
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("BorderSubtleBrush"));
        return border;
    }

    // ── instance sync state ──

    private async Task ApplySyncStatesAsync(CancellationToken ct)
    {
        if (_snapshot is not { } snap) return;
        var rows = snap.SharedByMe.Concat(snap.SharedWithMe).Where(r => r.Family == SharedFamily.Instance).ToList();
        var looked = 0;
        var jobs = new List<Task>();
        using var gate = new SemaphoreSlim(3);

        foreach (var row in rows)
        {
            if (row.Grant == SharingGrant.Revoked)
            {
                row.Sync = SharingSyncState.AccessRevoked;
                row.SyncLabel = "Access revoked";
                row.ActionLabel = "Remove";
                continue;
            }
            if (!row.InLibrary)
            {
                row.Sync = SharingSyncState.NotOnThisPc;
                row.SyncLabel = "Not in your instances";
                row.ActionLabel = "Add";
                continue;
            }
            if (!snap.Summaries.TryGetValue(row.Id, out var pack)) continue;
            if (looked++ >= SyncBudget) continue;
            jobs.Add(FillOneAsync(row, pack, gate, ct));
        }

        if (jobs.Count == 0) return;
        try { await Task.WhenAll(jobs); }
        catch (OperationCanceledException) { }
    }

    private async Task FillOneAsync(SharingRow row, PackSummary pack, SemaphoreSlim gate, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var facts = await _sharing.SyncFactsAsync(pack, ct);
            SharingUi.OnUi(() =>
            {
                row.Sync = facts.State;
                row.SyncLabel = facts.Label;
                row.ActionLabel = VerbFor(facts, pack);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Log("sharing", $"Sync state for {pack.Name} could not be worked out: {SharingHubService.Explain(ex)}");
        }
        finally { gate.Release(); }
    }

    private static string VerbFor(InstanceSyncFacts facts, PackSummary pack) => facts.State switch
    {
        SharingSyncState.AccessRevoked => "Remove",
        SharingSyncState.UpdateAvailable when pack.EffectivePermissions.HasFlag(PackPermissions.Download) => "Update",
        SharingSyncState.NotOnThisPc when pack.IsShared
            && pack.EffectivePermissions.HasFlag(PackPermissions.Download) => "Download",
        _ => ""
    };

    // ── row actions ──

    private async Task ManageAccessAsync(SharingRow row)
    {
        try
        {
            if (await SharingOpen.ManageAccessAsync(row, _snapshot)) await LoadAsync(force: true);
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.access", ex);
            _frame.Note($"Who can reach '{row.Name}' could not be opened: {SharingHubService.Explain(ex)}");
        }
    }

    private async Task RowActionAsync(SharingRow row)
    {
        var snap = _snapshot;
        if (snap is null) return;
        try
        {
            switch (row.ActionLabel)
            {
                case "Remove":
                {
                    var ok = await MainWindow.Current.ConfirmAsync("Remove from your instances",
                        $"'{row.Name}' is still listed but {row.OwnerUsername} has withdrawn your access. "
                        + "The server never removes it for you. Removing it here does not delete anything on this PC.",
                        "Remove", "Keep it", danger: true);
                    if (!ok) return;
                    await _sharing.RemoveFromLibraryAsync(row.Id, CancellationToken.None);
                    await LoadAsync(force: true);
                    return;
                }
                case "Add":
                {
                    if (!snap.Summaries.TryGetValue(row.Id, out var summary)) return;
                    _frame.Note($"Adding {row.Name} to your instances...");
                    await App.State.ModpackDownload.SubscribeInternalPackAsync(summary, CancellationToken.None);
                    await LoadAsync(force: true);
                    return;
                }
                case "Update":
                case "Download":
                {
                    _frame.Note($"Downloading the latest files for {row.Name}...");
                    var progress = new Progress<string>(line => _frame.Note(line));
                    await App.State.Packs.DownloadSharedAsync(row.Id, progress, CancellationToken.None);
                    _sharing.InvalidateSync(row.Id);
                    _frame.Note($"{row.Name} is up to date.");
                    if (snap.Summaries.TryGetValue(row.Id, out var pack))
                    {
                        var facts = await _sharing.SyncFactsAsync(pack, CancellationToken.None);
                        row.Sync = facts.State;
                        row.SyncLabel = facts.Label;
                        row.ActionLabel = VerbFor(facts, pack);
                    }
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.rowaction", ex);
            _frame.Note($"'{row.Name}' could not be updated: {SharingHubService.Explain(ex)}");
        }
    }

    // ── invitations ──

    private async Task AcceptAsync(PendingInvite invite)
    {
        try
        {
            _frame.Note($"Accepting {invite.SubjectName}...");
            await _sharing.AcceptInvitationAsync(invite, CancellationToken.None);
            await LoadAsync(force: true);
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.accept", ex);
            _frame.Note($"That invitation could not be accepted: {SharingHubService.Explain(ex)}");
        }
    }

    private async Task DeclineAsync(PendingInvite invite)
    {
        var ok = await MainWindow.Current.ConfirmAsync("Decline this invitation",
            $"{invite.InvitedByUsername} invited you to '{invite.SubjectName}'. Declining is final for "
            + "this invitation - they can send another one.", "Decline", "Cancel");
        if (!ok) return;
        try
        {
            await _sharing.DeclineInvitationAsync(invite, CancellationToken.None);
            await LoadAsync(force: true);
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.decline", ex);
            _frame.Note($"That invitation could not be declined: {SharingHubService.Explain(ex)}");
        }
    }

    private async Task RevokeAsync(PendingInvite invite)
    {
        var who = invite.IsLink ? "anybody holding the link" : invite.InvitedUsername;
        var ok = await MainWindow.Current.ConfirmAsync("Revoke this invitation",
            $"{who} will no longer be able to use it to reach '{invite.SubjectName}'. "
            + "Anybody who already accepted keeps the access they were given.", "Revoke", "Cancel", danger: true);
        if (!ok) return;
        try
        {
            await _sharing.RevokeInvitationAsync(invite, CancellationToken.None);
            await LoadAsync(force: true);
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.revoke", ex);
            _frame.Note($"That invitation could not be revoked: {SharingHubService.Explain(ex)}");
        }
    }

    private async Task CopyInviteLinkAsync(PendingInvite invite)
    {
        if (invite.Token is not { Length: > 0 } token)
        {
            _frame.Note("That invitation has no link to copy - it was addressed to somebody by name.");
            return;
        }
        _frame.Note(await CopyAsync(this, _sharing.ShareLinkUrl(token))
            ? "Invitation link copied. Whoever gets it pastes it into Sharing > Redeem a link."
            : "The clipboard is busy - the link could not be copied.");
    }
}
