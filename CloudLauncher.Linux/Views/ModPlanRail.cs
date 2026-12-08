using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

// The rail on the left of the board: every board of the pack, grouped under its category, with the open
// one highlighted and its sections listed beneath as jump targets. Creating, renaming, regrouping,
// reordering by the menu, and deleting all work from here.
public sealed partial class ModPlanBoard
{
    private Border _railHost = null!;
    private readonly StackPanel _railList = new() { Spacing = 2 };
    private readonly TextBlock _railSummary = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 120, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly WrapPanel _railChips = new();
    private readonly HashSet<string> _railCollapsed = new(StringComparer.OrdinalIgnoreCase);

    private Control BuildRail()
    {
        var caption = new TextBlock { Text = "BOARDS", VerticalAlignment = VerticalAlignment.Center };
        caption.Classes.Add("caption");
        caption.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextTertiaryBrush"));
        _railSummary.Classes.Add("caption");
        _railSummary.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextTertiaryBrush"));
        var head = new Grid { Margin = new Thickness(2, 2, 2, 6) };
        head.Children.Add(caption);
        head.Children.Add(_railSummary);

        _railChips.Margin = new Thickness(0, 7, 0, 0);
        _railChips.Children.Add(NewChip("New board", "Add a board and open it: it joins the category you are in", () => _ = NewBoardAsync()));
        _railChips.Children.Add(NewChip("New category", "Add a heading to group boards under in this rail", () => _ = NewCategoryAsync()));

        InitRailDrag();
        var scroll = new ScrollViewer { Content = new Grid { Children = { _railList, _railLine } }, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 2, 0) };
        var dock = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(_railChips, Dock.Bottom);
        dock.Children.Add(head);
        dock.Children.Add(_railChips);
        dock.Children.Add(scroll);

        _railHost = new Border { Width = RailWidth - 10, Margin = new Thickness(0, 0, 10, 0), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = dock };
        _railHost.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface1Brush"));
        _railHost.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderBrush"));
        return _railHost;
    }

    private Control NewChip(string label, string tip, Action click)
    {
        var chip = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(8, 3, 10, 3), Margin = new Thickness(0, 0, 5, 5), Cursor = new Cursor(StandardCursorType.Hand), Background = Brushes.Transparent };
        chip.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderStrongBrush"));
        ToolTip.SetTip(chip, tip);
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var plus = Glyph("", 10, "TextSecondaryBrush");
        plus.Margin = new Thickness(0, 0, 5, 0);
        sp.Children.Add(plus);
        var text = Text(label, 11, "TextPrimaryBrush");
        text.VerticalAlignment = VerticalAlignment.Center;
        sp.Children.Add(text);
        chip.Child = sp;
        chip.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) { e.Handled = true; click(); } };
        return chip;
    }

    private static bool SameCat(string? a, string? b) =>
        string.Equals(string.IsNullOrEmpty(a) ? null : a, string.IsNullOrEmpty(b) ? null : b, StringComparison.OrdinalIgnoreCase);

    private void RefreshBoardRail()
    {
        if (_railList is null) return;
        try { BuildBoardRail(); }
        catch (Exception ex) { AppLog.LogError(nameof(ModPlanBoard), ex); }
    }

    private void BuildBoardRail()
    {
        _railList.Children.Clear();
        _railRows.Clear();
        _railHeaders.Clear();
        ClearRailInsertion();
        var boards = Plans.Boards(_packId).ToList();
        var categories = Plans.BoardCategories(_packId).ToList();
        _title.Text = _board?.Name ?? "";
        _railSummary.Text = boards.Count == 1 ? "1 board" : $"{boards.Count} boards";

        // Grouping only appears once there is something to group by.
        if (categories.Count == 0)
        {
            foreach (var b in boards) AddBoardRow(b, boards.Count, 0);
            return;
        }
        foreach (var cat in categories)
            AddGroup(cat, cat, boards.Where(b => SameCat(b.Category, cat)).ToList());
        var loose = boards.Where(b => !categories.Any(c => SameCat(c, b.Category))).ToList();
        if (loose.Count > 0) AddGroup(null, "Uncategorized", loose);

        void AddGroup(string? key, string label, List<PlanBoard> items)
        {
            var header = CategoryHeader(key, label, items.Count, categories);
            _railHeaders.Add((header, key));
            _railList.Children.Add(header);
            if (key is not null && _railCollapsed.Contains(key) && !(_board is not null && SameCat(_board.Category, key))) return;
            if (items.Count == 0)
            {
                var none = Text("no boards yet", 10.5, "TextTertiaryBrush", italic: true);
                none.Margin = new Thickness(14, 0, 0, 6);
                _railList.Children.Add(none);
                return;
            }
            foreach (var b in items) AddBoardRow(b, boards.Count, 10);
        }
    }

    private Control CategoryHeader(string? key, string label, int count, List<string> categories)
    {
        var folded = key is not null && _railCollapsed.Contains(key);
        var row = new Grid { Background = Brushes.Transparent, Margin = new Thickness(0, 4, 0, 2), Cursor = new Cursor(StandardCursorType.Hand) };
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        var chev = Glyph(folded ? "" : "", 9, "TextTertiaryBrush");
        chev.Margin = new Thickness(4, 0, 6, 0);
        row.Children.Add(chev);
        var name = Text(label.ToUpperInvariant(), 10.5, "TextTertiaryBrush", FontWeight.SemiBold);
        name.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        var n = Text(count.ToString(), 10.5, "TextTertiaryBrush");
        n.VerticalAlignment = VerticalAlignment.Center;
        n.Margin = new Thickness(0, 0, 4, 0);
        Grid.SetColumn(n, 2);
        row.Children.Add(n);
        row.PointerPressed += (_, e) => RailPress(row, null, key, true, e);
        row.PointerMoved += (_, e) => RailMove(row, e);
        row.PointerReleased += (_, e) =>
        {
            if (RailRelease(row, e)) return;
            if (key is null) return;
            if (e.InitialPressMouseButton == MouseButton.Left)
            {
                if (!_railCollapsed.Remove(key)) _railCollapsed.Add(key);
                RefreshBoardRail();
            }
            else if (e.InitialPressMouseButton == MouseButton.Right) { e.Handled = true; ShowCategoryMenu(key, row, categories); }
        };
        return row;
    }

    private void AddBoardRow(PlanBoard board, int boardCount, double indent)
    {
        var boardRow = BoardRow(board, boardCount, indent);
        _railRows.Add((boardRow, board));
        _railList.Children.Add(boardRow);
        // The open board's sections hang off it, so the rail reads as "here, and here is what is on it".
        if (ReferenceEquals(board, _board)) AddSectionRows(indent);
    }

    private Control BoardRow(PlanBoard board, int boardCount, double indent)
    {
        var current = ReferenceEquals(board, _board);
        var row = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Margin = new Thickness(indent, 0, 0, 0), Cursor = new Cursor(StandardCursorType.Hand), BorderBrush = current ? Res("AccentBrush") : Brushes.Transparent };
        row.Background = current ? Res("Surface3Brush") : Brushes.Transparent;
        ToolTip.SetTip(row, current ? $"{board.Name}: double-click to rename, right-click for everything else" : $"{board.Name}: click to open, right-click for everything else");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(3)));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        var bar = new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 5, 8, 5) };
        if (current) bar.Bind(Border.BackgroundProperty, this.GetResourceObservable("AccentBrush"));
        grid.Children.Add(bar);
        var name = Text(board.Name, 12.5, current ? "TextPrimaryBrush" : "TextSecondaryBrush", current ? FontWeight.SemiBold : FontWeight.Normal);
        name.VerticalAlignment = VerticalAlignment.Center;
        name.Margin = new Thickness(0, 6, 6, 6);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        var count = Text(board.Nodes.Count == 0 ? "" : board.Nodes.Count.ToString(), 10.5, "TextTertiaryBrush");
        count.VerticalAlignment = VerticalAlignment.Center;
        count.Margin = new Thickness(0, 0, 7, 0);
        Grid.SetColumn(count, 2);
        grid.Children.Add(count);
        if (!board.ShowInDiscord && InDiscordChannel(board))
        {
            // Kept out of the pack's Discord channels (its tick is off): shows without opening every board.
            var keptOut = Glyph("", 11, "TextTertiaryBrush");
            keptOut.Margin = new Thickness(0, 0, 4, 0);
            ToolTip.SetTip(keptOut, "Kept out of Discord - tick Discord at the top of the board to show it there");
            count.Margin = new Thickness(0, 0, 7, 0);
            count.HorizontalAlignment = HorizontalAlignment.Right;
            var tail = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Remove(count);
            tail.Children.Add(keptOut);
            tail.Children.Add(count);
            Grid.SetColumn(tail, 2);
            grid.Children.Add(tail);
        }
        row.Child = grid;

        if (!current)
        {
            row.PointerEntered += (_, _) => row.Background = Res("SurfaceHoverBrush");
            row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        }
        row.PointerPressed += (_, e) => RailPress(row, board, board.Category, false, e);
        row.PointerMoved += (_, e) => RailMove(row, e);
        row.PointerPressed += (_, e) =>
        {
            // Rename is a double-click on the board you're already on (switching redraws the rail).
            if (e.ClickCount == 2 && ReferenceEquals(board, _board) && e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                _ = RenameBoardAsync(board);
            }
        };
        row.PointerReleased += (_, e) =>
        {
            if (RailRelease(row, e)) return;
            if (e.Handled) return;
            if (e.InitialPressMouseButton == MouseButton.Left) SwitchToBoard(board);
            else if (e.InitialPressMouseButton == MouseButton.Right) { e.Handled = true; ShowBoardMenu(board, row, boardCount); }
        };
        return row;
    }

    private void AddSectionRows(double indent)
    {
        if (_board is null) return;
        foreach (var s in _board.Nodes.Where(n => n.Kind == PlanNodeKind.Section))
        {
            var section = s;
            var row = new Border { Margin = new Thickness(indent + 14, 0, 0, 0), Padding = new Thickness(8, 3), CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center, Background = ColorOf(section.Color, Res("BorderStrongBrush")) };
            sp.Children.Add(dot);
            sp.Children.Add(Text(section.Title.Length > 0 ? section.Title : "Section", 11.5, "TextSecondaryBrush"));
            row.Child = sp;
            ToolTip.SetTip(row, "Jump to this section");
            row.PointerEntered += (_, _) => row.Background = Res("SurfaceHoverBrush");
            row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
            row.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) JumpToSection(section); };
            _railList.Children.Add(row);
        }
    }

    private void JumpToSection(PlanNode section)
    {
        if (!_rect.TryGetValue(section.Id, out var r)) return;
        _panX = _viewport.Bounds.Width / 2 - (r.X + r.Width / 2) * _zoom;
        _panY = _viewport.Bounds.Height / 2 - (r.Y + Math.Min(r.Height, 200) / 2) * _zoom;
        ApplyView(true);
    }

    private void SwitchToBoard(PlanBoard board)
    {
        if (ReferenceEquals(board, _board)) return;
        if (_inkGesture is not null) EndInkGesture(cancel: true);
        StashViewport();
        _board = board;
        Plans.SetCurrentBoard(_packId, board);
        _selected.Clear();
        RestoreViewport();
        Rebuild();
    }

    // ── rail actions ────────────────────────────────────────────────────────────

    private async Task NewBoardAsync(string? category = null)
    {
        var home = category ?? _board?.Category;
        var name = await InstanceTabsUi.PromptAsync("New board", "Name", "Plan", "Add");
        if (string.IsNullOrWhiteSpace(name)) return;
        var created = Plans.AddBoard(_packId, name.Trim());
        if (!string.IsNullOrEmpty(home)) Plans.SetBoardCategory(_packId, created, home);
        SwitchToBoard(created); // you made it to use it
        _status.Text = $"Added board '{created.Name}'.";
    }

    private async Task NewCategoryAsync(PlanBoard? moveBoard = null)
    {
        var name = await InstanceTabsUi.PromptAsync("New category", "Name", "", "Add");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (moveBoard is null) Plans.AddBoardCategory(_packId, name.Trim());
        else Plans.SetBoardCategory(_packId, moveBoard, name.Trim());
        RefreshBoardRail();
        if (moveBoard is null) _status.Text = $"Added category '{name.Trim()}'.";
    }

    private async Task RenameBoardAsync(PlanBoard board)
    {
        var name = await InstanceTabsUi.PromptAsync("Rename board", "Name", board.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        Plans.RenameBoard(_packId, board, name.Trim());
        RefreshBoardRail();
    }

    private async Task RenameCategoryAsync(string category)
    {
        var name = await InstanceTabsUi.PromptAsync("Rename category", "Name", category);
        if (string.IsNullOrWhiteSpace(name)) return;
        Plans.RenameBoardCategory(_packId, category, name.Trim());
        RefreshBoardRail();
    }

    private void ShowBoardMenu(PlanBoard board, Control anchor, int boardCount)
    {
        var siblings = Plans.Boards(_packId).Where(b => SameCat(b.Category, board.Category)).ToList();
        var pos = siblings.IndexOf(board);
        var menu = new ContextMenu();
        menu.Items.Add(Item("Open", () => SwitchToBoard(board), !ReferenceEquals(board, _board)));
        menu.Items.Add(Item("Rename", () => _ = RenameBoardAsync(board)));
        menu.Items.Add(Item("Duplicate", () => SwitchToBoard(Plans.DuplicateBoard(_packId, board))));
        var move = new MenuItem { Header = "Move to category" };
        foreach (var cat in Plans.BoardCategories(_packId))
        {
            var captured = cat;
            move.Items.Add(Radio(cat, SameCat(board.Category, captured), () => { Plans.SetBoardCategory(_packId, board, captured); RefreshBoardRail(); }));
        }
        if (move.Items.Count > 0) move.Items.Add(new Separator());
        move.Items.Add(Radio("Uncategorized", string.IsNullOrEmpty(board.Category), () => { Plans.SetBoardCategory(_packId, board, null); RefreshBoardRail(); }));
        move.Items.Add(Item("New category...", () => _ = NewCategoryAsync(board)));
        menu.Items.Add(move);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Move up", () => MoveBoardBy(board, -1), pos > 0));
        menu.Items.Add(Item("Move down", () => MoveBoardBy(board, 1), pos >= 0 && pos < siblings.Count - 1));
        menu.Items.Add(new Separator());
        // The last board can't be deleted: the service would create a replacement right away.
        menu.Items.Add(Item("Delete board", () => _ = DeleteBoardAsync(board), boardCount > 1));
        Open(menu, anchor);
    }

    private void ShowCategoryMenu(string category, Control anchor, List<string> categories)
    {
        var index = categories.FindIndex(c => SameCat(c, category));
        var menu = new ContextMenu();
        menu.Items.Add(Item("New board here", () => _ = NewBoardAsync(category)));
        menu.Items.Add(Item("Rename category", () => _ = RenameCategoryAsync(category)));
        menu.Items.Add(new Separator());
        // MoveBoardCategory takes a position in the list as it stands, so "down" is two places on.
        menu.Items.Add(Item("Move up", () => { Plans.MoveBoardCategory(_packId, category, index - 1); RefreshBoardRail(); }, index > 0));
        menu.Items.Add(Item("Move down", () => { Plans.MoveBoardCategory(_packId, category, index + 2); RefreshBoardRail(); }, index >= 0 && index < categories.Count - 1));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Delete category (boards stay)", () =>
        {
            Plans.RemoveBoardCategory(_packId, category);
            _railCollapsed.Remove(category);
            RefreshBoardRail();
        }));
        Open(menu, anchor);
    }

    /// <summary>Nudges a board one place within its own category.</summary>
    private void MoveBoardBy(PlanBoard board, int direction)
    {
        var boards = Plans.Boards(_packId).ToList();
        var siblings = boards.Where(b => SameCat(b.Category, board.Category)).ToList();
        var pos = siblings.IndexOf(board);
        var swap = pos + direction;
        if (pos < 0 || swap < 0 || swap >= siblings.Count) return;
        var neighbour = boards.IndexOf(siblings[swap]);
        Plans.MoveBoard(_packId, board, direction < 0 ? neighbour : neighbour + 1);
        RefreshBoardRail();
    }

    private async Task DeleteBoardAsync(PlanBoard board)
    {
        if (!await MainWindow.Current.ConfirmAsync("Delete board", $"Delete '{board.Name}' and everything on it?", "Delete", "Cancel", danger: true)) return;
        var wasCurrent = ReferenceEquals(board, _board);
        Plans.RemoveBoard(_packId, board);
        if (!wasCurrent) { RefreshBoardRail(); return; }
        // CurrentBoard() creates a fresh board if the last one just went, so the canvas never points at
        // a board that no longer exists.
        _board = null;
        SwitchToBoard(Plans.CurrentBoard(_packId));
    }
}
