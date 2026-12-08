using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.HostedUi;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>
/// The "Manage" page for a mod hosted on this CloudLauncher server: its editable overview and
/// compatibility, its collaborators, and the list of uploaded versions with per-version actions. The
/// Windows launcher's ModDetailView.
/// </summary>
/// <remarks>Edits mark the page dirty: Save is only enabled when there is something to save, Ctrl+S saves,
/// and Back asks first while dirty. Permissions mirror the server: details, icon, deleting the mod and
/// deleting a version are the owner's; publishing and correcting versions needs UploadShared; sharing
/// needs ManageCollaborators; installing needs Download. A disabled control says which grant it needs.</remarks>
public sealed class ModDetailPage : UserControl, IShellPage
{
    private const long MaxIconBytes = 1024 * 1024;

    private readonly Guid _modId;
    private HostedModDetail? _mod;
    private bool _suppressDirty;
    private bool _dirty;
    private bool _isOwner;
    private bool _busy;

    private readonly Image _iconImage = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _iconFallback = Text("", "h1");
    private readonly Border _iconWell = new() { Width = 64, Height = 64, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 16, 0) };
    private readonly TextBlock _nameLabel = Text("", "h2", trim: true);
    private readonly StackPanel _visibilityHost = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _meta = Text("", "muted");
    private readonly TextBlock _slug = Text("", "caption");
    private readonly Button _leave = new() { Content = "Leave...", IsVisible = false };
    private readonly Button _deleteMod = new() { Content = "Delete mod..." };
    private readonly StackPanel _iconActions = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, IsVisible = false };
    private readonly Button _changeIcon = new() { Content = "Change icon..." };
    private readonly Button _removeIcon = new() { Content = "Remove" };

    private readonly TextBox _name = Box(128);
    private readonly TextBox _summary = Box(512);
    private readonly TextBox _description = Box(4096, multiline: true, minHeight: 90, maxHeight: 220);
    private readonly ComboBox _visibility = VisibilityBox();
    private readonly TextBox _mcVersions = Box(256);
    private readonly LoaderBoxes _loaders = new();
    private readonly TextBlock _saveStatus = Text("", "caption", wrap: true);
    private readonly Button _permissions = new() { Content = "Manage collaborators..." };
    private readonly Button _save = new() { Content = "Save", IsEnabled = false };

    private readonly TextBlock _versionsHeader = Text("Versions", "h3");
    private readonly Button _uploadVersion = new() { Content = "Upload version" };
    private readonly StackPanel _versionList = new();
    private readonly StackPanel _versionsEmpty = new() { Margin = new Thickness(0, 10, 0, 0), IsVisible = false };
    private readonly TextBlock _versionsEmptyHint = Text("Until a jar is uploaded this mod cannot be installed anywhere - Upload version publishes the first one.", "caption", wrap: true);

    private readonly TextBlock _statusLabel = Text("", "caption", wrap: true);
    private readonly ProgressBar _busyBar = new() { Height = 3, IsVisible = false, IsIndeterminate = true, Minimum = 0, Maximum = 100 };

    public ModDetailPage(Guid modId)
    {
        _modId = modId;
        Build();
        _ = ReloadAsync();
    }

    public ShellNav Nav => ShellNav.Sharing;

    private void Build()
    {
        var back = new Button { Content = "", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-8, 0, 8, 0) };
        back.Classes.Add("icon");
        ToolTip.SetTip(back, "Back");
        back.Click += async (_, _) => await GoBackAsync();

        // Icon well: drop a png/jpg on it or use Change icon. The letter tile shows through without one.
        ContentLibraryUi.Res(_iconFallback, TextBlock.ForegroundProperty, "TextTertiaryBrush");
        _iconFallback.HorizontalAlignment = HorizontalAlignment.Center;
        _iconWell.Classes.Add("tile");
        _iconWell.Child = new Grid { Children = { _iconFallback, _iconImage } };
        ToolTip.SetTip(_iconWell, "Drop a .png or .jpg here to use it as this mod's icon");
        DragDrop.SetAllowDrop(_iconWell, true);
        _iconWell.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = _isOwner && ImageDropped(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        _iconWell.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.Handled = true;
            try { if (_isOwner && ImageDropped(e) is { } path) await UploadIconAsync(path); }
            catch (Exception ex) { Fail("Could not set the icon: " + ex.Message, ex); }
        });

        _leave.Classes.Add("ghost");
        _deleteMod.Classes.Add("danger");
        _leave.Click += async (_, _) => await LeaveAsync();
        _deleteMod.Click += async (_, _) => await DeleteModAsync();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _leave, _deleteMod } };
        var topRight = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
            Children = { _visibilityHost, actions }
        };
        DockPanel.SetDock(topRight, Dock.Right);
        topRight.Margin = new Thickness(12, 0, 0, 0);
        var nameRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { topRight, _nameLabel } };

        _changeIcon.Click += async (_, _) => await ChooseIconAsync();
        _removeIcon.Click += async (_, _) => await RemoveIconAsync();
        ToolTip.SetTip(_changeIcon, "Pick a .png or .jpg, up to 1 MB");
        ToolTip.SetTip(_removeIcon, "Go back to the letter tile");
        _removeIcon.Classes.Add("ghost");
        _iconActions.Children.Add(_changeIcon);
        _iconActions.Children.Add(_removeIcon);
        ToolTip.SetTip(_slug, "The mod's stable identifier on this server");
        ContentLibraryUi.Res(_slug, TextBlock.ForegroundProperty, "TextTertiaryBrush");
        _slug.Margin = new Thickness(0, 2, 0, 0);

        var heroText = new StackPanel { Children = { nameRow, _meta, _slug, _iconActions } };
        _iconActions.Margin = new Thickness(0, 10, 0, 0);
        var heroInner = new DockPanel { Children = { _iconWell, heroText } };
        DockPanel.SetDock(_iconWell, Dock.Left);
        var hero = new Border { Padding = new Thickness(20), Margin = new Thickness(0, 0, 0, 16), Child = new DockPanel { Children = { back, heroInner } } };
        hero.Classes.Add("card");
        DockPanel.SetDock(back, Dock.Left);

        // Overview
        ToolTip.SetTip(_name, "The name shown wherever this mod is listed");
        ToolTip.SetTip(_mcVersions, "Comma-separated, e.g. 1.20.1, 1.21.1");
        var compatTitle = Text("Compatibility", "caption");
        compatTitle.FontWeight = FontWeight.SemiBold;
        var compatNote = Text("What this mod advertises overall. An instance can only install it when both lines match, and an uploaded version can narrow it further.", "caption", wrap: true);
        compatNote.Margin = new Thickness(0, 2, 0, 8);
        ContentLibraryUi.Res(compatNote, TextBlock.ForegroundProperty, "TextTertiaryBrush");
        var compat = new Border
        {
            Padding = new Thickness(12),
            Margin = new Thickness(0, 2, 0, 12),
            Child = new StackPanel
            {
                Children =
                {
                    compatTitle, compatNote,
                    Field("Minecraft versions", _mcVersions, margin: new Thickness(0, 0, 0, 10)),
                    Field("Loaders", _loaders.Row, margin: new Thickness(0))
                }
            }
        };
        compat.Classes.Add("well");

        _permissions.Click += async (_, _) => await EditPermissionsAsync();
        _save.Classes.Add("primary");
        _save.Click += async (_, _) => await SaveAsync();
        ToolTip.SetTip(_save, "Save changes (Ctrl+S)");
        var overviewButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _permissions, _save } };
        DockPanel.SetDock(overviewButtons, Dock.Right);
        var overviewFooter = new DockPanel { Children = { overviewButtons, _saveStatus } };

        var overviewTitle = Text("Overview", "h3");
        overviewTitle.Margin = new Thickness(0, 0, 0, 8);
        var overview = new Border
        {
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = new StackPanel
            {
                Children =
                {
                    overviewTitle,
                    Field("Name", _name), Field("Summary", _summary), Field("Description", _description),
                    Field("Visibility", _visibility), compat, overviewFooter
                }
            }
        };
        overview.Classes.Add("card");

        _name.TextChanged += (_, _) => MarkDirty();
        _summary.TextChanged += (_, _) => MarkDirty();
        _description.TextChanged += (_, _) => MarkDirty();
        _mcVersions.TextChanged += (_, _) => MarkDirty();
        _visibility.SelectionChanged += (_, _) => MarkDirty();
        _loaders.Changed += MarkDirty;

        // Versions
        _uploadVersion.Classes.Add("primary");
        _uploadVersion.Click += async (_, _) => await UploadVersionAsync();
        DockPanel.SetDock(_uploadVersion, Dock.Right);
        var versionsTop = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { _uploadVersion, _versionsHeader } };
        var emptyText = Text("No versions uploaded yet.", "muted");
        _versionsEmptyHint.Margin = new Thickness(0, 4, 0, 0);
        _versionsEmpty.Children.Add(emptyText);
        _versionsEmpty.Children.Add(_versionsEmptyHint);
        var versions = new Border
        {
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = new StackPanel { Children = { versionsTop, _versionList, _versionsEmpty } }
        };
        versions.Classes.Add("card");

        _busyBar.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(_busyBar, Dock.Bottom);
        var statusRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0), Children = { _busyBar, _statusLabel } };

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel { Margin = new Thickness(28, 22, 28, 28), Children = { hero, overview, versions, statusRow } }
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control && _save.IsEnabled)
            {
                _ = SaveAsync();
                e.Handled = true;
            }
        };
    }

    // ── loading ──────────────────────────────────────────────────────────────

    private async Task ReloadAsync()
    {
        try
        {
            _mod = await App.State.Api.GetModAsync(_modId);
            ApplyMod();
        }
        catch (Exception ex) { Fail("Failed to load: " + ex.Message, ex); }
    }

    /// <summary>Shows a mod already read (the harness feeds versions the fake server has none of).</summary>
    public void Show(HostedModDetail mod)
    {
        _mod = mod;
        ApplyMod();
    }

    private void ApplyMod()
    {
        if (_mod is null) return;
        _suppressDirty = true;
        try
        {
            _nameLabel.Text = _mod.Name;
            _visibilityHost.Children.Clear();
            _visibilityHost.Children.Add(VisibilityPill(_mod.Visibility.ToString()));
            _meta.Text = $"by {_mod.OwnerUsername} · {_mod.Versions.Count} version{(_mod.Versions.Count == 1 ? "" : "s")} · updated {_mod.UpdatedAt.LocalDateTime:d}";
            _slug.Text = _mod.Slug;

            _isOwner = App.State.Settings.UserId == _mod.OwnerId;
            _name.Text = _mod.Name;
            _summary.Text = _mod.Summary ?? "";
            _description.Text = _mod.Description ?? "";
            _visibility.SelectedIndex = (int)_mod.Visibility;
            _mcVersions.Text = _mod.McVersionsCsv ?? "";
            _loaders.Set(_mod.LoadersCsv);

            _name.IsReadOnly = !_isOwner;
            _summary.IsReadOnly = !_isOwner;
            _description.IsReadOnly = !_isOwner;
            _mcVersions.IsReadOnly = !_isOwner;
            _visibility.IsEnabled = _isOwner;
            _loaders.IsEnabled = _isOwner;
            _save.IsVisible = _isOwner;
            ApplyPermissions();

            _versionsHeader.Text = _mod.Versions.Count == 0 ? "Versions" : $"Versions ({_mod.Versions.Count})";
            RebuildVersions();
            _versionsEmpty.IsVisible = _mod.Versions.Count == 0;
            _versionsEmptyHint.IsVisible = CanUpload;

            _iconFallback.Text = string.IsNullOrWhiteSpace(_mod.Name) ? "?" : _mod.Name.Trim()[0].ToString().ToUpperInvariant();
            _iconActions.IsVisible = _isOwner;
            _removeIcon.IsEnabled = _mod.IconBlobHash is not null;
            // Not awaited: a slow or missing icon should not hold up the editable fields.
            _ = LoadIconAsync(_mod.Id, _mod.IconBlobHash);

            MarkClean();
            // Non-owners have no Save, so the status line says whose mod this is and what they may do.
            _saveStatus.Text = _isOwner ? "" : AccessNote("mod", _mod.OwnerUsername, CanDownload, CanUpload, CanManage, "install it");
        }
        finally { _suppressDirty = false; }
    }

    // ── permissions ──────────────────────────────────────────────────────────

    private PackPermissions Granted => _mod?.EffectivePermissions ?? PackPermissions.None;
    private bool CanManage => _isOwner || Granted.HasFlag(PackPermissions.ManageCollaborators);
    private bool CanUpload => _isOwner || Granted.HasFlag(PackPermissions.UploadShared);
    private bool CanDownload => _isOwner || Granted.HasFlag(PackPermissions.Download);

    /// <summary>True for someone on the mod's own collaborator list, the only access they can give back
    /// from here. Access through a team or a public mod is not theirs to leave.</summary>
    private bool IsDirectCollaborator =>
        !_isOwner && _mod is { } mod && App.State.Settings.UserId is { } me && mod.Collaborators.Any(c => c.UserId == me);

    private void ApplyPermissions()
    {
        if (_mod is null) return;
        var owner = _mod.OwnerUsername;

        _permissions.IsEnabled = CanManage;
        ToolTip.SetTip(_permissions, CanManage
            ? "Choose who can see, install, publish to or manage this mod"
            : $"Only {owner}, or somebody {owner} gave full access to, can change who has this mod.");

        _uploadVersion.IsEnabled = CanUpload;
        ToolTip.SetTip(_uploadVersion, CanUpload
            ? "Publish a new jar with its own changelog, channel and compatibility"
            : $"You can see this mod but not publish versions of it. Ask {owner} for upload access.");

        _deleteMod.IsEnabled = _isOwner;
        ToolTip.SetTip(_deleteMod, _isOwner
            ? "Permanently delete this mod and every version uploaded to it"
            : $"Only {owner} can delete this mod.");

        _leave.IsVisible = IsDirectCollaborator;
        _leave.IsEnabled = true;
        ToolTip.SetTip(_leave, $"Give back the access {owner} gave you. Anything you installed stays where it is.");
    }

    private async Task LeaveAsync()
    {
        if (_mod is null || App.State.Settings.UserId is not { } me || !IsDirectCollaborator) return;
        var mod = _mod;
        try
        {
            var ok = await MessageCard.ConfirmAsync(MainWindow.Current, "Leave mod",
                $"Leave {mod.Name}? You lose the access {mod.OwnerUsername} gave you, and only they can "
                + "give it back. Anything you already installed stays where it is. If one of your teams "
                + "also has this mod, you keep what the team gives.", "Leave", "Cancel", danger: true);
            if (!ok) return;

            _leave.IsEnabled = false;
            await App.State.Api.RemoveModCollaboratorAsync(mod.Id, me);
        }
        catch (Exception ex)
        {
            _leave.IsEnabled = true;
            Fail("Could not leave: " + ContentBundleService.Explain(ex, ex.Message), ex);
            return;
        }

        try
        {
            _mod = await App.State.Api.GetModAsync(_modId);
            ApplyMod();
            Okay($"You left {mod.Name}. What is left comes from a team or from it being public.");
        }
        catch (Exception ex)
        {
            // Nothing left to show: the mod was only ever shared with this person directly.
            AppLog.LogError("ModDetailPage.Leave", ex);
            MarkClean();
            MainWindow.Current.GoBack();
        }
    }

    // ── icon ─────────────────────────────────────────────────────────────────

    /// <summary>Shows the mod's icon, falling back to the letter tile. Fetched through the API client
    /// (the icon route needs auth for anything non-public). The mod id is re-checked before assigning,
    /// so a late fetch cannot paint over the current mod's icon.</summary>
    private async Task LoadIconAsync(Guid modId, string? iconBlobHash)
    {
        _iconImage.Source = null;
        if (iconBlobHash is null) return;
        try
        {
            var path = await App.State.Api.GetModIconFileAsync(modId, iconBlobHash);
            if (path is null || _mod?.Id != modId) return;
            _iconImage.Source = new Bitmap(path);
        }
        catch (Exception ex) { AppLog.LogError("ModDetailPage.LoadIcon", ex); }
    }

    private async Task ChooseIconAsync()
    {
        try
        {
            var path = await PickImageAsync(this, "Pick an icon for this mod");
            if (path is not null) await UploadIconAsync(path);
        }
        catch (Exception ex) { Fail("Could not set the icon: " + ex.Message, ex); }
    }

    private async Task UploadIconAsync(string filePath)
    {
        if (_mod is null || !_isOwner) return;
        var info = new FileInfo(filePath);
        if (info.Length > MaxIconBytes)
        {
            Fail($"That image is {info.Length / 1024} KB. Icons have to be 1024 KB or smaller.", null);
            return;
        }

        SetBusy(true, "Uploading icon...");
        _changeIcon.IsEnabled = false;
        try
        {
            await App.State.Api.UploadModIconAsync(_mod.Id, filePath);
            await ReloadAsync();
            Okay("Icon updated.");
        }
        catch (Exception ex) { Fail("Icon upload failed: " + ex.Message, ex); }
        finally
        {
            SetBusy(false, null);
            _changeIcon.IsEnabled = true;
        }
    }

    private async Task RemoveIconAsync()
    {
        if (_mod is null || !_isOwner) return;
        try
        {
            var ok = await MessageCard.ConfirmAsync(MainWindow.Current, "Remove icon",
                $"Go back to the letter tile for {_mod.Name}?", "Remove", "Cancel");
            if (!ok) return;

            _removeIcon.IsEnabled = false;
            await App.State.Api.DeleteModIconAsync(_mod.Id);
            await ReloadAsync();
            Okay("Icon removed.");
        }
        catch (Exception ex)
        {
            _removeIcon.IsEnabled = true;
            Fail("Could not remove the icon: " + ex.Message, ex);
        }
    }

    // ── dirty tracking ───────────────────────────────────────────────────────

    private void MarkDirty()
    {
        if (_suppressDirty || !_isOwner) return;
        _dirty = true;
        _save.IsEnabled = true;
        // "Saved." belongs to the previous save, not to what is on screen now.
        _saveStatus.Text = "Unsaved changes";
    }

    private void MarkClean()
    {
        _dirty = false;
        _save.IsEnabled = false;
    }

    /// <summary>Back: an owner with unsaved edits is asked first.</summary>
    private async Task GoBackAsync()
    {
        if (_dirty)
        {
            var discard = await MessageCard.ConfirmAsync(MainWindow.Current, "Unsaved changes",
                $"Discard your changes to {_mod?.Name ?? "this mod"}?", "Discard", "Keep editing", danger: true);
            if (!discard) return;
            MarkClean();
        }
        MainWindow.Current.GoBack();
    }

    // ── overview ─────────────────────────────────────────────────────────────

    private async Task SaveAsync()
    {
        if (_mod is null) return;
        var name = (_name.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            _saveStatus.Text = "A mod needs a name.";
            _name.Focus();
            return;
        }

        var req = new UpdateModRequest(name, _summary.Text, _description.Text, VisibilityOf(_visibility),
            NormalizeCsv(_mcVersions.Text), _loaders.Csv());

        _saveStatus.Text = "Saving...";
        _save.IsEnabled = false;
        try
        {
            await App.State.Api.UpdateModAsync(_mod.Id, req);
            await ReloadAsync();
            _saveStatus.Text = "Saved.";
            SetLine(_statusLabel, "", false);
        }
        catch (Exception ex)
        {
            AppLog.LogError("ModDetailPage.Save", ex);
            _saveStatus.Text = "Error: " + ex.Message;
            _save.IsEnabled = true;
        }
    }

    private async Task EditPermissionsAsync()
    {
        if (_mod is null || !CanManage) return;
        try { await PermissionsCard.ShowAsync(PermissionsCard.ForMod(_mod)); }
        catch (Exception ex) { Fail("Could not open the collaborators: " + ex.Message, ex); }
        await ReloadAsync();
    }

    private async Task DeleteModAsync()
    {
        if (_mod is null || !_isOwner) return;
        try
        {
            var versions = _mod.Versions.Count;
            var consequence = versions == 0
                ? "It has no uploaded versions."
                : $"Its {versions} uploaded version{(versions == 1 ? "" : "s")} will stop being downloadable for everyone it is shared with.";
            var ok = await MessageCard.ConfirmAsync(MainWindow.Current, "Delete mod",
                $"Delete {_mod.Name}? {consequence} This cannot be undone.", "Delete", "Cancel", danger: true);
            if (!ok) return;

            _deleteMod.IsEnabled = false;
            await App.State.Api.DeleteModAsync(_mod.Id);
            // Nothing left for this page to show; go back to whatever opened it.
            MarkClean();
            MainWindow.Current.GoBack();
        }
        catch (Exception ex)
        {
            _deleteMod.IsEnabled = true;
            Fail("Delete failed: " + ex.Message, ex);
        }
    }

    // ── versions ─────────────────────────────────────────────────────────────

    private void RebuildVersions()
    {
        _versionList.Children.Clear();
        if (_mod is null) return;
        var hint = CanDownload
            ? "Copy this jar into one of your instances"
            : $"You can see this mod but not download it. Ask {_mod.OwnerUsername} for download access.";
        foreach (var v in _mod.Versions.OrderByDescending(v => v.PublishedAt))
            _versionList.Children.Add(BuildVersionRow(v, hint));
    }

    private Control BuildVersionRow(HostedModVersionInfo v, string downloadHint)
    {
        var compat = string.Join(" · ", new[] { v.McVersionsCsv, v.LoadersCsv }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var meta = $"{v.FileName} · {FormatSize(v.FileSize)} · {TimeFormat.Date(v.PublishedAt)}" + (compat.Length == 0 ? "" : " · " + compat);

        var title = Text(v.VersionString, null, trim: true);
        title.FontWeight = FontWeight.SemiBold;
        var metaLine = Text(meta, "caption", trim: true);
        metaLine.Margin = new Thickness(0, 2, 0, 0);
        var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0), Children = { title, metaLine } };

        var channel = Pill(v.ReleaseChannel);
        channel.Margin = new Thickness(0, 0, 8, 0);
        channel.VerticalAlignment = VerticalAlignment.Center;

        var changelogBox = new Border
        {
            Margin = new Thickness(0, 8, 0, 2),
            Padding = new Thickness(10),
            IsVisible = false,
            Child = Text(string.IsNullOrWhiteSpace(v.Changelog) ? "(no changelog for this version)" : v.Changelog!, "caption", wrap: true)
        };
        changelogBox.Classes.Add("well");
        var chevron = IconBtn("", "Show the changelog for this version", () => { });
        chevron.Margin = new Thickness(0, 0, 4, 0);
        chevron.RenderTransformOrigin = RelativePoint.Center;
        chevron.Click += (_, _) =>
        {
            changelogBox.IsVisible = !changelogBox.IsVisible;
            // The pixel font has no down chevron: turn the right one a quarter when it is open.
            chevron.RenderTransform = changelogBox.IsVisible ? new RotateTransform(90) : null;
        };

        var install = Tiny("Install", "primary", () => _ = InstallAsync(v), downloadHint);
        install.IsEnabled = CanDownload;
        install.Margin = new Thickness(0, 0, 4, 0);

        var more = IconBtn("", "More actions", () => { });
        var menuItems = () => VersionMenu(v);
        more.Click += (_, _) => OpenMenu(more, menuItems());

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto") };
        Grid.SetColumn(channel, 1);
        Grid.SetColumn(chevron, 2);
        Grid.SetColumn(install, 3);
        Grid.SetColumn(more, 4);
        grid.Children.Add(info);
        grid.Children.Add(channel);
        grid.Children.Add(chevron);
        grid.Children.Add(install);
        grid.Children.Add(more);

        var row = new Border
        {
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 1),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new StackPanel { Children = { grid, changelogBox } }
        };
        ContentLibraryUi.Res(row, Border.BorderBrushProperty, "BorderSubtleBrush");
        ContentLibraryUi.Res(row, Border.BackgroundProperty, "Surface1Brush");
        row.ContextMenu = new ContextMenu();
        row.ContextMenu.Opening += (_, _) =>
        {
            row.ContextMenu.Items.Clear();
            foreach (var item in menuItems()) row.ContextMenu.Items.Add(item);
        };
        return row;
    }

    private List<Control> VersionMenu(HostedModVersionInfo v)
    {
        var items = new List<Control>
        {
            MenuRow("View changelog", () => _ = ViewChangelogAsync(v)),
            MenuRow("Install to instance...", () => _ = InstallAsync(v), enabled: CanDownload),
            MenuRow("Save as...", () => _ = SaveVersionAsAsync(v), enabled: CanDownload),
            new Separator(),
            MenuRow("Copy version string", () => _ = CopyAsync2(v.VersionString, $"Copied {v.VersionString}.")),
            MenuRow("Copy SHA-256", () => _ = CopyAsync2(v.BlobHash, "Copied the file's SHA-256."))
        };
        // Editing a version goes with publishing one; deleting one stays with the owner, as on the server.
        if (CanUpload || _isOwner) items.Add(new Separator());
        if (CanUpload)
            items.Add(MenuRow("Edit details...", () => _ = EditVersionAsync(v),
                tip: "Correct the version string, channel, changelog or compatibility - the file stays as it is"));
        if (_isOwner) items.Add(MenuRow("Delete version...", () => _ = DeleteVersionAsync(v)));
        return items;
    }

    private async Task CopyAsync2(string text, string done)
    {
        if (await CopyAsync(this, text)) Okay(done);
        else Fail("The clipboard is not available.", null);
    }

    private async Task ViewChangelogAsync(HostedModVersionInfo v)
    {
        if (_mod is null) return;
        try { await HostedChangelogCard.ShowAsync(_mod.Name, v.VersionString, v.Changelog); }
        catch (Exception ex) { Fail("Could not open the changelog: " + ex.Message, ex); }
    }

    private async Task UploadVersionAsync()
    {
        if (_mod is null || !CanUpload) return;
        try
        {
            var created = await UploadModVersionCard.ShowAsync(_mod);
            if (created is null) return;
            Okay($"Uploaded {created.VersionString}.");
            await ReloadAsync();
        }
        catch (Exception ex) { Fail("Upload failed: " + ex.Message, ex); }
    }

    private async Task EditVersionAsync(HostedModVersionInfo v)
    {
        if (_mod is null || !CanUpload) return;
        try
        {
            var updated = await UploadModVersionCard.ShowEditAsync(_mod, v);
            if (updated is null) return;
            Okay($"Updated {updated.VersionString}.");
            await ReloadAsync();
        }
        catch (Exception ex) { Fail("Could not save the version: " + ex.Message, ex); }
    }

    private async Task DeleteVersionAsync(HostedModVersionInfo v)
    {
        if (_mod is null || !_isOwner) return;
        try
        {
            var ok = await MessageCard.ConfirmAsync(MainWindow.Current, "Delete version",
                $"Delete {v.VersionString} of {_mod.Name}? Anyone who has not installed it yet will no longer be able to.",
                "Delete", "Cancel", danger: true);
            if (!ok) return;

            await App.State.Api.DeleteModVersionAsync(_mod.Id, v.Id);
            Okay($"Deleted {v.VersionString}.");
            await ReloadAsync();
        }
        catch (Exception ex) { Fail("Delete failed: " + ex.Message, ex); }
    }

    // ── install ──────────────────────────────────────────────────────────────

    private async Task InstallAsync(HostedModVersionInfo v)
    {
        if (_mod is null || _busy) return;
        if (!CanDownload) { Fail($"You can see this mod but not download it. Ask {_mod.OwnerUsername} for download access.", null); return; }
        _busy = true;
        try
        {
            var pack = await PickTargetPackAsync(v);
            if (pack is null) return;

            var folder = ModsFolderFor(pack);
            if (UniqueFilePath(folder, v.FileName) is not { } dest)
            {
                AppLog.Log(nameof(ModDetailPage), $"Did not install {_mod.Name}: the hosted file name is not a usable file name: {v.FileName}");
                Fail("Install failed: this version's file name cannot be used.", null);
                return;
            }
            SetBusy(true, $"Installing {v.FileName} to {pack.Name}...");
            await DownloadToFileAsync(v, dest, $"Installing {v.FileName} to {pack.Name}");
            Okay($"Installed {Path.GetFileName(dest)} to {pack.Name}.");
        }
        catch (Exception ex) { Fail("Install failed: " + ex.Message, ex); }
        finally
        {
            SetBusy(false, null);
            _busy = false;
        }
    }

    private async Task SaveVersionAsAsync(HostedModVersionInfo v)
    {
        if (_mod is null || _busy) return;
        if (!CanDownload) { Fail($"You can see this mod but not download it. Ask {_mod.OwnerUsername} for download access.", null); return; }
        _busy = true;
        try
        {
            // The suggested name comes from the uploader, so only a plain file name is offered.
            var path = await PickSaveAsync(this, "Save this version",
                PathSafety.IsSafeFileName(v.FileName) ? v.FileName : "mod.jar", "Mod jars", "*.jar");
            if (path is null) return;

            SetBusy(true, $"Saving {v.FileName}...");
            await DownloadToFileAsync(v, path, $"Saving {v.FileName}");
            Okay("Saved to " + path);
        }
        catch (Exception ex) { Fail("Download failed: " + ex.Message, ex); }
        finally
        {
            SetBusy(false, null);
            _busy = false;
        }
    }

    /// <summary>Streams one version to a file, driving the page's bar. Determinate whenever the response
    /// has a length, throttled to whole percents.</summary>
    private async Task DownloadToFileAsync(HostedModVersionInfo v, string destination, string what)
    {
        if (_mod is null) return;
        var lastPercent = -1;
        var progress = new Progress<(long done, long total)>(p =>
        {
            if (p.total <= 0)
            {
                _busyBar.IsIndeterminate = true;
                SetLine(_statusLabel, $"{what}... {FormatSize(p.done)}", false);
                return;
            }
            var percent = (int)(p.done * 100 / p.total);
            if (percent == lastPercent) return;
            lastPercent = percent;
            _busyBar.IsIndeterminate = false;
            _busyBar.Value = percent;
            SetLine(_statusLabel, $"{what}... {FormatSize(p.done)} of {FormatSize(p.total)}", false);
        });

        try
        {
            await using var stream = await App.State.Api.DownloadModVersionAsync(_mod.Id, v.Id, progress: progress);
            await using var fs = File.Create(destination);
            await stream.CopyToAsync(fs);
        }
        finally
        {
            _busyBar.IsIndeterminate = true;
            _busyBar.Value = 0;
        }
    }

    /// <summary>Asks which instance a jar should go into, offering only instances this build can run in.</summary>
    private async Task<PackSummary?> PickTargetPackAsync(HostedModVersionInfo version)
    {
        var packs = await App.State.Api.ListPacksAsync();
        if (packs.Count == 0)
        {
            await MainWindow.Current.AlertAsync("No instance", "Create an instance before installing mods.");
            return null;
        }

        var candidates = packs.Where(p => MatchesPack(version, p)).ToList();
        if (candidates.Count == 0)
        {
            await MainWindow.Current.AlertAsync("No compatible instance",
                $"No instance matches {version.VersionString}. It needs a non-empty Fabric, Forge, NeoForge or Quilt instance on a Minecraft version this build supports.");
            return null;
        }

        return await ContentLibraryUi.PickInstanceAsync("Install mod to...",
            "Only instances matching this version's Minecraft version and loader are shown.", candidates, "Install");
    }

    /// <summary>A version's own compatibility wins; where it says nothing, the mod's CSVs apply.</summary>
    private bool MatchesPack(HostedModVersionInfo version, PackSummary pack)
    {
        if (pack.IsEmpty || string.IsNullOrWhiteSpace(pack.MinecraftVersion) || pack.Loader == LoaderKind.None) return false;
        var mcCsv = string.IsNullOrWhiteSpace(version.McVersionsCsv) ? _mod?.McVersionsCsv : version.McVersionsCsv;
        var loadersCsv = string.IsNullOrWhiteSpace(version.LoadersCsv) ? _mod?.LoadersCsv : version.LoadersCsv;
        return CsvContains(mcCsv, pack.MinecraftVersion!) && CsvContains(loadersCsv, pack.Loader.ToString().ToLowerInvariant());
    }

    private static string ModsFolderFor(PackSummary pack)
    {
        App.State.Packs.EnsurePackFolder(pack.Id, pack.Name, pack.IsShared);
        var folder = Path.Combine(App.State.Packs.GameDir(pack.Id, pack.Name), "mods");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>A writable path in the folder for the file name, never overwriting an installed jar.
    /// Null when the name, once cleaned, is still not a plain file name.</summary>
    private static string? UniqueFilePath(string folder, string fileName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string((fileName ?? "mod.jar").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(clean)) clean = "mod.jar";
        if (!clean.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) clean += ".jar";
        if (PathSafety.ResolveFileName(folder, clean) is null) return null;

        var candidate = Path.Combine(folder, clean);
        var stem = Path.GetFileNameWithoutExtension(clean);
        var ext = Path.GetExtension(clean);
        var n = 2;
        while (File.Exists(candidate)) candidate = Path.Combine(folder, $"{stem}-{n++}{ext}");
        return candidate;
    }

    // ── small helpers ────────────────────────────────────────────────────────

    private void Okay(string text) => SetLine(_statusLabel, text, false);

    private void Fail(string text, Exception? ex)
    {
        if (ex is not null) AppLog.LogError("ModDetailPage", ex);
        SetLine(_statusLabel, text, true);
    }

    private void SetBusy(bool busy, string? message)
    {
        _busyBar.IsVisible = busy;
        if (message is not null) SetLine(_statusLabel, message, false);
    }
}
