using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

public sealed class CompiledUiFactoryRollbackCoverageTests
{
    [Test]
    public void Failed_component_load_preserves_adopted_component_and_private_subtree()
    {
        UiElement? component = null;
        UiElement? privateChild = null;
        UiElement? successorOwner = null;
        UiElement? independent = null;
        int independentCleanupCount = 0;
        var primary = new InvalidOperationException("component factory failure");
        CompiledUiRegistry registry = ComponentRegistry()
            .RegisterComponent(new CompiledComponentRegistration("test.first", () =>
            {
                component = new UiElement();
                privateChild = new UiInstance();
                component.Add(privateChild);
                return component;
            }))
            .RegisterComponent(new CompiledComponentRegistration("test.second", () =>
            {
                successorOwner = new UiElement();
                successorOwner.Add(component!);
                throw primary;
            }));
        registry.RegisterKind("tracked", () =>
        {
            independent = new UiElement();
            _ = independent.RegisterBeforeDispose(() => independentCleanupCount++);
            return independent;
        });

        Exception error = Assert.Catch<Exception>(() => CompiledUiLoader.Prepare(
            ComponentFailureDescription("tracked", "test.first", "test.second"), registry: registry))!;

        Assert.That(ContainsExceptionIdentity(error, primary), Is.True);
        Assert.That(component, Is.Not.Null);
        Assert.That(privateChild, Is.Not.Null);
        Assert.That(successorOwner, Is.Not.Null);
        Assert.That(successorOwner!.IsDisposed, Is.False);
        Assert.That(component!.IsDisposed, Is.False);
        Assert.That(component.Parent, Is.SameAs(successorOwner));
        Assert.That(component.InternalChildren, Does.Contain(privateChild));
        Assert.That(privateChild!.IsDisposed, Is.False);
        Assert.That(privateChild.Parent, Is.SameAs(component));
        Assert.That(independent!.IsDisposed, Is.True);
        Assert.That(independentCleanupCount, Is.EqualTo(1));
    }

    [Test]
    public void Failed_component_load_retires_component_with_unchanged_captured_ownership()
    {
        UiElement? component = null;
        UiElement? privateChild = null;
        var primary = new InvalidOperationException("component factory failure");
        CompiledUiRegistry registry = ComponentRegistry()
            .RegisterComponent(new CompiledComponentRegistration("test.first", () =>
            {
                component = new UiElement();
                privateChild = new UiInstance();
                component.Add(privateChild);
                return component;
            }))
            .RegisterComponent(new CompiledComponentRegistration("test.second", () => throw primary));

        Exception error = Assert.Catch<Exception>(() => CompiledUiLoader.Prepare(
            ComponentFailureDescription("element", "test.first", "test.second"), registry: registry))!;

        Assert.That(ContainsExceptionIdentity(error, primary), Is.True);
        Assert.That(component!.IsDisposed, Is.True);
        Assert.That(privateChild!.IsDisposed, Is.True);
    }

    [Test]
    public void Failed_component_load_preserves_foreign_child_grafted_into_captured_component()
    {
        UiElement? component = null;
        UiElement? foreignChild = null;
        UiElement? independent = null;
        var primary = new InvalidOperationException("component factory failure");
        CompiledUiRegistry registry = ComponentRegistry()
            .RegisterComponent(new CompiledComponentRegistration("test.first", () => component = new UiElement()))
            .RegisterComponent(new CompiledComponentRegistration("test.second", () =>
            {
                foreignChild = new UiElement();
                component!.Add(foreignChild);
                throw primary;
            }));
        registry.RegisterKind("tracked", () => independent = new UiElement());

        Exception error = Assert.Catch<Exception>(() => CompiledUiLoader.Prepare(
            ComponentFailureDescription("tracked", "test.first", "test.second"), registry: registry))!;

        Assert.That(ContainsExceptionIdentity(error, primary), Is.True);
        Assert.That(component, Is.Not.Null);
        Assert.That(component!.IsDisposed, Is.False);
        Assert.That(foreignChild, Is.Not.Null);
        Assert.That(foreignChild!.IsDisposed, Is.False);
        Assert.That(foreignChild.Parent, Is.SameAs(component));
        Assert.That(independent!.IsDisposed, Is.True);
    }

    [Test]
    public void Failed_component_load_rejects_detach_and_reinsert_of_captured_child()
    {
        UiElement? component = null;
        UiElement? privateScope = null;
        UiElement? originalParent = null;
        UiElement? privateChild = null;
        UiElement? independent = null;
        var primary = new InvalidOperationException("component factory failure");
        CompiledUiRegistry registry = ComponentRegistry()
            .RegisterComponent(new CompiledComponentRegistration("test.first", () =>
            {
                component = new UiElement();
                privateScope = new UiInstance();
                originalParent = new UiElement();
                privateChild = new UiElement();
                privateScope.Add(originalParent);
                originalParent.Add(privateChild);
                component.Add(privateScope);
                return component;
            }))
            .RegisterComponent(new CompiledComponentRegistration("test.second", () =>
            {
                originalParent!.Remove(privateChild!);
                originalParent.Add(privateChild!);
                throw primary;
            }));
        registry.RegisterKind("tracked", () => independent = new UiElement());

        Exception error = Assert.Catch<Exception>(() => CompiledUiLoader.Prepare(
            ComponentFailureDescription("tracked", "test.first", "test.second"), registry: registry))!;

        Assert.That(ContainsExceptionIdentity(error, primary), Is.True);
        Assert.That(component, Is.Not.Null);
        Assert.That(component!.IsDisposed, Is.False);
        Assert.That(originalParent, Is.Not.Null);
        Assert.That(originalParent!.IsDisposed, Is.False);
        Assert.That(privateChild, Is.Not.Null);
        Assert.That(privateChild!.IsDisposed, Is.False);
        Assert.That(privateChild.Parent, Is.SameAs(originalParent));
        Assert.That(independent!.IsDisposed, Is.True);
    }

    [Test]
    public void Component_cleanup_requalifies_later_adoption_and_retains_both_errors()
    {
        UiElement? laterComponent = null;
        UiElement? successorOwner = null;
        UiElement? callbackNode = null;
        UiElement? independent = null;
        int independentCleanupCount = 0;
        var primary = new InvalidOperationException("primary load failure");
        var cleanup = new InvalidOperationException("independent cleanup failure");
        CompiledUiRegistry registry = ComponentRegistry()
            .RegisterComponent(new CompiledComponentRegistration("test.first", static () => new UiElement()))
            .RegisterComponent(new CompiledComponentRegistration("test.second", () => laterComponent = new UiElement()));
        registry.RegisterKind("callback", () =>
        {
            callbackNode = new UiElement();
            _ = callbackNode.RegisterBeforeDispose(() =>
            {
                successorOwner = new UiElement();
                successorOwner.Add(laterComponent!);
                throw cleanup;
            });
            return callbackNode;
        });
        registry.RegisterKind("tracked", () =>
        {
            independent = new UiElement();
            _ = independent.RegisterBeforeDispose(() => independentCleanupCount++);
            return independent;
        });
        registry.RegisterKind<UiElement>("failure", () => throw primary);
        CompiledUiDescription description = ComponentFailureDescription("callback", "test.first", "test.second", "tracked", "failure");

        Exception error = Assert.Catch<Exception>(() => CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(ContainsExceptionIdentity(error, primary), Is.True);
        Assert.That(ContainsExceptionIdentity(error, cleanup), Is.True);
        Assert.That(laterComponent, Is.Not.Null);
        Assert.That(laterComponent!.IsDisposed, Is.False);
        Assert.That(laterComponent.Parent, Is.SameAs(successorOwner));
        Assert.That(successorOwner, Is.Not.Null);
        Assert.That(successorOwner!.IsDisposed, Is.False);
        Assert.That(independent!.IsDisposed, Is.True);
        Assert.That(independentCleanupCount, Is.EqualTo(1));
    }

    [Test]
    public void Failed_treeview_load_preserves_adopted_compiled_scaffold_and_reloads_cleanly()
    {
        TreeView? tree = null;
        UiElement? adoptedPart = null;
        UiElement? adoptedOwner = null;
        UiElement? independent = null;
        bool mutateScaffold = true;
        CompiledUiRegistry registry = CompiledUiRegistry.CreateDefault();
        registry.RegisterComponent(new CompiledComponentRegistration("test.scaffold-mutator", () =>
        {
            if (mutateScaffold)
            {
                UiElement viewport = tree!.InternalChildren[0] as UiElement
                    ?? throw new AssertionException("The compiled TreeView must expose its constructor viewport.");
                adoptedPart = viewport.InternalChildren[0] as UiElement
                    ?? throw new AssertionException("The viewport must contain its constructor content root.");
                ((UiElement)tree.InternalChildren[0]).Remove(adoptedPart);
                adoptedOwner = new UiElement();
                adoptedOwner.Add(adoptedPart);
            }
            return new UiElement();
        }));
        registry.RegisterKind("tracked", () => independent = new UiElement());
        registry.Kinds["treeview"] = new CompiledUiRegistry.KindDefinition(() => tree = TreeView.CreateForCompiledLoading(), element => element is TreeView);
        CompiledUiDescription description = new(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("treeview", id: "tree", tag: "div", properties: [new CompiledPropertyValue("model", CompiledValue.From("{\"nodes\":[{\"key\":\"root\",\"text\":\"Root\",\"expanded\":true,\"children\":[{\"key\":\"child\",\"text\":\"Child\",\"expanded\":false,\"children\":[]}]}],\"selected\":\"child\"}"))]),
            new CompiledNodeDefinition("component", properties: [new CompiledPropertyValue("component-key", CompiledValue.From("test.scaffold-mutator"))]),
            new CompiledNodeDefinition("tracked")
        ]);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description, registry: registry))!;

        Assert.That(error.Message, Does.Contain("TreeView").And.Contain("scaffold"));
        Assert.That(tree, Is.Not.Null);
        Assert.That(tree!.IsDisposed, Is.False);
        Assert.That(adoptedPart, Is.Not.Null);
        Assert.That(adoptedPart!.IsDisposed, Is.False);
        Assert.That(adoptedPart.Parent, Is.SameAs(adoptedOwner));
        Assert.That(adoptedOwner, Is.Not.Null);
        Assert.That(adoptedOwner!.IsDisposed, Is.False);
        Assert.That(independent!.IsDisposed, Is.True);

        mutateScaffold = false;
        PreparedUi prepared = CompiledUiLoader.Prepare(description, registry: registry);
        Assert.That(tree.IsDisposed, Is.False);
        Assert.That(tree.Nodes, Has.Count.EqualTo(1));
        prepared.Instance.Dispose();
    }

    private static CompiledUiRegistry ComponentRegistry() => CompiledUiRegistry.CreateDefault();

    private static bool ContainsExceptionIdentity(Exception actual, Exception expected)
    {
        if (ReferenceEquals(actual, expected)) return true;
        if (actual is AggregateException aggregate && aggregate.InnerExceptions.Any(inner => ContainsExceptionIdentity(inner, expected)))
            return true;
        return actual.InnerException is { } innerException && ContainsExceptionIdentity(innerException, expected);
    }

    private static CompiledUiDescription ComponentFailureDescription(string firstKind, string firstComponentKey,
        string secondComponentKey, string? nextKind = null, string? finalKind = null)
    {
        var nodes = new List<CompiledNodeDefinition> { new("element") };
        var children = new List<CompiledContent>();
        AddKind(firstKind);
        AddComponent(firstComponentKey);
        AddComponent(secondComponentKey);
        if (nextKind is not null) AddKind(nextKind);
        if (finalKind is not null) AddKind(finalKind);
        nodes[0] = new CompiledNodeDefinition("element", content: children);
        return new CompiledUiDescription(nodes);

        void AddKind(string kind)
        {
            int index = nodes.Count;
            children.Add(CompiledContent.Child(index));
            nodes.Add(new CompiledNodeDefinition(kind));
        }

        void AddComponent(string key)
        {
            int index = nodes.Count;
            children.Add(CompiledContent.Child(index));
            nodes.Add(new CompiledNodeDefinition("component",
                properties: [new CompiledPropertyValue("component-key", CompiledValue.From(key))]));
        }
    }

    [Test]
    public void Failed_load_preserves_colour_editor_moved_to_foreign_parent_and_disposes_owned_branch()
    {
        UiElement? parent = null;
        ColourField? field = null;
        TextBox? editor = null;
        Label? swatch = null;
        UiElement? foreign = null;
        var registry = new CompiledUiRegistry()
            .RegisterKind("element", static () => new UiElement())
            .RegisterKind("captured-parent", () => parent = new UiElement())
            .RegisterKind("colourfield", () => field = new ColourField())
            .RegisterKind("mutator", () =>
            {
                ColourField activeField = field ?? throw new AssertionException("The colour field factory must run before the mutator.");
                swatch = activeField.Swatch;
                editor = activeField.Editor;
                foreign = new UiElement();
                activeField.Remove(editor);
                foreign.Add(editor);
                return new UiElement();
            });
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("captured-parent", content: [CompiledContent.Child(2), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("colourfield", id: "field", tag: "div"),
            new CompiledNodeDefinition("mutator")
        ]);

        var error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description, registry: registry));

        Assert.That(error!.Message, Does.Contain("loaded ColourField"));
        Assert.That(parent, Is.Not.Null);
        Assert.That(field, Is.Not.Null);
        Assert.That(swatch, Is.Not.Null);
        Assert.That(parent!.IsDisposed, Is.True);
        Assert.That(field!.IsDisposed, Is.True);
        Assert.That(swatch!.IsDisposed, Is.True);
        Assert.That(foreign, Is.Not.Null);
        Assert.That(foreign!.IsDisposed, Is.False);
        Assert.That(editor, Is.Not.Null);
        Assert.That(editor!.IsDisposed, Is.False);
        Assert.That(editor.Parent, Is.SameAs(foreign));
        Assert.That(foreign.InternalChildren, Does.Contain(editor));
    }

    [Test]
    public void Failed_load_detaches_field_without_disposing_foreign_child_added_during_factory_creation()
    {
        UiElement? parent = null;
        ColourField? field = null;
        UiElement? external = null;
        var registry = new CompiledUiRegistry()
            .RegisterKind("element", static () => new UiElement())
            .RegisterKind("captured-parent", () => parent = new UiElement())
            .RegisterKind("colourfield", () => field = new ColourField())
            .RegisterKind("mutator", () =>
            {
                ColourField activeField = field ?? throw new AssertionException("The colour field factory must run before the mutator.");
                external = new UiElement();
                activeField.Add(external);
                return new UiElement();
            });
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("captured-parent", content: [CompiledContent.Child(2), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("colourfield", id: "field", tag: "div"),
            new CompiledNodeDefinition("mutator")
        ]);

        var error = Assert.Throws<InvalidDataException>(() => CompiledUiLoader.Prepare(description, registry: registry));

        Assert.That(error!.Message, Does.Contain("loaded ColourField"));
        Assert.That(parent, Is.Not.Null);
        Assert.That(field, Is.Not.Null);
        Assert.That(parent!.IsDisposed, Is.True);
        Assert.That(field!.IsDisposed, Is.True);
        Assert.That(external, Is.Not.Null);
        Assert.That(external!.IsDisposed, Is.False);
        Assert.That(external.Parent, Is.Null);
    }
}
