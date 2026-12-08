using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// The Graph tab of Modpack Management and of the Mods hub (the Windows launcher's ModGraphView): the
/// toolbar (layout, dependency lines, collapse all, find, zoom) over the <see cref="ModGraphCanvas"/>.
/// Scroll to zoom, drag the background to pan, right-click a mod for its options menu.
/// </summary>
public sealed class ModGraphTab : UserControl
{
    private readonly ModGraphCanvas _canvas = new();
    private readonly ComboBox _cluster = new() { Width = 190 };
    private readonly CheckBox _lines = new() { Content = "Dependency Lines", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    private readonly Button _collapseAll = new() { Content = "Collapse All", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    private readonly TextBox _find = new() { Watermark = "Find a mod...", Width = 200, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _findClear = new() { Content = "\uE711", IsVisible = false };
    private readonly TextBlock _hint = new() { Text = "Scroll to zoom · drag background to pan", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private bool _suppress;
    private Guid _packId;

    // The box lists the modes in reading order (categories, layers, circles, free), which differs from
    // ModClusterMode's declaration order, so the mapping is spelled out both ways.
    private static readonly ModClusterMode[] Modes =
    [
        ModClusterMode.Category, ModClusterMode.Dependencies, ModClusterMode.Circles, ModClusterMode.CustomTree
    ];

    public ModGraphTab()
    {
        Build();
        _canvas.StatusChanged += text => _status.Text = text;
        _canvas.HintChanged += text => _hint.Text = text;
        _canvas.ToolbarStateChanged += RefreshCollapseButton;
        _canvas.ModeRequested += mode => _cluster.SelectedIndex = Array.IndexOf(Modes, mode);
        _canvas.LinesRequested += on => _lines.IsChecked = on;
    }

    /// <param name="showLines">Not used: like the Windows view, the lines follow this launcher's own setting
    /// (Settings.GraphShowDependencyLines); the call keeps the page's signature.</param>
    public void Load(Guid packId, IReadOnlyList<PackMod> mods, Func<Action?, ModOptionsContext> ctx, Action onEdited, bool showLines)
    {
        _packId = packId;
        RestoreToolbarState();
        _canvas.Load(packId, mods, ctx, onEdited, refit: false);
    }

    /// <summary>Puts the toolbar back the way this launcher last left it, falling back to the pack's own
    /// default. The pack's settings sync to collaborators, so they are only defaults;
    /// <see cref="AppSettings.GraphShowDependencyLines"/> and <see cref="AppSettings.GraphClusterMode"/>
    /// hold this launcher's view.</summary>
    private void RestoreToolbarState()
    {
        var adv = App.State.ModMetadata.Advanced(_packId);
        var settings = App.State.Settings;
        var mode = Enum.TryParse<ModClusterMode>(settings.GraphClusterMode, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : adv.DefaultClusterMode;
        _suppress = true;
        try
        {
            _lines.IsChecked = settings.GraphShowDependencyLines;
            _cluster.SelectedIndex = Math.Max(0, Array.IndexOf(Modes, mode));
            _canvas.Configure(mode, settings.GraphShowDependencyLines);
        }
        finally { _suppress = false; }
    }

    private void Build()
    {
        foreach (var (text, tip) in new[]
                 {
                     ("Categories", (string?)null),
                     ("Dependencies", "Layered rows: the mods everything needs on top, what needs them below"),
                     ("Dependency Circles", "Each dependency in the middle of a circle of the mods that need it"),
                     ("Custom Layout", null)
                 })
        {
            var item = new ComboBoxItem { Content = text };
            if (tip is not null) ToolTip.SetTip(item, tip);
            _cluster.Items.Add(item);
        }
        _cluster.SelectedIndex = 0;
        _cluster.SelectionChanged += (_, _) =>
        {
            if (_suppress || _cluster.SelectedIndex < 0) return;
            var mode = Modes[_cluster.SelectedIndex];
            // A launcher setting rather than the pack's; see RestoreToolbarState.
            App.State.Settings.GraphClusterMode = mode.ToString();
            App.State.Settings.Save();
            _canvas.Mode = mode;
        };

        _lines.IsCheckedChanged += (_, _) =>
        {
            var on = _lines.IsChecked == true;
            _canvas.ShowLines = on;
            if (_suppress) return;
            App.State.Settings.GraphShowDependencyLines = on;
            App.State.Settings.Save();
        };

        _collapseAll.Classes.Add("ghost");
        ToolTip.SetTip(_collapseAll, "Fold every category down to its header - or open them all again");
        _collapseAll.Click += (_, _) => _canvas.CollapseAll();

        _findClear.Classes.Add("icon");
        _findClear.Classes.Add("ghost");
        ToolTip.SetTip(_findClear, "Clear (Esc)");
        _findClear.Click += (_, _) => { _find.Text = ""; _find.Focus(); };
        var glyph = new TextBlock { Text = "\uE721", FontSize = 12, Margin = new Thickness(10, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        glyph.Classes.Add("icon");
        _find.InnerLeftContent = glyph;
        _find.InnerRightContent = _findClear;
        ToolTip.SetTip(_find, "Dim every node except the mods whose name matches");
        _find.TextChanged += (_, _) =>
        {
            var text = _find.Text ?? "";
            _findClear.IsVisible = text.Trim().Length > 0;
            _canvas.SetFind(text);
        };
        _find.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape || string.IsNullOrEmpty(_find.Text)) return;
            _find.Text = "";
            e.Handled = true;
        };

        _hint.Classes.Add("caption");
        _status.Classes.Add("caption");

        // Two columns, so the left group can't run under the count and zoom buttons on a narrow window.
        // The hint is the fill, so it trims first.
        var left = new DockPanel { LastChildFill = true };
        var caption = new TextBlock { Text = "Cluster By", Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        caption.Classes.Add("caption");
        foreach (Control c in new Control[] { caption, _cluster, _lines, _collapseAll, _find })
        {
            DockPanel.SetDock(c, Dock.Left);
            left.Children.Add(c);
        }
        left.Children.Add(_hint);

        var zoomOut = ZoomButton("−", "Zoom out", () => _canvas.ZoomAtCenter(1 / 1.2));
        var zoomIn = ZoomButton("+", "Zoom in", () => _canvas.ZoomAtCenter(1.2));
        var fit = new Button { Content = "Fit", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        fit.Classes.Add("ghost");
        ToolTip.SetTip(fit, "Fit graph to view");
        fit.Click += (_, _) => _canvas.Fit();
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _status, zoomOut, zoomIn, fit } };

        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(left);
        Grid.SetColumn(right, 1);
        bar.Children.Add(right);

        var well = new Border { Child = _canvas, ClipToBounds = true };
        well.Classes.Add("well");
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(well);
        Content = root;
    }

    private static Button ZoomButton(string text, string tip, Action click)
    {
        var button = new Button { Content = text, MinWidth = 32, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        button.Classes.Add("ghost");
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Keeps the Collapse all button in step with the mode and with what is folded.</summary>
    private void RefreshCollapseButton()
    {
        _collapseAll.IsVisible = _canvas.CanCollapseAll;
        if (_canvas.CanCollapseAll) _collapseAll.Content = _canvas.CollapseAllLabel;
    }
}
