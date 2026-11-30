using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Gubb.Controls;

/// <summary>A retained, single-selection tree built from Gubb controls.</summary>
public sealed partial class TreeView : UiElement
{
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
    private int _iconNodeCount;
    private long _revision;
    private long _selectionRevision;
    private bool _isSortingNodes;
    private bool _sortInvalidated;
    private bool _revealRequested;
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
    internal Action<TreeView, TreeNode?>? FocusRequested { get; set; }
    internal Func<TreeView, bool>? HasLogicalFocus { get; set; }
    internal Func<TreeView, TreeNode?>? GetLogicalFocusedNode { get; set; }
    internal Func<TreeView, Button?>? GetLogicalFocusedControl { get; set; }
    internal void SetActivationHandler(Action<TreeView, TreeNode?>? callback)
    { VerifyTreeThread(); _activationRequested = callback; }

    public TreeView()
    {
        Tag = "tree-view";
        LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _viewport.AddClass("tree-viewport");
        _viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        _viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(240));
        _viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Visible);
        _viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        _viewport.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
        _viewport.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
        _viewport.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
        _viewport.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        _content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _emptyCaption.SetFrameworkThemeFace(false);
        _emptyCaption.AddClass("tree-empty");
        _emptyCaption.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        _emptyCaption.IsTabStop = true;
        _emptyCaption.SetSemanticNameOverride("Empty tree");
        _content.Add(_emptyCaption);
        _viewport.Add(_content);
        Add(_viewport);
        RefreshEmptyState();
    }

    public IReadOnlyList<TreeNode> Nodes { get { VerifyModelReady(); return Array.AsReadOnly(_nodes.ToArray()); } }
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
    public bool IsTabStop
    {
        get { VerifyTreeThread(); return _isTabStop; }
        set { VerifyTreeThread(); if (_isTabStop == value) return; ++_revision; _isTabStop = value; UpdateTabCandidate(); }
    }
    public bool CheckBoxes
    {
        get { VerifyTreeThread(); return _checkBoxes; }
        set
        {
            VerifyTreeThread();
            if (_checkBoxes == value) return;
            _checkBoxes = value;
            ++_revision;
            foreach (var pair in _visuals) pair.Value.Caption.CheckState = value ? pair.Key.RawIsChecked : null;
            NotifyChanged(UiChangeKind.Layout);
        }
    }
    public LocalStyle ViewportStyle { get { VerifyTreeThread(); return _viewport.LocalStyle; } }

    public event EventHandler<TreeViewSelectionChangedEventArgs>? SelectionChanged
    {
        add { VerifyTreeThread(); _selectionChanged += value; }
        remove { VerifyTreeThread(); _selectionChanged -= value; }
    }
    public event EventHandler<TreeViewExpansionChangedEventArgs>? ExpansionChanged
    {
        add { VerifyTreeThread(); _expansionChanged += value; }
        remove { VerifyTreeThread(); _expansionChanged -= value; }
    }
    public event EventHandler<TreeViewNodeCheckedChangedEventArgs>? NodeCheckedChanged
    {
        add { VerifyTreeThread(); _nodeCheckedChanged += value; }
        remove { VerifyTreeThread(); _nodeCheckedChanged -= value; }
    }

    public void AddNode(TreeNode node)
    {
        VerifyModelReady();
        InsertNode(_nodes.Count, node);
    }

    /// <summary>Sorts the roots or the immediate children of <paramref name="parent"/>.</summary>
    public void SortNodes(TreeNode? parent, Comparison<TreeNode> comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        VerifyModelReady();
        if (_isSortingNodes)
        {
            _sortInvalidated = true;
            throw new InvalidOperationException("Tree nodes cannot be sorted from within a sort comparison.");
        }
        if (parent is not null && !Owns(parent))
            throw new ArgumentException("The parent must belong to this tree.", nameof(parent));

        List<TreeNode> siblings = parent?.MutableNodes ?? _nodes;
        if (siblings.Count < 2) return;
        ValidateOwnedTreeStructure();
        UiElement visualParent = parent is null ? _content : _visuals[parent].Group;
        TreeNode[] original = siblings.ToArray();
        long revision = _revision;
        long attachment = AttachmentVersion;
        VisualStructureStamp[] structure = CaptureVisualStructure();
        _isSortingNodes = true;
        _sortInvalidated = false;

        void EnsureCurrent()
        {
            bool current = !_sortInvalidated && !IsDisposed && !IsDetaching && _revision == revision &&
                AttachmentVersion == attachment && (parent is null || Owns(parent)) &&
                siblings.SequenceEqual(original, ReferenceEqualityComparer.Instance) &&
                VisualStructureMatches(structure);
            if (!current) throw new InvalidOperationException("The tree changed while the sort comparison was running.");
        }

        try
        {
            TreeNode[] ordered = original
                .OrderBy(node => node, Comparer<TreeNode>.Create(Compare))
                .ToArray();

            EnsureCurrent();

            var rows = ordered.Select(node => (UiNode)_visuals[node].Row).ToArray();
            visualParent.ValidateChildPermutation(rows);
            bool unchanged = original.SequenceEqual(ordered, ReferenceEqualityComparer.Instance);
            if (unchanged) return;

            siblings.Clear();
            siblings.AddRange(ordered);
            ++_revision;
            ResetTypeAhead();
            try { visualParent.CommitChildPermutation(rows); }
            finally { UpdateTabCandidate(); }
        }
        finally { _isSortingNodes = false; _sortInvalidated = false; }

        int Compare(TreeNode left, TreeNode right)
        {
            EnsureCurrent();
            int result = comparison(left, right);
            EnsureCurrent();
            return result;
        }
    }

    private VisualStructureStamp[] CaptureVisualStructure()
    {
        var stamps = new List<VisualStructureStamp>();
        void Visit(UiNode node)
        {
            stamps.Add(new(node, node.Parent, node.AttachmentVersion, node.ChildStructureRevision));
            foreach (UiNode child in node.InternalChildren) Visit(child);
        }
        Visit(this);
        return stamps.ToArray();
    }

    private bool VisualStructureMatches(VisualStructureStamp[] expected)
    {
        foreach (VisualStructureStamp stamp in expected)
            if (stamp.Node.IsDisposed || stamp.Node.IsDetaching ||
                !ReferenceEquals(stamp.Node.Parent, stamp.Parent) ||
                stamp.Node.AttachmentVersion != stamp.AttachmentVersion ||
                stamp.Node.ChildStructureRevision != stamp.ChildStructureRevision) return false;
        return true;
    }

    private void ValidateOwnedTreeStructure()
    {
        static void Require(bool condition)
        {
            if (!condition) throw new InvalidOperationException("The TreeView retained hierarchy is not in a sortable state.");
        }

        static bool Live(UiNode node) => !node.IsDisposed && !node.IsDetaching;
        Require(Live(this) && Live(_viewport) && Live(_content) && Live(_emptyCaption));
        Require(InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], _viewport) &&
            ReferenceEquals(_viewport.Parent, this));
        Require(_viewport.InternalChildren.Count == 1 && ReferenceEquals(_viewport.InternalChildren[0], _content) &&
            ReferenceEquals(_content.Parent, _viewport));
        Require(_visuals.Count == CountNodes(_nodes));
        Require(_nodesByButton.Count == _visuals.Count * 2);
        if (_nodes.Count == 0)
            Require(_content.InternalChildren.Count == 1 && ReferenceEquals(_content.InternalChildren[0], _emptyCaption) &&
                ReferenceEquals(_emptyCaption.Parent, _content));
        else
        {
            Require(_emptyCaption.Parent is null && _content.InternalChildren.Count == _nodes.Count);
            ValidateRows(_nodes, _content);
        }

        int CountNodes(IEnumerable<TreeNode> nodes)
        {
            int count = 0;
            foreach (TreeNode node in nodes) count += 1 + CountNodes(node.MutableNodes);
            return count;
        }

        void ValidateRows(IReadOnlyList<TreeNode> nodes, UiElement owner)
        {
            Require(owner.InternalChildren.Count == nodes.Count);
            for (int i = 0; i < nodes.Count; i++)
            {
                TreeNode node = nodes[i];
                if (!_visuals.TryGetValue(node, out NodeVisuals? visual))
                    throw new InvalidOperationException("The TreeView retained hierarchy is not in a sortable state.");
                Require(Live(visual.Row) && Live(visual.Buttons) && Live(visual.Disclosure) &&
                    Live(visual.Caption) && Live(visual.Group));
                Require(_nodesByButton.TryGetValue(visual.Disclosure, out NodeButton disclosure) &&
                    ReferenceEquals(disclosure.Node, node) && disclosure.IsDisclosure);
                Require(_nodesByButton.TryGetValue(visual.Caption, out NodeButton caption) &&
                    ReferenceEquals(caption.Node, node) && !caption.IsDisclosure);
                Require(ReferenceEquals(owner.InternalChildren[i], visual.Row) && ReferenceEquals(visual.Row.Parent, owner));
                Require(visual.Row.InternalChildren.Count == 2 && ReferenceEquals(visual.Row.InternalChildren[0], visual.Buttons) &&
                    ReferenceEquals(visual.Row.InternalChildren[1], visual.Group) && ReferenceEquals(visual.Buttons.Parent, visual.Row) &&
                    ReferenceEquals(visual.Group.Parent, visual.Row));
                Require(visual.Buttons.InternalChildren.Count == 2 &&
                    ReferenceEquals(visual.Buttons.InternalChildren[0], visual.Disclosure) &&
                    ReferenceEquals(visual.Buttons.InternalChildren[1], visual.Caption) &&
                    ReferenceEquals(visual.Disclosure.Parent, visual.Buttons) && ReferenceEquals(visual.Caption.Parent, visual.Buttons));
                ValidateRows(node.MutableNodes, visual.Group);
            }
        }
    }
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
    public bool RemoveNode(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        VerifyModelReady(); node.VerifyOwner();
        if (!OwnsRoot(node)) return false;
        RemoveRoot(node);
        return true;
    }
    public void ClearNodes()
    {
        VerifyModelReady();
        if (_nodes.Count == 0) return;
        TreeNode? previous = _selectedNode;
        bool focusAffected = HasTreeFocusWithin();
        ++_revision;
        foreach (TreeNode node in _nodes.ToArray())
        {
            if (_visuals.TryGetValue(node, out var visual) && visual.Row.Parent is UiElement parent)
            { parent.Remove(visual.Row); visual.Row.Dispose(); }
            RemoveVisualMappings(node);
            node.RawParent = null;
            PropagateOwnership(node, null);
        }
        _nodes.Clear();
        CancelFocusIntentIfTargetReleased();
        SetSelectionIdentity(null);
        _revealRequested = false;
        RefreshEmptyState();
        if (focusAffected) FocusSurvivor(null);
        if (previous is not null) RaiseSelection(previous, null);
    }
    public void RevealSelectedNode()
    {
        VerifyModelReady();
        if (_selectedNode is null) return;
        _revealRequested = true;
        ++_revision;
        NotifyChanged(UiChangeKind.Layout);
    }

    internal void VerifyTreeThread() => VerifyOwnerThread();
    internal ScrollViewport ScrollViewport { get { VerifyTreeThread(); return _viewport; } }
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
    internal Button? Caption(TreeNode node) => _visuals.TryGetValue(node, out var visual) ? visual.Caption : null;
    internal bool HasActivationHandler => _activationRequested is not null;
    internal void RequestActivation(TreeNode? node)
    {
        VerifyModelReady();
        if (node is not null && !Owns(node)) return;
        _activationRequested?.Invoke(this, node);
    }
    internal Button EmptyCaption => _emptyCaption;
    internal bool TryGetFocusIntent(out TreeNode? node, out long generation, out long attachment,
        out long keyboardRevision, out bool requiresTreeFocus)
    {
        node = _focusIntentNode; generation = _focusIntentGeneration; attachment = _focusIntentAttachment;
        keyboardRevision = _focusIntentKeyboardRevision; requiresTreeFocus = _focusIntentRequiresTreeFocus;
        return _focusIntentPending;
    }
    internal void SetFocusIntentGuard(long keyboardRevision, bool requiresTreeFocus)
    {
        if (!_focusIntentPending) return;
        _focusIntentKeyboardRevision = keyboardRevision;
        _focusIntentRequiresTreeFocus = requiresTreeFocus;
    }
    internal void ClearFocusIntent(long generation, long attachment)
    {
        if (_focusIntentPending && _focusIntentGeneration == generation && _focusIntentAttachment == attachment)
        { _focusIntentPending = false; _focusIntentNode = null; }
    }
    internal bool HasCurrentFocusIntent(out TreeNode? node, out long generation, out long attachment,
        out long keyboardRevision)
    {
        node = _focusIntentNode; generation = _focusIntentGeneration; attachment = _focusIntentAttachment;
        keyboardRevision = _focusIntentKeyboardRevision;
        return _focusIntentPending && _focusIntentRequiresTreeFocus;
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
            visual.Row.InternalChildren.Count != 2 || !ReferenceEquals(visual.Row.InternalChildren[0], visual.Buttons) ||
            !ReferenceEquals(visual.Row.InternalChildren[1], visual.Group) || !ReferenceEquals(visual.Buttons.Parent, visual.Row) ||
            !ReferenceEquals(visual.Group.Parent, visual.Row)) return false;
        UiElement expectedRowOwner = node.RawParent is { } parent && _visuals.TryGetValue(parent, out NodeVisuals? parentVisual)
            ? parentVisual.Group : _content;
        return expectedRowOwner.OwnerThreadId == OwnerThreadId && ReferenceEquals(visual.Row.Parent, expectedRowOwner);
    }
    internal Button TabCandidate
    {
        get
        {
            var visible = VisibleNodes();
            TreeNode? selected = _selectedNode is not null && visible.Contains(_selectedNode, ReferenceEqualityComparer.Instance)
                ? _selectedNode : visible.FirstOrDefault();
            return selected is null ? _emptyCaption : _visuals[selected].Caption;
        }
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
        TreeNode[] candidates = visible.Where(IsTypeAheadCandidateEligible).ToArray();
        bool continuing = _typeAheadPrefix.Length != 0 &&
            now - _typeAheadTimestamp < Stopwatch.Frequency &&
            _typeAheadAttachment == AttachmentVersion &&
            _typeAheadDisableRevision == DisableRevision &&
            HasSameTypeAheadAncestors(_typeAheadAncestorStamp, ancestorStamp) &&
            _typeAheadCandidates.SequenceEqual(candidates, ReferenceEqualityComparer.Instance);
        string nextPrefix = TypeAheadText.NextPrefix(_typeAheadPrefix, text, continuing);

        int selectedIndex = visible.FindIndex(node => ReferenceEquals(node, _selectedNode));
        int start = selectedIndex < 0 ? 0 : selectedIndex + 1;
        TreeNode? match = null;
        for (int offset = 0; offset < visible.Count; offset++)
        {
            TreeNode candidate = visible[(start + offset) % visible.Count];
            if (!IsTypeAheadCandidateEligible(candidate)) continue;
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
            if (item.TryGetEffective(StyleProperties.Visibility, out EffectiveStyle<VisibilityMode> visibility) &&
                visibility.Value == VisibilityMode.Hidden) return false;
            if (item.TryGetEffective(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display) &&
                display.Value == LayoutDisplay.None) return false;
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
            bool hidden = item.TryGetEffective(StyleProperties.Visibility, out EffectiveStyle<VisibilityMode> visibility) &&
                visibility.Value == VisibilityMode.Hidden;
            if (!hidden && item.TryGetEffective(LayoutProperties.Display, out EffectiveStyle<LayoutDisplay> display))
                hidden = display.Value == LayoutDisplay.None;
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
    internal static bool TryGetOwnedButton(Button button, out TreeView tree, out TreeNode? node, out bool disclosure)
    {
        if (button.IsDisposed) { tree = null!; node = null; disclosure = false; return false; }
        for (UiNode? current = button; current is not null; current = current.Parent)
            if (current is TreeView candidate && candidate.TryGetNode(button, out node, out disclosure))
            { tree = candidate; return true; }
        tree = null!; node = null; disclosure = false; return false;
    }
    internal static bool TryGetOwnedGroup(UiElement group, out TreeView tree)
    {
        if (!group.IsDisposed && group is TreeGroup owned && !owned.Owner.IsDisposed &&
            owned.Owner._visuals.TryGetValue(owned.Node, out NodeVisuals? visual) && ReferenceEquals(visual.Group, group))
        { tree = owned.Owner; return true; }
        tree = null!; return false;
    }
    internal bool RevealPending => _revealRequested && _selectedNode is not null;
    internal void ClearRevealRequest() => _revealRequested = false;
    internal void OnNodeTextChanged(TreeNode node)
    {
        if (!Owns(node)) return;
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
        handler?.Invoke(this, args);
    }
    internal void SetExpanded(TreeNode node, bool expanded)
    {
        VerifyModelReady();
        if (!Owns(node)) throw new InvalidOperationException("The node no longer belongs to this tree.");
        if (node.RawExpanded == expanded) return;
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
        TreeNode? previous = _selectedNode;
        TreeNode? focused = FocusedNode();
        bool selectedRemoved = previous is not null && parent.MutableNodes.Any(node => IsDescendantOrSelf(previous, node));
        bool focusRemoved = focused is not null && parent.MutableNodes.Any(node => IsDescendantOrSelf(focused, node));
        ++_revision;
        foreach (TreeNode child in parent.MutableNodes.ToArray())
        {
            if (_visuals.TryGetValue(child, out var visual) && visual.Row.Parent is UiElement rowParent)
            { rowParent.Remove(visual.Row); visual.Row.Dispose(); }
            RemoveVisualMappings(child);
            child.RawParent = null;
            PropagateOwnership(child, null);
        }
        parent.MutableNodes.Clear();
        if (_visuals.TryGetValue(parent, out var parentVisual)) ApplyExpansionClass(parentVisual, parent.RawExpanded);
        if (selectedRemoved)
        {
            SetSelectionIdentity(parent);
            _revealRequested = true;
        }
        CancelFocusIntentIfTargetReleased();
        UpdateTabCandidate();
        if (focusRemoved) FocusSurvivor(parent);
        if (selectedRemoved && !ReferenceEquals(previous, parent)) RaiseSelection(previous, parent);
    }

    private void RemoveRoot(TreeNode node) => RemoveSubtree(node, _nodes);

    private void RemoveSubtree(TreeNode node, List<TreeNode> siblings)
    {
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
        { rowParent.Remove(visual.Row); visual.Row.Dispose(); }
        RemoveVisualMappings(node);
        PropagateOwnership(node, null);
        if (oldParent is not null && _visuals.TryGetValue(oldParent, out var parentVisual)) ApplyExpansionClass(parentVisual, oldParent.RawExpanded);
        RefreshEmptyState();
        if (selectedInSubtree)
        {
            SetSelectionIdentity(survivor);
            _revealRequested = survivor is not null;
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
        disclosure.SetFrameworkThemeFace(false);
        disclosure.AddClass("tree-disclosure"); disclosure.IsTabStop = false;
        disclosure.LocalStyle.Set(LayoutProperties.Display, node.MutableNodes.Count == 0 ? LayoutDisplay.None : LayoutDisplay.Block);
        var caption = new Button(node.RawText); caption.SetFrameworkThemeFace(false); caption.AddClass("tree-caption"); caption.IsTabStop = false;
        caption.ReserveIconSlot = _iconNodeCount != 0;
        caption.Icon = node.RawIcon;
        caption.CheckState = _checkBoxes ? node.RawIsChecked : null;
        var group = new TreeGroup(this, node); group.AddClass("tree-group");
        disclosure.Click += (_, _) => SetExpanded(node, !node.RawExpanded);
        caption.Click += (_, _) => { if (Owns(node)) SelectedNode = node; };
        buttons.Add(disclosure); buttons.Add(caption); row.Add(buttons); row.Add(group);
        var visual = new NodeVisuals(row, buttons, disclosure, caption, group);
        try
        {
            _visuals.Add(node, visual);
            _nodesByButton.Add(disclosure, new NodeButton(node, IsDisclosure: true));
            _nodesByButton.Add(caption, new NodeButton(node, IsDisclosure: false));
            parent.Insert(Math.Min(index, parent.InternalChildren.Count), row);
            for (int i = 0; i < node.MutableNodes.Count; i++) CreateVisuals(node.MutableNodes[i], group, i);
            ApplyExpansionClass(visual, node.RawExpanded);
        }
        catch
        {
            RemoveVisualMappings(node);
            if (row.Parent is UiElement rowParent) rowParent.Remove(row);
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
        visual.Group.LocalStyle.Set(LayoutProperties.Display, hasChildren && expanded ? LayoutDisplay.Block : LayoutDisplay.None);
    }

    private void RefreshEmptyState()
    {
        bool empty = _nodes.Count == 0;
        var already = _emptyCaption.Parent is not null;
        if (empty && !already) _content.Insert(0, _emptyCaption);
        else if (!empty && already) _content.Remove(_emptyCaption);
        UpdateTabCandidate();
    }

    private void UpdateTabCandidate()
    {
        if (_emptyCaption.IsDisposed || _content.IsDisposed) return;
        var visible = VisibleNodes();
        TreeNode? candidateNode = _selectedNode is not null && visible.Contains(_selectedNode, ReferenceEqualityComparer.Instance)
            ? _selectedNode : visible.FirstOrDefault();
        _emptyCaption.IsTabStop = _isTabStop && _nodes.Count == 0;
        foreach (var pair in _visuals)
        {
            bool candidate = ReferenceEquals(pair.Key, candidateNode);
            pair.Value.Caption.IsTabStop = _isTabStop && candidate;
            pair.Value.Disclosure.IsTabStop = false;
            bool selected = ReferenceEquals(pair.Key, _selectedNode);
            bool marked = pair.Value.Caption.Classes.Contains("tree-selected", StringComparer.Ordinal);
            if (marked != selected) { if (selected) pair.Value.Caption.AddClass("tree-selected"); else pair.Value.Caption.RemoveClass("tree-selected"); }
        }
    }

    private void SelectAndExpand(TreeNode? next)
    {
        if (next is not null && !Owns(next)) throw new ArgumentException("The selected node must belong to this tree.", nameof(next));
        long attachmentVersion = AttachmentVersion;
        TreeNode? previous = _selectedNode;
        var ancestors = new Stack<TreeNode>();
        if (next is not null)
            for (TreeNode? parent = next.RawParent; parent is not null; parent = parent.RawParent)
                if (!parent.RawExpanded) ancestors.Push(parent);
        TreeNode[] changed = ancestors.ToArray();
        if (ReferenceEquals(previous, next) && changed.Length == 0) return;
        if (next is null) CancelFocusIntent();
        ++_revision;
        foreach (TreeNode ancestor in changed)
        {
            ancestor.RawExpanded = true;
            if (_visuals.TryGetValue(ancestor, out var visual)) ApplyExpansionClass(visual, true);
        }
        SetSelectionIdentity(next);
        long selectionRevision = _selectionRevision;
        _revealRequested = next is not null;
        UpdateTabCandidate();
        if (HasTreeFocusWithin() && next is not null) RequestFocus(next);
        foreach (TreeNode ancestor in changed)
        {
            RaiseExpansion(ancestor, true);
            if (IsDisposed) return;
        }
        if (!ReferenceEquals(previous, next) && IsCurrentSelectionNotification(next, attachmentVersion, selectionRevision))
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
        _expansionChanged?.Invoke(this, new(node, expanded));
    }
    private void RaiseSelection(TreeNode? oldNode, TreeNode? newNode)
    {
        long revision = _revision;
        _selectionChanged?.Invoke(this, new(oldNode, newNode));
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
        FocusRequested?.Invoke(this, node);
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
        if (GetLogicalFocusedNode is { } getLogical) return getLogical(this);
        foreach (var pair in _visuals)
            if (pair.Value.Caption.IsFocused || pair.Value.Disclosure.IsFocused) return pair.Key;
        return null;
    }
    private Button? LogicalFocusedControl() => GetLogicalFocusedControl?.Invoke(this) ??
        (_emptyCaption.IsFocused ? _emptyCaption : _visuals.Values.FirstOrDefault(visual =>
            visual.Caption.IsFocused || visual.Disclosure.IsFocused)?.Caption);
    private bool HasTreeFocusWithin() => HasLogicalFocus?.Invoke(this) ??
        (_emptyCaption.IsFocused || _visuals.Values.Any(visual => visual.Caption.IsFocused || visual.Disclosure.IsFocused));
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

    internal override void OnDetaching()
    {
        ResetTypeAhead();
        _revealRequested = false;
        CancelFocusIntent();
        ++_revision;
        FocusRequested = null;
        HasLogicalFocus = null;
        GetLogicalFocusedNode = null;
        GetLogicalFocusedControl = null;
        base.OnDetaching();
    }

    protected override void DisposeCore()
    {
        ResetTypeAhead();
        _revealRequested = false;
        CancelFocusIntent();
        _selectionChanged = null; _expansionChanged = null; _nodeCheckedChanged = null;
        FocusRequested = null;
        HasLogicalFocus = null;
        GetLogicalFocusedNode = null;
        GetLogicalFocusedControl = null;
        foreach (TreeNode node in _nodes) PropagateOwnership(node, null);
        if (!_compiledCleanupAdjudicated && !_emptyCaption.IsDisposed) _emptyCaption.Dispose();
        _nodesByButton.Clear(); _visuals.Clear(); _nodes.Clear(); SetSelectionIdentity(null);
        base.DisposeCore();
    }

    private readonly record struct TypeAheadAncestorStamp(UiElement Element, long AttachmentVersion, long DisableRevision, long DragEligibilityRevision, bool IsPathEnd);
    private sealed record NodeVisuals(UiElement Row, UiElement Buttons, Button Disclosure, Button Caption, UiElement Group);
    private sealed class TreeGroup(TreeView owner, TreeNode node) : UiElement
    {
        internal TreeView Owner { get; } = owner;
        internal TreeNode Node { get; } = node;
    }
    private readonly record struct NodeButton(TreeNode Node, bool IsDisclosure);
    private readonly record struct VisualStructureStamp(UiNode Node, UiElement? Parent, long AttachmentVersion, long ChildStructureRevision);
}
