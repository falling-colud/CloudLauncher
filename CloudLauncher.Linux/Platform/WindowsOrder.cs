// Windows hands out what is in a folder sorted by name and finds "a.JAR" for "*.jar"; Linux gives it in any order and tells the two apart.
// The launcher's code was written on Windows and shows some lists just as they come (the worlds of an instance, for one), so in this
// project "Directory" is the class below: the system's own, with Windows' order and matching.
global using Directory = CloudLauncher.Platform.WindowsOrder;
using System.IO.Enumeration;
using Files = System.IO.Directory;

namespace CloudLauncher.Platform;

internal static class WindowsOrder
{
    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        List(path, searchPattern, searchOption, files: true, folders: false);
    public static IEnumerable<string> EnumerateDirectories(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        List(path, searchPattern, searchOption, files: false, folders: true);
    public static IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        List(path, searchPattern, searchOption, files: true, folders: true);
    public static string[] GetFiles(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        [.. EnumerateFiles(path, searchPattern, searchOption)];
    public static string[] GetDirectories(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        [.. EnumerateDirectories(path, searchPattern, searchOption)];
    public static string[] GetFileSystemEntries(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        [.. EnumerateFileSystemEntries(path, searchPattern, searchOption)];

    /// <summary>What <see cref="Files"/> uses for a <see cref="SearchOption"/>: everything, and an unreadable folder is an error.</summary>
    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false, MatchType = MatchType.Win32, ReturnSpecialDirectories = false };

    private readonly record struct Entry(string Name, string Path, bool Folder, bool Wanted);

    /// <summary>One folder's entries by name; which of them are wanted is noted, the folders among the others are still needed to go on.</summary>
    private static List<Entry> Read(string folder, string pattern, bool files, bool folders)
    {
        var all = new FileSystemEnumerable<Entry>(folder, (ref FileSystemEntry e) => new Entry(e.FileName.ToString(), e.ToSpecifiedFullPath(), e.IsDirectory,
            (e.IsDirectory ? folders : files) && FileSystemName.MatchesWin32Expression(pattern, e.FileName, ignoreCase: true)), Everything).ToList();
        all.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name) is var by and not 0 ? by : string.CompareOrdinal(a.Name, b.Name));
        return all;
    }

    private static IEnumerable<string> List(string path, string pattern, SearchOption option, bool files, bool folders)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (pattern.Contains(Path.DirectorySeparatorChar))   // "folder/*.jar"
        {
            path = Path.Join(path, Path.GetDirectoryName(pattern));
            pattern = Path.GetFileName(pattern);
        }
        pattern = pattern is "" or "." or "*.*" ? "*" : FileSystemName.TranslateWin32Expression(pattern);
        var first = Read(path, pattern, files, folders);   // a folder that is not there is an error here, not at the first entry
        return option == SearchOption.TopDirectoryOnly ? first.Where(e => e.Wanted).Select(e => e.Path) : Deep(first, pattern, files, folders);
    }

    /// <summary>A folder's own entries first, then those of the folders in it, as the system's walk goes.</summary>
    private static IEnumerable<string> Deep(List<Entry> first, string pattern, bool files, bool folders)
    {
        var left = new Queue<string>();
        for (var now = first; ; now = Read(left.Dequeue(), pattern, files, folders))
        {
            foreach (var e in now)
            {
                if (e.Folder) left.Enqueue(e.Path);
                if (e.Wanted) yield return e.Path;
            }
            if (left.Count == 0) yield break;
        }
    }

    // ── the rest as it is ────────────────────────────────────────────────────
    public static bool Exists(string? path) => Files.Exists(path);
    public static DirectoryInfo CreateDirectory(string path) => Files.CreateDirectory(path);
    public static void Delete(string path) => Files.Delete(path);
    public static void Delete(string path, bool recursive) => Files.Delete(path, recursive);
    public static void Move(string sourceDirName, string destDirName) => Files.Move(sourceDirName, destDirName);
    public static DateTime GetLastWriteTime(string path) => Files.GetLastWriteTime(path);
    public static DateTime GetLastWriteTimeUtc(string path) => Files.GetLastWriteTimeUtc(path);
    public static DateTime GetCreationTimeUtc(string path) => Files.GetCreationTimeUtc(path);
}
