using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// Export as a modpack: the Windows launcher's ExportPackDialog as a card. Pick CurseForge (.zip) or
/// Modrinth (.mrpack), name it, choose which jars and which folders of the instance go in (a file tree
/// whose ticks are inherited from the folder above, remembered from the last export), then save.
/// Built in code: one card with four steps (options, working, a question when a store did not answer,
/// finished).
/// </summary>
public sealed class ExportPackCard : UserControl
{
    private enum Stage { Options, Working, Asking, Finished }

    /// <summary>One visible row of the file tree.</summary>
    private sealed class Row(ExportTreeNode node, int depth, ExportCandidate? candidate)
    {
        public ExportTreeNode Node { get; } = node;
        public int Depth { get; } = depth;
        public ExportCandidate? Candidate { get; } = candidate;
        public bool IsExpanded;
        public bool IsOpening;
        public CheckBox Box = null!;
        public TextBlock Size = null!;
        public Button Caret = null!;
        public TextBlock Glyph = null!;
        public Control Line = null!;
    }

    private readonly PackDetail _pack;
    private readonly ModpackExportService _exporter;
    private readonly string? _gameDir;
    private readonly TaskCompletionSource<bool> _closed = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<ExportTreeNode> _roots = new();
    private readonly List<Row> _rows = new();
    private readonly ExportSelection _selection = new();
    private readonly Dictionary<ExportTreeNode, Task> _walks = new();
    private IReadOnlyList<string> _privatePatterns = [];
    private bool _ticksFromLastExport;
    private Stage _stage = Stage.Options;
    private ExportPlan? _plan;
    private bool _planFailed;
    private ExportIdentityGap? _warnedGap;
    private ExportIdentityGap? _acknowledgedGap;
    private CancellationTokenSource? _exportCts;
    private TaskCompletionSource<bool>? _gapAnswer;
    private bool _gameRanDuringExport;
    private bool _finishedOk;
    private string _endedLabel = "Done";
    private string? _savedPath;
    private bool _built;

    private readonly TextBlock _stageLabel = new();
    private readonly TextBlock _gameNote = new();
    private readonly StackPanel _optionsStep = new() { Spacing = 0 };
    private readonly StackPanel _workStep = new() { Spacing = 8 };
    private readonly StackPanel _doneStep = new() { Spacing = 8 };
    private readonly RadioButton _curseForge = new() { GroupName = "export-format", Content = "CurseForge (.zip)" };
    private readonly RadioButton _modrinth = new() { GroupName = "export-format", Content = "Modrinth (.mrpack)" };
    private readonly TextBox _nameBox = new();
    private readonly TextBox _versionBox = new();
    private readonly TextBox _authorBox = new();
    private readonly TextBox _summaryBox = new();
    private readonly StackPanel _authorPanel = new();
    private readonly StackPanel _summaryPanel = new();
    private readonly TextBlock _modSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _modWarning = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _licenceNote = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly CheckBox _disabledBox = new() { Content = "Include disabled mods" };
    private readonly CheckBox _localBox = new() { Content = "Include this PC's own mods (local/mods)" };
    private readonly CheckBox _earlyBox = new() { Content = "Include early-access mods" };
    private readonly StackPanel _treePanel = new();
    private readonly TextBlock _entryEmpty = new() { Text = "There is nothing else in this instance's folder.", IsVisible = false };
    private readonly TextBlock _entryNote = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, IsIndeterminate = true };
    private readonly TextBlock _workStepLabel = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _workDetail = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _workPercent = new();
    private readonly TextBlock _workTarget = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _gapPanel = new() { Spacing = 6, IsVisible = false };
    private readonly TextBlock _gapTitle = new();
    private readonly TextBlock _gapText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _workProgress = new() { Spacing = 6 };
    private readonly TextBlock _doneGlyph = new();
    private readonly TextBlock _doneTitle = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _doneBody = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _doneExtra = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _showInFolder = new() { Content = "Show in Folder", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _secondary = new() { MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _primary = new() { MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };

    /// <summary>Opens the card over the current page; completes when it closes.</summary>
    public static Task ShowAsync(PackDetail pack)
    {
        var state = App.State;
        var exporter = new ModpackExportService(state.Packs, state.ModFingerprints, state.Modrinth,
            state.CurseForge, state.ModMetadata, state.Settings);
        var preferred = state.ModMetadata.Advanced(pack.Id).PreferredSource ?? state.ModInventory.InferredSource(pack.Id);
        var card = new ExportPackCard(pack, exporter, preferred);
        return MainWindow.Current.ShowCardAsync(card, card._closed.Task, card.RequestClose);
    }

    private ExportPackCard(PackDetail pack, ModpackExportService exporter, ModSource? preferredStore)
    {
        _pack = pack;
        _exporter = exporter;
        _gameDir = exporter.TryGameDir(pack.Id);
        Width = 640;
        MaxHeight = 720;

        _nameBox.Text = pack.Name;
        // A date rather than 1.0.0: every export gets a different, sortable version.
        _versionBox.Text = TimeFormat.VersionStampDate(DateTimeOffset.Now);
        _authorBox.Text = pack.OwnerUsername;
        _summaryBox.Text = FirstLine(pack.Summary);
        _modSummary.Text = "Checking which mods are on Modrinth and CurseForge...";
        if (preferredStore == ModSource.CurseForge) _curseForge.IsChecked = true;
        else _modrinth.IsChecked = true;

        Build();
        AttachedToVisualTree += (_, _) =>
        {
            if (_built) return;
            _built = true;
            _ = BeginAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _lifetime.Cancel();
            try { _exportCts?.Cancel(); } catch (ObjectDisposedException) { /* already finished */ }
        };
        UpdateChrome();
    }

    // ── layout ───────────────────────────────────────────────────────────────

    private static TextBlock Caption(string text, Thickness? margin = null)
    {
        var t = new TextBlock { Text = text, Margin = margin ?? new Thickness(0, 0, 0, 4) };
        t.Classes.Add("caption");
        return t;
    }

    private static TextBlock Muted(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        t.Classes.Add("muted");
        return t;
    }

    private void Build()
    {
        var title = new TextBlock { Text = "Export as a modpack" };
        title.Classes.Add("h2");
        var subtitle = new TextBlock { Text = Describe(_pack), TextTrimming = TextTrimming.CharacterEllipsis };
        subtitle.Classes.Add("muted");
        _stageLabel.Classes.Add("caption");
        _stageLabel.VerticalAlignment = VerticalAlignment.Center;
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(new StackPanel { Children = { title, subtitle } });
        Grid.SetColumn(_stageLabel, 1);
        head.Children.Add(_stageLabel);

        _gameNote.Text = "Minecraft is running this instance. Exporting only reads it, but close the game first for a clean copy of its configs.";
        _gameNote.TextWrapping = TextWrapping.Wrap;
        _gameNote.Classes.Add("danger");
        _gameNote.IsVisible = App.State.Instances.GetStatus(_pack.Id) != MinecraftInstanceStatus.Idle;
        _gameNote.Margin = new Thickness(0, 8, 0, 0);

        BuildOptions();
        BuildWork();
        BuildDone();

        var scroll = new ScrollViewer
        {
            MaxHeight = 470,
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel { Children = { _optionsStep, _workStep, _doneStep } }
        };

        _status.Margin = new Thickness(0, 10, 0, 0);
        _status.Classes.Add("muted");
        _secondary.Click += (_, _) => OnSecondary();
        _primary.Click += (_, _) => OnPrimary();
        _primary.Classes.Add("primary");
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { _secondary, _primary }
        };

        var frame = new Border { Child = new StackPanel { Children = { head, _gameNote, scroll, _status, buttons } } };
        frame.Classes.Add("dialog");
        Content = frame;

        _curseForge.IsCheckedChanged += (_, _) => OnFormatChanged();
        _modrinth.IsCheckedChanged += (_, _) => OnFormatChanged();
        _nameBox.TextChanged += (_, _) => UpdateChrome();
        _versionBox.TextChanged += (_, _) => UpdateChrome();
        _disabledBox.IsCheckedChanged += (_, _) => UpdateModSummary();
        _localBox.IsCheckedChanged += (_, _) => UpdateModSummary();
        _earlyBox.IsCheckedChanged += (_, _) => UpdateModSummary();
        OnFormatChanged();
    }

    private void BuildOptions()
    {
        _curseForge.Classes.Add("tile");
        var format = new StackPanel { Spacing = 4 };
        format.Children.Add(Caption("Format", new Thickness(0, 0, 0, 6)));
        format.Children.Add(_curseForge);
        format.Children.Add(Muted("Opens in the CurseForge app, Prism and CloudLauncher. Mods on CurseForge download from there; the rest are packed in."));
        format.Children.Add(_modrinth);
        format.Children.Add(Muted("Opens in the Modrinth App, Prism and CloudLauncher. Mods on Modrinth download from there; the rest are packed in."));
        _optionsStep.Children.Add(format);

        var nameGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,160"), Margin = new Thickness(0, 14, 0, 0) };
        var namePanel = new StackPanel { Margin = new Thickness(0, 0, 8, 0), Children = { Caption("Name"), _nameBox } };
        var versionPanel = new StackPanel { Children = { Caption("Version"), _versionBox } };
        Grid.SetColumn(versionPanel, 1);
        nameGrid.Children.Add(namePanel);
        nameGrid.Children.Add(versionPanel);
        _optionsStep.Children.Add(nameGrid);

        _authorPanel.Margin = new Thickness(0, 10, 0, 0);
        _authorPanel.Children.Add(Caption("Author"));
        _authorPanel.Children.Add(_authorBox);
        _summaryPanel.Margin = new Thickness(0, 10, 0, 0);
        _summaryPanel.Children.Add(Caption("Summary"));
        _summaryPanel.Children.Add(_summaryBox);
        _optionsStep.Children.Add(_authorPanel);
        _optionsStep.Children.Add(_summaryPanel);

        _optionsStep.Children.Add(Caption("Mods", new Thickness(0, 16, 0, 6)));
        _modSummary.Classes.Add("muted");
        _modWarning.Classes.Add("danger");
        _licenceNote.Classes.Add("muted");
        _licenceNote.Text = "Packed-in mods are other people's work. Check their licences before you share the pack publicly.";
        _optionsStep.Children.Add(_modSummary);
        _optionsStep.Children.Add(_modWarning);
        _optionsStep.Children.Add(_licenceNote);
        _disabledBox.Margin = new Thickness(0, 10, 0, 0);
        _optionsStep.Children.Add(_disabledBox);
        _optionsStep.Children.Add(_localBox);
        _optionsStep.Children.Add(_earlyBox);

        var recommended = new Button { Content = "Recommended" };
        recommended.Classes.Add("link");
        ToolTip.SetTip(recommended, "Tick the folders a modpack is made of, and nothing else");
        recommended.Click += (_, _) => OnRecommendedEntries();
        var none = new Button { Content = "None" };
        none.Classes.Add("link");
        none.Click += (_, _) => OnNoEntries();
        var entriesHead = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 16, 0, 6) };
        entriesHead.Children.Add(Caption("Also include from the instance folder", new Thickness(0)));
        Grid.SetColumn(recommended, 1);
        Grid.SetColumn(none, 2);
        entriesHead.Children.Add(recommended);
        entriesHead.Children.Add(none);
        _optionsStep.Children.Add(entriesHead);

        var treeWell = new Border { MaxHeight = 220, Child = new ScrollViewer { Content = _treePanel } };
        treeWell.Classes.Add("well");
        _optionsStep.Children.Add(treeWell);
        _entryEmpty.Classes.Add("muted");
        _optionsStep.Children.Add(_entryEmpty);
        _entryNote.Classes.Add("muted");
        _entryNote.Margin = new Thickness(0, 6, 0, 0);
        _optionsStep.Children.Add(_entryNote);
        _optionsStep.Children.Add(Muted("Open a folder to choose what inside it goes in. Worlds, logs, caches, map data and your own settings are left unticked on purpose. Files marked private never leave this PC."));
    }

    private void BuildWork()
    {
        _workStepLabel.Classes.Add("h3");
        _workDetail.Classes.Add("muted");
        _workPercent.Classes.Add("caption");
        _workTarget.Classes.Add("muted");
        _workProgress.Children.Add(_bar);
        _workProgress.Children.Add(_workDetail);
        _workProgress.Children.Add(_workPercent);
        _gapTitle.Classes.Add("h3");
        _gapText.Classes.Add("muted");
        _gapPanel.Children.Add(_gapTitle);
        _gapPanel.Children.Add(_gapText);
        _workStep.IsVisible = false;
        _workStep.Children.Add(_workStepLabel);
        _workStep.Children.Add(_workProgress);
        _workStep.Children.Add(_gapPanel);
        _workStep.Children.Add(_workTarget);
    }

    private void BuildDone()
    {
        _doneGlyph.FontFamily = (FontFamily)Application.Current!.FindResource("IconFont")!;
        _doneGlyph.FontSize = 22;
        _doneTitle.Classes.Add("h3");
        _doneExtra.Classes.Add("muted");
        _showInFolder.Classes.Add("ghost");
        _showInFolder.Click += (_, _) =>
        {
            if (_savedPath is { } path && !SafeLaunch.RevealFile(path)) Status("Could not open the folder.", danger: true);
        };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _doneGlyph, _doneTitle } };
        _doneStep.IsVisible = false;
        _doneStep.Children.Add(head);
        _doneStep.Children.Add(_doneBody);
        _doneStep.Children.Add(_doneExtra);
        _doneStep.Children.Add(_showInFolder);
    }

    // ── start ────────────────────────────────────────────────────────────────

    private static long SizeOf(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
    }

    private async Task BeginAsync()
    {
        if (_gameDir is null)
        {
            _modSummary.Text = "This instance has no folder on this PC yet, so there is nothing to export. Download it first.";
            _entryEmpty.IsVisible = true;
            ApplyJarCounts(0, 0, 0);
            UpdateChrome();
            return;
        }

        var ct = _lifetime.Token;
        _privatePatterns = _exporter.PrivatePatterns();
        try
        {
            var patterns = _privatePatterns;
            var (top, mods, remembered) = await Task.Run(() =>
            {
                var nodes = new List<(ExportTreeNode Node, ExportCandidate Candidate)>();
                foreach (var c in _exporter.ListCandidates(_pack.Id))
                {
                    if (!c.IsFolder && ExportTree.IsPartial(c.Name)) continue;
                    nodes.Add((c.IsFolder
                        ? ExportTreeNode.ForFolder(c.Name, c.Name, c.FullPath)
                        : ExportTreeNode.ForFile(c.Name, c.Name, c.FullPath, SizeOf(c.FullPath),
                                                 ExportTree.IsPrivate(c.Name, patterns)), c));
                }
                return (nodes, _exporter.ScanMods(_pack.Id), _exporter.LoadChoices(_pack.Id));
            }, ct);

            foreach (var (node, candidate) in top)
            {
                _roots.Add(node);
                AddRow(new Row(node, 0, candidate), _rows.Count);
            }
            (remembered ?? new ExportChoices()).ApplyTo(_selection, top.Select(t => t.Candidate).ToList());
            _ticksFromLastExport = remembered is not null;
            RefreshRows();
            ApplyJarCounts(mods.Count(m => !m.Enabled), mods.Count(m => m.IsLocal), mods.Count(m => m.IsEarlyAccess));
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ExportPackCard), ex);
            ApplyJarCounts(0, 0, 0);
        }

        _entryEmpty.IsVisible = _roots.Count == 0;
        UpdateEntryNote();
        _ = WalkAllAsync(ct);
        await PlanAsync(ct);
    }

    private async Task PlanAsync(CancellationToken ct)
    {
        try
        {
            _plan = await _exporter.PlanAsync(_pack, ct);
            _planFailed = false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ExportPackCard), ex);
            _planFailed = true;
        }
        UpdateModSummary();
        UpdateEntryNote();
    }

    // ── the file tree ────────────────────────────────────────────────────────

    private async Task WalkAllAsync(CancellationToken ct)
    {
        foreach (var root in _roots.Where(r => r.IsFolder).ToList())
        {
            try { await EnsureWalkedAsync(root, ct); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { AppLog.Log("export", $"Could not read {root.Name}: {ex.Message}"); }
        }
    }

    private Task EnsureWalkedAsync(ExportTreeNode root, CancellationToken ct)
    {
        if (root.Walked) return Task.CompletedTask;
        if (!_walks.TryGetValue(root, out var walk))
            _walks[root] = walk = WalkOneAsync(root, ct);
        return walk;
    }

    private async Task WalkOneAsync(ExportTreeNode root, CancellationToken ct)
    {
        var patterns = _privatePatterns;
        var walked = await Task.Run(() => ExportTree.Walk(root.FullPath, root.RelativePath, patterns, ct), ct);
        root.Adopt(walked);
        foreach (var row in _rows)
            if (ReferenceEquals(row.Node, root)) RefreshRow(row);
        UpdateEntryNote();
    }

    private void AddRow(Row row, int index)
    {
        var node = row.Node;
        var caret = new Button
        {
            Content = "",
            FontFamily = (FontFamily)Application.Current!.FindResource("IconFont")!,
            FontSize = 9,
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            Opacity = node.IsFolder ? 1 : 0,
            IsHitTestVisible = node.IsFolder
        };
        caret.Classes.Add("ghost");
        caret.Click += async (_, _) => await ToggleAsync(row);
        row.Caret = caret;

        var box = new CheckBox { IsThreeState = true, MinWidth = 0, Margin = new Thickness(2, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        box.Click += (_, _) => Tick(row, row.Node.IsPrivate ? false : _selection.StateOf(row.Node.RelativePath) != true);
        row.Box = box;

        row.Glyph = new TextBlock
        {
            Text = node.IsFolder ? "" : "",
            FontFamily = (FontFamily)Application.Current!.FindResource("IconFont")!,
            FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var name = new TextBlock { Text = node.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        row.Size = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
        row.Size.Classes.Add("caption");

        var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { caret, box, row.Glyph, name } };
        if (node.IsPrivate)
        {
            var pill = new Border { Child = new TextBlock { Text = "private" }, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            pill.Classes.Add("pill");
            left.Children.Add(pill);
        }
        var line = new DockPanel { Margin = new Thickness(row.Depth * 18, 1, 0, 1) };
        DockPanel.SetDock(row.Size, Dock.Right);
        line.Children.Add(row.Size);
        line.Children.Add(left);
        row.Line = line;
        ToolTip.SetTip(line, HintOf(row));

        _rows.Insert(index, row);
        _treePanel.Children.Insert(index, line);
        RefreshRow(row);
    }

    private string HintOf(Row row) => row.Node.IsPrivate
        ? "Marked private, so it never leaves this PC, whatever is ticked."
        : row.Candidate is not { } top ? row.Node.RelativePath
        : top.Recommended ? "Part of what a modpack is made of, so it is ticked to begin with."
        : top.Name.ToLowerInvariant() switch
        {
            "saves" => "Your worlds. Everyone who installs the pack would get a copy of them.",
            "logs" or "crash-reports" or "debug" => "Game logs. No use to anyone installing the pack.",
            "screenshots" => "Your screenshots.",
            "options.txt" or "optionsof.txt" or "optionsshaders.txt" =>
                "Your own video, sound and key settings. They would replace the settings of whoever installs the pack.",
            "servers.dat" or "servers.dat_old" => "Your server list.",
            ".cloudlauncher" => "This launcher's own notes about the instance: categories, flags and the like.",
            "xaero" or "xaeroworldmap" or "xaerowaypoints" or "journeymap" => "Map data from your own worlds.",
            _ => "Not ticked to begin with. Tick it if it belongs in the pack."
        };

    private void RefreshRow(Row row)
    {
        var node = row.Node;
        row.Box.IsChecked = node.IsPrivate ? false : _selection.StateOf(node.RelativePath);
        row.Box.IsEnabled = !node.IsPrivate;
        row.Size.Text = !node.IsFolder ? ContentBundleService.FormatSize(node.Bytes)
            : !node.Walked ? "..."
            : node.Files == 0 ? "empty"
            : $"{node.Files:N0} {(node.Files == 1 ? "file" : "files")} · {ContentBundleService.FormatSize(node.Bytes)}";
        row.Caret.Content = row.IsOpening ? "" : row.IsExpanded ? "" : "";
        row.Glyph.Text = !node.IsFolder ? "" : "";
    }

    private void RefreshRows()
    {
        foreach (var row in _rows) RefreshRow(row);
    }

    private async Task ToggleAsync(Row row)
    {
        if (!row.Node.IsFolder || _stage != Stage.Options) return;
        if (row.IsExpanded) { Collapse(row); return; }
        if (!row.Node.Walked)
        {
            row.IsOpening = true;
            RefreshRow(row);
            try { await EnsureWalkedAsync(row.Node, _lifetime.Token); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                AppLog.Log("export", $"Could not read {row.Node.Name}: {ex.Message}");
                Status($"{row.Node.Name} could not be read.", danger: true);
                return;
            }
            finally { row.IsOpening = false; RefreshRow(row); }
        }
        Expand(row);
    }

    private void Expand(Row row)
    {
        var index = _rows.IndexOf(row);
        if (index < 0 || row.IsExpanded) return;
        row.IsExpanded = true;
        var at = index + 1;
        foreach (var child in row.Node.Children)
            AddRow(new Row(child, row.Depth + 1, null), at++);
        RefreshRow(row);
    }

    private void Collapse(Row row)
    {
        var index = _rows.IndexOf(row);
        if (index < 0 || !row.IsExpanded) return;
        row.IsExpanded = false;
        var end = index + 1;
        while (end < _rows.Count && _rows[end].Depth > row.Depth) end++;
        _rows.RemoveRange(index + 1, end - index - 1);
        _treePanel.Children.RemoveRange(index + 1, end - index - 1);
        RefreshRow(row);
    }

    private void Tick(Row row, bool include)
    {
        if (_stage != Stage.Options || row.Node.IsPrivate) { RefreshRow(row); return; }
        _selection.Set(row.Node.RelativePath, include);
        Consolidate(row.Node.RelativePath);
        _ticksFromLastExport = false;
        RefreshRows();
        UpdateEntryNote();
    }

    /// <summary>After a tick, a folder whose entries now all agree takes that state itself.</summary>
    private void Consolidate(string path)
    {
        for (var parent = ExportSelection.ParentOf(path); parent is not null; parent = ExportSelection.ParentOf(parent))
        {
            if (FindNode(parent) is not { Walked: true } folder) return;
            var votes = folder.Children
                .Where(c => !c.IsPrivate)
                .Select(c => _selection.StateOf(c.RelativePath))
                .Distinct()
                .ToList();
            if (votes.Count != 1 || votes[0] is not { } agreed) return;
            if (_selection.StateOf(parent) == agreed) return;
            _selection.Set(parent, agreed);
        }
    }

    private ExportTreeNode? FindNode(string path)
    {
        IReadOnlyList<ExportTreeNode> level = _roots;
        ExportTreeNode? node = null;
        foreach (var part in path.Split('/'))
        {
            node = level.FirstOrDefault(n => string.Equals(n.Name, part, StringComparison.OrdinalIgnoreCase));
            if (node is null) return null;
            level = node.Children;
        }
        return node;
    }

    private void OnRecommendedEntries()
    {
        _selection.Clear();
        foreach (var row in _rows.Where(r => r.Depth == 0 && r.Candidate is { Recommended: true }))
            _selection.Set(row.Node.RelativePath, true);
        _ticksFromLastExport = false;
        RefreshRows();
        UpdateEntryNote();
    }

    private void OnNoEntries()
    {
        _selection.Clear();
        _ticksFromLastExport = false;
        RefreshRows();
        UpdateEntryNote();
    }

    // ── reacting to the options ──────────────────────────────────────────────

    private ModpackExportFormat Format =>
        _curseForge.IsChecked == true ? ModpackExportFormat.CurseForge : ModpackExportFormat.Modrinth;

    private void OnFormatChanged()
    {
        _authorPanel.IsVisible = Format == ModpackExportFormat.CurseForge;
        _summaryPanel.IsVisible = Format == ModpackExportFormat.Modrinth;
        ApplyDisabledHint();
        UpdateModSummary();
        UpdateEntryNote();
        UpdateChrome();
    }

    private int _disabledCount;

    private void ApplyJarCounts(int disabled, int local, int earlyAccess)
    {
        _disabledCount = disabled;
        _disabledBox.Content = disabled == 0 ? "Include disabled mods" : $"Include disabled mods ({disabled})";
        _disabledBox.IsEnabled = disabled > 0;
        _localBox.Content = local == 0
            ? "Include this PC's own mods (local/mods)"
            : $"Include this PC's own mods from local/mods ({local})";
        _localBox.IsEnabled = local > 0;
        ToolTip.SetTip(_localBox, local == 0
            ? "This instance has no mods of its own in local/mods."
            : "Mods only this PC has, kept out of the shared instance. They go in as ordinary mods.");
        _earlyBox.Content = earlyAccess == 0 ? "Include early-access mods" : $"Include early-access mods ({earlyAccess})";
        _earlyBox.IsEnabled = earlyAccess > 0;
        ToolTip.SetTip(_earlyBox, earlyAccess == 0
            ? "No mod is marked early access in this instance (mod options, Early Access)."
            : "Ticked, this is an early version of the pack. Leave it off for a release: the marked mods stay out.");
        ApplyDisabledHint();
    }

    private void ApplyDisabledHint() =>
        ToolTip.SetTip(_disabledBox, _disabledCount == 0
            ? "No mod is switched off in this instance."
            : Format == ModpackExportFormat.Modrinth
                ? "Packed into the file under their .disabled name, so they arrive switched off."
                : "Listed as optional, so they arrive switched off (Prism asks which ones to take first).");

    private void UpdateModSummary()
    {
        var format = Format;
        var store = ModpackExportService.StoreName(format);
        if (_plan is null)
        {
            if (_planFailed)
                _modSummary.Text = "The mods could not be checked just now. The export checks them again when it runs.";
            _modWarning.IsVisible = false;
            _licenceNote.IsVisible = false;
            _warnedGap = null;
            return;
        }

        var counts = _plan.Count(format, _disabledBox.IsChecked == true, _localBox.IsChecked == true, _earlyBox.IsChecked == true);
        _modSummary.Text = SummaryLine(counts, store);
        if (counts.Unchecked > 0)
        {
            _warnedGap = new ExportIdentityGap(store, counts.Unchecked);
            _modWarning.Text = $"{store} could not be reached, so {Plural(counts.Unchecked, "mod")} could not "
                             + $"be checked. They will be packed into the file instead of downloading from {store}. "
                             + "Export again later to fix that.";
            _modWarning.IsVisible = true;
        }
        else
        {
            _warnedGap = null;
            _modWarning.IsVisible = false;
        }
        _licenceNote.IsVisible = counts.PackedIn > 0;
    }

    private static string SummaryLine(ExportCounts c, string store)
    {
        if (c.Downloaded + c.PackedIn == 0)
        {
            var none = "No mods will go in";
            if (c.DisabledLeftOut > 0) none += $" · {c.DisabledLeftOut} disabled left out";
            if (c.LocalLeftOut > 0) none += $" · {c.LocalLeftOut} of this PC's own left out";
            if (c.EarlyAccessLeftOut > 0) none += $" · {c.EarlyAccessLeftOut} early access left out";
            return none;
        }
        var parts = new List<string>
        {
            (c.Downloaded == 1 ? $"1 mod downloads from {store}" : $"{c.Downloaded} mods download from {store}") + ListedNotes(c, store),
            c.PackedIn == 0 ? "none packed in" : $"{c.PackedIn} packed into the file"
        };
        if (c.DisabledLeftOut > 0) parts.Add($"{c.DisabledLeftOut} disabled left out");
        if (c.LocalLeftOut > 0) parts.Add($"{c.LocalLeftOut} of this PC's own left out");
        if (c.EarlyAccessLeftOut > 0) parts.Add($"{c.EarlyAccessLeftOut} early access left out");
        return string.Join(" · ", parts);
    }

    private static string ListedNotes(ExportCounts c, string store)
    {
        var notes = new List<string>();
        if (c.DisabledListed > 0) notes.Add($"{c.DisabledListed} as optional");
        if (c.ListedByName > 0) notes.Add($"{c.ListedByName} as {store}'s own build of the same file");
        return notes.Count == 0 ? "" : $" ({string.Join(", ", notes)})";
    }

    private void UpdateEntryNote()
    {
        var ticked = _roots.Where(r => !r.IsPrivate && _selection.StateOf(r.RelativePath) != false).ToList();
        if (ticked.Count == 0)
        {
            _entryNote.Text = _roots.Count == 0 ? "" : "Nothing else is ticked, so the pack will be its mods only.";
            return;
        }
        var folders = ticked.Count(r => r.IsFolder);
        var files = ticked.Count - folders;
        var what = string.Join(", ", new[]
        {
            folders == 0 ? null : folders == 1 ? "1 folder" : $"{folders} folders",
            files == 0 ? null : files == 1 ? "1 file" : $"{files} files"
        }.Where(s => s is not null));
        var partly = ticked.Count(r => _selection.StateOf(r.RelativePath) is null);
        if (partly > 0) what += partly == 1 ? " (one of them in part)" : $" ({partly} of them in part)";

        var (totalFiles, totalBytes, complete) = ExportTree.Included(_roots, _selection);
        var lead = _ticksFromLastExport ? "Ticked as in the last export" : "Ticked";
        _entryNote.Text = complete
            ? $"{lead}: {what} · {totalFiles:N0} {(totalFiles == 1 ? "file" : "files")} in all · " + ContentBundleService.FormatSize(totalBytes) + "."
            : $"{lead}: {what}.";
        if (_plan?.CountPacks(Format, _selection) is { Listed: > 0 } packs)
            _entryNote.Text += $" Of these, {Plural(packs.Listed, "resource or shader pack")} "
                             + $"{(packs.Listed == 1 ? "downloads" : "download")} from {ModpackExportService.StoreName(Format)} "
                             + "instead of going in as files.";
    }

    private string? BlockedReason()
    {
        if (_gameDir is null) return "This instance has no folder on this PC yet. Download it first.";
        if (_pack.IsEmpty || string.IsNullOrWhiteSpace(_pack.MinecraftVersion))
            return "This instance has no Minecraft version yet, so there is nothing to export.";
        if (_pack.Loader != LoaderKind.None && string.IsNullOrWhiteSpace(_pack.LoaderVersion))
            return $"This instance's {_pack.Loader} version is not known yet, and both formats have to name it.";
        if ((_nameBox.Text ?? "").Trim().Length == 0) return "Give the modpack a name.";
        if ((_versionBox.Text ?? "").Trim().Length == 0) return "Give the modpack a version, e.g. 1.0.0.";
        return null;
    }

    // ── buttons ──────────────────────────────────────────────────────────────

    private void RequestClose()
    {
        if (_stage is Stage.Working or Stage.Asking) return;
        _closed.TrySetResult(true);
    }

    private void OnPrimary()
    {
        switch (_stage)
        {
            case Stage.Options: _ = StartExportAsync(); break;
            case Stage.Asking: _gapAnswer?.TrySetResult(true); break;
            case Stage.Finished: _closed.TrySetResult(true); break;
        }
    }

    private void OnSecondary()
    {
        switch (_stage)
        {
            case Stage.Options: _closed.TrySetResult(true); break;
            case Stage.Working:
            case Stage.Asking:
                try { _exportCts?.Cancel(); } catch (ObjectDisposedException) { /* already finished */ }
                _gapAnswer?.TrySetCanceled();
                break;
            case Stage.Finished: Status(null); GoTo(Stage.Options); break;
        }
    }

    private void GoTo(Stage stage)
    {
        _stage = stage;
        UpdateChrome();
    }

    private void UpdateChrome()
    {
        _optionsStep.IsVisible = _stage == Stage.Options;
        _workStep.IsVisible = _stage is Stage.Working or Stage.Asking;
        _gapPanel.IsVisible = _stage == Stage.Asking;
        _workProgress.IsVisible = _stage != Stage.Asking;
        _doneStep.IsVisible = _stage == Stage.Finished;
        _secondary.IsVisible = true;
        _primary.IsVisible = true;

        switch (_stage)
        {
            case Stage.Options:
                _stageLabel.Text = "Options";
                _secondary.Content = "Cancel";
                _secondary.IsEnabled = true;
                _primary.Content = "Export";
                var blocked = BlockedReason();
                _primary.IsEnabled = blocked is null;
                ToolTip.SetTip(_primary, blocked ?? $"Choose where to save the {(Format == ModpackExportFormat.Modrinth ? ".mrpack" : ".zip")} file");
                break;
            case Stage.Working:
                _stageLabel.Text = "Exporting";
                _secondary.Content = "Cancel";
                _secondary.IsEnabled = _exportCts is { IsCancellationRequested: false };
                _primary.IsVisible = false;
                break;
            case Stage.Asking:
                _stageLabel.Text = "Exporting";
                _secondary.Content = "Cancel";
                _secondary.IsEnabled = true;
                _primary.Content = "Export Anyway";
                _primary.IsEnabled = true;
                ToolTip.SetTip(_primary, "Pack the unchecked mods into the file as they are");
                break;
            case Stage.Finished:
                _stageLabel.Text = _endedLabel;
                _secondary.Content = "Back";
                _secondary.IsEnabled = true;
                _secondary.IsVisible = !_finishedOk;
                _primary.Content = _finishedOk ? "Done" : "Close";
                _primary.IsEnabled = true;
                ToolTip.SetTip(_primary, null);
                break;
        }
    }

    private void Status(string? text, bool danger = false)
    {
        _status.Text = text ?? "";
        _status.Classes.Set("danger", danger);
        _status.Classes.Set("muted", !danger);
    }

    // ── the export ───────────────────────────────────────────────────────────

    private string? BusyReason() => PackJobs.For(_pack.Id)?.Kind switch
    {
        null => null,
        PackJobKind.Export => "This instance is already being exported.",
        PackJobKind.Download => "This instance is still downloading. Export it once that has finished.",
        PackJobKind.Upload => "This instance is uploading. Export it once that has finished.",
        _ => "This instance is busy updating or moving files. Export it once that has finished."
    };

    private async Task StartExportAsync()
    {
        if (_stage != Stage.Options) return;
        if (BlockedReason() is { } why) { Status(why, danger: true); return; }
        if (BusyReason() is { } busy) { Status(busy, danger: true); return; }

        var format = Format;
        var extension = format == ModpackExportFormat.Modrinth ? ".mrpack" : ".zip";
        var file = await MainWindow.Current.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the modpack",
            SuggestedFileName = SafeFileName($"{(_nameBox.Text ?? "").Trim()}-{(_versionBox.Text ?? "").Trim()}") + extension,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType(format == ModpackExportFormat.Modrinth ? "Modrinth modpack" : "CurseForge modpack")
                    { Patterns = [format == ModpackExportFormat.Modrinth ? "*.mrpack" : "*.zip"] }
            ]
        });
        var path = file?.TryGetLocalPath();
        if (path is null) return;
        await RunExportAsync(path, format);
    }

    private async Task RunExportAsync(string path, ModpackExportFormat format)
    {
        if (BusyReason() is { } busy) { Status(busy, danger: true); return; }

        var options = new ExportOptions(
            _pack, format,
            (_nameBox.Text ?? "").Trim(),
            (_versionBox.Text ?? "").Trim(),
            format == ModpackExportFormat.CurseForge ? (_authorBox.Text ?? "").Trim() : null,
            format == ModpackExportFormat.Modrinth ? (_summaryBox.Text ?? "").Trim() : null,
            _selection.Clone(),
            _disabledBox.IsChecked == true,
            _localBox.IsChecked == true,
            path,
            _earlyBox.IsChecked == true);
        _exporter.SaveChoices(_pack.Id, ExportChoices.Of(_selection, _roots.Select(r => r.RelativePath)));

        _acknowledgedGap = _warnedGap;
        var cts = new CancellationTokenSource();
        _exportCts = cts;
        var job = PackJobs.Start(_pack.Id, PackJobKind.Export, _pack.Name);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, job.Token);

        _gameRanDuringExport = GameRunning();
        _savedPath = null;
        Status(null);
        _workStepLabel.Text = "Starting...";
        _workDetail.Text = "";
        _workPercent.Text = "";
        _bar.IsIndeterminate = true;
        _workTarget.Text = $"Saving {Path.GetFileName(path)} to {Path.GetDirectoryName(path)}";
        GoTo(Stage.Working);

        try
        {
            var result = await _exporter.ExportAsync(options, new Progress<ExportProgress>(OnExportProgress),
                linked.Token, ConfirmGapAsync);
            _gameRanDuringExport |= GameRunning();
            ShowSaved(result, options);
        }
        catch (OperationCanceledException)
        {
            ShowEnded("", "Cancelled", "Export cancelled", "Nothing was saved.", null, false);
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ExportPackCard), ex);
            ShowEnded("", "Failed", "The export did not finish", Explain(ex), "Nothing was saved.", true);
        }
        finally
        {
            PackJobs.Finish(job);
            _exportCts = null;
            cts.Dispose();
            _gapAnswer = null;
            UpdateChrome();
        }
    }

    private bool GameRunning() => App.State.Instances.GetStatus(_pack.Id) != MinecraftInstanceStatus.Idle;

    private void OnExportProgress(ExportProgress p)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnExportProgress(p)); return; }
        if (_stage != Stage.Working) return;
        _gameRanDuringExport |= GameRunning();
        _workStepLabel.Text = p.Step;
        _workDetail.Text = p.Detail ?? "";
        if (p.Fraction < 0)
        {
            _bar.IsIndeterminate = true;
            _workPercent.Text = "";
        }
        else
        {
            _bar.IsIndeterminate = false;
            _bar.Value = Math.Clamp(p.Fraction, 0, 1);
            _workPercent.Text = $"{(int)(Math.Clamp(p.Fraction, 0, 1) * 100)}%";
        }
    }

    private async Task<bool> ConfirmGapAsync(ExportIdentityGap gap, CancellationToken ct)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return await Dispatcher.UIThread.InvokeAsync(() => ConfirmGapAsync(gap, ct));
        if (_acknowledgedGap is { } seen && seen.Store == gap.Store && gap.Unchecked <= seen.Unchecked)
            return true;

        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _gapAnswer = answer;
        using var registration = ct.Register(() => answer.TrySetCanceled(ct));

        _workStepLabel.Text = "Nothing has been written yet";
        _gapTitle.Text = $"{gap.Store} did not answer";
        _gapText.Text = $"{Plural(gap.Unchecked, "mod")} could not be checked with {gap.Store}, so there is no "
                      + $"telling whether {gap.Store} has {(gap.Unchecked == 1 ? "it" : "them")}. Export anyway and "
                      + $"{(gap.Unchecked == 1 ? "it goes" : "they go")} into the file as {(gap.Unchecked == 1 ? "it is" : "they are")}, "
                      + "or cancel and try again later.";
        GoTo(Stage.Asking);
        try { return await answer.Task; }
        finally
        {
            _gapAnswer = null;
            if (_stage == Stage.Asking) GoTo(Stage.Working);
        }
    }

    private void ShowSaved(ExportResult result, ExportOptions options)
    {
        _finishedOk = true;
        _endedLabel = "Done";
        _savedPath = result.Path;
        var store = ModpackExportService.StoreName(result.Format);
        var c = result.Mods;

        _doneGlyph.Text = "";
        _doneGlyph.Classes.Remove("danger");
        _doneTitle.Text = "Saved " + Path.GetFileName(result.Path);
        ToolTip.SetTip(_doneTitle, result.Path);

        var mods = (c.Downloaded == 1 ? "1 mod downloads" : $"{c.Downloaded} mods download") + $" from {store}"
                 + ListedNotes(c, store)
                 + (c.PackedIn == 0 ? "." : $", and {Plural(c.PackedIn, "mod")} {(c.PackedIn == 1 ? "is" : "are")} packed in.");
        var files = result.OverrideFiles > 0
            ? $"{Plural(result.OverrideFiles, "other file")} came along from {NameList(options.Overrides.TopLevelWithAnything(), 4)}."
            : "Nothing else from the instance folder went in.";
        _doneBody.Text = $"{ContentBundleService.FormatSize(result.Bytes)}. {mods}{Environment.NewLine}{files}";

        var extra = new List<string>();
        if (c.Unchecked > 0)
            extra.Add($"{Plural(c.Unchecked, "mod")} could not be checked with {store} and went in as files. "
                    + $"Export again when {store} answers to list them instead.");
        if (result.BundledMods.Count > 0)
            extra.Add("Packed in: " + NameList(result.BundledMods, 5));
        if (result.ListedPacks is { Count: > 0 } packs)
            extra.Add($"{Plural(packs.Count, "resource or shader pack")} {(packs.Count == 1 ? "downloads" : "download")} "
                    + $"from {store} too: " + NameList(packs.Select(p => p[(p.IndexOf('/') + 1)..]).ToList(), 4));
        if (result.ListedByName is { Count: > 0 } byName)
            extra.Add($"Listed as {store}'s own build of the same file (the copy here was built for Modrinth): " + NameList(byName, 4));
        if (result.CurseForgeAppOnly is { Count: > 0 } appOnly)
            extra.Add($"{NameList(appOnly, 4)} {(appOnly.Count == 1 ? "installs" : "install")} by itself only in the "
                    + "CurseForge app: the author turned off third-party downloads, so Prism and other launchers "
                    + "(this one too) ask for it to be downloaded by hand.");
        if (result.Format == ModpackExportFormat.CurseForge && c.Downloaded + (result.ListedPacks?.Count ?? 0) > 0)
            extra.Add("modlist.html in the zip lists what downloads from CurseForge, with links, as the CurseForge app's own exports do.");
        if (result.PrivateHeldBack > 0)
            extra.Add($"{Plural(result.PrivateHeldBack, "private file")} stayed on this PC.");
        if (result.Unreadable.Count > 0)
            extra.Add($"{Plural(result.Unreadable.Count, "file")} could not be read and "
                    + $"{(result.Unreadable.Count == 1 ? "was" : "were")} left out: {NameList(result.Unreadable, 3)}");
        if (_gameRanDuringExport)
            extra.Add("Minecraft was running during the export, so a config it saved at that moment may be caught "
                    + "half-written. Export again with the game closed to be sure.");

        _doneExtra.Text = string.Join(Environment.NewLine, extra);
        _doneExtra.IsVisible = extra.Count > 0;
        _showInFolder.IsVisible = true;
        GoTo(Stage.Finished);
    }

    private void ShowEnded(string glyph, string stageLabel, string title, string body, string? extra, bool danger)
    {
        _finishedOk = false;
        _endedLabel = stageLabel;
        _doneGlyph.Text = glyph;
        _doneGlyph.Classes.Set("danger", danger);
        _doneTitle.Text = title;
        ToolTip.SetTip(_doneTitle, null);
        _doneBody.Text = body;
        _doneExtra.Text = extra ?? "";
        _doneExtra.IsVisible = extra is not null;
        _showInFolder.IsVisible = false;
        GoTo(Stage.Finished);
    }

    // ── words ────────────────────────────────────────────────────────────────

    private static string Explain(Exception ex) => ex switch
    {
        InvalidOperationException or IOException or UnauthorizedAccessException => ex.Message,
        _ => ContentBundleService.Explain(ex, "Something went wrong. The details are in the launcher log.")
    };

    private static string Describe(PackDetail pack)
    {
        var text = pack.Name;
        if (!string.IsNullOrWhiteSpace(pack.MinecraftVersion)) text += $" · Minecraft {pack.MinecraftVersion}";
        if (pack.Loader != LoaderKind.None) text += $" · {pack.Loader} {pack.LoaderVersion}".TrimEnd();
        return text;
    }

    private static string FirstLine(string? text)
    {
        var line = (text ?? "").Trim().Split('\n')[0].TrimEnd('\r').Trim();
        return line.Length > 250 ? line[..250].TrimEnd() : line;
    }

    private static string Plural(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n:N0} {noun}s";

    private static string NameList(IReadOnlyList<string> names, int max) =>
        names.Count <= max
            ? string.Join(", ", names)
            : string.Join(", ", names.Take(max)) + $" and {names.Count - max} more";

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Select(c => invalid.Contains(c) ? '-' : c).ToArray()).Trim().TrimEnd('.');
        return cleaned.Length == 0 ? "modpack" : cleaned;
    }
}
