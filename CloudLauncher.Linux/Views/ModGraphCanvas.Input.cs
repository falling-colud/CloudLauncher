using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

// Pointer handling of the graph canvas: pan, wheel and pinch zoom, dragging nodes (custom layout) and
// category clusters, the fold caret, tooltips, and the right-click menus.
public sealed partial class ModGraphCanvas
{
    private enum Drag { None, Pan, Node, Cluster, Caret }
    private enum Hit { None, Node, Header, Caret }

    private Drag _drag;
    private Point _dragStart;
    private double _origA, _origB;
    private bool _moved;
    private GNode? _dragNode;
    private GCluster? _dragCluster;
    private double _pinchBase = -1;
    private object? _hoverKey;

    /// <summary>The menu asked for another layout or the lines on or off (the toolbar owns both and saves
    /// them as launcher settings).</summary>
    public event Action<ModClusterMode>? ModeRequested;
    public event Action<bool>? LinesRequested;

    private void InitInput()
    {
        AddHandler(Gestures.PinchEvent, OnPinch);
        AddHandler(Gestures.PinchEndedEvent, (_, _) => _pinchBase = -1);
        ContextRequested += OnContextRequested;
    }

    private Point ToCanvas(Point screen) => new((screen.X - _panX) / _zoom, (screen.Y - _panY) / _zoom);

    private (Hit Kind, GNode? Node, GCluster? Cluster) HitTest(Point screen)
    {
        var p = ToCanvas(screen);
        for (var i = _nodes.Count - 1; i >= 0; i--)
            if (_nodes[i].Rect.Contains(p)) return (Hit.Node, _nodes[i], null);
        foreach (var cv in _clusters)
        {
            if (!cv.Header.Contains(p)) continue;
            // The caret and the pad around it fold the category.
            return p.X < cv.X + InnerPad + 9 + 6 ? (Hit.Caret, null, cv) : (Hit.Header, null, cv);
        }
        return (Hit.None, null, null);
    }

    private void CancelDrags()
    {
        // A rebuild can remove the dragged mod mid-drag: forget it rather than index a stale node.
        _drag = Drag.None;
        _dragNode = null;
        _dragCluster = null;
        _moved = false;
    }

    // ── press, move, release ─────────────────────────────────────────────────

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;   // the right button opens a menu (ContextRequested)
        Focus();
        var at = point.Position;
        var (kind, node, cluster) = HitTest(at);
        _dragStart = at;
        _moved = false;
        switch (kind)
        {
            case Hit.Caret when cluster is not null:
                _drag = Drag.Caret;
                _dragCluster = cluster;
                break;
            case Hit.Header when cluster is not null:
                if (e.ClickCount >= 2) { CancelDrags(); ToggleCategoryCollapsed(cluster.Key); e.Handled = true; return; }
                if (!IsCategoryMode) return;
                _drag = Drag.Cluster;
                _dragCluster = cluster;
                _origA = cluster.X;
                _origB = cluster.Y;
                break;
            case Hit.Node when node is not null:
                _drag = Drag.Node;
                _dragNode = node;
                _origA = node.X;
                _origB = node.Y;
                break;
            default:
                _userInteracted = true;
                _drag = Drag.Pan;
                _origA = _panX;
                _origB = _panY;
                Cursor = new Cursor(StandardCursorType.SizeAll);
                break;
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (_drag == Drag.None) { UpdateHover(at); return; }

        double dx = at.X - _dragStart.X, dy = at.Y - _dragStart.Y;
        switch (_drag)
        {
            case Drag.Pan:
                _panX = _origA + dx;
                _panY = _origB + dy;
                InvalidateVisual();
                break;
            case Drag.Node when _dragNode is not null:
                if (!_moved && Math.Abs(dx) + Math.Abs(dy) < 4) return;
                _moved = true;
                if (!IsCustomMode) return; // only the custom layout is draggable
                _userInteracted = true;
                _dragNode.X = _origA + dx / _zoom;
                _dragNode.Y = _origB + dy / _zoom;
                GrowContent(_dragNode.X + NodeW, _dragNode.Y + NodeH);
                RebuildEdges();
                InvalidateVisual();
                break;
            case Drag.Cluster when _dragCluster is not null:
                if (!_moved && Math.Abs(dx) + Math.Abs(dy) < 4) return; // ignore jitter
                _moved = true;
                _userInteracted = true;
                MoveCluster(_dragCluster, _origA + dx / _zoom, _origB + dy / _zoom);
                RebuildEdges();
                InvalidateVisual();
                break;
            case Drag.Caret:
                if (Math.Abs(dx) + Math.Abs(dy) >= 4) _moved = true;
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag == Drag.None) return;
        var drag = _drag;
        var node = _dragNode;
        var cluster = _dragCluster;
        var moved = _moved;
        CancelDrags();
        e.Pointer.Capture(null);
        Cursor = new Cursor(StandardCursorType.Arrow);
        e.Handled = true;

        switch (drag)
        {
            case Drag.Node when moved && IsCustomMode && node is not null:
                App.State.ModMetadata.SetNodePosition(_packId, node.Mod.Key, node.X, node.Y);
                break;
            case Drag.Cluster when moved && cluster is not null:
                App.State.ModMetadata.SetCategoryPosition(_packId, cluster.Key, cluster.X, cluster.Y);
                break;
            case Drag.Caret when !moved && cluster is not null:
                ToggleCategoryCollapsed(cluster.Key);
                break;
        }
        UpdateHover(e.GetPosition(this));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag != Drag.None) CancelDrags();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_drag == Drag.None) { _hoverKey = null; ToolTip.SetTip(this, null); }
    }

    private void MoveCluster(GCluster cv, double nx, double ny)
    {
        double dx = nx - cv.X, dy = ny - cv.Y;
        cv.X = nx;
        cv.Y = ny;
        foreach (var rule in cv.Dividers) { rule.X += dx; rule.Y += dy; }
        foreach (var node in cv.Nodes) { node.X += dx; node.Y += dy; }
        // Grow the canvas so a cluster dragged past the edge isn't clipped (and Fit still includes it).
        GrowContent(nx + cv.W + Origin, ny + cv.H + Origin);
    }

    private void GrowContent(double right, double bottom)
    {
        _contentW = Math.Max(_contentW, right + Origin);
        _contentH = Math.Max(_contentH, bottom + Origin);
    }

    // ── hover: cursor and tooltip ────────────────────────────────────────────

    private void UpdateHover(Point at)
    {
        var (kind, node, cluster) = HitTest(at);
        object? key = kind == Hit.Node ? node : cluster is null ? null : (cluster, kind);
        if (Equals(key, _hoverKey) && (key is not null || ToolTip.GetTip(this) is null)) return;
        _hoverKey = key;
        switch (kind)
        {
            case Hit.Node when node is not null:
                Cursor = new Cursor(StandardCursorType.Hand);
                ToolTip.SetTip(this, node.Mod.TooltipText);
                break;
            case Hit.Caret when cluster is not null:
                Cursor = new Cursor(StandardCursorType.Hand);
                ToolTip.SetTip(this, cluster.Collapsed ? "Expand this category" : "Collapse this category");
                break;
            case Hit.Header:
                Cursor = new Cursor(StandardCursorType.SizeAll);
                ToolTip.SetTip(this, "Drag to move · double-click to fold · right-click to rename");
                break;
            default:
                Cursor = new Cursor(StandardCursorType.Arrow);
                ToolTip.SetTip(this, null);
                break;
        }
    }

    // ── wheel and pinch ──────────────────────────────────────────────────────

    /// <summary>Over the graph the wheel zooms the graph, with or without Ctrl, so it never reaches a
    /// launcher-wide zoom. A sideways scroll or Shift pans, as on the planning board.</summary>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        _userInteracted = true;
        var at = e.GetPosition(this);
        if ((e.KeyModifiers & KeyModifiers.Shift) != 0)
        {
            _panX += (e.Delta.Y + e.Delta.X) * 60;
            InvalidateVisual();
        }
        else if (Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) * 2)
        {
            _panX += e.Delta.X * 60;
            InvalidateVisual();
        }
        else ZoomAt(at, Math.Pow(1.12, Math.Clamp(e.Delta.Y, -3, 3)));
    }

    private void OnPinch(object? sender, PinchEventArgs e)
    {
        if (_pinchBase < 0) _pinchBase = _zoom;
        var target = Math.Clamp(_pinchBase * e.Scale, MinZoom, MaxZoom);
        ZoomAt(e.ScaleOrigin, target / _zoom);
        e.Handled = true;
    }

    // ── menus ────────────────────────────────────────────────────────────────

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (!e.TryGetPosition(this, out var at)) at = new Point(Bounds.Width / 2, Bounds.Height / 2);
        e.Handled = true;
        CancelDrags();
        try
        {
            var (kind, node, cluster) = HitTest(at);
            if (kind == Hit.Node && node is not null) ShowOptions(node.Mod);
            else if (cluster is not null) _ = RenameCategoryAsync(cluster.Key);
            else ShowBackgroundMenu();
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ModGraphCanvas), ex);
            StatusChanged?.Invoke("Could not open the menu: " + ex.Message);
        }
    }

    /// <summary>The mod options menu, the same actions the List view's own menu has.</summary>
    private void ShowOptions(PackMod mod)
    {
        if (_ctx is null) return;
        var ctx = _ctx(() => { Relayout(refit: false); Edited(); });
        ModOptionsMenu.Build(mod, ctx).ShowAt(this, true);
    }

    /// <summary>Right-click on empty background: the category actions, the layout, the lines and Fit.</summary>
    private void ShowBackgroundMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(CategoriesMenu());
        menu.Items.Add(new Separator());

        var cluster = new MenuItem { Header = "Cluster By" };
        void Mode(string header, ModClusterMode mode) =>
            cluster.Items.Add(Check(header, _mode == mode, () => ModeRequested?.Invoke(mode)));
        Mode("Categories", ModClusterMode.Category);
        Mode("Dependencies", ModClusterMode.Dependencies);
        Mode("Dependency Circles", ModClusterMode.Circles);
        Mode("Custom Layout", ModClusterMode.CustomTree);
        menu.Items.Add(cluster);
        menu.Items.Add(Check("Dependency Lines", _showLines, () => LinesRequested?.Invoke(!_showLines)));

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Fit to View", Fit));
        menu.ShowAt(this, true);
    }

    private static MenuItem Item(string header, Action onClick)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => onClick();
        return mi;
    }

    private static MenuItem Check(string header, bool on, Action onClick)
    {
        var mi = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = on };
        mi.Click += (_, _) => onClick();
        return mi;
    }

    /// <summary>The shared "Categories" submenu (create, rename, delete). The built-in "Library" category
    /// can't be edited, a rename also updates planning-board group cards, and a delete says how many mods
    /// it will untag first.</summary>
    private MenuItem CategoriesMenu()
    {
        var parent = new MenuItem { Header = "Categories" };
        parent.Items.Add(Item("New Category...", () => _ = NewCategoryAsync()));

        var cats = App.State.ModMetadata.Categories(_packId).Where(c => !c.Builtin).ToList();
        if (cats.Count == 0) return parent;

        parent.Items.Add(new Separator());
        var rename = new MenuItem { Header = "Rename" };
        var delete = new MenuItem { Header = "Delete" };
        foreach (var c in cats)
        {
            var name = c.Name;
            rename.Items.Add(Item(name, () => _ = RenameCategoryAsync(name)));
            delete.Items.Add(Item(name, () => _ = DeleteCategoryAsync(name)));
        }
        parent.Items.Add(rename);
        parent.Items.Add(delete);
        return parent;
    }

    private async Task NewCategoryAsync()
    {
        var input = await InstanceTabsUi.PromptAsync("New Category", "Category name", "", "Create");
        if (string.IsNullOrWhiteSpace(input)) return;
        var name = input.Trim();
        var meta = App.State.ModMetadata;
        meta.AddCategory(_packId, name);
        // The next palette colour no category is using yet, cycling once they're all taken.
        var used = meta.Categories(_packId).Select(c => c.Color).Where(c => c is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = AccentPalette.Colors.FirstOrDefault(c => !used.Contains(c.Hex)).Hex
                   ?? AccentPalette.Colors[used.Count % AccentPalette.Colors.Length].Hex;
        meta.SetCategoryColor(_packId, name, free);
        Relayout(refit: false);
        Edited();
    }

    private async Task RenameCategoryAsync(string oldName)
    {
        if (string.Equals(oldName, "Uncategorized", StringComparison.OrdinalIgnoreCase))
        {
            StatusChanged?.Invoke("'Uncategorized' isn't a real category.");
            return;
        }
        if (string.Equals(oldName, ModMetadataService.LibraryCategory, StringComparison.OrdinalIgnoreCase))
        {
            StatusChanged?.Invoke("The Library category is managed automatically.");
            return;
        }
        var input = await InstanceTabsUi.PromptAsync("Rename Category", "New category name", oldName, "Rename");
        if (string.IsNullOrWhiteSpace(input)) return;
        var newName = input.Trim();
        if (string.Equals(newName, oldName, StringComparison.OrdinalIgnoreCase)) return;

        App.State.ModMetadata.RenameCategory(_packId, oldName, newName);
        App.State.ModPlans.RenameCategoryReferences(_packId, oldName, newName); // keep board group cards pointed at it
        Relayout(refit: false);
        Edited();
    }

    private async Task DeleteCategoryAsync(string name)
    {
        var members = _mods.Count(m => m.Meta.Categories.Any(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)));
        if (!await MainWindow.Current.ConfirmAsync("Delete Category",
                members == 0
                    ? $"Delete the category '{name}'?"
                    : $"Delete '{name}' and untag {members} mod(s)?\n\nThe mods themselves aren't touched.",
                "Delete", "Cancel", danger: true))
            return;
        App.State.ModMetadata.RemoveCategory(_packId, name);
        Relayout(refit: false);
        Edited();
    }
}
