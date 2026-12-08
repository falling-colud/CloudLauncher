using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;
using static CloudLauncher.Views.SharingUi;

namespace CloudLauncher.Views;

/// <summary>
/// Storage: where the disk went, meaning what the launcher is using on this PC, what it is, and what
/// deleting a thing would actually give back. The Windows launcher's Storage page
/// (SharingStoragePanel). Nothing on it deletes anything; its buttons open folders.
/// </summary>
public sealed class StoragePage : UserControl, IShellPage, IRefreshable
{
    private static readonly TimeSpan AutoRescanAfter = TimeSpan.FromHours(6);
    private const int ReclaimDisplayCap = 25;

    private static readonly Dictionary<StorageCategory, IBrush> Swatches = new()
    {
        [StorageCategory.Mods] = Swatch("#5B8DEF"),
        [StorageCategory.Worlds] = Swatch("#3FB27F"),
        [StorageCategory.ResourcePacks] = Swatch("#B57BEE"),
        [StorageCategory.ShaderPacks] = Swatch("#F2A03D"),
        [StorageCategory.ConfigScripts] = Swatch("#3FBFC4"),
        [StorageCategory.Logs] = Swatch("#8892A6"),
        [StorageCategory.Screenshots] = Swatch("#EE6FA0"),
        [StorageCategory.ServerFiles] = Swatch("#6C63D6"),
        [StorageCategory.Runtime] = Swatch("#D4785A"),
        [StorageCategory.Java] = Swatch("#C2B04A"),
        [StorageCategory.Profile] = Swatch("#7D9EA8"),
        [StorageCategory.Other] = Swatch("#5A6274")
    };

    private readonly PanelFrame _frame;
    private readonly TextBlock _total = Text("", "h1");
    private readonly TextBlock _totalNote = Text("", "muted", wrap: true);
    private readonly TextBlock _drive = Text("", "caption", wrap: true);
    private readonly TextBlock _sharedLabel = Text("", null);
    private readonly TextBlock _sharedNote = Text("", "caption", wrap: true);
    private readonly ContentControl _composition = new() { Margin = new Thickness(0, 16, 0, 0) };
    private readonly TextBlock _compositionNote = Text("", "caption", wrap: true);
    private readonly StackPanel _categoryList = new();
    private readonly TextBlock _categoryCount;
    private readonly StackPanel _instanceList = new();
    private readonly TextBlock _instanceCount;
    private readonly TextBlock _instanceNote = Text("", "muted", wrap: true);
    private readonly Border _globalCard;
    private readonly StackPanel _globalList = new();
    private readonly StackPanel _itemList = new();
    private readonly TextBlock _itemCount;
    private readonly StackPanel _reclaimList = new();
    private readonly TextBlock _reclaimTotal;
    private readonly TextBlock _reclaimMore = Text("", "muted", wrap: true);
    private readonly TextBlock _method = Text("", "caption", wrap: true);
    private readonly TextBlock _problems = Text("", "danger", wrap: true);
    private readonly TextBlock _count = Text("", "caption");

    // Created on first load: a constructor that touches global state throws where nothing can report it.
    private StorageUsageService? _storage;
    private CancellationTokenSource? _work;
    private StorageReport? _report;

    public StoragePage()
    {
        var head = new DockPanel { Margin = new Thickness(28, 22, 28, 0) };
        var refresh = IconBtn("", "Read every folder again (F5). Nothing here is live - a launch, a sync or a save moves these numbers and the launcher does not watch for it.", () => _ = LoadAsync(force: true));
        DockPanel.SetDock(refresh, Dock.Right);
        head.Children.Add(refresh);
        head.Children.Add(new StackPanel
        {
            Children =
            {
                Text("Storage", "h1"),
                Text("Where your disk went - what the launcher is using on this PC, what it is, and what deleting a thing would actually give back.", "muted", wrap: true)
            }
        });
        var divider = Divider();
        divider.Margin = new Thickness(28, 16, 28, 0);

        // headline
        _totalNote.Margin = new Thickness(0, 2, 0, 0);
        _drive.Margin = new Thickness(0, 6, 0, 0);
        var totals = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        var left = new StackPanel { Margin = new Thickness(0, 0, 16, 0), Children = { _total, _totalNote, _drive } };
        var right = new StackPanel { Children = { _sharedLabel, _sharedNote } };
        Grid.SetColumn(right, 1);
        totals.Children.Add(left);
        totals.Children.Add(right);
        _compositionNote.Margin = new Thickness(0, 6, 0, 0);
        var headline = Card(new StackPanel { Children = { totals, _composition, _compositionNote } });
        headline.Margin = new Thickness(0, 0, 0, 14);

        var catHead = SectionTitle("What the space is", out _categoryCount);
        var catHelp = Text("Each row counts a file once, wherever it appears. The runtime and Java rows are global - every instance uses them, so they are not divided up between instances.", "caption", wrap: true);
        catHelp.Margin = new Thickness(0, 0, 0, 8);
        var categories = Card(new StackPanel { Children = { catHead, catHelp, _categoryList } });
        categories.Margin = new Thickness(0, 0, 0, 14);

        var instHead = SectionTitle("By instance", out _instanceCount);
        var instHelp = Text("'Unique' is what deleting this instance would actually give back. The paler band beside it is content it shares with another instance, or with the launcher's shared copies.", "caption", wrap: true);
        instHelp.Margin = new Thickness(0, 0, 0, 8);
        _instanceNote.IsVisible = false;
        var instances = Card(new StackPanel { Children = { instHead, instHelp, _instanceList, _instanceNote } });
        instances.Margin = new Thickness(0, 0, 0, 14);

        var globalHelp = Text("These are kept once and used by everything. The runtime is frequently the largest single thing on the disk, and it belongs here rather than spread across instances.", "caption", wrap: true);
        globalHelp.Margin = new Thickness(0, 0, 0, 8);
        var globalTitle = Text("Shared, and not owned by any instance", "h3");
        globalTitle.Margin = new Thickness(0, 0, 0, 4);
        _globalCard = Card(new StackPanel { Children = { globalTitle, globalHelp, _globalList } });
        _globalCard.Margin = new Thickness(0, 0, 0, 14);

        var itemHead = SectionTitle("Biggest things", out _itemCount);
        var itemHelp = Text("One row per world, pack, mods folder or runtime tree. A row marked 'shared' is bytes more than one instance reaches, so removing it from one of them frees less than its size.", "caption", wrap: true);
        itemHelp.Margin = new Thickness(0, 0, 0, 8);
        var items = Card(new StackPanel { Children = { itemHead, itemHelp, _itemList } });
        items.Margin = new Thickness(0, 0, 0, 14);

        var reclaimHead = SectionTitle("Written by the launcher, and written again", out _reclaimTotal);
        var reclaimHelp = Text("Every row here is a folder this launcher regenerates, and the reason is on the row. Nothing on this page deletes anything - the button opens the folder.", "caption", wrap: true);
        reclaimHelp.Margin = new Thickness(0, 0, 0, 4);
        var never = Text("Worlds, mods, configs, screenshots and anything the launcher shares into instances are never listed here, whatever their size.", "caption", wrap: true);
        never.Margin = new Thickness(0, 0, 0, 8);
        _reclaimMore.IsVisible = false;
        _reclaimMore.Margin = new Thickness(0, 8, 0, 0);
        var reclaim = Card(new StackPanel { Children = { reclaimHead, reclaimHelp, never, _reclaimList, _reclaimMore } });
        reclaim.Margin = new Thickness(0, 0, 0, 14);

        var methodTitle = Text("How this was counted", "h3");
        methodTitle.Margin = new Thickness(0, 0, 0, 6);
        var methodCard = Card(new StackPanel { Children = { methodTitle, _method, _problems } });

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = new StackPanel { Margin = new Thickness(0, 0, 10, 0), Children = { headline, categories, instances, _globalCard, items, reclaim, methodCard } }
        };
        _frame = new PanelFrame(scroll) { Margin = new Thickness(28, 14, 28, 8) };
        _frame.RetryRequested += () => _ = LoadAsync(force: true);
        _frame.StopRequested += () => _work?.Cancel();

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        Grid.SetRow(divider, 1);
        Grid.SetRow(_frame, 2);
        root.Children.Add(head);
        root.Children.Add(divider);
        root.Children.Add(_frame);
        Content = root;

        AttachedToVisualTree += (_, _) => _ = LoadAsync(force: false);
        DetachedFromVisualTree += (_, _) => _work?.Cancel();
    }

    public ShellNav Nav => ShellNav.Storage;

    public Task RefreshAsync() => LoadAsync(force: false);

    private async Task LoadAsync(bool force)
    {
        _work?.Cancel();
        _work = new CancellationTokenSource();
        var ct = _work.Token;
        try
        {
            var storage = _storage ??= new StorageUsageService(App.State.Settings);
            await StorageUsageService.WarmAsync();
            if (ct.IsCancellationRequested) return;
            var cached = storage.Cached();
            if (cached is not null)
            {
                Render(cached);
                Settle(cached, live: false);
            }
            var fresh = DateTimeOffset.UtcNow - (cached?.TakenUtc ?? DateTimeOffset.MinValue) < AutoRescanAfter;
            if (!force && cached is not null && fresh)
            {
                _frame.Note(Provenance(cached) + " Refresh re-reads every folder.");
                return;
            }
            if (cached is null)
                _frame.Loading("Reading every instance, the shared copies, the Minecraft runtime and the launcher's own folder. This walks the whole disk once, so it is slow the first time.", stoppable: true);
            else _frame.Busy("Counting again...", stoppable: true);

            var progress = new Progress<StorageProgress>(p => ShowProgress(p));
            var report = await storage.ScanAsync(progress, ct);
            if (ct.IsCancellationRequested) return;
            Render(report);
            Settle(report, live: true);
        }
        catch (OperationCanceledException)
        {
            if (_work?.Token != ct) return;
            if (_report is null)
                _frame.Empty("Stopped before anything was counted", "Nothing was read, so there is nothing to show. Refresh starts the count again.", "");
            else _frame.Ready(Provenance(_report) + " Stopped before the new count finished.");
        }
        catch (Exception ex)
        {
            if (_work?.Token != ct) { AppLog.LogError("storage", ex); return; }
            AppLog.LogError("storage", ex);
            _frame.Error("Could not measure your storage", "Your folders could not all be read. The error is in the launcher log.");
        }
    }

    private void ShowProgress(StorageProgress p) =>
        _frame.Busy($"{p.What} - {p.Done:N0} of {p.Total:N0} · {p.FilesSoFar:N0} files, {StorageUsageService.Size(p.BytesSoFar)} seen so far", stoppable: true);

    private void Settle(StorageReport report, bool live)
    {
        var instances = report.Instances.Count();
        _count.Text = $"{StorageUsageService.Size(report.OnDiskBytes)} on disk · {instances:N0} instances";
        if (report.Owners.Count == 0)
        {
            _frame.Empty("Nothing to measure yet",
                "No instances, no shared copies and no downloaded runtime - so there is nothing on this PC for the launcher to be using.", "");
            return;
        }
        _frame.Ready(_count.Text + " · " + Provenance(report) + (live ? "" : " Refresh re-reads every folder."));
    }

    private static string Provenance(StorageReport report) =>
        $"Counted {report.AgeInWords ?? "just now"}."
        + (report.Approximate ? " Part of the shared-file check was skipped, so the total may read a little high." : "");

    // ── painting ──

    private void Render(StorageReport report)
    {
        _report = report;
        RenderHeadline(report);
        RenderCategories(report);
        RenderOwners(report);
        RenderItems(report);
        RenderReclaimable(report);
        RenderMethod(report);
    }

    private void RenderHeadline(StorageReport report)
    {
        _total.Text = StorageUsageService.Size(report.OnDiskBytes);
        var instances = report.Instances.Count();
        _totalNote.Text = $"on disk, counting every file once · {report.TotalFiles:N0} files across {instances:N0} instances, the shared copies, the Minecraft runtime and the launcher's own folder.";
        if (report.SharedBytes > 0)
        {
            _sharedLabel.Text = StorageUsageService.Size(report.SharedBytes) + " is shared";
            _sharedNote.Text = $"{report.SharedFiles:N0} files that more than one instance - or the launcher's own copy and an instance - reach. They exist once. Adding the folders up instead would report {StorageUsageService.Size(report.GrossBytes)}, which is {StorageUsageService.Size(report.SavedByLinks)} of the same bytes counted twice.";
        }
        else
        {
            _sharedLabel.Text = "Nothing is shared yet";
            _sharedNote.Text = "No file on this PC is reachable from two places. Putting a mod or a pack in the shared copies and applying it to several instances is what starts changing that.";
        }
        _drive.Text = report.Volumes.Count == 0
            ? ""
            : string.Join("\n", report.Volumes.Select(v => $"{v.Name.TrimEnd('\\')}  {StorageUsageService.Size(v.FreeBytes)} free of {StorageUsageService.Size(v.TotalBytes)}"));
    }

    private void RenderCategories(StorageReport report)
    {
        _categoryList.Children.Clear();
        var rows = report.Categories.Where(c => c.Bytes > 0).ToList();
        var biggest = rows.Count == 0 ? 0 : rows.Max(c => c.Bytes);
        var total = rows.Sum(c => c.Bytes);
        foreach (var row in rows)
        {
            var swatch = SwatchFor(row.Category);
            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = swatch, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var name = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, Text(row.Name), } };
            var note = Text(row.Note, "caption", trim: true);
            ToolTip.SetTip(note, row.Note);
            var bar = OwnerBar(row.Bytes, 0, Math.Max(0, biggest - row.Bytes), swatch);
            var left = new StackPanel { Children = { name, note, bar } };
            var size = Text(StorageUsageService.Size(row.Bytes));
            size.Margin = new Thickness(16, 0, 0, 0);
            var pct = Text(total <= 0 ? "" : $"{row.Bytes * 100.0 / total:0.#}%", "caption");
            pct.Width = 48;
            pct.TextAlignment = TextAlignment.Right;
            pct.Margin = new Thickness(12, 0, 0, 0);
            var grid = new Grid { Margin = new Thickness(0, 6), ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            Grid.SetColumn(size, 1);
            Grid.SetColumn(pct, 2);
            grid.Children.Add(left);
            grid.Children.Add(size);
            grid.Children.Add(pct);
            _categoryList.Children.Add(Row(grid));
        }
        _categoryCount.Text = $"{rows.Count:N0} kinds";
        try
        {
            _composition.Content = Bands(14, rows.Select(r => ((double)r.Bytes, SwatchFor(r.Category), $"{r.Name} - {StorageUsageService.Size(r.Bytes)}", 1.0)).ToArray());
        }
        catch (Exception ex)
        {
            AppLog.LogError("storage.bar", ex);
            _composition.Content = null;
        }
        _compositionNote.Text = rows.Count == 0
            ? ""
            : "The bands are the rows below, in the same colours."
              + (report.Approximate ? " Part of the shared-file check was skipped on this pass, so the total may read a little high." : "");
    }

    private void RenderOwners(StorageReport report)
    {
        _instanceList.Children.Clear();
        _globalList.Children.Clear();
        var all = report.Owners.ToList();
        var widest = all.Count == 0 ? 0 : all.Max(o => o.UniqueBytes + o.SharedBytes);
        foreach (var owner in report.Instances) _instanceList.Children.Add(OwnerRow(owner, widest));
        foreach (var owner in report.Globals) _globalList.Children.Add(OwnerRow(owner, widest));
        _instanceCount.Text = $"{report.Instances.Count():N0} instances";
        _globalCard.IsVisible = report.Globals.Count() > 0;
        var none = !report.Instances.Any();
        _instanceNote.IsVisible = none;
        _instanceNote.Text = none
            ? "No instance folders were found under your instances folder. That is what the launcher measures, so everything above is the shared runtime and the launcher's own folder."
            : "";
    }

    private Control OwnerRow(StorageOwnerRow owner, long widest)
    {
        var isInstance = owner.Kind == StorageOwnerKind.Instance;
        var rest = Math.Max(0, widest - owner.UniqueBytes - owner.SharedBytes);
        var bits = new List<string> { $"{owner.Files:N0} files" };
        if (owner.SharedBytes > 0) bits.Add($"{StorageUsageService.Size(owner.SharedBytes)} shared with something else");
        if (!isInstance)
            bits.Add(owner.Kind switch
            {
                StorageOwnerKind.Library => "one copy of everything you share into instances",
                StorageOwnerKind.Runtime => "global - every instance runs on it",
                StorageOwnerKind.Java => "global - downloaded when a pack needs a Java you do not have",
                _ => "settings and the launcher's own caches"
            });
        var glyph = owner.Kind switch
        {
            StorageOwnerKind.Instance => "",
            StorageOwnerKind.Library => "",
            StorageOwnerKind.Runtime => "",
            StorageOwnerKind.Java => "",
            _ => ""
        };
        var g = Glyph(glyph, 16);
        g.Margin = new Thickness(0, 0, 12, 0);
        var bar = OwnerBar(owner.UniqueBytes, owner.SharedBytes, rest, Brush("AccentBrush"));
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(owner.Name, "h3", trim: true), Text(string.Join(" · ", bits), "caption", trim: true), bar } };
        var size = new StackPanel
        {
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = StorageUsageService.Size(owner.UniqueBytes), HorizontalAlignment = HorizontalAlignment.Right }, Text("unique", "caption") }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (isInstance && owner.PackId != Guid.Empty)
            buttons.Children.Add(Btn("Open", null, () => MainWindow.Current.Navigate(new InstancePage(owner.PackId, owner.Name)), "Open this instance"));
        buttons.Children.Add(ShowButton(owner.Path));
        var grid = new Grid { Margin = new Thickness(0, 7), ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(size, 2);
        Grid.SetColumn(buttons, 3);
        grid.Children.Add(g);
        grid.Children.Add(texts);
        grid.Children.Add(size);
        grid.Children.Add(buttons);
        return Row(grid);
    }

    private void RenderItems(StorageReport report)
    {
        _itemList.Children.Clear();
        var rank = 0;
        foreach (var item in report.Items.Where(i => i.Bytes > 0))
        {
            rank++;
            var grid = new Grid { Margin = new Thickness(0, 6), ColumnDefinitions = new ColumnDefinitions("34,*,Auto,Auto,Auto") };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(item.Name, null, trim: true), Text(item.Where.Length == 0 ? "" : "in " + item.Where + $" · {item.Files:N0} files", "caption", trim: true) } };
            var shared = Pill("shared", null, "Bytes more than one instance reaches.");
            shared.IsVisible = item.IsShared;
            shared.Margin = new Thickness(10, 0, 0, 0);
            var size = Text(StorageUsageService.Size(item.Bytes));
            size.Margin = new Thickness(14, 0, 8, 0);
            var show = ShowButton(item.Path);
            Grid.SetColumn(texts, 1);
            Grid.SetColumn(shared, 2);
            Grid.SetColumn(size, 3);
            Grid.SetColumn(show, 4);
            grid.Children.Add(Text($"{rank}.", "caption"));
            grid.Children.Add(texts);
            grid.Children.Add(shared);
            grid.Children.Add(size);
            grid.Children.Add(show);
            _itemList.Children.Add(Row(grid));
        }
        _itemCount.Text = rank == 0 ? "" : $"top {rank:N0}";
    }

    private void RenderReclaimable(StorageReport report)
    {
        _reclaimList.Children.Clear();
        var rows = report.Reclaimable.Where(r => r.Bytes > 0).ToList();
        foreach (var row in rows.Take(ReclaimDisplayCap))
        {
            var grid = new Grid { Margin = new Thickness(0, 6), ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            var texts = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children = { Text(row.Name), Text(row.Where + $" · {row.Files:N0} files", "caption", wrap: true), Text(row.Evidence, "caption", wrap: true) }
            };
            var size = Text(StorageUsageService.Size(row.Bytes));
            size.Margin = new Thickness(14, 0, 8, 0);
            var show = ShowButton(row.Path);
            Grid.SetColumn(size, 1);
            Grid.SetColumn(show, 2);
            grid.Children.Add(texts);
            grid.Children.Add(size);
            grid.Children.Add(show);
            _reclaimList.Children.Add(Row(grid));
        }
        _reclaimTotal.Text = rows.Count == 0 ? "nothing to clear" : StorageUsageService.Size(report.ReclaimableBytes) + " in total";
        var hidden = rows.Skip(ReclaimDisplayCap).ToList();
        _reclaimMore.IsVisible = hidden.Count > 0;
        _reclaimMore.Text = hidden.Count == 0 ? "" : $"{hidden.Count:N0} smaller folders of the same kinds are not listed, {StorageUsageService.Size(hidden.Sum(r => r.Bytes))} between them.";
    }

    private void RenderMethod(StorageReport report)
    {
        _method.Text =
            "Every file is counted once and is identified by where it sits on the volume rather than by its name, so a mod the launcher hard-linked into six instances is one copy here and not six. Everything in the shared copies and under each instance's local/ folder is checked; inside game/ and server-run/ anything "
            + $"{StorageUsageService.Size(StorageUsageService.ProbeFloorBytes)} or larger is checked, along with anything the launch overlay put there. Saves, logs, screenshots, the Minecraft runtime and the Java folders are not checked, because nothing links into them - a world is copied into an instance and never shared, which is the one rule that makes saves safe to add up plainly. The effect of all that is a total that can read slightly high and can never read low.\n\n"
            + $"This pass was taken {TimeFormat.DateTime(report.TakenUtc)} and read {report.TotalFiles:N0} files. Nothing on this page watches the disk: a launch, a sync or an afternoon of playing will move these numbers and the launcher will not notice until you press Refresh.";
        _problems.Text = string.Join("  ", report.Problems);
        _problems.IsVisible = report.Problems.Count() > 0;
    }

    // ── helpers ──

    private Button ShowButton(string path)
    {
        var b = IconBtn("", "Show in Folder", () => ShowInFolder(path));
        return b;
    }

    private void ShowInFolder(string path)
    {
        try
        {
            var dir = path;
            if (File.Exists(dir)) dir = Path.GetDirectoryName(dir) ?? "";
            while (dir.Length > 0 && !Directory.Exists(dir)) dir = Path.GetDirectoryName(dir) ?? "";
            if (dir.Length == 0)
            {
                _frame.Note("That folder is not there any more. Refresh to count again.");
                return;
            }
            if (!SafeLaunch.OpenFolder(dir))
                _frame.Note("That folder would not open. The error is in the launcher log.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("storage", ex);
            _frame.Note("That folder would not open. The error is in the launcher log.");
        }
    }

    private IBrush Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;

    private static Border Row(Control child)
    {
        var border = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = child };
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("BorderSubtleBrush"));
        return border;
    }

    private static IBrush SwatchFor(StorageCategory category) =>
        Swatches.TryGetValue(category, out var b) ? b : Swatches[StorageCategory.Other];
}
