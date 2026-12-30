using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Compilation;
using Gubb.Styling;
using Gubb.Ui;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Gubb.Assets;

namespace Gubb.Controls;

/// <summary>Controls how many items a <see cref="ListBox"/> can select.</summary>
public enum ListBoxSelectionMode
{
    /// <summary>At most one item is selected.</summary>
    Single,
    /// <summary>Pointer and keyboard gestures can select multiple items.</summary>
    Extended
}

internal enum ListBoxRowDecorationKind { File, Folder }

// The DesignerFileIcons host supplies these as explicit icon content when no
// platform file icon is available. Ordinary ListBox row defaults come from CSS.
internal static class ListBoxRowDecorationImages
{
    internal static IconImage Get(ListBoxRowDecorationKind kind) => kind switch
    {
        ListBoxRowDecorationKind.File => FrameworkStyleDefaults.ListBoxFileImage.Value.Value ?? throw new InvalidOperationException("The compiled ListBox file artwork is missing."),
        ListBoxRowDecorationKind.Folder => FrameworkStyleDefaults.ListBoxFolderImage.Value.Value ?? throw new InvalidOperationException("The compiled ListBox folder artwork is missing."),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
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

/// <summary>A flat retained list of <see cref="ListItem"/> values with single or extended selection.</summary>
/// <remarks>All members are accessed on the UI thread that owns this element. The list attaches its items to drawn rows while they are inserted; item objects remain caller-owned and are detached by removal, clearing or list disposal. Item and selection accessors return read-only snapshots. An empty list displays an empty-list row.</remarks>
public partial class ListBox : UiElement
{
    internal sealed class DecoratedRowButton(ListItem item) : Button(item.RawText)
    {
        internal const string FileChooserRowClassName = "gubb-file-chooser-row";
        internal ListItem Item { get; } = item;
        internal DecodedRasterImage? RowImage { get; private set; }
        internal ListBoxRowDecorationKind? Decoration { get; private set; }

        internal void SetDecoration(DecodedRasterImage? image, ListBoxRowDecorationKind kind)
        {
            VerifyOwnerThread();
            bool firstDecoration = Decoration is null;
            bool kindChanged = Decoration != kind;
            if (ReferenceEquals(RowImage, image) && Decoration == kind) return;
            RowImage = image;
            Decoration = kind;
            NotifyChanged(firstDecoration || kindChanged ? UiChangeKind.Style | UiChangeKind.Layout : UiChangeKind.Paint);
        }

        internal override bool AddFrameworkStyleContribution(UiElement element,
            StyleResolver.FrameworkStyleContribution contribution)
        {
            bool handled = base.AddFrameworkStyleContribution(element, contribution);
            if (!ReferenceEquals(element, this) || Decoration is not { } kind) return handled;

            contribution.Discover(StyleProperties.ListBoxFileImage);
            contribution.Discover(StyleProperties.ListBoxFolderImage);
            contribution.Discover(StyleProperties.ListBoxRowIconLeading);
            contribution.Discover(StyleProperties.ListBoxRowIconSize);
            contribution.Discover(StyleProperties.ListBoxRowTextOffset);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowIconLeading);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowIconSize);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowTextOffset);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowTextAlignment);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowAppearance);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowBorderRadius);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowDecorationPaddingTop);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowDecorationPaddingBottom);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowDecorationMarginTop);
            contribution.Add(FrameworkStyleDefaults.ListBoxRowDecorationMarginBottom);
            contribution.Add(kind == ListBoxRowDecorationKind.File
                ? FrameworkStyleDefaults.ListBoxFileImage : FrameworkStyleDefaults.ListBoxFolderImage);
            return handled;
        }

        internal override bool HasFrameworkSelectorClass(string className)
        {
            VerifyOwnerThread();
            return className == FileChooserRowClassName && Decoration is not null || base.HasFrameworkSelectorClass(className);
        }

        internal override RgbaColor? CaptureFocusOutlineFarEdge()
        {
            if (Decoration is null || Effective(StyleProperties.Appearance) != ControlAppearance.None ||
                Effective(StyleProperties.Outline) is not { Width: > 0 } || Effective(StyleProperties.OutlineOffset) >= 0 ||
                !TryGetEffectiveStyle(StyleProperties.FileChooserRowFarEdgeColor, out EffectiveStyle<RgbColor?> farEdge) ||
                farEdge.Value is not { } colour ||
                DrawingStyleCapture.IsAuthored(this, StyleProperties.Outline) &&
                !DrawingStyleCapture.IsAuthored(this, StyleProperties.FileChooserRowFarEdgeColor)) return null;
            return new RgbaColor(colour.R, colour.G, colour.B, byte.MaxValue);

            T Effective<T>(StyleProperty<T> property) =>
                TryGetEffectiveStyle(property, out EffectiveStyle<T> value) ? value.Value : property.InitialValue;
        }

        internal override ButtonLeadingArtwork? GetLeadingArtwork(RgbaColor? foreground)
        {
            if (Decoration is not { } kind) return null;
            StyleProperty<IconImage?> imageProperty = kind == ListBoxRowDecorationKind.File
                ? StyleProperties.ListBoxFileImage : StyleProperties.ListBoxFolderImage;
            CapturedIcon? fallback = foreground is { } colour &&
                TryGetEffectiveStyle(imageProperty, out EffectiveStyle<IconImage?> imageStyle) && imageStyle.Value is { } image
                    ? image.Capture(colour) : null;
            return new ButtonLeadingArtwork(RowImage, fallback,
                Effective(StyleProperties.ListBoxRowIconLeading, FrameworkStyleDefaults.ListBoxRowIconLeading.Value.Value),
                Effective(StyleProperties.ListBoxRowIconSize, FrameworkStyleDefaults.ListBoxRowIconSize.Value.Value),
                Effective(StyleProperties.ListBoxRowTextOffset, FrameworkStyleDefaults.ListBoxRowTextOffset.Value.Value));

            double Effective(StyleProperty<double> property, double fallbackValue) =>
                TryGetEffectiveStyle(property, out EffectiveStyle<double> value) ? value.Value : fallbackValue;
        }

        internal override void ReleaseOwnedResources()
        {
            try { base.ReleaseOwnedResources(); }
            finally
            {
                RowImage = null;
                Decoration = null;
            }
        }
    }

    private sealed class TemplateRowButton(ListItem item, UiInstance content, IReadOnlyList<Label> textLabels, IReadOnlyList<string> textLabelIds) : Button(string.Empty)
    {
        internal ListItem Item { get; } = item;
        internal UiInstance Content { get; } = content;
        internal IReadOnlyList<Label> TextLabels { get; } = textLabels;
        private IReadOnlyList<string> TextLabelIds { get; } = textLabelIds;
        internal override bool SuppressCaptionDrawing => true;

        internal override UiElement? PassiveInputOwner => this;

        internal override LogicalBounds? GetOwnedLayoutChildClip(LogicalBounds contentBounds)
        {
            double checkSlot = CheckState.HasValue ? CheckMarkerGeometry.SlotWidth(contentBounds.Width) : 0;
            var contentArea = new LogicalBounds(contentBounds.X + checkSlot, contentBounds.Y,
                Math.Max(0, contentBounds.Width - checkSlot), contentBounds.Height);
            return contentArea;
        }

        internal override bool TryGetIntrinsicContentWidths(
            Func<UiElement, (double Min, double Max)> measureChild, out (double Min, double Max) widths)
        {
            widths = measureChild(Content);
            if (CheckState.HasValue)
                widths = (widths.Min + 24, widths.Max + 24);
            return true;
        }

        internal override bool TryArrangeLayoutChildren(double contentWidth, double? definiteContentHeight,
            BlockLayout.OwnedChildBuilder children, out double naturalHeight)
        {
            double checkSlot = CheckState.HasValue ? CheckMarkerGeometry.SlotWidth(contentWidth) : 0;
            double availableWidth = Math.Max(0, contentWidth - checkSlot);
            (double childWidth, _) = children.ResolveCappedContentWidth(Content, availableWidth);
            BlockLayout.OwnedChildCandidate candidate = children.BuildNaturalHeight(Content, childWidth);
            naturalHeight = Math.Max(candidate.OuterHeight, CheckState.HasValue ? 24 : 0);
            children.Append(candidate, checkSlot + candidate.MarginLeft, candidate.MarginTop);
            return true;
        }

        internal override void ValidateLayoutContent()
        {
            VerifyOwnerThread();
            if (InternalChildren.Count != 1 || !ReferenceEquals(InternalChildren[0], Content) ||
                Content.IsDisposed || Content.IsDetaching || !ReferenceEquals(Content.Parent, this))
                throw new InvalidOperationException("A templated ListBox row must own exactly one live content instance.");
            foreach (UiElement element in UiNode.EnumerateAllElements(Content))
            {
                if (element is Label { Target: not null })
                    throw new NotSupportedException("Templated ListBox labels cannot be associated with input targets.");
                if (element is Control control && control.IsTabStop && control.IsTabTraversalCandidate ||
                    element is Control and not (Label or Image))
                    throw new NotSupportedException("Templated ListBox content cannot contain interactive controls.");
                if (element is ScrollViewport ||
                    element.LocalStyle.TryGet(LayoutProperties.OverflowX, out OverflowMode localOverflowX) &&
                    localOverflowX == OverflowMode.Auto ||
                    element.LocalStyle.TryGet(LayoutProperties.OverflowY, out OverflowMode localOverflowY) &&
                    localOverflowY == OverflowMode.Auto)
                    throw new NotSupportedException("Templated ListBox content cannot contain scrolling descendants.");
                if (element.TryGetEffectiveStyle(LayoutProperties.OverflowX, out EffectiveStyle<OverflowMode> overflowX) &&
                    overflowX.Value == OverflowMode.Auto ||
                    element.TryGetEffectiveStyle(LayoutProperties.OverflowY, out EffectiveStyle<OverflowMode> overflowY) &&
                    overflowY.Value == OverflowMode.Auto)
                    throw new NotSupportedException("Templated ListBox content cannot contain scrolling descendants.");
            }
            if (TextLabels.Count != TextLabelIds.Count)
                throw new InvalidOperationException("A templated ListBox primary label mapping changed.");
            for (int index = 0; index < TextLabels.Count; index++)
            {
                Label label = TextLabels[index];
                string labelId = TextLabelIds[index];
                if (label.IsDisposed || label.Target is not null || label.Id != labelId ||
                    !ReferenceEquals(label, Content.Find<Label>(labelId)))
                    throw new InvalidOperationException("A templated ListBox primary label must remain a live, unassociated label in its instance.");
            }
        }

        internal override void ValidateAdmittedLayout() => ValidateLayoutContent();

        internal bool HasValidPassiveContent()
        {
            try
            {
                ValidateLayoutContent();
                return true;
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException)
            {
                return false;
            }
        }

        internal void UpdateText(string value, Func<bool>? isCurrent = null)
        {
            VerifyOwnerThread();
            SetSemanticNameOverride(value);
            UiElement? originalParent = Parent;
            for (int index = 0; index < TextLabels.Count; index++)
            {
                if (IsDisposed || !ReferenceEquals(Parent, originalParent) || !ReferenceEquals(Content.Parent, this) ||
                    isCurrent is not null && !isCurrent()) return;
                Label label = TextLabels[index];
                if (!ReferenceEquals(Content.Find<Label>(TextLabelIds[index]), label)) return;
                if (!StringComparer.Ordinal.Equals(label.Text, value)) label.Text = value;
            }
        }

        internal override void ReleaseOwnedResources()
        {
            try { base.ReleaseOwnedResources(); }
            finally
            {
                if (!Content.IsDisposed && Content.Parent is null && !Content.OwnerThreadId.HasValue)
                    Content.Dispose();
            }
        }
    }

    internal override string TestingControlKind => "ListBox";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this)) contribution.DiscoverLayoutProperties();
        if (!element.IsDisposed && ReferenceEquals(element.Parent, this) && ReferenceEquals(element, _viewport))
        {
            contribution.Add(FrameworkStyleDefaults.ListBoxViewportWidth);
            contribution.Add(FrameworkStyleDefaults.ListBoxViewportHeight);
            contribution.Add(FrameworkStyleDefaults.ListBoxViewportOverflowX);
            contribution.Add(FrameworkStyleDefaults.ListBoxViewportOverflowY);
            contribution.Add(FrameworkStyleDefaults.ListBoxViewportPaddingTop);
            contribution.Add(FrameworkStyleDefaults.ListBoxViewportPaddingRight);
            contribution.Add(FrameworkStyleDefaults.ListBoxViewportPaddingBottom);
            contribution.Add(FrameworkStyleDefaults.ListBoxViewportPaddingLeft);
        }
        if (element is Button button && TryGetOwnedButtonFrameworkStateDefaults(button, out FrameworkStateDefaults defaults))
        {
            contribution.AddState(defaults);
            return true;
        }
        return false;
    }

    internal override bool AllowsDescendantScrollBarKeyboardFocus => false;

    internal override bool TryCollectScrollBarDisableDependencies(ScrollBar bar, Action<UiElement> add)
    {
        add(this);
        return true;
    }
    internal override bool TryGetScrollInputEnabled(UiElement scrollPart, ControlCoordinator coordinator, out bool enabled)
    {
        bool owns = ReferenceEquals(scrollPart, this) || ReferenceEquals(scrollPart, _viewport) ||
            scrollPart is ScrollBar bar && ReferenceEquals(bar.Viewport, _viewport);
        enabled = owns && coordinator.IsScrollOwnerEnabled(this);
        return owns;
    }
    internal sealed record PointerCapture(long PressIdentity, bool Pointer, Button Row, ListItem Item, long Revision, long OwnerAttachment,
        long RowAttachment, ListItem[] Selection, ListItem? Anchor, double PressX, double PressY,
        bool CheckBoxes, bool Checked, bool Shift, bool Control, bool Unmodified, bool Dragged, bool ToggleIntent);
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    private readonly List<ListItem> _items = [];
    private readonly UiElement _content = new();
    private readonly ScrollViewport _viewport = new();
    private readonly Button _emptyRow = new("Empty list");
    private ScrollBar? _composedVerticalScrollBar;
    private readonly Dictionary<ListItem, Button> _rows = new(ReferenceEqualityComparer.Instance);
    private Func<ListItem, UiInstance>? _itemTemplate;
    private string? _itemTemplateTextLabelId;
    private CompiledUiTemplate? _authoredTemplate;
    private string? _authoredTemplateKey;
    private string? _authoredPrimaryField;
    private bool _creatingTemplateRow;
    private ListItem[] _selectedItems = [];
    private ListItem? _selectedItem => _selectedItems.Length == 0 ? null : _selectedItems[0];
    private ListBoxSelectionMode _selectionMode;
    private ListItem? _selectionAnchor;
    private bool _hasLogicalFocus;
    private ListItem? _logicalFocusedItem;
    private Button? _logicalFocusedControl;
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
    private PointerCapture? _pointerCapture;
    private long _pointerPressIdentity;
    private object? _collectionBinding;
    private long _revision;
    private ActiveSnapshotStage? _activeSnapshotStage;
    private string _typeAheadPrefix = string.Empty;
    private long _typeAheadAt;
    private long _typeAheadAttachment;
    private TypeAheadEligibilitySnapshot? _typeAheadEligibility;
    private bool _revealRequested;
    private long _revealGeneration;
    private EventHandler<ListBoxSelectionChangedEventArgs>? _selectionChanged;
    internal event EventHandler<ListBoxSelectionChangedEventArgs>? OwnerSelectionChanged;
    private EventHandler<ListItemCheckedChangedEventArgs>? _itemCheckedChanged;
    private bool _focusIntentPending;
    private ListItem? _focusIntentItem;
    private long _focusIntentGeneration;
    private long _focusIntentAttachment;
    private long _focusIntentKeyboardRevision;
    private bool _focusIntentRequiresListFocus;
    private FocusIntentKind _focusIntentKind;
    private Func<bool>? _focusIntentAuthority;
    private ControlCoordinator? _inputCoordinator;
    private long _inputCoordinatorAttachment;

    internal Action<ListBox, ListItem, double, double>? CompletedPointerClick { get; set; }
    internal Func<bool>? EnterActivationRequested { get; set; }

    /// <summary>Creates an empty list with single selection, no check boxes and tab navigation enabled.</summary>
    public ListBox()
    {
        Tag = "list-box";
        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _viewport.AddClass("listbox-viewport");
        _viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _emptyRow.SetFrameworkThemeFace(false);
        _emptyRow.CollectionOwner = this;
        _emptyRow.AddClass("listbox-empty");
        _emptyRow.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _emptyRow.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        _emptyRow.IsTabStop = true;
        _emptyRow.SetSemanticNameOverride("Empty list");
        _content.AddChild(_emptyRow);
        _viewport.AddChild(_content);
        AddChild(_viewport);
    }

    /// <summary>Gets a read-only snapshot of items in display order.</summary>
    public IReadOnlyList<ListItem> Items { get { VerifyOwnerThread(); return Array.AsReadOnly(_items.ToArray()); } }
    /// <summary>Gets or sets the first selected item. Setting it replaces any extended selection.</summary>
    /// <exception cref="ArgumentException">A non-null item is not owned by this list.</exception>
    public ListItem? SelectedItem
    {
        get { VerifyOwnerThread(); return _selectedItem; }
        set
        {
            VerifyOwnerThread();
            value?.VerifyOwner();
            if (value is not null && !Owns(value)) throw new ArgumentException("The selected item must belong to this list.", nameof(value));
            ListItem[] requested = value is null ? [] : [value];
            bool requestFocus = value is not null && HasListFocus();
            CommitPreparedSelection(requested, requestFocus, anchorAfterChange: value, setAnchor: true);
        }
    }
    /// <summary>Gets or sets the selection mode.</summary>
    /// <remarks>Switching to <see cref="ListBoxSelectionMode.Single"/> retains the first selected item and clears the rest.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined selection mode.</exception>
    public ListBoxSelectionMode SelectionMode
    {
        get { VerifyOwnerThread(); return _selectionMode; }
        set
        {
            VerifyOwnerThread();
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
    /// <summary>Gets a read-only snapshot of selected items in display order.</summary>
    public IReadOnlyList<ListItem> SelectedItems { get { VerifyOwnerThread(); return Array.AsReadOnly((ListItem[])_selectedItems.Clone()); } }

    /// <summary>Replaces the selection with unique items owned by this list.</summary>
    /// <param name="items">The items to select. The result follows display order, regardless of enumeration order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An item is null, belongs to another list, is repeated, or violates single-selection mode.</exception>
    /// <exception cref="InvalidOperationException">The list changes while the input sequence is being enumerated.</exception>
    public void SetSelectedItems(IEnumerable<ListItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        VerifyOwnerThread();
        long revision = _revision, attachment = AttachmentVersion, epoch = _selectionEpoch;
        ListItem? anchor = _selectionAnchor;
        ListBoxSelectionMode mode = _selectionMode;
        List<ListItem> copy = [];
        HashSet<ListItem> seen = new(ReferenceEqualityComparer.Instance);
        foreach (ListItem? item in items)
        {
            if (item is null) throw new ArgumentException("The selection cannot contain null items.", nameof(items));
            item.VerifyOwner();
            if (!ReferenceEquals(item.RawListBox, this) || !_rows.TryGetValue(item, out Button? row) || row.IsDisposed ||
                row.IsDetaching || !ReferenceEquals(row.CollectionOwner, this) || !HasListAncestor(row))
                throw new ArgumentException("Every selected item must belong to this list.", nameof(items));
            if (!seen.Add(item)) throw new ArgumentException("The selection cannot contain duplicate items.", nameof(items));
            copy.Add(item);
        }
        if (_revision != revision || AttachmentVersion != attachment || _selectionEpoch != epoch || _selectionMode != mode || !ReferenceEquals(_selectionAnchor, anchor))
            throw new InvalidOperationException("The list changed while the selection was being enumerated.");
        if (mode == ListBoxSelectionMode.Single && copy.Count > 1) throw new ArgumentException("Single selection permits at most one item.", nameof(items));
        ListItem[] ordered = OrderSelection(copy.ToArray(), seen, nameof(items));
        bool requestFocus = ordered.Length != 0 && HasListFocus();
        CommitPreparedSelection(ordered, requestFocus, anchorAfterChange: ordered.FirstOrDefault(), setAnchor: true);
    }
    /// <summary>Gets or sets whether the list participates in keyboard tab navigation.</summary>
    public bool IsTabStop
    {
        get { VerifyOwnerThread(); return _isTabStop; }
        set { VerifyOwnerThread(); if (_isTabStop == value) return; _isTabStop = value; UpdateTabCandidate(); }
    }
    /// <summary>Gets the local style of the internal scrolling viewport.</summary>
    public LocalStyle ViewportStyle { get { VerifyOwnerThread(); return _viewport.LocalStyle; } }

    /// <summary>Sets an optional factory for passive content retained inside each item row.</summary>
    /// <param name="createContent">Returns a fresh, detached instance for the specified item, or <see langword="null"/> to use text rows.</param>
    /// <param name="textLabelId">The optional instance-local label ID kept in sync with <see cref="ListItem.Text"/>.</param>
    /// <exception cref="InvalidOperationException">The list is populated, collection-bound, or currently creating or staging rows.</exception>
    public void SetItemTemplate(Func<ListItem, UiInstance>? createContent, string? textLabelId = null)
    {
        VerifyOwnerThread();
        if (_authoredTemplate is not null)
            throw new InvalidOperationException($"ListBox '{Id}' uses authored template '{_authoredTemplateKey}' and cannot set a competing item factory.");
        if (_items.Count != 0 || _collectionBinding is not null || _activeSnapshotStage is not null || _creatingTemplateRow)
            throw new InvalidOperationException("A ListBox item template can only be changed while the list is empty and idle.");
        if (createContent is null && textLabelId is not null)
            throw new ArgumentException("A primary text label requires an item template.", nameof(textLabelId));
        _itemTemplate = createContent;
        _itemTemplateTextLabelId = textLabelId;
    }

    internal bool OwnsViewport(ScrollViewport viewport) => ReferenceEquals(_viewport, viewport) &&
        ReferenceEquals(viewport.Parent, this) && InternalChildren.Count == 1;

    private bool OwnsFlexAssignedViewport => OwnsViewport(_viewport) &&
        _viewport.TryGetEffectiveStyle(LayoutProperties.Height, out EffectiveStyle<LayoutLength> height) &&
        height.Value == LayoutLength.Percentage(100);

    internal override bool AllowsAllocatedViewportHeight(UiElement child) =>
        ReferenceEquals(child, _viewport) && OwnsFlexAssignedViewport;

    internal override UiElement? GetLayoutChildHeightOwner(double? definiteContentHeight) =>
        OwnsFlexAssignedViewport && definiteContentHeight is double height && double.IsFinite(height) && height >= 0
            ? this
            : null;

    internal override double? GetAllocatedChildParentContentHeight(UiElement parent, UiElement child,
        double availableParentContentHeight) =>
        ReferenceEquals(parent, this) && ReferenceEquals(child, _viewport) && OwnsFlexAssignedViewport
            ? availableParentContentHeight
            : null;

    internal override long FocusModelRevision => Revision;
    internal override bool IsFocusModelCurrent(long modelRevision, long lifecycleRevision) => Revision == modelRevision;
    internal override bool IsCompositeFocusOwnerEnabled() => !IsDisposed && IsEnabled;
    internal override bool IsLogicalFocusOwnerEnabled(bool isCurrentRootMember) =>
        isCurrentRootMember && !IsDisposed && IsEnabled;

    internal ScrollBar CreateComposedVerticalScrollBar()
    {
        VerifyOwnerThread();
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
        VerifyOwnerThread();
        if (!Owns(item)) throw new ArgumentException("The decorated item must belong to this list.", nameof(item));
        SetRowDecoration((DecoratedRowButton)_rows[item], image, fallbackKind);
    }

    internal bool TrySetRowDecorationIfCurrent(ListItem item, DecodedRasterImage image, ListBoxRowDecorationKind kind)
    {
        VerifyOwnerThread();
        if (!TryGetCurrentRow(item, out Button row)) return false;
        SetRowDecoration((DecoratedRowButton)row, image, kind);
        return true;
    }

    private static void SetRowDecoration(DecoratedRowButton row, DecodedRasterImage? image,
        ListBoxRowDecorationKind fallbackKind)
    {
        if (fallbackKind is not (ListBoxRowDecorationKind.File or ListBoxRowDecorationKind.Folder))
            throw new ArgumentOutOfRangeException(nameof(fallbackKind));
        row.SetDecoration(image, fallbackKind);
    }

    internal void SetRowDecoration(ListItem item, ListBoxRowDecorationKind kind) =>
        SetRowDecoration(item, null, kind);

    /// <summary>Gets or sets whether rows display check boxes.</summary>
    /// <remarks>Turning check boxes off hides their marks but retains each <see cref="ListItem.IsChecked"/> value.</remarks>
    public bool CheckBoxes
    {
        get { VerifyOwnerThread(); return _checkBoxes; }
        set
        {
            VerifyOwnerThread();
            if (_checkBoxes == value) return;
            _checkBoxes = value;
            ++_revision;
            foreach (var pair in _rows) pair.Value.CheckState = value ? pair.Key.RawIsChecked : null;
            NotifyChanged(UiChangeKind.Layout);
        }
    }

    /// <summary>Raised synchronously after the selected items change.</summary>
    /// <remarks>The event arguments contain read-only snapshots of the old and new selections. No event is raised when the selection is unchanged.</remarks>
    public event EventHandler<ListBoxSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }

    /// <summary>Raised synchronously after an attached item's check state changes.</summary>
    /// <remarks>Changing an item while <see cref="CheckBoxes"/> is off still updates its retained check state and raises this event.</remarks>
    public event EventHandler<ListItemCheckedChangedEventArgs>? ItemCheckedChanged
    {
        add { VerifyOwnerThread(); _itemCheckedChanged += value; }
        remove { VerifyOwnerThread(); _itemCheckedChanged -= value; }
    }

    /// <summary>Raises <see cref="SelectionChanged"/>.</summary>
    /// <param name="args">The immutable old and new selections.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnSelectionChanged(args)</c> to deliver the public event.</remarks>
    protected virtual void OnSelectionChanged(ListBoxSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _selectionChanged?.Invoke(this, args);
    }

    /// <summary>Raises <see cref="ItemCheckedChanged"/>.</summary>
    /// <param name="args">The changed item and its old and new check states.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnItemCheckedChanged(args)</c> to deliver the public event.</remarks>
    protected virtual void OnItemCheckedChanged(ListItemCheckedChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _itemCheckedChanged?.Invoke(this, args);
    }

    private void PublishSelectionChanged(EventHandler<ListBoxSelectionChangedEventArgs>? ownerHandlers,
        EventHandler<ListBoxSelectionChangedEventArgs>? handlers, ListBoxSelectionChangedEventArgs args)
    {
        ownerHandlers?.Invoke(this, args);
        DispatchEvent(args, OnSelectionChanged, () => handlers?.Invoke(this, args));
    }

    private void PublishItemCheckedChanged(EventHandler<ListItemCheckedChangedEventArgs>? handlers,
        ListItemCheckedChangedEventArgs args)
    {
        DispatchEvent(args, OnItemCheckedChanged, () => handlers?.Invoke(this, args));
    }

    /// <summary>Appends a detached item.</summary>
    /// <param name="item">The item to append.</param>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The list is collection-bound, or the item already belongs to a list.</exception>
    public void AddItem(ListItem item)
    {
        VerifyOwnerThread();
        InsertItem(_items.Count, item);
    }
    /// <summary>Inserts a detached item at a display index.</summary>
    /// <param name="index">The zero-based insertion index, from zero through <see cref="Items"/> count.</param>
    /// <param name="item">The item to insert.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the insertion range.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The list is collection-bound, the item already belongs to a list, or insertion/rollback cannot preserve the owned rows.</exception>
    /// <exception cref="AggregateException">Insertion fails and cleanup also fails.</exception>
    public void InsertItem(int index, ListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        VerifyOwnerThread(); item.VerifyOwner();
        VerifyNotCollectionBound();
        if ((uint)index > (uint)_items.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (item.RawListBox is not null || _rows.ContainsKey(item))
            throw new InvalidOperationException("A list item must be removed before it can be inserted elsewhere.");
        long requestRevision = _revision;
        long requestStructureRevision = _structureRevision;
        if (!CompleteRetainedSnapshotRows() || _revision != requestRevision || _structureRevision != requestStructureRevision ||
            (uint)index > (uint)_items.Count || item.RawListBox is not null || _rows.ContainsKey(item))
            throw new InvalidOperationException("The list changed while inserting an item.");
        Button? row = _itemTemplate is null ? null : CreateBoundRow(item);
        if (_revision != requestRevision || _structureRevision != requestStructureRevision ||
            _collectionBinding is not null || (uint)index > (uint)_items.Count ||
            item.RawListBox is not null || _rows.ContainsKey(item))
        {
            if (row is not null) DisposeUncommittedRow(row);
            throw new InvalidOperationException("The list changed while preparing an item row.");
        }
        bool moveEmptyFocus = _items.Count == 0 && HasListFocus() &&
            (ReferenceEquals(LogicalFocusedControl(), _emptyRow) ||
             _focusIntentPending && _focusIntentKind == FocusIntentKind.Structural && _focusIntentItem is null);
        _items.Insert(index, item);
        ++_structureRevision;
        ResetTypeAhead();
        item.RawListBox = this;
        ++_revision;
        long stagedParentLink = 0, stagedAttachment = 0;
        bool insertAttempted = false, contentWasAttached = false;
        try
        {
            row ??= CreateBoundRow(item);
            stagedParentLink = row.ParentLinkRevision;
            stagedAttachment = row.AttachmentVersion;
            _rows.Add(item, row);
            if (moveEmptyFocus) RequestFocus(item, FocusIntentKind.Structural);
            contentWasAttached = _content.OwnerThreadId.HasValue;
            insertAttempted = true;
            _content.InsertChild(index, row);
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

    /// <summary>Removes and detaches an item from the list.</summary>
    /// <param name="item">The item to remove.</param>
    /// <returns><see langword="true"/> if the item belonged to this list; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The list is collection-bound or changes while its retained rows are being reconciled.</exception>
    public bool RemoveItem(ListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        VerifyOwnerThread(); item.VerifyOwner();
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
        EventHandler<ListBoxSelectionChangedEventArgs>? ownerSelectionHandler = selectedRemoved ? OwnerSelectionChanged : null;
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
        if (ReferenceEquals(_selectionAnchor, item)) _selectionAnchor = selectionFallback;
        if (ReferenceEquals(_focusedItem, item)) _focusedItem = focusFallback;
        if (selectedRemoved && _selectionMode == ListBoxSelectionMode.Single) _revealItem = selectionFallback;
        else if (selectedRemoved && ReferenceEquals(_revealItem, item)) _revealItem = _focusedItem is not null && Owns(_focusedItem) ? _focusedItem : _selectedItem;
        if (selectedRemoved) SetRevealRequest(_revealItem);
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
            if (selectionArgs is not null) PublishSelectionChanged(ownerSelectionHandler, selectionHandler, selectionArgs);
            return true;
        }
        RefreshEmptyState();
        if (!IsRemovalCurrent())
        {
            CleanupRemovedRow(row);
            if (selectionArgs is not null) PublishSelectionChanged(ownerSelectionHandler, selectionHandler, selectionArgs);
            return true;
        }
        CleanupRemovedRow(row);
        if (selectedRemoved && IsRemovalCurrent()) NotifyChanged(UiChangeKind.Layout);
        if (selectionArgs is not null) PublishSelectionChanged(ownerSelectionHandler, selectionHandler, selectionArgs);
        return true;
    }

    /// <summary>Removes and detaches all items, clearing selection and restoring the empty-list row.</summary>
    /// <exception cref="InvalidOperationException">The list is collection-bound or changes while its retained rows are being reconciled.</exception>
    public void ClearItems()
    {
        VerifyOwnerThread();
        VerifyNotCollectionBound();
        if (_items.Count == 0) return;
        ListItem[] oldSelection = _selectedItems;
        EventHandler<ListBoxSelectionChangedEventArgs>? selectionHandler = oldSelection.Length == 0 ? null : _selectionChanged;
        EventHandler<ListBoxSelectionChangedEventArgs>? ownerSelectionHandler = oldSelection.Length == 0 ? null : OwnerSelectionChanged;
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
        _selectedItems = []; _selectionAnchor = null; _focusedItem = null;
        if (oldSelection.Length != 0) ++_selectionEpoch;
        ClearRevealRequest();
        long mutationRevision = _revision, mutationAttachment = AttachmentVersion;
        bool IsClearCurrent() => !IsDisposed && AttachmentVersion == mutationAttachment && _revision == mutationRevision;
        if (focusAffected) RequestFocus(null, FocusIntentKind.Structural);
        else CancelFocusIntent();
        if (!IsClearCurrent())
        {
            foreach (Button oldRow in removedRows) CleanupRemovedRow(oldRow);
            if (selectionArgs is not null) PublishSelectionChanged(ownerSelectionHandler, selectionHandler, selectionArgs);
            return;
        }
        RefreshEmptyState();
        if (!IsClearCurrent())
        {
            foreach (Button oldRow in removedRows) CleanupRemovedRow(oldRow);
            if (selectionArgs is not null) PublishSelectionChanged(ownerSelectionHandler, selectionHandler, selectionArgs);
            return;
        }
        foreach (Button oldRow in removedRows) CleanupRemovedRow(oldRow);
        if (oldSelection.Length != 0 && IsClearCurrent()) NotifyChanged(UiChangeKind.Layout);
        if (selectionArgs is not null) PublishSelectionChanged(ownerSelectionHandler, selectionHandler, selectionArgs);
    }

    private void CleanupRemovedRow(Button? row)
    {
        if (row is null || row.IsDisposed || _content.IsDisposed || !ReferenceEquals(row.Parent, _content)) return;
        long attachment = row.AttachmentVersion;
        bool wasAttached = row.OwnerThreadId.HasValue;
        if (!_content.RemoveChild(row)) return;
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
        try { expectedParent.RemoveChild(row); } catch (Exception error) { errors?.Add(error); }
        if (!row.IsDisposed && row.Parent is null && !row.OwnerThreadId.HasValue &&
            row.ParentLinkRevision == detachedLink && row.AttachmentVersion == detachedAttachment)
            try { row.Dispose(); } catch (Exception error) { errors?.Add(error); }
    }

    private static void DisposeUncommittedRow(Button row)
    {
        if (!row.IsDisposed && row.Parent is null && !row.OwnerThreadId.HasValue) row.Dispose();
    }

    /// <summary>Requests that the selected item be brought into the visible viewport.</summary>
    /// <remarks>The request is applied when current layout is available. It has no effect when there is no selected item.</remarks>
    public void RevealSelectedItem()
    {
        VerifyOwnerThread();
        if (_selectedItem is null) return;
        SetRevealRequest(_selectedItem);
        ++_revision;
        NotifyChanged(UiChangeKind.Layout);
    }

    internal bool Owns(ListItem item) => ReferenceEquals(item.RawListBox, this) && _rows.ContainsKey(item) && _items.Contains(item, ReferenceEqualityComparer.Instance);
    internal bool TryGetCurrentRow(ListItem item, out Button row)
    {
        row = null!;
        if (IsDisposed || item is null || !ReferenceEquals(item.RawListBox, this) ||
            !_items.Contains(item, ReferenceEqualityComparer.Instance) || !_rows.TryGetValue(item, out Button? current) ||
            current.IsDisposed || current.IsDetaching || !ReferenceEquals(current.CollectionOwner, this) || !HasListAncestor(current))
            return false;
        row = current;
        return true;
    }
    internal override void RecordLogicalFocus(Control control)
    {
        VerifyOwnerThread();
        if (control is not Button button || !TryGetItem(button, out ListItem? item)) return;
        _hasLogicalFocus = true;
        _logicalFocusedItem = item;
        _logicalFocusedControl = button;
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
        bool eligible = rootEligible && focused is Button button &&
            TryGetOwnedButton(button, out ListItem? item, out bool empty) && item is not null && !empty;
        if (!eligible) ResetTypeAhead();
        return eligible;
    }
    internal override void RouteTypeAheadText(Control focused, string text)
    {
        if (focused is Button button && TryGetOwnedButton(button, out _, out _)) TypeAhead(text);
    }
    internal bool SelectAccessibilityItem(ListItem item)
    {
        VerifyOwnerThread();
        if (!Owns(item)) return false;
        if (_selectionMode == ListBoxSelectionMode.Extended) SetSelectedItems([item]);
        else SelectedItem = item;
        return _selectedItems.Contains(item, ReferenceEqualityComparer.Instance);
    }
    internal bool AddAccessibilityItem(ListItem item)
    {
        VerifyOwnerThread();
        if (_selectionMode != ListBoxSelectionMode.Extended || !Owns(item)) return false;
        if (!_selectedItems.Contains(item, ReferenceEqualityComparer.Instance)) SetSelectedItems(_selectedItems.Append(item));
        return _selectedItems.Contains(item, ReferenceEqualityComparer.Instance);
    }
    internal bool RemoveAccessibilityItem(ListItem item)
    {
        VerifyOwnerThread();
        if (!Owns(item)) return false;
        if (_selectedItems.Contains(item, ReferenceEqualityComparer.Instance))
            SetSelectedItems(_selectedItems.Where(candidate => !ReferenceEquals(candidate, item)));
        return !_selectedItems.Contains(item, ReferenceEqualityComparer.Instance);
    }
    internal bool TryGetAccessibilityRow(ListItem item, out Button row)
    {
        VerifyOwnerThread();
        if (Owns(item) && _rows.TryGetValue(item, out Button? current) && !current.IsDisposed && !current.IsDetaching)
        { row = current; return true; }
        row = null!;
        return false;
    }
    private bool IsFocusIntentTargetValid(ListItem? item) => item is null
        ? _items.Count == 0 && !_emptyRow.IsDisposed
        : Owns(item);
    internal bool IsCurrentPrivateRow(Button row, ListItem? item) => !IsDisposed && !_viewport.IsDisposed && !_content.IsDisposed &&
        InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], _viewport) && ReferenceEquals(_viewport.Parent, this) &&
        _viewport.InternalChildren.Count == 1 && ReferenceEquals(_viewport.InternalChildren[0], _content) &&
        ReferenceEquals(_content.Parent, _viewport) && !row.IsDisposed && ReferenceEquals(row.Parent, _content) &&
        (item is null ? _items.Count == 0 && ReferenceEquals(row, _emptyRow) :
            ReferenceEquals(item.RawListBox, this) && ReferenceEquals(_rows.GetValueOrDefault(item), row));
    internal long Revision => _revision;
    internal KeyboardState? CaptureKeyboardState(Button row) =>
        TryGetOwnedButton(row, out ListItem? item, out bool empty)
            ? new(this, row, item, empty, _revision, AttachmentVersion, row.AttachmentVersion, _selectionMode)
            : null;
    internal bool IsCurrentKeyboardState(KeyboardState state) => ReferenceEquals(state.Owner, this) &&
        !IsDisposed && !state.Row.IsDisposed && _revision == state.Revision && AttachmentVersion == state.AttachmentVersion &&
        state.Row.AttachmentVersion == state.RowAttachment && _selectionMode == state.SelectionMode &&
        TryGetOwnedButton(state.Row, out ListItem? item, out bool empty) && ReferenceEquals(item, state.Item) && empty == state.Empty;
    internal bool SupportsKeyboardNavigation(KeyboardState state, EditorKey key, bool shift, bool control) =>
        IsCurrentKeyboardState(state) && key is (EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End) &&
        (state.SelectionMode == ListBoxSelectionMode.Extended || !shift && !control);
    internal bool HandleKeyboardNavigation(KeyboardState state, EditorKey key, bool shift, bool control) =>
        IsCurrentKeyboardState(state) && Navigate(key, shift, control);
    internal bool SupportsSelectAll(KeyboardState state) => IsCurrentKeyboardState(state) && state.SelectionMode == ListBoxSelectionMode.Extended;
    internal void SelectAll(KeyboardState state) { if (SupportsSelectAll(state)) SelectAllEligible(); }
    internal bool SupportsControlSpace(KeyboardState state) => IsCurrentKeyboardState(state) && !state.Empty &&
        state.Item is not null && state.SelectionMode == ListBoxSelectionMode.Extended;
    internal void ToggleSelection(KeyboardState state) { if (SupportsControlSpace(state)) ToggleFocusedSelection(); }
    internal bool HandleControlSpace(KeyboardState state, Button row, bool control, bool alt, bool super,
        bool currentKeyboardTarget)
    {
        if (!control || alt || super || !ReferenceEquals(state.Row, row) || !currentKeyboardTarget ||
            !SupportsControlSpace(state)) return false;
        ToggleSelection(state);
        return true;
    }
    internal override object? CaptureOwnedButtonInputPressAdmission(Button row, ControlCoordinator root,
        bool pointer, double? x, double? y, bool shift, bool control, bool alt, bool super) =>
        !pointer ? CaptureControlSpaceAdmission(row, control, alt, super) : null;

    private object? CaptureControlSpaceAdmission(Button row, bool control, bool alt, bool super) =>
        control && !alt && !super && CaptureKeyboardState(row) is { Empty: false, Item: not null } state
            ? new ControlSpaceAdmission(state, control, alt, super)
            : null;
    internal override bool IsOwnedButtonInputPressAdmissionCurrent(Button row, object admission,
        ControlCoordinator root, bool afterFocus) => admission is ControlSpaceAdmission captured &&
        ReferenceEquals(captured.State.Row, row) && IsCurrentKeyboardState(captured.State);
    internal override bool TryHandleOwnedButtonInputPressWithoutCapture(Button row, object admission,
        ControlCoordinator root) =>
        admission is ControlSpaceAdmission captured && ReferenceEquals(captured.State.Owner, this) &&
        ReferenceEquals(captured.State.Row, row) && IsCurrentKeyboardState(captured.State) &&
        HandleControlSpace(captured.State, row, captured.Control, captured.Alt, captured.Super,
            root.IsCurrentKeyboardTargetForOwner(row, captured.State.RowAttachment));
    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (focusedPart is not Button button || !TryGetOwnedButton(button, out _, out _)) return false;
        if (key == EditorKey.Enter)
        {
            if (repeat || shift || control || alt || super || EnterActivationRequested is not { } enter ||
                !IsCurrentCollectionInputOwner(root, button)) return false;
            return enter();
        }
        if ((key == EditorKey.SelectAll || key is EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End or EditorKey.Left or EditorKey.Right) &&
            !root.IsCollectionNavigationEntryAvailableForOwner(button)) return false;
        if (key == EditorKey.SelectAll)
        {
            if (!control || alt || super || CaptureKeyboardState(button) is not { } selectAllState) return false;
            ControlCoordinator.FocusedKeyStamp stamp = root.CaptureFocusedKeyStampForOwner(button, captureDisable: true);
            root.EnsureCurrentForOwner();
            if (!root.IsFocusedKeyStampCurrentForOwner(stamp) || !IsCurrentKeyboardState(selectAllState) ||
                selectAllState.SelectionMode != ListBoxSelectionMode.Extended) return false;
            if (!root.IsTypeAheadOwnerEligible(this) || !root.IsTypeAheadControlEligible(button)) return true;
            SelectAll(selectAllState);
            return true;
        }
        bool supportedKey = key is EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End;
        if (!supportedKey && key is not (EditorKey.Left or EditorKey.Right)) return false;
        bool extendedRoute = !root.OwnsRootForOwner && !alt && !super && supportedKey;
        if (extendedRoute)
        {
            if (_selectionMode != ListBoxSelectionMode.Extended && (shift || control)) return false;
            if (CaptureKeyboardState(button) is not { } state) return false;
            Button? pendingFocusTarget = CapturePendingKeyboardNavigationTarget(root);
            Control? selectionTarget = root.RefreshCollectionNavigationTarget(button, pendingFocusTarget,
                captureDisable: true);
            if (selectionTarget is not Button selectionRow || !IsCurrentCollectionInputOwner(root, selectionRow) ||
                !IsCurrentKeyboardState(state)) return true;
            HandleKeyboardNavigation(state, key, shift, control);
            return true;
        }
        if (shift || control || alt) return false;
        Control? navigationTarget = root.RefreshCollectionNavigationTarget(button);
        if (navigationTarget is not Button navigationButton || !root.IsInputFocusOwnerEligible(this)) return true;
        if (!supportedKey) return false;
        if (!TryGetOwnedButton(navigationButton, out _, out _)) return true;
        Navigate(key);
        return true;
    }

    private Button? CapturePendingKeyboardNavigationTarget(ControlCoordinator root)
    {
        Func<bool>? authority = _focusIntentAuthority;
        if (!_focusIntentPending || _focusIntentKind != FocusIntentKind.Selection ||
            !_focusIntentRequiresListFocus || _focusIntentAttachment != AttachmentVersion ||
            _focusIntentKeyboardRevision != root.KeyboardFocusRevisionForOwner ||
            _focusIntentItem is not { } item || !root.IsLogicalFocusOwner(this)) return null;
        if (authority is not null && !authority()) return null;

        return Row(item);
    }

    private bool IsCurrentCollectionInputOwner(ControlCoordinator root, Button button) =>
        root.IsCurrentCollectionInput(this, button);
    internal override bool HandleCollectionPageNavigation(ControlCoordinator root, Control focused, bool forward,
        bool shift, bool control)
    {
        if (!root.IsCollectionNavigationEntryAvailableForOwner(focused) || !root.IsInputFocusOwnerEligible(this) ||
            focused is not Button row || CaptureKeyboardState(row) is not { } state ||
            state.SelectionMode != ListBoxSelectionMode.Extended && (shift || control)) return false;
        ControlCoordinator.CollectionPageNavigationStamp stamp =
            root.CaptureCollectionPageNavigationStampForOwner(this, row);
        root.EnsureCurrentForOwner();
        if (!IsCurrentKeyboardState(state) || !root.IsInputFocusOwnerEligible(this) ||
            !root.TryReserveCollectionPageNavigationForOwner(stamp, this, row, out BlockLayoutResult? layout)) return true;
        PageNavigate(forward, layout, shift, control);
        return true;
    }
    internal readonly record struct KeyboardState(ListBox Owner, Button Row, ListItem? Item, bool Empty,
        long Revision, long AttachmentVersion, long RowAttachment, ListBoxSelectionMode SelectionMode);
    internal readonly record struct ControlSpaceAdmission(KeyboardState State, bool Control, bool Alt, bool Super);
    internal ListItem? SelectionAnchor => _selectionAnchor;
    internal Button? Row(ListItem item) => _rows.GetValueOrDefault(item);
    internal Button EmptyRow => _emptyRow;
    internal bool TryGetItem(Button button, out ListItem? item)
    {
        item = null;
        if (ReferenceEquals(button, _emptyRow)) return true;
        ListItem? rowItem = button switch
        {
            DecoratedRowButton row => row.Item,
            TemplateRowButton templateRow => templateRow.Item,
            _ => null
        };
        if (rowItem is null || !_rows.TryGetValue(rowItem, out Button? current) ||
            !ReferenceEquals(current, button)) return false;
        item = rowItem;
        return true;
    }
    internal bool TryGetOwnedButton(Button button, out ListItem? item, out bool empty)
    {
        item = null;
        empty = false;
        if (button.IsDisposed || !ReferenceEquals(button.CollectionOwner, this) || !HasListAncestor(button) ||
            !TryGetItem(button, out item)) return false;
        empty = item is null;
        return true;
    }
    private bool HasListAncestor(UiNode element)
    {
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, this)) return true;
        return false;
    }
    internal static bool TryGetOwnedButton(Button button, out ListBox list, out ListItem? item, out bool empty)
    {
        if (button.CollectionOwner is ListBox owner && owner.TryGetOwnedButton(button, out item, out empty))
        { list = owner; return true; }
        list = null!; item = null; empty = false; return false;
    }
    internal bool BeginPointerCapture(long pressIdentity, Button row, double x, double y, bool pointer,
        bool shift, bool control, bool unmodified, bool toggleIntent)
    {
        if (!TryGetOwnedButton(row, out ListItem? item, out bool empty) || empty || item is null) return false;
        _pointerPressIdentity = pressIdentity;
        _pointerCapture = new(pressIdentity, pointer, row, item, _revision, AttachmentVersion, row.AttachmentVersion, _selectedItems.ToArray(),
            _selectionAnchor, x, y, _checkBoxes, item.IsChecked, pointer && shift, pointer && control,
            pointer && unmodified, false, toggleIntent);
        return true;
    }
    internal void MarkPointerCaptureDragged(long pressIdentity, double x, double y)
    {
        if (_pointerPressIdentity == pressIdentity && _pointerCapture is { PressIdentity: var current } capture &&
            current == pressIdentity && !capture.Dragged &&
            (Math.Abs(x - capture.PressX) > 8 || Math.Abs(y - capture.PressY) > 8))
            _pointerCapture = capture with { Dragged = true };
    }
    internal void ClearPointerCapture()
    {
        _pointerCapture = null;
        _pointerPressIdentity = 0;
    }
    private void RetirePointerCapture(long pressIdentity, PointerCapture capture)
    {
        if (_pointerPressIdentity != pressIdentity || capture.PressIdentity != pressIdentity) return;
        if (_pointerCapture?.PressIdentity == pressIdentity) _pointerCapture = null;
        _pointerPressIdentity = 0;
    }
    internal bool IsCurrentPointerCapture(PointerCapture capture, Button? button, bool ownerInRoot, bool ownerEnabled) =>
        !IsDisposed && !capture.Row.IsDisposed && button is not null && ReferenceEquals(button, capture.Row) &&
        button.AttachmentVersion == capture.RowAttachment && AttachmentVersion == capture.OwnerAttachment &&
        _revision == capture.Revision && ownerInRoot && ownerEnabled && _checkBoxes == capture.CheckBoxes &&
        ReferenceEquals(_selectionAnchor, capture.Anchor) && TryGetOwnedButton(button, out ListItem? item, out bool empty) &&
        ReferenceEquals(item, capture.Item) && !empty && item is not null && item.IsChecked == capture.Checked;
    internal bool TryArmPointerSelection(PointerCapture capture, bool checkMarkerReleased,
        bool ownerEligible, bool rowEligible, out long token)
    {
        token = 0;
        if (checkMarkerReleased || _selectionMode != ListBoxSelectionMode.Extended ||
            (!capture.Shift && !capture.Control) || IsDisposed || AttachmentVersion != capture.OwnerAttachment ||
            _revision != capture.Revision || !Owns(capture.Item) ||
            !_selectedItems.SequenceEqual(capture.Selection, ReferenceEqualityComparer.Instance) ||
            !ReferenceEquals(_selectionAnchor, capture.Anchor) || !ownerEligible || !rowEligible ||
            !TryGetOwnedButton(capture.Row, out ListItem? item, out bool empty) ||
            !ReferenceEquals(item, capture.Item) || empty || capture.Row.AttachmentVersion != capture.RowAttachment)
            return false;
        token = ArmPointerSelection(capture.Item, capture.Row, capture.Shift, capture.Control);
        return true;
    }
    internal bool CompletePointerCheckAfterSelection(PointerCapture capture, bool eligible)
    {
        if (!eligible || IsDisposed || capture.Row.IsDisposed ||
            AttachmentVersion != capture.OwnerAttachment ||
            _revision != unchecked(capture.Revision + (capture.Selection.Length == 1 && ReferenceEquals(capture.Selection[0], capture.Item) ? 0 : 1)) ||
            !_checkBoxes || _selectedItems.Length != 1 || !ReferenceEquals(_selectedItems[0], capture.Item) ||
            !Owns(capture.Item) || !ReferenceEquals(_selectionAnchor, capture.Item) ||
            capture.Item.IsChecked != capture.Checked || capture.Row.AttachmentVersion != capture.RowAttachment ||
            !TryGetOwnedButton(capture.Row, out ListItem? item, out bool empty) || !ReferenceEquals(item, capture.Item) || empty)
            return false;
        capture.Item.IsChecked = !capture.Checked;
        return true;
    }
    internal bool CanInvokeCompletedPointerClick(PointerCapture capture) =>
        capture.Unmodified && !capture.Dragged && !capture.CheckBoxes;
    internal bool TryInvokeCompletedPointerClick(PointerCapture capture, double x, double y)
    {
        if (!CanInvokeCompletedPointerClick(capture) || IsDisposed || capture.Row.IsDisposed || AttachmentVersion != capture.OwnerAttachment ||
            _pointerPressIdentity != 0 || _pointerCapture is not null ||
            !Owns(capture.Item) || !ReferenceEquals(_selectedItem, capture.Item) ||
            capture.Row.AttachmentVersion != capture.RowAttachment ||
            !TryGetOwnedButton(capture.Row, out ListItem? item, out bool empty) || !ReferenceEquals(item, capture.Item) || empty ||
            CompletedPointerClick is not { } callback) return false;
        callback(this, capture.Item, x, y);
        return true;
    }
    internal bool IsCurrentPointerCheckEligibility(PointerCapture capture, TypeAheadEligibilitySnapshot original,
        (IReadOnlyList<ListItem> EligibleItems, TypeAheadEligibilitySnapshot Snapshot) current) =>
        capture.Item is { } item && capture.Item.RawListBox == this &&
        _items.Contains(item, ReferenceEqualityComparer.Instance) && original.Matches(current.Snapshot) &&
        current.EligibleItems.Contains(item, ReferenceEqualityComparer.Instance);
    internal override UiElement? ResolveOwnedButtonLogicalFocusTarget(Button button) =>
        TryGetOwnedButton(button, out _, out _) ? this : null;
    internal override bool OwnsInputPart(Control part) => part is Button button && TryGetOwnedButton(button, out _, out _);
    internal override object? BeginOwnedButtonPress(Button button, long identity, OwnedButtonPressStart start)
    {
        if (!TryGetOwnedButton(button, out ListItem? item, out bool empty) || empty || item is null) return null;
        double x = start.X ?? 0, y = start.Y ?? 0;
        bool toggleIntent = CheckBoxes && (!start.Pointer ||
            start.X is double pointerX && start.Y is double pointerY && start.Coordinator is { } coordinator &&
            CheckMarkerGeometry.IsPointerOverMarker(coordinator, button, pointerX, pointerY));
        return BeginPointerCapture(identity, button, x, y, start.Pointer, start.Shift, start.Control,
            start.Unmodified, toggleIntent) ? _pointerCapture : null;
    }
    internal override object? CaptureOwnedButtonReleaseState(Button button, long identity, object receipt) =>
        receipt is PointerCapture original && original.PressIdentity == identity && ReferenceEquals(original.Row, button) &&
        _pointerPressIdentity == identity && _pointerCapture is { } current && current.PressIdentity == identity
            ? current
            : null;
    internal override object? CaptureOwnedButtonInputEligibility(Button button, long identity, object releaseSnapshot) =>
        releaseSnapshot is PointerCapture capture && capture.PressIdentity == identity && ReferenceEquals(capture.Row, button) &&
        _pointerPressIdentity == identity && _pointerCapture is { } current && current.PressIdentity == identity
            ? capture.CheckBoxes ? CaptureTypeAheadEligibility() : null
            : null;
    internal override bool IsOwnedButtonCheckMarkerHit(Button button, long identity, object receipt,
        ControlCoordinator coordinator, double x, double y) =>
        receipt is PointerCapture original && original.PressIdentity == identity && ReferenceEquals(original.Row, button) &&
        original.Pointer && original.ToggleIntent && original.CheckBoxes &&
        CheckMarkerGeometry.IsPointerOverMarker(coordinator, button, x, y);
    internal override bool IsOwnedButtonPressCurrent(Button button, long identity, object receipt) =>
        receipt is PointerCapture original && original.PressIdentity == identity &&
        _pointerPressIdentity == identity && _pointerCapture is { } current && current.PressIdentity == identity &&
        IsCurrentPointerCapture(current, button, ownerInRoot: true, ownerEnabled: IsEnabled);
    internal override bool UpdateOwnedButtonPress(ControlCoordinator root, Button button, long identity, object receipt, double x, double y)
    {
        if (receipt is PointerCapture original && original.PressIdentity == identity && ReferenceEquals(original.Row, button))
            MarkPointerCaptureDragged(identity, x, y);
        return false;
    }
    internal override void ClearOwnedButtonPress(Button button, long identity, object receipt)
    {
        if (receipt is PointerCapture original && original.PressIdentity == identity && ReferenceEquals(original.Row, button))
            RetirePointerCapture(identity, original);
    }
    internal override void CompleteOwnedButtonPress(ControlCoordinator root, Button button, long identity,
        object releaseSnapshot, object? releaseEligibility, bool activate, Func<bool> activationCurrent,
        ControlCoordinator.InputOwner owner, long attachment, long focusRevision, long retiredInput,
        long retiredInteraction, ControlCoordinator.DisableRevisionStamp? disableStamp,
        double? releaseX, double? releaseY, bool checkMarkerReleased)
    {
        if (releaseSnapshot is not PointerCapture capture || capture.PressIdentity != identity || !ReferenceEquals(capture.Row, button) ||
            _pointerPressIdentity != identity || _pointerCapture is not { PressIdentity: var currentIdentity } ||
            currentIdentity != identity) return;

        bool captureCurrent = IsCurrentPointerCapture(capture, button, ownerInRoot: true, ownerEnabled: IsEnabled);
        bool dispatch = activate && captureCurrent && activationCurrent();
        (IReadOnlyList<ListItem> EligibleItems, TypeAheadEligibilitySnapshot Snapshot)? eligibility =
            dispatch && capture.CheckBoxes && releaseEligibility is ValueTuple<IReadOnlyList<ListItem>, TypeAheadEligibilitySnapshot> capturedEligibility
                ? capturedEligibility : null;
        long selectionToken = 0;
        bool checkMarkerRelease = capture.Pointer && capture.ToggleIntent && capture.CheckBoxes && checkMarkerReleased;
        if (dispatch && capture.Pointer && !checkMarkerRelease && (capture.Shift || capture.Control))
        {
            bool ownerEligible = root.IsTypeAheadOwnerEligible(this);
            bool rowEligible = root.IsTypeAheadControlEligible(button);
            TryArmPointerSelection(capture, checkMarkerReleased: false, ownerEligible: ownerEligible,
                rowEligible: rowEligible, out selectionToken);
        }

        RetirePointerCapture(identity, capture);
        if (!dispatch) return;

        try { button.DispatchClick(); }
        finally { ClearPendingPointerSelection(selectionToken); }

        if (_pointerPressIdentity != 0 || _pointerCapture is not null) return;
        if (capture.ToggleIntent && capture.CheckBoxes && (!capture.Pointer || checkMarkerReleased) && eligibility is { } originalEligibility)
        {
            if (!root.RefreshOwnedButtonCheckboxCompletion(disableStamp) ||
                !root.IsOwnedButtonRetiredInputCurrent(owner, button, attachment, retiredInteraction, retiredInput,
                    focusRevision, disableStamp) || button.CollectionOwner is not { IsDisposed: false } ||
                !root.IsOwnedButtonControlEnabled(button)) return;
            var currentEligibility = CaptureTypeAheadEligibility();
            bool eligible = currentEligibility is { } current &&
                IsCurrentPointerCheckEligibility(capture, originalEligibility.Snapshot, current);
            if (eligible && root.IsOwnedButtonRetiredInputCurrent(owner, button, attachment, retiredInteraction,
                    retiredInput, focusRevision, disableStamp) && button.CollectionOwner is { IsDisposed: false } &&
                root.IsOwnedButtonControlEnabled(button))
                CompletePointerCheckAfterSelection(capture, eligible);
        }
        if (capture.Pointer && CanInvokeCompletedPointerClick(capture) && releaseX is double x && releaseY is double y &&
            root.IsOwnedButtonCompletedClickCurrent(button, attachment, retiredInteraction, disableStamp, x, y))
            TryInvokeCompletedPointerClick(capture, x, y);
    }
    internal override bool TryChooseFocusPart(Control? current, Func<Control, Func<bool>, bool> choose)
    {
        if (current is Button currentButton && !currentButton.IsDisposed && currentButton.OwnerThreadId == OwnerThreadId && currentButton.IsAttached &&
            TryGetOwnedButton(currentButton, out ListItem? currentItem, out bool currentEmpty) &&
            IsCurrentPrivateRow(currentButton, currentItem) && currentEmpty == (currentItem is null) &&
            choose(currentButton, () => ReferenceEquals(currentButton, currentEmpty ? EmptyRow : Row(currentItem!)) &&
                IsCurrentPrivateRow(currentButton, currentItem))) return true;
        if (SelectedItem is { } selected)
        {
            Button? row = Row(selected);
            if (choose(row!, () => ReferenceEquals(selected.RawListBox, this) && ReferenceEquals(Row(selected), row) &&
                IsCurrentPrivateRow(row!, selected))) return true;
        }
        foreach (ListItem item in Items)
        {
            Button? row = Row(item);
            if (row is not null && choose(row, () => ReferenceEquals(item.RawListBox, this) && ReferenceEquals(Row(item), row) &&
                IsCurrentPrivateRow(row, item))) return true;
        }
        if (Items.Count == 0)
        {
            Button empty = EmptyRow;
            if (choose(empty, () => IsCurrentPrivateRow(empty, null) && ReferenceEquals(EmptyRow, empty))) return true;
        }
        return true;
    }
    internal override Control ResolveOwnedButtonTabTarget(Button button) =>
        TryGetOwnedButton(button, out _, out _) ? TabCandidate : button;
    internal override bool IsOwnedButtonMenuBarHeaderCandidate(Button button) =>
        !TryGetOwnedButton(button, out _, out _);
    internal override bool IsOwnedButtonFormDefaultCandidate(Button button) =>
        !TryGetOwnedButton(button, out _, out _);
    internal override bool IsOwnedButtonSemanticallyActivatable(Button button) =>
        TryGetOwnedButton(button, out ListItem? item, out bool empty) && !empty && item is not null;
    internal override bool IsOwnedButtonEnabled(Button button) =>
        TryGetOwnedButton(button, out _, out _) && IsEnabled;
    private bool TryGetOwnedButtonFrameworkStateDefaults(Button button, out FrameworkStateDefaults defaults)
    {
        if (TryGetOwnedButton(button, out ListItem? item, out _))
        {
            bool selected = item is not null && IsSelected(item);
            bool disabled = !ControlEnabledState.IsEnabled(button) || !IsEnabled;
            defaults = new FrameworkStateDefaults(
                FrameworkStyleDefaults.ListBoxRowMinWidth,
                disabled ? FrameworkStyleDefaults.TreeDisabledForeground
                : selected ? FrameworkStyleDefaults.TreeSelectedForeground : FrameworkStyleDefaults.TreeCaptionForeground,
                disabled ? FrameworkStyleDefaults.TreeDisabledBackground
                : selected ? FrameworkStyleDefaults.TreeSelectedBackground : FrameworkStyleDefaults.TreeCaptionBackground);
            return true;
        }
        defaults = default;
        return false;
    }
    internal static bool TryGetOwnedViewport(UiElement viewport, out ListBox list)
    {
        if (!viewport.IsDisposed && viewport.Parent is ListBox candidate && ReferenceEquals(candidate._viewport, viewport))
        { list = candidate; return true; }
        list = null!; return false;
    }
    private void SetFocusIntentGuard(long keyboardRevision, bool requiresListFocus)
    {
        if (!_focusIntentPending) return;
        _focusIntentKeyboardRevision = keyboardRevision;
        _focusIntentRequiresListFocus = requiresListFocus;
    }
    private void ClearFocusIntent(long generation, long attachment)
    {
        if (_focusIntentPending && _focusIntentGeneration == generation && _focusIntentAttachment == attachment)
        { _focusIntentPending = false; _focusIntentItem = null; _focusIntentAuthority = null; }
    }
    internal override void BindInputCoordinator(ControlCoordinator root)
    {
        if (ReferenceEquals(_inputCoordinator, root) && _inputCoordinatorAttachment == AttachmentVersion) return;
        if (_inputCoordinator is not null)
            throw new InvalidOperationException("The ListBox is already bound to another control coordinator.");
        _inputCoordinator = root;
        _inputCoordinatorAttachment = AttachmentVersion;
    }
    internal override void UnbindInputCoordinator(ControlCoordinator root, long attachmentVersion)
    {
        if (!ReferenceEquals(_inputCoordinator, root) || _inputCoordinatorAttachment != attachmentVersion) return;
        _inputCoordinator = null;
        _inputCoordinatorAttachment = 0;
        if (_focusIntentPending) CancelFocusIntent();
    }
    internal override bool ParticipatesInPendingInputProcessing => true;
    internal override void ApplyPendingInputFocus(ControlCoordinator root)
    {
        if (!_focusIntentPending) return;
        if (root.CanApplyImmediateInputFocus && !root.IsInputFocusLayoutSettling)
        {
            if (root.FocusedControlForOwner is { } source)
                ReconcileFocusIntent(root, false, source, root.FocusedAttachmentVersion,
                    root.CaptureMenuInputState());
        }
    }
    internal override FocusReconciliationResult ReconcileOrdinaryFocusIntent(ControlCoordinator root, Control source,
        long sourceAttachment, ControlCoordinator.MenuInputState passAuthority, bool afterLayout,
        bool inputCancellationCompleted)
    {
        if (!ReferenceEquals(root.FocusedControlForOwner, source) || root.FocusedAttachmentVersion != sourceAttachment ||
            !root.IsFocusContinuationCurrent(passAuthority)) return FocusReconciliationResult.Superseded;
        return ReconcileFocusIntent(root, afterLayout, source, sourceAttachment, passAuthority);
    }

    private FocusReconciliationResult ReconcileFocusIntent(ControlCoordinator root, bool afterLayout, Control source,
        long sourceAttachment, ControlCoordinator.MenuInputState passAuthority)
    {
        if (!_focusIntentPending) return FocusReconciliationResult.Continue;
        ListItem? item = _focusIntentItem;
        long generation = _focusIntentGeneration, attachment = _focusIntentAttachment;
        long keyboardRevision = _focusIntentKeyboardRevision;
        bool requiresListFocus = _focusIntentRequiresListFocus;
        FocusIntentKind kind = _focusIntentKind;
        Func<bool>? authority = _focusIntentAuthority;

        bool IsCurrentIntent() => !IsDisposed && _focusIntentPending && _focusIntentGeneration == generation &&
            _focusIntentAttachment == attachment && AttachmentVersion == attachment && _focusIntentKeyboardRevision == keyboardRevision &&
            _focusIntentRequiresListFocus == requiresListFocus && ReferenceEquals(_focusIntentItem, item) &&
            _focusIntentKind == kind;

        if (authority is not null && !authority()) { ClearFocusIntent(generation, attachment); return FocusReconciliationResult.Continue; }
        if (!requiresListFocus || !root.IsCurrentInputFocusOwner(this, keyboardRevision) ||
            !IsFocusIntentTargetValid(item) || !root.IsInputFocusOwnerEligible(this))
        { ClearFocusIntent(generation, attachment); return FocusReconciliationResult.Continue; }
        if (authority is not null && root.IsInputFocusLayoutSettling) return FocusReconciliationResult.PreserveExactFocus;

        Button? target = item is null ? _emptyRow : Row(item);
        if (target is null || target.IsDisposed || !root.IsInputFocusTargetEligible(target))
        {
            if (!afterLayout) return FocusReconciliationResult.PreserveExactFocus;
            ClearFocusIntent(generation, attachment);
            return FocusReconciliationResult.Continue;
        }
        if (authority is not null && (!root.IsTypeAheadOwnerEligible(this) || !root.IsTypeAheadControlEligible(target)))
        { ClearFocusIntent(generation, attachment); return FocusReconciliationResult.Continue; }

        if (!IsCurrentIntent() || authority is not null && !authority() || target.IsDisposed)
            return FocusReconciliationResult.Superseded;
        bool IsExactSourceCurrent() => root.IsFocusContinuationCurrent(passAuthority) &&
            ReferenceEquals(root.FocusedControlForOwner, source) && root.FocusedAttachmentVersion == sourceAttachment;
        if (!IsExactSourceCurrent()) return FocusReconciliationResult.Superseded;
        long targetAttachment = target.AttachmentVersion;
        if (!root.TrySetFocusedControlFromOwner(target, IsExactSourceCurrent, () =>
                !target.IsDisposed && target.AttachmentVersion == targetAttachment && root.IsInputFocusTargetEligible(target),
                ControlCoordinator.NumericFocusDisposition.Preserve))
            return IsExactSourceCurrent() ? FocusReconciliationResult.Continue : FocusReconciliationResult.Superseded;
        if (IsCurrentIntent() && targetAttachment == target.AttachmentVersion && !target.IsDisposed &&
            ReferenceEquals(root.FocusedControl, target))
            ClearFocusIntent(generation, attachment);
        return FocusReconciliationResult.Continue;
    }
    internal override void RevealPendingInputTarget(ControlCoordinator root)
    {
        if (!_revealRequested || !root.CanProcessInputReveal || _revealItem is not { } item ||
            IsDisposed || !root.IsInputRevealOwnerEligible(this)) return;
        long generation = _revealGeneration, revision = _revision, attachment = AttachmentVersion;
        if (!Owns(item)) { ClearRevealRequest(generation, attachment, revision, item); return; }
        Button? target = Row(item);
        if (target is null || target.IsDisposed || !root.IsInputRevealTargetEligible(target) ||
            !root.TryGetCompletedInputBounds(target, out _)) return;

        long targetAttachment = target.AttachmentVersion;
        if (!TakeRevealRequest(generation, attachment, revision, item)) return;
        bool IsCurrentReveal() => !IsDisposed && _revealGeneration == generation &&
            _revision == revision && AttachmentVersion == attachment && Owns(item) &&
            ReferenceEquals(Row(item), target) && !target.IsDisposed && target.AttachmentVersion == targetAttachment &&
            root.IsInputRevealOwnerEligible(this) && root.IsInputRevealTargetEligible(target);

        root.BringControlIntoView(target, IsCurrentReveal);
    }
    private Func<bool>? CaptureFocusRequestGuard(ListItem? item)
    {
        if (_inputCoordinator is not { } root) return null;
        Button? target = item is null ? _emptyRow : Row(item);
        if (target is null) return () => false;
        Func<bool> rootAuthority = root.CaptureFocusRequestRootAuthority(this, target);
        long revision = _revision, attachment = AttachmentVersion, ownerDisableRevision = DisableRevision;
        long targetAttachment = target.AttachmentVersion;
        ListBoxSelectionMode mode = _selectionMode;
        ListItem? anchor = _selectionAnchor;
        return () => !IsDisposed && AttachmentVersion == attachment && _revision == revision && _selectionMode == mode &&
            ReferenceEquals(_selectionAnchor, anchor) && DisableRevision == ownerDisableRevision &&
            !target.IsDisposed && target.AttachmentVersion == targetAttachment && IsFocusIntentTargetValid(item) &&
            ReferenceEquals(target, item is null ? _emptyRow : Row(item)) && rootAuthority();
    }
    private (IReadOnlyList<ListItem> EligibleItems, TypeAheadEligibilitySnapshot Snapshot)? CaptureTypeAheadEligibility()
    {
        if (_inputCoordinator is not { } root) return null;
        List<ListItem> eligible = [];
        List<(UiElement Element, long Attachment, long Disable, long DragEligibility)> elements = [];
        void CaptureAncestry(UiNode? node)
        {
            for (; node is not null; node = node.Parent)
                if (node is UiElement element)
                    elements.Add((element, element.AttachmentVersion, element.DisableRevision, element.DragEligibilityRevision));
        }
        CaptureAncestry(this);
        bool ownerEligible = root.IsTypeAheadOwnerEligible(this);
        foreach (ListItem item in _items)
        {
            Button? row = Row(item);
            if (row is null) continue;
            CaptureAncestry(row);
            if (ownerEligible && IsCurrentPrivateRow(row, item) && root.IsTypeAheadControlEligible(row)) eligible.Add(item);
        }
        return (eligible, new TypeAheadEligibilitySnapshot(elements.ToArray(), eligible.ToArray()));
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
        VerifyOwnerThread();
        if (!Owns(item)) return;
        _focusedItem = item;
        SetRevealRequest(item);
        long epoch = _selectionEpoch;
        long revision = _revision, attachment = AttachmentVersion;
        ListBoxSelectionMode mode = _selectionMode;
        Func<bool>? focusGuard = CaptureFocusRequestGuard(item);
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
        VerifyOwnerThread();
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
        VerifyOwnerThread();
        if (_selectionMode != ListBoxSelectionMode.Extended || CaptureTypeAheadEligibility() is not { } eligibility) return;
        CommitSelection(eligibility.EligibleItems, requestFocus: false);
    }
    internal void ToggleFocusedSelection()
    {
        VerifyOwnerThread();
        if (_selectionMode != ListBoxSelectionMode.Extended) return;
        ListItem? focused = LogicalFocusedItem() ?? _focusedItem ?? _selectedItem;
        if (focused is null || !Owns(focused)) return;
        _focusedItem = focused;
        _selectionAnchor ??= focused;
        SetRevealRequest(focused);
        long epoch = _selectionEpoch;
        CommitSelection(_selectedItems.Contains(focused, ReferenceEqualityComparer.Instance)
            ? _selectedItems.Where(item => !ReferenceEquals(item, focused)) : _selectedItems.Append(focused),
            requestFocus: false, focusTarget: focused);
        if (_selectionEpoch == epoch) NotifyChanged(UiChangeKind.Layout);
    }

    internal void PageNavigate(bool forward, BlockLayoutResult? layout, bool shift = false, bool control = false)
    {
        VerifyOwnerThread();
        ResetTypeAhead();

        if (layout is null || CaptureTypeAheadEligibility() is not { } eligibility ||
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
        _focusedItem = target; SetRevealRequest(target);
        long epoch = _selectionEpoch;
        long revision = _revision, attachment = AttachmentVersion;
        ListBoxSelectionMode mode = _selectionMode;
        Func<bool>? focusGuard = CaptureFocusRequestGuard(target);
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
        VerifyOwnerThread();
        if (!TypeAheadText.IsValidInput(text)) { ResetTypeAhead(); return; }
        if (CaptureTypeAheadEligibility() is not { } eligibility) { ResetTypeAhead(); return; }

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
    private void SetRevealRequest(ListItem? item)
    {
        _revealItem = item;
        _revealRequested = item is not null;
        unchecked { _revealGeneration++; }
    }
    private bool TakeRevealRequest(long generation, long attachment, long revision, ListItem item)
    {
        if (!_revealRequested || _revealGeneration != generation || AttachmentVersion != attachment ||
            _revision != revision || !ReferenceEquals(_revealItem, item)) return false;
        _revealRequested = false;
        _revealItem = null;
        return true;
    }
    private void ClearRevealRequest() => SetRevealRequest(null);
    private void ClearRevealRequest(long generation, long attachment, long revision, ListItem item)
    {
        if (_revealRequested && _revealGeneration == generation && AttachmentVersion == attachment && _revision == revision &&
            ReferenceEquals(_revealItem, item)) ClearRevealRequest();
    }

    internal void OnItemTextChanged(ListItem item)
    {
        if (!Owns(item)) return;
        ResetTypeAhead();
        ++_revision;
        if (!_rows.TryGetValue(item, out Button? row)) return;
        if (row is TemplateRowButton templateRow)
        {
            string text = item.RawText;
            templateRow.UpdateText(text, () => StringComparer.Ordinal.Equals(item.RawText, text) && Owns(item) &&
                _rows.TryGetValue(item, out Button? current) && ReferenceEquals(current, templateRow));
            return;
        }
        if (item.RawText.Length != 0 && !row.IsDisposed && ReferenceEquals(row.Parent, _content) &&
            row.InternalChildren.Count == 1 && row.InternalChildren[0] is UiText { IsDisposed: false, IsDetaching: false } run &&
            ReferenceEquals(run.Parent, row))
            run.Text = item.RawText;
        else
            row.Caption = item.RawText;
    }

    internal void ValidateItemTextChange(ListItem item, string value)
    {
        if (!Owns(item) || !_rows.TryGetValue(item, out Button? row) || row is not TemplateRowButton templateRow ||
            templateRow.TextLabels.Count == 0) return;
        PlainLabelAdmission.ValidateText(value, nameof(value));
    }

    internal void OnItemCheckedChanged(ListItem item, bool oldValue, bool newValue)
    {
        if (!Owns(item)) return;
        EventHandler<ListItemCheckedChangedEventArgs>? handler = _itemCheckedChanged;
        ListItemCheckedChangedEventArgs args = new(item, oldValue, newValue);
        ++_revision;
        if (_checkBoxes && _rows.TryGetValue(item, out Button? row)) row.CheckState = newValue;
        NotifyChanged(UiChangeKind.State);
        PublishItemCheckedChanged(handler, args);
    }

    private void CommitSelection(IEnumerable<ListItem> nextItems, bool requestFocus, ListItem? focusTarget = null,
        ListItem? anchorAfterChange = null, bool setAnchor = false)
    {
        ListItem[] next = nextItems.ToArray();
        HashSet<ListItem> remaining = new(ReferenceEqualityComparer.Instance);
        foreach (ListItem? item in next)
        {
            if (item is null || !remaining.Add(item) || !ReferenceEquals(item.RawListBox, this) ||
                !_rows.TryGetValue(item, out Button? row) || row.IsDisposed || row.IsDetaching ||
                !ReferenceEquals(row.CollectionOwner, this) || !HasListAncestor(row))
                throw new ArgumentException("Every selected item must be a unique item owned by this list.", nameof(nextItems));
        }
        if (_selectionMode == ListBoxSelectionMode.Single && next.Length > 1) throw new ArgumentException("Single selection permits at most one item.", nameof(nextItems));
        next = OrderSelection(next, remaining, nameof(nextItems));
        CommitPreparedSelection(next, requestFocus, focusTarget, anchorAfterChange, setAnchor);
    }

    private ListItem[] OrderSelection(ListItem[] items, HashSet<ListItem> remaining, string parameterName)
    {
        if (items.Length <= 1) return items;
        List<ListItem> ordered = new(items.Length);
        foreach (ListItem item in _items)
            if (remaining.Remove(item)) ordered.Add(item);
        if (remaining.Count != 0) throw new ArgumentException("Every selected item must belong to this list.", parameterName);
        return ordered.ToArray();
    }

    private void CommitPreparedSelection(ListItem[] next, bool requestFocus, ListItem? focusTarget = null,
        ListItem? anchorAfterChange = null, bool setAnchor = false)
    {
        ListItem[] previous = _selectedItems;
        bool equal = previous.Length == next.Length && previous.SequenceEqual(next, ReferenceEqualityComparer.Instance);
        if (equal) return;
        if (setAnchor) _selectionAnchor = anchorAfterChange;
        EventHandler<ListBoxSelectionChangedEventArgs>? handler = _selectionChanged;
        EventHandler<ListBoxSelectionChangedEventArgs>? ownerHandler = OwnerSelectionChanged;
        ListBoxSelectionChangedEventArgs args = new(previous, next);
        _selectedItems = next;
        ++_selectionEpoch;
        ListItem? revealTarget = focusTarget is not null && Owns(focusTarget) ? focusTarget : _selectedItem;
        ++_revision;
        SetRevealRequest(revealTarget);
        Func<bool>? focusGuard = requestFocus
            ? CaptureFocusRequestGuard(focusTarget is not null && Owns(focusTarget) ? focusTarget : next.FirstOrDefault())
            : null;
        long committedRevision = _revision, committedAttachment = AttachmentVersion, committedEpoch = _selectionEpoch;
        ListBoxSelectionMode committedMode = _selectionMode;
        bool IsCommitCurrent() => !IsDisposed && AttachmentVersion == committedAttachment && _revision == committedRevision &&
            _selectionEpoch == committedEpoch && _selectionMode == committedMode && ReferenceEquals(_selectedItems, next);
        UpdateTabCandidate();
        if (!IsCommitCurrent()) { PublishSelectionChanged(ownerHandler, handler, args); return; }
        ListItem? focusDestination = focusTarget is not null && Owns(focusTarget) ? focusTarget : _selectedItem;
        if (focusDestination is null && _focusIntentPending && _focusIntentKind == FocusIntentKind.Selection) CancelFocusIntent();
        NotifyChanged(UiChangeKind.Layout);
        if (!IsCommitCurrent()) { PublishSelectionChanged(ownerHandler, handler, args); return; }
        if (requestFocus && focusDestination is not null && (focusGuard?.Invoke() ?? true))
            RequestFocus(focusDestination, _focusIntentPending && _focusIntentKind == FocusIntentKind.Structural
                ? FocusIntentKind.Structural : FocusIntentKind.Selection, focusGuard);
        PublishSelectionChanged(ownerHandler, handler, args);
    }

    internal void ReserveCollectionBinding(object binding)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(binding);
        if (_collectionBinding is not null) throw new InvalidOperationException("This ListBox already has a live collection binding.");
        if (_items.Count != 0 || _rows.Count != 0 || _selectedItems.Length != 0)
            throw new InvalidOperationException("A collection binding requires an empty ListBox.");
        _collectionBinding = binding;
    }

    internal void ReleaseCollectionBinding(object binding)
    {
        VerifyOwnerThread();
        if (ReferenceEquals(_collectionBinding, binding)) _collectionBinding = null;
    }

    internal bool IsCollectionBindingCurrent(object binding) => ReferenceEquals(_collectionBinding, binding) && !IsDisposed;

    internal bool IsBoundItemCurrent(object binding, ListItem item) => IsCollectionBindingCurrent(binding) &&
        ReferenceEquals(item.RawListBox, this) && _rows.ContainsKey(item);

    internal bool TryGetBoundTemplateContent(object binding, ListItem item, out UiInstance? content)
    {
        content = null;
        if (!IsBoundItemCurrent(binding, item) || !_rows.TryGetValue(item, out Button? row) || row is not TemplateRowButton templateRow)
            return false;
        content = templateRow.Content;
        return true;
    }

    internal void ValidateTemplateBinding(CompiledUiTemplate template, string primaryField)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(template);
        if (_collectionBinding is not null || _items.Count != 0 || _rows.Count != 0 || _selectedItems.Length != 0 ||
            _activeSnapshotStage is not null || _creatingTemplateRow)
            throw new InvalidOperationException("A compiled ListBox template binding requires an empty, idle ListBox.");
        if (_itemTemplate is not null)
            throw new InvalidOperationException("A compiled ListBox template binding cannot use a manual item factory.");
        if (_authoredTemplate is not null &&
            (!ReferenceEquals(_authoredTemplate, template) || !StringComparer.Ordinal.Equals(_authoredPrimaryField, primaryField)))
            throw new InvalidOperationException($"ListBox '{Id}' is authored for template '{_authoredTemplateKey}' and field '{_authoredPrimaryField}'.");
        template.ValidateListBoxSuitability(primaryField);
    }

    internal void SetAuthoredTemplate(string key, CompiledUiTemplate template, string primaryField)
    {
        VerifyOwnerThread();
        if (_authoredTemplate is not null)
            throw new InvalidOperationException($"ListBox '{Id}' already has an authored item template.");
        _authoredTemplateKey = key;
        _authoredTemplate = template;
        _authoredPrimaryField = primaryField;
    }

    internal (CompiledUiTemplate Template, string PrimaryField)? AuthoredTemplateBinding
    {
        get
        {
            VerifyOwnerThread();
            return _authoredTemplate is null || _authoredPrimaryField is null
                ? null
                : (_authoredTemplate, _authoredPrimaryField);
        }
    }

    internal bool ApplyBoundItems(object binding, IReadOnlyList<ListItem> nextItems,
        Func<int, UiInstance>? createTemplateContent = null, IReadOnlyList<string>? primaryLabelIds = null)
    {
        VerifyOwnerThread();
        if (!IsCollectionBindingCurrent(binding)) return false;
        return ApplyItemsSnapshot(nextItems, () => IsCollectionBindingCurrent(binding), afterLogicalCommit: null,
            createTemplateContent: createTemplateContent, primaryLabelIds: primaryLabelIds);
    }

    internal bool ApplyUnboundItemsSnapshot(IReadOnlyList<ListItem> nextItems, Func<bool> isCurrent,
        IReadOnlyDictionary<ListItem, ListBoxRowDecorationKind> rowDecorations, Action afterLogicalCommit)
    {
        ArgumentNullException.ThrowIfNull(nextItems);
        ArgumentNullException.ThrowIfNull(isCurrent);
        ArgumentNullException.ThrowIfNull(rowDecorations);
        ArgumentNullException.ThrowIfNull(afterLogicalCommit);
        VerifyOwnerThread();
        VerifyNotCollectionBound();
        if (nextItems.Any(item => item is null || item.RawListBox is not null))
            throw new InvalidOperationException("An unbound ListBox snapshot requires fresh items.");
        return ApplyItemsSnapshot(nextItems, isCurrent, afterLogicalCommit, rowDecorations,
            completeCommittedSnapshotWhenOwnerChanges: true);
    }

    private bool ApplyItemsSnapshot(IReadOnlyList<ListItem> nextItems, Func<bool> isCurrent,
        Action? afterLogicalCommit, IReadOnlyDictionary<ListItem, ListBoxRowDecorationKind>? rowDecorations = null,
        bool completeCommittedSnapshotWhenOwnerChanges = false,
        Func<int, UiInstance>? createTemplateContent = null, IReadOnlyList<string>? primaryLabelIds = null)
    {
        if (createTemplateContent is not null && primaryLabelIds is null)
            throw new ArgumentNullException(nameof(primaryLabelIds));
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
        List<Button> uncommittedRows = [];
        try
        {
            for (int itemIndex = 0; itemIndex < nextItems.Count; itemIndex++)
            {
                ListItem item = nextItems[itemIndex];
                if (_rows.TryGetValue(item, out Button? row))
                    nextRows.Add(item, row);
                else
                {
                    int currentIndex = itemIndex;
                    row = createTemplateContent is null
                        ? CreateBoundRow(item)
                        : CreateBoundRow(item, () => createTemplateContent(currentIndex), primaryLabelIds);
                    uncommittedRows.Add(row);
                    nextRows.Add(item, row);
                    if (!IsCurrent())
                        throw new InvalidOperationException("The ListBox binding changed while creating an item row.");
                }
                if (previousSelectionSet.Contains(item)) orderedSelection.Add(item);
            }
            foreach (var pair in nextRows)
            {
                bool isNewRow = !_rows.TryGetValue(pair.Key, out Button? currentRow);
                if (!isNewRow)
                {
                    if (!ReferenceEquals(pair.Value, currentRow) || !ReferenceEquals(pair.Key.RawListBox, this))
                        throw new InvalidOperationException("The ListBox changed ownership while preparing its item rows.");
                }
                else if (pair.Key.RawListBox is not null)
                {
                    throw new InvalidOperationException("A new ListBox item was adopted by another owner while its row was being created.");
                }
                if (isNewRow && (!ReferenceEquals(pair.Value.Parent, null) || pair.Value.OwnerThreadId.HasValue ||
                    pair.Value is TemplateRowButton stagedTemplate && !ReferenceEquals(stagedTemplate.Content.Parent, stagedTemplate)))
                    throw new InvalidOperationException("A staged ListBox row changed ownership while preparing the snapshot.");
                if (!isNewRow) continue;
                if (pair.Value is TemplateRowButton stagedContent && !stagedContent.HasValidPassiveContent())
                    throw new InvalidOperationException("A staged ListBox template changed to an invalid passive shape before publication.");
                if (pair.Value is TemplateRowButton templateRow) templateRow.UpdateText(pair.Key.RawText);
                else pair.Value.Caption = pair.Key.RawText;
                pair.Value.CheckState = _checkBoxes ? pair.Key.RawIsChecked : null;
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
                    ((DecoratedRowButton)nextRows[item]).SetDecoration(null, decoration);
                }
            }
            if (!IsCurrent())
                throw new InvalidOperationException("The ListBox changed while preparing its item rows.");
        }
        catch (Exception error)
        {
            List<Exception>? cleanupErrors = null;
            foreach (Button row in uncommittedRows)
                try { DisposeUncommittedRow(row); } catch (Exception cleanupError) { (cleanupErrors ??= []).Add(cleanupError); }
            if (cleanupErrors is null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            throw new AggregateException("ListBox snapshot row creation failed and cleanup encountered errors.",
                new[] { error }.Concat(cleanupErrors));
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
        _selectionAnchor = anchor is not null && nextSet.Contains(anchor) ? anchor : nextSelection.FirstOrDefault();
        _focusedItem = focusedRemoved ? focusFallback : focused;
        if (_focusedItem is not null && !nextSet.Contains(_focusedItem)) _focusedItem = _selectedItem ?? _items.FirstOrDefault();
        SetRevealRequest(reveal is not null && nextSet.Contains(reveal) ? reveal : _selectedItem);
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
                    if (row.Parent is null)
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
            if (selectionChanged)
            {
                EventHandler<ListBoxSelectionChangedEventArgs>? handler = _selectionChanged;
                EventHandler<ListBoxSelectionChangedEventArgs>? ownerHandler = OwnerSelectionChanged;
                PublishSelectionChanged(ownerHandler, handler, new(previousSelection, nextSelection));
            }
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
            try { _content.RemoveChild(row); }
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
            row.AttachmentVersion == unchecked(original.AttachmentVersion + (original.WasAttached ? 1 : 0));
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
            if (before.Parent is not null || row.Parent is not null) return false;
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
        try { _content.InsertChild(index, row); }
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
        try { _content.RemoveChild(_emptyRow); }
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

    private Button CreateBoundRow(ListItem item, Func<UiInstance>? createTemplateContent = null,
        IReadOnlyList<string>? primaryLabelIds = null)
    {
        if (_itemTemplate is not null || createTemplateContent is not null)
        {
            if (_creatingTemplateRow)
                throw new InvalidOperationException("A ListBox item template cannot recursively create another row.");
            _creatingTemplateRow = true;
            UiInstance? content = null;
            bool ownContent = false;
            Button? stagedRow = null;
            Exception? creationError = null;
            try
            {
                long revision = _revision;
                long structureRevision = _structureRevision;
                ListBox? initialOwner = item.RawListBox;
                Func<ListItem, UiInstance>? configuredTemplate = _itemTemplate;
                string? labelId = _itemTemplateTextLabelId;
                content = createTemplateContent is not null
                    ? createTemplateContent() ?? throw new InvalidOperationException("The ListBox item template returned null.")
                    : configuredTemplate!(item) ?? throw new InvalidOperationException("The ListBox item template returned null.");
                if (content.IsDisposed || content.IsDetaching || content.Parent is not null || content.OwnerThreadId.HasValue)
                    throw new InvalidOperationException("The ListBox item template must return a fresh, detached instance.");
                ownContent = true;
                if (_revision != revision || _structureRevision != structureRevision ||
                    !ReferenceEquals(_itemTemplate, configuredTemplate) || !ReferenceEquals(item.RawListBox, initialOwner))
                    throw new InvalidOperationException("The ListBox changed while its item template was creating a row.");
                IReadOnlyList<string> textLabelIds = primaryLabelIds ??
                    (labelId is null ? Array.Empty<string>() : [labelId]);
                Label[] textLabels = textLabelIds.Select(textLabelId => content.Find<Label>(textLabelId) ??
                    throw new InvalidOperationException($"The ListBox primary text label '{textLabelId}' must be a Label in the returned instance.")).ToArray();
                if (textLabels.Any(textLabel => textLabel.Target is not null))
                    throw new InvalidOperationException("The ListBox primary text labels must be non-associated Labels in the returned instance.");
                var templateRow = new TemplateRowButton(item, content, textLabels, textLabelIds);
                stagedRow = templateRow;
                ConfigureBoundRow(templateRow, item);
                templateRow.AddClass("listbox-template-row");
                templateRow.AddChild(content);
                templateRow.UpdateText(item.RawText);
                templateRow.ValidateLayoutContent();
                ownContent = false;
                stagedRow = null;
                return templateRow;
            }
            catch (Exception error)
            {
                creationError = error;
                throw;
            }
            finally
            {
                List<Exception>? cleanupErrors = null;
                try
                {
                    if (stagedRow is { IsDisposed: false, Parent: null } && !stagedRow.OwnerThreadId.HasValue)
                        stagedRow.Dispose();
                }
                catch (Exception error) { (cleanupErrors ??= []).Add(error); }
                try
                {
                    if (ownContent && content is { IsDisposed: false, Parent: null } && !content.OwnerThreadId.HasValue)
                        content.Dispose();
                }
                catch (Exception error) { (cleanupErrors ??= []).Add(error); }
                finally { _creatingTemplateRow = false; }
                if (cleanupErrors is { Count: > 0 })
                {
                    if (creationError is not null)
                        throw new AggregateException("ListBox template row creation failed and cleanup encountered errors.",
                            new[] { creationError }.Concat(cleanupErrors));
                    throw new AggregateException("ListBox template row cleanup encountered errors.", cleanupErrors);
                }
            }
        }
        var row = new DecoratedRowButton(item);
        ConfigureBoundRow(row, item);
        return row;
    }

    private void ConfigureBoundRow(Button row, ListItem item)
    {
        row.CollectionOwner = this;
        row.SetFrameworkThemeFace(false);
        row.AddClass("listbox-item");
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        row.IsTabStop = false;
        row.CheckState = _checkBoxes ? item.RawIsChecked : null;
        row.OwnerClick += (_, _) =>
        {
            if (!Owns(item)) return;
            var pointerSelection = ConsumePointerSelection(item, row);
            FocusAndSelect(item, pointerSelection.Shift, pointerSelection.Control, pointerSelection.Shift && pointerSelection.Control);
        };
    }

    private static bool SelectionEquals(IReadOnlyList<ListItem> left, IReadOnlyList<ListItem> right) =>
        left.Count == right.Count && left.SequenceEqual(right, ReferenceEqualityComparer.Instance);

    private ListItem? NeighborAtOldIndex(int index) => index + 1 < _items.Count ? _items[index + 1] : index > 0 ? _items[index - 1] : null;
    private bool HasListFocus() => _inputCoordinator is not null
        ? _hasLogicalFocus
        : _emptyRow.IsFocused || _rows.Values.Any(row => row.IsFocused);
    private ListItem? LogicalFocusedItem() => _inputCoordinator is not null
        ? _hasLogicalFocus ? _logicalFocusedItem : null
        : _rows.FirstOrDefault(pair => pair.Value.IsFocused).Key;
    private Button? LogicalFocusedControl() => _inputCoordinator is not null
        ? _hasLogicalFocus && _logicalFocusedControl is { IsDisposed: false } ? _logicalFocusedControl : null
        : _emptyRow.IsFocused ? _emptyRow : _rows.Values.FirstOrDefault(row => row.IsFocused);
    private void RequestFocus(ListItem? item, FocusIntentKind kind, Func<bool>? authority = null)
    {
        _focusIntentPending = true; _focusIntentItem = item; _focusIntentKind = kind;
        _focusIntentAuthority = authority;
        _focusIntentGeneration++; _focusIntentAttachment = AttachmentVersion;
        if (_inputCoordinator is { } root)
        {
            SetFocusIntentGuard(root.InputFocusRevision, root.IsLogicalFocusOwner(this));
            if (root.CanApplyPendingInputFocus) ApplyPendingInputFocus(root);
        }
    }
    private void CancelFocusIntent()
    {
        _focusIntentPending = false; _focusIntentItem = null; _focusIntentAuthority = null; _focusIntentGeneration++;
    }
    private void RefreshEmptyState()
    {
        bool empty = _items.Count == 0;
        bool attached = _emptyRow.Parent is not null;
        if (empty && !attached) _content.InsertChild(0, _emptyRow);
        else if (!empty && attached) _content.RemoveChild(_emptyRow);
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
        ResetTypeAhead(); ClearRevealRequest();
        if (_inputCoordinator is { } root)
            UnbindInputCoordinator(root, _inputCoordinatorAttachment);
        else if (_focusIntentPending)
            CancelFocusIntent();
        ++_revision;
        _hasLogicalFocus = false; _logicalFocusedItem = null; _logicalFocusedControl = null;
        ClearPointerCapture();
        ClearPointerSelectionToken();
        CompletedPointerClick = null;
        base.OnDetaching();
    }

    internal override void ReleaseOwnedResources()
    {
        ResetTypeAhead();
        ClearRevealRequest();
        if (_inputCoordinator is { } root)
            UnbindInputCoordinator(root, _inputCoordinatorAttachment);
        else if (_focusIntentPending)
            CancelFocusIntent();
        OwnerSelectionChanged = null;
        _selectionChanged = null; _itemCheckedChanged = null;
        _hasLogicalFocus = false; _logicalFocusedItem = null; _logicalFocusedControl = null;
        ClearPointerCapture();
        ClearPointerSelectionToken();
        CompletedPointerClick = null;
        foreach (ListItem item in _items) item.RawListBox = null;
        foreach (Button row in _rows.Values.ToArray())
            if (!row.IsDisposed && !row.OwnerThreadId.HasValue && row.Parent is null) row.Dispose();
        _rows.Clear(); _items.Clear(); _selectedItems = []; _selectionAnchor = null; _focusedItem = null;
        _itemTemplate = null;
        _itemTemplateTextLabelId = null;
        _authoredTemplate = null;
        _authoredTemplateKey = null;
        _authoredPrimaryField = null;
        _compiledSeedItems = null; _compiledSeedRows = null;
        if (!_emptyRow.IsDisposed && !_emptyRow.OwnerThreadId.HasValue && _emptyRow.Parent is null) _emptyRow.Dispose();
        base.ReleaseOwnedResources();
    }

    private enum FocusIntentKind { Selection, Structural }
}
