using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using Entry = CloudLauncher.Services.ConfigHubService.Entry;

namespace CloudLauncher.Views;

/// <summary>
/// The Compare tab of the file-management page: how this instance differs from another one for a chosen part
/// of the tree, with a line diff and a way to copy either side over the other. The verdict is the
/// length-then-hash rule, the diff is ConfigCompareCard (floating, opened from the detail pane), and copies go
/// through ConfigCopyCard and ConfigHubService.Copy, which keep the .bak-timestamp backup and the shared-instance
/// warning. The scope picker exists because comparing two whole modpacks can mean stat-ing 60,000 files.
/// </summary>
public sealed class FileComparePanel : UserControl
{
    private readonly PackDetail _pack;
    private readonly bool _canWriteHere;
    private readonly string _readOnlyHere;

    private List<CompareRow> _all = new();
    private List<PackSummary> _packs = new();
    private PackSummary? _other;
    private ScopeItem _scope = ScopeItem.All[0];
    private CompareState? _stateFilter;
    private string _filter = "";
    private CancellationTokenSource? _workCts;
    private bool _busy, _filling, _loadedOnce;

    private readonly ComboBox _otherBox = new() { MinWidth = 200 };
    private readonly ComboBox _scopeBox = new() { MinWidth = 170 };
    private readonly TextBox _search = new() { Watermark = "Filter paths...", MinWidth = 200 };
    private readonly Button _refresh = new() { Content = "Refresh" };
    private readonly StackPanel _chipStrip = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBlock _sub = new();
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple, Background = Brushes.Transparent };
    private readonly Button _copyTo = new();
    private readonly Button _copyFrom = new();
    private readonly Button _stop = new() { Content = "Stop", IsVisible = false };
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, IsVisible = false, Height = 3 };
    private readonly TextBlock _status = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _stateBox = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 460, Spacing = 8, IsVisible = false };
    private readonly TextBlock _stateTitle = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _stateBody = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly Button _stateRetry = new() { Content = "Try Again", HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false };
    private readonly TextBlock _detailTitle = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detailBody = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _showDiff = new() { Content = "Show Diff", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
    private CompareRow? _diffRow;

    public FileComparePanel(PackDetail pack)
    {
        _pack = pack;
        _canWriteHere = App.State.OwnsPack(pack.Id, pack.OwnerId) || pack.EffectivePermissions.HasFlag(PackPermissions.UploadShared);
        _readOnlyHere = "You have read-only access to " + pack.Name + ", so the launcher will not write files into it.";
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
        _scopeBox.ItemsSource = ScopeItem.All;
        _scopeBox.SelectedIndex = 0;
        _scopeBox.ItemTemplate = new FuncDataTemplate<ScopeItem>((s, _) => new TextBlock { Text = s?.Label ?? "" });
        _otherBox.ItemTemplate = new FuncDataTemplate<SideItem>((s, _) => new TextBlock { Text = s?.Label ?? "" });
        ToolTip.SetTip(_otherBox, "The instance to compare this one with");
        ToolTip.SetTip(_scopeBox, "Which part of the tree to compare. Narrow scopes are much faster.");
        _otherBox.SelectionChanged += (_, _) =>
        {
            if (_filling || _otherBox.SelectedItem is not SideItem item) return;
            _other = item.Pack;
            _ = CompareAsync();
        };
        _scopeBox.SelectionChanged += (_, _) =>
        {
            if (_filling || _scopeBox.SelectedItem is not ScopeItem s) return;
            _scope = s;
            _ = CompareAsync();
        };
        _search.TextChanged += (_, _) => { _filter = _search.Text ?? ""; ApplyFilter(); };
        _refresh.Click += (_, _) => _ = LoadAsync();
        _stop.Click += (_, _) => _workCts?.Cancel();
        _stateRetry.Click += (_, _) => _ = LoadAsync();
        _copyTo.Classes.Add("primary");
        _copyTo.Click += (_, _) => OnCopyToOther();
        _copyFrom.Click += (_, _) => OnCopyFromOther();
        _showDiff.Click += async (_, _) => await GuardAsync(ShowDiffAsync);
        _sub.Classes.Add("muted");
        _status.Classes.Add("caption");

        var label = new TextBlock { Text = "Compare with", VerticalAlignment = VerticalAlignment.Center };
        label.Classes.Add("muted");
        var inLabel = new TextBlock { Text = "in", VerticalAlignment = VerticalAlignment.Center };
        inLabel.Classes.Add("muted");
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(14, 12, 14, 6), Children = { label, _otherBox, inLabel, _scopeBox, _search, _refresh } };

        var chipHost = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Margin = new Thickness(14, 0, 14, 4), Content = _chipStrip };
        _sub.Margin = new Thickness(14, 0, 14, 6);

        _list.ItemTemplate = new FuncDataTemplate<CompareRow>((row, _) => row is null ? new Control() : BuildRow(row));
        _list.SelectionChanged += (_, _) => OnFileSelected();

        _stateTitle.Classes.Add("h3");
        _stateBody.Classes.Add("muted");
        _stateBox.Children.Add(_stateTitle);
        _stateBox.Children.Add(_stateBody);
        _stateBox.Children.Add(_stateRetry);
        var listHost = new Grid { Children = { _list, _stateBox } };

        _detailTitle.Classes.Add("h3");
        _detailBody.Classes.Add("muted");
        var detail = new Border { Padding = new Thickness(16), Child = new StackPanel { Children = { _detailTitle, _detailBody, _showDiff } } };
        detail.Classes.Add("card");
        detail.Margin = new Thickness(8, 0, 14, 0);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,360") };
        Grid.SetColumn(detail, 1);
        var listCard = new Border { Child = listHost, Margin = new Thickness(14, 0, 0, 0) };
        listCard.Classes.Add("card");
        body.Children.Add(listCard);
        body.Children.Add(detail);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _stop, _copyFrom, _copyTo } };
        DockPanel.SetDock(buttons, Dock.Right);
        var statusBar = new DockPanel { Margin = new Thickness(14, 8, 14, 10), Children = { buttons, _status } };

        var head = new StackPanel { Children = { top, chipHost, _sub } };
        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        DockPanel.SetDock(_bar, Dock.Bottom);
        root.Children.Add(head);
        root.Children.Add(statusBar);
        root.Children.Add(_bar);
        root.Children.Add(body);
        Content = root;
        ShowDetail("Pick a file to see what changed", "Text files open as a line-by-line diff. Anything else is compared by size and contents only.");
        UpdateCopyButtons();
    }

    private static Control BuildRow(CompareRow row)
    {
        // The WPF colours: only "differs" and "same" are filled (warning, success); the rest stay plain pills.
        var badge = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        var filled = row.State is CompareState.Differs or CompareState.Same;
        Dyn(badge, Border.BackgroundProperty, row.State == CompareState.Differs ? "WarningBrush" : row.State == CompareState.Same ? "SuccessBrush" : "Surface3Brush");
        var text = new TextBlock { Text = row.StateLabel, FontSize = 10, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        if (filled) text.Foreground = Brushes.White; else Dyn(text, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        badge.Child = text;

        var name = new TextBlock { Text = row.FileName, TextTrimming = TextTrimming.CharacterEllipsis };
        var folder = new TextBlock { Text = row.FolderLabel, TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = InstancePage.MonoFont, FontSize = 10 };
        folder.Classes.Add("caption");
        var size = new TextBlock { Text = row.SizeLabel };
        size.Classes.Add("caption");
        DockPanel.SetDock(badge, Dock.Right);
        return new DockPanel { Margin = new Thickness(2, 3), Children = { badge, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, folder, size } } } };
    }

    private void OnKeys(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5) { _ = LoadAsync(); e.Handled = true; }
        else if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control) { _search.Focus(); e.Handled = true; }
    }

    private async Task GuardAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            AppLog.LogError("files", ex);
            ShowState("Something went wrong", "That could not be finished. The error is in the launcher log.", false);
        }
    }

    // ── state ────────────────────────────────────────────────────────────────

    private void Begin(string line)
    {
        _stateBox.IsVisible = false;
        _bar.IsVisible = true;
        _stop.IsVisible = true;
        _status.Text = line;
        _refresh.IsEnabled = _otherBox.IsEnabled = _scopeBox.IsEnabled = false;
    }

    private void End()
    {
        _bar.IsVisible = false;
        _stop.IsVisible = false;
        _refresh.IsEnabled = _otherBox.IsEnabled = _scopeBox.IsEnabled = true;
    }

    private void ShowState(string title, string body, bool retry)
    {
        End();
        _list.IsVisible = false;
        _stateTitle.Text = title;
        _stateBody.Text = body;
        _stateRetry.IsVisible = retry;
        _stateBox.IsVisible = true;
        _status.Text = "";
    }

    private void Progress(string line) => Dispatcher.UIThread.Post(() => { if (_bar.IsVisible) _status.Text = line; });

    // ── loading ──────────────────────────────────────────────────────────────

    private async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        Begin("Listing your instances.");
        try
        {
            _packs = (await App.State.Api.ListPacksAsync())
                .Where(p => !App.State.Settings.IsPackHidden(p.Id))
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            _busy = false;
            if (Connectivity.DescribeTransportFailure(ex, CancellationToken.None) is { } why)
                ShowState("Could not list your instances", $"The server is not answering ({why}), so the launcher does not know which other instances you have. The files themselves are on this PC and unaffected.", true);
            else
            {
                AppLog.LogError("files", ex);
                ShowState("Could not compare these instances", "Your instance list could not be read.", true);
            }
            return;
        }

        var others = _packs.Where(p => p.Id != _pack.Id).ToList();
        _filling = true;
        _otherBox.ItemsSource = others.Select(p => new SideItem(p, p.Name)).ToList();
        _otherBox.SelectedIndex = others.Count == 0 ? -1 : 0;
        _filling = false;
        _busy = false;

        if (others.Count == 0)
        {
            _other = null;
            _all = new List<CompareRow>();
            _list.ItemsSource = null;
            _chipStrip.Children.Clear();
            ShowState("Only one instance", "There is nothing to compare " + _pack.Name + " against yet. Create or download a second instance and this tab will line the two of them up.", false);
            UpdateCopyButtons();
            return;
        }
        _other = others[0];
        await CompareAsync();
    }

    private async Task CompareAsync()
    {
        if (_other is not { } other || _busy) return;
        _busy = true;
        _workCts?.Cancel();
        _workCts = new CancellationTokenSource();
        var ct = _workCts.Token;
        _list.IsVisible = true;
        ShowDetail("Pick a file to see what changed", "Text files open as a line-by-line diff. Anything else is compared by size and contents only.");
        Begin($"Comparing {_pack.Name} with {other.Name}.");
        try
        {
            string hereDir, thereDir;
            try
            {
                hereDir = App.State.Packs.GameDir(_pack.Id);
                thereDir = App.State.Packs.GameDir(other.Id);
            }
            catch (Exception ex)
            {
                AppLog.LogError("files", ex);
                _busy = false;
                ShowState("Could not compare these instances", "One of the two instance folders could not be found.", true);
                return;
            }
            var scope = _scope;
            var rows = await Task.Run(() => Compare(hereDir, thereDir, scope, Progress, ct), ct);
            if (ct.IsCancellationRequested) return;
            _all = rows;
            RebuildChips();
            _busy = false;
            End();
            ApplyFilter();
        }
        catch (OperationCanceledException)
        {
            _busy = false;
            End();
            _status.Text = "Comparison stopped.";
        }
        catch (Exception ex)
        {
            AppLog.LogError("files", ex);
            _busy = false;
            ShowState("Could not compare these instances", "These two instances could not be compared. The error is in the launcher log.", true);
        }
        finally
        {
            _busy = false;
            UpdateCopyButtons();
        }
    }

    private static List<CompareRow> Compare(string hereDir, string thereDir, ScopeItem scope, Action<string> progress, CancellationToken ct)
    {
        progress("Listing both instances...");
        var here = Index(hereDir, scope, ct);
        var there = Index(thereDir, scope, ct);
        var paths = new HashSet<string>(here.Keys, StringComparer.OrdinalIgnoreCase);
        paths.UnionWith(there.Keys);

        var rows = new List<CompareRow>(paths.Count);
        var done = 0;
        foreach (var rel in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (++done % 500 == 0) progress($"Compared {done:N0} of {paths.Count:N0} path(s)...");
            here.TryGetValue(rel, out var a);
            there.TryGetValue(rel, out var b);
            if (a is null && b is null) continue;
            if (b is null) { rows.Add(new CompareRow(rel, a, null, CompareState.OnlyHere)); continue; }
            if (a is null) { rows.Add(new CompareRow(rel, null, b, CompareState.OnlyThere)); continue; }
            if (a.Length != b.Length) { rows.Add(new CompareRow(rel, a, b, CompareState.Differs)); continue; }
            if (a.Length > ConfigHubService.MaxInspectBytes) { rows.Add(new CompareRow(rel, a, b, CompareState.NotRead)); continue; }
            var ha = ConfigHubService.HashOrNull(a.FullPath);
            var hb = ha is null ? null : ConfigHubService.HashOrNull(b.FullPath);
            // An unreadable file is "not read", never "the same".
            var state = ha is null || hb is null ? CompareState.NotRead : ha == hb ? CompareState.Same : CompareState.Differs;
            rows.Add(new CompareRow(rel, a, b, state));
        }
        return rows.OrderBy(r => r.SortRank).ThenBy(r => r.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static Dictionary<string, SideFile> Index(string gameDir, ScopeItem scope, CancellationToken ct)
    {
        var map = new Dictionary<string, SideFile>(StringComparer.OrdinalIgnoreCase);
        var root = scope.Prefix.Length == 0 ? gameDir : Path.Combine(gameDir, scope.Prefix.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(root)) return map;
        foreach (var rel in App.State.Packs.ListRelativeFiles(root))
        {
            ct.ThrowIfCancellationRequested();
            var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            FileInfo info;
            try { info = new FileInfo(full); if (!info.Exists) continue; }
            catch { continue; }
            map[scope.Prefix.Length == 0 ? rel : scope.Prefix + rel] = new SideFile(full, info.Length, info.LastWriteTimeUtc);
        }
        return map;
    }

    // ── chips and filtering ──────────────────────────────────────────────────

    private void RebuildChips()
    {
        _chipStrip.Children.Clear();
        var other = _other?.Name ?? "the other instance";
        AddChip(null, "All", _all.Count, "Every path either instance has in this scope.");
        AddIf(CompareState.Differs, "Differs", "Both instances have this file and their contents are not the same.");
        AddIf(CompareState.OnlyHere, "Only here", $"{_pack.Name} has this file and {other} does not.");
        AddIf(CompareState.OnlyThere, "Only there", $"{other} has this file and {_pack.Name} does not.");
        AddIf(CompareState.Same, "Same", "Byte-for-byte identical in both instances.");
        AddIf(CompareState.NotRead, "Not read", "Same size on both sides, but too large to read or locked by a running game, so the launcher will not claim they match.");

        void AddIf(CompareState s, string label, string hint)
        {
            var count = _all.Count(r => r.State == s);
            if (count > 0) AddChip(s, label, count, hint);
        }
    }

    private void AddChip(CompareState? state, string label, int count, string hint)
    {
        var selected = _stateFilter == state;
        var text = new TextBlock { Text = $"{label}  {count:N0}", FontSize = 12 };
        var chip = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(11, 4), BorderThickness = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand), Child = text };
        Dyn(chip, Border.BackgroundProperty, selected ? "AccentSoftBrush" : "Surface2Brush");
        Dyn(chip, Border.BorderBrushProperty, selected ? "AccentBrush" : "BorderSubtleBrush");
        Dyn(text, TextBlock.ForegroundProperty, selected ? "AccentTextBrush" : "TextSecondaryBrush");
        ToolTip.SetTip(chip, hint);
        chip.PointerReleased += (_, _) =>
        {
            _stateFilter = state;
            RebuildChips();
            ApplyFilter();
        };
        _chipStrip.Children.Add(chip);
    }

    private void ApplyFilter()
    {
        if (_busy) return;
        var query = _filter.Trim();
        var shown = _all.Where(r => (_stateFilter is null || r.State == _stateFilter)
            && (query.Length == 0 || r.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
        _list.ItemsSource = shown;
        _list.IsVisible = shown.Count > 0;
        _stateBox.IsVisible = shown.Count == 0;
        _stateRetry.IsVisible = false;
        if (shown.Count == 0)
        {
            var filtered = _all.Count > 0;
            _stateTitle.Text = filtered ? "Nothing matched" : "Nothing to compare";
            _stateBody.Text = filtered
                ? "Every path is still there - the filter or the verdict chip is hiding them."
                : "Neither instance has any file in this part of the tree. Pick a wider scope.";
        }
        var differs = _all.Count(r => r.State == CompareState.Differs);
        var oneSided = _all.Count(r => r.State is CompareState.OnlyHere or CompareState.OnlyThere);
        var unread = _all.Count(r => r.State == CompareState.NotRead);
        // "Nothing differs" only when every path matched; one-sided and unread paths are still differences.
        _sub.Text = _other is null ? ""
            : differs == 0 && oneSided == 0 && unread == 0 ? $"Nothing differs between {_pack.Name} and {_other.Name} in {_scope.Label.ToLowerInvariant()}."
            : string.Join(" · ", new[]
            {
                differs > 0 ? $"{differs:N0} file(s) differ" : null,
                oneSided > 0 ? $"{oneSided:N0} only on one side" : null,
                unread > 0 ? $"{unread:N0} not read" : null
            }.Where(s => s is not null)) + $" · {_pack.Name} vs {_other.Name} in {_scope.Label.ToLowerInvariant()}.";
        _status.Text = shown.Count == _all.Count ? $"{_all.Count:N0} path(s)" : $"{shown.Count:N0} of {_all.Count:N0} path(s)";
        UpdateCopyButtons();
    }

    // ── detail ───────────────────────────────────────────────────────────────

    private void ShowDetail(string title, string body, CompareRow? diff = null)
    {
        _detailTitle.Text = title;
        _detailBody.Text = body;
        _diffRow = diff;
        _showDiff.IsVisible = diff is not null;
    }

    private List<CompareRow> Selected() => _list.SelectedItems?.OfType<CompareRow>().ToList() ?? new();

    private void OnFileSelected()
    {
        UpdateCopyButtons();
        var selected = Selected();
        if (selected.Count == 0)
        {
            ShowDetail("Pick a file to see what changed", "Text files open as a line-by-line diff. Anything else is compared by size and contents only.");
            return;
        }
        if (selected.Count > 1)
        {
            var bytes = selected.Sum(r => r.Here?.Length ?? r.There?.Length ?? 0);
            ShowDetail($"{selected.Count:N0} files selected", $"{ConfigHubService.FormatSize(bytes)} in all. Use the copy buttons below to move the whole selection in one direction; pick a single file to see its diff.");
            return;
        }
        ShowFor(selected[0]);
    }

    private void ShowFor(CompareRow row)
    {
        if (_other is not { } other) return;
        if (row.Here is null || row.There is null)
        {
            var side = row.Here is not null ? _pack.Name : other.Name;
            var missing = row.Here is not null ? other.Name : _pack.Name;
            var file = row.Here ?? row.There!;
            ShowDetail($"Only in {side}", $"{row.RelativePath}\n\n{ConfigHubService.FormatSize(file.Length)}, last written {ConfigHubService.FormatAge(file.ModifiedUtc)}. {missing} has no file at that path, so there is nothing to diff against - copy it across to make them match.");
            return;
        }
        if (row.State == CompareState.Same)
        {
            ShowDetail("These files are identical", $"{row.RelativePath}\n\nBoth instances hold exactly the same {ConfigHubService.FormatSize(row.Here.Length)}.");
            return;
        }
        if (!TextFileService.LooksEditable(row.Here.FullPath))
        {
            ShowDetail(row.State == CompareState.NotRead ? "Same size, not read" : "Not a text file",
                $"{row.RelativePath}\n\n{_pack.Name}: {ConfigHubService.FormatSize(row.Here.Length)}, {other.Name}: {ConfigHubService.FormatSize(row.There.Length)}. "
                + (row.State == CompareState.NotRead
                    ? "The two copies are the same size but too large to read, so the launcher will not claim they match."
                    : "A jar, image or world file has no line-by-line diff; the sizes above are the whole comparison."));
            return;
        }
        if (row.Here.Length > TextFileService.MaxEditableBytes || row.There.Length > TextFileService.MaxEditableBytes)
        {
            ShowDetail("Too large to diff", $"{row.RelativePath}\n\nOne of the two copies is over {ConfigHubService.FormatSize(TextFileService.MaxEditableBytes)}, which is the launcher's ceiling for reading a text file into memory.");
            return;
        }
        ShowDetail("These files differ", $"{row.RelativePath}\n\n{_pack.Name}: {ConfigHubService.FormatSize(row.Here.Length)}, {other.Name}: {ConfigHubService.FormatSize(row.There.Length)}.", row);
    }

    private static Entry EntryFor(Guid packId, string packName, string rel, SideFile file) =>
        new(packId, packName, rel, file.FullPath, file.Length, file.ModifiedUtc, ConfigHubService.FileKind.Config);

    private async Task ShowDiffAsync()
    {
        if (_diffRow is not { Here: { } here, There: { } there } row || _other is not { } other) return;
        var left = EntryFor(_pack.Id, _pack.Name, row.RelativePath, here);
        var right = EntryFor(other.Id, other.Name, row.RelativePath, there);
        var card = new ConfigCompareCard([left, right], left, right);
        await MainWindow.Current.ShowCardAsync(card, card.Completion, card.Close);
        if (card.CopiedSomething) await CompareAsync();
    }

    // ── copying ──────────────────────────────────────────────────────────────

    private void UpdateCopyButtons()
    {
        var selected = Selected();
        var other = _other;
        var canWriteThere = other is not null && (App.State.OwnsPack(other.Id, other.OwnerId) || other.EffectivePermissions.HasFlag(PackPermissions.UploadShared));
        var toCount = selected.Count(r => r.Here is not null);
        var fromCount = selected.Count(r => r.There is not null);
        _copyTo.Content = other is null ? "Copy to..." : toCount switch { 0 => $"Copy to {other.Name}", 1 => $"Copy 1 file to {other.Name}", _ => $"Copy {toCount:N0} files to {other.Name}" };
        _copyFrom.Content = other is null ? "Copy from..." : fromCount switch { 0 => $"Copy from {other.Name}", 1 => $"Copy 1 file from {other.Name}", _ => $"Copy {fromCount:N0} files from {other.Name}" };
        _copyTo.IsEnabled = !_busy && toCount > 0 && canWriteThere;
        _copyFrom.IsEnabled = !_busy && fromCount > 0 && _canWriteHere;
        ToolTip.SetTip(_copyTo, other is null ? "There is no other instance to copy into."
            : canWriteThere ? $"Replace {other.Name}'s copy of the selected files with this instance's. Anything replaced is backed up first."
            : $"You have read-only access to {other.Name}, so the launcher will not write files into it.");
        ToolTip.SetTip(_copyFrom, other is null ? "There is no other instance to copy from."
            : _canWriteHere ? $"Replace this instance's copy of the selected files with {other.Name}'s. Anything replaced is backed up first."
            : _readOnlyHere);
    }

    private void OnCopyToOther()
    {
        if (_other is not { } other) return;
        var paths = Selected().Where(r => r.Here is not null).Select(r => r.RelativePath).ToList();
        _ = GuardAsync(() => CopyAsync(_pack.Name, App.State.Packs.GameDir(_pack.Id), other, paths));
    }

    private void OnCopyFromOther()
    {
        if (_other is not { } other) return;
        if (_packs.FirstOrDefault(p => p.Id == _pack.Id) is not { } me) return;
        var paths = Selected().Where(r => r.There is not null).Select(r => r.RelativePath).ToList();
        _ = GuardAsync(() => CopyAsync(other.Name, App.State.Packs.GameDir(other.Id), me, paths));
    }

    private async Task CopyAsync(string sourceName, string sourceGameDir, PackSummary target, List<string> paths)
    {
        if (paths.Count == 0 || _busy) return;
        try
        {
            var card = new ConfigCopyCard(sourceName, paths, [target]);
            await MainWindow.Current.ShowCardAsync(card, card.Completion, card.Close);
            if (card.ChosenTargets is not { Count: > 0 }) return;

            var preview = card.Preview;
            var overwriting = preview?.Items.Count(i => i.Exists) ?? 0;
            var shared = preview?.SharedPacks ?? [];
            var message =
                $"Copy {paths.Count:N0} file(s) from {sourceName} into {target.Name}.\n\n" +
                (overwriting > 0 ? $"{overwriting:N0} existing file(s) will be replaced. Each one is backed up next to itself as .bak-<timestamp> first.\n\n" : "Nothing existing will be replaced.\n\n") +
                (shared.Count > 0 ? $"Careful: {target.Name} is shared and its rules mark these paths as Shared, so the change will travel to everyone else on that pack the next time they sync.\n\n" : "") +
                "Continue?";
            if (!await MainWindow.Current.ConfirmAsync("Copy Between Instances", message, "Copy", "Cancel", danger: shared.Count > 0)) return;

            _busy = true;
            _workCts?.Cancel();
            _workCts = new CancellationTokenSource();
            var ct = _workCts.Token;
            Begin("Copying files between the two instances.");
            var progress = new Progress<string>(what => Progress("Copying " + what));
            var result = await Task.Run(() => ConfigHubService.Copy(sourceGameDir, paths, [target], App.State.Packs, progress, ct), ct);
            AppLog.Log("files", $"Copied {result.Copied} file(s) from {sourceName} into {target.Name}"
                + (result.BackedUp > 0 ? $"; {result.BackedUp} replaced file(s) backed up" : "")
                + (result.Failures.Count > 0 ? $"; {result.Failures.Count} failed" : "") + ".");
            foreach (var line in result.Failures.Take(20)) AppLog.Log("files", "  " + line);
            _busy = false;
            await CompareAsync();
            _status.Text = $"Copied {result.Copied:N0} file(s) into {target.Name}"
                + (result.BackedUp > 0 ? $" · {result.BackedUp:N0} replaced file(s) backed up" : "")
                + (result.Failures.Count > 0 ? $" · {result.Failures.Count:N0} could not be written; the details are in the launcher log." : ".");
        }
        catch (OperationCanceledException)
        {
            End();
            _status.Text = "Copy stopped. Files already written were left in place and backed up.";
        }
        finally
        {
            _busy = false;
            End();
            UpdateCopyButtons();
        }
    }

    // ── rows ─────────────────────────────────────────────────────────────────

    private enum CompareState { Differs, OnlyHere, OnlyThere, NotRead, Same }

    private sealed record SideFile(string FullPath, long Length, DateTime ModifiedUtc);

    private sealed class CompareRow(string rel, SideFile? here, SideFile? there, CompareState state)
    {
        public string RelativePath { get; } = rel;
        public SideFile? Here { get; } = here;
        public SideFile? There { get; } = there;
        public CompareState State { get; } = state;
        public string FileName { get; } = Path.GetFileName(rel);
        public string FolderLabel { get; } = rel.LastIndexOf('/') is var slash && slash > 0 ? rel[..slash] + "/" : "";
        public string StateLabel { get; } = state switch
        {
            CompareState.Differs => "DIFFERS",
            CompareState.OnlyHere => "ONLY HERE",
            CompareState.OnlyThere => "ONLY THERE",
            CompareState.NotRead => "NOT READ",
            _ => "SAME"
        };
        public string SizeLabel { get; } = here is not null && there is not null
            ? here.Length == there.Length
                ? ConfigHubService.FormatSize(here.Length) + " on both sides"
                : ConfigHubService.FormatSize(here.Length) + " here · " + ConfigHubService.FormatSize(there.Length) + " there"
            : ConfigHubService.FormatSize((here ?? there)!.Length);
        public int SortRank { get; } = (int)state;
    }

    private sealed class SideItem(PackSummary pack, string label)
    {
        public PackSummary Pack { get; } = pack;
        public string Label { get; } = label;
    }

    private sealed class ScopeItem(string label, string prefix)
    {
        public string Label { get; } = label;
        public string Prefix { get; } = prefix;
        public static readonly List<ScopeItem> All =
        [
            new("Config", "config/"),
            new("KubeJS scripts", "kubejs/"),
            new("Mods", "mods/"),
            new("Resource packs", "resourcepacks/"),
            new("The whole instance", "")
        ];
    }
}
