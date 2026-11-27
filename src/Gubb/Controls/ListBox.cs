using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Gubb.Assets;

namespace Gubb.Controls;

public enum ListBoxSelectionMode { Single, Extended }

internal enum ListBoxRowDecorationKind { File, Folder }

internal static class ListBoxRowDecorationImages
{
    internal readonly record struct Shape(int X, int Y, int Width, int Height, RgbColor Colour);
    private static readonly Shape[] FileShapes =
    [
        new(3, 1, 10, 14, new(245, 245, 245)),
        new(3, 1, 10, 1, new(115, 125, 138)), new(3, 14, 10, 1, new(115, 125, 138)),
        new(3, 1, 1, 14, new(115, 125, 138)), new(12, 1, 1, 14, new(115, 125, 138)),
        new(4, 5, 7, 1, new(115, 125, 138)), new(4, 8, 7, 1, new(115, 125, 138)), new(4, 11, 5, 1, new(115, 125, 138))
    ];
    private static readonly Shape[] FolderShapes =
    [
        new(1, 3, 7, 3, new(222, 174, 76)), new(0, 5, 16, 9, new(222, 174, 76)),
        new(1, 6, 14, 1, new(245, 211, 133))
    ];
    private static readonly DecodedRasterImage FileImage = Create(ListBoxRowDecorationKind.File);
    private static readonly DecodedRasterImage FolderImage = Create(ListBoxRowDecorationKind.Folder);

    internal static ReadOnlySpan<Shape> GetShapes(ListBoxRowDecorationKind kind) => kind switch
    {
        ListBoxRowDecorationKind.File => FileShapes,
        ListBoxRowDecorationKind.Folder => FolderShapes,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static DecodedRasterImage Get(ListBoxRowDecorationKind kind) => kind switch
    {
        ListBoxRowDecorationKind.File => FileImage,
        ListBoxRowDecorationKind.Folder => FolderImage,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static DecodedRasterImage Create(ListBoxRowDecorationKind kind)
    {
        const int size = 16;
        byte[] pixels = new byte[size * size * 4];
        foreach (Shape shape in GetShapes(kind))
        {
            for (int y = shape.Y; y < shape.Y + shape.Height; y++)
            for (int x = shape.X; x < shape.X + shape.Width; x++)
            {
                int offset = (y * size + x) * 4;
                pixels[offset] = shape.Colour.R; pixels[offset + 1] = shape.Colour.G;
                pixels[offset + 2] = shape.Colour.B; pixels[offset + 3] = byte.MaxValue;
            }
        }
        return new DecodedRasterImage(size, size, pixels);
    }
}

internal sealed class TypeAheadEligibilitySnapshot(
    (UiElement Element, long Attachment, long Disable, long DragEligibility)[] elements,
    ListItem[] eligibleItems)
{
    private readonly (UiElement Element, long Attachment, long Disable, long DragEligibility)[] _elements = elements;
    private readonly ListItem[] _eligibleItems = eligibleItems;

    internal bool Matches(TypeAheadEligibilitySnapshot? other)
    {
        if (other is null || _elements.Length != other._elements.Length || _eligibleItems.Length != other._eligibleItems.Length) return false;
        for (int i = 0; i < _elements.Length; i++)
            if (!ReferenceEquals(_elements[i].Element, other._elements[i].Element) ||
                _elements[i].Attachment != other._elements[i].Attachment || _elements[i].Disable != other._elements[i].Disable ||
                _elements[i].DragEligibility != other._elements[i].DragEligibility) return false;
        for (int i = 0; i < _eligibleItems.Length; i++)
            if (!ReferenceEquals(_eligibleItems[i], other._eligibleItems[i])) return false;
        return true;
    }
}

/// <summary>A flat retained list composed from ordinary Gubb buttons, with single or extended selection.</summary>
public sealed partial class ListBox : UiElement
{
    private readonly List<ListItem> _items = [];
    private readonly UiElement _content = new();
    private readonly ScrollViewport _viewport = new();
    private readonly Button _emptyRow = new("Empty list");
    private ScrollBar? _composedVerticalScrollBar;
    private readonly Dictionary<ListItem, Button> _rows = new(ReferenceEqualityComparer.Instance);
    private bool _useFlexAssignedViewportHeight;
    private ListItem? _selectedItem;
    private ListItem[] _selectedItems = [];
    private ListBoxSelectionMode _selectionMode;
    private ListItem? _selectionAnchor;
    private ListItem? _focusedItem;
    private ListItem? _revealItem;
    private long _selectionEpoch;
    private long _structureRevision;
    private long _nextPointerSelectionToken, _pendingPointerSelectionToken;
    private ListItem? _pendingPointerItem;
    private Button? _pendingPointerRow;
    private bool _pendingPointerShift, _pendingPointerControl;
    private bool _isTabStop = true;
    private bool _checkBoxes;
    private object? _collectionBinding;
    private long _revision;
    private ActiveSnapshotStage? _activeSnapshotStage;
    private string _typeAheadPrefix = string.Empty;
    private long _typeAheadAt;
    private long _typeAheadAttachment;
    private TypeAheadEligibilitySnapshot? _typeAheadEligibility;
    private bool _revealRequested;
    private EventHandler<ListBoxSelectionChangedEventArgs>? _selectionChanged;
    private EventHandler<ListItemCheckedChangedEventArgs>? _itemCheckedChanged;
    private bool _focusIntentPending;
    private ListItem? _focusIntentItem;
    private long _focusIntentGeneration;
    private long _focusIntentAttachment;
    private long _focusIntentKeyboardRevision;
    private bool _focusIntentRequiresListFocus;
    private FocusIntentKind _focusIntentKind;
    private Func<bool>? _focusIntentAuthority;

    internal Action<ListBox, ListItem?>? FocusRequested { get; set; }
    internal Func<ListBox, ListItem?, Func<bool>>? CaptureFocusRequestGuard { get; set; }
    internal Func<ListBox, bool>? HasLogicalFocus { get; set; }
    internal Func<ListBox, ListItem?>? GetLogicalFocusedItem { get; set; }
    internal Func<ListBox, Button?>? GetLogicalFocusedControl { get; set; }
    internal Func<ListBox, (IReadOnlyList<ListItem> EligibleItems, TypeAheadEligibilitySnapshot Snapshot)>? GetTypeAheadEligibility { get; set; }
    internal Action<ListBox, ListItem, double, double>? CompletedPointerClick { get; set; }

    public ListBox()
    {
        Tag = "list-box";
        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _viewport.AddClass("listbox-viewport");
        _viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _emptyRow.SetFrameworkThemeFace(false);
        _emptyRow.AddClass("listbox-empty");
        _emptyRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _emptyRow.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        _emptyRow.IsTabStop = true;
        _emptyRow.SetSemanticNameOverride("Empty list");
        _content.Add(_emptyRow);
        _viewport.Add(_content);
        Add(_viewport);
        CaptureInitialCompiledScaffold();
    }

    public IReadOnlyList<ListItem> Items { get { VerifyListThread(); return Array.AsReadOnly(_items.ToArray()); } }
    public ListItem? SelectedItem
    {
        get { VerifyListThread(); return _selectedItem; }
        set
        {
            VerifyListThread();
            value?.VerifyOwner();
            if (value is not null && !Owns(value)) throw new ArgumentException("The selected item must belong to this list.", nameof(value));
            ListItem[] requested = value is null ? [] : [value];
            if (SelectionEquals(_selectedItems, requested)) return;
            long revision = _revision, attachment = AttachmentVersion, epoch = _selectionEpoch;
            ListBoxSelectionMode mode = _selectionMode;
            ListItem? anchor = _selectionAnchor;
            bool requestFocus = value is not null && HasListFocus();
            if (_revision != revision || AttachmentVersion != attachment || _selectionEpoch != epoch || _selectionMode != mode || !ReferenceEquals(_selectionAnchor, anchor))
                throw new InvalidOperationException("The list changed while selecting an item.");
            CommitSelection(requested, requestFocus, anchorAfterChange: value, setAnchor: true);
        }
    }
    public ListBoxSelectionMode SelectionMode
    {
        get { VerifyListThread(); return _selectionMode; }
        set
        {
            VerifyListThread();
            if (value is not (ListBoxSelectionMode.Single or ListBoxSelectionMode.Extended)) throw new ArgumentOutOfRangeException(nameof(value));
            if (_selectionMode == value) return;
            _selectionMode = value;
            ++_revision;
            _selectionAnchor = null;
            if (value == ListBoxSelectionMode.Single)
            {
                _selectionAnchor = _selectedItem;
                if (_selectedItems.Length > 1) CommitSelection([_selectedItems[0]], requestFocus: false);
            }
        }
    }
    public IReadOnlyList<ListItem> SelectedItems { get { VerifyListThread(); return Array.AsReadOnly((ListItem[])_selectedItems.Clone()); } }

    public void SetSelectedItems(IEnumerable<ListItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        VerifyListThread();
        long revision = _revision, attachment = AttachmentVersion, epoch = _selectionEpoch;
        ListItem? anchor = _selectionAnchor;
        ListBoxSelectionMode mode = _selectionMode;
        List<ListItem> copy = [];
        HashSet<ListItem> seen = new(ReferenceEqualityComparer.Instance);
        foreach (ListItem? item in items)
        {
            if (item is null) throw new ArgumentException("The selection cannot contain null items.", nameof(items));
            item.VerifyOwner();
            if (!Owns(item)) throw new ArgumentException("Every selected item must belong to this list.", nameof(items));
            if (!seen.Add(item)) throw new ArgumentException("The selection cannot contain duplicate items.", nameof(items));
            copy.Add(item);
        }
        if (_revision != revision || AttachmentVersion != attachment || _selectionEpoch != epoch || _selectionMode != mode || !ReferenceEquals(_selectionAnchor, anchor))
            throw new InvalidOperationException("The list changed while the selection was being enumerated.");
        if (mode == ListBoxSelectionMode.Single && copy.Count > 1) throw new ArgumentException("Single selection permits at most one item.", nameof(items));
        copy.Sort((left, right) => _items.IndexOf(left).CompareTo(_items.IndexOf(right)));
        if (SelectionEquals(_selectedItems, copy)) return;
        bool requestFocus = copy.Count != 0 && HasListFocus();
        if (_revision != revision || AttachmentVersion != attachment || _selectionEpoch != epoch || _selectionMode != mode || !ReferenceEquals(_selectionAnchor, anchor))
            throw new InvalidOperationException("The list changed while selecting items.");
        CommitSelection(copy, requestFocus, anchorAfterChange: copy.FirstOrDefault(), setAnchor: true);
    }
    public bool IsTabStop
    {
        get { VerifyListThread(); return _isTabStop; }
        set { VerifyListThread(); if (_isTabStop == value) return; _isTabStop = value; UpdateTabCandidate(); }
    }
    public LocalStyle ViewportStyle { get { VerifyListThread(); return _viewport.LocalStyle; } }

    internal bool UseFlexAssignedViewportHeight
    {
        get { VerifyListThread(); return _useFlexAssignedViewportHeight; }
        set { VerifyListThread(); _useFlexAssignedViewportHeight = value; }
    }

    internal bool OwnsViewport(ScrollViewport viewport) => ReferenceEquals(_viewport, viewport) &&
        ReferenceEquals(viewport.Parent, this) && InternalChildren.Count == 1;

    internal ScrollBar CreateComposedVerticalScrollBar()
    {
        VerifyListThread();
        if (_composedVerticalScrollBar is not null)
            throw new InvalidOperationException("This ListBox already has a composed vertical scrollbar.");
        var bar = new ScrollBar(_viewport);
        bar.IsTabStop = false;
        _composedVerticalScrollBar = bar;
        return bar;
    }

    internal void SetRowDecoration(ListItem item, DecodedRasterImage? image, ListBoxRowDecorationKind fallbackKind)
    {
        ArgumentNullException.ThrowIfNull(item);
        VerifyListThread();
        if (!Owns(item)) throw new ArgumentException("The decorated item must belong to this list.", nameof(item));
        if (fallbackKind is not (ListBoxRowDecorationKind.File or ListBoxRowDecorationKind.Folder))
            throw new ArgumentOutOfRangeException(nameof(fallbackKind));
        Button row = _rows[item];
        row.SetListRowDecoration(image, fallbackKind);
    }

    internal void SetRowDecoration(ListItem item, ListBoxRowDecorationKind kind) =>
        SetRowDecoration(item, ListBoxRowDecorationImages.Get(kind), kind);

    public bool CheckBoxes
    {
        get { VerifyListThread(); return _checkBoxes; }
        set
        {
            VerifyListThread();
            if (_checkBoxes == value) return;
            _checkBoxes = value;
            ++_revision;
            foreach (var pair in _rows) pair.Value.CheckState = value ? pair.Key.RawIsChecked : null;
            NotifyChanged(UiChangeKind.Layout);
        }
    }

    public event EventHandler<ListBoxSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyListThread(); _selectionChanged += value; }
        remove { VerifyListThread(); _selectionChanged -= value; }
    }

    public event EventHandler<ListItemCheckedChangedEventArgs>? ItemCheckedChanged
    {
        add { VerifyListThread(); _itemCheckedChanged += value; }
        remove { VerifyListThread(); _itemCheckedChanged -= value; }
    }

    public void AddItem(ListItem item)
    {
        VerifyListThread();
        InsertItem(_items.Count, item);
    }
    public void InsertItem(int index, ListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        VerifyListThread(); item.VerifyOwner();
        VerifyNotCollectionBound();
        if ((uint)index > (uint)_items.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (item.RawListBox is not null || _rows.ContainsKey(item))
            throw new InvalidOperationException("A list item must be removed before it can be inserted elsewhere.");
        long requestRevision = _revision;
        long requestStructureRevision = _structureRevision;
        if (!CompleteRetainedSnapshotRows() || _revision != requestRevision || _structureRevision != requestStructureRevision ||
            (uint)index > (uint)_items.Count || item.RawListBox is not null || _rows.ContainsKey(item))
            throw new InvalidOperationException("The list changed while inserting an item.");
        bool moveEmptyFocus = _items.Count == 0 && HasListFocus() &&
            (ReferenceEquals(LogicalFocusedControl(), _emptyRow) ||
             _focusIntentPending && _focusIntentKind == FocusIntentKind.Structural && _focusIntentItem is null);
        _items.Insert(index, item);
        ++_structureRevision;
        ResetTypeAhead();
        item.RawListBox = this;
        ++_revision;
        Button? row = null;
        long stagedParentLink = 0, stagedAttachment = 0;
        bool insertAttempted = false, contentWasAttached = false;
        try
        {
            row = CreateBoundRow(item);
            stagedParentLink = row.ParentLinkRevision;
            stagedAttachment = row.AttachmentVersion;
            _rows.Add(item, row);
            if (moveEmptyFocus) RequestFocus(item, FocusIntentKind.Structural);
            contentWasAttached = _content.OwnerThreadId.HasValue;
            insertAttempted = true;
            _content.Insert(index, row);
        }
        catch (Exception insertionError)
        {
            List<Exception>? rollbackErrors = null;
            if (_focusIntentPending && _focusIntentKind == FocusIntentKind.Structural && ReferenceEquals(_focusIntentItem, item))
                try { CancelFocusIntent(); } catch (Exception error) { (rollbackErrors ??= []).Add(error); }
            _rows.Remove(item); _items.Remove(item); item.RawListBox = null;
            if (row is not null)
            {
                var errors = rollbackErrors ??= [];
                if (insertAttempted)
                    try { RetireStagedRow(row, _content, unchecked(stagedParentLink + 1),
                        unchecked(stagedAttachment + (contentWasAttached ? 1 : 0)), contentWasAttached, errors); }
                    catch (Exception error) { errors.Add(error); }
                // UiNode.Insert may unlink after a failed attachment before this catch runs.
                if (insertAttempted && contentWasAttached)
                    try { RetireStagedRow(row, null, unchecked(stagedParentLink + 2), stagedAttachment, false, errors); }
                    catch (Exception error) { errors.Add(error); }
                try { RetireStagedRow(row, null, stagedParentLink, stagedAttachment, false, errors); }
                catch (Exception error) { errors.Add(error); }
            }
            if (rollbackErrors is not { Count: > 0 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(insertionError).Throw();
            throw new AggregateException("ListBox item insertion failed and rollback encountered errors.",
                new[] { insertionError }.Concat(rollbackErrors));
        }
        RefreshEmptyState();
        if (moveEmptyFocus) RequestFocus(item, FocusIntentKind.Structural);
    }

    public bool RemoveItem(ListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        VerifyListThread(); item.VerifyOwner();
        VerifyNotCollectionBound();
        int index = _items.FindIndex(candidate => ReferenceEquals(candidate, item));
        if (index < 0) return false;
        long requestRevisionBeforeFlush = _revision;
        long requestStructureRevisionBeforeFlush = _structureRevision;
        if (!CompleteRetainedSnapshotRows() || _revision != requestRevisionBeforeFlush ||
            _structureRevision != requestStructureRevisionBeforeFlush || (uint)index >= (uint)_items.Count ||
            !ReferenceEquals(_items[index], item))
            throw new InvalidOperationException("The list changed while removing an item.");
        ListItem[] oldSelection = _selectedItems;
        bool selectedRemoved = oldSelection.Contains(item, ReferenceEqualityComparer.Instance);
        ListItem? selectionFallback = selectedRemoved && _selectionMode == ListBoxSelectionMode.Single ? NeighborAtOldIndex(index) : null;
        EventHandler<ListBoxSelectionChangedEventArgs>? selectionHandler = selectedRemoved ? _selectionChanged : null;
        ListBoxSelectionChangedEventArgs? selectionArgs = selectedRemoved
            ? new ListBoxSelectionChangedEventArgs(oldSelection, selectionFallback is null
                ? oldSelection.Where(candidate => !ReferenceEquals(candidate, item)) : [selectionFallback]) : null;
        ListItem? focused = LogicalFocusedItem();
        bool focusedRemoved = ReferenceEquals(focused, item);
        ListItem? focusFallback = focusedRemoved ? NeighborAtOldIndex(index) : focused;
        bool pendingTargetRemoved = _focusIntentPending && ReferenceEquals(_focusIntentItem, item);
        bool pendingStructural = _focusIntentPending && _focusIntentKind == FocusIntentKind.Structural;
        ListItem? pendingFallback = pendingTargetRemoved ? NeighborAtOldIndex(index) : null;
        long beforeFocusRevision = _revision, beforeFocusAttachment = AttachmentVersion;
        bool listHadFocus = HasListFocus();
        if (_revision != beforeFocusRevision || AttachmentVersion != beforeFocusAttachment)
            throw new InvalidOperationException("The list changed while removing an item.");

        ++_revision;
        ResetTypeAhead();
        _items.RemoveAt(index);
        ++_structureRevision;
        _rows.Remove(item, out Button? row);
        item.RawListBox = null;
        if (selectedRemoved)
        {
            _selectedItems = selectionFallback is null
                ? oldSelection.Where(candidate => !ReferenceEquals(candidate, item)).ToArray() : [selectionFallback];
            ++_selectionEpoch;
        }
        _selectedItem = _selectedItems.FirstOrDefault();
        if (ReferenceEquals(_selectionAnchor, item)) _selectionAnchor = selectionFallback;
        if (ReferenceEquals(_focusedItem, item)) _focusedItem = focusFallback;
        if (selectedRemoved && _selectionMode == ListBoxSelectionMode.Single) _revealItem = selectionFallback;
        else if (selectedRemoved && ReferenceEquals(_revealItem, item)) _revealItem = _focusedItem is not null && Owns(_focusedItem) ? _focusedItem : _selectedItem;
        if (selectedRemoved) _revealRequested = _revealItem is not null;
        long mutationRevision = _revision, mutationAttachment = AttachmentVersion;
        bool IsRemovalCurrent() => !IsDisposed && AttachmentVersion == mutationAttachment && _revision == mutationRevision;

        if (pendingTargetRemoved)
        {
            if (pendingStructural || focusedRemoved || listHadFocus && focused is not null && !Owns(focused))
                RequestFocus(pendingStructural ? pendingFallback : focusFallback ?? pendingFallback, FocusIntentKind.Structural);
            else CancelFocusIntent();
        }
        else if (focusedRemoved) RequestFocus(focusFallback, FocusIntentKind.Structural);
        if (!IsRemovalCurrent())
        {
            CleanupRemovedRow(row);
            selectionHandler?.Invoke(this, selectionArgs!);
            return true;
        }
        RefreshEmptyState();
        if (!IsRemovalCurrent())
        {
            CleanupRemovedRow(row);
            selectionHandler?.Invoke(this, selectionArgs!);
            return true;
        }
        CleanupRemovedRow(row);
        if (selectedRemoved && IsRemovalCurrent()) NotifyChanged(UiChangeKind.Layout);
        selectionHandler?.Invoke(this, selectionArgs!);
        return true;
    }

    public void ClearItems()
    {
        VerifyListThread();
        VerifyNotCollectionBound();
        if (_items.Count == 0) return;
        ListItem[] oldSelection = _selectedItems;
        EventHandler<ListBoxSelectionChangedEventArgs>? selectionHandler = oldSelection.Length == 0 ? null : _selectionChanged;
        ListBoxSelectionChangedEventArgs? selectionArgs = oldSelection.Length == 0 ? null : new(oldSelection, Array.Empty<ListItem>());
        long beforeFocusRevision = _revision, beforeFocusAttachment = AttachmentVersion;
        bool listHadFocus = HasListFocus();
        if (_revision != beforeFocusRevision || AttachmentVersion != beforeFocusAttachment)
            throw new InvalidOperationException("The list changed while clearing items.");
        bool focusAffected = listHadFocus || _focusIntentPending;
        ResetTypeAhead();
        ++_revision;
        Button[] removedRows = _rows.Values.ToArray();
        foreach (ListItem item in _items.ToArray())
            item.RawListBox = null;
        _rows.Clear();
        _items.Clear();
        ++_structureRevision;
        _selectedItem = null; _selectedItems = []; _selectionAnchor = null; _focusedItem = null; _revealItem = null;
        if (oldSelection.Length != 0) ++_selectionEpoch;
        _revealRequested = false;
        long mutationRevision = _revision, mutationAttachment = AttachmentVersion;
        bool IsClearCurrent() => !IsDisposed && AttachmentVersion == mutationAttachment && _revision == mutationRevision;
        if (focusAffected) RequestFocus(null, FocusIntentKind.Structural);
        else CancelFocusIntent();
        if (!IsClearCurrent())
        {
            foreach (Button oldRow in removedRows) CleanupRemovedRow(oldRow);
            selectionHandler?.Invoke(this, selectionArgs!);
            return;
        }
        RefreshEmptyState();
        if (!IsClearCurrent())
        {
            foreach (Button oldRow in removedRows) CleanupRemovedRow(oldRow);
            selectionHandler?.Invoke(this, selectionArgs!);
            return;
        }
        foreach (Button oldRow in removedRows) CleanupRemovedRow(oldRow);
        if (oldSelection.Length != 0 && IsClearCurrent()) NotifyChanged(UiChangeKind.Layout);
        selectionHandler?.Invoke(this, selectionArgs!);
    }

    private void CleanupRemovedRow(Button? row)
    {
        if (row is null || row.IsDisposed || _content.IsDisposed || !ReferenceEquals(row.Parent, _content)) return;
        long attachment = row.AttachmentVersion;
        bool wasAttached = row.OwnerThreadId.HasValue;
        if (!_content.Remove(row)) return;
        long expectedAttachment = wasAttached ? unchecked(attachment + 1) : attachment;
        if (!row.IsDisposed && row.Parent is null && row.AttachmentVersion == expectedAttachment) row.Dispose();
    }

    private static void RetireStagedRow(Button row, UiElement? expectedParent, long expectedParentLink,
        long expectedAttachment, bool parentWasAttached, List<Exception>? errors)
    {
        if (row.IsDisposed) return;
        if (expectedParent is null)
        {
            if (row.Parent is not null || row.OwnerThreadId.HasValue || row.ParentLinkRevision != expectedParentLink ||
                row.AttachmentVersion != expectedAttachment) return;
            try { row.Dispose(); } catch (Exception error) { errors?.Add(error); }
            return;
        }
        if (!ReferenceEquals(row.Parent, expectedParent) || row.ParentLinkRevision != expectedParentLink ||
            row.AttachmentVersion != expectedAttachment) return;

        long detachedLink = unchecked(expectedParentLink + 1);
        long detachedAttachment = unchecked(expectedAttachment + (parentWasAttached ? 1 : 0));
        try { expectedParent.Remove(row); } catch (Exception error) { errors?.Add(error); }
        if (!row.IsDisposed && row.Parent is null && !row.OwnerThreadId.HasValue &&
            row.ParentLinkRevision == detachedLink && row.AttachmentVersion == detachedAttachment)
            try { row.Dispose(); } catch (Exception error) { errors?.Add(error); }
    }

    public void RevealSelectedItem()
    {
        VerifyListThread();
        if (_selectedItem is null) return;
        _revealItem = _selectedItem;
        _revealRequested = true;
        ++_revision;
        NotifyChanged(UiChangeKind.Layout);
    }

    internal void VerifyListThread() => VerifyOwnerThread();
    internal bool Owns(ListItem item) => ReferenceEquals(item.RawListBox, this) && _rows.ContainsKey(item) && _items.Contains(item, ReferenceEqualityComparer.Instance);
    internal bool TryGetAccessibilityRow(ListItem item, out Button row)
    {
        VerifyListThread();
        if (Owns(item) && _rows.TryGetValue(item, out Button? current) && !current.IsDisposed && !current.IsDetaching)
        { row = current; return true; }
        row = null!;
        return false;
    }
    internal bool IsFocusIntentTargetValid(ListItem? item) => item is null
        ? _items.Count == 0 && !_emptyRow.IsDisposed
        : Owns(item);
    internal bool IsCurrentPrivateRow(Button row, ListItem? item) => !IsDisposed && !_viewport.IsDisposed && !_content.IsDisposed &&
        InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], _viewport) && ReferenceEquals(_viewport.Parent, this) &&
        _viewport.InternalChildren.Count == 1 && ReferenceEquals(_viewport.InternalChildren[0], _content) &&
        ReferenceEquals(_content.Parent, _viewport) && !row.IsDisposed && ReferenceEquals(row.Parent, _content) &&
        (item is null ? _items.Count == 0 && ReferenceEquals(row, _emptyRow) :
            ReferenceEquals(item.RawListBox, this) && ReferenceEquals(_rows.GetValueOrDefault(item), row));
    internal long Revision => _revision;
    internal ListItem? SelectionAnchor => _selectionAnchor;
    internal Button? Row(ListItem item) => _rows.GetValueOrDefault(item);
    internal Button EmptyRow => _emptyRow;
    internal bool TryGetItem(Button button, out ListItem? item)
    {
        foreach (var pair in _rows)
            if (ReferenceEquals(pair.Value, button)) { item = pair.Key; return true; }
        if (ReferenceEquals(button, _emptyRow)) { item = null; return true; }
        item = null; return false;
    }
    internal static bool TryGetOwnedButton(Button button, out ListBox list, out ListItem? item, out bool empty)
    {
        if (button.IsDisposed) { list = null!; item = null; empty = false; return false; }
        for (UiNode? current = button; current is not null; current = current.Parent)
            if (current is ListBox candidate && candidate.TryGetItem(button, out item))
            { list = candidate; empty = item is null; return true; }
        list = null!; item = null; empty = false; return false;
    }
    internal static bool TryGetOwnedViewport(UiElement viewport, out ListBox list)
    {
        if (!viewport.IsDisposed && viewport.Parent is ListBox candidate && ReferenceEquals(candidate._viewport, viewport))
        { list = candidate; return true; }
        list = null!; return false;
    }
    internal bool TryGetFocusIntent(out ListItem? item, out long generation, out long attachment,
        out long keyboardRevision, out bool requiresListFocus, out bool structural, out Func<bool>? authority)
    {
        item = _focusIntentItem; generation = _focusIntentGeneration; attachment = _focusIntentAttachment;
        keyboardRevision = _focusIntentKeyboardRevision; requiresListFocus = _focusIntentRequiresListFocus;
        structural = _focusIntentKind == FocusIntentKind.Structural;
        authority = _focusIntentAuthority;
        return _focusIntentPending;
    }
    internal void SetFocusIntentGuard(long keyboardRevision, bool requiresListFocus)
    {
        if (!_focusIntentPending) return;
        _focusIntentKeyboardRevision = keyboardRevision;
        _focusIntentRequiresListFocus = requiresListFocus;
    }
    internal void ClearFocusIntent(long generation, long attachment)
    {
        if (_focusIntentPending && _focusIntentGeneration == generation && _focusIntentAttachment == attachment)
        { _focusIntentPending = false; _focusIntentItem = null; _focusIntentAuthority = null; }
    }
    internal bool HasCurrentFocusIntent(out ListItem? item, out long generation, out long attachment, out long keyboardRevision,
        out bool structural, out Func<bool>? authority)
    {
        item = _focusIntentItem; generation = _focusIntentGeneration; attachment = _focusIntentAttachment;
        keyboardRevision = _focusIntentKeyboardRevision; structural = _focusIntentKind == FocusIntentKind.Structural;
        authority = _focusIntentAuthority;
        return _focusIntentPending && _focusIntentRequiresListFocus;
    }
    internal bool IsSelected(ListItem item) => _selectedItems.Contains(item, ReferenceEqualityComparer.Instance);
    internal long ArmPointerSelection(ListItem item, Button row, bool shift, bool control)
    {
        long token = unchecked(++_nextPointerSelectionToken);
        _pendingPointerSelectionToken = token; _pendingPointerItem = item; _pendingPointerRow = row;
        _pendingPointerShift = shift; _pendingPointerControl = control;
        return token;
    }
    internal void ClearPendingPointerSelection(long token)
    { if (token != 0 && _pendingPointerSelectionToken == token) ClearPointerSelectionToken(); }
    private (long Token, bool Shift, bool Control) ConsumePointerSelection(ListItem item, Button row)
    {
        if (_pendingPointerSelectionToken == 0 || !ReferenceEquals(_pendingPointerItem, item) || !ReferenceEquals(_pendingPointerRow, row)) return (0, false, false);
        var result = (_pendingPointerSelectionToken, _pendingPointerShift, _pendingPointerControl);
        ClearPointerSelectionToken();
        return result;
    }
    private void ClearPointerSelectionToken()
    { _pendingPointerSelectionToken = 0; _pendingPointerItem = null; _pendingPointerRow = null; _pendingPointerShift = _pendingPointerControl = false; }
    internal void FocusAndSelect(ListItem item, bool shift, bool control, bool controlShift = false)
    {
        VerifyListThread();
        if (!Owns(item)) return;
        _focusedItem = item;
        _revealItem = item;
        _revealRequested = true;
        long epoch = _selectionEpoch;
        long revision = _revision, attachment = AttachmentVersion;
        ListBoxSelectionMode mode = _selectionMode;
        Func<bool>? focusGuard = CaptureFocusRequestGuard?.Invoke(this, item);
        if (_selectionMode != ListBoxSelectionMode.Extended || (!shift && !control))
        {
            _selectionAnchor = item;
            CommitSelection([item], requestFocus: true, focusTarget: item);
        }
        else if (shift)
        {
            ListItem anchor = _selectionAnchor is { } saved && Owns(saved) ? saved : _selectedItem ?? item;
            int a = _items.IndexOf(anchor), b = _items.IndexOf(item);
            ListItem[] range = _items.Skip(Math.Min(a, b)).Take(Math.Abs(b - a) + 1).ToArray();
            _selectionAnchor ??= anchor;
            CommitSelection(controlShift ? _selectedItems.Union<ListItem>(range, ReferenceEqualityComparer.Instance) : range,
                requestFocus: true, focusTarget: item);
        }
        else if (control)
        {
            _selectionAnchor = item;
            CommitSelection(_selectedItems.Contains(item, ReferenceEqualityComparer.Instance)
                ? _selectedItems.Where(candidate => !ReferenceEquals(candidate, item)) : _selectedItems.Append(item), requestFocus: true, focusTarget: item);
        }
        if (_selectionEpoch == epoch)
        {
            NotifyChanged(UiChangeKind.Layout);
            if (!IsDisposed && _revision == revision && AttachmentVersion == attachment && _selectionMode == mode &&
                _selectionEpoch == epoch && (focusGuard?.Invoke() ?? true)) RequestFocus(item, FocusIntentKind.Selection, focusGuard);
        }
    }
    internal Button TabCandidate => _selectedItem is not null && Owns(_selectedItem)
        ? _rows[_selectedItem] : _items.Count != 0 ? _rows[_items[0]] : _emptyRow;
    internal bool Navigate(EditorKey key, bool shift = false, bool control = false)
    {
        VerifyListThread();
        if (_items.Count == 0) return false;
        ListItem current = LogicalFocusedItem() ?? _focusedItem ?? _selectedItem ?? _items[0];
        int index = _items.FindIndex(item => ReferenceEquals(item, current));
        ListItem? target = key switch
        {
            EditorKey.Up when index > 0 => _items[index - 1],
            EditorKey.Down when index >= 0 && index + 1 < _items.Count => _items[index + 1],
            EditorKey.Home => _items[0],
            EditorKey.End => _items[^1],
            _ => null
        };
        if (target is not null)
        {
            if (control && (_selectionMode != ListBoxSelectionMode.Extended || !shift)) FocusWithoutSelection(target);
            else FocusAndSelect(target, shift, control, controlShift: shift && control);
        }
        else if (index < 0 && key is EditorKey.Up or EditorKey.Down)
        {
            target = _selectedItem ?? _items[0];
            if (target is not null) FocusAndSelect(target, shift, control, controlShift: shift && control);
        }
        return true;
    }
    internal void SelectAllEligible()
    {
        VerifyListThread();
        if (_selectionMode != ListBoxSelectionMode.Extended || GetTypeAheadEligibility?.Invoke(this) is not { } eligibility) return;
        CommitSelection(eligibility.EligibleItems, requestFocus: false);
    }
    internal void ToggleFocusedSelection()
    {
        VerifyListThread();
        if (_selectionMode != ListBoxSelectionMode.Extended) return;
        ListItem? focused = LogicalFocusedItem() ?? _focusedItem ?? _selectedItem;
        if (focused is null || !Owns(focused)) return;
        _focusedItem = focused;
        _selectionAnchor ??= focused;
        _revealItem = focused; _revealRequested = true;
        long epoch = _selectionEpoch;
        CommitSelection(_selectedItems.Contains(focused, ReferenceEqualityComparer.Instance)
            ? _selectedItems.Where(item => !ReferenceEquals(item, focused)) : _selectedItems.Append(focused),
            requestFocus: false, focusTarget: focused);
        if (_selectionEpoch == epoch) NotifyChanged(UiChangeKind.Layout);
    }

    internal void PageNavigate(bool forward, BlockLayoutResult? layout, bool shift = false, bool control = false)
    {
        VerifyListThread();
        ResetTypeAhead();

        if (layout is null || GetTypeAheadEligibility?.Invoke(this) is not { } eligibility ||
            !layout.TryGetDisplayBounds(_viewport, out LayoutBox viewportBox)) return;
        double viewportHeight = viewportBox.ContentBox.Height;
        if (!double.IsFinite(viewportHeight) || viewportHeight <= 0) return;

        HashSet<ListItem> eligible = new(eligibility.EligibleItems, ReferenceEqualityComparer.Instance);
        ListItem[] items = _items.ToArray();
        ListItem? anchor = LogicalFocusedItem() ?? _focusedItem;
        int anchorIndex = anchor is null ? -1 : IndexOf(items, anchor);
        if (anchorIndex < 0)
        {
            anchor = _selectedItem;
            anchorIndex = anchor is null ? -1 : IndexOf(items, anchor);
        }
        if (anchorIndex < 0)
        {
            anchorIndex = Array.FindIndex(items, eligible.Contains);
            if (anchorIndex >= 0) anchor = items[anchorIndex];
        }
        if (anchor is null || anchorIndex < 0 || !TryGetCentreY(layout, anchor, out double anchorY)) return;

        double targetY = forward ? anchorY + viewportHeight : anchorY - viewportHeight;
        if (!double.IsFinite(targetY)) return;

        ListItem? target = null;
        double bestDistance = double.PositiveInfinity;
        for (int i = forward ? anchorIndex + 1 : anchorIndex - 1;
             i >= 0 && i < items.Length; i += forward ? 1 : -1)
        {
            ListItem candidate = items[i];
            if (!eligible.Contains(candidate) || !TryGetCentreY(layout, candidate, out double centreY)) continue;
            double distance = Math.Abs(centreY - targetY);
            if (!double.IsFinite(distance)) continue;
            if (target is null || distance < bestDistance)
            { target = candidate; bestDistance = distance; }
        }

        if (target is null) return;
        if (control && (_selectionMode != ListBoxSelectionMode.Extended || !shift)) FocusWithoutSelection(target);
        else FocusAndSelect(target, shift, control, shift && control);
    }

    private void FocusWithoutSelection(ListItem target)
    {
        _focusedItem = target; _revealItem = target; _revealRequested = true;
        long epoch = _selectionEpoch;
        long revision = _revision, attachment = AttachmentVersion;
        ListBoxSelectionMode mode = _selectionMode;
        Func<bool>? focusGuard = CaptureFocusRequestGuard?.Invoke(this, target);
        NotifyChanged(UiChangeKind.Layout);
        if (!IsDisposed && _revision == revision && AttachmentVersion == attachment && _selectionMode == mode &&
            _selectionEpoch == epoch && (focusGuard?.Invoke() ?? true)) RequestFocus(target, FocusIntentKind.Selection, focusGuard);
    }

    private bool TryGetCentreY(BlockLayoutResult layout, ListItem item, out double centreY)
    {
        centreY = 0;
        if (!_rows.TryGetValue(item, out Button? row) || !layout.TryGetDisplayBounds(row, out LayoutBox bounds)) return false;
        LogicalBounds box = bounds.BorderBox;
        if (!double.IsFinite(box.Y) || !double.IsFinite(box.Height) || box.Height <= 0) return false;
        centreY = box.Y + box.Height / 2;
        return double.IsFinite(centreY);
    }

    internal void ResetTypeAhead()
    {
        _typeAheadPrefix = string.Empty;
        _typeAheadAt = 0;
        _typeAheadAttachment = 0;
        _typeAheadEligibility = null;
    }

    internal void TypeAhead(string text)
    {
        VerifyListThread();
        if (!TypeAheadText.IsValidInput(text)) { ResetTypeAhead(); return; }
        if (GetTypeAheadEligibility?.Invoke(this) is not { } eligibility) { ResetTypeAhead(); return; }

        long now = Stopwatch.GetTimestamp();
        if (_typeAheadAt != 0 && (double)(now - _typeAheadAt) / Stopwatch.Frequency >= 1d) ResetTypeAhead();
        if (_typeAheadAttachment != AttachmentVersion || _typeAheadEligibility is not { } previous ||
            !previous.Matches(eligibility.Snapshot)) ResetTypeAhead();

        string candidate = TypeAheadText.NextPrefix(_typeAheadPrefix, text, continuing: true);
        _typeAheadPrefix = candidate;
        _typeAheadAt = now;
        _typeAheadAttachment = AttachmentVersion;
        _typeAheadEligibility = eligibility.Snapshot;

        ListItem? current = _selectedItem;
        HashSet<ListItem> eligibleItems = new(eligibility.EligibleItems, ReferenceEqualityComparer.Instance);
        int start = current is null ? -1 : IndexOf(_items, current);
        for (int step = 1; step <= _items.Count; step++)
        {
            int index = (start + step + _items.Count) % _items.Count;
            ListItem item = _items[index];
            if (!eligibleItems.Contains(item)) continue;
            if (!item.RawText.StartsWith(candidate, StringComparison.OrdinalIgnoreCase)) continue;
            FocusAndSelect(item, shift: false, control: false);
            return;
        }
    }

    private static int IndexOf(IReadOnlyList<ListItem> items, ListItem item)
    {
        for (int i = 0; i < items.Count; i++) if (ReferenceEquals(items[i], item)) return i;
        return -1;
    }

    internal bool RevealPending => _revealRequested && _revealItem is not null;
    internal ListItem? RevealTarget => _revealItem;
    internal void ClearRevealRequest() { _revealRequested = false; _revealItem = null; }

    internal void OnItemTextChanged(ListItem item)
    {
        if (!Owns(item)) return;
        ResetTypeAhead();
        ++_revision;
        if (!_rows.TryGetValue(item, out Button? row)) return;
        if (item.RawText.Length != 0 && !row.IsDisposed && ReferenceEquals(row.Parent, _content) &&
            row.InternalChildren.Count == 1 && row.InternalChildren[0] is UiText { IsDisposed: false, IsDetaching: false } run &&
            ReferenceEquals(run.Parent, row))
            run.Text = item.RawText;
        else
            row.Caption = item.RawText;
    }

    internal void OnItemCheckedChanged(ListItem item, bool oldValue, bool newValue)
    {
        if (!Owns(item)) return;
        EventHandler<ListItemCheckedChangedEventArgs>? handler = _itemCheckedChanged;
        ListItemCheckedChangedEventArgs args = new(item, oldValue, newValue);
        ++_revision;
        if (_checkBoxes && _rows.TryGetValue(item, out Button? row)) row.CheckState = newValue;
        NotifyChanged(UiChangeKind.State);
        handler?.Invoke(this, args);
    }

    private void CommitSelection(IEnumerable<ListItem> nextItems, bool requestFocus, ListItem? focusTarget = null,
        ListItem? anchorAfterChange = null, bool setAnchor = false)
    {
        ListItem[] next = nextItems.ToArray();
        if (_selectionMode == ListBoxSelectionMode.Single && next.Length > 1) throw new ArgumentException("Single selection permits at most one item.", nameof(nextItems));
        if (next.Any(item => !Owns(item)) || next.Distinct(ReferenceEqualityComparer.Instance).Count() != next.Length)
            throw new ArgumentException("Every selected item must be a unique item owned by this list.", nameof(nextItems));
        Array.Sort(next, (left, right) => _items.IndexOf(left).CompareTo(_items.IndexOf(right)));
        ListItem[] previous = _selectedItems;
        bool equal = previous.Length == next.Length && previous.SequenceEqual(next, ReferenceEqualityComparer.Instance);
        if (equal) return;
        if (setAnchor) _selectionAnchor = anchorAfterChange;
        EventHandler<ListBoxSelectionChangedEventArgs>? handler = _selectionChanged;
        ListBoxSelectionChangedEventArgs args = new(previous, next);
        _selectedItems = next;
        ++_selectionEpoch;
        _selectedItem = next.FirstOrDefault();
        _revealItem = focusTarget is not null && Owns(focusTarget) ? focusTarget : _selectedItem;
        ++_revision;
        _revealRequested = _revealItem is not null;
        Func<bool>? focusGuard = requestFocus
            ? CaptureFocusRequestGuard?.Invoke(this, focusTarget is not null && Owns(focusTarget) ? focusTarget : next.FirstOrDefault())
            : null;
        long committedRevision = _revision, committedAttachment = AttachmentVersion, committedEpoch = _selectionEpoch;
        ListBoxSelectionMode committedMode = _selectionMode;
        bool IsCommitCurrent() => !IsDisposed && AttachmentVersion == committedAttachment && _revision == committedRevision &&
            _selectionEpoch == committedEpoch && _selectionMode == committedMode && ReferenceEquals(_selectedItems, next);
        UpdateTabCandidate();
        if (!IsCommitCurrent()) { handler?.Invoke(this, args); return; }
        ListItem? focusDestination = focusTarget is not null && Owns(focusTarget) ? focusTarget : _selectedItem;
        if (focusDestination is null && _focusIntentPending && _focusIntentKind == FocusIntentKind.Selection) CancelFocusIntent();
        NotifyChanged(UiChangeKind.Layout);
        if (!IsCommitCurrent()) { handler?.Invoke(this, args); return; }
        if (requestFocus && focusDestination is not null && (focusGuard?.Invoke() ?? true))
            RequestFocus(focusDestination, _focusIntentPending && _focusIntentKind == FocusIntentKind.Structural
                ? FocusIntentKind.Structural : FocusIntentKind.Selection, focusGuard);
        handler?.Invoke(this, args);
    }

    internal void ReserveCollectionBinding(object binding)
    {
        VerifyListThread();
        ArgumentNullException.ThrowIfNull(binding);
        if (_collectionBinding is not null) throw new InvalidOperationException("This ListBox already has a live collection binding.");
        if (_items.Count != 0 || _rows.Count != 0 || _selectedItems.Length != 0)
            throw new InvalidOperationException("A collection binding requires an empty ListBox.");
        _collectionBinding = binding;
    }

    internal void ReleaseCollectionBinding(object binding)
    {
        VerifyListThread();
        if (ReferenceEquals(_collectionBinding, binding)) _collectionBinding = null;
    }

    internal bool IsCollectionBindingCurrent(object binding) => ReferenceEquals(_collectionBinding, binding) && !IsDisposed;

    internal void ApplyBoundItems(object binding, IReadOnlyList<ListItem> nextItems)
    {
        VerifyListThread();
        if (!IsCollectionBindingCurrent(binding)) return;
        _ = ApplyItemsSnapshot(nextItems, () => IsCollectionBindingCurrent(binding), afterLogicalCommit: null);
    }

    internal bool ApplyUnboundItemsSnapshot(IReadOnlyList<ListItem> nextItems, Func<bool> isCurrent,
        IReadOnlyDictionary<ListItem, ListBoxRowDecorationKind> rowDecorations, Action afterLogicalCommit)
    {
        ArgumentNullException.ThrowIfNull(nextItems);
        ArgumentNullException.ThrowIfNull(isCurrent);
        ArgumentNullException.ThrowIfNull(rowDecorations);
        ArgumentNullException.ThrowIfNull(afterLogicalCommit);
        VerifyListThread();
        VerifyNotCollectionBound();
        if (nextItems.Any(item => item is null || item.RawListBox is not null))
            throw new InvalidOperationException("An unbound ListBox snapshot requires fresh items.");
        return ApplyItemsSnapshot(nextItems, isCurrent, afterLogicalCommit, rowDecorations,
            completeCommittedSnapshotWhenOwnerChanges: true);
    }

    private bool ApplyItemsSnapshot(IReadOnlyList<ListItem> nextItems, Func<bool> isCurrent,
        Action? afterLogicalCommit, IReadOnlyDictionary<ListItem, ListBoxRowDecorationKind>? rowDecorations = null,
        bool completeCommittedSnapshotWhenOwnerChanges = false)
    {
        long committedStructureRevision = -1;
        bool IsCurrent() => committedStructureRevision >= 0
            ? _structureRevision == committedStructureRevision && !IsDisposed && !_content.IsDisposed &&
                ReferenceEquals(_content.Parent, _viewport) && _viewport.InternalChildren.Count == 1 &&
                ReferenceEquals(_viewport.InternalChildren[0], _content) && ReferenceEquals(_viewport.Parent, this)
            : isCurrent();
        if (!IsCurrent()) return false;
        if (nextItems.Any(item => item is null || item.RawListBox is not null && !ReferenceEquals(item.RawListBox, this)) ||
            nextItems.Distinct(ReferenceEqualityComparer.Instance).Count() != nextItems.Count)
            throw new InvalidOperationException("The collection snapshot contains an invalid or repeated ListItem instance.");

        ListItem[] previousItems = _items.ToArray();
        ListItem[] previousSelection = _selectedItems;
        ListItem? focused = LogicalFocusedItem() ?? _focusedItem;
        if (!IsCurrent()) return false;
        bool listHadFocus = HasListFocus();
        if (!IsCurrent()) return false;
        ListItem? anchor = _selectionAnchor;
        ListItem? reveal = _revealItem;
        HashSet<ListItem> nextSet = new(nextItems, ReferenceEqualityComparer.Instance);
        var removedRowSet = new HashSet<Button>(previousItems.Where(item => !nextSet.Contains(item)).Select(item => _rows[item]),
            ReferenceEqualityComparer.Instance);
        if (completeCommittedSnapshotWhenOwnerChanges)
        {
            foreach (UiNode child in _content.InternalChildren)
                if (child is Button row && !ReferenceEquals(row, _emptyRow) &&
                    !_rows.Values.Contains(row, ReferenceEqualityComparer.Instance))
                    removedRowSet.Add(row);
        }
        Button[] removedRows = removedRowSet.ToArray();
        bool focusedRemoved = focused is not null && !nextSet.Contains(focused);
        ListItem? focusFallback = focusedRemoved
            ? nextItems.Count == 0 ? null : nextItems[Math.Min(Math.Max(Array.IndexOf(previousItems, focused), 0), nextItems.Count - 1)]
            : focused;
        HashSet<ListItem> previousSelectionSet = new(previousSelection, ReferenceEqualityComparer.Instance);
        List<ListItem> orderedSelection = [];
        Dictionary<ListItem, Button> nextRows = new(ReferenceEqualityComparer.Instance);
        foreach (ListItem item in nextItems)
        {
            nextRows.Add(item, _rows.TryGetValue(item, out Button? row) ? row : CreateBoundRow(item));
            if (previousSelectionSet.Contains(item)) orderedSelection.Add(item);
        }
        if (rowDecorations is not null)
        {
            if (rowDecorations.Count != nextItems.Count)
                throw new InvalidOperationException("The unbound ListBox snapshot requires one decoration for each item.");
            foreach (ListItem item in nextItems)
            {
                if (!rowDecorations.TryGetValue(item, out ListBoxRowDecorationKind decoration) ||
                    decoration is not (ListBoxRowDecorationKind.File or ListBoxRowDecorationKind.Folder))
                    throw new InvalidOperationException("The unbound ListBox snapshot contains a missing or invalid row decoration.");
                nextRows[item].SetListRowDecoration(ListBoxRowDecorationImages.Get(decoration), decoration);
            }
        }
        Dictionary<Button, SnapshotRowStamp> snapshotRows = new(ReferenceEqualityComparer.Instance);
        foreach (ListItem item in previousItems)
            if (!nextSet.Contains(item) && _rows.TryGetValue(item, out Button? row)) snapshotRows.TryAdd(row, SnapshotRowStamp.Capture(item, row));
        foreach (var pair in nextRows) snapshotRows.TryAdd(pair.Value, SnapshotRowStamp.Capture(pair.Key, pair.Value));
        foreach (Button row in removedRows) snapshotRows.TryAdd(row, SnapshotRowStamp.Capture(null, row));
        bool ContinueAfterCommit()
        {
            if (IsCurrent()) return true;
            RetireSupersededSnapshotRows(snapshotRows);
            return false;
        }
        ListItem[] nextSelection = orderedSelection.ToArray();
        if (_selectionMode == ListBoxSelectionMode.Single && nextSelection.Length > 1) nextSelection = [nextSelection[0]];
        bool selectionChanged = !SelectionEquals(previousSelection, nextSelection);

        // Publish one coherent logical snapshot before tree callbacks can re-enter.
        foreach (ListItem item in previousItems)
            if (!nextSet.Contains(item)) item.RawListBox = null;
        foreach (ListItem item in nextItems) item.RawListBox = this;
        _rows.Clear();
        foreach (var pair in nextRows) _rows.Add(pair.Key, pair.Value);
        _items.Clear(); _items.AddRange(nextItems);
        _selectedItems = nextSelection;
        _selectedItem = nextSelection.FirstOrDefault();
        _selectionAnchor = anchor is not null && nextSet.Contains(anchor) ? anchor : nextSelection.FirstOrDefault();
        _focusedItem = focusedRemoved ? focusFallback : focused;
        if (_focusedItem is not null && !nextSet.Contains(_focusedItem)) _focusedItem = _selectedItem ?? _items.FirstOrDefault();
        _revealItem = reveal is not null && nextSet.Contains(reveal) ? reveal : _selectedItem;
        _revealRequested = _revealItem is not null;
        if (selectionChanged) ++_selectionEpoch;

        ++_structureRevision; ++_revision; ResetTypeAhead();
        long thisStructureRevision = _structureRevision;
        committedStructureRevision = thisStructureRevision;
        long committedRevision = _revision, listAttachment = AttachmentVersion, listLink = ParentLinkRevision;
        long viewportAttachment = _viewport.AttachmentVersion, contentAttachment = _content.AttachmentVersion;
        long viewportLink = _viewport.ParentLinkRevision, contentLink = _content.ParentLinkRevision;
        SnapshotRowStamp emptyRowStamp = SnapshotRowStamp.Capture(null, _emptyRow);
        ActiveSnapshotStage CreateStage() => new(nextRows.Keys.ToArray(), nextRows, snapshotRows,
            committedRevision, thisStructureRevision, listAttachment, listLink, viewportAttachment,
            contentAttachment, viewportLink, contentLink, emptyRowStamp);
        ActiveSnapshotStage? stage = removedRows.Length != 0 && nextRows.Values.Any(row => row.Parent is null)
            ? CreateStage() : null;
        ActiveSnapshotStageScope? activeSnapshotScope = stage is null ? null : new(this, stage);
        try
        {
            afterLogicalCommit?.Invoke();
            if (!ContinueAfterCommit()) return false;
            HashSet<Button>? currentRows = null;
            long currentRowsRevision = -1;
            foreach (Button row in removedRows)
            {
                SnapshotRowStamp stamp = snapshotRows[row];
                if (stage is not null) stage.InFlightRemoval = row;
                try { RetireSnapshotRow(row, stamp, ref currentRows, ref currentRowsRevision); }
                finally { if (stage is not null) stage.InFlightRemoval = null; }
                if (!ContinueAfterCommit()) return false;
            }
            if (stage is not null) stage.IsCompleting = true;
            try
            {
                if (nextItems.Count == 0)
                {
                    if (!ReferenceEquals(_emptyRow.Parent, _content))
                        InsertSnapshotRow(_emptyRow, 0, ref emptyRowStamp);
                }
                else if (ReferenceEquals(_emptyRow.Parent, _content)) RemoveSnapshotPlaceholder(ref emptyRowStamp);
                if (stage is not null) stage.EmptyRowStamp = emptyRowStamp;
                if (!ContinueAfterCommit()) return false;
                for (int i = 0; i < nextItems.Count; i++)
                {
                    Button row = nextRows[nextItems[i]];
                    if (row.Parent is null && !_content.InternalChildren.Contains(row, ReferenceEqualityComparer.Instance))
                    {
                        SnapshotRowStamp stamp = snapshotRows[row];
                        try { InsertSnapshotRow(row, Math.Min(i, _content.InternalChildren.Count), ref stamp); }
                        finally
                        {
                            snapshotRows[row] = stamp;
                        }
                    }
                    if (!ContinueAfterCommit()) return false;
                }
                List<UiNode> desiredChildren = nextItems.Select(item => (UiNode)nextRows[item]).ToList();
                if (nextItems.Count == 0) desiredChildren.Add(_emptyRow);
                if (desiredChildren.Count != _content.InternalChildren.Count)
                    throw new InvalidOperationException("The ListBox row structure could not be reconciled.");
                _content.CommitChildPermutation(desiredChildren);
            }
            finally { if (stage is not null) stage.IsCompleting = false; }
            if (stage is not null) stage.StructureComplete = true;
            if (!ContinueAfterCommit()) return false;
            if (focusedRemoved)
            {
                if (listHadFocus) RequestFocus(focusFallback, FocusIntentKind.Structural);
                else if (_focusIntentPending && _focusIntentItem == focused) CancelFocusIntent();
                if (!ContinueAfterCommit()) return false;
            }
            RefreshEmptyState();
            if (!ContinueAfterCommit()) return false;
            NotifyChanged(UiChangeKind.Layout);
            if (!ContinueAfterCommit()) return false;
            if (selectionChanged) _selectionChanged?.Invoke(this, new(previousSelection, nextSelection));
            return true;
        }
        catch (Exception error)
        {
            stage ??= CreateStage();
            activeSnapshotScope ??= new(this, stage);
            stage.EmptyRowStamp = emptyRowStamp;
            List<Exception> cleanupErrors = [];
            HashSet<Button>? currentRows = null;
            long currentRowsRevision = -1;
            foreach (Button row in removedRows)
            {
                stage.InFlightRemoval = row;
                try { RetireSnapshotRow(row, snapshotRows[row], ref currentRows, ref currentRowsRevision); }
                catch (Exception cleanupError) { cleanupErrors.Add(cleanupError); }
                finally { stage.InFlightRemoval = null; }
            }
            if (IsStageCurrent(stage, allowStateChanges: true))
            {
                stage.IsCompleting = true;
                try { stage.StructureComplete = CompleteSnapshotRowStructure(stage, requireExactRemovalSet: false, cleanupErrors: cleanupErrors); }
                catch (Exception cleanupError) { cleanupErrors.Add(cleanupError); }
                finally { stage.IsCompleting = false; }
            }
            if (!IsStageCurrent(stage, allowStateChanges: true))
                RetireSupersededSnapshotRows(snapshotRows, cleanupErrors);
            if (cleanupErrors.Count == 0) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            throw new AggregateException("ListBox snapshot publication and cleanup both failed.",
                new[] { error }.Concat(cleanupErrors));
        }
        finally { activeSnapshotScope?.Dispose(); }
    }

    private void RetireSupersededSnapshotRows(IReadOnlyDictionary<Button, SnapshotRowStamp> snapshotRows, List<Exception>? cleanupErrors = null)
    {
        List<Exception>? failures = cleanupErrors;
        HashSet<Button>? currentRows = null;
        long currentRowsRevision = -1;
        foreach (var pair in snapshotRows)
        {
            Button row = pair.Key;
            SnapshotRowStamp stamp = pair.Value;
            try { RetireSnapshotRow(row, stamp, ref currentRows, ref currentRowsRevision); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        foreach (SnapshotRowStamp stamp in snapshotRows.Values)
            if (stamp.Item is { } item && !_rows.ContainsKey(item) && ReferenceEquals(item.RawListBox, this)) item.RawListBox = null;
        if (cleanupErrors is null)
        {
            if (failures is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures is { Count: > 1 }) throw new AggregateException("ListBox snapshot retirement encountered multiple failures.", failures);
        }
    }

    private void RetireSnapshotRow(Button row, SnapshotRowStamp stamp, ref HashSet<Button>? currentRows, ref long currentRowsRevision)
    {
        if (row.IsDisposed || IsSnapshotRowAdopted(stamp, row, ref currentRows, ref currentRowsRevision)) return;
        long expectedLink = stamp.ParentLinkRevision;
        long expectedAttachment = stamp.AttachmentVersion;
        Exception? removalError = null;
        if (ReferenceEquals(stamp.Parent, _content) && ReferenceEquals(row.Parent, stamp.Parent) &&
            row.ParentLinkRevision == expectedLink && row.AttachmentVersion == expectedAttachment)
        {
            expectedLink = unchecked(expectedLink + 1);
            if (stamp.WasAttached) expectedAttachment = unchecked(expectedAttachment + 1);
            try { _content.Remove(row); }
            catch (Exception error) { removalError = error; }
        }
        try
        {
            if (!row.IsDisposed && row.Parent is null && row.ParentLinkRevision == expectedLink &&
                row.AttachmentVersion == expectedAttachment && !IsSnapshotRowAdopted(stamp, row, ref currentRows, ref currentRowsRevision)) row.Dispose();
        }
        catch (Exception cleanupError) when (removalError is not null)
        { throw new AggregateException("ListBox snapshot row retirement and cleanup both failed.", removalError, cleanupError); }
        if (removalError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(removalError).Throw();
    }

    private bool CompleteRetainedSnapshotRows()
    {
        ActiveSnapshotStage? stage = _activeSnapshotStage;
        if (stage is null) return true;
        if (_structureRevision != stage.StructureRevision) return IsLatestRowsCoherent();
        if (stage.IsCompleting) return IsStageRowsCoherent(stage);
        if (stage.InFlightRemoval is null) return stage.StructureComplete && IsStageRowsCoherent(stage);
        if (!IsStageCurrent(stage) || !HasExactPostUnlinkRow(stage)) return false;
        stage.IsCompleting = true;
        try { return CompleteSnapshotRowStructure(stage, requireExactRemovalSet: true); }
        finally { stage.IsCompleting = false; }
    }

    private bool IsStageCurrent(ActiveSnapshotStage stage, bool allowStateChanges = false)
    {
        if (IsDisposed || _viewport.IsDisposed || _content.IsDisposed || _emptyRow.IsDisposed ||
            (!allowStateChanges && _revision != stage.Revision) ||
            _structureRevision != stage.StructureRevision || AttachmentVersion != stage.ListAttachment ||
            ParentLinkRevision != stage.ListLink ||
            _viewport.AttachmentVersion != stage.ViewportAttachment || _content.AttachmentVersion != stage.ContentAttachment ||
            _viewport.ParentLinkRevision != stage.ViewportLink || _content.ParentLinkRevision != stage.ContentLink ||
            InternalChildren.Count != 1 || !ReferenceEquals(InternalChildren[0], _viewport) ||
            !ReferenceEquals(_viewport.Parent, this) || _viewport.InternalChildren.Count != 1 ||
            !ReferenceEquals(_viewport.InternalChildren[0], _content) || !ReferenceEquals(_content.Parent, _viewport) ||
            _items.Count != stage.Items.Length || _rows.Count != stage.Rows.Count) return false;
        for (int i = 0; i < stage.Items.Length; i++)
            if (!ReferenceEquals(_items[i], stage.Items[i]) || !ReferenceEquals(stage.Items[i].RawListBox, this) ||
                !_rows.TryGetValue(stage.Items[i], out Button? row) || !ReferenceEquals(row, stage.Rows[stage.Items[i]])) return false;
        foreach (var pair in stage.Rows)
        {
            Button row = pair.Value;
            if (!stage.SnapshotRows.TryGetValue(row, out SnapshotRowStamp stamp) || !ReferenceEquals(stamp.Item, pair.Key)) return false;
            if (row.IsDisposed || !ReferenceEquals(row.Parent, stamp.Parent) ||
                row.ParentLinkRevision != stamp.ParentLinkRevision || row.AttachmentVersion != stamp.AttachmentVersion) return false;
        }
        return true;
    }

    private bool IsStageRowsCoherent(ActiveSnapshotStage stage)
    {
        if (!IsStageCurrent(stage)) return false;
        int expectedCount = stage.Items.Length == 0 ? 1 : stage.Items.Length;
        if (_content.InternalChildren.Count != expectedCount) return false;
        for (int i = 0; i < stage.Items.Length; i++)
        {
            Button row = stage.Rows[stage.Items[i]];
            if (!ReferenceEquals(_content.InternalChildren[i], row) || !ReferenceEquals(row.Parent, _content)) return false;
        }
        return stage.Items.Length != 0 || ReferenceEquals(_content.InternalChildren[0], _emptyRow);
    }

    private bool IsLatestRowsCoherent()
    {
        if (IsDisposed || _viewport.IsDisposed || _content.IsDisposed || _rows.Count != _items.Count ||
            InternalChildren.Count != 1 || !ReferenceEquals(InternalChildren[0], _viewport) ||
            !ReferenceEquals(_viewport.Parent, this) || _viewport.InternalChildren.Count != 1 ||
            !ReferenceEquals(_viewport.InternalChildren[0], _content) || !ReferenceEquals(_content.Parent, _viewport) ||
            _viewport.OwnerThreadId != OwnerThreadId || _content.OwnerThreadId != _viewport.OwnerThreadId)
            return false;
        int expectedCount = _items.Count == 0 ? 1 : _items.Count;
        if (_content.InternalChildren.Count != expectedCount) return false;
        for (int i = 0; i < _items.Count; i++)
        {
            ListItem item = _items[i];
            if (!ReferenceEquals(item.RawListBox, this) || !_rows.TryGetValue(item, out Button? row) ||
                row.IsDisposed || !ReferenceEquals(row.Parent, _content) ||
                row.OwnerThreadId != _content.OwnerThreadId ||
                !ReferenceEquals(_content.InternalChildren[i], row)) return false;
        }
        return _items.Count != 0 || ReferenceEquals(_content.InternalChildren[0], _emptyRow) &&
            ReferenceEquals(_emptyRow.Parent, _content) && _emptyRow.OwnerThreadId == _content.OwnerThreadId;
    }

    private bool HasExactPostUnlinkRow(ActiveSnapshotStage stage)
    {
        Button row = stage.InFlightRemoval!;
        SnapshotRowStamp original = stage.SnapshotRows[row];
        return ReferenceEquals(original.Parent, _content) && row.Parent is null &&
            row.ParentLinkRevision == unchecked(original.ParentLinkRevision + 1) &&
            row.AttachmentVersion == unchecked(original.AttachmentVersion + (original.WasAttached ? 1 : 0)) &&
            !_content.InternalChildren.Contains(row, ReferenceEqualityComparer.Instance);
    }

    private bool CompleteSnapshotRowStructure(ActiveSnapshotStage stage, bool requireExactRemovalSet,
        List<Exception>? cleanupErrors = null)
    {
        bool IsCurrent() => IsStageCurrent(stage, allowStateChanges: cleanupErrors is not null);
        if (!IsCurrent()) return false;
        long contentRevision = _content.ChildStructureRevision;
        HashSet<Button> desiredRows = new(stage.Rows.Values, ReferenceEqualityComparer.Instance);
        foreach (UiNode child in _content.InternalChildren)
            if (child is not Button row || !ReferenceEquals(row, _emptyRow) && !desiredRows.Contains(row)) return false;
        if (requireExactRemovalSet && stage.InFlightRemoval is null) return false;

        if (stage.Items.Length == 0)
        {
            if (!ReferenceEquals(_emptyRow.Parent, _content))
            {
                long link = _emptyRow.ParentLinkRevision, attachment = _emptyRow.AttachmentVersion;
                try { InsertSnapshotRow(_emptyRow, 0, ref stage.EmptyRowStamp); }
                catch (Exception error) when (cleanupErrors is not null) { cleanupErrors.Add(error); }
                if (!IsCurrent() || _content.ChildStructureRevision != unchecked(contentRevision + 1) ||
                    _emptyRow.ParentLinkRevision != unchecked(link + 1) ||
                    _emptyRow.AttachmentVersion != unchecked(attachment + (_content.OwnerThreadId.HasValue ? 1 : 0))) return false;
                contentRevision = _content.ChildStructureRevision;
            }
        }
        else if (ReferenceEquals(_emptyRow.Parent, _content))
        {
            long link = _emptyRow.ParentLinkRevision, attachment = _emptyRow.AttachmentVersion;
            try { RemoveSnapshotPlaceholder(ref stage.EmptyRowStamp); }
            catch (Exception error) when (cleanupErrors is not null) { cleanupErrors.Add(error); }
            if (!IsCurrent() || _content.ChildStructureRevision != unchecked(contentRevision + 1) ||
                _emptyRow.ParentLinkRevision != unchecked(link + 1) ||
                _emptyRow.AttachmentVersion != unchecked(attachment + (_content.OwnerThreadId.HasValue ? 1 : 0))) return false;
            contentRevision = _content.ChildStructureRevision;
        }
        for (int i = 0; i < stage.Items.Length; i++)
        {
            Button row = stage.Rows[stage.Items[i]];
            if (ReferenceEquals(row.Parent, _content)) continue;
            SnapshotRowStamp before = stage.SnapshotRows[row];
            if (before.Parent is not null || row.Parent is not null ||
                _content.InternalChildren.Contains(row, ReferenceEqualityComparer.Instance)) return false;
            SnapshotRowStamp after = before;
            try { InsertSnapshotRow(row, Math.Min(i, _content.InternalChildren.Count), ref after); }
            catch (Exception error) when (cleanupErrors is not null) { cleanupErrors.Add(error); }
            finally
            {
                stage.SnapshotRows[row] = after;
            }
            long nextLink = unchecked(before.ParentLinkRevision + 1);
            long nextAttachment = unchecked(before.AttachmentVersion + (_content.OwnerThreadId.HasValue ? 1 : 0));
            if (!IsCurrent() || _content.ChildStructureRevision != unchecked(contentRevision + 1) || !ReferenceEquals(row.Parent, _content) ||
                row.ParentLinkRevision != nextLink || row.AttachmentVersion != nextAttachment) return false;
            contentRevision = _content.ChildStructureRevision;
        }
        List<UiNode> desiredChildren = stage.Items.Select(item => (UiNode)stage.Rows[item]).ToList();
        if (stage.Items.Length == 0) desiredChildren.Add(_emptyRow);
        if (desiredChildren.Count != _content.InternalChildren.Count) return false;
        bool orderChanged = desiredChildren.Where((child, index) => !ReferenceEquals(_content.InternalChildren[index], child)).Any();
        try { _content.CommitChildPermutation(desiredChildren); }
        catch (Exception error) when (cleanupErrors is not null) { cleanupErrors.Add(error); }
        return IsCurrent() && (!orderChanged || _content.ChildStructureRevision == unchecked(contentRevision + 1));
    }

    private void InsertSnapshotRow(Button row, int index, ref SnapshotRowStamp stamp)
    {
        SnapshotRowStamp before = stamp;
        if (before.Parent is not null || !before.Matches(row))
            throw new InvalidOperationException("The ListBox snapshot row changed before insertion.");
        bool contentWasAttached = _content.OwnerThreadId.HasValue;
        try { _content.Insert(index, row); }
        finally
        {
            long linked = unchecked(before.ParentLinkRevision + 1);
            long attached = unchecked(before.AttachmentVersion + (contentWasAttached ? 1 : 0));
            if (!row.IsDisposed && !_content.IsDisposed && ReferenceEquals(row.Parent, _content) && row.ParentLinkRevision == linked &&
                row.AttachmentVersion == attached)
                stamp = before with { Parent = _content, ParentLinkRevision = linked,
                    AttachmentVersion = attached, WasAttached = contentWasAttached };
            else if (!row.IsDisposed && contentWasAttached && row.Parent is null && !row.OwnerThreadId.HasValue &&
                row.ParentLinkRevision == unchecked(linked + 1) && row.AttachmentVersion == before.AttachmentVersion)
                stamp = before with { ParentLinkRevision = unchecked(linked + 1) };
        }
    }

    private void RemoveSnapshotPlaceholder(ref SnapshotRowStamp stamp)
    {
        SnapshotRowStamp before = stamp;
        if (!ReferenceEquals(before.Parent, _content) || !before.Matches(_emptyRow))
            throw new InvalidOperationException("The ListBox snapshot placeholder changed before removal.");
        try { _content.Remove(_emptyRow); }
        finally
        {
            long link = unchecked(before.ParentLinkRevision + 1);
            long attachment = unchecked(before.AttachmentVersion + (before.WasAttached ? 1 : 0));
            if (!_emptyRow.IsDisposed && _emptyRow.Parent is null && _emptyRow.ParentLinkRevision == link && _emptyRow.AttachmentVersion == attachment)
                stamp = before with { Parent = null, ParentLinkRevision = link,
                    AttachmentVersion = attachment, WasAttached = false };
        }
    }

    private sealed class ActiveSnapshotStageScope : IDisposable
    {
        private readonly ListBox _owner;
        private readonly ActiveSnapshotStage _stage;
        private readonly ActiveSnapshotStage? _previous;
        internal ActiveSnapshotStageScope(ListBox owner, ActiveSnapshotStage stage)
        {
            _owner = owner;
            _stage = stage;
            _previous = owner._activeSnapshotStage;
            owner._activeSnapshotStage = stage;
        }
        public void Dispose()
        {
            if (ReferenceEquals(_owner._activeSnapshotStage, _stage)) _owner._activeSnapshotStage = _previous;
        }
    }

    private sealed class ActiveSnapshotStage(ListItem[] items, Dictionary<ListItem, Button> rows,
        Dictionary<Button, SnapshotRowStamp> snapshotRows, long revision, long structureRevision,
        long listAttachment, long listLink, long viewportAttachment, long contentAttachment, long viewportLink, long contentLink,
        SnapshotRowStamp emptyRowStamp)
    {
        internal readonly ListItem[] Items = items;
        internal readonly Dictionary<ListItem, Button> Rows = rows;
        internal readonly Dictionary<Button, SnapshotRowStamp> SnapshotRows = snapshotRows;
        internal readonly long Revision = revision;
        internal readonly long StructureRevision = structureRevision;
        internal readonly long ListAttachment = listAttachment;
        internal readonly long ListLink = listLink;
        internal readonly long ViewportAttachment = viewportAttachment;
        internal readonly long ContentAttachment = contentAttachment;
        internal readonly long ViewportLink = viewportLink;
        internal readonly long ContentLink = contentLink;
        internal SnapshotRowStamp EmptyRowStamp = emptyRowStamp;
        internal Button? InFlightRemoval;
        internal bool IsCompleting;
        internal bool StructureComplete;
    }

    private bool IsSnapshotRowAdopted(SnapshotRowStamp stamp, Button row, ref HashSet<Button>? currentRows, ref long currentRowsRevision)
    {
        if (stamp.Item is { } item) return _rows.TryGetValue(item, out Button? current) && ReferenceEquals(current, row);
        if (currentRows is null || currentRowsRevision != _structureRevision)
        {
            currentRows = new(_rows.Values, ReferenceEqualityComparer.Instance);
            currentRowsRevision = _structureRevision;
        }
        return currentRows.Contains(row);
    }

    private readonly record struct SnapshotRowStamp(ListItem? Item, UiElement? Parent, long ParentLinkRevision,
        long AttachmentVersion, bool WasAttached)
    {
        internal static SnapshotRowStamp Capture(ListItem? item, Button row) =>
            new(item, row.Parent, row.ParentLinkRevision, row.AttachmentVersion, row.OwnerThreadId.HasValue);
        internal bool Matches(Button row) => !row.IsDisposed && ReferenceEquals(row.Parent, Parent) &&
            row.ParentLinkRevision == ParentLinkRevision && row.AttachmentVersion == AttachmentVersion;
    }

    private void VerifyNotCollectionBound()
    {
        if (_collectionBinding is not null)
            throw new InvalidOperationException("This ListBox is collection-bound; change its source collection instead of editing ListBox.Items.");
    }

    private Button CreateBoundRow(ListItem item)
    {
        var row = new Button(item.RawText);
        row.SetFrameworkThemeFace(false);
        row.AddClass("listbox-item");
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        row.IsTabStop = false;
        row.CheckState = _checkBoxes ? item.RawIsChecked : null;
        row.Click += (_, _) =>
        {
            if (!Owns(item)) return;
            var pointerSelection = ConsumePointerSelection(item, row);
            FocusAndSelect(item, pointerSelection.Shift, pointerSelection.Control, pointerSelection.Shift && pointerSelection.Control);
        };
        return row;
    }

    private static bool SelectionEquals(IReadOnlyList<ListItem> left, IReadOnlyList<ListItem> right) =>
        left.Count == right.Count && left.SequenceEqual(right, ReferenceEqualityComparer.Instance);

    private ListItem? NeighborAtOldIndex(int index) => index + 1 < _items.Count ? _items[index + 1] : index > 0 ? _items[index - 1] : null;
    private bool HasListFocus() => HasLogicalFocus?.Invoke(this) ?? (_emptyRow.IsFocused || _rows.Values.Any(row => row.IsFocused));
    private ListItem? LogicalFocusedItem() => GetLogicalFocusedItem?.Invoke(this) ?? _rows.FirstOrDefault(pair => pair.Value.IsFocused).Key;
    private Button? LogicalFocusedControl() => GetLogicalFocusedControl?.Invoke(this) ?? (_emptyRow.IsFocused ? _emptyRow : _rows.Values.FirstOrDefault(row => row.IsFocused));
    private void RequestFocus(ListItem? item, FocusIntentKind kind, Func<bool>? authority = null)
    {
        _focusIntentPending = true; _focusIntentItem = item; _focusIntentKind = kind;
        _focusIntentAuthority = authority;
        _focusIntentGeneration++; _focusIntentAttachment = AttachmentVersion;
        FocusRequested?.Invoke(this, item);
    }
    private void CancelFocusIntent()
    {
        _focusIntentPending = false; _focusIntentItem = null; _focusIntentAuthority = null; _focusIntentGeneration++;
    }
    private void RefreshEmptyState()
    {
        bool empty = _items.Count == 0;
        bool attached = _emptyRow.Parent is not null;
        if (empty && !attached) _content.Insert(0, _emptyRow);
        else if (!empty && attached) _content.Remove(_emptyRow);
        UpdateTabCandidate();
    }
    private void UpdateTabCandidate()
    {
        if (_emptyRow.IsDisposed || _content.IsDisposed) return;
        long structure = _structureRevision, attachment = AttachmentVersion;
        long emptyAttachment = _emptyRow.AttachmentVersion, contentAttachment = _content.AttachmentVersion;
        ListItem[] selection = _selectedItems;
        HashSet<ListItem> selectedItems = new(selection, ReferenceEqualityComparer.Instance);
        bool IsRefreshCurrent() => !IsDisposed && !_emptyRow.IsDisposed && !_content.IsDisposed &&
            AttachmentVersion == attachment && _emptyRow.AttachmentVersion == emptyAttachment && _content.AttachmentVersion == contentAttachment &&
            structure == _structureRevision && ReferenceEquals(selection, _selectedItems);
        _emptyRow.IsTabStop = _isTabStop && _items.Count == 0;
        if (!IsRefreshCurrent()) return;
        Button candidate = TabCandidate;
        foreach (var pair in _rows.ToArray())
        {
            if (!IsRefreshCurrent() || !_rows.TryGetValue(pair.Key, out Button? current) || !ReferenceEquals(current, pair.Value) || pair.Value.IsDisposed) return;
            pair.Value.IsTabStop = _isTabStop && ReferenceEquals(pair.Value, candidate);
            if (!IsRefreshCurrent() || !_rows.TryGetValue(pair.Key, out current) || !ReferenceEquals(current, pair.Value) || pair.Value.IsDisposed) return;
            bool selected = selectedItems.Contains(pair.Key);
            bool marked = pair.Value.Classes.Contains("listbox-selected", StringComparer.Ordinal);
            if (marked != selected) { if (selected) pair.Value.AddClass("listbox-selected"); else pair.Value.RemoveClass("listbox-selected"); }
            if (!IsRefreshCurrent() || !_rows.TryGetValue(pair.Key, out current) || !ReferenceEquals(current, pair.Value) || pair.Value.IsDisposed) return;
        }
    }

    internal override void OnDetaching()
    {
        ResetTypeAhead();
        _revealRequested = false; CancelFocusIntent(); ++_revision;
        ClearPointerSelectionToken();
        FocusRequested = null; CaptureFocusRequestGuard = null; HasLogicalFocus = null; GetLogicalFocusedItem = null; GetLogicalFocusedControl = null; GetTypeAheadEligibility = null; CompletedPointerClick = null;
        base.OnDetaching();
    }

    protected override void DisposeCore()
    {
        ResetTypeAhead();
        _revealRequested = false; CancelFocusIntent(); _selectionChanged = null; _itemCheckedChanged = null;
        ClearPointerSelectionToken();
        FocusRequested = null; CaptureFocusRequestGuard = null; HasLogicalFocus = null; GetLogicalFocusedItem = null; GetLogicalFocusedControl = null; GetTypeAheadEligibility = null; CompletedPointerClick = null;
        foreach (ListItem item in _items) item.RawListBox = null;
        foreach (Button row in _rows.Values.ToArray()) if (!row.IsDisposed) row.Dispose();
        _rows.Clear(); _items.Clear(); _selectedItem = null; _selectedItems = []; _selectionAnchor = null; _focusedItem = null; _revealItem = null;
        _compiledSeedItems = null; _compiledSeedRows = null;
        if (!_emptyRow.IsDisposed && (!_compiledFailureCleanup || IsCompiledScaffoldAttachment(_emptyRow))) _emptyRow.Dispose();
        base.DisposeCore();
    }

    private enum FocusIntentKind { Selection, Structural }
}
