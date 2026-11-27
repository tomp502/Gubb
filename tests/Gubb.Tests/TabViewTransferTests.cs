using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TabViewTransferTests
{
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
        root.Add(source);
        root.Add(destination);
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
        scope.Root.Remove(scope.Destination);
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

        internal LinkedViews()
        {
            Source = new TabView([("Source", SourcePage), ("Other", SourceOtherPage)]);
            Destination = new TabView([("Destination", DestinationPage)]);
            Root.Add(Source);
            Root.Add(Destination);
            Coordinator = new ControlCoordinator(Root, static () => { });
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
}
