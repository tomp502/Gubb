using System.Text;
using System.Text.Json;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Controls;

public partial class TreeView
{
    private enum CompiledLoadPhase { Ready, Pending, Initialising, Failed }

    private List<UiNode> _compiledInitialScaffold = [];
    private UiText? _compiledEmptyCaptionText;
    private CompiledLoadPhase _compiledLoadPhase = CompiledLoadPhase.Ready;
    private TreeViewCompiledModel? _stagedCompiledModel;
    private bool? _stagedCompiledIsEnabled;
    private bool? _stagedCompiledIsTabStop;

    internal static TreeView CreateForCompiledLoading()
    {
        var tree = new TreeView { _compiledLoadPhase = CompiledLoadPhase.Pending };
        tree.CaptureInitialCompiledScaffold();
        return tree;
    }

    /// <summary>Creates a tree subclass instance for use by a compiled control factory.</summary>
    /// <param name="construction">The construction data passed by the compiled control factory.</param>
    /// <remarks>This constructor marks the tree as awaiting its compiled model, which the loader stages after construction. Use the parameterless constructor for an application-created tree.</remarks>
    protected TreeView(Gubb.Compilation.CompiledControlConstruction construction)
        : this()
    {
        _compiledLoadPhase = CompiledLoadPhase.Pending;
        CaptureInitialCompiledScaffold();
    }
    internal bool IsPendingCompiledLoad => _compiledLoadPhase == CompiledLoadPhase.Pending;

    internal static bool IsValidCompiledModel(string json)
    {
        try { _ = TreeViewCompiledModel.Parse(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal void SetCompiledModel(string json)
    {
        VerifyTreeThread();
        if (_compiledLoadPhase != CompiledLoadPhase.Pending || _stagedCompiledModel is not null)
            throw new InvalidOperationException("A compiled TreeView model can be staged once while pending.");
        _stagedCompiledModel = TreeViewCompiledModel.Parse(json);
    }

    internal void StageCompiledState(string property, bool value)
    {
        VerifyTreeThread();
        if (_compiledLoadPhase != CompiledLoadPhase.Pending)
            throw new InvalidOperationException("Compiled TreeView state can only be staged while pending.");
        switch (property)
        {
            case "is-enabled" when !_stagedCompiledIsEnabled.HasValue:
                _stagedCompiledIsEnabled = value;
                break;
            case "is-tab-stop" when !_stagedCompiledIsTabStop.HasValue:
                _stagedCompiledIsTabStop = value;
                break;
            case "is-enabled" or "is-tab-stop":
                throw new InvalidOperationException("A compiled TreeView state property can only be staged once.");
            default:
                throw new InvalidOperationException($"Unknown compiled TreeView state property '{property}'.");
        }
    }

    internal bool StagedMetadataMatches(string json, bool? isEnabled, bool? isTabStop)
    {
        if (_compiledLoadPhase != CompiledLoadPhase.Pending || _stagedCompiledModel is null ||
            _stagedCompiledIsEnabled != isEnabled || _stagedCompiledIsTabStop != isTabStop) return false;
        try { return _stagedCompiledModel.SemanticallyEquals(TreeViewCompiledModel.Parse(json)); }
        catch (InvalidDataException) { return false; }
    }

    internal bool IsCompiledScaffoldPristine()
    {
        if (_compiledLoadPhase != CompiledLoadPhase.Pending || IsDisposed ||
            OwnerThreadId.HasValue || Parent is not null || _nodes.Count != 0 || _visuals.Count != 0 || _selectedNode is not null || _checkBoxes)
            return false;
        if (_compiledInitialScaffold.Any(node => node.IsDisposed)) return false;
        if (!HasValidInternalScaffoldIdentity()) return false;
        return IsEnabled && _isTabStop && _viewport.IsEnabled && _content.IsEnabled &&
            _emptyCaption.IsEnabled && _emptyCaption.IsTabStop &&
            InternalChildren.Count == 1 && ReferenceEquals(InternalChildren[0], _viewport) &&
            !_viewport.IsDisposed && ReferenceEquals(_viewport.Parent, this) &&
            _viewport.InternalChildren.Count == 1 && ReferenceEquals(_viewport.InternalChildren[0], _content) &&
            !_content.IsDisposed && ReferenceEquals(_content.Parent, _viewport) &&
            ReferenceEquals(_emptyCaption.Parent, _content) && _content.InternalChildren.Count == 1 &&
            ReferenceEquals(_content.InternalChildren[0], _emptyCaption) && IsPlainButton(_emptyCaption, "Empty tree");
    }

    internal void InitializeFromCompiled()
    {
        VerifyTreeThread();
        if (_compiledLoadPhase != CompiledLoadPhase.Pending || _stagedCompiledModel is null || !IsCompiledScaffoldPristine())
            throw new InvalidDataException("The TreeView factory or metadata setters changed the pending compiled scaffold.");

        _compiledLoadPhase = CompiledLoadPhase.Initialising;
        try
        {
            IsEnabled = _stagedCompiledIsEnabled ?? true;
            _isTabStop = _stagedCompiledIsTabStop ?? true;
            var selectedAncestors = new HashSet<string>(StringComparer.Ordinal);
            if (_stagedCompiledModel.SelectedKey is { } selectedPathKey)
                foreach (TreeViewCompiledModel.Node root in _stagedCompiledModel.Nodes) MarkSelectedPath(root, selectedPathKey, selectedAncestors);
            var selectedKey = _stagedCompiledModel.SelectedKey;
            TreeNode? selected = null;
            foreach (var root in _stagedCompiledModel.Nodes)
            {
                TreeNode node = Build(root, parent: null);
                _nodes.Add(node);
            }
            _selectedNode = selected;
            SetRevealRequest(selected is not null);
            RefreshEmptyState();

            TreeNode Build(TreeViewCompiledModel.Node definition, TreeNode? parent)
            {
                var node = new TreeNode(definition.Text, definition.Key)
                {
                    RawParent = parent,
                    RawTreeView = this,
                    RawExpanded = definition.Expanded || selectedAncestors.Contains(definition.Key)
                };
                if (definition.Key == selectedKey) selected = node;
                foreach (var child in definition.Children) node.MutableNodes.Add(Build(child, node));
                return node;
            }

            for (int i = 0; i < _nodes.Count; i++) CreateVisuals(_nodes[i], _content, i);
            UpdateTabCandidate();
            ++_revision;
            _compiledLoadPhase = CompiledLoadPhase.Ready;

            static bool MarkSelectedPath(TreeViewCompiledModel.Node node, string selectedKey, HashSet<string> ancestors)
            {
                bool foundBelow = false;
                foreach (TreeViewCompiledModel.Node child in node.Children)
                    foundBelow |= MarkSelectedPath(child, selectedKey, ancestors);
                if (foundBelow) ancestors.Add(node.Key);
                return foundBelow || node.Key == selectedKey;
            }
        }
        catch
        {
            _compiledLoadPhase = CompiledLoadPhase.Failed;
            throw;
        }
    }

    internal bool CompiledModelMatches(string json, bool? isEnabled, bool? isTabStop)
    {
        if (_compiledLoadPhase != CompiledLoadPhase.Ready || _stagedCompiledModel is null ||
            _stagedCompiledIsEnabled != isEnabled || _stagedCompiledIsTabStop != isTabStop) return false;
        TreeViewCompiledModel expected;
        try { expected = TreeViewCompiledModel.Parse(json); }
        catch (InvalidDataException) { return false; }
        if (!_stagedCompiledModel.SemanticallyEquals(expected) || !_compiledScaffoldMatchesModel()) return false;

        var actualByKey = new Dictionary<string, TreeNode>(StringComparer.Ordinal);
        var selectedAncestors = new HashSet<string>(StringComparer.Ordinal);
        if (expected.SelectedKey is { } selectedKey)
            foreach (TreeViewCompiledModel.Node root in expected.Nodes) MarkSelectedPath(root, selectedKey, selectedAncestors);
        if (!MatchList(_nodes, expected.Nodes, null, selectedAncestors)) return false;
        TreeNode? selected = expected.SelectedKey is null ? null : actualByKey.GetValueOrDefault(expected.SelectedKey);
        TreeNode? tabCandidate = selected is not null && IsNodeVisible(selected) ? selected : FirstVisibleNode();
        Button expectedCandidate = tabCandidate is null ? _emptyCaption : _visuals[tabCandidate].Caption;
        bool expectedOwnerEnabled = isEnabled ?? true;
        bool expectedOwnerTabStop = isTabStop ?? true;
        return IsEnabled == expectedOwnerEnabled && _isTabStop == expectedOwnerTabStop &&
            _viewport.IsEnabled && _content.IsEnabled && _emptyCaption.IsEnabled &&
            _emptyCaption.IsTabStop == (expectedOwnerTabStop && _nodes.Count == 0) &&
            ReferenceEquals(_selectedNode, selected) && ReferenceEquals(TabCandidate, expectedCandidate) &&
            TabCandidate.IsTabStop == (expectedOwnerTabStop && ReferenceEquals(TabCandidate, expectedCandidate)) &&
            _visuals.Count == actualByKey.Count &&
            (_emptyCaption.Parent is null) == (_nodes.Count != 0) &&
            _content.InternalChildren.Count == (_nodes.Count == 0 ? 1 : _nodes.Count) &&
            (_nodes.Count != 0 || ReferenceEquals(_content.InternalChildren[0], _emptyCaption));

        bool MatchList(IReadOnlyList<TreeNode> actual, IReadOnlyList<TreeViewCompiledModel.Node> authored,
            TreeNode? parent, HashSet<string> expandedAncestors)
        {
            if (actual.Count != authored.Count) return false;
            for (int i = 0; i < actual.Count; i++)
            {
                TreeNode item = actual[i];
                TreeViewCompiledModel.Node model = authored[i];
                if (item.RawKey != model.Key || item.RawText != model.Text || item.RawIsChecked ||
                    !ReferenceEquals(item.RawParent, parent) || !ReferenceEquals(item.RawTreeView, this) ||
                    item.RawExpanded != (model.Expanded || expandedAncestors.Contains(model.Key)) ||
                    !actualByKey.TryAdd(model.Key, item) ||
                    !_visuals.TryGetValue(item, out var visual) || !VisualMatches(item, model, visual,
                        model.Key == (expected.SelectedKey ?? expected.Nodes.FirstOrDefault()?.Key))) return false;
                if (!MatchList(item.MutableNodes, model.Children, item, expandedAncestors)) return false;
            }
            return true;
        }

        static bool MarkSelectedPath(TreeViewCompiledModel.Node node, string selectedKey, HashSet<string> ancestors)
        {
            bool foundBelow = false;
            foreach (TreeViewCompiledModel.Node child in node.Children)
                foundBelow |= MarkSelectedPath(child, selectedKey, ancestors);
            if (foundBelow) ancestors.Add(node.Key);
            return foundBelow || node.Key == selectedKey;
        }

        bool IsNodeVisible(TreeNode node)
        {
            for (TreeNode? parent = node.RawParent; parent is not null; parent = parent.RawParent)
                if (!parent.RawExpanded) return false;
            return true;
        }

        TreeNode? FirstVisibleNode()
            => _nodes.FirstOrDefault();
    }

    internal void ReleaseCompiledRollbackScaffold()
    {
        if (_compiledLoadPhase != CompiledLoadPhase.Ready) return;
        _compiledInitialScaffold = [];
        _compiledEmptyCaptionText = null;
    }

    internal void VerifyNodeModelReady()
    {
        VerifyTreeThread();
        if (_compiledLoadPhase != CompiledLoadPhase.Ready)
            throw new InvalidOperationException("The compiled TreeView model is not ready.");
    }

    private void VerifyModelReady() => VerifyNodeModelReady();

    private bool _compiledScaffoldMatchesModel()
    {
        if (IsDisposed || _checkBoxes || _compiledInitialScaffold.Any(node => node.IsDisposed) || !HasValidInternalScaffoldIdentity() ||
            InternalChildren.Count != 1 || !ReferenceEquals(InternalChildren[0], _viewport) ||
            !ReferenceEquals(_viewport.Parent, this) || _viewport.InternalChildren.Count != 1 ||
            !ReferenceEquals(_viewport.InternalChildren[0], _content) || !ReferenceEquals(_content.Parent, _viewport)) return false;
        if (_nodes.Count == 0)
            return _content.InternalChildren.Count == 1 && ReferenceEquals(_content.InternalChildren[0], _emptyCaption) &&
                IsPlainButton(_emptyCaption, "Empty tree");
        if (_emptyCaption.Parent is not null || _content.InternalChildren.Count != _nodes.Count) return false;
        for (int i = 0; i < _nodes.Count; i++)
            if (!_visuals.TryGetValue(_nodes[i], out var visual) || !ReferenceEquals(_content.InternalChildren[i], visual.Row)) return false;
        return true;
    }

    private bool VisualMatches(TreeNode node, TreeViewCompiledModel.Node model, NodeVisuals visual, bool isTabCandidate)
    {
        if (visual.Row.IsDisposed || visual.Buttons.IsDisposed || visual.Disclosure.IsDisposed || visual.Caption.IsDisposed || visual.Group.IsDisposed)
            return false;
        UiElement expectedParent = _content;
        if (node.RawParent is { } parent)
        {
            if (!_visuals.TryGetValue(parent, out var parentVisual)) return false;
            expectedParent = parentVisual.Group;
        }
        if (!ReferenceEquals(visual.Row.Parent, expectedParent) ||
            !HasClass(visual.Row, "tree-row") || !HasClass(visual.Buttons, "tree-row-buttons") ||
            !HasClass(visual.Disclosure, "tree-disclosure") || !HasClass(visual.Caption, "tree-caption") ||
            !HasClass(visual.Group, "tree-group") || !visual.Row.IsEnabled || !visual.Buttons.IsEnabled ||
            !visual.Group.IsEnabled || !visual.Caption.IsEnabled || !visual.Disclosure.IsEnabled ||
            visual.Caption.IsTabStop != (_isTabStop && isTabCandidate) || visual.Disclosure.IsTabStop ||
            visual.Row.InternalChildren.Count != 2 ||
            !ReferenceEquals(visual.Row.InternalChildren[0], visual.Buttons) || !ReferenceEquals(visual.Row.InternalChildren[1], visual.Group) ||
            visual.Buttons.InternalChildren.Count != 2 || !ReferenceEquals(visual.Buttons.InternalChildren[0], visual.Disclosure) ||
            !ReferenceEquals(visual.Buttons.InternalChildren[1], visual.Caption) ||
            !IsPlainButton(visual.Caption, model.Text) ||
            !IsPlainButton(visual.Disclosure, model.Children.Count == 0 ? string.Empty : node.RawExpanded ? "▾" : "▸") ||
            visual.Group.InternalChildren.Count != node.MutableNodes.Count ||
            HasClass(visual.Row, "tree-expanded") != node.RawExpanded ||
            HasClass(visual.Caption, "tree-selected") != ReferenceEquals(node, _selectedNode)) return false;
        for (int i = 0; i < node.MutableNodes.Count; i++)
            if (!_visuals.TryGetValue(node.MutableNodes[i], out var childVisual) ||
                !ReferenceEquals(visual.Group.InternalChildren[i], childVisual.Row)) return false;
        return true;
    }

    private static bool HasClass(UiElement element, string className) => element.Classes.Contains(className, StringComparer.Ordinal);

    private bool HasValidInternalScaffoldIdentity() =>
        _viewport.Id is null && _viewport.Tag is null && HasOnlyClass(_viewport, "tree-viewport") && HasBlockDisplay(_viewport) &&
        _content.Id is null && _content.Tag is null && _content.Classes.Count == 0 && HasBlockDisplay(_content) &&
        _emptyCaption.Id is null && _emptyCaption.Tag == "button" && HasOnlyClass(_emptyCaption, "tree-empty") &&
        HasBlockDisplay(_emptyCaption) && IsPlainButton(_emptyCaption, "Empty tree") &&
        _compiledEmptyCaptionText is { IsDisposed: false } originalText &&
        _emptyCaption.InternalChildren.Count == 1 && ReferenceEquals(_emptyCaption.InternalChildren[0], originalText) &&
        ReferenceEquals(originalText.Parent, _emptyCaption) && originalText.Text == "Empty tree";

    private static bool HasOnlyClass(UiElement element, string expected) =>
        element.Classes.Count == 1 && element.Classes.Contains(expected, StringComparer.Ordinal);

    private static bool HasBlockDisplay(UiElement element) =>
        element.LocalStyle.TryGet(LayoutProperties.Display, out LayoutDisplay display) && display == LayoutDisplay.Block;

    private static bool IsPlainButton(Button button, string text)
    {
        if (button.IsDisposed || button.Caption != text || button.CheckState.HasValue) return false;
        if (text.Length == 0) return button.InternalChildren.Count == 0;
        return button.InternalChildren.Count == 1 && button.InternalChildren[0] is UiText run && run.Text == text;
    }

    private void CaptureInitialCompiledScaffold()
    {
        _compiledEmptyCaptionText = _emptyCaption.InternalChildren.Count == 1
            ? _emptyCaption.InternalChildren[0] as UiText
            : null;
        void Capture(UiNode node)
        {
            _compiledInitialScaffold.Add(node);
            foreach (UiNode child in node.InternalChildren) Capture(child);
        }
        Capture(_viewport);
    }
}

internal sealed class TreeViewCompiledModel
{
    internal sealed record Node(string Key, string Text, bool Expanded, IReadOnlyList<Node> Children);
    internal IReadOnlyList<Node> Nodes { get; }
    internal string? SelectedKey { get; }

    private TreeViewCompiledModel(IReadOnlyList<Node> nodes, string? selectedKey) => (Nodes, SelectedKey) = (nodes, selectedKey);

    internal static TreeViewCompiledModel Parse(string json)
    {
        if (json is null) throw new InvalidDataException("The TreeView model must be a string.");
        try
        {
            if (!IsWellFormedUtf16(json) || Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                throw new InvalidDataException("The TreeView model exceeds the string limit or contains invalid UTF-16.");
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 40 });
            JsonElement root = document.RootElement;
            RequireObjectFields(root, "nodes", "selected");
            if (!root.TryGetProperty("nodes", out JsonElement nodesElement) || nodesElement.ValueKind != JsonValueKind.Array ||
                !root.TryGetProperty("selected", out JsonElement selectedElement) ||
                selectedElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
                throw new InvalidDataException("The TreeView model requires nodes and a string-or-null selected key.");
            int count = 0;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var nodes = ParseNodes(nodesElement, 1, ref count, keys);
            string? selected = selectedElement.ValueKind == JsonValueKind.Null ? null : selectedElement.GetString();
            if (selected is not null && (!keys.Contains(selected) || !ValidKey(selected)))
                throw new InvalidDataException("The selected TreeView key is invalid or unresolved.");
            return new(nodes, selected);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or FormatException)
        { throw new InvalidDataException("The TreeView model descriptor is invalid.", error); }
    }

    internal bool SemanticallyEquals(TreeViewCompiledModel other) => SelectedKey == other.SelectedKey && Equal(Nodes, other.Nodes);

    private static bool Equal(IReadOnlyList<Node> left, IReadOnlyList<Node> right)
    {
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
            if (left[i].Key != right[i].Key || left[i].Text != right[i].Text || left[i].Expanded != right[i].Expanded ||
                !Equal(left[i].Children, right[i].Children)) return false;
        return true;
    }

    private static IReadOnlyList<Node> ParseNodes(JsonElement array, int depth, ref int count, HashSet<string> keys)
    {
        if (depth > 16 && array.GetArrayLength() != 0) throw new InvalidDataException("The TreeView model exceeds 16 levels.");
        var nodes = new List<Node>();
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (++count > 256) throw new InvalidDataException("The TreeView model contains more than 256 entries.");
            RequireObjectFields(item, "key", "text", "expanded", "children");
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("key", out JsonElement keyElement) || keyElement.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("text", out JsonElement textElement) || textElement.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("expanded", out JsonElement expandedElement) || expandedElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !item.TryGetProperty("children", out JsonElement childrenElement) || childrenElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("A TreeView model node has missing or incorrectly typed fields.");
            string key = keyElement.GetString()!;
            string text = textElement.GetString()!;
            if (!ValidKey(key) || !keys.Add(key)) throw new InvalidDataException("A TreeView model key is invalid or duplicated.");
            if (!ValidText(text)) throw new InvalidDataException("A TreeView model caption is invalid.");
            nodes.Add(new(key, text, expandedElement.GetBoolean(), ParseNodes(childrenElement, depth + 1, ref count, keys)));
        }
        return Array.AsReadOnly(nodes.ToArray());
    }

    private static void RequireObjectFields(JsonElement element, params string[] expected)
    {
        switch (CompiledModelJson.ValidateFixedFieldSet(element, expected))
        {
            case CompiledModelJson.FixedFieldSetValidation.Valid:
                return;
            case CompiledModelJson.FixedFieldSetValidation.NotObject:
                throw new InvalidDataException("The TreeView model must use objects.");
            case CompiledModelJson.FixedFieldSetValidation.Missing:
                throw new InvalidDataException("The TreeView model omits a required field.");
            default:
                throw new InvalidDataException("The TreeView model contains a duplicate or unknown field.");
        }
    }

    private static bool ValidKey(string key)
    {
        try { _ = TreeNode.ValidateKey(key); return true; }
        catch (ArgumentException) { return false; }
    }

    private static bool ValidText(string text)
    {
        try { _ = new TreeNode(text); return true; }
        catch (ArgumentException) { return false; }
    }

    private static bool IsWellFormedUtf16(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[++i])) return false;
            }
            else if (char.IsLowSurrogate(value[i])) return false;
        }
        return true;
    }
}
