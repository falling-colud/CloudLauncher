using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

// Placeholder cards: mods the pack doesn't have yet (still to be found, or ported), kept on the board
// beside the real ones so a port-in-progress can be planned as a whole. They move, snap, link, copy,
// select and undo like any card; what is theirs is here: the card, its menu, the add/edit card, the
// toolbar's "to find" list, and swapping in the real mod card once the mod is installed.
public sealed partial class ModPlanBoard
{
    /// <summary>Placeholders whose mod is in the pack now, by card id, worked out at the start of each
    /// rebuild.</summary>
    private const double PlaceholderW = 216, PlaceholderH = 72, PlaceholderInfoH = 96;

    private readonly Dictionary<string, PackMod> _placeholderMatches = new();

    /// <summary>Matches the status line has already pointed out, so it names each one once.</summary>
    private readonly HashSet<string> _announcedMatches = new();

    /// <summary>The pack's Minecraft version and loader tag ("neoforge"), for "is there a version?"
    /// checks. Null when the host didn't say, which hides the check.</summary>
    private string? _mcVersion, _loader;

    private readonly Button _placeholderSummary = new() { IsVisible = false, Padding = new Thickness(8, 5), MinHeight = 0, Margin = new Thickness(6, 0, 0, 0) };

    private IEnumerable<PlanNode> PlaceholderNodes =>
        _board?.Nodes.Where(n => n.Kind == PlanNodeKind.Placeholder) ?? Enumerable.Empty<PlanNode>();

    private static string StatusOf(PlanNode n) => PlanPlaceholderStatus.Normalize(n.Placeholder?.Status);

    private static string PlaceholderName(PlanNode n) => n.Title.Length > 0 ? n.Title : "Unnamed mod";

    // ── matching installed mods ─────────────────────────────────────────────────

    /// <summary>Finds which placeholders the pack now has the mod for. Runs before the cards are
    /// sized, since a match adds the prompt line.</summary>
    private void RefreshPlaceholderMatches()
    {
        _placeholderMatches.Clear();
        if (!PlaceholderNodes.Any()) return;
        var matcher = new PlanPlaceholderMatcher(_mods);
        foreach (var n in PlaceholderNodes)
            if (matcher.Find(n) is { } mod) _placeholderMatches[n.Id] = mod;
    }

    /// <summary>After the mods were reloaded: says so once when a placeholder's mod has turned up in
    /// the pack, pointing at the card's Replace.</summary>
    private void AnnouncePlaceholderMatches()
    {
        var fresh = _placeholderMatches.Where(kv => _announcedMatches.Add(kv.Key)).ToList();
        _announcedMatches.IntersectWith(_placeholderMatches.Keys);
        if (fresh.Count == 0) return;
        _status.Text = fresh.Count == 1
            ? $"{fresh[0].Value.DisplayName} is in the pack now - Replace on its placeholder swaps in the real card"
            : $"{fresh.Count} placeholders are in the pack now - use Replace on each, or the to-find list";
    }

    private (double w, double h) PlaceholderSize(PlanNode n, bool grid)
    {
        var h = _placeholderMatches.ContainsKey(n.Id) || n.Body.Length > 0 ? PlaceholderInfoH : PlaceholderH;
        n.H = h; // kept current for older launchers, which size a kind they don't know from W and H
        return (CardW(n, PlaceholderW, grid), h);
    }

    // ── the card ────────────────────────────────────────────────────────────────

    /// <summary>A placeholder: hollow (the board's own colour inside a dashed outline) where a mod
    /// card is solid, with a status pill where a mod card shows its version. Once the mod is in the
    /// pack a line offers to swap the real card in.</summary>
    private Border CreatePlaceholderCard(PlanNode node)
    {
        var ph = node.Placeholder;
        var status = StatusOf(node);
        var dropped = status == PlanPlaceholderStatus.Dropped;
        _placeholderMatches.TryGetValue(node.Id, out var match);

        var card = Card(9, "Surface1Brush", Brushes.Transparent, 1.4);
        ToolTip.SetTip(card, PlaceholderTooltip(node, match));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

        // The dashed outline, drawn over the card's own (transparent) border.
        var dashColor = ColorOf(node.Color, null) is SolidColorBrush custom ? custom.Color : Color.Parse("#8A94A6");
        var dash = new Rectangle
        {
            RadiusX = 8, RadiusY = 8, Stroke = new SolidColorBrush(dashColor), StrokeThickness = 1.4,
            StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 3.5, 2.5 },
            IsHitTestVisible = false, Margin = new Thickness(-0.7)
        };
        Grid.SetColumnSpan(dash, 2);
        grid.Children.Add(dash);

        grid.Children.Add(IconSlot(PlaceholderName(node)[..1].ToUpperInvariant(), ph?.IconUrl, "TextTertiaryBrush"));

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var title = Text(PlaceholderName(node), 13, dropped ? "TextTertiaryBrush" : "TextPrimaryBrush", FontWeight.SemiBold);
        if (dropped) title.TextDecorations = TextDecorations.Strikethrough;
        text.Children.Add(title);

        var statusRow = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        statusRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        statusRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        statusRow.Children.Add(StatusPill(node));
        var meta = Text(PlaceholderMeta(node), 11, "TextTertiaryBrush");
        meta.VerticalAlignment = VerticalAlignment.Center;
        meta.Margin = new Thickness(7, 0, 0, 0);
        Grid.SetColumn(meta, 1);
        statusRow.Children.Add(meta);
        text.Children.Add(statusRow);

        if (match is not null) text.Children.Add(MatchRow(node, match));
        else if (node.Body.Length > 0)
        {
            var body = Text(node.Body.Split('\n', 2)[0].Trim(), 11, "TextSecondaryBrush", italic: true);
            body.Margin = new Thickness(0, 4, 0, 0);
            text.Children.Add(body);
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        card.Child = grid;
        return card;
    }

    /// <summary>The status as a pill with its coloured dot. Clicking it opens the status list.</summary>
    private Control StatusPill(PlanNode node)
    {
        var status = StatusOf(node);
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new Ellipse
        {
            Width = 6, Height = 6, Margin = new Thickness(0, 1, 5, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = new SolidColorBrush(Color.Parse(PlanPlaceholderStatus.Hex(status)))
        });
        content.Children.Add(new TextBlock { Text = PlanPlaceholderStatus.Label(status) });
        var pill = new Border { Padding = new Thickness(7, 1, 8, 1), VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand), Child = content };
        pill.Classes.Add("pill");
        ToolTip.SetTip(pill, "Click to change the status");
        pill.PointerPressed += (_, e) => e.Handled = true; // its own press, so a click never starts dragging the card
        pill.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            SelectOnly(node.Id);
            var menu = new ContextMenu();
            AddStatusItems(menu.Items, node);
            Open(menu, pill);
        };
        return pill;
    }

    /// <summary>"In the pack: Sodium · Replace": the offer to turn the placeholder into the real card.</summary>
    private Control MatchRow(PlanNode node, PackMod mod)
    {
        var row = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        var label = Text("In the pack: " + mod.DisplayName, 11, "AccentTextBrush");
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        var replace = new Button { Content = "Replace", FontSize = 11, MinHeight = 0, MinWidth = 0, Padding = new Thickness(0), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        replace.Classes.Add("link");
        ToolTip.SetTip(replace, $"Turn this placeholder into {mod.DisplayName}'s card, keeping its spot and its links");
        replace.Click += (_, _) => ReplaceWith(node, mod);
        Grid.SetColumn(replace, 1);
        row.Children.Add(replace);
        return row;
    }

    /// <summary>The line beside the status: the last version check while it's still about this pack,
    /// else where the link goes, else nothing.</summary>
    private string PlaceholderMeta(PlanNode node)
    {
        var ph = node.Placeholder;
        if (_mcVersion is not null && ph?.CheckedFound is { } found
            && string.Equals(ph.CheckedFor, PlaceholderStores.Target(_mcVersion, _loader), StringComparison.OrdinalIgnoreCase))
            return found ? $"has {PlaceholderStores.TargetLabel(_mcVersion, _loader)}" : $"no {PlaceholderStores.TargetLabel(_mcVersion, _loader)} yet";
        if (SafeLaunch.IsWebUrl(ph?.Link, out var uri) && uri is not null)
            return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        return "";
    }

    private string PlaceholderTooltip(PlanNode node, PackMod? match)
    {
        var ph = node.Placeholder;
        var lines = new List<string> { $"{PlaceholderName(node)} - not in the pack yet  ·  {PlanPlaceholderStatus.Label(StatusOf(node))}" };
        if (ph?.Link is { Length: > 0 } link) lines.Add(link);
        if (_mcVersion is not null && ph?.CheckedFound is { } found
            && string.Equals(ph.CheckedFor, PlaceholderStores.Target(_mcVersion, _loader), StringComparison.OrdinalIgnoreCase))
            lines.Add(PlaceholderStores.Answer(found, _mcVersion, _loader, ph.CheckedAt));
        if (node.Body.Length > 0) lines.Add("\n" + node.Body);
        if (match is not null) lines.Add($"\n{match.DisplayName} is in the pack now: Replace swaps in its card.");
        lines.Add("\nDouble-click to edit  ·  click the status to change it  ·  right-click for more");
        return string.Join("\n", lines);
    }

    // ── menus ───────────────────────────────────────────────────────────────────

    private void ShowPlaceholderMenu(PlanNode node)
    {
        _placeholderMatches.TryGetValue(node.Id, out var match);
        var link = node.Placeholder?.Link;
        var menu = new ContextMenu();

        menu.Items.Add(Item("Edit placeholder...", () => _ = EditPlaceholderAsync(node)));
        var statusParent = new MenuItem { Header = "Status" };
        AddStatusItems(statusParent.Items, node);
        menu.Items.Add(statusParent);
        menu.Items.Add(Item("Open link", () => { if (!SafeLaunch.OpenUrl(link)) _status.Text = "That link can't be opened."; },
            SafeLaunch.IsWebUrl(link, out _)));
        if (_mcVersion is not null)
            menu.Items.Add(Item($"Is there a {PlaceholderStores.TargetLabel(_mcVersion, _loader)} version?",
                () => _ = CheckPlaceholderVersionAsync(node),
                PlaceholderStores.ProjectOf(node.ModKey, link) is not null));

        menu.Items.Add(new Separator());
        if (match is not null)
            menu.Items.Add(Item($"Replace with {match.DisplayName}", () => ReplaceWith(node, match)));
        menu.Items.Add(Item("Link to a mod in the pack...", () => _ = LinkPlaceholderToModAsync(node), _mods.Count > 0));

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Draw arrow from here", () => BeginPendingArrow(node)));
        menu.Items.Add(ColorMenu(node.Color, hex => { node.Color = hex; Commit(); Rebuild(); }));
        menu.Items.Add(Item("Duplicate", () => Duplicate(node)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Delete placeholder", () => RemoveNode(node)));
        if (_selected.Count > 1 && _selected.Contains(node.Id))
            menu.Items.Add(Item($"Delete all {_selected.Count} selected", () => _ = DeleteSelectedAsync()));
        Open(menu, _nodeEls.GetValueOrDefault(node.Id) ?? _viewport);
    }

    private void AddStatusItems(ItemCollection items, PlanNode node)
    {
        var current = StatusOf(node);
        foreach (var status in PlanPlaceholderStatus.All)
        {
            var captured = status;
            var item = Radio(PlanPlaceholderStatus.Label(status), status == current, () => SetPlaceholderStatus(node, captured));
            item.Icon = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Color.Parse(PlanPlaceholderStatus.Hex(status))) };
            items.Add(item);
        }
    }

    private void SetPlaceholderStatus(PlanNode node, string status)
    {
        (node.Placeholder ??= new PlanPlaceholder()).Status = status;
        Commit();
        Rebuild();
        _status.Text = $"{PlaceholderName(node)}: {PlanPlaceholderStatus.Label(status)}.";
    }

    // ── adding and editing ──────────────────────────────────────────────────────

    /// <summary>Asks for a placeholder's details and drops it at <paramref name="at"/> (the view centre
    /// from the toolbar, the click point from the board's menu, a section's next slot from its menu).</summary>
    private async Task AddPlaceholderAsync(Point at)
    {
        if (_board is null) return;
        var draft = await ModPlanPlaceholderCard.ShowAsync(new PlaceholderDraft(), true, _mcVersion, _loader);
        if (draft is null || _board is null) return;

        var h = draft.Note.Length > 0 ? PlaceholderInfoH : PlaceholderH;
        var (x, y) = ResolveNewCardPosition(at, PlaceholderW, h, out var sectionId);
        var node = new PlanNode
        {
            Kind = PlanNodeKind.Placeholder, X = x, Y = y, W = PlaceholderW, H = h, SectionId = sectionId,
            Placeholder = new PlanPlaceholder()
        };
        ApplyDraft(node, draft);
        _board.Nodes.Add(node);
        Commit();
        Rebuild();
        SelectOnly(node.Id);
        _announcedMatches.Add(node.Id);
        _status.Text = _placeholderMatches.TryGetValue(node.Id, out var mod)
            ? $"{mod.DisplayName} is already in the pack - Replace on the card swaps in its real card."
            : $"Added a placeholder for {PlaceholderName(node)}.";
    }

    private async Task EditPlaceholderAsync(PlanNode node)
    {
        var ph = node.Placeholder;
        var draft = await ModPlanPlaceholderCard.ShowAsync(new PlaceholderDraft
        {
            Name = node.Title, Status = StatusOf(node), Link = ph?.Link ?? "", Note = node.Body,
            ProjectKey = node.ModKey, IconUrl = ph?.IconUrl, ProjectName = node.ModKey is null ? null : node.Title,
            CheckedFor = ph?.CheckedFor, CheckedFound = ph?.CheckedFound, CheckedAt = ph?.CheckedAt
        }, false, _mcVersion, _loader);
        if (draft is null || _board?.Node(node.Id) is not { } live) return;
        ApplyDraft(live, draft);
        Commit();
        Rebuild();
    }

    private static void ApplyDraft(PlanNode node, PlaceholderDraft d)
    {
        var ph = node.Placeholder ??= new PlanPlaceholder();
        node.Title = d.Name.Trim();
        node.Body = d.Note.TrimEnd();
        node.ModKey = d.ProjectKey;
        ph.Status = PlanPlaceholderStatus.Normalize(d.Status);
        ph.Link = string.IsNullOrWhiteSpace(d.Link) ? null : d.Link.Trim();
        ph.IconUrl = d.ProjectKey is null ? null : d.IconUrl;
        ph.CheckedFor = d.CheckedFor;
        ph.CheckedFound = d.CheckedFound;
        ph.CheckedAt = d.CheckedAt;
    }

    /// <summary>The card menu's version check: one request to the store the placeholder points at. A
    /// yes moves an open placeholder to Found.</summary>
    private async Task CheckPlaceholderVersionAsync(PlanNode node)
    {
        if (_mcVersion is not { } mc || PlaceholderStores.ProjectOf(node.ModKey, node.Placeholder?.Link) is not { } target) return;
        var label = PlaceholderStores.TargetLabel(mc, _loader);
        _status.Text = $"Asking {(target.Source == ModSource.CurseForge ? "CurseForge" : "Modrinth")} about {PlaceholderName(node)}...";
        try
        {
            var found = await PlaceholderStores.HasVersionAsync(target.Source, target.IdOrSlug, mc, _loader);
            if (_board?.Node(node.Id) is not { } live) return;
            var ph = live.Placeholder ??= new PlanPlaceholder();
            ph.CheckedFor = PlaceholderStores.Target(mc, _loader);
            ph.CheckedFound = found;
            ph.CheckedAt = DateTimeOffset.Now;
            var marked = found && PlanPlaceholderStatus.IsOpen(ph.Status);
            if (marked) ph.Status = PlanPlaceholderStatus.Found;
            Commit();
            Rebuild();
            _status.Text = found
                ? $"{PlaceholderName(live)} has a {label} version{(marked ? " - marked it Found" : "")}."
                : $"No {label} version of {PlaceholderName(live)} yet.";
        }
        catch (Exception ex)
        {
            _status.Text = "Could not check: " + ex.Message;
        }
    }

    // ── turning into the real card ──────────────────────────────────────────────

    private void ReplaceWith(PlanNode node, PackMod mod)
    {
        if (_board?.Node(node.Id) is not { } live) return;
        var noteMoved = ReplacePlaceholder(live, mod);
        Commit();
        Rebuild();
        if (_board?.Nodes.FirstOrDefault(n => n.Kind == PlanNodeKind.Mod && n.ModKey is not null
                                                    && mod.CandidateKeys.Contains(n.ModKey, StringComparer.OrdinalIgnoreCase))?.Id is { } replacedId) SelectOnly(replacedId);
        if (noteMoved) _onModsChanged?.Invoke();
        _status.Text = $"Replaced the placeholder with {mod.DisplayName}" + (noteMoved ? " - its note is on the mod now." : ".");
    }

    /// <summary>Turns a placeholder into the mod's card in place: same id (so every link stays), spot,
    /// width, section and colour. When the board already has a card for that mod, that card takes over
    /// the placeholder's links instead and the placeholder goes. The note moves onto the mod's own note.
    /// Returns whether a note moved. The caller commits and rebuilds.</summary>
    private bool ReplacePlaceholder(PlanNode node, PackMod mod)
    {
        if (_board is null) return false;
        var note = node.Body.Trim();

        var existing = _board.Nodes.FirstOrDefault(n => n.Kind == PlanNodeKind.Mod && n.ModKey is not null
                                                        && mod.CandidateKeys.Contains(n.ModKey, StringComparer.OrdinalIgnoreCase));
        if (existing is not null)
        {
            foreach (var edge in _board.Edges.Where(e => e.FromId == node.Id || e.ToId == node.Id).ToList())
            {
                var from = edge.FromId == node.Id ? existing.Id : edge.FromId;
                var to = edge.ToId == node.Id ? existing.Id : edge.ToId;
                if (from == to || _board.Edges.Any(x => !ReferenceEquals(x, edge)
                        && ((x.FromId == from && x.ToId == to) || (x.FromId == to && x.ToId == from))))
                {
                    _board.Edges.Remove(edge);
                    continue;
                }
                edge.FromId = from;
                edge.ToId = to;
            }
            _board.Nodes.Remove(node);
            _selected.Remove(node.Id);
        }
        else
        {
            node.Kind = PlanNodeKind.Mod;
            node.ModKey = mod.Key;
            node.Placeholder = null;
            node.Title = "";
            node.Body = "";
            node.H = 0;
        }
        _placeholderMatches.Remove(node.Id);

        if (note.Length == 0) return false;
        if (mod.Note is { } had && had.Contains(note, StringComparison.Ordinal)) return false;
        mod.Meta.Note = mod.Note is { } old ? old + "\n\n" + note : note;
        App.State.ModInventory.SaveMeta(_packId, mod);
        return true;
    }

    /// <summary>"Link to a mod in the pack...": for when the names differ too much to match by
    /// themselves (a port renamed, a fork).</summary>
    private async Task LinkPlaceholderToModAsync(PlanNode node)
    {
        var pick = await ModPlanCards.PickModAsync(_mods, $"Which mod is {PlaceholderName(node)}?", "Link");
        if (pick is not null) ReplaceWith(node, pick);
    }

    // ── what's left: the toolbar's list ─────────────────────────────────────────

    /// <summary>The toolbar button that counts what is still to find, shown while the board has any
    /// placeholders. Refreshed on every rebuild.</summary>
    private void UpdatePlaceholderSummary()
    {
        var all = PlaceholderNodes.ToList();
        if (all.Count == 0)
        {
            _placeholderSummary.IsVisible = false;
            return;
        }
        var open = all.Count(n => PlanPlaceholderStatus.IsOpen(n.Placeholder?.Status));
        var inPack = _placeholderMatches.Count;
        _placeholderSummary.IsVisible = true;
        _placeholderSummary.Content = (open > 0 ? $"{open} to find" : "All found")
                                      + (inPack > 0 ? $"  ·  {inPack} in the pack" : "") + " ▾";
        ToolTip.SetTip(_placeholderSummary, $"{all.Count} placeholder{(all.Count == 1 ? "" : "s")} on this board: mods the pack doesn't have yet. "
                                            + $"{open} still need{(open == 1 ? "s" : "")} a port or a find."
                                            + (inPack > 0 ? $" {inPack} {(inPack == 1 ? "is" : "are")} in the pack now." : "")
                                            + "\nClick for the list, grouped by status.");
    }

    private void ShowPlaceholderSummaryMenu()
    {
        var all = PlaceholderNodes.OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
        if (all.Count == 0) return;
        var menu = new ContextMenu();

        var open = all.Count(n => PlanPlaceholderStatus.IsOpen(n.Placeholder?.Status));
        menu.Items.Add(new MenuItem { Header = $"{open} still to find  ·  {all.Count - open} settled", IsEnabled = false });
        menu.Items.Add(new Separator());

        foreach (var status in PlanPlaceholderStatus.All)
        {
            var these = all.Where(n => StatusOf(n) == status).ToList();
            if (these.Count == 0) continue;
            var parent = new MenuItem
            {
                Header = $"{PlanPlaceholderStatus.Label(status)}  ({these.Count})",
                Icon = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Color.Parse(PlanPlaceholderStatus.Hex(status))) }
            };
            parent.Items.Add(Item(these.Count == 1 ? "Select it" : $"Select all {these.Count}", () => SelectCards(these)));
            parent.Items.Add(new Separator());
            foreach (var n in these) { var captured = n; parent.Items.Add(Item(PlaceholderName(n), () => JumpToCard(captured))); }
            menu.Items.Add(parent);
        }

        var matched = all.Where(n => _placeholderMatches.ContainsKey(n.Id)).ToList();
        if (matched.Count > 0)
        {
            menu.Items.Add(new Separator());
            var parent = new MenuItem { Header = $"In the pack now  ({matched.Count})" };
            foreach (var n in matched)
            {
                var captured = n;
                var mod = _placeholderMatches[n.Id];
                parent.Items.Add(Item($"Replace {PlaceholderName(n)} with {mod.DisplayName}", () => ReplaceWith(captured, mod)));
            }
            menu.Items.Add(parent);
            if (matched.Count > 1)
                menu.Items.Add(Item($"Replace all {matched.Count} with their mods", () => ReplaceAllMatched(matched)));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy the list", () => _ = CopyPlaceholderListAsync(all)));
        menu.Items.Add(Item("Add placeholder...", () => _ = AddPlaceholderAsync(ViewCenter())));
        Open(menu, _placeholderSummary);
    }

    private void ReplaceAllMatched(IReadOnlyList<PlanNode> matched)
    {
        var pairs = matched.Where(n => _placeholderMatches.ContainsKey(n.Id)).Select(n => (n, _placeholderMatches[n.Id])).ToList();
        var notes = 0;
        foreach (var (node, mod) in pairs)
            if (ReplacePlaceholder(node, mod)) notes++;
        Commit(); // one undo step for the lot
        Rebuild();
        if (notes > 0) _onModsChanged?.Invoke();
        _status.Text = $"Replaced {pairs.Count} placeholders with their mods" + (notes > 0 ? $" ({notes} note(s) moved onto the mods)." : ".");
    }

    private void SelectCards(IEnumerable<PlanNode> nodes)
    {
        _selected.Clear();
        foreach (var n in nodes) _selected.Add(n.Id);
        ApplySelectionVisual();
        ReportSelection();
        _viewport.Focus();
    }

    /// <summary>Centres the board on a card at the current zoom and selects it.</summary>
    private void JumpToCard(PlanNode node)
    {
        if (!_rect.TryGetValue(node.Id, out var r)) return;
        _panX = _viewport.Bounds.Width / 2 - (r.X + r.Width / 2) * _zoom;
        _panY = _viewport.Bounds.Height / 2 - (r.Y + r.Height / 2) * _zoom;
        ApplyView(true);
        SelectOnly(node.Id);
        _viewport.Focus();
    }

    /// <summary>The list as plain text, grouped by status, with links.</summary>
    private async Task CopyPlaceholderListAsync(IReadOnlyList<PlanNode> all)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var status in PlanPlaceholderStatus.All)
        {
            var these = all.Where(n => StatusOf(n) == status).OrderBy(PlaceholderName, StringComparer.OrdinalIgnoreCase).ToList();
            if (these.Count == 0) continue;
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine($"{PlanPlaceholderStatus.Label(status)} ({these.Count})");
            foreach (var n in these)
                sb.AppendLine("- " + PlaceholderName(n) + (n.Placeholder?.Link is { Length: > 0 } link ? "  " + link : ""));
        }
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) { _status.Text = "Could not copy - no clipboard here."; return; }
            await clipboard.SetTextAsync(sb.ToString().TrimEnd());
            _status.Text = $"Copied {all.Count} placeholder(s) as a list.";
        }
        catch { _status.Text = "Could not copy - another app is holding the clipboard."; }
    }
}
