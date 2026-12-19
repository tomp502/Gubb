using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Ui;

namespace Gubb.Hosting.Win32;

/// <summary>Names and identifies optional status information exposed by Win32 UI Automation.</summary>
public sealed class Win32AccessibilityOptions
{
    /// <summary>Gets the semantic names for controls to include in the accessibility tree.</summary>
    /// <remarks>Controls outside the window's current content tree, disposed controls, and controls without usable bounds are not projected.</remarks>
    public IReadOnlyDictionary<UiElement, string> Names { get; init; } = new Dictionary<UiElement, string>();
    /// <summary>Gets the optional label whose text is exposed as the window's live status.</summary>
    public Label? Status { get; init; }
    /// <summary>Gets an optional source whose value identifies the current document generation.</summary>
    /// <remarks>The source is read when accessibility state is projected; use it when document replacement should invalidate prior element identities.</remarks>
    public Func<long>? DocumentGeneration { get; init; }
}

internal enum Win32AccessibleRole
{
    Window, ToolBar, Button, Tree, TreeItem, Edit, Document, Text, CheckBox, RadioGroup, RadioButton,
    List, ListItem, ComboBox, ComboBoxItem, DropDownList
}
internal enum Win32AccessibleAction { Invoke, Focus, SelectItem, AddToSelection, RemoveFromSelection, Toggle, Expand, Collapse, SelectText, ScrollText, SetValue }

internal sealed record Win32AccessibleText(string Value, int? SelectionStart, int? SelectionLength, bool IsReadOnly,
    long Revision, TextEditorGeometry? Geometry, LogicalBounds? TextBounds, double? OriginX, double? OriginY,
    int? CaretVisualLine = null, bool RestrictRangeFromPointToTextBounds = false);

internal sealed record Win32AccessibleNode(int Id, int ParentId, IReadOnlyList<int> Children, Win32AccessibleRole Role,
    string Name, bool Enabled, bool Focusable, LogicalBounds Bounds, bool IsOffscreen,
    bool? Expanded = null, bool Selected = false, Win32AccessibleText? Text = null,
    LogicalBounds? HitBounds = null, int? ToggleState = null, bool IsPassword = false,
    bool CanSelectMultiple = false, bool IsSelectionRequired = false);

internal sealed record Win32AccessibleSnapshot(long DocumentGeneration, int FocusedId, int StatusId,
    IReadOnlyDictionary<int, Win32AccessibleNode> Nodes, IReadOnlyList<int>? HitOrder = null);

internal sealed class Win32AccessibilityProjection
{
    private readonly UiWindow _window;
    private readonly Win32AccessibilityOptions _options;
    private readonly ConditionalWeakTable<object, IdentityHolder> _ids = new();
    private readonly Dictionary<int, object> _targets = [];
    private readonly Dictionary<UiElement, LogicalBounds> _visibleBounds = [];
    private readonly Dictionary<ChoiceIdentity, int> _choiceIds = [];
    private readonly HashSet<ChoiceIdentity> _currentChoiceIds = [];
    private int _nextId = 1;

    internal Win32AccessibilityProjection(UiWindow window, Win32AccessibilityOptions options)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _ids.Add(_window.Content.Root, new IdentityHolder(null, 1));
        _nextId = 1;
    }

    internal Win32AccessibleSnapshot Capture()
    {
        var nodes = new Dictionary<int, Win32AccessibleNode>();
        _targets.Clear();
        _visibleBounds.Clear();
        _currentChoiceIds.Clear();
        UiRoot root = _window.Content.Root;
        int rootId = Id(root);
        var rootChildren = new List<int>();
        nodes.Add(rootId, Node(rootId, 0, [], Win32AccessibleRole.Window, _window.Title, true, false,
            WindowBounds(), false));

        UiElement[] namedElements = _options.Names.Keys.Where(element => !element.IsDisposed && IsDescendantOf(root, element)).ToArray();
        Button[] buttons = namedElements.OfType<Button>().ToArray();
        foreach (CustomControl custom in namedElements.OfType<CustomControl>())
        {
            if (!TryGetAccessibleBounds(custom, out LogicalBounds bounds, out bool offscreen)) continue;
            int id = Id(custom, UiStamp(custom));
            nodes[id] = Node(id, rootId, [], Win32AccessibleRole.Button, Name(custom, "Button"),
                IsEffectivelyEnabled(custom), custom.IsTabStop, bounds, offscreen);
            _targets[id] = custom;
            rootChildren.Add(id);
        }
        var groups = buttons.GroupBy(FindNamedButtonGroup).Where(group => group.Key is not null).ToArray();
        foreach (var group in groups)
        {
            UiElement groupElement = group.Key!;
            int groupId = Id(groupElement, UiStamp(groupElement));
            var buttonIds = new List<int>();
            foreach (Button button in group)
            {
                int id = Id(button, UiStamp(button));
                if (!TryGetAccessibleBounds(button, out LogicalBounds buttonBounds, out bool offscreen)) continue;
                nodes[id] = Node(id, groupId, [], Win32AccessibleRole.Button,
                    Name(button, button.Caption), IsEffectivelyEnabled(button),
                    button.IsTabStop, buttonBounds, offscreen);
                _targets[id] = button;
                buttonIds.Add(id);
            }
            if (buttonIds.Count == 0) continue;
            LogicalBounds bounds = Union(buttonIds.Select(id => nodes[id].Bounds));
            nodes[groupId] = Node(groupId, rootId, buttonIds, Win32AccessibleRole.ToolBar,
                Name(groupElement, "Actions"), IsEffectivelyEnabled(groupElement), false, bounds,
                buttonIds.All(id => nodes[id].IsOffscreen));
            rootChildren.Add(groupId);
        }

        foreach (Button button in buttons.Where(button => FindNamedButtonGroup(button) is null))
        {
            if (!TryGetAccessibleBounds(button, out LogicalBounds bounds, out bool offscreen)) continue;
            int id = Id(button, UiStamp(button));
            nodes[id] = Node(id, rootId, [], Win32AccessibleRole.Button,
                Name(button, button.Caption), IsEffectivelyEnabled(button),
                button.IsTabStop, bounds, offscreen);
            _targets[id] = button;
            rootChildren.Add(id);
        }

        foreach (TreeView tree in namedElements.OfType<TreeView>())
        {
            if (!TryGetAccessibleBounds(tree, out LogicalBounds treeBounds, out bool treeOffscreen)) continue;
            int treeId = Id(tree, UiStamp(tree));
            var treeChildren = new List<int>();
            foreach (TreeNode item in tree.Nodes) AddTreeItem(tree, item, treeId, root, nodes, treeChildren);
            bool hasHitBounds = TryGetTreeHitBounds(tree, out LogicalBounds hitBounds);
            Button treeFocus = tree.TabCandidate;
            bool treeFocusable = IsEffectivelyEnabled(tree) && tree.IsTabStop && treeFocus.IsTabStop && HasActionGeometry(treeFocus);
            nodes[treeId] = Node(treeId, rootId, treeChildren, Win32AccessibleRole.Tree, Name(tree, "Project files"),
                IsEffectivelyEnabled(tree), IsEffectivelyEnabled(tree) && treeFocusable, treeBounds, treeOffscreen || !hasHitBounds,
                HitBounds: hitBounds);
            _targets[treeId] = tree;
            rootChildren.Add(treeId);
        }

        foreach (TextEditor editor in namedElements.OfType<TextEditor>())
        {
            if (!TryGetAccessibleBounds(editor, out LogicalBounds editorBounds, out bool editorOffscreen, out LogicalBounds visible) ||
                !root.TryGetDisplayBounds(editor, out LayoutBox editorBox)) continue;
            int documentId = Id(editor, UiStamp(editor));
            LogicalBounds editorTextBounds = editor.GetTextBounds(editorBox.ContentBox);
            LogicalBounds textBounds = editorTextBounds.Intersect(visible);
            TextEditorGeometry geometry = editor.AccessibilityGeometry ?? TextEditorGeometry.Empty;
            bool geometryCurrent = !editor.NeedsGeometry && editor.AccessibilityGeometry is not null;
            var text = new Win32AccessibleText(editor.Text,
                editor.SelectionStart, editor.SelectionLength,
                editor.IsReadOnly, editor.AccessibilityRevision, geometryCurrent ? geometry : null,
                geometryCurrent ? textBounds : null,
                geometryCurrent ? editorTextBounds.X - editor.AccessibilityHorizontalScroll : null,
                geometryCurrent ? editorTextBounds.Y - editor.AccessibilityVerticalScroll : null,
                geometryCurrent ? editor.AccessibilityCaretVisualLine : null,
                editor.ShowVerticalScrollBar || editor.HorizontalScrollBarGutterEnabled);
            nodes[documentId] = Node(documentId, rootId, [], Win32AccessibleRole.Document,
                Name(editor, "Document"), IsEffectivelyEnabled(editor), editor.IsTabStop, editorBounds,
                editorOffscreen, Text: text);
            _targets[documentId] = editor;
            rootChildren.Add(documentId);
        }

        foreach (TextBox find in namedElements.OfType<TextBox>())
        {
            if (!TryGetAccessibleBounds(find, out LogicalBounds findBounds, out bool findOffscreen)) continue;
            int id = Id(find, UiStamp(find));
            nodes[id] = Node(id, rootId, [], Win32AccessibleRole.Edit, Name(find, "Find"),
                IsEffectivelyEnabled(find), find.IsTabStop, findBounds, findOffscreen,
                Text: find.IsPassword ? null : new Win32AccessibleText(find.Text, null, null, find.IsReadOnly, find.InputRevision,
                    null, null, null, null), IsPassword: find.IsPassword);
            _targets[id] = find;
            rootChildren.Add(id);
        }

        foreach (CheckBox checkBox in namedElements.OfType<CheckBox>())
        {
            if (!TryGetAccessibleBounds(checkBox, out LogicalBounds bounds, out bool offscreen)) continue;
            int id = Id(checkBox, UiStamp(checkBox));
            nodes[id] = Node(id, rootId, [], Win32AccessibleRole.CheckBox, Name(checkBox, "Check box"),
                IsEffectivelyEnabled(checkBox), checkBox.IsTabStop, bounds, offscreen,
                ToggleState: (int)checkBox.CheckState);
            _targets[id] = checkBox;
            rootChildren.Add(id);
        }

        foreach (IGrouping<RadioButtonGroup, RadioButton> radioGroup in namedElements.OfType<RadioButton>().GroupBy(button => button.Group))
        {
            RadioButton[] members = radioGroup.Where(button => TryGetAccessibleBounds(button, out _, out _)).ToArray();
            if (members.Length == 0) continue;
            int groupId = Id(radioGroup.Key, RadioGroupStamp(radioGroup.Key, members));
            var memberIds = new List<int>();
            foreach (RadioButton radio in members)
            {
                TryGetAccessibleBounds(radio, out LogicalBounds radioBounds, out bool radioOffscreen);
                int id = Id(radio, UiStamp(radio));
                nodes[id] = Node(id, groupId, [], Win32AccessibleRole.RadioButton, Name(radio, "Option"),
                    IsEffectivelyEnabled(radio), radio.IsTabStop, radioBounds, radioOffscreen,
                    selected: radio.IsChecked);
                _targets[id] = radio;
                memberIds.Add(id);
            }
            LogicalBounds bounds = Union(memberIds.Select(id => nodes[id].Bounds));
            nodes[groupId] = Node(groupId, rootId, memberIds, Win32AccessibleRole.RadioGroup,
                "Options", members.Any(IsEffectivelyEnabled), false, bounds, memberIds.All(id => nodes[id].IsOffscreen));
            _targets[groupId] = radioGroup.Key;
            rootChildren.Add(groupId);
        }

        foreach (ListBox list in namedElements.OfType<ListBox>())
        {
            if (!TryGetAccessibleBounds(list, out LogicalBounds listBounds, out bool listOffscreen)) continue;
            int listId = Id(list, UiStamp(list));
            var itemIds = new List<int>();
            foreach (ListItem item in list.Items)
            {
                if (!list.TryGetAccessibilityRow(item, out Button row) ||
                    !TryGetAccessibleBounds(row, out LogicalBounds display, out bool offscreen)) continue;
                bool hasVisibleBounds = TryGetVisibleBounds(row, out LogicalBounds visible);
                int id = Id(item, new ItemStamp(list, UiStamp(list), UiStamp(row)));
                nodes[id] = Node(id, listId, [], Win32AccessibleRole.ListItem, item.Text,
                    IsEffectivelyEnabled(row), row.IsTabStop, display, offscreen,
                    selected: list.SelectedItems.Contains(item, ReferenceEqualityComparer.Instance), HitBounds: hasVisibleBounds ? visible : null);
                _targets[id] = new ListItemTarget(list, item, row, UiStamp(list), UiStamp(row));
                itemIds.Add(id);
            }
            nodes[listId] = Node(listId, rootId, itemIds, Win32AccessibleRole.List, Name(list, "List"),
                IsEffectivelyEnabled(list), list.IsTabStop, listBounds, listOffscreen,
                CanSelectMultiple: list.SelectionMode == ListBoxSelectionMode.Extended);
            _targets[listId] = list;
            rootChildren.Add(listId);
        }

        foreach (ComboBox combo in namedElements.OfType<ComboBox>())
        {
            if (!TryGetAccessibleBounds(combo, out LogicalBounds bounds, out bool offscreen)) continue;
            int id = Id(combo, UiStamp(combo));
            var children = AddChoiceChildren(combo, combo.Items.Select(item => item).ToArray(), combo.SelectedIndex,
                combo.AccessibilityItemsRevision, id, nodes);
            Win32AccessibleText? value = combo.Editor.IsPassword ? null : new Win32AccessibleText(combo.Text, null, null,
                combo.Editor.IsReadOnly, combo.ValueRevision, null, null, null, null);
            bool expanded = _window.IsAccessibilityDropDownExpanded(combo);
            nodes[id] = Node(id, rootId, children, Win32AccessibleRole.ComboBox, Name(combo, "Combo box"),
                IsEffectivelyEnabled(combo), combo.IsTabStop, bounds, offscreen, expanded: expanded,
                Text: value, IsPassword: combo.Editor.IsPassword);
            _targets[id] = combo;
            rootChildren.Add(id);
        }

        foreach (DropDownList dropDown in namedElements.OfType<DropDownList>())
        {
            if (!TryGetAccessibleBounds(dropDown, out LogicalBounds bounds, out bool offscreen)) continue;
            int id = Id(dropDown, UiStamp(dropDown));
            var children = AddChoiceChildren(dropDown, dropDown.Options.Select(option => option.Text).ToArray(), dropDown.SelectedIndex,
                dropDown.AccessibilityOptionsRevision, id, nodes);
            bool expanded = _window.IsAccessibilityDropDownExpanded(dropDown);
            nodes[id] = Node(id, rootId, children, Win32AccessibleRole.DropDownList, Name(dropDown, "Selection"),
                IsEffectivelyEnabled(dropDown), dropDown.IsTabStop, bounds, offscreen, expanded: expanded,
                selected: false);
            _targets[id] = dropDown;
            rootChildren.Add(id);
        }

        foreach (Label active in namedElements.OfType<Label>().Where(label => !ReferenceEquals(label, _options.Status)))
        {
            if (!TryGetAccessibleBounds(active, out LogicalBounds activeBounds, out bool activeOffscreen)) continue;
            int id = Id(active, UiStamp(active));
            nodes[id] = Node(id, rootId, [], Win32AccessibleRole.Text, active.Text, true, false,
                activeBounds, activeOffscreen);
            _targets[id] = active;
            rootChildren.Add(id);
        }

        int statusId = 0;
        if (_options.Status is { IsDisposed: false } status && TryGetAccessibleBounds(status, out LogicalBounds statusBounds, out bool statusOffscreen))
        {
            statusId = Id(status, UiStamp(status));
            nodes[statusId] = Node(statusId, rootId, [], Win32AccessibleRole.Text, status.Text, true, false,
                statusBounds, statusOffscreen);
            _targets[statusId] = status;
            rootChildren.Add(statusId);
        }

        rootChildren.Sort((left, right) =>
        {
            LogicalBounds leftBounds = nodes[left].Bounds, rightBounds = nodes[right].Bounds;
            int vertical = leftBounds.Y.CompareTo(rightBounds.Y);
            return vertical != 0 ? vertical : leftBounds.X.CompareTo(rightBounds.X);
        });
        nodes[rootId] = nodes[rootId] with { Children = Array.AsReadOnly(rootChildren.ToArray()) };
        foreach (var pair in nodes.ToArray())
        {
            if (pair.Value.Role == Win32AccessibleRole.ComboBoxItem) continue;
            if (_targets.TryGetValue(pair.Key, out object? target) && TryGetTargetElement(target, out UiElement? element) &&
                _visibleBounds.TryGetValue(element!, out LogicalBounds visible))
            {
                nodes[pair.Key] = pair.Value with { HitBounds = visible };
                continue;
            }
            if (pair.Value.Role != Win32AccessibleRole.Window)
                nodes[pair.Key] = pair.Value with { HitBounds = new(pair.Value.Bounds.X, pair.Value.Bounds.Y, 0, 0) };
        }
        int[] hitOrder = BuildHitOrder(nodes);
        foreach (ChoiceIdentity old in _choiceIds.Keys.Where(identity => !_currentChoiceIds.Contains(identity)).ToArray())
            _choiceIds.Remove(old);
        int focusedId = FindFocusedId(nodes);
        return new Win32AccessibleSnapshot(Generation, focusedId, statusId,
            new ReadOnlyDictionary<int, Win32AccessibleNode>(nodes), Array.AsReadOnly(hitOrder));
    }

    internal bool TryAct(int id, Win32AccessibleAction action, long documentGeneration, long textRevision = 0,
        int start = 0, int length = 0, string? value = null, int visualLine = -1, bool alignBottom = false)
    {
        if (_window.State != UiWindowState.Open || _window.IsPromptInputBlocked || _window.IsOwnerModalInputBlocked ||
            documentGeneration != Generation ||
            !_targets.TryGetValue(id, out object? target)) return false;
        if (!IsTargetCurrent(id, target)) return false;
        bool dropdownAction = action is Win32AccessibleAction.Expand or Win32AccessibleAction.Collapse || target is ChoiceTarget;
        UiElement? dropdownOwner = target switch
        {
            ChoiceTarget choice => choice.Owner,
            ComboBox combo when dropdownAction => combo,
            DropDownList list when dropdownAction => list,
            _ => null
        };
        if (_window.IsAccessibilityInputBlocked(dropdownOwner)) return false;
        if (_window.IsModalInputBlocked && !dropdownAction) return false;
        switch (action)
        {
            case Win32AccessibleAction.Invoke when target is CustomControl custom:
                return IsEffectivelyEnabled(custom) && !custom.IsPressed && HasActionGeometry(custom) &&
                    _window.TryInvokeAccessible(custom);
            case Win32AccessibleAction.Invoke when target is Button button:
                if (!_window.TryDescribe(button, out ButtonDescription description) || !description.IsEnabled || !description.CanInvoke ||
                    Generation != documentGeneration) return false;
                return _window.TryInvoke(button);
            case Win32AccessibleAction.Focus when target is TreeView focusTree:
                Button selectedCaption = focusTree.TabCandidate;
                if (!IsEffectivelyEnabled(focusTree) || !focusTree.IsTabStop ||
                    !IsEffectivelyEnabled(selectedCaption) || !selectedCaption.IsTabStop || !HasActionGeometry(selectedCaption)) return false;
                return _window.TryFocus(selectedCaption);
            case Win32AccessibleAction.Focus when target is TreeNode focusNode:
                if (focusNode.TreeView is not { } itemTree || !itemTree.Owns(focusNode) || !itemTree.TryGetAccessibilityCaption(focusNode, out Button focusCaption)) return false;
                return IsEffectivelyEnabled(focusCaption) && focusCaption.IsTabStop && HasActionGeometry(focusCaption) && _window.TryFocus(focusCaption);
            case Win32AccessibleAction.Focus when target is Control control:
                return IsEffectivelyEnabled(control) && control.IsTabStop && HasActionGeometry(control) && _window.TryFocus(control);
            case Win32AccessibleAction.Focus when target is UiElement element:
                return IsEffectivelyEnabled(element) && HasActionGeometry(element) && _window.TryFocus(element);
            case Win32AccessibleAction.Focus when target is ListItemTarget itemTarget:
                return IsCurrent(itemTarget) && IsEffectivelyEnabled(itemTarget.Row) && itemTarget.Row.IsTabStop &&
                    HasActionGeometry(itemTarget.Row) && _window.TryFocus(itemTarget.Row);
            case Win32AccessibleAction.SelectItem when target is TreeNode node:
                if (node.TreeView is not { } owner || !owner.TryGetAccessibilityCaption(node, out Button caption) || !IsEffectivelyEnabled(caption)) return false;
                if (!_window.TryDescribe(caption, out ButtonDescription treeItemDescription) ||
                    !treeItemDescription.IsEnabled || !treeItemDescription.CanInvoke || Generation != documentGeneration ||
                    !_window.TryInvoke(caption)) return false;
                return ReferenceEquals(owner.SelectedNode, node);
            case Win32AccessibleAction.SelectItem when target is RadioButton radio:
                if (!IsEffectivelyEnabled(radio) || !radio.IsInputEligible || !HasActionGeometry(radio)) return false;
                radio.SelectFromInput();
                return radio.IsChecked;
            case Win32AccessibleAction.SelectItem or Win32AccessibleAction.AddToSelection or Win32AccessibleAction.RemoveFromSelection
                when target is ListItemTarget itemTarget:
                return SelectListItem(itemTarget, action);
            case Win32AccessibleAction.SelectItem when target is ChoiceTarget choice:
                return SelectDropDownChoice(choice);
            case Win32AccessibleAction.Toggle when target is CheckBox checkBox:
                if (!IsEffectivelyEnabled(checkBox) || !HasActionGeometry(checkBox)) return false;
                checkBox.ToggleFromInput();
                return true;
            case Win32AccessibleAction.Toggle when target is RadioButton radio:
                if (!IsEffectivelyEnabled(radio) || !radio.IsInputEligible || !HasActionGeometry(radio)) return false;
                radio.SelectFromInput();
                return true;
            case Win32AccessibleAction.Expand or Win32AccessibleAction.Collapse when target is TreeNode node:
                if (node.TreeView is not { } expansionOwner || !IsEffectivelyEnabled(expansionOwner) ||
                    !expansionOwner.Owns(node) || !expansionOwner.TryGetAccessibilityCaption(node, out Button expansionCaption) ||
                    !IsEffectivelyEnabled(expansionCaption) || !HasActionGeometry(expansionCaption)) return false;
                node.IsExpanded = action == Win32AccessibleAction.Expand;
                return true;
            case Win32AccessibleAction.Expand or Win32AccessibleAction.Collapse when target is ComboBox or DropDownList:
                UiElement dropDown = (UiElement)target;
                return IsEffectivelyEnabled(dropDown) && HasActionGeometry(dropDown) &&
                    _window.TrySetAccessibilityDropDownExpanded(dropDown, action == Win32AccessibleAction.Expand);
            case Win32AccessibleAction.SelectText or Win32AccessibleAction.ScrollText when target is TextEditor editor:
                if (!editor.IsAttached || editor.NeedsGeometry || editor.AccessibilityGeometry is null ||
                editor.AccessibilityRevision != textRevision || !IsEffectivelyEnabled(editor) || !HasActionGeometry(editor) || start < 0 || length < 0 ||
                    start > editor.Text.Length || length > editor.Text.Length - start) return false;
                if (action == Win32AccessibleAction.ScrollText)
                {
                    if (length != 0) return false;
                    editor.ScrollAccessibilityRange(start, visualLine, alignBottom);
                    return true;
                }
                try { editor.SelectAccessibilityRange(start, length, visualLine); return true; }
                catch (ArgumentException) { return false; }
            case Win32AccessibleAction.SetValue when target is TextBox find && value is not null:
                if (!find.CanSetAccessibilityValue(textRevision) || !IsEffectivelyEnabled(find) || !HasActionGeometry(find)) return false;
                try { find.Text = value; return true; }
                catch (ArgumentException) { return false; }
            case Win32AccessibleAction.SetValue when target is ComboBox combo && value is not null:
                if (!IsEffectivelyEnabled(combo) || !combo.CanSetAccessibilityValue(textRevision) || !HasActionGeometry(combo)) return false;
                try { combo.Text = value; return true; }
                catch (ArgumentException) { return false; }
            default: return false;
        }
    }

    private void AddTreeItem(TreeView tree, TreeNode item, int parentId, UiRoot root,
        Dictionary<int, Win32AccessibleNode> nodes, List<int> siblings)
    {
        if (!tree.TryGetAccessibilityCaption(item, out Button caption)) return;
        int id = Id(item, new ItemStamp(tree, UiStamp(tree), UiStamp(caption)));
        var children = new List<int>();
        IReadOnlyList<TreeNode> childItems = item.Nodes;
        foreach (TreeNode child in childItems) AddTreeItem(tree, child, id, root, nodes, children);
        bool? expanded = childItems.Count == 0 ? null : item.IsExpanded;
        bool hasLayout = TryGetAccessibleBounds(caption, out LogicalBounds bounds, out bool offscreen);
        bool hasHitBounds = TryGetTreeHitBounds(caption, out LogicalBounds hitBounds);
        nodes[id] = Node(id, parentId, children, Win32AccessibleRole.TreeItem, item.Text,
            IsEffectivelyEnabled(caption), caption.IsTabStop, hasLayout ? bounds : default, !hasLayout || offscreen || !hasHitBounds,
            expanded, ReferenceEquals(tree.SelectedNode, item), HitBounds: hitBounds);
        _targets[id] = item;
        siblings.Add(id);
    }

    private bool IsCurrent(ListItemTarget target) => !target.Owner.IsDisposed &&
        ReferenceEquals(target.Item.RawListBox, target.Owner) && target.Owner.Owns(target.Item) &&
        target.OwnerStamp == UiStamp(target.Owner) && target.RowStamp == UiStamp(target.Row) &&
        target.Owner.TryGetAccessibilityRow(target.Item, out Button current) && ReferenceEquals(current, target.Row) &&
        IsDescendantOf(_window.Content.Root, target.Owner);

    private bool IsTargetCurrent(int id, object target)
    {
        if (target is UiElement element)
            return !element.IsDisposed && !element.IsDetaching && Id(element, UiStamp(element)) == id &&
                IsDescendantOf(_window.Content.Root, element);
        if (target is UiNode node)
            return !node.IsDisposed && !node.IsDetaching && Id(node, UiStamp(node)) == id;
        if (target is TreeNode item)
        {
            TreeView? tree = item.TreeView;
            return tree is not null && tree.Owns(item) && tree.TryGetAccessibilityCaption(item, out Button caption) &&
                Id(item, new ItemStamp(tree, UiStamp(tree), UiStamp(caption))) == id;
        }
        if (target is ListItemTarget listItem)
            return IsCurrent(listItem) && Id(listItem.Item, new ItemStamp(listItem.Owner, UiStamp(listItem.Owner), UiStamp(listItem.Row))) == id;
        if (target is ChoiceTarget choice)
        {
            long revision = choice.Owner switch
            {
                ComboBox combo => combo.AccessibilityItemsRevision,
                DropDownList list => list.AccessibilityOptionsRevision,
                _ => -1
            };
            return revision == choice.Identity.ItemsRevision && UiStamp(choice.Owner) == choice.Identity.OwnerStamp &&
                ChoiceId(choice.Identity) == id && (choice.PopupGeneration == 0 ||
                    _window.TryGetAccessibilityDropDownChoice(choice.Owner, choice.Index, out _, out _, out _, out long rowAttachment,
                        out long popupGeneration, out _) && rowAttachment == choice.RowAttachment &&
                    popupGeneration == choice.PopupGeneration);
        }
        if (target is RadioButtonGroup group)
        {
            RadioButton[] members = _options.Names.Keys.OfType<RadioButton>().Where(button =>
                !button.IsDisposed && ReferenceEquals(button.Group, group) && IsDescendantOf(_window.Content.Root, button)).ToArray();
            return members.Length != 0 && Id(group, RadioGroupStamp(group, members)) == id;
        }
        return false;
    }

    private bool SelectListItem(ListItemTarget target, Win32AccessibleAction action)
    {
        ListBox owner = target.Owner;
        ListItem item = target.Item;
        if (!IsCurrent(target) || !IsEffectivelyEnabled(owner) || !IsEffectivelyEnabled(target.Row) ||
            !HasActionGeometry(target.Row)) return false;
        bool selectionApplied = action switch
        {
            Win32AccessibleAction.SelectItem => owner.SelectAccessibilityItem(item),
            Win32AccessibleAction.AddToSelection => owner.AddAccessibilityItem(item),
            Win32AccessibleAction.RemoveFromSelection => owner.RemoveAccessibilityItem(item),
            _ => false
        };
        return selectionApplied;
    }

    private bool SelectDropDownChoice(ChoiceTarget target)
    {
        if (target.Owner is ComboBox comboOwner && comboOwner.AccessibilityItemsRevision != target.Identity.ItemsRevision ||
            target.Owner is DropDownList listOwner && listOwner.AccessibilityOptionsRevision != target.Identity.ItemsRevision ||
            !IsEffectivelyEnabled(target.Owner)) return false;
        int selectedIndex = target.Owner switch { ComboBox combo => combo.SelectedIndex, DropDownList list => list.SelectedIndex, _ => -1 };
        if (target.PopupGeneration == 0) return target.WasSelected && selectedIndex == target.Index;
        return _window.TrySelectAccessibilityDropDownChoice(target.Owner, target.Index, target.RowAttachment,
            target.PopupGeneration, target.SessionVersion);
    }

    private bool HasActionGeometry(UiElement element)
    {
        if (_window.Coordinator is not { } coordinator || !coordinator.TryGetDisplayPlacement(element,
            out LogicalBounds bounds, out LogicalBounds clip, completedLayoutOnly: true)) return false;
        LogicalBounds visible = bounds.Intersect(clip);
        if (visible.Width <= 0 || visible.Height <= 0) return false;
        double x = visible.X + visible.Width / 2, y = visible.Y + visible.Height / 2;
        if (!coordinator.TryGetActualHitPlacement(x, y, out Control? hit, out _, out _, out _, completedLayoutOnly: true)) return false;
        return hit is not null && (ReferenceEquals(hit, element) || element is ComboBox combo && combo.OwnsPart(hit) ||
            element is ListBox && IsChildOf(element, hit));
    }

    private static bool IsChildOf(UiElement ancestor, UiElement element)
    {
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private int FindFocusedId(Dictionary<int, Win32AccessibleNode> nodes)
    {
        foreach (var pair in nodes)
        {
            if (!_targets.TryGetValue(pair.Key, out object? target)) continue;
            if (target is Control control && control.IsFocused) return pair.Key;
            if (target is ComboBox combo && combo.Editor.IsFocused) return pair.Key;
            if (target is ListItemTarget listItem && listItem.Row.IsFocused) return pair.Key;
            if (target is TreeNode item && item.TreeView is { } tree && tree.TryGetAccessibilityCaption(item, out Button caption) && caption.IsFocused) return pair.Key;
        }
        return 0;
    }

    private int Id(object target) => Id(target, null);

    private int Id(object target, object? stamp)
    {
        IdentityHolder holder = _ids.GetValue(target, _ => new IdentityHolder(stamp, ++_nextId));
        if (!Equals(holder.Stamp, stamp)) { holder.Stamp = stamp; holder.Id = ++_nextId; }
        return holder.Id;
    }

    private int ChoiceId(ChoiceIdentity identity)
    {
        _currentChoiceIds.Add(identity);
        if (_choiceIds.TryGetValue(identity, out int id)) return id;
        id = ++_nextId;
        _choiceIds.Add(identity, id);
        return id;
    }

    private int[] AddChoiceChildren(UiElement owner, string[] captions, int selectedIndex, long itemsRevision,
        int parentId, Dictionary<int, Win32AccessibleNode> nodes)
    {
        bool expanded = _window.IsAccessibilityDropDownExpanded(owner);
        var children = new List<int>();
        for (int index = 0; index < captions.Length; index++)
        {
            bool selected = index == selectedIndex;
            string rowCaption = string.Empty;
            LogicalBounds rowBounds = default, visible = default;
            long rowAttachment = 0, popupGeneration = 0, sessionVersion = 0;
            bool hasRow = expanded && _window.TryGetAccessibilityDropDownChoice(owner, index,
                out rowCaption, out rowBounds, out visible, out rowAttachment, out popupGeneration, out sessionVersion);
            if (expanded && !hasRow && !selected || !expanded && !selected) continue;
            if (hasRow && !string.Equals(rowCaption, captions[index], StringComparison.Ordinal)) continue;
            var identity = new ChoiceIdentity(owner, UiStamp(owner), index, itemsRevision, hasRow ? popupGeneration : 0,
                hasRow ? rowAttachment : 0);
            int itemId = ChoiceId(identity);
            nodes[itemId] = Node(itemId, parentId, [], Win32AccessibleRole.ComboBoxItem, captions[index],
                IsEffectivelyEnabled(owner), false, hasRow ? rowBounds : default, !hasRow,
                selected: selected, HitBounds: hasRow ? visible : null);
            _targets[itemId] = new ChoiceTarget(owner, index, identity, selected,
                hasRow ? rowAttachment : 0, hasRow ? popupGeneration : 0, hasRow ? sessionVersion : 0);
            children.Add(itemId);
        }
        return children.ToArray();
    }

    private long Generation => _options.DocumentGeneration?.Invoke() ?? 0;
    private UiElement? FindNamedButtonGroup(Button button)
    {
        for (UiNode? current = button.Parent; current is not null && current is not UiRoot; current = current.Parent)
            if (current is UiElement element && _options.Names.ContainsKey(element)) return element;
        return null;
    }

    private static bool IsDescendantOf(UiRoot root, UiElement element)
    {
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (ReferenceEquals(current, root)) return true;
        return false;
    }

    private string Name(UiElement element, string fallback) => _options.Names.TryGetValue(element, out string? name) ? name : fallback;

    private bool IsEffectivelyEnabled(UiElement element)
    {
        if (element.IsDisposed || !IsDescendantOf(_window.Content.Root, element)) return false;
        for (UiNode? current = element; current is not null; current = current.Parent)
            if (current is UiElement ancestor && !ancestor.IsEnabled) return false;
        return true;
    }

    private bool TryGetTreeHitBounds(UiElement element, out LogicalBounds bounds)
    {
        if (_window.Coordinator is { } coordinator &&
            coordinator.TryGetDisplayPlacement(element, out LogicalBounds displayBounds, out LogicalBounds clip, completedLayoutOnly: true))
        {
            bounds = displayBounds.Intersect(clip);
            return true;
        }
        bounds = default;
        return false;
    }

    private LogicalBounds WindowBounds() => _window.Geometry?.ContentBounds ?? default;
    private bool IsOffscreen(UiElement element) => !_window.Content.Root.TryGetLayoutFragments(element, out IReadOnlyList<LogicalBounds> fragments) || fragments.Count == 0;

    private static Win32AccessibleNode Node(int id, int parent, IEnumerable<int> children, Win32AccessibleRole role,
        string name, bool enabled, bool focusable, LogicalBounds bounds, bool offscreen, bool? expanded = null,
        bool selected = false, Win32AccessibleText? Text = null, LogicalBounds? HitBounds = null,
        int? ToggleState = null, bool IsPassword = false, bool CanSelectMultiple = false,
        bool IsSelectionRequired = false) =>
        new(id, parent, Array.AsReadOnly(children.ToArray()), role, name, enabled, focusable, bounds, offscreen,
            expanded, selected, Text, HitBounds, ToggleState, IsPassword, CanSelectMultiple, IsSelectionRequired);

    private bool TryGetVisibleBounds(UiElement element, out LogicalBounds visible)
    {
        if (_window.Coordinator is { } coordinator &&
            coordinator.TryGetDisplayPlacement(element, out LogicalBounds bounds, out LogicalBounds clip, completedLayoutOnly: true))
        {
            visible = bounds.Intersect(clip);
            return visible.Width > 0 && visible.Height > 0;
        }
        visible = default;
        return false;
    }

    private bool TryGetAccessibleBounds(UiElement element, out LogicalBounds bounds, out bool offscreen) =>
        TryGetAccessibleBounds(element, out bounds, out offscreen, out _);

    private bool TryGetAccessibleBounds(UiElement element, out LogicalBounds bounds, out bool offscreen, out LogicalBounds visible)
    {
        if (_window.Coordinator is { } coordinator)
        {
            _ = coordinator.TryGetDisplayPlacement(element,
                out bounds, out LogicalBounds clip, completedLayoutOnly: true);
            visible = bounds.Intersect(clip);
            _visibleBounds[element] = visible;
            if (bounds.Width <= 0 || bounds.Height <= 0 || clip.Width <= 0 || clip.Height <= 0)
            { offscreen = true; return false; }
            offscreen = visible.Width <= 0 || visible.Height <= 0;
            return true;
        }
        if (element is Label && _window.Content.Root.TryGetLayoutBounds(element, out LayoutBox box))
        {
            bounds = box.BorderBox;
            visible = bounds;
            _visibleBounds[element] = visible;
            offscreen = IsOffscreen(element);
            return true;
        }
        bounds = default;
        visible = default;
        offscreen = true;
        return false;
    }

    private bool TryGetTargetElement(object target, out UiElement? element)
    {
        element = target switch
        {
            UiElement uiElement => uiElement,
            ListItemTarget item => item.Row,
            TreeNode item when item.TreeView is { } tree && tree.TryGetAccessibilityCaption(item, out Button caption) => caption,
            ChoiceTarget choice => choice.Owner,
            _ => null
        };
        return element is not null;
    }

    private int[] BuildHitOrder(Dictionary<int, Win32AccessibleNode> nodes)
    {
        if (_window.Coordinator?.GetCompletedBlockLayout() is not { } layout) return [];
        var idsByElement = new Dictionary<UiElement, List<int>>();
        foreach (var pair in _targets)
        {
            if (!nodes.ContainsKey(pair.Key) || !TryGetTargetElement(pair.Value, out UiElement? element)) continue;
            if (!idsByElement.TryGetValue(element!, out List<int>? ids)) idsByElement[element!] = ids = [];
            ids.Add(pair.Key);
        }
        var ordered = new List<int>();
        var added = new HashSet<int>();
        for (int index = layout.PaintOrder.Count - 1; index >= 0; index--)
        {
            UiElement painted = layout.PaintOrder[index].Element ?? layout.PaintOrder[index].Owner;
            if (!idsByElement.TryGetValue(painted, out List<int>? ids)) continue;
            foreach (int id in ids)
            {
                if (!IsVisibleTreeItem(id) || !added.Add(id)) continue;
                ordered.Add(id);
            }
        }
        return ordered.ToArray();
    }

    private bool IsVisibleTreeItem(int id)
    {
        if (!_targets.TryGetValue(id, out object? target) || target is not TreeNode item) return true;
        for (TreeNode? current = item.Parent; current is not null; current = current.Parent)
            if (!current.IsExpanded) return false;
        return true;
    }

    private static UiStampValue UiStamp(UiNode node) =>
        new(node.OwnerThreadId, node.AttachmentVersion, node.ParentLinkRevision, node.Parent);

    private static object RadioGroupStamp(RadioButtonGroup group, RadioButton[] members) =>
        new RadioGroupIdentity(group, members.Select(member => new RadioMemberIdentity(member, UiStamp(member))).ToArray());

    private static LogicalBounds Union(IEnumerable<LogicalBounds> bounds)
    {
        LogicalBounds[] items = bounds.ToArray();
        if (items.Length == 0) return default;
        double left = items.Min(item => item.X), top = items.Min(item => item.Y);
        double right = items.Max(item => item.X + item.Width), bottom = items.Max(item => item.Y + item.Height);
        return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private sealed class IdentityHolder(object? stamp, int id)
    {
        internal object? Stamp = stamp;
        internal int Id = id;
    }

    private readonly record struct UiStampValue(int? OwnerThreadId, long AttachmentVersion, long ParentLinkRevision, UiNode? Parent);
    private readonly record struct ItemStamp(object Owner, UiStampValue OwnerStamp, UiStampValue RowStamp);
    private readonly record struct ChoiceIdentity(object Owner, UiStampValue OwnerStamp, int Index, long ItemsRevision,
        long PopupGeneration, long RowAttachment);
    private sealed record ChoiceTarget(UiElement Owner, int Index, ChoiceIdentity Identity, bool WasSelected,
        long RowAttachment, long PopupGeneration, long SessionVersion);
    private sealed record ListItemTarget(ListBox Owner, ListItem Item, Button Row, UiStampValue OwnerStamp, UiStampValue RowStamp);
    private sealed record RadioMemberIdentity(RadioButton Button, UiStampValue Stamp);

    private sealed class RadioGroupIdentity(RadioButtonGroup group, RadioMemberIdentity[] members)
    {
        private RadioButtonGroup Group { get; } = group;
        private RadioMemberIdentity[] Members { get; } = members;

        public override bool Equals(object? obj) => obj is RadioGroupIdentity other && ReferenceEquals(Group, other.Group) &&
            Members.AsSpan().SequenceEqual(other.Members);

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(RuntimeHelpers.GetHashCode(Group));
            foreach (RadioMemberIdentity member in Members)
            {
                hash.Add(RuntimeHelpers.GetHashCode(member.Button));
                hash.Add(member.Stamp);
            }
            return hash.ToHashCode();
        }
    }

}
