using System.Collections.ObjectModel;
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
    public void TreeTypeAheadKeepsPrefixAcrossUnrelatedExpansionAndSkipsCollapsedMatches()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var tree = new TreeView();
        var start = new TreeNode("Start");
        var amber = new TreeNode("Amber");
        var alpineBranch = new TreeNode("Expanded branch") { IsExpanded = true };
        var alpine = new TreeNode("Alpine");
        alpineBranch.AddNode(alpine);
        var unrelatedBranch = new TreeNode("Other branch") { IsExpanded = false };
        unrelatedBranch.AddNode(new TreeNode("Lima"));
        foreach (TreeNode node in new[] { start, amber, alpineBranch, unrelatedBranch }) tree.AddNode(node);
        for (int index = 0; index < 12; index++) tree.AddNode(new TreeNode($"Bravo {index}"));
        var distant = new TreeNode("Yarrow");
        tree.AddNode(distant);
        root.AddChild(tree);
        using var coordinator = CreateCoordinator(root, 220, 180);
        tree.SelectedNode = start;
        coordinator.SetKeyboardFocus(true);
        Assert.That(tree.TryGetAccessibilityCaption(start, out Button startCaption), Is.True);
        Assert.That(coordinator.SetKeyboardTarget(startCaption), Is.True);

        coordinator.TypeAheadText("A");
        Assert.That(tree.SelectedNode, Is.SameAs(amber));

        unrelatedBranch.IsExpanded = true;
        coordinator.TypeAheadText("l");

        Assert.That(tree.SelectedNode, Is.SameAs(alpine));

        coordinator.TypeAheadText(" ");
        tree.SelectedNode = start;
        Assert.That(coordinator.SetKeyboardTarget(startCaption), Is.True);
        coordinator.TypeAheadText("A");
        Assert.That(tree.SelectedNode, Is.SameAs(amber));
        unrelatedBranch.IsExpanded = false;
        alpineBranch.IsExpanded = false;
        double offsetBeforeMiss = tree.ScrollViewport.ScrollOffsetY;

        coordinator.TypeAheadText("l");

        Assert.That(tree.SelectedNode, Is.SameAs(amber));
        Assert.That(alpineBranch.IsExpanded, Is.False);
        Assert.That(tree.ScrollViewport.ScrollOffsetY, Is.EqualTo(offsetBeforeMiss));

        coordinator.TypeAheadText(" ");
        tree.SelectedNode = start;
        Assert.That(coordinator.SetKeyboardTarget(startCaption), Is.True);
        coordinator.TypeAheadText("y");
        coordinator.Update(new LogicalBounds(0, 0, 220, 180));

        Assert.That(tree.SelectedNode, Is.SameAs(distant));
        Assert.That(tree.ScrollViewport.ScrollOffsetY, Is.GreaterThan(0));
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
    public void ListBoxTypeAheadKeepsPrefixThroughUnrelatedEligibilityChangesAndResetsAfterFocusLeaves()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var list = new ListBox();
        var amber = new ListItem("Amber");
        var alpine = new ListItem("Alpine");
        var lima = new ListItem("Lima");
        var zulu = new ListItem("Zulu");
        foreach (ListItem item in new[] { amber, alpine, lima, zulu }) list.AddItem(item);
        var outside = new Button();
        root.AddChild(list);
        root.AddChild(outside);
        using var coordinator = CreateCoordinator(root, 220, 180);
        list.SelectedItem = zulu;
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(list.Row(zulu)!), Is.True);

        coordinator.TypeAheadText("a");
        Assert.That(list.SelectedItem, Is.SameAs(amber));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(list.Row(amber)));
        list.Row(zulu)!.IsEnabled = false;
        coordinator.TypeAheadText("l");
        Assert.That(list.SelectedItem, Is.SameAs(alpine));

        Assert.That(coordinator.SetKeyboardTarget(outside), Is.True);
        Assert.That(coordinator.SetKeyboardTarget(list.Row(alpine)!), Is.True);
        coordinator.TypeAheadText("l");

        Assert.That(list.SelectedItem, Is.SameAs(lima));
    }

    [Test]
    public void ListBoxTypeAheadIgnoresAHiddenTabPageAndWorksAfterReturning()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var list = new ListBox();
        var amber = new ListItem("Amber");
        var zulu = new ListItem("Zulu");
        list.AddItem(amber);
        list.AddItem(zulu);
        var listPage = new UiElement();
        listPage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        listPage.AddChild(list);
        var otherPage = new UiElement();
        otherPage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var tabs = new TabView([("List", listPage), ("Other", otherPage)]);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        using var coordinator = CreateCoordinator(root, 220, 180);

        list.SelectedItem = zulu;
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(list.Row(zulu)!), Is.True);

        tabs.SelectedIndex = 1;
        coordinator.Update(new LogicalBounds(0, 0, 220, 180));
        coordinator.TypeAheadText("A");

        Assert.That(list.SelectedItem, Is.SameAs(zulu));

        tabs.SelectedIndex = 0;
        coordinator.Update(new LogicalBounds(0, 0, 220, 180));
        Assert.That(coordinator.SetKeyboardTarget(list.Row(zulu)!), Is.True);
        coordinator.TypeAheadText("A");

        Assert.That(list.SelectedItem, Is.SameAs(amber));
    }

    [Test]
    public void ListBoxTypeAheadResetsOnlyWhenSnapshotReplacesEveryItem()
    {
        ListItem amber = new("Amber");
        ListItem alpine = new("Alpine");
        ListItem lima = new("Lima");
        ListItem zulu = new("Zulu");
        var source = new ObservableCollection<ListItem>([amber, alpine, lima, zulu]);
        var boundList = new ListBox();
        using IDisposable binding = UiBinding.BindItems(boundList, source, item => item);
        var boundRoot = new UiRoot();
        boundRoot.SetThemeStyleSheets([]);
        boundRoot.AddChild(boundList);
        using (var coordinator = CreateCoordinator(boundRoot, 220, 180))
        {
            boundList.SelectedItem = zulu;
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.SetKeyboardTarget(boundList.Row(zulu)!), Is.True);
            coordinator.TypeAheadText("A");
            Assert.That(boundList.SelectedItem, Is.SameAs(amber));
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(boundList.Row(amber)));

            source[1] = new ListItem("Alpine");
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(boundList.Row(amber)));
            coordinator.TypeAheadText("L");

            Assert.That(boundList.SelectedItem?.Text, Is.EqualTo("Alpine"));
        }

        var replacementRoot = new UiRoot();
        replacementRoot.SetThemeStyleSheets([]);
        var replacementList = new ListBox();
        ListItem[] initial = [new("Amber"), new("Alpine"), new("Lima"), new("Zulu")];
        Assert.That(replacementList.ApplyUnboundItemsSnapshot(initial, () => true, DecorationsFor(initial), static () => { }), Is.True);
        replacementRoot.AddChild(replacementList);
        using var replacementCoordinator = CreateCoordinator(replacementRoot, 220, 180);
        replacementList.SelectedItem = initial[3];
        replacementCoordinator.SetKeyboardFocus(true);
        Assert.That(replacementCoordinator.SetKeyboardTarget(replacementList.Row(initial[3])!), Is.True);
        replacementCoordinator.TypeAheadText("A");
        Assert.That(replacementList.SelectedItem, Is.SameAs(initial[0]));
        Assert.That(replacementCoordinator.CaptureKeyboardFocus().Control, Is.SameAs(replacementList.Row(initial[0])));

        ListItem[] replacement = [new("Amber"), new("Alpine"), new("Lima"), new("Zulu")];
        Assert.That(replacementList.ApplyUnboundItemsSnapshot(replacement, () => true, DecorationsFor(replacement), static () => { }), Is.True);
        Assert.That(replacementList.SelectedItem, Is.Null);
        Assert.That(replacementCoordinator.CaptureKeyboardFocus().Control, Is.SameAs(replacementList.Row(replacement[0])));
        replacementCoordinator.TypeAheadText("L");

        Assert.That(replacementList.SelectedItem, Is.SameAs(replacement[2]));
    }

    [Test]
    public void ListBoxFocusesAnUnchangedSelectionAfterChangingItsAnchor()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var list = new ListBox { SelectionMode = ListBoxSelectionMode.Extended };
        var anchor = new ListItem("Anchor");
        var selected = new ListItem("Selected");
        list.AddItem(anchor);
        list.AddItem(selected);
        var outside = new Button("Outside");
        root.AddChild(list);
        root.AddChild(outside);
        using var coordinator = CreateCoordinator(root, 220, 180);
        list.SelectedItem = selected;
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(outside), Is.True);

        list.FocusAndSelect(anchor, shift: false, control: true);
        list.FocusAndSelect(anchor, shift: false, control: true);
        Assert.That(list.SelectedItem, Is.SameAs(selected));
        Assert.That(list.SelectionAnchor, Is.SameAs(anchor));
        Assert.That(coordinator.SetKeyboardTarget(list.Row(anchor)!), Is.True);

        list.FocusAndSelect(selected, shift: false, control: false);

        Assert.That(list.SelectedItem, Is.SameAs(selected));
        Assert.That(list.SelectionAnchor, Is.SameAs(selected));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(list.Row(selected)));
    }

    [Test]
    public void ListBoxTypeAheadUsesTheNewOwnerForTheNextKeyAfterScrollMovesFocus()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var firstList = new ListBox();
        var firstItem = new ListItem("First");
        firstList.AddItem(firstItem);
        var secondList = new ListBox();
        var amber = new ListItem("Amber");
        var lima = new ListItem("Lima");
        var zulu = new ListItem("Zulu");
        foreach (ListItem item in new[] { amber, lima, zulu }) secondList.AddItem(item);
        var refreshViewport = new ScrollViewport();
        refreshViewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        refreshViewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        refreshViewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var refreshContent = new UiElement();
        refreshContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var spacer = new UiElement();
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(200));
        refreshContent.AddChild(spacer);
        refreshViewport.AddChild(refreshContent);
        root.AddChild(firstList);
        root.AddChild(secondList);
        root.AddChild(refreshViewport);
        using var coordinator = CreateCoordinator(root, 220, 180);
        secondList.SelectedItem = zulu;
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(firstList.Row(firstItem)!), Is.True);
        Assert.That(refreshViewport.MaximumScrollOffsetY, Is.GreaterThan(0));
        Assert.That(refreshViewport.Offset, Is.Zero);

        bool focusRequestAccepted = false;
        refreshViewport.ScrollChanged += (_, _) =>
            focusRequestAccepted = coordinator.TryRequestFocus(secondList.Row(zulu)!, static () => true);

        refreshViewport.ScrollTo(12);
        coordinator.TypeAheadText("a");

        Assert.That(focusRequestAccepted, Is.True);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(secondList.Row(zulu)));
        Assert.That(secondList.SelectedItem, Is.SameAs(zulu));

        coordinator.TypeAheadText("l");

        Assert.That(secondList.SelectedItem, Is.SameAs(lima));
    }

    [Test]
    public void ListBoxTypeAheadKeepsASelectionChangedCallbackChoice()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var list = new ListBox();
        ListItem amber = new("Amber");
        ListItem alpine = new("Alpine");
        ListItem lima = new("Lima");
        ListItem zulu = new("Zulu");
        foreach (ListItem item in new[] { amber, alpine, lima, zulu }) list.AddItem(item);
        root.AddChild(list);
        using var coordinator = CreateCoordinator(root, 220, 180);
        list.SelectedItem = zulu;
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(list.Row(zulu)!), Is.True);
        IReadOnlyList<ListItem>? originalOld = null;
        IReadOnlyList<ListItem>? originalNew = null;
        list.SelectionChanged += (_, args) =>
        {
            if (args.NewItems.Count != 1 || !ReferenceEquals(args.NewItems[0], amber)) return;
            originalOld = args.OldItems;
            originalNew = args.NewItems;
            list.SelectedItem = lima;
        };

        coordinator.TypeAheadText("A");

        Assert.That(list.SelectedItem, Is.SameAs(lima));
        Assert.That(originalOld, Is.EqualTo(new[] { zulu }));
        Assert.That(originalNew, Is.EqualTo(new[] { amber }));
    }

    [Test]
    public void ListViewTypeAheadKeepsPrefixThroughSecondaryCellEdits()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var view = new ListView([new ListViewColumn("Name", 120), new ListViewColumn("Price", 80)]);
        var amber = new ListViewItem(["Amber", "10"]);
        var alpine = new ListViewItem(["Alpine", "11"]);
        var lima = new ListViewItem(["Lima", "12"]);
        var zulu = new ListViewItem(["Zulu", "13"]);
        foreach (ListViewItem item in new[] { amber, alpine, lima, zulu }) view.AddItem(item);
        view.SelectedItem = zulu;
        root.AddChild(view);
        using var coordinator = CreateCoordinator(root, 220, 180);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(view.Row(zulu)!), Is.True);

        coordinator.TypeAheadText("a");
        zulu.SetCellText(1, "14");
        coordinator.TypeAheadText("l");

        Assert.That(view.SelectedItem, Is.SameAs(alpine));
    }

    [Test]
    public void ListViewTypeAheadMissesAnIneligibleContinuationWithoutRestartingThePrefix()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var view = new ListView([new ListViewColumn("Name", 120)]);
        var amber = new ListViewItem(["Amber"]);
        var alpine = new ListViewItem(["Alpine"]);
        var lima = new ListViewItem(["Lima"]);
        var zulu = new ListViewItem(["Zulu"]);
        foreach (ListViewItem item in new[] { amber, alpine, lima, zulu }) view.AddItem(item);
        view.SelectedItem = zulu;
        root.AddChild(view);
        using var coordinator = CreateCoordinator(root, 220, 180);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(view.Row(zulu)!), Is.True);

        coordinator.TypeAheadText("a");
        Assert.That(view.SelectedItem, Is.SameAs(amber));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(view.Row(amber)));
        view.Row(alpine)!.IsEnabled = false;
        coordinator.TypeAheadText("l");

        Assert.That(view.SelectedItem, Is.SameAs(amber));
        Assert.That(view.SelectedItem, Is.Not.SameAs(lima));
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
        ListViewItem nearest = items.Skip(1)
            .OrderBy(item => Math.Abs(root.TryGetLayoutBounds(view.Row(item)!, out LayoutBox row)
                ? row.BorderBox.Y + row.BorderBox.Height / 2 - targetCentre : double.PositiveInfinity))
            .First();
        view.Row(nearest)!.IsEnabled = false;
        ListViewItem expected = items.Skip(1).Where(item => !ReferenceEquals(item, nearest))
            .OrderBy(item => Math.Abs(root.TryGetLayoutBounds(view.Row(item)!, out LayoutBox row)
                ? row.BorderBox.Y + row.BorderBox.Height / 2 - targetCentre : double.PositiveInfinity))
            .First();

        Assert.That(coordinator.PageNavigationKey(forward: true, shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(view.SelectedItem, Is.SameAs(expected));
        Assert.That(view.SelectedItem, Is.Not.SameAs(items[0]));
        Assert.That(view.SelectedItem, Is.Not.SameAs(nearest));
    }

    [Test]
    public void ListBoxPageNavigationSkipsDisabledNearestRow()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var list = new ListBox();
        var items = Enumerable.Range(0, 12).Select(index => new ListItem($"Row {index}")).ToArray();
        foreach (ListItem item in items) list.AddItem(item);
        root.AddChild(list);
        using var coordinator = CreateCoordinator(root, 180, 180);
        for (int index = 0; index < items.Length; index++)
            list.Row(items[index])!.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(index % 2 == 0 ? 24 : 36));
        coordinator.Update(new LogicalBounds(0, 0, 180, 180));
        list.SelectedItem = items[0];
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(list.Row(items[0])!), Is.True);
        Assert.That(root.TryGetLayoutBounds((UiElement)list.Children[0], out LayoutBox viewport), Is.True);
        Assert.That(root.TryGetLayoutBounds(list.Row(items[0])!, out LayoutBox firstRow), Is.True);
        double targetCentre = firstRow.BorderBox.Y + firstRow.BorderBox.Height / 2 + viewport.ContentBox.Height;
        ListItem nearest = items.Skip(1)
            .OrderBy(item => Math.Abs(root.TryGetLayoutBounds(list.Row(item)!, out LayoutBox row)
                ? row.BorderBox.Y + row.BorderBox.Height / 2 - targetCentre : double.PositiveInfinity))
            .First();
        list.Row(nearest)!.IsEnabled = false;
        ListItem expected = items.Skip(1).Where(item => !ReferenceEquals(item, nearest))
            .OrderBy(item => Math.Abs(root.TryGetLayoutBounds(list.Row(item)!, out LayoutBox row)
                ? row.BorderBox.Y + row.BorderBox.Height / 2 - targetCentre : double.PositiveInfinity))
            .First();

        Assert.That(coordinator.PageNavigationKey(forward: true, shift: false, control: false, alt: false, super: false), Is.True);
        Assert.That(list.SelectedItem, Is.SameAs(expected));
        Assert.That(list.SelectedItem, Is.Not.SameAs(nearest));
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

    private static Dictionary<ListItem, ListBoxRowDecorationKind> DecorationsFor(IEnumerable<ListItem> items)
    {
        var decorations = new Dictionary<ListItem, ListBoxRowDecorationKind>(ReferenceEqualityComparer.Instance);
        foreach (ListItem item in items) decorations.Add(item, ListBoxRowDecorationKind.File);
        return decorations;
    }

}
