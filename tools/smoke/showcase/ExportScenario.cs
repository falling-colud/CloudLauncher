using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using CloudLauncher;
using CloudLauncher.Services;
using CloudLauncher.Views;

namespace Showcase;

/// <summary>
/// The export card remembering what the last export took from the instance folder: the first open on
/// the recommended folders, ticks changed in the tree and exported (the file holds exactly those), the
/// card reopened on the same ticks (a new file following its folder, a new recommended folder ticked, a
/// new other entry not, a deleted file's decision dropped), Recommended giving the defaults back,
/// closing without an export keeping the last export's ticks, and an unreadable or hand-edited choices
/// file. Results are PASS/FAIL lines in the log; the last line counts the failures.
/// </summary>
public static class ExportScenario
{
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int _fails;

    /// <summary>Forge 1.20.1 without mods, so nothing asks a store.</summary>
    private static Guid Pack => FakeWorld.Workshop;

    private static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) _fails++;
        Program.Log($"{(ok ? "PASS" : "FAIL")}  {name} {(ok ? "" : detail)}");
    }

    private static bool WaitFor(Func<bool> done, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!done() && DateTime.UtcNow < until) Program.Pump(50);
        return done();
    }

    private static object? Field(ExportPackDialog card, string name) =>
        typeof(ExportPackDialog).GetField(name, F)!.GetValue(card);

    private static object? Call(ExportPackDialog card, string name, params object?[] args) =>
        typeof(ExportPackDialog).GetMethod(name, F)!.Invoke(card, args);

    private static ObservableCollection<ExportTreeRow> Rows(ExportPackDialog card) =>
        (ObservableCollection<ExportTreeRow>)Field(card, "_tree")!;

    private static ExportSelection Selection(ExportPackDialog card) => (ExportSelection)Field(card, "_selection")!;

    private static ExportTreeRow? Row(ExportPackDialog card, string path) =>
        Rows(card).FirstOrDefault(r => string.Equals(r.Node.RelativePath, path, StringComparison.OrdinalIgnoreCase));

    private static string State(ExportPackDialog card, string path) => Row(card, path) is { } row
        ? row.CheckState switch { true => "ticked", false => "unticked", null => "partly" }
        : "no row";

    private static string Note(ExportPackDialog card) => ((TextBlock)card.FindName("EntryNote")).Text;

    /// <summary>A click on a row's box, as the box itself raises it.</summary>
    private static void ClickBox(ExportPackDialog card, string path)
    {
        if (Row(card, path) is not { } row) { Check("row to click: " + path, false, "no row"); return; }
        Call(card, "OnRowCheckClick", new FrameworkElement { DataContext = row }, new RoutedEventArgs());
        Program.Pump(60);
    }

    /// <summary>Opens a folder's row, as its arrow does.</summary>
    private static void OpenFolder(ExportPackDialog card, string path)
    {
        if (Row(card, path) is not { } row) { Check("row to open: " + path, false, "no row"); return; }
        var opening = (Task)Call(card, "ToggleAsync", row)!;
        WaitFor(() => opening.IsCompleted, 10000);
        Program.Pump(100);
    }

    private static void Expect(ExportPackDialog card, string step, params (string Path, string State)[] expected)
    {
        foreach (var (path, state) in expected)
            Check($"{step}: {path} {state}", State(card, path) == state, $"(is {State(card, path)})");
    }

    private static void Put(string game, string relative, string text = "x = 1\n")
    {
        var full = Path.Combine(game, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    /// <summary>Opens the card the way the instance page does and waits until its tree is read.</summary>
    private static (ExportPackDialog Card, Task Shown) Open(MainWindow shell)
    {
        var detail = FakeWorld.Detail(FakeWorld.Instances.First(i => i.Id == Pack));
        var shown = ExportPackDialog.ShowAsync(shell, detail);
        ExportPackDialog? card = null;
        WaitFor(() => (card = Program.Find<ExportPackDialog>(shell).FirstOrDefault()) is not null, 5000);
        if (card is null) throw new InvalidOperationException("the export card did not open");
        var roots = (List<ExportTreeNode>)Field(card, "_roots")!;
        var ready = WaitFor(() => roots.Count > 0 && roots.All(r => r.Walked) && Note(card).Length > 0, 15000);
        Check("card opened and read the folder", ready, $"roots={roots.Count}");
        Program.Pump(300);
        return (card, shown);
    }

    private static void Close(ExportPackDialog card, Task shown)
    {
        card.RequestClose();
        WaitFor(() => shown.IsCompleted, 5000);
        Check("card closed", shown.IsCompleted);
        Program.Pump(200);
    }

    private static void Shoot(MainWindow shell, ExportPackDialog card, string name)
    {
        (card.FindName("OptionsStep") as ScrollViewer)?.ScrollToEnd();
        Program.Pump(300);
        Program.Shoot((FrameworkElement)shell.Content, name, 1);
        Program.Shoot(card, name + "-card-2x", 2);
    }

    public static void Run()
    {
        var shell = Program.MakeShell(1280, 820);
        System.Threading.SynchronizationContext.SetSynchronizationContext(
            new System.Windows.Threading.DispatcherSynchronizationContext(shell.Dispatcher));

        PureChecks();

        var game = App.State.Packs.GameDir(Pack);
        var choicesFile = ExportChoices.PathFor(App.State.Packs.PackRoot(Pack));
        Put(game, "config/alpha.toml");
        Put(game, "config/beta.toml");
        Put(game, "config/sub/gamma.toml");
        Put(game, "config/sub/delta.json", "{}\n");
        Put(game, "kubejs/server_scripts/main.js", "// recipes\n");
        Put(game, "saves/World1/level.dat", "world one\n");
        Put(game, "saves/World2/level.dat", "world two\n");
        Put(game, "notes.txt", "pack notes\n");
        Check("no choices before the first export", !File.Exists(choicesFile));

        shell.Show();
        Program.Pump(2500);

        // ── first export: defaults, then ticks of the player's own ──
        var (card, shown) = Open(shell);
        Expect(card, "first open", ("config", "ticked"), ("kubejs", "ticked"), ("saves", "unticked"), ("notes.txt", "unticked"));
        Check("first open: note says plain Ticked", Note(card).StartsWith("Ticked: "), Note(card));
        Shoot(shell, card, "export-1-first-open");

        ClickBox(card, "kubejs");
        ClickBox(card, "notes.txt");
        OpenFolder(card, "config");
        ClickBox(card, "config/beta.toml");
        OpenFolder(card, "config/sub");
        ClickBox(card, "config/sub/delta.json");
        OpenFolder(card, "saves");
        ClickBox(card, "saves/World1");
        Expect(card, "ticked by hand", ("kubejs", "unticked"), ("notes.txt", "ticked"), ("config", "partly"),
            ("config/beta.toml", "unticked"), ("config/sub/delta.json", "unticked"), ("saves", "partly"),
            ("saves/World1", "ticked"), ("saves/World2", "unticked"));
        Shoot(shell, card, "export-2-ticked-by-hand");

        var target = Path.Combine(Program.Out, "workshop-test.mrpack");
        if (File.Exists(target)) File.Delete(target);
        var run = (Task)Call(card, "RunExportAsync", target, ModpackExportFormat.Modrinth)!;
        WaitFor(() => run.IsCompleted, 60000);
        Check("export finished", run.IsCompletedSuccessfully && (bool)Field(card, "_finishedOk")!,
            run.Exception?.ToString() ?? "not ok");
        Program.Pump(300);
        Program.Shoot(card, "export-3-saved-card-2x", 2);

        if (File.Exists(target))
        {
            using var zip = ZipFile.OpenRead(target);
            var names = zip.Entries.Select(e => e.FullName).Where(n => n.StartsWith("overrides/")).OrderBy(n => n).ToList();
            Program.Log("in the file: " + string.Join(", ", names));
            Check("the file holds exactly the ticked files", names.SequenceEqual(new[]
            {
                "overrides/config/alpha.toml", "overrides/config/sub/gamma.toml", "overrides/notes.txt",
                "overrides/saves/World1/level.dat"
            }), string.Join(", ", names));
        }
        else Check("export file written", false, target);

        Check("choices written beside game/", File.Exists(choicesFile), choicesFile);
        if (File.Exists(choicesFile))
        {
            var text = File.ReadAllText(choicesFile);
            Program.Log("choices file:\n" + text);
            var stored = JsonSerializer.Deserialize<ExportChoices>(text)!.Paths;
            var expected = new Dictionary<string, bool>
            {
                ["config"] = true, ["kubejs"] = false, ["saves"] = false, ["notes.txt"] = true,
                ["config/beta.toml"] = false, ["config/sub/delta.json"] = false, ["saves/World1"] = true
            };
            Check("choices file holds every top-level entry and the decisions inside folders",
                expected.All(e => stored.TryGetValue(e.Key, out var v) && v == e.Value)
                && stored.Keys.All(k => expected.ContainsKey(k) || k.Equals(".cloudlauncher", StringComparison.OrdinalIgnoreCase)),
                string.Join(", ", stored.Select(p => $"{p.Key}={p.Value}")));
        }
        Check("nothing written into game/", !Directory.EnumerateFiles(game, ExportChoices.FileName, SearchOption.AllDirectories).Any());
        Close(card, shown);

        // ── between exports: files come and go ──
        Put(game, "config/new.toml");
        Put(game, "config/sub/eps.toml");
        File.Delete(Path.Combine(game, "config", "beta.toml"));
        Put(game, "defaultconfigs/server.toml");
        Put(game, "extra.txt", "not pack content\n");
        Put(game, "saves/World3/level.dat", "world three\n");

        // ── reopened: the same ticks ──
        (card, shown) = Open(shell);
        Expect(card, "reopened", ("config", "partly"), ("kubejs", "unticked"), ("saves", "partly"),
            ("notes.txt", "ticked"), ("defaultconfigs", "ticked"), ("extra.txt", "unticked"));
        Check("reopened: note says the ticks are the last export's",
            Note(card).StartsWith("Ticked as in the last export: "), Note(card));
        OpenFolder(card, "config");
        OpenFolder(card, "config/sub");
        OpenFolder(card, "saves");
        Expect(card, "reopened", ("config/alpha.toml", "ticked"), ("config/new.toml", "ticked"), ("config/sub", "partly"),
            ("config/sub/gamma.toml", "ticked"), ("config/sub/delta.json", "unticked"), ("config/sub/eps.toml", "ticked"),
            ("saves/World1", "ticked"), ("saves/World2", "unticked"), ("saves/World3", "unticked"));
        Check("reopened: the deleted file's decision is dropped",
            !Selection(card).Decisions.Any(d => d.Key.Equals("config/beta.toml", StringComparison.OrdinalIgnoreCase)),
            string.Join(", ", Selection(card).Decisions.Select(d => $"{d.Key}={d.Value}")));
        Shoot(shell, card, "export-4-reopened");

        // ── Recommended gives the defaults back ──
        Call(card, "OnRecommendedEntries", card, new RoutedEventArgs());
        Program.Pump(200);
        Expect(card, "Recommended", ("config", "ticked"), ("kubejs", "ticked"), ("defaultconfigs", "ticked"),
            ("saves", "unticked"), ("notes.txt", "unticked"), ("extra.txt", "unticked"),
            ("config/sub/delta.json", "ticked"), ("saves/World1", "unticked"));
        Check("Recommended: note says plain Ticked", Note(card).StartsWith("Ticked: "), Note(card));
        Shoot(shell, card, "export-5-recommended");
        Close(card, shown);

        // ── closed without an export: still the last export's ticks ──
        (card, shown) = Open(shell);
        Expect(card, "reopened after a close without export", ("kubejs", "unticked"), ("notes.txt", "ticked"),
            ("config", "partly"), ("defaultconfigs", "ticked"));
        Close(card, shown);

        // ── a file that cannot be read: the defaults, no harm done ──
        File.WriteAllText(choicesFile, "{ not json");
        (card, shown) = Open(shell);
        Expect(card, "unreadable file", ("config", "ticked"), ("kubejs", "ticked"), ("notes.txt", "unticked"));
        Check("unreadable file: note says plain Ticked", Note(card).StartsWith("Ticked: "), Note(card));
        Close(card, shown);

        // ── a hand-edited file: paths outside game/ are no choice ──
        File.WriteAllText(choicesFile, """
            { "Version": 1, "Paths": { "../outside.txt": true, "C:/Windows": true, "config": false, "kubejs": true, "config/alpha.toml": true } }
            """);
        (card, shown) = Open(shell);
        Expect(card, "hand-edited file", ("config", "partly"), ("kubejs", "ticked"), ("notes.txt", "unticked"));
        Check("hand-edited file: only paths inside game/",
            Selection(card).Decisions.All(d => !d.Key.Contains("..") && !d.Key.Contains(':')),
            string.Join(", ", Selection(card).Decisions.Select(d => $"{d.Key}={d.Value}")));
        Close(card, shown);

        shell.Hide();
        Program.Pump(300);
        Program.Log($"{_fails} failure(s)");
    }

    /// <summary>The choices on their own, without the card or the disk.</summary>
    private static void PureChecks()
    {
        var made = new ExportSelection();
        made.Set("config", true);
        made.Set("config/a.toml", false);
        made.Set("notes.txt", true);
        made.Set("saves/World1", true);
        var choices = ExportChoices.Of(made, ["config", "kubejs", "notes.txt", "saves"]);
        Check("pure: top level stored ticked or not",
            choices.Paths["config"] && !choices.Paths["kubejs"] && choices.Paths["notes.txt"] && !choices.Paths["saves"]);
        Check("pure: decisions inside folders stored", !choices.Paths["config/a.toml"] && choices.Paths["saves/World1"]);

        var again = new ExportSelection();
        choices.ApplyTo(again,
        [
            new ExportCandidate("config", "", true, true), new ExportCandidate("kubejs", "", true, true),
            new ExportCandidate("notes.txt", "", false, false), new ExportCandidate("saves", "", true, false),
            new ExportCandidate("defaultconfigs", "", true, true), new ExportCandidate("extra.txt", "", false, false)
        ]);
        Check("pure: same ticks back",
            again.StateOf("config") is null && !again.IsIncluded("config/a.toml") && again.IsIncluded("config/b.toml")
            && !again.IsIncluded("kubejs") && again.IsIncluded("notes.txt") && again.StateOf("saves") is null
            && again.IsIncluded("saves/World1") && !again.IsIncluded("saves/World2"));
        Check("pure: new entries take the defaults", again.IsIncluded("defaultconfigs") && !again.IsIncluded("extra.txt"));
        var before = made.Decisions.Select(d => $"{d.Key}={d.Value}").Order().ToList();
        var after = again.Decisions.Where(d => d.Key != "defaultconfigs").Select(d => $"{d.Key}={d.Value}").Order().ToList();
        Check("pure: the same decisions, plus the new recommended folder", before.SequenceEqual(after),
            string.Join(", ", after) + " vs " + string.Join(", ", before));
    }
}
