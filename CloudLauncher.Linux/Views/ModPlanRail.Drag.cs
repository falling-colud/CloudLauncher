using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

// The rail: drag a board to reorder it (or move it to another category), or a category heading to
// reorder the categories. The insert point comes from the rows' geometry, so the gaps between rows and
// the space under the last one count; a drag needs vertical intent, since these rows switch the board on
// click and a sideways twitch should not lift one out of the list.
public sealed partial class ModPlanBoard
{
    private const double RailRowGap = 2;

    private readonly List<(Control Row, PlanBoard Board)> _railRows = new();
    private readonly List<(Control Row, string? Category)> _railHeaders = new();
    private readonly Border _railLine = new() { Height = 2, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, IsVisible = false, IsHitTestVisible = false, CornerRadius = new CornerRadius(1) };

    private Control? _railPressRow;
    private PlanBoard? _railPressBoard;
    private string? _railPressCategory;
    private bool _railPressIsCategory;
    private Point _railPressAt;
    private bool _railDragging;
    private string? _railDropCategory;
    private PlanBoard? _railDropAfter;
    private int _railDropCategoryAt = -1;

    private void InitRailDrag()
    {
        _railLine.Bind(Border.BackgroundProperty, this.GetResourceObservable("AccentBrush"));
    }

    private void RailPress(Control row, PlanBoard? board, string? category, bool isCategory, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || e.ClickCount > 1) return;
        _railPressRow = row;
        _railPressBoard = board;
        _railPressCategory = category;
        _railPressIsCategory = isCategory;
        _railPressAt = e.GetPosition(_railList);
        _railDragging = false;
    }

    private void RailMove(Control row, PointerEventArgs e)
    {
        if (!ReferenceEquals(_railPressRow, row)) return;
        var at = e.GetPosition(_railList);
        if (!_railDragging)
        {
            if (Math.Abs(at.Y - _railPressAt.Y) < 6) return;
            if (_railPressIsCategory && _railPressCategory is null) { ForgetRailPress(); return; }
            _railDragging = true;
            e.Pointer.Capture(row);
        }
        if (_railPressIsCategory) ComputeRailCategoryDrop(at.Y);
        else ComputeRailDrop(at.Y);
    }

    /// <summary>The release of a press on a rail row: finishes a drag (true), or lets a click through (false).</summary>
    private bool RailRelease(Control row, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(_railPressRow, row)) return false;
        var dragging = _railDragging;
        var board = _railPressBoard;
        var movedCategory = _railPressIsCategory ? _railPressCategory : null;
        var cat = _railDropCategory;
        var after = _railDropAfter;
        var categoryAt = _railDropCategoryAt;
        ForgetRailPress();
        ClearRailInsertion();
        if (!dragging) return false;
        if (ReferenceEquals(e.Pointer.Captured, row)) e.Pointer.Capture(null);
        e.Handled = true;

        if (movedCategory is not null)
        {
            if (categoryAt >= 0)
            {
                try { Plans.MoveBoardCategory(_packId, movedCategory, categoryAt); }
                catch (Exception ex) { AppLog.LogError(nameof(ModPlanBoard), ex); }
            }
            RefreshBoardRail();
            return true;
        }
        if (board is null) return true;
        try
        {
            Plans.SetBoardCategory(_packId, board, cat); // assign + regroup
            // Re-read: the service rebuilds the flat list when it regroups.
            var boards = Plans.Boards(_packId).ToList();
            int target;
            if (after is not null && !ReferenceEquals(after, board))
                target = boards.IndexOf(after) + 1;
            else
            {
                var first = boards.FirstOrDefault(b => SameCat(b.Category, cat) && !ReferenceEquals(b, board));
                target = boards.IndexOf(first ?? board);
            }
            Plans.MoveBoard(_packId, board, target);
        }
        catch (Exception ex) { AppLog.LogError(nameof(ModPlanBoard), ex); }
        RefreshBoardRail();
        return true;
    }

    private void ForgetRailPress()
    {
        _railPressRow = null;
        _railPressBoard = null;
        _railPressCategory = null;
        _railDragging = false;
    }

    private double RailTop(Control el) => el.TranslatePoint(new Point(0, 0), _railList)?.Y ?? 0;

    /// <summary>Which category the pointer is in and which board a dragged one would land after.</summary>
    private void ComputeRailDrop(double y)
    {
        string? cat = _railHeaders.Count > 0 ? _railHeaders[0].Category : null;
        Control? header = _railHeaders.Count > 0 ? _railHeaders[0].Row : null;
        foreach (var (el, key) in _railHeaders)
            if (RailTop(el) <= y) { cat = key; header = el; }

        var rows = _railRows.Where(r => SameCat(r.Board.Category, cat)).ToList();
        PlanBoard? after = null;
        double lineY;
        if (rows.Count == 0)
            lineY = header is null ? 0 : RailTop(header) + header.Bounds.Height;
        else
        {
            Control? before = null;
            foreach (var (el, b) in rows)
            {
                if (y < RailTop(el) + el.Bounds.Height / 2) { before = el; break; }
                after = b;
            }
            lineY = before is not null
                ? RailTop(before) - RailRowGap / 2
                : RailTop(rows[^1].Row) + rows[^1].Row.Bounds.Height + RailRowGap / 2;
        }
        _railDropCategory = cat;
        _railDropAfter = after;
        ShowRailInsertion(lineY);
    }

    private void ComputeRailCategoryDrop(double y)
    {
        var blocks = RailCategoryBlocks();
        var real = blocks.Where(b => b.Category is not null).ToList();
        var at = real.Count;
        for (var i = 0; i < real.Count; i++)
            if (y < (real[i].Top + real[i].Bottom) / 2) { at = i; break; }

        double lineY;
        if (at < real.Count)
        {
            var index = blocks.IndexOf(real[at]);
            lineY = index == 0 ? 1 : (blocks[index - 1].Bottom + real[at].Top) / 2;
        }
        else if (real.Count > 0)
        {
            var index = blocks.IndexOf(real[^1]);
            lineY = index + 1 < blocks.Count
                ? (real[^1].Bottom + blocks[index + 1].Top) / 2
                : real[^1].Bottom + RailRowGap / 2;
        }
        else lineY = 1;

        _railDropCategoryAt = real.Count == 0 ? -1 : at;
        ShowRailInsertion(lineY);
    }

    private List<(string? Category, double Top, double Bottom)> RailCategoryBlocks()
    {
        var blocks = new List<(string? Category, double Top, double Bottom)>();
        var headers = _railHeaders.ToDictionary(h => h.Row, h => h.Category);
        foreach (var child in _railList.Children)
        {
            if (!child.IsVisible) continue;
            var top = RailTop(child);
            var bottom = top + child.Bounds.Height;
            if (headers.TryGetValue(child, out var category)) blocks.Add((category, top, bottom));
            else if (blocks.Count > 0) blocks[^1] = (blocks[^1].Category, blocks[^1].Top, Math.Max(blocks[^1].Bottom, bottom));
        }
        return blocks;
    }

    private void ShowRailInsertion(double y)
    {
        _railLine.Margin = new Thickness(2, Math.Max(0, y - 1), 2, 0);
        _railLine.IsVisible = true;
    }

    private void ClearRailInsertion()
    {
        _railDropCategory = null;
        _railDropAfter = null;
        _railDropCategoryAt = -1;
        _railLine.IsVisible = false;
    }
}
