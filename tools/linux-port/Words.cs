namespace LinuxPort;

/// <summary>The few texts that name a part of Windows and what the Linux launcher says instead. Every other word stays the Windows
/// launcher's own. A text that no page has any more is a warning, so that a changed one on Windows is not missed here.</summary>
internal static class Words
{
    private static readonly (string Windows, string Linux)[] All =
    [
        ("in Explorer", "in the file manager"),
        ("Could not open Explorer", "Could not open the file manager"),
        ("\"Explorer could not", "\"The file manager could not"),
        ("\"Explorer would not", "\"The file manager would not"),
        ("Open with Windows", "Open with Desktop"),
        ("Windows would not open that.", "The desktop would not open that."),
        ("Windows could not open that file.", "The desktop could not open that file."),
        ("goes to the Recycle Bin", "goes to the trash"),
        ("is in the Recycle Bin", "is in the trash"),
        ("a name Windows does not allow.", "a name that is not allowed."),
        ("Windows does not allow that as a file name.", "That is not allowed as a file name."),
        ("Windows will not allow that as a file name.", "That is not allowed as a file name."),
        ("Windows will not allow that as a folder name.", "That is not allowed as a folder name."),
        ("characters Windows will not allow in a", "characters that are not allowed in a"),
        ("Windows will not allow their names here.", "their names are not allowed here."),
        ("path Windows allows inside", "path allowed inside"),
        ("folder name Windows allows inside", "folder name allowed inside"),
        ("a name Windows allows inside", "a name allowed inside"),
        ("Windows would not let the launcher read that file.", "The system would not let the launcher read that file."),
        ("Kept encrypted for your Windows account on this PC.", "Kept in a private file on this PC."),
        ("instead of the Windows icons", "instead of smooth icons"),
        ("Windows version: ", "System: "),
        ("Browse for java.exe...", "Browse for java..."),
        ("Java executable (java.exe, javaw.exe)|java.exe;javaw.exe|", "Java executable (java)|java|"),
    ];

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Found = new();

    public static string Apply(string text)
    {
        foreach (var (from, to) in All)
            if (text.Contains(from, StringComparison.Ordinal))
            {
                Found[from] = true;
                text = text.Replace(from, to, StringComparison.Ordinal);
            }
        return text;
    }

    /// <summary>Only after a run over every page.</summary>
    public static void Report()
    {
        foreach (var (from, _) in All)
            if (!Found.ContainsKey(from)) Program.Warnings.Add($"Words.cs: no page says \"{from}\" any more");
    }
}
