using Gubb.Styling;
using Gubb.Controls;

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

/// <summary>A node in an ordered logical UI tree.</summary>
public abstract class UiNode : IDisposable
{
    private readonly List<UiNode> _children = [];
    private UiElement? _parent;
    private int? _ownerThreadId;
    private Action? _changed;
    private Action<UiNode, UiChangeKind>? _classifiedChanged;
    private List<Action>? _beforeDispose;
    private long _attachmentVersion;
    private long _parentLinkRevision;
    private long _childStructureRevision;
    private bool _isDisposed;
    private bool _detaching;
    private bool _disposeDrainInProgress;
    private bool _deferChangeNotifications;
    private bool _guardChildAdoptionDuringDispose;

    protected UiNode() { }
    public UiElement? Parent { get { VerifyOwnerThread(); return _parent; } }
    public IReadOnlyList<UiNode> Children { get { VerifyOwnerThread(); return Array.AsReadOnly(_children.ToArray()); } }
    // This live view is for synchronous reads; do not retain it across callbacks.
    internal IReadOnlyList<UiNode> InternalChildren { get { VerifyOwnerThread(); return _children; } }
    public bool IsDisposed => _isDisposed;
    internal int? OwnerThreadId => _ownerThreadId;
    internal long AttachmentVersion => _attachmentVersion;
    internal long ParentLinkRevision => _parentLinkRevision;
    internal long ChildStructureRevision => _childStructureRevision;
    internal bool IsDetaching => _detaching;
    internal bool IsInDisposeDrain
    {
        get
        {
            for (UiNode? current = this; current is not null; current = current._parent)
                if (current._disposeDrainInProgress) return true;
            return false;
        }
    }
    internal Action? ChangeCallback => _changed;

    internal void GuardSubtreeChildAdoptionDuringDispose(IReadOnlySet<UiNode> ownedNodes)
    {
        ArgumentNullException.ThrowIfNull(ownedNodes);
        if (!ownedNodes.Contains(this)) return;
        var pending = new Stack<UiNode>();
        pending.Push(this);
        while (pending.TryPop(out UiNode? node))
        {
            node._guardChildAdoptionDuringDispose = true;
            foreach (UiNode child in node._children)
                if (ownedNodes.Contains(child) && ReferenceEquals(child._parent, node)) pending.Push(child);
        }
    }

    internal IDisposable RegisterBeforeDispose(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        VerifyOwnerThread();
        if (_isDisposed) throw new ObjectDisposedException(GetType().Name);
        (_beforeDispose ??= []).Add(callback);
        return new DisposeRegistration(this, callback);
    }

    public void Add(UiNode child) { VerifyOwnerThread(); Insert(_children.Count, child); }
    public void Insert(int index, UiNode child)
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
        if (_ownerThreadId is int insertionThreadId) ValidateTextEditorHistoryThreads(child, insertionThreadId);
        _children.Insert(index, child); child._parent = parent; child._parentLinkRevision++; ++_childStructureRevision;
        long parentLinkRevision = child._parentLinkRevision;
        long attachmentVersion = child._attachmentVersion;
        if (_ownerThreadId is int threadId)
        {
            try { child.AttachTreeCore(threadId, _changed, _classifiedChanged); }
            catch (Exception attachError)
            {
                List<Exception> errors = [attachError];
                if (RemoveOwnedChildLink(child, parentLinkRevision, attachmentVersion))
                    try { NotifyChanged(UiChangeKind.Structure); } catch (Exception error) { errors.Add(error); }
                if (errors.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
                throw new AggregateException("UI tree insertion and rollback both failed.", errors);
            }
        }
        NotifyChanged(UiChangeKind.Structure);
    }
    public bool Remove(UiNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        VerifyOwnerThread();
        if (FindChildReference(child) < 0) return false;
        // A re-entrant Remove from an OnDetaching callback must leave the
        // parent link intact until the in-flight detach has finished.
        if (child._detaching) return false;
        long parentLinkRevision = child._parentLinkRevision;
        long attachmentVersion = child._attachmentVersion;
        bool wasAttached = child._ownerThreadId.HasValue;
        List<Exception>? errors = null;
        if (wasAttached)
            try { child.DetachTree(); } catch (Exception error) { (errors ??= []).Add(error); }
        long detachedAttachmentVersion = wasAttached ? unchecked(attachmentVersion + 1) : attachmentVersion;
        if (RemoveOwnedChildLink(child, parentLinkRevision, detachedAttachmentVersion))
            try { NotifyChanged(UiChangeKind.Structure); } catch (Exception error) { (errors ??= []).Add(error); }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while removing a UI node.", errors);
        return true;
    }

    private int FindChildReference(UiNode child)
    {
        for (int i = 0; i < _children.Count; i++)
            if (ReferenceEquals(_children[i], child)) return i;
        return -1;
    }

    private bool RemoveOwnedChildLink(UiNode child, long parentLinkRevision, long attachmentVersion)
    {
        if (!ReferenceEquals(child._parent, this) || child._parentLinkRevision != parentLinkRevision ||
            child._attachmentVersion != attachmentVersion) return false;
        int index = FindChildReference(child);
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
        if (this is not UiElement parent || _isDisposed || _detaching || _disposeDrainInProgress || HasDisposeDrainSubtree() ||
            expected._isDisposed || expected._detaching || expected._disposeDrainInProgress ||
            FindChildReference(expected) < 0 || !ReferenceEquals(expected._parent, parent))
            throw new InvalidOperationException("A child replacement requires the exact live current child.");
        if (replacement._isDisposed || replacement._detaching || replacement._parent is not null || replacement._ownerThreadId.HasValue ||
            replacement is UiRoot || ReferenceEquals(replacement, this) || IsDescendantOf(this, replacement))
            throw new InvalidOperationException("A child replacement requires a fresh detached node.");
        ValidateInsertionScopes(parent, replacement);
        if (_ownerThreadId is int ownerThreadId) ValidateTextEditorHistoryThreads(replacement, ownerThreadId);
        if (!canCommit()) return false;

        bool attached = false;
        if (_ownerThreadId is int threadId)
        {
            replacement.AttachTreeCore(threadId, _changed, _classifiedChanged);
            attached = true;
        }

        if (!canCommit())
        {
            if (attached) replacement.DetachTree();
            return false;
        }

        int index = FindChildReference(expected);
        if (_isDisposed || _detaching || _disposeDrainInProgress || HasDisposeDrainSubtree() ||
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
        commitMetadata();

        List<Exception>? errors = null;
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

    internal static void CommitRetainedTabPageTransferBatch(
        UiElement sourceTabs, UiNode[] sourceTabChildren,
        UiElement sourceHeaders, UiNode[] sourceHeaderChildren,
        UiElement destinationTabs, UiNode[] destinationTabChildren,
        UiElement destinationHeaders, UiNode[] destinationHeaderChildren,
        UiNode wrapper, UiNode header, UiNode closeButton, UiNode[] deferredStyleNodes, Action commitMetadataAndStyles)
    {
        ArgumentNullException.ThrowIfNull(commitMetadataAndStyles);
        UiElement[] parents = [sourceTabs, sourceHeaders, destinationTabs, destinationHeaders];
        if (parents.Distinct(ReferenceEqualityComparer.Instance).Count() != parents.Length)
            throw new ArgumentException("A retained TabView transfer requires four distinct parents.");
        foreach (UiElement parent in parents)
        {
            parent.VerifyOwnerThread();
            if (parent._isDisposed || parent._detaching || parent.IsInDisposeDrain || parent.HasDisposeDrainSubtree() ||
                parent._ownerThreadId != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("A retained TabView transfer requires live parents on the current attached UI thread.");
        }
        UiRoot? root = FindOwnerRoot(sourceTabs);
        UiElement? scope = FindScopeRoot(sourceTabs);
        if (root is null || scope is null || parents.Any(parent => !ReferenceEquals(FindOwnerRoot(parent), root) || !ReferenceEquals(FindScopeRoot(parent), scope)))
            throw new InvalidOperationException("A retained TabView transfer must stay within one attached root and instance scope.");

        UiNode[] moved = [wrapper, header, closeButton];
        UiElement[] from = [sourceTabs, sourceHeaders, sourceHeaders];
        UiElement[] to = [destinationTabs, destinationHeaders, destinationHeaders];
        for (int i = 0; i < moved.Length; i++)
        {
            UiNode node = moved[i];
            if (node._isDisposed || node._detaching || node.IsInDisposeDrain || node._ownerThreadId != root._ownerThreadId ||
                !ReferenceEquals(node._parent, from[i]))
                throw new InvalidOperationException("A retained TabView transfer requires the live page wrapper and its owned header pair.");
        }
        if (IsDescendantOf(destinationTabs, wrapper))
            throw new InvalidOperationException("A retained TabView transfer cannot move a page into its own subtree.");

        UiNode[][] desired = [sourceTabChildren, sourceHeaderChildren, destinationTabChildren, destinationHeaderChildren];
        for (int i = 0; i < parents.Length; i++)
            ValidateTransferChildren(parents[i], desired[i], moved, from, to);

        if (deferredStyleNodes.Distinct(ReferenceEqualityComparer.Instance).Count() != deferredStyleNodes.Length ||
            deferredStyleNodes.Any(node => node._isDisposed || node._detaching || node.IsInDisposeDrain ||
                node._ownerThreadId != root._ownerThreadId || node._deferChangeNotifications))
            throw new InvalidOperationException("A retained TabView transfer requires live, unshared style targets.");

        long[] revisions = parents.Select(parent => checked(parent._childStructureRevision + 1)).ToArray();
        for (int i = 0; i < parents.Length; i++) parents[i]._children.EnsureCapacity(desired[i].Length);

        foreach (UiNode node in deferredStyleNodes) node._deferChangeNotifications = true;
        for (int i = 0; i < parents.Length; i++)
        {
            List<UiNode> children = parents[i]._children;
            children.Clear();
            children.AddRange(desired[i]);
            parents[i]._childStructureRevision = revisions[i];
        }
        for (int i = 0; i < moved.Length; i++) { moved[i]._parent = to[i]; moved[i]._parentLinkRevision++; }
        List<Exception>? errors = null;
        try { commitMetadataAndStyles(); } catch (Exception error) { (errors ??= []).Add(error); }
        finally { foreach (UiNode node in deferredStyleNodes) node._deferChangeNotifications = false; }
        foreach (UiElement parent in parents)
            try { parent.NotifyChanged(UiChangeKind.Structure); } catch (Exception error) { (errors ??= []).Add(error); }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("A retained TabView transfer completed with errors.", errors);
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

    private static void ValidateTransferChildren(UiElement parent, IReadOnlyList<UiNode> desired,
        UiNode[] moved, UiElement[] from, UiElement[] to)
    {
        if (desired.Count != desired.Distinct(ReferenceEqualityComparer.Instance).Count())
            throw new InvalidOperationException("A retained TabView transfer cannot duplicate a child.");
        var expected = new HashSet<UiNode>(parent._children, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < moved.Length; i++)
        {
            if (ReferenceEquals(from[i], parent)) expected.Remove(moved[i]);
            if (ReferenceEquals(to[i], parent)) expected.Add(moved[i]);
        }
        if (expected.Count != desired.Count || desired.Any(node => !expected.Contains(node)) ||
            desired.Any(node => !ReferenceEquals(node._parent, parent) && !moved.Contains(node, ReferenceEqualityComparer.Instance)))
            throw new InvalidOperationException("The retained TabView transfer child lists changed before commit.");
    }

    private static bool IsCurrentChildOrder(List<UiNode> current, IReadOnlyList<UiNode> permutation)
    {
        for (int i = 0; i < permutation.Count; i++)
            if (!ReferenceEquals(current[i], permutation[i])) return false;
        return true;
    }

    internal void AttachTree(int ownerThreadId, Action? changed)
    {
        ThrowIfDisposed();
        if (_ownerThreadId.HasValue) throw new InvalidOperationException("The UI node is already attached.");
        ValidateTextEditorHistoryThreads(this, ownerThreadId);
        AttachTreeCore(ownerThreadId, changed, null);
    }

    internal void AttachTreeClassified(int ownerThreadId, Action<UiChangeKind> classifiedChanged)
    {
        ArgumentNullException.ThrowIfNull(classifiedChanged);
        ThrowIfDisposed();
        if (_ownerThreadId.HasValue) throw new InvalidOperationException("The UI node is already attached.");
        ValidateTextEditorHistoryThreads(this, ownerThreadId);
        AttachTreeCore(ownerThreadId, null, (_, kind) => classifiedChanged(kind));
    }

    internal void AttachTreeClassified(Action<UiNode, UiChangeKind> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        ThrowIfDisposed();
        if (_ownerThreadId.HasValue) throw new InvalidOperationException("The UI node is already attached.");
        ValidateTextEditorHistoryThreads(this, Environment.CurrentManagedThreadId);
        AttachTreeCore(Environment.CurrentManagedThreadId, null, changed);
    }

    private static void ValidateTextEditorHistoryThreads(UiNode subtree, int ownerThreadId)
    {
        foreach (UiElement element in EnumerateAllElements(subtree))
            if (element is TextEditor editor) editor.ValidateHistoryOwnerThread(ownerThreadId);
    }

    private void AttachTreeCore(int ownerThreadId, Action? changed, Action<UiNode, UiChangeKind>? classifiedChanged)
    {
        ThrowIfDisposed();
        if (_ownerThreadId.HasValue) throw new InvalidOperationException("The UI node is already attached.");
        _ownerThreadId = ownerThreadId; _changed = changed; _classifiedChanged = classifiedChanged;
        List<UiNode>? attachedChildren = null;
        var ownerAttached = false;
        try
        {
            if (this is UiElement element) { ownerAttached = true; element.OnOwnerAttached(changed); }
            foreach (UiNode child in _children)
            {
                child.AttachTreeCore(ownerThreadId, changed, classifiedChanged);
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
            _changed = null; _classifiedChanged = null; _ownerThreadId = null;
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
            _changed = null; _classifiedChanged = null; _ownerThreadId = null;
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
    internal bool HasDetachingSubtree()
    {
        if (_detaching) return true;
        foreach (UiNode child in _children)
            if (ReferenceEquals(child._parent, this) && child.HasDetachingSubtree()) return true;
        return false;
    }
    internal bool HasDisposeDrainSubtree()
    {
        if (_disposeDrainInProgress) return true;
        foreach (UiNode child in _children)
            if (ReferenceEquals(child._parent, this) && child.HasDisposeDrainSubtree()) return true;
        return false;
    }
    internal void NotifyChanged(UiChangeKind kind = UiChangeKind.Unknown)
    {
        if (_deferChangeNotifications) return;
        _classifiedChanged?.Invoke(this, kind);
        _changed?.Invoke();
    }

    public void Dispose() => Dispose(null);

    private void Dispose(GuardedDisposalContext? inheritedContext)
    {
        if (_isDisposed) return;
        if (this is UiRoot && _ownerThreadId.HasValue)
            throw new InvalidOperationException("A UI root cannot be disposed while attached to a host.");
        VerifyOwnerThread();
        if (ShouldDeferDispose()) return;
        GuardedDisposalContext? context = inheritedContext;
        if (context is null && _guardChildAdoptionDuringDispose)
            context = GuardedDisposalContext.Capture(this);
        UiNode[]? guardedChildren = context?.GetChildren(this);
        List<Exception>? errors = null;
        if (context is null) DrainBeforeDisposeSubtree(ref errors);
        else DrainBeforeDisposeSubtree(ref errors, context);
        if (context is not null && !context.OwnsCurrentState(this))
        {
            if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing the UI node tree.", errors);
            return;
        }
        try
        {
            if (_parent is not null)
            {
                UiElement parent = _parent;
                try { parent.Remove(this); }
                finally { context?.AcceptRemoval(this, parent); }
            }
            else if (_ownerThreadId.HasValue)
            {
                try { DetachTree(); }
                finally { context?.AcceptDetachment(this); }
            }
        }
        catch (Exception error) { (errors ??= []).Add(error); }
        if (context is not null && !context.OwnsCurrentState(this))
        {
            if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing the UI node tree.", errors);
            return;
        }

        if (context is null)
        {
            foreach (UiNode child in _children.ToArray())
            {
                try { Remove(child); }
                catch (Exception error) { (errors ??= []).Add(error); }
                try { child.Dispose(); }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
        }
        else
        {
            foreach (UiNode child in guardedChildren ?? [])
            {
                if (!context!.OwnsCurrentState(this)) break;
                if (this is not UiElement parent || !context!.OwnsCurrentLink(parent, child)) continue;
                try { parent.Remove(child); }
                catch (Exception error) { (errors ??= []).Add(error); }
                if (!context.AcceptRemoval(child, parent)) continue;
                try { child.Dispose(context); }
                catch (Exception error) { (errors ??= []).Add(error); }
                if (!context.OwnsCurrentState(this)) break;
            }
        }

        if (context is not null && !context.OwnsCurrentState(this))
        {
            if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing the UI node tree.", errors);
            return;
        }
        if (context is not null && _children.Count != 0)
        {
            if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing the UI node tree.", errors);
            return;
        }

        _isDisposed = true;
        try { DisposeCore(); }
        catch (Exception error) { (errors ??= []).Add(error); }
        GC.SuppressFinalize(this);

        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 }) throw new AggregateException("One or more errors occurred while disposing the UI node tree.", errors);
    }

    private sealed class NodeDisposeStamp(UiElement? parent, long parentLinkRevision,
        long attachmentVersion, bool wasAttached, UiNode[] children)
    {
        internal UiElement? Parent { get; set; } = parent;
        internal long ParentLinkRevision { get; set; } = parentLinkRevision;
        internal long AttachmentVersion { get; set; } = attachmentVersion;
        internal bool WasAttached { get; set; } = wasAttached;
        internal UiNode[] Children { get; } = children;
    }

    private sealed class GuardedDisposalContext
    {
        private readonly Dictionary<UiNode, NodeDisposeStamp> _stamps = new(ReferenceEqualityComparer.Instance);

        private GuardedDisposalContext(UiNode root)
        {
            var pending = new Stack<UiNode>();
            var visited = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
            pending.Push(root);
            while (pending.TryPop(out UiNode? node))
            {
                if (!visited.Add(node)) continue;
                UiNode[] children = node._children.ToArray();
                _stamps[node] = new NodeDisposeStamp(node._parent, node._parentLinkRevision,
                    node._attachmentVersion, node._ownerThreadId.HasValue, children);
                foreach (UiNode child in children) pending.Push(child);
            }
        }

        internal static GuardedDisposalContext Capture(UiNode root) => new(root);
        internal UiNode[]? GetChildren(UiNode node) => _stamps.TryGetValue(node, out NodeDisposeStamp? stamp) ? stamp.Children : null;

        internal bool OwnsCurrentLink(UiNode parent, UiNode child) =>
            _stamps.TryGetValue(child, out NodeDisposeStamp? stamp) &&
            ReferenceEquals(stamp.Parent, parent) && ReferenceEquals(child._parent, parent) &&
            child._parentLinkRevision == stamp.ParentLinkRevision &&
            child._attachmentVersion == stamp.AttachmentVersion &&
            child._ownerThreadId.HasValue == stamp.WasAttached;

        internal bool OwnsCurrentState(UiNode node) =>
            _stamps.TryGetValue(node, out NodeDisposeStamp? stamp) &&
            ReferenceEquals(node._parent, stamp.Parent) &&
            node._parentLinkRevision == stamp.ParentLinkRevision &&
            node._attachmentVersion == stamp.AttachmentVersion &&
            node._ownerThreadId.HasValue == stamp.WasAttached;

        internal bool AcceptRemoval(UiNode child, UiElement parent)
        {
            if (!_stamps.TryGetValue(child, out NodeDisposeStamp? stamp) ||
                !ReferenceEquals(stamp.Parent, parent) ||
                child._parent is not null ||
                child._parentLinkRevision != unchecked(stamp.ParentLinkRevision + 1)) return false;
            return NormalizeDetachedSubtree(child, stamp, unchecked(stamp.ParentLinkRevision + 1));
        }

        internal bool AcceptDetachment(UiNode root)
        {
            if (!_stamps.TryGetValue(root, out NodeDisposeStamp? stamp) || root._parent is not null ||
                !ReferenceEquals(stamp.Parent, null) || root._parentLinkRevision != stamp.ParentLinkRevision) return false;
            return NormalizeDetachedSubtree(root, stamp, stamp.ParentLinkRevision);
        }

        private bool NormalizeDetachedSubtree(UiNode root, NodeDisposeStamp rootStamp, long rootParentLinkRevision)
        {
            long rootExpectedAttachmentVersion = rootStamp.WasAttached
                ? unchecked(rootStamp.AttachmentVersion + 1)
                : rootStamp.AttachmentVersion;
            if (root._attachmentVersion != rootExpectedAttachmentVersion || root._ownerThreadId.HasValue) return false;
            rootStamp.Parent = null;
            rootStamp.ParentLinkRevision = rootParentLinkRevision;
            rootStamp.AttachmentVersion = rootExpectedAttachmentVersion;
            rootStamp.WasAttached = false;
            var pending = new Stack<UiNode>();
            var visited = new HashSet<UiNode>(ReferenceEqualityComparer.Instance);
            pending.Push(root);
            while (pending.TryPop(out UiNode? node))
            {
                if (!visited.Add(node) || !_stamps.TryGetValue(node, out NodeDisposeStamp? stamp)) continue;
                bool stillOwned = ReferenceEquals(node._parent, stamp.Parent) &&
                    node._parentLinkRevision == stamp.ParentLinkRevision;
                long expectedAttachmentVersion = stamp.WasAttached
                    ? unchecked(stamp.AttachmentVersion + 1)
                    : stamp.AttachmentVersion;
                if (stillOwned && node._attachmentVersion == expectedAttachmentVersion && !node._ownerThreadId.HasValue)
                {
                    stamp.AttachmentVersion = expectedAttachmentVersion;
                    stamp.WasAttached = false;
                    foreach (UiNode child in stamp.Children) pending.Push(child);
                }
            }
            return true;
        }
    }

    internal virtual bool ShouldDeferDispose() => false;

    protected virtual void DisposeCore() { }

    private void DrainBeforeDisposeSubtree(ref List<Exception>? errors)
    {
        bool wasDraining = _disposeDrainInProgress;
        _disposeDrainInProgress = true;
        try
        {
            var callbacks = _beforeDispose;
            _beforeDispose = null;
            if (callbacks is not null)
            {
                foreach (var callback in callbacks)
                {
                    try { callback(); }
                    catch (Exception error) { (errors ??= []).Add(error); }
                }
            }

            foreach (var child in _children.ToArray()) child.DrainBeforeDisposeSubtree(ref errors);
        }
        finally { _disposeDrainInProgress = wasDraining; }
    }

    private void DrainBeforeDisposeSubtree(ref List<Exception>? errors, GuardedDisposalContext context)
    {
        if (!context.OwnsCurrentState(this)) return;
        bool wasDraining = _disposeDrainInProgress;
        _disposeDrainInProgress = true;
        try
        {
            var callbacks = _beforeDispose;
            _beforeDispose = null;
            if (callbacks is not null)
            {
                foreach (var callback in callbacks)
                {
                    try { callback(); }
                    catch (Exception error) { (errors ??= []).Add(error); }
                    if (!context.OwnsCurrentState(this)) break;
                }
            }

            if (!context.OwnsCurrentState(this)) return;
            if (this is not UiElement parent) return;
            foreach (UiNode child in context.GetChildren(this) ?? [])
            {
                if (!context.OwnsCurrentLink(parent, child)) continue;
                child.DrainBeforeDisposeSubtree(ref errors, context);
                if (!context.OwnsCurrentState(this)) return;
            }
        }
        finally { _disposeDrainInProgress = wasDraining; }
    }

    private void RemoveBeforeDispose(Action callback) => _beforeDispose?.Remove(callback);

    private sealed class DisposeRegistration(UiNode owner, Action callback) : IDisposable
    {
        private UiNode? _owner = owner;
        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _owner, null);
            current?.RemoveBeforeDispose(callback);
        }
    }

    internal static void ValidateIdChange(UiElement element, string? id)
    {
        if (id is null) return;
        var scope = FindScopeRoot(element);
        if (scope is null) return;
        foreach (var candidate in EnumerateScope(scope))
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
                string? incomingId = root.Id;
                bool duplicate = false;
                foreach (UiElement element in EnumerateScope(destinationScope))
                {
                    string? existingId = element.Id;
                    if (incomingId is not null && StringComparer.Ordinal.Equals(existingId, incomingId))
                        duplicate = true;
                }
                if (duplicate)
                    throw new InvalidOperationException($"The id '{incomingId}' is already used in this UI instance scope.");
            }
            else
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var element in EnumerateScope(destinationScope))
                    if (element.Id is { } id) ids.Add(id);
                foreach (var element in EnumerateSubtreeScope(child))
                    if (element.Id is { } id && !ids.Add(id))
                        throw new InvalidOperationException($"The id '{id}' is already used in this UI instance scope.");
            }
        }
        ValidateNestedInstanceScopes(child);
    }

    private static UiRoot? FindOwnerRoot(UiElement element)
    {
        if (element is UiRoot root) return root;
        for (UiElement? current = element; current is not null; current = current.Parent)
            if (current is UiRoot owner) return owner;
        return null;
    }

    private static void ValidateNestedInstanceScopes(UiNode node)
    {
        if (node is UiInstance instance) ValidateScope(instance);
        foreach (var child in node._children) ValidateNestedInstanceScopes(child);
    }

    private static void ValidateScope(UiElement root)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in EnumerateScope(root))
            if (element.Id is { } id && !ids.Add(id))
                throw new InvalidOperationException($"The id '{id}' is already used in this UI instance scope.");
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

    internal static IEnumerable<UiElement> EnumerateScope(UiElement root)
    {
        yield return root;
        foreach (var child in root._children)
        {
            if (child is UiInstance) continue;
            if (child is UiElement element) yield return element;
            foreach (var descendant in EnumerateScopeChildren(child)) yield return descendant;
        }
    }

    private static IEnumerable<UiElement> EnumerateScopeChildren(UiNode node)
    {
        foreach (var child in node._children)
        {
            if (child is UiInstance) continue;
            if (child is UiElement element) yield return element;
            foreach (var descendant in EnumerateScopeChildren(child)) yield return descendant;
        }
    }

    private static IEnumerable<UiElement> EnumerateSubtreeScope(UiNode node)
    {
        if (node is UiInstance) yield break;
        if (node is UiElement element) yield return element;
        foreach (var child in node._children)
            foreach (var descendant in EnumerateSubtreeScope(child)) yield return descendant;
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

/// <summary>A text run in the logical tree. Text is content, not a selector target.</summary>
public sealed class UiText : UiNode
{
    private string _text;
    private readonly Dictionary<object, IEffectiveStyle> _effective = new(ReferenceEqualityComparer.Instance);
    public string Text
    {
        get { VerifyOwnerThread(); return _text; }
        set { VerifyOwnerThread(); ArgumentNullException.ThrowIfNull(value); if (_text == value) return; _text = value; NotifyChanged(Parent is Label or Button or LinkLabel ? UiChangeKind.LabelContent : Parent is UiElement and not Control ? UiChangeKind.InlineContent : UiChangeKind.Content); }
    }
    public UiText(string text) => _text = text ?? throw new ArgumentNullException(nameof(text));

    public bool TryGetEffective<T>(StyleProperty<T> property, out EffectiveStyle<T> style)
    {
        VerifyOwnerThread(); ArgumentNullException.ThrowIfNull(property);
        if (_effective.TryGetValue(property, out var value))
        {
            if (value is EffectiveStyle<T> typedStyle) { style = typedStyle; return true; }
            style = new EffectiveStyle<T>((T)value.ValueUntyped!, value.Source);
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
    internal bool TryGetEffectiveBoxed(object property, out IEffectiveStyle value)
    {
        if (_effective.TryGetValue(property, out var boxed)) { value = boxed; return true; }
        value = default!; return false;
    }
    internal void SetEffectiveUntyped(IStyleProperty property, IEffectiveStyle value) => _effective[property] = value;
}
