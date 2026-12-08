using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The Cleanup tab of the file-management page: where this instance's disk space went, and which files are safe
/// to delete. Nothing is deleted automatically: every sweep lists real paths, nothing starts ticked, and the
/// confirm gives the file count and total size. Deleted files are moved to .trash/stamp/ beside game/, which keeps
/// them out of every sync, scan and mirror. Sizes are cheap and load on open; finding duplicates reads every byte,
/// so it is a button.
/// </summary>
public sealed class FileCleanupPanel : UserControl
{
    private const int RowDisplayCap = 250;

    private readonly PackDetail _pack;
    private readonly bool _canWrite;
    private readonly string _readOnlyReason;

    private readonly List<SweepSection> _sweeps = new();
    private List<BackupGroup> _backups = new();
    private readonly List<CleanupRow> _allRows = new();
    private string _packRoot = "", _gameDir = "";
    private long _instanceBytes;
    private CancellationTokenSource? _workCts;
    private bool _busy, _bulkTicking, _loadedOnce;

    private readonly TextBlock _sub = new();
    private readonly TextBlock _status = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, IsVisible = false, Height = 3 };
    private readonly Button _stop = new() { Content = "Stop", IsVisible = false };
    private readonly Button _refresh = new() { Content = "Refresh" };
    private readonly Button _duplicates = new() { Content = "Find Duplicates" };
    private readonly Button _delete = new() { Content = "Delete Ticked Files..." };
    private readonly TextBlock _selection = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _content = new() { Spacing = 14, Margin = new Thickness(14, 6, 14, 14) };
    private readonly StackPanel _stateBox = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 460, Spacing = 8, IsVisible = false };
    private readonly TextBlock _stateTitle = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _stateBody = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly Button _stateRetry = new() { Content = "Try Again", HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ScrollViewer _scroll;

    private ScanResult? _scan;
    private readonly Dictionary<CleanupRow, List<CheckBox>> _boxes = new();
    private readonly Dictionary<SweepSection, TextBlock> _sweepLabels = new();

    public FileCleanupPanel(PackDetail pack)
    {
        _pack = pack;
        _canWrite = App.State.OwnsPack(pack.Id, pack.OwnerId) || pack.EffectivePermissions.HasFlag(PackPermissions.UploadShared);
        _readOnlyReason = "You have read-only access to " + pack.Name + ", so the launcher will not delete or restore files in it.";
        _scroll = new ScrollViewer { Content = _content };
        BuildUi();
        AttachedToVisualTree += async (_, _) =>
        {
            AddHandler(KeyDownEvent, OnKeys, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            if (!_loadedOnce) { _loadedOnce = true; await LoadAsync(); }
        };
        DetachedFromVisualTree += (_, _) => { RemoveHandler(KeyDownEvent, OnKeys); _workCts?.Cancel(); };
    }

    private static void Dyn(AvaloniaObject t, AvaloniaProperty p, string key) => t.Bind(p, new DynamicResourceExtension(key));

    private void BuildUi()
    {
        _sub.Classes.Add("muted");
        _status.Classes.Add("caption");
        _selection.Classes.Add("caption");
        _stateTitle.Classes.Add("h3");
        _stateBody.Classes.Add("muted");
        _stateBox.Children.Add(_stateTitle);
        _stateBox.Children.Add(_stateBody);
        _stateBox.Children.Add(_stateRetry);
        _stateRetry.Click += (_, _) => _ = LoadAsync();
        _refresh.Click += (_, _) => _ = LoadAsync();
        _stop.Click += (_, _) => _workCts?.Cancel();
        _duplicates.Click += async (_, _) => await GuardAsync(OnFindDuplicatesAsync, "The duplicate scan could not finish.");
        _delete.Classes.Add("destructive");
        _delete.IsEnabled = false;
        _delete.Click += async (_, _) => await GuardAsync(OnDeleteCheckedAsync, "Those files could not be moved.");
        ToolTip.SetTip(_refresh, "Measure the instance again (F5)");
        ToolTip.SetTip(_duplicates, "Read every file and list the ones with identical contents");
        ToolTip.SetTip(_delete, _canWrite ? "Move every ticked file to the instance's trash folder" : _readOnlyReason);
        var openFolder = new Button { Content = "Open Folder" };
        ToolTip.SetTip(openFolder, "Open this instance's folder in the file manager");
        openFolder.Click += (_, _) => OnOpenFolder();

        var headRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _refresh, _duplicates, openFolder } };
        DockPanel.SetDock(headRight, Dock.Right);
        var head = new DockPanel { Margin = new Thickness(14, 12, 14, 6), Children = { headRight, _sub } };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _stop, _selection, _delete } };
        DockPanel.SetDock(buttons, Dock.Right);
        var foot = new DockPanel { Margin = new Thickness(14, 8, 14, 10), Children = { buttons, _status } };

        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        DockPanel.SetDock(_bar, Dock.Bottom);
        root.Children.Add(head);
        root.Children.Add(foot);
        root.Children.Add(_bar);
        root.Children.Add(new Grid { Children = { _scroll, _stateBox } });
        Content = root;
    }

    private void OnKeys(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5) { _ = LoadAsync(); e.Handled = true; }
    }

    private async Task GuardAsync(Func<Task> action, string sentence)
    {
        try { await action(); }
        catch (OperationCanceledException) { End(); _status.Text = "Stopped."; }
        catch (Exception ex)
        {
            AppLog.LogError("files", ex);
            _busy = false;
            ShowState("Something went wrong", sentence + " The error is in the launcher log.", true);
        }
    }

    // ── state ────────────────────────────────────────────────────────────────

    private void Begin(string line)
    {
        _stateBox.IsVisible = false;
        _bar.IsVisible = true;
        _stop.IsVisible = true;
        _status.Text = line;
        _refresh.IsEnabled = _duplicates.IsEnabled = false;
    }

    private void End()
    {
        _bar.IsVisible = false;
        _stop.IsVisible = false;
        _refresh.IsEnabled = _duplicates.IsEnabled = true;
        UpdateSelection();
    }

    private void ShowState(string title, string body, bool retry)
    {
        End();
        _scroll.IsVisible = false;
        _stateTitle.Text = title;
        _stateBody.Text = body;
        _stateRetry.IsVisible = retry;
        _stateBox.IsVisible = true;
    }

    private void Progress(string line) => Dispatcher.UIThread.Post(() => { if (_bar.IsVisible) _status.Text = line; });

    // ── scanning ─────────────────────────────────────────────────────────────

    private async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        _workCts?.Cancel();
        _workCts = new CancellationTokenSource();
        var ct = _workCts.Token;
        Begin("Measuring every folder in this instance.");
        try
        {
            _packRoot = App.State.Packs.PackRoot(_pack.Id);
            _gameDir = App.State.Packs.GameDir(_pack.Id);
            var packRoot = _packRoot;
            var gameDir = _gameDir;
            var rules = App.State.Rules;
            var scan = await Task.Run(() => Measure(packRoot, gameDir, rules, Progress, ct), ct);
            if (ct.IsCancellationRequested) return;
            Apply(scan);
        }
        catch (OperationCanceledException) { End(); _status.Text = "Measuring stopped."; }
        catch (Exception ex)
        {
            AppLog.LogError("files", ex);
            ShowState("Could not measure this instance", "The instance folder could not be read.", true);
        }
        finally { _busy = false; End(); }
    }

    private sealed record ScanResult(List<UsageBucket> Usage, long TotalBytes, List<SweepSection> Sweeps, List<BackupGroup> Backups, string? ManifestNote);
    private sealed record UsageBucket(string Name, long Bytes, int Files);
    private sealed record Stat(string RelativeToRoot, string FullPath, long Length);

    private ScanResult Measure(string packRoot, string gameDir, PackRuleService rules, Action<string> progress, CancellationToken ct)
    {
        progress("Listing files...");
        var stats = new List<Stat>();
        Walk(packRoot, packRoot, stats, ct);
        var total = stats.Sum(s => s.Length);

        progress("Adding it up...");
        var buckets = stats.GroupBy(BucketOf, StringComparer.OrdinalIgnoreCase)
            .Select(g => new UsageBucket(g.Key, g.Sum(s => s.Length), g.Count()))
            .OrderByDescending(b => b.Bytes).ToList();

        var gamePrefix = Path.GetRelativePath(packRoot, gameDir).Replace('\\', '/').TrimEnd('/') + "/";
        var gameStats = stats.Where(s => s.RelativeToRoot.StartsWith(gamePrefix, StringComparison.OrdinalIgnoreCase))
            .Select(s => (Rel: s.RelativeToRoot[gamePrefix.Length..], s.FullPath, s.Length)).ToList();

        ct.ThrowIfCancellationRequested();
        progress("Looking for leftovers...");
        var sweeps = new List<SweepSection>();
        var backups = BuildBackupGroups(gameStats, ct);
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var backupRows = backups.SelectMany(g => g.All).ToList();
        foreach (var row in backupRows) claimed.Add(row.DisplayPath);
        if (backupRows.Count > 0)
            sweeps.Add(new SweepSection("Backup copies (.bak-...)", "Written automatically before the launcher overwrites a file for you. The Backups card below lists them by file and can restore one.", backupRows));

        AddSweep(sweeps, claimed, "Interrupted saves (.cl-tmp)", "The launcher writes a .cl-tmp beside a file and renames it into place. One left behind means a save was interrupted; the real file is still there.",
            gameStats.Where(s => s.Rel.EndsWith(".cl-tmp", StringComparison.OrdinalIgnoreCase)));
        AddFolderSweep(sweeps, claimed, gameStats, "logs", "Game logs (logs/)", "Written fresh on every launch. Deleting them loses nothing the game needs - but it also loses the crash you were about to read.");
        AddFolderSweep(sweeps, claimed, gameStats, "crash-reports", "Crash reports (crash-reports/)", "One file per crash, kept forever. Worth reading before they go.");
        AddFolderSweep(sweeps, claimed, gameStats, "debug", "Debug output (debug/)", "Written when a mod is asked for diagnostics. Nothing reads it back.");
        AddFolderSweep(sweeps, claimed, gameStats, ".mixin.out", "Mixin dumps (.mixin.out/)", "Transformed classes a loader wrote out for debugging. Regenerated on demand.");

        ct.ThrowIfCancellationRequested();
        var (orphans, manifestNote) = BuildOrphans(packRoot, gameStats, rules, claimed);
        if (orphans is not null) sweeps.Add(orphans);
        return new ScanResult(buckets, total, sweeps, backups, manifestNote);

        string BucketOf(Stat s)
        {
            var parts = s.RelativeToRoot.Split('/');
            if (parts.Length == 1) return "(files in the instance root)";
            if (parts[0].Equals("game", StringComparison.OrdinalIgnoreCase))
                return parts.Length == 2 ? "game/ (loose files)" : "game/" + parts[1];
            return parts[0] + "/";
        }
    }

    /// <summary>Recursive walk that skips folders it can't open. Links are not followed.</summary>
    private static void Walk(string root, string dir, List<Stat> into, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IEnumerable<FileSystemInfo> entries;
        try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos(); }
        catch { return; }
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.LinkTarget is not null) continue;
            if (entry is DirectoryInfo sub) { Walk(root, sub.FullName, into, ct); continue; }
            if (entry is not FileInfo file) continue;
            long length;
            try { length = file.Length; }
            catch { continue; }
            into.Add(new Stat(Path.GetRelativePath(root, file.FullName).Replace('\\', '/'), file.FullName, length));
        }
    }

    private void AddSweep(List<SweepSection> into, HashSet<string> claimed, string title, string summary, IEnumerable<(string Rel, string FullPath, long Length)> files)
    {
        var rows = files.Where(f => !claimed.Contains(f.Rel))
            .Select(f => new CleanupRow(f.Rel, f.FullPath, f.Length, "", _canWrite, _readOnlyReason))
            .OrderBy(r => r.DisplayPath, StringComparer.OrdinalIgnoreCase).ToList();
        if (rows.Count == 0) return;
        foreach (var row in rows) claimed.Add(row.DisplayPath);
        into.Add(new SweepSection(title, summary, rows));
    }

    private void AddFolderSweep(List<SweepSection> into, HashSet<string> claimed, List<(string Rel, string FullPath, long Length)> all, string folder, string title, string summary)
    {
        var prefix = folder + "/";
        AddSweep(into, claimed, title, summary, all.Where(f => f.Rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
    }

    private List<BackupGroup> BuildBackupGroups(List<(string Rel, string FullPath, long Length)> all, CancellationToken ct)
    {
        var groups = new List<BackupGroup>();
        var byOriginal = new Dictionary<string, List<(string Rel, string FullPath, long Length)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in all)
        {
            ct.ThrowIfCancellationRequested();
            if (!ConfigHubService.IsBackup(Path.GetFileName(file.Rel))) continue;
            var cut = file.Rel.LastIndexOf(".bak-", StringComparison.OrdinalIgnoreCase);
            if (cut <= 0) continue;
            var original = file.Rel[..cut];
            if (!byOriginal.TryGetValue(original, out var list)) byOriginal[original] = list = [];
            list.Add(file);
        }
        foreach (var (original, files) in byOriginal.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var originalFull = Path.Combine(_gameDir, original.Replace('/', Path.DirectorySeparatorChar));
            // Order by the stamp in the name, not mtime: a copy keeps the source's last-write time.
            var rows = files.Select(f => (File: f, Taken: ConfigHubService.BackupTakenUtc(new FileInfo(f.FullPath))))
                .OrderByDescending(p => p.Taken)
                .Select(p => new CleanupRow(p.File.Rel, p.File.FullPath, p.File.Length,
                    "Taken " + ConfigHubService.FormatAge(p.Taken) + " · " + TimeFormat.DateTime(TimeFormat.FromUtc(p.Taken)), _canWrite, _readOnlyReason)
                {
                    RestoreTarget = originalFull,
                    RestoreLabel = Path.GetFileName(original),
                    RestoreHint = _canWrite ? "Copy this backup back over " + Path.GetFileName(original) : _readOnlyReason
                }).ToList();
            groups.Add(new BackupGroup(original, originalFull, rows));
        }
        return groups;
    }

    private (SweepSection? Section, string? Note) BuildOrphans(string packRoot, List<(string Rel, string FullPath, long Length)> all, PackRuleService rules, HashSet<string> claimed)
    {
        var lockPath = Path.Combine(packRoot, ".sync-manifest.json");
        if (!File.Exists(lockPath))
            return (null, "This instance has never synced with the server, so there is nothing to compare its files against.");
        HashSet<string> owned;
        try
        {
            var listed = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(lockPath)) ?? [];
            owned = new HashSet<string>(listed, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            AppLog.LogError("files", ex);
            return (null, "The record of what the server last sent could not be read.");
        }
        var ruleList = rules.Load(packRoot);
        if (ruleList.Count == 0)
            return (null, "This instance has no sync rules, so the launcher cannot tell which of the server's files it still wants. Set its rules and measure again.");
        var rows = all.Where(f => owned.Contains(f.Rel) && !claimed.Contains(f.Rel) && !rules.Match(f.Rel, ruleList).IsAutoShared)
            .Select(f => new CleanupRow(f.Rel, f.FullPath, f.Length, "Came from the server; this instance's rules no longer share it.", _canWrite, _readOnlyReason))
            .OrderBy(r => r.DisplayPath, StringComparer.OrdinalIgnoreCase).ToList();
        var missing = owned.Count - all.Count(f => owned.Contains(f.Rel));
        var note = missing > 0 ? $"{missing:N0} file(s) the server last sent are no longer on this PC." : null;
        if (rows.Count == 0) return (null, note);
        foreach (var row in rows) claimed.Add(row.DisplayPath);
        return (new SweepSection("Left over from a server sync", "The last sync listed these files, but this instance's rules no longer share them. Nothing will download or remove them again.", rows), note);
    }

    // ── applying a scan to the UI ────────────────────────────────────────────

    private void Apply(ScanResult scan)
    {
        _scan = scan;
        _instanceBytes = scan.TotalBytes;
        _sweeps.Clear();
        _sweeps.AddRange(scan.Sweeps);
        _backups = scan.Backups;
        _allRows.Clear();
        var seen = new HashSet<CleanupRow>();
        foreach (var row in scan.Sweeps.SelectMany(s => s.All).Concat(scan.Backups.SelectMany(g => g.All)))
            if (seen.Add(row)) { _allRows.Add(row); row.Changed += OnRowChanged; }

        _sub.Text = scan.Usage.Count == 0 ? "" : DescribeCounts(scan);
        if (scan.Usage.Count == 0)
        {
            ShowState("This instance has no files yet", "Nothing has been downloaded into it and it has never been launched, so there is nothing to measure and nothing to clean up.", false);
            return;
        }
        _stateBox.IsVisible = false;
        _scroll.IsVisible = true;
        Rebuild();
        Dispatcher.UIThread.Post(() => _status.Text = scan.ManifestNote ?? "", DispatcherPriority.Background);
    }

    private static string DescribeCounts(ScanResult scan)
    {
        var sweepable = scan.Sweeps.SelectMany(s => s.All).Distinct().ToList();
        return sweepable.Count == 0
            ? $"Nothing to clean up · {ConfigHubService.FormatSize(scan.TotalBytes)} in this instance"
            : $"{sweepable.Count:N0} file(s) worth a look · " + ConfigHubService.FormatSize(sweepable.Sum(r => r.Size));
    }

    private Border Card(string title, string? right, Control body, string? sub = null)
    {
        var h = new TextBlock { Text = title };
        h.Classes.Add("h3");
        var head = new DockPanel();
        if (right is { Length: > 0 })
        {
            var r = new TextBlock { Text = right, VerticalAlignment = VerticalAlignment.Center };
            r.Classes.Add("caption");
            DockPanel.SetDock(r, Dock.Right);
            head.Children.Add(r);
        }
        head.Children.Add(h);
        var stack = new StackPanel { Spacing = 8, Children = { head } };
        if (sub is { Length: > 0 })
        {
            var s = new TextBlock { Text = sub, TextWrapping = TextWrapping.Wrap };
            s.Classes.Add("muted");
            stack.Children.Add(s);
        }
        stack.Children.Add(body);
        var card = new Border { Child = stack, Padding = new Thickness(16) };
        card.Classes.Add("card");
        return card;
    }

    /// <summary>Rebuilds every card from the scan. The lists are small enough (row display is capped) that a full
    /// rebuild after each scan or duplicate pass is simpler than patching them.</summary>
    private void Rebuild()
    {
        var scan = _scan!;
        _boxes.Clear();
        _sweepLabels.Clear();
        _content.Children.Clear();

        // usage
        var usage = new StackPanel { Spacing = 6 };
        var biggest = scan.Usage.Count == 0 ? 1L : Math.Max(1L, scan.Usage[0].Bytes);
        foreach (var b in scan.Usage)
        {
            var name = new TextBlock { Text = b.Name, VerticalAlignment = VerticalAlignment.Center };
            var info = new TextBlock { Text = $"{ConfigHubService.FormatSize(b.Bytes)} · {b.Files:N0} file(s)", VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
            info.Classes.Add("caption");
            var fill = new Border { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Height = 6 };
            Dyn(fill, Border.BackgroundProperty, "AccentBrush");
            var track = new Border { CornerRadius = new CornerRadius(3), Height = 6, Child = fill };
            Dyn(track, Border.BackgroundProperty, "Surface3Brush");
            var pct = Math.Max(0.005, (double)b.Bytes / biggest);
            track.SizeChanged += (_, e) => fill.Width = Math.Max(2, e.NewSize.Width * pct);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*,170"), ColumnSpacing = 10 };
            Grid.SetColumn(track, 1);
            Grid.SetColumn(info, 2);
            track.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(name);
            row.Children.Add(track);
            row.Children.Add(info);
            usage.Children.Add(row);
        }
        _content.Children.Add(Card("Where the space went", ConfigHubService.FormatSize(scan.TotalBytes) + " in total", usage));

        // sweeps
        var sweepBody = new StackPanel { Spacing = 8 };
        if (_sweeps.Count == 0)
        {
            var none = new TextBlock { Text = "Nothing here looks like leftovers. Backups, logs, crash reports and stale sync files all came up empty." };
            none.Classes.Add("muted");
            sweepBody.Children.Add(none);
        }
        foreach (var s in _sweeps) sweepBody.Children.Add(BuildSweep(s));
        var sweepBytes = _sweeps.SelectMany(s => s.All).Distinct().Sum(r => r.Size);
        _content.Children.Add(Card("What can go",
            _sweeps.Count == 0 ? null : $"{ConfigHubService.FormatSize(sweepBytes)} across {_sweeps.Count} group(s)", sweepBody,
            "Nothing is ticked. Tick what you want gone, then press Delete Ticked Files."));

        // duplicates hint
        var dupBody = new TextBlock { Text = "Reads every byte of this instance (" + ConfigHubService.FormatSize(scan.TotalBytes) + ") and groups files with identical contents. Nothing is deleted or ticked by the scan.", TextWrapping = TextWrapping.Wrap };
        dupBody.Classes.Add("muted");
        _content.Children.Add(Card("Duplicates", null, dupBody));

        // backups
        var backBody = new StackPanel { Spacing = 6 };
        if (_backups.Count == 0)
        {
            var none = new TextBlock { Text = "No backups yet. One is made next to a file each time the launcher overwrites it for you.", TextWrapping = TextWrapping.Wrap };
            none.Classes.Add("muted");
            backBody.Children.Add(none);
        }
        foreach (var g in _backups) backBody.Children.Add(BuildBackupGroup(g));
        var backupBytes = _backups.SelectMany(g => g.All).Sum(r => r.Size);
        _content.Children.Add(Card("Backups", _backups.Count == 0 ? null
            : $"{_backups.Sum(g => g.All.Count):N0} backup(s) of {_backups.Count:N0} file(s) · " + ConfigHubService.FormatSize(backupBytes), backBody));
        UpdateSelection();
    }

    private static void StyleExpander(Expander exp)
    {
        Dyn(exp, Expander.BackgroundProperty, "Surface2Brush");
        foreach (var key in new[] { "ExpanderHeaderBackground", "ExpanderHeaderBackgroundPointerOver", "ExpanderHeaderBackgroundPressed", "ExpanderContentBackground" })
            exp.Resources[key] = Application.Current!.FindResource("Surface2Brush");
    }

    private Control BuildSweep(SweepSection s)
    {
        var all = new Button { Content = "Tick All" };
        all.Classes.Add("ghost");
        all.IsEnabled = _canWrite;
        ToolTip.SetTip(all, _canWrite ? "Tick every file in this group, including ones not listed" : _readOnlyReason);
        all.Click += (_, _) => SetSweep(s, true);
        var none = new Button { Content = "None" };
        none.Classes.Add("ghost");
        none.Click += (_, _) => SetSweep(s, false);
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        label.Classes.Add("caption");
        _sweepLabels[s] = label;
        label.Text = s.SelectionLabel;

        var summary = new TextBlock { Text = s.Summary, TextWrapping = TextWrapping.Wrap };
        summary.Classes.Add("muted");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { all, none, label } };
        var rows = new StackPanel { Spacing = 2, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var r in s.Rows) rows.Children.Add(BuildRow(r, false));
        if (s.MoreLabel.Length > 0)
        {
            var more = new TextBlock { Text = s.MoreLabel, Margin = new Thickness(26, 4, 0, 0) };
            more.Classes.Add("caption");
            rows.Children.Add(more);
        }
        var body = new StackPanel { Spacing = 6, Children = { summary, buttons, rows } };
        var size = new TextBlock { Text = s.SizeLabel, VerticalAlignment = VerticalAlignment.Center };
        size.Classes.Add("caption");
        var header = new DockPanel { Children = { new TextBlock { Text = $"{s.Title}  ·  {s.All.Count:N0} file(s)" }, } };
        var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = s.Title, FontWeight = FontWeight.SemiBold }, size } };
        _ = header;
        var exp = new Expander { Header = headerRow, Content = body, IsExpanded = s.IsExpanded, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        StyleExpander(exp);
        return exp;
    }

    private Control BuildBackupGroup(BackupGroup g)
    {
        var rows = new StackPanel { Spacing = 2 };
        foreach (var r in g.Rows) rows.Children.Add(BuildRow(r, true));
        var size = new TextBlock { Text = g.SizeLabel, VerticalAlignment = VerticalAlignment.Center };
        size.Classes.Add("caption");
        var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = g.Summary }, size } };
        var exp = new Expander { Header = headerRow, Content = rows, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        StyleExpander(exp);
        return exp;
    }

    private Control BuildRow(CleanupRow r, bool restorable)
    {
        var box = new CheckBox { IsChecked = r.IsChecked, IsEnabled = r.CanDelete, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(box, r.CheckHint);
        box.IsCheckedChanged += (_, _) => { if (!_bulkTicking) r.IsChecked = box.IsChecked == true; };
        if (!_boxes.TryGetValue(r, out var list)) _boxes[r] = list = new List<CheckBox>();
        list.Add(box);

        var path = new TextBlock { Text = r.DisplayPath, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var size = new TextBlock { Text = r.SizeLabel, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        size.Classes.Add("caption");
        DockPanel.SetDock(size, Dock.Right);
        var row = new DockPanel { Children = { size } };
        if (restorable && r.RestoreTarget is not null)
        {
            var restore = new Button { Content = "Restore", IsEnabled = _canWrite, Margin = new Thickness(8, 0, 0, 0) };
            restore.Classes.Add("ghost");
            ToolTip.SetTip(restore, r.RestoreHint);
            restore.Click += async (_, _) => await GuardAsync(() => RestoreAsync(r), "That backup could not be put back.");
            DockPanel.SetDock(restore, Dock.Right);
            row.Children.Insert(0, restore);
        }
        DockPanel.SetDock(box, Dock.Left);
        row.Children.Add(box);
        var text = new StackPanel { Children = { path } };
        if (r.Note.Length > 0)
        {
            var note = new TextBlock { Text = r.Note, TextTrimming = TextTrimming.CharacterEllipsis };
            note.Classes.Add("caption");
            text.Children.Add(note);
        }
        row.Children.Add(text);
        row.Margin = new Thickness(0, 1);
        ToolTip.SetTip(row, r.FullPath);
        return row;
    }

    private void OnRowChanged(CleanupRow row)
    {
        if (_bulkTicking) return;
        if (_boxes.TryGetValue(row, out var list))
            foreach (var b in list) if ((b.IsChecked == true) != row.IsChecked) b.IsChecked = row.IsChecked;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var chosen = _allRows.Where(r => r.IsChecked).ToList();
        _selection.Text = chosen.Count == 0 ? "" : $"{chosen.Count:N0} file(s) ticked · {ConfigHubService.FormatSize(chosen.Sum(r => r.Size))}";
        _delete.IsEnabled = _canWrite && chosen.Count > 0 && !_busy;
        foreach (var (s, label) in _sweepLabels) label.Text = s.SelectionLabel;
    }

    private void SetSweep(SweepSection s, bool value)
    {
        if (value && !_canWrite) return;
        _bulkTicking = true;
        try
        {
            foreach (var row in s.All)
            {
                row.IsChecked = value;
                if (_boxes.TryGetValue(row, out var list)) foreach (var b in list) b.IsChecked = row.IsChecked;
            }
        }
        finally { _bulkTicking = false; }
        UpdateSelection();
    }

    // ── duplicates ───────────────────────────────────────────────────────────

    private async Task OnFindDuplicatesAsync()
    {
        if (_busy || _scan is null) return;
        if (!await MainWindow.Current.ConfirmAsync("Find Duplicate Files",
                $"This reads every file in {_pack.Name} ({ConfigHubService.FormatSize(_instanceBytes)}) to compare their contents. It changes nothing and can be stopped at any point.\n\nOn a large modpack it takes a minute or two.",
                "Scan", "Cancel"))
            return;
        _busy = true;
        _workCts?.Cancel();
        _workCts = new CancellationTokenSource();
        var ct = _workCts.Token;
        Begin("Reading every file to compare their contents.");
        try
        {
            var existing = _sweeps.FirstOrDefault(s => s.IsDuplicates);
            if (existing is not null)
            {
                foreach (var row in existing.All) { row.Changed -= OnRowChanged; _allRows.Remove(row); }
                _sweeps.Remove(existing);
            }
            var gameDir = _gameDir;
            var canWrite = _canWrite;
            var reason = _readOnlyReason;
            var exclude = new HashSet<string>(_allRows.Select(r => r.FullPath), StringComparer.OrdinalIgnoreCase);
            var section = await Task.Run(() => FindDuplicates(gameDir, exclude, canWrite, reason, Progress, ct), ct);
            if (ct.IsCancellationRequested) return;
            if (section is not null)
            {
                section.IsExpanded = true;
                _sweeps.Add(section);
                foreach (var row in section.All) { _allRows.Add(row); row.Changed += OnRowChanged; }
            }
            Rebuild();
            _status.Text = section?.Summary ?? "No two files in this instance have identical contents.";
        }
        finally { _busy = false; End(); }
    }

    private static SweepSection? FindDuplicates(string gameDir, HashSet<string> exclude, bool canWrite, string reason, Action<string> progress, CancellationToken ct)
    {
        var files = new List<Stat>();
        Walk(gameDir, gameDir, files, ct);
        var candidates = files.Where(f => f.Length > 0).GroupBy(f => f.Length).Where(g => g.Count() > 1).ToList();
        var rows = new List<CleanupRow>();
        var groups = 0;
        long wasted = 0;
        var done = 0;
        foreach (var sameLength in candidates)
        {
            ct.ThrowIfCancellationRequested();
            done++;
            progress($"Comparing {done:N0} of {candidates.Count:N0} size group(s)...");
            foreach (var byHash in sameLength.GroupBy(f => ConfigHubService.HashOrNull(f.FullPath)))
            {
                if (byHash.Key is null) continue;
                var copies = byHash.OrderBy(f => f.RelativeToRoot.Length).ThenBy(f => f.RelativeToRoot, StringComparer.Ordinal).ToList();
                if (copies.Count < 2) continue;
                var keeper = copies[0];
                // Never offer the first copy, so "tick all" can't delete every copy of a file.
                var extras = copies.Skip(1).Where(c => !exclude.Contains(c.FullPath)).ToList();
                if (extras.Count == 0) continue;
                groups++;
                foreach (var copy in extras)
                {
                    wasted += copy.Length;
                    rows.Add(new CleanupRow(copy.RelativeToRoot, copy.FullPath, copy.Length, "Identical to " + keeper.RelativeToRoot, canWrite, reason));
                }
            }
        }
        if (rows.Count == 0) return null;
        return new SweepSection($"Duplicate files ({groups:N0} group(s))",
            $"{rows.Count:N0} extra copy(s) of {groups:N0} file(s), {ConfigHubService.FormatSize(wasted)} in all. One copy of each is kept and is never listed here.", rows)
        { IsDuplicates = true };
    }

    // ── restore ──────────────────────────────────────────────────────────────

    private async Task RestoreAsync(CleanupRow row)
    {
        if (row.RestoreTarget is not { Length: > 0 } target || !_canWrite) return;
        var exists = File.Exists(target);
        if (!await MainWindow.Current.ConfirmAsync("Restore This Backup",
                $"Put {row.RestoreLabel} back from this backup?\n\n{row.Note}\n\n"
                + (exists ? $"The file as it stands now is copied to {row.RestoreLabel}.bak-<timestamp> first, so this is reversible." : "There is no file at that path right now, so nothing is replaced."),
                "Restore", "Cancel"))
            return;
        var source = row.FullPath;
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(target)) File.Copy(target, $"{target}.bak-{TimeFormat.StampNow()}", overwrite: true);
            File.Copy(source, target, overwrite: true);
        });
        ConfigHubService.Invalidate(_pack.Id);
        AppLog.Log("files", $"Restored {row.RestoreLabel} in {_pack.Name} from {row.DisplayPath}.");
        var restored = row.RestoreLabel;
        await LoadAsync();
        _status.Text = $"Restored {restored}. The version it replaced was backed up first.";
    }

    // ── delete ───────────────────────────────────────────────────────────────

    private async Task OnDeleteCheckedAsync()
    {
        if (_busy || !_canWrite) return;
        var chosen = _allRows.Where(r => r.IsChecked).ToList();
        if (chosen.Count == 0) return;
        var bytes = chosen.Sum(r => r.Size);
        var stamp = TimeFormat.StampNow();
        var named = string.Join("\n", chosen.Take(12).Select(r => "  " + r.DisplayPath));
        if (chosen.Count > 12) named += $"\n  ...and {chosen.Count - 12:N0} more";
        if (!await MainWindow.Current.ConfirmAsync("Move These Files Out of the Instance",
                $"{chosen.Count:N0} file(s), {ConfigHubService.FormatSize(bytes)}:\n\n{named}\n\nThey are moved to .trash/{stamp}/ inside the instance folder, keeping their paths, so you can drag them back. Nothing in .trash is ever launched, mirrored to a server or uploaded.",
                "Move to Trash", "Cancel", danger: true))
            return;

        _busy = true;
        _workCts?.Cancel();
        _workCts = new CancellationTokenSource();
        var ct = _workCts.Token;
        Begin("Moving files to the instance's trash folder.");
        try
        {
            var trashDir = Path.Combine(_packRoot, ".trash", stamp);
            var packRoot = _packRoot;
            var paths = chosen.Select(r => r.FullPath).ToList();
            var (moved, failed) = await Task.Run(() => MoveToTrash(packRoot, trashDir, paths, Progress, ct), ct);
            AppLog.Log("files", $"Moved {moved} file(s) from {_pack.Name} into .trash/{stamp}" + (failed.Count > 0 ? $"; {failed.Count} could not be moved" : "") + ".");
            foreach (var line in failed.Take(20)) AppLog.Log("files", "  " + line);
            ConfigHubService.Invalidate(_pack.Id);
            _busy = false;
            await LoadAsync();
            _status.Text = failed.Count == 0
                ? $"Moved {moved:N0} file(s) to .trash/{stamp}."
                : $"Moved {moved:N0} file(s) to .trash/{stamp}. {failed.Count:N0} could not be moved - they are most likely open in the running game. The details are in the launcher log.";
        }
        finally { _busy = false; End(); }
    }

    private static (int Moved, List<string> Failed) MoveToTrash(string packRoot, string trashDir, List<string> paths, Action<string> progress, CancellationToken ct)
    {
        var moved = 0;
        var failed = new List<string>();
        var index = 0;
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            index++;
            var rel = Path.GetRelativePath(packRoot, path);
            progress($"Moving {index:N0} of {paths.Count:N0}: {rel}");
            try
            {
                if (!File.Exists(path)) continue;
                var dest = Path.Combine(trashDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(path, dest, overwrite: true);
                moved++;
            }
            catch (Exception ex) { failed.Add($"{rel}: {ex.Message}"); }
        }
        return (moved, failed);
    }

    private void OnOpenFolder()
    {
        try
        {
            var root = _packRoot.Length > 0 ? _packRoot : App.State.Packs.PackRoot(_pack.Id);
            Directory.CreateDirectory(root);
            if (!SafeLaunch.OpenFolder(root)) _status.Text = "The instance folder could not be opened. The details are in the launcher log.";
        }
        catch (Exception ex)
        {
            AppLog.LogError("files", ex);
            _status.Text = "The instance folder could not be opened. The details are in the launcher log.";
        }
    }

    // ── rows ─────────────────────────────────────────────────────────────────

    private sealed class CleanupRow(string relativePath, string fullPath, long size, string note, bool canDelete, string readOnlyReason)
    {
        private bool _checked;
        public string DisplayPath { get; } = relativePath;
        public string FullPath { get; } = fullPath;
        public long Size { get; } = size;
        public string SizeLabel { get; } = ConfigHubService.FormatSize(size);
        public string Note { get; } = note;
        public bool CanDelete { get; } = canDelete;
        public string CheckHint { get; } = canDelete ? "Include this file when you press Delete" : readOnlyReason;
        public string? RestoreTarget { get; init; }
        public string RestoreLabel { get; init; } = "";
        public string RestoreHint { get; init; } = "";
        public event Action<CleanupRow>? Changed;
        public bool IsChecked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                if (value && !CanDelete) return;
                _checked = value;
                Changed?.Invoke(this);
            }
        }
    }

    private sealed class SweepSection
    {
        public SweepSection(string title, string summary, List<CleanupRow> all)
        {
            Title = title;
            Summary = summary;
            All = all;
            Rows = all.Take(RowDisplayCap).ToList();
            SizeLabel = ConfigHubService.FormatSize(all.Sum(r => r.Size));
            MoreLabel = all.Count > RowDisplayCap ? $"...and {all.Count - RowDisplayCap:N0} more, not listed. Tick All includes them." : "";
        }
        public string Title { get; }
        public string Summary { get; }
        public string SizeLabel { get; }
        public List<CleanupRow> All { get; }
        public List<CleanupRow> Rows { get; }
        public string MoreLabel { get; }
        public bool IsDuplicates { get; init; }
        public bool IsExpanded { get; set; }
        public string SelectionLabel
        {
            get
            {
                var ticked = All.Count(r => r.IsChecked);
                return ticked == 0 ? $"{All.Count:N0} file(s), none ticked"
                    : $"{ticked:N0} of {All.Count:N0} ticked · " + ConfigHubService.FormatSize(All.Where(r => r.IsChecked).Sum(r => r.Size));
            }
        }
    }

    private sealed class BackupGroup(string relativePath, string originalFullPath, List<CleanupRow> rows)
    {
        public string RelativePath { get; } = relativePath;
        public string OriginalFullPath { get; } = originalFullPath;
        public List<CleanupRow> All { get; } = rows;
        public List<CleanupRow> Rows { get; } = rows;
        public string SizeLabel { get; } = ConfigHubService.FormatSize(rows.Sum(r => r.Size));
        public string Summary { get; } = rows.Count == 1 ? relativePath + " · 1 backup" : $"{relativePath} · {rows.Count:N0} backups";
    }
}
