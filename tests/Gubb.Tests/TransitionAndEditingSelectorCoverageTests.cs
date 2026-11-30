using System.Diagnostics;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TransitionPresentationCoverageTests
{
    [Test]
    public void BorderRadiusTransitionSamplesMidpointThenRestoresAuthorSourceAtEnd()
    {
        var (root, element, resolver) = RadiusFixture();
        element.AddClass("from");
        root.Add(element); resolver.Update(root);
        element.CommitBorderRadiusCandidate(element.BuildBorderRadiusCandidate(0, At(0), rendered: true, null));
        element.SetClasses(["to"]); resolver.Update(root);

        var start = element.BuildBorderRadiusCandidate(0, At(0), rendered: true, null);
        element.CommitBorderRadiusCandidate(start);
        AssertRadius(element, 0, StyleOrigin.Transition);
        var middle = element.BuildBorderRadiusAdvance(At(0.5), null);
        element.CommitBorderRadiusAdvance(middle);
        AssertRadius(element, 5, StyleOrigin.Transition);
        var end = element.BuildBorderRadiusAdvance(At(1), null);
        element.CommitBorderRadiusAdvance(end);
        AssertRadius(element, 10, StyleOrigin.Author);
        Assert.That(element.HasActiveBorderRadiusTransition, Is.False);
    }

    [Test]
    public void BorderRadiusReversalShortensDurationAndReturnsToOriginalTarget()
    {
        var (root, element, resolver) = RadiusFixture();
        element.AddClass("from"); root.Add(element); resolver.Update(root);
        element.CommitBorderRadiusCandidate(element.BuildBorderRadiusCandidate(0, At(0), true, null));
        element.SetClasses(["to"]); resolver.Update(root);
        element.CommitBorderRadiusCandidate(element.BuildBorderRadiusCandidate(0, At(0), true, null));
        element.CommitBorderRadiusAdvance(element.BuildBorderRadiusAdvance(At(0.4), null));
        AssertRadius(element, 4, StyleOrigin.Transition);

        element.SetClasses(["from"]); resolver.Update(root);
        var reverse = element.BuildBorderRadiusCandidate(4, At(0.4), true, null);
        element.CommitBorderRadiusCandidate(reverse);
        Assert.That(reverse.Transition.DurationSeconds, Is.EqualTo(0.4).Within(1e-9));
        element.CommitBorderRadiusAdvance(element.BuildBorderRadiusAdvance(At(0.6), null));
        AssertRadius(element, 2, StyleOrigin.Transition);
        element.CommitBorderRadiusAdvance(element.BuildBorderRadiusAdvance(At(0.8), null));
        AssertRadius(element, 0, StyleOrigin.Author);
        Assert.That(element.HasActiveBorderRadiusTransition, Is.False);
    }

    [Test]
    public void BorderRadiusMidFlightRetargetStartsFromPresentedValue()
    {
        var (root, element, resolver) = RadiusFixture();
        element.AddClass("from"); root.Add(element); resolver.Update(root);
        element.CommitBorderRadiusCandidate(element.BuildBorderRadiusCandidate(0, At(0), true, null));
        element.SetClasses(["to"]); resolver.Update(root);
        element.CommitBorderRadiusCandidate(element.BuildBorderRadiusCandidate(0, At(0), true, null));
        element.CommitBorderRadiusAdvance(element.BuildBorderRadiusAdvance(At(0.3), null));
        AssertRadius(element, 3, StyleOrigin.Transition);

        element.SetClasses(["third"]); resolver.Update(root);
        var retarget = element.BuildBorderRadiusCandidate(3, At(0.3), true, null);
        element.CommitBorderRadiusCandidate(retarget);
        Assert.That(retarget.Presentation!.Value.Value, Is.EqualTo(3).Within(1e-9));
        element.CommitBorderRadiusAdvance(element.BuildBorderRadiusAdvance(At(0.8), null));
        AssertRadius(element, 11.5, StyleOrigin.Transition);
    }

    [Test]
    public void BorderRadiusNoneDeclarationSnapsAndDoesNotCreateActiveTransition()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        root.Add(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.BorderRadius, 0d),
            Rule(".to", StyleProperties.BorderRadius, 12d),
            new StyleRule("div", new StyleDeclaration<BorderRadiusTransition>(StyleProperties.Transition,
                StyleValue<BorderRadiusTransition>.From(BorderRadiusTransition.None)))
        ])]);
        var resolver = new StyleResolver();
        element.AddClass("from"); resolver.Update(root);
        element.CommitBorderRadiusCandidate(element.BuildBorderRadiusCandidate(0, At(0), true, null));
        element.SetClasses(["to"]); resolver.Update(root);
        var candidate = element.BuildBorderRadiusCandidate(0, At(0.5), true, null);
        element.CommitBorderRadiusCandidate(candidate);

        AssertRadius(element, 12, StyleOrigin.Author);
        Assert.That(element.HasActiveBorderRadiusTransition, Is.False);
    }

    [Test]
    public void BackgroundTransitionInterpolatesTransparentToOpaqueInPremultipliedSrgb()
    {
        var (root, element, resolver) = BackgroundFixture();
        element.AddClass("transparent"); root.Add(element); resolver.Update(root);
        element.CommitBackgroundColorCandidate(element.BuildBackgroundColorCandidate(null, At(0), true, null));
        element.SetClasses(["opaque"]); resolver.Update(root);
        element.CommitBackgroundColorCandidate(element.BuildBackgroundColorCandidate(new RgbaColor(0, 0, 255, 0), At(0), true, null));

        var middle = element.BuildBackgroundColorAdvance(At(0.5), null);
        element.CommitBackgroundColorAdvance(middle);
        Assert.That(middle.Presentation!.Value.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 128)));
        Assert.That(middle.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        element.CommitBackgroundColorAdvance(element.BuildBackgroundColorAdvance(At(1), null));
        Assert.That(element.TryGetEffective(StyleProperties.BackgroundColor, out var settled), Is.True);
        Assert.That(settled.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 255)));
        Assert.That(settled.Source.Origin, Is.EqualTo(StyleOrigin.Author));
    }

    [Test]
    public void BackgroundTransitionRetargetTowardTransparentRemainsSmooth()
    {
        var (root, element, resolver) = BackgroundFixture();
        element.AddClass("transparent"); root.Add(element); resolver.Update(root);
        element.CommitBackgroundColorCandidate(element.BuildBackgroundColorCandidate(null, At(0), true, null));
        element.SetClasses(["opaque"]); resolver.Update(root);
        element.CommitBackgroundColorCandidate(element.BuildBackgroundColorCandidate(new RgbaColor(0, 0, 255, 0), At(0), true, null));
        element.CommitBackgroundColorAdvance(element.BuildBackgroundColorAdvance(At(0.4), null));
        Assert.That(element.TryGetEffective(StyleProperties.BackgroundColor, out var beforeReverse), Is.True);
        Assert.That(beforeReverse.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 102)));

        element.SetClasses(["transparent"]); resolver.Update(root);
        var reverse = element.BuildBackgroundColorCandidate(beforeReverse.Value, At(0.4), true, null);
        element.CommitBackgroundColorCandidate(reverse);
        Assert.That(reverse.Transition.DurationSeconds, Is.EqualTo(1).Within(1e-9));
        element.CommitBackgroundColorAdvance(element.BuildBackgroundColorAdvance(At(0.9), null));
        Assert.That(element.TryGetEffective(StyleProperties.BackgroundColor, out var middle), Is.True);
        Assert.That(middle.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 51)));
        element.CommitBackgroundColorAdvance(element.BuildBackgroundColorAdvance(At(1.5), null));
        Assert.That(element.TryGetEffective(StyleProperties.BackgroundColor, out var end), Is.True);
        Assert.That(end.Value, Is.EqualTo(new RgbaColor(0, 0, 255, 0)));
        Assert.That(end.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.False);
    }

    [Test]
    public void ConstantBackgroundKeyframeStaysPresentedWhenBaseColourChangesAndRetiresOnce()
    {
        RgbaColor colour = new(20, 80, 140, 255);
        RgbaColor changedBase = new(180, 40, 60, 255);
        var (root, element, resolver) = BackgroundKeyframeFixture(colour, changedBase);
        element.AddClass("equal"); root.Add(element); resolver.Update(root);

        var start = element.BuildBackgroundColorCandidate(null, At(0), rendered: true, null);
        element.CommitBackgroundColorCandidate(start);
        Assert.That(start.Presentation!.Value.Value, Is.EqualTo(colour));
        Assert.That(start.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        var middle = element.BuildBackgroundColorAdvance(At(0.4), null);
        element.CommitBackgroundColorAdvance(middle);
        Assert.That(middle.Presentation!.Value.Value, Is.EqualTo(colour));
        element.SetClasses(["changed"]); resolver.Update(root);
        var changedBaseCandidate = element.BuildBackgroundColorCandidate(colour, At(0.6), rendered: true, null);
        element.CommitBackgroundColorCandidate(changedBaseCandidate);
        Assert.That(changedBaseCandidate.Target, Is.EqualTo(changedBase));
        Assert.That(changedBaseCandidate.Presentation!.Value.Value, Is.EqualTo(colour));
        Assert.That(changedBaseCandidate.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Transition));

        var end = element.BuildBackgroundColorAdvance(At(1), null);
        element.CommitBackgroundColorAdvance(end);
        Assert.That(end.Presentation!.Value.Value, Is.EqualTo(changedBase));
        Assert.That(end.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.False);

        var settled = element.BuildBackgroundColorCandidate(changedBase, At(1.5), rendered: true, null);
        element.CommitBackgroundColorCandidate(settled);
        Assert.That(settled.Presentation!.Value.Value, Is.EqualTo(changedBase));
        Assert.That(settled.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(settled.Transition.Completed, Is.True);
        Assert.That(element.HasActiveBackgroundColorTransition, Is.False);
    }

    [Test]
    public void ConstantBackgroundKeyframeLocalOverrideCancelsThenRemovalStartsOneNewPass()
    {
        RgbaColor baseColour = new(15, 35, 55, 255);
        RgbaColor keyframeColour = new(100, 150, 200, 255);
        RgbaColor localColour = new(210, 180, 40, 255);
        var (root, element, resolver) = BackgroundKeyframeFixture(keyframeColour, baseColour);
        root.Add(element); resolver.Update(root);

        var start = element.BuildBackgroundColorCandidate(null, At(0), rendered: true, null);
        element.CommitBackgroundColorCandidate(start);
        Assert.That(start.Presentation!.Value.Value, Is.EqualTo(keyframeColour));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        element.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)localColour);
        var local = element.BuildBackgroundColorCandidate(keyframeColour, At(0.3), rendered: true, null);
        element.CommitBackgroundColorCandidate(local);
        Assert.That(local.Presentation!.Value.Value, Is.EqualTo(localColour));
        Assert.That(local.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Local));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.False);

        Assert.That(element.LocalStyle.Clear(StyleProperties.BackgroundColor), Is.True);
        var restarted = element.BuildBackgroundColorCandidate(localColour, At(0.4), rendered: true, null);
        element.CommitBackgroundColorCandidate(restarted);
        Assert.That(restarted.Presentation!.Value.Value, Is.EqualTo(keyframeColour));
        Assert.That(restarted.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(restarted.Transition.StartTimestamp, Is.EqualTo(At(0.4)));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        var middle = element.BuildBackgroundColorAdvance(At(0.9), null);
        element.CommitBackgroundColorAdvance(middle);
        Assert.That(middle.Presentation!.Value.Value, Is.EqualTo(keyframeColour));
        var end = element.BuildBackgroundColorAdvance(At(1.5), null);
        element.CommitBackgroundColorAdvance(end);
        Assert.That(end.Presentation!.Value.Value, Is.EqualTo(baseColour));
        Assert.That(end.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.False);

        var settled = element.BuildBackgroundColorCandidate(baseColour, At(2.1), rendered: true, null);
        element.CommitBackgroundColorCandidate(settled);
        Assert.That(settled.Presentation!.Value.Value, Is.EqualTo(baseColour));
        Assert.That(settled.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(settled.Transition.Completed, Is.True);
        Assert.That(element.HasActiveBackgroundColorTransition, Is.False);
    }

    [TestCase(false, StyleOrigin.Author)]
    [TestCase(true, StyleOrigin.Inline)]
    public void ImportantBackgroundMasksActiveKeyframesThenRemovalRevealsProgressedColour(bool inlineImportant,
        StyleOrigin importantOrigin)
    {
        RgbaColor baseColour = new(30, 90, 150, 255);
        RgbaColor importantColour = new(220, 180, 40, 255);
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        var animation = new BackgroundColorKeyframeAnimation("important-mask", 1,
            TransitionEasing.Linear, new RgbaColor(0, 0, 0, 255), new RgbaColor(255, 255, 255, 255));
        IReadOnlyList<object> baseDeclarations = [
            new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor, StyleValue<RgbaColor?>.From(baseColour)),
            new StyleDeclaration<BackgroundColorKeyframeAnimation?>(StyleProperties.BackgroundAnimation,
                StyleValue<BackgroundColorKeyframeAnimation?>.From(animation))
        ];
        IReadOnlyList<object> importantDeclarations = [
            new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(importantColour), important: true)
        ];
        root.SetStyleSheets([StyleSheetParser.Parse([
            ("div", baseDeclarations), (".important", importantDeclarations)
        ]).StyleSheet]);
        if (inlineImportant)
            element.InlineStyle.Set(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(importantColour), important: true);
        else
            element.AddClass("important");
        root.Add(element);
        var resolver = new StyleResolver();
        resolver.Update(root);

        var start = element.BuildBackgroundColorCandidate(null, At(0), rendered: true, null);
        element.CommitBackgroundColorCandidate(start);
        Assert.That(start.Presentation!.Value.Value, Is.EqualTo(importantColour));
        Assert.That(start.Presentation.Value.Source.Origin, Is.EqualTo(importantOrigin));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        var maskedAdvance = element.BuildBackgroundColorAdvance(At(0.4), null);
        element.CommitBackgroundColorAdvance(maskedAdvance);
        Assert.That(maskedAdvance.Presentation!.Value.Value, Is.EqualTo(importantColour));
        Assert.That(maskedAdvance.Presentation.Value.Source.Origin, Is.EqualTo(importantOrigin));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        if (inlineImportant)
            Assert.That(element.InlineStyle.Clear(StyleProperties.BackgroundColor), Is.True);
        else
            element.SetClasses([]);
        resolver.Update(root);
        var progressed = element.BuildBackgroundColorCandidate(importantColour, At(0.5), rendered: true, null);
        element.CommitBackgroundColorCandidate(progressed);
        Assert.That(progressed.Presentation!.Value.Value, Is.EqualTo(new RgbaColor(128, 128, 128, 255)));
        Assert.That(progressed.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        var settled = element.BuildBackgroundColorAdvance(At(1.1), null);
        element.CommitBackgroundColorAdvance(settled);
        Assert.That(settled.Presentation!.Value.Value, Is.EqualTo(baseColour));
        Assert.That(settled.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.False);
    }

    private static (UiRoot Root, UiElement Element, StyleResolver Resolver) RadiusFixture()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        var sheet = new StyleSheet([
            Rule(".from", StyleProperties.BorderRadius, 0d),
            Rule(".to", StyleProperties.BorderRadius, 10d),
            Rule(".third", StyleProperties.BorderRadius, 20d),
            new StyleRule("div", new StyleDeclaration<BorderRadiusTransition>(StyleProperties.Transition,
                StyleValue<BorderRadiusTransition>.From(BorderRadiusTransition.Linear(1))))
        ]);
        root.SetStyleSheets([sheet]);
        return (root, element, new StyleResolver());
    }

    private static (UiRoot Root, UiElement Element, StyleResolver Resolver) BackgroundFixture()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".transparent", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(new RgbaColor(0, 0, 255, 0)))),
            new StyleRule(".opaque", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(new RgbaColor(255, 0, 0, 255)))),
            new StyleRule("div", new StyleDeclaration<BorderRadiusTransition>(StyleProperties.Transition,
                StyleValue<BorderRadiusTransition>.From(BorderRadiusTransition.BackgroundColorLinear(1))))
        ])]);
        return (root, element, new StyleResolver());
    }

    private static (UiRoot Root, UiElement Element, StyleResolver Resolver) BackgroundKeyframeFixture(
        RgbaColor keyframeColour, RgbaColor? changedBase = null)
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        var animation = new BackgroundColorKeyframeAnimation("constant-colour", 1,
            TransitionEasing.Linear, keyframeColour, keyframeColour);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("div", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(changedBase ?? keyframeColour))),
            new StyleRule(".equal", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(keyframeColour))),
            new StyleRule(".changed", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(changedBase ?? keyframeColour))),
            new StyleRule("div", new StyleDeclaration<BackgroundColorKeyframeAnimation?>(StyleProperties.BackgroundAnimation,
                StyleValue<BackgroundColorKeyframeAnimation?>.From(animation)))
        ])]);
        return (root, element, new StyleResolver());
    }

    private static StyleRule Rule<T>(string selector, StyleProperty<T> property, T value) =>
        new(selector, new StyleDeclaration<T>(property, StyleValue<T>.From(value)));

    private static long At(double seconds) => checked((long)Math.Round(seconds * Stopwatch.Frequency));

    private static void AssertRadius(UiElement element, double expected, StyleOrigin source)
    {
        Assert.That(element.TryGetEffective(StyleProperties.BorderRadius, out var effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(expected).Within(1e-9));
        Assert.That(effective.Source.Origin, Is.EqualTo(source));
    }
}

[TestFixture]
public sealed class EditingStateSelectorCoverageTests
{
    [Test]
    public void PlaceholderShownReadWriteAndReadOnlySelectorsFollowTextBoxState()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var box = new TextBox { Placeholder = "name", Tag = "input" };
        root.Add(box);
        root.SetStyleSheets([new StyleSheet([
            WidthRule("input:placeholder-shown", LayoutProperties.Width, 10),
            WidthRule("input:read-write", LayoutProperties.Height, 20),
            WidthRule("input:read-only", LayoutProperties.MinWidth, 30)
        ])]);
        var resolver = new StyleResolver();

        resolver.Update(root);
        AssertLength(resolver, box, LayoutProperties.Width, 10);
        AssertLength(resolver, box, LayoutProperties.Height, 20);
        box.Text = "Ada"; resolver.Update(root);
        AssertLength(resolver, box, LayoutProperties.Width, null);
        AssertLength(resolver, box, LayoutProperties.Height, 20);
        AssertLength(resolver, box, LayoutProperties.MinWidth, null);
        box.IsReadOnly = true; resolver.Update(root);
        AssertLength(resolver, box, LayoutProperties.Height, null);
        AssertLength(resolver, box, LayoutProperties.MinWidth, 30);
        box.Text = string.Empty; resolver.Update(root);
        AssertLength(resolver, box, LayoutProperties.Width, 10);
        AssertLength(resolver, box, LayoutProperties.MinWidth, 30);
    }

    [Test]
    public void FocusWithinMatchesAncestorOnlyWhileARealDescendantIsFocused()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var panel = new UiElement { Tag = "section" };
        var box = new TextBox { Tag = "input", IsTabStop = true };
        panel.Add(box); root.Add(panel);
        root.SetStyleSheets([new StyleSheet([WidthRule("section:focus-within", LayoutProperties.Width, 40)])]);
        var resolver = new StyleResolver();

        resolver.Update(root);
        Assert.That(panel.TryGetEffective(LayoutProperties.Width, out var initial), Is.True);
        Assert.That(initial.Value, Is.EqualTo(LayoutLength.Auto));
        box.SetState(focused: true); resolver.Update(root);
        AssertWidth(resolver, panel, 40);
        box.SetState(focused: false); resolver.Update(root);
        Assert.That(panel.TryGetEffective(LayoutProperties.Width, out var final), Is.True);
        Assert.That(final.Value, Is.EqualTo(LayoutLength.Auto));
    }

    private static StyleRule WidthRule(string selector, StyleProperty<LayoutLength> property, double width) =>
        new(selector, new StyleDeclaration<LayoutLength>(property, StyleValue<LayoutLength>.From(LayoutLength.Pixels(width))));

    private static void AssertWidth(StyleResolver resolver, UiElement element, double expected) =>
        AssertLength(resolver, element, LayoutProperties.Width, expected);

    private static void AssertLength(StyleResolver resolver, UiElement element, StyleProperty<LayoutLength> property, double? expected)
    {
        LayoutLength value = resolver.GetEffective(element, property);
        if (expected is double pixels)
        {
            Assert.That(value.Kind, Is.EqualTo(LayoutLengthKind.Pixels));
            Assert.That(value.Value, Is.EqualTo(pixels));
        }
        else Assert.That(value, Is.EqualTo(LayoutLength.Auto));
    }
}
