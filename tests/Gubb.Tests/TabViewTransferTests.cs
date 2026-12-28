using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TabViewTransferTests
{
    [Test]
    public void Removing_selected_history_page_preserves_history_and_superseding_selection()
    {
        using var root = new UiRoot();
        var history = new UndoHistory();
        var editor = new TextEditor(history) { Text = "seed" };
        editor.Select(0, editor.Text.Length);
        editor.ReplaceSelection("edited");
        Assert.That(history.CanUndo, Is.True);

        var insertedPage = new UiElement();
        var beforePage = new UiElement();
        var selectedPage = new UiElement();
        selectedPage.AddChild(editor);
        var afterPage = new UiElement();
        var tabs = new TabView([
            ("Before", beforePage), ("Selected", selectedPage), ("After", afterPage)
        ]);
        tabs.SelectedIndex = 1;
        root.AddChild(tabs);
        using var coordinator = new ControlCoordinator(root, static () => { });

        tabs.InsertPage(0, "Inserted", insertedPage);

        Assert.That(tabs.PageCount, Is.EqualTo(4));
        Assert.That(tabs.SelectedIndex, Is.EqualTo(2));
        Assert.That(tabs.SelectedPage, Is.SameAs(selectedPage));
        Assert.That(selectedPage.Parent, Is.SameAs(tabs.PageWrapper(2)));
        Assert.That(editor.Parent, Is.SameAs(selectedPage));

        var sentinel = new InvalidOperationException("history clear observer");
        int clearNotifications = 0;
        history.Changed += (_, _) =>
        {
            if (!history.CanUndo && !history.CanRedo)
            {
                clearNotifications++;
                throw sentinel;
            }
        };
        var selectionChanges = new List<(UiElement? OldPage, UiElement? NewPage)>();
        tabs.SelectionChanged += (_, args) =>
        {
            selectionChanges.Add((args.OldPage, args.NewPage));
            if (ReferenceEquals(args.OldPage, selectedPage) && ReferenceEquals(args.NewPage, afterPage))
                tabs.SelectedIndex = 1;
        };

        Assert.DoesNotThrow(() => tabs.RemovePage(selectedPage));
        Assert.That(clearNotifications, Is.Zero);
        Assert.That(history.CanUndo, Is.True);
        Assert.That(history.CanRedo, Is.False);
        Assert.That(tabs.PageCount, Is.EqualTo(3));
        Assert.That(Enumerable.Range(0, tabs.PageCount).Select(tabs.GetPage),
            Is.EqualTo(new[] { insertedPage, beforePage, afterPage }));
        Assert.That(tabs.SelectedIndex, Is.EqualTo(1));
        Assert.That(tabs.SelectedPage, Is.SameAs(beforePage));
        Assert.That(selectedPage.Parent, Is.Null);
        Assert.That(editor.Parent, Is.SameAs(selectedPage));
        for (int index = 0; index < tabs.PageCount; index++)
        {
            UiElement page = tabs.GetPage(index);
            Assert.That(page.Parent, Is.SameAs(tabs.PageWrapper(index)));
            Assert.That(tabs.PageWrapper(index).Parent, Is.SameAs(tabs));
        }
        Assert.That(selectionChanges, Is.EqualTo(new[]
        {
            ((UiElement?)selectedPage, (UiElement?)afterPage),
            ((UiElement?)afterPage, (UiElement?)beforePage)
        }));

        Assert.DoesNotThrow(() => selectedPage.Dispose());
        Assert.That(clearNotifications, Is.Zero);
        Assert.That(history.CanUndo, Is.True);
        Assert.That(history.CanRedo, Is.False);

        Exception? clearFailure = Assert.Catch(() => history.Clear());
        Assert.That(clearFailure, Is.SameAs(sentinel));
        Assert.That(clearNotifications, Is.EqualTo(1));
        Assert.That(history.CanUndo, Is.False);
        Assert.That(history.CanRedo, Is.False);
    }

    [Test]
    public void Linked_transfer_retains_page_identity_and_selects_it_in_destination()
    {
        using var scope = new LinkedViews();
        var sourceChanges = new List<TabViewSelectionChangedEventArgs>();
        var destinationChanges = new List<TabViewSelectionChangedEventArgs>();
        scope.Source.SelectionChanged += (_, e) => sourceChanges.Add(e);
        scope.Destination.SelectionChanged += (_, e) => destinationChanges.Add(e);

        scope.Link.MovePage(scope.Source, scope.SourcePage);

        Assert.That(scope.Source.PageCount, Is.EqualTo(1));
        Assert.That(scope.Source.GetPage(0), Is.SameAs(scope.SourceOtherPage));
        Assert.That(scope.Source.SelectedIndex, Is.Zero);
        Assert.That(scope.Destination.PageCount, Is.EqualTo(2));
        Assert.That(scope.Destination.GetPage(1), Is.SameAs(scope.SourcePage));
        Assert.That(scope.Destination.SelectedIndex, Is.EqualTo(1));
        Assert.That(scope.SourcePage.Parent, Is.Not.Null);
        Assert.That(sourceChanges.Single().NewPage, Is.SameAs(scope.SourceOtherPage));
        Assert.That(destinationChanges.Single().NewPage, Is.SameAs(scope.SourcePage));
    }
    [Test]
    public void MovingDisplayedPageIntoHiddenDestinationRetiresItsPresentationAfterPublication()
    {
        using var scope = new LinkedViews(prepareText: true);
        scope.Root.SetThemeStyleSheets([]);
        scope.SourcePage.Tag = "div";
        scope.SourcePage.AddClass("starting");
        scope.Root.SetStyleSheets([new StyleSheet([
            new StyleRule(".starting", new StyleDeclaration<double>(StyleProperties.Opacity,
                StyleValue<double>.From(0.5))),
            new StyleRule(".changed", new StyleDeclaration<double>(StyleProperties.Opacity,
                StyleValue<double>.From(0.25))),
            new StyleRule("div", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                StyleValue<TransitionList>.From(new TransitionList(
                    new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear)))))
        ])]);
        var viewport = new LogicalBounds(0, 0, 300, 400);
        scope.Coordinator.Update(viewport);
        Assert.That(scope.Source.SelectedPage, Is.SameAs(scope.SourcePage));

        scope.Destination.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        scope.Coordinator.Update(viewport);
        Assert.That(scope.Destination.StoredDisplay, Is.EqualTo(LayoutDisplay.None));

        scope.Link.MovePage(scope.Source, scope.SourcePage);
        scope.Coordinator.Update(viewport);
        scope.SourcePage.SetClasses(["changed"]);
        scope.Coordinator.Update(viewport);

        scope.Destination.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        scope.Coordinator.Update(viewport);

        Assert.That(scope.Destination.SelectedPage, Is.SameAs(scope.SourcePage));
        Assert.That(scope.SourcePage.TryGetEffectiveStyle(StyleProperties.Opacity, out var opacity), Is.True);
        Assert.That(opacity.Value, Is.EqualTo(0.25));
        Assert.That(opacity.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(scope.SourcePage.HasActiveOpacityTransition, Is.False);
    }

    [Test]
    public void Transfer_of_unselected_page_preserves_source_selection_and_activates_destination_page()
    {
        using var scope = new LinkedViews();
        scope.Source.SelectedIndex = 1;
        scope.Link.MovePage(scope.Source, scope.SourcePage);
        Assert.That(scope.Source.SelectedIndex, Is.Zero);
        Assert.That(scope.Source.GetPage(0), Is.SameAs(scope.SourceOtherPage));
        Assert.That(scope.Destination.GetPage(scope.Destination.SelectedIndex), Is.SameAs(scope.SourcePage));
    }

    [Test]
    public void Transfer_to_empty_linked_view_retains_page_and_initialises_destination_selection()
    {
        using var root = new UiRoot();
        var page = new UiElement();
        var alternate = new UiElement();
        var source = new TabView([("Moving", page), ("Alternate", alternate)]);
        var destination = new TabView([]);
        root.AddChild(source);
        root.AddChild(destination);
        using var coordinator = new ControlCoordinator(root, static () => { });
        using var link = TabView.CreateDockLink(source, destination, coordinator, root);
        var sourceChanges = new List<TabViewSelectionChangedEventArgs>();
        var destinationChanges = new List<TabViewSelectionChangedEventArgs>();
        source.SelectionChanged += (_, args) => sourceChanges.Add(args);
        destination.SelectionChanged += (_, args) => destinationChanges.Add(args);

        link.MovePage(source, page);

        Assert.That(source.PageCount, Is.EqualTo(1));
        Assert.That(source.GetPage(0), Is.SameAs(alternate));
        Assert.That(source.SelectedIndex, Is.Zero);
        Assert.That(destination.PageCount, Is.EqualTo(1));
        Assert.That(destination.GetPage(0), Is.SameAs(page));
        Assert.That(destination.SelectedIndex, Is.Zero);
        Assert.That(page.Parent, Is.Not.Null);
        Assert.That(sourceChanges.Select(change => (change.OldPage, change.NewPage)),
            Is.EqualTo(new[] { ((UiElement?)page, (UiElement?)alternate) }));
        Assert.That(destinationChanges.Select(change => (change.OldPage, change.NewPage)),
            Is.EqualTo(new[] { ((UiElement?)null, (UiElement?)page) }));

    }

    [Test]
    public void Root_layout_requested_from_transfer_notification_sees_the_transferred_page()
    {
        using var scope = new LinkedViews(prepareText: true);
        foreach (TabView tabs in new[] { scope.Source, scope.Destination })
        {
            tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
            tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        }
        Assert.Throws<InvalidOperationException>(scope.Root.UpdateLayout);
        scope.Coordinator.Update(new LogicalBounds(0, 0, 300, 400));
        scope.SourcePage.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        scope.SourcePage.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(64));
        scope.SourcePage.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        scope.Coordinator.Update(new LogicalBounds(0, 0, 300, 400));
        int layoutRequests = 0;
        scope.Source.SelectionChanged += (_, _) =>
        {
            layoutRequests++;
            scope.Root.UpdateLayout();
            Assert.That(scope.Root.TryGetLayoutBounds(scope.SourcePage, out LayoutBox layout), Is.True);
            Assert.That(layout.BorderBox.Width, Is.EqualTo(64));
            Assert.That(layout.BorderBox.Height, Is.EqualTo(24));
        };

        Assert.DoesNotThrow(() => scope.Link.MovePage(scope.Source, scope.SourcePage));

        Assert.That(layoutRequests, Is.EqualTo(1));
        Assert.That(scope.Source.SelectedPage, Is.SameAs(scope.SourceOtherPage));
        Assert.That(scope.Destination.SelectedPage, Is.SameAs(scope.SourcePage));
        Assert.That(scope.SourcePage.Parent, Is.SameAs(scope.Destination.PageWrapper(1)));
        Assert.DoesNotThrow(scope.Root.UpdateLayout);
        Assert.That(scope.Root.TryGetLayoutBounds(scope.SourcePage, out LayoutBox pageLayout), Is.True);
        Assert.That(pageLayout.BorderBox.Width, Is.EqualTo(64));
        Assert.That(pageLayout.BorderBox.Height, Is.EqualTo(24));
    }

    [Test]
    public void Reordering_pages_retains_selected_page_object_and_identity()
    {
        using var scope = new LinkedViews();
        scope.Source.SelectedIndex = 1;
        scope.Source.ReorderPage(1, 0);
        Assert.That(scope.Source.GetPage(0), Is.SameAs(scope.SourceOtherPage));
        Assert.That(scope.Source.SelectedIndex, Is.Zero);
        Assert.That(scope.Source.GetPage(scope.Source.SelectedIndex), Is.SameAs(scope.SourceOtherPage));
    }

    [Test]
    public void Invalid_transfer_target_and_same_view_mutation_are_rejected_without_changes()
    {
        using var scope = new LinkedViews();
        var foreign = new UiElement();
        Assert.Throws<ArgumentException>(() => scope.Link.MovePage(scope.Source, foreign));
        Assert.Throws<ArgumentException>(() => scope.Source.TransferPageTo(scope.Source, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Source.ReorderPage(0, 2));
        Assert.That(scope.Source.PageCount, Is.EqualTo(2));
        Assert.That(scope.Destination.PageCount, Is.EqualTo(1));
        Assert.That(scope.Source.GetPage(0), Is.SameAs(scope.SourcePage));
    }

    [Test]
    public void Disposing_link_rejects_later_moves_and_leaves_pages_owned()
    {
        using var scope = new LinkedViews();
        scope.Link.Dispose();
        Assert.Throws<ObjectDisposedException>(() => scope.Link.MovePage(scope.Source, scope.SourcePage));
        Assert.That(scope.Source.GetPage(0), Is.SameAs(scope.SourcePage));
        Assert.That(scope.Destination.PageCount, Is.EqualTo(1));
    }

    [Test]
    public void Detaching_endpoint_retires_link_without_disposing_pages()
    {
        using var scope = new LinkedViews();
        scope.Root.RemoveChild(scope.Destination);
        Assert.Throws<ObjectDisposedException>(() => scope.Link.MovePage(scope.Source, scope.SourcePage));
        Assert.That(scope.Source.GetPage(0), Is.SameAs(scope.SourcePage));
        Assert.That(scope.SourcePage.IsDisposed, Is.False);
    }

    private sealed class LinkedViews : IDisposable
    {
        internal UiRoot Root { get; } = new();
        internal ControlCoordinator Coordinator { get; }
        internal UiElement SourcePage { get; } = new();
        internal UiElement SourceOtherPage { get; } = new();
        internal UiElement DestinationPage { get; } = new();
        internal TabView Source { get; }
        internal TabView Destination { get; }
        internal TabViewDockLink Link { get; }

        internal LinkedViews(bool prepareText = false)
        {
            Source = new TabView([("Source", SourcePage), ("Other", SourceOtherPage)]);
            Destination = new TabView([("Destination", DestinationPage)]);
            Root.AddChild(Source);
            Root.AddChild(Destination);
            Coordinator = prepareText
                ? new ControlCoordinator(Root, static () => { }, prepareInline: PrepareInlineText, measureText: MeasureText)
                : new ControlCoordinator(Root, static () => { });
            Assert.That(Source.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(Destination.OwnerThreadId, Is.EqualTo(Environment.CurrentManagedThreadId));
            Assert.That(UiNode.ShareAttachedInstanceScope(Source, Destination), Is.True);
            Link = TabView.CreateDockLink(Source, Destination, Coordinator, Root);
        }

        public void Dispose()
        {
            Link.Dispose();
            Coordinator.Dispose();
            Root.Dispose();
        }
    }

    private static TextContentMetrics MeasureText(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight = default, object? fontFamilyRequestIdentity = null, bool includeBaseline = false, TextSpacing spacing = default) =>
        new(text.Length * fontSize * 0.5, text.Length * fontSize * 0.5, fontSize * 1.25);

    private static PreparedInlineTextLayout PrepareInlineText(IReadOnlyList<InlineTextRun> runs, string? fontFamily,
        double fontSize, double availableWidth, TextAlignment alignment, WhiteSpaceMode whiteSpace,
        FontWeight weight = default, TextSpacing spacing = default) =>
        new(new PreparedTextLayout(fontSize, availableWidth, 0, Array.Empty<PreparedTextLine>()),
            new Dictionary<int, IReadOnlyList<LogicalBounds>>());
}
