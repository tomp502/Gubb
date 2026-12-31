using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CollectionInputTests
{
    private static readonly LogicalBounds Viewport = new(0, 0, 400, 300);

    private sealed class ExactWheelOwner : UiElement
    {
        internal UiElement? ClaimedHit { get; set; }

        protected internal override bool OwnsPointerWheelPart(UiElement hit) => ReferenceEquals(hit, ClaimedHit);
    }

    private static TextContentMetrics MeasureText(string text, string? family, double size, bool wrap,
        FontWeight weight = default, object? identity = null, bool includeBaseline = false, TextSpacing spacing = default) =>
        new(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.25);

    private static void SetCollectionTransform(UiElement element, double scale, double translationX)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(84));
        element.LocalStyle.Set(LayoutProperties.MarginLeft, 140d);
        element.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Scale(scale),
            TransformOperation.Translate(TransformLength.Pixels(translationX), TransformLength.Pixels(0))));
    }

    private static (double X, double Y) DisplayCollectionPoint(ControlCoordinator coordinator, Control row,
        double sourceOffsetX)
    {
        LogicalBounds content = coordinator.GetContentBounds(row);
        DisplayTransform transform = coordinator.GetDisplayTransform(row);
        return transform.Map(content.X + sourceOffsetX, content.Y + content.Height / 2);
    }

    private static (double X, double Y) DisplayCentre(ControlCoordinator coordinator, Control element)
    {
        Assert.That(coordinator.TryGetDisplayPlacement(element, out LogicalBounds display, out LogicalBounds clip), Is.True);
        double left = Math.Max(display.X, clip.X);
        double top = Math.Max(display.Y, clip.Y);
        double right = Math.Min(display.Right, clip.Right);
        double bottom = Math.Min(display.Bottom, clip.Bottom);
        Assert.That(right, Is.GreaterThan(left));
        Assert.That(bottom, Is.GreaterThan(top));
        double x = left + (right - left) / 2;
        double y = top + (bottom - top) / 2;
        return (x, y);
    }

    private static (double X, double Y) PointerInContent(UiRoot root, UiElement owner, double hostX, double hostY)
    {
        Assert.That(root.TryGetLayoutBounds(owner, out LayoutBox ownerBox), Is.True);
        return (hostX - ownerBox.ContentBox.X, hostY - ownerBox.ContentBox.Y);
    }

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
            Root.AddChild(View);
            _placements =
            [
                new(View.Header, new(0, 0, 220, 28)),
                new(View.Row(Alpha)!, new(0, 28, 220, 28)),
                new(View.Row(Beta)!, new(0, 56, 220, 28)),
                new(View.HorizontalScrollBar, new(0, 286, 220, 14))
            ];
            Coordinator = new(_placements, null, () => { }, root: Root);
            Coordinator.Update(Viewport, _ => CurrentRootPlacements());
        }

        private IReadOnlyList<ControlPlacement> CurrentRootPlacements() => _placements
            .Where(placement => IsInRoot(placement.Control))
            .ToArray();

        private bool IsInRoot(UiNode node)
        {
            for (UiNode? current = node; current is not null; current = current.Parent)
                if (ReferenceEquals(current, Root)) return true;
            return false;
        }

        internal void Update() => Coordinator.Update(Viewport, _ => CurrentRootPlacements());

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

    private sealed class LabelEditLayoutFailureProbe(TextBox editor, LayoutLength initialEditorWidth,
        Exception failure) : UiElement
    {
        internal bool Armed { get; set; }
        internal bool SawChangedEditorWidth { get; private set; }

        internal override object? PrepareLayoutCandidateAdjustment(BlockLayoutResult? previous,
            BlockLayoutResult candidate, Control? focusedControl, UiElement? physicalOwner, object? physicalToken)
        {
            if (!Armed || !editor.LocalStyle.TryGet(LayoutProperties.Width, out LayoutLength width) ||
                width == initialEditorWidth) return null;

            Armed = false;
            SawChangedEditorWidth = true;
            throw failure;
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
            Root.AddChild(Tree);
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
            Button caption = Tree.Caption(node)!;
            Assert.That(Coordinator.TryGetDisplayPlacement(caption, out _, out _, requireEnabled: false), Is.True);
            LogicalBounds content = Coordinator.GetContentBounds(caption);
            double side = Math.Min(20, Math.Min(content.Width, content.Height));
            return (content.X + side / 2, content.Y + content.Height / 2);
        }

        internal void Update() => Coordinator.Update(Viewport);

        public void Dispose()
        {
            Coordinator.Dispose();
            Root.Dispose();
        }
    }

    private sealed class ListBoxHarness : IDisposable
    {
        internal UiRoot Root { get; } = new();
        internal ListBox List { get; } = new();
        internal ListItem Alpha { get; } = new("alpha");
        internal ListItem Beta { get; } = new("beta");
        internal ListItem Gamma { get; } = new("gamma");
        internal ControlCoordinator Coordinator { get; }

        internal ListBoxHarness(ListBoxSelectionMode selectionMode, bool checkBoxes = false)
        {
            List.SelectionMode = selectionMode;
            List.CheckBoxes = checkBoxes;
            List.AddItem(Alpha);
            List.AddItem(Beta);
            List.AddItem(Gamma);
            Root.AddChild(List);
            Coordinator = new(Root, static () => { }, measureText: MeasureText);
            Coordinator.Update(Viewport);
        }

        internal Button Row(ListItem item) => List.Row(item)!;

        internal void Focus(ListItem item)
        {
            Assert.That(Coordinator.SetKeyboardTarget(Row(item)), Is.True);
            Coordinator.SetKeyboardFocus(true);
        }

        public void Dispose()
        {
            Coordinator.Dispose();
            Root.Dispose();
        }
    }

    [Test]
    public void ListBoxPrivateRowGetsOneOwnerWheelOfferAndKeepsHandledAndRetiredTargetsSafe()
    {
        using var root = new UiRoot();
        var outer = new ExactWheelOwner();
        outer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        outer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(84));
        var list = new ListBox();
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(84));
        ListItem[] items = Enumerable.Range(0, 8).Select(index => new ListItem($"row {index}")).ToArray();
        list.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(84));
        foreach (ListItem item in items)
            list.AddItem(item);
        outer.AddChild(list);
        var independentEditor = new TextBox { Text = "application field" };
        independentEditor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        independentEditor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        independentEditor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        root.AddChild(outer);
        root.AddChild(independentEditor);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 240, 140));

        var viewport = (ScrollViewport)list.InternalChildren.Single();
        Assert.That(viewport.MaximumScrollOffsetY, Is.GreaterThan(0));
        Button firstRow = list.Row(items[0])!;
        outer.ClaimedHit = firstRow;
        int ownerOffers = 0;
        int outerOffers = 0;
        int rowOffers = 0;
        int independentOffers = 0;
        bool handleOffer = false;
        bool retireRow = false;
        UiPointerWheelEventArgs? lastOffer = null;
        var replacement = new ListItem("replacement");
        list.PointerWheel += (_, args) =>
        {
            ownerOffers++;
            lastOffer = args;
            if (retireRow)
            {
                retireRow = false;
                list.RemoveItem(items[0]);
                list.InsertItem(0, replacement);
            }
            args.Handled = handleOffer;
        };
        outer.PointerWheel += (_, _) => outerOffers++;
        firstRow.PointerWheel += (_, _) => rowOffers++;
        independentEditor.PointerWheel += (_, _) => independentOffers++;

        (double x, double y) = DisplayCentre(coordinator, firstRow);
        (double expectedX, double expectedY) = PointerInContent(root, list, x, y);
        coordinator.PointerWheelDistance(x, y, 0, 16);
        coordinator.Update(new LogicalBounds(0, 0, 240, 140));

        Assert.Multiple(() =>
        {
            Assert.That(ownerOffers, Is.EqualTo(1));
            Assert.That(outerOffers, Is.Zero, "The nearer ListBox owns its row even when an outer element also claims that exact hit.");
            Assert.That(rowOffers, Is.Zero, "The row's private handler does not receive the composite's public offer.");
            Assert.That(lastOffer!.X, Is.EqualTo(expectedX).Within(0.001));
            Assert.That(lastOffer.Y, Is.EqualTo(expectedY).Within(0.001));
            Assert.That(viewport.Offset, Is.GreaterThan(0), "An unhandled offer still permits normal ListBox scrolling.");
        });

        handleOffer = true;
        (x, y) = DisplayCentre(coordinator, list.Row(items[1])!);
        double handledOffset = viewport.Offset;
        coordinator.PointerWheelDistance(x, y, 0, 16);
        coordinator.Update(new LogicalBounds(0, 0, 240, 140));
        Assert.That(ownerOffers, Is.EqualTo(2));
        Assert.That(viewport.Offset, Is.EqualTo(handledOffset).Within(0.001), "Handled stops stock scrolling.");

        handleOffer = false;
        retireRow = true;
        Button retiringRow = list.Row(items[0])!;
        outer.ClaimedHit = retiringRow;
        (x, y) = DisplayCentre(coordinator, retiringRow);
        double retiredOffset = viewport.Offset;
        coordinator.PointerWheelDistance(x, y, 0, 16);
        coordinator.Update(new LogicalBounds(0, 0, 240, 140));
        Assert.That(retiringRow.IsDisposed, Is.True);
        Assert.That(viewport.Offset, Is.EqualTo(retiredOffset).Within(0.001),
            "A callback that replaces the row cannot fall through to scrolling from the retired hit.");

        Button replacementRow = list.Row(replacement)!;
        outer.ClaimedHit = replacementRow;
        (x, y) = DisplayCentre(coordinator, replacementRow);
        coordinator.PointerWheelDistance(x, y, 0, 16);
        coordinator.Update(new LogicalBounds(0, 0, 240, 140));
        Assert.That(ownerOffers, Is.EqualTo(4), "The current replacement row accepts the next wheel input.");
        Assert.That(outerOffers, Is.Zero);

        (x, y) = DisplayCentre(coordinator, independentEditor);
        coordinator.PointerWheelDistance(x, y, 0, 16);
        Assert.That(independentOffers, Is.EqualTo(1), "An application editor outside the list keeps its own wheel event.");
        Assert.That(ownerOffers, Is.EqualTo(4));
    }

    [Test]
    public void ListBoxTemplateRowAndPassiveLabelUseTheListWheelOwner()
    {
        using var root = new UiRoot();
        var list = new ListBox();
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        Label? templateLabel = null;
        list.SetItemTemplate(item =>
        {
            var instance = new UiInstance();
            templateLabel = new Label { Text = item.Text };
            templateLabel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            templateLabel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
            templateLabel.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(18));
            instance.AddChild(templateLabel);
            return instance;
        });
        var item = new ListItem("template row");
        list.AddItem(item);
        root.AddChild(list);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 240, 140));

        Button row = list.Row(item)!;
        Label label = templateLabel!;
        int listOffers = 0;
        int labelOffers = 0;
        list.PointerWheel += (_, _) => listOffers++;
        label.PointerWheel += (_, args) =>
        {
            labelOffers++;
            args.Handled = true;
        };

        Assert.That(coordinator.TryGetDisplayPlacement(row, out LogicalBounds rowDisplay, out LogicalBounds rowClip), Is.True);
        double rowX = rowDisplay.Right - 8;
        double rowY = rowDisplay.Y + rowDisplay.Height / 2;
        Assert.That(rowClip.Contains(rowX, rowY), Is.True);
        coordinator.PointerWheelDistance(rowX, rowY, 0, 12);
        Assert.That(listOffers, Is.EqualTo(1), "Passive template space remains part of the current row.");

        (double labelX, double labelY) = DisplayCentre(coordinator, label);
        coordinator.PointerWheelDistance(labelX, labelY, 0, 12);
        Assert.That(labelOffers, Is.Zero, "Passive template content is not an independent pointer target.");
        Assert.That(listOffers, Is.EqualTo(2), "The row remains the event owner over its passive template label.");

        list.ClearItems();
        coordinator.Update(new LogicalBounds(0, 0, 240, 140));
        (double emptyX, double emptyY) = DisplayCentre(coordinator, list.EmptyRow);
        coordinator.PointerWheelDistance(emptyX, emptyY, 0, 12);
        Assert.That(listOffers, Is.EqualTo(3), "The current empty row is still a ListBox-owned part.");
    }

    [Test]
    public void TreeViewWheelUsesTheTreeForCaptionDisclosureAndRenameEditorAndRechecksRemoval()
    {
        using var root = new UiRoot();
        var tree = new TreeView { LabelEdit = true };
        tree.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        tree.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        tree.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(84));
        var node = new TreeNode("Parent", "parent") { IsExpanded = true };
        tree.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(84));
        node.AddNode(new TreeNode("Child", "child"));
        var survivor = new TreeNode("Survivor", "survivor");
        tree.AddNode(node);
        tree.AddNode(survivor);
        for (int index = 0; index < 10; index++)
            tree.AddNode(new TreeNode($"Following {index}", $"after-{index}"));
        root.AddChild(tree);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 240, 100));
        var viewport = tree.ScrollViewport;
        Assert.That(viewport.MaximumScrollOffsetY, Is.GreaterThan(0));

        int ownerOffers = 0;
        int captionOffers = 0;
        int disclosureOffers = 0;
        int editorOffers = 0;
        bool handleOffer = true;
        bool removeNode = false;
        UiPointerWheelEventArgs? lastOffer = null;
        tree.PointerWheel += (_, args) =>
        {
            ownerOffers++;
            lastOffer = args;
            if (removeNode)
            {
                removeNode = false;
                tree.RemoveNode(node);
            }
            args.Handled = handleOffer;
        };
        Button caption = tree.Caption(node)!;
        Button disclosure = UiNode.EnumerateAllElements(tree).OfType<Button>().Single(button =>
            tree.TryGetNode(button, out TreeNode? partNode, out bool isDisclosure) && isDisclosure && partNode == node);
        caption.PointerWheel += (_, _) => captionOffers++;
        disclosure.PointerWheel += (_, _) => disclosureOffers++;

        (double x, double y) = DisplayCentre(coordinator, caption);
        (double expectedX, double expectedY) = PointerInContent(root, tree, x, y);
        coordinator.PointerWheelDistance(x, y, 0, 16);
        coordinator.Update(new LogicalBounds(0, 0, 240, 100));
        Assert.Multiple(() =>
        {
            Assert.That(ownerOffers, Is.EqualTo(1));
            Assert.That(captionOffers, Is.Zero);
            Assert.That(lastOffer!.X, Is.EqualTo(expectedX).Within(0.001));
            Assert.That(lastOffer.Y, Is.EqualTo(expectedY).Within(0.001));
            Assert.That(viewport.Offset, Is.Zero.Within(0.001), "Handled stops the tree's ordinary scroll.");
        });

        handleOffer = false;
        (x, y) = DisplayCentre(coordinator, disclosure);
        coordinator.PointerWheelDistance(x, y, 0, 16);
        coordinator.Update(new LogicalBounds(0, 0, 240, 100));
        Assert.That(ownerOffers, Is.EqualTo(2));
        Assert.That(disclosureOffers, Is.Zero);
        Assert.That(viewport.Offset, Is.GreaterThan(0), "An unhandled disclosure offer still permits tree scrolling.");

        coordinator.SetKeyboardFocus(true);
        Assert.That(tree.BeginLabelEdit(node), Is.True);
        TextBox editor = tree.ActiveLabelEditor!;
        editor.PointerWheel += (_, _) => editorOffers++;
        coordinator.Update(new LogicalBounds(0, 0, 240, 100));
        (x, y) = DisplayCentre(coordinator, editor);
        removeNode = true;
        double offsetBeforeRemoval = viewport.Offset;
        coordinator.PointerWheelDistance(x, y, 0, 16);
        coordinator.Update(new LogicalBounds(0, 0, 240, 100));
        Assert.That(tree.ActiveLabelEditor, Is.Null);
        Assert.That(editor.IsDisposed, Is.True);
        Assert.That(viewport.Offset, Is.EqualTo(offsetBeforeRemoval).Within(0.001),
            "Removing the edited subtree during an unhandled offer retires the old hit before default scrolling.");
        Assert.That(editorOffers, Is.Zero);

        (x, y) = DisplayCentre(coordinator, tree.Caption(survivor)!);
        coordinator.PointerWheelDistance(x, y, 0, 16);
        coordinator.Update(new LogicalBounds(0, 0, 240, 100));
        Assert.That(ownerOffers, Is.EqualTo(4), "The surviving tree accepts a later wheel offer.");
    }

    [Test]
    public void ListViewWheelUsesTheViewForRowsAndItsPrivateHorizontalBar()
    {
        using var root = new UiRoot();
        var view = new ListView([new ListViewColumn("Name", 600)]);
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(90));
        view.ViewportStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(76));
        var item = new ListViewItem(["long row"]);
        view.AddItem(item);
        root.AddChild(view);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 180, 110));

        ListViewRow row = view.Row(item)!;
        ScrollBar bar = view.HorizontalScrollBar;
        Assert.That(bar.HasScrollableRange, Is.True);
        int ownerOffers = 0;
        int rowOffers = 0;
        int barOffers = 0;
        bool handleOffer = false;
        UiPointerWheelEventArgs? lastOffer = null;
        view.PointerWheel += (_, args) =>
        {
            ownerOffers++;
            lastOffer = args;
            args.Handled = handleOffer;
        };
        row.PointerWheel += (_, _) => rowOffers++;
        bar.PointerWheel += (_, _) => barOffers++;

        (double rowX, double rowY) = DisplayCentre(coordinator, row);
        (double expectedRowX, double expectedRowY) = PointerInContent(root, view, rowX, rowY);
        coordinator.PointerWheelDistance(rowX, rowY, 0, 12);
        coordinator.Update(new LogicalBounds(0, 0, 180, 110));
        Assert.That(ownerOffers, Is.EqualTo(1));
        Assert.That(rowOffers, Is.Zero);
        Assert.That(lastOffer!.X, Is.EqualTo(expectedRowX).Within(0.001));
        Assert.That(lastOffer.Y, Is.EqualTo(expectedRowY).Within(0.001));

        (double barX, double barY) = DisplayCentre(coordinator, bar);
        (double expectedBarX, double expectedBarY) = PointerInContent(root, view, barX, barY);
        double offsetBefore = bar.Offset;
        coordinator.PointerWheelDistance(barX, barY, 20, 0);
        coordinator.Update(new LogicalBounds(0, 0, 180, 110));
        Assert.That(ownerOffers, Is.EqualTo(2));
        Assert.That(barOffers, Is.Zero, "The private bar's direct handler does not receive the public offer.");
        Assert.That(bar.Offset, Is.GreaterThan(offsetBefore), "An unhandled offer still scrolls the horizontal bar.");
        Assert.That(lastOffer!.X, Is.EqualTo(expectedBarX).Within(0.001));
        Assert.That(lastOffer.Y, Is.EqualTo(expectedBarY).Within(0.001));

        handleOffer = true;
        offsetBefore = bar.Offset;
        coordinator.PointerWheelDistance(barX, barY, 20, 0);
        Assert.That(ownerOffers, Is.EqualTo(3));
        Assert.That(bar.Offset, Is.EqualTo(offsetBefore).Within(0.001), "Handled prevents the bar's default movement.");
    }

    [Test]
    public void SingleListBoxRapidDownKeysAdvanceSelectionBeforeLayoutSettles()
    {
        using var fixture = new ListBoxHarness(ListBoxSelectionMode.Single);
        fixture.List.SelectedItem = fixture.Alpha;
        fixture.Focus(fixture.Alpha);
        fixture.Coordinator.Update(Viewport);

        var changes = new List<(ListItem[] Old, ListItem[] New)>();
        fixture.List.SelectionChanged += (_, args) =>
            changes.Add((args.OldItems.ToArray(), args.NewItems.ToArray()));

        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);

        Assert.That(changes, Has.Count.EqualTo(2));
        Assert.That(changes[0].Old, Is.EqualTo(new[] { fixture.Alpha }));
        Assert.That(changes[0].New, Is.EqualTo(new[] { fixture.Beta }));
        Assert.That(changes[1].Old, Is.EqualTo(new[] { fixture.Beta }));
        Assert.That(changes[1].New, Is.EqualTo(new[] { fixture.Gamma }));

        fixture.Coordinator.Update(Viewport);

        Assert.That(fixture.List.SelectedItem, Is.SameAs(fixture.Gamma));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Row(fixture.Gamma)));
    }

    [Test]
    public void ExtendedListBoxControlSpaceTogglesFocusedRowWithoutStartingButtonPress()
    {
        using var fixture = new ListBoxHarness(ListBoxSelectionMode.Extended);
        ListItem[] initial = [fixture.Alpha, fixture.Gamma];
        fixture.List.SetSelectedItems(initial);
        Button row = fixture.Row(fixture.Beta);
        int clicks = 0;
        var changes = new List<(ListItem[] Old, ListItem[] New)>();
        row.Click += (_, _) => clicks++;
        fixture.List.SelectionChanged += (_, args) => changes.Add((args.OldItems.ToArray(), args.NewItems.ToArray()));
        fixture.Focus(fixture.Beta);

        fixture.Coordinator.SpacePressed(isRepeat: false, control: true);

        Assert.That(fixture.List.SelectedItems, Is.EqualTo(new[] { fixture.Alpha, fixture.Beta, fixture.Gamma }));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].Old, Is.EqualTo(initial));
        Assert.That(changes[0].New, Is.EqualTo(new[] { fixture.Alpha, fixture.Beta, fixture.Gamma }));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(row));
        Assert.That(row.IsPressed, Is.False);
        Assert.That(fixture.Coordinator.HasInputInteraction, Is.False);
        Assert.That(clicks, Is.Zero);

        fixture.Coordinator.SpacePressed(isRepeat: true, control: true);
        fixture.Coordinator.SpaceReleased();
        Assert.That(fixture.List.SelectedItems, Is.EqualTo(new[] { fixture.Alpha, fixture.Beta, fixture.Gamma }));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(clicks, Is.Zero);

        fixture.Coordinator.SpacePressed(isRepeat: false, control: true);
        Assert.That(fixture.List.SelectedItems, Is.EqualTo(initial));
        Assert.That(changes, Has.Count.EqualTo(2));
        Assert.That(changes[1].Old, Is.EqualTo(new[] { fixture.Alpha, fixture.Beta, fixture.Gamma }));
        Assert.That(changes[1].New, Is.EqualTo(initial));
        fixture.Coordinator.SpaceReleased();
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(row));
        Assert.That(row.IsPressed, Is.False);
        Assert.That(fixture.Coordinator.HasInputInteraction, Is.False);
        Assert.That(clicks, Is.Zero);
        Assert.That(changes, Has.Count.EqualTo(2));
    }

    [Test]
    public void SingleListBoxControlSpaceFallsBackToOrdinarySpacePressAndRelease()
    {
        using var fixture = new ListBoxHarness(ListBoxSelectionMode.Single);
        fixture.List.SelectedItem = fixture.Alpha;
        Button row = fixture.Row(fixture.Beta);
        int clicks = 0;
        var changes = new List<(ListItem[] Old, ListItem[] New)>();
        row.Click += (_, _) => clicks++;
        fixture.List.SelectionChanged += (_, args) => changes.Add((args.OldItems.ToArray(), args.NewItems.ToArray()));
        fixture.Focus(fixture.Beta);

        fixture.Coordinator.SpacePressed(isRepeat: false, control: true);

        Assert.That(fixture.List.SelectedItem, Is.SameAs(fixture.Alpha));
        Assert.That(changes, Is.Empty);
        Assert.That(row.IsPressed, Is.True);
        Assert.That(fixture.Coordinator.HasInputInteraction, Is.True);
        Assert.That(clicks, Is.Zero);

        fixture.Coordinator.SpaceReleased();

        Assert.That(fixture.List.SelectedItem, Is.SameAs(fixture.Beta));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].Old, Is.EqualTo(new[] { fixture.Alpha }));
        Assert.That(changes[0].New, Is.EqualTo(new[] { fixture.Beta }));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(row));
        Assert.That(row.IsPressed, Is.False);
        Assert.That(fixture.Coordinator.HasInputInteraction, Is.False);
        Assert.That(clicks, Is.EqualTo(1));

        fixture.Coordinator.SpaceReleased();
        Assert.That(fixture.List.SelectedItem, Is.SameAs(fixture.Beta));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void FocusedListBoxCtrlADeclinesInSingleModeAndSelectsAllInExtendedMode()
    {
        using var fixture = new ListBoxHarness(ListBoxSelectionMode.Single);
        fixture.List.SelectedItem = fixture.Alpha;
        fixture.Focus(fixture.Beta);
        var changes = new List<ListBoxSelectionChangedEventArgs>();
        fixture.List.SelectionChanged += (_, args) => changes.Add(args);

        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.SelectAll, repeat: false, shift: false,
            control: true, alt: false, super: false, shortcut: false), Is.False);
        Assert.That(fixture.List.SelectedItems, Is.EqualTo(new[] { fixture.Alpha }));
        Assert.That(changes, Is.Empty);
        Assert.That(fixture.Coordinator.TestingFocusedControl, Is.SameAs(fixture.Row(fixture.Beta)));

        fixture.Row(fixture.Gamma).IsEnabled = false;
        fixture.List.SelectionMode = ListBoxSelectionMode.Extended;
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.SelectAll, repeat: false, shift: false,
            control: true, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(fixture.List.SelectedItems, Is.EqualTo(new[] { fixture.Alpha, fixture.Beta }));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(fixture.Coordinator.TestingFocusedControl, Is.SameAs(fixture.Row(fixture.Beta)));

        fixture.Row(fixture.Gamma).IsEnabled = true;
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.SelectAll, repeat: false, shift: false,
            control: true, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(fixture.List.SelectedItems, Is.EqualTo(new[] { fixture.Alpha, fixture.Beta, fixture.Gamma }));
        Assert.That(changes, Has.Count.EqualTo(2));
    }

    [Test]
    public void FocusedListViewCtrlADeclinesInSingleModeAndSelectsAllInExtendedMode()
    {
        using var fixture = new ListViewHarness();
        fixture.View.SelectedItem = fixture.Alpha;
        ListViewRow row = fixture.View.Row(fixture.Beta)!;
        Assert.That(fixture.Coordinator.SetKeyboardTarget(row), Is.True);
        fixture.Coordinator.SetKeyboardFocus(true);
        var changes = new List<ListViewSelectionChangedEventArgs>();
        fixture.View.SelectionChanged += (_, args) => changes.Add(args);

        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.SelectAll, repeat: false, shift: false,
            control: true, alt: false, super: false, shortcut: false), Is.False);
        Assert.That(fixture.View.SelectedItems, Is.EqualTo(new[] { fixture.Alpha }));
        Assert.That(changes, Is.Empty);
        Assert.That(fixture.Coordinator.TestingFocusedControl, Is.SameAs(row));

        fixture.View.Row(fixture.Alpha)!.IsEnabled = false;
        fixture.View.SelectionMode = ListViewSelectionMode.Extended;
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.SelectAll, repeat: false, shift: false,
            control: true, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(fixture.View.SelectedItems, Is.EqualTo(new[] { fixture.Beta }));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(fixture.Coordinator.TestingFocusedControl, Is.SameAs(row));

        fixture.View.Row(fixture.Alpha)!.IsEnabled = true;
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.SelectAll, repeat: false, shift: false,
            control: true, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(fixture.View.SelectedItems, Is.EqualTo(new[] { fixture.Alpha, fixture.Beta }));
        Assert.That(changes, Has.Count.EqualTo(2));
    }

    [Test]
    public void ListViewHorizontalKeyUsesApplicationSelectionBeforeFirstKey()
    {
        var root = new UiRoot();
        var view = new ListView([new ListViewColumn("Name", 600)]);
        var first = new ListViewItem(["First"]);
        var second = new ListViewItem(["Second"]);
        view.AddItem(first);
        view.AddItem(second);
        view.SelectedItem = first;
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        root.AddChild(view);
        LogicalBounds viewport = new(0, 0, 220, 100);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(viewport);

        ListViewRow firstRow = view.Row(first)!;
        Assert.That(coordinator.SetKeyboardTarget(firstRow), Is.True);
        coordinator.SetKeyboardFocus(true);
        var changes = new List<ListViewSelectionChangedEventArgs>();
        view.SelectionChanged += (_, args) => changes.Add(args);
        view.SelectedItem = second;

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        coordinator.Update(viewport);

        Assert.That(view.SelectedItem, Is.SameAs(second));
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(view.Row(second)));
        Assert.That(view.HorizontalScrollBar.Offset, Is.GreaterThan(0));
        Assert.That(changes.Select(args => (args.OldItem, args.NewItem)), Is.EqualTo(new[] { (first, second) }));
    }

    [TestCase(8, 1)]
    [TestCase(9, 0)]
    public void SingleListBoxPointerMovementSuppressesOnlyCompletedPointerClickPastThreshold(int dx,
        int expectedCompletedClicks)
    {
        using var fixture = new ListBoxHarness(ListBoxSelectionMode.Single);
        fixture.List.SelectedItem = fixture.Alpha;
        Assert.That(fixture.List.CheckBoxes, Is.False);
        Button betaRow = fixture.Row(fixture.Beta);
        int clicks = 0;
        var changes = new List<(ListItem[] Old, ListItem[] New)>();
        var completed = new List<(ListBox List, ListItem Item, double X, double Y)>();
        betaRow.Click += (_, _) => clicks++;
        fixture.List.SelectionChanged += (_, args) => changes.Add((args.OldItems.ToArray(), args.NewItems.ToArray()));
        fixture.List.CompletedPointerClick = (list, item, x, y) => completed.Add((list, item, x, y));

        Assert.That(fixture.Root.TryGetLayoutBounds(betaRow, out LayoutBox rowBox), Is.True);
        Assert.That(fixture.Coordinator.TryGetDisplayPlacement(betaRow, out _, out LogicalBounds clip), Is.True);
        Assert.That(rowBox.ContentBox.Width, Is.GreaterThan(32));
        double startX = rowBox.ContentBox.X + rowBox.ContentBox.Width / 2;
        double y = rowBox.ContentBox.Y + rowBox.ContentBox.Height / 2;
        double endX = startX + dx;
        Assert.That(clip.Contains(startX, y), Is.True);
        Assert.That(rowBox.ContentBox.Contains(startX, y), Is.True);
        Assert.That(clip.Contains(endX, y), Is.True);
        Assert.That(rowBox.ContentBox.Contains(endX, y), Is.True);
        Assert.That(startX - rowBox.ContentBox.X, Is.GreaterThan(dx));
        Assert.That(rowBox.ContentBox.Right - endX, Is.GreaterThan(0));

        Assert.That(fixture.Coordinator.PointerPressed(startX, y, shift: false, control: false, alt: false, super: false), Is.True);
        fixture.Coordinator.PointerMoved(endX, y);
        fixture.Coordinator.PointerReleased(endX, y, shift: false, control: false, alt: false, super: false);

        Assert.That(fixture.List.SelectedItem, Is.SameAs(fixture.Beta));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].Old, Is.EqualTo(new[] { fixture.Alpha }));
        Assert.That(changes[0].New, Is.EqualTo(new[] { fixture.Beta }));
        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(completed, Has.Count.EqualTo(expectedCompletedClicks));
        if (expectedCompletedClicks == 1)
        {
            Assert.That(completed[0].List, Is.SameAs(fixture.List));
            Assert.That(completed[0].Item, Is.SameAs(fixture.Beta));
            Assert.That(completed[0].X, Is.EqualTo(endX));
            Assert.That(completed[0].Y, Is.EqualTo(y));
        }
        Assert.That(fixture.Coordinator.HasInputOwner, Is.False);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void ListBoxModifiedMarkerPressWithStaleRevisionDoesNotBecomeCaptionClick()
    {
        using (var fixture = new ListBoxHarness(ListBoxSelectionMode.Extended, checkBoxes: true))
        {
            fixture.List.SetSelectedItems([fixture.Alpha, fixture.Gamma]);
            Button betaRow = fixture.Row(fixture.Beta);
            int clicks = 0;
            int checkedEvents = 0;
            betaRow.Click += (_, _) => clicks++;
            fixture.List.ItemCheckedChanged += (_, _) => checkedEvents++;

            Assert.That(fixture.Root.TryGetLayoutBounds(betaRow, out LayoutBox rowBox), Is.True);
            Assert.That(fixture.Coordinator.TryGetDisplayPlacement(betaRow, out _, out LogicalBounds clip), Is.True);
            double markerSide = Math.Min(20, Math.Min(rowBox.ContentBox.Width, rowBox.ContentBox.Height));
            (double markerX, double markerY) = DisplayCollectionPoint(fixture.Coordinator, betaRow, markerSide / 2);
            (double captionX, double captionY) = DisplayCollectionPoint(fixture.Coordinator, betaRow, markerSide + 12);
            Assert.That(CheckMarkerGeometry.IsPointerOverMarker(fixture.Coordinator, betaRow, markerX, markerY), Is.True);
            Assert.That(CheckMarkerGeometry.IsPointerOverMarker(fixture.Coordinator, betaRow, captionX, captionY), Is.False);
            Assert.That(clip.Contains(captionX, captionY), Is.True);
            ListItem[] priorSelection = fixture.List.SelectedItems.ToArray();

            Assert.That(fixture.Coordinator.PointerPressed(markerX, markerY, shift: true), Is.True);
            Assert.That(fixture.Coordinator.HasMouseInteraction, Is.True);
            Assert.That(betaRow.IsPressed, Is.True);
            fixture.Gamma.Text = "gamma changed during press";
            Assert.That(fixture.Coordinator.TryGetDisplayPlacement(betaRow, out _, out LogicalBounds releaseClip), Is.True);
            Assert.That(releaseClip.Contains(captionX, captionY), Is.True);
            fixture.Coordinator.PointerReleased(captionX, captionY, shift: true);

            Assert.That(fixture.List.SelectedItems, Is.EqualTo(priorSelection));
            Assert.That(clicks, Is.Zero);
            Assert.That(fixture.Beta.IsChecked, Is.False);
            Assert.That(checkedEvents, Is.Zero);
            Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
            Assert.That(betaRow.IsPressed, Is.False);

            Assert.That(fixture.Coordinator.PointerPressed(captionX, captionY, shift: true), Is.True);
            fixture.Coordinator.PointerReleased(captionX, captionY, shift: true);

            Assert.That(fixture.List.SelectedItems, Is.EqualTo(new[] { fixture.Alpha, fixture.Beta }));
            Assert.That(clicks, Is.EqualTo(1));
            Assert.That(fixture.Beta.IsChecked, Is.False);
            Assert.That(checkedEvents, Is.Zero);
            Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);

            Assert.That(fixture.Coordinator.PointerPressed(markerX, markerY, control: true), Is.True);
            fixture.Gamma.Text = "another change during press";
            fixture.Coordinator.PointerReleased(captionX, captionY, control: true);

            Assert.That(fixture.List.SelectedItems, Is.EqualTo(new[] { fixture.Alpha, fixture.Beta }));
            Assert.That(clicks, Is.EqualTo(1));

            Assert.That(fixture.Coordinator.PointerPressed(captionX, captionY, control: true), Is.True);
            fixture.Coordinator.PointerReleased(captionX, captionY, control: true);

            Assert.That(fixture.List.SelectedItems, Is.EqualTo(new[] { fixture.Alpha }),
                "A fresh Ctrl-click removes just Beta from the range.");
            Assert.That(clicks, Is.EqualTo(2));
            Assert.That(checkedEvents, Is.Zero);
            Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
        }

        using var single = new ListBoxHarness(ListBoxSelectionMode.Single, checkBoxes: true);
        single.List.SelectedItem = single.Alpha;
        Button singleBetaRow = single.Row(single.Beta);
        Assert.That(single.Root.TryGetLayoutBounds(singleBetaRow, out LayoutBox singleRowBox), Is.True);
        double singleCaptionX = singleRowBox.ContentBox.X + 32;
        double singleCaptionY = singleRowBox.ContentBox.Y + singleRowBox.ContentBox.Height / 2;
        int singleClicks = 0;
        singleBetaRow.Click += (_, _) => singleClicks++;

        Assert.That(single.Coordinator.PointerPressed(singleCaptionX, singleCaptionY, shift: true), Is.True);
        single.Coordinator.PointerReleased(singleCaptionX, singleCaptionY, shift: true);

        Assert.That(single.List.SelectedItem, Is.SameAs(single.Beta));
        Assert.That(singleClicks, Is.EqualTo(1));
        Assert.That(single.Beta.IsChecked, Is.False);
    }

    [Test]
    public void SingleListBoxCheckboxPointerAndSpaceActionsKeepSelectionClickAndCheckOrder()
    {
        using var fixture = new ListBoxHarness(ListBoxSelectionMode.Single, checkBoxes: true);
        fixture.List.SelectedItem = fixture.Alpha;
        Assert.That(fixture.Alpha.IsChecked, Is.False);
        Assert.That(fixture.Beta.IsChecked, Is.False);
        Assert.That(fixture.Gamma.IsChecked, Is.False);
        Assert.That(fixture.List.SelectedItem, Is.SameAs(fixture.Alpha));
        int clicks = 0;
        var changes = new List<(ListItem[] Old, ListItem[] New)>();
        var checkedItems = new List<(ListItem Item, bool OldValue, bool NewValue)>();
        var eventOrder = new List<string>();
        var completed = new List<(ListBox List, ListItem Item)>();
        fixture.List.SelectionChanged += (_, args) =>
        {
            changes.Add((args.OldItems.ToArray(), args.NewItems.ToArray()));
            eventOrder.Add("selection");
        };
        fixture.List.ItemCheckedChanged += (_, args) =>
        {
            checkedItems.Add((args.Item, args.OldValue, args.NewValue));
            eventOrder.Add("checked");
        };
        fixture.List.CompletedPointerClick = (list, item, _, _) => completed.Add((list, item));

        void WatchClick(ListItem item)
        {
            fixture.Row(item).Click += (_, _) =>
            {
                clicks++;
                eventOrder.Add("click");
            };
        }
        WatchClick(fixture.Beta);
        WatchClick(fixture.Gamma);

        Assert.That(fixture.Root.TryGetLayoutBounds(fixture.Row(fixture.Beta), out LayoutBox betaBox), Is.True);
        Assert.That(fixture.Coordinator.TryGetDisplayPlacement(fixture.Row(fixture.Beta), out _, out LogicalBounds betaClip), Is.True);
        Assert.That(betaBox.ContentBox.Width, Is.GreaterThan(25));
        double bodyX = betaBox.ContentBox.X + 25;
        double betaY = betaBox.ContentBox.Y + betaBox.ContentBox.Height / 2;
        Assert.That(betaBox.ContentBox.Contains(bodyX, betaY), Is.True);
        Assert.That(betaClip.Contains(bodyX, betaY), Is.True);

        Assert.That(fixture.Coordinator.PointerPressed(bodyX, betaY, shift: false, control: false, alt: false, super: false), Is.True);
        fixture.Coordinator.PointerReleased(bodyX, betaY, shift: false, control: false, alt: false, super: false);

        Assert.That(fixture.List.SelectedItem, Is.SameAs(fixture.Beta));
        Assert.That(fixture.Beta.IsChecked, Is.False);
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That(changes[0].Old, Is.EqualTo(new[] { fixture.Alpha }));
        Assert.That(changes[0].New, Is.EqualTo(new[] { fixture.Beta }));
        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(checkedItems, Is.Empty);
        Assert.That(completed, Is.Empty);
        Assert.That(eventOrder, Is.EqualTo(new[] { "selection", "click" }));
        Assert.That(fixture.Coordinator.HasInputOwner, Is.False);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);

        eventOrder.Clear();
        Assert.That(fixture.Root.TryGetLayoutBounds(fixture.Row(fixture.Gamma), out LayoutBox gammaBox), Is.True);
        Assert.That(fixture.Coordinator.TryGetDisplayPlacement(fixture.Row(fixture.Gamma), out _, out LogicalBounds gammaClip), Is.True);
        double markerSide = Math.Min(20, Math.Min(gammaBox.ContentBox.Width, gammaBox.ContentBox.Height));
        double markerX = gammaBox.ContentBox.X + markerSide / 2;
        double markerY = gammaBox.ContentBox.Y + gammaBox.ContentBox.Height / 2;
        Assert.That(markerSide, Is.GreaterThan(0));
        Assert.That(gammaBox.ContentBox.Contains(markerX, markerY), Is.True);
        Assert.That(gammaClip.Contains(markerX, markerY), Is.True);

        Assert.That(fixture.Coordinator.PointerPressed(markerX, markerY, shift: false, control: false, alt: false, super: false), Is.True);
        fixture.Coordinator.PointerReleased(markerX, markerY, shift: false, control: false, alt: false, super: false);

        Assert.That(fixture.List.SelectedItem, Is.SameAs(fixture.Gamma));
        Assert.That(fixture.Alpha.IsChecked, Is.False);
        Assert.That(fixture.Beta.IsChecked, Is.False);
        Assert.That(fixture.Gamma.IsChecked, Is.True);
        Assert.That(changes, Has.Count.EqualTo(2));
        Assert.That(changes[1].Old, Is.EqualTo(new[] { fixture.Beta }));
        Assert.That(changes[1].New, Is.EqualTo(new[] { fixture.Gamma }));
        Assert.That(clicks, Is.EqualTo(2));
        Assert.That(checkedItems, Has.Count.EqualTo(1));
        Assert.That(checkedItems[0], Is.EqualTo((fixture.Gamma, false, true)));
        Assert.That(eventOrder, Is.EqualTo(new[] { "selection", "click", "checked" }));
        Assert.That(completed, Is.Empty);
        Assert.That(fixture.Coordinator.HasInputOwner, Is.False);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);

        eventOrder.Clear();
        fixture.Focus(fixture.Gamma);
        fixture.Coordinator.SpacePressed(isRepeat: false, control: false, alt: false, super: false);
        fixture.Coordinator.SpaceReleased();

        Assert.That(fixture.List.SelectedItem, Is.SameAs(fixture.Gamma));
        Assert.That(fixture.Gamma.IsChecked, Is.False);
        Assert.That(changes, Has.Count.EqualTo(2));
        Assert.That(clicks, Is.EqualTo(3));
        Assert.That(checkedItems, Has.Count.EqualTo(2));
        Assert.That(checkedItems[1], Is.EqualTo((fixture.Gamma, true, false)));
        Assert.That(eventOrder, Is.EqualTo(new[] { "click", "checked" }));
        Assert.That(completed, Is.Empty);
        Assert.That(fixture.Coordinator.HasInputOwner, Is.False);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ListBoxCheckboxSelectionCallbackPreservesUnrelatedChangeOrApplicationPrecheck(bool appPrechecksClickedItem)
    {
        using var fixture = new ListBoxHarness(ListBoxSelectionMode.Single, checkBoxes: true);
        fixture.List.SelectedItem = fixture.Alpha;
        fixture.List.SelectionChanged += (_, args) =>
        {
            if (!ReferenceEquals(args.NewItems.SingleOrDefault(), fixture.Beta)) return;
            if (appPrechecksClickedItem)
                fixture.Beta.IsChecked = true;
            else
                fixture.Row(fixture.Gamma).IsEnabled = false;
        };
        var checkedItems = new List<(ListItem Item, bool OldValue, bool NewValue)>();
        fixture.List.ItemCheckedChanged += (_, args) => checkedItems.Add((args.Item, args.OldValue, args.NewValue));
        Assert.That(fixture.Root.TryGetLayoutBounds(fixture.Row(fixture.Beta), out LayoutBox row), Is.True);
        double markerSide = Math.Min(20, Math.Min(row.ContentBox.Width, row.ContentBox.Height));
        double markerX = row.ContentBox.X + markerSide / 2;
        double markerY = row.ContentBox.Y + row.ContentBox.Height / 2;

        Assert.That(fixture.Coordinator.PointerPressed(markerX, markerY), Is.True);
        fixture.Coordinator.PointerReleased(markerX, markerY);

        Assert.That(fixture.List.SelectedItem, Is.SameAs(fixture.Beta));
        Assert.That(fixture.Beta.IsChecked, Is.True);
        if (!appPrechecksClickedItem)
            Assert.That(fixture.Row(fixture.Gamma).IsEnabled, Is.False);
        Assert.That(checkedItems, Is.EqualTo(new[] { (fixture.Beta, false, true) }));
    }

    [Test]
    public void ListBoxCheckboxSelectionCallbackCannotTransferPressToReplacementItem()
    {
        using var fixture = new ListBoxHarness(ListBoxSelectionMode.Single, checkBoxes: true);
        fixture.List.SelectedItem = fixture.Alpha;
        ListItem replacement = new("replacement");
        bool replaced = false;
        fixture.List.SelectionChanged += (_, args) =>
        {
            if (replaced || !ReferenceEquals(args.NewItems.SingleOrDefault(), fixture.Beta)) return;
            replaced = true;
            fixture.List.ClearItems();
            fixture.List.AddItem(replacement);
        };
        int checkedEvents = 0;
        fixture.List.ItemCheckedChanged += (_, _) => checkedEvents++;
        Assert.That(fixture.Root.TryGetLayoutBounds(fixture.Row(fixture.Beta), out LayoutBox row), Is.True);
        double markerSide = Math.Min(20, Math.Min(row.ContentBox.Width, row.ContentBox.Height));
        double markerX = row.ContentBox.X + markerSide / 2;
        double markerY = row.ContentBox.Y + row.ContentBox.Height / 2;

        Assert.That(fixture.Coordinator.PointerPressed(markerX, markerY), Is.True);
        fixture.Coordinator.PointerReleased(markerX, markerY);

        Assert.That(replaced, Is.True);
        Assert.That(fixture.List.Items, Is.EqualTo(new[] { replacement }));
        Assert.That(fixture.Beta.IsChecked, Is.False);
        Assert.That(replacement.IsChecked, Is.False);
        Assert.That(checkedEvents, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TreeViewCheckboxSelectionCallbackPreservesUnrelatedChangeOrApplicationPrecheck(bool appPrechecksClickedNode)
    {
        var clicked = new TreeNode("Clicked", "clicked");
        var unrelated = new TreeNode("Unrelated", "unrelated");
        using var fixture = new TreeHarness(clicked);
        fixture.Tree.AddNode(unrelated);
        fixture.Tree.CheckBoxes = true;
        fixture.Update();
        fixture.Tree.SelectionChanged += (_, args) =>
        {
            if (!ReferenceEquals(args.NewNode, clicked)) return;
            if (appPrechecksClickedNode)
                clicked.IsChecked = true;
            else
                unrelated.Text = "Updated elsewhere";
        };
        var checkedNodes = new List<(TreeNode Node, bool OldValue, bool NewValue)>();
        fixture.Tree.NodeCheckedChanged += (_, args) => checkedNodes.Add((args.Node, args.OldValue, args.NewValue));
        (double markerX, double markerY) = fixture.MarkerPoint(clicked);

        Assert.That(fixture.Coordinator.PointerPressed(markerX, markerY), Is.True);
        fixture.Coordinator.PointerReleased(markerX, markerY);

        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(clicked));
        Assert.That(clicked.IsChecked, Is.True);
        if (!appPrechecksClickedNode)
            Assert.That(unrelated.Text, Is.EqualTo("Updated elsewhere"));
        Assert.That(checkedNodes, Is.EqualTo(new[] { (clicked, false, true) }));
    }

    [Test]
    public void TreeViewCheckboxSelectionCallbackCannotTransferPressToReplacementNode()
    {
        var clicked = new TreeNode("Clicked", "clicked");
        var replacement = new TreeNode("Replacement", "replacement");
        using var fixture = new TreeHarness(clicked);
        fixture.Tree.CheckBoxes = true;
        bool replaced = false;
        fixture.Tree.SelectionChanged += (_, args) =>
        {
            if (replaced || !ReferenceEquals(args.NewNode, clicked)) return;
            replaced = true;
            fixture.Tree.RemoveNode(clicked);
            fixture.Tree.AddNode(replacement);
        };
        int checkedEvents = 0;
        fixture.Tree.NodeCheckedChanged += (_, _) => checkedEvents++;
        (double markerX, double markerY) = fixture.MarkerPoint(clicked);

        Assert.That(fixture.Coordinator.PointerPressed(markerX, markerY), Is.True);
        fixture.Coordinator.PointerReleased(markerX, markerY);

        Assert.That(replaced, Is.True);
        Assert.That(fixture.Tree.Nodes, Does.Contain(replacement));
        Assert.That(clicked.IsChecked, Is.False);
        Assert.That(replacement.IsChecked, Is.False);
        Assert.That(checkedEvents, Is.Zero);
    }

    [Test]
    public void CollectionCheckReleaseUsesCurrentMarkerAfterPressedCleanupChangesLayout()
    {
        using var root = new UiRoot();
        var list = new ListBox { CheckBoxes = true, SelectionMode = ListBoxSelectionMode.Single };
        ListItem item = new("item");
        list.AddItem(item);
        SetCollectionTransform(list, 1.5, -66);
        root.AddChild(list);
        Button row = list.Row(item)!;
        row.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        bool watchPressedClear = false;
        bool movedAfterPressCleanup = false;
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText,
            classifiedChanged: (node, kind) =>
            {
                if (!watchPressedClear || movedAfterPressCleanup || !ReferenceEquals(node, row) ||
                    kind != UiChangeKind.State || row.IsPressed)
                    return;

                movedAfterPressCleanup = true;
                row.LocalStyle.Set(LayoutProperties.PaddingLeft, 32d);
            });
        coordinator.Update(Viewport);
        LogicalBounds initialContent = coordinator.GetContentBounds(row);
        double markerOffset = Math.Min(20, Math.Min(initialContent.Width, initialContent.Height)) / 2;
        (double pointerX, double pointerY) = DisplayCollectionPoint(coordinator, row, markerOffset);
        Assert.That(coordinator.TryGetDisplayPlacement(row, out LogicalBounds initialDisplay, out LogicalBounds initialClip), Is.True);
        Assert.That(initialDisplay.Contains(pointerX, pointerY) && initialClip.Contains(pointerX, pointerY), Is.True);
        int clicks = 0;
        row.Click += (_, _) => clicks++;
        int checkedEvents = 0;
        list.ItemCheckedChanged += (_, _) => checkedEvents++;

        Assert.That(coordinator.PointerPressed(pointerX, pointerY), Is.True);
        watchPressedClear = true;
        coordinator.PointerReleased(pointerX, pointerY);
        coordinator.Update(Viewport);

        Assert.That(movedAfterPressCleanup, Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(row, out LogicalBounds releasedDisplay, out LogicalBounds releasedClip), Is.True);
        Assert.That(releasedDisplay.Contains(pointerX, pointerY) && releasedClip.Contains(pointerX, pointerY), Is.True,
            "The original point remains on the same row.");
        (double currentMarkerX, double currentMarkerY) = DisplayCollectionPoint(coordinator, row, markerOffset);
        Assert.That(Math.Abs(currentMarkerX - pointerX) + Math.Abs(currentMarkerY - pointerY), Is.GreaterThan(20),
            "Pressed cleanup moves the displayed marker away before the check is committed.");
        Assert.That(clicks, Is.EqualTo(1), "Marker movement does not cancel the row click.");
        Assert.That(item.IsChecked, Is.False);
        Assert.That(checkedEvents, Is.Zero);
    }

    [Test]
    public void SingleListBoxSemanticClickDoesNotCaptureAndRetiresReplacedRowsBeforeNextPointerGesture()
    {
        using var fixture = new ListBoxHarness(ListBoxSelectionMode.Single, checkBoxes: true);
        fixture.List.SelectedItem = fixture.Alpha;
        ListItem replacement = new("replacement");
        Button betaRow = fixture.Row(fixture.Beta);
        int betaClicks = 0;
        int replacementClicks = 0;
        int emptyClicks = 0;
        int completedPointerClicks = 0;
        var selectionChanges = new List<(ListItem[] Old, ListItem[] New)>();
        var checkedChanges = new List<(ListItem Item, bool OldValue, bool NewValue)>();
        fixture.List.SelectionChanged += (_, args) =>
            selectionChanges.Add((args.OldItems.ToArray(), args.NewItems.ToArray()));
        fixture.List.ItemCheckedChanged += (_, args) =>
            checkedChanges.Add((args.Item, args.OldValue, args.NewValue));
        fixture.List.CompletedPointerClick = (_, _, _, _) => completedPointerClicks++;
        betaRow.Click += (_, _) =>
        {
            betaClicks++;
            Assert.That(betaRow.IsPressed, Is.False);
            Assert.That(fixture.Coordinator.HasInputOwner, Is.False);
            Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
            if (betaClicks == 2)
            {
                fixture.List.ClearItems();
                fixture.List.AddItem(replacement);
            }
        };

        Assert.That(fixture.Coordinator.TryInvoke(betaRow), Is.True);

        Assert.That(fixture.List.SelectedItem, Is.SameAs(fixture.Beta));
        Assert.That(fixture.Beta.IsChecked, Is.False);
        Assert.That(betaClicks, Is.EqualTo(1));
        Assert.That(selectionChanges, Has.Count.EqualTo(1));
        Assert.That(selectionChanges[0].Old, Is.EqualTo(new[] { fixture.Alpha }));
        Assert.That(selectionChanges[0].New, Is.EqualTo(new[] { fixture.Beta }));
        Assert.That(checkedChanges, Is.Empty);
        Assert.That(completedPointerClicks, Is.Zero);
        Assert.That(fixture.Coordinator.HasInputOwner, Is.False);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);

        Assert.That(fixture.Coordinator.TryInvoke(betaRow), Is.True);

        Assert.That(betaClicks, Is.EqualTo(2));
        Assert.That(betaRow.IsDisposed, Is.True);
        Assert.That(fixture.List.Items, Is.EqualTo(new[] { replacement }));
        Assert.That(fixture.List.SelectedItem, Is.Null);
        Assert.That(replacement.IsChecked, Is.False);
        Assert.That(fixture.Beta.IsChecked, Is.False);
        Assert.That(selectionChanges, Has.Count.EqualTo(2));
        Assert.That(selectionChanges[1].Old, Is.EqualTo(new[] { fixture.Beta }));
        Assert.That(selectionChanges[1].New, Is.Empty);
        Assert.That(checkedChanges, Is.Empty);
        Assert.That(completedPointerClicks, Is.Zero);
        Assert.That(fixture.Coordinator.HasInputOwner, Is.False);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);

        fixture.Coordinator.Update(Viewport);
        Button replacementRow = fixture.Row(replacement);
        replacementRow.Click += (_, _) => replacementClicks++;
        Assert.That(fixture.Root.TryGetLayoutBounds(replacementRow, out LayoutBox replacementBox), Is.True);
        Assert.That(fixture.Coordinator.TryGetDisplayPlacement(replacementRow, out _, out LogicalBounds replacementClip), Is.True);
        double markerSide = Math.Min(20, Math.Min(replacementBox.ContentBox.Width, replacementBox.ContentBox.Height));
        double markerX = replacementBox.ContentBox.X + markerSide / 2;
        double markerY = replacementBox.ContentBox.Y + replacementBox.ContentBox.Height / 2;
        Assert.That(markerSide, Is.GreaterThan(0));
        Assert.That(replacementBox.ContentBox.Contains(markerX, markerY), Is.True);
        Assert.That(replacementClip.Contains(markerX, markerY), Is.True);
        Assert.That(fixture.Coordinator.PointerPressed(markerX, markerY, shift: false, control: false, alt: false, super: false), Is.True);
        fixture.Coordinator.PointerReleased(markerX, markerY, shift: false, control: false, alt: false, super: false);

        Assert.That(fixture.List.SelectedItem, Is.SameAs(replacement));
        Assert.That(replacement.IsChecked, Is.True);
        Assert.That(fixture.Beta.IsChecked, Is.False);
        Assert.That(replacementClicks, Is.EqualTo(1));
        Assert.That(selectionChanges, Has.Count.EqualTo(3));
        Assert.That(selectionChanges[2].Old, Is.Empty);
        Assert.That(selectionChanges[2].New, Is.EqualTo(new[] { replacement }));
        Assert.That(checkedChanges, Has.Count.EqualTo(1));
        Assert.That(checkedChanges[0], Is.EqualTo((replacement, false, true)));
        Assert.That(completedPointerClicks, Is.Zero);
        Assert.That(fixture.Coordinator.HasInputOwner, Is.False);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);

        fixture.List.ClearItems();
        fixture.Coordinator.Update(Viewport);
        Button emptyRow = fixture.List.EmptyRow;
        emptyRow.Click += (_, _) => emptyClicks++;
        int selectionCountBeforeEmptyInvoke = selectionChanges.Count;
        int checkedCountBeforeEmptyInvoke = checkedChanges.Count;
        int replacementClickCountBeforeEmptyInvoke = replacementClicks;
        Assert.That(fixture.Coordinator.TryInvoke(emptyRow), Is.False);

        Assert.That(emptyRow.IsPressed, Is.False);
        Assert.That(emptyClicks, Is.Zero);
        Assert.That(replacementClicks, Is.EqualTo(replacementClickCountBeforeEmptyInvoke));
        Assert.That(selectionChanges, Has.Count.EqualTo(selectionCountBeforeEmptyInvoke));
        Assert.That(checkedChanges, Has.Count.EqualTo(checkedCountBeforeEmptyInvoke));
        Assert.That(completedPointerClicks, Is.Zero);
        Assert.That(fixture.Coordinator.HasInputOwner, Is.False);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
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
        Assert.That(fixture.View.TryGetTestingResizeCapture(fixture.Coordinator, null,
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
        Assert.That(fixture.View.Columns[0].Caption, Is.EqualTo("Name"));
        Assert.That(fixture.View.TryGetTestingResizeCapture(fixture.Coordinator, operation + 1,
            out _, out _, out _, out _, out _, out _), Is.False);

        fixture.Coordinator.PointerMoved(endX, endY);
        fixture.Update();
        Assert.That(fixture.View.TryGetTestingResizeCapture(fixture.Coordinator, operation,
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
        Assert.That(fixture.View.TryGetTestingResizeRelease(fixture.Coordinator, attachment,
            out long releasedOperation), Is.True);
        Assert.That(releasedOperation, Is.EqualTo(operation));
        Assert.That(releasedOperation, Is.Not.EqualTo(operation + 1));
        Assert.That(fixture.View.TryGetTestingResizeRelease(fixture.Coordinator, attachment + 1, out _), Is.False);

        (double secondStartX, double secondStartY) = fixture.FirstColumnDivider();
        Assert.That(fixture.Coordinator.PointerPressed(secondStartX, secondStartY), Is.True);
        Assert.That(fixture.View.TryGetTestingResizeCapture(fixture.Coordinator, null,
            out long laterOperation, out _, out _, out _, out _, out _), Is.True);
        Assert.That(laterOperation, Is.GreaterThan(operation));
        fixture.Coordinator.PointerReleased(secondStartX, secondStartY);
        Assert.That(fixture.View.TryGetTestingResizeRelease(fixture.Coordinator, attachment,
            out releasedOperation), Is.True);
        Assert.That(releasedOperation, Is.EqualTo(laterOperation));
        Assert.That(releasedOperation, Is.Not.EqualTo(operation));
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

        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(branch));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Tree.Caption(branch)));
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(leaf));
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Up, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(branch));
    }

    [Test]
    public void TreeViewDownDoesNotNavigateAfterScrollRefreshMovesFocus()
    {
        var tree = new TreeView();
        var rootNode = new TreeNode("Root", "root") { IsExpanded = true };
        rootNode.AddNode(new TreeNode("Child", "child"));
        tree.AddNode(rootNode);
        tree.SelectedNode = rootNode;
        AssertScrollRefreshMovesFocusBeforeKey(tree, tree.Caption(rootNode)!, EditorKey.Down, () =>
        {
            string? selectedKey = tree.SelectedNode?.Key;
            Assert.That(selectedKey, Is.EqualTo(rootNode.Key),
                $"TreeView handled Down after ScrollChanged moved focus; selected key was '{selectedKey}'.");
        });
    }

    [Test]
    public void ListViewRightDoesNotScrollAfterScrollRefreshMovesFocus()
    {
        var view = new ListView([new ListViewColumn("Name", 600)]);
        var item = new ListViewItem(["Row"]);
        view.AddItem(item);
        AssertScrollRefreshMovesFocusBeforeKey(view, view.Row(item)!, EditorKey.Right, () =>
        {
            double horizontalOffset = view.HorizontalScrollBar.Offset;
            Assert.That(horizontalOffset, Is.Zero.Within(0.001),
                $"ListView moved horizontally after ScrollChanged moved focus; offset is {horizontalOffset}.");
        });
    }

    // Super bypasses extended selection even on a hosted ListBox. Win32 also sets the shortcut flag.
    [TestCase(false, TestName = "ListBoxDownDoesNotSelectAfterScrollRefreshMovesFocus")]
    [TestCase(true, TestName = "ListBoxSuperDownDoesNotSelectAfterScrollRefreshMovesFocus")]
    public void ListBoxDownDoesNotSelectAfterScrollRefreshMovesFocus(bool super)
    {
        var list = new ListBox();
        var firstItem = new ListItem("First");
        list.AddItem(firstItem);
        list.AddItem(new ListItem("Second"));
        list.SelectedItem = firstItem;
        AssertScrollRefreshMovesFocusBeforeKey(list, list.Row(firstItem)!, EditorKey.Down, () =>
        {
            string? selectedText = list.SelectedItem?.Text;
            Assert.That(selectedText, Is.EqualTo(firstItem.Text),
                $"ListBox handled Down after ScrollChanged moved focus; selected text was '{selectedText}'.");
        }, super);
    }

    private static void AssertScrollRefreshMovesFocusBeforeKey(UiElement owner, Control originalTarget,
        EditorKey staleKey, Action assertUnchanged, bool super = false)
    {
        using var root = new UiRoot();
        var refreshViewport = new ScrollViewport();
        refreshViewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        refreshViewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        var refreshContent = new UiElement();
        refreshContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var spacer = new UiElement();
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(200));
        refreshContent.AddChild(spacer);
        refreshViewport.AddChild(refreshContent);
        var successor = new TextBox { Text = "Search" };
        root.AddChild(owner);
        root.AddChild(refreshViewport);
        root.AddChild(successor);

        var hostViewport = new LogicalBounds(0, 0, 400, 600);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(hostViewport);
        Assert.That(refreshViewport.MaximumScrollOffsetY, Is.GreaterThan(0));
        if (owner is ListView view)
        {
            Assert.That(view.HorizontalScrollBar.HasScrollableRange, Is.True);
            Assert.That(view.HorizontalScrollBar.Offset, Is.Zero.Within(0.001));
        }
        Assert.That(coordinator.SetKeyboardTarget(originalTarget), Is.True);
        coordinator.SetKeyboardFocus(true);
        successor.Select(0, 0);
        Assert.That(refreshViewport.Offset, Is.Zero.Within(0.001));

        int scrollChanges = 0;
        bool focusRequestAccepted = false;
        refreshViewport.ScrollChanged += (_, _) =>
        {
            scrollChanges++;
            focusRequestAccepted = coordinator.TryRequestFocus(successor, static () => true);
        };

        refreshViewport.ScrollTo(12);
        Assert.That(coordinator.HandleFocusedKey(staleKey, repeat: false, shift: false, control: false,
            alt: false, super: super, shortcut: super), Is.True);
        coordinator.Update(hostViewport);

        Assert.Multiple(() =>
        {
            Assert.That(scrollChanges, Is.EqualTo(1));
            Assert.That(focusRequestAccepted, Is.True);
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(successor));
            Assert.That(refreshViewport.Offset, Is.EqualTo(12).Within(0.001));
            Assert.That(coordinator.TryGetDisplayPlacement(originalTarget, out _, out _, requireEnabled: false), Is.True);
            assertUnchanged();
            Assert.That(successor.CaretIndex, Is.Zero, "The stale key must not also reach the successor field.");
        });

        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(successor.CaretIndex, Is.EqualTo(1), "A fresh key must reach the successor field.");
    }

    [Test]
    public void ListViewApplicationSelectionStartsKeyboardNavigationAtItsFirstRow()
    {
        using var root = new UiRoot();
        var view = new ListView([new ListViewColumn("Name", 120)]);
        ListViewItem[] items = Enumerable.Range(0, 3)
            .Select(index => new ListViewItem([$"row {index}"]))
            .ToArray();
        foreach (ListViewItem item in items) view.AddItem(item);
        view.SelectionMode = ListViewSelectionMode.Extended;
        var search = new TextBox();
        root.AddChild(view);
        root.AddChild(search);
        ControlPlacement[] placements =
        [
            new(view.Header, new(0, 0, 160, 28)),
            .. items.Select((item, index) => new ControlPlacement(view.Row(item)!, new(0, 28 + index * 28, 160, 28))),
            new(view.HorizontalScrollBar, new(0, 286, 160, 14)),
            new(search, new(180, 0, 160, 28))
        ];
        using ControlCoordinator coordinator = new(placements, null, () => { }, root: root);
        coordinator.Update(Viewport, _ => placements);

        Assert.That(coordinator.SetKeyboardTarget(view.Row(items[0])!), Is.True);
        coordinator.SetKeyboardFocus(true);
        view.SetSelectedItems([items[2], items[1]]);
        coordinator.Update(Viewport, _ => placements);

        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(view.Row(items[1])));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(view.SelectedItem, Is.SameAs(items[2]));

        Assert.That(coordinator.SetKeyboardTarget(view.Row(items[0])!), Is.True);
        coordinator.SetKeyboardFocus(true);
        view.SelectedItem = items[1];
        coordinator.Update(Viewport, _ => placements);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(view.Row(items[1])));

        Assert.That(coordinator.SetKeyboardTarget(view.Row(items[0])!), Is.True);
        coordinator.SetKeyboardFocus(true);
        view.SetSelectedItems([items[2], items[1]]);
        coordinator.Update(Viewport, _ => placements);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: true, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(view.SelectedItems, Is.EqualTo(new[] { items[1], items[2] }));

        int selectionChanges = 0;
        view.SelectionChanged += (_, _) => selectionChanges++;
        Assert.That(coordinator.SetKeyboardTarget(view.Row(items[1])!), Is.True);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Down, repeat: false, shift: false, control: true,
            alt: false, super: false, shortcut: false), Is.True);
        UiElement focusedAfterControlNavigation = coordinator.CaptureKeyboardFocus().Control!;
        int changesAfterControlNavigation = selectionChanges;
        view.SetSelectedItems([items[1], items[2]]);
        coordinator.Update(Viewport, _ => placements);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(focusedAfterControlNavigation));
        Assert.That(selectionChanges, Is.EqualTo(changesAfterControlNavigation));

        search.Text = "keep typing here";
        view.SelectionChanged += (_, _) =>
        {
            Assert.That(coordinator.SetKeyboardTarget(search), Is.True);
            coordinator.SetKeyboardFocus(true);
        };
        view.SetSelectedItems([items[0], items[1]]);
        coordinator.Update(Viewport, _ => placements);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(search));
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Right, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        search.ReplaceSelection("!");
        Assert.That(search.Text, Is.EqualTo("keep typing here!"));
    }

    [Test]
    public void TreeViewLabelEditRaisesProposalWithoutChangingNodeAndKeepsRepeatedDraft()
    {
        var node = new TreeNode("Original", "node");
        using var fixture = new TreeHarness(node);
        fixture.Tree.LabelEdit = true;
        fixture.Tree.SelectedNode = node;
        fixture.Focus(node);
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);

        TextBox editor = fixture.Tree.ActiveLabelEditor!;
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        fixture.Coordinator.Update(new LogicalBounds(0, 0, 520, 300));
        Assert.That(fixture.Coordinator.GetContentBounds(editor).Width,
            Is.EqualTo(fixture.Coordinator.GetContentBounds(fixture.Tree.Caption(node)!).Width));
        Assert.That(editor.SelectionStart, Is.Zero);
        Assert.That(editor.SelectionLength, Is.EqualTo("Original".Length));
        editor.ReplaceSelection("Renamed");
        Assert.That(fixture.Tree.BeginLabelEdit(node), Is.True);
        Assert.That(fixture.Tree.ActiveLabelEditor, Is.SameAs(editor));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("Renamed"));

        var proposals = new List<TreeViewLabelEditRequestedEventArgs>();
        fixture.Tree.LabelEditRequested += (_, args) => proposals.Add(args);
        var plainSubmit = new NativeTextBoxSubmitIntent(IsRepeat: false, Shift: false, Control: false,
            Alt: false, Super: false, LevelThree: false);
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Enter, out bool defaultActionEligible,
            repeat: false, shift: false, control: false, alt: false, super: false, shortcut: false,
            nativeSubmitIntent: plainSubmit), Is.True);
        Assert.That(defaultActionEligible, Is.False,
            "TreeView consumes label-edit Enter before the form can offer its default action.");

        Assert.That(proposals, Has.Count.EqualTo(1));
        Assert.That(proposals[0].Node, Is.SameAs(node));
        Assert.That(proposals[0].OriginalText, Is.EqualTo("Original"));
        Assert.That(proposals[0].ProposedText, Is.EqualTo("Renamed"));
        Assert.That(node.Text, Is.EqualTo("Original"));
        Assert.That(fixture.Tree.ActiveLabelEditor, Is.Null);
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Tree.Caption(node)));
    }

    [Test]
    public void TreeViewLabelEditGeometryRollsBackWhenLaterCandidatePreparationFails()
    {
        var node = new TreeNode("Original", "node");
        using var fixture = new TreeHarness(node);
        fixture.Tree.LabelEdit = true;
        fixture.Tree.SelectedNode = node;
        fixture.Focus(node);
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);

        TextBox editor = fixture.Tree.ActiveLabelEditor!;
        editor.ReplaceSelection("Renamed draft");
        fixture.Update();
        Button caption = fixture.Tree.Caption(node)!;
        Assert.That(editor.LocalStyle.TryGet(LayoutProperties.Width, out LayoutLength originalEditorWidth), Is.True);
        Assert.That(fixture.Root.TryGetLayoutBounds(editor, out LayoutBox originalEditorLayout), Is.True);
        Assert.That(fixture.Root.TryGetLayoutBounds(caption, out LayoutBox originalCaptionLayout), Is.True);

        var failure = new InvalidOperationException("controlled later candidate failure");
        var probe = new LabelEditLayoutFailureProbe(editor, originalEditorWidth, failure) { Armed = true };
        probe.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        fixture.Root.AddChild(probe);
        double widenedCaption = originalCaptionLayout.ContentBox.Width + 40;
        caption.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(widenedCaption));
        LogicalBounds resizedViewport = new(0, 0, Viewport.Width + 40, Viewport.Height + 20);

        InvalidOperationException observed = Assert.Throws<InvalidOperationException>(
            () => fixture.Coordinator.Update(resizedViewport))!;
        Assert.That(observed, Is.SameAs(failure));
        Assert.That(probe.SawChangedEditorWidth, Is.True);
        Assert.That(editor.LocalStyle.TryGet(LayoutProperties.Width, out LayoutLength retainedEditorWidth), Is.True);
        Assert.That(retainedEditorWidth, Is.EqualTo(originalEditorWidth));
        Assert.That(fixture.Root.TryGetLayoutBounds(editor, out LayoutBox retainedEditorLayout), Is.True);
        Assert.That(retainedEditorLayout, Is.EqualTo(originalEditorLayout));
        Assert.That(fixture.Root.TryGetLayoutBounds(caption, out LayoutBox retainedCaptionLayout), Is.True);
        Assert.That(retainedCaptionLayout, Is.EqualTo(originalCaptionLayout));
        Assert.That(editor.Text, Is.EqualTo("Renamed draft"));
        Assert.That(fixture.Tree.ActiveLabelEditor, Is.SameAs(editor));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));

        fixture.Coordinator.Update(resizedViewport);

        Assert.That(editor.LocalStyle.TryGet(LayoutProperties.Width, out LayoutLength resizedEditorWidth), Is.True);
        Assert.That(resizedEditorWidth, Is.Not.EqualTo(originalEditorWidth));
        Assert.That(fixture.Root.TryGetLayoutBounds(editor, out LayoutBox resizedEditorLayout), Is.True);
        Assert.That(resizedEditorLayout.ContentBox.Width, Is.GreaterThan(originalEditorLayout.ContentBox.Width));
        Assert.That(fixture.Root.TryGetLayoutBounds(caption, out LayoutBox resizedCaptionLayout), Is.True);
        Assert.That(resizedCaptionLayout.ContentBox.Width, Is.GreaterThan(originalCaptionLayout.ContentBox.Width));
        Assert.That(editor.Text, Is.EqualTo("Renamed draft"));
        Assert.That(fixture.Tree.ActiveLabelEditor, Is.SameAs(editor));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
    }

    [Test]
    public void TreeViewLabelEditSubmitCallbackCanChooseAnotherSelectionAndFocus()
    {
        var node = new TreeNode("Original", "node");
        using var fixture = new TreeHarness(node);
        var other = new TreeNode("Other", "other");
        fixture.Tree.AddNode(other);
        fixture.Update();
        fixture.Tree.LabelEdit = true;
        fixture.Tree.SelectedNode = node;
        fixture.Focus(node);
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Tree.ActiveLabelEditor));
        fixture.Tree.LabelEditRequested += (_, _) => fixture.Tree.SelectedNode = other;

        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);

        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(other));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Tree.Caption(other)));
    }

    [Test]
    public void TreeViewLabelEditCancelsWhenNodeTextChangesOutsideTheEditor()
    {
        var node = new TreeNode("Original", "node");
        using var fixture = new TreeHarness(node);
        fixture.Tree.LabelEdit = true;
        fixture.Tree.SelectedNode = node;
        fixture.Focus(node);
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        TextBox editor = fixture.Tree.ActiveLabelEditor!;
        editor.ReplaceSelection("Unsaved draft");

        node.Text = "Changed elsewhere";

        Assert.That(fixture.Tree.ActiveLabelEditor, Is.Null);
        Assert.That(fixture.Tree.Caption(node)!.Caption, Is.EqualTo("Changed elsewhere"));
        Assert.That(editor.IsDisposed, Is.True);
    }

    [Test]
    public void TreeViewBeginLabelEditFromRenameButtonFocusesTextAndLeavesCheckMarkerClickable()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/nWQAAAAASUVORK5CYII=");
        using var stream = new MemoryStream(png, writable: false);
        RasterImage icon = RasterImage.LoadPng(stream);
        var rootNode = new TreeNode("Root", "root") { IsExpanded = true };
        rootNode.AddNode(new TreeNode("Before one", "before-one"));
        rootNode.AddNode(new TreeNode("Before two", "before-two"));
        var node = new TreeNode("Original", "node") { Icon = icon };
        rootNode.AddNode(node);
        for (int index = 0; index < 14; index++) rootNode.AddNode(new TreeNode($"Later {index}"));
        using var fixture = new TreeHarness(rootNode);
        var rename = new Button("Rename");
        rename.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        fixture.Root.AddChild(rename);
        fixture.Tree.CheckBoxes = true;
        fixture.Tree.LabelEdit = true;
        fixture.Tree.ViewportStyle.Set(LayoutProperties.PaddingLeft, 4d);
        fixture.Tree.ViewportStyle.Set(LayoutProperties.PaddingRight, 4d);
        fixture.Tree.SelectedNode = node;
        fixture.Tree.ScrollViewport.ScrollTo(48);
        fixture.Update();
        Assert.That(fixture.Tree.ScrollViewport.Offset, Is.GreaterThan(0));
        fixture.Coordinator.SetKeyboardFocus(true);
        Assert.That(fixture.Coordinator.SetKeyboardTarget(rename), Is.True);

        Assert.That(fixture.Tree.BeginLabelEdit(node), Is.True);

        TextBox editor = fixture.Tree.ActiveLabelEditor!;
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        Assert.That(fixture.Tree.Caption(node)!.IsTabStop, Is.False);
        Assert.That(editor.IsTabStop, Is.True);
        Assert.That(fixture.Coordinator.TryGetDisplayPlacement(editor, out LogicalBounds editorBounds,
            out _, requireEnabled: false), Is.True);
        Assert.That(editorBounds.Contains(fixture.MarkerPoint(node).X, fixture.MarkerPoint(node).Y), Is.False);
        Button caption = fixture.Tree.Caption(node)!;
        var captionDrawing = (ButtonDrawing)caption.CaptureDrawing();
        Assert.That(captionDrawing.Icon, Is.Not.Null);
        Assert.That(captionDrawing.IconSlotReserved, Is.True);
        AssertEditorMatchesCaption(fixture, caption, editor);

        LogicalBounds captionBeforeViewportChange = fixture.Coordinator.GetContentBounds(caption);
        LogicalBounds editorBeforeViewportChange = fixture.Coordinator.GetContentBounds(editor);
        caption.LocalStyle.Set(LayoutProperties.Width,
            LayoutLength.Pixels(captionBeforeViewportChange.Width + 40));
        fixture.Tree.ScrollViewport.ScrollTo(72);
        fixture.Tree.ViewportStyle.Set(LayoutProperties.PaddingLeft, 12d);
        fixture.Tree.ViewportStyle.Set(LayoutProperties.PaddingRight, 16d);
        fixture.Update();
        LogicalBounds captionAfterViewportChange = fixture.Coordinator.GetContentBounds(caption);
        LogicalBounds editorAfterViewportChange = fixture.Coordinator.GetContentBounds(editor);
        (double markerX, double markerY) = fixture.MarkerPoint(node);
        Assert.That(editorAfterViewportChange.X, Is.Not.EqualTo(editorBeforeViewportChange.X));
        Assert.That(editorAfterViewportChange.Y, Is.Not.EqualTo(editorBeforeViewportChange.Y));
        Assert.That(captionAfterViewportChange.Width, Is.GreaterThan(captionBeforeViewportChange.Width));
        Assert.That(editorAfterViewportChange.Width, Is.GreaterThan(editorBeforeViewportChange.Width));
        Assert.That(editorAfterViewportChange.Contains(markerX, markerY), Is.False);
        AssertEditorMatchesCaption(fixture, caption, editor);

        editor.ReplaceSelection("Renamed");
        bool proposed = false;
        fixture.Tree.LabelEditRequested += (_, e) =>
        {
            proposed = true;
            Assert.That(e.ProposedText, Is.EqualTo("Renamed"));
        };
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Enter, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(proposed, Is.True);
    }

    private static void AssertEditorMatchesCaption(TreeHarness fixture, Button caption, TextBox editor)
    {
        LogicalBounds captionContent = fixture.Coordinator.GetContentBounds(caption);
        LogicalBounds editorContent = fixture.Coordinator.GetContentBounds(editor);
        var drawing = (ButtonDrawing)caption.CaptureDrawing();
        double textOffset = drawing.GetCaptionTextOffset(captionContent.Width);

        Assert.That(editorContent.X, Is.EqualTo(captionContent.X + textOffset).Within(0.001));
        Assert.That(editorContent.Y, Is.EqualTo(captionContent.Y).Within(0.001));
        Assert.That(editorContent.Width, Is.EqualTo(Math.Max(1, captionContent.Width - textOffset)).Within(0.001));
        Assert.That(editorContent.Height, Is.EqualTo(captionContent.Height).Within(0.001));
    }

    [Test]
    public void TreeViewBeginLabelEditPreservesReentrantEditorAndDraft()
    {
        var node = new TreeNode("Original", "node");
        using var fixture = new TreeHarness(node);
        var other = new TreeNode("Other", "other");
        fixture.Tree.AddNode(other);
        var rename = new Button("Rename");
        rename.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        fixture.Root.AddChild(rename);
        fixture.Tree.LabelEdit = true;
        fixture.Update();
        fixture.Coordinator.SetKeyboardFocus(true);
        Assert.That(fixture.Coordinator.SetKeyboardTarget(rename), Is.True);

        bool started = false;
        fixture.Tree.SelectionChanged += (_, e) =>
        {
            if (started || !ReferenceEquals(e.NewNode, node)) return;
            started = true;
            Assert.That(fixture.Tree.BeginLabelEdit(node), Is.True);
        };

        Assert.That(fixture.Tree.BeginLabelEdit(node), Is.True);

        TextBox editor = fixture.Tree.ActiveLabelEditor!;
        Assert.That(started, Is.True);
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        editor.ReplaceSelection("Draft");
        Assert.That(fixture.Tree.BeginLabelEdit(node), Is.True);
        Assert.That(fixture.Tree.ActiveLabelEditor, Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("Draft"));
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
    }

    [Test]
    public void TreeViewLabelEditTabCancelsDraftAndKeepsNextControlFocused()
    {
        var node = new TreeNode("Original", "node");
        using var fixture = new TreeHarness(node);
        var destination = new Button { Caption = "Next" };
        destination.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        fixture.Root.AddChild(destination);
        fixture.Update();
        fixture.Tree.LabelEdit = true;
        fixture.Tree.SelectedNode = node;
        fixture.Focus(node);
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        TextBox editor = fixture.Tree.ActiveLabelEditor!;
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        Assert.That(editor.ResolveFocusedInputOwner(), Is.SameAs(fixture.Tree));
        editor.ReplaceSelection("Draft");

        Assert.That(fixture.Coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, isRepeat: false, shift: false,
            control: false, alt: false, super: false), Is.True);

        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(destination));
        Assert.That(fixture.Tree.ActiveLabelEditor, Is.Null);
        Assert.That(editor.IsDisposed, Is.True);
        Assert.That(node.Text, Is.EqualTo("Original"));
    }

    [Test]
    public void TreeViewLabelEditEscapeCancelsDraftWithoutSubmitting()
    {
        var node = new TreeNode("Original", "node");
        using var fixture = new TreeHarness(node);
        fixture.Tree.LabelEdit = true;
        fixture.Tree.SelectedNode = node;
        fixture.Focus(node);
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.F2, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        TextBox editor = fixture.Tree.ActiveLabelEditor!;
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        editor.ReplaceSelection("Draft");
        int proposals = 0;
        fixture.Tree.LabelEditRequested += (_, _) => proposals++;

        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Escape, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);

        Assert.That(fixture.Tree.ActiveLabelEditor, Is.Null);
        Assert.That(editor.IsDisposed, Is.True);
        Assert.That(node.Text, Is.EqualTo("Original"));
        Assert.That(proposals, Is.Zero);
        Assert.That(fixture.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(fixture.Tree.Caption(node)));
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

        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Left, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
        Assert.That(branch.IsExpanded, Is.False);
        Assert.That(fixture.Tree.SelectedNode, Is.SameAs(branch));
        Assert.That(fixture.Coordinator.HandleFocusedKey(EditorKey.Left, repeat: false, shift: false, control: false,
            alt: false, super: false, shortcut: false), Is.True);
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
    public void ListViewManualCheckboxWithoutHostBoundsCanToggle()
    {
        using var root = new UiRoot();
        var view = new ListView([new ListViewColumn("Name", 120), new ListViewColumn("Value", 100)])
        {
            CheckBoxes = true
        };
        var item = new ListViewItem(["item", "value"]);
        view.AddItem(item);
        root.AddChild(view);
        ControlPlacement[] placements =
        [
            new(view.Header, new(0, 0, 220, 28)),
            new(view.Row(item)!, new(0, 28, 220, 28)),
            new(view.HorizontalScrollBar, new(0, 286, 220, 14))
        ];
        using var coordinator = new ControlCoordinator(placements, null, static () => { }, root);

        Assert.That(coordinator.HasInputHostViewport, Is.False);
        Assert.That(coordinator.PointerPressed(12, 38), Is.True);
        coordinator.PointerReleased(12, 38);

        Assert.That(item.IsChecked, Is.True);
        Assert.That(view.SelectedItem, Is.SameAs(item));
    }

    [Test]
    public void ListViewCheckboxHoverPriceChangeDoesNotVetoBetaMarkerPress()
    {
        using var root = new UiRoot();
        var view = new ListView([new ListViewColumn("Name", 120), new ListViewColumn("Value", 100)])
        {
            CheckBoxes = true
        };
        var alpha = new ListViewItem(["alpha", "one"]);
        var beta = new ListViewItem(["beta", "two"]);
        view.AddItem(alpha);
        view.AddItem(beta);
        view.SelectedItem = alpha;
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(84));
        root.AddChild(view);
        ListViewRow betaRow = view.Row(beta)!;
        bool changedPrice = false;
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText,
            classifiedChanged: (node, kind) =>
            {
                if (changedPrice || !ReferenceEquals(node, betaRow) || kind != UiChangeKind.State || !betaRow.IsHovered)
                    return;
                changedPrice = true;
                alpha.SetCellText(1, "price updated during marker hover");
            });
        coordinator.Update(Viewport);
        int checkedEvents = 0;
        view.ItemCheckedChanged += (_, args) =>
        {
            if (ReferenceEquals(args.Item, beta)) checkedEvents++;
        };

        (double markerX, double markerY) = DisplayCollectionPoint(coordinator, betaRow, 10);
        Assert.That(coordinator.PointerPressed(markerX, markerY), Is.True);
        coordinator.PointerReleased(markerX, markerY);

        Assert.That(changedPrice, Is.True);
        Assert.That(alpha.Cells[1], Is.EqualTo("price updated during marker hover"));
        Assert.That(view.SelectedItem, Is.SameAs(beta));
        Assert.That(beta.IsChecked, Is.True);
        Assert.That(checkedEvents, Is.EqualTo(1));
    }

    [TestCase("price")]
    [TestCase("scroll-price")]
    [TestCase("replacement")]
    [TestCase("host-change")]
    [TestCase("scroll-close")]
    [TestCase("scroll-throw")]
    public void ListViewCheckboxSelectionCallbackKeepsOriginalTargetAfterReveal(string change)
    {
        using var root = new UiRoot();
        var viewport = new ScrollViewport();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var spacer = new UiElement();
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        var view = new ListView([new ListViewColumn("Name", 120), new ListViewColumn("Value", 100)])
        {
            CheckBoxes = true
        };
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(84));
        var alpha = new ListViewItem(["alpha", "one"]);
        var beta = new ListViewItem(["beta", "two"]);
        var replacement = new ListViewItem(["replacement", "new"]);
        view.AddItem(alpha);
        view.AddItem(beta);
        view.SelectedItem = alpha;
        content.AddChild(spacer);
        content.AddChild(view);
        viewport.AddChild(content);
        root.AddChild(viewport);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(Viewport);
        viewport.ScrollTo(26);
        coordinator.Update(Viewport);

        Assert.That(viewport.Offset, Is.EqualTo(26).Within(0.001));
        ListViewRow betaRow = view.Row(beta)!;
        Assert.That(coordinator.TryGetDisplayPlacement(betaRow, out LogicalBounds initialDisplay, out LogicalBounds initialClip), Is.True);
        LogicalBounds contentBounds = coordinator.GetContentBounds(betaRow);
        double markerOffset = Math.Min(20, Math.Min(contentBounds.Width, contentBounds.Height)) / 2;
        (double pointerX, double pointerY) = DisplayCollectionPoint(coordinator, betaRow, markerOffset);
        Assert.That(initialDisplay.Contains(pointerX, pointerY) && initialClip.Contains(pointerX, pointerY), Is.True,
            "The marker centre is visible while the original row still needs reveal.");
        Assert.That(initialDisplay.Bottom, Is.GreaterThan(initialClip.Bottom));

        bool priceChangedDuringReveal = false;
        if (change == "scroll-price")
            viewport.ScrollChanged += (_, _) =>
            {
                if (priceChangedDuringReveal || viewport.Offset <= 26) return;
                priceChangedDuringReveal = true;
                alpha.SetCellText(1, "price updated");
            };
        var scrollFailure = new InvalidOperationException("Live scroll handler failure.");
        if (change is "scroll-close" or "scroll-throw")
            viewport.ScrollChanged += (_, args) =>
            {
                if (args.Current.OffsetY <= 26) return;
                if (change == "scroll-close") coordinator.Dispose();
                else throw scrollFailure;
            };

        var eventOrder = new List<string>();
        var checkedItems = new List<(ListViewItem Item, bool OldValue, bool NewValue)>();
        view.SelectionChanged += (_, args) =>
        {
            eventOrder.Add("selection");
            if (!ReferenceEquals(args.NewItem, beta)) return;

            if (change == "price")
                alpha.SetCellText(1, "price updated");
            else if (change == "replacement")
            {
                view.RemoveItem(beta);
                view.AddItem(replacement);
            }
            else if (change == "host-change")
                coordinator.Update(new LogicalBounds(0, 0, 410, 300));
        };
        view.ItemCheckedChanged += (_, args) =>
        {
            checkedItems.Add((args.Item, args.OldValue, args.NewValue));
            eventOrder.Add("checked");
        };

        Assert.That(coordinator.PointerPressed(pointerX, pointerY), Is.True);
        if (change == "scroll-close")
            Assert.DoesNotThrow(() => coordinator.PointerReleased(pointerX, pointerY));
        else if (change == "scroll-throw")
        {
            InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() =>
                coordinator.PointerReleased(pointerX, pointerY))!;
            Assert.That(thrown, Is.SameAs(scrollFailure));
        }
        else
            coordinator.PointerReleased(pointerX, pointerY);

        if (change is "scroll-close" or "scroll-throw")
        {
            Assert.That(beta.IsChecked, Is.False);
            Assert.That(checkedItems, Is.Empty);
            Assert.That(eventOrder, Is.Empty);
            return;
        }

        if (change != "host-change")
            Assert.That(viewport.Offset, Is.GreaterThan(26), "The original clipped row is revealed before selection callbacks.");
        if (change is "price" or "scroll-price")
        {
            if (change == "scroll-price") Assert.That(priceChangedDuringReveal, Is.True);
            Assert.That(view.SelectedItem, Is.SameAs(beta));
            Assert.That(beta.IsChecked, Is.True,
                "An unrelated price edit must not veto the original marker check after reveal.");
            Assert.That(alpha.Cells[1], Is.EqualTo("price updated"));
            Assert.That(checkedItems, Is.EqualTo(new[] { (beta, false, true) }));
            Assert.That(eventOrder, Is.EqualTo(new[] { "selection", "checked" }));

            Assert.That(coordinator.SetKeyboardTarget(betaRow), Is.True);
            coordinator.SetKeyboardFocus(true);
            coordinator.SpacePressed(isRepeat: false, control: false, alt: false, super: false);
            coordinator.SpaceReleased();

            Assert.That(beta.IsChecked, Is.False);
            Assert.That(checkedItems, Is.EqualTo(new[] { (beta, false, true), (beta, true, false) }));
            Assert.That(eventOrder, Is.EqualTo(new[] { "selection", "checked", "checked" }));
        }
        else if (change == "host-change")
        {
            Assert.That(view.SelectedItem, Is.SameAs(beta));
            Assert.That(beta.IsChecked, Is.False);
            Assert.That(checkedItems, Is.Empty);
            Assert.That(eventOrder, Is.EqualTo(new[] { "selection" }));
            Assert.That(coordinator.HasInputHostViewport, Is.True);
            Assert.That(coordinator.InputHostViewport.Width, Is.EqualTo(410));
        }
        else
        {
            Assert.That(view.SelectedItem, Is.SameAs(alpha), "Removal selects the existing neighbouring row.");
            Assert.That(view.Items, Does.Contain(replacement));
            Assert.That(beta.IsChecked, Is.False);
            Assert.That(replacement.IsChecked, Is.False);
            Assert.That(checkedItems, Is.Empty);
            Assert.That(eventOrder, Is.EqualTo(new[] { "selection", "selection" }));
        }
    }

    [Test]
    public void ListViewCheckboxRevealUsesFractionalNestedOffsetsAndIndependentClips()
    {
        using var root = new UiRoot();
        var outer = new ScrollViewport();
        outer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        outer.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var outerContent = new UiElement();
        outerContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var outerSpace = new UiElement();
        outerSpace.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outerSpace.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(12.25));
        var inner = new ScrollViewport();
        inner.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        inner.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(48));
        inner.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var innerContent = new UiElement();
        innerContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var innerSpace = new UiElement();
        innerSpace.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        innerSpace.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20.75));
        var view = new ListView([new ListViewColumn("Name", 120), new ListViewColumn("Value", 100)])
        {
            CheckBoxes = true
        };
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(84));
        var alpha = new ListViewItem(["alpha", "one"]);
        var beta = new ListViewItem(["beta", "two"]);
        view.AddItem(alpha);
        view.AddItem(beta);
        view.SelectedItem = alpha;
        innerContent.AddChild(innerSpace);
        innerContent.AddChild(view);
        inner.AddChild(innerContent);
        outerContent.AddChild(outerSpace);
        outerContent.AddChild(inner);
        outer.AddChild(outerContent);
        root.AddChild(outer);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(Viewport);
        outer.ScrollTo(4.25);
        inner.ScrollTo(51);
        coordinator.Update(Viewport);
        Assert.That(outer.Offset, Is.EqualTo(4.25).Within(0.001));
        Assert.That(inner.Offset, Is.EqualTo(51).Within(0.001));

        ListViewRow betaRow = view.Row(beta)!;
        (double pointerX, double pointerY) = DisplayCollectionPoint(coordinator, betaRow, 10);
        Assert.That(coordinator.TryGetDisplayPlacement(betaRow, out LogicalBounds display, out LogicalBounds clip), Is.True);
        Assert.That(display.Contains(pointerX, pointerY) && clip.Contains(pointerX, pointerY), Is.True,
            $"The marker point must remain visible before reveal; display={display}, clip={clip}, point=({pointerX}, {pointerY}).");
        Assert.That(display.Bottom, Is.GreaterThan(clip.Bottom), "The original row needs reveal through both clips.");
        int checkedEvents = 0;
        view.ItemCheckedChanged += (_, args) =>
        {
            if (ReferenceEquals(args.Item, beta)) checkedEvents++;
        };

        Assert.That(coordinator.PointerPressed(pointerX, pointerY), Is.True);
        coordinator.PointerReleased(pointerX, pointerY);

        Assert.That(inner.Offset, Is.EqualTo(56.75).Within(0.001),
            $"Nested reveal should advance the inner owner; inner={inner.Offset}, outer={outer.Offset}, checked={beta.IsChecked}.");
        Assert.That(outer.Offset, Is.EqualTo(10.25).Within(0.001));
        Assert.That(beta.IsChecked, Is.True);
        Assert.That(view.SelectedItem, Is.SameAs(beta));
        Assert.That(checkedEvents, Is.EqualTo(1));
        Assert.That(coordinator.TryGetDisplayPlacement(betaRow, out display, out clip), Is.True);
        Assert.That(display.Bottom, Is.LessThanOrEqualTo(clip.Bottom + 0.001));
    }

    [TestCase("disabled")]
    [TestCase("already checked")]
    public void ListViewCheckboxSelectionCallbackDoesNotCheckAnInvalidOrAlreadyChangedTarget(string change)
    {
        using var fixture = new ListViewHarness();
        fixture.View.CheckBoxes = true;
        fixture.View.SelectedItem = fixture.Alpha;
        ListViewRow betaRow = fixture.View.Row(fixture.Beta)!;
        var checkedItems = new List<(ListViewItem Item, bool OldValue, bool NewValue)>();
        fixture.View.SelectionChanged += (_, args) =>
        {
            if (!ReferenceEquals(args.NewItem, fixture.Beta)) return;

            if (change == "disabled")
                betaRow.IsEnabled = false;
            else
                fixture.Beta.IsChecked = true;
        };
        fixture.View.ItemCheckedChanged += (_, args) =>
            checkedItems.Add((args.Item, args.OldValue, args.NewValue));

        Assert.That(fixture.Coordinator.PointerPressed(12, 66), Is.True);
        fixture.Coordinator.PointerReleased(12, 66);

        if (change == "disabled")
        {
            Assert.That(betaRow.IsEnabled, Is.False);
            Assert.That(fixture.Beta.IsChecked, Is.False);
            Assert.That(checkedItems, Is.Empty);
        }
        else
        {
            Assert.That(fixture.Beta.IsChecked, Is.True);
            Assert.That(checkedItems, Is.EqualTo(new[] { (fixture.Beta, false, true) }),
                "The application check is the only toggle; release must not reverse it.");
        }
    }

    [Test]
    public void TransformedListViewCheckboxUsesSourceCoordinatesAtPressAndRelease()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var view = new ListView([new ListViewColumn("Name", 120), new ListViewColumn("Value", 100)])
        {
            CheckBoxes = true
        };
        view.AddItem(new ListViewItem(["alpha", "one"]));
        var beta = new ListViewItem(["beta", "two"]);
        view.AddItem(beta);
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(84));
        view.LocalStyle.Set(LayoutProperties.MarginLeft, 140d);
        view.LocalStyle.Set(StyleProperties.Transform, new TransformList(
            TransformOperation.Translate(TransformLength.Pixels(-100), TransformLength.Pixels(0))));
        root.AddChild(view);
        using var coordinator = new ControlCoordinator(root, () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 100, 300));
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryGetDisplayPlacement(view, out LogicalBounds displayedView, out LogicalBounds displayedClip),
            Is.True);
        Assert.That(displayedView.Contains(52, 66) && displayedClip.Contains(52, 66), Is.True,
            $"Expected the displayed checkbox point inside the view and host clip; view={displayedView}, clip={displayedClip}.");

        Assert.That(coordinator.PointerPressed(152, 66), Is.False,
            "The source marker is outside the host viewport even though it is valid source geometry.");
        Assert.That(coordinator.PointerPressed(52, 66), Is.True,
            "The transformed marker is inside the host viewport and must toggle.");
        coordinator.PointerReleased(52, 66);

        Assert.That(beta.IsChecked, Is.True);
        Assert.That(view.SelectedItem, Is.SameAs(beta));
    }

    [Test]
    public void ListViewCheckboxPressCleanupMovingMarkerRejectsCheck()
    {
        using var root = new UiRoot();
        var view = new ListView([new ListViewColumn("Name", 120), new ListViewColumn("Value", 100)])
        {
            CheckBoxes = true
        };
        var alpha = new ListViewItem(["alpha", "one"]);
        var beta = new ListViewItem(["beta", "two"]);
        view.AddItem(alpha);
        view.AddItem(beta);
        view.SelectedItem = alpha;
        SetCollectionTransform(view, 1.5, -66);
        root.AddChild(view);
        ListViewRow row = view.Row(beta)!;
        row.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        bool watchPressedClear = false;
        bool movedAfterPressCleanup = false;
        int checkedEvents = 0;
        view.ItemCheckedChanged += (_, _) => checkedEvents++;
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText,
            classifiedChanged: (node, kind) =>
            {
                if (!watchPressedClear || movedAfterPressCleanup || !ReferenceEquals(node, row) ||
                    kind != UiChangeKind.State || row.IsPressed)
                    return;

                movedAfterPressCleanup = true;
                row.LocalStyle.Set(LayoutProperties.PaddingLeft, 32d);
            });
        coordinator.Update(Viewport);
        LogicalBounds content = coordinator.GetContentBounds(row);
        double markerOffset = Math.Min(20, Math.Min(content.Width, content.Height)) / 2;
        (double pointerX, double pointerY) = DisplayCollectionPoint(coordinator, row, markerOffset);
        Assert.That(coordinator.TryGetDisplayPlacement(row, out LogicalBounds initialDisplay, out LogicalBounds initialClip), Is.True);
        Assert.That(initialDisplay.Contains(pointerX, pointerY) && initialClip.Contains(pointerX, pointerY), Is.True);
        int selections = 0;
        view.SelectionChanged += (_, _) => selections++;

        Assert.That(coordinator.PointerPressed(pointerX, pointerY), Is.True);
        watchPressedClear = true;
        coordinator.PointerReleased(pointerX, pointerY);
        coordinator.Update(Viewport);

        Assert.That(movedAfterPressCleanup, Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(row, out LogicalBounds releasedDisplay, out LogicalBounds releasedClip), Is.True);
        Assert.That(releasedDisplay.Contains(pointerX, pointerY) && releasedClip.Contains(pointerX, pointerY), Is.True,
            "The release point remains inside the original row.");
        (double currentMarkerX, double currentMarkerY) = DisplayCollectionPoint(coordinator, row, markerOffset);
        Assert.That(Math.Abs(currentMarkerX - pointerX) + Math.Abs(currentMarkerY - pointerY), Is.GreaterThan(20),
            "Pressed cleanup moves the marker away before the check is committed.");
        Assert.That(view.SelectedItem, Is.SameAs(alpha), "A changed marker must cancel the old row action.");
        Assert.That(selections, Is.Zero);
        Assert.That(beta.IsChecked, Is.False);
        Assert.That(checkedEvents, Is.Zero);
    }

    [TestCase(2d, 20d, 0d)]
    [TestCase(-2d, -20d, 0d)]
    [TestCase(1d, 10d, 60d)]
    public void TransformedListViewHeaderUsesDisplayedPointerAndLogicalColumnWidths(double scale,
        double displayedDrag, double translation)
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var view = new ListView([new ListViewColumn("Name", 120), new ListViewColumn("Value", 100)]);
        view.AddItem(new ListViewItem(["alpha", "one"]));
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(56));
        view.LocalStyle.Set(LayoutProperties.MarginLeft, 130d);
        view.LocalStyle.Set(StyleProperties.Transform, new TransformList(TransformOperation.Scale(scale),
            TransformOperation.Translate(TransformLength.Pixels(translation), TransformLength.Pixels(0))));
        root.AddChild(view);
        using var coordinator = new ControlCoordinator(root, () => { }, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 400, 200));
        coordinator.SetKeyboardFocus(true);

        Assert.That(coordinator.TryGetDisplayPlacement(view.Header, out LogicalBounds header, out LogicalBounds clip), Is.True);
        DisplayTransform transform = coordinator.GetDisplayTransform(view.Header);
        Assert.That(view.TryGetTestingResizeSnapshot(coordinator, out var snapshot, out _), Is.True);
        Assert.That(snapshot.Transform, Is.EqualTo(transform));
        double firstColumnPoint = transform.Map(snapshot.DrawingBounds.X + snapshot.DrawingBounds.Width * 0.25,
            snapshot.DrawingBounds.Y + snapshot.DrawingBounds.Height / 2).X;
        double headerY = header.Y + header.Height / 2;
        Assert.That(clip.Contains(firstColumnPoint, headerY), Is.True);
        int clickedColumn = -1;
        view.ColumnClicked += (_, args) => clickedColumn = args.ColumnIndex;

        Assert.That(coordinator.PointerPressed(firstColumnPoint, headerY), Is.True);
        coordinator.PointerReleased(firstColumnPoint, headerY);

        Assert.That(clickedColumn, Is.Zero, "A displayed point in the first logical column selects that header.");
        Assert.That(coordinator.TryGetDisplayPlacement(view.Header, out header, out _), Is.True);
        double dividerX = transform.Map(snapshot.DrawingBounds.X + 120,
            snapshot.DrawingBounds.Y + snapshot.DrawingBounds.Height / 2).X;
        Assert.That(transform.Map(snapshot.DrawingBounds.X + 120, snapshot.DrawingBounds.Y).X, Is.EqualTo(dividerX));
        Assert.That(view.IsTestingResizeDivider(coordinator, 0, dividerX, headerY, snapshot), Is.True,
            $"The first logical column divider should map to displayed x={dividerX}; bounds={snapshot.DrawingBounds}.");
        Assert.That(coordinator.PointerPressed(dividerX, headerY), Is.True,
            "The displayed column edge remains the resize target under positive and reflected scale.");
        Assert.That(view.TryGetTestingResizeCapture(coordinator, null, out _, out _, out _, out _, out _, out _), Is.True);
        coordinator.PointerMoved(dividerX + displayedDrag, headerY);
        Assert.That(view.TryGetTestingResizeCapture(coordinator, null, out _, out _, out _, out _, out _,
            out ListViewColumnWidths resizedWidths), Is.True);
        double expectedWidth = 120 + displayedDrag / scale;
        Assert.That(resizedWidths.Widths[0], Is.EqualTo(expectedWidth),
            "The move should publish the logical width before release.");
        coordinator.PointerReleased(dividerX + displayedDrag, headerY);

        Assert.That(view.ColumnWidths.Widths[0], Is.EqualTo(expectedWidth),
            "The displayed drag changes the logical width by its inverse-scaled amount.");
        Assert.That(coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void ListViewCheckCallbackCanChangeSelectionBeforeFreshSpaceAction()
    {
        using var fixture = new ListViewHarness();
        fixture.View.CheckBoxes = true;
        fixture.View.SelectedItem = fixture.Alpha;
        var checkedEvents = new List<(ListViewItem Item, bool OldValue, bool NewValue)>();
        fixture.View.ItemCheckedChanged += (_, args) =>
        {
            checkedEvents.Add((args.Item, args.OldValue, args.NewValue));
            if (ReferenceEquals(args.Item, fixture.Beta) && args.NewValue)
                fixture.View.SelectedItem = fixture.Alpha;
        };
        const double markerX = 12;
        const double markerY = 66;
        ListViewRow betaRow = fixture.View.Row(fixture.Beta)!;

        Assert.That(fixture.Coordinator.PointerPressed(markerX, markerY), Is.True);
        fixture.Coordinator.PointerReleased(markerX, markerY);

        Assert.That(fixture.Beta.IsChecked, Is.True);
        Assert.That(fixture.View.SelectedItem, Is.SameAs(fixture.Alpha),
            "The check callback's selection change must survive the row's completed release.");
        Assert.That(checkedEvents, Is.EqualTo(new[] { (fixture.Beta, false, true) }));
        Assert.That(betaRow.IsPressed, Is.False);
        Assert.That(fixture.Coordinator.HasInputOwner, Is.False);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);

        Assert.That(fixture.Coordinator.SetKeyboardTarget(betaRow), Is.True);
        fixture.Coordinator.SetKeyboardFocus(true);
        fixture.Coordinator.SpacePressed(isRepeat: false, control: false, alt: false, super: false);
        fixture.Coordinator.SpaceReleased();

        Assert.That(fixture.Beta.IsChecked, Is.False);
        Assert.That(fixture.View.SelectedItem, Is.SameAs(fixture.Beta));
        Assert.That(checkedEvents, Is.EqualTo(new[] { (fixture.Beta, false, true), (fixture.Beta, true, false) }));
        Assert.That(betaRow.IsPressed, Is.False);
        Assert.That(fixture.Coordinator.HasInputOwner, Is.False);
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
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

        fixture.Root.RemoveChild(fixture.View);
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

    [Test]
    public void TransformedCollectionCheckboxesUseDisplayedPointerForMarkerAndRelease()
    {
        using (var listRoot = new UiRoot())
        {
            ListBox list = new() { CheckBoxes = true };
            ListItem item = new("item");
            list.AddItem(item);
            SetCollectionTransform(list, 1.5, -66);
            listRoot.AddChild(list);
            using var coordinator = new ControlCoordinator(listRoot, static () => { }, measureText: MeasureText);
            coordinator.Update(Viewport);
            Button row = list.Row(item)!;
            Assert.That(coordinator.TryGetDisplayPlacement(row, out LogicalBounds displayedRow, out LogicalBounds clip), Is.True);
            LogicalBounds rowContent = coordinator.GetContentBounds(row);
            double markerOffset = Math.Min(20, Math.Min(rowContent.Width, rowContent.Height)) / 2;
            (double markerX, double markerY) = DisplayCollectionPoint(coordinator, row, markerOffset);
            (double captionX, double captionY) = DisplayCollectionPoint(coordinator, row, 35);
            double originalMarkerX = rowContent.X + markerOffset;
            int checkedChanges = 0;
            list.ItemCheckedChanged += (_, args) =>
            {
                Assert.That(args.Item, Is.SameAs(item));
                checkedChanges++;
            };
            Assert.That(displayedRow.Contains(markerX, markerY) && clip.Contains(markerX, markerY), Is.True);
            Assert.That(clip.Contains(captionX, captionY), Is.True);
            Assert.That(displayedRow.Contains(originalMarkerX, markerY) && clip.Contains(originalMarkerX, markerY), Is.True,
                "The old marker position must remain inside the displayed row as caption content.");

            Assert.That(coordinator.PointerPressed(originalMarkerX, markerY), Is.True);
            coordinator.PointerReleased(originalMarkerX, markerY);
            Assert.That(list.SelectedItem, Is.SameAs(item));
            Assert.That(item.IsChecked, Is.False);
            Assert.That(checkedChanges, Is.Zero);

            Assert.That(coordinator.PointerPressed(markerX, markerY), Is.True);
            coordinator.PointerReleased(captionX, captionY);
            Assert.That(item.IsChecked, Is.False, "Releasing on the caption must not commit a marker press.");
            Assert.That(checkedChanges, Is.Zero);

            Assert.That(coordinator.PointerPressed(markerX, markerY), Is.True);
            coordinator.PointerReleased(markerX, markerY);
            Assert.That(item.IsChecked, Is.True);
            Assert.That(checkedChanges, Is.EqualTo(1));
        }

        var rootNode = new TreeNode("root", "root");
        using var treeRoot = new UiRoot();
        TreeView tree = new() { CheckBoxes = true };
        tree.AddNode(rootNode);
        SetCollectionTransform(tree, 1, -100);
        treeRoot.AddChild(tree);
        using var treeCoordinator = new ControlCoordinator(treeRoot, static () => { }, measureText: MeasureText);
        treeCoordinator.Update(Viewport);
        Button caption = tree.Caption(rootNode)!;
        Assert.That(treeCoordinator.TryGetDisplayPlacement(caption, out _, out LogicalBounds treeClip), Is.True);
        LogicalBounds treeContent = treeCoordinator.GetContentBounds(caption);
        double treeMarkerOffset = Math.Min(20, Math.Min(treeContent.Width, treeContent.Height)) / 2;
        (double treeMarkerX, double treeMarkerY) = DisplayCollectionPoint(treeCoordinator, caption, treeMarkerOffset);
        (double treeCaptionX, double treeCaptionY) = DisplayCollectionPoint(treeCoordinator, caption, 35);
        int treeCheckChanges = 0;
        tree.NodeCheckedChanged += (_, args) =>
        {
            Assert.That(args.Node, Is.SameAs(rootNode));
            treeCheckChanges++;
        };
        Assert.That(treeClip.Contains(treeMarkerX, treeMarkerY), Is.True);
        Assert.That(treeClip.Contains(treeCaptionX, treeCaptionY), Is.True);

        Assert.That(treeCoordinator.PointerPressed(treeCaptionX, treeCaptionY), Is.True);
        treeCoordinator.PointerReleased(treeCaptionX, treeCaptionY);
        Assert.That(tree.SelectedNode, Is.SameAs(rootNode));
        Assert.That(rootNode.IsChecked, Is.False);
        Assert.That(treeCheckChanges, Is.Zero);

        Assert.That(treeCoordinator.PointerPressed(treeMarkerX, treeMarkerY), Is.True);
        treeCoordinator.PointerReleased(treeCaptionX, treeCaptionY);
        Assert.That(rootNode.IsChecked, Is.False, "Releasing on the caption must not commit a marker press.");
        Assert.That(treeCheckChanges, Is.Zero);

        Assert.That(treeCoordinator.PointerPressed(treeMarkerX, treeMarkerY), Is.True);
        treeCoordinator.PointerReleased(treeMarkerX, treeMarkerY);
        Assert.That(rootNode.IsChecked, Is.True);
        Assert.That(treeCheckChanges, Is.EqualTo(1));
    }
}
