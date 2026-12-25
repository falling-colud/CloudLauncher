// WPF's collection views (filter, sort, group a list without touching it) for Avalonia's lists.
using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Generators;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;

namespace System.ComponentModel
{
    public interface ICollectionView : IEnumerable, INotifyCollectionChanged
    {
        Predicate<object>? Filter { get; set; }
        IEnumerable SourceCollection { get; }
        bool IsEmpty { get; }
        void Refresh();
        IDisposable DeferRefresh();
    }
}

namespace System.Windows.Data
{
    public sealed class PropertyGroupDescription(string propertyName)
    {
        public string PropertyName { get; } = propertyName;
        internal object? Of(object item) => item.GetType().GetProperty(PropertyName)?.GetValue(item);
    }

    /// <summary>A group's header row. It sits in the list between the rows, and the list's group template draws it.</summary>
    public sealed class CollectionViewGroup(object? name, IReadOnlyList<object> items)
    {
        public object? Name { get; } = name;
        public IReadOnlyList<object> Items { get; } = items;
        public int ItemCount => Items.Count;
    }

    /// <summary>A filtered, sorted, grouped view of a list. As an IList with change events it is what Avalonia's lists show.</summary>
    public class ListCollectionView : ICollectionView, IList, INotifyPropertyChanged
    {
        private readonly IList _source;
        private List<object> _shown = [];
        private Predicate<object>? _filter;
        private IComparer? _sort;
        private int _deferred;

        public ListCollectionView(IList source)
        {
            _source = source;
            GroupDescriptions = new Collections.ObjectModel.ObservableCollection<PropertyGroupDescription>();
            GroupDescriptions.CollectionChanged += (_, _) => Refresh();
            if (source is INotifyCollectionChanged changes) changes.CollectionChanged += OnSource;
            Build();
        }

        public Collections.ObjectModel.ObservableCollection<PropertyGroupDescription> GroupDescriptions { get; }
        public Predicate<object>? Filter { get => _filter; set { _filter = value; Refresh(); } }
        public IComparer? CustomSort { get => _sort; set { _sort = value; Refresh(); } }
        public IEnumerable SourceCollection => _source;
        public bool IsEmpty => _shown.Count == 0;
        public int Count => _shown.Count;

        public event NotifyCollectionChangedEventHandler? CollectionChanged;
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Refresh()
        {
            if (_deferred > 0) return;
            Build();
            Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        public IDisposable DeferRefresh() { _deferred++; return new Deferral(this); }
        private sealed class Deferral(ListCollectionView view) : IDisposable { public void Dispose() { if (--view._deferred == 0) view.Refresh(); } }

        private void Build()
        {
            IEnumerable<object> rows = _source.Cast<object>();
            if (_filter is { } keep) rows = rows.Where(r => keep(r));
            if (_sort is { } by) rows = rows.OrderBy(r => r, Comparer<object>.Create(by.Compare));   // stable, like WPF's
            if (GroupDescriptions is { Count: > 0 })
            {
                // Groups in the order their first row comes, as WPF draws them.
                var group = GroupDescriptions[0];
                rows = rows.GroupBy(group.Of).SelectMany(g => { var items = g.ToList(); return items.Prepend(new CollectionViewGroup(g.Key, items)); });
            }
            _shown = rows.ToList();
        }

        /// <summary>One row more or less stays one change (the list keeps its place and its containers); anything bigger is a reset.</summary>
        private void OnSource(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_deferred > 0) return;
            var before = _shown;
            Build();
            if (GroupDescriptions.Count == 0)
            {
                if (e is { Action: NotifyCollectionChangedAction.Add, NewItems: [{ } added] })
                {
                    var at = _shown.IndexOf(added);
                    if (at < 0 && _shown.Count == before.Count) return;
                    if (at >= 0 && _shown.Count == before.Count + 1) { Raise(new(NotifyCollectionChangedAction.Add, added, at)); return; }
                }
                if (e is { Action: NotifyCollectionChangedAction.Remove, OldItems: [{ } gone] })
                {
                    var at = before.IndexOf(gone);
                    if (at < 0 && _shown.Count == before.Count) return;
                    if (at >= 0 && _shown.Count == before.Count - 1) { Raise(new(NotifyCollectionChangedAction.Remove, gone, at)); return; }
                }
            }
            Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        private void Raise(NotifyCollectionChangedEventArgs e)
        {
            CollectionChanged?.Invoke(this, e);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        }

        public IEnumerator GetEnumerator() => _shown.GetEnumerator();
        public object? this[int index] { get => _shown[index]; set => throw new NotSupportedException(); }
        public bool Contains(object? value) => value is not null && _shown.Contains(value);
        public int IndexOf(object? value) => value is null ? -1 : _shown.IndexOf(value);
        public void CopyTo(Array array, int index) => ((ICollection)_shown).CopyTo(array, index);
        public bool IsFixedSize => false;
        public bool IsReadOnly => true;
        public bool IsSynchronized => false;
        public object SyncRoot => this;
        int IList.Add(object? value) => throw new NotSupportedException();
        void IList.Clear() => throw new NotSupportedException();
        void IList.Insert(int index, object? value) => throw new NotSupportedException();
        void IList.Remove(object? value) => throw new NotSupportedException();
        void IList.RemoveAt(int index) => throw new NotSupportedException();
    }

    public static class CollectionViewSource
    {
        private static readonly ConditionalWeakTable<object, ListCollectionView> Defaults = new();

        /// <summary>The one view every list showing <paramref name="source"/> shares.</summary>
        public static ICollectionView GetDefaultView(object source) =>
            source as ICollectionView ?? Defaults.GetValue(source, s => new ListCollectionView((IList)s));

        internal static object? Shown(object? source) => source is not null && Defaults.TryGetValue(source, out var view) ? view : source;
        internal static object? Source(object? shown) => shown is ListCollectionView v && Defaults.TryGetValue(v.SourceCollection, out var own) && own == v ? v.SourceCollection : shown;
    }
}

namespace CloudLauncher.Wpf
{
    public static class ItemsMembers
    {
        extension(ItemsControl i)
        {
            /// <summary>ItemsSource as WPF has it: a list with a default view shows that view, and reads back as the list itself.</summary>
            public IEnumerable? WpfItemsSource
            {
                get => (IEnumerable?)System.Windows.Data.CollectionViewSource.Source(i.ItemsSource);
                set => i.ItemsSource = (IEnumerable?)System.Windows.Data.CollectionViewSource.Shown(value);
            }
        }

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_owner")]
        private static extern ref ItemsControl Owner(ItemContainerGenerator generator);

        extension(ItemContainerGenerator g)
        {
            public System.Windows.Controls.Primitives.GeneratorStatus Status => Owner(g) is { ItemCount: > 0 } list && !list.GetRealizedContainers().Any()
                ? System.Windows.Controls.Primitives.GeneratorStatus.NotStarted : System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated;
            public Control? ContainerFromItem(object? item) => item is null ? null : Owner(g).ContainerFromItem(item);
            public object? ItemFromContainer(AvaloniaObject container) => container is Control c ? Owner(g).ItemFromContainer(c) : null;

            /// <summary>Raised for every row as it is made, before it is drawn.</summary>
            public GeneratorSlot StatusChanged { get => new(Owner(g)); set { } }
        }

        extension(ItemsControl i)
        {
            public Control? RowOf(object item) => i.ContainerFromItem(item);

            /// <summary>Builds the rows on screen again, for row objects that do not say when they change (WPF's Items.Refresh).</summary>
            public void RefreshItems()
            {
                foreach (var row in i.GetRealizedContainers().ToList())
                {
                    var item = i.ItemFromContainer(row);
                    if (row is ContentPresenter presenter) { presenter.SetCurrentValue(ContentPresenter.ContentProperty, null); presenter.SetCurrentValue(ContentPresenter.ContentProperty, item); }
                    else if (row is ContentControl content) { content.SetCurrentValue(ContentControl.ContentProperty, null); content.SetCurrentValue(ContentControl.ContentProperty, item); }
                }
            }
        }
    }

    /// <summary>ItemContainerGenerator.StatusChanged: += and -= on it.</summary>
    public readonly struct GeneratorSlot(ItemsControl owner)
    {
        private static readonly ConditionalWeakTable<ItemsControl, List<(EventHandler Handler, EventHandler<ContainerPreparedEventArgs> Inner)>> Listening = new();
        private readonly ItemsControl _owner = owner;

        public static GeneratorSlot operator +(GeneratorSlot slot, EventHandler handler)
        {
            var list = slot._owner;
            EventHandler<ContainerPreparedEventArgs> inner = (_, _) => handler(list.ItemContainerGenerator, EventArgs.Empty);
            list.ContainerPrepared += inner;
            Listening.GetOrCreateValue(list).Add((handler, inner));
            return slot;
        }

        public static GeneratorSlot operator -(GeneratorSlot slot, EventHandler handler)
        {
            if (!Listening.TryGetValue(slot._owner, out var all) || all.FindLastIndex(x => x.Handler == handler) is not (>= 0 and var at)) return slot;
            slot._owner.ContainerPrepared -= all[at].Inner;
            all.RemoveAt(at);
            return slot;
        }
    }

    /// <summary>A list's row template with the headers of its groups added: a grouped view puts a <see cref="System.Windows.Data.CollectionViewGroup"/>
    /// before each group's rows, and this draws it with the header template.</summary>
    internal sealed class GroupedTemplate(IDataTemplate header, IDataTemplate? rows) : IRecyclingDataTemplate
    {
        private static readonly ConditionalWeakTable<Control, IDataTemplate> MadeBy = new();
        public IDataTemplate? Rows { get; } = rows;
        public bool Match(object? data) => true;
        public Control? Build(object? data) => Build(data, null);

        public Control? Build(object? data, Control? existing)
        {
            var template = data is System.Windows.Data.CollectionViewGroup ? header : Rows;
            if (template is null) return new TextBlock { Text = data?.ToString() };
            if (existing is not null && MadeBy.TryGetValue(existing, out var by) && by == template) return existing;
            var made = template.Build(data);
            if (made is not null) MadeBy.AddOrUpdate(made, template);
            return made;
        }
    }
}

namespace System.Windows.Controls.Primitives
{
    public enum GeneratorStatus { NotStarted, GeneratingContainers, ContainersGenerated, Error }
}
