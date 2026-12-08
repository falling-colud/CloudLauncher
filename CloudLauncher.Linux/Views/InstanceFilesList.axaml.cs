using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CloudLauncher.Views;

/// <summary>
/// One of the Files tab's two lists (the Windows launcher's FolderView): a folder of the instance's
/// <c>game</c> files at a time, with a path to click back through, a find box that searches every folder,
/// and a sort by name, date or size. Rows show which rule decides them (shared, local, ignored). What the
/// right-click menu offers is the tab's to say: it fills the menu when it is about to open.
/// </summary>
public partial class InstanceFilesList : UserControl
{
    private const int SearchCap = 500;

    private InstanceFilesIndex? _index;
    private string _current = "";
    private InstanceFilesSort _sort = InstanceFilesSort.Name;
    private bool _descending;
    private readonly DispatcherTimer _filterDebounce = new() { Interval = TimeSpan.FromMilliseconds(150) };

    public InstanceFilesList()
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
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        List.DoubleTapped += OnDoubleTapped;
        List.KeyDown += OnListKeyDown;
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
            Relist();
        };
    }

    /// <summary>The Shared list shows only what the rules share; the Game list hides what the Shared list
    /// shows once the instance syncs (those files live in game/ but are shown there).</summary>
    public bool ShowOnlyShared { get; set; }
    public bool HideShared { get; set; }

    /// <summary>Asked for the menu's items when it is about to open. No items, no menu.</summary>
    public event Action<ContextMenu>? MenuNeeded;
    /// <summary>A row was opened (double click or Enter on a file).</summary>
    public event Action<InstanceFileEntry>? Activated;
    public event Action? DeleteRequested;
    public event Action? RenameRequested;
    /// <summary>Files were dragged in from the file manager (their paths).</summary>
    public event Action<IReadOnlyList<string>>? FilesDropped;

    public string CurrentRelativeDir => _current;

    public IReadOnlyList<InstanceFileEntry> SelectedEntries =>
        List.SelectedItems?.OfType<InstanceFileEntry>().ToList() ?? new List<InstanceFileEntry>();

    public InstanceFileEntry? SelectedEntry => List.SelectedItems?.OfType<InstanceFileEntry>().FirstOrDefault();

    private string Filter => (FilterBox.Text ?? "").Trim();

    /// <summary>Shows a fresh reading of the folder: the open folder stays open (or its nearest parent, when
    /// it is gone) and the selected rows stay selected.</summary>
    public void Show(InstanceFilesIndex index)
    {
        _index = index;
        _current = index.NearestExistingFolder(_current);
        Relist();
    }

    private void Relist()
    {
        if (_index is null) return;
        var kept = SelectedEntries.Select(e => (e.IsFolder ? "d:" : "f:") + e.RelativePath).ToHashSet();
        var options = new InstanceFilesListing { ShowOnlyShared = ShowOnlyShared, HideShared = HideShared };
        var searching = Filter.Length > 0;
        var found = searching ? _index.Search(Filter, options, SearchCap) : _index.List(_current, options);
        var rows = InstanceFilesIndex.Sorted(found, _sort, _descending).ToList();
        List.ItemsSource = rows;
        foreach (var row in rows)
            if (kept.Contains((row.IsFolder ? "d:" : "f:") + row.RelativePath))
                List.SelectedItems?.Add(row);

        BuildCrumbs(searching);
        UpdateSortMarks();
        UpEnabled();
        if (rows.Count == 0)
        {
            EmptyLabel.Text = searching ? "No file matches." : ShowOnlyShared && _current.Length == 0
                ? "Nothing is shared yet. Mark files as shared from the Game list."
                : "This folder is empty.";
            EmptyLabel.IsVisible = true;
        }
        else EmptyLabel.IsVisible = false;
        CountLabel.Text = rows.Count == 0 ? ""
            : searching && rows.Count >= SearchCap ? $"First {SearchCap} matches"
            : rows.Count == 1 ? "1 item" : $"{rows.Count:N0} items";
    }

    // ── path ─────────────────────────────────────────────────────────────────

    private void UpEnabled() => UpButton.IsEnabled = _current.Length > 0 && Filter.Length == 0;

    private void BuildCrumbs(bool searching)
    {
        Crumbs.Children.Clear();
        if (searching)
        {
            Crumbs.Children.Add(new TextBlock { Text = "Search results", FontWeight = FontWeight.SemiBold, Margin = new Thickness(6, 0) });
            return;
        }
        AddCrumb("game", "");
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
        FilterBox.Text = "";
        Relist();
    }

    private void OnUp(object? sender, RoutedEventArgs e) => GoTo(InstanceFilesIndex.ParentOf(_current));

    // ── sorting ──────────────────────────────────────────────────────────────

    private void OnSortName(object? sender, RoutedEventArgs e) => ToggleSort(InstanceFilesSort.Name);
    private void OnSortDate(object? sender, RoutedEventArgs e) => ToggleSort(InstanceFilesSort.Date);
    private void OnSortSize(object? sender, RoutedEventArgs e) => ToggleSort(InstanceFilesSort.Size);

    private void ToggleSort(InstanceFilesSort field)
    {
        if (_sort == field) _descending = !_descending;
        else
        {
            _sort = field;
            // Sizes and dates read best biggest and newest first.
            _descending = field != InstanceFilesSort.Name;
        }
        Relist();
    }

    private void UpdateSortMarks()
    {
        string Mark(InstanceFilesSort f, string label) =>
            _sort == f ? label + (_descending ? " ▼" : " ▲") : label;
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
            case Key.Back when _current.Length > 0 && Filter.Length == 0:
                GoTo(InstanceFilesIndex.ParentOf(_current));
                break;
            case Key.Delete:
                DeleteRequested?.Invoke();
                break;
            case Key.F2:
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

#pragma warning disable CS0618
    private void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths is not { Count: > 0 }) return;
        e.Handled = true;
        FilesDropped?.Invoke(paths);
    }

    /// <summary>A right click on a row that is not selected selects just that row, as a file manager does.</summary>
    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(List).Properties.IsRightButtonPressed) return;
        var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is not InstanceFileEntry row) return;
        if (List.SelectedItems?.Contains(row) == true) return;
        List.SelectedItems?.Clear();
        List.SelectedItems?.Add(row);
    }
}
