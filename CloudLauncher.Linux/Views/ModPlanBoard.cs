using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>The Planning tab of Modpack Management: a zoomable board of cards you arrange and connect, with
/// a drawing layer for a pen, the mouse or a finger (the Windows launcher's ModPlanView). Five kinds of
/// card: a mod (one specific jar), a group (a live query like "everything tagged Magic"), a note (free
/// text), a section (a titled backdrop that carries the cards on it when dragged) and a placeholder.
/// Everything is stored in <c>game/.cloudlauncher/plans.json</c> through <see cref="ModPlanService"/>, the
/// file the Windows launcher reads and writes, so a board opens the same on either.</summary>
/// <remarks>Split in parts: this file (state, toolbar, history, rebuild), ModPlanBoard.Cards (the cards and
/// links), ModPlanBoard.Input (the pointer, selection and menus), ModPlanBoard.InkInput (drawing and its
/// palette) and ModPlanRail (the board list on the left).</remarks>
public sealed partial class ModPlanBoard : UserControl
{
    // Card geometry: explicit sizes (as on Windows), every default a whole number of grid cells.
    private const double ModW = 216, ModH = 72, ModNoteH = 96;
    private const double GroupW = 240, GroupHeaderH = 50, GroupRowH = 20;
    private const int GroupMaxRows = 8;
    private const double NoteW = 240, NoteH = 144;
    private const double NoteProgressH = 26, NoteTasksHeaderH = 28, NoteTaskRowH = 22, NoteAddTaskRowH = 24, NoteTasksPad = 6;
    private const double NoteCornerW = 26, NoteGripRoom = 18, NoteBodyLineH = 16;
    private const double MinCardW = 144;
    private const double SectionW = 552, SectionH = 216, MinSectionH = 144;
    private const double SectionHeaderH = 30, SectionContentTop = 48, SectionPad = 24;
    private const double SlotColW = 240, SlotGap = 24, SlotPitch = SlotColW + SlotGap;
    private const double MinSectionW = SlotColW + SectionPad * 2;
    private const double SectionRestOpacity = 0.93;
    private const double GridCell = 24;
    private const double MinZoom = 0.2, MaxZoom = 3.0;
    private const double RailWidth = 230;

    private Guid _packId;
    private IReadOnlyList<PackMod> _mods = Array.Empty<PackMod>();
    private Func<Action?, ModOptionsContext>? _modContext;
    private Action<PackMod>? _onOpenMod;
    private Action? _onModsChanged;
    private PlanBoard? _board;
    private bool _loaded;

    private readonly Dictionary<string, Control> _nodeEls = new();
    private readonly Dictionary<string, Border> _borderEls = new();
    private readonly Dictionary<string, IBrush> _baseBorder = new();
    private readonly Dictionary<string, double> _baseThickness = new();
    private readonly Dictionary<string, Rect> _rect = new();
    private readonly Dictionary<string, TextBlock> _sectionCounts = new();
    private readonly List<Control> _chipEls = new();
    private readonly HashSet<string> _selected = new();

    // The pieces of the view.
    private readonly Border _viewport = new() { Focusable = true, ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Canvas _boardCanvas = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly PlanGridLayer _grid = new();
    private readonly PlanEdgeLayer _edgeLayer = new();
    private readonly PlanOverlayLayer _overlay = new();
    private readonly InkLayer _ink = new();
    private readonly TextBlock _status = new() { TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly TextBlock _title = new() { MaxWidth = 210, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _syncText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _syncDot = new() { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _syncBadge = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), IsVisible = false };
    private readonly StackPanel _cardTools = new() { Orientation = Orientation.Horizontal };
    private readonly Button _arrowButton = new() { Content = "Arrow" };
    private readonly Button _drawButton = new() { Content = "Draw" };
    private readonly CheckBox _gridToggle = new() { Content = "Grid", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0) };
    private readonly StackPanel _emptyHint = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 380, IsHitTestVisible = false };
    private ColumnDefinition _railColumn = new(new GridLength(RailWidth));

    private double _panX, _panY, _zoom = 1;
    private readonly DispatcherTimer _viewportSave = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private IDisposable? _syncWatch;
    private Guid _syncPack;
    private bool _remotePending;
    private readonly DispatcherTimer _remoteRetry = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private ModPlanService Plans => App.State.ModPlans;
    private static bool GridOn => App.State.Settings.PlanGridEnabled;

    private IBrush Res(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;

    private FontFamily IconFont => this.TryFindResource("IconFont", ActualThemeVariant, out var v) && v is FontFamily f ? f : FontFamily.Default;

    public ModPlanBoard()
    {
        Content = BuildLayout();
        _viewportSave.Tick += (_, _) => { _viewportSave.Stop(); Save(); };
        _remoteRetry.Tick += (_, _) => ApplyRemoteWhenIdle();
        InitInput();
        InitInk();
        AttachedToVisualTree += (_, _) =>
        {
            Plans.Replaced -= OnPlansReplaced;
            Plans.Replaced += OnPlansReplaced;
            App.State.PlanSync.StateChanged -= OnSyncStateChanged;
            App.State.PlanSync.StateChanged += OnSyncStateChanged;
            EnsureSyncWatch();
            ShowSyncState();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            FlushViewportSave();
            if (_packId != Guid.Empty) Plans.Flush(_packId); // the file catches up with the board as it closes
            Plans.Replaced -= OnPlansReplaced;
            App.State.PlanSync.StateChanged -= OnSyncStateChanged;
            _remoteRetry.Stop();
            _syncWatch?.Dispose();
            _syncWatch = null;
            _syncPack = Guid.Empty;
        };
    }

    // ── layout ──────────────────────────────────────────────────────────────────

    private Button Tool(string text, string tip, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(8, 5), MinHeight = 0, Margin = new Thickness(3, 0, 0, 0) };
        b.Classes.Add("ghost");
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private Button IconTool(string glyph, string tip, Action click)
    {
        var b = new Button { Content = glyph };
        b.Classes.Add("icon");
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private Control BuildLayout()
    {
        _title.Classes.Add("h3");
        ToolTip.SetTip(_title, "The board being edited: switch or rename it in the rail on the left");
        _status.Classes.Add("caption");
        _syncText.Classes.Add("caption");

        var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        left.Children.Add(_title);
        InitDiscordToggle();
        left.Children.Add(_discordToggle);
        var rule = new Border { Width = 1, Margin = new Thickness(10, 4) };
        rule.Bind(Border.BackgroundProperty, this.GetResourceObservable("BorderBrush"));
        left.Children.Add(rule);

        var mod = Tool("Mod", "Add a card for one specific mod", () => _ = AddModCardAsync(ViewCenter()));
        mod.Margin = new Thickness(0);
        _cardTools.Children.Add(mod);
        _cardTools.Children.Add(Tool("Placeholder", "Add a card for a mod the pack doesn't have yet: one you still need to find or port", () => _ = AddPlaceholderAsync(ViewCenter())));
        var group = Tool("Group ▾", "Add a live card for every mod sharing a property (category, priority, side...)", () => { });
        group.Click += (_, _) => ShowGroupMenu(group, ViewCenter());
        _cardTools.Children.Add(group);
        _cardTools.Children.Add(Tool("Note", "Add a free-text planning card", () => AddNoteNode(ViewCenter(), edit: true)));
        _cardTools.Children.Add(Tool("Section", "Add a titled region: dragging it carries the cards inside", AddSectionAtCenter));
        _arrowButton.Padding = new Thickness(8, 5);
        _arrowButton.MinHeight = 0;
        _arrowButton.Margin = new Thickness(6, 0, 0, 0);
        _arrowButton.Classes.Add("ghost");
        ToolTip.SetTip(_arrowButton, "Draw arrows between cards: click a card, then the card it points to. Stays on until you click it again or press Esc.");
        _arrowButton.Click += (_, _) => SetArrowTool(!_arrowTool);
        _cardTools.Children.Add(_arrowButton);
        left.Children.Add(_cardTools);

        _drawButton.Padding = new Thickness(8, 5);
        _drawButton.MinHeight = 0;
        _drawButton.Margin = new Thickness(6, 0, 0, 0);
        _drawButton.Classes.Add("ghost");
        ToolTip.SetTip(_drawButton, "Draw on the board with a pen, the mouse or a finger (D). Flip the pen over to erase, any time. Stays on until you click it again or press Esc.");
        _drawButton.Click += (_, _) => SetDrawMode(!_drawMode);
        left.Children.Add(_drawButton);
        var tools = Tool("Tools ▾", "Tidy the board, snap it to the grid, show or clear the drawing, or clear it", () => { });
        tools.Margin = new Thickness(10, 0, 0, 0);
        tools.Click += (_, _) => ShowToolsMenu(tools);
        left.Children.Add(tools);
        _placeholderSummary.Classes.Add("ghost");
        _placeholderSummary.Click += (_, _) => ShowPlaceholderSummaryMenu();
        left.Children.Add(_placeholderSummary);

        _syncBadge.Children.Add(_syncDot);
        _syncBadge.Children.Add(_syncText);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var middle = new Grid { HorizontalAlignment = HorizontalAlignment.Right };
        middle.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        middle.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        middle.Children.Add(_syncBadge);
        _status.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(_status, 1);
        middle.Children.Add(_status);
        Grid.SetColumn(middle, 1);
        right.Children.Add(IconTool("", "Show or hide the boards rail", ToggleRail));
        _gridToggle.IsChecked = GridOn;
        ToolTip.SetTip(_gridToggle, "Snap cards to the grid. Untick to place them freely.");
        _gridToggle.IsCheckedChanged += (_, _) => OnGridToggled();
        right.Children.Add(_gridToggle);
        right.Children.Add(IconTool("", "Zoom out", () => ZoomAtCenter(1 / 1.2)));
        right.Children.Add(IconTool("", "Zoom in", () => ZoomAtCenter(1.2)));
        var fit = Tool("Fit", "Fit the whole board to the view", FitToView);
        fit.Padding = new Thickness(12, 6);
        right.Children.Add(fit);

        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        toolbar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        toolbar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        Grid.SetColumn(right, 2);
        toolbar.Children.Add(left);
        toolbar.Children.Add(middle);
        toolbar.Children.Add(right);

        // The board: a viewport holding the ruled grid, the canvas the cards sit on (moved and scaled as
        // a whole), the drawing over it, a hint while it is empty and the drawing tools.
        _boardCanvas.RenderTransformOrigin = RelativePoint.TopLeft;
        _boardCanvas.Children.Add(_edgeLayer);
        _boardCanvas.Children.Add(_overlay);
        _edgeLayer.ZIndex = 0;
        _overlay.ZIndex = 6;
        var inside = new Grid { ClipToBounds = true };
        inside.Children.Add(_grid);
        inside.Children.Add(_boardCanvas);
        inside.Children.Add(_ink);

        var hintTitle = new TextBlock { Text = "Plan your modpack here", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
        hintTitle.Classes.Add("h3");
        var hint = new TextBlock
        {
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Text = "Add mods with the Mod button above, add a live group card for a category or priority, and connect them with arrows: turn on Arrow above and click one card then another. Double-click anywhere for a note, right-click for everything else. Drop cards onto a section and they move with it; shift-drag to select a group. Turn on Draw to sketch on the board with a pen, the mouse or a finger."
        };
        hint.Classes.Add("caption");
        _emptyHint.Children.Add(hintTitle);
        _emptyHint.Children.Add(hint);
        inside.Children.Add(_emptyHint);
        inside.Children.Add(BuildInkPalette());

        _viewport.Child = inside;
        _viewport.CornerRadius = new CornerRadius(8);
        _viewport.BorderThickness = new Thickness(1);
        _viewport.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface1Brush"));
        _viewport.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderBrush"));
        _viewport.SizeChanged += (_, _) => ApplyView(false);

        var rail = BuildRail();
        Grid.SetColumn(rail, 0);
        Grid.SetColumn(_viewport, 1);
        var body = new Grid();
        body.ColumnDefinitions.Add(_railColumn);
        body.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        body.Children.Add(rail);
        body.Children.Add(_viewport);

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        root.Children.Add(body);
        return root;
    }

    private void ToggleRail()
    {
        var show = _railColumn.Width.Value == 0;
        _railColumn.Width = new GridLength(show ? RailWidth : 0);
        _railHost.IsVisible = show;
    }

    private void OnGridToggled()
    {
        var on = _gridToggle.IsChecked == true;
        if (on == GridOn) return;
        App.State.Settings.PlanGridEnabled = on;
        try { App.State.Settings.Save(); } catch { /* a preference; the next save carries it */ }
        ApplyView(false);
        Rebuild();
    }

    // ── loading ─────────────────────────────────────────────────────────────────

    /// <summary>Binds the board to a pack's live mod list. Safe to call repeatedly; later calls re-resolve
    /// the cards against the refreshed inventory.</summary>
    /// <param name="modContext">Builds the options for a mod's right-click menu (the List view's own),
    /// given what to run after a change.</param>
    public void Load(Guid packId, IReadOnlyList<PackMod> mods, Func<Action?, ModOptionsContext>? modContext = null,
        Action<PackMod>? onOpenMod = null, Action? onModsChanged = null, string? mcVersion = null, string? loader = null)
    {
        _packId = packId;
        _mods = mods;
        _modContext = modContext;
        _onOpenMod = onOpenMod;
        _onModsChanged = onModsChanged;

        var first = !_loaded;
        _loaded = true;
        _board = Plans.CurrentBoard(packId);
        _gridToggle.IsChecked = GridOn;

        if (first) RestoreViewport();
        _mcVersion = string.IsNullOrWhiteSpace(mcVersion) ? null : mcVersion.Trim();
        _loader = string.IsNullOrWhiteSpace(loader) ? null : loader.Trim();
        ApplyView(false);
        Rebuild();
        AnnouncePlaceholderMatches();
        _ = LoadDiscordLinksAsync();
        EnsureSyncWatch();
        ShowSyncState();
    }

    // ── live sync ───────────────────────────────────────────────────────────────

    private void EnsureSyncWatch()
    {
        if (!IsLoaded || _packId == Guid.Empty || _syncPack == _packId) return;
        _syncWatch?.Dispose();
        _syncPack = _packId;
        _syncWatch = App.State.PlanSync.Watch(_packId);
    }

    private void OnPlansReplaced(Guid packId)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnPlansReplaced(packId)); return; }
        if (packId != _packId || !_loaded) return;
        _remotePending = true;
        ApplyRemoteWhenIdle();
    }

    /// <summary>Mid-gesture or typing on the board: a redraw now would pull the card out from under the pointer.</summary>
    private bool BusyEditing => _drag is not null || _resize is not null || _marquee is not null
        || _panning || _inkGesture is not null || _touchPan || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;

    private void ApplyRemoteWhenIdle()
    {
        if (!_remotePending) return;
        if (BusyEditing) { _remoteRetry.Stop(); _remoteRetry.Start(); return; }
        _remoteRetry.Stop();
        _remotePending = false;

        string Content() => _board is null ? "" :
            JsonSerializer.Serialize(new BoardSnapshot(_board.Nodes, _board.Edges), HistoryJson)
            + string.Concat((_board.Strokes ?? new()).Select(s => $"|{s.Id}:{s.Color}:{s.Width}:{s.Highlighter}:{s.Points}"));
        var before = Content();
        var openId = _board?.Id;

        var board = Plans.Load(_packId).Boards.FirstOrDefault(b => b.Id == openId) ?? Plans.CurrentBoard(_packId);
        var sameBoard = board.Id == openId;
        _board = board;
        _selected.RemoveWhere(id => _board.Node(id) is null);
        if (sameBoard) StashViewport(); // the fresh copy takes the view as it is on screen, not as last saved
        else RestoreViewport();
        Rebuild();

        // Undo works on this board's snapshots, so stepping back past someone else's change would
        // quietly revert it: their change starts the history over instead.
        if (sameBoard && Content() != before)
        {
            ResetHistory();
            _status.Text = "Updated with changes made elsewhere.";
        }
        else if (!sameBoard)
            _status.Text = "The board that was open was deleted elsewhere.";
    }

    private void OnSyncStateChanged(Guid packId)
    {
        if (packId != _packId) return;
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(ShowSyncState); return; }
        ShowSyncState();
    }

    private void ShowSyncState()
    {
        var sync = App.State.PlanSync;
        var state = _packId == Guid.Empty ? PlanSyncState.Off : sync.StateOf(_packId);
        _syncBadge.IsVisible = state != PlanSyncState.Off;
        var (text, brush, tip) = state switch
        {
            PlanSyncState.Syncing => ("Saving...", "AccentTextBrush", "Sending your changes to the server."),
            PlanSyncState.Synced => ("Synced", "SuccessBrush",
                "Boards save to the server as you edit. Changes from your other PCs, and from anyone else on this pack, show up here as they make them."),
            PlanSyncState.Offline => ("Offline", "WarningBrush",
                "Can't reach the server. Your changes are kept on this PC and sent as soon as it's back."),
            PlanSyncState.ViewOnly => ("View only", "TextTertiaryBrush",
                "Changes from the pack's editors show up here live. Your access to this pack doesn't include uploading, so changes you make stay on this PC."),
            _ => ("Not synced", "TextTertiaryBrush",
                "The server doesn't keep live boards for this pack. They still travel with the pack's files when it's uploaded."),
        };
        _syncText.Text = text;
        _syncText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(brush));
        _syncDot.Bind(Border.BackgroundProperty, this.GetResourceObservable(brush));
        ToolTip.SetTip(_syncBadge, state == PlanSyncState.Synced && sync.SyncedAt(_packId) is { } at
            ? $"{tip}\nLast in step with the server at {at:t}."
            : tip);
        UpdateDiscordToggle();
    }

    // ── saving and undo ─────────────────────────────────────────────────────────

    private void Save() => Plans.Save(_packId);

    /// <summary>Persist a content change and record an undo checkpoint. Every board mutation goes through
    /// here; pan/zoom and derived auto-sizing use the raw <see cref="Save"/>.</summary>
    private void Commit()
    {
        Save();
        RecordHistory();
    }

    private readonly List<HistoryStep> _history = new();
    private int _histIndex = -1;
    private bool _restoring;
    private string? _historyBoardId;
    private const int HistoryLimit = 120;
    private static readonly JsonSerializerOptions HistoryJson = new();

    private sealed record BoardSnapshot(List<PlanNode> Nodes, List<PlanEdge> Edges);

    /// <summary>One undo step: the cards and links as JSON, and the strokes as the objects themselves
    /// (they never change in place, so every step can hold the same ones).</summary>
    private sealed record HistoryStep(string Json, PlanStroke[] Strokes);

    private void RecordHistory()
    {
        if (_board is null || _restoring) return;
        var json = JsonSerializer.Serialize(new BoardSnapshot(_board.Nodes, _board.Edges), HistoryJson);
        var strokes = _board.Strokes?.ToArray() ?? [];
        if (_histIndex >= 0 && _histIndex < _history.Count)
        {
            var current = _history[_histIndex];
            if (current.Json == json)
            {
                if (current.Strokes.SequenceEqual(strokes, ReferenceEqualityComparer.Instance)) return; // nothing changed
                json = current.Json; // a drawing step: share the cards' JSON with the step before
            }
        }
        if (_histIndex < _history.Count - 1)
            _history.RemoveRange(_histIndex + 1, _history.Count - 1 - _histIndex);
        _history.Add(new HistoryStep(json, strokes));
        if (_history.Count > HistoryLimit) _history.RemoveAt(0);
        _histIndex = _history.Count - 1;
        UpdateInkPalette();
    }

    private void ResetHistory()
    {
        _history.Clear();
        _histIndex = -1;
        RecordHistory();
    }

    private void Undo()
    {
        if (_histIndex <= 0 || _inkGesture is not null) return; // never in the middle of a line
        _histIndex--;
        RestoreSnapshot(_history[_histIndex]);
    }

    private void Redo()
    {
        if (_histIndex >= _history.Count - 1 || _inkGesture is not null) return;
        _histIndex++;
        RestoreSnapshot(_history[_histIndex]);
    }

    private void RestoreSnapshot(HistoryStep step)
    {
        if (_board is null) return;
        var snap = JsonSerializer.Deserialize<BoardSnapshot>(step.Json, HistoryJson);
        if (snap is null) return;
        _restoring = true;
        _board.Nodes = snap.Nodes;
        _board.Edges = snap.Edges;
        _board.Strokes = step.Strokes.Length > 0 ? step.Strokes.ToList() : null;
        _selected.RemoveWhere(id => _board.Node(id) is null);
        _restoring = false;
        Save();
        Rebuild();
        _status.Text = _drawMode ? DrawPrompt : "";
        UpdateInkPalette();
    }

    // ── view ────────────────────────────────────────────────────────────────────

    private Point ToBoard(Point screen) => new((screen.X - _panX) / _zoom, (screen.Y - _panY) / _zoom);

    private Point ViewCenter() => ToBoard(new Point(_viewport.Bounds.Width / 2, _viewport.Bounds.Height / 2));

    /// <summary>Pushes the pan and zoom into the canvas, the grid and the drawing.</summary>
    private void ApplyView(bool stash)
    {
        _boardCanvas.RenderTransform = new MatrixTransform(new Matrix(_zoom, 0, 0, _zoom, _panX, _panY));
        _grid.Follow(_panX, _panY, _zoom, GridOn);
        _ink.SetView(_panX, _panY, _zoom);
        if (stash) StashViewport();
    }

    private void StashViewport()
    {
        if (_board is null) return;
        _board.PanX = _panX;
        _board.PanY = _panY;
        _board.Zoom = _zoom;
        // Pan/zoom isn't undoable content, so it's persisted without an undo checkpoint, and not on every notch.
        _viewportSave.Stop();
        _viewportSave.Start();
    }

    private void FlushViewportSave()
    {
        if (!_viewportSave.IsEnabled) return;
        _viewportSave.Stop();
        Save();
    }

    private void RestoreViewport()
    {
        if (_board is null) return;
        _zoom = _board.Zoom > 0.05 ? _board.Zoom : 1;
        _panX = _board.PanX;
        _panY = _board.PanY;
        ApplyView(false);
    }

    private void ZoomAt(Point screen, double factor)
    {
        var s = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        var cx = (screen.X - _panX) / _zoom;
        var cy = (screen.Y - _panY) / _zoom;
        _zoom = s;
        _panX = screen.X - s * cx;
        _panY = screen.Y - s * cy;
        ApplyView(true);
    }

    private void ZoomAtCenter(double factor) =>
        ZoomAt(new Point(_viewport.Bounds.Width / 2, _viewport.Bounds.Height / 2), factor);

    private void FitToView()
    {
        // The cards and whatever is drawn around them.
        Rect? all = _ink.AllBounds();
        foreach (var r in _rect.Values) all = all is null ? r : all.Value.Union(r);
        if (all is null)
        {
            _zoom = 1;
            _panX = _panY = 0;
            ApplyView(true);
            return;
        }
        var a = all.Value;
        double w = Math.Max(40, a.Width), h = Math.Max(40, a.Height);
        double vw = Math.Max(40, _viewport.Bounds.Width), vh = Math.Max(40, _viewport.Bounds.Height);
        var s = Math.Clamp(Math.Min((vw - 60) / w, (vh - 60) / h), MinZoom, 1.5);
        _zoom = s;
        _panX = (vw - w * s) / 2 - a.X * s;
        _panY = (vh - h * s) / 2 - a.Y * s;
        ApplyView(true);
    }

    // ── rebuild ─────────────────────────────────────────────────────────────────

    private bool _rebuilding;

    // Taking a card out of the tree can end an inline edit, which commits and asks for a rebuild: that one is
    // folded into the one already running.
    private void Rebuild()
    {
        if (_rebuilding) return;
        _rebuilding = true;
        try { RebuildCore(); }
        finally { _rebuilding = false; }
    }

    private void RebuildCore()
    {
        if (_board is null || !_loaded) return;

        // Opening a different board starts a fresh undo history.
        if (_historyBoardId != _board.Id)
        {
            _historyBoardId = _board.Id;
            ResetHistory();
        }

        foreach (var el in _nodeEls.Values) _boardCanvas.Children.Remove(el);
        foreach (var el in _chipEls) _boardCanvas.Children.Remove(el);
        _nodeEls.Clear();
        _borderEls.Clear();
        _baseBorder.Clear();
        _baseThickness.Clear();
        _rect.Clear();
        _sectionCounts.Clear();
        _chipEls.Clear();
        _selected.RemoveWhere(id => _board.Node(id) is null);

        RefreshPlaceholderMatches();
        // Sizes first: links need every endpoint rect before anything is added to the tree.
        foreach (var n in _board.Nodes)
        {
            var (w, h) = SizeOf(n);
            _rect[n.Id] = new Rect(n.X, n.Y, w, h);
        }
        MigrateMembership();
        ApplySectionColumnWidths();
        AutoSizeSections();

        foreach (var n in _board.Nodes.Where(n => n.Kind == PlanNodeKind.Section)) AddSection(n);
        RedrawEdges();
        foreach (var n in _board.Nodes.Where(n => n.Kind != PlanNodeKind.Section)) AddCard(n);

        ApplySelectionVisual();
        RefreshSectionCounts();

        _emptyHint.IsVisible = _board.IsEmpty && !_drawMode;
        _status.Text = _board.IsEmpty
            ? ""
            : $"{_board.Nodes.Count} card{(_board.Nodes.Count == 1 ? "" : "s")}" +
              (_board.Edges.Count > 0 ? $"  ·  {_board.Edges.Count} link{(_board.Edges.Count == 1 ? "" : "s")}" : "") +
              (_board.HasDrawing ? "  ·  drawn on" : "");
        if (_drawMode) _status.Text = DrawPrompt;
        if (_arrowTool) _status.Text = ArrowPrompt;

        _ink.Hidden = App.State.Settings.PlanInkHidden;
        _ink.SetStrokes(_board.Strokes);
        SyncInkSelection();
        UpdateInkPalette();
        UpdatePlaceholderSummary();
        UpdateDiscordToggle();
        RefreshBoardRail();
    }

    // ── sizes and the grid ──────────────────────────────────────────────────────

    private (double w, double h) SizeOf(PlanNode n) => SizeOf(n, GridOn);

    private (double w, double h) SizeOf(PlanNode n, bool grid)
    {
        switch (n.Kind)
        {
            case PlanNodeKind.Mod:
            {
                var mod = Plans.ResolveMod(_packId, n, _mods);
                return (CardW(n, ModW, grid), mod?.HasNote == true ? ModNoteH : ModH);
            }
            case PlanNodeKind.Group:
            {
                var count = ModPlanService.Resolve(n.Query, _mods).Count;
                var rows = n.Collapsed ? 0 : Math.Max(1, GroupRowsShown(n, count) + (count > GroupMaxRows ? 1 : 0));
                var h = GroupHeaderH + rows * GroupRowH + (rows > 0 ? 10 : 4);
                return (CardW(n, GroupW, grid), grid ? CeilToGrid(h) : h);
            }
            case PlanNodeKind.Note:
            {
                var w = CardW(n, NoteW, grid);
                return (w, NoteCardH(n, w, grid));
            }
            case PlanNodeKind.Placeholder:
                return PlaceholderSize(n, grid);
            default:
            {
                var w = n.W > 0 ? n.W : SectionW;
                return (grid ? SnapToColumns(w) : w, n.H > 0 ? n.H : SectionH);
            }
        }
    }

    private static double CardW(PlanNode n, double natural, bool grid) =>
        n.W <= 0 ? natural : grid ? Math.Max(MinCardW, SnapToGrid(n.W)) : n.W;

    private double NoteCardH(PlanNode n, double w, bool grid)
    {
        var h = NoteTextH(n, w) + NoteExtraH(n);
        return grid && !NoteShowsTitleOnly(n, w) ? CeilToGrid(h) : h;
    }

    private static int GroupRowsShown(PlanNode node, int memberCount) =>
        node.Expanded ? memberCount : Math.Min(memberCount, GroupMaxRows);

    private double NoteTextH(PlanNode n, double w)
    {
        if (NoteShowsTitleOnly(n, w)) return NoteTitleOnlyH(n, w);
        if (n.H > 0) return n.H;
        var tracked = n.Tracker != PlanNoteTracker.None || n.Tasks is { Count: > 0 };
        return tracked && n.Body.Length == 0 ? NoteTitleOnlyH(n, w) : NoteH;
    }

    private bool NoteShowsTitleOnly(PlanNode n, double w) =>
        (n.Body.Length > 0 && n.Collapsed) || (n.H > 0 && n.H < NoteTitleOnlyH(n, w) + NoteBodyLineH);

    private static int NoteCornerControls(PlanNode n) =>
        (n.Body.Length > 0 ? 1 : 0) + (n.Tracker == PlanNoteTracker.Checkbox ? 1 : 0);

    private static string NoteHeadline(PlanNode n) =>
        n.Title.Length > 0 ? n.Title : n.Body.Split('\n', 2)[0].Trim();

    private double NoteTitleOnlyH(PlanNode n, double w)
    {
        var corner = NoteCornerControls(n);
        var minH = corner > 0 ? 38.0 : 12;
        var headline = NoteHeadline(n);
        if (headline.Length == 0) return minH;
        var titled = n.Title.Length > 0;
        var text = new TextBlock
        {
            Text = headline, FontSize = titled ? 13.5 : 12,
            FontWeight = titled ? FontWeight.SemiBold : FontWeight.Normal,
            TextWrapping = titled ? TextWrapping.Wrap : TextWrapping.NoWrap
        };
        text.Measure(new Size(Math.Max(20, w - 3 - 24 - Math.Max(corner * NoteCornerW, NoteGripRoom)), double.PositiveInfinity));
        return Math.Max(minH, Math.Ceiling(text.DesiredSize.Height + 20));
    }

    private static double NoteExtraH(PlanNode n)
    {
        var h = n.Tracker == PlanNoteTracker.Progress ? NoteProgressH + 2 : 0;
        if (n.Tasks is { Count: > 0 } tasks)
            h += NoteTasksHeaderH + NoteTasksPad + (n.TasksCollapsed ? 0 : tasks.Count * NoteTaskRowH + NoteAddTaskRowH);
        return h;
    }

    private static double SnapToGrid(double v) => Math.Floor(v / GridCell + 0.5) * GridCell;
    private static double CeilToGrid(double v) => Math.Ceiling((v - 0.01) / GridCell) * GridCell;
    private static double Place(double v) => GridOn ? SnapToGrid(v) : Math.Round(v);
    private static double SnapToColumns(double width) =>
        Math.Max(1, Math.Floor((width - SectionPad) / SlotPitch + 0.5)) * SlotPitch + SectionPad;

    private static double ContentLeft(Rect section) => section.X + SectionPad;
    private static double ContentTop(Rect section) => section.Y + SectionContentTop;
    private static int ColumnCount(Rect section) =>
        Math.Max(1, (int)Math.Floor((section.Width - SectionPad * 2 + SlotGap) / SlotPitch));
    private static int SpanOf(double width, int cols) =>
        Math.Clamp((int)Math.Round((width + SlotGap) / SlotPitch), 1, cols);
    private static int ColumnAt(Rect section, double x, int span) =>
        Math.Clamp((int)Math.Round((x - ContentLeft(section)) / SlotPitch), 0, ColumnCount(section) - span);

    private (double x, double y) SnapAt(double w, double h, double wantX, double wantY)
    {
        if (!GridOn) return (Place(wantX), Place(wantY));
        if (SectionOver(new Point(wantX + w / 2, wantY + h / 2)) is not { } section
            || !_rect.TryGetValue(section.Id, out var sr))
            return (SnapToGrid(wantX), SnapToGrid(wantY));
        var y0 = ContentTop(sr);
        var col = ColumnAt(sr, wantX, SpanOf(w, ColumnCount(sr)));
        return (ContentLeft(sr) + col * SlotPitch, y0 + Math.Max(0, SnapToGrid(wantY - y0)));
    }

    private (double x, double y) SnapFor(PlanNode node, double wantX, double wantY) =>
        node.Kind != PlanNodeKind.Section && _rect.TryGetValue(node.Id, out var r)
            ? SnapAt(r.Width, r.Height, wantX, wantY)
            : (Place(wantX), Place(wantY));

    // ── sections ────────────────────────────────────────────────────────────────

    private List<PlanNode> ContainedNodes(PlanNode section) =>
        _board is null
            ? new()
            : _board.Nodes.Where(n => n.Kind != PlanNodeKind.Section
                                      && string.Equals(n.SectionId, section.Id, StringComparison.Ordinal)).ToList();

    private PlanNode? SectionOver(Point p) => _board?.Nodes.FirstOrDefault(n =>
        n.Kind == PlanNodeKind.Section && _rect.TryGetValue(n.Id, out var r) && r.Contains(p));

    private void AssignSectionFromPosition(PlanNode card)
    {
        if (card.Kind == PlanNodeKind.Section || !_rect.TryGetValue(card.Id, out var r)) return;
        card.SectionId = SectionOver(new Point(r.X + r.Width / 2, r.Y + r.Height / 2))?.Id;
    }

    /// <summary>One-time migration from position-based membership to explicit SectionId.</summary>
    private void MigrateMembership()
    {
        if (_board is null || _board.SectionMembershipSet) return;
        foreach (var card in _board.Nodes.Where(n => n.Kind != PlanNodeKind.Section))
            if (card.SectionId is null && _rect.TryGetValue(card.Id, out var r))
                card.SectionId = SectionOver(new Point(r.X + r.Width / 2, r.Y + r.Height / 2))?.Id;
        _board.SectionMembershipSet = true;
        Save();
    }

    /// <summary>Shows every section card in its section's columns (grid only), so cards in a row are the
    /// same width and tile flush. Display only: moving a card is what saves its fitted spot.</summary>
    private void ApplySectionColumnWidths()
    {
        if (_board is null || !GridOn) return;
        foreach (var card in _board.Nodes.Where(n => n.Kind != PlanNodeKind.Section && n.SectionId is not null))
        {
            if (_board.Node(card.SectionId) is not { } sec || !_rect.TryGetValue(sec.Id, out var sr)) continue;
            if (!_rect.TryGetValue(card.Id, out var cr)) continue;
            var span = SpanOf(cr.Width, ColumnCount(sr));
            var w = span * SlotPitch - SlotGap;
            var h = card.Kind == PlanNodeKind.Note ? NoteCardH(card, w, grid: true) : cr.Height;
            _rect[card.Id] = new Rect(ContentLeft(sr) + ColumnAt(sr, cr.X, span) * SlotPitch, cr.Y, w, h);
        }
    }

    /// <summary>Keeps a section wrapped around its cards (whole cells on the grid), saved as derived layout.</summary>
    private void AutoSizeSections()
    {
        if (_board is null) return;
        var changed = false;
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var section in _board.Nodes.Where(n => n.Kind == PlanNodeKind.Section))
            {
                if (!_rect.TryGetValue(section.Id, out var sr)) continue;
                var cards = ContainedNodes(section).Select(n => _rect[n.Id]).ToList();
                var wanted = cards.Count == 0
                    ? Math.Max(sr.Height, SectionH)
                    : Math.Max(MinSectionH, cards.Max(r => r.Bottom) + SectionPad - sr.Y);
                if (GridOn) wanted = CeilToGrid(wanted);
                if (Math.Abs(wanted - sr.Height) < 0.5) continue;
                section.H = wanted;
                _rect[section.Id] = new Rect(sr.X, sr.Y, sr.Width, wanted);
                changed = true;
            }
        }
        if (changed) Save();
    }

    private void RefreshSectionCounts()
    {
        foreach (var (id, label) in _sectionCounts)
        {
            var section = _board?.Node(id);
            var n = section is null ? 0 : ContainedNodes(section).Count;
            label.Text = n == 0 ? "" : n == 1 ? "1 card" : $"{n} cards";
        }
    }
}
