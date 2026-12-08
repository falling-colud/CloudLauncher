using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

// The cards and the links between them.
public sealed partial class ModPlanBoard
{
    private static IBrush? ColorOf(string? hex, IBrush? fallback) =>
        !string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var c) ? new SolidColorBrush(c) : fallback;

    private IBrush ColorOf(PlanNode node, IBrush fallback) => ColorOf(node.Color, fallback)!;

    private TextBlock Text(string text, double size, string brush, FontWeight? weight = null, bool italic = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
        t.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(brush));
        if (weight is { } w) t.FontWeight = w;
        if (italic) t.FontStyle = FontStyle.Italic;
        return t;
    }

    private TextBlock Glyph(string glyph, double size, string brush)
    {
        var t = new TextBlock { Text = glyph, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        t.Bind(TextBlock.FontFamilyProperty, this.GetResourceObservable("IconFont"));
        t.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(brush));
        return t;
    }

    private Border Card(double radius, string background, IBrush border, double thickness)
    {
        var card = new Border { CornerRadius = new CornerRadius(radius), BorderBrush = border, BorderThickness = new Thickness(thickness), Cursor = new Cursor(StandardCursorType.SizeAll) };
        card.Bind(Border.BackgroundProperty, this.GetResourceObservable(background));
        return card;
    }

    private void Register(PlanNode node, Control el, int z, Border? border = null)
    {
        var r = _rect[node.Id];
        el.Width = r.Width;
        el.Height = r.Height;
        Canvas.SetLeft(el, r.X);
        Canvas.SetTop(el, r.Y);
        el.ZIndex = z;
        _boardCanvas.Children.Add(el);
        _nodeEls[node.Id] = el;
        if (border is not null)
        {
            _borderEls[node.Id] = border;
            _baseBorder[node.Id] = border.BorderBrush ?? Brushes.Transparent;
            _baseThickness[node.Id] = border.BorderThickness.Left;
        }
    }

    private void AddCard(PlanNode node)
    {
        var card = node.Kind switch
        {
            PlanNodeKind.Mod => CreateModCard(node),
            PlanNodeKind.Group => CreateGroupCard(node),
            PlanNodeKind.Placeholder => CreatePlaceholderCard(node),
            _ => CreateNoteCard(node)
        };
        Register(node, card, 2, card);
    }

    // ── mod card ────────────────────────────────────────────────────────────────

    private Border IconSlot(string initial, string? iconUrl, string initialBrush)
    {
        var icon = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1),
            Margin = new Thickness(9, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true
        };
        icon.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface2Brush"));
        icon.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderBrush"));
        var inner = new Grid();
        var letter = Text(initial, 12, initialBrush, FontWeight.SemiBold);
        letter.HorizontalAlignment = HorizontalAlignment.Center;
        letter.VerticalAlignment = VerticalAlignment.Center;
        inner.Children.Add(letter);
        if (!string.IsNullOrWhiteSpace(iconUrl))
        {
            var image = new Image { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
            ModIconLoader.SetDecodeWidth(image, 30);
            ModIconLoader.SetUrl(image, iconUrl);
            inner.Children.Add(image);
        }
        icon.Child = inner;
        return icon;
    }

    private Border CreateModCard(PlanNode node)
    {
        var mod = Plans.ResolveMod(_packId, node, _mods);
        if (mod is null) return CreateMissingCard(node);

        var emphasized = PriorityPalette.IsEmphasized(mod.Priority);
        var border = emphasized ? new SolidColorBrush(ModLook.PriorityColor(mod.Priority)) : Res("BorderStrongBrush");
        var card = Card(9, "Surface3Brush", border, emphasized ? 2 : 1);
        card.Opacity = mod.Enabled ? 1.0 : 0.5;
        ToolTip.SetTip(card, mod.TooltipText);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        grid.Children.Add(IconSlot(mod.Initial, mod.IconUrl, "TextSecondaryBrush"));

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var titleRow = new Grid();
        titleRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        titleRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        var name = Text(mod.DisplayName, 13, "TextPrimaryBrush", FontWeight.SemiBold);
        name.VerticalAlignment = VerticalAlignment.Center;
        titleRow.Children.Add(name);
        var pills = new StackPanel { Orientation = Orientation.Horizontal };
        pills.Children.Add(new ModSizeMeter { Size = mod.ContentSize, Margin = new Thickness(7, 1, 0, 0) });
        foreach (var pill in FlagPills(mod)) pills.Children.Add(pill);
        Grid.SetColumn(pills, 1);
        titleRow.Children.Add(pills);
        text.Children.Add(titleRow);
        text.Children.Add(Text(mod.MetaLine + (mod.Enabled ? "" : "   ·   off"), 11, "TextSecondaryBrush"));

        if (mod.HasNote)
        {
            var noteRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
            var g = Glyph("", 10, "AccentTextBrush");
            g.Margin = new Thickness(0, 0, 5, 0);
            noteRow.Children.Add(g);
            noteRow.Children.Add(Text(mod.NotePreview, 11, "TextSecondaryBrush", italic: true));
            text.Children.Add(noteRow);
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        card.Child = grid;
        return card;
    }

    private Border CreateMissingCard(PlanNode node)
    {
        var card = Card(9, "Surface2Brush", Res("BorderBrush"), 1);
        card.Opacity = 0.75;
        ToolTip.SetTip(card, $"Not installed right now.\nKey: {node.ModKey}");
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        stack.Children.Add(Text(ShortKey(node.ModKey), 13, "TextSecondaryBrush", FontWeight.SemiBold));
        stack.Children.Add(Text("not installed", 11, "TextTertiaryBrush"));
        card.Child = stack;
        return card;
    }

    private static string ShortKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return "Unknown mod";
        var i = key.IndexOf(':');
        return i >= 0 && i < key.Length - 1 ? key[(i + 1)..] : key;
    }

    private IEnumerable<Border> FlagPills(PackMod mod)
    {
        var flags = new List<string>();
        if (mod.IsLibrary) flags.Add("LIB");
        if (mod.IsTesting) flags.Add("TEST");
        if (mod.Side == ModSide.Client) flags.Add("CLIENT");
        else if (mod.Side == ModSide.Server) flags.Add("SERVER");
        foreach (var f in flags.Take(2))
        {
            var pill = new Border { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = f } };
            pill.Classes.Add("pill");
            yield return pill;
        }
    }

    // ── group card ──────────────────────────────────────────────────────────────

    private Border CreateGroupCard(PlanNode node)
    {
        var members = ModPlanService.Resolve(node.Query, _mods);
        // An explicit card colour wins; otherwise a category card takes that category's colour.
        IBrush accent = node.Color is null && node.Query is { Property: PlanGroupProperty.Category } q
            ? ColorOf(App.State.ModMetadata.CategoryColor(_packId, q.Value), Res("AccentBrush"))!
            : ColorOf(node, Res("AccentBrush"));

        var card = Card(9, "Surface2Brush", accent, 1.4);
        ToolTip.SetTip(card, members.Count == 0
            ? "Nothing matches this yet - it fills in as you tag mods."
            : string.Join("\n", members.Select(m => m.DisplayName)));

        var stack = new StackPanel();
        var slack = node.Collapsed && _rect.TryGetValue(node.Id, out var box) ? box.Height - SizeOf(node, grid: false).h : 0;
        var header = new Grid { Margin = new Thickness(11, 9 + slack / 2, 8, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        var titles = new StackPanel();
        titles.Children.Add(Text(node.Title.Length > 0 ? node.Title : node.Query?.Title ?? "Group", 13, "TextPrimaryBrush", FontWeight.SemiBold));
        titles.Children.Add(Text($"{node.Query?.PropertyLabel ?? "Group"}  ·  {members.Count} mod{(members.Count == 1 ? "" : "s")}" + ContentSummary(members),
            10, "TextTertiaryBrush"));
        header.Children.Add(titles);

        var chevron = new Button { Content = node.Collapsed ? "" : "", FontSize = 10, MinWidth = 22, MinHeight = 22, Width = 22, Height = 22, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top };
        chevron.Classes.Add("icon");
        ToolTip.SetTip(chevron, node.Collapsed ? "Show members" : "Hide members");
        chevron.Click += (_, _) => { node.Collapsed = !node.Collapsed; Commit(); Rebuild(); };
        Grid.SetColumn(chevron, 1);
        header.Children.Add(chevron);
        stack.Children.Add(header);

        var rule = new Border { Height = 2, Margin = new Thickness(11, 7, 11, 0), CornerRadius = new CornerRadius(1), Background = accent, Opacity = 0.7 };
        stack.Children.Add(rule);

        if (!node.Collapsed)
        {
            var list = new StackPanel { Margin = new Thickness(9, 5, 9, 0) };
            if (members.Count == 0)
            {
                var none = Text("nothing matches yet", 11, "TextTertiaryBrush", italic: true);
                none.Height = GroupRowH;
                none.Margin = new Thickness(2, 0, 0, 0);
                list.Children.Add(none);
            }
            else
            {
                var shown = GroupRowsShown(node, members.Count);
                foreach (var m in members.Take(shown)) list.Children.Add(MemberRow(m));
                if (members.Count > GroupMaxRows) list.Children.Add(ExpandToggleRow(node, members.Count - shown));
            }
            stack.Children.Add(list);
        }
        card.Child = stack;
        return card;
    }

    private static string ContentSummary(IReadOnlyList<PackMod> members)
    {
        var large = members.Count(m => m.ContentSize == 3);
        var medium = members.Count(m => m.ContentSize == 2);
        var small = members.Count(m => m.ContentSize == 1);
        if (large + medium + small == 0) return "";
        var parts = new List<string>(3);
        if (large > 0) parts.Add($"{large}L");
        if (medium > 0) parts.Add($"{medium}M");
        if (small > 0) parts.Add($"{small}S");
        return "  ·  " + string.Join(" ", parts);
    }

    private Control ExpandToggleRow(PlanNode node, int hidden)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var chev = Glyph(node.Expanded ? "" : "", 9, "AccentTextBrush");
        chev.Margin = new Thickness(0, 1, 6, 0);
        content.Children.Add(chev);
        var label = Text(node.Expanded ? "Show less" : $"{hidden} more", 11, "AccentTextBrush");
        label.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(label);
        var row = new Border { Height = GroupRowH, Background = Brushes.Transparent, Margin = new Thickness(2, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = content, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(row, node.Expanded ? "Collapse back to the first few" : "Show every mod in this group");
        row.PointerPressed += (_, e) => e.Handled = true;
        row.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            node.Expanded = !node.Expanded;
            Commit();
            Rebuild();
        };
        return row;
    }

    private Control MemberRow(PackMod mod)
    {
        var row = new Grid { Height = GroupRowH, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        var dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(2, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        if (PriorityPalette.IsEmphasized(mod.Priority)) dot.Fill = new SolidColorBrush(ModLook.PriorityColor(mod.Priority));
        else dot.Bind(Shape.FillProperty, this.GetResourceObservable("TextTertiaryBrush"));
        row.Children.Add(dot);

        var name = Text(mod.DisplayName, 11.5, mod.Enabled ? "TextSecondaryBrush" : "TextTertiaryBrush");
        name.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 1);
        row.Children.Add(name);

        var markers = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        markers.Children.Add(new ModSizeMeter { Size = mod.ContentSize, Margin = new Thickness(6, 0, 0, 0) });
        if (mod.HasNote)
        {
            var g = Glyph("", 9, "AccentTextBrush");
            g.Margin = new Thickness(5, 0, 2, 0);
            markers.Children.Add(g);
        }
        Grid.SetColumn(markers, 2);
        row.Children.Add(markers);

        ToolTip.SetTip(row, mod.TooltipText);
        // Members are clickable: the group card doubles as a working list. A click that moved the card opens nothing.
        row.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && !_dragMoved) _onOpenMod?.Invoke(mod);
            else if (e.InitialPressMouseButton == MouseButton.Right) { e.Handled = true; ShowModOptions(mod, row); }
        };
        return row;
    }

    // ── note card ───────────────────────────────────────────────────────────────

    private Border CreateNoteCard(PlanNode node)
    {
        var accent = ColorOf(node, Res("BorderStrongBrush"));
        var card = Card(9, "Surface2Brush", accent, 1.4);
        ToolTip.SetTip(card, "Double-click to edit  ·  right-click to add a checkbox, progress bar or tasks");

        var w = _rect.TryGetValue(node.Id, out var rect) ? rect.Width : NoteW;
        var titleOnly = NoteShowsTitleOnly(node, w);
        var hasBody = node.Body.Length > 0;
        var checkbox = node.Tracker == PlanNoteTracker.Checkbox;
        var ticked = checkbox && node.Done;
        var hasTasks = node.Tasks is { Count: > 0 };
        var cornerRoom = NoteCornerControls(node) * NoteCornerW;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        root.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        root.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        var stack = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
        var headline = titleOnly ? NoteHeadline(node) : node.Title;
        if (headline.Length > 0)
        {
            var titled = node.Title.Length > 0;
            var t = Text(headline, titled ? 13.5 : 12, ticked || !titled ? "TextSecondaryBrush" : "TextPrimaryBrush",
                titled ? FontWeight.SemiBold : FontWeight.Normal);
            if (ticked) t.TextDecorations = TextDecorations.Strikethrough;
            t.TextWrapping = titled ? TextWrapping.Wrap : TextWrapping.NoWrap;
            t.Margin = new Thickness(0, 0, titleOnly ? Math.Max(cornerRoom, NoteGripRoom) : cornerRoom, titleOnly ? 0 : 5);
            stack.Children.Add(t);
        }
        if (!titleOnly && (hasBody || (!hasTasks && node.Tracker == PlanNoteTracker.None)))
        {
            // Whole lines only: the space under the title is cut to a number of lines.
            var bodyRoom = node.Title.Length > 0
                ? NoteTextH(node, w) - NoteTitleOnlyH(node, w) - 5
                : NoteTextH(node, w) - 20;
            var lines = Math.Max(1, (int)Math.Floor(bodyRoom / NoteBodyLineH));
            var body = Text(hasBody ? node.Body : "Double-click to write...", 12, hasBody ? "TextSecondaryBrush" : "TextTertiaryBrush", italic: !hasBody);
            body.TextWrapping = TextWrapping.Wrap;
            body.LineHeight = NoteBodyLineH;
            body.MaxLines = lines;
            body.Margin = new Thickness(0, 0, node.Title.Length > 0 ? 0 : cornerRoom, 0);
            stack.Children.Add(body);
        }
        root.Children.Add(new Border { ClipToBounds = true, IsHitTestVisible = false, Child = stack });

        if (node.Tracker == PlanNoteTracker.Progress)
        {
            var bar = NoteProgressRow(node);
            Grid.SetRow(bar, 1);
            root.Children.Add(bar);
        }
        if (hasTasks)
        {
            var tasks = NoteTasksSection(node);
            Grid.SetRow(tasks, 2);
            root.Children.Add(tasks);
        }

        if (hasBody || checkbox)
        {
            var corner = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 8, 0) };
            if (hasBody) corner.Children.Add(NoteFoldButton(node, titleOnly));
            if (checkbox)
            {
                var box = TickBox(node.Done, 16, () => { node.Done = !node.Done; Commit(); Rebuild(); },
                    node.Done ? "Done - click to untick" : "Tick when this is done");
                box.Margin = new Thickness(5, 3, 1, 0);
                corner.Children.Add(box);
            }
            Grid.SetRowSpan(corner, 3);
            root.Children.Add(corner);
        }
        root.Children.Add(ResizeGrip());
        card.Child = root;
        return card;
    }

    private Control ResizeGrip()
    {
        var grip = new Border { Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 3, 3), IsHitTestVisible = false };
        var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 11,3 L 3,11 M 11,7 L 7,11"), StrokeThickness = 1.2, StrokeLineCap = PenLineCap.Round };
        path.Bind(Shape.StrokeProperty, this.GetResourceObservable("TextTertiaryBrush"));
        grip.Child = path;
        return grip;
    }

    private Control NoteFoldButton(PlanNode node, bool titleOnly)
    {
        var folded = node.Collapsed || titleOnly;
        var b = new Button { Content = folded ? "" : "", FontSize = 10, Width = 22, Height = 22, MinWidth = 22, MinHeight = 22, Padding = new Thickness(0) };
        b.Classes.Add("icon");
        ToolTip.SetTip(b, folded ? "Show the description" : "Fold the description away");
        b.Click += (_, _) =>
        {
            // Unfolding also undoes a resize that squeezed the description out.
            if (folded) { node.Collapsed = false; if (titleOnly) node.H = 0; }
            else node.Collapsed = true;
            Commit();
            Rebuild();
        };
        return b;
    }

    private Control TickBox(bool done, double size, Action toggle, string tip)
    {
        var box = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.4), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        box.Bind(Border.BorderBrushProperty, this.GetResourceObservable(done ? "SuccessBrush" : "BorderStrongBrush"));
        if (done)
        {
            box.Bind(Border.BackgroundProperty, this.GetResourceObservable("SuccessBrush"));
            var g = new TextBlock { Text = "", FontSize = size - 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Black };
            g.Bind(TextBlock.FontFamilyProperty, this.GetResourceObservable("IconFont"));
            box.Child = g;
        }
        ToolTip.SetTip(box, tip);
        box.PointerPressed += (_, e) => e.Handled = true;
        box.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) { e.Handled = true; toggle(); } };
        return box;
    }

    private Control NoteProgressRow(PlanNode node)
    {
        var pct = Math.Clamp(node.Progress, 0, 100);
        var row = new Grid { Height = NoteProgressH, Margin = new Thickness(12, 0, 12, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        track.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface3Brush"));
        var fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
        fill.Bind(Border.BackgroundProperty, this.GetResourceObservable("AccentBrush"));
        track.Child = fill;
        var label = Text($"{pct}%", 10.5, "TextSecondaryBrush");
        label.Margin = new Thickness(8, 0, 0, 0);
        label.VerticalAlignment = VerticalAlignment.Center;

        void Show()
        {
            var p = Math.Clamp(node.Progress, 0, 100);
            fill.Width = Math.Max(p == 0 ? 0 : 6, track.Bounds.Width * p / 100.0);
            label.Text = $"{p}%";
        }
        track.SizeChanged += (_, _) => Show();

        // A tall hit strip around the thin bar: click or drag to set the progress, in steps of 5.
        var hit = new Grid { Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(hit, "Click or drag to set the progress");
        hit.Children.Add(track);
        int ValueAt(PointerEventArgs e) =>
            (int)Math.Round(Math.Clamp(e.GetPosition(track).X / Math.Max(1, track.Bounds.Width), 0, 1) * 20) * 5;
        var dragging = false;
        hit.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(hit).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            dragging = true;
            e.Pointer.Capture(hit);
            node.Progress = ValueAt(e);
            Show();
        };
        hit.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            node.Progress = ValueAt(e);
            Show();
        };
        hit.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            e.Handled = true;
            dragging = false;
            e.Pointer.Capture(null);
            Commit(); // one undo step for the whole drag
        };
        row.Children.Add(hit);
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        return row;
    }

    private Control NoteTasksSection(PlanNode node)
    {
        var tasks = node.Tasks!;
        var done = tasks.Count(t => t.Done);
        var panel = new StackPanel { Margin = new Thickness(12, 0, 12, NoteTasksPad) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Height = NoteTasksHeaderH, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        var chev = Glyph(node.TasksCollapsed ? "" : "", 9, "TextTertiaryBrush");
        chev.Margin = new Thickness(0, 0, 6, 0);
        head.Children.Add(chev);
        var label = Text($"Tasks  ·  {done}/{tasks.Count}", 11, "TextSecondaryBrush", FontWeight.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(label);
        head.PointerPressed += (_, e) => e.Handled = true;
        head.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            node.TasksCollapsed = !node.TasksCollapsed;
            Commit();
            Rebuild();
        };
        panel.Children.Add(head);
        if (!node.TasksCollapsed)
        {
            foreach (var task in tasks) panel.Children.Add(TaskRow(node, task));
            var add = new Border { Height = NoteAddTaskRowH, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left, Cursor = new Cursor(StandardCursorType.Hand) };
            add.Child = Text("+ Add task", 11, "AccentTextBrush");
            ((TextBlock)add.Child).VerticalAlignment = VerticalAlignment.Center;
            add.PointerPressed += (_, e) => e.Handled = true;
            add.PointerReleased += async (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                e.Handled = true;
                var text = await InstanceTabsUi.PromptAsync("Add task", "Task", "", "Add");
                if (string.IsNullOrWhiteSpace(text)) return;
                node.Tasks!.Add(new PlanTask { Text = text.Trim() });
                Commit();
                Rebuild();
            };
            panel.Children.Add(add);
        }
        return panel;
    }

    private Control TaskRow(PlanNode node, PlanTask task)
    {
        var row = new Grid { Height = NoteTaskRowH, Background = Brushes.Transparent };
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        var box = TickBox(task.Done, 14, () => { task.Done = !task.Done; Commit(); Rebuild(); }, task.Done ? "Done - click to untick" : "Tick when this is done");
        box.VerticalAlignment = VerticalAlignment.Center;
        box.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(box);
        var t = Text(task.Text, 11.5, task.Done ? "TextTertiaryBrush" : "TextSecondaryBrush");
        t.VerticalAlignment = VerticalAlignment.Center;
        if (task.Done) t.TextDecorations = TextDecorations.Strikethrough;
        Grid.SetColumn(t, 1);
        row.Children.Add(t);
        ToolTip.SetTip(row, "Double-click to rename  ·  right-click for more");
        row.PointerPressed += (_, e) =>
        {
            if (e.ClickCount != 2 || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            _ = RenameTaskAsync(task);
        };
        row.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Right) return;
            e.Handled = true;
            ShowTaskMenu(node, task, row);
        };
        return row;
    }

    // ── section ─────────────────────────────────────────────────────────────────

    private void AddSection(PlanNode node)
    {
        var accent = ColorOf(node, Res("BorderStrongBrush"));
        // Darker than the canvas so a section reads as a recessed well you drop things into.
        var box = Card(12, "Surface0Brush", accent, 1.4);
        box.Opacity = SectionRestOpacity;
        box.Cursor = new Cursor(StandardCursorType.Arrow);

        var root = new Grid();
        root.Children.Add(box);
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Height = SectionHeaderH, Margin = new Thickness(SectionPad, 0, 14, 0) };
        var title = new TextBlock { Text = node.Title.Length > 0 ? node.Title : "Section", FontWeight = FontWeight.SemiBold, FontSize = 12.5, Foreground = accent, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        titleRow.Children.Add(title);
        var count = Text("", 10.5, "TextTertiaryBrush");
        count.VerticalAlignment = VerticalAlignment.Center;
        count.Margin = new Thickness(9, 1, 0, 0);
        titleRow.Children.Add(count);
        _sectionCounts[node.Id] = count;
        ToolTip.SetTip(titleRow, "Drag to move the section and every card sitting on it");
        titleRow.Background = Brushes.Transparent;
        root.Children.Add(titleRow);
        root.Children.Add(ResizeGrip());
        Register(node, root, -2, box);
    }

    // ── links ───────────────────────────────────────────────────────────────────

    private static readonly IBrush EdgeBrush = new SolidColorBrush(Color.FromArgb(170, 0x6B, 0x76, 0x88));
    private static readonly IBrush ArrowBrush = new SolidColorBrush(Color.FromArgb(230, 0x93, 0x9E, 0xB2));

    private readonly List<(PlanEdge Edge, Point[] Samples)> _linkHits = new();

    private static Point Centre(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    private static Point BorderPoint(Rect r, Point toward)
    {
        var c = Centre(r);
        double dx = toward.X - c.X, dy = toward.Y - c.Y;
        if (dx == 0 && dy == 0) return c;
        var tx = dx != 0 ? (r.Width / 2 + 3) / Math.Abs(dx) : double.MaxValue;
        var ty = dy != 0 ? (r.Height / 2 + 3) / Math.Abs(dy) : double.MaxValue;
        var t = Math.Min(tx, ty);
        return new Point(c.X + dx * t, c.Y + dy * t);
    }

    /// <summary>A fixed spot on a card's outline, a few pixels outside it, and the way out of it.</summary>
    private static (Point Point, double Nx, double Ny) AnchorOnCard(Rect r, PlanAnchor a)
    {
        var qx = r.X + Math.Clamp(a.X, 0, 1) * r.Width;
        var qy = r.Y + Math.Clamp(a.Y, 0, 1) * r.Height;
        double left = qx - r.Left, right = r.Right - qx, top = qy - r.Top, bottom = r.Bottom - qy;
        var side = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
        double nx = 0, ny = 0;
        if (side == left) nx = -1; else if (side == right) nx = 1; else if (side == top) ny = -1; else ny = 1;
        if (nx != 0) qx = nx < 0 ? r.Left : r.Right; else qy = ny < 0 ? r.Top : r.Bottom;
        return (new Point(qx + nx * 3, qy + ny * 3), nx, ny);
    }

    private readonly record struct LinkShape(bool Cubic, Point Start, Point C1, Point C2, Point End, double Tx, double Ty, Point Mid)
    {
        public StreamGeometry Geometry()
        {
            var g = new StreamGeometry();
            using var ctx = g.Open();
            ctx.BeginFigure(Start, false);
            if (Cubic) ctx.CubicBezierTo(C1, C2, End); else ctx.QuadraticBezierTo(C1, End);
            ctx.EndFigure(false);
            return g;
        }

        public Point At(double t)
        {
            var u = 1 - t;
            return Cubic
                ? new Point(u * u * u * Start.X + 3 * u * u * t * C1.X + 3 * u * t * t * C2.X + t * t * t * End.X,
                            u * u * u * Start.Y + 3 * u * u * t * C1.Y + 3 * u * t * t * C2.Y + t * t * t * End.Y)
                : new Point(u * u * Start.X + 2 * u * t * C1.X + t * t * End.X, u * u * Start.Y + 2 * u * t * C1.Y + t * t * End.Y);
        }
    }

    /// <summary>The curve an arrow follows: with both ends automatic a gentle single bend; a pinned end
    /// leaves or meets its card square to that side of the outline.</summary>
    private static LinkShape EdgeShape(Point start, (double X, double Y)? startNormal, Point end, (double X, double Y)? endNormal)
    {
        double dx = end.X - start.X, dy = end.Y - start.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        double tx, ty;
        Point mid;
        LinkShape shape;
        if (startNormal is null && endNormal is null)
        {
            double px = -dy, py = dx;
            var pl = Math.Sqrt(px * px + py * py);
            if (pl > 0) { px /= pl; py /= pl; }
            var offset = len < 110 ? 0 : Math.Min(38, len * 0.13);
            var ctrl = new Point((start.X + end.X) / 2 + px * offset, (start.Y + end.Y) / 2 + py * offset);
            tx = offset == 0 ? dx : end.X - ctrl.X;
            ty = offset == 0 ? dy : end.Y - ctrl.Y;
            mid = new Point(0.25 * start.X + 0.5 * ctrl.X + 0.25 * end.X, 0.25 * start.Y + 0.5 * ctrl.Y + 0.25 * end.Y);
            shape = new LinkShape(false, start, ctrl, ctrl, end, 0, 0, mid);
        }
        else
        {
            var reach = Math.Clamp(len * 0.4, 24, 120);
            var c1 = startNormal is { } n1 ? new Point(start.X + n1.X * reach, start.Y + n1.Y * reach) : new Point(start.X + dx / 3, start.Y + dy / 3);
            var c2 = endNormal is { } n2 ? new Point(end.X + n2.X * reach, end.Y + n2.Y * reach) : new Point(end.X - dx / 3, end.Y - dy / 3);
            tx = end.X - c2.X;
            ty = end.Y - c2.Y;
            mid = new Point(0.125 * start.X + 0.375 * (c1.X + c2.X) + 0.125 * end.X, 0.125 * start.Y + 0.375 * (c1.Y + c2.Y) + 0.125 * end.Y);
            shape = new LinkShape(true, start, c1, c2, end, 0, 0, mid);
        }
        var tl = Math.Sqrt(tx * tx + ty * ty);
        if (tl < 0.001) { tx = dx; ty = dy; tl = len; }
        if (tl > 0) { tx /= tl; ty /= tl; }
        return shape with { Tx = tx, Ty = ty };
    }

    private void RedrawEdges()
    {
        foreach (var el in _chipEls) _boardCanvas.Children.Remove(el);
        _chipEls.Clear();
        _linkHits.Clear();
        var items = new List<(Geometry, IBrush?, IPen?)>();
        if (_board is not null)
            foreach (var edge in _board.Edges.ToList()) AddEdge(edge, items);
        _edgeLayer.SetItems(items);
    }

    private void AddEdge(PlanEdge edge, List<(Geometry, IBrush?, IPen?)> items)
    {
        if (_board is null) return;
        if (!_rect.TryGetValue(edge.FromId, out var from) || !_rect.TryGetValue(edge.ToId, out var to))
        {
            // An endpoint card was deleted: drop the dangling link.
            _board.Edges.Remove(edge);
            Commit();
            return;
        }
        (Point Point, double Nx, double Ny)? pa = edge.FromAnchor is { } fa ? AnchorOnCard(from, fa) : null;
        (Point Point, double Nx, double Ny)? pb = edge.ToAnchor is { } ta ? AnchorOnCard(to, ta) : null;
        var start = pa?.Point ?? BorderPoint(from, pb?.Point ?? Centre(to));
        var end = pb?.Point ?? BorderPoint(to, pa?.Point ?? Centre(from));
        var len = Math.Sqrt((end.X - start.X) * (end.X - start.X) + (end.Y - start.Y) * (end.Y - start.Y));
        if (len < 2) return;

        var stroke = ColorOf(edge.Color, EdgeBrush)!;
        var shape = EdgeShape(start, pa is { } a ? (a.Nx, a.Ny) : null, end, pb is { } b ? (b.Nx, b.Ny) : null);
        var dashed = edge.Style == PlanEdgeStyle.Dashed;
        var pen = new Pen(stroke, 1.8, dashed ? new DashStyle(new double[] { 5, 4 }, 0) : null);
        items.Add((shape.Geometry(), null, pen));
        _linkHits.Add((edge, Enumerable.Range(0, 25).Select(i => shape.At(i / 24.0)).ToArray()));

        if (edge.Style == PlanEdgeStyle.Arrow)
        {
            var arrowLen = Math.Clamp(len * 0.3, 5, 10);
            var arrowW = arrowLen * 0.52;
            double bx = end.X - shape.Tx * arrowLen, by = end.Y - shape.Ty * arrowLen;
            double apx = -shape.Ty, apy = shape.Tx;
            var head = new StreamGeometry();
            using (var ctx = head.Open())
            {
                ctx.BeginFigure(end, true);
                ctx.LineTo(new Point(bx + apx * arrowW, by + apy * arrowW));
                ctx.LineTo(new Point(bx - apx * arrowW, by - apy * arrowW));
                ctx.EndFigure(true);
            }
            items.Add((head, edge.Color is null ? ArrowBrush : stroke, null));
        }

        if (!string.IsNullOrWhiteSpace(edge.Label))
        {
            var chip = new Border { BorderBrush = stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2), IsHitTestVisible = false };
            chip.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface3Brush"));
            var label = Text(edge.Label!, 10.5, "TextSecondaryBrush");
            label.MaxWidth = 150;
            chip.Child = label;
            chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(chip, shape.Mid.X - chip.DesiredSize.Width / 2);
            Canvas.SetTop(chip, shape.Mid.Y - chip.DesiredSize.Height / 2);
            chip.ZIndex = 1;
            _boardCanvas.Children.Add(chip);
            _chipEls.Add(chip);
        }
    }

    // ── selection ───────────────────────────────────────────────────────────────

    private void ApplySelectionVisual()
    {
        foreach (var (id, border) in _borderEls)
        {
            var on = _selected.Contains(id);
            border.BorderBrush = on ? Res("AccentBrush") : _baseBorder[id];
            border.BorderThickness = new Thickness(on ? Math.Max(2, _baseThickness[id]) : _baseThickness[id]);
        }
    }

    private List<PlanNode> SelectedNodes() =>
        _board is null ? new() : _board.Nodes.Where(n => _selected.Contains(n.Id)).ToList();

    private void SelectOnly(string id)
    {
        _selected.Clear();
        _selected.Add(id);
        ApplySelectionVisual();
    }

    private void ClearSelection()
    {
        if (_selected.Count == 0) return;
        _selected.Clear();
        ApplySelectionVisual();
    }

}
