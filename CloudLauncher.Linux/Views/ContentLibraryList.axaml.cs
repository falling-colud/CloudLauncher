using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace CloudLauncher.Views;

/// <summary>
/// The library as a list of rows, laid out like the mods list: an icon tile, the name with its pills,
/// a meta line, a coverage column, and at the right edge a switch or a selection circle plus the "..."
/// menu button. The Windows launcher's ContentListView, shared by Resource packs and Shader packs; the
/// page owns <see cref="Rows"/> and everything kind-specific comes through <see cref="ContentLibraryHost"/>.
/// </summary>
public partial class ContentLibraryList : UserControl
{
    private ContentLibraryHost? _host;

    public ContentLibraryList()
    {
        InitializeComponent();
        RowList.ItemsSource = Rows;
        RowList.ItemTemplate = new FuncDataTemplate<ContentLibraryRow>((row, _) =>
            row is null ? new Border() : new RowView(row, this), supportsRecycling: false);
    }

    /// <summary>The rows on screen. Update in place (see <see cref="ContentLibraryUi.Sync"/>).</summary>
    public ObservableCollection<ContentLibraryRow> Rows { get; } = new();

    /// <summary>The row the user last clicked or acted on, for the keyboard shortcuts.</summary>
    public ContentLibraryRow? Focused { get; private set; }

    public void Configure(ContentLibraryHost host) => _host = host;

    private void ShowMenu(ContentLibraryRow row, bool full, Control anchor)
    {
        Focused = row;
        if (_host?.Menu?.Invoke(row, full) is { } menu && menu.Items.Count > 0) menu.ShowAt(anchor);
    }

    /// <summary>One row's controls. Subscribes to its row while on screen.</summary>
    private sealed class RowView : Border
    {
        // Styled as a plain Border, so the list's Border.libRow styles apply to it.
        protected override Type StyleKeyOverride => typeof(Border);

        private readonly ContentLibraryRow _row;
        private readonly ContentLibraryList _owner;
        private readonly TextBlock _initial = new() { FontSize = 12, FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
        private readonly TextBlock _name = new();
        private readonly StackPanel _pills = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        private readonly TextBlock _meta = new() { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0, 3, 0, 0) };
        private readonly TextBlock _coverage = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            Margin = new(0, 0, 12, 0) };
        private readonly ToggleSwitch _toggle = new() { OnContent = "", OffContent = "", VerticalAlignment = VerticalAlignment.Center };
        // Fluent draws the 20 px circle in a 32 px tall grid: a smaller box clips it into arcs.
        private readonly RadioButton _choice = new() { Width = 20, VerticalAlignment = VerticalAlignment.Center,
            Margin = new(17, 0, 0, 0), MinWidth = 0, Padding = new(0) };
        private readonly Button _more = new() { Content = "", Padding = new(0), Margin = new(8, 0, 0, 0) };

        public RowView(ContentLibraryRow row, ContentLibraryList owner)
        {
            _row = row;
            _owner = owner;
            Classes.Add("libRow");

            _initial.Classes.Add("muted");
            var tile = new Border
            {
                Width = 28, Height = 28, Margin = new(12, 10, 12, 10), VerticalAlignment = VerticalAlignment.Center,
                Child = new Grid { Children = { _initial, _image } }
            };
            tile.Classes.Add("tile");

            _name.Classes.Add("libName");
            _name.PointerReleased += OnNameReleased;
            _meta.Classes.Add("caption");
            ContentLibraryUi.Res(_meta, TextBlock.ForegroundProperty, "TextSecondaryBrush");
            ContentLibraryUi.Res(_coverage, TextBlock.ForegroundProperty, "TextSecondaryBrush");

            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _name, _pills } };
            var text = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(0, 8, 8, 8),
                Children = { top, _meta }
            };

            _toggle.Classes.Add("libToggle");
            _toggle.Click += OnToggleClick;
            _choice.Click += OnToggleClick;
            _more.Classes.Add("icon");
            _more.Classes.Add("ghost");
            _more.FontFamily = (FontFamily?)Application.Current?.FindResource("IconFont") ?? FontFamily.Default;
            _more.Click += (_, e) => { e.Handled = true; _owner.ShowMenu(_row, false, _more); };
            _more.PointerReleased += OnMoreReleased;
            ToolTip.SetTip(_more, "Quick Actions");

            var right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(0, 0, 12, 0),
                Children = { _toggle, _choice, _more }
            };

            var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto") };
            Grid.SetColumn(text, 1);
            Grid.SetColumn(_coverage, 2);
            Grid.SetColumn(right, 3);
            grid.Children.Add(tile);
            grid.Children.Add(text);
            grid.Children.Add(_coverage);
            grid.Children.Add(right);
            Child = grid;

            PointerReleased += OnRowReleased;
            AttachedToVisualTree += (_, _) => { _row.Changed += Refresh; Refresh(); };
            DetachedFromVisualTree += (_, _) => _row.Changed -= Refresh;
            Refresh();
        }

        private void OnRowReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Right)
            {
                e.Handled = true;
                _owner.ShowMenu(_row, true, this);
                return;
            }
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            // The switch and the "..." button handle their own clicks.
            for (var v = e.Source as Visual; v is not null && !ReferenceEquals(v, this); v = v.GetVisualParent())
                if (v is Button or ToggleSwitch or RadioButton) return;
            _owner.Focused = _row;
            if (_row.CanOpen) _owner._host?.Open?.Invoke(_row);
        }

        private void OnNameReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left || !_row.CanOpen) return;
            e.Handled = true;
            _owner.Focused = _row;
            _owner._host?.Open?.Invoke(_row);
        }

        private void OnMoreReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Right) return;
            e.Handled = true;
            _owner.ShowMenu(_row, true, _more);
        }

        private async void OnToggleClick(object? sender, RoutedEventArgs e)
        {
            e.Handled = true;
            _owner.Focused = _row;
            // The control is one-way: put it back to what the row says and let the page's write move it.
            _toggle.IsChecked = _row.ToggleOn;
            _choice.IsChecked = _row.ToggleOn;
            if (_owner._host?.Toggled is { } toggled) await toggled(_row, !_row.ToggleOn);
        }

        private void Refresh()
        {
            var s = _row.State;
            _initial.Text = _row.Initial;
            _image.Source = _row.Icon;
            _name.Text = s.DisplayName;
            _name.Classes.Set("canOpen", s.CanOpen);
            Classes.Set("isDefault", s.IsDefault);
            ToolTip.SetTip(this, new TextBlock { Text = s.Tooltip, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 });

            _meta.Text = s.MetaLine;
            _meta.IsVisible = s.MetaLine.Length > 0;
            _coverage.Text = s.CoverageLine;
            _coverage.IsVisible = s.CoverageLine.Length > 0;
            ToolTip.SetTip(_coverage, s.CoverageTip);

            var host = _owner._host;
            _toggle.IsVisible = host?.RowControl == ContentLibraryControl.Toggle;
            _choice.IsVisible = host?.RowControl == ContentLibraryControl.Choice;
            _toggle.IsChecked = s.ToggleOn;
            _choice.IsChecked = s.ToggleOn;
            _toggle.IsEnabled = _choice.IsEnabled = s.CanToggle;
            ToolTip.SetTip(_toggle, s.ToggleTip);
            ToolTip.SetTip(_choice, s.ToggleTip);

            // Pills in a fixed order: what it is to the launcher, then what is in the way, then the
            // advisory.
            _pills.Children.Clear();
            if (s.IsDefault) _pills.Children.Add(Pill("DEFAULT", "One of your defaults: every compatible instance gets it",
                solid: true));
            if (s.AlwaysOnLabel.Length > 0) _pills.Children.Add(Pill(s.AlwaysOnLabel, s.AlwaysOnTip, soft: true));
            if (s.HasOwnCopy) _pills.Children.Add(Pill("OWN COPY", s.OwnCopyTip, warning: true));
            if (s.FolderLabel.Length > 0) _pills.Children.Add(Pill(s.FolderLabel, s.FolderTip));
            if (s.IsLocalOnly) _pills.Children.Add(Pill("LOCAL", s.LocalTip));
            if (s.OffHere) _pills.Children.Add(Pill("OFF HERE", s.OffHereTip, faint: true));
            if (s.NeedsLoader) _pills.Children.Add(Pill(s.LoaderLabel, s.LoaderTip, warning: true));
            if (s.FormatLabel.Length > 0) _pills.Children.Add(Pill(s.FormatLabel, s.FormatTip));
        }

        private static Border Pill(string text, string tip, bool solid = false, bool soft = false,
                                   bool warning = false, bool faint = false)
        {
            var label = new TextBlock { Text = text };
            var pill = new Border { Child = label };
            pill.Classes.Add("pill");
            if (solid)
            {
                ContentLibraryUi.Res(pill, Border.BackgroundProperty, "AccentBrush");
                ContentLibraryUi.Res(label, TextBlock.ForegroundProperty, "TextOnAccentBrush");
            }
            else if (soft) ContentLibraryUi.Res(label, TextBlock.ForegroundProperty, "TextPrimaryBrush");
            else if (warning) ContentLibraryUi.Res(label, TextBlock.ForegroundProperty, "WarningBrush");
            else if (faint) ContentLibraryUi.Res(label, TextBlock.ForegroundProperty, "TextTertiaryBrush");
            if (tip.Length > 0) ToolTip.SetTip(pill, tip);
            return pill;
        }
    }
}
