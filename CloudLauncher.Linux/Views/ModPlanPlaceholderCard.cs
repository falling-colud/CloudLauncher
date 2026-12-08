using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CloudLauncher.Services;

namespace CloudLauncher.Views;

/// <summary>A placeholder's editable fields, copied off the card and back again (the Windows
/// launcher's ModPlaceholderDialog.Draft).</summary>
public sealed class PlaceholderDraft
{
    public string Name { get; set; } = "";
    public string Status { get; set; } = PlanPlaceholderStatus.NeedsPort;
    public string Link { get; set; } = "";
    public string Note { get; set; } = "";

    /// <summary>The attached store project as a mod key (modrinth:..., curseforge:...).</summary>
    public string? ProjectKey { get; set; }
    public string? ProjectName { get; set; }
    public string? IconUrl { get; set; }

    public string? CheckedFor { get; set; }
    public bool? CheckedFound { get; set; }
    public DateTimeOffset? CheckedAt { get; set; }
}

/// <summary>The store side of placeholder cards: project keys and pages, and the one on-demand
/// "is there a version for this pack?" request. Same logic as the Windows launcher's.</summary>
internal static class PlaceholderStores
{
    public static string? KeyFor(ModSummary mod) => mod.Source switch
    {
        ModSource.Modrinth => $"modrinth:{mod.Id}",
        ModSource.CurseForge => $"curseforge:{mod.Id}",
        _ => null
    };

    public static string PageUrl(ModSummary mod)
    {
        var segment = string.IsNullOrWhiteSpace(mod.Slug) || mod.Slug.Any(char.IsWhiteSpace) ? mod.Id : mod.Slug;
        return mod.Source == ModSource.CurseForge
            ? $"https://www.curseforge.com/minecraft/mc-mods/{segment}"
            : $"https://modrinth.com/mod/{segment}";
    }

    public static (ModSource Source, string IdOrSlug)? ProjectOf(string? key, string? link)
    {
        if (key is { Length: > 0 })
        {
            var i = key.IndexOf(':');
            if (i > 0 && i < key.Length - 1)
            {
                var id = key[(i + 1)..];
                if (key.StartsWith("modrinth:", StringComparison.OrdinalIgnoreCase)) return (ModSource.Modrinth, id);
                if (key.StartsWith("curseforge:", StringComparison.OrdinalIgnoreCase)) return (ModSource.CurseForge, id);
            }
        }
        return ModPlanService.StoreProjectOf(link) is { } fromLink ? (fromLink.Source, fromLink.Slug) : null;
    }

    public static string Target(string mc, string? loader) => loader is null ? mc : $"{mc} {loader.ToLowerInvariant()}";

    public static string TargetLabel(string mc, string? loader) => loader is null ? mc : $"{mc} {LoaderLabel(loader)}";

    private static string LoaderLabel(string loader) => loader.ToLowerInvariant() switch
    {
        "neoforge" => "NeoForge",
        "forge" => "Forge",
        "fabric" => "Fabric",
        "quilt" => "Quilt",
        _ => loader
    };

    public static string Answer(bool found, string mc, string? loader, DateTimeOffset? at)
    {
        var when = at is { } t ? $" (checked {t.LocalDateTime:d MMM})" : "";
        return found
            ? $"Yes: there is a {TargetLabel(mc, loader)} version{when}."
            : $"No {TargetLabel(mc, loader)} version yet{when}.";
    }

    public static async Task<bool> HasVersionAsync(ModSource source, string idOrSlug, string mc, string? loader)
    {
        if (source == ModSource.Modrinth)
            return (await App.State.Modrinth.GetVersionsStrictAsync(idOrSlug, mc, loader)).Count > 0;

        if (!int.TryParse(idOrSlug, out var modId))
        {
            var bySlug = await App.State.CurseForge.SearchBySlugAsync(idOrSlug);
            if (bySlug.FirstOrDefault() is not { } project || !int.TryParse(project.Id, out modId))
                throw new InvalidOperationException("CurseForge has no project at that link.");
        }
        return (await App.State.CurseForge.GetVersionsAsync(modId, mc, loader, maxPages: 1)).Count > 0;
    }
}

/// <summary>The in-page card that adds or edits a placeholder (the Windows ModPlaceholderDialog).</summary>
internal static class ModPlanPlaceholderCard
{
    private static Button Make(string text, string cls)
    {
        var b = new Button { Content = text, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        b.Classes.Add(cls);
        return b;
    }

    private static TextBlock Caption(string text, Thickness margin)
    {
        var t = new TextBlock { Text = text, Margin = margin };
        t.Classes.Add("caption");
        return t;
    }

    private static TextBlock Hint(string text, Thickness margin)
    {
        var t = Caption(text, margin);
        t.TextWrapping = TextWrapping.Wrap;
        t.Opacity = 0.8;
        return t;
    }

    private static Control StatusContent(string status)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new Ellipse
        {
            Width = 7, Height = 7, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = new SolidColorBrush(Color.Parse(PlanPlaceholderStatus.Hex(status)))
        });
        sp.Children.Add(new TextBlock { Text = PlanPlaceholderStatus.Label(status), VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    /// <summary>One search result as the list shows it.</summary>
    private sealed record Hit(ModSummary Mod);

    /// <summary>Shows the card and returns the edited draft, or null when cancelled.</summary>
    public static async Task<PlaceholderDraft?> ShowAsync(PlaceholderDraft draft, bool isNew, string? mcVersion, string? loader)
    {
        var mc = string.IsNullOrWhiteSpace(mcVersion) ? null : mcVersion.Trim();
        var ld = string.IsNullOrWhiteSpace(loader) ? null : loader.Trim();
        var done = new TaskCompletionSource<PlaceholderDraft?>();
        string? autoLink = null;
        if (draft.ProjectKey is not null && ModPlanService.StoreProjectOf(draft.Link) is not null) autoLink = draft.Link;

        var heading = new TextBlock { Text = isNew ? "Add placeholder" : "Edit placeholder" };
        heading.Classes.Add("h2");
        var blurb = Hint("A mod the pack doesn't have yet, kept on the board until the real one is in.", new Thickness(0, 6, 0, 0));

        var nameBox = new TextBox { Text = draft.Name };
        var statusPanel = new WrapPanel();
        var radios = new Dictionary<string, RadioButton>();
        foreach (var status in PlanPlaceholderStatus.All)
        {
            var radio = new RadioButton
            {
                GroupName = "PlaceholderStatus", Margin = new Thickness(0, 0, 14, 4),
                IsChecked = status == PlanPlaceholderStatus.Normalize(draft.Status), Content = StatusContent(status)
            };
            radios[status] = radio;
            statusPanel.Children.Add(radio);
        }
        string Selected() => radios.FirstOrDefault(kv => kv.Value.IsChecked == true).Key ?? PlanPlaceholderStatus.NeedsPort;

        var linkBox = new TextBox { Text = draft.Link, Watermark = "CurseForge, Modrinth, GitHub or any other link" };
        var noteBox = new TextBox
        {
            Text = draft.Note, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 64, VerticalContentAlignment = VerticalAlignment.Top
        };

        // Attach a real project.
        var modrinth = new RadioButton { Content = "Modrinth", GroupName = "PlaceholderStore", IsChecked = draft.ProjectKey?.StartsWith("curseforge:", StringComparison.OrdinalIgnoreCase) != true, Margin = new Thickness(0, 0, 8, 0) };
        var curse = new RadioButton { Content = "CurseForge", GroupName = "PlaceholderStore", IsChecked = !(modrinth.IsChecked ?? true), Margin = new Thickness(0, 0, 8, 0) };
        var searchBox = new TextBox { Text = draft.Name };
        var searchBtn = Make("Search", "ghost");
        searchBtn.MinWidth = 0;
        var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var radioRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { modrinth, curse } };
        searchRow.Children.Add(radioRow);
        Grid.SetColumn(searchBox, 1);
        searchRow.Children.Add(searchBox);
        Grid.SetColumn(searchBtn, 2);
        searchBtn.Margin = new Thickness(8, 0, 0, 0);
        searchRow.Children.Add(searchBtn);
        var searchStatus = Hint("", new Thickness(2, 6, 0, 0));
        searchStatus.IsVisible = false;
        var results = new ListBox { MaxHeight = 190 };
        var resultsHost = new Border { Margin = new Thickness(0, 8, 0, 0), Child = results, IsVisible = false };
        var attachedName = new TextBlock();
        var attachedMeta = new TextBlock();
        attachedMeta.Classes.Add("caption");
        var detach = new Button { Content = "Remove", Margin = new Thickness(8, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        detach.Classes.Add("link");
        ToolTip.SetTip(detach, "Stop tying this placeholder to that project");
        var attachedGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        attachedGrid.Children.Add(new StackPanel { Children = { attachedName, attachedMeta }, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(detach, 1);
        attachedGrid.Children.Add(detach);
        var attached = new Border { Padding = new Thickness(10, 6), Margin = new Thickness(0, 10, 0, 0), IsVisible = false, Child = attachedGrid, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
        attached.Classes.Add("dialog");

        var checkBtn = new Button { Margin = new Thickness(0, 10, 0, 0) };
        checkBtn.Classes.Add("ghost");
        ToolTip.SetTip(checkBtn, "Asks the store once whether this project has a version for the pack");
        var checkText = Hint("", new Thickness(2, 6, 0, 0));
        checkText.IsVisible = false;

        var ok = Make(isNew ? "Add" : "Save", "primary");
        var cancel = Make("Cancel", "ghost");

        void Say(TextBlock t, string? text) { t.Text = text ?? ""; t.IsVisible = !string.IsNullOrEmpty(text); }
        (ModSource Source, string IdOrSlug)? CheckTarget() => PlaceholderStores.ProjectOf(draft.ProjectKey, linkBox.Text);

        void ShowAttached()
        {
            if (draft.ProjectKey is not { } key) { attached.IsVisible = false; return; }
            attached.IsVisible = true;
            var name = draft.ProjectName is { Length: > 0 } n ? n : (nameBox.Text ?? "").Trim();
            attachedName.Text = name.Length > 0 ? name : key;
            attachedMeta.Text = "Attached  ·  " + (key.StartsWith("curseforge:", StringComparison.OrdinalIgnoreCase) ? "CurseForge" : "Modrinth");
        }
        void ShowCheck()
        {
            var can = mc is not null && CheckTarget() is not null;
            checkBtn.IsVisible = can;
            if (mc is not null) checkBtn.Content = $"Is there a {PlaceholderStores.TargetLabel(mc, ld)} version?";
            if (can && draft.CheckedFound is { } found
                && string.Equals(draft.CheckedFor, PlaceholderStores.Target(mc!, ld), StringComparison.OrdinalIgnoreCase))
                Say(checkText, PlaceholderStores.Answer(found, mc!, ld, draft.CheckedAt));
            else if (!can) Say(checkText, null);
        }
        void ClearCheck() { draft.CheckedFor = null; draft.CheckedFound = null; draft.CheckedAt = null; Say(checkText, null); }

        nameBox.TextChanged += (_, _) => ok.IsEnabled = !string.IsNullOrWhiteSpace(nameBox.Text);
        ok.IsEnabled = !string.IsNullOrWhiteSpace(nameBox.Text);
        linkBox.TextChanged += (_, _) => ShowCheck();

        var searchRun = 0;
        async Task SearchAsync()
        {
            var query = (searchBox.Text ?? "").Trim();
            if (query.Length == 0) query = (nameBox.Text ?? "").Trim();
            if (query.Length == 0) return;
            var run = ++searchRun;
            var useCurse = curse.IsChecked == true;
            var store = useCurse ? "CurseForge" : "Modrinth";
            Say(searchStatus, $"Searching {store}...");
            try
            {
                var found = useCurse
                    ? await App.State.CurseForge.SearchAsync(query, limit: 12)
                    : await App.State.Modrinth.SearchAsync(query, limit: 12);
                if (run != searchRun) return;
                results.ItemsSource = found.Select(m => new ListBoxItem
                {
                    Tag = new Hit(m),
                    Content = (m.Name) + "  ·  " + (m.Author is { Length: > 0 } a ? $"by {a}  ·  " : "")
                              + $"{m.DownloadCount:N0} downloads"
                }).ToList();
                resultsHost.IsVisible = found.Count > 0;
                Say(searchStatus, found.Count == 0
                    ? $"Nothing on {store} matches \"{query}\"."
                    : "Pick one to attach it. Results include every version and loader.");
            }
            catch (Exception ex)
            {
                if (run != searchRun) return;
                resultsHost.IsVisible = false;
                Say(searchStatus, $"Could not search {store}: {ex.Message}");
            }
        }
        searchBtn.Click += (_, _) => _ = SearchAsync();
        searchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = SearchAsync(); } };

        results.SelectionChanged += (_, _) =>
        {
            if ((results.SelectedItem as ListBoxItem)?.Tag is not Hit hit) return;
            var mod = hit.Mod;
            draft.ProjectKey = PlaceholderStores.KeyFor(mod);
            draft.ProjectName = mod.Name;
            draft.IconUrl = mod.IconUrl;
            ClearCheck();
            if (string.IsNullOrWhiteSpace(nameBox.Text)) nameBox.Text = mod.Name;
            if (string.IsNullOrWhiteSpace(linkBox.Text) || string.Equals((linkBox.Text ?? "").Trim(), autoLink, StringComparison.Ordinal))
            {
                autoLink = PlaceholderStores.PageUrl(mod);
                linkBox.Text = autoLink;
            }
            resultsHost.IsVisible = false;
            Say(searchStatus, null);
            ShowAttached();
            ShowCheck();
        };
        detach.Click += (_, _) =>
        {
            draft.ProjectKey = null; draft.ProjectName = null; draft.IconUrl = null;
            if (string.Equals((linkBox.Text ?? "").Trim(), autoLink, StringComparison.Ordinal)) linkBox.Text = "";
            autoLink = null;
            ClearCheck();
            ShowAttached();
            ShowCheck();
        };
        checkBtn.Click += async (_, _) =>
        {
            if (mc is null || CheckTarget() is not { } target) return;
            checkBtn.IsEnabled = false;
            Say(checkText, $"Asking {(target.Source == ModSource.CurseForge ? "CurseForge" : "Modrinth")}...");
            try
            {
                var found = await PlaceholderStores.HasVersionAsync(target.Source, target.IdOrSlug, mc, ld);
                draft.CheckedFor = PlaceholderStores.Target(mc, ld);
                draft.CheckedFound = found;
                draft.CheckedAt = DateTimeOffset.Now;
                var text = PlaceholderStores.Answer(found, mc, ld, draft.CheckedAt);
                if (found && PlanPlaceholderStatus.IsOpen(Selected()))
                {
                    radios[PlanPlaceholderStatus.Found].IsChecked = true;
                    text += " Marked it Found.";
                }
                Say(checkText, text);
            }
            catch (Exception ex) { Say(checkText, "Could not check: " + ex.Message); }
            finally { checkBtn.IsEnabled = true; }
        };

        void Accept()
        {
            var name = (nameBox.Text ?? "").Trim();
            if (name.Length == 0) { nameBox.Focus(); return; }
            draft.Name = name;
            draft.Status = Selected();
            draft.Link = (linkBox.Text ?? "").Trim();
            draft.Note = (noteBox.Text ?? "").TrimEnd();
            done.TrySetResult(draft);
        }
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => done.TrySetResult(null);
        nameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Accept(); } };
        linkBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Accept(); } };

        ShowAttached();
        ShowCheck();

        var rule = new Border { Height = 1, Margin = new Thickness(0, 16, 0, 10), Opacity = 0.3 };
        rule.Classes.Add("dialog");
        var body = new StackPanel
        {
            Children =
            {
                heading, blurb,
                Caption("Name", new Thickness(0, 14, 0, 4)), nameBox,
                Caption("Status", new Thickness(0, 12, 0, 6)), statusPanel,
                Caption("Link (optional)", new Thickness(0, 6, 0, 4)), linkBox,
                Caption("Note (optional)", new Thickness(0, 12, 0, 4)), noteBox,
                rule,
                Caption("FIND IT ON A STORE", new Thickness(0)),
                Hint("If it exists, just not for this pack, attach it: the card gets its icon and link, and knows the mod once it is installed.", new Thickness(0, 4, 0, 8)),
                searchRow, searchStatus, resultsHost, attached, checkBtn, checkText
            }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 14, 0, 0), Children = { cancel, ok } };
        var card = new Border
        {
            Width = 500, MaxHeight = 700,
            Child = new DockPanel
            {
                Children =
                {
                    buttons,
                    new ScrollViewer { Content = body, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }
                }
            }
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        card.Classes.Add("dialog");
        Dispatcher.UIThread.Post(() => { nameBox.Focus(); nameBox.SelectAll(); }, DispatcherPriority.Background);
        return await MainWindow.Current.ShowCardAsync(card, done.Task, () => done.TrySetResult(null));
    }
}
