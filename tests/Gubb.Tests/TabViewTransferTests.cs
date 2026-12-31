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
    public void Linked_transfer_preserves_edited_page_through_selection_and_close()
    {
        using var scope = new LinkedViews(prepareText: true);
        foreach (TabView tabs in new[] { scope.Source, scope.Destination })
        {
            tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
            tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        }
        scope.Destination.ShowCloseButtons = true;

        static TextEditor AddEditor(UiElement page)
        {
            page.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            page.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
            page.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
            var editor = new TextEditor();
            editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(220));
            editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
            page.AddChild(editor);
            return editor;
        }

        TextEditor editor = AddEditor(scope.SourcePage);
        TextEditor unrelatedEditor = AddEditor(scope.DestinationPage);

        var viewport = new LogicalBounds(0, 0, 300, 400);
        scope.Coordinator.Update(viewport);
        scope.Coordinator.SetKeyboardFocus(true);

        Assert.That(scope.Coordinator.SetKeyboardTarget(editor), Is.True);
        scope.Coordinator.InputText("draft");
        Assert.That(editor.Text, Is.EqualTo("draft"));

        var selectionEvents = new List<(string Kind, TabView Owner, UiElement? OldPage, UiElement? NewPage)>();
        scope.Source.SelectionChanged += (_, args) =>
            selectionEvents.Add(("selection", scope.Source, args.OldPage, args.NewPage));
        scope.Destination.SelectionChanged += (_, args) =>
            selectionEvents.Add(("selection", scope.Destination, args.OldPage, args.NewPage));
        scope.Source.PageCloseRequested += (_, args) =>
            selectionEvents.Add(("close", scope.Source, args.Page, null));
        scope.Destination.PageCloseRequested += (_, args) =>
        {
            Assert.That(args.PageIndex, Is.EqualTo(1));
            selectionEvents.Add(("close", scope.Destination, args.Page, null));
            scope.Destination.RemovePage(args.Page);
        };

        Assert.That(scope.Coordinator.SetKeyboardTarget(unrelatedEditor), Is.True);
        scope.Source.SelectedIndex = 1;
        scope.Source.SelectedIndex = 0;
        Assert.That(scope.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(unrelatedEditor));

        Assert.That(scope.Coordinator.SetKeyboardTarget(editor), Is.True);
        scope.Link.MovePage(scope.Source, scope.SourcePage);

        Assert.That(scope.Source.SelectedPage, Is.SameAs(scope.SourceOtherPage));
        Assert.That(scope.Destination.SelectedPage, Is.SameAs(scope.SourcePage));
        Assert.That(scope.Coordinator.CaptureKeyboardFocus().Control, Is.SameAs(editor));
        scope.Coordinator.InputText("!");
        Assert.That(editor.Text, Is.EqualTo("draft!"));

        scope.Coordinator.Update(viewport);
        Button closeButton = scope.Destination.HeaderRow.InternalChildren.OfType<Button>().Single(button =>
            TabView.TryGetCloseButtonOwner(button, out TabView owner, out int index) &&
            ReferenceEquals(owner, scope.Destination) && index == 1);
        Assert.That(scope.Coordinator.TryGetDisplayPlacement(closeButton, out LogicalBounds closeBounds, out _), Is.True);
        double closeX = closeBounds.X + closeBounds.Width / 2;
        double closeY = closeBounds.Y + closeBounds.Height / 2;
        Assert.That(scope.Coordinator.PointerPressed(closeX, closeY), Is.True);
        scope.Coordinator.PointerReleased(closeX, closeY);

        Assert.That(scope.Destination.PageCount, Is.EqualTo(1));
        Assert.That(scope.Destination.SelectedPage, Is.SameAs(scope.DestinationPage));
        Assert.That(scope.SourcePage.Parent, Is.Null);
        Assert.That(scope.SourcePage.IsDisposed, Is.False);
        Assert.That(editor.Text, Is.EqualTo("draft!"));
        Assert.That(editor.Parent, Is.SameAs(scope.SourcePage));
        Assert.That(selectionEvents, Is.EqualTo(new[]
        {
            ("selection", scope.Source, (UiElement?)scope.SourcePage, scope.SourceOtherPage),
            ("selection", scope.Source, scope.SourceOtherPage, scope.SourcePage),
            ("selection", scope.Source, scope.SourcePage, scope.SourceOtherPage),
            ("selection", scope.Destination, scope.DestinationPage, scope.SourcePage),
            ("close", scope.Destination, scope.SourcePage, (UiElement?)null),
            ("selection", scope.Destination, scope.SourcePage, scope.DestinationPage)
        }));
        scope.SourcePage.Dispose();
        Assert.That(scope.SourcePage.IsDisposed, Is.True);
    }

    [Test]
    public void Linked_transfer_ignores_clipped_header_part_and_accepts_visible_part()
    {
        using var scope = new LinkedViews(prepareText: true);
        foreach (TabView tabs in new[] { scope.Source, scope.Destination })
        {
            tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
            tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        }

        LogicalBounds viewport = new(0, 0, 300, 200);
        scope.Coordinator.Update(viewport);
        Assert.That(scope.Coordinator.TryGetDisplayPlacement(scope.Source.Headers[0],
            out LogicalBounds sourceHeader, out _), Is.True);
        Assert.That(scope.Coordinator.TryGetDisplayPlacement(scope.Destination.Headers[0],
            out LogicalBounds destinationHeader, out _), Is.True);
        Assert.That(destinationHeader.Y, Is.LessThan(viewport.Bottom));
        Assert.That(destinationHeader.Bottom, Is.GreaterThan(viewport.Bottom),
            "The destination title has layout bounds beyond the host viewport, leaving both clipped and visible hit points.");

        double sourceX = sourceHeader.X + sourceHeader.Width / 2;
        double sourceY = sourceHeader.Y + sourceHeader.Height / 2;
        double targetX = destinationHeader.X + destinationHeader.Width / 2;
        double clippedY = (viewport.Bottom + destinationHeader.Bottom) / 2;

        Assert.That(scope.Coordinator.PointerPressed(sourceX, sourceY), Is.True);
        scope.Coordinator.PointerMoved(targetX, clippedY);
        scope.Coordinator.PointerReleased(targetX, clippedY);

        Assert.That(scope.Source.GetPage(0), Is.SameAs(scope.SourcePage));
        Assert.That(scope.Destination.PageCount, Is.EqualTo(1));

        double visibleY = (destinationHeader.Y + viewport.Bottom) / 2;
        Assert.That(scope.Coordinator.PointerPressed(sourceX, sourceY), Is.True);
        scope.Coordinator.PointerMoved(targetX, visibleY);
        scope.Coordinator.PointerReleased(targetX, visibleY);

        Assert.That(scope.Source.PageCount, Is.EqualTo(1));
        Assert.That(scope.Destination.GetPage(1), Is.SameAs(scope.SourcePage));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Removing_selected_page_notifies_each_listener_for_committed_changes(bool redirectSelection)
    {
        using var root = new UiRoot();
        var inactivePage = new UiElement();
        var firstPage = new UiElement();
        var removedPage = new UiElement();
        var selectedPage = new UiElement();
        var tabs = new TabView([
            ("First", firstPage), ("Removed", removedPage), ("Selected", selectedPage)
        ]);
        tabs.SelectedIndex = 1;
        root.AddChild(tabs);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var observedChanges = new List<(UiElement? OldPage, UiElement? NewPage)>();

        tabs.SelectionChanged += (_, change) =>
        {
            if (!ReferenceEquals(change.OldPage, removedPage) || !ReferenceEquals(change.NewPage, selectedPage)) return;

            tabs.InsertPage(0, "Inactive", inactivePage);
            if (redirectSelection) tabs.SelectedIndex = 1;
        };
        tabs.SelectionChanged += (_, change) => observedChanges.Add((change.OldPage, change.NewPage));

        tabs.RemovePage(removedPage);

        var expectedChanges = redirectSelection
            ? new[]
            {
                ((UiElement?)selectedPage, (UiElement?)firstPage),
                ((UiElement?)removedPage, (UiElement?)selectedPage)
            }
            : new[] { ((UiElement?)removedPage, (UiElement?)selectedPage) };
        Assert.That(observedChanges, Is.EqualTo(expectedChanges));
        Assert.That(tabs.SelectedPage, Is.SameAs(redirectSelection ? firstPage : selectedPage));
        Assert.That(tabs.GetPage(0), Is.SameAs(inactivePage));
    }

    [Test]
    public void Linked_transfer_delivers_destination_change_after_source_listener_throws()
    {
        using var scope = new LinkedViews();
        var failure = new InvalidOperationException("source listener failed");
        int laterSourceNotifications = 0;
        var destinationChanges = new List<(UiElement? OldPage, UiElement? NewPage)>();
        scope.Source.SelectionChanged += (_, _) => throw failure;
        scope.Source.SelectionChanged += (_, _) => laterSourceNotifications++;
        scope.Destination.SelectionChanged += (_, change) =>
            destinationChanges.Add((change.OldPage, change.NewPage));

        Exception? thrown = Assert.Catch(() => scope.Link.MovePage(scope.Source, scope.SourcePage));
        Assert.That(thrown, Is.SameAs(failure));
        Assert.That(laterSourceNotifications, Is.Zero);
        Assert.That(destinationChanges, Is.EqualTo(new[]
        {
            ((UiElement?)scope.DestinationPage, (UiElement?)scope.SourcePage)
        }));
        Assert.That(scope.SourcePage.Parent, Is.SameAs(scope.Destination.PageWrapper(1)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Linked_transfer_delivers_destination_change_when_source_removes_inactive_welcome(bool throwAfterRemoval)
    {
        using var scope = new LinkedViews();
        using UiElement welcome = scope.DestinationPage;
        var failure = new InvalidOperationException("source listener failed after removing Welcome");
        var destinationChanges = new List<(UiElement? OldPage, UiElement? NewPage)>();
        scope.Source.SelectionChanged += (_, change) =>
        {
            if (!ReferenceEquals(change.OldPage, scope.SourcePage) ||
                !ReferenceEquals(change.NewPage, scope.SourceOtherPage)) return;

            Assert.That(scope.Destination.RemovePage(welcome), Is.True);
            if (throwAfterRemoval) throw failure;
        };
        scope.Destination.SelectionChanged += (_, change) =>
            destinationChanges.Add((change.OldPage, change.NewPage));

        Exception? thrown = null;
        try { scope.Link.MovePage(scope.Source, scope.SourcePage); }
        catch (Exception error) { thrown = error; }

        Assert.That(thrown, Is.EqualTo(throwAfterRemoval ? failure : null));
        Assert.That(scope.Destination.PageCount, Is.EqualTo(1));
        Assert.That(scope.Destination.GetPage(0), Is.SameAs(scope.SourcePage));
        Assert.That(scope.Destination.SelectedPage, Is.SameAs(scope.SourcePage));
        Assert.That(destinationChanges, Is.EqualTo(new[]
        {
            ((UiElement?)scope.DestinationPage, (UiElement?)scope.SourcePage)
        }));
    }

    [Test]
    public void Linked_transfer_suppresses_pending_destination_change_after_selection_moves_away_and_back()
    {
        using var scope = new LinkedViews();
        var destinationChanges = new List<(UiElement? OldPage, UiElement? NewPage)>();
        scope.Source.SelectionChanged += (_, _) =>
        {
            scope.Destination.SelectedIndex = 0;
            scope.Destination.SelectedIndex = 1;
        };
        scope.Destination.SelectionChanged += (_, change) =>
            destinationChanges.Add((change.OldPage, change.NewPage));

        scope.Link.MovePage(scope.Source, scope.SourcePage);

        Assert.That(destinationChanges, Is.EqualTo(new[]
        {
            ((UiElement?)scope.SourcePage, (UiElement?)scope.DestinationPage),
            ((UiElement?)scope.DestinationPage, (UiElement?)scope.SourcePage)
        }));
        Assert.That(scope.Destination.SelectedPage, Is.SameAs(scope.SourcePage));
        Assert.That(scope.SourcePage.Parent, Is.SameAs(scope.Destination.PageWrapper(1)));
    }

    [Test]
    public void Linked_transfer_skips_destination_change_superseded_by_source_listener()
    {
        using var scope = new LinkedViews();
        var otherDestinationPage = new UiElement();
        scope.Destination.InsertPage(1, "Other", otherDestinationPage);
        var destinationChanges = new List<(UiElement? OldPage, UiElement? NewPage)>();
        scope.Source.SelectionChanged += (_, _) => scope.Destination.SelectedIndex = 0;
        scope.Destination.SelectionChanged += (_, change) =>
            destinationChanges.Add((change.OldPage, change.NewPage));

        scope.Link.MovePage(scope.Source, scope.SourcePage);

        Assert.That(destinationChanges, Is.EqualTo(new[]
        {
            ((UiElement?)scope.SourcePage, (UiElement?)scope.DestinationPage)
        }));
        Assert.That(scope.Destination.SelectedPage, Is.SameAs(scope.DestinationPage));
        Assert.That(scope.SourcePage.Parent, Is.SameAs(scope.Destination.PageWrapper(2)));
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

        Assert.That(destination.RemovePage(page), Is.True);
        Assert.That(destination.SelectedIndex, Is.EqualTo(-1));
        Assert.That(destination.SelectedPage, Is.Null);

        destination.InsertPage(destination.PageCount, "Reopened", page);
        Assert.That(destination.GetPage(0), Is.SameAs(page));
        Assert.That(destination.SelectedPage, Is.SameAs(page));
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

    [TestCase(true)]
    [TestCase(false)]
    public void Root_layout_requested_from_new_tab_page_attachment_does_not_publish_partial_layout(
        bool refreshMembershipBeforeAttach)
    {
        using var scope = new LinkedViews(prepareText: true);
        var viewport = new LogicalBounds(0, 0, 300, 400);
        scope.Coordinator.Update(viewport);

        var emptyView = new TabView([]);
        scope.Root.AddChild(emptyView);
        if (refreshMembershipBeforeAttach) scope.Coordinator.Update(viewport);
        var page = new LayoutRequestingPage(scope.Root, scope.Coordinator);
        page.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        page.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(64));
        page.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));

        emptyView.InsertPage(0, "Page", page);

        Assert.Multiple(() =>
        {
            Assert.That(page.AttachHookRan, Is.True);
            Assert.That(page.LayoutError, Is.Null, "root layout should not throw from the attachment hook");
            Assert.That(page.BlockLayoutWasCalculated, Is.False, "root layout should not run a redundant calculation");
            Assert.That(page.LayoutWasReplaced, Is.False, "an in-progress attachment must not publish layout");
            Assert.That(page.HasLayoutBoundsDuringAttach, Is.False, "the attached page must not expose incomplete geometry");
            Assert.That(emptyView.SelectedPage, Is.SameAs(page));
        });
        Assert.DoesNotThrow(scope.Root.UpdateLayout);
        Assert.That(scope.Root.TryGetLayoutBounds(page, out LayoutBox pageLayout), Is.True);
        Assert.That(pageLayout.BorderBox.Width, Is.EqualTo(64));
        Assert.That(pageLayout.BorderBox.Height, Is.EqualTo(24));

        var attachError = new InvalidOperationException("Expected attachment failure.");
        using var failedPage = new ThrowingAttachPage(attachError);
        Exception? insertError = Assert.Catch(() => emptyView.InsertPage(1, "Failed", failedPage));
        Assert.That(insertError, Is.TypeOf<AggregateException>());
        Assert.That(((AggregateException)insertError!).Flatten().InnerExceptions, Does.Contain(attachError));
        Assert.That(emptyView.PageCount, Is.EqualTo(1));
        Assert.DoesNotThrow(scope.Root.UpdateLayout);
        Assert.That(failedPage.Parent, Is.Null);
        Assert.That(failedPage.IsDisposed, Is.False);
        Assert.That(emptyView.SelectedPage, Is.SameAs(page));
        Assert.That(emptyView.GetPage(0), Is.SameAs(page));
        Assert.That(scope.Root.TryGetLayoutBounds(page, out LayoutBox retainedLayout), Is.True);
        Assert.That(retainedLayout.BorderBox.Width, Is.EqualTo(64));
        Assert.That(retainedLayout.BorderBox.Height, Is.EqualTo(24));

        using var recoveredPage = new UiElement();
        emptyView.InsertPage(1, "Recovered", recoveredPage);

        Assert.That(emptyView.PageCount, Is.EqualTo(2));
        Assert.That(emptyView.GetPage(1), Is.SameAs(recoveredPage));
        Assert.That(emptyView.SelectedPage, Is.SameAs(page));
        Assert.That(emptyView.RemovePage(recoveredPage), Is.True);
        Assert.That(recoveredPage.Parent, Is.Null);
    }

    [Test]
    public void Derived_selection_hook_observes_initial_and_final_changes_and_can_suppress_public_event()
    {
        using var firstPage = new UiElement();
        using var lastPage = new UiElement();
        using var tabs = new ObservingTabView();

        tabs.InsertPage(0, "First", firstPage);

        Assert.That(tabs.Changes.Count, Is.EqualTo(1), "The derived hook runs for the first insertion without public subscribers.");

        var publicChanges = new List<(UiElement? OldPage, UiElement? NewPage)>();
        tabs.SelectionChanged += (_, args) => publicChanges.Add((args.OldPage, args.NewPage));
        tabs.InsertPage(1, "Last", lastPage);
        tabs.SuppressPublicSelectionEvent = true;

        tabs.SelectedIndex = 1;
        Assert.That(publicChanges, Is.Empty);

        tabs.ReorderPage(1, 0);
        Assert.That(tabs.GetPage(0), Is.SameAs(lastPage));
        Assert.That(tabs.SelectedIndex, Is.Zero);
        Assert.That(tabs.SelectedPage, Is.SameAs(lastPage));

        Assert.That(tabs.RemovePage(firstPage), Is.True);
        Assert.That(tabs.SelectedPage, Is.SameAs(lastPage));

        tabs.SuppressPublicSelectionEvent = false;
        Assert.That(tabs.RemovePage(lastPage), Is.True);

        Assert.That(tabs.SelectedPage, Is.Null);
        Assert.That(tabs.Changes, Is.EqualTo(new[]
        {
            ((UiElement?)null, (UiElement?)firstPage),
            ((UiElement?)firstPage, (UiElement?)lastPage),
            ((UiElement?)lastPage, (UiElement?)null)
        }));
        Assert.That(publicChanges, Is.EqualTo(new[] { ((UiElement?)lastPage, (UiElement?)null) }));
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

    private sealed class LayoutRequestingPage(UiRoot root, ControlCoordinator coordinator) : UiElement
    {
        internal bool AttachHookRan { get; private set; }
        internal Exception? LayoutError { get; private set; }
        internal bool BlockLayoutWasCalculated { get; private set; }
        internal bool LayoutWasReplaced { get; private set; }
        internal bool HasLayoutBoundsDuringAttach { get; private set; }

        protected override void OnTreeAttached()
        {
            AttachHookRan = true;
            long calculationsBefore = coordinator.FullBlockCalculationCount;
            long placementsBefore = coordinator.PlacementReplacementCount;
            try { root.UpdateLayout(); }
            catch (Exception error) { LayoutError = error; }
            BlockLayoutWasCalculated = coordinator.FullBlockCalculationCount != calculationsBefore;
            LayoutWasReplaced = coordinator.PlacementReplacementCount != placementsBefore;
            HasLayoutBoundsDuringAttach = root.TryGetLayoutBounds(this, out _);
        }
    }

    private sealed class ThrowingAttachPage(Exception error) : UiElement
    {
        protected override void OnTreeAttached() => throw error;
    }

    private sealed class ObservingTabView : TabView
    {
        internal List<(UiElement? OldPage, UiElement? NewPage)> Changes { get; } = [];
        internal bool SuppressPublicSelectionEvent { get; set; }

        internal ObservingTabView() : base([]) { }

        protected override void OnSelectionChanged(TabViewSelectionChangedEventArgs args)
        {
            Changes.Add((args.OldPage, args.NewPage));
            if (!SuppressPublicSelectionEvent) base.OnSelectionChanged(args);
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
