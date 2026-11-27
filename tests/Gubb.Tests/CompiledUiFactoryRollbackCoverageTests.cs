using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

public sealed class CompiledUiFactoryRollbackCoverageTests
{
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
