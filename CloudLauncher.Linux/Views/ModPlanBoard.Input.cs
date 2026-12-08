using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

// The pointer: panning, zooming, selecting, dragging and resizing cards, arrows, and every menu.
public sealed partial class ModPlanBoard
{
    private sealed class DragState
    {
        public required PlanNode Node;
        public Point Start;
        public double OrigX, OrigY;
        public List<(PlanNode Node, double X, double Y)> Carried = new();
        public bool CollapseOnUp;
    }

    private sealed class ResizeState
    {
        public required PlanNode Node;
        public Point Start;
        public double OrigW, OrigH, OrigText;
    }

    private sealed class MarqueeState
    {
        public Point Start;
        public HashSet<string> Base = new();
    }

    private DragState? _drag;
    private bool _dragMoved;
    private ResizeState? _resize;
    private MarqueeState? _marquee;
    private bool _panning;
    private Point _panStart;
    private double _panOrigX, _panOrigY;
    private IPointer? _capturedBy;

    // arrow tool: click the card an arrow starts from, then the card it points to
    private bool _arrowTool;
    private PlanNode? _arrowFrom;

    // fingers on the board
    private readonly Dictionary<int, Point> _touches = new();
    private bool _touchPan;
    private (double Dist, double Zoom, Point Mid, Point BoardMid)? _pinch;
    private double _pinchBaseZoom = -1;

    private string ArrowPrompt => _arrowFrom is null
        ? "Click the card an arrow starts from  ·  Esc to stop"
        : "Now click the card it points to  ·  Esc to cancel";

    private void InitInput()
    {
        _viewport.PointerPressed += OnPress;
        _viewport.PointerMoved += OnMove;
        _viewport.PointerReleased += OnRelease;
        _viewport.PointerCaptureLost += OnCaptureLost;
        _viewport.PointerWheelChanged += OnWheel;
        _viewport.PointerExited += (_, _) => { _ink.ShowDot(null, 0, null, false); _ink.ShowRing(null, 0); };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        _viewport.AddHandler(Gestures.PinchEvent, OnPinch);
        _viewport.AddHandler(Gestures.PinchEndedEvent, (_, _) => _pinchBaseZoom = -1);
    }

    // ── hit testing ─────────────────────────────────────────────────────────────

    private const double GripSize = 16;

    private PlanNode? HitNode(Point p)
    {
        if (_board is null) return null;
        for (var i = _board.Nodes.Count - 1; i >= 0; i--)
        {
            var n = _board.Nodes[i];
            if (n.Kind != PlanNodeKind.Section && _rect.TryGetValue(n.Id, out var r) && r.Contains(p)) return n;
        }
        for (var i = _board.Nodes.Count - 1; i >= 0; i--)
        {
            var n = _board.Nodes[i];
            if (n.Kind == PlanNodeKind.Section && _rect.TryGetValue(n.Id, out var r)
                && new Rect(r.X, r.Y, r.Width, SectionHeaderH).Contains(p)) return n;
        }
        return null;
    }

    /// <summary>The section whose body (not only its header) holds a point, for the menu.</summary>
    private PlanNode? SectionAt(Point p) => SectionOver(p);

    private bool OnGrip(PlanNode n, Point p) =>
        n.Kind is PlanNodeKind.Note or PlanNodeKind.Section && _rect.TryGetValue(n.Id, out var r)
        && new Rect(r.Right - GripSize, r.Bottom - GripSize, GripSize, GripSize).Contains(p);

    private PlanEdge? EdgeAt(Point p)
    {
        var reach = 9 / _zoom;
        PlanEdge? best = null;
        var bestD = reach;
        foreach (var (edge, samples) in _linkHits)
            for (var i = 0; i + 1 < samples.Length; i++)
            {
                var d = InkShapes.DistToSegment(p, samples[i], samples[i + 1]);
                if (d < bestD) { bestD = d; best = edge; }
            }
        return best;
    }

    // ── pointer ─────────────────────────────────────────────────────────────────

    private void OnPress(object? sender, PointerPressedEventArgs e)
    {
        if (_board is null) return;
        var type = e.Pointer.Type;
        var props = e.GetCurrentPoint(_viewport).Properties;
        var at = e.GetPosition(_viewport);
        _viewport.Focus();

        if (type == PointerType.Pen) PenSeen();
        else if (type == PointerType.Touch && PenNear) return; // a palm beside the pen

        // The back of the pen erases at any time.
        if (type == PointerType.Pen && (props.IsEraser || props.IsInverted))
        {
            Capture(e);
            BeginInkGesture(InkGestureKind.Erase, e, at);
            e.Handled = true;
            return;
        }

        if (type == PointerType.Touch)
        {
            _touches[e.Pointer.Id] = at;
            Capture(e);
            if (_touches.Count >= 2) { CancelSingleGestures(); BeginPinch(); e.Handled = true; return; }
            if (_drawMode && !App.State.Settings.PlanInkTouchDraws) { BeginPan(at); e.Handled = true; return; }
        }

        if (_drawMode)
        {
            if (props.IsMiddleButtonPressed) { Capture(e); BeginPan(at); e.Handled = true; return; }
            if (props.IsLeftButtonPressed || type == PointerType.Pen)
            {
                Capture(e);
                BeginInkGesture(InkKindFor(at), e, at);
                e.Handled = true;
            }
            return;
        }

        if (props.IsMiddleButtonPressed) { Capture(e); BeginPan(at); e.Handled = true; return; }
        if (!props.IsLeftButtonPressed) return; // a right press waits for its release (the menu)

        var board = ToBoard(at);
        var hit = HitNode(board);
        Capture(e);

        if (_arrowTool)
        {
            if (hit is not null) OnArrowCardClick(hit);
            else if (_arrowFrom is not null) CancelPendingArrow();
            e.Handled = true;
            return;
        }

        if (TryBeginLink(board, hit)) { e.Handled = true; return; }

        if (hit is null)
        {
            if (e.ClickCount == 2) { AddNoteNode(board, edit: true); return; }
            if ((e.KeyModifiers & KeyModifiers.Shift) != 0)
            {
                _marquee = new MarqueeState { Start = board, Base = new HashSet<string>(_selected) };
                return;
            }
            ClearSelection();
            _status.Text = "";
            BeginPan(at);
            return;
        }

        if (OnGrip(hit, board) && _rect.TryGetValue(hit.Id, out var rect))
        {
            _resize = new ResizeState { Node = hit, Start = board, OrigW = rect.Width, OrigH = rect.Height, OrigText = hit.Kind == PlanNodeKind.Note ? NoteTextH(hit, rect.Width) : rect.Height };
            return;
        }

        if (e.ClickCount == 2) { OnCardDoubleClick(hit); return; }

        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        var collapse = false;
        if (shift)
        {
            if (!_selected.Remove(hit.Id)) _selected.Add(hit.Id);
            ApplySelectionVisual();
            ReportSelection();
        }
        else if (!_selected.Contains(hit.Id)) SelectOnly(hit.Id);
        else if (_selected.Count > 1) collapse = true; // a plain click on a picked card keeps the group so it can be dragged

        if (shift && !_selected.Contains(hit.Id)) return;
        var shown = _rect.TryGetValue(hit.Id, out var r) ? r : new Rect(hit.X, hit.Y, 0, 0);
        _drag = new DragState { Node = hit, Start = board, OrigX = shown.X, OrigY = shown.Y, CollapseOnUp = collapse };
        _dragMoved = false;
        foreach (var other in CarriedWith(hit))
        {
            var rr = _rect.TryGetValue(other.Id, out var o) ? o : new Rect(other.X, other.Y, 0, 0);
            _drag.Carried.Add((other, rr.X, rr.Y));
        }
    }

    private void Capture(PointerPressedEventArgs e)
    {
        e.Pointer.Capture(_viewport);
        _capturedBy = e.Pointer;
    }

    private void OnMove(object? sender, PointerEventArgs e)
    {
        var type = e.Pointer.Type;
        if (type == PointerType.Pen) PenSeen();
        var at = e.GetPosition(_viewport);

        if (type == PointerType.Touch && _touches.ContainsKey(e.Pointer.Id))
        {
            _touches[e.Pointer.Id] = at;
            if (_pinch is not null) { UpdatePinch(); return; }
        }
        if (_link is not null) { LinkMove(ToBoard(at)); return; }
        if (_inkGesture is not null) { InkGestureMove(e, at); return; }
        if (_drawMode) { HoverInk(e, at); return; }

        var board = ToBoard(at);
        if (_panning)
        {
            _panX = _panOrigX + (at.X - _panStart.X);
            _panY = _panOrigY + (at.Y - _panStart.Y);
            ApplyView(true);
            return;
        }
        if (_resize is not null) { ResizeTo(board); return; }
        if (_drag is not null) { DragTo(board); return; }
        if (_marquee is not null) { UpdateMarquee(board); return; }
        if (_arrowFrom is not null && _rect.TryGetValue(_arrowFrom.Id, out var from))
            _overlay.Set(null, (Centre(from), board));
        else if (_drag is null) UpdateAnchorHover(board);
    }

    private void OnRelease(object? sender, PointerReleasedEventArgs e)
    {
        var type = e.Pointer.Type;
        var at = e.GetPosition(_viewport);
        if (type == PointerType.Touch)
        {
            _touches.Remove(e.Pointer.Id);
            if (_pinch is not null)
            {
                if (_touches.Count < 2) _pinch = null;
                if (_touches.Count == 0) _touchPan = false;
                return;
            }
        }
        if (_link is not null) { FinishLink(ToBoard(at)); ReleaseCapture(e); return; }
        if (_inkGesture is not null) { EndInkGesture(cancel: false); ReleaseCapture(e); return; }

        var wasPanning = _panning;
        var panMoved = wasPanning && (Math.Abs(at.X - _panStart.X) + Math.Abs(at.Y - _panStart.Y) > 3);
        if (_panning) { _panning = false; _touchPan = false; }
        if (_resize is not null)
        {
            _resize = null;
            Commit();
            Rebuild();
        }
        else if (_drag is not null) FinishDrag();
        else if (_marquee is not null)
        {
            _marquee = null;
            _overlay.Set(null, null);
            ReportSelection();
        }
        ReleaseCapture(e);

        // A right-click that did not pan opens the menu for what is under it.
        if (e.InitialPressMouseButton == MouseButton.Right && !_drawMode && !_arrowTool)
        {
            e.Handled = true;
            ShowBoardMenuAt(ToBoard(at));
        }
        else if (e.InitialPressMouseButton == MouseButton.Right && _arrowTool && _arrowFrom is not null)
            CancelPendingArrow();
        _ = panMoved;
    }

    private void ReleaseCapture(PointerReleasedEventArgs e)
    {
        if (ReferenceEquals(e.Pointer.Captured, _viewport)) e.Pointer.Capture(null);
    }

    private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        // Something took the pointer: finish what was in progress as a release would.
        if (_link is not null) CancelLink();
        if (_inkGesture is not null) EndInkGesture(cancel: false);
        _panning = false;
        if (_drag is not null) FinishDrag();
        if (_resize is not null) { _resize = null; Commit(); Rebuild(); }
        if (_marquee is not null) { _marquee = null; _overlay.Set(null, null); }
    }

    private void CancelSingleGestures()
    {
        _panning = false;
        _touchPan = false;
        _marquee = null;
        _overlay.Set(null, null);
        if (_inkGesture is not null) EndInkGesture(cancel: true);
        if (_drag is not null)
        {
            // Put the card back where it was.
            foreach (var (n, x, y) in _drag.Carried) MoveNode(n, x, y);
            MoveNode(_drag.Node, _drag.OrigX, _drag.OrigY);
            _drag = null;
            RedrawEdges();
        }
        _resize = null;
    }

    private void BeginPan(Point at)
    {
        _panning = true;
        _touchPan = true;
        _panStart = at;
        _panOrigX = _panX;
        _panOrigY = _panY;
    }

    // ── fingers ─────────────────────────────────────────────────────────────────

    private void BeginPinch()
    {
        var pts = _touches.Values.Take(2).ToArray();
        var mid = new Point((pts[0].X + pts[1].X) / 2, (pts[0].Y + pts[1].Y) / 2);
        var dist = Math.Max(1, Math.Sqrt((pts[0].X - pts[1].X) * (pts[0].X - pts[1].X) + (pts[0].Y - pts[1].Y) * (pts[0].Y - pts[1].Y)));
        _pinch = (dist, _zoom, mid, ToBoard(mid));
    }

    private void UpdatePinch()
    {
        if (_pinch is not { } p || _touches.Count < 2) return;
        var pts = _touches.Values.Take(2).ToArray();
        var mid = new Point((pts[0].X + pts[1].X) / 2, (pts[0].Y + pts[1].Y) / 2);
        var dist = Math.Max(1, Math.Sqrt((pts[0].X - pts[1].X) * (pts[0].X - pts[1].X) + (pts[0].Y - pts[1].Y) * (pts[0].Y - pts[1].Y)));
        _zoom = Math.Clamp(p.Zoom * dist / p.Dist, MinZoom, MaxZoom);
        _panX = mid.X - _zoom * p.BoardMid.X;
        _panY = mid.Y - _zoom * p.BoardMid.Y;
        ApplyView(true);
    }

    /// <summary>The touchpad's pinch.</summary>
    private void OnPinch(object? sender, PinchEventArgs e)
    {
        if (_inkGesture is not null) return;
        if (_pinchBaseZoom < 0) _pinchBaseZoom = _zoom;
        var s = Math.Clamp(_pinchBaseZoom * e.Scale, MinZoom, MaxZoom);
        ZoomAt(e.ScaleOrigin, s / _zoom);
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        e.Handled = true;
        // With the pen near the screen a wheel is a palm on the touchpad.
        if (PenNear) return;
        // Zooming in the middle of a line would bend it: the points so far are on screen, not on the board.
        if (_inkGesture is not null) return;
        var at = e.GetPosition(_viewport);
        if ((e.KeyModifiers & KeyModifiers.Shift) != 0)
        {
            _panX += e.Delta.Y * 60 + e.Delta.X * 60;
            ApplyView(true);
        }
        else if (Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) * 2)
        {
            _panX += e.Delta.X * 60; // a sideways scroll on a touchpad moves the board
            ApplyView(true);
        }
        else ZoomAt(at, Math.Pow(1.12, Math.Clamp(e.Delta.Y, -3, 3)));
    }

    // ── dragging a card ─────────────────────────────────────────────────────────

    private List<PlanNode> CarriedWith(PlanNode node)
    {
        var moving = new List<PlanNode> { node };
        if (_selected.Contains(node.Id)) moving.AddRange(SelectedNodes().Where(n => n.Id != node.Id));
        var seen = moving.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var section in moving.Where(n => n.Kind == PlanNodeKind.Section).ToList())
            foreach (var card in ContainedNodes(section))
                if (seen.Add(card.Id)) moving.Add(card);
        moving.RemoveAt(0);
        return moving;
    }

    private void DragTo(Point p)
    {
        if (_drag is not { } d) return;
        double dx = p.X - d.Start.X, dy = p.Y - d.Start.Y;
        if (!_dragMoved && Math.Abs(dx) + Math.Abs(dy) < 4) return;
        _dragMoved = true;

        // One snap and nothing else; carried cards move by the dragged card's applied step, so a section
        // and its cards never round to the grid separately and drift apart.
        var (nx, ny) = SnapFor(d.Node, d.OrigX + dx, d.OrigY + dy);
        MoveNode(d.Node, nx, ny);
        double adx = nx - d.OrigX, ady = ny - d.OrigY;
        foreach (var (n, ox, oy) in d.Carried) MoveNode(n, ox + adx, oy + ady);
        RedrawEdges();
    }

    private void MoveNode(PlanNode node, double x, double y)
    {
        node.X = x;
        node.Y = y;
        if (_nodeEls.TryGetValue(node.Id, out var el))
        {
            Canvas.SetLeft(el, x);
            Canvas.SetTop(el, y);
        }
        if (_rect.TryGetValue(node.Id, out var r)) _rect[node.Id] = new Rect(x, y, r.Width, r.Height);
    }

    private void FinishDrag()
    {
        var d = _drag!;
        _drag = null;
        if (!_dragMoved)
        {
            // Plain click on an already-picked card: it only meant "pick this one".
            if (d.CollapseOnUp) { SelectOnly(d.Node.Id); ReportSelection(); }
            return;
        }
        // Section membership from where things landed: a card that rode along with its own section keeps
        // it; every other card that moved is re-homed into the section it was dropped on, or none.
        var carried = d.Carried.Select(c => c.Node).Append(d.Node).ToList();
        var movedSections = carried.Where(n => n.Kind == PlanNodeKind.Section).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var n in carried)
            if (n.SectionId is null || !movedSections.Contains(n.SectionId)) AssignSectionFromPosition(n);
        Commit();
        Rebuild();
    }

    // ── resizing ────────────────────────────────────────────────────────────────

    private void ResizeTo(Point p)
    {
        if (_resize is not { } r || !_rect.TryGetValue(r.Node.Id, out var cur)) return;
        double dx = p.X - r.Start.X, dy = p.Y - r.Start.Y;
        var n = r.Node;
        double w, h;
        if (n.Kind == PlanNodeKind.Section)
        {
            w = Math.Max(MinSectionW, GridOn ? SnapToColumns(r.OrigW + dx) : Math.Round(r.OrigW + dx));
            h = Math.Max(MinSectionH, GridOn ? SnapToGrid(r.OrigH + dy) : Math.Round(r.OrigH + dy));
            n.W = w;
            n.H = h;
        }
        else
        {
            w = Math.Max(MinCardW, GridOn ? SnapToGrid(r.OrigW + dx) : Math.Round(r.OrigW + dx));
            var extra = NoteExtraH(n);
            var text = Math.Max(24, GridOn ? SnapToGrid(r.OrigText + extra + dy) - extra : Math.Round(r.OrigText + dy));
            n.W = w;
            n.H = text;
            h = NoteCardH(n, w, GridOn);
        }
        _rect[n.Id] = new Rect(cur.X, cur.Y, w, h);
        if (_nodeEls.TryGetValue(n.Id, out var el)) { el.Width = w; el.Height = h; }
        RedrawEdges();
    }

    // ── marquee ─────────────────────────────────────────────────────────────────

    private void UpdateMarquee(Point p)
    {
        if (_marquee is not { } m || _board is null) return;
        var box = new Rect(new Point(Math.Min(m.Start.X, p.X), Math.Min(m.Start.Y, p.Y)), new Point(Math.Max(m.Start.X, p.X), Math.Max(m.Start.Y, p.Y)));
        _overlay.Set(box, null);
        _selected.Clear();
        foreach (var id in m.Base) _selected.Add(id);
        foreach (var n in _board.Nodes)
            if (_rect.TryGetValue(n.Id, out var r) && r.Intersects(box)) _selected.Add(n.Id);
        ApplySelectionVisual();
    }

    private void ReportSelection()
    {
        var picked = SelectedNodes();
        if (picked.Count <= 1) { _status.Text = ""; return; }
        var sections = picked.Count(n => n.Kind == PlanNodeKind.Section);
        var cards = picked.Count - sections;
        static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
        _status.Text = sections == 0 ? $"{Count(cards, "card")} selected"
            : cards == 0 ? $"{Count(sections, "section")} selected"
            : $"{Count(cards, "card")} and {Count(sections, "section")} selected";
    }

    // ── keyboard ────────────────────────────────────────────────────────────────

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox) return;
        var ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (HandleInkSelectionKey(e)) { e.Handled = true; return; }
        if (HandleInkKey(e)) { e.Handled = true; return; }
        if (ctrl && e.Key == Key.Z && !shift) { Undo(); e.Handled = true; }
        else if (ctrl && (e.Key == Key.Y || (shift && e.Key == Key.Z))) { Redo(); e.Handled = true; }
        else if (e.Key is Key.Delete or Key.Back && _selected.Count > 0) { _ = DeleteSelectedAsync(); e.Handled = true; }
        else if (e.Key == Key.Escape && _arrowTool) { BackOutOfArrowMode(); e.Handled = true; }
        else if (e.Key == Key.Escape && _selected.Count > 0) { ClearSelection(); _status.Text = ""; e.Handled = true; }
        else if (ctrl && e.Key == Key.C && _selected.Count > 0) { CopySelection(); e.Handled = true; }
        else if (ctrl && e.Key == Key.V && _clipboard is not null) { PasteClipboard(); e.Handled = true; }
        else if (ctrl && e.Key == Key.A && _board is not null)
        {
            _selected.Clear();
            foreach (var n in _board.Nodes) _selected.Add(n.Id);
            ApplySelectionVisual();
            ReportSelection();
            e.Handled = true;
        }
    }

    // ── arrows ──────────────────────────────────────────────────────────────────

    private void SetArrowTool(bool on)
    {
        if (on && _drawMode) SetDrawMode(false);
        _arrowTool = on;
        _arrowFrom = null;
        _overlay.Set(null, null);
        _arrowButton.Classes.Set("primary", on);
        _arrowButton.Classes.Set("ghost", !on);
        _viewport.Cursor = on ? new Cursor(StandardCursorType.Cross) : null;
        _status.Text = on ? ArrowPrompt : "";
        if (!on) Rebuild();
    }

    private void BackOutOfArrowMode()
    {
        if (_arrowFrom is not null) CancelPendingArrow();
        else SetArrowTool(false);
    }

    private void BeginPendingArrow(PlanNode node)
    {
        if (!_arrowTool) SetArrowTool(true);
        _arrowFrom = node;
        _status.Text = ArrowPrompt;
    }

    private void CancelPendingArrow()
    {
        _arrowFrom = null;
        _overlay.Set(null, null);
        _status.Text = _arrowTool ? ArrowPrompt : "";
    }

    private void OnArrowCardClick(PlanNode node)
    {
        if (_arrowFrom is null) { _arrowFrom = node; _status.Text = ArrowPrompt; return; }
        var from = _arrowFrom;
        CancelPendingArrow();
        if (from.Id == node.Id) return;
        TryAddLink(from, node);
    }

    // ── double click ────────────────────────────────────────────────────────────

    private void OnCardDoubleClick(PlanNode node)
    {
        _drag = null;
        switch (node.Kind)
        {
            case PlanNodeKind.Note: BeginEditNote(node); break;
            case PlanNodeKind.Mod when Plans.ResolveMod(_packId, node, _mods) is { } noted && _nodeEls.GetValueOrDefault(node.Id) is { } el:
                ModPlanNotePopup.Show(el, noted, _packId, App.State.ModInventory, () => { Rebuild(); _onModsChanged?.Invoke(); });
                break;
            case PlanNodeKind.Placeholder: _ = EditPlaceholderAsync(node); break;
            case PlanNodeKind.Section: _ = RenameNodeAsync(node, "Section title"); break;
            case PlanNodeKind.Group:
                node.Collapsed = !node.Collapsed;
                Commit();
                Rebuild();
                break;
        }
    }

    private async Task EditNoteAsync(PlanNode node)
    {
        var result = await ModPlanCards.EditNoteAsync(node.Title, node.Body);
        if (result is not { } r) return;
        node.Title = r.Title.Trim();
        node.Body = r.Body.TrimEnd();
        Commit();
        Rebuild();
    }

    private async Task RenameNodeAsync(PlanNode node, string what)
    {
        var text = await InstanceTabsUi.PromptAsync(what, "Name", node.Title);
        if (text is null) return;
        node.Title = text.Trim();
        Commit();
        Rebuild();
    }

    // ── adding cards ────────────────────────────────────────────────────────────

    private async Task AddModCardAsync(Point at)
    {
        if (_board is null) return;
        var onBoard = _board.Nodes.Where(n => n.Kind == PlanNodeKind.Mod && n.ModKey is not null)
            .Select(n => n.ModKey!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = _mods.Where(m => !m.CandidateKeys.Any(onBoard.Contains)).ToList();
        if (candidates.Count == 0) { _status.Text = "Every installed mod is already on this board."; return; }
        var pick = await ModPlanCards.PickModAsync(candidates);
        if (pick is not null) AddModNode(pick, at);
    }

    private void AddSectionAtCenter() => AddSectionAt(FreeSpot(ViewCenter(), SectionW, SectionH), rename: true);

    private void AddSectionAt(Point p, bool rename)
    {
        if (_board is null) return;
        var node = new PlanNode { Kind = PlanNodeKind.Section, Title = "Section", X = Place(p.X), Y = Place(p.Y) };
        _board.Nodes.Add(node);
        Commit();
        Rebuild();
        if (rename) _ = RenameNodeAsync(node, "Section title");
    }

    private PlanNode? AddModNode(PackMod mod, Point at)
    {
        if (_board is null) return null;
        var (x, y) = ResolveNewCardPosition(at, ModW, ModH, out var sectionId);
        var node = new PlanNode { Kind = PlanNodeKind.Mod, ModKey = mod.Key, X = x, Y = y, SectionId = sectionId };
        _board.Nodes.Add(node);
        Commit();
        Rebuild();
        SelectOnly(node.Id);
        return node;
    }

    private void AddGroupNode(PlanGroupQuery query, Point at)
    {
        if (_board is null) return;
        var (x, y) = ResolveNewCardPosition(at, GroupW, GroupHeaderH + 4 * GroupRowH, out var sectionId);
        var node = new PlanNode { Kind = PlanNodeKind.Group, Query = query.Clone(), X = x, Y = y, SectionId = sectionId };
        _board.Nodes.Add(node);
        Commit();
        Rebuild();
        SelectOnly(node.Id);
    }

    private void AddNoteNode(Point at, bool edit)
    {
        if (_board is null) return;
        var (x, y) = ResolveNewCardPosition(at, NoteW, NoteH, out var sectionId);
        var node = new PlanNode { Kind = PlanNodeKind.Note, X = x, Y = y, SectionId = sectionId };
        _board.Nodes.Add(node);
        Commit();
        Rebuild();
        SelectOnly(node.Id);
        if (edit) _ = EditNoteAsync(node);
    }

    /// <summary>Where a new card lands for a requested point: inside a section, into its shortest column
    /// below the cards already there; otherwise nudged clear of any overlap near the point.</summary>
    private (double x, double y) ResolveNewCardPosition(Point at, double w, double h, out string? sectionId)
    {
        sectionId = null;
        var section = SectionAt(at);
        if (section is not null && _rect.TryGetValue(section.Id, out var sr))
        {
            var cols = ColumnCount(sr);
            var y0 = ContentTop(sr);
            var bottoms = Enumerable.Repeat(y0, cols).ToArray();
            foreach (var r in ContainedNodes(section).Select(n => _rect[n.Id]))
            {
                var span = SpanOf(r.Width, cols);
                var first = ColumnAt(sr, r.X, span);
                for (var col = first; col < first + span; col++)
                    bottoms[col] = Math.Max(bottoms[col], r.Bottom + SlotGap);
            }
            var targetCol = Array.IndexOf(bottoms, bottoms.Min());
            var x = ContentLeft(sr) + targetCol * SlotPitch;
            var y = GridOn ? y0 + CeilToGrid(bottoms[targetCol] - y0) : Math.Round(bottoms[targetCol]);
            var needed = y + h + SectionPad - section.Y;
            if (needed > section.H) section.H = needed;
            sectionId = section.Id;
            return (x, y);
        }
        var p = FreeSpot(at, w, h);
        return SnapAt(w, h, p.X, p.Y);
    }

    private Point FreeSpot(Point start, double w, double h)
    {
        var p = new Point(Place(start.X - w / 2), Place(start.Y - h / 2));
        var bottomRight = ToBoard(new Point(_viewport.Bounds.Width, _viewport.Bounds.Height));
        for (var i = 0; i < 60; i++)
        {
            var candidate = new Rect(p.X, p.Y, w, h);
            if (!_rect.Values.Any(r => r.Intersects(candidate))) break;
            // Stop nudging once the card would spill past the visible edge.
            if (p.X + w > bottomRight.X || p.Y + h > bottomRight.Y) break;
            p = new Point(p.X + GridCell, p.Y + GridCell);
        }
        return p;
    }

    private Point SectionAnchor(PlanNode section) =>
        _rect.TryGetValue(section.Id, out var r)
            ? new Point(r.X + r.Width / 2, r.Y + SectionHeaderH + 4)
            : new Point(section.X + 20, section.Y + SectionHeaderH + 4);

    // ── removing ────────────────────────────────────────────────────────────────

    private void RemoveNode(PlanNode node)
    {
        if (_board is null) return;
        _board.Nodes.Remove(node);
        _board.Edges.RemoveAll(e => e.FromId == node.Id || e.ToId == node.Id);
        // Deleting a section leaves its cards behind as loose ones.
        if (node.Kind == PlanNodeKind.Section)
            foreach (var card in _board.Nodes)
                if (string.Equals(card.SectionId, node.Id, StringComparison.Ordinal)) card.SectionId = null;
        _selected.Remove(node.Id);
        Commit();
        Rebuild();
    }

    private async Task DeleteSelectedAsync()
    {
        if (_board is null) return;
        var nodes = SelectedNodes();
        if (nodes.Count == 0) return;
        if (nodes.Count > 5 && !await MainWindow.Current.ConfirmAsync("Delete cards", $"Delete {nodes.Count} selected cards?", "Delete", "Cancel", danger: true))
            return;
        foreach (var n in nodes)
        {
            _board.Nodes.Remove(n);
            _board.Edges.RemoveAll(x => x.FromId == n.Id || x.ToId == n.Id);
        }
        var goneSections = nodes.Where(n => n.Kind == PlanNodeKind.Section).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var card in _board.Nodes)
            if (card.SectionId is not null && goneSections.Contains(card.SectionId)) card.SectionId = null;
        _selected.Clear();
        Commit();
        Rebuild();
        if (nodes.Count > 1) _status.Text = $"Deleted {nodes.Count} cards.";
    }

    private async Task RemoveSectionWithCardsAsync(PlanNode section)
    {
        if (_board is null) return;
        var cards = ContainedNodes(section);
        var title = section.Title.Length > 0 ? section.Title : "this section";
        if (cards.Count > 0 && !await MainWindow.Current.ConfirmAsync("Delete section",
                $"Delete {title} and its {cards.Count} card{(cards.Count == 1 ? "" : "s")}?", "Delete", "Cancel", danger: true))
            return;
        var gone = cards.Append(section).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        _board.Nodes.RemoveAll(n => gone.Contains(n.Id));
        _board.Edges.RemoveAll(e => gone.Contains(e.FromId) || gone.Contains(e.ToId));
        _selected.ExceptWith(gone);
        Commit();
        Rebuild();
    }

    private async Task ClearBoardAsync()
    {
        if (_board is null || _board.IsEmpty) return;
        var what = _board.Nodes.Count > 0 || !_board.HasDrawing
            ? $"all {_board.Nodes.Count} card(s){(_board.HasDrawing ? " and the drawing" : "")}"
            : "the drawing";
        if (!await MainWindow.Current.ConfirmAsync("Clear board", $"Remove {what} from '{_board.Name}'?", "Clear", "Cancel", danger: true)) return;
        EndInkGesture(cancel: true);
        _board.Nodes.Clear();
        _board.Edges.Clear();
        _board.Strokes = null;
        _selected.Clear();
        Commit();
        Rebuild();
    }

    // ── menus ───────────────────────────────────────────────────────────────────

    private static MenuItem Item(string header, Action onClick, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        mi.Click += (_, _) => onClick();
        return mi;
    }

    private static MenuItem Radio(string header, bool active, Action onClick)
    {
        var mi = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, IsChecked = active };
        mi.Click += (_, _) => onClick();
        return mi;
    }

    private MenuItem ColorMenu(string? current, Action<string?> apply)
    {
        var parent = new MenuItem { Header = "Colour" };
        parent.Items.Add(Radio("Default", current is null, () => apply(null)));
        parent.Items.Add(new Separator());
        foreach (var (name, hex) in AccentPalette.Colors)
        {
            var captured = hex;
            var item = new MenuItem
            {
                Header = name, ToggleType = MenuItemToggleType.Radio,
                IsChecked = string.Equals(current, hex, StringComparison.OrdinalIgnoreCase),
                Icon = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = ColorOf(hex, Brushes.Gray) }
            };
            item.Click += (_, _) => apply(captured);
            parent.Items.Add(item);
        }
        return parent;
    }

    private static void Open(ContextMenu menu, Control anchor) => menu.Open(anchor);

    private void ShowBoardMenuAt(Point at)
    {
        if (_board is null) return;
        var node = HitNode(at);
        if (node is not null)
        {
            if (!_selected.Contains(node.Id)) SelectOnly(node.Id);
            ShowCardMenu(node);
            return;
        }
        if (EdgeAt(at) is { } edge) { ShowEdgeMenu(edge); return; }

        var menu = new ContextMenu();
        var section = SectionAt(at);
        if (section is not null)
        {
            var title = section.Title.Length > 0 ? section.Title : "section";
            menu.Items.Add(Item($"Delete {title}", () => RemoveNode(section)));
            menu.Items.Add(Item($"Delete {title} and its cards", () => _ = RemoveSectionWithCardsAsync(section)));
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Item("Add mod card...", () => _ = AddModCardAsync(at)));
        menu.Items.Add(Item("Add placeholder here...", () => _ = AddPlaceholderAsync(at)));
        var groupParent = new MenuItem { Header = "Add group card" };
        AddGroupOptionsTo(groupParent.Items, at);
        menu.Items.Add(groupParent);
        menu.Items.Add(Item("Add note here", () => AddNoteNode(at, edit: true)));
        menu.Items.Add(Item("Add section here", () => AddSectionAt(at, rename: false)));
        var selection = SelectedNodes().Where(n => n.Id != section?.Id).ToList();
        if (selection.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(selection.Count == 1 ? "Delete selected card" : $"Delete {selection.Count} selected cards", () => _ = DeleteSelectedAsync()));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Fit to view", FitToView));
        Open(menu, _viewport);
    }

    private void ShowGroupMenu(Control anchor, Point at)
    {
        var menu = new ContextMenu();
        AddGroupOptionsTo(menu.Items, at);
        Open(menu, anchor);
    }

    /// <summary>One submenu per mod property, each listing the values present in this pack.</summary>
    private void AddGroupOptionsTo(ItemCollection items, Point at)
    {
        foreach (var group in Plans.GroupOptions(_packId, _mods, App.State.ModMetadata))
        {
            if (group.Options.Count == 1 && group.Header == "Everything")
            {
                items.Add(new Separator());
                items.Add(Item("All mods", () => AddGroupNode(group.Options[0], at)));
                continue;
            }
            var parent = new MenuItem { Header = group.Header };
            foreach (var q in group.Options)
            {
                var count = ModPlanService.Resolve(q, _mods).Count;
                var captured = q;
                parent.Items.Add(Item($"{q.Title}  ({count})", () => AddGroupNode(captured, at)));
            }
            items.Add(parent);
        }
    }

    private void ShowToolsMenu(Control anchor)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Show in Discord...", () => _ = ShowInDiscordAsync()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Lay out a card per category", () => AutoFill(PlanGroupProperty.Category)));
        menu.Items.Add(Item("Lay out a card per priority", () => AutoFill(PlanGroupProperty.Priority)));
        menu.Items.Add(Item("Lay out a card per flag", () => AutoFill(PlanGroupProperty.Flag)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Add cards for mods with a note", () => AddModCardsFor(_mods.Where(m => m.HasNote).ToList(), "with a note")));
        menu.Items.Add(Item("Add cards for mods with updates", () => AddModCardsFor(_mods.Where(m => m.HasUpdate).ToList(), "with updates")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Tidy up (grid the loose cards)", TidyLooseCards));
        menu.Items.Add(Item("Snap everything to the grid", SnapEverythingToGrid));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(_drawMode ? "Stop drawing" : "Draw on the board", () => SetDrawMode(!_drawMode)));
        menu.Items.Add(Radio("Show drawings", !App.State.Settings.PlanInkHidden, ToggleInkHidden));
        menu.Items.Add(Item("Clear the drawing...", () => _ = ClearDrawingAsync(), _board?.HasDrawing == true));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Clear this board", () => _ = ClearBoardAsync()));
        Open(menu, anchor);
    }

    private void ShowCardMenu(PlanNode node)
    {
        var menu = new ContextMenu();
        switch (node.Kind)
        {
            case PlanNodeKind.Mod when Plans.ResolveMod(_packId, node, _mods) is { } mod:
                menu.Items.Add(Item("Draw arrow from here", () => BeginPendingArrow(node)));
                if (_modContext is not null) menu.Items.Add(Item("Mod options...", () => ShowModOptions(mod, _nodeEls.GetValueOrDefault(node.Id) ?? _viewport)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Remove card", () => RemoveNode(node)));
                break;
            case PlanNodeKind.Group:
            {
                var members = ModPlanService.Resolve(node.Query, _mods);
                menu.Items.Add(Item(node.Collapsed ? "Show members" : "Hide members", () => { node.Collapsed = !node.Collapsed; Commit(); Rebuild(); }));
                if (!node.Collapsed && members.Count > GroupMaxRows)
                    menu.Items.Add(Item(node.Expanded ? "Show only the first few" : $"Show all {members.Count}", () => { node.Expanded = !node.Expanded; Commit(); Rebuild(); }));
                menu.Items.Add(Item("Rename heading...", () => _ = RenameNodeAsync(node, "Card heading")));
                menu.Items.Add(ColorMenu(node.Color, hex => { node.Color = hex; Commit(); Rebuild(); }));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Draw arrow from here", () => BeginPendingArrow(node)));
                menu.Items.Add(Item($"Add a card for each of these {members.Count} mods", () => ExplodeGroup(node, members), members.Count is > 0 and <= 40));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Remove card from board", () => RemoveNode(node)));
                break;
            }
            case PlanNodeKind.Note:
                menu.Items.Add(Item("Edit...", () => BeginEditNote(node)));
                menu.Items.Add(Item("Draw arrow from here", () => BeginPendingArrow(node)));
                AddNoteTrackingItems(menu.Items, node);
                menu.Items.Add(ColorMenu(node.Color, hex => { node.Color = hex; Commit(); Rebuild(); }));
                menu.Items.Add(Item("Duplicate", () => Duplicate(node)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Delete note", () => RemoveNode(node)));
                break;
            case PlanNodeKind.Placeholder:
                ShowPlaceholderMenu(node);
                return;
            case PlanNodeKind.Section:
                menu.Items.Add(Item("Rename...", () => _ = RenameNodeAsync(node, "Section title")));
                menu.Items.Add(Item("Draw arrow from here", () => BeginPendingArrow(node)));
                menu.Items.Add(Item("Add note to section", () => AddNoteNode(SectionAnchor(node), edit: true)));
                menu.Items.Add(Item("Add mod card to section...", () => _ = AddModCardAsync(SectionAnchor(node))));
                menu.Items.Add(Item("Add placeholder to section...", () => _ = AddPlaceholderAsync(SectionAnchor(node))));
                menu.Items.Add(ColorMenu(node.Color, hex => { node.Color = hex; Commit(); Rebuild(); }));
                menu.Items.Add(Item("Duplicate", () => Duplicate(node)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Delete section", () => RemoveNode(node)));
                menu.Items.Add(Item("Delete section and its cards", () => _ = RemoveSectionWithCardsAsync(node)));
                break;
            default:
                menu.Items.Add(Item("Draw arrow from here", () => BeginPendingArrow(node)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Remove card", () => RemoveNode(node)));
                break;
        }
        if (_selected.Count > 1 && _selected.Contains(node.Id))
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item($"Delete all {_selected.Count} selected", () => _ = DeleteSelectedAsync()));
        }
        Open(menu, _nodeEls.GetValueOrDefault(node.Id) ?? _viewport);
    }

    private void AddNoteTrackingItems(ItemCollection items, PlanNode node)
    {
        void Apply(Action change) { change(); Commit(); Rebuild(); }
        items.Add(new Separator());
        if (node.Tracker == PlanNoteTracker.Checkbox)
        {
            items.Add(Item(node.Done ? "Untick" : "Tick off", () => Apply(() => node.Done = !node.Done)));
            items.Add(Item("Remove checkbox", () => Apply(() => node.Tracker = PlanNoteTracker.None)));
        }
        else items.Add(Item("Add checkbox", () => Apply(() => node.Tracker = PlanNoteTracker.Checkbox)));

        if (node.Tracker == PlanNoteTracker.Progress)
        {
            var presets = new MenuItem { Header = "Set progress" };
            foreach (var pct in new[] { 0, 25, 50, 75, 100 })
                presets.Items.Add(Radio($"{pct}%", node.Progress == pct, () => Apply(() => node.Progress = pct)));
            items.Add(presets);
            items.Add(Item("Remove progress bar", () => Apply(() => node.Tracker = PlanNoteTracker.None)));
        }
        else items.Add(Item("Add progress bar", () => Apply(() => node.Tracker = PlanNoteTracker.Progress)));

        items.Add(Item("Add task...", () => _ = AddTaskAsync(node)));
        if (node.Tasks is { Count: > 0 })
            items.Add(Item(node.TasksCollapsed ? "Show tasks" : "Hide tasks", () => Apply(() => node.TasksCollapsed = !node.TasksCollapsed)));
        items.Add(new Separator());
    }

    private async Task AddTaskAsync(PlanNode node, PlanTask? after = null)
    {
        var text = await InstanceTabsUi.PromptAsync("Add task", "Task", "", "Add");
        if (string.IsNullOrWhiteSpace(text)) return;
        var tasks = node.Tasks ??= new();
        var task = new PlanTask { Text = text.Trim() };
        var at = after is null ? -1 : tasks.IndexOf(after);
        if (at < 0) tasks.Add(task);
        else tasks.Insert(at + 1, task);
        node.TasksCollapsed = false;
        Commit();
        Rebuild();
    }

    private async Task RenameTaskAsync(PlanTask task)
    {
        var text = await InstanceTabsUi.PromptAsync("Rename task", "Task", task.Text, "Rename");
        if (string.IsNullOrWhiteSpace(text)) return;
        task.Text = text.Trim();
        Commit();
        Rebuild();
    }

    private void MoveTask(PlanNode node, PlanTask task, int by)
    {
        if (node.Tasks is not { } tasks) return;
        int i = tasks.IndexOf(task), j = i + by;
        if (i < 0 || j < 0 || j >= tasks.Count) return;
        (tasks[i], tasks[j]) = (tasks[j], tasks[i]);
        Commit();
        Rebuild();
    }

    private void ShowTaskMenu(PlanNode node, PlanTask task, Control anchor)
    {
        if (node.Tasks is not { } tasks) return;
        var i = tasks.IndexOf(task);
        var menu = new ContextMenu();
        menu.Items.Add(Item(task.Done ? "Untick" : "Tick off", () => { task.Done = !task.Done; Commit(); Rebuild(); }));
        menu.Items.Add(Item("Rename...", () => _ = RenameTaskAsync(task)));
        menu.Items.Add(Item("Add task below...", () => _ = AddTaskAsync(node, task)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Move up", () => MoveTask(node, task, -1), i > 0));
        menu.Items.Add(Item("Move down", () => MoveTask(node, task, 1), i < tasks.Count - 1));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Delete task", () =>
        {
            tasks.Remove(task);
            if (tasks.Count == 0) node.Tasks = null; // the heading goes with the last task
            Commit();
            Rebuild();
        }));
        Open(menu, anchor);
    }

    private void Duplicate(PlanNode node)
    {
        if (_board is null) return;
        var copy = node.Clone();
        var shown = _rect.TryGetValue(node.Id, out var r) ? r : new Rect(node.X, node.Y, 0, 0);
        copy.X = Place(shown.X + GridCell);
        copy.Y = Place(shown.Y + GridCell);
        _board.Nodes.Add(copy);
        Commit();
        Rebuild();
    }

    /// <summary>Turns a group card into one card per member, each linked back to the group.</summary>
    private void ExplodeGroup(PlanNode group, IReadOnlyList<PackMod> members)
    {
        if (_board is null || !_rect.TryGetValue(group.Id, out var gr)) return;
        var onBoard = _board.Nodes.Where(n => n.Kind == PlanNodeKind.Mod && n.ModKey is not null)
            .ToDictionary(n => n.ModKey!, n => n, StringComparer.OrdinalIgnoreCase);
        var x = gr.Right + GridCell * 2;
        var y = gr.Y;
        var added = 0;
        foreach (var mod in members)
        {
            if (onBoard.Keys.Any(k => mod.CandidateKeys.Contains(k, StringComparer.OrdinalIgnoreCase))) continue;
            var node = new PlanNode { Kind = PlanNodeKind.Mod, ModKey = mod.Key, X = Place(x), Y = Place(y) };
            _board.Nodes.Add(node);
            _board.Edges.Add(new PlanEdge { FromId = group.Id, ToId = node.Id });
            y += ModH + GridCell;
            added++;
        }
        if (added == 0) { _status.Text = "Every one of those mods already has a card."; return; }
        Commit();
        Rebuild();
        _status.Text = $"Added {added} mod card{(added == 1 ? "" : "s")}.";
    }

    private void ShowModOptions(PackMod mod, Control anchor)
    {
        if (_modContext is null) return;
        var ctx = _modContext(() => { Rebuild(); _onModsChanged?.Invoke(); });
        ModOptionsMenu.Build(mod, ctx).ShowAt(anchor, showAtPointer: true);
    }

    private void ShowEdgeMenu(PlanEdge edge)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item(string.IsNullOrWhiteSpace(edge.Label) ? "Add label..." : "Edit label...", () => _ = EditEdgeLabelAsync(edge)));
        var style = new MenuItem { Header = "Style" };
        foreach (var (s, name) in new[] { (PlanEdgeStyle.Arrow, "Arrow"), (PlanEdgeStyle.Line, "Line"), (PlanEdgeStyle.Dashed, "Dashed") })
        {
            var captured = s;
            style.Items.Add(Radio(name, edge.Style == s, () => { edge.Style = captured; Commit(); Rebuild(); }));
        }
        menu.Items.Add(style);
        menu.Items.Add(ColorMenu(edge.Color, hex => { edge.Color = hex; Commit(); Rebuild(); }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Remove link", () => { _board?.Edges.Remove(edge); Commit(); Rebuild(); }));
        Open(menu, _viewport);
    }

    private async Task EditEdgeLabelAsync(PlanEdge edge)
    {
        var text = await InstanceTabsUi.PromptAsync("Link label", "Label", edge.Label ?? "");
        if (text is null) return;
        edge.Label = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        Commit();
        Rebuild();
    }
}
