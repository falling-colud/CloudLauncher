// The rows of a list, made as they come into view and placed by the rules of WPF's VirtualizingStackPanel: a row counts as long as it was
// when it was last measured, a row that has never been made as long as the mean of those that have, and the page above and the page below
// what is in view are made in the background once the view itself stands.
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CloudLauncher.Wpf;

namespace System.Windows.Controls;

public class VirtualizingStackPanel : Avalonia.Controls.VirtualizingPanel
{
    public static readonly StyledProperty<Orientation> OrientationProperty = Avalonia.Controls.StackPanel.OrientationProperty.AddOwner<VirtualizingStackPanel>();
    private static readonly AttachedProperty<object?> KindProperty = AvaloniaProperty.RegisterAttached<VirtualizingStackPanel, Control, object?>("Kind");
    /// <summary>The kind of a row that is the item itself.</summary>
    private static readonly object Itself = new();

    public Orientation Orientation { get => GetValue(OrientationProperty); set => SetValue(OrientationProperty, value); }
    private bool Down => Orientation == Orientation.Vertical;

    static VirtualizingStackPanel() => AffectsMeasure<VirtualizingStackPanel>(OrientationProperty);
    public VirtualizingStackPanel() => EffectiveViewportChanged += (_, e) => Moved(e.EffectiveViewport);

    // The rows there are, by their place in the list, and those put aside to be used again.
    private readonly SortedList<int, Control> _rows = [];
    private readonly Dictionary<object, Stack<Control>> _spare = [];
    // How long each row is: by place (NaN for one that has never been made), and by item, for a list that is filled anew with the same ones.
    private readonly List<double> _lengths = [];
    private readonly Dictionary<object, double> _known = new(ReferenceEqualityComparer.Instance);

    private Rect _seen;
    private double _madeFrom, _madeTo;
    private bool _laying, _pages, _later;
    /// <summary>A row on its way into view, which stays although it is not there yet.</summary>
    private int _wanted = -1;

    // ── layout ───────────────────────────────────────────────────────────────

    private WpfLayout _layout;
    protected override Size MeasureCore(Size available) => _layout.Measure(this, available, MeasureOverride);
    protected override void ArrangeCore(Rect place) => _layout.Arrange(this, place, ArrangeOverride);

    protected override Size MeasureOverride(Size available)
    {
        var count = Items.Count;
        if (count == 0) { ReleaseAll(); return default; }
        if (_lengths.Count != count) Recount();
        _laying = true;
        try
        {
            var down = Down;
            var room = down ? available.WithHeight(double.PositiveInfinity) : available.WithWidth(double.PositiveInfinity);
            var (from, to) = View();
            double page = to - from, across = 0;
            var wide = _pages;
            _pages = false;

            double Make(int i)
            {
                var row = Row(i);
                row.Measure(room);
                var size = row.DesiredSize;
                across = Math.Max(across, down ? size.Width : size.Height);
                var length = down ? size.Height : size.Width;
                _lengths[i] = length;
                if (Items[i] is { } item) _known[item] = length;
                return length;
            }

            // The first row that reaches into the view, and on to the view's end.
            var mean = Mean();
            var first = 0;
            var start = 0.0;
            while (first < count - 1 && start + Length(first, mean) <= from) start += Length(first++, mean);
            int low = first, next = first;
            double top = start, bottom = start;
            do bottom += Make(next++); while (next < count && bottom < to);
            // The pages beside it: what is there stays, the rest comes when there is time.
            while (next < count && bottom < to + page && (wide || _rows.ContainsKey(next))) bottom += Make(next++);
            while (low > 0 && top > from - page && (wide || _rows.ContainsKey(low - 1))) top -= Make(--low);
            if (!wide && page > 0 && (next < count && bottom < to + page || low > 0 && top > from - page)) Later();

            for (var i = _rows.Count - 1; i >= 0; i--)
            {
                var at = _rows.Keys[i];
                if (at >= low && at < next) continue;
                if (at == _wanted || Holds(_rows.Values[i])) Make(at);
                else Release(at);
            }

            // Rows above the view that turned out longer or shorter than they counted must not move what is being looked at.
            mean = Mean();
            var now = Place(first, mean);
            if (first > 0 && Math.Abs(now - start) > 0.01 && Scroller() is { } scroller)
                scroller.SetCurrentValue(ScrollViewer.OffsetProperty, down ? scroller.Offset.WithY(scroller.Offset.Y + now - start) : scroller.Offset.WithX(scroller.Offset.X + now - start));
            _madeFrom = Place(low, mean);
            _madeTo = Place(next, mean);
            var whole = Place(count, mean);
            return down ? new Size(across, whole) : new Size(whole, across);
        }
        finally { _laying = false; }
    }

    protected override Size ArrangeOverride(Size size)
    {
        _laying = true;
        try
        {
            var down = Down;
            var mean = Mean();
            double at = 0;
            var i = 0;
            foreach (var (index, row) in _rows)
            {
                for (; i < index; i++) at += Length(i, mean);
                var length = Length(index, mean);
                row.Arrange(down ? new Rect(0, at, Math.Max(size.Width, row.DesiredSize.Width), length) : new Rect(at, 0, length, Math.Max(size.Height, row.DesiredSize.Height)));
            }
            return size;
        }
        finally { _laying = false; }
    }

    private double Length(int i, double mean) => double.IsNaN(_lengths[i]) ? mean : _lengths[i];

    private double Place(int index, double mean)
    {
        double at = 0;
        for (var i = 0; i < index; i++) at += Length(i, mean);
        return at;
    }

    private double Mean()
    {
        double all = 0;
        var n = 0;
        foreach (var length in _lengths) if (!double.IsNaN(length)) { all += length; n++; }
        return n == 0 ? 25 : all / n;
    }

    // ── what is in view ──────────────────────────────────────────────────────

    private ScrollContentPresenter? _presenter;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // The list's own scroll area, not that of the page the list is on.
        _presenter = this.GetVisualParent() is ItemsPresenter list ? list.GetVisualAncestors().TakeWhile(v => v != ItemsControl).OfType<ScrollContentPresenter>().FirstOrDefault() : null;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _presenter = null;
    }

    private ScrollViewer? Scroller() => _presenter?.FindAncestorOfType<ScrollViewer>();

    private (double From, double To) View()
    {
        if (_presenter is { Viewport: { Width: > 0, Height: > 0 } view } presenter && Avalonia.VisualExtensions.TranslatePoint(this, default, presenter) is { } at)
            return Down ? (Math.Max(0, -at.Y), Math.Max(0, view.Height - at.Y)) : (Math.Max(0, -at.X), Math.Max(0, view.Width - at.X));
        return Down ? (_seen.Top, _seen.Bottom) : (_seen.Left, _seen.Right);
    }

    private void Moved(Rect seen)
    {
        _seen = seen.Intersect(new Rect(Bounds.Size));
        if (Items.Count == 0) return;
        var (from, to) = View();
        var end = Down ? Bounds.Height : Bounds.Width;
        if (from < _madeFrom - 0.01 && _madeFrom > 0 || to > _madeTo + 0.01 && _madeTo < end - 0.01 || _rows.Count == 0) InvalidateMeasure();
        else if (from - (to - from) < _madeFrom - 1 && _madeFrom > 0 || to + (to - from) > _madeTo + 1 && _madeTo < end - 0.01) Later();
    }

    private void Later()
    {
        if (_later) return;
        _later = true;
        Dispatcher.UIThread.Post(() => { _later = false; _pages = true; InvalidateMeasure(); }, DispatcherPriority.Background);
    }

    // ── rows ─────────────────────────────────────────────────────────────────

    private Control Row(int index)
    {
        if (_rows.TryGetValue(index, out var there)) return there;
        var item = Items[index];
        var make = ItemContainerGenerator!;
        if (!make.NeedsContainer(item, index, out var kind))
        {
            var own = _rows[index] = (Control)item!;
            if (!own.IsSet(KindProperty))
            {
                make.PrepareItemContainer(own, own, index);
                AddInternalChild(own);
                own.SetValue(KindProperty, Itself);
                make.ItemContainerPrepared(own, item, index);
            }
            own.SetCurrentValue(IsVisibleProperty, true);
            return own;
        }
        if (kind is not null && _spare.TryGetValue(kind, out var spare) && spare.TryPop(out var row)) row.SetCurrentValue(IsVisibleProperty, true);
        else
        {
            row = make.CreateContainer(item, index, kind);
            row.SetValue(KindProperty, kind);
        }
        _rows[index] = row;
        make.PrepareItemContainer(row, item, index);
        AddInternalChild(row);
        make.ItemContainerPrepared(row, item, index);
        return row;
    }

    /// <summary>Whether the row has the keyboard: it stays although it is out of view, or the keys would go nowhere.</summary>
    private bool Holds(Control row) => row.IsKeyboardFocusWithin || ItemsControl is { } list && KeyboardNavigation.GetTabOnceActiveElement(list) == row;

    private void Release(int index, bool gone = false)
    {
        if (!_rows.Remove(index, out var row)) return;
        var kind = row.GetValue(KindProperty);
        if (kind == Itself)
        {
            if (!gone) { row.SetCurrentValue(IsVisibleProperty, false); return; }
            row.ClearValue(KindProperty);
            RemoveInternalChild(row);
            return;
        }
        ItemContainerGenerator!.ClearItemContainer(row);
        if (kind is not null)
        {
            if (!_spare.TryGetValue(kind, out var spare)) _spare[kind] = spare = new Stack<Control>();
            spare.Push(row);
            row.SetCurrentValue(IsVisibleProperty, false);
        }
        RemoveInternalChild(row);
    }

    private void ReleaseAll()
    {
        foreach (var index in _rows.Keys.ToArray()) Release(index, true);
    }

    protected override void OnItemsControlChanged(ItemsControl? before)
    {
        base.OnItemsControlChanged(before);
        _rows.Clear();
        _spare.Clear();
        _lengths.Clear();
        _known.Clear();
        _wanted = -1;
    }

    private double Known(object? item) => item is not null && _known.TryGetValue(item, out var length) ? length : double.NaN;

    private void Recount()
    {
        _lengths.Clear();
        foreach (var item in Items) _lengths.Add(Known(item));
        if (_known.Count <= 2 * _lengths.Count + 256) return;
        foreach (var gone in _known.Keys.Except(Items!, ReferenceEqualityComparer.Instance).ToList()) _known.Remove(gone!);
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add: Insert(e.NewStartingIndex, e.NewItems!.Count); break;
            case NotifyCollectionChangedAction.Remove: Remove(e.OldStartingIndex, e.OldItems!.Count); break;
            case NotifyCollectionChangedAction.Replace:
                for (var i = e.OldStartingIndex; i < e.OldStartingIndex + e.OldItems!.Count; i++)
                {
                    Release(i, true);
                    if (i < _lengths.Count) _lengths[i] = Known(items[i]);
                }
                break;
            case NotifyCollectionChangedAction.Move when e.OldStartingIndex >= 0:
                Remove(e.OldStartingIndex, e.OldItems!.Count);
                Insert(e.NewStartingIndex > e.OldStartingIndex ? e.NewStartingIndex - e.OldItems.Count + 1 : e.NewStartingIndex, e.NewItems!.Count);
                break;
            default:
                ReleaseAll();
                Recount();
                break;
        }
        InvalidateMeasure();

        void Insert(int at, int n)
        {
            Shift(at, n);
            if (at <= _lengths.Count) _lengths.InsertRange(at, Enumerable.Range(at, n).Select(i => i < items.Count ? Known(items[i]) : double.NaN));
        }

        void Remove(int at, int n)
        {
            for (var i = at; i < at + n; i++) Release(i, true);
            Shift(at + n, -n);
            if (at + n <= _lengths.Count) _lengths.RemoveRange(at, n);
        }
    }

    /// <summary>The rows from <paramref name="from"/> on have moved by <paramref name="by"/> places.</summary>
    private void Shift(int from, int by)
    {
        if (_wanted >= from) _wanted += by;
        var moved = _rows.Where(r => r.Key >= from).ToList();
        foreach (var (index, _) in moved) _rows.Remove(index);
        foreach (var (index, row) in moved) _rows[index + by] = row;
        foreach (var (index, row) in moved) ItemContainerGenerator?.ItemContainerIndexChanged(row, index, index + by);
    }

    protected override IEnumerable<Control>? GetRealizedContainers() => _rows.Values;
    protected override int IndexFromContainer(Control container) => _rows.IndexOfValue(container) is >= 0 and var at ? _rows.Keys[at] : -1;

    protected override Control? ContainerFromIndex(int index) =>
        index < 0 || index >= Items.Count ? null : _rows.TryGetValue(index, out var row) ? row : Items[index] is Control own && own.GetValue(KindProperty) == Itself ? own : null;

    // ── moving to a row ──────────────────────────────────────────────────────

    protected override Control? ScrollIntoView(int index)
    {
        if (_laying || index < 0 || index >= Items.Count || !IsEffectivelyVisible) return null;
        if (!_rows.TryGetValue(index, out var row))
        {
            // Made and given its place in the list, then brought into view; the rows around it come with the view.
            if (_lengths.Count != Items.Count) Recount();
            _wanted = index;
            row = Row(index);
            InvalidateMeasure();
            UpdateLayout();
            Avalonia.Controls.ControlExtensions.BringIntoView(row);
            UpdateLayout();
            _wanted = -1;
        }
        Avalonia.Controls.ControlExtensions.BringIntoView(row);
        return row;
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var count = Items.Count;
        var at = from is Control control ? IndexFromContainer(control) : -1;
        if (count == 0 || at < 0 && direction is not (NavigationDirection.First or NavigationDirection.Last)) return null;
        int? to = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => count - 1,
            NavigationDirection.Next => at + 1,
            NavigationDirection.Previous => at - 1,
            NavigationDirection.Left => Down ? at : at - 1,
            NavigationDirection.Right => Down ? at : at + 1,
            NavigationDirection.Up => Down ? at - 1 : at,
            NavigationDirection.Down => Down ? at + 1 : at,
            _ => null
        };
        if (to is not { } next) return null;
        if (next == at) return from;
        if (wrap) next = next < 0 ? count - 1 : next >= count ? 0 : next;
        return ScrollIntoView(next);
    }

    /// <summary>Every list gets it, unless its page says otherwise.</summary>
    internal static void Install(Avalonia.Styling.Styles styles)
    {
        var rows = new Avalonia.Controls.Templates.FuncTemplate<Avalonia.Controls.Panel?>(() => new VirtualizingStackPanel());
        styles.Insert(0, new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.Is<ListBox>(x)) { Setters = { new Avalonia.Styling.Setter(ItemsControl.ItemsPanelProperty, rows) } });
        styles.Insert(0, new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.Is<ComboBox>(x)) { Setters = { new Avalonia.Styling.Setter(ItemsControl.ItemsPanelProperty, rows) } });
    }
}
