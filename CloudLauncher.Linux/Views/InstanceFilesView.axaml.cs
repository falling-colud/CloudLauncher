using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The instance page's Files tab (the Windows launcher's Files tab): the instance's <c>game</c> folder in
/// two lists, Game (what is on disk) and Shared (what the rules upload), a summary of the folder, the
/// rules, and Upload. Marking a file shared or ignored writes a rule; renames, deletes and new folders act
/// on the files themselves. Works on this computer's own folder, so it needs neither publishing nor the
/// server.
/// </summary>
public partial class InstanceFilesView : UserControl
{
    private readonly PackDetail _pack;
    private readonly bool _isOwner;
    private CancellationTokenSource? _scanCts;
    private bool _transferring;
    private readonly DispatcherTimer _uploadWatch = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string _lastSummary = "";

    /// <summary>For the XAML previewer only.</summary>
    public InstanceFilesView() : this(null!) { }

    public InstanceFilesView(PackDetail pack)
    {
        InitializeComponent();
        _pack = pack;
        _uploadWatch.Tick += (_, _) => UpdateUploadButton();
        AttachedToVisualTree += (_, _) =>
        {
            _uploadWatch.Start();
            _ = RefreshAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _uploadWatch.Stop();
            _scanCts?.Cancel();
        };
        if (pack is null) return;
        _isOwner = App.State.OwnsPack(pack.Id, pack.OwnerId);

        GameList.HideShared = pack.IsShared;
        SharedList.ShowOnlyShared = true;
        GameList.MenuNeeded += FillGameMenu;
        SharedList.MenuNeeded += FillSharedMenu;
        GameList.Activated += e => EditFile(e);
        SharedList.Activated += e => EditFile(e);
        GameList.DeleteRequested += () => _ = DeleteSelectedAsync(GameList);
        SharedList.DeleteRequested += () => _ = DeleteSelectedAsync(SharedList);
        GameList.RenameRequested += () => _ = RenameSelectedAsync(GameList);
        SharedList.RenameRequested += () => _ = RenameSelectedAsync(SharedList);
        GameList.FilesDropped += paths => _ = DropAsync(GameList, paths, markShared: false);
        SharedList.FilesDropped += paths => _ = DropAsync(SharedList, paths, markShared: true);

        RootHint.Text = "Instance root: " + PackRoot;
        ApplyPermissions();
        UpdateUploadButton();
    }

    private void OnOpenFileManagement(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_pack is not null) FileManagementPage.OpenOn(_pack, FileManagementTab.Files);
    }

    private string PackRoot => App.State.Packs.PackRoot(_pack.Id, _pack.Name);
    private string GameDir => App.State.Packs.GameDir(_pack.Id, _pack.Name);

    /// <summary>Only the owner and collaborators with upload rights change what an instance shares. Actions
    /// on the user's own local files are never gated.</summary>
    private bool CanEditSharing => _pack is not null && (_isOwner || _pack.EffectivePermissions.HasFlag(PackPermissions.UploadShared));

    private const string WhyNoSharing =
        "Only the instance owner and collaborators with upload rights can change what this instance shares.";

    private string AbsolutePathFor(string rel) => Path.Combine(GameDir, rel.Replace('/', Path.DirectorySeparatorChar));

    // ── buttons that depend on who you are ───────────────────────────────────

    private void ApplyPermissions()
    {
        var may = CanEditSharing;
        // Read-only users may still look at the rules.
        RulesButton.IsEnabled = true;
        ToolTip.SetTip(RulesButton, may
            ? "Configure auto-routing rules"
            : "See which files this instance shares. Editing the rules needs upload rights.");
        if (!may) Disable(ApplyButton, WhyNoSharing);
        else if (!_pack.IsShared)
            // Applying rules re-counts what would be uploaded, which is nothing until it is published.
            Disable(ApplyButton, "Rules decide what gets uploaded. Turn on Cloud sync in Options first.");
        else
        {
            ApplyButton.IsEnabled = true;
            ToolTip.SetTip(ApplyButton, "Re-check every file against the rules");
        }
        OpenSharedButton.IsEnabled = _pack.IsShared;
    }

    private static void Disable(Button button, string why)
    {
        button.IsEnabled = false;
        ToolTip.SetTip(button, why);
    }

    /// <summary>The Upload button follows the page's own: it is enabled for a shared instance this person may
    /// upload to, and becomes Cancel Upload while one runs.</summary>
    private void UpdateUploadButton()
    {
        if (_pack is null) return;
        var uploading = InstanceTabHelp.PageOf(this)?.IsUploading == true;
        var may = _pack.IsShared && _pack.EffectivePermissions.HasFlag(PackPermissions.UploadShared);
        UploadButton.IsEnabled = may || uploading;
        UploadText.Text = uploading ? "Cancel Upload" : "Upload to CloudLauncher";
        UploadGlyph.Text = uploading ? "" : "";
        ToolTip.SetTip(UploadButton, uploading
            ? "Stop the upload. Nothing is committed until it finishes."
            : may ? "Upload the files marked shared to CloudLauncher"
            : _pack.IsShared ? "You do not have permission to upload files to this instance."
            : "Turn on Cloud sync in Options before uploading anything.");
    }

    private void OnUpload(object? sender, RoutedEventArgs e)
    {
        InstanceTabHelp.PageOf(this)?.ToggleUpload();
        UpdateUploadButton();
    }

    // ── reading the folder ───────────────────────────────────────────────────

    private void OnRefreshFiles(object? sender, RoutedEventArgs e) => _ = RefreshAsync();

    /// <summary>Reads the folder and its rules off the UI thread, then draws both lists and the summary. A
    /// newer read replaces an older one.</summary>
    private async Task RefreshAsync()
    {
        if (_pack is null) return;
        _scanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scanCts = cts;

        string gameDir, packRoot;
        try
        {
            packRoot = PackRoot;
            gameDir = GameDir;
            Directory.CreateDirectory(gameDir);
        }
        catch (Exception ex)
        {
            AppLog.LogError("packs.file-list", ex);
            InstanceTabHelp.Say("This instance's folder could not be opened. The details are in the launcher log.", error: true);
            return;
        }

        SummaryLabel.Text = _lastSummary.Length == 0 ? "Measuring this instance..." : _lastSummary + " · updating";
        try
        {
            var settings = App.State.Settings;
            var ruleService = App.State.Rules;
            var index = await Task.Run(() =>
            {
                var rules = ruleService.Load(packRoot);
                return InstanceFilesIndex.Scan(gameDir, rules, ruleService, settings, cts.Token);
            }, cts.Token);
            if (cts.IsCancellationRequested) return;

            GameList.HideShared = _pack.IsShared;
            GameList.Show(index);
            SharedList.Show(index);

            if (index.FileCount == 0)
                _lastSummary = "Nothing on disk yet. This instance has not been downloaded or launched.";
            else
            {
                var parts = new List<string> { $"{index.FileCount:N0} file(s)", InstanceTabHelp.FormatInstanceSize(index.TotalBytes) };
                if (index.SharedFileCount > 0) parts.Add($"{index.SharedFileCount:N0} marked shared");
                if (index.Unreadable > 0) parts.Add($"{index.Unreadable:N0} file(s) could not be read");
                _lastSummary = string.Join(" · ", parts);
            }
            SummaryLabel.Text = _lastSummary;
        }
        catch (OperationCanceledException) { /* a newer read owns the lists now */ }
        catch (Exception ex)
        {
            if (cts != _scanCts) return;
            AppLog.LogError("packs.file-summary", ex);
            _lastSummary = "";
            SummaryLabel.Text = "This instance's folder could not be read. The details are in the launcher log.";
        }
    }

    // ── folders ──────────────────────────────────────────────────────────────

    private void OnOpenGame(object? sender, RoutedEventArgs e) => OpenFolder(GameDir);
    private void OnOpenServerOverride(object? sender, RoutedEventArgs e) => OpenFolder(Path.Combine(PackRoot, "server"));

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            if (!SafeLaunch.OpenFolder(path)) InstanceTabHelp.Say("Could not open the folder.", error: true);
        }
        catch (Exception ex) { InstanceTabHelp.Say("Could not open the folder: " + ex.Message, error: true); }
    }

    // ── menus ────────────────────────────────────────────────────────────────

    private void FillGameMenu(ContextMenu menu)
    {
        var any = GameList.SelectedEntries.Count > 0;
        var may = CanEditSharing;
        menu.Items.Add(InstanceTabHelp.Item("Edit File", () => EditFile(GameList.SelectedEntry), "",
            enabled: GameList.SelectedEntry is { IsFolder: false }));
        menu.Items.Add(InstanceTabHelp.Item("Copy to Shared", () => AddQuickRule(RuleAction.Shared, folderMode: false), enabled: may && any,
            tip: may ? null : WhyNoSharing));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Add Rule: > Shared", () => AddQuickRule(RuleAction.Shared, folderMode: false), enabled: may && any,
            tip: may ? null : WhyNoSharing));
        menu.Items.Add(InstanceTabHelp.Item("Add Rule: Ignored", () => AddQuickRule(RuleAction.Ignored, folderMode: false), enabled: may && any,
            tip: may ? null : WhyNoSharing));
        menu.Items.Add(InstanceTabHelp.Item("Add Rule for Parent Folder", () => AddQuickRule(RuleAction.Shared, folderMode: true), enabled: may && any,
            tip: may ? null : WhyNoSharing));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("New Folder...", () => _ = NewFolderAsync(GameList), ""));
        menu.Items.Add(InstanceTabHelp.Item("Rename...", () => _ = RenameSelectedAsync(GameList), "", enabled: any, gesture: "F2"));
        menu.Items.Add(InstanceTabHelp.Item("Copy Full Path", () => _ = CopyPathAsync(GameList), enabled: any));
        menu.Items.Add(InstanceTabHelp.Item("Show in Folder", () => Reveal(GameList), ""));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Delete...", () => _ = DeleteSelectedAsync(GameList), "", danger: true, enabled: any,
            gesture: "Delete"));
    }

    private void FillSharedMenu(ContextMenu menu)
    {
        var any = SharedList.SelectedEntries.Count > 0;
        var may = CanEditSharing;
        menu.Items.Add(InstanceTabHelp.Item("Remove from Shared", () => RemoveFromShared(SharedList.SelectedEntries.Select(e => e.RelativePath).ToList()),
            enabled: may && any, tip: may ? "Stop uploading this file. It stays on this computer." : WhyNoSharing));
        menu.Items.Add(InstanceTabHelp.Item("Edit File", () => EditFile(SharedList.SelectedEntry), "",
            enabled: SharedList.SelectedEntry is { IsFolder: false }));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Rename...", () => _ = RenameSelectedAsync(SharedList), "", enabled: any, gesture: "F2"));
        menu.Items.Add(InstanceTabHelp.Item("Copy Full Path", () => _ = CopyPathAsync(SharedList), enabled: any));
        menu.Items.Add(InstanceTabHelp.Item("Show in Folder", () => Reveal(SharedList), ""));
        menu.Items.Add(new Separator());
        menu.Items.Add(InstanceTabHelp.Item("Delete from Disk...", () => _ = DeleteSelectedAsync(SharedList), "", danger: true,
            enabled: any, tip: "Deletes the file itself, not just its shared rule", gesture: "Delete"));
    }

    /// <summary>Edit file: the desktop opens it with the app it keeps for that kind of file.</summary>
    private void EditFile(InstanceFileEntry? entry)
    {
        if (entry is null || entry.IsFolder) { InstanceTabHelp.Say("Select a file to edit."); return; }
        if (!SafeLaunch.OpenFile(AbsolutePathFor(entry.RelativePath)))
            InstanceTabHelp.Say("Could not open that file.", error: true);
    }

    private async Task CopyPathAsync(InstanceFilesList list)
    {
        if (list.SelectedEntry is not { } entry) { InstanceTabHelp.Say("Select a file first."); return; }
        InstanceTabHelp.Say(await InstanceTabHelp.CopyTextAsync(this, AbsolutePathFor(entry.RelativePath))
            ? "Path copied." : "Could not reach the clipboard.");
    }

    private void Reveal(InstanceFilesList list)
    {
        var dir = GameDir;
        if (list.SelectedEntry is { } entry)
            dir = Path.GetDirectoryName(AbsolutePathFor(entry.RelativePath)) ?? dir;
        OpenFolder(dir);
    }

    // ── rules ────────────────────────────────────────────────────────────────

    private async void OnEditRules(object? sender, RoutedEventArgs e)
    {
        try
        {
            // The rules live in the instance folder, so they open without a server record too.
            await InstanceFilesRulesCard.ShowAsync(PackRoot, _pack.Name, _pack.IsShared ? _pack.Id : null, _isOwner);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("packs.rules", ex);
            InstanceTabHelp.Say("The rules could not be shown: " + ex.Message, error: true);
        }
    }

    private async void OnApplyRules(object? sender, RoutedEventArgs e)
    {
        if (!_pack.IsShared)
        {
            InstanceTabHelp.Say("Turn on Cloud sync in Options first.");
            return;
        }
        try
        {
            var packRoot = PackRoot;
            var gameDir = GameDir;
            var matched = await Task.Run(() =>
            {
                var rules = App.State.Rules.Load(packRoot);
                var all = App.State.Packs.ListRelativeFiles(gameDir);
                return App.State.Rules.Apply(all, rules).Count(t => t.Match.IsAutoShared);
            });
            await RefreshAsync();
            InstanceTabHelp.Say(matched > 0
                ? $"{matched} file(s) in game/ will sync (per rules)."
                : "No files in game/ matched any shared rule.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("packs.rules", ex);
            InstanceTabHelp.Say("The rules could not be applied: " + ex.Message, error: true);
        }
    }

    private void RemoveFromShared(IReadOnlyList<string> relativePaths)
    {
        if (relativePaths.Count == 0) return;
        var packRoot = PackRoot;
        var gameDir = GameDir;
        var rules = App.State.Rules.Load(packRoot);
        foreach (var rel in relativePaths)
        {
            // A folder needs a trailing-slash pattern so the Local rule covers its contents. Inserted
            // first (first match wins) so it overrides a broader parent rule like "mods/" shared.
            var isDir = Directory.Exists(Path.Combine(gameDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            var pattern = isDir ? rel.TrimEnd('/') + "/" : rel;
            rules.RemoveAll(r => string.Equals(r.Pattern.TrimEnd('/'), pattern.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
            rules.Insert(0, new PackRule { Pattern = pattern, Action = RuleAction.Local });
        }
        App.State.Rules.Save(packRoot, rules);
        InstanceTabHelp.Say($"Removed {relativePaths.Count} file(s) from sync.");
        _ = RefreshAsync();
    }

    private void AddQuickRule(RuleAction action, bool folderMode)
    {
        var selected = GameList.SelectedEntries;
        if (selected.Count == 0) { InstanceTabHelp.Say("Select a file first."); return; }

        var packRoot = PackRoot;
        var rules = App.State.Rules.Load(packRoot);
        foreach (var entry in selected)
        {
            var path = entry.RelativePath;
            string pattern;
            if (folderMode)
            {
                var parts = path.Split('/');
                pattern = parts.Length > 1 ? parts[0] + "/" : path;
            }
            // A folder's rule must end in '/' so the matcher covers its contents; without the slash it
            // only matches the folder name itself.
            else pattern = entry.IsFolder ? path.TrimEnd('/') + "/" : path;

            // Match ignoring a trailing slash so re-marking a folder also clears a stale slash-less rule
            // for the same name.
            rules.RemoveAll(r => string.Equals(r.Pattern.TrimEnd('/'), pattern.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
            rules.Insert(0, new PackRule { Pattern = pattern, Action = action });
        }
        App.State.Rules.Save(packRoot, rules);
        var count = selected.Count;
        InstanceTabHelp.Say(action switch
        {
            RuleAction.Shared => $"Marked {count} item(s) as shared.",
            RuleAction.Ignored => $"Marked {count} item(s) as ignored.",
            _ => $"Added rule for {count} item(s)."
        });
        _ = RefreshAsync();
    }

    // ── files: rename, delete, new folder, drops ─────────────────────────────

    /// <summary>Renames one file or folder in place. One at a time; a bulk rename would be another feature.</summary>
    private async Task RenameSelectedAsync(InstanceFilesList list)
    {
        try
        {
            var entries = list.SelectedEntries;
            if (entries.Count == 0) { InstanceTabHelp.Say("Select a file or folder to rename."); return; }
            if (entries.Count > 1) { InstanceTabHelp.Say("Rename works on one item at a time."); return; }

            var entry = entries[0];
            var source = AbsolutePathFor(entry.RelativePath);
            var currentName = Path.GetFileName(source);
            var answer = await InstanceTabHelp.AskTextAsync("Rename", entry.IsFolder ? "New folder name" : "New file name", currentName, "Rename");
            if (answer is null) return;

            var name = answer.Trim();
            if (name.Length == 0 || string.Equals(name, currentName, StringComparison.Ordinal)) return;
            if (name.Any(c => Path.GetInvalidFileNameChars().Contains(c)))
            {
                InstanceTabHelp.Say("That name has characters a file name cannot hold.", error: true);
                return;
            }
            if (!PathSafety.IsSafeFileName(name))
            {
                InstanceTabHelp.Say("That is not allowed as a file name.", error: true);
                return;
            }
            var target = Path.Combine(Path.GetDirectoryName(source) ?? "", name);
            if (File.Exists(target) || Directory.Exists(target))
            {
                InstanceTabHelp.Say($"'{name}' already exists in that folder.", error: true);
                return;
            }

            // Rules match on the path, so renaming a shared file unshares it. Say so, or the next upload
            // will drop it from the server without notice.
            var wasShared = entry.IsShared;
            if (entry.IsFolder) Directory.Move(source, target);
            else File.Move(source, target);
            InstanceTabHelp.Say(wasShared
                ? $"Renamed to {name}. It no longer matches its shared rule. Mark it again if it should still sync."
                : $"Renamed to {name}.");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("packs.files", ex);
            InstanceTabHelp.Say("Could not rename that: " + ex.Message, error: true);
        }
    }

    /// <summary>Deletes the selected files and folders from the instance on disk. Both lists show game/,
    /// so it is the same delete either way; shared files are called out, since the next upload also
    /// removes them for every collaborator.</summary>
    private async Task DeleteSelectedAsync(InstanceFilesList list)
    {
        if (_transferring) return;
        try
        {
            var entries = list.SelectedEntries;
            if (entries.Count == 0) { InstanceTabHelp.Say("Select something to delete."); return; }

            var sharedCount = entries.Count(en => en.IsShared);
            var what = entries.Count == 1 ? $"'{entries[0].DisplayName.TrimEnd('/')}'" : $"{entries.Count} items";
            var message = $"Delete {what} from this instance's game folder? This cannot be undone.";
            if (entries.Any(en => en.IsFolder)) message += "\n\nFolders are deleted with everything inside them.";
            if (sharedCount > 0)
                message += $"\n\n{(sharedCount == entries.Count ? "They are" : $"{sharedCount} of them are")} marked shared. The next upload removes them from the server for everyone.";

            if (!await MainWindow.Current.ConfirmAsync("Delete from Instance", message, "Delete", "Cancel", danger: true)) return;

            _transferring = true;
            InstanceTabHelp.Say("Deleting...");
            var paths = entries.Select(en => en.RelativePath).ToList();
            var root = GameDir;
            var (removed, error) = await Task.Run(() => DeleteEntries(root, paths));
            InstanceTabHelp.Say(error is not null
                ? $"Deleted {removed} item(s), then failed: {error}"
                : $"Deleted {removed} item(s).", error is not null);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("packs.files", ex);
            InstanceTabHelp.Say("Delete failed: " + ex.Message, error: true);
        }
        finally { _transferring = false; }
    }

    private static (int removed, string? error) DeleteEntries(string root, IReadOnlyList<string> relativePaths)
    {
        var removed = 0;
        try
        {
            foreach (var rel in relativePaths)
            {
                if (PathSafety.ResolveInside(root, rel) is not { } abs)
                {
                    AppLog.Log(nameof(InstanceFilesView), $"Skipped deleting an entry that is not a path inside the instance: {rel}");
                    continue;
                }
                if (Directory.Exists(abs)) { Directory.Delete(abs, recursive: true); removed++; }
                else if (File.Exists(abs)) { File.Delete(abs); removed++; }
            }
            return (removed, null);
        }
        catch (Exception ex) { return (removed, ex.Message); }
    }

    /// <summary>Creates a folder inside whichever folder the Game list is showing.</summary>
    private async Task NewFolderAsync(InstanceFilesList list)
    {
        try
        {
            var answer = await InstanceTabHelp.AskTextAsync("New Folder", "Folder name", "", "Create");
            if (answer is null) return;
            var name = answer.Trim();
            if (name.Length == 0) return;
            if (name.Any(c => Path.GetInvalidFileNameChars().Contains(c)))
            {
                InstanceTabHelp.Say("That name has characters a folder name cannot hold.", error: true);
                return;
            }
            if (!PathSafety.IsSafeFileName(name))
            {
                InstanceTabHelp.Say("That is not allowed as a folder name.", error: true);
                return;
            }
            var parentRel = list.CurrentRelativeDir;
            var parent = parentRel.Length == 0 ? GameDir : AbsolutePathFor(parentRel);
            var target = Path.Combine(parent, name);
            if (Directory.Exists(target)) { InstanceTabHelp.Say("That folder already exists.", error: true); return; }
            Directory.CreateDirectory(target);
            InstanceTabHelp.Say($"Created {name}/.");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("packs.files", ex);
            InstanceTabHelp.Say("Could not create that folder: " + ex.Message, error: true);
        }
    }

    /// <summary>Copies files dragged in from the file manager into whichever folder the list is showing.
    /// Dropping onto the Shared list also marks them shared.</summary>
    private async Task DropAsync(InstanceFilesList list, IReadOnlyList<string> sources, bool markShared)
    {
        if (_transferring || sources.Count == 0) return;
        _transferring = true;
        try
        {
            var root = GameDir;
            var rel = markShared ? "" : list.CurrentRelativeDir;
            var destDir = rel.Length == 0 ? root : AbsolutePathFor(rel);
            InstanceTabHelp.Say($"Copying {sources.Count} item(s) in...");
            var (copied, relatives, error) = await Task.Run(() => CopyIn(root, destDir, sources));
            var text = error is not null
                ? $"Copied {copied} item(s), then failed: {error}"
                : $"Copied {copied} item(s) into {(rel.Length == 0 ? "game/" : rel + "/")}.";
            if (markShared && relatives.Count > 0 && CanEditSharing)
            {
                var packRoot = PackRoot;
                var rules = App.State.Rules.Load(packRoot);
                foreach (var r in relatives)
                {
                    rules.RemoveAll(x => string.Equals(x.Pattern.TrimEnd('/'), r.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
                    rules.Insert(0, new PackRule { Pattern = r, Action = RuleAction.Shared });
                }
                App.State.Rules.Save(packRoot, rules);
                text += " Marked shared.";
            }
            InstanceTabHelp.Say(text, error is not null);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("packs.files", ex);
            InstanceTabHelp.Say("Could not copy those files in: " + ex.Message, error: true);
        }
        finally { _transferring = false; }
    }

    private static (int copied, List<string> relatives, string? error) CopyIn(string destRoot, string destDir, IReadOnlyList<string> sources)
    {
        var copied = 0;
        var relatives = new List<string>();
        try
        {
            Directory.CreateDirectory(destDir);
            foreach (var source in sources)
            {
                if (Directory.Exists(source))
                {
                    var targetFolder = Path.Combine(destDir, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar)));
                    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                    {
                        var target = Path.Combine(targetFolder, Path.GetRelativePath(source, file));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(file, target, overwrite: true);
                        relatives.Add(Path.GetRelativePath(destRoot, target).Replace('\\', '/'));
                        copied++;
                    }
                }
                else if (File.Exists(source))
                {
                    var target = Path.Combine(destDir, Path.GetFileName(source));
                    File.Copy(source, target, overwrite: true);
                    relatives.Add(Path.GetRelativePath(destRoot, target).Replace('\\', '/'));
                    copied++;
                }
            }
            return (copied, relatives, null);
        }
        catch (Exception ex) { return (copied, relatives, ex.Message); }
    }
}
