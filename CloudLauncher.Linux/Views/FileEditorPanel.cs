using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>
/// The built-in text editor for one instance's own files: mod configs, KubeJS scripts, server lists, anything
/// under the instance folder that is text (the Windows launcher's FileEditorPanel). A plain text editor rather
/// than a settings UI, since mod configs have no schema the launcher could know. TextFileService keeps the
/// encoding, BOM and line endings. Open files are tabs, remembered per instance; find and replace, go to line,
/// a notice when the file changes on disk or the game is running.
/// </summary>
public sealed class FileEditorPanel : UserControl
{
    private const int MaxRestoredFiles = 12;
    private const int MaxRecentFiles = 40;

    private Guid _packId;
    private string _packName = "";
    private readonly List<string> _roots = new();
    private readonly ObservableCollection<OpenDoc> _open = new();
    private OpenDoc? _current;
    private bool _suppress;
    private bool _initialized, _built;
    private readonly DispatcherTimer _diskWatch = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private CancellationTokenSource? _searchCts;

    // toolbar
    private readonly TextBlock _packLabel = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _save = new() { Content = "Save" };
    private readonly Button _saveAll = new() { Content = "Save All" };
    private readonly Button _revert = new() { Content = "Revert" };
    private readonly Button _recent = new();
    private readonly CheckBox _showAll = new() { Content = "All Files", VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _wrap = new() { Content = "Wrap", VerticalAlignment = VerticalAlignment.Center };

    // tree
    private readonly TextBox _treeSearch = new() { Watermark = "Search files..." };
    private readonly TreeView _tree = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly TextBlock _treeStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 6, 10, 8) };

    // editor
    private readonly ListBox _tabs = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly Border _runningBanner = new() { IsVisible = false, Padding = new Thickness(12, 9), BorderThickness = new Thickness(0, 0, 0, 1) };
    private readonly Border _diskBanner = new() { IsVisible = false, Padding = new Thickness(12, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
    private readonly TextBlock _diskBannerText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _findBar = new() { IsVisible = false, Padding = new Thickness(10, 6), BorderThickness = new Thickness(0, 0, 0, 1) };
    private readonly TextBox _findBox = new() { Watermark = "Find in this file..." };
    private readonly TextBox _replaceBox = new() { Watermark = "Replace with..." };
    private readonly CheckBox _matchCase = new() { Content = "Match Case", VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _replaceToggle = new() { Content = "Replace", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _findStatus = new() { MinWidth = 110, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly DockPanel _replaceRow = new() { IsVisible = false, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Border _goToBar = new() { IsVisible = false, Padding = new Thickness(10, 6), BorderThickness = new Thickness(0, 0, 0, 1) };
    private readonly TextBox _goToBox = new() { Width = 120, Watermark = "Line number" };
    private readonly TextBlock _goToHint = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };
    private readonly TextBlock _cursorLabel = new();
    private readonly TextBlock _syntaxLabel = new() { Margin = new Thickness(0, 0, 14, 0) };
    private readonly TextBlock _dirtyDot = new() { Text = "●", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), IsVisible = false };
    private readonly TextBlock _status = new() { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 14, 0) };
    private readonly TextBox _editor = new()
    {
        AcceptsReturn = true, AcceptsTab = true, IsVisible = false, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
        FontSize = 12, Padding = new Thickness(10, 8), VerticalContentAlignment = VerticalAlignment.Top
    };
    private readonly StackPanel _emptyHint = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420, Margin = new Thickness(24) };
    private readonly StackPanel _binaryPanel = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420, Margin = new Thickness(24), IsVisible = false };
    private readonly TextBlock _binaryTitle = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 6) };
    private readonly TextBlock _binaryBody = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _binaryMeta = new() { TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _openExternally = new() { Content = "Open with Desktop" };

    /// <summary>Raised after a file is written, with its full path.</summary>
    public event Action<string>? FileSaved;

    public FileEditorPanel(Guid packId, string packName)
    {
        _editor.FontFamily = InstancePage.MonoFont;
        BuildUi();
        Initialize(packId, packName);
        AttachedToVisualTree += (_, _) => OnAttached();
        DetachedFromVisualTree += (_, _) => OnDetached();
    }

    private void Initialize(Guid packId, string packName)
    {
        if (_initialized) return;
        _initialized = true;
        _packId = packId;
        _packName = packName;
        _packLabel.Text = packName;
        // An instance whose folder has not been created yet is a normal state, not an error.
        try
        {
            var gameDir = App.State.Packs.GameDir(packId, packName);
            var localDir = App.State.Packs.LocalDir(packId);
            if (Directory.Exists(gameDir)) _roots.Add(gameDir);
            if (Directory.Exists(localDir)) _roots.Add(localDir);
        }
        catch (Exception ex) { AppLog.Log("editor", $"No folder for pack {packId}: {ex.Message}"); }
    }

    // ── layout ───────────────────────────────────────────────────────────────

    private static void Dyn(AvaloniaObject target, AvaloniaProperty property, string key) => target.Bind(property, new DynamicResourceExtension(key));

    private static TextBlock Icon(string glyph, double size = 12)
    {
        var t = new TextBlock { Text = glyph, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        t.Classes.Add("icon");
        return t;
    }

    private static Button IconButton(string glyph, string tip, Action click)
    {
        var b = new Button { Content = glyph };
        b.Classes.Add("icon");
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private void BuildUi()
    {
        _save.Classes.Add("primary");
        _revert.Classes.Add("ghost");
        ToolTip.SetTip(_save, "Save this file (Ctrl+S)");
        ToolTip.SetTip(_saveAll, "Save every file with unsaved changes (Ctrl+Shift+S)");
        ToolTip.SetTip(_revert, "Throw away the changes to this file and reload it from disk");
        ToolTip.SetTip(_showAll, "Also list files the editor does not recognise as text (jars, images and world data stay hidden)");
        ToolTip.SetTip(_wrap, "Wrap long lines");
        _recent.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { Icon(""), new TextBlock { Text = "Recent", VerticalAlignment = VerticalAlignment.Center } } };
        ToolTip.SetTip(_recent, "Files you have edited in this instance before");
        _save.Click += async (_, _) => await GuardAsync(SaveCurrentAsync, "Could not save that file.");
        _saveAll.Click += async (_, _) => await GuardAsync(SaveAllAsync, "Could not save every file.");
        _revert.Click += (_, _) => { if (_current is { IsBinary: false }) ReloadCurrentFromDisk(false); };
        _recent.Click += (_, _) => ShowRecent();
        _showAll.IsCheckedChanged += (_, _) => { if ((_treeSearch.Text ?? "").Trim().Length > 0) _ = RunSearchAsync(); else BuildTree(); };
        _wrap.IsCheckedChanged += (_, _) => _editor.TextWrapping = _wrap.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;

        var toolbar = new Border { Padding = new Thickness(12, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
        Dyn(toolbar, Border.BackgroundProperty, "Surface1Brush");
        Dyn(toolbar, Border.BorderBrushProperty, "BorderBrush");
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
        {
            _save, _saveAll, _revert,
            IconButton("", "Show this file in the file manager", () =>
            {
                var target = _current?.Path ?? _roots.FirstOrDefault();
                if (target is not null && !SafeLaunch.RevealFile(target)) _status.Text = "Could not open the file manager.";
            })
        } };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { _packLabel, _recent, _showAll, _wrap } };
        DockPanel.SetDock(right, Dock.Right);
        toolbar.Child = new DockPanel { Children = { right, left } };

        // file tree
        _tree.ItemTemplate = new FuncTreeDataTemplate<FileNode>((n, _) =>
        {
            var glyph = Icon(n.Glyph, 11);
            glyph.Margin = new Thickness(0, 0, 7, 0);
            Dyn(glyph, TextBlock.ForegroundProperty, n.IsFolder ? "AccentBrush" : "TextTertiaryBrush");
            var name = new TextBlock { Text = n.Name, VerticalAlignment = VerticalAlignment.Center };
            Dyn(name, TextBlock.ForegroundProperty, n.IsFolder ? "TextPrimaryBrush" : "TextSecondaryBrush");
            var suffix = new TextBlock { Text = n.Suffix, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            suffix.Classes.Add("caption");
            return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2), Children = { glyph, name, suffix } };
        }, n => n.Children);
        _tree.AddHandler(TreeViewItem.ExpandedEvent, (object? _, RoutedEventArgs e) =>
        {
            if ((e.Source as Control)?.DataContext is FileNode { IsFolder: true } node) node.LoadChildren(ShowAll);
        });
        _tree.SelectionChanged += (_, _) =>
        {
            if (_tree.SelectedItem is FileNode { IsFolder: false } node && node.FullPath.Length > 0) OpenFile(node.FullPath);
        };
        _treeSearch.TextChanged += (_, _) =>
        {
            if ((_treeSearch.Text ?? "").Trim().Length == 0) { _searchCts?.Cancel(); BuildTree(); }
            else _ = RunSearchAsync();
        };
        _treeSearch.KeyDown += (_, e) => { if (e.Key == Key.Escape) { _treeSearch.Text = ""; e.Handled = true; } };
        ToolTip.SetTip(_treeSearch, "Filter by file name. Searches the whole instance.");
        _treeStatus.Classes.Add("caption");
        var treeSearchHost = new Border { Padding = new Thickness(8, 7), BorderThickness = new Thickness(0, 0, 0, 1), Child = _treeSearch };
        Dyn(treeSearchHost, Border.BorderBrushProperty, "BorderSubtleBrush");
        var treePane = new DockPanel();
        Dyn(treePane, DockPanel.BackgroundProperty, "Surface1Brush");
        DockPanel.SetDock(treeSearchHost, Dock.Top);
        DockPanel.SetDock(_treeStatus, Dock.Bottom);
        treePane.Children.Add(treeSearchHost);
        treePane.Children.Add(_treeStatus);
        treePane.Children.Add(_tree);

        // open tabs
        _tabs.ItemsSource = _open;
        _tabs.ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal });
        _tabs.ItemTemplate = new FuncDataTemplate<OpenDoc>((doc, _) =>
        {
            if (doc is null) return new Control();
            var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis };
            title.Bind(TextBlock.TextProperty, new Binding(nameof(OpenDoc.TabTitle)));
            var close = new Button { Content = "", FontSize = 8, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(3), MinWidth = 0, MinHeight = 0, Tag = doc };
            close.Classes.Add("icon");
            ToolTip.SetTip(close, "Close");
            close.Click += async (_, e) => { e.Handled = true; await GuardAsync(() => CloseTabAsync(doc), "Could not close that tab."); };
            return new StackPanel { Orientation = Orientation.Horizontal, Children = { title, close } };
        });
        _tabs.SelectionChanged += (_, _) => OnTabChanged();
        var tabsHost = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = _tabs } };
        Dyn(tabsHost, Border.BackgroundProperty, "Surface2Brush");
        Dyn(tabsHost, Border.BorderBrushProperty, "BorderSubtleBrush");

        // banners
        var warn = Icon("", 14);
        Dyn(warn, TextBlock.ForegroundProperty, "WarningBrush");
        warn.Margin = new Thickness(0, 0, 10, 0);
        var runText = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "This instance is running. Minecraft read its configs at startup and writes them back when it exits, so an edit made now is likely to be overwritten." };
        runText.Classes.Add("caption");
        _runningBanner.Child = new DockPanel { Children = { warn, runText } };
        Dyn(_runningBanner, Border.BackgroundProperty, "Surface2Brush");
        Dyn(_runningBanner, Border.BorderBrushProperty, "WarningBrush");

        var warn2 = Icon("", 14);
        Dyn(warn2, TextBlock.ForegroundProperty, "WarningBrush");
        warn2.Margin = new Thickness(0, 0, 10, 0);
        var reload = new Button { Content = "Reload from Disk", Margin = new Thickness(10, 0, 0, 0) };
        ToolTip.SetTip(reload, "Throw away what is in the editor and read the file again");
        reload.Click += async (_, _) => await GuardAsync(ReloadFromDiskAsync, "Could not reload that file.");
        var keep = new Button { Content = "Keep Mine", Margin = new Thickness(8, 0, 0, 0) };
        ToolTip.SetTip(keep, "Leave the editor as it is. Saving will overwrite the version on disk.");
        keep.Click += (_, _) => KeepMine();
        var diskButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { reload, keep } };
        DockPanel.SetDock(diskButtons, Dock.Right);
        _diskBannerText.Classes.Add("caption");
        _diskBanner.Child = new DockPanel { Children = { diskButtons, warn2, _diskBannerText } };
        Dyn(_diskBanner, Border.BackgroundProperty, "Surface2Brush");
        Dyn(_diskBanner, Border.BorderBrushProperty, "WarningBrush");

        BuildFindBar();
        BuildGoToBar();

        // status strip under the text
        _cursorLabel.Classes.Add("caption");
        _syntaxLabel.Classes.Add("caption");
        _status.Classes.Add("caption");
        Dyn(_dirtyDot, TextBlock.ForegroundProperty, "WarningBrush");
        ToolTip.SetTip(_dirtyDot, "This file has unsaved changes");
        DockPanel.SetDock(_cursorLabel, Dock.Right);
        DockPanel.SetDock(_syntaxLabel, Dock.Right);
        DockPanel.SetDock(_dirtyDot, Dock.Left);
        var statusStrip = new Border { Padding = new Thickness(12, 6), BorderThickness = new Thickness(0, 1, 0, 0), Child = new DockPanel { Children = { _cursorLabel, _syntaxLabel, _dirtyDot, _status } } };
        Dyn(statusStrip, Border.BackgroundProperty, "Surface1Brush");
        Dyn(statusStrip, Border.BorderBrushProperty, "BorderBrush");

        // the editing surface
        Dyn(_editor, TextBox.ForegroundProperty, "TextPrimaryBrush");
        ScrollViewer.SetHorizontalScrollBarVisibility(_editor, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_editor, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        _editor.TextChanged += (_, _) => OnEditorTextChanged();
        _editor.PropertyChanged += (_, e) => { if (e.Property == TextBox.CaretIndexProperty) UpdateCursor(); };

        var hintGlyph = Icon("", 34);
        hintGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        Dyn(hintGlyph, TextBlock.ForegroundProperty, "TextTertiaryBrush");
        var hintTitle = new TextBlock { Text = "Pick a File to Edit", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 6) };
        hintTitle.Classes.Add("h3");
        var hintBody = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Text = "Configs, KubeJS scripts, server lists: anything text inside this instance. Changes are saved straight into the instance folder, so close the game first if it is running." };
        hintBody.Classes.Add("muted");
        _emptyHint.Children.Add(hintGlyph);
        _emptyHint.Children.Add(hintTitle);
        _emptyHint.Children.Add(hintBody);

        var binGlyph = Icon("", 34);
        binGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        Dyn(binGlyph, TextBlock.ForegroundProperty, "TextTertiaryBrush");
        _binaryTitle.Classes.Add("h3");
        _binaryBody.Classes.Add("muted");
        _binaryMeta.Classes.Add("caption");
        var reveal = new Button { Content = "Show in Folder" };
        reveal.Click += (_, _) => { if (_current is not null && !SafeLaunch.RevealFile(_current.Path)) _status.Text = "Could not open the file manager."; };
        _openExternally.Click += (_, _) => { if (_current is not null && !SafeLaunch.OpenFile(_current.Path)) _status.Text = "The desktop could not open that file."; };
        _binaryPanel.Children.Add(binGlyph);
        _binaryPanel.Children.Add(_binaryTitle);
        _binaryPanel.Children.Add(_binaryBody);
        _binaryPanel.Children.Add(_binaryMeta);
        _binaryPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 8, Margin = new Thickness(0, 16, 0, 0), Children = { reveal, _openExternally } });

        var surface = new Grid { Children = { _editor, _emptyHint, _binaryPanel } };
        Dyn(surface, Panel.BackgroundProperty, "Surface0Brush");

        var editorPane = new DockPanel();
        foreach (var (c, d) in new (Control, Dock)[] { (tabsHost, Dock.Top), (_runningBanner, Dock.Top), (_diskBanner, Dock.Top), (_findBar, Dock.Top), (_goToBar, Dock.Top), (statusStrip, Dock.Bottom) })
        {
            DockPanel.SetDock(c, d);
            editorPane.Children.Add(c);
        }
        editorPane.Children.Add(surface);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("300,5,*") };
        var splitter = new GridSplitter { Width = 5 };
        Dyn(splitter, GridSplitter.BackgroundProperty, "BorderBrush");
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(editorPane, 2);
        body.Children.Add(treePane);
        body.Children.Add(splitter);
        body.Children.Add(editorPane);

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        root.Children.Add(body);
        Content = root;
        RefreshStatus();
    }

    private void BuildFindBar()
    {
        Dyn(_findBar, Border.BackgroundProperty, "Surface2Brush");
        Dyn(_findBar, Border.BorderBrushProperty, "BorderSubtleBrush");
        _findStatus.Classes.Add("caption");
        var prev = IconButton("", "Previous match (Shift+F3)", () => FindStep(false));
        var next = IconButton("", "Next match (F3)", () => FindStep(true));
        var close = IconButton("", "Close the find bar (Esc)", HideFind);
        ToolTip.SetTip(_matchCase, "Treat upper and lower case as different");
        ToolTip.SetTip(_replaceToggle, "Show the replace row");
        ToolTip.SetTip(_findBox, "Search the text of the open file (Ctrl+F). F3 and Shift+F3 step through the matches.");
        var rightSide = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _replaceToggle, _matchCase, _findStatus, prev, next, close } };
        DockPanel.SetDock(rightSide, Dock.Right);
        _findBox.Margin = new Thickness(0, 0, 8, 0);
        _findBox.TextChanged += (_, _) => { UpdateFindStatus(); FindFrom(_editor.SelectionStart, true, true); };
        _matchCase.IsCheckedChanged += (_, _) => UpdateFindStatus();
        _findBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { HideFind(); e.Handled = true; }
            else if (e.Key == Key.Enter) { FindStep(!e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; }
        };
        _replaceToggle.IsCheckedChanged += (_, _) =>
        {
            _replaceRow.IsVisible = _replaceToggle.IsChecked == true;
            if (_replaceToggle.IsChecked == true) _replaceBox.Focus();
        };
        var replaceOne = new Button { Content = "Replace" };
        ToolTip.SetTip(replaceOne, "Replace the selected match and move to the next one");
        replaceOne.Click += (_, _) => ReplaceOnce();
        var replaceAll = new Button { Content = "Replace All" };
        ToolTip.SetTip(replaceAll, "Replace every match in this file");
        replaceAll.Click += (_, _) => ReplaceAll();
        var replaceButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { replaceOne, replaceAll } };
        DockPanel.SetDock(replaceButtons, Dock.Right);
        _replaceBox.Margin = new Thickness(0, 0, 10, 0);
        _replaceBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { HideFind(); e.Handled = true; }
            else if (e.Key == Key.Enter) { ReplaceOnce(); e.Handled = true; }
        };
        _replaceRow.Children.Add(replaceButtons);
        _replaceRow.Children.Add(_replaceBox);
        _findBar.Child = new StackPanel { Children = { new DockPanel { Children = { rightSide, _findBox } }, _replaceRow } };
    }

    private void BuildGoToBar()
    {
        Dyn(_goToBar, Border.BackgroundProperty, "Surface2Brush");
        Dyn(_goToBar, Border.BorderBrushProperty, "BorderSubtleBrush");
        _goToHint.Classes.Add("caption");
        var go = new Button { Content = "Go" };
        go.Click += (_, _) => GoToLine();
        var close = IconButton("", "Close (Esc)", HideGoTo);
        var rightSide = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { go, close } };
        DockPanel.SetDock(rightSide, Dock.Right);
        DockPanel.SetDock(_goToHint, Dock.Right);
        _goToBox.HorizontalAlignment = HorizontalAlignment.Left;
        _goToBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { HideGoTo(); e.Handled = true; }
            else if (e.Key == Key.Enter) { GoToLine(); e.Handled = true; }
        };
        _goToBar.Child = new DockPanel { Children = { rightSide, _goToHint, _goToBox } };
    }

    // ── lifetime ─────────────────────────────────────────────────────────────

    private void OnAttached()
    {
        App.State.Instances.StateChanged += OnInstanceStateChanged;
        _diskWatch.Tick -= OnDiskWatchTick;
        _diskWatch.Tick += OnDiskWatchTick;
        _diskWatch.Start();
        AddHandler(KeyDownEvent, OnKeys, RoutingStrategies.Tunnel);
        UpdateRunningBanner();
        if (_built) return;
        _built = true;
        BuildTree();
        RestoreSession();
        RefreshStatus();
    }

    private void OnDetached()
    {
        App.State.Instances.StateChanged -= OnInstanceStateChanged;
        _diskWatch.Stop();
        RemoveHandler(KeyDownEvent, OnKeys);
        _searchCts?.Cancel();
        SyncCurrentFromEditor();
        SaveSession();
    }

    private void OnKeys(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (ctrl && !shift && e.Key == Key.S) { _ = GuardAsync(SaveCurrentAsync, "Could not save that file."); e.Handled = true; }
        else if (ctrl && shift && e.Key == Key.S) { _ = GuardAsync(SaveAllAsync, "Could not save every file."); e.Handled = true; }
        else if (ctrl && e.Key == Key.F) { ShowFind(); e.Handled = true; }
        else if (ctrl && e.Key == Key.G) { ShowGoTo(); e.Handled = true; }
        else if (ctrl && e.Key == Key.W) { if (_current is { } doc) _ = GuardAsync(() => CloseTabAsync(doc), "Could not close that tab."); e.Handled = true; }
        else if (e.Key == Key.F3) { FindStep(!shift); e.Handled = true; }
    }

    private void OnInstanceStateChanged(Guid packId)
    {
        if (packId == _packId) Dispatcher.UIThread.Post(UpdateRunningBanner);
    }

    /// <summary>Editing a config while the game runs is allowed, but the game won't see the change and anything it
    /// writes on exit wins.</summary>
    private void UpdateRunningBanner()
    {
        var running = false;
        try { running = App.State.Instances.GetStatus(_packId) != MinecraftInstanceStatus.Idle; }
        catch (Exception ex) { AppLog.Log("editor", "Could not read the instance state: " + ex.Message); }
        _runningBanner.IsVisible = running;
    }

    private async Task GuardAsync(Func<Task> action, string sentence)
    {
        try { await action(); }
        catch (Exception ex) { Fail(sentence, ex); }
    }

    private async Task GuardAsync(Func<Task<bool>> action, string sentence)
    {
        try { await action(); }
        catch (Exception ex) { Fail(sentence, ex); }
    }

    private void Fail(string sentence, Exception ex)
    {
        AppLog.LogError("editor", ex);
        _status.Text = sentence;
    }

    // ── session and recent files ─────────────────────────────────────────────

    private string? SessionPath()
    {
        try { return Path.Combine(App.State.Packs.PackRoot(_packId), ".editor-session.json"); }
        catch (Exception) { return null; }
    }

    private void RestoreSession()
    {
        if (_roots.Count == 0) return;
        try
        {
            var paths = ReadSessionPaths();
            if (paths.Count == 0) paths = RecentsForThisInstance().Take(4).Reverse().ToList();
            var opened = 0;
            foreach (var path in paths.Where(File.Exists).Take(MaxRestoredFiles))
            {
                OpenFile(path, remember: false);
                opened++;
            }
            if (opened > 0) _status.Text = $"Reopened {opened} file(s) from last time.";
        }
        catch (Exception ex) { AppLog.Log("editor", "Could not restore the open files: " + ex.Message); }
    }

    private List<string> ReadSessionPaths()
    {
        try
        {
            var path = SessionPath();
            if (path is null || !File.Exists(path)) return new List<string>();
            return System.Text.Json.JsonSerializer.Deserialize<SessionFile>(File.ReadAllText(path))?.Open ?? new List<string>();
        }
        catch (Exception ex)
        {
            AppLog.Log("editor", "Could not read the editor session: " + ex.Message);
            return new List<string>();
        }
    }

    private void SaveSession()
    {
        try
        {
            var path = SessionPath();
            if (path is null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new SessionFile
            {
                Open = _open.Select(d => d.Path).Take(MaxRestoredFiles).ToList(),
                Active = _current?.Path
            }));
        }
        catch (Exception ex) { AppLog.Log("editor", "Could not remember the open files: " + ex.Message); }
    }

    private void RememberRecent(string path)
    {
        try
        {
            var settings = App.State.Settings;
            settings.RecentEditedFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            settings.RecentEditedFiles.Insert(0, path);
            if (settings.RecentEditedFiles.Count > MaxRecentFiles)
                settings.RecentEditedFiles.RemoveRange(MaxRecentFiles, settings.RecentEditedFiles.Count - MaxRecentFiles);
            settings.Save();
        }
        catch (Exception ex) { AppLog.Log("editor", "Could not record the recent file: " + ex.Message); }
    }

    private List<string> RecentsForThisInstance()
    {
        try { return App.State.Settings.RecentEditedFiles.Where(BelongsToThisInstance).Where(File.Exists).ToList(); }
        catch (Exception) { return new List<string>(); }
    }

    /// <summary>Compares on a folder boundary, not a raw prefix: "Skyblock" and "Skyblock2" would otherwise claim each other's files.</summary>
    private bool BelongsToThisInstance(string path) =>
        _roots.Any(root => path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal));

    private void ShowRecent()
    {
        var menu = new ContextMenu();
        var recents = RecentsForThisInstance().Take(15).ToList();
        if (recents.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Nothing yet. Files you open here get listed.", IsEnabled = false });
        foreach (var path in recents)
        {
            var target = path;
            var item = new MenuItem { Header = Path.GetFileName(path), InputGesture = null };
            ToolTip.SetTip(item, path);
            item.Click += (_, _) => OpenFile(target);
            menu.Items.Add(item);
        }
        _recent.ContextMenu = menu;
        menu.Open(_recent);
    }

    // ── file tree ────────────────────────────────────────────────────────────

    private bool ShowAll => _showAll.IsChecked == true;

    private string FolderLabel(string path)
    {
        foreach (var root in _roots)
        {
            if (!path.StartsWith(root, StringComparison.Ordinal)) continue;
            var dir = Path.GetDirectoryName(Path.GetRelativePath(root, path));
            return string.IsNullOrEmpty(dir) ? Path.GetFileName(root) : dir;
        }
        return "";
    }

    private void BuildTree()
    {
        var nodes = new List<FileNode>();
        foreach (var root in _roots)
        {
            var node = new FileNode(root, Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)), true);
            node.LoadChildren(ShowAll);
            nodes.Add(node);
        }
        _tree.ItemsSource = nodes;
        _treeStatus.Text = nodes.Count == 0
            ? "This instance has no files on disk yet. Launch it once, or download it from the server."
            : "Tip: config/ holds mod settings, kubejs/ holds scripts.";
        foreach (var n in nodes)
            if (_tree.ContainerFromItem(n) is TreeViewItem item) item.IsExpanded = true;
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var n in nodes)
                if (_tree.ContainerFromItem(n) is TreeViewItem item) item.IsExpanded = true;
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Flat search across the whole instance, for finding a config without knowing its folder. The walk runs
    /// off the UI thread and the status line shows it is running.</summary>
    private async Task RunSearchAsync()
    {
        const int cap = 400;
        var query = (_treeSearch.Text ?? "").Trim();
        var showAll = ShowAll;
        var roots = _roots.ToList();
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var token = cts.Token;
        _treeStatus.Text = $"Searching for '{query}'...";
        try
        {
            var hits = await Task.Run(() =>
            {
                var found = new List<(string Path, string Name)>();
                foreach (var root in roots)
                    foreach (var path in SafeEnumerate(root))
                    {
                        token.ThrowIfCancellationRequested();
                        if (found.Count >= cap) break;
                        var name = Path.GetFileName(path);
                        if (!name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!(showAll ? !TextFileService.IsKnownBinary(path) : TextFileService.LooksEditable(path))) continue;
                        found.Add((path, name));
                    }
                return found;
            }, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_searchCts, cts)) return;
            _tree.ItemsSource = hits.Select(h => new FileNode(h.Path, h.Name, false) { Suffix = "· " + FolderLabel(h.Path) }).ToList();
            _treeStatus.Text = hits.Count == 0 ? $"Nothing matching '{query}'."
                : hits.Count >= cap ? $"{cap}+ matches. Narrow the search." : $"{hits.Count} match(es).";
        }
        catch (OperationCanceledException) { /* superseded by the next keystroke */ }
        catch (Exception ex)
        {
            AppLog.Log("editor", "Search failed: " + ex.Message);
            _treeStatus.Text = "That search could not be finished.";
        }
    }

    private static IEnumerable<string> SafeEnumerate(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(dir); }
            catch { continue; }
            foreach (var entry in entries)
            {
                if (Directory.Exists(entry))
                {
                    // Worlds and the runtime are big and never hand-edited as text.
                    var name = Path.GetFileName(entry);
                    if (name is "saves" or "libraries" or "assets" or "versions" or "shaderpacks") continue;
                    stack.Push(entry);
                }
                else yield return entry;
            }
        }
    }

    // ── open documents ───────────────────────────────────────────────────────

    /// <summary>Opens the path in a tab, or brings its tab forward if it is open.</summary>
    public void OpenFile(string path) => OpenFile(path, remember: true);

    private void OpenFile(string path, bool remember)
    {
        var already = _open.FirstOrDefault(d => string.Equals(d.Path, path, StringComparison.Ordinal));
        if (already is not null) { _tabs.SelectedItem = already; return; }

        // Ask before reading: a .png opened as text is a screen of replacement characters, and an 8 MB recipe dump
        // is a frozen window. Both get a named state instead.
        var refusal = TextFileService.WhyNotEditable(path);
        if (refusal is not null)
        {
            var binary = new OpenDoc(path, refusal);
            _open.Add(binary);
            _tabs.SelectedItem = binary;
            if (remember) SaveSession();
            return;
        }
        try
        {
            var doc = new OpenDoc(path, TextFileService.Read(path));
            _open.Add(doc);
            _tabs.SelectedItem = doc;
            if (remember)
            {
                RememberRecent(path);
                SaveSession();
            }
        }
        catch (Exception ex)
        {
            AppLog.Log("editor", $"Could not open {path}: {ex.Message}");
            var failed = new OpenDoc(path, "This file could not be opened. The launcher log has the details.");
            _open.Add(failed);
            _tabs.SelectedItem = failed;
        }
    }

    private void OnTabChanged()
    {
        // Remember where the caret was in the outgoing document so switching back lands in the same place.
        SyncCurrentFromEditor();
        if (_current is { IsBinary: false } && !_suppress) _current.CaretIndex = _editor.CaretIndex;

        _current = _tabs.SelectedItem as OpenDoc;
        _suppress = true;
        try
        {
            if (_current is null)
            {
                _editor.IsVisible = false;
                _binaryPanel.IsVisible = false;
                _emptyHint.IsVisible = true;
                _editor.Text = "";
            }
            else if (_current.IsBinary)
            {
                _editor.IsVisible = false;
                _emptyHint.IsVisible = false;
                _editor.Text = "";
                ShowBinaryPanel(_current);
            }
            else
            {
                _binaryPanel.IsVisible = false;
                _emptyHint.IsVisible = false;
                _editor.IsVisible = true;
                _editor.Text = _current.Text;
                _editor.CaretIndex = Math.Min(_current.CaretIndex, (_editor.Text ?? "").Length);
                _editor.Focus();
            }
        }
        finally { _suppress = false; }

        if (_current is null or { IsBinary: true })
        {
            _findBar.IsVisible = false;
            _goToBar.IsVisible = false;
        }
        RefreshStatus();
        UpdateDiskBanner();
        if (_findBar.IsVisible) UpdateFindStatus();
    }

    private void ShowBinaryPanel(OpenDoc doc)
    {
        _binaryPanel.IsVisible = true;
        _binaryTitle.Text = "This Is Not a Text File";
        _binaryBody.Text = doc.Refusal ?? "";
        try
        {
            var info = new FileInfo(doc.Path);
            _binaryMeta.Text = info.Exists
                ? $"{info.Name} · {TextFileService.FormatBytes(info.Length)} · changed {TimeFormat.DateTime(TimeFormat.FromLocal(info.LastWriteTime))}"
                : doc.Path;
            _openExternally.IsEnabled = info.Exists;
        }
        catch (Exception)
        {
            _binaryMeta.Text = doc.Path;
            _openExternally.IsEnabled = false;
        }
    }

    private void SyncCurrentFromEditor()
    {
        if (_current is null || _current.IsBinary || _suppress) return;
        _current.Text = _editor.Text ?? "";
    }

    private void OnEditorTextChanged()
    {
        if (_suppress || _current is null || _current.IsBinary) return;
        _current.Text = _editor.Text ?? "";
        _current.IsDirty = _current.Text != _current.Original!.Text;
        RefreshStatus();
    }

    private void UpdateCursor()
    {
        if (_current is not { IsBinary: false }) { _cursorLabel.Text = ""; return; }
        var text = _editor.Text ?? "";
        var index = Math.Min(_editor.CaretIndex, text.Length);
        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < index; i++)
            if (text[i] == '\n') { line++; lineStart = i + 1; }
        _cursorLabel.Text = $"Ln {line}, Col {index - lineStart + 1}";
    }

    private void RefreshStatus()
    {
        var editable = _current is { IsBinary: false };
        _save.IsEnabled = editable && _current!.IsDirty && !_current.IsReadOnlyOnDisk;
        _saveAll.IsEnabled = _open.Any(d => d is { IsBinary: false, IsDirty: true, IsReadOnlyOnDisk: false });
        _revert.IsEnabled = editable;
        _dirtyDot.IsVisible = editable && _current!.IsDirty;

        if (_current is null) { _status.Text = ""; _syntaxLabel.Text = ""; _cursorLabel.Text = ""; return; }
        if (_current.IsBinary)
        {
            _status.Text = _current.Path;
            _syntaxLabel.Text = "read-only";
            _cursorLabel.Text = "";
            return;
        }
        var parts = new List<string> { _current.Path, _current.Original!.Newline == "\n" ? "LF" : "CRLF" };
        if (_current.Original.HasBom) parts.Add("BOM");
        if (_current.IsReadOnlyOnDisk) parts.Add("read-only on disk");
        if (_current.IsDirty) parts.Add("unsaved changes");
        _status.Text = string.Join("  ·  ", parts);

        _syntaxLabel.Text = TextFileService.SyntaxLabel(_current.Syntax);
        Dyn(_syntaxLabel, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        // The one structural check worth doing: a JSON config with a missing comma stops the game from starting,
        // and the crash names a class rather than a line.
        if (_current.Syntax == TextFileService.TextSyntax.Json && TextFileService.DescribeJsonError(_current.Text) is { } jsonError)
        {
            _syntaxLabel.Text = "JSON · " + jsonError;
            Dyn(_syntaxLabel, TextBlock.ForegroundProperty, "WarningBrush");
        }
        UpdateCursor();
    }

    // ── saving ───────────────────────────────────────────────────────────────

    private async Task<bool> SaveCurrentAsync() => _current is { IsBinary: false } && await SaveAsync(_current);

    private async Task<bool> SaveAllAsync()
    {
        foreach (var doc in _open.Where(d => d is { IsBinary: false, IsDirty: true }).ToList())
            if (!await SaveAsync(doc)) return false;   // stop at the first refusal rather than asking N times
        return true;
    }

    private async Task<bool> SaveAsync(OpenDoc doc)
    {
        if (doc.IsBinary || doc.Original is null) return true;
        if (doc == _current) doc.Text = _editor.Text ?? "";
        if (!doc.IsDirty && doc.Text == doc.Original.Text) return true;

        // Someone (the game, another editor, a sync) rewrote it while it was open here.
        if (TextFileService.ChangedOnDisk(doc.Path, doc.Original))
        {
            var overwrite = await MainWindow.Current.ConfirmAsync("File Changed on Disk",
                $"{Path.GetFileName(doc.Path)} has changed on disk since you opened it. Save anyway and overwrite those changes?",
                "Overwrite", "Cancel", danger: true);
            if (!overwrite) return false;
        }
        try
        {
            // Before the write, so a config never seen by the Config pages still has its original recorded.
            ConfigEditTracker.RememberBeforeWrite(App.State.Packs, _packId, doc.Path);
            var writtenAt = TextFileService.Write(doc.Path, doc.Text, doc.Original);
            doc.Original = doc.Original with { Text = doc.Text, WrittenAtUtc = writtenAt };
            doc.IsDirty = false;
            doc.ExternallyChanged = false;
            _status.Text = $"Saved {Path.GetFileName(doc.Path)} at {TimeFormat.TimeWithSeconds(DateTimeOffset.Now)}";
            AppLog.Log("editor", $"Saved {doc.Path}");
            RememberRecent(doc.Path);
            FileSaved?.Invoke(doc.Path);
            RefreshStatus();
            UpdateDiskBanner();
            return true;
        }
        catch (Exception ex)
        {
            Fail($"Could not save {Path.GetFileName(doc.Path)}.", ex);
            return false;
        }
    }

    private void ReloadCurrentFromDisk(bool quiet)
    {
        if (_current is not { IsBinary: false } doc) return;
        try
        {
            var file = TextFileService.Read(doc.Path);
            doc.Original = file;
            doc.Text = file.Text;
            doc.IsDirty = false;
            doc.ExternallyChanged = false;
            _suppress = true;
            _editor.Text = file.Text;
            _suppress = false;
            RefreshStatus();
            UpdateDiskBanner();
            if (!quiet) _status.Text = $"Reloaded {Path.GetFileName(doc.Path)} from disk.";
        }
        catch (Exception ex) { _suppress = false; Fail($"Could not reload {Path.GetFileName(doc.Path)}.", ex); }
    }

    // ── changed on disk ──────────────────────────────────────────────────────

    private void OnDiskWatchTick(object? sender, EventArgs e)
    {
        if (_current is not { IsBinary: false } doc || doc.Original is null || doc.ExternallyChanged) return;
        if (!TextFileService.ChangedOnDisk(doc.Path, doc.Original)) return;
        doc.ExternallyChanged = true;
        UpdateDiskBanner();
    }

    private void UpdateDiskBanner()
    {
        var show = _current is { IsBinary: false, ExternallyChanged: true };
        _diskBanner.IsVisible = show;
        if (!show) return;
        _diskBannerText.Text = _current!.IsDirty
            ? $"{Path.GetFileName(_current.Path)} was changed on disk while you were editing it. Reloading throws your changes away."
            : $"{Path.GetFileName(_current.Path)} was changed on disk. What is shown here is the old version.";
    }

    private async Task<bool> ReloadFromDiskAsync()
    {
        if (_current is not { IsBinary: false } doc) return false;
        if (doc.IsDirty)
        {
            var ok = await MainWindow.Current.ConfirmAsync("Reload from Disk",
                $"Your unsaved changes to {Path.GetFileName(doc.Path)} will be thrown away and the version on disk loaded in their place. This cannot be undone.",
                "Reload", "Cancel", danger: true);
            if (!ok) return false;
        }
        ReloadCurrentFromDisk(false);
        return true;
    }

    /// <summary>"Keep mine" takes the new timestamp but not the new contents, so the next save overwrites without asking again.</summary>
    private void KeepMine()
    {
        if (_current is not { IsBinary: false } doc || doc.Original is null) return;
        try
        {
            doc.Original = doc.Original with { WrittenAtUtc = File.GetLastWriteTimeUtc(doc.Path) };
            doc.ExternallyChanged = false;
            UpdateDiskBanner();
            _status.Text = $"Keeping the editor's version of {Path.GetFileName(doc.Path)}.";
        }
        catch (Exception ex) { Fail("Could not keep that version.", ex); }
    }

    // ── closing tabs ─────────────────────────────────────────────────────────

    private async Task<bool> CloseTabAsync(OpenDoc doc)
    {
        if (!await ConfirmDiscardAsync(doc)) return false;
        var wasCurrent = doc == _current;
        _open.Remove(doc);
        if (wasCurrent) _tabs.SelectedItem = _open.LastOrDefault();
        SaveSession();
        return true;
    }

    /// <summary>Offers only Save (which closes on success) and Cancel, and points at Revert for discarding, so
    /// neither Escape nor a stray click can lose an edit.</summary>
    private async Task<bool> ConfirmDiscardAsync(OpenDoc doc)
    {
        if (doc.IsBinary || !doc.IsDirty) return true;
        var save = await MainWindow.Current.ConfirmAsync("Unsaved Changes",
            $"{Path.GetFileName(doc.Path)} has changes that are not saved.\n\nSave them now? To throw them away instead, cancel and use Revert.",
            "Save", "Cancel");
        if (!save) return false;
        return await SaveAsync(doc);
    }

    public bool HasUnsavedChanges
    {
        get
        {
            SyncCurrentFromEditor();
            if (_current is { IsBinary: false } doc) doc.IsDirty = doc.Text != doc.Original!.Text;
            return _open.Any(d => d.IsDirty);
        }
    }

    /// <summary>Asks about every unsaved file and records the session. False means the user cancelled.</summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        SyncCurrentFromEditor();
        foreach (var doc in _open.ToList())
            if (!await ConfirmDiscardAsync(doc)) return false;
        SaveSession();
        return true;
    }

    // ── find and replace ─────────────────────────────────────────────────────

    private void ShowFind()
    {
        if (_current is not { IsBinary: false }) return;
        _goToBar.IsVisible = false;
        _findBar.IsVisible = true;
        if (_editor.SelectionEnd - _editor.SelectionStart is > 0 and < 200 && !(_editor.SelectedText ?? "").Contains('\n'))
            _findBox.Text = _editor.SelectedText;
        _findBox.Focus();
        _findBox.SelectAll();
        UpdateFindStatus();
    }

    private void HideFind()
    {
        _findBar.IsVisible = false;
        if (_current is { IsBinary: false }) _editor.Focus();
    }

    private StringComparison FindComparison => _matchCase.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private int SelStart => Math.Min(_editor.SelectionStart, _editor.SelectionEnd);
    private int SelLength => Math.Abs(_editor.SelectionEnd - _editor.SelectionStart);

    /// <summary>F3 / Shift+F3 and the two arrow buttons. Opens the bar first if it is not showing.</summary>
    private void FindStep(bool forward)
    {
        if (!_findBar.IsVisible) { ShowFind(); return; }
        if ((_findBox.Text ?? "").Length == 0) { _findBox.Focus(); return; }
        FindFrom(forward ? SelStart + Math.Max(SelLength, 1) : SelStart - 1, forward, true);
    }

    private void FindFrom(int start, bool forward, bool wrap)
    {
        var needle = _findBox.Text ?? "";
        if (needle.Length == 0 || _current is not { IsBinary: false }) return;
        var text = _editor.Text ?? "";
        if (text.Length == 0) { _findStatus.Text = "No matches"; return; }
        start = Math.Clamp(start, 0, Math.Max(text.Length - 1, 0));
        var index = forward ? text.IndexOf(needle, start, FindComparison) : LastIndexOfSafe(text, needle, start);
        if (index < 0 && wrap)
            index = forward ? text.IndexOf(needle, 0, FindComparison) : LastIndexOfSafe(text, needle, text.Length - 1);
        if (index < 0) { _findStatus.Text = "No matches"; return; }
        _editor.SelectionStart = index;
        _editor.SelectionEnd = index + needle.Length;
        _editor.CaretIndex = index + needle.Length;
        UpdateFindStatus();
    }

    private int LastIndexOfSafe(string text, string needle, int start)
    {
        if (text.Length == 0 || start < 0) return -1;
        start = Math.Min(start, text.Length - 1);
        return text.LastIndexOf(needle, start, start + 1, FindComparison);
    }

    /// <summary>"3 of 17". The count tells you whether what you're looking for is in this file at all.</summary>
    private void UpdateFindStatus()
    {
        var needle = _findBox.Text ?? "";
        if (needle.Length == 0) { _findStatus.Text = ""; return; }
        var text = _editor.Text ?? "";
        var total = 0;
        var caretIndex = 0;
        var at = 0;
        while (at <= text.Length - needle.Length)
        {
            var hit = text.IndexOf(needle, at, FindComparison);
            if (hit < 0) break;
            total++;
            if (hit <= SelStart) caretIndex = total;
            at = hit + 1;
        }
        _findStatus.Text = total == 0 ? "No matches" : $"{Math.Max(caretIndex, 1)} of {total}";
    }

    /// <summary>Replaces what is selected when it is a match, then steps on. With nothing selected it finds first and
    /// replaces on the second press, like every editor.</summary>
    private void ReplaceOnce()
    {
        if (_current is not { IsBinary: false }) return;
        var needle = _findBox.Text ?? "";
        if (needle.Length == 0) { _findBox.Focus(); return; }
        if (SelLength == needle.Length && string.Equals(_editor.SelectedText, needle, FindComparison))
        {
            var at = SelStart;
            var replacement = _replaceBox.Text ?? "";
            _editor.SelectedText = replacement;
            _editor.SelectionStart = _editor.SelectionEnd = at + replacement.Length;
            _editor.CaretIndex = at + replacement.Length;
        }
        FindFrom(SelStart, true, true);
    }

    private void ReplaceAll()
    {
        if (_current is not { IsBinary: false }) return;
        var needle = _findBox.Text ?? "";
        if (needle.Length == 0) { _findBox.Focus(); return; }
        var replacement = _replaceBox.Text ?? "";
        var text = _editor.Text ?? "";
        var built = new System.Text.StringBuilder(text.Length);
        var at = 0;
        var count = 0;
        while (true)
        {
            var hit = text.IndexOf(needle, at, FindComparison);
            if (hit < 0) break;
            built.Append(text, at, hit - at).Append(replacement);
            at = hit + needle.Length;
            count++;
        }
        if (count == 0) { _findStatus.Text = "No matches"; return; }
        built.Append(text, at, text.Length - at);
        var caret = _editor.CaretIndex;
        _editor.Text = built.ToString();
        _editor.CaretIndex = Math.Min(caret, (_editor.Text ?? "").Length);
        _findStatus.Text = $"Replaced {count}";
        _status.Text = $"Replaced {count} occurrence(s). Not saved yet.";
    }

    // ── go to line ───────────────────────────────────────────────────────────

    private void ShowGoTo()
    {
        if (_current is not { IsBinary: false }) return;
        _findBar.IsVisible = false;
        _goToBar.IsVisible = true;
        var lines = (_editor.Text ?? "").Count(c => c == '\n') + 1;
        _goToHint.Text = $"1 - {lines}";
        _goToBox.Text = "";
        _goToBox.Focus();
    }

    private void HideGoTo()
    {
        _goToBar.IsVisible = false;
        if (_current is { IsBinary: false }) _editor.Focus();
    }

    private void GoToLine()
    {
        if (_current is not { IsBinary: false }) return;
        if (!int.TryParse((_goToBox.Text ?? "").Trim(), out var line) || line < 1) { _goToHint.Text = "Type a line number"; return; }
        var text = _editor.Text ?? "";
        var last = text.Count(c => c == '\n') + 1;
        line = Math.Min(line, last);
        var index = 0;
        for (var seen = 1; seen < line && index < text.Length; index++)
            if (text[index] == '\n') seen++;
        _editor.CaretIndex = index;
        _editor.SelectionStart = _editor.SelectionEnd = index;
        HideGoTo();
    }

    // ── view models ──────────────────────────────────────────────────────────

    /// <summary>A file open in the editor: what is on screen and what it takes to write it back. A binary or oversized
    /// file is also an open tab, carrying a refusal instead of text, so closing it works the same way.</summary>
    private sealed class OpenDoc : INotifyPropertyChanged
    {
        public OpenDoc(string path, TextFileService.TextFile file)
        {
            Path = path;
            Original = file;
            Text = file.Text;
            Syntax = TextFileService.DetectSyntax(path);
            try { IsReadOnlyOnDisk = new FileInfo(path).IsReadOnly; } catch { /* unreadable: not read-only */ }
        }

        public OpenDoc(string path, string refusal)
        {
            Path = path;
            Refusal = refusal;
            Text = "";
        }

        public string Path { get; }
        public TextFileService.TextFile? Original { get; set; }
        public string? Refusal { get; }
        public bool IsBinary => Refusal is not null;
        public string Text { get; set; }
        public int CaretIndex { get; set; }
        public TextFileService.TextSyntax Syntax { get; }
        public bool IsReadOnlyOnDisk { get; }
        public bool ExternallyChanged { get; set; }

        private bool _dirty;
        public bool IsDirty
        {
            get => _dirty;
            set
            {
                if (_dirty == value) return;
                _dirty = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDirty)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TabTitle)));
            }
        }

        public string TabTitle => (IsDirty ? "• " : "") + System.IO.Path.GetFileName(Path);
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class SessionFile
    {
        public List<string> Open { get; set; } = new();
        public string? Active { get; set; }
    }

    /// <summary>A node in the file tree. Children are read the first time a folder is expanded, so opening the editor
    /// on a pack with a large world folder costs nothing.</summary>
    private sealed class FileNode
    {
        private bool _loaded;
        private static readonly FileNode Placeholder = new("", "...", false);

        public FileNode(string fullPath, string name, bool isFolder)
        {
            FullPath = fullPath;
            Name = name;
            IsFolder = isFolder;
            if (isFolder) Children.Add(Placeholder);
            else Suffix = SizeLabel(fullPath);
        }

        public string FullPath { get; }
        public string Name { get; }
        public bool IsFolder { get; }
        public string Suffix { get; set; } = "";
        public ObservableCollection<FileNode> Children { get; } = new();
        public string Glyph => IsFolder ? "" : "";

        public void LoadChildren(bool showAll)
        {
            if (_loaded || !IsFolder) return;
            _loaded = true;
            Children.Clear();
            try
            {
                var dirs = Directory.GetDirectories(FullPath)
                    .Where(d => System.IO.Path.GetFileName(d) is not ("saves" or "libraries" or "assets" or "versions"))
                    .OrderBy(d => Rank(System.IO.Path.GetFileName(d)))
                    .ThenBy(System.IO.Path.GetFileName, StringComparer.OrdinalIgnoreCase);
                foreach (var dir in dirs) Children.Add(new FileNode(dir, System.IO.Path.GetFileName(dir), true));
                var files = Directory.GetFiles(FullPath)
                    .Where(f => showAll ? !TextFileService.IsKnownBinary(f) : TextFileService.LooksEditable(f))
                    .OrderBy(System.IO.Path.GetFileName, StringComparer.OrdinalIgnoreCase);
                foreach (var file in files) Children.Add(new FileNode(file, System.IO.Path.GetFileName(file), false));
            }
            catch { /* unreadable folder: show it empty rather than failing the tree */ }
        }

        /// <summary>The folders people edit most float to the top of each level.</summary>
        private static int Rank(string name) =>
            Array.IndexOf(TextFileService.PreferredFolders, name.ToLowerInvariant()) is var i && i >= 0 ? i : 100;

        private static string SizeLabel(string path)
        {
            try { return TextFileService.FormatBytes(new FileInfo(path).Length); }
            catch { return ""; }
        }
    }
}
