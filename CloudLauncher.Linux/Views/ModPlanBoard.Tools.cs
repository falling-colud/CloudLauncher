using Avalonia;
using Avalonia.Controls;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

// The Tools menu's layout commands (a card per category / priority / flag, cards by note or update,
// tidy, snap everything) and copy / paste of cards.
public sealed partial class ModPlanBoard
{
    /// <summary>Drops a group card for every value of a property that isn't on the board yet,
    /// flowing them across the canvas. The fastest way to start a plan from scratch.</summary>
    private void AutoFill(PlanGroupProperty property)
    {
        if (_board is null) return;
        var options = Plans.GroupOptions(_packId, _mods, App.State.ModMetadata)
            .SelectMany(g => g.Options)
            .Where(q => q.Property == property)
            .ToList();
        if (options.Count == 0) { _status.Text = "Nothing to lay out for that property yet."; return; }

        var added = new List<PlanNode>();
        foreach (var q in options)
        {
            if (_board.Nodes.Concat(added).Any(n => n.Kind == PlanNodeKind.Group && n.Query is { } e2
                                                    && e2.Property == q.Property
                                                    && string.Equals(e2.Value, q.Value, StringComparison.OrdinalIgnoreCase)))
                continue;
            added.Add(new PlanNode { Kind = PlanNodeKind.Group, Query = q.Clone() });
        }
        LayOutInRows(added);
        _board.Nodes.AddRange(added);

        Commit();
        Rebuild();
        _status.Text = added.Count == 0 ? "Those cards are already on the board." : $"Added {added.Count} card(s).";
    }

    private void AddModCardsFor(IReadOnlyList<PackMod> mods, string what)
    {
        if (_board is null) return;
        if (mods.Count == 0) { _status.Text = $"No mods {what}."; return; }

        var added = new List<PlanNode>();
        foreach (var mod in mods)
        {
            if (_board.Nodes.Concat(added).Any(n => n.Kind == PlanNodeKind.Mod && n.ModKey is not null
                                                    && mod.CandidateKeys.Contains(n.ModKey, StringComparer.OrdinalIgnoreCase)))
                continue;
            added.Add(new PlanNode { Kind = PlanNodeKind.Mod, ModKey = mod.Key });
        }
        LayOutInRows(added);
        _board.Nodes.AddRange(added);

        Commit();
        Rebuild();
        _status.Text = added.Count == 0 ? "Those mods are already on the board." : $"Added {added.Count} card(s).";
    }

    /// <summary>Lays cards out in rows centred on the view, about as many across as down, a cell
    /// apart both ways. Every column is as wide as its widest card and every row as tall as its
    /// tallest, so mixed sizes can't overlap.</summary>
    private void LayOutInRows(IReadOnlyList<PlanNode> cards)
    {
        if (cards.Count == 0) return;
        var sizes = cards.Select(n => SizeOf(n)).ToList();
        var cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(cards.Count)));
        var pitch = sizes.Max(s => s.w) + GridCell;
        var rowHeights = sizes.Chunk(cols).Select(row => row.Max(s => s.h)).ToList();

        var origin = ViewCenter();
        var left = Place(origin.X - (cols * pitch - GridCell) / 2);
        var y = Place(origin.Y - (rowHeights.Sum() + (rowHeights.Count - 1) * GridCell) / 2);
        for (var i = 0; i < cards.Count; i++)
        {
            if (i > 0 && i % cols == 0) y += rowHeights[i / cols - 1] + GridCell;
            cards[i].X = left + (i % cols) * pitch;
            cards[i].Y = y;
        }
    }

    /// <summary>Re-grids only the cards that aren't inside a section, leaving section layouts alone.</summary>
    private void TidyLooseCards()
    {
        if (_board is null) return;
        var sections = _board.Nodes.Where(n => n.Kind == PlanNodeKind.Section)
            .Select(n => _rect.TryGetValue(n.Id, out var r) ? r : default).ToList();

        var loose = _board.Nodes
            .Where(n => n.Kind != PlanNodeKind.Section)
            .Where(n => !_rect.TryGetValue(n.Id, out var r)
                        || !sections.Any(s => s.Contains(new Point(r.X + r.Width / 2, r.Y + r.Height / 2))))
            .OrderBy(n => n.Kind)
            .ThenBy(n => n.Y)
            .ThenBy(n => n.X)
            .ToList();
        if (loose.Count == 0) { _status.Text = "Nothing loose to tidy."; return; }

        LayOutInRows(loose);
        Commit();
        Rebuild();
        _status.Text = $"Tidied {loose.Count} card(s).";
    }

    /// <summary>Puts the whole board on the grid in one undoable step, for a board laid out with
    /// the grid off or before the grid used whole cells.</summary>
    private void SnapEverythingToGrid()
    {
        if (_board is null || _board.IsEmpty) { _status.Text = "There's nothing on this board to snap."; return; }
        var before = System.Text.Json.JsonSerializer.Serialize(_board.Nodes, HistoryJson);

        var at = new Dictionary<string, Rect>(_rect);
        var sections = _board.Nodes.Where(n => n.Kind == PlanNodeKind.Section && at.ContainsKey(n.Id)).ToList();
        foreach (var section in sections)
        {
            var r = at[section.Id];
            section.X = SnapToGrid(r.X);
            section.Y = SnapToGrid(r.Y);
            section.W = SnapToColumns(r.Width);
            at[section.Id] = new Rect(section.X, section.Y, section.W, r.Height);
            foreach (var card in ContainedNodes(section).Where(c => at.ContainsKey(c.Id)))
                at[card.Id] = at[card.Id].Translate(new Vector(section.X - r.X, section.Y - r.Y));
        }

        foreach (var card in _board.Nodes.Where(n => n.Kind != PlanNodeKind.Section && at.ContainsKey(n.Id)))
        {
            if (sections.Any(s => s.Id == card.SectionId)) continue; // settled with its section below
            if (card.W > 0) card.W = SizeOf(card, grid: true).w;
            card.X = SnapToGrid(at[card.Id].X);
            card.Y = SnapToGrid(at[card.Id].Y);
            SnapNoteHeight(card);
        }
        foreach (var section in sections) SettleInColumns(section, at);

        if (System.Text.Json.JsonSerializer.Serialize(_board.Nodes, HistoryJson) == before)
        {
            _status.Text = "Everything on this board is already on the grid.";
            return;
        }
        Commit();
        Rebuild();
        _status.Text = "Snapped everything to the grid.";
    }

    /// <summary>Fits a section's cards into its columns, keeping their order down each column with at
    /// least a cell between cards.</summary>
    private void SettleInColumns(PlanNode section, Dictionary<string, Rect> at)
    {
        var sr = at[section.Id];
        var cols = ColumnCount(sr);
        var y0 = ContentTop(sr);
        var above = new List<(int Col, int Span, double Bottom)>();
        foreach (var card in ContainedNodes(section).Where(c => at.ContainsKey(c.Id))
                     .OrderBy(c => at[c.Id].Y).ThenBy(c => at[c.Id].X))
        {
            var r = at[card.Id];
            var span = SpanOf(r.Width, cols);
            var col = ColumnAt(sr, r.X, span);
            var y = y0 + Math.Max(0, SnapToGrid(r.Y - y0));
            foreach (var a in above.Where(a => a.Col < col + span && col < a.Col + a.Span))
                y = Math.Max(y, a.Bottom + SlotGap);

            card.X = ContentLeft(sr) + col * SlotPitch;
            card.Y = y;
            card.W = span * SlotPitch - SlotGap;
            SnapNoteHeight(card);
            above.Add((col, span, y + SizeOf(card, grid: true).h));
        }
    }

    /// <summary>Gives a note whose text height was set by hand the height that makes the whole card
    /// whole cells (what the grid shows it at).</summary>
    private void SnapNoteHeight(PlanNode note)
    {
        if (note.Kind != PlanNodeKind.Note || note.H <= 0 || NoteShowsTitleOnly(note, CardW(note, NoteW, grid: true))) return;
        var extra = NoteExtraH(note);
        note.H = CeilToGrid(note.H + extra) - extra;
    }

    // ── copy / paste ────────────────────────────────────────────────────────────
    // A session-wide clipboard (works across boards) holding a snapshot of the copied cards and the
    // links between them, as on Windows.

    private static string? _clipboard;

    private void CopySelection()
    {
        if (_board is null) return;
        // Copying a section brings its member cards along, so paste reproduces the whole group.
        var picked = new HashSet<PlanNode>(SelectedNodes());
        foreach (var n in SelectedNodes().Where(n => n.Kind == PlanNodeKind.Section))
            foreach (var m in ContainedNodes(n)) picked.Add(m);
        if (picked.Count == 0) return;

        var ids = picked.Select(n => n.Id).ToHashSet();
        var edges = _board.Edges.Where(e => ids.Contains(e.FromId) && ids.Contains(e.ToId)).ToList();
        _clipboard = System.Text.Json.JsonSerializer.Serialize(new BoardSnapshot(picked.ToList(), edges), HistoryJson);
        _inkClipboardNewer = false; // Ctrl+V now pastes these cards, not lines copied before them
        _status.Text = $"Copied {picked.Count} card(s).";
    }

    private void PasteClipboard()
    {
        if (_clipboard is null || _board is null) return;
        var snap = System.Text.Json.JsonSerializer.Deserialize<BoardSnapshot>(_clipboard, HistoryJson);
        if (snap is null || snap.Nodes.Count == 0) return;

        var idMap = new Dictionary<string, string>();
        var added = new List<PlanNode>();
        foreach (var n in snap.Nodes)
        {
            var c = n.Clone(); // fresh id
            idMap[n.Id] = c.Id;
            // A cell across and down so the paste doesn't sit on top of the source.
            c.X = Place(c.X + GridCell);
            c.Y = Place(c.Y + GridCell);
            added.Add(c);
        }
        // Keep membership only when the section was copied too; otherwise the card pastes loose.
        foreach (var c in added)
            c.SectionId = c.SectionId is not null && idMap.TryGetValue(c.SectionId, out var s) ? s : null;
        foreach (var e in snap.Edges)
            if (idMap.TryGetValue(e.FromId, out var f) && idMap.TryGetValue(e.ToId, out var t))
                _board.Edges.Add(e.CopyBetween(f, t));
        _board.Nodes.AddRange(added);

        _selected.Clear();
        foreach (var c in added) _selected.Add(c.Id);

        Commit();
        Rebuild();
        _status.Text = $"Pasted {added.Count} card(s).";
    }
}
