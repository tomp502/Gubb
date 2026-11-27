using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TreeViewRetainedBehaviourTests
{
    [Test]
    public void Check_values_are_independent_and_event_reports_each_transition()
    {
        var root = new TreeNode("Root", "root");
        var child = new TreeNode("Child", "child");
        root.AddNode(child);
        var tree = new TreeView { CheckBoxes = true };
        tree.AddNode(root);
        var changes = new List<(TreeNode Node, bool Old, bool New)>();
        tree.NodeCheckedChanged += (_, e) => changes.Add((e.Node, e.OldValue, e.NewValue));

        root.IsChecked = true;
        root.IsChecked = true;
        child.IsChecked = true;
        root.IsChecked = false;

        Assert.That(changes, Is.EqualTo(new[] { (root, false, true), (child, false, true), (root, true, false) }));
        Assert.That(child.IsChecked, Is.True);
    }

    [Test]
    public void Check_state_survives_collapse_and_detach_reinsert()
    {
        var root = new TreeNode("Root", "root") { IsExpanded = true };
        var child = new TreeNode("Child", "child") { IsChecked = true };
        root.AddNode(child);
        var tree = new TreeView { CheckBoxes = true };
        tree.AddNode(root);
        root.IsExpanded = false;
        Assert.That(child.IsChecked, Is.True);
        Assert.That(root.RemoveNode(child), Is.True);
        Assert.That(child.TreeView, Is.Null);
        root.AddNode(child);
        Assert.That(child.IsChecked, Is.True);
        Assert.That(tree.FindNode("child"), Is.SameAs(child));
    }

    [Test]
    public void Sort_is_stable_for_equal_keys_and_only_changes_requested_siblings()
    {
        var tree = new TreeView();
        var zFirst = new TreeNode("Z first", "z-first");
        var a = new TreeNode("A", "a");
        var b = new TreeNode("B", "b");
        var zSecond = new TreeNode("Z second", "z-second");
        var parent = new TreeNode("Parent", "parent");
        var childZ = new TreeNode("Z child", "z-child");
        var childA = new TreeNode("A child", "a-child");
        tree.AddNode(zFirst);
        tree.AddNode(a);
        tree.AddNode(b);
        tree.AddNode(zSecond);
        tree.AddNode(parent);
        parent.AddNode(childZ);
        parent.AddNode(childA);
        tree.SortNodes(null, CompareFirstKeyCharacterDescending);
        Assert.That(tree.Nodes, Is.EqualTo(new[] { zFirst, zSecond, parent, b, a }));
        Assert.That(parent.Nodes, Is.EqualTo(new[] { childZ, childA }));
    }

    private static int CompareFirstKeyCharacterDescending(TreeNode left, TreeNode right) =>
        right.Key![0].CompareTo(left.Key![0]);

    [Test]
    public void Throwing_comparison_leaves_sibling_order_unpublished()
    {
        var tree = new TreeView();
        var a = new TreeNode("A", "a");
        var b = new TreeNode("B", "b");
        var c = new TreeNode("C", "c");
        tree.AddNode(a);
        tree.AddNode(b);
        tree.AddNode(c);
        Assert.Throws<InvalidOperationException>(() => tree.SortNodes(null, (_, _) => throw new InvalidOperationException("compare")));
        Assert.That(tree.Nodes, Is.EqualTo(new[] { a, b, c }));
    }

    [Test]
    public void Collapse_moves_selection_to_collapsed_ancestor()
    {
        var root = new TreeNode("Root", "root") { IsExpanded = true };
        var child = new TreeNode("Child", "child") { IsExpanded = true };
        var grandchild = new TreeNode("Grandchild", "grandchild");
        child.AddNode(grandchild);
        root.AddNode(child);
        var tree = new TreeView();
        tree.AddNode(root);
        tree.SelectedNode = grandchild;
        var transitions = new List<(TreeNode? Old, TreeNode? New)>();
        tree.SelectionChanged += (_, e) => transitions.Add((e.OldNode, e.NewNode));
        root.IsExpanded = false;
        Assert.That(tree.SelectedNode, Is.SameAs(root));
        Assert.That(transitions, Is.EqualTo(new[] { (grandchild, root) }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Expansion_callback_invalidates_collapsed_selection_promotion(bool removePromotedNode)
    {
        var root = new TreeNode("Root", "root") { IsExpanded = true };
        var child = new TreeNode("Child", "child") { IsExpanded = true };
        var grandchild = new TreeNode("Grandchild", "grandchild");
        child.AddNode(grandchild);
        root.AddNode(child);
        var tree = new TreeView();
        tree.AddNode(root);
        tree.SelectedNode = grandchild;
        var transitions = new List<(TreeNode? Old, TreeNode? New)>();
        tree.SelectionChanged += (_, change) => transitions.Add((change.OldNode, change.NewNode));
        tree.ExpansionChanged += (_, change) =>
        {
            if (ReferenceEquals(change.Node, child) && !change.IsExpanded)
            {
                if (removePromotedNode) root.RemoveNode(child);
                else tree.SelectedNode = root;
            }
        };

        child.IsExpanded = false;

        Assert.That(tree.SelectedNode, Is.SameAs(root));
        Assert.That(transitions, Is.EqualTo(new[] { ((TreeNode?)child, (TreeNode?)root) }));
        Assert.That(child.TreeView is null, Is.EqualTo(removePromotedNode));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Programmatic_expansion_callback_replaces_or_removes_requested_selection(bool removeRequestedNode)
    {
        var root = new TreeNode("Root", "root");
        var branch = new TreeNode("Branch", "branch");
        var requested = new TreeNode("Requested", "requested");
        branch.AddNode(requested);
        root.AddNode(branch);
        var previous = new TreeNode("Previous", "previous");
        var tree = new TreeView();
        tree.AddNode(root);
        tree.AddNode(previous);
        tree.SelectedNode = previous;
        var transitions = new List<(TreeNode? Old, TreeNode? New)>();
        tree.SelectionChanged += (_, change) => transitions.Add((change.OldNode, change.NewNode));
        tree.ExpansionChanged += (_, change) =>
        {
            if (!ReferenceEquals(change.Node, root) || !change.IsExpanded) return;
            if (removeRequestedNode) branch.RemoveNode(requested);
            else tree.SelectedNode = previous;
        };

        tree.SelectedNode = requested;

        Assert.That(tree.SelectedNode, Is.SameAs(removeRequestedNode ? branch : previous));
        Assert.That(requested.TreeView is null, Is.EqualTo(removeRequestedNode));
        Assert.That(transitions, Is.EqualTo(new[]
        {
            ((TreeNode?)requested, removeRequestedNode ? branch : previous)
        }));
    }

    [Test]
    public void Sorting_rejects_comparator_that_mutates_tree_but_keeps_its_change()
    {
        var tree = new TreeView();
        var a = new TreeNode("A", "a");
        var b = new TreeNode("B", "b");
        tree.AddNode(a);
        tree.AddNode(b);
        bool changed = false;
        Assert.Throws<InvalidOperationException>(() => tree.SortNodes(null, (left, right) =>
        {
            if (!changed)
            {
                changed = true;
                a.IsChecked = true;
            }
            return string.CompareOrdinal(left.Key, right.Key);
        }));
        Assert.That(tree.Nodes, Is.EqualTo(new[] { a, b }));
        Assert.That(a.IsChecked, Is.True);
    }

    [Test]
    public void Sorting_rejects_parent_from_another_tree()
    {
        var first = new TreeView();
        var second = new TreeView();
        var foreign = new TreeNode("Foreign", "foreign");
        second.AddNode(foreign);
        Assert.Throws<ArgumentException>(() => first.SortNodes(foreign, (left, right) => 0));
    }
}

[TestFixture]
public sealed class ListViewRetainedBehaviourTests
{
    [Test]
    public void Shift_and_control_shift_selection_use_anchor_and_display_order()
    {
        var (view, items) = MakeView();
        view.SelectionMode = ListViewSelectionMode.Extended;
        view.SelectFromInput(items[1]);
        view.SelectFromInput(items[3], shift: true, control: false);
        Assert.That(view.SelectedItems, Is.EqualTo(items.Skip(1).Take(3)));
        view.SelectFromInput(items[0], shift: true, control: true);
        Assert.That(view.SelectedItems, Is.EqualTo(items));
    }

    [Test]
    public void Control_selection_toggle_and_snapshot_event_keep_old_membership()
    {
        var (view, items) = MakeView();
        view.SelectionMode = ListViewSelectionMode.Extended;
        ListViewSelectionChangedEventArgs? observed = null;
        view.SelectionChanged += (_, e) => observed = e;
        view.SelectFromInput(items[0]);
        view.SelectFromInput(items[2], shift: false, control: true);
        Assert.That(view.SelectedItems, Is.EqualTo(new[] { items[0], items[2] }));
        Assert.That(observed!.OldItems, Is.EqualTo(new[] { items[0] }));
        Assert.That(observed.NewItems, Is.EqualTo(new[] { items[0], items[2] }));
        view.SelectFromInput(items[0], shift: false, control: true);
        Assert.That(view.SelectedItems, Is.EqualTo(new[] { items[2] }));
    }

    [Test]
    public void Sort_keeps_selection_snapshot_identity_and_does_not_raise_selection_event()
    {
        var (view, items) = MakeView();
        view.SelectionMode = ListViewSelectionMode.Extended;
        view.SetSelectedItems([items[0], items[2]]);
        IReadOnlyList<ListViewItem> snapshot = view.SelectedItems;
        int events = 0;
        view.SelectionChanged += (_, _) => events++;
        view.SortItems((left, right) => string.CompareOrdinal(right.Cells[0], left.Cells[0]));
        Assert.That(view.Items, Is.EqualTo(items.Reverse()));
        Assert.That(view.SelectedItems, Is.EqualTo(new[] { items[2], items[0] }));
        Assert.That(snapshot, Is.EqualTo(new[] { items[0], items[2] }));
        Assert.That(events, Is.Zero);
    }

    [Test]
    public void Sort_is_stable_and_throwing_comparison_preserves_current_order()
    {
        var (view, items) = MakeView("same", "same", "other");
        view.SortItems((left, right) => string.CompareOrdinal(left.Cells[0], right.Cells[0]));
        Assert.That(view.Items, Is.EqualTo(new[] { items[2], items[0], items[1] }));
        ListViewItem[] before = view.Items.ToArray();
        Assert.Throws<InvalidOperationException>(() => view.SortItems((_, _) => throw new InvalidOperationException("compare")));
        Assert.That(view.Items, Is.EqualTo(before));
    }

    [Test]
    public void Removing_selected_extended_rows_trims_membership_without_replacement()
    {
        var (view, items) = MakeView();
        view.SelectionMode = ListViewSelectionMode.Extended;
        view.SetSelectedItems(items);
        view.RemoveItem(items[1]);
        Assert.That(view.SelectedItems, Is.EqualTo(new[] { items[0], items[2], items[3] }));
        Assert.That(view.Items, Is.EqualTo(new[] { items[0], items[2], items[3] }));
    }

    [Test]
    public void Invalid_selection_set_is_atomic_and_does_not_change_existing_membership()
    {
        var (view, items) = MakeView();
        view.SelectionMode = ListViewSelectionMode.Extended;
        view.SetSelectedItems([items[0], items[2]]);
        Assert.Throws<ArgumentException>(() => view.SetSelectedItems([items[1], new ListViewItem(["foreign"])]));
        Assert.That(view.SelectedItems, Is.EqualTo(new[] { items[0], items[2] }));
        Assert.Throws<ArgumentException>(() => view.SetSelectedItems([items[1], items[1]]));
        Assert.That(view.SelectedItems, Is.EqualTo(new[] { items[0], items[2] }));
    }

    [Test]
    public void Check_toggle_is_independent_of_extended_selection_membership()
    {
        var (view, items) = MakeView();
        view.SelectionMode = ListViewSelectionMode.Extended;
        view.SetSelectedItems([items[0], items[2]]);
        var changes = new List<ListViewItemCheckedChangedEventArgs>();
        view.ItemCheckedChanged += (_, e) => changes.Add(e);
        items[1].IsChecked = true;
        Assert.That(view.SelectedItems, Is.EqualTo(new[] { items[0], items[2] }));
        Assert.That(changes.Select(e => (e.Item, e.OldValue, e.NewValue)), Is.EqualTo(new[] { (items[1], false, true) }));
    }

    private static (ListView View, ListViewItem[] Items) MakeView(params string[] names)
    {
        if (names.Length == 0)
            names = ["a", "b", "c", "d"];
        var items = names.Select(name => new ListViewItem([name])).ToArray();
        var view = new ListView([new ListViewColumn("Name", 100)]);
        foreach (ListViewItem item in items) view.AddItem(item);
        return (view, items);
    }
}

[TestFixture]
public sealed class ListBoxRetainedBehaviourTests
{
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(512)]
    public void Unbound_snapshot_publishes_rows_decorations_and_tab_candidate_once(int count)
    {
        var list = new ListBox();
        ListItem[] items = Enumerable.Range(0, count).Select(index => new ListItem($"row-{index}")).ToArray();
        Dictionary<ListItem, ListBoxRowDecorationKind> decorations = MakeDecorations(items);
        long revision = list.Revision;
        int publicationCount = 0;

        bool applied = list.ApplyUnboundItemsSnapshot(items, () => true, decorations, () =>
        {
            publicationCount++;
            Assert.That(list.Items, Is.EqualTo(items));
            foreach (ListItem item in items) Assert.That(list.Owns(item), Is.True);
        });

        Assert.That(applied, Is.True);
        Assert.That(publicationCount, Is.EqualTo(1));
        Assert.That(list.Revision, Is.EqualTo(revision + 1));
        Assert.That(list.Items, Is.EqualTo(items));
        if (count == 0)
        {
            Assert.That(list.TabCandidate, Is.SameAs(list.EmptyRow));
            Assert.That(list.EmptyRow.IsTabStop, Is.True);
        }
        else
        {
            Button first = list.Row(items[0])!;
            Assert.That(list.TabCandidate, Is.SameAs(first));
            Assert.That(first.IsTabStop, Is.True);
            for (int i = 0; i < items.Length; i++)
            {
                Button row = list.Row(items[i])!;
                Assert.That(row.ListRowDecoration, Is.EqualTo(decorations[items[i]]));
                Assert.That(row.IsTabStop, Is.EqualTo(i == 0));
            }
        }
    }

    [Test]
    public void Reentrant_unbound_snapshot_retires_superseded_rows_and_keeps_selection_clear()
    {
        var list = new ListBox();
        ListItem[] initial = [new("old-a"), new("old-b")];
        Assert.That(list.ApplyUnboundItemsSnapshot(initial, () => true, MakeDecorations(initial), static () => { }), Is.True);
        Button[] initialRows = initial.Select(item => list.Row(item)!).ToArray();
        list.SelectedItem = initial[1];

        ListItem[] superseded = [new("stale-a"), new("stale-b")];
        Button[] supersededRows = [];
        ListItem[] latest = [new("current")];
        bool nestedApplied = false;
        int clearedEvents = 0;
        list.SelectionChanged += (_, args) =>
        {
            if (args.OldItems.Count != 0 && args.NewItems.Count == 0) clearedEvents++;
        };

        bool outerApplied = list.ApplyUnboundItemsSnapshot(superseded, () => true, MakeDecorations(superseded), () =>
        {
            Assert.That(list.Items, Is.EqualTo(superseded));
            Assert.That(superseded.All(list.Owns), Is.True);
            Assert.That(list.SelectedItem, Is.Null);
            supersededRows = superseded.Select(item => list.Row(item)!).ToArray();
            nestedApplied = list.ApplyUnboundItemsSnapshot(latest, () => true, MakeDecorations(latest), () =>
            {
                Assert.That(list.Items, Is.EqualTo(latest));
                Assert.That(latest.All(list.Owns), Is.True);
            });
        });

        Assert.That(outerApplied, Is.False);
        Assert.That(nestedApplied, Is.True);
        Assert.That(clearedEvents, Is.Zero);
        Assert.That(list.Items, Is.EqualTo(latest));
        Assert.That(list.SelectedItem, Is.Null);
        Assert.That(list.TabCandidate, Is.SameAs(list.Row(latest[0])));
        Assert.That(initial.All(item => !list.Owns(item) && item.RawListBox is null), Is.True);
        Assert.That(initialRows.All(row => row.IsDisposed), Is.True);
        Assert.That(superseded.All(item => !list.Owns(item) && item.RawListBox is null), Is.True);
        Assert.That(supersededRows.All(row => row.IsDisposed), Is.True);
        Assert.That(list.Row(latest[0])!.IsDisposed, Is.False);
    }

    [Test]
    public void Unbound_snapshot_clears_selection_before_raising_one_change()
    {
        var list = new ListBox();
        ListItem[] initial = [new("old")];
        Assert.That(list.ApplyUnboundItemsSnapshot(initial, () => true, MakeDecorations(initial), static () => { }), Is.True);
        list.SelectedItem = initial[0];
        ListItem[] next = [new("new")];
        int selectionChanges = 0;
        list.SelectionChanged += (_, args) =>
        {
            if (args.OldItems.Count == 0 && args.NewItems.Count == 0) return;
            selectionChanges++;
            Assert.That(args.OldItems, Is.EqualTo(initial));
            Assert.That(args.NewItems, Is.Empty);
            Assert.That(list.Items, Is.EqualTo(next));
            Assert.That(list.SelectedItem, Is.Null);
            Assert.That(initial[0].RawListBox, Is.Null);
        };

        Assert.That(list.ApplyUnboundItemsSnapshot(next, () => true, MakeDecorations(next), static () => { }), Is.True);

        Assert.That(selectionChanges, Is.EqualTo(1));
        Assert.That(list.Items, Is.EqualTo(next));
        Assert.That(list.TabCandidate, Is.SameAs(list.Row(next[0])));
    }

    [Test]
    public void Disposing_list_during_unbound_commit_retires_staged_rows()
    {
        var list = new ListBox();
        ListItem[] initial = [new("old")];
        Assert.That(list.ApplyUnboundItemsSnapshot(initial, () => true, MakeDecorations(initial), static () => { }), Is.True);
        Button[] initialRows = initial.Select(item => list.Row(item)!).ToArray();
        ListItem[] staged = [new("staged-a"), new("staged-b")];
        Button[] stagedRows = [];

        bool applied = list.ApplyUnboundItemsSnapshot(staged, () => true, MakeDecorations(staged), () =>
        {
            stagedRows = staged.Select(item => list.Row(item)!).ToArray();
            list.Dispose();
        });

        Assert.That(applied, Is.False);
        Assert.That(list.IsDisposed, Is.True);
        Assert.That(initialRows.All(row => row.IsDisposed), Is.True);
        Assert.That(stagedRows, Has.Length.EqualTo(staged.Length));
        Assert.That(stagedRows.All(row => row.IsDisposed), Is.True);
        Assert.That(staged.All(item => item.RawListBox is null), Is.True);
    }

    [Test]
    public void Shift_navigation_selects_anchor_range_and_control_navigation_preserves_set()
    {
        var (list, items) = MakeList();
        list.SelectionMode = ListBoxSelectionMode.Extended;
        list.FocusAndSelect(items[1], shift: false, control: false);
        list.FocusAndSelect(items[3], shift: true, control: false);
        Assert.That(list.SelectedItems, Is.EqualTo(items.Skip(1).Take(3)));
        list.Navigate(EditorKey.Up, control: true);
        Assert.That(list.SelectedItems, Is.EqualTo(items.Skip(1).Take(3)));
    }

    [Test]
    public void Ctrl_shift_adds_range_and_ctrl_space_toggles_focused_membership()
    {
        var (list, items) = MakeList();
        list.SelectionMode = ListBoxSelectionMode.Extended;
        list.FocusAndSelect(items[0], false, false);
        list.FocusAndSelect(items[1], false, true);
        list.FocusAndSelect(items[3], true, true, controlShift: true);
        Assert.That(list.SelectedItems, Is.EqualTo(items));
        list.ToggleFocusedSelection();
        Assert.That(list.SelectedItems, Is.EqualTo(new[] { items[0], items[1], items[2] }));
    }

    [Test]
    public void Switching_back_to_single_retains_first_selected_in_list_order()
    {
        var (list, items) = MakeList();
        list.SelectionMode = ListBoxSelectionMode.Extended;
        list.SetSelectedItems([items[3], items[1]]);
        Assert.That(list.SelectedItems, Is.EqualTo(new[] { items[1], items[3] }));
        list.SelectionMode = ListBoxSelectionMode.Single;
        Assert.That(list.SelectedItems, Is.EqualTo(new[] { items[1] }));
    }

    [Test]
    public void Selection_events_and_reads_are_immutable_ordered_snapshots()
    {
        var (list, items) = MakeList();
        list.SelectionMode = ListBoxSelectionMode.Extended;
        ListBoxSelectionChangedEventArgs? change = null;
        list.SelectionChanged += (_, e) =>
        {
            if (e.NewItems.Count == 2)
                change = e;
        };
        list.SetSelectedItems([items[0], items[2]]);
        IReadOnlyList<ListItem> saved = list.SelectedItems;
        list.RemoveItem(items[0]);
        Assert.That(change!.NewItems, Is.EqualTo(new[] { items[0], items[2] }));
        Assert.That(saved, Is.EqualTo(new[] { items[0], items[2] }));
        Assert.That(list.SelectedItems, Is.EqualTo(new[] { items[2] }));
    }

    [Test]
    public void Invalid_selection_set_keeps_previous_extended_membership()
    {
        var (list, items) = MakeList();
        list.SelectionMode = ListBoxSelectionMode.Extended;
        list.SetSelectedItems([items[0], items[2]]);
        Assert.Throws<ArgumentException>(() => list.SetSelectedItems([items[1], new ListItem("foreign")]));
        Assert.That(list.SelectedItems, Is.EqualTo(new[] { items[0], items[2] }));
        Assert.Throws<ArgumentException>(() => list.SetSelectedItems([items[1], items[1]]));
        Assert.That(list.SelectedItems, Is.EqualTo(new[] { items[0], items[2] }));
    }

    [Test]
    public void Checkbox_value_is_orthogonal_to_extended_selection_set()
    {
        var (list, items) = MakeList();
        list.SelectionMode = ListBoxSelectionMode.Extended;
        list.SetSelectedItems([items[0], items[2]]);
        items[1].IsChecked = true;
        Assert.That(list.SelectedItems, Is.EqualTo(new[] { items[0], items[2] }));
        Assert.That(items[1].IsChecked, Is.True);
    }

    private static (ListBox List, ListItem[] Items) MakeList()
    {
        var items = Enumerable.Range(0, 4).Select(index => new ListItem(index.ToString())).ToArray();
        var list = new ListBox();
        foreach (ListItem item in items) list.AddItem(item);
        return (list, items);
    }

    private static Dictionary<ListItem, ListBoxRowDecorationKind> MakeDecorations(IEnumerable<ListItem> items)
    {
        var result = new Dictionary<ListItem, ListBoxRowDecorationKind>(ReferenceEqualityComparer.Instance);
        int index = 0;
        foreach (ListItem item in items)
            result.Add(item, index++ % 2 == 0 ? ListBoxRowDecorationKind.File : ListBoxRowDecorationKind.Folder);
        return result;
    }
}
