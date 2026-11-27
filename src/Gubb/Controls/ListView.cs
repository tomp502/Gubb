using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;

namespace Gubb.Controls;

public sealed class ListViewColumn
{
    public ListViewColumn(string caption, double width)
    {
        ArgumentNullException.ThrowIfNull(caption);
        ListViewItem.ValidateCellText(caption, nameof(caption));
        if (!double.IsFinite(width) || width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        Caption = caption; Width = width;
    }
    public string Caption { get; }
    public double Width { get; }
}
public sealed class ListViewItem
{
    private readonly string[] _cells;
    private ListView? _listView;
    private bool _isChecked;
    public ListViewItem(IEnumerable<string> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        _cells = cells.Select(cell => ValidateCellText(cell, nameof(cells))).ToArray();
    }
    public IReadOnlyList<string> Cells { get { VerifyOwner(); return Array.AsReadOnly((string[])_cells.Clone()); } }
    public ListView? ListView { get { VerifyOwner(); return _listView; } }
    internal ListView? RawListView { get => _listView; set => _listView = value; }
    public bool IsChecked
    {
        get { VerifyOwner(); return _isChecked; }
        set
        {
            VerifyOwner();
            if (_isChecked == value) return;
            bool oldValue = _isChecked;
            _isChecked = value;
            _listView?.OnItemCheckedChanged(this, oldValue, value);
        }
    }
    internal bool RawIsChecked => _isChecked;
    internal int CellCount => _cells.Length;
    internal string Cell(int index) => _cells[index];
    internal string[] CopyCells() => (string[])_cells.Clone();
    public void SetCellText(int index, string text)
    {
        VerifyOwner();
        if ((uint)index >= (uint)_cells.Length) throw new ArgumentOutOfRangeException(nameof(index));
        string valid = ValidateCellText(text, nameof(text));
        if (_cells[index] == valid) return;
        _cells[index] = valid;
        _listView?.OnCellTextChanged(this);
    }
    internal void VerifyOwner() => _listView?.VerifyListViewThread();
    internal static string ValidateCellText(string text, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(text, parameterName);
        for (int i = 0; i < text.Length; i++)
        {
            char value = text[i];
            if (char.IsControl(value) || value is '\u2028' or '\u2029')
                throw new ArgumentException("List view cell text must be a single line without control characters.", parameterName);
            if (char.IsHighSurrogate(value))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[++i]))
                    throw new ArgumentException("List view cell text must contain well-formed UTF-16.", parameterName);
            }
            else if (char.IsLowSurrogate(value))
                throw new ArgumentException("List view cell text must contain well-formed UTF-16.", parameterName);
        }
        return text;
    }
}

public enum ListViewSelectionMode { Single, Extended }

public sealed class ListViewSelectionChangedEventArgs : EventArgs
{
    public ListViewSelectionChangedEventArgs(ListViewItem? oldItem, ListViewItem? newItem) : this(oldItem is null ? Array.Empty<ListViewItem>() : [oldItem], newItem is null ? Array.Empty<ListViewItem>() : [newItem]) { }
    internal ListViewSelectionChangedEventArgs(IEnumerable<ListViewItem> oldItems, IEnumerable<ListViewItem> newItems)
    {
        OldItems = Array.AsReadOnly(oldItems.ToArray()); NewItems = Array.AsReadOnly(newItems.ToArray());
    }
    public IReadOnlyList<ListViewItem> OldItems { get; }
    public IReadOnlyList<ListViewItem> NewItems { get; }
    public ListViewItem? OldItem => OldItems.FirstOrDefault();
    public ListViewItem? NewItem => NewItems.FirstOrDefault();
}

public sealed class ListViewColumnClickedEventArgs(int columnIndex) : EventArgs
{
    public int ColumnIndex { get; } = columnIndex;
}

public sealed class ListViewItemCheckedChangedEventArgs(ListViewItem item, bool oldValue, bool newValue) : EventArgs
{
    public ListViewItem Item { get; } = item;
    public bool OldValue { get; } = oldValue;
    public bool NewValue { get; } = newValue;
}

internal readonly record struct ListViewFocusGuard(long KeyboardRevision, long InputRevision, long InteractionGeneration,
    bool RequiresViewFocus, long AttachmentVersion, long LifecycleGeneration, long ViewEligibilityGeneration,
    ListViewRow? OriginRow, long OriginRowAttachmentVersion, long OriginRowEligibilityGeneration,
    ListViewRow? TargetRow, long TargetRowEligibilityGeneration,
    long IntentGeneration);

/// <summary>A retained report list with single or extended selection and fixed-width columns.</summary>
public sealed partial class ListView : UiElement
{
    private readonly IReadOnlyList<ListViewColumn> _columns;
    private readonly List<ListViewItem> _items = [];
    private readonly Dictionary<ListViewItem, ListViewRow> _rows = new(ReferenceEqualityComparer.Instance);
    private readonly UiElement _content = new();
    private readonly ScrollViewport _viewport = new();
    private readonly ScrollBar _horizontalScrollBar;
    private readonly ListViewRow _header;
    private readonly ListViewRow _emptyRow;
    private ListViewItem? _selectedItem;
    private ListViewItem[] _selectedItems = [];
    private ListViewItem? _selectionAnchor, _focusedItem, _revealItem;
    private ListViewSelectionMode _selectionMode;
    private bool _isTabStop = true;
    private bool _checkBoxes;
    private long _revision;
    private long _lifecycleGeneration;
    private long _eligibilityGeneration;
    private ListViewColumnWidths _columnWidths = null!;
    private ListViewColumnResizeOperation? _activeColumnResizeOperation;
    private long _nextColumnResizeIdentity;
    private long _selectionCommitSerial;
    private long _tabCandidateRevision;
    private bool _revealRequested;
    private EventHandler<ListViewSelectionChangedEventArgs>? _selectionChanged;
    private EventHandler<ListViewColumnClickedEventArgs>? _columnClicked;
    private bool _sortingItems;
    private bool _sortInvalidated;
    private EventHandler<ListViewItemCheckedChangedEventArgs>? _itemCheckedChanged;
    private bool _focusIntentPending;
    private bool _focusIntentReady;
    private ListViewItem? _focusIntentItem;
    private long _focusIntentGeneration, _focusIntentAttachment;
    private ListViewFocusGuard _focusIntentGuard;
    private ListViewRow? _focusIntentRetiredRow;
    private long _focusIntentRetiredRowAttachment;
    private long _focusIntentRetiredRowEligibilityGeneration;
    private SelectionFocusAuthority? _focusIntentSelectionAuthority;
    private FocusIntentKind _focusIntentKind;
    private string _typeAheadPrefix = string.Empty;
    private long _typeAheadAt;
    private long _typeAheadAttachment;
    private ListViewTypeAheadSnapshot? _typeAheadSnapshot;

    internal Action<ListView, ListViewItem?, long, ListViewFocusGuard>? FocusRequested { get; set; }
    internal Func<ListView, ListViewFocusGuard>? CaptureFocusGuardProvider { get; set; }
    internal Func<ListView, bool>? HasLogicalFocus { get; set; }
    internal Func<ListView, ListViewItem?>? GetLogicalFocusedItem { get; set; }
    internal Func<ListView, Control?>? GetLogicalFocusedControl { get; set; }
    internal Func<ListView, (IReadOnlyList<ListViewItem> EligibleItems, ListViewTypeAheadSnapshot Snapshot)>? GetTypeAheadEligibility { get; set; }

    public ListView(IEnumerable<ListViewColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ListViewColumn[] copiedColumns = columns.ToArray();
        if (copiedColumns.Length == 0 || copiedColumns.Any(column => column is null)) throw new ArgumentException("At least one non-null column is required.", nameof(columns));
        double width = 0;
        foreach (ListViewColumn column in copiedColumns)
        {
            if (!double.IsFinite(column.Width) || column.Width <= 0 || !double.IsFinite(width + column.Width))
                throw new ArgumentException("Column widths and their sum must be positive and finite.", nameof(columns));
            width += column.Width;
        }
        _columns = Array.AsReadOnly(copiedColumns);
        _columnWidths = new ListViewColumnWidths(copiedColumns.Select(column => column.Width).ToArray(), width);
        Tag = "list-view";
        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _viewport.AddClass("listview-viewport");
        _viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        _content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        _header = new ListViewRow(this, null, header: true);
        _header.AddClass("listview-header"); _header.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _header.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100)); _header.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0)); _header.IsTabStop = false;
        _emptyRow = new ListViewRow(this, null, header: false, placeholder: "Empty list");
        _emptyRow.AddClass("listview-empty"); _emptyRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _emptyRow.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100)); _emptyRow.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0)); _emptyRow.IsTabStop = true;
        _content.Add(_header); _content.Add(_emptyRow); _viewport.Add(_content); Add(_viewport);
        _horizontalScrollBar = new ScrollBar(_viewport, ScrollBarOrientation.Horizontal);
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _horizontalScrollBar.IsTabStop = false;
        Add(_horizontalScrollBar);
        RegisterBeforeDispose(ReleaseItemsForDisposal);
    }

    public IReadOnlyList<ListViewColumn> Columns { get { VerifyListViewThread(); return _columns; } }
    public IReadOnlyList<double> CurrentColumnWidths { get { VerifyListViewThread(); return _columnWidths.Widths; } }
    public IReadOnlyList<ListViewItem> Items { get { VerifyListViewThread(); return Array.AsReadOnly(_items.ToArray()); } }
    public ListViewItem? SelectedItem
    {
        get { VerifyListViewThread(); return _selectedItem; }
        set
        {
            VerifyListViewThread(); value?.VerifyOwner();
            if (value is not null && !Owns(value)) throw new ArgumentException("The selected item must belong to this view.", nameof(value));
            if (_selectedItems.Length == (value is null ? 0 : 1) && (value is null || ReferenceEquals(_selectedItems[0], value))) return;
            long revision = _revision, attachment = AttachmentVersion, lifecycle = _lifecycleGeneration;
            ListViewSelectionMode mode = _selectionMode; ListViewItem? anchor = _selectionAnchor;
            bool requestFocus = value is not null && HasViewFocus();
            if (IsDisposed || _revision != revision || AttachmentVersion != attachment || _lifecycleGeneration != lifecycle ||
                _selectionMode != mode || !ReferenceEquals(_selectionAnchor, anchor))
                throw new InvalidOperationException("The ListView changed while focus state was read.");
            CommitSelection(value is null ? [] : [value], requestFocus, value, value, setAnchor: true);
        }
    }
    public ListViewSelectionMode SelectionMode
    {
        get { VerifyListViewThread(); return _selectionMode; }
        set
        {
            VerifyListViewThread();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (_selectionMode == value) return;
            _selectionMode = value;
            ++_revision;
            ListViewItem? anchor = _selectedItems.FirstOrDefault();
            if (value == ListViewSelectionMode.Single && _selectedItems.Length > 1)
                CommitSelection([anchor!], false, anchor, anchor, setAnchor: true);
            else _selectionAnchor = anchor;
        }
    }
    public IReadOnlyList<ListViewItem> SelectedItems { get { VerifyListViewThread(); return Array.AsReadOnly((ListViewItem[])_selectedItems.Clone()); } }
    public void SetSelectedItems(IEnumerable<ListViewItem> items)
    {
        ArgumentNullException.ThrowIfNull(items); VerifyListViewThread(); long revision = _revision, attachment = AttachmentVersion, lifecycle = _lifecycleGeneration; ListViewSelectionMode mode = _selectionMode; ListViewItem? anchor = _selectionAnchor;
        ListViewItem[] supplied = items.ToArray();
        if (IsDisposed || _revision != revision || AttachmentVersion != attachment || _lifecycleGeneration != lifecycle || _selectionMode != mode || !ReferenceEquals(_selectionAnchor, anchor)) throw new InvalidOperationException("The ListView changed while selected items were enumerated.");
        if (supplied.Any(item => item is null || !Owns(item)) || supplied.Distinct(ReferenceEqualityComparer.Instance).Count() != supplied.Length) throw new ArgumentException("Selected items must be unique items owned by this view.", nameof(items));
        if (mode == ListViewSelectionMode.Single && supplied.Length > 1) throw new ArgumentException("Single selection permits at most one item.", nameof(items));
        ListViewItem[] ordered = _items.Where(item => supplied.Contains(item, ReferenceEqualityComparer.Instance)).ToArray();
        bool equal = _selectedItems.SequenceEqual(ordered, ReferenceEqualityComparer.Instance);
        CommitSelection(ordered, false, anchorAfterChange: equal ? null : ordered.FirstOrDefault(), setAnchor: !equal);
    }
    public bool IsTabStop { get { VerifyListViewThread(); return _isTabStop; } set { VerifyListViewThread(); if (_isTabStop != value) { _isTabStop = value; ++_tabCandidateRevision; UpdateTabCandidate(); } } }
    public bool CheckBoxes
    {
        get { VerifyListViewThread(); return _checkBoxes; }
        set
        {
            VerifyListViewThread();
            if (_checkBoxes == value) return;
            _checkBoxes = value; ++_revision;
            NotifyChanged(UiChangeKind.Layout);
        }
    }
    public LocalStyle ViewportStyle { get { VerifyListViewThread(); return _viewport.LocalStyle; } }
    public event EventHandler<ListViewSelectionChangedEventArgs>? SelectionChanged { add { VerifyListViewThread(); _selectionChanged += value; } remove { VerifyListViewThread(); _selectionChanged -= value; } }
    public event EventHandler<ListViewColumnClickedEventArgs>? ColumnClicked { add { VerifyListViewThread(); _columnClicked += value; } remove { VerifyListViewThread(); _columnClicked -= value; } }

    public void SortItems(Comparison<ListViewItem> comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        VerifyListViewThread();
        if (_sortingItems) { _sortInvalidated = true; throw new InvalidOperationException("A ListView cannot be sorted recursively."); }
        if (!IsCurrentCorePartsTree || !HasCurrentItemRows()) throw new InvalidOperationException("The ListView private parts must remain in their owned positions before sorting items.");
        if (_items.Count < 2) return;

        ListViewItem[] original = _items.ToArray();
        UiNode[] originalChildren = _content.InternalChildren.ToArray();
        ListViewRow[] originalRows = original.Select(item => _rows[item]).ToArray();
        long[] rowAttachments = originalRows.Select(row => row.AttachmentVersion).ToArray();
        long[] rowStructureRevisions = originalRows.Select(row => row.ChildStructureRevision).ToArray();
        long[] rowEligibility = originalRows.Select(row => row.EligibilityGeneration).ToArray();
        long headerAttachment = _header.AttachmentVersion, contentAttachment = _content.AttachmentVersion, viewportAttachment = _viewport.AttachmentVersion;
        long[] coreStructureRevisions = [ChildStructureRevision, _viewport.ChildStructureRevision, _content.ChildStructureRevision, _header.ChildStructureRevision];
        long revision = _revision, lifecycle = _lifecycleGeneration, eligibility = _eligibilityGeneration;
        long tabRevision = _tabCandidateRevision, attachment = AttachmentVersion;
        ListViewColumnWidths widths = _columnWidths;
        _sortingItems = true;
        _sortInvalidated = false;
        try
        {
            var sorted = original.Select((item, index) => (Item: item, Index: index)).ToArray();
            Array.Sort(sorted, (left, right) =>
            {
                EnsureSortSnapshotCurrent(original, originalChildren, originalRows, rowAttachments, rowStructureRevisions, rowEligibility, coreStructureRevisions, headerAttachment, contentAttachment, viewportAttachment, revision, lifecycle, eligibility, tabRevision, attachment, widths);
                int result = comparison(left.Item, right.Item);
                EnsureSortSnapshotCurrent(original, originalChildren, originalRows, rowAttachments, rowStructureRevisions, rowEligibility, coreStructureRevisions, headerAttachment, contentAttachment, viewportAttachment, revision, lifecycle, eligibility, tabRevision, attachment, widths);
                return result != 0 ? result : left.Index.CompareTo(right.Index);
            });
            EnsureSortSnapshotCurrent(original, originalChildren, originalRows, rowAttachments, rowStructureRevisions, rowEligibility, coreStructureRevisions, headerAttachment, contentAttachment, viewportAttachment, revision, lifecycle, eligibility, tabRevision, attachment, widths);
            ListViewItem[] nextItems = sorted.Select(entry => entry.Item).ToArray();
            if (nextItems.Select((item, index) => ReferenceEquals(item, original[index])).All(unchanged => unchanged)) return;
            UiNode[] nextChildren = new UiNode[nextItems.Length + 1];
            nextChildren[0] = _header;
            for (int i = 0; i < nextItems.Length; i++) nextChildren[i + 1] = _rows[nextItems[i]];
            _content.ValidateChildPermutation(nextChildren);
            _items.Clear(); _items.AddRange(nextItems);
            _selectedItems = nextItems.Where(item => _selectedItems.Contains(item, ReferenceEqualityComparer.Instance)).ToArray();
            _selectedItem = _selectedItems.FirstOrDefault();
            ++_revision;
            long sortedRevision = _revision, sortedAttachment = AttachmentVersion;
            ListViewSelectionMode sortedMode = _selectionMode; ListViewItem? sortedAnchor = _selectionAnchor;
            ListViewItem[] sortedSelection = _selectedItems;
            ResetTypeAhead();
            _content.CommitChildPermutation(nextChildren);
            if (!IsDisposed && _revision == sortedRevision && AttachmentVersion == sortedAttachment && _selectionMode == sortedMode &&
                ReferenceEquals(_selectionAnchor, sortedAnchor) && ReferenceEquals(_selectedItems, sortedSelection) && IsCurrentCorePartsTree)
            { ++_tabCandidateRevision; UpdateTabCandidate(); }
        }
        finally { _sortingItems = false; _sortInvalidated = false; }
    }

    private bool HasCurrentItemRows()
    {
        if (_viewport.InternalChildren.Count != 1 || !ReferenceEquals(_viewport.InternalChildren[0], _content) ||
            _header.InternalChildren.Count != 0) return false;
        if (_items.Count == 0)
            return _content.InternalChildren.Count == 2 && ReferenceEquals(_content.InternalChildren[0], _header) &&
                ReferenceEquals(_content.InternalChildren[1], _emptyRow) && IsCurrentPrivateRow(_emptyRow) && _emptyRow.InternalChildren.Count == 0;
        if (_content.InternalChildren.Count != _items.Count + 1 || !ReferenceEquals(_content.InternalChildren[0], _header)) return false;
        for (int i = 0; i < _items.Count; i++)
            if (!_rows.TryGetValue(_items[i], out ListViewRow? row) || row.IsDisposed || !ReferenceEquals(row.Parent, _content) ||
                row.InternalChildren.Count != 0 || !ReferenceEquals(_items[i].RawListView, this) ||
                !ReferenceEquals(_content.InternalChildren[i + 1], row)) return false;
        return true;
    }

    private void EnsureSortSnapshotCurrent(ListViewItem[] items, UiNode[] originalChildren, ListViewRow[] rows,
        long[] rowAttachments, long[] rowStructureRevisions, long[] rowEligibility, long[] coreStructureRevisions,
        long headerAttachment, long contentAttachment, long viewportAttachment, long revision,
        long lifecycle, long eligibility, long tabRevision, long attachment, ListViewColumnWidths widths)
    {
        if (_sortInvalidated || IsDisposed || AttachmentVersion != attachment || _revision != revision ||
            _lifecycleGeneration != lifecycle || _eligibilityGeneration != eligibility || _tabCandidateRevision != tabRevision ||
            !ReferenceEquals(_columnWidths, widths) || !IsCurrentCorePartsTree || _header.AttachmentVersion != headerAttachment ||
            _content.AttachmentVersion != contentAttachment || _viewport.AttachmentVersion != viewportAttachment ||
            ChildStructureRevision != coreStructureRevisions[0] || _viewport.ChildStructureRevision != coreStructureRevisions[1] ||
            _content.ChildStructureRevision != coreStructureRevisions[2] || _header.ChildStructureRevision != coreStructureRevisions[3] ||
            _viewport.InternalChildren.Count != 1 || !ReferenceEquals(_viewport.InternalChildren[0], _content) || _header.InternalChildren.Count != 0 ||
            _items.Count != items.Length || _rows.Count != items.Length ||
            _content.InternalChildren.Count != originalChildren.Length)
            throw new InvalidOperationException("The ListView changed while its item comparison was running.");
        for (int i = 0; i < originalChildren.Length; i++)
            if (!ReferenceEquals(_content.InternalChildren[i], originalChildren[i]))
                throw new InvalidOperationException("The ListView changed while its item comparison was running.");
        for (int i = 0; i < items.Length; i++)
            if (!ReferenceEquals(_items[i], items[i]) || !ReferenceEquals(_content.InternalChildren[i + 1], rows[i]) ||
                !ReferenceEquals(items[i].RawListView, this) || !ReferenceEquals(_rows.GetValueOrDefault(items[i]), rows[i]) ||
                rows[i].IsDisposed || rows[i].IsDetaching || rows[i].AttachmentVersion != rowAttachments[i] ||
                rows[i].ChildStructureRevision != rowStructureRevisions[i] ||
                rows[i].EligibilityGeneration != rowEligibility[i] || rows[i].InternalChildren.Count != 0 ||
                !ReferenceEquals(rows[i].Parent, _content))
                throw new InvalidOperationException("The ListView changed while its item comparison was running.");
        if (!ReferenceEquals(_content.InternalChildren[0], _header) || originalChildren.Length != items.Length + 1)
            throw new InvalidOperationException("The ListView changed while its item comparison was running.");
    }
    public event EventHandler<ListViewItemCheckedChangedEventArgs>? ItemCheckedChanged { add { VerifyListViewThread(); _itemCheckedChanged += value; } remove { VerifyListViewThread(); _itemCheckedChanged -= value; } }

    internal void OnItemCheckedChanged(ListViewItem item, bool oldValue, bool newValue)
    {
        VerifyListViewThread();
        if (!Owns(item)) return;
        ++_revision;
        EventHandler<ListViewItemCheckedChangedEventArgs>? handler = _itemCheckedChanged;
        ListViewItemCheckedChangedEventArgs args = new(item, oldValue, newValue);
        NotifyChanged(UiChangeKind.State);
        handler?.Invoke(this, args);
    }

    public void AddItem(ListViewItem item)
    {
        VerifyListViewThread();
        InsertItem(_items.Count, item);
    }
    public void InsertItem(int index, ListViewItem item)
    {
        ArgumentNullException.ThrowIfNull(item); VerifyListViewThread(); item.VerifyOwner();
        if ((uint)index > (uint)_items.Count) throw new ArgumentOutOfRangeException(nameof(index));
        ValidateCells(item);
        if (item.RawListView is not null || _rows.ContainsKey(item)) throw new InvalidOperationException("A list view item must be removed before insertion elsewhere.");
        if (!IsCurrentCorePartsTree || _items.Any(existing => !_rows.TryGetValue(existing, out ListViewRow? existingRow) || !ReferenceEquals(existingRow.Parent, _content)))
            throw new InvalidOperationException("The ListView private parts must remain in their owned positions before inserting items.");
        ListViewFocusGuard focusGuard = CaptureFocusGuard();
        bool transferFocus = _items.Count == 0 && focusGuard.RequiresViewFocus && (ReferenceEquals(LogicalFocusedControl(), _emptyRow) || _focusIntentPending && _focusIntentKind == FocusIntentKind.Structural && _focusIntentItem is null);
        long insertionAttachment = AttachmentVersion; long insertionLifecycle = _lifecycleGeneration;
        long selectionSerial = _selectionCommitSerial;
        var row = new ListViewRow(this, item, header: false); row.AddClass("listview-item"); row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block); row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100)); row.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0)); row.IsTabStop = false; row.IsEnabled = IsEnabled;
        ResetTypeAhead();
        _items.Insert(index, item); item.RawListView = this; _rows.Add(item, row); ++_tabCandidateRevision; long revision = ++_revision;
        long stagedFocusGeneration = transferFocus
            ? StageFocusIntent(item, FocusIntentKind.Structural, focusGuard, retiredRow: null)
            : 0;
        try { _content.Insert(index + 1, row); }
        catch
        {
            if (stagedFocusGeneration != 0) ClearFocusIntent(stagedFocusGeneration, insertionAttachment);
            if (_revision == revision && ReferenceEquals(item.RawListView, this) && ReferenceEquals(_rows.GetValueOrDefault(item), row) && !row.IsDisposed && row.Parent is null)
            { _rows.Remove(item); _items.Remove(item); item.RawListView = null; ++_revision; if (!row.IsDisposed) row.Dispose(); }
            throw;
        }
        if (IsDisposed || !IsCurrentCorePartsTree) return;
        ReconcileEmptyPlaceholder();
        if (IsDisposed || !IsCurrentCorePartsTree) return;
        UpdateTabCandidate();
        if (stagedFocusGeneration != 0)
        {
            if (!IsDisposed && AttachmentVersion == insertionAttachment && _lifecycleGeneration == insertionLifecycle && _selectionCommitSerial == selectionSerial &&
                Owns(item) && ReferenceEquals(_rows.GetValueOrDefault(item), row)) DispatchFocusIntent(stagedFocusGeneration);
            else ClearFocusIntent(stagedFocusGeneration, insertionAttachment);
        }
    }
    public bool RemoveItem(ListViewItem item)
    {
        ArgumentNullException.ThrowIfNull(item); VerifyListViewThread(); item.VerifyOwner();
        int index = _items.FindIndex(candidate => ReferenceEquals(candidate, item)); if (index < 0) return false;
        ListViewItem[] oldItems = _selectedItems; bool selected = _selectedItems.Contains(item, ReferenceEqualityComparer.Instance);
        ListViewFocusGuard focusGuard = CaptureFocusGuard();
        ListViewItem? focused = LogicalFocusedItem(); bool focusedRemoved = ReferenceEquals(focused, item); ListViewItem? focusFallback = focusedRemoved ? NeighborAtOldIndex(index) : focused;
        ListViewItem? pendingFallback = NeighborAtOldIndex(index);
        bool pendingRemoved = _focusIntentPending && ReferenceEquals(item, _focusIntentItem); bool pendingStructural = _focusIntentKind == FocusIntentKind.Structural;
        bool shouldRequestFocus = focusedRemoved || pendingRemoved && pendingStructural;
        long mutationAttachment = focusGuard.AttachmentVersion;
        long mutationLifecycle = focusGuard.LifecycleGeneration;
        ResetTypeAhead();
        ++_revision; ++_tabCandidateRevision; _items.RemoveAt(index); ListViewRow row = _rows[item]; _rows.Remove(item); item.RawListView = null;
        ListViewItem[] nextItems = _selectedItems.Where(candidate => !ReferenceEquals(candidate, item)).ToArray();
        if (selected && _selectionMode == ListViewSelectionMode.Single && pendingFallback is not null) nextItems = [pendingFallback];
        EventHandler<ListViewSelectionChangedEventArgs>? selectionHandler = selected ? _selectionChanged : null;
        ListViewSelectionChangedEventArgs? selectionArgs = selected ? new(oldItems, nextItems) : null;
        long selectionSerial = selected ? ++_selectionCommitSerial : _selectionCommitSerial;
        if (selected)
        {
            _selectedItems = nextItems; _selectedItem = nextItems.FirstOrDefault();
            if (_selectionMode == ListViewSelectionMode.Single)
            {
                _selectionAnchor = _selectedItem;
                _revealItem = _selectedItem; _revealRequested = _revealItem is not null;
            }
        }
        if (ReferenceEquals(_focusedItem, item)) _focusedItem = focusFallback;
        if (ReferenceEquals(_selectionAnchor, item)) _selectionAnchor = null;
        if (ReferenceEquals(_revealItem, item))
        {
            _revealItem = focusedRemoved ? focusFallback : null;
            _revealRequested = _revealItem is not null;
        }
        long stagedFocusGeneration = 0;
        if (focusGuard.RequiresViewFocus && shouldRequestFocus && !IsDisposed && AttachmentVersion == mutationAttachment && _lifecycleGeneration == mutationLifecycle &&
            _focusIntentGeneration == focusGuard.IntentGeneration && _selectionCommitSerial == selectionSerial)
            stagedFocusGeneration = StageFocusIntent(pendingStructural ? pendingFallback : focusFallback ?? pendingFallback,
                FocusIntentKind.Structural, focusGuard, focusedRemoved ? row : null);
        else if (pendingRemoved && _focusIntentGeneration == focusGuard.IntentGeneration) CancelFocusIntent();
        if (IsCurrentCorePartsTree) ReconcileEmptyPlaceholder();
        if (!row.IsDisposed && IsCurrentCorePartsTree && ReferenceEquals(row.Parent, _content)) _content.Remove(row);
        if (!row.IsDisposed && row.Parent is null) row.Dispose();
        if (!IsDisposed && IsCurrentCorePartsTree) { ReconcileEmptyPlaceholder(); if (!IsDisposed) UpdateTabCandidate(); }
        if (stagedFocusGeneration != 0)
        {
            if (!IsDisposed && AttachmentVersion == mutationAttachment && _lifecycleGeneration == mutationLifecycle && _selectionCommitSerial == selectionSerial)
                DispatchFocusIntent(stagedFocusGeneration);
            else ClearFocusIntent(stagedFocusGeneration, mutationAttachment);
        }
        if (selected) selectionHandler?.Invoke(this, selectionArgs!);
        return true;
    }
    public void ClearItems()
    {
        VerifyListViewThread(); if (_items.Count == 0) return;
        ListViewFocusGuard focusGuard = CaptureFocusGuard();
        ListViewItem[] oldItems = _selectedItems; bool focusAffected = focusGuard.RequiresViewFocus || _focusIntentPending; long mutationAttachment = focusGuard.AttachmentVersion; long mutationLifecycle = focusGuard.LifecycleGeneration;
        ListViewItem? focusedItem = LogicalFocusedItem(); ListViewRow? retiredFocusedRow = focusedItem is not null ? _rows.GetValueOrDefault(focusedItem) : null;
        (ListViewRow Row, ClearRowStamp Stamp)[] rows = _rows.Values
            .Select(row => (row, ClearRowStamp.Capture(row))).ToArray();
        ResetTypeAhead(); ++_revision; ++_tabCandidateRevision;
        foreach (ListViewItem item in _items) item.RawListView = null;
        EventHandler<ListViewSelectionChangedEventArgs>? selectionHandler = oldItems.Length != 0 ? _selectionChanged : null;
        ListViewSelectionChangedEventArgs? selectionArgs = oldItems.Length != 0 ? new(oldItems, []) : null;
        long selectionSerial = oldItems.Length != 0 ? ++_selectionCommitSerial : _selectionCommitSerial;
        _rows.Clear(); _items.Clear(); _selectedItem = null; _selectedItems = []; _selectionAnchor = null; _focusedItem = null; _revealItem = null; _revealRequested = false;
        List<Exception>? failures = null;
        void CaptureFailure(Action action)
        {
            try { action(); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        long stagedFocusGeneration = 0;
        if (focusAffected && focusGuard.RequiresViewFocus && !IsDisposed && AttachmentVersion == mutationAttachment && _lifecycleGeneration == mutationLifecycle &&
            _focusIntentGeneration == focusGuard.IntentGeneration && _selectionCommitSerial == selectionSerial)
            stagedFocusGeneration = StageFocusIntent(null, FocusIntentKind.Structural, focusGuard, retiredFocusedRow);
        else if (_focusIntentPending && _focusIntentGeneration == focusGuard.IntentGeneration) CancelFocusIntent();
        if (IsCurrentCorePartsTree) CaptureFailure(ReconcileEmptyPlaceholder);
        foreach ((ListViewRow row, ClearRowStamp stamp) in rows)
        {
            if (row.IsDisposed) continue;
            long expectedLink = stamp.ParentLinkRevision;
            long expectedAttachment = stamp.AttachmentVersion;
            if (IsCurrentCorePartsTree && ReferenceEquals(stamp.Parent, _content) && ReferenceEquals(row.Parent, stamp.Parent) &&
                row.ParentLinkRevision == expectedLink && row.AttachmentVersion == expectedAttachment)
            {
                try { _content.Remove(row); } catch (Exception error) { (failures ??= []).Add(error); }
                expectedLink = unchecked(expectedLink + 1);
                if (stamp.WasAttached) expectedAttachment = unchecked(expectedAttachment + 1);
            }
            if (!row.IsDisposed && row.Parent is null && row.ParentLinkRevision == expectedLink && row.AttachmentVersion == expectedAttachment)
                try { row.Dispose(); } catch (Exception error) { (failures ??= []).Add(error); }
        }
        if (!IsDisposed && IsCurrentCorePartsTree)
        {
            CaptureFailure(ReconcileEmptyPlaceholder);
            if (!IsDisposed) CaptureFailure(() => UpdateTabCandidate());
        }
        if (stagedFocusGeneration != 0)
        {
            if (!IsDisposed && AttachmentVersion == mutationAttachment && _lifecycleGeneration == mutationLifecycle && _selectionCommitSerial == selectionSerial)
                CaptureFailure(() => DispatchFocusIntent(stagedFocusGeneration));
            else CaptureFailure(() => ClearFocusIntent(stagedFocusGeneration, mutationAttachment));
        }
        if (selectionHandler is not null) CaptureFailure(() => selectionHandler(this, selectionArgs!));
        if (failures is { Count: 1 }) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures is { Count: > 1 }) throw new AggregateException("ListView.ClearItems encountered multiple failures while retiring rows and completing notifications.", failures);
    }

    private readonly record struct ClearRowStamp(UiElement? Parent, long ParentLinkRevision, long AttachmentVersion, bool WasAttached)
    {
        internal static ClearRowStamp Capture(ListViewRow row) =>
            new(row.Parent, row.ParentLinkRevision, row.AttachmentVersion, row.OwnerThreadId.HasValue);
    }
    public void RevealSelectedItem()
    {
        VerifyListViewThread(); if (_selectedItem is null) return; _revealItem = _selectedItem; _revealRequested = true; ++_revision; NotifyChanged(UiChangeKind.Layout);
    }

    internal void ResetTypeAhead()
    {
        _typeAheadPrefix = string.Empty;
        _typeAheadAt = 0;
        _typeAheadAttachment = 0;
        _typeAheadSnapshot = null;
    }

    internal void TypeAhead(string text)
    {
        VerifyListViewThread();
        if (!TypeAheadText.IsValidInput(text)) { ResetTypeAhead(); return; }
        long modelRevision = _revision, attachment = AttachmentVersion; ListViewSelectionMode mode = _selectionMode; ListViewItem? anchor = _selectionAnchor;
        if (GetTypeAheadEligibility?.Invoke(this) is not { } eligibility || IsDisposed || _revision != modelRevision || AttachmentVersion != attachment ||
            _selectionMode != mode || !ReferenceEquals(_selectionAnchor, anchor)) { ResetTypeAhead(); return; }

        long now = Stopwatch.GetTimestamp();
        if (_typeAheadAt != 0 && (double)(now - _typeAheadAt) / Stopwatch.Frequency >= 1d) ResetTypeAhead();
        if (_typeAheadAttachment != AttachmentVersion || _typeAheadSnapshot is not { } previous || !previous.Matches(eligibility.Snapshot)) ResetTypeAhead();

        string candidate = TypeAheadText.NextPrefix(_typeAheadPrefix, text, continuing: true);
        _typeAheadPrefix = candidate;
        _typeAheadAt = now;
        _typeAheadAttachment = AttachmentVersion;
        _typeAheadSnapshot = eligibility.Snapshot;

        int start = _selectedItem is null ? -1 : IndexOf(_items, _selectedItem);
        for (int step = 1; step <= _items.Count; step++)
        {
            ListViewItem item = _items[(start + step + _items.Count) % _items.Count];
            if (!eligibility.EligibleItems.Contains(item, ReferenceEqualityComparer.Instance) ||
                !item.Cell(0).StartsWith(candidate, StringComparison.OrdinalIgnoreCase)) continue;
            CommitSelection([item], requestFocus: true, focusTarget: item, anchorAfterChange: item, setAnchor: true);
            return;
        }
    }

    internal void PageNavigate(bool forward, BlockLayoutResult? layout, bool shift = false, bool control = false)
    {
        VerifyListViewThread();
        ResetTypeAhead();
        if (layout is null || !layout.TryGetDisplayBounds(_viewport, out LayoutBox viewportBox)) return;

        ListViewItem[] originalItems = _items.ToArray(); long modelRevision = _revision, attachment = AttachmentVersion;
        ListViewSelectionMode mode = _selectionMode; ListViewItem? selectionAnchor = _selectionAnchor;
        ListViewItem? logicalFocus = LogicalFocusedItem();
        ListViewItem? selectedItem = _selectedItem;
        if (!double.IsFinite(viewportBox.ContentBox.Height) || viewportBox.ContentBox.Height <= 0 ||
            GetTypeAheadEligibility?.Invoke(this) is not { } eligibility || IsDisposed || _revision != modelRevision || AttachmentVersion != attachment ||
            _selectionMode != mode || !ReferenceEquals(_selectionAnchor, selectionAnchor)) return;

        HashSet<ListViewItem> eligibleIdentities = new(eligibility.EligibleItems, ReferenceEqualityComparer.Instance);
        var rows = new List<(ListViewItem Item, int Index, double CentreY)>();
        for (int index = 0; index < originalItems.Length; index++)
        {
            ListViewItem item = originalItems[index];
            if (!eligibleIdentities.Contains(item) || Row(item) is not { } row || !IsCurrentPrivateRow(row) ||
                !layout.TryGetDisplayBounds(row, out LayoutBox rowBox)) continue;
            LogicalBounds border = rowBox.BorderBox;
            double centreY = border.Y + border.Height / 2;
            if (!double.IsFinite(border.Y) || !double.IsFinite(border.Height) || border.Height <= 0 || !double.IsFinite(centreY)) continue;
            rows.Add((item, index, centreY));
        }
        if (rows.Count == 0) return;

        bool focusedIdentityCurrent = logicalFocus is not null && eligibleIdentities.Contains(logicalFocus) &&
            Array.Exists(originalItems, item => ReferenceEquals(item, logicalFocus));
        bool selectedIdentityCurrent = selectedItem is not null && eligibleIdentities.Contains(selectedItem) &&
            Array.Exists(originalItems, item => ReferenceEquals(item, selectedItem));
        ListViewItem? anchorIdentity = focusedIdentityCurrent ? logicalFocus : selectedIdentityCurrent ? selectedItem :
            originalItems.FirstOrDefault(eligibleIdentities.Contains);
        int anchorPosition = rows.FindIndex(row => ReferenceEquals(row.Item, anchorIdentity));
        if (anchorPosition < 0) return;
        var anchor = rows[anchorPosition];
        double targetY = anchor.CentreY + (forward ? viewportBox.ContentBox.Height : -viewportBox.ContentBox.Height);
        if (!double.IsFinite(targetY)) return;

        (ListViewItem Item, int Index, double CentreY)? destination = null;
        double closestDistance = double.PositiveInfinity;
        IEnumerable<(ListViewItem Item, int Index, double CentreY)> candidates = forward
            ? rows.Where(row => row.Index > anchor.Index)
            : rows.Where(row => row.Index < anchor.Index).Reverse();
        foreach (var candidate in candidates)
        {
            double distance = Math.Abs(candidate.CentreY - targetY);
            if (!double.IsFinite(distance) || distance >= closestDistance) continue;
            destination = candidate;
            closestDistance = distance;
        }
        if (destination is not { } target) return;
        if (_selectionMode == ListViewSelectionMode.Extended && control && !shift) FocusOnly(target.Item);
        else SelectFromInput(target.Item, shift, control);
    }

    private static int IndexOf(IReadOnlyList<ListViewItem> items, ListViewItem item)
    {
        for (int i = 0; i < items.Count; i++) if (ReferenceEquals(items[i], item)) return i;
        return -1;
    }

    internal void VerifyListViewThread() => VerifyOwnerThread();
    internal bool Owns(ListViewItem item) => ReferenceEquals(item.RawListView, this) && _rows.TryGetValue(item, out ListViewRow? row) &&
        _items.Contains(item, ReferenceEqualityComparer.Instance) && !row.IsDisposed && IsCurrentCorePartsTree && ReferenceEquals(row.Parent, _content);
    private bool IsCurrentCorePartsTree => !IsDisposed && !_viewport.IsDisposed && !_content.IsDisposed && !_header.IsDisposed && !_horizontalScrollBar.IsDisposed &&
        InternalChildren.Count == 2 && ReferenceEquals(InternalChildren[0], _viewport) && ReferenceEquals(InternalChildren[1], _horizontalScrollBar) &&
        ReferenceEquals(_viewport.Parent, this) && ReferenceEquals(_horizontalScrollBar.Parent, this) && ReferenceEquals(_content.Parent, _viewport) && ReferenceEquals(_header.Parent, _content);
    internal bool IsCurrentPrivateRow(ListViewRow row) => !row.IsDisposed && IsCurrentCorePartsTree && ReferenceEquals(row.Parent, _content) &&
        (ReferenceEquals(row, _header) || ReferenceEquals(row, _emptyRow) && _items.Count == 0 || row.Item is { } item &&
            ReferenceEquals(item.RawListView, this) && ReferenceEquals(_rows.GetValueOrDefault(item), row));
    internal bool IsCurrentFocusRow(ListViewRow row, ListViewItem? item) => !row.IsDisposed && IsCurrentCorePartsTree &&
        ReferenceEquals(row.Parent, _content) && (item is null ? _items.Count == 0 && ReferenceEquals(row, _emptyRow) :
            ReferenceEquals(item.RawListView, this) && ReferenceEquals(row.Item, item) && ReferenceEquals(_rows.GetValueOrDefault(item), row));
    internal bool IsFocusIntentTargetValid(ListViewItem? item) => item is null ? _items.Count == 0 && IsCurrentPrivateRow(_emptyRow) : Owns(item);
    internal bool IsStagedFocusIntentTargetValid(ListViewItem? item, ListViewRow row) => !IsDisposed && IsCurrentCorePartsTree && !row.IsDisposed &&
        (item is null ? _items.Count == 0 && ReferenceEquals(row, _emptyRow) : ReferenceEquals(row.Item, item) &&
            ReferenceEquals(item.RawListView, this) && ReferenceEquals(_rows.GetValueOrDefault(item), row));
    internal long FocusIntentGeneration => _focusIntentGeneration;
    internal long LifecycleGeneration => _lifecycleGeneration;
    internal long EligibilityGeneration => _eligibilityGeneration;
    internal long Revision => _revision;
    internal ListViewItem? SelectionAnchor => _selectionAnchor;
    internal ListViewColumnWidths ColumnWidths => _columnWidths;
    internal bool HasActiveColumnResizeOperation => _activeColumnResizeOperation is { IsActive: true };
    internal bool TryPublishColumnWidth(int index, double width, ListViewColumnWidths expected, out ListViewColumnWidths published)
    {
        published = _columnWidths;
        if (!ReferenceEquals(_columnWidths, expected) || (uint)index >= (uint)expected.Widths.Count || !double.IsFinite(width) || width <= 0) return false;
        if (width == expected.Widths[index]) { published = expected; return false; }
        double[] widths = expected.Widths.ToArray();
        widths[index] = width;
        double total = 0;
        foreach (double current in widths)
        {
            total += current;
            if (!double.IsFinite(total) || total <= 0) return false;
        }
        published = new ListViewColumnWidths(widths, total);
        _columnWidths = published;
        return true;
    }
    internal ListViewColumnResizeOperation? BeginColumnResize(ListViewColumnWidths startWidths)
    {
        if (IsDisposed || !ReferenceEquals(_columnWidths, startWidths) || _activeColumnResizeOperation is not null) return null;
        var operation = new ListViewColumnResizeOperation(startWidths, unchecked(++_nextColumnResizeIdentity));
        _activeColumnResizeOperation = operation;
        return operation;
    }
    internal bool IsColumnResizeCurrent(ListViewColumnResizeOperation operation, ListViewColumnWidths? expected = null) => !IsDisposed &&
        operation.IsActive && ReferenceEquals(_activeColumnResizeOperation, operation) &&
        (expected is null || ReferenceEquals(_columnWidths, expected));
    internal void EndColumnResize(ListViewColumnResizeOperation operation)
    {
        if (!ReferenceEquals(_activeColumnResizeOperation, operation) || !operation.IsActive) return;
        operation.Retire();
        _activeColumnResizeOperation = null;
    }
    internal bool RestoreColumnResize(ListViewColumnResizeOperation operation)
    {
        if (!IsColumnResizeCurrent(operation)) return false;
        _columnWidths = operation.StartWidths;
        EndColumnResize(operation);
        return true;
    }
    private bool RetireActiveColumnResize()
    {
        ListViewColumnResizeOperation? operation = _activeColumnResizeOperation;
        if (operation is null) return false;
        bool changed = !ReferenceEquals(_columnWidths, operation.StartWidths);
        _columnWidths = operation.StartWidths;
        operation.Retire();
        _activeColumnResizeOperation = null;
        return changed;
    }
    internal void NotifyColumnWidthChanged()
    {
        if (_content.IsDisposed) return;
        _content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(_columnWidths.Total));
        if (!IsDisposed) NotifyChanged(UiChangeKind.Layout);
    }
    internal ListViewRow? Row(ListViewItem item) => _rows.GetValueOrDefault(item);
    internal bool OwnsViewport(ScrollViewport viewport) => ReferenceEquals(viewport, _viewport) && IsCurrentCorePartsTree &&
        ReferenceEquals(_viewport.Parent, this) && ReferenceEquals(_content.Parent, _viewport);
    internal ListViewRow EmptyRow => _emptyRow;
    internal ListViewRow Header => _header;
    internal void RaiseColumnClicked(int columnIndex) => _columnClicked?.Invoke(this, new(columnIndex));
    internal ScrollBar HorizontalScrollBar => _horizontalScrollBar;
    internal bool IsSelected(ListViewItem item) => _selectedItems.Contains(item, ReferenceEqualityComparer.Instance);
    internal ListViewRow TabCandidate
    {
        get
        {
            if (_selectedItem is not null && _rows.TryGetValue(_selectedItem, out ListViewRow? selected) && IsCurrentPrivateRow(selected)) return selected;
            foreach (ListViewItem item in _items)
                if (_rows.TryGetValue(item, out ListViewRow? row) && IsCurrentPrivateRow(row)) return row;
            return _emptyRow;
        }
    }
    internal bool TryGetRow(Control control, out ListView view, out ListViewItem? item, out bool header)
    {
        if (!IsDisposed && control is ListViewRow row && !row.IsDisposed && ReferenceEquals(row.Owner, this) && IsCurrentCorePartsTree &&
            (ReferenceEquals(row, _header) && ReferenceEquals(row.Parent, _content) ||
             ReferenceEquals(row, _emptyRow) && _items.Count == 0 && ReferenceEquals(row.Parent, _content) ||
             row.Item is { } candidate && Owns(candidate) && ReferenceEquals(_rows.GetValueOrDefault(candidate), row)))
        { view = this; item = row.Item; header = ReferenceEquals(row, _header); return true; }
        view = null!; item = null; header = false; return false;
    }
    internal static bool TryGetOwnedRow(Control control, out ListView view, out ListViewItem? item, out bool header)
    {
        if (control.IsDisposed) { view = null!; item = null; header = false; return false; }
        for (UiNode? current = control; current is not null; current = current.Parent)
            if (current is ListView candidate && candidate.TryGetRow(control, out view, out item, out header)) return true;
        view = null!; item = null; header = false; return false;
    }
    internal static bool TryGetOwnedViewport(UiElement viewport, out ListView view)
    {
        if (!viewport.IsDisposed && viewport.Parent is ListView candidate && ReferenceEquals(candidate._viewport, viewport))
        { view = candidate; return true; }
        view = null!; return false;
    }
    internal static bool TryGetOwnedHorizontalScrollBar(ScrollBar bar, out ListView view)
    {
        if (!bar.IsDisposed && bar.Parent is ListView candidate && ReferenceEquals(candidate._horizontalScrollBar, bar))
        { view = candidate; return true; }
        view = null!; return false;
    }
    internal bool TryGetStagedFocusIntent(out ListViewItem? item, out long generation, out long attachment, out ListViewFocusGuard guard, out bool structural)
    { item = _focusIntentItem; generation = _focusIntentGeneration; attachment = _focusIntentAttachment; guard = _focusIntentGuard; structural = _focusIntentKind == FocusIntentKind.Structural; return _focusIntentPending && !_focusIntentReady; }
    internal bool TryGetPendingFocusIntent(out ListViewItem? item, out long generation, out long attachment, out ListViewFocusGuard guard, out bool structural)
    { item = _focusIntentItem; generation = _focusIntentGeneration; attachment = _focusIntentAttachment; guard = _focusIntentGuard; structural = _focusIntentKind == FocusIntentKind.Structural; return _focusIntentPending; }
    internal void ClearFocusIntent(long generation, long attachment) { if (_focusIntentPending && _focusIntentGeneration == generation && _focusIntentAttachment == attachment) { _focusIntentPending = false; _focusIntentReady = false; _focusIntentItem = null; _focusIntentGuard = default; _focusIntentRetiredRow = null; _focusIntentRetiredRowAttachment = _focusIntentRetiredRowEligibilityGeneration = 0; _focusIntentSelectionAuthority = null; } }
    internal bool HasCurrentFocusIntent(out ListViewItem? item, out long generation, out long attachment, out ListViewFocusGuard guard, out bool structural)
    { item = _focusIntentItem; generation = _focusIntentGeneration; attachment = _focusIntentAttachment; guard = _focusIntentGuard; structural = _focusIntentKind == FocusIntentKind.Structural; return _focusIntentPending && _focusIntentReady; }
    internal bool IsCurrentFocusSelectionAuthority(long generation, long attachment)
    {
        if (!_focusIntentPending || _focusIntentGeneration != generation || _focusIntentAttachment != attachment) return false;
        return _focusIntentSelectionAuthority is not { } authority || IsSelectionFocusAuthorityCurrent(authority);
    }
    internal bool HasFocusSelectionAuthority(long generation, long attachment) => _focusIntentPending &&
        _focusIntentGeneration == generation && _focusIntentAttachment == attachment && _focusIntentSelectionAuthority is not null;
    internal bool TryAdvanceRetiredFocusGuard(ListViewRow retiredRow, long generation, long keyboardRevision, long inputRevision,
        long interactionGeneration, long nextInputRevision, long nextInteractionGeneration)
    {
        if (!_focusIntentPending || _focusIntentGeneration != generation || _focusIntentKind != FocusIntentKind.Structural ||
            !ReferenceEquals(_focusIntentRetiredRow, retiredRow) ||
            _focusIntentRetiredRowAttachment != _focusIntentGuard.OriginRowAttachmentVersion ||
            retiredRow.EligibilityGeneration != _focusIntentRetiredRowEligibilityGeneration ||
            _focusIntentGuard.KeyboardRevision != keyboardRevision || _focusIntentGuard.InputRevision != inputRevision ||
            _focusIntentGuard.InteractionGeneration != interactionGeneration || _focusIntentGuard.AttachmentVersion != AttachmentVersion ||
            _focusIntentGuard.LifecycleGeneration != _lifecycleGeneration || !_focusIntentGuard.RequiresViewFocus ||
            !ReferenceEquals(_focusIntentGuard.OriginRow, retiredRow) || _focusIntentGuard.OriginRowEligibilityGeneration != retiredRow.EligibilityGeneration ||
            _focusIntentGuard.ViewEligibilityGeneration != _eligibilityGeneration ||
            nextInputRevision != unchecked(inputRevision + 1) || nextInteractionGeneration != unchecked(interactionGeneration + 1)) return false;
        _focusIntentGuard = _focusIntentGuard with { InputRevision = nextInputRevision, InteractionGeneration = nextInteractionGeneration };
        _focusIntentRetiredRow = null; _focusIntentRetiredRowAttachment = _focusIntentRetiredRowEligibilityGeneration = 0;
        return true;
    }
    internal bool RevealPending => _revealRequested && _revealItem is not null;
    internal ListViewItem? RevealTarget => _revealItem;
    internal void ClearRevealRequest(long revision) { if (_revision == revision) _revealRequested = false; }
    internal void Navigate(EditorKey key)
    {
        Navigate(key, false, false);
    }
    internal void Navigate(EditorKey key, bool shift, bool control)
    {
        VerifyListViewThread(); if (_items.Count == 0) return;
        ListViewItem current = LogicalFocusedItem() ?? _focusedItem ?? _selectedItem ?? _items[0]; int index = _items.FindIndex(item => ReferenceEquals(item, current));
        ListViewItem? target = key switch { EditorKey.Up when index > 0 => _items[index - 1], EditorKey.Down when index >= 0 && index + 1 < _items.Count => _items[index + 1], EditorKey.Home => _items[0], EditorKey.End => _items[^1], _ => null };
        if (target is null) return;
        if (control && !shift && _selectionMode == ListViewSelectionMode.Extended) { FocusOnly(target); return; }
        SelectFromInput(target, shift, control);
    }
    private void FocusOnly(ListViewItem target)
    {
        _focusedItem = target; _revealItem = target; _revealRequested = true;
        long revision = _revision, attachment = AttachmentVersion, lifecycle = _lifecycleGeneration, serial = _selectionCommitSerial;
        ListViewSelectionMode mode = _selectionMode; ListViewItem? anchor = _selectionAnchor;
        ListViewFocusGuard guard = CaptureFocusGuard();
        if (IsDisposed || _revision != revision || AttachmentVersion != attachment || _lifecycleGeneration != lifecycle ||
            _selectionCommitSerial != serial || _selectionMode != mode || !ReferenceEquals(_selectionAnchor, anchor)) return;
        SelectionFocusAuthority authority = CaptureSelectionFocusAuthority();
        NotifyChanged(UiChangeKind.Layout);
        if (!IsDisposed && _revision == revision && AttachmentVersion == attachment && _lifecycleGeneration == lifecycle && _selectionCommitSerial == serial &&
            _selectionMode == mode && ReferenceEquals(_selectionAnchor, anchor) && IsSelectionFocusAuthorityCurrent(authority))
            RequestFocus(target, FocusIntentKind.Selection, guard, authority);
    }
    internal void OnCellTextChanged(ListViewItem item)
    {
        ResetTypeAhead();
        if (!ReferenceEquals(item.RawListView, this) || !_rows.TryGetValue(item, out ListViewRow? row)) return;
        ++_revision;
        if (!row.IsDisposed && IsCurrentPrivateRow(row)) { row.SetCells(item.CopyCells()); row.InvalidateCells(); }
        else NotifyChanged(UiChangeKind.Layout);
    }
    internal void SelectFromInput(ListViewItem item, Action<int>? notificationCheckpoint = null) => SelectFromInput(item, false, false, notificationCheckpoint);
    internal void SelectAllEligible()
    {
        VerifyListViewThread();
        if (_selectionMode != ListViewSelectionMode.Extended) return;
        long revision = _revision, attachment = AttachmentVersion; ListViewSelectionMode mode = _selectionMode; ListViewItem? anchor = _selectionAnchor;
        if (GetTypeAheadEligibility?.Invoke(this) is not { } eligibility || IsDisposed || _revision != revision || AttachmentVersion != attachment ||
            _selectionMode != mode || !ReferenceEquals(_selectionAnchor, anchor)) return;
        CommitSelection(eligibility.EligibleItems, false);
    }
    internal void ToggleFocusedSelection()
    {
        VerifyListViewThread();
        if (_selectionMode != ListViewSelectionMode.Extended) return;
        ListViewItem? focused = LogicalFocusedItem() ?? _focusedItem ?? _selectedItem;
        if (focused is null || !Owns(focused)) return;
        _focusedItem = focused; _revealItem = focused; _revealRequested = true;
        _selectionAnchor ??= focused;
        CommitSelection(_selectedItems.Contains(focused, ReferenceEqualityComparer.Instance)
            ? _selectedItems.Where(item => !ReferenceEquals(item, focused)).ToArray() : _selectedItems.Append(focused).ToArray(), false, focused);
    }
    internal void SelectFromInput(ListViewItem item, bool shift, bool control, Action<int>? notificationCheckpoint = null)
    {
        if (!Owns(item)) return;
        _focusedItem = item; _revealItem = item; _revealRequested = true;
        if (_selectionMode != ListViewSelectionMode.Extended || (!shift && !control))
            CommitSelection([item], true, item, item, setAnchor: true, notificationCheckpoint: notificationCheckpoint);
        else if (shift)
        {
            ListViewItem anchor = _selectionAnchor is { } saved && Owns(saved) ? saved : _selectedItem ?? item;
            int a = IndexOf(_items, anchor), b = IndexOf(_items, item);
            ListViewItem[] range = _items.Skip(Math.Min(a, b)).Take(Math.Abs(b - a) + 1).ToArray();
            CommitSelection(control ? _selectedItems.Concat(range).Distinct<ListViewItem>(ReferenceEqualityComparer.Instance).ToArray() : range,
                true, item, anchor, setAnchor: true, notificationCheckpoint: notificationCheckpoint);
        }
        else CommitSelection(_selectedItems.Contains(item, ReferenceEqualityComparer.Instance) ? _selectedItems.Where(candidate => !ReferenceEquals(candidate, item)).ToArray() : _selectedItems.Append(item).ToArray(),
            true, item, item, setAnchor: true, notificationCheckpoint: notificationCheckpoint);
    }
    private void ValidateCells(ListViewItem item) { if (item.CellCount != _columns.Count) throw new ArgumentException("The item cell count must match the column count.", nameof(item)); }
    private void CommitSelection(IEnumerable<ListViewItem> requested, bool requestFocus, ListViewItem? focusTarget = null,
        ListViewItem? anchorAfterChange = null, bool setAnchor = false, Action<int>? notificationCheckpoint = null)
    {
        long beforeProviderRevision = _revision, beforeProviderAttachment = AttachmentVersion, beforeProviderLifecycle = _lifecycleGeneration;
        ListViewSelectionMode beforeProviderMode = _selectionMode; ListViewItem? beforeProviderAnchor = _selectionAnchor;
        ListViewFocusGuard focusGuard = CaptureFocusGuard();
        if (IsDisposed || _revision != beforeProviderRevision || AttachmentVersion != beforeProviderAttachment || _lifecycleGeneration != beforeProviderLifecycle ||
            _selectionMode != beforeProviderMode || !ReferenceEquals(_selectionAnchor, beforeProviderAnchor))
            throw new InvalidOperationException("The ListView changed while focus authority was being captured.");
        ListViewItem[] supplied = requested.ToArray();
        if (IsDisposed || _revision != beforeProviderRevision || AttachmentVersion != beforeProviderAttachment || _lifecycleGeneration != beforeProviderLifecycle ||
            _selectionMode != beforeProviderMode || !ReferenceEquals(_selectionAnchor, beforeProviderAnchor))
            throw new InvalidOperationException("The ListView changed while selected items were enumerated.");
        if (supplied.Any(item => item is null || !Owns(item)) || supplied.Distinct(ReferenceEqualityComparer.Instance).Count() != supplied.Length)
            throw new ArgumentException("Selected items must be unique items owned by this view.", nameof(requested));
        ListViewItem[] next = _items.Where(item => supplied.Contains(item, ReferenceEqualityComparer.Instance)).ToArray();
        if (_selectionMode == ListViewSelectionMode.Single && next.Length > 1) throw new ArgumentException("Single selection permits at most one item.", nameof(requested));
        if (next.Length != supplied.Length) throw new ArgumentException("Selected items must belong to this view.", nameof(requested));
        ListViewItem[] old = _selectedItems;
        bool changed = !old.SequenceEqual(next, ReferenceEqualityComparer.Instance);
        bool anchorChanged = setAnchor && !ReferenceEquals(_selectionAnchor, anchorAfterChange);
        if (!changed && !anchorChanged)
        {
            if (focusTarget is not null) { _focusedItem = focusTarget; _revealItem = focusTarget; _revealRequested = true; }
            if (focusTarget is not null)
            {
                long focusRevision = _revision, focusAttachment = AttachmentVersion, focusLifecycle = _lifecycleGeneration, focusSerial = _selectionCommitSerial;
                SelectionFocusAuthority focusAuthority = CaptureSelectionFocusAuthority();
                NotifyChanged(UiChangeKind.Layout);
                notificationCheckpoint?.Invoke(1);
                if (requestFocus && !IsDisposed && _revision == focusRevision && AttachmentVersion == focusAttachment && _lifecycleGeneration == focusLifecycle &&
                    _selectionCommitSerial == focusSerial && ReferenceEquals(_selectedItems, old) && IsSelectionFocusAuthorityCurrent(focusAuthority))
                    RequestFocus(focusTarget, FocusIntentKind.Selection, focusGuard, focusAuthority);
            }
            return;
        }
        FocusIntentKind kind = _focusIntentPending && _focusIntentKind == FocusIntentKind.Structural ? FocusIntentKind.Structural : FocusIntentKind.Selection;
        EventHandler<ListViewSelectionChangedEventArgs>? handler = changed ? _selectionChanged : null;
        ListViewSelectionChangedEventArgs? args = changed ? new(old, next) : null;
        _selectedItems = next; _selectedItem = next.FirstOrDefault(); if (setAnchor) _selectionAnchor = anchorAfterChange;
        if (focusTarget is not null) _focusedItem = focusTarget;
        _revealItem = focusTarget is not null && Owns(focusTarget) ? focusTarget : _selectedItem; _revealRequested = _revealItem is not null;
        ++_revision; ++_tabCandidateRevision; long selectionSerial = ++_selectionCommitSerial; long attachment = AttachmentVersion; long lifecycle = _lifecycleGeneration;
        long commitRevision = _revision;
        ListViewSelectionMode commitMode = _selectionMode;
        ListViewItem? commitAnchor = _selectionAnchor;
        SelectionFocusAuthority authority = CaptureSelectionFocusAuthority();
        long stagedFocusGeneration = requestFocus && focusTarget is not null && focusGuard.RequiresViewFocus && _focusIntentGeneration == focusGuard.IntentGeneration
            ? StageFocusIntent(focusTarget, kind, focusGuard, retiredRow: null, selectionAuthority: authority) : 0;
        UpdateTabCandidate(notificationCheckpoint);
        bool current = !IsDisposed && AttachmentVersion == attachment && _lifecycleGeneration == lifecycle && _selectionCommitSerial == selectionSerial &&
            _revision == commitRevision && _selectionMode == commitMode && ReferenceEquals(_selectionAnchor, commitAnchor) && ReferenceEquals(_selectedItems, next);
        if (!current) { handler?.Invoke(this, args!); notificationCheckpoint?.Invoke(0); return; }
        NotifyChanged(UiChangeKind.Layout); notificationCheckpoint?.Invoke(1);
        current = !IsDisposed && AttachmentVersion == attachment && _lifecycleGeneration == lifecycle && _selectionCommitSerial == selectionSerial &&
            _revision == commitRevision && _selectionMode == commitMode && ReferenceEquals(_selectionAnchor, commitAnchor) && ReferenceEquals(_selectedItems, next);
        if (current && stagedFocusGeneration != 0) DispatchFocusIntent(stagedFocusGeneration);
        handler?.Invoke(this, args!); notificationCheckpoint?.Invoke(0);
    }
    private void RaiseSelection(ListViewItem? old, ListViewItem? next) => _selectionChanged?.Invoke(this, new(old, next));
    private ListViewItem? NeighborAtOldIndex(int index) => index + 1 < _items.Count ? _items[index + 1] : index > 0 ? _items[index - 1] : null;
    private bool HasViewFocus() => HasLogicalFocus?.Invoke(this) ?? _rows.Values.Any(row => row.IsFocused) || _emptyRow.IsFocused;
    private ListViewItem? LogicalFocusedItem() => GetLogicalFocusedItem?.Invoke(this) ?? _rows.FirstOrDefault(pair => pair.Value.IsFocused).Key;
    private Control? LogicalFocusedControl() => GetLogicalFocusedControl?.Invoke(this) ?? _rows.Values.Cast<Control>().Append(_emptyRow).FirstOrDefault(row => row.IsFocused);
    private ListViewFocusGuard CaptureFocusGuard()
    {
        if (CaptureFocusGuardProvider is { } provider) return provider(this);
        ListViewRow? origin = LogicalFocusedControl() is ListViewRow row && IsCurrentPrivateRow(row) ? row : null;
        return new(0, 0, 0, HasViewFocus() && origin is not null, AttachmentVersion, _lifecycleGeneration, _eligibilityGeneration,
            origin, origin?.AttachmentVersion ?? 0, origin?.EligibilityGeneration ?? 0, null, 0, _focusIntentGeneration);
    }
    private long StageFocusIntent(ListViewItem? item, FocusIntentKind kind, ListViewFocusGuard guard, ListViewRow? retiredRow,
        SelectionFocusAuthority? selectionAuthority = null)
    {
        if (IsDisposed || AttachmentVersion != guard.AttachmentVersion || _lifecycleGeneration != guard.LifecycleGeneration || _focusIntentGeneration != guard.IntentGeneration) return 0;
        ListViewRow? targetRow = item is null ? _emptyRow : _rows.GetValueOrDefault(item);
        _focusIntentPending = true; _focusIntentReady = false; _focusIntentItem = item; _focusIntentKind = kind;
        _focusIntentGuard = guard with { TargetRow = targetRow, TargetRowEligibilityGeneration = targetRow?.EligibilityGeneration ?? 0 };
        _focusIntentRetiredRow = retiredRow; _focusIntentRetiredRowAttachment = retiredRow?.AttachmentVersion ?? 0;
        _focusIntentRetiredRowEligibilityGeneration = retiredRow?.EligibilityGeneration ?? 0;
        _focusIntentSelectionAuthority = selectionAuthority;
        _focusIntentAttachment = guard.AttachmentVersion;
        return ++_focusIntentGeneration;
    }
    private void DispatchFocusIntent(long generation)
    {
        if (_focusIntentPending && _focusIntentGeneration == generation)
        { _focusIntentReady = true; FocusRequested?.Invoke(this, _focusIntentItem, generation, _focusIntentGuard); }
    }
    private void RequestFocus(ListViewItem? item, FocusIntentKind kind, ListViewFocusGuard guard, SelectionFocusAuthority? selectionAuthority = null)
    { long generation = StageFocusIntent(item, kind, guard, retiredRow: null, selectionAuthority); if (generation != 0) DispatchFocusIntent(generation); }
    private void CancelFocusIntent() { _focusIntentPending = false; _focusIntentReady = false; _focusIntentItem = null; _focusIntentGuard = default; _focusIntentRetiredRow = null; _focusIntentRetiredRowAttachment = _focusIntentRetiredRowEligibilityGeneration = 0; _focusIntentSelectionAuthority = null; ++_focusIntentGeneration; }
    private void UpdateTabCandidate(Action<int>? notificationCheckpoint = null)
    {
        long tabRevision = _tabCandidateRevision, selectionSerial = _selectionCommitSerial, attachment = AttachmentVersion, lifecycle = _lifecycleGeneration, revision = _revision;
        if (!_emptyRow.IsDisposed && IsCurrentPrivateRow(_emptyRow))
        {
            bool isTabStop = _isTabStop && _items.Count == 0;
            bool willNotify = _emptyRow.IsTabStop != isTabStop;
            _emptyRow.IsTabStop = isTabStop;
            notificationCheckpoint?.Invoke(willNotify ? 1 : 0);
        }
        if (!IsCurrentTabPass(tabRevision, selectionSerial, attachment, lifecycle, revision)) return;
        ListViewRow? candidate = null;
        HashSet<ListViewItem>? selectedItems = _selectedItems.Length > 1 ? new(_selectedItems, ReferenceEqualityComparer.Instance) : null;
        foreach (var pair in _rows.ToArray())
        {
            if (IsDisposed || !_rows.TryGetValue(pair.Key, out ListViewRow? current) || !ReferenceEquals(current, pair.Value) ||
                pair.Value.IsDisposed || !IsCurrentPrivateRow(pair.Value)) continue;
            candidate ??= TabCandidate;
            bool isTabStop = _isTabStop && ReferenceEquals(pair.Value, candidate);
            bool willNotify = pair.Value.IsTabStop != isTabStop;
            pair.Value.IsTabStop = isTabStop;
            notificationCheckpoint?.Invoke(willNotify ? 1 : 0);
            if (!IsCurrentTabPass(tabRevision, selectionSerial, attachment, lifecycle, revision)) return;
            if (IsDisposed || !IsCurrentCorePartsTree || !_rows.TryGetValue(pair.Key, out current) || !ReferenceEquals(current, pair.Value) ||
                pair.Value.IsDisposed || !IsCurrentPrivateRow(pair.Value)) return;
            bool selectedChanged = pair.Value.SetSelected(selectedItems?.Contains(pair.Key) ?? ReferenceEquals(pair.Key, _selectedItem));
            notificationCheckpoint?.Invoke(selectedChanged ? 1 : 0);
            if (!IsCurrentTabPass(tabRevision, selectionSerial, attachment, lifecycle, revision)) return;
            if (willNotify || selectedChanged || notificationCheckpoint is not null) candidate = null;
        }
    }
    private bool IsCurrentTabPass(long tabRevision, long selectionSerial, long attachment, long lifecycle, long revision) => !IsDisposed &&
        _tabCandidateRevision == tabRevision && _selectionCommitSerial == selectionSerial && AttachmentVersion == attachment && _lifecycleGeneration == lifecycle && _revision == revision;
    private SelectionFocusAuthority CaptureSelectionFocusAuthority() => new(_revision, _selectionCommitSerial, _selectionMode, _selectionAnchor,
        _selectedItems, AttachmentVersion, _lifecycleGeneration);
    private bool IsSelectionFocusAuthorityCurrent(SelectionFocusAuthority authority) => !IsDisposed && _revision == authority.Revision &&
        _selectionCommitSerial == authority.SelectionSerial && _selectionMode == authority.Mode && ReferenceEquals(_selectionAnchor, authority.Anchor) &&
        ReferenceEquals(_selectedItems, authority.SelectedItems) && AttachmentVersion == authority.Attachment && _lifecycleGeneration == authority.Lifecycle;
    private void ReconcileEmptyPlaceholder()
    {
        if (IsDisposed || !IsCurrentCorePartsTree || _emptyRow.IsDisposed) return;
        bool shouldExist = _items.Count == 0;
        if (shouldExist && _emptyRow.Parent is null) _content.Insert(1, _emptyRow);
        else if (!shouldExist && ReferenceEquals(_emptyRow.Parent, _content)) _content.Remove(_emptyRow);
    }
    internal override void OnAttached() { ResetTypeAhead(); ++_lifecycleGeneration; base.OnAttached(); }
    internal override void OnDetaching() { ResetTypeAhead(); RetireActiveColumnResize(); ++_lifecycleGeneration; _revealRequested = false; CancelFocusIntent(); ++_revision; FocusRequested = null; CaptureFocusGuardProvider = null; HasLogicalFocus = null; GetLogicalFocusedItem = null; GetLogicalFocusedControl = null; GetTypeAheadEligibility = null; base.OnDetaching(); }
    internal override void OnEnabledChanged(bool previous, bool current)
    {
        ++_eligibilityGeneration;
        bool restoredColumnWidths = !current && RetireActiveColumnResize();
        long attachment = AttachmentVersion, lifecycle = _lifecycleGeneration;
        if (restoredColumnWidths && !IsDisposed) NotifyColumnWidthChanged();
        if (IsDisposed || AttachmentVersion != attachment || _lifecycleGeneration != lifecycle) return;
        foreach (var pair in _rows.ToArray())
        {
            if (IsDisposed || AttachmentVersion != attachment) return;
            if (pair.Value.IsDisposed || !ReferenceEquals(_rows.GetValueOrDefault(pair.Key), pair.Value) || !IsCurrentPrivateRow(pair.Value)) continue;
            pair.Value.IsEnabled = IsEnabled;
            if (IsDisposed || AttachmentVersion != attachment || _lifecycleGeneration != lifecycle) return;
        }
        if (IsDisposed || AttachmentVersion != attachment || _lifecycleGeneration != lifecycle) return;
        if (!_header.IsDisposed && IsCurrentPrivateRow(_header)) _header.IsEnabled = IsEnabled;
        if (IsDisposed || AttachmentVersion != attachment || _lifecycleGeneration != lifecycle) return;
        if (!_emptyRow.IsDisposed && (_emptyRow.Parent is null || IsCurrentPrivateRow(_emptyRow))) _emptyRow.IsEnabled = IsEnabled;
        if (IsDisposed || AttachmentVersion != attachment || _lifecycleGeneration != lifecycle) return;
        if (!_horizontalScrollBar.IsDisposed && IsCurrentCorePartsTree) _horizontalScrollBar.IsEnabled = IsEnabled;
    }
    protected override void DisposeCore()
    {
        ReleaseItemsForDisposal();
        if (!_horizontalScrollBar.IsDisposed && _horizontalScrollBar.Parent is null) _horizontalScrollBar.Dispose();
        base.DisposeCore();
    }
    private void ReleaseItemsForDisposal()
    {
        RetireActiveColumnResize();
        ResetTypeAhead();
        _revealRequested = false; CancelFocusIntent(); ++_revision; _selectionChanged = null; _columnClicked = null; _itemCheckedChanged = null;
        FocusRequested = null; CaptureFocusGuardProvider = null; HasLogicalFocus = null; GetLogicalFocusedItem = null; GetLogicalFocusedControl = null; GetTypeAheadEligibility = null;
        ListViewRow[] rows = _rows.Values.ToArray();
        foreach (ListViewItem item in _items) item.RawListView = null;
        _rows.Clear(); _items.Clear(); _selectedItem = null; _selectedItems = []; _selectionAnchor = null; _focusedItem = null; _revealItem = null;
        foreach (ListViewRow row in rows) if (!row.IsDisposed && row.Parent is null) row.Dispose();
        if (!_header.IsDisposed && _header.Parent is null) _header.Dispose();
        if (!_emptyRow.IsDisposed && _emptyRow.Parent is null) _emptyRow.Dispose();
    }
    private enum FocusIntentKind { Selection, Structural }
    private readonly record struct SelectionFocusAuthority(long Revision, long SelectionSerial, ListViewSelectionMode Mode,
        ListViewItem? Anchor, ListViewItem[] SelectedItems, long Attachment, long Lifecycle);
}

internal sealed class ListViewTypeAheadSnapshot((UiElement Element, long Attachment, long Disable, long DragEligibility)[] elements, ListViewItem[] items, string[] labels)
{
    private readonly (UiElement Element, long Attachment, long Disable, long DragEligibility)[] _elements = elements;
    private readonly ListViewItem[] _items = items;
    private readonly string[] _labels = labels;
    internal bool Matches(ListViewTypeAheadSnapshot? other)
    {
        if (other is null || _elements.Length != other._elements.Length || _items.Length != other._items.Length || _labels.Length != other._labels.Length) return false;
        for (int i = 0; i < _elements.Length; i++)
            if (!ReferenceEquals(_elements[i].Element, other._elements[i].Element) || _elements[i].Attachment != other._elements[i].Attachment ||
                _elements[i].Disable != other._elements[i].Disable || _elements[i].DragEligibility != other._elements[i].DragEligibility) return false;
        for (int i = 0; i < _items.Length; i++) if (!ReferenceEquals(_items[i], other._items[i]) || !string.Equals(_labels[i], other._labels[i], StringComparison.Ordinal)) return false;
        return true;
    }
}

internal sealed class ListViewColumnWidths
{
    internal ListViewColumnWidths(double[] widths, double total)
    {
        Widths = Array.AsReadOnly(widths);
        Total = total;
    }
    internal IReadOnlyList<double> Widths { get; }
    internal double Total { get; }
}

internal sealed class ListViewColumnResizeOperation(ListViewColumnWidths startWidths, long identity)
{
    internal ListViewColumnWidths StartWidths { get; } = startWidths;
    internal long Identity { get; } = identity;
    internal bool IsActive { get; private set; } = true;
    internal void Retire() => IsActive = false;
}

internal sealed class ListViewRow : Control
{
    private readonly ListView _owner;
    private readonly ListViewItem? _item;
    private readonly IReadOnlyList<ListViewColumn> _columns;
    private readonly bool _header;
    private readonly string _placeholder;
    private IReadOnlyList<string> _cells;
    private bool _selected;
    private bool _pressed;
    private long _eligibilityGeneration;
    internal ListViewRow(ListView owner, ListViewItem? item, bool header, string placeholder = "")
    {
        _owner = owner; _item = item; _header = header; _placeholder = placeholder;
        _columns = owner.Columns;
        string[] cells = header ? _columns.Select(column => column.Caption).ToArray() : item?.CopyCells() ??
            [placeholder, .. Enumerable.Repeat(string.Empty, Math.Max(0, _columns.Count - 1))];
        _cells = Array.AsReadOnly(cells);
    }
    internal ListView Owner => _owner;
    internal ListViewItem? Item => _item;
    internal bool IsPressed => _pressed;
    internal long EligibilityGeneration => _eligibilityGeneration;
    internal bool SetSelected(bool value)
    {
        if (_selected == value) return false;
        _selected = value;
        return value ? AddClass("listview-selected") : RemoveClass("listview-selected");
    }
    internal void SetPressed(bool value) { if (_pressed == value) return; _pressed = value; NotifyChanged(UiChangeKind.State); }
    internal void SetCells(string[] cells) => _cells = Array.AsReadOnly(cells);
    internal void InvalidateCells() => NotifyChanged(UiChangeKind.Layout);
    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread(); TextContentMeasurer measure = context.MeasureText ?? throw new NotSupportedException("ListView intrinsic sizing requires a text measurement provider.");
        ListViewColumnWidths widths = _owner.ColumnWidths;
        double font = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> size) ? size.Value : FrameworkStyleDefaults.FontSizeFor(this);
        string? family = TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> effectiveFamily) ? effectiveFamily.Value : null;
        FontWeight weight = TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> effectiveWeight) ? effectiveWeight.Value : FontWeight.Normal;
        double lineHeight = 0;
        for (int i = 0; i < _columns.Count; i++)
        {
            string text = _header ? _columns[i].Caption : _item is null ? (i == 0 ? _placeholder : string.Empty) : i < _cells.Count ? _cells[i] : string.Empty;
            lineHeight = Math.Max(lineHeight, measure(text.Length == 0 ? "0" : text, family, font, wrap: false, weight).LineHeight);
        }
        ListViewCellInsets insets = FrameworkStyleDefaults.ListViewCellInsets;
        return new ContentMeasurement(0, widths.Total, lineHeight + insets.Top + insets.Bottom);
    }
    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbColor defaultForeground = !ControlEnabledState.IsEnabled(this) ? FrameworkStyleDefaults.TreeDisabledForeground.Value.Value :
            _header ? FrameworkStyleDefaults.TabHeaderForeground.Value.Value : _selected || _pressed
                ? FrameworkStyleDefaults.TreeSelectedForeground.Value.Value : FrameworkStyleDefaults.TreeCaptionForeground.Value.Value;
        RgbaColor? defaultBackground = !ControlEnabledState.IsEnabled(this) ? FrameworkStyleDefaults.TreeDisabledBackground.Value.Value :
            _header ? FrameworkStyleDefaults.TabHeaderBackground.Value.Value : _selected || _pressed
                ? FrameworkStyleDefaults.TreeSelectedBackground.Value.Value : FrameworkStyleDefaults.TreeCaptionBackground.Value.Value;
        RgbColor foreground = TryGetEffective(StyleProperties.Color, out EffectiveStyle<RgbColor> color) ? color.Value : defaultForeground;
        RgbaColor? background = TryGetEffective(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> bg) ? bg.Value : defaultBackground;
        double font = TryGetEffective(StyleProperties.FontSize, out EffectiveStyle<double> size) ? size.Value : FrameworkStyleDefaults.FontSizeFor(this);
        ListViewCellInsets insets = FrameworkStyleDefaults.ListViewCellInsets;
        RgbColor focus = TryGetEffective(StyleProperties.SliderFocusOutlineColor, out EffectiveStyle<RgbColor> focusColour)
            ? focusColour.Value : StyleProperties.SliderFocusOutlineColor.InitialValue;
        ListViewColumnWidths widths = _owner.ColumnWidths;
        return new ListViewRowDrawing(_columns, widths.Widths, _cells, !_header && _item is not null && _owner.CheckBoxes ? _item.RawIsChecked : null, _selected, IsFocused, foreground, background, font, focus,
            TryGetEffective(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
            TryGetEffective(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal,
            context.ChoiceArtwork, FrameworkStyleDefaults.ListViewCheckFocusInkValue, insets);
    }
    internal override void OnDetaching() { _pressed = false; base.OnDetaching(); }
    internal override void OnEnabledChanged(bool previous, bool current) { ++_eligibilityGeneration; base.OnEnabledChanged(previous, current); }
    internal override void ValidateLayoutContent() { VerifyOwnerThread(); if (InternalChildren.Count != 0) throw new NotSupportedException("ListView rows cannot contain child content."); }
    protected override void DisposeCore() { _pressed = false; base.DisposeCore(); }
}

internal sealed record ListViewRowDrawing(IReadOnlyList<ListViewColumn> Columns, IReadOnlyList<double> Widths, IReadOnlyList<string> Cells, bool? CheckState, bool Selected,
    bool Focused, RgbColor Foreground, RgbaColor? Background, double FontSize, RgbColor FocusColour, string? FontFamily, FontWeight Weight = FontWeight.Normal,
    ChoiceArtworkState? ChoiceArtwork = null, RgbColor CheckFocusColour = default, ListViewCellInsets CellInsets = default) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        var bounds = new LogicalBounds(0, 0, width, height);
        if (Background is { } background) context.FillRectangle(bounds, background);
        LogicalBounds markerSlot = CheckState.HasValue && Widths.Count != 0
            ? CheckMarkerGeometry.FirstCellContentSlot(bounds, Widths[0])
            : default;
        if (CheckState is { } checkedValue && markerSlot.Width > 0 && markerSlot.Height > 0)
            new CheckBoxDrawing(checkedValue, false, false, Foreground, CheckFocusColour, null, ChoiceArtwork)
                .DrawAt(context, CheckMarkerGeometry.Bounds(markerSlot));
        double x = 0;
        for (int i = 0; i < Columns.Count && x < width; i++)
        {
            double cellWidth = Math.Min(Widths[i], width - x);
            double left = i == 0 && CheckState.HasValue
                ? Math.Min(cellWidth, markerSlot.X + CheckMarkerGeometry.SlotWidth(markerSlot.Width))
                : Math.Min(cellWidth, CellInsets.Left);
            double right = Math.Min(Math.Max(0, cellWidth - left), CellInsets.Right);
            string value = i < Cells.Count ? Cells[i] : string.Empty;
            if (value.Length != 0 && cellWidth > left + right)
                context.DrawText(value, FontFamily, FontSize, Foreground, new LogicalBounds(x + left, CellInsets.Top,
                    Math.Max(0, cellWidth - left - right), Math.Max(0, height - CellInsets.Top - CellInsets.Bottom)), fontWeight: Weight);
            x += Widths[i];
        }
        if (Selected) context.FillRectangle(new LogicalBounds(0, Math.Max(0, height - 1), width, Math.Min(1, height)), FocusColour);
        if (Focused && width > 2 && height > 2)
        {
            context.FillRectangle(new LogicalBounds(0, 0, width, 1), FocusColour);
            context.FillRectangle(new LogicalBounds(0, height - 1, width, 1), FocusColour);
            context.FillRectangle(new LogicalBounds(0, 1, 1, height - 2), FocusColour); context.FillRectangle(new LogicalBounds(width - 1, 1, 1, height - 2), FocusColour);
        }
    }
}
