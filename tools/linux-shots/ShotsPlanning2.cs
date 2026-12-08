using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenario "plan-tools": the planning board's second round at 1280 px: the toolbar, the Select
/// tool (lasso, move, recolour), arrows dragged from an outline and from the edge dot, a progress bar set
/// by click, task moves, an inline note edit, the mod note popup and a board dragged in the rail.</summary>
public static partial class ShotsPlanning
{
    private static T Get<T>(object o, string field) =>
        (T)o.GetType().GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(o)!;

    private static object? Call(object o, string method, params object?[] args) =>
        o.GetType().GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(o, args);

    private static Point ToShell(ModPlanBoard board, double x, double y)
    {
        var vp = Get<Border>(board, "_viewport");
        var p = new Point(Get<double>(board, "_panX") + x * Get<double>(board, "_zoom"), Get<double>(board, "_panY") + y * Get<double>(board, "_zoom"));
        return vp.TranslatePoint(p, Shell) ?? default;
    }

    private static void Drag(Point from, Point to, int steps = 12)
    {
        Shell.MouseDown(from, Avalonia.Input.MouseButton.Left);
        Pump(30);
        for (var i = 1; i <= steps; i++)
        {
            Shell.MouseMove(new Point(from.X + (to.X - from.X) * i / steps, from.Y + (to.Y - from.Y) * i / steps));
            Pump(16);
        }
        Shell.MouseUp(to, Avalonia.Input.MouseButton.Left);
        Pump(250);
    }

    private static void PlanTools()
    {
        var pack = Await(App.State.Api.GetPackAsync(Hearthstone), 8000)
            ?? throw new InvalidOperationException("The fake server has no instance " + Hearthstone);
        SeedJars(pack.Id);
        SeedBoard(pack.Id);
        var plans = App.State.ModPlans;
        var seeded = plans.CurrentBoard(pack.Id);
        plans.AddBoard(pack.Id, "Late game");
        plans.AddBoard(pack.Id, "Server notes");
        plans.SetCurrentBoard(pack.Id, seeded);

        var page = new ModManagementPage(pack);
        Shell.Navigate(page, clearHistory: true);
        Pump(3500);
        if (page.FindControl<TabControl>("Tabs") is { } tabs) { tabs.SelectedIndex = 3; Pump(3000); }
        var board = Find<ModPlanBoard>(page).FirstOrDefault();
        if (board is null) { Log("FAIL no planning board in the page"); return; }
        Click(board, "Fit");
        Pump(600);
        Shoot("plan-toolbar");

        // Buttons in the toolbar must not overlap one another.
        var buttons = board.GetLogicalDescendants().OfType<Control>()
            .Where(c => c is Button or CheckBox && c.IsVisible && c.Bounds.Width > 0 && c.TranslatePoint(default, board)?.Y < 60)
            .Select(c => (c, r: new Rect(c.TranslatePoint(default, board) ?? default, c.Bounds.Size))).ToList();
        var overlaps = 0;
        for (var i = 0; i < buttons.Count; i++)
            for (var j = i + 1; j < buttons.Count; j++)
                if (buttons[i].r.Intersects(buttons[j].r) && !buttons[i].r.Contains(buttons[j].r) && !buttons[j].r.Contains(buttons[i].r)) overlaps++;
        Log(overlaps == 0 ? $"ok toolbar: {buttons.Count} controls, no overlap" : $"FAIL toolbar: {overlaps} overlapping pairs");

        // Arrows: from m2's outline (pinned), and from m1's edge dot.
        var b = plans.CurrentBoard(pack.Id);
        var edges0 = b.Edges.Count;
        var p1 = ToShell(board, 396, 384);
        Drag(ToShell(board, 132, 214), p1);
        Log(b.Edges.Count == edges0 + 1 && b.Edges[^1].FromAnchor is not null ? "ok outline drag made a pinned arrow" : "FAIL outline drag: edges " + b.Edges.Count);
        var m1r = Get<Dictionary<string, Rect>>(board, "_rect")["m1"];
        Drag(ToShell(board, m1r.Right, m1r.Y + m1r.Height / 2), p1);
        Log(b.Edges.Count == edges0 + 2 && b.Edges[^1].FromAnchor is null ? "ok edge dot drag made an arrow" : "FAIL dot drag: edges " + b.Edges.Count);
        Shoot("plan-links");

        // Progress bar: click at about 80% of n2's bar.
        var hit = board.GetLogicalDescendants().OfType<Grid>().FirstOrDefault(g => ToolTip.GetTip(g) as string == "Click or drag to set the progress");
        if (hit is not null)
        {
            var o = hit.TranslatePoint(default, Shell) ?? default;
            var probe = hit.TranslatePoint(new Point(hit.Bounds.Width * 0.8, hit.Bounds.Height / 2), Shell) ?? default;
            Log("progress hit strip at " + probe + " size " + hit.Bounds.Size + ", top visual " + Avalonia.VisualTree.VisualExtensions.GetVisualAt(Shell, probe)?.GetType().Name + ", inside hit: " + (Avalonia.VisualTree.VisualExtensions.GetVisualAt(Shell, probe) is Avalonia.Visual vv && (vv == hit || vv.GetVisualAncestors().Contains(hit))) + ", n2 progress before " + b.Nodes.First(n => n.Id == "n2").Progress);
            Drag(probe, probe, 1);
            var n2 = b.Nodes.First(n => n.Id == "n2");
            Log(n2.Progress is >= 70 and <= 90 ? $"ok progress set to {n2.Progress}" : "FAIL progress " + n2.Progress);
        }
        else Log("FAIL no progress bar found");

        // Tasks: move the second task up, then a rename through the card.
        var n2b = b.Nodes.First(n => n.Id == "n2");
        Call(board, "MoveTask", n2b, n2b.Tasks![1], -1);
        Log(n2b.Tasks![0].Text == "Test the server" ? "ok task moved up" : "FAIL task order " + n2b.Tasks[0].Text);

        // Inline note edit.
        Call(board, "BeginEditNote", b.Nodes.First(n => n.Id == "n1"));
        Pump(600);
        Shoot("plan-note-inline");
        Log(board.GetLogicalDescendants().OfType<TextBox>().Any() ? "ok note edit is inline" : "FAIL no text box on the note");
        Call(board, "Rebuild"); Pump(500);
        Call(board, "OnCardDoubleClick", b.Nodes.First(n => n.Id == "m1"));
        Pump(700);
        Shoot("plan-mod-note");
        (typeof(ModPlanBoard).Assembly.GetType("CloudLauncher.Views.ModPlanNotePopup")!.GetField("_open", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null) as Avalonia.Controls.Flyout)?.Hide();
        Pump(400);
        Pump(300);

        // Select tool.
        Click(board, "Draw");
        Pump(400);
        Click(board, "Select");
        Pump(300);
        Log("ink tool: " + Get<object>(board, "_inkTool") + ", draw mode " + Get<bool>(board, "_drawMode"));
        var strokes = b.Strokes!.Count;
        var loop = new[] { (585.0, 235.0), (935, 235), (935, 415), (585, 415), (585, 235) };
        Shell.MouseDown(ToShell(board, loop[0].Item1, loop[0].Item2), Avalonia.Input.MouseButton.Left);
        Pump(30);
        Log("gesture after down: " + (Get<object?>(board, "_inkGesture")?.ToString() ?? "none") + " at " + ToShell(board, loop[0].Item1, loop[0].Item2));
        foreach (var (x, y) in loop.Skip(1))
        {
            var target = ToShell(board, x, y);
            Shell.MouseMove(target);
            Pump(20);
        }
        Log("gesture before up: " + (Get<object?>(board, "_inkGesture")?.ToString() ?? "none"));
        Shell.MouseUp(ToShell(board, 585, 236), Avalonia.Input.MouseButton.Left);
        Pump(300);
        var sel = Get<HashSet<string>>(board, "_inkSelected");
        Log("strokes after lasso gesture: " + b.Strokes!.Count);
        Log(sel.Count >= 1 ? $"ok lasso took {sel.Count} line(s)" : "FAIL lasso took nothing");
        Shoot("plan-lasso-selected");
        var before = b.Strokes!.First(s => sel.Contains(s.Id)).Points;
        Drag(ToShell(board, 910, 326), ToShell(board, 910, 396));
        Log(b.Strokes!.First(s => sel.Contains(s.Id)).Points != before ? "ok selected line moved" : "FAIL line did not move");
        Call(board, "PickInkColor", "#3EC8C1");
        Pump(300);
        Log(b.Strokes!.First(s => sel.Contains(s.Id)).Color == "#3EC8C1" ? "ok recoloured" : "FAIL colour " + b.Strokes!.First(s => sel.Contains(s.Id)).Color);
        Shoot("plan-lasso-moved");
        Log(b.Strokes!.Count == strokes ? "ok stroke count kept" : "FAIL stroke count");
        Click(board, "Done");
        Pump(300);

        // Rail: drag the third board above the first.
        var rows = Get<System.Collections.IList>(board, "_railRows");
        if (rows.Count >= 3)
        {
            var rowOf = (int i) => (Control)rows[i]!.GetType().GetField("Item1")!.GetValue(rows[i])!;
            var last = rowOf(2);
            var first = rowOf(0);
            var from = last.TranslatePoint(new Point(40, last.Bounds.Height / 2), Shell) ?? default;
            var to = first.TranslatePoint(new Point(40, 2), Shell) ?? default;
            Shell.MouseDown(from, Avalonia.Input.MouseButton.Left);
            Pump(30);
            for (var i = 1; i <= 10; i++) { Shell.MouseMove(new Point(from.X, from.Y + (to.Y - from.Y) * i / 10)); Pump(16); }
            Log($"rail from {from} to {to}; press row set {Get<object?>(board, "_railPressRow") is not null}, dragging {Get<bool>(board, "_railDragging")}, drop after {Get<object?>(board, "_railDropAfter")}");
            Pump(300);
            Shoot("plan-rail-drag");
            Shell.MouseUp(to, Avalonia.Input.MouseButton.Left);
            Pump(300);
            var names = plans.Boards(pack.Id).Select(x => x.Name).ToList();
            Log(names[0] == "Server notes" ? "ok rail drag reordered: " + string.Join(", ", names) : "FAIL rail order: " + string.Join(", ", names));
        }
        else Log("FAIL rail rows: " + rows.Count);
        Shoot("plan-tools-end");
    }
}
