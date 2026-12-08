using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using CloudLauncher.Views;
using static LinuxShots.Program;

namespace LinuxShots;

/// <summary>Scenario "plan-board": the Planning tab of Modpack Management on a board seeded through the
/// shared service (a section with cards, a group, notes, links, pen and highlighter strokes), shot at
/// 100%, fitted, and with the drawing palette open.</summary>
public static partial class ShotsPlanning
{
    private static readonly Guid Hearthstone = new("00000000-0000-4000-8000-000000000100");

    public static bool TryRun(string name)
    {
        Avalonia.Threading.AvaloniaSynchronizationContext.InstallIfNeeded();
        switch (name)
        {
            case "plan-board": Board(); return true;
            case "plan-placeholders": Placeholders(); return true;
            case "plan-discord": Discord(); return true;
            case "plan-tools": PlanTools(); return true;
            default: return false;
        }
    }

    private static T? Await<T>(Task<T> task, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!task.IsCompleted && DateTime.UtcNow < until) Pump(50);
        return task.IsCompletedSuccessfully ? task.Result : default;
    }

    private static void SeedJars(Guid packId)
    {
        var dir = Path.Combine(App.State.Packs.GameDir(packId), "mods");
        Directory.CreateDirectory(dir);
        string[] files =
        [
            "farmersdelight-1.21.1-1.2.7.jar", "supplementaries-1.21-3.1.21-neoforge.jar", "Jade-1.21.1-NeoForge-15.10.0.jar",
            "create-1.21.1-6.0.4.jar", "sophisticatedbackpacks-1.21.1-3.23.4.jar", "appleskin-neoforge-mc1.21-3.0.6.jar",
            "jei-1.21.1-neoforge-19.21.0.247.jar", "lanterntweaks-0.4.jar"
        ];
        var n = 0;
        foreach (var f in files)
        {
            var path = Path.Combine(dir, f);
            if (File.Exists(path)) continue;
            var bytes = new byte[4096 + 977 * n++];
            new Random(f.GetHashCode()).NextBytes(bytes);
            File.WriteAllBytes(path, bytes);
        }
    }

    private static string Stroke(Func<double, (double X, double Y, float P)> f, int steps)
    {
        var pts = new List<InkPoint>();
        for (var i = 0; i <= steps; i++)
        {
            var (x, y, p) = f(i / (double)steps);
            pts.Add(new InkPoint(x, y, p));
        }
        return PlanInkCodec.Encode(pts);
    }

    private static void SeedBoard(Guid packId)
    {
        var plans = App.State.ModPlans;
        var board = plans.CurrentBoard(packId);
        board.Name = "Core plan";
        board.Nodes.Clear();
        board.Edges.Clear();
        board.Strokes = null;
        board.SectionMembershipSet = true;
        board.Zoom = 1;
        board.PanX = 24;
        board.PanY = 16;

        var section = new PlanNode { Id = "sec1", Kind = PlanNodeKind.Section, Title = "Food and farming", X = 0, Y = 0, W = 552, H = 288, Color = "#3FB950" };
        var m1 = new PlanNode { Id = "m1", Kind = PlanNodeKind.Mod, ModKey = "file:farmersdelight-1.21.1-1.2.7.jar", X = 24, Y = 48, SectionId = "sec1" };
        var m2 = new PlanNode { Id = "m2", Kind = PlanNodeKind.Mod, ModKey = "file:appleskin-neoforge-mc1.21-3.0.6.jar", X = 24, Y = 144, SectionId = "sec1" };
        var n1 = new PlanNode
        {
            Id = "n1", Kind = PlanNodeKind.Note, X = 288, Y = 48, W = 240, SectionId = "sec1", Title = "Meals first",
            Body = "Cooking should unlock the first tier of the tech tree. Keep recipes short and the food values honest.",
            Tracker = PlanNoteTracker.Checkbox
        };
        var g1 = new PlanNode { Id = "g1", Kind = PlanNodeKind.Group, X = 648, Y = 0, Query = new PlanGroupQuery { Property = PlanGroupProperty.All } };
        var n2 = new PlanNode
        {
            Id = "n2", Kind = PlanNodeKind.Note, X = 648, Y = 264, W = 240, Title = "To do", Body = "Settle the late game.",
            Tracker = PlanNoteTracker.Progress, Progress = 40,
            Tasks = [new PlanTask { Text = "Pick a map mod", Done = true }, new PlanTask { Text = "Test the server" }]
        };
        var ph = new PlanNode
        {
            Id = "p1", Kind = PlanNodeKind.Placeholder, X = 288, Y = 336, W = 216, H = 96, Title = "Better Trains",
            Body = "Wait for the port.", Placeholder = new PlanPlaceholder { Status = PlanPlaceholderStatus.Looking }
        };
        board.Nodes.AddRange([section, m1, m2, n1, g1, n2, ph]);
        board.Edges.Add(new PlanEdge { Id = "e1", FromId = "m1", ToId = "g1", Label = "feeds" });
        board.Edges.Add(new PlanEdge { Id = "e2", FromId = "n1", ToId = "n2", Style = PlanEdgeStyle.Dashed, Color = "#E3B341" });
        board.Edges.Add(new PlanEdge { Id = "e3", FromId = "n2", ToId = "p1" });

        board.Strokes =
        [
            // A swelling pen line under the group card, then a loop round the note.
            new PlanStroke { Color = null, Width = 3, Points = Stroke(t => (640 + t * 260, 200 + Math.Sin(t * 9) * 14, (float)(0.2 + 0.7 * Math.Sin(t * Math.PI))), 60) },
            new PlanStroke { Color = "#D36A6A", Width = 3, Points = Stroke(t => (640 + 130 + Math.Cos(t * 6.4) * 140, 326 + Math.Sin(t * 6.4) * 70, 0.55f), 70) },
            new PlanStroke { Color = "#E3B341", Width = 20, Highlighter = true, Points = Stroke(t => (300 + t * 220, 20 + t * 6, 0.5f), 12) }
        ];
        plans.Save(packId);
        plans.Flush(packId);
    }

    private static void Board()
    {
        var pack = Await(App.State.Api.GetPackAsync(Hearthstone), 8000)
            ?? throw new InvalidOperationException("The fake server has no instance " + Hearthstone);
        SeedJars(pack.Id);
        SeedBoard(pack.Id);

        var page = new ModManagementPage(pack);
        Shell.Navigate(page, clearHistory: true);
        Pump(3500);
        if (page.FindControl<TabControl>("Tabs") is { } tabs)
        {
            tabs.SelectedIndex = 3;
            Pump(3000);
        }
        Shoot("plan-board");

        var board = Find<ModPlanBoard>(page).FirstOrDefault();
        if (board is null) { Log("FAIL no planning board in the page"); return; }
        Click(board, "Fit");
        Pump(600);
        Shoot("plan-board-fit");
        Click(board, "Draw");
        Pump(600);
        Shoot("plan-board-draw");
        // A mouse stroke across an empty part of the board, then a card dragged.
        var at = board.TranslatePoint(new Avalonia.Point(0, 0), Shell) ?? default;
        var start = new Avalonia.Point(at.X + 450, at.Y + 450);
        Shell.MouseDown(start, Avalonia.Input.MouseButton.Left);
        for (var i = 1; i <= 20; i++)
        {
            Shell.MouseMove(new Avalonia.Point(start.X + i * 8, start.Y - Math.Sin(i / 3.0) * 18));
            Pump(16);
        }
        Shell.MouseUp(new Avalonia.Point(start.X + 160, start.Y), Avalonia.Input.MouseButton.Left);
        Pump(300);
        var strokes = App.State.ModPlans.CurrentBoard(pack.Id).Strokes?.Count ?? 0;
        Log(strokes == 4 ? "ok mouse stroke added" : "FAIL strokes after mouse draw: " + strokes);
        Shoot("plan-board-stroke");
        Click(board, "Done");
        Pump(300);

        var note = App.State.ModPlans.CurrentBoard(pack.Id).Nodes.First(n => n.Id == "n1");
        double x0 = note.X, y0 = note.Y;
        // The note sits at board (288,48); the view was fitted, so find it from the zoom and pan the board stored.
        var b = App.State.ModPlans.CurrentBoard(pack.Id);
        var grab = new Avalonia.Point(at.X + b.PanX + 300 * b.Zoom, at.Y + b.PanY + 60 * b.Zoom);
        Shell.MouseDown(grab, Avalonia.Input.MouseButton.Left);
        Shell.MouseMove(new Avalonia.Point(grab.X + 10, grab.Y + 10));
        Shell.MouseMove(new Avalonia.Point(grab.X + 60 * b.Zoom, grab.Y + 48 * b.Zoom));
        Shell.MouseUp(new Avalonia.Point(grab.X + 60 * b.Zoom, grab.Y + 48 * b.Zoom), Avalonia.Input.MouseButton.Left);
        Pump(400);
        Log(note.X != x0 || note.Y != y0 ? $"ok note dragged to {note.X},{note.Y}" : "FAIL the note did not move");
        Shoot("plan-board-dragged");
    }

    private static void Discord()
    {
        var pack = Await(App.State.Api.GetPackAsync(Hearthstone), 8000)
            ?? throw new InvalidOperationException("The fake server has no instance " + Hearthstone);
        SeedJars(pack.Id);
        SeedBoard(pack.Id);
        var page = new ModManagementPage(pack);
        Shell.Navigate(page, clearHistory: true);
        Pump(3500);
        if (page.FindControl<TabControl>("Tabs") is { } tabs) { tabs.SelectedIndex = 3; Pump(3000); }
        var board = Find<ModPlanBoard>(page).FirstOrDefault();
        if (board is null) { Log("FAIL no planning board in the page"); return; }
        var open = typeof(ModPlanBoard).GetMethod("ShowInDiscordAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var task = (Task)open!.Invoke(board, null)!;
        Pump(2500);
        Shoot("plan-discord-card");
        Click(Shell, "Close");
        Pump(500);
        Log(task.IsCompleted ? "ok discord card closed" : "FAIL discord card did not close");
    }

    private static void Placeholders()
    {
        var pack = Await(App.State.Api.GetPackAsync(Hearthstone), 8000)
            ?? throw new InvalidOperationException("The fake server has no instance " + Hearthstone);
        SeedJars(pack.Id);
        SeedBoard(pack.Id);
        var b0 = App.State.ModPlans.CurrentBoard(pack.Id);
        b0.Nodes.Add(new PlanNode
        {
            Id = "p2", Kind = PlanNodeKind.Placeholder, X = 288, Y = 456, W = 216, H = 72, Title = "Ender Rails",
            Placeholder = new PlanPlaceholder { Status = PlanPlaceholderStatus.NeedsPort, Link = "https://www.curseforge.com/minecraft/mc-mods/ender-rails" }
        });
        b0.Nodes.Add(new PlanNode
        {
            Id = "p3", Kind = PlanNodeKind.Placeholder, X = 24, Y = 336, W = 216, H = 96, Title = "lanterntweaks-0.4",
            Placeholder = new PlanPlaceholder { Status = PlanPlaceholderStatus.Found }
        });
        b0.Nodes.Add(new PlanNode
        {
            Id = "p4", Kind = PlanNodeKind.Placeholder, X = 24, Y = 456, W = 216, H = 72, Title = "Old Lantern Fix",
            Placeholder = new PlanPlaceholder { Status = PlanPlaceholderStatus.Dropped }
        });
        App.State.ModPlans.Save(pack.Id);
        App.State.ModPlans.Flush(pack.Id);

        var page = new ModManagementPage(pack);
        Shell.Navigate(page, clearHistory: true);
        Pump(3500);
        if (page.FindControl<TabControl>("Tabs") is { } tabs) { tabs.SelectedIndex = 3; Pump(3000); }
        var board = Find<ModPlanBoard>(page).FirstOrDefault();
        if (board is null) { Log("FAIL no planning board in the page"); return; }
        Click(board, "Fit");
        Pump(600);
        Shoot("plan-placeholders");

        Click(board, "Placeholder");
        Pump(700);
        Shoot("plan-placeholder-add");
        Click(Shell, "Cancel");
        Pump(400);

        // The status of Better Trains moved along, the way the pill menu does it.
        var bd = App.State.ModPlans.CurrentBoard(pack.Id);
        Log(bd.Nodes.Count(n => n.Kind == PlanNodeKind.Placeholder) == 4 ? "ok four placeholders" : "FAIL placeholder count");
        var summary = board.GetLogicalDescendants().OfType<Button>().FirstOrDefault(x => x.Content is string s && s.Contains("to find"));
        Log(summary is not null ? "ok summary: " + summary.Content : "FAIL no to-find button");
    }

    private static void Click(Control root, string text)
    {
        var b = root.GetLogicalDescendants().OfType<Button>().FirstOrDefault(x => x.Content as string == text);
        if (b is null) { Log("FAIL no button " + text); return; }
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
