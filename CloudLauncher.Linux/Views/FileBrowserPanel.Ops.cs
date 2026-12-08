using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>One line of a content search.</summary>
public sealed class FileContentHit
{
    public string RelativePath { get; init; } = "";
    public string FullPath { get; init; } = "";
    public string Line { get; init; } = "";
    public int LineNumber { get; init; }
    public string LineLabel => $"line {LineNumber}";
}

/// <summary>One batch of deleted files in the instance's .trash.</summary>
public sealed class FileTrashBatch
{
    public string Directory { get; init; } = "";
    public DateTime TakenLocal { get; init; }
    public int FileCount { get; init; }
    public long Bytes { get; init; }
    public string Summary { get; init; } = "";
    public string WhenLabel => TakenLocal == default ? "" : TakenLocal.ToString("g");
    public string SizeLabel => ConfigHubService.FormatSize(Bytes);
}

// The file operations of the file manager: create, rename, delete and the trash, import and drops, move,
// zip and unzip, copy to other instances.
public partial class FileBrowserPanel
{
    /// <summary>Re-reads after an operation. The Linux index has no per-folder patch, so the whole folder is read again.</summary>
    private Task RescanAsync() => RefreshAsync();

    // ── create ───────────────────────────────────────────────────────────────

    /// <summary>Creates a file in the open folder and opens it in the editor. Accepts a relative path as well as a
    /// name (jei/jei-client.ini); paths that would leave the instance, such as .., are refused.</summary>
    private async void OnNewFile()
    {
        if (!RequireWrite()) return;
        var pane = _activePane;
        var root = PaneRoot(pane);
        var parentRel = pane.CurrentRelativeDir;
        var name = await InstanceTabsUi.PromptAsync("New File", parentRel.Length == 0 ? "File name" : $"File name, inside {parentRel}/", "", "Create");
        if (string.IsNullOrWhiteSpace(name)) return;

        name = name.Trim().Replace('\\', '/');
        if (name.Split('/').Any(part => part == ".."))
        {
            Status("A path with '..' in it would land outside this instance.");
            return;
        }
        var rel = parentRel.Length == 0 ? name : $"{parentRel}/{name}";
        if (PathSafety.ResolveInside(root, rel.TrimEnd('/')) is not { } full)
        {
            Status("That is not a file name or path allowed inside this instance.");
            return;
        }
        try
        {
            if (name.EndsWith('/'))
            {
                Directory.CreateDirectory(full);
                Status($"Created {rel}");
            }
            else
            {
                if (File.Exists(full)) { Status($"'{name}' already exists."); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "");
                Status($"Created {rel}");
                if (OpenInEditorTab is { } open) open(full);
            }
            await RescanAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.new", ex);
            Status("Could not create that file. The details are in the launcher log.");
        }
    }

    private async void OnNewFolder()
    {
        if (!RequireWrite()) return;
        var pane = _activePane;
        var root = PaneRoot(pane);
        var parentRel = pane.CurrentRelativeDir;
        var name = await InstanceTabsUi.PromptAsync("New Folder", parentRel.Length == 0 ? "Folder name" : $"Folder name, inside {parentRel}/", "", "Create");
        if (string.IsNullOrWhiteSpace(name)) return;

        name = name.Trim();
        if (name.Any(c => Path.GetInvalidFileNameChars().Contains(c)))
        {
            Status("That name has characters a folder name cannot hold.");
            return;
        }
        if (!PathSafety.IsSafeFileName(name))
        {
            Status("That is not allowed as a folder name.");
            return;
        }
        try
        {
            var target = FolderInside(root, parentRel) is { } parent ? PathSafety.ResolveFileName(parent, name) : null;
            if (target is null) { Status("That folder would not be inside this instance."); return; }
            if (Directory.Exists(target)) { Status("That folder already exists."); return; }
            Directory.CreateDirectory(target);
            Status($"Created {name}/");
            await RescanAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.new-folder", ex);
            Status("Could not create that folder. The details are in the launcher log.");
        }
    }

    // ── rename ───────────────────────────────────────────────────────────────

    /// <summary>Renames one file or folder in place. Single selection only; a bulk rename is a different feature.</summary>
    private async Task RenameSelectedAsync(FileFolderPane view)
    {
        if (!RequireWrite()) return;
        try
        {
            var entries = view.SelectedEntries;
            if (entries.Count == 0) { Status("Select a file or folder to rename."); return; }
            if (entries.Count > 1) { Status("Rename works on one item at a time."); return; }

            var entry = entries[0];
            var source = AbsolutePathFor(view, entry.RelativePath);
            if (source is null) { Status("That path is not inside this instance."); return; }
            var currentName = Path.GetFileName(source);

            var name = await InstanceTabsUi.PromptAsync("Rename", entry.IsFolder ? "New folder name" : "New file name", currentName, "Rename");
            if (name is null) return;
            name = name.Trim();
            if (name.Length == 0 || string.Equals(name, currentName, StringComparison.Ordinal)) return;
            if (name.Any(c => Path.GetInvalidFileNameChars().Contains(c)))
            {
                Status("That name has characters a file name cannot hold.");
                return;
            }
            if (PathSafety.ResolveFileName(Path.GetDirectoryName(source)!, name) is not { } target)
            {
                Status(entry.IsFolder ? "That is not allowed as a folder name." : "That is not allowed as a file name.");
                return;
            }
            if (File.Exists(target) || Directory.Exists(target))
            {
                Status($"'{name}' already exists in that folder.");
                return;
            }
            // Rules match on the path, so renaming a shared file unshares it. Say so before the next upload drops it.
            var wasShared = entry.IsShared;
            if (entry.IsFolder) Directory.Move(source, target);
            else File.Move(source, target);
            Status(wasShared
                ? $"Renamed to {name}. It no longer matches its shared rule. Mark it again if it should still sync."
                : $"Renamed to {name}.");
            await RescanAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.rename", ex);
            Status("Could not rename that. The details are in the launcher log.");
        }
    }

    // ── delete (to .trash) ───────────────────────────────────────────────────

    private async void OnBulkDelete(object? sender, RoutedEventArgs e)
    {
        if (!RequireWrite() || !RequireIdle()) return;
        var view = _activePane;
        var entries = view.SelectedEntries;
        if (entries.Count == 0) { Status("Select something to delete."); return; }

        var sharedCount = entries.Count(en => en.IsShared);
        var what = entries.Count == 1 ? $"'{entries[0].DisplayName.TrimEnd('/')}'" : $"{entries.Count} items";
        var message = $"Move {what} out of this instance?";
        if (entries.Any(en => en.IsFolder)) message += "\n\nFolders go with everything inside them.";
        if (sharedCount > 0)
            message += $"\n\n{(sharedCount == entries.Count ? "They are" : $"{sharedCount} of them are")} marked shared. The next upload removes them from the server for everyone.";
        message += "\n\nThey go to this instance's .trash folder, so 'Recently Deleted' can put them back until you empty it.";
        if (!await MainWindow.Current.ConfirmAsync("Delete from Instance", message, "Delete", "Cancel", danger: true)) return;

        var root = PaneRoot(view);
        var paths = entries.Select(en => en.RelativePath).ToList();
        // Invariant: ReadTrash parses this folder name with InvariantCulture to date the batch.
        var batch = Path.Combine(TrashDir(), TimeFormat.StampNow());

        SetBusy(true, "Deleting...");
        try
        {
            var (moved, error) = await Task.Run(() => MoveToTrash(root, paths, batch));
            Status(error is not null
                ? $"Moved {moved} item(s) to .trash, then failed. The details are in the launcher log."
                : $"Moved {moved} item(s) to .trash. Use 'Recently Deleted' to put them back.");
            if (error is not null) AppLog.Log("files", "Delete failed: " + error);
            await RescanAsync();
            UpdateTrashButton();
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.delete", ex);
            Status("Delete failed. The details are in the launcher log.");
        }
        finally { SetBusy(false); }
    }

    /// <summary>Moves entries into a timestamped trash batch, keeping their path under the root so a restore
    /// knows where each one came from. A move on the same volume is a rename, so trashing saves/ is instant.</summary>
    private static (int moved, string? error) MoveToTrash(string root, IReadOnlyList<string> relativePaths, string batchDir)
    {
        var moved = 0;
        try
        {
            foreach (var rel in relativePaths)
            {
                var source = PathSafety.ResolveInside(root, rel);
                var target = PathSafety.ResolveInside(batchDir, rel);
                if (source is null || target is null)
                {
                    AppLog.Log("files", $"Left '{rel}' alone: it is not a path inside the instance.");
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (Directory.Exists(source)) { Directory.Move(source, target); moved++; }
                else if (File.Exists(source)) { File.Move(source, target, overwrite: true); moved++; }
            }
            return (moved, null);
        }
        catch (Exception ex) { return (moved, ex.Message); }
    }

    // ── recently deleted ─────────────────────────────────────────────────────

    private void UpdateTrashButton()
    {
        var count = 0;
        try
        {
            var dir = TrashDir();
            if (Directory.Exists(dir)) count = Directory.EnumerateDirectories(dir).Count();
        }
        catch { /* an unreadable .trash is not worth a message */ }
        TrashButtonLabel.Text = count > 0 ? $"Recently Deleted ({count})" : "Recently Deleted";
    }

    private void OnToggleTrash(object? sender, RoutedEventArgs e)
    {
        if (TrashPanel.IsVisible) { ShowPanes(); return; }
        _ = ShowTrashAsync();
    }

    private async Task ShowTrashAsync()
    {
        TrashList.ItemsSource = null;
        TrashSub.Text = "Reading...";
        TrashEmpty.IsVisible = false;
        PaneGrid.IsVisible = false;
        SearchResultsPanel.IsVisible = false;
        TrashPanel.IsVisible = true;

        var dir = TrashDir();
        var batches = await Task.Run(() => ReadTrash(dir));
        TrashList.ItemsSource = batches;
        TrashSub.Text = batches.Count == 0
            ? "Deleting from this page puts files here first."
            : $"{batches.Count} batch(es) · {ConfigHubService.FormatSize(batches.Sum(b => b.Bytes))} still on disk";
        TrashEmpty.IsVisible = batches.Count == 0;
        TrashEmpty.Text = batches.Count == 0
            ? "Nothing has been deleted from this instance yet. Anything you delete here lands in .trash and can be put back until you empty it."
            : "";
        UpdateTrashSelectionState();
    }

    /// <summary>Reads the trash batches, newest first. The time comes from the folder name: moved files keep their
    /// own last-write times, so timestamps say nothing about when they were deleted.</summary>
    private static List<FileTrashBatch> ReadTrash(string trashDir)
    {
        var batches = new List<FileTrashBatch>();
        if (!Directory.Exists(trashDir)) return batches;
        foreach (var dir in Directory.EnumerateDirectories(trashDir))
        {
            var name = Path.GetFileName(dir);
            DateTime.TryParseExact(name, "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var taken);
            var files = new List<string>();
            long bytes = 0;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    files.Add(Path.GetRelativePath(dir, file).Replace('\\', '/'));
                    try { bytes += new FileInfo(file).Length; } catch { /* vanished */ }
                }
            }
            catch { continue; }
            var summary = files.Count switch { 0 => "(empty)", 1 => files[0], _ => $"{files[0]} and {files.Count - 1} more" };
            batches.Add(new FileTrashBatch { Directory = dir, TakenLocal = taken, FileCount = files.Count, Bytes = bytes, Summary = summary });
        }
        return batches.OrderByDescending(b => b.TakenLocal).ThenByDescending(b => b.Directory, StringComparer.Ordinal).ToList();
    }

    private void UpdateTrashSelectionState()
    {
        var any = TrashList.SelectedItems?.Count > 0;
        if (!_canWrite) return;   // already disabled with a reason
        TrashRestoreButton.IsEnabled = any;
        TrashPurgeButton.IsEnabled = any;
        ToolTip.SetTip(TrashRestoreButton, any ? "Move these files back where they came from." : "Pick a batch to put back.");
        ToolTip.SetTip(TrashPurgeButton, any ? "Delete these files from the disk. There is no undo after this." : "Pick a batch to delete for good.");
    }

    private async void OnRestoreFromTrash(object? sender, RoutedEventArgs e)
    {
        if (!RequireWrite() || !RequireIdle()) return;
        var batches = TrashList.SelectedItems?.OfType<FileTrashBatch>().ToList() ?? [];
        if (batches.Count == 0) { Status("Pick a batch to put back."); return; }
        var gameDir = GameDir();
        SetBusy(true, "Putting files back...");
        try
        {
            var (restored, skipped) = await Task.Run(() =>
            {
                var back = 0;
                var kept = 0;
                foreach (var batch in batches)
                {
                    foreach (var file in Directory.EnumerateFiles(batch.Directory, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(batch.Directory, file);
                        if (PathSafety.ResolveInside(gameDir, rel) is not { } target) { kept++; continue; }
                        // Don't restore over a file that now exists; that is the copy the user has been using.
                        if (File.Exists(target)) { kept++; continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        try { File.Move(file, target); back++; } catch { kept++; }
                    }
                    try { if (!Directory.EnumerateFileSystemEntries(batch.Directory).Any()) Directory.Delete(batch.Directory, true); }
                    catch { /* leave the husk; the purge sweeps it */ }
                }
                return (back, kept);
            });
            Status(skipped > 0
                ? $"Put {restored} file(s) back · {skipped} left in .trash because a file of that name is there now."
                : $"Put {restored} file(s) back.");
            AppLog.Log("files", $"Restored {restored} file(s) from .trash in {_pack.Name}.");
            await RefreshAsync();
            await ShowTrashAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.restore", ex);
            Status("Could not put those back. The details are in the launcher log.");
        }
        finally { SetBusy(false); }
    }

    private async void OnPurgeTrash(object? sender, RoutedEventArgs e)
    {
        if (!RequireWrite() || !RequireIdle()) return;
        var batches = TrashList.SelectedItems?.OfType<FileTrashBatch>().ToList() ?? [];
        if (batches.Count == 0) { Status("Pick a batch to delete for good."); return; }
        var files = batches.Sum(b => b.FileCount);
        var bytes = batches.Sum(b => b.Bytes);
        if (!await MainWindow.Current.ConfirmAsync("Delete for Good",
                $"Permanently delete {files} file(s) ({ConfigHubService.FormatSize(bytes)}) from this instance's .trash?\n\n" +
                "This is the last copy. Nothing puts them back afterwards.", "Delete for Good", "Cancel", danger: true))
            return;
        SetBusy(true, "Emptying...");
        try
        {
            await Task.Run(() =>
            {
                foreach (var batch in batches)
                {
                    try { Directory.Delete(batch.Directory, recursive: true); }
                    catch (Exception ex) { AppLog.Log("files", $"Could not empty {batch.Directory}: {ex.Message}"); }
                }
            });
            Status($"Deleted {files} file(s) for good.");
            UpdateTrashButton();
            await ShowTrashAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.purge", ex);
            Status("Could not empty that. The details are in the launcher log.");
        }
        finally { SetBusy(false); }
    }

    // ── import, drag-drop ────────────────────────────────────────────────────

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        if (!RequireWrite() || !RequireIdle()) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Copy files into this instance",
            AllowMultiple = true
        });
        var files = picked.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (files.Count == 0) return;
        var pane = _activePane;
        var root = PaneRoot(pane);
        var destDir = FolderInside(root, pane.CurrentRelativeDir);
        if (destDir is null) { Status("That folder is not inside this instance."); return; }
        await CopyInAsync(pane, root, destDir, pane.CurrentRelativeDir, files);
    }

    private async void OnExternalFilesDropped(FileFolderPane view, IReadOnlyList<string> sources)
    {
        if (!RequireWrite() || !RequireIdle()) return;
        var root = PaneRoot(view);
        var destDir = FolderInside(root, view.CurrentRelativeDir);
        if (destDir is null) { Status("That folder is not inside this instance."); return; }
        await CopyInAsync(view, root, destDir, view.CurrentRelativeDir, sources);
    }

    private async Task CopyInAsync(FileFolderPane view, string destRoot, string destDir, string destRelativeDir, IReadOnlyList<string> sources)
    {
        SetBusy(true, $"Copying {sources.Count} item(s) in...");
        try
        {
            var paths = sources.ToList();
            var (copied, skipped, relatives, error) = await Task.Run(() => CopyExternalEntries(destRoot, destDir, paths));
            var text = error is not null
                ? $"Copied {copied} item(s), then failed. The details are in the launcher log."
                : $"Copied {copied} item(s) into {(destRelativeDir.Length == 0 ? "the instance root" : destRelativeDir + "/")}."
                  + (skipped > 0 ? $" {skipped} left out: their names are not allowed here. See the launcher log." : "");
            if (error is not null) AppLog.Log("files", "Import failed: " + error);
            Status(text);
            // Only the sync-preview pane means "share this"; a drop on the left is just a copy.
            if (view.ShowOnlyShared && relatives.Count > 0 && _canWrite) WriteRules(relatives, RuleAction.Shared, text + " Marked shared.");
            else await RescanAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.import", ex);
            Status("Could not copy those files in. The details are in the launcher log.");
        }
        finally { SetBusy(false); }
    }

    /// <summary>Copies dropped files and folders into destDir, returning their paths relative to destRoot so the caller
    /// can write rules for them. Every name is checked, since a drop can come from anywhere.</summary>
    private static (int copied, int skipped, List<string> relatives, string? error) CopyExternalEntries(
        string destRoot, string destDir, IReadOnlyList<string> sources)
    {
        var copied = 0;
        var skipped = 0;
        var relatives = new List<string>();
        try
        {
            Directory.CreateDirectory(destDir);
            foreach (var source in sources)
            {
                if (Directory.Exists(source))
                {
                    var folderName = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (PathSafety.ResolveFileName(destDir, folderName) is not { } targetFolder)
                    {
                        AppLog.Log("files", $"Left {source} out: its name cannot be used inside the instance.");
                        skipped++;
                        continue;
                    }
                    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                    {
                        if (PathSafety.ResolveInside(targetFolder, Path.GetRelativePath(source, file)) is not { } target)
                        {
                            AppLog.Log("files", $"Left {file} out: its name cannot be used inside the instance.");
                            skipped++;
                            continue;
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(file, target, overwrite: true);
                        relatives.Add(Path.GetRelativePath(destRoot, target).Replace('\\', '/'));
                        copied++;
                    }
                }
                else if (File.Exists(source))
                {
                    if (PathSafety.ResolveFileName(destDir, Path.GetFileName(source)) is not { } target)
                    {
                        AppLog.Log("files", $"Left {source} out: its name cannot be used inside the instance.");
                        skipped++;
                        continue;
                    }
                    File.Copy(source, target, overwrite: true);
                    relatives.Add(Path.GetRelativePath(destRoot, target).Replace('\\', '/'));
                    copied++;
                }
            }
            return (copied, skipped, relatives, null);
        }
        catch (Exception ex) { return (copied, skipped, relatives, ex.Message); }
    }

    /// <summary>A drop from one pane onto the other. Both panes are views of game/, so nothing moves: onto Shared is
    /// "share these", onto Game is "stop sharing these", the same rules the Share button writes.</summary>
    private void OnPaneDropped(FileFolderPane source, FileFolderPane target, IReadOnlyList<string> relativePaths)
    {
        if (!RequireWrite()) return;
        if (relativePaths.Count == 0) return;
        if (_serverMode) { Status("Use 'Move to Folder...' to move files between the instance and its server folder."); return; }
        if (ReferenceEquals(target, SharedView) && !ReferenceEquals(source, SharedView))
            WriteRules(relativePaths, RuleAction.Shared, $"Marked {relativePaths.Count} item(s) as shared. Nothing moved. They upload from where they are.");
        else if (ReferenceEquals(target, GameView) && ReferenceEquals(source, SharedView))
            WriteRules(relativePaths, RuleAction.Local, $"Removed {relativePaths.Count} item(s) from sync. They stay on this computer.");
    }

    // ── move ─────────────────────────────────────────────────────────────────

    private async void OnBulkMove(object? sender, RoutedEventArgs e)
    {
        if (!RequireWrite() || !RequireIdle()) return;
        var view = _activePane;
        var entries = view.SelectedEntries;
        if (entries.Count == 0) { Status("Select something to move."); return; }
        var target = await InstanceTabsUi.PromptAsync("Move to Folder", "Folder, relative to this instance (e.g. mods/disabled)", view.CurrentRelativeDir, "Move");
        if (string.IsNullOrWhiteSpace(target)) return;
        var rel = target.Trim().Replace('\\', '/').Trim('/');
        if (rel.Split('/').Any(p => p == ".."))
        {
            Status("A path with '..' in it would land outside this instance.");
            return;
        }
        await MoveEntriesAsync(view, entries.Select(en => en.RelativePath).ToList(), rel);
    }

    /// <summary>Moves paths into a folder under the same root. The Move prompt and a drop onto a folder row both end here.</summary>
    private async Task MoveEntriesAsync(FileFolderPane view, IReadOnlyList<string> paths, string destRel)
    {
        if (!RequireWrite() || !RequireIdle()) return;
        if (paths.Count == 0) return;
        var root = PaneRoot(view);
        var rel = destRel.Trim().Replace('\\', '/').Trim('/');
        var destDir = FolderInside(root, rel);
        if (destDir is null) { Status("That folder is not inside this instance."); return; }
        SetBusy(true, "Moving...");
        try
        {
            var (moved, skipped, error) = await Task.Run(() =>
            {
                var done = 0;
                var kept = 0;
                try
                {
                    Directory.CreateDirectory(destDir);
                    foreach (var path in paths)
                    {
                        var source = PathSafety.ResolveInside(root, path);
                        var dest = source is null ? null : PathSafety.ResolveFileName(destDir, Path.GetFileName(source));
                        if (source is null || dest is null)
                        {
                            AppLog.Log("files", $"Left '{path}' where it is: it is not a path inside the instance.");
                            kept++;
                            continue;
                        }
                        if (string.Equals(source, dest, StringComparison.Ordinal)) { kept++; continue; }
                        if (File.Exists(dest) || Directory.Exists(dest)) { kept++; continue; }
                        if (Directory.Exists(source)) Directory.Move(source, dest);
                        else if (File.Exists(source)) File.Move(source, dest);
                        done++;
                    }
                    return (done, kept, (string?)null);
                }
                catch (Exception ex) { return (done, kept, ex.Message); }
            });
            if (error is not null) AppLog.Log("files", "Move failed: " + error);
            Status(error is not null
                ? $"Moved {moved} item(s), then failed. The details are in the launcher log."
                : skipped > 0
                    ? $"Moved {moved} item(s) · {skipped} skipped, something of that name is already there."
                    : $"Moved {moved} item(s) into {(rel.Length == 0 ? "the instance root" : rel + "/")}.");
            await RescanAsync();
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.move", ex);
            Status("Could not move those. The details are in the launcher log.");
        }
        finally { SetBusy(false); }
    }

    // ── zip / unzip ──────────────────────────────────────────────────────────

    private async void OnBulkZip(object? sender, RoutedEventArgs e)
    {
        if (!RequireIdle()) return;
        var view = _activePane;
        var entries = view.SelectedEntries;
        if (entries.Count == 0) { Status("Select what should go in the zip."); return; }
        var root = PaneRoot(view);
        var suggested = entries.Count == 1
            ? Path.GetFileNameWithoutExtension(entries[0].DisplayName.TrimEnd('/')) + ".zip"
            : $"{Slug(_pack.Name)}-files.zip";
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the selection as a zip",
            SuggestedFileName = suggested,
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType("Zip archive") { Patterns = ["*.zip"] }]
        });
        if (file?.TryGetLocalPath() is not { } destination) return;
        var paths = entries.Select(en => en.RelativePath).ToList();
        await RunLongAsync($"Zipping {paths.Count} item(s)", async (job, report) =>
        {
            var written = await Task.Run(() => WriteZip(root, paths, destination, report, job.Token), job.Token);
            Status($"Wrote {written} file(s) to {Path.GetFileName(destination)}.");
            AppLog.Log("files", $"Zipped {written} file(s) from {_pack.Name} to {destination}.");
        });
    }

    private static int WriteZip(string root, IReadOnlyList<string> relativePaths, string destination, IProgress<string> report, CancellationToken ct)
    {
        var items = new List<(string Full, string Entry)>();
        foreach (var rel in relativePaths)
        {
            if (PathSafety.ResolveInside(root, rel) is not { } abs)
            {
                report.Report($"skipped {rel}: it is not a path inside the instance");
                continue;
            }
            if (Directory.Exists(abs))
            {
                foreach (var file in Directory.EnumerateFiles(abs, "*", SearchOption.AllDirectories))
                    items.Add((file, Path.GetRelativePath(root, file).Replace('\\', '/')));
            }
            else if (File.Exists(abs)) items.Add((abs, rel));
        }
        using var stream = new FileStream(destination, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        var done = 0;
        foreach (var (full, entryName) in items)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                archive.CreateEntryFromFile(full, entryName, CompressionLevel.Optimal);
                done++;
            }
            catch (Exception ex) { report.Report($"skipped {entryName}: {ex.Message}"); continue; }
            if (done % 25 == 0) report.Report($"{done} of {items.Count} file(s)");
        }
        return done;
    }

    private async void OnExtractHere()
    {
        if (!RequireWrite() || !RequireIdle()) return;
        var view = _activePane;
        var entry = view.SelectedEntries.FirstOrDefault(en => !en.IsFolder && en.RelativePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (entry is null) { Status("Select a .zip to extract."); return; }
        var root = PaneRoot(view);
        var zipPath = AbsolutePathFor(view, entry.RelativePath);
        // The folder is named after the zip, so a zip called "...zip" would otherwise name the folder above it.
        var targetDir = zipPath is null ? null : PathSafety.ResolveFileName(Path.GetDirectoryName(zipPath)!, Path.GetFileNameWithoutExtension(zipPath));
        if (zipPath is null || targetDir is null)
        {
            Status("That zip's name does not make a folder name allowed inside this instance.");
            return;
        }
        var targetRel = Path.GetRelativePath(root, targetDir).Replace('\\', '/');
        if (!await MainWindow.Current.ConfirmAsync("Extract Here",
                $"Extract {Path.GetFileName(zipPath)} into {targetRel}/ inside this instance?\n\nFiles already there with the same names are overwritten.",
                "Extract", "Cancel"))
            return;

        await RunLongAsync($"Extracting {Path.GetFileName(zipPath)}", async (job, report) =>
        {
            var (count, skipped) = await Task.Run(() =>
            {
                using var archive = ZipFile.OpenRead(zipPath);
                // Refused before anything is written: more entries, or more unpacked bytes, than a real archive holds.
                if (SafeZip.CheckLimits(archive.Entries) is { } tooBig)
                    throw new InvalidDataException($"Refused to unpack {Path.GetFileName(zipPath)}: {tooBig}.");
                Directory.CreateDirectory(targetDir);
                var done = 0;
                var left = new List<string>();
                foreach (var archiveEntry in archive.Entries)
                {
                    job.Token.ThrowIfCancellationRequested();
                    var rel = archiveEntry.FullName.Replace('\\', '/');
                    while (rel.StartsWith("./", StringComparison.Ordinal)) rel = rel[2..];
                    if (rel.Length == 0 || rel.EndsWith('/')) continue;
                    // Entry names can contain "../", a drive or a reserved name (zip slip).
                    var target = PathSafety.ResolveInside(targetDir, rel);
                    var problem = target is null ? "it points outside the folder" : SafeZip.CheckEntry(archiveEntry);
                    if (target is not null && problem is null)
                    {
                        try
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            SafeZip.ExtractToFile(archiveEntry, target, overwrite: true);
                            done++;
                            if (done % 25 == 0) report.Report($"{done} file(s)");
                            continue;
                        }
                        catch (InvalidDataException ex) { problem = ex.Message; }
                    }
                    report.Report($"refused {archiveEntry.FullName}: {problem}");
                    left.Add($"{archiveEntry.FullName} ({problem})");
                }
                return (done, left);
            }, job.Token);
            Status($"Extracted {count} file(s) into {targetRel}/." + (skipped.Count > 0 ? $" {skipped.Count} left out, see the launcher log." : ""));
            AppLog.Log("files", $"Extracted {zipPath} into {targetDir} ({count} file(s)).");
            if (skipped.Count > 0)
                AppLog.Log("files", $"Left {skipped.Count} entr(ies) of {zipPath} out: " + string.Join(", ", skipped.Take(10)) + (skipped.Count > 10 ? ", ..." : ""));
            await RescanAsync();
        });
    }

    // ── copy to other instances ──────────────────────────────────────────────

    private async void OnBulkCopyToInstances(object? sender, RoutedEventArgs e)
    {
        if (!RequireIdle()) return;
        if (_serverMode) { Status("Files in the server-override folder have no matching place in another instance."); return; }
        var view = _activePane;
        var entries = view.SelectedEntries;
        if (entries.Count == 0) { Status("Select what to copy."); return; }

        var root = PaneRoot(view);
        var paths = new List<string>();
        foreach (var entry in entries)
        {
            var abs = AbsolutePathFor(view, entry.RelativePath);
            if (abs is null) continue;
            if (entry.IsFolder)
            {
                if (!Directory.Exists(abs)) continue;
                foreach (var file in Directory.EnumerateFiles(abs, "*", SearchOption.AllDirectories))
                    paths.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
            }
            else paths.Add(entry.RelativePath);
        }
        paths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0) { Status("Nothing in that selection is a file."); return; }

        SetBusy(true, "Reading the other instances...");
        List<PackSummary> targets;
        try
        {
            targets = (await App.State.Api.ListPacksAsync())
                .Where(p => p.Id != _packId && !App.State.Settings.IsPackHidden(p.Id))
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            AppLog.LogError("files.copy-targets", ex);
            Status("Could not read the instance list. The details are in the launcher log.");
            return;
        }
        finally { SetBusy(false); }

        if (targets.Count == 0)
        {
            await MessageCard.AlertAsync(MainWindow.Current, "Nowhere to Copy To",
                "There is only one instance, so there is no other instance to copy these files into.");
            return;
        }
        var card = new ConfigCopyCard(_pack.Name, paths, targets);
        await MainWindow.Current.ShowCardAsync(card, card.Completion, card.Close);
        if (card.ChosenTargets is not { Count: > 0 } chosen) return;

        var preview = card.Preview;
        var shared = preview?.SharedPacks.Where(name => chosen.Any(t => t.Name == name)).ToList() ?? [];
        var overwriting = preview?.Items.Count(i => i.Exists && chosen.Any(t => t.Id == i.PackId)) ?? 0;
        var message =
            $"Copy {paths.Count} file(s) from {_pack.Name} into {chosen.Count} other instance(s).\n\n" +
            (overwriting > 0
                ? $"{overwriting} existing file(s) will be replaced. Each one is backed up next to itself as .bak-<timestamp> first.\n\n"
                : "Nothing existing will be replaced.\n\n") +
            (shared.Count > 0
                ? $"Careful: in {string.Join(", ", shared)} these paths are marked Shared, so the change will travel to everyone else on those packs the next time they sync.\n\n"
                : "") + "Continue?";
        if (!await MainWindow.Current.ConfirmAsync("Copy Across Instances", message, "Copy", "Cancel", danger: shared.Count > 0)) return;

        var sourceGameDir = GameDir();
        await RunLongAsync($"Copying {paths.Count} file(s) to {chosen.Count} instance(s)", async (job, report) =>
        {
            var result = await Task.Run(() => ConfigHubService.Copy(sourceGameDir, paths, chosen, App.State.Packs, report, job.Token), job.Token);
            Status($"Copied {result.Copied} file(s) into {chosen.Count} instance(s)" +
                   (result.BackedUp > 0 ? $" · {result.BackedUp} replaced file(s) backed up" : "") +
                   (result.Failures.Count > 0 ? $" · {result.Failures.Count} failed" : "") + ".");
            if (result.Failures.Count > 0)
                await MessageCard.AlertAsync(MainWindow.Current, "Some Files Did Not Copy",
                    string.Join("\n", result.Failures.Take(12)) + (result.Failures.Count > 12 ? $"\n... and {result.Failures.Count - 12} more." : ""));
        });
    }
}
