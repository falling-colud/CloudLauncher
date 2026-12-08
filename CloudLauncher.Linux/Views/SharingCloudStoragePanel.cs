using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>
/// The sharing page's Cloud storage tab: what your content costs on the server (the server's own
/// count), by kind and by thing, with the bytes only that thing holds, which is what deleting it
/// would give back. The Windows launcher's SharingCloudStoragePanel.
/// </summary>
public sealed class SharingCloudStoragePanel : UserControl, ISharingHubTab
{
    private const int ItemDisplayCap = 25;
    private const string OtherKind = "other";

    private static readonly Dictionary<string, IBrush> Swatches = new()
    {
        [CloudStorageKinds.Pack] = Swatch("#F2A03D"),
        [CloudStorageKinds.World] = Swatch("#3FB27F"),
        [CloudStorageKinds.ResourcePack] = Swatch("#B57BEE"),
        [CloudStorageKinds.Mod] = Swatch("#5B8DEF"),
        [OtherKind] = Swatch("#5A6274")
    };

    private readonly PanelFrame _frame;
    private readonly TextBlock _total = Text("", "h1");
    private readonly TextBlock _totalNote = Text("", "muted", wrap: true);
    private readonly TextBlock _sharedLabel = Text("", "h3");
    private readonly TextBlock _sharedNote = Text("", "caption", wrap: true);
    private readonly TextBlock _quotaLabel = Text("", "h3");
    private readonly TextBlock _quotaNote = Text("", "caption", wrap: true);
    private readonly ContentControl _usage = new();
    private readonly TextBlock _usageNote = Text("", "caption", wrap: true);
    private readonly StackPanel _kindList = new();
    private readonly TextBlock _kindCount;
    private readonly StackPanel _itemList = new();
    private readonly TextBlock _itemCount;
    private readonly TextBlock _itemsSum = Text("", "caption", wrap: true);
    private readonly TextBlock _itemNote = Text("", "muted", wrap: true);
    private readonly Button _showAll = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly ComboBox _kindBox = new() { Width = 200 };
    private readonly TextBlock _method = Text("", "caption", wrap: true);
    private readonly TextBlock _sub = Text("", "caption");

    private CancellationTokenSource? _work;
    private CloudStorageBreakdown? _breakdown;
    private string? _kindFilter;
    private bool _showEverything;
    private bool _filling;
    private bool _started;

    public SharingCloudStoragePanel()
    {
        var head = new Grid { Margin = new Thickness(0, 12, 0, 8), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(new StackPanel { Children = { Text("What your content costs on the server", "h3"), _sub } });
        var refresh = IconBtn("", "Ask the server again (F5). It counts this fresh every time, so an upload or a delete shows up on the next press.", () => _ = LoadAsync());
        Grid.SetColumn(refresh, 1);
        head.Children.Add(refresh);

        _totalNote.Margin = new Thickness(0, 2, 0, 0);
        var totals = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        var left = new StackPanel { Children = { _total, _totalNote }, Margin = new Thickness(0, 0, 16, 0) };
        var mid = new StackPanel { Children = { _sharedLabel, _sharedNote }, Margin = new Thickness(0, 0, 16, 0) };
        var right = new StackPanel { Children = { _quotaLabel, _quotaNote } };
        Grid.SetColumn(mid, 1);
        Grid.SetColumn(right, 2);
        totals.Children.Add(left);
        totals.Children.Add(mid);
        totals.Children.Add(right);
        _usage.Margin = new Thickness(0, 18, 0, 0);
        _usageNote.Margin = new Thickness(0, 6, 0, 0);
        var headline = Card(new StackPanel { Children = { totals, _usage, _usageNote } });
        headline.Margin = new Thickness(0, 0, 0, 14);

        var kindsHead = SectionTitle("What the space is", out _kindCount);
        var kindsHelp = Text("'Unique' is what deleting everything of that kind would give back. The paler band beside it is content that kind shares with another kind.", "caption", wrap: true);
        kindsHelp.Margin = new Thickness(0, 0, 0, 8);
        var kindsCard = Card(new StackPanel { Children = { kindsHead, kindsHelp, _kindList } });
        kindsCard.Margin = new Thickness(0, 0, 0, 14);

        var itemsHead = SectionTitle("What deleting would give back", out _itemCount);
        var itemsHelp = Text("One row per instance, world, resource pack and mod you own, ranked by the bytes only it references. Open goes to that thing's page.", "caption", wrap: true);
        itemsHelp.Margin = new Thickness(0, 0, 0, 8);
        _itemsSum.Margin = new Thickness(0, 0, 0, 8);
        var filter = new Grid { Margin = new Thickness(0, 0, 0, 8), ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        filter.Children.Add(_kindBox);
        Grid.SetColumn(_showAll, 2);
        filter.Children.Add(_showAll);
        _itemNote.Margin = new Thickness(0, 8, 0, 0);
        _itemNote.IsVisible = false;
        var itemsCard = Card(new StackPanel { Children = { itemsHead, itemsHelp, _itemsSum, filter, _itemList, _itemNote } });
        itemsCard.Margin = new Thickness(0, 0, 0, 14);

        var methodTitle = Text("How this was counted", "h3");
        methodTitle.Margin = new Thickness(0, 0, 0, 6);
        var methodCard = Card(new StackPanel { Children = { methodTitle, _method } });

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = new StackPanel { Margin = new Thickness(0, 0, 10, 0), Children = { headline, kindsCard, itemsCard, methodCard } }
        };
        _frame = new PanelFrame(scroll);
        _frame.RetryRequested += () => _ = LoadAsync();

        _kindBox.SelectionChanged += (_, _) =>
        {
            if (_filling) return;
            _kindFilter = (_kindBox.SelectedItem as ComboBoxItem)?.Tag as string;
            _showEverything = false;
            RenderItems();
        };
        _showAll.Click += (_, _) =>
        {
            _showEverything = !_showEverything;
            RenderItems();
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(_frame, 1);
        root.Children.Add(head);
        root.Children.Add(_frame);
        Content = root;

        AttachedToVisualTree += (_, _) => { if (!_started) _ = LoadAsync(); };
        DetachedFromVisualTree += (_, _) => _work?.Cancel();
    }

    public Task RefreshAsync() => LoadAsync();

    public async Task LoadAsync()
    {
        _work?.Cancel();
        _work = new CancellationTokenSource();
        var ct = _work.Token;
        _started = true;

        // Signed out: say so, rather than drawing zeroes that would read as "you own nothing".
        if (!App.State.Settings.IsLoggedIn)
        {
            _frame.Empty("Sign in to see this",
                "Every figure on this tab is the server's own count of what you have put there, so it has nothing to answer with until this launcher is signed in. The Storage page measures this PC and needs no account.",
                "");
            return;
        }

        _frame.Loading("Asking the server what your instances, worlds, resource packs and mods are costing it.");
        try
        {
            var breakdown = await App.State.Api.GetMyStorageBreakdownAsync(ct);
            if (ct.IsCancellationRequested) return;
            Render(breakdown);
            if (breakdown.Items.Count == 0)
            {
                _frame.Empty("Nothing of yours is on the server",
                    "You own no instances, worlds, resource packs or mods here yet, so nothing is using your quota. Sharing an instance is what puts the first one up.", "");
                return;
            }
            _sub.Text = $"{StorageUsageService.Size(breakdown.UsedBytes)} on the server · {breakdown.Items.Count:N0} things";
            _frame.Ready("Counted by the server just now. Nothing here is read from this PC.");
        }
        catch (OperationCanceledException) { }
        catch (OfflineException ex)
        {
            _frame.Offline("This one needs the server",
                $"The server is not answering ({ex.Reason ?? "the server is unreachable"}), and none of this is kept on your PC, so there is nothing to show you until it does. The Storage page in the sidebar measures this PC and does not need it.");
        }
        catch (Exception ex)
        {
            if (_work?.Token != ct) return;
            AppLog.LogError("sharing.cloudstorage", ex);
            _frame.Error("Could not read your server storage", SharingHubService.Explain(ex));
        }
    }

    // ── painting ──

    private void Render(CloudStorageBreakdown breakdown)
    {
        _breakdown = breakdown;
        _showEverything = false;
        RenderHeadline(breakdown);
        RenderKinds(breakdown);
        RebuildKindFilter(breakdown);
        RenderItems();
        RenderMethod(breakdown);
    }

    private void RenderHeadline(CloudStorageBreakdown b)
    {
        _total.Text = StorageUsageService.Size(b.UsedBytes);
        _totalNote.Text = "on the server, counting every file once · " + Plural(b.Items.Count, "thing")
                          + " across your instances, worlds, resource packs and mods.";
        if (b.SharedOnceBytes > 0)
        {
            _sharedLabel.Text = StorageUsageService.Size(b.SharedOnceBytes);
            _sharedNote.Text = "is shared between two or more of your things. No single delete frees any of it.";
        }
        else
        {
            _sharedLabel.Text = "Nothing shared";
            _sharedNote.Text = "No file up there is held by two of your things, so every row below frees all of itself.";
        }

        if (b.QuotaBytes <= 0)
        {
            _quotaLabel.Text = "No limit";
            _quotaNote.Text = "This account has no storage quota, so nothing here is a fraction of anything.";
            _quotaNote.Bind(TextBlock.ForegroundProperty, _quotaNote.GetResourceObservable("TextTertiaryBrush"));
        }
        else
        {
            var fraction = Math.Clamp((double)b.UsedBytes / b.QuotaBytes, 0, 1);
            var left = Math.Max(0, b.QuotaBytes - b.UsedBytes);
            _quotaLabel.Text = $"{fraction * 100:0.#}% used";
            _quotaNote.Text = left == 0
                ? $"of your {StorageUsageService.Size(b.QuotaBytes)} quota. It is full - uploads are refused until you delete something."
                : $"of your {StorageUsageService.Size(b.QuotaBytes)} quota · {StorageUsageService.Size(left)} left.";
            _quotaNote.Bind(TextBlock.ForegroundProperty,
                _quotaNote.GetResourceObservable(fraction >= 0.9 ? "DangerBrush" : "TextTertiaryBrush"));
        }

        var unique = b.Items.Sum(i => i.UniqueBytes);
        var shared = b.SharedOnceBytes;
        var free = b.QuotaBytes > 0 ? Math.Max(0, b.QuotaBytes - b.UsedBytes) : 0;
        var bits = new List<string>();
        if (unique > 0) bits.Add($"{StorageUsageService.Size(unique)} that only one of your things uses");
        if (shared > 0) bits.Add($"{StorageUsageService.Size(shared)} that more than one of them shares");
        if (free > 0) bits.Add($"{StorageUsageService.Size(free)} of your quota still free");
        _usageNote.Text = bits.Count == 0
            ? "Nothing of yours is taking any space on the server."
            : "Left to right: " + string.Join(" · ", bits) + ".";
        try
        {
            _usage.Content = Bands(10,
                (unique, Brush("AccentBrush"), "Bytes only one of your things references. This is what deleting things can free.", 1.0),
                (shared, Brush("AccentBrush"), "Bytes more than one of your things references. Stored once, and no single delete frees any of them.", 0.45),
                (free, Brush("Surface4Brush"), "What your quota still allows.", 1.0));
        }
        catch (Exception ex)
        {
            AppLog.LogError("sharing.cloudstorage.bar", ex);
            _usage.Content = null;
        }
    }

    private IBrush Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;

    private void RenderKinds(CloudStorageBreakdown b)
    {
        _kindList.Children.Clear();
        var groups = Group(b);
        var widest = groups.Count == 0 ? 0 : groups.Max(g => g.Unique + g.Shared);
        var totalUnique = groups.Sum(g => g.Unique);
        foreach (var group in groups)
        {
            var bits = new List<string> { Plural(group.Count, KindNoun(group.Kind)) };
            if (group.Versions > 0) bits.Add(Plural((int)group.Versions, RowNoun(group.Kind)));
            bits.Add(group.Shared > 0
                ? $"{StorageUsageService.Size(group.Shared)} shared with something else"
                : "nothing shared");
            var swatch = SwatchFor(group.Kind);

            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = swatch, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var name = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { dot, Text(KindTitle(group.Kind), "h3") }
            };
            var sub = Text(string.Join(" · ", bits), "caption", trim: true);
            var bar = OwnerBar(group.Unique, group.Shared, Math.Max(0, widest - group.Unique - group.Shared), swatch);
            var left = new StackPanel { Children = { name, sub, bar } };
            var size = new StackPanel
            {
                Margin = new Thickness(16, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = StorageUsageService.Size(group.Unique), HorizontalAlignment = HorizontalAlignment.Right },
                    Text("unique", "caption")
                }
            };
            var pct = Text(totalUnique <= 0 ? "" : $"{group.Unique * 100.0 / totalUnique:0.#}%", "caption");
            pct.Margin = new Thickness(12, 0, 0, 0);
            pct.Width = 48;
            pct.TextAlignment = TextAlignment.Right;
            var grid = new Grid { Margin = new Thickness(0, 7), ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            Grid.SetColumn(size, 1);
            Grid.SetColumn(pct, 2);
            grid.Children.Add(left);
            grid.Children.Add(size);
            grid.Children.Add(pct);
            _kindList.Children.Add(Row(grid));
        }
        _kindCount.Text = $"{groups.Count:N0} kinds";
    }

    private static Border Row(Control child)
    {
        var border = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = child };
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("BorderSubtleBrush"));
        return border;
    }

    private void RebuildKindFilter(CloudStorageBreakdown b)
    {
        var groups = Group(b);
        _filling = true;
        try
        {
            _kindBox.Items.Clear();
            _kindBox.Items.Add(new ComboBoxItem { Content = $"All kinds ({b.Items.Count:N0})", Tag = null });
            foreach (var group in groups)
                _kindBox.Items.Add(new ComboBoxItem { Content = $"{KindTitle(group.Kind)} ({group.Count:N0})", Tag = group.Kind });
            var keep = _kindBox.Items.Cast<ComboBoxItem>().ToList().FindIndex(c => (c.Tag as string) == _kindFilter);
            if (keep < 0) { keep = 0; _kindFilter = null; }
            _kindBox.SelectedIndex = keep;
        }
        finally { _filling = false; }
    }

    private void RenderItems()
    {
        _itemList.Children.Clear();
        if (_breakdown is not { } b) return;
        var ranked = b.Items
            .Where(i => _kindFilter is null || Normalise(i.Kind) == _kindFilter)
            .OrderByDescending(i => i.UniqueBytes)
            .ThenByDescending(i => i.SharedBytes)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var shown = _showEverything ? ranked.Count : Math.Min(ItemDisplayCap, ranked.Count);
        for (var rank = 0; rank < shown; rank++)
        {
            var item = ranked[rank];
            var kind = Normalise(item.Kind);
            var bits = new List<string>
            {
                kind == OtherKind && item.Kind.Length > 0 ? item.Kind : KindNoun(kind),
                item.Versions > 0 ? Plural(item.Versions, RowNoun(kind)) : "nothing uploaded yet"
            };
            if (item.SharedBytes > 0) bits.Add($"{StorageUsageService.Size(item.SharedBytes)} shared");

            var grid = new Grid { Margin = new Thickness(0, 6), ColumnDefinitions = new ColumnDefinitions("34,Auto,*,Auto,Auto,Auto") };
            var rankText = Text($"{rank + 1}.", "caption");
            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = SwatchFor(kind), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(item.Name, null, trim: true), Text(string.Join(" · ", bits), "caption", trim: true) } };
            var shared = Pill("shared", null, $"{StorageUsageService.Size(item.SharedBytes)} of what this references is referenced by something else of yours too. Deleting this frees none of that.");
            shared.IsVisible = item.SharedBytes > 0;
            shared.Margin = new Thickness(10, 0, 0, 0);
            var size = Text(StorageUsageService.Size(item.UniqueBytes));
            size.Margin = new Thickness(14, 0, 0, 0);
            var open = Btn("Open", null, () => OpenItem(item), OpenHint(kind));
            open.IsEnabled = HasPage(kind);
            open.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(dot, 1);
            Grid.SetColumn(texts, 2);
            Grid.SetColumn(shared, 3);
            Grid.SetColumn(size, 4);
            Grid.SetColumn(open, 5);
            foreach (var c in new Control[] { rankText, dot, texts, shared, size, open }) grid.Children.Add(c);
            _itemList.Children.Add(Row(grid));
        }

        var noun = _kindFilter is null ? "thing" : KindNoun(_kindFilter);
        _itemCount.Text = ranked.Count == 0 ? ""
            : shown >= ranked.Count ? Plural(ranked.Count, noun)
            : $"top {shown:N0} of {ranked.Count:N0}";
        var over = ranked.Count > ItemDisplayCap;
        _showAll.IsVisible = over;
        _showAll.Content = _showEverything ? $"Show the Top {ItemDisplayCap}" : $"Show All {ranked.Count:N0}";

        var hidden = ranked.Skip(shown).ToList();
        var hiddenBytes = hidden.Sum(i => i.UniqueBytes);
        var note = hidden.Count == 0 ? null
            : hiddenBytes > 0
                ? $"{hidden.Count:N0} smaller {noun}(s) are not listed, {StorageUsageService.Size(hiddenBytes)} between them."
                : $"{hidden.Count:N0} {noun}(s) are not listed. None of them has any bytes of its own - they are either empty or made entirely of files something else keeps.";
        _itemNote.Text = note ?? "";
        _itemNote.IsVisible = note is not null;

        var totalUnique = b.Items.Sum(i => i.UniqueBytes);
        var shownUnique = ranked.Sum(i => i.UniqueBytes);
        if (_kindFilter is not null)
            _itemsSum.Text = $"These {KindNoun(_kindFilter)} rows add up to {StorageUsageService.Size(shownUnique)} of the {StorageUsageService.Size(totalUnique)} that deleting things could free.";
        else
            _itemsSum.Text = b.SharedOnceBytes > 0
                ? $"Every row below added together is {StorageUsageService.Size(totalUnique)}. The {StorageUsageService.Size(b.SharedOnceBytes)} that more than one of your things shares is in none of them, because no single delete frees it. " + Dominance(ranked, totalUnique)
                : $"Every row below added together is {StorageUsageService.Size(totalUnique)}, which is all of it - nothing on the server is held by two of your things. " + Dominance(ranked, totalUnique);
    }

    private static string Dominance(IReadOnlyList<CloudStorageItem> ranked, long totalUnique)
    {
        if (ranked.Count < 3 || totalUnique <= 0) return "";
        var top = ranked.Take(3).Sum(i => i.UniqueBytes);
        if (top <= 0) return "";
        return $"Your three biggest are {StorageUsageService.Size(top)} of that - {top * 100.0 / totalUnique:0.#}%.";
    }

    private void RenderMethod(CloudStorageBreakdown b)
    {
        var gross = b.Items.Sum(i => i.UniqueBytes + i.SharedBytes);
        var twice = gross - b.UsedBytes;
        _method.Text =
            "The server stores every file by its contents, so a file that two of your things both contain is stored once and kept alive by both of them. Those bytes are charged to each thing that references them, which is why 'unique' is the only column that answers what a delete gives back."
            + (twice > 0
                ? $" Adding both columns of every row up would report {StorageUsageService.Size(gross)}, which is {StorageUsageService.Size(twice)} of the same bytes counted more than once.\n\n"
                : "\n\n")
            + "Instances, worlds, resource packs and mods are counted. Content bundles are not, and are not in the total either: they keep files alive like everything else, but your quota has never been charged for them. Instances you have never shared are not here either - nothing of theirs has ever been uploaded.\n\n"
            + "This is the server's own count, asked for when this tab was opened. The Storage page in the sidebar answers the same question about this PC - the two have nothing to say about each other, because what is on your disk is not what is on the server.";
    }

    private static void OpenItem(CloudStorageItem item)
    {
        switch (Normalise(item.Kind))
        {
            case CloudStorageKinds.Pack: SharingOpen.Open(SharedFamily.Instance, item.Id, item.Name); break;
            case CloudStorageKinds.Mod: SharingOpen.Open(SharedFamily.Mod, item.Id, item.Name); break;
            case CloudStorageKinds.ResourcePack: SharingOpen.Open(SharedFamily.ResourcePack, item.Id, item.Name); break;
            case CloudStorageKinds.World: SharingOpen.Open(SharedFamily.World, item.Id, item.Name); break;
        }
    }

    private static bool HasPage(string kind) =>
        kind is CloudStorageKinds.Pack or CloudStorageKinds.Mod or CloudStorageKinds.ResourcePack or CloudStorageKinds.World;

    private static string OpenHint(string kind) => kind switch
    {
        CloudStorageKinds.Pack => "Open this instance. Its Share and sync page is what puts these files on the server.",
        CloudStorageKinds.Mod => "Open this mod. Its uploaded versions are listed there, and deleting one stops it costing you this.",
        CloudStorageKinds.ResourcePack => "Open this resource pack. Its uploaded versions are listed there, and deleting one stops it costing you this.",
        CloudStorageKinds.World => "Open this world. Its uploaded versions are listed there, and deleting one stops it costing you this.",
        _ => "This launcher has no page for that kind of thing."
    };

    // ── labels ──

    private static List<(string Kind, long Unique, long Shared, int Count, long Versions)> Group(CloudStorageBreakdown b) =>
        b.Items
            .GroupBy(i => Normalise(i.Kind))
            .Select(g => (Kind: g.Key, Unique: g.Sum(i => i.UniqueBytes), Shared: g.Sum(i => i.SharedBytes),
                          Count: g.Count(), Versions: g.Sum(i => (long)i.Versions)))
            .OrderByDescending(g => g.Unique)
            .ThenByDescending(g => g.Shared)
            .ToList();

    private static string Normalise(string kind) => Swatches.ContainsKey(kind) ? kind : OtherKind;

    private static IBrush SwatchFor(string kind) => Swatches.TryGetValue(kind, out var b) ? b : Swatches[OtherKind];

    private static string KindTitle(string kind) => kind switch
    {
        CloudStorageKinds.Pack => "Instances",
        CloudStorageKinds.World => "Worlds",
        CloudStorageKinds.ResourcePack => "Resource packs",
        CloudStorageKinds.Mod => "Mods",
        _ => "Other"
    };

    private static string KindNoun(string kind) => kind switch
    {
        CloudStorageKinds.Pack => "instance",
        CloudStorageKinds.World => "world",
        CloudStorageKinds.ResourcePack => "resource pack",
        CloudStorageKinds.Mod => "mod",
        _ => "other thing"
    };

    private static string RowNoun(string kind) => kind == CloudStorageKinds.Pack ? "file" : "version";
}
