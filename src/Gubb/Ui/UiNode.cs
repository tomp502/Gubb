using Gubb.Styling;
using Gubb.Controls;
using Gubb.Layout;

namespace Gubb.Ui;

[Flags]
internal enum UiChangeKind
{
    None = 0,
    Structure = 1,
    Content = 2,
    LabelContent = 4,
    Style = 8,
    State = 16,
    Paint = 32,
    Unknown = 64,
    Viewport = 128,
    Layout = 256,
    InlineContent = 512,
    Caret = 1024,
}

/// <summary>Base for elements and text runs in an ordered UI tree.</summary>
/// <remarks>Attached nodes are accessed on their tree's owning thread. Removing a child runs detachment and clears its parent link; call <see cref="Dispose()"/> separately when the node should no longer be used.</remarks>
public abstract class UiNode : IDisposable
{
    internal readonly record struct RetainedTransferChildOrder(UiElement Parent, UiNode[] FinalChildren);
    internal readonly record struct RetainedTransferNodeMove(UiNode Node, UiElement OriginalParent, UiElement DestinationParent);

    private readonly List<UiNode> _children = [];
    private UiElement? _parent;
    private int? _ownerThreadId;
    private Action<UiNode, UiChangeKind>? _classifiedChanged;
    private List<Action>? _beforeDispose;
    private long _attachmentVersion;
    private long _parentLinkRevision;
    private long _childStructureRevision;
    private bool _isDisposed;
    private bool _detaching;
    private bool _disposeDrainInProgress;
    private bool _deferChangeNotifications;

    /// <summary>Initialises a detached UI node.</summary>
    protected UiNode() { }
    /// <summary>Gets the parent element, or <see langword="null"/> when this node has no parent.</summary>
    public UiElement? Parent { get { VerifyOwnerThread(); return _parent; } }
    /// <summary>Gets a read-only snapshot of this node's children in tree order.</summary>
    /// <remarks>The returned collection does not change when the tree changes. Only <see cref="UiElement"/> nodes can contain children.</remarks>
    public IReadOnlyList<UiNode> Children { get { VerifyOwnerThread(); return Array.AsReadOnly(_children.ToArray()); } }
    // This live view is for synchronous reads; do not retain it across callbacks.
    internal IReadOnlyList<UiNode> InternalChildren { get { VerifyOwnerThread(); return _children; } }
    /// <summary>Gets whether disposal has begun releasing this node.</summary>
    public bool IsDisposed => _isDisposed;
    internal int? OwnerThreadId => _ownerThreadId;
    internal long AttachmentVersion => _attachmentVersion;
    internal long ParentLinkRevision => _parentLinkRevision;
    internal long ChildStructureRevision => _childStructureRevision;
    internal bool IsDetaching => _detaching;
    internal virtual bool HasStoredStyleOutput => false;
    internal virtual void ClearStoredStyleOutput() { }
    internal bool IsInDisposeDrain
    {
        get
        {
            for (UiNode? current = this; current is not null; current = current._parent)
                if (current._disposeDrainInProgress) return true;
            return false;
        }
    }

    internal IDisposable RegisterBeforeDisposeCallback(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        VerifyOwnerThread();
        (_beforeDispose ??= []).Add(callback);
        return new DisposeRegistration(this, callback);
    }

    /// <summary>Adds a detached node after the element's current children.</summary>
    /// <param name="child">The node to attach.</param>
    /// <exception cref="ArgumentNullException"><paramref name="child"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">This node is not an element, or <paramref name="child"/> is already parented, attached to a tree, is a root, or would create an invalid tree.</exception>
    public void AddChild(UiNode child) { VerifyOwnerThread(); InsertChild(_children.Count, child); }
    /// <summary>Inserts a detached node at a position in this element's child order.</summary>
    /// <param name="index">The zero-based insertion position, from zero through the current child count.</param>
    /// <param name="child">The node to attach.</param>
    /// <exception cref="ArgumentNullException"><paramref name="child"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the insertion range.</exception>
    /// <exception cref="InvalidOperationException">This node is not an element, or <paramref name="child"/> is already parented, attached to a tree, is a root, or would create an invalid tree.</exception>
    public void InsertChild(int index, UiNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        VerifyOwnerThread(); child.VerifyOwnerThread();
        if (this is not UiElement parent) throw new InvalidOperationException("Only elements can contain child nodes.");
        if (index < 0 || index > _children.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (child._parent is not null) throw new InvalidOperationException("A node can have only one parent; remove it before adding it elsewhere.");
        if (child.OwnerThreadId.HasValue) throw new InvalidOperationException("Detach an attached node before moving it to another tree.");
        if (child is UiRoot) throw new InvalidOperationException("A UI root cannot be nested inside another tree.");
        if (ReferenceEquals(child, this) || IsDescendantOf(this, child)) throw new InvalidOperationException("A UI tree cannot contain a cycle.");
        ValidateInsertionScopes(parent, child);
        if (_ownerThreadId is int insertionThreadId) ValidateSubtreeForAttachment(child, insertionThreadId);
        _children.Insert(index, child); child._parent = parent; child._parentLinkRevision++; ++_childStructureRevision;
        if (_ownerThreadId.HasValue) ClearImportedStylesWhenHidden(parent, child);
        long parentLinkRevision = child._parentLinkRevision;
        long attachmentVersion = child._attachmentVersion;
        if (_ownerThreadId is int threadId)
        {
            try { child.AttachTreeCore(threadId, _classifiedChanged!); }
            catch (Exception attachError)
            {
                List<Exception> errors = [attachError];
                if (child._parentLinkRevision == parentLinkRevision && child._attachmentVersion == attachmentVersion &&
                    RemoveOwnedChildLink(child))
                    try { NotifyChanged(UiChangeKind.Structure); } catch (Exception error) { errors.Add(error); }
                if (errors.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
                throw new AggregateException("UI tree insertion and rollback both failed.", errors);
            }
        }
        NotifyChanged(UiChangeKind.Structure);
    }
    /// <summary>Detaches a direct child without disposing it.</summary>
    /// <param name="child">The node to remove.</param>
    /// <returns><see langword="true"/> if <paramref name="child"/> was a direct child and was detached; otherwise, <see langword="false"/>.</returns>
    /// <remarks>For an attached child, tree-detach callbacks run before the parent link is removed. Detachment can clear interaction state and release attachment-specific resources; it does not dispose the child.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="child"/> is <see langword="null"/>.</exception>
    public bool RemoveChild(UiNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        VerifyOwnerThread();
        if (!ReferenceEquals(child._parent, this)) return false;
        // A re-entrant Remove from an OnDetaching callback must leave the
        // parent link intact until the in-flight detach has finished.
        if (child._detaching) return false;
        List<Exception>? errors = null;
        if (child._ownerThreadId.HasValue)
            try { child.DetachTree(); } catch (Exception error) { (errors ??= []).Add(error); }
        if (RemoveOwnedChildLink(child))
            try { NotifyChanged(UiChangeKind.Structure); } catch (Exception error) { (errors ??= []).Add(error); }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while removing a UI node.", errors);
        return true;
    }

    private int FindChildIndexByReference(UiNode child)
    {
        for (int i = 0; i < _children.Count; i++)
            if (ReferenceEquals(_children[i], child)) return i;
        return -1;
    }

    private bool RemoveOwnedChildLink(UiNode child)
    {
        if (!ReferenceEquals(child._parent, this) || child._ownerThreadId.HasValue) return false;
        int index = FindChildIndexByReference(child);
        if (index < 0) return false;
        _children.RemoveAt(index);
        child._parent = null;
        child._parentLinkRevision++;
        ++_childStructureRevision;
        return true;
    }

    internal bool ReplaceChild(UiNode expected, UiNode replacement, Func<bool> canCommit, Action commitMetadata)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(replacement);
        ArgumentNullException.ThrowIfNull(canCommit);
        ArgumentNullException.ThrowIfNull(commitMetadata);
        VerifyOwnerThread();
        expected.VerifyOwnerThread();
        replacement.VerifyOwnerThread();
        if (this is not UiElement parent || _isDisposed || _detaching || _disposeDrainInProgress || HasBeforeDisposeCallbacksRunningInSubtree() ||
            expected._isDisposed || expected._detaching || expected._disposeDrainInProgress ||
            FindChildIndexByReference(expected) < 0 || !ReferenceEquals(expected._parent, parent))
            throw new InvalidOperationException("A child replacement requires the exact live current child.");
        if (replacement._isDisposed || replacement._detaching || replacement._parent is not null || replacement._ownerThreadId.HasValue ||
            replacement is UiRoot || ReferenceEquals(replacement, this) || IsDescendantOf(this, replacement))
            throw new InvalidOperationException("A child replacement requires a fresh detached node.");
        ValidateInsertionScopes(parent, replacement);
        if (_ownerThreadId is int ownerThreadId) ValidateSubtreeForAttachment(replacement, ownerThreadId);
        if (!canCommit()) return false;

        bool attached = false;
        if (_ownerThreadId is int threadId)
        {
            replacement.AttachTreeCore(threadId, _classifiedChanged!);
            attached = true;
        }

        if (!canCommit())
        {
            if (attached) replacement.DetachTree();
            return false;
        }

        int index = FindChildIndexByReference(expected);
        if (_isDisposed || _detaching || _disposeDrainInProgress || HasBeforeDisposeCallbacksRunningInSubtree() ||
            expected._isDisposed || expected._detaching || expected._disposeDrainInProgress ||
            index < 0 || !ReferenceEquals(expected._parent, parent) || expected._ownerThreadId != _ownerThreadId ||
            replacement._isDisposed || replacement._detaching || replacement._parent is not null ||
            attached && replacement._ownerThreadId != _ownerThreadId)
        {
            var admissionError = new InvalidOperationException("The exact child replacement target changed before publication.");
            if (!attached) throw admissionError;
            try { replacement.DetachTree(); }
            catch (Exception cleanupError)
            { throw new AggregateException("Child replacement admission and candidate cleanup both failed.", admissionError, cleanupError); }
            throw admissionError;
        }

        _children[index] = replacement;
        ++_childStructureRevision;
        expected._parent = null;
        expected._parentLinkRevision++;
        replacement._parent = parent;
        replacement._parentLinkRevision++;
        ClearImportedStylesWhenHidden(parent, replacement);
        commitMetadata();

        List<Exception>? errors = null;
        if (expected._ownerThreadId.HasValue)
            try { expected.DetachTree(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        if (expected._parent is null && !expected._ownerThreadId.HasValue)
            try { expected.Dispose(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        try { NotifyChanged(UiChangeKind.Structure); }
        catch (Exception error) { (errors ??= []).Add(error); }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("Child replacement committed with cleanup or notification errors.", errors);
        return true;
    }

    internal void ValidateChildPermutation(IReadOnlyList<UiNode> permutation)
    {
        ArgumentNullException.ThrowIfNull(permutation);
        VerifyOwnerThread();
        if (_isDisposed || _detaching || permutation.Count != _children.Count)
            throw new InvalidOperationException("A child permutation must cover the complete live child list.");
        var remaining = new HashSet<UiNode>(_children, ReferenceEqualityComparer.Instance);
        foreach (UiNode? child in permutation)
        {
            if (child is null || child._isDisposed || child._detaching || child._ownerThreadId != _ownerThreadId ||
                !ReferenceEquals(child._parent, this) || !remaining.Remove(child))
                throw new InvalidOperationException("A child permutation must contain each current live child exactly once.");
        }
        if (remaining.Count != 0) throw new InvalidOperationException("A child permutation must contain each current live child exactly once.");
    }

    internal bool CommitChildPermutation(IReadOnlyList<UiNode> permutation)
    {
        ValidateChildPermutation(permutation);
        return CommitValidatedChildPermutation(permutation);
    }

    internal bool CommitValidatedChildPermutation(IReadOnlyList<UiNode> permutation)
    {
        bool unchanged = true;
        for (int i = 0; i < permutation.Count; i++)
            if (!ReferenceEquals(_children[i], permutation[i])) { unchanged = false; break; }
        if (unchanged) return false;
        for (int i = 0; i < permutation.Count; i++) _children[i] = permutation[i];
        ++_childStructureRevision;
        NotifyChanged(UiChangeKind.Structure);
        return true;
    }

    internal static void CommitChildPermutationBatch(UiNode firstParent, IReadOnlyList<UiNode> firstPermutation,
        UiNode secondParent, IReadOnlyList<UiNode> secondPermutation, Action commitMetadata)
    {
        ArgumentNullException.ThrowIfNull(firstParent);
        ArgumentNullException.ThrowIfNull(secondParent);
        ArgumentNullException.ThrowIfNull(commitMetadata);
        if (ReferenceEquals(firstParent, secondParent))
            throw new ArgumentException("A child permutation batch requires two distinct parents.", nameof(secondParent));

        firstParent.ValidateChildPermutation(firstPermutation);
        secondParent.ValidateChildPermutation(secondPermutation);
        bool firstChanged = !IsCurrentChildOrder(firstParent._children, firstPermutation);
        bool secondChanged = !IsCurrentChildOrder(secondParent._children, secondPermutation);
        long firstRevision = firstChanged ? checked(firstParent._childStructureRevision + 1) : firstParent._childStructureRevision;
        long secondRevision = secondChanged ? checked(secondParent._childStructureRevision + 1) : secondParent._childStructureRevision;

        if (firstChanged)
        {
            for (int i = 0; i < firstPermutation.Count; i++) firstParent._children[i] = firstPermutation[i];
            firstParent._childStructureRevision = firstRevision;
        }
        if (secondChanged)
        {
            for (int i = 0; i < secondPermutation.Count; i++) secondParent._children[i] = secondPermutation[i];
            secondParent._childStructureRevision = secondRevision;
        }
        commitMetadata();

        List<Exception>? errors = null;
        if (firstChanged)
            try { firstParent.NotifyChanged(UiChangeKind.Structure); } catch (Exception error) { (errors ??= []).Add(error); }
        if (secondChanged)
            try { secondParent.NotifyChanged(UiChangeKind.Structure); } catch (Exception error) { (errors ??= []).Add(error); }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more child permutation notifications failed.", errors);
    }

    internal static void CommitRetainedTreeTransferBatch(
        RetainedTransferChildOrder[] parentOrders, RetainedTransferNodeMove[] moves,
        UiNode[] deferredStyleNodes, Action commitMetadataAndStyles)
    {
        ArgumentNullException.ThrowIfNull(parentOrders);
        ArgumentNullException.ThrowIfNull(moves);
        ArgumentNullException.ThrowIfNull(deferredStyleNodes);
        ArgumentNullException.ThrowIfNull(commitMetadataAndStyles);
        if (parentOrders.Length == 0 || moves.Length == 0)
            throw new ArgumentException("A retained tree transfer requires affected parents and moved nodes.");
        UiElement[] parents = parentOrders.Select(order => order.Parent).ToArray();
        if (parents.Any(parent => parent is null) || parents.Distinct(ReferenceEqualityComparer.Instance).Count() != parents.Length)
            throw new ArgumentException("A retained tree transfer requires distinct affected parents.");
        foreach (UiElement parent in parents)
        {
            parent.VerifyOwnerThread();
            if (parent._isDisposed || parent._detaching || parent.IsInDisposeDrain || parent.HasBeforeDisposeCallbacksRunningInSubtree() ||
                parent._ownerThreadId != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("A retained tree transfer requires live parents on the current attached UI thread.");
        }
        UiRoot? root = FindOwnerRoot(parents[0]);
        UiElement? scope = FindScopeRoot(parents[0]);
        if (root is null || scope is null || parents.Any(parent => !ReferenceEquals(FindOwnerRoot(parent), root) || !ReferenceEquals(FindScopeRoot(parent), scope)))
            throw new InvalidOperationException("A retained tree transfer must stay within one attached root and instance scope.");

        UiNode[] moved = moves.Select(move => move.Node).ToArray();
        if (moved.Any(node => node is null) || moved.Distinct(ReferenceEqualityComparer.Instance).Count() != moved.Length)
            throw new ArgumentException("A retained tree transfer cannot move a node more than once.");
        if (moves.Any(move => move.OriginalParent is null || move.DestinationParent is null ||
            !parents.Contains(move.OriginalParent, ReferenceEqualityComparer.Instance) ||
            !parents.Contains(move.DestinationParent, ReferenceEqualityComparer.Instance) ||
            ReferenceEquals(move.OriginalParent, move.DestinationParent)))
            throw new ArgumentException("Each retained tree move must name distinct affected original and destination parents.");
        var resultingParents = new Dictionary<UiNode, UiElement>(ReferenceEqualityComparer.Instance);
        foreach (RetainedTransferNodeMove move in moves) resultingParents.Add(move.Node, move.DestinationParent);
        for (int i = 0; i < moves.Length; i++)
        {
            RetainedTransferNodeMove move = moves[i];
            UiNode node = move.Node;
            if (node._isDisposed || node._detaching || node.IsInDisposeDrain || node._ownerThreadId != root._ownerThreadId ||
                !ReferenceEquals(node._parent, move.OriginalParent))
                throw new InvalidOperationException("A retained tree transfer requires each live node at its original parent.");

            var ancestors = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
            UiNode? ancestor = move.DestinationParent;
            while (ancestor is not null)
            {
                if (ReferenceEquals(ancestor, node))
                    throw new InvalidOperationException("A retained tree transfer cannot create a cycle.");
                if (!ancestors.Add(ancestor))
                    throw new InvalidOperationException("A retained tree transfer requires an acyclic resulting parent tree.");
                ancestor = resultingParents.TryGetValue(ancestor, out UiElement? destinationParent)
                    ? destinationParent
                    : ancestor._parent;
            }
        }

        for (int i = 0; i < parentOrders.Length; i++)
        {
            UiNode[] desired = parentOrders[i].FinalChildren;
            UiElement parent = parents[i];
            if (desired is null || desired.Distinct(ReferenceEqualityComparer.Instance).Count() != desired.Length)
                throw new InvalidOperationException("A retained tree transfer cannot duplicate a child.");
            var expected = new HashSet<UiNode>(parent._children, ReferenceEqualityComparer.Instance);
            foreach (RetainedTransferNodeMove move in moves)
            {
                if (ReferenceEquals(move.OriginalParent, parent)) expected.Remove(move.Node);
                if (ReferenceEquals(move.DestinationParent, parent)) expected.Add(move.Node);
            }
            if (expected.Count != desired.Length || desired.Any(node => !expected.Contains(node)) ||
                desired.Any(node => !ReferenceEquals(node._parent, parent) &&
                    !moves.Any(move => ReferenceEquals(move.Node, node) && ReferenceEquals(move.DestinationParent, parent))))
                throw new InvalidOperationException("A retained tree transfer child list changed before commit.");
        }

        if (deferredStyleNodes.Distinct(ReferenceEqualityComparer.Instance).Count() != deferredStyleNodes.Length ||
            deferredStyleNodes.Any(node => node._isDisposed || node._detaching || node.IsInDisposeDrain ||
                node._ownerThreadId != root._ownerThreadId || node._deferChangeNotifications))
            throw new InvalidOperationException("A retained tree transfer requires live, unshared style targets.");

        bool[] changedParents = parentOrders.Select((order, i) => !IsCurrentChildOrder(parents[i]._children, order.FinalChildren)).ToArray();
        long[] revisions = parents.Select((parent, i) => changedParents[i]
            ? checked(parent._childStructureRevision + 1)
            : parent._childStructureRevision).ToArray();
        long[] parentLinkRevisions = moves.Select(move => unchecked(move.Node._parentLinkRevision + 1)).ToArray();
        for (int i = 0; i < parents.Length; i++)
            if (changedParents[i]) parents[i]._children.EnsureCapacity(parentOrders[i].FinalChildren.Length);

        foreach (UiNode node in deferredStyleNodes) node._deferChangeNotifications = true;
        for (int i = 0; i < parents.Length; i++)
        {
            if (!changedParents[i]) continue;
            List<UiNode> children = parents[i]._children;
            children.Clear();
            children.AddRange(parentOrders[i].FinalChildren);
            parents[i]._childStructureRevision = revisions[i];
        }
        for (int i = 0; i < moves.Length; i++)
        {
            moves[i].Node._parent = moves[i].DestinationParent;
            moves[i].Node._parentLinkRevision = parentLinkRevisions[i];
        }
        foreach (RetainedTransferNodeMove move in moves)
            ClearImportedStylesWhenHidden(move.DestinationParent, move.Node);
        List<Exception>? errors = null;
        try { commitMetadataAndStyles(); } catch (Exception error) { (errors ??= []).Add(error); }
        finally { foreach (UiNode node in deferredStyleNodes) node._deferChangeNotifications = false; }
        for (int i = 0; i < parents.Length; i++)
            if (changedParents[i])
                try { parents[i].NotifyChanged(UiChangeKind.Structure); } catch (Exception error) { (errors ??= []).Add(error); }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("A retained tree transfer completed with errors.", errors);
    }

    internal static bool ShareAttachedInstanceScope(UiElement first, UiElement second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        UiRoot? root = FindOwnerRoot(first);
        UiElement? scope = FindScopeRoot(first);
        return root is not null && scope is not null && ReferenceEquals(root, FindOwnerRoot(second)) &&
            ReferenceEquals(scope, FindScopeRoot(second));
    }

    private static bool IsCurrentChildOrder(List<UiNode> current, IReadOnlyList<UiNode> permutation)
    {
        if (current.Count != permutation.Count) return false;
        for (int i = 0; i < permutation.Count; i++)
            if (!ReferenceEquals(current[i], permutation[i])) return false;
        return true;
    }

    internal void AttachTreeWithChangeDetails(Action<UiNode, UiChangeKind> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        ThrowIfDisposed();
        if (_ownerThreadId.HasValue) throw new InvalidOperationException("The UI node is already attached.");
        ValidateSubtreeForAttachment(this, Environment.CurrentManagedThreadId);
        AttachTreeCore(Environment.CurrentManagedThreadId, changed);
    }

    private static void ValidateSubtreeForAttachment(UiNode subtree, int ownerThreadId)
    {
        foreach (UiElement element in EnumerateAllElements(subtree))
            element.ValidateForAttachment(ownerThreadId);
    }

    private void AttachTreeCore(int ownerThreadId, Action<UiNode, UiChangeKind> classifiedChanged)
    {
        ThrowIfDisposed();
        if (_ownerThreadId.HasValue) throw new InvalidOperationException("The UI node is already attached.");
        _ownerThreadId = ownerThreadId; _classifiedChanged = classifiedChanged;
        List<UiNode>? attachedChildren = null;
        var ownerAttached = false;
        try
        {
            if (this is UiElement element) { ownerAttached = true; element.OnOwnerAttached(); }
            foreach (UiNode child in _children)
            {
                child.AttachTreeCore(ownerThreadId, classifiedChanged);
                (attachedChildren ??= []).Add(child);
            }
            _attachmentVersion++;
        }
        catch (Exception attachError)
        {
            List<Exception> errors = [attachError];
            if (attachedChildren is not null)
                for (int i = attachedChildren.Count - 1; i >= 0; i--)
                    try { attachedChildren[i].DetachTree(); } catch (Exception error) { errors.Add(error); }
            if (ownerAttached && this is UiElement element)
                try { element.OnOwnerDetaching(); } catch (Exception error) { errors.Add(error); }
            _classifiedChanged = null; _ownerThreadId = null;
            if (errors.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            throw new AggregateException("UI tree attachment and rollback both failed.", errors);
        }
    }

    internal void DetachTree()
    {
        VerifyOwnerThread();
        if (_detaching) return;
        _detaching = true;
        List<Exception>? errors = null;
        bool ownerDetachingPending = this is UiElement;
        try
        {
            while (true)
            {
                UiNode[] attachedChildren = _children.Where(child => ReferenceEquals(child._parent, this) &&
                    child._ownerThreadId.HasValue && !child._detaching).ToArray();
                if (attachedChildren.Length != 0)
                {
                    foreach (UiNode child in attachedChildren)
                    {
                        if (!ReferenceEquals(child._parent, this) || !child._ownerThreadId.HasValue) continue;
                        try { child.DetachTree(); }
                        catch (Exception error) { (errors ??= []).Add(error); }
                    }
                    continue;
                }
                if (!ownerDetachingPending) break;
                ownerDetachingPending = false;
                try { ((UiElement)this).OnOwnerDetaching(); }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
        }
        finally
        {
            _classifiedChanged = null; _ownerThreadId = null;
            _attachmentVersion++;
            _detaching = false;
        }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while detaching the UI node tree.", errors);
    }

    internal virtual void VerifyOwnerThread()
    {
        ThrowIfDisposed();
        if (_ownerThreadId is int owner && owner != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The attached UI tree can only be accessed from its owning thread.");
    }
    internal bool HasDetachingNodeInSubtree()
    {
        if (_detaching) return true;
        foreach (UiNode child in _children)
            if (ReferenceEquals(child._parent, this) && child.HasDetachingNodeInSubtree()) return true;
        return false;
    }
    internal bool HasBeforeDisposeCallbacksRunningInSubtree()
    {
        if (_disposeDrainInProgress) return true;
        foreach (UiNode child in _children)
            if (ReferenceEquals(child._parent, this) && child.HasBeforeDisposeCallbacksRunningInSubtree()) return true;
        return false;
    }
    internal void NotifyChanged(UiChangeKind kind = UiChangeKind.Unknown)
    {
        if (_deferChangeNotifications) return;
        _classifiedChanged?.Invoke(this, kind);
    }

    /// <summary>Detaches and disposes this node and its remaining child nodes.</summary>
    /// <remarks>Attached nodes must be disposed on their owning thread. A <see cref="UiRoot"/> cannot be disposed while attached to a host. Resource release runs before <see cref="DisposeCore"/>; disposal errors are reported after cleanup attempts complete.</remarks>
    /// <exception cref="InvalidOperationException">The node is a hosted root or is accessed from the wrong thread.</exception>
    public void Dispose() => Dispose(skipApplicationCleanup: false);

    internal void DisposeFailedConstruction() => Dispose(skipApplicationCleanup: true);

    private void Dispose(bool skipApplicationCleanup)
    {
        if (_isDisposed) return;
        if (_disposeDrainInProgress) return;
        if (this is UiRoot && _ownerThreadId.HasValue)
            throw new InvalidOperationException("A UI root cannot be disposed while attached to a host.");
        VerifyOwnerThread();
        if (ShouldDeferDispose()) return;
        UiElement? expectedParent = _parent;
        int? expectedOwnerThreadId = _ownerThreadId;
        List<Exception>? errors = null;
        bool StopIfOwnershipChanged()
        {
            if (StillOwnedForDisposal(expectedParent, expectedOwnerThreadId)) return false;
            CancelAcceptedDispose();
            if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing the UI node tree.", errors);
            return true;
        }
        RunBeforeDisposeCallbacksInSubtree(ref errors, new HashSet<UiNode>(ReferenceEqualityComparer.Instance));
        if (StopIfOwnershipChanged()) return;
        if (_parent is not null)
        {
            UiElement parent = _parent;
            try { parent.RemoveChild(this); }
            catch (Exception error) { (errors ??= []).Add(error); }
            if (_parent is not null || _ownerThreadId.HasValue)
            {
                CancelAcceptedDispose();
                if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
                if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing the UI node tree.", errors);
                return;
            }
            expectedParent = null;
            expectedOwnerThreadId = _ownerThreadId;
        }
        else if (_ownerThreadId.HasValue)
        {
            CancelAcceptedDispose();
            if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing the UI node tree.", errors);
            return;
        }

        while (_children.Count != 0)
        {
            if (StopIfOwnershipChanged()) return;
            UiNode child = _children[0];
            if (this is not UiElement parent || !ReferenceEquals(child._parent, parent)) break;
            try { parent.RemoveChild(child); }
            catch (Exception error) { (errors ??= []).Add(error); }
            if (StopIfOwnershipChanged()) return;
            if (_children.Count != 0 && ReferenceEquals(_children[0], child) && ReferenceEquals(child._parent, parent)) break;
            if (child._parent is null && !child._ownerThreadId.HasValue && !child._isDisposed)
            {
                try { child.Dispose(); }
                catch (Exception error) { (errors ??= []).Add(error); }
                if (StopIfOwnershipChanged()) return;
            }
        }

        if (_children.Count != 0)
        {
            CancelAcceptedDispose();
            ThrowDisposalErrors(errors);
            return;
        }

        if (StopIfOwnershipChanged()) return;
        _isDisposed = true;
        try { ReleaseOwnedResources(); }
        catch (Exception error) { (errors ??= []).Add(error); }
        finally
        {
            if (this is UiElement element) element.ClearPointerWheelSubscribers();
        }
        if (!skipApplicationCleanup)
        {
            try { DisposeCore(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        GC.SuppressFinalize(this);
        ThrowDisposalErrors(errors);
    }

    private static void ThrowDisposalErrors(List<Exception>? errors)
    {
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing the UI node tree.", errors);
    }
    private bool StillOwnedForDisposal(UiElement? expectedParent, int? expectedOwnerThreadId) =>
        !_isDisposed && ReferenceEquals(_parent, expectedParent) && _ownerThreadId == expectedOwnerThreadId;

    private void CancelAcceptedDispose()
    {
        if (!_isDisposed) OnDisposeAbandoned();
    }

    internal virtual void OnDisposeAbandoned() { }

    private void RunBeforeDisposeCallbacksInSubtree(ref List<Exception>? errors, HashSet<UiNode> visited)
    {
        if (_isDisposed || !visited.Add(this)) return;
        UiElement? expectedParent = _parent;
        int? expectedOwnerThreadId = _ownerThreadId;
        bool wasDraining = _disposeDrainInProgress;
        _disposeDrainInProgress = true;
        try
        {
            var callbacks = _beforeDispose;
            _beforeDispose = null;
            if (callbacks is not null)
            {
                for (int i = 0; i < callbacks.Count; i++)
                {
                    try { callbacks[i](); }
                    catch (Exception error) { (errors ??= []).Add(error); }
                    if (!StillOwnedForDisposal(expectedParent, expectedOwnerThreadId))
                    {
                        if (!_isDisposed)
                        {
                            var pending = callbacks.Skip(i + 1).ToList();
                            if (_beforeDispose is { Count: > 0 } newlyRegistered) pending.AddRange(newlyRegistered);
                            _beforeDispose = pending.Count == 0 ? null : pending;
                        }
                        return;
                    }
                }
            }

            if (!StillOwnedForDisposal(expectedParent, expectedOwnerThreadId)) return;
            while (true)
            {
                UiNode? child = _children.FirstOrDefault(candidate => ReferenceEquals(candidate._parent, this) && !visited.Contains(candidate));
                if (child is null) break;
                child.RunBeforeDisposeCallbacksInSubtree(ref errors, visited);
                if (!StillOwnedForDisposal(expectedParent, expectedOwnerThreadId)) return;
            }
        }
        finally { _disposeDrainInProgress = wasDraining; }
    }

    internal virtual bool ShouldDeferDispose() => false;

    internal virtual void ReleaseOwnedResources() { }

    /// <summary>Releases resources owned by a derived node after the tree and base resources have been released.</summary>
    /// <remarks><see cref="IsDisposed"/> is already <see langword="true"/> when this hook runs. Override this method to release subclass resources; do not use it to keep the node in its former tree.</remarks>
    protected virtual void DisposeCore() { }

    private void RemoveBeforeDisposeCallback(Action callback) => _beforeDispose?.Remove(callback);

    private sealed class DisposeRegistration(UiNode owner, Action callback) : IDisposable
    {
        private UiNode? _owner = owner;
        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _owner, null);
            current?.RemoveBeforeDisposeCallback(callback);
        }
    }

    internal static void ValidateIdChange(UiElement element, string? id)
    {
        if (id is null) return;
        var scope = FindScopeRoot(element);
        if (scope is null) return;
        foreach (var candidate in EnumerateScopeElements(scope))
            if (!ReferenceEquals(candidate, element) && candidate.Id == id)
                throw new InvalidOperationException($"The id '{id}' is already used in this UI instance scope.");
    }

    private static bool IsDescendantOf(UiNode node, UiNode possibleAncestor)
    {
        for (var parent = node._parent; parent is not null; parent = parent.Parent)
            if (ReferenceEquals(parent, possibleAncestor)) return true;
        return false;
    }

    private static void ValidateInsertionScopes(UiElement parent, UiNode child)
    {
        UiRoot? destinationRoot = FindOwnerRoot(parent);
        if (destinationRoot is not null)
        {
            foreach (UiElement element in EnumerateAllElements(child))
                if (element is RadioButton radio && !ReferenceEquals(radio.Group.Owner, destinationRoot))
                    throw new InvalidOperationException("A radio button can only be placed beneath the UI root that owns its group.");
        }
        var destinationScope = FindScopeRoot(parent);
        if (destinationScope is not null && child is UiElement root && root is not UiInstance)
        {
            bool hasElementChild = false;
            foreach (UiNode incomingChild in root._children)
                if (incomingChild is UiElement) { hasElementChild = true; break; }

            if (!hasElementChild)
            {
                if (root.Id is { } incomingId)
                {
                    bool duplicate = false;
                    foreach (UiElement element in EnumerateScopeElements(destinationScope))
                    {
                        string? existingId = element.Id;
                        if (StringComparer.Ordinal.Equals(existingId, incomingId)) duplicate = true;
                    }
                    if (duplicate)
                        throw new InvalidOperationException($"The id '{incomingId}' is already used in this UI instance scope.");
                }
            }
            else
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var element in EnumerateScopeElements(destinationScope))
                    if (element.Id is { } id) ids.Add(id);
                foreach (var element in EnumerateSubtreeScopeElements(child))
                    if (element.Id is { } id && !ids.Add(id))
                        throw new InvalidOperationException($"The id '{id}' is already used in this UI instance scope.");
            }
        }
    }

    private static UiRoot? FindOwnerRoot(UiElement element)
    {
        if (element is UiRoot root) return root;
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiRoot owner) return owner;
        return null;
    }

    private static void ClearImportedStylesWhenHidden(UiElement parent, UiNode imported)
    {
        UiRoot? root = FindOwnerRoot(parent);
        if (root is null || !root.HasParticipatingStyles || !HasStoredNoneAncestor(parent)) return;
        imported.ClearStoredStyleSubtree();
    }

    private static bool HasStoredNoneAncestor(UiElement element)
    {
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current.StoredDisplay == LayoutDisplay.None) return true;
        return false;
    }

    internal void ClearStoredStylesBelow()
    {
        VerifyOwnerThread();
        foreach (UiNode child in _children) child.ClearStoredStyleBranch();
    }

    private void ClearStoredStyleBranch()
    {
        if (!HasStoredStyleOutput) return;
        ClearStoredStyleOutput();
        foreach (UiNode child in _children) child.ClearStoredStyleBranch();
    }

    private void ClearStoredStyleSubtree()
    {
        if (this is UiElement element) element.ClearStoredStyleOutput();
        else if (this is UiText text) text.ClearStoredStyleOutput();
        foreach (UiNode child in _children) child.ClearStoredStyleSubtree();
    }

    private static UiElement? FindScopeRoot(UiElement element)
    {
        if (element is UiInstance) return element;
        for (var current = element.Parent; current is not null; current = current.Parent)
            if (current is UiInstance) return current;
        if (element is UiRoot) return element;
        for (var current = element.Parent; current is not null; current = current.Parent)
            if (current is UiRoot) return current;
        return null;
    }

    internal static IEnumerable<UiElement> EnumerateScopeElements(UiElement root)
    {
        yield return root;
        foreach (var child in root._children)
        {
            if (child is UiInstance) continue;
            if (child is UiElement element) yield return element;
            foreach (var descendant in EnumerateScopeDescendants(child)) yield return descendant;
        }
    }

    private static IEnumerable<UiElement> EnumerateScopeDescendants(UiNode node)
    {
        foreach (var child in node._children)
        {
            if (child is UiInstance) continue;
            if (child is UiElement element) yield return element;
            foreach (var descendant in EnumerateScopeDescendants(child)) yield return descendant;
        }
    }

    private static IEnumerable<UiElement> EnumerateSubtreeScopeElements(UiNode node)
    {
        if (node is UiInstance) yield break;
        if (node is UiElement element) yield return element;
        foreach (var child in node._children)
            foreach (var descendant in EnumerateSubtreeScopeElements(child)) yield return descendant;
    }

    internal static IEnumerable<UiElement> EnumerateAllElements(UiNode root)
    {
        if (root is UiElement element) yield return element;
        foreach (var child in root._children)
            foreach (var descendant in EnumerateAllElements(child)) yield return descendant;
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed) throw new ObjectDisposedException(GetType().Name);
    }
}

/// <summary>A text run stored as content in a <see cref="UiElement"/>; it participates in layout and drawing but is not an element target for selectors or input.</summary>
public sealed class UiText : UiNode
{
    private string _text;
    private readonly Dictionary<object, IEffectiveStyle> _effective = new(ReferenceEqualityComparer.Instance);
    /// <summary>Gets or replaces the run's text.</summary>
    /// <remarks>Setting a different value notifies the parent tree so its content can be remeasured and redrawn. The value cannot be <see langword="null"/>.</remarks>
    public string Text
    {
        get { VerifyOwnerThread(); return _text; }
        set
        {
            VerifyOwnerThread();
            ArgumentNullException.ThrowIfNull(value);
            if (_text == value) return;
            _text = value;
            NotifyChanged(Parent is UiElement parent ? parent.ChildContentChangeKind : UiChangeKind.Content);
        }
    }
    /// <summary>Creates a detached text run.</summary>
    /// <param name="text">The run's initial text.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public UiText(string text) => _text = text ?? throw new ArgumentNullException(nameof(text));

    /// <summary>Gets the effective value and source of a style property resolved for this text run.</summary>
    /// <typeparam name="T">The value type of <paramref name="property"/>.</typeparam>
    /// <param name="property">The property to look up.</param>
    /// <param name="style">Receives the effective value and its source when one has been resolved.</param>
    /// <returns><see langword="true"/> when the run has a resolved value for the property.</returns>
    /// <remarks>A host that defers hidden branches may resolve a missing value from the current cascade. That read does not publish styles or layout.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is <see langword="null"/>.</exception>
    public bool TryGetEffectiveStyle<T>(StyleProperty<T> property, out EffectiveStyle<T> style)
    {
        VerifyOwnerThread(); ArgumentNullException.ThrowIfNull(property);
        if (_effective.TryGetValue(property, out var value))
        {
            if (value is EffectiveStyle<T> typedStyle) { style = typedStyle; return true; }
            style = new EffectiveStyle<T>((T)value.ValueUntyped!, value.Source);
            return true;
        }
        if (Parent is { } parent && UiElement.FindOwnerRootForStyle(parent) is { } root &&
            root.TryResolveHiddenStyle(this, property, out IEffectiveStyle hidden))
        {
            style = hidden is EffectiveStyle<T> typedHidden ? typedHidden :
                new EffectiveStyle<T>((T)hidden.ValueUntyped!, hidden.Source);
            return true;
        }
        if (_effective.ContainsKey(StyleProperties.Color))
        {
            if (property.Inherited && Parent is { } styleParent)
            {
                T inheritedValue = styleParent.TryGetNearestStoredStyle(property, out IEffectiveStyle inherited)
                    ? (T)inherited.ValueUntyped!
                    : property.InitialValue;
                style = new EffectiveStyle<T>(inheritedValue, new StyleSource(StyleOrigin.Inherited, InheritedFrom: styleParent));
                return true;
            }
            style = new EffectiveStyle<T>(property.InitialValue, new StyleSource(StyleOrigin.Initial));
            return true;
        }
        style = default; return false;
    }
    internal IEnumerable<IStyleProperty> EffectivePropertyKeys
    {
        get
        {
            VerifyOwnerThread();
            foreach (var property in _effective.Keys) yield return (IStyleProperty)property;
        }
    }
    internal bool TryGetEffectiveStyleBoxed(object property, out IEffectiveStyle value)
    {
        if (_effective.TryGetValue(property, out var boxed)) { value = boxed; return true; }
        value = default!; return false;
    }
    internal override void ClearStoredStyleOutput() => _effective.Clear();
    internal override bool HasStoredStyleOutput => _effective.Count != 0;
    internal void SetEffectiveStyleUntyped(IStyleProperty property, IEffectiveStyle value) => _effective[property] = value;
}
