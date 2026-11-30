using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class SubtreeLayoutCoverageTests
{
    [Test]
    public void Definite_static_label_rewrap_uses_local_prepare_and_matches_forced_full_layout()
    {
        var local = CreateFixture();
        var oracle = CreateFixture();
        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, PrepareText);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);
        local.Scroll.ScrollBy(0, 8);
        oracle.Scroll.ScrollBy(0, 8);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);

        ControlFrame retained = localCoordinator.Capture();
        ControlFrame oldOracle = oracleCoordinator.Capture();
        Assert.That(PreparedLabel(retained, local.Label).Layout.Lines, Has.Count.EqualTo(1));
        long localFullBefore = localCoordinator.FullBlockCalculationCount;
        long oracleFullBefore = oracleCoordinator.FullBlockCalculationCount;
        long oracleTicksBefore = oracleCoordinator.FullBlockCalculationTicks;
        long localPlacementReplacementsBefore = localCoordinator.PlacementReplacementCount;
        long localVisibilityRefreshesBefore = localCoordinator.VisibilityCandidateRefreshCount;

        local.Label.Text = "wrap this label across lines";
        oracle.Label.Text = "wrap this label across lines";
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();

        ControlFrame localFrame = localCoordinator.Capture();
        ControlFrame oracleFrame = oracleCoordinator.Capture();
        PreparedTextLayout localText = PreparedLabel(localFrame, local.Label).Layout;
        PreparedTextLayout oracleText = PreparedLabel(oracleFrame, oracle.Label).Layout;
        Assert.That(localText.Lines.Count, Is.EqualTo(oracleText.Lines.Count).And.EqualTo(2));
        Assert.That(localText.Lines.Select(line => line.Baseline), Is.EqualTo(oracleText.Lines.Select(line => line.Baseline)));
        Assert.That(localText.Lines.SelectMany(line => line.Glyphs), Is.EqualTo(oracleText.Lines.SelectMany(line => line.Glyphs)));
        Assert.That(local.Root.TryGetLayout(local.Label, out LayoutBox localLabelBox), Is.True);
        Assert.That(oracle.Root.TryGetLayout(oracle.Label, out LayoutBox oracleLabelBox), Is.True);
        Assert.That(localLabelBox, Is.EqualTo(oracleLabelBox));
        Assert.That(local.Root.TryGetLayout(local.Sibling, out LayoutBox localSiblingBox), Is.True);
        Assert.That(oracle.Root.TryGetLayout(oracle.Sibling, out LayoutBox oracleSiblingBox), Is.True);
        Assert.That(localSiblingBox, Is.EqualTo(oracleSiblingBox));
        Assert.That(localFrame.Controls.Select(control => control.Drawing?.GetType()),
            Is.EqualTo(oracleFrame.Controls.Select(control => control.Drawing?.GetType())));
        Assert.That(local.Scroll.ScrollOffsetY, Is.EqualTo(oracle.Scroll.ScrollOffsetY));
        Assert.That(local.Scroll.CommittedScrollExtent, Is.EqualTo(oracle.Scroll.CommittedScrollExtent));
        LogicalBounds localHitBounds = Layout(local.Root, local.HitTarget).BorderBox;
        LogicalBounds oracleHitBounds = Layout(oracle.Root, oracle.HitTarget).BorderBox;
        Assert.That(localHitBounds, Is.EqualTo(oracleHitBounds));
        Assert.That(localCoordinator.PointerPressed(localHitBounds.X + 4, localHitBounds.Y + 4), Is.True);
        Assert.That(oracleCoordinator.PointerPressed(oracleHitBounds.X + 4, oracleHitBounds.Y + 4), Is.True);
        Assert.That(local.HitTarget.IsPressed, Is.True);
        Assert.That(oracle.HitTarget.IsPressed, Is.True);
        Assert.That(PreparedLabel(retained, local.Label).Layout.Lines, Has.Count.EqualTo(1), "old captured frames must remain immutable");
        Assert.That(PreparedLabel(oldOracle, oracle.Label).Layout.Lines, Has.Count.EqualTo(1));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(1));
        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(localFullBefore));
        Assert.That(localCoordinator.PlacementReplacementCount, Is.EqualTo(localPlacementReplacementsBefore));
        Assert.That(localCoordinator.VisibilityCandidateRefreshCount, Is.EqualTo(localVisibilityRefreshesBefore));
        Assert.That(oracleCoordinator.FullBlockCalculationCount, Is.EqualTo(oracleFullBefore + 1));
        Assert.That(localCoordinator.LocalLabelPrepareTicks, Is.GreaterThan(0));
        long oracleCalculationTicks = oracleCoordinator.FullBlockCalculationTicks - oracleTicksBefore;
        Assert.That(oracleCalculationTicks, Is.GreaterThan(0));
        TestContext.Progress.WriteLine($"Local Label prepare and checks: {localCoordinator.LocalLabelPrepareTicks} Stopwatch ticks; forced full calculation: {oracleCalculationTicks} ticks.");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Settled_definite_label_text_and_foreground_updates_match_forced_full_layout(bool foregroundFirst)
    {
        var local = CreateFixture();
        var oracle = CreateFixture();
        var initialForeground = new RgbColor(10, 20, 30);
        var finalForeground = new RgbColor(40, 50, 60);
        local.Label.Foreground = initialForeground;
        oracle.Label.Foreground = initialForeground;
        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, PrepareText);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);
        local.Scroll.ScrollBy(0, 8);
        oracle.Scroll.ScrollBy(0, 8);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);

        long fullBeforeNoOp = localCoordinator.FullBlockCalculationCount;
        long preparesBeforeNoOp = localCoordinator.LocalLabelPrepareCount;
        local.Label.Text = "short";
        local.Label.Foreground = initialForeground;
        localCoordinator.Update(viewport);
        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBeforeNoOp));
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(preparesBeforeNoOp));

        local.Label.Foreground = finalForeground;
        oracle.Label.Foreground = finalForeground;
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();
        AssertSettledLabelParity(local, localCoordinator.Capture(), oracle, oracleCoordinator.Capture());

        long fullBeforeFittingText = localCoordinator.FullBlockCalculationCount;
        long preparesBeforeFittingText = localCoordinator.LocalLabelPrepareCount;
        local.Label.Text = "fitting";
        oracle.Label.Text = "fitting";
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();
        Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(preparesBeforeFittingText + 1));
        Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBeforeFittingText));
        AssertSettledLabelParity(local, localCoordinator.Capture(), oracle, oracleCoordinator.Capture());

        var combinedLocal = CreateFixture();
        var combinedOracle = CreateFixture();
        combinedLocal.Label.Foreground = initialForeground;
        combinedOracle.Label.Foreground = initialForeground;
        using var combinedCoordinator = new ControlCoordinator(combinedLocal.Root, static () => { }, PrepareText);
        using var combinedOracleCoordinator = new ControlCoordinator(combinedOracle.Root, static () => { }, PrepareText);
        combinedCoordinator.Update(viewport);
        combinedOracleCoordinator.Update(viewport);
        combinedLocal.Scroll.ScrollBy(0, 8);
        combinedOracle.Scroll.ScrollBy(0, 8);
        combinedCoordinator.Update(viewport);
        combinedOracleCoordinator.Update(viewport);

        if (foregroundFirst)
        {
            combinedLocal.Label.Foreground = finalForeground;
            combinedLocal.Label.Text = "fitting";
        }
        else
        {
            combinedLocal.Label.Text = "fitting";
            combinedLocal.Label.Foreground = finalForeground;
        }
        combinedOracle.Label.Text = "fitting";
        combinedOracle.Label.Foreground = finalForeground;
        combinedCoordinator.Update(viewport);
        combinedOracle.Root.UpdateLayout();
        AssertSettledLabelParity(combinedLocal, combinedCoordinator.Capture(), combinedOracle, combinedOracleCoordinator.Capture());
        AssertSettledLabelParity(local, localCoordinator.Capture(), combinedLocal, combinedCoordinator.Capture());
    }

    private static void AssertSettledLabelParity(
        (UiRoot Root, Label Label, Label Sibling, UiElement Scroll, Button HitTarget) actual,
        ControlFrame actualFrame,
        (UiRoot Root, Label Label, Label Sibling, UiElement Scroll, Button HitTarget) expected,
        ControlFrame expectedFrame)
    {
        Assert.That(actual.Label.Text, Is.EqualTo(expected.Label.Text));
        Assert.That(actual.Label.Foreground, Is.EqualTo(expected.Label.Foreground));
        Assert.That(actual.Root.TryGetLayout(actual.Label, out LayoutBox actualLabel), Is.True);
        Assert.That(expected.Root.TryGetLayout(expected.Label, out LayoutBox expectedLabel), Is.True);
        Assert.That(actualLabel, Is.EqualTo(expectedLabel));
        Assert.That(actual.Root.TryGetLayout(actual.Sibling, out LayoutBox actualSibling), Is.True);
        Assert.That(expected.Root.TryGetLayout(expected.Sibling, out LayoutBox expectedSibling), Is.True);
        Assert.That(actualSibling, Is.EqualTo(expectedSibling));
        Assert.That(actual.Scroll.ScrollOffsetY, Is.EqualTo(expected.Scroll.ScrollOffsetY));
        Assert.That(actual.Scroll.CommittedScrollExtent, Is.EqualTo(expected.Scroll.CommittedScrollExtent));
        Assert.That(actual.Scroll.HasCommittedAutoOverflow, Is.EqualTo(expected.Scroll.HasCommittedAutoOverflow));

        PreparedLabelDrawing actualDrawing = PreparedLabel(actualFrame, actual.Label);
        PreparedLabelDrawing expectedDrawing = PreparedLabel(expectedFrame, expected.Label);
        Assert.That(actualDrawing.Foreground, Is.EqualTo(expectedDrawing.Foreground));
        Assert.That(actualDrawing.Layout.Width, Is.EqualTo(expectedDrawing.Layout.Width));
        Assert.That(actualDrawing.Layout.Height, Is.EqualTo(expectedDrawing.Layout.Height));
        Assert.That(actualDrawing.Layout.Lines.Select(line => line.Baseline),
            Is.EqualTo(expectedDrawing.Layout.Lines.Select(line => line.Baseline)));
        Assert.That(actualDrawing.Layout.Lines.SelectMany(line => line.Glyphs),
            Is.EqualTo(expectedDrawing.Layout.Lines.SelectMany(line => line.Glyphs)));
    }

    [Test]
    public void Local_label_prepare_falls_back_when_new_ink_does_not_fit_fixed_box()
    {
        var fixture = CreateFixture();
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        long fullBefore = coordinator.FullBlockCalculationCount;

        fixture.Label.Text = "overflow ink beyond the fixed label box";
        coordinator.Update(viewport);

        Assert.That(coordinator.LocalLabelPrepareCount, Is.Zero);
        Assert.That(coordinator.LocalLabelFallbackCount, Is.EqualTo(1));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore + 1));
    }

    [TestCase("fitting", 18, 1, true)]
    [TestCase("wrap this label across lines", 28, 2, true)]
    [TestCase("wrap this label across lines", 27, 2, false)]
    public void Tight_fixed_height_label_fit_matches_forced_full_layout(
        string text, double height, int expectedLines, bool shouldUseLocalPrepare)
    {
        var local = CreateFixture(height);
        var oracle = CreateFixture(height);
        using var localCoordinator = new ControlCoordinator(local.Root, static () => { }, PrepareText);
        using var oracleCoordinator = new ControlCoordinator(oracle.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        localCoordinator.Update(viewport);
        oracleCoordinator.Update(viewport);
        ControlFrame oldLocalFrame = localCoordinator.Capture();
        ControlFrame oldOracleFrame = oracleCoordinator.Capture();
        long fullBefore = localCoordinator.FullBlockCalculationCount;
        long preparesBefore = localCoordinator.LocalLabelPrepareCount;
        long fallbacksBefore = localCoordinator.LocalLabelFallbackCount;
        long placementsBefore = localCoordinator.PlacementReplacementCount;
        long visibilityBefore = localCoordinator.VisibilityCandidateRefreshCount;

        local.Label.Text = text;
        oracle.Label.Text = text;
        localCoordinator.Update(viewport);
        oracle.Root.UpdateLayout();

        ControlFrame localFrame = localCoordinator.Capture();
        ControlFrame oracleFrame = oracleCoordinator.Capture();
        PreparedTextLayout localText = PreparedLabel(localFrame, local.Label).Layout;
        PreparedTextLayout oracleText = PreparedLabel(oracleFrame, oracle.Label).Layout;
        Assert.That(localText.Height, Is.EqualTo(expectedLines * 14));
        Assert.That(localText.Lines, Has.Count.EqualTo(expectedLines));
        Assert.That(localText.Lines.Select(line => line.Baseline), Is.EqualTo(oracleText.Lines.Select(line => line.Baseline)));
        Assert.That(localText.Lines.SelectMany(line => line.Glyphs), Is.EqualTo(oracleText.Lines.SelectMany(line => line.Glyphs)));
        Assert.That(localText.Height, Is.EqualTo(oracleText.Height));
        Assert.That(local.Label.Text, Is.EqualTo(oracle.Label.Text));
        Assert.That(local.Root.TryGetLayout(local.Label, out LayoutBox localLabelBox), Is.True);
        Assert.That(oracle.Root.TryGetLayout(oracle.Label, out LayoutBox oracleLabelBox), Is.True);
        Assert.That(localLabelBox, Is.EqualTo(oracleLabelBox));
        Assert.That(local.Root.TryGetLayout(local.Sibling, out LayoutBox localSiblingBox), Is.True);
        Assert.That(oracle.Root.TryGetLayout(oracle.Sibling, out LayoutBox oracleSiblingBox), Is.True);
        Assert.That(localSiblingBox, Is.EqualTo(oracleSiblingBox));
        CapturedControl localCapture = localFrame.Controls.First(control => control.Drawing is PreparedLabelDrawing);
        CapturedControl oracleCapture = oracleFrame.Controls.First(control => control.Drawing is PreparedLabelDrawing);
        Assert.That(localCapture.Bounds, Is.EqualTo(oracleCapture.Bounds));
        Assert.That(localCapture.ContentBounds, Is.EqualTo(oracleCapture.ContentBounds));
        Assert.That(localCapture.Clip, Is.EqualTo(oracleCapture.Clip));
        Assert.That(PreparedLabel(oldLocalFrame, local.Label).Layout.Lines, Has.Count.EqualTo(1));
        Assert.That(PreparedLabel(oldOracleFrame, oracle.Label).Layout.Lines, Has.Count.EqualTo(1));

        if (shouldUseLocalPrepare)
        {
            Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(preparesBefore + 1));
            Assert.That(localCoordinator.LocalLabelFallbackCount, Is.EqualTo(fallbacksBefore));
            Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore));
            Assert.That(localCoordinator.PlacementReplacementCount, Is.EqualTo(placementsBefore));
            Assert.That(localCoordinator.VisibilityCandidateRefreshCount, Is.EqualTo(visibilityBefore));
        }
        else
        {
            Assert.That(localCoordinator.LocalLabelPrepareCount, Is.EqualTo(preparesBefore));
            Assert.That(localCoordinator.LocalLabelFallbackCount, Is.EqualTo(fallbacksBefore + 1));
            Assert.That(localCoordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore + 1));
        }
    }

    [Test]
    public void Mixed_structure_and_label_content_changes_use_full_layout()
    {
        var fixture = CreateFixture();
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        long fullBefore = coordinator.FullBlockCalculationCount;

        fixture.Label.Text = "wrap this label across lines";
        var added = new Label { Text = "new sibling" };
        added.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        added.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        added.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(18));
        fixture.Root.Add(added);
        coordinator.Update(viewport);

        Assert.That(coordinator.LocalLabelPrepareCount, Is.Zero);
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore + 1));
    }

    [Test]
    public void Reentrant_text_change_during_local_prepare_keeps_previous_frame_and_retries_full_layout()
    {
        var fixture = CreateFixture();
        bool mutate = false;
        PlainTextPreparer prepare = (text, family, size, width, weight) =>
        {
            if (mutate && text == "reenter")
            {
                mutate = false;
                fixture.Sibling.Text = "changed during preparation";
            }
            return MakePreparedText(text, size, width);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, prepare);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        ControlFrame prior = coordinator.Capture();
        LayoutBox oldLabelBox = Layout(fixture.Root, fixture.Label);
        mutate = true;
        fixture.Label.Text = "reenter";

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(viewport))!;
        Assert.That(error.Message, Does.Contain("changed during layout preparation"));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(1));
        Assert.That(Layout(fixture.Root, fixture.Label), Is.EqualTo(oldLabelBox));
        Assert.That(PreparedLabel(prior, fixture.Label).Layout.Lines.Count, Is.EqualTo(1));

        coordinator.Update(viewport);
        Assert.That(fixture.Sibling.Text, Is.EqualTo("changed during preparation"));
        Assert.That(coordinator.LocalLabelPrepareCount, Is.Zero);
    }

    [Test]
    public void Local_prepare_exception_propagates_without_second_full_prepare()
    {
        var fixture = CreateFixture();
        bool failOnce = false;
        PlainTextPreparer prepare = (text, family, size, width, weight) =>
        {
            if (failOnce && text == "throw once")
            {
                failOnce = false;
                throw new InvalidOperationException("controlled local preparation failure");
            }
            return MakePreparedText(text, size, width);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, prepare);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);
        ControlFrame prior = coordinator.Capture();
        LayoutBox priorLabelBox = Layout(fixture.Root, fixture.Label);
        long replacementsBefore = coordinator.PlacementReplacementCount;
        long visibilityRefreshesBefore = coordinator.VisibilityCandidateRefreshCount;
        long fullBefore = coordinator.FullBlockCalculationCount;
        failOnce = true;
        fixture.Label.Text = "throw once";

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(viewport))!;
        Assert.That(error.Message, Is.EqualTo("controlled local preparation failure"));
        Assert.That(coordinator.LocalLabelFallbackCount, Is.Zero);
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBefore));
        Assert.That(coordinator.PlacementReplacementCount, Is.EqualTo(replacementsBefore));
        Assert.That(coordinator.VisibilityCandidateRefreshCount, Is.EqualTo(visibilityRefreshesBefore));
        Assert.That(Layout(fixture.Root, fixture.Label), Is.EqualTo(priorLabelBox));
        Assert.That(PreparedLabel(prior, fixture.Label).Layout.Lines, Has.Count.EqualTo(1));
        failOnce = false;
        Assert.DoesNotThrow(() => coordinator.Update(viewport));
        Assert.That(PreparedLabel(coordinator.Capture(), fixture.Label).Layout.Lines, Is.Not.Empty);
    }

    [Test]
    public void Repeated_root_layout_reuses_warmed_plain_text_measurement_and_preparation()
    {
        var fixture = CreatePlainTextCacheFixture();
        int measureCalls = 0, prepareCalls = 0;
        TextContentMeasurer measure = (text, _, _, _, _, _) =>
        {
            measureCalls++;
            return new TextContentMetrics(text.Length * 6, text.Length * 6, 14);
        };
        PlainTextPreparer prepare = (text, _, size, width, _) =>
        {
            prepareCalls++;
            return MakePreparedText(text, size, width);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, prepare, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 200, 120));
        using ControlFrame initial = coordinator.Capture();
        LayoutBox initialBox = Layout(fixture.Root, fixture.Label);
        int warmedMeasureCalls = measureCalls, warmedPrepareCalls = prepareCalls;

        fixture.Root.UpdateLayout();
        using ControlFrame repeated = coordinator.Capture();

        Assert.That(warmedMeasureCalls, Is.GreaterThan(0));
        Assert.That(warmedPrepareCalls, Is.GreaterThan(0));
        Assert.That(measureCalls, Is.EqualTo(warmedMeasureCalls));
        Assert.That(prepareCalls, Is.EqualTo(warmedPrepareCalls));
        Assert.That(Layout(fixture.Root, fixture.Label), Is.EqualTo(initialBox));
        Assert.That(PreparedLabel(repeated, fixture.Label).Layout.Lines,
            Is.EqualTo(PreparedLabel(initial, fixture.Label).Layout.Lines));
    }

    [Test]
    public void Explicit_font_family_assignment_bypasses_warmed_measurement_cache()
    {
        var fixture = CreatePlainTextCacheFixture();
        const string family = "Cache acceptance family";
        fixture.Root.SetStyleSheets([new StyleSheet([
            new StyleRule("label", new StyleDeclaration<string?>(StyleProperties.FontFamily,
                StyleValue<string?>.From(family)))
        ])]);
        int measureCalls = 0;
        TextContentMeasurer measure = (text, _, _, _, _, _) =>
        {
            measureCalls++;
            return new TextContentMetrics(text.Length * 6, text.Length * 6, 14);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 200, 120));
        int beforeAssignment = measureCalls;

        fixture.Label.FontFamily = family;
        fixture.Root.UpdateLayout();
        int afterAssignment = measureCalls;
        fixture.Root.UpdateLayout();

        Assert.That(beforeAssignment, Is.GreaterThan(0));
        Assert.That(afterAssignment, Is.GreaterThan(beforeAssignment),
            "An explicit family request must reach the provider despite matching cached metrics.");
        Assert.That(measureCalls, Is.GreaterThan(afterAssignment),
            "Repeated explicit family requests continue to bypass measurement caching.");
    }

    [Test]
    public void Scale_invalidation_clears_text_cache_and_recomputes_label_geometry()
    {
        var fixture = CreatePlainTextCacheFixture();
        int measureCalls = 0, prepareCalls = 0;
        double providerScale = 1;
        TextContentMeasurer measure = (text, _, _, _, _, _) =>
        {
            measureCalls++;
            double width = text.Length * 6 * providerScale;
            return new TextContentMetrics(width, width, 14 * providerScale);
        };
        PlainTextPreparer prepare = (text, _, size, width, _) =>
        {
            prepareCalls++;
            return new PreparedTextLayout(size, width, 14 * providerScale,
                [new PreparedTextLine(10 * providerScale,
                    [new PreparedGlyph(1, 4, 0, 0, 0)], 14 * providerScale)]);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, prepare, measureText: measure);
        coordinator.Update(new LogicalBounds(0, 0, 200, 120));
        using ControlFrame beforeScaleFrame = coordinator.Capture();
        LayoutBox beforeScale = Layout(fixture.Root, fixture.Label);
        int warmedMeasureCalls = measureCalls, warmedPrepareCalls = prepareCalls;
        providerScale = 1.5;

        coordinator.InvalidateScaleDependentTextGeometry();
        coordinator.Update(new LogicalBounds(0, 0, 200, 120));
        using ControlFrame afterScaleFrame = coordinator.Capture();
        LayoutBox afterScale = Layout(fixture.Root, fixture.Label);

        Assert.That(warmedMeasureCalls, Is.GreaterThan(0));
        Assert.That(warmedPrepareCalls, Is.GreaterThan(0));
        Assert.That(measureCalls, Is.GreaterThan(warmedMeasureCalls));
        Assert.That(prepareCalls, Is.GreaterThan(warmedPrepareCalls));
        Assert.That(afterScale.BorderBox.Height, Is.GreaterThan(beforeScale.BorderBox.Height));
        Assert.That(PreparedLabel(afterScaleFrame, fixture.Label).Layout.Height,
            Is.GreaterThan(PreparedLabel(beforeScaleFrame, fixture.Label).Layout.Height));
    }

    [Test]
    public void Separate_coordinator_does_not_reuse_another_roots_warmed_text_entries()
    {
        int measureCalls = 0, prepareCalls = 0;
        TextContentMeasurer measure = (text, _, _, _, _, _) =>
        {
            measureCalls++;
            return new TextContentMetrics(text.Length * 6, text.Length * 6, 14);
        };
        PlainTextPreparer prepare = (text, _, size, width, _) =>
        {
            prepareCalls++;
            return MakePreparedText(text, size, width);
        };
        var first = CreatePlainTextCacheFixture();
        using (var firstCoordinator = new ControlCoordinator(first.Root, static () => { }, prepare, measureText: measure))
        {
            firstCoordinator.Update(new LogicalBounds(0, 0, 200, 120));
            using ControlFrame firstCapture = firstCoordinator.Capture();
            first.Root.UpdateLayout();
            using ControlFrame firstRepeated = firstCoordinator.Capture();
        }
        int firstMeasureCalls = measureCalls, firstPrepareCalls = prepareCalls;
        var second = CreatePlainTextCacheFixture();
        using (var secondCoordinator = new ControlCoordinator(second.Root, static () => { }, prepare, measureText: measure))
        {
            secondCoordinator.Update(new LogicalBounds(0, 0, 200, 120));
            using ControlFrame secondCapture = secondCoordinator.Capture();
        }

        Assert.That(firstMeasureCalls, Is.GreaterThan(0));
        Assert.That(firstPrepareCalls, Is.GreaterThan(0));
        Assert.That(measureCalls, Is.GreaterThan(firstMeasureCalls));
        Assert.That(prepareCalls, Is.GreaterThan(firstPrepareCalls));
    }

    private static (UiRoot Root, Label Label) CreatePlainTextCacheFixture()
    {
        var root = new UiRoot();
        var label = new Label { Text = "cache text" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.Add(label);
        return (root, label);
    }

    [Test]
    public void Hover_layout_change_after_local_label_update_replaces_placements_and_visibility()
    {
        var fixture = CreateFixture();
        fixture.HitTarget.LocalStyle.Clear(LayoutProperties.Height);
        fixture.Root.SetStyleSheets([new StyleSheet([
            new StyleRule("button", new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(24)))),
            new StyleRule("button:hover", new StyleDeclaration<LayoutLength>(LayoutProperties.Height,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(40))))
        ])]);
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);

        fixture.Label.Text = "wrap this label across lines";
        coordinator.Update(viewport);
        Assert.That(coordinator.LocalLabelPrepareCount, Is.EqualTo(1));
        long replacementsBeforeHover = coordinator.PlacementReplacementCount;
        long visibilityRefreshesBeforeHover = coordinator.VisibilityCandidateRefreshCount;
        LayoutBox beforeHover = Layout(fixture.Root, fixture.HitTarget);

        coordinator.PointerMoved(beforeHover.BorderBox.X + 2, beforeHover.BorderBox.Y + 2);
        coordinator.Update(viewport);

        LayoutBox afterHover = Layout(fixture.Root, fixture.HitTarget);
        Assert.That(afterHover.BorderBox.Height, Is.EqualTo(40));
        Assert.That(afterHover, Is.Not.EqualTo(beforeHover));
        Assert.That(coordinator.PlacementReplacementCount, Is.GreaterThan(replacementsBeforeHover));
        Assert.That(coordinator.VisibilityCandidateRefreshCount, Is.GreaterThan(visibilityRefreshesBeforeHover));
    }

    [Test]
    public void Hover_tracks_child_sibling_and_pointer_leave_then_routes_click_to_current_sibling()
    {
        var fixture = CreateFixture();
        UiRoot root = fixture.Root;
        var parent = new UiElement();
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        var child = CreateHoverButton("child");
        parent.Add(child);
        root.Add(parent);
        Button sibling = fixture.HitTarget;
        using var coordinator = new ControlCoordinator(root, static () => { }, PrepareText);
        var viewport = new LogicalBounds(0, 0, 200, 180);
        coordinator.Update(viewport);

        LogicalBounds childBounds = Layout(root, child).BorderBox;
        LogicalBounds siblingBounds = Layout(root, sibling).BorderBox;
        coordinator.PointerMoved(childBounds.X + childBounds.Width / 2, childBounds.Y + childBounds.Height / 2);

        Assert.That(root.IsHovered, Is.True);
        Assert.That(parent.IsHovered, Is.True);
        Assert.That(child.IsHovered, Is.True);
        Assert.That(sibling.IsHovered, Is.False);

        coordinator.PointerMoved(siblingBounds.X + siblingBounds.Width / 2, siblingBounds.Y + siblingBounds.Height / 2);
        Assert.That(root.IsHovered, Is.True);
        Assert.That(parent.IsHovered, Is.False);
        Assert.That(child.IsHovered, Is.False);
        Assert.That(sibling.IsHovered, Is.True);

        coordinator.PointerLeft();
        Assert.That(new[] { root.IsHovered, parent.IsHovered, child.IsHovered, sibling.IsHovered },
            Is.All.False);

        ControlFrame frame = coordinator.Capture();
        Assert.That(frame.DrawOrder.Any(item => ReferenceEquals(item.Origin, child)), Is.True);
        Assert.That(frame.DrawOrder.Any(item => ReferenceEquals(item.Origin, sibling)), Is.True);
        int clicks = 0;
        sibling.Click += (_, _) => clicks++;
        Assert.That(coordinator.PointerPressed(siblingBounds.X + siblingBounds.Width / 2,
            siblingBounds.Y + siblingBounds.Height / 2), Is.True);
        coordinator.PointerReleased(siblingBounds.X + siblingBounds.Width / 2,
            siblingBounds.Y + siblingBounds.Height / 2);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void Hover_state_callback_replacing_target_publishes_and_routes_only_to_replacement()
    {
        var fixture = CreateFixture();
        UiRoot root = fixture.Root;
        Button retired = fixture.HitTarget;
        var replacement = CreateHoverButton("replacement");
        replacement.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(90));
        bool replaceOnHover = false;
        bool replaced = false;
        ControlCoordinator coordinator = null!;
        coordinator = new ControlCoordinator(root, static () => { }, PrepareText, classifiedChanged: (node, kind) =>
        {
            if (!replaceOnHover || replaced || !ReferenceEquals(node, retired) ||
                kind != UiChangeKind.State || !retired.IsHovered) return;
            replaced = true;
            Assert.That(root.Remove(retired), Is.True);
            root.Add(replacement);
        });
        using (coordinator)
        {
            var viewport = new LogicalBounds(0, 0, 200, 180);
            coordinator.Update(viewport);
            LogicalBounds originalBounds = Layout(root, retired).BorderBox;
            replaceOnHover = true;

            coordinator.PointerMoved(originalBounds.X + originalBounds.Width / 2,
                originalBounds.Y + originalBounds.Height / 2);
            coordinator.Update(viewport);

            Assert.That(replaced, Is.True);
            Assert.That(retired.Parent, Is.Null);
            Assert.That(retired.IsAttached, Is.False);
            Assert.That(retired.IsHovered, Is.False);
            Assert.That(replacement.IsHovered, Is.True);
            Assert.That(Layout(root, replacement).BorderBox.Width, Is.GreaterThan(originalBounds.Width),
                "The replacement is measured from its new tree and style after hover publication.");
            ControlFrame frame = coordinator.Capture();
            Assert.That(frame.DrawOrder.Any(item => ReferenceEquals(item.Origin, retired)), Is.False);
            Assert.That(frame.DrawOrder.Any(item => ReferenceEquals(item.Origin, replacement)), Is.True);

            int retiredClicks = 0, replacementClicks = 0;
            retired.Click += (_, _) => retiredClicks++;
            replacement.Click += (_, _) => replacementClicks++;
            LogicalBounds replacementBounds = Layout(root, replacement).BorderBox;
            double x = replacementBounds.X + replacementBounds.Width / 2;
            double y = replacementBounds.Y + replacementBounds.Height / 2;
            coordinator.PointerMoved(-1, -1);
            Assert.That(replacement.IsHovered, Is.False);
            coordinator.PointerMoved(x, y);
            Assert.That(replacement.IsHovered, Is.True);
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
            Assert.That(retiredClicks, Is.Zero);
            Assert.That(replacementClicks, Is.EqualTo(1));
        }
    }

    [Test]
    public void Changing_a_second_label_uses_full_layout_and_keeps_first_local_text()
    {
        var fixture = CreateFixture();
        int secondLabelPrepareCount = 0;
        PlainTextPreparer prepare = (text, family, size, width, weight) =>
        {
            if (text == "second label changed") secondLabelPrepareCount++;
            return MakePreparedText(text, size, width);
        };
        using var coordinator = new ControlCoordinator(fixture.Root, static () => { }, prepare);
        var viewport = new LogicalBounds(0, 0, 200, 120);
        coordinator.Update(viewport);

        fixture.Label.Text = "wrap this label across lines";
        coordinator.Update(viewport);
        Assert.That(coordinator.LocalLabelPrepareCount, Is.EqualTo(1));
        long fullBeforeSecondChange = coordinator.FullBlockCalculationCount;

        fixture.Sibling.Text = "second label changed";
        coordinator.Update(viewport);

        ControlFrame frame = coordinator.Capture();
        PreparedTextLayout[] layouts = frame.Controls.Where(control => control.Drawing is PreparedLabelDrawing)
            .Select(control => ((PreparedLabelDrawing)control.Drawing!).Layout).ToArray();
        Assert.That(layouts, Has.Length.EqualTo(2));
        Assert.That(layouts[0].Lines, Has.Count.EqualTo(2));
        Assert.That(layouts[1].Lines, Has.Count.EqualTo(2));
        Assert.That(secondLabelPrepareCount, Is.EqualTo(1));
        Assert.That(coordinator.LocalLabelPrepareCount, Is.EqualTo(1));
        Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(fullBeforeSecondChange + 1));
    }

    private static (UiRoot Root, Label Label, Label Sibling, UiElement Scroll, Button HitTarget) CreateFixture(double labelHeight = 40)
    {
        var root = new UiRoot();
        var label = new Label { Text = "short" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(labelHeight));
        var sibling = new Label { Text = "sibling" };
        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        sibling.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(18));
        var scroll = new UiElement();
        scroll.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        scroll.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(25));
        scroll.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var tallContent = new UiElement();
        tallContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        tallContent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        content.Add(tallContent);
        scroll.Add(content);
        var hitTarget = new Button("hit");
        hitTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        hitTarget.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        hitTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.Add(label);
        root.Add(sibling);
        root.Add(scroll);
        root.Add(hitTarget);
        return (root, label, sibling, scroll, hitTarget);
    }

    private static Button CreateHoverButton(string caption)
    {
        var button = new Button(caption);
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        return button;
    }

    private static PreparedTextLayout PrepareText(string text, string? family, double size, double width, FontWeight weight = FontWeight.Normal) =>
        MakePreparedText(text, size, width);

    private static PreparedTextLayout MakePreparedText(string text, double size, double width)
    {
        int lineCount = text.Contains("overflow", StringComparison.Ordinal) ? 4 : text.Length > 10 ? 2 : 1;
        var lines = new PreparedTextLine[lineCount];
        for (int line = 0; line < lineCount; line++)
        {
            var glyphs = Enumerable.Range(0, Math.Min(8, Math.Max(1, text.Length / lineCount)))
                .Select(index => new PreparedGlyph((uint)(index + 1), 4, 0, 0, 0)).ToArray();
            lines[line] = new PreparedTextLine(10 + line * 14, glyphs, 14);
        }
        return new PreparedTextLayout(size, width, lineCount * 14, lines);
    }

    private static PreparedLabelDrawing PreparedLabel(ControlFrame frame, Label label)
    {
        Assert.That(frame.Controls.Count(control => control.Drawing is PreparedLabelDrawing), Is.GreaterThanOrEqualTo(1));
        return (PreparedLabelDrawing)frame.Controls.First(control => control.Drawing is PreparedLabelDrawing).Drawing!;
    }

    private static LayoutBox Layout(UiRoot root, UiElement element)
    {
        Assert.That(root.TryGetLayout(element, out LayoutBox box), Is.True);
        return box;
    }
}
