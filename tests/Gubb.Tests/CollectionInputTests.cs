using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CollectionInputTests
{
    private static readonly LogicalBounds Viewport = new(0, 0, 400, 300);

    private static TextContentMetrics MeasureText(string text, string? family, double size, bool wrap,
        FontWeight weight = FontWeight.Normal, object? identity = null) =>
        new(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.25);

    private sealed class ListViewHarness : IDisposable
    {
        internal UiRoot Root { get; } = new();
        internal ListView View { get; } = new([new ListViewColumn("Name", 120), new ListViewColumn("Value", 100)]);
        internal ListViewItem Alpha { get; } = new(["alpha", "one"]);
        internal ListViewItem Beta { get; } = new(["beta", "two"]);
        internal ControlCoordinator Coordinator { get; }
        private readonly ControlPlacement[] _placements;

        internal ListViewHarness()
        {
            View.AddItem(Alpha);
            View.AddItem(Beta);
            Root.Add(View);
            _placements =
            [
                new(View.Header, new(0, 0, 220, 28)),
                new(View.Row(Alpha)!, new(0, 28, 220, 28)),
                new(View.Row(Beta)!, new(0, 56, 220, 28)),
                new(View.HorizontalScrollBar, new(0, 286, 220, 14))
            ];
            Coordinator = new(_placements, null, () => { }, root: Root);
            Coordinator.Update(Viewport, _ => _placements);
        }

        internal void Update() => Coordinator.Update(Viewport, _ => _placements);

        internal (double X, double Y) FirstColumnDivider()
        {
            Assert.That(Coordinator.TryGetDisplayPlacement(View.Header, out LogicalBounds header, out _, requireEnabled: false), Is.True);
            return (header.X + View.ColumnWidths.Widths[0], header.Y + header.Height / 2);
        }

        public void Dispose()
        {
            Coordinator.Dispose();
            Root.Dispose();
        }
    }

    private sealed class TreeHarness : IDisposable
    {
        internal UiRoot Root { get; } = new();
        internal TreeView Tree { get; } = new();
        internal ControlCoordinator Coordinator { get; }

        internal TreeHarness(TreeNode root)
        {
            Tree.AddNode(root);
            Root.Add(Tree);
            Coordinator = new(Root, () => { }, measureText: MeasureText);
            Coordinator.Update(Viewport);
        }

        internal void Focus(TreeNode node)
        {
            Assert.That(Tree.Caption(node), Is.Not.Null);
            Assert.That(Coordinator.SetKeyboardTarget(Tree.Caption(node)!), Is.True);
            Coordinator.SetKeyboardFocus(true);
        }

        internal (double X, double Y) MarkerPoint(TreeNode node)
        {
            Assert.That(Coordinator.TryGetDisplayPlacement(Tree.Caption(node)!, out LogicalBounds bounds, out _, requireEnabled: false), Is.True);
            return (bounds.X + 10, bounds.Y + 10);
        }

        public void Dispose()
        {
            Coordinator.Dispose();
            Root.Dispose();
        }
    }

    [Test]
    public void ListViewColumnResizePublishesWidthsDuringDragAndRetainsOnRelease()
    {
        using var fixture = new ListViewHarness();
        (double x, double y) = fixture.FirstColumnDivider();
        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);

        fixture.Coordinator.PointerMoved(x + 30, y);
        Assert.That(fixture.View.ColumnWidths.Widths[0], Is.EqualTo(150));
        Assert.That(fixture.View.ColumnWidths.Widths[1], Is.EqualTo(100));

        fixture.Coordinator.PointerReleased(x + 30, y);
        Assert.That(fixture.View.ColumnWidths.Widths[0], Is.EqualTo(150));
        Assert.That(fixture.View.ColumnWidths.Total, Is.EqualTo(250));
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void ListViewColumnResizeAppliesFinalWidthFromReleasePosition()
    {
        using var fixture = new ListViewHarness();
        (double x, double y) = fixture.FirstColumnDivider();
        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);

        fixture.Coordinator.PointerMoved(x + 20, y);
        Assert.That(fixture.View.ColumnWidths.Widths[0], Is.EqualTo(140));
        Assert.That(fixture.View.ColumnWidths.Widths[1], Is.EqualTo(100));

        fixture.Coordinator.PointerReleased(x + 35, y);

        Assert.That(fixture.View.ColumnWidths.Widths[0], Is.EqualTo(155));
        Assert.That(fixture.View.ColumnWidths.Widths[1], Is.EqualTo(100));
        Assert.That(fixture.View.ColumnWidths.Total, Is.EqualTo(255));
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void ListViewCaptureCancellationRestoresOriginalColumnWidthSnapshot()
    {
        using var fixture = new ListViewHarness();
        ListViewColumnWidths before = fixture.View.ColumnWidths;
        (double x, double y) = fixture.FirstColumnDivider();
        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);
        fixture.Coordinator.PointerMoved(x + 30, y);
        Assert.That(fixture.View.ColumnWidths.Widths[0], Is.EqualTo(150));

        fixture.Coordinator.CancelInput();

        Assert.That(fixture.View.ColumnWidths, Is.SameAs(before));
        Assert.That(fixture.View.ColumnWidths.Widths, Is.EqualTo(new[] { 120d, 100d }));
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void ListViewResizeTestingCaptureTracksOperationPointerAndRelease()
    {
        using var fixture = new ListViewHarness();
        long attachment = fixture.View.AttachmentVersion;
        (double startX, double startY) = fixture.FirstColumnDivider();
        double endX = startX + 30, endY = startY;
        Assert.That(fixture.Coordinator.PointerPressed(startX, startY), Is.True);
        Assert.That(fixture.Coordinator.TryGetTestingListViewResizeCapture(fixture.View, null,
            out long operation, out double pointerX, out double capturedStartX, out int capturedColumn,
            out ListViewColumnWidths startWidths, out ListViewColumnWidths currentWidths), Is.True);
        Assert.That(operation, Is.GreaterThan(0));
        Assert.That(capturedColumn, Is.EqualTo(0));
        Assert.That(capturedStartX, Is.EqualTo(startX));
        Assert.That(startWidths.Widths[0], Is.EqualTo(120));
        Assert.That(startWidths.Widths[1], Is.EqualTo(100));
        Assert.That(pointerX, Is.EqualTo(startX));
        Assert.That(currentWidths.Widths[0], Is.EqualTo(120));
        Assert.That(currentWidths.Widths[1], Is.EqualTo(100));

        fixture.Coordinator.PointerMoved(endX, endY);
        fixture.Update();
        Assert.That(fixture.Coordinator.TryGetTestingListViewResizeCapture(fixture.View, operation,
            out long movedOperation, out pointerX, out capturedStartX, out capturedColumn,
            out startWidths, out currentWidths), Is.True);
        Assert.That(movedOperation, Is.EqualTo(operation));
        Assert.That(capturedColumn, Is.EqualTo(0));
        Assert.That(capturedStartX, Is.EqualTo(startX));
        Assert.That(pointerX, Is.EqualTo(endX));
        Assert.That(currentWidths.Widths[0], Is.EqualTo(150));
        Assert.That(currentWidths.Widths[1], Is.EqualTo(100));
        Assert.That(fixture.View.ColumnWidths.Widths[0], Is.EqualTo(150));
        Assert.That(fixture.View.ColumnWidths.Widths[1], Is.EqualTo(100));

        fixture.Coordinator.PointerReleased(endX, endY);
        Assert.That(fixture.View.ColumnWidths.Widths[0], Is.EqualTo(150));
        Assert.That(fixture.View.ColumnWidths.Widths[1], Is.EqualTo(100));
        Assert.That(fixture.Coordinator.IsTestingListViewResizeReleased(fixture.View, attachment, operation), Is.True);
        Assert.That(fixture.Coordinator.IsTestingListViewResizeReleased(fixture.View, attachment, 0), Is.False);
        Assert.That(fixture.Coordinator.IsTestingListViewResizeReleased(fixture.View, attachment + 1, operation), Is.False);
    }

    [Test]
    public void ListViewResizeTestingCaptureReportsFactsForFixtureAdmission()
    {
        using var fixture = new ListViewHarness();
        (double x, double y) = fixture.FirstColumnDivider();
        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);
        Assert.That(fixture.Coordinator.TryGetTestingListViewResizeCapture(fixture.View, null,
            out long operation, out _, out _, out int capturedColumn, out ListViewColumnWidths startWidths,
            out ListViewColumnWidths currentWidths), Is.True);
        Assert.That(operation, Is.GreaterThan(0));
        Assert.That(capturedColumn, Is.EqualTo(0));
        Assert.That(fixture.View.Columns[0].Caption, Is.EqualTo("Name"));
        Assert.That(startWidths.Widths[0], Is.EqualTo(120));
        Assert.That(startWidths.Widths[1], Is.EqualTo(100));
        Assert.That(currentWidths.Widths[0], Is.EqualTo(120));
        Assert.That(currentWidths.Widths[1], Is.EqualTo(100));
        Assert.That(fixture.Coordinator.TryGetTestingListViewResizeCapture(fixture.View, operation + 1,
            out _, out _, out _, out _, out _, out _), Is.False);
    }

    [Test]
    public void TreeViewArrowNavigationFollowsExpandedVisibleRowsAndMovesFocus()
    {
        var root = new TreeNode("Root", "root") { IsExpanded = true };
        var branch = new TreeNode("Branch", "branch") { IsExpanded = true };
        var leaf = new TreeNode("Leaf", "leaf");
        var sibling = new TreeNode("Sibling", "sibling");
        branch.AddNode(leaf);
        root.AddNode(branch);
        root.AddNode(sibling);
        using var fixture = new TreeHarness(root);
        fixture.Focus(root);

        Assert.That(fixture.Coordinator.TreeNavigationKey(EditorKey.Down, false, false, false), Is.True);
        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(branch));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Tree.Caption(branch)));
        Assert.That(fixture.Coordinator.TreeNavigationKey(EditorKey.Right, false, false, false), Is.True);
        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(leaf));
        Assert.That(fixture.Coordinator.TreeNavigationKey(EditorKey.Up, false, false, false), Is.True);
        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(branch));
    }

    [Test]
    public void TreeViewLeftCollapsesSelectedBranchBeforeMovingToItsParent()
    {
        var root = new TreeNode("Root", "root") { IsExpanded = true };
        var branch = new TreeNode("Branch", "branch") { IsExpanded = true };
        var leaf = new TreeNode("Leaf", "leaf");
        branch.AddNode(leaf);
        root.AddNode(branch);
        using var fixture = new TreeHarness(root);
        fixture.Tree.SelectedNode = branch;
        fixture.Focus(branch);

        Assert.That(fixture.Coordinator.TreeNavigationKey(EditorKey.Left, false, false, false), Is.True);
        Assert.That(branch.IsExpanded, Is.False);
        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(branch));
        Assert.That(fixture.Coordinator.TreeNavigationKey(EditorKey.Left, false, false, false), Is.True);
        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(root));
    }

    [Test]
    public void TreeViewCollapsingAncestorPromotesSelectionAndHidesDescendantPlacement()
    {
        var root = new TreeNode("Root", "root") { IsExpanded = true };
        var branch = new TreeNode("Branch", "branch") { IsExpanded = true };
        var leaf = new TreeNode("Leaf", "leaf");
        branch.AddNode(leaf);
        root.AddNode(branch);
        using var fixture = new TreeHarness(root);
        fixture.Tree.SelectedNode = leaf;
        fixture.Focus(leaf);
        Assert.That(fixture.Coordinator.TryGetDisplayPlacement(fixture.Tree.Caption(leaf)!, out _, out _, requireEnabled: false), Is.True);

        branch.IsExpanded = false;
        fixture.Coordinator.Update(Viewport);

        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(branch));
        Assert.That(fixture.Coordinator.TryGetDisplayPlacement(fixture.Tree.Caption(leaf)!, out _, out _, requireEnabled: false), Is.False);
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Tree.Caption(branch)));
    }

    [Test]
    public void ListViewCheckboxClickTogglesAndSelectsItsRow()
    {
        using var fixture = new ListViewHarness();
        fixture.View.CheckBoxes = true;
        fixture.View.SelectedItem = fixture.Alpha;
        var checkedEvents = new List<ListViewItemCheckedChangedEventArgs>();
        fixture.View.ItemCheckedChanged += (_, args) => checkedEvents.Add(args);
        const double markerX = 12;
        const double markerY = 66;

        Assert.That(fixture.Coordinator.PointerPressed(markerX, markerY), Is.True);
        fixture.Coordinator.PointerReleased(markerX, markerY);

        Assert.That(fixture.Beta.IsChecked, Is.True);
        Assert.That(fixture.View.SelectedItem, Is.SameAs(fixture.Beta));
        Assert.That(fixture.View.SelectedItems, Is.EqualTo(new[] { fixture.Beta }));
        Assert.That(checkedEvents.Select(args => (args.Item, args.OldValue, args.NewValue)),
            Is.EqualTo(new[] { (fixture.Beta, false, true) }));
    }

    [Test]
    public void ListViewDetachingDuringColumnResizeRestoresSnapshotAndRetiresCapture()
    {
        using var fixture = new ListViewHarness();
        ListViewColumnWidths before = fixture.View.ColumnWidths;
        (double x, double y) = fixture.FirstColumnDivider();
        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);
        fixture.Coordinator.PointerMoved(x + 30, y);
        Assert.That(fixture.View.ColumnWidths.Widths[0], Is.EqualTo(150));

        fixture.Root.Remove(fixture.View);
        fixture.Coordinator.PointerReleased(x + 30, y);

        Assert.That(fixture.View.ColumnWidths, Is.SameAs(before));
        Assert.That(fixture.View.ColumnWidths.Widths, Is.EqualTo(new[] { 120d, 100d }));
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void TreeViewCheckboxesToggleIndependentlyThroughTheirActualMarkers()
    {
        var root = new TreeNode("Root", "root") { IsExpanded = true };
        var child = new TreeNode("Child", "child");
        root.AddNode(child);
        using var fixture = new TreeHarness(root);
        fixture.Tree.CheckBoxes = true;
        fixture.Coordinator.Update(Viewport);
        var changes = new List<TreeViewNodeCheckedChangedEventArgs>();
        fixture.Tree.NodeCheckedChanged += (_, args) => changes.Add(args);

        (double childX, double childY) = fixture.MarkerPoint(child);
        Assert.That(fixture.Coordinator.PointerPressed(childX, childY), Is.True);
        fixture.Coordinator.PointerReleased(childX, childY);
        (double rootX, double rootY) = fixture.MarkerPoint(root);
        Assert.That(fixture.Coordinator.PointerPressed(rootX, rootY), Is.True);
        fixture.Coordinator.PointerReleased(rootX, rootY);

        Assert.That(child.IsChecked, Is.True);
        Assert.That(root.IsChecked, Is.True);
        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(root));
        Assert.That(changes.Select(args => (args.Node, args.OldValue, args.NewValue)),
            Is.EqualTo(new[] { (child, false, true), (root, false, true) }));
    }
}
