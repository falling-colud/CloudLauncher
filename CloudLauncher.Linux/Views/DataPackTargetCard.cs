using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>What <see cref="DataPackTargetCard"/> needs to ask where a data pack goes.</summary>
/// <param name="PreferredPackId">The instance to start on.</param>
/// <param name="PreferredWorldDir">A save to tick to start with.</param>
/// <param name="PackName">The listing's title, for the card's heading.</param>
/// <param name="FilePath">The downloaded zip.</param>
/// <param name="GameVersions">The Minecraft versions the store lists for this build, for the version
/// warning. Empty means unknown.</param>
public sealed record DataPackTargetRequest(
    IReadOnlyList<PackSummary> Packs,
    Guid? PreferredPackId,
    string? PreferredWorldDir,
    string PackName,
    string FilePath,
    IReadOnlyList<string> GameVersions);

/// <summary>Where the user said a data pack goes: some worlds of one instance, and possibly the
/// instance's always-on folder.</summary>
public sealed record DataPackTarget(PackSummary Pack, IReadOnlyList<WorldInfo> Worlds, GlobalPackFolder? Global);

/// <summary>A world row in the card.</summary>
public sealed class DataPackWorldChoice(WorldInfo world, bool isChecked)
{
    public WorldInfo World { get; } = world;
    public string Name => World.DisplayName;
    public string Meta =>
        string.Join("  ·  ", new[]
        {
            World.FolderName,
            World.Info.VersionName is { Length: > 0 } v ? $"MC {v}" : null,
            World.Info.LastPlayed is { } played ? $"played {TimeFormat.Date(played)}" : null
        }.Where(s => s is not null));
    public bool IsChecked { get; set; } = isChecked;
}

/// <summary>
/// The "which worlds?" step after a data pack download (the Windows launcher's DataPackTargetCard): one
/// instance, its worlds as ticks, and "every world" when the instance has a mod that loads data packs
/// globally. One instance per install: a data pack goes into saves, and a tick list of every save in
/// every instance would be long and mostly wrong. Without a global-pack mod the card says why there is
/// no "every world" box.
/// </summary>
/// <remarks>The Linux launcher has no data pack browser yet, so nothing opens this card today; it is
/// here so the browser can use it as the Windows one does.</remarks>
public sealed class DataPackTargetCard : Border
{
    private readonly TaskCompletionSource<DataPackTarget?> _tcs = new();
    private readonly DataPackTargetRequest _request;
    private readonly ComboBox _instanceBox = new();
    private readonly TextBlock _versionWarning = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0), IsVisible = false };
    private readonly Border _globalCard = new() { IsVisible = false, Margin = new(0, 0, 0, 10), Padding = new(12) };
    private readonly CheckBox _globalBox = new() { Content = "Every world, new ones too" };
    private readonly TextBlock _globalNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new(24, 4, 0, 0) };
    private readonly TextBlock _noGlobalNote = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Margin = new(0, 0, 0, 10),
        IsVisible = false,
        Text = "Without a mod like Paxi, Global Packs or Open Loader in this instance, a data pack only goes into the worlds you tick here. Worlds you make later won't have it."
    };
    private readonly StackPanel _worldList = new();
    private readonly TextBlock _worldsEmpty = new()
    {
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        MaxWidth = 420,
        IsVisible = false
    };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0) };
    private readonly Button _install = new() { Content = "Install", IsEnabled = false };
    private readonly List<(CheckBox Box, DataPackWorldChoice Choice)> _boxes = [];
    private GlobalPackFolder? _global;
    private int _loadGeneration;

    private sealed record PackItem(PackSummary Pack)
    {
        public override string ToString() => Pack.Name;
    }

    private DataPackTargetCard(DataPackTargetRequest request)
    {
        _request = request;
        Classes.Add("dialog");
        Width = 560;

        var title = new TextBlock { Text = $"Install {request.PackName}", TextWrapping = TextWrapping.Wrap };
        title.Classes.Add("h2");
        var file = new TextBlock { Text = Path.GetFileName(request.FilePath), Margin = new(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        file.Classes.Add("caption");
        var intro = new TextBlock
        {
            Text = "A data pack belongs to a world. Pick the instance, then tick the worlds that get it.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new(0, 10, 0, 0)
        };
        intro.Classes.Add("muted");
        var instanceLabel = new TextBlock { Text = "Instance", Margin = new(0, 14, 0, 4) };
        instanceLabel.Classes.Add("caption");
        _instanceBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        _versionWarning.Classes.Add("caption");
        _versionWarning.Bind(TextBlock.ForegroundProperty, _versionWarning.GetResourceObservable("WarningBrush"));

        _globalCard.Classes.Add("well");
        _globalNote.Classes.Add("caption");
        _globalCard.Child = new StackPanel { Children = { _globalBox, _globalNote } };
        _noGlobalNote.Classes.Add("caption");
        _summary.Classes.Add("caption");

        var all = new Button { Content = "All" };
        all.Classes.Add("link");
        var none = new Button { Content = "None" };
        none.Classes.Add("link");
        all.Click += (_, _) => SetAll(true);
        none.Click += (_, _) => SetAll(false);
        var worldsHead = new TextBlock { Text = "Worlds" };
        worldsHead.Classes.Add("h3");
        var headRow = new DockPanel { Margin = new(0, 0, 0, 6) };
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { all, none } };
        DockPanel.SetDock(links, Dock.Right);
        headRow.Children.Add(links);
        headRow.Children.Add(worldsHead);

        var worldsWell = new Border { Padding = new(10, 6) };
        worldsWell.Classes.Add("well");
        worldsWell.Child = new Panel
        {
            MinHeight = 60,
            Children = { new ScrollViewer { MaxHeight = 240, Content = _worldList }, _worldsEmpty }
        };
        _worldsEmpty.Classes.Add("caption");

        var cancel = new Button { Content = "Cancel" };
        cancel.Classes.Add("ghost");
        _install.Classes.Add("primary");
        cancel.Click += (_, _) => _tcs.TrySetResult(null);
        _install.Click += OnInstall;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new(0, 16, 0, 0),
            Children = { cancel, _install }
        };

        var packs = request.Packs.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(p => new PackItem(p)).ToList();
        _instanceBox.ItemsSource = packs;
        _instanceBox.SelectedItem = packs.FirstOrDefault(p => p.Pack.Id == request.PreferredPackId) ?? packs.FirstOrDefault();
        if (packs.Count == 0)
        {
            _worldsEmpty.Text = "There are no instances yet. Make one first, then play it once to create a world.";
            _worldsEmpty.IsVisible = true;
        }
        _globalBox.IsCheckedChanged += (_, _) => UpdateChrome();
        _instanceBox.SelectionChanged += async (_, _) =>
        {
            try { await LoadInstanceAsync(); }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(DataPackTargetCard), ex);
                _summary.Text = "That instance's worlds could not be read: " + ex.Message;
            }
        };

        Child = new StackPanel
        {
            Children =
            {
                title, file, intro, instanceLabel, _instanceBox, _versionWarning,
                new StackPanel
                {
                    Margin = new(0, 14, 0, 0),
                    Children = { _globalCard, _noGlobalNote, headRow, worldsWell }
                },
                _summary, buttons
            }
        };
        UpdateChrome();
        _ = LoadInstanceAsync();
    }

    public Task<DataPackTarget?> Result => _tcs.Task;

    public void Cancel() => _tcs.TrySetResult(null);

    /// <summary>Shows the card over the page; null when the user backed out.</summary>
    public static async Task<DataPackTarget?> ShowAsync(MainWindow host, DataPackTargetRequest request)
    {
        var card = new DataPackTargetCard(request);
        await host.ShowCardAsync(card, card.Result, card.Cancel);
        return card.Result.Result;
    }

    private PackSummary? SelectedPack => (_instanceBox.SelectedItem as PackItem)?.Pack;

    /// <summary>Reads the instance's worlds and its global-pack mods, off the UI thread.</summary>
    private async Task LoadInstanceAsync()
    {
        if (SelectedPack is not { } pack) return;
        var generation = ++_loadGeneration;
        _worldList.Children.Clear();
        _boxes.Clear();
        _worldsEmpty.Text = "Reading worlds...";
        _worldsEmpty.IsVisible = true;

        var (worlds, folders) = await Task.Run(() =>
        {
            List<WorldInfo> found;
            try { found = App.State.Worlds.ScanPack(pack); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { found = []; }
            var global = App.State.GlobalPacks.FoldersFor(pack.Id, pack.Name, pack.MinecraftVersion, GlobalPackKind.Data);
            return (found, global);
        });
        if (generation != _loadGeneration) return;

        var preferred = _request.PreferredWorldDir;
        var choices = worlds
            .OrderByDescending(w => w.Info.LastPlayed ?? w.LastModified)
            .Select(w => new DataPackWorldChoice(w,
                preferred is not null && string.Equals(Path.GetFullPath(w.FolderPath), Path.GetFullPath(preferred),
                    StringComparison.OrdinalIgnoreCase)))
            .ToList();
        foreach (var choice in choices)
        {
            var box = new CheckBox { Content = choice.Name, IsChecked = choice.IsChecked };
            box.IsCheckedChanged += (_, _) =>
            {
                choice.IsChecked = box.IsChecked == true;
                UpdateChrome();
            };
            var meta = new TextBlock { Text = choice.Meta, Margin = new(28, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            meta.Classes.Add("caption");
            _worldList.Children.Add(new StackPanel { Margin = new(0, 4), Children = { box, meta } });
            _boxes.Add((box, choice));
        }
        _worldsEmpty.Text = DataPackService.VersionHasDataPacks(pack.MinecraftVersion)
            ? "This instance has no worlds yet. Play it once to make one, then add the pack from that world's page."
            : $"Minecraft {pack.MinecraftVersion} has no data packs. They arrived in 1.13.";
        _worldsEmpty.IsVisible = choices.Count == 0;

        _global = GlobalPackService.DefaultTarget(folders);
        _globalCard.IsVisible = _global is not null;
        _noGlobalNote.IsVisible = _global is null;
        _globalBox.IsChecked = false;
        if (_global is not null)
        {
            _globalBox.Content = _global.NewWorldsOnly ? "New worlds" : "Every world, new ones too";
            _globalNote.Text = (_global.NewWorldsOnly
                    ? $"{_global.LoadedByLabel} adds it to each world you create from now on. "
                    : $"Always on, loaded by {_global.LoadedByLabel}: every world in {pack.Name} gets it, and can't switch it off. ")
                + $"It goes in {_global.RelativeDir}/.";
        }

        _versionWarning.Text = VersionNote(pack.MinecraftVersion);
        _versionWarning.IsVisible = _versionWarning.Text.Length > 0;
        UpdateChrome();
    }

    /// <summary>A warning when the store doesn't list this build for the instance's version. Only a
    /// warning: data packs often work across versions that share a pack format, and store tags lag.</summary>
    private string VersionNote(string? mc)
    {
        if (string.IsNullOrWhiteSpace(mc) || _request.GameVersions.Count == 0) return "";
        var listed = _request.GameVersions
            .Where(v => char.IsDigit(v.FirstOrDefault()))
            .ToList();
        if (listed.Count == 0 || listed.Contains(mc, StringComparer.OrdinalIgnoreCase)) return "";
        return $"This build is listed for Minecraft {string.Join(", ", listed.Take(4))}{(listed.Count > 4 ? "..." : "")}, "
             + $"and this instance runs {mc}. It may still load; the game says so in the world's data pack screen if not.";
    }

    private void SetAll(bool value)
    {
        foreach (var (box, _) in _boxes) box.IsChecked = value;
        UpdateChrome();
    }

    private void UpdateChrome()
    {
        var worlds = _boxes.Count(b => b.Box.IsChecked == true);
        var global = _globalBox.IsChecked == true && _global is not null;
        _install.IsEnabled = SelectedPack is not null && (worlds > 0 || global);
        _summary.Text = (worlds, global) switch
        {
            (0, false) => "Nothing ticked yet.",
            (0, true) => "Goes into the always-on folder only.",
            (_, true) => $"Goes into {worlds} world{(worlds == 1 ? "" : "s")} and the always-on folder. "
                         + "A world with both would load it twice, so pick one or the other.",
            _ => $"Goes into {worlds} world{(worlds == 1 ? "" : "s")}."
        };
    }

    private void OnInstall(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedPack is not { } pack) return;
        var worlds = _boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Choice.World).ToList();
        var global = _globalBox.IsChecked == true ? _global : null;
        if (worlds.Count == 0 && global is null) return;
        _tcs.TrySetResult(new DataPackTarget(pack, worlds, global));
    }

    /// <summary>Copies the pack to every target and returns one line for the status bar. Runs on a
    /// worker thread; each target is tried on its own, so one world in use doesn't stop the rest.</summary>
    public static string Place(DataPackTarget target, string sourcePath)
    {
        var placed = new List<string>();
        var failed = new List<string>();
        foreach (var world in target.Worlds)
        {
            try
            {
                App.State.DataPacks.Add(target.Pack.Id, world.FolderPath, sourcePath);
                placed.Add(world.DisplayName);
            }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(DataPackTargetCard), ex);
                failed.Add($"{world.DisplayName}: {ex.Message}");
            }
        }
        if (target.Global is { } folder)
        {
            try
            {
                App.State.GlobalPacks.Install(target.Pack.Id, target.Pack.Name, folder, sourcePath);
                placed.Add($"every world ({folder.LoadedByLabel})");
            }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(DataPackTargetCard), ex);
                failed.Add($"always-on folder: {ex.Message}");
            }
        }

        var name = Path.GetFileName(sourcePath);
        var head = placed.Count == 0
            ? $"{name} was not installed"
            : $"{name} is in {string.Join(", ", placed)} in {target.Pack.Name}"
              + (target.Worlds.Count > 0 && placed.Count > 0 ? ". It loads the next time the world opens" : "");
        return failed.Count == 0 ? head + "." : $"{head}. {failed.Count} failed: {failed[0]}";
    }
}
