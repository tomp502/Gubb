using Gubb.Controls;
using Gubb.Layout;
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
    public void Sorting_keeps_comparator_check_changes_and_sorts_the_current_siblings()
    {
        var tree = new TreeView();
        var a = new TreeNode("A", "a");
        var b = new TreeNode("B", "b");
        tree.AddNode(b);
        tree.AddNode(a);
        bool changed = false;
        tree.SortNodes(null, (left, right) =>
        {
            if (!changed)
            {
                changed = true;
                a.IsChecked = true;
            }
            return string.CompareOrdinal(left.Key, right.Key);
        });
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
    public void Wrong_cell_count_is_rejected_without_changing_items_or_tree()
    {
        var view = new ListView([new ListViewColumn("Name", 80), new ListViewColumn("Value", 70)]);
        var existing = new ListViewItem(["existing", "value"]);
        view.AddItem(existing);
        IReadOnlyList<ListViewItem> itemsBefore = view.Items;
        UiElement[] treeBefore = UiNode.EnumerateAllElements(view).ToArray();
        var wrongCount = new ListViewItem(["one cell"]);

        Assert.Throws<ArgumentException>(() => view.AddItem(wrongCount));

        Assert.That(wrongCount.ListView, Is.Null);
        Assert.That(view.Items, Is.EqualTo(new[] { existing }));
        Assert.That(itemsBefore, Is.EqualTo(new[] { existing }));
        Assert.That(UiNode.EnumerateAllElements(view), Is.EqualTo(treeBefore));
    }

    [Test]
    public void Public_item_and_cell_snapshots_survive_later_append_and_edit()
    {
        var view = new ListView([new ListViewColumn("Name", 80), new ListViewColumn("Value", 70)]);
        var first = new ListViewItem(["before", "one"]);
        view.AddItem(first);
        IReadOnlyList<ListViewItem> savedItems = view.Items;
        IReadOnlyList<string> savedCells = first.Cells;

        first.SetCellText(0, "after");
        var second = new ListViewItem(["second", "two"]);
        view.AddItem(second);

        Assert.That(savedItems, Is.EqualTo(new[] { first }));
        Assert.That(savedCells, Is.EqualTo(new[] { "before", "one" }));
        Assert.That(view.Items, Is.EqualTo(new[] { first, second }));
        Assert.That(first.Cells, Is.EqualTo(new[] { "after", "one" }));
    }

    [TestCase(ListViewSelectionMode.Single)]
    [TestCase(ListViewSelectionMode.Extended)]
    public void Tab_stop_candidate_is_selected_or_first_and_disables_as_a_set(ListViewSelectionMode mode)
    {
        var (view, items) = MakeView();
        view.SelectionMode = mode;
        ListViewRow[] rows = items.Select(item => view.Row(item)!).ToArray();
        void AssertOnlyTabStop(ListViewRow? expected)
        {
            ListViewRow[] actual = UiNode.EnumerateAllElements(view).OfType<ListViewRow>().Where(row => row.IsTabStop).ToArray();
            if (expected is null) Assert.That(actual, Is.Empty);
            else Assert.That(actual, Is.EqualTo(new[] { expected }));
        }

        Assert.That(view.TabCandidate, Is.SameAs(rows[0]));
        AssertOnlyTabStop(rows[0]);
        view.SelectedItem = items[2];
        Assert.That(view.TabCandidate, Is.SameAs(rows[2]));
        AssertOnlyTabStop(rows[2]);
        view.IsTabStop = false;
        Assert.That(view.TabCandidate, Is.SameAs(rows[2]));
        AssertOnlyTabStop(null);
        view.IsTabStop = true;
        AssertOnlyTabStop(rows[2]);
        view.ClearItems();
        Assert.That(view.TabCandidate, Is.SameAs(view.EmptyRow));
        AssertOnlyTabStop(view.EmptyRow);
    }

    [Test]
    public void Tab_pass_stops_after_callback_selects_and_focuses_a_new_successor()
    {
        using var root = new UiRoot();
        var (view, items) = MakeView();
        var successor = new ListViewItem(["successor"]);
        root.AddChild(view);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(300));
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(text.Length * 7, 7, 14);
        bool armed = false;
        bool changed = false;
        long focusIntentGeneration = 0;
        long outerIntentGeneration = 0;
        long successorIntentGeneration = 0;
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: measure,
            classifiedChanged: (node, kind) =>
            {
                if (!armed || changed || kind != UiChangeKind.State || !ReferenceEquals(node, view.Row(items[0]))) return;
                changed = true;
                Assert.That(view.TryGetStagedFocusIntent(out ListViewItem? outerItem, out outerIntentGeneration,
                    out _, out _, out _), Is.True);
                Assert.That(outerItem, Is.SameAs(items[2]));
                Assert.That(outerIntentGeneration, Is.EqualTo(focusIntentGeneration + 1));

                view.AddItem(successor);
                Assert.That(view.FocusIntentGeneration, Is.EqualTo(outerIntentGeneration));
                view.RecordLogicalFocus(view.Row(successor)!);
                Assert.That(view.FocusIntentGeneration, Is.EqualTo(outerIntentGeneration));
                view.SelectedItem = successor;
                Assert.That(view.HasCurrentFocusIntent(out ListViewItem? successorIntentItem, out successorIntentGeneration,
                    out _, out _, out _), Is.True);
                Assert.That(successorIntentItem, Is.SameAs(successor));
                Assert.That(successorIntentGeneration, Is.GreaterThan(outerIntentGeneration));
            });
        coordinator.Update(new(0, 0, 160, 300));
        List<UiElement> focusAdmissions = [];
        coordinator.FocusAdmission = control => { focusAdmissions.Add(control); return true; };
        ListViewRow original = view.Row(items[0])!;
        Assert.That(coordinator.SetKeyboardTarget(original), Is.True);
        coordinator.SetKeyboardFocus(true);
        focusAdmissions.Clear();
        long focusRevision = coordinator.KeyboardFocusRevision;
        focusIntentGeneration = view.FocusIntentGeneration;
        armed = true;
        view.SelectFromInput(items[2]);
        armed = false;

        Assert.That(changed, Is.True);
        Assert.That(view.FocusIntentGeneration, Is.EqualTo(successorIntentGeneration));
        Assert.That(view.HasCurrentFocusIntent(out ListViewItem? pendingItem, out long pendingGeneration, out _, out _, out _), Is.True);
        Assert.That(pendingItem, Is.SameAs(successor));
        Assert.That(pendingGeneration, Is.EqualTo(successorIntentGeneration));
        Assert.That(focusAdmissions, Is.Empty);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(original));
        Assert.That(coordinator.KeyboardFocusRevision, Is.EqualTo(focusRevision));
        coordinator.Update(new(0, 0, 160, 300));

        Assert.That(view.Items, Is.EqualTo(items.Append(successor)));
        Assert.That(view.SelectedItem, Is.SameAs(successor));
        Assert.That(items.Any(view.IsSelected), Is.False);
        Assert.That(view.IsSelected(successor), Is.True);
        Assert.That(view.TabCandidate, Is.SameAs(view.Row(successor)));
        Assert.That(items.Select(item => view.Row(item)!).Append(view.Row(successor)!).Where(row => row.IsTabStop),
            Is.EqualTo(new[] { view.Row(successor) }));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(view.Row(successor)));
        Assert.That(focusAdmissions.Where(control => control is ListViewRow).Distinct(ReferenceEqualityComparer.Instance),
            Is.EqualTo(new[] { view.Row(successor) }));
        Assert.That(coordinator.KeyboardFocusRevision, Is.EqualTo(focusRevision + 1));
        Assert.That(root.TryGetLayoutBounds(original, out LayoutBox originalBounds), Is.True);
        Assert.That(originalBounds.BorderBox.Height, Is.GreaterThan(0));
        Assert.That(root.TryGetLayoutBounds(view.Row(successor)!, out LayoutBox successorBounds), Is.True);
        Assert.That(successorBounds.BorderBox.Height, Is.GreaterThan(0));
    }

    [Test]
    public void Clear_continues_after_row_notification_failure_and_preserves_adopted_row_and_successor()
    {
        var (view, items) = MakeView("first", "second");
        ListViewRow firstRow = view.Row(items[0])!;
        ListViewRow secondRow = view.Row(items[1])!;
        var adopter = new UiElement();
        var successor = new ListViewItem(["successor"]);
        var later = new ListViewItem(["later"]);
        var primary = new InvalidOperationException("row unlink notification failed");
        int firstDisposals = 0, secondDisposals = 0;
        _ = firstRow.RegisterBeforeDisposeCallback(() => firstDisposals++);
        _ = secondRow.RegisterBeforeDisposeCallback(() => secondDisposals++);
        bool injected = false;
        view.AttachTreeWithChangeDetails((node, kind) =>
        {
            if (injected || kind != UiChangeKind.Structure || firstRow.Parent is not null) return;
            injected = true;
            adopter.AddChild(firstRow);
            view.AddItem(successor);
            throw primary;
        });

        Assert.That(Assert.Throws<InvalidOperationException>(() => view.ClearItems()), Is.SameAs(primary));

        Assert.That(injected, Is.True);
        Assert.That(view.Items, Is.EqualTo(new[] { successor }));
        Assert.That(view.Owns(successor), Is.True);
        Assert.That(view.Row(successor)!.IsDisposed, Is.False);
        Assert.That(view.Row(items[0]), Is.Null);
        Assert.That(view.Row(items[1]), Is.Null);
        Assert.That(firstRow.Parent, Is.SameAs(adopter));
        Assert.That(firstRow.IsDisposed, Is.False);
        Assert.That(firstDisposals, Is.Zero);
        Assert.That(secondRow.IsDisposed, Is.True);
        Assert.That(secondDisposals, Is.EqualTo(1));

        Assert.DoesNotThrow(() => view.AddItem(later));
        Assert.That(view.Items, Is.EqualTo(new[] { successor, later }));
        Assert.That(view.Owns(later), Is.True);
        view.DetachTree();
        adopter.Dispose();
        view.Dispose();
    }

    [TestCase("placeholder-insert")]
    [TestCase("old-row-unlink")]
    public void Clear_completes_original_rows_after_one_shot_notification_failure(string failurePoint)
    {
        var (view, items) = MakeView("first", "second");
        view.SelectionMode = ListViewSelectionMode.Extended;
        view.SetSelectedItems(items);
        ListViewRow[] rows = items.Select(item => view.Row(item)!).ToArray();
        int[] disposalCounts = new int[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            int captured = i;
            _ = rows[i].RegisterBeforeDisposeCallback(() => disposalCounts[captured]++);
        }
        var primary = new InvalidOperationException($"{failurePoint} notification failed");
        bool injected = false;
        view.AttachTreeWithChangeDetails((node, kind) =>
        {
            if (injected || kind != UiChangeKind.Structure) return;
            bool reachedPoint = failurePoint == "placeholder-insert"
                ? view.EmptyRow.Parent is not null
                : rows[0].Parent is null;
            if (!reachedPoint) return;
            injected = true;
            throw primary;
        });

        Assert.That(Assert.Throws<InvalidOperationException>(() => view.ClearItems()), Is.SameAs(primary));

        Assert.That(injected, Is.True);
        Assert.That(view.Items, Is.Empty);
        Assert.That(view.SelectedItems, Is.Empty);
        for (int i = 0; i < items.Length; i++)
        {
            Assert.That(view.Row(items[i]), Is.Null);
            Assert.That(rows[i].IsDisposed, Is.True);
            Assert.That(UiNode.EnumerateAllElements(view), Does.Not.Contain(rows[i]));
            Assert.That(disposalCounts[i], Is.EqualTo(1));
        }
        Assert.That(view.EmptyRow.IsDisposed, Is.False);
        Assert.That(view.EmptyRow.Parent, Is.Not.Null);
        Assert.That(view.TabCandidate, Is.SameAs(view.EmptyRow));
        Assert.That(view.EmptyRow.IsTabStop, Is.True);
        Assert.That(view.Header.IsTabStop, Is.False);

        Assert.DoesNotThrow(() => view.ClearItems());
        var successor = new ListViewItem(["successor"]);
        Assert.DoesNotThrow(() => view.AddItem(successor));
        view.SelectedItem = successor;
        Assert.That(view.Items, Is.EqualTo(new[] { successor }));
        Assert.That(view.SelectedItem, Is.SameAs(successor));
        Assert.That(view.TabCandidate, Is.SameAs(view.Row(successor)));
        Assert.That(view.Row(successor)!.IsDisposed, Is.False);
        view.DetachTree();
        view.Dispose();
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
                Assert.That(((ListBox.DecoratedRowButton)row).Decoration, Is.EqualTo(decorations[items[i]]));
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

    [TestCase(false)]
    [TestCase(true)]
    public void Mutable_remove_or_clear_preserves_a_row_adopted_during_unlink(bool clear)
    {
        var (list, items) = MakeList();
        ListItem selected = items[0];
        list.SelectedItem = selected;
        Button removedRow = list.Row(selected)!;
        var adopter = new UiElement();
        var successor = new ListItem("successor");
        var changes = new List<ListBoxSelectionChangedEventArgs>();
        list.SelectionChanged += (_, args) => changes.Add(args);
        bool adopted = false;
        list.AttachTreeWithChangeDetails((_, kind) =>
        {
            if (adopted || kind != UiChangeKind.Structure || removedRow.Parent is not null) return;
            adopted = true;
            adopter.AddChild(removedRow);
            list.AddItem(successor);
        });

        if (clear) list.ClearItems();
        else Assert.That(list.RemoveItem(selected), Is.True);

        ListItem[] expectedItems = clear ? [successor] : items.Skip(1).Append(successor).ToArray();
        ListItem[] expectedSelection = clear ? [] : [items[1]];
        Assert.That(adopted, Is.True);
        Assert.That(removedRow.IsDisposed, Is.False);
        Assert.That(removedRow.Parent, Is.SameAs(adopter));
        Assert.That(list.Items, Is.EqualTo(expectedItems));
        Assert.That(list.SelectedItem, Is.EqualTo(clear ? null : items[1]));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].OldItems, Is.EqualTo(new[] { selected }));
        Assert.That(changes[0].NewItems, Is.EqualTo(expectedSelection));
        Assert.That(list.TabCandidate, Is.SameAs(clear ? list.Row(successor) : list.Row(items[1])));

        list.ClearItems();
        Assert.That(list.Items, Is.Empty);
        Assert.That(list.TabCandidate, Is.SameAs(list.EmptyRow));
        Assert.That(list.EmptyRow.IsTabStop, Is.True);
        Assert.That(removedRow.Parent, Is.SameAs(adopter));
        adopter.Dispose();
        list.Dispose();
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
    public void Ctrl_shift_navigation_unions_the_anchor_range_with_a_disjoint_selection()
    {
        var (list, items) = MakeList();
        list.SelectionMode = ListBoxSelectionMode.Extended;
        list.FocusAndSelect(items[0], shift: false, control: false);
        list.FocusAndSelect(items[3], shift: false, control: true);

        Assert.That(list.SelectedItems, Is.EqualTo(new[] { items[0], items[3] }));
        Assert.That(list.Navigate(EditorKey.Up, shift: true, control: true), Is.True);

        Assert.That(list.SelectedItems, Is.EqualTo(new[] { items[0], items[2], items[3] }));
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

[TestFixture]
public sealed class RichTextViewRetainedReplacementTests
{
    [Test]
    public void Set_runs_keeps_nested_successor_after_old_paragraph_disposal_callback_throws()
    {
        var view = new RichTextView([new RichTextRun("initial")]);
        var root = new UiElement();
        root.AddChild(view);
        UiElement oldParagraph = Paragraph(view);
        var primary = new InvalidOperationException("old paragraph disposal callback failed");
        bool callbackEntered = false;
        bool oldParagraphWasUnlinked = false;
        bool oldParagraphWasLive = false;
        bool outerPublicationWasVisible = false;
        UiElement? outerParagraph = null;
        UiElement? nestedSuccessor = null;
        IReadOnlyList<RichTextRun>? runsDuringCallback = null;

        using IDisposable registration = oldParagraph.RegisterBeforeDisposeCallback(() =>
        {
            callbackEntered = true;
            oldParagraphWasUnlinked = oldParagraph.Parent is null;
            oldParagraphWasLive = !oldParagraph.IsDisposed;
            runsDuringCallback = view.Runs.ToArray();
            outerParagraph = Paragraph(view);
            outerPublicationWasVisible = !outerParagraph.IsDisposed &&
                ParagraphText(outerParagraph) == "outer";
            view.SetRuns([new RichTextRun("nested"), new RichTextRun(" successor")]);
            nestedSuccessor = Paragraph(view);
            throw primary;
        });

        Exception failure = Assert.Catch<Exception>(() => view.SetRuns([new RichTextRun("outer")]))!;

        Assert.That(callbackEntered, Is.True);
        Assert.That(oldParagraphWasUnlinked, Is.True);
        Assert.That(oldParagraphWasLive, Is.True);
        Assert.That(outerPublicationWasVisible, Is.True);
        Assert.That(runsDuringCallback, Is.EqualTo(new[] { new RichTextRun("outer") }));
        Assert.That(failure, Is.SameAs(primary));
        Assert.That(oldParagraph.IsDisposed, Is.True);

        UiElement publishedOuterParagraph = outerParagraph ??
            throw new InvalidOperationException("The outer paragraph was not observed during disposal.");
        UiElement retainedSuccessor = nestedSuccessor ??
            throw new InvalidOperationException("The nested replacement was not published.");
        Assert.That(publishedOuterParagraph.IsDisposed, Is.True);
        Assert.That(retainedSuccessor.IsDisposed, Is.False);
        Assert.That(retainedSuccessor.Parent, Is.Not.Null);
        Assert.That(Paragraph(view), Is.SameAs(retainedSuccessor));
        AssertRunsMatchParagraph(view, [new RichTextRun("nested"), new RichTextRun(" successor")]);

        var changes = new List<UiChangeKind>();
        root.AttachTreeWithChangeDetails((_, kind) => changes.Add(kind));
        try
        {
            view.SetRuns([new RichTextRun("later")]);
            UiElement currentParagraph = Paragraph(view);
            Assert.That(currentParagraph.Parent, Is.Not.Null);
            Assert.That(currentParagraph.OwnerThreadId, Is.EqualTo(root.OwnerThreadId));
            Assert.That(retainedSuccessor.OwnerThreadId, Is.Null);
        }
        finally
        {
            root.DetachTree();
        }
        Assert.That(retainedSuccessor.IsDisposed, Is.True);
        Assert.That(changes, Does.Contain(UiChangeKind.Structure));
        AssertRunsMatchParagraph(view, [new RichTextRun("later")]);

        root.Dispose();
    }

    private static UiElement Paragraph(RichTextView view) =>
        UiNode.EnumerateAllElements(view).Single(element => element.Tag == "p");

    private static string ParagraphText(UiElement paragraph) => string.Concat(paragraph.InternalChildren
        .OfType<UiElement>().SelectMany(span => span.InternalChildren.OfType<UiText>())
        .Select(text => text.Text));

    private static void AssertRunsMatchParagraph(RichTextView view, IReadOnlyList<RichTextRun> expected)
    {
        Assert.That(view.Runs, Is.EqualTo(expected));
        Assert.That(ParagraphText(Paragraph(view)), Is.EqualTo(string.Concat(expected.Select(run => run.Text))));
    }

}
