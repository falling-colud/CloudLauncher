using Avalonia.Controls;
using Avalonia.Interactivity;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>One save in the Worlds tab (the Windows launcher's WorldRow, as the tab shows it).</summary>
public sealed class InstanceWorldRow(WorldInfo source)
{
    public WorldInfo Source { get; } = source;
    public string DisplayName => Source.DisplayName;

    /// <summary>The line under the world's name: when it was last played, and what wrote it.</summary>
    public string MetaLabel
    {
        get
        {
            var when = Source.Info.LastPlayed is { } played
                ? $"Played {TimeFormat.DateTime(played)}"
                : $"Modified {TimeFormat.DateTime(Source.LastModified)}";
            return Source.Info.VersionName is { Length: > 0 } v ? $"{when} · MC {v}" : when;
        }
    }

    /// <summary>The save's folder: two saves can have the same display name and only the folder tells
    /// them apart.</summary>
    public string CompatibilityLabel => $"saves/{Source.FolderName}";

    /// <summary>Everything about the world that does not fit on the card.</summary>
    public string ToolTipText
    {
        get
        {
            var info = Source.Info;
            var lines = new List<string>
            {
                Source.DisplayName,
                $"Folder: {Source.FolderPath}",
                $"Instance: {Source.SourcePackName}",
                $"Size: {Size(Source.SizeBytes)}",
                $"Mode: {info.GameModeLabel} · {info.DifficultyLabel}" +
                    (info.Hardcore ? " · hardcore" : "") + (info.AllowCommands ? " · cheats on" : ""),
                $"Minecraft: {info.VersionLabel}",
                $"Seed: {info.SeedLabel}"
            };
            lines.Add(info.LastPlayed is { } played
                ? $"Last played: {TimeFormat.LongDateTime(played)}"
                : $"Last modified: {TimeFormat.LongDateTime(Source.LastModified)}");
            return string.Join("\n", lines);
        }
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):0.#} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        >= 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes} B"
    };
}

/// <summary>
/// The instance page's Worlds tab: the saves inside this instance's game/saves folder, each with its
/// folder, and (beside the Windows tab's compatibility editor, which the Linux launcher does not have
/// yet) a Data Packs button that opens the world's data packs and the always-on ones.
/// </summary>
public partial class InstanceWorldsView : UserControl
{
    private readonly PackDetail _pack;
    private int _generation;

    /// <summary>For the XAML previewer only.</summary>
    public InstanceWorldsView()
    {
        InitializeComponent();
        _pack = null!;
    }

    public InstanceWorldsView(PackDetail pack)
    {
        InitializeComponent();
        _pack = pack;
        AttachedToVisualTree += (_, _) => _ = RefreshWorldsAsync();
    }

    private async Task RefreshWorldsAsync()
    {
        var generation = ++_generation;
        WorldCountLabel.Text = "Scanning saves...";
        try
        {
            var packId = _pack.Id;
            var packName = _pack.Name;
            var worlds = await Task.Run(() => App.State.Worlds.ScanPack(packId, packName));
            if (generation != _generation) return;
            var rows = worlds.Select(w => new InstanceWorldRow(w)).ToList();
            WorldsList.ItemsSource = rows;
            WorldCountLabel.Text = $"{rows.Count} save{(rows.Count == 1 ? "" : "s")}";
            WorldsEmptyLabel.IsVisible = rows.Count == 0;
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            AppLog.LogError(nameof(InstanceWorldsView), ex);
            WorldCountLabel.Text = "The saves could not be read.";
        }
    }

    private void OnWorldOpenFolder(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is InstanceWorldRow row && !SafeLaunch.OpenFolder(row.Source.FolderPath))
            WorldCountLabel.Text = "Could not open that folder.";
    }

    /// <summary>The world's data packs and the always-on ones, as a card over the page.</summary>
    private async void OnWorldDataPacks(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not InstanceWorldRow row) return;
        try
        {
            var done = new TaskCompletionSource<bool>();
            var title = new TextBlock { Text = row.DisplayName, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
            title.Classes.Add("h2");
            var panel = new DataPacksPanel { MaxHeight = 520, Margin = new(0, 14, 0, 0) };
            var close = new Button { Content = "Close", MinWidth = 90, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
            close.Classes.Add("primary");
            close.Click += (_, _) => done.TrySetResult(true);
            var card = new Border { Width = 720, Child = new StackPanel { Children = { title, panel, close } } };
            card.Classes.Add("dialog");
            _ = panel.LoadAsync(InstanceTabsUi.SummaryOf(_pack), row.Source);
            await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(true));
        }
        catch (Exception ex) { AppLog.LogError(nameof(InstanceWorldsView), ex); }
    }
}
