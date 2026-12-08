using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

// Drawing on the board: the pen (with its pressure), the mouse, a finger, the eraser, and the palette.
// The back of the pen erases at any time, drawing or not. What is drawn is stored on the board
// (PlanBoard.Strokes) in board units, so it pans, zooms, syncs and undoes with the cards. Widths are
// picked on screen: a line drawn zoomed out is as thick on screen as one drawn at 100%.
public sealed partial class ModPlanBoard
{
    private enum InkTool { Pen, Highlighter, Eraser, Select }

    private enum InkGestureKind { Draw, Erase, Lasso, Move }

    private sealed class InkGesture
    {
        public InkGestureKind Kind;
        public int PointerId;
        public bool Highlighter;
        public string? Color;
        public double WidthPx;
        public List<InkPoint> Points = new();
        public Point LastBoard;
        public bool Changed;
        public List<Point>? Lasso;
        public Point StartBoard;
    }

    /// <summary>Line widths on screen for fine / medium / bold.</summary>
    private static readonly double[] PenWidths = [2, 4, 8];
    private static readonly double[] HighlighterWidths = [12, 20, 32];
    private static readonly double[] EraserWidths = [12, 24, 48];

    /// <summary>The ink colours: the look's text colour first (null), then the card palette.</summary>
    private static readonly (string Name, string? Hex)[] InkColors =
    [
        ("Ink", null), ("Red", "#D36A6A"), ("Orange", "#E87D3E"), ("Amber", "#E3B341"),
        ("Green", "#3FB950"), ("Teal", "#3EC8C1"), ("Blue", "#5B9DF9"), ("Purple", "#CFAEFF")
    ];

    private const int PalmGraceMs = 600;

    private bool _drawMode;
    private InkTool _inkTool = InkTool.Pen;
    private InkGesture? _inkGesture;
    private long _penSeenAt = long.MinValue / 2;

    private Border _palette = null!;
    private readonly Dictionary<InkTool, Button> _toolButtons = new();
    private readonly List<(Button Button, string? Hex)> _swatches = new();
    private readonly List<Button> _sizeButtons = new();
    private Button _undoButton = null!, _redoButton = null!;

    private static AppSettings InkSettings => App.State.Settings;

    private double PenWidthPx => PenWidths[Math.Clamp(InkSettings.PlanInkPenSize, 0, 2)];
    private double HighlighterWidthPx => HighlighterWidths[Math.Clamp(InkSettings.PlanInkHighlighterSize, 0, 2)];
    private double EraserWidthPx => EraserWidths[Math.Clamp(InkSettings.PlanInkEraserSize, 0, 2)];

    private string DrawPrompt => _inkTool == InkTool.Eraser
        ? "Erasing  ·  Esc to stop"
        : _inkSelected.Count > 0
        ? $"{_inkSelected.Count} line{(_inkSelected.Count == 1 ? "" : "s")} selected  ·  drag to move  ·  Del removes"
        : _inkTool == InkTool.Select
        ? "Circle lines or tap one  ·  Esc to stop"
        : "Drawing  ·  the back of the pen erases  ·  Esc to stop";

    private bool PenNear => Environment.TickCount64 - _penSeenAt < PalmGraceMs;

    private void PenSeen() => _penSeenAt = Environment.TickCount64;

    private void InitInk()
    {
        _inkTool = InkSettings.PlanInkTool?.ToLowerInvariant() switch
        {
            "highlighter" => InkTool.Highlighter,
            "eraser" => InkTool.Eraser,
            "select" => InkTool.Select,
            _ => InkTool.Pen
        };
        _ink.Hidden = InkSettings.PlanInkHidden;
        UpdateInkPalette();
    }

    // ── draw mode ───────────────────────────────────────────────────────────────

    private void SetDrawMode(bool on)
    {
        if (on == _drawMode) return;
        if (on && _arrowTool) SetArrowTool(false);
        if (!on && _inkGesture is not null) EndInkGesture(cancel: true);
        if (!on) ClearInkSelection();
        _drawMode = on;
        _drawButton.Classes.Set("primary", on);
        _drawButton.Classes.Set("ghost", !on);
        _cardTools.IsVisible = !on; // the card tools are put away while drawing: the palette has the tools then
        _viewport.Cursor = on ? new Cursor(StandardCursorType.Cross) : null;
        _ink.ShowDot(null, 0, null, false);
        _ink.ShowRing(null, 0);
        _emptyHint.IsVisible = !on && _board?.IsEmpty == true;
        _status.Text = on ? DrawPrompt : "";
        if (on && App.State.Settings.PlanInkHidden) ToggleInkHidden(); // drawing shows the drawing
        UpdateInkPalette();
        if (!on && _board is not null) Rebuild();
    }

    private void ToggleInkHidden()
    {
        InkSettings.PlanInkHidden = !InkSettings.PlanInkHidden;
        SaveInkSettings();
        _ink.Hidden = InkSettings.PlanInkHidden;
        _ink.InvalidateVisual();
    }

    private static void SaveInkSettings()
    {
        try { InkSettings.Save(); } catch { /* a preference; the next save carries it */ }
    }

    private async Task ClearDrawingAsync()
    {
        if (_board?.HasDrawing != true) return;
        if (!await MainWindow.Current.ConfirmAsync("Clear drawing", $"Remove everything drawn on '{_board.Name}'?", "Clear", "Cancel", danger: true)) return;
        _board.Strokes = null;
        Commit();
        Rebuild();
    }

    private bool HandleInkKey(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return false;
        if (e.Key == Key.D) { SetDrawMode(!_drawMode); return true; }
        if (!_drawMode) return false;
        switch (e.Key)
        {
            case Key.Escape: SetDrawMode(false); return true;
            case Key.P: SetInkTool(InkTool.Pen); return true;
            case Key.H: SetInkTool(InkTool.Highlighter); return true;
            case Key.E: SetInkTool(InkTool.Eraser); return true;
            case Key.S: SetInkTool(InkTool.Select); return true;
        }
        return false;
    }

    private void SetInkTool(InkTool tool)
    {
        if (tool != InkTool.Select) ClearInkSelection();
        _inkTool = tool;
        InkSettings.PlanInkTool = tool switch { InkTool.Highlighter => "highlighter", InkTool.Eraser => "eraser", InkTool.Select => "select", _ => "pen" };
        SaveInkSettings();
        if (_drawMode) _status.Text = DrawPrompt;
        UpdateInkPalette();
    }

    private void PickInkColor(string? hex)
    {
        if (_inkSelected.Count > 0) RestyleSelectedStrokes(hex, true, null);
        else if (_inkTool is InkTool.Eraser or InkTool.Select) _inkTool = InkTool.Pen;
        if (_inkTool == InkTool.Highlighter) InkSettings.PlanInkHighlighterColor = hex;
        else InkSettings.PlanInkPenColor = hex;
        SaveInkSettings();
        UpdateInkPalette();
    }

    private void PickInkSize(int index)
    {
        if (_inkSelected.Count > 0)
        {
            var marker = SelectedStrokes().All(s => s.Highlighter);
            RestyleSelectedStrokes(null, false, (marker ? HighlighterWidths : PenWidths)[Math.Clamp(index, 0, 2)]);
        }
        switch (_inkTool)
        {
            case InkTool.Highlighter: InkSettings.PlanInkHighlighterSize = index; break;
            case InkTool.Eraser: InkSettings.PlanInkEraserSize = index; break;
            default: InkSettings.PlanInkPenSize = index; break;
        }
        SaveInkSettings();
        UpdateInkPalette();
    }

    // ── palette ─────────────────────────────────────────────────────────────────

    private Button PaletteButton(object content, string tip, Action click, double minWidth = 0)
    {
        var b = new Button { Content = content, Margin = new Thickness(1), Padding = new Thickness(8, 4), MinHeight = 28, MinWidth = minWidth, VerticalAlignment = VerticalAlignment.Center };
        b.Classes.Add("ghost");
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => { click(); _viewport.Focus(); };
        return b;
    }

    private Control PaletteSeparator()
    {
        var rule = new Border { Width = 1, Height = 20, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };
        rule.Bind(Border.BackgroundProperty, this.GetResourceObservable("BorderBrush"));
        return rule;
    }

    private Control BuildInkPalette()
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        Button Tool(InkTool tool, string text, string tip)
        {
            var b = PaletteButton(text, tip, () => SetInkTool(tool));
            _toolButtons[tool] = b;
            row.Children.Add(b);
            return b;
        }
        Tool(InkTool.Pen, "Pen", "Pen (P)\nPress harder for a thicker line.");
        Tool(InkTool.Highlighter, "Marker", "Highlighter (H)");
        Tool(InkTool.Eraser, "Eraser", "Eraser (E)\nThe back of the pen erases too, whatever the tool.");
        Tool(InkTool.Select, "Select", "Select (S)\nCircle lines or tap one, then drag it, recolour it or press Delete.");
        row.Children.Add(PaletteSeparator());

        foreach (var (name, hex) in InkColors)
        {
            var dot = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1) };
            dot.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderStrongBrush"));
            if (hex is null) dot.Bind(Border.BackgroundProperty, this.GetResourceObservable("TextPrimaryBrush"));
            else dot.Background = ColorOf(hex, Brushes.Gray);
            var captured = hex;
            var b = PaletteButton(dot, name, () => PickInkColor(captured), 26);
            b.Padding = new Thickness(5);
            _swatches.Add((b, hex));
            row.Children.Add(b);
        }
        row.Children.Add(PaletteSeparator());

        for (var i = 0; i < 3; i++)
        {
            var size = 4 + i * 4;
            var dot = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2.0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            dot.Bind(Border.BackgroundProperty, this.GetResourceObservable("TextPrimaryBrush"));
            var index = i;
            var b = PaletteButton(new Grid { Width = 16, Height = 16, Children = { dot } }, i switch { 0 => "Fine", 1 => "Medium", _ => "Bold" }, () => PickInkSize(index), 28);
            b.Padding = new Thickness(5);
            _sizeButtons.Add(b);
            row.Children.Add(b);
        }
        row.Children.Add(PaletteSeparator());

        _undoButton = PaletteButton("Undo", "Undo (Ctrl+Z)", Undo);
        _redoButton = PaletteButton("Redo", "Redo (Ctrl+Y)", Redo);
        row.Children.Add(_undoButton);
        row.Children.Add(_redoButton);
        var done = PaletteButton("Done", "Stop drawing (Esc)", () => SetDrawMode(false));
        done.Margin = new Thickness(6, 1, 1, 1);
        done.Classes.Set("ghost", false);
        done.Classes.Set("primary", true);
        row.Children.Add(done);

        _palette = new Border
        {
            Child = row, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12, 10, 12, 0), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(5, 3)
        };
        _palette.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface2Brush"));
        _palette.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderStrongBrush"));
        return _palette;
    }

    private static void Mark(Button b, bool on)
    {
        b.Classes.Set("primary", on);
        b.Classes.Set("ghost", !on);
    }

    private void UpdateInkPalette()
    {
        if (_palette is null) return;
        _palette.IsVisible = _drawMode;
        foreach (var (tool, b) in _toolButtons) Mark(b, tool == _inkTool);
        var color = _inkTool == InkTool.Highlighter ? InkSettings.PlanInkHighlighterColor : InkSettings.PlanInkPenColor;
        foreach (var (b, hex) in _swatches)
        {
            Mark(b, _inkTool != InkTool.Eraser && string.Equals(hex, color, StringComparison.OrdinalIgnoreCase));
            b.IsEnabled = _inkTool != InkTool.Eraser;
        }
        var size = _inkTool switch { InkTool.Highlighter => InkSettings.PlanInkHighlighterSize, InkTool.Eraser => InkSettings.PlanInkEraserSize, _ => InkSettings.PlanInkPenSize };
        for (var i = 0; i < _sizeButtons.Count; i++) Mark(_sizeButtons[i], i == Math.Clamp(size, 0, 2));
        _undoButton.IsEnabled = _histIndex > 0;
        _redoButton.IsEnabled = _histIndex < _history.Count - 1;
    }

    // ── gestures ────────────────────────────────────────────────────────────────

    private static float PressureOf(PointerPoint p, PointerType type) =>
        type == PointerType.Pen && p.Properties.Pressure > 0 ? Math.Clamp(p.Properties.Pressure, 0.02f, 1f) : 0.5f;

    private void BeginInkGesture(InkGestureKind kind, PointerEventArgs e, Point at)
    {
        if (_board is null) return;
        var board = ToBoard(at);
        var g = new InkGesture { Kind = kind, PointerId = e.Pointer.Id, LastBoard = board };
        _inkGesture = g;
        g.StartBoard = board;
        if (kind == InkGestureKind.Lasso) { g.Lasso = [board]; _ink.ShowLasso(g.Lasso); return; }
        if (kind == InkGestureKind.Move) return;
        if (kind == InkGestureKind.Draw)
        {
            g.Highlighter = _inkTool == InkTool.Highlighter;
            g.Color = g.Highlighter ? InkSettings.PlanInkHighlighterColor : InkSettings.PlanInkPenColor;
            g.WidthPx = g.Highlighter ? HighlighterWidthPx : PenWidthPx;
            g.Points.Add(new InkPoint(board.X, board.Y, g.Highlighter ? 0.5f : PressureOf(e.GetCurrentPoint(_viewport), e.Pointer.Type)));
            _ink.ShowDot(null, 0, null, false);
            ShowWet(g);
        }
        else
        {
            EraseAlong(g, board, board);
            ShowEraser(at);
        }
    }

    private void ShowWet(InkGesture g) =>
        _ink.ShowWet(g.Points.ToList(), g.Color, g.WidthPx / _zoom, g.Highlighter);

    private void InkGestureMove(PointerEventArgs e, Point at)
    {
        if (_inkGesture is not { } g || e.Pointer.Id != g.PointerId) return;
        if (g.Kind == InkGestureKind.Lasso)
        {
            var b = ToBoard(at);
            if (Diff(b, g.Lasso![^1]).Length * _zoom >= 2) { g.Lasso.Add(b); _ink.ShowLasso(g.Lasso); }
            return;
        }
        if (g.Kind == InkGestureKind.Move) { _ink.SetShift(Diff(ToBoard(at), g.StartBoard)); return; }
        if (g.Kind == InkGestureKind.Draw)
        {
            var minStep = 0.5 / _zoom;
            foreach (var p in e.GetIntermediatePoints(_viewport))
            {
                var b = ToBoard(p.Position);
                var last = g.Points[^1];
                if (Math.Abs(b.X - last.X) + Math.Abs(b.Y - last.Y) < minStep) continue;
                g.Points.Add(new InkPoint(b.X, b.Y, g.Highlighter ? 0.5f : PressureOf(p, e.Pointer.Type)));
            }
            ShowWet(g);
        }
        else
        {
            var board = ToBoard(at);
            EraseAlong(g, g.LastBoard, board);
            g.LastBoard = board;
            ShowEraser(at);
        }
    }

    private void ShowEraser(Point at) => _ink.ShowRing(at, EraserWidthPx);

    private void HoverInk(PointerEventArgs e, Point at)
    {
        if (e.Pointer.Type == PointerType.Touch) return;
        if (_inkTool == InkTool.Select) { _ink.ShowDot(null, 0, null, false); _ink.ShowRing(null, 0); return; }
        if (_inkTool == InkTool.Eraser)
        {
            _ink.ShowDot(null, 0, null, false);
            _ink.ShowRing(at, EraserWidthPx);
        }
        else
        {
            var hl = _inkTool == InkTool.Highlighter;
            _ink.ShowRing(null, 0);
            _ink.ShowDot(at, hl ? HighlighterWidthPx : PenWidthPx, hl ? InkSettings.PlanInkHighlighterColor : InkSettings.PlanInkPenColor, hl);
        }
    }

    private void EndInkGesture(bool cancel)
    {
        if (_inkGesture is not { } g) return;
        _inkGesture = null;
        _ink.ShowWet(null, null, 0, false);
        _ink.ShowLasso(null);
        if (g.Kind == InkGestureKind.Move)
        {
            var by = _ink.Shift;
            _ink.SetShift(default);
            if (!cancel && by.Length * _zoom >= 2) MoveSelectedStrokes(by);
            return;
        }
        if (g.Kind == InkGestureKind.Lasso)
        {
            if (!cancel) FinishLasso(g);
            return;
        }
        _ink.ShowRing(null, 0);
        if (_board is null || cancel) { if (g.Changed && _board is not null) { Rebuild(); } return; }

        if (g.Kind == InkGestureKind.Draw)
        {
            if (g.Points.Count == 0) return;
            // A quarter of a screen pixel off the line, or a twentieth of the pen's pressure, is invisible.
            var kept = InkShapes.Simplify(g.Points, 0.25 / _zoom, 0.05f);
            var stroke = new PlanStroke
            {
                Color = g.Color,
                Width = Math.Round(g.WidthPx / _zoom, 3),
                Highlighter = g.Highlighter,
                Points = PlanInkCodec.Encode(kept)
            };
            (_board.Strokes ??= new()).Add(stroke);
            _ink.SetStrokes(_board.Strokes);
            _emptyHint.IsVisible = false;
            Commit();
        }
        else if (g.Changed)
        {
            _ink.SetStrokes(_board.Strokes);
            Commit();
        }
    }

    /// <summary>Rubs out what the eraser passes over between two board points: the strokes it touches
    /// whole, or only the part under it, as set.</summary>
    private void EraseAlong(InkGesture g, Point from, Point to)
    {
        if (_board?.Strokes is not { Count: > 0 } strokes) return;
        var reach = EraserWidthPx / _zoom / 2;
        var box = new Rect(Math.Min(from.X, to.X) - reach - 1, Math.Min(from.Y, to.Y) - reach - 1,
            Math.Abs(from.X - to.X) + 2 * reach + 2, Math.Abs(from.Y - to.Y) + 2 * reach + 2);
        var whole = InkSettings.PlanInkEraseWholeStrokes;

        List<PlanStroke>? next = null;
        for (var i = 0; i < strokes.Count; i++)
        {
            var s = strokes[i];
            if (!_ink.BoundsOf(s).Intersects(box)) { next?.Add(s); continue; }
            var pieces = InkShapes.Erase(PlanInkCodec.Decode(s.Points), Math.Max(0.05, s.Width), s.Highlighter, from, to, reach);
            if (pieces is null) { next?.Add(s); continue; }
            next ??= strokes.Take(i).ToList();
            if (whole) continue;
            foreach (var piece in pieces)
                next.Add(s.WithPoints(PlanInkCodec.Encode(piece), sameId: false));
        }
        if (next is null) return;
        _board.Strokes = next.Count > 0 ? next : null;
        g.Changed = true;
        _ink.SetStrokes(_board.Strokes);
    }
}
