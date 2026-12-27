using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TreeViewAppendClearAcceptanceTests
{
    [Test]
    public void Attached_root_and_child_append_preserve_snapshots_and_visual_order()
    {
        using var fixture = new TreeFixture();
        TreeView tree = fixture.Tree;
        var firstRoot = new TreeNode("First", "first") { IsExpanded = true };
        tree.AddNode(firstRoot);
        var firstChild = new TreeNode("Child", "child") { IsExpanded = true };
        firstRoot.AddNode(firstChild);

        IReadOnlyList<TreeNode> rootsSnapshot = tree.Nodes;
        IReadOnlyList<TreeNode> childrenSnapshot = firstRoot.Nodes;
        var secondRoot = new TreeNode("Second", "second");
        var secondChild = new TreeNode("Second child", "second-child");
        tree.AddNode(secondRoot);
        firstRoot.AddNode(secondChild);

        Assert.That(tree.Nodes, Is.EqualTo(new[] { firstRoot, secondRoot }));
        Assert.That(firstRoot.Nodes, Is.EqualTo(new[] { firstChild, secondChild }));
        Assert.That(rootsSnapshot, Is.EqualTo(new[] { firstRoot }));
        Assert.That(childrenSnapshot, Is.EqualTo(new[] { firstChild }));
        Assert.That(tree.Caption(firstRoot), Is.Not.Null);
        Assert.That(tree.Caption(firstChild), Is.Not.Null);
        Assert.That(tree.Caption(secondChild), Is.Not.Null);
    }

    [Test]
    public void Detached_append_snapshots_clear_and_subtree_reuse_preserve_grandchildren()
    {
        var detachedParent = new TreeNode("Detached parent");
        var first = new TreeNode("First subtree");
        var firstGrandchild = new TreeNode("First grandchild");
        first.AddNode(firstGrandchild);
        var second = new TreeNode("Second subtree");
        var secondGrandchild = new TreeNode("Second grandchild");
        second.AddNode(secondGrandchild);
        IReadOnlyList<TreeNode> beforeAppend = detachedParent.Nodes;
        detachedParent.AddNode(first);
        detachedParent.AddNode(second);
        IReadOnlyList<TreeNode> beforeClear = detachedParent.Nodes;

        detachedParent.ClearNodes();

        Assert.That(beforeAppend, Is.Empty);
        Assert.That(beforeClear, Is.EqualTo(new[] { first, second }));
        Assert.That(detachedParent.Nodes, Is.Empty);
        Assert.That(first.Parent, Is.Null);
        Assert.That(second.Parent, Is.Null);
        Assert.That(first.Nodes, Is.EqualTo(new[] { firstGrandchild }));
        Assert.That(second.Nodes, Is.EqualTo(new[] { secondGrandchild }));
        Assert.That(firstGrandchild.Parent, Is.SameAs(first));
        Assert.That(secondGrandchild.Parent, Is.SameAs(second));

        var destination = new TreeNode("New destination");
        destination.AddNode(first);
        destination.AddNode(second);
        using var fixture = new TreeFixture();
        fixture.Tree.AddNode(destination);
        Assert.That(fixture.Tree.Nodes, Is.EqualTo(new[] { destination }));
        Assert.That(destination.Nodes, Is.EqualTo(new[] { first, second }));
        Assert.That(fixture.Tree.Caption(firstGrandchild), Is.Not.Null);
        Assert.That(fixture.Tree.Caption(secondGrandchild), Is.Not.Null);
    }

    [Test]
    public void Tree_append_rejects_null_duplicate_keys_wrong_thread_and_disposed_views_atomically()
    {
        var detached = new TreeNode("Parent", "parent");
        var existing = new TreeNode("Existing", "key");
        detached.AddNode(existing);
        Assert.Throws<ArgumentNullException>(() => detached.AddNode(null!));
        Assert.Throws<ArgumentException>(() => detached.AddNode(new TreeNode("Duplicate", "key")));
        Assert.That(detached.Nodes, Is.EqualTo(new[] { existing }));

        using var fixture = new TreeFixture();
        var attached = new TreeNode("Attached", "attached");
        fixture.Tree.AddNode(attached);
        Assert.Throws<ArgumentException>(() => fixture.Tree.AddNode(new TreeNode("Duplicate key", "attached")));
        var worker = Task.Run(() => Assert.Throws<InvalidOperationException>(
            () => fixture.Tree.AddNode(new TreeNode("Wrong thread", "wrong-thread"))));
        Assert.That(worker.Wait(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(worker.Result!.Message, Does.Contain("owning thread"));
        var childWorker = Task.Run(() => Assert.Throws<InvalidOperationException>(
            () => attached.AddNode(new TreeNode("Wrong child thread", "wrong-child-thread"))));
        Assert.That(childWorker.Wait(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(childWorker.Result!.Message, Does.Contain("owning thread"));
        Assert.Throws<ArgumentNullException>(() => fixture.Tree.AddNode(null!));
        Assert.That(fixture.Tree.Nodes, Is.EqualTo(new[] { attached }));

        var disposed = new TreeView();
        disposed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => disposed.AddNode(new TreeNode("After dispose")));
        Assert.Throws<ObjectDisposedException>(disposed.ClearNodes);
    }

    private sealed class TreeFixture : IDisposable
    {
        private static readonly TextContentMeasurer MeasureText =
            (text, _, _, _, _, _, _, _) => new TextContentMetrics(text.Length * 7, 7, 14);
        internal UiRoot Root { get; } = new();
        internal TreeView Tree { get; } = new();
        internal ControlCoordinator Coordinator { get; }

        internal TreeFixture()
        {
            Root.SetThemeStyleSheets([]);
            Root.AddChild(Tree);
            Coordinator = new ControlCoordinator(Root, static () => { }, measureText: MeasureText);
            Coordinator.Update(new LogicalBounds(0, 0, 320, 220));
        }

        public void Dispose()
        {
            Coordinator.Dispose();
            Root.Dispose();
        }
    }
}

[TestFixture]
public sealed class StatusBarPanelAcceptanceTests
{
    private static readonly TextContentMeasurer MeasureText =
        (text, _, _, _, _, _, _, _) => new TextContentMetrics(text.Length * 7, 7, 14);

    [Test]
    public void Three_panel_update_keeps_narrow_layout_and_caption_run_with_one_content_notification()
    {
        var first = new StatusBarPanel("Open", 52);
        var second = new StatusBarPanel("Line 2", 52);
        var final = new StatusBarPanel("Ready");
        var bar = new StatusBar([first, second, final]);
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.AddChild(bar);
        var notifications = 0;
        using var coordinator = new ControlCoordinator(root, () => notifications++, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 176, 40));
        Label[] labels = bar.InternalChildren.OfType<Label>().ToArray();
        UiText[] captions = labels.Select(label => label.InternalChildren.OfType<UiText>().Single()).ToArray();

        Assert.That(labels, Has.Length.EqualTo(3));
        Assert.That(captions.Select(caption => caption.Text), Is.EqualTo(new[] { "Open", "Line 2", "Ready" }));
        Assert.That(root.TryGetLayoutBounds(bar, out LayoutBox barBox), Is.True);
        Assert.That(barBox.BorderBox.Width, Is.EqualTo(176));
        LayoutBox[] panelBoxes = labels.Select(label =>
        {
            Assert.That(root.TryGetLayoutBounds(label, out LayoutBox box), Is.True);
            return box;
        }).ToArray();
        Assert.That(panelBoxes.All(box => Math.Abs(box.BorderBox.Y - panelBoxes[0].BorderBox.Y) < 0.001), Is.True);
        Assert.That(panelBoxes[0].BorderBox.Width, Is.EqualTo(52));
        Assert.That(panelBoxes[1].BorderBox.Width, Is.EqualTo(52));
        Assert.That(panelBoxes[2].BorderBox.Width, Is.GreaterThan(0));
        Assert.That(panelBoxes[0].BorderBox.X, Is.LessThan(panelBoxes[1].BorderBox.X));
        Assert.That(panelBoxes[1].BorderBox.X, Is.LessThan(panelBoxes[2].BorderBox.X));
        Assert.That(panelBoxes[2].BorderBox.Right, Is.LessThanOrEqualTo(barBox.BorderBox.Right + 0.001));
        using (ControlFrame initial = coordinator.Capture())
            Assert.That(initial.Controls.Select(control => control.Drawing).OfType<LabelDrawing>().Select(drawing => drawing.Text),
                Is.EqualTo(new[] { "Open", "Line 2", "Ready" }));

        int beforeChange = notifications;
        final.Text = "Saved \U0001F600";
        Assert.That(final.Text, Is.EqualTo("Saved \U0001F600"));
        Assert.That(captions[2].Text, Is.EqualTo("Saved \U0001F600"));
        Assert.That(labels[2].InternalChildren.Single(), Is.SameAs(captions[2]));
        Assert.That(notifications - beforeChange, Is.EqualTo(1));
        using (ControlFrame changed = coordinator.Capture())
            Assert.That(changed.Controls.Select(control => control.Drawing).OfType<LabelDrawing>().Select(drawing => drawing.Text),
                Is.EqualTo(new[] { "Open", "Line 2", "Saved \U0001F600" }));

        beforeChange = notifications;
        final.Text = "Saved \U0001F600";
        Assert.That(notifications, Is.EqualTo(beforeChange));
        Assert.That(captions[2].Text, Is.EqualTo("Saved \U0001F600"));

        AssertRejectedWithoutChange(final, captions[2], () => notifications, null!, typeof(ArgumentNullException));
        AssertRejectedWithoutChange(final, captions[2], () => notifications, "two\nlines", typeof(ArgumentException));
        AssertRejectedWithoutChange(final, captions[2], () => notifications, "lone \uD800", typeof(ArgumentException));
        AssertRejectedWithoutChange(final, captions[2], () => notifications, "lone \uDC00", typeof(ArgumentException));

        var foreign = new StatusBarPanel("Foreign");
        var foreignBar = new StatusBar([foreign]);
        Assert.Throws<InvalidOperationException>(() => bar.SetPanelText(foreign, "intruder"));
        Assert.That(foreign.Text, Is.EqualTo("Foreign"));
        Assert.That(captions[2].Text, Is.EqualTo("Saved \U0001F600"));
        Assert.That(notifications, Is.EqualTo(beforeChange));

        var worker = Task.Run(() => Assert.Throws<InvalidOperationException>(() => final.Text = "off thread"));
        Assert.That(worker.Wait(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(worker.Result!.Message, Does.Contain("owning thread"));
        Assert.That(captions[2].Text, Is.EqualTo("Saved \U0001F600"));
        Assert.That(notifications, Is.EqualTo(beforeChange));

        root.RemoveChild(bar);
        bar.Dispose();
        final.Text = "Detached";
        Assert.That(final.Text, Is.EqualTo("Detached"));
        var reused = new StatusBar([final]);
        Assert.That(reused.Panels.Single(), Is.SameAs(final));
        Assert.That(reused.InternalChildren.OfType<Label>().Single().InternalChildren.OfType<UiText>().Single().Text, Is.EqualTo("Detached"));

        root.RemoveChild(foreignBar);
        foreignBar.Dispose();
        reused.Dispose();
        coordinator.Dispose();
        root.Dispose();
    }

    private static void AssertRejectedWithoutChange(StatusBarPanel panel, UiText caption,
        Func<int> readNotifications, string invalid, Type exceptionType)
    {
        string previous = panel.Text;
        string previousCaption = caption.Text;
        int before = readNotifications();
        Assert.That(() => panel.Text = invalid, Throws.TypeOf(exceptionType));
        Assert.That(panel.Text, Is.EqualTo(previous));
        Assert.That(caption.Text, Is.EqualTo(previousCaption));
        Assert.That(readNotifications(), Is.EqualTo(before));
    }
}
