using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Gubb.Compilation;
using Gubb.Ui;

namespace Gubb.Controls;

/// <summary>A choice of embedded view and typed model binding for one new occurrence.</summary>
/// <remarks>Use the generated view's For method. Choosing a card does not create controls or subscribe to the model.</remarks>
public sealed class RepeatedCard
{
    internal Assembly Assembly { get; }
    internal string ResourceName { get; }
    internal Func<UiInstance, Action<UiBindingFault>?, IUiEditBinding> Bind { get; }

    /// <summary>Records the resource and binding supplied by a generated view.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public RepeatedCard(Assembly assembly, string resourceName,
        Func<UiInstance, Action<UiBindingFault>?, IUiEditBinding> bind)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        ArgumentNullException.ThrowIfNull(bind);
        Assembly = assembly;
        ResourceName = resourceName;
        Bind = bind;
    }
}

public static partial class UiBinding
{
    /// <summary>Shows an embedded view for each occurrence in a notifying list.</summary>
    /// <remarks>
    /// The source must implement both <see cref="IReadOnlyList{T}"/> and <see cref="INotifyCollectionChanged"/>.
    /// Supply a dedicated empty panel and a generated <c>For</c> method or an application selector.
    /// The binding owns child views, disposes them on removal or binding disposal, and keeps their editors when items move.
    /// Supply <paramref name="onFault"/> to receive errors from selected cards, including failed photo previews.
    /// </remarks>
    public static IUiEditBinding BindRepeated<TItem>(UiElement panel, IReadOnlyList<TItem> items,
        Func<TItem, RepeatedCard> select, IReadOnlyDictionary<string, EventHandler>? handlers = null,
        CompiledUiRegistry? registry = null, Action<UiBindingFault>? onFault = null) where TItem : class
    {
        ArgumentNullException.ThrowIfNull(select);
        return Repeat(panel, items, PrepareSelected(select, handlers, registry, onFault));
    }

    private static Func<TItem, BoundView> PrepareSelected<TItem>(Func<TItem, RepeatedCard> select,
        IReadOnlyDictionary<string, EventHandler>? handlers, CompiledUiRegistry? registry, Action<UiBindingFault>? onFault)
        where TItem : class
    {
        var definitions = new Dictionary<(Assembly, string), CompiledUiLoader.ViewDefinition>();
        return Prepare;

        BoundView Prepare(TItem item)
        {
            RepeatedCard card = select(item) ?? throw new InvalidOperationException("Select a card for each item.");
            var key = (card.Assembly, card.ResourceName);
            if (!definitions.TryGetValue(key, out var definition))
            {
                var local = registry?.ForEmbeddedView() ?? CompiledUiRegistry.CreateDefault();
                var description = CompiledUiLoader.ReadView(card.Assembly, card.ResourceName, local);
                definition = new CompiledUiLoader.ViewDefinition(description, local, handlers, card.ResourceName);
                definitions.Add(key, definition);
            }
            return definition.Prepare(card, (view, selected) => selected.Bind(view, onFault));
        }
    }

    /// <summary>Shows a supplied compiled description for each occurrence in a notifying list.</summary>
    /// <remarks>
    /// The source must implement both <see cref="IReadOnlyList{T}"/> and <see cref="INotifyCollectionChanged"/>.
    /// Supply a dedicated empty panel. Return a disposable object from <paramref name="bind"/> for each child.
    /// The binding disposes that object when it removes the child or when you dispose the binding.
    /// Implement <see cref="IUiEditBinding"/> on the object to include child edits in Save. Moving an item keeps its editors.
    /// </remarks>
    public static IUiEditBinding BindRepeated<TItem>(UiElement panel, IReadOnlyList<TItem> source,
        CompiledUiDescription card, Func<UiInstance, TItem, IDisposable> bind,
        IReadOnlyDictionary<string, EventHandler>? handlers = null, CompiledUiRegistry? registry = null)
        where TItem : class
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(bind);
        var definition = new CompiledUiLoader.ViewDefinition(card, registry ?? CompiledUiRegistry.CreateDefault(),
            handlers, "repeated card");
        return Repeat(panel, source, item => definition.Prepare(item, bind));
    }

    /// <summary>Connects an authored panel and observes replacements of the owner's list.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IUiEditBinding BindRepeatedOwned<TSource, TItem>(UiElement panel, TSource source,
        string propertyName, Func<TSource, IReadOnlyList<TItem>> getItems, Func<UiInstance, TItem, IUiEditBinding> bind,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TItem : class where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(bind);
        var definition = CompiledUiLoader.GetAuthoredRepeat(panel).FixedCard ??
            throw new InvalidOperationException($"Panel '{panel.Id}' requires a card selector.");
        return ObserveRepeat(panel, source, propertyName, getItems, item => definition.Prepare(item, bind), ownerCurrent, onFault);
    }

    /// <summary>Connects an authored panel to its generated choice of cards.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IUiEditBinding BindRepeatedOwned<TSource, TItem>(UiElement panel, TSource source,
        string propertyName, Func<TSource, IReadOnlyList<TItem>> getItems, Func<TItem, RepeatedCard> select,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TItem : class where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(select);
        var host = CompiledUiLoader.GetAuthoredRepeat(panel);
        if (host.FixedCard is not null)
            throw new InvalidOperationException($"Panel '{panel.Id}' has a fixed card.");
        return ObserveRepeat(panel, source, propertyName, getItems,
            PrepareSelected(select, host.Handlers, host.Registry, onFault), ownerCurrent, onFault);
    }

    private static IUiEditBinding ObserveRepeat<TSource, TItem>(UiElement panel, TSource source,
        string propertyName, Func<TSource, IReadOnlyList<TItem>> getItems, Func<TItem, BoundView> prepare,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TItem : class where TSource : class, INotifyPropertyChanged
    {
        ArgumentNullException.ThrowIfNull(getItems);
        var repeat = new RepeatedBinding<TItem>(panel, prepare);
        long readAttempt = 0;
        Start(repeat, () =>
        {
            repeat.Reserve();
            repeat.Owner = BindOneWayOwned(panel, source, propertyName, ReadItems,
                (_, items) => repeat.SetSource(items), ownerCurrent, null);
        });
        repeat.CurrentSource = () => ReadItems(source);
        return repeat;

        // A failed child binding already reports its own control and member. Only the list
        // getter belongs to this panel. Do not report the same error up every enclosing repeat.
        IReadOnlyList<TItem> ReadItems(TSource model)
        {
            long attempt = ++readAttempt;
            try { return getItems(model); }
            catch (Exception error)
            {
                // A notification inside the getter may already have installed a newer list.
                Exception? cleanupError = attempt == readAttempt ? repeat.InvalidateSource() : null;
                if (onFault is not null)
                {
                    var direction = repeat.Owner is null ? UiBindingFaultDirection.Setup : UiBindingFaultDirection.ModelToTarget;
                    new UiBindingFaultReporter(panel, propertyName, onFault).Rethrow(error, direction,
                        cleanupError is null ? null : [cleanupError]);
                }
                if (cleanupError is not null)
                    throw new AggregateException("Reading repeated items and detaching the previous list both failed.", error, cleanupError);
                throw;
            }
        }
    }

    private static IUiEditBinding Repeat<TItem>(UiElement panel, IReadOnlyList<TItem> source,
        Func<TItem, BoundView> prepare) where TItem : class
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(source);
        var repeat = new RepeatedBinding<TItem>(panel, prepare);
        Start(repeat, () =>
        {
            repeat.Reserve();
            repeat.SetSource(source);
        });
        return repeat;
    }

    private sealed class RepeatedBinding<TItem> : IUiEditBinding, IGeneratedEditReadiness where TItem : class
    {
        private sealed record Entry(TItem Item, BoundView View);

        private readonly int _thread = Environment.CurrentManagedThreadId;
        private UiElement? _panel;
        private Func<TItem, BoundView>? _prepare;
        private IReadOnlyList<TItem>? _source;
        internal Func<IReadOnlyList<TItem>>? CurrentSource;
        private IDisposable? _retirement;
        internal IDisposable? Owner;
        private List<Entry> _entries = [];
        private bool _updating;
        private bool _refresh;
        private NotifyCollectionChangedEventArgs? _pending;

        internal RepeatedBinding(UiElement panel, Func<TItem, BoundView> prepare)
        {
            _panel = panel;
            _prepare = prepare;
        }

        internal void Reserve()
        {
            UiElement panel = _panel!;
            if (panel.InternalChildren.Count != 0)
                throw new InvalidOperationException("A repeat needs a dedicated empty panel.");
            BindingReservations.Reserve(panel, nameof(panel.Children), this);
            _retirement = panel.RegisterBeforeDisposeCallback(Dispose);
        }

        internal void SetSource(IReadOnlyList<TItem> source)
        {
            if (_source is not null && ReferenceEquals(_source, source) && !_refresh) return;

            if (InvalidateSource() is { } cleanupError)
                ExceptionDispatchInfo.Capture(cleanupError).Throw();
            if (source is not INotifyCollectionChanged notifications)
                throw new ArgumentException("A repeated list must implement INotifyCollectionChanged.", nameof(source));
            _source = source;
            notifications.CollectionChanged += OnChanged;
            Update(null);
        }

        internal Exception? InvalidateSource()
        {
            // Keep the existing editors but block Save until we can read the current list.
            _refresh = true;
            _pending = null;
            INotifyCollectionChanged? previous = _source as INotifyCollectionChanged;
            _source = null;
            if (previous is null) return null;
            try { previous.CollectionChanged -= OnChanged; }
            catch (Exception error) { return error; }
            return null;
        }

        private void OnChanged(object? sender, NotifyCollectionChangedEventArgs change)
        {
            if (_panel is null || !ReferenceEquals(sender, _source)) return;
            VerifyThread();
            Update(change);
        }

        private void Update(NotifyCollectionChangedEventArgs? change)
        {
            if (_updating)
            {
                // A single nested change still describes the exact duplicate that moved or left.
                // More changes or a source replacement require the current list instead of stale indices.
                _pending = _refresh ? null : change;
                _refresh = true;
                return;
            }
            _updating = true;
            try
            {
                for (int pass = 0; pass < 32; pass++)
                {
                    if (_refresh)
                        change = _pending;
                    _pending = null;
                    _refresh = false;

                    if (Panel.InternalChildren.Count != _entries.Count)
                    {
                        // A callback transferred a view. Release our binding, leaving its new owner alone.
                        var lost = _entries.FindAll(entry => !entry.View.BelongsTo(Panel));
                        _entries.RemoveAll(entry => !entry.View.BelongsTo(Panel));
                        Retire(lost);
                        change = null;
                    }
                    if (change is null || !ApplyIndexes(change))
                        Reconcile();
                    if (_panel is null || !_refresh || _source is null) return;
                }
                throw new InvalidOperationException("Repeated items did not settle after 32 changes during an update.");
            }
            catch
            {
                // A rejected addition leaves the old editors alive. The next indices refer to the changed list.
                _pending = null;
                _refresh = true;
                throw;
            }
            finally
            {
                _updating = false;
            }
        }

        private bool ApplyIndexes(NotifyCollectionChangedEventArgs change)
        {
            int from = change.OldStartingIndex;
            int to = change.NewStartingIndex;
            int removed = change.OldItems?.Count ?? 0;
            int added = change.NewItems?.Count ?? 0;
            if (change.Action == NotifyCollectionChangedAction.Reset ||
                _entries.Count - removed + added != _source!.Count)
                return false;
            if (removed > 0 && (from < 0 || from + removed > _entries.Count)) return false;
            if (added > 0 && (to < 0 || to > _entries.Count - removed)) return false;

            if (change.Action == NotifyCollectionChangedAction.Move)
            {
                // Move the exact occurrences even when another row has the same model reference.
                var moved = _entries.GetRange(from, removed);
                _entries.RemoveRange(from, removed);
                _entries.InsertRange(to, moved);
                PutInOrder();
                return true;
            }

            if (change.Action == NotifyCollectionChangedAction.Replace && from != to) return false;
            int index = removed == 0 ? to : from;
            if (change.Action == NotifyCollectionChangedAction.Replace && removed == added)
            {
                bool same = true;
                for (int i = 0; i < added; i++)
                    same &= ReferenceEquals(change.NewItems![i], _entries[index + i].Item);
                if (same) return true;
            }

            var old = _entries.GetRange(index, removed);
            var fresh = new List<Entry>(added);
            try
            {
                if (change.NewItems is not null)
                {
                    foreach (TItem item in change.NewItems)
                        fresh.Add(Prepare(item));
                }
                for (int i = 0; i < fresh.Count; i++)
                    Insert(fresh[i], index + i);
            }
            catch (Exception error)
            {
                Retire(fresh, error);
                throw;
            }

            _entries.RemoveRange(index, removed);
            _entries.InsertRange(index, fresh);
            Retire(old);
            return true;
        }

        private void Insert(Entry entry, int index)
        {
            entry.View.AddTo(Panel, index);
            ObjectDisposedException.ThrowIf(_panel is null, this);
        }

        private Entry Prepare(TItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            var prepare = _prepare ?? throw new ObjectDisposedException(nameof(RepeatedBinding<TItem>));
            return new Entry(item, prepare(item));
        }

        private void Reconcile()
        {
            // A Reset carries no indices. Match duplicate references in their previous occurrence order.
            var available = new Dictionary<TItem, Queue<Entry>>(ReferenceEqualityComparer.Instance);
            foreach (Entry entry in _entries)
            {
                if (!available.TryGetValue(entry.Item, out var occurrences))
                    available.Add(entry.Item, occurrences = new Queue<Entry>());
                occurrences.Enqueue(entry);
            }

            var next = new List<Entry>(_source!.Count);
            var fresh = new List<(int Index, Entry Entry)>();
            try
            {
                // A factory or getter can change the collection while creating a child.
                foreach (TItem item in _source.ToArray())
                {
                    if (available.TryGetValue(item, out var occurrences) && occurrences.TryDequeue(out Entry? entry))
                        next.Add(entry);
                    else
                    {
                        Entry created = Prepare(item);
                        fresh.Add((next.Count, created));
                        next.Add(created);
                    }
                }
                foreach (var addition in fresh)
                    Insert(addition.Entry, addition.Index);
            }
            catch (Exception error)
            {
                Retire(fresh.Select(addition => addition.Entry), error);
                throw;
            }

            _entries = next;
            Retire(available.Values.SelectMany(queue => queue));
            if (_panel is not null && fresh.Count != next.Count)
                PutInOrder();
        }

        private void PutInOrder() =>
            Panel.CommitChildPermutation(_entries.Select(entry => (UiNode)entry.View.Instance).ToArray());

        private UiElement Panel => _panel ?? throw new ObjectDisposedException(nameof(RepeatedBinding<TItem>));

        private void VerifyThread()
        {
            if (_thread != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("Access a repeat on its creating UI thread.");
        }

        public bool HasPendingEdits
        {
            get
            {
                VerifyThread();
                ObjectDisposedException.ThrowIf(_panel is null, this);
                return _entries.Any(entry => entry.View.BelongsTo(_panel) && entry.View.HasPendingEdits);
            }
        }

        private bool RowsCurrent()
        {
            if (_refresh || _updating || _panel is not { } panel || _entries.Count != panel.InternalChildren.Count)
                return false;

            // An earlier subscriber can throw before the replacement notification reaches us.
            bool sameList = CurrentSource is null || ReferenceEquals(CurrentSource(), _source);
            if (sameList && MatchesCurrentSource())
                return true;

            // A later Add or Move uses indices from the new list. Reconcile by identity first.
            _refresh = true;
            return false;
        }

        public bool IsReady => RowsCurrent() && _entries.All(entry => entry.View.BelongsTo(Panel) && entry.View.IsReady);

        public bool TryCommitEdits([NotNullWhen(false)] out UiEditError? error)
        {
            VerifyThread();
            UiElement panel = Panel;
            if (!RowsCurrent())
            {
                error = new UiEditError(panel, "The items could not be displayed. Check the current rows before saving.");
                return false;
            }

            long revision = panel.ChildStructureRevision;
            foreach (Entry entry in _entries)
            {
                if (!entry.View.BelongsTo(panel))
                {
                    error = new UiEditError(panel, "A repeated editor no longer belongs to this panel.");
                    return false;
                }

                error = entry.View.TryCommitEdits(out var refusal) ? null : refusal;

                if (_panel is null || panel.ChildStructureRevision != revision || _refresh)
                {
                    error = new UiEditError(panel, "The items changed while saving. Check the current rows.");
                    return false;
                }

                if (error is not null)
                    return false;
            }

            if (HasPendingEdits)
            {
                error = new UiEditError(panel, "An edit changed while saving. Check the current rows.");
                return false;
            }

            if (panel.ChildStructureRevision != revision || !IsReady)
            {
                error = new UiEditError(panel, "The items changed while saving. Check the current rows.");
                return false;
            }
            error = null;
            return true;
        }

        private bool MatchesCurrentSource()
        {
            if (_source is null || _source.Count != _entries.Count)
                return false;

            for (int index = 0; index < _entries.Count; index++)
                if (!ReferenceEquals(_source[index], _entries[index].Item))
                    return false;

            return true;
        }

        public void Dispose()
        {
            if (_panel is not { } panel) return;
            VerifyThread();
            _panel = null;
            _prepare = null;
            _pending = null;
            CurrentSource = null;
            _retirement?.Dispose();
            _retirement = null;
            var notifications = _source as INotifyCollectionChanged;
            _source = null;
            List<Entry> entries = _entries;
            _entries = [];
            Exception? disconnectError = null;
            try
            {
                if (notifications is not null)
                    notifications.CollectionChanged -= OnChanged;
            }
            catch (Exception error) { disconnectError = error; }

            try { Owner?.Dispose(); }
            catch (Exception error)
            {
                disconnectError = disconnectError is null ? error : new AggregateException(disconnectError, error);
            }
            Owner = null;

            try { Retire(entries, disconnectError); }
            finally { BindingReservations.Release(panel, nameof(panel.Children), this); }
        }

        private static void Retire(IEnumerable<Entry> entries, Exception? failure = null)
        {
            List<Exception>? errors = null;
            foreach (Entry entry in entries)
            {
                try { entry.View.Dispose(); }
                catch (Exception error)
                {
                    if (failure is null)
                        failure = error;
                    else
                        (errors ??= [failure]).Add(error);
                }
            }
            if (errors is not null)
                throw new AggregateException("The repeat encountered multiple failures.", errors);
            if (failure is not null)
                ExceptionDispatchInfo.Throw(failure);
        }
    }
}
