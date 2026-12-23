namespace Gubb.Controls;

public partial class DataGrid
{
    private IDataGridItemsOwner? _itemsOwner;
    private IDisposable? _itemsOwnerDisposal;

    internal long SelectionRevision => _keyedMutationRevision;
    internal int BoundColumnCount => _columns.Count;

    internal void ReserveItemsBinding(IDataGridItemsOwner owner)
    {
        VerifyOwnerThread();
        if (_columns.Count != owner.ColumnCount)
            throw new ArgumentException("A DataGrid binding requires one definition per visual column.", "columns");
        if (_itemsOwner is not null)
            throw new InvalidOperationException("A DataGrid can have only one active items binding.");
        _itemsOwner = owner;
    }

    internal void RegisterBoundItemsDisposal(IDataGridItemsOwner owner, Action disconnect)
    {
        if (!ReferenceEquals(_itemsOwner, owner)) throw new InvalidOperationException("The DataGrid items binding is no longer current.");
        _itemsOwnerDisposal = RegisterBeforeDisposeCallback(disconnect);
    }

    internal void UnregisterBoundItemsDisposal(IDataGridItemsOwner owner)
    {
        if (!ReferenceEquals(_itemsOwner, owner)) return;
        IDisposable? registration = _itemsOwnerDisposal;
        _itemsOwnerDisposal = null;
        registration?.Dispose();
    }

    internal void ReleaseItemsBinding(IDataGridItemsOwner owner, bool cancelBoundDraft)
    {
        if (!ReferenceEquals(_itemsOwner, owner)) return;
        if (cancelBoundDraft && _draftCell is { } draft && draft.Row.BoundItem is not null)
            CancelEditCore();
        _itemsOwner = null;
        _itemsOwnerDisposal = null;
        foreach (RowState row in _rows) row.BoundItem = null;
    }

    internal bool ApplyBoundItemsSnapshot(IDataGridItemsOwner owner, IReadOnlyList<DataGridBoundRow> incoming,
        bool keyed, out object[] rowIdentities)
    {
        VerifyOwnerThread();
        rowIdentities = [];
        if (!ReferenceEquals(_itemsOwner, owner) || IsDisposed) return false;
        var nextByKey = new Dictionary<string, RowState>(StringComparer.Ordinal);
        var usedRows = new HashSet<RowState>();
        var nextRows = new List<RowState>(incoming.Count);
        var valueUpdates = new List<RowValueUpdate>();
        var rowAssignments = new List<(RowState Row, DataGridBoundRow Input)>();
        foreach (DataGridBoundRow input in incoming)
        {
            if (input.Item is null || input.Values.Length != _columns.Count)
                throw new InvalidOperationException("The DataGrid binding supplied an invalid row.");
            RowState? row = input.RowIdentity is RowState retained &&
                IndexOf(retained) >= 0 && usedRows.Add(retained) ? retained : null;
            if (row is null && keyed && input.Key is { } key && _rowsByKey.TryGetValue(key, out RowState? byKey) && usedRows.Add(byKey))
                row = byKey;
            if (row is null)
            {
                if (_nextRowIdentity == long.MaxValue) throw new InvalidOperationException("DataGrid row identity space is exhausted.");
                row = new RowState((string[])input.Values.Clone(), ++_nextRowIdentity);
            }
            else if (!row.Values.SequenceEqual(input.Values, StringComparer.Ordinal))
            {
                valueUpdates.Add(new RowValueUpdate(row, input.Values, (string[])row.Values.Clone()));
            }
            string? nextKey = keyed ? input.Key : null;
            if (keyed && nextKey is { } rowKey) nextByKey.Add(rowKey, row);
            rowAssignments.Add((row, input with { Key = nextKey }));
            nextRows.Add(row);
        }

        if (_draftCell is { } activeDraft &&
            !rowAssignments.Any(assignment => ReferenceEquals(assignment.Row, activeDraft.Row) &&
                ReferenceEquals(assignment.Input.Item, activeDraft.Row.BoundItem))) return false;

        bool sameRows = _rows.Count == nextRows.Count &&
            !_rows.Where((row, index) => !ReferenceEquals(row, nextRows[index])).Any();
        bool valuesChanged = valueUpdates.Count != 0;
        bool bindingModeChanged = _keyedRowsActive != keyed;
        bool associationsChanged = rowAssignments.Any(assignment =>
            !ReferenceEquals(assignment.Row.BoundItem, assignment.Input.Item) ||
            !StringComparer.Ordinal.Equals(assignment.Row.Key, assignment.Input.Key));
        if (sameRows && !valuesChanged && !associationsChanged && !bindingModeChanged)
        {
            rowIdentities = nextRows.Cast<object>().ToArray();
            return true;
        }

        SelectionSnapshot previousSelection = CaptureSelection();
        RowState? selectedRow = _selected?.Row;
        object? previousSelectedItem = selectedRow?.BoundItem;
        int selectedColumn = _selected?.Column ?? -1;
        bool selectedItemWasReplaced = _itemsOwner is { SelectsByItem: true } && selectedRow is not null &&
            rowAssignments.Any(assignment => ReferenceEquals(assignment.Row, selectedRow) &&
                !ReferenceEquals(previousSelectedItem, assignment.Input.Item));
        RowState? selectionToKeep = selectedRow is not null && nextRows.Contains(selectedRow) && !selectedItemWasReplaced
            ? selectedRow : null;
        PublishRows(nextRows, nextByKey, keyed, previousSelection, selectionToKeep, selectedColumn,
            valueUpdates, incrementRowGeneration: !sameRows, publishAssociations: () =>
            {
                foreach ((RowState row, DataGridBoundRow input) in rowAssignments)
                {
                    row.BoundItem = input.Item;
                    row.Key = input.Key;
                }
            });
        rowIdentities = nextRows.Cast<object>().ToArray();
        return true;
    }

    private static bool IsBoundColumnWritable(IDataGridItemsOwner owner, int column) => owner.IsColumnWritable(column);

    internal bool RefreshBoundItemValues(IDataGridItemsOwner owner, object item, string[] values)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(_itemsOwner, owner) || values.Length != _columns.Count) return false;
        List<(RowState Row, string[] Values)> updates = [];
        foreach (RowState row in _rows)
            if (ReferenceEquals(row.BoundItem, item) && !row.Values.SequenceEqual(values, StringComparer.Ordinal))
                updates.Add((row, values));
        if (updates.Count == 0) return true;

        _keyedMutationRevision++;
        long revision = _keyedMutationRevision;
        foreach ((RowState row, string[] nextValues) in updates)
        {
            Array.Copy(nextValues, row.Values, nextValues.Length);
            for (int column = 0; column < nextValues.Length; column++)
            {
                if (IsDraftCell(row, column) || !((uint)column < (uint)row.Displays.Length)) continue;
                row.Displays[column].Text = nextValues[column];
                if (_keyedMutationRevision != revision) return false;
            }
        }
        return true;
    }

    internal int GetBoundRowIndex(IDataGridItemsOwner owner, object row) =>
        ReferenceEquals(_itemsOwner, owner) && row is RowState state ? IndexOf(state) : -1;

    internal object? GetBoundItem(IDataGridItemsOwner owner, object row) =>
        ReferenceEquals(_itemsOwner, owner) && row is RowState state && IndexOf(state) >= 0 ? state.BoundItem : null;

    internal bool IsBoundRowCurrent(IDataGridItemsOwner owner, object row, object item) =>
        ReferenceEquals(_itemsOwner, owner) && row is RowState state && IndexOf(state) >= 0 && ReferenceEquals(state.BoundItem, item);

    internal string GetBoundCellText(IDataGridItemsOwner owner, object row, int column) =>
        ReferenceEquals(_itemsOwner, owner) && row is RowState state && IndexOf(state) >= 0
            ? state.Values[column] : throw new InvalidOperationException("The bound DataGrid row is no longer current.");

    internal object? GetSelectedBoundItem(IDataGridItemsOwner owner) =>
        ReferenceEquals(_itemsOwner, owner) ? _selected?.Row.BoundItem : null;

    internal bool BoundItemsHaveRowKeys(IDataGridItemsOwner owner) =>
        ReferenceEquals(_itemsOwner, owner) && _keyedRowsActive;

    internal string? GetSelectedBoundRowKey(IDataGridItemsOwner owner) =>
        ReferenceEquals(_itemsOwner, owner) ? _selected?.Row.Key : null;

    internal bool SelectBoundItem(IDataGridItemsOwner owner, object? item)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(_itemsOwner, owner)) return false;
        if (item is null) return TryClearSelection();
        RowState? row = _selected is { } selected && ReferenceEquals(selected.Row.BoundItem, item)
            ? selected.Row : _rows.FirstOrDefault(candidate => ReferenceEquals(candidate.BoundItem, item));
        return row is not null && TrySelectBoundRow(row);
    }

    internal void SelectBoundRowKey(IDataGridItemsOwner owner, string? key)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(_itemsOwner, owner)) throw new ObjectDisposedException(nameof(DataGridBinding<object>));
        if (key is null)
        {
            if (!TryClearSelection()) throw new InvalidOperationException("A pending DataGrid edit prevents changing selection.");
            return;
        }
        if (!_keyedRowsActive || !_rowsByKey.TryGetValue(key, out RowState? row) || !TrySelectBoundRow(row))
            throw new InvalidOperationException("The selected DataGrid row key is not present, or a pending edit prevents selection.");
    }

    private bool TrySelectBoundRow(RowState row)
    {
        int column = _selected is { } selected && (uint)selected.Column < (uint)_columns.Count ? selected.Column : 0;
        return TrySelectRow(row, column);
    }

    private void ThrowIfRowsAreBound(string operation)
    {
        if (_itemsOwner is not null)
            throw new InvalidOperationException($"{operation} cannot change rows while the DataGrid is bound. Update the bound source collection instead.");
    }

    internal Action SubscribeBoundSelection(Action changed)
    {
        EventHandler<DataGridSelectionChangedEventArgs> handler = (_, _) => changed();
        SelectionChanged += handler;
        return () => SelectionChanged -= handler;
    }

    internal void BeginBoundEdit(object row, int column) => _itemsOwner?.BeginEdit(row, column);

    internal DataGridBoundEditResult TryCommitBoundEdit(object row, int column, string text, Func<bool> isCurrent) =>
        _itemsOwner?.TryCommitEdit(row, column, text, isCurrent) ?? new(false, "The DataGrid binding is no longer current.", string.Empty, false);

    internal void CancelBoundEdit(object row, int column) => _itemsOwner?.CancelEdit(row, column);

    internal void AfterBoundEditEnded() => _itemsOwner?.AfterEditEnded();

    internal void DisconnectBoundItems() => _itemsOwner?.Detach();

    private static void ThrowBoundUpdateErrors(List<Exception>? errors)
    {
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("DataGrid bound rows were published with display errors.", errors);
    }
}
