using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>
/// The small cards the mod options menu and Modpack Management ask things with: a note for a mod, one
/// mod picked from a list (the Windows ModPickerDialog) and one version picked from a mod's versions
/// (the Windows ModVersionPickerDialog). Each is a card over the page.
/// </summary>
internal static class ModOptionsCards
{
    private static Button Make(string text, string cls)
    {
        var b = new Button { Content = text, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        b.Classes.Add(cls);
        return b;
    }

    private static TextBlock Heading(string text)
    {
        var h = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        h.Classes.Add("h2");
        return h;
    }

    private static StackPanel Buttons(params Button[] buttons)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 18, 0, 0)
        };
        foreach (var b in buttons) row.Children.Add(b);
        return row;
    }

    // ── a note ────────────────────────────────────────────────────────────────

    /// <summary>A free-text note for one mod. Null when cancelled; empty text clears the note.</summary>
    public static async Task<string?> NoteAsync(string modName, string current)
    {
        var done = new TaskCompletionSource<string?>();
        var sub = new TextBlock { Text = modName, Margin = new Thickness(0, 6, 0, 10), TextTrimming = TextTrimming.CharacterEllipsis };
        sub.Classes.Add("muted");
        var box = new TextBox
        {
            Text = current,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 110,
            MaxHeight = 220,
            Watermark = "Why it is here, what it needs..."
        };
        var save = Make("Save", "primary");
        var cancel = Make("Cancel", "ghost");
        save.Click += (_, _) => done.TrySetResult(box.Text ?? "");
        cancel.Click += (_, _) => done.TrySetResult(null);
        var card = new Border { Width = 480, Child = new StackPanel { Children = { Heading("Note"), sub, box, Buttons(cancel, save) } } };
        card.Classes.Add("dialog");
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { box.Focus(); box.CaretIndex = box.Text?.Length ?? 0; },
            Avalonia.Threading.DispatcherPriority.Background);
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }

    // ── one mod from a list ───────────────────────────────────────────────────

    /// <summary>Picks one of <paramref name="candidates"/>, with a filter box. Null when cancelled.</summary>
    public static async Task<PackMod?> PickModAsync(string title, IReadOnlyList<PackMod> candidates)
    {
        var done = new TaskCompletionSource<PackMod?>();
        var ordered = candidates.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        var search = new TextBox { Watermark = "Filter Mods", Margin = new Thickness(0, 12, 0, 8) };
        var list = new ListBox { ItemsSource = ordered, MaxHeight = 300, MinHeight = 120 };
        list.ItemTemplate = new FuncDataTemplate<PackMod>((m, _) =>
        {
            var name = new TextBlock { Text = m?.DisplayName ?? "", TextTrimming = TextTrimming.CharacterEllipsis };
            var meta = new TextBlock { Text = m?.SourceLabel ?? "" };
            meta.Classes.Add("caption");
            return new StackPanel { Margin = new Thickness(2, 3), Children = { name, meta } };
        });
        var pick = Make("Pick", "primary");
        var cancel = Make("Cancel", "ghost");
        pick.IsEnabled = false;
        search.TextChanged += (_, _) =>
        {
            var q = search.Text?.Trim() ?? "";
            list.ItemsSource = q.Length == 0 ? ordered
                : ordered.Where(m => m.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                                     || m.FileName.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        };
        list.SelectionChanged += (_, _) => pick.IsEnabled = list.SelectedItem is PackMod;
        list.DoubleTapped += (_, _) => { if (list.SelectedItem is PackMod m) done.TrySetResult(m); };
        pick.Click += (_, _) => done.TrySetResult(list.SelectedItem as PackMod);
        cancel.Click += (_, _) => done.TrySetResult(null);
        var card = new Border { Width = 480, Child = new StackPanel { Children = { Heading(title), search, list, Buttons(cancel, pick) } } };
        card.Classes.Add("dialog");
        Avalonia.Threading.Dispatcher.UIThread.Post(() => search.Focus(), Avalonia.Threading.DispatcherPriority.Background);
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }

    // ── one version of a mod ──────────────────────────────────────────────────

    /// <summary>What the version card answers: the version, and whether to hold the mod there.</summary>
    public sealed record VersionPick(ModVersion Version, bool KeepVersion);

    private sealed record VersionRow(ModVersion Version, bool Compatible, bool Current)
    {
        public string Title => Version.VersionNumber + (Current ? "  (installed)" : "");
        public string Detail =>
            $"{Version.ReleaseChannel} · {string.Join(", ", Version.GameVersions.Take(4))}"
            + (Version.GameVersions.Length > 4 ? "..." : "")
            + (Version.Loaders.Length > 0 ? " · " + string.Join(", ", Version.Loaders) : "")
            + " · " + Version.DatePublished.ToLocalTime().ToString("d MMM yyyy");
    }

    /// <summary>Picks a version to install (any channel). By default only those for the pack's Minecraft
    /// version and loader are listed; a box shows them all. Null when cancelled.</summary>
    public static async Task<VersionPick?> PickVersionAsync(string modName, IReadOnlyList<ModVersion> versions,
        string? mc, string? loader, string? currentVersionId, string? currentVersionNumber, bool locked)
    {
        var done = new TaskCompletionSource<VersionPick?>();
        bool Compatible(ModVersion v) =>
            (mc is null || v.GameVersions.Contains(mc, StringComparer.OrdinalIgnoreCase))
            && (loader is null || v.Loaders.Length == 0 || v.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase));
        bool IsCurrent(ModVersion v) =>
            (currentVersionId is not null && v.Id == currentVersionId)
            || (currentVersionId is null && currentVersionNumber is not null && v.VersionNumber == currentVersionNumber);

        var sub = new TextBlock { Margin = new Thickness(0, 6, 0, 8), TextWrapping = TextWrapping.Wrap };
        sub.Classes.Add("muted");
        var showAll = new CheckBox { Content = "Show All Versions", Margin = new Thickness(0, 0, 0, 6) };
        var keep = new CheckBox { Content = "Keep This Version", IsChecked = locked, Margin = new Thickness(0, 10, 0, 0) };
        ToolTip.SetTip(keep, "Lock the mod to this version so Update All skips it");
        var list = new ListBox { MaxHeight = 320, MinHeight = 120 };
        list.ItemTemplate = new FuncDataTemplate<VersionRow>((r, _) =>
        {
            var title = new TextBlock { Text = r?.Title ?? "", TextTrimming = TextTrimming.CharacterEllipsis };
            var detail = new TextBlock { Text = r?.Detail ?? "", TextTrimming = TextTrimming.CharacterEllipsis };
            detail.Classes.Add("caption");
            return new StackPanel { Margin = new Thickness(2, 3), Opacity = r is { Compatible: false } ? 0.6 : 1, Children = { title, detail } };
        });
        var install = Make("Install", "primary");
        var cancel = Make("Cancel", "ghost");

        void Refresh()
        {
            var all = showAll.IsChecked == true;
            var rows = versions.Where(v => all || Compatible(v)).Select(v => new VersionRow(v, Compatible(v), IsCurrent(v))).ToList();
            list.ItemsSource = rows;
            sub.Text = rows.Count == 0
                ? "No versions found."
                : $"{rows.Count} version(s){(mc is not null && !all ? $" for {mc}" : "")}. Pick one to install.";
            if (rows.Count > 0) list.SelectedIndex = 0;
        }
        showAll.IsCheckedChanged += (_, _) => Refresh();
        list.SelectionChanged += (_, _) => install.IsEnabled = list.SelectedItem is VersionRow;
        list.DoubleTapped += (_, _) => { if (list.SelectedItem is VersionRow r) done.TrySetResult(new VersionPick(r.Version, keep.IsChecked == true)); };
        install.Click += (_, _) =>
        {
            if (list.SelectedItem is VersionRow r) done.TrySetResult(new VersionPick(r.Version, keep.IsChecked == true));
        };
        cancel.Click += (_, _) => done.TrySetResult(null);
        Refresh();

        var card = new Border
        {
            Width = 540,
            Child = new StackPanel { Children = { Heading(modName), sub, showAll, list, keep, Buttons(cancel, install) } }
        };
        card.Classes.Add("dialog");
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }

    /// <summary>After a successful install: "Keep This Version" locks the mod there and pins the version;
    /// unticked clears both. Called only after the install worked.</summary>
    public static void ApplyKeepVersion(Guid packId, PackMod mod, VersionPick pick)
    {
        mod.Meta.UpdateLocked = pick.KeepVersion;
        mod.Meta.PinnedVersionId = pick.KeepVersion ? pick.Version.Id : null;
        App.State.ModInventory.SaveMeta(packId, mod);
    }
}
