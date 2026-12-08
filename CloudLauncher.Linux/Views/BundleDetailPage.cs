using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.HostedUi;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>One grant a person or team on a bundle can be given.</summary>
public sealed record HostedGrantChoice(string Label, PackPermissions Value)
{
    public override string ToString() => Label;
}

/// <summary>One instance the bundle can be installed into.</summary>
public sealed class HostedBundleTarget(PackSummary pack, string note)
{
    public PackSummary Pack { get; } = pack;
    public string Name { get; } = pack.Name;
    public string Note { get; } = note;
    public bool IsChecked { get; set; }
}

/// <summary>
/// One content bundle: what it is, what is in it, who may touch it, and installing it into instances.
/// The Windows launcher's BundleDetailView (the form that creates a bundle lives with the pages that list
/// bundles).
/// </summary>
/// <remarks>Permissions mirror the server: metadata, delete and version-delete are owner-only, publishing
/// needs UploadShared, and access changes need ManageCollaborators. Disabled controls say which one they
/// need.</remarks>
public sealed class BundleDetailPage : UserControl, IShellPage
{
    private Guid _bundleId;
    private bool _isNew;
    private Border? _installCard, _versionsCard, _accessCard;
    private readonly ContentBundleService _bundles = new(App.State.Api, App.State.Settings, App.State.Packs);
    private ContentBundleDetail? _detail;
    private BundleKind _kind = BundleKind.ShaderPack;
    private bool _busy;
    private bool _filling;
    private string? _offlineWhy;
    private Guid? _chosenVersion;
    private List<BundleInvitationEntry> _pending = [];
    private string? _pendingProblem;
    private List<HostedBundleTarget> _targets = [];
    private CancellationTokenSource? _cts;

    private string Thing => _kind switch
    {
        BundleKind.ShaderPack => "shader pack",
        BundleKind.ConfigBundle => "config set",
        BundleKind.KubeJsBundle => "script set",
        BundleKind.DataPack => "data pack",
        _ => "upload"
    };

    private readonly TextBlock _title = Text("", "h2", trim: true);
    private readonly StackPanel _kindChip = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sub = Text("", "muted", trim: true);
    private readonly Button _primary = new() { Content = "Install into instances" };
    private readonly Button _publish = new();
    private readonly Button _deleteBundle = new() { Content = "" };
    private readonly Button _reload = new() { Content = "" };

    private readonly Control _content;
    private readonly StackPanel _stateBox = new() { Margin = new Thickness(0, 40, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Spacing = 8 };
    private readonly TextBlock _stateTitle = Text("", "h3");
    private readonly TextBlock _stateBody = Text("", "muted", wrap: true);

    private readonly TextBox _name = Box(128);
    private readonly TextBox _summary = Box(512);
    private readonly ComboBox _kindBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _visibility = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _targetRoot = Box(128);
    private readonly TextBlock _formError = Text("", "danger", wrap: true);
    private readonly Button _save = new() { Content = "Save changes", IsEnabled = false };
    private readonly TextBlock _ownerNote = Text("", "caption");

    private readonly TextBlock _installHint = Text("", "muted", wrap: true);
    private readonly StackPanel _instanceList = new() { Spacing = 6 };
    private readonly TextBlock _versionsCount = Text("", "caption");
    private readonly StackPanel _versionList = new();
    private readonly TextBlock _noVersions = Text("Nothing uploaded yet. Publish a version and it becomes something people can install.", "caption", wrap: true);

    private readonly StackPanel _accessList = new();
    private readonly TextBlock _noAccess = Text("Nobody else has been added yet.", "caption");
    private readonly ComboBox _grantBox = new() { Width = 200 };
    private readonly Button _addPerson = new() { Content = "Add a person..." };
    private readonly Button _invitePerson = new() { Content = "Invite..." };
    private readonly Button _addTeam = new();
    private readonly Button _shareLink = new() { Content = "Create a share link" };
    private readonly Button _revokeLink = new() { Content = "Revoke link", IsVisible = false };
    private readonly TextBlock _shareLinkLabel = Text("", "caption", wrap: true);
    private readonly StackPanel _pendingPanel = new() { Margin = new Thickness(0, 16, 0, 0), IsVisible = false };
    private readonly StackPanel _pendingList = new();
    private readonly TextBlock _noPending = Text("No invitation is waiting to be accepted.", "caption");
    private readonly StackPanel _leavePanel = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0), IsVisible = false };
    private readonly Button _leave = new() { Content = "Leave..." };
    private readonly TextBlock _leaveNote = Text("", "caption", wrap: true);

    private readonly TextBlock _status = Text("", "caption", trim: true);
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, Width = 140, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };

    private static readonly IReadOnlyList<HostedGrantChoice> GrantChoices =
    [
        new("Can see it", PackPermissions.View),
        new("Can download", PackPermissions.ReadOnly),
        new("Can publish versions", PackPermissions.Contributor),
        new("Full access", PackPermissions.Full)
    ];

    public BundleDetailPage(Guid id, string? name = null) : this(id, name, false, BundleKind.ShaderPack) { }

    /// <summary>The create form (the Windows BundleDetailView.ForNew). Nothing exists on the server
    /// until the user presses Create Bundle.</summary>
    public static BundleDetailPage ForNew(BundleKind kind) => new(Guid.Empty, null, true, kind);

    private BundleDetailPage(Guid id, string? name, bool isNew, BundleKind kind)
    {
        _bundleId = id;
        _isNew = isNew;
        _kind = kind;
        _title.Text = isNew ? "New Bundle" : name ?? "";
        _content = Build();
        AttachedToVisualTree += (_, _) => App.State.ConnectivityChanged += OnConnectivityChanged;
        DetachedFromVisualTree += (_, _) =>
        {
            App.State.ConnectivityChanged -= OnConnectivityChanged;
            _cts?.Cancel();
        };
        if (isNew) EnterCreateMode();
        else _ = LoadAsync();
    }

    private void EnterCreateMode()
    {
        foreach (var card in new[] { _installCard, _versionsCard, _accessCard }) if (card is not null) card.IsVisible = false;
        _filling = true;
        SelectTag(_kindBox, _kind);
        _targetRoot.Text = BundleTargets.DefaultFor(_kind);
        _filling = false;
        _kindChip.Children.Clear();
        _kindChip.Children.Add(Pill("NEW"));
        _sub.Text = "Nothing exists on the server until you press Create Bundle.";
        ShowState(null, null);
        ApplyChrome();
    }

    private void OnConnectivityChanged()
    {
        if (_isNew) { ApplyChrome(); return; }
        if (!App.State.IsOffline && _offlineWhy is not null) { _ = LoadAsync(); return; }
        RebuildVersionRows();
        RebuildAccessRows();
        RebuildPendingRows();
        ApplyChrome();
    }

    public ShellNav Nav => ShellNav.Sharing;

    private bool IsOwner => _detail is { } d && App.State.Settings.UserId is { } me && d.OwnerId == me;
    private bool CanManage => IsOwner || (_detail?.EffectivePermissions.HasFlag(PackPermissions.ManageCollaborators) ?? false);
    private bool CanPublish => _detail?.EffectivePermissions.HasFlag(PackPermissions.UploadShared) ?? false;
    private bool CanDownload => _detail?.EffectivePermissions.HasFlag(PackPermissions.Download) ?? false;
    private bool Offline => App.State.IsOffline || _offlineWhy is not null;
    private static bool IsMe(Guid userId) => App.State.Settings.UserId is { } me && me == userId;

    private bool IsDirectCollaborator => !IsOwner && _detail is { } d && d.Collaborators.Any(c => IsMe(c.UserId));

    // ── layout ───────────────────────────────────────────────────────────────

    private Control Build()
    {
        var back = new Button { Content = "", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-8, 0, 8, 0) };
        back.Classes.Add("icon");
        ToolTip.SetTip(back, "Back");
        back.Click += (_, _) => MainWindow.Current.GoBack();

        _primary.Classes.Add("primary");
        _primary.Click += async (_, _) => { if (_isNew) await CreateAsync(); else await InstallAsync(); };
        var publishIcon = Glyph("", 12);
        _publish.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { publishIcon, new TextBlock { Text = "Publish a version", VerticalAlignment = VerticalAlignment.Center } }
        };
        _publish.Click += async (_, _) => await PublishVersionAsync();
        _deleteBundle.Classes.Add("icon");
        _reload.Classes.Add("icon");
        _deleteBundle.Click += async (_, _) => await DeleteBundleAsync();
        _reload.Click += async (_, _) => await LoadAsync();
        ToolTip.SetTip(_deleteBundle, "Delete it from the server");
        ToolTip.SetTip(_reload, "Read it again from the server");

        _kindChip.Margin = new Thickness(0, 0, 10, 0);
        var chipRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0),
            Children = { _kindChip, _sub }
        };
        var actions = new WrapPanel
        {
            Margin = new Thickness(0, 8, 0, 0),
            Children = { _primary, _publish, _deleteBundle, _reload }
        };
        foreach (var c in actions.Children) c.Margin = new Thickness(0, 3, 6, 3);
        var hero = new Border
        {
            Margin = new Thickness(0, 0, 0, 14),
            Padding = new Thickness(20),
            Child = new DockPanel { Children = { back, new StackPanel { Children = { _title, chipRow, actions } } } }
        };
        hero.Classes.Add("card");
        DockPanel.SetDock(back, Dock.Left);

        // About
        foreach (var k in ContentBundleService.Kinds) _kindBox.Items.Add(new ComboBoxItem { Content = ContentBundleService.KindLabel(k), Tag = k });
        _kindBox.SelectedIndex = 0;
        _visibility.Items.Add(new ComboBoxItem { Content = "Private - only people I add", Tag = PackVisibility.Private });
        _visibility.Items.Add(new ComboBoxItem { Content = "Teams I share it with", Tag = PackVisibility.Team });
        _visibility.Items.Add(new ComboBoxItem { Content = "Public - anyone signed in", Tag = PackVisibility.Public });
        _visibility.SelectedIndex = 0;
        ToolTip.SetTip(_summary, "The line shown under the name wherever it is listed");
        ToolTip.SetTip(_targetRoot, "A folder inside the instance, e.g. config or kubejs. Never an absolute path.");
        ToolTip.SetTip(_kindBox, "The kind decides where it unpacks and where it is listed, so it is fixed once it exists.");
        _name.TextChanged += (_, _) => MarkFormDirty();
        _summary.TextChanged += (_, _) => MarkFormDirty();
        _targetRoot.TextChanged += (_, _) => MarkFormDirty();
        _visibility.SelectionChanged += (_, _) => MarkFormDirty();
        _kindBox.SelectionChanged += (_, _) =>
        {
            if (!_isNew || _filling) return;
            // The default folder follows the kind while the bundle is still being created.
            _kind = TagOf<BundleKind>(_kindBox);
            _filling = true;
            _targetRoot.Text = BundleTargets.DefaultFor(_kind);
            _filling = false;
            MarkFormDirty();
        };
        _save.Click += async (_, _) => await SaveMetadataAsync();
        _formError.IsVisible = false;
        _formError.Margin = new Thickness(0, 4, 0, 0);

        var left = new StackPanel { Margin = new Thickness(0, 0, 14, 0), Children = { Field("Name", _name, margin: new Thickness(0, 0, 0, 10)), Field("One-line summary", _summary, margin: new Thickness(0, 0, 0, 10)) } };
        var right = new StackPanel
        {
            Width = 230,
            Children =
            {
                Field("Kind", _kindBox, margin: new Thickness(0, 0, 0, 10)),
                Field("Who can see it", _visibility, margin: new Thickness(0, 0, 0, 10)),
                Field("Unpacks into", _targetRoot, margin: new Thickness(0, 0, 0, 10))
            }
        };
        Grid.SetColumn(right, 1);
        var aboutGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { left, right } };
        var saveRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 10, 0, 0), Children = { _save, _ownerNote } };
        var about = Section(new StackPanel { Children = { HeaderText("About", 10), aboutGrid, _formError, saveRow } });

        // Install
        var selectAll = Tiny("Select all", null, () => SetAllInstances(true));
        var clear = Tiny("Clear", null, () => SetAllInstances(false));
        var selRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 10, 0, 0), Children = { selectAll, clear } };
        _installHint.Margin = new Thickness(0, 0, 0, 10);
        var install = Section(new StackPanel { Children = { HeaderText("Install into instances", 4), _installHint, _instanceList, selRow } });

        // Versions
        DockPanel.SetDock(_versionsCount, Dock.Right);
        var versionsTop = new DockPanel { Margin = new Thickness(0, 0, 0, 10), Children = { _versionsCount, Text("Versions", "h3") } };
        _noVersions.IsVisible = false;
        var versions = Section(new StackPanel { Children = { versionsTop, _versionList, _noVersions } });

        // Access
        var accessNote = Text("The owner always has full access. Everyone below was added on top of whatever the visibility already allows.", "muted", wrap: true);
        accessNote.Margin = new Thickness(0, 0, 0, 10);
        ToolTip.SetTip(_grantBox, "What the person or team you add may do");
        _grantBox.Items.Add(new HostedGrantChoice("Can download", PackPermissions.ReadOnly));
        _grantBox.Items.Add(new HostedGrantChoice("Can publish versions", PackPermissions.Contributor));
        _grantBox.Items.Add(new HostedGrantChoice("Full - can also manage sharing", PackPermissions.Full));
        _grantBox.SelectedIndex = 0;
        _addTeam.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { Glyph("", 12), new TextBlock { Text = "Add a team...", VerticalAlignment = VerticalAlignment.Center } }
        };
        _addPerson.Click += async (_, _) => await AddPersonAsync();
        _invitePerson.Click += async (_, _) => await InvitePersonAsync();
        _addTeam.Click += async (_, _) => await AddTeamAsync();
        _shareLink.Click += async (_, _) => await ShareLinkAsync();
        _revokeLink.Click += async (_, _) => await RevokeShareLinkAsync();
        _leave.Classes.Add("ghost");
        _leave.Click += async (_, _) => await LeaveAsync();
        var addRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 12, 0, 0),
            Children = { _grantBox, _addPerson, _invitePerson, _addTeam }
        };
        var linkRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 8, 0, 0),
            Children = { _shareLink, _revokeLink, _shareLinkLabel }
        };
        var pendTitle = Text("Waiting for an answer", "h3");
        pendTitle.Margin = new Thickness(0, 0, 0, 4);
        _pendingPanel.Children.Add(pendTitle);
        _pendingPanel.Children.Add(_pendingList);
        _pendingPanel.Children.Add(_noPending);
        _leaveNote.Margin = new Thickness(10, 0, 0, 0);
        _leaveNote.VerticalAlignment = VerticalAlignment.Center;
        _leavePanel.Children.Add(_leave);
        _leavePanel.Children.Add(_leaveNote);
        var access = Section(new StackPanel
        {
            Children = { HeaderText("Who has access", 4), accessNote, _accessList, _noAccess, addRow, linkRow, _pendingPanel, _leavePanel }
        });
        access.Margin = new Thickness(0);

        _installCard = install;
        _versionsCard = versions;
        _accessCard = access;
        var cards = new StackPanel { Margin = new Thickness(0, 0, 10, 0), Children = { about, install, versions, access } };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = cards };

        _stateBox.Children.Add(_stateTitle);
        _stateBox.Children.Add(_stateBody);
        _stateBox.Children.Add(Btn("Try Again", null, () => _ = LoadAsync()));
        _stateBox.IsVisible = false;
        var body = new Grid { Children = { scroll, _stateBox } };

        _stateBody.MaxWidth = 460;
        var statusBar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(_bar, Dock.Right);
        statusBar.Children.Add(_bar);
        statusBar.Children.Add(_status);

        var root = new Grid { Margin = new Thickness(28, 22, 28, 16), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(body, 1);
        Grid.SetRow(statusBar, 2);
        root.Children.Add(hero);
        root.Children.Add(body);
        root.Children.Add(statusBar);
        Content = root;

        foreach (var c in new Control[] { _primary, _publish, _deleteBundle, _reload, _save, _addPerson, _addTeam, _kindBox }) ToolTip.SetShowOnDisabled(c, true);
        return scroll;
    }

    private static Border Section(Control child)
    {
        var b = new Border { Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 14), Child = child };
        b.Classes.Add("card");
        return b;
    }

    private static TextBlock HeaderText(string text, double bottom)
    {
        var t = Text(text, "h3");
        t.Margin = new Thickness(0, 0, 0, bottom);
        return t;
    }

    // ── loading ──────────────────────────────────────────────────────────────

    private async Task LoadAsync()
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var ct = cts.Token;

        ShowState("Loading", "Reading it from the server.");
        try
        {
            var detail = await _bundles.GetAsync(_bundleId, ct);
            if (ct.IsCancellationRequested) return;

            _detail = detail;
            _kind = detail.Kind;
            _offlineWhy = null;
            FillFrom(detail);
            ShowState(null, null);

            await LoadPendingAsync();
            await LoadInstancesAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (OfflineException ex)
        {
            _offlineWhy = ex.Reason ?? "the server is unreachable";
            ShowState("This needs the server",
                $"The server is not answering ({_offlineWhy}). Its versions and the people on it are only kept server-side, so there is nothing local to show you.");
            ApplyChrome();
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(BundleDetailPage), ex);
            ShowState("Could not open this", ContentBundleService.Explain(ex, "the server refused the request"));
            ApplyChrome();
        }
    }

    /// <summary>Shows a loading, offline or error panel over the cards, or the cards when title is null.</summary>
    private void ShowState(string? title, string? body)
    {
        _stateBox.IsVisible = title is not null;
        _content.IsVisible = title is null;
        _stateTitle.Text = title ?? "";
        _stateBody.Text = body ?? "";
        // Only an error or an offline answer has anything to retry.
        for (var i = 2; i < _stateBox.Children.Count; i++) _stateBox.Children[i].IsVisible = title is not null and not "Loading";
    }

    /// <summary>Shows a bundle already read (the harness feeds versions the fake server has none of).</summary>
    public void Show(ContentBundleDetail detail)
    {
        _detail = detail;
        _kind = detail.Kind;
        FillFrom(detail);
        ShowState(null, null);
    }

    private void FillFrom(ContentBundleDetail detail)
    {
        _filling = true;
        try
        {
            _title.Text = detail.Name;
            _kindChip.Children.Clear();
            _kindChip.Children.Add(Pill(SharingHubService.FamilyLabel(SharedFamily.Bundle, detail.Kind).ToUpperInvariant()));
            _name.Text = detail.Name;
            _summary.Text = detail.Summary ?? "";
            _targetRoot.Text = detail.TargetPathRoot;
            SelectTag(_kindBox, detail.Kind);
            SelectTag(_visibility, detail.Visibility);
        }
        finally { _filling = false; }

        var facts = new List<string> { $"by {detail.OwnerUsername}" };
        if (detail.DownloadCount > 0) facts.Add($"{detail.DownloadCount:N0} download(s)");
        facts.Add(detail.TargetPathRoot.Length == 0 ? "unpacks into the instance folder" : $"unpacks into {detail.TargetPathRoot}/");
        _sub.Text = string.Join("  ·  ", facts);

        _versionsCount.Text = detail.Versions.Count == 0 ? "" : detail.Versions.Count == 1 ? "1 version" : $"{detail.Versions.Count:N0} versions";
        _noVersions.IsVisible = detail.Versions.Count == 0;

        RebuildVersionRows();
        RebuildAccessRows();
        RebuildPendingRows();
        ApplyChrome();
        _save.IsEnabled = false;
    }

    private static void SelectTag<T>(ComboBox box, T value) where T : struct, Enum
    {
        foreach (var item in box.Items.OfType<ComboBoxItem>())
            if (item.Tag is T tag && tag.Equals(value)) { box.SelectedItem = item; return; }
    }

    private static T TagOf<T>(ComboBox box) where T : struct, Enum =>
        (box.SelectedItem as ComboBoxItem)?.Tag is T value ? value : default;

    // ── versions ─────────────────────────────────────────────────────────────

    private void RebuildVersionRows()
    {
        _versionList.Children.Clear();
        if (_detail is not { } detail) return;
        var ordered = detail.Versions.OrderByDescending(v => v.PublishedAt).ToList();
        if (_chosenVersion is null || ordered.All(v => v.Id != _chosenVersion)) _chosenVersion = ordered.FirstOrDefault()?.Id;

        foreach (var v in ordered)
        {
            var canDownload = CanDownload && !Offline;
            var canDelete = IsOwner && !Offline;

            var radio = new RadioButton { GroupName = "BundleVersion", IsChecked = v.Id == _chosenVersion, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            ToolTip.SetTip(radio, "Install this version");
            var id = v.Id;
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) _chosenVersion = id; };

            var head = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Text(v.VersionString, "h3"), Pill(v.ReleaseChannel) }
            };
            head.Children[1].Margin = new Thickness(8, 0, 0, 0);
            var parts = new List<string> { ContentBundleService.FormatSize(v.FileSize), "published " + (PackListCache.Describe(v.PublishedAt) ?? "") };
            if (v.McVersionsCsv is { Length: > 0 } mc) parts.Add(mc);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { head, Text(string.Join("  ·  ", parts.Where(p => p.Length > 0)), "caption") } };
            if (!string.IsNullOrEmpty(v.Changelog))
            {
                var log = Text(v.Changelog!, "caption", wrap: true);
                log.MaxWidth = 520;
                log.HorizontalAlignment = HorizontalAlignment.Left;
                ContentLibraryUi.Res(log, TextBlock.ForegroundProperty, "TextTertiaryBrush");
                info.Children.Add(log);
            }

            var save = Btn("Save as zip...", null, () => _ = DownloadAsync(v),
                !CanDownload ? "You can see this but not download it."
                : Offline ? "Downloading needs a connection to the server." : "Save this version as a zip");
            save.Padding = new Thickness(10, 4);
            save.IsEnabled = canDownload;
            ToolTip.SetShowOnDisabled(save, true);
            var del = IconBtn("", !IsOwner ? "Only the owner can delete a published version."
                : Offline ? "Deleting a version needs a connection to the server." : "Delete this version", () => _ = DeleteVersionAsync(v));
            del.IsEnabled = canDelete;
            ToolTip.SetShowOnDisabled(del, true);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { save, del } };

            var grid = new Grid { Margin = new Thickness(0, 5), ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            Grid.SetColumn(info, 1);
            Grid.SetColumn(buttons, 2);
            grid.Children.Add(radio);
            grid.Children.Add(info);
            grid.Children.Add(buttons);
            _versionList.Children.Add(grid);
        }
    }

    private async Task PublishVersionAsync()
    {
        if (_detail is not { } detail) return;

        var draft = await UploadBundleVersionCard.ShowAsync(detail.Kind, detail.TargetPathRoot, NextVersionString(detail), detail.McVersionsCsv);
        if (draft is null) return;

        Busy(true, "Uploading...");
        try
        {
            var size = new FileInfo(draft.ZipPath).Length;
            var progress = new Progress<long>(sent => SetLine(_status,
                size > 0 ? $"Uploading {ContentBundleService.FormatSize(sent)} of {ContentBundleService.FormatSize(size)}..." : "Uploading...", false));

            var version = await _bundles.PublishVersionAsync(detail.Id, draft.ZipPath, draft.Meta, progress);
            AppLog.Log("bundles", $"Published {detail.Name} {version.VersionString} ({ContentBundleService.FormatSize(version.FileSize)}).");
            Busy(false, $"Published {version.VersionString}.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync("The version could not be published", ex);
        }
        finally
        {
            if (draft.TemporaryZip)
                try { File.Delete(draft.ZipPath); } catch { /* a temp zip that outlives us is harmless */ }
        }
    }

    private static string NextVersionString(ContentBundleDetail detail)
    {
        var latest = detail.Versions.OrderByDescending(v => v.PublishedAt).FirstOrDefault();
        if (latest is null) return "1.0.0";

        // Bump the last number if the version looks like one; otherwise a date stamp.
        var parts = latest.VersionString.Split('.');
        if (parts.Length >= 2 && int.TryParse(parts[^1], out var tail))
        {
            parts[^1] = (tail + 1).ToString();
            return string.Join('.', parts);
        }
        return TimeFormat.VersionStampDate(DateTimeOffset.Now);
    }

    private async Task DownloadAsync(ContentBundleVersionInfo version)
    {
        if (_detail is not { } detail) return;

        // The suggested name comes from the server, so only a plain file name is offered.
        var path = await PickSaveAsync(this, "Save this version",
            PathSafety.IsSafeFileName(version.FileName) ? version.FileName : "bundle.zip", "Zip archive", "*.zip");
        if (path is null) return;

        Busy(true, "Downloading...");
        try
        {
            var progress = new Progress<double>(f => SetLine(_status, $"Downloading... {f:P0}", false));
            var temp = await _bundles.DownloadVersionAsync(detail.Id, version.Id, progress);
            File.Move(temp, path, overwrite: true);
            Busy(false, $"Saved to {path}.");
            AppLog.Log("bundles", $"Saved {detail.Name} {version.VersionString} to {path}.");
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync("That version could not be saved", ex);
        }
    }

    private async Task DeleteVersionAsync(ContentBundleVersionInfo version)
    {
        if (_detail is not { } detail) return;
        if (!await MessageCard.ConfirmAsync(MainWindow.Current, $"Delete version {version.VersionString}?",
                $"It disappears from {detail.Name} for everybody. Instances that already installed it keep the files they were given.",
                "Delete", "Cancel", danger: true))
            return;

        Busy(true, "Deleting...");
        try
        {
            await _bundles.DeleteVersionAsync(detail.Id, version.Id);
            Busy(false, $"Deleted {version.VersionString}.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync("That version could not be deleted", ex);
        }
    }

    // ── install ──────────────────────────────────────────────────────────────

    private async Task LoadInstancesAsync()
    {
        try
        {
            var packs = await App.State.Api.ListPacksAsync();
            var root = _detail?.TargetPathRoot ?? _targetRoot.Text?.Trim() ?? "";
            _targets = packs.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => new HostedBundleTarget(p, DescribeTarget(p, root))).ToList();
            _installHint.Text = _targets.Count == 0
                ? "You have no instances yet, so there is nowhere to install this."
                : "Pick a version above, then the instances to write it into. Anything it replaces is kept as a .bak file beside the original.";
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(BundleDetailPage), ex);
            _targets = [];
            _installHint.Text = "Your instances could not be listed, so there is nothing to install into yet.";
        }
        RebuildInstanceRows();
    }

    private void RebuildInstanceRows()
    {
        _instanceList.Children.Clear();
        foreach (var row in _targets)
        {
            var check = new CheckBox
            {
                IsChecked = row.IsChecked,
                Content = new StackPanel { Children = { Text(row.Name), Text(row.Note, "caption") } }
            };
            ToolTip.SetTip(check, "Files go into this instance, and anything they replace is backed up first.");
            var target = row;
            check.IsCheckedChanged += (_, _) => target.IsChecked = check.IsChecked == true;
            _instanceList.Children.Add(check);
        }
    }

    private static string DescribeTarget(PackSummary pack, string root)
    {
        var parts = new List<string>();
        if (pack.MinecraftVersion is { Length: > 0 } mc) parts.Add(mc);
        if (pack.Loader != LoaderKind.None) parts.Add(pack.Loader.ToString());
        parts.Add(root.Length == 0 ? "into the instance folder" : $"into {root}/");
        return string.Join("  ·  ", parts);
    }

    private void SetAllInstances(bool value)
    {
        foreach (var row in _targets) row.IsChecked = value;
        RebuildInstanceRows();
    }

    private async Task InstallAsync()
    {
        if (_detail is not { } detail) return;

        var version = detail.Versions.FirstOrDefault(v => v.Id == _chosenVersion);
        if (version is null)
        {
            await MainWindow.Current.AlertAsync("Pick a version", "Choose which version to install with the button beside it, then try again.");
            return;
        }

        var targets = _targets.Where(r => r.IsChecked).Select(r => r.Pack).ToList();
        if (targets.Count == 0)
        {
            await MainWindow.Current.AlertAsync("Pick at least one instance", $"Tick the instances this {Thing} should be written into.");
            return;
        }

        Busy(true, "Installing...");
        try
        {
            var progress = new Progress<string>(line => SetLine(_status, line, false));
            var result = await Task.Run(() => _bundles.InstallAsync(
                detail.Id, detail.Name, detail.Kind, detail.TargetPathRoot, version.Id, targets, progress));

            Busy(false, result.Summary());

            if (result.Refused)
            {
                await MainWindow.Current.AlertAsync("Nothing was installed",
                    "The archive contains a path that would write outside the instance folder, so nothing was written at all.\n\n"
                    + string.Join("\n", result.Rejected.Take(5)) + "\n\nThe full list is in the launcher log.");
                return;
            }

            if (result.Failures.Count > 0)
                await MainWindow.Current.AlertAsync("Installed, with some files skipped",
                    $"{result.FilesWritten} file(s) went in. These did not:\n\n" + string.Join("\n", result.Failures.Take(8)));
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync($"The {Thing} could not be installed", ex);
        }
    }

    // ── metadata ─────────────────────────────────────────────────────────────

    private void MarkFormDirty()
    {
        if (_filling) return;
        if (_isNew) { ApplyChrome(); return; }
        _save.IsEnabled = IsOwner && !App.State.IsOffline && !_busy;
    }

    private async Task CreateAsync()
    {
        var name = (_name.Text ?? "").Trim();
        if (name.Length == 0) { ShowFormError("Give the bundle a name."); return; }
        var normalised = BundleSafePath.NormalizeRoot(_kind, (_targetRoot.Text ?? "").Trim(), out var rootError);
        if (rootError is not null) { ShowFormError($"That folder will not work - {rootError}."); return; }

        ShowFormError(null);
        Busy(true, "Creating the bundle...");
        try
        {
            var created = await _bundles.CreateAsync(new CreateBundleRequest(_kind, name,
                (_summary.Text ?? "").Trim() is { Length: > 0 } s ? s : null, null, TagOf<PackVisibility>(_visibility), normalised));
            AppLog.Log("bundles", $"Created {ContentBundleService.KindLabel(created.Kind).ToLowerInvariant()} \"{created.Name}\".");

            // The create form becomes the bundle page.
            _isNew = false;
            _bundleId = created.Id;
            foreach (var card in new[] { _installCard, _versionsCard, _accessCard }) if (card is not null) card.IsVisible = true;
            Busy(false, $"Created {created.Name}.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync("The bundle could not be created", ex);
        }
    }

    private async Task SaveMetadataAsync()
    {
        if (_detail is not { } detail) return;

        var name = (_name.Text ?? "").Trim();
        if (name.Length == 0) { ShowFormError("A bundle needs a name."); return; }

        var normalised = BundleSafePath.NormalizeRoot(detail.Kind, (_targetRoot.Text ?? "").Trim(), out var rootError);
        if (rootError is not null) { ShowFormError($"That folder will not work - {rootError}."); return; }

        ShowFormError(null);
        Busy(true, "Saving...");
        try
        {
            await _bundles.UpdateAsync(detail.Id, new UpdateBundleRequest(name, (_summary.Text ?? "").Trim(), null, TagOf<PackVisibility>(_visibility), normalised));
            Busy(false, "Saved.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync("The changes could not be saved", ex);
        }
    }

    private void ShowFormError(string? message)
    {
        _formError.Text = message ?? "";
        _formError.IsVisible = message is not null;
    }

    // ── access ───────────────────────────────────────────────────────────────

    private static string PermissionLabel(PackPermissions permissions) =>
        permissions.HasFlag(PackPermissions.ManageCollaborators) ? "Full access"
        : permissions.HasFlag(PackPermissions.UploadShared) ? "Can publish versions"
        : permissions.HasFlag(PackPermissions.Download) ? "Can download"
        : "Can see it";

    /// <summary>What this person may set a row to: the presets they could hand out themselves, and the
    /// row's current value when it is not one of them.</summary>
    private List<HostedGrantChoice> ChoicesFor(PackPermissions current)
    {
        var held = _detail?.EffectivePermissions ?? PackPermissions.None;
        var list = GrantChoices.Where(c => IsOwner || (c.Value & ~held) == 0).ToList();
        if (!list.Any(c => c.Value == current))
            list.Insert(0, new HostedGrantChoice($"Can {PermissionsCard.Describe(current)}", current));
        return list;
    }

    private void RebuildAccessRows()
    {
        _accessList.Children.Clear();
        if (_detail is not { } detail) return;
        var count = 0;
        var canEdit = CanManage && !App.State.IsOffline;

        foreach (var person in detail.Collaborators)
        {
            var hint = IsMe(person.UserId) && !CanManage ? "That is you. To give your access back, use Leave below."
                : !CanManage ? $"Only the owner, or somebody with full access, can change who is on this {Thing}."
                : App.State.IsOffline ? "Changing who has access needs a connection." : "Remove their access";
            _accessList.Children.Add(AccessRow("", person.Username, IsMe(person.UserId) ? "you" : "person",
                person.Permissions, canEdit, hint,
                to => ChangeGrantAsync(person.Username, person.UserId, null, to),
                () => RemoveAccessAsync(person.Username, person.UserId, null)));
            count++;
        }
        foreach (var team in detail.Teams)
        {
            var hint = !CanManage ? $"Only the owner, or somebody with full access, can change who is on this {Thing}."
                : App.State.IsOffline ? "Changing who has access needs a connection." : "Remove this team";
            _accessList.Children.Add(AccessRow("", team.TeamName, team.MemberCount > 0 ? $"team of {team.MemberCount}" : "team",
                team.Permissions, canEdit, hint,
                to => ChangeGrantAsync(team.TeamName, null, team.TeamId, to),
                () => RemoveAccessAsync(team.TeamName, null, team.TeamId)));
            count++;
        }
        _noAccess.IsVisible = count == 0;
    }

    private Control AccessRow(string glyph, string name, string note, PackPermissions permissions, bool canEdit,
        string removeHint, Func<PackPermissions, Task> change, Func<Task> remove)
    {
        var icon = Glyph(glyph, 12);
        icon.Margin = new Thickness(0, 0, 9, 0);
        ContentLibraryUi.Res(icon, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(name), Text(note, "caption") } };

        Control grant;
        if (canEdit)
        {
            var choices = ChoicesFor(permissions);
            var combo = new ComboBox { Width = 190, ItemsSource = choices };
            combo.SelectedItem = choices.FirstOrDefault(c => c.Value == permissions);
            ToolTip.SetTip(combo, "What they may do. A change is saved straight away.");
            // The picker's first selection is the row's own value; only a change afterwards counts.
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is HostedGrantChoice choice && choice.Value != permissions) _ = change(choice.Value);
            };
            grant = combo;
        }
        else grant = Text(PermissionLabel(permissions), "caption");
        grant.Margin = new Thickness(0, 0, 10, 0);
        grant.VerticalAlignment = VerticalAlignment.Center;

        var del = IconBtn("", removeHint, () => _ = remove());
        del.IsEnabled = CanManage && !App.State.IsOffline;
        ToolTip.SetShowOnDisabled(del, true);

        var grid = new Grid { Margin = new Thickness(0, 4), ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        Grid.SetColumn(names, 1);
        Grid.SetColumn(grant, 2);
        Grid.SetColumn(del, 3);
        grid.Children.Add(icon);
        grid.Children.Add(names);
        grid.Children.Add(grant);
        grid.Children.Add(del);
        return grid;
    }

    private async Task ChangeGrantAsync(string name, Guid? userId, Guid? teamId, PackPermissions to)
    {
        if (_detail is not { } detail) return;
        Busy(true, $"Changing what {name} can do...");
        try
        {
            if (userId is { } u) await _bundles.UpdateCollaboratorAsync(detail.Id, u, new UpdateCollaboratorRequest(to));
            else if (teamId is { } t) await _bundles.UpdateTeamAsync(detail.Id, t, new UpdatePackTeamRequest(to));
            Busy(false, $"{name}: {PermissionLabel(to).ToLowerInvariant()}.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            // Put the picker back to what the server still holds before saying why.
            RebuildAccessRows();
            await FailAsync($"What {name} can do could not be changed", ex);
        }
    }

    private async Task RemoveAccessAsync(string name, Guid? userId, Guid? teamId)
    {
        if (_detail is not { } detail) return;
        if (!await MessageCard.ConfirmAsync(MainWindow.Current, $"Remove {name}?",
                $"They lose access to {detail.Name}. Anything they already downloaded stays where it is.", "Remove", "Cancel", danger: true))
            return;

        Busy(true, "Removing...");
        try
        {
            if (userId is { } u) await _bundles.RemoveCollaboratorAsync(detail.Id, u);
            else if (teamId is { } t) await _bundles.RemoveTeamAsync(detail.Id, t);
            Busy(false, $"{name} was removed.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync($"{name} could not be removed", ex);
        }
    }

    private PackPermissions Grant => (_grantBox.SelectedItem as HostedGrantChoice)?.Value ?? PackPermissions.ReadOnly;

    private async Task AddPersonAsync()
    {
        if (_detail is not { } detail) return;
        var username = await ContentLibraryUi.PromptAsync($"Add somebody to this {Thing}", "Username");
        if (string.IsNullOrWhiteSpace(username)) return;

        Busy(true, "Adding...");
        try
        {
            await _bundles.AddCollaboratorAsync(detail.Id, new AddCollaboratorRequest(username.Trim(), Grant));
            Busy(false, $"{username.Trim()} was added.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await SuggestNamesOrFailAsync(username.Trim(), ex);
        }
    }

    /// <summary>Sends an invitation that waits in the other person's Sharing page until they accept or
    /// decline, and can be withdrawn until then. Add a person adds the collaborator immediately.</summary>
    private async Task InvitePersonAsync()
    {
        if (_detail is not { } detail) return;
        var username = await ContentLibraryUi.PromptAsync("Invite somebody to this bundle", "Username");
        if (string.IsNullOrWhiteSpace(username)) return;

        var typed = username.Trim();
        Busy(true, "Sending the invitation...");
        try
        {
            var invite = await _bundles.InviteAsync(detail.Id, typed, Grant);
            var who = invite.InvitedUsername ?? typed;
            var copied = invite.Token is { Length: > 0 } && await CopyAsync(this, SharingHubService.LinkFor(invite.Token));
            Busy(false, copied
                ? who + " was invited - it waits in their Sharing page, and the link is on your clipboard."
                : who + " was invited.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await SuggestNamesOrFailAsync(typed, ex);
        }
    }

    /// <summary>On an unknown username, shows similar names that do exist instead of just "User not found".</summary>
    private async Task SuggestNamesOrFailAsync(string typed, Exception ex)
    {
        try
        {
            var matches = await _bundles.SearchUsersAsync(typed);
            if (matches.Items.Count > 0)
            {
                await MainWindow.Current.AlertAsync("No account called that",
                    $"Nobody is registered as '{typed}'. These names start the same way:\n\n"
                    + string.Join("\n", matches.Items.Take(8).Select(u => "· " + u.Username)));
                return;
            }
        }
        catch (Exception lookup) { AppLog.LogError(nameof(BundleDetailPage), lookup); }
        await FailAsync("They could not be added", ex);
    }

    private async Task AddTeamAsync()
    {
        if (_detail is not { } detail) return;

        List<TeamSummary> teams;
        try { teams = await App.State.Api.ListTeamsAsync(); }
        catch (Exception ex) { await FailAsync("Your teams could not be listed", ex); return; }

        var already = detail.Teams.Select(t => t.TeamId).ToHashSet();
        var choices = teams.Where(t => !already.Contains(t.Id)).ToList();
        if (choices.Count == 0)
        {
            await MainWindow.Current.AlertAsync("No team to add",
                teams.Count == 0
                    ? "You are not on any team yet. Teams are created on Sharing's \"People & teams\" tab."
                    : "This bundle is already shared with every team you are on.");
            return;
        }

        // A menu rather than a card for a short list of the caller's own teams.
        OpenMenu(_addTeam, choices.Select(t => (Control)MenuRow(t.Name, () => _ = ShareWithTeamAsync(t))));
    }

    private async Task ShareWithTeamAsync(TeamSummary team)
    {
        if (_detail is not { } detail) return;
        Busy(true, $"Sharing with {team.Name}...");
        try
        {
            await _bundles.AddTeamAsync(detail.Id, new AddPackTeamRequest(team.Id, Grant));
            Busy(false, $"Shared with {team.Name}.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync($"{detail.Name} could not be shared with {team.Name}", ex);
        }
    }

    /// <summary>Copies the live share link, or mints one when there is not one yet.</summary>
    private async Task ShareLinkAsync()
    {
        if (_detail is not { } detail) return;

        if (detail.ShareToken is { Length: > 0 } existing)
        {
            Busy(false, await CopyAsync(this, SharingHubService.LinkFor(existing))
                ? "The share link is on your clipboard."
                : "The clipboard is busy - the link is written beside the button.");
            return;
        }

        Busy(true, "Creating the link...");
        try
        {
            var link = await _bundles.CreateShareLinkAsync(detail.Id, Grant);
            Busy(false, await CopyAsync(this, SharingHubService.LinkFor(link.Token))
                ? "The share link is on your clipboard."
                : "The link was created.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync("The share link could not be created", ex);
        }
    }

    private async Task RevokeShareLinkAsync()
    {
        if (_detail is not { } detail) return;
        Busy(true, "Revoking...");
        try
        {
            await _bundles.RevokeShareLinkAsync(detail.Id);
            Busy(false, "That link no longer works.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync("The share link could not be revoked", ex);
        }
    }

    // ── invitations waiting for an answer ────────────────────────────────────

    private async Task LoadPendingAsync()
    {
        _pending = [];
        _pendingProblem = null;
        if (_detail is { } detail && CanManage && !App.State.IsOffline)
        {
            try
            {
                var all = await _bundles.ListInvitationsAsync(detail.Id);
                var now = DateTimeOffset.UtcNow;
                // Named, live invitations only; the share link is in the same table but shown separately.
                _pending = all
                    .Where(i => !i.IsLink && i.AcceptedAt is null && i.RevokedAt is null && (i.ExpiresAt is null || i.ExpiresAt > now))
                    .OrderByDescending(i => i.CreatedAt)
                    .ToList();
            }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(BundleDetailPage), ex);
                _pendingProblem = ContentBundleService.Explain(ex, "the server would not list them");
            }
        }
        RebuildPendingRows();
    }

    private void RebuildPendingRows()
    {
        _pendingList.Children.Clear();
        foreach (var i in _pending)
        {
            var name = i.InvitedUsername ?? "Somebody";
            var note = $"invited by {i.InvitedByUsername} {PackListCache.Describe(i.CreatedAt) ?? ""}".TrimEnd()
                       + (i.ExpiresAt is { } until ? $" · until {TimeFormat.Date(until)}" : "");
            var icon = Glyph("", 12);
            icon.Margin = new Thickness(0, 0, 9, 0);
            ContentLibraryUi.Res(icon, TextBlock.ForegroundProperty, "TextSecondaryBrush");
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(name), Text(note, "caption") } };
            var perm = Text(PermissionLabel(i.Permissions), "caption");
            perm.Margin = new Thickness(0, 0, 10, 0);

            var hasToken = i.Token is { Length: > 0 };
            var invitation = i;
            var copy = Tiny("Copy link", null, async () =>
            {
                if (invitation.Token is not { Length: > 0 } token) return;
                SetLine(_status, await CopyAsync(this, SharingHubService.LinkFor(token))
                    ? $"{name}'s invitation link is on your clipboard. Only they can accept it."
                    : "The clipboard is busy - try the copy again in a moment.", false);
            }, hasToken ? "Copy their invitation to send it yourself. It only works for them." : "The server did not send this invitation's link.");
            copy.IsEnabled = hasToken;
            ToolTip.SetShowOnDisabled(copy, true);
            var revoke = IconBtn("", Offline ? "Withdrawing an invitation needs a connection." : "Withdraw this invitation", () => _ = RevokeInviteAsync(invitation, name));
            revoke.IsEnabled = !Offline;
            ToolTip.SetShowOnDisabled(revoke, true);
            copy.Margin = new Thickness(0, 0, 6, 0);

            var grid = new Grid { Margin = new Thickness(0, 4), ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto") };
            Grid.SetColumn(names, 1);
            Grid.SetColumn(perm, 2);
            Grid.SetColumn(copy, 3);
            Grid.SetColumn(revoke, 4);
            grid.Children.Add(icon);
            grid.Children.Add(names);
            grid.Children.Add(perm);
            grid.Children.Add(copy);
            grid.Children.Add(revoke);
            _pendingList.Children.Add(grid);
        }
        _noPending.Text = _pendingProblem is { } why ? $"The invitations could not be read - {why}" : "No invitation is waiting to be accepted.";
        _noPending.IsVisible = _pending.Count == 0;
    }

    private async Task RevokeInviteAsync(BundleInvitationEntry invitation, string name)
    {
        if (_detail is not { } detail) return;
        Busy(true, "Withdrawing the invitation...");
        try
        {
            await _bundles.RevokeInvitationAsync(detail.Id, invitation.Id);
            Busy(false, $"{name}'s invitation has been withdrawn.");
            await LoadPendingAsync();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync("The invitation could not be withdrawn", ex);
        }
    }

    // ── leaving and deleting ─────────────────────────────────────────────────

    /// <summary>Gives back the access the owner granted, after asking. The page re-reads the bundle
    /// afterwards, because a team or the bundle being public may still let this person see it; when
    /// nothing is left it goes back.</summary>
    private async Task LeaveAsync()
    {
        if (_detail is not { } detail || App.State.Settings.UserId is not { } me || !IsDirectCollaborator) return;
        if (!await MessageCard.ConfirmAsync(MainWindow.Current, $"Leave {detail.Name}?",
                $"You lose the access {detail.OwnerUsername} gave you, and only they can give it back. "
                + "Files already installed into your instances stay where they are. If one of your teams "
                + $"also has this {Thing}, you keep what the team gives.", "Leave", "Cancel", danger: true))
            return;

        Busy(true, "Leaving...");
        try
        {
            await _bundles.LeaveAsync(detail.Id, me);
            AppLog.Log("bundles", $"Left the bundle \"{detail.Name}\".");
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync($"You could not leave this {Thing}", ex);
            return;
        }

        try
        {
            await _bundles.GetAsync(detail.Id);
            Busy(false, $"You left {detail.Name}. What is left comes from a team or from it being public.");
            await LoadAsync();
        }
        catch (Exception)
        {
            // Nothing left to show: the bundle was only ever shared with this person directly.
            MainWindow.Current.GoBack();
        }
    }

    private async Task DeleteBundleAsync()
    {
        if (_detail is not { } detail) return;
        var versions = detail.Versions.Count;
        if (!await MessageCard.ConfirmAsync(MainWindow.Current, $"Delete {detail.Name}?",
                versions == 0
                    ? "The bundle page goes away. Nothing has been published to it yet."
                    : $"The bundle and all {versions} published version(s) go away for everybody it is shared with. Files already installed into instances stay where they are.",
                "Delete", "Cancel", danger: true))
            return;

        Busy(true, "Deleting...");
        try
        {
            await _bundles.DeleteAsync(detail.Id);
            AppLog.Log("bundles", $"Deleted bundle \"{detail.Name}\".");
            MainWindow.Current.GoBack();
        }
        catch (Exception ex)
        {
            Busy(false, null);
            await FailAsync("The bundle could not be deleted", ex);
        }
    }

    // ── chrome ───────────────────────────────────────────────────────────────

    private void ApplyChrome()
    {
        var offline = Offline;
        if (_isNew)
        {
            var named = (_name.Text ?? "").Trim().Length > 0;
            _primary.Content = "Create Bundle";
            _primary.IsEnabled = !offline && !_busy && named;
            ToolTip.SetTip(_primary, offline ? "Creating a bundle writes to the server, which is not answering."
                : !named ? "Give the bundle a name first." : "Create it on the server");
            _publish.IsEnabled = _deleteBundle.IsEnabled = _reload.IsEnabled = _save.IsVisible = false;
            ToolTip.SetTip(_publish, "Create the bundle first - a version needs something to belong to.");
            _kindBox.IsEnabled = true;
            _name.IsEnabled = _summary.IsEnabled = _targetRoot.IsEnabled = _visibility.IsEnabled = true;
            _pendingPanel.IsVisible = _leavePanel.IsVisible = false;
            return;
        }
        _save.IsVisible = true;
        _primary.Content = "Install into instances";
        var hasVersions = _detail is { Versions.Count: > 0 };

        _primary.IsEnabled = !offline && !_busy && hasVersions && CanDownload;
        ToolTip.SetTip(_primary, offline ? "Installing downloads it, which needs a connection to the server."
            : !hasVersions ? "Nothing has been published here yet, so there is nothing to install."
            : !CanDownload ? "You can see this but not download it."
            : "Write the chosen version into the ticked instances");

        _publish.IsEnabled = !offline && !_busy && CanPublish;
        ToolTip.SetTip(_publish, !CanPublish ? "You can see this but not add versions to it."
            : offline ? "Publishing uploads a file, which needs a connection to the server."
            : "Upload a zip, or build one out of an instance's files");

        _deleteBundle.IsEnabled = !offline && !_busy && IsOwner;
        ToolTip.SetTip(_deleteBundle, !IsOwner ? $"Only the owner can delete this {Thing}."
            : offline ? "Deleting needs a connection to the server." : $"Delete this {Thing} and every version of it");

        _reload.IsEnabled = !_busy;
        _kindBox.IsEnabled = false;

        _name.IsEnabled = _summary.IsEnabled = _targetRoot.IsEnabled = _visibility.IsEnabled = IsOwner;
        ToolTip.SetTip(_save, !IsOwner ? $"Only the owner can rename this {Thing} or change where it unpacks."
            : offline ? "Saving writes to the server, which is not answering." : "Save these details");
        _ownerNote.Text = IsOwner || _detail is null ? "" : $"Owned by {_detail.OwnerUsername}. You can see it, not rename it.";

        _addPerson.IsEnabled = _addTeam.IsEnabled = _invitePerson.IsEnabled = CanManage && !offline && !_busy;
        var accessHint = !CanManage ? $"Only the owner, or somebody with full access, can add people to this {Thing}."
            : offline ? "Adding somebody writes to the server, which is not answering." : null;
        ToolTip.SetTip(_addPerson, accessHint ?? "Add somebody by username");
        ToolTip.SetTip(_addTeam, accessHint ?? "Share this with one of your teams");
        ToolTip.SetTip(_invitePerson, accessHint ?? "Offer somebody access - they choose whether to take it");

        // Only managers get the token, so only they can copy the link.
        var link = CanManage ? _detail?.ShareToken : null;
        var hasLink = link is { Length: > 0 };
        _shareLink.IsEnabled = CanManage && !_busy && (hasLink || !offline);
        _shareLink.Content = hasLink ? "Copy share link" : "Create a share link";
        ToolTip.SetTip(_shareLink, !CanManage ? $"Only the owner, or somebody with full access, can hand out a link to this {Thing}."
            : hasLink ? "Copy the live link to the clipboard"
            : offline ? "Creating a link writes to the server, which is not answering."
            : "Create a link that grants access to whoever redeems it");
        _revokeLink.IsVisible = hasLink;
        _revokeLink.IsEnabled = hasLink && !offline && !_busy;
        ToolTip.SetTip(_revokeLink, "Stop the link working. Anybody who already redeemed it keeps what it gave them.");
        _shareLinkLabel.Text = hasLink ? "A link is live: " + SharingHubService.LinkFor(link!) : "";

        // Pending invitations carry tokens, so only managers see them (the server answers 403 to anyone else).
        _pendingPanel.IsVisible = CanManage;

        var owner = _detail?.OwnerUsername ?? "The owner";
        _leavePanel.IsVisible = IsDirectCollaborator;
        _leave.IsEnabled = !offline && !_busy;
        ToolTip.SetTip(_leave, offline ? "Leaving writes to the server, which is not answering." : $"Give back the access {owner} gave you");
        _leaveNote.Text = $"{owner} added you to this {Thing}. Leaving gives that access back.";
    }

    private void Busy(bool busy, string? done)
    {
        _busy = busy;
        _bar.IsVisible = busy;
        if (busy) SetLine(_status, done ?? "Working...", false);
        else if (done is not null) SetLine(_status, done, false);
        ApplyChrome();
    }

    private async Task FailAsync(string what, Exception ex)
    {
        AppLog.LogError(nameof(BundleDetailPage), ex);
        if (ex is OperationCanceledException) return;
        var sentence = ContentBundleService.Explain(ex, "the server refused the request");
        SetLine(_status, $"{what} - {sentence}", true);
        await MainWindow.Current.AlertAsync(what, sentence);
    }
}
