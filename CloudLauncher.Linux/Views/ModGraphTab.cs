using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The Graph tab of Modpack Management, as lists: pick a mod and see what it needs and what needs it,
/// two levels out. The Windows launcher draws this as a canvas of linked boxes (ModGraphView); that
/// canvas is not ported. Click a mod in the lists to move to it, right-click for its options menu.
/// </summary>
public sealed class ModGraphTab : UserControl
{
    private IReadOnlyList<PackMod> _mods = Array.Empty<PackMod>();
    private ModGraph? _graph;
    private Func<Action?, ModOptionsContext>? _ctx;
    private Action? _onEdited;
    private PackMod? _selected;
    private bool _syncing;

    private readonly TextBox _search = new() { Watermark = "Search mods" };
    private readonly CheckBox _linkedOnly = new() { Content = "Only Linked", IsChecked = false };
    private readonly ListBox _modList = new();
    private readonly TextBlock _title = new() { Text = "Pick a mod" };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _needs = new();
    private readonly ListBox _neededBy = new();
    private readonly TextBlock _needsHeader = new();
    private readonly TextBlock _neededByHeader = new();

    public ModGraphTab()
    {
        Build();
    }

    /// <param name="showLines">Unused here (there are no lines to draw); kept so the page's call matches the Windows view.</param>
    public void Load(Guid packId, IReadOnlyList<PackMod> mods, Func<Action?, ModOptionsContext> ctx, Action onEdited, bool showLines)
    {
        _mods = mods;
        _ctx = ctx;
        _onEdited = onEdited;
        _graph = ModGraph.Build(mods);
        if (_selected is not null && !mods.Contains(_selected)) _selected = null;
        RefreshList();
        ShowSelected();
    }

    private static Control ModItem(PackMod mod)
    {
        var name = new TextBlock { Text = mod.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = mod.Enabled ? 1 : 0.5 };
        var note = new TextBlock { Text = mod.CategoriesLabel, IsVisible = !string.IsNullOrEmpty(mod.CategoriesLabel), TextTrimming = TextTrimming.CharacterEllipsis };
        note.Classes.Add("caption");
        return new StackPanel { Children = { name, note } };
    }

    private void Build()
    {
        _title.Classes.Add("h2");
        _summary.Classes.Add("muted");
        _needsHeader.Classes.Add("caption");
        _neededByHeader.Classes.Add("caption");
        var template = new FuncDataTemplate<PackMod>((m, _) => ModItem(m), true);
        _modList.ItemTemplate = template;
        _needs.ItemTemplate = template;
        _neededBy.ItemTemplate = template;

        _search.TextChanged += (_, _) => RefreshList();
        _linkedOnly.IsCheckedChanged += (_, _) => RefreshList();
        _modList.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            _selected = _modList.SelectedItem as PackMod;
            ShowSelected();
        };
        foreach (var list in new[] { _needs, _neededBy })
        {
            var l = list;
            l.SelectionChanged += (_, _) =>
            {
                if (l.SelectedItem is PackMod next) { _selected = next; SyncList(); ShowSelected(); }
            };
        }
        foreach (var list in new[] { _modList, _needs, _neededBy })
        {
            var l = list;
            l.ContextRequested += (_, e) =>
            {
                if (_ctx is null || (e.Source as Control)?.DataContext is not PackMod mod) return;
                ModOptionsMenu.Build(new[] { mod }, _ctx(() => { _graph = ModGraph.Build(_mods); RefreshList(); ShowSelected(); _onEdited?.Invoke(); })).ShowAt(l, true);
                e.Handled = true;
            };
        }

        var leftHead = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 6) };
        leftHead.Children.Add(_search);
        Grid.SetColumn(_linkedOnly, 1);
        _linkedOnly.Margin = new Thickness(8, 0, 0, 0);
        leftHead.Children.Add(_linkedOnly);
        var left = new DockPanel();
        DockPanel.SetDock(leftHead, Dock.Top);
        left.Children.Add(leftHead);
        left.Children.Add(Wrap(_modList));

        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,*"), Margin = new Thickness(12, 0, 0, 0) };
        right.Children.Add(_title);
        Grid.SetRow(_summary, 1);
        _summary.Margin = new Thickness(0, 2, 0, 10);
        right.Children.Add(_summary);
        var needsBox = new DockPanel();
        DockPanel.SetDock(_needsHeader, Dock.Top);
        _needsHeader.Margin = new Thickness(0, 0, 0, 4);
        needsBox.Children.Add(_needsHeader);
        needsBox.Children.Add(Wrap(_needs));
        Grid.SetRow(needsBox, 2);
        right.Children.Add(needsBox);
        _neededByHeader.Margin = new Thickness(0, 10, 0, 4);
        Grid.SetRow(_neededByHeader, 3);
        right.Children.Add(_neededByHeader);
        Grid.SetRow(_neededBy, 4);
        var neededWell = Wrap(_neededBy);
        Grid.SetRow(neededWell, 4);
        right.Children.Add(neededWell);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("320,*") };
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        Content = grid;
    }

    private static Border Wrap(Control child)
    {
        var well = new Border { Child = child };
        well.Classes.Add("well");
        return well;
    }

    private void RefreshList()
    {
        if (_graph is null) return;
        IEnumerable<PackMod> items = _mods;
        if (_linkedOnly.IsChecked == true)
            items = items.Where(m => _graph.DependenciesOf(m).Count > 0 || _graph.DependentsOf(m).Count > 0);
        var q = _search.Text?.Trim();
        if (!string.IsNullOrEmpty(q)) items = items.Where(m => m.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase));
        _syncing = true;
        _modList.ItemsSource = items.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        _modList.SelectedItem = _selected;
        _syncing = false;
    }

    private void SyncList()
    {
        _syncing = true;
        _modList.SelectedItem = _selected;
        _syncing = false;
    }

    private void ShowSelected()
    {
        if (_graph is null || _selected is null)
        {
            _title.Text = "Pick a mod";
            _summary.Text = _mods.Count == 0 ? "" : "Pick a mod on the left to see what it needs and what needs it.";
            _needs.ItemsSource = null;
            _neededBy.ItemsSource = null;
            _needsHeader.Text = "";
            _neededByHeader.Text = "";
            return;
        }
        var needs = _graph.DependenciesOf(_selected).OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        var by = _graph.DependentsOf(_selected).OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        var all = _graph.AllDependents(_selected);
        _title.Text = _selected.DisplayName;
        _summary.Text = _selected.Enabled ? "On" : "Off";
        if (all.Count > by.Count) _summary.Text += $"  ·  {all.Count} mods depend on it in all";
        _needsHeader.Text = $"Needs  ·  {needs.Count}";
        _neededByHeader.Text = $"Needed By  ·  {by.Count}";
        _needs.ItemsSource = needs;
        _neededBy.ItemsSource = by;
    }
}
