using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The "Update All" review card (the Windows launcher's ModUpdateReviewDialog): every mod with an
/// update, each with a checkbox, and the selected mod's changelog on the right. Returns the (mod,
/// target version) pairs to install, or null. Locked and update-incompatible mods start unticked and
/// show a badge, so a bulk update never overrides those flags unnoticed.
/// </summary>
public sealed class ModUpdateReviewCard : UserControl
{
    private sealed class Row
    {
        public required PackMod Mod { get; init; }
        public required ModVersion Target { get; init; }
        public bool Selected { get; set; }
        public CheckBox Box = null!;
        public Border Frame = null!;
        public bool IsLocked => Mod.Meta.UpdateLocked;
        public bool IsIncompatible => Mod.Meta.UpdateIncompatible;
    }

    /// <summary>How many releases to read per mod. Beyond twenty the notes stop being useful; it's just
    /// a big jump.</summary>
    private const int MaxChangelogVersions = 20;

    private readonly PackDetail _pack;
    private readonly List<Row> _rows;
    private readonly TaskCompletionSource<List<(PackMod Mod, ModVersion Target)>?> _tcs = new();
    private readonly TextBlock _count = new();
    private readonly TextBlock _footerNote = new();
    private readonly Button _update = new() { MinWidth = 120, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _changelogTitle = new() { Text = "Changelog", TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _changelogMeta = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _changelogStatus = new()
    {
        Text = "Select an update to read its changelog.",
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        MaxWidth = 360
    };
    private readonly StackPanel _changelogBody = new() { Spacing = 6, Margin = new Thickness(14), IsVisible = false };
    private readonly ScrollViewer _changelogScroll = new() { IsVisible = false };
    private Row? _current;
    private int _changelogGeneration;

    private ModUpdateReviewCard(PackDetail pack, IReadOnlyList<PackMod> updatable)
    {
        _pack = pack;
        _rows = updatable
            .Where(m => m.LatestVersion is not null)
            .OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(m => new Row { Mod = m, Target = m.LatestVersion!, Selected = !m.Meta.UpdateLocked && !m.Meta.UpdateIncompatible })
            .ToList();
        Width = 960;
        Height = 620;
        Focusable = true;
        Build();
        UpdateCounts();
        AttachedToVisualTree += (_, _) =>
        {
            Focus();
            if (_current is null && _rows.Count > 0) Select(_rows[0]);
        };
    }

    /// <summary>Shows the card over the page. Returns the ticked updates, or null if cancelled.</summary>
    public static async Task<List<(PackMod Mod, ModVersion Target)>?> ShowAsync(PackDetail pack, IReadOnlyList<PackMod> updatable)
    {
        var card = new ModUpdateReviewCard(pack, updatable);
        return await MainWindow.Current.ShowCardAsync(card, card._tcs.Task, () => card._tcs.TrySetResult(null));
    }

    // ── layout ───────────────────────────────────────────────────────────────

    private void Build()
    {
        var title = new TextBlock { Text = $"Update mods · {_pack.Name}", TextTrimming = TextTrimming.CharacterEllipsis };
        title.Classes.Add("h2");
        var sub = new TextBlock { Text = "Tick the mods to update. Select one to read what changed." };
        sub.Classes.Add("muted");

        _count.Classes.Add("caption");
        _count.VerticalAlignment = VerticalAlignment.Center;
        var all = new Button { Content = "Select all" };
        all.Classes.Add("link");
        all.Click += (_, _) => SetAll(true);
        var none = new Button { Content = "None" };
        none.Classes.Add("link");
        none.Click += (_, _) => SetAll(false);
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { all, none } };
        var leftHead = new Grid { Margin = new Thickness(2, 0, 2, 8) };
        leftHead.Children.Add(_count);
        leftHead.Children.Add(links);

        var list = new StackPanel { Spacing = 0 };
        foreach (var row in _rows) list.Children.Add(BuildRow(row));
        var listWell = new Border { Child = new ScrollViewer { Content = list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } };
        listWell.Classes.Add("well");

        var left = new DockPanel { Width = 400 };
        DockPanel.SetDock(leftHead, Dock.Top);
        left.Children.Add(leftHead);
        left.Children.Add(listWell);

        _changelogTitle.Classes.Add("h3");
        _changelogMeta.Classes.Add("caption");
        _changelogMeta.Margin = new Thickness(0, 2, 0, 0);
        var rightHead = new StackPanel { Margin = new Thickness(0, 0, 0, 8), Children = { _changelogTitle, _changelogMeta } };
        _changelogStatus.Classes.Add("muted");
        _changelogScroll.Content = _changelogBody;
        _changelogScroll.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        var pane = new Border { Child = new Grid { Children = { _changelogScroll, _changelogStatus } } };
        pane.Classes.Add("well");
        var right = new DockPanel();
        DockPanel.SetDock(rightHead, Dock.Top);
        right.Children.Add(rightHead);
        right.Children.Add(pane);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("400,16,*") };
        body.Children.Add(left);
        Grid.SetColumn(right, 2);
        body.Children.Add(right);

        _footerNote.Classes.Add("caption");
        _footerNote.VerticalAlignment = VerticalAlignment.Center;
        _footerNote.TextTrimming = TextTrimming.CharacterEllipsis;
        var cancel = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => _tcs.TrySetResult(null);
        _update.Classes.Add("primary");
        _update.Click += (_, _) => Accept();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, _update } };
        var footer = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        _footerNote.Margin = new Thickness(0, 0, 280, 0);
        footer.Children.Add(_footerNote);
        footer.Children.Add(buttons);

        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 12), Children = { title, sub } };
        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(head);
        root.Children.Add(footer);
        root.Children.Add(body);

        var frame = new Border { Child = root };
        frame.Classes.Add("dialog");
        Content = frame;
    }

    private Control BuildRow(Row row)
    {
        row.Box = new CheckBox { IsChecked = row.Selected, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) };
        row.Box.IsCheckedChanged += (_, _) =>
        {
            row.Selected = row.Box.IsChecked == true;
            UpdateCounts();
        };

        var initial = new TextBlock { Text = row.Mod.Initial, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
        initial.Classes.Add("muted");
        var image = new Image { Stretch = Stretch.UniformToFill };
        ModIconLoader.SetDecodeWidth(image, 36);
        ModIconLoader.SetUrl(image, row.Mod.IconUrl);
        var icon = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(6), ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
            Child = new Grid { Children = { initial, image } }
        };
        icon.Classes.Add("well");

        var name = new TextBlock { Text = row.Mod.DisplayName, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 190, VerticalAlignment = VerticalAlignment.Center };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { name } };
        line.Children.Add(ChannelPill(row.Target.ReleaseChannel));
        if (row.IsLocked) line.Children.Add(Pill("LOCKED", null, "Locked in Modpack Management - left unticked, tick it to update anyway"));
        if (row.IsIncompatible) line.Children.Add(Pill("RISKY", "DangerBrush", "Marked update-incompatible - updating it may break your setup"));
        var versions = new TextBlock { Text = $"{row.Mod.VersionLabel}  >  {row.Target.VersionNumber}", TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        versions.Classes.Add("caption");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { line, versions } };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), Margin = new Thickness(2, 4) };
        grid.Children.Add(row.Box);
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);

        row.Frame = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 2), Background = Brushes.Transparent, Child = grid };
        row.Frame.PointerPressed += (_, e) =>
        {
            if (e.Source is Visual v && v.FindAncestorOfType<CheckBox>() is not null) return;
            Select(row);
        };
        return row.Frame;
    }

    private static Border ChannelPill(string? channel)
    {
        var brush = ModUpdateChannel.Normalize(channel) switch
        {
            ModUpdateChannel.Release => "SuccessBrush",
            ModUpdateChannel.Beta => "WarningBrush",
            _ => "DangerBrush"
        };
        return Pill(ModUpdateChannel.Label(channel), brush, null);
    }

    private static Border Pill(string text, string? brushKey, string? tip)
    {
        var label = new TextBlock { Text = text, FontSize = 10, FontWeight = FontWeight.SemiBold };
        var pill = new Border { Child = label, VerticalAlignment = VerticalAlignment.Center };
        pill.Classes.Add("pill");
        if (brushKey is not null)
        {
            label.Foreground = Brushes.White;
            pill.Bind(Border.BackgroundProperty, pill.GetResourceObservable(brushKey));
        }
        if (tip is not null) ToolTip.SetTip(pill, tip);
        return pill;
    }

    // ── state ────────────────────────────────────────────────────────────────

    private void UpdateCounts()
    {
        var selected = _rows.Count(r => r.Selected);
        var held = _rows.Count(r => !r.Selected && (r.IsLocked || r.IsIncompatible));
        _count.Text = $"{_rows.Count} update(s) · {selected} selected";
        _update.Content = selected == 0 ? "Update Selected" : $"Update {selected} Selected";
        _update.IsEnabled = selected > 0;
        _footerNote.Text = held > 0
            ? $"{held} locked or risky update(s) are unticked - tick them to include them anyway."
            : "";
    }

    private void SetAll(bool value)
    {
        foreach (var r in _rows)
        {
            r.Selected = value;
            r.Box.IsChecked = value;
        }
        UpdateCounts();
    }

    private void Select(Row row)
    {
        if (_current is not null) _current.Frame.Background = Brushes.Transparent;
        _current = row;
        row.Frame.Bind(Border.BackgroundProperty, row.Frame.GetResourceObservable("SurfaceHoverBrush"));
        _ = ShowChangelogAsync(row);
    }

    private void Accept()
    {
        var chosen = _rows.Where(r => r.Selected).Select(r => (r.Mod, r.Target)).ToList();
        if (chosen.Count == 0) return;
        _tcs.TrySetResult(chosen);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is not CheckBox) { Accept(); e.Handled = true; }
        base.OnKeyDown(e);
    }

    // ── changelog ────────────────────────────────────────────────────────────

    /// <summary>Shows what changed between the installed version and the offered one: every release in
    /// between, newest first, each under its own heading. An update often skips several releases, so the
    /// target's notes alone aren't enough.</summary>
    private async Task ShowChangelogAsync(Row row)
    {
        var gen = ++_changelogGeneration;
        _changelogTitle.Text = $"{row.Mod.DisplayName} {row.Target.VersionNumber}";
        _changelogMeta.Text = $"{ModUpdateChannel.Label(row.Target.ReleaseChannel)} · published {TimeFormat.Date(row.Target.DatePublished)} · {row.Target.Source}";
        Say("Loading changelog...");

        var span = await VersionsInJumpAsync(row);
        if (gen != _changelogGeneration) return;
        if (span.Versions.Count > 1)
            _changelogMeta.Text += $" · {span.Versions.Count} version(s) in this jump" + (span.Truncated ? " (showing the most recent)" : "");

        List<(ModVersion Version, string? Text)> sections;
        try { sections = await ReadChangelogsAsync(row, span.Versions); }
        catch (Exception ex)
        {
            if (gen != _changelogGeneration) return;
            Say("Could not load the changelog: " + ex.Message);
            return;
        }
        if (gen != _changelogGeneration) return;

        if (sections.All(s => string.IsNullOrWhiteSpace(s.Text)))
        {
            Say(span.Versions.Count > 1
                ? "None of the versions in this jump published a changelog."
                : "No changelog was published for this version.");
            return;
        }

        _changelogBody.Children.Clear();
        for (var i = 0; i < sections.Count; i++)
        {
            var (version, text) = sections[i];
            if (i > 0)
            {
                var rule = new Rectangle { Height = 1, Margin = new Thickness(0, 8) };
                rule.Classes.Add("divider");
                _changelogBody.Children.Add(rule);
            }
            var heading = new TextBlock { Text = version.VersionNumber, TextWrapping = TextWrapping.Wrap };
            heading.Classes.Add("h3");
            var meta = new TextBlock
            {
                Text = $"{ModUpdateChannel.Label(version.ReleaseChannel)} · {TimeFormat.Date(version.DatePublished)}"
                       + (version.Id == row.Target.Id ? " · the version you would install" : "")
            };
            meta.Classes.Add("caption");
            _changelogBody.Children.Add(heading);
            _changelogBody.Children.Add(meta);
            var body = new TextBlock { Text = string.IsNullOrWhiteSpace(text) ? "No changelog published for this version." : text, TextWrapping = TextWrapping.Wrap };
            if (string.IsNullOrWhiteSpace(text)) body.Classes.Add("muted");
            _changelogBody.Children.Add(body);
        }
        _changelogStatus.IsVisible = false;
        _changelogBody.IsVisible = true;
        _changelogScroll.IsVisible = true;
        _changelogScroll.Offset = default;
    }

    private void Say(string text)
    {
        _changelogStatus.Text = text;
        _changelogStatus.IsVisible = true;
        _changelogBody.IsVisible = false;
        _changelogScroll.IsVisible = false;
    }

    /// <summary>The releases this update spans: newer than what is installed, no newer than the target,
    /// and on a channel this mod follows. Newest first, target always included.</summary>
    private async Task<(List<ModVersion> Versions, bool Truncated)> VersionsInJumpAsync(Row row)
    {
        var target = new List<ModVersion> { row.Target };
        try
        {
            if (row.Mod.PrimaryMod is null || row.Mod.PrimaryVersion is null) return (target, false);

            var loader = ModUpdater.LoaderTag(_pack);
            var all = await App.State.ModVersions.GetLatestVersionsAsync(row.Mod.PrimaryMod, _pack.MinecraftVersion, loader);

            var installedAt = row.Mod.PrimaryVersion.DatePublished;
            var between = all
                .Where(v => v.DatePublished > installedAt && v.DatePublished <= row.Target.DatePublished)
                .Where(v => ModUpdater.IsCompatible(v, _pack.MinecraftVersion, loader))
                .Where(v => ModUpdateChannel.Admits(row.Mod.EffectiveUpdateChannel, v.ReleaseChannel))
                .GroupBy(v => v.Id)
                .Select(g => g.First())
                .OrderByDescending(v => v.DatePublished)
                .ToList();

            if (between.Count == 0) return (target, false);
            if (!between.Any(v => v.Id == row.Target.Id)) between.Insert(0, row.Target);

            var truncated = between.Count > MaxChangelogVersions;
            return (between.Take(MaxChangelogVersions).ToList(), truncated);
        }
        catch { return (target, false); }
    }

    /// <summary>Each version's notes as plain text, a few requests at a time. Modrinth publishes
    /// markdown and CurseForge HTML, and a jump can span both.</summary>
    private static async Task<List<(ModVersion Version, string? Text)>> ReadChangelogsAsync(Row row, IReadOnlyList<ModVersion> versions)
    {
        if (row.Mod.PrimaryMod is null) return versions.Select(v => (v, (string?)null)).ToList();
        var gate = new SemaphoreSlim(3, 3);
        var texts = new string?[versions.Count];
        await Task.WhenAll(versions.Select(async (version, index) =>
        {
            await gate.WaitAsync();
            try
            {
                var (text, isMarkdown) = await App.State.ModVersions.GetChangelogAsync(row.Mod.PrimaryMod!, version);
                var plain = ModText.Plain(text, isMarkdown);
                texts[index] = string.IsNullOrWhiteSpace(plain) ? null : plain;
            }
            catch { texts[index] = null; }
            finally { gate.Release(); }
        }));
        return versions.Select((v, i) => (v, texts[i])).ToList();
    }
}
