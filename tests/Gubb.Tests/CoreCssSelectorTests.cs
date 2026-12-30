using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CoreCssSelectorTests
{
    [Test]
    public void Is_ignores_an_unsupported_alternative_and_matches_a_supported_one()
    {
        var target = Element("button", "chosen");
        var selector = Selector.Parse("button:is(.chosen, :unsupported)");

        Assert.That(selector.TryMatch(target, out var specificity), Is.True);
        Assert.That(specificity, Is.EqualTo(new Specificity(0, 1, 1)));
        Assert.That(Selector.Parse("button:is(.other, :unsupported)").TryMatch(target, out _), Is.False);
    }

    [Test]
    public void Where_contributes_no_specificity_and_class_rule_wins_in_runtime_cascade()
    {
        var where = Selector.Parse(":where(#other, .target)");
        var classSelector = Selector.Parse(".target");
        Assert.That(where.Specificity, Is.EqualTo(new Specificity(0, 0, 0)));
        Assert.That(classSelector.Specificity, Is.EqualTo(new Specificity(0, 1, 0)));

        var root = new UiRoot();
        var target = Element("div", "target");
        root.AddChild(target);
        Assert.That(where.TryMatch(target, out _), Is.True);
        root.SetStyleSheets([
            new StyleSheet([
                Rule(".target", 20),
                Rule(":where(#other, .target)", 30)
            ])
        ]);

        var resolver = new StyleResolver();
        Assert.That(resolver.Update(root), Is.True);
        Assert.That(resolver.GetEffective(target, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(20)));
    }

    [Test]
    public void Not_excludes_matching_members_and_accepts_a_nonmatching_node()
    {
        var enabled = Element("button", "action");
        var disabled = Element("button", "action", "disabled");
        var selector = Selector.Parse("button:not(.disabled, #blocked)");

        Assert.That(selector.TryMatch(enabled, out _), Is.True);
        Assert.That(selector.TryMatch(disabled, out _), Is.False);
    }

    [Test]
    public void Not_rejects_an_invalid_alternative_in_its_strict_list()
    {
        Assert.Throws<FormatException>(() => Selector.Parse("button:not(.disabled, :unsupported)"));
        Assert.Throws<FormatException>(() => Selector.Parse("button:not(.disabled,)"));
    }

    [Test]
    public void Simple_logical_groups_match_live_authored_and_compiled_selectors_without_allocating()
    {
        const string source = "button:is(label, button):where(.chosen, #active):not(.disabled, #blocked)";
        Selector authored = Selector.Parse(source);
        Selector compiled = Selector.FromCompiledParts(null, authored.ExportCompiledParts());
        var target = Element("button", "chosen");

        foreach (Selector selector in new[] { authored, compiled })
        {
            Assert.That(selector.TryMatch(target, out _), Is.True, source);

            long before = GC.GetAllocatedBytesForCurrentThread();
            bool matched = selector.TryMatch(target, out _);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(matched, Is.True, source);
            Assert.That(bytes, Is.Zero, source);
        }

        target.AddClass("disabled");
        Assert.That(authored.TryMatch(target, out _), Is.False, source);
        Assert.That(compiled.TryMatch(target, out _), Is.False, source);
    }

    [Test]
    public void Simple_matching_falls_back_when_a_later_alternative_uses_a_relation()
    {
        var root = Element("section");
        var target = Element("button", "chosen");
        root.AddChild(target);

        Assert.That(Selector.Parse("button:is(.other, :is(section .chosen))").TryMatch(target, out _), Is.True);
        Assert.That(Selector.Parse("button:is(.other, section .chosen.extra)").TryMatch(target, out _), Is.False);
    }

    [Test]
    public void Child_and_descendant_combinators_match_the_retained_parent_chain()
    {
        var root = new UiRoot();
        var section = Element("section", "panel");
        var wrapper = Element("div", "inner");
        var target = Element("button", "target");
        wrapper.AddChild(target);
        section.AddChild(wrapper);
        root.AddChild(section);

        Assert.That(Selector.Parse("section.panel > .inner").TryMatch(wrapper, out _), Is.True);
        Assert.That(Selector.Parse(".panel button.target").TryMatch(target, out _), Is.True);
        Assert.That(Selector.Parse("section > button.target").TryMatch(target, out _), Is.False);
    }

    [Test]
    public void Adjacent_and_subsequent_sibling_combinators_use_element_siblings()
    {
        var root = new UiRoot();
        var list = Element("div", "items");
        var first = Element("button", "first");
        var middle = Element("span", "middle");
        var last = Element("button", "last");
        list.AddChild(first);
        list.AddChild(middle);
        list.AddChild(last);
        root.AddChild(list);

        Assert.That(Selector.Parse(".first + .middle").TryMatch(middle, out _), Is.True);
        Assert.That(Selector.Parse(".first + .last").TryMatch(last, out _), Is.False);
        Assert.That(Selector.Parse(".first ~ .last").TryMatch(last, out _), Is.True);
    }

    [Test]
    public void Final_ancestor_search_matches_without_allocating()
    {
        const string source = ".histogram .row > div";
        Selector authored = Selector.Parse(source);
        Selector compiled = Selector.FromCompiledParts(source, authored.ExportCompiledParts());

        var root = Element("section", "histogram");
        var wrapper = Element("section");
        var row = Element("div", "row");
        var target = Element("div");
        row.AddChild(target);
        wrapper.AddChild(row);
        root.AddChild(wrapper);

        foreach (Selector selector in new[] { authored, compiled })
        {
            Assert.That(selector.TryMatch(target, out _), Is.True);

            long before = GC.GetAllocatedBytesForCurrentThread();
            bool matched = selector.TryMatch(target, out var specificity);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(matched, Is.True);
            Assert.That(specificity, Is.EqualTo(new Specificity(0, 2, 1)));
            Assert.That(bytes, Is.Zero);
        }
    }

    [Test]
    public void FocusVisible_matches_only_the_focus_visible_state_and_has_pseudo_class_specificity()
    {
        var target = Element("button", "action");
        Selector selector = Selector.Parse("button.action:focus-visible");

        Assert.That(selector.Specificity, Is.EqualTo(new Specificity(0, 2, 1)));
        Assert.That(selector.TryMatch(target, out _), Is.False);
        target.SetInteractionState(focused: true, focusVisible: false);
        Assert.That(selector.TryMatch(target, out _), Is.False, "Ordinary focus does not imply a visible cue.");
        target.SetInteractionState(focusVisible: true);
        Assert.That(selector.TryMatch(target, out _), Is.True);
        Assert.That(Selector.Parse(":focus").TryMatch(target, out _), Is.True);
        target.SetInteractionState(focused: false);
        Assert.That(selector.TryMatch(target, out _), Is.False, "A control without focus cannot retain a visible cue.");
    }

    private static UiElement Element(string tag, params string[] classes)
    {
        var element = new UiElement { Tag = tag };
        foreach (string className in classes) element.AddClass(className);
        return element;
    }

    private static StyleRule Rule(string selector, double width) => new(selector,
        new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(width))));
}
