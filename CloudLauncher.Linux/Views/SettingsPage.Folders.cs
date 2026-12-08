using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>One row of the never-upload list. Built-in entries cannot be removed.</summary>
public sealed class PrivatePathRow(string pattern, bool builtIn)
{
    public string Pattern { get; } = pattern;
    public bool IsBuiltIn { get; } = builtIn;
    public bool CanRemove => !IsBuiltIn;
}

/// <summary>The Mods, Storage (change and runtime rows) and Files That Never Leave This PC sections of
/// Settings, and Report a Problem: the Windows launcher's Settings > Mods, Storage and "Files that never
/// leave this PC", on the same <see cref="AppSettings"/> fields.</summary>
public partial class SettingsPage
{
    // ── mods ─────────────────────────────────────────────────────────────────

    private static string UpdateRateText(int perSecond) => $"{perSecond} / s";

    private void ShowMods()
    {
        var s = Settings;
        ModChannelBox.SelectedIndex = ModUpdateChannel.Normalize(s.ModVersionChannel) switch
        {
            ModUpdateChannel.Beta => 1,
            ModUpdateChannel.Release => 2,
            _ => 0
        };
        UpdatePicksBox.IsChecked = s.UpdateButtonPicksVersion;
        UpdateRateSlider.Value = s.EffectiveModUpdateChecksPerSecond;
        UpdateRateLabel.Text = UpdateRateText(s.EffectiveModUpdateChecksPerSecond);
    }

    /// <summary>The channel every instance without one of its own follows, for downloads and for update
    /// checks. Packs and single mods can still override it.</summary>
    private void OnModChannelChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppress || ModChannelBox.SelectedIndex < 0) return;
        Settings.ModVersionChannel = ModChannelBox.SelectedIndex switch
        {
            1 => ModUpdateChannel.Beta,
            2 => ModUpdateChannel.Release,
            _ => ModUpdateChannel.Alpha
        };
        Save();
    }

    private void OnUpdatePicksChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        Settings.UpdateButtonPicksVersion = UpdatePicksBox.IsChecked == true;
        Save();
    }

    private void OnUpdateRateChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (UpdateRateLabel is null) return;
        var n = (int)Math.Round(UpdateRateSlider.Value);
        UpdateRateLabel.Text = UpdateRateText(n);
        if (_suppress) return;
        Settings.ModUpdateChecksPerSecond = n;
        SaveSoon();
    }

    // ── storage ──────────────────────────────────────────────────────────────

    private void ShowRuntimeFolder()
    {
        RuntimeFolderText.Text = AppSettings.RuntimeRoot;
        ToolTip.SetTip(RuntimeFolderText, AppSettings.RuntimeRoot);
    }

    private void OnOpenRuntimeFolder(object? sender, RoutedEventArgs e) => OpenFolder(AppSettings.RuntimeRoot, create: false);

    private void SayStorage(string text)
    {
        StorageStatus.Text = text;
        StorageStatus.IsVisible = text.Length > 0;
    }

    /// <summary>Points the launcher at a different instances folder, optionally moving the existing
    /// instances. The copy runs off the UI thread with per-folder progress, since the folder can be tens of
    /// gigabytes. If a folder can't be moved the move is rolled back: <see cref="AppSettings.PacksRoot"/>
    /// would still point at the old folder, orphaning whatever had already moved.</summary>
    private async void OnChangePacksFolder(object? sender, RoutedEventArgs e)
    {
        try { await ChangePacksFolderAsync(); }
        catch (Exception ex)
        {
            AppLog.LogError("settings", ex);
            SayStorage("Could not change the instances folder: " + ex.Message);
        }
        finally { ChangePacksButton.IsEnabled = true; }
    }

    private async Task ChangePacksFolderAsync()
    {
        var current = Settings.PacksRoot;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var start = await storage.TryGetFolderFromPathAsync(Directory.Exists(current) ? current : AppSettings.RuntimeRoot);
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose a Folder for Your Instances",
            AllowMultiple = false,
            SuggestedStartLocation = start
        });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;

        var chosen = Path.GetFullPath(folder);
        if (PathsEqual(chosen, current)) { SayStorage("That is already the instances folder."); return; }
        if (IsInside(chosen, current))
        {
            await MessageCard.AlertAsync(MainWindow.Current, "Pick a Folder Outside This One",
                "The new folder is inside the current instances folder, so moving would copy it into itself.");
            return;
        }

        var sources = Directory.Exists(current) ? Directory.GetDirectories(current) : [];
        var move = false;
        if (sources.Length > 0)
        {
            move = await MainWindow.Current.ConfirmAsync("Move Your Instances?",
                $"{sources.Length} instance folder{(sources.Length == 1 ? "" : "s")} live in the old location.\n\n"
                + "Move them across, or leave them behind and start fresh in the new folder?",
                "Move Them", "Leave Them");
        }

        ChangePacksButton.IsEnabled = false;
        Directory.CreateDirectory(chosen);

        var duplicated = new List<string>();
        if (move)
        {
            var moved = new List<MovedInstance>();
            try
            {
                await Task.Run(() =>
                {
                    foreach (var source in sources)
                    {
                        var name = Path.GetFileName(source);
                        var destination = Path.Combine(chosen, name);
                        if (Directory.Exists(destination))
                            throw new IOException($"'{name}' already exists in the new folder.");

                        if (!MoveInstanceFolder(source, destination)) duplicated.Add(name);
                        moved.Add(new MovedInstance(name, source, destination));
                        var done = moved.Count;
                        Dispatcher.UIThread.Post(() => SayStorage($"Moving instances... {done} of {sources.Length}"));
                    }
                });
            }
            catch (Exception ex)
            {
                // Anything already moved is orphaned while PacksRoot still names the old folder, so put it
                // back. If that fails too, name each one and where it is now.
                SayStorage("Putting the instances that had already moved back...");
                var stranded = await Task.Run(() => RollBackMove(moved));
                var count = moved.Count;
                SayStorage(stranded.Count == 0
                    ? $"Stopped after {count} of {sources.Length}; those were moved back. {ex.Message}"
                    : $"Stopped after {count} of {sources.Length}; {stranded.Count} could not be moved back.");
                await MessageCard.AlertAsync(MainWindow.Current, "The Move Stopped",
                    $"{count} of {sources.Length} instance folders were moved before this failed:\n\n{ex.Message}\n\n"
                    + (stranded.Count == 0
                        ? "Close Minecraft if an instance is running, then try again. Everything that had "
                          + "already moved has been put back and the instances folder has not been changed, "
                          + "so nothing is lost."
                        : "Close Minecraft if an instance is running, then try again. The instances folder "
                          + "has not been changed, but these could not be put back and are now in the new "
                          + "folder:\n\n" + string.Join("\n", stranded.Take(20))
                          + "\n\nMove them back into\n" + current + "\nby hand, or point the launcher at the "
                          + "new folder and move the rest across too."));
                return;
            }
        }

        Settings.PacksRoot = chosen;
        Save();
        _suppress = true;
        try
        {
            PacksFolderText.Text = chosen;
            ToolTip.SetTip(PacksFolderText, chosen);
            PacksFolderHint.Text = "New instances are made here.";
        }
        finally { _suppress = false; }

        // Pack folder lookups are cached with paths under the old root. Dropping the cache makes the next
        // lookup re-scan the new root for each pack's .packid marker, so no restart is needed.
        App.State.Packs.InvalidateRootCache();

        SayStorage($"Instances now live in {chosen}." +
            (duplicated.Count > 0
                ? $" {duplicated.Count} folder(s) could not be cleared out of the old location - a second "
                  + "copy is still there and can be deleted once Minecraft is closed."
                : ""));
    }

    /// <summary>One instance folder that has already been moved, kept so the move can be undone.</summary>
    private readonly record struct MovedInstance(string Name, string Source, string Destination);

    /// <summary>Moves one instance folder. False when the data arrived at <paramref name="destination"/> but
    /// the original could not be deleted, leaving a duplicate behind.</summary>
    /// <remarks>A rename cannot cross file systems, and moving to another disk is the common case, so the
    /// copy below usually runs then. A copy that fails partway deletes its half-written destination, since
    /// a partial folder looks like a real instance.</remarks>
    private static bool MoveInstanceFolder(string source, string destination)
    {
        try
        {
            Directory.Move(source, destination);
            return true;
        }
        catch (IOException) when (Directory.Exists(source) && !Directory.Exists(destination))
        {
            // Not on the same file system (or the rename was refused): fall through to the copy.
        }

        try
        {
            CopyDirectory(source, destination);
        }
        catch
        {
            try { if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true); }
            catch { /* best effort; the exception below is what the user needs to see */ }
            throw;
        }

        // The data is safely at the destination, so a file that will not go from the old folder is reported
        // as a leftover copy rather than failing the move and triggering a rollback.
        try { Directory.Delete(source, recursive: true); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        return true;
    }

    /// <summary>Recursive copy used when a move has to cross file systems. Symbolic links are skipped rather
    /// than followed: a link back into the folder would recurse forever.</summary>
    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var dir in Directory.GetDirectories(source))
        {
            if (new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
        }
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
    }

    /// <summary>Puts back everything a failed move had already moved. Returns "name > where it is now" for
    /// anything that could not be put back, so the message can name them.</summary>
    private static List<string> RollBackMove(IReadOnlyList<MovedInstance> moved)
    {
        var stranded = new List<string>();
        foreach (var item in moved)
        {
            try
            {
                // A cross-device move that could not delete its source left the original in place, so the
                // destination is the duplicate and dropping it is the whole undo.
                if (Directory.Exists(item.Source) && Directory.Exists(item.Destination))
                {
                    Directory.Delete(item.Destination, recursive: true);
                    continue;
                }
                MoveInstanceFolder(item.Destination, item.Source);
            }
            catch { stranded.Add($"{item.Name} > {item.Destination}"); }
        }
        return stranded;
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            PathComparison);

    /// <summary>True when <paramref name="candidate"/> sits under <paramref name="parent"/>.</summary>
    private static bool IsInside(string candidate, string parent)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(candidate).StartsWith(root, PathComparison);
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // ── files that never leave this PC ───────────────────────────────────────

    private readonly ObservableCollection<PrivatePathRow> _privatePaths = new();
    private bool _privateHelpBuilt;

    /// <summary>Rebuilds the never-upload list: the built-in entries first, then the user's own.</summary>
    private void ShowPrivatePaths()
    {
        PrivatePathsList.ItemsSource ??= _privatePaths;
        if (!_privateHelpBuilt)
        {
            _privateHelpBuilt = true;
            var inlines = PrivateHelp.Inlines ??= new Avalonia.Controls.Documents.InlineCollection();
            static Avalonia.Controls.Documents.Run Mono(string text) =>
                new(text) { FontFamily = new Avalonia.Media.FontFamily("Consolas, DejaVu Sans Mono, Liberation Mono, monospace") };
            inlines.Add(new Avalonia.Controls.Documents.Run("Paths are relative to an instance's "));
            inlines.Add(Mono("game/"));
            inlines.Add(new Avalonia.Controls.Documents.Run(" folder. A trailing "));
            inlines.Add(Mono("/"));
            inlines.Add(new Avalonia.Controls.Documents.Run(" means the whole folder ("));
            inlines.Add(Mono("config/mymod/bundle/"));
            inlines.Add(new Avalonia.Controls.Documents.Run("); otherwise it is an exact path or a glob ("));
            inlines.Add(Mono("saves/**"));
            inlines.Add(new Avalonia.Controls.Documents.Run(")."));
        }

        _privatePaths.Clear();
        foreach (var p in PrivateAssetPolicy.BuiltIn) _privatePaths.Add(new PrivatePathRow(p, builtIn: true));
        foreach (var p in Settings.PrivatePathPatterns ?? [])
        {
            var trimmed = p?.Trim().Replace(Path.DirectorySeparatorChar, '/');
            if (!string.IsNullOrEmpty(trimmed)) _privatePaths.Add(new PrivatePathRow(trimmed, builtIn: false));
        }

        var mine = _privatePaths.Count(r => !r.IsBuiltIn);
        PrivatePathsHint.Text = mine == 0
            ? "You have not added any patterns of your own."
            : $"{mine} pattern{(mine == 1 ? "" : "s")} of your own, on top of the built-in ones.";
    }

    private async void OnAddPrivatePath(object? sender, RoutedEventArgs e)
    {
        try
        {
            var pattern = await InstanceTabsUi.PromptAsync("Keep a Path on This PC",
                "Path inside an instance's game folder (end with / for a whole folder)", "", "Add");
            if (pattern is null) return;

            var clean = pattern.Trim().Replace('\\', '/').TrimStart('/');
            if (clean.Length == 0) return;
            if (_privatePaths.Any(r => string.Equals(r.Pattern, clean, StringComparison.OrdinalIgnoreCase)))
            {
                MainWindow.Current.Toast($"{clean} is already on the list.");
                return;
            }

            (Settings.PrivatePathPatterns ??= []).Add(clean);
            Save();
            ShowPrivatePaths();
            MainWindow.Current.Toast($"{clean} will stay on this PC.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("settings", ex);
            MainWindow.Current.Toast("Could not add the pattern: " + ex.Message, danger: true);
        }
    }

    private async void OnRemovePrivatePath(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not Button { DataContext: PrivatePathRow { IsBuiltIn: false } row }) return;
            if (!await MainWindow.Current.ConfirmAsync("Stop Protecting This Path",
                    $"Files under {row.Pattern} will be uploaded with any shared instance that contains them, "
                    + "and a sync from the server will be able to overwrite them.",
                    "Remove", "Cancel", danger: true))
                return;

            Settings.PrivatePathPatterns?.RemoveAll(
                p => string.Equals(p?.Trim().Replace('\\', '/'), row.Pattern, StringComparison.OrdinalIgnoreCase));
            Save();
            ShowPrivatePaths();
            MainWindow.Current.Toast($"{row.Pattern} is no longer protected.");
        }
        catch (Exception ex)
        {
            AppLog.LogError("settings", ex);
            MainWindow.Current.Toast("Could not remove the pattern: " + ex.Message, danger: true);
        }
    }

    // ── report a problem ─────────────────────────────────────────────────────

    /// <summary>Starts an email to the developer with the version details already filled in.</summary>
    private void OnReportProblem(object? sender, RoutedEventArgs e)
    {
        var version = AppVersion.CurrentString;
        var body = $"CloudLauncher version: {version}\r\n"
                   + $"System: {RuntimeInformation.OSDescription}\r\n"
                   + "\r\n"
                   + "What happened?\r\n";
        if (!SafeLaunch.OpenMail(Legal.ContactEmail, $"CloudLauncher {version} problem", body))
            Say(AboutStatus, $"No email app opened. You can write to {Legal.ContactEmail} instead.", danger: true);
    }
}
