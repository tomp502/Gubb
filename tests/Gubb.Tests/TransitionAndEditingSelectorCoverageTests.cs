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
    public void SettledManualPlacementSkipsLayoutUntilStyleOrVisibilityChanges()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var button = new Button("Ready");
        root.AddChild(button);
        var bounds = new LogicalBounds(0, 0, 100, 24);
        int layoutCalls = 0;
        Func<LogicalBounds, IReadOnlyList<ControlPlacement>> layout = _ =>
        {
            layoutCalls++;
            return [new ControlPlacement(button, bounds)];
        };

        using var coordinator = new ControlCoordinator(root, layout, static () => { });
        var viewport = new LogicalBounds(0, 0, 120, 40);
        coordinator.Update(viewport, layout);
        Assert.That(layoutCalls, Is.EqualTo(1));
        using ControlFrame initial = coordinator.Capture();
        using ControlFrame repeated = coordinator.Capture();
        coordinator.Update(viewport, layout);
        Assert.That(layoutCalls, Is.EqualTo(1));
        Assert.That(repeated.VisualSerial, Is.EqualTo(initial.VisualSerial));

        RgbColor authored = new(32, 119, 181);
        root.SetStyleSheets([new StyleSheet([new StyleRule("button",
            new StyleDeclaration<RgbColor>(StyleProperties.Color, StyleValue<RgbColor>.From(authored)))])]);
        coordinator.Update(viewport, layout);
        Assert.That(layoutCalls, Is.EqualTo(2));
        using ControlFrame styled = coordinator.Capture();
        ButtonDrawing styledDrawing = (ButtonDrawing)styled.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, button)).Drawing!;
        Assert.That(styledDrawing.Foreground, Is.EqualTo(authored));
        Assert.That(styled.VisualSerial, Is.GreaterThan(repeated.VisualSerial));

        root.SetStyleSheets([new StyleSheet([new StyleRule("button",
            new StyleDeclaration<RgbColor>(StyleProperties.Color, StyleValue<RgbColor>.From(authored)),
            new StyleDeclaration<VisibilityMode>(StyleProperties.Visibility,
                StyleValue<VisibilityMode>.From(VisibilityMode.Hidden)))])]);
        coordinator.Update(viewport, layout);
        Assert.That(layoutCalls, Is.EqualTo(3));
        using ControlFrame hidden = coordinator.Capture();
        Assert.That(hidden.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, button)).Drawing, Is.Null);
        Assert.That(hidden.VisualSerial, Is.GreaterThan(styled.VisualSerial));
        Assert.That(styledDrawing.Foreground, Is.EqualTo(authored), "Published frames remain immutable after visibility changes.");
    }

    [Test]
    public void BorderRadiusTransitionSamplesMidpointThenRestoresAuthorSourceAtEnd()
    {
        var (root, element, resolver) = RadiusFixture();
        element.AddClass("from");
        root.AddChild(element); resolver.Update(root);
        element.CommitBorderRadiusUpdate(element.BuildBorderRadiusUpdate(0, At(0), rendered: true, null));
        element.SetClasses(["to"]); resolver.Update(root);

        var start = element.BuildBorderRadiusUpdate(0, At(0), rendered: true, null);
        element.CommitBorderRadiusUpdate(start);
        AssertRadius(element, 0, StyleOrigin.Transition);
        var middle = element.BuildBorderRadiusFrame(At(0.5), null);
        element.CommitBorderRadiusFrame(middle);
        AssertRadius(element, 5, StyleOrigin.Transition);
        var end = element.BuildBorderRadiusFrame(At(1), null);
        element.CommitBorderRadiusFrame(end);
        AssertRadius(element, 10, StyleOrigin.Author);
        Assert.That(element.HasActiveBorderRadiusTransition, Is.False);
    }

    [Test]
    public void BorderRadiusReversalShortensDurationAndReturnsToOriginalTarget()
    {
        var (root, element, resolver) = RadiusFixture();
        element.AddClass("from"); root.AddChild(element); resolver.Update(root);
        element.CommitBorderRadiusUpdate(element.BuildBorderRadiusUpdate(0, At(0), true, null));
        element.SetClasses(["to"]); resolver.Update(root);
        element.CommitBorderRadiusUpdate(element.BuildBorderRadiusUpdate(0, At(0), true, null));
        element.CommitBorderRadiusFrame(element.BuildBorderRadiusFrame(At(0.4), null));
        AssertRadius(element, 4, StyleOrigin.Transition);

        element.SetClasses(["from"]); resolver.Update(root);
        var reverse = element.BuildBorderRadiusUpdate(4, At(0.4), true, null);
        element.CommitBorderRadiusUpdate(reverse);
        Assert.That(reverse.Transition.DurationSeconds, Is.EqualTo(0.4).Within(1e-9));
        element.CommitBorderRadiusFrame(element.BuildBorderRadiusFrame(At(0.6), null));
        AssertRadius(element, 2, StyleOrigin.Transition);
        element.CommitBorderRadiusFrame(element.BuildBorderRadiusFrame(At(0.8), null));
        AssertRadius(element, 0, StyleOrigin.Author);
        Assert.That(element.HasActiveBorderRadiusTransition, Is.False);
    }

    [Test]
    public void BorderRadiusMidFlightRetargetStartsFromPresentedValue()
    {
        var (root, element, resolver) = RadiusFixture();
        element.AddClass("from"); root.AddChild(element); resolver.Update(root);
        element.CommitBorderRadiusUpdate(element.BuildBorderRadiusUpdate(0, At(0), true, null));
        element.SetClasses(["to"]); resolver.Update(root);
        element.CommitBorderRadiusUpdate(element.BuildBorderRadiusUpdate(0, At(0), true, null));
        element.CommitBorderRadiusFrame(element.BuildBorderRadiusFrame(At(0.3), null));
        AssertRadius(element, 3, StyleOrigin.Transition);

        element.SetClasses(["third"]); resolver.Update(root);
        var retarget = element.BuildBorderRadiusUpdate(3, At(0.3), true, null);
        element.CommitBorderRadiusUpdate(retarget);
        Assert.That(retarget.Presentation!.Value.Value, Is.EqualTo(3).Within(1e-9));
        element.CommitBorderRadiusFrame(element.BuildBorderRadiusFrame(At(0.8), null));
        AssertRadius(element, 11.5, StyleOrigin.Transition);
    }

    [Test]
    public void BorderRadiusNoneDeclarationSnapsAndDoesNotCreateActiveTransition()
    {
        var root = new UiRoot(); root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.BorderRadius, 0d),
            Rule(".to", StyleProperties.BorderRadius, 12d),
            new StyleRule("div", new StyleDeclaration<BorderRadiusTransition>(StyleProperties.Transition,
                StyleValue<BorderRadiusTransition>.From(BorderRadiusTransition.None)))
        ])]);
        var resolver = new StyleResolver();
        element.AddClass("from"); resolver.Update(root);
        element.CommitBorderRadiusUpdate(element.BuildBorderRadiusUpdate(0, At(0), true, null));
        element.SetClasses(["to"]); resolver.Update(root);
        var candidate = element.BuildBorderRadiusUpdate(0, At(0.5), true, null);
        element.CommitBorderRadiusUpdate(candidate);

        AssertRadius(element, 12, StyleOrigin.Author);
        Assert.That(element.HasActiveBorderRadiusTransition, Is.False);
    }

    [Test]
    public void BackgroundTransitionInterpolatesTransparentToOpaqueInPremultipliedSrgb()
    {
        var (root, element, resolver) = BackgroundFixture();
        element.AddClass("transparent"); root.AddChild(element); resolver.Update(root);
        element.CommitBackgroundColorUpdate(element.BuildBackgroundColorUpdate(null, At(0), true, null));
        element.SetClasses(["opaque"]); resolver.Update(root);
        element.CommitBackgroundColorUpdate(element.BuildBackgroundColorUpdate(new RgbaColor(0, 0, 255, 0), At(0), true, null));

        var middle = element.BuildBackgroundColorFrame(At(0.5), null);
        element.CommitBackgroundColorFrame(middle);
        Assert.That(middle.Presentation!.Value.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 128)));
        Assert.That(middle.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        element.CommitBackgroundColorFrame(element.BuildBackgroundColorFrame(At(1), null));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out var settled), Is.True);
        Assert.That(settled.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 255)));
        Assert.That(settled.Source.Origin, Is.EqualTo(StyleOrigin.Author));
    }

    [Test]
    public void BackgroundTransitionRetargetTowardTransparentRemainsSmooth()
    {
        var (root, element, resolver) = BackgroundFixture();
        element.AddClass("transparent"); root.AddChild(element); resolver.Update(root);
        element.CommitBackgroundColorUpdate(element.BuildBackgroundColorUpdate(null, At(0), true, null));
        element.SetClasses(["opaque"]); resolver.Update(root);
        element.CommitBackgroundColorUpdate(element.BuildBackgroundColorUpdate(new RgbaColor(0, 0, 255, 0), At(0), true, null));
        element.CommitBackgroundColorFrame(element.BuildBackgroundColorFrame(At(0.4), null));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out var beforeReverse), Is.True);
        Assert.That(beforeReverse.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 102)));

        element.SetClasses(["transparent"]); resolver.Update(root);
        var reverse = element.BuildBackgroundColorUpdate(beforeReverse.Value, At(0.4), true, null);
        element.CommitBackgroundColorUpdate(reverse);
        Assert.That(reverse.Transition.DurationSeconds, Is.EqualTo(1).Within(1e-9));
        element.CommitBackgroundColorFrame(element.BuildBackgroundColorFrame(At(0.9), null));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out var middle), Is.True);
        Assert.That(middle.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 51)));
        element.CommitBackgroundColorFrame(element.BuildBackgroundColorFrame(At(1.5), null));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out var end), Is.True);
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
        element.AddClass("equal"); root.AddChild(element); resolver.Update(root);

        var start = element.BuildBackgroundColorUpdate(null, At(0), rendered: true, null);
        element.CommitBackgroundColorUpdate(start);
        Assert.That(start.Presentation!.Value.Value, Is.EqualTo(colour));
        Assert.That(start.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        var middle = element.BuildBackgroundColorFrame(At(0.4), null);
        element.CommitBackgroundColorFrame(middle);
        Assert.That(middle.Presentation!.Value.Value, Is.EqualTo(colour));
        element.SetClasses(["changed"]); resolver.Update(root);
        var changedBaseCandidate = element.BuildBackgroundColorUpdate(colour, At(0.6), rendered: true, null);
        element.CommitBackgroundColorUpdate(changedBaseCandidate);
        Assert.That(changedBaseCandidate.Target, Is.EqualTo(changedBase));
        Assert.That(changedBaseCandidate.Presentation!.Value.Value, Is.EqualTo(colour));
        Assert.That(changedBaseCandidate.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Transition));

        var end = element.BuildBackgroundColorFrame(At(1), null);
        element.CommitBackgroundColorFrame(end);
        Assert.That(end.Presentation!.Value.Value, Is.EqualTo(changedBase));
        Assert.That(end.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.False);

        var settled = element.BuildBackgroundColorUpdate(changedBase, At(1.5), rendered: true, null);
        element.CommitBackgroundColorUpdate(settled);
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
        root.AddChild(element); resolver.Update(root);

        var start = element.BuildBackgroundColorUpdate(null, At(0), rendered: true, null);
        element.CommitBackgroundColorUpdate(start);
        Assert.That(start.Presentation!.Value.Value, Is.EqualTo(keyframeColour));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        element.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)localColour);
        var local = element.BuildBackgroundColorUpdate(keyframeColour, At(0.3), rendered: true, null);
        element.CommitBackgroundColorUpdate(local);
        Assert.That(local.Presentation!.Value.Value, Is.EqualTo(localColour));
        Assert.That(local.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Local));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.False);

        Assert.That(element.LocalStyle.Clear(StyleProperties.BackgroundColor), Is.True);
        var restarted = element.BuildBackgroundColorUpdate(localColour, At(0.4), rendered: true, null);
        element.CommitBackgroundColorUpdate(restarted);
        Assert.That(restarted.Presentation!.Value.Value, Is.EqualTo(keyframeColour));
        Assert.That(restarted.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(restarted.Transition.StartTimestamp, Is.EqualTo(At(0.4)));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        var middle = element.BuildBackgroundColorFrame(At(0.9), null);
        element.CommitBackgroundColorFrame(middle);
        Assert.That(middle.Presentation!.Value.Value, Is.EqualTo(keyframeColour));
        var end = element.BuildBackgroundColorFrame(At(1.5), null);
        element.CommitBackgroundColorFrame(end);
        Assert.That(end.Presentation!.Value.Value, Is.EqualTo(baseColour));
        Assert.That(end.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.False);

        var settled = element.BuildBackgroundColorUpdate(baseColour, At(2.1), rendered: true, null);
        element.CommitBackgroundColorUpdate(settled);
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
        root.AddChild(element);
        var resolver = new StyleResolver();
        resolver.Update(root);

        var start = element.BuildBackgroundColorUpdate(null, At(0), rendered: true, null);
        element.CommitBackgroundColorUpdate(start);
        Assert.That(start.Presentation!.Value.Value, Is.EqualTo(importantColour));
        Assert.That(start.Presentation.Value.Source.Origin, Is.EqualTo(importantOrigin));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        var maskedAdvance = element.BuildBackgroundColorFrame(At(0.4), null);
        element.CommitBackgroundColorFrame(maskedAdvance);
        Assert.That(maskedAdvance.Presentation!.Value.Value, Is.EqualTo(importantColour));
        Assert.That(maskedAdvance.Presentation.Value.Source.Origin, Is.EqualTo(importantOrigin));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        if (inlineImportant)
            Assert.That(element.InlineStyle.Clear(StyleProperties.BackgroundColor), Is.True);
        else
            element.SetClasses([]);
        resolver.Update(root);
        var progressed = element.BuildBackgroundColorUpdate(importantColour, At(0.5), rendered: true, null);
        element.CommitBackgroundColorUpdate(progressed);
        Assert.That(progressed.Presentation!.Value.Value, Is.EqualTo(new RgbaColor(128, 128, 128, 255)));
        Assert.That(progressed.Presentation.Value.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);

        var settled = element.BuildBackgroundColorFrame(At(1.1), null);
        element.CommitBackgroundColorFrame(settled);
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
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BorderRadius, out var effective), Is.True);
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
        root.AddChild(box);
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
        panel.AddChild(box); root.AddChild(panel);
        root.SetStyleSheets([new StyleSheet([WidthRule("section:focus-within", LayoutProperties.Width, 40)])]);
        var resolver = new StyleResolver();

        resolver.Update(root);
        Assert.That(panel.TryGetEffectiveStyle(LayoutProperties.Width, out var initial), Is.True);
        Assert.That(initial.Value, Is.EqualTo(LayoutLength.Auto));
        box.SetInteractionState(focused: true); resolver.Update(root);
        AssertWidth(resolver, panel, 40);
        box.SetInteractionState(focused: false); resolver.Update(root);
        Assert.That(panel.TryGetEffectiveStyle(LayoutProperties.Width, out var final), Is.True);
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
