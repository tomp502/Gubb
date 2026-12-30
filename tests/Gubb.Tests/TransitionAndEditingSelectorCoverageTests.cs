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
    public void CommitDoesNotOverAllocateCandidateStorageForOrdinaryElements()
    {
        const int elementCount = 256;
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.BorderRadius, 8d),
            Rule(".to", StyleProperties.BorderRadius, 16d),
            Rule("div", StyleProperties.Transition,
                new TransitionList(new TransitionEntry(TransitionProperty.BorderRadius, 1, TransitionEasing.Linear)))
        ])]);
        var elements = new UiElement[elementCount];
        for (int index = 0; index < elements.Length; index++)
        {
            elements[index] = new UiElement { Tag = "div" };
            elements[index].AddClass("from");
            root.AddChild(elements[index]);
        }

        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));
        foreach (UiElement element in elements) element.SetClasses(["to"]);
        resolver.Update(root);

        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        transitions.Commit(At(0));
        long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.That(elements[^1].TryGetEffectiveStyle(StyleProperties.BorderRadius, out EffectiveStyle<double> published), Is.True);
        Assert.That(published.Value, Is.EqualTo(8));
        Assert.That(published.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(transitions.HasActiveTransitions, Is.True);

        // 257 participants should fit one candidate-table growth; leave headroom while rejecting cumulative capacity growth.
        Assert.That(allocatedBytes, Is.LessThan(350_000),
            $"Commit allocated {allocatedBytes:N0} bytes for {elementCount} ordinary elements; candidate storage should fit one capacity step.");
    }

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

        RgbaColor authored = new(32, 119, 181, 255);
        root.SetStyleSheets([new StyleSheet([new StyleRule("button",
            new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(authored)))])]);
        coordinator.Update(viewport, layout);
        Assert.That(layoutCalls, Is.EqualTo(2));
        using ControlFrame styled = coordinator.Capture();
        ButtonDrawing styledDrawing = (ButtonDrawing)styled.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, button)).Drawing!;
        Assert.That(styledDrawing.Foreground, Is.EqualTo(authored));
        Assert.That(styled.VisualSerial, Is.GreaterThan(repeated.VisualSerial));

        root.SetStyleSheets([new StyleSheet([new StyleRule("button",
            new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(authored)),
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
    public void FailedLayoutRetryStartsOpacityAndRadiusTransitionsFromCommittedValues()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.Opacity, 0.8),
            Rule(".from", StyleProperties.BorderRadius, 8d),
            Rule(".to", StyleProperties.Opacity, 0.4),
            Rule(".to", StyleProperties.BorderRadius, 16d),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.BorderRadius, 1, TransitionEasing.Linear)))
        ])]);
        var block = new UiElement { Tag = "div" };
        block.AddClass("from");
        block.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        block.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        block.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        root.AddChild(block);
        var view = new RichTextView([new RichTextRun("Initial paragraph")]);
        root.AddChild(view);
        bool failLayout = false;
        TextContentMeasurer measureText = (text, _, size, _, _, _, _, _) =>
            new(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        InlineTextPreparer prepareInline = (runs, family, size, width, alignment, whiteSpace, weight, _) =>
        {
            if (failLayout && runs.Any(run => run.Text == "candidate failure"))
                throw new InvalidOperationException("Candidate layout failed.");
            return new PreparedInlineTextLayout(
                new PreparedTextLayout(size, width, 0, Array.Empty<PreparedTextLine>()),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        };

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: prepareInline, measureText: measureText);
        var viewport = new LogicalBounds(0, 0, 500, 400);
        coordinator.Update(viewport);

        Assert.That(root.TryGetLayoutBounds(block, out LayoutBox previousBounds), Is.True);
        Assert.That(block.TryGetEffectiveStyle(StyleProperties.Opacity, out EffectiveStyle<double> previousOpacity), Is.True);
        Assert.That(previousOpacity.Value, Is.EqualTo(0.8));
        Assert.That(block.TryGetEffectiveStyle(StyleProperties.BorderRadius, out EffectiveStyle<double> previousRadius), Is.True);
        Assert.That(previousRadius.Value, Is.EqualTo(8));

        block.SetClasses(["to"]);
        view.SetRuns([new RichTextRun("candidate failure")]);
        failLayout = true;
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(viewport))!;
        Assert.That(error.Message, Is.EqualTo("Candidate layout failed."));
        Assert.That(root.TryGetLayoutBounds(block, out LayoutBox retainedBounds), Is.True);
        Assert.That(retainedBounds, Is.EqualTo(previousBounds));

        failLayout = false;
        coordinator.Update(viewport);

        Assert.Multiple(() =>
        {
            Assert.That(block.TryGetEffectiveStyle(StyleProperties.Opacity, out EffectiveStyle<double> retryOpacity), Is.True);
            Assert.That(retryOpacity.Value, Is.EqualTo(0.8));
            Assert.That(retryOpacity.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
            Assert.That(block.TryGetEffectiveStyle(StyleProperties.BorderRadius, out EffectiveStyle<double> retryRadius), Is.True);
            Assert.That(retryRadius.Value, Is.EqualTo(8));
            Assert.That(retryRadius.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
            Assert.That(root.TryGetLayoutBounds(block, out LayoutBox retriedBounds), Is.True);
            Assert.That(retriedBounds, Is.EqualTo(previousBounds));
        });
    }

    [Test]
    public void BorderRadiusTransitionSamplesMidpointThenRestoresAuthorSourceAtEnd()
    {
        var (root, element, resolver) = RadiusFixture();
        element.AddClass("from");
        root.AddChild(element); resolver.Update(root);
        CommitRadiusUpdate(element, 0, At(0));
        element.SetClasses(["to"]); resolver.Update(root);

        CommitRadiusUpdate(element, 0, At(0));
        AssertRadius(element, 0, StyleOrigin.Transition);
        CommitRadiusFrame(element, At(0.5));
        AssertRadius(element, 5, StyleOrigin.Transition);
        CustomControlStyleSnapshot midpoint = element.CaptureExtensionStyles();
        Assert.That(midpoint.HasUniformBorderRadius, Is.True);
        Assert.That(midpoint.BorderRadius, Is.EqualTo(5d));

        CommitRadiusFrame(element, At(1));
        AssertRadius(element, 10, StyleOrigin.Author);
        Assert.That(element.HasActiveBorderRadiusTransition, Is.False);
    }

    [Test]
    public void CornerRadiusTransitionsSampleEachTargetIndependently()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("from");
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.BorderTopLeftRadius, 0d),
            Rule(".from", StyleProperties.BorderTopRightRadius, 0d),
            Rule(".from", StyleProperties.BorderBottomRightRadius, 3d),
            Rule(".from", StyleProperties.BorderBottomLeftRadius, 4d),
            Rule(".to", StyleProperties.BorderTopLeftRadius, 10d),
            Rule(".to", StyleProperties.BorderTopRightRadius, 20d),
            Rule(".to", StyleProperties.BorderBottomRightRadius, 3d),
            Rule(".to", StyleProperties.BorderBottomLeftRadius, 4d),
            new StyleRule("div", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                StyleValue<TransitionList>.From(new TransitionList(new TransitionEntry(TransitionProperty.BorderRadius, 1, TransitionEasing.Linear)))))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        element.SetClasses(["to"]);
        resolver.Update(root);
        transitions.Commit(At(0));

        transitions.Advance(At(0.5));

        AssertRadii(element, 5, 10, 3, 4);
        Assert.That(element.HasActiveBorderRadiusTransition, Is.True);
    }

    [Test]
    public void BorderRadiusReversalShortensDurationAndReturnsToOriginalTarget()
    {
        var (root, element, resolver) = RadiusFixture();
        element.AddClass("from"); root.AddChild(element); resolver.Update(root);
        CommitRadiusUpdate(element, 0, At(0));
        element.SetClasses(["to"]); resolver.Update(root);
        CommitRadiusUpdate(element, 0, At(0));
        CommitRadiusFrame(element, At(0.4));
        AssertRadius(element, 4, StyleOrigin.Transition);

        element.SetClasses(["from"]); resolver.Update(root);
        var reverse = BuildRadiusCandidate(element, StyleProperties.BorderTopLeftRadius, 4, At(0.4));
        CommitRadiusUpdate(element, 4, At(0.4));
        Assert.That(reverse.Transition?.DurationSeconds, Is.EqualTo(0.4).Within(1e-9));
        CommitRadiusFrame(element, At(0.6));
        AssertRadius(element, 2, StyleOrigin.Transition);
        CommitRadiusFrame(element, At(0.8));
        AssertRadius(element, 0, StyleOrigin.Author);
        Assert.That(element.HasActiveBorderRadiusTransition, Is.False);
    }

    [Test]
    public void BorderRadiusMidFlightRetargetStartsFromPresentedValue()
    {
        var (root, element, resolver) = RadiusFixture();
        element.AddClass("from"); root.AddChild(element); resolver.Update(root);
        CommitRadiusUpdate(element, 0, At(0));
        element.SetClasses(["to"]); resolver.Update(root);
        CommitRadiusUpdate(element, 0, At(0));
        CommitRadiusFrame(element, At(0.3));
        AssertRadius(element, 3, StyleOrigin.Transition);

        element.SetClasses(["third"]); resolver.Update(root);
        var retarget = BuildRadiusCandidate(element, StyleProperties.BorderTopLeftRadius, 3, At(0.3));
        CommitRadiusUpdate(element, 3, At(0.3));
        Assert.That(retarget.Presentation!.Value.Value, Is.EqualTo(3).Within(1e-9));
        CommitRadiusFrame(element, At(0.8));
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
            new StyleRule("div", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                StyleValue<TransitionList>.From(TransitionList.None)))
        ])]);
        var resolver = new StyleResolver();
        element.AddClass("from"); resolver.Update(root);
        CommitRadiusUpdate(element, 0, At(0));
        element.SetClasses(["to"]); resolver.Update(root);
        var candidate = BuildRadiusCandidate(element, StyleProperties.BorderTopLeftRadius, 0, At(0.5));
        CommitRadiusUpdate(element, 0, At(0.5));

        AssertRadius(element, 12, StyleOrigin.Author);
        Assert.That(element.HasActiveBorderRadiusTransition, Is.False);
    }

    [Test]
    public void CornerRadiusCascadeKeepsInlineAndLocalOverridesIndependent()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("shape");
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".shape", StyleProperties.BorderTopLeftRadius, 1d),
            Rule(".shape", StyleProperties.BorderTopRightRadius, 2d),
            Rule(".shape", StyleProperties.BorderBottomRightRadius, 3d),
            Rule(".shape", StyleProperties.BorderBottomLeftRadius, 4d)
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        AssertRadii(element, 1, 2, 3, 4);

        element.LocalStyle.Set(StyleProperties.BorderTopRightRadius, 9d);
        resolver.Update(root);
        AssertRadii(element, 1, 9, 3, 4);
        Assert.That(element.LocalStyle.Clear(StyleProperties.BorderTopRightRadius), Is.True);
        resolver.Update(root);
        AssertRadii(element, 1, 2, 3, 4);

        element.LocalStyle.Set(StyleProperties.BorderRadius, 8d);
        resolver.Update(root);
        AssertRadii(element, 8, 8, 8, 8);
        element.LocalStyle.Set(StyleProperties.BorderBottomLeftRadius, 6d);
        resolver.Update(root);
        AssertRadii(element, 8, 8, 8, 6);
        Assert.That(element.LocalStyle.TryGet(StyleProperties.BorderRadius, out _), Is.False);
        Assert.That(element.LocalStyle.Clear(StyleProperties.BorderRadius), Is.True);
        resolver.Update(root);
        AssertRadii(element, 1, 2, 3, 4);

        element.InlineStyle.Set(StyleProperties.BorderTopLeftRadius, StyleValue<double>.From(12));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            element.InlineStyle.Set(StyleProperties.BorderRadius, StyleValue<double>.From(-1)));
        StyleDeclaration<double> retainedTopLeft = element.InlineStyle.Declarations.OfType<StyleDeclaration<double>>()
            .Single(declaration => ReferenceEquals(declaration.Property, StyleProperties.BorderTopLeftRadius));
        Assert.That(retainedTopLeft.Value.Value, Is.EqualTo(12));

        element.InlineStyle.Set(StyleProperties.BorderRadius, StyleValue<double>.From(5));
        resolver.Update(root);
        AssertRadii(element, 5, 5, 5, 5);
        Assert.That(element.InlineStyle.Clear(StyleProperties.BorderTopRightRadius), Is.True);
        resolver.Update(root);
        AssertRadii(element, 5, 2, 5, 5);
        Assert.That(element.InlineStyle.Clear(StyleProperties.BorderRadius), Is.True);
        resolver.Update(root);
        AssertRadii(element, 1, 2, 3, 4);
    }

    [Test]
    public void UniformRadiusReadUsesTopLeftSourceAndMixedReadExplainsCorners()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule("div", StyleProperties.BorderTopLeftRadius, 4d),
            Rule("div", StyleProperties.BorderTopRightRadius, 4d),
            Rule("div", StyleProperties.BorderBottomRightRadius, 4d),
            Rule("div", StyleProperties.BorderBottomLeftRadius, 4d)
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);

        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BorderRadius, out EffectiveStyle<double> uniform), Is.True);
        Assert.That(uniform.Value, Is.EqualTo(4));
        Assert.That(uniform.Source.DeclarationOrder, Is.EqualTo(0), "The uniform scalar read reports the top-left source.");

        element.LocalStyle.Set(StyleProperties.BorderBottomLeftRadius, 7d);
        resolver.Update(root);
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BorderRadius, out _), Is.False);
        Assert.Throws<InvalidOperationException>(() => resolver.GetEffective(element, StyleProperties.BorderRadius));
    }

    [Test]
    public void CornerRadiusInheritUsesEachParentsEffectiveCorner()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var parent = new UiElement { Tag = "div" };
        parent.AddClass("parent");
        var child = new UiElement { Tag = "div" };
        child.AddClass("child");
        parent.AddChild(child);
        root.AddChild(parent);
        root.SetStyleSheets([new StyleSheet([
            Rule(".parent", StyleProperties.BorderTopLeftRadius, 2d),
            Rule(".parent", StyleProperties.BorderTopRightRadius, 3d),
            Rule(".parent", StyleProperties.BorderBottomRightRadius, 4d),
            Rule(".parent", StyleProperties.BorderBottomLeftRadius, 5d),
            new StyleRule(".child",
                new StyleDeclaration<double>(StyleProperties.BorderTopLeftRadius, StyleValue<double>.Inherit),
                new StyleDeclaration<double>(StyleProperties.BorderBottomRightRadius, StyleValue<double>.Inherit))
        ])]);
        new StyleResolver().Update(root);

        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out EffectiveStyle<double> topLeft), Is.True);
        Assert.That(topLeft.Value, Is.EqualTo(2));
        Assert.That(topLeft.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderBottomRightRadius, out EffectiveStyle<double> bottomRight), Is.True);
        Assert.That(bottomRight.Value, Is.EqualTo(4));
        Assert.That(bottomRight.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderTopRightRadius, out EffectiveStyle<double> topRight), Is.True);
        Assert.That(topRight.Value, Is.EqualTo(0), "The other corners keep their non-inherited initial values.");
    }

    [Test]
    public void InheritedRadiusAndBackgroundUseTheParentTransitionSample()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var parent = new UiElement { Tag = "div" };
        parent.AddClass("parent");
        parent.AddClass("from");
        var child = new UiElement { Tag = "div" };
        child.AddClass("child");
        parent.AddChild(child);
        root.AddChild(parent);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.BorderRadius, 0d),
            Rule(".from", StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(0, 0, 255, 255)),
            Rule(".to", StyleProperties.BorderRadius, 20d),
            Rule(".to", StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(255, 0, 0, 255)),
            Rule(".parent", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.BorderRadius, 1, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.BackgroundColor, 1, TransitionEasing.Linear))),
            new StyleRule(".child",
                new StyleDeclaration<double>(StyleProperties.BorderTopLeftRadius, StyleValue<double>.Inherit),
                new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor, StyleValue<RgbaColor?>.Inherit))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        parent.SetClasses(["parent", "to"]);
        resolver.Update(root);
        transitions.Commit(At(0));

        Assert.That(parent.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out var immediateParentRadius), Is.True);
        Assert.That(immediateParentRadius.Value, Is.EqualTo(0));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out var immediateChildRadius), Is.True);
        Assert.That(immediateChildRadius.Value, Is.EqualTo(immediateParentRadius.Value));
        Assert.That(parent.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out var immediateParentBackground), Is.True);
        Assert.That(immediateParentBackground.Value, Is.EqualTo(new RgbaColor(0, 0, 255, 255)));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out var immediateChildBackground), Is.True);
        Assert.That(immediateChildBackground.Value, Is.EqualTo(immediateParentBackground.Value));

        transitions.Advance(At(0.5));

        Assert.That(parent.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out var parentRadius), Is.True);
        Assert.That(parentRadius.Value, Is.EqualTo(10).Within(1e-9));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out var childRadius), Is.True);
        Assert.That(childRadius.Value, Is.EqualTo(parentRadius.Value).Within(1e-9));
        Assert.That(childRadius.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(parent.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out var parentBackground), Is.True);
        Assert.That(parentBackground.Value, Is.EqualTo(new RgbaColor(128, 0, 128, 255)));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out var childBackground), Is.True);
        Assert.That(childBackground.Value, Is.EqualTo(parentBackground.Value));
        Assert.That(childBackground.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
    }

    [Test]
    public void InheritedTransitionSamplesSurviveAnUnrelatedFullRestyle()
    {
        using var root = new UiRoot();
        var (parent, child, sibling, resolver, transitions) = CreateInheritedPresentationFixture(root, childDuration: null);
        TransformList targetTransform = TransformList.ParseCss("translateX(20px)");
        BoxShadow targetShadow = new(10, 0, 0, 0, new RgbaColor(0, 0, 0, 255));
        resolver.Update(root);
        transitions.Commit(At(0));

        parent.SetClasses(["parent", "to"]);
        resolver.Update(root);
        transitions.Commit(At(0));
        transitions.Advance(At(0.5));

        sibling.SetClasses(["sibling", "changed"]);
        resolver.Update(root);

        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Opacity, out var middleOpacity), Is.True);
        Assert.That(middleOpacity.Value, Is.EqualTo(0.75).Within(1e-9));
        Assert.That(middleOpacity.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Transform, out var middleTransform), Is.True);
        Assert.That(middleTransform.Value.Resolve(100, 40).TranslateX, Is.EqualTo(10).Within(1e-9));
        Assert.That(middleTransform.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var middleBorder), Is.True);
        Assert.That(middleBorder.Value, Is.EqualTo(new RgbaColor(128, 0, 128, 255)));
        Assert.That(middleBorder.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var middleShadow), Is.True);
        Assert.That(middleShadow.Value![0].OffsetX, Is.EqualTo(5).Within(1e-9));
        Assert.That(middleShadow.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));

        transitions.Commit(At(0.5));
        transitions.Advance(At(1));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Opacity, out var endOpacity), Is.True);
        Assert.That(endOpacity.Value, Is.EqualTo(0.5));
        Assert.That(endOpacity.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Transform, out var endTransform), Is.True);
        Assert.That(endTransform.Value, Is.EqualTo(targetTransform));
        Assert.That(endTransform.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var endBorder), Is.True);
        Assert.That(endBorder.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 255)));
        Assert.That(endBorder.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var endShadow), Is.True);
        Assert.That(endShadow.Value, Is.EqualTo(new BoxShadowList(targetShadow)));
        Assert.That(endShadow.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));

        resolver.Update(root);
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Opacity, out var updatedOpacity), Is.True);
        Assert.That(updatedOpacity.Value, Is.EqualTo(0.5));
        Assert.That(updatedOpacity.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
    }

    [TestCase(1d)]
    [TestCase(0.25d)]
    public void InheritedChildTransitionKeepsItsTimingAndTemporarilyOverridesParentSample(double childDuration)
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var parent = new UiElement { Tag = "div" };
        parent.AddClass("from");
        var child = new UiElement { Tag = "div" };
        child.AddClass("child");
        parent.AddChild(child);
        var sibling = new UiElement { Tag = "div" };
        sibling.AddClass("sibling");
        root.AddChild(parent);
        root.AddChild(sibling);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.Opacity, 1d),
            Rule(".to", StyleProperties.Opacity, 0.5d),
            Rule(".parent", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear))),
            new StyleRule(".child",
                new StyleDeclaration<double>(StyleProperties.Opacity, StyleValue<double>.Inherit),
                new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                    StyleValue<TransitionList>.From(new TransitionList(
                        new TransitionEntry(TransitionProperty.Opacity, childDuration, TransitionEasing.Linear))))),
            Rule(".sibling.changed", StyleProperties.Color, new RgbaColor(20, 30, 40, 255))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        parent.SetClasses(["parent", "to"]);
        resolver.Update(root);
        transitions.Commit(At(0));
        transitions.Advance(At(0.125));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Opacity, out var early), Is.True);
        Assert.That(early.Value, Is.EqualTo(childDuration == 1 ? 0.9375 : 0.75).Within(1e-9));
        Assert.That(early.Source.Origin, Is.EqualTo(StyleOrigin.Transition));

        transitions.Advance(At(0.5));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Opacity, out var midpoint), Is.True);
        Assert.That(midpoint.Value, Is.EqualTo(0.75).Within(1e-9));
        Assert.That(midpoint.Source.Origin,
            Is.EqualTo(childDuration == 1 ? StyleOrigin.Transition : StyleOrigin.Inherited));

        sibling.SetClasses(["sibling", "changed"]);
        resolver.Update(root);
        transitions.Commit(At(0.5));
        transitions.Advance(At(0.75));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Opacity, out var later), Is.True);
        Assert.That(later.Value, Is.EqualTo(0.625).Within(1e-9));
        Assert.That(later.Source.Origin,
            Is.EqualTo(childDuration == 1 ? StyleOrigin.Transition : StyleOrigin.Inherited));
        transitions.Advance(At(1));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Opacity, out var end), Is.True);
        Assert.That(end.Value, Is.EqualTo(0.5));
        Assert.That(end.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void InheritedChildTransitionReversalStartsFromParentSampleAfterChildExpires(bool advanceAfterChildExpired)
    {
        using var root = new UiRoot();
        var (parent, child, _, resolver, transitions) = CreateInheritedPresentationFixture(root, childDuration: 0.25);
        resolver.Update(root);
        transitions.Commit(At(0));

        parent.SetClasses(["parent", "to"]);
        resolver.Update(root);
        transitions.Commit(At(0));
        transitions.Advance(At(advanceAfterChildExpired ? 0.4 : 0.125));

        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Opacity, out var beforeReverseOpacity), Is.True);
        Assert.That(beforeReverseOpacity.Value,
            Is.EqualTo(advanceAfterChildExpired ? 0.8 : 0.75).Within(1e-9));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Transform, out var beforeReverseTransform), Is.True);
        Assert.That(beforeReverseTransform.Value.Resolve(100, 40).TranslateX,
            Is.EqualTo(advanceAfterChildExpired ? 8 : 10).Within(1e-9));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var beforeReverseShadow), Is.True);
        Assert.That(beforeReverseShadow.Value![0].OffsetX,
            Is.EqualTo(advanceAfterChildExpired ? 4 : 5).Within(1e-9));

        parent.SetClasses(["parent", "from"]);
        resolver.Update(root);
        transitions.Commit(At(0.5));

        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Opacity, out var reverseOpacity), Is.True);
        Assert.That(reverseOpacity.Value, Is.EqualTo(0.75).Within(1e-9));
        Assert.That(reverseOpacity.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Transform, out var reverseTransform), Is.True);
        Assert.That(reverseTransform.Value.Resolve(100, 40).TranslateX, Is.EqualTo(10).Within(1e-9));
        Assert.That(reverseTransform.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var reverseBorder), Is.True);
        Assert.That(reverseBorder.Value, Is.EqualTo(new RgbaColor(128, 0, 128, 255)));
        Assert.That(reverseBorder.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var reverseShadow), Is.True);
        Assert.That(reverseShadow.Value![0].OffsetX, Is.EqualTo(5).Within(1e-9));
        Assert.That(reverseShadow.Source.Origin, Is.EqualTo(StyleOrigin.Transition));

        transitions.Advance(At(0.625));

        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Opacity, out var continuedOpacity), Is.True);
        Assert.That(continuedOpacity.Value, Is.EqualTo(0.875).Within(1e-9));
        Assert.That(continuedOpacity.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.Transform, out var continuedTransform), Is.True);
        Assert.That(continuedTransform.Value.Resolve(100, 40).TranslateX, Is.EqualTo(5).Within(1e-9));
        Assert.That(continuedTransform.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var continuedBorder), Is.True);
        Assert.That(continuedBorder.Value, Is.EqualTo(new RgbaColor(64, 0, 192, 255)));
        Assert.That(continuedBorder.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var continuedShadow), Is.True);
        Assert.That(continuedShadow.Value![0].OffsetX, Is.EqualTo(2.5).Within(1e-9));
        Assert.That(continuedShadow.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
    }

    [Test]
    public void ManualLayoutLocalParentChangesStartChildTransitionsFromPriorPresentation()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var parent = new UiElement { Tag = "div" };
        parent.AddClass("parent");
        var child = new UiElement { Tag = "div" };
        child.AddClass("child");
        parent.AddChild(child);
        root.AddChild(parent);
        var childTransition = new TransitionList(
            new TransitionEntry(TransitionProperty.BorderRadius, 1, TransitionEasing.Linear),
            new TransitionEntry(TransitionProperty.BackgroundColor, 1, TransitionEasing.Linear));
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".child",
                new StyleDeclaration<double>(StyleProperties.BorderTopLeftRadius, StyleValue<double>.Inherit),
                new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor, StyleValue<RgbaColor?>.Inherit),
                new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                    StyleValue<TransitionList>.From(childTransition)))])]);

        int layoutCalls = 0;
        Func<LogicalBounds, IReadOnlyList<ControlPlacement>> layout = _ =>
        {
            bool changeParentStyles = ++layoutCalls > 1;
            parent.LocalStyle.Set(StyleProperties.BorderTopLeftRadius, changeParentStyles ? 16d : 8d);
            parent.LocalStyle.Set(StyleProperties.BackgroundColor,
                (RgbaColor?)(changeParentStyles ? new RgbaColor(255, 0, 0, 255) : new RgbaColor(0, 0, 255, 255)));
            return [];
        };

        using var coordinator = new ControlCoordinator(root, layout, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 100, 100), layout);

        Assert.That(parent.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out EffectiveStyle<double> initialParentRadius), Is.True);
        Assert.That(initialParentRadius.Value, Is.EqualTo(8));
        Assert.That(parent.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> initialParentBackground), Is.True);
        Assert.That(initialParentBackground.Value, Is.EqualTo(new RgbaColor(0, 0, 255, 255)));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out EffectiveStyle<double> initialChildRadius), Is.True);
        Assert.That(initialChildRadius.Value, Is.EqualTo(8));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> initialChildBackground), Is.True);
        Assert.That(initialChildBackground.Value, Is.EqualTo(new RgbaColor(0, 0, 255, 255)));

        coordinator.Update(new LogicalBounds(0, 0, 120, 100), layout);

        Assert.That(parent.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out EffectiveStyle<double> parentRadius), Is.True);
        Assert.That(parentRadius.Value, Is.EqualTo(16));
        Assert.That(parentRadius.Source.Origin, Is.EqualTo(StyleOrigin.Local));
        Assert.That(parent.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> parentBackground), Is.True);
        Assert.That(parentBackground.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 255)));
        Assert.That(parentBackground.Source.Origin, Is.EqualTo(StyleOrigin.Local));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out EffectiveStyle<double> childRadius), Is.True);
        Assert.That(childRadius.Value, Is.EqualTo(8));
        Assert.That(childRadius.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> childBackground), Is.True);
        Assert.That(childBackground.Value, Is.EqualTo(new RgbaColor(0, 0, 255, 255)));
        Assert.That(childBackground.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
    }

    [Test]
    public void PreUpdateLocalParentChangesStartChildTransitionsFromPriorPresentation()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var parent = new UiElement { Tag = "div" };
        var child = new UiElement { Tag = "div" };
        parent.AddChild(child);
        root.AddChild(parent);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".child",
                new StyleDeclaration<double>(StyleProperties.BorderTopLeftRadius, StyleValue<double>.Inherit),
                new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor, StyleValue<RgbaColor?>.Inherit),
                new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                    StyleValue<TransitionList>.From(new TransitionList(
                        new TransitionEntry(TransitionProperty.BorderRadius, 1, TransitionEasing.Linear),
                        new TransitionEntry(TransitionProperty.BackgroundColor, 1, TransitionEasing.Linear)))))
        ])]);
        child.AddClass("child");
        parent.LocalStyle.Set(StyleProperties.BorderTopLeftRadius, 8d);
        parent.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(0, 0, 255, 255));
        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 100, 100);
        coordinator.Update(viewport);

        parent.LocalStyle.Set(StyleProperties.BorderTopLeftRadius, 16d);
        parent.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(255, 0, 0, 255));
        Assert.That(parent.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out var immediateParentRadius), Is.True);
        Assert.That(immediateParentRadius.Value, Is.EqualTo(16));
        Assert.That(parent.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out var immediateParentBackground), Is.True);
        Assert.That(immediateParentBackground.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 255)));

        coordinator.Update(viewport);

        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out var childRadius), Is.True);
        Assert.That(childRadius.Value, Is.EqualTo(8));
        Assert.That(childRadius.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out var childBackground), Is.True);
        Assert.That(childBackground.Value, Is.EqualTo(new RgbaColor(0, 0, 255, 255)));
        Assert.That(childBackground.Source.Origin, Is.EqualTo(StyleOrigin.Transition));

        coordinator.AdvanceTransitions(checked(Stopwatch.GetTimestamp() + 2 * Stopwatch.Frequency));

        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out childRadius), Is.True);
        Assert.That(childRadius.Value, Is.EqualTo(16));
        Assert.That(childRadius.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out childBackground), Is.True);
        Assert.That(childBackground.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 255)));
        Assert.That(childBackground.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(coordinator.HasActiveTransitions, Is.False);
    }

    [Test]
    public void InheritedRadiusRetargetUsesCurrentParentSampleWithoutAdvance()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var parent = new UiElement { Tag = "div" };
        parent.AddClass("parent");
        parent.AddClass("from");
        var child = new UiElement { Tag = "div" };
        child.AddClass("child");
        parent.AddChild(child);
        root.AddChild(parent);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.BorderRadius, 0d),
            Rule(".to", StyleProperties.BorderRadius, 100d),
            Rule(".again", StyleProperties.BorderRadius, 200d),
            Rule(".parent", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.BorderRadius, 2, TransitionEasing.Linear))),
            Rule(".child", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.BorderRadius, 1, TransitionEasing.Linear))),
            new StyleRule(".child", new StyleDeclaration<double>(StyleProperties.BorderTopLeftRadius, StyleValue<double>.Inherit))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        parent.SetClasses(["parent", "to"]);
        resolver.Update(root);
        transitions.Commit(At(0));

        parent.SetClasses(["parent", "again"]);
        resolver.Update(root);
        transitions.Commit(At(1.2));

        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out EffectiveStyle<double> topLeft), Is.True);
        Assert.That(topLeft.Value, Is.EqualTo(60).Within(1e-6));
        Assert.That(topLeft.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderTopRightRadius, out EffectiveStyle<double> topRight), Is.True);
        Assert.That(topRight.Value, Is.EqualTo(0));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderBottomRightRadius, out EffectiveStyle<double> bottomRight), Is.True);
        Assert.That(bottomRight.Value, Is.EqualTo(0));
        Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderBottomLeftRadius, out EffectiveStyle<double> bottomLeft), Is.True);
        Assert.That(bottomLeft.Value, Is.EqualTo(0));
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
    public void TransitionListSamplesRadiusAndBackgroundIndependentlyAndUsesLastMatchingEntry()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("from");
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.BorderRadius, 0d),
            Rule(".to", StyleProperties.BorderRadius, 10d),
            Rule(".from", StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(0, 0, 255, 0)),
            Rule(".to", StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(255, 0, 0, 255)),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.BorderRadius, 3, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.BackgroundColor, 2, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.BorderRadius, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        CommitRadiusUpdate(element, 0, At(0));
        element.CommitBackgroundColorUpdate(element.BuildBackgroundColorUpdate(null, At(0), true, null));

        element.SetClasses(["to"]);
        resolver.Update(root);
        CommitRadiusUpdate(element, 0, At(0));
        element.CommitBackgroundColorUpdate(element.BuildBackgroundColorUpdate(new RgbaColor(0, 0, 255, 0), At(0), true, null));
        CommitRadiusFrame(element, At(0.5));
        var background = element.BuildBackgroundColorFrame(At(0.5), null);
        element.CommitBackgroundColorFrame(background);

        AssertRadius(element, 5, StyleOrigin.Transition);
        Assert.That(background.Presentation!.Value.Value, Is.EqualTo(new RgbaColor(255, 0, 0, 64)));
        Assert.That(element.HasActiveBorderRadiusTransition, Is.True);
        Assert.That(element.HasActiveBackgroundColorTransition, Is.True);
    }

    [Test]
    public void BorderColourTransitionKeepsItsClockOnUnrelatedCommitAndReversesToCurrentColour()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("from");
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.Color, new RgbaColor(0, 0, 255, 255)),
            Rule(".to", StyleProperties.Color, new RgbaColor(255, 0, 0, 255)),
            Rule(".to", LayoutProperties.BorderTopColor, (RgbaColor?)new RgbaColor(255, 0, 0, 255)),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.BorderColor, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));
        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var initial), Is.True);
        Assert.That(initial.Value, Is.Null);

        element.SetClasses(["to"]);
        resolver.Update(root);
        transitions.Commit(At(0));
        transitions.Advance(At(0.4));
        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var middle), Is.True);
        Assert.That(middle.Value, Is.EqualTo(new RgbaColor(102, 0, 153, 255)));
        Assert.That(middle.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        element.AddClass("unrelated");
        resolver.Update(root);
        transitions.Commit(At(0.5));

        transitions.Advance(At(0.6));
        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var continued), Is.True);
        Assert.That(continued.Value, Is.EqualTo(new RgbaColor(153, 0, 102, 255)));

        element.SetClasses(["from"]);
        resolver.Update(root);
        transitions.Commit(At(0.6));

        transitions.Advance(At(0.8));
        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var reversed), Is.True);
        Assert.That(reversed.Value, Is.EqualTo(new RgbaColor(102, 0, 153, 255)));
    }

    [Test]
    public void OpacityTransitionsFromItsPriorValueAndDoesNotFadeOnFirstStyleCommit()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("from");
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".to", StyleProperties.Opacity, 0.5),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out var initial), Is.True);
        Assert.That(initial.Value, Is.EqualTo(1));
        Assert.That(initial.Source.Origin, Is.EqualTo(StyleOrigin.Initial));

        element.SetClasses(["to"]);
        resolver.Update(root);
        transitions.Commit(At(0));

        transitions.Advance(At(0.5));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out var middle), Is.True);
        Assert.That(middle.Value, Is.EqualTo(0.75).Within(1e-9));
        Assert.That(middle.Source.Origin, Is.EqualTo(StyleOrigin.Transition));

        transitions.Advance(At(1));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out var end), Is.True);
        Assert.That(end.Value, Is.EqualTo(0.5));
        Assert.That(end.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(element.HasActiveOpacityTransition, Is.False);

        element.SetClasses(["from"]);
        resolver.Update(root);
        transitions.Commit(At(1));
        transitions.Advance(At(2));

        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out var restoredDefault), Is.True);
        Assert.That(restoredDefault.Value, Is.EqualTo(1));
        Assert.That(restoredDefault.Source.Origin, Is.EqualTo(StyleOrigin.Initial));

        element.SetClasses(["to"]);
        resolver.Update(root);
        transitions.Commit(At(2));

        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out var restarted), Is.True);
        Assert.That(restarted.Value, Is.EqualTo(1));
        Assert.That(restarted.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(element.HasActiveOpacityTransition, Is.True);
    }

    [Test]
    public void BoxShadowFadesFromNoneAndInsetChangesStayDiscrete()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("from");
        root.AddChild(element);
        BoxShadow shadow = new(8, 4, 12, 2, new RgbaColor(200, 40, 20, 255));
        BoxShadow insetShadow = new(8, 4, 12, 2, new RgbaColor(200, 40, 20, 255), inset: true);
        root.SetStyleSheets([new StyleSheet([
            Rule(".to", StyleProperties.BoxShadow, (BoxShadowList?)new BoxShadowList(shadow)),
            Rule(".inset", StyleProperties.BoxShadow, (BoxShadowList?)new BoxShadowList(insetShadow)),
            Rule(".none", StyleProperties.BoxShadow, (BoxShadowList?)null),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.BoxShadow, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var initial), Is.True);
        Assert.That(initial.Value, Is.Null);

        element.SetClasses(["to"]);
        resolver.Update(root);
        transitions.Commit(At(0));

        transitions.Advance(At(0.5));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var middle), Is.True);
        Assert.That(middle.Value, Is.Not.Null);
        Assert.That(middle.Value![0].OffsetX, Is.EqualTo(4).Within(1e-9));
        Assert.That(middle.Value[0].Blur, Is.EqualTo(6).Within(1e-9));
        Assert.That(middle.Source.Origin, Is.EqualTo(StyleOrigin.Transition));

        element.SetClasses(["inset"]);
        resolver.Update(root);
        transitions.Commit(At(0.6));

        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var discrete), Is.True);
        Assert.That(discrete.Value, Is.EqualTo(new BoxShadowList(insetShadow)));
        Assert.That(discrete.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(element.HasActiveBoxShadowTransition, Is.False);

        element.SetClasses(["none"]);
        resolver.Update(root);
        transitions.Commit(At(0.7));

        transitions.Advance(At(0.9));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var insetFade), Is.True);
        Assert.That(insetFade.Value, Is.Not.Null);
        Assert.That(insetFade.Value![0].Inset, Is.True);
        Assert.That(insetFade.Value[0].OffsetX, Is.EqualTo(6.4).Within(1e-9));
        Assert.That(insetFade.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
    }

    [Test]
    public void BoxShadowListTransitionsPairByIndexPadMissingLayersAndReverseByValue()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("from");
        root.AddChild(element);
        var original = new BoxShadow(10, 0, 0, 0, new RgbaColor(0, 0, 0, 255));
        var firstTarget = new BoxShadow(20, 0, 0, 0, new RgbaColor(0, 0, 0, 255));
        var added = new BoxShadow(0, 8, 0, 0, new RgbaColor(20, 40, 60, 200));
        var from = new BoxShadowList(original);
        var oneLayerTarget = new BoxShadowList(firstTarget);
        var to = new BoxShadowList([firstTarget, added]);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.BoxShadow, from),
            Rule(".one-layer", StyleProperties.BoxShadow, oneLayerTarget),
            Rule(".to", StyleProperties.BoxShadow, to),
            Rule(".reverse", StyleProperties.BoxShadow,
                new BoxShadowList(new BoxShadow(12.5, 0, 0, 0, new RgbaColor(0, 0, 0, 255)))),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.BoxShadow, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        element.SetClasses(["one-layer"]);
        resolver.Update(root);
        transitions.Commit(At(0));
        transitions.Advance(At(0.25));

        element.SetClasses(["to"]);
        resolver.Update(root);
        transitions.Commit(At(0.25));
        transitions.Advance(At(0.5));

        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var middle), Is.True);
        Assert.That(middle.Value, Is.Not.Null);
        Assert.That(middle.Value!.Count, Is.EqualTo(2));
        Assert.That(middle.Value[0].OffsetX, Is.EqualTo(14.375).Within(1e-9));
        Assert.That(middle.Value[1].OffsetY, Is.EqualTo(2).Within(1e-9));
        Assert.That(middle.Value[1].Colour.A, Is.EqualTo(50));

        element.SetClasses(["reverse"]);
        resolver.Update(root);
        transitions.Commit(At(0.6));
        transitions.Advance(At(1.0));

        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var reversed), Is.True);
        Assert.That(reversed.Value, Is.EqualTo(new BoxShadowList(new BoxShadow(12.5, 0, 0, 0,
            new RgbaColor(0, 0, 0, 255)))));
        Assert.That(element.HasActiveBoxShadowTransition, Is.False);
    }

    [Test]
    public void BorderColourShadowAndOpacityAdvanceIndependentlyOnTheSameRootClock()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("from");
        root.AddChild(element);
        BoxShadow shadow = new(10, 6, 8, 2, new RgbaColor(200, 40, 20, 255));
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.Color, new RgbaColor(0, 0, 255, 255)),
            Rule(".from", StyleProperties.Opacity, 0.2),
            Rule(".from", StyleProperties.BoxShadow, (BoxShadowList?)null),
            Rule(".to", StyleProperties.Color, new RgbaColor(255, 0, 0, 255)),
            Rule(".to", LayoutProperties.BorderTopColor, (RgbaColor?)new RgbaColor(255, 0, 0, 255)),
            Rule(".to", StyleProperties.Opacity, 0.8),
            Rule(".to", StyleProperties.BoxShadow, (BoxShadowList?)new BoxShadowList(shadow)),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.BorderColor, 1, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.BoxShadow, 1, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        element.SetClasses(["to"]);
        resolver.Update(root);
        transitions.Commit(At(0));

        transitions.Advance(At(0.5));

        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var border), Is.True);
        Assert.That(border.Value, Is.EqualTo(new RgbaColor(128, 0, 128, 255)));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BoxShadow, out var boxShadow), Is.True);
        Assert.That(boxShadow.Value![0].OffsetX, Is.EqualTo(5).Within(1e-9));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out var opacity), Is.True);
        Assert.That(opacity.Value, Is.EqualTo(0.5).Within(1e-9));
        Assert.That(element.HasActiveBorderColorTransition, Is.True);
        Assert.That(element.HasActiveBoxShadowTransition, Is.True);
        Assert.That(element.HasActiveOpacityTransition, Is.True);
        root.SetStyleSheets([new StyleSheet([
            Rule(".to", StyleProperties.Color, new RgbaColor(255, 0, 0, 255)),
            Rule(".to", LayoutProperties.BorderTopColor, (RgbaColor?)new RgbaColor(255, 0, 0, 255)),
            Rule(".to", StyleProperties.Opacity, 0.8),
            Rule(".to", StyleProperties.BoxShadow, (BoxShadowList?)new BoxShadowList(shadow))
        ])]);
        resolver.Update(root);
        transitions.Commit(At(0.6));
        Assert.That(element.HasActiveBorderColorTransition, Is.False);
        Assert.That(element.HasActiveBoxShadowTransition, Is.False);
        Assert.That(element.HasActiveOpacityTransition, Is.False);
    }

    [Test]
    public void RootStopsRequestingFramesWhenEachStyleTransitionReachesItsOwnDeadline()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("from");
        root.AddChild(element);
        BoxShadow shadow = new(10, 6, 8, 2, new RgbaColor(200, 40, 20, 255));
        TransformList transform = TransformList.ParseCss("translateX(10px)");
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.Color, new RgbaColor(0, 0, 255, 255)),
            Rule(".from", LayoutProperties.BorderTopColor, (RgbaColor?)new RgbaColor(0, 0, 255, 255)),
            Rule(".from", StyleProperties.Opacity, 0.2),
            Rule(".from", StyleProperties.BoxShadow, (BoxShadowList?)null),
            Rule(".from", StyleProperties.Transform, TransformList.None),
            Rule(".to", StyleProperties.Color, new RgbaColor(255, 0, 0, 255)),
            Rule(".to", LayoutProperties.BorderTopColor, (RgbaColor?)new RgbaColor(255, 0, 0, 255)),
            Rule(".to", StyleProperties.Opacity, 0.8),
            Rule(".to", StyleProperties.BoxShadow, (BoxShadowList?)new BoxShadowList(shadow)),
            Rule(".to", StyleProperties.Transform, transform),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.BorderColor, 0.25, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.BoxShadow, 0.5, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.Opacity, 0.75, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.Transform, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        element.SetClasses(["to"]);
        resolver.Update(root);
        transitions.Commit(At(0));
        Assert.That(transitions.HasActiveTransitions, Is.True);

        transitions.Advance(At(0.25));
        Assert.That(element.HasActiveBorderColorTransition, Is.False);
        Assert.That(element.HasActiveBoxShadowTransition, Is.True);
        Assert.That(element.HasActiveOpacityTransition, Is.True);
        Assert.That(element.HasActiveTransformTransition, Is.True);
        Assert.That(transitions.HasActiveTransitions, Is.True);

        transitions.Advance(At(0.5));
        Assert.That(element.HasActiveBoxShadowTransition, Is.False);
        Assert.That(transitions.HasActiveTransitions, Is.True);

        transitions.Advance(At(0.75));
        Assert.That(element.HasActiveOpacityTransition, Is.False);
        Assert.That(transitions.HasActiveTransitions, Is.True);

        transitions.Advance(At(1));
        Assert.That(element.HasActiveTransformTransition, Is.False);
        Assert.That(transitions.HasActiveTransitions, Is.False);
    }

    [Test]
    public void DetachingElementClearsItsActiveOpacityPresentation()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("from");
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".from", StyleProperties.Opacity, 0.2),
            Rule(".to", StyleProperties.Opacity, 0.8),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        element.SetClasses(["to"]);
        resolver.Update(root);
        transitions.Commit(At(0));
        Assert.That(element.HasActiveOpacityTransition, Is.True);

        element.OnOwnerDetaching();
        Assert.That(element.HasActiveOpacityTransition, Is.False);
    }

    [Test]
    public void NewTransitionAndTargetsUsePriorRenderedBorderAndForegroundValues()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("base");
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".base", StyleProperties.Color, new RgbaColor(0, 255, 0, 255)),
            Rule(".base", LayoutProperties.BorderTopColor, (RgbaColor?)new RgbaColor(255, 0, 0, 255)),
            Rule(".hover", StyleProperties.Color, new RgbaColor(0, 0, 255, 255)),
            Rule(".hover", LayoutProperties.BorderTopColor, (RgbaColor?)new RgbaColor(0, 0, 255, 255)),
            Rule(".hover", StyleProperties.Opacity, 0.5),
            Rule(".hover", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.BorderColor, 1, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        element.SetClasses(["hover"]);
        resolver.Update(root);
        transitions.Commit(At(0));

        transitions.Advance(At(0.5));

        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var border), Is.True);
        Assert.That(border.Value, Is.EqualTo(new RgbaColor(128, 0, 128, 255)));
        Assert.That(border.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.BorderRightColor, out var rightBorder), Is.True);
        Assert.That(rightBorder.Value, Is.EqualTo(new RgbaColor(0, 128, 128, 255)));
        Assert.That(rightBorder.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out var opacity), Is.True);
        Assert.That(opacity.Value, Is.EqualTo(0.75).Within(1e-9));
        Assert.That(opacity.Source.Origin, Is.EqualTo(StyleOrigin.Transition));

        transitions.Advance(At(1));
        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var settledBorder), Is.True);
        Assert.That(settledBorder.Value, Is.EqualTo(new RgbaColor(0, 0, 255, 255)));
        Assert.That(settledBorder.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out var settledOpacity), Is.True);
        Assert.That(settledOpacity.Value, Is.EqualTo(0.5));
        Assert.That(settledOpacity.Source.Origin, Is.EqualTo(StyleOrigin.Author));
    }

    [Test]
    public void HiddenOpacityDoesNotFadeWhenTheElementFirstBecomesVisible()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("hidden");
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".hidden", LayoutProperties.Display, LayoutDisplay.None),
            Rule(".hidden", StyleProperties.Opacity, 0d),
            Rule(".visible", LayoutProperties.Display, LayoutDisplay.Block),
            Rule(".visible", StyleProperties.Opacity, 1d),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        element.SetClasses(["visible"]);
        resolver.Update(root);
        transitions.Commit(At(0.2));

        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out var opacity), Is.True);
        Assert.That(opacity.Value, Is.EqualTo(1));
        Assert.That(opacity.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(element.HasActiveOpacityTransition, Is.False);
    }

    [Test]
    public void ActiveDescendantUsesFreshBaselineAfterAncestorIsHiddenAndRevealed()
    {
        using var root = new UiRoot();
        root.AttachWithChangeDetails(static (_, _) => { });
        try
        {
            root.SetThemeStyleSheets([]);
            var parent = new UiElement { Tag = "div" };
            parent.AddClass("shown");
            var child = new UiElement { Tag = "div" };
            child.AddClass("child");
            child.AddClass("from");
            parent.AddChild(child);
            root.AddChild(parent);
            root.SetStyleSheets([new StyleSheet([
                Rule(".shown", LayoutProperties.Display, LayoutDisplay.Block),
                Rule(".hidden", LayoutProperties.Display, LayoutDisplay.None),
                Rule(".from", StyleProperties.BorderRadius, 0d),
                Rule(".to", StyleProperties.BorderRadius, 100d),
                Rule(".again", StyleProperties.BorderRadius, 200d),
                Rule(".child", StyleProperties.Transition, new TransitionList(
                    new TransitionEntry(TransitionProperty.BorderRadius, 1, TransitionEasing.Linear)))
            ])]);
            var resolver = new StyleResolver();
            resolver.Update(root);
            var transitions = new RootPresentationTransitions(root);
            transitions.Commit(At(0));
            child.SetClasses(["child", "to"]);
            resolver.Update(root);
            transitions.Commit(At(0));
            transitions.Advance(At(0.25));
            Assert.That(child.HasActiveBorderRadiusTransition, Is.True);

            parent.SetClasses(["hidden"]);
            resolver.Update(root);
            transitions.Commit(At(0.25));
            Assert.That(child.HasActiveBorderRadiusTransition, Is.False);
            child.SetClasses(["child", "again"]);

            parent.SetClasses(["shown"]);
            resolver.Update(root);
            transitions.Commit(At(0.5));

            Assert.That(child.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out var immediate), Is.True);
            Assert.That(immediate.Value, Is.EqualTo(200));
            Assert.That(immediate.Source.Origin, Is.EqualTo(StyleOrigin.Author));
            Assert.That(child.HasActiveBorderRadiusTransition, Is.False);
        }
        finally
        {
            root.Detach();
        }
    }

    [Test]
    public void TransformTransitionUsesTheVisibleNoneBaselineAndSettlesAlongsideOpacity()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("from");
        root.AddChild(element);
        TransformList target = TransformList.ParseCss("scaleX(2) translateX(10px)");
        root.SetStyleSheets([new StyleSheet([
            Rule(".to", StyleProperties.Transform, target),
            Rule(".to", StyleProperties.Opacity, 0.5),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.Transform, 1, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        Assert.That(element.HasActiveTransformTransition, Is.False);

        element.SetClasses(["to"]);
        resolver.Update(root);
        transitions.Commit(At(0));

        transitions.Advance(At(0.5));

        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Transform, out var transform), Is.True);
        Assert.That(transform.Value.Resolve(100, 40), Is.EqualTo((1.5d, 1d, 7.5d, 0d)));
        Assert.That(transform.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out var opacity), Is.True);
        Assert.That(opacity.Value, Is.EqualTo(0.75).Within(1e-9));
        Assert.That(element.HasActiveTransformTransition, Is.True);

        transitions.Advance(At(1));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Transform, out var settled), Is.True);
        Assert.That(settled.Value, Is.EqualTo(target));
        Assert.That(settled.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(element.HasActiveTransformTransition, Is.False);
    }

    [Test]
    public void TransformTransitionReversesFromItsCurrentPresentationAndKeepsPixelPercentageMixOnRetarget()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("pixels");
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".pixels", StyleProperties.Transform, new TransformList(
                TransformOperation.TranslateX(TransformLength.Pixels(20)))),
            Rule(".percent", StyleProperties.Transform, new TransformList(
                TransformOperation.TranslateX(TransformLength.Percentage(50)))),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.Transform, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));
        Assert.That(element.HasActiveTransformTransition, Is.False);

        element.SetClasses(["percent"]);
        resolver.Update(root);
        transitions.Commit(At(0));

        transitions.Advance(At(0.5));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Transform, out var retargeted), Is.True);
        Assert.That(retargeted.Value.Resolve(200, 100).TranslateX, Is.EqualTo(60d).Within(1e-9));

        element.SetClasses(["pixels"]);
        resolver.Update(root);
        transitions.Commit(At(0.5));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Transform, out var immediate), Is.True);
        Assert.That(immediate.Value.Resolve(200, 100).TranslateX, Is.EqualTo(60d).Within(1e-9));
        transitions.Advance(At(0.75));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Transform, out var reversed), Is.True);
        Assert.That(reversed.Value.Resolve(200, 100).TranslateX, Is.EqualTo(40d).Within(1e-9));
    }

    [Test]
    public void LocalTransformOverrideCancelsAnimationAndDetachingClearsActiveTransformState()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        root.AddChild(element);
        root.SetStyleSheets([new StyleSheet([
            Rule(".to", StyleProperties.Transform, new TransformList(TransformOperation.ScaleX(2))),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.Transform, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        element.SetClasses(["to"]);
        resolver.Update(root);
        transitions.Commit(At(0));
        Assert.That(element.HasActiveTransformTransition, Is.True);
        var local = new TransformList(TransformOperation.ScaleX(3));
        element.LocalStyle.Set(StyleProperties.Transform, local);
        resolver.Update(root);
        transitions.Commit(At(0.25));
        Assert.That(element.HasActiveTransformTransition, Is.False);
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Transform, out var overridden), Is.True);
        Assert.That(overridden.Value, Is.EqualTo(local));
        Assert.That(overridden.Source.Origin, Is.EqualTo(StyleOrigin.Local));

        element.LocalStyle.Clear(StyleProperties.Transform);
        resolver.Update(root);
        transitions.Commit(At(0.25));
        Assert.That(element.HasActiveTransformTransition, Is.True);
        element.OnOwnerDetaching();
        Assert.That(element.HasActiveTransformTransition, Is.False);
    }

    [Test]
    public void BorderColourInterruptionDoesNotTreatTheOldEndAsTheNewReverseTarget()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.AddClass("a");
        root.AddChild(element);
        RgbaColor colourA = new(0, 0, 255, 255);
        RgbaColor colourB = new(255, 0, 0, 255);
        RgbaColor colourC = new(0, 255, 0, 255);
        root.SetStyleSheets([new StyleSheet([
            Rule(".a", LayoutProperties.BorderTopColor, (RgbaColor?)colourA),
            Rule(".b", LayoutProperties.BorderTopColor, (RgbaColor?)colourB),
            Rule(".c", LayoutProperties.BorderTopColor, (RgbaColor?)colourC),
            Rule("div", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.BorderColor, 1, TransitionEasing.Linear)))
        ])]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        var transitions = new RootPresentationTransitions(root);
        transitions.Commit(At(0));

        element.SetClasses(["b"]);
        resolver.Update(root);
        transitions.Commit(At(0));
        transitions.Advance(At(0.4));

        element.SetClasses(["c"]);
        resolver.Update(root);
        transitions.Commit(At(0.4));

        element.SetClasses(["b"]);
        resolver.Update(root);
        transitions.Commit(At(0.6));

        transitions.Advance(At(0.8));

        Assert.That(element.TryGetEffectiveStyle(LayoutProperties.BorderTopColor, out var sample), Is.True);
        Assert.That(sample.Source.Origin, Is.EqualTo(StyleOrigin.Transition));
        Assert.That(sample.Value, Is.Not.EqualTo(colourB));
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

    [TestCase(false, false, StyleOrigin.Author)]
    [TestCase(false, true, StyleOrigin.Author)]
    [TestCase(true, false, StyleOrigin.Inline)]
    public void ImportantBackgroundMasksActiveKeyframesThenRemovalRevealsProgressedColour(bool inlineImportant,
        bool componentImportant, StyleOrigin importantOrigin)
    {
        RgbaColor baseColour = new(30, 90, 150, 255);
        RgbaColor importantColour = new(220, 180, 40, 255);
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new ComponentStyleElement { Tag = "div" };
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
        IReadOnlyList<(string Selector, IReadOnlyList<object> Declarations)> appRules = componentImportant || inlineImportant
            ? [("div", baseDeclarations)]
            : [("div", baseDeclarations), (".important", importantDeclarations)];
        root.SetStyleSheets([StyleSheetParser.Parse(appRules).StyleSheet]);
        if (inlineImportant)
            element.InlineStyle.Set(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(importantColour), important: true);
        else if (componentImportant)
        {
            element.SetDefaults(new StyleSheet([new StyleRule(".important", importantDeclarations.ToArray())]));
            element.AddClass("important");
        }
        else element.AddClass("important");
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
            new StyleRule("div", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                StyleValue<TransitionList>.From(new TransitionList(new TransitionEntry(TransitionProperty.BorderRadius, 1, TransitionEasing.Linear)))))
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
            new StyleRule("div", new StyleDeclaration<TransitionList>(StyleProperties.Transition,
                StyleValue<TransitionList>.From(new TransitionList(new TransitionEntry(TransitionProperty.BackgroundColor, 1, TransitionEasing.Linear)))))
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

    private static (UiElement Parent, UiElement Child, UiElement Sibling, StyleResolver Resolver,
        RootPresentationTransitions Transitions) CreateInheritedPresentationFixture(UiRoot root, double? childDuration)
    {
        root.SetThemeStyleSheets([]);
        var parent = new UiElement { Tag = "div" };
        parent.AddClass("parent");
        parent.AddClass("from");
        var child = new UiElement { Tag = "div" };
        child.AddClass("child");
        parent.AddChild(child);
        root.AddChild(parent);
        var sibling = new UiElement { Tag = "div" };
        sibling.AddClass("sibling");
        root.AddChild(sibling);

        TransformList targetTransform = TransformList.ParseCss("translateX(20px)");
        BoxShadow targetShadow = new(10, 0, 0, 0, new RgbaColor(0, 0, 0, 255));
        List<StyleRule> rules =
        [
            Rule(".from", StyleProperties.Opacity, 1d),
            Rule(".from", StyleProperties.Transform, TransformList.None),
            Rule(".from", LayoutProperties.BorderTopColor, (RgbaColor?)new RgbaColor(0, 0, 255, 255)),
            Rule(".from", StyleProperties.BoxShadow, (BoxShadowList?)null),
            Rule(".to", StyleProperties.Opacity, 0.5d),
            Rule(".to", StyleProperties.Transform, targetTransform),
            Rule(".to", LayoutProperties.BorderTopColor, (RgbaColor?)new RgbaColor(255, 0, 0, 255)),
            Rule(".to", StyleProperties.BoxShadow, (BoxShadowList?)new BoxShadowList(targetShadow)),
            Rule(".parent", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.Opacity, 1, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.Transform, 1, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.BorderColor, 1, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.BoxShadow, 1, TransitionEasing.Linear))),
            new StyleRule(".child",
                new StyleDeclaration<double>(StyleProperties.Opacity, StyleValue<double>.Inherit),
                new StyleDeclaration<TransformList>(StyleProperties.Transform, StyleValue<TransformList>.Inherit),
                new StyleDeclaration<RgbaColor?>(LayoutProperties.BorderTopColor, StyleValue<RgbaColor?>.Inherit),
                new StyleDeclaration<BoxShadowList?>(StyleProperties.BoxShadow, StyleValue<BoxShadowList?>.Inherit))
        ];
        if (childDuration is double duration)
            rules.Add(Rule(".child", StyleProperties.Transition, new TransitionList(
                new TransitionEntry(TransitionProperty.Opacity, duration, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.Transform, duration, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.BorderColor, duration, TransitionEasing.Linear),
                new TransitionEntry(TransitionProperty.BoxShadow, duration, TransitionEasing.Linear))));
        rules.Add(Rule(".sibling.changed", StyleProperties.Color, new RgbaColor(20, 30, 40, 255)));

        root.SetStyleSheets([new StyleSheet(rules)]);
        var resolver = new StyleResolver();
        return (parent, child, sibling, resolver, new RootPresentationTransitions(root));
    }

    private static StyleRule Rule<T>(string selector, StyleProperty<T> property, T value) =>
        new(selector, new StyleDeclaration<T>(property, StyleValue<T>.From(value)));

    private static long At(double seconds) => checked((long)Math.Round(seconds * Stopwatch.Frequency));

    private static void CommitRadiusUpdate(UiElement element, double beforeValue, long timestamp)
    {
        foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
        {
            var candidate = BuildRadiusCandidate(element, corner, beforeValue, timestamp);
            element.CommitBorderRadiusUpdate(corner, candidate);
        }
    }

    private static UiElement.RadiusPresentationCandidate BuildRadiusCandidate(UiElement element,
        StyleProperty<double> corner, double beforeValue, long timestamp)
    {
        if (!element.TryGetBorderRadiusTarget(corner, out EffectiveStyle<double> target)) return default;
        return element.BuildBorderRadiusUpdate(corner, target, beforeValue, timestamp, rendered: true, null);
    }

    private static void CommitRadiusFrame(UiElement element, long timestamp)
    {
        foreach (StyleProperty<double> corner in StyleProperties.BorderRadiusCorners)
            element.CommitBorderRadiusFrame(corner, element.BuildBorderRadiusFrame(corner, timestamp, null));
    }

    private static void AssertRadius(UiElement element, double expected, StyleOrigin source)
    {
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BorderRadius, out var effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(expected).Within(1e-9));
        Assert.That(effective.Source.Origin, Is.EqualTo(source));
    }

    private static void AssertRadii(UiElement element, double topLeft, double topRight, double bottomRight, double bottomLeft)
    {
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out EffectiveStyle<double> actualTopLeft), Is.True);
        Assert.That(actualTopLeft.Value, Is.EqualTo(topLeft));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BorderTopRightRadius, out EffectiveStyle<double> actualTopRight), Is.True);
        Assert.That(actualTopRight.Value, Is.EqualTo(topRight));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BorderBottomRightRadius, out EffectiveStyle<double> actualBottomRight), Is.True);
        Assert.That(actualBottomRight.Value, Is.EqualTo(bottomRight));
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.BorderBottomLeftRadius, out EffectiveStyle<double> actualBottomLeft), Is.True);
        Assert.That(actualBottomLeft.Value, Is.EqualTo(bottomLeft));
    }

    private sealed class ComponentStyleElement : UiElement
    {
        internal void SetDefaults(StyleSheet sheet) => SetComponentStyleSheets([sheet]);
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
