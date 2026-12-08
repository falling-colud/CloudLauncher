using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>What the import card is asked: the instances to offer, the one ticked to begin with, and a
/// file or folder already chosen (a drop).</summary>
public sealed record WorldImportRequest(IReadOnlyList<PackSummary> Packs, Guid? PreferredPackId, string? PrePickedPath);

/// <summary>What an import did: the instances written to, and one sentence for the status line.</summary>
public sealed record WorldImportOutcome(List<PackSummary> Targets, string Summary);

/// <summary>
/// The import flow for a world: pick a .zip or an unzipped save folder, tick the instances that get a
/// copy, import. The Windows ImportContentCard's world path without its hosting step (a world is hosted
/// from its own page). Every instance gets its own copy through <see cref="WorldService"/>; the launcher
/// also keeps one in its library so the world's switch can hand it out later.
/// </summary>
public static class WorldImportCard
{
    public static async Task<WorldImportOutcome?> ShowAsync(WorldImportRequest request)
    {
        var done = new TaskCompletionSource<WorldImportOutcome?>();
        var cts = new CancellationTokenSource();
        string? path = null;
        var sourceIsFolder = false;
        var running = false;

        var heading = new TextBlock { Text = "Import World" };
        heading.Classes.Add("h2");

        var chosen = new TextBlock { Text = "Nothing chosen yet", TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center };
        chosen.Classes.Add("muted");
        var pickZip = new Button { Content = "Choose Zip..." };
        pickZip.Classes.Add("ghost");
        var pickFolder = new Button { Content = "Choose Folder..." };
        pickFolder.Classes.Add("ghost");
        var pickRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 14, 0, 0),
            Children = { pickZip, pickFolder } };
        var warning = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 8, 0, 0) };
        warning.Classes.Add("caption");

        var where = new TextBlock { Text = "Put it in", Margin = new Thickness(0, 16, 0, 6) };
        where.Classes.Add("h3");
        var boxes = new List<(CheckBox Box, PackSummary Pack)>();
        var list = new StackPanel { Spacing = 4 };
        foreach (var pack in request.Packs.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var box = new CheckBox
            {
                Content = pack.Name,
                IsChecked = request.PreferredPackId == pack.Id
            };
            boxes.Add((box, pack));
            list.Children.Add(box);
        }
        var well = new Border { Child = new ScrollViewer { Content = list, MaxHeight = 200 }, Padding = new Thickness(10, 8) };
        well.Classes.Add("well");
        var none = new TextBlock
        {
            Text = request.Packs.Count == 0
                ? "There is no instance yet. The world is kept in your library until you make one."
                : "Tick none to only keep it in your library. Each instance gets its own copy: a save is never shared.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
        };
        none.Classes.Add("caption");

        var status = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        status.Classes.Add("caption");
        var bar = new ProgressBar { IsIndeterminate = true, IsVisible = false, Height = 4, Margin = new Thickness(0, 8, 0, 0) };

        var cancel = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var import = new Button { Content = "Import", MinWidth = 90, IsEnabled = false, HorizontalContentAlignment = HorizontalAlignment.Center };
        import.Classes.Add("primary");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0), Children = { cancel, import } };

        void Choose(string picked, bool folder)
        {
            path = picked;
            sourceIsFolder = folder;
            var name = Path.GetFileName(picked.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            chosen.Text = name;
            import.IsEnabled = true;
            string? problem = folder
                ? WorldService.IsWorldFolder(picked) ? null : $"{name} has no level.dat in it, so it may not be a save."
                : WorldService.ZipContainsWorld(picked) ? null
                    : $"No level.dat was found near the top of {name}, so this may not be a world archive. The import will say so if it turns out not to be one.";
            warning.Text = problem ?? "";
            warning.IsVisible = problem is not null;
        }

        pickZip.Click += async (_, _) =>
        {
            try
            {
                if (TopLevel.GetTopLevel(pickZip) is not { } top) return;
                var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Import World",
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("World archives") { Patterns = ["*.zip"] }, FilePickerFileTypes.All]
                });
                if (files.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } p) Choose(p, false);
            }
            catch (Exception ex) { AppLog.LogError(nameof(WorldImportCard), ex); }
        };
        pickFolder.Click += async (_, _) =>
        {
            try
            {
                if (TopLevel.GetTopLevel(pickFolder) is not { } top) return;
                var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "Choose a Save Folder",
                    AllowMultiple = false
                });
                if (folders.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } p) Choose(p, true);
            }
            catch (Exception ex) { AppLog.LogError(nameof(WorldImportCard), ex); }
        };

        cancel.Click += (_, _) =>
        {
            if (running) { cts.Cancel(); status.Text = "Stopping..."; }
            else done.TrySetResult(null);
        };

        import.Click += async (_, _) =>
        {
            if (path is null || running) return;
            var targets = boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Pack).ToList();
            running = true;
            import.IsEnabled = pickZip.IsEnabled = pickFolder.IsEnabled = false;
            list.IsEnabled = false;
            bar.IsVisible = true;
            try
            {
                var outcome = await RunAsync(path, sourceIsFolder, targets, s => status.Text = s, cts.Token);
                done.TrySetResult(outcome);
            }
            catch (OperationCanceledException) { done.TrySetResult(null); }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(WorldImportCard), ex);
                status.Text = "That import did not finish: " + ex.Message;
                running = false;
                bar.IsVisible = false;
                import.IsEnabled = pickZip.IsEnabled = pickFolder.IsEnabled = true;
                list.IsEnabled = true;
            }
        };

        var panel = new StackPanel
        {
            Children = { heading, pickRow, chosen, warning, where, well, none, bar, status, buttons }
        };
        chosen.Margin = new Thickness(0, 10, 0, 0);
        var card = new Border { Width = 520, Child = panel };
        card.Classes.Add("dialog");

        if (request.PrePickedPath is { Length: > 0 } pre)
            Choose(pre, Directory.Exists(pre));

        return await MainWindow.Current.ShowCardAsync(card, done.Task, () =>
        {
            if (running) cts.Cancel();
            done.TrySetResult(null);
        });
    }

    private static async Task<WorldImportOutcome> RunAsync(string path, bool sourceIsFolder, List<PackSummary> targets,
                                                          Action<string> say, CancellationToken ct)
    {
        var label = Path.GetFileNameWithoutExtension(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        // A copy for the launcher itself first, so the world's switch can hand it to other instances.
        string? libraryNote = null;
        var kept = false;
        try
        {
            say($"Keeping a copy of {label} in your library...");
            var item = await App.State.Library.AddAsync(path, LibraryKind.World, null, null, null, null, null, ct);
            kept = item is not null;
            if (!kept) libraryNote = "the launcher did not keep a copy (it is not a world as far as it can tell)";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(WorldImportCard), ex);
            libraryNote = "the launcher could not keep a copy: " + ContentBundleService.Explain(ex);
        }

        if (targets.Count == 0)
            return new WorldImportOutcome(targets, kept
                ? $"{label} was added. Nothing was put in an instance: each one that wants it gets its own copy from here."
                : libraryNote is { } declined
                    ? $"Nothing happened: {declined}, and no instance was ticked."
                    : "No instance was ticked, so nothing was written.");

        var placed = 0;
        var written = new List<PackSummary>();
        var failures = new List<string>();
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            say($"Importing {label} into {target.Name}...");
            try
            {
                if (sourceIsFolder)
                    await App.State.Worlds.ImportFolderAsync(path, target.Id, target.Name, null, ct);
                else
                    await App.State.Worlds.ImportZipAsync(path, target.Id, target.Name, label, null, ct);
                placed++;
                written.Add(target);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                AppLog.LogError(nameof(WorldImportCard), ex);
                failures.Add($"{target.Name}: {ex.Message}");
            }
        }

        var summary = placed == 0
            ? failures.Count > 0 ? $"Nothing was imported: {failures[0]}" : "Nothing to import."
            : $"{label} is in {placed} instance(s)" + (failures.Count > 0 ? $"  ·  {failures.Count} failed: {failures[0]}" : ".");
        var prefix = kept ? "Kept a copy for other instances" : libraryNote;
        return new WorldImportOutcome(written, prefix is null ? summary : $"{prefix}  ·  {summary}");
    }
}
