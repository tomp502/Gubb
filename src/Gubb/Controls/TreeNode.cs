using Gubb.Assets;

namespace Gubb.Controls;

/// <summary>A retained item in a <see cref="TreeView"/>.</summary>
public sealed class TreeNode
{
    private readonly List<TreeNode> _nodes = [];
    private string _text;
    private RasterImage? _icon;
    private bool _isExpanded;
    private bool _isChecked;
    private TreeNode? _parent;
    private TreeView? _treeView;
    private readonly string? _key;

    public TreeNode(string text) => _text = ValidateText(text);
    public TreeNode(string text, string key)
    {
        _text = ValidateText(text);
        _key = ValidateKey(key);
    }

    public string? Key { get { VerifyOwner(); return _key; } }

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
    public RasterImage? Icon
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

    public TreeNode? Parent { get { VerifyOwner(); return _parent; } }
    public TreeView? TreeView { get { VerifyOwner(); return _treeView; } }
    public IReadOnlyList<TreeNode> Nodes { get { VerifyOwner(); return Array.AsReadOnly(_nodes.ToArray()); } }

    public void AddNode(TreeNode node)
    {
        VerifyOwner();
        InsertNode(_nodes.Count, node);
    }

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

    public bool RemoveNode(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        VerifyOwner(); node.VerifyOwner();
        if (!ReferenceEquals(node._parent, this)) return false;
        if (_treeView is { } tree) return tree.RemoveChild(this, node);
        _nodes.Remove(node); node._parent = null; return true;
    }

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
    internal RasterImage? RawIcon => _icon;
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

public sealed class TreeViewNodeCheckedChangedEventArgs(TreeNode node, bool oldValue, bool newValue) : EventArgs
{
    public TreeNode Node { get; } = node;
    public bool OldValue { get; } = oldValue;
    public bool NewValue { get; } = newValue;
}

public sealed class TreeViewSelectionChangedEventArgs(TreeNode? oldNode, TreeNode? newNode) : EventArgs
{
    public TreeNode? OldNode { get; } = oldNode;
    public TreeNode? NewNode { get; } = newNode;
}

public sealed class TreeViewExpansionChangedEventArgs(TreeNode node, bool isExpanded) : EventArgs
{
    public TreeNode Node { get; } = node;
    public bool IsExpanded { get; } = isExpanded;
}
