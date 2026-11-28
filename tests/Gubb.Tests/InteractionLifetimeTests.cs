using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class InteractionLifetimeTests
{
    private static readonly LogicalBounds Viewport = new(0, 0, 480, 260);

    private static TextContentMetrics MeasureText(string text, string? family, double size, bool wrap,
        FontWeight weight = FontWeight.Normal, object? identity = null) =>
        new(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.25);

    private static PreparedInlineTextLayout MeasureInline(IReadOnlyList<InlineTextRun> runs, string? family,
        double size, double width, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight) =>
        new(new PreparedTextLayout(size, width, 0, Array.Empty<PreparedTextLine>()),
            new Dictionary<int, IReadOnlyList<LogicalBounds>>());

    private sealed class TabsHarness : IDisposable
    {
        internal UiRoot Root { get; } = new();
        internal UiElement FirstPage { get; } = new();
        internal UiElement SecondPage { get; } = new();
        internal UiElement ThirdPage { get; } = new();
        internal TabView Tabs { get; }
        internal ControlCoordinator Coordinator { get; }

        internal void NestTabs()
        {
            Assert.That(Root.Remove(Tabs), Is.True);
            var container = new UiElement();
            container.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            container.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(Viewport.Width));
            container.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(Viewport.Height));
            container.Add(Tabs);
            Root.Add(container);
            Coordinator.Update(Viewport);
        }

        internal TabsHarness(bool showCloseButtons = false, bool allowReordering = false)
        {
            Tabs = new([("One", FirstPage), ("Two", SecondPage), ("Three", ThirdPage)])
            {
                ShowCloseButtons = showCloseButtons,
                AllowReordering = allowReordering
            };
            Tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(Viewport.Width));
            Tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(Viewport.Height));
            Root.Add(Tabs);
            Coordinator = new(Root, () => { }, prepareInline: MeasureInline, measureText: MeasureText);
            Coordinator.Update(Viewport);
        }

        internal (double X, double Y) Centre(Control control)
        {
            Assert.That(Coordinator.TryGetDisplayPlacement(control, out LogicalBounds bounds, out _), Is.True);
            return (bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        }

        internal Button CloseButton(int index)
        {
            Button? button = Tabs.HeaderRow.InternalChildren.OfType<Button>().SingleOrDefault(candidate =>
                TabView.TryGetCloseButtonOwner(candidate, out TabView owner, out int currentIndex) &&
                ReferenceEquals(owner, Tabs) && currentIndex == index);
            Assert.That(button, Is.Not.Null);
            return button!;
        }

        internal void Click(Control target)
        {
            (double x, double y) = Centre(target);
            Assert.That(Coordinator.PointerPressed(x, y), Is.True);
            Coordinator.PointerReleased(x, y);
        }

        public void Dispose()
        {
            Coordinator.Dispose();
            Root.Dispose();
        }
    }

    [Test]
    public void TabHeaderPointerClickSelectsPageAndRaisesOneCoherentChange()
    {
        using var fixture = new TabsHarness();
        var changes = new List<(UiElement? Old, UiElement? New)>();
        fixture.Tabs.SelectionChanged += (_, args) => changes.Add((args.OldPage, args.NewPage));

        fixture.Click(fixture.Tabs.Headers[1]);

        Assert.That(fixture.Tabs.SelectedIndex, Is.EqualTo(1));
        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(fixture.SecondPage));
        Assert.That(changes, Is.EqualTo(new[] { ((UiElement?)fixture.FirstPage, (UiElement?)fixture.SecondPage) }));
    }

    [Test]
    public void TabCloseButtonRaisesAppRequestWithoutRemovingPage()
    {
        using var fixture = new TabsHarness(showCloseButtons: true);
        var requests = new List<(UiElement Page, int Index)>();
        fixture.Tabs.PageCloseRequested += (_, args) => requests.Add((args.Page, args.PageIndex));

        fixture.Click(fixture.CloseButton(1));

        Assert.That(requests, Is.EqualTo(new[] { (fixture.SecondPage, 1) }));
        Assert.That(fixture.Tabs.GetPage(1), Is.SameAs(fixture.SecondPage));
        Assert.That(fixture.Tabs.PageCount, Is.EqualTo(3));
    }

    [Test]
    public void TabHeaderDragReordersPagesAtReleaseTarget()
    {
        using var fixture = new TabsHarness(allowReordering: true);
        (double sourceX, double sourceY) = fixture.Centre(fixture.Tabs.Headers[0]);
        (double destinationX, double destinationY) = fixture.Centre(fixture.Tabs.Headers[2]);

        Assert.That(fixture.Coordinator.PointerPressed(sourceX, sourceY), Is.True);
        fixture.Coordinator.PointerMoved(destinationX, destinationY);
        fixture.Coordinator.PointerReleased(destinationX, destinationY);

        Assert.That(fixture.Tabs.GetPage(0), Is.SameAs(fixture.SecondPage));
        Assert.That(fixture.Tabs.GetPage(1), Is.SameAs(fixture.ThirdPage));
        Assert.That(fixture.Tabs.GetPage(2), Is.SameAs(fixture.FirstPage));
    }

    [Test]
    public void NestedTabHeaderClickUsesComputedPlacementAndSelectsPage()
    {
        using var fixture = new TabsHarness();
        fixture.NestTabs();
        var changes = new List<(UiElement? Old, UiElement? New)>();
        fixture.Tabs.SelectionChanged += (_, args) => changes.Add((args.OldPage, args.NewPage));

        fixture.Click(fixture.Tabs.Headers[2]);

        Assert.That(fixture.Tabs.SelectedPage, Is.SameAs(fixture.ThirdPage));
        Assert.That(changes, Is.EqualTo(new[] { ((UiElement?)fixture.FirstPage, (UiElement?)fixture.ThirdPage) }));
    }

    [Test]
    public void RemovingPressedCloseTargetBeforeReleaseDoesNotRaiseStaleCloseRequest()
    {
        using var fixture = new TabsHarness(showCloseButtons: true);
        var requests = new List<UiElement>();
        fixture.Tabs.PageCloseRequested += (_, args) => requests.Add(args.Page);
        (double x, double y) = fixture.Centre(fixture.CloseButton(1));

        Assert.That(fixture.Coordinator.PointerPressed(x, y), Is.True);
        Assert.That(fixture.Tabs.RemovePage(fixture.SecondPage), Is.True);
        fixture.Coordinator.PointerReleased(x, y);

        Assert.That(requests, Is.Empty);
        Assert.That(fixture.Tabs.PageCount, Is.EqualTo(2));
        Assert.That(fixture.Tabs.GetPage(1), Is.SameAs(fixture.ThirdPage));
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void DisablingReorderingDuringHeaderDragPreventsStaleReorder()
    {
        using var fixture = new TabsHarness(allowReordering: true);
        (double sourceX, double sourceY) = fixture.Centre(fixture.Tabs.Headers[0]);
        (double destinationX, double destinationY) = fixture.Centre(fixture.Tabs.Headers[2]);

        Assert.That(fixture.Coordinator.PointerPressed(sourceX, sourceY), Is.True);
        fixture.Coordinator.PointerMoved(destinationX, destinationY);
        fixture.Tabs.AllowReordering = false;
        fixture.Coordinator.PointerReleased(destinationX, destinationY);

        Assert.That(fixture.Tabs.GetPage(0), Is.SameAs(fixture.FirstPage));
        Assert.That(fixture.Tabs.GetPage(1), Is.SameAs(fixture.SecondPage));
        Assert.That(fixture.Tabs.GetPage(2), Is.SameAs(fixture.ThirdPage));
    }

    [Test]
    public void TabOverflowArrowsScrollOneViewportAndClampWithoutChangingSelection()
    {
        using var root = new UiRoot();
        var pages = Enumerable.Range(0, 10)
            .Select(_ => new UiElement())
            .ToArray();
        var tabs = new TabView(pages.Select((page, index) => ($"Long tab title {index:00}", page)));
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.Add(tabs);
        using var coordinator = new ControlCoordinator(root, () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 300, 200));
        UiElement viewport = tabs.HeaderViewport!;
        Assert.That(root.TryGetLayout(viewport, out LayoutBox viewportBox), Is.True);
        Assert.That(viewport.CommittedScrollExtentX, Is.GreaterThan(viewport.CommittedScrollViewportWidth));
        Assert.That(tabs.NextHeaderButton, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(tabs.NextHeaderButton!, out LogicalBounds nextBounds, out _), Is.True);
        UiElement? selectedPage = tabs.SelectedPage;
        double viewportWidth = viewportBox.ContentBox.Width;

        Click(coordinator, nextBounds);
        coordinator.Update(new LogicalBounds(0, 0, 300, 200));
        Assert.That(viewport.ScrollOffsetX, Is.EqualTo(viewportWidth).Within(0.001));
        Assert.That(tabs.SelectedPage, Is.SameAs(selectedPage));

        Assert.That(tabs.PreviousHeaderButton, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(tabs.PreviousHeaderButton!, out LogicalBounds previousBounds, out _), Is.True);
        Click(coordinator, previousBounds);
        coordinator.Update(new LogicalBounds(0, 0, 300, 200));
        Assert.That(viewport.ScrollOffsetX, Is.Zero);
        Assert.That(tabs.SelectedPage, Is.SameAs(selectedPage));

        double maximum = viewport.CommittedScrollExtentX - viewport.CommittedScrollViewportWidth;
        for (int click = 0; click < 12 && viewport.ScrollOffsetX < maximum - 0.001; click++)
        {
            Assert.That(coordinator.TryGetDisplayPlacement(tabs.NextHeaderButton!, out nextBounds, out _), Is.True);
            Click(coordinator, nextBounds);
            coordinator.Update(new LogicalBounds(0, 0, 300, 200));
        }
        Assert.That(viewport.ScrollOffsetX, Is.EqualTo(maximum).Within(0.001));
        Assert.That(tabs.SelectedPage, Is.SameAs(selectedPage));
    }

    [Test]
    public void LinkedTabHeaderDragTransfersSelectedPageEvenWhenReorderingIsDisabled()
    {
        using var root = new UiRoot();
        var sourceKept = new UiElement();
        var transferPage = new UiElement();
        var destinationPage = new UiElement();
        var source = new TabView([("Keep", sourceKept), ("Transfer", transferPage)]) { AllowReordering = false };
        var destination = new TabView([("Destination", destinationPage)]);
        foreach (TabView tabs in new[] { source, destination })
        {
            tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
            tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        }
        source.SelectedIndex = 1;
        root.Add(source);
        root.Add(destination);
        using var coordinator = new ControlCoordinator(root, () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 300, 400));
        TabView.CreateDockLink(source, destination, coordinator, root);
        Assert.That(coordinator.TryGetDisplayPlacement(source.Headers[1], out LogicalBounds sourceBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(destination.Headers[0], out LogicalBounds destinationBounds, out _), Is.True);
        double sourceX = sourceBounds.X + sourceBounds.Width / 2;
        double sourceY = sourceBounds.Y + sourceBounds.Height / 2;
        double destinationX = destinationBounds.X + destinationBounds.Width / 2;
        double destinationY = destinationBounds.Y + destinationBounds.Height / 2;

        Assert.That(coordinator.PointerPressed(sourceX, sourceY), Is.True);
        coordinator.PointerMoved(destinationX, destinationY);
        coordinator.PointerReleased(destinationX, destinationY);

        Assert.That(source.AllowReordering, Is.False);
        Assert.That(source.PageCount, Is.EqualTo(1));
        Assert.That(source.GetPage(0), Is.SameAs(sourceKept));
        Assert.That(destination.PageCount, Is.EqualTo(2));
        Assert.That(destination.GetPage(1), Is.SameAs(transferPage));
        Assert.That(destination.SelectedPage, Is.SameAs(transferPage));
        Assert.That(transferPage.IsDisposed, Is.False);
    }

    private static void Click(ControlCoordinator coordinator, LogicalBounds bounds)
    {
        double x = bounds.X + bounds.Width / 2;
        double y = bounds.Y + bounds.Height / 2;
        Assert.That(coordinator.PointerPressed(x, y), Is.True);
        coordinator.PointerReleased(x, y);
    }
}
