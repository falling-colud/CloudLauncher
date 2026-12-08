using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The Categories tab of Modpack Management (the Windows launcher's ModCategoriesView): categories on
/// the left, the mods in the chosen one in the middle, everything else on the right. Add and remove with
/// the buttons, Enter or a double-click; right-click a category for rename, colour, order and delete, a
/// mod for its full options menu. "Import from instance" copies another instance's categories.
/// </summary>
/// <remarks>Left out: drag and drop between the lists.</remarks>
public sealed class ModCategoriesTab : UserControl
{
    private sealed record CategoryRow(string Name, IBrush Swatch, int Count, string Detail, bool Builtin);

    private readonly Guid _scope;
    private IReadOnlyList<PackMod> _mods = Array.Empty<PackMod>();
    private Func<Action?, ModOptionsContext>? _ctx;
    private Action? _onEdited;
    private Action? _onReload;
    private string? _selectedCategory;
    private bool _syncing;

    private readonly TextBlock _summary = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ListBox _categoryList = new() { SelectionMode = SelectionMode.Single };
    private readonly ListBox _memberList = new() { SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle };
    private readonly ListBox _candidateList = new() { SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle };
    private readonly TextBlock _membersHeader = new() { Text = "In This Category" };
    private readonly Button _removeButton = new() { Content = "Remove from Category", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _addButton = new() { Content = "Add to Category", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly CheckBox _onlyUntagged = new() { Content = "Only Untagged", HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBox _search = new() { Watermark = "Search mods" };

    /// <summary>True when the host page has its own search box and the mods passed are already filtered by it.</summary>
    public bool HostOwnsSearch { get; set; }

    /// <summary>What the host narrowed the mods to, shown beside the counts.</summary>
    public string? ScopeNote { get; set; }

    /// <summary>Every mod the host has, when the set passed is narrower (a delete acts on the whole document).</summary>
    public IReadOnlyList<PackMod>? UnfilteredMods { get; set; }

    public ModCategoriesTab(PackDetail pack) : this(pack.Id) { }

    /// <param name="scopeId">A pack id, or <see cref="ModMetadataService.GlobalScope"/> for the launcher-wide Mods page.</param>
    public ModCategoriesTab(Guid scopeId)
    {
        _scope = scopeId;
        Build();
    }

    /// <param name="ctx">Builds the options menu's context; its argument is what to run after a change.</param>
    /// <param name="onEdited">Tells the page a mod's data changed, so the other views refresh.</param>
    /// <param name="onReload">Re-scans the pack's mods (after a delete or another version).</param>
    public void Load(IReadOnlyList<PackMod> mods, Func<Action?, ModOptionsContext> ctx, Action onEdited, Action onReload)
    {
        _mods = mods;
        _ctx = ctx;
        _onEdited = onEdited;
        _onReload = onReload;
        Refresh();
    }

    // ── layout ───────────────────────────────────────────────────────────────

    private static TextBlock Caption(TextBlock t)
    {
        t.Classes.Add("caption");
        return t;
    }

    private void Build()
    {
        _summary.Classes.Add("caption");
        _status.Classes.Add("caption");
        var import = new Button { Content = "Import from Instance" };
        import.Click += (_, _) => _ = ImportAsync();
        ToolTip.SetTip(import, "Copy another instance's categories, and which mods are in them, into this one");
        var create = new Button { Content = "New Category" };
        create.Classes.Add("primary");
        create.Click += (_, _) => NewCategory();

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(_summary);
        Grid.SetColumn(_status, 1);
        _status.Margin = new Thickness(16, 0, 8, 0);
        top.Children.Add(_status);
        Grid.SetColumn(import, 2);
        import.Margin = new Thickness(0, 0, 8, 0);
        top.Children.Add(import);
        Grid.SetColumn(create, 3);
        top.Children.Add(create);

        _categoryList.ItemTemplate = new FuncDataTemplate<CategoryRow>((row, _) => CategoryItem(row), true);
        _memberList.ItemTemplate = new FuncDataTemplate<PackMod>((mod, _) => ModItem(mod), true);
        _candidateList.ItemTemplate = new FuncDataTemplate<PackMod>((mod, _) => ModItem(mod), true);
        ToolTip.SetTip(_categoryList, "Right-click for rename, colour, order and delete");
        ToolTip.SetTip(_memberList, "Enter or double-click to remove, right-click for everything else");
        ToolTip.SetTip(_candidateList, "Enter or double-click to add, right-click for everything else");

        _categoryList.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            _selectedCategory = (_categoryList.SelectedItem as CategoryRow)?.Name;
            RefreshLists();
        };
        _categoryList.ContextRequested += OnCategoryContext;
        _memberList.SelectionChanged += (_, _) => UpdateButtons();
        _candidateList.SelectionChanged += (_, _) => UpdateButtons();
        _memberList.DoubleTapped += (_, _) => RemoveSelected();
        _candidateList.DoubleTapped += (_, _) => AddSelected();
        _memberList.KeyDown += (_, e) => { if (e.Key == Key.Enter) { RemoveSelected(); e.Handled = true; } };
        _candidateList.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddSelected(); e.Handled = true; } };
        _memberList.ContextRequested += (_, e) => OnModContext(_memberList, e);
        _candidateList.ContextRequested += (_, e) => OnModContext(_candidateList, e);
        _removeButton.Click += (_, _) => RemoveSelected();
        _addButton.Click += (_, _) => AddSelected();
        _onlyUntagged.IsCheckedChanged += (_, _) => RefreshLists();
        _search.TextChanged += (_, _) => RefreshLists();

        var left = Column(Caption(new TextBlock { Text = "Categories" }), _categoryList, null);
        var middle = Column(Caption(_membersHeader), _memberList, _removeButton);
        var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 6) };
        searchRow.Children.Add(Caption(new TextBlock { Text = "Everything Else", VerticalAlignment = VerticalAlignment.Center }));
        Grid.SetColumn(_onlyUntagged, 1);
        searchRow.Children.Add(_onlyUntagged);
        var right = new DockPanel();
        DockPanel.SetDock(searchRow, Dock.Top);
        DockPanel.SetDock(_search, Dock.Top);
        _search.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(_addButton, Dock.Bottom);
        _addButton.Margin = new Thickness(0, 8, 0, 0);
        right.Children.Add(searchRow);
        right.Children.Add(_search);
        right.Children.Add(_addButton);
        right.Children.Add(Wrap(_candidateList));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("240,*,*") };
        grid.Children.Add(left);
        Grid.SetColumn(middle, 1);
        middle.Margin = new Thickness(10, 0, 0, 0);
        grid.Children.Add(middle);
        Grid.SetColumn(right, 2);
        right.Margin = new Thickness(10, 0, 0, 0);
        grid.Children.Add(right);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(grid);
        Content = root;
    }

    private static Border Wrap(Control list)
    {
        var well = new Border { Child = list };
        well.Classes.Add("well");
        return well;
    }

    private static DockPanel Column(TextBlock header, Control list, Control? bottom)
    {
        var panel = new DockPanel();
        header.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        if (bottom is not null)
        {
            DockPanel.SetDock(bottom, Dock.Bottom);
            bottom.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(bottom);
        }
        panel.Children.Add(Wrap(list));
        return panel;
    }

    private static Control CategoryItem(CategoryRow row)
    {
        var swatch = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Background = row.Swatch, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var name = new TextBlock { Text = row.Name, TextTrimming = TextTrimming.CharacterEllipsis };
        var detail = new TextBlock { Text = row.Detail, IsVisible = row.Detail.Length > 0 };
        detail.Classes.Add("caption");
        var count = new TextBlock { Text = row.Count.ToString(), VerticalAlignment = VerticalAlignment.Center };
        count.Classes.Add("caption");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(swatch);
        var text = new StackPanel { Children = { name, detail } };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Grid.SetColumn(count, 2);
        grid.Children.Add(count);
        return grid;
    }

    private static Control ModItem(PackMod mod)
    {
        var name = new TextBlock { Text = mod.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = mod.Enabled ? 1 : 0.5 };
        var cats = new TextBlock { Text = mod.CategoriesLabel, IsVisible = !string.IsNullOrEmpty(mod.CategoriesLabel), TextTrimming = TextTrimming.CharacterEllipsis };
        cats.Classes.Add("caption");
        return new StackPanel { Children = { name, cats } };
    }

    // ── refresh ──────────────────────────────────────────────────────────────

    private void Refresh()
    {
        var meta = App.State.ModMetadata;
        var rows = meta.Categories(_scope)
            .Select(c =>
            {
                var members = MembersOf(c.Name);
                return new CategoryRow(c.Name, ModLook.BrushOf(c.Color) ?? Brushes.Gray, members.Count, DetailFor(members, c.Builtin), c.Builtin);
            })
            .ToList();

        _search.IsVisible = !HostOwnsSearch;
        _selectedCategory ??= rows.FirstOrDefault()?.Name;
        _syncing = true;
        _categoryList.ItemsSource = rows;
        _categoryList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Name, _selectedCategory, StringComparison.OrdinalIgnoreCase));
        _syncing = false;
        if (_categoryList.SelectedItem is null) _selectedCategory = null;

        var untagged = _mods.Count(m => m.Meta.Categories.Count == 0);
        var scope = ScopeNote is { Length: > 0 } note ? $" ({note})" : "";
        _summary.Text = $"{rows.Count} categor{(rows.Count == 1 ? "y" : "ies")}   ·   {_mods.Count} mod{(_mods.Count == 1 ? "" : "s")}{scope}"
                        + (untagged > 0 ? $"   ·   {untagged} untagged" : "   ·   all tagged");
        RefreshLists();
    }

    private static string DetailFor(IReadOnlyList<PackMod> members, bool builtin)
    {
        var parts = new List<string>();
        if (builtin) parts.Add("library flag");
        var large = members.Count(m => m.ContentSize == 3);
        var medium = members.Count(m => m.ContentSize == 2);
        var small = members.Count(m => m.ContentSize == 1);
        if (large + medium + small > 0)
        {
            var sizes = new List<string>(3);
            if (large > 0) sizes.Add($"{large}L");
            if (medium > 0) sizes.Add($"{medium}M");
            if (small > 0) sizes.Add($"{small}S");
            parts.Add(string.Join(" ", sizes));
        }
        var disabled = members.Count(m => !m.Enabled);
        if (disabled > 0) parts.Add($"{disabled} off");
        return string.Join("  ·  ", parts);
    }

    private List<PackMod> MembersOf(string category) =>
        _mods.Where(m => m.Meta.Categories.Any(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase)))
             .OrderByDescending(m => m.Priority)
             .ThenByDescending(m => m.ContentSize)
             .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
             .ToList();

    private void RefreshLists()
    {
        if (_selectedCategory is null)
        {
            _membersHeader.Text = "In This Category";
            _memberList.ItemsSource = null;
            _candidateList.ItemsSource = null;
            UpdateButtons();
            return;
        }
        var members = MembersOf(_selectedCategory);
        _membersHeader.Text = $"In {_selectedCategory}  ·  {members.Count}";
        _memberList.ItemsSource = members;

        var inCategory = new HashSet<PackMod>(members);
        IEnumerable<PackMod> candidates = _mods.Where(m => !inCategory.Contains(m));
        if (_onlyUntagged.IsChecked == true) candidates = candidates.Where(m => m.Meta.Categories.Count == 0);
        var query = HostOwnsSearch ? null : _search.Text?.Trim();
        if (!string.IsNullOrEmpty(query))
            candidates = candidates.Where(m => m.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                                               || m.CategoriesLabel.Contains(query, StringComparison.OrdinalIgnoreCase));
        _candidateList.ItemsSource = candidates.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        UpdateButtons();
    }

    private bool IsBuiltin(string name) =>
        App.State.ModMetadata.Categories(_scope).Any(c => c.Builtin && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    private void UpdateButtons()
    {
        var canEdit = _selectedCategory is not null;
        var library = _selectedCategory is not null && IsBuiltin(_selectedCategory);
        var members = _memberList.SelectedItems?.Count ?? 0;
        var candidates = _candidateList.SelectedItems?.Count ?? 0;
        _addButton.IsEnabled = canEdit && candidates > 0;
        _addButton.Content = library
            ? (candidates > 1 ? $"Mark {candidates} as Library" : "Mark as Library")
            : (candidates > 1 ? $"Add {candidates} to Category" : "Add to Category");
        _removeButton.IsEnabled = canEdit && members > 0;
        _removeButton.Content = library
            ? (members > 1 ? $"Unmark {members}" : "Unmark Library")
            : (members > 1 ? $"Remove {members} from Category" : "Remove from Category");
    }

    // ── edits ────────────────────────────────────────────────────────────────

    private void Say(string text) => _status.Text = text;

    private void Edited()
    {
        Refresh();
        _onEdited?.Invoke();
    }

    private void Assign(IReadOnlyList<PackMod> mods, string category, bool member)
    {
        if (mods.Count == 0) return;
        var changed = App.State.ModMetadata.SetMembership(_scope, mods, category, member);
        var isLibrary = IsBuiltin(category);
        Say(changed == 0
            ? "Nothing to change."
            : isLibrary
                ? $"Marked {changed} mod{(changed == 1 ? "" : "s")} as {(member ? "library" : "not library")}."
                : $"{(member ? "Added" : "Removed")} {changed} mod{(changed == 1 ? "" : "s")} {(member ? "to" : "from")} '{category}'.");
        Edited();
    }

    private void AddSelected()
    {
        if (_selectedCategory is null) return;
        Assign(_candidateList.SelectedItems!.Cast<PackMod>().ToList(), _selectedCategory, true);
    }

    private void RemoveSelected()
    {
        if (_selectedCategory is null) return;
        Assign(_memberList.SelectedItems!.Cast<PackMod>().ToList(), _selectedCategory, false);
    }

    private void OnModContext(ListBox list, ContextRequestedEventArgs e)
    {
        if (_ctx is null) return;
        var mod = (e.Source as Control)?.DataContext as PackMod;
        if (mod is null) return;
        var selected = list.SelectedItems!.Cast<PackMod>().ToList();
        IReadOnlyList<PackMod> targets = selected.Contains(mod) ? selected : new[] { mod };
        ModOptionsMenu.Build(targets, _ctx(Edited)).ShowAt(list, true);
        e.Handled = true;
    }

    private void NewCategory() => _ = NewCategoryAsync();

    private async Task NewCategoryAsync()
    {
        var input = await InstanceTabsUi.PromptAsync("New Category", "Category name", "", "Create");
        if (string.IsNullOrWhiteSpace(input)) return;
        var name = input.Trim();
        App.State.ModMetadata.AddCategory(_scope, name);
        App.State.ModMetadata.SetCategoryColor(_scope, name, NextFreeColor());
        _selectedCategory = name;
        Edited();
    }

    /// <summary>Full HSV picker for anything the eight quick presets do not cover. Seeds its swatch row
    /// with the colours already used in this pack, so matching an existing one is a single click.</summary>
    private async Task PickColorAsync(string category, string? current)
    {
        var inUse = App.State.ModMetadata.Categories(_scope)
            .Select(c => c.Color)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c!)
            .ToList();
        var picked = await ColorPickerCard.ShowAsync(MainWindow.Current, $"Colour for '{category}'", current, inUse);
        if (picked is not { } choice) return;
        App.State.ModMetadata.SetCategoryColor(_scope, category, choice.Hex);
        Edited();
    }

    private string NextFreeColor()
    {
        var used = App.State.ModMetadata.Categories(_scope).Select(c => c.Color).Where(c => c is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, hex) in AccentPalette.Colors)
            if (!used.Contains(hex)) return hex;
        return AccentPalette.Colors[used.Count % AccentPalette.Colors.Length].Hex;
    }

    private async Task RenameAsync(string oldName)
    {
        var input = await InstanceTabsUi.PromptAsync("Rename Category", "New category name", oldName, "Rename");
        if (string.IsNullOrWhiteSpace(input)) return;
        var newName = input.Trim();
        if (string.Equals(newName, oldName, StringComparison.OrdinalIgnoreCase)) return;
        App.State.ModMetadata.RenameCategory(_scope, oldName, newName);
        App.State.ModPlans.RenameCategoryReferences(_scope, oldName, newName);
        _selectedCategory = null;
        Edited();
    }

    private async Task DeleteAsync(string name)
    {
        var members = (UnfilteredMods ?? _mods).Count(m => m.Meta.Categories.Any(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)));
        if (!await MainWindow.Current.ConfirmAsync("Delete Category",
                members == 0
                    ? $"Delete the category '{name}'?"
                    : $"Delete '{name}' and untag {members} mod(s)?\n\nThe mods themselves aren't touched.",
                "Delete", "Cancel"))
            return;
        App.State.ModMetadata.RemoveCategory(_scope, name);
        _selectedCategory = null;
        Edited();
    }

    private void MoveCategory(string name, int target)
    {
        App.State.ModMetadata.MoveCategory(_scope, name, target);
        Edited();
    }

    private void OnCategoryContext(object? sender, ContextRequestedEventArgs e)
    {
        var row = (e.Source as Control)?.DataContext as CategoryRow;
        var menu = new MenuFlyout();
        if (row is not null)
        {
            _selectedCategory = row.Name;
            _syncing = true;
            _categoryList.SelectedItem = row;
            _syncing = false;
            RefreshLists();

            if (!row.Builtin)
                menu.Items.Add(Item("Rename", () => _ = RenameAsync(row.Name)));

            var current = App.State.ModMetadata.CategoryColor(_scope, row.Name);
            var colour = new MenuItem { Header = "Colour" };
            foreach (var (name, hex) in AccentPalette.Colors)
            {
                var captured = hex;
                var item = new MenuItem
                {
                    Header = string.Equals(current, hex, StringComparison.OrdinalIgnoreCase) ? name + "  ✓" : name,
                    Icon = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = ModLook.BrushOf(hex) }
                };
                item.Click += (_, _) => { App.State.ModMetadata.SetCategoryColor(_scope, row.Name, captured); Edited(); };
                colour.Items.Add(item);
            }
            colour.Items.Add(new Separator());
            colour.Items.Add(Item("Custom...", () => _ = PickColorAsync(row.Name, current)));
            colour.Items.Add(Item("No Colour", () => { App.State.ModMetadata.SetCategoryColor(_scope, row.Name, null); Edited(); }));
            menu.Items.Add(colour);

            var all = App.State.ModMetadata.Categories(_scope).ToList();
            var index = all.FindIndex(c => string.Equals(c.Name, row.Name, StringComparison.OrdinalIgnoreCase));
            var last = all.Count - 1;
            var move = new MenuItem { Header = "Move" };
            move.Items.Add(Item("To Top", () => MoveCategory(row.Name, 0), index > 0));
            move.Items.Add(Item("Up", () => MoveCategory(row.Name, index - 1), index > 0));
            move.Items.Add(Item("Down", () => MoveCategory(row.Name, index + 2), index >= 0 && index < last));
            move.Items.Add(Item("To Bottom", () => MoveCategory(row.Name, last + 1), index >= 0 && index < last));
            menu.Items.Add(move);

            menu.Items.Add(new Separator());
            menu.Items.Add(Item($"Select All {row.Count} Mods", () => _memberList.SelectAll(), row.Count > 0));
            menu.Items.Add(Item(row.Builtin ? $"Unmark All {row.Count}" : $"Clear All {row.Count} Members",
                () => Assign(MembersOf(row.Name), row.Name, false), row.Count > 0));
            if (!row.Builtin)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Delete Category", () => _ = DeleteAsync(row.Name)));
            }
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Item("New Category", NewCategory));
        menu.ShowAt(_categoryList, true);
        e.Handled = true;
    }

    private static MenuItem Item(string header, Action onClick, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        mi.Click += (_, _) => onClick();
        return mi;
    }

    private async Task ImportAsync()
    {
        await ModManagementPage.ImportFromInstanceAsync(_scope, _mods, "Import Categories",
            "Pick the instance to copy categories from. Mods are matched across instances by their store id, so the same mod at a different version still lines up.",
            (text, _) => Say(text),
            () => { _selectedCategory = null; Edited(); _onReload?.Invoke(); });
    }
}
