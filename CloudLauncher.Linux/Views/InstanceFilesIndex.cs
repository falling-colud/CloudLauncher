using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>One row of a files list: a folder or a file, with the rule that decides whether it syncs.</summary>
public sealed class InstanceFileEntry
{
    public string RelativePath { get; init; } = "";
    public bool IsFolder { get; init; }
    public string DisplayName { get; init; } = "";
    public string Badge { get; init; } = "";
    public bool IsShared { get; init; }
    public bool IsLocal { get; init; }
    public bool IsIgnored { get; init; }
    public bool IsPrivate { get; init; }
    public string Glyph { get; init; } = "";
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    /// <summary>Theme brush key for the name: local files blue, shared files green.</summary>
    public string NameBrushKey { get; init; } = "TextPrimaryBrush";

    public string SizeLabel => IsFolder && Size == 0 ? "" : InstanceTabHelp.FormatSize(Size);
    public string DateLabel => Modified == default ? "" : TimeFormat.DateTime(Modified);
    public bool ShowPrivate => IsPrivate;

    public string ToolTipText
    {
        get
        {
            var head = IsFolder ? RelativePath + "/" : RelativePath;
            if (!IsFolder || Size > 0) head += $"\n{InstanceTabHelp.FormatSize(Size)}";
            if (IsIgnored) head += "\nIgnored. Never uploaded, never downloaded.";
            else if (IsShared) head += "\nShared. Uploaded to the server with this instance.";
            else if (IsLocal) head += "\nLocal. Stays on this computer.";
            else if (IsFolder && Badge == "partly shared") head += "\nPartly shared. Some of the files inside upload, some stay here.";
            if (IsPrivate) head += "\nPrivate. Held back from every upload, whatever the rules say.";
            return head;
        }
    }
}

/// <summary>How a listing is narrowed and ordered.</summary>
public sealed class InstanceFilesListing
{
    public bool ShowOnlyShared { get; init; }
    public bool HideShared { get; init; }
    public bool ShowIgnored { get; init; }
}

public enum InstanceFilesSort { Name, Date, Size }

/// <summary>
/// The instance's <c>game</c> folder read once, with the rule each file matches (the Windows launcher's
/// InstanceFileIndex, without its WPF row type). Folders carry counts over their subtree, so a folder
/// reads "shared", "local" or "partly shared". Built off the UI thread; after that it is read only.
/// </summary>
public sealed class InstanceFilesIndex
{
    private const int MaxDepth = 48;
    private static readonly RuleMatchResult NoRule = new();

    public sealed class FileNode
    {
        public string Rel = "", Name = "";
        public long Size;
        public DateTime Modified;
        public bool IsPrivate;
        public string Glyph = "";
        public RuleMatchResult Match = NoRule;
    }

    public sealed class DirNode
    {
        public string Rel = "", Name = "";
        public DateTime Modified;
        public List<FileNode> Files = [];
        public List<DirNode> Dirs = [];
        public int FileCount, VisibleFiles, SharedFiles, LocalFiles;

        public bool IsFullyShared => VisibleFiles > 0 && SharedFiles == VisibleFiles;
        public bool IsFullyLocal => VisibleFiles > 0 && LocalFiles == VisibleFiles;
        public bool IsFullyIgnored => FileCount > 0 && VisibleFiles == 0;
    }

    private DirNode _root = new();

    public string Root { get; private set; } = "";
    public int FileCount => _root.FileCount;
    public int SharedFileCount => _root.SharedFiles;
    public long TotalBytes { get; private set; }
    public int Unreadable { get; private set; }

    public static InstanceFilesIndex Scan(string root, List<PackRule> rules, PackRuleService ruleService,
        AppSettings settings, CancellationToken ct)
    {
        var index = new InstanceFilesIndex { Root = root };
        if (Directory.Exists(root)) index._root = index.ScanDir(root, "", "", 0, ruleService, rules, settings, ct);
        return index;
    }

    private DirNode ScanDir(string abs, string rel, string name, int depth, PackRuleService rules, List<PackRule> ruleList,
        AppSettings settings, CancellationToken ct)
    {
        var di = new DirectoryInfo(abs);
        var node = new DirNode { Rel = rel, Name = name, Modified = SafeWrite(di) };
        if (depth > MaxDepth) return node;   // a link loop, not a real tree

        IEnumerable<FileSystemInfo> entries;
        try { entries = di.EnumerateFileSystemInfos(); }
        catch { Unreadable++; return node; }   // unreadable: listed as empty rather than failing the whole read

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var childRel = rel.Length == 0 ? entry.Name : rel + "/" + entry.Name;
            if (entry is DirectoryInfo sub)
            {
                // A link to a folder is shown but not followed (it could point anywhere, or at itself).
                node.Dirs.Add(sub.LinkTarget is null
                    ? ScanDir(sub.FullName, childRel, sub.Name, depth + 1, rules, ruleList, settings, ct)
                    : new DirNode { Rel = childRel, Name = sub.Name, Modified = SafeWrite(sub) });
            }
            else if (entry is FileInfo fi)
            {
                var size = 0L;
                try { size = fi.Length; } catch { Unreadable++; }
                TotalBytes += size;
                node.Files.Add(new FileNode
                {
                    Rel = childRel,
                    Name = fi.Name,
                    Size = size,
                    Modified = SafeWrite(fi),
                    IsPrivate = PrivateAssetPolicy.IsPrivate(childRel, settings),
                    Glyph = GlyphOf(childRel),
                    Match = rules.Match(childRel, ruleList)
                });
            }
        }

        node.Dirs.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        node.Files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

        foreach (var f in node.Files)
        {
            node.FileCount++;
            if (f.Match.IsIgnored) continue;
            node.VisibleFiles++;
            if (f.Match.IsAutoShared) node.SharedFiles++;
            else if (f.Match.IsAutoLocal) node.LocalFiles++;
        }
        foreach (var d in node.Dirs)
        {
            node.FileCount += d.FileCount;
            node.VisibleFiles += d.VisibleFiles;
            node.SharedFiles += d.SharedFiles;
            node.LocalFiles += d.LocalFiles;
        }
        return node;
    }

    private static DateTime SafeWrite(FileSystemInfo info)
    {
        try { return info.LastWriteTime; }
        catch { return default; }
    }

    /// <summary>The icon of a file by what it is: the folder as well as the extension decide (saves/ is
    /// world data whatever the file is called, and a .json under logs/ is still a log).</summary>
    private static string GlyphOf(string rel)
    {
        var top = rel.Split('/')[0];
        if (top.Equals("saves", StringComparison.OrdinalIgnoreCase)) return "";
        if (top.Equals("logs", StringComparison.OrdinalIgnoreCase) || top.Equals("crash-reports", StringComparison.OrdinalIgnoreCase))
            return "";
        return Path.GetExtension(rel).ToLowerInvariant() switch
        {
            ".jar" or ".zip" or ".disabled" => "",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".ico" => "",
            ".dat" or ".dat_old" or ".mca" or ".mcr" or ".nbt" => "",
            ".log" => "",
            _ => ""
        };
    }

    // ── reading ──────────────────────────────────────────────────────────────

    public static string Normalize(string rel)
    {
        var norm = rel.Replace('\\', '/').Trim('/');
        return norm == "." ? "" : norm;
    }

    public static string ParentOf(string rel)
    {
        var norm = Normalize(rel);
        var i = norm.LastIndexOf('/');
        return i < 0 ? "" : norm[..i];
    }

    public DirNode? Find(string dirRel)
    {
        var norm = Normalize(dirRel);
        var node = _root;
        if (norm.Length == 0) return node;
        foreach (var part in norm.Split('/'))
        {
            node = node.Dirs.FirstOrDefault(d => string.Equals(d.Name, part, StringComparison.OrdinalIgnoreCase));
            if (node is null) return null;
        }
        return node;
    }

    /// <summary>The folder itself, or its nearest ancestor that still exists.</summary>
    public string NearestExistingFolder(string dirRel)
    {
        var norm = Normalize(dirRel);
        while (norm.Length > 0 && Find(norm) is null) norm = ParentOf(norm);
        return norm;
    }

    public List<InstanceFileEntry> List(string dirRel, InstanceFilesListing o)
    {
        var node = Find(dirRel);
        var entries = new List<InstanceFileEntry>();
        if (node is null) return entries;
        foreach (var d in node.Dirs)
        {
            if (o.ShowOnlyShared && d.SharedFiles == 0) continue;
            if (o.HideShared && d.IsFullyShared) continue;
            entries.Add(FolderEntry(d));
        }
        foreach (var f in node.Files)
            if (Passes(f, o)) entries.Add(FileEntry(f, f.Name));
        return entries;
    }

    /// <summary>Every file whose path contains the text, wherever it lives, with the path as its name.</summary>
    public List<InstanceFileEntry> Search(string query, InstanceFilesListing o, int cap)
    {
        var entries = new List<InstanceFileEntry>();
        var stack = new Stack<DirNode>();
        stack.Push(_root);
        while (stack.Count > 0 && entries.Count < cap)
        {
            var d = stack.Pop();
            foreach (var f in d.Files)
            {
                if (entries.Count >= cap) break;
                if (f.Rel.Contains(query, StringComparison.OrdinalIgnoreCase) && Passes(f, o))
                    entries.Add(FileEntry(f, f.Rel));
            }
            foreach (var sub in d.Dirs) stack.Push(sub);
        }
        return entries;
    }

    private static bool Passes(FileNode f, InstanceFilesListing o)
    {
        var m = f.Match;
        if (m.IsIgnored && !o.ShowIgnored) return false;
        if (o.ShowOnlyShared && !m.IsAutoShared) return false;
        if (o.HideShared && m.IsAutoShared) return false;
        return true;
    }

    private static InstanceFileEntry FolderEntry(DirNode d)
    {
        var shared = d.IsFullyShared;
        var ignored = d.IsFullyIgnored;
        var local = d.IsFullyLocal;
        return new InstanceFileEntry
        {
            DisplayName = d.Name + "/",
            RelativePath = d.Rel,
            IsFolder = true,
            Glyph = "",
            Modified = d.Modified,
            IsShared = shared,
            IsLocal = local,
            IsIgnored = ignored,
            Badge = shared ? "> shared" : d.SharedFiles > 0 ? "partly shared" : ignored ? "ignored" : local ? "> local" : "",
            NameBrushKey = local ? "InfoBrush" : shared ? "SuccessBrush" : "TextPrimaryBrush"
        };
    }

    private static InstanceFileEntry FileEntry(FileNode f, string displayName) => new()
    {
        DisplayName = displayName,
        RelativePath = f.Rel,
        Badge = f.Match.Badge,
        IsShared = f.Match.IsAutoShared,
        IsLocal = f.Match.IsAutoLocal,
        IsIgnored = f.Match.IsIgnored,
        IsPrivate = f.IsPrivate,
        Glyph = f.Glyph,
        Size = f.Size,
        Modified = f.Modified,
        NameBrushKey = f.Match.IsAutoLocal ? "InfoBrush" : f.Match.IsAutoShared ? "SuccessBrush" : "TextPrimaryBrush"
    };

    public static IEnumerable<InstanceFileEntry> Sorted(IEnumerable<InstanceFileEntry> entries, InstanceFilesSort field, bool descending)
    {
        IOrderedEnumerable<InstanceFileEntry> ordered = entries.OrderByDescending(e => e.IsFolder);
        ordered = (field, descending) switch
        {
            (InstanceFilesSort.Date, false) => ordered.ThenBy(e => e.Modified),
            (InstanceFilesSort.Date, true) => ordered.ThenByDescending(e => e.Modified),
            (InstanceFilesSort.Size, false) => ordered.ThenBy(e => e.Size),
            (InstanceFilesSort.Size, true) => ordered.ThenByDescending(e => e.Size),
            (_, true) => ordered.ThenByDescending(e => e.DisplayName, StringComparer.OrdinalIgnoreCase),
            _ => ordered.ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
        };
        return ordered;
    }
}
