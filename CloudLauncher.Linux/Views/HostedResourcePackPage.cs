using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.HostedUi;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>The management page for a hosted resource pack: overview, visibility and uploaded
/// versions. The Windows launcher's ResourcePackDetailView.</summary>
/// <remarks>Each control is enabled by the grant the server checks for it: owner for the overview and
/// deletes, UploadShared to upload, ManageCollaborators to share and Download to save a version. A
/// disabled control says why.</remarks>
public sealed class HostedResourcePackPage : UserControl, IShellPage
{
    private readonly Guid _packId;
    private HostedResourcePackDetail? _pack;
    private bool _isOwner;

    private readonly TextBlock _nameLabel = Text("", "h2", trim: true);
    private readonly StackPanel _visibilityHost = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _meta = Text("", "muted");
    private readonly TextBox _name = Box(128);
    private readonly TextBox _summary = Box(512);
    private readonly TextBox _description = Box(4096, multiline: true, minHeight: 90, maxHeight: 220);
    private readonly TextBox _mcVersions = Box(256);
    private readonly ComboBox _visibility = VisibilityBox();
    private readonly TextBlock _saveStatus = Text("", "caption", wrap: true);
    private readonly Button _save = new() { Content = "Save" };
    private readonly Button _permissions = new() { Content = "Manage collaborators..." };
    private readonly Button _deletePack = new() { Content = "Delete resource pack..." };
    private readonly Button _leave = new() { Content = "Leave...", IsVisible = false };
    private readonly Button _uploadVersion = new() { Content = "Upload version (.zip)" };
    private readonly StackPanel _versionList = new();
    private readonly TextBlock _versionsEmpty = Text("No versions uploaded yet.", "muted");
    private readonly TextBlock _statusLabel = Text("", "caption", wrap: true);

    public HostedResourcePackPage(Guid id)
    {
        _packId = id;
        Build();
        _ = ReloadAsync();
    }

    public ShellNav Nav => ShellNav.Sharing;

    private void Build()
    {
        var back = new Button { Content = "", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-8, 0, 8, 0) };
        back.Classes.Add("icon");
        ToolTip.SetTip(back, "Back");
        back.Click += (_, _) => MainWindow.Current.GoBack();

        DockPanel.SetDock(_visibilityHost, Dock.Right);
        var nameRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { _visibilityHost, _nameLabel } };
        var hero = new Border
        {
            Padding = new Thickness(20),
            Margin = new Thickness(0, 0, 0, 16),
            Child = new DockPanel { Children = { back, new StackPanel { Children = { nameRow, _meta } } } }
        };
        hero.Classes.Add("card");
        DockPanel.SetDock(back, Dock.Left);

        ToolTip.SetTip(_name, "The name collaborators see. 1-128 characters.");
        ToolTip.SetTip(_mcVersions, "Comma-separated, e.g. 1.21.1, 1.21 - this is what decides which instances can install it");
        _save.Classes.Add("primary");
        _deletePack.Classes.Add("danger");
        _leave.Classes.Add("ghost");
        _save.Click += async (_, _) => await SaveAsync();
        _permissions.Click += async (_, _) => await EditPermissionsAsync();
        _deletePack.Click += async (_, _) => await DeletePackAsync();
        _leave.Click += async (_, _) => await LeaveAsync();
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _leave, _deletePack, _permissions, _save }
        };
        DockPanel.SetDock(buttons, Dock.Right);
        var footer = new DockPanel { Children = { buttons, _saveStatus } };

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
                    Field("Minecraft versions", _mcVersions), Field("Visibility", _visibility), footer
                }
            }
        };
        overview.Classes.Add("card");

        _uploadVersion.Classes.Add("primary");
        _uploadVersion.Click += async (_, _) => await UploadVersionAsync();
        DockPanel.SetDock(_uploadVersion, Dock.Right);
        var versionsTop = new DockPanel
        {
            Margin = new Thickness(0, 0, 0, 8),
            Children = { _uploadVersion, Text("Versions", "h3") }
        };
        _versionsEmpty.Margin = new Thickness(0, 10, 0, 0);
        _versionsEmpty.IsVisible = false;
        var versions = new Border
        {
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = new StackPanel { Children = { versionsTop, _versionList, _versionsEmpty } }
        };
        versions.Classes.Add("card");

        _statusLabel.Margin = new Thickness(0, 4, 0, 0);
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel { Margin = new Thickness(28, 22, 28, 28), Children = { hero, overview, versions, _statusLabel } }
        };
    }

    private async Task ReloadAsync()
    {
        try
        {
            _pack = await App.State.Api.GetResourcePackAsync(_packId);
            ApplyPack();
        }
        catch (Exception ex) { Fail("Failed to load: " + ex.Message, ex); }
    }

    /// <summary>Shows a pack already read (the harness feeds versions the fake server has none of).</summary>
    public void Show(HostedResourcePackDetail pack)
    {
        _pack = pack;
        ApplyPack();
    }

    private void ApplyPack()
    {
        if (_pack is null) return;
        _nameLabel.Text = _pack.Name;
        _visibilityHost.Children.Clear();
        _visibilityHost.Children.Add(VisibilityPill(_pack.Visibility.ToString()));
        _meta.Text = $"by {_pack.OwnerUsername}"
                     + (string.IsNullOrWhiteSpace(_pack.McVersionsCsv) ? "" : " · MC " + _pack.McVersionsCsv.Split(',').FirstOrDefault());

        _isOwner = App.State.Settings.UserId == _pack.OwnerId;
        _name.Text = _pack.Name;
        _summary.Text = _pack.Summary ?? "";
        _description.Text = _pack.Description ?? "";
        _mcVersions.Text = _pack.McVersionsCsv ?? "";
        _visibility.SelectedIndex = (int)_pack.Visibility;

        _name.IsReadOnly = !_isOwner;
        _summary.IsReadOnly = !_isOwner;
        _description.IsReadOnly = !_isOwner;
        _mcVersions.IsReadOnly = !_isOwner;
        _visibility.IsEnabled = _isOwner;
        _save.IsVisible = _isOwner;
        // Non-owners get no Save button; its status line says whose pack this is and what they may do.
        _saveStatus.Text = _isOwner ? "" : AccessNote("pack", _pack.OwnerUsername, CanDownload, CanUpload, CanManage, "download it").Replace("publish versions", "upload versions");
        ApplyPermissions();

        var downloadHint = CanDownload
            ? "Download to a chosen path"
            : $"You can see this pack but not download it. Ask {_pack.OwnerUsername} for download access.";
        _versionList.Children.Clear();
        foreach (var v in _pack.Versions.OrderByDescending(v => v.PublishedAt))
            _versionList.Children.Add(BuildVersionRow(v, downloadHint));
        _versionsEmpty.IsVisible = _pack.Versions.Count == 0;
    }

    // ── permissions ──────────────────────────────────────────────────────────

    private PackPermissions Granted => _pack?.EffectivePermissions ?? PackPermissions.None;
    private bool CanManage => _isOwner || Granted.HasFlag(PackPermissions.ManageCollaborators);
    private bool CanUpload => _isOwner || Granted.HasFlag(PackPermissions.UploadShared);
    private bool CanDownload => _isOwner || Granted.HasFlag(PackPermissions.Download);

    private bool IsDirectCollaborator =>
        !_isOwner && _pack is { } pack && App.State.Settings.UserId is { } me && pack.Collaborators.Any(c => c.UserId == me);

    private void ApplyPermissions()
    {
        if (_pack is null) return;
        var owner = _pack.OwnerUsername;

        _permissions.IsEnabled = CanManage;
        ToolTip.SetTip(_permissions, CanManage
            ? "Choose who can see, download, upload to or manage this pack"
            : $"Only {owner}, or somebody {owner} gave full access to, can change who has this pack.");

        _uploadVersion.IsEnabled = CanUpload;
        ToolTip.SetTip(_uploadVersion, CanUpload
            ? "Publish a new zip as the next version of this pack"
            : $"You can see this pack but not upload versions of it. Ask {owner} for upload access.");

        _deletePack.IsEnabled = _isOwner;
        ToolTip.SetTip(_deletePack, _isOwner
            ? "Removes the hosted pack and every uploaded version"
            : $"Only {owner} can delete this pack.");

        _leave.IsVisible = IsDirectCollaborator;
        _leave.IsEnabled = true;
        ToolTip.SetTip(_leave, $"Give back the access {owner} gave you. Copies already installed stay where they are.");
    }

    private async Task LeaveAsync()
    {
        if (_pack is null || App.State.Settings.UserId is not { } me || !IsDirectCollaborator) return;
        var pack = _pack;
        try
        {
            if (!await MessageCard.ConfirmAsync(MainWindow.Current, "Leave resource pack",
                    $"Leave '{pack.Name}'? You lose the access {pack.OwnerUsername} gave you, and only they "
                    + "can give it back. Copies already installed in an instance stay where they are. If one "
                    + "of your teams also has this pack, you keep what the team gives.", "Leave", "Cancel", danger: true))
                return;

            _leave.IsEnabled = false;
            await App.State.Api.RemoveResourcePackCollaboratorAsync(pack.Id, me);
        }
        catch (Exception ex)
        {
            _leave.IsEnabled = true;
            Fail("Could not leave: " + ContentBundleService.Explain(ex, ex.Message), ex);
            return;
        }

        try
        {
            _pack = await App.State.Api.GetResourcePackAsync(_packId);
            ApplyPack();
            Okay($"You left {pack.Name}. What is left comes from a team or from it being public.");
        }
        catch (Exception ex)
        {
            // Nothing left to show: the pack was only ever shared with this person directly.
            AppLog.LogError("HostedResourcePackPage.Leave", ex);
            MainWindow.Current.GoBack();
        }
    }

    // ── overview ─────────────────────────────────────────────────────────────

    private async Task SaveAsync()
    {
        if (_pack is null) return;
        try
        {
            var name = (_name.Text ?? "").Trim();
            if (name.Length is 0 or > 128)
            {
                _saveStatus.Text = "Name must be 1-128 characters.";
                return;
            }
            var mc = (_mcVersions.Text ?? "").Trim();
            var req = new UpdateResourcePackRequest(name, _summary.Text, _description.Text, VisibilityOf(_visibility),
                mc.Length == 0 ? null : mc);

            _saveStatus.Text = "Saving...";
            _save.IsEnabled = false;
            await App.State.Api.UpdateResourcePackAsync(_pack.Id, req);
            _saveStatus.Text = "Saved.";
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("HostedResourcePackPage.Save", ex);
            _saveStatus.Text = "Error: " + ex.Message;
        }
        finally { _save.IsEnabled = true; }
    }

    private async Task EditPermissionsAsync()
    {
        if (_pack is null || !CanManage) return;
        try { await PermissionsCard.ShowAsync(PermissionsCard.ForResourcePack(_pack)); }
        catch (Exception ex) { Fail("Could not open the collaborators: " + ex.Message, ex); }
        await ReloadAsync();
    }

    /// <summary>Deletes the hosted pack and every version uploaded to it, and clears the hosting link
    /// from any local zip that pointed here.</summary>
    private async Task DeletePackAsync()
    {
        if (_pack is null || !_isOwner) return;
        try
        {
            if (!await MessageCard.ConfirmAsync(MainWindow.Current, "Delete resource pack",
                    $"Delete '{_pack.Name}' and its {_pack.Versions.Count} uploaded version(s) from hosting?\n\n"
                    + "Everyone you shared it with loses access. Copies already installed in an instance are untouched.",
                    "Delete", "Cancel", danger: true))
                return;

            _deletePack.IsEnabled = false;
            await App.State.Api.DeleteResourcePackAsync(_pack.Id);

            var changed = false;
            foreach (var entry in App.State.Settings.ResourcePacks.Values.Where(v => v.HostedResourcePackId == _pack.Id))
            {
                entry.HostedResourcePackId = null;
                changed = true;
            }
            if (changed) App.State.Settings.Save();

            MainWindow.Current.GoBack();
        }
        catch (Exception ex)
        {
            Fail("Delete failed: " + ex.Message, ex);
            _deletePack.IsEnabled = true;
        }
    }

    // ── versions ─────────────────────────────────────────────────────────────

    private Control BuildVersionRow(HostedResourcePackVersionInfo v, string downloadHint)
    {
        var title = Text(v.VersionString, null, trim: true);
        title.FontWeight = FontWeight.SemiBold;
        var metaLine = Text($"{v.FileName} · {FormatSize(v.FileSize)} · {TimeFormat.Date(v.PublishedAt)}", "caption", trim: true);
        metaLine.Margin = new Thickness(0, 2, 0, 0);
        var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0), Children = { title, metaLine } };

        var channel = Pill(v.ReleaseChannel);
        channel.Margin = new Thickness(0, 0, 10, 0);
        channel.VerticalAlignment = VerticalAlignment.Center;

        var open = Tiny("Open", null, () => _ = SaveVersionAsync(v), downloadHint);
        open.IsEnabled = CanDownload;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        Grid.SetColumn(channel, 1);
        Grid.SetColumn(open, 2);
        grid.Children.Add(info);
        grid.Children.Add(channel);
        grid.Children.Add(open);

        var row = new Border
        {
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 1),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = grid
        };
        ContentLibraryUi.Res(row, Border.BorderBrushProperty, "BorderSubtleBrush");
        ContentLibraryUi.Res(row, Border.BackgroundProperty, "Surface1Brush");
        ToolTip.SetTip(row, VersionTooltip(v));
        row.ContextMenu = new ContextMenu();
        row.ContextMenu.Opening += (_, _) =>
        {
            row.ContextMenu.Items.Clear();
            row.ContextMenu.Items.Add(MenuRow("Save as...", () => _ = SaveVersionAsync(v), "", CanDownload));
            row.ContextMenu.Items.Add(MenuRow("Copy download link", () => _ = CopyTextAsync(
                $"{App.State.Settings.ServerUrl.TrimEnd('/')}/resourcepacks/{_packId}/files/{v.Id}", "Download link copied.")));
            row.ContextMenu.Items.Add(MenuRow("Copy version string", () => _ = CopyTextAsync(v.VersionString, "Version string copied.")));
            if (_isOwner)
            {
                row.ContextMenu.Items.Add(new Separator());
                row.ContextMenu.Items.Add(MenuRow("Delete version...", () => _ = DeleteVersionAsync(v), ""));
            }
        };
        return row;
    }

    /// <summary>Row tooltip with the version details and changelog, which the row has no room for.</summary>
    private static string VersionTooltip(HostedResourcePackVersionInfo v)
    {
        var lines = new List<string>
        {
            $"{v.VersionString} · {v.ReleaseChannel}",
            $"{v.FileName} · {FormatSize(v.FileSize)}",
            $"Published {v.PublishedAt.LocalDateTime:g}"
        };
        if (!string.IsNullOrWhiteSpace(v.McVersionsCsv)) lines.Add("MC " + v.McVersionsCsv);
        if (!string.IsNullOrWhiteSpace(v.Changelog)) lines.Add("\n" + v.Changelog!.Trim());
        return string.Join("\n", lines);
    }

    private async Task CopyTextAsync(string text, string done)
    {
        if (await CopyAsync(this, text)) Okay(done);
    }

    private async Task UploadVersionAsync()
    {
        if (_pack is null || !CanUpload) return;
        try
        {
            var path = await PickFileAsync(this, "Pick resource pack .zip", "Resource packs", "*.zip");
            if (path is null) return;

            var meta = await UploadResourcePackVersionCard.ShowAsync(path, NextVersionSuggestion(), _pack.McVersionsCsv);
            if (meta is null) return;

            SetLine(_statusLabel, "Uploading...", false);
            _uploadVersion.IsEnabled = false;
            await App.State.Api.UploadResourcePackVersionAsync(_pack.Id, path, meta);
            Okay("Uploaded.");
            await ReloadAsync();
        }
        catch (Exception ex) { Fail("Upload failed: " + ex.Message, ex); }
        finally { _uploadVersion.IsEnabled = CanUpload; }
    }

    /// <summary>A date stamp, or the newest version string already uploaded so the user edits rather
    /// than retypes.</summary>
    private string NextVersionSuggestion() =>
        _pack?.Versions.OrderByDescending(v => v.PublishedAt).FirstOrDefault()?.VersionString
        ?? TimeFormat.VersionStamp(DateTimeOffset.Now);

    private async Task DeleteVersionAsync(HostedResourcePackVersionInfo v)
    {
        if (_pack is null || !_isOwner) return;
        try
        {
            if (!await MessageCard.ConfirmAsync(MainWindow.Current, "Delete version",
                    $"Delete version {v.VersionString} ({v.FileName})?\n\n"
                    + "Anyone who has not downloaded it yet will no longer be able to.",
                    "Delete version", "Cancel", danger: true))
                return;

            await App.State.Api.DeleteResourcePackVersionAsync(_pack.Id, v.Id);
            Okay($"Deleted version {v.VersionString}.");
            await ReloadAsync();
        }
        catch (Exception ex) { Fail("Delete failed: " + ex.Message, ex); }
    }

    private async Task SaveVersionAsync(HostedResourcePackVersionInfo v)
    {
        if (_pack is null) return;
        if (!CanDownload)
        {
            Fail($"You can see this pack but not download it. Ask {_pack.OwnerUsername} for download access.", null);
            return;
        }
        try
        {
            var fileName = string.IsNullOrWhiteSpace(v.FileName) ? v.VersionString : v.FileName;
            if (!fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) fileName += ".zip";
            // The name is the uploader's; only a plain file name is ever suggested.
            if (!PathSafety.IsSafeFileName(fileName)) fileName = "resourcepack.zip";

            var path = await PickSaveAsync(this, "Save this version", fileName, "Zip", "*.zip");
            if (path is null) return;

            SetLine(_statusLabel, "Downloading...", false);
            await using var stream = await App.State.Api.DownloadResourcePackVersionAsync(_pack.Id, v.Id);
            await using var fs = File.Create(path);
            await stream.CopyToAsync(fs);
            Okay("Saved to " + path);
        }
        catch (Exception ex) { Fail("Download failed: " + ex.Message, ex); }
    }

    private void Okay(string text) => SetLine(_statusLabel, text, false);

    private void Fail(string text, Exception? ex)
    {
        if (ex is not null) AppLog.LogError("HostedResourcePackPage", ex);
        SetLine(_statusLabel, text, true);
    }
}
