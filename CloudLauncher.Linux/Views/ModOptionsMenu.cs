using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>Callbacks and context for the shared mod options menu (the Windows launcher's
/// ModOptionsContext). Flag and property edits act on the whole target set; enable, disable, update and
/// delete go to the page through the callbacks, so the dependency and lock rules live in one place.</summary>
public sealed class ModOptionsContext
{
    public required Guid PackId { get; init; }
    public required PackModInventory Inventory { get; init; }

    /// <summary>All installed mods, so the menu can resolve dependency names and offer a picker.</summary>
    public IReadOnlyList<PackMod> AllMods { get; init; } = Array.Empty<PackMod>();

    /// <summary>Raised after a change was applied and saved (the view refreshes).</summary>
    public Action? OnChanged { get; init; }
    public Action<PackMod>? OnOpenPage { get; init; }
    public Action<IReadOnlyList<PackMod>>? OnUpdate { get; init; }
    public Action<PackMod>? OnUpdateToVersion { get; init; }
    public Action<IReadOnlyList<PackMod>>? OnDelete { get; init; }
    public Action<PackMod>? OnReveal { get; init; }
    /// <summary>Publishes the jar as a hosted mod on the server; the menu offers it only for jars no store knows.</summary>
    public Action<PackMod>? OnCreateHostedMod { get; init; }
    public Action<IReadOnlyList<PackMod>, bool>? OnSetEnabled { get; init; }
    /// <summary>Raised after an edit that changes which versions count as an update (the channel or the
    /// followed store), so the view re-runs the update check for those mods.</summary>
    public Action<IReadOnlyList<PackMod>>? OnRecheckUpdates { get; init; }
}

/// <summary>
/// The mod options menu for one or more mods: the Windows launcher's ModOptionsMenu on Avalonia
/// flyouts. With several targets, flag, priority, side, category and tag changes apply to all of them,
/// a toggle shows its check only when every target has it, and single-mod actions (open page, update
/// to a version, dependencies) are left out.
/// </summary>
public static class ModOptionsMenu
{
    private const int IcGlobe = 0xE774, IcEnable = 0xE73E, IcDisable = 0xE711, IcRefresh = 0xE72C, IcHistory = 0xE81C;
    private const int IcUpload = 0xE898;
    private const int IcPage = 0xE7C3, IcTag = 0xE8EC, IcAdd = 0xE710, IcWarn = 0xE7BA, IcFolder = 0xE8B7;
    private const int IcDelete = 0xE74D, IcCopy = 0xE8C8, IcMore = 0xE712, IcRename = 0xE8AC;

    /// <summary>Settings > Mods, "The Update button lets me pick the version".</summary>
    private static bool UpdateButtonPicksVersion => App.State.Settings.UpdateButtonPicksVersion;

    /// <summary>What a row's Update button says: "Update..." when a click opens the version list.</summary>
    public static string UpdateLabel => UpdateButtonPicksVersion ? "Update..." : "Update";

    public static string UpdateToolTip => UpdateButtonPicksVersion
        ? "Pick the version to update to. Right-click to update to the newest."
        : "Update to the newest version. Right-click to pick the version.";

    public static MenuFlyout Build(PackMod mod, ModOptionsContext ctx) => Build(new[] { mod }, ctx);

    public static MenuFlyout Build(IReadOnlyList<PackMod> targets, ModOptionsContext ctx)
    {
        var menu = new MenuFlyout();
        if (targets.Count == 0) return menu;

        var multi = targets.Count > 1;
        var primary = targets[0];

        menu.Items.Add(BuildHeader(targets));
        menu.Items.Add(new Separator());

        if (!multi && ctx.OnOpenPage is not null)
            menu.Items.Add(Item("Open Page", () => ctx.OnOpenPage!.Invoke(primary), Glyph(IcPage)));
        if (!multi && primary.PageUrl is not null)
            menu.Items.Add(Item("Open Website", () => OpenUrl(primary.PageUrl!), Glyph(IcGlobe)));

        menu.Items.Add(BuildCopy(targets));

        // One free-text note per mod, so this stays single-target.
        if (!multi)
            menu.Items.Add(Item(primary.HasNote ? "Edit Note..." : "Add Note...",
                () => _ = EditNoteAsync(primary, ctx), Glyph(0xE8A5), gesture: primary.HasNote ? "set" : null));

        AppendEnableItems(menu, targets, ctx);

        // In the order the Update button offers them: its click first.
        var update = UpdateItem(targets, ctx);
        var toVersion = !multi && ctx.OnUpdateToVersion is not null
            ? Item("Update to Version...", () => ctx.OnUpdateToVersion!.Invoke(primary), Glyph(IcHistory))
            : null;
        foreach (var item in UpdateButtonPicksVersion ? new[] { toVersion, update } : new[] { update, toVersion })
            if (item is not null) menu.Items.Add(item);
        menu.Items.Add(FlagToggle("Lock Updates", targets, ctx, m => m.UpdateLocked, (m, v) => m.UpdateLocked = v));

        // Update channel: release only, plus beta, plus alpha, per mod, or follow the pack.
        var sameChannel = targets.All(t => string.Equals(t.Meta.UpdateChannel, primary.Meta.UpdateChannel, StringComparison.OrdinalIgnoreCase));
        var channel = Parent("Update Channel",
            !sameChannel ? "mixed" : primary.Meta.UpdateChannel is null ? null : ModUpdateChannel.Label(primary.Meta.UpdateChannel));
        var packDefault = Radio($"Pack Default ({ModUpdateChannel.Label(primary.DefaultUpdateChannel)})",
            targets.All(t => t.Meta.UpdateChannel is null),
            () => { ApplyAll(targets, ctx, m => m.UpdateChannel = null); ctx.OnRecheckUpdates?.Invoke(targets); });
        ToolTip.SetTip(packDefault, "Follow the pack's channel (Advanced tab), which itself can follow Settings > Mods");
        channel.Items.Add(packDefault);
        channel.Items.Add(new Separator());
        foreach (var ch in ModUpdateChannel.All)
        {
            var value = ch;
            var item = Radio(ModUpdateChannel.Label(value),
                targets.All(t => string.Equals(t.Meta.UpdateChannel, value, StringComparison.OrdinalIgnoreCase)),
                () => { ApplyAll(targets, ctx, m => m.UpdateChannel = value); ctx.OnRecheckUpdates?.Invoke(targets); });
            ToolTip.SetTip(item, ModUpdateChannel.Describe(value));
            channel.Items.Add(item);
        }
        menu.Items.Add(channel);

        menu.Items.Add(new Separator());

        // Priority
        var samePrio = targets.All(t => t.Meta.Priority == primary.Meta.Priority);
        var prio = Parent("Priority", !samePrio ? "mixed" : primary.Meta.Priority != 0 ? PriorityPalette.Label(primary.Meta.Priority) : null);
        for (var p = 0; p <= 5; p++)
        {
            var pv = p;
            prio.Items.Add(Radio(p == 0 ? "Normal (0)" : $"P{p}", targets.All(t => t.Meta.Priority == pv),
                () => ApplyAll(targets, ctx, m => m.Priority = pv)));
        }
        prio.Items.Add(new Separator());
        prio.Items.Add(Item("Custom...", () => _ = SetCustomPriorityAsync(targets, ctx)));
        menu.Items.Add(prio);

        // Content size: how much the mod brings, as opposed to how much you care about it.
        var sameSize = targets.All(t => t.Meta.ContentSize == primary.Meta.ContentSize);
        var size = Parent("Content Size", !sameSize ? "mixed" : primary.Meta.ContentSize != 0 ? ModContentSize.Label(primary.Meta.ContentSize) : null);
        for (var s = 0; s <= ModContentSize.Max; s++)
        {
            var sv = s;
            var item = Radio(s == 0 ? "Unset" : ModContentSize.Label(s), targets.All(t => t.Meta.ContentSize == sv),
                () => ApplyAll(targets, ctx, m => m.ContentSize = sv));
            ToolTip.SetTip(item, ModContentSize.Describe(s));
            size.Items.Add(item);
        }
        menu.Items.Add(size);

        // Category
        var cats = Parent("Category",
            multi ? null : primary.Meta.Categories.Count > 0 ? string.Join(", ", primary.Meta.Categories) : null);
        var declared = ctx.Inventory.Metadata.Categories(ctx.PackId);
        foreach (var c in declared)
        {
            var name = c.Name;
            // The built-in "Library" category mirrors the IsLibrary flag, so this toggles the flag.
            if (string.Equals(name, ModMetadataService.LibraryCategory, StringComparison.OrdinalIgnoreCase))
            {
                cats.Items.Add(Toggle(name, targets.All(t => t.Meta.IsLibrary), () =>
                {
                    var v = !targets.All(t => t.Meta.IsLibrary);
                    ApplyAll(targets, ctx, m => m.IsLibrary = v);
                    return targets.All(t => t.Meta.IsLibrary);
                }));
                continue;
            }
            cats.Items.Add(Toggle(name, targets.All(t => t.Meta.Categories.Contains(name)), () =>
            {
                var allIn = targets.All(t => t.Meta.Categories.Contains(name));
                ApplyAll(targets, ctx, m => { if (allIn) m.Categories.Remove(name); else if (!m.Categories.Contains(name)) m.Categories.Add(name); });
                return targets.All(t => t.Meta.Categories.Contains(name));
            }));
        }
        if (cats.Items.Count > 0) cats.Items.Add(new Separator());
        cats.Items.Add(Item("New Category...", () => _ = AddCategoryAsync(targets, ctx)));
        var renamable = declared.Where(c => !string.Equals(c.Name, ModMetadataService.LibraryCategory, StringComparison.OrdinalIgnoreCase)).ToList();
        if (renamable.Count > 0)
        {
            var rename = Parent("Rename Category");
            foreach (var c in renamable)
            {
                var name = c.Name;
                rename.Items.Add(Item(name, () => _ = RenameCategoryAsync(name, ctx)));
            }
            cats.Items.Add(rename);
        }
        menu.Items.Add(cats);

        // Side
        var sameSide = targets.All(t => t.Meta.Side == primary.Meta.Side);
        var side = Parent("Side",
            !sameSide ? "mixed" : primary.Meta.Side switch { ModSide.Client => "Client", ModSide.Server => "Server", _ => null });
        side.Items.Add(Radio("Client + Server", targets.All(t => t.Meta.Side == ModSide.Both), () => ApplyAll(targets, ctx, m => m.Side = ModSide.Both)));
        side.Items.Add(Radio("Client Only", targets.All(t => t.Meta.Side == ModSide.Client), () => ApplyAll(targets, ctx, m => m.Side = ModSide.Client)));
        side.Items.Add(Radio("Server Only", targets.All(t => t.Meta.Side == ModSide.Server), () => ApplyAll(targets, ctx, m => m.Side = ModSide.Server)));
        menu.Items.Add(side);

        // Store: only when a target is listed on both.
        if (targets.Any(t => t.IsCrossListed))
        {
            var samePref = targets.All(t => t.Meta.PreferredSource == primary.Meta.PreferredSource);
            var store = Parent("Store",
                !samePref ? "mixed" : multi ? null : primary.PrimarySource == ModSource.CurseForge ? "CurseForge" : "Modrinth");
            var packSource = primary.DefaultSource switch
            {
                ModSource.CurseForge => "CurseForge",
                ModSource.Modrinth => "Modrinth",
                _ => "Modrinth first"
            };
            store.Items.Add(Radio($"Pack Default ({packSource})", targets.All(t => t.Meta.PreferredSource is null),
                () => { ApplyAll(targets, ctx, m => m.PreferredSource = null); ctx.OnRecheckUpdates?.Invoke(targets); }));
            store.Items.Add(new Separator());
            store.Items.Add(Radio("CurseForge", targets.All(t => t.Meta.PreferredSource == ModSource.CurseForge),
                () => { ApplyAll(targets, ctx, m => m.PreferredSource = ModSource.CurseForge); ctx.OnRecheckUpdates?.Invoke(targets); }));
            store.Items.Add(Radio("Modrinth", targets.All(t => t.Meta.PreferredSource == ModSource.Modrinth),
                () => { ApplyAll(targets, ctx, m => m.PreferredSource = ModSource.Modrinth); ctx.OnRecheckUpdates?.Invoke(targets); }));
            menu.Items.Add(store);
        }

        if (!multi) menu.Items.Add(BuildDependencies(primary, ctx));

        menu.Items.Add(new Separator());

        // Flags
        menu.Items.Add(FlagToggle("Library", targets, ctx, m => m.IsLibrary, (m, v) => m.IsLibrary = v));
        menu.Items.Add(FlagToggle("Testing", targets, ctx, m => m.IsTesting, (m, v) => m.IsTesting = v));
        menu.Items.Add(FlagToggle("Extra (Optional)", targets, ctx, m => m.IsExtra, (m, v) => m.IsExtra = v));
        if (!ModMetadataService.IsGlobalScope(ctx.PackId))
        {
            // A pack that defines tags gets the Tags section, with Early access in it as one more tag.
            var tags = ctx.Inventory.Metadata.TagDefs(ctx.PackId);
            menu.Items.Add(tags.Count > 0 ? BuildTags(targets, ctx, tags) : EarlyAccessToggle(targets, ctx));
        }

        // Incompatibility
        var anyIncompat = targets.Any(t =>
            t.Meta.IncompatibleWithUnknown || t.Meta.UpdateIncompatible
            || t.Meta.UpdateIncompatibleWithUnknown || t.Meta.IncompatibleWith.Count > 0);
        var incompat = Parent("Incompatibility", anyIncompat ? "set" : null);
        incompat.Items.Add(FlagToggle("Incompatible With Unknown Mods", targets, ctx,
            m => m.IncompatibleWithUnknown, (m, v) => m.IncompatibleWithUnknown = v));
        incompat.Items.Add(FlagToggle("Updating Breaks Compatibility", targets, ctx,
            m => m.UpdateIncompatible, (m, v) => m.UpdateIncompatible = v));
        var unknownUpdate = FlagToggle("Updating Breaks Unknown Mods", targets, ctx,
            m => m.UpdateIncompatibleWithUnknown, (m, v) => m.UpdateIncompatibleWithUnknown = v);
        ToolTip.SetTip(unknownUpdate, "For a mod whose updates are known to break things you have not installed yet: a warning to your future self, since the launcher cannot see the clash.");
        incompat.Items.Add(unknownUpdate);
        if (!multi) AppendIncompatibleMods(incompat, primary, ctx);
        menu.Items.Add(incompat);

        menu.Items.Add(new Separator());

        if (!multi && RevealItem(primary, ctx) is { } reveal) menu.Items.Add(reveal);
        // Only for jars no store recognises; an identified mod is already published by someone. The
        // gesture text says why the item is disabled.
        if (ctx.OnCreateHostedMod is not null && !multi)
            menu.Items.Add(Item("Create Hosted Mod From Jar",
                () => ctx.OnCreateHostedMod!.Invoke(primary), Glyph(IcUpload),
                gesture: primary.IsExternal ? null : "already linked",
                enabled: primary.IsExternal));
        if (DeleteItem(targets, ctx) is { } delete) menu.Items.Add(delete);
        return menu;
    }

    /// <summary>The short menu a click on a row's "..." button opens: open the page, update, toggle,
    /// show in folder, delete, and "More Options..." for the full menu.</summary>
    public static MenuFlyout BuildQuick(IReadOnlyList<PackMod> targets, ModOptionsContext ctx, Control anchor)
    {
        var menu = new MenuFlyout();
        if (targets.Count == 0) return menu;

        var multi = targets.Count > 1;
        var primary = targets[0];

        menu.Items.Add(BuildHeader(targets));
        menu.Items.Add(new Separator());

        if (!multi && primary.PageUrl is not null)
            menu.Items.Add(Item("Open Website", () => OpenUrl(primary.PageUrl!), Glyph(IcGlobe)));
        else if (!multi && ctx.OnOpenPage is not null)
            menu.Items.Add(Item("Open Page", () => ctx.OnOpenPage!.Invoke(primary), Glyph(IcPage)));

        if (targets.Any(t => t.HasUpdate))
        {
            if (UpdateButtonPicksVersion && !multi && ctx.OnUpdateToVersion is not null)
                menu.Items.Add(Item("Update to Version...", () => ctx.OnUpdateToVersion!.Invoke(primary), Glyph(IcHistory)));
            if (UpdateItem(targets, ctx) is { } update) menu.Items.Add(update);
        }

        AppendEnableItems(menu, targets, ctx);

        var tail = new List<MenuItem>();
        if (!multi && RevealItem(primary, ctx) is { } reveal) tail.Add(reveal);
        if (DeleteItem(targets, ctx) is { } delete) tail.Add(delete);
        if (tail.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var item in tail) menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        // Opened once the quick menu has closed, where it stood.
        menu.Items.Add(Item("More Options...", () =>
            Dispatcher.UIThread.Post(() => Build(targets, ctx).ShowAt(anchor), DispatcherPriority.Background), Glyph(IcMore)));
        return menu;
    }

    // ── a mod row's Update button ───────────────────────────────────────────────

    /// <summary>A plain click on a row's Update button: the version list, or the newest, by the
    /// setting. "Update all" never goes through here.</summary>
    public static void RunUpdateButton(PackMod mod, Action<PackMod> toNewest, Action<PackMod>? pickVersion)
    {
        if (UpdateButtonPicksVersion && pickVersion is not null) pickVersion(mod);
        else toNewest(mod);
    }

    /// <summary>A right-click on the Update button: a one-item menu with whichever update the click does
    /// not do. False when there is nothing else to offer.</summary>
    public static bool OpenUpdateButtonMenu(Control button, PackMod mod, Action<PackMod> toNewest, Action<PackMod>? pickVersion)
    {
        if (pickVersion is null) return false;
        var menu = new MenuFlyout();
        menu.Items.Add(UpdateButtonPicksVersion
            ? Item("Update to Newest", () => toNewest(mod), Glyph(IcRefresh),
                gesture: mod.LatestVersion?.VersionNumber is { Length: > 0 and <= 24 } newest ? newest : null)
            : Item("Update to Version...", () => pickVersion(mod), Glyph(IcHistory)));
        menu.ShowAt(button);
        return true;
    }

    // ── items shared by both menus ──────────────────────────────────────────────

    private static void AppendEnableItems(MenuFlyout menu, IReadOnlyList<PackMod> targets, ModOptionsContext ctx)
    {
        if (ctx.OnSetEnabled is null) return;
        if (targets.Count > 1)
        {
            menu.Items.Add(Item("Enable All", () => ctx.OnSetEnabled!.Invoke(targets, true), Glyph(IcEnable)));
            menu.Items.Add(Item("Disable All", () => ctx.OnSetEnabled!.Invoke(targets, false), Glyph(IcDisable)));
        }
        else
        {
            menu.Items.Add(targets[0].Enabled
                ? Item("Disable", () => ctx.OnSetEnabled!.Invoke(targets, false), Glyph(IcDisable))
                : Item("Enable", () => ctx.OnSetEnabled!.Invoke(targets, true), Glyph(IcEnable)));
        }
    }

    /// <summary>"Update to Newest", with gesture text saying how much of the selection the update lock
    /// is holding back.</summary>
    private static MenuItem? UpdateItem(IReadOnlyList<PackMod> targets, ModOptionsContext ctx)
    {
        if (ctx.OnUpdate is null) return null;
        var updatable = targets.Count(t => t.HasUpdate);
        var held = targets.Count(t => t.HasUpdate && t.Meta.UpdateLocked);
        return Item(targets.Count > 1 ? "Update All to Newest" : "Update to Newest",
            () => ctx.OnUpdate!.Invoke(targets), Glyph(IcRefresh),
            gesture: updatable == 0 ? null
                   : held == 0 ? "available"
                   : held == updatable ? "locked"
                   : $"{updatable - held} of {updatable}",
            enabled: updatable > 0);
    }

    private static MenuItem? RevealItem(PackMod mod, ModOptionsContext ctx) =>
        ctx.OnReveal is null ? null : Item("Show in Folder", () => ctx.OnReveal!.Invoke(mod), Glyph(IcFolder));

    private static MenuItem? DeleteItem(IReadOnlyList<PackMod> targets, ModOptionsContext ctx) =>
        ctx.OnDelete is null ? null
            : Item(targets.Count > 1 ? $"Delete {targets.Count} Files" : "Delete File",
                () => ctx.OnDelete!.Invoke(targets), Glyph(IcDelete));

    // ── copy ────────────────────────────────────────────────────────────────────

    /// <summary>Copy the mod's name, page link or jar file name. With several mods, the whole selection,
    /// one per line.</summary>
    private static MenuItem BuildCopy(IReadOnlyList<PackMod> targets)
    {
        var multi = targets.Count > 1;
        var primary = targets[0];
        var parent = Parent("Copy", null, Glyph(IcCopy));

        parent.Items.Add(Item(multi ? $"{targets.Count} Names" : "Name", () => CopyText(Lines(targets.Select(t => t.DisplayName)))));
        var links = targets.Where(t => t.PageUrl is not null).Select(t => t.PageUrl!).ToList();
        parent.Items.Add(Item(multi ? $"{links.Count} Page Links" : "Page Link", () => CopyText(Lines(links)), enabled: links.Count > 0));
        parent.Items.Add(Item(multi ? $"{targets.Count} File Names" : "File Name",
            () => CopyText(Lines(targets.Select(t => Path.GetFileName(t.FilePath))))));
        if (!multi)
            parent.Items.Add(Item("Name and Version", () => CopyText($"{primary.DisplayName} {primary.VersionLabel}")));
        return parent;

        static string Lines(IEnumerable<string> values) => string.Join(Environment.NewLine, values);
    }

    private static void CopyText(string text)
    {
        var clipboard = TopLevel.GetTopLevel(MainWindow.Current)?.Clipboard;
        if (clipboard is null) { MainWindow.Current.Toast("Could not reach the clipboard.", danger: true); return; }
        _ = clipboard.SetTextAsync(text);
    }

    // ── note ────────────────────────────────────────────────────────────────────

    private static async Task EditNoteAsync(PackMod mod, ModOptionsContext ctx)
    {
        var text = await ModOptionsCards.NoteAsync(mod.DisplayName, mod.Meta.Note ?? "");
        if (text is null) return;
        text = text.Trim();
        mod.Meta.Note = text.Length == 0 ? null : text;
        Persist(mod, ctx);
    }

    // ── dependencies submenu (single mod) ───────────────────────────────────────

    private static MenuItem BuildDependencies(PackMod mod, ModOptionsContext ctx)
    {
        var graph = ModGraph.Build(ctx.AllMods);
        var resolved = graph.DependenciesOf(mod).OrderBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        var resolvedSet = new HashSet<PackMod>(resolved);

        // Manual dependencies that are also auto-resolved are listed once.
        var manualMods = mod.Meta.ManualDependencies
            .Select(k => (key: k, mod: ctx.AllMods.FirstOrDefault(m => m.CandidateKeys.Contains(k, StringComparer.OrdinalIgnoreCase))))
            .Where(x => x.mod is null || !resolvedSet.Contains(x.mod))
            .ToList();

        var count = resolved.Count + manualMods.Count;
        var parent = Parent("Dependencies", count > 0 ? count.ToString() : null, Glyph(0));

        foreach (var dep in resolved)
            parent.Items.Add(Item(dep.DisplayName, () => { }, gesture: "auto", enabled: false));
        if (resolved.Count > 0 && manualMods.Count > 0) parent.Items.Add(new Separator());
        foreach (var (key, depMod) in manualMods)
        {
            var label = depMod?.DisplayName ?? key;
            var k = key;
            parent.Items.Add(Item(label, () => { mod.Meta.ManualDependencies.Remove(k); Persist(mod, ctx); }, gesture: "remove"));
        }
        if (parent.Items.Count > 0) parent.Items.Add(new Separator());
        parent.Items.Add(Item("Add Dependency...", () => _ = AddDependencyAsync(mod, ctx), Glyph(IcAdd)));
        return parent;
    }

    private static async Task AddDependencyAsync(PackMod mod, ModOptionsContext ctx)
    {
        var manual = new HashSet<string>(mod.Meta.ManualDependencies, StringComparer.OrdinalIgnoreCase);
        var already = new HashSet<PackMod>(ModGraph.Build(ctx.AllMods).DependenciesOf(mod));
        var candidates = ctx.AllMods
            .Where(m => !ReferenceEquals(m, mod) && !m.CandidateKeys.Any(k => manual.Contains(k)) && !already.Contains(m))
            .ToList();
        if (candidates.Count == 0) return;

        var pick = await ModOptionsCards.PickModAsync("Add Dependency", candidates);
        if (pick is null) return;
        if (!mod.Meta.ManualDependencies.Contains(pick.Key)) mod.Meta.ManualDependencies.Add(pick.Key);
        Persist(mod, ctx);
    }

    // ── specific incompatible mods (single mod) ──────────────────────────────────

    /// <summary>The mods this one is marked incompatible with (each removable) plus a picker. A conflict
    /// is recorded on both mods, so it shows from either side.</summary>
    private static void AppendIncompatibleMods(MenuItem parent, PackMod mod, ModOptionsContext ctx)
    {
        var conflicts = mod.Meta.IncompatibleWith
            .Select(k => (key: k, mod: ctx.AllMods.FirstOrDefault(m => m.CandidateKeys.Contains(k, StringComparer.OrdinalIgnoreCase))))
            .ToList();

        parent.Items.Add(new Separator());
        foreach (var (key, conflictMod) in conflicts)
        {
            var k = key;
            var other = conflictMod;
            parent.Items.Add(Item(conflictMod?.DisplayName ?? key, () => RemoveIncompatibleMod(mod, k, other, ctx), gesture: "remove"));
        }
        parent.Items.Add(Item("Incompatible With Mod...", () => _ = AddIncompatibleModAsync(mod, ctx), Glyph(IcAdd)));
    }

    private static async Task AddIncompatibleModAsync(PackMod mod, ModOptionsContext ctx)
    {
        var existing = new HashSet<string>(mod.Meta.IncompatibleWith, StringComparer.OrdinalIgnoreCase);
        var candidates = ctx.AllMods
            .Where(m => !ReferenceEquals(m, mod) && !m.CandidateKeys.Any(k => existing.Contains(k)))
            .ToList();
        if (candidates.Count == 0) return;

        var pick = await ModOptionsCards.PickModAsync("Mark Incompatible Mod", candidates);
        if (pick is null) return;

        // Incompatibility is mutual: recorded on both mods so it shows in either menu.
        if (!mod.Meta.IncompatibleWith.Contains(pick.Key)) mod.Meta.IncompatibleWith.Add(pick.Key);
        if (!pick.Meta.IncompatibleWith.Contains(mod.Key)) pick.Meta.IncompatibleWith.Add(mod.Key);
        ctx.Inventory.SaveMeta(ctx.PackId, pick);
        Persist(mod, ctx);
    }

    private static void RemoveIncompatibleMod(PackMod mod, string key, PackMod? conflictMod, ModOptionsContext ctx)
    {
        mod.Meta.IncompatibleWith.Remove(key);
        if (conflictMod is not null)
        {
            var modKeys = new HashSet<string>(mod.CandidateKeys, StringComparer.OrdinalIgnoreCase);
            conflictMod.Meta.IncompatibleWith.RemoveAll(modKeys.Contains);
            ctx.Inventory.SaveMeta(ctx.PackId, conflictMod);
        }
        Persist(mod, ctx);
    }

    // ── prompts ─────────────────────────────────────────────────────────────────

    private static async Task SetCustomPriorityAsync(IReadOnlyList<PackMod> targets, ModOptionsContext ctx)
    {
        var input = await InstanceTabsUi.PromptAsync("Set Priority", "Priority number", targets[0].Meta.Priority.ToString());
        if (input is not null && int.TryParse(input.Trim(), out var v)) ApplyAll(targets, ctx, m => m.Priority = v);
    }

    private static async Task AddCategoryAsync(IReadOnlyList<PackMod> targets, ModOptionsContext ctx)
    {
        var input = await InstanceTabsUi.PromptAsync("New Category", "Category name", "", "Create");
        if (string.IsNullOrWhiteSpace(input)) return;
        var nm = input.Trim();
        ctx.Inventory.Metadata.AddCategory(ctx.PackId, nm);
        ApplyAll(targets, ctx, m => { if (!m.Categories.Contains(nm)) m.Categories.Add(nm); });
    }

    private static async Task RenameCategoryAsync(string oldName, ModOptionsContext ctx)
    {
        var input = await InstanceTabsUi.PromptAsync("Rename Category", "New category name", oldName, "Rename");
        if (string.IsNullOrWhiteSpace(input)) return;
        var newName = input.Trim();
        if (string.Equals(newName, oldName, StringComparison.OrdinalIgnoreCase)) return;
        ctx.Inventory.Metadata.RenameCategory(ctx.PackId, oldName, newName);
        App.State.ModPlans.RenameCategoryReferences(ctx.PackId, oldName, newName); // board group cards stay pointed at it
        ctx.OnChanged?.Invoke();
    }

    // ── apply + helpers ──────────────────────────────────────────────────────────

    /// <summary>Applies a meta change to every target, saves each, then fires OnChanged once.</summary>
    private static void ApplyAll(IReadOnlyList<PackMod> targets, ModOptionsContext ctx, Action<ModMeta> apply)
    {
        foreach (var t in targets) { apply(t.Meta); ctx.Inventory.SaveMeta(ctx.PackId, t); }
        ctx.OnChanged?.Invoke();
    }

    private static void Persist(PackMod mod, ModOptionsContext ctx)
    {
        ctx.Inventory.SaveMeta(ctx.PackId, mod);
        ctx.OnChanged?.Invoke();
    }

    /// <summary>A flag over the whole target set: checked only when every target has it; a click sets
    /// them all to the opposite.</summary>
    private static MenuItem FlagToggle(string header, IReadOnlyList<PackMod> targets, ModOptionsContext ctx,
        Func<ModMeta, bool> get, Action<ModMeta, bool> set)
    {
        return Toggle(header, targets.All(t => get(t.Meta)), () =>
        {
            var v = !targets.All(t => get(t.Meta));
            ApplyAll(targets, ctx, m => set(m, v));
            return targets.All(t => get(t.Meta));
        });
    }

    /// <summary>"Early access": shared with early versions of the pack and kept out of released ones.
    /// The mark goes on the mod ids the jars declare, so a jar that declares none can't carry it.</summary>
    private static MenuItem EarlyAccessToggle(IReadOnlyList<PackMod> targets, ModOptionsContext ctx)
    {
        var markable = targets.Where(t => t.JarModIds.Count > 0).ToList();
        var item = Toggle("Early Access", markable.Count > 0 && markable.All(t => t.IsEarlyAccess), () =>
        {
            var on = !markable.All(t => t.IsEarlyAccess);
            ctx.Inventory.Metadata.SetEarlyAccess(ctx.PackId, markable.SelectMany(t => t.JarModIds), on);
            foreach (var t in markable) t.IsEarlyAccess = on;
            ctx.OnChanged?.Invoke();
            return on;
        });
        item.IsEnabled = markable.Count > 0;
        ToolTip.SetTip(item, markable.Count > 0
            ? "Shared with the early versions of this pack and left out of released ones: an export leaves it out unless you tick Include early-access mods."
            : "This jar declares no mod id, so it can't be marked.");
        return item;
    }

    // ── tags ────────────────────────────────────────────────────────────────────

    /// <summary>The Tags section, only for a pack that defines tags: a check item per tag, the
    /// early-access mark as one more, then what manages the pack's tags.</summary>
    private static MenuItem BuildTags(IReadOnlyList<PackMod> targets, ModOptionsContext ctx, IReadOnlyList<ModTag> tags)
    {
        // The checks are read off the rows, so they are brought up to date first.
        ctx.Inventory.StampTags(ctx.PackId, targets);
        var taggable = targets.Where(t => t.JarModIds.Count > 0).ToList();
        var parent = Parent("Tags", targets.Count > 1 ? null : TagSummary(targets[0]), Glyph(IcTag));

        foreach (var tag in tags)
            parent.Items.Add(TagToggle(tag, targets, taggable, ctx));
        parent.Items.Add(EarlyAccessToggle(targets, ctx));

        parent.Items.Add(new Separator());
        parent.Items.Add(Item("New Tag...", () => _ = AddTagAsync(targets, ctx), Glyph(IcAdd)));
        parent.Items.Add(BuildTagEditor(tags, ctx));
        return parent;
    }

    private static string TagSummary(PackMod mod)
    {
        var names = mod.Tags.Select(t => t.Name).ToList();
        if (mod.IsEarlyAccess) names.Add(ModMetadataService.EarlyAccessTagName);
        return string.Join(", ", names);
    }

    private static MenuItem TagToggle(ModTag tag, IReadOnlyList<PackMod> targets, IReadOnlyList<PackMod> taggable, ModOptionsContext ctx)
    {
        var name = tag.Name;
        bool AllHave() => taggable.Count > 0 && taggable.All(t => t.HasTag(name));

        var item = Toggle(name, AllHave(), () =>
        {
            ctx.Inventory.SetTag(ctx.PackId, taggable, name, !AllHave(), ctx.AllMods);
            ctx.OnChanged?.Invoke();
            return AllHave();
        });
        item.IsEnabled = taggable.Count > 0;
        if (taggable.Count == 0)
            ToolTip.SetTip(item, targets.Count == 1
                ? "This jar declares no mod id, so it can't be tagged."
                : "None of these jars declares a mod id, so they can't be tagged.");
        else if (targets.Count - taggable.Count > 0)
            ToolTip.SetTip(item, $"{targets.Count - taggable.Count} of the {targets.Count} selected jars declare no mod id and stay untagged.");
        return item;
    }

    /// <summary>"Edit Tags": each of the pack's tags with Rename, Colour and Remove.</summary>
    private static MenuItem BuildTagEditor(IReadOnlyList<ModTag> tags, ModOptionsContext ctx)
    {
        var parent = Parent("Edit Tags", null, Glyph(IcRename));
        foreach (var tag in tags)
        {
            var name = tag.Name;
            var entry = Parent(name);
            entry.Items.Add(Item("Rename...", () => _ = RenameTagAsync(name, ctx)));
            var colour = Parent("Colour");
            foreach (var (label, hex) in AccentPalette.Colors)
            {
                var picked = hex;
                colour.Items.Add(Item(label, () => ApplyTagColor(name, picked, ctx),
                    gesture: string.Equals(tag.Color, hex, StringComparison.OrdinalIgnoreCase) ? "set" : null));
            }
            colour.Items.Add(new Separator());
            colour.Items.Add(Item("Custom...", () => _ = PickTagColorAsync(tag, ctx)));
            entry.Items.Add(colour);
            entry.Items.Add(new Separator());
            entry.Items.Add(Item("Remove...", () => _ = RemoveTagAsync(name, ctx)));
            parent.Items.Add(entry);
        }
        return parent;
    }

    /// <summary>The full colour picker, seeded with the colours the pack's tags already use.</summary>
    private static async Task PickTagColorAsync(ModTag tag, ModOptionsContext ctx)
    {
        var inUse = ctx.Inventory.Metadata.TagDefs(ctx.PackId)
            .Select(t => t.Color).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!).ToList();
        var picked = await ColorPickerCard.ShowAsync(MainWindow.Current, $"Colour for '{tag.Name}'", tag.Color, inUse, allowNone: false);
        if (picked is { Hex: { } hex }) ApplyTagColor(tag.Name, hex, ctx);
    }

    private static async Task AddTagAsync(IReadOnlyList<PackMod> targets, ModOptionsContext ctx)
    {
        var input = await InstanceTabsUi.PromptAsync("New Tag", "Tag name", "", "Create");
        if (string.IsNullOrWhiteSpace(input)) return;

        if (ctx.Inventory.Metadata.AddTag(ctx.PackId, input) is not { } tag)
        {
            await MainWindow.Current.AlertAsync("New Tag", ReservedNameMessage);
            return;
        }
        var taggable = targets.Where(t => t.JarModIds.Count > 0).ToList();
        ctx.Inventory.SetTag(ctx.PackId, taggable, tag.Name, true, ctx.AllMods);
        ctx.OnChanged?.Invoke();
    }

    private static async Task RenameTagAsync(string oldName, ModOptionsContext ctx)
    {
        var input = await InstanceTabsUi.PromptAsync("Rename Tag", "New tag name", oldName, "Rename");
        if (string.IsNullOrWhiteSpace(input)) return;

        var newName = ModMetadataService.CleanTagName(input);
        if (string.Equals(newName, oldName, StringComparison.Ordinal)) return;
        if (!ctx.Inventory.Metadata.RenameTag(ctx.PackId, oldName, input))
        {
            await MainWindow.Current.AlertAsync("Rename Tag", newName is null
                ? ReservedNameMessage
                : $"This pack already has a tag called '{newName}'.");
            return;
        }
        TagsEdited(ctx);
    }

    private const string ReservedNameMessage =
        "\"" + ModMetadataService.EarlyAccessTagName + "\" is already in this menu, so a tag can't have that name.";

    private static async Task RemoveTagAsync(string name, ModOptionsContext ctx)
    {
        var carrying = ctx.AllMods.Count(m => m.HasTag(name));
        if (!await MainWindow.Current.ConfirmAsync("Remove Tag",
                carrying == 0
                    ? $"Remove the tag '{name}' from this pack?"
                    : $"Remove the tag '{name}' from this pack and take it off {carrying} mod(s)?\n\nThe mods themselves aren't touched.",
                "Remove", "Cancel", danger: true))
            return;
        if (ctx.Inventory.Metadata.RemoveTag(ctx.PackId, name)) TagsEdited(ctx);
    }

    private static void ApplyTagColor(string name, string hex, ModOptionsContext ctx)
    {
        if (ctx.Inventory.Metadata.SetTagColor(ctx.PackId, name, hex)) TagsEdited(ctx);
    }

    private static void TagsEdited(ModOptionsContext ctx)
    {
        ctx.Inventory.StampTags(ctx.PackId, ctx.AllMods);
        ctx.OnChanged?.Invoke();
    }

    // ── building blocks ─────────────────────────────────────────────────────────

    private static MenuItem BuildHeader(IReadOnlyList<PackMod> targets)
    {
        var sp = new StackPanel { Margin = new Thickness(2) };
        if (targets.Count == 1)
        {
            var mod = targets[0];
            sp.Children.Add(new TextBlock { Text = mod.DisplayName, FontWeight = Avalonia.Media.FontWeight.SemiBold, MaxWidth = 250, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
            var line = new TextBlock { Text = mod.SourceLabel + (mod.Enabled ? "" : "  ·  disabled"), FontSize = 11 };
            line.Classes.Add("caption");
            sp.Children.Add(line);
        }
        else
        {
            sp.Children.Add(new TextBlock { Text = $"{targets.Count} mods selected", FontWeight = Avalonia.Media.FontWeight.SemiBold });
            var line = new TextBlock { Text = "Changes apply to all", FontSize = 11 };
            line.Classes.Add("caption");
            sp.Children.Add(line);
        }
        return new MenuItem { Header = sp, IsHitTestVisible = false, Focusable = false };
    }

    /// <summary>A menu header with a quiet note at the right edge ("available", "mixed", a count).</summary>
    private static object Head(string text, string? gesture)
    {
        if (gesture is null) return text;
        var note = new TextBlock { Text = gesture, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, MaxWidth = 200 };
        note.Classes.Add("caption");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(note, 1);
        grid.Children.Add(note);
        return grid;
    }

    private static MenuItem Item(string header, Action onClick, object? icon = null, string? gesture = null, bool enabled = true)
    {
        var mi = new MenuItem { Header = Head(header, gesture), IsEnabled = enabled };
        if (icon is not null) mi.Icon = icon;
        mi.Click += (_, _) =>
        {
            try { onClick(); }
            catch (Exception ex) { AppLog.LogError(nameof(ModOptionsMenu), ex); }
        };
        return mi;
    }

    private static MenuItem Parent(string header, string? gesture = null, object? icon = null)
    {
        var mi = new MenuItem { Header = Head(header, gesture) };
        if (icon is not null) mi.Icon = icon;
        return mi;
    }

    /// <summary>A checkable item that stays open so several can be toggled in a row.</summary>
    private static MenuItem Toggle(string header, bool active, Func<bool> toggle)
    {
        var mi = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = active, StaysOpenOnClick = true };
        mi.Click += (_, _) =>
        {
            try { mi.IsChecked = toggle(); }
            catch (Exception ex) { AppLog.LogError(nameof(ModOptionsMenu), ex); }
        };
        return mi;
    }

    private static MenuItem Radio(string header, bool active, Action onClick)
    {
        var mi = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, IsChecked = active };
        mi.Click += (_, _) =>
        {
            try { onClick(); }
            catch (Exception ex) { AppLog.LogError(nameof(ModOptionsMenu), ex); }
        };
        return mi;
    }

    private static TextBlock Glyph(int code)
    {
        var t = new TextBlock { Text = code <= 0 ? "" : char.ConvertFromUtf32(code), Width = 16, FontSize = 13, TextAlignment = Avalonia.Media.TextAlignment.Center };
        t.Classes.Add("icon");
        return t;
    }

    /// <summary>Hands a mod page URL to the browser. Page URLs come from store metadata and shared packs,
    /// so only http and https links are opened.</summary>
    internal static void OpenUrl(string? url)
    {
        if (!SafeLaunch.OpenUrl(url)) MainWindow.Current.Toast("Your browser could not be opened.", danger: true);
    }
}
