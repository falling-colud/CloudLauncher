using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using CloudLauncher.Services;
using CloudLauncher.Shared;
using Kind = CloudLauncher.Services.ConfigHubService.FileKind;
using Entry = CloudLauncher.Services.ConfigHubService.Entry;
using GroupState = CloudLauncher.Services.ConfigHubService.GroupState;
using DefaultCopyState = CloudLauncher.Services.ConfigEditTracker.DefaultCopyState;
using static CloudLauncher.Views.ContentLibraryUi;

namespace CloudLauncher.Views;

/// <summary>The actions of the Config &amp; scripts page: edit, reveal, pin, compare, copy across
/// instances, defaultconfigs, new, rename, delete and restore.</summary>
public partial class ConfigsPage
{
    private static MainWindow Shell => MainWindow.Current;

    /// <summary>A one-line note under the list about what just happened. The next rebuild replaces it
    /// with the standing note.</summary>
    private void Say(string text) => _state.Note(text);

    /// <summary>Reports a failed user action: a plain sentence on screen, the exception to the log.</summary>
    private void Failed(string plain, Exception ex)
    {
        AppLog.LogError(nameof(ConfigsPage), ex);
        _state.Note(plain, danger: true);
    }

    /// <summary>The rows an action applies to: the whole selection when the click came from a row inside
    /// it, otherwise just the row whose button was pressed.</summary>
    private List<ConfigFileRow> RowsFor(object? sender)
    {
        var row = (sender as Control)?.DataContext as ConfigFileRow ?? SelectedRow;
        var selection = SelectedRows();
        if (row is not null && selection.Contains(row)) return selection;
        return row is null ? selection : [row];
    }

    private ConfigFileRow? RowFor(object? sender) => RowsFor(sender).FirstOrDefault();

    private async Task<bool> CopyTextAsync(string text)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ConfigsPage), ex);
            return false;
        }
    }

    // ── toolbar ──────────────────────────────────────────────────────────────

    private void OnRefresh(object? sender, RoutedEventArgs? e)
    {
        ConfigHubService.InvalidateAll();
        _ = LoadAsync(force: true);
    }

    private void OnOpenFolder(object? sender, RoutedEventArgs? e)
    {
        if (TargetPackId is not { } packId) { Say("There is no instance to open."); return; }
        try
        {
            var dir = Path.Combine(App.State.Packs.GameDir(packId), "config");
            if (!Directory.Exists(dir)) dir = App.State.Packs.GameDir(packId);
            if (!Directory.Exists(dir))
            {
                Say($"{PackName(packId)} has no game folder yet - launch or sync it once.");
                return;
            }
            if (!SafeLaunch.OpenFolder(dir)) Say("That folder could not be opened.");
        }
        catch (Exception ex) { Failed("That folder could not be opened.", ex); }
    }

    /// <summary>Labels the defaultconfigs menu with what each entry would act on right now.</summary>
    private void OnDefaultsMenu(object? sender, RoutedEventArgs? e)
    {
        var selected = SelectedRows().Count(r => !r.Missing);
        var edited = EditedNotInDefaults();
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        menu.Items.Add(Item(selected > 0
                ? $"Copy the {selected} selected file(s)"
                : "Copy the selected files (select some first)",
            () => OnCopySelectedToDefaults(null, null), enabled: selected > 0));
        menu.Items.Add(Item(SelectedPackId is null
                ? "Copy every edited config (pick an instance first)"
                : $"Copy every edited config not there yet ({edited.Count})",
            () => OnCopyEditedToDefaults(null, null), enabled: edited.Count > 0));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(selected > 0
                ? $"Move the {selected} selected file(s) - take them out of config"
                : "Move the selected files - take them out of config",
            () => OnMoveSelectedToDefaults(null, null), enabled: selected > 0));
        menu.ShowAt(DefaultsButton);
    }

    /// <summary>The listed instance's edited configs that FML could read from defaultconfigs and that have
    /// no identical copy there yet. Empty with "All instances": one instance at a time.</summary>
    private List<Entry> EditedNotInDefaults()
    {
        if (SelectedPackId is not { } packId) return [];
        return _scan.Where(e => e.PackId == packId
                                && _edits.For(e) is { Edited: true, DefaultPath: not null } edit
                                && edit.DefaultState != DefaultCopyState.Same)
                    .ToList();
    }

    // ── editor ───────────────────────────────────────────────────────────────

    private async void OnRowEdit(object? sender, RoutedEventArgs? e)
    {
        if (RowFor(sender) is { Missing: false } row) await OpenInEditorAsync(row.Entry);
    }

    private async void OnDetailEdit(object? sender, RoutedEventArgs? e)
    {
        if (SelectedRow is { Missing: false } row) await OpenInEditorAsync(row.Entry);
    }

    private async void OnCopyEdit(object? sender, RoutedEventArgs? e)
    {
        if ((sender as Control)?.DataContext is ConfigCopyRow copy) await OpenInEditorAsync(copy.Entry);
    }

    /// <summary>Hands a file to the launcher's own text editor card, which owns saving, encodings and
    /// unsaved-change prompts. Nothing here writes text files itself.</summary>
    private async Task OpenInEditorAsync(Entry entry)
    {
        try
        {
            Say($"Opened {entry.FileName} from {entry.PackName} in the editor.");
            var saved = await ConfigEditorCard.ShowAsync(entry);
            if (!saved) return;
            // The remembered scan's fingerprint can miss an in-place edit: drop it so the rows show the
            // new size and age. Only the edited instance is re-walked.
            ConfigHubService.Invalidate(entry.PackId);
            await LoadAsync(force: false);
        }
        catch (Exception ex) { Failed("The editor could not be opened for that file.", ex); }
    }

    // ── reveal, copy path, pin ───────────────────────────────────────────────

    private void OnRowReveal(object? sender, RoutedEventArgs? e) => Reveal(RowFor(sender)?.Entry);
    private void OnDetailReveal(object? sender, RoutedEventArgs? e) => Reveal(SelectedRow?.Entry);

    private void Reveal(Entry? entry)
    {
        if (entry is null || entry.FullPath.Length == 0) return;
        if (!SafeLaunch.RevealFile(entry.FullPath)) Say("The folder could not be opened at that file.");
    }

    private async void OnRowCopyPath(object? sender, RoutedEventArgs? e)
    {
        var rows = RowsFor(sender);
        if (rows.Count == 0) return;
        var text = string.Join(Environment.NewLine, rows.Select(r => r.Entry.FullPath));
        Say(await CopyTextAsync(text)
            ? $"Copied {rows.Count} path(s) to the clipboard."
            : "The clipboard could not be reached - try again in a moment.");
    }

    private void OnDetailMore(object? sender, RoutedEventArgs? e)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(Item("Copy full path", () => OnRowCopyPath(null, null)));
        menu.Items.Add(Item("Copy the whole folder to other instances...", () => OnRowCopyFolder(null, null)));
        menu.Items.Add(Item("Restore a backup...", () => OnRowRestoreBackup(null, null)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Move to defaultconfigs (take it out of config)...",
            () => OnDetailMoveToDefaults(null, null)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Rename...", () => OnRowRename(null, null)));
        menu.Items.Add(Item("Delete...", () => OnRowDelete(null, null), danger: true));
        menu.ShowAt((Control)sender!);
    }

    private void OnRowPin(object? sender, RoutedEventArgs? e)
    {
        var rows = RowsFor(sender);
        if (rows.Count == 0) return;
        try
        {
            var pins = App.State.Settings.ConfigHubPins;
            // A mixed selection pins everything rather than toggling each row.
            var pinAll = rows.Any(r => !r.Pinned);
            foreach (var row in rows)
            {
                var key = ConfigHubService.PinKey(row.PackId, row.RelativePath);
                if (pinAll) { if (!pins.Contains(key)) pins.Add(key); }
                else pins.Remove(key);
            }
            App.State.Settings.Save();
            // Refresh first: it resets the note line, so Say() has to come after it.
            Refresh();
            Say(pinAll
                ? $"Pinned {rows.Count} file(s) to the top of the list."
                : $"Unpinned {rows.Count} file(s).");
        }
        catch (Exception ex) { Failed("That pin could not be saved.", ex); }
    }

    // ── compare ──────────────────────────────────────────────────────────────

    private async void OnRowCompare(object? sender, RoutedEventArgs? e)
    {
        try { await CompareAsync(RowFor(sender), null); }
        catch (Exception ex) { Failed("Those copies could not be compared.", ex); }
    }

    private async void OnDetailCompare(object? sender, RoutedEventArgs? e)
    {
        try { await CompareAsync(SelectedRow, null); }
        catch (Exception ex) { Failed("Those copies could not be compared.", ex); }
    }

    private async void OnCopyCompare(object? sender, RoutedEventArgs? e)
    {
        try
        {
            if ((sender as Control)?.DataContext is ConfigCopyRow copy)
                await CompareAsync(SelectedRow, copy.Entry);
        }
        catch (Exception ex) { Failed("Those copies could not be compared.", ex); }
    }

    private async Task CompareAsync(ConfigFileRow? row, Entry? against)
    {
        if (row is null || row.Missing) return;
        if (row.Copies.Count < 2)
        {
            await Shell.AlertAsync("Nothing to compare",
                $"Only {row.Entry.PackName} has a file at {row.RelativePath}. " +
                "Use 'Copy to other instances' to put it somewhere else first.");
            return;
        }

        var card = new ConfigCompareCard(row.Copies, row.Entry, against);
        await Shell.ShowCardAsync(card, card.Completion, card.Close);

        if (card.CopiedSomething)
        {
            ConfigHubService.InvalidateAll();
            await LoadAsync(force: true);
        }
    }

    private async void OnRowCompareDefaults(object? sender, RoutedEventArgs? e)
    {
        try { await CompareWithDefaultsAsync(RowFor(sender)); }
        catch (Exception ex) { Failed("Those files could not be compared.", ex); }
    }

    private async void OnDetailCompareDefaults(object? sender, RoutedEventArgs? e)
    {
        try { await CompareWithDefaultsAsync(SelectedRow); }
        catch (Exception ex) { Failed("Those files could not be compared.", ex); }
    }

    /// <summary>Compares a config with its defaultconfigs copy in the same instance, in the cross-instance
    /// compare card. Both sides are one instance, so each is named by its folder instead (<c>config</c>,
    /// <c>defaultconfigs</c>), which is what its copy buttons and its "replace" prompt then say.</summary>
    private async Task CompareWithDefaultsAsync(ConfigFileRow? row)
    {
        if (row is null || row.Missing) return;
        if (DefaultsCounterpart(row.Entry) is not { } other)
        {
            var target = ConfigHubService.DefaultConfigsPath(row.Entry);
            await Shell.AlertAsync("Nothing to compare",
                row.Entry.Kind == Kind.DefaultConfigs
                    ? $"{row.Entry.PackName} has no config in use that {row.RelativePath} fills in."
                    : target is not null
                        ? $"There is no {target} in {row.Entry.PackName} yet. Use 'Copy to defaultconfigs' to put this file there."
                        : $"FML never reads {row.FileName} from defaultconfigs: {ConfigHubService.WhyNotDefaultConfigs(row.Entry)}.");
            return;
        }

        var inUse = row.Entry.Kind == Kind.DefaultConfigs ? other : row.Entry;
        var defaults = row.Entry.Kind == Kind.DefaultConfigs ? row.Entry : other;
        // "config/create/client.toml" against "defaultconfigs/create/client.toml": the in-use side is named
        // by what is left of its path once the shared name is taken off, "config".
        var sharedName = defaults.RelativePath["defaultconfigs/".Length..];
        var left = inUse with { PackName = inUse.RelativePath[..^(sharedName.Length + 1)] };
        var right = defaults with { PackName = "defaultconfigs" };

        var card = new ConfigCompareCard([left, right], left, right);
        await Shell.ShowCardAsync(card, card.Completion, card.Close);
        if (card.CopiedSomething)
        {
            ConfigHubService.Invalidate(row.PackId);
            await LoadAsync(force: true);
        }
    }

    // ── copy across instances ────────────────────────────────────────────────

    private async void OnRowCopyTo(object? sender, RoutedEventArgs? e)
    {
        try { await CopyAsync(RowsFor(sender), wholeFolder: false); }
        catch (Exception ex) { Failed("Those files could not be copied.", ex); }
    }

    private async void OnDetailCopyTo(object? sender, RoutedEventArgs? e)
    {
        try { await CopyAsync(SelectedRows(), wholeFolder: false); }
        catch (Exception ex) { Failed("Those files could not be copied.", ex); }
    }

    private async void OnRowCopyFolder(object? sender, RoutedEventArgs? e)
    {
        try { await CopyAsync(RowsFor(sender), wholeFolder: true); }
        catch (Exception ex) { Failed("Those files could not be copied.", ex); }
    }

    private async Task CopyAsync(List<ConfigFileRow> rows, bool wholeFolder)
    {
        rows = rows.Where(r => !r.Missing).ToList();
        if (rows.Count == 0) return;

        var sourcePackId = rows[0].PackId;
        if (rows.Any(r => r.PackId != sourcePackId))
        {
            await Shell.AlertAsync("One instance at a time",
                "The selected files come from different instances, so there is no single source to copy " +
                "from. Pick an instance in the filter first, then select the files.");
            return;
        }

        var paths = new List<string>();
        if (wholeFolder)
        {
            foreach (var folder in rows.Select(r => r.Entry.FolderPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (folder.Length == 0) continue;
                paths.AddRange(ConfigHubService.ExpandFolder(_scan, sourcePackId, folder));
            }
            paths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (paths.Count == 0)
            {
                Say("That file is not inside a folder that can be copied whole.");
                return;
            }
        }
        else
        {
            paths = rows.Select(r => r.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        var targets = _packs.Where(p => p.Id != sourcePackId).ToList();
        if (targets.Count == 0)
        {
            await Shell.AlertAsync("Nowhere to copy to",
                "There is only one instance, so there is no other instance to copy these files into.");
            return;
        }

        var card = new ConfigCopyCard(PackName(sourcePackId), paths, targets);
        await Shell.ShowCardAsync(card, card.Completion, card.Close);
        if (card.ChosenTargets is not { Count: > 0 } chosen) return;

        _workCts?.Cancel();
        _workCts = new CancellationTokenSource();
        var ct = _workCts.Token;

        var sourceGameDir = App.State.Packs.GameDir(sourcePackId);
        var preview = card.Preview;
        var shared = preview?.SharedPacks.Where(name => chosen.Any(t => t.Name == name)).ToList() ?? [];
        var overwriting = preview?.Items.Count(i => i.Exists && chosen.Any(t => t.Id == i.PackId)) ?? 0;

        var message =
            $"Copy {paths.Count} file(s) from {PackName(sourcePackId)} into " +
            $"{chosen.Count} other instance(s).\n\n" +
            (overwriting > 0
                ? $"{overwriting} existing file(s) will be replaced. Each one is backed up next to itself " +
                  "as .bak-<timestamp> first.\n\n"
                : "Nothing existing will be replaced.\n\n") +
            (shared.Count > 0
                ? $"Careful: in {string.Join(", ", shared)} these paths are marked Shared, so the change " +
                  "will travel to everyone else on those packs the next time they sync.\n\n"
                : "") +
            "Continue?";

        if (!await Shell.ConfirmAsync("Copy across instances", message, "Copy", "Cancel", danger: shared.Count > 0))
            return;

        _state.Begin("Copying...", quiet: false, rowsOnScreen: true);
        try
        {
            var progress = new Progress<string>(what => _state.Progress("Copying " + what));
            var result = await Task.Run(() => ConfigHubService.Copy(
                sourceGameDir, paths, chosen, App.State.Packs, progress, ct), ct);

            var copiedNote =
                $"Copied {result.Copied} file(s) into {chosen.Count} instance(s)" +
                (result.BackedUp > 0 ? $" · {result.BackedUp} replaced file(s) backed up" : "") +
                (result.Failures.Count > 0 ? $" · {result.Failures.Count} failed" : "") + ".";

            if (result.Failures.Count > 0)
                await Shell.AlertAsync("Some files did not copy",
                    string.Join("\n", result.Failures.Take(12)) +
                    (result.Failures.Count > 12 ? $"\n... and {result.Failures.Count - 12} more." : ""));

            await LoadAsync(force: true, note: copiedNote);
        }
        catch (OperationCanceledException)
        {
            _state.Cancelled("Copy cancelled - files already written were left in place and backed up.");
        }
        catch (Exception ex)
        {
            // The page is mid-refresh; letting this escape would leave the busy bar running.
            AppLog.LogError(nameof(ConfigsPage), ex);
            _state.Error("Copy failed", "Those files could not all be copied.");
        }
    }

    // ── edits and defaultconfigs ─────────────────────────────────────────────

    private async void OnRowMarkNotEdited(object? sender, RoutedEventArgs? e)
    {
        try { await MarkNotEditedAsync(RowsFor(sender)); }
        catch (Exception ex) { Failed("Those files could not be marked as not edited.", ex); }
    }

    private async void OnDetailMarkNotEdited(object? sender, RoutedEventArgs? e)
    {
        try { await MarkNotEditedAsync(SelectedRows()); }
        catch (Exception ex) { Failed("That file could not be marked as not edited.", ex); }
    }

    /// <summary>Takes each file as it is now as its new original, so it stops showing as edited.</summary>
    private async Task MarkNotEditedAsync(List<ConfigFileRow> rows)
    {
        var entries = rows.Where(r => r.IsEdited).Select(r => r.Entry).ToList();
        if (entries.Count == 0)
        {
            Say("None of the selected files is marked as edited.");
            return;
        }
        await Task.Run(() =>
        {
            foreach (var pack in entries.GroupBy(x => x.PackId))
                ConfigEditTracker.MarkNotEdited(App.State.Packs.PackRoot(pack.Key), pack);
        });
        // Not forced: nothing on disk moved, so only the edit answers need recomputing.
        await LoadAsync(force: false, note: $"Marked {entries.Count} file(s) as not edited.");
    }

    private async void OnCopySelectedToDefaults(object? sender, RoutedEventArgs? e)
    {
        try { await CopyToDefaultsAsync(SelectedRows(), removeOriginal: false); }
        catch (Exception ex) { Failed("Those files could not be copied into defaultconfigs.", ex); }
    }

    private async void OnMoveSelectedToDefaults(object? sender, RoutedEventArgs? e)
    {
        try { await CopyToDefaultsAsync(SelectedRows(), removeOriginal: true); }
        catch (Exception ex) { Failed("Those files could not be moved into defaultconfigs.", ex); }
    }

    private async void OnCopyEditedToDefaults(object? sender, RoutedEventArgs? e)
    {
        try { await CopyToDefaultsAsync(EditedNotInDefaults(), removeOriginal: false); }
        catch (Exception ex) { Failed("Those files could not be copied into defaultconfigs.", ex); }
    }

    private async void OnRowCopyToDefaults(object? sender, RoutedEventArgs? e)
    {
        try { await CopyToDefaultsAsync(RowsFor(sender), removeOriginal: false); }
        catch (Exception ex) { Failed("Those files could not be copied into defaultconfigs.", ex); }
    }

    private async void OnDetailCopyToDefaults(object? sender, RoutedEventArgs? e)
    {
        try { await CopyToDefaultsAsync(SelectedRows(), removeOriginal: false); }
        catch (Exception ex) { Failed("That file could not be copied into defaultconfigs.", ex); }
    }

    private async void OnDetailMoveToDefaults(object? sender, RoutedEventArgs? e)
    {
        try { await CopyToDefaultsAsync(SelectedRows(), removeOriginal: true); }
        catch (Exception ex) { Failed("That file could not be moved into defaultconfigs.", ex); }
    }

    private Task CopyToDefaultsAsync(List<ConfigFileRow> rows, bool removeOriginal) =>
        CopyToDefaultsAsync(rows.Where(r => !r.Missing).Select(r => r.Entry).ToList(), removeOriginal);

    /// <summary>Copies configs into the instance's defaultconfigs, or moves them there with
    /// <paramref name="removeOriginal"/>, after saying exactly what will happen. Copy is the default because
    /// it changes nothing about how the instance plays: FML only reads defaultconfigs for a config that is
    /// missing. A copy that replaces a different defaultconfigs file backs it up first. Files FML would
    /// never read from there are named with the reason instead of being copied.</summary>
    private async Task CopyToDefaultsAsync(List<Entry> entries, bool removeOriginal)
    {
        if (entries.Count == 0)
        {
            Say("Select the configs to put into defaultconfigs first.");
            return;
        }
        var packId = entries[0].PackId;
        if (entries.Any(x => x.PackId != packId))
        {
            await Shell.AlertAsync("One instance at a time",
                "The selected files come from different instances. Pick an instance in the filter first, " +
                "then select its files.");
            return;
        }
        var pack = _packs.FirstOrDefault(p => p.Id == packId);
        if (pack is not null && ConfigHubService.NoDefaultConfigsReason(pack.Loader) is { } noDefaults)
        {
            await Shell.AlertAsync("No defaultconfigs here", $"{pack.Name}: {noDefaults}");
            return;
        }

        var skipped = entries.Where(x => ConfigHubService.DefaultConfigsPath(x) is null).ToList();
        var gameDir = App.State.Packs.GameDir(packId);
        var items = await Task.Run(() => ConfigHubService.PreviewDefaults(gameDir, entries.Except(skipped)));
        var todo = removeOriginal ? items : items.Where(i => !i.Identical).ToList();
        var skippedText = skipped.Count == 0
            ? ""
            : $"Left out {skipped.Count}:\n" +
              string.Join("\n", skipped.Take(6).Select(s => $"· {s.RelativePath} - {ConfigHubService.WhyNotDefaultConfigs(s)}")) +
              (skipped.Count > 6 ? $"\n... and {skipped.Count - 6} more." : "");
        if (todo.Count == 0)
        {
            await Shell.AlertAsync("Nothing to copy",
                items.Count > 0
                    ? "Every selected config already has an identical copy in defaultconfigs."
                    : "None of the selected files is a config FML reads from defaultconfigs." +
                      (skippedText.Length > 0 ? "\n\n" + skippedText : ""));
            return;
        }

        var replacing = todo.Count(i => i.Exists && !i.Identical);
        var verb = removeOriginal ? "Move" : "Copy";
        var name = PackName(packId);
        var message =
            $"{verb} {todo.Count} config(s) into defaultconfigs in {name}:\n" +
            string.Join("\n", todo.Take(8).Select(i => $"· {i.Source.RelativePath}  ->  {i.TargetRelativePath}")) +
            (todo.Count > 8 ? $"\n... and {todo.Count - 8} more." : "") + "\n\n" +
            (replacing > 0
                ? $"{replacing} of them already have a different copy there. It is replaced, and backed up " +
                  "next to itself as .bak-<timestamp> first.\n\n"
                : "") +
            (removeOriginal
                ? "The originals are deleted. FML copies each one back from defaultconfigs the next time the " +
                  "game starts, or for a world's server config, the next time that world loads." +
                  (pack?.Loader == LoaderKind.NeoForge && todo.Any(i => i.Source.Kind == Kind.ServerConfig)
                      ? " On NeoForge a world without its own server config uses the one in config first." : "") +
                  "\n\n"
                : "The originals stay where they are, so this instance plays exactly as it does now. FML only " +
                  "reads defaultconfigs for a config that is missing: a new install, or a new world.\n\n") +
            SharingNote(packId) +
            (skippedText.Length > 0 ? skippedText + "\n\n" : "") +
            "Continue?";

        if (!await Shell.ConfirmAsync($"{verb} to defaultconfigs", message, verb, "Cancel",
                danger: removeOriginal || replacing > 0))
            return;

        _workCts?.Cancel();
        _workCts = new CancellationTokenSource();
        var ct = _workCts.Token;
        _state.Begin("Copying into defaultconfigs...", quiet: false, rowsOnScreen: true);
        try
        {
            var packRoot = App.State.Packs.PackRoot(packId);
            var result = await Task.Run(() =>
            {
                var copied = ConfigHubService.CopyToDefaults(packId, gameDir, todo, removeOriginal, ct);
                // What was just written is the chosen default, not an edit to the old one.
                ConfigEditTracker.Accept(packRoot, todo.Select(i => (i.TargetRelativePath,
                    Path.Combine(gameDir, i.TargetRelativePath.Replace('/', Path.DirectorySeparatorChar)))));
                return copied;
            }, ct);
            var done =
                $"{(removeOriginal ? "Moved" : "Copied")} {todo.Count - result.Failures.Count} config(s) into defaultconfigs" +
                (result.BackedUp > 0 ? $" · {result.BackedUp} replaced file(s) backed up" : "") +
                (result.Failures.Count > 0 ? $" · {result.Failures.Count} failed" : "") + ".";
            if (result.Failures.Count > 0)
                await Shell.AlertAsync("Some files did not copy",
                    string.Join("\n", result.Failures.Take(12)) +
                    (result.Failures.Count > 12 ? $"\n... and {result.Failures.Count - 12} more." : ""));
            await LoadAsync(force: true, note: done);
        }
        catch (OperationCanceledException)
        {
            _state.Cancelled("Stopped - files already copied were left in place.");
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(ConfigsPage), ex);
            _state.Error("Copy failed", "Those files could not all be copied into defaultconfigs.");
        }
    }

    /// <summary>A warning for the defaultconfigs question when this instance's sync would carry config but
    /// not defaultconfigs, so its collaborators would never get the new defaults. Empty otherwise. Local
    /// instances never sync, so they get no warning.</summary>
    private static string SharingNote(Guid packId)
    {
        try
        {
            if (App.State.LocalPacks.Contains(packId)) return "";
            var rules = App.State.Rules.Load(App.State.Packs.PackRoot(packId));
            var configShared = App.State.Rules.Match("config/x.toml", rules).IsAutoShared;
            var defaultsShared = App.State.Rules.Match("defaultconfigs/x.toml", rules).IsAutoShared;
            return configShared && !defaultsShared
                ? "Note: this instance's file rules share config but not defaultconfigs, so people you share " +
                  "it with won't get these copies. Add a Shared rule for defaultconfigs/ in its file rules.\n\n"
                : "";
        }
        catch { return ""; }
    }

    // ── housekeeping: new, rename, delete, restore ───────────────────────────

    private async void OnNewFile(object? sender, RoutedEventArgs? e)
    {
        try
        {
            if (TargetPackId is not { } packId)
            {
                Say("There is no instance to create a file in.");
                return;
            }

            var seed = SelectedRow is { Missing: false } row ? row.Entry.FolderPath + "/" : "config/";
            var entered = await InstanceTabsUi.PromptAsync("New config file",
                "Path inside the instance's game folder - e.g. kubejs/server_scripts/recipes.js. " +
                "End it with a / to create an empty folder instead.", seed, "Create");
            if (string.IsNullOrWhiteSpace(entered)) return;

            var rel = entered.Trim().Replace('\\', '/').TrimStart('/');
            var gameDir = App.State.Packs.GameDir(packId);
            // Drive letters, "..", device names and the like would land outside the game folder.
            if (PathSafety.ResolveInside(gameDir, rel.TrimEnd('/')) is not { } full)
            {
                Say("That path steps outside the instance folder or uses a name that is not allowed.");
                return;
            }

            var open = false;
            if (rel.EndsWith('/'))
            {
                Directory.CreateDirectory(full);
                Say($"Created folder {rel} in {PackName(packId)}.");
            }
            else if (File.Exists(full))
            {
                Say($"{rel} already exists in {PackName(packId)}.");
                return;
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await File.WriteAllTextAsync(full, "");
                // No mod wrote it, so it is the user's edit from the start.
                if (ConfigHubService.KindForPath(rel) is { } kind && ConfigEditTracker.IsTracked(kind))
                    ConfigEditTracker.MarkCreated(App.State.Packs.PackRoot(packId), rel);
                Say($"Created {rel} in {PackName(packId)}.");
                open = true;
            }

            ConfigHubService.Invalidate(packId);
            await LoadAsync(force: true);
            if (open)
            {
                var info = new FileInfo(full);
                await OpenInEditorAsync(new Entry(packId, PackName(packId), rel, full, info.Length,
                    info.LastWriteTimeUtc, ConfigHubService.KindForPath(rel) ?? Kind.Config));
            }
        }
        catch (Exception ex) { Failed("That file or folder could not be created.", ex); }
    }

    private async void OnRowRename(object? sender, RoutedEventArgs? e)
    {
        try
        {
            if (RowFor(sender) is not { Missing: false } row) return;
            var entered = await InstanceTabsUi.PromptAsync("Rename file",
                $"New name for {row.FileName} (it stays in {row.Entry.FolderPath}).", row.FileName, "Rename");
            if (string.IsNullOrWhiteSpace(entered) || entered == row.FileName) return;

            var name = entered.Trim();
            var dir = Path.GetDirectoryName(row.Entry.FullPath)!;
            if (PathSafety.ResolveFileName(dir, name) is not { } dest)
            {
                Say("That is not allowed as a file name.");
                return;
            }

            if (File.Exists(dest))
            {
                Say($"{name} already exists in that folder.");
                return;
            }

            File.Move(row.Entry.FullPath, dest);
            ConfigHubService.Invalidate(row.PackId);
            await LoadAsync(force: true,
                note: $"Renamed {row.FileName} to {name}. " +
                      "Remember that most mods look for an exact config file name.");
        }
        catch (Exception ex) { Failed("That file could not be renamed.", ex); }
    }

    private async void OnRowDelete(object? sender, RoutedEventArgs? e)
    {
        try { await DeleteAsync(RowsFor(sender)); }
        catch (Exception ex) { Failed("That file could not be deleted.", ex); }
    }

    private async Task DeleteAsync(List<ConfigFileRow> rows)
    {
        // A pinned row whose file is gone is removed from the pin list rather than from disk.
        var ghosts = rows.Where(r => r.Missing).ToList();
        rows = rows.Where(r => !r.Missing).ToList();
        if (ghosts.Count > 0)
        {
            foreach (var ghost in ghosts)
                App.State.Settings.ConfigHubPins.Remove(
                    ConfigHubService.PinKey(ghost.PackId, ghost.RelativePath));
            App.State.Settings.Save();
            Refresh();
            Say($"Removed {ghosts.Count} pin(s) whose file no longer exists.");
        }
        if (rows.Count == 0) return;

        var what = rows.Count == 1
            ? $"Delete {rows[0].RelativePath} from {rows[0].Entry.PackName}?"
            : $"Delete {rows.Count} files?";
        var body = what + "\n\n" +
                   (rows.Count > 1
                       ? string.Join("\n", rows.Take(8).Select(r => $"· {r.RelativePath} - {r.Entry.PackName}"))
                         + (rows.Count > 8 ? $"\n... and {rows.Count - 8} more." : "") + "\n\n"
                       : "") +
                   "A mod usually rewrites a missing config with its defaults on the next launch, but any " +
                   "settings in it are lost. This cannot be undone from here.";

        if (!await Shell.ConfirmAsync("Delete file", body, "Delete", "Cancel", danger: true))
            return;

        var deleted = 0;
        var failures = new List<string>();
        foreach (var row in rows)
        {
            try { File.Delete(row.Entry.FullPath); deleted++; ConfigHubService.Invalidate(row.PackId); }
            catch (Exception ex) { failures.Add($"{row.RelativePath}: {ex.Message}"); }
        }

        var deletedNote = $"Deleted {deleted} file(s)." +
                          (failures.Count > 0 ? $" {failures.Count} could not be deleted." : "");
        if (failures.Count > 0)
            await Shell.AlertAsync("Some files were not deleted", string.Join("\n", failures.Take(10)));
        await LoadAsync(force: true, note: deletedNote);
    }

    private async void OnRowRestoreBackup(object? sender, RoutedEventArgs? e)
    {
        try
        {
            if (RowFor(sender) is not { Missing: false } row) return;
            var backups = await Task.Run(() => ConfigHubService.FindBackups(row.Entry.FullPath));
            if (backups.Count == 0)
            {
                await Shell.AlertAsync("No backups",
                    $"There is no backup of {row.FileName} in {row.Entry.PackName}. " +
                    "Backups are written here whenever this page overwrites a file.");
                return;
            }

            // Most recently taken, not newest by mtime: a backup keeps its source file's last-write time.
            var newest = backups[0];
            if (!await Shell.ConfirmAsync("Restore backup",
                    $"Restore {row.FileName} in {row.Entry.PackName} from the backup taken " +
                    $"{ConfigHubService.FormatAge(ConfigHubService.BackupTakenUtc(newest))} " +
                    $"({ConfigHubService.FormatSize(newest.Length)})?\n\n" +
                    (backups.Count > 1 ? $"There are {backups.Count} backups; this restores the newest.\n\n" : "") +
                    "The file as it stands now is backed up first, so this is reversible.",
                    "Restore", "Cancel"))
                return;

            var path = row.Entry.FullPath;
            var source = newest.FullName;
            await Task.Run(() =>
            {
                // Invariant: BackupTakenUtc reads this stamp back to order the backups.
                File.Copy(path, $"{path}.bak-{TimeFormat.StampNow()}", overwrite: true);
                File.Copy(source, path, overwrite: true);
            });
            ConfigHubService.Invalidate(row.PackId);
            await LoadAsync(force: true, note: $"Restored {row.FileName} in {row.Entry.PackName}.");
        }
        catch (Exception ex) { Failed("That backup could not be restored.", ex); }
    }
}
