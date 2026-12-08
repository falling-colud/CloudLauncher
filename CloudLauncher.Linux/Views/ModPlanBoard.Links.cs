using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

// Drawing arrows by hand: drag a card's edge dot (it shows on hover) onto another card, or press on a
// card's outline to drag out an arrow pinned at that point. Both end in TryAddLink. A click on the dot
// carries on as click-then-click (the arrow tool's way).
public sealed partial class ModPlanBoard
{
    private static Vector Diff(Point a, Point b) => new(a.X - b.X, a.Y - b.Y);

    private const double OutlineOuterPx = 9, OutlineInnerPx = 5, DotReachPx = 10, DotPx = 13;

    private sealed class LinkState
    {
        public required PlanNode From;
        public PlanAnchor? Anchor;
        public Point Down;
        public bool Moved, PressedInside, FromDot;
    }

    private LinkState? _link;
    private PlanNode? _dotNode;
    private bool _anchorHover;

    private Point DotCentre(PlanNode node, Rect r) =>
        new(r.Right, node.Kind == PlanNodeKind.Section ? r.Y + SectionHeaderH / 2 : r.Y + r.Height / 2);

    /// <summary>The card whose edge dot is under the point (topmost first).</summary>
    private PlanNode? DotAt(Point board)
    {
        if (_board is null) return null;
        var reach = DotReachPx / Math.Max(0.05, _zoom);
        for (var i = _board.Nodes.Count - 1; i >= 0; i--)
        {
            var n = _board.Nodes[i];
            if (!_rect.TryGetValue(n.Id, out var r)) continue;
            var c = DotCentre(n, r);
            if (Math.Abs(board.X - c.X) <= reach && Math.Abs(board.Y - c.Y) <= reach) return n;
        }
        return null;
    }

    private bool TryBeginLink(Point board, PlanNode? hit)
    {
        if (_arrowTool || _drawMode || _board is null) return false;
        if (DotAt(board) is { } dotNode)
        {
            BeginLink(dotNode, null, board, fromDot: true);
            return true;
        }
        if (ArrowTargetAt(board) is { Anchor: { } anchor } t && !(hit is not null && OnGrip(hit, board)))
        {
            BeginLink(t.Node, anchor, board, fromDot: false);
            return true;
        }
        return false;
    }

    private void BeginLink(PlanNode from, PlanAnchor? anchor, Point board, bool fromDot)
    {
        _link = new LinkState
        {
            From = from, Anchor = anchor, Down = board, FromDot = fromDot,
            PressedInside = _rect.TryGetValue(from.Id, out var r) && r.Contains(board)
        };
        _overlay.SetMarker(null, 0);
        _status.Text = "Drop on a card - near its outline to pin the end there...";
    }

    private void LinkMove(Point board)
    {
        if (_link is not { } l) return;
        if (!l.Moved && Diff(board, l.Down).Length * _zoom < 5) return;
        l.Moved = true;
        _overlay.SetDot(null, 0);
        _overlay.SetLink(LinkPreviewGeometry(l.From, l.Anchor, board));
    }

    private void FinishLink(Point drop)
    {
        if (_link is not { } l) return;
        _link = null;
        _overlay.SetLink(null);
        _overlay.SetDot(null, 0);
        if (l.Moved && ArrowTargetAt(drop) is { } target && target.Node.Id != l.From.Id)
        {
            TryAddLink(l.From, l.Anchor, target.Node, target.Anchor);
            return;
        }
        Rebuild(); // resets the status line this drag left
        if (l.Moved) return;
        if (l.FromDot) BeginPendingArrow(l.From);
        else if (l.PressedInside) { SelectOnly(l.From.Id); ReportSelection(); }
        else ClearSelection();
    }

    private void CancelLink()
    {
        _link = null;
        _overlay.SetLink(null);
        _overlay.SetDot(null, 0);
        _overlay.SetMarker(null, 0);
    }

    /// <summary>The edge dot of the hovered card, and the outline point a press would pin an arrow to.</summary>
    private void UpdateAnchorHover(Point board)
    {
        if (_arrowTool || _drawMode || _board is null || _panning)
        {
            if (_dotNode is not null || _anchorHover) ClearAnchorHover();
            return;
        }
        var zoom = Math.Max(0.05, _zoom);
        var dotNode = DotAt(board);
        if (dotNode is null)
        {
            // Any card the pointer is over shows its dot.
            for (var i = _board.Nodes.Count - 1; i >= 0 && dotNode is null; i--)
            {
                var n = _board.Nodes[i];
                if (_rect.TryGetValue(n.Id, out var r) && r.Inflate(DotReachPx / zoom).Contains(board)) dotNode = n;
            }
        }
        if (!ReferenceEquals(dotNode, _dotNode))
        {
            _dotNode = dotNode;
            _overlay.SetDot(dotNode is not null && _rect.TryGetValue(dotNode.Id, out var rr) ? DotCentre(dotNode, rr) : null, DotPx / zoom);
        }

        Point? marker = null;
        if (DotAt(board) is null && ArrowTargetAt(board) is { Anchor: { } a } t && _rect.TryGetValue(t.Node.Id, out var tr))
        {
            var (p, nx, ny) = AnchorOnCard(tr, a);
            marker = new Point(p.X - nx * 3, p.Y - ny * 3);
        }
        _overlay.SetMarker(marker, Math.Clamp(11 / zoom, 7, 30));
        var hover = marker is not null || DotAt(board) is not null;
        if (hover == _anchorHover) return;
        _anchorHover = hover;
        _viewport.Cursor = hover ? new Cursor(StandardCursorType.Cross) : null;
    }

    private void ClearAnchorHover()
    {
        _dotNode = null;
        _anchorHover = false;
        _overlay.SetDot(null, 0);
        _overlay.SetMarker(null, 0);
        if (!_arrowTool && !_drawMode) _viewport.Cursor = null;
    }

    /// <summary>Draws an arrow between two cards, each end pinned to its anchor or (null) automatic. If an
    /// arrow already runs between them the same way and this one pins an end, that arrow is re-pinned
    /// instead. Otherwise a pair links only once.</summary>
    private void TryAddLink(PlanNode from, PlanNode to) => TryAddLink(from, null, to, null);

    private void TryAddLink(PlanNode from, PlanAnchor? fromAnchor, PlanNode to, PlanAnchor? toAnchor)
    {
        if (_board is null || from.Id == to.Id) return;

        var same = _board.Edges.FirstOrDefault(x => x.FromId == from.Id && x.ToId == to.Id);
        if (same is not null && (fromAnchor is not null || toAnchor is not null))
        {
            same.FromAnchor = fromAnchor;
            same.ToAnchor = toAnchor;
            Commit();
            Rebuild();
            _status.Text = "Arrow re-pinned to the new points.";
            return;
        }
        if (same is not null || _board.Edges.Any(x => x.FromId == to.Id && x.ToId == from.Id))
        {
            _status.Text = "Those cards are already linked.";
            return;
        }
        _board.Edges.Add(new PlanEdge { FromId = from.Id, ToId = to.Id, FromAnchor = fromAnchor, ToAnchor = toAnchor });
        Commit();
        Rebuild();
        _status.Text = "Arrow added  ·  right-click it to give it a label";
    }

    /// <summary>What an arrow end at a board point attaches to. Well inside a card: that card, attached
    /// automatically. On or just around its outline: that card, pinned to the nearest outline point. A
    /// section counts by its outline, plus its title strip for an automatic end.</summary>
    private (PlanNode Node, PlanAnchor? Anchor)? ArrowTargetAt(Point p)
    {
        if (_board is null) return null;
        var zoom = Math.Max(0.05, _zoom);
        double outer = OutlineOuterPx / zoom, inner = OutlineInnerPx / zoom;
        PlanNode? near = null;
        var nearDist = double.MaxValue;

        for (var i = _board.Nodes.Count - 1; i >= 0; i--)
        {
            var n = _board.Nodes[i];
            if (n.Kind == PlanNodeKind.Section || !_rect.TryGetValue(n.Id, out var r)) continue;
            if (r.Contains(p)) return (n, DistanceToOutline(r, p) <= inner ? NearestAnchor(r, p) : null);
            Consider(n, r, outer);
        }
        foreach (var n in _board.Nodes.Where(n => n.Kind == PlanNodeKind.Section))
            if (_rect.TryGetValue(n.Id, out var r)) Consider(n, r, r.Contains(p) ? inner : outer);

        if (near is not null) return (near, NearestAnchor(_rect[near.Id], p));

        var strip = _board.Nodes.LastOrDefault(n => n.Kind == PlanNodeKind.Section
            && _rect.TryGetValue(n.Id, out var r) && new Rect(r.X, r.Y, r.Width, SectionHeaderH).Contains(p));
        return strip is null ? null : (strip, null);

        void Consider(PlanNode n, Rect r, double reach)
        {
            var d = DistanceToOutline(r, p);
            if (d <= reach && d < nearDist) { near = n; nearDist = d; }
        }
    }

    private static double DistanceToOutline(Rect r, Point p)
    {
        if (r.Contains(p)) return Math.Min(Math.Min(p.X - r.Left, r.Right - p.X), Math.Min(p.Y - r.Top, r.Bottom - p.Y));
        var dx = Math.Max(Math.Max(r.Left - p.X, 0), p.X - r.Right);
        var dy = Math.Max(Math.Max(r.Top - p.Y, 0), p.Y - r.Bottom);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>The point of a card's outline nearest to the point, as an anchor: kept clear of the rounded
    /// corners and snapped to the middle of a side when close.</summary>
    private PlanAnchor NearestAnchor(Rect r, Point p)
    {
        const double corner = 12;
        var snap = 8 / Math.Max(0.05, _zoom);
        double x = Math.Clamp(p.X, r.Left, r.Right), y = Math.Clamp(p.Y, r.Top, r.Bottom);
        double left = x - r.Left, right = r.Right - x, top = y - r.Top, bottom = r.Bottom - y;
        var side = Math.Min(Math.Min(left, right), Math.Min(top, bottom));

        if (side == left || side == right)
        {
            x = side == left ? r.Left : r.Right;
            var mid = r.Top + r.Height / 2;
            var inset = Math.Min(corner, r.Height / 2);
            y = Math.Abs(y - mid) <= snap ? mid : Math.Clamp(y, r.Top + inset, r.Bottom - inset);
        }
        else
        {
            y = side == top ? r.Top : r.Bottom;
            var mid = r.Left + r.Width / 2;
            var inset = Math.Min(corner, r.Width / 2);
            x = Math.Abs(x - mid) <= snap ? mid : Math.Clamp(x, r.Left + inset, r.Right - inset);
        }
        return new PlanAnchor { X = Math.Round((x - r.X) / r.Width, 4), Y = Math.Round((y - r.Y) / r.Height, 4) };
    }

    /// <summary>The dashed preview of the arrow being drawn, shaped like the final arrow.</summary>
    private Geometry? LinkPreviewGeometry(PlanNode from, PlanAnchor? fromAnchor, Point pointer)
    {
        if (!_rect.TryGetValue(from.Id, out var fr)) return null;
        (Point Point, double Nx, double Ny)? pa = fromAnchor is null ? null : AnchorOnCard(fr, fromAnchor);
        (Point Point, double Nx, double Ny)? pb = null;
        var end = pointer;
        if (ArrowTargetAt(pointer) is { } t && t.Node.Id != from.Id && _rect.TryGetValue(t.Node.Id, out var tr))
        {
            pb = t.Anchor is { } ta ? AnchorOnCard(tr, ta) : null;
            end = pb?.Point ?? BorderPoint(tr, pa?.Point ?? Centre(fr));
        }
        var start = pa?.Point ?? BorderPoint(fr, end);
        if (Diff(end, start).Length < 2) return null;
        return EdgeShape(start, pa is { } a ? (a.Nx, a.Ny) : null, end, pb is { } b ? (b.Nx, b.Ny) : null).Geometry();
    }
}
