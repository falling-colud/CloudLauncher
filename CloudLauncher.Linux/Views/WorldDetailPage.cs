using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.ContentLibraryUi;
using static CloudLauncher.Views.WorldUi;

namespace CloudLauncher.Views;

/// <summary>
/// One world's own page: its overview and hosting, hosted versions, data packs, backups, player data
/// and the instances it is offered to. Port of the Windows launcher's WorldDetailView; the calls, the
/// checks and the words are the Windows page's. Opened from a row of the Worlds page (Back returns).
/// </summary>
public sealed class WorldDetailPage : UserControl, IShellPage
{
    /// <summary>The server's per-world upload limit (SharedWorldsController.MaxWorldBytes), for an early warning.</summary>
    private const long MaxUploadBytes = 256L * 1024 * 1024;

    private string _worldKey;
    private readonly string _firstName;
    private WorldInfo? _world;
    private List<PackSummary> _allPacks = new();
    private Dictionary<Guid, InstanceCopy> _copies = new();
    private LibraryItem? _template;
    private WorldEntry? _entry;
    private bool _suppress;
    private bool _overviewEdited;
    private SharedWorldDetail? _hosted;
    private string? _hostedProblem;
    private CancellationTokenSource? _busyCts;
    private CancellationTokenSource? _uploadCts;
    private int _versionCount;

    // header
    private readonly ContentControl _tileSlot = new() { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 18, 0) };
    private readonly TextBlock _sourceLabel = new();
    private readonly TextBlock _nameLabel = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _metaLabel = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _playButton = new() { Content = "Play With..." };
    private readonly Button _actionsButton = new() { Content = "Actions" };
    private readonly Button _deleteButton = new() { Content = "Delete World..." };
    private readonly Button _openFolderButton = new() { Content = "Open Folder" };

    // overview
    private readonly TextBox _nameBox = new() { MinWidth = 280 };
    private readonly TextBlock _seedLabel = new();
    private readonly Button _copySeedButton = new() { Content = "" };
    private readonly TextBlock _gameModeLabel = new(), _difficultyLabel = new(), _hardcoreLabel = new(), _cheatsLabel = new();
    private readonly TextBlock _mcVersionLabel = new(), _sizeLabel = new(), _lastPlayedLabel = new(), _folderNameLabel = new();
    private readonly TextBlock _metaUnavailable = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly CheckBox _shareBox = new() { Content = "Share this world" };
    private readonly TextBlock _sharingHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _sharingPanel = new();
    private readonly Button _uploadButton = new() { Content = "Upload Version" };
    private readonly Button _permissionsButton = new() { Content = "Manage Collaborators..." };
    private readonly Button _deleteHostedButton = new() { Content = "Delete Hosted World..." };
    private readonly Button _leaveHostedButton = new() { Content = "Leave..." };
    private readonly TextBlock _sharedStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _cancelUploadButton = new() { Content = "Cancel", IsVisible = false };
    private readonly ProgressBar _uploadBar = new() { Height = 4, Maximum = 1, IsVisible = false };
    private readonly TextBox _summaryBox = new() { Watermark = "Short description shown when browsing shared worlds" };
    private readonly TextBox _descriptionBox = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90 };
    private readonly ComboBox _visibilityBox = new() { ItemsSource = new[] { "Private", "Team", "Public" }, SelectedIndex = 0, MinWidth = 160 };
    private readonly Button _saveOverviewButton = new() { Content = "Save Overview" };
    private readonly TextBlock _overviewStatus = new();
    private readonly TextBlock _folderPathLabel = new() { TextTrimming = TextTrimming.CharacterEllipsis };

    // versions
    private readonly TextBlock _versionsDisabled = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _versionsPanel = new();
    private readonly Button _refreshVersionsButton = new() { Content = "Refresh" };
    private readonly Button _versionsUploadButton = new() { Content = "Upload Version" };
    private readonly StackPanel _versionList = new() { Spacing = 8 };
    private readonly TextBlock _versionsEmpty = new() { TextWrapping = TextWrapping.Wrap };

    // data packs, backups, player data, instances
    private readonly DataPacksPanel _dataPacks = new();
    private readonly Button _backupNowButton = new() { Content = "Back Up Now" };
    private readonly TextBlock _backupsHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _backupsEmpty = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _backupList = new() { Spacing = 8 };
    private readonly TextBlock _playerDataPath = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _playerDataMissing = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _openPlayerDataButton = new() { Content = "Open Folder" };
    private readonly TextBlock _instanceNote = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _instanceList = new() { Spacing = 8 };

    // status bar
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _busyBar = new() { Width = 160, Height = 4, Maximum = 1, IsVisible = false,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly Button _cancelBusyButton = new() { Content = "Cancel", IsVisible = false, Padding = new Thickness(10, 2),
        MinHeight = 0, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    public WorldDetailPage(string worldKey, string? displayName = null)
    {
        _worldKey = worldKey;
        _firstName = displayName ?? "World";
        Content = BuildLayout();
        WireHandlers();
        AttachedToVisualTree += (_, _) => _ = ReloadAsync();
        DetachedFromVisualTree += (_, _) => { _busyCts?.Cancel(); _uploadCts?.Cancel(); };
    }

    public ShellNav Nav => ShellNav.Worlds;

    // ── layout ───────────────────────────────────────────────────────────────

    private enum StatusKind { Neutral, Success, Error }

    private static TextBlock Text(string text, params string[] classes)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        foreach (var c in classes) t.Classes.Add(c);
        return t;
    }

    private static Border Card(Control child)
    {
        var card = new Border { Child = child, Margin = new Thickness(0, 0, 0, 14), Padding = new Thickness(20, 16) };
        card.Classes.Add("card");
        return card;
    }

    private static Grid LabelRow(string label, Control value, Control? after = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*,Auto"), Margin = new Thickness(0, 3) };
        var l = Text(label, "muted");
        grid.Children.Add(l);
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        if (after is not null)
        {
            Grid.SetColumn(after, 2);
            grid.Children.Add(after);
        }
        return grid;
    }

    private static Control Tab(params Control[] children)
    {
        var stack = new StackPanel { Margin = new Thickness(6, 4, 14, 16) };
        foreach (var c in children) stack.Children.Add(c);
        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private Control BuildLayout()
    {
        var backGlyph = new TextBlock { Text = "", FontSize = 12, Classes = { "icon" } };
        var backText = new TextBlock { Text = "Worlds", VerticalAlignment = VerticalAlignment.Center };
        Res(backGlyph, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Res(backText, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var back = new Button { Margin = new Thickness(20, 14, 0, 0), Padding = new Thickness(8, 5), HorizontalAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { backGlyph, backText }
            } };
        back.Classes.Add("ghost");
        ToolTip.SetTip(back, "Back");
        back.Click += (_, _) => MainWindow.Current.GoBack();

        // header card
        _sourceLabel.Classes.Add("caption");
        _nameLabel.Classes.Add("h1");
        _nameLabel.Text = _firstName;
        _metaLabel.Classes.Add("muted");
        _playButton.Classes.Add("primary");
        _actionsButton.Classes.Add("ghost");
        _deleteButton.Classes.Add("ghost");
        _deleteButton.Classes.Add("danger");
        _openFolderButton.Classes.Add("ghost");
        ToolTip.SetTip(_playButton, "Launch a compatible instance with this world");
        ToolTip.SetTip(_actionsButton, "Duplicate, copy to another instance, export or back up this world");
        ToolTip.SetTip(_deleteButton, "Remove this save folder from disk");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 14, 0, 0),
            Children = { _playButton, _actionsButton, _deleteButton, _openFolderButton } };
        _busyBar.IsVisible = false;
        var headText = new StackPanel { Children = { _sourceLabel, _nameLabel, _metaLabel, buttons } };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        head.Children.Add(_tileSlot);
        Grid.SetColumn(headText, 1);
        head.Children.Add(headText);
        var header = new Border { Child = head, Margin = new Thickness(28, 6, 28, 0), Padding = new Thickness(22, 20) };
        header.Classes.Add("card");

        // tabs
        var tabs = new TabControl { Margin = new Thickness(22, 10, 22, 0), Padding = new Thickness(0, 12, 0, 0) };
        tabs.Items.Add(new TabItem { Header = "Overview", Content = BuildOverview() });
        tabs.Items.Add(new TabItem { Header = "Versions", Content = BuildVersions() });
        tabs.Items.Add(new TabItem { Header = "Data Packs", Content = Tab(_dataPacks) });
        tabs.Items.Add(new TabItem { Header = "Backups", Content = BuildBackups() });
        tabs.Items.Add(new TabItem { Header = "Player Data", Content = BuildPlayerData() });
        tabs.Items.Add(new TabItem { Header = "Instances", Content = BuildInstances() });

        // status bar
        _status.Classes.Add("caption");
        var bar = new DockPanel { Margin = new Thickness(28, 8, 28, 10) };
        DockPanel.SetDock(_cancelBusyButton, Dock.Right);
        DockPanel.SetDock(_busyBar, Dock.Right);
        bar.Children.Add(_cancelBusyButton);
        bar.Children.Add(_busyBar);
        bar.Children.Add(_status);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        root.Children.Add(back);
        Grid.SetRow(header, 1);
        root.Children.Add(header);
        Grid.SetRow(tabs, 2);
        root.Children.Add(tabs);
        Grid.SetRow(bar, 3);
        root.Children.Add(bar);
        return root;
    }

    private Control BuildOverview()
    {
        // display name
        var save = new Button { Content = "Save" };
        save.Classes.Add("ghost");
        save.Click += OnSaveName;
        ToolTip.SetTip(_nameBox, "The name this launcher shows. The name Minecraft shows comes from level.dat: use Rename on the Worlds page to change both.");
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0),
            Children = { _nameBox, save } };
        var nameCard = Card(new StackPanel { Children = { Text("Display Name", "h3"), nameRow } });

        // world info
        _copySeedButton.Classes.Add("icon");
        _copySeedButton.Classes.Add("ghost");
        _copySeedButton.Classes.Add("icon");
        ToolTip.SetTip(_copySeedButton, "Copy the seed");
        _copySeedButton.Click += OnCopySeed;
        _metaUnavailable.Classes.Add("caption");
        _metaUnavailable.Text = "This world's level.dat could not be read, so its seed and settings are unknown. That usually means Minecraft has the world open.";
        var info = new StackPanel
        {
            Children =
            {
                Text("World Info", "h3"),
                LabelRow("Seed", _seedLabel, _copySeedButton),
                LabelRow("Game mode", _gameModeLabel),
                LabelRow("Difficulty", _difficultyLabel),
                LabelRow("Hardcore", _hardcoreLabel),
                LabelRow("Cheats", _cheatsLabel),
                LabelRow("Minecraft version", _mcVersionLabel),
                LabelRow("Size on disk", _sizeLabel),
                LabelRow("Last played", _lastPlayedLabel),
                LabelRow("Save folder", _folderNameLabel),
                _metaUnavailable
            }
        };
        var infoCard = Card(info);

        // sharing
        _sharingHint.Classes.Add("muted");
        _sharingHint.Text = "Enable sharing to publish this world, upload versions, and grant access to users or teams.";
        _sharedStatus.Classes.Add("caption");
        _uploadButton.Classes.Add("primary");
        _permissionsButton.Classes.Add("ghost");
        _deleteHostedButton.Classes.Add("ghost");
        _deleteHostedButton.Classes.Add("danger");
        _leaveHostedButton.Classes.Add("ghost");
        _cancelUploadButton.Classes.Add("ghost");
        ToolTip.SetTip(_deleteHostedButton, "Take this world down from the server. Your local save is untouched.");
        var sharingButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0),
            Children = { _uploadButton, _permissionsButton, _deleteHostedButton, _leaveHostedButton, _cancelUploadButton } };
        _summaryBox.Margin = new Thickness(0, 0, 0, 10);
        _overviewStatus.Classes.Add("caption");
        _saveOverviewButton.Classes.Add("ghost");
        var saveRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 12, 0, 0),
            Children = { _saveOverviewButton, new Border { Child = _overviewStatus, VerticalAlignment = VerticalAlignment.Center } } };
        _sharingPanel.Children.Add(Text("Hosted World", "h3"));
        _sharingPanel.Children.Add(_sharedStatus);
        _sharingPanel.Children.Add(sharingButtons);
        _sharingPanel.Children.Add(_uploadBar);
        _sharingPanel.Children.Add(CaptionOver("Summary", _summaryBox));
        _sharingPanel.Children.Add(CaptionOver("Description", _descriptionBox));
        _sharingPanel.Children.Add(CaptionOver("Visibility when shared", _visibilityBox));
        _sharingPanel.Children.Add(saveRow);
        _sharingPanel.Margin = new Thickness(0, 10, 0, 0);
        var sharingCard = Card(new StackPanel { Children = { _shareBox, _sharingHint, _sharingPanel } });
        _uploadBar.Margin = new Thickness(0, 8, 0, 0);

        // local folder
        _folderPathLabel.Classes.Add("muted");
        var open = new Button { Content = "Open Folder" };
        open.Classes.Add("ghost");
        open.Click += OnOpenFolder;
        var folderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        folderRow.Children.Add(_folderPathLabel);
        Grid.SetColumn(open, 1);
        folderRow.Children.Add(open);
        var folderCard = Card(new StackPanel { Children = { Text("Local Folder", "h3"), folderRow } });

        return Tab(nameCard, infoCard, sharingCard, folderCard);
    }

    private static StackPanel CaptionOver(string caption, Control input)
    {
        var c = Text(caption, "caption");
        c.Margin = new Thickness(0, 12, 0, 4);
        return new StackPanel { Children = { c, input } };
    }

    private Control BuildVersions()
    {
        _versionsDisabled.Classes.Add("muted");
        _versionsDisabled.Text = "Enable sharing on the Overview tab to upload and view hosted versions.";
        _refreshVersionsButton.Classes.Add("ghost");
        _versionsUploadButton.Classes.Add("primary");
        _versionsEmpty.Classes.Add("muted");
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _versionsUploadButton, _refreshVersionsButton } };
        _versionsPanel.Children.Add(top);
        var head = Text("Uploaded Versions", "h3");
        head.Margin = new Thickness(0, 16, 0, 8);
        _versionsPanel.Children.Add(head);
        _versionsPanel.Children.Add(_versionList);
        _versionsPanel.Children.Add(_versionsEmpty);
        return Tab(_versionsDisabled, _versionsPanel);
    }

    private Control BuildBackups()
    {
        _backupNowButton.Classes.Add("primary");
        var openBackups = new Button { Content = "Open Folder" };
        openBackups.Classes.Add("ghost");
        openBackups.Click += OnOpenBackupsFolder;
        ToolTip.SetTip(openBackups, "Open the backups folder");
        _backupsHint.Classes.Add("muted");
        _backupsEmpty.Classes.Add("muted");
        _backupsEmpty.Text = "No backups yet. Take one before a risky session: restoring puts this exact save back.";
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _backupNowButton, openBackups } };
        var head = Text("Backups", "h3");
        head.Margin = new Thickness(0, 16, 0, 4);
        return Tab(top, head, _backupsHint, new Border { Height = 8 }, _backupList, _backupsEmpty);
    }

    private Control BuildPlayerData()
    {
        _openPlayerDataButton.Classes.Add("ghost");
        _playerDataPath.Classes.Add("muted");
        _playerDataMissing.Classes.Add("muted");
        _playerDataMissing.Text = "No player data folder exists for this world yet.";
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(_playerDataPath);
        Grid.SetColumn(_openPlayerDataButton, 1);
        row.Children.Add(_openPlayerDataButton);
        return Tab(Card(new StackPanel { Children = { Text("Player Data", "h3"), row, _playerDataMissing } }));
    }

    private Control BuildInstances()
    {
        _instanceNote.Classes.Add("muted");
        var head = Text("Where This Goes", "h3");
        head.Margin = new Thickness(0, 0, 0, 6);
        return Tab(head, _instanceNote, new Border { Height = 10 }, _instanceList);
    }

    private void WireHandlers()
    {
        _playButton.Click += (_, _) => ShowPlayMenu();
        _actionsButton.Click += (_, _) => ShowActionsMenu();
        _deleteButton.Click += async (_, _) => await DeleteWorldAsync();
        _openFolderButton.Click += OnOpenFolder;
        _cancelBusyButton.Click += (_, _) => { _busyCts?.Cancel(); SetStatus("Cancelling..."); };
        _cancelUploadButton.Click += (_, _) => { _uploadCts?.Cancel(); SetStatus("Cancelling the upload..."); };
        _shareBox.IsCheckedChanged += OnShareToggled;
        _uploadButton.Click += async (_, _) => await ShareOrUploadAsync();
        _versionsUploadButton.Click += async (_, _) => await ShareOrUploadAsync();
        _deleteHostedButton.Click += async (_, _) =>
        {
            try { await DeleteHostedWorldAsync(); }
            catch (Exception ex) { SetStatus("Could not delete the hosted world: " + ex.Message, StatusKind.Error); }
        };
        _leaveHostedButton.Click += async (_, _) => await LeaveHostedAsync();
        _permissionsButton.Click += async (_, _) => await EditPermissionsAsync();
        _saveOverviewButton.Click += async (_, _) => await SaveOverviewAsync();
        _summaryBox.TextChanged += (_, _) => { if (!_suppress) _overviewEdited = true; };
        _descriptionBox.TextChanged += (_, _) => { if (!_suppress) _overviewEdited = true; };
        _visibilityBox.SelectionChanged += (_, _) => { if (!_suppress) _overviewEdited = true; };
        _refreshVersionsButton.Click += async (_, _) =>
        {
            try { await LoadVersionsAsync(); }
            catch (Exception ex) { SetStatus("Could not load uploaded versions: " + ex.Message, StatusKind.Error); }
        };
        _backupNowButton.Click += async (_, _) => await BackupNowAsync();
        _openPlayerDataButton.Click += (_, _) =>
        {
            if (_world is null) return;
            var dir = PlayerDataDir(_world);
            if (!Directory.Exists(dir)) { SetStatus("This world does not have a playerdata folder yet.", StatusKind.Error); return; }
            if (!SafeLaunch.OpenFolder(dir)) SetStatus("Could not open the folder.", StatusKind.Error);
        };
    }

    // ── status and busy state ────────────────────────────────────────────────

    private void SetStatus(string text, StatusKind kind = StatusKind.Neutral)
    {
        _status.Text = text;
        _status.Classes.Set("danger", kind == StatusKind.Error);
        _status.Classes.Set("success", kind == StatusKind.Success);
    }

    private CancellationToken BeginBusy(string label)
    {
        _busyCts?.Cancel();
        _busyCts = new CancellationTokenSource();
        SetStatus(label);
        _busyBar.IsIndeterminate = true;
        _busyBar.Value = 0;
        _busyBar.IsVisible = true;
        _cancelBusyButton.IsVisible = true;
        return _busyCts.Token;
    }

    private void EndBusy()
    {
        _busyBar.IsVisible = false;
        _busyBar.IsIndeterminate = false;
        _cancelBusyButton.IsVisible = false;
        _busyCts?.Dispose();
        _busyCts = null;
    }

    private IProgress<double> BarProgress() => new Progress<double>(f =>
    {
        _busyBar.IsIndeterminate = false;
        _busyBar.Value = f;
    });

    /// <summary>True, with a status message, when Minecraft has this instance open. Read-only paths
    /// (export, backup) skip the lock file and work while the game runs.</summary>
    private bool InUse(Guid packId, string what)
    {
        if (!App.State.Instances.IsBusy(packId)) return false;
        var name = _allPacks.FirstOrDefault(p => p.Id == packId)?.Name ?? "That instance";
        SetStatus($"{name} is running. Close Minecraft before {what}.", StatusKind.Error);
        return true;
    }

    // ── load ─────────────────────────────────────────────────────────────────

    private async Task ReloadAsync()
    {
        try
        {
            _allPacks = await App.State.Api.ListPacksAsync();
            _world = null;
            var keyParts = _worldKey.Split(':', 2);
            if (keyParts.Length == 2 && Guid.TryParseExact(keyParts[0], "N", out var sourceId))
            {
                var pack = _allPacks.FirstOrDefault(p => p.Id == sourceId);
                if (pack is not null)
                {
                    // Off the UI thread: sizing the save and decompressing level.dat takes seconds on a big modded world.
                    var worlds = await Task.Run(() => App.State.Worlds.ScanPack(pack));
                    _world = worlds.FirstOrDefault(w => w.Key == _worldKey);
                }
            }
            if (_world is null) { SetStatus("World no longer exists.", StatusKind.Error); return; }
            _entry = App.State.Worlds.GetOrCreate(_world.Key);

            // Needed before the Instances tab is filled, since its ticks come from this.
            _template = FindTemplate(_world);
            _copies = await ReadCopiesAsync(_world, _template?.Key);

            _suppress = true;
            try
            {
                _nameLabel.Text = _world.DisplayName;
                _tileSlot.Content = Tile(_world.DisplayName, _world.FolderPath, 72, 28);
                _nameBox.Text = _world.DisplayName;
                _sourceLabel.Text = _world.SourcePackName.ToUpperInvariant();
                _metaLabel.Text = HeaderMeta(_world, _copies.Count);
                _folderPathLabel.Text = _world.FolderPath;
                ShowWorldInfo(_world);
                ConfigurePlayerData();
                ConfigureOverviewEditor();
                RefreshBackups();
                FillInstanceStates();
            }
            finally { _suppress = false; }

            // Its own reads run off the UI thread and report on the tab, so the rest of the page does not wait.
            if (_allPacks.FirstOrDefault(p => p.Id == _world.SourcePackId) is { } owner)
                _ = _dataPacks.LoadAsync(owner, _world);
        }
        catch (Exception ex) { AppLog.LogError(nameof(WorldDetailPage), ex); SetStatus(ex.Message, StatusKind.Error); }
    }

    private static string HeaderMeta(WorldInfo world, int elsewhere)
    {
        var info = world.Info;
        var when = info.LastPlayed is { } played
            ? $"Played {TimeFormat.DateTime(played)}"
            : $"Modified {TimeFormat.DateTime(world.LastModified)}";
        var parts = new List<string> { when, FormatSize(world.SizeBytes) };
        if (info.GameType is not null) parts.Insert(1, info.GameModeLabel);
        if (info.VersionName is { Length: > 0 } v) parts.Add($"MC {v}");
        if (elsewhere > 0)
            parts.Add($"{elsewhere} other instance{(elsewhere == 1 ? " has" : "s have")} a save of this name, "
                    + $"{(elsewhere == 1 ? "a separate save" : "separate saves")}");
        return string.Join(" · ", parts);
    }

    private void ShowWorldInfo(WorldInfo world)
    {
        var info = world.Info;
        var known = info.GameType is not null || info.HasSeed || info.VersionName is not null;
        _seedLabel.Text = info.SeedLabel;
        _copySeedButton.IsEnabled = info.HasSeed;
        _gameModeLabel.Text = info.GameModeLabel;
        _difficultyLabel.Text = info.DifficultyLabel;
        _hardcoreLabel.Text = info.Hardcore ? "Yes: one death ends the world" : "No";
        _cheatsLabel.Text = info.AllowCommands ? "Enabled" : "Off";
        _mcVersionLabel.Text = info.VersionLabel;
        _sizeLabel.Text = FormatSize(world.SizeBytes);
        _lastPlayedLabel.Text = TimeFormat.LongDateTime(info.LastPlayed ?? world.LastModified);
        _folderNameLabel.Text = world.FolderName;
        _metaUnavailable.IsVisible = !known;
    }

    private async void OnCopySeed(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_world?.Info.Seed is not { } seed)
        {
            SetStatus("This world's level.dat does not record a seed.", StatusKind.Error);
            return;
        }
        var copied = await CopyTextAsync(this, seed.ToString());
        SetStatus(copied ? $"Seed {seed} copied." : "The clipboard is busy. Try again.", copied ? StatusKind.Success : StatusKind.Error);
    }

    private void OnSaveName(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_world is null) return;
        var name = (_nameBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(name)) { SetStatus("Name cannot be empty.", StatusKind.Error); return; }
        App.State.Worlds.Rename(_world.Key, name);
        _nameLabel.Text = name;
        SetStatus("Name saved.", StatusKind.Success);
    }

    // ── world actions ────────────────────────────────────────────────────────

    private void ShowPlayMenu()
    {
        if (_world is null) return;
        var compat = App.State.Worlds.CompatiblePacks(_world, _allPacks);
        if (compat.Count == 0) { SetStatus("No compatible instances.", StatusKind.Error); return; }
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var p in compat)
        {
            var packId = p.Id;
            menu.Items.Add(Item($"Play with {p.Name}", async () =>
            {
                try { await PlayAsync(packId); }
                catch (Exception ex) { SetStatus("Launch failed: " + ex.Message, StatusKind.Error); }
            }));
        }
        menu.ShowAt(_playButton);
    }

    private void ShowActionsMenu()
    {
        if (_world is null) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        menu.Items.Add(Item("Duplicate", () => _ = DuplicateAsync()));
        menu.Items.Add(Item("Copy to Instance...", () => _ = CopyToInstanceAsync()));
        menu.Items.Add(Item("Export as .zip...", () => _ = ExportZipAsync()));
        menu.Items.Add(Item("Host on CloudLauncher...", () => _ = HostWorldAsync()));
        menu.Items.Add(Item("Back Up Now", () => _ = BackupNowAsync()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Rename Folder on Disk...", () => _ = RenameFolderAsync()));
        menu.ShowAt(_actionsButton);
    }

    private async Task DuplicateAsync()
    {
        if (_world is null) return;
        if (InUse(_world.SourcePackId, "duplicating a world in it")) return;
        var ct = BeginBusy($"Duplicating {_world.DisplayName}...");
        try
        {
            var folder = await App.State.Worlds.DuplicateAsync(_world, BarProgress(), ct);
            SetStatus($"Duplicated as {folder}. It is on the Worlds page.", StatusKind.Success);
        }
        catch (OperationCanceledException) { SetStatus("Duplicate cancelled."); }
        catch (Exception ex) { SetStatus("Duplicate failed: " + ex.Message, StatusKind.Error); }
        finally { EndBusy(); }
    }

    private async Task CopyToInstanceAsync()
    {
        if (_world is null) return;
        try
        {
            var targets = _allPacks.Where(p => p.Id != _world.SourcePackId).ToList();
            if (targets.Count == 0)
            {
                SetStatus("There is no other instance to copy this world into.", StatusKind.Error);
                return;
            }
            var pack = await PickInstanceAsync("Copy World To...",
                $"'{_world.DisplayName}' will be copied into this instance's saves folder. The two copies are separate worlds from then on.",
                targets, "Copy");
            if (pack is not null) await CopyIntoAsync(pack);
        }
        catch (Exception ex) { SetStatus("Copy failed: " + ex.Message, StatusKind.Error); }
    }

    private async Task ExportZipAsync()
    {
        if (_world is null) return;
        try
        {
            var path = await PickZipToSaveAsync(this, "Export World as .zip", WorldService.SafeFolderName(_world.DisplayName) + ".zip");
            if (path is null) return;
            var ct = BeginBusy($"Zipping {_world.DisplayName}...");
            try
            {
                await WorldService.ExportZipAsync(_world, path, BarProgress(), ct);
                SetStatus($"Exported to {path}.", StatusKind.Success);
            }
            finally { EndBusy(); }
        }
        catch (OperationCanceledException) { SetStatus("Export cancelled."); }
        catch (Exception ex) { SetStatus("Export failed: " + ex.Message, StatusKind.Error); }
    }

    /// <summary>Renames the save folder on disk. Unlike the display name, this moves the directory and
    /// re-keys every launcher reference to it, so the page reloads under the new key.</summary>
    private async Task RenameFolderAsync()
    {
        if (_world is null) return;
        try
        {
            if (InUse(_world.SourcePackId, "renaming a save folder in it")) return;
            var name = (await PromptAsync("Rename Save Folder", "New folder name", _world.FolderName))?.Trim();
            if (string.IsNullOrEmpty(name) || name == _world.FolderName) return;

            _worldKey = await App.State.Worlds.RenameFolderAsync(_world, name);
            await ReloadAsync();
            SetStatus($"Save folder renamed to {name}.", StatusKind.Success);
        }
        catch (IOException ex) { SetStatus(ex.Message + " Close Minecraft if the world is open.", StatusKind.Error); }
        catch (Exception ex) { SetStatus("Rename failed: " + ex.Message, StatusKind.Error); }
    }

    private async Task DeleteWorldAsync()
    {
        if (_world is null) return;
        try
        {
            if (InUse(_world.SourcePackId, "deleting this world")) return;
            var backups = App.State.Worlds.ListBackups(_world).Count;
            var ok = await MainWindow.Current.ConfirmAsync("Delete World",
                $"Delete '{_world.DisplayName}' from disk?\n\n{FormatSize(_world.SizeBytes)} in {_world.FolderPath}\n"
                + "This removes the save folder permanently."
                + (backups == 0
                    ? "\n\nThere are no backups of this world."
                    : $"\n\n{backups} backup{(backups == 1 ? "" : "s")} will be kept."),
                "Delete World", "Cancel", danger: true);
            if (!ok) return;

            var ct = BeginBusy("Deleting...");
            try
            {
                await App.State.Worlds.DeleteAsync(_world, ct);
                _world = null;
                SetStatus("World deleted.", StatusKind.Success);
                // Nothing left to show on this page.
                MainWindow.Current.GoBack();
            }
            finally { EndBusy(); }
        }
        catch (IOException) { SetStatus("Close Minecraft before deleting this world: its files are in use.", StatusKind.Error); }
        catch (Exception ex) { SetStatus("Delete failed: " + ex.Message, StatusKind.Error); }
    }

    private void OnOpenFolder(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_world is null) return;
        if (!SafeLaunch.OpenFolder(_world.FolderPath)) SetStatus("Could not open the folder.", StatusKind.Error);
    }

    // ── backups ──────────────────────────────────────────────────────────────

    private void RefreshBackups()
    {
        _backupList.Children.Clear();
        if (_world is null) return;
        var backups = App.State.Worlds.ListBackups(_world);
        foreach (var backup in backups) _backupList.Children.Add(BackupRow(backup));

        _backupsEmpty.IsVisible = backups.Count == 0;
        _backupsHint.Text = backups.Count == 0
            ? "Snapshots of this save, kept beside the instance."
            : $"{backups.Count} snapshot{(backups.Count == 1 ? "" : "s")} · {FormatSize(backups.Sum(b => b.SizeBytes))} in {App.State.Worlds.BackupsDir(_world.SourcePackId)}";
    }

    private Control BackupRow(WorldBackup backup)
    {
        var restore = new Button { Content = "Restore" };
        restore.Classes.Add("ghost");
        ToolTip.SetTip(restore, "Replace the current save with this snapshot");
        restore.Click += async (_, _) => await RestoreBackupAsync(backup);
        var reveal = IconButton("", "Show this backup in the file manager");
        reveal.Click += (_, _) =>
        {
            if (!SafeLaunch.RevealFile(backup.Path)) SetStatus("Could not open the file manager.", StatusKind.Error);
        };
        var delete = IconButton("", "Delete this backup");
        delete.Click += async (_, _) => await DeleteBackupAsync(backup);
        var line1 = Text(TimeFormat.LongDateTime(backup.TakenAt), "h3");
        var line2 = Text($"{backup.FileName} · {FormatSize(backup.SizeBytes)}", "caption");
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { line1, line2 } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { restore, reveal, delete } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(texts);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        return Card(grid);
    }

    private static Button IconButton(string glyph, string tip)
    {
        var b = new Button { Content = glyph };
        b.Classes.Add("icon");
        b.Classes.Add("ghost");
        ToolTip.SetTip(b, tip);
        return b;
    }

    private async Task BackupNowAsync()
    {
        if (_world is null) return;
        _backupNowButton.IsEnabled = false;
        var ct = BeginBusy("Backing up...");
        try
        {
            var zip = await App.State.Worlds.BackupAsync(_world, BarProgress(), ct);
            RefreshBackups();
            SetStatus($"Backed up to {Path.GetFileName(zip)}.", StatusKind.Success);
        }
        catch (OperationCanceledException) { SetStatus("Backup cancelled."); }
        catch (Exception ex) { SetStatus("Backup failed: " + ex.Message, StatusKind.Error); }
        finally { EndBusy(); _backupNowButton.IsEnabled = true; }
    }

    private async Task RestoreBackupAsync(WorldBackup backup)
    {
        if (_world is null) return;
        try
        {
            if (InUse(_world.SourcePackId, "restoring over this world")) return;
            var ok = await MainWindow.Current.ConfirmAsync("Restore Backup",
                $"Replace '{_world.DisplayName}' with the snapshot from {TimeFormat.LongDateTime(backup.TakenAt)}?\n\n"
                + "Everything you have done in this world since then will be gone. "
                + "A fresh backup of the current save is taken first, so this can be undone.",
                "Restore", "Cancel", danger: true);
            if (!ok) return;

            var ct = BeginBusy("Restoring...");
            try
            {
                // Non-null means the restore worked but the old save could not be deleted.
                var leftover = await App.State.Worlds.RestoreAsync(_world, backup.Path, BarProgress(), ct);
                await ReloadAsync();
                SetStatus(leftover is null
                    ? $"Restored the snapshot from {TimeFormat.LongDateTime(backup.TakenAt)}."
                    : $"Restored the snapshot from {TimeFormat.LongDateTime(backup.TakenAt)}. The old save is still on disk as '{Path.GetFileName(leftover)}': delete it once Minecraft has let go of it.",
                    StatusKind.Success);
            }
            finally { EndBusy(); }
        }
        catch (OperationCanceledException) { SetStatus("Restore cancelled."); }
        catch (IOException) { SetStatus("Close Minecraft before restoring this world: its files are in use.", StatusKind.Error); }
        catch (Exception ex) { SetStatus("Restore failed: " + ex.Message, StatusKind.Error); }
    }

    private async Task DeleteBackupAsync(WorldBackup backup)
    {
        try
        {
            var ok = await MainWindow.Current.ConfirmAsync("Delete Backup",
                $"Delete the snapshot from {TimeFormat.LongDateTime(backup.TakenAt)} ({FormatSize(backup.SizeBytes)})?\n\nThe world itself is not affected.",
                "Delete Backup", "Cancel", danger: true);
            if (!ok) return;
            WorldService.DeleteBackup(backup.Path);
            RefreshBackups();
            SetStatus("Backup deleted.", StatusKind.Success);
        }
        catch (Exception ex) { SetStatus("Could not delete the backup: " + ex.Message, StatusKind.Error); }
    }

    private void OnOpenBackupsFolder(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_world is null) return;
        try
        {
            var dir = App.State.Worlds.BackupsDir(_world.SourcePackId);
            Directory.CreateDirectory(dir);
            if (!SafeLaunch.OpenFolder(dir)) SetStatus("Could not open the folder.", StatusKind.Error);
        }
        catch (Exception ex) { SetStatus("Could not open the folder: " + ex.Message, StatusKind.Error); }
    }

    private void ConfigurePlayerData()
    {
        if (_world is null) return;
        var dir = PlayerDataDir(_world);
        var exists = Directory.Exists(dir);
        _playerDataPath.Text = dir;
        _openPlayerDataButton.IsEnabled = exists;
        _playerDataMissing.IsVisible = !exists;
    }

    private static string PlayerDataDir(WorldInfo world) => Path.Combine(world.FolderPath, "playerdata");

    // ── sharing ──────────────────────────────────────────────────────────────

    private void ConfigureOverviewEditor()
    {
        if (_world is null || _entry is null) return;
        var was = _suppress;
        _suppress = true;
        try
        {
            _summaryBox.Text = _entry.Summary ?? "";
            _descriptionBox.Text = _entry.Description ?? "";
            _visibilityBox.SelectedIndex = (int)_entry.Visibility;
        }
        finally { _suppress = was; }
        // A linked save's boxes show the local copy until the hosted world is read and refills them,
        // so nothing here counts as an edit yet.
        _overviewEdited = false;
        _sharedStatus.Text = _entry.SharedWorldId is Guid
            ? "Linked to a hosted world. Reading it from the server..."
            : "Not shared yet. Save an overview, then upload a version to host this world for others.";
        ConfigureSharingState();
        _overviewStatus.Text = "";
    }

    private bool IsLinked => _entry?.SharedWorldId is Guid;
    private SharedWorldDetail? LinkedHosted => _hosted is { } h && _entry?.SharedWorldId == h.Id ? h : null;
    private bool IsHostedOwner => LinkedHosted is { } h && App.State.Settings.UserId is { } me && h.OwnerId == me;
    private PackPermissions HostedGrant => LinkedHosted?.EffectivePermissions ?? PackPermissions.None;
    private bool CanManageHosted => IsHostedOwner || HostedGrant.HasFlag(PackPermissions.ManageCollaborators);
    private bool CanUploadHosted => IsHostedOwner || HostedGrant.HasFlag(PackPermissions.UploadShared);
    private bool CanDownloadHosted => IsHostedOwner || HostedGrant.HasFlag(PackPermissions.Download);
    private bool IsHostedDirectCollaborator =>
        !IsHostedOwner && LinkedHosted is { } h && App.State.Settings.UserId is { } me && h.Collaborators.Any(c => c.UserId == me);

    private string HostedUnknownSentence() => _hostedProblem is { } why
        ? $"This save is linked to a hosted world you cannot open just now: {why}."
        : "Reading the hosted world from the server...";

    private static string DescribeHostedFailure(Exception ex) => ex switch
    {
        ApiException { Status: System.Net.HttpStatusCode.NotFound } => "it has been deleted from the server",
        ApiException { Status: System.Net.HttpStatusCode.Forbidden } => "your access to it has been taken away",
        _ => ContentBundleService.Explain(ex, ex.Message).TrimEnd('.')
    };

    /// <summary>Enables the hosted-world controls from what the server lets this person do, with a
    /// tooltip saying why when one is off.</summary>
    private void ApplyHostedPermissions()
    {
        if (_entry is null) return;
        var linked = IsLinked;
        var hosted = LinkedHosted;
        var owner = hosted?.OwnerUsername ?? "its owner";
        var unknown = linked && hosted is null;

        _permissionsButton.IsEnabled = linked && hosted is not null && CanManageHosted;
        ToolTip.SetTip(_permissionsButton, !linked
            ? "Upload this world first: there is nobody to share it with until it is hosted."
            : unknown ? HostedUnknownSentence()
            : CanManageHosted ? "Choose who can see, download, upload to or manage the hosted world"
            : $"Only {owner}, or somebody {owner} gave full access to, can change who has this world.");

        _deleteHostedButton.IsEnabled = linked && IsHostedOwner;
        ToolTip.SetTip(_deleteHostedButton, !linked || unknown || IsHostedOwner
            ? "Take this world down from the server. Your local save is untouched."
            : $"Only {owner} can take this world down.");
        // A collaborator's copy offers Leave where the owner's offers Delete.
        _deleteHostedButton.IsVisible = !(linked && !unknown && !IsHostedOwner);

        var canUpload = !linked || (hosted is not null && CanUploadHosted);
        var uploadHint = !linked
            ? "Zip this save and publish it as a hosted world you own"
            : unknown ? HostedUnknownSentence()
            : CanUploadHosted ? $"Zip this save and upload it as a new version of {hosted!.Name}"
            : $"You can download {hosted!.Name} but not upload to it. Ask {owner} for upload access.";
        _uploadButton.IsEnabled = _versionsUploadButton.IsEnabled = canUpload && _uploadCts is null;
        ToolTip.SetTip(_uploadButton, uploadHint);
        ToolTip.SetTip(_versionsUploadButton, uploadHint);

        // On upload the overview becomes the hosted world's details, which only the owner can change.
        var canEditOverview = !linked || IsHostedOwner;
        _summaryBox.IsReadOnly = _descriptionBox.IsReadOnly = !canEditOverview;
        _visibilityBox.IsEnabled = _saveOverviewButton.IsEnabled = canEditOverview;
        var hint = canEditOverview ? null : unknown ? HostedUnknownSentence()
            : $"These are {owner}'s details for the hosted world. Only {owner} can change them.";
        ToolTip.SetTip(_visibilityBox, hint);
        ToolTip.SetTip(_saveOverviewButton, hint);

        _leaveHostedButton.IsVisible = IsHostedDirectCollaborator;
        ToolTip.SetTip(_leaveHostedButton, $"Give back the access {owner} gave you. Your save stays on this PC.");

        if (hosted is not null)
            _sharedStatus.Text = IsHostedOwner
                ? $"Published as {hosted.Name} · {hosted.Versions.Count} version(s) uploaded. Uploading adds a new version."
                : CanUploadHosted
                    ? $"A copy of {hosted.Name}, shared by {owner}. You can upload new versions of it."
                    : $"A copy of {hosted.Name}, shared by {owner}. You can download it, not upload to it.";
        else if (unknown && _hostedProblem is not null)
            _sharedStatus.Text = HostedUnknownSentence();
    }

    private void ShowHostedOverview(SharedWorldDetail hosted)
    {
        if (_overviewEdited) return;
        var was = _suppress;
        _suppress = true;
        try
        {
            _summaryBox.Text = hosted.Summary ?? "";
            _descriptionBox.Text = hosted.Description ?? "";
            _visibilityBox.SelectedIndex = (int)hosted.Visibility;
        }
        finally { _suppress = was; }
    }

    /// <summary>The overview fields the owner changed as a patch, or null when there is nothing to send.
    /// Never the name (that would rename the hosted world after the local folder) or the Minecraft version.</summary>
    private UpdateWorldRequest? OverviewPatch(SharedWorldDetail hosted)
    {
        var summary = string.IsNullOrWhiteSpace(_summaryBox.Text) ? null : _summaryBox.Text.Trim();
        var description = string.IsNullOrWhiteSpace(_descriptionBox.Text) ? null : _descriptionBox.Text.Trim();
        var visibility = SelectedVisibility();

        var newSummary = summary is not null && summary != (hosted.Summary ?? "").Trim() ? summary : null;
        var newDescription = description is not null && description != (hosted.Description ?? "").Trim() ? description : null;
        PackVisibility? newVisibility = visibility != hosted.Visibility ? visibility : null;
        return newSummary is null && newDescription is null && newVisibility is null
            ? null
            : new UpdateWorldRequest(null, newSummary, newDescription, newVisibility);
    }

    private PackVisibility SelectedVisibility() =>
        Enum.TryParse<PackVisibility>(_visibilityBox.SelectedItem as string ?? "Private", out var v) ? v : PackVisibility.Private;

    private bool IsSharingEnabled() => _entry?.SharingEnabled ?? _entry?.SharedWorldId is Guid;

    private void ConfigureSharingState()
    {
        if (_entry is null) return;
        var enabled = IsSharingEnabled();
        var was = _suppress;
        _suppress = true;
        try { _shareBox.IsChecked = enabled; }
        finally { _suppress = was; }
        _sharingHint.IsVisible = !enabled;
        _sharingPanel.IsVisible = enabled;
        _versionsDisabled.IsVisible = !enabled;
        _versionsPanel.IsVisible = enabled;
        _refreshVersionsButton.IsEnabled = _entry.SharedWorldId is Guid;
        ApplyHostedPermissions();

        if (!enabled)
        {
            _versionList.Children.Clear();
            _versionsEmpty.IsVisible = false;
            return;
        }

        if (_entry.SharedWorldId is Guid) _ = LoadVersionsAsync();
        else
        {
            _versionList.Children.Clear();
            _versionsEmpty.Text = "Upload the first hosted version to publish this world.";
            _versionsEmpty.IsVisible = true;
        }
    }

    /// <summary>Turns the sharing controls on or off. Hiding them does not unpublish anything, so when a
    /// hosted world exists the owner is told and offered to take it down.</summary>
    private async void OnShareToggled(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_suppress || _world is null) return;
        try
        {
            var enabled = _shareBox.IsChecked == true;
            if (!enabled && _entry?.SharedWorldId is Guid && IsHostedOwner)
            {
                var takeDown = await MainWindow.Current.ConfirmAsync("This World Is Still Published",
                    "Hiding the sharing controls does not unpublish the world: it stays on the server and everyone it was shared with keeps access.\n\nTake the hosted world down as well?",
                    "Take It Down", "Just Hide the Controls", danger: true);
                if (takeDown && !await DeleteHostedWorldAsync())
                {
                    _suppress = true;
                    try { _shareBox.IsChecked = true; } finally { _suppress = false; }
                    return;
                }
            }

            App.State.Worlds.SetSharingEnabled(_world.Key, enabled);
            _entry = App.State.Worlds.GetOrCreate(_world.Key);
            ConfigureSharingState();
            SetStatus(enabled ? "Sharing enabled. Upload a version to publish this world." : "Sharing controls hidden for this world.");
        }
        catch (Exception ex) { SetStatus(ex.Message, StatusKind.Error); }
    }

    /// <summary>The actions menu's "Host on CloudLauncher...": switches sharing on if needed, then runs
    /// the upload.</summary>
    private async Task HostWorldAsync()
    {
        if (_world is null) return;
        try
        {
            if (!IsSharingEnabled())
            {
                App.State.Worlds.SetSharingEnabled(_world.Key, true);
                _entry = App.State.Worlds.GetOrCreate(_world.Key);
                ConfigureSharingState();
            }
            await ShareOrUploadAsync();
        }
        catch (Exception ex) { SetStatus(ex.Message, StatusKind.Error); }
    }

    private async Task SaveOverviewAsync()
    {
        if (_world is null) return;
        try
        {
            App.State.Worlds.UpdateOverview(_world.Key, _summaryBox.Text ?? "", _descriptionBox.Text ?? "", SelectedVisibility());
            _entry = App.State.Worlds.GetOrCreate(_world.Key);

            // A linked save's overview is the hosted world's details, so the owner's Save goes straight
            // to the server. Only changed fields are sent.
            if (LinkedHosted is { } hosted && IsHostedOwner && OverviewPatch(hosted) is { } patch)
            {
                await App.State.Api.UpdateSharedWorldAsync(hosted.Id, patch);
                _overviewEdited = false;
                _overviewStatus.Text = "Overview saved to the hosted world.";
                await LoadVersionsAsync();
                return;
            }

            ConfigureOverviewEditor();
            _overviewStatus.Text = "Overview saved.";
        }
        catch (Exception ex)
        {
            _overviewStatus.Text = "The overview could not be saved: " + ContentBundleService.Explain(ex, ex.Message);
        }
    }

    private void SaveOverviewToSettings()
    {
        if (_world is null) return;
        App.State.Worlds.UpdateOverview(_world.Key, _summaryBox.Text ?? "", _descriptionBox.Text ?? "", SelectedVisibility());
        App.State.Worlds.SetSharingEnabled(_world.Key, true);
        _entry = App.State.Worlds.GetOrCreate(_world.Key);
    }

    /// <summary>Publishes a new version of this world: zip, then upload, both cancellable and both
    /// reporting progress. The zip is checked against the server's size cap before anything is sent.</summary>
    private async Task ShareOrUploadAsync()
    {
        if (_world is null) return;
        if (IsLinked && (LinkedHosted is null || !CanUploadHosted))
        {
            SetStatus("You cannot upload to this world.", StatusKind.Error);
            return;
        }
        SaveOverviewToSettings();

        if (_world.SizeBytes > MaxUploadBytes)
        {
            var proceed = await MainWindow.Current.ConfirmAsync("This World Is Large",
                $"'{_world.DisplayName}' is {FormatSize(_world.SizeBytes)} on disk and the server accepts uploads up to {FormatSize(MaxUploadBytes)}.\n\n"
                + "Saves compress well, so the zip may still fit. Zip it and find out?",
                "Zip It and Check", "Cancel");
            if (!proceed) return;
        }

        var version = await AskVersionAsync($"{_world.DisplayName} · {FormatSize(_world.SizeBytes)} on disk",
            TimeFormat.VersionStamp(DateTimeOffset.Now));
        if (version is null) return;

        _uploadCts?.Cancel();
        _uploadCts = new CancellationTokenSource();
        var ct = _uploadCts.Token;

        // Disables both upload buttons, so the Versions tab can't start a second upload.
        ApplyHostedPermissions();
        _cancelUploadButton.IsVisible = true;
        _uploadBar.IsVisible = true;
        _uploadBar.IsIndeterminate = true;
        _uploadBar.Value = 0;
        SetStatus("Zipping the save...");

        string? zipPath = null;
        try
        {
            var sharedId = await EnsureSharedWorldAsync(ct);

            zipPath = await WorldService.ZipToTempAsync(_world, new Progress<double>(f =>
            {
                _uploadBar.IsIndeterminate = false;
                // The zip is the first half of the job, the upload the second.
                _uploadBar.Value = f * 0.5;
            }), ct);

            var zipBytes = new FileInfo(zipPath).Length;
            if (zipBytes > MaxUploadBytes)
                throw new InvalidOperationException(
                    $"The zipped world is {FormatSize(zipBytes)}, over the server's {FormatSize(MaxUploadBytes)} limit.");

            var meta = new CreateWorldVersionRequest(version.Value.Version, version.Value.Changelog,
                SafeZipName(_world.DisplayName), SourceMinecraftVersion());

            SetStatus($"Uploading {FormatSize(zipBytes)}...");
            var sent = new Progress<long>(done =>
            {
                _uploadBar.IsIndeterminate = false;
                _uploadBar.Value = 0.5 + Math.Min(1.0, done / (double)zipBytes) * 0.5;
            });
            await App.State.Api.UploadSharedWorldVersionAsync(sharedId, zipPath, meta, ct, sent);

            SetStatus($"Uploaded version {version.Value.Version}.", StatusKind.Success);
            await LoadVersionsAsync();
        }
        catch (OperationCanceledException) { SetStatus("Upload cancelled."); }
        catch (Exception ex) { SetStatus("Share failed: " + ContentBundleService.Explain(ex, ex.Message), StatusKind.Error); }
        finally
        {
            _cancelUploadButton.IsVisible = false;
            _uploadBar.IsVisible = false;
            _uploadBar.IsIndeterminate = false;
            _uploadCts?.Dispose();
            _uploadCts = null;
            ApplyHostedPermissions();
            if (zipPath is not null)
            {
                try { File.Delete(zipPath); } catch { /* best effort */ }
            }
        }
    }

    /// <summary>The version string and changelog for a hosted upload (the Windows WorldVersionDialog).</summary>
    private static async Task<(string Version, string? Changelog)?> AskVersionAsync(string subtitle, string suggested)
    {
        var done = new TaskCompletionSource<(string, string?)?>();
        var title = Text("Upload Version", "h2");
        var sub = Text(subtitle, "muted");
        sub.Margin = new Thickness(0, 6, 0, 0);
        var box = new TextBox { Text = suggested };
        var changelog = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, Watermark = "What changed (optional)" };
        var ok = new Button { Content = "Upload", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("primary");
        var cancel = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Classes.Add("ghost");
        ok.Click += (_, _) =>
        {
            var v = (box.Text ?? "").Trim();
            if (v.Length == 0) { box.Focus(); return; }
            done.TrySetResult((v, string.IsNullOrWhiteSpace(changelog.Text) ? null : changelog.Text.Trim()));
        };
        cancel.Click += (_, _) => done.TrySetResult(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0), Children = { cancel, ok } };
        var panel = new StackPanel
        {
            Children = { title, sub, CaptionOver("Version", box), CaptionOver("What changed", changelog), buttons }
        };
        var card = new Border { Width = 480, Child = panel };
        card.Classes.Add("dialog");
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }

    private async Task EditPermissionsAsync()
    {
        if (_world is null) return;
        _entry ??= App.State.Worlds.GetOrCreate(_world.Key);
        if (_entry.SharedWorldId is not Guid sharedId)
        {
            SetStatus("Share or upload this world before managing collaborators.", StatusKind.Error);
            return;
        }
        try
        {
            var detail = await App.State.Api.GetSharedWorldAsync(sharedId);
            _hosted = detail;
            if (!CanManageHosted)
            {
                // The grant can have changed since the page drew the button.
                ApplyHostedPermissions();
                SetStatus("You cannot change who has this world.", StatusKind.Error);
                return;
            }
            await PermissionsCard.ShowAsync(PermissionsCard.ForWorld(detail));
            await LoadVersionsAsync();
        }
        catch (Exception ex)
        {
            SetStatus("Could not load permissions: " + ContentBundleService.Explain(ex, ex.Message), StatusKind.Error);
        }
    }

    /// <summary>Gives back the access the linked world's owner granted, after asking. The save stays on
    /// this PC; if a team or public visibility still grants access the link stays, otherwise the save is
    /// unlinked and becomes an ordinary local world.</summary>
    private async Task LeaveHostedAsync()
    {
        if (_world is null || LinkedHosted is not { } hosted || App.State.Settings.UserId is not { } me || !IsHostedDirectCollaborator)
            return;
        try
        {
            if (!await MainWindow.Current.ConfirmAsync("Leave World",
                    $"Leave '{hosted.Name}'? You lose the access {hosted.OwnerUsername} gave you, and only they can give it back. "
                    + "Your save stays on this PC. If one of your teams also has the world, you keep what the team gives.",
                    "Leave", "Cancel", danger: true))
                return;

            _leaveHostedButton.IsEnabled = false;
            await App.State.Api.RemoveSharedWorldCollaboratorAsync(hosted.Id, me);
        }
        catch (Exception ex)
        {
            _leaveHostedButton.IsEnabled = true;
            SetStatus("Could not leave: " + ContentBundleService.Explain(ex, ex.Message), StatusKind.Error);
            return;
        }

        _leaveHostedButton.IsEnabled = true;
        try
        {
            _hosted = await App.State.Api.GetSharedWorldAsync(hosted.Id);
            SetStatus($"You left {hosted.Name}. What is left comes from a team or from it being public.", StatusKind.Success);
            await LoadVersionsAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(WorldDetailPage), ex);
            _hosted = null;
            App.State.Worlds.UnlinkSharedWorld(_world.Key);
            App.State.Worlds.SetSharingEnabled(_world.Key, false);
            _entry = App.State.Worlds.GetOrCreate(_world.Key);
            _versionList.Children.Clear();
            _suppress = true;
            try { ConfigureOverviewEditor(); } finally { _suppress = false; }
            SetStatus($"You left {hosted.Name}. Your save stays on this PC as an ordinary local world.", StatusKind.Success);
        }
    }

    /// <summary>Takes the published copy down from the server. Returns true if it is gone. The local
    /// save is never touched, and the confirmation says so.</summary>
    private async Task<bool> DeleteHostedWorldAsync()
    {
        if (_world is null || _entry?.SharedWorldId is not Guid sharedId) return false;
        if (!IsHostedOwner)
        {
            SetStatus("Only the owner can take this world down.", StatusKind.Error);
            return false;
        }

        var versions = _versionCount;
        var ok = await MainWindow.Current.ConfirmAsync("Delete Hosted World",
            $"Take '{_world.DisplayName}' down from the server?\n\n"
            + (versions > 0 ? $"All {versions} uploaded version{(versions == 1 ? "" : "s")} go with it, and " : "")
            + "everyone it was shared with loses access.\n\nYour local save on this machine is not touched.",
            "Delete Hosted World", "Cancel", danger: true);
        if (!ok) return false;

        _deleteHostedButton.IsEnabled = false;
        try
        {
            await App.State.Api.DeleteSharedWorldAsync(sharedId);
            App.State.Worlds.UnlinkSharedWorld(_world.Key);
            _entry = App.State.Worlds.GetOrCreate(_world.Key);
            _hosted = null;
            _versionList.Children.Clear();
            ConfigureOverviewEditor();
            SetStatus("The hosted world was deleted. Your local save is untouched.", StatusKind.Success);
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("Could not delete the hosted world: " + ContentBundleService.Explain(ex, ex.Message), StatusKind.Error);
            return false;
        }
        finally { ApplyHostedPermissions(); }
    }

    /// <summary>The hosted world this upload goes to: the linked one, or a new one this user owns. The
    /// grant is re-read here because the owner may have changed it since the page opened.</summary>
    private async Task<Guid> EnsureSharedWorldAsync(CancellationToken ct = default)
    {
        if (_world is null) throw new InvalidOperationException("World no longer exists.");
        _entry ??= App.State.Worlds.GetOrCreate(_world.Key);

        if (_entry.SharedWorldId is Guid existingId)
        {
            var hosted = await App.State.Api.GetSharedWorldAsync(existingId, ct);
            _hosted = hosted;
            if (!CanUploadHosted)
                throw new InvalidOperationException(
                    $"You can download {hosted.Name} but not upload to it. Ask {hosted.OwnerUsername} for upload access.");

            if (IsHostedOwner && OverviewPatch(hosted) is { } patch)
                await App.State.Api.UpdateSharedWorldAsync(existingId, patch, ct);
            return existingId;
        }

        var created = await App.State.Api.CreateSharedWorldAsync(new CreateWorldRequest(
            _world.DisplayName,
            string.IsNullOrWhiteSpace(_summaryBox.Text) ? null : _summaryBox.Text.Trim(),
            string.IsNullOrWhiteSpace(_descriptionBox.Text) ? null : _descriptionBox.Text.Trim(),
            SelectedVisibility(),
            SourceMinecraftVersion()), ct);
        App.State.Worlds.LinkSharedWorld(_world.Key, created.Id);
        _entry = App.State.Worlds.GetOrCreate(_world.Key);
        return created.Id;
    }

    private async Task LoadVersionsAsync()
    {
        if (_entry?.SharedWorldId is not Guid sharedId)
        {
            _versionList.Children.Clear();
            _versionCount = 0;
            _versionsEmpty.Text = "Upload the first hosted version to publish this world.";
            _versionsEmpty.IsVisible = IsSharingEnabled();
            return;
        }

        _refreshVersionsButton.IsEnabled = false;
        try
        {
            var detail = await App.State.Api.GetSharedWorldAsync(sharedId);
            _hosted = detail;
            _hostedProblem = null;
            ShowHostedOverview(detail);

            var downloadHint = CanDownloadHosted
                ? "Download this version into an instance"
                : $"You can see this world but not download it. Ask {detail.OwnerUsername} for download access.";
            _versionList.Children.Clear();
            _versionCount = detail.Versions.Count;
            foreach (var version in detail.Versions.OrderByDescending(v => v.PublishedAt))
                _versionList.Children.Add(VersionRow(sharedId, version, IsHostedOwner, CanDownloadHosted, downloadHint));

            _versionsEmpty.Text = "No hosted versions uploaded yet.";
            _versionsEmpty.IsVisible = _versionList.Children.Count == 0;
        }
        catch (Exception ex)
        {
            _hosted = null;
            _hostedProblem = DescribeHostedFailure(ex);
            SetStatus("Could not load uploaded versions: " + ContentBundleService.Explain(ex, ex.Message), StatusKind.Error);
        }
        finally
        {
            _refreshVersionsButton.IsEnabled = _entry?.SharedWorldId is Guid;
            ApplyHostedPermissions();
        }
    }

    private Control VersionRow(Guid sharedId, SharedWorldVersionInfo version, bool canDelete, bool canDownload, string downloadHint)
    {
        var download = IconButton("", downloadHint);
        download.IsEnabled = canDownload;
        download.Click += async (_, _) => await DownloadVersionAsync(sharedId, version, canDownload, downloadHint);
        var link = IconButton("", "Copy this version's download link");
        link.Click += async (_, _) =>
        {
            var url = $"{App.State.Settings.ServerUrl.TrimEnd('/')}/worlds/{sharedId}/files/{version.Id}";
            var copied = await CopyTextAsync(this, url);
            SetStatus(copied ? "Download link copied." : "The clipboard is busy. Try again.", copied ? StatusKind.Success : StatusKind.Error);
        };
        var delete = IconButton("", "Delete this uploaded version");
        delete.IsVisible = canDelete;
        delete.Click += async (_, _) => await DeleteVersionAsync(sharedId, version);

        var head = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                Text(version.VersionString, "h3"),
                Text(string.IsNullOrWhiteSpace(version.McVersion) ? "Any MC" : $"MC {version.McVersion}", "caption")
            }
        };
        var meta = Text($"{version.FileName} · {FormatSize(version.FileSize)} · {TimeFormat.DateTime(version.PublishedAt)}", "caption");
        var texts = new StackPanel { Children = { head, meta } };
        if (!string.IsNullOrWhiteSpace(version.Changelog))
        {
            var log = Text(version.Changelog!, "muted");
            log.Margin = new Thickness(0, 4, 0, 0);
            texts.Children.Add(log);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Top,
            Children = { download, link, delete } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(texts);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        return Card(grid);
    }

    private async Task DownloadVersionAsync(Guid sharedId, SharedWorldVersionInfo version, bool canDownload, string hint)
    {
        if (!canDownload) { SetStatus(hint, StatusKind.Error); return; }
        string? tmp = null;
        try
        {
            if (_allPacks.Count == 0) _allPacks = await App.State.Api.ListPacksAsync();
            if (_allPacks.Count == 0)
            {
                SetStatus("Create an instance before downloading a world.", StatusKind.Error);
                return;
            }

            var pack = await PickInstanceAsync("Download World To...",
                $"Version {version.VersionString} will land in this instance's saves folder.", _allPacks, "Download");
            if (pack is null) return;

            var ct = BeginBusy($"Downloading {version.VersionString}...");
            try
            {
                tmp = Path.Combine(Path.GetTempPath(), $"cl-world-{Guid.NewGuid():N}.zip");
                await using (var stream = await App.State.Api.DownloadSharedWorldVersionAsync(sharedId, version.Id, ct))
                await using (var fs = File.Create(tmp))
                    await stream.CopyToAsync(fs, ct);

                SetStatus($"Extracting into {pack.Name}...");
                var folder = await App.State.Worlds.ImportZipAsync(tmp, pack.Id, pack.Name, _world?.DisplayName, BarProgress(), ct);
                // Link the new save to the same hosted world, so its page publishes there instead of hosting a second one.
                App.State.Worlds.LinkSharedWorld(WorldService.Key(pack.Id, folder), sharedId);
                SetStatus($"Downloaded into {pack.Name} as {folder}.", StatusKind.Success);
            }
            finally { EndBusy(); }
        }
        catch (OperationCanceledException) { SetStatus("Download cancelled."); }
        catch (Exception ex) { SetStatus("Download failed: " + ex.Message, StatusKind.Error); }
        finally
        {
            if (tmp is not null) { try { File.Delete(tmp); } catch { /* best effort */ } }
        }
    }

    private async Task DeleteVersionAsync(Guid sharedId, SharedWorldVersionInfo version)
    {
        if (!IsHostedOwner) { SetStatus("Only the world's owner can delete a version.", StatusKind.Error); return; }
        try
        {
            var ok = await MainWindow.Current.ConfirmAsync("Delete Version",
                $"Delete version {version.VersionString} from the server?\n\n"
                + "Anyone who has not downloaded it yet will no longer be able to. The world page and its other versions stay.",
                "Delete Version", "Cancel", danger: true);
            if (!ok) return;
            await App.State.Api.DeleteSharedWorldVersionAsync(sharedId, version.Id);
            await LoadVersionsAsync();
            SetStatus($"Version {version.VersionString} deleted.", StatusKind.Success);
        }
        catch (Exception ex) { SetStatus("Could not delete the version: " + ex.Message, StatusKind.Error); }
    }

    private string? SourceMinecraftVersion()
    {
        if (_world is null) return null;
        // Prefer what the save itself was last written by; fall back to the instance's version.
        return _world.Info.VersionName ?? _allPacks.FirstOrDefault(p => p.Id == _world.SourcePackId)?.MinecraftVersion;
    }

    private static string SafeZipName(string name)
    {
        var clean = WorldService.SafeFolderName(name);
        return clean.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? clean : clean + ".zip";
    }

    // ── the Instances tab ────────────────────────────────────────────────────

    private static LibraryItem? FindTemplate(WorldInfo world)
    {
        try
        {
            return App.State.Library.Scan(LibraryKind.World).FirstOrDefault(i =>
                string.Equals(i.FileName, world.FolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(i.FileName), world.FolderName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(WorldDetailPage), ex);
            return null;
        }
    }

    /// <summary>Fills the instance list: which instances have this world, and what happens to the ones
    /// that do not. The tick means "offered to this instance"; ticking an empty box copies the world in;
    /// unticking never deletes a copy. Without a library copy the boxes are shown but disabled.</summary>
    private void FillInstanceStates()
    {
        if (_world is null) return;
        _instanceList.Children.Clear();

        const string copied =
            "A world is COPIED into an instance, never shared with it: Minecraft writes a save continuously while it runs, "
            + "so two instances on the same bytes would corrupt both. ";
        _instanceNote.Text = copied + (_template is null
            ? "Every instance is ticked to begin with. Nothing is being handed out from this world yet: switch it on on the Worlds page and the launcher takes its own copy, then these ticks decide which instances get one."
            : _template.AutoApply
                ? "Every instance is ticked to begin with. Ticking an empty one copies this world in; each copy is a SEPARATE world from the moment it is played. Unticking stops offering it and DELETES NOTHING: a copy already made stays where it is."
                : "Every instance is ticked to begin with. This world is switched OFF on the Worlds page, so nothing is copied anywhere yet: these ticks are what will happen when you switch it on.");

        if (_copies.Count > 0)
        {
            var names = _allPacks.Where(p => _copies.ContainsKey(p.Id))
                                 .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                                 .Select(p => p.Name).ToList();
            _instanceNote.Text += $"  {string.Join(", ", names)} also {(names.Count == 1 ? "has" : "have")} a save of this name: "
                                + $"{names.Count} separate save{(names.Count == 1 ? "" : "s")} with separate progress, because a save is never shared. "
                                + "Each one is listed below with what has become of it.";
        }

        var boxes = new List<(CheckBox Box, PackSummary Pack, bool HasCopy)>();
        foreach (var pack in _allPacks.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var isSource = pack.Id == _world.SourcePackId;
            var copy = _copies.GetValueOrDefault(pack.Id);
            var has = isSource || copy is not null;

            InstanceContentOverrides? overrides = null;
            try { overrides = App.State.ContentDefaults.OverridesFor(pack.Id); }
            catch (Exception ex) { AppLog.LogError(nameof(WorldDetailPage), ex); }

            var offered = isSource || _template is null || ContentLibraryPlacement.IsTicked(_template, pack, overrides);
            var canTick = !isSource && _template is not null;
            var tip = isSource
                ? "This is the instance the save lives in."
                : _template is null
                    ? "Switch this world on on the Worlds page first: the launcher needs its own copy before it can hand one to anybody."
                    : copy is not null
                        ? $"{pack.Name} has its own copy at saves/{copy.Folder}. Unticking stops this world being offered here and leaves that copy alone: it is that instance's world now. To delete it, open this world's '...' menu on the Worlds page and pick Delete from {pack.Name}."
                        : $"Copy this world into {pack.Name}. It becomes a separate save there: playing it changes nothing here, and nothing is ever copied back.";

            var box = new CheckBox { IsChecked = offered, IsEnabled = canTick, VerticalAlignment = VerticalAlignment.Top };
            ToolTip.SetTip(box, tip);
            boxes.Add((box, pack, has));

            var name = Text(pack.Name + (isSource ? "  (this save lives here)" : ""), "h3");
            var version = Text(pack.IsEmpty ? "EMPTY"
                : pack.Loader == LoaderKind.None ? $"MC {pack.MinecraftVersion}"
                : $"MC {pack.MinecraftVersion} · {pack.Loader}", "caption");
            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { name, version } };
            if (copy is { Diverged: true })
            {
                var pill = new Border { Child = new TextBlock { Text = "DIVERGED", FontSize = 10 }, VerticalAlignment = VerticalAlignment.Center };
                pill.Classes.Add("pill");
                pill.Classes.Add("warning");
                top.Children.Add(pill);
            }
            var line = Text(DescribeInstance(pack, copy), "muted");
            var texts = new StackPanel { Children = { top, line }, Margin = new Thickness(10, 0, 0, 0) };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            grid.Children.Add(box);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);
            _instanceList.Children.Add(Card(grid));
        }

        foreach (var (box, pack, hasCopy) in boxes)
        {
            var thisPack = pack;
            var thisHas = hasCopy;
            box.IsCheckedChanged += async (_, _) =>
            {
                if (_suppress || _world is null || _template is not { } item) return;
                try
                {
                    var ticked = boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Pack.Id).ToHashSet();
                    ContentLibraryPlacement.SetTicked(item, _allPacks, ticked);

                    if (box.IsChecked != true)
                    {
                        SetStatus($"{_world.DisplayName} is no longer offered to {thisPack.Name}."
                                + (thisHas ? " The copy already there stays exactly where it is." : ""));
                        await ReloadAsync();
                        return;
                    }
                    if (thisHas) { await ReloadAsync(); return; }
                    await CopyIntoAsync(thisPack);
                }
                catch (Exception ex) { SetStatus("That could not be saved: " + ex.Message, StatusKind.Error); }
            };
        }
    }

    /// <summary>One sentence on where this world stands in one instance. An existing copy comes first,
    /// since nothing is ever copied over it.</summary>
    private string DescribeInstance(PackSummary pack, InstanceCopy? copy)
    {
        if (pack.Id == _world!.SourcePackId)
            return "this is the save on this page: it belongs to this instance and nothing on this page writes over it";

        if (copy is not null)
            return copy.Diverged
                ? $"has its own copy at saves/{copy.Folder}, played since it was copied: it is a different world from this one now, and nothing is ever copied over it"
                : $"has its own copy at saves/{copy.Folder}: the same save as this one so far, and nothing is ever copied over it again";

        return ContentWriteGate.Allows(App.State.Instances, pack.Id, duringLaunch: false, out var blocked)
            ? "does not have this world: tick to copy it in"
            : blocked;
    }

    /// <summary>Which instances hold a copy of this save, and whether that copy has been played since.
    /// Kept cheap: a folder check and one file stamp per instance, off the UI thread.</summary>
    private async Task<Dictionary<Guid, InstanceCopy>> ReadCopiesAsync(WorldInfo world, string? templateKey)
    {
        var packs = _allPacks.ToList();
        var sourceStamp = LevelStamp(world.FolderPath);

        return await Task.Run(() =>
        {
            var found = new Dictionary<Guid, InstanceCopy>();
            foreach (var pack in packs)
            {
                if (pack.Id == world.SourcePackId) continue;
                try
                {
                    var saves = App.State.Worlds.SavesDir(pack.Id, pack.Name);
                    string? folder = null;

                    if (templateKey is not null
                        && App.State.ContentDefaults.OverridesFor(pack.Id).WorldFolderFor(templateKey) is { Length: > 0 } recorded
                        && Directory.Exists(Path.Combine(saves, recorded)))
                        folder = recorded;

                    if (folder is null && Directory.Exists(Path.Combine(saves, world.FolderName)))
                        folder = world.FolderName;
                    if (folder is null) continue;

                    var path = Path.Combine(saves, folder);
                    var stamp = LevelStamp(path);
                    found[pack.Id] = new InstanceCopy(folder, path, stamp, Diverged: stamp != sourceStamp);
                }
                catch (Exception ex) { AppLog.LogError(nameof(WorldDetailPage), ex); }
            }
            return found;
        });
    }

    private static DateTimeOffset? LevelStamp(string worldDir)
    {
        try
        {
            var level = Path.Combine(worldDir, "level.dat");
            return File.Exists(level) ? File.GetLastWriteTimeUtc(level) : null;
        }
        catch (Exception ex) { AppLog.LogError(nameof(WorldDetailPage), ex); return null; }
    }

    /// <summary>One instance's copy of the save on the page.</summary>
    private sealed record InstanceCopy(string Folder, string Path, DateTimeOffset? Stamp, bool Diverged);

    /// <summary>Copies this save into one instance, with confirmation. The only copy path on this page.</summary>
    private async Task CopyIntoAsync(PackSummary pack)
    {
        if (_world is null) return;
        try
        {
            if (!await MainWindow.Current.ConfirmAsync($"Copy Into {pack.Name}",
                    $"Copy '{_world.DisplayName}' ({FormatSize(_world.SizeBytes)}) into {pack.Name}'s saves folder?\n\n"
                    + "It becomes a SEPARATE world there. Playing it in one instance changes nothing in the other, "
                    + "and neither is ever copied over the other.\n\n"
                    + "Removing it later means deleting that instance's save: this page will not do that for you.",
                    "Copy It In", "Cancel"))
            {
                await ReloadAsync();
                return;
            }
            if (InUse(pack.Id, "copying a world into it")) return;

            var ct = BeginBusy($"Copying into {pack.Name}...");
            try
            {
                var folder = await App.State.Worlds.CopyToPackAsync(_world, pack.Id, pack.Name, BarProgress(), ct);
                EndBusy();
                await ReloadAsync();
                SetStatus($"Copied into {pack.Name} as saves/{folder}. It is that instance's own world from now on.", StatusKind.Success);
            }
            finally { EndBusy(); }
        }
        catch (OperationCanceledException) { SetStatus("Copy cancelled."); }
        catch (Exception ex) { SetStatus("Copy failed: " + ex.Message, StatusKind.Error); }
    }

    // ── play ─────────────────────────────────────────────────────────────────

    /// <summary>Launches an instance with this world, copying the save in first when it lives elsewhere.
    /// If the target already has a copy, the user picks which one to play.</summary>
    private async Task PlayAsync(Guid packId)
    {
        if (_world is null) return;
        SetStatus("Launching...");
        try
        {
            var pack = await App.State.Api.GetPackAsync(packId);

            if (packId != _world.SourcePackId)
            {
                var target = Path.Combine(App.State.Packs.GameDir(pack.Id), "saves", _world.FolderName);
                var replace = false;
                if (Directory.Exists(target))
                {
                    var theirs = WorldService.ReadMeta(target).LastPlayed ?? (DateTimeOffset)Directory.GetLastWriteTime(target);
                    var mine = _world.Info.LastPlayed ?? _world.LastModified;
                    // Replace is the confirm button, so dismissing the dialog plays the existing copy and loses no progress.
                    replace = await MainWindow.Current.ConfirmAsync($"{_world.DisplayName} Is Already in {pack.Name}",
                        "That instance already has a copy of this save.\n\n"
                        + $"Copy in {pack.Name}: last played {TimeFormat.DateTime(theirs)}\n"
                        + $"This save in {_world.SourcePackName}: last played {TimeFormat.DateTime(mine)}\n\n"
                        + $"Replacing overwrites the copy in {pack.Name} and everything done in it.",
                        "Replace It With This Save", $"Play the Copy in {pack.Name}", danger: true);
                }

                if (!Directory.Exists(target) || replace)
                {
                    var ct = BeginBusy($"Copying the save into {pack.Name}...");
                    try
                    {
                        // Replace never deletes first: a copy cancelled halfway would leave a partial world.
                        if (replace) await WorldService.ReplaceWorldAsync(_world.FolderPath, target, BarProgress(), ct);
                        else await WorldService.CopyWorldAsync(_world.FolderPath, target, BarProgress(), ct);
                    }
                    finally { EndBusy(); }
                    WorldService.Invalidate(target);
                }
            }

            var said = "";
            var ok = await InstancePlay.PlayAsync(pack, (text, _) => said = text);
            SetStatus(ok ? $"Launched {pack.Name}." : said, ok ? StatusKind.Success : StatusKind.Neutral);
        }
        catch (OperationCanceledException) { SetStatus("Cancelled."); }
        catch (Exception ex) { SetStatus("Launch failed: " + ex.Message, StatusKind.Error); }
    }
}
