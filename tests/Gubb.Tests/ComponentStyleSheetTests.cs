using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ComponentStyleSheetTests
{
    [Test]
    public void Component_defaults_are_scoped_and_application_rules_keep_their_cascade_priority()
    {
        var root = new UiRoot();
        var outside = new UiElement { Tag = "div" };
        outside.AddClass("outside");
        var outer = new StyleOwner(Sheet(Rule("#target", 12)));
        outer.Tag = "section";
        var inner = new StyleOwner(Sheet(Rule(".outside #target", 90), Rule("#target", 24)));
        inner.Tag = "article";
        inner.Id = "inner";
        var target = new UiElement { Tag = "label", Id = "target" };
        target.AddClass("target");

        inner.AddChild(target);
        outer.AddChild(inner);
        outside.AddChild(outer);
        root.AddChild(outside);

        root.SetStyleSheets([Sheet(Rule(".target", 36))]);
        var resolver = new StyleResolver();
        Assert.That(resolver.Update(root, 320), Is.True);
        AssertWidth(target, 36);

        root.SetStyleSheets([]);
        Assert.That(resolver.Update(root, 320), Is.True);
        AssertWidth(target, 12);

        inner.SetDefaults(Sheet(Rule("#target", 48, important: true)));
        Assert.That(resolver.Update(root, 320), Is.True);
        AssertWidth(target, 48);

        root.SetStyleSheets([Sheet(Rule("#target", 60, important: true))]);
        _ = resolver.Update(root, 320);
        AssertWidth(target, 60);

        inner.SetDefaults(Sheet(
            new StyleRule("#target", 500, Declaration(90, important: true)),
            Rule("#target", 48, important: true)));
        _ = resolver.Update(root, 320);
        AssertWidth(target, 60);
        _ = resolver.Update(root, 600);
        AssertWidth(target, 60);

        inner.SetDefaults(Sheet(Rule("#inner #target", 72, important: true)));
        Assert.That(resolver.Update(root, 320), Is.True);
        AssertWidth(target, 72);

        inner.SetDefaults(Sheet(new StyleRule(".active #target", Declaration(25, important: true))));
        _ = resolver.Update(root, 320);
        inner.AddClass("active");
        Assert.That(resolver.Update(root, 320), Is.True);
        AssertWidth(target, 25);

        root.SetStyleSheets([]);
        inner.SetDefaults(new StyleSheet([]));
        Assert.That(resolver.Update(root, 320), Is.True);
        outer.RemoveChild(inner);
        outside.AddChild(inner);
        Assert.That(resolver.Update(root, 320), Is.True);
        Assert.That(target.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> movedWidth), Is.True);
        Assert.That(movedWidth.Source.Origin, Is.Not.EqualTo(StyleOrigin.Author));

        outside.RemoveChild(inner);
        outer.AddChild(inner);
        outer.SetDefaults(Sheet(new StyleRule("#target", 500, Declaration(81))));
        _ = resolver.Update(root, 320);
        Assert.That(resolver.Update(root, 600), Is.True);
        AssertWidth(target, 81);
    }

    [Test]
    public void Scoped_rules_do_not_match_ancestors_or_siblings_outside_the_component_root()
    {
        var outside = new UiElement { Tag = "div" };
        var scope = new UiElement { Tag = "section" };
        var previous = new UiElement { Tag = "div" };
        var target = new UiElement { Tag = "label" };
        outside.AddChild(new UiElement { Tag = "div" });
        outside.AddChild(scope);
        scope.AddChild(previous);
        scope.AddChild(target);

        Assert.That(Selector.Parse("div section").TryMatch(scope, scope, out _), Is.False);
        Assert.That(Selector.Parse("div + section").TryMatch(scope, scope, out _), Is.False);
        Assert.That(Selector.Parse(":is(div section)").TryMatch(scope, scope, out _), Is.False);
        Assert.That(Selector.Parse(":is(div + section)").TryMatch(scope, scope, out _), Is.False);
        Assert.That(Selector.Parse("section label").TryMatch(target, scope, out _), Is.True);
        Assert.That(Selector.Parse(":is(div + label)").TryMatch(target, scope, out _), Is.True);
        Assert.That(Selector.Parse(":root").TryMatch(scope, scope, out _), Is.False);
        Assert.That(Selector.Parse(":nth-child(1)").TryMatch(scope, scope, out _), Is.True);
        Assert.That(Selector.Parse(":nth-child(2)").TryMatch(scope, scope, out _), Is.False);

        scope.Tag = null;
        Assert.That(Selector.Parse(":first-child:only-child:nth-child(1)").TryMatch(scope, scope, out _), Is.True);
        Assert.That(Selector.Parse(":first-of-type, :nth-of-type(1)").TryMatch(scope, scope, out _), Is.False);
    }

    [Test]
    public void Component_container_rules_require_the_viewport_and_update_through_the_hosted_path()
    {
        var root = new UiRoot();
        var component = new StyleOwner(new StyleSheet([
            StyleRule.ForContainerWidth(".target", Selector.Parse(".target"),
                [Declaration(80)], new ContainerWidthCondition(minWidth: 100))
        ]));
        component.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        component.LocalStyle.Set(LayoutProperties.ContainerType, LayoutContainerType.InlineSize);
        component.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(200));
        var target = new UiElement { Tag = "label" };
        target.AddClass("target");
        component.AddChild(target);
        root.AddChild(component);

        var resolver = new StyleResolver();
        Assert.Throws<InvalidOperationException>(() => resolver.Update(root));
        Assert.Throws<InvalidOperationException>(() => resolver.UpdateHosted(root, null, null));
        _ = resolver.UpdateHosted(root, 600, 300, layoutViewportWidth: 600);
        AssertWidth(target, 80);
    }

    [Test]
    public void Coordinator_reapplies_component_viewport_rules_after_resize()
    {
        var root = new UiRoot();
        root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var component = new StyleOwner();
        component.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var target = new UiElement { Tag = "label" };
        target.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        target.AddClass("target");
        component.AddChild(target);
        root.AddChild(component);

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 100, 100));
        Assert.That(target.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> initialWidth), Is.True);
        Assert.That(initialWidth.Value.Kind, Is.EqualTo(LayoutLengthKind.Auto));

        component.SetDefaults(Sheet(new StyleRule(".target", 150, Declaration(80))));
        coordinator.Update(new LogicalBounds(0, 0, 100, 100));
        Assert.That(target.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> beforeThreshold), Is.True);
        Assert.That(beforeThreshold.Value.Kind, Is.EqualTo(LayoutLengthKind.Auto));

        coordinator.Update(new LogicalBounds(0, 0, 200, 100));
        AssertWidth(target, 80);
    }

    private static StyleRule Rule(string selector, double width, bool important = false) =>
        new(selector, Declaration(width, important));

    private static StyleDeclaration<LayoutLength> Declaration(double width, bool important = false) =>
        new(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(width)), important);

    private static StyleSheet Sheet(params StyleRule[] rules) => new(rules);

    private static void AssertWidth(UiElement element, double expected)
    {
        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> width), Is.True);
        Assert.That(width.Value.Kind, Is.EqualTo(LayoutLengthKind.Pixels));
        Assert.That(width.Value.Value, Is.EqualTo(expected));
    }

    private sealed class StyleOwner : UiElement
    {
        internal StyleOwner() { }

        internal StyleOwner(StyleSheet styleSheet) => SetComponentStyleSheets([styleSheet]);

        internal void SetDefaults(StyleSheet sheet) => SetComponentStyleSheets([sheet]);
    }
}
