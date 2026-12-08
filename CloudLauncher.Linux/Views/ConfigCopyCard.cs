using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.ContentLibraryUi;

namespace CloudLauncher.Views;

/// <summary>
/// A card that picks which instances a config file (or a folder of them) is copied into, and shows what
/// that would do to each one (the Windows launcher's ConfigCopyCard). Each row says whether the copy would
/// replace existing files and whether the destination's sync rules would share the change with other
/// people, before anything is written. Nothing is ticked at first, so a stray click can't overwrite every
/// instance.
/// </summary>
internal sealed class ConfigCopyCard : UserControl
{
    private readonly TaskCompletionSource<bool> _tcs = new();
    private readonly List<(PackSummary Pack, CheckBox Box, bool Shared)> _targets = new();
    private readonly IReadOnlyList<PackSummary> _allTargets;
    private readonly IReadOnlyList<string> _paths;
    private readonly StackPanel _list = new() { Spacing = 6 };
    private readonly StackPanel _busy = new() { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _footer = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _copy = new() { Content = "Copy", IsEnabled = false, MinWidth = 90 };

    /// <summary>The instances the user ticked, or null when the card was cancelled.</summary>
    public List<PackSummary>? ChosenTargets { get; private set; }

    /// <summary>What the copy would do, so the caller can name the numbers in its confirm.</summary>
    public ConfigHubService.CopyPreview? Preview { get; private set; }

    public Task<bool> Completion => _tcs.Task;

    public void Close() => _tcs.TrySetResult(true);

    /// <param name="sourceName">The instance the files come from.</param>
    /// <param name="paths">Game-relative paths to copy.</param>
    /// <param name="targets">Every instance except the source.</param>
    public ConfigCopyCard(string sourceName, IReadOnlyList<string> paths, IReadOnlyList<PackSummary> targets)
    {
        _allTargets = targets;
        _paths = paths;
        var (width, height) = ConfigCardSize.For(640, 580);
        Width = Math.Min(width, 640);
        Height = height;

        var title = new TextBlock
        {
            Text = paths.Count == 1 ? "Copy this file to..." : $"Copy {paths.Count} files to...",
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        title.Classes.Add("h2");
        var sub = new TextBlock
        {
            Text = paths.Count == 1
                ? $"{paths[0]} from {sourceName}."
                : $"{paths.Count} files from {sourceName}, keeping the same folder structure.",
            TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 0)
        };
        sub.Classes.Add("muted");
        var head = new StackPanel { Children = { title, sub } };

        _count.Text = $"{targets.Count} other instance(s)";
        _count.Classes.Add("caption");
        var all = new Button { Content = "Select all" };
        all.Classes.Add("link");
        all.FontSize = 11;
        all.Click += (_, _) => SetAll(true);
        var none = new Button { Content = "None" };
        none.Classes.Add("link");
        none.FontSize = 11;
        none.Click += (_, _) => SetAll(false);
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { all, none } };
        var bar = new DockPanel { Margin = new(0, 14, 0, 8) };
        DockPanel.SetDock(links, Dock.Right);
        bar.Children.Add(links);
        bar.Children.Add(_count);

        _footer.Text = "Anything replaced is backed up next to itself first.";
        _footer.Classes.Add("caption");
        Res(_footer, TextBlock.ForegroundProperty, "TextTertiaryBrush");
        var cancel = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) =>
        {
            ChosenTargets = null;
            Close();
        };
        _copy.Classes.Add("primary");
        _copy.HorizontalContentAlignment = HorizontalAlignment.Center;
        _copy.Click += (_, _) =>
        {
            ChosenTargets = _targets.Where(t => t.Box.IsChecked == true).Select(t => t.Pack).ToList();
            Close();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancel, _copy } };
        var foot = new DockPanel { Margin = new(0, 14, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Right);
        foot.Children.Add(buttons);
        foot.Children.Add(new Border { Child = _footer, Margin = new(0, 0, 12, 0) });

        var progress = new ProgressBar { IsIndeterminate = true, Width = 160 };
        var busyText = new TextBlock { Text = "Checking what each instance already has...", HorizontalAlignment = HorizontalAlignment.Center };
        busyText.Classes.Add("caption");
        _busy.Children.Add(progress);
        _busy.Children.Add(busyText);
        var well = new Border
        {
            CornerRadius = new(4), BorderThickness = new(1), Padding = new(6), ClipToBounds = true,
            Child = new Grid { Children = { new ScrollViewer { Content = _list }, _busy } }
        };
        Res(well, Border.BackgroundProperty, "Surface1Brush");
        Res(well, Border.BorderBrushProperty, "BorderSubtleBrush");

        var layout = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        layout.Children.Add(head);
        layout.Children.Add(bar);
        layout.Children.Add(foot);
        layout.Children.Add(well);
        var dialog = new Border { Child = layout, Width = Width, Height = Height };
        dialog.Classes.Add("dialog");
        Content = dialog;

        AttachedToVisualTree += (_, _) => _ = LoadPreviewAsync();
    }

    /// <summary>Works out, per instance, how many of the files already exist and whether the destination's
    /// rules make these paths Shared. Disk work, so it runs off the UI thread behind a spinner.</summary>
    private async Task LoadPreviewAsync()
    {
        try
        {
            var paths = _paths;
            var targets = _allTargets;
            var folders = App.State.Packs;
            var rules = App.State.Rules;

            var preview = await Task.Run(() => ConfigHubService.PreviewCopy(paths, targets, folders, rules));
            Preview = preview;

            foreach (var pack in targets)
            {
                var items = preview.Items.Where(i => i.PackId == pack.Id).ToList();
                AddRow(pack, items.Count(i => i.Exists), items.Count, shared: items.Any(i => i.Shared));
            }
            _busy.IsVisible = false;

            var sharedCount = _targets.Count(t => t.Shared);
            if (sharedCount > 0)
                _footer.Text = $"Anything replaced is backed up first. {sharedCount} instance(s) treat " +
                               "these paths as Shared, so the change travels to everyone on those packs.";
        }
        catch (Exception ex)
        {
            AppLog.LogError("files", ex);
            _busy.IsVisible = false;
            _footer.Text = "Could not inspect the other instances: " + ex.Message;
            // Still offer the targets; the copy reports its own failures per file.
            foreach (var pack in _allTargets) AddRow(pack, 0, _paths.Count, false);
        }
    }

    private void AddRow(PackSummary pack, int existing, int total, bool shared)
    {
        var meta = existing == 0
            ? total == 1 ? "Does not have this file - it will be created" : $"None of the {total} files exist here yet"
            : existing == total
                ? total == 1 ? "Already has this file - it will be replaced" : $"All {total} files exist here and will be replaced"
                : $"{existing} of {total} files exist here and will be replaced";

        var name = new TextBlock { Text = pack.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var info = new TextBlock { Text = meta, TextWrapping = TextWrapping.Wrap };
        info.Classes.Add("caption");
        var box = new CheckBox
        {
            Content = new StackPanel { Children = { name, info } },
            VerticalContentAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(box, "Copy into this instance");
        box.IsCheckedChanged += (_, _) => UpdateCopyButton();

        var row = new DockPanel();
        if (shared)
        {
            var pill = new Border { Child = new TextBlock { Text = "SHARED" }, Margin = new(8, 0, 0, 0) };
            pill.Classes.Add("pill");
            pill.Classes.Add("warning");
            ToolTip.SetTip(pill,
                $"{pack.Name}'s sync rules mark this path as Shared, so the copied file will be uploaded and " +
                "will reach everyone else on that pack.");
            DockPanel.SetDock(pill, Dock.Right);
            row.Children.Add(pill);
        }
        row.Children.Add(box);
        var card = new Border { Padding = new(12, 9), CornerRadius = new(4), BorderThickness = new(1), Child = row };
        Res(card, Border.BackgroundProperty, "Surface2Brush");
        Res(card, Border.BorderBrushProperty, "BorderSubtleBrush");
        _list.Children.Add(card);
        _targets.Add((pack, box, shared));
    }

    private void UpdateCopyButton()
    {
        var chosen = _targets.Count(t => t.Box.IsChecked == true);
        _copy.IsEnabled = chosen > 0;
        _copy.Content = chosen switch
        {
            0 => "Copy",
            1 => "Copy into 1 instance",
            _ => $"Copy into {chosen} instances"
        };
        _count.Text = $"{chosen} of {_targets.Count} instance(s) selected";
    }

    private void SetAll(bool value)
    {
        foreach (var t in _targets) t.Box.IsChecked = value;
        UpdateCopyButton();
    }
}
