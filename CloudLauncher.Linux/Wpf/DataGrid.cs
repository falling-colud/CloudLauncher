// WPF's DataGrid, the part of it the launcher uses: text, check box, combo box and template columns, star/auto/fixed widths,
// column sorting and resizing, full-row selection, editing in the cell. It is a list whose rows hold one cell per column, so
// selection, keyboard and virtualization are Avalonia's list box.
using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using CloudLauncher.Wpf;

namespace System.Windows.Controls
{
    public enum DataGridLengthUnitType { Auto, Pixel, SizeToCells, SizeToHeader, Star }
    public enum DataGridEditingUnit { Cell, Row }
    public enum DataGridEditAction { Cancel, Commit }
    public enum DataGridHeadersVisibility { None, Column, Row, All }
    public enum DataGridGridLinesVisibility { All, Horizontal, None, Vertical }
    public enum DataGridSelectionMode { Single, Extended }

    [TypeConverter(typeof(DataGridLengthConverter))]
    public readonly record struct DataGridLength(double Value, DataGridLengthUnitType UnitType, double DesiredValue, double DisplayValue)
    {
        public DataGridLength(double value, DataGridLengthUnitType type)
            : this(value, type, type == DataGridLengthUnitType.Pixel ? value : double.NaN, type == DataGridLengthUnitType.Pixel ? value : double.NaN) { }
        public DataGridLength(double pixels) : this(pixels, DataGridLengthUnitType.Pixel) { }
        public bool IsStar => UnitType == DataGridLengthUnitType.Star;
        public bool IsAbsolute => UnitType == DataGridLengthUnitType.Pixel;
        public bool IsAuto => UnitType == DataGridLengthUnitType.Auto;
        public bool IsSizeToCells => UnitType == DataGridLengthUnitType.SizeToCells;
        public bool IsSizeToHeader => UnitType == DataGridLengthUnitType.SizeToHeader;
        public static DataGridLength Auto => new(1, DataGridLengthUnitType.Auto);
        public static implicit operator DataGridLength(double pixels) => new(pixels);

        public static DataGridLength Parse(string s) => s.Trim() switch
        {
            "Auto" => Auto,
            "SizeToCells" => new(1, DataGridLengthUnitType.SizeToCells),
            "SizeToHeader" => new(1, DataGridLengthUnitType.SizeToHeader),
            "*" => new(1, DataGridLengthUnitType.Star),
            [.. var n, '*'] => new(double.Parse(n, CultureInfo.InvariantCulture), DataGridLengthUnitType.Star),
            var n => new(double.Parse(n, CultureInfo.InvariantCulture))
        };
    }

    public sealed class DataGridLengthConverter : TypeConverter
    {
        public override bool CanConvertFrom(ITypeDescriptorContext? c, Type t) => t == typeof(string);
        public override object ConvertFrom(ITypeDescriptorContext? c, CultureInfo? culture, object value) => DataGridLength.Parse((string)value);
    }

    public class DataGridColumnEventArgs(DataGridColumn column) : EventArgs { public DataGridColumn Column { get; } = column; }
    public class DataGridSortingEventArgs(DataGridColumn column) : DataGridColumnEventArgs(column) { public bool Handled { get; set; } }
    public class DataGridCellEditEndingEventArgs(DataGridColumn column, DataGridRow row, Control editor, DataGridEditAction action) : EventArgs
    {
        public DataGridColumn Column { get; } = column;
        public DataGridRow Row { get; } = row;
        public Control EditingElement { get; } = editor;
        public DataGridEditAction EditAction { get; } = action;
        public bool Cancel { get; set; }
    }

    // ── columns ──────────────────────────────────────────────────────────────

    public abstract class DataGridColumn : StyledElement
    {
        public static readonly StyledProperty<object?> HeaderProperty = AvaloniaProperty.Register<DataGridColumn, object?>(nameof(Header));
        public static readonly StyledProperty<DataGridLength> WidthProperty = AvaloniaProperty.Register<DataGridColumn, DataGridLength>(nameof(Width), DataGridLength.Auto);
        public static readonly StyledProperty<double> MinWidthProperty = AvaloniaProperty.Register<DataGridColumn, double>(nameof(MinWidth), 20);
        public static readonly StyledProperty<double> MaxWidthProperty = AvaloniaProperty.Register<DataGridColumn, double>(nameof(MaxWidth), double.PositiveInfinity);
        public static readonly StyledProperty<Visibility> VisibilityProperty = AvaloniaProperty.Register<DataGridColumn, Visibility>(nameof(Visibility));
        public static readonly StyledProperty<ListSortDirection?> SortDirectionProperty = AvaloniaProperty.Register<DataGridColumn, ListSortDirection?>(nameof(SortDirection));

        public object? Header { get => GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
        public DataGridLength Width { get => GetValue(WidthProperty); set => SetValue(WidthProperty, value); }
        public double MinWidth { get => GetValue(MinWidthProperty); set => SetValue(MinWidthProperty, value); }
        public double MaxWidth { get => GetValue(MaxWidthProperty); set => SetValue(MaxWidthProperty, value); }
        public Visibility Visibility { get => GetValue(VisibilityProperty); set => SetValue(VisibilityProperty, value); }
        public ListSortDirection? SortDirection { get => GetValue(SortDirectionProperty); set => SetValue(SortDirectionProperty, value); }
        public bool CanUserSort { get; set; } = true;
        public bool CanUserResize { get; set; } = true;
        public bool CanUserReorder { get; set; } = true;
        public bool IsReadOnly { get; set; }
        public string? SortMemberPath { get; set; }
        public ControlTheme? HeaderTheme { get; set; }
        public ControlTheme? CellTheme { get; set; }
        public double ActualWidth => DataGrid.Fit(double.IsNaN(Width.DisplayValue) ? 0 : Width.DisplayValue, this);
        internal DataGrid? Grid;
        internal bool Shown => Visibility == Visibility.Visible;

        internal abstract Control Build(object item);
        internal virtual Control? BuildEditor(object item) => null;
        internal virtual string? SortPath => SortMemberPath;

        // ── the width as the table sets it (DataGridWidths.cs) ──

        private bool _own;

        internal void Set(DataGridLength width)
        {
            var was = _own;
            _own = true;
            try { Width = width; } finally { _own = was; }
        }

        internal void Has(double width) => Set(Width with { DisplayValue = width });

        internal void Star(double has, double wants, double parts)
        {
            var w = Width;
            if (w.DisplayValue != has || w.DesiredValue != wants || w.Value != parts) Set(new(parts, w.UnitType, wants, has));
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (Grid is not { } grid) return;
            if (change.Property == SortDirectionProperty) grid.SortShown();
            else if (change.Property == VisibilityProperty) { grid.ColumnsChanged(); grid.AskWidths(); }
            else if (change.Property == HeaderProperty) grid.HeadersChanged();
            else if (change.Property == WidthProperty)
            {
                grid.WidthsMoved();
                if (_own || !Shown) return;
                _own = true;
                try
                {
                    if (!Width.IsStar && !Width.IsAbsolute) Has(DataGrid.Fit(Width.DesiredValue, this));
                    grid.WidthGiven(this, change.GetOldValue<DataGridLength>());
                }
                finally { _own = false; }
            }
            else if (change.Property == MinWidthProperty || change.Property == MaxWidthProperty) grid.AskWidths();
        }
    }

    public abstract class DataGridBoundColumn : DataGridColumn
    {
        [AssignBinding] public BindingBase? Binding { get; set; }
        public ControlTheme? ElementTheme { get; set; }
        public ControlTheme? EditingElementTheme { get; set; }
        internal override string? SortPath => SortMemberPath ?? (Binding as Binding)?.Path;
    }

    public class DataGridTextColumn : DataGridBoundColumn
    {
        /// <summary>What a text cell looks like without a style of its own.</summary>
        public static ControlTheme DefaultElementStyle { get; } = new(typeof(Avalonia.Controls.TextBlock)) { Setters = { new Setter(Layoutable.MarginProperty, new Thickness(2, 0)) } };

        internal override Control Build(object item)
        {
            var text = new TextBlock { Theme = ElementTheme ?? DefaultElementStyle };
            if (Binding is { } b) text.Bind(TextBlock.TextProperty, b);
            return text;
        }

        internal override Control? BuildEditor(object item)
        {
            var box = new TextBox { Padding = new Thickness(2, 0), MinHeight = 0, VerticalAlignment = VerticalAlignment.Center };
            if (EditingElementTheme is { } theme) box.Theme = theme;
            if (Binding is Binding b) box.Bind(TextBox.TextProperty, new Binding(b.Path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit, Converter = b.Converter });
            return box;
        }
    }

    public class DataGridCheckBoxColumn : DataGridBoundColumn
    {
        internal override Control Build(object item)
        {
            var box = new CheckBox { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MinHeight = 0, Padding = default };
            if (ElementTheme is { } theme) box.Theme = theme;
            else box.Bind(StyledElement.ThemeProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("System.CheckBox"));
            if (Binding is Binding b) box.Bind(ToggleButton.IsCheckedProperty, new Binding(b.Path) { Mode = b.Mode is BindingMode.Default ? BindingMode.TwoWay : b.Mode, Converter = b.Converter });
            box.IsHitTestVisible = !IsReadOnly && Grid?.IsReadOnly != true;
            return box;
        }
    }

    public class DataGridComboBoxColumn : DataGridColumn
    {
        [AssignBinding] public BindingBase? SelectedValueBinding { get; set; }
        [AssignBinding] public BindingBase? SelectedItemBinding { get; set; }
        [AssignBinding] public BindingBase? TextBinding { get; set; }
        public IEnumerable? ItemsSource { get; set; }
        public string? DisplayMemberPath { get; set; }
        public string? SelectedValuePath { get; set; }
        internal override string? SortPath => SortMemberPath ?? ((SelectedValueBinding ?? SelectedItemBinding) as Binding)?.Path;

        internal override Control Build(object item)
        {
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(1) };
            if ((SelectedValueBinding ?? SelectedItemBinding ?? TextBinding) is { } b) text.Bind(TextBlock.TextProperty, b);
            return text;
        }

        internal override Control? BuildEditor(object item)
        {
            var box = new ComboBox { ItemsSource = ItemsSource, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 0 };
            if ((SelectedValueBinding ?? SelectedItemBinding) is Binding b) box.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(b.Path) { Mode = BindingMode.TwoWay });
            return box;
        }
    }

    public class DataGridTemplateColumn : DataGridColumn
    {
        [Avalonia.Metadata.InheritDataTypeFromItems(nameof(DataGrid.ItemsSource), AncestorType = typeof(DataGrid))]
        public IDataTemplate? CellTemplate { get; set; }
        public IDataTemplate? CellEditingTemplate { get; set; }
        internal override Control Build(object item) => CellTemplate?.Build(item) ?? new Control();
        internal override Control? BuildEditor(object item) => CellEditingTemplate?.Build(item);
    }

    // ── the grid ─────────────────────────────────────────────────────────────

    public partial class DataGrid : ListBox
    {
        public static readonly StyledProperty<bool> IsReadOnlyProperty = AvaloniaProperty.Register<DataGrid, bool>(nameof(IsReadOnly));
        public static readonly StyledProperty<DataGridHeadersVisibility> HeadersVisibilityProperty = AvaloniaProperty.Register<DataGrid, DataGridHeadersVisibility>(nameof(HeadersVisibility), DataGridHeadersVisibility.All);
        public static readonly StyledProperty<DataGridGridLinesVisibility> GridLinesVisibilityProperty = AvaloniaProperty.Register<DataGrid, DataGridGridLinesVisibility>(nameof(GridLinesVisibility));
        public static readonly StyledProperty<IBrush?> HorizontalGridLinesBrushProperty = AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(HorizontalGridLinesBrush));
        public static readonly StyledProperty<IBrush?> VerticalGridLinesBrushProperty = AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(VerticalGridLinesBrush));
        public static readonly StyledProperty<IBrush?> RowBackgroundProperty = AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(RowBackground));
        public static readonly StyledProperty<IBrush?> AlternatingRowBackgroundProperty = AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(AlternatingRowBackground));
        public static readonly StyledProperty<double> RowHeightProperty = AvaloniaProperty.Register<DataGrid, double>(nameof(RowHeight), double.NaN);
        public static readonly StyledProperty<double> ColumnHeaderHeightProperty = AvaloniaProperty.Register<DataGrid, double>(nameof(ColumnHeaderHeight), double.NaN);
        public static readonly StyledProperty<ControlTheme?> RowThemeProperty = AvaloniaProperty.Register<DataGrid, ControlTheme?>(nameof(RowTheme));
        public static readonly StyledProperty<ControlTheme?> CellThemeProperty = AvaloniaProperty.Register<DataGrid, ControlTheme?>(nameof(CellTheme));
        public static readonly StyledProperty<ControlTheme?> ColumnHeaderThemeProperty = AvaloniaProperty.Register<DataGrid, ControlTheme?>(nameof(ColumnHeaderTheme));

        public bool IsReadOnly { get => GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }
        public DataGridHeadersVisibility HeadersVisibility { get => GetValue(HeadersVisibilityProperty); set => SetValue(HeadersVisibilityProperty, value); }
        public DataGridGridLinesVisibility GridLinesVisibility { get => GetValue(GridLinesVisibilityProperty); set => SetValue(GridLinesVisibilityProperty, value); }
        public IBrush? HorizontalGridLinesBrush { get => GetValue(HorizontalGridLinesBrushProperty); set => SetValue(HorizontalGridLinesBrushProperty, value); }
        public IBrush? VerticalGridLinesBrush { get => GetValue(VerticalGridLinesBrushProperty); set => SetValue(VerticalGridLinesBrushProperty, value); }
        public IBrush? RowBackground { get => GetValue(RowBackgroundProperty); set => SetValue(RowBackgroundProperty, value); }
        public IBrush? AlternatingRowBackground { get => GetValue(AlternatingRowBackgroundProperty); set => SetValue(AlternatingRowBackgroundProperty, value); }
        public double RowHeight { get => GetValue(RowHeightProperty); set => SetValue(RowHeightProperty, value); }
        public double ColumnHeaderHeight { get => GetValue(ColumnHeaderHeightProperty); set => SetValue(ColumnHeaderHeightProperty, value); }
        public ControlTheme? RowTheme { get => GetValue(RowThemeProperty); set => SetValue(RowThemeProperty, value); }
        public ControlTheme? CellTheme { get => GetValue(CellThemeProperty); set => SetValue(CellThemeProperty, value); }
        public ControlTheme? ColumnHeaderTheme { get => GetValue(ColumnHeaderThemeProperty); set => SetValue(ColumnHeaderThemeProperty, value); }

        public bool AutoGenerateColumns { get; set; } = true;
        public bool CanUserAddRows { get; set; }
        public bool CanUserDeleteRows { get; set; }
        public bool CanUserSortColumns { get; set; } = true;
        public bool CanUserResizeColumns { get; set; } = true;
        public bool CanUserReorderColumns { get; set; } = true;
        public bool CanUserResizeRows { get; set; }
        public double RowHeaderWidth { get; set; } = double.NaN;
        public string? SelectionUnit { get; set; }
        public ObservableCollection<DataGridColumn> Columns { get; } = [];

        public event EventHandler<DataGridSortingEventArgs>? Sorting;
        public event EventHandler<DataGridCellEditEndingEventArgs>? CellEditEnding;

        protected override Type StyleKeyOverride => typeof(DataGrid);
        private Panel? _headerRow;
        private DataGridCellsPanel? _headers;
        private ScrollViewer? _scroll;
        private DataGridCell? _editing;

        public DataGrid()
        {
            // WPF selects several rows with Ctrl and Shift unless told otherwise.
            SelectionMode = SelectionMode.Multiple;
            AskWidths();
            Columns.CollectionChanged += (_, e) => { ColumnsChanged(); if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Move) AskWidths(); };
            AddHandler(PointerPressedEvent, OnCellPressed, RoutingStrategies.Tunnel);
            AddHandler(KeyDownEvent, OnGridKey, RoutingStrategies.Tunnel);
        }

        protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new DataGridRow();
        protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) { recycleKey = DefaultRecycleKey; return item is not DataGridRow; }
        protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
        {
            var row = (DataGridRow)container;
            row.DataContext = item;
            row.Theme = RowTheme ?? ItemContainerTheme;
            row.Show(this, item!);
        }
        protected override void ClearContainerForItemOverride(Control container) { base.ClearContainerForItemOverride(container); ((DataGridRow)container).ClearValue(DataContextProperty); }
        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);
            _headerRow = e.NameScope.Find<Panel>("PART_Headers");
            _scroll = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
            if (_scroll is { } scroll)
            {
                scroll.ScrollChanged += (_, _) => { if (_headers is { } h) h.RenderTransform = new TranslateTransform(-scroll.Offset.X, 0); };
                scroll.PropertyChanged += (_, e) =>
                {
                    if (e.Property != ScrollViewer.ViewportProperty && e.Property != BoundsProperty) return;
                    // The titles end where the bar at the side begins, and the columns make room for it.
                    if (_headerRow is { } row) row.Margin = new Thickness(0, 0, Math.Max(0, scroll.Bounds.Width - scroll.Viewport.Width), 0);
                    if (e.Property == ScrollViewer.ViewportProperty) RoomChanged(e.GetOldValue<Size>().Width, e.GetNewValue<Size>().Width);
                };
            }
            HeadersChanged();
        }

        internal IEnumerable<DataGridRow> Rows => GetRealizedContainers().OfType<DataGridRow>();

        internal void ColumnsChanged()
        {
            foreach (var c in Columns) c.Grid = this;
            HeadersChanged();
            foreach (var row in Rows) row.Show(this, row.DataContext!);
        }

        internal void HeadersChanged()
        {
            if (_headerRow is not { } row) return;
            row.Children.Clear();
            row.IsVisible = HeadersVisibility is DataGridHeadersVisibility.Column or DataGridHeadersVisibility.All;
            // An empty title behind the others, for the room right of the last column.
            var filler = new DataGridColumnHeader { IsHitTestVisible = false };
            if (ColumnHeaderTheme is { } plain) filler.Theme = plain;
            row.Children.Add(filler);
            var shown = Columns.Where(c => c.Shown).ToList();
            _headers = new DataGridCellsPanel(this, shown, true) { HorizontalAlignment = HorizontalAlignment.Left };
            if (_scroll is { Offset.X: > 0 } moved) _headers.RenderTransform = new TranslateTransform(-moved.Offset.X, 0);
            foreach (var column in shown)
            {
                var header = new DataGridColumnHeader { Column = column, Content = column.Header };
                if ((column.HeaderTheme ?? ColumnHeaderTheme) is { } theme) header.Theme = theme;
                header.ShowSort();
                _headers.Children.Add(header);
            }
            row.Children.Add(_headers);
        }

        internal void SortShown() { if (_headers is { } h) foreach (var header in h.Children.OfType<DataGridColumnHeader>()) header.ShowSort(); }

        /// <summary>The title left of this one.</summary>
        internal DataGridColumnHeader? Before(DataGridColumnHeader header) =>
            _headers is { } h && h.Children.IndexOf(header) is > 0 and var i ? h.Children[i - 1] as DataGridColumnHeader : null;

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            // Other rows: the columns that fit their content forget what they had seen.
            if (change.Property == ItemsSourceProperty) AskWidths(true);
        }

        // ── sorting ──

        internal void SortBy(DataGridColumn column)
        {
            if (CanUserSortColumns && column.CanUserSort) OnSorting(new DataGridSortingEventArgs(column));
        }

        protected virtual void OnSorting(DataGridSortingEventArgs args)
        {
            var column = args.Column;
            Sorting?.Invoke(this, args);
            if (args.Handled || column.SortPath is not { Length: > 0 } path) return;
            var down = column.SortDirection == ListSortDirection.Ascending;
            foreach (var other in Columns) other.SortDirection = null;
            column.SortDirection = down ? ListSortDirection.Descending : ListSortDirection.Ascending;
            if (this.WpfItemsSource is not IList list) return;
            var view = (System.Windows.Data.ListCollectionView)System.Windows.Data.CollectionViewSource.GetDefaultView(list);
            view.CustomSort = new ByPath(path, down);
            if (!ReferenceEquals(ItemsSource, view)) ItemsSource = view;
        }

        private sealed class ByPath(string path, bool down) : IComparer
        {
            private readonly string[] _parts = path.Split('.');
            private object? Of(object? o) { foreach (var p in _parts) o = o?.GetType().GetProperty(p)?.GetValue(o); return o; }
            public int Compare(object? x, object? y)
            {
                object? a = Of(x), b = Of(y);
                var c = a is string s && b is string t ? string.Compare(s, t, StringComparison.CurrentCulture) : Comparer.Default.Compare(a, b);
                return down ? -c : c;
            }
        }

        // ── editing ──

        private void OnCellPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.Source is not Visual v) return;
            var cell = v.Up().OfType<DataGridCell>().FirstOrDefault();
            if (_editing is { } editing && cell != editing) CommitEdit(DataGridEditingUnit.Row, true);
            if (e.ClickCount == 2 && cell is not null && _editing != cell) { if (Edit(cell)) e.Handled = true; }
            else if (e.ClickCount == 1 && cell is { Column: DataGridComboBoxColumn } && cell.Row is { IsSelected: true } && _editing != cell && Edit(cell)) e.Handled = true;
        }

        private void OnGridKey(object? sender, KeyEventArgs e)
        {
            if (_editing is not null)
            {
                if (e.Key is Key.Enter or Key.Tab) { CommitEdit(DataGridEditingUnit.Row, true); e.Handled = e.Key == Key.Enter; }
                else if (e.Key == Key.Escape) { Finish(DataGridEditAction.Cancel); e.Handled = true; }
            }
            else if (e.Key == Key.F2 && SelectedItem is { } item && ContainerFromItem(item) is DataGridRow row
                     && row.Cells?.Children.OfType<DataGridCell>().FirstOrDefault(c => Editable(c) && c.Column is DataGridTextColumn) is { } first && Edit(first)) e.Handled = true;
        }

        private bool Editable(DataGridCell cell) => !IsReadOnly && cell.Column is { IsReadOnly: false };

        private bool Edit(DataGridCell cell)
        {
            if (!Editable(cell) || cell.Column!.BuildEditor(cell.DataContext!) is not { } editor) return false;
            _editing = cell;
            cell.Content = editor;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                editor.Focus();
                (editor as TextBox)?.SelectAll();
                if (editor is ComboBox box) box.IsDropDownOpen = true;
            }, Avalonia.Threading.DispatcherPriority.Loaded);
            if (editor is ComboBox combo) combo.DropDownClosed += (_, _) => { if (_editing == cell) CommitEdit(DataGridEditingUnit.Row, true); };
            else editor.LostFocus += (_, _) => { if (_editing == cell) CommitEdit(DataGridEditingUnit.Row, true); };
            return true;
        }

        public bool CommitEdit() => CommitEdit(DataGridEditingUnit.Row, true);
        public bool CommitEdit(DataGridEditingUnit editingUnit, bool exitEditingMode) { Finish(DataGridEditAction.Commit); return true; }
        public bool CancelEdit() { Finish(DataGridEditAction.Cancel); return true; }

        private void Finish(DataGridEditAction action)
        {
            if (_editing is not { } cell || cell.Content is not Control editor || cell.Row is not { } row) return;
            var args = new DataGridCellEditEndingEventArgs(cell.Column!, row, editor, action);
            CellEditEnding?.Invoke(this, args);
            if (args.Cancel) return;
            _editing = null;
            if (action == DataGridEditAction.Commit && editor is TextBox box) BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
            cell.Content = cell.Column!.Build(cell.DataContext!);
        }
    }

    public class DataGridRow : ListBoxItem
    {
        protected override Type StyleKeyOverride => typeof(DataGridRow);
        internal DataGridCellsPanel? Cells { get; private set; }
        public object? Item => DataContext;
        private DataGrid? _grid;

        /// <remarks>The grid's own row colours stay unused: WPF lets a row's style go before them, and the launcher's rows have one.</remarks>
        internal void Show(DataGrid grid, object item)
        {
            _grid = grid;
            if (!double.IsNaN(grid.RowHeight)) Height = grid.RowHeight;
            var shown = grid.Columns.Where(c => c.Shown).ToList();
            // A recycled row keeps its cells: their bindings follow the new item.
            if (Cells is null || !Cells.Columns.SequenceEqual(shown))
            {
                Cells = new DataGridCellsPanel(grid, shown, false);
                foreach (var column in shown)
                {
                    var cell = new DataGridCell { Column = column, Row = this, Content = column.Build(item) };
                    if ((column.CellTheme ?? grid.CellTheme) is { } theme) cell.Theme = theme;
                    Cells.Children.Add(cell);
                }
            }
            // Putting a row aside empties it.
            Content = Cells;
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (_grid is null || _grid.GridLinesVisibility is not (DataGridGridLinesVisibility.All or DataGridGridLinesVisibility.Horizontal)) return;
            if (_grid.HorizontalGridLinesBrush is { } brush) context.FillRectangle(brush, new Rect(0, Bounds.Height - 1, Bounds.Width, 1));
        }
    }

    public class DataGridCell : ContentControl
    {
        public static readonly StyledProperty<bool> IsSelectedProperty = AvaloniaProperty.Register<DataGridCell, bool>(nameof(IsSelected));
        public bool IsSelected { get => GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }
        public DataGridColumn? Column { get; internal set; }
        public DataGridRow? Row { get; internal set; }
        protected override Type StyleKeyOverride => typeof(DataGridCell);
    }

    /// <summary>A column's title: a click sorts by it, its right edge resizes the column, dragging it moves the column.</summary>
    [Avalonia.Controls.Metadata.PseudoClasses(":ascending", ":descending")]
    public class DataGridColumnHeader : Button
    {
        public DataGridColumn? Column { get; internal set; }
        protected override Type StyleKeyOverride => typeof(DataGridColumnHeader);
        /// <summary>The column whose edge is being dragged, by its title, and how far from that edge it was taken.</summary>
        private DataGridColumnHeader? _edge;
        private double _held;
        /// <summary>Where the title was taken (in the titles' area), and whether it is on its way.</summary>
        private double? _taken;
        private bool _carried;

        internal void ShowSort()
        {
            PseudoClasses.Set(":ascending", Column?.SortDirection == ListSortDirection.Ascending);
            PseudoClasses.Set(":descending", Column?.SortDirection == ListSortDirection.Descending);
        }

        /// <summary>The title whose right edge is under the pointer: this one's own, or that of the one before it at the left end.</summary>
        private DataGridColumnHeader? Edge(Point p)
        {
            if (Column?.Grid is not { CanUserResizeColumns: true } grid) return null;
            var title = p.X >= Bounds.Width - 8 ? this : p.X < 8 ? grid.Before(this) : null;
            return title is { Column.CanUserResize: true } ? title : null;
        }

        protected override void OnClick() { base.OnClick(); Column?.Grid?.SortBy(Column); }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (Edge(e.GetPosition(this)) is { } title && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                if (e.ClickCount == 2) { title.Column!.Width = DataGridLength.Auto; return; }
                (_edge, _held) = (title, e.GetPosition(title).X - title.Bounds.Width);
                e.Pointer.Capture(this);
                return;
            }
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && Column is { CanUserReorder: true, Grid: { CanUserReorderColumns: true, Titles: { } titles } })
                (_taken, _held) = (e.GetPosition(titles).X, e.GetPosition(this).X);
            base.OnPointerPressed(e);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (_edge is { Column: { } column } title) { column.Grid?.Resize(column, e.GetPosition(title).X - title.Bounds.Width - _held, false); return; }
            if (_taken is { } taken && Column?.Grid is { Titles: { } titles } grid)
            {
                var at = e.GetPosition(titles);
                if (_carried) grid.Carry(this, at, _held);
                else if (Math.Abs(at.X - taken) > SystemParameters.MinimumHorizontalDragDistance) { _carried = true; grid.Carry(this, at, _held); }
                if (_carried) { e.Handled = true; return; }
            }
            Cursor = Edge(e.GetPosition(this)) is not null ? Cursors.SizeWE : null;
            if (Cursor is null) ClearValue(CursorProperty);
            base.OnPointerMoved(e);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (_edge is not null) { _edge = null; e.Pointer.Capture(null); e.Handled = true; return; }
            _taken = null;
            if (_carried && Column?.Grid is { Titles: { } titles } grid)
            {
                // Not a click: the title does not sort.
                _carried = false;
                e.Handled = true;
                var at = e.GetPosition(titles);
                e.Pointer.Capture(null);
                grid.Drop(this, at);
                return;
            }
            base.OnPointerReleased(e);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _taken = null;
            if (_carried) { _carried = false; Column?.Grid?.Drop(this, null); }
        }
    }
}
