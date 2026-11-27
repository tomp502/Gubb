using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CollectionTypeAheadPageNavigationCoverageTests
{
    [Test]
    public void TreeTypeAheadSkipsDisabledHiddenAndCollapsedCaptionsAndWrapsCaseInsensitively()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var tree = new TreeView();
        var azure = new TreeNode("Azure");
        var disabled = new TreeNode("A disabled");
        var hidden = new TreeNode("A hidden");
        var collapsed = new TreeNode("Closed") { IsExpanded = false };
        collapsed.AddNode(new TreeNode("A child"));
        var amber = new TreeNode("Amber");
        var zulu = new TreeNode("Zulu");
        foreach (TreeNode node in new[] { azure, disabled, hidden, collapsed, amber, zulu }) tree.AddNode(node);
        root.Add(tree);
        using var coordinator = CreateCoordinator(root, 220, 180);
        Assert.That(tree.TryGetAccessibilityCaption(disabled, out Button disabledCaption), Is.True);
        disabledCaption.IsEnabled = false;
        Assert.That(tree.TryGetAccessibilityCaption(hidden, out Button hiddenCaption), Is.True);
        hiddenCaption.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        Assert.That(tree.TryGetAccessibilityCaption(zulu, out Button zuluCaption), Is.True);
        tree.SelectedNode = zulu;
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(zuluCaption), Is.True);

        coordinator.TypeAheadText("a");
        Assert.That(tree.SelectedNode, Is.SameAs(azure));
        coordinator.TypeAheadText("A");
        Assert.That(tree.SelectedNode, Is.SameAs(amber));
        coordinator.TypeAheadText("a");
        Assert.That(tree.SelectedNode, Is.SameAs(azure));
    }

    [Test]
    public void ListViewTypeAheadWrapsAcrossRowsAndMatchesCaseWithoutWaiting()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var view = new ListView([new ListViewColumn("Name", 120)]);
        var alpha = new ListViewItem(["Alpha"]);
        var alpine = new ListViewItem(["Alpine"]);
        var beta = new ListViewItem(["Beta"]);
        view.AddItem(alpha); view.AddItem(alpine); view.AddItem(beta); view.SelectedItem = beta;
        root.Add(view);
        using var coordinator = CreateCoordinator(root, 180, 180);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(view.Row(beta)!), Is.True);

        coordinator.TypeAheadText("a");
        Assert.That(view.SelectedItem, Is.SameAs(alpha));
        coordinator.TypeAheadText("A");
        Assert.That(view.SelectedItem, Is.SameAs(alpine));
        coordinator.TypeAheadText(" ");
        coordinator.TypeAheadText("b");
        Assert.That(view.SelectedItem, Is.SameAs(beta));
    }

    [Test]
    public void ListViewPageNavigationUsesViewportDistanceAndUnequalRowCentres()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var view = new ListView([new ListViewColumn("Name", 120)]);
        var items = Enumerable.Range(0, 12).Select(index => new ListViewItem([$"Row {index}"])).ToArray();
        foreach (ListViewItem item in items) view.AddItem(item);
        root.Add(view);
        using var coordinator = CreateCoordinator(root, 180, 180);
        for (int index = 0; index < items.Length; index++)
            view.Row(items[index])!.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(index % 2 == 0 ? 24 : 36));
        coordinator.Update(new LogicalBounds(0, 0, 180, 180));
        view.SelectedItem = items[0];
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(view.Row(items[0])!), Is.True);
        Assert.That(root.TryGetLayout((UiElement)view.Children[0], out LayoutBox viewport), Is.True);
        Assert.That(root.TryGetLayout(view.Row(items[0])!, out LayoutBox firstRow), Is.True);
        double targetCentre = firstRow.BorderBox.Y + firstRow.BorderBox.Height / 2 + viewport.ContentBox.Height;
        ListViewItem expected = items.Skip(1)
            .OrderBy(item => Math.Abs(root.TryGetLayout(view.Row(item)!, out LayoutBox row)
                ? row.BorderBox.Y + row.BorderBox.Height / 2 - targetCentre : double.PositiveInfinity))
            .First();

        Assert.That(coordinator.PageNavigationKey(forward: true, shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(view.SelectedItem, Is.SameAs(expected));
        Assert.That(view.SelectedItem, Is.Not.SameAs(items[0]));
    }

    [Test]
    public void TreePageNavigationUsesViewportDistanceAndUnequalCaptionCentres()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var tree = new TreeView();
        var nodes = Enumerable.Range(0, 12).Select(index => new TreeNode($"Node {index}")).ToArray();
        foreach (TreeNode node in nodes) tree.AddNode(node);
        root.Add(tree);
        using var coordinator = CreateCoordinator(root, 220, 180);
        for (int index = 0; index < nodes.Length; index++)
        {
            Assert.That(tree.TryGetAccessibilityCaption(nodes[index], out Button caption), Is.True);
            caption.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(index % 2 == 0 ? 22 : 34));
        }
        coordinator.Update(new LogicalBounds(0, 0, 220, 180));
        tree.SelectedNode = nodes[0];
        coordinator.SetKeyboardFocus(true);
        Assert.That(tree.TryGetAccessibilityCaption(nodes[0], out Button firstCaption), Is.True);
        Assert.That(coordinator.SetKeyboardTarget(firstCaption), Is.True);
        Assert.That(root.TryGetLayout((UiElement)tree.Children[0], out LayoutBox viewport), Is.True);
        Assert.That(root.TryGetLayout(firstCaption, out LayoutBox firstRow), Is.True);
        double targetCentre = firstRow.BorderBox.Y + firstRow.BorderBox.Height / 2 + viewport.ContentBox.Height;
        TreeNode expected = nodes.Skip(1)
            .OrderBy(node => Math.Abs(tree.TryGetAccessibilityCaption(node, out Button caption) && root.TryGetLayout(caption, out LayoutBox row)
                ? row.BorderBox.Y + row.BorderBox.Height / 2 - targetCentre : double.PositiveInfinity))
            .First();

        Assert.That(coordinator.PageNavigationKey(forward: true, shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(tree.SelectedNode, Is.SameAs(expected));
        Assert.That(tree.SelectedNode, Is.Not.SameAs(nodes[0]));
    }

    [Test]
    public void TreePageNavigationRejectsStaleExpectedSelectionWithoutReplacingIt()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var tree = new TreeView();
        var first = new TreeNode("First"); var second = new TreeNode("Second");
        tree.AddNode(first); tree.AddNode(second); root.Add(tree);
        using var coordinator = CreateCoordinator(root, 220, 180);
        tree.SelectedNode = first;
        coordinator.SetKeyboardFocus(true);
        Assert.That(tree.TryGetAccessibilityCaption(first, out Button caption), Is.True);
        Assert.That(coordinator.SetKeyboardTarget(caption), Is.True);

        tree.SelectedNode = second;
        Assert.That(coordinator.PageNavigationKey(forward: true, shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(tree.SelectedNode, Is.SameAs(second));
    }

    private static ControlCoordinator CreateCoordinator(UiRoot root, double width, double height)
    {
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity) => new TextContentMetrics(text.Length * 7, 7, 14);
        var coordinator = new ControlCoordinator(root, () => { }, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, width, height));
        return coordinator;
    }
}
