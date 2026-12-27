using Gubb.Assets;

namespace Gubb.Controls;

/// <summary>A retained tree item that can own child nodes.</summary>
/// <remarks>A new node is detached. Inserting it into a tree assigns that tree's UI-thread ownership to the entire subtree; removing it detaches the subtree. Access an attached node on its tree's UI thread.</remarks>
public sealed class TreeNode
{
    private readonly List<TreeNode> _nodes = [];
    private string _text;
    private IconImage? _icon;
    private bool _isExpanded;
    private bool _isChecked;
    private TreeNode? _parent;
    private TreeView? _treeView;
    private readonly string? _key;

    /// <summary>Creates a detached node without a key.</summary>
    /// <param name="text">The node's single-line caption.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The caption contains control or line-separator characters, or malformed UTF-16.</exception>
    public TreeNode(string text) => _text = ValidateText(text);
    /// <summary>Creates a detached node with a key used for lookup.</summary>
    /// <param name="text">The node's single-line caption.</param>
    /// <param name="key">A non-blank key without control or line-separator characters.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The caption is invalid, or the key is blank, contains control or line-separator characters, or malformed UTF-16.</exception>
    public TreeNode(string text, string key)
    {
        _text = ValidateText(text);
        _key = ValidateKey(key);
    }

    /// <summary>Gets the immutable optional lookup key supplied at construction.</summary>
    /// <remarks>Keys need only be unique within the destination hierarchy. Inserting a subtree rejects a duplicate key already in that hierarchy, even while it is detached.</remarks>
    public string? Key { get { VerifyOwner(); return _key; } }

    /// <summary>Gets or sets the node's single-line caption.</summary>
    /// <remarks>Changing an attached node updates its visible row. Assigning the current text has no effect.</remarks>
    /// <exception cref="ArgumentNullException">The assigned value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The text contains control or line-separator characters, or malformed UTF-16.</exception>
    public string Text
    {
        get { VerifyOwner(); return _text; }
        set
        {
            VerifyOwner();
            string valid = ValidateText(value);
            if (_text == valid) return;
            _text = valid;
            _treeView?.OnNodeTextChanged(this);
        }
    }

    /// <summary>Gets or sets the optional immutable image shown before this node's caption.</summary>
    public IconImage? Icon
    {
        get { VerifyOwner(); return _icon; }
        set
        {
            VerifyOwner();
            if (ReferenceEquals(_icon, value)) return;
            bool hadIcon = _icon is not null;
            _icon = value;
            _treeView?.OnNodeIconChanged(this, hadIcon, value is not null);
        }
    }

    /// <summary>Gets or sets whether this node's children are expanded.</summary>
    /// <remarks>Children are visible only when this node and every ancestor are expanded. When collapsing a branch containing the selected node, the tree selects this node before publishing the resulting selection change.</remarks>
    public bool IsExpanded
    {
        get { VerifyOwner(); return _isExpanded; }
        set
        {
            VerifyOwner();
            if (_isExpanded == value) return;
            if (_treeView is { } tree) tree.SetExpanded(this, value);
            else _isExpanded = value;
        }
    }

    /// <summary>Gets or sets the node's retained check state.</summary>
    /// <remarks>An attached tree raises <see cref="TreeView.NodeCheckedChanged"/> when this value changes, even when its check boxes are hidden.</remarks>
    public bool IsChecked
    {
        get { VerifyOwner(); return _isChecked; }
        set
        {
            VerifyOwner();
            if (_isChecked == value) return;
            bool oldValue = _isChecked;
            _isChecked = value;
            _treeView?.OnNodeCheckedChanged(this, oldValue, value);
        }
    }

    /// <summary>Gets this node's parent, or <see langword="null"/> when it is a root.</summary>
    /// <remarks>A node can have a parent while its whole subtree is detached from a <see cref="TreeView"/>.</remarks>
    public TreeNode? Parent { get { VerifyOwner(); return _parent; } }
    /// <summary>Gets the tree that owns this node, or <see langword="null"/> while it is detached.</summary>
    public TreeView? TreeView { get { VerifyOwner(); return _treeView; } }
    /// <summary>Gets a read-only snapshot of this node's immediate children.</summary>
    public IReadOnlyList<TreeNode> Nodes { get { VerifyOwner(); return Array.AsReadOnly(_nodes.ToArray()); } }

    /// <summary>Appends a detached child node.</summary>
    /// <param name="node">The node to append.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The node is already attached here or elsewhere, or adding it would create a cycle.</exception>
    /// <exception cref="ArgumentException">A key in the incoming subtree duplicates a key already in the destination tree.</exception>
    public void AddNode(TreeNode node)
    {
        VerifyOwner();
        InsertNode(_nodes.Count, node);
    }

    /// <summary>Inserts a detached node among this node's children.</summary>
    /// <param name="index">The zero-based insertion index, from zero through <see cref="Nodes"/> count.</param>
    /// <param name="node">The root of the detached subtree to insert.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the insertion range.</exception>
    /// <exception cref="InvalidOperationException">The incoming node is attached already, or insertion would create a cycle.</exception>
    /// <exception cref="ArgumentException">A key in the incoming subtree duplicates a key in the destination tree.</exception>
    public void InsertNode(int index, TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        VerifyOwner(); node.VerifyOwner();
        if ((uint)index > (uint)_nodes.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (node._parent is not null || node._treeView is not null)
            throw new InvalidOperationException("A tree node must be removed before it can be inserted elsewhere.");
        for (TreeNode? ancestor = this; ancestor is not null; ancestor = ancestor._parent)
            if (ReferenceEquals(ancestor, node)) throw new InvalidOperationException("A tree cannot contain a cycle.");
        if (ReferenceEquals(node, this)) throw new InvalidOperationException("A tree cannot contain a cycle.");
        if (_treeView is { } tree) tree.InsertChild(this, index, node);
        else
        {
            ValidateIncomingKeys(node, [GetTopmost(this)], nameof(node));
            InsertDetached(index, node);
        }
    }

    /// <summary>Removes and detaches one of this node's immediate children.</summary>
    /// <param name="node">The child to remove.</param>
    /// <returns><see langword="true"/> if <paramref name="node"/> was an immediate child; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    public bool RemoveNode(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        VerifyOwner(); node.VerifyOwner();
        if (!ReferenceEquals(node._parent, this)) return false;
        if (_treeView is { } tree) return tree.RemoveChild(this, node);
        _nodes.Remove(node); node._parent = null; return true;
    }

    /// <summary>Removes and detaches all immediate child subtrees.</summary>
    public void ClearNodes()
    {
        VerifyOwner();
        if (_treeView is { } tree) { tree.ClearChildren(this); return; }
        foreach (TreeNode child in _nodes) child._parent = null;
        _nodes.Clear();
    }

    internal List<TreeNode> MutableNodes => _nodes;
    internal TreeNode? RawParent { get => _parent; set => _parent = value; }
    internal TreeView? RawTreeView { get => _treeView; set => _treeView = value; }
    internal string RawText { get => _text; set => _text = value; }
    internal IconImage? RawIcon => _icon;
    internal string? RawKey => _key;
    internal bool RawExpanded { get => _isExpanded; set => _isExpanded = value; }
    internal bool RawIsChecked { get => _isChecked; set => _isChecked = value; }

    private void InsertDetached(int index, TreeNode node)
    {
        _nodes.Insert(index, node); node._parent = this;
    }

    internal void VerifyOwner() => _treeView?.VerifyNodeModelReady();

    internal static void ValidateIncomingKeys(TreeNode incoming, IEnumerable<TreeNode> destinationRoots, string parameterName)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (TreeNode root in destinationRoots)
            Visit(root, key => keys.Add(key));
        var incomingKeys = new HashSet<string>(StringComparer.Ordinal);
        Visit(incoming, key =>
        {
            if (!incomingKeys.Add(key) || keys.Contains(key))
                throw new ArgumentException($"Tree node key '{key}' is already present in the destination component.", parameterName);
        });
    }

    private static TreeNode GetTopmost(TreeNode node)
    {
        while (node._parent is { } parent) node = parent;
        return node;
    }

    private static void Visit(TreeNode node, Action<string> visitKey)
    {
        if (node._key is { } key) visitKey(key);
        foreach (TreeNode child in node._nodes) Visit(child, visitKey);
    }

    internal static string ValidateKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("A tree node key cannot be blank.", nameof(key));
        for (int i = 0; i < key.Length; i++)
        {
            char value = key[i];
            if (char.IsControl(value) || value is '\u2028' or '\u2029')
                throw new ArgumentException("A tree node key cannot contain control or line-separator characters.", nameof(key));
            if (char.IsHighSurrogate(value))
            {
                if (i + 1 >= key.Length || !char.IsLowSurrogate(key[++i]))
                    throw new ArgumentException("A tree node key must contain well-formed UTF-16.", nameof(key));
            }
            else if (char.IsLowSurrogate(value))
                throw new ArgumentException("A tree node key must contain well-formed UTF-16.", nameof(key));
        }
        return key;
    }

    private static string ValidateText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (int i = 0; i < text.Length; i++)
        {
            char value = text[i];
            if (char.IsControl(value) || value is '\u2028' or '\u2029')
                throw new ArgumentException("Tree node text must be a single line without control characters.", nameof(text));
            if (char.IsHighSurrogate(value))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[++i]))
                    throw new ArgumentException("Tree node text must contain well-formed UTF-16.", nameof(text));
            }
            else if (char.IsLowSurrogate(value))
                throw new ArgumentException("Tree node text must contain well-formed UTF-16.", nameof(text));
        }
        return text;
    }
}

/// <summary>Provides the node and values for a tree check-state change.</summary>
/// <remarks>The values describe the change when raised; they do not update if the node changes again.</remarks>
/// <param name="node">The node whose state changed.</param><param name="oldValue">Its state before the change.</param><param name="newValue">Its state after the change.</param>
public sealed class TreeViewNodeCheckedChangedEventArgs(TreeNode node, bool oldValue, bool newValue) : EventArgs
{
    /// <summary>Gets the changed node.</summary>
    public TreeNode Node { get; } = node;
    /// <summary>Gets the check state before the change.</summary>
    public bool OldValue { get; } = oldValue;
    /// <summary>Gets the check state after the change.</summary>
    public bool NewValue { get; } = newValue;
}

/// <summary>Provides the selected node before and after a tree selection change.</summary>
/// <remarks>The references describe the change when raised; they do not update if the selection changes again.</remarks>
/// <param name="oldNode">The previously selected node, or <see langword="null"/>.</param><param name="newNode">The newly selected node, or <see langword="null"/>.</param>
public sealed class TreeViewSelectionChangedEventArgs(TreeNode? oldNode, TreeNode? newNode) : EventArgs
{
    /// <summary>Gets the previously selected node.</summary>
    public TreeNode? OldNode { get; } = oldNode;
    /// <summary>Gets the newly selected node.</summary>
    public TreeNode? NewNode { get; } = newNode;
}

/// <summary>Provides the node and new expansion state for a tree expansion change.</summary>
/// <remarks>The value describes the change when raised; it does not update if the node changes again.</remarks>
/// <param name="node">The node whose expansion state changed.</param><param name="isExpanded">The new expansion state.</param>
public sealed class TreeViewExpansionChangedEventArgs(TreeNode node, bool isExpanded) : EventArgs
{
    /// <summary>Gets the changed node.</summary>
    public TreeNode Node { get; } = node;
    /// <summary>Gets whether the node is now expanded.</summary>
    public bool IsExpanded { get; } = isExpanded;
}

/// <summary>Provides a proposed caption for a TreeView node.</summary>
/// <remarks>Handling this event does not change the node. Assign <see cref="TreeNode.Text"/> after the application accepts the proposal.</remarks>
public sealed class TreeViewLabelEditRequestedEventArgs(TreeNode node, string originalText, string proposedText) : EventArgs
{
    /// <summary>Gets the node whose caption was edited.</summary>
    public TreeNode Node { get; } = node;
    /// <summary>Gets the caption when editing began.</summary>
    public string OriginalText { get; } = originalText;
    /// <summary>Gets the text submitted by the user.</summary>
    public string ProposedText { get; } = proposedText;
}
