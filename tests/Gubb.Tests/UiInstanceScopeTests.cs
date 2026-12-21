using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class UiInstanceScopeTests
{
    [Test]
    public void Required_lookup_returns_the_typed_control_from_this_instance_scope()
    {
        var instance = new UiInstance();
        var textBox = new TextBox { Id = "name" };
        var nested = new UiInstance();
        nested.AddChild(new TextBox { Id = "nested-name" });
        instance.AddChild(textBox);
        instance.AddChild(nested);

        Assert.That(instance.GetControl<TextBox>("name"), Is.SameAs(textBox));
        Assert.Throws<InvalidOperationException>(() => instance.GetControl<TextBox>("missing"));
        Assert.Throws<InvalidOperationException>(() => instance.GetControl<Button>("name"));
        Assert.Throws<InvalidOperationException>(() => instance.GetControl<TextBox>("nested-name"));
        Assert.Throws<ArgumentNullException>(() => instance.GetControl<TextBox>(null!));
    }

    [Test]
    public void Child_membership_and_removal_use_reference_identity()
    {
        using var root = new UiRoot();
        root.AttachWithChangeDetails(static (_, _) => { });
        try
        {
            var parent = new UiElement();
            var otherParent = new UiElement();
            root.AddChild(parent);
            root.AddChild(otherParent);
            var first = new EqualUiElement();
            var second = new EqualUiElement();
            parent.AddChild(first);
            parent.AddChild(second);

            Assert.That(first, Is.EqualTo(second));
            Assert.That(first.Parent, Is.SameAs(parent));
            Assert.That(second.Parent, Is.SameAs(parent));
            Assert.That(parent.Children[0], Is.SameAs(first));
            Assert.That(parent.Children[1], Is.SameAs(second));

            Assert.That(parent.RemoveChild(second), Is.True);
            Assert.That(second.Parent, Is.Null);

            otherParent.AddChild(second);
            Assert.That(parent.RemoveChild(second), Is.False);
            Assert.That(second.Parent, Is.SameAs(otherParent));
            Assert.That(otherParent.Children, Has.Count.EqualTo(1));
            Assert.That(otherParent.Children[0], Is.SameAs(second));
            Assert.That(first.Parent, Is.SameAs(parent));
            Assert.That(parent.Children, Has.Count.EqualTo(1));
            Assert.That(parent.Children[0], Is.SameAs(first));

            var impostor = new EqualUiElement();
            Assert.That(parent.RemoveChild(impostor), Is.False);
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
        root.AttachWithChangeDetails(static (_, _) => { });
        try
        {
            var parent = new UiElement();
            root.AddChild(parent);
            var first = new EqualUiElement();
            var failure = new InvalidOperationException("Expected attachment failure.");
            var failing = new EqualUiElement { AttachFailure = failure };
            parent.AddChild(first);

            var thrown = Assert.Throws<InvalidOperationException>(() => parent.AddChild(failing));
            Assert.That(thrown, Is.SameAs(failure));

            Assert.That(first.Parent, Is.SameAs(parent));
            Assert.That(failing.Parent, Is.Null);
            Assert.That(parent.Children, Has.Count.EqualTo(1));
            Assert.That(parent.Children[0], Is.SameAs(first));
            Assert.That(parent.RemoveChild(first), Is.True);
            Assert.That(first.Parent, Is.Null);
        }
        finally { root.Detach(); }
    }

    [Test]
    public void Duplicate_ids_within_one_instance_are_rejected_on_attach_atomically()
    {
        using var root = new UiRoot();
        var first = new UiElement { Id = "shared" };
        root.AddChild(first);
        var incoming = new UiElement();
        var duplicate = new UiElement { Id = "shared" };
        incoming.AddChild(duplicate);

        Assert.Throws<InvalidOperationException>(() => root.AddChild(incoming));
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
        root.AddChild(first);
        root.AddChild(second);
        Assert.Throws<InvalidOperationException>(() => second.Id = "first");
        Assert.That(second.Id, Is.EqualTo("second"));
    }

    [Test]
    public void Distinct_instances_allow_repeated_ids_but_each_instance_rejects_its_own_duplicate()
    {
        using var root = new UiRoot();
        var left = new UiInstance();
        var right = new UiInstance();
        left.AddChild(new UiElement { Id = "item" });
        right.AddChild(new UiElement { Id = "item" });
        root.AddChild(left);
        root.AddChild(right);
        Assert.Throws<InvalidOperationException>(() => left.AddChild(new UiElement { Id = "item" }));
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
        subtree.AddChild(child);
        root.AddChild(firstParent);
        root.AddChild(secondParent);
        firstParent.AddChild(subtree);
        child.Tag = "kept";
        Assert.That(firstParent.RemoveChild(subtree), Is.True);
        Assert.That(subtree.Parent, Is.Null);
        Assert.That(child.Tag, Is.EqualTo("kept"));
        var conflict = new UiElement { Id = "moving" };
        secondParent.AddChild(conflict);

        Assert.Throws<InvalidOperationException>(() => secondParent.AddChild(subtree));
        Assert.That(subtree.Parent, Is.Null);
        secondParent.RemoveChild(conflict);
        secondParent.AddChild(subtree);
        Assert.That(subtree.Parent, Is.SameAs(secondParent));
        Assert.That(child.Parent, Is.SameAs(subtree));
    }

    [Test]
    public void Disposed_subtree_cannot_be_reinserted()
    {
        using var root = new UiRoot();
        var parent = new UiElement();
        var child = new UiElement { Id = "child" };
        parent.AddChild(child);
        root.AddChild(parent);
        parent.Dispose();
        Assert.That(parent.IsDisposed, Is.True);
        Assert.That(child.IsDisposed, Is.True);
        Assert.Throws<ObjectDisposedException>(() => root.AddChild(parent));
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
