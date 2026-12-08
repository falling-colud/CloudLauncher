using System.IO;
using System.Text.Json;

namespace CloudLauncher.Services;

/// <summary>
/// What an instance's last export took from <c>game/</c>, so the export card opens with the same ticks
/// the next time.
/// </summary>
/// <remarks>
/// <para>Stored at <c>&lt;pack root&gt;/export-choices.json</c>, beside <c>game/</c> rather than in it,
/// like <see cref="InstanceContentOverrides"/>: files under <c>game/</c> can be synced, and what one
/// person packs into an export must not change what a collaborator's card ticks.</para>
/// <para>Every top-level entry the card offered is stored, taken or not, so an entry that appears later
/// still opens the way the card offers it (<see cref="ExportCandidate.Recommended"/>) while one that was
/// left out stays out. Below the top only <see cref="ExportSelection"/>'s own decisions are stored, so a
/// new file follows its folder, as it does in the card. A path that is gone is dropped when the file is
/// read, and from the file at the next export.</para>
/// </remarks>
public sealed class ExportChoices
{
    /// <summary>The file name inside the pack root. Beside <c>game/</c>, never inside it.</summary>
    public const string FileName = "export-choices.json";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    /// <summary>Stored shape version. Adding optional properties does not need a bump; a file that
    /// cannot be read counts as no choices.</summary>
    public int Version { get; set; } = 1;

    /// <summary>Path relative to <c>game/</c>, spelled as <see cref="ExportSelection"/> spells it ->
    /// taken or not: every top-level entry the card offered, then the decisions made inside folders.</summary>
    public Dictionary<string, bool> Paths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The choices <paramref name="selection"/> stands for, <paramref name="topLevel"/> being the
    /// entries the card offered.</summary>
    public static ExportChoices Of(ExportSelection selection, IEnumerable<string> topLevel)
    {
        var choices = new ExportChoices();
        foreach (var name in topLevel) choices.Paths[ExportSelection.Normalize(name)] = selection.IsIncluded(name);
        foreach (var (path, include) in selection.Decisions)
            if (ExportSelection.ParentOf(path) is not null) choices.Paths[path] = include;
        return choices;
    }

    /// <summary>
    /// Ticks an empty <paramref name="selection"/> the way these choices say, for the entries the card
    /// offers now: a stored top-level entry keeps its tick, a new one takes the card's default, and the
    /// decisions inside the offered folders follow.
    /// </summary>
    public void ApplyTo(ExportSelection selection, IReadOnlyList<ExportCandidate> candidates)
    {
        var stored = new Dictionary<string, bool>(Paths, StringComparer.OrdinalIgnoreCase);
        var offered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in candidates)
        {
            offered.Add(c.Name);
            if (stored.TryGetValue(c.Name, out var include) ? include : c.Recommended) selection.Set(c.Name, true);
        }
        // Outermost first, since deciding a path clears every decision below it.
        foreach (var (path, include) in stored
                     .Where(p => ExportSelection.ParentOf(p.Key) is not null && offered.Contains(p.Key[..p.Key.IndexOf('/')]))
                     .OrderBy(p => p.Key.Count(ch => ch == '/')))
            selection.Set(path, include);
    }

    // ── storage ──────────────────────────────────────────────────────────────

    /// <summary>Where the file sits for one instance.</summary>
    public static string PathFor(string packRoot) => Path.Combine(packRoot, FileName);

    /// <summary>The choices of the instance's last export, keeping only the paths that are still in
    /// <paramref name="gameDir"/>; null when it has never been exported or the file cannot be read.
    /// Reads the disk, so call it off the UI thread. Never throws.</summary>
    public static ExportChoices? Load(string packRoot, string gameDir)
    {
        try
        {
            var path = PathFor(packRoot);
            if (!File.Exists(path)) return null;
            var stored = JsonSerializer.Deserialize<ExportChoices>(File.ReadAllText(path));
            if (stored?.Paths is null) return null;

            var kept = new ExportChoices();
            foreach (var (relative, include) in stored.Paths)
            {
                // Only plain paths inside game/: anything else is no choice the card could have made.
                if (PathSafety.ResolveInside(gameDir, relative) is not { } full) continue;
                if (File.Exists(full) || Directory.Exists(full)) kept.Paths[ExportSelection.Normalize(relative)] = include;
            }
            return kept;
        }
        catch (Exception ex)
        {
            // A file somebody hand-edited into invalid JSON: the card opens on its defaults, and the next
            // export writes the file again.
            AppLog.LogError("export-choices", ex);
            return null;
        }
    }

    /// <summary>Writes the file atomically. Failure is logged, not thrown: the export goes ahead, and
    /// the card only opens on its defaults next time.</summary>
    public void Save(string packRoot)
    {
        try
        {
            var path = PathFor(packRoot);
            var tmp = path + ".cl-tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.LogError("export-choices", ex);
        }
    }
}
