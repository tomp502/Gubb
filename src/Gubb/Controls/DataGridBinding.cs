using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.ExceptionServices;

namespace Gubb.Controls;

/// <summary>Describes how one DataGrid column reads and optionally edits a typed model value.</summary>
/// <typeparam name="TItem">The reference type of each model row.</typeparam>
public sealed class DataGridColumnBinding<TItem> where TItem : class
{
    private readonly Func<TItem, object?> _read;
    private readonly Func<TItem, string> _formatItem;
    private readonly Func<object?, string> _format;
    private readonly Func<object?, object?, bool> _valuesEqual;
    private readonly Action<TItem, object?>? _write;
    private readonly Func<string, (object? Value, string? Error)>? _parse;

    private DataGridColumnBinding(Func<TItem, object?> read, Func<TItem, string> formatItem,
        Func<object?, string> format,
        Func<object?, object?, bool> valuesEqual, Action<TItem, object?>? write,
        Func<string, (object? Value, string? Error)>? parse)
    {
        _read = read;
        _formatItem = formatItem;
        _format = format;
        _valuesEqual = valuesEqual;
        _write = write;
        _parse = parse;
    }

    /// <summary>Creates a read-only column from one typed model property and a display formatter.</summary>
    /// <typeparam name="TValue">The type of the model property.</typeparam>
    /// <param name="property">The typed property read from each row.</param>
    /// <param name="formatter">Converts the property value to the text shown in the cell.</param>
    /// <returns>A column definition that cannot write to the model.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> or <paramref name="formatter"/> is null.</exception>
    public static DataGridColumnBinding<TItem> ReadOnly<TValue>(UiSourceProperty<TItem, TValue> property,
        Func<TValue, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(formatter);
        return new(item => property.Getter(item), item => formatter(property.Getter(item)), value => formatter((TValue)value!),
            static (left, right) => EqualityComparer<TValue>.Default.Equals((TValue)left!, (TValue)right!), null, null);
    }

    /// <summary>Creates an editable column from one typed model property, formatter and text parser.</summary>
    /// <typeparam name="TValue">The type of the model property.</typeparam>
    /// <param name="property">The typed property read and updated for each row.</param>
    /// <param name="formatter">Converts the property value to the text shown in the cell and editor.</param>
    /// <param name="parser">Converts editor text to a value. Return a null or empty error to accept it, or a message to leave the draft available for correction.</param>
    /// <returns>A column definition that can commit values parsed from the editor.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="property"/>, <paramref name="formatter"/> or <paramref name="parser"/> is null.</exception>
    public static DataGridColumnBinding<TItem> Editable<TValue>(UiWritableSourceProperty<TItem, TValue> property,
        Func<TValue, string> formatter, Func<string, (TValue Value, string? Error)> parser)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(formatter);
        ArgumentNullException.ThrowIfNull(parser);
        return new(item => property.Getter(item), item => formatter(property.Getter(item)), value => formatter((TValue)value!),
            static (left, right) => EqualityComparer<TValue>.Default.Equals((TValue)left!, (TValue)right!),
            (item, value) => property.Setter(item, (TValue)value!), text =>
            {
                (TValue value, string? error) = parser(text);
                return (value, error);
            });
    }

    /// <summary>Copies column definitions as read-only definitions, retaining their getters and formatters.</summary>
    /// <param name="definitions">The ordered definitions to copy.</param>
    /// <returns>An immutable list whose definitions cannot edit their model properties.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definitions"/> is null.</exception>
    /// <exception cref="ArgumentException">A definition in the list is null.</exception>
    public static IReadOnlyList<DataGridColumnBinding<TItem>> ReadOnly(
        IReadOnlyList<DataGridColumnBinding<TItem>> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var copy = new DataGridColumnBinding<TItem>[definitions.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            DataGridColumnBinding<TItem> definition = definitions[index] ??
                throw new ArgumentException("A DataGrid column definition cannot be null.", nameof(definitions));
            copy[index] = definition._write is null ? definition :
                new(definition._read, definition._formatItem, definition._format, definition._valuesEqual, null, null);
        }
        return Array.AsReadOnly(copy);
    }

    internal bool IsWritable => _write is not null;

    internal object? ReadValue(TItem item) => _read(item);

    internal string FormatItem(TItem item) => _formatItem(item) ??
        throw new InvalidOperationException("The DataGrid column formatter returned null.");

    internal string FormatValue(object? value) => _format(value) ??
        throw new InvalidOperationException("The DataGrid column formatter returned null.");

    internal bool ValuesEqual(object? left, object? right) => _valuesEqual(left, right);

    internal (bool Accepted, object? Value, string? Error) Parse(string text)
    {
        if (_parse is null) return (false, null, "This DataGrid column is read-only.");
        (object? value, string? error) = _parse(text);
        return (string.IsNullOrEmpty(error), value, error);
    }

    internal void WriteValue(TItem item, object? value) =>
        (_write ?? throw new InvalidOperationException("This DataGrid column is read-only."))(item, value);
}

/// <summary>Owns the live model rows and optional selection binding for one DataGrid.</summary>
/// <typeparam name="TItem">The reference type of each model row.</typeparam>
public sealed class DataGridBinding<TItem> : IDisposable where TItem : class
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private UiBinding.DataGridItemsBinding<TItem>? _binding;
    private object? _selectionBinding;
    internal event Action? Disconnected;

    internal DataGridBinding(DataGrid target, UiBinding.DataGridItemsBinding<TItem> binding)
    {
        Target = target;
        _binding = binding;
        binding.Disconnected = OnUnderlyingDisconnect;
        if (!binding.IsActive) OnUnderlyingDisconnect();
    }

    internal DataGrid Target { get; }
    internal bool IsCurrent => _binding is { IsActive: true } binding && binding.IsCurrent;
    internal bool HasRowKey => _binding?.HasRowKey == true;

    internal void VerifyUsable()
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(!IsCurrent, this);
    }

    internal void ReserveSelection(object selection, bool byItem)
    {
        VerifyUsable();
        if (_selectionBinding is not null)
            throw new InvalidOperationException("A DataGrid can have only one active bound selection.");
        _selectionBinding = selection;
        _binding!.SetSelectionMode(selection, byItem);
    }

    internal bool IsSelectionCurrent(object selection) => ReferenceEquals(_selectionBinding, selection) && IsCurrent;

    internal void ReleaseSelection(object selection)
    {
        if (ReferenceEquals(_selectionBinding, selection))
        {
            _selectionBinding = null;
            _binding?.ClearSelectionMode(selection);
        }
    }

    internal TItem? GetSelectedItem() => _binding?.GetSelectedItem();

    internal void SelectItem(TItem? item)
    {
        VerifyUsable();
        _binding!.SelectItem(item);
    }

    internal string? GetSelectedRowKey() => Target.GetSelectedBoundRowKey(_binding!);

    internal void SelectRowKey(string? key)
    {
        VerifyUsable();
        Target.SelectBoundRowKey(_binding!, key);
    }

    internal void OnUnderlyingDisconnect()
    {
        _binding = null;
        _selectionBinding = null;
        Action? disconnected = Disconnected;
        Disconnected = null;
        disconnected?.Invoke();
    }

    /// <summary>Removes model and selection subscriptions while leaving the current rows visible.</summary>
    /// <exception cref="InvalidOperationException">The binding is disposed from a thread other than the one that created it.</exception>
    public void Dispose()
    {
        VerifyThread();
        _binding?.Dispose();
    }

    private void VerifyThread()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("A DataGrid binding can only be accessed from its creating UI thread.");
    }
}

internal sealed record DataGridBoundRow(object Item, string? Key, string[] Values, object? RowIdentity);

internal interface IDataGridItemsOwner
{
    bool IsActive { get; }
    int ColumnCount { get; }
    bool SelectsByItem { get; }
    void SetSelectionMode(object reservation, bool byItem);
    void ClearSelectionMode(object reservation);
    bool IsColumnWritable(int column);
    void BeginEdit(object row, int column);
    void CancelEdit(object row, int column);
    DataGridBoundEditResult TryCommitEdit(object row, int column, string text, Func<bool> isCurrent);
    void AfterEditEnded();
    void Detach();
}

internal readonly record struct DataGridBoundEditResult(bool Accepted, string? Error, string DisplayText, bool DisplayChanged);

public static partial class UiBinding
{
    /// <summary>Binds typed rows and ordered column definitions to a DataGrid.</summary>
    /// <remarks>A row key lets the grid reuse a row when a new model object has the same key. Once bound, the grid defers a refresh that would remove or replace the item being edited until the edit ends. Notifying row objects can update their cells in place.</remarks>
    /// <typeparam name="TItem">The reference type of each model row.</typeparam>
    /// <param name="target">The DataGrid that displays the rows.</param>
    /// <param name="source">The current ordered rows. Implement <see cref="INotifyCollectionChanged"/> to publish collection changes.</param>
    /// <param name="columns">One definition per visual DataGrid column, in display order.</param>
    /// <param name="rowKey">An optional selector for non-empty, unique keys used to retain row identity when row objects are replaced.</param>
    /// <returns>The binding that owns row and row-property subscriptions. Dispose it to stop updates and keep the displayed rows.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target"/>, <paramref name="source"/> or <paramref name="columns"/> is null.</exception>
    /// <exception cref="ArgumentException">The column definitions are empty, contain null entries, or do not match the DataGrid's visual columns.</exception>
    /// <exception cref="InvalidOperationException">A source row is null, a row key is empty or duplicated, the grid already has an items binding, a pending edit prevents the first row replacement, or repeated updates fail to settle.</exception>
    public static DataGridBinding<TItem> BindItems<TItem>(DataGrid target, IReadOnlyList<TItem> source,
        IReadOnlyList<DataGridColumnBinding<TItem>> columns, Func<TItem, string>? rowKey = null)
        where TItem : class
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(columns);
        target.VerifyOwnerThread();
        DataGridItemsBinding<TItem> binding = new(target, source, columns, rowKey);
        Start(binding, binding.Connect, binding.FaultReporter);
        return new DataGridBinding<TItem>(target, binding);
    }

    /// <summary>Connects generated DataGrid item access to the current collection on its form model.</summary>
    /// <typeparam name="TSource">The notifying form model type.</typeparam>
    /// <typeparam name="TItem">The reference type of each model row.</typeparam>
    /// <param name="target">The DataGrid that displays the rows.</param>
    /// <param name="source">The form model that owns the collection property.</param>
    /// <param name="propertyName">The collection property name used for change notifications and binding faults.</param>
    /// <param name="getItems">Reads the current collection from the model.</param>
    /// <param name="columns">One definition per visual DataGrid column, in display order.</param>
    /// <param name="rowKey">An optional selector for non-empty, unique keys used to retain row identity when row objects are replaced.</param>
    /// <param name="ownerCurrent">Reports whether this generated binding still belongs to its form.</param>
    /// <param name="onFault">Receives operational binding faults, or null to rethrow them.</param>
    /// <returns>The live row binding. Dispose it to stop updates and keep the displayed rows.</returns>
    /// <exception cref="ArgumentNullException">A required object or delegate is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is null or empty, or the column definitions do not match the visual columns.</exception>
    /// <exception cref="InvalidOperationException">The collection getter returns null, row keys are invalid, the DataGrid already has an items binding, or source changes do not settle within bounded refresh work.</exception>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static DataGridBinding<TItem> BindItemsOwned<TSource, TItem>(DataGrid target, TSource source,
        string propertyName, Func<TSource, IReadOnlyList<TItem>> getItems,
        IReadOnlyList<DataGridColumnBinding<TItem>> columns, Func<TItem, string>? rowKey,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getItems);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(ownerCurrent);
        target.VerifyOwnerThread();
        DataGridItemsBinding<TItem> binding = new(target, source, propertyName,
            model => getItems((TSource)model), columns, rowKey,
            ownerCurrent, onFault);
        Start(binding, binding.Connect, binding.FaultReporter);
        return new DataGridBinding<TItem>(target, binding);
    }

    /// <summary>Binds a model's nullable selected row object to one live DataGrid items binding.</summary>
    /// <typeparam name="TSource">The notifying form model type.</typeparam>
    /// <typeparam name="TItem">The model row type.</typeparam>
    /// <param name="items">The live row binding for the DataGrid.</param>
    /// <param name="source">The model that owns the selected row property.</param>
    /// <param name="property">The writable selected-row property. Its value must be null or an item in the bound rows.</param>
    /// <returns>A subscription that synchronises the selected row until disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/>, <paramref name="source"/> or <paramref name="property"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The selected row is not present in the current rows, a row edit prevents selection, or the binding is no longer active.</exception>
    public static IDisposable BindSelectedItem<TSource, TItem>(DataGridBinding<TItem> items, TSource source,
        UiWritableSourceProperty<TSource, TItem?> property)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(property);
        return BindSelectedItemOwned(items, source, property.Name, property.Getter, property.Setter,
            static () => true, null);
    }

    /// <summary>Binds a model's nullable selected row key to one live DataGrid items binding.</summary>
    /// <typeparam name="TSource">The notifying form model type.</typeparam>
    /// <typeparam name="TItem">The model row type.</typeparam>
    /// <param name="items">The live row binding with a row-key selector.</param>
    /// <param name="source">The model that owns the selected key property.</param>
    /// <param name="property">The writable nullable selected-row-key property.</param>
    /// <returns>A subscription that synchronises selection by ordinal key comparison until disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/>, <paramref name="source"/> or <paramref name="property"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The row binding has no key selector, the selected key is not present in the current rows, or the binding is no longer active.</exception>
    public static IDisposable BindSelectedRowKey<TSource, TItem>(DataGridBinding<TItem> items, TSource source,
        UiWritableSourceProperty<TSource, string?> property)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(property);
        return BindSelectedRowKeyOwned(items, source, property.Name, property.Getter, property.Setter,
            static () => true, null);
    }

    /// <summary>Connects generated selected-item binding code to a DataGrid's current model row references.</summary>
    /// <typeparam name="TSource">The notifying form model type.</typeparam>
    /// <typeparam name="TItem">The reference type of each model row.</typeparam>
    /// <param name="items">The live row binding for the DataGrid.</param>
    /// <param name="source">The model that owns the selected row property.</param>
    /// <param name="propertyName">The selected-row property name used for change notifications and binding faults.</param>
    /// <param name="getValue">Reads the selected row or null.</param>
    /// <param name="setValue">Writes the selected row or null to the model.</param>
    /// <param name="ownerCurrent">Reports whether this generated binding still belongs to its form.</param>
    /// <param name="onFault">Receives operational binding faults, or null to rethrow them.</param>
    /// <returns>A subscription that synchronises the selected row until disposed.</returns>
    /// <exception cref="ArgumentNullException">A required object or delegate is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is null or empty.</exception>
    /// <exception cref="InvalidOperationException">The selected row is absent from the current source, an edit prevents selection, another selection binding is active, or this binding is no longer active.</exception>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindSelectedItemOwned<TSource, TItem>(DataGridBinding<TItem> items, TSource source,
        string propertyName, Func<TSource, TItem?> getValue, Action<TSource, TItem?> setValue,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue);
        ArgumentNullException.ThrowIfNull(ownerCurrent);
        items.VerifyUsable();
        return BindSelection(items, source, propertyName, getValue, setValue, ownerCurrent, onFault,
            selectedItem: true);
    }

    /// <summary>Connects generated selected-row-key binding code to a DataGrid's current keyed rows.</summary>
    /// <typeparam name="TSource">The notifying form model type.</typeparam>
    /// <typeparam name="TItem">The reference type of each model row.</typeparam>
    /// <param name="items">The live row binding for the DataGrid, configured with a row-key selector.</param>
    /// <param name="source">The model that owns the selected key property.</param>
    /// <param name="propertyName">The selected-key property name used for change notifications and binding faults.</param>
    /// <param name="getValue">Reads the selected key or null.</param>
    /// <param name="setValue">Writes the selected key or null to the model.</param>
    /// <param name="ownerCurrent">Reports whether this generated binding still belongs to its form.</param>
    /// <param name="onFault">Receives operational binding faults, or null to rethrow them.</param>
    /// <returns>A subscription that synchronises selection by ordinal key comparison until disposed.</returns>
    /// <exception cref="ArgumentNullException">A required object or delegate is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is null or empty.</exception>
    /// <exception cref="InvalidOperationException">The row binding has no key selector, the selected key is absent from current rows, an edit prevents selection, or another selection binding is active.</exception>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static IDisposable BindSelectedRowKeyOwned<TSource, TItem>(DataGridBinding<TItem> items, TSource source,
        string propertyName, Func<TSource, string?> getValue, Action<TSource, string?> setValue,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(getValue);
        ArgumentNullException.ThrowIfNull(setValue);
        ArgumentNullException.ThrowIfNull(ownerCurrent);
        items.VerifyUsable();
        if (!items.HasRowKey)
            throw new InvalidOperationException("BindSelectedRowKey requires a row-key selector on BindItems.");
        return BindSelection(items, source, propertyName, getValue, setValue, ownerCurrent, onFault,
            selectedItem: false);
    }

    private static IDisposable BindSelection<TSource, TItem, TValue>(DataGridBinding<TItem> items, TSource source,
        string propertyName, Func<TSource, TValue> getValue, Action<TSource, TValue> setValue,
        Func<bool> ownerCurrent, Action<UiBindingFault>? onFault, bool selectedItem)
        where TSource : class, INotifyPropertyChanged where TItem : class
    {
        var attachment = new DataGridSelectionBindingAttachment<TItem>(items);
        items.ReserveSelection(attachment, selectedItem);
        try
        {
            var property = new UiBindingProperty<DataGrid, TValue>(selectedItem ? "SelectedItem" : "SelectedRowKey",
                grid =>
                {
                    object? selected = selectedItem ? items.GetSelectedItem() : items.GetSelectedRowKey();
                    return (TValue)selected!;
                },
                (grid, value) =>
                {
                    if (selectedItem) items.SelectItem((TItem?)(object?)value);
                    else items.SelectRowKey((string?)(object?)value);
                },
                grid => grid.SelectionRevision,
                (grid, changed) => grid.SubscribeBoundSelection(changed));
            IDisposable binding = BindTwoWayOwned(items.Target, property, source, propertyName, getValue, setValue,
                () => ownerCurrent() && attachment.IsCurrent, onFault);
            attachment.Attach(binding);
            return attachment;
        }
        catch
        {
            attachment.Dispose();
            throw;
        }
    }

    private sealed class DataGridSelectionBindingAttachment<TItem> : IDisposable where TItem : class
    {
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private DataGridBinding<TItem>? _items;
        private IDisposable? _binding;

        internal DataGridSelectionBindingAttachment(DataGridBinding<TItem> items)
        {
            _items = items;
            items.Disconnected += OnItemsDisconnected;
        }

        internal bool IsCurrent => _items?.IsSelectionCurrent(this) == true;

        internal void Attach(IDisposable binding) => _binding = binding;

        private void OnItemsDisconnected() => Dispose();

        public void Dispose()
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new InvalidOperationException("The DataGrid selection binding must be disposed on its creating UI thread.");
            DataGridBinding<TItem>? items = _items;
            _items = null;
            if (items is not null)
            {
                items.Disconnected -= OnItemsDisconnected;
                items.ReleaseSelection(this);
            }
            IDisposable? binding = _binding;
            _binding = null;
            binding?.Dispose();
        }
    }

    internal sealed class DataGridItemsBinding<TItem> : IDataGridItemsOwner, IDisposable where TItem : class
    {
        private sealed record Entry(TItem Item, string? Key, object? RowIdentity);
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private readonly DataGrid _target;
        private IReadOnlyList<TItem>? _source;
        private readonly DataGridColumnBinding<TItem>[] _columns;
        private readonly Func<TItem, string>? _getKey;
        private readonly object? _ownerSource;
        private readonly string? _ownerPropertyName;
        private readonly Func<object, IReadOnlyList<TItem>>? _getOwnedItems;
        private readonly Func<bool>? _ownerCurrent;
        private readonly Action<UiBindingFault>? _onFault;
        private UiBindingFaultReporter? _faultReporter;
        private INotifyCollectionChanged? _collectionSource;
        private NotifyCollectionChangedEventHandler? _collectionChanged;
        private bool _collectionSubscriptionAttempted;
        private bool _collectionSubscriptionInProgress;
        private bool _deferredCollectionUnsubscribe;
        private PropertyChangedEventHandler? _ownerChanged;
        private bool _ownerSubscriptionAttempted;
        private readonly Dictionary<TItem, PropertyChangedEventHandler> _itemHandlers =
            new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<TItem> _writingItems = new(ReferenceEqualityComparer.Instance);
        private List<Entry> _entries = [];
        private object? _selectionReservation;
        private bool _selectsByItem;
        private RowEdit? _rowEdit;
        private bool _active = true;
        private bool _reserved;
        private bool _refreshing;
        private bool _pendingRefresh;
        private bool _structuralRefreshPending;
        private bool _hasPublishedSnapshot;

        private sealed record RowEdit(object RowIdentity, TItem Item, int Column, object? OriginalValue);

        internal DataGridItemsBinding(DataGrid target, IReadOnlyList<TItem> source,
            IReadOnlyList<DataGridColumnBinding<TItem>> columns, Func<TItem, string>? rowKey)
        {
            _target = target;
            _source = source;
            _columns = CopyColumns(columns);
            _getKey = rowKey;
        }

        internal DataGridItemsBinding(DataGrid target, object ownerSource, string ownerPropertyName,
            Func<object, IReadOnlyList<TItem>> getOwnedItems, IReadOnlyList<DataGridColumnBinding<TItem>> columns,
            Func<TItem, string>? rowKey, Func<bool> ownerCurrent, Action<UiBindingFault>? onFault)
        {
            _target = target;
            _ownerSource = ownerSource;
            _ownerPropertyName = ownerPropertyName;
            _getOwnedItems = getOwnedItems;
            _columns = CopyColumns(columns);
            _getKey = rowKey;
            _ownerCurrent = ownerCurrent;
            _onFault = onFault;
            _faultReporter = onFault is null ? null : new UiBindingFaultReporter(target, ownerPropertyName, onFault);
        }

        internal Action? Disconnected { get; set; }
        public bool IsActive => _active;
        public int ColumnCount => _columns.Length;
        public bool SelectsByItem => _selectionReservation is not null && _selectsByItem;
        internal bool HasRowKey => _getKey is not null;
        internal bool IsCurrent => _active && !_target.IsDisposed && IsOwnerCurrent;
        internal UiBindingFaultReporter? FaultReporter => _faultReporter;
        private bool IsOwnerCurrent => _ownerCurrent?.Invoke() ?? true;

        internal void Connect()
        {
            _target.ReserveItemsBinding(this);
            _reserved = true;
            _target.RegisterBoundItemsDisposal(this, Disconnect);
            try
            {
                if (_ownerSource is INotifyPropertyChanged owner)
                {
                    _ownerChanged = OnOwnerChanged;
                    _ownerSubscriptionAttempted = true;
                    owner.PropertyChanged += _ownerChanged;
                }
                if (_ownerSource is not null) RefreshOwnedSource();
                else AttachCollectionSource(_source);
                RequestRefresh();
                if (!_active) throw new ObjectDisposedException(nameof(DataGrid));
                if (!_hasPublishedSnapshot)
                    throw new InvalidOperationException("The DataGrid source cannot replace rows while an edit is pending.");
            }
            catch (Exception setupError)
            {
                try { Disconnect(); }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("DataGrid binding setup and cleanup both failed.", setupError, cleanupError);
                }
                throw;
            }
        }

        private static DataGridColumnBinding<TItem>[] CopyColumns(IReadOnlyList<DataGridColumnBinding<TItem>> columns)
        {
            if (columns.Count == 0) throw new ArgumentException("A DataGrid binding requires one column definition per visual column.", nameof(columns));
            var copy = new DataGridColumnBinding<TItem>[columns.Count];
            for (int index = 0; index < columns.Count; index++)
                copy[index] = columns[index] ?? throw new ArgumentException("A DataGrid column definition cannot be null.", nameof(columns));
            return copy;
        }

        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            VerifyThread();
            if (!_active || !ReferenceEquals(sender, _ownerSource) || !IsChangedProperty(args, _ownerPropertyName)) return;
            try
            {
                RefreshOwnedSource();
                RequestRefresh();
            }
            catch (Exception error) { ReportOrThrow(error, UiBindingFaultDirection.ModelToTarget); }
        }

        private void RefreshOwnedSource()
        {
            if (!_active || !IsOwnerCurrent) return;
            IReadOnlyList<TItem> next = _getOwnedItems!(_ownerSource!) ??
                throw new InvalidOperationException("The DataGrid items getter returned null.");
            if (!_active || !IsOwnerCurrent) return;
            if (ReferenceEquals(next, _source)) return;
            DetachCollectionSource();
            _source = next;
            AttachCollectionSource(next);
        }

        private void AttachCollectionSource(IReadOnlyList<TItem>? source)
        {
            if (source is not INotifyCollectionChanged notifications) return;
            _collectionSource = notifications;
            _collectionChanged = OnCollectionChanged;
            _collectionSubscriptionAttempted = true;
            _collectionSubscriptionInProgress = true;
            Exception? addError = null;
            Exception? removeError = null;
            try { notifications.CollectionChanged += _collectionChanged; }
            catch (Exception error) { addError = error; }
            finally
            {
                _collectionSubscriptionInProgress = false;
                if (_deferredCollectionUnsubscribe)
                {
                    _deferredCollectionUnsubscribe = false;
                    _collectionSubscriptionAttempted = false;
                    try { notifications.CollectionChanged -= _collectionChanged; }
                    catch (Exception error) { removeError = error; }
                }
            }
            if (addError is not null && removeError is not null)
                throw new AggregateException("DataGrid collection subscription and cleanup both failed.", addError, removeError);
            if (removeError is not null) ExceptionDispatchInfo.Capture(removeError).Throw();
            if (addError is not null) ExceptionDispatchInfo.Capture(addError).Throw();
            if (!_active || !IsOwnerCurrent) throw new ObjectDisposedException(nameof(DataGridBinding<TItem>));
        }

        private void DetachCollectionSource()
        {
            INotifyCollectionChanged? source = _collectionSource;
            NotifyCollectionChangedEventHandler? changed = _collectionChanged;
            bool unsubscribe = _collectionSubscriptionAttempted;
            bool defer = unsubscribe && _collectionSubscriptionInProgress;
            if (defer) _deferredCollectionUnsubscribe = true;
            _collectionSource = null;
            _collectionChanged = null;
            _collectionSubscriptionAttempted = false;
            if (unsubscribe && !defer && source is not null && changed is not null)
                source.CollectionChanged -= changed;
        }

        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            VerifyThread();
            if (!_active || !ReferenceEquals(sender, _collectionSource)) return;
            if (_collectionSubscriptionInProgress)
            {
                _pendingRefresh = true;
                return;
            }
            RequestRefresh(args);
        }

        private void RequestRefresh(NotifyCollectionChangedEventArgs? args = null)
        {
            if (!_active) return;
            if (_refreshing)
            {
                _pendingRefresh = true;
                return;
            }

            _refreshing = true;
            try
            {
                for (int pass = 0; pass < 32; pass++)
                {
                    _pendingRefresh = false;
                    RefreshSnapshot(args);
                    args = null;
                    if (!_active || !_pendingRefresh) return;
                }
                throw new InvalidOperationException("The DataGrid binding did not settle within 32 refresh passes.");
            }
            catch (Exception error)
            {
                if (_active) ReportOrThrow(error, UiBindingFaultDirection.ModelToTarget);
            }
            finally
            {
                _refreshing = false;
                _pendingRefresh = false;
            }
        }

        private void RefreshSnapshot(NotifyCollectionChangedEventArgs? args)
        {
            IReadOnlyList<TItem>? source = _source;
            if (!_active || source is null || !IsOwnerCurrent) return;
            List<(TItem Item, string? Key, string[] Values)> rows = ReadSnapshot(source);
            if (!_active || _pendingRefresh || !IsOwnerCurrent) return;
            List<Entry> nextEntries = ReconcileEntries(rows, args);
            var boundRows = new DataGridBoundRow[rows.Count];
            for (int index = 0; index < rows.Count; index++)
            {
                (TItem item, string? key, string[] values) = rows[index];
                boundRows[index] = new DataGridBoundRow(item, key, values, nextEntries[index].RowIdentity);
            }
            if (!_target.ApplyBoundItemsSnapshot(this, boundRows, _getKey is not null, out object[] rowIdentities))
            {
                _structuralRefreshPending = true;
                return;
            }
            if (!IsCurrent) return;

            _structuralRefreshPending = false;
            _hasPublishedSnapshot = true;
            _entries = nextEntries.Select((entry, index) => entry with { RowIdentity = rowIdentities[index] }).ToList();
            UpdateItemSubscriptions();
        }

        private List<(TItem Item, string? Key, string[] Values)> ReadSnapshot(IReadOnlyList<TItem> source)
        {
            int count = source.Count;
            var rows = new List<(TItem Item, string? Key, string[] Values)>(count);
            var seenKeys = _getKey is null ? null : new HashSet<string>(StringComparer.Ordinal);
            for (int row = 0; row < count; row++)
            {
                if (!_active || !IsOwnerCurrent) return [];
                TItem item = source[row] ?? throw new InvalidOperationException("DataGrid bound rows cannot be null.");
                string? key = _getKey?.Invoke(item);
                if (_getKey is not null)
                {
                    if (string.IsNullOrEmpty(key)) throw new InvalidOperationException("DataGrid row keys must be non-empty strings.");
                    if (!seenKeys!.Add(key)) throw new InvalidOperationException($"DataGrid row key '{key}' is duplicated.");
                }
                string[] values = ReadValues(item);
                if (!_active || _pendingRefresh || !IsOwnerCurrent) return [];
                rows.Add((item, key, values));
            }
            if (source.Count != count) _pendingRefresh = true;
            return rows;
        }

        private string[] ReadValues(TItem item)
        {
            var values = new string[_columns.Length];
            for (int column = 0; column < values.Length; column++)
            {
                string text = _columns[column].FormatItem(item);
                _target.ValidateBoundCellValue(column, text);
                values[column] = text;
                if (!_active || !IsOwnerCurrent) return [];
            }
            return values;
        }

        private List<Entry> ReconcileEntries(List<(TItem Item, string? Key, string[] Values)> rows,
            NotifyCollectionChangedEventArgs? args)
        {
            if (_getKey is null && TryReorderMovedEntries(rows, args, out List<Entry>? moved)) return moved!;
            var result = new List<Entry>(rows.Count);
            if (_getKey is not null)
            {
                var oldByKey = new Dictionary<string, Entry>(StringComparer.Ordinal);
                foreach (Entry entry in _entries)
                    if (entry.Key is { } key) oldByKey.TryAdd(key, entry);
                foreach ((TItem item, string? key, _) in rows)
                    result.Add(key is not null && oldByKey.TryGetValue(key, out Entry? prior)
                        ? prior with { Item = item, Key = key }
                        : new Entry(item, key, null));
                return result;
            }

            var oldByItem = new Dictionary<TItem, Queue<Entry>>(ReferenceEqualityComparer.Instance);
            foreach (Entry entry in _entries)
            {
                if (!oldByItem.TryGetValue(entry.Item, out Queue<Entry>? queue)) oldByItem.Add(entry.Item, queue = new());
                queue.Enqueue(entry);
            }
            foreach ((TItem item, _, _) in rows)
                result.Add(oldByItem.TryGetValue(item, out Queue<Entry>? queue) && queue.Count != 0
                    ? queue.Dequeue()
                    : new Entry(item, null, null));
            return result;
        }

        private bool TryReorderMovedEntries(List<(TItem Item, string? Key, string[] Values)> rows,
            NotifyCollectionChangedEventArgs? args, out List<Entry>? result)
        {
            result = null;
            if (args?.Action != NotifyCollectionChangedAction.Move || args.OldItems is null || args.OldItems.Count != 1 ||
                args.NewStartingIndex < 0 || args.OldStartingIndex < 0 || rows.Count != _entries.Count) return false;
            if ((uint)args.OldStartingIndex >= (uint)_entries.Count || (uint)args.NewStartingIndex >= (uint)_entries.Count) return false;
            List<Entry> reordered = [.. _entries];
            Entry moved = reordered[args.OldStartingIndex];
            reordered.RemoveAt(args.OldStartingIndex);
            reordered.Insert(args.NewStartingIndex, moved);
            for (int index = 0; index < rows.Count; index++)
                if (!ReferenceEquals(reordered[index].Item, rows[index].Item)) return false;
            result = reordered;
            return true;
        }

        private void OnItemChanged(object? sender, PropertyChangedEventArgs args)
        {
            VerifyThread();
            if (!_active || sender is not TItem item || !_itemHandlers.ContainsKey(item)) return;
            if (_writingItems.Contains(item)) return;
            try
            {
                string[] values = ReadValues(item);
                if (_active && !_pendingRefresh) _target.RefreshBoundItemValues(this, item, values);
                else RequestRefresh();
            }
            catch (Exception error) { ReportOrThrow(error, UiBindingFaultDirection.ModelToTarget); }
        }

        private void UpdateItemSubscriptions()
        {
            var wanted = new HashSet<TItem>(_entries.Select(entry => entry.Item), ReferenceEqualityComparer.Instance);
            foreach (TItem item in _itemHandlers.Keys.Where(item => !wanted.Contains(item)).ToArray())
            {
                PropertyChangedEventHandler handler = _itemHandlers[item];
                _itemHandlers.Remove(item);
                if (item is INotifyPropertyChanged notifying) notifying.PropertyChanged -= handler;
            }
            foreach (TItem item in wanted)
            {
                if (item is not INotifyPropertyChanged notifying || _itemHandlers.ContainsKey(item)) continue;
                PropertyChangedEventHandler handler = OnItemChanged;
                _itemHandlers.Add(item, handler);
                notifying.PropertyChanged += handler;
            }
        }

        internal TItem? GetSelectedItem()
        {
            if (!IsCurrent) return null;
            object? selected = _target.GetSelectedBoundItem(this);
            return selected is TItem item ? item : null;
        }

        internal void SelectItem(TItem? item)
        {
            if (!_active || !_target.SelectBoundItem(this, item))
                throw new InvalidOperationException("The selected DataGrid item is not present, or a pending edit prevents selection.");
        }

        public bool IsColumnWritable(int column) => (uint)column < (uint)_columns.Length && _columns[column].IsWritable;

        public void SetSelectionMode(object reservation, bool byItem)
        {
            if (!_active || _selectionReservation is not null)
                throw new InvalidOperationException("A DataGrid can have only one active bound selection.");
            _selectionReservation = reservation;
            _selectsByItem = byItem;
        }

        public void ClearSelectionMode(object reservation)
        {
            if (!ReferenceEquals(_selectionReservation, reservation)) return;
            _selectionReservation = null;
            _selectsByItem = false;
        }

        public void BeginEdit(object row, int column)
        {
            VerifyThread();
            int rowIndex = _target.GetBoundRowIndex(this, row);
            if (rowIndex < 0 || (uint)column >= (uint)_columns.Length) return;
            if (_target.GetBoundItem(this, row) is not TItem item) return;
            object? original = _columns[column].ReadValue(item);
            if (!_active || !_target.IsBoundRowCurrent(this, row, item) || !IsSourceRowCurrent(row, item)) return;
            _rowEdit = new RowEdit(row, item, column, original);
        }

        public void CancelEdit(object row, int column)
        {
            if (_rowEdit is { } edit && ReferenceEquals(edit.RowIdentity, row) && edit.Column == column)
                _rowEdit = null;
        }

        public DataGridBoundEditResult TryCommitEdit(object row, int column, string text, Func<bool> isCurrent)
        {
            VerifyThread();
            RowEdit? edit = _rowEdit;
            if (edit is null || !ReferenceEquals(edit.RowIdentity, row) || edit.Column != column ||
                !_active || !_target.IsBoundRowCurrent(this, row, edit.Item) || !IsSourceRowCurrent(row, edit.Item))
                return new(false, "The bound row is no longer current. Cancel the edit and select the current row.", string.Empty, false);
            DataGridColumnBinding<TItem> definition = _columns[column];
            if (!definition.IsWritable) return new(false, "This DataGrid column is read-only.", string.Empty, false);

            (bool accepted, object? parsed, string? parseError) = definition.Parse(text);
            if (!isCurrent() || !_active || !IsSourceRowCurrent(row, edit.Item))
                return new(false, "The bound row changed while this cell was being edited. Cancel the edit and select the current row.", string.Empty, false);
            if (!accepted) return new(false, parseError ?? "The value is invalid.", string.Empty, false);

            object? current = definition.ReadValue(edit.Item);
            if (!isCurrent() || !_active || !IsSourceRowCurrent(row, edit.Item))
                return new(false, "The bound row changed while this cell was being edited. Cancel the edit and select the current row.", string.Empty, false);
            if (!definition.ValuesEqual(current, edit.OriginalValue))
                return new(false, "The model value changed while this cell was being edited.", string.Empty, false);

            string oldText = _target.GetBoundCellText(this, row, column);
            bool draftTextUnchanged = StringComparer.Ordinal.Equals(text, oldText);
            if (!draftTextUnchanged && !definition.ValuesEqual(current, parsed))
            {
                _writingItems.Add(edit.Item);
                try { definition.WriteValue(edit.Item, parsed); }
                catch (Exception writeError)
                {
                    Exception? readbackError = null;
                    try
                    {
                        _ = definition.ReadValue(edit.Item);
                        string[] currentValues = ReadValues(edit.Item);
                        if (_active) _target.RefreshBoundItemValues(this, edit.Item, currentValues);
                    }
                    catch (Exception readError)
                    {
                        readbackError = readError;
                    }
                    Exception error = readbackError is null ? writeError :
                        new AggregateException("The DataGrid setter and its readback failed.", writeError, readbackError);
                    if (_onFault is not null) _faultReporter?.Rethrow(error, UiBindingFaultDirection.TargetToModel);
                    if (readbackError is not null) throw error;
                    ExceptionDispatchInfo.Capture(writeError).Throw();
                }
                finally { _writingItems.Remove(edit.Item); }
                if (!isCurrent() || !_active || !IsSourceRowCurrent(row, edit.Item))
                    return new(false, "The bound row changed while this cell was being edited. Cancel the edit and select the current row.", string.Empty, false);
            }

            string[] values = ReadValues(edit.Item);
            if (!isCurrent() || !_active || _pendingRefresh) return new(false, null, string.Empty, false);
            if (!_target.RefreshBoundItemValues(this, edit.Item, values) || !isCurrent() ||
                !_active || !IsSourceRowCurrent(row, edit.Item) || !ReferenceEquals(_rowEdit, edit))
                return new(false, null, string.Empty, false);
            string displayText = values[column];
            _rowEdit = null;
            return new(true, null, displayText, !StringComparer.Ordinal.Equals(displayText, oldText));
        }

        public void AfterEditEnded()
        {
            if (_active && (_pendingRefresh || _structuralRefreshPending)) RequestRefresh();
        }

        void IDataGridItemsOwner.Detach() => Disconnect();

        private void Disconnect()
        {
            if (!_active) return;
            _active = false;
            _rowEdit = null;
            _selectionReservation = null;
            List<Exception>? errors = null;
            if (_ownerSubscriptionAttempted && _ownerSource is INotifyPropertyChanged owner && _ownerChanged is not null)
                Try(() => owner.PropertyChanged -= _ownerChanged);
            _ownerSubscriptionAttempted = false;
            try { DetachCollectionSource(); } catch (Exception error) { (errors ??= []).Add(error); }
            foreach ((TItem item, PropertyChangedEventHandler handler) in _itemHandlers.ToArray())
                if (item is INotifyPropertyChanged notifying) Try(() => notifying.PropertyChanged -= handler);
            _itemHandlers.Clear();
            Try(() => _target.UnregisterBoundItemsDisposal(this));
            if (_reserved) Try(() => _target.ReleaseItemsBinding(this, _hasPublishedSnapshot));
            _reserved = false;
            Disconnected?.Invoke();
            Disconnected = null;
            _source = null;
            _ownerChanged = null;
            _collectionSource = null;
            _collectionChanged = null;
            _faultReporter = null;
            if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException("DataGrid binding cleanup failed.", errors);

            void Try(Action action)
            {
                try { action(); }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
        }

        public void Detach() => Disconnect();
        public void Dispose()
        {
            VerifyThread();
            Disconnect();
        }

        private void ReportOrThrow(Exception error, UiBindingFaultDirection direction)
        {
            if (_onFault is not null) _faultReporter?.Rethrow(error, direction);
            if (_active) Disconnect();
            ExceptionDispatchInfo.Capture(error).Throw();
        }

        private void VerifyThread()
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new InvalidOperationException("A DataGrid binding can only be accessed from its creating UI thread.");
        }

        private static bool IsChangedProperty(PropertyChangedEventArgs args, string? propertyName) =>
            string.IsNullOrEmpty(args.PropertyName) || StringComparer.Ordinal.Equals(args.PropertyName, propertyName);

        private bool IsSourceRowCurrent(object row, TItem item)
        {
            if (!_active || !IsOwnerCurrent || _source is not { } source) return false;
            Entry? entry = _entries.FirstOrDefault(candidate =>
                ReferenceEquals(candidate.RowIdentity, row) && ReferenceEquals(candidate.Item, item));
            if (entry is null) return false;

            int count = source.Count;
            bool itemIsPresent = false;
            for (int index = 0; index < count; index++)
            {
                if (!ReferenceEquals(source[index], item)) continue;
                itemIsPresent = true;
                break;
            }
            if (!itemIsPresent) return false;

            if (_getKey is not null)
            {
                string? currentKey = _getKey(item);
                if (!StringComparer.Ordinal.Equals(entry.Key, currentKey)) return false;
            }

            return _active && IsOwnerCurrent && ReferenceEquals(_source, source) &&
                _target.IsBoundRowCurrent(this, row, item);
        }
    }
}
