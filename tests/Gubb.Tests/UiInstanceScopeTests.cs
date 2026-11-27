using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class UiInstanceScopeTests
{
    [Test]
    public void Child_membership_and_removal_use_reference_identity()
    {
        using var root = new UiRoot();
        root.Attach(static () => { });
        try
        {
            var parent = new UiElement();
            var otherParent = new UiElement();
            root.Add(parent);
            root.Add(otherParent);
            var first = new EqualUiElement();
            var second = new EqualUiElement();
            parent.Add(first);
            parent.Add(second);

            Assert.That(first, Is.EqualTo(second));
            Assert.That(first.Parent, Is.SameAs(parent));
            Assert.That(second.Parent, Is.SameAs(parent));
            Assert.That(parent.Children[0], Is.SameAs(first));
            Assert.That(parent.Children[1], Is.SameAs(second));

            Assert.That(parent.Remove(second), Is.True);
            Assert.That(second.Parent, Is.Null);

            otherParent.Add(second);
            Assert.That(parent.Remove(second), Is.False);
            Assert.That(second.Parent, Is.SameAs(otherParent));
            Assert.That(otherParent.Children, Has.Count.EqualTo(1));
            Assert.That(otherParent.Children[0], Is.SameAs(second));
            Assert.That(first.Parent, Is.SameAs(parent));
            Assert.That(parent.Children, Has.Count.EqualTo(1));
            Assert.That(parent.Children[0], Is.SameAs(first));

            var impostor = new EqualUiElement();
            Assert.That(parent.Remove(impostor), Is.False);
            Assert.That(impostor.Parent, Is.Null);
            Assert.That(second.Parent, Is.SameAs(otherParent));
            Assert.That(parent.Children, Has.Count.EqualTo(1));
            Assert.That(parent.Children[0], Is.SameAs(first));
        }
        finally { root.Detach(); }
    }

    [Test]
    public void Failed_attachment_rolls_back_only_the_exact_new_child()
    {
        using var root = new UiRoot();
        root.Attach(static () => { });
        try
        {
            var parent = new UiElement();
            root.Add(parent);
            var first = new EqualUiElement();
            var failure = new InvalidOperationException("Expected attachment failure.");
            var failing = new EqualUiElement { AttachFailure = failure };
            parent.Add(first);

            var thrown = Assert.Throws<InvalidOperationException>(() => parent.Add(failing));
            Assert.That(thrown, Is.SameAs(failure));

            Assert.That(first.Parent, Is.SameAs(parent));
            Assert.That(failing.Parent, Is.Null);
            Assert.That(parent.Children, Has.Count.EqualTo(1));
            Assert.That(parent.Children[0], Is.SameAs(first));
            Assert.That(parent.Remove(first), Is.True);
            Assert.That(first.Parent, Is.Null);
        }
        finally { root.Detach(); }
    }

    [Test]
    public void Duplicate_ids_within_one_instance_are_rejected_on_attach_atomically()
    {
        using var root = new UiRoot();
        var first = new UiElement { Id = "shared" };
        root.Add(first);
        var incoming = new UiElement();
        var duplicate = new UiElement { Id = "shared" };
        incoming.Add(duplicate);

        Assert.Throws<InvalidOperationException>(() => root.Add(incoming));
        Assert.That(incoming.Parent, Is.Null);
        Assert.That(duplicate.Parent, Is.SameAs(incoming));
        Assert.That(root.Children, Is.EqualTo(new UiNode[] { first }));
    }

    [Test]
    public void Id_change_is_checked_against_the_attached_instance_scope()
    {
        using var root = new UiRoot();
        var first = new UiElement { Id = "first" };
        var second = new UiElement { Id = "second" };
        root.Add(first);
        root.Add(second);
        Assert.Throws<InvalidOperationException>(() => second.Id = "first");
        Assert.That(second.Id, Is.EqualTo("second"));
    }

    [Test]
    public void Distinct_instances_allow_repeated_ids_but_each_instance_rejects_its_own_duplicate()
    {
        using var root = new UiRoot();
        var left = new UiInstance();
        var right = new UiInstance();
        left.Add(new UiElement { Id = "item" });
        right.Add(new UiElement { Id = "item" });
        root.Add(left);
        root.Add(right);
        Assert.Throws<InvalidOperationException>(() => left.Add(new UiElement { Id = "item" }));
        Assert.That(left.Children, Has.Count.EqualTo(1));
        Assert.That(right.Children, Has.Count.EqualTo(1));
    }

    [Test]
    public void Detach_preserves_subtree_state_and_allows_reparent_after_scope_conflict_is_removed()
    {
        using var root = new UiRoot();
        var firstParent = new UiElement();
        var secondParent = new UiElement();
        var subtree = new UiElement { Id = "moving" };
        var child = new UiElement { Id = "nested" };
        subtree.Add(child);
        root.Add(firstParent);
        root.Add(secondParent);
        firstParent.Add(subtree);
        child.Tag = "kept";
        Assert.That(firstParent.Remove(subtree), Is.True);
        Assert.That(subtree.Parent, Is.Null);
        Assert.That(child.Tag, Is.EqualTo("kept"));
        var conflict = new UiElement { Id = "moving" };
        secondParent.Add(conflict);

        Assert.Throws<InvalidOperationException>(() => secondParent.Add(subtree));
        Assert.That(subtree.Parent, Is.Null);
        secondParent.Remove(conflict);
        secondParent.Add(subtree);
        Assert.That(subtree.Parent, Is.SameAs(secondParent));
        Assert.That(child.Parent, Is.SameAs(subtree));
    }

    [Test]
    public void Disposed_subtree_cannot_be_reinserted()
    {
        using var root = new UiRoot();
        var parent = new UiElement();
        var child = new UiElement { Id = "child" };
        parent.Add(child);
        root.Add(parent);
        parent.Dispose();
        Assert.That(parent.IsDisposed, Is.True);
        Assert.That(child.IsDisposed, Is.True);
        Assert.Throws<ObjectDisposedException>(() => root.Add(parent));
        Assert.That(root.Children, Is.Empty);
    }

    private sealed class EqualUiElement : UiElement
    {
        public Exception? AttachFailure { get; init; }

        public override bool Equals(object? obj) => obj is EqualUiElement;
        public override int GetHashCode() => 1;

        internal override void OnAttached()
        {
            if (AttachFailure is { } failure) throw failure;
        }
    }
}
