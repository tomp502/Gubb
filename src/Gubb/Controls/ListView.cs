using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;

namespace Gubb.Controls;

/// <summary>Defines the caption and initial logical width of a <see cref="ListView"/> column.</summary>
public sealed class ListViewColumn
{
    /// <summary>Creates a column definition.</summary>
    /// <param name="caption">The single-line header text.</param>
    /// <param name="width">The initial positive column width in logical units.</param>
    /// <exception cref="ArgumentNullException"><paramref name="caption"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The caption is not valid single-line text.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is not positive and finite.</exception>
    public ListViewColumn(string caption, double width)
    {
        ArgumentNullException.ThrowIfNull(caption);
        ListViewItem.ValidateCellText(caption, nameof(caption));
        if (!double.IsFinite(width) || width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        Caption = caption; Width = width;
    }
    /// <summary>Gets the column header text.</summary>
    public string Caption { get; }
    /// <summary>Gets the initial column width in logical units.</summary>
    public double Width { get; }
}
/// <summary>A row of single-line cell text owned by at most one <see cref="ListView"/> at a time.</summary>
/// <remarks>While inserted, read and change the item on its view's UI thread. Removing it, clearing the view, or disposing the view detaches it.</remarks>
public sealed class ListViewItem
{
    private readonly string[] _cells;
    private ListView? _listView;
    private bool _isChecked;
    /// <summary>Creates a row from its cell values.</summary>
    /// <param name="cells">The cell strings, copied into the item.</param>
    /// <exception cref="ArgumentNullException"><paramref name="cells"/> or one of its entries is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A cell contains control characters, line separators, or malformed UTF-16.</exception>
    public ListViewItem(IEnumerable<string> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        _cells = cells.Select(cell => ValidateCellText(cell, nameof(cells))).ToArray();
    }
    /// <summary>Gets a read-only copy of the current cell values.</summary>
    public IReadOnlyList<string> Cells { get { VerifyOwner(); return Array.AsReadOnly((string[])_cells.Clone()); } }
    /// <summary>Gets the owning list, or <see langword="null"/> while the item is not inserted.</summary>
    public ListView? ListView { get { VerifyOwner(); return _listView; } }
    internal ListView? RawListView { get => _listView; set => _listView = value; }
    /// <summary>Gets or sets the row's check state.</summary>
    /// <remarks>Changing the value while the item belongs to a list raises that list's <see cref="ListView.ItemCheckedChanged"/> event.</remarks>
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
    /// <summary>Replaces one cell value and refreshes its row.</summary>
    /// <param name="index">The zero-based cell index.</param>
    /// <param name="text">The new single-line value.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the row.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The value contains control characters, line separators, or malformed UTF-16.</exception>
    public void SetCellText(int index, string text)
    {
        VerifyOwner();
        if ((uint)index >= (uint)_cells.Length) throw new ArgumentOutOfRangeException(nameof(index));
        string valid = ValidateCellText(text, nameof(text));
        if (_cells[index] == valid) return;
        _cells[index] = valid;
        _listView?.OnCellTextChanged(this);
    }
    internal void VerifyOwner() => _listView?.VerifyOwnerThread();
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

/// <summary>Controls how many rows a <see cref="ListView"/> can select.</summary>
public enum ListViewSelectionMode
{
    /// <summary>At most one row is selected.</summary>
    Single,
    /// <summary>Keyboard and pointer gestures can select multiple rows.</summary>
    Extended
}

/// <summary>Immutable old and new row selections.</summary>
/// <remarks>The row lists are copied and read-only; they remain snapshots if the view changes later.</remarks>
public sealed class ListViewSelectionChangedEventArgs : EventArgs
{
    /// <summary>Creates event data for a single-row selection change.</summary>
    /// <param name="oldItem">The row selected before the change, or <see langword="null"/>.</param>
    /// <param name="newItem">The row selected after the change, or <see langword="null"/>.</param>
    public ListViewSelectionChangedEventArgs(ListViewItem? oldItem, ListViewItem? newItem) : this(oldItem is null ? Array.Empty<ListViewItem>() : [oldItem], newItem is null ? Array.Empty<ListViewItem>() : [newItem]) { }
    internal ListViewSelectionChangedEventArgs(IEnumerable<ListViewItem> oldItems, IEnumerable<ListViewItem> newItems)
    {
        OldItems = Array.AsReadOnly(oldItems.ToArray()); NewItems = Array.AsReadOnly(newItems.ToArray());
    }
    /// <summary>Gets the selected rows before the change, in list order.</summary>
    public IReadOnlyList<ListViewItem> OldItems { get; }
    /// <summary>Gets the selected rows after the change, in list order.</summary>
    public IReadOnlyList<ListViewItem> NewItems { get; }
    /// <summary>Gets the first previously selected row, or <see langword="null"/> when none was selected.</summary>
    public ListViewItem? OldItem => OldItems.FirstOrDefault();
    /// <summary>Gets the first newly selected row, or <see langword="null"/> when selection is empty.</summary>
    public ListViewItem? NewItem => NewItems.FirstOrDefault();
}

/// <summary>Identifies the column whose header was activated.</summary>
/// <param name="columnIndex">The zero-based column index.</param>
public sealed class ListViewColumnClickedEventArgs(int columnIndex) : EventArgs
{
    /// <summary>Gets the zero-based column index.</summary>
    public int ColumnIndex { get; } = columnIndex;
}

/// <summary>Describes a row check-state change.</summary>
/// <param name="item">The row whose check state changed.</param>
/// <param name="oldValue">The check state before the change.</param>
/// <param name="newValue">The check state after the change.</param>
public sealed class ListViewItemCheckedChangedEventArgs(ListViewItem item, bool oldValue, bool newValue) : EventArgs
{
    /// <summary>Gets the affected row.</summary>
    public ListViewItem Item { get; } = item;
    /// <summary>Gets the previous check state.</summary>
    public bool OldValue { get; } = oldValue;
    /// <summary>Gets the new check state.</summary>
    public bool NewValue { get; } = newValue;
}

internal readonly record struct ListViewFocusGuard(long KeyboardRevision, long InputRevision, long InteractionGeneration,
    bool RequiresViewFocus, long AttachmentVersion, long LifecycleGeneration, long ViewEligibilityGeneration,
    ListViewRow? OriginRow, long OriginRowAttachmentVersion, long OriginRowEligibilityGeneration,
    ListViewRow? TargetRow, long TargetRowEligibilityGeneration,
    long IntentGeneration);

/// <summary>A retained report list with resizable columns, row checks and single or extended selection.</summary>
/// <remarks>All members are accessed on the UI thread that owns this element. Column widths, selection and rows are owned by the view. Row and selection accessors return read-only snapshots. The viewport scrolls horizontally when total column width exceeds its available width; adjust columns with <see cref="SetColumnWidths(IReadOnlyList{double})"/>.</remarks>
public partial class ListView : UiElement
{
    internal override string TestingControlKind => "ListView";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.ListViewWidth);
        }
        if (!element.IsDisposed && ReferenceEquals(element.Parent, this) && ReferenceEquals(element, _viewport))
        {
            contribution.Add(FrameworkStyleDefaults.ListViewViewportHeight);
            contribution.Add(FrameworkStyleDefaults.ListViewViewportOverflowX);
            contribution.Add(FrameworkStyleDefaults.ListViewViewportOverflowY);
            contribution.Add(FrameworkStyleDefaults.ListViewViewportPaddingTop);
            contribution.Add(FrameworkStyleDefaults.ListViewViewportPaddingRight);
            contribution.Add(FrameworkStyleDefaults.ListViewViewportPaddingBottom);
            contribution.Add(FrameworkStyleDefaults.ListViewViewportPaddingLeft);
        }
        if (element is ScrollBar bar && TryGetOwnedHorizontalScrollBar(bar, out ListView barOwner) && ReferenceEquals(barOwner, this))
            contribution.Add(FrameworkStyleDefaults.ListViewScrollBarHeight);
        if (element is Control row && TryGetOwnedRow(row, out ListView rowOwner, out ListViewItem? item, out bool header) &&
            ReferenceEquals(rowOwner, this))
        {
            contribution.Discover(StyleProperties.ControlFocusMarkColor);
            contribution.Add(FrameworkStyleDefaults.ListViewCellInsetLeft);
            contribution.Add(FrameworkStyleDefaults.ListViewCellInsetRight);
            contribution.Add(FrameworkStyleDefaults.ListViewCellInsetTop);
            contribution.Add(FrameworkStyleDefaults.ListViewCellInsetBottom);
            bool selected = !header && item is not null && IsSelected(item);
            contribution.AddState(new FrameworkStateDefaults(
                !ControlEnabledState.IsEnabled(row) ? FrameworkStyleDefaults.TreeDisabledForeground
                : header ? FrameworkStyleDefaults.TabHeaderForeground
                : selected || row is ListViewRow foregroundRow && foregroundRow.IsPressed
                    ? FrameworkStyleDefaults.TreeSelectedForeground : FrameworkStyleDefaults.TreeCaptionForeground,
                !ControlEnabledState.IsEnabled(row) ? FrameworkStyleDefaults.TreeDisabledBackground
                : header ? FrameworkStyleDefaults.TabHeaderBackground
                : selected || row is ListViewRow backgroundRow && backgroundRow.IsPressed
                    ? FrameworkStyleDefaults.TreeSelectedBackground : FrameworkStyleDefaults.TreeCaptionBackground));
            return true;
        }
        return false;
    }

    internal override UiElement? ResolvePublicHitOwner(Control hit) =>
        ListView.TryGetOwnedRow(hit, out ListView owner, out _, out _) && ReferenceEquals(owner, this) ? this : null;
    internal override bool AllowsDescendantScrollBarKeyboardFocus => false;
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override bool IsEnabledForSelector => base.IsEnabledForSelector && SelectorAncestorsEnabled();
    private readonly IReadOnlyList<ListViewColumn> _columns;
    private readonly List<ListViewItem> _items = [];
    private readonly Dictionary<ListViewItem, ListViewRow> _rows = new(ReferenceEqualityComparer.Instance);
    private readonly UiElement _content = new();
    private readonly ScrollViewport _viewport = new();
    private readonly ScrollBar _horizontalScrollBar;
    private readonly ListViewRow _header;
    private readonly ListViewRow _emptyRow;
    private ListViewItem[] _selectedItems = [];
    private ListViewItem? _selectedItem => _selectedItems.Length == 0 ? null : _selectedItems[0];
    private ListViewItem? _selectionAnchor, _focusedItem, _revealItem;
    private bool _hasLogicalFocus;
    private ListViewItem? _logicalFocusedItem;
    private ListViewRow? _logicalFocusedControl;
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
    private long _revealGeneration;
    private EventHandler<ListViewSelectionChangedEventArgs>? _selectionChanged;
    private EventHandler<ListViewColumnClickedEventArgs>? _columnClicked;
    private bool _sortingItems;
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

    /// <summary>Creates a list view with the supplied columns and their initial widths.</summary>
    /// <param name="columns">At least one non-null column definition.</param>
    /// <exception cref="ArgumentNullException"><paramref name="columns"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The sequence is empty, contains a null column, or has widths whose positive finite sum cannot be represented.</exception>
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
        _content.AddChild(_header); _content.AddChild(_emptyRow); _viewport.AddChild(_content); AddChild(_viewport);
        _horizontalScrollBar = new ScrollBar(_viewport, ScrollBarOrientation.Horizontal);
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _horizontalScrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        _horizontalScrollBar.IsTabStop = false;
        AddChild(_horizontalScrollBar);
        RegisterBeforeDisposeCallback(ReleaseItemsForDisposal);
    }

    /// <summary>Initialises a list view from the compiled model supplied by Gubb's control factory.</summary>
    /// <param name="construction">The factory construction data containing the column definitions.</param>
    protected ListView(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<ListViewCompiledModel>().Columns.Select(column => new ListViewColumn(column.Caption, column.Width))) { }

    internal void InitializeCompiledFactoryModel(ListViewCompiledModel model)
    {
        foreach (string[] cells in model.Rows) AddItem(new ListViewItem(cells));
        if (model.SelectedIndex is int selected) SelectedItem = _items[selected];
    }

    /// <summary>Gets the immutable column definitions and their initial widths.</summary>
    public IReadOnlyList<ListViewColumn> Columns { get { VerifyOwnerThread(); return _columns; } }
    /// <summary>Gets a read-only snapshot of the currently applied column widths.</summary>
    public IReadOnlyList<double> CurrentColumnWidths { get { VerifyOwnerThread(); return _columnWidths.Widths; } }
    /// <summary>Replaces all current column widths as one update.</summary>
    /// <param name="widths">One positive finite logical width per column. The list is copied before publication.</param>
    /// <returns><see langword="true"/> if widths changed; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="widths"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The number of widths differs from <see cref="Columns"/>, or their sum is not finite.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A width is non-positive or non-finite.</exception>
    /// <exception cref="InvalidOperationException">A column resize is currently active.</exception>
    public bool SetColumnWidths(IReadOnlyList<double> widths)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(widths);
        int columnCount = _columns.Count;
        if (widths.Count != columnCount)
            throw new ArgumentException("The width count must match the column count.", nameof(widths));

        double[] copiedWidths = new double[columnCount];
        for (int i = 0; i < copiedWidths.Length; i++) copiedWidths[i] = widths[i];
        return PublishColumnWidths(copiedWidths);
    }

    /// <summary>Restores each column's width from its <see cref="ListViewColumn.Width"/> definition.</summary>
    /// <returns><see langword="true"/> if the current widths changed; otherwise <see langword="false"/>.</returns>
    /// <exception cref="InvalidOperationException">A column resize is currently active.</exception>
    public bool ResetColumnWidths()
    {
        VerifyOwnerThread();
        double[] defaults = _columns.Select(column => column.Width).ToArray();
        return PublishColumnWidths(defaults);
    }

    private bool PublishColumnWidths(double[] widths)
    {
        double total = 0;
        foreach (double width in widths)
        {
            if (!double.IsFinite(width) || width <= 0)
                throw new ArgumentOutOfRangeException(nameof(widths), "Column widths must be positive finite values.");
            total += width;
            if (!double.IsFinite(total))
                throw new ArgumentException("The sum of column widths must be finite.", nameof(widths));
        }

        if (HasActiveColumnResizeOperation)
            throw new InvalidOperationException("Column widths cannot be changed while a column resize is active.");

        if (_columnWidths.Total == total && _columnWidths.Widths.SequenceEqual(widths)) return false;

        _columnWidths = new ListViewColumnWidths(widths, total);
        NotifyColumnWidthChanged();
        return true;
    }

    /// <summary>Gets a read-only snapshot of the rows in display order.</summary>
    public IReadOnlyList<ListViewItem> Items { get { VerifyOwnerThread(); return Array.AsReadOnly(_items.ToArray()); } }
    /// <summary>
    /// Gets or sets the first selected row. Setting it replaces any extended selection.
    /// With row focus, navigation continues from that row.
    /// </summary>
    /// <exception cref="ArgumentException">A non-null row is not owned by this view.</exception>
    public ListViewItem? SelectedItem
    {
        get { VerifyOwnerThread(); return _selectedItem; }
        set
        {
            VerifyOwnerThread(); value?.VerifyOwner();
            if (value is not null && !Owns(value)) throw new ArgumentException("The selected item must belong to this view.", nameof(value));
            ListViewFocusGuard focusGuard = CaptureFocusGuard();
            bool requestFocus = value is not null && HasFocusedItemRow(focusGuard);
            CommitPreparedSelection(value is null ? [] : [value], focusGuard, requestFocus,
                value, value, setAnchor: true, preserveAnchorWhenEqual: true);
        }
    }
    /// <summary>Gets or sets the selection mode.</summary>
    /// <remarks>Changing to <see cref="ListViewSelectionMode.Single"/> retains the first selected row and clears the rest.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined selection mode.</exception>
    public ListViewSelectionMode SelectionMode
    {
        get { VerifyOwnerThread(); return _selectionMode; }
        set
        {
            VerifyOwnerThread();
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
    /// <summary>Gets a read-only snapshot of all selected rows in display order.</summary>
    public IReadOnlyList<ListViewItem> SelectedItems { get { VerifyOwnerThread(); return Array.AsReadOnly((ListViewItem[])_selectedItems.Clone()); } }
    /// <summary>
    /// Replaces the selection with unique rows owned by this view. With row focus, navigation
    /// continues from the first selected row.
    /// </summary>
    /// <param name="items">The rows to select; the resulting order follows the list, not enumeration order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An item is null, not owned by this view, duplicated, or exceeds the single-selection limit.</exception>
    /// <exception cref="InvalidOperationException">The view changes while <paramref name="items"/> is being enumerated.</exception>
    public void SetSelectedItems(IEnumerable<ListViewItem> items)
    {
        ArgumentNullException.ThrowIfNull(items); VerifyOwnerThread(); long revision = _revision, attachment = AttachmentVersion, lifecycle = _lifecycleGeneration; ListViewSelectionMode mode = _selectionMode; ListViewItem? anchor = _selectionAnchor;
        ListViewItem[] supplied = items.ToArray();
        if (IsDisposed || _revision != revision || AttachmentVersion != attachment || _lifecycleGeneration != lifecycle || _selectionMode != mode || !ReferenceEquals(_selectionAnchor, anchor)) throw new InvalidOperationException("The ListView changed while selected items were enumerated.");
        HashSet<ListViewItem> seen = new(ReferenceEqualityComparer.Instance);
        foreach (ListViewItem? item in supplied)
        {
            if (item is null) throw new ArgumentException("Selected items must be unique items owned by this view.", nameof(items));
            item.VerifyOwner();
            if (!seen.Add(item)) throw new ArgumentException("Selected items must be unique items owned by this view.", nameof(items));
            if (!ReferenceEquals(item.RawListView, this) || !_rows.TryGetValue(item, out ListViewRow? row) || !IsCurrentPrivateRow(row))
                throw new ArgumentException("Selected items must be unique items owned by this view.", nameof(items));
        }
        if (mode == ListViewSelectionMode.Single && supplied.Length > 1) throw new ArgumentException("Single selection permits at most one item.", nameof(items));
        ListViewItem[] ordered = OrderSelection(supplied, seen, nameof(items));
        ListViewFocusGuard focusGuard = CaptureFocusGuard();
        ListViewItem? first = ordered.FirstOrDefault();
        bool requestFocus = first is not null && HasFocusedItemRow(focusGuard);
        CommitPreparedSelection(ordered, focusGuard, requestFocus, requestFocus ? first : null,
            anchorAfterChange: first, setAnchor: true, preserveAnchorWhenEqual: true);
    }
    /// <summary>Gets or sets whether the list participates in keyboard tab navigation.</summary>
    public bool IsTabStop { get { VerifyOwnerThread(); return _isTabStop; } set { VerifyOwnerThread(); if (_isTabStop != value) { _isTabStop = value; ++_tabCandidateRevision; UpdateTabCandidate(); } } }
    /// <summary>Gets or sets whether rows display check boxes.</summary>
    public bool CheckBoxes
    {
        get { VerifyOwnerThread(); return _checkBoxes; }
        set
        {
            VerifyOwnerThread();
            if (_checkBoxes == value) return;
            _checkBoxes = value; ++_revision;
            NotifyChanged(UiChangeKind.Layout);
        }
    }
    /// <summary>Gets the local style of the internal scrolling viewport.</summary>
    public LocalStyle ViewportStyle { get { VerifyOwnerThread(); return _viewport.LocalStyle; } }
    /// <summary>Raised synchronously after the selected rows change.</summary>
    /// <remarks>The event arguments contain read-only copies of the old and new selections.</remarks>
    public event EventHandler<ListViewSelectionChangedEventArgs>? SelectionChanged { add { VerifyOwnerThread(); _selectionChanged += value; } remove { VerifyOwnerThread(); _selectionChanged -= value; } }
    /// <summary>Raised when a column header is activated.</summary>
    public event EventHandler<ListViewColumnClickedEventArgs>? ColumnClicked { add { VerifyOwnerThread(); _columnClicked += value; } remove { VerifyOwnerThread(); _columnClicked -= value; } }

    /// <summary>Raises <see cref="SelectionChanged"/>.</summary>
    /// <param name="args">The immutable old and new selections.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnSelectionChanged(args)</c> to deliver the public event. The hook runs synchronously after the selection has been committed.</remarks>
    protected virtual void OnSelectionChanged(ListViewSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _selectionChanged?.Invoke(this, args);
    }

    /// <summary>Raises <see cref="ColumnClicked"/>.</summary>
    /// <param name="args">The activated column index.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnColumnClicked(args)</c> to deliver the public event.</remarks>
    protected virtual void OnColumnClicked(ListViewColumnClickedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _columnClicked?.Invoke(this, args);
    }

    /// <summary>Sorts rows using the supplied comparison while keeping equal rows in their current relative order.</summary>
    /// <param name="comparison">A comparison of two rows.</param>
    /// <remarks>Selection follows row identity, while display order changes. Comparisons run synchronously on the owner thread and must not mutate the view.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="comparison"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Sorting is recursive, or the view's owned row structure or item sequence changes during comparison.</exception>
    public void SortItems(Comparison<ListViewItem> comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        VerifyOwnerThread();
        if (_sortingItems) throw new InvalidOperationException("A ListView cannot be sorted recursively.");
        if (IsDisposed || IsDetaching || !IsCurrentCorePartsTree || !HasCurrentItemRows())
            throw new InvalidOperationException("The ListView private parts must remain in their owned positions before sorting items.");
        if (_items.Count < 2) return;

        ListViewItem[] original = _items.ToArray();
        _sortingItems = true;
        try
        {
            var sorted = original.Select((item, index) => (Item: item, Index: index)).ToArray();
            Array.Sort(sorted, (left, right) =>
            {
                int result = comparison(left.Item, right.Item);
                return result != 0 ? result : left.Index.CompareTo(right.Index);
            });
            VerifyOwnerThread();
            if (IsDisposed || IsDetaching || !IsCurrentCorePartsTree || !HasCurrentItemRows() ||
                !_items.SequenceEqual(original, ReferenceEqualityComparer.Instance))
                throw new InvalidOperationException("The ListView items or owned rows changed while the sort comparison was running.");
            ListViewItem[] nextItems = sorted.Select(entry => entry.Item).ToArray();
            UiNode[] nextChildren = new UiNode[nextItems.Length + 1];
            nextChildren[0] = _header;
            for (int i = 0; i < nextItems.Length; i++) nextChildren[i + 1] = _rows[nextItems[i]];
            _content.ValidateChildPermutation(nextChildren);
            if (nextItems.SequenceEqual(original, ReferenceEqualityComparer.Instance)) return;
            _items.Clear(); _items.AddRange(nextItems);
            HashSet<ListViewItem> selected = new(_selectedItems, ReferenceEqualityComparer.Instance);
            _selectedItems = nextItems.Where(selected.Remove).ToArray();
            ++_revision;
            long sortedRevision = _revision, sortedAttachment = AttachmentVersion;
            ListViewSelectionMode sortedMode = _selectionMode; ListViewItem? sortedAnchor = _selectionAnchor;
            ListViewItem[] sortedSelection = _selectedItems;
            ResetTypeAhead();
            _content.CommitValidatedChildPermutation(nextChildren);
            if (!IsDisposed && _revision == sortedRevision && AttachmentVersion == sortedAttachment && _selectionMode == sortedMode &&
                ReferenceEquals(_selectionAnchor, sortedAnchor) && ReferenceEquals(_selectedItems, sortedSelection) && IsCurrentCorePartsTree)
            { ++_tabCandidateRevision; UpdateTabCandidate(); }
        }
        finally { _sortingItems = false; }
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

    /// <summary>Raised synchronously after an item's check state changes while it belongs to this view.</summary>
    /// <remarks>Setting an item to its current check value does not raise the event.</remarks>
    public event EventHandler<ListViewItemCheckedChangedEventArgs>? ItemCheckedChanged { add { VerifyOwnerThread(); _itemCheckedChanged += value; } remove { VerifyOwnerThread(); _itemCheckedChanged -= value; } }

    /// <summary>Raises <see cref="ItemCheckedChanged"/>.</summary>
    /// <param name="args">The affected item and its old and new check states.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnItemCheckedChanged(args)</c> to deliver the public event.</remarks>
    protected virtual void OnItemCheckedChanged(ListViewItemCheckedChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _itemCheckedChanged?.Invoke(this, args);
    }

    private void PublishSelectionChanged(EventHandler<ListViewSelectionChangedEventArgs>? handler,
        ListViewSelectionChangedEventArgs args)
    {
        DispatchEvent(args, OnSelectionChanged, () => handler?.Invoke(this, args));
    }

    internal void OnItemCheckedChanged(ListViewItem item, bool oldValue, bool newValue)
    {
        VerifyOwnerThread();
        if (!Owns(item)) return;
        ++_revision;
        EventHandler<ListViewItemCheckedChangedEventArgs>? handler = _itemCheckedChanged;
        ListViewItemCheckedChangedEventArgs args = new(item, oldValue, newValue);
        NotifyChanged(UiChangeKind.State);
        DispatchEvent(args, OnItemCheckedChanged, () => handler?.Invoke(this, args));
    }

    /// <summary>Appends an unattached row.</summary>
    /// <param name="item">The row to add.</param>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The row has a different number of cells than this view has columns.</exception>
    /// <exception cref="InvalidOperationException">The row already belongs to a view or the view's owned row structure is invalid.</exception>
    public void AddItem(ListViewItem item)
    {
        VerifyOwnerThread();
        InsertItem(_items.Count, item);
    }
    /// <summary>Inserts an unattached row at a display index.</summary>
    /// <param name="index">The zero-based insertion index, from zero through <see cref="Items"/> count.</param>
    /// <param name="item">The row to insert.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the insertion range.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The row has a different number of cells than this view has columns.</exception>
    /// <exception cref="InvalidOperationException">The item already belongs to a view or the view's owned row structure is invalid.</exception>
    public void InsertItem(int index, ListViewItem item)
    {
        ArgumentNullException.ThrowIfNull(item); VerifyOwnerThread(); item.VerifyOwner();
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
        try { _content.InsertChild(index + 1, row); }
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
    /// <summary>Removes a row and detaches it from this view.</summary>
    /// <param name="item">The row to remove.</param>
    /// <returns><see langword="true"/> if the row belonged to this view; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> is <see langword="null"/>.</exception>
    public bool RemoveItem(ListViewItem item)
    {
        ArgumentNullException.ThrowIfNull(item); VerifyOwnerThread(); item.VerifyOwner();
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
            _selectedItems = nextItems;
            if (_selectionMode == ListViewSelectionMode.Single)
            {
                _selectionAnchor = _selectedItem;
                SetRevealRequest(_selectedItem);
            }
        }
        if (ReferenceEquals(_focusedItem, item)) _focusedItem = focusFallback;
        if (ReferenceEquals(_selectionAnchor, item)) _selectionAnchor = null;
        if (ReferenceEquals(_revealItem, item))
        {
            SetRevealRequest(focusedRemoved ? focusFallback : null);
        }
        long stagedFocusGeneration = 0;
        if (focusGuard.RequiresViewFocus && shouldRequestFocus && !IsDisposed && AttachmentVersion == mutationAttachment && _lifecycleGeneration == mutationLifecycle &&
            _focusIntentGeneration == focusGuard.IntentGeneration && _selectionCommitSerial == selectionSerial)
            stagedFocusGeneration = StageFocusIntent(pendingStructural ? pendingFallback : focusFallback ?? pendingFallback,
                FocusIntentKind.Structural, focusGuard, focusedRemoved ? row : null);
        else if (pendingRemoved && _focusIntentGeneration == focusGuard.IntentGeneration) CancelFocusIntent();
        if (IsCurrentCorePartsTree) ReconcileEmptyPlaceholder();
        if (!row.IsDisposed && IsCurrentCorePartsTree && ReferenceEquals(row.Parent, _content)) _content.RemoveChild(row);
        if (!row.IsDisposed && row.Parent is null) row.Dispose();
        if (!IsDisposed && IsCurrentCorePartsTree) { ReconcileEmptyPlaceholder(); if (!IsDisposed) UpdateTabCandidate(); }
        if (stagedFocusGeneration != 0)
        {
            if (!IsDisposed && AttachmentVersion == mutationAttachment && _lifecycleGeneration == mutationLifecycle && _selectionCommitSerial == selectionSerial)
                DispatchFocusIntent(stagedFocusGeneration);
            else ClearFocusIntent(stagedFocusGeneration, mutationAttachment);
        }
        if (selected) PublishSelectionChanged(selectionHandler, selectionArgs!);
        return true;
    }
    /// <summary>Removes and detaches all rows, clearing selection and checkable row ownership.</summary>
    /// <remarks>If cleanup or notification fails, the first exception is rethrown; multiple failures are reported as an <see cref="AggregateException"/> after the rows have been retired as far as possible.</remarks>
    /// <exception cref="AggregateException">Multiple failures occur while retiring rows or completing notifications.</exception>
    public void ClearItems()
    {
        VerifyOwnerThread(); if (_items.Count == 0) return;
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
        _rows.Clear(); _items.Clear(); _selectedItems = []; _selectionAnchor = null; _focusedItem = null; SetRevealRequest(null);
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
                try { _content.RemoveChild(row); } catch (Exception error) { (failures ??= []).Add(error); }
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
        if (selectionArgs is not null)
            CaptureFailure(() => PublishSelectionChanged(selectionHandler, selectionArgs));
        if (failures is { Count: 1 }) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures is { Count: > 1 }) throw new AggregateException("ListView.ClearItems encountered multiple failures while retiring rows and completing notifications.", failures);
    }

    private readonly record struct ClearRowStamp(UiElement? Parent, long ParentLinkRevision, long AttachmentVersion, bool WasAttached)
    {
        internal static ClearRowStamp Capture(ListViewRow row) =>
            new(row.Parent, row.ParentLinkRevision, row.AttachmentVersion, row.OwnerThreadId.HasValue);
    }
    /// <summary>Requests that the selected row be brought into the visible viewport.</summary>
    /// <remarks>The request is applied when the view has current layout; it has no effect when there is no selected row.</remarks>
    public void RevealSelectedItem()
    {
        VerifyOwnerThread(); if (_selectedItem is null) return; SetRevealRequest(_selectedItem); ++_revision; NotifyChanged(UiChangeKind.Layout);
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
        VerifyOwnerThread();
        if (!TypeAheadText.IsValidInput(text)) { ResetTypeAhead(); return; }
        long modelRevision = _revision, attachment = AttachmentVersion; ListViewSelectionMode mode = _selectionMode; ListViewItem? anchor = _selectionAnchor;
        if (CaptureTypeAheadEligibility() is not { } eligibility || IsDisposed || _revision != modelRevision || AttachmentVersion != attachment ||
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
        VerifyOwnerThread();
        ResetTypeAhead();
        if (layout is null || !layout.TryGetDisplayBounds(_viewport, out LayoutBox viewportBox)) return;

        ListViewItem[] originalItems = _items.ToArray(); long modelRevision = _revision, attachment = AttachmentVersion;
        ListViewSelectionMode mode = _selectionMode; ListViewItem? selectionAnchor = _selectionAnchor;
        ListViewItem? logicalFocus = LogicalFocusedItem();
        ListViewItem? selectedItem = _selectedItem;
        if (!double.IsFinite(viewportBox.ContentBox.Height) || viewportBox.ContentBox.Height <= 0 ||
            CaptureTypeAheadEligibility() is not { } eligibility || IsDisposed || _revision != modelRevision || AttachmentVersion != attachment ||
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
    internal override bool TryChooseFocusPart(Control? current, Func<Control, Func<bool>, bool> choose)
    {
        if (current is not null && !current.IsDisposed && current.OwnerThreadId == OwnerThreadId && current.IsAttached &&
            TryGetOwnedRow(current, out ListView currentOwner, out ListViewItem? currentItem, out bool currentHeader) &&
            ReferenceEquals(currentOwner, this) && !currentHeader && current is ListViewRow currentRow &&
            IsCurrentPrivateRow(currentRow) && choose(current, () => IsCurrentFocusRow(currentRow, currentItem))) return true;
        if (SelectedItem is { } selected)
        {
            ListViewRow? row = Row(selected);
            if (row is not null && choose(row, () => ReferenceEquals(selected.RawListView, this) &&
                IsCurrentFocusRow(row, selected) && ReferenceEquals(Row(selected), row))) return true;
        }
        foreach (ListViewItem item in Items)
        {
            ListViewRow? row = Row(item);
            if (row is not null && choose(row, () => ReferenceEquals(item.RawListView, this) &&
                IsCurrentFocusRow(row, item) && ReferenceEquals(Row(item), row))) return true;
        }
        if (Items.Count == 0)
        {
            ListViewRow empty = EmptyRow;
            if (choose(empty, () => IsCurrentFocusRow(empty, null) && ReferenceEquals(EmptyRow, empty))) return true;
        }
        return true;
    }
    internal bool IsFocusIntentTargetValid(ListViewItem? item) => item is null ? _items.Count == 0 && IsCurrentPrivateRow(_emptyRow) : Owns(item);
    internal bool IsStagedFocusIntentTargetValid(ListViewItem? item, ListViewRow row) => !IsDisposed && IsCurrentCorePartsTree && !row.IsDisposed &&
        (item is null ? _items.Count == 0 && ReferenceEquals(row, _emptyRow) : ReferenceEquals(row.Item, item) &&
            ReferenceEquals(item.RawListView, this) && ReferenceEquals(_rows.GetValueOrDefault(item), row));
    internal long FocusIntentGeneration => _focusIntentGeneration;
    internal long LifecycleGeneration => _lifecycleGeneration;
    internal long EligibilityGeneration => _eligibilityGeneration;
    internal long Revision => _revision;
    internal override long FocusModelRevision => Revision;
    internal override long FocusLifecycleRevision => LifecycleGeneration;
    internal override bool IsFocusModelCurrent(long modelRevision, long lifecycleRevision) =>
        Revision == modelRevision && LifecycleGeneration == lifecycleRevision;
    internal override bool IsCompositeFocusOwnerEnabled() => AreInputPartsEnabled;
    internal override bool IsLogicalFocusOwnerEnabled(bool isCurrentRootMember) =>
        AreInputPartsEnabled;
    internal override bool AreInputPartsEnabled =>
        !IsDisposed && IsEnabled && !ControlCoordinator.HasDisabledControlAncestor(this);
    internal KeyboardState? CaptureKeyboardState(ListViewRow row) =>
        TryGetRow(row, out _, out ListViewItem? item, out bool header)
            ? new(this, row, item, header, _revision, AttachmentVersion, row.AttachmentVersion, _selectionMode)
            : null;
    internal bool IsCurrentKeyboardState(KeyboardState state) => ReferenceEquals(state.Owner, this) &&
        !IsDisposed && !state.Row.IsDisposed && _revision == state.Revision && AttachmentVersion == state.AttachmentVersion &&
        state.Row.AttachmentVersion == state.RowAttachment && _selectionMode == state.SelectionMode &&
        TryGetRow(state.Row, out _, out ListViewItem? item, out bool header) && ReferenceEquals(item, state.Item) && header == state.Header;
    internal bool SupportsSelectAll(KeyboardState state) => IsCurrentKeyboardState(state) && !state.Header &&
        state.SelectionMode == ListViewSelectionMode.Extended;
    internal void SelectAll(KeyboardState state) { if (SupportsSelectAll(state)) SelectAllEligible(); }
    internal bool SupportsControlSpace(KeyboardState state) => SupportsSelectAll(state);
    internal void ToggleSelection(KeyboardState state) { if (SupportsControlSpace(state)) ToggleFocusedSelection(); }
    internal bool HandleControlSpace(KeyboardState state, ListViewRow row, bool control, bool alt, bool super,
        bool currentKeyboardTarget, ListViewRowGestureAdmission? gesture)
    {
        if (!control || alt || super || !ReferenceEquals(state.Row, row) || !currentKeyboardTarget ||
            !SupportsControlSpace(state)) return false;
        if (gesture is { } admittedGesture && ReferenceEquals(admittedGesture.Row, row) && IsCurrentRowGesture(admittedGesture))
            ToggleSelection(state);
        return true;
    }
    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (focusedPart is not ListViewRow row || !TryGetRow(row, out _, out _, out bool header) || header) return false;
        if ((key == EditorKey.SelectAll || key is EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End or EditorKey.Left or EditorKey.Right) &&
            !root.IsCollectionNavigationEntryAvailableForOwner(row)) return false;
        if (key == EditorKey.SelectAll)
        {
            if (!control || alt || super || CaptureKeyboardState(row) is not { } selectAllState || !SupportsSelectAll(selectAllState))
                return false;
            ControlCoordinator.FocusedKeyStamp selectAllStamp = root.CaptureFocusedKeyStampForOwner(row, captureDisable: true);
            root.EnsureCurrentForOwner();
            if (!root.IsFocusedKeyStampCurrentForOwner(selectAllStamp) || !IsCurrentKeyboardState(selectAllState)) return true;
            SelectAll(selectAllState);
            return true;
        }
        if (alt || super) return false;
        if (key is EditorKey.Left or EditorKey.Right)
        {
            if (shift || control) return false;
            ListViewRow? pendingFocusRow = null;
            if (HasCurrentFocusIntent(out ListViewItem? pendingItem, out long generation, out long attachment,
                out _, out bool structural) && !structural && pendingItem is not null &&
                IsCurrentFocusSelectionAuthority(generation, attachment))
                pendingFocusRow = Row(pendingItem);

            Control? navigationTarget = root.RefreshCollectionNavigationTarget(row, pendingFocusRow);
            if (navigationTarget is not ListViewRow navigationRow || !IsCurrentFocusRow(navigationRow, navigationRow.Item))
                return true;
            if (!root.IsInputListViewOwnerEligible(this)) return true;

            HorizontalScrollBar.KeyPressed(key == EditorKey.Left ? RangeControlKey.Left : RangeControlKey.Right);
            root.MarkCollectionOwnerChanged();
            return true;
        }
        if (key is not (EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End)) return false;
        if (_selectionMode != ListViewSelectionMode.Extended && (shift || control)) return false;
        if (row.Item is not { } item) return true;
        ListViewRowGestureAdmission gesture = CaptureRowGesture(row, item);
        ControlCoordinator.FocusedKeyStamp stamp = root.CaptureFocusedKeyStampForOwner(row, captureDisable: true);
        root.EnsureCurrentForOwner();
        if (!root.IsFocusedKeyStampCurrentForOwner(stamp) || !root.IsInputListViewOwnerEligible(this) ||
            !IsCurrentRowGesture(gesture)) return true;
        Navigate(key, shift, control);
        return true;
    }
    internal override bool HandleCollectionPageNavigation(ControlCoordinator root, Control focused, bool forward,
        bool shift, bool control)
    {
        if (!root.IsCollectionNavigationEntryAvailableForOwner(focused) || !root.IsInputListViewOwnerEligible(this) ||
            focused is not ListViewRow row || CaptureKeyboardState(row) is not { } state || state.Header || state.Item is null ||
            state.SelectionMode != ListViewSelectionMode.Extended && (shift || control)) return false;
        ControlCoordinator.CollectionPageNavigationStamp stamp =
            root.CaptureCollectionPageNavigationStampForOwner(this, row);
        root.EnsureCurrentForOwner();
        if (!IsCurrentKeyboardState(state) || !root.IsInputListViewOwnerEligible(this) ||
            !root.TryReserveCollectionPageNavigationForOwner(stamp, this, row, out BlockLayoutResult? layout)) return true;
        PageNavigate(forward, layout, shift, control);
        return true;
    }
    internal readonly record struct KeyboardState(ListView Owner, ListViewRow Row, ListViewItem? Item, bool Header,
        long Revision, long AttachmentVersion, long RowAttachment, ListViewSelectionMode SelectionMode);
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
    internal ListViewColumnResizeOperation? BeginColumnResize(ListViewColumnWidths startWidths, int column)
    {
        if (IsDisposed || !ReferenceEquals(_columnWidths, startWidths) || _activeColumnResizeOperation is not null ||
            (uint)column >= (uint)startWidths.Widths.Count) return null;
        var operation = new ListViewColumnResizeOperation(startWidths, unchecked(++_nextColumnResizeIdentity), column);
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

    internal override bool OwnsScrollBarViewport(ScrollViewport viewport) =>
        ReferenceEquals(viewport, _viewport) && ReferenceEquals(_viewport.Parent, this);

    internal override IScrollBarViewportOperation? BeginScrollBarViewportOperation(ScrollBar bar,
        long inputRevision, long focusRevision, long interactionGeneration) =>
        BeginScrollBarCapture(bar, inputRevision, focusRevision, interactionGeneration);

    internal override bool AllowsHorizontalScrollForBringIntoView(UiElement viewport) =>
        viewport is not ScrollViewport scrollViewport || !OwnsViewport(scrollViewport);
    internal ListViewRow EmptyRow => _emptyRow;
    internal ListViewRow Header => _header;
    internal void RaiseColumnClicked(int columnIndex)
    {
        OnColumnClicked(new ListViewColumnClickedEventArgs(columnIndex));
    }
    internal ScrollBar HorizontalScrollBar => _horizontalScrollBar;
    internal override bool TryCollectScrollBarDisableDependencies(ScrollBar bar, Action<UiElement> add)
    {
        add(this);
        for (UiNode? node = Parent; node is not null; node = node.Parent)
            if (node is Control ancestor) add(ancestor);
        return true;
    }
    internal override bool TryGetScrollInputEnabled(UiElement scrollPart, ControlCoordinator coordinator, out bool enabled)
    {
        bool owns = ReferenceEquals(scrollPart, this) || ReferenceEquals(scrollPart, _viewport) ||
            scrollPart is ScrollBar bar && ReferenceEquals(bar.Viewport, _viewport);
        enabled = owns && coordinator.IsListViewScrollOwnerEnabled(this);
        return owns;
    }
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
    internal override void RecordLogicalFocus(Control control)
    {
        VerifyOwnerThread();
        if (control is not ListViewRow row || !TryGetRow(row, out _, out ListViewItem? item, out bool header) || header) return;
        _hasLogicalFocus = true;
        _logicalFocusedItem = item;
        _logicalFocusedControl = row;
    }
    internal override void ClearLogicalFocus()
    {
        VerifyOwnerThread();
        _hasLogicalFocus = false;
        _logicalFocusedItem = null;
        _logicalFocusedControl = null;
    }
    internal override void ResetLogicalFocusTypeAhead() => ResetTypeAhead();
    internal override bool IsTypeAheadFocusCandidate(Control focused, bool rootEligible)
    {
        bool eligible = rootEligible && focused is ListViewRow row &&
            TryGetRow(row, out _, out ListViewItem? item, out bool header) && item is not null && !header;
        if (!eligible) ResetTypeAhead();
        return eligible;
    }
    internal override void RouteTypeAheadText(Control focused, string text)
    {
        if (focused is ListViewRow row && TryGetRow(row, out _, out ListViewItem? item, out bool header) && item is not null && !header)
            TypeAhead(text);
    }
    internal static bool TryGetOwnedRow(Control control, out ListView view, out ListViewItem? item, out bool header)
    {
        if (control.IsDisposed) { view = null!; item = null; header = false; return false; }
        for (UiNode? current = control; current is not null; current = current.Parent)
            if (current is ListView candidate && candidate.TryGetRow(control, out view, out item, out header)) return true;
        view = null!; item = null; header = false; return false;
    }
    internal override bool TryGetOwnedPartSelectorEnabled(UiElement part, out bool enabled)
    {
        if (part is Control control && TryGetOwnedRow(control, out ListView owner, out _, out _) && ReferenceEquals(owner, this))
        {
            enabled = IsEnabledForSelector;
            return true;
        }
        enabled = false;
        return false;
    }
    private bool SelectorAncestorsEnabled()
    {
        for (UiElement? ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
            if (ancestor is Control control && !control.IsEnabled) return false;
        return true;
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
    private void SetRevealRequest(ListViewItem? item)
    {
        _revealItem = item;
        _revealRequested = item is not null;
        unchecked { _revealGeneration++; }
    }
    internal bool TakeRevealRequest(long generation, long revision, long attachment, ListViewItem item)
    {
        if (!_revealRequested || _revealGeneration != generation || _revision != revision ||
            AttachmentVersion != attachment || !ReferenceEquals(_revealItem, item) || !Owns(item)) return false;
        _revealRequested = false;
        _revealItem = null;
        return true;
    }
    internal void ClearRevealRequest(long revision)
    {
        if (_revision == revision) SetRevealRequest(null);
    }
    internal void Navigate(EditorKey key)
    {
        Navigate(key, false, false);
    }
    internal void Navigate(EditorKey key, bool shift, bool control)
    {
        VerifyOwnerThread(); if (_items.Count == 0) return;
        ListViewItem current = LogicalFocusedItem() ?? _focusedItem ?? _selectedItem ?? _items[0]; int index = _items.FindIndex(item => ReferenceEquals(item, current));
        ListViewItem? target = key switch { EditorKey.Up when index > 0 => _items[index - 1], EditorKey.Down when index >= 0 && index + 1 < _items.Count => _items[index + 1], EditorKey.Home => _items[0], EditorKey.End => _items[^1], _ => null };
        if (target is null) return;
        if (control && !shift && _selectionMode == ListViewSelectionMode.Extended) { FocusOnly(target); return; }
        SelectFromInput(target, shift, control);
    }
    private void FocusOnly(ListViewItem target)
    {
        _focusedItem = target; SetRevealRequest(target);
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
        VerifyOwnerThread();
        if (_selectionMode != ListViewSelectionMode.Extended) return;
        long revision = _revision, attachment = AttachmentVersion; ListViewSelectionMode mode = _selectionMode; ListViewItem? anchor = _selectionAnchor;
        if (CaptureTypeAheadEligibility() is not { } eligibility || IsDisposed || _revision != revision || AttachmentVersion != attachment ||
            _selectionMode != mode || !ReferenceEquals(_selectionAnchor, anchor)) return;
        CommitSelection(eligibility.EligibleItems, false);
    }
    internal void ToggleFocusedSelection()
    {
        VerifyOwnerThread();
        if (_selectionMode != ListViewSelectionMode.Extended) return;
        ListViewItem? focused = LogicalFocusedItem() ?? _focusedItem ?? _selectedItem;
        if (focused is null || !Owns(focused)) return;
        _focusedItem = focused; SetRevealRequest(focused);
        _selectionAnchor ??= focused;
        CommitSelection(_selectedItems.Contains(focused, ReferenceEqualityComparer.Instance)
            ? _selectedItems.Where(item => !ReferenceEquals(item, focused)).ToArray() : _selectedItems.Append(focused).ToArray(), false, focused);
    }
    internal void SelectFromInput(ListViewItem item, bool shift, bool control, Action<int>? notificationCheckpoint = null)
    {
        if (!Owns(item)) return;
        _focusedItem = item; SetRevealRequest(item);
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
        ListViewItem[] supplied = requested.ToArray();
        if (IsDisposed || _revision != beforeProviderRevision || AttachmentVersion != beforeProviderAttachment || _lifecycleGeneration != beforeProviderLifecycle ||
            _selectionMode != beforeProviderMode || !ReferenceEquals(_selectionAnchor, beforeProviderAnchor))
            throw new InvalidOperationException("The ListView changed while selected items were enumerated.");
        HashSet<ListViewItem> remaining = new(ReferenceEqualityComparer.Instance);
        foreach (ListViewItem? item in supplied)
        {
            if (item is null || !remaining.Add(item) || !ReferenceEquals(item.RawListView, this) ||
                !_rows.TryGetValue(item, out ListViewRow? row) || !IsCurrentPrivateRow(row))
                throw new ArgumentException("Selected items must be unique items owned by this view.", nameof(requested));
        }
        ListViewItem[] next = OrderSelection(supplied, remaining, nameof(requested));
        if (_selectionMode == ListViewSelectionMode.Single && next.Length > 1) throw new ArgumentException("Single selection permits at most one item.", nameof(requested));
        CommitPreparedSelection(next, focusGuard, requestFocus, focusTarget, anchorAfterChange, setAnchor, notificationCheckpoint);
    }

    private ListViewItem[] OrderSelection(ListViewItem[] items, HashSet<ListViewItem> remaining, string parameterName)
    {
        if (items.Length <= 1) return items;
        List<ListViewItem> ordered = new(items.Length);
        foreach (ListViewItem item in _items)
            if (remaining.Remove(item)) ordered.Add(item);
        if (remaining.Count != 0) throw new ArgumentException("Selected items must belong to this view.", parameterName);
        return ordered.ToArray();
    }

    private void CommitPreparedSelection(ListViewItem[] next, ListViewFocusGuard focusGuard, bool requestFocus,
        ListViewItem? focusTarget = null, ListViewItem? anchorAfterChange = null, bool setAnchor = false,
        Action<int>? notificationCheckpoint = null, bool preserveAnchorWhenEqual = false)
    {
        ListViewItem[] old = _selectedItems;
        bool changed = !old.SequenceEqual(next, ReferenceEqualityComparer.Instance);
        if (!changed && preserveAnchorWhenEqual) return;
        bool anchorChanged = setAnchor && !(preserveAnchorWhenEqual && !changed) && !ReferenceEquals(_selectionAnchor, anchorAfterChange);
        if (!changed && !anchorChanged)
        {
            if (focusTarget is not null) { _focusedItem = focusTarget; SetRevealRequest(focusTarget); }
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
        _selectedItems = next; if (setAnchor) _selectionAnchor = anchorAfterChange;
        if (focusTarget is not null) _focusedItem = focusTarget;
        SetRevealRequest(focusTarget is not null &&
            (next.Contains(focusTarget, ReferenceEqualityComparer.Instance) || Owns(focusTarget)) ? focusTarget : _selectedItem);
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
        if (!current)
        {
            if (args is not null) PublishSelectionChanged(handler, args);
            notificationCheckpoint?.Invoke(0);
            return;
        }
        NotifyChanged(UiChangeKind.Layout); notificationCheckpoint?.Invoke(1);
        current = !IsDisposed && AttachmentVersion == attachment && _lifecycleGeneration == lifecycle && _selectionCommitSerial == selectionSerial &&
            _revision == commitRevision && _selectionMode == commitMode && ReferenceEquals(_selectionAnchor, commitAnchor) && ReferenceEquals(_selectedItems, next);
        if (current && stagedFocusGeneration != 0) DispatchFocusIntent(stagedFocusGeneration);
        if (args is not null) PublishSelectionChanged(handler, args);
        notificationCheckpoint?.Invoke(0);
    }
    private ListViewItem? NeighborAtOldIndex(int index) => index + 1 < _items.Count ? _items[index + 1] : index > 0 ? _items[index - 1] : null;
    private bool HasViewFocus() => _inputCoordinator is not null && _inputCoordinatorAttachment == AttachmentVersion
        ? _hasLogicalFocus
        : _rows.Values.Any(row => row.IsFocused) || _emptyRow.IsFocused;
    private ListViewItem? LogicalFocusedItem() => _logicalFocusedItem ?? _rows.FirstOrDefault(pair => pair.Value.IsFocused).Key;
    private Control? LogicalFocusedControl() => _logicalFocusedControl ??
        _rows.Values.Cast<Control>().Append(_emptyRow).FirstOrDefault(row => row.IsFocused);
    private ListViewFocusGuard CaptureFocusGuard()
    {
        if (_inputCoordinator is { } root && _inputCoordinatorAttachment == AttachmentVersion)
        {
            ListViewRow? origin = root.HasKeyboardFocus && root.IsLogicalFocusOwner(this) && root.FocusedControl is ListViewRow focusedRow &&
                TryGetRow(focusedRow, out _, out _, out bool header) && !header ? focusedRow : null;
            return new(root.KeyboardFocusRevision, root.InputRevision, root.InteractionGeneration, origin is not null,
                AttachmentVersion, _lifecycleGeneration, _eligibilityGeneration, origin,
                origin?.AttachmentVersion ?? 0, origin?.EligibilityGeneration ?? 0, null, 0, _focusIntentGeneration);
        }
        ListViewRow? fallbackOrigin = LogicalFocusedControl() is ListViewRow row && IsCurrentPrivateRow(row) ? row : null;
        return new(0, 0, 0, HasViewFocus() && fallbackOrigin is not null, AttachmentVersion, _lifecycleGeneration, _eligibilityGeneration,
            fallbackOrigin, fallbackOrigin?.AttachmentVersion ?? 0, fallbackOrigin?.EligibilityGeneration ?? 0, null, 0, _focusIntentGeneration);
    }
    private static bool HasFocusedItemRow(ListViewFocusGuard focusGuard) =>
        focusGuard.RequiresViewFocus && focusGuard.OriginRow?.Item is not null;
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
        {
            _focusIntentReady = true;
            if (_inputCoordinator is not { } root || _inputCoordinatorAttachment != AttachmentVersion || IsDisposed ||
                !HasCurrentFocusIntent(out _, out long currentGeneration, out long attachment, out ListViewFocusGuard currentGuard, out _) ||
                currentGeneration != generation || attachment != _inputCoordinatorAttachment || attachment != _focusIntentGuard.AttachmentVersion ||
                currentGuard != _focusIntentGuard) return;
            if (root.CanApplyPendingInputFocus) ApplyPendingInputFocus(root);
        }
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
        if (shouldExist && _emptyRow.Parent is null) _content.InsertChild(1, _emptyRow);
        else if (!shouldExist && ReferenceEquals(_emptyRow.Parent, _content)) _content.RemoveChild(_emptyRow);
    }
    internal override void OnAttached() { ResetTypeAhead(); ++_lifecycleGeneration; base.OnAttached(); }
    internal override void OnDetaching()
    {
        ResetTypeAhead(); RetireActiveColumnResize(); ++_lifecycleGeneration; SetRevealRequest(null);
        if (_inputCoordinator is { } root)
            UnbindInputCoordinator(root, _inputCoordinatorAttachment);
        else if (_focusIntentPending)
            CancelFocusIntent();
        ++_revision;
        _rowInputCapture = null; _resizeCapture = null; _headerClickCapture = null;
        _hasLogicalFocus = false; _logicalFocusedItem = null; _logicalFocusedControl = null;
        base.OnDetaching();
    }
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
    internal override void ReleaseOwnedResources()
    {
        ReleaseItemsForDisposal();
        if (!_horizontalScrollBar.IsDisposed && _horizontalScrollBar.Parent is null) _horizontalScrollBar.Dispose();
        base.ReleaseOwnedResources();
    }
    private void ReleaseItemsForDisposal()
    {
        RetireActiveColumnResize();
        _rowInputCapture = null; _resizeCapture = null; _headerClickCapture = null;
        ResetTypeAhead();
        SetRevealRequest(null);
        if (_inputCoordinator is { } root)
            UnbindInputCoordinator(root, _inputCoordinatorAttachment);
        else if (_focusIntentPending)
            CancelFocusIntent();
        ++_revision; _selectionChanged = null; _columnClicked = null; _itemCheckedChanged = null;
        _hasLogicalFocus = false; _logicalFocusedItem = null; _logicalFocusedControl = null;
        ListViewRow[] rows = _rows.Values.ToArray();
        foreach (ListViewItem item in _items) item.RawListView = null;
        _rows.Clear(); _items.Clear(); _selectedItems = []; _selectionAnchor = null; _focusedItem = null; _revealItem = null;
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

internal sealed class ListViewColumnResizeOperation(ListViewColumnWidths startWidths, long identity, int column)
{
    internal ListViewColumnWidths StartWidths { get; } = startWidths;
    internal long Identity { get; } = identity;
    internal int Column { get; } = column;
    internal bool IsActive { get; private set; } = true;
    internal void Retire() => IsActive = false;
}

internal sealed class ListViewRow : Control
{
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    internal override bool IsCompositeFocusTarget => IsCurrentDataRow;
    internal override bool IsTabTraversalCandidate => IsCurrentDataRow;
    private bool IsCurrentDataRow => ListView.TryGetOwnedRow(this, out _, out _, out bool header) && !header;
    internal override Control ResolveTabFocusCandidate() =>
        ListView.TryGetOwnedRow(this, out ListView view, out _, out bool header) && !header
            ? view.ResolveTabNavigationTarget(this) : this;
    internal override UiElement? ResolvePressTarget() =>
        ListView.TryGetOwnedRow(this, out _, out _, out bool header) && !header && _item is not null ? this : null;
    internal override UiElement? ResolveInputFocusTarget() => ResolvePressTarget();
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
        AddClass("listview-row");
        _columns = owner.Columns;
        string[] cells = header ? _columns.Select(column => column.Caption).ToArray() : item?.CopyCells() ??
            [placeholder, .. Enumerable.Repeat(string.Empty, Math.Max(0, _columns.Count - 1))];
        _cells = Array.AsReadOnly(cells);
    }
    internal ListView Owner => _owner;
    internal ListViewItem? Item => _item;
    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (!ReferenceEquals(this, dependent)) return;
        if (context != DisableRevisionDependencyContext.Direct)
        {
            base.CollectDisableDependencies(dependent, context, add);
            return;
        }
        add(this);
        add(_owner);
        for (UiNode? node = _owner.Parent; node is not null; node = node.Parent)
            if (node is Control ancestor) add(ancestor);
    }
    internal override bool TryGetOwnedPartInputEnabled(Control part, ControlCoordinator root, out bool enabled)
    {
        enabled = false;
        if (!ReferenceEquals(part, this)) return false;
        enabled = ListView.TryGetOwnedRow(this, out ListView owner, out _, out _) &&
            IsEnabled && root.IsInRootForOwner(owner) && owner.AreInputPartsEnabled && root.ContainsCurrentElement(owner);
        return true;
    }
    internal override UiElement? ResolveLogicalFocusOwner() =>
        ListView.TryGetOwnedRow(this, out ListView view, out _, out bool header) && !header ? view : null;
    internal override void BeginOwnedInputPress(ControlCoordinator root, long identity, ControlCoordinator.InputOwner owner,
        InputPressRootStamp rootStamp, object? admission, OwnedButtonPressStart? buttonStart) =>
        _owner.BeginOwnedRowInputPress(root, this, identity, owner, rootStamp, admission);
    internal override bool CanContinueInputPress(long identity, InputPressRootStamp expected, InputPressRootStamp current) =>
        _owner.InputCoordinatorForOwner is { } root && _owner.IsOwnedRowInputPressCurrent(root, this, identity, expected, current);
    internal override bool CanContinueInputPress(Control? proposedFocusTarget) => ReferenceEquals(this, proposedFocusTarget);
    internal override void UpdateOwnedInputPress(ControlCoordinator root, long identity, bool pressed) =>
        _owner.UpdateOwnedRowInputPress(root, this, identity, pressed);
    internal override bool TryAdvanceInputPressRootStamp(long identity, InputPressRootStamp previous, InputPressRootStamp current) =>
        _owner.InputCoordinatorForOwner is { } root && _owner.TryAdvanceOwnedRowInputPressRootStamp(root, this, identity, previous, current);
    internal override bool TryCompleteOwnedInputPress(ControlCoordinator root, long identity, double? x, double? y) =>
        _owner.CompleteOwnedRowInputPress(root, this, identity, x, y);
    internal override bool TryCancelOwnedInputPress(ControlCoordinator root, long identity, bool reconciliation) =>
        _owner.CancelOwnedRowInputPress(root, this, identity, reconciliation);
    internal override object? CaptureInputPressAdmission(ControlCoordinator root, bool pointer, double? x, double? y,
        bool shift, bool control, bool alt, bool super) =>
        _owner.CaptureRowInputPressAdmission(root, this, pointer, x, y, shift, control, alt, super);
    internal override bool IsInputPressAdmissionCurrent(object? admission, ControlCoordinator root, bool afterFocus) =>
        _owner.IsCurrentRowInputPressAdmission(admission, root, afterFocus);
    internal override bool TryHandleInputPressWithoutCapture(object? admission, ControlCoordinator root) =>
        _owner.TryHandleRowInputPressWithoutCapture(admission, root);
    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut) =>
        ReferenceEquals(focusedPart, this) && ListView.TryGetOwnedRow(this, out ListView view, out _, out bool header) && !header
            ? view.HandleFocusedKey(root, this, key, repeat, shift, control, alt, super, shortcut)
            : false;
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
    internal override bool SupportsWhiteSpace(WhiteSpaceMode mode)
    {
        VerifyOwnerThread();
        return mode == WhiteSpaceMode.Normal;
    }

    internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth)
    {
        VerifyOwnerThread(); TextContentMeasurer measure = context.MeasureText ?? throw new NotSupportedException("ListView intrinsic sizing requires a text measurement provider.");
        ListViewColumnWidths widths = _owner.ColumnWidths;
        double font = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> size) ? size.Value : FrameworkFontSizeDeclaration.Value.Value;
        TextSpacing spacing = GetEffectiveTextSpacing(font);
        string? family = TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> effectiveFamily) ? effectiveFamily.Value : null;
        FontWeight weight = TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> effectiveWeight) ? effectiveWeight.Value : FontWeight.Normal;
        double lineHeight = 0;
        for (int i = 0; i < _columns.Count; i++)
        {
            string text = _header ? _columns[i].Caption : _item is null ? (i == 0 ? _placeholder : string.Empty) : i < _cells.Count ? _cells[i] : string.Empty;
            lineHeight = Math.Max(lineHeight, measure(text.Length == 0 ? "0" : text, family, font, wrap: false, weight,
                spacing: spacing).LineHeight);
        }
        ListViewCellInsets insets = CaptureCellInsets();
        return new ContentMeasurement(0, widths.Total, lineHeight + insets.Top + insets.Bottom);
    }
    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
    {
        VerifyOwnerThread();
        RgbaColor defaultForeground = !ControlEnabledState.IsEnabled(this) ? FrameworkStyleDefaults.TreeDisabledForeground.Value.Value :
            _header ? FrameworkStyleDefaults.TabHeaderForeground.Value.Value : _selected || _pressed
                ? FrameworkStyleDefaults.TreeSelectedForeground.Value.Value : FrameworkStyleDefaults.TreeCaptionForeground.Value.Value;
        RgbaColor? defaultBackground = !ControlEnabledState.IsEnabled(this) ? FrameworkStyleDefaults.TreeDisabledBackground.Value.Value :
            _header ? FrameworkStyleDefaults.TabHeaderBackground.Value.Value : _selected || _pressed
                ? FrameworkStyleDefaults.TreeSelectedBackground.Value.Value : FrameworkStyleDefaults.TreeCaptionBackground.Value.Value;
        RgbaColor foreground = TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> color) ? color.Value : defaultForeground;
        RgbaColor? background = TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> bg) ? bg.Value : defaultBackground;
        double font = TryGetEffectiveStyle(StyleProperties.FontSize, out EffectiveStyle<double> size) ? size.Value : FrameworkFontSizeDeclaration.Value.Value;
        TextSpacing spacing = GetEffectiveTextSpacing(font);
        RgbaColor focus = FrameworkStyleDefaults.FocusMarkColorFor(this);
        RgbaColor checkFocus = FrameworkStyleDefaults.FocusMarkColorFor(this, FrameworkStyleDefaults.ListViewCheckFocusInkValue);
        ListViewCellInsets insets = CaptureCellInsets();
        ListViewColumnWidths widths = _owner.ColumnWidths;
        return new ListViewRowDrawing(_columns, widths.Widths, _cells, !_header && _item is not null && _owner.CheckBoxes ? _item.RawIsChecked : null, _selected, IsFocusVisible, foreground,
            context.SeparateBlockDecoration ? null : background, font, focus,
            TryGetEffectiveStyle(StyleProperties.FontFamily, out EffectiveStyle<string?> family) ? family.Value : null,
            TryGetEffectiveStyle(StyleProperties.FontWeight, out EffectiveStyle<FontWeight> weight) ? weight.Value : FontWeight.Normal,
            _owner.CheckBoxes ? DrawingStyleCapture.CaptureChoiceArtwork(this, explicitChoiceGeometry: false) : null,
            checkFocus, insets, spacing);
    }
    internal ListViewCellInsets CaptureCellInsets() => new(
        EffectiveInset(StyleProperties.ListViewCellInsetLeft, FrameworkStyleDefaults.ListViewCellInsets.Left),
        EffectiveInset(StyleProperties.ListViewCellInsetRight, FrameworkStyleDefaults.ListViewCellInsets.Right),
        EffectiveInset(StyleProperties.ListViewCellInsetTop, FrameworkStyleDefaults.ListViewCellInsets.Top),
        EffectiveInset(StyleProperties.ListViewCellInsetBottom, FrameworkStyleDefaults.ListViewCellInsets.Bottom));
    private double EffectiveInset(StyleProperty<double> property, double fallback) =>
        TryGetEffectiveStyle(property, out EffectiveStyle<double> style) ? style.Value : fallback;
    internal override void OnDetaching() { _pressed = false; base.OnDetaching(); }
    internal override void OnEnabledChanged(bool previous, bool current) { ++_eligibilityGeneration; base.OnEnabledChanged(previous, current); }
    internal override void ValidateLayoutContent() { VerifyOwnerThread(); if (InternalChildren.Count != 0) throw new NotSupportedException("ListView rows cannot contain child content."); }
    internal override void ReleaseOwnedResources() { _pressed = false; base.ReleaseOwnedResources(); }
}

internal sealed record ListViewRowDrawing(IReadOnlyList<ListViewColumn> Columns, IReadOnlyList<double> Widths, IReadOnlyList<string> Cells, bool? CheckState, bool Selected,
    bool Focused, RgbaColor Foreground, RgbaColor? Background, double FontSize, RgbaColor FocusColour, string? FontFamily, FontWeight Weight = default,
    ChoiceArtworkState? ChoiceArtwork = null, RgbaColor CheckFocusColour = default, ListViewCellInsets CellInsets = default,
    TextSpacing Spacing = default) : ControlDrawing
{
    internal override void Draw(IControlDrawingContext context, double width, double height)
    {
        var bounds = new LogicalBounds(0, 0, width, height);
        if (Background is { } background) context.FillRectangle(bounds, background);
        LogicalBounds markerSlot = CheckState.HasValue && Widths.Count != 0
            ? CheckMarkerGeometry.FirstCellContentSlot(bounds, Widths[0], CellInsets)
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
                    Math.Max(0, cellWidth - left - right), Math.Max(0, height - CellInsets.Top - CellInsets.Bottom)),
                    fontWeight: Weight, spacing: Spacing);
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
