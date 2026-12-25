using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Gubb.Ui;

namespace Gubb.Controls;

public static partial class UiBinding
{
    /// <summary>Projects a model collection into the options of a DropDownList.</summary>
    /// <typeparam name="TItem">The reference type of each source item.</typeparam>
    /// <param name="target">The DropDownList that displays the options.</param>
    /// <param name="source">The current ordered items. Implement <see cref="INotifyCollectionChanged"/> to publish collection changes.</param>
    /// <param name="projection">Converts each source item to its displayed text and option value.</param>
    /// <returns>The binding that maps current option indexes to source items. Dispose it to stop updates and leave the options displayed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target"/>, <paramref name="source"/> or <paramref name="projection"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The DropDownList already has an items binding or source updates do not settle within the bounded refresh work.</exception>
    public static DropDownListBinding<TItem> BindItems<TItem>(DropDownList target,
        IReadOnlyList<TItem> source, Func<TItem, DropDownOption> projection) where TItem : class
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(projection);
        target.VerifyOwnerThread();

        var binding = new DropDownListCollectionBinding<TItem>(target, source, projection);
        var result = new DropDownListBinding<TItem>(target, binding);
        binding.Connect();
        return result;
    }

    /// <summary>Connects generated DropDownList item access to the current collection on its form model.</summary>
    /// <typeparam name="TSource">The notifying form model type.</typeparam>
    /// <typeparam name="TItem">The reference type of each source item.</typeparam>
    /// <param name="target">The DropDownList that displays the options.</param>
    /// <param name="source">The form model that owns the collection property.</param>
    /// <param name="propertyName">The collection property name used for change notifications and binding faults.</param>
    /// <param name="getItems">Reads the current collection from the model.</param>
    /// <param name="projection">Converts each source item to its displayed text and option value.</param>
    /// <param name="ownerCurrent">Reports whether this generated binding still belongs to its form.</param>
    /// <param name="onFault">Receives operational binding faults, or null to rethrow them.</param>
    /// <returns>The live option binding. Dispose it to stop updates and leave the options displayed.</returns>
    /// <exception cref="ArgumentNullException">A required object or delegate is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is null or empty.</exception>
    /// <exception cref="InvalidOperationException">The collection getter returns null, the DropDownList already has an items binding, or source changes do not settle within bounded refresh work.</exception>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static DropDownListBinding<TItem> BindItemsOwned<TSource, TItem>(DropDownList target,
        TSource source, string propertyName, Func<TSource, IReadOnlyList<TItem>> getItems,
        Func<TItem, DropDownOption> projection, Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getItems);
        ArgumentNullException.ThrowIfNull(projection);
        ArgumentNullException.ThrowIfNull(ownerCurrent);
        target.VerifyOwnerThread();
        var reporter = onFault is null ? null : new UiBindingFaultReporter(target, propertyName, onFault);
        IReadOnlyList<TItem> currentItems;
        try
        {
            currentItems = getItems(source)
                ?? throw new InvalidOperationException("The bound DropDownList collection getter returned null.");
        }
        catch (Exception error)
        {
            if (reporter is not null) reporter.Rethrow(error, UiBindingFaultDirection.Setup);
            ExceptionDispatchInfo.Capture(error).Throw();
            throw;
        }
        var binding = new DropDownListCollectionBinding<TItem>(target, currentItems, projection,
            source, propertyName, () => getItems(source), ownerCurrent, onFault, reporter);
        var result = new DropDownListBinding<TItem>(target, binding);
        binding.Connect();
        return result;
    }

    /// <summary>Binds the selected item by reference identity.</summary>
    /// <typeparam name="TSource">The notifying model type.</typeparam>
    /// <typeparam name="TItem">The reference type of each bound option.</typeparam>
    /// <param name="items">The live option binding for the DropDownList.</param>
    /// <param name="source">The model that owns the selected item property.</param>
    /// <param name="property">The writable property containing the selected item or null for no selection.</param>
    /// <returns>A subscription that synchronises the selected item until disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/>, <paramref name="source"/> or <paramref name="property"/> is null.</exception>
    /// <exception cref="InvalidOperationException">A selected item is not present in the current collection, or another selection binding is active.</exception>
    public static IDisposable BindSelectedItem<TSource, TItem>(DropDownListBinding<TItem> items,
        TSource source, UiWritableSourceProperty<TSource, TItem?> property)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(property);
        return BindSelectedItem(items, source, property.Name, property.Getter, property.Setter);
    }

    /// <summary>Binds a DropDownList selection to a nullable model item.</summary>
    /// <typeparam name="TSource">The notifying model type.</typeparam>
    /// <typeparam name="TItem">The reference type of each bound option.</typeparam>
    /// <param name="items">The live option binding for the DropDownList.</param>
    /// <param name="source">The model that owns the selected item property.</param>
    /// <param name="propertyName">The model property name used for change notifications and binding faults.</param>
    /// <param name="getValue">Reads the selected item or null for no selection.</param>
    /// <param name="setValue">Writes a user-selected item or null back to the model.</param>
    /// <returns>A subscription that synchronises the selected item until disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/>, <paramref name="source"/>, <paramref name="getValue"/> or <paramref name="setValue"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is null or empty.</exception>
    /// <exception cref="InvalidOperationException">A selected item is not present in the current collection, or another selection binding is active.</exception>
    public static IDisposable BindSelectedItem<TSource, TItem>(DropDownListBinding<TItem> items,
        TSource source, string propertyName, Func<TSource, TItem?> getValue, Action<TSource, TItem?> setValue)
        where TSource : class, INotifyPropertyChanged where TItem : class
        => BindSelectedItem(items, source, propertyName, getValue, setValue, static () => true, null);

    private static IDisposable BindSelectedItem<TSource, TItem>(DropDownListBinding<TItem> items,
        TSource source, string propertyName, Func<TSource, TItem?> getValue, Action<TSource, TItem?> setValue,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue);
        items.VerifyUsable();
        DropDownList target = items.Target;
        target.VerifyOwnerThread();
        items.ReserveSelection(valueMode: false);
        var property = new UiBindingProperty<DropDownList, TItem?>("SelectedIndex",
            list => items.TryGetItem(list.SelectedIndex, out TItem? selected) ? selected : null,
            (list, value) =>
            {
                int index = value is null ? -1 : items.FindItem(value);
                if (value is not null && index < 0)
                    throw new InvalidOperationException("The selected model item is not present in the current DropDownList binding.");
                list.SelectedIndex = index;
            }, list => list.SelectionRevision,
            (list, changed) => SubscribeDropDownSelection(list, changed));
        try
        {
            IDisposable connected = BindDropDownSelection(target, property, source, propertyName, getValue, setValue,
                ownerCurrent, onFault, static (left, right) => ReferenceEquals(left, right));
            return items.AttachSelection(connected);
        }
        catch
        {
            items.ReleaseSelection();
            throw;
        }
    }

    /// <summary>Binds the selected option value using ordinal string comparison.</summary>
    /// <typeparam name="TSource">The notifying model type.</typeparam>
    /// <typeparam name="TItem">The reference type of each bound option.</typeparam>
    /// <param name="items">The live option binding for the DropDownList. Every option value must be unique.</param>
    /// <param name="source">The model that owns the selected value property.</param>
    /// <param name="property">The writable nullable string property containing the selected option value.</param>
    /// <returns>A subscription that synchronises the selected option value until disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/>, <paramref name="source"/> or <paramref name="property"/> is null.</exception>
    /// <exception cref="InvalidOperationException">Option values are duplicated, a selected value is absent from the current options, or another selection binding is active.</exception>
    public static IDisposable BindSelectedValue<TSource, TItem>(DropDownListBinding<TItem> items,
        TSource source, UiWritableSourceProperty<TSource, string?> property)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(property);
        return BindSelectedValue(items, source, property.Name, property.Getter, property.Setter);
    }

    /// <summary>Binds a nullable string model property to the selected option value.</summary>
    /// <typeparam name="TSource">The notifying model type.</typeparam>
    /// <typeparam name="TItem">The reference type of each bound option.</typeparam>
    /// <param name="items">The live option binding for the DropDownList. Every option value must be unique.</param>
    /// <param name="source">The model that owns the selected value property.</param>
    /// <param name="propertyName">The model property name used for change notifications and binding faults.</param>
    /// <param name="getValue">Reads the selected option value or null for no selection.</param>
    /// <param name="setValue">Writes a user-selected option value or null back to the model.</param>
    /// <returns>A subscription that synchronises the selected option value using ordinal string comparison until disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/>, <paramref name="source"/>, <paramref name="getValue"/> or <paramref name="setValue"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is null or empty.</exception>
    /// <exception cref="InvalidOperationException">Option values are duplicated, a selected value is absent from the current options, or another selection binding is active.</exception>
    public static IDisposable BindSelectedValue<TSource, TItem>(DropDownListBinding<TItem> items,
        TSource source, string propertyName, Func<TSource, string?> getValue, Action<TSource, string?> setValue)
        where TSource : class, INotifyPropertyChanged where TItem : class
        => BindSelectedValue(items, source, propertyName, getValue, setValue, static () => true, null);

    private static IDisposable BindSelectedValue<TSource, TItem>(DropDownListBinding<TItem> items,
        TSource source, string propertyName, Func<TSource, string?> getValue, Action<TSource, string?> setValue,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue);
        items.VerifyUsable();
        DropDownList target = items.Target;
        target.VerifyOwnerThread();
        items.ReserveSelection(valueMode: true);
        var property = new UiBindingProperty<DropDownList, string?>("SelectedIndex",
            list => list.SelectedValue,
            (list, value) =>
            {
                int index = value is null ? -1 : items.FindValue(value);
                if (value is not null && index < 0)
                    throw new InvalidOperationException("The selected option value is not present in the current DropDownList binding.");
                list.SelectedIndex = index;
            }, list => list.SelectionRevision,
            (list, changed) => SubscribeDropDownSelection(list, changed));
        try
        {
            IDisposable connected = BindDropDownSelection(target, property, source, propertyName, getValue, setValue,
                ownerCurrent, onFault, static (left, right) => string.Equals(left, right, StringComparison.Ordinal));
            return items.AttachSelection(connected);
        }
        catch
        {
            items.ReleaseSelection();
            throw;
        }
    }

    /// <summary>Connects generated selected-item binding code to its current form model.</summary>
    /// <typeparam name="TSource">The notifying form model type.</typeparam>
    /// <typeparam name="TItem">The reference type of each bound option.</typeparam>
    /// <param name="items">The live option binding for the DropDownList.</param>
    /// <param name="source">The model that owns the selected item property.</param>
    /// <param name="propertyName">The selected-item property name used for change notifications and binding faults.</param>
    /// <param name="getValue">Reads the selected item or null for no selection.</param>
    /// <param name="setValue">Writes a user-selected item or null to the model.</param>
    /// <param name="ownerCurrent">Reports whether this generated binding still belongs to its form.</param>
    /// <param name="onFault">Receives operational binding faults, or null to rethrow them.</param>
    /// <returns>A subscription that synchronises the selected item until disposed.</returns>
    /// <exception cref="ArgumentNullException">A required object or delegate is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is null or empty.</exception>
    /// <exception cref="InvalidOperationException">The selected item is absent from current options, the target already has a selection binding, or this binding is no longer active.</exception>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindSelectedItemOwned<TSource, TItem>(DropDownListBinding<TItem> items,
        TSource source, string propertyName, Func<TSource, TItem?> getValue, Action<TSource, TItem?> setValue,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(ownerCurrent);
        return BindSelectedItem(items, source, propertyName, getValue, setValue, ownerCurrent, onFault);
    }

    /// <summary>Connects generated selected-value binding code to its current form model.</summary>
    /// <typeparam name="TSource">The notifying form model type.</typeparam>
    /// <typeparam name="TItem">The reference type of each bound option.</typeparam>
    /// <param name="items">The live option binding for the DropDownList. Every option value must be unique.</param>
    /// <param name="source">The model that owns the selected value property.</param>
    /// <param name="propertyName">The selected-value property name used for change notifications and binding faults.</param>
    /// <param name="getValue">Reads the selected option value or null for no selection.</param>
    /// <param name="setValue">Writes a user-selected option value or null to the model.</param>
    /// <param name="ownerCurrent">Reports whether this generated binding still belongs to its form.</param>
    /// <param name="onFault">Receives operational binding faults, or null to rethrow them.</param>
    /// <returns>A subscription that synchronises the selected option value using ordinal string comparison until disposed.</returns>
    /// <exception cref="ArgumentNullException">A required object or delegate is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is null or empty.</exception>
    /// <exception cref="InvalidOperationException">Option values are duplicated, a selected value is absent from current options, the target already has a selection binding, or this binding is no longer active.</exception>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindSelectedValueOwned<TSource, TItem>(DropDownListBinding<TItem> items,
        TSource source, string propertyName, Func<TSource, string?> getValue, Action<TSource, string?> setValue,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(ownerCurrent);
        return BindSelectedValue(items, source, propertyName, getValue, setValue, ownerCurrent, onFault);
    }

    private static Action SubscribeDropDownSelection(DropDownList target, Action changed)
    {
        EventHandler<DropDownListSelectionChangedEventArgs> handler = (_, _) => changed();
        target.OwnerSelectionChanged += handler;
        return () => target.OwnerSelectionChanged -= handler;
    }

    private static IDisposable BindDropDownSelection<TSource, TValue>(DropDownList target,
        UiBindingProperty<DropDownList, TValue> property, TSource source, string propertyName,
        Func<TSource, TValue> getValue, Action<TSource, TValue> setValue, Func<bool> ownerCurrent,
        Action<UiBindingFault>? onFault, Func<TValue, TValue, bool> valuesEqual)
        where TSource : class, INotifyPropertyChanged
    {
        var reporter = onFault is null ? null : new UiBindingFaultReporter(target, propertyName, onFault);
        var binding = new TwoWayBinding<TSource, TValue, DropDownList>(target, property, source,
            propertyName, getValue, setValue, ownerCurrent, reporter, valuesEqual);
        return Start(binding, binding.Connect, reporter);
    }
}

/// <summary>Owns one DropDownList option binding and maps its current options to source items.</summary>
/// <typeparam name="TItem">The reference type of each source item.</typeparam>
public sealed class DropDownListBinding<TItem> : IDisposable where TItem : class
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly DropDownList _target;
    private DropDownListCollectionBinding<TItem>? _binding;
    private IDisposable? _selection;
    internal event Action? Disconnected;

    internal DropDownListBinding(DropDownList target, DropDownListCollectionBinding<TItem> binding)
    {
        _target = target;
        _binding = binding;
        binding.Disconnected = OnUnderlyingDisconnect;
    }

    internal DropDownList Target => _target;
    internal void VerifyUsable()
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_target.IsDisposed || _binding is null, this);
    }

    /// <summary>Gets the source item for a currently published option index.</summary>
    /// <remarks>This lookup uses the current collection snapshot and leaves the selection unchanged.</remarks>
    /// <param name="optionIndex">The zero-based option index.</param>
    /// <param name="item">The mapped item if the index belongs to the current option snapshot.</param>
    /// <returns><see langword="true"/> when the option index is present in the current snapshot.</returns>
    /// <exception cref="InvalidOperationException">Called from a thread other than the one that created the binding.</exception>
    /// <exception cref="ObjectDisposedException">The binding or its target DropDownList is no longer active.</exception>
    public bool TryGetItem(int optionIndex, out TItem? item)
    {
        VerifyUsable();
        return _binding!.TryGetItem(optionIndex, out item);
    }

    internal int FindItem(TItem item) { VerifyUsable(); return _binding!.FindItem(item); }
    internal int FindValue(string value) { VerifyUsable(); return _binding!.FindValue(value); }

    internal void ReserveSelection(bool valueMode)
    {
        VerifyUsable();
        if (_selection is not null) throw new InvalidOperationException("A DropDownList binding can have only one selection binding.");
        _binding!.SelectMode(valueMode);
    }

    internal IDisposable AttachSelection(IDisposable selection)
    {
        _selection = selection;
        return new SelectionLease(this, selection);
    }

    internal void ReleaseSelection()
    {
        _selection = null;
        _binding?.ClearSelectionMode();
    }

    private void OnUnderlyingDisconnect()
    {
        IDisposable? selection = _selection;
        _selection = null;
        _binding = null;
        Action? disconnected = Disconnected;
        Disconnected = null;
        List<Exception>? errors = null;
        try { selection?.Dispose(); }
        catch (Exception error) { (errors ??= []).Add(error); }
        try { disconnected?.Invoke(); }
        catch (Exception error) { (errors ??= []).Add(error); }
        if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("DropDownList binding retirement failed.", errors);
    }

    /// <summary>Removes source subscriptions and leaves the current options displayed.</summary>
    /// <exception cref="InvalidOperationException">Called from a thread other than the one that created the binding.</exception>
    public void Dispose()
    {
        VerifyThread();
        _binding?.Dispose();
    }

    private void VerifyThread()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("A DropDownList binding must be used from its creating UI thread.");
    }

    private sealed class SelectionLease : IDisposable
    {
        private DropDownListBinding<TItem>? _owner;
        private IDisposable? _selection;
        internal SelectionLease(DropDownListBinding<TItem> owner, IDisposable selection)
        {
            _owner = owner;
            _selection = selection;
        }
        public void Dispose()
        {
            DropDownListBinding<TItem>? owner = _owner;
            IDisposable? selection = _selection;
            if (owner is null || selection is null) return;
            owner.VerifyThread();
            _owner = null;
            _selection = null;
            owner.ReleaseSelection();
            selection.Dispose();
        }
    }
}

internal sealed class DropDownListCollectionBinding<TItem>
    where TItem : class
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly DropDownList _target;
    private readonly Func<TItem, DropDownOption> _projection;
    private readonly object? _modelSource;
    private readonly string? _modelPropertyName;
    private readonly Func<IReadOnlyList<TItem>>? _getBoundItems;
    private readonly Func<bool>? _ownerCurrent;
    private readonly UiBindingFaultReporter? _reporter;
    private IReadOnlyList<TItem>? _source;
    private INotifyCollectionChanged? _collection;
    private NotifyCollectionChangedEventHandler? _collectionChanged;
    private readonly Dictionary<TItem, PropertyChangedEventHandler> _itemHandlers = new(ReferenceEqualityComparer.Instance);
    private TItem[] _items = [];
    private IDisposable? _targetDisposal;
    private bool _active = true;
    private bool _refreshing;
    private bool _pending;
    private bool? _valueSelection;
    private Action? _disconnected;
    private PropertyChangedEventHandler? _modelChanged;
    private bool _modelSubscriptionAttempted;

    internal DropDownListCollectionBinding(DropDownList target, IReadOnlyList<TItem> source,
        Func<TItem, DropDownOption> projection, object? modelSource = null, string? modelPropertyName = null,
        Func<IReadOnlyList<TItem>>? getBoundItems = null, Func<bool>? ownerCurrent = null,
        Action<UiBindingFault>? onFault = null, UiBindingFaultReporter? reporter = null)
    {
        _target = target;
        _source = source;
        _projection = projection;
        _modelSource = modelSource;
        _modelPropertyName = modelPropertyName;
        _getBoundItems = getBoundItems;
        _ownerCurrent = ownerCurrent;
        _reporter = reporter ?? (onFault is null ? null : new UiBindingFaultReporter(target, modelPropertyName ?? "Items", onFault));
    }

    public Action? Disconnected { get => _disconnected; set => _disconnected = value; }

    internal void Connect()
    {
        VerifyThread();
        _target.ReserveItemsBinding(this);
        try
        {
            _targetDisposal = _target.RegisterBeforeDisposeCallback(Disconnect);
            AttachSource(_source!);
            if (!_active || _ownerCurrent?.Invoke() == false) throw new ObjectDisposedException(_target.GetType().Name);
            Refresh();
            if (_modelSource is INotifyPropertyChanged notifying)
            {
                if (!_active) throw new ObjectDisposedException(_target.GetType().Name);
                PropertyChangedEventHandler modelChanged = OnModelChanged;
                _modelChanged = modelChanged;
                _modelSubscriptionAttempted = true;
                notifying.PropertyChanged += modelChanged;
                if (!_active)
                {
                    notifying.PropertyChanged -= modelChanged;
                    throw new ObjectDisposedException(_target.GetType().Name);
                }
            }
            if (_ownerCurrent?.Invoke() == false) throw new ObjectDisposedException("DropDownList binding");
        }
        catch (Exception setupError)
        {
            try { Disconnect(); }
            catch (Exception cleanupError)
            {
                throw new AggregateException("DropDownList binding setup and cleanup both failed.", setupError, cleanupError);
            }
            if (_reporter is not null) _reporter.Rethrow(setupError, UiBindingFaultDirection.Setup);
            ExceptionDispatchInfo.Capture(setupError).Throw();
            throw;
        }
    }

    internal void ReplaceSource(IReadOnlyList<TItem> source)
    {
        VerifyThread();
        if (!_active) return;
        if (ReferenceEquals(_source, source))
        {
            Refresh();
            return;
        }
        DetachSource();
        _source = source;
        AttachSource(source);
        Refresh();
    }

    private void AttachSource(IReadOnlyList<TItem> source)
    {
        if (source is not INotifyCollectionChanged notifications) return;
        _collection = notifications;
        _collectionChanged = OnCollectionChanged;
        NotifyCollectionChangedEventHandler handler = _collectionChanged;
        try { notifications.CollectionChanged += handler; }
        catch (Exception addError)
        {
            _collection = null;
            _collectionChanged = null;
            try { notifications.CollectionChanged -= handler; }
            catch (Exception cleanupError)
            {
                throw new AggregateException("DropDownList collection subscription and cleanup both failed.", addError, cleanupError);
            }
            ExceptionDispatchInfo.Capture(addError).Throw();
            throw;
        }
        if (!_active)
        {
            notifications.CollectionChanged -= handler;
            _collection = null;
            _collectionChanged = null;
        }
    }

    private void DetachSource()
    {
        INotifyCollectionChanged? collection = _collection;
        NotifyCollectionChangedEventHandler? handler = _collectionChanged;
        _collection = null;
        _collectionChanged = null;
        List<Exception>? errors = null;
        if (collection is not null && handler is not null)
        {
            try { collection.CollectionChanged -= handler; }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        foreach ((TItem item, PropertyChangedEventHandler changed) in _itemHandlers.ToArray())
        {
            if (item is not INotifyPropertyChanged notifying) continue;
            try { notifying.PropertyChanged -= changed; }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        _itemHandlers.Clear();
        if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("DropDownList source subscription cleanup failed.", errors);
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        VerifyThread();
        if (!IsCurrentSourceNotification(sender, _collection)) return;
        try { Refresh(); }
        catch (Exception error) { ReportFault(error); }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs args)
    {
        VerifyThread();
        if (!_active || _ownerCurrent?.Invoke() == false || sender is not TItem item || !_itemHandlers.ContainsKey(item)) return;
        try { Refresh(); }
        catch (Exception error) { ReportFault(error); }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        VerifyThread();
        if (!_active) return;
        if (_ownerCurrent?.Invoke() == false) return;
        if (args.PropertyName is not (null or "") &&
            !StringComparer.Ordinal.Equals(args.PropertyName, _modelPropertyName)) return;
        try
        {
            IReadOnlyList<TItem> items = _getBoundItems!()
                ?? throw new InvalidOperationException("The bound DropDownList collection getter returned null.");
            ReplaceSource(items);
        }
        catch (Exception error) { ReportFault(error); }
    }

    private void ReportFault(Exception error)
    {
        if (_reporter is null) ExceptionDispatchInfo.Capture(error).Throw();
        _reporter.Rethrow(error, UiBindingFaultDirection.ModelToTarget);
    }

    private void Refresh()
    {
        if (!_active) return;
        if (_refreshing) { _pending = true; return; }
        _refreshing = true;
        try
        {
            for (int pass = 0; pass < 32; pass++)
            {
                _pending = false;
                IReadOnlyList<TItem> source = _source!;
                TItem[] items = source.ToArray();
                if (items.Any(item => item is null))
                    throw new InvalidOperationException("A DropDownList binding cannot contain null items.");
                if (!IsCurrentSource(source)) continue;

                HashSet<TItem> addedSubscriptions = AddItemSubscriptions(items);
                bool subscriptionsPublished = false;
                bool stagedSubscriptionsRemoved = false;
                try
                {
                    if (_pending || !IsCurrentSource(source)) continue;

                    DropDownOption[] options = new DropDownOption[items.Length];
                    for (int i = 0; i < items.Length; i++)
                    {
                        if (!IsCurrentSource(source)) break;
                        options[i] = _projection(items[i])
                            ?? throw new InvalidOperationException("The DropDownList option projection returned null.");
                    }
                    if (!IsCurrentSource(source)) continue;
                    ValidateValues(options);
                    int selected = FindReplacementSelection(items, options);
                    bool changed = !SameItems(_items, items) || !SameOptions(options);
                    if (changed)
                    {
                        bool applied = _target.ReplaceBoundOptions(this, options, selected, () =>
                        {
                            if (!IsCurrentSource(source)) return (false, false);
                            bool mappingChanged = !SameItems(_items, items);
                            _items = items;
                            return (true, mappingChanged);
                        });
                        if (!applied)
                        {
                            if (_active && (_pending || !ReferenceEquals(_source, source) || _ownerCurrent?.Invoke() == false))
                                continue;
                            return;
                        }
                        subscriptionsPublished = true;
                        if (!_active) return;
                        RemoveStaleItemSubscriptions(items);
                    }
                    else
                    {
                        if (_target.SelectedIndex != selected)
                            _target.SelectedIndex = selected;
                        if (_pending || !IsCurrentSource(source)) continue;
                        subscriptionsPublished = true;
                        RemoveStaleItemSubscriptions(items);
                    }
                    if (!_pending) return;
                }
                catch (Exception updateError)
                {
                    if (!subscriptionsPublished)
                    {
                        if (IsCurrentSource(source))
                        {
                            subscriptionsPublished = true;
                            try { RemoveStaleItemSubscriptions(items); }
                            catch (Exception cleanupError)
                            {
                                throw new AggregateException("DropDownList projection and stale subscription cleanup both failed.", updateError, cleanupError);
                            }
                        }
                    }
                    if (!subscriptionsPublished)
                    {
                        try
                        {
                            RemoveItemSubscriptions(addedSubscriptions);
                            stagedSubscriptionsRemoved = true;
                        }
                        catch (Exception cleanupError)
                        {
                            throw new AggregateException("DropDownList projection and subscription cleanup both failed.", updateError, cleanupError);
                        }
                    }
                    ExceptionDispatchInfo.Capture(updateError).Throw();
                    throw;
                }
                finally
                {
                    if (!subscriptionsPublished && !stagedSubscriptionsRemoved)
                        RemoveItemSubscriptions(addedSubscriptions);
                }
            }
            throw new InvalidOperationException("The DropDownList binding did not settle within 32 updates.");
        }
        finally { _refreshing = false; _pending = false; }
    }

    private int FindReplacementSelection(TItem[] items, DropDownOption[] options)
    {
        int currentIndex = _target.SelectedIndex;
        if (currentIndex < 0) return -1;
        if (_valueSelection == true)
        {
            string currentValue = _target.SelectedValue!;
            for (int i = 0; i < options.Length; i++)
                if (string.Equals(options[i].Value, currentValue, StringComparison.Ordinal)) return i;
            return -1;
        }
        TItem? current = currentIndex < _items.Length ? _items[currentIndex] : null;
        if (current is null) return -1;
        if (currentIndex < items.Length && ReferenceEquals(items[currentIndex], current)) return currentIndex;
        for (int i = 0; i < items.Length; i++)
            if (ReferenceEquals(items[i], current)) return i;
        return -1;
    }

    private void ValidateValues(DropDownOption[] options)
    {
        if (_valueSelection != true) return;
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (DropDownOption option in options)
            if (!values.Add(option.Value))
                throw new InvalidOperationException("DropDownList option values must be unique for selected-value binding.");
    }

    private HashSet<TItem> AddItemSubscriptions(TItem[] items)
    {
        var added = new HashSet<TItem>(ReferenceEqualityComparer.Instance);
        var next = new HashSet<TItem>(items, ReferenceEqualityComparer.Instance);
        foreach (TItem item in next)
        {
            if (item is not INotifyPropertyChanged notifying) continue;
            if (_itemHandlers.ContainsKey(item)) continue;
            PropertyChangedEventHandler handler = OnItemChanged;
            _itemHandlers.Add(item, handler);
            try { notifying.PropertyChanged += handler; }
            catch (Exception addError)
            {
                _itemHandlers.Remove(item);
                List<Exception> errors = [addError];
                try { notifying.PropertyChanged -= handler; }
                catch (Exception cleanupError) { errors.Add(cleanupError); }
                try { RemoveItemSubscriptions(added); }
                catch (Exception cleanupError) { errors.Add(cleanupError); }
                if (errors.Count > 1) throw new AggregateException("DropDownList item subscription and cleanup both failed.", errors);
                ExceptionDispatchInfo.Capture(addError).Throw();
                throw;
            }
            added.Add(item);
            if (!_active)
            {
                RemoveItemSubscriptions(added);
                throw new ObjectDisposedException(_target.GetType().Name);
            }
        }
        return added;
    }

    private void RemoveStaleItemSubscriptions(TItem[] items)
    {
        var current = new HashSet<TItem>(items, ReferenceEqualityComparer.Instance);
        List<Exception>? errors = null;
        foreach (TItem item in _itemHandlers.Keys.Where(item => !current.Contains(item)).ToArray())
        {
            PropertyChangedEventHandler handler = _itemHandlers[item];
            _itemHandlers.Remove(item);
            if (item is INotifyPropertyChanged notifying)
            {
                try { notifying.PropertyChanged -= handler; }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
        }
        ThrowCleanupErrors(errors, "DropDownList stale item subscription cleanup failed.");
    }

    private void RemoveItemSubscriptions(HashSet<TItem> items)
    {
        List<Exception>? errors = null;
        foreach (TItem item in items)
        {
            if (!_itemHandlers.Remove(item, out PropertyChangedEventHandler? handler)) continue;
            if (item is INotifyPropertyChanged notifying)
            {
                try { notifying.PropertyChanged -= handler; }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
        }
        ThrowCleanupErrors(errors, "DropDownList staged item subscription cleanup failed.");
    }

    private static void ThrowCleanupErrors(List<Exception>? errors, string message)
    {
        if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException(message, errors);
    }

    private bool IsCurrentSource(IReadOnlyList<TItem> source) =>
        _active && !_pending && ReferenceEquals(_source, source) && _ownerCurrent?.Invoke() != false &&
        _target.IsItemsBindingCurrent(this);

    private bool IsCurrentSourceNotification(object? sender, INotifyCollectionChanged? collection) =>
        _active && ReferenceEquals(sender, collection) && _ownerCurrent?.Invoke() != false &&
        ReferenceEquals(collection, _collection);

    public bool TryGetItem(int index, out TItem? item)
    {
        VerifyThread();
        if (_active && (uint)index < (uint)_items.Length) { item = _items[index]; return true; }
        item = null;
        return false;
    }

    public int FindItem(TItem item)
    {
        VerifyThread();
        int selected = _target.SelectedIndex;
        if ((uint)selected < (uint)_items.Length && ReferenceEquals(_items[selected], item)) return selected;
        for (int i = 0; i < _items.Length; i++) if (ReferenceEquals(_items[i], item)) return i;
        return -1;
    }

    public int FindValue(string value)
    {
        VerifyThread();
        IReadOnlyList<DropDownOption> options = _target.Options;
        for (int i = 0; i < options.Count; i++)
            if (string.Equals(options[i].Value, value, StringComparison.Ordinal)) return i;
        return -1;
    }

    public void ValidateUniqueValues()
    {
        VerifyThread();
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (DropDownOption option in _target.Options)
            if (!values.Add(option.Value))
                throw new InvalidOperationException("DropDownList option values must be unique for selected-value binding.");
    }

    public void SelectMode(bool valueMode)
    {
        VerifyThread();
        if (_valueSelection is not null) throw new InvalidOperationException("A DropDownList binding can have only one selection binding.");
        if (valueMode) ValidateUniqueValues();
        _valueSelection = valueMode;
    }

    public void ClearSelectionMode()
    {
        VerifyThread();
        _valueSelection = null;
    }

    public void Dispose() => Disconnect();

    private void Disconnect()
    {
        VerifyThread();
        if (!_active) return;
        _active = false;
        Action? disconnected = _disconnected;
        _disconnected = null;
        List<Exception>? errors = null;
        try { disconnected?.Invoke(); }
        catch (Exception error) { (errors ??= []).Add(error); }
        try { _targetDisposal?.Dispose(); }
        catch (Exception error) { (errors ??= []).Add(error); }
        _targetDisposal = null;
        if (_modelSubscriptionAttempted && _modelSource is INotifyPropertyChanged notifying && _modelChanged is { } modelChanged)
        {
            try { notifying.PropertyChanged -= modelChanged; }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        _modelSubscriptionAttempted = false;
        _modelChanged = null;
        try { DetachSource(); }
        catch (Exception error) { (errors ??= []).Add(error); }
        _source = null;
        _items = [];
        try { _target.ReleaseItemsBinding(this); }
        catch (Exception error) { (errors ??= []).Add(error); }
        if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("DropDownList binding cleanup failed.", errors);
    }

    private static bool SameItems(TItem[] left, TItem[] right) => left.Length == right.Length &&
        left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

    private bool SameOptions(DropDownOption[] candidate)
    {
        IReadOnlyList<DropDownOption> current = _target.Options;
        if (current.Count != candidate.Length) return false;
        for (int i = 0; i < candidate.Length; i++)
            if (!string.Equals(current[i].Text, candidate[i].Text, StringComparison.Ordinal) ||
                !string.Equals(current[i].Value, candidate[i].Value, StringComparison.Ordinal)) return false;
        return true;
    }

    private void VerifyThread()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("A DropDownList binding can only be used from its creating UI thread.");
    }
}
