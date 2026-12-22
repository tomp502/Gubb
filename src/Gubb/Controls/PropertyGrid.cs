using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Threading;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Controls;

internal enum PropertyGridStylePart { None, Row, Name, Editor }
internal enum PropertyGridItemKind { Text, Boolean, Choice }

/// <summary>A list of string properties with editable values.</summary>
/// <remarks>The labels, editors, rows and scroll panel are owned implementation details. Do not mutate them through the inherited child tree.</remarks>
public partial class PropertyGrid : UiElement
{
    internal override string TestingControlKind => "PropertyGrid";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            return false;
        }
        if (!TryGetStylePart(element, out PropertyGridStylePart part, out PropertyGrid? owner) || !ReferenceEquals(owner, this)) return false;
        switch (part)
        {
            case PropertyGridStylePart.Row:
                contribution.Add(FrameworkStyleDefaults.PropertyGridRowHeight);
                contribution.Add(FrameworkStyleDefaults.PropertyGridRowMinHeight);
                contribution.AddProperty(FrameworkStyleDefaults.PropertyGridRowGap);
                break;
            case PropertyGridStylePart.Name:
                contribution.Add(FrameworkStyleDefaults.PropertyGridNameWidth);
                contribution.Add(FrameworkStyleDefaults.PropertyGridNameMinWidth);
                break;
            case PropertyGridStylePart.Editor:
                contribution.Add(FrameworkStyleDefaults.PropertyGridEditorHeight);
                contribution.Add(FrameworkStyleDefaults.PropertyGridEditorMinHeight);
                break;
        }
        return false;
    }

    /// <summary>Initialises a derived grid from the item data in a compiled control construction.</summary>
    /// <param name="construction">The construction supplied by the compiled-control factory.</param>
    protected PropertyGrid(Gubb.Compilation.CompiledControlConstruction construction)
        : this(construction.GetData<PropertyGridCompiledModel>().Items.Select(item =>
            new PropertyGridItem(item.Key, item.Name, item.Value, item.IsReadOnly))) { }

    internal override bool AllowsDescendantTextPointerAutoScroll(Control part) => part is not TextBox;
    private bool _hasExplicitViewportHeight;
    private readonly ScrollPanel _panel;

    internal override UiElement? GetLayoutChildHeightOwner(double? definiteContentHeight) =>
        !_hasExplicitViewportHeight && definiteContentHeight is double height &&
        double.IsFinite(height) && height >= 0 && HasIntactPanel()
            ? this
            : null;

    internal override double? GetAllocatedChildParentContentHeight(UiElement parent, UiElement child,
        double availableParentContentHeight)
    {
        VerifyOwnerThread();
        if (_hasExplicitViewportHeight || !HasIntactPanel()) return null;

        if (ReferenceEquals(parent, this) && ReferenceEquals(child, _panel)) return availableParentContentHeight;
        if (_panel.OwnsVerticalChildPair(parent, child)) return availableParentContentHeight;
        return null;
    }

    private bool HasIntactPanel() => !IsDisposed && !_panel.IsDisposed &&
        InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], _panel) &&
        ReferenceEquals(_panel.Parent, this) && _panel.HasExactVerticalComposition();

    private List<PropertyGridRow> _rows = [];
    private Dictionary<PropertyGridItem, PropertyGridRow> _rowsByItem = new(ReferenceEqualityComparer.Instance);
    private ReadOnlyCollection<PropertyGridItem> _items = Array.AsReadOnly(Array.Empty<PropertyGridItem>());
    private EventHandler<PropertyGridValueChangedEventArgs>? _valueChanged;
    private int _synchronising;
    private long _revision;
    private bool _partsReleased;
    private bool _replacingItems;

    /// <summary>Creates a grid containing the supplied property items.</summary>
    /// <param name="items">The initial items. The grid takes ownership of each item until its row is removed or the grid is disposed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The sequence contains a null item, the same item more than once, or duplicate keys.</exception>
    /// <exception cref="InvalidOperationException">An item already belongs to another grid.</exception>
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
        AddChild(_panel);

        foreach (PropertyGridItem item in snapshot)
        {
            PropertyGridRow row = CreateRow(item);
            _rows.Add(row);
            _rowsByItem.Add(item, row);
            _panel.Content.AddChild(row.Container);
        }
        var claimedItems = new List<PropertyGridItem>(snapshot.Length);
        try
        {
            foreach (PropertyGridItem item in snapshot)
            {
                item.Claim(this);
                claimedItems.Add(item);
                if (_rowsByItem[item].DraftBinding is { } binding) item.PublishDraftBinding(binding);
            }
        }
        catch (Exception error)
        {
            List<Exception>? cleanupErrors = null;
            foreach (PropertyGridItem item in claimedItems)
                item.Release(this);
            foreach (PropertyGridRow row in _rows)
            {
                try { UnhookEditor(row); }
                catch (Exception cleanupError) { (cleanupErrors ??= []).Add(cleanupError); }
                UiTextDraftBinding? draftBinding = row.DraftBinding;
                try { draftBinding?.Dispose(); }
                catch (Exception cleanupError) { (cleanupErrors ??= []).Add(cleanupError); }
                if (draftBinding is not null) row.Item.ClearDraftBinding(draftBinding);
                try { if (!row.Container.IsDisposed && row.Container.Parent is { } parent) parent.RemoveChild(row.Container); }
                catch (Exception cleanupError) { (cleanupErrors ??= []).Add(cleanupError); }
                try { if (!row.Container.IsDisposed) row.Container.Dispose(); }
                catch (Exception cleanupError) { (cleanupErrors ??= []).Add(cleanupError); }
            }
            if (cleanupErrors is { Count: > 0 })
            {
                cleanupErrors.Insert(0, error);
                throw new AggregateException("PropertyGrid creation and cleanup failed.", cleanupErrors);
            }
            throw;
        }
        RegisterBeforeDisposeCallback(ReleaseParts);
    }

    /// <summary>Gets the current items in display order as a read-only snapshot.</summary>
    /// <exception cref="ObjectDisposedException">The grid has been disposed.</exception>
    public IReadOnlyList<PropertyGridItem> Items
    {
        get { VerifyPublicAccess(); return _items; }
    }

    internal static bool TryGetStylePart(UiElement element, out PropertyGridStylePart part)
        => TryGetStylePart(element, out part, out _);

    internal static bool TryGetStylePart(UiElement element, out PropertyGridStylePart part, out PropertyGrid? owner)
    {
        PropertyGridRowContainer? container = element as PropertyGridRowContainer ?? element.Parent as PropertyGridRowContainer;
        owner = container?.Owner;
        if (owner is null || owner.IsDisposed || owner._partsReleased ||
            !owner._rowsByItem.TryGetValue(container!.Item, out PropertyGridRow? current) || !ReferenceEquals(current.Container, container))
        { part = PropertyGridStylePart.None; return false; }
        part = ReferenceEquals(element, container) ? PropertyGridStylePart.Row :
            ReferenceEquals(element, current.Name) ? PropertyGridStylePart.Name :
            ReferenceEquals(element, current.Editor) ? PropertyGridStylePart.Editor : PropertyGridStylePart.None;
        return part != PropertyGridStylePart.None;
    }

    /// <summary>Replaces the complete item list, retaining rows for item instances that remain in the list.</summary>
    /// <param name="items">The next ordered item list. Items already in this grid keep their row; new items must not belong to another grid.</param>
    /// <returns><see langword="true"/> when a different ordered item list was published; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The sequence contains a null item, a repeated item, or duplicate keys.</exception>
    /// <exception cref="InvalidOperationException">Replacement is already in progress, an item belongs to another grid, or the owned row structure is no longer valid.</exception>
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
            if (baseline.Items.SequenceEqual(snapshot, ReferenceEqualityComparer.Instance)) return false;

            var rowSnapshot = snapshot.Select(item => new ItemSnapshot(item, item.ValueCore, item.IsReadOnlyCore)).ToArray();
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
                try { content.AddChild(row.Container); }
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
            foreach (PropertyGridItem item in snapshot)
                if (nextMap[item].DraftBinding is { } binding) item.PublishDraftBinding(binding);
            unchecked { _revision++; }
            committed = true;

            foreach (PropertyGridRow row in removedRows)
            {
                try { UnhookEditor(row); }
                catch (Exception error) { (errors ??= []).Add(error); }
                UiTextDraftBinding? draftBinding = row.DraftBinding;
                try { draftBinding?.Dispose(); }
                catch (Exception error) { (errors ??= []).Add(error); }
                if (draftBinding is not null) row.Item.ClearDraftBinding(draftBinding);
                row.Item.Release(this);
            }

            foreach (PropertyGridRow row in removedRows)
            {
                try { content.RemoveChild(row.Container); }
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

    /// <summary>Selects a fixed viewport height in logical pixels.</summary>
    /// <remarks>A useful minimum is one 32-pixel row. The available width must fit the 120-pixel name column, its 4-pixel gap, the 14-pixel scrollbar and the editor.</remarks>
    /// <param name="height">The positive finite height assigned to the scroll viewport.</param>
    /// <exception cref="ArgumentOutOfRangeException">The height is not finite or is not positive.</exception>
    /// <exception cref="ObjectDisposedException">The grid has been disposed.</exception>
    public void SetAllocatedHeight(double height)
    {
        VerifyPublicAccess();
        if (!double.IsFinite(height) || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height), "The allocated height must be finite and positive.");
        bool wasAutomatic = !_hasExplicitViewportHeight;
        bool heightIsUnchanged = _panel.ViewportHeight == height;
        _hasExplicitViewportHeight = true;
        _panel.ViewportHeight = height;
        if (wasAutomatic && heightIsUnchanged) NotifyChanged(UiChangeKind.Layout);
    }

    /// <summary>Raised after an item's committed value changes through its editor or through the item API.</summary>
    /// <remarks>The event is not raised when the value remains unchanged. Read-only items can still be changed programmatically.</remarks>
    public event EventHandler<PropertyGridValueChangedEventArgs> ValueChanged
    {
        add { VerifyPublicAccess(); _valueChanged += value; }
        remove { VerifyOwnerThread(); _valueChanged -= value; }
    }

    /// <summary>Raises <see cref="ValueChanged"/> after a committed property value changes.</summary>
    /// <param name="args">The item and its previous and new values.</param>
    /// <remarks>Override this method to observe changes in a derived grid. Call the base implementation to deliver the event to registered handlers.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    protected virtual void OnValueChanged(PropertyGridValueChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _valueChanged?.Invoke(this, args);
    }

    internal void VerifyItemAccess(PropertyGridItem item)
    {
        _ = GetOwnedRow(item);
    }

    private PropertyGridRow GetOwnedRow(PropertyGridItem item)
    {
        VerifyPublicAccess();
        if (!ReferenceEquals(item.Owner, this) || !_rowsByItem.TryGetValue(item, out PropertyGridRow? row))
            throw new InvalidOperationException("The property item is not owned by this grid.");
        return row;
    }

    internal bool OwnsPart(UiElement element)
    {
        if (_partsReleased || IsDisposed) return false;
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, this)) return true;
        return false;
    }

    internal override UiElement? ResolvePublicHitOwner(Control hit) => OwnsPart(hit) ? this : null;

    internal override void CollectDisableDependencies(UiElement dependent,
        DisableRevisionDependencyContext context, Action<UiElement> add)
    {
        if (context != DisableRevisionDependencyContext.Direct || !OwnsPart(dependent)) return;
        for (UiNode? node = dependent; node is not null; node = node.Parent)
            if (node is PropertyGrid grid)
            {
                if (ReferenceEquals(grid, this)) add(this);
                break;
            }
    }

    internal void SetItemValue(PropertyGridItem item, string value)
    {
        PropertyGridRow row = GetOwnedRow(item);
        if (_replacingItems) throw new InvalidOperationException("PropertyGrid items cannot be edited while rows are being replaced.");
        PropertyGridItem.ValidateValueForKind(value, item.KindCore, item.ChoicesCore, nameof(value));
        if (string.Equals(item.ValueCore, value, StringComparison.Ordinal)) return;

        string oldValue = item.ValueCore;
        item.SetValueCore(value);
        unchecked { _revision++; }
        var args = new PropertyGridValueChangedEventArgs(item, oldValue, value);
        EventHandler<PropertyGridValueChangedEventArgs>? handlers = _valueChanged;
        if (row.DraftBinding is { } draft)
        {
            row.DraftSource!.NotifyValueChanged();
        }
        else
        {
            _synchronising++;
            try { SetEditorValue(row, value); }
            finally { _synchronising--; }
        }
        PublishValueChanged(handlers, args);
    }

    private bool TryHandleDraftKey(PropertyGridRowContainer container, TextBox editor, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super)
    {
        VerifyPublicAccess();
        if (!ReferenceEquals(container.Owner, this) || !AcceptsNativeDraftKey(key, shift, control, alt, super) ||
            !IsEnabled || editor.IsReadOnly || !editor.IsEnabled ||
            !TryGetRow(container, editor, out PropertyGridRow row) || row.DraftBinding is not { } binding)
            return false;
        if (repeat) return true;
        if (key == EditorKey.Enter) binding.TryCommit();
        else binding.Cancel();
        return true;
    }

    internal bool AcceptsNativeDraftKey(EditorKey key, bool shift, bool control, bool alt, bool super) =>
        !shift && !control && !alt && !super && key is (EditorKey.Enter or EditorKey.Escape);

    internal void SetItemReadOnly(PropertyGridItem item, bool value)
    {
        PropertyGridRow row = GetOwnedRow(item);
        if (_replacingItems) throw new InvalidOperationException("PropertyGrid items cannot be changed while rows are being replaced.");
        if (item.IsReadOnlyCore == value) return;
        UiTextDraftBinding? draftBinding = row.DraftBinding;
        item.SetReadOnlyCore(value);
        unchecked { _revision++; }
        if (row.Editor is TextBox textEditor) textEditor.IsReadOnly = value;
        else row.Editor.IsEnabled = IsEnabled && !value;
        if (value && ReferenceEquals(item.Owner, this) && _rowsByItem.TryGetValue(item, out PropertyGridRow? currentRow) &&
            currentRow is not null &&
            ReferenceEquals(currentRow, row) && ReferenceEquals(currentRow.DraftBinding, draftBinding))
            draftBinding?.Cancel();
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        long revision = unchecked(++_revision);
        foreach (PropertyGridRow row in _rows)
        {
            if (revision != _revision || IsDisposed || _partsReleased) return;
            if (!row.Editor.IsDisposed)
                row.Editor.IsEnabled = current &&
                    (row.Item.KindCore == PropertyGridItemKind.Text || !row.Item.IsReadOnlyCore);
        }
        base.OnEnabledChanged(previous, current);
    }

    private void OnEditorTextChanged(PropertyGridRow row, TextBox editor)
    {
        if (_synchronising != 0 || _replacingItems || IsDisposed || _partsReleased || editor.IsDisposed) return;
        if (OwnerThreadId is int ownerThread && ownerThread != Environment.CurrentManagedThreadId) return;
        if (!ReferenceEquals(row.Editor, editor) || row.Item.KindCore != PropertyGridItemKind.Text) return;
        OnEditorValueChanged(row, editor.Text);
    }

    private void OnCheckBoxChanged(PropertyGridRow row, CheckBox editor, CheckBoxCheckedChangedEventArgs args)
    {
        if (_synchronising != 0 || row.Item.KindCore != PropertyGridItemKind.Boolean || !ReferenceEquals(row.Editor, editor)) return;
        OnEditorValueChanged(row, args.IsChecked ? "true" : "false");
    }

    private void OnChoiceChanged(PropertyGridRow row, DropDownList editor, DropDownListSelectionChangedEventArgs args)
    {
        if (_synchronising != 0 || row.Item.KindCore != PropertyGridItemKind.Choice || !ReferenceEquals(row.Editor, editor) ||
            args.NewValue is not { } value) return;
        OnEditorValueChanged(row, value);
    }

    private void OnEditorValueChanged(PropertyGridRow row, string next)
    {
        if (_replacingItems || IsDisposed || _partsReleased || row.Item.IsReadOnlyCore || !IsEnabled ||
            row.Editor.IsDisposed || !row.Editor.IsEnabled ||
            (OwnerThreadId is int ownerThread && ownerThread != Environment.CurrentManagedThreadId) ||
            !_rowsByItem.TryGetValue(row.Item, out PropertyGridRow? current) || !ReferenceEquals(current, row) ||
            !ReferenceEquals(row.Editor.Parent, row.Container) || !ReferenceEquals(row.Item.Owner, this)) return;

        PropertyGridItem.ValidateValueForKind(next, row.Item.KindCore, row.Item.ChoicesCore, nameof(next));
        string old = row.Item.ValueCore;
        if (string.Equals(old, next, StringComparison.Ordinal)) return;
        row.Item.SetValueCore(next);
        unchecked { _revision++; }
        PublishValueChanged(_valueChanged, new PropertyGridValueChangedEventArgs(row.Item, old, next));
    }

    private void PublishValueChanged(EventHandler<PropertyGridValueChangedEventArgs>? handlers,
        PropertyGridValueChangedEventArgs args)
    {
        bool IsCurrentValue() => !IsDisposed && !_partsReleased && ReferenceEquals(args.Item.Owner, this) &&
            _rowsByItem.ContainsKey(args.Item) &&
            string.Equals(args.Item.ValueCore, args.NewValue, StringComparison.Ordinal);
        if (!IsCurrentValue()) return;
        void Deliver(PropertyGridValueChangedEventArgs eventArgs)
        {
            if (handlers is null) return;
            foreach (EventHandler<PropertyGridValueChangedEventArgs> handler in handlers.GetInvocationList())
            {
                if (!IsCurrentValue()) return;
                handler(this, eventArgs);
            }
        }
        DispatchEvent(args, OnValueChanged, () => Deliver(args));
    }

    private Control CreateEditor(PropertyGridItem item)
    {
        switch (item.KindCore)
        {
            case PropertyGridItemKind.Text:
                return new TextBox
                {
                    Text = item.ValueCore,
                    IsReadOnly = item.IsReadOnlyCore,
                    IsEnabled = IsEnabled
                };
            case PropertyGridItemKind.Boolean:
                return new CheckBox
                {
                    IsChecked = string.Equals(item.ValueCore, "true", StringComparison.Ordinal),
                    IsEnabled = IsEnabled && !item.IsReadOnlyCore
                };
            case PropertyGridItemKind.Choice:
            {
                DropDownOption[] options = item.ChoicesCore.Select(static value => new DropDownOption(value, value)).ToArray();
                return new DropDownList(options, FindChoiceIndex(item, item.ValueCore))
                    { IsEnabled = IsEnabled && !item.IsReadOnlyCore };
            }
            default:
                throw new InvalidOperationException("The PropertyGrid item kind is not supported.");
        }
    }

    private static int FindChoiceIndex(PropertyGridItem item, string value)
    {
        for (int i = 0; i < item.ChoicesCore.Count; i++)
            if (string.Equals(item.ChoicesCore[i], value, StringComparison.Ordinal)) return i;
        throw new InvalidOperationException("The PropertyGrid choice value is outside its immutable domain.");
    }

    private static void SetEditorValue(PropertyGridRow row, string value)
    {
        switch (row.Editor)
        {
            case TextBox textEditor:
                textEditor.Text = value;
                break;
            case CheckBox checkBox:
                checkBox.IsChecked = string.Equals(value, "true", StringComparison.Ordinal);
                break;
            case DropDownList dropDown:
                dropDown.SelectedIndex = FindChoiceIndex(row.Item, value);
                break;
        }
    }

    private static void UnhookEditor(PropertyGridRow row)
    {
        if (row.Editor.IsDisposed) return;
        switch (row.Editor)
        {
            case TextBox textEditor when row.TextChanged is { } textChanged:
                textEditor.OwnerTextChanged -= textChanged;
                row.TextChanged = null;
                break;
            case CheckBox checkBox when row.CheckedChanged is { } checkedChanged:
                checkBox.OwnerCheckedChanged -= checkedChanged;
                row.CheckedChanged = null;
                break;
            case DropDownList dropDown when row.SelectionChanged is { } selectionChanged:
                dropDown.OwnerSelectionChanged -= selectionChanged;
                row.SelectionChanged = null;
                break;
        }
    }

    private static bool EditorMatchesKind(PropertyGridRow row) =>
        row.Item.KindCore switch
        {
            PropertyGridItemKind.Text => row.Editor is TextBox,
            PropertyGridItemKind.Boolean => row.Editor is CheckBox,
            PropertyGridItemKind.Choice => row.Editor is DropDownList,
            _ => false
        };

    private PropertyGridRow CreateRow(PropertyGridItem item)
    {
        var container = new PropertyGridRowContainer(this, item) { Tag = "div" };
        PropertyGridRow? row = null;
        Control? editor = null;
        try
        {
            container.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
            container.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
            container.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Center);
            container.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            container.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));

            var label = new Label { Text = item.Name, IsTabStop = false };
            label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            label.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
            label.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);

            editor = CreateEditor(item);
            container.AddChild(label);
            container.AddChild(editor);
            label.Target = editor;

            if (editor is TextBox)
                editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            editor.LocalStyle.Set(LayoutProperties.FlexGrow, 1d);
            editor.LocalStyle.Set(LayoutProperties.FlexShrink, 1d);
            editor.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Pixels(0));
            editor.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
            PrepareTestingEditor(editor);

            PropertyGridRow activeRow = new(item, container, label, editor);
            row = activeRow;
            switch (editor)
            {
                case TextBox textEditor when item.DraftPolicyCore is { } policy:
                    PropertyGridDraftSource draftSource = new(this, item);
                    activeRow.DraftSource = draftSource;
                    activeRow.DraftBinding = UiBinding.BindDraftText(textEditor, draftSource, nameof(PropertyGridDraftSource.Value),
                        static source => source.Value, static (source, value) => source.Value = value, policy);
                    break;
                case TextBox plainTextEditor:
                    EventHandler textChanged = (_, _) => OnEditorTextChanged(activeRow, plainTextEditor);
                    activeRow.TextChanged = textChanged;
                    plainTextEditor.OwnerTextChanged += textChanged;
                    break;
                case CheckBox checkBox:
                    EventHandler<CheckBoxCheckedChangedEventArgs> checkedChanged = (_, args) => OnCheckBoxChanged(activeRow, checkBox, args);
                    activeRow.CheckedChanged = checkedChanged;
                    checkBox.OwnerCheckedChanged += checkedChanged;
                    break;
                case DropDownList dropDown:
                    EventHandler<DropDownListSelectionChangedEventArgs> selectionChanged = (_, args) => OnChoiceChanged(activeRow, dropDown, args);
                    activeRow.SelectionChanged = selectionChanged;
                    dropDown.OwnerSelectionChanged += selectionChanged;
                    break;
            }
            return activeRow;
        }
        catch (Exception error)
        {
            List<Exception>? cleanupErrors = null;
            if (row is not null)
            {
                try { UnhookEditor(row); }
                catch (Exception cleanupError) { (cleanupErrors ??= []).Add(cleanupError); }
                try { row.DraftBinding?.Dispose(); }
                catch (Exception cleanupError) { (cleanupErrors ??= []).Add(cleanupError); }
            }
            try { if (!container.IsDisposed) container.Dispose(); }
            catch (Exception cleanupError) { (cleanupErrors ??= []).Add(cleanupError); }
            if (editor is { IsDisposed: false })
            {
                try { editor.Dispose(); }
                catch (Exception cleanupError) { (cleanupErrors ??= []).Add(cleanupError); }
            }
            if (cleanupErrors is { Count: > 0 })
            {
                cleanupErrors.Insert(0, error);
                throw new AggregateException("PropertyGrid row creation and cleanup failed.", cleanupErrors);
            }
            throw;
        }
    }

    private bool TryGetRow(PropertyGridRowContainer container, TextBox editor, out PropertyGridRow row)
    {
        if (ReferenceEquals(container.Owner, this) && ReferenceEquals(editor.Parent, container) &&
            _rowsByItem.TryGetValue(container.Item, out PropertyGridRow? current) &&
            current.Item.KindCore == PropertyGridItemKind.Text && ReferenceEquals(current.Container, container) &&
            ReferenceEquals(current.Editor, editor))
        { row = current; return true; }
        row = null!;
        return false;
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
                row.Editor.IsDisposed || !EditorMatchesKind(row) || !ReferenceEquals(row.Name.Target, row.Editor) ||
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
            if (snapshot.Item.ValueCore != snapshot.Value || snapshot.Item.IsReadOnlyCore != snapshot.IsReadOnly)
                throw new InvalidOperationException("A replacement item changed while its rows were being staged.");
    }

    private static void RollBackStagedRows(List<PropertyGridRow> rows, UiElement content, List<Exception> errors)
    {
        foreach (PropertyGridRow row in rows)
        {
            try { UnhookEditor(row); }
            catch (Exception error) { errors.Add(error); }
            UiTextDraftBinding? draftBinding = row.DraftBinding;
            try { draftBinding?.Dispose(); }
            catch (Exception error) { errors.Add(error); }
            if (draftBinding is not null) row.Item.ClearDraftBinding(draftBinding);
            if (!row.Container.IsDisposed && ReferenceEquals(row.Container.Parent, content))
            {
                try { content.RemoveChild(row.Container); }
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

    private readonly record struct ItemSnapshot(PropertyGridItem Item, string Value, bool IsReadOnly);
    private readonly record struct ReplacementState(long Revision, long Attachment, long GridStructureRevision,
        long PanelStructureRevision, long ContentStructureRevision, UiNode[] ContentChildren,
        ReadOnlyCollection<PropertyGridItem> Items, PropertyGridRow[] Rows, UiElement Content);

    private void VerifyPublicAccess()
    {
        VerifyOwnerThread();
        if (_partsReleased) throw new ObjectDisposedException(nameof(PropertyGrid));
    }

    private void ReleaseParts()
    {
        _partsReleased = true;
        _valueChanged = null;
        List<Exception>? errors = null;
        foreach (PropertyGridRow row in _rows)
        {
            try { UnhookEditor(row); }
            catch (Exception error) { (errors ??= []).Add(error); }
            UiTextDraftBinding? draftBinding = row.DraftBinding;
            try { draftBinding?.Dispose(); }
            catch (Exception error) { (errors ??= []).Add(error); }
            if (draftBinding is not null) row.Item.ClearDraftBinding(draftBinding);
            row.Item.Release(this);
        }
        _rowsByItem.Clear();
        _rows.Clear();
        if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("PropertyGrid row cleanup failed.", errors);
    }

    private sealed class PropertyGridRow(PropertyGridItem item, UiElement container, Label name, Control editor)
    {
        internal PropertyGridItem Item { get; } = item;
        internal UiElement Container { get; } = container;
        internal Label Name { get; } = name;
        internal Control Editor { get; } = editor;
        internal EventHandler? TextChanged { get; set; }
        internal EventHandler<CheckBoxCheckedChangedEventArgs>? CheckedChanged { get; set; }
        internal EventHandler<DropDownListSelectionChangedEventArgs>? SelectionChanged { get; set; }
        internal PropertyGridDraftSource? DraftSource { get; set; }
        internal UiTextDraftBinding? DraftBinding { get; set; }
    }

    private sealed class PropertyGridDraftSource(PropertyGrid owner, PropertyGridItem item) : INotifyPropertyChanged
    {
        private readonly PropertyGrid _owner = owner;
        private readonly PropertyGridItem _item = item;

        public string Value
        {
            get => _item.ValueCore;
            set => _owner.SetItemValue(_item, value);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        internal void NotifyValueChanged() => PropertyChanged?.Invoke(this,
            new PropertyChangedEventArgs(nameof(Value)));
    }

    private sealed class PropertyGridRowContainer(PropertyGrid owner, PropertyGridItem item) : UiElement
    {
        internal PropertyGrid Owner { get; } = owner;
        internal PropertyGridItem Item { get; } = item;

        internal override bool HandlePriorityCommandKey(Control focusedPart, EditorKey key, bool repeat,
            bool shift, bool control, bool alt, bool super) => focusedPart is TextBox editor &&
            ReferenceEquals(NearestPropertyGrid(), Owner) && ReferenceEquals(editor.Parent, this) &&
            Owner.TryHandleDraftKey(this, editor, key, repeat, shift, control, alt, super);

        private PropertyGrid? NearestPropertyGrid()
        {
            for (UiNode? current = Parent; current is not null; current = current.Parent)
                if (current is PropertyGrid grid) return grid;
            return null;
        }
    }
}

/// <summary>A property with a string value displayed by a <see cref="PropertyGrid"/>.</summary>
public sealed class PropertyGridItem
{
    private readonly string _key;
    private readonly string _name;
    private string _value;
    private bool _isReadOnly;
    private readonly UiTextDraftPolicy? _draftPolicy;
    private readonly PropertyGridItemKind _kind;
    private readonly ReadOnlyCollection<string>? _choices;
    private UiTextDraftBinding? _draftBinding;
    private PropertyGrid? _owner;

    /// <summary>Creates a text property with the supplied key, display name and initial value.</summary>
    /// <param name="key">The key used to identify the row; keys must be unique within a grid.</param>
    /// <param name="name">The text shown beside the value editor.</param>
    /// <param name="value">The initial single-line value.</param>
    /// <param name="isReadOnly"><see langword="true"/> prevents the user from editing the value through the grid; code can still assign <see cref="Value"/>.</param>
    /// <param name="draftPolicy">Optional policy for staging text edits before they are committed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> or <paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is malformed UTF-16 or contains a line break or control character.</exception>
    /// <remarks>Setting <see cref="Value"/> in code is allowed even when <paramref name="isReadOnly"/> is true.</remarks>
    public PropertyGridItem(string key, string name, string value, bool isReadOnly = false,
        UiTextDraftPolicy? draftPolicy = null)
        : this(key, name, value, isReadOnly, draftPolicy, PropertyGridItemKind.Text, null)
    {
    }

    private PropertyGridItem(string key, string name, string value, bool isReadOnly,
        UiTextDraftPolicy? draftPolicy, PropertyGridItemKind kind, ReadOnlyCollection<string>? choices)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(name);
        ValidateValueForKind(value, kind, choices, nameof(value));
        _key = key;
        _name = name;
        _value = value;
        _isReadOnly = isReadOnly;
        _draftPolicy = draftPolicy;
        _kind = kind;
        _choices = choices;
    }

    /// <summary>Creates a PropertyGrid item whose value is the canonical string "true" or "false".</summary>
    /// <param name="key">The key used to identify the row; keys must be unique within a grid.</param>
    /// <param name="name">The text shown beside the value editor.</param>
    /// <param name="value">The initial value, exactly <c>"true"</c> or <c>"false"</c>.</param>
    /// <param name="isReadOnly"><see langword="true"/> prevents the user from changing the value through the grid; code can still assign <see cref="Value"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> or <paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is not a valid canonical Boolean string.</exception>
    public static PropertyGridItem Boolean(string key, string name, string value, bool isReadOnly = false) =>
        new(key, name, value, isReadOnly, null, PropertyGridItemKind.Boolean, null);

    /// <summary>Creates a PropertyGrid item limited to the supplied exact string values.</summary>
    /// <param name="key">The key used to identify the row; keys must be unique within a grid.</param>
    /// <param name="name">The text shown beside the value editor.</param>
    /// <param name="value">The initial value; it must exactly match one entry in <paramref name="choices"/>.</param>
    /// <param name="choices">The non-empty set of distinct, single-line values offered by the editor.</param>
    /// <param name="isReadOnly"><see langword="true"/> prevents the user from changing the value through the grid; code can still assign <see cref="Value"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="choices"/>, <paramref name="key"/>, <paramref name="name"/>, or <paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The choices are empty, contain null, duplicate or invalid values, or do not contain <paramref name="value"/>.</exception>
    public static PropertyGridItem Choice(string key, string name, string value, IEnumerable<string> choices,
        bool isReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(choices);
        var copy = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? choice in choices)
        {
            if (choice is null) throw new ArgumentException("Choices cannot contain null.", nameof(choices));
            ValidateValue(choice, nameof(choices));
            if (!seen.Add(choice)) throw new ArgumentException("Choices cannot contain duplicate values.", nameof(choices));
            copy.Add(choice);
        }
        if (copy.Count == 0) throw new ArgumentException("At least one choice is required.", nameof(choices));
        return new PropertyGridItem(key, name, value, isReadOnly, null, PropertyGridItemKind.Choice,
            Array.AsReadOnly(copy.ToArray()));
    }

    /// <summary>Gets the key used to identify this item within its grid.</summary>
    /// <remarks>When the item belongs to a grid, read it on that grid's owner thread.</remarks>
    public string Key { get { VerifyAccess(); return _key; } }

    /// <summary>Gets the display name shown beside this item's editor.</summary>
    /// <remarks>When the item belongs to a grid, read it on that grid's owner thread.</remarks>
    public string Name { get { VerifyAccess(); return _name; } }

    /// <summary>Gets or sets the current committed string value.</summary>
    /// <remarks>Values are single-line, well-formed UTF-16. Boolean and choice items further restrict the accepted strings. A changed value in an owned grid raises <see cref="PropertyGrid.ValueChanged"/>. When the item belongs to a grid, access it on that grid's owner thread.</remarks>
    /// <exception cref="ArgumentNullException">The assigned value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The value is malformed, contains a control character, or does not meet this item's Boolean or choice constraint.</exception>
    /// <exception cref="InvalidOperationException">The owning grid is replacing its item list.</exception>
    public string Value
    {
        get { VerifyAccess(); return _value; }
        set
        {
            if (Owner is { } owner) owner.SetItemValue(this, value);
            else
            {
                ValidateValueForKind(value, _kind, _choices, nameof(value));
                _value = value;
            }
        }
    }
    /// <summary>Gets or sets whether the grid prevents the user from changing this item's value.</summary>
    /// <remarks>This does not prevent an application from assigning <see cref="Value"/>. When the item belongs to a grid, access it on that grid's owner thread.</remarks>
    public bool IsReadOnly
    {
        get { VerifyAccess(); return _isReadOnly; }
        set
        {
            if (Owner is { } owner) owner.SetItemReadOnly(this, value);
            else _isReadOnly = value;
        }
    }

    /// <summary>Gets the staged binding for this item, when its row is retained by a grid.</summary>
    /// <remarks>The owning <see cref="PropertyGrid"/> disposes this token with the row. Applications may inspect its state and call validation, commit or cancel operations; they must not dispose it.</remarks>
    public UiTextDraftBinding? DraftBinding { get { VerifyAccess(); return _draftBinding; } }

    internal string KeyCore => _key;
    internal string NameCore => _name;
    internal string ValueCore => _value;
    internal bool IsReadOnlyCore => _isReadOnly;
    internal PropertyGridItemKind KindCore => _kind;
    internal IReadOnlyList<string> ChoicesCore => (IReadOnlyList<string>?)_choices ?? Array.Empty<string>();
    internal UiTextDraftPolicy? DraftPolicyCore => _draftPolicy;
    internal PropertyGrid? Owner => Volatile.Read(ref _owner);

    internal void Claim(PropertyGrid owner)
    {
        if (Interlocked.CompareExchange(ref _owner, owner, null) is not null)
            throw new InvalidOperationException("A property item can belong to only one grid.");
    }

    internal void SetValueCore(string value) => _value = value;
    internal void SetReadOnlyCore(bool value) => _isReadOnly = value;
    internal void PublishDraftBinding(UiTextDraftBinding binding) => _draftBinding = binding;
    internal void ClearDraftBinding(UiTextDraftBinding binding) => Interlocked.CompareExchange(ref _draftBinding, null, binding);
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

    internal static void ValidateValueForKind(string value, PropertyGridItemKind kind,
        IReadOnlyList<string>? choices, string parameterName)
    {
        ValidateValue(value, parameterName);
        switch (kind)
        {
            case PropertyGridItemKind.Text:
                return;
            case PropertyGridItemKind.Boolean when value is "true" or "false":
                return;
            case PropertyGridItemKind.Boolean:
                throw new ArgumentException("A Boolean property value must be the canonical string 'true' or 'false'.", parameterName);
            case PropertyGridItemKind.Choice when choices is not null && choices.Contains(value, StringComparer.Ordinal):
                return;
            case PropertyGridItemKind.Choice:
                throw new ArgumentException("A choice property value must exactly match one of its supplied choices.", parameterName);
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    private void VerifyAccess()
    {
        if (Owner is { } owner) owner.VerifyItemAccess(this);
    }
}

/// <summary>Identifies the property item and values for one committed change.</summary>
/// <param name="item">The item whose value changed.</param>
/// <param name="oldValue">The value before the change.</param>
/// <param name="newValue">The committed value after the change.</param>
public sealed class PropertyGridValueChangedEventArgs(PropertyGridItem item, string oldValue, string newValue) : EventArgs
{
    /// <summary>Gets the item whose value changed.</summary>
    public PropertyGridItem Item { get; } = item;

    /// <summary>Gets the value before the change.</summary>
    public string OldValue { get; } = oldValue;

    /// <summary>Gets the committed value after the change.</summary>
    public string NewValue { get; } = newValue;
}
