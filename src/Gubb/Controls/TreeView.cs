using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Gubb.Controls;

/// <summary>Displays a single-selection hierarchy of <see cref="TreeNode"/> values.</summary>
/// <remarks>Access members on the owning UI thread. Nodes are model objects rather than child controls. Inserting a detached subtree gives its nodes this tree's UI-thread ownership; removing a subtree releases it. The internal viewport scrolls when visible rows exceed its allocated space.</remarks>
public partial class TreeView : UiElement
{
    private sealed record LabelEditSession(TreeNode Node, Button Caption, TextBox Editor, string OriginalText);
    private sealed record LabelEditGeometryRollback(LabelEditSession Edit, double PaddingLeft, LayoutInset Left,
        LayoutInset Top, LayoutLength Width, LayoutLength Height);
    internal override string TestingControlKind => "TreeView";
    internal override bool AddFrameworkStyleContribution(UiElement element, StyleResolver.FrameworkStyleContribution contribution)
    {
        if (ReferenceEquals(element, this))
        {
            contribution.DiscoverLayoutProperties();
            contribution.Add(FrameworkStyleDefaults.TreeViewBranchLineColor);
            contribution.Add(FrameworkStyleDefaults.TreeViewBranchHaloExtraWidth);
        }
        if (ReferenceEquals(element, _viewport))
        {
            contribution.Add(FrameworkStyleDefaults.TreeViewViewportHeight);
            contribution.Add(FrameworkStyleDefaults.TreeViewViewportPaddingTop);
            contribution.Add(FrameworkStyleDefaults.TreeViewViewportPaddingRight);
            contribution.Add(FrameworkStyleDefaults.TreeViewViewportPaddingBottom);
            contribution.Add(FrameworkStyleDefaults.TreeViewViewportPaddingLeft);
        }
        if (TryGetOwnedGroup(element, out TreeView groupOwner) && ReferenceEquals(groupOwner, this))
            contribution.Add(FrameworkStyleDefaults.TreeNodeIndent);
        if (element is Button button && TryGetOwnedButtonFrameworkStateDefaults(button, out FrameworkStateDefaults defaults))
        {
            contribution.AddState(defaults);
            if (TryGetOwnedButton(button, out TreeNode? disclosureNode, out bool disclosure) && disclosure)
            {
                contribution.Discover(StyleProperties.ButtonArtworkImage);
                contribution.Add(disclosureNode?.RawExpanded == true
                    ? FrameworkStyleDefaults.TreeDisclosureExpandedImage : FrameworkStyleDefaults.TreeDisclosureImage);
                contribution.Add(FrameworkStyleDefaults.TreeDisclosureWidth);
                contribution.Add(FrameworkStyleDefaults.TreeDisclosureHeight);
            }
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
    private sealed record PointerCapture(long PressIdentity, Button Row, TreeNode? Node, bool Disclosure, bool Pointer, long Revision,
        long OwnerAttachment, long RowAttachment, TreeNode? Selection, bool CheckBoxes, bool Checked, bool ToggleIntent);
    internal override bool? EnabledSelectorState => IsEnabledForSelector;
    private readonly List<TreeNode> _nodes = [];
    private readonly UiElement _content = new();
    private readonly ScrollViewport _viewport = new();
    private readonly Button _emptyCaption = new("Empty tree");
    private readonly Dictionary<TreeNode, NodeVisuals> _visuals = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Button, NodeButton> _nodesByButton = new(ReferenceEqualityComparer.Instance);
    private TreeNode? _selectedNode;
    private string _typeAheadPrefix = string.Empty;
    private long _typeAheadTimestamp;
    private TreeNode[] _typeAheadCandidates = [];
    private TypeAheadAncestorStamp[] _typeAheadAncestorStamp = [];
    private long _typeAheadAttachment;
    private long _typeAheadDisableRevision;
    private bool _isTabStop = true;
    private bool _checkBoxes;
    private PointerCapture? _pointerCapture;
    private int _iconNodeCount;
    private long _revision;
    private long _revealGeneration;
    private long _selectionRevision;
    private bool _isSortingNodes;
    private bool _revealRequested;
    private bool _hasLogicalFocus;
    private TreeNode? _logicalFocusedNode;
    private Button? _logicalFocusedControl;
    private EventHandler<TreeViewSelectionChangedEventArgs>? _selectionChanged;
    private EventHandler<TreeViewExpansionChangedEventArgs>? _expansionChanged;
    private EventHandler<TreeViewNodeCheckedChangedEventArgs>? _nodeCheckedChanged;
    private Action<TreeView, TreeNode?>? _activationRequested;
    private bool _focusIntentPending;
    private TreeNode? _focusIntentNode;
    private long _focusIntentGeneration;
    private long _focusIntentAttachment;
    private long _focusIntentKeyboardRevision;
    private bool _focusIntentRequiresTreeFocus;
    private bool _labelEditEnabled;
    private LabelEditSession? _labelEdit;
    private LabelEditGeometryRollback? _preparedLabelEditGeometry;
    private EventHandler<TreeViewLabelEditRequestedEventArgs>? _labelEditRequested;
    private ControlCoordinator? _inputCoordinator;
    private long _inputCoordinatorAttachment;
    internal void SetActivationHandler(Action<TreeView, TreeNode?>? callback)
    { VerifyOwnerThread(); _activationRequested = callback; }

    /// <summary>Gets or sets whether a node caption can be edited with F2 or <see cref="BeginLabelEdit"/>.</summary>
    public bool LabelEdit
    {
        get { VerifyOwnerThread(); return _labelEditEnabled; }
        set
        {
            VerifyOwnerThread();
            if (_labelEditEnabled == value) return;
            _labelEditEnabled = value;
            if (!value) CancelLabelEdit();
        }
    }

    /// <summary>Raised when a user submits a proposed node caption. The application decides whether to assign it.</summary>
    public event EventHandler<TreeViewLabelEditRequestedEventArgs>? LabelEditRequested
    {
        add { VerifyOwnerThread(); _labelEditRequested += value; }
        remove { VerifyOwnerThread(); _labelEditRequested -= value; }
    }

    /// <summary>Starts editing an owned node caption, preserving the draft when the same edit is already active.</summary>
    public bool BeginLabelEdit(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        VerifyModelReady();
        node.VerifyOwner();
        ControlCoordinator? root = _inputCoordinator;
        if (!_labelEditEnabled || !IsEnabled || !Owns(node) ||
            root is null || !root.IsInputRevealOwnerEligible(this))
            return false;

        if (_labelEdit is { } current && ReferenceEquals(current.Node, node))
            return ReferenceEquals(root.FocusedControlForOwner, current.Editor);

        var focusBefore = root.CaptureKeyboardFocus();
        if (_labelEdit is not null) CancelLabelEdit();
        if (!Owns(node)) return false;
        if (!ReferenceEquals(_selectedNode, node)) SelectAndExpand(node);

        if (_labelEdit is { } active)
            return ReferenceEquals(active.Node, node) &&
                ReferenceEquals(root.FocusedControlForOwner, active.Editor);

        bool FocusStillBelongsToRequest() =>
            ReferenceEquals(root.FocusedControlForOwner, focusBefore.Control) ||
            ReferenceEquals(root.FocusedControlForOwner, Caption(node));

        if (!Owns(node) || !ReferenceEquals(_selectedNode, node) || !_labelEditEnabled || !IsEnabled ||
            !root.IsInputRevealOwnerEligible(this) || !FocusStillBelongsToRequest()) return false;

        NodeVisuals visual = _visuals[node];
        var editor = new TextBox(this) { Text = node.RawText };
        editor.AddClass("tree-label-editor");
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        editor.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
        editor.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
        editor.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
        editor.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        editor.LocalStyle.Set(LayoutProperties.BorderLeftWidth, LayoutLength.Pixels(0));
        editor.LocalStyle.Set(LayoutProperties.BorderRightWidth, LayoutLength.Pixels(0));
        editor.LocalStyle.Set(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(0));
        editor.LocalStyle.Set(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(0));
        editor.LocalStyle.Set(StyleProperties.BackgroundColor, null);
        editor.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(0));
        editor.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(0));
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(1));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(1));
        visual.Row.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        visual.Row.InsertChild(1, editor);
        visual.Caption.SuppressLabelEditText = true;
        editor.AddClass("tree-caption");
        if (ReferenceEquals(node, _selectedNode)) editor.AddClass("tree-selected");
        var edit = new LabelEditSession(node, visual.Caption, editor, node.RawText);
        _labelEdit = edit;
        UpdateTabCandidate();
        editor.Select(0, editor.Text.Length);
        UpdateLabelEditorPlacement(edit);

        if (!ReferenceEquals(_labelEdit, edit) ||
            !(FocusStillBelongsToRequest() || ReferenceEquals(root.FocusedControlForOwner, editor)))
        {
            if (ReferenceEquals(_labelEdit, edit)) CancelLabelEdit();
            return false;
        }

        if (!root.TryRequestFocus(editor, () =>
                ReferenceEquals(_labelEdit, edit) && _labelEditEnabled && IsEnabled &&
                Owns(node) && ReferenceEquals(_selectedNode, node) &&
                !editor.IsDisposed && ReferenceEquals(editor.Parent, visual.Row)))
        {
            if (ReferenceEquals(_labelEdit, edit)) CancelLabelEdit();
            return false;
        }

        return ReferenceEquals(_labelEdit, edit) && ReferenceEquals(root.FocusedControlForOwner, editor);
    }

    internal TextBox? ActiveLabelEditor => _labelEdit?.Editor;

    internal void CancelLabelEdit()
    {
        LabelEditSession? edit = _labelEdit;
        if (edit is null) return;
        _labelEdit = null;
        if (!edit.Caption.IsDisposed) edit.Caption.SuppressLabelEditText = false;
        UpdateTabCandidate();
        if (!edit.Editor.IsDisposed)
        {
            if (edit.Editor.Parent is UiElement parent) parent.RemoveChild(edit.Editor);
            edit.Editor.Dispose();
        }
        if (_visuals.TryGetValue(edit.Node, out NodeVisuals? visual))
            visual.Row.LocalStyle.Clear(LayoutProperties.Position);
    }

    internal override bool HandleOwnedPartFocusLeaving(Control part, ControlCoordinator.NumericFocusDisposition disposition,
        Control? nextFocusTarget)
    {
        if (_labelEdit is not { } edit || !ReferenceEquals(edit.Editor, part)) return false;
        if (ReferenceEquals(nextFocusTarget, edit.Editor)) return true;
        CancelLabelEdit();
        return true;
    }

    private void SubmitLabelEdit(ControlCoordinator root, LabelEditSession edit)
    {
        string proposedText = edit.Editor.Text;
        bool editorHadFocus = ReferenceEquals(root.FocusedControlForOwner, edit.Editor);
        if (!ReferenceEquals(_labelEdit, edit)) return;
        CancelLabelEdit();
        root.EnsureCurrentForOwner();
        if (IsDisposed || !Owns(edit.Node)) return;
        RestoreCaptionFocusAfterEdit(root, edit, editorHadFocus);
        _labelEditRequested?.Invoke(this,
            new TreeViewLabelEditRequestedEventArgs(edit.Node, edit.OriginalText, proposedText));
    }

    private void RestoreCaptionFocusAfterEdit(ControlCoordinator root, LabelEditSession edit, bool editorHadFocus)
    {
        if (editorHadFocus && root.IsKeyboardFocusedForOwner && root.FocusedControlForOwner is null &&
            ReferenceEquals(_selectedNode, edit.Node) && IsEnabled && IsCurrentFocusCaption(edit.Caption, edit.Node))
            root.SetKeyboardTarget(edit.Caption);
    }

    private void UpdateLabelEditorPlacement(LabelEditSession edit)
    {
        if (_inputCoordinator is not { } root || edit.Editor.IsDisposed || !Owns(edit.Node) ||
            !_visuals.TryGetValue(edit.Node, out NodeVisuals? visual)) return;
        if (!root.TryGetDisplayBounds(visual.Row, out LogicalBounds projectedRow) ||
            !root.TryGetSourceBoundsForOwner(visual.Row, projectedRow, out LogicalBounds rowBounds)) return;
        LogicalBounds captionContent = root.GetContentBounds(visual.Caption);
        SetLabelEditorGeometry(edit, visual, captionContent, rowBounds.X, rowBounds.Y);
    }

    private bool SetLabelEditorGeometry(LabelEditSession edit, NodeVisuals visual,
        LogicalBounds captionContent, double rowX, double rowY)
    {
        double textOffset = Math.Clamp(
            visual.Caption.LabelEditTextOffset(captionContent.Width, _inputCoordinator?.MeasureTextForOwner),
            0, captionContent.Width);
        double left = captionContent.X - rowX + textOffset;
        double width = Math.Max(1, captionContent.Width - textOffset);
        double top = captionContent.Y - rowY;
        double paddingLeft = 0;
        bool changed = IsDifferent(LayoutProperties.PaddingLeft, paddingLeft) ||
            IsDifferent(LayoutProperties.Left, LayoutInset.Pixels(left)) ||
            IsDifferent(LayoutProperties.Top, LayoutInset.Pixels(top)) ||
            IsDifferent(LayoutProperties.Width, LayoutLength.Pixels(width)) ||
            IsDifferent(LayoutProperties.Height, LayoutLength.Pixels(captionContent.Height));
        if (!changed) return false;

        SetIfChanged(LayoutProperties.PaddingLeft, paddingLeft);
        SetIfChanged(LayoutProperties.Left, LayoutInset.Pixels(left));
        SetIfChanged(LayoutProperties.Top, LayoutInset.Pixels(top));
        SetIfChanged(LayoutProperties.Width, LayoutLength.Pixels(width));
        SetIfChanged(LayoutProperties.Height, LayoutLength.Pixels(captionContent.Height));
        return true;

        bool IsDifferent<T>(StyleProperty<T> property, T value) =>
            !edit.Editor.LocalStyle.TryGet(property, out T current) || !EqualityComparer<T>.Default.Equals(current, value);

        void SetIfChanged<T>(StyleProperty<T> property, T value)
        {
            if (IsDifferent(property, value))
                edit.Editor.LocalStyle.Set(property, value);
        }
    }

    internal override bool ParticipatesInLayoutPreparation => _labelEdit is not null;

    internal override object? PrepareLayoutCandidateAdjustment(BlockLayoutResult? previous, BlockLayoutResult candidate,
        Control? focusedControl, UiElement? physicalOwner, object? physicalToken)
    {
        if (_labelEdit is not { } edit || edit.Editor.IsDisposed ||
            !_visuals.TryGetValue(edit.Node, out NodeVisuals? visual) ||
            !candidate.TryGetDisplayBounds(visual.Row, out LayoutBox rowBounds) ||
            !candidate.TryGetDisplayBounds(visual.Caption, out LayoutBox captionBounds)) return null;

        LabelEditGeometryRollback? rollback = _preparedLabelEditGeometry;
        if (rollback is not null && !ReferenceEquals(rollback.Edit, edit))
            return null;

        if (rollback is null)
        {
            if (!edit.Editor.LocalStyle.TryGet(LayoutProperties.PaddingLeft, out double paddingLeft) ||
                !edit.Editor.LocalStyle.TryGet(LayoutProperties.Left, out LayoutInset left) ||
                !edit.Editor.LocalStyle.TryGet(LayoutProperties.Top, out LayoutInset top) ||
                !edit.Editor.LocalStyle.TryGet(LayoutProperties.Width, out LayoutLength width) ||
                !edit.Editor.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength height))
                return null;

            rollback = new LabelEditGeometryRollback(edit, paddingLeft, left, top, width, height);
        }

        if (!SetLabelEditorGeometry(edit, visual, captionBounds.ContentBox,
                rowBounds.BorderBox.X, rowBounds.BorderBox.Y))
            return null;

        _preparedLabelEditGeometry = rollback;
        return rollback;
    }

    internal override void AcceptPreparedLayout() => _preparedLabelEditGeometry = null;

    internal override void DiscardPreparedLayout()
    {
        if (_preparedLabelEditGeometry is not { } rollback) return;
        _preparedLabelEditGeometry = null;
        if (!ReferenceEquals(_labelEdit, rollback.Edit) || rollback.Edit.Editor.IsDisposed) return;
        rollback.Edit.Editor.LocalStyle.Set(LayoutProperties.PaddingLeft, rollback.PaddingLeft);
        rollback.Edit.Editor.LocalStyle.Set(LayoutProperties.Left, rollback.Left);
        rollback.Edit.Editor.LocalStyle.Set(LayoutProperties.Top, rollback.Top);
        rollback.Edit.Editor.LocalStyle.Set(LayoutProperties.Width, rollback.Width);
        rollback.Edit.Editor.LocalStyle.Set(LayoutProperties.Height, rollback.Height);
    }

    /// <summary>Creates an empty tree with tab navigation enabled and check boxes hidden.</summary>
    public TreeView()
    {
        Tag = "tree-view";
        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _viewport.AddClass("tree-viewport");
        _viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        _viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Visible);
        _viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        _content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _emptyCaption.SetFrameworkThemeFace(false);
        _emptyCaption.CollectionOwner = this;
        _emptyCaption.AddClass("tree-empty");
        _emptyCaption.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _emptyCaption.IsTabStop = true;
        _emptyCaption.SetSemanticNameOverride("Empty tree");
        _content.AddChild(_emptyCaption);
        _viewport.AddChild(_content);
        AddChild(_viewport);
        RefreshEmptyState();
    }

    /// <summary>Gets a read-only snapshot of the root nodes in display order.</summary>
    public IReadOnlyList<TreeNode> Nodes { get { VerifyModelReady(); return Array.AsReadOnly(_nodes.ToArray()); } }
    /// <summary>Finds a node by its key using ordinal comparison.</summary>
    /// <param name="key">The non-blank key to find.</param>
    /// <returns>The matching node, or <see langword="null"/> when no node has that key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> is blank or contains invalid key characters.</exception>
    public TreeNode? FindNode(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        VerifyModelReady();
        try { _ = TreeNode.ValidateKey(key); }
        catch (ArgumentException error) { throw new ArgumentException("The tree node key is invalid.", nameof(key), error); }
        return Find(_nodes);

        TreeNode? Find(IEnumerable<TreeNode> nodes)
        {
            foreach (TreeNode node in nodes)
            {
                if (string.Equals(node.RawKey, key, StringComparison.Ordinal)) return node;
                TreeNode? child = Find(node.MutableNodes);
                if (child is not null) return child;
            }
            return null;
        }
    }
    /// <summary>Gets or sets the selected node.</summary>
    /// <remarks>Setting a descendant expands its collapsed ancestors, from the root down, before raising the selection event. A selected node is revealed when layout permits.</remarks>
    /// <exception cref="ArgumentException">The assigned node is not owned by this tree.</exception>
    public TreeNode? SelectedNode
    {
        get { VerifyModelReady(); return _selectedNode; }
        set
        {
            VerifyModelReady();
            value?.VerifyOwner();
            if (value is not null && !Owns(value)) throw new ArgumentException("The selected node must belong to this tree.", nameof(value));
            if (ReferenceEquals(_selectedNode, value)) return;
            SelectAndExpand(value);
        }
    }

    internal bool TryGetAccessibilityCaption(TreeNode node, out Button caption)
    {
        VerifyModelReady();
        if (Owns(node) && _visuals.TryGetValue(node, out NodeVisuals? visuals) &&
            !visuals.Caption.IsDisposed && visuals.Caption.IsAttached)
        {
            caption = visuals.Caption;
            return true;
        }
        caption = null!;
        return false;
    }
    /// <summary>Gets or sets whether the tree participates in keyboard tab navigation.</summary>
    public bool IsTabStop
    {
        get { VerifyOwnerThread(); return _isTabStop; }
        set { VerifyOwnerThread(); if (_isTabStop == value) return; ++_revision; _isTabStop = value; UpdateTabCandidate(); }
    }
    /// <summary>Gets or sets whether rows display check boxes.</summary>
    /// <remarks>Hiding the check boxes retains each node's <see cref="TreeNode.IsChecked"/> value.</remarks>
    public bool CheckBoxes
    {
        get { VerifyOwnerThread(); return _checkBoxes; }
        set
        {
            VerifyOwnerThread();
            if (_checkBoxes == value) return;
            _checkBoxes = value;
            ++_revision;
            foreach (var pair in _visuals) pair.Value.Caption.CheckState = value ? pair.Key.RawIsChecked : null;
            NotifyChanged(UiChangeKind.Layout);
        }
    }
    /// <summary>Gets the local style of the internal scrolling viewport.</summary>
    public LocalStyle ViewportStyle { get { VerifyOwnerThread(); return _viewport.LocalStyle; } }

    internal bool OwnsViewport(ScrollViewport viewport) => ReferenceEquals(_viewport, viewport) &&
        ReferenceEquals(viewport.Parent, this) && InternalChildren.Count == 1 &&
        ReferenceEquals(InternalChildren[0], viewport) && viewport.InternalChildren.Count == 1 &&
        ReferenceEquals(viewport.InternalChildren[0], _content) && ReferenceEquals(_content.Parent, viewport);

    private bool OwnsFlexAssignedViewport => OwnsViewport(_viewport) &&
        _viewport.LocalStyle.TryGet(LayoutProperties.Height, out LayoutLength height) && height == LayoutLength.Percentage(100);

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

    /// <summary>Raised synchronously after the selected node changes.</summary>
    /// <remarks>Its arguments retain the previous and new node references for that change. No event is raised when the selected node is unchanged.</remarks>
    public event EventHandler<TreeViewSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyOwnerThread(); _selectionChanged += value; }
        remove { VerifyOwnerThread(); _selectionChanged -= value; }
    }
    /// <summary>Raised synchronously after a node's expanded state changes.</summary>
    public event EventHandler<TreeViewExpansionChangedEventArgs>? ExpansionChanged
    {
        add { VerifyOwnerThread(); _expansionChanged += value; }
        remove { VerifyOwnerThread(); _expansionChanged -= value; }
    }
    /// <summary>Raised synchronously after an owned node's check state changes.</summary>
    public event EventHandler<TreeViewNodeCheckedChangedEventArgs>? NodeCheckedChanged
    {
        add { VerifyOwnerThread(); _nodeCheckedChanged += value; }
        remove { VerifyOwnerThread(); _nodeCheckedChanged -= value; }
    }

    /// <summary>Raises <see cref="SelectionChanged"/>.</summary>
    /// <param name="args">The old and new selected nodes.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnSelectionChanged(args)</c> to deliver the public event.</remarks>
    protected virtual void OnSelectionChanged(TreeViewSelectionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _selectionChanged?.Invoke(this, args);
    }

    /// <summary>Raises <see cref="ExpansionChanged"/>.</summary>
    /// <param name="args">The node and its new expanded state.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnExpansionChanged(args)</c> to deliver the public event.</remarks>
    protected virtual void OnExpansionChanged(TreeViewExpansionChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        _expansionChanged?.Invoke(this, args);
    }

    /// <summary>Raises <see cref="NodeCheckedChanged"/>.</summary>
    /// <param name="args">The node and its old and new check states.</param>
    /// <remarks>Override to add behaviour; call <c>base.OnNodeCheckedChanged(args)</c> to deliver the public event.</remarks>
    protected virtual void OnNodeCheckedChanged(TreeViewNodeCheckedChangedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryDeliverEvent(args)) _nodeCheckedChanged?.Invoke(this, args);
    }

    /// <summary>Appends a detached root node.</summary>
    /// <param name="node">The root of the subtree to add.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The node is already attached or has a parent.</exception>
    /// <exception cref="ArgumentException">A key in the incoming subtree duplicates a key already in this tree.</exception>
    public void AddNode(TreeNode node)
    {
        VerifyModelReady();
        InsertNode(_nodes.Count, node);
    }

    /// <summary>Sorts the roots or the immediate children of <paramref name="parent"/>.</summary>
    /// <remarks>The comparison runs on this tree's UI thread. LINQ ordering preserves the original order for equal comparisons. The operation fails if the comparison changes the siblings being sorted or their retained rows.</remarks>
    /// <param name="parent">The parent whose immediate children to sort, or <see langword="null"/> to sort roots.</param>
    /// <param name="comparison">The comparison used to order sibling nodes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="comparison"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parent"/> is not owned by this tree.</exception>
    /// <exception cref="InvalidOperationException">Sorting is already in progress, or a comparison changes the siblings being sorted or their retained rows.</exception>
    public void SortNodes(TreeNode? parent, Comparison<TreeNode> comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        VerifyModelReady();
        if (_isSortingNodes) throw new InvalidOperationException("Tree nodes cannot be sorted from within a sort comparison.");
        if (parent is not null && !Owns(parent))
            throw new ArgumentException("The parent must belong to this tree.", nameof(parent));

        List<TreeNode> siblings = parent?.MutableNodes ?? _nodes;
        if (siblings.Count < 2) return;
        TreeNode[] original = siblings.ToArray();
        _isSortingNodes = true;

        try
        {
            TreeNode[] ordered = original.OrderBy(node => node, Comparer<TreeNode>.Create(comparison)).ToArray();
            VerifyModelReady();
            if (IsDisposed || IsDetaching || (parent is not null && !Owns(parent)) ||
                !siblings.SequenceEqual(original, ReferenceEqualityComparer.Instance))
                throw new InvalidOperationException("The requested tree siblings changed while the sort comparison was running.");
            if (_viewport.IsDisposed || _viewport.IsDetaching || _content.IsDisposed || _content.IsDetaching ||
                InternalChildren.Count != 1 || !ReferenceEquals(InternalChildren[0], _viewport) || !ReferenceEquals(_viewport.Parent, this) ||
                _viewport.InternalChildren.Count != 1 || !ReferenceEquals(_viewport.InternalChildren[0], _content) ||
                !ReferenceEquals(_content.Parent, _viewport))
                throw new InvalidOperationException("The TreeView owned rows changed while the sort comparison was running.");

            UiElement visualParent;
            if (parent is null)
            {
                visualParent = _content;
            }
            else
            {
                if (!_visuals.TryGetValue(parent, out NodeVisuals? parentVisual) || !IsCurrentSortVisual(parent, parentVisual))
                    throw new InvalidOperationException("The TreeView parent row changed while the sort comparison was running.");

                TreeNode? logicalParent = parent.RawParent;
                UiElement owner;
                if (logicalParent is null) owner = _content;
                else if (_visuals.TryGetValue(logicalParent, out NodeVisuals? ownerVisual) &&
                    IsCurrentSortVisual(logicalParent, ownerVisual) &&
                    ownerVisual.Group is TreeGroup ownerGroup && ReferenceEquals(ownerGroup.Owner, this) &&
                    ReferenceEquals(ownerGroup.Node, logicalParent)) owner = ownerGroup;
                else throw new InvalidOperationException("The TreeView parent row changed while the sort comparison was running.");

                int parentIndex = logicalParent is null ? _nodes.IndexOf(parent) : logicalParent.MutableNodes.IndexOf(parent);
                if (parentIndex < 0 || parentIndex >= owner.InternalChildren.Count ||
                    !ReferenceEquals(owner.InternalChildren[parentIndex], parentVisual.Row) || !ReferenceEquals(parentVisual.Row.Parent, owner))
                    throw new InvalidOperationException("The TreeView parent row changed while the sort comparison was running.");
                visualParent = parentVisual.Group;
            }

            for (int i = 0; i < original.Length; i++)
            {
                TreeNode node = original[i];
                if (!ReferenceEquals(node.RawTreeView, this) || !ReferenceEquals(node.RawParent, parent) ||
                    !_visuals.TryGetValue(node, out NodeVisuals? visual) || !IsCurrentSortVisual(node, visual) ||
                    !ReferenceEquals(visual.Row.Parent, visualParent) || i >= visualParent.InternalChildren.Count ||
                    !ReferenceEquals(visualParent.InternalChildren[i], visual.Row))
                    throw new InvalidOperationException("The TreeView sibling rows changed while the sort comparison was running.");
            }
            UiNode[] rows = ordered.Select(node => (UiNode)_visuals[node].Row).ToArray();
            visualParent.ValidateChildPermutation(rows);
            bool unchanged = original.SequenceEqual(ordered, ReferenceEqualityComparer.Instance);
            if (unchanged) return;

            siblings.Clear();
            siblings.AddRange(ordered);
            ++_revision;
            ResetTypeAhead();
            try { visualParent.CommitValidatedChildPermutation(rows); }
            finally { UpdateTabCandidate(); }
        }
        finally { _isSortingNodes = false; }
    }

    private static bool IsCurrentSortVisual(TreeNode node, NodeVisuals visual) =>
        !visual.Row.IsDisposed && !visual.Row.IsDetaching && !visual.Group.IsDisposed && !visual.Group.IsDetaching &&
        visual.Group is TreeGroup group && ReferenceEquals(group.Owner, node.RawTreeView) && ReferenceEquals(group.Node, node) &&
        visual.Row.InternalChildren.Count == 2 && ReferenceEquals(visual.Row.InternalChildren[1], visual.Group) &&
        ReferenceEquals(visual.Group.Parent, visual.Row);
    /// <summary>Inserts a detached subtree among the root nodes.</summary>
    /// <param name="index">The zero-based insertion index, from zero through <see cref="Nodes"/> count.</param>
    /// <param name="node">The detached root of the subtree to insert.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the insertion range.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="node"/> is attached already or has a parent.</exception>
    /// <exception cref="ArgumentException">A key in the incoming subtree duplicates a key in this tree.</exception>
    public void InsertNode(int index, TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        VerifyModelReady(); node.VerifyOwner();
        if ((uint)index > (uint)_nodes.Count) throw new ArgumentOutOfRangeException(nameof(index));
        ValidateDetachedRoot(node);
        TreeNode.ValidateIncomingKeys(node, _nodes, nameof(node));
        bool moveEmptyFocus = _nodes.Count == 0 && HasTreeFocusWithin() &&
            (ReferenceEquals(LogicalFocusedControl(), _emptyCaption) ||
                _focusIntentPending && _focusIntentRequiresTreeFocus && _focusIntentNode is null);
        ++_revision;
        _nodes.Insert(index, node);
        PropagateOwnership(node, this);
        try { CreateVisuals(node, _content, index); }
        catch
        {
            _nodes.Remove(node); PropagateOwnership(node, null); throw;
        }
        RefreshEmptyState();
        if (moveEmptyFocus) RequestFocus(node);
    }
    /// <summary>Removes and detaches a root subtree.</summary>
    /// <param name="node">The root node to remove.</param>
    /// <returns><see langword="true"/> if <paramref name="node"/> was a root of this tree; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    public bool RemoveNode(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        VerifyModelReady(); node.VerifyOwner();
        if (!OwnsRoot(node)) return false;
        RemoveRoot(node);
        return true;
    }
    /// <summary>Removes and detaches every root subtree.</summary>
    /// <remarks>If a node was selected, the selection is cleared and a selection-change event is raised after the tree is updated.</remarks>
    public void ClearNodes()
    {
        VerifyModelReady();
        if (_nodes.Count == 0) return;
        if (_labelEdit is not null) CancelLabelEdit();
        TreeNode? previous = _selectedNode;
        bool focusAffected = HasTreeFocusWithin();
        ++_revision;
        foreach (TreeNode node in _nodes.ToArray())
        {
            if (_visuals.TryGetValue(node, out var visual) && visual.Row.Parent is UiElement parent)
            { parent.RemoveChild(visual.Row); visual.Row.Dispose(); }
            RemoveVisualMappings(node);
            node.RawParent = null;
            PropagateOwnership(node, null);
        }
        _nodes.Clear();
        CancelFocusIntentIfTargetReleased();
        SetSelectionIdentity(null);
        SetRevealRequest(false);
        RefreshEmptyState();
        if (focusAffected) FocusSurvivor(null);
        if (previous is not null) RaiseSelection(previous, null);
    }
    /// <summary>Requests that the selected node be brought into the visible viewport.</summary>
    /// <remarks>The request is applied when current layout is available. It has no effect when there is no selected node.</remarks>
    public void RevealSelectedNode()
    {
        VerifyModelReady();
        if (_selectedNode is null) return;
        SetRevealRequest(true);
        ++_revision;
        NotifyChanged(UiChangeKind.Layout);
    }

    internal ScrollViewport ScrollViewport { get { VerifyOwnerThread(); return _viewport; } }
    internal bool Owns(TreeNode node) => ReferenceEquals(node.RawTreeView, this) && IsDescendant(node);
    internal bool IsFocusIntentTargetValid(TreeNode? node)
    {
        if (node is null) return _nodes.Count == 0 && !_emptyCaption.IsDisposed && ReferenceEquals(_emptyCaption.Parent, _content);
        if (!Owns(node) || !_visuals.ContainsKey(node)) return false;
        for (TreeNode? parent = node.RawParent; parent is not null; parent = parent.RawParent)
            if (!parent.RawExpanded) return false;
        return true;
    }
    internal long Revision => _revision;
    internal override long FocusModelRevision => Revision;
    internal override bool IsFocusModelCurrent(long modelRevision, long lifecycleRevision) => Revision == modelRevision;
    internal override bool IsCompositeFocusOwnerEnabled() => !IsDisposed && IsEnabled;
    internal override bool IsLogicalFocusOwnerEnabled(bool isCurrentRootMember) =>
        isCurrentRootMember && !IsDisposed && IsEnabled;
    internal override void BindInputCoordinator(ControlCoordinator root)
    {
        if (ReferenceEquals(_inputCoordinator, root) && _inputCoordinatorAttachment == AttachmentVersion) return;
        if (_inputCoordinator is not null)
            throw new InvalidOperationException("The TreeView is already bound to another control coordinator.");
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
        if (root.CanApplyImmediateInputFocus) _ = ReconcileFocusIntent(root, afterLayout: false);
    }

    internal override FocusReconciliationResult ReconcileOrdinaryFocusIntent(ControlCoordinator root, Control source,
        long sourceAttachment, ControlCoordinator.MenuInputState passAuthority, bool afterLayout,
        bool inputCancellationCompleted)
    {
        if (!ReferenceEquals(root.FocusedControlForOwner, source) || root.FocusedAttachmentVersion != sourceAttachment ||
            !root.IsMenuInputStateCurrent(passAuthority)) return FocusReconciliationResult.Superseded;
        return ReconcileFocusIntent(root, afterLayout, source, sourceAttachment, passAuthority);
    }

    private FocusReconciliationResult ReconcileFocusIntent(ControlCoordinator root, bool afterLayout,
        Control? source = null, long sourceAttachment = 0, ControlCoordinator.MenuInputState passAuthority = default)
    {
        if (!_focusIntentPending) return FocusReconciliationResult.Continue;
        TreeNode? node = _focusIntentNode;
        long generation = _focusIntentGeneration, attachment = _focusIntentAttachment;
        long keyboardRevision = _focusIntentKeyboardRevision;
        bool requiresTreeFocus = _focusIntentRequiresTreeFocus;
        if (IsDisposed || AttachmentVersion != attachment || !IsFocusIntentTargetValid(node) ||
            !requiresTreeFocus || !root.IsCurrentInputFocusOwner(this, keyboardRevision) || !root.IsInputFocusOwnerEligible(this))
        {
            ClearFocusIntent(generation, attachment);
            return FocusReconciliationResult.Continue;
        }

        Control? target = FocusIntentTarget(node);
        if (target is null || target.IsDisposed || !IsCurrentFocusIntentTarget(target, node))
        {
            ClearFocusIntent(generation, attachment);
            return FocusReconciliationResult.Continue;
        }

        if (!root.IsInputFocusTargetEligible(this, target))
        {
            if (!afterLayout) return FocusReconciliationResult.PreserveExactFocus;
            ClearFocusIntent(generation, attachment);
            return FocusReconciliationResult.Continue;
        }

        if (!root.HasInputFocusPlacement(target))
        {
            if (!afterLayout) return FocusReconciliationResult.PreserveExactFocus;
            ClearFocusIntent(generation, attachment);
            return FocusReconciliationResult.Continue;
        }

        long targetAttachment = target.AttachmentVersion;
        if (source is not null && (!root.IsMenuInputStateCurrent(passAuthority) ||
            !ReferenceEquals(root.FocusedControlForOwner, source) || root.FocusedAttachmentVersion != sourceAttachment))
            return FocusReconciliationResult.Superseded;
        bool IntentCurrent() => !IsDisposed && AttachmentVersion == attachment &&
            _focusIntentPending && _focusIntentGeneration == generation && _focusIntentAttachment == attachment &&
            _focusIntentKeyboardRevision == keyboardRevision && _focusIntentRequiresTreeFocus &&
            ReferenceEquals(_focusIntentNode, node) && IsFocusIntentTargetValid(node) &&
            target.AttachmentVersion == targetAttachment && !target.IsDisposed && IsCurrentFocusIntentTarget(target, node);
        bool focused = root.TryApplyInputOwnerFocus(target, IntentCurrent);
        if (IntentCurrent() && root.IsInputFocusTarget(target)) ClearFocusIntent(generation, attachment);
        if (!afterLayout && root.IsMenuInputStateCurrent(passAuthority) && source is not null &&
            ReferenceEquals(root.FocusedControlForOwner, source) && root.FocusedAttachmentVersion == sourceAttachment)
            return FocusReconciliationResult.PreserveExactFocus;
        return focused || root.IsInputFocusTarget(target) || source is null ||
            ReferenceEquals(root.FocusedControlForOwner, source) && root.FocusedAttachmentVersion == sourceAttachment
            ? FocusReconciliationResult.Continue : FocusReconciliationResult.Superseded;
    }

    internal override void RevealPendingInputTarget(ControlCoordinator root)
    {
        if (!_revealRequested || !root.CanProcessInputReveal || _selectedNode is not { } node) return;
        if (!Owns(node)) { SetRevealRequest(false); return; }
        Button? target = Caption(node);
        if (target is null || target.IsDisposed || !root.IsInputFocusTargetEligible(this, target) ||
            !root.HasInputFocusPlacement(target) || !root.HasCompletedInputPlacement(target)) return;

        long generation = _revealGeneration, revision = _revision, attachment = AttachmentVersion, targetAttachment = target.AttachmentVersion;
        if (!TakeRevealRequest(generation, revision, attachment, node)) return;
        bool IsCurrent() => !IsDisposed && IsEnabled && AttachmentVersion == attachment && _revision == revision &&
            _revealGeneration == generation && ReferenceEquals(_selectedNode, node) && Owns(node) &&
            target.AttachmentVersion == targetAttachment && !target.IsDisposed &&
            IsCurrentFocusCaption(target, node) && root.IsInputFocusTargetEligible(this, target);
        root.BringControlIntoView(target, IsCurrent);
    }

    private void SetRevealRequest(bool requested)
    {
        _revealRequested = requested;
        unchecked { _revealGeneration++; }
    }

    private bool TakeRevealRequest(long generation, long revision, long attachment, TreeNode node)
    {
        if (!_revealRequested || _revealGeneration != generation || _revision != revision ||
            AttachmentVersion != attachment || !ReferenceEquals(_selectedNode, node) || !Owns(node)) return false;
        _revealRequested = false;
        return true;
    }

    internal KeyboardState? CaptureKeyboardState(Button button) =>
        TryGetOwnedButton(button, out TreeNode? node, out bool disclosure)
            ? new(this, button, node, disclosure, _selectedNode, _revision, AttachmentVersion, button.AttachmentVersion)
            : null;
    internal bool IsCurrentKeyboardState(KeyboardState state) => ReferenceEquals(state.Owner, this) &&
        !IsDisposed && !state.Button.IsDisposed && _revision == state.Revision && AttachmentVersion == state.AttachmentVersion &&
        state.Button.AttachmentVersion == state.ButtonAttachment && ReferenceEquals(_selectedNode, state.SelectedNode) &&
        TryGetOwnedButton(state.Button, out TreeNode? node, out bool disclosure) && ReferenceEquals(node, state.Node) && disclosure == state.Disclosure;
    internal bool HandleKeyboardNavigation(Button button, EditorKey key) =>
        TryGetOwnedButton(button, out _, out _) && Navigate(key);
    internal bool SupportsPageNavigation(KeyboardState state, bool shift, bool control) =>
        IsCurrentKeyboardState(state) && !shift && !control;
    internal void PageNavigate(KeyboardState state, bool forward, BlockLayoutResult? layout)
    { if (IsCurrentKeyboardState(state)) PageNavigate(forward, layout, state.SelectedNode); }
    internal bool SupportsActivation(KeyboardState state) => IsCurrentKeyboardState(state) && HasActivationHandler;
    internal void RequestActivation(KeyboardState state) { if (SupportsActivation(state)) RequestActivation(state.Node); }
    internal override bool HandleFocusedKey(ControlCoordinator root, Control focusedPart, EditorKey key, bool repeat,
        bool shift, bool control, bool alt, bool super, bool shortcut)
    {
        if (_labelEdit is { } edit && ReferenceEquals(focusedPart, edit.Editor))
        {
            if (key == EditorKey.Enter)
            {
                if (!repeat && !shift && !control && !alt && !super && !shortcut)
                    SubmitLabelEdit(root, edit);
                return true;
            }
            if (key == EditorKey.Escape)
            {
                if (!repeat && !shift && !control && !alt && !super && !shortcut)
                {
                    bool editorHadFocus = ReferenceEquals(root.FocusedControlForOwner, edit.Editor);
                    CancelLabelEdit();
                    root.EnsureCurrentForOwner();
                    if (!IsDisposed && Owns(edit.Node))
                        RestoreCaptionFocusAfterEdit(root, edit, editorHadFocus);
                }
                return true;
            }
            return false;
        }

        if (focusedPart is Button candidateButton && TryGetOwnedButton(candidateButton, out _, out bool disclosure) && !disclosure &&
            key == EditorKey.F2 && !repeat && !shift && !control && !alt && !super && !shortcut && _labelEditEnabled &&
            _selectedNode is { } selected && ReferenceEquals(Caption(selected), candidateButton)) return BeginLabelEdit(selected);
        if (focusedPart is not Button button || !TryGetOwnedButton(button, out _, out _)) return false;
        if (key == EditorKey.Enter)
        {
            if (!root.IsCollectionNavigationEntryAvailableForOwner(button) || shift || control || alt || super ||
                CaptureKeyboardState(button) is not { } activation ||
                !SupportsActivation(activation)) return false;
            ControlCoordinator.FocusedKeyStamp focusStamp = root.CaptureFocusedKeyStampForOwner(button, captureDisable: true);
            root.EnsureCurrentForOwner();
            if (!root.IsFocusedKeyStampCurrentForOwner(focusStamp, requireFocusTarget: true) ||
                !IsCurrentKeyboardState(activation) || !root.IsInputFocusOwnerEligible(this) ||
                !SupportsActivation(activation)) return true;
            if (!repeat)
            {
                if (!root.TryAdvanceInputRevision()) return true;
                RequestActivation(activation);
            }
            return true;
        }
        if ((key is EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End or EditorKey.Left or EditorKey.Right) &&
            !root.IsCollectionNavigationEntryAvailableForOwner(button)) return false;
        if (key is not (EditorKey.Up or EditorKey.Down or EditorKey.Home or EditorKey.End or EditorKey.Left or EditorKey.Right) ||
            shift || control || alt) return false;
        root.EnsureCurrentForOwner();
        if (!root.IsTreeInputCurrent(this, button)) return true;
        HandleKeyboardNavigation(button, key);
        return true;
    }
    internal override bool HandleCollectionPageNavigation(ControlCoordinator root, Control focused, bool forward,
        bool shift, bool control)
    {
        if (!root.IsCollectionNavigationEntryAvailableForOwner(focused) || !root.IsInputFocusOwnerEligible(this) ||
            focused is not Button button || CaptureKeyboardState(button) is not { } state ||
            !SupportsPageNavigation(state, shift, control)) return false;
        ControlCoordinator.CollectionPageNavigationStamp stamp =
            root.CaptureCollectionPageNavigationStampForOwner(this, button);
        root.EnsureCurrentForOwner();
        if (!IsCurrentKeyboardState(state) || !root.IsInputFocusOwnerEligible(this) ||
            !root.TryReserveCollectionPageNavigationForOwner(stamp, this, button, out BlockLayoutResult? layout)) return true;
        PageNavigate(state, forward, layout);
        return true;
    }
    internal readonly record struct KeyboardState(TreeView Owner, Button Button, TreeNode? Node, bool Disclosure,
        TreeNode? SelectedNode, long Revision, long AttachmentVersion, long ButtonAttachment);
    internal Button? Caption(TreeNode node) => _visuals.TryGetValue(node, out var visual) ? visual.Caption : null;
    internal bool HasActivationHandler => _activationRequested is not null;
    internal void RequestActivation(TreeNode? node)
    {
        VerifyModelReady();
        if (node is not null && !Owns(node)) return;
        _activationRequested?.Invoke(this, node);
    }
    internal Button EmptyCaption => _emptyCaption;
    internal void ClearFocusIntent(long generation, long attachment)
    {
        if (_focusIntentPending && _focusIntentGeneration == generation && _focusIntentAttachment == attachment)
        { _focusIntentPending = false; _focusIntentNode = null; }
    }
    internal bool IsSelected(TreeNode node) => ReferenceEquals(_selectedNode, node);
    internal bool IsCurrentFocusCaption(Button caption, TreeNode? node)
    {
        if (IsDisposed || caption.IsDisposed || caption.OwnerThreadId != OwnerThreadId ||
            _viewport.OwnerThreadId != OwnerThreadId || _content.OwnerThreadId != OwnerThreadId ||
            _viewport.IsDisposed || _content.IsDisposed ||
            InternalChildren.Count != 1 || !ReferenceEquals(InternalChildren[0], _viewport) || !ReferenceEquals(_viewport.Parent, this) ||
            _viewport.InternalChildren.Count != 1 || !ReferenceEquals(_viewport.InternalChildren[0], _content) ||
            !ReferenceEquals(_content.Parent, _viewport)) return false;
        if (node is null)
            return _nodes.Count == 0 && ReferenceEquals(caption, _emptyCaption) && ReferenceEquals(caption.Parent, _content);
        if (!IsFocusIntentTargetValid(node) || !_visuals.TryGetValue(node, out NodeVisuals? visual) ||
            !ReferenceEquals(visual.Caption, caption) || !ReferenceEquals(node.RawTreeView, this) ||
            visual.Buttons.OwnerThreadId != OwnerThreadId || visual.Row.OwnerThreadId != OwnerThreadId ||
            visual.Group.OwnerThreadId != OwnerThreadId || visual.Disclosure.OwnerThreadId != OwnerThreadId ||
            !ReferenceEquals(caption.Parent, visual.Buttons) ||
            visual.Buttons.InternalChildren.Count != 2 || !ReferenceEquals(visual.Buttons.InternalChildren[0], visual.Disclosure) ||
            !ReferenceEquals(visual.Buttons.InternalChildren[1], visual.Caption) ||
            !IsCurrentRowChildren(visual) || !ReferenceEquals(visual.Buttons.Parent, visual.Row) ||
            !ReferenceEquals(visual.Group.Parent, visual.Row)) return false;
        UiElement expectedRowOwner = node.RawParent is { } parent && _visuals.TryGetValue(parent, out NodeVisuals? parentVisual)
            ? parentVisual.Group : _content;
        return expectedRowOwner.OwnerThreadId == OwnerThreadId && ReferenceEquals(visual.Row.Parent, expectedRowOwner);
    }

    internal Control? FocusIntentTarget(TreeNode? node) => node is not null && _labelEdit is { } edit &&
        ReferenceEquals(edit.Node, node) ? edit.Editor : node is null ? _emptyCaption : Caption(node);

    internal bool IsCurrentFocusIntentTarget(Control target, TreeNode? node)
    {
        if (target is TextBox editor && _labelEdit is { } edit && ReferenceEquals(edit.Editor, editor) &&
            ReferenceEquals(edit.Node, node) && !editor.IsDisposed && _visuals.TryGetValue(edit.Node, out NodeVisuals? visual) &&
            ReferenceEquals(editor.Parent, visual.Row))
            return IsCurrentFocusCaption(edit.Caption, node);
        return target is Button button && IsCurrentFocusCaption(button, node);
    }

    private bool IsCurrentRowChildren(NodeVisuals visual)
    {
        if (_labelEdit is { } edit && ReferenceEquals(edit.Node.RawTreeView, this) &&
            _visuals.TryGetValue(edit.Node, out NodeVisuals? activeVisual) && ReferenceEquals(activeVisual, visual))
            return visual.Row.InternalChildren.Count == 3 && ReferenceEquals(visual.Row.InternalChildren[0], visual.Buttons) &&
                ReferenceEquals(visual.Row.InternalChildren[1], edit.Editor) && ReferenceEquals(visual.Row.InternalChildren[2], visual.Group) &&
                ReferenceEquals(edit.Editor.Parent, visual.Row);

        return visual.Row.InternalChildren.Count == 2 && ReferenceEquals(visual.Row.InternalChildren[0], visual.Buttons) &&
            ReferenceEquals(visual.Row.InternalChildren[1], visual.Group);
    }
    internal override bool TryChooseFocusPart(Control? current, Func<Control, Func<bool>, bool> choose)
    {
        static bool IsFocusPart(Control control, TreeNode? node, TreeView tree) =>
            tree.IsCurrentFocusIntentTarget(control, node);

        if (_labelEdit is { } active && ReferenceEquals(current, active.Editor) &&
            choose(active.Editor, () => IsFocusPart(active.Editor, active.Node, this))) return true;
        if (current is Button currentButton && !currentButton.IsDisposed && currentButton.OwnerThreadId == OwnerThreadId && currentButton.IsAttached &&
            TryGetOwnedButton(currentButton, out TreeView currentOwner, out TreeNode? currentNode, out bool currentDisclosure) &&
            ReferenceEquals(currentOwner, this) && !currentDisclosure && IsFocusPart(current, currentNode, this) &&
            choose(current, () => IsFocusPart(current, currentNode, this))) return true;
        TreeNode? selected = SelectedNode;
        if (selected is not null && IsFocusIntentTargetValid(selected))
        {
            if (_labelEdit is { } edit && ReferenceEquals(edit.Node, selected) && !edit.Editor.IsDisposed && edit.Editor.IsAttached &&
                choose(edit.Editor, () => IsFocusPart(edit.Editor, selected, this))) return true;
            Button? caption = Caption(selected);
            if (caption is not null && !caption.IsDisposed && caption.OwnerThreadId == OwnerThreadId && caption.IsAttached &&
                choose(caption, () => IsFocusPart(caption, selected, this))) return true;
        }
        foreach (TreeNode node in VisibleNodes())
        {
            Button? caption = Caption(node);
            if (caption is not null && !caption.IsDisposed && caption.OwnerThreadId == OwnerThreadId && caption.IsAttached &&
                choose(caption, () => IsFocusPart(caption, node, this))) return true;
        }
        if (Nodes.Count == 0)
        {
            Button empty = EmptyCaption;
            if (choose(empty, () => IsCurrentFocusCaption(empty, null) && ReferenceEquals(EmptyCaption, empty))) return true;
        }
        return true;
    }
    internal Button TabCandidate
    {
        get
        {
            TreeNode? candidate = GetTabCandidateNode();
            return candidate is null ? _emptyCaption : _visuals[candidate].Caption;
        }
    }
    private TreeNode? GetTabCandidateNode()
    {
        if (_selectedNode is { } selected && Owns(selected))
        {
            bool ancestorsExpanded = true;
            for (TreeNode? parent = selected.RawParent; parent is not null; parent = parent.RawParent)
            {
                if (parent.RawExpanded) continue;
                ancestorsExpanded = false;
                break;
            }
            if (ancestorsExpanded) return selected;
        }
        return _nodes.FirstOrDefault();
    }
    internal void ResetTypeAhead()
    {
        _typeAheadPrefix = string.Empty;
        _typeAheadTimestamp = 0;
        _typeAheadCandidates = [];
        _typeAheadAncestorStamp = [];
        _typeAheadAttachment = AttachmentVersion;
        _typeAheadDisableRevision = DisableRevision;
    }

    internal void TypeAhead(string text)
    {
        VerifyModelReady();
        if (!TypeAheadText.IsValidInput(text))
        {
            ResetTypeAhead();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (!TryCaptureTypeAheadAncestors(out TypeAheadAncestorStamp[] ancestorStamp))
        {
            ResetTypeAhead();
            return;
        }
        List<TreeNode> visible = VisibleNodes();
        ancestorStamp = CaptureVisibleCaptionStamps(visible, ancestorStamp);
        int selectedIndex = visible.FindIndex(node => ReferenceEquals(node, _selectedNode));
        var eligibleCandidates = new List<TreeNode>();
        int start = 0;
        for (int index = 0; index < visible.Count; index++)
        {
            TreeNode node = visible[index];
            if (!IsTypeAheadCandidateEligible(node)) continue;
            eligibleCandidates.Add(node);
            if (index <= selectedIndex) start++;
        }
        TreeNode[] candidates = eligibleCandidates.ToArray();
        bool continuing = _typeAheadPrefix.Length != 0 &&
            now - _typeAheadTimestamp < Stopwatch.Frequency &&
            _typeAheadAttachment == AttachmentVersion &&
            _typeAheadDisableRevision == DisableRevision &&
            HasSameTypeAheadAncestors(_typeAheadAncestorStamp, ancestorStamp) &&
            _typeAheadCandidates.SequenceEqual(candidates, ReferenceEqualityComparer.Instance);
        string nextPrefix = TypeAheadText.NextPrefix(_typeAheadPrefix, text, continuing);

        TreeNode? match = null;
        for (int offset = 0; offset < candidates.Length; offset++)
        {
            TreeNode candidate = candidates[(start + offset) % candidates.Length];
            if (candidate.RawText.StartsWith(nextPrefix, StringComparison.OrdinalIgnoreCase))
            {
                match = candidate;
                break;
            }
        }

        _typeAheadPrefix = nextPrefix;
        _typeAheadTimestamp = now;
        _typeAheadCandidates = candidates;
        _typeAheadAncestorStamp = ancestorStamp;
        _typeAheadAttachment = AttachmentVersion;
        _typeAheadDisableRevision = DisableRevision;
        if (match is null) return;
        if (!ReferenceEquals(match, _selectedNode)) SelectedNode = match;
        else RevealSelectedNode();
    }

    private bool IsTypeAheadCandidateEligible(TreeNode node) =>
        Owns(node) && _visuals.TryGetValue(node, out NodeVisuals? visual) && !visual.Caption.IsDisposed &&
        IsEligibleElementPath(visual.Caption);

    private bool IsEligibleElementPath(UiElement element)
    {
        bool foundTree = false;
        for (UiNode? current = element; current is not null;)
        {
            if (current.IsDisposed || current.IsDetaching || current is not UiElement item || !item.IsEnabled)
                return false;
            if (item.StoredDisplay == LayoutDisplay.None) return false;
            if (item.StoredVisibility != VisibilityMode.Visible) return false;
            if (ReferenceEquals(item, this)) foundTree = true;
            if (item is UiRoot) return foundTree;
            current = current.Parent;
        }
        return false;
    }

    private bool TryCaptureTypeAheadAncestors(out TypeAheadAncestorStamp[] stamps)
    {
        var result = new List<TypeAheadAncestorStamp>();
        for (UiNode? current = this; current is not null;)
        {
            if (current.IsDisposed || current.IsDetaching || current is not UiElement item || !item.IsEnabled)
            {
                stamps = [];
                return false;
            }
            bool hidden = item.StoredDisplay == LayoutDisplay.None || item.StoredVisibility != VisibilityMode.Visible;
            if (hidden)
            {
                stamps = [];
                return false;
            }
            result.Add(new(item, item.AttachmentVersion, item.DisableRevision, item.DragEligibilityRevision, false));
            if (item is UiRoot)
            {
                TypeAheadAncestorStamp rootStamp = result[^1];
                result[^1] = rootStamp with { IsPathEnd = true };
                stamps = result.ToArray();
                return true;
            }
            current = current.Parent;
        }
        stamps = [];
        return false;
    }

    private TypeAheadAncestorStamp[] CaptureVisibleCaptionStamps(List<TreeNode> visible, TypeAheadAncestorStamp[] ownerStamps)
    {
        var result = new List<TypeAheadAncestorStamp>(ownerStamps);
        foreach (TreeNode node in visible)
        {
            if (!_visuals.TryGetValue(node, out NodeVisuals? visual)) continue;
            int pathStart = result.Count;
            for (UiNode? current = visual.Caption; current is not null;)
            {
                if (current is not UiElement item) break;
                result.Add(new(item, item.AttachmentVersion, item.DisableRevision, item.DragEligibilityRevision, false));
                if (ReferenceEquals(item, this) || item.IsDisposed || item.IsDetaching) break;
                current = item.Parent;
            }
            if (result.Count > pathStart)
            {
                TypeAheadAncestorStamp pathEnd = result[^1];
                result[^1] = pathEnd with { IsPathEnd = true };
            }
        }
        return result.ToArray();
    }

    private static bool HasSameTypeAheadAncestors(TypeAheadAncestorStamp[] previous, TypeAheadAncestorStamp[] current)
    {
        if (previous.Length != current.Length) return false;
        for (int index = 0; index < previous.Length; index++)
        {
            TypeAheadAncestorStamp left = previous[index];
            TypeAheadAncestorStamp right = current[index];
            if (!ReferenceEquals(left.Element, right.Element) || left.AttachmentVersion != right.AttachmentVersion ||
                left.DisableRevision != right.DisableRevision || left.DragEligibilityRevision != right.DragEligibilityRevision || left.IsPathEnd != right.IsPathEnd)
                return false;
        }
        return true;
    }
    internal bool Navigate(EditorKey key)
    {
        VerifyModelReady();
        List<TreeNode> visible = VisibleNodes();
        if (visible.Count == 0) return false;
        TreeNode current = FocusedNode() ?? _selectedNode ?? visible[0];
        if (key == EditorKey.Right && current.MutableNodes.Count != 0 && !current.RawExpanded)
        { SetExpanded(current, true); return true; }
        if (key == EditorKey.Left && current.RawExpanded && current.MutableNodes.Count != 0)
        { SetExpanded(current, false); return true; }
        int index = visible.FindIndex(node => ReferenceEquals(node, current));
        TreeNode? target = key switch
        {
            EditorKey.Up when index > 0 => visible[index - 1],
            EditorKey.Down when index >= 0 && index + 1 < visible.Count => visible[index + 1],
            EditorKey.Home => visible[0],
            EditorKey.End => visible[^1],
            EditorKey.Right when current.RawExpanded && current.MutableNodes.Count != 0 => current.MutableNodes[0],
            EditorKey.Left when current.RawParent is not null => current.RawParent,
            _ => null
        };
        if (target is not null)
        {
            if (!ReferenceEquals(target, _selectedNode)) SelectedNode = target;
            else { RequestFocus(target); RevealSelectedNode(); }
        }
        return true;
    }
    internal void PageNavigate(bool forward, BlockLayoutResult? layout, TreeNode? expectedSelectedSource)
    {
        VerifyModelReady();
        if (!ReferenceEquals(_selectedNode, expectedSelectedSource)) return;
        ResetTypeAhead();
        if (layout is null || !layout.TryGetDisplayBounds(_viewport, out LayoutBox viewportBox) ||
            !double.IsFinite(viewportBox.ContentBox.Height) || viewportBox.ContentBox.Height <= 0) return;

        List<TreeNode> displayOrder = VisibleNodes();
        var rows = new List<(TreeNode Node, int Index, double CentreY)>();
        for (int index = 0; index < displayOrder.Count; index++)
        {
            TreeNode node = displayOrder[index];
            if (!IsTypeAheadCandidateEligible(node)) continue;
            Button? caption = Caption(node);
            if (caption is null || !layout.TryGetDisplayBounds(caption, out LayoutBox captionBox)) continue;
            LogicalBounds bounds = captionBox.BorderBox;
            double centreY = bounds.Y + bounds.Height / 2;
            if (!double.IsFinite(bounds.Y) || !double.IsFinite(bounds.Height) || bounds.Height <= 0 || !double.IsFinite(centreY)) continue;
            rows.Add((node, index, centreY));
        }
        if (rows.Count == 0) return;

        TreeNode? focused = FocusedNode();
        int anchorIndex = -1;
        if (focused is not null && displayOrder.Contains(focused, ReferenceEqualityComparer.Instance) && IsTypeAheadCandidateEligible(focused))
        {
            anchorIndex = rows.FindIndex(row => ReferenceEquals(row.Node, focused));
            if (anchorIndex < 0) return;
        }
        if (anchorIndex < 0 && expectedSelectedSource is { } selected && displayOrder.Contains(selected, ReferenceEqualityComparer.Instance) &&
            IsTypeAheadCandidateEligible(selected))
        {
            anchorIndex = rows.FindIndex(row => ReferenceEquals(row.Node, selected));
            if (anchorIndex < 0) return;
        }
        if (anchorIndex < 0) anchorIndex = 0;
        (TreeNode Node, int Index, double CentreY) anchor = rows[anchorIndex];
        double targetY = anchor.CentreY + (forward ? viewportBox.ContentBox.Height : -viewportBox.ContentBox.Height);
        if (!double.IsFinite(targetY)) return;

        (TreeNode Node, int Index, double CentreY)? target = null;
        double closestDistance = double.PositiveInfinity;
        for (int index = forward ? 0 : rows.Count - 1; forward ? index < rows.Count : index >= 0; index += forward ? 1 : -1)
        {
            var candidate = rows[index];
            if (forward ? candidate.Index <= anchor.Index : candidate.Index >= anchor.Index) continue;
            double distance = Math.Abs(candidate.CentreY - targetY);
            if (!double.IsFinite(distance) || distance >= closestDistance) continue;
            target = candidate;
            closestDistance = distance;
        }
        if (target is not { } destinationTarget) return;
        TreeNode destination = destinationTarget.Node;
        if (!ReferenceEquals(destination, _selectedNode)) SelectedNode = destination;
        else RevealSelectedNode();
    }

    internal bool TryGetNode(Button button, out TreeNode? node, out bool disclosure)
    {
        if (ReferenceEquals(_emptyCaption, button))
        {
            node = null;
            disclosure = false;
            return true;
        }
        if (_nodesByButton.TryGetValue(button, out NodeButton mapping))
        {
            node = mapping.Node;
            disclosure = mapping.IsDisclosure;
            return true;
        }
        node = null; disclosure = false; return false;
    }
    internal bool TryGetOwnedButton(Button button, out TreeNode? node, out bool disclosure)
    {
        if (button.IsDisposed || !ReferenceEquals(button.CollectionOwner, this))
        { node = null; disclosure = false; return false; }
        for (UiNode? current = button; current is not null; current = current.Parent)
            if (ReferenceEquals(current, this)) return TryGetNode(button, out node, out disclosure);
        node = null; disclosure = false; return false;
    }
    internal override void RecordLogicalFocus(Control control)
    {
        VerifyOwnerThread();
        if (control is not Button button || !TryGetNode(button, out TreeNode? node, out _)) return;
        _hasLogicalFocus = true;
        _logicalFocusedNode = node;
        _logicalFocusedControl = button;
    }
    internal override void ClearLogicalFocus()
    {
        VerifyOwnerThread();
        _hasLogicalFocus = false;
        _logicalFocusedNode = null;
        _logicalFocusedControl = null;
    }
    internal override void ResetLogicalFocusTypeAhead() => ResetTypeAhead();
    internal override bool IsTypeAheadFocusCandidate(Control focused, bool rootEligible)
    {
        bool eligible = rootEligible && focused is Button button && TryGetOwnedButton(button, out _, out _);
        if (!eligible) ResetTypeAhead();
        return eligible;
    }
    internal override void RouteTypeAheadText(Control focused, string text)
    {
        if (focused is Button button && TryGetOwnedButton(button, out _, out _)) TypeAhead(text);
    }
    internal static bool TryGetOwnedButton(Button button, out TreeView tree, out TreeNode? node, out bool disclosure)
    {
        if (button.CollectionOwner is TreeView owner && owner.TryGetOwnedButton(button, out node, out disclosure))
        { tree = owner; return true; }
        tree = null!; node = null; disclosure = false; return false;
    }
    private void BeginPointerCapture(long identity, Button button, OwnedButtonPressStart start)
    {
        if (!TryGetOwnedButton(button, out TreeNode? node, out bool disclosure)) return;
        bool toggleIntent = _checkBoxes && node is not null && !disclosure && (!start.Pointer ||
            start.X is double x && start.Y is double y && start.Coordinator is { } coordinator &&
            CheckMarkerGeometry.Bounds(coordinator.GetContentBounds(button)).Contains(x, y));
        _pointerCapture = new(identity, button, node, disclosure, start.Pointer, _revision, AttachmentVersion,
            button.AttachmentVersion, _selectedNode, _checkBoxes, node?.IsChecked ?? false, toggleIntent);
    }
    private void ClearPointerCapture() => _pointerCapture = null;
    private void RetirePointerCapture(long identity, PointerCapture capture)
    {
        if (capture.PressIdentity == identity && ReferenceEquals(_pointerCapture, capture)) _pointerCapture = null;
    }
    private bool IsCurrentPointerCapture(PointerCapture capture, Button? button, bool ownerInRoot, bool ownerEnabled)
    {
        if (IsDisposed || button is null || !ReferenceEquals(button, capture.Row) || button.IsDisposed ||
            AttachmentVersion != capture.OwnerAttachment || _revision != capture.Revision || !ownerInRoot || !ownerEnabled ||
            !TryGetOwnedButton(button, out TreeNode? node, out bool disclosure) ||
            !ReferenceEquals(node, capture.Node) || disclosure != capture.Disclosure) return false;
        return capture.Node is null || capture.Disclosure ||
            button.AttachmentVersion == capture.RowAttachment && _checkBoxes == capture.CheckBoxes &&
            capture.Node.IsChecked == capture.Checked;
    }
    private bool IsPointerCheckAdmissionCurrent(PointerCapture capture, Button row) =>
        ReferenceEquals(row, capture.Row) && capture.Node is { } node && !capture.Disclosure &&
        !IsDisposed && !row.IsDisposed && AttachmentVersion == capture.OwnerAttachment &&
        _revision == capture.Revision && _checkBoxes == capture.CheckBoxes &&
        ReferenceEquals(_selectedNode, capture.Selection) && Owns(node) && node.IsChecked == capture.Checked &&
        row.AttachmentVersion == capture.RowAttachment && TryGetOwnedButton(row, out TreeNode? mapped, out bool disclosure) &&
        ReferenceEquals(mapped, node) && !disclosure;
    private bool CompletePointerCheckAfterSelection(PointerCapture capture)
    {
        if (capture.Node is not { } node || capture.Disclosure || IsDisposed || capture.Row.IsDisposed ||
            AttachmentVersion != capture.OwnerAttachment ||
            _revision != unchecked(capture.Revision + (ReferenceEquals(capture.Selection, node) ? 0 : 1)) ||
            !_checkBoxes || !ReferenceEquals(_selectedNode, node) || !Owns(node) || node.IsChecked != capture.Checked ||
            capture.Row.AttachmentVersion != capture.RowAttachment ||
            !TryGetOwnedButton(capture.Row, out TreeNode? mapped, out bool disclosure) ||
            !ReferenceEquals(mapped, node) || disclosure) return false;
        node.IsChecked = !capture.Checked;
        return true;
    }
    internal override object? BeginOwnedButtonPress(Button button, long identity, OwnedButtonPressStart start)
    {
        if (!TryGetOwnedButton(button, out _, out _)) return null;
        BeginPointerCapture(identity, button, start);
        return _pointerCapture;
    }
    internal override object? CaptureOwnedButtonReleaseState(Button button, long identity, object receipt) =>
        receipt is PointerCapture original && original.PressIdentity == identity && ReferenceEquals(original.Row, button) &&
        _pointerCapture is { } current && ReferenceEquals(current, original) && current.PressIdentity == identity && ReferenceEquals(current.Row, button)
            ? current : null;
    internal override bool IsOwnedButtonPressCurrent(Button button, long identity, object receipt) =>
        receipt is PointerCapture original && original.PressIdentity == identity && ReferenceEquals(original.Row, button) &&
        _pointerCapture is { } current && ReferenceEquals(current, original) && current.PressIdentity == identity && ReferenceEquals(current.Row, button) &&
        IsCurrentPointerCapture(current, button, ownerInRoot: true, ownerEnabled: IsEnabled);
    internal override bool IsOwnedButtonCheckMarkerHit(Button button, long identity, object receipt,
        ControlCoordinator coordinator, double x, double y) =>
        receipt is PointerCapture capture && capture.PressIdentity == identity && ReferenceEquals(capture.Row, button) &&
        capture.ToggleIntent && capture.CheckBoxes && !capture.Disclosure && capture.Node is not null &&
        CheckMarkerGeometry.Bounds(coordinator.GetContentBounds(button)).Contains(x, y);
    internal override void ClearOwnedButtonPress(Button button, long identity, object receipt)
    {
        if (receipt is PointerCapture original && ReferenceEquals(original.Row, button))
            RetirePointerCapture(identity, original);
    }
    internal override void CompleteOwnedButtonPress(ControlCoordinator root, Button button, long identity,
        object releaseSnapshot, object? releaseEligibility, bool activate, Func<bool> activationCurrent,
        ControlCoordinator.InputOwner owner, long attachment, long focusRevision, long retiredInput,
        long retiredInteraction, ControlCoordinator.DisableRevisionStamp? disableStamp,
        double? releaseX, double? releaseY, bool checkMarkerReleased)
    {
        if (releaseSnapshot is not PointerCapture capture || capture.PressIdentity != identity || !ReferenceEquals(capture.Row, button)) return;

        bool dispatch = activate && activationCurrent();
        bool checkAdmitted = dispatch && capture.ToggleIntent && capture.CheckBoxes && !capture.Disclosure && capture.Node is not null &&
            (!capture.Pointer || checkMarkerReleased) && IsPointerCheckAdmissionCurrent(capture, button);
        RetirePointerCapture(identity, capture);
        if (!dispatch) return;

        button.DispatchClick();
        if (checkAdmitted && root.RefreshOwnedButtonCheckboxCompletion(disableStamp) &&
            root.IsOwnedButtonRetiredInputCurrent(owner, button, attachment, retiredInteraction, retiredInput,
                focusRevision, disableStamp) && button.CollectionOwner is { IsDisposed: false } &&
            root.IsOwnedButtonControlEnabled(button) && root.IsOwnedButtonSettledRowCurrent(button))
            CompletePointerCheckAfterSelection(capture);
    }
    internal override UiElement? ResolveOwnedButtonLogicalFocusTarget(Button button) =>
        TryGetOwnedButton(button, out _, out _) ? this : null;
    internal override bool OwnsInputPart(Control part)
    {
        if (part is Button button) return TryGetOwnedButton(button, out _, out _);
        return part is TextBox editor && _labelEdit is { } edit && ReferenceEquals(edit.Editor, editor) &&
            !editor.IsDisposed && _visuals.TryGetValue(edit.Node, out NodeVisuals? visual) &&
            ReferenceEquals(editor.Parent, visual.Row);
    }
    internal override UiElement? ResolveOwnedButtonInputFocusTarget(Button button) =>
        TryGetOwnedButton(button, out TreeNode? node, out bool disclosure) && disclosure && node is not null
            ? Caption(node)
            : button;
    internal override bool CanFocusOwnedButton(Button button) =>
        !TryGetOwnedButton(button, out _, out bool disclosure) || !disclosure;
    internal override Control ResolveOwnedButtonTabTarget(Button button) =>
        TryGetOwnedButton(button, out _, out _) ? TabCandidate : button;
    internal override bool IsOwnedButtonMenuBarHeaderCandidate(Button button) =>
        !TryGetOwnedButton(button, out _, out _);
    internal override bool IsOwnedButtonFormDefaultCandidate(Button button) =>
        !TryGetOwnedButton(button, out _, out _);
    internal override bool IsOwnedButtonSemanticallyActivatable(Button button) =>
        TryGetOwnedButton(button, out TreeNode? node, out _) && node is not null;
    internal override bool IsOwnedButtonEnabled(Button button) => TryGetOwnedButton(button, out _, out _) && IsEnabled;
    private bool TryGetOwnedButtonFrameworkStateDefaults(Button button, out FrameworkStateDefaults defaults)
    {
        if (TryGetOwnedButton(button, out TreeNode? node, out bool disclosure))
        {
            bool selected = node is not null && IsSelected(node);
            defaults = new FrameworkStateDefaults(
                disclosure ? null : FrameworkStyleDefaults.TreeCaptionMinWidth,
                !ControlEnabledState.IsEnabled(button) || !IsEnabled ? FrameworkStyleDefaults.TreeDisabledForeground
                : disclosure ? FrameworkStyleDefaults.TreeDisclosureForeground
                : selected ? FrameworkStyleDefaults.TreeSelectedForeground : FrameworkStyleDefaults.TreeCaptionForeground,
                !ControlEnabledState.IsEnabled(button) || !IsEnabled ? FrameworkStyleDefaults.TreeDisabledBackground
                : disclosure ? FrameworkStyleDefaults.TreeDisclosureBackground
                : selected ? FrameworkStyleDefaults.TreeSelectedBackground : FrameworkStyleDefaults.TreeCaptionBackground);
            return true;
        }
        defaults = default;
        return false;
    }
    internal static bool TryGetOwnedGroup(UiElement group, out TreeView tree)
    {
        if (!group.IsDisposed && group is TreeGroup owned && !owned.Owner.IsDisposed &&
            owned.Owner._visuals.TryGetValue(owned.Node, out NodeVisuals? visual) && ReferenceEquals(visual.Group, group))
        { tree = owned.Owner; return true; }
        tree = null!; return false;
    }
    internal void OnNodeTextChanged(TreeNode node)
    {
        if (!Owns(node)) return;
        if (_labelEdit is { } edit && ReferenceEquals(edit.Node, node)) CancelLabelEdit();
        ++_revision;
        if (_visuals.TryGetValue(node, out var visual)) visual.Caption.Caption = node.RawText;
    }
    internal void OnNodeIconChanged(TreeNode node, bool hadIcon, bool hasIcon)
    {
        if (!Owns(node)) return;
        ++_revision;
        if (hadIcon != hasIcon) AdjustIconNodeCount(hasIcon ? 1 : -1);
        if (_visuals.TryGetValue(node, out NodeVisuals? visual)) visual.Caption.Icon = node.RawIcon;
    }
    internal void OnNodeCheckedChanged(TreeNode node, bool oldValue, bool newValue)
    {
        if (!Owns(node)) return;
        EventHandler<TreeViewNodeCheckedChangedEventArgs>? handler = _nodeCheckedChanged;
        TreeViewNodeCheckedChangedEventArgs args = new(node, oldValue, newValue);
        ++_revision;
        if (_checkBoxes && _visuals.TryGetValue(node, out var visual)) visual.Caption.CheckState = newValue;
        NotifyChanged(UiChangeKind.State);
        DispatchEvent(args, OnNodeCheckedChanged, () => handler?.Invoke(this, args));
    }
    internal void SetExpanded(TreeNode node, bool expanded)
    {
        VerifyModelReady();
        if (!Owns(node)) throw new InvalidOperationException("The node no longer belongs to this tree.");
        if (node.RawExpanded == expanded) return;
        if (!expanded && _labelEdit is { } edit && IsDescendantOrSelf(edit.Node, node)) CancelLabelEdit();
        long attachmentVersion = AttachmentVersion;
        TreeNode? focusedBefore = FocusedNode();
        bool focusAffected = !expanded && focusedBefore is not null && IsDescendantOf(focusedBefore, node);
        node.RawExpanded = expanded;
        ++_revision;
        TreeNode? oldSelection = _selectedNode;
        long selectionRevision = _selectionRevision;
        bool promoteSelection = false;
        if (_visuals.TryGetValue(node, out var visual))
        {
            ApplyExpansionClass(visual, expanded);
            if (!expanded && _selectedNode is { } selected && IsDescendantOf(selected, node))
            {
                promoteSelection = true;
                SetSelectionIdentity(node);
                selectionRevision = _selectionRevision;
                UpdateTabCandidate();
            }
        }
        bool requestFocus = focusAffected && !promoteSelection || promoteSelection && HasTreeFocusWithin();
        if (requestFocus) RequestFocus(node);
        RaiseExpansion(node, expanded);
        if (promoteSelection && IsCurrentSelectionNotification(node, attachmentVersion, selectionRevision))
            RaiseSelection(oldSelection, node);
    }
    internal void InsertChild(TreeNode parent, int index, TreeNode node)
    {
        VerifyModelReady();
        if (!Owns(parent)) throw new InvalidOperationException("The parent no longer belongs to this tree.");
        if ((uint)index > (uint)parent.MutableNodes.Count) throw new ArgumentOutOfRangeException(nameof(index));
        ValidateDetachedRoot(node);
        TreeNode.ValidateIncomingKeys(node, _nodes, nameof(node));
        ++_revision;
        parent.MutableNodes.Insert(index, node); node.RawParent = parent; PropagateOwnership(node, this);
        try { CreateVisuals(node, _visuals[parent].Group, index); }
        catch
        {
            parent.MutableNodes.Remove(node); node.RawParent = null; PropagateOwnership(node, null); throw;
        }
        if (_visuals.TryGetValue(parent, out var parentVisual)) ApplyExpansionClass(parentVisual, parent.RawExpanded);
        UpdateTabCandidate();
    }
    internal bool RemoveChild(TreeNode parent, TreeNode node)
    {
        VerifyModelReady();
        if (!Owns(parent) || !ReferenceEquals(node.RawParent, parent)) return false;
        RemoveSubtree(node, parent.MutableNodes);
        return true;
    }
    internal void ClearChildren(TreeNode parent)
    {
        VerifyModelReady();
        if (!Owns(parent)) throw new InvalidOperationException("The parent no longer belongs to this tree.");
        if (parent.MutableNodes.Count == 0) return;
        if (_labelEdit is { } edit && parent.MutableNodes.Any(child => IsDescendantOrSelf(edit.Node, child))) CancelLabelEdit();
        TreeNode? previous = _selectedNode;
        TreeNode? focused = FocusedNode();
        bool selectedRemoved = previous is not null && parent.MutableNodes.Any(node => IsDescendantOrSelf(previous, node));
        bool focusRemoved = focused is not null && parent.MutableNodes.Any(node => IsDescendantOrSelf(focused, node));
        ++_revision;
        foreach (TreeNode child in parent.MutableNodes.ToArray())
        {
            if (_visuals.TryGetValue(child, out var visual) && visual.Row.Parent is UiElement rowParent)
            { rowParent.RemoveChild(visual.Row); visual.Row.Dispose(); }
            RemoveVisualMappings(child);
            child.RawParent = null;
            PropagateOwnership(child, null);
        }
        parent.MutableNodes.Clear();
        if (_visuals.TryGetValue(parent, out var parentVisual)) ApplyExpansionClass(parentVisual, parent.RawExpanded);
        if (selectedRemoved)
        {
            SetSelectionIdentity(parent);
            SetRevealRequest(true);
        }
        CancelFocusIntentIfTargetReleased();
        UpdateTabCandidate();
        if (focusRemoved) FocusSurvivor(parent);
        if (selectedRemoved && !ReferenceEquals(previous, parent)) RaiseSelection(previous, parent);
    }

    private void RemoveRoot(TreeNode node) => RemoveSubtree(node, _nodes);

    private void RemoveSubtree(TreeNode node, List<TreeNode> siblings)
    {
        if (_labelEdit is { } edit && IsDescendantOrSelf(edit.Node, node)) CancelLabelEdit();
        var visible = VisibleNodes();
        int oldIndex = visible.FindIndex(item => ReferenceEquals(item, node));
        TreeNode? oldParent = node.RawParent;
        bool selectedInSubtree = _selectedNode is { } selected && IsDescendantOrSelf(selected, node);
        TreeNode? survivor = selectedInSubtree ? FindSelectionSurvivor(node, visible, oldIndex) : _selectedNode;
        TreeNode? focused = FocusedNode();
        bool focusAffected = focused is not null && IsDescendantOrSelf(focused, node);
        TreeNode? focusSurvivor = focusAffected ? FindSelectionSurvivor(node, visible, oldIndex) : focused;
        TreeNode? previousSelection = _selectedNode;
        ++_revision;
        siblings.Remove(node);
        node.RawParent = null;
        if (_visuals.TryGetValue(node, out var visual) && visual.Row.Parent is UiElement rowParent)
        { rowParent.RemoveChild(visual.Row); visual.Row.Dispose(); }
        RemoveVisualMappings(node);
        PropagateOwnership(node, null);
        if (oldParent is not null && _visuals.TryGetValue(oldParent, out var parentVisual)) ApplyExpansionClass(parentVisual, oldParent.RawExpanded);
        RefreshEmptyState();
        if (selectedInSubtree)
        {
            SetSelectionIdentity(survivor);
            SetRevealRequest(survivor is not null);
        }
        CancelFocusIntentIfTargetReleased();
        UpdateTabCandidate();
        if (focusAffected) FocusSurvivor(focusSurvivor);
        if (selectedInSubtree && !ReferenceEquals(previousSelection, survivor)) RaiseSelection(previousSelection, survivor);
    }

    private void CreateVisuals(TreeNode node, UiElement parent, int index)
    {
        var row = new UiElement(); row.AddClass("tree-row");
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var buttons = new UiElement(); buttons.AddClass("tree-row-buttons");
        buttons.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        var disclosure = new Button(node.MutableNodes.Count == 0 ? "" : node.RawExpanded ? "▾" : "▸")
        { IsTreeDisclosure = true };
        disclosure.AddClass(Button.ButtonArtworkRoleClassName);
        disclosure.CollectionOwner = this;
        disclosure.SetFrameworkThemeFace(false);
        disclosure.AddClass("tree-disclosure"); disclosure.IsTabStop = false;
        disclosure.LocalStyle.Set(LayoutProperties.Display, node.MutableNodes.Count == 0 ? LayoutDisplay.None : LayoutDisplay.Block);
        var caption = new Button(node.RawText); caption.CollectionOwner = this; caption.SetFrameworkThemeFace(false); caption.AddClass("tree-caption"); caption.IsTabStop = false;
        caption.ReserveIconSlot = _iconNodeCount != 0;
        caption.Icon = node.RawIcon;
        caption.CheckState = _checkBoxes ? node.RawIsChecked : null;
        var group = new TreeGroup(this, node); group.AddClass("tree-group");
        disclosure.OwnerClick += (_, _) => SetExpanded(node, !node.RawExpanded);
        caption.OwnerClick += (_, _) => { if (Owns(node)) SelectedNode = node; };
        buttons.AddChild(disclosure); buttons.AddChild(caption); row.AddChild(buttons); row.AddChild(group);
        var visual = new NodeVisuals(row, buttons, disclosure, caption, group);
        try
        {
            _visuals.Add(node, visual);
            _nodesByButton.Add(disclosure, new NodeButton(node, IsDisclosure: true));
            _nodesByButton.Add(caption, new NodeButton(node, IsDisclosure: false));
            parent.InsertChild(Math.Min(index, parent.InternalChildren.Count), row);
            for (int i = 0; i < node.MutableNodes.Count; i++) CreateVisuals(node.MutableNodes[i], group, i);
            ApplyExpansionClass(visual, node.RawExpanded);
        }
        catch
        {
            RemoveVisualMappings(node);
            if (row.Parent is UiElement rowParent) rowParent.RemoveChild(row);
            row.Dispose();
            throw;
        }
    }

    private void RemoveVisualMappings(TreeNode node)
    {
        foreach (TreeNode child in node.MutableNodes) RemoveVisualMappings(child);
        if (_visuals.Remove(node, out NodeVisuals? visual))
        {
            _nodesByButton.Remove(visual.Disclosure);
            _nodesByButton.Remove(visual.Caption);
        }
    }

    private void AdjustIconNodeCount(int change)
    {
        int previous = _iconNodeCount;
        _iconNodeCount = checked(previous + change);
        if (_iconNodeCount < 0) throw new InvalidOperationException("Tree icon count became negative.");
        if ((previous == 0) == (_iconNodeCount == 0)) return;
        if (IsDisposed) return;
        bool reserve = _iconNodeCount != 0;
        foreach (NodeVisuals visual in _visuals.Values) visual.Caption.ReserveIconSlot = reserve;
    }

    private void ApplyExpansionClass(NodeVisuals visual, bool expanded)
    {
        bool hasChildren = visual.Group.InternalChildren.Count != 0;
        visual.Disclosure.Caption = hasChildren ? expanded ? "▾" : "▸" : string.Empty;
        visual.Disclosure.LocalStyle.Set(LayoutProperties.Display, hasChildren ? LayoutDisplay.Block : LayoutDisplay.None);
        bool currently = visual.Row.Classes.Contains("tree-expanded", StringComparer.Ordinal);
        if (expanded != currently) { if (expanded) visual.Row.AddClass("tree-expanded"); else visual.Row.RemoveClass("tree-expanded"); }
        bool disclosureExpanded = visual.Disclosure.Classes.Contains("tree-disclosure-expanded", StringComparer.Ordinal);
        if (expanded != disclosureExpanded)
        {
            if (expanded) visual.Disclosure.AddClass("tree-disclosure-expanded");
            else visual.Disclosure.RemoveClass("tree-disclosure-expanded");
        }
        visual.Group.LocalStyle.Set(LayoutProperties.Display, hasChildren && expanded ? LayoutDisplay.Block : LayoutDisplay.None);
    }

    private void RefreshEmptyState()
    {
        bool empty = _nodes.Count == 0;
        var already = _emptyCaption.Parent is not null;
        if (empty && !already) _content.InsertChild(0, _emptyCaption);
        else if (!empty && already) _content.RemoveChild(_emptyCaption);
        UpdateTabCandidate();
    }

    private void UpdateTabCandidate()
    {
        if (_emptyCaption.IsDisposed || _content.IsDisposed) return;
        TreeNode? candidateNode = GetTabCandidateNode();
        _emptyCaption.IsTabStop = _isTabStop && _nodes.Count == 0;
        foreach (var pair in _visuals)
        {
            bool candidate = ReferenceEquals(pair.Key, candidateNode);
            bool editing = _labelEdit is { } edit && ReferenceEquals(edit.Node, pair.Key);
            pair.Value.Caption.IsTabStop = _isTabStop && candidate && !editing;
            pair.Value.Disclosure.IsTabStop = false;
            if (editing) _labelEdit!.Editor.IsTabStop = _isTabStop;
            bool selected = ReferenceEquals(pair.Key, _selectedNode);
            bool marked = pair.Value.Caption.Classes.Contains("tree-selected", StringComparer.Ordinal);
            if (marked != selected) { if (selected) pair.Value.Caption.AddClass("tree-selected"); else pair.Value.Caption.RemoveClass("tree-selected"); }
        }
    }

    private void SelectAndExpand(TreeNode? next)
    {
        if (_labelEdit is { } edit && !ReferenceEquals(edit.Node, next)) CancelLabelEdit();
        long attachmentVersion = AttachmentVersion;
        TreeNode? previous = _selectedNode;
        var ancestors = new Stack<TreeNode>();
        if (next is not null)
            for (TreeNode? parent = next.RawParent; parent is not null; parent = parent.RawParent)
                if (!parent.RawExpanded) ancestors.Push(parent);
        TreeNode[] changed = ancestors.ToArray();
        if (next is null) CancelFocusIntent();
        ++_revision;
        foreach (TreeNode ancestor in changed)
        {
            ancestor.RawExpanded = true;
            if (_visuals.TryGetValue(ancestor, out var visual)) ApplyExpansionClass(visual, true);
        }
        SetSelectionIdentity(next);
        long selectionRevision = _selectionRevision;
        SetRevealRequest(next is not null);
        UpdateTabCandidate();
        if (HasTreeFocusWithin() && next is not null) RequestFocus(next);
        foreach (TreeNode ancestor in changed)
        {
            RaiseExpansion(ancestor, true);
            if (IsDisposed) return;
        }
        if (IsCurrentSelectionNotification(next, attachmentVersion, selectionRevision))
            RaiseSelection(previous, next);
    }

    private void SetSelectionIdentity(TreeNode? selected)
    {
        if (ReferenceEquals(_selectedNode, selected)) return;
        _selectedNode = selected;
        _selectionRevision = unchecked(_selectionRevision + 1);
    }

    private bool IsCurrentSelectionNotification(TreeNode? selected, long attachmentVersion, long selectionRevision) =>
        !IsDisposed && !IsDetaching && AttachmentVersion == attachmentVersion && _selectionRevision == selectionRevision &&
        ReferenceEquals(_selectedNode, selected) && (selected is null || Owns(selected));


    private void RaiseExpansion(TreeNode node, bool expanded)
    {
        OnExpansionChanged(new TreeViewExpansionChangedEventArgs(node, expanded));
    }
    private void RaiseSelection(TreeNode? oldNode, TreeNode? newNode)
    {
        OnSelectionChanged(new TreeViewSelectionChangedEventArgs(oldNode, newNode));
    }

    internal List<TreeNode> VisibleNodes()
    {
        var result = new List<TreeNode>();
        void Visit(IEnumerable<TreeNode> nodes)
        {
            foreach (TreeNode node in nodes) { result.Add(node); if (node.RawExpanded) Visit(node.MutableNodes); }
        }
        Visit(_nodes); return result;
    }
    private TreeNode? FindSelectionSurvivor(TreeNode removed, List<TreeNode> visible, int oldIndex)
    {
        if (removed.RawParent is { } parent && Owns(parent)) return parent;
        int next = oldIndex + 1;
        while (next < visible.Count && IsDescendantOrSelf(visible[next], removed)) next++;
        if (next < visible.Count) return visible[next];
        return oldIndex > 0 ? visible[Math.Min(oldIndex - 1, visible.Count - 1)] : null;
    }
    private void FocusSurvivor(TreeNode? node) => RequestFocus(node);
    private void RequestFocus(TreeNode? node)
    {
        _focusIntentPending = true;
        _focusIntentNode = node;
        _focusIntentGeneration++;
        _focusIntentAttachment = AttachmentVersion;
        if (_inputCoordinator is { } root)
        {
            _focusIntentKeyboardRevision = root.InputFocusRevision;
            _focusIntentRequiresTreeFocus = root.IsCurrentInputFocusOwner(this, _focusIntentKeyboardRevision);
            ApplyPendingInputFocus(root);
        }
    }
    private void CancelFocusIntent()
    {
        _focusIntentPending = false;
        _focusIntentNode = null;
        _focusIntentGeneration++;
    }
    private void CancelFocusIntentIfTargetReleased()
    {
        if (_focusIntentPending && _focusIntentNode is { } node && !Owns(node)) CancelFocusIntent();
    }
    private TreeNode? FocusedNode()
    {
        if (_inputCoordinator is not null) return _hasLogicalFocus ? _logicalFocusedNode : null;
        foreach (var pair in _visuals)
            if (pair.Value.Caption.IsFocused || pair.Value.Disclosure.IsFocused) return pair.Key;
        return null;
    }
    private Button? LogicalFocusedControl() => _inputCoordinator is not null
        ? _hasLogicalFocus && _logicalFocusedControl is { IsDisposed: false } ? _logicalFocusedControl : null
        : _emptyCaption.IsFocused ? _emptyCaption : _visuals.Values.FirstOrDefault(visual =>
            visual.Caption.IsFocused || visual.Disclosure.IsFocused)?.Caption;
    private bool HasTreeFocusWithin() => _inputCoordinator is not null
        ? _hasLogicalFocus
        : _emptyCaption.IsFocused || _visuals.Values.Any(visual => visual.Caption.IsFocused || visual.Disclosure.IsFocused);
    private void ValidateDetachedRoot(TreeNode node)
    {
        if (node.RawParent is not null || node.RawTreeView is not null)
            throw new InvalidOperationException("A tree node must be removed before it can be inserted elsewhere.");
    }
    private bool OwnsRoot(TreeNode node) => _nodes.Contains(node, ReferenceEqualityComparer.Instance) && ReferenceEquals(node.RawTreeView, this);
    private bool IsDescendant(TreeNode node) { for (TreeNode? current = node; current is not null; current = current.RawParent) if (OwnsRoot(current)) return true; return false; }
    private static bool IsDescendantOf(TreeNode node, TreeNode ancestor) { for (TreeNode? current = node.RawParent; current is not null; current = current.RawParent) if (ReferenceEquals(current, ancestor)) return true; return false; }
    private static bool IsDescendantOrSelf(TreeNode node, TreeNode ancestor) => ReferenceEquals(node, ancestor) || IsDescendantOf(node, ancestor);
    private void PropagateOwnership(TreeNode node, TreeView? owner)
    {
        TreeView? previous = node.RawTreeView;
        if (!ReferenceEquals(previous, owner) && node.RawIcon is not null)
        {
            if (ReferenceEquals(owner, this)) AdjustIconNodeCount(1);
            else if (ReferenceEquals(previous, this)) AdjustIconNodeCount(-1);
        }
        node.RawTreeView = owner;
        foreach (TreeNode child in node.MutableNodes) PropagateOwnership(child, owner);
    }

    internal override void OnEnabledChanged(bool previous, bool current)
    {
        if (previous && !current) CancelLabelEdit();
        base.OnEnabledChanged(previous, current);
    }

    internal override void OnDetaching()
    {
        CancelLabelEdit();
        ResetTypeAhead(); SetRevealRequest(false);
        if (_inputCoordinator is { } root)
            UnbindInputCoordinator(root, _inputCoordinatorAttachment);
        else if (_focusIntentPending)
            CancelFocusIntent();
        ++_revision;
        _hasLogicalFocus = false; _logicalFocusedNode = null; _logicalFocusedControl = null;
        ClearPointerCapture();
        base.OnDetaching();
    }

    internal override void ReleaseOwnedResources()
    {
        CancelLabelEdit();
        ResetTypeAhead();
        SetRevealRequest(false);
        if (_inputCoordinator is { } root)
            UnbindInputCoordinator(root, _inputCoordinatorAttachment);
        else if (_focusIntentPending)
            CancelFocusIntent();
        _selectionChanged = null; _expansionChanged = null; _nodeCheckedChanged = null; _labelEditRequested = null;
        _hasLogicalFocus = false; _logicalFocusedNode = null; _logicalFocusedControl = null;
        ClearPointerCapture();
        foreach (TreeNode node in _nodes) PropagateOwnership(node, null);
        foreach (NodeVisuals visual in _visuals.Values)
        {
            DisposeDetached(visual.Row);
            DisposeDetached(visual.Buttons);
            DisposeDetached(visual.Disclosure);
            DisposeDetached(visual.Caption);
            DisposeDetached(visual.Group);
        }
        if (!_emptyCaption.IsDisposed && !_emptyCaption.OwnerThreadId.HasValue && _emptyCaption.Parent is null) _emptyCaption.Dispose();
        _nodesByButton.Clear(); _visuals.Clear(); _nodes.Clear(); SetSelectionIdentity(null);
        base.ReleaseOwnedResources();

        static void DisposeDetached(UiElement element)
        {
            if (!element.IsDisposed && !element.OwnerThreadId.HasValue && element.Parent is null) element.Dispose();
        }
    }

    private readonly record struct TypeAheadAncestorStamp(UiElement Element, long AttachmentVersion, long DisableRevision, long DragEligibilityRevision, bool IsPathEnd);
    private sealed record NodeVisuals(UiElement Row, UiElement Buttons, Button Disclosure, Button Caption, UiElement Group);
    private sealed class TreeGroup(TreeView owner, TreeNode node) : UiElement
    {
        internal TreeView Owner { get; } = owner;
        internal TreeNode Node { get; } = node;
    }
    private readonly record struct NodeButton(TreeNode Node, bool IsDisclosure);
}
