using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using CloudLauncher.Services;
using static CloudLauncher.Views.ContentLibraryUi;
using Entry = CloudLauncher.Services.ConfigHubService.Entry;

namespace CloudLauncher.Views;

/// <summary>
/// A card that compares one config file between two instances, line by line, and can copy either side over
/// the other (the Windows launcher's ConfigCompareCard). When the files match, the diff is replaced by a
/// sentence saying so. Both sides are re-read from disk on every selection change, so edits made elsewhere
/// show up.
/// </summary>
internal sealed class ConfigCompareCard : UserControl
{
    private readonly TaskCompletionSource<bool> _tcs = new();
    private readonly List<Entry> _copies;
    private readonly ComboBox _leftBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _rightBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ListBox _diffList = new();
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _copyLeft = new() { IsEnabled = false };
    private readonly Button _copyRight = new() { IsEnabled = false };
    private readonly StackPanel _same = new() { IsVisible = false, MaxWidth = 440, Spacing = 10,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sameGlyph = new() { FontSize = 30, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _sameTitle = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _sameBody = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly List<DiffRow> _rows = new();

    /// <summary>Guards against a slow diff landing after the user has switched sides again.</summary>
    private int _diffToken;
    private bool _ready;

    /// <summary>True when this card wrote a file, so the page knows to re-scan on close.</summary>
    public bool CopiedSomething { get; private set; }

    public Task<bool> Completion => _tcs.Task;

    public void Close() => _tcs.TrySetResult(true);

    /// <param name="copies">Every instance that has a file at this relative path.</param>
    /// <param name="left">The copy the page was showing (the left side by default).</param>
    /// <param name="right">The copy to compare against, or null to pick the first other instance.</param>
    public ConfigCompareCard(IReadOnlyList<Entry> copies, Entry left, Entry? right)
    {
        _copies = copies.OrderBy(c => c.PackName, StringComparer.OrdinalIgnoreCase).ToList();
        var (width, height) = ConfigCardSize.For(1040, 680);
        Width = width;
        Height = height;

        var title = new TextBlock { Text = left.FileName, TextTrimming = TextTrimming.CharacterEllipsis };
        title.Classes.Add("h2");
        var path = new TextBlock { Text = left.RelativePath, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 0) };
        path.Classes.Add("caption");
        Res(path, TextBlock.ForegroundProperty, "TextTertiaryBrush");
        var closeIcon = new Button { Content = "", VerticalAlignment = VerticalAlignment.Top };
        closeIcon.Classes.Add("icon");
        closeIcon.Classes.Add("ghost");
        ToolTip.SetTip(closeIcon, "Close (Esc)");
        closeIcon.Click += (_, _) => Close();
        var head = new DockPanel();
        DockPanel.SetDock(closeIcon, Dock.Right);
        head.Children.Add(closeIcon);
        head.Children.Add(new StackPanel { Children = { title, path } });

        // Which two instances.
        var items = _copies.Select(c => new SideItem(c, $"{c.PackName}  ·  {ConfigHubService.FormatSize(c.Size)}")).ToList();
        _leftBox.ItemsSource = items;
        _rightBox.ItemsSource = items;
        _leftBox.SelectedItem = items.FirstOrDefault(i => i.Entry.FullPath == left.FullPath) ?? items[0];
        _rightBox.SelectedItem =
            (right is not null ? items.FirstOrDefault(i => i.Entry.FullPath == right.FullPath) : null)
            ?? items.FirstOrDefault(i => i.Entry.FullPath != left.FullPath)
            ?? items[0];
        ToolTip.SetTip(_leftBox, "Removed lines come from this instance");
        ToolTip.SetTip(_rightBox, "Added lines come from this instance");
        _leftBox.SelectionChanged += (_, _) => { if (_ready) _ = RunDiffAsync(); };
        _rightBox.SelectionChanged += (_, _) => { if (_ready) _ = RunDiffAsync(); };

        var leftLabel = new TextBlock { Text = "LEFT - the file as it is here", FontWeight = FontWeight.SemiBold };
        leftLabel.Classes.Add("caption");
        Res(leftLabel, TextBlock.ForegroundProperty, "DangerBrush");
        var rightLabel = new TextBlock { Text = "RIGHT - compared against this", FontWeight = FontWeight.SemiBold };
        rightLabel.Classes.Add("caption");
        Res(rightLabel, TextBlock.ForegroundProperty, "SuccessBrush");
        var swap = new Button { Content = "", VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, 0, 2) };
        swap.Classes.Add("icon");
        swap.Classes.Add("ghost");
        ToolTip.SetTip(swap, "Swap the two sides");
        swap.Click += (_, _) =>
        {
            var a = _leftBox.SelectedItem;
            _ready = false;
            _leftBox.SelectedItem = _rightBox.SelectedItem;
            _rightBox.SelectedItem = a;
            _ready = true;
            _ = RunDiffAsync();
        };
        var sides = new Grid { ColumnDefinitions = new("*,44,*"), Margin = new(0, 16, 0, 0) };
        var leftStack = new StackPanel { Spacing = 4, Children = { leftLabel, _leftBox } };
        var rightStack = new StackPanel { Spacing = 4, Children = { rightLabel, _rightBox } };
        Grid.SetColumn(swap, 1);
        Grid.SetColumn(rightStack, 2);
        sides.Children.Add(leftStack);
        sides.Children.Add(swap);
        sides.Children.Add(rightStack);

        // Footer.
        _summary.Classes.Add("caption");
        ToolTip.SetTip(_copyLeft, "Replace the right instance's file with the left one. The replaced file is backed up first.");
        ToolTip.SetTip(_copyRight, "Replace the left instance's file with the right one. The replaced file is backed up first.");
        _copyLeft.Content = "Copy left over right";
        _copyRight.Content = "Copy right over left";
        _copyLeft.Click += async (_, _) => await GuardedCopyAsync(LeftEntry, RightEntry);
        _copyRight.Click += async (_, _) => await GuardedCopyAsync(RightEntry, LeftEntry);
        var closeButton = new Button { Content = "Close", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        closeButton.Classes.Add("primary");
        closeButton.Click += (_, _) => Close();
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Children = { _copyLeft, _copyRight, closeButton }
        };
        var foot = new DockPanel { Margin = new(0, 14, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Right);
        foot.Children.Add(buttons);
        foot.Children.Add(new Border { Child = _summary, Margin = new(0, 0, 12, 0) });

        // The diff.
        _diffList.ItemsSource = _rows;
        _diffList.SelectionMode = SelectionMode.Multiple;
        _diffList.Background = Brushes.Transparent;
        _diffList.BorderThickness = new(0);
        _diffList.Padding = new(4, 6);
        ScrollViewer.SetHorizontalScrollBarVisibility(_diffList, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        _diffList.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty, new Thickness(0)),
                new Setter(Layoutable.MinHeightProperty, 0.0)
            }
        });
        _diffList.ItemTemplate = new FuncDataTemplate<DiffRow>((row, _) => BuildRow(row));

        _sameGlyph.Classes.Add("icon");
        _sameTitle.Classes.Add("h3");
        _sameBody.Classes.Add("muted");
        _same.Children.Add(_sameGlyph);
        _same.Children.Add(_sameTitle);
        _same.Children.Add(_sameBody);
        var diffWell = new Border
        {
            Margin = new(0, 14, 0, 0), CornerRadius = new(4), BorderThickness = new(1), ClipToBounds = true,
            Child = new Grid { Children = { _diffList, _same } }
        };
        Res(diffWell, Border.BackgroundProperty, "Surface1Brush");
        Res(diffWell, Border.BorderBrushProperty, "BorderSubtleBrush");

        var layout = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(sides, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        layout.Children.Add(head);
        layout.Children.Add(sides);
        layout.Children.Add(foot);
        layout.Children.Add(diffWell);
        var dialog = new Border { Child = layout, Width = Width, Height = Height };
        dialog.Classes.Add("dialog");
        Content = dialog;

        AttachedToVisualTree += (_, _) =>
        {
            _ready = true;
            _ = RunDiffAsync();
        };
    }

    private Entry? LeftEntry => (_leftBox.SelectedItem as SideItem)?.Entry;
    private Entry? RightEntry => (_rightBox.SelectedItem as SideItem)?.Entry;

    private static Control BuildRow(DiffRow? row)
    {
        if (row is null) return new Control();
        var tint = new Avalonia.Controls.Shapes.Rectangle { Opacity = 0.18, IsHitTestVisible = false };
        if (row.Kind == ConfigHubService.DiffKind.Added) Res(tint, Avalonia.Controls.Shapes.Shape.FillProperty, "SuccessBrush");
        else if (row.Kind == ConfigHubService.DiffKind.Removed) Res(tint, Avalonia.Controls.Shapes.Shape.FillProperty, "DangerBrush");

        TextBlock Number(string text)
        {
            var t = new TextBlock { Text = text, FontFamily = InstancePage.MonoFont, FontSize = 11, Width = 42,
                TextAlignment = TextAlignment.Right, Margin = new(0, 0, 8, 0) };
            Res(t, TextBlock.ForegroundProperty, "TextTertiaryBrush");
            return t;
        }

        var sign = new TextBlock { Text = row.Sign, FontFamily = InstancePage.MonoFont, FontSize = 12, Width = 16 };
        if (row.Kind == ConfigHubService.DiffKind.Added) { sign.FontWeight = FontWeight.Bold; Res(sign, TextBlock.ForegroundProperty, "SuccessBrush"); }
        else if (row.Kind == ConfigHubService.DiffKind.Removed) { sign.FontWeight = FontWeight.Bold; Res(sign, TextBlock.ForegroundProperty, "DangerBrush"); }
        else Res(sign, TextBlock.ForegroundProperty, "TextTertiaryBrush");

        var text = new TextBlock { Text = row.Text, FontFamily = InstancePage.MonoFont, FontSize = 12 };
        Res(text, TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var line = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new(6, 0),
            Children = { Number(row.LeftNumber), Number(row.RightNumber), sign, text }
        };
        return new Grid { Children = { tint, line } };
    }

    // ── the diff ─────────────────────────────────────────────────────────────

    private async Task RunDiffAsync()
    {
        if (LeftEntry is not { } left || RightEntry is not { } right) return;

        var token = ++_diffToken;
        _rows.Clear();
        _diffList.ItemsSource = null;
        _diffList.ItemsSource = _rows;
        _same.IsVisible = false;
        _summary.Text = "Reading both files...";
        _copyLeft.IsEnabled = false;
        _copyRight.IsEnabled = false;

        try
        {
            // Reading and diffing two large configs would freeze the window, so do it off-thread.
            var result = await Task.Run(() =>
            {
                if (left.FullPath == right.FullPath) return (Diff: (ConfigHubService.DiffResult?)null, Error: (string?)null);
                try
                {
                    var leftText = File.ReadAllText(left.FullPath);
                    var rightText = File.ReadAllText(right.FullPath);
                    return (ConfigHubService.Diff(leftText, rightText), null);
                }
                catch (Exception ex) { return (null, ex.Message); }
            });

            if (token != _diffToken) return;

            if (left.FullPath == right.FullPath)
            {
                ShowSame("Same file on both sides",
                    "Pick a different instance on one side to compare two copies.", success: false);
                return;
            }
            if (result.Error is { } error)
            {
                ShowSame("Could not read one of the files", error, success: false);
                return;
            }

            var diff = result.Diff!;
            _copyLeft.IsEnabled = true;
            _copyRight.IsEnabled = true;
            _copyLeft.Content = $"Copy {left.PackName} over {right.PackName}";
            _copyRight.Content = $"Copy {right.PackName} over {left.PackName}";

            if (diff.Added == 0 && diff.Removed == 0)
            {
                if (diff.OnlyLineEndings)
                    ShowSame("Same text, different file",
                        "Every line matches. The files differ only in their line endings or a byte-order " +
                        "mark - harmless for the game, but enough to make a sync see a change.", success: true);
                else
                    ShowSame("These files are identical",
                        $"{left.PackName} and {right.PackName} have exactly the same {left.FileName}.",
                        success: true);
                _summary.Text = diff.OnlyLineEndings
                    ? "No line differs."
                    : $"No differences · {diff.Lines.Count:N0} lines.";
                return;
            }

            _rows.AddRange(diff.Lines.Select(l => new DiffRow(l)));
            _diffList.ItemsSource = null;
            _diffList.ItemsSource = _rows;
            _summary.Text =
                $"{diff.Added:N0} line(s) only in {right.PackName}, {diff.Removed:N0} only in {left.PackName}" +
                (diff.Truncated
                    ? " · the file is too large for a full comparison, so lines are matched by position " +
                      "and an inserted line makes everything below it look changed."
                    : "");
        }
        catch (Exception ex)
        {
            if (token != _diffToken) return;
            _summary.Text = "Compare failed: " + ex.Message;
        }
    }

    private void ShowSame(string title, string body, bool success)
    {
        _same.IsVisible = true;
        _sameTitle.Text = title;
        _sameBody.Text = body;
        _sameGlyph.Text = success ? "" : "";
        Res(_sameGlyph, TextBlock.ForegroundProperty, success ? "SuccessBrush" : "TextTertiaryBrush");
    }

    // ── copying one side over the other ──────────────────────────────────────

    private async Task GuardedCopyAsync(Entry? from, Entry? to)
    {
        try { await CopyAsync(from, to); }
        catch (Exception ex)
        {
            AppLog.LogError("files", ex);
            _summary.Text = "Copy failed: " + ex.Message;
        }
    }

    private async Task CopyAsync(Entry? from, Entry? to)
    {
        if (from is null || to is null || from.FullPath == to.FullPath) return;

        if (!await MainWindow.Current.ConfirmAsync("Replace this file",
                $"Replace {to.RelativePath} in {to.PackName} with the copy from {from.PackName}?\n\n" +
                $"{to.PackName}'s current file is backed up next to itself as " +
                $"{to.FileName}.bak-<timestamp> first, so this is reversible.",
                "Replace", "Cancel", danger: true))
            return;

        var source = from.FullPath;
        var dest = to.FullPath;
        await Task.Run(() =>
        {
            // Invariant: ConfigHubService.BackupTakenUtc parses this suffix back, and the Cleanup page
            // orders and dates the backups from it.
            File.Copy(dest, $"{dest}.bak-{TimeFormat.StampNow()}", overwrite: true);
            File.Copy(source, dest, overwrite: true);
        });

        ConfigHubService.Invalidate(to.PackId);
        CopiedSomething = true;
        AppLog.Log("files", $"Copied {from.PackName}/{from.RelativePath} over {to.PackName}'s copy.");
        await RunDiffAsync();
        _summary.Text = $"Replaced {to.FileName} in {to.PackName} with {from.PackName}'s copy " +
                        "(the old one was backed up).";
    }

    // ── rows ─────────────────────────────────────────────────────────────────

    private sealed record SideItem(Entry Entry, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class DiffRow(ConfigHubService.DiffLine line)
    {
        public ConfigHubService.DiffKind Kind { get; } = line.Kind;

        public string Sign { get; } = line.Kind switch
        {
            ConfigHubService.DiffKind.Added => "+",
            ConfigHubService.DiffKind.Removed => "-",
            _ => " "
        };

        public string LeftNumber { get; } = line.LeftNumber?.ToString() ?? "";
        public string RightNumber { get; } = line.RightNumber?.ToString() ?? "";

        /// <summary>Tabs expanded to spaces, so the indentation of a JSON or TOML diff stays readable.</summary>
        public string Text { get; } = line.Text.Replace("\t", "    ");
    }
}
