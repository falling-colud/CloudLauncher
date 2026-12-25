using System.Text;

namespace LinuxPort;

/// <summary>
/// linux-port &lt;repo&gt; [--check] [--out folder] [name...]: writes CloudLauncher.Linux/Ported from the Windows pages, controls, theme
/// and look services (all of them, or the ones whose path contains a given name). --check writes nothing and fails when the
/// committed output is out of date. --scenarios folder: writes the screenshot tool's scenarios (tools/smoke/showcase) there instead,
/// so tools/linux-shots runs the same ones.
/// </summary>
internal static class Program
{
    public static readonly System.Collections.Concurrent.ConcurrentBag<string> Warnings = [];

    private static int Main(string[] args)
    {
        var check = args.Contains("--check");
        var rest = args.Where(a => a != "--check").ToList();
        string? elsewhere = null;
        if (rest.IndexOf("--out") is >= 0 and var o) { elsewhere = rest[o + 1]; rest.RemoveRange(o, 2); }
        string? scenarios = null;
        if (rest.IndexOf("--scenarios") is >= 0 and var c) { scenarios = rest[c + 1]; rest.RemoveRange(c, 2); }
        if (rest.Count == 0) { Console.Error.WriteLine("usage: linux-port <repo> [--check] [name...]"); return 2; }
        var repo = Path.GetFullPath(rest[0]);
        var win = Path.Combine(repo, "CloudLauncher");
        if (scenarios is not null) return Scenarios(win, Path.Combine(repo, "tools", "smoke", "showcase"), scenarios);
        var output = elsewhere ?? Path.Combine(repo, "CloudLauncher.Linux", "Ported");
        var list = Everything(win);
        var pick = rest.Skip(1).ToList();
        var files = list.Where(f => pick.Count == 0 || pick.Any(p => f.Contains(p, StringComparison.OrdinalIgnoreCase))).ToList();

        var slots = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var ownEvents = OwnEvents(win);
        // The theme first: a page's style goes on counting trigger slots where the one it is based on stopped.
        foreach (var theme in Directory.GetFiles(Path.Combine(win, "Themes"), "*.xaml").OrderBy(f => f, StringComparer.Ordinal))
            new XamlPort(win, slots, ownEvents).Convert(Path.GetRelativePath(win, theme).Replace('\\', '/'));
        Warnings.Clear();
        var cs = new Lazy<CsPort>(() => new CsPort(win));
        int written = 0, stale = 0;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4 }, file =>
        {
            var text = file.EndsWith(".xaml", StringComparison.Ordinal) ? new XamlPort(win, slots, ownEvents).Convert(file) : cs.Value.Convert(file);
            var target = Target(file);
            var path = Path.Combine(output, target.Replace('/', Path.DirectorySeparatorChar));
            text = Words.Apply(text.Replace("\r\n", "\n"));
            if (File.Exists(path) && File.ReadAllText(path).Replace("\r\n", "\n") == text) return;
            if (check) { Console.WriteLine($"out of date: {target}"); Interlocked.Increment(ref stale); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            Interlocked.Increment(ref written);
        });
        // What was ported from a file that is gone.
        var wanted = list.Select(f => Path.GetFullPath(Path.Combine(output, Target(f)))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var old in Directory.EnumerateFiles(output, "*.*", SearchOption.AllDirectories).Where(f => !wanted.Contains(Path.GetFullPath(f))).ToList())
        {
            Console.WriteLine($"{(check ? "out of date" : "removed")}: {Path.GetRelativePath(output, old)}");
            if (check) stale++; else File.Delete(old);
        }
        if (pick.Count == 0) Words.Report();
        foreach (var group in Warnings.GroupBy(w => w).OrderByDescending(g => g.Count()))
            Console.WriteLine($"  {(group.Count() > 1 ? group.Count() + "x " : "")}{group.Key}");
        Console.WriteLine($"{files.Count} files, {written} written, {Warnings.Count} warnings" + (check ? $", {stale} out of date" : ""));
        return stale > 0 ? 1 : 0;
    }

    private static int Scenarios(string win, string from, string to)
    {
        var cs = new CsPort(win, from);
        Directory.CreateDirectory(to);
        foreach (var old in Directory.EnumerateFiles(to, "*.cs").ToList()) File.Delete(old);
        // The two that make Windows' own touch and drag events by hand have their Linux twins in tools/linux-shots.
        foreach (var file in Directory.EnumerateFiles(from, "*Scenario*.cs").Where(f => Path.GetFileName(f) is not ("PenTouchScenario.cs" or "RailDragScenario.cs")))
            File.WriteAllText(Path.Combine(to, Path.GetFileName(file)), cs.Convert(file), new UTF8Encoding(false));
        return 0;
    }

    private static string Target(string file) => file.EndsWith(".xaml", StringComparison.Ordinal) ? file[..^5] + ".axaml"
        : file.EndsWith(".xaml.cs", StringComparison.Ordinal) ? file[..^8] + ".axaml.cs" : file;

    /// <summary>The .NET events the launcher's own controls declare, by class: in XAML they stay what they are.</summary>
    private static Dictionary<string, HashSet<string>> OwnEvents(string win)
    {
        var found = new Dictionary<string, HashSet<string>>();
        foreach (var file in new[] { "Views", "Controls" }.SelectMany(d => Directory.EnumerateFiles(Path.Combine(win, d), "*.cs")))
        {
            var name = Path.GetFileName(file).Split('.')[0];
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), @"\bpublic event [^;=]+?\??\s(\w+);"))
                (found.TryGetValue(name, out var set) ? set : found[name] = []).Add(m.Groups[1].Value);
        }
        return found;
    }

    /// <summary>The whole front end: pages, controls, theme and the services that are WPF through and through.</summary>
    private static List<string> Everything(string win) =>
        new[] { "Views", "Controls", "Animations", "Themes" }.SelectMany(d => Directory.EnumerateFiles(Path.Combine(win, d), "*.*"))
            .Concat(Directory.EnumerateFiles(win, "*.*")).Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal))
            .Concat(new[] { "ThemeService", "UiSounds", "LookState", "BackgroundImageService", "ClipboardHelper", "LauncherKeybinds", "PriorityPalette" }.Select(n => Path.Combine(win, "Services", n + ".cs")))
            .Select(f => Path.GetRelativePath(win, f).Replace('\\', '/'))
            .Where(f => f is not ("App.xaml" or "App.xaml.cs" or "AssemblyInfo.cs" or "AppState.cs" or "WindowPlacementStore.cs" or "Views/ModUpdater.cs")
                // Written by hand for Linux: the game window that holds another program's, and the two views around a browser control.
                && f is not ("Views/MinecraftHostWindow.xaml" or "Views/MinecraftHostWindow.xaml.cs" or "Views/RichDescriptionView.cs" or "Views/RichDescriptionEditor.cs")).ToList();
}
