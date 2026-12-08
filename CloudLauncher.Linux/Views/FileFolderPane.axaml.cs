using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>What kind of file a path is, for the File Management page's kind chips (the Windows
/// FolderEntryKind).</summary>
public enum FileKind { Folder, Text, Jar, Image, WorldData, Log, Other }

public static class FileKinds
{
    /// <summary>Buckets a path: the folder as well as the extension decide (saves/ is world data whatever the
    /// file is called, and a .json under logs/ is still a log).</summary>
    public static FileKind KindOf(string relativePath)
    {
        var ext = Path.GetExtension(relativePath);
        var top = relativePath.Split('/')[0];
        if (top.Equals("saves", StringComparison.OrdinalIgnoreCase)) return FileKind.WorldData;
        if (top.Equals("logs", StringComparison.OrdinalIgnoreCase) ||
            top.Equals("crash-reports", StringComparison.OrdinalIgnoreCase)) return FileKind.Log;
        return ext.ToLowerInvariant() switch
        {
            ".jar" or ".zip" or ".disabled" => FileKind.Jar,
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".ico" => FileKind.Image,
            ".dat" or ".dat_old" or ".mca" or ".mcr" or ".nbt" => FileKind.WorldData,
            ".log" => FileKind.Log,
            _ => TextFileService.LooksEditable(relativePath) ? FileKind.Text : FileKind.Other
        };
    }
}

/// <summary>
/// One of the File Management page's two panes (the Windows launcher's FolderView): a folder of the instance
/// at a time with a path to click back through, a sort by name, date or size, rows that show the rule that
/// decides them, and drag and drop (rows between the panes, rows onto a folder, files in from the file
/// manager). The page drives the search box and the sort for both panes; what the right-click menu offers is
/// the page's to say.
/// </summary>
public partial class FileFolderPane : UserControl
{
    private const int SearchCap = 500;
    private const string RowsFormat = "CloudLauncher.FileRows";

    /// <summary>The pane a drag started in, so a drop knows where it came from.</summary>
    private static FileFolderPane? _dragSource;

    private InstanceFilesIndex? _index;
    private string _current = "";
    private InstanceFilesSort _sort = InstanceFilesSort.Name;
    private bool _descending;
    private string _filter = "";
    private int _hiddenByFilter;
    private bool _busy;
    private Point _pressAt;
    private bool _pressed;
    private InstanceFileEntry? _pressRow;
    private bool _dragging;
    private readonly DispatcherTimer _filterDebounce = new() { Interval = TimeSpan.FromMilliseconds(150) };

    public FileFolderPane()
    {
        InitializeComponent();
        List.ContextMenu = new ContextMenu();
        List.ContextMenu.Opening += (_, e) =>
        {
            List.ContextMenu.Items.Clear();
            MenuNeeded?.Invoke(List.ContextMenu);
            if (List.ContextMenu.Items.Count == 0) e.Cancel = true;
        };
        List.AddHandler(PointerPressedEvent, OnListPointerPressed, RoutingStrategies.Tunnel);
        List.AddHandler(PointerMovedEvent, OnListPointerMoved, RoutingStrategies.Tunnel);
        List.AddHandler(PointerReleasedEvent, (_, _) => _pressed = false, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        List.DoubleTapped += OnDoubleTapped;
        List.KeyDown += OnListKeyDown;
        List.SelectionChanged += (_, _) => SelectionChanged?.Invoke();
        FilterBox.TextChanged += (_, _) =>
        {
            _filterDebounce.Stop();
            _filterDebounce.Start();
        };
        FilterBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            FilterBox.Text = "";
            e.Handled = true;
        };
        _filterDebounce.Tick += (_, _) =>
        {
            _filterDebounce.Stop();
            _filter = (FilterBox.Text ?? "").Trim();
            Relist();
        };
        DetachedFromVisualTree += (_, _) => _filterDebounce.Stop();
    }

    /// <summary>The Shared pane shows only what the rules share.</summary>
    public bool ShowOnlyShared { get; set; }
    public bool HideShared { get; set; }
    /// <summary>Lists files an Ignored rule covers, badged, instead of hiding them.</summary>
    public bool ShowIgnored { get; set; }
    /// <summary>Fills in the size of folder rows (the index already holds every file's size).</summary>
    public bool MeasureFolderSizes { get; set; }
    /// <summary>The page's kind and sync chips. Folders always pass, or the files that match could not be reached.</summary>
    public Func<InstanceFileEntry, bool>? EntryFilter { get; set; }
    /// <summary>The first crumb.</summary>
    public string RootLabel { get; set; } = "game";

    public bool ShowSearchBox
    {
        get => FilterBox.IsVisible;
        set => FilterBox.IsVisible = value;
    }

    public InstanceFilesIndex? Index => _index;

    /// <summary>Asked for the menu's items when it is about to open. No items, no menu.</summary>
    public event Action<ContextMenu>? MenuNeeded;
    /// <summary>A file row was opened (double click or Enter).</summary>
    public event Action<InstanceFileEntry>? Activated;
    public event Action? DeleteRequested;
    public event Action? RenameRequested;
    public event Action? SelectionChanged;
    /// <summary>The open folder changed (a crumb, Up, a folder row, or the folder is gone).</summary>
    public event Action<string>? Navigated;
    /// <summary>The sort changed from a column header; the page applies it to both panes.</summary>
    public event Action<InstanceFilesSort, bool>? SortChanged;
    /// <summary>Files dropped in from the file manager (absolute paths).</summary>
    public event Action<IReadOnlyList<string>>? ExternalFilesDropped;
    /// <summary>Rows dropped from the other pane (that pane, the paths).</summary>
    public event Action<FileFolderPane, IReadOnlyList<string>>? PaneDropped;
    /// <summary>This pane's own rows dropped onto one of its folder rows.</summary>
    public event Action<IReadOnlyList<string>, string>? MoveIntoFolderRequested;

    public string CurrentRelativeDir => _current;
    public bool IsSearching => _filter.Length >= 2;
    public InstanceFilesSort SortField => _sort;
    public bool SortDescending => _descending;
    public IReadOnlyList<InstanceFileEntry> VisibleEntries => (List.ItemsSource as IReadOnlyList<InstanceFileEntry>) ?? [];

    public IReadOnlyList<InstanceFileEntry> SelectedEntries =>
        List.SelectedItems?.OfType<InstanceFileEntry>().ToList() ?? new List<InstanceFileEntry>();

    public InstanceFileEntry? SelectedEntry => List.SelectedItems?.OfType<InstanceFileEntry>().FirstOrDefault();

    public void SelectAll() => List.SelectAll();
    public void ClearSelection() => List.SelectedItems?.Clear();
    public void FocusFilter() { FilterBox.Focus(); FilterBox.SelectAll(); }

    /// <summary>Marks a read as in flight, so an empty pane says "Reading" instead of "empty".</summary>
    public void BeginRead()
    {
        _busy = true;
        UpdateEmptyLabel(0);
    }

    /// <summary>Sets the text from outside: one search field above both panes. Two characters or more search
    /// every folder; one filters the open folder.</summary>
    public void SetFilterText(string text)
    {
        text = text.Trim();
        if (_filter == text) return;
        _filter = text;
        _filterDebounce.Stop();
        Relist();
    }

    public void SetSort(InstanceFilesSort field, bool descending)
    {
        if (_sort == field && _descending == descending) return;
        _sort = field;
        _descending = descending;
        Relist();
    }

    /// <summary>Shows a fresh reading of the folder: the open folder stays open (or its nearest parent, when
    /// it is gone) and the selected rows stay selected.</summary>
    public void Show(InstanceFilesIndex? index)
    {
        _index = index;
        _busy = false;
        if (index is not null)
        {
            var nearest = index.NearestExistingFolder(_current);
            if (nearest != _current) { _current = nearest; Navigated?.Invoke(_current); }
        }
        Relist();
    }

    public void Relist()
    {
        if (_index is null)
        {
            List.ItemsSource = new List<InstanceFileEntry>();
            BuildCrumbs(false);
            UpEnabled();
            UpdateEmptyLabel(0);
            CountLabel.Text = "";
            return;
        }
        var kept = SelectedEntries.Select(e => (e.IsFolder ? "d:" : "f:") + e.RelativePath).ToHashSet();
        var options = new InstanceFilesListing { ShowOnlyShared = ShowOnlyShared, HideShared = HideShared, ShowIgnored = ShowIgnored };
        var searching = IsSearching;
        var found = searching ? _index.Search(_filter, options, SearchCap) : _index.List(_current, options);
        if (!searching && _filter.Length == 1)
            found = found.Where(e => e.DisplayName.Contains(_filter, StringComparison.OrdinalIgnoreCase)).ToList();

        _hiddenByFilter = 0;
        if (EntryFilter is { } keep)
        {
            var passing = new List<InstanceFileEntry>(found.Count);
            foreach (var entry in found)
            {
                if (entry.IsFolder || keep(entry)) passing.Add(entry);
                else _hiddenByFilter++;
            }
            found = passing;
        }
        if (MeasureFolderSizes) found = found.Select(e => e.IsFolder ? Measured(e, options) : e).ToList();

        var rows = InstanceFilesIndex.Sorted(found, _sort, _descending).ToList();
        List.ItemsSource = rows;
        foreach (var row in rows)
            if (kept.Contains((row.IsFolder ? "d:" : "f:") + row.RelativePath))
                List.SelectedItems?.Add(row);

        BuildCrumbs(searching);
        UpdateSortMarks();
        UpEnabled();
        UpdateEmptyLabel(rows.Count);
        CountLabel.Text = rows.Count == 0 ? ""
            : searching && rows.Count >= SearchCap ? $"First {SearchCap} matches"
            : rows.Count == 1 ? "1 item" : $"{rows.Count:N0} items";
    }

    private InstanceFileEntry Measured(InstanceFileEntry folder, InstanceFilesListing o)
    {
        var node = _index?.Find(folder.RelativePath);
        if (node is null) return folder;
        return new InstanceFileEntry
        {
            RelativePath = folder.RelativePath, IsFolder = true, DisplayName = folder.DisplayName, Badge = folder.Badge,
            IsShared = folder.IsShared, IsLocal = folder.IsLocal, IsIgnored = folder.IsIgnored, IsPrivate = folder.IsPrivate,
            Glyph = folder.Glyph, Modified = folder.Modified, NameBrushKey = folder.NameBrushKey,
            Size = SizeOf(node, o)
        };
    }

    private static long SizeOf(InstanceFilesIndex.DirNode node, InstanceFilesListing o)
    {
        long total = 0;
        foreach (var f in node.Files)
        {
            if (f.Match.IsIgnored && !o.ShowIgnored) continue;
            if (o.ShowOnlyShared && !f.Match.IsAutoShared) continue;
            total += f.Size;
        }
        foreach (var d in node.Dirs) total += SizeOf(d, o);
        return total;
    }

    private void UpdateEmptyLabel(int shown)
    {
        if (shown > 0) { EmptyLabel.IsVisible = false; return; }
        EmptyLabel.IsVisible = true;
        if (_busy) { EmptyLabel.Text = IsSearching ? "Searching this instance..." : "Reading this folder..."; return; }
        if (_hiddenByFilter > 0) { EmptyLabel.Text = $"{_hiddenByFilter} item(s) here are hidden by the active filters."; return; }
        EmptyLabel.Text = _filter.Length switch
        {
            0 when ShowOnlyShared => "Nothing is marked for sharing yet. Select files on the left and press Share, or drag them here.",
            0 => "This folder is empty.",
            _ => $"Nothing matching '{_filter}'" + (IsSearching ? " anywhere in this instance." : " in this folder.")
        };
    }

    // ── path ─────────────────────────────────────────────────────────────────

    private void UpEnabled() => UpButton.IsEnabled = _current.Length > 0 && !IsSearching;

    private void BuildCrumbs(bool searching)
    {
        Crumbs.Children.Clear();
        if (searching)
        {
            Crumbs.Children.Add(new TextBlock { Text = "Search results", FontWeight = FontWeight.SemiBold, Margin = new Thickness(6, 0) });
            return;
        }
        AddCrumb(RootLabel, "");
        var path = "";
        foreach (var part in _current.Length == 0 ? Array.Empty<string>() : _current.Split((char)47))
        {
            path = path.Length == 0 ? part : path + "/" + part;
            Crumbs.Children.Add(new TextBlock { Text = "/", Classes = { "caption" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            AddCrumb(part, path);
        }
    }

    private void AddCrumb(string label, string path)
    {
        var button = new Button { Content = label, Tag = path };
        button.Classes.Add("link");
        button.Classes.Add("crumb");
        button.Click += (_, _) => GoTo(path);
        Crumbs.Children.Add(button);
    }

    public void GoTo(string rel)
    {
        _current = InstanceFilesIndex.Normalize(rel);
        _filter = "";
        FilterBox.Text = "";
        Navigated?.Invoke(_current);
        Relist();
    }

    private void OnUp(object? sender, RoutedEventArgs e) => GoTo(InstanceFilesIndex.ParentOf(_current));

    // ── sorting ──────────────────────────────────────────────────────────────

    private void OnSortName(object? sender, RoutedEventArgs e) => ToggleSort(InstanceFilesSort.Name);
    private void OnSortDate(object? sender, RoutedEventArgs e) => ToggleSort(InstanceFilesSort.Date);
    private void OnSortSize(object? sender, RoutedEventArgs e) => ToggleSort(InstanceFilesSort.Size);

    private void ToggleSort(InstanceFilesSort field)
    {
        bool descending;
        if (_sort == field) descending = !_descending;
        else descending = field != InstanceFilesSort.Name;   // sizes and dates read best biggest and newest first
        _sort = field;
        _descending = descending;
        SortChanged?.Invoke(_sort, _descending);
        Relist();
    }

    private void UpdateSortMarks()
    {
        string Mark(InstanceFilesSort f, string label) => _sort == f ? label + (_descending ? " ▼" : " ▲") : label;
        NameSortText.Text = Mark(InstanceFilesSort.Name, "Name");
        SizeSortText.Text = Mark(InstanceFilesSort.Size, "Size");
        DateSortText.Text = Mark(InstanceFilesSort.Date, "Modified");
    }

    // ── rows ─────────────────────────────────────────────────────────────────

    private void OnNameLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBlock { Tag: string key } text) return;
        if (text.TryFindResource(key, text.ActualThemeVariant, out var brush) && brush is IBrush b) text.Foreground = b;
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (SelectedEntry is not { } entry) return;
        e.Handled = true;
        Open(entry);
    }

    private void Open(InstanceFileEntry entry)
    {
        if (entry.IsFolder) GoTo(entry.RelativePath);
        else Activated?.Invoke(entry);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when SelectedEntry is { } entry:
                Open(entry);
                break;
            case Key.Back when _current.Length > 0 && !IsSearching:
                GoTo(InstanceFilesIndex.ParentOf(_current));
                break;
            case Key.Delete when List.SelectedItems?.Count > 0:
                DeleteRequested?.Invoke();
                break;
            case Key.F2 when List.SelectedItems?.Count == 1:
                RenameRequested?.Invoke();
                break;
            case Key.A when e.KeyModifiers == KeyModifiers.Control:
                List.SelectAll();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ── drag and drop ────────────────────────────────────────────────────────

#pragma warning disable CS0618
    private static bool HasRows(DragEventArgs e) => e.Data.Contains(RowsFormat);

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (HasRows(e)) e.DragEffects = DragDropEffects.Move;
        else e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (HasRows(e))
        {
            var paths = ((e.Data.Get(RowsFormat) as string) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var source = _dragSource;
            e.Handled = true;
            if (paths.Length == 0 || source is null) return;
            if (!ReferenceEquals(source, this)) { PaneDropped?.Invoke(source, paths); return; }
            var row = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (row?.DataContext is InstanceFileEntry { IsFolder: true } folder && !paths.Contains(folder.RelativePath))
                MoveIntoFolderRequested?.Invoke(paths, folder.RelativePath);
            return;
        }
        var files = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (files is not { Count: > 0 }) return;
        e.Handled = true;
        ExternalFilesDropped?.Invoke(files);
    }

    private void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_pressed || _dragging) return;
        var now = e.GetPosition(List);
        if (Math.Abs(now.X - _pressAt.X) < 8 && Math.Abs(now.Y - _pressAt.Y) < 8) return;
        _pressed = false;
        if (_pressRow is { } pressedRow && List.SelectedItems?.Contains(pressedRow) != true)
        {
            List.SelectedItems?.Clear();
            List.SelectedItems?.Add(pressedRow);
        }
        var picked = SelectedEntries;
        if (picked.Count == 0) return;
        _dragging = true;
        _dragSource = this;
        var data = new DataObject();
        data.Set(RowsFormat, string.Join('\n', picked.Select(p => p.RelativePath)));
        _ = StartDragAsync(e, data);
    }

    private async Task StartDragAsync(PointerEventArgs e, DataObject data)
    {
        try { await DragDrop.DoDragDrop(e, data, DragDropEffects.Move); }
        catch (Exception ex) { AppLog.LogError("files.drag", ex); }
        finally { _dragging = false; _dragSource = null; }
    }
#pragma warning restore CS0618

    /// <summary>A right click on a row that is not selected selects just that row, as a file manager does. A
    /// left press on a selected row may turn into a drag.</summary>
    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(List).Properties;
        var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is not InstanceFileEntry row) { _pressed = false; return; }
        if (props.IsLeftButtonPressed)
        {
            _pressed = e.KeyModifiers == KeyModifiers.None;
            _pressRow = row;
            _pressAt = e.GetPosition(List);
            return;
        }
        if (!props.IsRightButtonPressed) return;
        if (List.SelectedItems?.Contains(row) == true) return;
        List.SelectedItems?.Clear();
        List.SelectedItems?.Add(row);
    }
}
