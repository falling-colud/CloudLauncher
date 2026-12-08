using Avalonia;
using Avalonia.Input;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

// The Select tool: circle lines (or tap one), then drag them, recolour them, re-size them, copy, duplicate
// or delete them. A press inside the selection's box moves it whatever the tool (the eraser still rubs).
public sealed partial class ModPlanBoard
{
    private readonly HashSet<string> _inkSelected = new(StringComparer.Ordinal);
    private List<PlanStroke>? _inkClipboard;
    private bool _inkClipboardNewer;

    private InkGestureKind InkKindFor(Point at)
    {
        if (_inkTool == InkTool.Eraser) return InkGestureKind.Erase;
        if (_inkSelected.Count > 0 && InSelectionBox(ToBoard(at))) return InkGestureKind.Move;
        if (_inkSelected.Count > 0) ClearInkSelection();
        return _inkTool == InkTool.Select ? InkGestureKind.Lasso : InkGestureKind.Draw;
    }

    private bool InSelectionBox(Point board)
    {
        if (_ink.SelectionBounds() is not { } box) return false;
        return box.Inflate(8 / _zoom).Contains(board);
    }

    private List<PlanStroke> SelectedStrokes() =>
        _board?.Strokes?.Where(s => _inkSelected.Contains(s.Id)).ToList() ?? new();

    private void SetInkSelection(IEnumerable<string> ids)
    {
        _inkSelected.Clear();
        foreach (var id in ids) _inkSelected.Add(id);
        SyncInkSelection();
        if (_drawMode) _status.Text = DrawPrompt;
        UpdateInkPalette();
    }

    private void ClearInkSelection()
    {
        if (_inkSelected.Count == 0) return;
        SetInkSelection([]);
    }

    /// <summary>Keeps the selection to lines that still exist (after an undo, an erase or a sync).</summary>
    private void SyncInkSelection()
    {
        var alive = _board?.Strokes?.Select(s => s.Id).ToHashSet() ?? new HashSet<string>();
        _inkSelected.RemoveWhere(id => !alive.Contains(id));
        _ink.SelectedIds.Clear();
        foreach (var id in _inkSelected) _ink.SelectedIds.Add(id);
        _ink.InvalidateVisual();
    }

    /// <summary>Selects what the lasso goes round (most of a line inside it), or, for a tap, the line under it.</summary>
    private void FinishLasso(InkGesture g)
    {
        if (_board?.Strokes is not { Count: > 0 } strokes || g.Lasso is not { } lasso) { ClearInkSelection(); return; }
        var length = 0.0;
        for (var i = 1; i < lasso.Count; i++) length += Diff(lasso[i], lasso[i - 1]).Length;

        if (lasso.Count < 3 || length * _zoom < 12)
        {
            var hit = StrokeAt(lasso[0]);
            SetInkSelection(hit is null ? [] : [hit.Id]);
            return;
        }
        double x0 = lasso.Min(p => p.X), y0 = lasso.Min(p => p.Y), x1 = lasso.Max(p => p.X), y1 = lasso.Max(p => p.Y);
        var box = new Rect(x0, y0, x1 - x0, y1 - y0);
        var picked = new List<string>();
        foreach (var s in strokes)
            if (_ink.BoundsOf(s).Intersects(box) && FractionInside(PlanInkCodec.Decode(s.Points), lasso) >= 0.6)
                picked.Add(s.Id);
        SetInkSelection(picked);
    }

    /// <summary>How much of a line's length lies inside the loop, sampled along it (a straight line is
    /// stored as its two ends, so only the stored points would never do).</summary>
    private double FractionInside(IReadOnlyList<InkPoint> pts, List<Point> loop)
    {
        if (pts.Count == 0) return 0;
        var step = 3 / _zoom;
        int inside = 0, total = 0;
        void Test(double x, double y)
        {
            total++;
            if (PointInLoop(x, y, loop)) inside++;
        }
        Test(pts[0].X, pts[0].Y);
        for (var i = 1; i < pts.Count; i++)
        {
            var a = pts[i - 1];
            var b = pts[i];
            var len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            var n = Math.Max(1, (int)Math.Ceiling(len / step));
            for (var k = 1; k <= n; k++) Test(a.X + (b.X - a.X) * k / n, a.Y + (b.Y - a.Y) * k / n);
        }
        return total == 0 ? 0 : inside / (double)total;
    }

    private static bool PointInLoop(double x, double y, List<Point> loop)
    {
        var inside = false;
        for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
        {
            var a = loop[i];
            var b = loop[j];
            if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>The topmost line within a few screen pixels of a board point.</summary>
    private PlanStroke? StrokeAt(Point board)
    {
        if (_board?.Strokes is not { } strokes) return null;
        var reach = 8 / _zoom;
        for (var i = strokes.Count - 1; i >= 0; i--)
        {
            var s = strokes[i];
            if (!_ink.BoundsOf(s).Inflate(reach).Contains(board)) continue;
            var pts = PlanInkCodec.Decode(s.Points);
            var near = reach + s.Width / 2;
            if (pts.Count == 1 && Math.Abs(pts[0].X - board.X) + Math.Abs(pts[0].Y - board.Y) < near * 2) return s;
            for (var k = 1; k < pts.Count; k++)
                if (InkShapes.DistToSegment(board, new Point(pts[k - 1].X, pts[k - 1].Y), new Point(pts[k].X, pts[k].Y)) <= near)
                    return s;
        }
        return null;
    }

    private static PlanStroke Translated(PlanStroke s, Vector by, bool sameId) =>
        s.WithPoints(PlanInkCodec.Encode(PlanInkCodec.Decode(s.Points)
            .Select(p => p with { X = p.X + by.X, Y = p.Y + by.Y }).ToList()), sameId);

    private void MoveSelectedStrokes(Vector by)
    {
        if (_board?.Strokes is not { } strokes) return;
        _board.Strokes = strokes.Select(s => _inkSelected.Contains(s.Id) ? Translated(s, by, true) : s).ToList();
        _ink.SetStrokes(_board.Strokes);
        SyncInkSelection();
        Commit();
    }

    /// <summary>Recolours (and with a width, re-sizes) the selected lines.</summary>
    private void RestyleSelectedStrokes(string? color, bool setColor, double? widthPx)
    {
        if (_board?.Strokes is not { } strokes || _inkSelected.Count == 0) return;
        _board.Strokes = strokes.Select(s => !_inkSelected.Contains(s.Id) ? s
            : s.WithLook(setColor ? color : s.Color, widthPx is { } w ? Math.Round(w / _zoom, 3) : s.Width)).ToList();
        _ink.SetStrokes(_board.Strokes);
        SyncInkSelection();
        Commit();
    }

    private void DeleteSelectedStrokes()
    {
        if (_board?.Strokes is not { } strokes || _inkSelected.Count == 0) return;
        var left = strokes.Where(s => !_inkSelected.Contains(s.Id)).ToList();
        var gone = strokes.Count - left.Count;
        _board.Strokes = left.Count > 0 ? left : null;
        _inkSelected.Clear();
        _ink.SetStrokes(_board.Strokes);
        SyncInkSelection();
        Commit();
        UpdateInkPalette();
        _status.Text = $"Deleted {gone} line{(gone == 1 ? "" : "s")}.";
    }

    private void CopySelectedStrokes()
    {
        var picked = SelectedStrokes();
        if (picked.Count == 0) return;
        _inkClipboard = picked;
        _inkClipboardNewer = true;
        _status.Text = $"Copied {picked.Count} line{(picked.Count == 1 ? "" : "s")}.";
    }

    /// <summary>Puts copied lines a little down and right of where they were, selected.</summary>
    private void PasteStrokes(List<PlanStroke> strokes)
    {
        if (_board is null || strokes.Count == 0) return;
        var shift = new Vector(GridCell, GridCell);
        var pasted = strokes.Select(s => Translated(s, shift, false)).ToList();
        (_board.Strokes ??= new()).AddRange(pasted);
        if (!_drawMode) SetDrawMode(true);
        _ink.SetStrokes(_board.Strokes);
        SetInkSelection(pasted.Select(s => s.Id));
        Commit();
        _status.Text = $"Pasted {pasted.Count} line{(pasted.Count == 1 ? "" : "s")}.";
    }

    /// <summary>Delete, Ctrl+C, Ctrl+V and Ctrl+D for lines; false when the key is not theirs.</summary>
    private bool HandleInkSelectionKey(KeyEventArgs e)
    {
        var ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (!ctrl && e.KeyModifiers == KeyModifiers.None && _inkSelected.Count > 0)
        {
            if (e.Key is Key.Delete or Key.Back) { DeleteSelectedStrokes(); return true; }
            if (e.Key == Key.Escape) { ClearInkSelection(); return true; }
        }
        if (!ctrl) return false;
        if (e.Key == Key.C && _inkSelected.Count > 0) { CopySelectedStrokes(); return true; }
        if (e.Key == Key.D && _inkSelected.Count > 0) { PasteStrokes(SelectedStrokes()); return true; }
        if (e.Key == Key.V && _inkClipboard is { Count: > 0 } clip && (_inkClipboardNewer || _clipboard is null))
        {
            PasteStrokes(clip);
            return true;
        }
        return false;
    }
}
