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
        root.AddChild(tree);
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
        root.AddChild(view);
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
    public void ListViewTypeAheadUsesCurrentMembershipAfterTheViewIsReparented()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var view = new ListView([new ListViewColumn("Name", 120)]);
        var alpha = new ListViewItem(["Alpha"]);
        var beta = new ListViewItem(["Beta"]);
        view.AddItem(alpha); view.AddItem(beta);
        root.AddChild(view);
        using var coordinator = CreateCoordinator(root, 180, 180);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(view.Row(alpha)!), Is.True);

        Assert.That(root.RemoveChild(view), Is.True);
        var host = new UiElement();
        host.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        host.AddChild(view);
        root.AddChild(host);
        coordinator.Update(new LogicalBounds(0, 0, 180, 180));

        Assert.That(coordinator.SetKeyboardTarget(view.Row(alpha)!), Is.True);
        coordinator.TypeAheadText("b");

        Assert.That(view.SelectedItem, Is.SameAs(beta));
        Assert.That(view.Row(alpha)!.IsTabStop, Is.False);
        Assert.That(view.Row(beta)!.IsTabStop, Is.True);
    }

    [Test]
    public void ListViewTypeAheadWaitsForRejectedLayoutToRecoverBeforeUsingCurrentMembership()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var view = new ListView([new ListViewColumn("Name", 120)]);
        var alpha = new ListViewItem(["Alpha"]);
        var beta = new ListViewItem(["Beta"]);
        view.AddItem(alpha); view.AddItem(beta); view.SelectedItem = alpha;
        root.AddChild(view);
        using var coordinator = CreateCoordinator(root, 180, 180);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(view.Row(alpha)!), Is.True);
        Assert.That(root.TryGetLayoutBounds(view, out LayoutBox prior), Is.True);

        var invalidPane = new UiElement();
        invalidPane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        invalidPane.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        invalidPane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        for (int index = 0; index < 2; index++)
        {
            var child = new UiElement();
            child.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            invalidPane.AddChild(child);
        }
        root.AddChild(invalidPane);
        LayoutValidationException layoutError = Assert.Throws<LayoutValidationException>(
            () => coordinator.Update(new LogicalBounds(0, 0, 180, 180)))!;
        Assert.That(layoutError.Message, Does.Contain("one ordinary block content element"));
        Assert.That(root.TryGetLayoutBounds(view, out LayoutBox retained), Is.True);
        Assert.That(retained.BorderBox, Is.EqualTo(prior.BorderBox));

        LayoutValidationException inputError = Assert.Throws<LayoutValidationException>(() => coordinator.TypeAheadText("b"))!;
        Assert.That(inputError.Message, Does.Contain("one ordinary block content element"));
        Assert.That(view.SelectedItem, Is.SameAs(alpha));

        invalidPane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Visible);
        coordinator.Update(new LogicalBounds(0, 0, 180, 180));
        Assert.That(root.TryGetLayoutBounds(view, out LayoutBox recovered), Is.True);
        Assert.That(recovered.BorderBox, Is.EqualTo(prior.BorderBox));
        Assert.That(coordinator.SetKeyboardTarget(view.Row(alpha)!), Is.True);
        coordinator.TypeAheadText("b");

        Assert.That(view.SelectedItem, Is.SameAs(beta));
        Assert.That(view.Row(alpha)!.IsTabStop, Is.False);
        Assert.That(view.Row(beta)!.IsTabStop, Is.True);
    }

    [Test]
    public void ListViewPageNavigationUsesViewportDistanceAndUnequalRowCentres()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var view = new ListView([new ListViewColumn("Name", 120)]);
        var items = Enumerable.Range(0, 12).Select(index => new ListViewItem([$"Row {index}"])).ToArray();
        foreach (ListViewItem item in items) view.AddItem(item);
        root.AddChild(view);
        using var coordinator = CreateCoordinator(root, 180, 180);
        for (int index = 0; index < items.Length; index++)
            view.Row(items[index])!.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(index % 2 == 0 ? 24 : 36));
        coordinator.Update(new LogicalBounds(0, 0, 180, 180));
        view.SelectedItem = items[0];
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(view.Row(items[0])!), Is.True);
        Assert.That(root.TryGetLayoutBounds((UiElement)view.Children[0], out LayoutBox viewport), Is.True);
        Assert.That(root.TryGetLayoutBounds(view.Row(items[0])!, out LayoutBox firstRow), Is.True);
        double targetCentre = firstRow.BorderBox.Y + firstRow.BorderBox.Height / 2 + viewport.ContentBox.Height;
        ListViewItem expected = items.Skip(1)
            .OrderBy(item => Math.Abs(root.TryGetLayoutBounds(view.Row(item)!, out LayoutBox row)
                ? row.BorderBox.Y + row.BorderBox.Height / 2 - targetCentre : double.PositiveInfinity))
            .First();

        Assert.That(coordinator.PageNavigationKey(forward: true, shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(view.SelectedItem, Is.SameAs(expected));
        Assert.That(view.SelectedItem, Is.Not.SameAs(items[0]));
    }

    [Test]
    public void ListBoxCtrlShiftPageNavigationUnionsTheAnchorRangeWithDisjointSelection()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var list = new ListBox { SelectionMode = ListBoxSelectionMode.Extended };
        var items = Enumerable.Range(0, 12).Select(index => new ListItem($"Row {index}")).ToArray();
        foreach (ListItem item in items) list.AddItem(item);
        root.AddChild(list);
        using var coordinator = CreateCoordinator(root, 180, 180);
        for (int index = 0; index < items.Length; index++)
            list.Row(items[index])!.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(index % 2 == 0 ? 24 : 36));
        coordinator.Update(new LogicalBounds(0, 0, 180, 180));
        list.SetSelectedItems([items[0], items[^1]]);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(list.Row(items[0])!), Is.True);
        Assert.That(root.TryGetLayoutBounds((UiElement)list.Children[0], out LayoutBox viewport), Is.True);
        Assert.That(root.TryGetLayoutBounds(list.Row(items[0])!, out LayoutBox firstRow), Is.True);
        double targetCentre = firstRow.BorderBox.Y + firstRow.BorderBox.Height / 2 + viewport.ContentBox.Height;
        ListItem expected = items.Skip(1)
            .OrderBy(item => Math.Abs(root.TryGetLayoutBounds(list.Row(item)!, out LayoutBox row)
                ? row.BorderBox.Y + row.BorderBox.Height / 2 - targetCentre : double.PositiveInfinity))
            .First();
        int expectedIndex = Array.IndexOf(items, expected);
        Assert.That(expectedIndex, Is.GreaterThan(0));
        Assert.That(list.SelectedItems, Is.EqualTo(new[] { items[0], items[^1] }));

        Assert.That(coordinator.PageNavigationKey(forward: true, shift: true, control: true, alt: false, super: false), Is.True);

        Assert.That(list.SelectedItems, Is.EqualTo(items.Take(expectedIndex + 1).Append(items[^1])));
        Assert.That(list.SelectedItem, Is.SameAs(items[0]));
    }

    [Test]
    public void TreePageNavigationUsesViewportDistanceAndUnequalCaptionCentres()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var tree = new TreeView();
        var nodes = Enumerable.Range(0, 12).Select(index => new TreeNode($"Node {index}")).ToArray();
        foreach (TreeNode node in nodes) tree.AddNode(node);
        root.AddChild(tree);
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
        Assert.That(root.TryGetLayoutBounds((UiElement)tree.Children[0], out LayoutBox viewport), Is.True);
        Assert.That(root.TryGetLayoutBounds(firstCaption, out LayoutBox firstRow), Is.True);
        double targetCentre = firstRow.BorderBox.Y + firstRow.BorderBox.Height / 2 + viewport.ContentBox.Height;
        TreeNode expected = nodes.Skip(1)
            .OrderBy(node => Math.Abs(tree.TryGetAccessibilityCaption(node, out Button caption) && root.TryGetLayoutBounds(caption, out LayoutBox row)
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
        tree.AddNode(first); tree.AddNode(second); root.AddChild(tree);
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
        TextContentMeasurer measure = (text, family, size, wrap, weight, identity, _, _) => new TextContentMetrics(text.Length * 7, 7, 14);
        var coordinator = new ControlCoordinator(root, () => { }, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, width, height));
        return coordinator;
    }
}
