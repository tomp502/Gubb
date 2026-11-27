using System.Collections.ObjectModel;
using System.Threading;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Controls;

internal enum PropertyGridStylePart { None, Row, Name, Editor }

/// <summary>A list of string properties with editable values.</summary>
/// <remarks>The labels, editors, rows and scroll panel are owned implementation details. Do not mutate them through the inherited child tree.</remarks>
public sealed partial class PropertyGrid : UiElement
{
    private readonly ScrollPanel _panel;
    private List<PropertyGridRow> _rows = [];
    private Dictionary<PropertyGridItem, PropertyGridRow> _rowsByItem = new(ReferenceEqualityComparer.Instance);
    private ReadOnlyCollection<PropertyGridItem> _items = Array.AsReadOnly(Array.Empty<PropertyGridItem>());
    private EventHandler<PropertyGridValueChangedEventArgs>? _valueChanged;
    private int _synchronising;
    private long _revision;
    private bool _partsReleased;
    private bool _replacingItems;

    public PropertyGrid(IEnumerable<PropertyGridItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        PropertyGridItem[] snapshot = ValidateItems(items);
        _items = Array.AsReadOnly(snapshot);

        Tag = "div";
        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));

        _panel = new ScrollPanel(240);
        _panel.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        _panel.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        Add(_panel);

        foreach (PropertyGridItem item in snapshot)
        {
            PropertyGridRow row = CreateRow(item);
            _rows.Add(row);
            _rowsByItem.Add(item, row);
            _panel.Content.Add(row.Container);
        }
        var claimedItems = new List<PropertyGridItem>(snapshot.Length);
        try
        {
            foreach (PropertyGridItem item in snapshot)
            {
                item.Claim(this);
                claimedItems.Add(item);
            }
        }
        catch
        {
            foreach (PropertyGridItem item in claimedItems) item.Release(this);
            foreach (PropertyGridRow row in _rows)
            {
                row.Editor.TextChanged -= row.TextChanged;
                if (!row.Container.IsDisposed && row.Container.Parent is { } parent) parent.Remove(row.Container);
                if (!row.Container.IsDisposed) row.Container.Dispose();
            }
            throw;
        }
        RegisterBeforeDispose(ReleaseParts);
    }

    public IReadOnlyList<PropertyGridItem> Items
    {
        get { VerifyPublicAccess(); return _items; }
    }

    internal static bool TryGetStylePart(UiElement element, out PropertyGridStylePart part)
    {
        PropertyGridRowContainer? container = element as PropertyGridRowContainer ?? element.Parent as PropertyGridRowContainer;
        if (container?.Owner is not { } owner || owner.IsDisposed || owner._partsReleased ||
            !owner._rowsByItem.TryGetValue(container.Item, out PropertyGridRow? current) || !ReferenceEquals(current.Container, container))
        { part = PropertyGridStylePart.None; return false; }
        part = ReferenceEquals(element, container) ? PropertyGridStylePart.Row :
            ReferenceEquals(element, current.Name) ? PropertyGridStylePart.Name :
            ReferenceEquals(element, current.Editor) ? PropertyGridStylePart.Editor : PropertyGridStylePart.None;
        return part != PropertyGridStylePart.None;
    }

    /// <summary>Replaces the complete item list, retaining rows for item instances that remain in the list.</summary>
    /// <returns><see langword="true"/> when a different ordered item list was published; otherwise <see langword="false"/>.</returns>
    public bool ReplaceItems(IEnumerable<PropertyGridItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        VerifyPublicAccess();
        if (_replacingItems) throw new InvalidOperationException("PropertyGrid items cannot be replaced recursively.");
        UiElement content = _panel.Content;
        if (!HasCurrentRows(content)) throw new InvalidOperationException("The PropertyGrid private rows are not in their owned positions.");

        var baseline = new ReplacementState(_revision, AttachmentVersion, ChildStructureRevision,
            _panel.ChildStructureRevision, content.ChildStructureRevision, content.InternalChildren.ToArray(),
            _items, _rows.ToArray(), content);

        _replacingItems = true;
        List<PropertyGridRow> stagedRows = [];
        List<PropertyGridItem> claimedItems = [];
        bool committed = false;
        try
        {
            PropertyGridItem[] snapshot = ValidateItems(items, this);
            claimedItems = new List<PropertyGridItem>(snapshot.Length);
            EnsureReplacementBaseline(baseline);
            ValidateReplacementOwnership(snapshot);
            if (baseline.Items.SequenceEqual(snapshot, ReferenceEqualityComparer.Instance)) return false;

            var rowSnapshot = snapshot.Select(item => new ItemSnapshot(item, item.KeyCore, item.Name, item.ValueCore, item.IsReadOnlyCore)).ToArray();
            var nextRows = new PropertyGridRow[snapshot.Length];
            var nextMap = new Dictionary<PropertyGridItem, PropertyGridRow>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < snapshot.Length; i++)
            {
                PropertyGridItem item = snapshot[i];
                PropertyGridRow row = _rowsByItem.TryGetValue(item, out PropertyGridRow? retained)
                    ? retained : CreateRow(item);
                if (!ReferenceEquals(row, retained)) stagedRows.Add(row);
                nextRows[i] = row;
                nextMap.Add(item, row);
            }

            List<Exception>? errors = null;
            foreach (PropertyGridRow row in stagedRows)
            {
                try { content.Add(row.Container); }
                catch (Exception error)
                {
                    if (ReferenceEquals(row.Container.Parent, content)) (errors ??= []).Add(error);
                    else
                    {
                        (errors ??= []).Add(error);
                        ThrowCollected("PropertyGrid row staging failed.", errors);
                    }
                }
            }

            EnsureReplacementBaselineAfterStaging(baseline, stagedRows);
            ValidateReplacementOwnership(snapshot);
            ValidateItemSnapshots(rowSnapshot);

            var nextSnapshot = Array.AsReadOnly(snapshot);
            var retainedItems = new HashSet<PropertyGridItem>(snapshot, ReferenceEqualityComparer.Instance);
            PropertyGridRow[] removedRows = baseline.Rows.Where(row => !retainedItems.Contains(row.Item)).ToArray();
            List<PropertyGridRow> nextRowsList = nextRows.ToList();
            UiNode[] nextChildren = nextRows.Select(row => (UiNode)row.Container).ToArray();

            foreach (PropertyGridItem item in snapshot)
            {
                PropertyGrid? owner = item.Owner;
                if (ReferenceEquals(owner, this)) continue;
                if (owner is not null) throw new InvalidOperationException("A property item can belong to only one grid.");
                item.Claim(this);
                claimedItems.Add(item);
            }
            ValidateItemSnapshots(rowSnapshot);

            _items = nextSnapshot;
            _rows = nextRowsList;
            _rowsByItem = nextMap;
            unchecked { _revision++; }
            committed = true;

            foreach (PropertyGridRow row in removedRows)
            {
                row.Editor.TextChanged -= row.TextChanged;
                row.Item.Release(this);
            }

            foreach (PropertyGridRow row in removedRows)
            {
                try { content.Remove(row.Container); }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
            try { content.CommitChildPermutation(nextChildren); }
            catch (Exception error) { (errors ??= []).Add(error); }

            foreach (PropertyGridRow row in removedRows)
                try { row.Container.Dispose(); }
                catch (Exception error) { (errors ??= []).Add(error); }

            if (errors is { Count: > 0 }) ThrowCollected("PropertyGrid items were replaced, but a tree notification or retired-row cleanup failed.", errors);
            return true;
        }
        catch (Exception replacementError)
        {
            if (!committed)
            {
                foreach (PropertyGridItem item in claimedItems) item.Release(this);
                var cleanupErrors = new List<Exception> { replacementError };
                RollBackStagedRows(stagedRows, baseline.Content, cleanupErrors);
                if (cleanupErrors.Count > 1) throw new AggregateException("PropertyGrid replacement and staged-row cleanup failed.", cleanupErrors);
            }
            throw;
        }
        finally { _replacingItems = false; }
    }

    /// <summary>Sets the available content-slot height in logical pixels.</summary>
    /// <remarks>A useful minimum is one 32-pixel row. The available width must fit the 120-pixel name column, its 4-pixel gap, the 14-pixel scrollbar and the editor.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The height is not finite or is not positive.</exception>
    public void SetAllocatedHeight(double height)
    {
        VerifyPublicAccess();
        if (!double.IsFinite(height) || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height), "The allocated height must be finite and positive.");
        _panel.ViewportHeight = height;
    }

    public event EventHandler<PropertyGridValueChangedEventArgs> ValueChanged
    {
        add { VerifyPublicAccess(); _valueChanged += value; }
        remove { VerifyOwnerThread(); _valueChanged -= value; }
    }

    internal void VerifyItemAccess(PropertyGridItem item)
    {
        VerifyPublicAccess();
        if (!ReferenceEquals(item.Owner, this) || !_rowsByItem.ContainsKey(item))
            throw new InvalidOperationException("The property item is not owned by this grid.");
    }

    internal bool OwnsPart(UiElement element)
    {
        if (_partsReleased || IsDisposed) return false;
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, this)) return true;
        return false;
    }

    internal void SetItemValue(PropertyGridItem item, string value)
    {
        VerifyItemAccess(item);
        if (_replacingItems) throw new InvalidOperationException("PropertyGrid items cannot be edited while rows are being replaced.");
        PropertyGridItem.ValidateValue(value, nameof(value));
        if (string.Equals(item.ValueCore, value, StringComparison.Ordinal)) return;

        string oldValue = item.ValueCore;
        item.SetValueCore(value);
        long revision = unchecked(++_revision);
        var args = new PropertyGridValueChangedEventArgs(item, oldValue, value);
        EventHandler<PropertyGridValueChangedEventArgs>? handlers = _valueChanged;
        PropertyGridRow row = _rowsByItem[item];
        _synchronising++;
        try { row.Editor.Text = value; }
        finally { _synchronising--; }
        PublishValueChanged(handlers, args, revision);
    }

    internal void SetItemReadOnly(PropertyGridItem item, bool value)
    {
        VerifyItemAccess(item);
        if (_replacingItems) throw new InvalidOperationException("PropertyGrid items cannot be changed while rows are being replaced.");
        if (item.IsReadOnlyCore == value) return;
        item.SetReadOnlyCore(value);
        unchecked { _revision++; }
        _rowsByItem[item].Editor.IsReadOnly = value;
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        long revision = unchecked(++_revision);
        foreach (PropertyGridRow row in _rows)
        {
            if (revision != _revision || IsDisposed || _partsReleased) return;
            if (!row.Editor.IsDisposed) row.Editor.IsEnabled = current;
        }
        base.OnEnabledChanged(previous, current);
    }

    private void OnEditorTextChanged(PropertyGridItem item, TextBox editor)
    {
        if (_synchronising != 0 || _replacingItems || IsDisposed || _partsReleased || editor.IsDisposed) return;
        if (OwnerThreadId is int ownerThread && ownerThread != Environment.CurrentManagedThreadId) return;
        if (!_rowsByItem.TryGetValue(item, out PropertyGridRow? row) ||
            !ReferenceEquals(editor.Parent, row.Container) || !ReferenceEquals(item.Owner, this)) return;

        string next = editor.Text;
        string old = item.ValueCore;
        if (string.Equals(old, next, StringComparison.Ordinal)) return;
        item.SetValueCore(next);
        long revision = unchecked(++_revision);
        PublishValueChanged(_valueChanged, new PropertyGridValueChangedEventArgs(item, old, next), revision);
    }

    private void PublishValueChanged(EventHandler<PropertyGridValueChangedEventArgs>? handlers,
        PropertyGridValueChangedEventArgs args, long revision)
    {
        if (handlers is null) return;
        foreach (EventHandler<PropertyGridValueChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (revision != _revision || IsDisposed || _partsReleased) return;
            handler(this, args);
        }
    }

    private PropertyGridRow CreateRow(PropertyGridItem item)
    {
        var container = new PropertyGridRowContainer(this, item) { Tag = "div" };
        container.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        container.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        container.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Center);
        container.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        container.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));

        var label = new Label { Text = item.Name, IsTabStop = false };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        label.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);

        var editor = new TextBox
        {
            Text = item.ValueCore,
            IsReadOnly = item.IsReadOnlyCore,
            IsEnabled = IsEnabled
        };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
        editor.LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
        editor.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
        editor.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        PrepareTestingEditor(editor);

        container.Add(label);
        container.Add(editor);
        label.Target = editor;
        EventHandler textChanged = (_, _) => OnEditorTextChanged(item, editor);
        editor.TextChanged += textChanged;
        return new PropertyGridRow(item, container, label, editor, textChanged);
    }

    private static PropertyGridItem[] ValidateItems(IEnumerable<PropertyGridItem> items, PropertyGrid? allowedOwner = null)
    {
        var result = new List<PropertyGridItem>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<PropertyGridItem>(ReferenceEqualityComparer.Instance);
        foreach (PropertyGridItem? item in items)
        {
            if (item is null) throw new ArgumentException("Items cannot contain null.", nameof(items));
            if (!seen.Add(item)) throw new ArgumentException("The same property item cannot appear more than once.", nameof(items));
            if (!keys.Add(item.KeyCore)) throw new ArgumentException($"The key '{item.KeyCore}' appears more than once.", nameof(items));
            if (item.Owner is not null && !ReferenceEquals(item.Owner, allowedOwner))
                throw new InvalidOperationException("A property item can belong to only one grid.");
            if (ReferenceEquals(item.Owner, allowedOwner) && allowedOwner is not null && !allowedOwner._rowsByItem.ContainsKey(item))
                throw new InvalidOperationException("A property item is not part of the current grid snapshot.");
            result.Add(item);
        }

        PropertyGridItem[] snapshot = result.ToArray();
        foreach (PropertyGridItem item in snapshot)
            if ((item.Owner is not null && !ReferenceEquals(item.Owner, allowedOwner)) ||
                ReferenceEquals(item.Owner, allowedOwner) && allowedOwner is not null && !allowedOwner._rowsByItem.ContainsKey(item))
                throw new InvalidOperationException("A property item changed ownership while the grid items were being enumerated.");
        return snapshot;
    }

    private bool HasCurrentRows(UiElement content)
    {
        if (_partsReleased || IsDisposed || _panel.IsDisposed || !ReferenceEquals(_panel.Parent, this) ||
            InternalChildren.Count != 1 || !ReferenceEquals(InternalChildren[0], _panel) ||
            content.IsDisposed || !ReferenceEquals(content.Parent, _panel.Viewport) ||
            _items.Count != _rows.Count || _items.Count != _rowsByItem.Count ||
            content.InternalChildren.Count != _rows.Count) return false;
        for (int i = 0; i < _rows.Count; i++)
        {
            PropertyGridRow row = _rows[i];
            if (row.Container.IsDisposed || row.Container.IsDetaching || !ReferenceEquals(row.Container.Parent, content) ||
                !ReferenceEquals(content.InternalChildren[i], row.Container) || row.Container.InternalChildren.Count != 2 ||
                !ReferenceEquals(row.Container.InternalChildren[0], row.Name) || !ReferenceEquals(row.Container.InternalChildren[1], row.Editor) ||
                row.Editor.IsDisposed || !ReferenceEquals(row.Name.Target, row.Editor) ||
                !ReferenceEquals(_items[i], row.Item) || !ReferenceEquals(row.Item.Owner, this) ||
                !_rowsByItem.TryGetValue(row.Item, out PropertyGridRow? mapped) || !ReferenceEquals(mapped, row)) return false;
        }
        return true;
    }

    private void EnsureReplacementBaseline(ReplacementState baseline)
    {
        if (IsDisposed || _partsReleased || _revision != baseline.Revision || AttachmentVersion != baseline.Attachment ||
            ChildStructureRevision != baseline.GridStructureRevision || _panel.ChildStructureRevision != baseline.PanelStructureRevision ||
            baseline.Content.ChildStructureRevision != baseline.ContentStructureRevision || !ReferenceEquals(_items, baseline.Items) ||
            _rows.Count != baseline.Rows.Length || baseline.Content.InternalChildren.Count != baseline.ContentChildren.Length ||
            !HasCurrentRows(baseline.Content))
            throw new InvalidOperationException("The PropertyGrid changed while replacement items were being enumerated or staged.");
        for (int i = 0; i < baseline.Rows.Length; i++)
            if (!ReferenceEquals(_rows[i], baseline.Rows[i]) || !ReferenceEquals(baseline.Content.InternalChildren[i], baseline.ContentChildren[i]))
                throw new InvalidOperationException("The PropertyGrid changed while replacement items were being enumerated or staged.");
    }

    private void EnsureReplacementBaselineAfterStaging(ReplacementState baseline, List<PropertyGridRow> stagedRows)
    {
        if (IsDisposed || _partsReleased || _revision != baseline.Revision || AttachmentVersion != baseline.Attachment ||
            ChildStructureRevision != baseline.GridStructureRevision || _panel.ChildStructureRevision != baseline.PanelStructureRevision ||
            baseline.Content.ChildStructureRevision != unchecked(baseline.ContentStructureRevision + stagedRows.Count) ||
            !ReferenceEquals(_items, baseline.Items) || _rows.Count != baseline.Rows.Length ||
            baseline.Content.InternalChildren.Count != baseline.ContentChildren.Length + stagedRows.Count)
            throw new InvalidOperationException("The PropertyGrid changed while new rows were being attached.");
        for (int i = 0; i < baseline.Rows.Length; i++)
            if (!ReferenceEquals(_rows[i], baseline.Rows[i]) || !ReferenceEquals(baseline.Content.InternalChildren[i], baseline.ContentChildren[i]))
                throw new InvalidOperationException("The PropertyGrid changed while new rows were being attached.");
        for (int i = 0; i < stagedRows.Count; i++)
        {
            PropertyGridRow row = stagedRows[i];
            if (row.Container.IsDisposed || !ReferenceEquals(row.Container.Parent, baseline.Content) ||
                !ReferenceEquals(baseline.Content.InternalChildren[baseline.ContentChildren.Length + i], row.Container))
                throw new InvalidOperationException("A staged PropertyGrid row could not be attached.");
        }
    }

    private void ValidateReplacementOwnership(PropertyGridItem[] items)
    {
        foreach (PropertyGridItem item in items)
        {
            if (ReferenceEquals(item.Owner, this))
            {
                if (!_rowsByItem.ContainsKey(item)) throw new InvalidOperationException("A retained item is not owned by the current PropertyGrid rows.");
            }
            else if (item.Owner is not null) throw new InvalidOperationException("A property item can belong to only one grid.");
        }
    }

    private static void ValidateItemSnapshots(ItemSnapshot[] snapshots)
    {
        foreach (ItemSnapshot snapshot in snapshots)
            if (snapshot.Item.KeyCore != snapshot.Key || snapshot.Item.NameCore != snapshot.Name ||
                snapshot.Item.ValueCore != snapshot.Value || snapshot.Item.IsReadOnlyCore != snapshot.IsReadOnly)
                throw new InvalidOperationException("A replacement item changed while its rows were being staged.");
    }

    private static void RollBackStagedRows(List<PropertyGridRow> rows, UiElement content, List<Exception> errors)
    {
        foreach (PropertyGridRow row in rows)
        {
            if (!row.Editor.IsDisposed) row.Editor.TextChanged -= row.TextChanged;
            if (!row.Container.IsDisposed && ReferenceEquals(row.Container.Parent, content))
            {
                try { content.Remove(row.Container); }
                catch (Exception error) { errors.Add(error); }
            }
            if (!row.Container.IsDisposed && row.Container.Parent is null)
            {
                try { row.Container.Dispose(); }
                catch (Exception error) { errors.Add(error); }
            }
        }
    }

    private static void ThrowCollected(string message, List<Exception> errors) => throw new AggregateException(message, errors);

    private readonly record struct ItemSnapshot(PropertyGridItem Item, string Key, string Name, string Value, bool IsReadOnly);
    private readonly record struct ReplacementState(long Revision, long Attachment, long GridStructureRevision,
        long PanelStructureRevision, long ContentStructureRevision, UiNode[] ContentChildren,
        ReadOnlyCollection<PropertyGridItem> Items, PropertyGridRow[] Rows, UiElement Content);

    private void VerifyPublicAccess()
    {
        VerifyOwnerThread();
        if (IsDisposed || _partsReleased) throw new ObjectDisposedException(nameof(PropertyGrid));
    }

    private void ReleaseParts()
    {
        if (_partsReleased) return;
        _partsReleased = true;
        _valueChanged = null;
        foreach (PropertyGridRow row in _rows)
        {
            if (!row.Editor.IsDisposed) row.Editor.TextChanged -= row.TextChanged;
            row.Item.Release(this);
        }
        _rowsByItem.Clear();
        _rows.Clear();
    }

    protected override void DisposeCore()
    {
        ReleaseParts();
        base.DisposeCore();
    }

    private sealed record PropertyGridRow(PropertyGridItem Item, UiElement Container, Label Name, TextBox Editor,
        EventHandler TextChanged);

    private sealed class PropertyGridRowContainer(PropertyGrid owner, PropertyGridItem item) : UiElement
    {
        internal PropertyGrid Owner { get; } = owner;
        internal PropertyGridItem Item { get; } = item;
    }
}

/// <summary>A fixed string property displayed by a <see cref="PropertyGrid"/>.</summary>
public sealed class PropertyGridItem
{
    private readonly string _key;
    private readonly string _name;
    private string _value;
    private bool _isReadOnly;
    private PropertyGrid? _owner;

    public PropertyGridItem(string key, string name, string value, bool isReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(name);
        ValidateValue(value, nameof(value));
        _key = key;
        _name = name;
        _value = value;
        _isReadOnly = isReadOnly;
    }

    public string Key { get { VerifyAccess(); return _key; } }
    public string Name { get { VerifyAccess(); return _name; } }
    public string Value
    {
        get { VerifyAccess(); return _value; }
        set
        {
            ValidateValue(value, nameof(value));
            if (Owner is { } owner) owner.SetItemValue(this, value);
            else _value = value;
        }
    }
    public bool IsReadOnly
    {
        get { VerifyAccess(); return _isReadOnly; }
        set
        {
            if (Owner is { } owner) owner.SetItemReadOnly(this, value);
            else _isReadOnly = value;
        }
    }

    internal string KeyCore => _key;
    internal string NameCore => _name;
    internal string ValueCore => _value;
    internal bool IsReadOnlyCore => _isReadOnly;
    internal PropertyGrid? Owner => Volatile.Read(ref _owner);

    internal void Claim(PropertyGrid owner)
    {
        if (Interlocked.CompareExchange(ref _owner, owner, null) is not null)
            throw new InvalidOperationException("A property item can belong to only one grid.");
    }

    internal void SetValueCore(string value) => _value = value;
    internal void SetReadOnlyCore(bool value) => _isReadOnly = value;
    internal void Release(PropertyGrid owner)
    {
        Interlocked.CompareExchange(ref _owner, null, owner);
    }

    internal static void ValidateValue(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        for (int i = 0; i < value.Length; i++)
        {
            char character = value[i];
            if (char.IsHighSurrogate(character))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[++i]))
                    throw new ArgumentException("Value must contain well-formed UTF-16.", parameterName);
            }
            else if (char.IsLowSurrogate(character) || char.IsControl(character) || character is '\u2028' or '\u2029')
                throw new ArgumentException("Value must be single-line and contain well-formed UTF-16.", parameterName);
        }
    }

    private void VerifyAccess()
    {
        if (Owner is { } owner) owner.VerifyItemAccess(this);
    }
}

public sealed class PropertyGridValueChangedEventArgs(PropertyGridItem item, string oldValue, string newValue) : EventArgs
{
    public PropertyGridItem Item { get; } = item;
    public string OldValue { get; } = oldValue;
    public string NewValue { get; } = newValue;
}
