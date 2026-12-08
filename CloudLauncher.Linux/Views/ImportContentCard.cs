using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>One instance the import can land in, as step 2 draws it.</summary>
public sealed class ImportTargetRow(PackSummary pack, string note, bool canTake, string hint)
{
    public PackSummary Pack { get; } = pack;
    public string Name { get; } = pack.Name;
    public string Note { get; } = note;
    public bool CanTake { get; } = canTake;
    public string Hint { get; } = hint;
    public bool IsChecked { get; set; }
}

/// <summary>
/// The one Import flow (the Windows ImportContentCard): pick the file, say which instances get it,
/// optionally publish it to CloudLauncher, then a receipt saying what actually happened. Same request
/// and outcome as Windows; the writes go through the services that already own each kind.
/// </summary>
public sealed class ImportContentCard
{
    private const int MaxChangelogLength = 4096;
    private enum Step { File, Where, Publish, Run }

    private readonly TaskCompletionSource<ImportOutcome?> _tcs = new();
    private readonly MainWindow _shell;
    private readonly ImportRequest _request;
    private readonly ImportContentSpec _spec;
    private bool _filling;

    private Step _step = Step.File;
    private string? _sourcePath;
    private bool _sourceIsFolder;
    private List<ImportTargetRow> _rows = [];
    private bool _ticksSeeded;
    private CancellationTokenSource? _inspectCts;
    private CancellationTokenSource? _runCts;
    private ImportOutcome? _outcome;
    private string? _tempZip;
    private Action? _openWhenClosed;
    private string? _placedWorldKey;
    private Guid? _createdPackId;
    private string? _hostNameSeed;
    private string? _libraryNote;
    private Dictionary<Guid, GlobalPackFolder> _alwaysOn = new();
    private bool _alwaysOnRead;

    // widgets
    private readonly Border _root = new() { Width = 600 };
    private readonly TextBlock _stepLabel = Txt("", "h3");
    private readonly TextBlock _subtitle = Txt("", "muted");
    private readonly StackPanel _fileStep = new(), _whereStep = new(), _publishStep = new(), _runStep = new();
    private readonly Border _dropZone = new();
    private readonly TextBlock _fileName = Txt("Nothing chosen yet", null);
    private readonly TextBlock _fileMeta = Txt("", "caption");
    private readonly TextBlock _fileWarning = Txt("", "caption");
    private readonly TextBlock _status = Txt("", "caption");
    private readonly Button _pickFile = new() { Content = "Choose File..." };
    private readonly Button _pickFolder = new() { Content = "Choose Folder..." };
    private readonly CheckBox _libraryOnly = new() { Content = "Do not put it in an instance yet" };
    private readonly TextBlock _libraryOnlyNote = Txt("", "caption");
    private readonly CheckBox _alwaysOnBox = new() { Content = "Always on, where the instance has a mod for it" };
    private readonly TextBlock _alwaysOnNote = Txt("", "caption");
    private readonly StackPanel _alwaysOnCard = new() { IsVisible = false };
    private readonly StackPanel _targetList = new() { Spacing = 2 };
    private readonly TextBlock _targetNote = Txt("", "caption");
    private readonly TextBlock _targetCount = Txt("", "caption");
    private readonly Button _selectAll = new() { Content = "Select All" };
    private readonly Button _selectNone = new() { Content = "Clear" };
    private readonly CheckBox _hostBox = new() { Content = "Also publish this to CloudLauncher" };
    private readonly TextBlock _hostBlocked = Txt("", "caption");
    private readonly StackPanel _hostForm = new();
    private readonly TextBox _hostName = HostedUi.Box(80);
    private readonly TextBox _hostSummary = HostedUi.Box(200);
    private readonly TextBox _hostDescription = HostedUi.Box(4000, true, 70, 140);
    private readonly ComboBox _hostVisibility = HostedUi.VisibilityBox();
    private readonly TextBox _hostMc = HostedUi.Box(200);
    private readonly TextBox _hostVersion = HostedUi.Box(40);
    private readonly TextBox _hostChangelog = HostedUi.Box(MaxChangelogLength, true, 60, 120);
    private readonly ComboBox _hostChannel = HostedUi.ChannelBox();
    private readonly ComboBox _hostBundleKind = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _hostRoot = HostedUi.Box(120);
    private readonly LoaderBoxes _loaders = new();
    private readonly ProgressBar _runBar = new() { IsIndeterminate = true, Height = 4, IsVisible = false };
    private readonly TextBlock _runLog = Txt("", "caption");
    private readonly TextBlock _receipt = Txt("", null);
    private readonly TextBlock _receiptExtra = Txt("", "caption");
    private readonly Button _back = new() { Content = "Back" };
    private readonly Button _cancel = new() { Content = "Cancel" };
    private readonly Button _publishJump = new() { Content = "Publish It Online..." };
    private readonly Button _next = new() { Content = "Next" };

    private ImportContentCard(MainWindow shell, ImportRequest request)
    {
        _shell = shell;
        _request = request;
        _spec = ImportContentSpec.For(request.Kind);
        Build();
    }

    /// <summary>Completes with what the import did, or null when the user backed out.</summary>
    public Task<ImportOutcome?> Result => _tcs.Task;

    /// <summary>Escape / backdrop cancel. Ignored once the writes have started: files are already on
    /// disk by then and the receipt is the only place that says which.</summary>
    public void Cancel()
    {
        if (_runCts is not null) return;
        _inspectCts?.Cancel();
        _tcs.TrySetResult(null);
    }

    /// <summary>Runs the whole import flow over <paramref name="host"/> and returns what it did, or
    /// null when the user cancelled.</summary>
    public static async Task<ImportOutcome?> ShowAsync(MainWindow host, ImportRequest req)
    {
        var card = new ImportContentCard(host, req);
        await host.ShowCardAsync(card._root, card.Result, card.Cancel);
        var outcome = card.Result.Result;
        // Only after the overlay is gone, or the next page would open behind the backdrop.
        if (outcome is not null) card._openWhenClosed?.Invoke();
        return outcome;
    }

    private static TextBlock Txt(string text, string? cls)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (cls is not null) t.Classes.Add(cls);
        return t;
    }

    // ── layout ───────────────────────────────────────────────────────────────

    private void Build()
    {
        var title = Txt($"Import a {_spec.LowerNoun}", "h2");
        _stepLabel.Margin = new Thickness(0, 6, 0, 0);

        // step 1
        _pickFolder.IsVisible = _spec.AllowsFolder;
        _pickFile.Classes.Add("ghost");
        _pickFolder.Classes.Add("ghost");
        _fileName.TextTrimming = TextTrimming.CharacterEllipsis;
        _fileWarning.IsVisible = false;
        _fileWarning.Bind(TextBlock.ForegroundProperty, _fileWarning.GetResourceObservable("WarningBrush"));
        var zoneBody = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fileName, _fileMeta, _fileWarning,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0),
                    Children = { _pickFile, _pickFolder }
                }
            }
        };
        _dropZone.Padding = new Thickness(14);
        _dropZone.Child = zoneBody;
        _dropZone.Classes.Add("well");
        var fileHint = Txt(_spec.AllowsFolder
            ? $"You can drop a file or a folder onto this box instead. An unpacked {_spec.LowerNoun} folder is as valid as an archive."
            : "You can drop a file onto this box instead.", "caption");
        fileHint.Margin = new Thickness(0, 8, 0, 0);
        _fileStep.Children.Add(_dropZone);
        _fileStep.Children.Add(fileHint);
        DragDrop.SetAllowDrop(_dropZone, true);
        _dropZone.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = DroppedPath(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        });
        _dropZone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            e.Handled = true;
            if (_runCts is null && DroppedPath(e) is { } p) AcceptSource(p, skipAhead: false);
        });
        _pickFile.Click += OnPickFile;
        _pickFolder.Click += OnPickFolder;

        // step 2
        _libraryOnlyNote.Margin = new Thickness(28, 0, 0, 8);
        _libraryOnly.IsCheckedChanged += (_, _) => OnLibraryOnlyChanged();
        _alwaysOnNote.Margin = new Thickness(28, 0, 0, 8);
        _alwaysOnCard.Children.Add(_alwaysOnBox);
        _alwaysOnCard.Children.Add(_alwaysOnNote);
        _selectAll.Classes.Add("ghost");
        _selectNone.Classes.Add("ghost");
        _selectAll.Click += (_, _) => SetAllTargets(true);
        _selectNone.Click += (_, _) => SetAllTargets(false);
        var listWell = new Border
        {
            Padding = new Thickness(10, 6),
            Child = new ScrollViewer { MaxHeight = 230, Content = _targetList }
        };
        listWell.Classes.Add("well");
        var listHead = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 6, 0, 6) };
        _targetCount.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_selectAll, 1);
        Grid.SetColumn(_selectNone, 2);
        listHead.Children.Add(_targetCount);
        listHead.Children.Add(_selectAll);
        listHead.Children.Add(_selectNone);
        _whereStep.Children.Add(_libraryOnly);
        _whereStep.Children.Add(_libraryOnlyNote);
        if (_spec.Kind == ImportContentKind.ResourcePack) _whereStep.Children.Add(_alwaysOnCard);
        _whereStep.Children.Add(listHead);
        _whereStep.Children.Add(listWell);
        _whereStep.Children.Add(_targetNote);

        // step 3
        BuildPublish();

        // step 4
        _receiptExtra.Bind(TextBlock.ForegroundProperty, _receiptExtra.GetResourceObservable("DangerBrush"));
        _receiptExtra.IsVisible = false;
        var what = Txt("What Happened", "h3");
        what.Margin = new Thickness(0, 0, 0, 6);
        _runStep.Children.Add(what);
        _runStep.Children.Add(_runBar);
        _runStep.Children.Add(_runLog);
        _runStep.Children.Add(_receipt);
        _receiptExtra.Margin = new Thickness(0, 6, 0, 0);
        _runStep.Children.Add(_receiptExtra);

        foreach (var s in new[] { _whereStep, _publishStep, _runStep }) s.IsVisible = false;

        _back.Classes.Add("ghost");
        _cancel.Classes.Add("ghost");
        _publishJump.Classes.Add("ghost");
        _next.Classes.Add("primary");
        _back.Click += (_, _) => { if (BackTarget() is { } step) GoTo(step); };
        _cancel.Click += (_, _) =>
        {
            // Once the writes are done the same button closes with the outcome.
            if (_step == Step.Run && _runCts is null) { _tcs.TrySetResult(_outcome); return; }
            Cancel();
        };
        _publishJump.Click += (_, _) => GoTo(Step.Publish);
        _next.Click += (_, _) => OnNext();

        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 16, 0, 0) };
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _cancel, _publishJump, _next }
        };
        Grid.SetColumn(right, 2);
        buttons.Children.Add(_back);
        buttons.Children.Add(right);

        _status.Margin = new Thickness(0, 8, 0, 0);
        var body = new ScrollViewer
        {
            MaxHeight = 470,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = new StackPanel { Children = { _fileStep, _whereStep, _publishStep, _runStep } }
        };
        _subtitle.Margin = new Thickness(0, 2, 0, 12);
        _root.Child = new StackPanel { Children = { title, _stepLabel, _subtitle, body, _status, buttons } };
        _root.Classes.Add("dialog");
        _root.KeyDown += (_, e) => { if (e.Key == Key.Escape) { Cancel(); e.Handled = true; } };

        // defaults
        _filling = true;
        if (_spec.HostBundleKind is { } bundleKind)
        {
            foreach (var kind in ContentBundleService.Kinds)
                _hostBundleKind.Items.Add(new ComboBoxItem { Content = ContentBundleService.KindLabel(kind), Tag = kind });
            _hostBundleKind.SelectedItem = _hostBundleKind.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => (BundleKind?)i.Tag == bundleKind);
            _hostRoot.Text = BundleTargets.DefaultFor(bundleKind);
        }
        _hostVersion.Text = "1.0.0";
        _filling = false;

        if (_request.PrePickedPath is { Length: > 0 } dropped) AcceptSource(dropped, skipAhead: true);
        else GoTo(Step.File);
    }

    private void BuildPublish()
    {
        _hostBox.IsCheckedChanged += (_, _) =>
        {
            if (_hostBox.IsChecked == true && _hostName.Text?.Trim().Length == 0 && _sourcePath is { } path)
            {
                _hostNameSeed = Path.GetFileNameWithoutExtension(
                    Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
                _hostName.Text = _hostNameSeed;
            }
            _hostForm.IsVisible = _hostBox.IsChecked == true;
            UpdateChrome();
        };
        _hostForm.IsVisible = false;
        _hostBlocked.Margin = new Thickness(28, 0, 0, 8);

        foreach (var box in new[] { _hostName, _hostSummary, _hostMc, _hostVersion, _hostRoot, _hostDescription, _hostChangelog })
            box.TextChanged += (_, _) => UpdateChrome();
        _loaders.Changed += UpdateChrome;
        _hostBundleKind.SelectionChanged += (_, _) =>
        {
            if (_filling) return;
            if ((_hostBundleKind.SelectedItem as ComboBoxItem)?.Tag is BundleKind kind)
            {
                _filling = true;
                _hostRoot.Text = BundleTargets.DefaultFor(kind);
                _filling = false;
            }
            UpdateChrome();
        };

        _hostForm.Margin = new Thickness(0, 6, 0, 0);
        _hostForm.Children.Add(Two(HostedUi.Field("Name", _hostName),
            HostedUi.Field("Who Can See It", _hostVisibility)));
        _hostForm.Children.Add(HostedUi.Field("One-Line Summary", _hostSummary, "What the browse list shows under the name"));
        _hostForm.Children.Add(HostedUi.Field(_spec.SingleMcVersion ? "Minecraft Version" : "Minecraft Versions", _hostMc,
            "Comma-separated, e.g. 1.21.1, 1.21 - it decides which instances are offered this"));
        _hostForm.Children.Add(HostedUi.Field("Description", _hostDescription, "The long text on its page - Markdown is rendered"));
        if (_spec.WantsLoaders)
            _hostForm.Children.Add(HostedUi.Field("Loaders", _loaders.Row));
        if (_spec.HostBundleKind is not null)
            _hostForm.Children.Add(Two(
                HostedUi.Field("Published As", _hostBundleKind,
                    "Only what gets published changes - the copy that goes into your instances follows the page you started from"),
                HostedUi.Field("Unpacks Into", _hostRoot,
                    "A folder inside the instance, e.g. config or kubejs. Never an absolute path.")));
        _hostForm.Children.Add(_spec.WantsChannel
            ? Two(HostedUi.Field("Version", _hostVersion, "What collaborators see in the version list, e.g. 1.2.0"),
                  HostedUi.Field("Release Channel", _hostChannel))
            : HostedUi.Field("Version", _hostVersion, "What collaborators see in the version list, e.g. 1.2.0"));
        _hostForm.Children.Add(HostedUi.Field("What Changed", _hostChangelog,
            "Optional, but it is the only thing that tells somebody whether to take this version"));

        _publishStep.Children.Add(_hostBox);
        _publishStep.Children.Add(_hostBlocked);
        _publishStep.Children.Add(_hostForm);
    }

    private static Grid Two(Control a, Control b)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*") };
        Grid.SetColumn(b, 2);
        g.Children.Add(a);
        g.Children.Add(b);
        return g;
    }

    // ── step 1: the file ─────────────────────────────────────────────────────

    private async void OnPickFile(object? sender, RoutedEventArgs e)
    {
        try
        {
            var top = TopLevel.GetTopLevel(_root);
            if (top is null) return;
            var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"Choose the {_spec.LowerNoun} to import",
                AllowMultiple = false,
                FileTypeFilter = FileTypes(_spec.FileFilter)
            });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } p) AcceptSource(p, skipAhead: false);
        }
        catch (Exception ex) { AppLog.LogError(nameof(ImportContentCard), ex); }
    }

    private async void OnPickFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            var top = TopLevel.GetTopLevel(_root);
            if (top is null) return;
            var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = $"Choose the {_spec.LowerNoun} folder to import",
                AllowMultiple = false
            });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } p) AcceptSource(p, skipAhead: false);
        }
        catch (Exception ex) { AppLog.LogError(nameof(ImportContentCard), ex); }
    }

    /// <summary>The Windows filter string ("Name|*.a;*.b|All|*") as picker file types.</summary>
    private static List<FilePickerFileType> FileTypes(string filter)
    {
        var parts = filter.Split('|');
        var list = new List<FilePickerFileType>();
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            var patterns = parts[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => p is "*.*" ? "*" : p).ToList();
            list.Add(new FilePickerFileType(parts[i]) { Patterns = patterns });
        }
        if (!list.Any(t => t.Patterns?.Contains("*") == true)) list.Add(FilePickerFileTypes.All);
        return list;
    }

    /// <summary>The single file or folder in a drag payload. Several at once are ignored; a folder
    /// only counts for kinds whose row allows one.</summary>
    private string? DroppedPath(DragEventArgs e)
    {
        if (!InstanceTabsUi.CarriesFiles(e)) return null;
        var files = InstanceTabsUi.DroppedPaths(e);
        if (files.Count != 1) return null;
        if (File.Exists(files[0])) return files[0];
        return _spec.AllowsFolder && Directory.Exists(files[0]) ? files[0] : null;
    }

    private void AcceptSource(string path, bool skipAhead)
    {
        _sourceIsFolder = Directory.Exists(path);
        if (!_sourceIsFolder && !File.Exists(path))
        {
            Status($"{Path.GetFileName(path)} is not there any more.", true);
            return;
        }

        _sourcePath = path;
        _ticksSeeded = false;
        _fileName.Text = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        _fileMeta.Text = _sourceIsFolder ? "Folder" : "Reading...";
        Status(null, false);

        // Seed the hosting name from the file, never over a name the user typed.
        if (string.IsNullOrWhiteSpace(_hostName.Text) || _hostName.Text == _hostNameSeed)
        {
            _hostNameSeed = Path.GetFileNameWithoutExtension(_fileName.Text);
            _hostName.Text = _hostNameSeed;
        }

        _ = DescribeSourceAsync(path, _sourceIsFolder);

        if (skipAhead && _spec.WantsInstanceStep) GoTo(Step.Where);
        else GoTo(Step.File);
    }

    private async Task DescribeSourceAsync(string path, bool isFolder)
    {
        string meta;
        string? warning;
        try
        {
            (meta, warning) = await Task.Run(() =>
            {
                var size = isFolder ? 0L : SafeLength(path);
                var label = isFolder ? "Folder" : ContentBundleService.FormatSize(size);
                if (!isFolder && _spec.CanHost && size > _spec.MaxHostBytes)
                    label += $" · too large to publish (the server accepts up to "
                           + $"{ContentBundleService.FormatSize(_spec.MaxHostBytes)})";
                return (label, SanityWarning(path, isFolder));
            });
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ImportContentCard), ex);
            meta = isFolder ? "Folder" : "";
            warning = null;
        }

        if (!string.Equals(path, _sourcePath, StringComparison.Ordinal)) return;
        _fileMeta.Text = meta;
        _fileWarning.Text = warning ?? "";
        _fileWarning.IsVisible = warning is not null;
        UpdateChrome();
    }

    private static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
    }

    /// <summary>Null when the source looks like the kind the page asked for, else one sentence saying
    /// what is missing. Only a warning, never a refusal.</summary>
    private string? SanityWarning(string path, bool isFolder)
    {
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        switch (_spec.Kind)
        {
            case ImportContentKind.Mod:
                if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                    return $"{name} is not a .jar. Minecraft only loads jars out of mods/, so this will "
                         + "sit there doing nothing unless you know otherwise.";
                return HasAnyEntry(path, "fabric.mod.json", "META-INF/mods.toml", "META-INF/neoforge.mods.toml",
                                   "quilt.mod.json", "mcmod.info")
                    ? null
                    : $"No mod metadata was found in {name}. Loaders identify a mod by that file, so this "
                    + "one may be a library or a coremod - or may not be a mod at all.";

            case ImportContentKind.ResourcePack:
            case ImportContentKind.DataPack:
                return (isFolder ? File.Exists(Path.Combine(path, "pack.mcmeta")) : HasAnyEntry(path, "pack.mcmeta"))
                    ? null
                    : $"No pack.mcmeta was found in {name}. Minecraft ignores a pack without one and says "
                    + "nothing about it.";

            case ImportContentKind.ShaderPack:
                return (isFolder ? Directory.Exists(Path.Combine(path, "shaders")) : HasEntryUnder(path, "shaders/"))
                    ? null
                    : $"{name} has no shaders/ folder inside it, which is where Iris and OptiFine look.";

            case ImportContentKind.World:
                if (isFolder)
                    return WorldService.IsWorldFolder(path) ? null
                        : $"{name} has no level.dat in it, so it may not be a save.";
                return WorldService.ZipContainsWorld(path) ? null
                    : $"No level.dat was found near the top of {name}, so this may not be a world archive. "
                    + "The import will say so if it turns out not to be one.";

            case ImportContentKind.Modpack:
                return name.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : $"{name} is neither a .mrpack nor a CurseForge .zip, which are the two formats the "
                    + "importer understands.";

            default:
                return null;
        }
    }

    private static bool HasAnyEntry(string archivePath, params string[] entries)
    {
        try
        {
            using var zip = ZipFile.OpenRead(archivePath);
            return entries.Any(e => zip.GetEntry(e) is not null);
        }
        catch { return true; }
    }

    private static bool HasEntryUnder(string archivePath, string prefix)
    {
        try
        {
            using var zip = ZipFile.OpenRead(archivePath);
            return zip.Entries.Any(e => e.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }
        catch { return true; }
    }

    // ── step 2: where it goes ────────────────────────────────────────────────

    private void OnLibraryOnlyChanged()
    {
        if (_filling) return;
        var libraryOnly = _libraryOnly.IsChecked == true;
        if (libraryOnly) foreach (var row in _rows) row.IsChecked = false;
        RenderTargets();
        _targetList.IsEnabled = !libraryOnly;
        _selectAll.IsEnabled = !libraryOnly;
        _selectNone.IsEnabled = !libraryOnly;
        UpdateChrome();
    }

    private void SetAllTargets(bool value)
    {
        foreach (var row in _rows) row.IsChecked = value && row.CanTake;
        if (value) SetLibraryOnly(false);
        RenderTargets();
        UpdateChrome();
    }

    private void SetLibraryOnly(bool value)
    {
        _filling = true;
        _libraryOnly.IsChecked = value;
        _filling = false;
        _targetList.IsEnabled = !value;
        _selectAll.IsEnabled = !value;
        _selectNone.IsEnabled = !value;
    }

    private async Task RefreshTargetsAsync()
    {
        _inspectCts?.Cancel();
        var cts = new CancellationTokenSource();
        _inspectCts = cts;
        var ct = cts.Token;

        var states = new Dictionary<Guid, LibraryTargetState>();
        if (_spec.LibraryApplies && _spec.ResolveLibraryKind() is { } libraryKind
            && _sourcePath is { } path && _request.Packs.Count > 0)
        {
            try
            {
                var item = LibraryItemFor(libraryKind, path);
                foreach (var state in await App.State.Library.InspectAsync(item, _request.Packs, ct))
                    states[state.PackId] = state;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { AppLog.LogError(nameof(ImportContentCard), ex); }
        }

        if (ct.IsCancellationRequested) return;
        await RefreshAlwaysOnAsync();
        if (ct.IsCancellationRequested) return;
        BuildTargetRows(states);
    }

    private async Task RefreshAlwaysOnAsync()
    {
        if (_spec.Kind != ImportContentKind.ResourcePack || _alwaysOnRead) return;
        _alwaysOnRead = true;
        try
        {
            var packs = _request.Packs;
            _alwaysOn = await Task.Run(() => packs
                .Select(p => (p.Id, Folder: GlobalPackService.DefaultTarget(
                    App.State.GlobalPacks.FoldersFor(p.Id, p.Name, p.MinecraftVersion, GlobalPackKind.Resource))))
                .Where(t => t.Folder is not null)
                .ToDictionary(t => t.Id, t => t.Folder!));
        }
        catch (Exception ex) { AppLog.LogError(nameof(ImportContentCard), ex); }

        _alwaysOnCard.IsVisible = _alwaysOn.Count > 0;
        var mods = _alwaysOn.Values.Select(f => f.LoadedByLabel).Distinct().ToList();
        _alwaysOnNote.Text = _alwaysOn.Count == 0 ? ""
            : $"Instead of resourcepacks/, a ticked instance that has {string.Join(" or ", mods)} gets it in "
            + "that mod's folder: on in every world and not in the game's pack list. The others get it the "
            + "usual way.";
    }

    private static LibraryItem LibraryItemFor(LibraryKind kind, string path)
    {
        var fileName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var key = ContentLibraryService.KeyFor(kind, fileName);
        if (App.State.Library.Find(key) is { } existing) return existing;

        return new LibraryItem(
            Key: key,
            Kind: kind,
            FileName: fileName,
            Path: path,
            DisplayName: Path.GetFileNameWithoutExtension(fileName),
            IsFolder: Directory.Exists(path),
            SizeBytes: SafeLength(path),
            AddedAt: DateTimeOffset.Now,
            LastModified: DateTimeOffset.Now,
            KeepLocal: false,
            AppliedTo: [],
            OriginPath: path,
            Source: null,
            ProjectId: null,
            VersionId: null,
            VersionNumber: null);
    }

    private void BuildTargetRows(Dictionary<Guid, LibraryTargetState> states)
    {
        var ticked = _rows.Where(r => r.IsChecked).Select(r => r.Pack.Id).ToHashSet();

        _rows = _request.Packs
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(pack =>
            {
                var note = states.TryGetValue(pack.Id, out var state)
                    ? state.StateLabel
                    : $"will be added to {_spec.InstanceFolder}/";
                if (states.TryGetValue(pack.Id, out var s) && s.LoaderMissing)
                    note += " · nothing in this instance can load one yet";
                if (_alwaysOn.TryGetValue(pack.Id, out var always))
                    note += $" · has {always.LoadedByLabel}";
                return new ImportTargetRow(pack, note, canTake: true, hint: $"Put this {_spec.LowerNoun} into {pack.Name}");
            })
            .ToList();

        if (!_ticksSeeded)
        {
            var preferred = _request.PreferredPackId ?? (_request.Packs.Count == 1 ? _request.Packs[0].Id : null);
            foreach (var row in _rows) row.IsChecked = ticked.Contains(row.Pack.Id) || row.Pack.Id == preferred;
            _ticksSeeded = true;
        }
        else
        {
            foreach (var row in _rows) row.IsChecked = ticked.Contains(row.Pack.Id);
        }

        RenderTargets();
        UpdateChrome();
    }

    private void RenderTargets()
    {
        _targetList.Children.Clear();
        foreach (var row in _rows)
        {
            var box = new CheckBox { IsChecked = row.IsChecked, IsEnabled = row.CanTake };
            ToolTip.SetTip(box, row.Hint);
            var name = new TextBlock { Text = row.Name };
            var note = Txt(row.Note, "caption");
            box.Content = new StackPanel { Children = { name, note } };
            box.IsCheckedChanged += (_, _) =>
            {
                row.IsChecked = box.IsChecked == true;
                if (row.IsChecked && _libraryOnly.IsChecked == true) SetLibraryOnly(false);
                UpdateTargetCount();
                UpdateChrome();
            };
            _targetList.Children.Add(box);
        }

        var empty = _rows.Count == 0;
        _targetNote.Text = empty
            ? _spec.LibraryCanHold
                ? $"You have no instances yet. The {_spec.LowerNoun} can still be imported now, and "
                + "you can hand it to an instance the moment you make one."
                : $"You have no instances yet, and a {_spec.LowerNoun} lives inside one. Make an instance "
                + "first and this import will have somewhere to go."
            : "";
        _targetNote.IsVisible = empty;
        UpdateTargetCount();
    }

    private void UpdateTargetCount()
    {
        var ticks = _rows.Count(r => r.IsChecked);
        _targetCount.Text = _rows.Count == 0
            ? ""
            : ticks == 0 ? $"{_rows.Count} instance(s) · none ticked"
            : $"{ticks} of {_rows.Count} ticked";
    }

    // ── step 3: publish it online ────────────────────────────────────────────

    private bool Hosting => _spec.CanHost && _hostBox.IsEnabled && _hostBox.IsChecked == true;

    private void ApplyHostAvailability()
    {
        string? why = null;
        if (!_spec.CanHost)
            why = $"A {_spec.LowerNoun} is not something the server hosts - importing one makes an "
                + "instance, and an instance is shared by inviting people to it.";
        else if (App.State.IsOffline)
            why = $"Publishing needs the server, and it is not answering ({App.State.OfflineReason}). "
                + $"The {_spec.LowerNoun} will still be imported locally - publish it later from its page.";

        _hostBox.IsEnabled = why is null;
        ToolTip.SetTip(_hostBox, why ?? $"Put this {_spec.LowerNoun} on CloudLauncher as well");
        _hostBlocked.Text = why ?? "";
        _hostBlocked.IsVisible = why is not null;
        if (why is not null) _hostBox.IsChecked = false;
    }

    private string? HostFormProblem()
    {
        if (!Hosting) return null;
        if (string.IsNullOrWhiteSpace(_hostName.Text)) return $"Give the {_spec.LowerNoun} a name to publish it under.";
        if (string.IsNullOrWhiteSpace(_hostVersion.Text)) return "Give the first version a name, e.g. 1.0.0.";
        if (_spec.WantsLoaders && _loaders.Csv() is null) return "Tick at least one loader - a build with none matches no instance.";
        if (_spec.HostBundleKind is not null && (_hostBundleKind.SelectedItem as ComboBoxItem)?.Tag is BundleKind kind)
        {
            BundleSafePath.NormalizeRoot(kind, (_hostRoot.Text ?? "").Trim(), out var rootError);
            if (rootError is not null) return $"That folder will not work - {rootError}.";
        }
        return null;
    }

    private static string? Trimmed(TextBox box) => box.Text?.Trim() is { Length: > 0 } text ? text : null;

    // ── navigation ───────────────────────────────────────────────────────────

    private void GoTo(Step step)
    {
        _step = step;
        _fileStep.IsVisible = step == Step.File;
        _whereStep.IsVisible = step == Step.Where;
        _publishStep.IsVisible = step == Step.Publish;
        _runStep.IsVisible = step == Step.Run;

        if (step == Step.Where) _ = RefreshTargetsAsync();
        if (step == Step.Publish) ApplyHostAvailability();
        UpdateChrome();
    }

    private Step? BackTarget() => _step switch
    {
        Step.Where when !_request.SourceIsFixed => Step.File,
        Step.Publish when _spec.WantsInstanceStep => Step.Where,
        Step.Publish when !_request.SourceIsFixed => Step.File,
        _ => null
    };

    private void OnNext()
    {
        switch (_step)
        {
            case Step.File when _spec.WantsInstanceStep: GoTo(Step.Where); break;
            case Step.File: _ = RunAsync(); break;
            case Step.Where: _ = RunAsync(); break;
            case Step.Publish: _ = RunAsync(); break;
            case Step.Run: _tcs.TrySetResult(_outcome); break;
        }
    }

    private void UpdateChrome()
    {
        var libraryOnly = _libraryOnly.IsChecked == true;
        var ticks = _rows.Count(r => r.IsChecked);
        var hostProblem = HostFormProblem();
        var importVerb = Hosting ? "Import and Publish" : "Import";
        string? blocked = null;

        switch (_step)
        {
            case Step.File:
                _stepLabel.Text = "The File";
                _subtitle.Text = _spec.AllowsFolder
                    ? $"Pick the {_spec.LowerNoun} you already have - an archive or an unpacked folder."
                    : $"Pick the {_spec.LowerNoun} you already have.";
                _next.Content = _spec.WantsInstanceStep ? "Next" : importVerb;
                blocked = _sourcePath is null ? "Choose the file to import first." : hostProblem;
                break;

            case Step.Where:
                _stepLabel.Text = "Where It Goes";
                _subtitle.Text = "Tick every instance that should get it. Nothing is switched on - the "
                               + "file is only put where the game looks for it.";
                _next.Content = importVerb;
                if (_rows.Count == 0 && !_spec.LibraryCanHold)
                    blocked = $"Make an instance first - a {_spec.LowerNoun} lives inside one.";
                else if (!libraryOnly && ticks == 0)
                    blocked = _spec.LibraryCanHold
                        ? "Tick an instance, or choose not to put it in one yet."
                        : "Tick at least one instance.";
                else blocked = hostProblem;
                break;

            case Step.Publish:
                _stepLabel.Text = "Publish It Online";
                _subtitle.Text = _spec.HostBundleKind is not null
                    ? "Optional. Publishing gives collaborators, teams and share links something to point at."
                    : "Optional. Publishing gives the people and teams you share it with something to download.";
                _next.Content = importVerb;
                blocked = hostProblem;
                break;

            case Step.Run:
                _stepLabel.Text = _runCts is null ? "Done" : "Doing It";
                _subtitle.Text = "";
                _next.Content = "Done";
                if (_runCts is not null) blocked = "Still working...";
                break;
        }

        _next.IsEnabled = blocked is null;
        ToolTip.SetTip(_next, blocked ?? _next.Content as string);

        _back.IsVisible = BackTarget() is not null;
        _publishJump.IsVisible = _spec.CanHost && _step is Step.File or Step.Where;
        _publishJump.IsEnabled = _sourcePath is not null;
        ToolTip.SetTip(_publishJump, _sourcePath is null
            ? "Choose the file first."
            : $"Also put this {_spec.LowerNoun} on CloudLauncher");
        _cancel.Content = _step == Step.Run && _runCts is null ? "Close" : "Cancel";
        _cancel.IsEnabled = _runCts is null;

        _libraryOnly.IsEnabled = _spec.LibraryCanHold;
        _libraryOnlyNote.Text =
            _spec.LibraryApplies
                ? "One copy, kept outside every instance. Hand it to instances whenever you like."
            : _spec.LibraryCanHold
                ? _spec.Kind == ImportContentKind.World
                    ? "Kept as a template. A save is never shared between instances - two copies of "
                    + "Minecraft writing one set of region files is corruption, not a merge - so each "
                    + "instance that wants it gets its own copy from here."
                    : "Kept as the original. Each instance that wants it gets the files unpacked into "
                    + "it from here."
                : $"The launcher cannot keep {_spec.LowerPluralNoun} on their own, so this one goes "
                + "straight into the instances you tick.";
        ToolTip.SetTip(_libraryOnly, _spec.LibraryCanHold
            ? "Keep it, and put it in an instance whenever you like"
            : _libraryOnlyNote.Text);
    }

    private void Status(string? text, bool danger) => HostedUi.SetLine(_status, text, danger);

    // ── step 4: do it ────────────────────────────────────────────────────────

    private async Task RunAsync()
    {
        if (_runCts is not null || _sourcePath is not { } path) return;

        _runCts = new CancellationTokenSource();
        var ct = _runCts.Token;
        GoTo(Step.Run);
        _runBar.IsVisible = true;
        _receipt.Text = "";
        _receiptExtra.IsVisible = false;

        var targets = _rows.Where(r => r.IsChecked).Select(r => r.Pack).ToList();
        if (_libraryOnly.IsChecked == true) targets.Clear();

        var placed = 0;
        var library = false;
        var summary = "";
        Guid? hostedId = null;
        string? trouble = null;

        try { (placed, library, summary) = await PlaceAsync(path, targets, ct); }
        catch (OperationCanceledException) { summary = "Import cancelled."; }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ImportContentCard), ex);
            summary = $"That {_spec.LowerNoun} could not be imported - {ContentBundleService.Explain(ex)}";
        }

        if (Hosting && !ct.IsCancellationRequested)
        {
            try { hostedId = await PublishAsync(path, ct); }
            catch (OperationCanceledException) { trouble = "The upload was cancelled."; }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(ImportContentCard), ex);
                trouble = "It was not published - " + ContentBundleService.Explain(ex);
            }
        }

        if (_tempZip is { } temp)
        {
            try { File.Delete(temp); } catch { /* a temp zip that outlives us is harmless */ }
            _tempZip = null;
        }

        foreach (var target in targets) ScanCaches.InvalidatePack(target.Id, _spec.Scope);

        var written = targets.Select(t => t.Id).ToList();
        if (_createdPackId is { } created) written.Add(created);
        _outcome = new ImportOutcome(placed, written, library, hostedId, summary);

        _runBar.IsVisible = false;
        _runLog.Text = "";
        _receipt.Text = summary;
        _receiptExtra.Text = trouble ?? "";
        _receiptExtra.IsVisible = trouble is not null;

        _runCts.Dispose();
        _runCts = null;
        UpdateChrome();
    }

    private void Log(string line) => Avalonia.Threading.Dispatcher.UIThread.Post(() => _runLog.Text = line);

    private async Task<(int Placed, bool Library, string Summary)> PlaceAsync(
        string path, List<PackSummary> targets, CancellationToken ct)
    {
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        if (_spec.Kind == ImportContentKind.Modpack)
        {
            Log($"Creating an instance for {name}...");
            var created = await App.State.ModpackDownload.StartLocalFileImportAsync(
                path, Path.GetFileNameWithoutExtension(name), ct);
            _createdPackId = created.Id;
            return (0, false,
                $"Importing {name} as a new instance called {created.Name}. Its progress is on the "
                + "Instances page - it keeps going if you close this.");
        }

        LibraryItem? stored = null;
        if (_spec.ResolveLibraryKind() is { } libraryKind)
        {
            Log($"Adding {name}...");
            stored = await StoreInLibraryAsync(path, libraryKind, ct);
        }

        string? alwaysSummary = null;
        var alwaysPlaced = 0;
        if (_alwaysOnBox.IsChecked == true && _alwaysOn.Count > 0)
        {
            (alwaysPlaced, alwaysSummary, targets) = await PlaceAlwaysOnAsync(path, name, targets, stored, ct);
            if (targets.Count == 0)
                return (alwaysPlaced, stored is not null, alwaysSummary);
        }
        if (alwaysSummary is not null)
        {
            var (placedRest, libraryRest, summaryRest) = await PlaceRestAsync(path, name, targets, stored, ct);
            return (alwaysPlaced + placedRest, libraryRest, $"{alwaysSummary}  ·  {summaryRest}");
        }
        return await PlaceRestAsync(path, name, targets, stored, ct);
    }

    private async Task<(int Placed, string Summary, List<PackSummary> Remaining)> PlaceAlwaysOnAsync(
        string path, string name, List<PackSummary> targets, LibraryItem? stored, CancellationToken ct)
    {
        var rest = new List<PackSummary>();
        var done = new List<string>();
        var failed = new List<string>();
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            if (!_alwaysOn.TryGetValue(target.Id, out var folder)) { rest.Add(target); continue; }
            Log($"Putting {name} in {target.Name}'s always-on folder...");
            try
            {
                await Task.Run(() => App.State.GlobalPacks.Install(target.Id, target.Name, folder, path), ct);
                if (stored is not null)
                    App.State.ContentDefaults.SetChoice(target.Id, stored.Key, ContentDefaultChoice.Excluded);
                done.Add($"{target.Name} ({folder.LoadedByLabel})");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(ImportContentCard), ex);
                failed.Add($"{target.Name}: {ex.Message}");
            }
        }
        var summary = done.Count == 0
            ? $"Not made always on - {failed.FirstOrDefault() ?? "nothing to do"}"
            : $"{name} is always on in {string.Join(", ", done)}"
              + (failed.Count > 0 ? $"; {failed.Count} failed - {failed[0]}" : "");
        return (done.Count, summary, rest);
    }

    private async Task<(int Placed, bool Library, string Summary)> PlaceRestAsync(
        string path, string name, List<PackSummary> targets, LibraryItem? stored, CancellationToken ct)
    {
        if (stored is { } item && _spec.LibraryApplies)
        {
            if (targets.Count == 0)
                return (0, true,
                    $"{item.FileName} was added. No instance has it yet - hand it to one "
                    + "whenever you want it there.");

            Log($"Handing it to {targets.Count} instance(s)...");
            var result = await App.State.Library.ApplyAsync(
                [item], targets, replaceOwnCopy: false, new Progress<string>(Log), ct);
            return (result.Linked + result.Copied, true, result.Summary());
        }

        var library = stored is not null;
        if (targets.Count == 0)
            return (0, library, library
                ? $"{stored!.FileName} was added. Nothing was put in an instance - each one "
                + "that wants it gets its own copy from here."
                : _libraryNote is { } declined
                    ? $"Nothing happened - {declined}, and no instance was ticked."
                    : "No instance was ticked, so nothing was written.");

        var (placed, _, summary) = _spec.Kind switch
        {
            ImportContentKind.World => await PlaceWorldAsync(path, targets, ct),
            ImportContentKind.ShaderPack => await PlaceShadersAsync(path, name, targets, ct),
            ImportContentKind.ConfigBundle or ImportContentKind.KubeJsBundle or ImportContentKind.DataPack
                => await PlaceBundleAsync(path, name, targets, ct),
            _ => await CopyIntoInstancesAsync(path, name, targets, ct),
        };

        var prefix = library ? "Kept a copy for other instances" : _libraryNote;
        return (placed, library, prefix is null ? summary : $"{prefix}  ·  {summary}");
    }

    private async Task<LibraryItem?> StoreInLibraryAsync(string path, LibraryKind kind, CancellationToken ct)
    {
        _libraryNote = null;
        var source = _spec.Kind is ImportContentKind.ConfigBundle or ImportContentKind.KubeJsBundle
            ? await EnsureArchiveAsync(path, ct)
            : path;

        try
        {
            var item = await App.State.Library.AddAsync(source, kind, _request.DisplayName,
                _request.OriginSource, _request.OriginProjectId, _request.OriginVersionId,
                _request.OriginVersionNumber, ct);
            if (item is not null) return item;

            _libraryNote = $"the launcher did not keep a copy (it is not a {_spec.LowerNoun} as far as it can tell)";
            AppLog.Log("library", $"Declined {Path.GetFileName(source)} as a {kind}: it does not match "
                                + "that kind's own rule, so the import went straight to the instances.");
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ImportContentCard), ex);
            _libraryNote = "the launcher could not keep a copy - " + ContentBundleService.Explain(ex);
            return null;
        }
    }

    private async Task<(int Placed, bool Library, string Summary)> PlaceShadersAsync(
        string path, string name, List<PackSummary> targets, CancellationToken ct)
    {
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            Log($"Adding {name} to {target.Name}...");
            await App.State.Shaders.InstallAsync(target.Id, path, replace: false, ct);
        }
        return (targets.Count, false, Copied(name, targets));
    }

    private async Task<(int Placed, bool Library, string Summary)> PlaceWorldAsync(
        string path, List<PackSummary> targets, CancellationToken ct)
    {
        var label = Path.GetFileNameWithoutExtension(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var placed = 0;
        var failures = new List<string>();

        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            Log($"Importing {label} into {target.Name}...");
            try
            {
                var folder = _sourceIsFolder
                    ? await App.State.Worlds.ImportFolderAsync(path, target.Id, target.Name, null, ct)
                    : await App.State.Worlds.ImportZipAsync(path, target.Id, target.Name, label, null, ct);
                _placedWorldKey ??= WorldService.Key(target.Id, folder);
                placed++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(ImportContentCard), ex);
                failures.Add($"{target.Name}: {ex.Message}");
            }
        }

        var summary = placed == 0
            ? failures.Count > 0 ? $"Nothing was imported - {failures[0]}" : "Nothing to import."
            : $"{label} is in {placed} instance(s)"
              + (failures.Count > 0 ? $"  ·  {failures.Count} failed - {failures[0]}" : ".");
        return (placed, false, summary);
    }

    private async Task<(int Placed, bool Library, string Summary)> PlaceBundleAsync(
        string path, string name, List<PackSummary> targets, CancellationToken ct)
    {
        if (targets.Count == 0) return (0, false, "No instance was ticked, so nothing was written.");

        var kind = _spec.HostBundleKind ?? BundleKind.Other;
        var zip = await EnsureArchiveAsync(path, ct);
        var bundles = new ContentBundleService(App.State.Api, App.State.Settings, App.State.Packs);
        var log = new Progress<string>(Log);

        Log($"Unpacking {name} into {targets.Count} instance(s)...");
        var result = await Task.Run(
            () => bundles.InstallFromZip(zip, name, kind, _spec.InstanceFolder, targets, log, ct), ct);
        return (result.FilesWritten, false, result.Summary());
    }

    private async Task<(int Placed, bool Library, string Summary)> CopyIntoInstancesAsync(
        string path, string name, List<PackSummary> targets, CancellationToken ct)
    {
        if (targets.Count == 0) return (0, false, "No instance was ticked, so nothing was written.");
        if (!PathSafety.IsSafeFileName(name))
            return (0, false, $"Nothing was copied: \"{name}\" is not a name that works inside an instance.");

        var placed = 0;
        var failures = new List<string>();

        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            Log($"Copying {name} into {target.Name}...");
            try
            {
                await Task.Run(() =>
                {
                    App.State.Packs.EnsurePackFolder(target.Id, target.Name, target.IsShared);
                    var dir = PathSafety.ResolveInside(App.State.Packs.GameDir(target.Id, target.Name), _spec.InstanceFolder)
                              ?? throw new IOException($"'{_spec.InstanceFolder}' is not a folder inside the instance.");
                    Directory.CreateDirectory(dir);
                    var dest = ShaderPackService.NextFreePath(dir, name);
                    if (Directory.Exists(path)) CopyFolder(path, dest);
                    else File.Copy(path, dest);
                }, ct);
                placed++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(ImportContentCard), ex);
                failures.Add($"{target.Name}: {ex.Message}");
            }
        }

        var summary = placed == 0
            ? failures.Count > 0 ? $"Nothing was copied - {failures[0]}" : "Nothing to copy."
            : Copied(name, targets.Take(placed).ToList())
              + (failures.Count > 0 ? $"  ·  {failures.Count} failed - {failures[0]}" : "");
        return (placed, false, summary);
    }

    private string Copied(string name, List<PackSummary> targets) =>
        targets.Count == 1
            ? $"{name} is in {targets[0].Name}'s {_spec.InstanceFolder}/ folder."
            : $"{name} is in the {_spec.InstanceFolder}/ folder of {targets.Count} instances.";

    private static void CopyFolder(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        {
            if (PathSafety.ResolveInside(dest, Path.GetRelativePath(source, dir)) is { } target)
                Directory.CreateDirectory(target);
            else
                AppLog.Log(nameof(ImportContentCard), $"Left {dir} out: its name cannot be used inside an instance.");
        }
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            if (PathSafety.ResolveInside(dest, Path.GetRelativePath(source, file)) is { } target)
                File.Copy(file, target, overwrite: false);
            else
                AppLog.Log(nameof(ImportContentCard), $"Left {file} out: its name cannot be used inside an instance.");
        }
    }

    /// <summary>The single archive for this run: the chosen file itself, or a temporary zip of the
    /// chosen folder, built once and deleted at the end of the run.</summary>
    private async Task<string> EnsureArchiveAsync(string path, CancellationToken ct)
    {
        if (!_sourceIsFolder) return path;
        if (_tempZip is { } existing && File.Exists(existing)) return existing;

        var temp = Path.Combine(Path.GetTempPath(), $"cloudlauncher-import-{Guid.NewGuid():N}.zip");
        Log("Packing the folder...");
        await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            ZipFile.CreateFromDirectory(path, temp, CompressionLevel.Optimal, includeBaseDirectory: false);
        }, ct);
        _tempZip = temp;
        return temp;
    }

    // ── publishing ───────────────────────────────────────────────────────────

    /// <summary>Creates the item on the server and uploads its first version, then arranges for the
    /// new item's own page to open once the card is gone.</summary>
    private async Task<Guid?> PublishAsync(string path, CancellationToken ct)
    {
        var file = await EnsureArchiveAsync(path, ct);
        var size = SafeLength(file);
        if (size > _spec.MaxHostBytes)
            throw new InvalidOperationException(
                $"That file is {ContentBundleService.FormatSize(size)} and the server accepts up to "
                + $"{ContentBundleService.FormatSize(_spec.MaxHostBytes)}.");

        var fileName = Path.GetFileName(file);
        var name = (_hostName.Text ?? "").Trim();
        var summary = Trimmed(_hostSummary);
        var description = Trimmed(_hostDescription);
        var visibility = HostedUi.VisibilityOf(_hostVisibility);
        var mc = HostedUi.NormalizeCsv(_hostMc.Text);
        var loaders = _spec.WantsLoaders ? _loaders.Csv() : null;
        var version = (_hostVersion.Text ?? "").Trim();
        var changelog = Trimmed(_hostChangelog);
        var channel = _spec.WantsChannel ? HostedUi.ChannelOf(_hostChannel) : "release";

        var progress = new Progress<long>(sent => Log(size > 0
            ? $"Uploading {ContentBundleService.FormatSize(sent)} of {ContentBundleService.FormatSize(size)}..."
            : "Uploading..."));

        Log($"Creating {name} on CloudLauncher...");

        switch (_spec.Kind)
        {
            case ImportContentKind.Mod:
            {
                var created = await App.State.Api.CreateModAsync(
                    new CreateModRequest(name, summary, description, visibility, mc, loaders), ct);
                await App.State.Api.UploadModVersionAsync(created.Id, file,
                    new CreateModVersionRequest(version, changelog, channel, fileName, mc, loaders), ct, progress);
                AppLog.Log("mods", $"Published {created.Name} {version} from the import flow.");
                _openWhenClosed = () => _shell.Navigate(new ModDetailPage(created.Id));
                return created.Id;
            }

            case ImportContentKind.ResourcePack:
            {
                var created = await App.State.Api.CreateResourcePackAsync(
                    new CreateResourcePackRequest(name, summary, description, visibility, mc), ct);
                await App.State.Api.UploadResourcePackVersionAsync(created.Id, file,
                    new CreateResourcePackVersionRequest(version, changelog, channel, fileName, mc), ct, progress);
                AppLog.Log("resourcepacks", $"Published {created.Name} {version} from the import flow.");
                _openWhenClosed = () => _shell.Navigate(new HostedResourcePackPage(created.Id));
                return created.Id;
            }

            case ImportContentKind.World:
            {
                var single = mc?.Split(',').FirstOrDefault()?.Trim();
                var created = await App.State.Api.CreateSharedWorldAsync(
                    new CreateWorldRequest(name, summary, description, visibility,
                        string.IsNullOrWhiteSpace(single) ? null : single), ct);
                await App.State.Api.UploadSharedWorldVersionAsync(created.Id, file,
                    new CreateWorldVersionRequest(version, changelog, fileName, single), ct, progress);
                AppLog.Log("worlds", $"Published {created.Name} {version} from the import flow.");

                if (_placedWorldKey is { } key)
                {
                    App.State.Worlds.UpdateOverview(key, summary, description, visibility);
                    App.State.Worlds.LinkSharedWorld(key, created.Id);
                    _openWhenClosed = () => _shell.Navigate(new WorldDetailPage(key, created.Name));
                }
                return created.Id;
            }

            default:
            {
                var kind = (_hostBundleKind.SelectedItem as ComboBoxItem)?.Tag as BundleKind? ?? _spec.HostBundleKind ?? BundleKind.Other;
                var root = BundleSafePath.NormalizeRoot(kind, (_hostRoot.Text ?? "").Trim(), out var rootError);
                if (rootError is not null)
                    throw new InvalidOperationException($"That folder will not work - {rootError}.");

                var bundles = new ContentBundleService(App.State.Api, App.State.Settings, App.State.Packs);
                var created = await bundles.CreateAsync(
                    new CreateBundleRequest(kind, name, summary, description, visibility, root, mc, loaders), ct);
                await bundles.PublishVersionAsync(created.Id, file,
                    new CreateBundleVersionRequest(version, changelog, channel, fileName, mc, loaders),
                    progress, ct);
                AppLog.Log("bundles", $"Published {created.Name} {version} from the import flow.");
                _openWhenClosed = () => _shell.Navigate(new BundleDetailPage(created.Id, created.Name));
                return created.Id;
            }
        }
    }
}
