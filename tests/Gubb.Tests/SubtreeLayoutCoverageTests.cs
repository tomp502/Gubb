using System.ComponentModel;
using System.Reflection;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class SubtreeLayoutCoverageTests
{
    [Test]
    public void Settled_scroll_reuses_layout_only_for_one_offset_owner()
    {
        var root = new UiRoot();
        var viewportElement = new UiElement { Tag = "div", Id = "scroll-owner" };
        viewportElement.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewportElement.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        viewportElement.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement { Tag = "div" };
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var label = new Label { Text = "before" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(360));
        var paragraph = new UiElement { Tag = "p" };
        paragraph.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        paragraph.AddChild(new UiText("two lines"));
        content.AddChild(paragraph);
        content.AddChild(label);
        viewportElement.AddChild(content);
        root.AddChild(viewportElement);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("div", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(new RgbaColor(20, 30, 40, 255))))])]);
        InlineTextPreparer wrap = (_, _, size, width, _, _, _, _) =>
            new PreparedInlineTextLayout(new PreparedTextLayout(size, width, 24, []),
                new Dictionary<int, IReadOnlyList<LogicalBounds>> { [0] = [new(0, 0, 24, 12), new(0, 12, 40, 12)] });
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText, wrap);
        var hostViewport = new LogicalBounds(0, 0, 240, 180);
        coordinator.Update(hostViewport);
        Assert.That(root.TryGetLayoutFragments(paragraph, out var fragments), Is.True);
        Assert.That(fragments, Has.Count.EqualTo(2));

        long fullCalculations = coordinator.FullBlockCalculationCount;
        viewportElement.ScrollTo(0, 32);
        viewportElement.ScrollBy(0, 16);
        coordinator.Update(hostViewport);

        Assert.That(viewportElement.ScrollOffsetY, Is.EqualTo(48));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullCalculations),
            "Repeated requests for one settled viewport should reuse its previous layout.");

        viewportElement.ScrollTo(0, 64);
        label.Text = "mixed layout invalidation";
        coordinator.Update(hostViewport);

        Assert.That(viewportElement.ScrollOffsetY, Is.EqualTo(64));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullCalculations + 1),
            "A content change must send the combined update through normal block layout.");

        fullCalculations = coordinator.FullBlockCalculationCount;
        viewportElement.ScrollTo(0, 80);
        coordinator.InvalidateTextGeometry();
        coordinator.Update(hostViewport);
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullCalculations + 1),
            "Text geometry invalidation must clear a pending scroll-only hint.");
    }

    [Test]
    public void Cancelled_scroll_requests_keep_the_completed_layout_and_do_not_raise_scroll_changed()
    {
        var root = new UiRoot();
        var viewportElement = new ScrollViewport();
        viewportElement.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewportElement.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        viewportElement.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var button = new Button("hit");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var spacer = new UiElement();
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(360));
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(320));
        content.AddChild(button);
        content.AddChild(spacer);
        viewportElement.AddChild(content);
        root.AddChild(viewportElement);

        int layoutNotifications = 0;
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            classifiedChanged: (node, kind) =>
            {
                if (ReferenceEquals(node, viewportElement) && kind == UiChangeKind.Layout)
                    layoutNotifications++;
            });
        var hostViewport = new LogicalBounds(0, 0, 120, 80);
        coordinator.Update(hostViewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(button), Is.True);
        coordinator.Update(hostViewport);

        int scrollChanged = 0;
        viewportElement.ScrollChanged += (_, _) => scrollChanged++;
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds originalBounds,
            out LogicalBounds originalClip), Is.True);
        BlockLayoutResult originalLayout = coordinator.GetCompletedBlockLayout()!;
        long fullCalculations = coordinator.FullBlockCalculationCount;

        viewportElement.ScrollTo(32, 0);
        viewportElement.ScrollTo(0, 0);
        Assert.That(layoutNotifications, Is.EqualTo(2), "A horizontal reset reports both changed requests before layout.");

        coordinator.Update(hostViewport);

        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullCalculations));
        Assert.That(coordinator.GetCompletedBlockLayout(), Is.SameAs(originalLayout));
        Assert.That(viewportElement.ScrollOffsetX, Is.Zero);
        Assert.That(viewportElement.ScrollOffsetY, Is.Zero);
        Assert.That(scrollChanged, Is.Zero, "A cancelled request leaves the committed scroll state unchanged.");

        viewportElement.ScrollTo(0, 32);
        viewportElement.ScrollTo(0, 0);
        Assert.That(layoutNotifications, Is.EqualTo(4), "A vertical reset reports both changed requests before layout.");
        coordinator.Update(hostViewport);

        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullCalculations));
        Assert.That(coordinator.GetCompletedBlockLayout(), Is.SameAs(originalLayout));
        Assert.That(scrollChanged, Is.Zero);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(button));
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds cancelledBounds,
            out LogicalBounds cancelledClip), Is.True);
        Assert.That(cancelledBounds, Is.EqualTo(originalBounds));
        Assert.That(cancelledClip, Is.EqualTo(originalClip));
        Assert.That(coordinator.TryHitTestPreviewElement(20, 10, hostViewport,
            out UiElement? cancelledTarget), Is.True);
        Assert.That(cancelledTarget, Is.SameAs(button));

        viewportElement.ScrollTo(8, 0);
        viewportElement.ScrollBy(4, 6);
        viewportElement.ScrollBy(3, 5);
        coordinator.Update(hostViewport);

        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullCalculations));
        Assert.That((viewportElement.ScrollOffsetX, viewportElement.ScrollOffsetY), Is.EqualTo((15d, 11d)));
        Assert.That(scrollChanged, Is.EqualTo(1));
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(button));
        Assert.That(coordinator.TryHitTestPreviewElement(2, 2, hostViewport,
            out UiElement? movedTarget), Is.True);
        Assert.That(movedTarget, Is.SameAs(button));

        int clicks = 0;
        button.Click += (_, _) => clicks++;
        Assert.That(coordinator.PointerPressed(2, 2), Is.True);
        coordinator.PointerReleased(2, 2);
        Assert.That(clicks, Is.EqualTo(1));

        fullCalculations = coordinator.FullBlockCalculationCount;
        viewportElement.ScrollTo(40, 11);
        viewportElement.ScrollTo(15, 11);
        coordinator.InvalidateTextGeometry();
        coordinator.Update(hostViewport);
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullCalculations + 1),
            "Text geometry invalidation must still calculate after both requested offsets return to their committed values.");
        Assert.That(scrollChanged, Is.EqualTo(1), "Text invalidation must not publish a scroll that was cancelled.");
    }

    [Test]
    public void Cancelling_one_pane_keeps_the_other_pending_scroll_hit_at_its_displayed_position()
    {
        var root = new UiRoot();
        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));

        ScrollViewport CreatePane(params UiElement[] children)
        {
            var holder = new UiElement();
            holder.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            holder.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            holder.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));

            var pane = new ScrollViewport();
            pane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            pane.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
            var content = new UiElement();
            content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            foreach (UiElement child in children)
                content.AddChild(child);
            pane.AddChild(content);
            holder.AddChild(pane);
            row.AddChild(holder);
            return pane;
        }

        var firstButton = CreateHoverButton("A");
        var secondButton = CreateHoverButton("B");
        var firstTail = new UiElement();
        firstTail.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        firstTail.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(200));
        var secondLead = new UiElement();
        secondLead.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        secondLead.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        var secondTail = new UiElement();
        secondTail.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        secondTail.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        ScrollViewport firstPane = CreatePane(firstButton, firstTail);
        ScrollViewport secondPane = CreatePane(secondLead, secondButton, secondTail);
        root.AddChild(row);

        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 240, 80);
        coordinator.Update(viewport);

        Assert.That(firstPane.MaximumScrollOffsetY, Is.GreaterThan(24));
        Assert.That(secondPane.MaximumScrollOffsetY, Is.GreaterThan(52));
        var firstChanges = new List<(double Previous, double Current)>();
        var secondChanges = new List<(double Previous, double Current)>();
        firstPane.ScrollChanged += (_, args) => firstChanges.Add((args.Previous.OffsetY, args.Current.OffsetY));
        secondPane.ScrollChanged += (_, args) => secondChanges.Add((args.Previous.OffsetY, args.Current.OffsetY));

        secondPane.ScrollTo(52);
        firstPane.ScrollTo(24);
        firstPane.ScrollTo(0);
        coordinator.Update(viewport);

        Assert.That(firstPane.ScrollOffsetY, Is.Zero);
        Assert.That(secondPane.ScrollOffsetY, Is.EqualTo(52));
        Assert.That(firstChanges, Is.Empty, "The cancelled pane must not publish an intermediate scroll.");
        Assert.That(secondChanges, Is.EqualTo(new[] { (0d, 52d) }));
        Assert.That(coordinator.TryGetDisplayPlacement(secondButton, out LogicalBounds displayedBounds,
            out LogicalBounds movedButtonClip), Is.True);
        Assert.That(displayedBounds, Is.EqualTo(new LogicalBounds(120, 48, 60, 24)));
        Assert.That(movedButtonClip, Is.EqualTo(displayedBounds));

        LogicalBounds logicalBounds = Layout(root, secondButton).BorderBox;
        double logicalCenterX = logicalBounds.X + logicalBounds.Width / 2;
        double logicalCenterY = logicalBounds.Y + logicalBounds.Height / 2;
        double displayedCenterX = displayedBounds.X + displayedBounds.Width / 2;
        double displayedCenterY = displayedBounds.Y + displayedBounds.Height / 2;
        Assert.That(movedButtonClip.Contains(logicalCenterX, logicalCenterY), Is.False);
        Assert.That(movedButtonClip.Contains(displayedCenterX, displayedCenterY), Is.True);
        Assert.That(logicalCenterY - displayedCenterY, Is.EqualTo(52));

        Assert.That(coordinator.TryHitTestPreviewElement(displayedCenterX, displayedCenterY, viewport,
            out UiElement? hit), Is.True);
        Assert.That(hit, Is.SameAs(secondButton));

        int firstPaneClicks = 0;
        int secondPaneClicks = 0;
        firstButton.Click += (_, _) => firstPaneClicks++;
        secondButton.Click += (_, _) => secondPaneClicks++;

        Assert.That(coordinator.PointerPressed(displayedCenterX, displayedCenterY), Is.True);
        Assert.That(secondButton.IsPressed, Is.True);
        coordinator.PointerReleased(displayedCenterX, displayedCenterY);
        Assert.That((firstPaneClicks, secondPaneClicks), Is.EqualTo((0, 1)));

        Assert.That(coordinator.TryGetDisplayPlacement(firstButton, out LogicalBounds firstButtonBounds,
            out LogicalBounds firstButtonClip), Is.True);
        double firstButtonX = firstButtonBounds.X + firstButtonBounds.Width / 2;
        double firstButtonY = firstButtonBounds.Y + firstButtonBounds.Height / 2;
        Assert.That(firstButtonClip.Contains(firstButtonX, firstButtonY), Is.True);
        Assert.That(coordinator.PointerPressed(firstButtonX, firstButtonY), Is.True);
        coordinator.PointerReleased(firstButtonX, firstButtonY);
        Assert.That((firstPaneClicks, secondPaneClicks), Is.EqualTo((1, 1)),
            "A later pointer press must still reach the other pane.");
    }

    [Test]
    public void Clearing_local_width_restores_authored_width_and_provenance()
    {
        var root = new UiRoot();
        var target = new UiElement { Id = "width-target" };
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#width-target", new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(84))))])]);
        root.AddChild(target);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 240, 120);
        coordinator.Update(viewport);

        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(126));
        coordinator.Update(viewport);
        AssertWidth(target, 126, StyleOrigin.Local);
        Assert.That(Layout(root, target).BorderBox.Width, Is.EqualTo(126));

        target.LocalStyle.Clear(LayoutProperties.Width);
        coordinator.Update(viewport);

        AssertWidth(target, 84, StyleOrigin.Author, selector: "#width-target");
        Assert.That(Layout(root, target).BorderBox.Width, Is.EqualTo(84));
    }

    [Test]
    public void Explicit_inherited_child_width_tracks_parent_local_replacement()
    {
        var root = new UiRoot();
        var parent = new UiElement { Id = "width-parent" };
        var child = new UiElement { Id = "width-child" };
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(92));
        child.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#width-child", new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                StyleValue<LayoutLength>.Inherit))])]);
        parent.AddChild(child);
        root.AddChild(parent);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 260, 120);
        coordinator.Update(viewport);
        AssertWidth(child, 92, StyleOrigin.Inherited, selector: "#width-child", inheritedFrom: parent);

        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(148));
        coordinator.Update(viewport);

        AssertWidth(parent, 148, StyleOrigin.Local);
        AssertWidth(child, 148, StyleOrigin.Inherited, selector: "#width-child", inheritedFrom: parent);
        Assert.That(Layout(root, child).BorderBox.Width, Is.EqualTo(148));
    }

    [Test]
    public void Reparented_inheriting_child_uses_new_parent_width_and_placement()
    {
        var root = new UiRoot();
        var firstParent = CreateWidthParent("first-parent", 80);
        var secondParent = CreateWidthParent("second-parent", 132);
        secondParent.LocalStyle.Set(LayoutProperties.MarginBottom, 17d);
        var child = new UiElement { Id = "moving-width-child" };
        child.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#moving-width-child", new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                StyleValue<LayoutLength>.Inherit))])]);
        firstParent.AddChild(child);
        root.AddChild(firstParent);
        root.AddChild(secondParent);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 280, 180);
        coordinator.Update(viewport);
        AssertWidth(child, 80, StyleOrigin.Inherited, selector: "#moving-width-child", inheritedFrom: firstParent);

        Assert.That(firstParent.RemoveChild(child), Is.True);
        secondParent.AddChild(child);
        secondParent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(156));
        coordinator.Update(viewport);

        var freshRoot = new UiRoot();
        var freshFirst = CreateWidthParent("first-parent", 80);
        var freshSecond = CreateWidthParent("second-parent", 156);
        freshSecond.LocalStyle.Set(LayoutProperties.MarginBottom, 17d);
        var freshChild = new UiElement { Id = "moving-width-child" };
        freshChild.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        freshSecond.AddChild(freshChild);
        freshRoot.SetStyleSheets([new StyleSheet([
            new StyleRule("#moving-width-child", new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                StyleValue<LayoutLength>.Inherit))])]);
        freshRoot.AddChild(freshFirst);
        freshRoot.AddChild(freshSecond);
        using var freshCoordinator = new ControlCoordinator(freshRoot, static () => { }, PrepareText);
        freshCoordinator.Update(viewport);

        AssertWidth(child, 156, StyleOrigin.Inherited, selector: "#moving-width-child", inheritedFrom: secondParent);
        Assert.That(Layout(root, child), Is.EqualTo(Layout(freshRoot, freshChild)));
        Assert.That(Layout(root, child).BorderBox.Y, Is.GreaterThan(Layout(root, firstParent).BorderBox.Y));
    }

    [Test]
    public void Pending_local_geometry_with_class_and_theme_changes_resolves_current_values()
    {
        var root = new UiRoot();
        var localTarget = new UiElement { Id = "pending-local-width" };
        var classTarget = new UiElement { Id = "pending-class-width" };
        localTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        localTarget.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(70));
        classTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".wide", new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(76))))])]);
        root.SetThemeStyleSheets([new StyleSheet([
            new StyleRule("#pending-local-width", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(new RgbaColor(12, 34, 56, 255))))])]);
        root.AddChild(localTarget);
        root.AddChild(classTarget);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 240, 120);
        coordinator.Update(viewport);
        AssertWidth(localTarget, 70, StyleOrigin.Local);

        localTarget.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(118));
        classTarget.AddClass("wide");
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".wide", new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(88))))])]);
        root.SetThemeStyleSheets([new StyleSheet([
            new StyleRule("#pending-local-width", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(new RgbaColor(45, 67, 89, 255))))])]);
        coordinator.Update(viewport);

        AssertWidth(localTarget, 118, StyleOrigin.Local);
        AssertWidth(classTarget, 88, StyleOrigin.Author, selector: ".wide");
        Assert.That(localTarget.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> background), Is.True);
        Assert.That(background.Value, Is.EqualTo(new RgbaColor(45, 67, 89, 255)));
        Assert.That(background.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
        Assert.That(background.Source.Selector, Is.EqualTo("#pending-local-width"));
        Assert.That(Layout(root, localTarget).BorderBox.Width, Is.EqualTo(118));
        Assert.That(Layout(root, classTarget).BorderBox.Width, Is.EqualTo(88));
    }

    [Test]
    public void Repeated_local_geometry_writes_keep_the_last_values_for_each_element()
    {
        var root = new UiRoot();
        var first = CreateGeometryButton("first", 60, 24);
        var second = CreateGeometryButton("second", 60, 24);
        root.AddChild(first);
        root.AddChild(second);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 220, 100);
        coordinator.Update(viewport);

        first.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(72));
        first.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        first.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(84));
        second.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(96));
        coordinator.Update(viewport);

        AssertWidth(first, 84, StyleOrigin.Local);
        AssertWidth(second, 96, StyleOrigin.Local);
        Assert.That(first.TryGetEffectiveStyle(LayoutProperties.Height, out EffectiveStyle<LayoutLength> firstHeight), Is.True);
        Assert.That(firstHeight.Value, Is.EqualTo(LayoutLength.Pixels(30)));
        Assert.That(firstHeight.Source.Origin, Is.EqualTo(StyleOrigin.Local));
        Assert.That(Layout(root, first).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 84, 30)));
        Assert.That(Layout(root, second).BorderBox, Is.EqualTo(new LogicalBounds(0, 30, 96, 24)));
        Assert.That(coordinator.TryHitTestPreviewElement(48, 42, viewport, out UiElement? hit), Is.True);
        Assert.That(hit, Is.SameAs(second));

        int firstClicks = 0;
        int secondClicks = 0;
        first.Click += (_, _) => firstClicks++;
        second.Click += (_, _) => secondClicks++;
        Assert.That(coordinator.PointerPressed(48, 42), Is.True);
        coordinator.PointerReleased(48, 42);
        Assert.That((firstClicks, secondClicks), Is.EqualTo((0, 1)));
    }

    [Test]
    public void Silent_local_style_revision_gap_resolves_current_values_and_later_edits()
    {
        var root = new UiRoot();
        var target = CreateGeometryButton("target", 60, 24);
        root.AddChild(target);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 220, 100);
        coordinator.Update(viewport);

        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        var background = new RgbaColor(20, 40, 60, 255);
        target.LocalStyle.SetWithoutNotification(StyleProperties.BackgroundColor, background);
        coordinator.Update(viewport);

        AssertWidth(target, 80, StyleOrigin.Local);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> effectiveBackground), Is.True);
        Assert.That(effectiveBackground.Value, Is.EqualTo(background));
        Assert.That(effectiveBackground.Source.Origin, Is.EqualTo(StyleOrigin.Local));
        Assert.That(Layout(root, target).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 80, 24)));

        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(92));
        coordinator.Update(viewport);

        var freshRoot = new UiRoot();
        var freshTarget = CreateGeometryButton("target", 92, 24);
        freshTarget.LocalStyle.Set(StyleProperties.BackgroundColor, background);
        freshRoot.AddChild(freshTarget);
        using var freshCoordinator = new ControlCoordinator(freshRoot, static () => { }, PrepareText);
        freshCoordinator.Update(viewport);

        AssertWidth(target, 92, StyleOrigin.Local);
        Assert.That(Layout(root, target), Is.EqualTo(Layout(freshRoot, freshTarget)));
        Assert.That(coordinator.TryHitTestPreviewElement(46, 12, viewport, out UiElement? hit), Is.True);
        Assert.That(hit, Is.SameAs(target));
    }

    [Test]
    public void Local_geometry_callback_replacement_matches_fresh_layout_and_hit()
    {
        var root = new UiRoot();
        var target = CreateGeometryButton("target", 60, 24);
        var following = CreateGeometryButton("following", 60, 24);
        root.AddChild(target);
        root.AddChild(following);
        bool replacedDuringCallback = false;
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            classifiedChanged: (node, kind) =>
            {
                if (replacedDuringCallback || !ReferenceEquals(node, target) || kind != UiChangeKind.Style)
                    return;

                replacedDuringCallback = true;
                target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(92));
                target.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
            });
        var viewport = new LogicalBounds(0, 0, 220, 100);
        coordinator.Update(viewport);

        target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        coordinator.Update(viewport);

        var freshRoot = new UiRoot();
        var freshTarget = CreateGeometryButton("target", 92, 32);
        var freshFollowing = CreateGeometryButton("following", 60, 24);
        freshRoot.AddChild(freshTarget);
        freshRoot.AddChild(freshFollowing);
        using var freshCoordinator = new ControlCoordinator(freshRoot, static () => { }, PrepareText);
        freshCoordinator.Update(viewport);

        Assert.That(replacedDuringCallback, Is.True);
        AssertWidth(target, 92, StyleOrigin.Local);
        Assert.That(target.TryGetEffectiveStyle(LayoutProperties.Height, out EffectiveStyle<LayoutLength> height), Is.True);
        Assert.That(height.Value, Is.EqualTo(LayoutLength.Pixels(32)));
        Assert.That(height.Source.Origin, Is.EqualTo(StyleOrigin.Local));
        Assert.That(Layout(root, target), Is.EqualTo(Layout(freshRoot, freshTarget)));
        Assert.That(Layout(root, following), Is.EqualTo(Layout(freshRoot, freshFollowing)));
        Assert.That(coordinator.TryHitTestPreviewElement(30, 44, viewport, out UiElement? hit), Is.True);
        Assert.That(hit, Is.SameAs(following));

        int clicks = 0;
        following.Click += (_, _) => clicks++;
        Assert.That(coordinator.PointerPressed(30, 44), Is.True);
        coordinator.PointerReleased(30, 44);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void Inline_style_after_failed_local_geometry_notification_uses_its_own_value_and_source()
    {
        var root = new UiRoot();
        var target = CreateGeometryButton("target", 60, 24);
        root.AddChild(target);
        bool throwOnNextStyleNotification = false;
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            classifiedChanged: (node, kind) =>
            {
                if (!throwOnNextStyleNotification || !ReferenceEquals(node, target) || kind != UiChangeKind.Style)
                    return;

                throwOnNextStyleNotification = false;
                throw new InvalidOperationException("The style notification failed.");
            });
        var viewport = new LogicalBounds(0, 0, 220, 100);
        coordinator.Update(viewport);

        throwOnNextStyleNotification = true;
        Assert.Throws<InvalidOperationException>(() =>
            target.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80)));

        target.InlineStyle.Set(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(96)));
        coordinator.Update(viewport);
        AssertWidth(target, 80, StyleOrigin.Local);
        target.LocalStyle.Clear(LayoutProperties.Width);
        coordinator.Update(viewport);

        AssertWidth(target, 96, StyleOrigin.Inline);
        Assert.That(Layout(root, target).BorderBox, Is.EqualTo(new LogicalBounds(0, 0, 96, 24)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Definite_static_label_rewrap_uses_local_prepare_and_matches_forced_full_layout(bool inPlainInstance)
    {
        var local = CreateFixture(inPlainInstance: inPlainInstance);
        var oracle = CreateFixture(inPlainInstance: inPlainInstance);
        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, PrepareText);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);
        local.Scroll.ScrollBy(0, 8);
        oracle.Scroll.ScrollBy(0, 8);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);

        ControlFrame retained = localCoordinator.Capture();
        ControlFrame oldOracle = oracleCoordinator.Capture();
        Assert.That(PreparedLabel(retained, local.Label).Layout.Lines, Has.Count.EqualTo(1));
        long localFullBefore = localCoordinator.FullBlockCalculationCount;
        long oracleFullBefore = oracleCoordinator.FullBlockCalculationCount;
        long oracleTicksBefore = oracleCoordinator.FullBlockCalculationTicks;
        long localPlacementReplacementsBefore = localCoordinator.PlacementReplacementCount;
        long localVisibilityRefreshesBefore = localCoordinator.VisibilityCandidateRefreshCount;

        local.Label.Text = "wrap this label across lines";
        oracle.Label.Text = "wrap this label across lines";
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();

        ControlFrame localFrame = localCoordinator.Capture();
        ControlFrame oracleFrame = oracleCoordinator.Capture();
        PreparedTextLayout localText = PreparedLabel(localFrame, local.Label).Layout;
        PreparedTextLayout oracleText = PreparedLabel(oracleFrame, oracle.Label).Layout;
        Assert.That(localText.Lines.Count, Is.EqualTo(oracleText.Lines.Count).And.EqualTo(2));
        Assert.That(localText.Lines.Select(line => line.Baseline), Is.EqualTo(oracleText.Lines.Select(line => line.Baseline)));
        Assert.That(localText.Lines.SelectMany(line => line.Glyphs), Is.EqualTo(oracleText.Lines.SelectMany(line => line.Glyphs)));
        Assert.That(local.Root.TryGetLayoutBounds(local.Label, out LayoutBox localLabelBox), Is.True);
        Assert.That(oracle.Root.TryGetLayoutBounds(oracle.Label, out LayoutBox oracleLabelBox), Is.True);
        Assert.That(localLabelBox, Is.EqualTo(oracleLabelBox));
        Assert.That(local.Root.TryGetLayoutBounds(local.Sibling, out LayoutBox localSiblingBox), Is.True);
        Assert.That(oracle.Root.TryGetLayoutBounds(oracle.Sibling, out LayoutBox oracleSiblingBox), Is.True);
        Assert.That(localSiblingBox, Is.EqualTo(oracleSiblingBox));
        Assert.That(localFrame.Controls.Select(control => control.Drawing?.GetType()),
            Is.EqualTo(oracleFrame.Controls.Select(control => control.Drawing?.GetType())));
        Assert.That(local.Scroll.ScrollOffsetY, Is.EqualTo(oracle.Scroll.ScrollOffsetY));
        Assert.That(local.Scroll.CommittedScrollExtent, Is.EqualTo(oracle.Scroll.CommittedScrollExtent));
        LogicalBounds localHitBounds = Layout(local.Root, local.HitTarget).BorderBox;
        LogicalBounds oracleHitBounds = Layout(oracle.Root, oracle.HitTarget).BorderBox;
        Assert.That(localHitBounds, Is.EqualTo(oracleHitBounds));
        Assert.That(localCoordinator.PointerPressed(localHitBounds.X + 4, localHitBounds.Y + 4), Is.True);
        Assert.That(oracleCoordinator.PointerPressed(oracleHitBounds.X + 4, oracleHitBounds.Y + 4), Is.True);
        Assert.That(local.HitTarget.IsPressed, Is.True);
        Assert.That(oracle.HitTarget.IsPressed, Is.True);
        Assert.That(PreparedLabel(retained, local.Label).Layout.Lines, Has.Count.EqualTo(1), "old captured frames must remain immutable");
        Assert.That(PreparedLabel(oldOracle, oracle.Label).Layout.Lines, Has.Count.EqualTo(1));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(1));
        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(localFullBefore));
        Assert.That(localCoordinator.PlacementReplacementCount, Is.EqualTo(localPlacementReplacementsBefore));
        Assert.That(localCoordinator.VisibilityCandidateRefreshCount, Is.EqualTo(localVisibilityRefreshesBefore));
        Assert.That(oracleCoordinator.FullBlockCalculationCount, Is.EqualTo(oracleFullBefore + 1));
        Assert.That(localCoordinator.LocalLabelPrepareTicks, Is.GreaterThan(0));
        long oracleCalculationTicks = oracleCoordinator.FullBlockCalculationTicks - oracleTicksBefore;
        Assert.That(oracleCalculationTicks, Is.GreaterThan(0));
        TestContext.Progress.WriteLine($"Local Label prepare and checks: {localCoordinator.LocalLabelPrepareTicks} Stopwatch ticks; forced full calculation: {oracleCalculationTicks} ticks.");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Settled_definite_label_text_and_foreground_updates_match_forced_full_layout(bool foregroundFirst)
    {
        var local = CreateFixture();
        var oracle = CreateFixture();
        var initialForeground = new RgbaColor(10, 20, 30, 255);
        var finalForeground = new RgbaColor(40, 50, 60, 255);
        local.Label.Foreground = initialForeground;
        oracle.Label.Foreground = initialForeground;
        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, PrepareText);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);
        local.Scroll.ScrollBy(0, 8);
        oracle.Scroll.ScrollBy(0, 8);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);

        long fullBeforeNoOp = localCoordinator.FullBlockCalculationCount;
        long preparesBeforeNoOp = localCoordinator.LocalLabelPrepareCount;
        local.Label.Text = "short";
        local.Label.Foreground = initialForeground;
        localCoordinator.Update(viewport);
        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBeforeNoOp));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(preparesBeforeNoOp));

        local.Label.Foreground = finalForeground;
        oracle.Label.Foreground = finalForeground;
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();
        AssertSettledLabelParity(local, localCoordinator.Capture(), oracle, oracleCoordinator.Capture());

        long fullBeforeFittingText = localCoordinator.FullBlockCalculationCount;
        long preparesBeforeFittingText = localCoordinator.LocalLabelPrepareCount;
        local.Label.Text = "fitting";
        oracle.Label.Text = "fitting";
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(preparesBeforeFittingText + 1));
        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBeforeFittingText));
        AssertSettledLabelParity(local, localCoordinator.Capture(), oracle, oracleCoordinator.Capture());

        var combinedLocal = CreateFixture();
        var combinedOracle = CreateFixture();
        combinedLocal.Label.Foreground = initialForeground;
        combinedOracle.Label.Foreground = initialForeground;
        using var combinedCoordinator = new ControlCoordinator(combinedLocal.Root, static () => { }, PrepareText);
        using var combinedOracleCoordinator = new ControlCoordinator(combinedOracle.Root, static () => { }, PrepareText);
        combinedCoordinator.Update(viewport);
        combinedOracleCoordinator.Update(viewport);
        combinedLocal.Scroll.ScrollBy(0, 8);
        combinedOracle.Scroll.ScrollBy(0, 8);
        combinedCoordinator.Update(viewport);
        combinedOracleCoordinator.Update(viewport);

        if (foregroundFirst)
        {
            combinedLocal.Label.Foreground = finalForeground;
            combinedLocal.Label.Text = "fitting";
        }
        else
        {
            combinedLocal.Label.Text = "fitting";
            combinedLocal.Label.Foreground = finalForeground;
        }
        combinedOracle.Label.Text = "fitting";
        combinedOracle.Label.Foreground = finalForeground;
        combinedCoordinator.Update(viewport);
        combinedOracle.Root.UpdateLayout();
        AssertSettledLabelParity(combinedLocal, combinedCoordinator.Capture(), combinedOracle, combinedOracleCoordinator.Capture());
        AssertSettledLabelParity(local, localCoordinator.Capture(), combinedLocal, combinedCoordinator.Capture());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Fitting_label_text_and_background_after_paint_only_hover_reuse_local_layout(bool backgroundBeforeText)
    {
        var local = CreateFixture();
        var oracle = CreateFixture();
        var flash = new RgbaColor(180, 40, 20, 255);
        var finalFlash = new RgbaColor(170, 30, 20, 255);
        var hover = new RgbaColor(20, 80, 140, 255);
        foreach (var fixture in new[] { local, oracle })
        {
            fixture.HitTarget.Id = "mixed-update-hover";
            fixture.Root.SetStyleSheets([new StyleSheet([
                new StyleRule("#mixed-update-hover:hover", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                    StyleValue<RgbaColor?>.From(hover)))])]);
        }

        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, PrepareText);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);

        LogicalBounds localHoverBounds = Layout(local.Root, local.HitTarget).BorderBox;
        LogicalBounds oracleHoverBounds = Layout(oracle.Root, oracle.HitTarget).BorderBox;
        localCoordinator.PointerMoved(localHoverBounds.X + 2, localHoverBounds.Y + 2);
        oracleCoordinator.PointerMoved(oracleHoverBounds.X + 2, oracleHoverBounds.Y + 2);
        if (backgroundBeforeText)
        {
            local.Sibling.IsEnabled = false;
            local.Sibling.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)flash);
            local.Sibling.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)finalFlash);
            local.Label.Text = "label A";
            oracle.Sibling.IsEnabled = false;
            oracle.Sibling.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)flash);
            oracle.Sibling.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)finalFlash);
            oracle.Label.Text = "label A";
        }
        else
        {
            local.Label.Text = "label A";
            local.Label.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)flash);
            oracle.Label.Text = "label A";
            oracle.Label.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)flash);
        }

        long fullBeforeMixedUpdate = localCoordinator.FullBlockCalculationCount;
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();

        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBeforeMixedUpdate));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(1));
        Assert.That(local.HitTarget.IsHovered, Is.True);
        AssertBackground(local.HitTarget, hover);
        AssertBackground(backgroundBeforeText ? local.Sibling : local.Label,
            backgroundBeforeText ? finalFlash : flash);
        AssertSettledLabelParity(local, localCoordinator.Capture(), oracle, oracleCoordinator.Capture());

        local.Label.Text = "label B";
        local.Sibling.IsEnabled = false;
        local.Label.LocalStyle.Set(StyleProperties.BackgroundColor,
            (RgbaColor?)new RgbaColor(170, 30, 20, 255));
        local.Sibling.Text = "sibling B";
        oracle.Label.Text = "label B";
        oracle.Sibling.IsEnabled = false;
        oracle.Label.LocalStyle.Set(StyleProperties.BackgroundColor,
            (RgbaColor?)new RgbaColor(170, 30, 20, 255));
        oracle.Sibling.Text = "sibling B";
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();
        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBeforeMixedUpdate));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(3));
        AssertSettledLabelParity(local, localCoordinator.Capture(), oracle, oracleCoordinator.Capture());
    }

    [TestCase(false, true)]
    [TestCase(true, true)]
    [TestCase(false, false)]
    public void Tracked_interaction_and_local_background_reuse_unrelated_styles(
        bool backgroundBeforeText, bool changeLabelText)
    {
        var local = CreateFixture();
        var oracle = CreateFixture();
        var hover = new RgbaColor(20, 80, 140, 255);
        var flash = new RgbaColor(180, 40, 20, 255);
        StyleResolutionTrackingLabel localUnrelated = AddTrackingLabel(local.Root);
        _ = AddTrackingLabel(oracle.Root);
        foreach (var fixture in new[] { local, oracle })
        {
            fixture.HitTarget.Id = "tracked-mixed-update-hover";
            fixture.Root.SetStyleSheets([new StyleSheet([
                new StyleRule("#tracked-mixed-update-hover:hover",
                    new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                        StyleValue<RgbaColor?>.From(hover)))])]);
        }

        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, PrepareText);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);

        LogicalBounds localHoverBounds = Layout(local.Root, local.HitTarget).BorderBox;
        LogicalBounds oracleHoverBounds = Layout(oracle.Root, oracle.HitTarget).BorderBox;
        localCoordinator.PointerMoved(localHoverBounds.X + 2, localHoverBounds.Y + 2);
        oracleCoordinator.PointerMoved(oracleHoverBounds.X + 2, oracleHoverBounds.Y + 2);
        long unrelatedContributions = localUnrelated.FrameworkContributionCount;

        // Force full CSS matching on the reference form as well as fresh layout.
        oracle.Root.SetStyleSheets(oracle.Root.StyleSheets);

        foreach (var fixture in new[] { local, oracle })
        {
            if (changeLabelText && !backgroundBeforeText)
                fixture.Label.Text = "fitting";

            fixture.Sibling.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)flash);

            if (changeLabelText && backgroundBeforeText)
                fixture.Label.Text = "fitting";
        }

        long fullBeforeMixedUpdate = localCoordinator.FullBlockCalculationCount;
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();

        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBeforeMixedUpdate));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(changeLabelText ? 1 : 0));
        Assert.That(localUnrelated.FrameworkContributionCount, Is.EqualTo(unrelatedContributions));
        Assert.That(local.HitTarget.IsHovered, Is.True);
        AssertBackground(local.HitTarget, hover);

        Assert.That(local.Sibling.TryGetBackgroundColorTarget(out var target), Is.True);
        Assert.That(target.Value, Is.EqualTo(flash));
        Assert.That(target.Source.Origin, Is.EqualTo(StyleOrigin.Local));

        AssertSettledLabelParity(local, localCoordinator.Capture(), oracle, oracleCoordinator.Capture());
    }

    [Test]
    public void Hover_style_update_reuses_unrelated_auto_margin_style()
    {
        var fixture = CreateFixture();
        fixture.HitTarget.Id = "auto-margin-hover-target";
        StyleResolutionTrackingLabel unrelated = AddTrackingLabel(fixture.Root);
        unrelated.Id = "auto-margin-unrelated";
        var hoverBackground = new RgbaColor(20, 80, 140, 255);
        fixture.Root.SetStyleSheets([new StyleSheet([
            new StyleRule("#auto-margin-unrelated",
                new SpacingDeclaration(LayoutProperties.MarginLeft, LayoutLength.Auto)),
            new StyleRule("#auto-margin-hover-target:hover",
                new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                    StyleValue<RgbaColor?>.From(hoverBackground)))])]);

        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        long unrelatedContributions = unrelated.FrameworkContributionCount;

        LogicalBounds targetBounds = Layout(fixture.Root, fixture.HitTarget).BorderBox;
        coordinator.PointerMoved(targetBounds.X + 2, targetBounds.Y + 2);
        coordinator.Update(viewport);

        Assert.That(fixture.HitTarget.IsHovered, Is.True);
        AssertBackground(fixture.HitTarget, hoverBackground);
        Assert.That(unrelated.FrameworkContributionCount, Is.EqualTo(unrelatedContributions));
    }

    [Test]
    public void State_change_between_auto_and_zero_margin_updates_flex_position()
    {
        var root = new UiRoot();
        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var item = new UiElement { Id = "stateful-auto-margin" };
        item.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        item.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        item.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        row.AddChild(item);
        root.AddChild(row);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#stateful-auto-margin",
                new SpacingDeclaration(LayoutProperties.MarginLeft, LayoutLength.Auto)),
            new StyleRule("#stateful-auto-margin:hover",
                new StyleDeclaration<double>(LayoutProperties.MarginLeft, StyleValue<double>.From(0)))])]);

        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 80);
        coordinator.Update(viewport);
        Assert.That(Layout(root, item).BorderBox.X, Is.EqualTo(80));

        // Keep the pointer inside both positions so the move cannot undo the hover.
        coordinator.PointerMoved(100, 10);
        coordinator.Update(viewport);
        Assert.That(item.IsHovered, Is.True);
        Assert.That(Layout(root, item).BorderBox.X, Is.Zero,
            "The winning zero margin must replace auto distribution while hovered.");

        coordinator.PointerLeft();
        coordinator.Update(viewport);
        Assert.That(item.IsHovered, Is.False);
        Assert.That(Layout(root, item).BorderBox.X, Is.EqualTo(80),
            "Restoring auto must redistribute the remaining flex space.");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Untracked_style_or_control_text_before_background_keeps_full_layout(bool captionFirst)
    {
        var local = CreateFixture();
        var oracle = CreateFixture();
        var flash = new RgbaColor(180, 40, 20, 255);
        foreach (var fixture in new[] { local, oracle })
        {
            fixture.HitTarget.Id = "untracked-change-hover";
            fixture.Root.SetStyleSheets([new StyleSheet([new StyleRule(
                "#untracked-change-hover:hover",
                new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                    StyleValue<RgbaColor?>.From(new RgbaColor(20, 80, 140, 255))))])]);
        }

        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, PrepareText);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);

        LogicalBounds localHoverBounds = Layout(local.Root, local.HitTarget).BorderBox;
        LogicalBounds oracleHoverBounds = Layout(oracle.Root, oracle.HitTarget).BorderBox;
        localCoordinator.PointerMoved(localHoverBounds.X + 2, localHoverBounds.Y + 2);
        oracleCoordinator.PointerMoved(oracleHoverBounds.X + 2, oracleHoverBounds.Y + 2);
        local.Sibling.IsEnabled = false;
        oracle.Sibling.IsEnabled = false;
        if (captionFirst)
        {
            local.HitTarget.Caption = "caption";
            oracle.HitTarget.Caption = "caption";
        }
        else
        {
            local.HitTarget.Tag = "tag";
            oracle.HitTarget.Tag = "tag";
        }
        local.Sibling.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)flash);
        local.Label.Text = "label A";
        oracle.Sibling.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)flash);
        oracle.Label.Text = "label A";

        long fullBefore = localCoordinator.FullBlockCalculationCount;
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();

        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore + 1));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.Zero);
        Assert.That(local.HitTarget.Caption, Is.EqualTo(captionFirst ? "caption" : "hit"));
        AssertBackground(local.Sibling, flash);
        AssertSettledLabelParity(local, localCoordinator.Capture(), oracle, oracleCoordinator.Capture());
    }

    [Test]
    public void Fitting_label_text_and_background_after_geometry_changing_hover_use_full_layout()
    {
        var fixture = CreateFixture();
        fixture.HitTarget.Id = "mixed-update-hover-layout";
        fixture.Root.SetStyleSheets([new StyleSheet([
            new StyleRule("#mixed-update-hover-layout", new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(24)))),
            new StyleRule("#mixed-update-hover-layout:hover", new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(40))))])]);
        fixture.HitTarget.LocalStyle.Clear(LayoutProperties.Height);
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);

        LayoutBox targetBeforeHover = Layout(fixture.Root, fixture.HitTarget);
        coordinator.PointerMoved(targetBeforeHover.BorderBox.X + 2, targetBeforeHover.BorderBox.Y + 2);
        fixture.Label.Text = "label A";
        fixture.Label.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(180, 40, 20, 255));
        long fullBeforeMixedUpdate = coordinator.FullBlockCalculationCount;
        coordinator.Update(viewport);

        Assert.That(fixture.HitTarget.IsHovered, Is.True);
        Assert.That(Layout(fixture.Root, fixture.HitTarget).BorderBox.Height, Is.EqualTo(40));
        Assert.That(coordinator.FullBlockCalculationCount, Is.GreaterThan(fullBeforeMixedUpdate));
        Assert.That(coordinator.LocalLabelPrepareCount, Is.Zero);
    }

    [Test]
    public void Repeated_fitting_label_edits_with_background_and_sibling_replacement_use_local_prepare()
    {
        var local = CreateFixture();
        var oracle = CreateFixture();
        var originalSiblingBackground = new RgbaColor(10, 20, 30, 255);
        var firstBackground = new RgbaColor(40, 50, 60, 255);
        var replacementBackground = new RgbaColor(70, 80, 90, 255);
        local.Sibling.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)originalSiblingBackground);
        oracle.Sibling.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)originalSiblingBackground);
        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, PrepareText);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);

        long fullBefore = localCoordinator.FullBlockCalculationCount;
        long preparesBefore = localCoordinator.LocalLabelPrepareCount;
        local.Label.Text = "label temp";
        local.Label.Text = "label A";
        local.Label.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)firstBackground);
        local.Sibling.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)replacementBackground);
        local.Sibling.Text = "sibling B";
        localCoordinator.Update(viewport);

        oracle.Label.Text = "label A";
        oracle.Label.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)firstBackground);
        oracle.Sibling.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)replacementBackground);
        oracle.Sibling.Text = "sibling B";
        oracle.Root.UpdateLayout();

        AssertSettledLabelParity(local, localCoordinator.Capture(), oracle, oracleCoordinator.Capture());
        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(preparesBefore + 2));
        AssertBackground(local.Label, firstBackground);
        AssertBackground(local.Sibling, replacementBackground);
        Assert.That(local.Label.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> labelBackground), Is.True);
        Assert.That(labelBackground.Source.Origin, Is.EqualTo(StyleOrigin.Local));
        Assert.That(local.Sibling.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> siblingBackground), Is.True);
        Assert.That(siblingBackground.Source.Origin, Is.EqualTo(StyleOrigin.Local));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Explicit_null_background_masks_underlying_value_until_local_style_is_cleared(bool inherited)
    {
        var fixture = CreateFixture();
        UiRoot root = fixture.Root;
        Label label = fixture.Label;
        label.Id = "important-background-label";
        var inheritedBackground = new RgbaColor(45, 67, 89, 255);
        var authorBackground = new RgbaColor(12, 34, 56, 255);
        root.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)inheritedBackground);
        root.SetStyleSheets([new StyleSheet([new StyleRule("#important-background-label",
            new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                inherited ? StyleValue<RgbaColor?>.Inherit : StyleValue<RgbaColor?>.From(authorBackground),
                important: true))])]);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);

        label.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)null);
        coordinator.Update(viewport);
        Assert.That(label.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> explicitNull), Is.True);
        Assert.That(explicitNull.Value, Is.Null);
        Assert.That(explicitNull.Source.Origin, Is.EqualTo(StyleOrigin.Local));

        Assert.That(label.LocalStyle.Clear(StyleProperties.BackgroundColor), Is.True);
        coordinator.Update(viewport);
        AssertBackground(label, inherited ? inheritedBackground : authorBackground);
        Assert.That(label.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> revealed), Is.True);
        Assert.That(revealed.Source.Origin, Is.EqualTo(inherited ? StyleOrigin.Inherited : StyleOrigin.Author));
        if (inherited)
            Assert.That(revealed.Source.InheritedFrom, Is.SameAs(root));
    }

    [Test]
    public void Two_fitting_labels_publish_the_final_direct_and_bound_values()
    {
        var local = CreateFixture();
        var oracle = CreateFixture();
        var source = new LabelTextSource("sibling");
        var prepareCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        PlainTextPreparer prepare = (text, family, size, width, weight, _) =>
        {
            prepareCounts[text] = prepareCounts.GetValueOrDefault(text) + 1;
            return MakePreparedText(text, size, width);
        };

        using IDisposable binding = UiBinding.BindOneWay(local.Sibling, source, nameof(source.Value),
            model => model.Value, (target, value) => target.Text = value);
        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, prepare);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);
        ControlFrame original = localCoordinator.Capture();
        ControlFrame originalOracle = oracleCoordinator.Capture();

        long fullBefore = localCoordinator.FullBlockCalculationCount;
        long placementsBefore = localCoordinator.PlacementReplacementCount;
        long visibilityBefore = localCoordinator.VisibilityCandidateRefreshCount;
        long localPreparesBefore = localCoordinator.LocalLabelPrepareCount;
        local.Label.Text = "label temp";
        local.Label.Text = "label A";
        source.Value = "sib B";
        localCoordinator.Update(viewport);
        oracle.Label.Text = "label A";
        oracle.Sibling.Text = "sib B";
        oracle.Root.UpdateLayout();

        AssertSettledLabelParity(local, localCoordinator.Capture(), oracle, oracleCoordinator.Capture());
        Assert.That(prepareCounts.GetValueOrDefault("label temp"), Is.Zero);
        Assert.That(prepareCounts.GetValueOrDefault("label A"), Is.EqualTo(1));
        Assert.That(prepareCounts.GetValueOrDefault("sib B"), Is.EqualTo(1));
        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(localPreparesBefore + 2));
        Assert.That(localCoordinator.PlacementReplacementCount, Is.EqualTo(placementsBefore));
        Assert.That(localCoordinator.VisibilityCandidateRefreshCount, Is.EqualTo(visibilityBefore));
        Assert.That(PreparedLabel(original, local.Label).Layout.Lines, Has.Count.EqualTo(1));
        Assert.That(PreparedLabel(original, local.Sibling).Layout.Lines, Has.Count.EqualTo(1));
        AssertLabelCaptureParity(original, local.Label, originalOracle, oracle.Label);
        AssertLabelCaptureParity(original, local.Sibling, originalOracle, oracle.Sibling);

        fullBefore = localCoordinator.FullBlockCalculationCount;
        placementsBefore = localCoordinator.PlacementReplacementCount;
        visibilityBefore = localCoordinator.VisibilityCandidateRefreshCount;

        foreach ((bool changeLabel, string text) in new[]
        {
            (true, "label B"),
            (false, "sib A"),
            (true, "label C")
        })
        {
            ControlFrame retained = localCoordinator.Capture();
            ControlFrame expectedRetained = oracleCoordinator.Capture();
            string unchangedText = changeLabel ? local.Sibling.Text : local.Label.Text;
            int preparesBefore = prepareCounts.GetValueOrDefault(text);
            if (changeLabel)
            {
                local.Label.Text = text;
                oracle.Label.Text = text;
            }
            else
            {
                source.Value = text;
                oracle.Sibling.Text = text;
            }
            localCoordinator.Update(viewport);
            oracle.Root.UpdateLayout();

            AssertSettledLabelParity(local, localCoordinator.Capture(), oracle, oracleCoordinator.Capture());
            Assert.That(prepareCounts.GetValueOrDefault(text), Is.EqualTo(preparesBefore + 1));
            AssertSettledLabelParity(local, retained, oracle, expectedRetained);
            Assert.That(changeLabel ? local.Sibling.Text : local.Label.Text, Is.EqualTo(unchangedText));
            Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore));
            Assert.That(localCoordinator.PlacementReplacementCount, Is.EqualTo(placementsBefore));
            Assert.That(localCoordinator.VisibilityCandidateRefreshCount, Is.EqualTo(visibilityBefore));
        }
    }

    [TestCase(FlexJustifyContent.FlexStart, 0d)]
    [TestCase(FlexJustifyContent.Center, 82d)]
    [TestCase(FlexJustifyContent.FlexEnd, 164d)]
    public void Auto_width_label_keeps_placement_when_text_width_is_unchanged_and_reflows_when_it_grows(
        FlexJustifyContent alignment, double expectedGrownLeft)
    {
        var local = CreateAlignedLabelFixture("A", alignment);
        var oracle = CreateAlignedLabelFixture("A", alignment);
        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 40);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);
        LayoutBox initialBox = Layout(local.Root, local.Label);
        double initialLeft = initialBox.BorderBox.X;
        long fullBefore = localCoordinator.FullBlockCalculationCount;
        long placementsBefore = localCoordinator.PlacementReplacementCount;
        long visibilityBefore = localCoordinator.VisibilityCandidateRefreshCount;

        local.Label.Text = "B";
        localCoordinator.Update(viewport);
        oracle.Label.Text = "B";
        oracle.Root.UpdateLayout();

        Assert.That(Layout(local.Root, local.Label).BorderBox.Width,
            Is.EqualTo(Layout(oracle.Root, oracle.Label).BorderBox.Width));
        Assert.That(Layout(local.Root, local.Label).BorderBox.X, Is.EqualTo(initialLeft));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(1));
        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore));
        Assert.That(localCoordinator.PlacementReplacementCount, Is.EqualTo(placementsBefore));
        Assert.That(localCoordinator.VisibilityCandidateRefreshCount, Is.EqualTo(visibilityBefore));
        ControlFrame equalWidthFrame = localCoordinator.Capture();
        ControlFrame expectedEqualWidthFrame = oracleCoordinator.Capture();
        AssertLabelCaptureParity(equalWidthFrame, local.Label, expectedEqualWidthFrame, oracle.Label);

        local.Label.Text = "Longer";
        localCoordinator.Update(viewport);
        oracle.Label.Text = "Longer";
        oracle.Root.UpdateLayout();

        LayoutBox actual = Layout(local.Root, local.Label);
        LayoutBox expected = Layout(oracle.Root, oracle.Label);
        Assert.That(actual, Is.EqualTo(expected));
        Assert.That(actual.BorderBox.Width, Is.GreaterThan(initialBox.BorderBox.Width));
        Assert.That(actual.BorderBox.X, Is.EqualTo(expectedGrownLeft));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(1));
        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore + 1));
        Assert.That(localCoordinator.PlacementReplacementCount, Is.GreaterThan(placementsBefore));
        Assert.That(localCoordinator.VisibilityCandidateRefreshCount, Is.GreaterThan(visibilityBefore));
        AssertLabelCaptureParity(localCoordinator.Capture(), local.Label,
            oracleCoordinator.Capture(), oracle.Label);
        AssertLabelCaptureParity(equalWidthFrame, local.Label, expectedEqualWidthFrame, oracle.Label);
    }

    private static void AssertSettledLabelParity(
        (UiRoot Root, Label Label, Label Sibling, UiElement Scroll, Button HitTarget) actual,
        ControlFrame actualFrame,
        (UiRoot Root, Label Label, Label Sibling, UiElement Scroll, Button HitTarget) expected,
        ControlFrame expectedFrame)
    {
        Assert.That(actual.Label.Text, Is.EqualTo(expected.Label.Text));
        Assert.That(actual.Sibling.Text, Is.EqualTo(expected.Sibling.Text));
        Assert.That(actual.Label.Foreground, Is.EqualTo(expected.Label.Foreground));
        Assert.That(actual.Root.TryGetLayoutBounds(actual.Label, out LayoutBox actualLabel), Is.True);
        Assert.That(expected.Root.TryGetLayoutBounds(expected.Label, out LayoutBox expectedLabel), Is.True);
        Assert.That(actualLabel, Is.EqualTo(expectedLabel));
        Assert.That(actual.Root.TryGetLayoutBounds(actual.Sibling, out LayoutBox actualSibling), Is.True);
        Assert.That(expected.Root.TryGetLayoutBounds(expected.Sibling, out LayoutBox expectedSibling), Is.True);
        Assert.That(actualSibling, Is.EqualTo(expectedSibling));
        Assert.That(actual.Scroll.ScrollOffsetY, Is.EqualTo(expected.Scroll.ScrollOffsetY));
        Assert.That(actual.Scroll.CommittedScrollExtent, Is.EqualTo(expected.Scroll.CommittedScrollExtent));
        Assert.That(actual.Scroll.HasCommittedAutoOverflow, Is.EqualTo(expected.Scroll.HasCommittedAutoOverflow));
        Assert.That(Layout(actual.Root, actual.HitTarget), Is.EqualTo(Layout(expected.Root, expected.HitTarget)));

        AssertLabelCaptureParity(actualFrame, actual.Label, expectedFrame, expected.Label);
        AssertLabelCaptureParity(actualFrame, actual.Sibling, expectedFrame, expected.Sibling);
    }

    private static void AssertLabelCaptureParity(
        ControlFrame actualFrame, Label actualLabel,
        ControlFrame expectedFrame, Label expectedLabel)
    {
        CapturedControl actualCapture = actualFrame.Controls.Single(control =>
            control.Drawing is PreparedLabelDrawing && ReferenceEquals(control.Origin, actualLabel));
        CapturedControl expectedCapture = expectedFrame.Controls.Single(control =>
            control.Drawing is PreparedLabelDrawing && ReferenceEquals(control.Origin, expectedLabel));
        Assert.That(actualCapture.Bounds, Is.EqualTo(expectedCapture.Bounds));
        Assert.That(actualCapture.ContentBounds, Is.EqualTo(expectedCapture.ContentBounds));
        Assert.That(actualCapture.Clip, Is.EqualTo(expectedCapture.Clip));

        PreparedLabelDrawing actualDrawing = (PreparedLabelDrawing)actualCapture.Drawing!;
        PreparedLabelDrawing expectedDrawing = (PreparedLabelDrawing)expectedCapture.Drawing!;
        Assert.That(actualDrawing.Foreground, Is.EqualTo(expectedDrawing.Foreground));
        Assert.That(actualDrawing.Layout.Width, Is.EqualTo(expectedDrawing.Layout.Width));
        Assert.That(actualDrawing.Layout.Height, Is.EqualTo(expectedDrawing.Layout.Height));
        Assert.That(actualDrawing.Layout.Lines.Select(line => line.Baseline),
            Is.EqualTo(expectedDrawing.Layout.Lines.Select(line => line.Baseline)));
        Assert.That(actualDrawing.Layout.Lines.SelectMany(line => line.Glyphs),
            Is.EqualTo(expectedDrawing.Layout.Lines.SelectMany(line => line.Glyphs)));
    }

    [Test]
    public void Local_label_prepare_falls_back_when_new_ink_does_not_fit_fixed_box()
    {
        var fixture = CreateFixture();
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        long fullBefore = coordinator.FullBlockCalculationCount;

        fixture.Label.Text = "overflow ink beyond the fixed label box";
        coordinator.Update(viewport);

        Assert.That(coordinator.LocalLabelPrepareCount, Is.Zero);
        Assert.That(coordinator.LocalLabelFallbackCount, Is.EqualTo(1));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore + 1));
    }

    [TestCase("fitting", 18, 1, true)]
    [TestCase("wrap this label across lines", 28, 2, true)]
    [TestCase("wrap this label across lines", 27, 2, false)]
    public void Tight_fixed_height_label_fit_matches_forced_full_layout(
        string text, double height, int expectedLines, bool shouldUseLocalPrepare)
    {
        var local = CreateFixture(height);
        var oracle = CreateFixture(height);
        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, PrepareText);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);
        ControlFrame oldLocalFrame = localCoordinator.Capture();
        ControlFrame oldOracleFrame = oracleCoordinator.Capture();
        long fullBefore = localCoordinator.FullBlockCalculationCount;
        long preparesBefore = localCoordinator.LocalLabelPrepareCount;
        long fallbacksBefore = localCoordinator.LocalLabelFallbackCount;
        long placementsBefore = localCoordinator.PlacementReplacementCount;
        long visibilityBefore = localCoordinator.VisibilityCandidateRefreshCount;

        local.Label.Text = text;
        oracle.Label.Text = text;
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();

        ControlFrame localFrame = localCoordinator.Capture();
        ControlFrame oracleFrame = oracleCoordinator.Capture();
        PreparedTextLayout localText = PreparedLabel(localFrame, local.Label).Layout;
        PreparedTextLayout oracleText = PreparedLabel(oracleFrame, oracle.Label).Layout;
        Assert.That(localText.Height, Is.EqualTo(expectedLines * 14));
        Assert.That(localText.Lines, Has.Count.EqualTo(expectedLines));
        Assert.That(localText.Lines.Select(line => line.Baseline), Is.EqualTo(oracleText.Lines.Select(line => line.Baseline)));
        Assert.That(localText.Lines.SelectMany(line => line.Glyphs), Is.EqualTo(oracleText.Lines.SelectMany(line => line.Glyphs)));
        Assert.That(localText.Height, Is.EqualTo(oracleText.Height));
        Assert.That(local.Label.Text, Is.EqualTo(oracle.Label.Text));
        Assert.That(local.Root.TryGetLayoutBounds(local.Label, out LayoutBox localLabelBox), Is.True);
        Assert.That(oracle.Root.TryGetLayoutBounds(oracle.Label, out LayoutBox oracleLabelBox), Is.True);
        Assert.That(localLabelBox, Is.EqualTo(oracleLabelBox));
        Assert.That(local.Root.TryGetLayoutBounds(local.Sibling, out LayoutBox localSiblingBox), Is.True);
        Assert.That(oracle.Root.TryGetLayoutBounds(oracle.Sibling, out LayoutBox oracleSiblingBox), Is.True);
        Assert.That(localSiblingBox, Is.EqualTo(oracleSiblingBox));
        CapturedControl localCapture = localFrame.Controls.First(control => control.Drawing is PreparedLabelDrawing);
        CapturedControl oracleCapture = oracleFrame.Controls.First(control => control.Drawing is PreparedLabelDrawing);
        Assert.That(localCapture.Bounds, Is.EqualTo(oracleCapture.Bounds));
        Assert.That(localCapture.ContentBounds, Is.EqualTo(oracleCapture.ContentBounds));
        Assert.That(localCapture.Clip, Is.EqualTo(oracleCapture.Clip));
        Assert.That(PreparedLabel(oldLocalFrame, local.Label).Layout.Lines, Has.Count.EqualTo(1));
        Assert.That(PreparedLabel(oldOracleFrame, oracle.Label).Layout.Lines, Has.Count.EqualTo(1));

        if (shouldUseLocalPrepare)
        {
            Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(preparesBefore + 1));
            Assert.That(localCoordinator.LocalLabelFallbackCount, Is.EqualTo(fallbacksBefore));
            Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore));
            Assert.That(localCoordinator.PlacementReplacementCount, Is.EqualTo(placementsBefore));
            Assert.That(localCoordinator.VisibilityCandidateRefreshCount, Is.EqualTo(visibilityBefore));
        }
        else
        {
            Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(preparesBefore));
            Assert.That(localCoordinator.LocalLabelFallbackCount, Is.EqualTo(fallbacksBefore + 1));
            Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore + 1));
        }
    }

    [Test]
    public void Mixed_structure_and_label_content_changes_use_full_layout()
    {
        var fixture = CreateFixture();
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        long fullBefore = coordinator.FullBlockCalculationCount;

        fixture.Label.Text = "wrap this label across lines";
        var added = new Label { Text = "new sibling" };
        added.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        added.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        added.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(18));
        fixture.Root.AddChild(added);
        coordinator.Update(viewport);

        Assert.That(coordinator.LocalLabelPrepareCount, Is.Zero);
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore + 1));
    }

    [Test]
    public void Hidden_page_label_text_is_used_when_the_page_is_shown()
    {
        var fixture = CreatePageFixture(pageVisible: false, labelText: "short");
        var boundLabel = new Label { Text = "bound short" };
        boundLabel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        boundLabel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        fixture.Page.AddChild(boundLabel);
        var model = new LabelTextSource("bound short");
        using var binding = UiBinding.BindOneWay(boundLabel, model, nameof(model.Value), source => source.Value,
            (target, value) => target.Text = value);
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 160);
        coordinator.Update(viewport);
        long fullBlockCalculationCount = coordinator.FullBlockCalculationCount;
        LayoutBox siblingBefore = Layout(fixture.Root, fixture.Sibling);
        LayoutBox hitBefore = Layout(fixture.Root, fixture.HitTarget);

        fixture.Label.Text = "first hidden direct value";
        fixture.Label.Text = "wrap this label across lines";
        model.Value = "first hidden bound value";
        model.Value = "wrap bound label across lines";
        Assert.That(coordinator.GetCompletedBlockLayout(), Is.Null,
            "The dirty-layout gate remains strict until the pending paint update completes.");
        coordinator.Update(viewport);

        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBlockCalculationCount));
        Assert.That(Layout(fixture.Root, fixture.Sibling), Is.EqualTo(siblingBefore));
        Assert.That(Layout(fixture.Root, fixture.HitTarget), Is.EqualTo(hitBefore));
        Assert.That(fixture.Root.TryGetLayoutBounds(fixture.Label, out _), Is.False);

        fixture.Page.LocalStyle.Set(StyleProperties.Opacity, 0d);
        fixture.Page.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        coordinator.Update(viewport);
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBlockCalculationCount + 1),
            "Changing display participation still performs an ordinary layout.");

        fixture.Page.LocalStyle.Set(StyleProperties.Opacity, 1d);
        coordinator.Update(viewport);
        LayoutBox siblingAfterReveal = Layout(fixture.Root, fixture.Sibling);
        fixture.TransparentLabel.Text = "transparent label becomes taller";
        coordinator.Update(viewport);
        Assert.That(Layout(fixture.Root, fixture.Sibling).BorderBox.Y, Is.GreaterThan(siblingAfterReveal.BorderBox.Y),
            "A transparent label still contributes its larger text height to the following sibling.");

        var expected = CreatePageFixture(pageVisible: true, labelText: "wrap this label across lines");
        expected.TransparentLabel.Text = "transparent label becomes taller";
        var expectedBoundLabel = new Label { Text = "wrap bound label across lines" };
        expectedBoundLabel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        expectedBoundLabel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        expected.Page.AddChild(expectedBoundLabel);
        using var expectedCoordinator = new ControlCoordinator(expected.Root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        expectedCoordinator.Update(viewport);
        ControlFrame actualFrame = coordinator.Capture();
        ControlFrame expectedFrame = expectedCoordinator.Capture();

        Assert.That(Layout(fixture.Root, fixture.Label), Is.EqualTo(Layout(expected.Root, expected.Label)));
        Assert.That(Layout(fixture.Root, boundLabel), Is.EqualTo(Layout(expected.Root, expectedBoundLabel)));
        Assert.That(Layout(fixture.Root, fixture.TransparentLabel), Is.EqualTo(Layout(expected.Root, expected.TransparentLabel)));
        Assert.That(Layout(fixture.Root, fixture.Sibling), Is.EqualTo(Layout(expected.Root, expected.Sibling)));
        Assert.That(Layout(fixture.Root, fixture.HitTarget), Is.EqualTo(Layout(expected.Root, expected.HitTarget)));
        Assert.That(fixture.Label.Text, Is.EqualTo("wrap this label across lines"));
        Assert.That(boundLabel.Text, Is.EqualTo("wrap bound label across lines"));
        PreparedTextLayout actualText = PreparedLabel(actualFrame, fixture.Label).Layout;
        PreparedTextLayout expectedText = PreparedLabel(expectedFrame, expected.Label).Layout;
        Assert.That(actualText.Lines.Count, Is.EqualTo(2), "The longer hidden text must reflow when the page is shown.");
        Assert.That(actualText.Lines.SelectMany(line => line.Glyphs.Select(glyph => glyph.Index)),
            Is.EqualTo(expectedText.Lines.SelectMany(line => line.Glyphs.Select(glyph => glyph.Index))));
        Assert.That(actualText.Lines.Select(line => line.Baseline),
            Is.EqualTo(expectedText.Lines.Select(line => line.Baseline)));
        PreparedTextLayout actualBoundText = PreparedLabel(actualFrame, boundLabel).Layout;
        PreparedTextLayout expectedBoundText = PreparedLabel(expectedFrame, expectedBoundLabel).Layout;
        Assert.That(actualBoundText.Lines.SelectMany(line => line.Glyphs.Select(glyph => glyph.Index)),
            Is.EqualTo(expectedBoundText.Lines.SelectMany(line => line.Glyphs.Select(glyph => glyph.Index))));
        Assert.That(actualBoundText.Lines.Select(line => line.Baseline),
            Is.EqualTo(expectedBoundText.Lines.Select(line => line.Baseline)));
        Assert.That(Layout(fixture.Root, fixture.Sibling).BorderBox.Y, Is.GreaterThan(siblingBefore.BorderBox.Y));

        Assert.That(coordinator.TryGetDisplayPlacement(fixture.HitTarget, out LogicalBounds hitBounds, out _), Is.True);
        Assert.That(expectedCoordinator.TryGetDisplayPlacement(expected.HitTarget, out LogicalBounds expectedHitBounds, out _), Is.True);
        Assert.That(hitBounds, Is.EqualTo(expectedHitBounds));
        Assert.That(hitBounds.Bottom, Is.LessThanOrEqualTo(viewport.Bottom));
        Assert.That(coordinator.PointerPressed(hitBounds.X + 4, hitBounds.Y + 4), Is.True);
        Assert.That(fixture.HitTarget.IsPressed, Is.True);
        coordinator.PointerReleased(hitBounds.X + 4, hitBounds.Y + 4);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Fitting_visible_label_update_stays_local_when_a_hidden_page_also_changes(bool hiddenFirst)
    {
        var fixture = CreatePageFixture(pageVisible: false, labelText: "hidden old");
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 160);
        coordinator.Update(viewport);

        long fullBefore = coordinator.FullBlockCalculationCount;
        long placementsBefore = coordinator.PlacementReplacementCount;
        long visibilityBefore = coordinator.VisibilityCandidateRefreshCount;
        long preparesBefore = coordinator.LocalLabelPrepareCount;

        if (hiddenFirst)
            fixture.Label.Text = "latest hidden wrapping value";

        fixture.Sibling.Text = "price 2";

        if (!hiddenFirst)
            fixture.Label.Text = "latest hidden wrapping value";

        Assert.That(coordinator.GetCompletedBlockLayout(), Is.Null,
            "Public layout reads stay strict until the pending local update completes.");
        coordinator.Update(viewport);

        Assert.That(coordinator.LocalLabelPrepareCount, Is.EqualTo(preparesBefore + 1),
            "Only the fitting visible price is prepared while the other page is hidden.");
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore));
        Assert.That(coordinator.PlacementReplacementCount, Is.EqualTo(placementsBefore));
        Assert.That(coordinator.VisibilityCandidateRefreshCount, Is.EqualTo(visibilityBefore));
        Assert.That(fixture.Label.Text, Is.EqualTo("latest hidden wrapping value"));
        Assert.That(fixture.Sibling.Text, Is.EqualTo("price 2"));

        using (ControlFrame visibleFrame = coordinator.Capture())
        {
            uint[] visibleGlyphs = PreparedLabel(visibleFrame, fixture.Sibling).Layout.Lines
                .SelectMany(line => line.Glyphs)
                .Select(glyph => glyph.Index)
                .ToArray();
            Assert.That(visibleGlyphs, Is.EqualTo("price 2".Select(character => (uint)character)));
        }

        Assert.That(coordinator.TryGetDisplayPlacement(fixture.HitTarget, out LogicalBounds visibleHitBounds, out _), Is.True);
        Assert.That(coordinator.PointerPressed(visibleHitBounds.X + 4, visibleHitBounds.Y + 4), Is.True);
        Assert.That(fixture.HitTarget.IsPressed, Is.True);
        coordinator.PointerReleased(visibleHitBounds.X + 4, visibleHitBounds.Y + 4);

        fixture.Page.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        coordinator.Update(viewport);

        var expected = CreatePageFixture(pageVisible: true, labelText: "latest hidden wrapping value");
        expected.Sibling.Text = "price 2";
        using var expectedCoordinator = new ControlCoordinator(expected.Root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        expectedCoordinator.Update(viewport);

        using ControlFrame actualFrame = coordinator.Capture();
        using ControlFrame expectedFrame = expectedCoordinator.Capture();
        Assert.That(Layout(fixture.Root, fixture.Label), Is.EqualTo(Layout(expected.Root, expected.Label)));
        Assert.That(Layout(fixture.Root, fixture.Sibling), Is.EqualTo(Layout(expected.Root, expected.Sibling)));
        Assert.That(Layout(fixture.Root, fixture.HitTarget), Is.EqualTo(Layout(expected.Root, expected.HitTarget)));
        PreparedTextLayout actualHiddenText = PreparedLabel(actualFrame, fixture.Label).Layout;
        PreparedTextLayout expectedHiddenText = PreparedLabel(expectedFrame, expected.Label).Layout;
        Assert.That(actualHiddenText.Lines, Has.Count.EqualTo(2));
        Assert.That(actualHiddenText.Lines.Select(line => line.Baseline),
            Is.EqualTo(expectedHiddenText.Lines.Select(line => line.Baseline)));
        Assert.That(actualHiddenText.Lines.SelectMany(line => line.Glyphs.Select(glyph => glyph.Index)),
            Is.EqualTo(expectedHiddenText.Lines.SelectMany(line => line.Glyphs.Select(glyph => glyph.Index))));
        Assert.That(coordinator.TryGetDisplayPlacement(fixture.HitTarget, out LogicalBounds hitBounds, out _), Is.True);
        Assert.That(expectedCoordinator.TryGetDisplayPlacement(expected.HitTarget, out LogicalBounds expectedHitBounds, out _), Is.True);
        Assert.That(hitBounds, Is.EqualTo(expectedHitBounds));
        Assert.That(coordinator.PointerPressed(hitBounds.X + 4, hitBounds.Y + 4), Is.True);
        Assert.That(fixture.HitTarget.IsPressed, Is.True);
        coordinator.PointerReleased(hitBounds.X + 4, hitBounds.Y + 4);
    }

    [Test]
    public void Interrupted_second_fitting_text_change_keeps_published_frame_and_retries_full_layout()
    {
        var fixture = CreateFixture();
        bool mutate = false;
        PlainTextPreparer prepare = (text, family, size, width, weight, _) =>
        {
            if (mutate && text == "reenter")
            {
                mutate = false;
                fixture.Label.Text = "changed during preparation";
            }
            return MakePreparedText(text, size, width);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, prepare);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        ControlFrame prior = coordinator.Capture();
        LayoutBox oldLabelBox = Layout(fixture.Root, fixture.Label);
        mutate = true;
        fixture.Label.Text = "first";
        fixture.Sibling.Text = "reenter";

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(viewport))!;
        Assert.That(error.Message, Does.Contain("changed during layout preparation"));
        Assert.That(coordinator.LocalLabelPrepareCount, Is.Zero);
        Assert.That(Layout(fixture.Root, fixture.Label), Is.EqualTo(oldLabelBox));
        Assert.That(PreparedLabel(prior, fixture.Label).Layout.Lines.Count, Is.EqualTo(1));
        Assert.That(PreparedLabel(prior, fixture.Sibling).Layout.Lines.Count, Is.EqualTo(1));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(1));

        coordinator.Update(viewport);
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(2));
        Assert.That(fixture.Label.Text, Is.EqualTo("changed during preparation"));
        Assert.That(fixture.Sibling.Text, Is.EqualTo("reenter"));
        Assert.That(coordinator.LocalLabelPrepareCount, Is.Zero);
        Assert.That(PreparedLabel(coordinator.Capture(), fixture.Label).Layout.Lines, Has.Count.EqualTo(2));
        Assert.That(PreparedLabel(coordinator.Capture(), fixture.Sibling).Layout.Lines, Has.Count.EqualTo(1));

        var expected = CreateFixture();
        expected.Label.Text = "changed during preparation";
        expected.Sibling.Text = "reenter";
        using var expectedCoordinator = new ControlCoordinator(expected.Root, static () => { }, PrepareText);
        expectedCoordinator.Update(viewport);
        AssertLabelCaptureParity(coordinator.Capture(), fixture.Label,
            expectedCoordinator.Capture(), expected.Label);
        AssertLabelCaptureParity(coordinator.Capture(), fixture.Sibling,
            expectedCoordinator.Capture(), expected.Sibling);
    }

    [Test]
    public void Local_prepare_exception_propagates_without_second_full_prepare()
    {
        var fixture = CreateFixture();
        bool failOnce = false;
        PlainTextPreparer prepare = (text, family, size, width, weight, _) =>
        {
            if (failOnce && text == "throw once")
            {
                failOnce = false;
                throw new InvalidOperationException("controlled local preparation failure");
            }
            return MakePreparedText(text, size, width);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, prepare);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        ControlFrame prior = coordinator.Capture();
        LayoutBox priorLabelBox = Layout(fixture.Root, fixture.Label);
        long replacementsBefore = coordinator.PlacementReplacementCount;
        long visibilityRefreshesBefore = coordinator.VisibilityCandidateRefreshCount;
        long fullBefore = coordinator.FullBlockCalculationCount;
        failOnce = true;
        fixture.Label.Text = "throw once";

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(viewport))!;
        Assert.That(error.Message, Is.EqualTo("controlled local preparation failure"));
        Assert.That(coordinator.LocalLabelFallbackCount, Is.Zero);
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore));
        Assert.That(coordinator.PlacementReplacementCount, Is.EqualTo(replacementsBefore));
        Assert.That(coordinator.VisibilityCandidateRefreshCount, Is.EqualTo(visibilityRefreshesBefore));
        Assert.That(Layout(fixture.Root, fixture.Label), Is.EqualTo(priorLabelBox));
        Assert.That(PreparedLabel(prior, fixture.Label).Layout.Lines, Has.Count.EqualTo(1));
        failOnce = false;
        Assert.DoesNotThrow(() => coordinator.Update(viewport));
        Assert.That(PreparedLabel(coordinator.Capture(), fixture.Label).Layout.Lines, Is.Not.Empty);
    }

    [Test]
    public void Repeated_root_layout_reuses_warmed_plain_text_measurement_and_preparation()
    {
        var fixture = CreatePlainTextCacheFixture();
        int measureCalls = 0, prepareCalls = 0;
        TextContentMeasurer measure = (text, _, _, _, _, _, _, _) =>
        {
            measureCalls++;
            return new TextContentMetrics(text.Length * 6, text.Length * 6, 14);
        };
        PlainTextPreparer prepare = (text, _, size, width, _, _) =>
        {
            prepareCalls++;
            return MakePreparedText(text, size, width);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, prepare, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 200, 120));
        using ControlFrame initial = coordinator.Capture();
        LayoutBox initialBox = Layout(fixture.Root, fixture.Label);
        int warmedMeasureCalls = measureCalls, warmedPrepareCalls = prepareCalls;

        fixture.Root.UpdateLayout();
        using ControlFrame repeated = coordinator.Capture();

        Assert.That(warmedMeasureCalls, Is.GreaterThan(0));
        Assert.That(warmedPrepareCalls, Is.GreaterThan(0));
        Assert.That(measureCalls, Is.EqualTo(warmedMeasureCalls));
        Assert.That(prepareCalls, Is.EqualTo(warmedPrepareCalls));
        Assert.That(Layout(fixture.Root, fixture.Label), Is.EqualTo(initialBox));
        Assert.That(PreparedLabel(repeated, fixture.Label).Layout.Lines,
            Is.EqualTo(PreparedLabel(initial, fixture.Label).Layout.Lines));
    }

    [Test]
    public void Explicit_font_family_assignment_bypasses_warmed_measurement_cache()
    {
        var fixture = CreatePlainTextCacheFixture();
        const string family = "Cache acceptance family";
        fixture.Root.SetStyleSheets([new StyleSheet([
            new StyleRule("label", new StyleDeclaration<string?>(StyleProperties.FontFamily,
                StyleValue<string?>.From(family)))
        ])]);
        int measureCalls = 0;
        TextContentMeasurer measure = (text, _, _, _, _, _, _, _) =>
        {
            measureCalls++;
            return new TextContentMetrics(text.Length * 6, text.Length * 6, 14);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 200, 120));
        int beforeAssignment = measureCalls;

        fixture.Label.FontFamily = family;
        fixture.Root.UpdateLayout();
        int afterAssignment = measureCalls;
        fixture.Root.UpdateLayout();

        Assert.That(beforeAssignment, Is.GreaterThan(0));
        Assert.That(afterAssignment, Is.GreaterThan(beforeAssignment),
            "An explicit family request must reach the provider despite matching cached metrics.");
        Assert.That(measureCalls, Is.GreaterThan(afterAssignment),
            "Repeated explicit family requests continue to bypass measurement caching.");
    }

    [Test]
    public void Scale_invalidation_clears_text_cache_and_recomputes_label_geometry()
    {
        var fixture = CreatePlainTextCacheFixture();
        int measureCalls = 0, prepareCalls = 0;
        double providerScale = 1;
        TextContentMeasurer measure = (text, _, _, _, _, _, _, _) =>
        {
            measureCalls++;
            double width = text.Length * 6 * providerScale;
            return new TextContentMetrics(width, width, 14 * providerScale);
        };
        PlainTextPreparer prepare = (text, _, size, width, _, _) =>
        {
            prepareCalls++;
            return new PreparedTextLayout(size, width, 14 * providerScale,
                [new PreparedTextLine(10 * providerScale,
                    [new PreparedGlyph(1, 4, 0, 0, 0)], 14 * providerScale)]);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, prepare, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 200, 120));
        using ControlFrame beforeScaleFrame = coordinator.Capture();
        LayoutBox beforeScale = Layout(fixture.Root, fixture.Label);
        int warmedMeasureCalls = measureCalls, warmedPrepareCalls = prepareCalls;
        providerScale = 1.5;

        coordinator.InvalidateTextGeometry();
        coordinator.Update(new LogicalBounds(0, 0, 200, 120));
        using ControlFrame afterScaleFrame = coordinator.Capture();
        LayoutBox afterScale = Layout(fixture.Root, fixture.Label);

        Assert.That(warmedMeasureCalls, Is.GreaterThan(0));
        Assert.That(warmedPrepareCalls, Is.GreaterThan(0));
        Assert.That(measureCalls, Is.GreaterThan(warmedMeasureCalls));
        Assert.That(prepareCalls, Is.GreaterThan(warmedPrepareCalls));
        Assert.That(afterScale.BorderBox.Height, Is.GreaterThan(beforeScale.BorderBox.Height));
        Assert.That(PreparedLabel(afterScaleFrame, fixture.Label).Layout.Height,
            Is.GreaterThan(PreparedLabel(beforeScaleFrame, fixture.Label).Layout.Height));
    }

    [Test]
    public void Separate_coordinator_does_not_reuse_another_roots_warmed_text_entries()
    {
        int measureCalls = 0, prepareCalls = 0;
        TextContentMeasurer measure = (text, _, _, _, _, _, _, _) =>
        {
            measureCalls++;
            return new TextContentMetrics(text.Length * 6, text.Length * 6, 14);
        };
        PlainTextPreparer prepare = (text, _, size, width, _, _) =>
        {
            prepareCalls++;
            return MakePreparedText(text, size, width);
        };
        var first = CreatePlainTextCacheFixture();
        using (var firstCoordinator = new ControlCoordinator(first.Root, static () => { }, prepare, measureText: measure))
        {
            firstCoordinator.Update(new LogicalBounds(0, 0, 200, 120));
            using ControlFrame firstCapture = firstCoordinator.Capture();
            first.Root.UpdateLayout();
            using ControlFrame firstRepeated = firstCoordinator.Capture();
        }
        int firstMeasureCalls = measureCalls, firstPrepareCalls = prepareCalls;
        var second = CreatePlainTextCacheFixture();
        using (var secondCoordinator = new ControlCoordinator(second.Root, static () => { }, prepare, measureText: measure))
        {
            secondCoordinator.Update(new LogicalBounds(0, 0, 200, 120));
            using ControlFrame secondCapture = secondCoordinator.Capture();
        }

        Assert.That(firstMeasureCalls, Is.GreaterThan(0));
        Assert.That(firstPrepareCalls, Is.GreaterThan(0));
        Assert.That(measureCalls, Is.GreaterThan(firstMeasureCalls));
        Assert.That(prepareCalls, Is.GreaterThan(firstPrepareCalls));
    }

    private static (UiRoot Root, Label Label) CreatePlainTextCacheFixture()
    {
        var root = new UiRoot();
        var label = new Label { Text = "cache text" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(label);
        return (root, label);
    }

    private static TextContentMetrics MeasureFixtureText(string text, string? fontFamily, double fontSize, bool wrap, FontWeight weight, object? fontFamilyRequestIdentity, bool includeBaseline = false, TextSpacing spacing = default) =>
        new(text.Length * 6, text.Length * 6, 14);

    private static (UiRoot Root, Label Label) CreateInheritedFontFixture(double fontSize)
    {
        var fixture = CreatePlainTextCacheFixture();
        fixture.Root.LocalStyle.Set(StyleProperties.FontSize, fontSize);
        fixture.Root.SetStyleSheets([new StyleSheet([
            new StyleRule("label", new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.Inherit))])]);
        return fixture;
    }

    [Test]
    public void Inherited_oversized_label_font_keeps_completed_frame_and_recovers_against_fresh_layout()
    {
        const double initialFontSize = 18;
        const double recoveredFontSize = 20;
        var fixture = CreateInheritedFontFixture(initialFontSize);
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText, measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        using ControlFrame priorFrame = coordinator.Capture();
        LayoutBox priorBox = Layout(fixture.Root, fixture.Label);
        CapturedControl priorCapture = priorFrame.Controls.Single(control => control.Drawing is PreparedLabelDrawing);
        PreparedTextLayout priorText = PreparedLabel(priorFrame, fixture.Label).Layout;
        Assert.That(priorText.FontSize, Is.EqualTo(initialFontSize));
        Assert.That(priorText.Height, Is.EqualTo(14));
        Assert.That(priorText.Lines, Has.Count.EqualTo(1));

        fixture.Root.LocalStyle.Set(StyleProperties.FontSize, 257d);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(viewport))!;
        Assert.That(error.Message, Does.Contain("Label"));
        Assert.That(error.Message, Does.Contain("font-size"));
        Assert.That(error.Message, Does.Contain("no greater than 256 logical pixels"));
        Assert.That(Layout(fixture.Root, fixture.Label), Is.EqualTo(priorBox));
        Assert.That(PreparedLabel(priorFrame, fixture.Label).Layout.FontSize, Is.EqualTo(initialFontSize));
        Assert.That(PreparedLabel(priorFrame, fixture.Label).Layout.Height, Is.EqualTo(14));
        Assert.That(PreparedLabel(priorFrame, fixture.Label).Layout.Lines, Has.Count.EqualTo(1));
        Assert.That(priorFrame.Controls.Single(control => control.Drawing is PreparedLabelDrawing).Bounds,
            Is.EqualTo(priorCapture.Bounds));

        fixture.Root.LocalStyle.Set(StyleProperties.FontSize, recoveredFontSize);
        coordinator.Update(viewport);
        using ControlFrame recoveredFrame = coordinator.Capture();
        var fresh = CreateInheritedFontFixture(recoveredFontSize);
        using var freshCoordinator = new ControlCoordinator(fresh.Root, static () => { }, PrepareText, measureText: MeasureFixtureText);
        freshCoordinator.Update(viewport);
        using ControlFrame freshFrame = freshCoordinator.Capture();

        PreparedTextLayout recoveredText = PreparedLabel(recoveredFrame, fixture.Label).Layout;
        PreparedTextLayout freshText = PreparedLabel(freshFrame, fresh.Label).Layout;
        Assert.That(fixture.Label.Text, Is.EqualTo("cache text"));
        Assert.That(recoveredText.FontSize, Is.EqualTo(recoveredFontSize));
        Assert.That(recoveredText.Height, Is.EqualTo(14));
        Assert.That(recoveredText.Lines, Has.Count.EqualTo(1));
        Assert.That(Layout(fixture.Root, fixture.Label), Is.EqualTo(Layout(fresh.Root, fresh.Label)));
        Assert.That(recoveredFrame.Controls.Single(control => control.Drawing is PreparedLabelDrawing).Bounds,
            Is.EqualTo(freshFrame.Controls.Single(control => control.Drawing is PreparedLabelDrawing).Bounds));
        Assert.That(recoveredText.FontSize, Is.EqualTo(freshText.FontSize));
        Assert.That(recoveredText.Height, Is.EqualTo(freshText.Height));
        Assert.That(recoveredText.Lines, Has.Count.EqualTo(freshText.Lines.Count));
    }

    [Test]
    public void Same_hit_hover_allocation_is_reported_with_correct_hover_and_click_routing()
    {
        const int smallControlCount = 16;
        const int largeControlCount = 512;
        var viewport = new LogicalBounds(0, 0, 200, 200);

        PointerMoveFixture small = PointerMoveFixture.Create(smallControlCount, viewport);
        PointerMoveFixture large = PointerMoveFixture.Create(largeControlCount, viewport);
        using (small)
        using (large)
        {
            LogicalBounds smallFirst = Layout(small.Root, small.Buttons[0]).BorderBox;
            LogicalBounds smallSecond = Layout(small.Root, small.Buttons[1]).BorderBox;
            LogicalBounds largeFirst = Layout(large.Root, large.Buttons[0]).BorderBox;
            double smallFirstX = smallFirst.X + smallFirst.Width / 2;
            double smallFirstY = smallFirst.Y + smallFirst.Height / 2;
            double smallSecondX = smallSecond.X + smallSecond.Width / 2;
            double smallSecondY = smallSecond.Y + smallSecond.Height / 2;
            double largeFirstX = largeFirst.X + largeFirst.Width / 2;
            double largeFirstY = largeFirst.Y + largeFirst.Height / 2;

            small.Coordinator.PointerMoved(smallFirstX, smallFirstY);
            small.Coordinator.Update(viewport);
            large.Coordinator.PointerMoved(largeFirstX, largeFirstY);
            large.Coordinator.Update(viewport);

            long beforeSmallSameHit = GC.GetAllocatedBytesForCurrentThread();
            small.Coordinator.PointerMoved(smallFirstX, smallFirstY);
            long smallSameHitBytes = GC.GetAllocatedBytesForCurrentThread() - beforeSmallSameHit;
            bool smallSameHitFirstHovered = small.Buttons[0].IsHovered;

            long beforeSmallCrossing = GC.GetAllocatedBytesForCurrentThread();
            small.Coordinator.PointerMoved(smallSecondX, smallSecondY);
            long smallCrossingBytes = GC.GetAllocatedBytesForCurrentThread() - beforeSmallCrossing;
            bool smallCrossingRetiredFirst = !small.Buttons[0].IsHovered;
            bool smallCrossingHoveredSecond = small.Buttons[1].IsHovered;

            long beforeLargeSameHit = GC.GetAllocatedBytesForCurrentThread();
            large.Coordinator.PointerMoved(largeFirstX, largeFirstY);
            long largeSameHitBytes = GC.GetAllocatedBytesForCurrentThread() - beforeLargeSameHit;
            bool largeSameHitFirstHovered = large.Buttons[0].IsHovered;
            bool largeSameHitNoOtherHovered = large.Buttons.Skip(1).All(button => !button.IsHovered);

            TestContext.Progress.WriteLine(
                $"Same-hit PointerMoved allocations: {smallControlCount} controls={smallSameHitBytes} B; {largeControlCount} controls={largeSameHitBytes} B. Sibling crossing on {smallControlCount} controls={smallCrossingBytes} B.");

            Assert.That(smallSameHitFirstHovered, Is.True);
            Assert.That(smallCrossingRetiredFirst, Is.True);
            Assert.That(smallCrossingHoveredSecond, Is.True);
            Assert.That(largeSameHitFirstHovered, Is.True);
            Assert.That(largeSameHitNoOtherHovered, Is.True);

            int firstClicks = 0;
            int secondClicks = 0;
            small.Buttons[0].Click += (_, _) => firstClicks++;
            small.Buttons[1].Click += (_, _) => secondClicks++;
            Assert.That(small.Coordinator.PointerPressed(smallSecondX, smallSecondY), Is.True);
            small.Coordinator.PointerReleased(smallSecondX, smallSecondY);
            Assert.That(firstClicks, Is.Zero);
            Assert.That(secondClicks, Is.EqualTo(1));
        }
    }

    [Test]
    public void Focused_textbox_edit_capture_allocation_does_not_scale_with_inert_siblings()
    {
        const int smallSiblingCount = 16;
        const int largeSiblingCount = 512;
        var viewport = new LogicalBounds(0, 0, 240, 20000);

        long Measure(int siblingCount)
        {
            using var root = new UiRoot();
            root.SetStyleSheets([new StyleSheet([
                new StyleRule("button", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                    StyleValue<TransitionList>.From(new TransitionList(
                        new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear)))))])]);
            var editor = new TextBox { Text = "warm" };
            editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            root.AddChild(editor);

            for (int index = 0; index < siblingCount; index++)
                root.AddChild(CreateHoverButton($"sibling-{index}"));

            using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
            coordinator.Update(viewport);
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
            coordinator.Update(viewport);

            coordinator.InputText("x");
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));

            const int edits = 12;
            bool focusStayed = true;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < edits; index++)
            {
                coordinator.InputText("x");
                var focus = coordinator.CaptureKeyboardFocus();
                focusStayed &= ReferenceEquals(focus.Control, editor);
            }

            long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(focusStayed, Is.True);
            Assert.That(editor.Text, Is.EqualTo("warm" + new string('x', edits + 1)));
            return allocatedBytes;
        }

        long smallBytes = Measure(smallSiblingCount);
        long largeBytes = Measure(largeSiblingCount);
        Assert.That(largeBytes, Is.LessThan(smallBytes * 2),
            "Settled text edits should not allocate in proportion to unrelated root siblings.");
    }

    [Test]
    public void Settled_text_edit_preserves_selection_and_caret_beside_idle_list()
    {
        using var root = new UiRoot();
        var editor = new TextBox { Text = "hello world" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var list = new ListBox();
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var firstItem = new ListItem("First");
        var selectedItem = new ListItem("Selected");
        list.AddItem(firstItem);
        list.AddItem(selectedItem);
        list.SetSelectedItems([selectedItem]);
        root.AddChild(editor);
        root.AddChild(list);

        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 240, 120);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        coordinator.Update(viewport);

        editor.Select(6, 5);
        Assert.That(editor.SelectionStart, Is.EqualTo(6));
        Assert.That(editor.SelectionLength, Is.EqualTo(5));
        coordinator.InputText("Gubb");
        coordinator.Update(viewport);

        Assert.That(editor.Text, Is.EqualTo("hello Gubb"));
        Assert.That(editor.Caret, Is.EqualTo(editor.Text.Length));
        Assert.That(editor.Anchor, Is.EqualTo(editor.Caret));
        Assert.That(editor.SelectionLength, Is.Zero);
        Assert.That(list.SelectedItems, Is.EqualTo(new[] { selectedItem }));
    }

    [Test]
    public void Placeholder_change_during_active_transition_updates_style_and_keeps_transition_running()
    {
        using var root = new UiRoot();
        var editor = new TextBox { Placeholder = "Name" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(editor);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("input", new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(100)))),
            new StyleRule("input", new StyleDeclaration<double>(StyleProperties.Opacity,
                StyleValue<double>.From(0.5))),
            new StyleRule("input:placeholder-shown", new StyleDeclaration<LayoutLength>(LayoutProperties.Width,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(60)))),
            new StyleRule("input:placeholder-shown", new StyleDeclaration<double>(StyleProperties.Opacity,
                StyleValue<double>.From(1))),
            new StyleRule("input", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                StyleValue<TransitionList>.From(new TransitionList(
                    new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear)))))])]);

        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 240, 100);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        Assert.That(Layout(root, editor).BorderBox.Width, Is.EqualTo(60));

        coordinator.InputText("A");
        var firstEditFocus = coordinator.CaptureKeyboardFocus();
        Assert.That(firstEditFocus.Control, Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("A"));
        Assert.That(Layout(root, editor).BorderBox.Width, Is.EqualTo(100));
        Assert.That(editor.HasActiveOpacityTransition, Is.True);

        coordinator.InputText("B");
        var focus = coordinator.CaptureKeyboardFocus();

        Assert.That(focus.Control, Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("AB"));
        Assert.That(Layout(root, editor).BorderBox.Width, Is.EqualTo(100));
        Assert.That(editor.HasActiveOpacityTransition, Is.True);
    }

    [TestCase("input:placeholder-shown")]
    [TestCase("textarea:placeholder-shown")]
    [TestCase(null)]
    public void Placeholder_edits_only_rematch_the_editor_for_direct_or_absent_rules(string? selector)
    {
        using var root = new UiRoot();
        Control editor;
        if (selector == "textarea:placeholder-shown")
        {
            editor = new TextEditor { Placeholder = "Name" };
            root.SetStyleSheets([new StyleSheet([new StyleRule(selector,
                new StyleDeclaration<RgbColor?>(StyleProperties.TextEditorPlaceholderColor,
                    StyleValue<RgbColor?>.From(new RgbColor(12, 34, 56))))])]);
        }
        else
        {
            editor = new TextBox { Placeholder = "Name" };
            if (selector is not null)
                root.SetThemeStyleSheets([Gubb.Themes.SuppliedThemes.GubbLight]);
        }

        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(editor);
        var unrelated = AddTrackingLabel(root);

        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 100);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        coordinator.Update(viewport);

        EffectiveStyle<RgbColor?> PlaceholderColour()
        {
            Assert.That(editor.TryGetEffectiveStyle(StyleProperties.TextEditorPlaceholderColor,
                out EffectiveStyle<RgbColor?> colour), Is.True);
            return colour;
        }

        var shown = PlaceholderColour();
        if (selector is not null)
            Assert.That(shown.Source.Selector, Is.EqualTo(selector));

        int contributions = unrelated.FrameworkContributionCount;
        coordinator.InputText("A");
        coordinator.Update(viewport);
        Assert.That(unrelated.FrameworkContributionCount, Is.EqualTo(contributions));
        var hidden = PlaceholderColour();
        if (selector is not null)
            Assert.That(hidden.Source.Selector, Is.Not.EqualTo(selector));

        // Reapplying the sheets forces matching on the whole form.
        root.SetStyleSheets(root.StyleSheets);
        coordinator.Update(viewport);
        Assert.That(PlaceholderColour(), Is.EqualTo(hidden));

        contributions = unrelated.FrameworkContributionCount;
        Assert.That(coordinator.EditorKeyPressed(EditorKey.Backspace, shift: false, control: false), Is.True);
        coordinator.Update(viewport);
        Assert.That(unrelated.FrameworkContributionCount, Is.EqualTo(contributions));
        Assert.That(PlaceholderColour(), Is.EqualTo(shown));
    }

    [Test]
    public void Placeholder_sibling_rule_updates_the_hint_without_broadening_ordinary_hover()
    {
        using var root = new UiRoot();
        var editor = new TextBox { Placeholder = "Name" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(editor);
        var hint = AddTrackingLabel(root);
        hint.Id = "hint";
        var button = CreateHoverButton("hover");
        root.AddChild(button);

        var shown = new RgbaColor(12, 34, 56, 255);
        var hidden = new RgbaColor(80, 90, 100, 255);
        var hover = new RgbaColor(40, 50, 60, 255);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#hint", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(hidden))),
            new StyleRule("input:placeholder-shown + #hint", new StyleDeclaration<RgbaColor?>(
                StyleProperties.BackgroundColor, StyleValue<RgbaColor?>.From(shown))),
            new StyleRule("button:hover", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(hover)))])]);

        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 100);
        coordinator.Update(viewport);
        AssertBackground(hint, shown);

        int hoverContributions = hint.FrameworkContributionCount;
        LayoutBox buttonBounds = Layout(root, button);
        coordinator.PointerMoved(buttonBounds.BorderBox.X + 2, buttonBounds.BorderBox.Y + 2);
        coordinator.Update(viewport);
        AssertBackground(button, hover);
        Assert.That(hint.FrameworkContributionCount, Is.EqualTo(hoverContributions));

        editor.Placeholder = string.Empty;
        coordinator.Update(viewport);
        AssertBackground(hint, hidden);

        editor.Placeholder = "Name";
        coordinator.Update(viewport);
        AssertBackground(hint, shown);
    }

    [Test]
    public void Placeholder_change_does_not_hide_an_unrelated_class_change()
    {
        using var root = new UiRoot();
        var editor = new TextBox { Placeholder = "Name" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(editor);
        var hint = AddTrackingLabel(root);
        var colour = new RgbaColor(20, 40, 60, 255);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".notice",
            new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(colour)))])]);

        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 100);
        coordinator.Update(viewport);

        hint.AddClass("notice");
        editor.Text = "A";
        coordinator.Update(viewport);
        AssertBackground(hint, colour);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Textbox_focus_capture_preserves_pending_label_work_without_resolving_unaffected_framework_styles(
        bool changeBackgroundFirst)
    {
        using var root = new UiRoot();
        var editor = new TextBox { Text = "warm", Id = "focused-editor" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var label = new StyleResolutionTrackingLabel { Text = "before" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        root.AddChild(editor);
        root.AddChild(label);
        var focusedBackground = new RgbaColor(18, 64, 110, 255);
        var unfocusedBackground = new RgbaColor(235, 239, 243, 255);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("input", new StyleDeclaration<double>(StyleProperties.FontSize,
                StyleValue<double>.From(14))),
            new StyleRule("button:hover", new StyleDeclaration<LayoutDisplay>(LayoutProperties.Display,
                StyleValue<LayoutDisplay>.From(LayoutDisplay.None))),
            new StyleRule("#focused-editor", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(unfocusedBackground))),
            new StyleRule("#focused-editor:focus", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(focusedBackground)))])]);

        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        coordinator.Update(viewport);

        Assert.That(editor.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> focusedStyle), Is.True);
        Assert.That(focusedStyle.Value, Is.EqualTo(focusedBackground));

        coordinator.InputText("x");
        long frameworkContributionsBeforeCapture = label.FrameworkContributionCount;
        var background = new RgbaColor(41, 82, 123, 255);
        if (changeBackgroundFirst)
        {
            label.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)background);
            label.Text = "pending text";
        }
        else
        {
            label.Text = "pending text";
            label.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)background);
        }

        var focus = coordinator.CaptureKeyboardFocus();
        ControlFrame frame = coordinator.Capture();

        Assert.That(focus.Control, Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("warmx"));
        Assert.That(editor.Caret, Is.EqualTo(editor.Text.Length));
        Assert.That(editor.Anchor, Is.EqualTo(editor.Caret));
        Assert.That(PreparedLabel(frame, label).Layout.Lines, Has.Count.EqualTo(2));
        Assert.That(label.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> effectiveBackground), Is.True);
        Assert.That(effectiveBackground.Value, Is.EqualTo(background));
        Assert.That(effectiveBackground.Source.Origin, Is.EqualTo(StyleOrigin.Local));
        Assert.That(label.FrameworkContributionCount, Is.EqualTo(frameworkContributionsBeforeCapture));

        coordinator.SetKeyboardFocus(false);
        coordinator.Update(viewport);

        Assert.That(coordinator.IsFocusedControlForOwner(editor), Is.False);
        Assert.That(editor.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> restoredBackground), Is.True);
        Assert.That(restoredBackground.Value, Is.EqualTo(unfocusedBackground));
        Assert.That(label.FrameworkContributionCount, Is.EqualTo(frameworkContributionsBeforeCapture));
    }

    [Test]
    public void Settled_button_hover_reuses_typed_styles_with_each_supplied_theme()
    {
        StyleSheet[] themes =
        [
            Gubb.Themes.SuppliedThemes.GubbLight,
            Gubb.Themes.SuppliedThemes.GubbDark,
            Gubb.Themes.SuppliedThemes.WindowsXpBlue,
            Gubb.Themes.SuppliedThemes.Windows7
        ];

        foreach (StyleSheet theme in themes)
        {
            using var root = new UiRoot();
            var first = new Button("first") { Id = "first" };
            var second = new Button("second") { Id = "second" };
            var assigned = new UiElement { Id = "assigned" };
            var hoverParent = new UiElement { Id = "hover-parent" };
            var hoverChild = new StyleResolutionTrackingLabel { Text = "child" };
            var unaffectedChild = new StyleResolutionTrackingLabel { Text = "unaffected" };

            foreach (UiElement element in new UiElement[] { first, second, assigned })
            {
                element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
                element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
                element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
            }

            hoverParent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            hoverParent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            hoverParent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(56));

            hoverChild.AddClass("hover-child");
            hoverChild.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            hoverChild.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            hoverChild.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            unaffectedChild.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            unaffectedChild.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            unaffectedChild.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            hoverParent.AddChild(hoverChild);
            hoverParent.AddChild(unaffectedChild);
            root.AddChild(first);
            root.AddChild(second);
            root.AddChild(assigned);
            root.AddChild(hoverParent);
            root.SetThemeStyleSheets([theme]);
            root.SetStyleSheets([new StyleSheet([
                new StyleRule("#first", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                    StyleValue<RgbaColor?>.From(new RgbaColor(10, 20, 30, 255)))),
                new StyleRule("#first:hover", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                    StyleValue<RgbaColor?>.From(new RgbaColor(40, 50, 60, 255)))),
                new StyleRule("#second", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                    StyleValue<RgbaColor?>.From(new RgbaColor(70, 80, 90, 255)))),
                new StyleRule("#second:hover", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                    StyleValue<RgbaColor?>.From(new RgbaColor(100, 110, 120, 255)))),
                new StyleRule("#assigned:hover", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                    StyleValue<RgbaColor?>.From(new RgbaColor(130, 140, 150, 255)))),
                new StyleRule("#hover-parent", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(new RgbaColor(4, 5, 6, 255)))),
                new StyleRule(".hover-child:hover",
                    new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                        StyleValue<RgbaColor>.From(new RgbaColor(7, 8, 9, 255))))])]);

            using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
                measureText: MeasureFixtureText);
            var viewport = new LogicalBounds(0, 0, 160, 140);
            coordinator.Update(viewport);
            coordinator.Update(viewport);

            LogicalBounds firstBounds = Layout(root, first).BorderBox;
            LogicalBounds secondBounds = Layout(root, second).BorderBox;
            LogicalBounds childBounds = Layout(root, hoverChild).BorderBox;
            long unaffectedContributions = unaffectedChild.FrameworkContributionCount;
            double firstX = firstBounds.X + firstBounds.Width / 2;
            double firstY = firstBounds.Y + firstBounds.Height / 2;
            double secondX = secondBounds.X + secondBounds.Width / 2;
            double secondY = secondBounds.Y + secondBounds.Height / 2;

            coordinator.PointerMoved(firstX, firstY);
            coordinator.Update(viewport);
            AssertBackground(first, new RgbaColor(40, 50, 60, 255));
            Assert.That(first.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
                out EffectiveStyle<RgbaColor?> firstHover), Is.True);
            Assert.That(firstHover.Source.Selector, Is.EqualTo("#first:hover"));
            long hoverChildContributions = hoverChild.FrameworkContributionCount;

            hoverChild.Text = "updated visible content";
            coordinator.Update(viewport);
            Assert.That(hoverChild.FrameworkContributionCount, Is.EqualTo(hoverChildContributions));

            coordinator.PointerMoved(secondX, secondY);
            coordinator.Update(viewport);
            AssertBackground(first, new RgbaColor(10, 20, 30, 255));
            AssertBackground(second, new RgbaColor(100, 110, 120, 255));
            Assert.That(hoverChild.FrameworkContributionCount, Is.EqualTo(hoverChildContributions));

            coordinator.PointerMoved(firstX, firstY);
            coordinator.Update(viewport);
            AssertBackground(first, new RgbaColor(40, 50, 60, 255));
            AssertBackground(second, new RgbaColor(70, 80, 90, 255));
            Assert.That(hoverChild.FrameworkContributionCount, Is.EqualTo(hoverChildContributions));

            Assert.That(hoverParent.TryGetEffectiveStyle(StyleProperties.Color,
                out EffectiveStyle<RgbaColor> parentColour), Is.True);
            RgbaColor parentColourBefore = parentColour.Value;
            coordinator.PointerMoved(childBounds.X + childBounds.Width / 2,
                childBounds.Y + childBounds.Height / 2);
            coordinator.Update(viewport);

            Assert.That(hoverParent.IsHovered, Is.True);
            Assert.That(hoverChild.IsHovered, Is.True);
            Assert.That(unaffectedChild.FrameworkContributionCount, Is.EqualTo(unaffectedContributions));
            Assert.That(hoverParent.TryGetEffectiveStyle(StyleProperties.Color,
                out EffectiveStyle<RgbaColor> unchangedParentColour), Is.True);
            Assert.That(unchangedParentColour.Value, Is.EqualTo(parentColourBefore));
            Assert.That(hoverChild.TryGetEffectiveStyle(StyleProperties.Color,
                out EffectiveStyle<RgbaColor> childHover), Is.True);
            Assert.That(childHover.Value, Is.EqualTo(new RgbaColor(7, 8, 9, 255)));
            Assert.That(childHover.Source.Selector, Is.EqualTo(".hover-child:hover"));
            Assert.That(hoverChild.FrameworkContributionCount, Is.GreaterThan(hoverChildContributions));

            coordinator.PointerMoved(firstX, firstY);
            coordinator.Update(viewport);
            Assert.That(hoverChild.IsHovered, Is.False);
            Assert.That(unaffectedChild.FrameworkContributionCount, Is.EqualTo(unaffectedContributions));

            LogicalBounds assignedBounds = Layout(root, assigned).BorderBox;
            RgbaColor firstLocal = new(170, 180, 190, 255);
            RgbaColor latestLocal = new(200, 210, 220, 255);
            assigned.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)firstLocal);
            assigned.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)latestLocal);
            Assert.That(assigned.TryGetUnanimatedStyleBoxed(StyleProperties.BackgroundColor,
                out IEffectiveStyle localOutputBeforeHover), Is.True);

            coordinator.PointerMoved(assignedBounds.X + assignedBounds.Width / 2,
                assignedBounds.Y + assignedBounds.Height / 2);
            coordinator.Update(viewport);
            Assert.That(assigned.IsHovered, Is.True);
            Assert.That(assigned.TryGetUnanimatedStyleBoxed(StyleProperties.BackgroundColor,
                out IEffectiveStyle localOutputAfterHover), Is.True);
            Assert.That(localOutputAfterHover.ValueUntyped, Is.EqualTo(latestLocal));
            Assert.That(localOutputAfterHover.Source.Origin, Is.EqualTo(StyleOrigin.Local));
            Assert.That(localOutputAfterHover, Is.SameAs(localOutputBeforeHover));
            Assert.That(unaffectedChild.FrameworkContributionCount, Is.EqualTo(unaffectedContributions));

            var freshResolver = new StyleResolver();
            freshResolver.Update(root, viewport.Width, viewport.Height);
            Assert.That(assigned.TryGetUnanimatedStyleBoxed(StyleProperties.BackgroundColor,
                out IEffectiveStyle freshOutput), Is.True);
            Assert.That(freshOutput.ValueUntyped, Is.EqualTo(localOutputAfterHover.ValueUntyped));
            Assert.That(freshOutput.Source, Is.EqualTo(localOutputAfterHover.Source));
        }
    }

    [Test]
    public void Grouped_indirect_hover_rule_updates_hint_on_entry_and_exit()
    {
        using var root = new UiRoot();
        var header = new Button("header") { Id = "header" };
        var hint = new Label { Id = "hint", Text = "hint" };
        foreach (UiElement element in new UiElement[] { header, hint })
        {
            element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        }

        hint.AddClass("hint");
        header.AddClass("header");
        root.AddChild(header);
        root.AddChild(hint);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".hint:is(.header:hover + .hint), #grouped-fallback",
                new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                    StyleValue<RgbaColor>.From(new RgbaColor(12, 34, 56, 255))))])]);

        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 160, 120);
        coordinator.Update(viewport);
        coordinator.Update(viewport);
        Assert.That(hint.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> originalColour), Is.True);
        LayoutBox headerBounds = Layout(root, header);
        coordinator.PointerMoved(headerBounds.BorderBox.X + 4, headerBounds.BorderBox.Y + 4);
        coordinator.Update(viewport);

        Assert.That(header.IsHovered, Is.True);
        Assert.That(hint.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> hintHover), Is.True);
        Assert.That(hintHover.Value, Is.EqualTo(new RgbaColor(12, 34, 56, 255)));
        Assert.That(hintHover.Source.Selector, Is.EqualTo(".hint:is(.header:hover + .hint), #grouped-fallback"));

        coordinator.PointerLeft();
        coordinator.Update(viewport);
        Assert.That(header.IsHovered, Is.False);
        Assert.That(hint.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> hintAfterLeave), Is.True);
        Assert.That(hintAfterLeave, Is.EqualTo(originalColour));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Textbox_content_and_fitting_labels_keep_local_layout_in_either_order(bool editBeforeLabels)
    {
        using var root = new UiRoot();
        var editor = new TextBox { Text = "warm" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var first = new Label { Text = "first" };
        var second = new Label { Text = "second" };
        foreach (var label in new[] { first, second })
        {
            label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        }

        root.AddChild(editor);
        root.AddChild(first);
        root.AddChild(second);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        coordinator.Update(viewport);
        long fullBefore = coordinator.FullBlockCalculationCount;
        var background = new RgbaColor(41, 82, 123, 255);

        if (editBeforeLabels)
        {
            coordinator.InputText("x");
            first.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)background);
            first.Text = "first!";
            second.Text = "second!";
        }
        else
        {
            first.Text = "first!";
            second.Text = "second!";
            first.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)background);
            editor.Text = "warmx";
        }

        var focus = coordinator.CaptureKeyboardFocus();
        ControlFrame frame = coordinator.Capture();

        Assert.That(focus.Control, Is.SameAs(editor));
        Assert.That(editor.Text, Is.EqualTo("warmx"));
        Assert.That(editor.Caret, Is.EqualTo(editor.Text.Length));
        Assert.That(editor.Anchor, Is.EqualTo(editor.Caret));
        var editorDrawing = (TextBoxDrawing)frame.Controls.Single(control =>
            ReferenceEquals(control.Origin, editor)).Drawing!;
        Assert.That(editorDrawing.Text, Is.EqualTo("warmx"));
        Assert.That(coordinator.LocalLabelPrepareCount, Is.EqualTo(2));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore));
        Assert.That(PreparedLabel(frame, first).Layout.Lines.SelectMany(line => line.Glyphs)
            .Select(glyph => glyph.Index), Is.EqualTo("first!".Select(character => (uint)character)));
        Assert.That(PreparedLabel(frame, second).Layout.Lines.SelectMany(line => line.Glyphs)
            .Select(glyph => glyph.Index), Is.EqualTo("second!".Select(character => (uint)character)));
        AssertBackground(first, background);
        LogicalBounds editorBounds = Layout(root, editor).BorderBox;
        LogicalBounds firstBounds = Layout(root, first).BorderBox;
        LogicalBounds secondBounds = Layout(root, second).BorderBox;
        root.UpdateLayout();
        Assert.That(Layout(root, editor).BorderBox, Is.EqualTo(editorBounds));
        Assert.That(Layout(root, first).BorderBox, Is.EqualTo(firstBounds));
        Assert.That(Layout(root, second).BorderBox, Is.EqualTo(secondBounds));
    }

    [Test]
    public void Textbox_selection_callback_can_update_fitting_label_in_local_layout()
    {
        using var root = new UiRoot();
        var editor = new TextBox { Text = "warm" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var label = new Label { Text = "4" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(editor);
        root.AddChild(label);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 80);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        coordinator.Update(viewport);
        long fullBefore = coordinator.FullBlockCalculationCount;
        long placementsBefore = coordinator.PlacementReplacementCount;
        long preparesBefore = coordinator.LocalLabelPrepareCount;
        double scrollBefore = editor.HorizontalScroll;

        editor.SelectionChanged += (_, _) => label.Text = editor.SelectionStart.ToString();
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Left, false, false, false, false, false, false), Is.True);

        using ControlFrame frame = coordinator.Capture();
        TextBoxDrawing editorDrawing = (TextBoxDrawing)frame.Controls.Single(control =>
            ReferenceEquals(control.Origin, editor)).Drawing!;
        Assert.That(editor.Text, Is.EqualTo("warm"));
        Assert.That(editor.SelectionStart, Is.EqualTo(3));
        Assert.That(editor.SelectionLength, Is.Zero);
        Assert.That(editor.HorizontalScroll, Is.EqualTo(scrollBefore));
        Assert.That(editorDrawing.Text, Is.EqualTo("warm"));
        Assert.That(editorDrawing.Caret, Is.EqualTo(3));
        Assert.That(label.Text, Is.EqualTo("3"));
        Assert.That(PreparedLabel(frame, label).Layout.Lines.SelectMany(line => line.Glyphs)
            .Select(glyph => glyph.Index), Is.EqualTo(new uint[] { '3' }));
        Assert.That(frame.CaretDamage, Is.Null);
        Assert.That(coordinator.LocalLabelPrepareCount, Is.EqualTo(preparesBefore + 1));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore));
        Assert.That(coordinator.PlacementReplacementCount, Is.EqualTo(placementsBefore));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Toggle_caption_and_fitting_label_changes_match_forced_layout(bool captionFirst)
    {
        using var root = new UiRoot();
        var label = new Label { Text = "before" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        row.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.FlexStart);
        var toggle = new ToggleButton("small") { IsTabStop = false };
        toggle.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        toggle.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        row.AddChild(toggle);
        root.AddChild(label);
        root.AddChild(row);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        double initialToggleWidth = Layout(root, toggle).BorderBox.Width;
        toggle.Caption = "a much wider toggle caption";
        coordinator.Update(viewport);
        Assert.That(Layout(root, toggle).BorderBox.Width, Is.GreaterThan(initialToggleWidth));
        toggle.Caption = "small";
        coordinator.Update(viewport);
        long fullBefore = coordinator.FullBlockCalculationCount;
        double toggleWidthBefore = Layout(root, toggle).BorderBox.Width;

        if (captionFirst)
        {
            toggle.Caption = "another long toggle caption";
            label.Text = "label!";
        }
        else
        {
            label.Text = "again";
            toggle.Caption = "another long toggle caption";
            toggle.IsEnabled = false;
            label.Text = "label!";
        }
        coordinator.Update(viewport);

        LogicalBounds toggleBounds = Layout(root, toggle).BorderBox;
        LogicalBounds labelBounds = Layout(root, label).BorderBox;
        uint[] glyphs = PreparedLabel(coordinator.Capture(), label).Layout.Lines
            .SelectMany(line => line.Glyphs).Select(glyph => glyph.Index).ToArray();
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore + 1));
        Assert.That(toggleBounds.Width, Is.GreaterThan(toggleWidthBefore));
        root.UpdateLayout();
        coordinator.Update(viewport);
        Assert.That(Layout(root, toggle).BorderBox, Is.EqualTo(toggleBounds));
        Assert.That(Layout(root, label).BorderBox, Is.EqualTo(labelBounds));
        Assert.That(PreparedLabel(coordinator.Capture(), label).Layout.Lines
            .SelectMany(line => line.Glyphs).Select(glyph => glyph.Index), Is.EqualTo(glyphs));
    }

    [Test]
    public void Overflowing_label_after_textbox_edit_uses_full_layout()
    {
        using var root = new UiRoot();
        var editor = new TextBox { Text = "warm" };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var label = new Label { Text = "short" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(editor);
        root.AddChild(label);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        coordinator.Update(viewport);
        long fullBefore = coordinator.FullBlockCalculationCount;
        coordinator.InputText("x");
        label.Text = "overflowing text";
        coordinator.Update(viewport);

        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore + 1));
        Assert.That(coordinator.LocalLabelFallbackCount, Is.EqualTo(1));
        Assert.That(PreparedLabel(coordinator.Capture(), label).Layout.Lines, Has.Count.EqualTo(4));
    }

    [Test]
    public void Hover_layout_change_after_local_label_update_replaces_placements_and_visibility()
    {
        var fixture = CreateFixture();
        fixture.HitTarget.LocalStyle.Clear(LayoutProperties.Height);
        fixture.Root.SetStyleSheets([new StyleSheet([
            new StyleRule("button", new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(24)))),
            new StyleRule("button:hover", new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(40))))
        ])]);
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);

        fixture.Label.Text = "wrap this label across lines";
        coordinator.Update(viewport);
        Assert.That(coordinator.LocalLabelPrepareCount, Is.EqualTo(1));
        long replacementsBeforeHover = coordinator.PlacementReplacementCount;
        long visibilityRefreshesBeforeHover = coordinator.VisibilityCandidateRefreshCount;
        LayoutBox beforeHover = Layout(fixture.Root, fixture.HitTarget);

        coordinator.PointerMoved(beforeHover.BorderBox.X + 2, beforeHover.BorderBox.Y + 2);
        coordinator.Update(viewport);

        LayoutBox afterHover = Layout(fixture.Root, fixture.HitTarget);
        Assert.That(afterHover.BorderBox.Height, Is.EqualTo(40));
        Assert.That(afterHover, Is.Not.EqualTo(beforeHover));
        Assert.That(coordinator.PlacementReplacementCount, Is.GreaterThan(replacementsBeforeHover));
        Assert.That(coordinator.VisibilityCandidateRefreshCount, Is.GreaterThan(visibilityRefreshesBeforeHover));
    }

    [Test]
    public void Settled_label_text_and_paint_updates_allocate_less_than_forced_layout()
    {
        const int updates = 12;
        var viewport = new LogicalBounds(0, 0, 220, 180);

        long Measure(bool forceLayout)
        {
            using var root = new UiRoot();
            var button = new Button("stationary");
            button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
            button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            var label = new Label { Text = "short" };
            label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
            var editor = new TextBox { Text = "existing" };
            editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
            editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            root.AddChild(button);
            root.AddChild(label);
            root.AddChild(editor);
            root.SetStyleSheets([new StyleSheet([
                new StyleRule("button", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                    StyleValue<RgbaColor?>.From(new RgbaColor(12, 34, 56, 255)))),
                new StyleRule("button", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                    StyleValue<TransitionList>.From(new TransitionList(
                        new TransitionEntry(TransitionProperty.BackgroundColor, 1, TransitionEasing.Linear)))))])]);

            using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
                measureText: MeasureFixtureText);
            coordinator.Update(viewport);
            LogicalBounds buttonBounds = Layout(root, button).BorderBox;
            coordinator.PointerMoved(buttonBounds.X + 4, buttonBounds.Y + 4);
            coordinator.Update(viewport);
            Assert.That(button.IsHovered, Is.True);

            long fullLayoutsBefore = coordinator.FullBlockCalculationCount;
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < updates; index++)
            {
                label.Text = index % 2 == 0 ? "wrap this growing label across lines" : "short";
                editor.Text = $"value-{index}";
                label.LocalStyle.Set(StyleProperties.BackgroundColor, index % 2 == 0
                    ? new RgbaColor(20, 30, 40, 255)
                    : new RgbaColor(50, 60, 70, 255));

                if (forceLayout) root.UpdateLayout();
                else coordinator.Update(viewport);
            }
            long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

            Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullLayoutsBefore + updates));
            Assert.That(button.IsHovered, Is.True, "The label reflow must leave the stationary hover target unchanged.");
            return allocatedBytes;
        }

        _ = Measure(forceLayout: false);
        _ = Measure(forceLayout: true);
        long ordinaryBytes = Measure(forceLayout: false);
        long forcedBytes = Measure(forceLayout: true);

        TestContext.Progress.WriteLine(
            $"Settled label + TextBox + paint allocations over {updates} full-layout updates: ordinary={ordinaryBytes} B; forced={forcedBytes} B.");
        Assert.That(ordinaryBytes, Is.LessThan(forcedBytes * 0.9),
            "Settled ordinary updates should allocate less than forced full layout when hover and style state stay settled.");
    }

    [Test]
    public void Growing_label_reflow_starts_button_hover_transition_from_old_colour_under_stationary_pointer()
    {
        using var root = new UiRoot();
        var label = new Label { Text = "short" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        var button = new Button("moves under pointer") { Id = "moving-hover-target" };
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(label);
        root.AddChild(button);
        var normal = new RgbaColor(10, 20, 30, 255);
        var hovered = new RgbaColor(90, 100, 110, 255);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#moving-hover-target", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(normal))),
            new StyleRule("#moving-hover-target:hover", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(hovered))),
            new StyleRule("#moving-hover-target", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                StyleValue<TransitionList>.From(new TransitionList(
                    new TransitionEntry(TransitionProperty.BackgroundColor, 1, TransitionEasing.Linear)))))])]);

        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText,
            measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> before), Is.True);
        Assert.That(before.Value, Is.EqualTo(normal));
        Assert.That(button.IsHovered, Is.False);
        coordinator.PointerMoved(12, 42);
        coordinator.Update(viewport);
        Assert.That(button.IsHovered, Is.False);
        long fullLayoutsBeforeGrowth = coordinator.FullBlockCalculationCount;

        label.Text = "wrap this label across lines";
        coordinator.Update(viewport);

        Assert.That(coordinator.FullBlockCalculationCount, Is.GreaterThan(fullLayoutsBeforeGrowth));
        Assert.That(button.IsHovered, Is.True);
        Assert.That(button.HasActiveBackgroundColorTransition, Is.True);
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> after), Is.True);
        Assert.That(after.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(after.Value, Is.EqualTo(normal));
    }

    [Test]
    public void Hover_tracks_child_sibling_and_pointer_leave_then_routes_click_to_current_sibling()
    {
        var fixture = CreateFixture();
        UiRoot root = fixture.Root;
        var parent = new UiElement();
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        var child = CreateHoverButton("child");
        parent.AddChild(child);
        root.AddChild(parent);
        Button sibling = fixture.HitTarget;
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 180);
        coordinator.Update(viewport);

        LogicalBounds childBounds = Layout(root, child).BorderBox;
        LogicalBounds siblingBounds = Layout(root, sibling).BorderBox;
        coordinator.PointerMoved(childBounds.X + childBounds.Width / 2, childBounds.Y + childBounds.Height / 2);

        Assert.That(root.IsHovered, Is.True);
        Assert.That(parent.IsHovered, Is.True);
        Assert.That(child.IsHovered, Is.True);
        Assert.That(sibling.IsHovered, Is.False);

        coordinator.PointerMoved(siblingBounds.X + siblingBounds.Width / 2, siblingBounds.Y + siblingBounds.Height / 2);
        Assert.That(root.IsHovered, Is.True);
        Assert.That(parent.IsHovered, Is.False);
        Assert.That(child.IsHovered, Is.False);
        Assert.That(sibling.IsHovered, Is.True);

        coordinator.PointerLeft();
        Assert.That(new[] { root.IsHovered, parent.IsHovered, child.IsHovered, sibling.IsHovered },
            Is.All.False);

        ControlFrame frame = coordinator.Capture();
        Assert.That(frame.DrawOrder.Any(item => ReferenceEquals(item.Origin, child)), Is.True);
        Assert.That(frame.DrawOrder.Any(item => ReferenceEquals(item.Origin, sibling)), Is.True);
        int clicks = 0;
        sibling.Click += (_, _) => clicks++;
        Assert.That(coordinator.PointerPressed(siblingBounds.X + siblingBounds.Width / 2,
            siblingBounds.Y + siblingBounds.Height / 2), Is.True);
        coordinator.PointerReleased(siblingBounds.X + siblingBounds.Width / 2,
            siblingBounds.Y + siblingBounds.Height / 2);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void State_only_hover_click_and_tab_reuse_tree_membership_and_refresh_selectors()
    {
        var fixture = CreateFixture();
        Button target = fixture.HitTarget;
        target.Id = "membership-target";
        RgbaColor normal = new(10, 20, 30, 255);
        RgbaColor hover = new(40, 50, 60, 255);
        RgbaColor active = new(70, 80, 90, 255);
        RgbaColor focus = new(100, 110, 120, 255);
        fixture.Root.SetStyleSheets([new StyleSheet([
            new StyleRule("#membership-target", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(normal))),
            new StyleRule("#membership-target:hover", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(hover))),
            new StyleRule("#membership-target:active", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(active))),
            new StyleRule("#membership-target:focus", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(focus)))])]);
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 180);
        coordinator.Update(viewport);
        UiElement[] elements = CoordinatorArray<UiElement>(coordinator, "_elements");
        Control[] controls = CoordinatorArray<Control>(coordinator, "_controls");
        LogicalBounds bounds = Layout(fixture.Root, target).BorderBox;
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;

        coordinator.PointerMoved(x, y);
        coordinator.Update(viewport);
        Assert.That(target.IsHovered, Is.True);
        AssertBackground(target, hover);
        AssertMembershipReused(coordinator, elements, controls);

        coordinator.PointerLeft();
        coordinator.Update(viewport);
        Assert.That(target.IsHovered, Is.False);
        AssertBackground(target, normal);
        AssertMembershipReused(coordinator, elements, controls);

        int clicks = 0;
        target.Click += (_, _) => clicks++;
        coordinator.PointerMoved(x, y);
        coordinator.Update(viewport);
        AssertBackground(target, hover);
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.Update(viewport);
        Assert.That(target.IsActive, Is.True);
        AssertBackground(target, active);
        AssertMembershipReused(coordinator, elements, controls);

        coordinator.PointerReleased(x, y);
        coordinator.Update(viewport);
        Assert.That(target.IsActive, Is.False);
        Assert.That(target.IsHovered, Is.True);
        Assert.That(clicks, Is.EqualTo(1));
        AssertBackground(target, hover);
        AssertMembershipReused(coordinator, elements, controls);

        coordinator.PointerLeft();
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        coordinator.Update(viewport);
        Assert.That(target.IsFocused, Is.True);
        Assert.That(target.IsHovered, Is.False);
        AssertBackground(target, focus);
        AssertMembershipReused(coordinator, elements, controls);
    }

    [Test]
    public void Hover_callback_disabling_composite_refreshes_child_disabled_style()
    {
        using var root = new UiRoot();
        var first = new Button("first");
        var disabledComposite = new DisabledChildComposite { Id = "disabled-composite" };
        var disabledButton = new Button("disabled child");
        var hoverTrigger = new HoverDisablingElement(disabledComposite);
        foreach (UiElement element in new UiElement[] { first, disabledComposite, hoverTrigger, disabledButton })
        {
            element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
            element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        }

        disabledComposite.AddChild(disabledButton);
        root.AddChild(first);
        root.AddChild(hoverTrigger);
        root.AddChild(disabledComposite);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#disabled-composite", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(new RgbaColor(11, 22, 33, 255)))),
            new StyleRule("button", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(new RgbaColor(44, 55, 66, 255)))),
            new StyleRule("button:disabled", new StyleDeclaration<RgbaColor>(StyleProperties.Color,
                StyleValue<RgbaColor>.From(new RgbaColor(77, 88, 99, 255))))])]);

        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 160, 140);
        coordinator.Update(viewport);
        coordinator.Update(viewport);
        Assert.That(disabledComposite.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> compositeColourBefore), Is.True);

        LogicalBounds firstBounds = Layout(root, first).BorderBox;
        LogicalBounds triggerBounds = Layout(root, hoverTrigger).BorderBox;
        coordinator.PointerMoved(firstBounds.X + 4, firstBounds.Y + 4);
        coordinator.Update(viewport);
        Assert.That(disabledButton.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> enabledColour), Is.True);
        Assert.That(enabledColour.Value, Is.EqualTo(new RgbaColor(44, 55, 66, 255)));

        coordinator.PointerMoved(triggerBounds.X + 4, triggerBounds.Y + 4);
        coordinator.Update(viewport);
        Assert.That(disabledComposite.IsEnabled, Is.False);
        Assert.That(disabledComposite.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> disabledCompositeColour), Is.True);
        Assert.That(disabledCompositeColour, Is.EqualTo(compositeColourBefore));
        Assert.That(disabledButton.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> disabledColour), Is.True);
        Assert.That(disabledColour.Value, Is.EqualTo(new RgbaColor(77, 88, 99, 255)));
        Assert.That(disabledColour.Source.Selector, Is.EqualTo("button:disabled"));

        coordinator.PointerMoved(-1, -1);
        coordinator.Update(viewport);
        Assert.That(disabledComposite.IsEnabled, Is.True);
        Assert.That(disabledComposite.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> restoredCompositeColour), Is.True);
        Assert.That(restoredCompositeColour, Is.EqualTo(compositeColourBefore));
        Assert.That(disabledButton.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> restoredColour), Is.True);
        Assert.That(restoredColour.Value, Is.EqualTo(new RgbaColor(44, 55, 66, 255)));
        Assert.That(restoredColour.Source.Selector, Is.EqualTo("button"));
    }

    [Test]
    public void Hover_state_callback_replacing_target_publishes_and_routes_only_to_replacement()
    {
        var fixture = CreateFixture();
        UiRoot root = fixture.Root;
        Button retired = fixture.HitTarget;
        var replacement = CreateHoverButton("replacement");
        replacement.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(90));
        bool replaceOnHover = false;
        bool replaced = false;
        ControlCoordinator coordinator = null!;
        coordinator = new ControlCoordinator(root, static () => { }, PrepareText, classifiedChanged: (node, kind) =>
        {
            if (!replaceOnHover || replaced || !ReferenceEquals(node, retired) ||
                kind != UiChangeKind.State || !retired.IsHovered) return;
            replaced = true;
            Assert.That(root.RemoveChild(retired), Is.True);
            root.AddChild(replacement);
        });
        using (coordinator)
        {
            var viewport = new LogicalBounds(0, 0, 200, 180);
            coordinator.Update(viewport);
            LogicalBounds originalBounds = Layout(root, retired).BorderBox;
            replaceOnHover = true;

            coordinator.PointerMoved(originalBounds.X + originalBounds.Width / 2,
                originalBounds.Y + originalBounds.Height / 2);
            coordinator.Update(viewport);

            Assert.That(replaced, Is.True);
            Assert.That(retired.Parent, Is.Null);
            Assert.That(retired.IsAttached, Is.False);
            Assert.That(retired.IsHovered, Is.False);
            Assert.That(replacement.IsHovered, Is.True);
            UiElement[] replacementElements = CoordinatorArray<UiElement>(coordinator, "_elements");
            Control[] replacementControls = CoordinatorArray<Control>(coordinator, "_controls");
            Assert.That(replacementElements, Does.Contain(replacement));
            Assert.That(replacementElements, Does.Not.Contain(retired));
            Assert.That(replacementControls, Does.Contain(replacement));
            Assert.That(replacementControls, Does.Not.Contain(retired));
            Assert.That(Layout(root, replacement).BorderBox.Width, Is.GreaterThan(originalBounds.Width),
                "The replacement is measured from its new tree and style after hover publication.");
            ControlFrame frame = coordinator.Capture();
            Assert.That(frame.DrawOrder.Any(item => ReferenceEquals(item.Origin, retired)), Is.False);
            Assert.That(frame.DrawOrder.Any(item => ReferenceEquals(item.Origin, replacement)), Is.True);

            int retiredClicks = 0, replacementClicks = 0;
            retired.Click += (_, _) => retiredClicks++;
            replacement.Click += (_, _) => replacementClicks++;
            LogicalBounds replacementBounds = Layout(root, replacement).BorderBox;
            double x = replacementBounds.X + replacementBounds.Width / 2;
            double y = replacementBounds.Y + replacementBounds.Height / 2;
            coordinator.PointerMoved(-1, -1);
            Assert.That(replacement.IsHovered, Is.False);
            coordinator.PointerMoved(x, y);
            Assert.That(replacement.IsHovered, Is.True);
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
            Assert.That(retiredClicks, Is.Zero);
            Assert.That(replacementClicks, Is.EqualTo(1));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Changing_a_second_label_with_overflow_uses_full_layout_and_keeps_first_text(bool editFirstAgain)
    {
        var fixture = CreateFixture();
        int secondLabelPrepareCount = 0;
        PlainTextPreparer prepare = (text, family, size, width, weight, _) =>
        {
            if (text == "second label changed") secondLabelPrepareCount++;
            return MakePreparedText(text, size, width);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, prepare);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);

        fixture.Label.Text = "wrap this label across lines";
        coordinator.Update(viewport);
        Assert.That(coordinator.LocalLabelPrepareCount, Is.EqualTo(1));
        long fullBeforeSecondChange = coordinator.FullBlockCalculationCount;
        long fallbackBeforeSecondChange = coordinator.LocalLabelFallbackCount;

        if (editFirstAgain)
            fixture.Label.Text = "fits";
        fixture.Sibling.Text = "second label changed";
        coordinator.Update(viewport);

        ControlFrame frame = coordinator.Capture();
        Assert.That(PreparedLabel(frame, fixture.Label).Layout.Lines,
            Has.Count.EqualTo(editFirstAgain ? 1 : 2));
        Assert.That(PreparedLabel(frame, fixture.Sibling).Layout.Lines, Has.Count.EqualTo(2));
        Assert.That(secondLabelPrepareCount, Is.EqualTo(1));
        Assert.That(coordinator.LocalLabelPrepareCount, Is.EqualTo(1));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBeforeSecondChange + 1));
        Assert.That(coordinator.LocalLabelFallbackCount, Is.EqualTo(fallbackBeforeSecondChange + 1));
    }

    [Test]
    public void GroupBox_hover_remains_active_over_empty_interior_after_child_exit()
    {
        var root = new UiRoot();
        RgbaColor idleBackground = new(0, 128, 0, 255);
        RgbaColor hoverBackground = new(0, 0, 255, 255);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#hover-group", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(idleBackground))),
            new StyleRule("#hover-group:hover", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(hoverBackground)))])]);
        var group = new GroupBox { Caption = "Details", Id = "hover-group" };
        group.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        group.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        group.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(110));
        Button child = CreateHoverButton("child");
        group.Content.AddChild(child);
        root.AddChild(group);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText, measureText: MeasureFixtureText);
        var viewport = new LogicalBounds(0, 0, 240, 150);
        coordinator.Update(viewport);
        Assert.That(group.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> idle), Is.True);
        Assert.That(idle.Value, Is.EqualTo(idleBackground));

        LayoutBox groupBox = Layout(root, group);
        LogicalBounds childBounds = Layout(root, child).BorderBox;
        double childX = childBounds.X + childBounds.Width / 2;
        double childY = childBounds.Y + childBounds.Height / 2;
        coordinator.PointerMoved(childX, childY);
        coordinator.Update(viewport);
        Assert.That(group.IsHovered, Is.True);
        Assert.That(child.IsHovered, Is.True);
        Assert.That(group.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> overChild), Is.True);
        Assert.That(overChild.Value, Is.EqualTo(hoverBackground));

        double emptyX = groupBox.BorderBox.Right - 12;
        double emptyY = groupBox.BorderBox.Bottom - 12;
        Assert.That(groupBox.BorderBox.Contains(emptyX, emptyY), Is.True);
        Assert.That(childBounds.Contains(emptyX, emptyY), Is.False);
        int clicks = 0;
        child.Click += (_, _) => clicks++;
        coordinator.PointerMoved(emptyX, emptyY);
        coordinator.Update(viewport);
        Assert.That(group.IsHovered, Is.True);
        Assert.That(child.IsHovered, Is.False);
        Assert.That(clicks, Is.Zero);
        Assert.That(group.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> overEmptyInterior), Is.True);
        Assert.That(overEmptyInterior.Value, Is.EqualTo(hoverBackground));

        coordinator.PointerLeft();
        coordinator.Update(viewport);
        Assert.That(group.IsHovered, Is.False);
        Assert.That(group.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> afterLeave), Is.True);
        Assert.That(afterLeave.Value, Is.EqualTo(idleBackground));
    }

    [Test]
    public void Scroll_changed_callback_can_update_labels_around_nested_capture()
    {
        var root = new UiRoot();

        Label CreateLabel(string text)
        {
            var label = new Label { Text = text };
            label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            return label;
        }

        var first = CreateLabel("oldA");
        var drawingCallback = new EnsureCurrentOnDrawControl();
        drawingCallback.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        drawingCallback.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(12));
        drawingCallback.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var second = CreateLabel("oldB");
        var viewport = new ScrollViewport();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var spacer = new UiElement();
        spacer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        spacer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(160));
        content.AddChild(spacer);
        viewport.AddChild(content);
        root.AddChild(first);
        root.AddChild(drawingCallback);
        root.AddChild(second);
        root.AddChild(viewport);
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var bounds = new LogicalBounds(0, 0, 160, 80);
        coordinator.Update(bounds);
        drawingCallback.OnDraw = () => _ = coordinator.CaptureKeyboardFocus();
        int callbackCount = 0;
        viewport.ScrollChanged += (_, _) =>
        {
            callbackCount++;
            first.Text = "newA";
            second.Text = "newB";
        };

        viewport.ScrollTo(0, 12);
        using ControlFrame outerFrame = coordinator.Capture();

        Assert.That(callbackCount, Is.EqualTo(1));
        Assert.That(drawingCallback.DrawCallbackCount, Is.EqualTo(1));
        Assert.That(coordinator.LocalLabelPrepareCount, Is.EqualTo(2),
            "The nested EnsureCurrent should prepare both fitting Labels before the capture revision check.");
        Assert.That(CapturedGlyphs(outerFrame, first), Is.EqualTo(Glyphs("oldA")));
        Assert.That(CapturedGlyphs(outerFrame, second), Is.EqualTo(Glyphs("oldB")));
        using ControlFrame nextFrame = coordinator.Capture();
        Assert.That(CapturedGlyphs(nextFrame, first), Is.EqualTo(Glyphs("newA")));
        Assert.That(CapturedGlyphs(nextFrame, second), Is.EqualTo(Glyphs("newB")));

        static uint[] CapturedGlyphs(ControlFrame frame, Label label) => PreparedLabel(frame, label).Layout.Lines
            .SelectMany(line => line.Glyphs).Select(glyph => glyph.Index).ToArray();
        static uint[] Glyphs(string text) => text.Select(character => (uint)character).ToArray();
    }

    private sealed class EnsureCurrentOnDrawControl : CustomControl
    {
        internal Action? OnDraw { get; set; }
        internal int DrawCallbackCount { get; private set; }

        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
            new(0, 0, 24);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            DrawCallbackCount++;
            OnDraw?.Invoke();
        }
    }

    private static (UiRoot Root, Label Label, Label Sibling, UiElement Scroll, Button HitTarget) CreateFixture(
        double labelHeight = 40, bool inPlainInstance = false)
    {
        var root = new UiRoot();
        var label = new Label { Text = "short" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(labelHeight));
        var sibling = new Label { Text = "sibling" };
        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        sibling.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(18));
        var scroll = new UiElement();
        scroll.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        scroll.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(25));
        scroll.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var tallContent = new UiElement();
        tallContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        tallContent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        content.AddChild(tallContent);
        scroll.AddChild(content);
        var hitTarget = new Button("hit");
        hitTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        hitTarget.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        hitTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        if (inPlainInstance)
        {
            var instance = new UiInstance();
            instance.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            instance.AddChild(label);
            instance.AddChild(sibling);
            root.AddChild(instance);
        }
        else
        {
            root.AddChild(label);
            root.AddChild(sibling);
        }
        root.AddChild(scroll);
        root.AddChild(hitTarget);
        return (root, label, sibling, scroll, hitTarget);
    }

    private static StyleResolutionTrackingLabel AddTrackingLabel(UiRoot root)
    {
        var label = new StyleResolutionTrackingLabel { Text = "unrelated" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(18));
        root.AddChild(label);
        return label;
    }

    private static (UiRoot Root, Label Label) CreateAlignedLabelFixture(string text, FlexJustifyContent alignment)
    {
        var root = new UiRoot();
        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        row.LocalStyle.Set(LayoutProperties.MinWidth, LayoutLength.Pixels(0));
        row.LocalStyle.Set(LayoutProperties.JustifyContent, alignment);
        var label = new Label { Text = text };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(row);
        row.AddChild(label);
        return (root, label);
    }

    private static (UiRoot Root, UiElement Page, Label Label, Label TransparentLabel, Label Sibling, Button HitTarget) CreatePageFixture(
        bool pageVisible, string labelText)
    {
        var root = new UiRoot();
        var page = new UiElement();
        page.LocalStyle.Set(LayoutProperties.Display, pageVisible ? LayoutDisplay.Block : LayoutDisplay.None);
        var label = new Label { Text = labelText };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        page.AddChild(label);
        var transparentLabel = new Label { Text = "small" };
        transparentLabel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        transparentLabel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        transparentLabel.LocalStyle.Set(StyleProperties.Opacity, 0d);
        var sibling = new Label { Text = "sibling" };
        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        sibling.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(18));
        var hitTarget = new Button("hit");
        hitTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        hitTarget.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        hitTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(page);
        root.AddChild(transparentLabel);
        root.AddChild(sibling);
        root.AddChild(hitTarget);
        return (root, page, label, transparentLabel, sibling, hitTarget);
    }

    private static Button CreateHoverButton(string caption)
    {
        var button = new Button(caption);
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        return button;
    }

    private static PreparedTextLayout PrepareText(string text, string? family, double size, double width, FontWeight weight = default, TextSpacing spacing = default) =>
        MakePreparedText(text, size, width);

    private static PreparedTextLayout MakePreparedText(string text, double size, double width)
    {
        int lineCount = text.Contains("overflow", StringComparison.Ordinal) ? 4 : text.Length > 10 ? 2 : 1;
        var lines = new PreparedTextLine[lineCount];
        for (int line = 0; line < lineCount; line++)
        {
            int glyphCount = Math.Min(8, Math.Max(1, text.Length / lineCount));
            int glyphStart = line * glyphCount;
            var glyphs = Enumerable.Range(0, glyphCount)
                .Select(index =>
                {
                    uint glyphId = text.Length == 0
                        ? 0u
                        : text[Math.Min(glyphStart + index, text.Length - 1)];
                    return new PreparedGlyph(glyphId, 4, 0, 0, 0);
                })
                .ToArray();
            lines[line] = new PreparedTextLine(10 + line * 14, glyphs, 14);
        }
        return new PreparedTextLayout(size, width, lineCount * 14, lines);
    }

    private static PreparedLabelDrawing PreparedLabel(ControlFrame frame, Label label)
    {
        CapturedControl capture = frame.Controls.Single(control =>
            control.Drawing is PreparedLabelDrawing && ReferenceEquals(control.Origin, label));
        return (PreparedLabelDrawing)capture.Drawing!;
    }

    private sealed class LabelTextSource(string value) : INotifyPropertyChanged
    {
        private string _value = value;

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Value
        {
            get => _value;
            set
            {
                if (_value == value) return;
                _value = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            }
        }
    }

    private sealed class StyleResolutionTrackingLabel : Label
    {
        internal int FrameworkContributionCount { get; private set; }

        internal override bool AddFrameworkStyleContribution(UiElement element,
            StyleResolver.FrameworkStyleContribution contribution)
        {
            FrameworkContributionCount++;
            return base.AddFrameworkStyleContribution(element, contribution);
        }
    }

    private sealed class HoverDisablingElement(UiElement target) : UiElement
    {
        protected internal override void OnHoverChanged(bool hovered) => target.IsEnabled = !hovered;
    }

    private sealed class DisabledChildComposite : UiElement
    {
        internal DisabledChildComposite() => DisablesChildrenWhenDisabled = true;
    }

    private static LayoutBox Layout(UiRoot root, UiElement element)
    {
        Assert.That(root.TryGetLayoutBounds(element, out LayoutBox box), Is.True);
        return box;
    }

    private static UiElement CreateWidthParent(string id, double width)
    {
        var parent = new UiElement { Id = id };
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        return parent;
    }

    private static void AssertWidth(
        UiElement element,
        double expected,
        StyleOrigin origin,
        string? selector = null,
        UiElement? inheritedFrom = null)
    {
        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.Width,
            out EffectiveStyle<LayoutLength> width), Is.True);
        Assert.That(width.Value, Is.EqualTo(LayoutLength.Pixels(expected)));
        Assert.That(width.Source.Origin, Is.EqualTo(origin));
        if (selector is not null)
            Assert.That(width.Source.Selector, Is.EqualTo(selector));
        if (inheritedFrom is not null)
            Assert.That(width.Source.InheritedFrom, Is.SameAs(inheritedFrom));
    }

    private static Button CreateGeometryButton(string caption, double width, double height)
    {
        var button = new Button(caption);
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        return button;
    }

    private static T[] CoordinatorArray<T>(ControlCoordinator coordinator, string fieldName)
    {
        FieldInfo? field = typeof(ControlCoordinator).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, $"Missing coordinator membership field {fieldName}.");
        return (T[])field!.GetValue(coordinator)!;
    }

    private static void AssertMembershipReused(ControlCoordinator coordinator, UiElement[] elements, Control[] controls)
    {
        Assert.That(CoordinatorArray<UiElement>(coordinator, "_elements"), Is.SameAs(elements));
        Assert.That(CoordinatorArray<Control>(coordinator, "_controls"), Is.SameAs(controls));
    }

    private static void AssertBackground(Control control, RgbaColor expected)
    {
        Assert.That(control.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> value), Is.True);
        Assert.That(value.Value, Is.EqualTo(expected));
    }

    internal sealed class PointerMoveFixture : IDisposable
    {
        private PointerMoveFixture(UiRoot root, ControlCoordinator coordinator, Button[] buttons)
        {
            Root = root;
            Coordinator = coordinator;
            Buttons = buttons;
        }

        internal UiRoot Root { get; }
        internal ControlCoordinator Coordinator { get; }
        internal Button[] Buttons { get; }

        internal static PointerMoveFixture Create(int count, LogicalBounds viewport)
        {
            var root = new UiRoot();
            Button[] buttons = Enumerable.Range(0, count)
                .Select(index => CreateHoverButton($"hover-{index}")).ToArray();
            foreach (Button button in buttons)
                root.AddChild(button);
            var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
            coordinator.Update(viewport);
            return new PointerMoveFixture(root, coordinator, buttons);
        }

        internal (double X, double Y, int ButtonIndex) Point(Button button, double xFraction, double yFraction)
        {
            if (!Root.TryGetLayoutBounds(button, out LayoutBox box))
                throw new InvalidOperationException("The pointer-move fixture could not find a button's layout bounds.");
            return (box.BorderBox.X + box.BorderBox.Width * xFraction,
                box.BorderBox.Y + box.BorderBox.Height * yFraction,
                Array.IndexOf(Buttons, button));
        }

        public void Dispose()
        {
            Coordinator.Dispose();
            Root.Dispose();
        }
    }
}
