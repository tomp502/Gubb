using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using System.Runtime.CompilerServices;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class ControlDrawingReplayTests
{
    private sealed class PlainKeyboardCard : UiElement
    {
        internal PlainKeyboardCard()
        {
            IsClickable = true;
            KeyboardActivation = true;
        }
    }

    [Test]
    public void ToolbarInheritsNoWrapAcrossWidthsAndKeepsNormalLabelAndTextBoxValue()
    {
        using var root = new UiRoot();
        var toolbar = new UiElement();
        toolbar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        toolbar.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        toolbar.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.NoWrap);
        toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(110));
        toolbar.LocalStyle.Set(StyleProperties.WhiteSpace, WhiteSpaceMode.NoWrap);
        var button = new Button("Save changes");
        var toggle = new ToggleButton("Keep open");
        var dropDown = new DropDownList([new DropDownOption("All items", "all")], selectedIndex: 0);
        var link = new LinkLabel("Open details");
        var textBox = new TextBox { Text = "a value with spaces" };
        var label = new Label { Text = "A label that can wrap" };
        label.LocalStyle.Set(StyleProperties.WhiteSpace, WhiteSpaceMode.Normal);
        Control[] controls = [button, toggle, dropDown, link, textBox, label];
        foreach (Control control in controls)
        {
            control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(70));
            control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            control.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
            control.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
            control.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Auto);
            toolbar.AddChild(control);
        }
        root.AddChild(toolbar);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 600, 200);

        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(toolbar, out LayoutBox narrowToolbar), Is.True);
        Assert.That(root.TryGetLayoutBounds(button, out LayoutBox narrowButton), Is.True);
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.WhiteSpace, out EffectiveStyle<WhiteSpaceMode> buttonWhiteSpace), Is.True);
        Assert.That(buttonWhiteSpace.Value, Is.EqualTo(WhiteSpaceMode.NoWrap));
        Assert.That(label.TryGetEffectiveStyle(StyleProperties.WhiteSpace, out EffectiveStyle<WhiteSpaceMode> labelWhiteSpace), Is.True);
        Assert.That(labelWhiteSpace.Value, Is.EqualTo(WhiteSpaceMode.Normal));
        using (ControlFrame frame = coordinator.Capture())
        {
            Assert.That(frame.DrawOrder.Any(entry => ReferenceEquals(entry.Origin, button) &&
                entry.Drawing is ButtonDrawing { Caption: "Save changes" }), Is.True);
            Assert.That(frame.DrawOrder.Any(entry => ReferenceEquals(entry.Origin, dropDown)), Is.True);
            Assert.That(frame.DrawOrder.Any(entry => ReferenceEquals(entry.Origin, link)), Is.True);
            Assert.That(frame.DrawOrder.Any(entry => ReferenceEquals(entry.Origin, label) &&
                entry.Drawing is LabelDrawing { Text: "A label that can wrap" }), Is.True);
        }

        Assert.That(textBox.Text, Is.EqualTo("a value with spaces"));
        toolbar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(260));
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(toolbar, out LayoutBox wideToolbar), Is.True);
        Assert.That(root.TryGetLayoutBounds(button, out LayoutBox wideButton), Is.True);
        Assert.That(wideToolbar.BorderBox.Width, Is.GreaterThan(narrowToolbar.BorderBox.Width));
        Assert.That(wideButton.BorderBox.Width, Is.EqualTo(narrowButton.BorderBox.Width));
        using (ControlFrame frame = coordinator.Capture())
        {
            Assert.That(frame.DrawOrder.Any(entry => ReferenceEquals(entry.Origin, button) &&
                entry.Drawing is ButtonDrawing { Caption: "Save changes" }), Is.True);
        }
        Assert.That(textBox.Text, Is.EqualTo("a value with spaces"));

        toolbar.LocalStyle.Set(StyleProperties.WhiteSpace, WhiteSpaceMode.Pre);
        Assert.That(() => coordinator.Update(viewport), Throws.TypeOf<LayoutValidationException>());
    }

    private static readonly RgbColor Ink = new(12, 34, 56);
    private static readonly RgbColor Track = new(70, 80, 90);
    private static readonly RgbaColor ForegroundInk = new(12, 34, 56, 255);

    [Test]
    public void LabelReusesOnlyMatchingPreparedDrawingsAndKeepsEarlierFramesReplayable()
    {
        using var root = new UiRoot();
        var label = new Label { Text = "first" };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        label.Foreground = ForegroundInk;
        root.AddChild(label);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 100, 30);
        coordinator.Update(viewport);

        var capture = new ControlDrawingCaptureContext(PreparedText: PreparedLabelLayout("first"));
        var first = (PreparedLabelDrawing)label.CaptureDrawing(capture);
        Assert.That(label.CaptureDrawing(capture), Is.SameAs(first));

        var bounds = new LogicalBounds(0, 0, 80, 20);
        using var earlierFrame = new ControlFrame([new CapturedControl(first, bounds, bounds, null, false, bounds, label)]);
        label.Text = "second";
        var updated = new ControlDrawingCaptureContext(PreparedText: PreparedLabelLayout("second"));
        var second = label.CaptureDrawing(updated);
        Assert.That(second, Is.Not.SameAs(first));

        label.Foreground = new RgbaColor(33, 34, 35, 255);
        coordinator.Update(viewport);
        var changedForeground = label.CaptureDrawing(updated);
        Assert.That(changedForeground, Is.Not.SameAs(second));

        label.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(1, 2, 3, 255));
        coordinator.Update(viewport);
        var changedBackground = label.CaptureDrawing(updated);
        Assert.That(changedBackground, Is.Not.SameAs(changedForeground));

        label.LocalStyle.Set(StyleProperties.TextAlign, TextAlignment.Right);
        coordinator.Update(viewport);
        var changedAlignment = label.CaptureDrawing(updated);
        Assert.That(changedAlignment, Is.Not.SameAs(changedBackground));

        var separateDecoration = updated with { SeparateBlockDecoration = true };
        var separateFirst = (PreparedLabelDrawing)label.CaptureDrawing(separateDecoration);
        Assert.That(separateFirst.BackgroundColor, Is.Null);

        label.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)new RgbaColor(4, 5, 6, 255));
        coordinator.Update(viewport);
        Assert.That(label.CaptureDrawing(separateDecoration), Is.SameAs(separateFirst));

        var replay = new RecordingContext(allowPreparedText: true);
        earlierFrame.Draw(replay, bounds);
        Assert.That(replay.Texts.Single().Text, Is.EqualTo("first"));
        Assert.That(replay.TextForegrounds.Single(), Is.EqualTo(ForegroundInk));
    }

    [Test]
    public void LabelPreparedDrawingCacheDoesNotRetainItsLayout()
    {
        (Label label, WeakReference<PreparedTextLayout> layout) = CaptureLabelLayout();

        GC.Collect();

        Assert.That(layout.TryGetTarget(out _), Is.False,
            "The label's weak drawing slot must not keep its prepared layout alive.");
        GC.KeepAlive(label);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Label Label, WeakReference<PreparedTextLayout> Layout) CaptureLabelLayout()
    {
        var label = new Label { Text = "retained layout" };
        PreparedTextLayout layout = PreparedLabelLayout("retained layout");
        label.CaptureDrawing(new ControlDrawingCaptureContext(PreparedText: layout));
        return (label, new WeakReference<PreparedTextLayout>(layout));
    }

    private static PreparedTextLayout PreparedLabelLayout(string text)
    {
        PreparedGlyph[] glyphs = text.Select((character, index) =>
            new PreparedGlyph(character, 6, 0, 0, 0, SourceCluster: index, LogicalFontSize: 12)).ToArray();
        return new PreparedTextLayout(12, 80, 16, [new PreparedTextLine(12, glyphs, 16)]);
    }

    [Test]
    public void OrdinaryEntriesDoNotAllocatePerEntryWhenDamageMissesTheFrame()
    {
        const int smallBatchSize = 4;
        const int largeBatchSize = 32;
        var viewport = new LogicalBounds(0, 0, 200, 20);

        ControlFrame CreateFrame(int entryCount)
        {
            var entries = new CapturedControl[entryCount];
            for (int index = 0; index < entries.Length; index++)
            {
                var bounds = new LogicalBounds(index * 5, 2, 4, 12);
                entries[index] = new CapturedControl(new RectangleDrawing(ForegroundInk), bounds,
                    new LogicalBounds(0, 0, bounds.Width, bounds.Height), null, false, viewport);
            }

            return new ControlFrame(entries);
        }

        using ControlFrame smallFrame = CreateFrame(smallBatchSize);
        using ControlFrame largeFrame = CreateFrame(largeBatchSize);
        var context = new RecordingContext();
        var damage = new LogicalBounds(300, 300, 10, 10);

        for (int iteration = 0; iteration < 8; iteration++)
        {
            smallFrame.DrawClipped(context, viewport, 0, 0, damage);
            largeFrame.DrawClipped(context, viewport, 0, 0, damage);
        }

        long smallReplayBytes = MeasureReplayBytes(smallFrame, context, viewport, damage);
        long largeReplayBytes = MeasureReplayBytes(largeFrame, context, viewport, damage);

        Assert.That(largeReplayBytes, Is.EqualTo(smallReplayBytes),
            "Replay allocation should stay fixed when a larger batch adds ordinary entries outside damage.");
    }

    [Test]
    public void DisposedPresentationFramesReuseTheirDrawOrderStorage()
    {
        const int visibleEntryCount = 256;
        const int captureCount = 8;
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        for (int index = 0; index < visibleEntryCount; index++)
        {
            var control = new PresentationAllocationControl();
            SetPresentationBlock(control, 2);
            root.AddChild(control);
        }

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 200, visibleEntryCount * 2));
        using (ControlFrame warmup = coordinator.CaptureForPresentation())
            Assert.That(warmup.DrawOrder.Count, Is.EqualTo(visibleEntryCount));

        long disposedFrameBytes = MeasureCaptures(disposeFrames: true);
        long retainedFrameBytes = MeasureCaptures(disposeFrames: false);
        long expectedListStorage = (long)captureCount * visibleEntryCount *
            System.Runtime.CompilerServices.Unsafe.SizeOf<CapturedControl>();

        Assert.That(retainedFrameBytes - disposedFrameBytes, Is.GreaterThan(expectedListStorage / 2),
            "Disposing each frame should let the next presentation capture reuse its cleared draw-order list.");

        long MeasureCaptures(bool disposeFrames)
        {
            var retained = disposeFrames ? null : new List<ControlFrame>(captureCount);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < captureCount; index++)
            {
                ControlFrame frame = coordinator.CaptureForPresentation();
                if (disposeFrames) frame.Dispose();
                else retained!.Add(frame);
            }

            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (retained is not null)
                foreach (ControlFrame frame in retained) frame.Dispose();
            return bytes;
        }

    }

    private static long MeasureReplayBytes(ControlFrame frame, IControlDrawingContext context, LogicalBounds viewport,
        LogicalBounds damage)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        frame.DrawClipped(context, viewport, 0, 0, damage);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Test]
    public void OpacityReplayGroupsNestedDescendantsOnceAndKeepsEndpointsDirect()
    {
        var outer = new UiElement();
        var inner = new UiElement();
        var outerGroup = new CapturedOpacityGroup(outer, 0.5);
        var innerGroup = new CapturedOpacityGroup(inner, 0.25);
        LogicalBounds viewport = new(0, 0, 20, 12);
        var frame = new ControlFrame([
            new CapturedControl(new RectangleDrawing(ForegroundInk), new LogicalBounds(1, 2, 4, 4),
                new LogicalBounds(0, 0, 4, 4), null, false, viewport, OpacityGroups: [outerGroup]),
            new CapturedControl(new RectangleDrawing(ForegroundInk), new LogicalBounds(4, 2, 3, 4),
                new LogicalBounds(0, 0, 3, 4), null, false, viewport, OpacityGroups: [outerGroup, innerGroup]),
            new CapturedControl(new RectangleDrawing(ForegroundInk), new LogicalBounds(7, 2, 2, 4),
                new LogicalBounds(0, 0, 2, 4), null, false, viewport, OpacityGroups: [outerGroup])
        ]);
        var context = new RecordingContext();

        frame.Draw(context, viewport);

        Assert.That(context.OpacityGroups, Is.EqualTo(new[]
        {
            (new LogicalBounds(1, 2, 8, 4), 0.5),
            (new LogicalBounds(4, 2, 3, 4), 0.25)
        }));
        Assert.That(context.Fills, Has.Count.EqualTo(3));

        var zeroFrame = new ControlFrame([new CapturedControl(new RectangleDrawing(ForegroundInk),
            new LogicalBounds(1, 2, 4, 4), new LogicalBounds(0, 0, 4, 4), null, false, viewport,
            OpacityGroups: [new CapturedOpacityGroup(outer, 0)])]);
        var zeroContext = new RecordingContext();
        zeroFrame.Draw(zeroContext, viewport);
        Assert.That(zeroContext.Fills, Is.Empty);
        Assert.That(zeroContext.OpacityGroups, Is.Empty);

        var directFrame = new ControlFrame([new CapturedControl(new RectangleDrawing(ForegroundInk),
            new LogicalBounds(1, 2, 4, 4), new LogicalBounds(0, 0, 4, 4), null, false, viewport)]);
        var directContext = new RecordingContext();
        directFrame.Draw(directContext, viewport);
        Assert.That(directContext.Fills, Has.Count.EqualTo(1));
        Assert.That(directContext.OpacityGroups, Is.Empty);
        Assert.That(directContext.Transforms, Is.Empty);
    }

    [Test]
    public void BlurReplayKeepsFilterSupportAndIsolatesOpacityAncestorsWithBackdropDescendants()
    {
        var outer = new UiElement();
        var panel = new UiElement();
        LogicalBounds viewport = new(0, 0, 20, 12);
        RoundedBoxContour panelContour = RoundedBoxContour.FromUniformRadius(
            new LogicalBounds(4, 2, 5, 5), 2);
        var frame = new ControlFrame([new CapturedControl(new RectangleDrawing(ForegroundInk),
            new LogicalBounds(-4, 2, 2, 4), new LogicalBounds(0, 0, 2, 4), null, false,
            new LogicalBounds(-20, -20, 60, 60),
            OpacityGroups:
            [
                new CapturedOpacityGroup(outer, 0.5),
                new CapturedOpacityGroup(panel, 1, FilterX: 2, BackdropX: 2, Panel: panelContour, Clip: viewport)
            ])]);
        var context = new RecordingContext();

        frame.Draw(context, viewport);

        Assert.That(context.BlurGroups.Select(group => group.Opacity), Is.EqualTo(new[] { 0.5, 1, 1 }));
        Assert.That(context.BlurGroups[1].Panel, Is.EqualTo(panelContour));
        Assert.That(context.BlurGroups[1].BackdropX, Is.EqualTo(2));
        Assert.That(context.BlurGroups[1].FilterX, Is.Zero,
            "Backdrop sampling and foreground filtering use separate groups so their source areas can differ.");
        Assert.That(context.BlurGroups[2].FilterX, Is.EqualTo(2));
        Assert.That(context.BlurGroups[2].SourceBounds, Is.Not.Null);
        Assert.That(context.Fills, Has.Count.EqualTo(1),
            "A source outside the viewport must still replay when its filter support reaches visible pixels.");

        var zeroFilter = new ControlFrame([new CapturedControl(new RectangleDrawing(ForegroundInk),
            new LogicalBounds(1, 2, 2, 4), new LogicalBounds(0, 0, 2, 4), null, false, viewport,
            OpacityGroups: [new CapturedOpacityGroup(panel, 1, FilterX: 0, Clip: viewport)])]);
        var zeroContext = new RecordingContext();
        zeroFilter.Draw(zeroContext, viewport);
        Assert.That(zeroContext.BlurGroups, Is.Empty);
        Assert.That(zeroContext.Fills, Has.Count.EqualTo(1),
            "An explicitly zero filter keeps the control's pixels and does not request sampling.");
    }

    [Test]
    public void ForegroundFilterCapturesControlContentBeyondTheHostEdge()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var panel = new UiElement();
        panel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        panel.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(30));
        panel.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        panel.LocalStyle.Set(StyleProperties.FilterBlur, 4d);
        var child = new Button("edge");
        child.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        child.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(28));
        child.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(2));
        child.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(10));
        child.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(12));
        panel.AddChild(child);
        root.AddChild(panel);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 30, 20);
        coordinator.Update(viewport);
        using ControlFrame frame = coordinator.Capture();
        var context = new RecordingContext();
        frame.Draw(context, viewport);

        Assert.That(context.BlurGroups, Has.Count.EqualTo(1));
        CapturedControl content = frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, child));
        Assert.That(content.Bounds.Right, Is.GreaterThan(viewport.Right));
        BlurGroup group = context.BlurGroups.Single();
        Assert.That(group.Bounds.Right, Is.EqualTo(viewport.Right));
        Assert.That(group.SourceBounds, Is.Not.Null);
        Assert.That(group.SourceBounds!.Value.Right, Is.EqualTo(42));
        Assert.That(content.Clip.Right, Is.EqualTo(group.SourceBounds.Value.Right),
            "The child must supply pixels up to the blur sampling edge beyond the viewport.");
    }

    [Test]
    public void TransparentBackdropPanelUsesProjectedAreaWithoutChangingHitsOrZeroAndRemovedPixels()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var container = new UiElement();
        container.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        container.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        container.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        container.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        var button = new Button("Text behind panel");
        button.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        button.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(0));
        button.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(0));
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(60));
        var panel = new UiElement();
        panel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        panel.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        panel.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(18));
        panel.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(9));
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(78));
        panel.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        panel.LocalStyle.Set(StyleProperties.BorderTopLeftRadius, 7d);
        panel.LocalStyle.Set(StyleProperties.BorderTopRightRadius, 3d);
        panel.LocalStyle.Set(StyleProperties.BorderBottomRightRadius, 5d);
        panel.LocalStyle.Set(StyleProperties.BorderBottomLeftRadius, 2d);
        panel.LocalStyle.Set(StyleProperties.BackdropFilterBlur, 3d);
        container.AddChild(button);
        container.AddChild(panel);
        root.AddChild(container);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 120, 60);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(panel, out LayoutBox initialPanelBox), Is.True);
        Assert.That(coordinator.TryGetPointerHit(25, 20, out Control? initialHit), Is.True);
        Assert.That(initialHit, Is.SameAs(button));

        (BlurGroup Group, RecordingContext Context) DrawCurrent()
        {
            using ControlFrame frame = coordinator.Capture();
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            Assert.That(context.BlurGroups, Has.Count.EqualTo(1));
            return (context.BlurGroups[0], context);
        }

        (BlurGroup blurGroup, RecordingContext backdropContext) = DrawCurrent();
        Assert.That(blurGroup.Panel.Bounds, Is.EqualTo(initialPanelBox.BorderBox));
        Assert.That(blurGroup.Panel.TopLeft.Horizontal, Is.EqualTo(7));
        Assert.That(blurGroup.Panel.TopRight.Horizontal, Is.EqualTo(3));
        Assert.That(blurGroup.Panel.BottomRight.Horizontal, Is.EqualTo(5));
        Assert.That(blurGroup.Panel.BottomLeft.Horizontal, Is.EqualTo(2));
        Assert.That(blurGroup.BackdropX, Is.EqualTo(3));
        Assert.That(coordinator.TryGetPointerHit(25, 20, out Control? backdropHit), Is.True);
        Assert.That(backdropHit, Is.SameAs(initialHit));

        panel.LocalStyle.Set(StyleProperties.BackdropFilterBlur, 0d);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(panel, out LayoutBox zeroPanelBox), Is.True);
        Assert.That(zeroPanelBox, Is.EqualTo(initialPanelBox));
        using (ControlFrame zeroFrame = coordinator.Capture())
        {
            var zeroContext = new RecordingContext();
            zeroFrame.Draw(zeroContext, viewport);
            Assert.That(zeroContext.BlurGroups, Is.Empty);
            Assert.That(zeroContext.Fills, Is.EqualTo(backdropContext.Fills));
            Assert.That(zeroContext.Texts, Is.EqualTo(backdropContext.Texts));
        }
        Assert.That(coordinator.TryGetPointerHit(25, 20, out Control? zeroHit), Is.True);
        Assert.That(zeroHit, Is.SameAs(initialHit));

        panel.LocalStyle.Set(StyleProperties.BackdropFilterBlur, null);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(panel, out LayoutBox clearedPanelBox), Is.True);
        Assert.That(clearedPanelBox, Is.EqualTo(initialPanelBox));
        using ControlFrame clearedFrame = coordinator.Capture();
        var clearedContext = new RecordingContext();
        clearedFrame.Draw(clearedContext, viewport);
        Assert.That(clearedContext.BlurGroups, Is.Empty);
        Assert.That(clearedContext.Fills, Is.EqualTo(backdropContext.Fills));
        Assert.That(clearedContext.Texts, Is.EqualTo(backdropContext.Texts));
        Assert.That(coordinator.TryGetPointerHit(25, 20, out Control? clearedHit), Is.True);
        Assert.That(clearedHit, Is.SameAs(initialHit));

        foreach ((double ScaleX, double ScaleY, double TopLeft, double TopRight,
            double BottomRight, double BottomLeft) reflection in new[]
        {
            (-1d, 1d, 3d, 7d, 2d, 5d),
            (-1d, -1d, 5d, 2d, 7d, 3d)
        })
        {
            panel.LocalStyle.Set(StyleProperties.Transform, new TransformList(
                TransformOperation.Scale(reflection.ScaleX, reflection.ScaleY)));
            panel.LocalStyle.Set(StyleProperties.BackdropFilterBlur, 3d);
            coordinator.Update(viewport);
            using ControlFrame reflectedFrame = coordinator.Capture();
            var reflectedContext = new RecordingContext();
            reflectedFrame.Draw(reflectedContext, viewport);
            RoundedBoxContour reflectedPanel = reflectedContext.BlurGroups.Single().Panel;
            Assert.That(reflectedPanel.TopLeft.Horizontal, Is.EqualTo(reflection.TopLeft));
            Assert.That(reflectedPanel.TopRight.Horizontal, Is.EqualTo(reflection.TopRight));
            Assert.That(reflectedPanel.BottomRight.Horizontal, Is.EqualTo(reflection.BottomRight));
            Assert.That(reflectedPanel.BottomLeft.Horizontal, Is.EqualTo(reflection.BottomLeft));
        }

        panel.LocalStyle.Set(StyleProperties.Transform, new TransformList(TransformOperation.Scale(2, 1)));
        panel.LocalStyle.Set(StyleProperties.FilterBlur, double.MaxValue);
        coordinator.Update(viewport);
        using ControlFrame largeBlurFrame = coordinator.Capture();
        var largeBlurContext = new RecordingContext();
        largeBlurFrame.Draw(largeBlurContext, viewport);
        Assert.That(largeBlurContext.BlurGroups, Has.Count.EqualTo(2));
        Assert.That(largeBlurContext.BlurGroups[0].BackdropX, Is.EqualTo(6));
        Assert.That(largeBlurContext.BlurGroups[0].BackdropY, Is.EqualTo(3));
        Assert.That(largeBlurContext.BlurGroups[0].FilterX, Is.Zero);
        Assert.That(largeBlurContext.BlurGroups[1].FilterX, Is.EqualTo(double.MaxValue / 3));
        Assert.That(largeBlurContext.BlurGroups[1].BackdropX, Is.Zero);
        Assert.That(double.IsFinite(largeBlurContext.BlurGroups[1].Bounds.Right), Is.True);
    }

    [Test]
    public void ScrolledBackdropPanelUsesDisplayedBoundsAndAncestorViewportClip()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var viewportElement = new UiElement();
        viewportElement.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewportElement.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewportElement.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(70));
        viewportElement.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        content.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        var beforePanel = new UiElement();
        beforePanel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        beforePanel.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var panel = new UiElement();
        panel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        panel.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        panel.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(10));
        panel.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(80));
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(70));
        panel.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        panel.LocalStyle.Set(StyleProperties.BackdropFilterBlur, 4d);
        var afterPanel = new UiElement();
        afterPanel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        afterPanel.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        content.AddChild(beforePanel);
        content.AddChild(panel);
        content.AddChild(afterPanel);
        viewportElement.AddChild(content);
        root.AddChild(viewportElement);

        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, 100, 70);
        coordinator.Update(viewport);
        using ControlFrame initialFrame = coordinator.Capture();
        LogicalBounds initialPanel = initialFrame.DrawOrder
            .SelectMany(entry => entry.OpacityGroups ?? Array.Empty<CapturedOpacityGroup>())
            .Single(group => ReferenceEquals(group.Owner, panel)).Panel.Bounds;
        Assert.That(initialPanel.Y, Is.EqualTo(80));

        viewportElement.ScrollTo(0, 30);
        coordinator.Update(viewport);
        using ControlFrame scrolledFrame = coordinator.Capture();
        var scrolledContext = new RecordingContext();
        scrolledFrame.Draw(scrolledContext, viewport);
        BlurGroup scrolledGroup = scrolledContext.BlurGroups.Single();

        Assert.That(scrolledGroup.Panel.Bounds.Y, Is.EqualTo(initialPanel.Y - 30));
        Assert.That(scrolledGroup.Clip.Bottom, Is.EqualTo(70));
        Assert.That(scrolledGroup.Bounds.Bottom, Is.EqualTo(70));
        Assert.That(scrolledGroup.Bounds.Height, Is.EqualTo(20));
    }

    [Test]
    public void OpacityGroupWithOnlyForcedClippedInkReplaysWithoutAllocatingAGroupSurface()
    {
        var owner = new UiElement();
        var viewport = new LogicalBounds(0, 0, 10, 10);
        var frame = new ControlFrame([
            new CapturedControl(new RectangleDrawing(ForegroundInk), new LogicalBounds(20, 20, 4, 4),
                new LogicalBounds(20, 20, 4, 4), null, true, new LogicalBounds(20, 20, 4, 4),
                OpacityGroups: [new CapturedOpacityGroup(owner, 0.5)])
        ]);
        var context = new RecordingContext();

        frame.Draw(context, viewport);

        Assert.That(context.OpacityGroups, Is.Empty,
            "Fully clipped forced work has no visible pixels and must not allocate a viewport-sized group surface.");
        Assert.That(context.BeginControlCalls, Has.Count.EqualTo(1),
            "ForceDrawWhenOffscreen still replays the clipped control work.");
    }

    [Test]
    public void TransformedCaptureKeepsSourceGeometryAndReplaysVisibleClippedInkInHostSpace()
    {
        using var root = new UiRoot();
        root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var parent = new UiElement();
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        parent.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(20));
        parent.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(10));
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(30));
        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        parent.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Clip);
        parent.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Clip);
        parent.LocalStyle.Set(StyleProperties.Opacity, 0.5);

        var button = new Button("Move in");
        button.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        button.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(35));
        button.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(4));
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(20));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(12));
        button.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(-25))));
        button.LocalStyle.Set(StyleProperties.BoxShadow,
            new BoxShadowList(new BoxShadow(4, 0, 3, 1, new RgbaColor(0, 0, 0, 128))));
        button.LocalStyle.Set(StyleProperties.Outline,
            new OutlineStyle(2, new RgbaColor(220, 40, 120, 255)));
        button.LocalStyle.Set(StyleProperties.OutlineOffset, 2d);
        parent.AddChild(button);
        root.AddChild(parent);

        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, 100, 60);
        coordinator.Update(viewport);
        using ControlFrame frame = coordinator.Capture();

        CapturedControl control = frame.Controls.Single(entry => ReferenceEquals(entry.Origin, button));
        Assert.That(control.Bounds.X, Is.GreaterThan(50), "Capture retains the button's untransformed position.");
        Assert.That(control.Transform, Is.Not.Null);
        Assert.That(control.Transform!.Value.Map(control.Bounds).X, Is.LessThan(control.Bounds.X));
        Assert.That(frame.DrawOrder.Where(entry => ReferenceEquals(entry.Origin, button))
            .All(entry => entry.Transform == control.Transform), Is.True);

        var context = new RecordingContext();
        frame.Draw(context, viewport);

        Assert.That(context.Transforms, Is.Not.Empty,
            "The source button starts outside the parent clip but its translated face enters the viewport.");
        Assert.That(context.Transforms.All(entry => entry.HostClip.X >= 20 && entry.HostClip.Right <= 50), Is.True,
            "Each entry keeps its own clip, bounded by the transformed parent's overflow clip.");
        Assert.That(context.Scopes.Any(scope => scope.Bounds.Width == control.Bounds.Width &&
            scope.Bounds.Height == control.Bounds.Height), Is.True,
            "Replay invokes captured drawing with the original logical dimensions.");
        Assert.That(context.OpacityGroups, Has.Count.EqualTo(1));
        LogicalBounds[] visibleInk = context.Transforms.Select(item =>
                item.Transform.Map(item.SourceInk).Intersect(item.HostClip).Intersect(viewport))
            .Where(bounds => bounds.Width > 0 && bounds.Height > 0).ToArray();
        LogicalBounds expectedOpacityBounds = new(visibleInk.Min(bounds => bounds.X),
            visibleInk.Min(bounds => bounds.Y), visibleInk.Max(bounds => bounds.Right) - visibleInk.Min(bounds => bounds.X),
            visibleInk.Max(bounds => bounds.Bottom) - visibleInk.Min(bounds => bounds.Y));
        Assert.That(context.OpacityGroups[0].Bounds, Is.EqualTo(expectedOpacityBounds),
            "Opacity groups use the projected shadow and outline ink, clipped in host space.");
        Assert.That(context.Transforms.Select(item => item.HostClip).Distinct().Count(), Is.GreaterThan(1),
            "The face, shadow decoration and outline retain their individual clips.");

        var singular = new ControlFrame([
            new CapturedControl(new RectangleDrawing(ForegroundInk), new LogicalBounds(3, 4, 10, 8),
                new LogicalBounds(0, 0, 10, 8), null, false, viewport,
                Transform: new DisplayTransform(0, 1, 0, 0))
        ]);
        var singularContext = new RecordingContext();
        singular.Draw(singularContext, viewport);
        Assert.That(singularContext.Transforms, Is.Empty, "A zero scale has no inverse and must not replay ink.");
    }

    [Test]
    public void Plain_block_fill_keeps_padded_bounds_transform_clip_opacity_and_captured_colour()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var parent = new UiElement();
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(30));
        parent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        parent.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Clip);
        parent.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Clip);
        parent.LocalStyle.Set(StyleProperties.Opacity, 0.5);
        var fill = new UiElement();
        fill.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        fill.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        fill.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        fill.LocalStyle.Set(LayoutProperties.PaddingLeft, 6d);
        fill.LocalStyle.Set(LayoutProperties.PaddingRight, 6d);
        fill.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(18, 52, 86, 128));
        fill.LocalStyle.Set(StyleProperties.Transform,
            new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(-10))));
        parent.AddChild(fill);
        root.AddChild(parent);

        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, 100, 60);
        coordinator.Update(viewport);
        using ControlFrame originalFrame = coordinator.Capture();
        CapturedControl original = originalFrame.DrawOrder.Single(item =>
            item.Drawing is RectangleDrawing drawing && drawing.Colour == new RgbaColor(18, 52, 86, 128));
        Assert.That(root.TryGetLayoutBounds(fill, out LayoutBox layout), Is.True);
        Assert.That(original.Bounds, Is.EqualTo(layout.BorderBox));
        Assert.That(original.ContentBounds, Is.EqualTo(new LogicalBounds(0, 0, layout.BorderBox.Width, layout.BorderBox.Height)));
        Assert.That(original.Decoration, Is.Null);
        Assert.That(original.Transform, Is.Not.Null);
        Assert.That(original.Transform!.Value.Map(original.Clip).Right, Is.LessThanOrEqualTo(30));
        Assert.That(original.OpacityGroups, Has.Count.EqualTo(1));

        fill.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(180, 120, 60, 255));
        coordinator.Update(viewport);
        using ControlFrame changedFrame = coordinator.Capture();
        Assert.That(changedFrame.DrawOrder.Any(item => item.Drawing is RectangleDrawing drawing &&
            drawing.Colour == new RgbaColor(180, 120, 60, 255)), Is.True);
        Assert.That(original.Drawing, Is.EqualTo(new RectangleDrawing(new RgbaColor(18, 52, 86, 128))));

        var context = new RecordingContext();
        originalFrame.Draw(context, viewport);
        Assert.That(context.RgbaFills.Count(item => item.Colour == new RgbaColor(18, 52, 86, 128)), Is.EqualTo(1),
            "An already captured frame replays its original fill after the element changes colour.");
    }

    [Test]
    public void Empty_button_does_not_keep_an_empty_box_decoration()
    {
        var button = new Button();

        Assert.That(DrawingStyleCapture.CaptureBoxDecoration(button), Is.Null);
    }

    [Test]
    public void Alpha_gradients_keep_the_unpremultiplied_hue_and_opaque_midpoint()
    {
        var fade = new CssGradient(
        [
            new(0, new RgbaColor(255, 0, 0, 0)),
            new(1, new RgbaColor(0, 0, 255, 255))
        ]);
        var fadeContext = new RecordingContext();

        GradientPainter.Draw(fadeContext, fade, 0, 0, 10, 1, 0);

        Assert.That(fadeContext.RgbaFills.Single().Colour, Is.EqualTo(new RgbaColor(0, 0, 255, 128)),
            "Premultiplied interpolation must not darken the visible hue as a transparent stop fades in.");

        var opaque = new CssGradient(
        [
            new(0, new RgbaColor(1, 1, 1, 255)),
            new(1, new RgbaColor(32, 64, 96, 255))
        ]);
        var opaqueContext = new RecordingContext();

        GradientPainter.Draw(opaqueContext, opaque, 0, 0, 10, 1, 0);

        Assert.That(opaqueContext.RgbaFills.Single().Colour, Is.EqualTo(new RgbaColor(17, 33, 49, 255)),
            "Opaque channels retain the existing byte-space midpoint rounding.");
    }

    [Test]
    public void Non_vertical_gradients_use_device_pixels_geometry_and_the_full_clip_anchor()
    {
        var blackToWhite = new[]
        {
            new CssGradientStop(0, new RgbaColor(0, 0, 0, 255)),
            new CssGradientStop(1, new RgbaColor(255, 255, 255, 255))
        };
        var keywordContext = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        var angleContext = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        GradientPainter.Draw(keywordContext, new CssGradient(CssGradientKind.ToTopRight, blackToWhite),
            0, 0, 20, 6, 0);
        GradientPainter.Draw(angleContext, CssGradient.Linear(45, blackToWhite), 0, 0, 20, 6, 0);

        DecodedRasterImage keyword = keywordContext.Images.Single().Source;
        DecodedRasterImage angle = angleContext.Images.Single().Source;
        Assert.That(RasterPixel(keyword, 0, 0).R, Is.Not.EqualTo(RasterPixel(angle, 0, 0).R),
            "A non-square corner keyword uses its diagonal vector, which differs from a 45 degree angle.");

        var circleContext = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        var ellipseContext = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        GradientPainter.Draw(circleContext, new CssGradient(CssGradientKind.Circle, .25, .75, blackToWhite),
            0, 0, 20, 6, 0);
        GradientPainter.Draw(ellipseContext, new CssGradient(CssGradientKind.Ellipse, .25, .75, blackToWhite),
            0, 0, 20, 6, 0);
        Assert.That(RasterPixel(circleContext.Images.Single().Source, 19, 0).R,
            Is.Not.EqualTo(RasterPixel(ellipseContext.Images.Single().Source, 19, 0).R),
            "An off-centre circle and ellipse use their distinct farthest-corner radii.");

        var alphaStops = new[]
        {
            new CssGradientStop(0, new RgbaColor(255, 0, 0, 0)),
            new CssGradientStop(1, new RgbaColor(0, 0, 255, 255))
        };
        var alphaContext = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        GradientPainter.Draw(alphaContext, CssGradient.Linear(90, alphaStops), 0, 0, 9, 1, 0);
        Assert.That(RasterPixel(alphaContext.Images.Single().Source, 4, 0), Is.EqualTo(new RgbaColor(0, 0, 255, 128)),
            "A transparent coloured stop keeps its visible hue during premultiplied interpolation.");

        var wholeContext = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        var clippedContext = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        CssGradient clippedGradient = CssGradient.Linear(90, blackToWhite);
        GradientPainter.Draw(wholeContext, clippedGradient, 0, 0, 12, 4, 0);
        GradientPainter.Draw(clippedContext, clippedGradient, 0, 0, 12, 4, 0,
            clip: new LogicalBounds(3, 1, 6, 2));

        DecodedRasterImage whole = wholeContext.Images.Single().Source;
        DecodedRasterImage clipped = clippedContext.Images.Single().Source;
        Assert.That((clipped.Width, clipped.Height), Is.EqualTo((6, 2)));
        Assert.That(RasterPixel(clipped, 0, 0), Is.EqualTo(RasterPixel(whole, 3, 1)),
            "Clipping changes the emitted tile bounds, not the gradient anchor or sampled colour.");
        Assert.That(RasterPixel(clipped, 5, 1), Is.EqualTo(RasterPixel(whole, 8, 2)));
    }

    [Test]
    public void Small_gradient_rasters_reuse_only_matching_visible_tiles()
    {
        CssGradient gradient = CssGradient.Linear(90,
        [
            new(0, new RgbaColor(20, 40, 60, 255)),
            new(1, new RgbaColor(200, 220, 240, 255))
        ]);
        var first = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        var repeated = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        GradientPainter.Draw(first, gradient, 10, 20, 12, 8, 0);
        GradientPainter.Draw(repeated, gradient, 10, 20, 12, 8, 0);

        Assert.That(repeated.Images.Single().Source, Is.SameAs(first.Images.Single().Source));

        var clipped = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        GradientPainter.Draw(clipped, gradient, 10, 20, 12, 8, 0,
            clip: new LogicalBounds(12, 21, 6, 5));
        Assert.That(clipped.Images.Single().Source, Is.Not.SameAs(first.Images.Single().Source));
        Assert.That(clipped.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(12, 21, 6, 5)));

        var scaled = new RecordingContext(pixelScale: 2) { SupportsRasterImages = true };
        GradientPainter.Draw(scaled, gradient, 10, 20, 12, 8, 0);
        Assert.That(scaled.Images.Single().Source, Is.Not.SameAs(first.Images.Single().Source));

        var changedStyle = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        GradientPainter.Draw(changedStyle, CssGradient.Linear(90,
        [
            new(0, new RgbaColor(20, 40, 60, 255)),
            new(1, new RgbaColor(200, 20, 40, 255))
        ]), 10, 20, 12, 8, 0);
        Assert.That(changedStyle.Images.Single().Source, Is.Not.SameAs(first.Images.Single().Source));
    }

    [Test]
    public void Small_shadow_rasters_reuse_matching_contours_and_use_the_current_destination_origin()
    {
        var shadow = new BoxShadow(2, 1, 2, 1, new RgbaColor(20, 40, 60, 180));
        var decoration = new CapturedBoxDecoration(null, default, default, default, default, 2, new BoxShadowList(shadow));
        var first = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        var repeated = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        var bounds = new LogicalBounds(10, 20, 12, 8);
        BoxShadowPainter.Draw(first, bounds, decoration, new LogicalBounds(0, 0, 100, 100), inset: false);
        BoxShadowPainter.Draw(repeated, bounds, decoration, new LogicalBounds(0, 0, 100, 100),
            inset: false, outputOriginX: 3, outputOriginY: 4);

        Assert.That(repeated.Images.Single().Source, Is.SameAs(first.Images.Single().Source));
        Assert.That(repeated.Images.Single().Bounds,
            Is.EqualTo(new LogicalBounds(first.Images.Single().Bounds.X - 3, first.Images.Single().Bounds.Y - 4,
                first.Images.Single().Bounds.Width, first.Images.Single().Bounds.Height)));

        var clipped = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        BoxShadowPainter.Draw(clipped, bounds, decoration, new LogicalBounds(23, 21, 5, 5), inset: false);
        Assert.That(clipped.Images.Single().Source, Is.Not.SameAs(first.Images.Single().Source));

        var scaled = new RecordingContext(pixelScale: 2) { SupportsRasterImages = true };
        BoxShadowPainter.Draw(scaled, bounds, decoration, new LogicalBounds(0, 0, 100, 100), inset: false);
        Assert.That(scaled.Images.Single().Source, Is.Not.SameAs(first.Images.Single().Source));

        var changedStyle = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        var changedShadow = new BoxShadow(2, 1, 2, 1, new RgbaColor(200, 20, 40, 180));
        BoxShadowPainter.Draw(changedStyle, bounds,
            new CapturedBoxDecoration(null, default, default, default, default, 2, new BoxShadowList(changedShadow)),
            new LogicalBounds(0, 0, 100, 100), inset: false);
        Assert.That(changedStyle.Images.Single().Source, Is.Not.SameAs(first.Images.Single().Source));
    }

    [Test]
    public void Shadow_lists_union_outer_ink_and_paint_each_group_in_css_order()
    {
        static RgbColor PaintedColour(DecodedRasterImage image)
        {
            byte[] pixel = image.RgbaPixels.ToArray().Chunk(4).First(value => value[3] > 0);
            return new RgbColor(pixel[0], pixel[1], pixel[2]);
        }

        LogicalBounds bounds = new(10, 10, 40, 30);
        LogicalBounds viewport = new(0, 0, 70, 60);
        RgbColor outerTop = new(220, 20, 30);
        RgbColor outerBack = new(220, 180, 20);
        RgbColor insetTop = new(20, 80, 220);
        RgbColor insetBack = new(20, 180, 80);
        var shadows = new BoxShadowList([
            new BoxShadow(-10, 0, 2, 0, new RgbaColor(outerTop.R, outerTop.G, outerTop.B, 255)),
            new BoxShadow(12, 0, 2, 0, new RgbaColor(outerBack.R, outerBack.G, outerBack.B, 255)),
            new BoxShadow(0, 0, 0, 4, new RgbaColor(insetBack.R, insetBack.G, insetBack.B, 255), inset: true),
            new BoxShadow(0, 0, 0, 3, new RgbaColor(insetTop.R, insetTop.G, insetTop.B, 255), inset: true)
        ]);
        var decoration = new CapturedBoxDecoration(null, default, default, default, default,
            Shadow: shadows);
        using var frame = new ControlFrame([
            new CapturedControl(null, bounds, default, decoration, false, viewport)
        ]);
        var context = new RecordingContext(pixelScale: 1)
        {
            SupportsRasterImages = true,
            VisiblePixelBounds = new LogicalBounds(0, 0, 6, 4)
        };

        frame.Draw(context, viewport);

        LogicalBounds ink = BoxShadowPainter.InkBounds(bounds, shadows);
        Assert.That(ink.X, Is.EqualTo(-3));
        Assert.That(ink.Right, Is.EqualTo(65));
        Assert.That(context.Images, Has.Count.EqualTo(4));
        Assert.That(context.Images.Select(image => PaintedColour(image.Source)),
            Is.EqualTo(new[] { outerBack, outerTop, insetTop, insetBack }));
        Assert.That(context.Images.All(image => image.Bounds.X >= viewport.X && image.Bounds.Y >= viewport.Y &&
            image.Bounds.Right <= viewport.Right && image.Bounds.Bottom <= viewport.Bottom), Is.True);
    }

    [Test]
    public void Inset_shadow_list_drawing_uses_visible_pixel_bounds()
    {
        var context = new RecordingContext(pixelScale: 1)
        {
            SupportsRasterImages = true,
            VisiblePixelBounds = new LogicalBounds(0, 0, 6, 4)
        };
        RoundedBoxContour contour = RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, 600, 40), 8);
        var shadows = new BoxShadowList(new BoxShadow(0, 2, 8, 0,
            new RgbaColor(10, 20, 30, 180), inset: true));

        BoxShadowPainter.DrawInsets(context, contour, shadows);

        Assert.That(context.Images, Is.Not.Empty);
        Assert.That(context.Images.Sum(image => image.Bounds.Width * image.Bounds.Height), Is.EqualTo(24));
    }

    [Test]
    public void Moving_same_sized_clips_replays_shadow_and_gradient_pixels_from_their_world_positions()
    {
        static void AssertMatchesCrop(DecodedRasterImage full, LogicalBounds fullBounds,
            DecodedRasterImage clipped, LogicalBounds clippedBounds)
        {
            Assert.That(clipped.Width, Is.EqualTo((int)clippedBounds.Width));
            Assert.That(clipped.Height, Is.EqualTo((int)clippedBounds.Height));

            for (int y = 0; y < clipped.Height; y++)
            for (int x = 0; x < clipped.Width; x++)
            {
                int fullX = (int)(clippedBounds.X - fullBounds.X) + x;
                int fullY = (int)(clippedBounds.Y - fullBounds.Y) + y;
                int fullIndex = (fullY * full.Width + fullX) * 4;
                int clippedIndex = (y * clipped.Width + x) * 4;
                Assert.That(clipped.RgbaPixels.Slice(clippedIndex, 4).ToArray(),
                    Is.EqualTo(full.RgbaPixels.Slice(fullIndex, 4).ToArray()),
                    $"Pixel at ({clippedBounds.X + x}, {clippedBounds.Y + y}) differs from the uncropped paint.");
            }
        }

        var shadow = new BoxShadow(-2, 1, 2, 1, new RgbaColor(20, 40, 60, 180));
        var decoration = new CapturedBoxDecoration(null, default, default, default, default,
            Radius: 2, Shadow: new BoxShadowList(shadow));
        LogicalBounds face = new(20, 20, 14, 10);
        LogicalBounds shadowViewport = new(0, 0, 60, 50);
        var fullShadowContext = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        BoxShadowPainter.Draw(fullShadowContext, face, decoration, shadowViewport, inset: false);
        (DecodedRasterImage FullShadow, LogicalBounds FullShadowBounds) = fullShadowContext.Images.Single();

        foreach (LogicalBounds clip in new[]
        {
            new LogicalBounds(15, 17, 6, 5),
            new LogicalBounds(30, 30, 6, 5)
        })
        {
            var clippedShadowContext = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
            BoxShadowPainter.Draw(clippedShadowContext, face, decoration, clip, inset: false);
            (DecodedRasterImage clippedShadow, LogicalBounds clippedShadowBounds) =
                clippedShadowContext.Images.Single();
            Assert.That(clippedShadowBounds, Is.EqualTo(clip));
            AssertMatchesCrop(FullShadow, FullShadowBounds, clippedShadow, clippedShadowBounds);
        }

        CssGradient gradient = CssGradient.Linear(45,
        [
            new(0, new RgbaColor(20, 40, 60, 255)),
            new(1, new RgbaColor(200, 220, 240, 255))
        ]);
        LogicalBounds gradientBounds = new(10, 10, 20, 8);
        var fullGradientContext = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        GradientPainter.Draw(fullGradientContext, gradient, gradientBounds.X, gradientBounds.Y,
            gradientBounds.Width, gradientBounds.Height, 0);
        (DecodedRasterImage FullGradient, LogicalBounds FullGradientBounds) = fullGradientContext.Images.Single();

        foreach (LogicalBounds clip in new[]
        {
            new LogicalBounds(10, 10, 6, 4),
            new LogicalBounds(15, 12, 6, 4)
        })
        {
            var clippedGradientContext = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
            GradientPainter.Draw(clippedGradientContext, gradient, gradientBounds.X, gradientBounds.Y,
                gradientBounds.Width, gradientBounds.Height, 0, clip: clip);
            (DecodedRasterImage clippedGradient, LogicalBounds clippedGradientBounds) =
                clippedGradientContext.Images.Single();
            Assert.That(clippedGradientBounds, Is.EqualTo(clip));
            AssertMatchesCrop(FullGradient, FullGradientBounds, clippedGradient, clippedGradientBounds);
        }
    }

    [Test]
    public void GubbDarkButtonHoverChangesPaintAndRestoresOnPointerExit()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var button = new Button("Paint");
        LogicalBounds buttonBounds = new(24, 20, 128, 36);
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        button.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(buttonBounds.X));
        button.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(buttonBounds.Y));
        button.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(buttonBounds.Width));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(buttonBounds.Height));
        root.AddChild(button);
        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, 176, 76);

        (CapturedBoxDecoration Decoration, RecordingContext Context) CaptureAndDraw()
        {
            coordinator.Update(viewport);
            using ControlFrame frame = coordinator.Capture();
            CapturedBoxDecoration decoration = frame.DrawOrder.Single(entry =>
                entry.Bounds == buttonBounds && entry.Decoration is not null).Decoration!;
            var context = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
            frame.Draw(context, viewport);
            return (decoration, context);
        }

        (CapturedBoxDecoration normal, RecordingContext normalPaint) = CaptureAndDraw();
        coordinator.PointerMoved(buttonBounds.X + buttonBounds.Width / 2,
            buttonBounds.Y + buttonBounds.Height / 2);
        (CapturedBoxDecoration hot, RecordingContext hotPaint) = CaptureAndDraw();
        coordinator.PointerMoved(viewport.Right + 20, viewport.Bottom + 20);
        (CapturedBoxDecoration restored, RecordingContext restoredPaint) = CaptureAndDraw();

        Assert.That(normal.BackgroundImage, Is.Not.Null);
        Assert.That(hot.BackgroundImage, Is.EqualTo(normal.BackgroundImage));
        Assert.That(hot.Shadow, Is.EqualTo(normal.Shadow));
        Assert.That(restored, Is.EqualTo(normal));
        Assert.That(hot.Background, Is.Not.EqualTo(normal.Background),
            "The theme's hover rule changes the captured face colour behind its gradient.");
        Assert.That(hotPaint.RgbaFills, Is.Not.Empty);
        Assert.That(hotPaint.RgbaFills, Is.Not.EqualTo(normalPaint.RgbaFills),
            "Replay paints the changed face colour under the same gradient.");
        Assert.That(restoredPaint.RgbaFills, Is.EqualTo(normalPaint.RgbaFills));
        Assert.That(normalPaint.Images, Is.Not.Empty);
        Assert.That(hotPaint.Images, Is.Not.Empty);
        Assert.That(restoredPaint.Images.Select(image => image.Bounds),
            Is.EqualTo(normalPaint.Images.Select(image => image.Bounds)));
        Assert.That(restoredPaint.Images.Select(image => image.Source.RgbaPixels.ToArray()),
            Is.EqualTo(normalPaint.Images.Select(image => image.Source.RgbaPixels.ToArray())));
    }

    [Test]
    public void Non_vertical_gradient_raster_obeys_asymmetric_corner_contours()
    {
        var context = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        CssGradient gradient = CssGradient.Linear(90,
        [
            new(0, new RgbaColor(20, 40, 60, 255)),
            new(1, new RgbaColor(200, 220, 240, 255))
        ]);
        RoundedBoxContour contour = RoundedBoxContour.FromRadii(new LogicalBounds(0, 0, 8, 8),
            new BorderRadii(5, 1, 3, 0));

        GradientPainter.Draw(context, gradient, contour);

        DecodedRasterImage image = context.Images.Single().Source;
        Assert.That(image.RgbaPixels[3], Is.EqualTo(0), "The top-left pixel lies outside its larger corner radius.");
        Assert.That(image.RgbaPixels[(7 * image.Width) * 4 + 3], Is.Not.EqualTo(0),
            "The square bottom-left corner remains part of the contour.");
        Assert.That(image.RgbaPixels[7 * 4 + 3], Is.Not.EqualTo(0),
            "The smaller top-right radius leaves the far top pixel inside the contour.");
    }

    [TestCase(0)]
    [TestCase(4)]
    public void Gradient_paint_keeps_the_face_underpaint_for_square_and_uniform_rounded_boxes(double radius)
    {
        var underpaint = new RgbaColor(20, 30, 40, 255);
        var gradient = new CssGradient(
        [
            new(0, new RgbaColor(255, 0, 0, 0)),
            new(1, new RgbaColor(0, 0, 255, 255))
        ]);
        var decoration = new CapturedBoxDecoration(underpaint, default, default, default, default,
            radius, BackgroundImage: gradient);
        var context = new RecordingContext();

        ControlFrame.DrawDecoration(context, new LogicalBounds(0, 0, 12, 8), decoration);

        if (radius == 0)
            Assert.That(context.RgbaFills[0].Colour, Is.EqualTo(underpaint));
        else
            Assert.That(context.Rounded.Single().Background, Is.EqualTo(underpaint));
        string[] expectedOperations = radius == 0 ? ["Fill", "Fill"] : ["Rounded", "Fill"];
        Assert.That(context.Operations.Take(2).Select(operation => operation.Kind),
            Is.EqualTo(expectedOperations),
            "The opaque underpaint is issued before the translucent gradient bands.");
        int firstGradientFill = radius == 0 ? 1 : 0;
        Assert.That(context.RgbaFills.Skip(firstGradientFill).Any(fill => fill.Colour.A is > 0 and < 255 && fill.Colour.B == 255),
            Is.True, "The gradient is painted over its face without losing its translucent blue hue.");
    }

    [Test]
    public void CustomPolylineCaptureKeepsPreparedPointsStylesOrderPaddingAndOldFrame()
    {
        LogicalPoint[] source =
        [
            new(-1.25, 2.5), new(-1.25, 2.5), new(4.25, 9.75), new(8.75, 11.5)
        ];
        var route = new Polyline(source);
        source[0] = new LogicalPoint(90, 90);
        var branch = new Polyline([new LogicalPoint(5, 16), new LogicalPoint(12, 18)]);
        var control = new PolylineControl(route, branch);
        control.LocalStyle.Set(LayoutProperties.PaddingLeft, 6d);
        control.LocalStyle.Set(LayoutProperties.PaddingTop, 9d);

        using var root = new UiRoot();
        root.AddChild(control);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareTextBox: PrepareSelectionTextBox,
            measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 120, 60);
        coordinator.Update(viewport);
        using ControlFrame firstFrame = coordinator.Capture();

        control.LocalStyle.Set(LayoutProperties.PaddingLeft, 12d);
        control.LocalStyle.Set(LayoutProperties.PaddingTop, 4d);
        coordinator.Update(viewport);
        using ControlFrame movedFrame = coordinator.Capture();

        var replacement = new Polyline([new LogicalPoint(30, 31), new LogicalPoint(42, 43)]);
        control.SetRoute(replacement);
        using ControlFrame replacementFrame = coordinator.Capture();
        coordinator.Dispose();
        root.RemoveChild(control);
        control.Dispose();

        var firstReplay = new RecordingContext(allowPreparedText: true);
        firstFrame.Draw(firstReplay, viewport);
        var replacementReplay = new RecordingContext(allowPreparedText: true);
        replacementFrame.Draw(replacementReplay, viewport);

        Assert.That(firstReplay.Polylines, Has.Count.EqualTo(4));
        Assert.That(firstReplay.Polylines[0].Line.Points.ToArray(), Is.EqualTo(new[]
        {
            new LogicalPoint(3, 5), new LogicalPoint(7, 11)
        }));
        Assert.That(firstReplay.Polylines[1].Line, Is.SameAs(route));
        Assert.That(firstReplay.Polylines[2].Line, Is.SameAs(route));
        Assert.That(firstReplay.Polylines[3].Line, Is.SameAs(branch));
        Assert.That(firstReplay.Polylines[0].OffsetX, Is.EqualTo(6));
        Assert.That(firstReplay.Polylines[0].OffsetY, Is.EqualTo(9));
        Assert.That(firstReplay.Polylines[1].Line.Points.ToArray(), Is.EqualTo(new[]
        {
            new LogicalPoint(-1.25, 2.5), new LogicalPoint(4.25, 9.75), new LogicalPoint(8.75, 11.5)
        }));
        Assert.That(firstReplay.Polylines[1].Width, Is.EqualTo(5));
        Assert.That(firstReplay.Polylines[2].Width, Is.EqualTo(2));
        Assert.That(firstReplay.Polylines[1].Colour.A, Is.EqualTo(120));
        var movedReplay = new RecordingContext(allowPreparedText: true);
        movedFrame.Draw(movedReplay, viewport);
        Assert.That(movedReplay.Polylines[1].Line, Is.SameAs(route));
        Assert.That(movedReplay.Polylines[2].Line, Is.SameAs(route));
        Assert.That(movedReplay.Polylines[1].OffsetX, Is.EqualTo(12));
        Assert.That(movedReplay.Polylines[1].OffsetY, Is.EqualTo(4));
        Assert.That(firstReplay.Operations.SkipWhile(operation => operation.Kind == "Fill")
                .Select(operation => operation.Kind),
            Is.EqualTo(new[] { "Polyline", "Polyline", "Polyline", "Polyline", "Rounded", "Rounded", "PreparedText" }));
        Assert.That(firstReplay.Rounded, Has.Count.EqualTo(2), "The marker and selection ring use rounded-box commands.");
        Assert.That(firstReplay.Rounded[0].Bounds, Is.EqualTo(new LogicalBounds(30, 17, 12, 12)));
        Assert.That(firstReplay.Rounded[1].Bounds, Is.EqualTo(new LogicalBounds(28, 15, 16, 16)));
        Assert.That(firstReplay.Texts.Select(text => text.Text), Is.EqualTo(new[] { "Station" }));
        Assert.That(firstReplay.Texts.Single().Bounds, Is.EqualTo(new LogicalBounds(48, 13, 40, 20)));
        Assert.That(replacementReplay.Polylines[1].Line, Is.SameAs(replacement));
        Assert.That(replacementReplay.Polylines[2].Line, Is.SameAs(replacement));
        Assert.That(replacementReplay.Polylines[3].Line, Is.SameAs(branch));
    }

    [Test]
    public void CustomDrawingReplayPassesAffinePathsAndFoldsTranslationIntoOffsets()
    {
        var outer = DrawingTransform.Scale(-1, 1).Then(DrawingTransform.Translation(40, 20));
        var contour = new Polyline([
            new LogicalPoint(-5, -5), new LogicalPoint(5, -5), new LogicalPoint(5, 5), new LogicalPoint(-5, 5)
        ]);
        var route = new Polyline([new LogicalPoint(0, 0), new LogicalPoint(12, 0)]);
        var builder = new CustomDrawingBuilder(Environment.CurrentManagedThreadId);

        builder.WithTransform(outer, drawing =>
        {
            drawing.FillPolygon([contour], new RgbaColor(40, 50, 60, 180));
            drawing.DrawDashedPolyline(route, 3, new RgbaColor(70, 80, 90, 255), 6, 4);
        });
        builder.WithTransform(DrawingTransform.Translation(2, 3), drawing =>
            drawing.DrawLine(new LogicalPoint(1, 1), new LogicalPoint(4, 4), 1, new RgbaColor(10, 20, 30, 255)));

        var context = new RecordingContext();
        new CustomControlDrawing(builder.Freeze()).Draw(context, 80, 60);

        Assert.That(context.RasterPaths, Has.Count.EqualTo(3));
        Assert.That(context.RasterPaths[0].Path, Is.TypeOf<CustomDrawPolygon>());
        Assert.That(context.RasterPaths[0].Transform, Is.EqualTo(outer));
        Assert.That(context.RasterPaths[1].Path, Is.TypeOf<CustomDrawPolyline>());
        Assert.That(context.RasterPaths[1].Transform, Is.EqualTo(outer));
        Assert.That(context.RasterPaths[2].Path, Is.TypeOf<CustomDrawPolyline>());
        Assert.That(context.RasterPaths[2].Transform, Is.Null);
        Assert.That(context.RasterPaths[2].OffsetX, Is.EqualTo(2));
        Assert.That(context.RasterPaths[2].OffsetY, Is.EqualTo(3));
    }

    [Test]
    public void PolylineAndBuilderRejectInvalidStrokeInputAndSkipDegenerateLines()
    {
        Assert.That(() => new Polyline([new LogicalPoint(0, double.NaN)]),
            Throws.TypeOf<ArgumentOutOfRangeException>());

        var invalidWidthBuilder = new CustomDrawingBuilder(Environment.CurrentManagedThreadId);
        Assert.That(() => invalidWidthBuilder.DrawLine(new LogicalPoint(0, 0), new LogicalPoint(1, 1), 0,
            new RgbaColor(1, 2, 3, 4)), Throws.TypeOf<ArgumentOutOfRangeException>());

        var validBuilder = new CustomDrawingBuilder(Environment.CurrentManagedThreadId);
        LogicalPoint[] source = [new(1, 2), new(5, 8)];
        validBuilder.DrawPolyline(source, 1, new RgbaColor(1, 2, 3, 4));
        source[0] = new LogicalPoint(20, 30);
        validBuilder.DrawLine(new LogicalPoint(1, 2), new LogicalPoint(5, 8), 2, new RgbaColor(5, 6, 7, 8));
        CustomDrawPolyline[] captured = validBuilder.Freeze().ToArray().OfType<CustomDrawPolyline>().ToArray();
        Assert.That(captured[0].Line.Points.ToArray(), Is.EqualTo(new[]
        {
            new LogicalPoint(1, 2), new LogicalPoint(5, 8)
        }));
        Assert.That(captured[1].Line.Points.ToArray(), Is.EqualTo(new[]
        {
            new LogicalPoint(1, 2), new LogicalPoint(5, 8)
        }));
        Assert.That(captured[1].Line.Points.ToArray(), Is.EqualTo(captured[0].Line.Points.ToArray()));

        var degenerateBuilder = new CustomDrawingBuilder(Environment.CurrentManagedThreadId);
        degenerateBuilder.DrawPolyline(new Polyline([new LogicalPoint(2, 3)]), 1, new RgbaColor(1, 2, 3, 4));
        degenerateBuilder.DrawPolyline(new Polyline([new LogicalPoint(2, 3), new LogicalPoint(2, 3)]), 1,
            new RgbaColor(1, 2, 3, 4));
        Assert.That(degenerateBuilder.Freeze().IsEmpty, Is.True);
    }

    [Test]
    public void ImageFitKeepsContainCoverAndFillDestinationsCentred()
    {
        var landscape = RasterImage.FromDecoded(new DecodedRasterImage(2, 1, [1, 2, 3, 255, 4, 5, 6, 255]));
        var portrait = RasterImage.FromDecoded(new DecodedRasterImage(1, 2, [1, 2, 3, 255, 4, 5, 6, 255]));

        AssertImageDestination(landscape, ImageFit.Contain, new LogicalBounds(0, 25, 100, 50));
        AssertImageDestination(landscape, ImageFit.Cover, new LogicalBounds(-50, 0, 200, 100));
        AssertImageDestination(landscape, ImageFit.Fill, new LogicalBounds(0, 0, 100, 100));
        AssertImageDestination(portrait, ImageFit.Contain, new LogicalBounds(25, 0, 50, 100));
        AssertImageDestination(portrait, ImageFit.Cover, new LogicalBounds(0, -50, 100, 200));
        AssertImageDestination(portrait, ImageFit.Fill, new LogicalBounds(0, 0, 100, 100));

        static void AssertImageDestination(RasterImage image, ImageFit fit, LogicalBounds expected)
        {
            var context = new RecordingContext { SupportsRasterImages = true };
            new ImageDrawing(image.Capture(default), fit).Draw(context, 100, 100);
            Assert.That(context.Images.Single().Bounds, Is.EqualTo(expected), fit.ToString());
        }
    }

    [Test]
    public void Rating_preview_uses_current_fitted_geometry_without_committing_layout_changes()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.Windows7]);
        var panel = new DisabledChildrenPanel();
        panel.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(136));
        panel.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        var rating = new Rating { Value = 1, IsTabStop = true };
        rating.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        rating.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(136));
        rating.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        rating.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        rating.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
        rating.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
        rating.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
        rating.LocalStyle.Set(StyleProperties.RatingStarSize, 24d);
        rating.LocalStyle.Set(StyleProperties.RatingStarGap, 4d);

        byte[] filledPixels = [220, 30, 40, 255];
        byte[] emptyPixels = [20, 40, 220, 255];
        rating.LocalStyle.Set(StyleProperties.RatingFilledImage,
            new CssArtworkImage(RasterImage.FromDecoded(new DecodedRasterImage(1, 1, filledPixels)), false));
        rating.LocalStyle.Set(StyleProperties.RatingEmptyImage,
            new CssArtworkImage(RasterImage.FromDecoded(new DecodedRasterImage(1, 1, emptyPixels)), false));
        panel.AddChild(rating);
        root.AddChild(panel);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 160, 60);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox initialBounds), Is.True);
        Assert.That(initialBounds.ContentBox, Is.EqualTo(new LogicalBounds(0, 0, 136, 24)));
        coordinator.PointerMoved(64, 12);

        (int Filled, int Empty) CaptureStarCounts()
        {
            using ControlFrame frame = coordinator.Capture();
            var context = new RecordingContext { SupportsRasterImages = true };
            frame.Draw(context, viewport);
            return (
                context.Images.Count(image => image.Source.RgbaPixels.ToArray().SequenceEqual(filledPixels)),
                context.Images.Count(image => image.Source.RgbaPixels.ToArray().SequenceEqual(emptyPixels)));
        }

        Assert.That(CaptureStarCounts(), Is.EqualTo((3, 2)));
        Assert.That(rating.Value, Is.EqualTo(1));
        int valueChanges = 0;
        rating.ValueChanged += (_, _) => valueChanges++;

        rating.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(68));
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox narrowBounds), Is.True);
        Assert.That(narrowBounds.ContentBox, Is.EqualTo(new LogicalBounds(0, 0, 68, 24)));
        Assert.That(CaptureStarCounts(), Is.EqualTo((5, 0)));
        Assert.That(rating.Value, Is.EqualTo(1));
        Assert.That(valueChanges, Is.Zero);

        rating.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(136));
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox restyledBounds), Is.True);
        Assert.That(restyledBounds.ContentBox, Is.EqualTo(new LogicalBounds(0, 0, 136, 24)));
        Assert.That(CaptureStarCounts(), Is.EqualTo((3, 2)));

        rating.LocalStyle.Set(StyleProperties.RatingStarSize, 12d);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(rating, out LayoutBox fixedBoxBounds), Is.True);
        Assert.That(fixedBoxBounds.ContentBox, Is.EqualTo(restyledBounds.ContentBox));
        Assert.That(CaptureStarCounts(), Is.EqualTo((5, 0)));
        Assert.That(rating.Value, Is.EqualTo(1));
        Assert.That(valueChanges, Is.Zero);

        panel.IsEnabled = false;
        coordinator.Update(viewport);
        Assert.That(CaptureStarCounts(), Is.EqualTo((1, 4)));
        Assert.That(rating.Value, Is.EqualTo(1));
        Assert.That(valueChanges, Is.Zero);

        panel.IsEnabled = true;
        coordinator.Update(viewport);
        Assert.That(rating.IsInputEligible, Is.True);
        coordinator.SetKeyboardFocus(true);
        coordinator.PointerMoved(64, 12);
        Assert.That(CaptureStarCounts(), Is.EqualTo((5, 0)));
        Assert.That(coordinator.PointerPressed(64, 12), Is.True);
        Assert.That(rating.Value, Is.EqualTo(1));
        coordinator.PointerReleased(64, 12);
        Assert.That(rating.Value, Is.EqualTo(5));
        Assert.That(valueChanges, Is.EqualTo(1));
        Assert.That(CaptureStarCounts(), Is.EqualTo((5, 0)));

        Assert.That(coordinator.SetKeyboardTarget(rating), Is.True);
        Assert.That(coordinator.HandleFocusedKey(EditorKey.Left, repeat: false, shift: false,
            control: false, alt: false, super: false, shortcut: false), Is.True);
        Assert.That(rating.Value, Is.EqualTo(4));
        Assert.That(valueChanges, Is.EqualTo(2));
        Assert.That(CaptureStarCounts(), Is.EqualTo((4, 1)));
    }

    [Test]
    public void ImageFitUsesFrameworkContainAuthorAndLocalValuesAndCapturedFramesKeepTheirFit()
    {
        var root = new UiRoot();
        var image = new Image { Id = "photo", Source = RasterImage.FromDecoded(
            new DecodedRasterImage(2, 1, [1, 2, 3, 255, 4, 5, 6, 255])) };
        root.AddChild(image);
        Assert.That(image.Fit, Is.EqualTo(ImageFit.Contain), "An unresolved ordinary Image defaults to contain.");

        var authorSheet = new StyleSheet([new StyleRule("#photo",
            new StyleDeclaration<ImageFit>(StyleProperties.ObjectFit, StyleValue<ImageFit>.From(ImageFit.Cover)))]);
        root.SetStyleSheets([authorSheet]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        Assert.That(image.Fit, Is.EqualTo(ImageFit.Cover));
        Assert.That(image.TryGetEffectiveStyle(StyleProperties.ObjectFit, out EffectiveStyle<ImageFit> authorFit), Is.True);
        Assert.That(authorFit.Source.Origin, Is.EqualTo(StyleOrigin.Author));

        image.Fit = ImageFit.Fill;
        Assert.That(image.Fit, Is.EqualTo(ImageFit.Fill), "The C# local value overrides the author sheet.");
        using ControlFrame captured = new([Captured(image.CaptureDrawing(), 100, 100)]);
        image.Fit = ImageFit.Contain;
        var replay = new RecordingContext { SupportsRasterImages = true };
        captured.Draw(replay, new LogicalBounds(0, 0, 100, 100));
        Assert.That(replay.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(0, 0, 100, 100)),
            "A captured frame keeps Fill after the live Image.Fit changes.");

        image.LocalStyle.Clear(StyleProperties.ObjectFit);
        resolver.Update(root);
        Assert.That(image.Fit, Is.EqualTo(ImageFit.Cover), "Clearing the local value exposes author CSS again.");
        root.SetStyleSheets([]);
        resolver.Update(root);
        Assert.That(image.Fit, Is.EqualTo(ImageFit.Contain));
        Assert.That(image.TryGetEffectiveStyle(StyleProperties.ObjectFit, out EffectiveStyle<ImageFit> frameworkFit), Is.True);
        Assert.That(frameworkFit.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
    }

    [Test]
    public void ImageCoverKeepsItsFullDestinationAndUsesTheExistingAncestorClip()
    {
        var image = RasterImage.FromDecoded(new DecodedRasterImage(2, 1,
            [1, 2, 3, 255, 4, 5, 6, 255])).Capture(default);
        LogicalBounds bounds = new(10, 20, 100, 100);
        LogicalBounds clip = new(55, 25, 4, 8);
        CapturedControl captured = Captured(new ImageDrawing(image, ImageFit.Cover), 100, 100) with
        {
            Bounds = bounds,
            Clip = clip
        };
        var context = new RecordingContext { SupportsRasterImages = true };

        new ControlFrame([captured]).Draw(context, new LogicalBounds(0, 0, 120, 80),
            offsetX: 0, offsetY: 0, clipBounds: clip);

        Assert.That(context.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(-50, 0, 200, 100)),
            "Cover draws the full centred image destination; it does not shrink the source to the clip.");
        Assert.That(context.Scopes.Single(), Is.EqualTo((bounds, clip)),
            "The existing drawing scope carries the partial ancestor clip separately.");
    }

    [Test]
    public void ImageCoverInAPaddedScrolledPanelKeepsItsDestinationInsideTheCommittedClip()
    {
        using var root = new UiRoot();
        var panel = new ScrollPanel(80);
        panel.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
        panel.Content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);

        var image = new Image
        {
            Id = "photo",
            Source = RasterImage.FromDecoded(new DecodedRasterImage(2, 1,
                [1, 2, 3, 255, 4, 5, 6, 255]))
        };
        image.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        image.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        image.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        image.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        image.LocalStyle.Set(LayoutProperties.PaddingLeft, 8);
        image.LocalStyle.Set(LayoutProperties.PaddingRight, 8);
        image.LocalStyle.Set(LayoutProperties.PaddingTop, 8);
        image.LocalStyle.Set(LayoutProperties.PaddingBottom, 8);
        image.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Visible);
        image.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Visible);
        image.Fit = ImageFit.Cover;
        panel.Content.AddChild(image);

        var lowerContent = new UiElement();
        lowerContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        lowerContent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(100));
        panel.Content.AddChild(lowerContent);
        root.AddChild(panel);

        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 160, 100);
        coordinator.Update(viewport);

        Assert.That(panel.Viewport.MaximumScrollOffsetY, Is.GreaterThan(0));
        panel.Viewport.ScrollTo(24);
        coordinator.Update(viewport);

        using ControlFrame frame = coordinator.Capture();
        CapturedControl captured = frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, image));
        Assert.That(captured.Drawing, Is.TypeOf<ImageDrawing>());
        Assert.That(captured.ContentBounds.Width, Is.EqualTo(104));
        Assert.That(captured.ContentBounds.Height, Is.EqualTo(104));
        Assert.That(captured.Clip.Y, Is.GreaterThan(captured.Bounds.Y),
            "Scrolling leaves the image partly above its real ScrollPanel viewport.");
        Assert.That(captured.Bounds.Intersect(captured.Clip).Height, Is.LessThan(captured.Bounds.Height),
            "The captured image has a partial ancestor clip rather than a fitted smaller destination.");

        var context = new RecordingContext { SupportsRasterImages = true };
        frame.Draw(context, viewport);

        Assert.That(context.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(-52, 0, 208, 104)),
            "Cover retains the full centred image destination inside the padded content box.");
        LogicalBounds contentBounds = new(captured.Bounds.X + captured.ContentBounds.X,
            captured.Bounds.Y + captured.ContentBounds.Y, captured.ContentBounds.Width, captured.ContentBounds.Height);
        Assert.That(context.Scopes, Does.Contain((contentBounds, contentBounds.Intersect(captured.Clip))),
            "The actual scrolled ancestor clip reaches the Image drawing scope.");
    }

    [Test]
    public void CheckBoxDrawingKeepsMarkerWithinSmallBoundsAndAddsTickWhenChecked()
    {
        var uncheckedContext = new RecordingContext();
        new CheckBoxDrawing(false, false, false, ForegroundInk, new RgbaColor(255, 255, 255, 255), null).Draw(uncheckedContext, 12, 10);
        Assert.That(uncheckedContext.Fills, Has.Count.EqualTo(4));
        Assert.That(uncheckedContext.Fills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 && fill.Bounds.Right <= 10 && fill.Bounds.Bottom <= 10), Is.True);

        var checkedContext = new RecordingContext();
        new CheckBoxDrawing(true, false, false, ForegroundInk, new RgbaColor(255, 255, 255, 255), null).Draw(checkedContext, 24, 24);
        Assert.That(checkedContext.Fills.Count, Is.GreaterThan(4));
        Assert.That(checkedContext.Fills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 && fill.Bounds.Right <= 20 && fill.Bounds.Bottom <= 20), Is.True);
    }

    [Test]
    public void RadioDrawingUsesInsetCircleAndCheckedDot()
    {
        var context = new RecordingContext();
        new RadioButtonDrawing(true, false, false, ForegroundInk, null).Draw(context, 30, 26);

        Assert.That(context.Rounded, Has.Count.EqualTo(2));
        Assert.That(context.Rounded[0].Bounds, Is.EqualTo(new LogicalBounds(2, 2, 16, 16)));
        Assert.That(context.Rounded[0].Radius, Is.EqualTo(8));
        Assert.That(context.Rounded[1].Bounds.Width, Is.EqualTo(10));
        Assert.That(context.Rounded[1].Bounds.Height, Is.EqualTo(10));
    }

    [Test]
    public void TranslucentCurrentColorReachesChoiceProgressAndToggleDrawing()
    {
        var root = new UiRoot();
        var checkBox = new CheckBox { CheckState = CheckBoxCheckState.Checked };
        using var radioGroup = new RadioButtonGroup(root);
        var radio = new RadioButton(radioGroup);
        var progress = new ProgressBar { Value = 50 };
        var toggle = new ToggleButton("Mode") { IsChecked = true };
        Control[] controls = [checkBox, radio, progress, toggle];
        foreach (Control control in controls)
        {
            control.AddClass("translucent-ink");
            control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            root.AddChild(control);
        }
        var ink = new RgbaColor(24, 48, 72, 128);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".translucent-ink",
            new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(ink)))])]);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 120, 120);
        coordinator.Update(viewport);
        using ControlFrame frame = coordinator.Capture();
        var checkDrawing = (CheckBoxDrawing)frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, checkBox)).Drawing!;
        var radioDrawing = (RadioButtonDrawing)frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, radio)).Drawing!;
        var progressDrawing = (ProgressBarDrawing)frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, progress)).Drawing!;
        var toggleDrawing = (ToggleButtonDrawing)frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, toggle)).Drawing!;
        Assert.That(checkDrawing.Foreground, Is.EqualTo(ink));
        Assert.That(radioDrawing.Foreground, Is.EqualTo(ink));
        Assert.That(progressDrawing.FillColour, Is.EqualTo(ink));
        Assert.That(toggleDrawing.Foreground, Is.EqualTo(ink));

        var context = new RecordingContext { SupportsRasterImages = true };
        frame.Draw(context, viewport);
        Assert.That(context.TextForegrounds, Does.Contain(ink),
            "The toggle sends its currentColor alpha through the drawing context.");
        Assert.That(context.RgbaFills.Any(fill => fill.Colour == ink), Is.True,
            "The progress fill keeps currentColor alpha in the drawing context.");
        Assert.That(context.Images.SelectMany(image => image.Source.RgbaPixels.ToArray().Chunk(4))
            .Any(pixel => pixel[3] == 128), Is.True,
            "The checked choice artwork multiplies its mask by currentColor alpha once.");
    }

    [Test]
    public void GubbDarkProgressUsesCopperGradientAndShadedTrack()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var progress = new ProgressBar { Value = 64 };
        root.AddChild(progress);
        var resolver = new StyleResolver();

        resolver.Update(root);
        ProgressBarDrawing stock = (ProgressBarDrawing)progress.CaptureDrawing();
        Assert.That(stock.FillGradient, Is.EqualTo(CssGradient.Linear(90,
        [
            new CssGradientStop(0, new RgbaColor(156, 82, 61, 255)),
            new CssGradientStop(.55, new RgbaColor(207, 137, 95, 255)),
            new CssGradientStop(1, new RgbaColor(243, 188, 133, 255))
        ])));
        Assert.That(stock.FillColour, Is.EqualTo(new RgbaColor(183, 123, 92, 255)));
        Assert.That(stock.TrackColour, Is.EqualTo(new RgbaColor(18, 40, 59, 255)));
        Assert.That(stock.Radius, Is.EqualTo(7));
        BoxShadowList expectedFillShadows = new([
            new BoxShadow(0, 0, 2, 0, new RgbaColor(247, 255, 253, 23), inset: true),
            new BoxShadow(0, -1, 1, 0, new RgbaColor(0, 48, 58, 36), inset: true)
        ]);
        BoxShadowList expectedOverlayShadows = new([
            new BoxShadow(0, 2, 4, 0, new RgbaColor(3, 8, 13, 122), inset: true),
            new BoxShadow(0, -1, 0, 0, new RgbaColor(229, 243, 246, 77), inset: true)
        ]);
        Assert.That(stock.FillShadows, Is.EqualTo(expectedFillShadows));
        Assert.That(stock.OverlayShadows, Is.EqualTo(expectedOverlayShadows));
        Assert.That(progress.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
            out EffectiveStyle<CssGradient?> trackDepth), Is.True);
        Assert.That(trackDepth.Value, Is.Not.Null);

        progress.IsEnabled = false;
        resolver.Update(root);
        ProgressBarDrawing disabled = (ProgressBarDrawing)progress.CaptureDrawing();
        Assert.That(disabled.FillGradient, Is.Null);
        Assert.That(disabled.FillColour, Is.EqualTo(new RgbaColor(129, 118, 110, 255)));
        Assert.That(disabled.TrackColour, Is.EqualTo(new RgbaColor(24, 38, 54, 255)));
        Assert.That(disabled.Radius, Is.EqualTo(7));
        Assert.That(disabled.FillShadows, Is.Null);
        Assert.That(disabled.OverlayShadows, Is.Null);

        progress.IsEnabled = true;
        RgbColor authoredFill = new(19, 137, 211);
        progress.LocalStyle.Set(StyleProperties.ProgressFillColor, authoredFill);
        resolver.Update(root);
        ProgressBarDrawing authored = (ProgressBarDrawing)progress.CaptureDrawing();
        Assert.That(authored.FillGradient, Is.Null);
        Assert.That(authored.FillColour, Is.EqualTo(new RgbaColor(19, 137, 211, 255)));
        Assert.That(authored.FillShadows, Is.Null);
        Assert.That(authored.OverlayShadows, Is.Null);
    }

    [Test]
    public void ProgressBarAuthoredFillUsesLiteralColourAndResetKeepsEarlierFrames()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
        var progress = new ProgressBar { Value = 50 };
        progress.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        progress.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        progress.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
        root.AddChild(progress);

        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 140, 24);
        coordinator.Update(viewport);
        using ControlFrame stockFrame = coordinator.Capture();
        var stock = (ProgressBarDrawing)stockFrame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That(stock.FillGradient, Is.Not.Null,
            "The supplied theme keeps its gloss in the fill image.");

        RgbColor authoredFill = new(19, 137, 211);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-progress",
            new StyleDeclaration<RgbColor?>(StyleProperties.ProgressFillColor,
                StyleValue<RgbColor?>.From(authoredFill)))])]);
        coordinator.Update(viewport);

        ControlFrame CaptureAt(int value)
        {
            progress.Value = value;
            coordinator.Update(viewport);
            return coordinator.Capture();
        }

        using ControlFrame zeroFrame = CaptureAt(0);
        ProgressBarDrawing zero = (ProgressBarDrawing)zeroFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        RgbaColor authoredFillRgba = new(authoredFill.R, authoredFill.G, authoredFill.B, 255);
        Assert.That(zero.FillColour, Is.EqualTo(authoredFillRgba));
        Assert.That(zero.FillGradient, Is.Null,
            "An authored fill colour replaces the supplied gradient with a flat colour.");
        var zeroReplay = new RecordingContext();
        zero.Draw(zeroReplay, 120, 16);
        Assert.That(zeroReplay.Fills, Is.Empty);
        Assert.That(zeroReplay.Rounded, Is.Empty,
            "The zero-width fill paints nothing; the shared decoration paints the track.");
        CapturedControl zeroTrack = zeroFrame.DrawOrder.Single(entry => entry.Decoration?.Background ==
            new RgbaColor(223, 227, 233, 255) && entry.Bounds == new LogicalBounds(0, 0, 120, 16));
        Assert.That(zeroTrack.Decoration!.Background, Is.EqualTo(new RgbaColor(223, 227, 233, 255)),
            "The Gubb Light rounded track remains in the separate control decoration.");

        using ControlFrame middleFrame = CaptureAt(50);
        ProgressBarDrawing middle = (ProgressBarDrawing)middleFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That(middle.FillColour, Is.EqualTo(authoredFillRgba));
        Assert.That(middle.FillGradient, Is.Null);
        var middleReplay = new RecordingContext();
        middle.Draw(middleReplay, 120, 16);
        var middleFill = middleReplay.Rounded.Single(fill => fill.Background == new RgbaColor(
            authoredFill.R, authoredFill.G, authoredFill.B, byte.MaxValue));
        Assert.That(middleFill.Bounds, Is.EqualTo(new LogicalBounds(0, 0, 60, 16)));
        Assert.That(middleFill.Radius, Is.EqualTo(Math.Min(middle.Radius, 8)));

        using ControlFrame maximumFrame = CaptureAt(100);
        ProgressBarDrawing maximum = (ProgressBarDrawing)maximumFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That(maximum.FillColour, Is.EqualTo(authoredFillRgba));
        Assert.That(maximum.FillGradient, Is.Null);
        var maximumReplay = new RecordingContext();
        maximum.Draw(maximumReplay, 120, 16);
        var maximumFill = maximumReplay.Rounded.Single(fill => fill.Background == new RgbaColor(
            authoredFill.R, authoredFill.G, authoredFill.B, byte.MaxValue));
        Assert.That(maximumFill.Bounds, Is.EqualTo(new LogicalBounds(0, 0, 120, 16)));
        Assert.That(maximumFill.Radius, Is.EqualTo(Math.Min(maximum.Radius, 8)));

        root.SetStyleSheets([]);
        coordinator.Update(viewport);
        using ControlFrame resetFrame = coordinator.Capture();
        ProgressBarDrawing reset = (ProgressBarDrawing)resetFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That(reset.FillGradient, Is.EqualTo(stock.FillGradient));
        Assert.That(reset.FillGradient, Is.Not.Null);
        Assert.That(middle.FillColour, Is.EqualTo(authoredFillRgba),
            "An earlier drawing snapshot keeps its authored solid fill after styles reset.");
        var retainedReplay = new RecordingContext();
        middle.Draw(retainedReplay, 120, 16);
        Assert.That(retainedReplay.Rounded, Is.EqualTo(middleReplay.Rounded));
    }

    [Test]
    public void ProgressShadowsFollowTheirFillAndOverlayContoursAcrossProgressStates()
    {
        var root = new UiRoot();
        var progress = new ProgressBar();
        progress.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        progress.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        progress.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
        BoxShadowList fillShadow = new(new BoxShadow(0, 0, 2, 0, new RgbaColor(0, 0, 0, 180), inset: true));
        BoxShadowList overlayShadow = new(new BoxShadow(0, 0, 2, 0, new RgbaColor(255, 255, 255, 160), inset: true));
        root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-progress",
            new StyleDeclaration<BoxShadowList?>(StyleProperties.ProgressFillShadow, StyleValue<BoxShadowList?>.From(fillShadow)),
            new StyleDeclaration<BoxShadowList?>(StyleProperties.ProgressOverlayShadow, StyleValue<BoxShadowList?>.From(overlayShadow)))])]);
        root.AddChild(progress);

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 120, 16));

        RecordingContext DrawAt(int value)
        {
            progress.Mode = ProgressBarMode.Determinate;
            progress.Value = value;
            using ControlFrame frame = coordinator.Capture();
            var context = new RecordingContext();
            var drawing = (ProgressBarDrawing)frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, progress)).Drawing!;
            drawing.Draw(context, 120, 16);
            return context;
        }

        RecordingContext zero = DrawAt(0);
        Assert.That(zero.Images, Has.Count.EqualTo(1), "At zero only the whole-bar overlay shadow paints.");
        Assert.That(zero.Images[0].Bounds.X, Is.EqualTo(0));

        RecordingContext shortFill = DrawAt(10);
        Assert.That(shortFill.Images, Has.Count.EqualTo(2), "A short positive fill paints both shadow layers.");
        Assert.That(shortFill.Images[0].Bounds.Width, Is.LessThan(20));
        Assert.That(shortFill.Images[1].Bounds.X, Is.EqualTo(0));

        RecordingContext middle = DrawAt(64);
        Assert.That(middle.Images, Has.Count.EqualTo(2));
        Assert.That(middle.Operations.TakeLast(2).Select(operation => operation.Kind), Is.EqualTo(new[] { "Image", "Image" }),
            "The fill and overlay insets paint after the fill.");
        Assert.That(middle.Images[1].Bounds.X, Is.EqualTo(0));

        RecordingContext full = DrawAt(100);
        Assert.That(full.Images, Has.Count.EqualTo(2));

        progress.Mode = ProgressBarMode.Indeterminate;
        using ControlFrame movingFrame = coordinator.CaptureForPresentation(System.Diagnostics.Stopwatch.Frequency);
        var moving = (ProgressBarDrawing)movingFrame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, progress)).Drawing!;
        var movingContext = new RecordingContext();
        moving.Draw(movingContext, 120, 16);
        Assert.That(movingContext.Images, Has.Count.EqualTo(2));
        Assert.That(movingContext.Images[0].Bounds.X, Is.GreaterThan(70), "The fill inset follows the segment at the right side of the bar.");
        Assert.That(movingContext.Images[0].Bounds.Right, Is.LessThanOrEqualTo(120), "The inset image stays clipped to the moving fill.");
        Assert.That(movingContext.Images[1].Bounds.X, Is.EqualTo(0), "The overlay remains aligned to the whole bar.");
    }

    [Test]
    public void IndeterminateProgressUsesThePresentationClockAndKeepsItsValue()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
        var progress = new ProgressBar { Value = 64 };
        progress.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        progress.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        progress.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
        root.AddChild(progress);

        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 120, 16);
        coordinator.Update(viewport);
        using ControlFrame passive = coordinator.Capture();
        var passiveDrawing = (ProgressBarDrawing)passive.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That(passiveDrawing.IsIndeterminate, Is.False);
        Assert.That(passive.RequestsNextFrame, Is.False);

        progress.Mode = ProgressBarMode.Indeterminate;
        Assert.That(progress.Value, Is.EqualTo(64), "Mode changes retain the application's latest value.");
        using (ControlFrame passiveBusy = coordinator.Capture())
        {
            ProgressBarDrawing centred = (ProgressBarDrawing)passiveBusy.DrawOrder.Single(entry =>
                ReferenceEquals(entry.Origin, progress)).Drawing!;
            Assert.That(centred.SegmentPosition, Is.Null);
            var centredReplay = new RecordingContext();
            centred.Draw(centredReplay, 120, 16);
            Assert.That(centredReplay.Fills.Min(fill => fill.Bounds.X), Is.EqualTo(40),
                "A passive preview keeps the unknown-progress segment centred.");
            Assert.That(centredReplay.Fills.Max(fill => fill.Bounds.Right), Is.EqualTo(80));
        }
        long frequency = System.Diagnostics.Stopwatch.Frequency;
        using ControlFrame leftFrame = coordinator.CaptureForPresentation(0);
        using ControlFrame rightFrame = coordinator.CaptureForPresentation(frequency);
        using ControlFrame returnedFrame = coordinator.CaptureForPresentation(frequency * 2);
        Assert.That(leftFrame.RequestsNextFrame, Is.True, "Timestamp zero is a valid first animation frame.");
        Assert.That(rightFrame.RequestsNextFrame, Is.True);
        Assert.That(returnedFrame.RequestsNextFrame, Is.True);

        ProgressBarDrawing leftDrawing = (ProgressBarDrawing)leftFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        ProgressBarDrawing rightDrawing = (ProgressBarDrawing)rightFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        ProgressBarDrawing returnedDrawing = (ProgressBarDrawing)returnedFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That((leftDrawing.SegmentPosition, rightDrawing.SegmentPosition, returnedDrawing.SegmentPosition),
            Is.EqualTo(((double?)0, (double?)1, (double?)0)));

        var rightReplay = new RecordingContext();
        rightDrawing.Draw(rightReplay, 120, 16);
        Assert.That(rightReplay.Fills, Is.Not.Empty);
        Assert.That(rightReplay.Fills.Min(fill => fill.Bounds.X), Is.GreaterThanOrEqualTo(80));
        Assert.That(rightReplay.Fills.Max(fill => fill.Bounds.Right), Is.LessThanOrEqualTo(120));

        progress.IsEnabled = false;
        using ControlFrame disabledFrame = coordinator.CaptureForPresentation(frequency);
        ProgressBarDrawing disabled = (ProgressBarDrawing)disabledFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That(disabledFrame.RequestsNextFrame, Is.False);
        Assert.That(disabled.SegmentPosition, Is.Null, "Disabled bars show the centred segment without keeping the window active.");

        progress.IsEnabled = true;
        progress.Mode = ProgressBarMode.Determinate;
        using ControlFrame determinateFrame = coordinator.CaptureForPresentation(frequency);
        ProgressBarDrawing determinate = (ProgressBarDrawing)determinateFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That(determinateFrame.RequestsNextFrame, Is.False);
        Assert.That(determinate.Value, Is.EqualTo(64));

        var earlierReplay = new RecordingContext();
        leftDrawing.Draw(earlierReplay, 120, 16);
        Assert.That(earlierReplay.Fills.Min(fill => fill.Bounds.X), Is.EqualTo(0),
            "A captured frame keeps its original segment position after later captures.");
    }

    [Test]
    public void Progress_frame_demand_uses_visible_track_and_only_the_drawing_that_will_be_painted()
    {
        AssertTranslatedTrackRequestsFrame(new ProgressBar { Id = "translated-stock" }, -140);
        AssertTranslatedTrackRequestsFrame(new BaseDrawingProgressBar { Id = "translated-derived" }, -140);
        AssertTranslatedTrackRequestsFrame(new ProgressBar { Id = "translated-out" }, -260,
            requestsNextFrame: false, trackEntersViewport: false);
        var clippedAncestor = new UiElement();
        clippedAncestor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        clippedAncestor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(8));
        clippedAncestor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        clippedAncestor.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Clip);
        clippedAncestor.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Clip);
        AssertTranslatedTrackRequestsFrame(new ProgressBar { Id = "translated-under-clip" }, -140,
            requestsNextFrame: false, parent: clippedAncestor, trackEntersViewport: true);

        var partialRoot = new UiRoot();
        var partial = CreateProgressBar("partial");
        partialRoot.AddChild(partial);
        using (var coordinator = new ControlCoordinator(partialRoot, static () => { }))
        {
            var viewport = new LogicalBounds(0, 0, 50, 20);
            coordinator.Update(viewport);
            using ControlFrame frame = coordinator.CaptureForPresentation(System.Diagnostics.Stopwatch.Frequency);
            ProgressBarDrawing drawing = (ProgressBarDrawing)frame.DrawOrder.Single(entry =>
                ReferenceEquals(entry.Origin, partial)).Drawing!;
            Assert.That(drawing.SegmentPosition, Is.EqualTo(1), "The segment is at the track's far edge.");
            Assert.That(frame.RequestsNextFrame, Is.True,
                "A partially visible track keeps the animation alive even when this segment is outside the clip.");
        }

        var paddingRoot = new UiRoot();
        var paddingOnly = CreateProgressBar("padding-only");
        paddingOnly.LocalStyle.Set(LayoutProperties.PaddingLeft, 80d);
        paddingRoot.AddChild(paddingOnly);
        using (var coordinator = new ControlCoordinator(paddingRoot, static () => { }))
        {
            coordinator.Update(new LogicalBounds(0, 0, 50, 20));
            using ControlFrame frame = coordinator.CaptureForPresentation(System.Diagnostics.Stopwatch.Frequency);
            Assert.That(frame.RequestsNextFrame, Is.False,
                "Visible control padding alone does not keep its clipped track animating.");
        }

        var replacementRoot = new UiRoot();
        var replacement = new ReplacingProgressBar { Id = "replacement" };
        replacement.Mode = ProgressBarMode.Indeterminate;
        replacement.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        replacement.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        replacement.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
        replacementRoot.AddChild(replacement);
        using var replacementCoordinator = new ControlCoordinator(replacementRoot, static () => { });
        replacementCoordinator.Update(new LogicalBounds(0, 0, 120, 20));
        using ControlFrame replacedFrame = replacementCoordinator.CaptureForPresentation(0);
        Assert.That(replacedFrame.RequestsNextFrame, Is.False,
            "Replacing the stock drawing does not leave an invisible progress animation running.");

        static ProgressBar CreateProgressBar(string id)
        {
            var progress = new ProgressBar { Id = id, Mode = ProgressBarMode.Indeterminate };
            progress.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            progress.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            progress.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
            return progress;
        }

        static void AssertTranslatedTrackRequestsFrame(ProgressBar progress, double translation,
            bool requestsNextFrame = true, UiElement? parent = null, bool trackEntersViewport = true)
        {
            using var root = new UiRoot();
            progress.Mode = ProgressBarMode.Indeterminate;
            progress.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            progress.LocalStyle.Set(LayoutProperties.MarginLeft, 150d);
            progress.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
            progress.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
            progress.LocalStyle.Set(StyleProperties.Transform,
                new TransformList(TransformOperation.TranslateX(TransformLength.Pixels(translation))));
            if (parent is null)
            {
                root.AddChild(progress);
            }
            else
            {
                parent.AddChild(progress);
                root.AddChild(parent);
            }

            using var coordinator = new ControlCoordinator(root, static () => { });
            var viewport = new LogicalBounds(0, 0, 100, 20);
            coordinator.Update(viewport);
            using ControlFrame frame = coordinator.CaptureForPresentation(System.Diagnostics.Stopwatch.Frequency);

            CapturedControl track = frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, progress));
            LogicalBounds displayedTrack = track.Transform!.Value.Map(track.Bounds);
            Assert.That(displayedTrack.Intersect(viewport).Width > 0, Is.EqualTo(trackEntersViewport));
            if (parent is not null)
            {
                Assert.That(root.TryGetLayoutBounds(parent, out LayoutBox parentBox), Is.True);
                Assert.That(parentBox.BorderBox.Width, Is.EqualTo(8));
                LogicalBounds projectedClip = track.Transform.Value.Map(track.Clip).Intersect(viewport);
                Assert.That(projectedClip.Width, Is.LessThanOrEqualTo(parentBox.BorderBox.Width));
                Assert.That(displayedTrack.Intersect(projectedClip).Width, Is.Zero,
                    "The inherited ancestor clip removes the track after its bounds reach the viewport.");
            }

            var context = new RecordingContext();
            frame.Draw(context, viewport);
            bool hasVisibleReplay = context.Transforms.Any(entry =>
                entry.Transform.Map(entry.SourceInk).Intersect(entry.HostClip).Intersect(viewport).Width > 0);
            Assert.That(hasVisibleReplay, Is.EqualTo(requestsNextFrame),
                "The submitted track replays visible ink only when its transformed bounds reach the viewport through their clip.");
            Assert.That(frame.RequestsNextFrame, Is.EqualTo(requestsNextFrame),
                "Presentation demand follows the transformed track that was replayed.");

            if (requestsNextFrame)
            {
                using ControlFrame passive = coordinator.Capture();
                Assert.That(passive.RequestsNextFrame, Is.False,
                    "An explicit capture remains passive even while the translated track is visible.");
                var passiveContext = new RecordingContext();
                passive.Draw(passiveContext, viewport);
                Assert.That(passiveContext.Transforms.Any(entry =>
                        entry.Transform.Map(entry.SourceInk).Intersect(entry.HostClip).Intersect(viewport).Width > 0),
                    Is.True, "The passive frame still contains the visible translated track.");
            }
        }
    }

    private sealed class BaseDrawingProgressBar : ProgressBar
    {
        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing) =>
            base.BuildContentDrawing(input, drawing);
    }

    private sealed class ReplacingProgressBar : ProgressBar
    {
        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing) =>
            drawing.FillRectangle(new LogicalBounds(0, 0, input.ContentBounds.Width, input.ContentBounds.Height), Ink);
    }

    [Test]
    public void ProgressBarAuthoredColourResetsUseTheResolvedColourAndRestoreThemeFillImage()
    {
        using var root = new UiRoot();
        BoxShadowList themeFillShadow = new(new BoxShadow(0, 0, 2, 0, new RgbaColor(0, 0, 0, 140), inset: true));
        BoxShadowList themeOverlayShadow = new(new BoxShadow(0, 0, 2, 0, new RgbaColor(255, 255, 255, 140), inset: true));
        root.SetThemeStyleSheets([SuppliedThemes.GubbLight, new StyleSheet([new StyleRule(".gubb-progress",
            new StyleDeclaration<BoxShadowList?>(StyleProperties.ProgressFillShadow, StyleValue<BoxShadowList?>.From(themeFillShadow)),
            new StyleDeclaration<BoxShadowList?>(StyleProperties.ProgressOverlayShadow, StyleValue<BoxShadowList?>.From(themeOverlayShadow)))])]);
        var parent = new UiElement { Id = "parent" };
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        var progress = new ProgressBar { Id = "progress", Value = 50 };
        progress.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        progress.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        progress.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
        parent.AddChild(progress);
        root.AddChild(parent);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 140, 24);

        coordinator.Update(viewport);
        using ControlFrame stockFrame = coordinator.Capture();
        ProgressBarDrawing stock = (ProgressBarDrawing)stockFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That(stock.FillGradient, Is.Not.Null);
        Assert.That(stock.FillShadows, Is.EqualTo(themeFillShadow));
        Assert.That(stock.OverlayShadows, Is.EqualTo(themeOverlayShadow));

        (string Name, IStyleDeclaration Declaration)[] resets =
        {
            ("color inherit", new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.Inherit)),
            ("color unset", new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.Unset)),
            ("fill inherit", new StyleDeclaration<RgbColor?>(StyleProperties.ProgressFillColor, StyleValue<RgbColor?>.Inherit)),
            ("fill unset", new StyleDeclaration<RgbColor?>(StyleProperties.ProgressFillColor, StyleValue<RgbColor?>.Unset))
        };
        foreach ((string name, IStyleDeclaration declaration) in resets)
        {
            root.SetStyleSheets([new StyleSheet([new StyleRule("#progress", declaration)])]);
            coordinator.Update(viewport);
            using ControlFrame frame = coordinator.Capture();
            ProgressBarDrawing drawing = (ProgressBarDrawing)frame.DrawOrder.Single(entry =>
                ReferenceEquals(entry.Origin, progress)).Drawing!;
            Assert.That(drawing.FillGradient, Is.Null, name);
            Assert.That(drawing.FillShadows, Is.Null, name);
            Assert.That(drawing.OverlayShadows, Is.Null, name);
            RgbaColor expected = progress.TryGetEffectiveStyle(StyleProperties.ProgressFillColor,
                out EffectiveStyle<RgbColor?> fill) && fill.Value is { } selected
                ? new RgbaColor(selected.R, selected.G, selected.B, 255)
                : progress.TryGetEffectiveStyle(StyleProperties.Color, out EffectiveStyle<RgbaColor> colour)
                    ? colour.Value : FrameworkStyleDefaults.ProgressBarUnresolvedFillColorValue;
            Assert.That(drawing.FillColour, Is.EqualTo(expected), name);
        }

        BoxShadowList authoredFillShadow = new(new BoxShadow(0, 1, 2, 0, new RgbaColor(12, 34, 56, 180), inset: true));
        BoxShadowList authoredOverlayShadow = new(new BoxShadow(0, 0, 2, 0, new RgbaColor(65, 43, 21, 180), inset: true));
        root.SetStyleSheets([new StyleSheet([new StyleRule("#progress",
            new StyleDeclaration<RgbColor?>(StyleProperties.ProgressFillColor, StyleValue<RgbColor?>.From(null)),
            new StyleDeclaration<BoxShadowList?>(StyleProperties.ProgressFillShadow, StyleValue<BoxShadowList?>.From(authoredFillShadow)),
            new StyleDeclaration<BoxShadowList?>(StyleProperties.ProgressOverlayShadow, StyleValue<BoxShadowList?>.From(authoredOverlayShadow)))])]);
        coordinator.Update(viewport);
        using ControlFrame authoredShadowsFrame = coordinator.Capture();
        ProgressBarDrawing authoredShadows = (ProgressBarDrawing)authoredShadowsFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That(authoredShadows.FillGradient, Is.Null);
        Assert.That(authoredShadows.FillShadows, Is.EqualTo(authoredFillShadow));
        Assert.That(authoredShadows.OverlayShadows, Is.EqualTo(authoredOverlayShadow));

        var authoredImage = new CssGradient([new(0, new RgbaColor(1, 2, 3, 255)), new(1, new RgbaColor(4, 5, 6, 255))]);
        root.SetStyleSheets([new StyleSheet([new StyleRule("#progress",
            new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.Inherit),
            new StyleDeclaration<CssGradient?>(StyleProperties.ProgressFillImage,
                StyleValue<CssGradient?>.From(authoredImage)))])]);
        coordinator.Update(viewport);
        using ControlFrame authoredImageFrame = coordinator.Capture();
        ProgressBarDrawing authoredImageDrawing = (ProgressBarDrawing)authoredImageFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That(authoredImageDrawing.FillGradient, Is.EqualTo(authoredImage));

        root.SetStyleSheets([]);
        coordinator.Update(viewport);
        using ControlFrame restoredFrame = coordinator.Capture();
        ProgressBarDrawing restored = (ProgressBarDrawing)restoredFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, progress)).Drawing!;
        Assert.That(restored.FillGradient, Is.EqualTo(stock.FillGradient));
        Assert.That(restored.FillShadows, Is.EqualTo(stock.FillShadows));
        Assert.That(restored.OverlayShadows, Is.EqualTo(stock.OverlayShadows));
    }

    [Test]
    public void SliderFocusOutlineUsesItsNamedColourWithoutChangingTheTrackOrExplicitOutline()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
        var slider = new Slider { IsTabStop = true, Value = 50 };
        slider.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        slider.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        slider.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
        root.AddChild(slider);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 120, 32);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(slider));
        Assert.That(slider.IsFocused, Is.True);
        coordinator.Update(viewport);
        Assert.That(slider.TryGetEffectiveStyle(StyleProperties.Outline, out EffectiveStyle<OutlineStyle?> frameworkOutline), Is.True);
        Assert.That(frameworkOutline.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
        Assert.That(frameworkOutline.Value is { Width: > 0 }, Is.True);

        (SliderDrawing Drawing, RgbaColor[] OutlineColours, LogicalBounds[] OutlineBounds) Capture()
        {
            using ControlFrame frame = coordinator.Capture();
            SliderDrawing drawing = (SliderDrawing)frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, slider)).Drawing!;
            Assert.That(coordinator.TryGetDisplayBounds(slider, out LogicalBounds sliderBounds), Is.True);
            // Full background fills cover the slider centre. The rectangular outline strips leave it clear.
            double centreX = sliderBounds.X + sliderBounds.Width / 2;
            double centreY = sliderBounds.Y + sliderBounds.Height / 2;
            CapturedControl[] outlines = frame.DrawOrder.Where(entry => entry.Drawing is RoundedOutlineDrawing ||
                entry.Drawing is RectangleDrawing && !entry.Bounds.Contains(centreX, centreY)).ToArray();
            RgbaColor[] colours = outlines.Select(entry => entry.Drawing switch
            {
                RoundedOutlineDrawing rounded => rounded.Colour,
                RectangleDrawing rectangle => rectangle.Colour,
                _ => default
            }).Distinct().ToArray();
            return (drawing, colours, outlines.Select(entry => entry.Bounds).ToArray());
        }

        var stock = Capture();
        Assert.That(stock.OutlineColours, Does.Contain(new RgbaColor(36, 94, 219, 255)));

        var authoredFocusColour = new RgbColor(12, 34, 56);
        slider.LocalStyle.Set(StyleProperties.SliderFocusOutlineColor, authoredFocusColour);
        coordinator.Update(viewport);
        var authoredFocus = Capture();
        Assert.That(authoredFocus.OutlineColours, Does.Contain(new RgbaColor(authoredFocusColour.R, authoredFocusColour.G, authoredFocusColour.B, 255)));
        Assert.That(authoredFocus.OutlineBounds, Is.EqualTo(stock.OutlineBounds));
        Assert.That(authoredFocus.Drawing, Is.EqualTo(stock.Drawing),
            "Changing the focus outline colour does not change the Slider's value, track, thumb image or geometry.");

        var explicitOutlineColour = new RgbaColor(90, 80, 70, 255);
        slider.LocalStyle.Set(StyleProperties.Outline, new OutlineStyle(2, explicitOutlineColour));
        coordinator.Update(viewport);
        var explicitOutline = Capture();
        Assert.That(explicitOutline.OutlineColours, Does.Contain(explicitOutlineColour),
            "The SliderFocusOutlineColor override only changes the framework supplied outline.");

        Assert.That(coordinator.TryGetDisplayPlacement(slider, out LogicalBounds sliderBounds, out _), Is.True);
        Assert.That(coordinator.PointerPressed(sliderBounds.X + sliderBounds.Width / 2,
            sliderBounds.Y + sliderBounds.Height / 2), Is.True);
        coordinator.Update(viewport);
        Assert.That(slider.IsFocused, Is.True, "Pointer focus remains actual focus for the Slider.");
        Assert.That(slider.IsFocusVisible, Is.False, "A pointer press hides the keyboard navigation cue.");
        var pointerFocused = Capture();
        Assert.That(pointerFocused.OutlineColours, Does.Contain(explicitOutlineColour),
            "An explicit outline remains visible for pointer focus.");
        Assert.That(pointerFocused.OutlineColours, Does.Not.Contain(
            new RgbaColor(authoredFocusColour.R, authoredFocusColour.G, authoredFocusColour.B, 255)),
            "Pointer focus does not paint the framework supplied Slider outline.");
        coordinator.PointerReleased(sliderBounds.X + sliderBounds.Width / 2,
            sliderBounds.Y + sliderBounds.Height / 2);
        coordinator.PointerMoved(viewport.Right + 20, viewport.Bottom + 20);
        coordinator.Update(viewport);

        slider.LocalStyle.Clear(StyleProperties.Outline);
        slider.LocalStyle.Clear(StyleProperties.SliderFocusOutlineColor);
        coordinator.Update(viewport);
        var pointerWithoutOutline = Capture();
        Assert.That(pointerWithoutOutline.OutlineColours, Is.Empty,
            "Pointer focus has no automatic Slider ring after the explicit outline is cleared.");
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        coordinator.Update(viewport);
        var restored = Capture();
        Assert.That(restored.OutlineColours, Is.EqualTo(stock.OutlineColours));
        Assert.That(restored.Drawing, Is.EqualTo(stock.Drawing));
    }

    [Test]
    public void CheckBoxKeepsActualPointerFocusWithoutPaintingItsNavigationCue()
    {
        using var root = new UiRoot();
        var checkBox = new CheckBox { IsChecked = true, IsTabStop = true };
        checkBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        checkBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        checkBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        root.AddChild(checkBox);

        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 100, 40);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(checkBox.IsFocusVisible, Is.True);
        CheckBoxDrawing keyboardFocused = (CheckBoxDrawing)checkBox.CaptureDrawing();
        Assert.That(keyboardFocused.HasFocus, Is.True);

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        coordinator.Update(viewport);

        Assert.That(checkBox.IsFocused, Is.True);
        Assert.That(checkBox.IsChecked, Is.True, "The checked state does not change until pointer release.");
        Assert.That(checkBox.IsFocusVisible, Is.False);
        CheckBoxDrawing pointerFocused = (CheckBoxDrawing)checkBox.CaptureDrawing();
        Assert.That(pointerFocused.HasFocus, Is.False);
        Assert.That(pointerFocused.IsChecked, Is.True);
        Assert.That(pointerFocused.IsPressed, Is.True);

        coordinator.PointerReleased(10, 10);
        Assert.That(checkBox.IsChecked, Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void VividThemeKeepsButtonAndSliderOutlinesForKeyboardFocusOnly(bool focusVisible)
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbVivid]);
        var button = new Button("Run");
        var slider = new Slider();
        root.AddChild(button);
        root.AddChild(slider);

        button.SetInteractionState(focused: true, focusVisible: focusVisible);
        slider.SetInteractionState(focused: true, focusVisible: focusVisible);
        new StyleResolver().Update(root);

        RgbaColor? buttonCue = focusVisible ? new RgbaColor(255, 229, 90, 255) : null;
        RgbaColor? sliderCue = focusVisible ? new RgbaColor(164, 244, 252, 255) : null;
        Assert.That(OutlineColour(button), Is.EqualTo(buttonCue));
        Assert.That(OutlineColour(slider), Is.EqualTo(sliderCue));

        static RgbaColor? OutlineColour(Control control)
        {
            Assert.That(control.TryGetEffectiveStyle(StyleProperties.Outline,
                out EffectiveStyle<OutlineStyle?> outline), Is.True);
            return control.ResolveFocusOutline(outline.Value, outline.Source)?.Colour;
        }
    }

    [Test]
    public void Plain_keyboard_element_uses_framework_outline_and_preserves_explicit_focus_style()
    {
        (string Name, StyleSheet Theme)[] themes =
        [
            ("Gubb Light", SuppliedThemes.GubbLight),
            ("Gubb Dark", SuppliedThemes.GubbDark),
            ("Gubb Vivid", SuppliedThemes.GubbVivid),
            ("Windows XP Blue", SuppliedThemes.WindowsXpBlue),
            ("Windows 7", SuppliedThemes.Windows7)
        ];

        foreach ((string name, StyleSheet theme) in themes)
        {
            using var root = new UiRoot();
            root.SetThemeStyleSheets([theme]);
            var card = new PlainKeyboardCard();
            card.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            card.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            card.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            root.AddChild(card);

            using var coordinator = new ControlCoordinator(root, static () => { });
            var viewport = new LogicalBounds(0, 0, 120, 60);
            coordinator.Update(viewport);
            coordinator.SetKeyboardFocus(true);
            Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false),
                Is.True, name);
            coordinator.Update(viewport);
            Assert.That(card.IsFocusVisible, Is.True, name);
            Assert.That(card.TryGetEffectiveStyle(StyleProperties.Outline,
                out EffectiveStyle<OutlineStyle?> frameworkOutline), Is.True, name);
            Assert.That(frameworkOutline.Source.Origin, Is.EqualTo(StyleOrigin.Framework), name);
            Assert.That(frameworkOutline.Value, Is.Not.Null, name);
            RgbaColor frameworkColour = frameworkOutline.Value!.Value.Colour!.Value;
            Assert.That(OutlineColours(card), Does.Contain(frameworkColour), name);

            RgbaColor authoredColour = new(12, 34, 56, 255);
            root.SetStyleSheets([new StyleSheet(
            [
                new StyleRule(":focus",
                    new StyleDeclaration<OutlineStyle?>(StyleProperties.Outline,
                        StyleValue<OutlineStyle?>.From(new OutlineStyle(2, authoredColour))),
                    new StyleDeclaration<double>(StyleProperties.OutlineOffset, StyleValue<double>.From(-1d)))
            ])]);
            coordinator.Update(viewport);
            Assert.That(OutlineColours(card), Does.Contain(authoredColour), name);

            Assert.That(coordinator.TryGetDisplayPlacement(card, out LogicalBounds cardBounds, out _), Is.True, name);
            double x = cardBounds.X + cardBounds.Width / 2;
            double y = cardBounds.Y + cardBounds.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True, name);
            coordinator.Update(viewport);
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(card), name);
            Assert.That(card.IsFocused, Is.True, name);
            Assert.That(card.IsFocusVisible, Is.False, name);
            Assert.That(card.TryGetEffectiveStyle(StyleProperties.Outline,
                out EffectiveStyle<OutlineStyle?> pointerOutline), Is.True, name);
            Assert.That(pointerOutline.Value?.Colour, Is.EqualTo(authoredColour), name);
            Assert.That(OutlineColours(card), Does.Contain(authoredColour), name);
            coordinator.PointerReleased(x, y);

            root.SetStyleSheets([]);
            coordinator.Update(viewport);
            Assert.That(card.IsFocused, Is.True, name);
            Assert.That(card.IsFocusVisible, Is.False, name);
            Assert.That(OutlineColours(card), Is.Empty, name);

            RgbaColor[] OutlineColours(UiElement target)
            {
                using ControlFrame frame = coordinator.Capture();
                Assert.That(coordinator.TryGetDisplayBounds(target, out LogicalBounds targetBounds), Is.True, name);
                double centreX = targetBounds.X + targetBounds.Width / 2;
                double centreY = targetBounds.Y + targetBounds.Height / 2;
                return frame.DrawOrder
                    .Where(entry => entry.Drawing is RoundedOutlineDrawing ||
                        entry.Drawing is RectangleDrawing && !entry.Bounds.Contains(centreX, centreY))
                    .Select(entry => entry.Drawing switch
                    {
                        RoundedOutlineDrawing rounded => rounded.Colour,
                        RectangleDrawing rectangle => rectangle.Colour,
                        _ => default
                    })
                    .Distinct()
                    .ToArray();
            }
        }
    }

    [Test]
    public void FocusVisibleOutlinesAreCapturedForGridCellsSplittersAndScrollBars()
    {
        using var root = new UiRoot();
        var grid = new DataGrid([new DataGridColumn("Value", 120)], [["Row"]]);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        grid.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));

        var splitter = new SplitContainer { PreferredFirstSize = 80, DividerThickness = 8 };
        splitter.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        splitter.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        splitter.Divider.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        splitter.Divider.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(8));
        splitter.Divider.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(32));
        var viewport = new ScrollViewport();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        var viewportContent = new UiElement();
        viewportContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var document = new UiElement();
        document.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        document.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        viewportContent.AddChild(document);
        viewport.AddChild(viewportContent);
        var scrollBar = new ScrollBar(viewport);
        scrollBar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        scrollBar.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(18));
        scrollBar.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        root.AddChild(grid);
        root.AddChild(splitter);
        root.AddChild(viewport);
        root.AddChild(scrollBar);

        RgbaColor cellOutline = new(210, 60, 50, 255);
        RgbaColor splitterOutline = new(45, 160, 95, 255);
        RgbaColor scrollBarOutline = new(50, 90, 210, 255);
        root.SetStyleSheets([new StyleSheet(
        [
            new StyleRule(":focus-visible",
                new StyleDeclaration<double>(StyleProperties.OutlineOffset, StyleValue<double>.From(-2d))),
            new StyleRule(".datagrid-cell:focus-visible",
                new StyleDeclaration<OutlineStyle?>(StyleProperties.Outline,
                    StyleValue<OutlineStyle?>.From(new OutlineStyle(2, cellOutline)))),
            new StyleRule(".gubb-splitter:focus-visible",
                new StyleDeclaration<OutlineStyle?>(StyleProperties.Outline,
                    StyleValue<OutlineStyle?>.From(new OutlineStyle(2, splitterOutline)))),
            new StyleRule(".gubb-scrollbar:focus-visible",
                new StyleDeclaration<OutlineStyle?>(StyleProperties.Outline,
                    StyleValue<OutlineStyle?>.From(new OutlineStyle(2, scrollBarOutline))))
        ])]);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);
        var bounds = new LogicalBounds(0, 0, 220, 340);
        coordinator.Update(bounds);
        coordinator.SetKeyboardFocus(true);
        Assert.That(grid.TryGetTestingCell(0, 0, out Control? cell, out _), Is.True);
        Assert.That(grid.SelectCell(0, 0), Is.True);
        AssertKeyboardOutline(cell!, cellOutline);
        AssertKeyboardOutline(splitter.Divider, splitterOutline);
        AssertKeyboardOutline(scrollBar, scrollBarOutline);

        void AssertKeyboardOutline(Control target, RgbaColor colour)
        {
            Assert.That(coordinator.SetKeyboardTarget(target), Is.True);
            coordinator.Update(bounds);
            using ControlFrame frame = coordinator.Capture();
            bool hasOutline = frame.DrawOrder.Any(entry => entry.Drawing switch
            {
                RoundedOutlineDrawing outline => outline.Colour == colour,
                RectangleDrawing edge => edge.Colour == colour,
                _ => false
            });
            Assert.That(hasOutline, Is.True,
                $"The focused {target.GetType().Name} should paint its inset outline.");
        }
    }

    [Test]
    public void ButtonBackgroundColourResetsSuppressThemeGradientUntilTheDeclarationIsCleared()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
        var button = new Button("Run");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        root.AddChild(button);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 120, 40);
        coordinator.Update(viewport);

        using ControlFrame stockFrame = coordinator.Capture();
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
            out EffectiveStyle<CssGradient?> stockImage), Is.True);
        CssGradient stockGradient = stockImage.Value!;
        Assert.That(stockGradient, Is.Not.Null);
        Assert.That(stockFrame.DrawOrder.Any(entry => Equals(entry.Decoration?.BackgroundImage, stockGradient)), Is.True,
            "The stock XP Button gradient is captured as a separate face decoration.");
        var stockContext = new RecordingContext();
        stockFrame.Draw(stockContext, viewport);
        Assert.That(stockContext.Fills, Is.Not.Empty, "The stock Button records its normal paint before an app reset.");

        (string Name, StyleValue<RgbaColor?> Reset)[] resets =
        [
            ("initial", StyleValue<RgbaColor?>.Initial),
            ("inherit", StyleValue<RgbaColor?>.Inherit),
            ("unset", StyleValue<RgbaColor?>.Unset)
        ];
        foreach ((string name, StyleValue<RgbaColor?> reset) in resets)
        {
            root.SetStyleSheets([new StyleSheet([new StyleRule("button.gubb-button-face",
                new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor, reset))])]);
            coordinator.Update(viewport);
            using ControlFrame frame = coordinator.Capture();
            Assert.That(frame.DrawOrder.Any(entry => Equals(entry.Decoration?.BackgroundImage, stockGradient)), Is.False,
                $"{name} removes the supplied XP Button gradient from the captured face.");
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            Assert.That(context.Fills, Is.Not.EqualTo(stockContext.Fills),
                $"{name} suppresses the supplied XP button gradient.");
        }

        root.SetStyleSheets([]);
        coordinator.Update(viewport);
        using ControlFrame restoredFrame = coordinator.Capture();
        Assert.That(restoredFrame.DrawOrder.Any(entry => Equals(entry.Decoration?.BackgroundImage, stockGradient)), Is.True,
            "Clearing the reset restores the captured XP Button gradient.");
        var restoredContext = new RecordingContext();
        restoredFrame.Draw(restoredContext, viewport);
        Assert.That(restoredContext.Fills, Is.EqualTo(stockContext.Fills),
            "Clearing the reset restores the original themed Button paint.");
    }

    [Test]
    public void ManualCaptureDrawsSuppliedThemeButtonAndProgressGradientsOnce()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var button = new Button("Run");
        var menuHeader = new Button("File");
        menuHeader.SetMenuBarHeaderStyleState(role: true, open: false);
        var progressBar = new ProgressBar { Value = 50 };
        root.AddChild(button);
        root.AddChild(menuHeader);
        root.AddChild(progressBar);
        var buttonBounds = new LogicalBounds(0, 0, 100, 28);
        var menuHeaderBounds = new LogicalBounds(110, 0, 100, 28);
        using var coordinator = new ControlCoordinator(
            [new ControlPlacement(button, buttonBounds), new ControlPlacement(menuHeader, menuHeaderBounds),
                new ControlPlacement(progressBar, new LogicalBounds(220, 0, 100, 28))], null, static () => { }, root);

        var viewport = new LogicalBounds(0, 0, 330, 32);
        coordinator.Update(viewport);
        coordinator.PointerMoved(140, 10);
        coordinator.Update(viewport);
        using ControlFrame frame = coordinator.Capture();

        foreach (Button themedButton in new[] { button, menuHeader })
        {
            Assert.That(themedButton.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
                out EffectiveStyle<CssGradient?> image), Is.True);
            Assert.That(image.Value, Is.Not.Null);
            Assert.That(image.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
            Assert.That(frame.DrawOrder.Count(entry => Equals(entry.Decoration?.BackgroundImage, image.Value)), Is.EqualTo(1),
                $"The {themedButton.Caption} theme face is captured once beside its content.");

            ButtonDrawing drawing = frame.DrawOrder.Select(entry => entry.Drawing).OfType<ButtonDrawing>()
                .Single(candidate => candidate.Caption == themedButton.Caption);
            Assert.That(drawing.BackgroundColor, Is.Null,
                $"The {themedButton.Caption} caption draws without a second face behind its theme gradient.");
        }

        Assert.That(progressBar.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
            out EffectiveStyle<CssGradient?> trackImage), Is.True);
        Assert.That(trackImage.Value, Is.Not.Null);
        Assert.That(trackImage.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
        Assert.That(frame.DrawOrder.Count(entry => Equals(entry.Decoration?.BackgroundImage, trackImage.Value)), Is.EqualTo(1),
            "The supplied ProgressBar track gradient is captured once.");
        ProgressBarDrawing progressDrawing = frame.DrawOrder.Select(entry => entry.Drawing)
            .OfType<ProgressBarDrawing>().Single();
        Assert.That(progressDrawing.TrackColour, Is.Null,
            "The track uses the captured box decoration.");
        Assert.That(progressBar.TryGetEffectiveStyle(StyleProperties.ProgressFillImage,
            out EffectiveStyle<CssGradient?> fillImage), Is.True);
        Assert.That(fillImage.Value, Is.Not.Null);
        Assert.That(progressDrawing.FillGradient, Is.EqualTo(fillImage.Value),
            "The independent progress fill gradient remains in the ProgressBar drawing.");
    }

    [Test]
    public void AuthoredRangeThumbGradientsReachSliderScrollBarAndTextEditorWithoutATheme()
    {
        using var root = new UiRoot();
        var slider = new Slider { Id = "slider" };
        var scrollViewport = new ScrollViewport { Id = "scroll-viewport" };
        scrollViewport.CommitScrollState(OverflowMode.Hidden, 0, 0, 0, OverflowMode.Auto, 180, 80, 0);
        var scrollBar = new ScrollBar(scrollViewport) { Id = "scrollbar" };
        var editor = new TextEditor { Id = "editor", Text = "authored thumb", ShowVerticalScrollBar = true };
        root.AddChild(slider);
        root.AddChild(scrollViewport);
        root.AddChild(scrollBar);
        root.AddChild(editor);
        var resolver = new StyleResolver();
        var authored = new CssGradient([new(0, new RgbaColor(18, 52, 86, 255)), new(1, new RgbaColor(101, 67, 33, 255))]);

        StyleSheet ThumbSheet(StyleValue<CssGradient?> value) => new(
        [
            new StyleRule("#slider", new StyleDeclaration<CssGradient?>(StyleProperties.RangeThumbImage, value)),
            new StyleRule("#scrollbar", new StyleDeclaration<CssGradient?>(StyleProperties.RangeThumbImage, value)),
            new StyleRule("#editor", new StyleDeclaration<CssGradient?>(StyleProperties.TextEditorScrollBarThumbImage, value))
        ]);

        (CapturedBoxDecoration? Slider, CapturedBoxDecoration? ScrollBar, CapturedBoxDecoration? Editor) Capture()
        {
            return (((SliderDrawing)slider.CaptureDrawing()).CompiledFace,
                ((ScrollBarDrawing)scrollBar.CaptureDrawing()).CompiledFace,
                ((TextEditorDrawing)editor.CaptureDrawing()).CompiledScrollBarFace);
        }
        var noThumbs = (Slider: (CapturedBoxDecoration?)null,
            ScrollBar: (CapturedBoxDecoration?)null, Editor: (CapturedBoxDecoration?)null);

        root.SetStyleSheets([ThumbSheet(StyleValue<CssGradient?>.From(authored))]);
        resolver.Update(root);
        var authoredDrawings = Capture();
        Assert.That(authoredDrawings.Slider?.BackgroundImage, Is.EqualTo(authored));
        Assert.That(authoredDrawings.ScrollBar?.BackgroundImage, Is.EqualTo(authored));
        Assert.That(authoredDrawings.Editor?.BackgroundImage, Is.EqualTo(authored));

        root.SetStyleSheets([ThumbSheet(StyleValue<CssGradient?>.From(null))]);
        resolver.Update(root);
        Assert.That(Capture(), Is.EqualTo(noThumbs), "An authored none value removes each thumb image.");

        root.SetStyleSheets([ThumbSheet(StyleValue<CssGradient?>.Initial)]);
        resolver.Update(root);
        Assert.That(Capture(), Is.EqualTo(noThumbs), "An initial reset leaves no theme or authored image to draw.");

        root.SetStyleSheets([]);
        resolver.Update(root);
        Assert.That(Capture(), Is.EqualTo(noThumbs), "Clearing declarations restores each unthemed solid thumb.");
    }

    [Test]
    public void MixedSwitchKeepsActiveThemeFeedbackUnderAuthoredColoursAndRestoresItWhenCleared()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
        var checkBox = new CheckBox
        {
            Id = "switch",
            ThreeState = true,
            Appearance = CheckBoxAppearance.Switch,
            CheckState = CheckBoxCheckState.Indeterminate,
            IsTabStop = true
        };
        checkBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        checkBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(40));
        checkBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        root.AddChild(checkBox);
        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 50, 30);
        coordinator.Update(viewport);

        CheckBoxDrawing Capture() => (CheckBoxDrawing)checkBox.CaptureDrawing();
        static RecordingContext Draw(CheckBoxDrawing drawing)
        {
            var context = new RecordingContext();
            drawing.Draw(context, 40, 20);
            return context;
        }

        CheckBoxDrawing idle = Capture();
        RecordingContext idlePixels = Draw(idle);
        Assert.That(idle.IsIndeterminate && idle.IsSwitch && !idle.IsPressed, Is.True);

        Assert.That(coordinator.PointerPressed(10, 10), Is.True);
        try
        {
            coordinator.Update(viewport);
            CheckBoxDrawing active = Capture();
            Assert.That(active.IsIndeterminate && active.IsSwitch && active.IsPressed, Is.True);
            RecordingContext activePixels = Draw(active);
            Assert.That(activePixels.Rounded, Is.Not.EqualTo(idlePixels.Rounded),
                "The theme's :active selector changes the mixed switch feedback while it is pressed.");

            var authoredBackground = new RgbaColor(22, 44, 66, 255);
            var authoredForeground = new RgbaColor(123, 45, 67, 255);
            root.SetStyleSheets([new StyleSheet([new StyleRule("#switch",
                new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor, StyleValue<RgbaColor?>.From(authoredBackground)),
                new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(authoredForeground)))])]);
            coordinator.Update(viewport);
            CheckBoxDrawing overridden = Capture();
            Assert.That((overridden.IsIndeterminate, overridden.IsPressed, overridden.IsSwitch), Is.EqualTo((true, true, true)));
            Assert.That((overridden.BackgroundColor, overridden.Foreground), Is.EqualTo((authoredBackground, authoredForeground)));
            RecordingContext authoredPixels = Draw(overridden);
            Assert.That(authoredPixels.Rounded.Any(box => box.Background == authoredBackground), Is.True);
            Assert.That(authoredPixels.Rounded.Any(box => box.Background == new RgbaColor(
                authoredForeground.R, authoredForeground.G, authoredForeground.B, 255)), Is.True);

            root.SetStyleSheets([]);
            coordinator.Update(viewport);
            CheckBoxDrawing restoredActive = Capture();
            Assert.That((restoredActive.IsIndeterminate, restoredActive.IsPressed, restoredActive.IsSwitch,
                restoredActive.BackgroundColor, restoredActive.Foreground),
                Is.EqualTo((active.IsIndeterminate, active.IsPressed, active.IsSwitch,
                    active.BackgroundColor, active.Foreground)),
                "Clearing authored colours restores the active mixed-state values.");
            Assert.That(Draw(restoredActive).Rounded, Is.EqualTo(activePixels.Rounded),
                "Clearing authored colours restores the same active mixed-state paint.");
        }
        finally
        {
            coordinator.PointerReleased(10, 10);
        }
    }

    [Test]
    public void HeldSquareCheckBoxKeepsLightThemeMarkAndChangesStateOnlyOnRelease()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
        var checkBox = new CheckBox { ThreeState = true, CheckState = CheckBoxCheckState.Checked };
        checkBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        checkBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        checkBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        root.AddChild(checkBox);

        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 140, 48);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(checkBox, out LogicalBounds bounds, out _), Is.True);
        double pressX = bounds.X + 10;
        double pressY = bounds.Y + 10;
        var stateChanges = new List<CheckBoxCheckState>();
        var checkedChanges = new List<bool>();
        checkBox.CheckStateChanged += (_, change) => stateChanges.Add(change.CheckState);
        checkBox.CheckedChanged += (_, change) => checkedChanges.Add(change.IsChecked);

        (CheckBoxDrawing idleChecked, RecordingContext idleCheckedPaint, _) =
            CaptureAndDrawCheckBox(coordinator, checkBox);
        Assert.That((idleChecked.IsChecked, idleChecked.IsIndeterminate, idleChecked.IsPressed),
            Is.EqualTo((true, false, false)));
        Assert.That(idleCheckedPaint.Images, Has.Count.EqualTo(1), "The ordinary checked state has its theme tick.");

        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        try
        {
            coordinator.Update(viewport);
            (CheckBoxDrawing heldChecked, RecordingContext heldCheckedPaint, _) =
                CaptureAndDrawCheckBox(coordinator, checkBox);
            Assert.That((heldChecked.IsChecked, heldChecked.IsIndeterminate, heldChecked.IsPressed),
                Is.EqualTo((true, false, true)));
            Assert.That(heldCheckedPaint.Fills, Is.EqualTo(idleCheckedPaint.Fills));
            AssertCapturedImagePixelsAndBoundsEqual(idleCheckedPaint, heldCheckedPaint);
        }
        finally
        {
            coordinator.PointerReleased(pressX, pressY);
        }

        coordinator.Update(viewport);
        Assert.That(checkBox.CheckState, Is.EqualTo(CheckBoxCheckState.Indeterminate));
        Assert.That(stateChanges, Is.EqualTo([CheckBoxCheckState.Indeterminate]));
        Assert.That(checkedChanges, Is.Empty, "Checked to mixed keeps the Boolean checked value true.");
        (CheckBoxDrawing idleMixed, RecordingContext idleMixedPaint, _) =
            CaptureAndDrawCheckBox(coordinator, checkBox);
        Assert.That(idleMixed.IsIndeterminate, Is.True);

        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        try
        {
            coordinator.Update(viewport);
            (CheckBoxDrawing heldMixed, RecordingContext heldMixedPaint, _) =
                CaptureAndDrawCheckBox(coordinator, checkBox);
            Assert.That((heldMixed.IsChecked, heldMixed.IsIndeterminate, heldMixed.IsPressed),
                Is.EqualTo((true, true, true)));
            Assert.That(heldMixedPaint.Fills, Is.EqualTo(idleMixedPaint.Fills));
            AssertCapturedImagePixelsAndBoundsEqual(idleMixedPaint, heldMixedPaint);
        }
        finally
        {
            coordinator.PointerReleased(pressX, pressY);
        }

        coordinator.Update(viewport);
        Assert.That(checkBox.CheckState, Is.EqualTo(CheckBoxCheckState.Unchecked));
        Assert.That(stateChanges, Is.EqualTo([CheckBoxCheckState.Indeterminate, CheckBoxCheckState.Unchecked]));
        Assert.That(checkedChanges, Is.EqualTo([false]));
        (CheckBoxDrawing idleEmpty, RecordingContext idleEmptyPaint, LogicalBounds emptyBounds) =
            CaptureAndDrawCheckBox(coordinator, checkBox);
        Assert.That((idleEmpty.IsChecked, idleEmpty.IsIndeterminate), Is.EqualTo((false, false)));
        Assert.That(idleEmptyPaint.Images, Is.Empty);

        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        try
        {
            coordinator.Update(viewport);
            (CheckBoxDrawing heldEmpty, RecordingContext heldEmptyPaint, _) =
                CaptureAndDrawCheckBox(coordinator, checkBox);
            Assert.That((heldEmpty.IsChecked, heldEmpty.IsIndeterminate, heldEmpty.IsPressed),
                Is.EqualTo((false, false, true)));
            Assert.That(heldEmptyPaint.Images, Is.Empty);
            Assert.That(heldEmptyPaint.Fills, Has.Count.EqualTo(idleEmptyPaint.Fills.Count),
                "Pressing an empty box adds no interior mark fill.");
            Assert.That(heldEmptyPaint.Fills.Any(fill => fill.Bounds == emptyBounds), Is.False);
        }
        finally
        {
            coordinator.PointerReleased(pressX, pressY);
        }

        Assert.That(checkBox.CheckState, Is.EqualTo(CheckBoxCheckState.Checked));
        Assert.That(stateChanges, Is.EqualTo([
            CheckBoxCheckState.Indeterminate,
            CheckBoxCheckState.Unchecked,
            CheckBoxCheckState.Checked]));
        Assert.That(checkedChanges, Is.EqualTo([false, true]));
    }

    [Test]
    public void SuppliedThemeCheckboxMarksUseThePaintedFaceAndStayInsideTheBorder()
    {
        (string Name, StyleSheet Theme)[] themes =
        [
            ("Gubb Light", SuppliedThemes.GubbLight),
            ("Gubb Dark", SuppliedThemes.GubbDark),
            ("Gubb Vivid", SuppliedThemes.GubbVivid),
            ("Windows XP Blue", SuppliedThemes.WindowsXpBlue),
            ("Windows 7", SuppliedThemes.Windows7)
        ];

        foreach ((string name, StyleSheet theme) in themes)
        {
            using var root = new UiRoot();
            root.SetThemeStyleSheets([theme]);
            var checkBox = new CheckBox { CheckState = CheckBoxCheckState.Checked };
            checkBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            checkBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(24));
            checkBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            root.AddChild(checkBox);

            using var coordinator = new ControlCoordinator(root, static () => { });
            var viewport = new LogicalBounds(0, 0, 40, 40);
            coordinator.Update(viewport);
            RgbaColor surfaceBackground = root.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
                out EffectiveStyle<RgbaColor?> background) && background.Value is { } paintedBackground
                ? paintedBackground
                : throw new AssertionException($"{name} theme did not resolve its painted surface background.");

            AssertMarker(name, "checked", CaptureAndDrawCheckBox(coordinator, checkBox), surfaceBackground);

            checkBox.IsEnabled = false;
            coordinator.Update(viewport);
            AssertMarker(name, "disabled", CaptureAndDrawCheckBox(coordinator, checkBox), surfaceBackground);

            checkBox.IsEnabled = true;
            coordinator.Update(viewport);
            Assert.That(coordinator.PointerPressed(12, 12), Is.True, $"{name} accepts an ordinary marker press.");
            try
            {
                coordinator.Update(viewport);
                AssertMarker(name, "held", CaptureAndDrawCheckBox(coordinator, checkBox), surfaceBackground);
                Assert.That(checkBox.CheckState, Is.EqualTo(CheckBoxCheckState.Checked),
                    $"{name} changes state only after the pointer is released.");
            }
            finally
            {
                coordinator.PointerReleased(12, 12);
            }

        }

        static void AssertMarker(string themeName, string state,
            (CheckBoxDrawing Drawing, RecordingContext Paint, LogicalBounds MarkerFace) captured,
            RgbaColor surfaceBackground)
        {
            CheckBoxDrawing drawing = captured.Drawing;
            ChoiceArtworkState? artwork = drawing.ChoiceArtwork;
            RgbaColor mark = drawing.Foreground;
            if (artwork?.MarkImage is { } icon)
            {
                mark = icon.Foreground;
            }
            else if (artwork is { ExplicitForeground: false, Mark: { } authoredMark })
            {
                mark = new RgbaColor(authoredMark.R, authoredMark.G, authoredMark.B, 255);
            }
            RgbaColor face = captured.Paint.RgbaFills
                .Where(fill => fill.Bounds == captured.MarkerFace)
                .Select(fill => (RgbaColor?)fill.Colour).LastOrDefault()
                ?? captured.Paint.Rounded.Where(box => box.Bounds == captured.MarkerFace)
                    .Select(box => box.Background).LastOrDefault()
                ?? surfaceBackground;
            Assert.That((mark.R, mark.G, mark.B), Is.Not.EqualTo((face.R, face.G, face.B)),
                $"{themeName} {state} mark pixels differ from the face actually painted beneath them.");

            if (artwork?.MarkImage is { } markImage)
            {
                var drawnMark = captured.Paint.Images.Single();
                foreach (int size in new[] { 16, 24 })
                {
                    DecodedRasterImage raster = markImage.Resolve(size, size);
                    byte[] pixels = raster.RgbaPixels.ToArray();
                    int[] visible = Enumerable.Range(0, size * size)
                        .Where(index => pixels[index * 4 + 3] != 0).ToArray();
                    Assert.That(visible, Is.Not.Empty, $"{themeName} {state} SVG mark has visible pixels at {size}px.");
                    Assert.That(visible.All(index =>
                        pixels[index * 4] == mark.R && pixels[index * 4 + 1] == mark.G && pixels[index * 4 + 2] == mark.B),
                        Is.True, $"{themeName} {state} SVG mark keeps its resolved tint at {size}px.");
                    foreach (int index in visible)
                    {
                        double x = drawnMark.Bounds.X + (index % size + 0.5) * drawnMark.Bounds.Width / size;
                        double y = drawnMark.Bounds.Y + (index / size + 0.5) * drawnMark.Bounds.Height / size;
                        Assert.That(x, Is.GreaterThanOrEqualTo(captured.MarkerFace.X + 1));
                        Assert.That(y, Is.GreaterThanOrEqualTo(captured.MarkerFace.Y + 1));
                        Assert.That(x, Is.LessThanOrEqualTo(captured.MarkerFace.Right - 1));
                        Assert.That(y, Is.LessThanOrEqualTo(captured.MarkerFace.Bottom - 1));
                        Assert.That((pixels[index * 4], pixels[index * 4 + 1], pixels[index * 4 + 2]),
                            Is.Not.EqualTo((face.R, face.G, face.B)));
                    }
                }
            }
            else
            {
                var markFills = captured.Paint.RgbaFills.Where(fill => fill.Colour == mark &&
                    fill.Bounds.X >= captured.MarkerFace.X + 1 && fill.Bounds.Y >= captured.MarkerFace.Y + 1 &&
                    fill.Bounds.Right <= captured.MarkerFace.Right - 1 &&
                    fill.Bounds.Bottom <= captured.MarkerFace.Bottom - 1).ToArray();
                Assert.That(markFills, Is.Not.Empty, $"{themeName} {state} square mark is drawn with its resolved tint.");
                Assert.That(captured.Paint.RgbaFills.Where(fill => fill.Colour == mark).All(fill =>
                    markFills.Contains(fill)), Is.True, $"{themeName} {state} mark strokes stay inside the border.");
            }
        }
    }

    [Test]
    public void HeldSquareCheckBoxKeepsBlackMarksOverItsAuthoredActiveFace()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
        var checkBox = new CheckBox
        {
            Id = "held-square",
            ThreeState = true,
            CheckState = CheckBoxCheckState.Checked
        };
        checkBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        checkBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        checkBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        root.AddChild(checkBox);

        RgbColor white = RgbColor.White;
        RgbaColor black = new(0, 0, 0, 255);
        RgbColor blackOpaque = new(0, 0, 0);
        RgbColor activeFace = new(187, 221, 245);
        StyleSheet colours = new(
        [
            new StyleRule("#held-square",
                new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(black)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceFaceColor, StyleValue<RgbColor?>.From(white)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceEdgeColor, StyleValue<RgbColor?>.From(blackOpaque))),
            new StyleRule("#held-square:active:enabled",
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceFaceColor, StyleValue<RgbColor?>.From(activeFace)))
        ]);
        root.SetStyleSheets([colours]);

        using var coordinator = new ControlCoordinator(root, static () => { });
        var viewport = new LogicalBounds(0, 0, 140, 48);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(checkBox, out LogicalBounds bounds, out _), Is.True);
        double pressX = bounds.X + 10;
        double pressY = bounds.Y + 10;

        (CheckBoxDrawing idle, RecordingContext idlePaint, LogicalBounds markerFace) =
            CaptureAndDrawCheckBox(coordinator, checkBox);
        Assert.That(idle.Foreground, Is.EqualTo(black));
        Assert.That(idlePaint.Fills, Does.Contain((markerFace, white)));

        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        try
        {
            coordinator.Update(viewport);
            (CheckBoxDrawing held, RecordingContext heldPaint, LogicalBounds heldFace) =
                CaptureAndDrawCheckBox(coordinator, checkBox);
            Assert.That((held.IsChecked, held.IsPressed, held.Foreground),
                Is.EqualTo((true, true, black)));
            Assert.That(heldFace, Is.EqualTo(markerFace));
            Assert.That(heldPaint.Fills, Does.Contain((markerFace, activeFace)));
            Assert.That(heldPaint.Fills.Any(fill => fill.Colour == blackOpaque &&
                fill.Bounds.Width >= markerFace.Width - 0.01 && fill.Bounds.Height >= markerFace.Height - 0.01), Is.False,
                "The pressed state must not paint a black interior over the authored active face.");
            Assert.That(heldPaint.Images, Has.Count.EqualTo(idlePaint.Images.Count),
                "The held checked state keeps its mark image over the authored face.");
        }
        finally
        {
            coordinator.PointerReleased(pressX, pressY);
        }

        coordinator.Update(viewport);
        Assert.That(checkBox.CheckState, Is.EqualTo(CheckBoxCheckState.Indeterminate));
        Assert.That(coordinator.PointerPressed(pressX, pressY), Is.True);
        try
        {
            coordinator.Update(viewport);
            (CheckBoxDrawing heldMixed, RecordingContext heldMixedPaint, LogicalBounds mixedFace) =
                CaptureAndDrawCheckBox(coordinator, checkBox);
            Assert.That((heldMixed.IsIndeterminate, heldMixed.IsPressed, heldMixed.Foreground),
                Is.EqualTo((true, true, black)));
            Assert.That(heldMixedPaint.Fills, Does.Contain((mixedFace, activeFace)));
            double markSize = Math.Min(heldMixed.MarkExtent * 0.8, Math.Min(mixedFace.Width, mixedFace.Height) - 4);
            var dash = new LogicalBounds(mixedFace.X + (mixedFace.Width - markSize) / 2,
                mixedFace.Y + (mixedFace.Height - markSize) / 2, markSize, markSize);
            Assert.That(heldMixedPaint.RgbaFills, Does.Contain((dash, black)),
                "The mixed mark remains black and inside the contrasting held face.");
        }
        finally
        {
            coordinator.PointerReleased(pressX, pressY);
        }
    }

    private static (CheckBoxDrawing Drawing, RecordingContext Paint, LogicalBounds MarkerFace)
        CaptureAndDrawCheckBox(ControlCoordinator coordinator, CheckBox checkBox)
    {
        using ControlFrame frame = coordinator.Capture();
        CapturedControl captured = frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, checkBox));
        var drawing = (CheckBoxDrawing)(captured.Drawing ??
            throw new InvalidOperationException("The checkbox frame did not contain its drawing."));
        var paint = new RecordingContext();
        frame.Draw(paint, captured.Bounds);
        double side = Math.Min(drawing.MarkerSize, Math.Min(captured.Bounds.Width, captured.Bounds.Height));
        double inset = Math.Min(drawing.MarkerInset, side / 4);
        var markerFace = new LogicalBounds(captured.Bounds.X + inset, captured.Bounds.Y + inset,
            Math.Max(0, side - inset * 2), Math.Max(0, side - inset * 2));
        return (drawing, paint, markerFace);
    }

    private static void AssertCapturedImagePixelsAndBoundsEqual(RecordingContext expected, RecordingContext actual)
    {
        Assert.That(actual.Images, Has.Count.EqualTo(expected.Images.Count));
        for (int index = 0; index < expected.Images.Count; index++)
        {
            var expectedImage = expected.Images[index];
            var actualImage = actual.Images[index];
            Assert.That(actualImage.Bounds, Is.EqualTo(expectedImage.Bounds));
            Assert.That((actualImage.Source.Width, actualImage.Source.Height),
                Is.EqualTo((expectedImage.Source.Width, expectedImage.Source.Height)));
            byte[] expectedPixels = expectedImage.Source.RgbaPixels.ToArray();
            byte[] actualPixels = actualImage.Source.RgbaPixels.ToArray();
            Assert.That(actualPixels, Is.EqualTo(expectedPixels));
            Assert.That(actualPixels.Chunk(4).Any(pixel => pixel[3] != 0), Is.True,
                "The captured checkbox mark has visible pixels.");
        }
    }

    [Test]
    public void GroupBoxCaptionUsesCompiledWrappingAndRestoresItAfterAuthoredNoWrap()
    {
        const string captionText = "Group captions wrap at ordinary word boundaries";
        var root = new UiRoot();
        var group = new GroupBox { Caption = captionText };
        group.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        group.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        root.AddChild(group);
        Label caption = UiNode.EnumerateAllElements(group).OfType<Label>().Single();
        var viewport = new LogicalBounds(0, 0, 360, 240);

        PreparedTextLayout PrepareCaption(string text, string? _, double size, double width,
            FontWeight __ = default, bool wrap = true, TextSpacing spacing = default)
        {
            const double glyphAdvance = 7;
            double lineHeight = size * 1.2;
            double lineLimit = wrap ? width : Math.Max(width, text.Length * glyphAdvance);
            var lines = new List<List<PreparedGlyph>> { new() };
            double lineWidth = 0;
            int sourceIndex = 0;
            foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                double wordWidth = word.Length * glyphAdvance;
                double nextWidth = lineWidth == 0 ? wordWidth : lineWidth + glyphAdvance + wordWidth;
                if (lines[^1].Count != 0 && nextWidth > lineLimit)
                {
                    lines.Add([]);
                    lineWidth = 0;
                    nextWidth = wordWidth;
                }
                if (lineWidth != 0)
                {
                    lines[^1].Add(new PreparedGlyph(1, glyphAdvance, 0, 0, 0, sourceIndex++));
                    lineWidth += glyphAdvance;
                }
                foreach (char _character in word)
                {
                    lines[^1].Add(new PreparedGlyph(1, glyphAdvance, 0, 0, 0, sourceIndex++));
                    lineWidth += glyphAdvance;
                }
            }
            PreparedTextLine[] preparedLines = lines.Select((glyphs, index) =>
                new PreparedTextLine(size + index * lineHeight, glyphs, lineHeight)).ToArray();
            return new PreparedTextLayout(size, width, preparedLines.Length * lineHeight, preparedLines);
        }

        PreparedInlineTextLayout PrepareInline(IReadOnlyList<InlineTextRun> runs, string? family, double size,
            double width, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight = default, TextSpacing spacing = default)
        {
            string text = string.Concat(runs.Where(run => run.Kind == InlineRunKind.Text).Select(run => run.Text));
            PreparedTextLayout layout = PrepareCaption(text, family, size, width, weight,
                wrap: whiteSpace == WhiteSpaceMode.Normal);
            return new PreparedInlineTextLayout(layout, new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        }

        using var coordinator = new ControlCoordinator(root, static () => { },
            (text, family, size, width, weight, spacing) => PrepareCaption(text, family, size, width, weight, wrap: true, spacing: spacing),
            PrepareInline, measureText: MeasureText);

        (PreparedTextLayout Layout, LayoutBox Bounds) CaptureCaption()
        {
            coordinator.Update(viewport);
            Assert.That(caption.TryGetEffectiveStyle(StyleProperties.WhiteSpace, out EffectiveStyle<WhiteSpaceMode> whiteSpace), Is.True);
            Assert.That(whiteSpace.Value, Is.EqualTo(WhiteSpaceMode.Normal));
            Assert.That(whiteSpace.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
            Assert.That(root.TryGetLayoutBounds(group, out LayoutBox groupBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(caption, out LayoutBox captionBounds), Is.True);
            using ControlFrame frame = coordinator.Capture();
            PreparedLabelDrawing drawing = (PreparedLabelDrawing)(frame.DrawOrder.Single(entry =>
                ReferenceEquals(entry.Origin, caption)).Drawing
                ?? throw new InvalidOperationException("The GroupBox caption has no captured prepared drawing."));
            Assert.That(drawing.Layout.Lines.Count, Is.GreaterThan(1),
                "The caption must wrap at its narrow GroupBox content width.");
            Assert.That(captionBounds.BorderBox.Width, Is.LessThan(groupBounds.BorderBox.Width));
            Assert.That(captionBounds.BorderBox.X, Is.GreaterThanOrEqualTo(groupBounds.BorderBox.X));
            Assert.That(captionBounds.BorderBox.Right, Is.LessThanOrEqualTo(groupBounds.BorderBox.Right));
            Assert.That(captionBounds.BorderBox.Bottom, Is.LessThanOrEqualTo(groupBounds.BorderBox.Bottom));
            Assert.That(captionBounds.BorderBox.Height, Is.EqualTo(drawing.Layout.Height).Within(0.001));
            Assert.That(drawing.Layout.Width, Is.EqualTo(captionBounds.ContentBox.Width).Within(0.001));
            return (drawing.Layout, captionBounds);
        }

        var normal = CaptureCaption();
        Assert.That(caption.Text, Is.EqualTo(captionText));

        root.SetStyleSheets([new StyleSheet([new StyleRule(".group-box-caption",
            new StyleDeclaration<WhiteSpaceMode>(StyleProperties.WhiteSpace,
                StyleValue<WhiteSpaceMode>.From(WhiteSpaceMode.NoWrap)))])]);
        coordinator.Update(viewport);
        Assert.That(caption.TryGetEffectiveStyle(StyleProperties.WhiteSpace, out EffectiveStyle<WhiteSpaceMode> authored), Is.True);
        Assert.That(authored.Value, Is.EqualTo(WhiteSpaceMode.NoWrap));
        Assert.That(authored.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        using ControlFrame nowrapFrame = coordinator.Capture();
        PreparedLabelDrawing nowrapDrawing = (PreparedLabelDrawing)(nowrapFrame.DrawOrder.Single(entry =>
            ReferenceEquals(entry.Origin, caption)).Drawing
            ?? throw new InvalidOperationException("The authored GroupBox caption has no captured prepared drawing."));
        Assert.That(nowrapDrawing.Layout.Lines, Has.Count.EqualTo(1));
        Assert.That(nowrapDrawing.Layout.Lines[0].Glyphs.Count, Is.GreaterThan(0));
        Assert.That(normal.Layout.Lines.Count, Is.GreaterThan(nowrapDrawing.Layout.Lines.Count));

        root.SetStyleSheets([]);
        var reset = CaptureCaption();
        Assert.That(reset.Layout.Lines.Count, Is.EqualTo(normal.Layout.Lines.Count));
        Assert.That(reset.Bounds.BorderBox.Height, Is.EqualTo(normal.Bounds.BorderBox.Height));
    }

    [Test]
    public void CheckedToggleDrawsExplicitMarkerStripesBeforeCaption()
    {
        var context = new RecordingContext();
        LogicalBounds bounds = new(0, 0, 80, 24);
        new ControlFrame([
            new CapturedControl(new ToggleButtonDrawing("Mode", ForegroundInk, 12, null, null, TextAlignment.Left,
                IsChecked: true, IsPressed: false, HasFocus: false) { CheckedMarkHeight = 3 }, bounds, bounds, null, false, bounds)
        ]).Draw(context, bounds);

        Assert.That(context.Fills.Take(2).Select(fill => fill.Bounds), Is.EqualTo([
            new LogicalBounds(0, 0, 40, 3), new LogicalBounds(40, 0, 40, 3)]));
        Assert.That(context.Fills[0].Colour, Is.EqualTo(new RgbColor(28, 28, 28)));
        Assert.That(context.Fills[1].Colour, Is.EqualTo(new RgbColor(238, 238, 238)));
        Assert.That(context.Texts.Single().Text, Is.EqualTo("Mode"));
        Assert.That(context.Texts.Single().VerticalCenter, Is.True);
    }

    [TestCase(0, 0)]
    [TestCase(100, 84)]
    public void SliderPlacesThumbAtTheRequestedEndpoint(int value, double expectedX)
    {
        var context = new RecordingContext();
        new SliderDrawing(value, 0, 100, ForegroundInk, Track).Draw(context, 100, 24);

        Assert.That(context.Fills.Single(fill => fill.Colour == Track).Bounds, Is.EqualTo(new LogicalBounds(8, 10, 84, 4)));
        Assert.That(context.Fills.Single(fill => fill.Colour == Ink).Bounds, Is.EqualTo(new LogicalBounds(expectedX, 4, 16, 16)));
    }

    [Test]
    public void XpSliderAndCheckedCheckBoxCaptureTypedAndDeferredInitialResetsWithoutChangingStockArt()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
        var stockSlider = CreateSlider("stock-slider");
        var typedSlider = CreateSlider("typed-slider");
        var variableSlider = CreateSlider("variable-slider");
        var stockCheckBox = CreateCheckBox("stock-checkbox");
        var typedCheckBox = CreateCheckBox("typed-checkbox");
        var variableCheckBox = CreateCheckBox("variable-checkbox");
        foreach (UiElement control in new UiElement[] { stockSlider, typedSlider, variableSlider, stockCheckBox, typedCheckBox, variableCheckBox })
            root.AddChild(control);

        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".typed-slider", new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.Initial)),
            new StyleRule(".variable-slider", Deferred("color", "var(--missing, initial)")),
            new StyleRule(".typed-checkbox", new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceMarkColor, StyleValue<RgbColor?>.Initial)),
            new StyleRule(".variable-checkbox", Deferred("-gubb-choice-mark-color", "var(--missing, initial)"))
        ])]);

        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, 160, 200);
        coordinator.Update(viewport);
        using ControlFrame frame = coordinator.Capture();

        var stockSliderDrawing = (SliderDrawing)DrawingFor(stockSlider);
        var typedSliderDrawing = (SliderDrawing)DrawingFor(typedSlider);
        var variableSliderDrawing = (SliderDrawing)DrawingFor(variableSlider);
        Assert.That(stockSliderDrawing.CompiledFace?.BackgroundImage, Is.Not.Null,
            "The ordinary XP slider keeps its compiled thumb art when it has no reset declaration.");
        Assert.That(stockSliderDrawing.TrackColor, Is.EqualTo(new RgbColor(127, 157, 185)));
        Assert.That(typedSliderDrawing.Foreground, Is.EqualTo(StyleProperties.Color.InitialValue));
        Assert.That(typedSliderDrawing.Foreground, Is.Not.EqualTo(stockSliderDrawing.Foreground));
        Assert.That(typedSliderDrawing.CompiledFace?.BackgroundImage, Is.Not.Null,
            "An authored initial colour does not suppress the independently resolved XP thumb artwork.");
        Assert.That(variableSliderDrawing.Foreground, Is.EqualTo(typedSliderDrawing.Foreground));
        Assert.That(variableSliderDrawing.TrackColor, Is.EqualTo(typedSliderDrawing.TrackColor));
        Assert.That(variableSliderDrawing.CompiledFace, Is.EqualTo(typedSliderDrawing.CompiledFace));
        Assert.That(typedSliderDrawing.TrackTopEdgeColor, Is.EqualTo(new RgbColor(127, 157, 185)));
        Assert.That(typedSliderDrawing.TrackBottomEdgeColor, Is.EqualTo(RgbColor.White));
        Assert.That(variableSliderDrawing.TrackTopEdgeColor, Is.EqualTo(new RgbColor(127, 157, 185)));
        Assert.That(variableSliderDrawing.TrackBottomEdgeColor, Is.EqualTo(RgbColor.White));
        var stockSliderInk = Draw(stockSliderDrawing, 100, 24);
        var typedSliderInk = Draw(typedSliderDrawing, 100, 24);
        var variableSliderInk = Draw(variableSliderDrawing, 100, 24);
        Assert.That(typedSliderInk.Fills, Is.EqualTo(variableSliderInk.Fills));
        Assert.That(typedSliderInk.Fills, Is.EqualTo(stockSliderInk.Fills),
            "Resetting the foreground leaves the supplied XP slider artwork unchanged.");
        Assert.That(stockSliderInk.Fills.Any(fill => fill.Colour == stockSliderDrawing.TrackColor), Is.True);
        Assert.That(typedSliderInk.Fills.Any(fill => fill.Colour == typedSliderDrawing.TrackColor), Is.True);
        CapturedBoxDecoration xpSliderFace = stockSliderDrawing.CompiledFace!;
        var xpThumbBounds = new LogicalBounds(42, 4, 16, 16);
        var xpGradientBounds = new LogicalBounds(xpThumbBounds.X + xpSliderFace.Left.Width,
            xpThumbBounds.Y + xpSliderFace.Top.Width,
            xpThumbBounds.Width - xpSliderFace.Left.Width - xpSliderFace.Right.Width,
            xpThumbBounds.Height - xpSliderFace.Top.Width - xpSliderFace.Bottom.Width);
        var expectedXpBands = ExpectedGradientBands(xpSliderFace.BackgroundImage!, xpGradientBounds);
        var actualXpBands = stockSliderInk.RgbaFills.Where(fill => fill.Bounds.X >= xpGradientBounds.X &&
            fill.Bounds.Y >= xpGradientBounds.Y && fill.Bounds.Right <= xpGradientBounds.Right &&
            fill.Bounds.Bottom <= xpGradientBounds.Bottom).ToArray();
        Assert.That(actualXpBands, Has.Length.EqualTo(expectedXpBands.Count),
            "The no-reset capture paints every independently sampled XP thumb gradient band.");
        for (int index = 0; index < expectedXpBands.Count; index++)
        {
            Assert.That(actualXpBands[index].Bounds, Is.EqualTo(new LogicalBounds(xpGradientBounds.X,
                expectedXpBands[index].Top, xpGradientBounds.Width,
                expectedXpBands[index].Bottom - expectedXpBands[index].Top)));
            Assert.That(actualXpBands[index].Colour, Is.EqualTo(expectedXpBands[index].Colour));
        }

        var stockCheckDrawing = (CheckBoxDrawing)DrawingFor(stockCheckBox);
        var typedCheckDrawing = (CheckBoxDrawing)DrawingFor(typedCheckBox);
        var variableCheckDrawing = (CheckBoxDrawing)DrawingFor(variableCheckBox);
        Assert.That(stockCheckDrawing.IsChecked, Is.True);
        Assert.That(stockCheckDrawing.ChoiceArtwork?.Mark, Is.EqualTo(new RgbColor(28, 75, 143)),
            "The ordinary checked XP checkbox keeps its themed mark colour without a reset declaration.");
        Assert.That(typedCheckDrawing.IsChecked, Is.True);
        Assert.That(typedCheckDrawing.ChoiceArtwork?.Mark, Is.Null);
        Assert.That(variableCheckDrawing.ChoiceArtwork?.Mark, Is.Null);
        Assert.That(variableCheckDrawing.ChoiceArtwork.HasValue, Is.True);
        Assert.That(typedCheckDrawing.ChoiceArtwork.HasValue, Is.True);
        AssertChoiceArtworkEquivalent(typedCheckDrawing.ChoiceArtwork!.Value, variableCheckDrawing.ChoiceArtwork!.Value);
        Assert.That(typedCheckDrawing.ChoiceArtwork?.ExplicitForeground, Is.False);
        Assert.That(variableCheckDrawing.ChoiceArtwork?.ExplicitForeground, Is.False);
        Assert.That(variableCheckDrawing.Foreground, Is.EqualTo(typedCheckDrawing.Foreground));
        var stockCheckInk = Draw(stockCheckDrawing, 24, 24);
        var typedCheckInk = Draw(typedCheckDrawing, 24, 24);
        var variableCheckInk = Draw(variableCheckDrawing, 24, 24);
        Assert.That(typedCheckInk.Fills, Is.EqualTo(variableCheckInk.Fills));
        Assert.That(stockCheckDrawing.ChoiceArtwork?.MarkImage, Is.Not.Null,
            "The ordinary XP checkbox keeps its bundled checked-mark image.");
        var stockMark = stockCheckInk.Images.Single();
        Assert.That(stockMark.Bounds, Is.EqualTo(new LogicalBounds(2, 2, 16, 16)));
        Assert.That(stockMark.Source.Width, Is.EqualTo(16));
        Assert.That(stockMark.Source.Height, Is.EqualTo(16));
        Assert.That(stockCheckDrawing.ChoiceArtwork!.Value.MarkImage!.Value.Source, Is.TypeOf<SvgImage>(),
            "The stock checkbox mark is the scale-aware SVG artwork.");
        byte[] stockPixels = stockMark.Source.RgbaPixels.ToArray();
        AssertTintedTickPixels(stockPixels, new RgbaColor(28, 75, 143, 255), "stock XP mark", 16);
        Assert.That(stockPixels, Is.EqualTo(ResolveRaster(stockCheckDrawing.ChoiceArtwork!.Value.MarkImage, 16, 16).RgbaPixels.ToArray()),
            "The stock draw carries the SVG after applying its current theme tint.");

        DecodedRasterImage highDpiMark = ResolveRaster(stockCheckDrawing.ChoiceArtwork!.Value.MarkImage, 24, 24);
        Assert.That(highDpiMark.Width, Is.EqualTo(24), "The captured SVG can be resolved at 150% of its 16-pixel slot.");
        Assert.That(highDpiMark.Height, Is.EqualTo(24));
        AssertTintedTickPixels(highDpiMark.RgbaPixels.ToArray(), new RgbaColor(28, 75, 143, 255), "150% XP mark", 24);

        var typedMark = typedCheckInk.Images.Single();
        var variableMark = variableCheckInk.Images.Single();
        Assert.That(typedMark.Bounds, Is.EqualTo(new LogicalBounds(2, 2, 16, 16)));
        Assert.That(variableMark.Bounds, Is.EqualTo(new LogicalBounds(2, 2, 16, 16)));
        Assert.That(typedMark.Source.Width, Is.EqualTo(16));
        Assert.That(typedMark.Source.Height, Is.EqualTo(16));
        Assert.That(variableMark.Source.Width, Is.EqualTo(16));
        Assert.That(variableMark.Source.Height, Is.EqualTo(16));
        byte[] typedPixels = typedMark.Source.RgbaPixels.ToArray();
        byte[] variablePixels = variableMark.Source.RgbaPixels.ToArray();
        AssertTintedTickPixels(typedPixels, typedCheckDrawing.Foreground, "typed initial reset mark", 16);
        AssertTintedTickPixels(variablePixels, variableCheckDrawing.Foreground, "deferred initial reset mark", 16);
        Assert.That(typedPixels, Is.EqualTo(variablePixels),
            "Typed and deferred initial resets paint the same complete mark image.");

        static void AssertTintedTickPixels(byte[] pixels, RgbaColor expectedTint, string description, int size)
        {
            Assert.That(pixels, Has.Length.EqualTo(size * size * 4), $"The {description} resolves to a {size}x{size} RGBA image.");
            byte[] alpha = Enumerable.Range(0, size * size).Select(index => pixels[index * 4 + 3]).ToArray();
            Assert.That(alpha.Any(value => value != 0), Is.True, $"The {description} has visible alpha.");
            Assert.That(alpha.Any(value => value == 255), Is.True, $"The {description} has opaque tick ink.");
            Assert.That(alpha.Any(value => value is > 0 and < 255), Is.True,
                $"The {description} keeps antialiased edge coverage from SVG rasterisation.");
            AssertTickPoint(3, 7, "short tick arm");
            AssertTickPoint(7, 10, "tick joint");
            AssertTickPoint(10, 5, "rising long tick arm");
            Assert.That(Enumerable.Range(0, size * size).Where(index => alpha[index] != 0).All(index =>
                pixels[index * 4] == expectedTint.R && pixels[index * 4 + 1] == expectedTint.G &&
                pixels[index * 4 + 2] == expectedTint.B), Is.True, $"The {description} uses its captured tint.");
            int[] visibleX = Enumerable.Range(0, size * size).Where(index => alpha[index] != 0)
                .Select(index => index % size).ToArray();
            int[] visibleY = Enumerable.Range(0, size * size).Where(index => alpha[index] != 0)
                .Select(index => index / size).ToArray();
            Assert.That(visibleX.Min(), Is.GreaterThanOrEqualTo(1), $"The {description} keeps a left margin.");
            Assert.That(visibleX.Max(), Is.LessThanOrEqualTo(size - 2), $"The {description} keeps a right margin.");
            Assert.That(visibleY.Min(), Is.GreaterThanOrEqualTo(1), $"The {description} keeps a top margin.");
            Assert.That(visibleY.Max(), Is.LessThanOrEqualTo(size - 2), $"The {description} keeps a bottom margin.");

            void AssertTickPoint(int xAt16Pixels, int yAt16Pixels, string part)
            {
                int x = (int)Math.Round(xAt16Pixels * size / 16d, MidpointRounding.AwayFromZero);
                int y = (int)Math.Round(yAt16Pixels * size / 16d, MidpointRounding.AwayFromZero);
                Assert.That(alpha[y * size + x], Is.GreaterThan(0), $"The {description} has the {part}.");
            }
        }

        CapturedControl FindCaptured(UiElement control) => frame.Controls.Single(item => ReferenceEquals(item.Origin, control));
        ControlDrawing DrawingFor(UiElement control) => FindCaptured(control).Drawing!;

        static Slider CreateSlider(string className)
        {
            var slider = new Slider();
            slider.AddClass(className);
            slider.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            slider.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            slider.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            return slider;
        }

        static CheckBox CreateCheckBox(string className)
        {
            var checkBox = new CheckBox { IsChecked = true };
            checkBox.AddClass(className);
            checkBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            checkBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(24));
            checkBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            return checkBox;
        }

        static RecordingContext Draw(ControlDrawing drawing, double width, double height)
        {
            var context = new RecordingContext();
            drawing.Draw(context, width, height);
            return context;
        }

        static object Deferred(string key, string value) => CompiledUiRegistry.CreateDefault().MakeDeclaration(
            new CompiledStyleValue(key, StyleKeyword.Value, CompiledValue.From(value),
                DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand));
    }

    [Test]
    public void XpRadioAndListViewChoiceArtworkKeepsItsThemeAndVectorShapeAcrossThemeCopies()
    {
        RgbaColor accent = new(12, 34, 56, 255);
        foreach (StyleSheet theme in new[]
        {
            SuppliedThemes.WindowsXpBlue,
            LoadIndependentTheme("Gubb.Themes.WindowsXpBlue.gubb")
        })
        {
            using var root = new UiRoot();
            root.SetThemeStyleSheets([theme]);
            var group = new RadioButtonGroup(root);
            var radio = new RadioButton(group);
            radio.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            radio.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(24));
            radio.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            var list = new ListView([new ListViewColumn("Value", 100)]);
            list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
            list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
            var item = new ListViewItem(["Selected"]) { IsChecked = true };
            list.AddItem(item);
            list.SelectedItem = item;
            root.AddChild(radio);
            root.AddChild(list);
            group.SelectedButton = radio;
            radio.LocalStyle.Set(StyleProperties.Color, accent);
            using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
            coordinator.Update(new LogicalBounds(0, 0, 180, 120));

            var radioDrawing = (RadioButtonDrawing)radio.CaptureDrawing();
            Assert.That(radioDrawing.ChoiceArtwork?.MarkImage, Is.Not.Null,
                "The stock XP radio mark remains compiled artwork for the supplied and independently loaded sheet.");
            Assert.That(radioDrawing.ChoiceArtwork!.Value.MarkImage!.Value.Source, Is.TypeOf<SvgImage>(),
                "The stock radio mark is a scalable SVG rather than an embedded bitmap.");
            var radioContext = new RecordingContext { SupportsRasterImages = true };
            radioDrawing.Draw(radioContext, 24, 24);
            Assert.That(radioContext.Rounded[0].Bounds, Is.EqualTo(new LogicalBounds(2, 2, 16, 16)),
                "A 20 px marker with the 2 px authored inset paints a 16 px face.");
            Assert.That(radioContext.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(5, 5, 10, 10)));
            DecodedRasterImage radioMark = ResolveRaster(radioDrawing.ChoiceArtwork.Value.MarkImage, 10, 10);
            Assert.That(radioMark.RgbaPixels.ToArray().Chunk(4).Any(pixel => pixel[3] != 0), Is.True,
                "The checked radio retains visible mark pixels inside the existing 10 px slot.");
            Assert.That(radioMark.RgbaPixels.ToArray().Chunk(4).Where(pixel => pixel[3] != 0)
                .All(pixel => pixel[0] == accent.R && pixel[1] == accent.G && pixel[2] == accent.B), Is.True,
                "The stock SVG mark continues to use the themed radio foreground.");

            ListViewRow row = UiNode.EnumerateAllElements(list).OfType<ListViewRow>()
                .Single(candidate => ReferenceEquals(candidate.Item, item));
            Assert.That(ListView.TryGetOwnedRow(row, out ListView owner, out ListViewItem? ownedItem, out bool header), Is.True);
            Assert.That(owner, Is.SameAs(list));
            Assert.That(ownedItem, Is.SameAs(item));
            Assert.That(header, Is.False);
            Assert.That(item.IsChecked, Is.True);
            Assert.That(list.SelectedItems, Does.Contain(item));
            row.AddClass("suppress-list-mark");
            row.LocalStyle.Set(StyleProperties.Color, accent);
            row.LocalStyle.Set(StyleProperties.ListViewCellInsetLeft, 4d);
            row.LocalStyle.Set(StyleProperties.ListViewCellInsetTop, 4d);
            row.LocalStyle.Set(StyleProperties.ListViewCellInsetRight, 4d);
            row.LocalStyle.Set(StyleProperties.ListViewCellInsetBottom, 4d);
            coordinator.Update(new LogicalBounds(0, 0, 180, 120));

            var uncheckedDrawing = (ListViewRowDrawing)row.CaptureDrawing();
            Assert.That(uncheckedDrawing.CheckState, Is.Null,
                "An owned row remains an ordinary caption until check boxes are enabled.");
            var uncheckedContext = new RecordingContext { SupportsRasterImages = true };
            uncheckedDrawing.Draw(uncheckedContext, 100, 30);
            Assert.That(uncheckedContext.Images, Is.Empty);
            Assert.That(uncheckedContext.Texts.Single().Bounds.X, Is.EqualTo(4));

            list.CheckBoxes = true;
            coordinator.Update(new LogicalBounds(0, 0, 180, 120));
            var checkedDrawing = (ListViewRowDrawing)row.CaptureDrawing();
            Assert.That(checkedDrawing.CheckState, Is.True);
            Assert.That(checkedDrawing.ChoiceArtwork?.MarkImage?.Source, Is.TypeOf<SvgImage>(),
                "An owned checked row uses the stock SVG once CheckBoxes is enabled after layout.");
            var checkedContext = new RecordingContext { SupportsRasterImages = true };
            checkedDrawing.Draw(checkedContext, 100, 30);
            var checkImage = checkedContext.Images.Single();
            Assert.That(checkImage.Bounds.X, Is.GreaterThanOrEqualTo(4));
            Assert.That(checkImage.Bounds.Y, Is.GreaterThanOrEqualTo(5));
            Assert.That(checkImage.Bounds.Right, Is.LessThanOrEqualTo(24));
            Assert.That(checkImage.Bounds.Bottom, Is.LessThanOrEqualTo(25),
                "The tinted mark stays inside the same inset marker slot used for row input.");
            byte[][] visibleMark = checkImage.Source.RgbaPixels.ToArray().Chunk(4)
                .Where(pixel => pixel[3] != 0).ToArray();
            Assert.That(visibleMark, Is.Not.Empty);
            Assert.That(visibleMark.All(pixel => pixel[0] == accent.R && pixel[1] == accent.G && pixel[2] == accent.B), Is.True,
                "The supplied SVG keeps the row's current foreground tint.");
            double checkedCaptionX = checkedContext.Texts.Single().Bounds.X;
            Assert.That(checkedCaptionX, Is.EqualTo(28),
                "The caption starts after the 24 px checkbox slot and the row's 4 px inset.");

            item.IsChecked = false;
            coordinator.Update(new LogicalBounds(0, 0, 180, 120));
            var uncheckedCheckboxDrawing = (ListViewRowDrawing)row.CaptureDrawing();
            var uncheckedCheckboxContext = new RecordingContext { SupportsRasterImages = true };
            uncheckedCheckboxDrawing.Draw(uncheckedCheckboxContext, 100, 30);
            Assert.That(uncheckedCheckboxDrawing.CheckState, Is.False);
            Assert.That(uncheckedCheckboxContext.Images, Is.Empty,
                "An unchecked item does not paint the selected mark image.");
            Assert.That(uncheckedCheckboxContext.Texts.Single().Bounds.X, Is.EqualTo(checkedCaptionX),
                "The checkbox slot keeps the caption aligned when the item is unchecked.");

            root.SetStyleSheets([new StyleSheet([
                new StyleRule(".listview-item.suppress-list-mark",
                    new StyleDeclaration<IconImage?>(StyleProperties.ChoiceMarkImage, StyleValue<IconImage?>.From(null)))])]);
            coordinator.Update(new LogicalBounds(0, 0, 180, 120));
            item.IsChecked = true;
            coordinator.Update(new LogicalBounds(0, 0, 180, 120));
            var suppressedDrawing = (ListViewRowDrawing)row.CaptureDrawing();
            var suppressedContext = new RecordingContext { SupportsRasterImages = true };
            suppressedDrawing.Draw(suppressedContext, 100, 30);
            Assert.That(suppressedDrawing.ChoiceArtwork?.MarkImage, Is.Null,
                "An explicit author value still suppresses the supplied row mark.");
            Assert.That(suppressedContext.Images, Is.Empty);
            Assert.That(suppressedContext.Fills.Count(fill => fill.Colour == new RgbColor(accent.R, accent.G, accent.B)),
                Is.Zero, "An explicit none value suppresses both image and primitive tick artwork.");

            root.SetStyleSheets([]);
            coordinator.Update(new LogicalBounds(0, 0, 180, 120));
            var resetDrawing = (ListViewRowDrawing)row.CaptureDrawing();
            Assert.That(resetDrawing.ChoiceArtwork?.MarkImage?.Source, Is.TypeOf<SvgImage>(),
                "Removing the override restores the supplied mark through the ordinary theme contribution.");
        }
    }

    [Test]
    public void ChoiceControlsApplyAndResetAuthoredMarkAndFocusMetricsWithAppearanceNone()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var checkBox = new CheckBox { IsChecked = true };
        checkBox.AddClass("authored-choice-checkbox");
        var group = new RadioButtonGroup(root);
        var radio = new RadioButton(group);
        radio.AddClass("authored-choice-radio");
        root.AddChild(checkBox);
        root.AddChild(radio);
        group.SelectedButton = radio;

        checkBox.SetInteractionState(focused: true, focusVisible: true);
        radio.SetInteractionState(focused: true, focusVisible: true);
        var resolver = new StyleResolver();
        resolver.Update(root);
        CheckBoxDrawing stockCheck = (CheckBoxDrawing)checkBox.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: true));
        RadioButtonDrawing stockRadio = (RadioButtonDrawing)radio.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: true));

        RgbColor face = new(207, 219, 231);
        RgbColor edge = new(91, 103, 115);
        RgbColor mark = new(173, 47, 61);
        RgbColor checkFocus = new(23, 127, 83);
        RgbColor radioFocus = new(37, 71, 151);

        StyleSheet Authored(ControlAppearance appearance) => new(
        [
            new StyleRule(".authored-choice-checkbox",
                new StyleDeclaration<ControlAppearance>(StyleProperties.Appearance, StyleValue<ControlAppearance>.From(appearance)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceFaceColor, StyleValue<RgbColor?>.From(face)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceEdgeColor, StyleValue<RgbColor?>.From(edge)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceMarkColor, StyleValue<RgbColor?>.From(mark)),
                new StyleDeclaration<double>(StyleProperties.ChoiceMarkerSize, StyleValue<double>.From(24)),
                new StyleDeclaration<double>(StyleProperties.ChoiceMarkerInset, StyleValue<double>.From(3)),
                new StyleDeclaration<double>(StyleProperties.ChoiceMarkerEdge, StyleValue<double>.From(1.5)),
                new StyleDeclaration<double>(StyleProperties.CheckBoxMarkExtent, StyleValue<double>.From(8)),
                new StyleDeclaration<double>(StyleProperties.CheckBoxFocusEdge, StyleValue<double>.From(2)),
                new StyleDeclaration<RgbColor>(StyleProperties.CheckBoxFocusFallbackColor, StyleValue<RgbColor>.From(checkFocus))),
            new StyleRule(".authored-choice-radio",
                new StyleDeclaration<ControlAppearance>(StyleProperties.Appearance, StyleValue<ControlAppearance>.From(appearance)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceFaceColor, StyleValue<RgbColor?>.From(face)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceEdgeColor, StyleValue<RgbColor?>.From(edge)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ChoiceMarkColor, StyleValue<RgbColor?>.From(mark)),
                new StyleDeclaration<double>(StyleProperties.ChoiceMarkerSize, StyleValue<double>.From(24)),
                new StyleDeclaration<double>(StyleProperties.ChoiceMarkerInset, StyleValue<double>.From(3)),
                new StyleDeclaration<double>(StyleProperties.ChoiceMarkerEdge, StyleValue<double>.From(2)),
                new StyleDeclaration<double>(StyleProperties.RadioButtonMarkExtent, StyleValue<double>.From(6)),
                new StyleDeclaration<double>(StyleProperties.RadioButtonFocusInset, StyleValue<double>.From(2)),
                new StyleDeclaration<double>(StyleProperties.RadioButtonFocusEdge, StyleValue<double>.From(2)),
                new StyleDeclaration<RgbColor>(StyleProperties.RadioButtonFocusFallbackColor, StyleValue<RgbColor>.From(radioFocus)))
        ]);

        root.SetStyleSheets([Authored(ControlAppearance.Auto)]);
        resolver.Update(root);
        var authoredCheck = (CheckBoxDrawing)checkBox.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: true));
        Assert.That(authoredCheck.IsChecked, Is.True);
        Assert.That(authoredCheck.HasFocus, Is.True);
        Assert.That(authoredCheck.MarkerSize, Is.EqualTo(24));
        Assert.That(authoredCheck.MarkerInset, Is.EqualTo(3));
        Assert.That(authoredCheck.MarkerEdge, Is.EqualTo(1.5));
        Assert.That(authoredCheck.MarkExtent, Is.EqualTo(8));
        Assert.That(authoredCheck.FocusEdge, Is.EqualTo(2));
        Assert.That(authoredCheck.FocusOutlineColor, Is.EqualTo(new RgbaColor(checkFocus.R, checkFocus.G, checkFocus.B, 255)));
        Assert.That(authoredCheck.ChoiceArtwork?.Face, Is.EqualTo(face));
        Assert.That(authoredCheck.ChoiceArtwork?.Edge, Is.EqualTo(edge));
        Assert.That(authoredCheck.ChoiceArtwork?.Mark, Is.EqualTo(mark));
        Assert.That(authoredCheck.ChoiceArtwork?.AppearanceNone, Is.False);
        var checkContext = new RecordingContext();
        authoredCheck.Draw(checkContext, 24, 24);
        Assert.That(checkContext.Fills, Does.Contain((new LogicalBounds(3, 3, 18, 18), face)));
        Assert.That(checkContext.Fills, Does.Contain((new LogicalBounds(3, 3, 18, 1.5), edge)));
        var authoredCheckMark = checkContext.Images.Single();
        Assert.That(authoredCheckMark.Bounds, Is.EqualTo(new LogicalBounds(3, 3, 18, 18)));
        AssertMarkTint(authoredCheckMark.Source, mark);
        Assert.That(checkContext.Fills, Does.Contain((new LogicalBounds(0, 0, 24, 2), checkFocus)));

        var authoredRadio = (RadioButtonDrawing)radio.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: true));
        Assert.That(authoredRadio.IsChecked, Is.True);
        Assert.That(authoredRadio.HasFocus, Is.True);
        Assert.That(authoredRadio.MarkerSize, Is.EqualTo(24));
        Assert.That(authoredRadio.MarkerInset, Is.EqualTo(3));
        Assert.That(authoredRadio.MarkerEdge, Is.EqualTo(2));
        Assert.That(authoredRadio.MarkExtent, Is.EqualTo(6));
        Assert.That(authoredRadio.FocusInset, Is.EqualTo(2));
        Assert.That(authoredRadio.FocusEdge, Is.EqualTo(2));
        Assert.That(authoredRadio.FocusFallback, Is.EqualTo(radioFocus));
        Assert.That(authoredRadio.ChoiceArtwork?.Face, Is.EqualTo(face));
        Assert.That(authoredRadio.ChoiceArtwork?.Edge, Is.EqualTo(edge));
        Assert.That(authoredRadio.ChoiceArtwork?.Mark, Is.EqualTo(mark));
        Assert.That(authoredRadio.ChoiceArtwork?.AppearanceNone, Is.False);
        var radioContext = new RecordingContext();
        authoredRadio.Draw(radioContext, 24, 24);
        Assert.That(radioContext.Rounded, Does.Contain((new LogicalBounds(3, 3, 18, 18), 9d,
            (RgbaColor?)new RgbaColor(face.R, face.G, face.B, byte.MaxValue), 2d, (RgbColor?)edge)));
        var authoredRadioMark = radioContext.Images.Single();
        Assert.That(authoredRadioMark.Bounds, Is.EqualTo(new LogicalBounds(9, 9, 6, 6)));
        AssertMarkTint(authoredRadioMark.Source, mark);
        Assert.That(radioContext.Rounded, Does.Contain((new LogicalBounds(5, 5, 14, 14), 7d,
            (RgbaColor?)null, 2d, (RgbColor?)radioFocus)));

        root.SetStyleSheets([Authored(ControlAppearance.None)]);
        resolver.Update(root);
        var noAppearanceCheck = (CheckBoxDrawing)checkBox.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: true));
        Assert.That(noAppearanceCheck.ChoiceArtwork?.AppearanceNone, Is.True);
        Assert.That(noAppearanceCheck.ChoiceArtwork?.CanDrawChoiceFace, Is.False);
        Assert.That(noAppearanceCheck.MarkExtent, Is.EqualTo(8));
        var noAppearanceCheckContext = new RecordingContext();
        noAppearanceCheck.Draw(noAppearanceCheckContext, 24, 24);
        Assert.That(noAppearanceCheckContext.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(8, 8, 8, 8)),
            "appearance:none retains the checked mark at the captured eight-pixel mark extent.");
        Assert.That(noAppearanceCheckContext.Fills, Does.Contain((new LogicalBounds(0, 0, 24, 2), checkFocus)));

        var noAppearanceRadio = (RadioButtonDrawing)radio.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: true));
        Assert.That(noAppearanceRadio.ChoiceArtwork?.AppearanceNone, Is.True);
        Assert.That(noAppearanceRadio.ChoiceArtwork?.CanDrawChoiceFace, Is.False);
        Assert.That(noAppearanceRadio.MarkExtent, Is.EqualTo(6));
        var noAppearanceRadioContext = new RecordingContext();
        noAppearanceRadio.Draw(noAppearanceRadioContext, 24, 24);
        Assert.That(noAppearanceRadioContext.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(9, 9, 6, 6)));
        Assert.That(noAppearanceRadioContext.Rounded, Does.Contain((new LogicalBounds(5, 5, 14, 14), 7d,
            (RgbaColor?)null, 2d, (RgbColor?)radioFocus)));

        root.SetStyleSheets([]);
        resolver.Update(root);
        var resetCheck = (CheckBoxDrawing)checkBox.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: true));
        var resetRadio = (RadioButtonDrawing)radio.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: true));
        Assert.That(resetCheck.MarkerSize, Is.EqualTo(stockCheck.MarkerSize));
        Assert.That(resetCheck.MarkerInset, Is.EqualTo(stockCheck.MarkerInset));
        Assert.That(resetCheck.MarkerEdge, Is.EqualTo(stockCheck.MarkerEdge));
        Assert.That(resetCheck.MarkExtent, Is.EqualTo(stockCheck.MarkExtent));
        Assert.That(resetCheck.FocusEdge, Is.EqualTo(stockCheck.FocusEdge));
        Assert.That(resetCheck.FocusOutlineColor, Is.EqualTo(stockCheck.FocusOutlineColor));
        var stockCheckContext = new RecordingContext();
        var resetCheckContext = new RecordingContext();
        stockCheck.Draw(stockCheckContext, 24, 24);
        resetCheck.Draw(resetCheckContext, 24, 24);
        Assert.That(resetCheckContext.Fills, Is.EqualTo(stockCheckContext.Fills));
        AssertImagesEqual(stockCheckContext, resetCheckContext);

        Assert.That(resetRadio.MarkerSize, Is.EqualTo(stockRadio.MarkerSize));
        Assert.That(resetRadio.MarkerInset, Is.EqualTo(stockRadio.MarkerInset));
        Assert.That(resetRadio.MarkerEdge, Is.EqualTo(stockRadio.MarkerEdge));
        Assert.That(resetRadio.MarkExtent, Is.EqualTo(stockRadio.MarkExtent));
        Assert.That(resetRadio.FocusInset, Is.EqualTo(stockRadio.FocusInset));
        Assert.That(resetRadio.FocusEdge, Is.EqualTo(stockRadio.FocusEdge));
        Assert.That(resetRadio.FocusFallback, Is.EqualTo(stockRadio.FocusFallback));
        var stockRadioContext = new RecordingContext();
        var resetRadioContext = new RecordingContext();
        stockRadio.Draw(stockRadioContext, 24, 24);
        resetRadio.Draw(resetRadioContext, 24, 24);
        Assert.That(resetRadioContext.Rounded, Is.EqualTo(stockRadioContext.Rounded));
        AssertImagesEqual(stockRadioContext, resetRadioContext);

        static void AssertMarkTint(DecodedRasterImage image, RgbColor expected)
        {
            byte[][] visiblePixels = image.RgbaPixels.ToArray().Chunk(4).Where(pixel => pixel[3] != 0).ToArray();
            Assert.That(visiblePixels, Is.Not.Empty);
            Assert.That(visiblePixels.All(pixel => pixel[0] == expected.R && pixel[1] == expected.G && pixel[2] == expected.B), Is.True);
        }

        static void AssertImagesEqual(RecordingContext expected, RecordingContext actual)
        {
            Assert.That(actual.Images.Select(image => image.Bounds), Is.EqualTo(expected.Images.Select(image => image.Bounds)));
            byte[][] expectedPixels = expected.Images.Select(image => image.Source.RgbaPixels.ToArray()).ToArray();
            byte[][] actualPixels = actual.Images.Select(image => image.Source.RgbaPixels.ToArray()).ToArray();
            Assert.That(actualPixels, Is.EqualTo(expectedPixels));
        }
    }

    [Test]
    public void ExpanderMarkerStyleDoesNotReplaceItsMeasuredCaptionOrHeaderAction()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
        var expander = new Expander("Details");
        Button header = expander.HeaderButton;
        var retainedContent = new UiElement { Tag = "div" };
        retainedContent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        retainedContent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        retainedContent.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        expander.Content.AddChild(retainedContent);
        root.AddChild(expander);

        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 320, 180);
        coordinator.Update(viewport);

        RecordingContext DrawCurrent()
        {
            coordinator.Update(viewport);
            using ControlFrame frame = coordinator.Capture();
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            Assert.That(context.Texts.Single(text => text.Text == "Details").Text, Is.EqualTo("Details"));
            Assert.That(expander.Content.InternalChildren.Single(), Is.SameAs(retainedContent));
            Assert.That(retainedContent.Parent, Is.SameAs(expander.Content));
            Assert.That(header, Is.SameAs(expander.HeaderButton));
            return context;
        }

        void ClickHeader()
        {
            Assert.That(coordinator.TryGetDisplayPlacement(header, out LogicalBounds bounds, out _), Is.True);
            double x = bounds.X + bounds.Width / 2;
            double y = bounds.Y + bounds.Height / 2;
            Assert.That(coordinator.PointerPressed(x, y), Is.True);
            coordinator.PointerReleased(x, y);
        }

        StyleSheet MarkerArtwork(CssArtworkImage? image) => new(
        [
            new StyleRule(".expander-marker", new StyleDeclaration<CssArtworkImage?>(StyleProperties.ButtonArtworkImage,
                StyleValue<CssArtworkImage?>.From(image)))
        ]);

        var expanded = DrawCurrent();
        Assert.That(expanded.Images, Has.Count.EqualTo(1));
        byte[] expandedPixels = expanded.Images.Single().Source.RgbaPixels.ToArray();
        Assert.That(expandedPixels, Is.Not.Empty);

        ClickHeader();
        Assert.That(expander.IsExpanded, Is.False);
        var collapsed = DrawCurrent();
        Assert.That(collapsed.Images, Has.Count.EqualTo(1));
        byte[] collapsedPixels = collapsed.Images.Single().Source.RgbaPixels.ToArray();
        Assert.That(collapsedPixels, Is.Not.EqualTo(expandedPixels));

        root.SetStyleSheets([MarkerArtwork(null)]);
        Assert.That(DrawCurrent().Images, Is.Empty,
            "The author none value hides the marker while retaining the ordinary header caption.");
        ClickHeader();
        Assert.That(expander.IsExpanded, Is.True);
        Assert.That(DrawCurrent().Images, Is.Empty);

        byte[] authoredPixels = [17, 34, 51, 255];
        var authoredImage = new DecodedRasterImage(1, 1, authoredPixels);
        root.SetStyleSheets([MarkerArtwork(new CssArtworkImage(RasterImage.FromDecoded(authoredImage), TintWithCurrentColor: false))]);
        var authored = DrawCurrent();
        Assert.That(authored.Images.Single().Source.RgbaPixels.ToArray(), Is.EqualTo(authoredPixels));

        expander.IsExpanded = false;
        root.SetStyleSheets([]);
        var reset = DrawCurrent();
        Assert.That(reset.Images.Single().Source.RgbaPixels.ToArray(), Is.EqualTo(collapsedPixels),
            "Clearing marker authoring restores the supplied collapsed marker without changing the retained caption.");
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void FocusedFileChooserListBoxRowReplaysThemeOutlineAndAuthoredFarEdgeFromImmutableFrames(
        bool windows7, bool copyTheme)
    {
        var root = new UiRoot();
        StyleSheet theme = windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue;
        root.SetThemeStyleSheets([copyTheme ? new StyleSheet(theme.Rules, theme.ThemeAppearance) : theme]);
        RgbaColor themeOutline = windows7 ? new RgbaColor(255, 191, 77, 255) : new RgbaColor(229, 151, 0, 255);
        var list = new ListBox();
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var item = new ListItem("file");
        var otherItem = new ListItem("other");
        list.AddItem(item);
        list.AddItem(otherItem);
        list.SelectedItem = item;
        list.SetRowDecoration(item, ListBoxRowDecorationKind.File);
        root.AddChild(list);

        LogicalBounds viewport = new(0, 0, 200, 120);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(viewport);
        Button row = list.Row(item)!;
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(row), Is.True);

        ControlFrame CaptureCurrentFrame()
        {
            coordinator.Update(viewport);
            Assert.That(row.IsFocused, Is.True, "The real owned file row must receive ordinary coordinator focus.");
            Assert.That(list.Row(item), Is.SameAs(row), "The captured row must retain the exact ListBox-owned button identity.");
            Assert.That(list.SelectedItem, Is.SameAs(item), "Selection must remain attached to the exact source item.");
            Assert.That(list.Row(otherItem)!.IsFocused, Is.False, "An unfocused sibling row must not receive focus decoration.");
            Assert.That(coordinator.TryGetDisplayPlacement(row, out LogicalBounds bounds, out LogicalBounds clip), Is.True);
            Assert.That(bounds.Intersect(clip), Is.EqualTo(bounds), "The first row and its outline remain fully visible in the actual row clip.");
            return coordinator.Capture();
        }

        static void AssertStrip(RecordingContext context, LogicalBounds bounds, RgbColor colour)
        {
            var localBounds = new LogicalBounds(0, 0, bounds.Width, bounds.Height);
            Assert.That(context.ScopedFills.Any(fill => fill.ScopeBounds == bounds && fill.Bounds == localBounds && fill.Colour == colour),
                Is.True, $"Expected a recorded {colour} outline strip at {bounds}.");
        }

        static RecordingContext Replay(ControlFrame frame, LogicalBounds viewport)
        {
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            return context;
        }

        LogicalBounds RowBounds()
        {
            Assert.That(coordinator.TryGetDisplayPlacement(row, out LogicalBounds bounds, out _), Is.True);
            return bounds;
        }

        void AssertSquareOutline(ControlFrame frame, LogicalBounds rowBounds, RgbaColor colour, RgbColor? farEdge)
        {
            var context = Replay(frame, viewport);
            AssertStrip(context, new LogicalBounds(rowBounds.X + 1, rowBounds.Y + 1, rowBounds.Width - 2, 1), new RgbColor(colour.R, colour.G, colour.B));
            AssertStrip(context, new LogicalBounds(rowBounds.X + 1, rowBounds.Bottom - 2, rowBounds.Width - 2, 1), farEdge ?? new RgbColor(colour.R, colour.G, colour.B));
            AssertStrip(context, new LogicalBounds(rowBounds.X + 1, rowBounds.Y + 2, 1, rowBounds.Height - 4), new RgbColor(colour.R, colour.G, colour.B));
            AssertStrip(context, new LogicalBounds(rowBounds.Right - 2, rowBounds.Y + 2, 1, rowBounds.Height - 4), new RgbColor(colour.R, colour.G, colour.B));
        }

        void AssertRoundedOutline(ControlFrame frame, LogicalBounds rowBounds, RgbaColor colour)
        {
            CapturedControl[] outlines = frame.DrawOrder.Where(entry => entry.Drawing is RoundedOutlineDrawing).ToArray();
            Assert.That(outlines, Has.Length.EqualTo(1), "The focused file row must own the frame's only rounded focus outline.");
            CapturedControl entry = outlines[0];
            Assert.That(entry.Bounds, Is.EqualTo(new LogicalBounds(rowBounds.X + 1, rowBounds.Y + 1,
                rowBounds.Width - 2, rowBounds.Height - 2)));
            var drawing = (RoundedOutlineDrawing)entry.Drawing!;
            Assert.That(drawing.CentreX, Is.EqualTo(rowBounds.Width / 2 - 1));
            Assert.That(drawing.CentreY, Is.EqualTo(rowBounds.Height / 2 - 1));
            Assert.That(drawing.OuterHalfWidth, Is.EqualTo(rowBounds.Width / 2 - 1));
            Assert.That(drawing.OuterHalfHeight, Is.EqualTo(rowBounds.Height / 2 - 1));
            Assert.That(drawing.OuterRadius, Is.EqualTo(3), "An authored 4px radius with a 2px outline inset by 3px produces outer radius 3.");
            Assert.That(drawing.InnerHalfWidth, Is.EqualTo(rowBounds.Width / 2 - 3));
            Assert.That(drawing.InnerHalfHeight, Is.EqualTo(rowBounds.Height / 2 - 3));
            Assert.That(drawing.InnerRadius, Is.EqualTo(1));
            Assert.That(drawing.StrokeWidth, Is.EqualTo(2));
            Assert.That(drawing.Colour, Is.EqualTo(colour));

            var isolatedFrame = new ControlFrame([entry]);
            var context = Replay(isolatedFrame, rowBounds);
            Assert.That(context.Rounded, Has.Count.EqualTo(1));
            var operation = context.Rounded.Single();
            Assert.That(operation.Bounds, Is.EqualTo(new LogicalBounds(0, 0, rowBounds.Width - 2, rowBounds.Height - 2)));
            Assert.That(operation.Radius, Is.EqualTo(3));
            Assert.That(operation.Background, Is.Null);
            Assert.That(operation.BorderWidth, Is.EqualTo(2));
            Assert.That(operation.BorderColour, Is.EqualTo(new RgbColor(colour.R, colour.G, colour.B)));
        }

        using ControlFrame stockFrame = CaptureCurrentFrame();
        LogicalBounds stockBounds = RowBounds();
        AssertSquareOutline(stockFrame, stockBounds, themeOutline, windows7 ? null : new RgbColor(28, 76, 160));
        var stockReplayBefore = Replay(stockFrame, viewport).ScopedFills.ToArray();

        Button plainRow = list.Row(otherItem)!;
        Assert.That(coordinator.SetKeyboardTarget(plainRow), Is.True);
        coordinator.Update(viewport);
        Assert.That(plainRow.IsFocused, Is.True, "The plain sibling receives focus through the ordinary coordinator path.");
        Assert.That(coordinator.TryGetDisplayPlacement(plainRow, out LogicalBounds plainBounds, out _), Is.True);
        using (ControlFrame plainSiblingFrame = coordinator.Capture())
        {
            var siblingInk = Replay(plainSiblingFrame, viewport);
            Assert.That(siblingInk.Rounded, Is.Empty, "A focused non-file sibling must not receive the file-chooser rounded outline.");
            var fileTop = new LogicalBounds(plainBounds.X + 1, plainBounds.Y + 1, plainBounds.Width - 2, 1);
            Assert.That(siblingInk.ScopedFills.Any(fill => fill.ScopeBounds == fileTop &&
                fill.Colour == new RgbColor(themeOutline.R, themeOutline.G, themeOutline.B)), Is.False,
                "A focused non-file sibling must not receive the inset file-chooser outline.");
            Assert.That(windows7 || !siblingInk.ScopedFills.Any(fill => fill.Colour == new RgbColor(28, 76, 160)),
                "A focused non-file sibling must not receive the file-chooser square outline or XP far edge.");
        }
        Assert.That(coordinator.SetKeyboardTarget(row), Is.True);
        coordinator.Update(viewport);
        Assert.That(row.IsFocused, Is.True);

        RgbaColor authoredPrimary = new(18, 52, 86, 255);
        RgbColor authoredFar = new(101, 67, 33);
        StyleSheet Authored(bool includeFarEdge, double borderRadius = 0)
        {
            object[] declarations = [
                new StyleDeclaration<OutlineStyle?>(StyleProperties.Outline,
                    StyleValue<OutlineStyle?>.From(new OutlineStyle(2, authoredPrimary))),
                new StyleDeclaration<double>(StyleProperties.OutlineOffset, StyleValue<double>.From(-3d)),
                new StyleDeclaration<double>(StyleProperties.BorderRadius, StyleValue<double>.From(borderRadius))
            ];
            if (includeFarEdge)
                declarations = [.. declarations,
                    new StyleDeclaration<RgbColor?>(StyleProperties.FileChooserRowFarEdgeColor,
                        StyleValue<RgbColor?>.From(authoredFar))];
            return new StyleSheet([new StyleRule("button.gubb-file-chooser-row:focus:enabled", declarations)]);
        }

        root.SetStyleSheets([Authored(includeFarEdge: false)]);
        using ControlFrame authoredFrame = CaptureCurrentFrame();
        LogicalBounds authoredBounds = RowBounds();
        Assert.That(authoredBounds, Is.EqualTo(stockBounds));
        var authoredTop = new LogicalBounds(authoredBounds.X + 1, authoredBounds.Y + 1, authoredBounds.Width - 2, 2);
        var authoredBottom = new LogicalBounds(authoredBounds.X + 1, authoredBounds.Bottom - 3, authoredBounds.Width - 2, 2);
        var authoredInk = Replay(authoredFrame, viewport);
        AssertStrip(authoredInk, authoredTop, new RgbColor(authoredPrimary.R, authoredPrimary.G, authoredPrimary.B));
        AssertStrip(authoredInk, authoredBottom, new RgbColor(authoredPrimary.R, authoredPrimary.G, authoredPrimary.B));
        AssertStrip(authoredInk, new LogicalBounds(authoredBounds.X + 1, authoredBounds.Y + 3, 2, authoredBounds.Height - 6), new RgbColor(authoredPrimary.R, authoredPrimary.G, authoredPrimary.B));
        AssertStrip(authoredInk, new LogicalBounds(authoredBounds.Right - 3, authoredBounds.Y + 3, 2, authoredBounds.Height - 6), new RgbColor(authoredPrimary.R, authoredPrimary.G, authoredPrimary.B));
        Assert.That(authoredInk.ScopedFills.Any(fill => fill.ScopeBounds == authoredBottom && fill.Bounds ==
            new LogicalBounds(0, 0, authoredBottom.Width, authoredBottom.Height) && fill.Colour == new RgbColor(28, 76, 160)),
            Is.False, "An authored primary outline suppresses the theme far edge unless that far edge is authored too.");

        root.SetStyleSheets([Authored(includeFarEdge: true)]);
        using ControlFrame explicitFarFrame = CaptureCurrentFrame();
        LogicalBounds explicitFarBounds = RowBounds();
        Assert.That(explicitFarBounds, Is.EqualTo(stockBounds));
        var explicitTop = new LogicalBounds(explicitFarBounds.X + 1, explicitFarBounds.Y + 1, explicitFarBounds.Width - 2, 2);
        var explicitBottom = new LogicalBounds(explicitFarBounds.X + 1, explicitFarBounds.Bottom - 3, explicitFarBounds.Width - 2, 2);
        var explicitFarInk = Replay(explicitFarFrame, viewport);
        AssertStrip(explicitFarInk, explicitTop, new RgbColor(authoredPrimary.R, authoredPrimary.G, authoredPrimary.B));
        AssertStrip(explicitFarInk, explicitBottom, authoredFar);
        AssertStrip(explicitFarInk, new LogicalBounds(explicitFarBounds.X + 1, explicitFarBounds.Y + 3,
            2, explicitFarBounds.Height - 6), new RgbColor(authoredPrimary.R, authoredPrimary.G, authoredPrimary.B));
        AssertStrip(explicitFarInk, new LogicalBounds(explicitFarBounds.Right - 3, explicitFarBounds.Y + 3,
            2, explicitFarBounds.Height - 6), new RgbColor(authoredPrimary.R, authoredPrimary.G, authoredPrimary.B));

        root.SetStyleSheets([Authored(includeFarEdge: true, borderRadius: 4)]);
        using ControlFrame roundedAuthoredFrame = CaptureCurrentFrame();
        LogicalBounds roundedAuthoredBounds = RowBounds();
        Assert.That(roundedAuthoredBounds, Is.EqualTo(stockBounds));
        AssertRoundedOutline(roundedAuthoredFrame, roundedAuthoredBounds, authoredPrimary);

        root.SetStyleSheets([]);
        using ControlFrame resetFrame = CaptureCurrentFrame();
        LogicalBounds resetBounds = RowBounds();
        Assert.That(resetBounds, Is.EqualTo(stockBounds));
        AssertSquareOutline(resetFrame, resetBounds, themeOutline, windows7 ? null : new RgbColor(28, 76, 160));

        row.IsEnabled = false;
        coordinator.Update(viewport);
        using (ControlFrame disabledFrame = coordinator.Capture())
        {
            Assert.That(disabledFrame.DrawOrder.Any(entry => entry.Drawing is RoundedOutlineDrawing), Is.False,
                "A disabled file row must not retain its rounded focus outline.");
            Assert.That(disabledFrame.DrawOrder.Any(entry => entry.Drawing is RectangleDrawing drawing &&
                (drawing.Colour == themeOutline || !windows7 && drawing.Colour == new RgbaColor(28, 76, 160, 255))), Is.False,
                "A disabled file row must not retain its square focus outline or XP far edge.");
        }

        var retainedStockInk = Replay(stockFrame, viewport);
        Assert.That(retainedStockInk.ScopedFills, Is.EqualTo(stockReplayBefore),
            "Later authoring and reset must not mutate the original captured stock drawing frame.");
    }

    [Test]
    public void AuthoredListBoxArtworkReplacesOnlyFallbackRowsAndImportantNoneSuppressesIt()
    {
        static IconImage Image(byte red, byte green, byte blue) =>
            RasterImage.FromDecoded(new DecodedRasterImage(1, 1, [red, green, blue, 255]));

        static StyleSheet Artwork(IconImage? file, bool important = false) => new([
            new StyleRule("button", ArtworkStyles.ListBoxFileImage(file, important)),
            new StyleRule("button", ArtworkStyles.ListBoxFolderImage(Image(20, 210, 70)))
        ]);

        var fileImage = Image(220, 30, 40);
        var explicitImage = new DecodedRasterImage(1, 1, [15, 25, 235, 255]);
        var root = new UiRoot();
        var list = new ListBox();
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(240));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(120));
        var fallbackFile = new ListItem("file");
        var fallbackFolder = new ListItem("folder");
        var explicitFile = new ListItem("decorated file");
        list.AddItem(fallbackFile);
        list.AddItem(fallbackFolder);
        list.AddItem(explicitFile);
        list.SetRowDecoration(fallbackFile, ListBoxRowDecorationKind.File);
        list.SetRowDecoration(fallbackFolder, ListBoxRowDecorationKind.Folder);
        list.SetRowDecoration(explicitFile, explicitImage, ListBoxRowDecorationKind.File);
        root.SetStyleSheets([Artwork(fileImage)]);
        root.AddChild(list);

        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 260, 160);
        coordinator.Update(viewport);

        RecordingContext DrawRows()
        {
            var context = new RecordingContext { SupportsRasterImages = true };
            using ControlFrame frame = coordinator.Capture();
            frame.Draw(context, viewport);
            return context;
        }

        root.SetStyleSheets([]);
        coordinator.Update(viewport);
        RecordingContext stockRows = DrawRows();
        Assert.That(stockRows.Images, Has.Count.EqualTo(3),
            "The two decorated rows and the explicit image each draw one leading image.");
        DecodedRasterImage stockFile = stockRows.Images[0].Source;
        DecodedRasterImage stockFolder = stockRows.Images[1].Source;
        Assert.That(stockFile.Width, Is.EqualTo(16));
        Assert.That(stockFile.Height, Is.EqualTo(16));
        Assert.That(stockFolder.Width, Is.EqualTo(16));
        Assert.That(stockFolder.Height, Is.EqualTo(16));
        Assert.That(stockFile.RgbaPixels.ToArray().Chunk(4).Any(pixel =>
            pixel[0] == 115 && pixel[1] == 125 && pixel[2] == 138 && pixel[3] != 0), Is.True,
            "The path-only file fallback retains its grey document outline.");
        Assert.That(stockFile.RgbaPixels.ToArray().Chunk(4).Any(pixel =>
            pixel[0] == 245 && pixel[1] == 245 && pixel[2] == 245 && pixel[3] != 0), Is.True,
            "The file fallback retains its light page interior.");
        Assert.That(stockFolder.RgbaPixels.ToArray().Chunk(4).Any(pixel =>
            pixel[0] == 222 && pixel[1] == 174 && pixel[2] == 76 && pixel[3] != 0), Is.True,
            "The path-only folder fallback retains its gold body.");
        Assert.That(stockFolder.RgbaPixels.ToArray().Chunk(4).Any(pixel =>
            pixel[0] == 245 && pixel[1] == 211 && pixel[2] == 133 && pixel[3] != 0), Is.True,
            "The folder keeps its lighter tab and highlight.");

        root.SetStyleSheets([Artwork(fileImage)]);
        coordinator.Update(viewport);
        RecordingContext overriddenRows = DrawRows();
        Assert.That(overriddenRows.Images.Select(image => image.Bounds),
            Is.EqualTo(stockRows.Images.Select(image => image.Bounds)),
            "Custom row artwork keeps the same image slots as the stock fallbacks.");
        byte[][] captured = overriddenRows.Images.Select(image => image.Source.RgbaPixels.ToArray()).ToArray();
        Assert.That(captured, Is.EqualTo(new[]
        {
            new byte[] { 220, 30, 40, 255 },
            new byte[] { 20, 210, 70, 255 },
            explicitImage.RgbaPixels.ToArray()
        }), "File and folder factories must reach their own rows, while an explicit image keeps precedence.");

        root.SetStyleSheets([
            Artwork(null, important: true),
            new StyleSheet([new StyleRule("button", ArtworkStyles.ListBoxFileImage(Image(190, 40, 200)))])
        ]);
        RecordingContext suppressedRows = DrawRows();
        Assert.That(suppressedRows.Images.Select(image => image.Bounds),
            Is.EqualTo(stockRows.Images.Skip(1).Select(image => image.Bounds)),
            "Suppressing the file image removes only its slot; the folder and explicit image keep their bounds.");
        byte[][] suppressed = suppressedRows.Images.Select(image => image.Source.RgbaPixels.ToArray()).ToArray();
        Assert.That(suppressed, Is.EqualTo(new[]
        {
            new byte[] { 20, 210, 70, 255 },
            explicitImage.RgbaPixels.ToArray()
        }), "Important file none leaves the independent folder fallback and explicit image in their rows.");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SuppliedThemeThumbsDrawInsideTheirActiveControlScope(bool windows7)
    {
        StyleSheet theme = windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue;
        var root = new UiRoot();
        root.SetThemeStyleSheets([theme]);
        var slider = new Slider();
        var scrollBar = new ScrollBar(new ScrollViewport());
        var editor = new TextEditor { Text = "overflow", ShowVerticalScrollBar = true, ShowHorizontalScrollBar = true };
        root.AddChild(slider);
        root.AddChild(scrollBar);
        root.AddChild(editor);
        Assert.That(new StyleResolver().Update(root), Is.True);
        Assert.That(editor.TryGetEffectiveStyle(StyleProperties.TextEditorFrameWidth, out EffectiveStyle<double> frameWidth), Is.True);
        Assert.That(editor.TryGetEffectiveStyle(StyleProperties.TextEditorCaretWidth, out EffectiveStyle<double> caretWidth), Is.True);

        CapturedBoxDecoration sliderFace = CompiledFace(slider, StyleProperties.RangeThumbImage);
        CapturedBoxDecoration scrollBarFace = CompiledFace(scrollBar, StyleProperties.RangeThumbImage);
        CapturedBoxDecoration editorFace = CompiledFace(editor, StyleProperties.TextEditorScrollBarThumbImage);
        var longLine = new TextEditorLineGeometry(0, 8, 8, 14, 320, [0, 8], [0, 320], []);
        var tallGeometry = new TextEditorGeometry(14, 18, 8,
            Enumerable.Repeat(longLine, 10).ToArray());
        var editorDrawing = new TextEditorDrawing("overflow", 0, 0, false, ForegroundInk, null, Ink, Track, 0, 0,
            tallGeometry, string.Empty, null, ShowVerticalScrollBar: true, ShowHorizontalScrollBar: true,
            CompiledScrollBarFace: editorFace, FrameWidth: frameWidth.Value, CaretWidth: caretWidth.Value);
        var frame = new ControlFrame([
            Captured(new SliderDrawing(50, 0, 100, ForegroundInk, Track, sliderFace), 100, 24),
            Captured(new ScrollBarDrawing(null, ForegroundInk, 240, 80, 40, ScrollBarOrientation.Vertical, scrollBarFace), 12, 80),
            Captured(editorDrawing, 96, 64)
        ]);
        var context = new RecordingContext(rejectNestedScopes: true, allowTextEditor: true);

        frame.Draw(context, new LogicalBounds(0, 0, 120, 180));

        Assert.That(context.Scopes, Has.Count.EqualTo(3), "Each drawing and its compiled thumb art must share one flat control scope.");
        LogicalBounds sliderThumb = new(42, 4, 16, 16);
        LogicalBounds scrollBarThumb = ScrollBar.ThumbBounds(new LogicalBounds(0, 0, 12, 80), 240, 80, 40,
            ScrollBarOrientation.Vertical);
        TextEditorViewportLayout editorLayout = TextEditorDrawing.GetViewportLayout(new LogicalBounds(0, 0, 96, 64), true, true);
        LogicalBounds editorVerticalThumb = ScrollBar.ThumbBounds(editorLayout.VerticalTrack, 180, editorLayout.Text.Height, 0,
            ScrollBarOrientation.Vertical);
        LogicalBounds editorHorizontalThumb = ScrollBar.ThumbBounds(editorLayout.HorizontalTrack, 320,
            editorLayout.Text.Width - 1, 0, ScrollBarOrientation.Horizontal);
        AssertGradientPaintInScope(context, 0, sliderFace.BackgroundImage!, sliderThumb);
        AssertGradientPaintInScope(context, 1, scrollBarFace.BackgroundImage!, scrollBarThumb);
        AssertGradientPaintInScope(context, 2, editorFace.BackgroundImage!, editorVerticalThumb);
        AssertGradientPaintInScope(context, 2, editorFace.BackgroundImage!, editorHorizontalThumb);
        Assert.That(context.Fills.All(fill => fill.Bounds.Width > 0 && fill.Bounds.Height > 0), Is.True);
        Assert.That(context.ScopedFills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 &&
            fill.Bounds.Right <= fill.ScopeBounds.Width && fill.Bounds.Bottom <= fill.ScopeBounds.Height), Is.True,
            "Part fills must stay within the original control drawing bounds.");
        Assert.That(context.Scopes.All(scope => scope.Clip == scope.Bounds), Is.True,
            "The un-clipped control scopes retain their original bounds.");

        var clippedSlider = Captured(new SliderDrawing(50, 0, 100, ForegroundInk, Track, sliderFace), 100, 24) with
        {
            Bounds = new LogicalBounds(10, 20, 100, 24),
            Clip = new LogicalBounds(55, 25, 4, 8)
        };
        var clipped = new RecordingContext(rejectNestedScopes: true);
        new ControlFrame([clippedSlider]).Draw(clipped, new LogicalBounds(0, 0, 120, 60),
            offsetX: 0, offsetY: 0, clipBounds: new LogicalBounds(55, 25, 4, 8));
        Assert.That(clipped.Scopes.Single(), Is.EqualTo((new LogicalBounds(10, 20, 100, 24), new LogicalBounds(55, 25, 4, 8))));
        AssertGradientPaintInScope(clipped, 0, sliderFace.BackgroundImage!, sliderThumb);
        Assert.That(clipped.BeginControlCalls, Is.EqualTo([(new LogicalBounds(10, 20, 100, 24), true)]));
        LogicalBounds[] thumbGradientBands = clipped.ScopedFills.Where(fill => fill.ScopeIndex == 0 &&
                fill.Bounds.X >= sliderThumb.X && fill.Bounds.Right <= sliderThumb.Right &&
                fill.Bounds.Y >= sliderThumb.Y && fill.Bounds.Bottom <= sliderThumb.Bottom)
            .Select(fill => fill.Bounds).ToArray();
        Assert.That(thumbGradientBands.Min(fill => fill.Y), Is.EqualTo(sliderThumb.Y));
        Assert.That(thumbGradientBands.Max(fill => fill.Bottom), Is.EqualTo(sliderThumb.Bottom));
        Assert.That(thumbGradientBands.Sum(fill => fill.Height), Is.EqualTo(sliderThumb.Height).Within(0.0001),
            "The clip belongs to the drawing scope; rounded gradient bands still cover the full thumb from its original local origin.");
        Assert.That(clipped.ScopedFills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 &&
            fill.Bounds.Right <= fill.ScopeBounds.Width && fill.Bounds.Bottom <= fill.ScopeBounds.Height), Is.True,
            "The recorder sees raw local thumb geometry within its original control bounds; the drawing backend applies the forwarded clip.");

        var fallback = new RecordingContext(rejectNestedScopes: true);
        new ControlFrame([Captured(new SliderDrawing(50, 0, 100, ForegroundInk, Track), 100, 24)])
            .Draw(fallback, new LogicalBounds(0, 0, 100, 24));
        Assert.That(fallback.Fills.Any(fill => fill.Colour == Ink && fill.Bounds == new LogicalBounds(42, 4, 16, 16)), Is.True,
            "A slider without a compiled face keeps its solid thumb fallback.");

        var empty = new RecordingContext(rejectNestedScopes: true);
        new ControlFrame([Captured(new SliderDrawing(50, 0, 100, ForegroundInk, Track, sliderFace), 0, 0)])
            .Draw(empty, new LogicalBounds(0, 0, 1, 1));
        Assert.That(empty.Fills, Is.Empty, "An empty part must not add a duplicate or extra fill.");
    }

    [Test]
    public void ListViewRowSharedDecorationKeepsItsActualTranslucentBackgroundAndCells()
    {
        var background = new RgbaColor(73, 119, 167, 128);
        using var root = new UiRoot();
        var list = new ListView([new ListViewColumn("Value", 140)]);
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(160));
        list.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var item = new ListViewItem(["Shared row text"]);
        list.AddItem(item);
        root.AddChild(list);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 180, 100);
        coordinator.Update(viewport);
        ListViewRow row = UiNode.EnumerateAllElements(list).OfType<ListViewRow>()
            .Single(candidate => ReferenceEquals(candidate.Item, item));
        row.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)background);
        coordinator.Update(viewport);

        using ControlFrame frame = coordinator.Capture();
        CapturedControl capture = frame.DrawOrder.Single(control => ReferenceEquals(control.Origin, row));
        Assert.That(((ListViewRowDrawing)capture.Drawing!).Background, Is.Null);
        Assert.That(frame.DrawOrder.Count(control => control.Bounds == capture.Bounds &&
            control.Drawing is RectangleDrawing fill && fill.Colour == background), Is.EqualTo(1),
            "The square row background is emitted once as a rectangle drawing.");
        var shared = new RecordingContext(allowPreparedText: true);
        frame.Draw(shared, viewport);
        Assert.That(shared.RgbaFills.Count(fill => fill.Colour == background), Is.EqualTo(1),
            "The row's actual alpha-128 background is painted once by its shared decoration.");
        Assert.That(shared.Texts.Any(text => text.Text.Contains("Shared row text", StringComparison.Ordinal)), Is.True);

        ListViewRowDrawing legacy = (ListViewRowDrawing)row.CaptureDrawing(
            new ControlDrawingCaptureContext(SeparateBlockDecoration: false));
        Assert.That(legacy.Background, Is.EqualTo(background));
        var fallback = new RecordingContext(allowPreparedText: true);
        legacy.Draw(fallback, capture.ContentBounds.Width, capture.ContentBounds.Height);
        Assert.That(fallback.RgbaFills.Count(fill => fill.Colour == background), Is.EqualTo(1),
            "The direct legacy row capture still paints its own background once.");
        Assert.That(fallback.Texts.Any(text => text.Text.Contains("Shared row text", StringComparison.Ordinal)), Is.True);
    }

    [Test]
    public void TextEditorSharedSurfaceKeepsItsExplicitTrackAndPreparedText()
    {
        var background = new RgbaColor(73, 119, 167, 128);
        var track = new RgbaColor(196, 128, 57, 128);
        using var root = new UiRoot();
        var editor = new TextEditor { Text = "0123456789abcdefghijklmnopqrstuv", ShowHorizontalScrollBar = true };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(96));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        editor.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)background);
        editor.LocalStyle.Set(StyleProperties.ScrollBarTrackColor, (RgbaColor?)track);
        root.AddChild(editor);
        Assert.That(new StyleResolver().Update(root), Is.True);
        LogicalBounds bounds = new(0, 0, 96, 40);
        editor.PrepareGeometry(bounds, static (text, fontSize, _, _, weight, _, fontFamily, spacing) =>
            PrepareSelectionTextBox(text, fontFamily, fontSize, isPassword: false, weight, spacing));

        var sharedCapture = new ControlDrawingCaptureContext(SeparateBlockDecoration: true);
        TextEditorDrawing shared = (TextEditorDrawing)editor.CaptureDrawing(sharedCapture);
        TextEditorViewportLayout layout = TextEditorDrawing.GetViewportLayout(bounds, false, true,
            shared.ScrollBarMetrics ?? TextEditorScrollBarMetrics.CompiledDefaults, shared.FrameWidth);
        Assert.That(shared.BackgroundColor, Is.Null);
        Assert.That(shared.ScrollBarPaint?.TrackColour, Is.EqualTo(track));
        Assert.That(shared.Geometry.ContentWidth, Is.GreaterThan(layout.Text.Width));
        Assert.That(shared.Text, Is.EqualTo(editor.Text));

        var sharedContext = new RecordingContext(allowTextEditor: true);
        shared.Draw(sharedContext, bounds.Width, bounds.Height);
        Assert.That(sharedContext.TextEditorCalls.Select(call => call.Text), Is.EqualTo([editor.Text]));
        Assert.That(sharedContext.RgbaFills, Is.EqualTo([(layout.HorizontalTrack, track)]),
            "The overflowing editor paints the explicit track once and does not repaint the shared translucent surface.");

        TextEditorDrawing legacy = (TextEditorDrawing)editor.CaptureDrawing(
            new ControlDrawingCaptureContext(SeparateBlockDecoration: false));
        Assert.That(legacy.BackgroundColor, Is.EqualTo(background));
        Assert.That(legacy.ScrollBarPaint?.TrackColour, Is.EqualTo(track));
        Assert.That(legacy.Text, Is.EqualTo(shared.Text));
        Assert.That(legacy.Geometry.ContentWidth, Is.EqualTo(shared.Geometry.ContentWidth));
    }

    [Test]
    public void TextBoxSelectionInkIsCapturedAndDrawnAcrossAuthorResetAndThemeChange()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
        var editor = new TextBox { Text = "select me" };
        editor.AddClass("selection-paint");
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        editor.LocalStyle.Set(StyleProperties.BorderRadius, 0d);
        root.AddChild(editor);

        using var coordinator = new ControlCoordinator(root, static () => { }, prepareTextBox: PrepareSelectionTextBox);
        LogicalBounds viewport = new(0, 0, 140, 40);
        editor.Select(0, 6);
        coordinator.Update(viewport);

        using ControlFrame lightFrame = coordinator.Capture();
        Assert.That(lightFrame.Controls.Single().Drawing, Is.TypeOf<TextBoxDrawing>());
        var lightDrawing = (TextBoxDrawing)lightFrame.Controls.Single().Drawing!;
        var lightContext = new RecordingContext(allowTextEditor: true);
        lightFrame.Draw(lightContext, viewport);
        var lightPaint = lightContext.TextEditorCalls.Single();
        Assert.That(lightPaint.Geometry.TryLocate(lightPaint.Caret, out _, out _, out _, out _), Is.True,
            "The normal TextBox geometry preparer resolves the selected caret position before drawing.");
        Assert.That(lightDrawing.Foreground, Is.EqualTo(new RgbaColor(32, 41, 56, 255)));
        Assert.That(lightDrawing.SelectionBackgroundColor, Is.EqualTo(new RgbColor(215, 232, 255)));
        Assert.That(lightDrawing.SelectionForegroundColor, Is.EqualTo(new RgbColor(32, 41, 56)));
        Assert.That((lightPaint.Text, lightPaint.Anchor, lightPaint.Caret), Is.EqualTo(("select me", 0, 6)));
        Assert.That((lightPaint.Foreground, lightPaint.SelectionBackground, lightPaint.SelectedForeground),
            Is.EqualTo((new RgbaColor(32, 41, 56, 255), new RgbColor(215, 232, 255), (RgbColor?)new RgbColor(32, 41, 56))));

        RgbaColor authoredText = new(26, 48, 70, 255);
        RgbColor authoredSelectionInk = new(250, 251, 252);
        RgbColor authoredSelectionBackground = new(39, 92, 158);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".selection-paint",
            new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(authoredText)),
            new StyleDeclaration<RgbColor?>(StyleProperties.TextEditorSelectionColor,
                StyleValue<RgbColor?>.From(authoredSelectionInk)),
            new StyleDeclaration<RgbColor>(StyleProperties.TextEditorSelectionBackgroundColor,
                StyleValue<RgbColor>.From(authoredSelectionBackground)))])]);
        coordinator.Update(viewport);
        using ControlFrame authoredFrame = coordinator.Capture();
        Assert.That(authoredFrame.Controls.Single().Drawing, Is.TypeOf<TextBoxDrawing>());
        var authoredDrawing = (TextBoxDrawing)authoredFrame.Controls.Single().Drawing!;
        var authoredContext = new RecordingContext(allowTextEditor: true);
        authoredFrame.Draw(authoredContext, viewport);
        var authoredPaint = authoredContext.TextEditorCalls.Single();
        Assert.That((authoredDrawing.Foreground, authoredDrawing.SelectionForegroundColor,
            authoredDrawing.SelectionBackgroundColor),
            Is.EqualTo((authoredText, authoredSelectionInk, authoredSelectionBackground)));
        Assert.That((authoredPaint.Foreground, authoredPaint.SelectedForeground, authoredPaint.SelectionBackground),
            Is.EqualTo((authoredText, authoredSelectionInk, authoredSelectionBackground)),
            "The recorded text ink and selection colours must remain independent through drawing.");
        Assert.That((authoredPaint.Anchor, authoredPaint.Caret), Is.EqualTo((0, 6)));

        root.SetStyleSheets([]);
        coordinator.Update(viewport);
        using ControlFrame resetFrame = coordinator.Capture();
        Assert.That(resetFrame.Controls.Single().Drawing, Is.TypeOf<TextBoxDrawing>());
        var resetDrawing = (TextBoxDrawing)resetFrame.Controls.Single().Drawing!;
        var resetContext = new RecordingContext(allowTextEditor: true);
        resetFrame.Draw(resetContext, viewport);
        var resetPaint = resetContext.TextEditorCalls.Single();
        Assert.That(resetDrawing.SelectionBackgroundColor, Is.EqualTo(lightDrawing.SelectionBackgroundColor));
        Assert.That(resetDrawing.SelectionForegroundColor, Is.EqualTo(lightDrawing.SelectionForegroundColor));
        Assert.That((resetPaint.Foreground, resetPaint.SelectionBackground, resetPaint.SelectedForeground),
            Is.EqualTo((lightPaint.Foreground, lightPaint.SelectionBackground, lightPaint.SelectedForeground)));
        Assert.That((authoredDrawing.Foreground, authoredDrawing.SelectionForegroundColor,
            authoredDrawing.SelectionBackgroundColor),
            Is.EqualTo((authoredText, authoredSelectionInk, authoredSelectionBackground)),
            "A previously captured selection drawing remains unchanged after reset.");

        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        coordinator.Update(viewport);
        using ControlFrame darkFrame = coordinator.Capture();
        Assert.That(darkFrame.Controls.Single().Drawing, Is.TypeOf<TextBoxDrawing>());
        var darkDrawing = (TextBoxDrawing)darkFrame.Controls.Single().Drawing!;
        var darkContext = new RecordingContext(allowTextEditor: true);
        darkFrame.Draw(darkContext, viewport);
        var darkPaint = darkContext.TextEditorCalls.Single();
        Assert.That(darkDrawing.Foreground, Is.EqualTo(new RgbaColor(231, 240, 247, 255)));
        Assert.That(darkDrawing.SelectionBackgroundColor, Is.EqualTo(new RgbColor(121, 74, 53)));
        Assert.That(darkDrawing.SelectionForegroundColor, Is.EqualTo(new RgbColor(255, 255, 255)));
        Assert.That((darkPaint.Foreground, darkPaint.SelectionBackground, darkPaint.SelectedForeground),
            Is.EqualTo((new RgbaColor(231, 240, 247, 255), new RgbColor(121, 74, 53),
                (RgbColor?)new RgbColor(255, 255, 255))));
        Assert.That((darkPaint.Anchor, darkPaint.Caret), Is.EqualTo((0, 6)));
    }

    [Test]
    public void ScrollBarDrawingOmitsThumbWhenItsContentFitsTheViewport()
    {
        var context = new RecordingContext();
        new ScrollBarDrawing(null, ForegroundInk, Extent: 100, ViewportLength: 100, Offset: 0,
            Orientation: ScrollBarOrientation.Vertical).Draw(context, 12, 80);

        Assert.That(context.Fills, Is.Empty);
        Assert.That(context.RgbaFills, Is.Empty);
        Assert.That(context.Rounded, Is.Empty);

        var overflowing = new RecordingContext();
        new ScrollBarDrawing(null, ForegroundInk, Extent: 120, ViewportLength: 100, Offset: 0,
            Orientation: ScrollBarOrientation.Vertical).Draw(overflowing, 12, 80);
        Assert.That(overflowing.Fills.Count + overflowing.RgbaFills.Count + overflowing.Rounded.Count, Is.GreaterThan(0),
            "A positive scroll range retains a visible thumb.");
    }

    [Test]
    public void GubbQuietRailStylesTextEditorThumbAcrossHoverActiveAndDisabledStates()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
        var editor = new TextEditor { Text = "overflow", ShowVerticalScrollBar = true, ShowHorizontalScrollBar = true };
        root.AddChild(editor);
        var resolver = new StyleResolver();

        resolver.Update(root, 320, 200);
        AssertEditorThumb(editor, width: 6, colour: new RgbColor(113, 132, 157));

        editor.SetInteractionState(hovered: true);
        resolver.Update(root, 320, 200);
        AssertEditorThumb(editor, width: 10, colour: new RgbColor(80, 107, 141));

        editor.SetInteractionState(active: true);
        resolver.Update(root, 320, 200);
        AssertEditorThumb(editor, width: 10, colour: new RgbColor(56, 87, 121));

        editor.IsEnabled = false;
        resolver.Update(root, 320, 200);
        AssertEditorThumb(editor, width: 6, colour: new RgbColor(183, 190, 200));
    }

    private static void AssertEditorThumb(TextEditor editor, double width, RgbColor colour)
    {
        Assert.That(editor.TryGetEffectiveStyle(StyleProperties.ScrollBarThumbWidth, out EffectiveStyle<double?> actualWidth), Is.True);
        Assert.That(actualWidth.Value, Is.EqualTo(width));
        Assert.That(actualWidth.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
        Assert.That(editor.TryGetEffectiveStyle(StyleProperties.ScrollBarThumbColor, out EffectiveStyle<RgbColor?> actualColour), Is.True);
        Assert.That(actualColour.Value, Is.EqualTo(colour));
        Assert.That(actualColour.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
    }

    private static CapturedBoxDecoration CompiledFace(UiElement element, StyleProperty<CssGradient?> property)
    {
        Assert.That(element.TryGetEffectiveStyle(property, out EffectiveStyle<CssGradient?> effective), Is.True);
        Assert.That(effective.Value, Is.Not.Null);
        return new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            BackgroundImage: effective.Value);
    }

    private static void AssertGradientPaintInScope(RecordingContext context, int scopeIndex,
        CssGradient gradient, LogicalBounds partBounds)
    {
        var expected = ExpectedGradientBands(gradient, partBounds);
        var actual = context.ScopedRgbaFills.Where(fill => fill.ScopeIndex == scopeIndex &&
                fill.Bounds.X >= partBounds.X && fill.Bounds.Y >= partBounds.Y &&
                fill.Bounds.Right <= partBounds.Right && fill.Bounds.Bottom <= partBounds.Bottom)
            .ToArray();

        Assert.That(expected, Is.Not.Empty);
        Assert.That(expected.Sum(band => band.Bottom - band.Top), Is.EqualTo(partBounds.Height).Within(0.0001),
            "The independently calculated gradient bands cover the complete intended part.");
        Assert.That(actual, Has.Length.EqualTo(expected.Count),
            $"Control scope {scopeIndex} must paint every centre-sampled gradient band in order inside {partBounds}.");
        for (int index = 0; index < expected.Count; index++)
        {
            Assert.That(actual[index].Bounds.X, Is.EqualTo(partBounds.X).Within(0.0001));
            Assert.That(actual[index].Bounds.Width, Is.EqualTo(partBounds.Width).Within(0.0001));
            Assert.That(actual[index].Bounds.Y, Is.EqualTo(expected[index].Top).Within(0.0001));
            Assert.That(actual[index].Bounds.Height, Is.EqualTo(expected[index].Bottom - expected[index].Top).Within(0.0001));
            Assert.That(actual[index].Colour, Is.EqualTo(expected[index].Colour),
                $"Gradient band {index} must use its independently calculated centre sample.");
        }
    }

    [Test]
    public void GradientRasterKeepsHardStopTiesAndInterpolatesBetweenStops()
    {
        CssGradient hardStops = CssGradient.Linear(90,
        [
            new(0, new RgbaColor(255, 0, 0, 255)),
            new(.15, new RgbaColor(255, 0, 0, 255)),
            new(.15, new RgbaColor(0, 0, 255, 255)),
            new(.25, new RgbaColor(0, 0, 255, 255)),
            new(.25, new RgbaColor(0, 255, 0, 255)),
            new(.5, new RgbaColor(255, 255, 255, 255)),
            new(1, new RgbaColor(0, 0, 0, 255))
        ]);
        var horizontal = new RecordingContext { SupportsRasterImages = true };
        GradientPainter.Draw(horizontal, hardStops, 0, 0, 10, 1, 0,
            roundedCorners: GradientPainter.RoundedCorners.None);
        DecodedRasterImage horizontalImage = horizontal.Images.Single().Source;
        Assert.That(RasterPixel(horizontalImage, 1, 0), Is.EqualTo(new RgbaColor(0, 0, 255, 255)),
            "The second pixel is just above the 0.15 stop after the original projection arithmetic.");
        Assert.That(RasterPixel(horizontalImage, 2, 0), Is.EqualTo(new RgbaColor(0, 0, 255, 255)),
            "An exact tie at 0.25 selects the first stop at that offset.");
        Assert.That(RasterPixel(horizontalImage, 3, 0), Is.EqualTo(new RgbaColor(102, 255, 102, 255)),
            "A sample between the later stops interpolates from the immediately preceding stop.");
    }

    [Test]
    public void GradientRasterSamplesOffCentreEllipseAcrossRowsAndSides()
    {
        CssGradient ellipse = new(CssGradientKind.Ellipse, .3, .6,
        [
            new(0, new RgbaColor(0, 0, 0, 128)),
            new(1, new RgbaColor(255, 255, 255, 128))
        ]);
        var radial = new RecordingContext { SupportsRasterImages = true };
        GradientPainter.Draw(radial, ellipse, 0, 0, 10, 8, 0,
            roundedCorners: GradientPainter.RoundedCorners.None);
        DecodedRasterImage radialImage = radial.Images.Single().Source;
        Assert.That(RasterPixel(radialImage, 0, 0), Is.EqualTo(new RgbaColor(174, 174, 174, 128)));
        Assert.That(RasterPixel(radialImage, 9, 0), Is.EqualTo(new RgbaColor(233, 233, 233, 128)));
        Assert.That(RasterPixel(radialImage, 0, 7), Is.EqualTo(new RgbaColor(120, 120, 120, 128)));
        Assert.That(RasterPixel(radialImage, 9, 7), Is.EqualTo(new RgbaColor(196, 196, 196, 128)));
    }

    [Test]
    public void GradientPainterKeepsFractionalBandEdgesAndRepeatedStopSampling()
    {
        var gradient = new CssGradient([
            new(0, new RgbaColor(0, 0, 0, 255)),
            new(0.17, new RgbaColor(80, 0, 0, 255)),
            new(0.17, new RgbaColor(140, 0, 0, 255)),
            new(0.63, new RgbaColor(180, 0, 0, 255)),
            new(1, new RgbaColor(255, 0, 0, 255))
        ]);
        var bounds = new LogicalBounds(3, 7, 14, 3.4);
        var context = new RecordingContext();

        GradientPainter.Draw(context, gradient, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0,
            roundedCorners: GradientPainter.RoundedCorners.None);

        var expected = ExpectedGradientBands(gradient, bounds);
        Assert.That(context.RgbaFills.Count, Is.EqualTo(expected.Count));
        for (int index = 0; index < expected.Count; index++)
        {
            Assert.That(context.RgbaFills[index].Bounds.Y, Is.EqualTo(expected[index].Top).Within(0.0001));
            Assert.That(context.RgbaFills[index].Bounds.Bottom, Is.EqualTo(expected[index].Bottom).Within(0.0001));
            Assert.That(context.RgbaFills[index].Colour, Is.EqualTo(expected[index].Colour),
                $"Band {index} must sample the repeated stop sequence at its centre.");
        }
    }

    [TestCase(1)]
    [TestCase(.64)]
    public void RoundedGradientsUsePartialCoverageAtCurvedEdges(double scale)
    {
        CssGradient solid = CssGradient.Linear(90,
        [
            new(0, new RgbaColor(30, 80, 130, 200)),
            new(1, new RgbaColor(30, 80, 130, 200))
        ]);
        var raster = new RecordingContext(pixelScale: scale) { SupportsRasterImages = true };
        GradientPainter.Draw(raster, solid, 0, 0, 16, 16, 7);
        DecodedRasterImage shortBar = raster.Images.Single().Source;
        byte[] rasterAlphas = Enumerable.Range(0, shortBar.Height).SelectMany(y =>
            Enumerable.Range(0, shortBar.Width).Select(x => RasterPixel(shortBar, x, y).A)).ToArray();
        Assert.That(rasterAlphas, Does.Contain((byte)200).And.Contain((byte)0));
        Assert.That(rasterAlphas.Any(alpha => alpha is > 0 and < 200), Is.True,
            "A rounded raster has transparent corners, solid interior pixels and partial-alpha edge pixels.");
        if (scale == .64)
        {
            RoundedBoxContour contour = RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, 16, 16), 7);
            double centre = (1 + .5) / scale;
            Assert.That(contour.TryGetHorizontalSpan(.5 / scale, out double left, out _), Is.True);
            Assert.That(centre, Is.LessThan(left), "This edge pixel's centre lies outside the curved contour.");
            Assert.That(RasterPixel(shortBar, 1, 0).A, Is.GreaterThan((byte)0),
                "The raster retains coverage where the pixel centre misses the rounded corner.");
        }

        var translucentPanel = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };
        CssGradient panelGradient = CssGradient.Linear(90,
        [
            new(0, new RgbaColor(20, 40, 60, 128)),
            new(1, new RgbaColor(20, 40, 60, 128))
        ]);
        GradientPainter.Draw(translucentPanel, panelGradient, 0, 0, 100, 80, 20);
        DecodedRasterImage panel = translucentPanel.Images.Single().Source;
        byte[] panelAlphas = Enumerable.Range(0, panel.Height).SelectMany(y =>
            Enumerable.Range(0, panel.Width).Select(x => RasterPixel(panel, x, y).A)).ToArray();
        Assert.That(panelAlphas, Does.Contain((byte)128).And.Contain((byte)0));
        Assert.That(panelAlphas.Any(alpha => alpha is > 0 and < 128), Is.True,
            "A larger translucent panel keeps its intended alpha and applies edge coverage to it.");

        var bands = new RecordingContext(pixelScale: scale);
        GradientPainter.Draw(bands, CssGradient.Linear(180,
        [
            new(0, new RgbaColor(30, 80, 130, 200)),
            new(1, new RgbaColor(30, 80, 130, 200))
        ]), 0, 0, 16, 16, 7);
        Assert.That(bands.RgbaFills.Any(fill => fill.Colour.A is > 0 and < 200), Is.True,
            "The vertical band path emits partial-alpha edge pixels at the active device scale.");
        Assert.That(bands.RgbaFills.Any(fill => fill.Colour.A == 200), Is.True,
            "The vertical band path keeps solid interior coverage.");

        var oneSided = new RecordingContext(pixelScale: scale) { SupportsRasterImages = true };
        GradientPainter.Draw(oneSided, solid, 0, 0, 16, 16, 7,
            roundedCorners: GradientPainter.RoundedCorners.TopLeft);
        DecodedRasterImage oneSidedImage = oneSided.Images.Single().Source;
        Assert.That(RasterPixel(oneSidedImage, 0, 0).A, Is.LessThan(200));
        Assert.That(RasterPixel(oneSidedImage, oneSidedImage.Width - 1, 0).A, Is.EqualTo(200));
        CssGradient verticalSolid = CssGradient.Linear(180,
        [
            new(0, new RgbaColor(30, 80, 130, 200)),
            new(1, new RgbaColor(30, 80, 130, 200))
        ]);
        if (scale == 1)
        {
            var fullRaster = new RecordingContext(pixelScale: 1)
            {
                SupportsRasterImages = true,
                VisiblePixelBounds = new LogicalBounds(0, -.4, 16, 16)
            };
            var croppedRaster = new RecordingContext(pixelScale: 1)
            {
                SupportsRasterImages = true,
                VisiblePixelBounds = new LogicalBounds(0, -.4, 7, 16)
            };
            GradientPainter.Draw(fullRaster, solid, 0, 0, 16, 16, 7,
                roundedCorners: GradientPainter.RoundedCorners.TopLeft);
            GradientPainter.Draw(croppedRaster, solid, 0, 0, 16, 16, 7,
                roundedCorners: GradientPainter.RoundedCorners.TopLeft);
            Assert.That(RasterPixel(croppedRaster.Images.Single().Source, 6, 0).A,
                Is.EqualTo(RasterPixel(fullRaster.Images.Single().Source, 6, 0).A).And.LessThan((byte)200));

            var fullBands = new RecordingContext(pixelScale: 1)
            {
                VisiblePixelBounds = new LogicalBounds(0, -.4, 16, 16)
            };
            var croppedBands = new RecordingContext(pixelScale: 1)
            {
                VisiblePixelBounds = new LogicalBounds(0, -.4, 7, 16)
            };
            GradientPainter.Draw(fullBands, verticalSolid, 0, 0, 16, 16, 7,
                roundedCorners: GradientPainter.RoundedCorners.TopLeft);
            GradientPainter.Draw(croppedBands, verticalSolid, 0, 0, 16, 16, 7,
                roundedCorners: GradientPainter.RoundedCorners.TopLeft);
            byte FullBandAlpha(RecordingContext context) => context.RgbaFills.Single(fill =>
                fill.Bounds.X == 6 && fill.Bounds.Y == 0).Colour.A;
            Assert.That(FullBandAlpha(croppedBands), Is.EqualTo(FullBandAlpha(fullBands)));
        }

        var fractionalOriginRaster = new RecordingContext(pixelScale: 1)
        {
            SupportsRasterImages = true,
            VisiblePixelBounds = new LogicalBounds(-.4, -.4, 16, 16)
        };
        GradientPainter.Draw(fractionalOriginRaster, solid, 0, 0, 16, 16, 7,
            roundedCorners: GradientPainter.RoundedCorners.TopLeft);
        DecodedRasterImage fractionalOriginImage = fractionalOriginRaster.Images.Single().Source;
        Assert.That(RasterPixel(fractionalOriginImage, fractionalOriginImage.Width - 1, 0).A, Is.EqualTo(200),
            "A squared top-right corner stays solid when the clipped pixel grid starts at a fractional origin.");
        Assert.That(Enumerable.Range(0, fractionalOriginImage.Width).Any(x =>
            RasterPixel(fractionalOriginImage, x, 0).A is > 0 and < 200), Is.True,
            "The opposite rounded corner still gets partial coverage on that same row.");

        var fractionalOriginBands = new RecordingContext(pixelScale: 1)
        {
            VisiblePixelBounds = new LogicalBounds(-.4, 0, 16, 16)
        };
        GradientPainter.Draw(fractionalOriginBands, verticalSolid, 0, 0, 16, 16, 7,
            roundedCorners: GradientPainter.RoundedCorners.TopLeft);
        Assert.That(fractionalOriginBands.RgbaFills.Any(fill => fill.Colour.A == 200 &&
            Math.Abs(fill.Bounds.Right - 15.6) < .0001), Is.True,
            "The vertical band path keeps its squared top-right side solid on a fractional pixel grid.");

        var positiveOriginBands = new RecordingContext(pixelScale: 1)
        {
            VisiblePixelBounds = new LogicalBounds(.4, 0, 16, 16)
        };
        GradientPainter.Draw(positiveOriginBands, verticalSolid, 0, 0, 16, 16, 7,
            roundedCorners: GradientPainter.RoundedCorners.TopLeft);
        Assert.That(positiveOriginBands.RgbaFills.Any(fill => fill.Colour.A == 200 && fill.Bounds.Y == 0 &&
            Math.Abs(fill.Bounds.Right - 16.4) < .0001), Is.True,
            "The first curved band row reaches the extended visible edge with full alpha on its square side.");

        var clippedBands = new RecordingContext(pixelScale: scale);
        LogicalBounds clip = new(4, 3, 8, 9);
        GradientPainter.Draw(clippedBands, verticalSolid, 0, 0, 16, 16, 7, clip: clip);
        Assert.That(clippedBands.RgbaFills.All(fill => fill.Bounds.X >= clip.X &&
            fill.Bounds.Y >= clip.Y && fill.Bounds.Right <= clip.Right && fill.Bounds.Bottom <= clip.Bottom), Is.True);

        var edgeOnlyClip = new RecordingContext(pixelScale: 1);
        LogicalBounds partialEdgeClip = new(2.4, 1.5, .1, .25);
        GradientPainter.Draw(edgeOnlyClip, verticalSolid, 0, 0, 16, 16, 7, clip: partialEdgeClip);
        Assert.That(edgeOnlyClip.RgbaFills, Is.Not.Empty,
            "A clip that meets only the changing rounded edge survives even when the band's centre span misses it.");
        Assert.That(edgeOnlyClip.RgbaFills.All(fill => fill.Bounds.X >= partialEdgeClip.X &&
            fill.Bounds.Y >= partialEdgeClip.Y && fill.Bounds.Right <= partialEdgeClip.Right &&
            fill.Bounds.Bottom <= partialEdgeClip.Bottom), Is.True);
    }

    [Test]
    public void RoundedGradientCoverageKeepsSolidRowsAndStraightSidesAtFractionalOrigins()
    {
        var solidContext = new RecordingContext(pixelScale: 1);
        RoundedBoxContour solidContour = RoundedBoxContour.FromUniformRadius(
            new LogicalBounds(0, .4, 100, 20), 5);
        RoundedBoxPainter.FillContour(solidContext, solidContour, new RgbaColor(30, 80, 130, 200), 1);

        Assert.That(solidContext.RgbaFills.Any(fill => fill.Colour.A == 200 &&
            fill.Bounds.Y == 0 && fill.Bounds.Height == 1 && fill.Bounds.Width > 80), Is.True,
            "A wide solid contour keeps its opaque middle across the first snapped row.");

        var fractionalOrigin = new RecordingContext(pixelScale: 1)
        {
            SupportsRasterImages = true,
            VisiblePixelBounds = new LogicalBounds(.4, 0, 16, 16)
        };
        CssGradient gradient = CssGradient.Linear(90,
        [
            new(0, new RgbaColor(30, 80, 130, 200)),
            new(1, new RgbaColor(30, 80, 130, 200))
        ]);
        GradientPainter.Draw(fractionalOrigin, gradient, 0, 0, 16, 16, 7,
            roundedCorners: GradientPainter.RoundedCorners.TopLeft);

        DecodedRasterImage image = fractionalOrigin.Images.Single().Source;
        int pixelIndex = (image.Width - 1) * 4 + 3;
        Assert.That(image.RgbaPixels[pixelIndex], Is.EqualTo((byte)200),
            "The squared side retains full coverage when the visible pixel grid extends past the contour.");
    }

    [Test]
    public void GradientPainterClipsBandsAndAppliesOnlySelectedCorners()
    {
        var gradient = new CssGradient([
            new(0, new RgbaColor(0, 0, 0, 255)),
            new(1, new RgbaColor(240, 240, 240, 255))
        ]);
        var clip = new LogicalBounds(11, 20.25, 11, 11.5);
        var context = new RecordingContext();

        GradientPainter.Draw(context, gradient, 10, 20, 12, 12, 4,
            roundedCorners: GradientPainter.RoundedCorners.TopLeft | GradientPainter.RoundedCorners.BottomRight,
            clip: clip);

        Assert.That(context.RgbaFills, Is.Not.Empty);
        Assert.That(context.RgbaFills.All(fill => fill.Bounds.X >= clip.X && fill.Bounds.Y >= clip.Y &&
            fill.Bounds.Right <= clip.Right && fill.Bounds.Bottom <= clip.Bottom), Is.True);
        Assert.That(context.RgbaFills[0].Bounds.X, Is.GreaterThan(clip.X),
            "The selected top-left corner leaves its left inset visible.");
        Assert.That(context.RgbaFills[0].Bounds.Right, Is.EqualTo(clip.Right).Within(0.0001),
            "The unselected top-right corner keeps the full right span.");
        Assert.That(context.RgbaFills[0].Colour, Is.EqualTo(ReferenceSample(gradient.Stops, 0.5 / 12)),
            "The clipped first band samples its original, unclipped centre.");
        Assert.That(context.RgbaFills[^1].Bounds.Right, Is.LessThan(clip.Right),
            "The selected bottom-right corner leaves its right inset in the last band.");
        Assert.That(context.RgbaFills[^1].Bounds.X, Is.EqualTo(clip.X).Within(0.0001),
            "The unselected bottom-left corner keeps the full left span.");
        Assert.That(context.RgbaFills[^1].Colour, Is.EqualTo(ReferenceSample(gradient.Stops, 11.5 / 12)),
            "The clipped last band samples its original, unclipped centre.");
    }

    [Test]
    public void GradientPainterContourAndCornerPathsAgreeForEquivalentRoundedBounds()
    {
        var gradient = new CssGradient([
            new(0, new RgbaColor(0, 30, 60, 255)),
            new(0.41, new RgbaColor(90, 120, 150, 255)),
            new(1, new RgbaColor(180, 210, 240, 255))
        ]);
        var bounds = new LogicalBounds(5, 9, 16, 11);
        var contour = RoundedBoxContour.FromUniformRadius(bounds, 3);
        var cornerContext = new RecordingContext();
        var contourContext = new RecordingContext();

        GradientPainter.Draw(cornerContext, gradient, bounds.X, bounds.Y, bounds.Width, bounds.Height, 3);
        GradientPainter.Draw(contourContext, gradient, contour);

        Assert.That(contourContext.RgbaFills.Count, Is.EqualTo(cornerContext.RgbaFills.Count));
        for (int index = 0; index < cornerContext.RgbaFills.Count; index++)
        {
            Assert.That(contourContext.RgbaFills[index].Bounds.X, Is.EqualTo(cornerContext.RgbaFills[index].Bounds.X).Within(0.0001));
            Assert.That(contourContext.RgbaFills[index].Bounds.Width, Is.EqualTo(cornerContext.RgbaFills[index].Bounds.Width).Within(0.0001));
            Assert.That(contourContext.RgbaFills[index].Bounds.Y, Is.EqualTo(cornerContext.RgbaFills[index].Bounds.Y).Within(0.0001));
            Assert.That(contourContext.RgbaFills[index].Colour, Is.EqualTo(cornerContext.RgbaFills[index].Colour));
        }
    }

    private static List<(double Top, double Bottom, RgbaColor Colour)> ExpectedGradientBands(
        CssGradient gradient, LogicalBounds partBounds)
    {
        int uniformSlices = (int)Math.Ceiling(partBounds.Height);
        var localBoundaries = new SortedSet<double>();
        for (int slice = 0; slice <= uniformSlices; slice++)
            localBoundaries.Add(partBounds.Height * slice / uniformSlices);
        foreach (CssGradientStop stop in gradient.Stops)
            localBoundaries.Add(partBounds.Height * stop.Offset);

        double[] orderedBoundaries = localBoundaries.ToArray();
        var expected = new List<(double Top, double Bottom, RgbaColor Colour)>();
        for (int index = 0; index + 1 < orderedBoundaries.Length; index++)
        {
            double localTop = orderedBoundaries[index];
            double localBottom = orderedBoundaries[index + 1];
            double top = partBounds.Y + localTop;
            double bottom = partBounds.Y + localBottom;
            double localCentre = (localTop + localBottom) * 0.5;
            expected.Add((top, bottom, ReferenceSample(gradient.Stops, localCentre / partBounds.Height)));
        }
        return expected;
    }

    private static RgbaColor ReferenceSample(IReadOnlyList<CssGradientStop> stops, double position)
    {
        if (position <= stops[0].Offset) return stops[0].Colour;
        if (position >= stops[^1].Offset) return stops[^1].Colour;

        CssGradientStop lower = stops.Last(stop => stop.Offset <= position);
        CssGradientStop upper = stops.First(stop => stop.Offset >= position);
        double fraction = (position - lower.Offset) / (upper.Offset - lower.Offset);
        return new RgbaColor(BlendChannel(lower.Colour.R, upper.Colour.R, fraction),
            BlendChannel(lower.Colour.G, upper.Colour.G, fraction),
            BlendChannel(lower.Colour.B, upper.Colour.B, fraction), 255);
    }

    private static byte BlendChannel(byte first, byte second, double amount) =>
        (byte)Math.Round(first + (second - first) * amount, MidpointRounding.AwayFromZero);

    private static DecodedRasterImage ResolveRaster(CapturedIcon? captured, int pixelWidth = 1, int pixelHeight = 1)
    {
        Assert.That(captured, Is.Not.Null);
        return captured!.Value.Resolve(pixelWidth, pixelHeight);
    }

    private static void AssertChoiceArtworkEquivalent(ChoiceArtworkState expected, ChoiceArtworkState actual)
    {
        Assert.That(actual.Face, Is.EqualTo(expected.Face));
        Assert.That(actual.Edge, Is.EqualTo(expected.Edge));
        Assert.That(actual.FarEdge, Is.EqualTo(expected.FarEdge));
        Assert.That(actual.Mark, Is.EqualTo(expected.Mark));
        Assert.That(actual.MenuMark, Is.EqualTo(expected.MenuMark));
        Assert.That(actual.PaintOwnerBackground, Is.EqualTo(expected.PaintOwnerBackground));
        Assert.That(actual.MarkUsesFaceSlot, Is.EqualTo(expected.MarkUsesFaceSlot));
        Assert.That(actual.ExplicitBackground, Is.EqualTo(expected.ExplicitBackground));
        Assert.That(actual.ExplicitForeground, Is.EqualTo(expected.ExplicitForeground));
        Assert.That(actual.ExplicitBorder, Is.EqualTo(expected.ExplicitBorder));
        Assert.That(actual.ExplicitRadius, Is.EqualTo(expected.ExplicitRadius));
        Assert.That(actual.AppearanceNone, Is.EqualTo(expected.AppearanceNone));
        Assert.That(actual.HasMarkImage, Is.EqualTo(expected.HasMarkImage));

        if (expected.MarkImage is null || actual.MarkImage is null)
        {
            Assert.That(actual.MarkImage is null, Is.EqualTo(expected.MarkImage is null));
            return;
        }
        DecodedRasterImage actualImage = ResolveRaster(actual.MarkImage);
        DecodedRasterImage expectedImage = ResolveRaster(expected.MarkImage);
        Assert.That(actualImage.Width, Is.EqualTo(expectedImage.Width));
        Assert.That(actualImage.Height, Is.EqualTo(expectedImage.Height));
        Assert.That(actualImage.RgbaPixels.ToArray(), Is.EqualTo(expectedImage.RgbaPixels.ToArray()));
    }

    private static CapturedControl Captured(ControlDrawing drawing, double width, double height)
    {
        var bounds = new LogicalBounds(0, 0, width, height);
        return new CapturedControl(drawing, bounds, bounds, null, false, bounds);
    }

    [Test]
    public void ButtonIconSlotReservesCaptionSpaceEvenWithoutRasterSupport()
    {
        var context = new RecordingContext();
        LogicalBounds bounds = new(0, 0, 100, 28);
        new ControlFrame([
            new CapturedControl(new ButtonDrawing("Open", ForegroundInk, 12, null, Alignment: TextAlignment.Right,
                IconSlotReserved: true,
                Features: new ButtonDrawingFeatures(
                    RasterImage.FromDecoded(new DecodedRasterImage(1, 1, [1, 2, 3, 255])).Capture(ForegroundInk),
                    CaptionAdvance: 24)),
                bounds, bounds, null, false, bounds)
        ]).Draw(context, bounds);

        Assert.That(context.Images, Is.Empty);
        Assert.That(context.Texts.Single().Bounds.X, Is.EqualTo(76));
        Assert.That(context.Texts.Single().Bounds.Width, Is.EqualTo(24));
        Assert.That(context.Texts.Single().Alignment, Is.EqualTo(TextAlignment.Left));
        Assert.That(context.Texts.Single().VerticalCenter, Is.True);
    }

    [Test]
    public void PlainButtonDrawingHasNoOptionalArtworkFeatures()
    {
        var button = new Button("Plain");

        ButtonDrawing drawing = (ButtonDrawing)button.CaptureDrawing();

        Assert.That(drawing.Features, Is.Null);
    }

    [Test]
    public void LabelIconIsAspectFitAndCaptionStartsAfterReservedSlot()
    {
        var context = new RecordingContext { SupportsRasterImages = true };
        var image = new DecodedRasterImage(4, 1, [1, 2, 3, 255, 1, 2, 3, 255, 1, 2, 3, 255, 1, 2, 3, 255]);
        new LabelDrawing("Title", null, 12, ForegroundInk, Icon: RasterImage.FromDecoded(image).Capture(ForegroundInk), TextOffset: 20).Draw(context, 100, 32);

        Assert.That(context.Images.Single().Source, Is.SameAs(image));
        Assert.That(context.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(0, 14, 16, 4)));
        Assert.That(context.Texts.Single().Bounds, Is.EqualTo(new LogicalBounds(20, 0, 80, 32)));
        Assert.That(context.Texts.Single().VerticalCenter, Is.False);
    }

    [Test]
    public void CompiledButtonFaceDrawsGradientBeforeCaption()
    {
        var context = new RecordingContext();
        LogicalBounds bounds = new(0, 0, 40, 20);
        var gradient = new CssGradient([
            new(0, new RgbaColor(255, 255, 255, 255)), new(.5, new RgbaColor(244, 244, 244, 255)),
            new(1, new RgbaColor(230, 232, 234, 255))]);
        var decoration = new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            BackgroundImage: gradient);
        var control = new CapturedControl(new ButtonDrawing("Run", ForegroundInk, 12, null), bounds, bounds,
            decoration, false, bounds);
        new ControlFrame([control]).Draw(context, bounds);

        Assert.That(context.Fills, Has.Count.EqualTo(20));
        Assert.That(context.Fills.All(fill => fill.Bounds.X == 0 && fill.Bounds.Width == 40 && fill.Bounds.Y >= 0 &&
            fill.Bounds.Bottom <= 20 && fill.Bounds.Height == 1), Is.True);
        Assert.That(context.Fills.Sum(fill => fill.Bounds.Height), Is.EqualTo(20).Within(0.0001));
        for (int band = 0; band < context.Fills.Count; band++)
        {
            Assert.That(context.Fills[band].Bounds.Y, Is.EqualTo(band));
            if (band > 0)
                Assert.That(context.Fills[band].Bounds.Y, Is.EqualTo(context.Fills[band - 1].Bounds.Bottom).Within(0.0001));
        }
        RgbColor[] colours = context.Fills.Select(fill => fill.Colour).ToArray();
        Assert.That(colours[0], Is.EqualTo(new RgbColor(254, 254, 254)));
        Assert.That(colours[9], Is.EqualTo(new RgbColor(245, 245, 245)));
        Assert.That(colours[10], Is.EqualTo(new RgbColor(243, 243, 244)));
        Assert.That(colours[^1], Is.EqualTo(new RgbColor(231, 233, 235)));
        Assert.That(colours.Zip(colours.Skip(1), (a, b) => a.R >= b.R).All(value => value), Is.True);
        Assert.That(colours.Zip(colours.Skip(1), (a, b) => a.G >= b.G).All(value => value), Is.True);
        Assert.That(colours.Zip(colours.Skip(1), (a, b) => a.B >= b.B).All(value => value), Is.True);
        Assert.That(colours.All(colour => colour.R is >= 230 and <= 255 && colour.G is >= 232 and <= 255 &&
            colour.B is >= 234 and <= 255), Is.True);
        Assert.That(colours.Distinct().Count(), Is.GreaterThan(1));
        int caption = context.Operations.FindIndex(operation => operation.Kind == "Text" && operation.Text == "Run");
        Assert.That(caption, Is.EqualTo(context.Fills.Count));
        Assert.That(context.Operations, Has.Count.EqualTo(context.Fills.Count + 1));
        Assert.That(context.Operations.Take(caption).All(operation => operation.Kind == "Fill"), Is.True);
        Assert.That(context.Operations[^1], Is.EqualTo(("Text", "Run")));
        Assert.That(context.Texts.Single().Text, Is.EqualTo("Run"));
        Assert.That(context.Texts.Single().VerticalCenter, Is.True);
    }

    [Test]
    public void SolidButtonDecorationKeepsExplicitBackgroundAndBorder()
    {
        var background = new RgbaColor(9, 19, 29, 255);
        var context = new RecordingContext();
        LogicalBounds bounds = new(0, 0, 40, 20);
        var border = new CapturedBorderEdge(1, new RgbaColor(100, 110, 120, 255));
        var decoration = new CapturedBoxDecoration(background, border, border, border, border);
        var control = new CapturedControl(new ButtonDrawing("Plain", ForegroundInk, 12, null), bounds, bounds,
            decoration, false, bounds);
        new ControlFrame([control]).Draw(context, bounds);

        Assert.That(context.Fills, Has.Count.EqualTo(5));
        Assert.That(context.Fills[0], Is.EqualTo((new LogicalBounds(0, 0, 40, 20), new RgbColor(9, 19, 29))));
        Assert.That(context.Fills.Skip(1).All(fill => fill.Colour == new RgbColor(100, 110, 120)), Is.True);
        Assert.That(context.Texts.Single().VerticalCenter, Is.True);
    }

    [Test]
    public void AuthoredRoundedBoxReplaysAsymmetricEdgesAndKeepsTheRoundedCornerClear()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(64));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(48));
        element.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(18, 28, 38, 255));
        element.LocalStyle.Set(StyleProperties.BorderRadius, 12d);

        RgbaColor left = new(210, 35, 45, 255), top = new(35, 190, 55, 255);
        RgbaColor right = new(40, 75, 220, 255), bottom = new(220, 175, 30, 255);
        SetBorder(element, LayoutProperties.BorderLeftWidth, LayoutProperties.BorderLeftStyle,
            LayoutProperties.BorderLeftColor, 4, left);
        SetBorder(element, LayoutProperties.BorderTopWidth, LayoutProperties.BorderTopStyle,
            LayoutProperties.BorderTopColor, 6, top);
        SetBorder(element, LayoutProperties.BorderRightWidth, LayoutProperties.BorderRightStyle,
            LayoutProperties.BorderRightColor, 8, right);
        SetBorder(element, LayoutProperties.BorderBottomWidth, LayoutProperties.BorderBottomStyle,
            LayoutProperties.BorderBottomColor, 10, bottom);
        root.AddChild(element);

        LogicalBounds viewport = new(0, 0, 80, 64);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(element, out LayoutBox layout), Is.True);
        LogicalBounds bounds = new(0, 0, 64, 48);
        Assert.That(layout.BorderBox, Is.EqualTo(bounds));
        using ControlFrame frame = coordinator.Capture();
        CapturedControl captured = frame.DrawOrder.Single(entry => entry.Bounds == bounds && entry.Decoration is not null);
        CapturedBoxDecoration decoration = captured.Decoration!;
        Assert.That(decoration.Background, Is.EqualTo(new RgbaColor(18, 28, 38, 255)));
        Assert.That(decoration.Radius, Is.EqualTo(12));
        Assert.That(decoration.Left, Is.EqualTo(new CapturedBorderEdge(4, left)));
        Assert.That(decoration.Top, Is.EqualTo(new CapturedBorderEdge(6, top)));
        Assert.That(decoration.Right, Is.EqualTo(new CapturedBorderEdge(8, right)));
        Assert.That(decoration.Bottom, Is.EqualTo(new CapturedBorderEdge(10, bottom)));

        var context = new RecordingContext();
        frame.Draw(context, viewport);
        Assert.That(context.Fills, Is.Not.Empty);
        Assert.That(context.Fills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 &&
            fill.Bounds.Right <= bounds.Width && fill.Bounds.Bottom <= bounds.Height), Is.True);
        AssertLastFillAt(context, 32.5, 3.5, new RgbColor(top.R, top.G, top.B));
        AssertLastFillAt(context, 2.5, 24.5, new RgbColor(left.R, left.G, left.B));
        AssertLastFillAt(context, 60.5, 24.5, new RgbColor(right.R, right.G, right.B));
        AssertLastFillAt(context, 32.5, 42.5, new RgbColor(bottom.R, bottom.G, bottom.B));
        AssertLastFillAt(context, 32.5, 24.5, new RgbColor(18, 28, 38));
        AssertNoFillAt(context, 0.5, 0.5);
        Assert.That(context.Fills.Count(fill => fill.Colour == new RgbColor(left.R, left.G, left.B)), Is.GreaterThan(0));
        Assert.That(context.Fills.Count(fill => fill.Colour == new RgbColor(top.R, top.G, top.B)), Is.GreaterThan(0));
        Assert.That(context.Fills.Count(fill => fill.Colour == new RgbColor(right.R, right.G, right.B)), Is.GreaterThan(0));
        Assert.That(context.Fills.Count(fill => fill.Colour == new RgbColor(bottom.R, bottom.G, bottom.B)), Is.GreaterThan(0));
    }

    [Test]
    public void AuthoredRoundedInsetShadowReplaysInsideTheBorderAndKeepsTheCornerClear()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var element = new UiElement { Tag = "div" };
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(72));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(56));
        RgbaColor background = new(18, 28, 38, 255);
        RgbaColor border = new(95, 105, 115, 255); RgbColor shadow = new(185, 45, 145);
        element.LocalStyle.Set(StyleProperties.BackgroundColor, background);
        element.LocalStyle.Set(StyleProperties.BorderRadius, 16d);
        var hardInsetShadow = new BoxShadow(0, 0, 0, 6, new RgbaColor(shadow.R, shadow.G, shadow.B, 255), inset: true);
        element.LocalStyle.Set(StyleProperties.BoxShadow, new BoxShadowList(hardInsetShadow));
        SetBorder(element, LayoutProperties.BorderLeftWidth, LayoutProperties.BorderLeftStyle,
            LayoutProperties.BorderLeftColor, 4, border);
        SetBorder(element, LayoutProperties.BorderTopWidth, LayoutProperties.BorderTopStyle,
            LayoutProperties.BorderTopColor, 4, border);
        SetBorder(element, LayoutProperties.BorderRightWidth, LayoutProperties.BorderRightStyle,
            LayoutProperties.BorderRightColor, 4, border);
        SetBorder(element, LayoutProperties.BorderBottomWidth, LayoutProperties.BorderBottomStyle,
            LayoutProperties.BorderBottomColor, 4, border);
        root.AddChild(element);

        LogicalBounds viewport = new(0, 0, 88, 72);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(element, out LayoutBox layout), Is.True);
        LogicalBounds bounds = new(0, 0, 72, 56);
        Assert.That(layout.BorderBox, Is.EqualTo(bounds));
        using ControlFrame frame = coordinator.Capture();
        CapturedControl captured = frame.DrawOrder.Single(entry => entry.Bounds == bounds && entry.Decoration is not null);
        CapturedBoxDecoration decoration = captured.Decoration!;
        Assert.That(decoration.Background, Is.EqualTo(background));
        Assert.That(decoration.Radius, Is.EqualTo(16));
        Assert.That(decoration.Shadow, Is.EqualTo(new BoxShadowList(hardInsetShadow)));
        Assert.That(decoration.Left, Is.EqualTo(new CapturedBorderEdge(4, border)));
        Assert.That(decoration.Top, Is.EqualTo(new CapturedBorderEdge(4, border)));
        Assert.That(decoration.Right, Is.EqualTo(new CapturedBorderEdge(4, border)));
        Assert.That(decoration.Bottom, Is.EqualTo(new CapturedBorderEdge(4, border)));

        var context = new RecordingContext();
        frame.Draw(context, viewport);
        Assert.That(context.Fills, Is.Not.Empty);
        Assert.That(context.Fills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 &&
            fill.Bounds.Right <= bounds.Width && fill.Bounds.Bottom <= bounds.Height), Is.True);
        AssertLastFillAt(context, 2.5, 28.5, border);
        AssertLastFillAt(context, 7.5, 28.5, shadow);
        AssertLastFillAt(context, 36.5, 28.5, new RgbColor(background.R, background.G, background.B));
        AssertNoFillAt(context, 0.5, 0.5);
        Assert.That(context.Fills.Count(fill => fill.Colour == new RgbColor(border.R, border.G, border.B)), Is.GreaterThan(0));
        Assert.That(context.Fills.Count(fill => fill.Colour == shadow), Is.GreaterThan(0));
    }

    [Test]
    public void MixedCornerControlAndOutlineReplayInsideTheirAncestorClip()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var viewport = new UiElement { Tag = "div" };
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement { Tag = "div" };
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        content.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);

        var button = new Button("Clip");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.BoxSizing, LayoutBoxSizing.BorderBox);
        button.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        button.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(24));
        button.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(5));
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(52));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(52));
        button.LocalStyle.Set(StyleProperties.BorderTopLeftRadius, 14d);
        button.LocalStyle.Set(StyleProperties.BorderTopRightRadius, 4d);
        button.LocalStyle.Set(StyleProperties.BorderBottomRightRadius, 0d);
        button.LocalStyle.Set(StyleProperties.BorderBottomLeftRadius, 2d);
        button.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(24, 34, 44, 255));
        button.LocalStyle.Set(StyleProperties.BoxShadow,
            new BoxShadowList(new BoxShadow(0, 3, 4, 0, new RgbaColor(0, 0, 0, 128))));
        button.LocalStyle.Set(StyleProperties.Outline, new OutlineStyle(3, new RgbaColor(220, 40, 120, 255)));
        button.LocalStyle.Set(StyleProperties.OutlineOffset, 3d);
        content.AddChild(button);
        viewport.AddChild(content);
        root.AddChild(viewport);

        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds hostViewport = new(0, 0, 50, 40);
        coordinator.Update(hostViewport);
        using ControlFrame frame = coordinator.Capture();

        CapturedControl control = frame.Controls.Single(entry => ReferenceEquals(entry.Origin, button));
        LogicalBounds contentClip = control.Bounds.Intersect(hostViewport);
        Assert.That(control.Clip, Is.EqualTo(contentClip));
        CapturedBoxDecoration decoration = frame.DrawOrder.Select(entry => entry.Decoration).Single(decoration =>
            decoration is { Shadow: not null } && decoration.Background == new RgbaColor(24, 34, 44, 255))!;
        Assert.That(decoration.Radii, Is.EqualTo(new BorderRadii(14, 4, 0, 2)));
        CapturedControl outlineEntry = frame.DrawOrder.Single(entry => entry.Drawing is ContourOutlineDrawing);
        ContourOutlineDrawing outline = (ContourOutlineDrawing)outlineEntry.Drawing!;
        Assert.That(outlineEntry.Clip, Is.EqualTo(hostViewport));
        Assert.That(outlineEntry.Bounds.Intersect(hostViewport), Is.EqualTo(outlineEntry.Bounds));
        Assert.That(outline.Inner.TopLeft, Is.EqualTo(new RoundedCornerRadii(17, 17)));
        Assert.That(outline.Inner.TopRight, Is.EqualTo(new RoundedCornerRadii(7, 7)));
        Assert.That(outline.Inner.BottomRight, Is.EqualTo(default(RoundedCornerRadii)));
        Assert.That(outline.Inner.BottomLeft, Is.EqualTo(new RoundedCornerRadii(5, 5)));
        Assert.That(outline.Outer.TopLeft, Is.EqualTo(new RoundedCornerRadii(20, 20)));
        Assert.That(outline.Outer.TopRight, Is.EqualTo(new RoundedCornerRadii(10, 10)));
        Assert.That(outline.Outer.BottomRight, Is.EqualTo(default(RoundedCornerRadii)));
        Assert.That(outline.Outer.BottomLeft, Is.EqualTo(new RoundedCornerRadii(8, 8)));
        var context = new RecordingContext(pixelScale: 1) { SupportsRasterImages = true };

        frame.Draw(context, hostViewport);

        Assert.That(context.Images, Is.Not.Empty);
        Assert.That(context.Scopes.Any(scope => scope.Bounds == control.Bounds && scope.Clip == contentClip), Is.True);
        Assert.That(context.Scopes.Any(scope => scope.Bounds == outlineEntry.Bounds &&
            scope.Clip == outlineEntry.Bounds), Is.True);
        Assert.That(outline.Outer.TopLeft, Is.Not.EqualTo(outline.Outer.TopRight));

        button.LocalStyle.Set(StyleProperties.OutlineOffset, -5d);
        coordinator.Update(hostViewport);
        using ControlFrame insetFrame = coordinator.Capture();
        ContourOutlineDrawing insetOutline = insetFrame.DrawOrder.Select(entry => entry.Drawing)
            .OfType<ContourOutlineDrawing>().Single();
        Assert.That(insetOutline.Inner.TopLeft, Is.EqualTo(new RoundedCornerRadii(9, 9)));
        Assert.That(insetOutline.Inner.TopRight, Is.EqualTo(default(RoundedCornerRadii)));
        Assert.That(insetOutline.Inner.BottomRight, Is.EqualTo(default(RoundedCornerRadii)));
        Assert.That(insetOutline.Inner.BottomLeft, Is.EqualTo(default(RoundedCornerRadii)));
        Assert.That(insetOutline.Outer.TopLeft, Is.EqualTo(new RoundedCornerRadii(12, 12)));
        Assert.That(insetOutline.Outer.TopRight, Is.EqualTo(new RoundedCornerRadii(2, 2)));
        Assert.That(insetOutline.Outer.BottomRight, Is.EqualTo(default(RoundedCornerRadii)));
        Assert.That(insetOutline.Outer.BottomLeft, Is.EqualTo(default(RoundedCornerRadii)));
    }

    [Test]
    public void RoundedCornerMaskUsesTheNormalisedUniformSourceRadius()
    {
        RoundedBoxContour contour = RoundedBoxPainter.CreateOuterContour(
            new LogicalBounds(0, 0, 100, 20), new BorderRadii(999),
            GradientPainter.RoundedCorners.TopLeft | GradientPainter.RoundedCorners.TopRight);

        Assert.That(contour.TopLeft, Is.EqualTo(new RoundedCornerRadii(10, 10)));
        Assert.That(contour.TopRight, Is.EqualTo(new RoundedCornerRadii(10, 10)));
        Assert.That(contour.BottomRight, Is.EqualTo(default(RoundedCornerRadii)));
        Assert.That(contour.BottomLeft, Is.EqualTo(default(RoundedCornerRadii)));
    }

    [Test]
    public void OuterSoftShadowUsesWorldGeometryWithoutPaintingInsideTheFace()
    {
        LogicalBounds bounds = new(20, 30, 40, 30);
        var decoration = new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            Radii: new BorderRadii(7, 3, 5, 1), Shadow: new BoxShadowList(new BoxShadow(0, 6, 8, 0, new RgbaColor(0, 0, 0, 128))));
        using var frame = new ControlFrame([
            new CapturedControl(null, bounds, default, decoration, false, new LogicalBounds(0, 0, 100, 100))
        ]);
        var context = new RecordingContext { SupportsRasterImages = true };

        frame.Draw(context, new LogicalBounds(0, 0, 100, 100));

        Assert.That(context.Images, Is.Not.Empty);
        LogicalBounds shadowScope = context.Scopes[0].Bounds;
        Assert.That(context.Scopes[1].Bounds, Is.EqualTo(bounds));
        Assert.That(context.Images.All(image => image.Bounds.X >= 0 && image.Bounds.Y >= 0 &&
            image.Bounds.Right <= shadowScope.Width && image.Bounds.Bottom <= shadowScope.Height), Is.True);
        Assert.That(context.Images.SelectMany(image => image.Source.RgbaPixels.ToArray().Chunk(4))
            .Any(pixel => pixel[3] is > 0 and < 128), Is.True);
        AssertRasterAlphaAt(context.Images, shadowScope, bounds.X + bounds.Width / 2,
            bounds.Y + bounds.Height / 2, 0);
    }

    [Test]
    public void SharpShadowRowsKeepFractionalCoverageAndTheCentreExclusionGate()
    {
        var outer = new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            Shadow: new BoxShadowList(new BoxShadow(0.25, 0, 0, 0, new RgbaColor(0, 0, 0, 128))));
        var outerContext = new RecordingContext { SupportsRasterImages = true };
        BoxShadowPainter.Draw(outerContext, new LogicalBounds(0, 0, 4, 4), outer,
            new LogicalBounds(-1, -1, 8, 8), inset: false);

        Assert.That(RasterAlphaAt(outerContext.Images, default, 4.5, 1.5), Is.EqualTo(32));

        var inset = new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            Shadow: new BoxShadowList(new BoxShadow(1.25, 0, 0, 0, new RgbaColor(0, 0, 0, 128), inset: true)));
        var insetContext = new RecordingContext { SupportsRasterImages = true };
        BoxShadowPainter.Draw(insetContext, new LogicalBounds(0.6, 0.75, 4, 4), inset,
            new LogicalBounds(0, 0, 5, 4), inset: true);

        Assert.That(RasterAlphaAt(insetContext.Images, default, 1.5, 1.5), Is.EqualTo(96));
        Assert.That(RasterAlphaAt(insetContext.Images, default, 0.5, 1.5), Is.Zero,
            "The pixel centre is to the left of the inset even though subpixels lie inside.");
        Assert.That(RasterAlphaAt(insetContext.Images, default, 1.5, 0.5), Is.Zero,
            "The first row has no padding span at its centre.");
    }

    [Test]
    public void SharpOuterShadowUsesTheAsymmetricCornerSpanForEachRow()
    {
        var decoration = new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            Radii: new BorderRadii(4, 0, 0, 0),
            Shadow: new BoxShadowList(new BoxShadow(-1, 0, 0, 0, new RgbaColor(0, 0, 0, 128))));
        var context = new RecordingContext { SupportsRasterImages = true };
        BoxShadowPainter.Draw(context, new LogicalBounds(0, 0, 12, 12), decoration,
            new LogicalBounds(-3, -2, 18, 16), inset: false);

        // These rows cover 3/16 and 12/16 samples as the asymmetric corner span widens.
        Assert.That(RasterAlphaAt(context.Images, default, 0.5, 0.5), Is.EqualTo(24));
        Assert.That(RasterAlphaAt(context.Images, default, 0.5, 1.5), Is.EqualTo(96));
    }

    [Test]
    public void OuterSpreadKeepsASharpSmallCornerCloseToTheCssShadowShape()
    {
        LogicalBounds bounds = new(0, 0, 20, 20);
        var decoration = new CapturedBoxDecoration(null, new(0, null), new(0, null), new(0, null), new(0, null),
            Radius: 1, Shadow: new BoxShadowList(new BoxShadow(0, 0, 0, 10, new RgbaColor(20, 30, 40, 255))));
        LogicalBounds viewport = new(-12, -12, 44, 44);
        using var frame = new ControlFrame([
            new CapturedControl(null, bounds, default, decoration, false, viewport)
        ]);
        var context = new RecordingContext { SupportsRasterImages = true };

        frame.Draw(context, viewport);

        Assert.That(context.Images, Is.Not.Empty);
        LogicalBounds shadowScope = context.Scopes[0].Bounds;
        byte alpha = RasterAlphaAt(context.Images, shadowScope, -8.5, -8.5);
        Assert.That(alpha, Is.GreaterThan(0));
    }

    [Test]
    public void SoftInsetShadowPaintsOverOpaqueBackground()
    {
        LogicalBounds bounds = new(0, 0, 40, 30);
        var decoration = new CapturedBoxDecoration(new RgbaColor(24, 36, 48, 255),
            new(2, new RgbaColor(60, 70, 80, 255)), new(2, new RgbaColor(60, 70, 80, 255)),
            new(2, new RgbaColor(60, 70, 80, 255)), new(2, new RgbaColor(60, 70, 80, 255)), Radius: 6,
            Shadow: new BoxShadowList(new BoxShadow(0, 3, 6, 0, new RgbaColor(0, 0, 0, 100), inset: true)));
        using var frame = new ControlFrame([
            new CapturedControl(null, bounds, default, decoration, false, bounds)
        ]);
        var context = new RecordingContext { SupportsRasterImages = true };

        frame.Draw(context, bounds);

        Assert.That(context.Images, Is.Not.Empty);
        int backgroundIndex = context.Operations.FindIndex(operation => operation.Kind == "Rounded");
        int shadowIndex = context.Operations.FindIndex(operation => operation.Kind == "Image");
        Assert.That(backgroundIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(shadowIndex, Is.GreaterThan(backgroundIndex));
        Assert.That(context.Rounded.Single().Background, Is.EqualTo(new RgbaColor(24, 36, 48, 255)));
        Assert.That(context.Images.SelectMany(image => image.Source.RgbaPixels.ToArray().Chunk(4))
            .Any(pixel => pixel[3] is > 0 and < 100), Is.True);
    }

    [Test]
    public void ShadowRemainsVisibleWhenAButtonFaceIsOutsideItsScrollClipWithoutChangingGeometry()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var viewport = new UiElement();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        content.LocalStyle.Set(LayoutProperties.Position, PositionMode.Relative);
        var button = new Button("offscreen face");
        button.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
        button.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(55));
        button.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(5));
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(20));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        content.AddChild(button);
        viewport.AddChild(content);
        root.AddChild(viewport);
        LogicalBounds hostViewport = new(0, 0, 50, 40);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(hostViewport);
        Assert.That(root.TryGetLayoutBounds(button, out LayoutBox initialLayout), Is.True);
        Assert.That(coordinator.TryGetObservationPlacement(button, out LogicalBounds initialPlacement,
            out LogicalBounds initialClip), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(button, out _, out _), Is.False);
        Assert.That(viewport.ScrollOffsetX, Is.Zero);
        BlockLayoutResult initialBlockLayout = coordinator.GetCompletedBlockLayout()!;
        Assert.That(initialBlockLayout.TryGetScrollState(viewport, out var initialScrollState), Is.True);

        button.LocalStyle.Set(StyleProperties.BoxShadow,
            new BoxShadowList(new BoxShadow(-20, 0, 8, 0, new RgbaColor(45, 135, 255, 180))));
        coordinator.Update(hostViewport);
        Assert.That(root.TryGetLayoutBounds(button, out LayoutBox shadowLayout), Is.True);
        Assert.That(shadowLayout, Is.EqualTo(initialLayout));
        Assert.That(coordinator.TryGetObservationPlacement(button, out LogicalBounds shadowPlacement,
            out LogicalBounds shadowClip), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(button, out _, out _), Is.False);
        Assert.That(shadowPlacement, Is.EqualTo(initialPlacement));
        Assert.That(shadowClip, Is.EqualTo(initialClip));
        Assert.That(viewport.ScrollOffsetX, Is.Zero);
        BlockLayoutResult shadowBlockLayout = coordinator.GetCompletedBlockLayout()!;
        Assert.That(shadowBlockLayout.TryGetScrollState(viewport, out var shadowScrollState), Is.True);
        Assert.That(shadowScrollState, Is.EqualTo(initialScrollState));
        Assert.That(coordinator.TryGetPointerHit(40, 10, out Control? shadowHit), Is.True);
        Assert.That(shadowHit, Is.Null, "Shadow pixels do not extend the button hit target.");
        using (ControlFrame shadowFrame = coordinator.CaptureForPresentation())
        {
            Assert.That(shadowFrame.DrawOrder.Any(entry => entry.Bounds == initialLayout.BorderBox &&
                entry.Decoration?.Shadow is not null), Is.True);
            var context = new RecordingContext { SupportsRasterImages = true };
            shadowFrame.Draw(context, hostViewport);
            Assert.That(context.Images, Is.Not.Empty);
        }

        button.LocalStyle.Set(StyleProperties.BoxShadow, null);
        coordinator.Update(hostViewport);
        Assert.That(root.TryGetLayoutBounds(button, out LayoutBox clearedLayout), Is.True);
        Assert.That(clearedLayout, Is.EqualTo(initialLayout));
        Assert.That(coordinator.TryGetObservationPlacement(button, out LogicalBounds clearedPlacement,
            out LogicalBounds clearedClip), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(button, out _, out _), Is.False);
        Assert.That(clearedPlacement, Is.EqualTo(initialPlacement));
        Assert.That(clearedClip, Is.EqualTo(initialClip));
        Assert.That(viewport.ScrollOffsetX, Is.Zero);
        BlockLayoutResult clearedBlockLayout = coordinator.GetCompletedBlockLayout()!;
        Assert.That(clearedBlockLayout.TryGetScrollState(viewport, out var clearedScrollState), Is.True);
        Assert.That(clearedScrollState, Is.EqualTo(initialScrollState));
        using ControlFrame clearedFrame = coordinator.CaptureForPresentation();
        Assert.That(clearedFrame.DrawOrder.Any(entry => entry.Bounds == initialLayout.BorderBox &&
            entry.Decoration?.Shadow is not null), Is.False);
    }

    private static void AssertRasterAlphaAt(IEnumerable<(DecodedRasterImage Source, LogicalBounds Bounds)> images,
        LogicalBounds scope, double x, double y, byte expectedAlpha)
    {
        Assert.That(RasterAlphaAt(images, scope, x, y), Is.EqualTo(expectedAlpha));
    }

    internal static byte RasterAlphaAt(IEnumerable<(DecodedRasterImage Source, LogicalBounds Bounds)> images,
        LogicalBounds scope, double x, double y)
    {
        foreach ((DecodedRasterImage source, LogicalBounds imageBounds) in images)
        {
            int column = (int)Math.Floor(x - scope.X - imageBounds.X);
            int row = (int)Math.Floor(y - scope.Y - imageBounds.Y);
            if ((uint)column >= (uint)source.Width || (uint)row >= (uint)source.Height) continue;
            return source.RgbaPixels[(row * source.Width + column) * 4 + 3];
        }
        Assert.Fail("The shadow tiles did not cover the requested pixel.");
        return 0;
    }

    [Test]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void TabChromeUsesCompiledFacesAndHonoursGradientNoneAndAppearanceOverrides(bool windows7, bool copyTheme)
    {
        var root = new UiRoot();
        StyleSheet theme = windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue;
        root.SetThemeStyleSheets([copyTheme ? new StyleSheet(theme.Rules, theme.ThemeAppearance) : theme]);
        var tabs = new TabView([("Selected", new UiElement()), ("Other", new UiElement())]);
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 320, 180);
        coordinator.Update(viewport);
        Button selectedHeader = tabs.TestingHeader(0), selectedClose = tabs.TestingCloseButton(0);
        Button otherHeader = tabs.TestingHeader(1);

        Assert.That(otherHeader.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssGradient?> stockImage), Is.True);
        Assert.That(stockImage.Value, Is.Not.Null);
        Assert.That(stockImage.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
        Assert.That(selectedHeader.TryGetEffectiveStyle(LayoutProperties.BorderRightColor, out EffectiveStyle<RgbaColor?> titleJoin), Is.True);
        Assert.That(selectedClose.TryGetEffectiveStyle(LayoutProperties.BorderLeftColor, out EffectiveStyle<RgbaColor?> closeJoin), Is.True);
        Assert.That(titleJoin.Value, Is.EqualTo(closeJoin.Value));
        Assert.That(coordinator.TryGetDisplayPlacement(otherHeader, out LogicalBounds originalBounds, out _), Is.True);

        RgbaColor customFace = new(192, 24, 48, 255);
        var customImage = new CssGradient([new(0, customFace), new(1, customFace)]);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-tab-header-row > .tab-header",
            new StyleDeclaration<CssGradient?>(StyleProperties.BackgroundImage,
                StyleValue<CssGradient?>.From(customImage)))])]);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(otherHeader, out LogicalBounds customBounds, out _), Is.True);
        Assert.That(customBounds, Is.EqualTo(originalBounds));
        using (ControlFrame customFrame = coordinator.Capture())
        {
            var context = new RecordingContext();
            customFrame.Draw(context, viewport);
            Assert.That(context.Fills.Any(fill => fill.Colour == new RgbColor(customFace.R, customFace.G, customFace.B)), Is.True);
            Assert.That(context.InlinePrepared, Is.Not.Empty);
        }

        root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-tab-header-row > .tab-header",
            new StyleDeclaration<CssGradient?>(StyleProperties.BackgroundImage,
                StyleValue<CssGradient?>.From(null)))])]);
        coordinator.Update(viewport);
        Assert.That(otherHeader.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssGradient?> flatImage), Is.True);
        Assert.That(flatImage.Value, Is.Null);
        Assert.That(flatImage.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(coordinator.TryGetDisplayPlacement(otherHeader, out LogicalBounds flatBounds, out _), Is.True);
        Assert.That(flatBounds, Is.EqualTo(originalBounds));
        (LogicalBounds Bounds, RgbColor Colour)[] flatFills;
        using (ControlFrame flatFrame = coordinator.Capture())
        {
            var context = new RecordingContext();
            flatFrame.Draw(context, viewport);
            RgbColor genericBevel = windows7 ? new(123, 158, 189) : new(113, 111, 100);
            Assert.That(context.Fills.Any(fill => fill.Colour == genericBevel), Is.False);
            flatFills = context.Fills.ToArray();
        }

        root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-tab-header-row > .tab-header",
            new StyleDeclaration<ControlAppearance>(StyleProperties.Appearance,
                StyleValue<ControlAppearance>.From(ControlAppearance.None)))])]);
        coordinator.Update(viewport);
        Assert.That(otherHeader.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssGradient?> appearanceImage), Is.True);
        Assert.That(appearanceImage.Value, Is.EqualTo(stockImage.Value));
        Assert.That(coordinator.TryGetDisplayPlacement(otherHeader, out LogicalBounds appearanceBounds, out _), Is.True);
        Assert.That(appearanceBounds, Is.EqualTo(originalBounds));
        using (ControlFrame appearanceFrame = coordinator.Capture())
        {
            var context = new RecordingContext();
            appearanceFrame.Draw(context, viewport);
            Assert.That(context.Fills, Is.EqualTo(flatFills));
        }

        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".gubb-tab-header-row > .tab-header",
                new StyleDeclaration<CssGradient?>(StyleProperties.BackgroundImage,
                    StyleValue<CssGradient?>.From(customImage))),
            new StyleRule(".gubb-tab-header-row > .tab-header",
                new StyleDeclaration<ControlAppearance>(StyleProperties.Appearance,
                    StyleValue<ControlAppearance>.From(ControlAppearance.None)))
        ])]);
        coordinator.Update(viewport);
        using (ControlFrame explicitImageFrame = coordinator.Capture())
        {
            var context = new RecordingContext();
            explicitImageFrame.Draw(context, viewport);
            Assert.That(context.Fills.Any(fill => fill.Colour == new RgbColor(customFace.R, customFace.G, customFace.B)), Is.True);
        }
    }

    [Test]
    public void TabPageJoinChoosesTopCornerMasksFromEachRadiusSource()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
        var tabs = new TabView([("First", new UiElement()), ("Selected", new UiElement()), ("Last", new UiElement())]);
        tabs.SelectedIndex = 1;
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        UiElement pageWrapper = tabs.InternalChildren.OfType<UiElement>()
            .Single(element => ReferenceEquals(element.LocalStyle, tabs.GetPageContainerStyle(tabs.SelectedIndex)));
        pageWrapper.LocalStyle.Set(StyleProperties.BorderTopRightRadius, 8d);
        root.AddChild(tabs);

        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline,
            measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 320, 180));
        Assert.That(pageWrapper.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius,
            out EffectiveStyle<double> topLeftRadius), Is.True);
        Assert.That(topLeftRadius.Source.Origin, Is.EqualTo(StyleOrigin.Framework));
        Assert.That(pageWrapper.TryGetEffectiveStyle(StyleProperties.BorderTopRightRadius,
            out EffectiveStyle<double> topRightRadius), Is.True);
        Assert.That(topRightRadius.Source.Origin, Is.EqualTo(StyleOrigin.Local));

        using ControlFrame frame = coordinator.Capture();
        CapturedBoxDecoration pageDecoration = frame.DrawOrder.Select(entry => entry.Decoration)
            .Single(decoration => decoration?.TopBorderOpening is not null)!;
        Assert.That(pageDecoration.RoundedCorners.HasFlag(GradientPainter.RoundedCorners.TopLeft), Is.False);
        Assert.That(pageDecoration.RoundedCorners.HasFlag(GradientPainter.RoundedCorners.TopRight), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void GubbTabThemeKeepsSelectedOutlineAndJoinsOnlyTheVisibleCloseButton(bool dark)
    {
        bool IsPartOutline(CapturedControl control, RgbaColor colour)
        {
            // Dark rounds only the outer corners. Light uses the same radius on every corner.
            return dark
                ? control.Drawing is ContourOutlineDrawing contour && contour.Colour == colour
                : control.Drawing is RoundedOutlineDrawing rounded && rounded.Colour == colour;
        }

        var root = new UiRoot();
        root.SetThemeStyleSheets([dark ? SuppliedThemes.GubbDark : SuppliedThemes.GubbLight]);
        var tabs = new TabView([("Selected", new UiElement()), ("Other", new UiElement())])
        {
            ShowCloseButtons = true
        };
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline,
            measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 320, 180);
        coordinator.Update(viewport);

        Button selected = tabs.TestingHeader(0);
        Button selectedClose = tabs.TestingCloseButton(0);
        Button inactive = tabs.TestingHeader(1);
        Button inactiveCloseButton = tabs.TestingCloseButton(1);
        RgbaColor selection = dark
            ? new RgbaColor(197, 137, 102, 255)
            : new RgbaColor(255, 191, 77, 255);
        Assert.That(inactive.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> inactiveTop), Is.True);
        Assert.That(inactiveTop.Value, Is.Not.EqualTo(selection));
        Assert.That(selected.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> selectedTop), Is.True);
        Assert.That(selectedTop.Value, Is.EqualTo(selection));
        Assert.That(selectedClose.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> closeTop), Is.True);
        Assert.That(closeTop.Value, Is.EqualTo(selection));
        Assert.That(coordinator.TryGetDisplayPlacement(inactive, out LogicalBounds inactiveBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(inactiveCloseButton, out LogicalBounds inactiveCloseBounds, out _), Is.True);
        RgbaColor authoredCloseText = new(12, 34, 56, 255);
        root.SetStyleSheets([new StyleSheet([new StyleRule(
            ".tab-header.tab-close-hover + .tab-close-button",
            new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(authoredCloseText)))])]);
        coordinator.Update(viewport);
        Assert.That(inactiveCloseButton.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> idleCloseText), Is.True);
        Assert.That(idleCloseText.Value, Is.Not.EqualTo(authoredCloseText));

        using (ControlFrame frame = coordinator.Capture())
        {
            CapturedBoxDecoration inactiveHeader = frame.DrawOrder.Single(control =>
                control.Bounds == inactiveBounds && control.Decoration is not null).Decoration!;
            CapturedBoxDecoration inactiveClose = frame.DrawOrder.Single(control =>
                control.Bounds == inactiveCloseBounds && control.Decoration is not null).Decoration!;
            Assert.That(inactiveHeader.Right.Width, Is.Zero,
                $"The stock shared seam is suppressed; title={inactiveHeader.Right}, close={inactiveClose.Left}.");
            Assert.That(inactiveClose.Left.Width, Is.Zero);
        }

        coordinator.PointerMoved(inactiveBounds.X + inactiveBounds.Width / 2,
            inactiveBounds.Y + inactiveBounds.Height / 2);
        coordinator.Update(viewport);
        Assert.That(inactive.IsHovered, Is.True);
        AssertJoinedFace(inactive, inactiveCloseButton, "title hover");
        Assert.That(inactive.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> hoveredTitleTop), Is.True);
        Assert.That(hoveredTitleTop.Value, Is.EqualTo(dark
            ? new RgbaColor(120, 148, 165, 255)
            : new RgbaColor(97, 156, 232, 255)));
        Assert.That(inactiveCloseButton.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> hoveredCloseTop), Is.True);
        Assert.That(hoveredCloseTop.Value, Is.EqualTo(hoveredTitleTop.Value));

        Assert.That(coordinator.PointerPressed(inactiveBounds.X + inactiveBounds.Width / 2,
            inactiveBounds.Y + inactiveBounds.Height / 2), Is.True);
        coordinator.Update(viewport);
        Assert.That(inactive.IsActive, Is.True);
        AssertJoinedFace(inactive, inactiveCloseButton, "title press");
        coordinator.PointerReleased(inactiveBounds.X + inactiveBounds.Width / 2,
            inactiveBounds.Y + inactiveBounds.Height / 2);
        tabs.SelectedIndex = 0;
        coordinator.Update(viewport);

        coordinator.PointerMoved(inactiveCloseBounds.X + inactiveCloseBounds.Width / 2,
            inactiveCloseBounds.Y + inactiveCloseBounds.Height / 2);
        coordinator.Update(viewport);
        Assert.That(inactiveCloseButton.IsHovered, Is.True);
        Assert.That(inactive.HasClass("tab-close-hover"), Is.True);
        Assert.That(inactiveCloseButton.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> reverseCloseText), Is.True);
        Assert.That(reverseCloseText.Value, Is.EqualTo(authoredCloseText),
            "The paired authored selector resolves when only the interaction class changes.");
        inactiveCloseButton.IsEnabled = false;
        coordinator.Update(viewport);
        Assert.That(inactive.HasClass("tab-close-hover"), Is.False);
        inactiveCloseButton.IsEnabled = true;
        coordinator.Update(viewport);
        Assert.That(inactiveCloseButton.IsHovered, Is.True);
        Assert.That(inactive.HasClass("tab-close-hover"), Is.True,
            "Re-enabling the close under a stationary pointer restores only its paired title state.");
        inactiveCloseButton.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        coordinator.Update(viewport);
        Assert.That(inactive.HasClass("tab-close-hover"), Is.False);
        inactiveCloseButton.LocalStyle.Clear(StyleProperties.Visibility);
        coordinator.Update(viewport);
        Assert.That(tabs.SelectedIndex, Is.Zero, "Moving onto × does not select or close a page.");
        Assert.That(tabs.PageCount, Is.EqualTo(2));
        using (ControlFrame reverseHoverFrame = coordinator.Capture())
        {
            CapturedBoxDecoration reverseTitle = reverseHoverFrame.DrawOrder.Single(control =>
                control.Bounds == inactiveBounds && control.Decoration is not null).Decoration!;
            CapturedBoxDecoration reverseClose = reverseHoverFrame.DrawOrder.Single(control =>
                control.Bounds == inactiveCloseBounds && control.Decoration is not null).Decoration!;
            Assert.That(reverseTitle.Background, Is.EqualTo(dark
                ? new RgbaColor(35, 59, 77, 255)
                : new RgbaColor(220, 232, 248, 255)));
            Assert.That(reverseClose.Background, Is.EqualTo(new RgbaColor(196, 43, 28, 255)));
            Assert.That(reverseClose.Top, Is.EqualTo(reverseTitle.Top));
            Assert.That(reverseClose.Bottom, Is.EqualTo(reverseTitle.Bottom));
            Assert.That(reverseTitle.Left.Width, Is.GreaterThan(0));
            Assert.That(reverseClose.Right.Width, Is.GreaterThan(0));
        }
        Assert.That(inactiveCloseButton.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> reverseHoveredCloseFace), Is.True);
        Assert.That(reverseHoveredCloseFace.Value, Is.EqualTo(new RgbaColor(196, 43, 28, 255)));

        inactiveCloseButton.IsEnabled = false;
        coordinator.PointerMoved(inactiveBounds.X + inactiveBounds.Width / 2,
            inactiveBounds.Y + inactiveBounds.Height / 2);
        coordinator.Update(viewport);
        AssertDisabledCloseFace("title hover");
        Assert.That(coordinator.PointerPressed(inactiveBounds.X + inactiveBounds.Width / 2,
            inactiveBounds.Y + inactiveBounds.Height / 2), Is.True);
        coordinator.Update(viewport);
        AssertDisabledCloseFace("title press");
        coordinator.PointerReleased(viewport.Right + 20, viewport.Bottom + 20);
        inactiveCloseButton.IsEnabled = true;
        coordinator.Update(viewport);

        Assert.That(coordinator.TryGetDisplayPlacement(selected, out LogicalBounds selectedBounds, out _), Is.True);
        coordinator.PointerMoved(selectedBounds.X + selectedBounds.Width / 2,
            selectedBounds.Y + selectedBounds.Height / 2);
        coordinator.Update(viewport);
        Assert.That(inactive.HasClass("tab-close-hover"), Is.False);
        Assert.That(selected.IsHovered, Is.True);
        Assert.That(inactiveCloseButton.TryGetEffectiveStyle(StyleProperties.Color,
            out EffectiveStyle<RgbaColor> returnedCloseText), Is.True);
        Assert.That(returnedCloseText.Value, Is.Not.EqualTo(authoredCloseText),
            "Leaving the close part removes its paired authored selector.");
        AssertSelectedCloseKeepsOrangeRim(coordinator, selectedClose, selection);

        Assert.That(coordinator.PointerPressed(selectedBounds.X + selectedBounds.Width / 2,
            selectedBounds.Y + selectedBounds.Height / 2), Is.True);
        coordinator.Update(viewport);
        Assert.That(selected.IsActive, Is.True);
        AssertSelectedCloseKeepsOrangeRim(coordinator, selectedClose, selection);
        coordinator.PointerReleased(selectedBounds.X + selectedBounds.Width / 2,
            selectedBounds.Y + selectedBounds.Height / 2);

        Assert.That(coordinator.TryGetDisplayPlacement(selectedClose, out LogicalBounds selectedCloseBounds, out _), Is.True);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(selected), Is.True);
        coordinator.Update(viewport);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(selected));
        Assert.That(selected.IsFocused, Is.True);
        Assert.That(selected.IsFocusVisible, Is.False,
            "Programmatic focus after a mouse click does not show the keyboard outline.");
        RgbaColor focusColour = dark ? new(240, 198, 170, 255) : new(29, 78, 216, 255);
        using (ControlFrame pointerFocusedFrame = coordinator.Capture())
        {
            Assert.That(pointerFocusedFrame.DrawOrder.Any(control =>
                control.Drawing is RectangleDrawing rectangle && rectangle.Colour == focusColour), Is.False,
                "The selected tab has no keyboard outline after pointer focus.");
        }

        coordinator.SetShowFocusCues(show: true);
        coordinator.Update(viewport);
        Assert.That(selected.TryGetEffectiveStyle(StyleProperties.Outline,
            out EffectiveStyle<OutlineStyle?> selectedOutline), Is.True);
        Assert.That(selectedOutline.Source.Origin, Is.EqualTo(StyleOrigin.Theme));
        using (ControlFrame focusedFrame = coordinator.Capture())
        {
            CapturedControl[] titleOutline = focusedFrame.DrawOrder.Where(control =>
                control.Drawing is RectangleDrawing rectangle && rectangle.Colour == focusColour).ToArray();
            Assert.That(titleOutline, Has.Length.EqualTo(4),
                "The focused title and visible close face share one four-edge inset outline.");
            Assert.That(titleOutline.Min(control => control.Bounds.X), Is.LessThan(selectedCloseBounds.X));
            Assert.That(titleOutline.Max(control => control.Bounds.Right), Is.GreaterThan(selectedCloseBounds.X));
        }

        RgbaColor authoredCloseOutlineColour = new(5, 17, 29, 255);
        selectedClose.LocalStyle.Set(StyleProperties.Outline,
            new OutlineStyle(2, authoredCloseOutlineColour));
        selectedClose.LocalStyle.Set(StyleProperties.OutlineOffset, -2d);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(selected, out selectedBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(selectedClose, out selectedCloseBounds, out _), Is.True);
        using (ControlFrame authoredCloseFrame = coordinator.Capture())
        {
            int closeFaceIndex = Array.FindIndex(authoredCloseFrame.DrawOrder.ToArray(), control =>
                control.Bounds == selectedCloseBounds && control.Decoration is not null);
            int[] closeInsetIndexes = authoredCloseFrame.DrawOrder.Select((control, index) => (control, index))
                .Where(item => IsPartOutline(item.control, authoredCloseOutlineColour))
                .Select(item => item.index).ToArray();
            int[] joinedInsetIndexes = authoredCloseFrame.DrawOrder.Select((control, index) => (control, index))
                .Where(item => item.control.Drawing is RectangleDrawing rectangle &&
                    rectangle.Colour == focusColour)
                .Select(item => item.index).ToArray();

            Assert.That(closeInsetIndexes, Has.Length.EqualTo(1));
            Assert.That(joinedInsetIndexes, Has.Length.EqualTo(4));
            Assert.That(closeFaceIndex, Is.GreaterThanOrEqualTo(0));
            Assert.That(closeFaceIndex, Is.LessThan(closeInsetIndexes.Min()));
            Assert.That(closeInsetIndexes.Max(), Is.LessThan(joinedInsetIndexes.Min()),
                "The close's authored inset is drawn before the title-owned joined outline.");
        }

        RgbaColor authoredTitleOutlineColour = new(23, 41, 59, 255);
        selected.LocalStyle.Set(StyleProperties.Outline,
            new OutlineStyle(2, authoredTitleOutlineColour));
        coordinator.Update(viewport);
        using (ControlFrame authoredTitleFrame = coordinator.Capture())
        {
            CapturedControl[] authoredTitleInset = authoredTitleFrame.DrawOrder.Where(control =>
                IsPartOutline(control, authoredTitleOutlineColour)).ToArray();
            Assert.That(authoredTitleInset, Has.Length.EqualTo(1));
            Assert.That(authoredTitleInset.Max(control => control.Bounds.Right), Is.LessThanOrEqualTo(selectedBounds.Right),
                "An authored title outline stays on the title instead of joining the close face.");
        }

        selected.LocalStyle.Clear(StyleProperties.Outline);
        selected.LocalStyle.Set(StyleProperties.OutlineOffset, -2d);
        coordinator.Update(viewport);
        using (ControlFrame authoredTitleOffsetFrame = coordinator.Capture())
        {
            CapturedControl[] themeColourInset = authoredTitleOffsetFrame.DrawOrder.Where(control =>
                IsPartOutline(control, focusColour)).ToArray();
            Assert.That(themeColourInset, Has.Length.EqualTo(1));
            Assert.That(themeColourInset.Max(control => control.Bounds.Right), Is.LessThanOrEqualTo(selectedBounds.Right),
                "An authored title offset keeps the theme outline on the title instead of joining the close face.");
        }

        selectedClose.LocalStyle.Clear(StyleProperties.Outline);
        selectedClose.LocalStyle.Clear(StyleProperties.OutlineOffset);
        selected.LocalStyle.Clear(StyleProperties.OutlineOffset);
        coordinator.Update(viewport);

        Assert.That(coordinator.SetKeyboardTarget(selectedClose), Is.True);
        coordinator.Update(viewport);
        Assert.That(selectedClose.IsFocused, Is.True);
        using (ControlFrame closeFocusedFrame = coordinator.Capture())
        {
            CapturedControl[] closeOnlyOutline = closeFocusedFrame.DrawOrder.Where(control =>
                IsPartOutline(control, focusColour)).ToArray();
            Assert.That(closeOnlyOutline, Has.Length.EqualTo(1));
            Assert.That(closeOnlyOutline.Min(control => control.Bounds.X), Is.GreaterThanOrEqualTo(selectedCloseBounds.X));
            Assert.That(closeOnlyOutline.Max(control => control.Bounds.Right), Is.LessThanOrEqualTo(selectedCloseBounds.Right),
                "A close-only focus outline stays on the close part.");
        }

        Assert.That(coordinator.SetKeyboardTarget(selected), Is.True);
        coordinator.Update(viewport);
        selected.LocalStyle.Set(StyleProperties.Visibility, VisibilityMode.Hidden);
        coordinator.Update(viewport);
        using (ControlFrame hiddenTitleFrame = coordinator.Capture())
        {
            CapturedControl[] remainingFocus = hiddenTitleFrame.DrawOrder.Where(control =>
                control.Drawing is RectangleDrawing rectangle && rectangle.Colour == focusColour).ToArray();
            Assert.That(remainingFocus.All(control => control.Bounds.Right <= selectedBounds.Right), Is.True,
                "A hidden title does not leave its joined outline around the visible close part.");
        }
        selected.LocalStyle.Clear(StyleProperties.Visibility);
        coordinator.Update(viewport);

        coordinator.PointerMoved(selectedCloseBounds.X + selectedCloseBounds.Width / 2,
            selectedCloseBounds.Y + selectedCloseBounds.Height / 2);
        coordinator.Update(viewport);
        Assert.That(selectedClose.IsHovered, Is.True);
        Assert.That(selected.HasClass("tab-close-hover"), Is.True,
            "Hovering the close face keeps the paired title in its joined state.");
        Assert.That(selectedClose.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> hoveredCloseFace), Is.True);
        Assert.That(hoveredCloseFace.Value, Is.EqualTo(new RgbaColor(196, 43, 28, 255)));
        Assert.That(selectedClose.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> hoveredSelectedTop), Is.True);
        Assert.That(hoveredSelectedTop.Value, Is.EqualTo(selection));
        Assert.That(selectedClose.TryGetEffectiveStyle(LayoutProperties.BorderRightColor,
            out EffectiveStyle<RgbaColor?> hoveredSelectedRight), Is.True);
        Assert.That(hoveredSelectedRight.Value, Is.EqualTo(selection));

        coordinator.PointerMoved(selectedBounds.X + selectedBounds.Width / 2,
            selectedBounds.Y + selectedBounds.Height / 2);
        coordinator.Update(viewport);
        Assert.That(selectedClose.IsHovered, Is.False);
        Assert.That(selected.HasClass("tab-close-hover"), Is.False,
            "Leaving the close face clears the paired title state before ordinary title hover applies.");

        selectedClose.IsEnabled = false;
        coordinator.Update(viewport);
        Assert.That(selectedClose.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> disabledCloseFace), Is.True);
        Assert.That(disabledCloseFace.Value, Is.EqualTo(dark
            ? new RgbaColor(37, 42, 49, 255)
            : new RgbaColor(240, 242, 245, 255)));
        Assert.That(selectedClose.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> disabledSelectedTop), Is.True);
        Assert.That(disabledSelectedTop.Value, Is.EqualTo(dark
            ? new RgbaColor(52, 75, 92, 255)
            : new RgbaColor(223, 227, 233, 255)));
        Assert.That(selectedClose.TryGetEffectiveStyle(LayoutProperties.BorderRightColor,
            out EffectiveStyle<RgbaColor?> disabledSelectedRight), Is.True);
        Assert.That(disabledSelectedRight.Value, Is.EqualTo(disabledSelectedTop.Value));

        static void AssertSelectedCloseKeepsOrangeRim(ControlCoordinator coordinator,
            Button selectedClose, RgbaColor expected)
        {
            Assert.That(selectedClose.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
                out EffectiveStyle<RgbaColor?> top), Is.True);
            Assert.That(top.Value, Is.EqualTo(expected));
            Assert.That(selectedClose.TryGetEffectiveStyle(LayoutProperties.BorderRightColor,
                out EffectiveStyle<RgbaColor?> right), Is.True);
            Assert.That(right.Value, Is.EqualTo(expected));

            Assert.That(coordinator.TryGetDisplayPlacement(selectedClose,
                out LogicalBounds closeBounds, out _), Is.True);
            using ControlFrame frame = coordinator.Capture();
            CapturedBoxDecoration closeDecoration = frame.DrawOrder.Single(control =>
                control.Bounds == closeBounds && control.Decoration is not null).Decoration!;
            Assert.That(closeDecoration.Top.Colour, Is.EqualTo(expected));
            Assert.That(closeDecoration.Right.Colour, Is.EqualTo(expected));
        }

        void AssertJoinedFace(Button title, Button close, string state)
        {
            Assert.That(coordinator.TryGetDisplayPlacement(title, out LogicalBounds titleBounds, out _), Is.True);
            Assert.That(coordinator.TryGetDisplayPlacement(close, out LogicalBounds closeBounds, out _), Is.True);
            using ControlFrame frame = coordinator.Capture();
            CapturedBoxDecoration titleDecoration = frame.DrawOrder.Single(control =>
                control.Bounds == titleBounds && control.Decoration is not null).Decoration!;
            CapturedBoxDecoration closeDecoration = frame.DrawOrder.Single(control =>
                control.Bounds == closeBounds && control.Decoration is not null).Decoration!;
            Assert.That(closeDecoration.Background, Is.EqualTo(titleDecoration.Background),
                $"The title and close face colours agree during {state}.");
            Assert.That(closeDecoration.BackgroundImage, Is.EqualTo(titleDecoration.BackgroundImage),
                $"The title and close gradients agree during {state}.");
            Assert.That(closeDecoration.Top, Is.EqualTo(titleDecoration.Top),
                $"The top border stays continuous during {state}.");
            Assert.That(closeDecoration.Bottom, Is.EqualTo(titleDecoration.Bottom),
                $"The bottom border stays continuous during {state}.");
            Assert.That(titleDecoration.Left.Width, Is.GreaterThan(0),
                $"The title keeps its outside left edge during {state}.");
            Assert.That(closeDecoration.Right.Width, Is.GreaterThan(0),
                $"The close keeps its outside right edge during {state}.");
        }

        void AssertDisabledCloseFace(string state)
        {
            using ControlFrame frame = coordinator.Capture();
            CapturedBoxDecoration close = frame.DrawOrder.Single(control =>
                control.Bounds == inactiveCloseBounds && control.Decoration is not null).Decoration!;
            Assert.That(close.Background, Is.EqualTo(dark
                ? new RgbaColor(37, 42, 49, 255)
                : new RgbaColor(240, 242, 245, 255)),
                $"The disabled × keeps its theme face beside a {state} title.");
            Assert.That(close.Top.Colour, Is.EqualTo(dark
                ? new RgbaColor(52, 75, 92, 255)
                : new RgbaColor(223, 227, 233, 255)),
                $"The disabled × keeps its theme edge beside a {state} title.");
        }

        root.SetStyleSheets([new StyleSheet([new StyleRule(".gubb-tab-header-row > .tab-header",
            new StyleDeclaration<LayoutLength>(LayoutProperties.BorderRightWidth,
                StyleValue<LayoutLength>.From(LayoutLength.Pixels(3))))])]);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(inactive, out inactiveBounds, out _), Is.True);
        using (ControlFrame frame = coordinator.Capture())
        {
            CapturedBoxDecoration authoredInactiveHeader = frame.DrawOrder.Single(control =>
                control.Bounds == inactiveBounds && control.Decoration is not null).Decoration!;
            Assert.That(authoredInactiveHeader.Right.Width, Is.EqualTo(3),
                "An application-authored inward edge remains visible as requested.");
        }

        selectedClose.IsEnabled = true;
        coordinator.PointerMoved(selectedCloseBounds.X + selectedCloseBounds.Width / 2,
            selectedCloseBounds.Y + selectedCloseBounds.Height / 2);
        coordinator.Update(viewport);
        Assert.That(selected.HasClass("tab-close-hover"), Is.True);

        root.SetStyleSheets([]);
        tabs.AllowReordering = true;
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(selected), Is.True);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(selected, out selectedBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(inactive, out inactiveBounds, out _), Is.True);
        Assert.That(coordinator.PointerPressed(selectedBounds.X + selectedBounds.Width / 2,
            selectedBounds.Y + selectedBounds.Height / 2), Is.True);
        coordinator.PointerMoved(inactiveBounds.X + inactiveBounds.Width / 2,
            inactiveBounds.Y + inactiveBounds.Height / 2);
        coordinator.PointerReleased(inactiveBounds.X + inactiveBounds.Width / 2,
            inactiveBounds.Y + inactiveBounds.Height / 2);
        coordinator.Update(viewport);
        Assert.That(tabs.Headers[1], Is.SameAs(selected));
        Assert.That(tabs.TestingCloseButton(1), Is.SameAs(selectedClose));
        Assert.That(coordinator.SetKeyboardTarget(selected), Is.True);
        coordinator.SetShowFocusCues(show: true);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(selected, out selectedBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(selectedClose, out selectedCloseBounds, out _), Is.True);
        using (ControlFrame reorderedFrame = coordinator.Capture())
        {
            CapturedControl[] reorderedOutline = reorderedFrame.DrawOrder.Where(control =>
                control.Drawing is RectangleDrawing rectangle && rectangle.Colour == focusColour).ToArray();
            Assert.That(reorderedOutline, Has.Length.EqualTo(4));
            Assert.That(reorderedOutline.Min(control => control.Bounds.X), Is.GreaterThanOrEqualTo(selectedBounds.X));
            Assert.That(reorderedOutline.Min(control => control.Bounds.X), Is.LessThan(selectedCloseBounds.X));
            Assert.That(reorderedOutline.Max(control => control.Bounds.Right), Is.GreaterThan(selectedCloseBounds.X));
            Assert.That(reorderedOutline.Max(control => control.Bounds.Right), Is.LessThanOrEqualTo(selectedCloseBounds.Right));
        }
        coordinator.PointerMoved(selectedCloseBounds.X + selectedCloseBounds.Width / 2,
            selectedCloseBounds.Y + selectedCloseBounds.Height / 2);
        coordinator.Update(viewport);
        Assert.That(selected.HasClass("tab-close-hover"), Is.True);
        tabs.ShowCloseButtons = false;
        Assert.That(selected.HasClass("tab-close-hover"), Is.False,
            "Hiding the close buttons clears the paired presentation class immediately.");
        coordinator.PointerMoved(viewport.Right + 20, viewport.Bottom + 20);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(selected, out selectedBounds, out _), Is.True);
        using (ControlFrame frame = coordinator.Capture())
        {
            CapturedBoxDecoration selectedWithoutClose = frame.DrawOrder.Single(control =>
                control.Bounds == selectedBounds && control.Decoration is not null).Decoration!;
            Assert.That(selectedWithoutClose.Right.Width, Is.GreaterThan(0),
                "A selected title keeps its outer right edge when no close button is visible.");

            if (dark)
            {
                Assert.That(coordinator.TryGetDisplayPlacement(inactive, out LogicalBounds inactiveWithoutCloseBounds, out _), Is.True);
                CapturedBoxDecoration darkInactiveWithoutClose = frame.DrawOrder.Single(control =>
                    control.Bounds == inactiveWithoutCloseBounds && control.Decoration is not null).Decoration!;
                Assert.That(darkInactiveWithoutClose.Right.Colour, Is.EqualTo(new RgbaColor(135, 180, 197, 41)));
                Assert.That(darkInactiveWithoutClose.Right.Colour, Is.Not.EqualTo(darkInactiveWithoutClose.Background));
            }
        }
    }

    [Test]
    public void GubbDarkTabJoinsRoundedSelectedCloseAndKeepsTheOutline()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var tabs = new TabView([("Selected", new UiElement()), ("Other", new UiElement())])
        {
            ShowCloseButtons = true
        };
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline,
            measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 320, 180);
        coordinator.Update(viewport);

        Button selected = tabs.TestingHeader(0);
        Button selectedClose = tabs.TestingCloseButton(0);
        Button otherClose = tabs.TestingCloseButton(1);
        RgbaColor selectionOutline = new(0xc5, 0x89, 0x66, byte.MaxValue);
        Assert.That(coordinator.TryGetDisplayPlacement(selected, out LogicalBounds selectedBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(selectedClose, out LogicalBounds closeBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(otherClose, out LogicalBounds otherCloseBounds, out _), Is.True);
        Assert.That(selectedBounds.X, Is.GreaterThanOrEqualTo(viewport.X));
        Assert.That(closeBounds.Right, Is.LessThanOrEqualTo(viewport.Right));
        Assert.That(otherCloseBounds.Right, Is.LessThanOrEqualTo(viewport.Right));

        using (ControlFrame closeVisibleFrame = coordinator.Capture())
        {
            CapturedBoxDecoration selectedDecoration = closeVisibleFrame.DrawOrder.Single(control =>
                control.Bounds == selectedBounds && control.Decoration is not null).Decoration!;
            CapturedBoxDecoration closeDecoration = closeVisibleFrame.DrawOrder.Single(control =>
                control.Bounds == closeBounds && control.Decoration is not null).Decoration!;
            Assert.That(selectedDecoration.RoundedCorners, Is.EqualTo(GradientPainter.RoundedCorners.TopLeft));
            Assert.That(closeDecoration.RoundedCorners, Is.EqualTo(GradientPainter.RoundedCorners.TopRight));
            Assert.That(selectedDecoration.Top.Colour, Is.EqualTo(selectionOutline));
            Assert.That(closeDecoration.Top.Colour, Is.EqualTo(selectionOutline));
        }

        Button other = tabs.TestingHeader(1);
        other.SetInteractionState(hovered: true);
        coordinator.Update(viewport);
        Assert.That(other.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> otherHoverBackground), Is.True);
        Assert.That(otherClose.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> otherCloseHoverBackground), Is.True);
        Assert.That(otherCloseHoverBackground.Value, Is.EqualTo(otherHoverBackground.Value));
        Assert.That(otherClose.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
            out EffectiveStyle<CssGradient?> otherCloseHoverImage), Is.True);
        Assert.That(otherCloseHoverImage.Value, Is.Null,
            "The hovered close piece matches the matte hovered tab face.");

        tabs.ShowCloseButtons = false;
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(selected, out selectedBounds, out _), Is.True);
        Assert.That(selectedBounds.Right, Is.LessThanOrEqualTo(viewport.Right));
        Assert.That(coordinator.TryGetDisplayPlacement(selectedClose, out _, out _), Is.False);
        using ControlFrame closeHiddenFrame = coordinator.Capture();
        CapturedBoxDecoration unjoinedDecoration = closeHiddenFrame.DrawOrder.Single(control =>
            control.Bounds == selectedBounds && control.Decoration is not null).Decoration!;
        Assert.That(unjoinedDecoration.RoundedCorners,
            Is.EqualTo(GradientPainter.RoundedCorners.TopLeft | GradientPainter.RoundedCorners.TopRight));
        Assert.That(unjoinedDecoration.Top.Colour, Is.EqualTo(selectionOutline));
    }

    [Test]
    public void GubbDarkToggleUsesFrameworkInsetWhenChecked()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var toggle = new ToggleButton("Mode") { IsTabStop = true };
        toggle.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        toggle.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        toggle.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        root.AddChild(toggle);
        var viewport = new LogicalBounds(0, 0, 120, 40);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline,
            measureText: MeasureText);
        coordinator.Update(viewport);

        CapturedBoxDecoration uncheckedDecoration = CaptureDecoration();
        Assert.That(uncheckedDecoration.BackgroundImage, Is.Not.Null);
        Assert.That(uncheckedDecoration.Shadow, Is.Not.Null);
        BoxShadow outerShadow = uncheckedDecoration.Shadow![0];
        Assert.That(outerShadow.Inset, Is.False);
        Assert.That(outerShadow.Blur, Is.GreaterThan(0));

        toggle.IsChecked = true;
        coordinator.Update(viewport);
        CapturedBoxDecoration checkedDecoration = CaptureDecoration();
        Assert.That(checkedDecoration.BackgroundImage, Is.Null);
        Assert.That(checkedDecoration.Shadow?[0].Inset, Is.True);

        toggle.IsChecked = false;
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false), Is.True);
        Assert.That(coordinator.TestingFocusedControl, Is.SameAs(toggle));
        AssertFocusedPerimeter(false);

        toggle.IsChecked = true;
        coordinator.Update(viewport);
        AssertFocusedPerimeter(true);

        toggle.IsEnabled = false;
        coordinator.Update(viewport);
        CapturedBoxDecoration disabledDecoration = CaptureDecoration();
        Assert.That(disabledDecoration.BackgroundImage, Is.Null);
        Assert.That(disabledDecoration.Shadow?[0].Inset, Is.True);

        CapturedBoxDecoration CaptureDecoration()
        {
            Assert.That(coordinator.TryGetDisplayPlacement(toggle, out LogicalBounds bounds, out _, requireEnabled: false), Is.True);
            using ControlFrame frame = coordinator.Capture();
            return frame.DrawOrder.Single(control =>
                control.Bounds == bounds && control.Decoration is not null).Decoration!;
        }

        void AssertFocusedPerimeter(bool isChecked)
        {
            Assert.That(toggle.IsChecked, Is.EqualTo(isChecked));
            var focusInk = new RgbaColor(240, 198, 170, 255);
            CapturedBoxDecoration focusedDecoration = CaptureDecoration();
            Assert.That(focusedDecoration.Top.Colour, Is.EqualTo(focusInk));
            Assert.That(focusedDecoration.Right.Colour, Is.EqualTo(focusInk));
            Assert.That(focusedDecoration.Bottom.Colour, Is.EqualTo(focusInk));
            Assert.That(focusedDecoration.Left.Colour, Is.EqualTo(focusInk));

            using ControlFrame frame = coordinator.Capture();
            ToggleButtonDrawing focusedDrawing = (ToggleButtonDrawing)frame.DrawOrder.Single(control =>
                ReferenceEquals(control.Origin, toggle) && control.Drawing is ToggleButtonDrawing).Drawing!;
            Assert.That(focusedDrawing.HasFocus, Is.True);
            Assert.That(focusedDrawing.FocusInset, Is.Zero);
            Assert.That(focusedDrawing.FocusEdge, Is.Zero);
        }
    }

    [Test]
    public void SegmentedChoiceUsesEachSuppliedThemeSelectionAndFocusColours()
    {
        StyleSheet[] themes =
        [
            SuppliedThemes.GubbDark,
            SuppliedThemes.GubbLight,
            SuppliedThemes.WindowsXpBlue,
            SuppliedThemes.Windows7
        ];

        using var root = new UiRoot();
        root.SetThemeStyleSheets([themes[0]]);
        using var group = new RadioButtonGroup(root);
        var segmented = new UiElement { Tag = "div" };
        root.AddChild(segmented);

        var radio = new RadioButton(group);
        var label = new Label { Text = "Week" };
        label.AddClass("gubb-segment");
        segmented.AddChild(radio);
        segmented.AddChild(label);
        group.SelectedButton = radio;
        radio.SetInteractionState(focused: true, focusVisible: true);

        var resolver = new StyleResolver();
        RgbaColor? previousSelection = null;
        foreach (StyleSheet theme in themes)
        {
            root.SetThemeStyleSheets([theme]);
            resolver.Update(root);

            Assert.That(label.TryGetEffectiveStyle(StyleProperties.Color,
                out EffectiveStyle<RgbaColor> foreground), Is.True);
            Assert.That(foreground.Value, Is.EqualTo(new RgbaColor(255, 255, 255, 255)));
            Assert.That(label.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
                out EffectiveStyle<RgbaColor?> background), Is.True);
            Assert.That(background.Value, Is.Not.Null);
            Assert.That(background.Value, Is.Not.EqualTo(previousSelection));
            previousSelection = background.Value;

            Assert.That(label.TryGetEffectiveStyle(StyleProperties.BoxShadow,
                out EffectiveStyle<BoxShadowList?> focusShadow), Is.True);
            BoxShadow? focus = focusShadow.Value?.Single();
            Assert.That(focus?.Inset, Is.True);
            Assert.That(focus?.Colour, Is.Not.EqualTo(background.Value));
        }
    }

    [Test]
    public void GubbDarkSplitButtonArrowJoinsPrimaryBorderColours()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var split = new SplitButton { Text = "Save" };
        split.MenuRequested += static (_, _) => { };
        root.AddChild(split);

        new StyleResolver().Update(root);

        Assert.That(split.ArrowButton.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> top), Is.True);
        Assert.That(split.PrimaryButton.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> primaryTop), Is.True);
        Assert.That(primaryTop.Value, Is.Not.Null);
        Assert.That(top.Value, Is.EqualTo(primaryTop.Value));
        Assert.That(split.ArrowButton.TryGetEffectiveStyle(LayoutProperties.BorderRightColor,
            out EffectiveStyle<RgbaColor?> right), Is.True);
        Assert.That(split.PrimaryButton.TryGetEffectiveStyle(LayoutProperties.BorderRightColor,
            out EffectiveStyle<RgbaColor?> primaryRight), Is.True);
        Assert.That(primaryRight.Value, Is.Not.Null);
        Assert.That(right.Value, Is.EqualTo(primaryRight.Value));
        Assert.That(split.ArrowButton.TryGetEffectiveStyle(LayoutProperties.BorderBottomColor,
            out EffectiveStyle<RgbaColor?> bottom), Is.True);
        Assert.That(split.PrimaryButton.TryGetEffectiveStyle(LayoutProperties.BorderBottomColor,
            out EffectiveStyle<RgbaColor?> primaryBottom), Is.True);
        Assert.That(primaryBottom.Value, Is.Not.Null);
        Assert.That(bottom.Value, Is.EqualTo(primaryBottom.Value));
    }

    [Test]
    public void GubbDarkSelectedRadioKeepsItsCopperFaceInsideKeyboardFocusRing()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        using var group = new RadioButtonGroup(root);
        var radio = new RadioButton(group);
        root.AddChild(radio);
        group.SelectedButton = radio;
        radio.SetInteractionState(focused: true, focusVisible: true);

        new StyleResolver().Update(root);

        var drawing = (RadioButtonDrawing)radio.CaptureDrawing();
        var context = new RecordingContext();
        drawing.Draw(context, 24, 24);

        RgbColor copper = new(183, 123, 92);
        RgbColor focus = new(255, 234, 216);
        Assert.That(context.Rounded, Does.Contain((new LogicalBounds(2, 2, 16, 16), 8d,
            (RgbaColor?)new RgbaColor(copper.R, copper.G, copper.B, byte.MaxValue), 1d, (RgbColor?)copper)),
            "The selected marker retains its copper face and edge.");
        Assert.That(context.Rounded, Does.Contain((new LogicalBounds(2.5, 2.5, 15, 15), 7.5d,
            (RgbaColor?)null, 1.5d, (RgbColor?)focus)),
            "The pale keyboard ring follows the outside of the copper face.");
    }

    [Test]
    public void GubbDarkChoiceMarkersAndSwitchStayReadableAcrossStates()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var checkBox = new CheckBox { CheckState = CheckBoxCheckState.Unchecked };
        checkBox.ThreeState = true;
        using var group = new RadioButtonGroup(root);
        var radio = new RadioButton(group);
        var toggleSwitch = new CheckBox
        {
            Appearance = CheckBoxAppearance.Switch,
            CheckState = CheckBoxCheckState.Unchecked
        };
        toggleSwitch.ThreeState = true;
        root.AddChild(checkBox);
        root.AddChild(radio);
        root.AddChild(toggleSwitch);

        var resolver = new StyleResolver();
        resolver.Update(root);

        CheckBoxDrawing uncheckedCheck = (CheckBoxDrawing)checkBox.CaptureDrawing();
        checkBox.CheckState = CheckBoxCheckState.Checked;
        resolver.Update(root);
        CheckBoxDrawing checkedCheck = (CheckBoxDrawing)checkBox.CaptureDrawing();
        Assert.That(uncheckedCheck.ChoiceArtwork?.Face, Is.Not.EqualTo(checkedCheck.ChoiceArtwork?.Face));

        var uncheckedRadioDrawing = (RadioButtonDrawing)radio.CaptureDrawing();
        group.SelectedButton = radio;
        resolver.Update(root);
        var checkedRadioDrawing = (RadioButtonDrawing)radio.CaptureDrawing();
        Assert.That(uncheckedRadioDrawing.ChoiceArtwork?.Face, Is.Not.EqualTo(checkedRadioDrawing.ChoiceArtwork?.Face));

        RgbColor checkInk = checkedCheck.ChoiceArtwork!.Value.Mark ??
            new RgbColor(checkedCheck.Foreground.R, checkedCheck.Foreground.G, checkedCheck.Foreground.B);
        Assert.That(checkedCheck.ChoiceArtwork.Value.Face, Is.Not.EqualTo(checkInk));
        RecordingContext checkedCheckContext = AssertVisibleMark(checkedCheck, checkInk,
            "The checked checkbox tick has visible pixels in its authored mark colour.");
        RgbColor radioInk = checkedRadioDrawing.ChoiceArtwork!.Value.Mark ??
            new RgbColor(checkedRadioDrawing.Foreground.R, checkedRadioDrawing.Foreground.G, checkedRadioDrawing.Foreground.B);
        Assert.That(checkedRadioDrawing.ChoiceArtwork.Value.Face, Is.Not.EqualTo(radioInk));
        RecordingContext checkedRadioContext = AssertVisibleMark(checkedRadioDrawing, radioInk,
            "The selected radio dot has visible pixels in its authored mark colour.");
        Assert.That(checkedRadioContext.Rounded.Any(box => box.Radius == Math.Min(box.Bounds.Width, box.Bounds.Height) / 2),
            Is.True, "The selected radio marker still paints as a circle.");

        RgbColor markerFace = checkedCheck.ChoiceArtwork.Value.Face!.Value;
        Assert.That(checkedCheck.ChoiceArtwork.Value.Edge, Is.EqualTo(markerFace),
            "The checked box has no pale bevel along its top and left edges.");
        Assert.That(checkedRadioDrawing.ChoiceArtwork.Value.Edge, Is.EqualTo(checkedRadioDrawing.ChoiceArtwork.Value.Face),
            "The selected radio button has no pale ring around the copper face.");
        Assert.That(checkedCheckContext.Fills.Any(fill => fill.Colour == markerFace &&
            fill.Bounds.Y == 2 && fill.Bounds.X <= 2 && fill.Bounds.Right > 2), Is.False,
            "The 3px checkbox corner leaves its top-left pixel clear.");
        Assert.That(checkedCheckContext.Fills.Any(fill => fill.Colour == markerFace &&
            fill.Bounds.Y == 2 && fill.Bounds.X <= 5 && fill.Bounds.Right > 5), Is.True,
            "The rounded checkbox keeps a flat top edge through x=5.");

        checkBox.CheckState = CheckBoxCheckState.Indeterminate;
        resolver.Update(root);
        CheckBoxDrawing mixedCheck = (CheckBoxDrawing)checkBox.CaptureDrawing();
        RgbColor mixedMark = mixedCheck.ChoiceArtwork!.Value.Mark!.Value;
        RgbColor mixedFace = mixedCheck.ChoiceArtwork.Value.Face!.Value;
        Assert.That(mixedFace, Is.EqualTo(new RgbColor(183, 123, 92)));
        Assert.That(mixedMark, Is.EqualTo(new RgbColor(16, 35, 55)));
        Assert.That(mixedFace, Is.Not.EqualTo(mixedMark));
        var mixedCheckPaint = new RecordingContext();
        mixedCheck.Draw(mixedCheckPaint, 24, 24);
        var mixedMarkFill = mixedCheckPaint.RgbaFills.Single(fill =>
            fill.Colour == new RgbaColor(mixedMark.R, mixedMark.G, mixedMark.B, byte.MaxValue));
        Assert.That(mixedMarkFill.Bounds, Is.EqualTo(new LogicalBounds(6, 6, 8, 8)),
            "The mixed checkbox mark is a centred 8px square on its copper face.");

        static (RgbaColor Track, RgbaColor Thumb) SwitchColours(CheckBox checkBox)
        {
            var context = new RecordingContext();
            ((CheckBoxDrawing)checkBox.CaptureDrawing()).Draw(context, 40, 20);
            RgbaColor[] backgrounds = context.Rounded.Where(box => box.Background.HasValue)
                .Select(box => box.Background!.Value).Take(2).ToArray();
            Assert.That(backgrounds, Has.Length.EqualTo(2));
            return (backgrounds[0], backgrounds[1]);
        }

        (RgbaColor uncheckedTrack, RgbaColor uncheckedThumb) = SwitchColours(toggleSwitch);
        toggleSwitch.CheckState = CheckBoxCheckState.Checked;
        resolver.Update(root);
        (RgbaColor checkedTrack, RgbaColor checkedThumb) = SwitchColours(toggleSwitch);
        Assert.That(checkedTrack, Is.EqualTo(new RgbaColor(140, 80, 56, 255)));
        Assert.That(checkedThumb, Is.EqualTo(new RgbaColor(242, 208, 182, 255)));
        toggleSwitch.CheckState = CheckBoxCheckState.Indeterminate;
        resolver.Update(root);
        (RgbaColor mixedTrack, RgbaColor mixedThumb) = SwitchColours(toggleSwitch);
        Assert.That(mixedTrack, Is.EqualTo(new RgbaColor(140, 80, 56, 255)),
            "The mixed switch keeps its copper track while the checkbox uses the lighter checked copper face.");
        Assert.That(uncheckedTrack, Is.Not.EqualTo(uncheckedThumb));
        Assert.That(checkedTrack, Is.Not.EqualTo(checkedThumb));
        Assert.That(mixedTrack, Is.Not.EqualTo(mixedThumb),
            "The indeterminate switch uses its face for the track while keeping a distinct thumb.");

        toggleSwitch.SetInteractionState(hovered: true);
        resolver.Update(root);
        (RgbaColor hoveredMixedTrack, RgbaColor hoveredMixedThumb) = SwitchColours(toggleSwitch);
        Assert.That(hoveredMixedTrack, Is.Not.EqualTo(hoveredMixedThumb));

        static bool HasInk(DecodedRasterImage image, RgbColor colour)
        {
            ReadOnlySpan<byte> pixels = image.RgbaPixels;
            for (int index = 0; index < pixels.Length; index += 4)
            {
                if (pixels[index] == colour.R && pixels[index + 1] == colour.G && pixels[index + 2] == colour.B &&
                    pixels[index + 3] > 0)
                    return true;
            }

            return false;
        }

        static RecordingContext AssertVisibleMark(ControlDrawing drawing, RgbColor colour, string message)
        {
            var context = new RecordingContext { SupportsRasterImages = true };
            drawing.Draw(context, 24, 24);
            Assert.That(context.Images, Has.Count.EqualTo(1));
            Assert.That(context.Images[0].Bounds.Width, Is.GreaterThan(0));
            Assert.That(HasInk(context.Images[0].Source, colour), Is.True, message);
            return context;
        }
    }

    [Test]
    public void GubbDarkUsesBlueBlackShellAndNestedSurfaceLayers()
    {
        using var root = new UiRoot();
        root.AddClass("gubb-surface");
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);

        var innerSurface = new UiElement();
        innerSurface.AddClass("gubb-surface");
        var select = new DropDownList([new DropDownOption("Gubb Dark", "dark")]);

        var activeFrame = new UiElement();
        activeFrame.AddClass("gubb-frame");
        var inactiveFrame = new UiElement();
        inactiveFrame.AddClass("gubb-frame");
        inactiveFrame.AddClass("gubb-frame-inactive");
        var toolbar = new ToolBar();
        var statusBar = new StatusBar([new StatusBarPanel("Ready", 72), new StatusBarPanel("3 views")]);

        var focusedMenuHeader = new Button("File");
        focusedMenuHeader.AddClass("gubb-menu-bar-header");
        focusedMenuHeader.SetInteractionState(focused: true, focusVisible: true);
        var openMenuHeader = new Button("Help");
        openMenuHeader.AddClass("gubb-menu-bar-header");
        openMenuHeader.AddClass("gubb-menu-bar-header-open");

        root.AddChild(innerSurface);
        root.AddChild(select);
        root.AddChild(activeFrame);
        root.AddChild(inactiveFrame);
        root.AddChild(toolbar);
        root.AddChild(statusBar);
        root.AddChild(focusedMenuHeader);
        root.AddChild(openMenuHeader);

        var resolver = new StyleResolver();
        resolver.Update(root);

        Assert.That(root.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> outerBackground), Is.True);
        Assert.That(outerBackground.Value, Is.EqualTo(new RgbaColor(17, 30, 43, 255)));
        Assert.That(activeFrame.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> activeFrameBackground), Is.True);
        Assert.That(activeFrameBackground.Value, Is.EqualTo(outerBackground.Value));
        Assert.That(inactiveFrame.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> inactiveFrameBackground), Is.True);
        Assert.That(inactiveFrameBackground.Value, Is.Not.EqualTo(outerBackground.Value));
        Assert.That(innerSurface.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> innerBackground), Is.True);
        Assert.That(innerBackground.Value, Is.EqualTo(new RgbaColor(24, 42, 57, 255)));
        Assert.That(innerSurface.TryGetEffectiveStyle(StyleProperties.BackgroundImage,
            out EffectiveStyle<CssGradient?> innerGradient), Is.True);
        Assert.That(innerGradient.Value, Is.Not.Null);
        Assert.That(innerSurface.TryGetEffectiveStyle(StyleProperties.BoxShadow,
            out EffectiveStyle<BoxShadowList?> innerShadow), Is.True);
        Assert.That(innerShadow.Value, Is.Null);
        Assert.That(toolbar.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> toolbarBackground), Is.True);
        Assert.That(toolbarBackground.Value, Is.EqualTo(new RgbaColor(21, 38, 54, 255)));
        Assert.That(statusBar.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> statusBackground), Is.True);
        Assert.That(statusBackground.Value, Is.EqualTo(new RgbaColor(17, 30, 43, 255)));
        Label[] statusPanels = UiNode.EnumerateAllElements(statusBar).OfType<Label>().ToArray();
        Assert.That(statusPanels, Has.Length.EqualTo(2));
        Assert.That(statusPanels[0].TryGetEffectiveStyle(StyleProperties.BoxShadow,
            out EffectiveStyle<BoxShadowList?> firstPanelSeparator), Is.True);
        Assert.That(firstPanelSeparator.Value, Is.Not.Null);
        BoxShadow separator = firstPanelSeparator.Value!.Single();
        Assert.That(separator.Inset, Is.True);
        Assert.That(separator.OffsetX, Is.EqualTo(-1));
        Assert.That(statusPanels[1].TryGetEffectiveStyle(StyleProperties.BoxShadow,
            out EffectiveStyle<BoxShadowList?> lastPanelSeparator), Is.True);
        Assert.That(lastPanelSeparator.Value, Is.Null);

        Assert.That(focusedMenuHeader.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> focusedMenuBackground), Is.True);
        Assert.That(openMenuHeader.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> openMenuBackground), Is.True);
        Assert.That(focusedMenuBackground.Value, Is.Not.EqualTo(openMenuBackground.Value));

        Assert.That(select.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> selectBackground), Is.True);
        Assert.That(selectBackground.Value, Is.EqualTo(new RgbaColor(18, 28, 38, 255)));
        Assert.That(select.TryGetEffectiveStyle(StyleProperties.LetterSpacing,
            out EffectiveStyle<double?> selectLetterSpacing), Is.True);
        Assert.That(selectLetterSpacing.Value, Is.EqualTo(-0.25));

        BoxShadow InsetRim()
        {
            Assert.That(select.TryGetEffectiveStyle(StyleProperties.BoxShadow,
                out EffectiveStyle<BoxShadowList?> shadow), Is.True);
            Assert.That(shadow.Value, Is.Not.Null);
            Assert.That(shadow.Value!.Any(layer => layer.Inset && layer.Blur > 0), Is.True,
                "The field should still look recessed inside the rim.");

            return shadow.Value!.Single(layer => layer is
                { Inset: true, OffsetX: 0, OffsetY: 0, Blur: 0, Spread: 1 });
        }

        Assert.That(InsetRim().Colour, Is.EqualTo(new RgbaColor(83, 107, 125, 255)));

        select.SetInteractionState(hovered: true);
        resolver.Update(root);
        Assert.That(InsetRim().Colour, Is.EqualTo(new RgbaColor(120, 149, 167, 255)));

        select.SetInteractionState(active: true);
        resolver.Update(root);
        Assert.That(InsetRim().Colour, Is.EqualTo(new RgbaColor(212, 155, 120, 255)));

        select.SetInteractionState(active: false, focused: true, focusVisible: true);
        resolver.Update(root);
        Assert.That(InsetRim().Colour, Is.EqualTo(new RgbaColor(240, 198, 170, 255)));

        select.IsEnabled = false;
        resolver.Update(root);
        Assert.That(InsetRim().Colour, Is.EqualTo(new RgbaColor(64, 86, 103, 255)));
    }

    [Test]
    public void GubbDarkFileBrowserUsesHostSurfaceAndDistinctEntryWellStates()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var browser = new UiElement();
        browser.AddClass("gubb-file-browser");
        var entries = new ListBox();
        var item = new ListItem("A folder");
        entries.AddItem(item);
        var entriesBand = new FileBrowserEntriesBand(entries);
        browser.AddChild(entriesBand);
        root.AddChild(browser);
        Button row = entries.Row(item)!;

        var resolver = new StyleResolver();
        resolver.Update(root);

        Assert.That(browser.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> browserBackground), Is.True);
        Assert.That(browserBackground.Value, Is.EqualTo(new RgbaColor(0, 0, 0, 0)));
        Assert.That(browser.TryGetEffectiveStyle(StyleProperties.BoxShadow,
            out EffectiveStyle<BoxShadowList?> browserShadow), Is.True);
        Assert.That(browserShadow.Value, Is.Null);
        Assert.That(entriesBand.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> wellBackground), Is.True);
        Assert.That(row.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> idleBackground), Is.True);
        Assert.That(idleBackground.Value!.Value.A, Is.Zero,
            "An idle row leaves the recessed well visible behind it.");
        Assert.That(idleBackground.Value, Is.Not.EqualTo(wellBackground.Value));

        row.SetInteractionState(hovered: true);
        resolver.Update(root);
        Assert.That(row.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> hoverBackground), Is.True);
        Assert.That(hoverBackground.Value, Is.Not.EqualTo(idleBackground.Value),
            "Hover paints a clear row face over the well.");

        entries.SelectedItem = item;
        row.SetInteractionState(hovered: false, focused: true, focusVisible: true);
        resolver.Update(root);
        Assert.That(row.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> selectedBackground), Is.True);
        Assert.That(selectedBackground.Value, Is.Not.EqualTo(idleBackground.Value));
        Assert.That(row.TryGetEffectiveStyle(StyleProperties.Outline,
            out EffectiveStyle<OutlineStyle?> focusOutline), Is.True);
        Assert.That(focusOutline.Value, Is.Not.Null,
            "Keyboard focus remains visible independently of the selected face.");
        Assert.That(row.TryGetEffectiveStyle(StyleProperties.BoxShadow,
            out EffectiveStyle<BoxShadowList?> selectedRowShadow), Is.True);
        Assert.That(selectedRowShadow.Value, Is.EqualTo(new BoxShadowList(
            new BoxShadow(0, 0, 0, 1, new RgbaColor(183, 123, 92, 255), inset: true))),
            "A selected row has one continuous 1px copper outline.");

        row.IsEnabled = false;
        resolver.Update(root);
        Assert.That(row.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> disabledBackground), Is.True);
        Assert.That(disabledBackground.Value, Is.EqualTo(idleBackground.Value),
            "A disabled row returns to the well instead of painting a competing card.");
        Assert.That(row.TryGetEffectiveStyle(StyleProperties.BoxShadow,
            out EffectiveStyle<BoxShadowList?> disabledRowShadow), Is.True);
        Assert.That(disabledRowShadow.Value, Is.Null,
            "A disabled selected row loses its copper inset outline.");
    }

    [Test]
    public void GubbDarkDataGridCellsUseFlatSeparatorsAndKeepStateCues()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var idleCell = new TextBox { Text = "Window", IsReadOnly = true };
        idleCell.AddClass("datagrid-cell");
        var selectedCell = new TextBox { Text = "Ready" };
        selectedCell.AddClass("datagrid-cell");
        selectedCell.AddClass("datagrid-cell-selected");
        var draftCell = new TextBox { Text = "Draft" };
        draftCell.AddClass("datagrid-cell");
        draftCell.AddClass("datagrid-cell-selected");
        draftCell.AddClass("datagrid-cell-draft");
        root.AddChild(idleCell);
        root.AddChild(selectedCell);
        root.AddChild(draftCell);

        var resolver = new StyleResolver();
        resolver.Update(root);

        Assert.That(idleCell.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> idleBackground), Is.True);
        Assert.That(idleBackground.Value, Is.EqualTo(new RgbaColor(27, 43, 57, 255)));
        Assert.That(idleCell.TryGetEffectiveStyle(StyleProperties.BoxShadow,
            out EffectiveStyle<BoxShadowList?> idleShadow), Is.True);
        Assert.That(idleShadow.Value, Is.Null);
        Assert.That(idleCell.TryGetEffectiveStyle(StyleProperties.BorderRadius,
            out EffectiveStyle<double> idleRadius), Is.True);
        Assert.That(idleRadius.Value, Is.Zero);
        Assert.That(idleCell.TryGetEffectiveStyle(LayoutProperties.BorderLeftColor,
            out EffectiveStyle<RgbaColor?> idleLeftEdge), Is.True);
        Assert.That(idleCell.TryGetEffectiveStyle(LayoutProperties.BorderRightColor,
            out EffectiveStyle<RgbaColor?> idleRightEdge), Is.True);
        Assert.That(idleLeftEdge.Value, Is.EqualTo(idleBackground.Value));
        Assert.That(idleRightEdge.Value, Is.Not.EqualTo(idleBackground.Value),
            "Only the right and bottom edges separate adjoining idle cells.");

        selectedCell.SetInteractionState(focused: true, focusVisible: true);
        resolver.Update(root);
        Assert.That(selectedCell.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> selectedBackground), Is.True);
        Assert.That(selectedBackground.Value, Is.EqualTo(new RgbaColor(43, 69, 88, 255)));
        Assert.That(selectedCell.TryGetEffectiveStyle(StyleProperties.Outline,
            out EffectiveStyle<OutlineStyle?> selectedFocus), Is.True);
        Assert.That(selectedFocus.Value, Is.Not.Null);
        Assert.That(selectedCell.TryGetEffectiveStyle(StyleProperties.BoxShadow,
            out EffectiveStyle<BoxShadowList?> selectedShadow), Is.True);
        Assert.That(selectedShadow.Value, Is.EqualTo(new BoxShadowList(
            new BoxShadow(0, 0, 0, 1, new RgbaColor(183, 123, 92, 255), inset: true))),
            "Keyboard focus keeps the selected cell's continuous copper outline.");

        Assert.That(draftCell.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> draftBackground), Is.True);
        Assert.That(draftBackground.Value, Is.EqualTo(new RgbaColor(90, 64, 44, 255)));
        draftCell.SetInteractionState(focused: true, focusVisible: true);
        resolver.Update(root);
        Assert.That(draftCell.TryGetEffectiveStyle(StyleProperties.BoxShadow,
            out EffectiveStyle<BoxShadowList?> draftShadow), Is.True);
        Assert.That(draftShadow.Value, Is.EqualTo(new BoxShadowList(
            new BoxShadow(0, 0, 0, 1, new RgbaColor(207, 152, 120, 255), inset: true))),
            "Keyboard focus keeps the draft cell's distinct continuous copper outline.");

        idleCell.IsEnabled = false;
        resolver.Update(root);
        Assert.That(idleCell.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> disabledBackground), Is.True);
        Assert.That(disabledBackground.Value, Is.EqualTo(new RgbaColor(25, 39, 51, 255)));
        Assert.That(idleCell.TryGetEffectiveStyle(StyleProperties.BoxShadow,
            out EffectiveStyle<BoxShadowList?> disabledShadow), Is.True);
        Assert.That(disabledShadow.Value, Is.Null);
        Assert.That(idleCell.TryGetEffectiveStyle(LayoutProperties.BorderLeftColor,
            out EffectiveStyle<RgbaColor?> disabledLeftEdge), Is.True);
        Assert.That(idleCell.TryGetEffectiveStyle(LayoutProperties.BorderRightColor,
            out EffectiveStyle<RgbaColor?> disabledRightEdge), Is.True);
        Assert.That(disabledLeftEdge.Value, Is.EqualTo(disabledBackground.Value));
        Assert.That(disabledRightEdge.Value, Is.Not.EqualTo(disabledBackground.Value));

        using var gridRoot = new UiRoot();
        gridRoot.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var grid = new DataGrid([
            new DataGridColumn("Name", 120),
            DataGridColumn.CheckBox("Enabled", 80),
            DataGridColumn.FixedChoice("State", 120, ["New", "Ready"])
        ], []);
        Assert.That(grid.TrySetKeyedRows([new DataGridKeyedRow("row", ["Ada", "true", "Ready"])]), Is.True);
        gridRoot.AddChild(grid);
        using var coordinator = new ControlCoordinator(gridRoot, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 400, 120));

        Assert.That(grid.TryGetTestingCell(0, 1, out Control? checkboxCell, out _), Is.True);
        Assert.That(checkboxCell!.HasClass("datagrid-cell"), Is.True);
        Assert.That(checkboxCell.HasClass("gubb-choice"), Is.True);
        Assert.That(checkboxCell.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> checkboxBackground), Is.True);
        Assert.That(checkboxBackground.Value, Is.EqualTo(new RgbaColor(27, 43, 57, 255)));
        CheckBoxDrawing gridCheck = (CheckBoxDrawing)checkboxCell.CaptureDrawing();
        Assert.That(gridCheck.ChoiceArtwork?.Face, Is.Not.Null);
        Assert.That(gridCheck.ChoiceArtwork?.Mark, Is.Not.Null);
        Assert.That(gridCheck.ChoiceArtwork?.Face, Is.Not.EqualTo(gridCheck.ChoiceArtwork?.Mark),
            "The flattened cell face keeps a distinct checkbox mark colour.");
    }

    [Test]
    public void GubbDarkDefaultActionFillAndKeyboardFocusRemainDistinct()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        var button = new Button("Run");
        var field = new TextBox { Text = "Search" };
        var readOnlyField = new TextBox { Text = "Locked", IsReadOnly = true };
        root.AddChild(button);
        root.AddChild(field);
        root.AddChild(readOnlyField);
        var resolver = new StyleResolver();

        button.SetFrameworkDefaultActionCue(true);
        field.SetInteractionState(focused: true, focusVisible: true);
        resolver.Update(root);
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> cueBackground), Is.True);
        Assert.That(cueBackground.Value, Is.EqualTo(new RgbaColor(121, 74, 53, 255)));
        Assert.That(button.TryGetEffectiveStyle(LayoutProperties.BorderTopColor,
            out EffectiveStyle<RgbaColor?> cueBorder), Is.True);
        Assert.That(cueBorder.Value, Is.EqualTo(new RgbaColor(243, 188, 133, 255)));
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.Outline,
            out EffectiveStyle<OutlineStyle?> cueOutline), Is.True);
        Assert.That(cueOutline.Value, Is.Null);
        Assert.That(field.TryGetEffectiveStyle(StyleProperties.Outline,
            out EffectiveStyle<OutlineStyle?> fieldFocusOutline), Is.True);
        Assert.That(fieldFocusOutline.Value, Is.EqualTo(new OutlineStyle(1, new RgbaColor(240, 198, 170, 255))));
        Assert.That(readOnlyField.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> readOnlyBackground), Is.True);
        Assert.That(readOnlyBackground.Value, Is.EqualTo(new RgbaColor(24, 37, 48, 255)));

        button.SetFrameworkDefaultActionCue(false);
        field.SetInteractionState(focused: false);
        button.SetInteractionState(focused: true, focusVisible: true);
        resolver.Update(root);
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.Outline,
            out EffectiveStyle<OutlineStyle?> focusOutline), Is.True);
        Assert.That(focusOutline.Value, Is.EqualTo(new OutlineStyle(1, new RgbaColor(233, 185, 158, 255))));
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.OutlineOffset,
            out EffectiveStyle<double> focusOutlineOffset), Is.True);
        Assert.That(focusOutlineOffset.Value, Is.EqualTo(-2));
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.BoxShadow,
            out EffectiveStyle<BoxShadowList?> focusShadow), Is.True);
        Assert.That(focusShadow.Value, Is.Not.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void LegacyTabThemesKeepTheirDeliberateInactiveCloseDivider(bool windows7)
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue]);
        var tabs = new TabView([("Selected", new UiElement()), ("Other", new UiElement())])
        {
            ShowCloseButtons = true
        };
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        root.AddChild(tabs);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline,
            measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 320, 180);
        coordinator.Update(viewport);
        Button inactive = tabs.TestingHeader(1);
        Button close = tabs.TestingCloseButton(1);
        Assert.That(coordinator.TryGetDisplayPlacement(inactive, out LogicalBounds headerBounds, out _), Is.True);
        Assert.That(coordinator.TryGetDisplayPlacement(close, out LogicalBounds closeBounds, out _), Is.True);

        using (ControlFrame frame = coordinator.Capture())
        {
            CapturedBoxDecoration header = frame.DrawOrder.Single(control =>
                control.Bounds == headerBounds && control.Decoration is not null).Decoration!;
            CapturedBoxDecoration closeButton = frame.DrawOrder.Single(control =>
                control.Bounds == closeBounds && control.Decoration is not null).Decoration!;
            Assert.That(header.Right.Width, Is.GreaterThan(0));
            Assert.That(closeButton.Left.Width, Is.GreaterThan(0));
            Assert.That(header.Right.Colour, Is.Not.EqualTo(closeButton.Left.Colour),
                "The existing legacy theme uses different inward edge colours for its divider.");
        }

        coordinator.PointerMoved(headerBounds.X + headerBounds.Width / 2,
            headerBounds.Y + headerBounds.Height / 2);
        coordinator.Update(viewport);
        AssertLegacyTitleAndCloseFaces("title hover");
        Assert.That(coordinator.PointerPressed(headerBounds.X + headerBounds.Width / 2,
            headerBounds.Y + headerBounds.Height / 2), Is.True);
        coordinator.Update(viewport);
        AssertLegacyTitleAndCloseFaces("title press");
        coordinator.PointerReleased(headerBounds.X + headerBounds.Width / 2,
            headerBounds.Y + headerBounds.Height / 2);
        tabs.SelectedIndex = 0;
        coordinator.Update(viewport);

        coordinator.PointerMoved(closeBounds.X + closeBounds.Width / 2,
            closeBounds.Y + closeBounds.Height / 2);
        coordinator.Update(viewport);
        Assert.That(inactive.HasClass("tab-close-hover"), Is.True);
        using (ControlFrame reverseHover = coordinator.Capture())
        {
            CapturedBoxDecoration titleDecoration = reverseHover.DrawOrder.Single(control =>
                control.Bounds == headerBounds && control.Decoration is not null).Decoration!;
            CapturedBoxDecoration closeDecoration = reverseHover.DrawOrder.Single(control =>
                control.Bounds == closeBounds && control.Decoration is not null).Decoration!;
            Assert.That(titleDecoration.BackgroundImage, Is.Not.Null);
            Assert.That(closeDecoration.Background, Is.EqualTo(windows7
                ? new RgbaColor(232, 17, 35, 255)
                : new RgbaColor(200, 66, 58, 255)));
            Assert.That(closeDecoration.Top, Is.EqualTo(titleDecoration.Top));
            Assert.That(closeDecoration.Bottom, Is.EqualTo(titleDecoration.Bottom));
            Assert.That(titleDecoration.Left.Width, Is.GreaterThan(0));
            Assert.That(closeDecoration.Right.Width, Is.GreaterThan(0));
        }
        Assert.That(coordinator.PointerPressed(closeBounds.X + closeBounds.Width / 2,
            closeBounds.Y + closeBounds.Height / 2), Is.True);
        coordinator.Update(viewport);
        using (ControlFrame closePress = coordinator.Capture())
        {
            CapturedBoxDecoration closeDecoration = closePress.DrawOrder.Single(control =>
                control.Bounds == closeBounds && control.Decoration is not null).Decoration!;
            Assert.That(closeDecoration.Background, Is.EqualTo(windows7
                ? new RgbaColor(197, 15, 31, 255)
                : new RgbaColor(146, 90, 94, 255)));
        }
        close.IsEnabled = false;
        coordinator.PointerMoved(headerBounds.X + headerBounds.Width / 2,
            headerBounds.Y + headerBounds.Height / 2);
        coordinator.Update(viewport);
        AssertDisabledCloseFace("title hover");
        Assert.That(coordinator.PointerPressed(headerBounds.X + headerBounds.Width / 2,
            headerBounds.Y + headerBounds.Height / 2), Is.True);
        coordinator.Update(viewport);
        AssertDisabledCloseFace("title press");
        coordinator.PointerReleased(viewport.Right + 20, viewport.Bottom + 20);
        close.IsEnabled = true;
        coordinator.Update(viewport);
        coordinator.PointerReleased(viewport.Right + 20, viewport.Bottom + 20);
        coordinator.Update(viewport);
        Assert.That(tabs.SelectedIndex, Is.Zero);
        Assert.That(tabs.PageCount, Is.EqualTo(2));

        void AssertLegacyTitleAndCloseFaces(string state)
        {
            using ControlFrame captured = coordinator.Capture();
            CapturedBoxDecoration title = captured.DrawOrder.Single(control =>
                control.Bounds == headerBounds && control.Decoration is not null).Decoration!;
            CapturedBoxDecoration closeFace = captured.DrawOrder.Single(control =>
                control.Bounds == closeBounds && control.Decoration is not null).Decoration!;
            Assert.That(closeFace.BackgroundImage, Is.EqualTo(title.BackgroundImage),
                $"The Windows gradient continues through × during {state}.");
            Assert.That(closeFace.Background, Is.EqualTo(title.Background),
                $"The title and × base colours agree during {state}.");
            Assert.That(closeFace.Top, Is.EqualTo(title.Top),
                $"The top rim remains joined during {state}.");
            Assert.That(closeFace.Bottom, Is.EqualTo(title.Bottom),
                $"The bottom rim remains joined during {state}.");
            Assert.That(title.Left.Width, Is.GreaterThan(0),
                $"The title keeps its outside left edge during {state}.");
            Assert.That(closeFace.Right.Width, Is.GreaterThan(0),
                $"The close keeps its outside right edge during {state}.");
        }

        void AssertDisabledCloseFace(string state)
        {
            using ControlFrame frame = coordinator.Capture();
            CapturedBoxDecoration closeFace = frame.DrawOrder.Single(control =>
                control.Bounds == closeBounds && control.Decoration is not null).Decoration!;
            Assert.That(closeFace.Background, Is.EqualTo(windows7
                ? new RgbaColor(240, 240, 240, 255)
                : new RgbaColor(236, 233, 216, 255)),
                $"The disabled × keeps its theme face beside a {state} title.");
            Assert.That(closeFace.Top.Colour, Is.EqualTo(windows7
                ? new RgbaColor(208, 208, 208, 255)
                : new RgbaColor(172, 168, 153, 255)),
                $"The disabled × keeps its theme edge beside a {state} title.");
        }
    }

    [Test]
    [TestCase(false, false, false)]
    [TestCase(false, true, false)]
    [TestCase(true, false, false)]
    [TestCase(true, true, false)]
    [TestCase(false, false, true)]
    [TestCase(false, true, true)]
    [TestCase(true, false, true)]
    [TestCase(true, true, true)]
    public void OrdinaryButtonCompiledFaceWorksForCopiedThemeAndLegacyPlacement(bool windows7, bool copyTheme, bool legacyPlacement)
    {
        StyleSheet theme = windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue;
        var root = new UiRoot();
        root.SetThemeStyleSheets([copyTheme ? new StyleSheet(theme.Rules, theme.ThemeAppearance) : theme]);
        var button = new Button("Run");
        button.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        button.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        button.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        root.AddChild(button);
        var viewport = new LogicalBounds(0, 0, 120, 40);
        using var coordinator = legacyPlacement
            ? new ControlCoordinator([new ControlPlacement(button, new LogicalBounds(10, 6, 100, 28))], null,
                static () => { }, root)
            : new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(viewport);

        Assert.That(button.TryGetEffectiveStyle(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> skin), Is.True);
        Assert.That(skin.Value, Is.True);
        Assert.That(button.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssGradient?> stock), Is.True);
        Assert.That(stock.Value, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds originalBounds, out _), Is.True);

        var customColour = new RgbColor(192, 24, 48);
        var customImage = new CssGradient([new(0, new RgbaColor(customColour.R, customColour.G, customColour.B, 255)), new(1, new RgbaColor(customColour.R, customColour.G, customColour.B, 255))]);
        root.SetStyleSheets([new StyleSheet([new StyleRule("button.gubb-button-face",
            new StyleDeclaration<CssGradient?>(StyleProperties.BackgroundImage,
                StyleValue<CssGradient?>.From(customImage)))])]);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds customBounds, out _), Is.True);
        Assert.That(customBounds, Is.EqualTo(originalBounds));
        using (ControlFrame frame = coordinator.Capture())
        {
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            Assert.That(context.Fills.Any(fill => fill.Colour == customColour), Is.True);
        }

        var appFill = new RgbaColor(29, 79, 145, 255);
        root.SetStyleSheets([new StyleSheet([new StyleRule("button.gubb-button-face",
            new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(appFill)))])]);
        coordinator.Update(viewport);
        using (ControlFrame frame = coordinator.Capture())
        {
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            Assert.That(context.RgbaFills.Any(fill => fill.Colour == appFill &&
                fill.Bounds == new LogicalBounds(0, 4, 100, 20)), Is.True,
                "The authored colour fills the rounded button's interior.");
            Assert.That(context.Fills.Any(fill => fill.Colour == (windows7 ? new RgbColor(213, 219, 225) : new RgbColor(214, 226, 243))), Is.False,
                "An authored background colour retains its previous precedence over supplied theme art.");
        }

        root.SetStyleSheets([new StyleSheet([new StyleRule("button.gubb-button-face",
            new StyleDeclaration<CssGradient?>(StyleProperties.BackgroundImage,
                StyleValue<CssGradient?>.From(null)))])]);
        coordinator.Update(viewport);
        using (ControlFrame frame = coordinator.Capture())
        {
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            RgbColor oldBevel = windows7 ? new(213, 219, 225) : new(214, 226, 243);
            Assert.That(context.Fills.Any(fill => fill.Colour == oldBevel), Is.False);
        }
        Assert.That(coordinator.TryGetDisplayPlacement(button, out LogicalBounds flatBounds, out _), Is.True);
        Assert.That(flatBounds, Is.EqualTo(originalBounds));

        root.SetStyleSheets([new StyleSheet([
            new StyleRule("button.gubb-button-face",
                new StyleDeclaration<CssGradient?>(StyleProperties.BackgroundImage,
                    StyleValue<CssGradient?>.From(customImage))),
            new StyleRule("button.gubb-button-face",
                new StyleDeclaration<ControlAppearance>(StyleProperties.Appearance,
                    StyleValue<ControlAppearance>.From(ControlAppearance.None)))
        ])]);
        coordinator.Update(viewport);
        using (ControlFrame frame = coordinator.Capture())
        {
            var context = new RecordingContext();
            frame.Draw(context, viewport);
            Assert.That(context.Fills.Any(fill => fill.Colour == customColour), Is.True);
        }

        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        root.SetStyleSheets([]);
        coordinator.Update(viewport);
        bool compiledFaceAfterReset = button.TryGetEffectiveStyle(StyleProperties.CompiledButtonFace, out skin) && skin.Value;
        Assert.That(compiledFaceAfterReset, Is.False);
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void ToggleButtonCompiledFaceUsesPrivateRoleWithoutChangingAuthoredClasses(bool windows7, bool copyTheme)
    {
        StyleSheet theme = windows7 ? SuppliedThemes.Windows7 : SuppliedThemes.WindowsXpBlue;
        var root = new UiRoot();
        root.SetThemeStyleSheets([copyTheme ? new StyleSheet(theme.Rules, theme.ThemeAppearance) : theme]);
        var toggle = new ToggleButton("Mode");
        toggle.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        toggle.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        toggle.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(28));
        Assert.That(toggle.Classes, Is.Empty);
        root.AddChild(toggle);

        LogicalBounds viewport = new(0, 0, 120, 40);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        coordinator.Update(viewport);

        Assert.That(toggle.Classes, Is.Empty, "The compiled face role must not be exposed as an authored class.");
        Assert.That(toggle.TryGetEffectiveStyle(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> skin), Is.True);
        Assert.That(skin.Value, Is.True);
        Assert.That(toggle.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out EffectiveStyle<CssGradient?> image), Is.True);
        Assert.That(image.Value, Is.Not.Null);
        Assert.That(coordinator.TryGetDisplayPlacement(toggle, out LogicalBounds bounds, out _), Is.True);

        var customColour = new RgbColor(192, 24, 48);
        var customImage = new CssGradient([new(0, new RgbaColor(customColour.R, customColour.G, customColour.B, 255)), new(1, new RgbaColor(customColour.R, customColour.G, customColour.B, 255))]);
        root.SetStyleSheets([new StyleSheet([new StyleRule("button.gubb-button-face",
            new StyleDeclaration<CssGradient?>(StyleProperties.BackgroundImage,
                StyleValue<CssGradient?>.From(customImage)))])]);
        coordinator.Update(viewport);
        Assert.That(coordinator.TryGetDisplayPlacement(toggle, out LogicalBounds customBounds, out _), Is.True);
        Assert.That(customBounds, Is.EqualTo(bounds));

        using ControlFrame frame = coordinator.Capture();
        var context = new RecordingContext();
        frame.Draw(context, viewport);
        Assert.That(context.Fills.Any(fill => fill.Colour == customColour), Is.True);
    }

    [Test]
    public void ToggleAndLinkAuthoredMarkerAndFocusRolesResetWithoutChangingCapturedDrawings()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var toggle = new ToggleButton("Mode") { IsChecked = true };
        var link = new LinkLabel("Open");
        toggle.AddClass("owner-paint-toggle");
        link.AddClass("owner-paint-link");
        foreach (Control control in new Control[] { toggle, link })
        {
            control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
            control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            root.AddChild(control);
        }

        LogicalBounds viewport = new(0, 0, 100, 60);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline,
            measureText: MeasureText);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        using ControlFrame stockToggleFrame = Capture(toggle);
        ToggleButtonDrawing stockToggle = Drawing<ToggleButtonDrawing>(stockToggleFrame, toggle);
        Assert.That(stockToggle.CheckedMarkHeight, Is.Zero);
        Assert.That(stockToggle.PressedStripThickness, Is.Zero);
        Assert.That(stockToggle.FocusInset, Is.Zero);
        Assert.That(stockToggle.FocusEdge, Is.Zero);
        var stockToggleContext = new RecordingContext();
        stockToggle.Draw(stockToggleContext, 80, 24);
        Assert.That(stockToggleContext.Operations.Any(operation => operation.Kind == "Text"), Is.True,
            "The checked stock toggle keeps its caption.");
        Assert.That(stockToggleContext.Fills.Any(fill => fill.Bounds != new LogicalBounds(0, 0, 80, 24)), Is.False,
            "The checked stock toggle has no marker bars or focus rectangle by default.");
        using ControlFrame stockLinkFrame = Capture(link);
        LinkLabelDrawing stockLink = Drawing<LinkLabelDrawing>(stockLinkFrame, link);

        RgbColor darkMark = new(19, 23, 29);
        RgbColor lightMark = new(211, 197, 23);
        RgbColor toggleFocus = new(71, 130, 210);
        RgbaColor linkInk = new(142, 53, 91, 255);
        RgbColor linkFocus = new(38, 149, 121);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".owner-paint-toggle",
                new StyleDeclaration<RgbColor>(StyleProperties.ToggleCheckedDarkMarkInk, StyleValue<RgbColor>.From(darkMark)),
                new StyleDeclaration<RgbColor>(StyleProperties.ToggleCheckedLightMarkInk, StyleValue<RgbColor>.From(lightMark)),
                new StyleDeclaration<double>(StyleProperties.ToggleCheckedMarkHeight, StyleValue<double>.From(3)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ControlFocusMarkColor, StyleValue<RgbColor?>.From(toggleFocus)),
                new StyleDeclaration<double>(StyleProperties.ToggleFocusInset, StyleValue<double>.From(4)),
                new StyleDeclaration<double>(StyleProperties.ToggleFocusEdge, StyleValue<double>.From(2))),
            new StyleRule(".owner-paint-link",
                new StyleDeclaration<RgbaColor>(StyleProperties.Color, StyleValue<RgbaColor>.From(linkInk)),
                new StyleDeclaration<RgbColor?>(StyleProperties.ControlFocusMarkColor, StyleValue<RgbColor?>.From(linkFocus)),
                new StyleDeclaration<double>(StyleProperties.LinkLabelIdleUnderlineThickness, StyleValue<double>.From(3)),
                new StyleDeclaration<double>(StyleProperties.LinkFocusInset, StyleValue<double>.From(5)),
                new StyleDeclaration<double>(StyleProperties.LinkFocusEdge, StyleValue<double>.From(2)))
        ])]);

        using ControlFrame authoredToggleFrame = Capture(toggle);
        ToggleButtonDrawing authoredToggle = Drawing<ToggleButtonDrawing>(authoredToggleFrame, toggle);
        Assert.That(authoredToggle.IsChecked, Is.True);
        Assert.That(authoredToggle.HasFocus, Is.True);
        Assert.That(authoredToggle.CheckedDarkMarkInk, Is.EqualTo(darkMark));
        Assert.That(authoredToggle.CheckedLightMarkInk, Is.EqualTo(lightMark));
        Assert.That(authoredToggle.CheckedMarkHeight, Is.EqualTo(3));
        Assert.That(authoredToggle.FocusMarkColor, Is.EqualTo(new RgbaColor(toggleFocus.R, toggleFocus.G, toggleFocus.B, 255)));
        Assert.That(authoredToggle.FocusInset, Is.EqualTo(4));
        Assert.That(authoredToggle.FocusEdge, Is.EqualTo(2));
        AssertAuthor(toggle, StyleProperties.ToggleCheckedDarkMarkInk);
        AssertAuthor(toggle, StyleProperties.ToggleFocusInset);
        var toggleContext = new RecordingContext();
        authoredToggle.Draw(toggleContext, 80, 24);
        Assert.That(toggleContext.Fills.Take(2).Select(fill => (fill.Bounds, fill.Colour)), Is.EqualTo(new[]
        {
            (new LogicalBounds(0, 0, 40, 3), darkMark),
            (new LogicalBounds(40, 0, 40, 3), lightMark)
        }));
        Assert.That(toggleContext.Operations.Take(3).Select(operation => operation.Kind),
            Is.EqualTo(["Fill", "Fill", "Text"]), "The checked markers remain before the caption and focus inset.");
        Assert.That(toggleContext.Fills, Does.Contain((new LogicalBounds(4, 4, 72, 2), toggleFocus)));
        Assert.That(toggleContext.Fills, Does.Contain((new LogicalBounds(4, 18, 72, 2), toggleFocus)));
        Assert.That(toggleContext.Fills, Does.Contain((new LogicalBounds(4, 6, 2, 12), toggleFocus)));
        Assert.That(toggleContext.Fills, Does.Contain((new LogicalBounds(74, 6, 2, 12), toggleFocus)));

        using ControlFrame authoredLinkFrame = Capture(link);
        LinkLabelDrawing authoredLink = Drawing<LinkLabelDrawing>(authoredLinkFrame, link);
        Assert.That(authoredLink.HasFocus, Is.True);
        Assert.That(authoredLink.Foreground, Is.EqualTo(linkInk));
        Assert.That(authoredLink.FocusMarkColor, Is.EqualTo(new RgbaColor(linkFocus.R, linkFocus.G, linkFocus.B, 255)));
        Assert.That(authoredLink.IdleUnderlineThickness, Is.EqualTo(3));
        Assert.That(authoredLink.FocusInset, Is.EqualTo(5));
        Assert.That(authoredLink.FocusEdge, Is.EqualTo(2));
        AssertAuthor(link, StyleProperties.LinkFocusInset);
        AssertAuthor(link, StyleProperties.LinkLabelIdleUnderlineThickness);
        var linkContext = new RecordingContext();
        authoredLink.Draw(linkContext, 80, 24);
        Assert.That(linkContext.Operations.Take(2).Select(operation => operation.Kind),
            Is.EqualTo(["Text", "Fill"]), "The link caption remains before its underline and focus inset.");
        Assert.That(linkContext.RgbaFills, Does.Contain((new LogicalBounds(0, 21, 80, 3), linkInk)));
        Assert.That(linkContext.Fills, Does.Contain((new LogicalBounds(5, 5, 70, 2), linkFocus)));
        Assert.That(linkContext.Fills, Does.Contain((new LogicalBounds(5, 17, 70, 2), linkFocus)));
        Assert.That(linkContext.Fills, Does.Contain((new LogicalBounds(5, 7, 2, 10), linkFocus)));
        Assert.That(linkContext.Fills, Does.Contain((new LogicalBounds(73, 7, 2, 10), linkFocus)));

        root.SetStyleSheets([]);
        using ControlFrame resetToggleFrame = Capture(toggle);
        ToggleButtonDrawing resetToggle = Drawing<ToggleButtonDrawing>(resetToggleFrame, toggle);
        Assert.That(resetToggle.CheckedDarkMarkInk, Is.EqualTo(stockToggle.CheckedDarkMarkInk));
        Assert.That(resetToggle.CheckedLightMarkInk, Is.EqualTo(stockToggle.CheckedLightMarkInk));
        Assert.That(resetToggle.FocusMarkColor, Is.EqualTo(stockToggle.FocusMarkColor));
        Assert.That(resetToggle.FocusInset, Is.EqualTo(stockToggle.FocusInset));
        Assert.That(resetToggle.FocusEdge, Is.EqualTo(stockToggle.FocusEdge));
        using ControlFrame resetLinkFrame = Capture(link);
        LinkLabelDrawing resetLink = Drawing<LinkLabelDrawing>(resetLinkFrame, link);
        Assert.That(resetLink.Foreground, Is.EqualTo(stockLink.Foreground));
        Assert.That(resetLink.FocusMarkColor, Is.EqualTo(stockLink.FocusMarkColor));
        Assert.That(resetLink.IdleUnderlineThickness, Is.EqualTo(stockLink.IdleUnderlineThickness));
        Assert.That(resetLink.FocusInset, Is.EqualTo(stockLink.FocusInset));
        Assert.That(resetLink.FocusEdge, Is.EqualTo(stockLink.FocusEdge));
        Assert.That(authoredToggle.CheckedDarkMarkInk, Is.EqualTo(darkMark));
        Assert.That(authoredToggle.FocusInset, Is.EqualTo(4));
        Assert.That(authoredLink.Foreground, Is.EqualTo(linkInk));
        Assert.That(authoredLink.FocusInset, Is.EqualTo(5));

        ControlFrame Capture(Control target)
        {
            Assert.That(coordinator.SetKeyboardTarget(target), Is.True);
            coordinator.Update(viewport);
            return coordinator.Capture();
        }

        static T Drawing<T>(ControlFrame frame, Control owner) where T : ControlDrawing =>
            frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, owner)).Drawing is T drawing
                ? drawing : throw new InvalidOperationException($"Expected {typeof(T).Name} from the owner capture.");

        static void AssertAuthor<T>(UiElement owner, StyleProperty<T> property)
        {
            Assert.That(owner.TryGetEffectiveStyle(property, out EffectiveStyle<T> value), Is.True);
            Assert.That(value.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        }
    }

    [Test]
    public void LinkLabelIconUsesItsSharedLeadingSlotWithoutTinting()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var link = new LinkLabel("Home")
        {
            Icon = RasterImage.FromDecoded(new DecodedRasterImage(1, 1, [12, 34, 56, 255]))
        };
        link.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        link.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        link.LocalStyle.Set(StyleProperties.FontSize, 16d);
        link.LocalStyle.Set(StyleProperties.IconSlotWidth, 45d);
        link.LocalStyle.Set(StyleProperties.IconSlotHeight, 36d);
        root.AddChild(link);

        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline,
            measureText: MeasureText);
        coordinator.Update(new LogicalBounds(0, 0, 120, 40));
        ContentMeasurement measured = link.MeasureContent(new ContentMeasurementContext(null, MeasureText), 100);
        Assert.That(measured.MaxContentWidth, Is.EqualTo(32 + 45));
        Assert.That(measured.Height, Is.EqualTo(36));

        using ControlFrame frame = coordinator.Capture();
        LinkLabelDrawing drawing = frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, link)).Drawing as LinkLabelDrawing
            ?? throw new InvalidOperationException("Expected a LinkLabel drawing.");

        Assert.That(drawing.Icon, Is.Not.Null);
        Assert.That(drawing.Icon!.Value.TintWithCurrentColor, Is.False);
        Assert.That(drawing.TextOffset, Is.EqualTo(45));
        Assert.That(drawing.IconSlotHeight, Is.EqualTo(36));

        var context = new RecordingContext { SupportsRasterImages = true };
        drawing.Draw(context, 100, 36);
        Assert.That(context.Images, Has.Count.EqualTo(1));
        var caption = context.Texts.Single();
        Assert.That(caption.Bounds.X, Is.EqualTo(45));
        Assert.That(caption.VerticalCenter, Is.True);
    }

    [Test]
    public void UnthemedFrameworkKeepsLegacyButtonDrawing()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var button = new Button("Run");
        root.AddChild(button);
        using var coordinator = new ControlCoordinator([new ControlPlacement(button, new LogicalBounds(10, 6, 100, 28))],
            null, static () => { }, root);
        coordinator.Update(new LogicalBounds(0, 0, 120, 40));

        bool compiledFace = button.TryGetEffectiveStyle(StyleProperties.CompiledButtonFace, out EffectiveStyle<bool> skin) && skin.Value;
        Assert.That(compiledFace, Is.False);
        using ControlFrame frame = coordinator.Capture();
        CapturedControl captured = frame.Controls.Single(item => ReferenceEquals(item.Origin, button));
        Assert.That(captured.Drawing, Is.TypeOf<ButtonDrawing>());
        Assert.That(captured.Decoration, Is.Null);
    }

    [Test]
    public void FrameReplayPreservesDrawOrderAndIntersectsTranslatedClip()
    {
        var red = new RgbColor(200, 0, 0);
        var blue = new RgbColor(0, 0, 200);
        var frame = new ControlFrame([
            new CapturedControl(new RectangleDrawing(new RgbaColor(red.R, red.G, red.B, 255)), new LogicalBounds(0, 0, 12, 12), new LogicalBounds(0, 0, 12, 12), null, false, new LogicalBounds(0, 0, 12, 12)),
            new CapturedControl(new RectangleDrawing(new RgbaColor(blue.R, blue.G, blue.B, 255)), new LogicalBounds(20, 0, 8, 8), new LogicalBounds(0, 0, 8, 8), null, false, new LogicalBounds(20, 0, 8, 8))
        ]);
        var context = new RecordingContext();

        frame.Draw(context, new LogicalBounds(0, 0, 40, 20), offsetX: 5, offsetY: 3, clipBounds: new LogicalBounds(8, 0, 22, 20));

        Assert.That(context.Scopes.Select(scope => scope.Bounds), Is.EqualTo([
            new LogicalBounds(5, 3, 12, 12), new LogicalBounds(25, 3, 8, 8)]));
        Assert.That(context.Scopes.Select(scope => scope.Clip), Is.EqualTo([
            new LogicalBounds(8, 3, 9, 12), new LogicalBounds(25, 3, 5, 8)]));
        Assert.That(context.BeginControlCalls.Select(call => call.HasExplicitClip), Is.EqualTo([true, true]));
        Assert.That(context.Fills.Select(fill => fill.Colour), Is.EqualTo([red, blue]));
    }

    [Test]
    public void CapturedFramesKeepTheirOrderAndDisposeEachCapturedDrawingOnce()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var first = new ResourceDrawingControl(new RgbColor(200, 10, 10));
        var second = new ResourceDrawingControl(new RgbColor(10, 10, 200));
        SetPositioned(first, 1);
        SetPositioned(second, 2);
        root.AddChild(first);
        root.AddChild(second);
        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, 80, 40);
        coordinator.Update(viewport);
        ControlFrame earlier = coordinator.Capture();
        ResourceDrawing[] earlierDrawings = earlier.DrawOrder.Select(entry => (ResourceDrawing)entry.Drawing!).ToArray();

        first.LocalStyle.Set(LayoutProperties.ZIndex, 3);
        second.LocalStyle.Set(LayoutProperties.ZIndex, 0);
        coordinator.Update(viewport);
        ControlFrame later = coordinator.Capture();
        ResourceDrawing[] laterDrawings = later.DrawOrder.Select(entry => (ResourceDrawing)entry.Drawing!).ToArray();

        Assert.That(earlier.DrawOrder.Select(entry => entry.Origin), Is.EqualTo(new UiElement[] { first, second }));
        Assert.That(later.DrawOrder.Select(entry => entry.Origin), Is.EqualTo(new UiElement[] { second, first }));
        Assert.That(earlierDrawings.All(drawing => drawing.DisposeCount == 0), Is.True,
            "Capturing a replacement frame must not retire the frame still held by the caller.");

        var replay = new RecordingContext();
        earlier.Draw(replay, viewport);
        Assert.That(replay.Fills.Select(fill => fill.Colour), Is.EqualTo(new[] { first.Colour, second.Colour }));
        Assert.That(earlierDrawings.All(drawing => drawing.DisposeCount == 0), Is.True,
            "Replaying a frame does not transfer or release its owned drawings.");
        earlier.Dispose();
        Assert.That(earlierDrawings.Select(drawing => drawing.DisposeCount), Is.EqualTo(new[] { 1, 1 }));
        Assert.That(laterDrawings.All(drawing => drawing.DisposeCount == 0), Is.True);
        later.Dispose();
        Assert.That(laterDrawings.Select(drawing => drawing.DisposeCount), Is.EqualTo(new[] { 1, 1 }));

        var failingRoot = new UiRoot();
        failingRoot.SetThemeStyleSheets([]);
        var capturedBeforeFailure = new ResourceDrawingControl(new RgbColor(4, 5, 6));
        var throwing = new ThrowingDrawingControl();
        SetPositioned(capturedBeforeFailure, 0);
        SetPositioned(throwing, 1);
        failingRoot.AddChild(capturedBeforeFailure);
        failingRoot.AddChild(throwing);
        using var failingCoordinator = new ControlCoordinator(failingRoot, static () => { });
        failingCoordinator.Update(viewport);
        Assert.Throws<InvalidOperationException>(() => failingCoordinator.Capture());
        ResourceDrawing ordinaryFailedDrawing = capturedBeforeFailure.LastDrawing!;
        Assert.That(ordinaryFailedDrawing.DisposeCount, Is.EqualTo(1),
            "A capture failure releases drawings already created for that incomplete frame.");
        Assert.Throws<InvalidOperationException>(() => failingCoordinator.CaptureForPresentation());
        ResourceDrawing presentationFailedDrawing = capturedBeforeFailure.LastDrawing!;
        Assert.That(presentationFailedDrawing.DisposeCount, Is.EqualTo(1),
            "A failed presentation capture releases drawings from its incomplete owned list.");

        static void SetPositioned(Control control, int zIndex)
        {
            control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            control.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
            control.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(4));
            control.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(4));
            control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(24));
            control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
            control.LocalStyle.Set(LayoutProperties.ZIndex, zIndex);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void CaptureReleasesDrawingWhenTheTreeChangesDuringCapture(bool blockLayout)
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var control = new ResourceDrawingControl(new RgbColor(4, 5, 6));
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(24));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        root.AddChild(control);

        LogicalBounds bounds = new(4, 4, 24, 20);
        LogicalBounds viewport = new(0, 0, 80, 40);
        using var coordinator = blockLayout
            ? new ControlCoordinator(root, static () => { })
            : new ControlCoordinator([new ControlPlacement(control, bounds)], null, static () => { }, root);
        coordinator.Update(viewport);

        control.DuringCapture = () =>
        {
            control.DuringCapture = null;
            var added = new UiElement();
            added.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            root.AddChild(added);
        };

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => coordinator.Capture())!;
        Assert.That(error.Message, Is.EqualTo("The UI tree changed during drawing capture; retry the paint."));
        ResourceDrawing rejectedDrawing = control.LastDrawing!;
        Assert.That(rejectedDrawing.DisposeCount, Is.EqualTo(1));

        coordinator.Update(viewport);
        using (ControlFrame frame = coordinator.Capture())
        {
            Assert.That(frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, control)).Drawing,
                Is.SameAs(control.LastDrawing));
            Assert.That(control.LastDrawing!.DisposeCount, Is.Zero);
        }
        Assert.That(control.LastDrawing!.DisposeCount, Is.EqualTo(1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StaleBaseContentCaptureIsRejectedBeforeStockDrawingAndRetryCapturesOnce(bool blockLayout)
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var control = new InvalidatingBaseContentControl();
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(24));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        root.AddChild(control);

        LogicalBounds bounds = new(4, 4, 24, 20);
        LogicalBounds viewport = new(0, 0, 80, 40);
        using var coordinator = blockLayout
            ? new ControlCoordinator(root, static () => { })
            : new ControlCoordinator([new ControlPlacement(control, bounds)], null, static () => { }, root);
        coordinator.Update(viewport);

        control.DuringBuild = () =>
        {
            control.DuringBuild = null;
            var hidden = new UiElement();
            hidden.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            root.AddChild(hidden);
        };

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => coordinator.Capture())!;
        Assert.That(error.Message, Is.EqualTo("The UI tree changed during drawing capture; retry the paint."));
        Assert.That(control.BuildCount, Is.EqualTo(1));
        Assert.That(control.StockCaptureCount, Is.Zero,
            "A stale custom callback must be rejected before it asks for the control's stock drawing.");

        coordinator.Update(viewport);
        using (ControlFrame frame = coordinator.Capture())
        {
            Assert.That(control.BuildCount, Is.EqualTo(2));
            Assert.That(control.StockCaptureCount, Is.EqualTo(1));
            Assert.That(frame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, control)).Drawing,
                Is.SameAs(control.LastDrawing));
            Assert.That(control.LastDrawing!.DisposeCount, Is.Zero);
        }

        Assert.That(control.LastDrawing!.DisposeCount, Is.EqualTo(1));
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void FocusChangeDuringCustomDrawingRejectsCaptureAndKeepsPreviousFrame(
        bool blockLayout, bool presentationCapture)
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var firstTarget = new Button("A");
        var earlierResourceControl = new ResourceDrawingControl(new RgbColor(73, 89, 113));
        var focusChangingAuthor = new InvalidatingBaseContentControl();
        var secondTarget = new Button("B");
        var laterAuthor = new InvalidatingBaseContentControl();
        Control[] controls =
        [
            firstTarget,
            earlierResourceControl,
            focusChangingAuthor,
            secondTarget,
            laterAuthor
        ];

        for (int index = 0; index < controls.Length; index++)
        {
            SetPositioned(controls[index], index);
            root.AddChild(controls[index]);
        }

        LogicalBounds viewport = new(0, 0, 120, 48);
        using var coordinator = blockLayout
            ? new ControlCoordinator(root, static () => { })
            : new ControlCoordinator(
                controls.Select((control, index) => new ControlPlacement(control, GetBounds(index))).ToArray(),
                null, static () => { }, root);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.TryRequestFocus(firstTarget, static () => true), Is.True);
        Assert.That(firstTarget.IsFocused, Is.True);

        ControlFrame earlierFrame = Capture();
        ResourceDrawing earlierResource = earlierResourceControl.LastDrawing!;
        int laterAuthorBuildCount = laterAuthor.BuildCount;
        int laterAuthorStockCaptureCount = laterAuthor.StockCaptureCount;
        int focusChangingStockCaptureCount = focusChangingAuthor.StockCaptureCount;
        bool focusRequestAccepted = false;
        focusChangingAuthor.DuringBuild = () =>
        {
            focusChangingAuthor.DuringBuild = null;
            focusRequestAccepted = coordinator.TryRequestFocus(secondTarget, static () => true);
        };

        ResourceDrawing rejectedResource;
        try
        {
            Assert.Catch<InvalidOperationException>(() => Capture().Dispose());

            Assert.That(focusRequestAccepted, Is.True,
                "The custom author must make a real focus transfer without changing the tree.");
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(secondTarget));
            Assert.That(secondTarget.IsFocused, Is.True);

            rejectedResource = earlierResourceControl.LastDrawing!;
            Assert.That(rejectedResource, Is.Not.SameAs(earlierResource));
            Assert.That(rejectedResource.DisposeCount, Is.EqualTo(1),
                "The resource captured before the focus change is released from the rejected attempt.");
            Assert.That(earlierResource.DisposeCount, Is.Zero,
                "The caller-held frame keeps its resource until that frame is disposed.");

            Assert.That(focusChangingAuthor.StockCaptureCount, Is.EqualTo(focusChangingStockCaptureCount),
                "The stale custom author must not continue to its stock drawing capture.");
            Assert.That(laterAuthor.BuildCount, Is.EqualTo(laterAuthorBuildCount),
                "A stale attempt must stop before calling the next drawing author.");
            Assert.That(laterAuthor.StockCaptureCount, Is.EqualTo(laterAuthorStockCaptureCount),
                "A stale attempt must not reach the later stock drawing capture.");

            var previousReplay = new RecordingContext();
            earlierFrame.Draw(previousReplay, viewport);
            Assert.That(previousReplay.Fills.Select(fill => fill.Colour), Does.Contain(earlierResource.Colour));
            Assert.That(earlierResource.DisposeCount, Is.Zero);

            ResourceDrawing recoveredResource;
            using (ControlFrame nextFrame = Capture())
            {
                recoveredResource = earlierResourceControl.LastDrawing!;
                Assert.That(recoveredResource, Is.Not.SameAs(rejectedResource));
                Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(secondTarget));
                Assert.That(focusChangingAuthor.StockCaptureCount, Is.EqualTo(focusChangingStockCaptureCount + 1));
                Assert.That(laterAuthor.BuildCount, Is.EqualTo(laterAuthorBuildCount + 1));
                Assert.That(laterAuthor.StockCaptureCount, Is.EqualTo(laterAuthorStockCaptureCount + 1));
                Assert.That(nextFrame.DrawOrder.Any(entry => ReferenceEquals(entry.Origin, laterAuthor)), Is.True);
                Assert.That(nextFrame.DrawOrder.Any(entry => ReferenceEquals(entry.Drawing, recoveredResource)), Is.True);
            }

            Assert.That(recoveredResource.DisposeCount, Is.EqualTo(1),
                "A successful replacement frame releases its resource when the caller disposes that frame.");
        }
        finally
        {
            earlierFrame.Dispose();
        }

        Assert.That(rejectedResource.DisposeCount, Is.EqualTo(1),
            "Neither the retry nor disposing the older frame may release the rejected drawing again.");
        Assert.That(earlierResource.DisposeCount, Is.EqualTo(1));

        ControlFrame Capture() => presentationCapture
            ? coordinator.CaptureForPresentation()
            : coordinator.Capture();

        static LogicalBounds GetBounds(int index) => new(4 + index * 18, 4, 16, 24);

        static void SetPositioned(Control control, int zIndex)
        {
            control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            control.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
            control.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(4 + zIndex * 18));
            control.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(4));
            control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(16));
            control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(24));
            control.LocalStyle.Set(LayoutProperties.ZIndex, zIndex);
        }
    }

    [Test]
    public void Plain_composite_invalidation_stops_later_drawing_and_preserves_capture_cleanup()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var first = new ResourceDrawingControl(new RgbColor(4, 5, 6));
        var invalidating = new InvalidatingDrawingComposite();
        var later = new CountingDrawingComposite();
        SetPositioned(first, 0);
        SetPositioned(invalidating, 1);
        SetPositioned(later, 2);
        root.AddChild(first);
        root.AddChild(invalidating);
        root.AddChild(later);

        LogicalBounds viewport = new(0, 0, 80, 40);
        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(viewport);
        using ControlFrame earlier = coordinator.CaptureForPresentation();
        ResourceDrawing earlierDrawing = first.LastDrawing!;
        Assert.That(later.CaptureCount, Is.EqualTo(1));

        first.OnDrawingCaptured = drawing =>
        {
            first.OnDrawingCaptured = null;
            drawing.Disposing = () => throw new InvalidOperationException("injected cleanup failure");
        };
        invalidating.DuringCapture = () =>
        {
            invalidating.DuringCapture = null;
            var hidden = new UiElement();
            hidden.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
            root.AddChild(hidden);
        };

        AggregateException failure = Assert.Throws<AggregateException>(() =>
            coordinator.CaptureForPresentation())!;
        Assert.That(failure.Flatten().InnerExceptions.Select(error => error.Message), Is.EquivalentTo(new[]
        {
            "The UI tree changed during drawing capture; retry the paint.",
            "injected cleanup failure"
        }));
        Assert.That(first.LastDrawing!.DisposeCount, Is.EqualTo(1),
            "The drawing acquired before invalidation is released once even when its cleanup reports an error.");
        Assert.That(later.CaptureCount, Is.EqualTo(1),
            "The stale capture does not call the later plain composite after an earlier callback changes the root.");

        var earlierReplay = new RecordingContext();
        earlier.Draw(earlierReplay, viewport);
        Assert.That(earlierReplay.Fills, Does.Contain((new LogicalBounds(0, 0, 24, 20), first.Colour)));
        Assert.That(earlierDrawing.DisposeCount, Is.Zero,
            "A rejected later capture does not retire the presentation frame still held by the caller.");

        coordinator.Update(viewport);
        using (ControlFrame next = coordinator.CaptureForPresentation())
            Assert.That(next.DrawOrder.Select(entry => entry.Origin), Does.Contain(later));
        Assert.That(later.CaptureCount, Is.EqualTo(2),
            "The later composite is captured on the next current frame.");
        earlier.Dispose();
        Assert.That(earlierDrawing.DisposeCount, Is.EqualTo(1));

        static void SetPositioned(UiElement element, int zIndex)
        {
            element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            element.LocalStyle.Set(LayoutProperties.Position, PositionMode.Absolute);
            element.LocalStyle.Set(LayoutProperties.Left, LayoutInset.Pixels(4));
            element.LocalStyle.Set(LayoutProperties.Top, LayoutInset.Pixels(4));
            element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(24));
            element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
            element.LocalStyle.Set(LayoutProperties.ZIndex, zIndex);
        }
    }

    [Test]
    public void DisposedPresentationFramesDetachBeforeTheirDrawOrderListIsReused()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var first = new ResourceDrawingControl(new RgbColor(200, 10, 10));
        var second = new ResourceDrawingControl(new RgbColor(10, 10, 200));
        var third = new ResourceDrawingControl(new RgbColor(10, 200, 10));
        SetPresentationBlock(first, 20);
        SetPresentationBlock(second, 20);
        SetPresentationBlock(third, 20);
        root.AddChild(first);
        root.AddChild(second);
        root.AddChild(third);
        using var coordinator = new ControlCoordinator(root, static () => { });
        LogicalBounds viewport = new(0, 0, 80, 60);
        coordinator.Update(viewport);
        ControlFrame earlier = coordinator.CaptureForPresentation();
        IReadOnlyList<CapturedControl> earlierView = earlier.DrawOrder;
        ResourceDrawing[] earlierDrawings = earlier.DrawOrder.Select(entry => (ResourceDrawing)entry.Drawing!).ToArray();
        var disposalOrder = new List<string>();
        bool reentered = false;
        earlierDrawings[0].Disposing = () =>
        {
            disposalOrder.Add("first");
            if (reentered) return;
            reentered = true;
            earlier.Dispose();
        };
        earlierDrawings[1].Disposing = () =>
        {
            disposalOrder.Add("second");
            throw new InvalidOperationException("injected drawing disposal failure");
        };
        earlierDrawings[2].Disposing = () => disposalOrder.Add("third");

        ControlFrame overlapping = coordinator.CaptureForPresentation();
        ResourceDrawing[] overlappingDrawings = overlapping.DrawOrder
            .Select(entry => (ResourceDrawing)entry.Drawing!).ToArray();
        Assert.That(earlier.DrawOrder.Select(entry => entry.Origin), Is.EqualTo(new UiElement[] { first, second, third }));
        Assert.That(overlapping.DrawOrder.Select(entry => entry.Origin), Is.EqualTo(new UiElement[] { first, second, third }));
        Assert.That(earlierDrawings.All(drawing => drawing.DisposeCount == 0), Is.True,
            "Overlapping frames must own separate drawings until each frame is disposed.");

        Assert.Throws<InvalidOperationException>(() => earlier.Dispose());
        Assert.That(disposalOrder, Is.EqualTo(["first", "second", "third"]),
            "Disposal follows draw order, continues after a failure, and tolerates re-entrant Dispose.");
        Assert.That(earlierDrawings.Select(drawing => drawing.DisposeCount), Is.EqualTo(new[] { 1, 1, 1 }));
        Assert.That(earlierView, Is.Empty, "A read-only view retained by the caller detaches with its frame.");
        Assert.That(overlappingDrawings.All(drawing => drawing.DisposeCount == 0), Is.True);

        ControlFrame replacement = coordinator.CaptureForPresentation();
        ResourceDrawing[] replacementDrawings = replacement.DrawOrder
            .Select(entry => (ResourceDrawing)entry.Drawing!).ToArray();
        earlier.Dispose();
        var staleReplay = new RecordingContext();
        earlier.Draw(staleReplay, viewport);

        Assert.That(staleReplay.Scopes, Is.Empty, "A disposed frame cannot replay the list after it has been reused.");
        Assert.That(earlierView, Is.Empty, "A retained view stays detached after the list is issued again.");
        Assert.That(replacement.DrawOrder.Select(entry => entry.Origin), Is.EqualTo(new UiElement[] { first, second, third }));
        Assert.That(replacementDrawings.All(drawing => drawing.DisposeCount == 0), Is.True,
            "Disposing the earlier frame cannot release the replacement frame's drawings.");
        Assert.That(overlappingDrawings.All(drawing => drawing.DisposeCount == 0), Is.True,
            "Disposing the earlier frame again cannot release drawings from another live frame.");
        replacement.Dispose();
        overlapping.Dispose();
        Assert.That(overlappingDrawings.Select(drawing => drawing.DisposeCount), Is.EqualTo(new[] { 1, 1, 1 }));
    }

    private static void SetPresentationBlock(Control control, double height)
    {
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
    }

    private sealed class ResourceDrawingControl(RgbColor colour) : Control
    {
        internal RgbColor Colour => colour;
        internal ResourceDrawing? LastDrawing { get; private set; }
        internal Action? DuringCapture { get; set; }
        internal Action<ResourceDrawing>? OnDrawingCaptured { get; set; }
        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
        {
            var drawing = new ResourceDrawing(colour);
            LastDrawing = drawing;
            OnDrawingCaptured?.Invoke(drawing);
            DuringCapture?.Invoke();
            return drawing;
        }
    }

    private sealed class InvalidatingBaseContentControl : Control
    {
        internal int BuildCount { get; private set; }
        internal int StockCaptureCount { get; private set; }
        internal ResourceDrawing? LastDrawing { get; private set; }
        internal Action? DuringBuild { get; set; }

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            BuildCount++;
            DuringBuild?.Invoke();
            base.BuildContentDrawing(input, drawing);
        }

        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
        {
            StockCaptureCount++;
            LastDrawing = new ResourceDrawing(new RgbColor(4, 5, 6));
            return LastDrawing;
        }
    }

    private sealed class InvalidatingDrawingComposite : UiElement
    {
        internal Action? DuringCapture { get; set; }

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            DuringCapture?.Invoke();
            drawing.FillRectangle(new LogicalBounds(0, 0, 8, 8), new RgbColor(12, 34, 56));
        }
    }

    private sealed class CountingDrawingComposite : UiElement
    {
        internal int CaptureCount { get; private set; }

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            CaptureCount++;
            drawing.FillRectangle(new LogicalBounds(0, 0, 8, 8), new RgbColor(65, 43, 21));
        }
    }

    private sealed class PresentationAllocationControl : Control
    {
        private static readonly RectangleDrawing Drawing = new(ForegroundInk);

        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) => Drawing;
    }

    private sealed record ResourceDrawing(RgbColor Colour) : ControlDrawing, IDisposable
    {
        internal int DisposeCount { get; private set; }
        internal Action? Disposing { get; set; }
        internal override void Draw(IControlDrawingContext context, double width, double height) =>
            context.FillRectangle(new LogicalBounds(0, 0, width, height), Colour);
        public void Dispose()
        {
            DisposeCount++;
            Disposing?.Invoke();
        }
    }

    private sealed class ThrowingDrawingControl : Control
    {
        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) =>
            throw new InvalidOperationException("injected capture failure");
    }

    [Test]
    public void FrameReplayUsesUnclippedScopeWhenEffectiveClipEqualsBounds()
    {
        LogicalBounds bounds = new(4, 6, 20, 12);
        var context = new RecordingContext();
        var frame = new ControlFrame([
            new CapturedControl(new RectangleDrawing(ForegroundInk), bounds,
                new LogicalBounds(0, 0, bounds.Width, bounds.Height), null, false, bounds)
        ]);

        int replayed = frame.DrawClipped(context, new LogicalBounds(0, 0, 40, 30), 0, 0, bounds);

        Assert.That(replayed, Is.EqualTo(1));
        Assert.That(context.BeginControlCalls, Is.EqualTo([(bounds, false)]));
        Assert.That(context.Scopes, Is.EqualTo([(bounds, bounds)]));
    }

    [Test]
    public void FrameReplayKeepsRasterDestinationUnderPartialClip()
    {
        LogicalBounds bounds = new(10, 20, 40, 32);
        LogicalBounds clip = new(14, 34, 4, 2);
        var image = new DecodedRasterImage(4, 1,
            [1, 2, 3, 255, 1, 2, 3, 255, 1, 2, 3, 255, 1, 2, 3, 255]);
        var context = new RecordingContext { SupportsRasterImages = true };
        var frame = new ControlFrame([
            new CapturedControl(new LabelDrawing("Image", null, 12, ForegroundInk, Icon: RasterImage.FromDecoded(image).Capture(ForegroundInk)), bounds,
                new LogicalBounds(0, 0, bounds.Width, bounds.Height), null, false, bounds)
        ]);

        int replayed = frame.DrawClipped(context, new LogicalBounds(0, 0, 100, 80), 0, 0, clip);

        Assert.That(replayed, Is.EqualTo(1));
        Assert.That(context.Scopes, Is.EqualTo([(bounds, clip)]));
        Assert.That(context.BeginControlCalls, Is.EqualTo([(bounds, true)]));
        Assert.That(context.Images.Single().Source, Is.SameAs(image));
        Assert.That(context.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(0, 14, 16, 4)),
            "The partial clip must not move or crop the drawing's full aspect-fit raster destination.");
    }

    [Test]
    public void DecodedRasterImageCopiesBorrowedPixelsBeforeAFrameCanRetainThem()
    {
        byte[] borrowed = [20, 40, 60, 255];
        var image = new DecodedRasterImage(1, 1, borrowed);

        borrowed[0] = 200;

        Assert.That(image.RgbaPixels.ToArray(), Is.EqualTo(new byte[] { 20, 40, 60, 255 }));
    }

    [Test]
    public void PresentationOmitsFullyHiddenStockTextWhileExplicitCaptureKeepsIt()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var viewportElement = new UiElement();
        viewportElement.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewportElement.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewportElement.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
        viewportElement.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        Label fullyHidden = LabelAt("fully hidden");
        Label partlyVisible = LabelAt("partly visible");
        Label visible = LabelAt("visible");
        var custom = new CapturedCustomControl();
        SetBlock(custom, 20);
        var forced = new Button("forced offscreen") { ForceDrawWhenOffscreen = true };
        SetBlock(forced, 20);
        content.AddChild(fullyHidden);
        content.AddChild(partlyVisible);
        content.AddChild(visible);
        content.AddChild(custom);
        content.AddChild(forced);
        viewportElement.AddChild(content);
        root.AddChild(viewportElement);

        PreparedTextLayout Prepare(string text, string? family, double size, double width, FontWeight weight = default, TextSpacing spacing = default)
        {
            double advance = size * 0.5;
            PreparedGlyph[] glyphs = text.Select((character, index) =>
                new PreparedGlyph(character, advance, 0, 0, 0, SourceCluster: index, LogicalFontSize: size)).ToArray();
            double lineHeight = size * 1.2;
            return new PreparedTextLayout(size, width, lineHeight, [new PreparedTextLine(size * 0.8, glyphs, lineHeight)]);
        }
        TextContentMetrics Measure(string text, string? family, double size, bool wrap, FontWeight weight,
            object? identity, bool includeBaseline = false, TextSpacing spacing = default) => new(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: Prepare, measureText: Measure);
        LogicalBounds viewport = new(0, 0, 140, 40);
        coordinator.Update(viewport);

        using (ControlFrame ordinary = coordinator.Capture())
            Assert.That(ordinary.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, fullyHidden)).Drawing,
                Is.Not.Null, "Ordinary Capture retains the full drawing for later presentation.");

        viewportElement.ScrollTo(0, 30);
        coordinator.Update(viewport);
        using (ControlFrame ordinaryScrolled = coordinator.Capture())
            Assert.That(ordinaryScrolled.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, fullyHidden)).Drawing,
                Is.Not.Null, "Ordinary Capture continues to retain fully hidden stock text at the same scroll offset.");
        using ControlFrame presentation = coordinator.CaptureForPresentation();

        Assert.That(presentation.Controls, Is.Empty,
            "Presentation frames do not retain the logical control list.");
        Assert.That(presentation.DrawOrder.Any(entry => ReferenceEquals(entry.Origin, fullyHidden)), Is.False,
            "Fully hidden stock text has no presentation drawing entry.");
        CapturedControl partialCapture = presentation.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, partlyVisible));
        CapturedControl visibleCapture = presentation.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, visible));
        Assert.That(partialCapture.Drawing, Is.TypeOf<PreparedLabelDrawing>(),
            "Partially clipped stock text remains available to paint its visible portion.");
        Assert.That(visibleCapture.Drawing, Is.TypeOf<PreparedLabelDrawing>());
        Assert.That(presentation.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, custom)).Drawing,
            Is.Not.Null, "Custom drawing controls keep their normal capture path.");
        Assert.That(presentation.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, forced)).ForceDrawWhenOffscreen,
            Is.True);

        var replay = new RecordingContext(allowPreparedText: true);
        presentation.Draw(replay, viewport);
        Assert.That(replay.Texts.Select(text => text.Text), Does.Contain("partly visible"));
        Assert.That(replay.Texts.Select(text => text.Text), Does.Contain("visible"));
        Assert.That(replay.Texts.Select(text => text.Text), Does.Not.Contain("fully hidden"));
        Assert.That(replay.Fills, Does.Contain((new LogicalBounds(0, 0, 8, 8), Ink)));

        viewportElement.ScrollTo(0, 0);
        coordinator.Update(viewport);
        using ControlFrame returned = coordinator.CaptureForPresentation();
        Assert.That(returned.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, fullyHidden)).Drawing,
            Is.TypeOf<PreparedLabelDrawing>(), "The prepared text returns when ordinary scrolling makes it visible again.");
        var returnedReplay = new RecordingContext(allowPreparedText: true);
        returned.Draw(returnedReplay, viewport);
        Assert.That(returnedReplay.Texts.Select(text => text.Text), Does.Contain("fully hidden"));

        static Label LabelAt(string text)
        {
            var label = new Label { Text = text, Foreground = ForegroundInk };
            SetBlock(label, 20);
            return label;
        }

        static void SetBlock(Control control, double height)
        {
            control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        }
    }

    [Test]
    public void DerivedCustomControlKeepsNestedPaintAndMeasureInvalidationsDistinct()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var custom = new CapturedCustomControl();
        custom.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var sibling = new UiElement();
        sibling.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        sibling.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        root.AddChild(custom);
        root.AddChild(sibling);

        var changes = new List<(UiChangeKind Kind, long VisualSerial)>();
        bool requestMeasureFromPaint = false;
        ControlCoordinator coordinator = null!;
        using (coordinator = new ControlCoordinator(root, static () => { }, classifiedChanged: (node, kind) =>
        {
            if (!ReferenceEquals(node, custom)) return;

            changes.Add((kind, coordinator.VisualSerial));
            if (requestMeasureFromPaint && kind == UiChangeKind.Paint)
            {
                requestMeasureFromPaint = false;
                custom.SetMeasuredHeight(35);
            }
        }))
        {
            var viewport = new LogicalBounds(0, 0, 120, 100);
            coordinator.Update(viewport);
            Assert.That(root.TryGetLayoutBounds(custom, out LayoutBox initialCustom), Is.True);
            Assert.That(root.TryGetLayoutBounds(sibling, out LayoutBox initialSibling), Is.True);
            Assert.That(initialCustom.BorderBox.Height, Is.EqualTo(20));
            Assert.That(initialSibling.BorderBox.Y, Is.EqualTo(20));
            using ControlFrame earlier = coordinator.Capture();

            changes.Clear();
            long visualSerialBeforePaint = coordinator.VisualSerial;
            long layoutsBeforeMeasure = coordinator.FullBlockCalculationCount;
            requestMeasureFromPaint = true;
            custom.SetInkAndInvalidatePaint(new RgbColor(180, 40, 60));

            Assert.That(changes, Is.EqualTo(new[]
            {
                (UiChangeKind.Paint, visualSerialBeforePaint + 1),
                (UiChangeKind.Layout, visualSerialBeforePaint + 2)
            }));
            Assert.That(coordinator.VisualSerial, Is.EqualTo(visualSerialBeforePaint + 2));

            var earlierReplay = new RecordingContext();
            earlier.Draw(earlierReplay, viewport);
            Assert.That(earlierReplay.RgbaFills.Single().Colour, Is.EqualTo(new RgbaColor(Ink.R, Ink.G, Ink.B, 255)),
                "An already captured frame keeps its original custom-control ink after a re-entrant invalidation.");

            coordinator.Update(viewport);
            Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(layoutsBeforeMeasure + 1));
            Assert.That(root.TryGetLayoutBounds(custom, out LayoutBox measuredCustom), Is.True);
            Assert.That(root.TryGetLayoutBounds(sibling, out LayoutBox measuredSibling), Is.True);
            Assert.That(measuredCustom.BorderBox.Height, Is.EqualTo(35));
            Assert.That(measuredSibling.BorderBox.Y, Is.EqualTo(35));
            using (ControlFrame updated = coordinator.Capture())
            {
                var updatedReplay = new RecordingContext();
                updated.Draw(updatedReplay, viewport);
                Assert.That(updatedReplay.RgbaFills.Single().Colour, Is.EqualTo(new RgbaColor(180, 40, 60, 255)));
            }

            long layoutsBeforePaintOnly = coordinator.FullBlockCalculationCount;
            changes.Clear();
            custom.SetInkAndInvalidatePaint(new RgbColor(30, 120, 80));
            coordinator.Update(viewport);

            Assert.That(changes.Select(change => change.Kind), Is.EqualTo(new[] { UiChangeKind.Paint }));
            Assert.That(coordinator.FullBlockCalculationCount, Is.EqualTo(layoutsBeforePaintOnly),
                "A later paint-only custom-control edit does not trigger another full block layout.");
        }
    }

    [Test]
    public void PresentationCaptureKeepsEarlierFrameWhenDrawingCountShrinks()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        Label[] labels = Enumerable.Range(0, 8)
            .Select(index => new Label { Text = $"Item {index}" })
            .ToArray();
        foreach (Label label in labels)
        {
            label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
            root.AddChild(label);
        }

        using var coordinator = new ControlCoordinator(root, static () => { });
        coordinator.Update(new LogicalBounds(0, 0, 180, 200));
        using ControlFrame earlier = coordinator.CaptureForPresentation();

        foreach (Label label in labels.Skip(1)) root.RemoveChild(label);
        coordinator.Update(new LogicalBounds(0, 0, 180, 200));
        using ControlFrame smaller = coordinator.CaptureForPresentation();

        Assert.That(smaller.DrawOrder.Select(entry => entry.Origin), Is.EqualTo(new object[] { labels[0] }));
        Assert.That(earlier.DrawOrder.Select(entry => entry.Origin), Is.EqualTo(labels));
    }

    [Test]
    public void PresentationCaptureSkipsClippedParagraphAndMixedRunsAndRestoresThemAfterScrolling()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var viewportElement = new UiElement();
        viewportElement.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewportElement.LocalStyle.SetSpacing(LayoutProperties.MarginLeft, LayoutLength.Pixels(150));
        viewportElement.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Auto);
        viewportElement.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        viewportElement.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);

        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var paragraph = new UiElement();
        paragraph.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        paragraph.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        paragraph.LocalStyle.Set(LayoutProperties.PaddingLeft, 7d);
        paragraph.AddChild(new UiText("paragraph"));
        content.AddChild(paragraph);

        var mixed = new UiElement();
        mixed.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        mixed.AddChild(new UiText("first run"));
        var block = new UiElement();
        block.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        block.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        mixed.AddChild(block);
        mixed.AddChild(new UiText("second run"));
        content.AddChild(mixed);

        var tail = new UiElement();
        tail.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        tail.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        content.AddChild(tail);
        viewportElement.AddChild(content);
        root.AddChild(viewportElement);

        PreparedInlineTextLayout PrepareInline(IReadOnlyList<InlineTextRun> runs, string? family, double size,
            double width, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight, TextSpacing spacing = default)
        {
            PreparedGlyph[] glyphs = runs.Where(run => run.Kind == InlineRunKind.Text)
                .SelectMany(run => run.Text)
                .Select((character, index) => new PreparedGlyph(character, size * 0.5, 0, 0, 0,
                    SourceCluster: index, LogicalFontSize: size)).ToArray();
            return new(new PreparedTextLayout(size, width, 10,
                    [new PreparedTextLine(size * 0.8, glyphs, 10)]),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());
        }

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: PrepareInline, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 250, 20);
        coordinator.Update(viewport);

        static int InlineDrawingCount(ControlFrame frame) =>
            frame.DrawOrder.Count(entry => entry.Drawing is PreparedInlineDrawing);

        using (ControlFrame visible = coordinator.CaptureForPresentation())
        {
            Assert.That(InlineDrawingCount(visible), Is.EqualTo(2));
            CapturedControl paragraphDrawing = visible.DrawOrder
                .First(entry => entry.Drawing is PreparedInlineDrawing);
            Assert.That(paragraphDrawing.Bounds.X, Is.EqualTo(150));
            Assert.That(paragraphDrawing.ContentBounds.X, Is.EqualTo(7));
            Assert.That(paragraphDrawing.ContentBounds.Width, Is.EqualTo(paragraphDrawing.Bounds.Width - 7));
        }

        viewportElement.ScrollTo(0, 10);
        coordinator.Update(viewport);
        using (ControlFrame ordinary = coordinator.Capture())
            Assert.That(InlineDrawingCount(ordinary), Is.EqualTo(3),
                "Explicit capture keeps the offscreen paragraph and both mixed runs.");
        using (ControlFrame partial = coordinator.CaptureForPresentation())
            Assert.That(InlineDrawingCount(partial), Is.EqualTo(1),
                "The hidden paragraph is skipped while the partially visible first mixed run remains.");

        viewportElement.ScrollTo(0, 45);
        coordinator.Update(viewport);
        using (ControlFrame scrolled = coordinator.CaptureForPresentation())
            Assert.That(InlineDrawingCount(scrolled), Is.EqualTo(1),
                "The second mixed run is still captured when only its leading edge is visible.");

        viewportElement.ScrollTo(0, 0);
        coordinator.Update(viewport);
        using ControlFrame restored = coordinator.CaptureForPresentation();
        Assert.That(InlineDrawingCount(restored), Is.EqualTo(2),
            "Returning to the initial viewport restores the paragraph and first mixed run.");
    }

    [Test]
    public void PresentationCaptureKeepsAVisibleListMarkerWhenItsItemIsClipped()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var list = new UiElement { Tag = "ul" };
        list.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        list.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        var item = new UiElement { Tag = "li" };
        item.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.ListItem);
        item.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(20));
        item.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        item.LocalStyle.Set(LayoutProperties.MarginLeft, 50d);
        item.LocalStyle.Set(LayoutProperties.ListStyleType, ListStyleType.Disc);
        item.AddChild(new UiText("item"));
        list.AddChild(item);
        root.AddChild(list);

        PreparedTextLayout PrepareText(string text, string? family, double size, double width,
            FontWeight weight = default, TextSpacing spacing = default)
        {
            PreparedGlyph[] glyphs = text.Select((character, index) =>
                new PreparedGlyph(character, size * 0.5, 0, 0, 0,
                    SourceCluster: index, LogicalFontSize: size)).ToArray();
            return new PreparedTextLayout(size, width, 10,
                [new PreparedTextLine(size * 0.8, glyphs, 10)]);
        }

        using var coordinator = new ControlCoordinator(root, static () => { }, prepareText: PrepareText,
            prepareInline: MeasureInline, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 45, 20);
        coordinator.Update(viewport);
        using ControlFrame frame = coordinator.CaptureForPresentation();

        CapturedControl marker = frame.DrawOrder.Single(entry => entry.Drawing is PreparedLabelDrawing);
        Assert.That(marker.Bounds.Intersects(viewport), Is.True,
            "The marker extends into the visible clip even though its list item starts outside the viewport.");
        Assert.That(frame.DrawOrder.Any(entry => entry.Drawing is PreparedInlineDrawing),
            Is.False, "The list item's clipped text is omitted independently from its visible marker.");
    }

    [Test]
    public void PresentationCaptureStillValidatesAClippedInlineOwnersPaintStyle()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var paragraph = new UiElement();
        paragraph.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        paragraph.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        paragraph.LocalStyle.Set(LayoutProperties.MarginTop, 30d);
        var span = new UiElement { Tag = "span" };
        span.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
        span.AddChild(new UiText("hidden"));
        paragraph.AddChild(span);
        root.AddChild(paragraph);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 60, 10);
        coordinator.Update(viewport);

        var image = new CssGradient([new(0, ForegroundInk), new(1, ForegroundInk)]);
        span.SetEffectiveStyleUntyped(StyleProperties.BackgroundImage,
            new EffectiveStyle<CssGradient?>(image, new StyleSource(StyleOrigin.Local)));

        LayoutValidationException error = Assert.Throws<LayoutValidationException>(() =>
            coordinator.CaptureForPresentation())!;
        Assert.That(error.Message, Does.Contain("Inline text-run owners do not support background images"));
        Assert.That(error.Message, Does.Contain("Element UiElement<span>, property 'background-image'."));
    }

    [Test]
    public void InvalidFinalInlineStyleUpdateKeepsPreviousCompletedBounds()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var paragraph = new UiElement { Tag = "p" };
        paragraph.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var span = new UiElement { Tag = "span" };
        span.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
        span.AddChild(new UiText("inline text"));
        paragraph.AddChild(span);
        root.AddChild(paragraph);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 100, 40);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(paragraph, out LayoutBox previousBounds), Is.True);

        span.LocalStyle.Set(StyleProperties.BackgroundImage,
            new CssGradient([new(0, ForegroundInk), new(1, ForegroundInk)]));

        LayoutValidationException error = Assert.Throws<LayoutValidationException>(() => coordinator.Update(viewport))!;
        Assert.That(error.Message, Does.Contain("Inline text-run owners do not support background images"));
        Assert.That(root.TryGetLayoutBounds(paragraph, out LayoutBox retainedBounds), Is.True);
        Assert.That(retainedBounds, Is.EqualTo(previousBounds));
    }

    [Test]
    public void InlineSpanOpacityIsRejectedBecauseTextRunsCannotBeGroupComposited()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var paragraph = new UiElement();
        paragraph.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var span = new UiElement { Tag = "span" };
        span.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Inline);
        span.LocalStyle.Set(StyleProperties.Opacity, 0.5);
        span.AddChild(new UiText("text"));
        paragraph.AddChild(span);
        root.AddChild(paragraph);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);

        LayoutValidationException error = Assert.Throws<LayoutValidationException>(() =>
            coordinator.Update(new LogicalBounds(0, 0, 80, 30)))!;

        Assert.That(error.Message, Does.Contain("Inline text-run owners do not support opacity"));
        Assert.That(error.Message, Does.Contain("property 'opacity'"));
    }

    [Test]
    public void EditorRoundedClipsUseCompletedAsymmetricPaddingAndContentGeometry()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var editor = new TextBox();
        editor.LocalStyle.Set(StyleProperties.BorderTopLeftRadius, 9d);
        editor.LocalStyle.Set(StyleProperties.BorderTopRightRadius, 10d);
        editor.LocalStyle.Set(StyleProperties.BorderBottomRightRadius, 8d);
        editor.LocalStyle.Set(StyleProperties.BorderBottomLeftRadius, 7d);
        root.AddChild(editor);
        Assert.That(new StyleResolver().Update(root), Is.True);

        var layoutBox = new LayoutBox(
            new LogicalBounds(10, 20, 80, 40),
            new LogicalBounds(15.5, 27.25, 66.25, 25.5),
            new LogicalBounds(12.5, 23.25, 75, 32.5),
            new LogicalBounds(8, 18, 84, 44));

        DrawingSurfaceCapture capture = editor.CaptureDrawingSurface(layoutBox)!.Value;

        var fractionalZeroTrailingEdge = new LayoutBox(
            new LogicalBounds(10, 20, 61.6, 40),
            new LogicalBounds(11.4, 20, 60.2, 40),
            new LogicalBounds(11.4, 20, 60.2, 40),
            new LogicalBounds(10, 20, 61.6, 40));
        Assert.DoesNotThrow(() => editor.CaptureDrawingSurface(fractionalZeroTrailingEdge),
            "A floating-point zero at the right edge must not become a negative trailing inset.");

        Assert.That(capture.ContentClip!.Value.Bounds, Is.EqualTo(new LogicalBounds(2.5, 3.25, 75, 32.5)),
            "The outer drawing clip follows the completed padding box, not just the border widths.");
        Assert.That(capture.ContentContour!.Value.Bounds, Is.EqualTo(new LogicalBounds(0, 0, 66.25, 25.5)),
            "The editor contour is inset to the completed content box and translated to content-local coordinates.");
        Assert.That(capture.ContentContour.Value.TopLeft,
            Is.EqualTo(new RoundedCornerRadii(3.5, 1.75)),
            "Asymmetric fractional content insets preserve each rounded corner's remaining radius.");
        Assert.That(capture.ContentContour.Value.TopRight,
            Is.EqualTo(new RoundedCornerRadii(1.75, 2.75)));
    }

    private sealed class PolylineControl(Polyline route, Polyline branch) : CustomControl
    {
        private Polyline _route = route;

        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
            new(40, 80, 40);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            drawing.DrawLine(new LogicalPoint(3, 5), new LogicalPoint(7, 11), 1.5,
                new RgbaColor(200, 100, 40, 255));
            drawing.DrawPolyline(_route, 5, new RgbaColor(10, 20, 30, 120));
            drawing.DrawPolyline(_route, 2, new RgbaColor(10, 20, 30, 255));
            drawing.DrawPolyline(branch, 2, new RgbaColor(30, 20, 10, 255));
            drawing.DrawRoundedBox(new LogicalBounds(24, 8, 12, 12), 6,
                new RgbaColor(20, 30, 40, 255), 0, null, null);
            drawing.DrawRoundedBox(new LogicalBounds(22, 6, 16, 16), 8,
                null, 2, new RgbaColor(200, 100, 40, 255), null);
            drawing.DrawText("Station", new LogicalBounds(42, 4, 40, 20));
        }

        internal void SetRoute(Polyline route)
        {
            _route = route;
            InvalidatePaint();
        }
    }

    private sealed class CapturedCustomControl : CustomControl
    {
        private double _height = 20;
        private RgbColor _ink = Ink;

        protected override CustomContentMeasurement MeasureIntrinsicContent(CustomControlMeasureInput input) =>
            new(0, 0, _height);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing) =>
            drawing.FillRectangle(new LogicalBounds(0, 0, 8, 8), _ink);

        internal void SetMeasuredHeight(double height)
        {
            _height = height;
            InvalidateMeasure();
        }

        internal void SetInkAndInvalidatePaint(RgbColor ink)
        {
            _ink = ink;
            InvalidatePaint();
        }
    }

    [Test]
    public void FrameReplayRejectsBoundsAndClipThatAreSeparatelyVisibleButHaveNoCommonDamage()
    {
        var label = new Label { Text = "No common damage", Foreground = ForegroundInk };
        var bounds = new LogicalBounds(0, 0, 10, 10);
        var clip = new LogicalBounds(12, 0, 10, 10);
        var viewport = new LogicalBounds(5, 0, 15, 10);
        Assert.That(bounds.Intersects(viewport), Is.True);
        Assert.That(clip.Intersects(viewport), Is.True);

        using var coordinator = new ControlCoordinator([new ControlPlacement(label, bounds, clip)], null, static () => { });
        using ControlFrame frame = coordinator.Capture();
        var context = new RecordingContext();

        int replayed = frame.DrawClipped(context, viewport, 0, 0, null);

        Assert.That(replayed, Is.Zero);
        Assert.That(context.Texts, Is.Empty);
        Assert.That(context.Fills, Is.Empty);
        Assert.That(context.BeginControlCalls, Is.Empty);
    }

    [TestCase(10, 2, 10, 6)]
    [TestCase(2, 10, 6, 10)]
    [TestCase(11, 2, 6, 6)]
    [TestCase(2, 11, 6, 6)]
    public void FrameReplayRejectsTouchingOrOneAxisDisjointClips(double clipX, double clipY, double clipWidth, double clipHeight)
    {
        var label = new Label { Text = "No drawable area", Foreground = ForegroundInk };
        var bounds = new LogicalBounds(0, 0, 10, 10);
        var clip = new LogicalBounds(clipX, clipY, clipWidth, clipHeight);
        var viewport = new LogicalBounds(-10, -10, 40, 40);
        using var coordinator = new ControlCoordinator([new ControlPlacement(label, bounds, clip)], null, static () => { });
        using ControlFrame frame = coordinator.Capture();
        var context = new RecordingContext();

        int replayed = frame.DrawClipped(context, viewport, 0, 0, null);

        Assert.That(replayed, Is.Zero);
        Assert.That(context.Texts, Is.Empty);
        Assert.That(context.Fills, Is.Empty);
        Assert.That(context.BeginControlCalls, Is.Empty);
    }

    [Test]
    public void FrameReplayStillDrawsCapturedControlsWhenForceDrawBypassesEmptyDamage()
    {
        var label = new Label { Text = "Forced", Foreground = ForegroundInk, ForceDrawWhenOffscreen = true };
        var bounds = new LogicalBounds(40, 50, 30, 12);
        using var coordinator = new ControlCoordinator([new ControlPlacement(label, bounds)], null, static () => { });
        using ControlFrame frame = coordinator.Capture();
        var context = new RecordingContext();

        int replayed = frame.DrawClipped(context, new LogicalBounds(0, 0, 10, 10), 0, 0,
            new LogicalBounds(0, 0, 5, 5));

        Assert.That(replayed, Is.EqualTo(1));
        Assert.That(context.Texts.Select(text => text.Text), Is.EqualTo(["Forced"]));
    }

    [Test]
    public void BlockChartAndDropDownReplayTranslucentBackgroundOnceWithTheirContent()
    {
        var background = new RgbaColor(38, 72, 106, 128);
        var chart = new BarChart(10);
        chart.SetBars([new BarChartBar("Series", 7)]);
        SetBlockAppearance(chart, background);
        var choices = new DropDownList([new DropDownOption("Choice", "choice")], selectedIndex: 0);
        SetBlockAppearance(choices, background);
        var root = new UiRoot();
        root.AddChild(chart);
        root.AddChild(choices);
        var viewport = new LogicalBounds(0, 0, 240, 220);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        coordinator.Update(viewport);
        using ControlFrame frame = coordinator.Capture();

        var chartCapture = frame.DrawOrder.Single(item => ReferenceEquals(item.Origin, chart));
        var choiceCapture = frame.DrawOrder.Single(item => ReferenceEquals(item.Origin, choices));
        Assert.That(((BarChartDrawing)chartCapture.Drawing!).Background, Is.Null);
        Assert.That(((DropDownListDrawing)choiceCapture.Drawing!).BackgroundColor, Is.Null);
        var context = new RecordingContext();
        frame.Draw(context, viewport);

        Assert.That(context.Rounded.Count(item => item.Background == background), Is.EqualTo(2));
        Assert.That(context.Fills.Count(item => item.Colour == new RgbColor(background.R, background.G, background.B)), Is.Zero,
            "The shared rounded decoration owns each translucent face; content must not paint it again.");
        Assert.That(context.Texts.Select(item => item.Text), Does.Contain("Series"));
        Assert.That(context.Texts.Select(item => item.Text), Does.Contain("Choice"));
        BarChartDrawing chartDrawing = (BarChartDrawing)chartCapture.Drawing!;
        DropDownListDrawing choiceDrawing = (DropDownListDrawing)choiceCapture.Drawing!;
        LogicalBounds chartScope = new(chartCapture.Bounds.X + chartCapture.ContentBounds.X,
            chartCapture.Bounds.Y + chartCapture.ContentBounds.Y, chartCapture.ContentBounds.Width, chartCapture.ContentBounds.Height);
        LogicalBounds choiceScope = new(choiceCapture.Bounds.X + choiceCapture.ContentBounds.X,
            choiceCapture.Bounds.Y + choiceCapture.ContentBounds.Y, choiceCapture.ContentBounds.Width, choiceCapture.ContentBounds.Height);
        Assert.That(context.ScopedFills.Count(fill => fill.ScopeBounds == chartScope &&
            fill.Colour == new RgbColor(chartDrawing.SeriesColour.R, chartDrawing.SeriesColour.G, chartDrawing.SeriesColour.B) &&
            fill.Bounds.Width > 0 && fill.Bounds.Height > 0), Is.EqualTo(1),
            "The chart content scope must retain the captured bar series as well as its axis and label.");
        var dropdownArrow = context.ScopedFills.Where(fill => fill.ScopeBounds == choiceScope &&
                fill.Colour == new RgbColor(choiceDrawing.Foreground.R, choiceDrawing.Foreground.G, choiceDrawing.Foreground.B) &&
                fill.Bounds.X >= choiceCapture.ContentBounds.Width - 18 &&
                fill.Bounds.Y > 0 && fill.Bounds.Height == 1)
            .Select(fill => fill.Bounds).ToArray();
        Assert.That(dropdownArrow, Has.Length.EqualTo(4), "The dropdown content scope must retain all four arrow rows.");
        Assert.That(dropdownArrow.Select(fill => fill.Y), Is.EqualTo(
            Enumerable.Range(0, 4).Select(row => choiceCapture.ContentBounds.Height / 2d + (row - 1.5))));

        var legacyChart = (BarChartDrawing)chart.CaptureDrawing(new ControlDrawingCaptureContext(SeparateBlockDecoration: false));
        var legacyChoice = (DropDownListDrawing)choices.CaptureDrawing(new ControlDrawingCaptureContext(SeparateBlockDecoration: false));
        Assert.That(legacyChart.Background, Is.EqualTo(background));
        Assert.That(legacyChoice.BackgroundColor, Is.EqualTo(background));
        var legacyChartContext = new RecordingContext();
        legacyChart.Draw(legacyChartContext, chartCapture.ContentBounds.Width, chartCapture.ContentBounds.Height);
        var legacyChoiceContext = new RecordingContext();
        legacyChoice.Draw(legacyChoiceContext, choiceCapture.ContentBounds.Width, choiceCapture.ContentBounds.Height);

        Assert.That(legacyChartContext.RgbaFills.Where(fill => fill.Colour.A < byte.MaxValue).ToArray(), Is.EqualTo([(
            new LogicalBounds(0, 0, chartCapture.ContentBounds.Width, chartCapture.ContentBounds.Height), background)]));
        Assert.That(legacyChoiceContext.RgbaFills.Where(fill => fill.Colour.A < byte.MaxValue).ToArray(), Is.EqualTo([(
            new LogicalBounds(0, 0, choiceCapture.ContentBounds.Width, choiceCapture.ContentBounds.Height), background)]));
        Assert.That(legacyChartContext.Texts.Select(text => text.Text), Does.Contain("Series"));
        Assert.That(legacyChartContext.Fills.Count(fill => fill.Colour ==
            new RgbColor(legacyChart.SeriesColour.R, legacyChart.SeriesColour.G, legacyChart.SeriesColour.B) &&
            fill.Bounds.Width > 0 && fill.Bounds.Height > 0), Is.EqualTo(1));
        Assert.That(legacyChoiceContext.Texts.Select(text => text.Text), Does.Contain("Choice"));
        Assert.That(legacyChoiceContext.Fills.Count(fill => fill.Colour ==
            new RgbColor(legacyChoice.Foreground.R, legacyChoice.Foreground.G, legacyChoice.Foreground.B) &&
            fill.Bounds.X >= choiceCapture.ContentBounds.Width - 18 && fill.Bounds.Y > 0 && fill.Bounds.Height == 1),
            Is.EqualTo(4), "The legacy dropdown capture must retain each arrow row as well as its background and caption.");
    }

    [TestCase(255)]
    [TestCase(128)]
    [TestCase(0)]
    public void SplitterReplayPreservesBodyAlphaForLegacyAndSeparateDecorationModes(byte alpha)
    {
        var body = new RgbaColor(38, 72, 106, alpha);
        var gripInk = new RgbColor(81, 101, 121);
        using var root = new UiRoot();
        var split = new SplitContainer();
        root.AddChild(split);
        SplitterControl divider = split.Divider;
        divider.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)body);
        divider.LocalStyle.Set(StyleProperties.SplitterGripInk, gripInk);
        divider.LocalStyle.Set(StyleProperties.SplitterGripMarkLength, 4d);
        divider.LocalStyle.Set(StyleProperties.SplitterGripMarkThickness, 2d);
        divider.LocalStyle.Set(StyleProperties.SplitterGripMarkGap, 2d);
        Assert.That(new StyleResolver().Update(root), Is.True);
        Assert.That(divider.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> effectiveBody), Is.True);
        Assert.That(effectiveBody.Value, Is.EqualTo((RgbaColor?)body), "Style resolution retains the exact authored RGBA body.");

        static LogicalBounds[] GripBounds(RecordingContext context, RgbColor colour) => context.Fills
            .Where(fill => fill.Colour == colour)
            .Select(fill => fill.Bounds)
            .ToArray();

        var sharedContext = new RecordingContext();
        divider.CaptureDrawing(new ControlDrawingCaptureContext(SeparateBlockDecoration: false))
            .Draw(sharedContext, 8, 40);

        Assert.That(sharedContext.RgbaFills, Is.EqualTo([(
            new LogicalBounds(0, 0, 8, 40), body)]), "Legacy combined-body mode retains the RGBA body exactly once.");
        Assert.That(GripBounds(sharedContext, gripInk), Is.EqualTo(new[]
        {
            new LogicalBounds(3, 12, 2, 4),
            new LogicalBounds(3, 18, 2, 4),
            new LogicalBounds(3, 24, 2, 4)
        }));

        var separateContext = new RecordingContext();
        divider.CaptureDrawing(new ControlDrawingCaptureContext(SeparateBlockDecoration: true))
            .Draw(separateContext, 8, 40);

        Assert.That(separateContext.RgbaFills, Is.Empty,
            "An unfocused divider leaves its body to the separate block decoration at every alpha.");
        Assert.That(GripBounds(separateContext, gripInk), Is.EqualTo(new[]
        {
            new LogicalBounds(3, 12, 2, 4),
            new LogicalBounds(3, 18, 2, 4),
            new LogicalBounds(3, 24, 2, 4)
        }));
        Assert.That(separateContext.Fills.Any(fill => fill.Bounds == new LogicalBounds(0, 0, 8, 40)), Is.False,
            "The divider content does not repaint the separate body through its RGB overload.");

        var focusedContext = new RecordingContext();
        divider.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: true, SeparateBlockDecoration: true))
            .Draw(focusedContext, 8, 40);

        Assert.That(focusedContext.RgbaFills, Is.Empty,
            "Separate block decoration owns the focused divider body as well as its unfocused body.");
        Assert.That(focusedContext.Fills.Any(fill => fill.Bounds == new LogicalBounds(0, 0, 8, 40)), Is.False,
            "The focused divider content does not repaint the separate body through its RGB overload.");
        Assert.That(GripBounds(focusedContext, gripInk), Is.EqualTo(new[]
        {
            new LogicalBounds(3, 12, 2, 4),
            new LogicalBounds(3, 18, 2, 4),
            new LogicalBounds(3, 24, 2, 4)
        }));
    }

    [Test]
    public void FrameDecorationPrecedesControlContentWithinSeparateScopes()
    {
        var background = new RgbaColor(10, 20, 30, 255);
        var edge = new RgbaColor(1, 2, 3, 255);
        var content = new RgbaColor(4, 5, 6, 255);
        var decoration = new CapturedBoxDecoration(background, new(1, edge), new(0, null), new(1, edge), new(0, null));
        var frame = new ControlFrame([
            new CapturedControl(new RectangleDrawing(content), new LogicalBounds(4, 5, 20, 10), new LogicalBounds(0, 0, 20, 10), decoration, false, new LogicalBounds(4, 5, 20, 10))
        ]);
        var context = new RecordingContext();

        frame.Draw(context, new LogicalBounds(0, 0, 40, 30));

        Assert.That(context.Scopes.Select(scope => scope.Bounds), Is.EqualTo([
            new LogicalBounds(4, 5, 20, 10), new LogicalBounds(4, 5, 20, 10)]));
        Assert.That(context.Fills.Select(fill => fill.Colour), Is.EqualTo([
            new RgbColor(10, 20, 30), new RgbColor(edge.R, edge.G, edge.B),
            new RgbColor(edge.R, edge.G, edge.B), new RgbColor(content.R, content.G, content.B)]));
    }

    [Test]
    public void RoundedOutlineFallsBackToRoundedBoxesWhenSpecialisedContextIsAbsent()
    {
        var context = new RecordingContext();
        new RoundedOutlineDrawing(10, 8, 8, 6, 3, 4, 2, 1, 2, false, ForegroundInk).Draw(context, 20, 16);

        Assert.That(context.Rounded.Single().Bounds, Is.EqualTo(new LogicalBounds(2, 2, 16, 12)));
        Assert.That(context.Rounded.Single().BorderWidth, Is.EqualTo(2));
        Assert.That(context.Rounded.Single().BorderColour, Is.EqualTo(Ink));
    }

    [Test]
    public void TranslucentRoundedOutlinePaintsACurvedSampleOnce()
    {
        var context = new RecordingContext(pixelScale: 1);
        var colour = new RgbaColor(40, 80, 120, 128);
        new RoundedOutlineDrawing(10, 8, 8, 6, 3, 4, 2, 1, 2, false, colour).Draw(context, 20, 16);

        Assert.That(context.RgbaFills, Is.Not.Empty);
        Assert.That(context.RgbaFills.All(fill => fill.Colour.R == colour.R &&
            fill.Colour.G == colour.G && fill.Colour.B == colour.B && fill.Colour.A <= colour.A), Is.True);
        var curvedSample = context.RgbaFills.Where(fill =>
            3.5 >= fill.Bounds.X && 3.5 < fill.Bounds.Right &&
            2.5 >= fill.Bounds.Y && 2.5 < fill.Bounds.Bottom && fill.Colour.A > 0).ToArray();
        Assert.That(curvedSample, Has.Length.EqualTo(1),
            "A translucent curved outline sample is submitted once, so the renderer composites it once.");
    }

    [Test]
    public void VeryLargeTranslucentOutlineBoundsStayInsideTheDrawingSurface()
    {
        var context = new RecordingContext(pixelScale: 1);
        var colour = new RgbaColor(40, 80, 120, 128);
        var drawing = new RoundedOutlineDrawing(10, 8, 1e10, 1e10, 4, 1, 1, 1,
            2, true, colour);

        Assert.DoesNotThrow(() => drawing.Draw(context, 20, 16));
        Assert.That(context.RgbaFills, Is.Not.Empty);
        Assert.That(context.RgbaFills.All(fill => fill.Bounds.X >= 0 && fill.Bounds.Y >= 0 &&
            fill.Bounds.Right <= 20 && fill.Bounds.Bottom <= 16), Is.True);
    }

    [Test]
    public void BarChartKeepsZeroLabelUsesFixedScaleAndCapturedSeriesSnapshot()
    {
        var chart = new BarChart(10);
        chart.SetBars([
            new BarChartBar("Zero", 0),
            new BarChartBar("Half", 5),
            new BarChartBar("Full", 10)
        ]);
        ControlDrawing oldCapture = chart.CaptureDrawing();
        chart.SetBars([new BarChartBar("Replacement", 2)]);
        ControlDrawing newCapture = chart.CaptureDrawing();
        var oldContext = new RecordingContext();
        var newContext = new RecordingContext();

        oldCapture.Draw(oldContext, 300, 200);
        newCapture.Draw(newContext, 300, 200);

        RgbColor series = new(37, 99, 235);
        var bars = oldContext.Fills.Where(fill => fill.Colour == series).Select(fill => fill.Bounds).ToArray();
        Assert.That(oldContext.Texts.Select(text => text.Text), Is.EqualTo(["0", "Zero", "5", "Half", "10", "Full"]));
        Assert.That(bars, Has.Length.EqualTo(2));
        Assert.That(bars[0].Bottom, Is.EqualTo(bars[1].Bottom));
        Assert.That(bars[0].Height, Is.EqualTo(bars[1].Height / 2).Within(0.001));
        Assert.That(newContext.Texts.Select(text => text.Text), Is.EqualTo(["2", "Replacement"]));
        Assert.That(newContext.Fills.Count(fill => fill.Colour == series), Is.EqualTo(1));

        var authoredChart = new BarChart(10);
        authoredChart.SetBars([new BarChartBar("Authored", 5)]);
        var authoredColour = new RgbaColor(19, 201, 111, 255);
        authoredChart.LocalStyle.Set(StyleProperties.Color, authoredColour);
        var root = new UiRoot();
        root.AddChild(authoredChart);
        Assert.That(new StyleResolver().Update(root), Is.True);
        var authoredContext = new RecordingContext();
        authoredChart.CaptureDrawing().Draw(authoredContext, 300, 200);

        Assert.That(authoredContext.Fills.Count(fill => fill.Colour ==
            new RgbColor(authoredColour.R, authoredColour.G, authoredColour.B)), Is.EqualTo(1));
    }

    [Test]
    public void BarChartAuthorColoursAndMetricsCaptureIndependentlyAndResetToStock()
    {
        var chart = new BarChart(10);
        chart.SetBars([new BarChartBar("Half", 5), new BarChartBar("Full", 10)]);
        chart.AddClass("owner-paint-chart");
        chart.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        chart.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        chart.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        root.AddChild(chart);
        using var coordinator = new ControlCoordinator(root, static () => { }, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 140, 100);
        coordinator.Update(viewport);
        using ControlFrame stockFrame = coordinator.Capture();
        var stock = (BarChartDrawing)stockFrame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, chart)).Drawing!;

        RgbColor axis = new(133, 27, 49);
        RgbColor labels = new(29, 91, 143);
        RgbColor series = new(39, 157, 101);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".owner-paint-chart",
            new StyleDeclaration<RgbColor>(StyleProperties.BarChartAxisInk, StyleValue<RgbColor>.From(axis)),
            new StyleDeclaration<RgbColor?>(StyleProperties.BarChartLabelInk, StyleValue<RgbColor?>.From(labels)),
            new StyleDeclaration<RgbColor?>(StyleProperties.BarChartSeriesInk, StyleValue<RgbColor?>.From(series)),
            new StyleDeclaration<double>(StyleProperties.BarChartAxisThickness, StyleValue<double>.From(2)),
            new StyleDeclaration<double>(StyleProperties.BarChartValueBand, StyleValue<double>.From(14)),
            new StyleDeclaration<double>(StyleProperties.BarChartLabelBand, StyleValue<double>.From(16)),
            new StyleDeclaration<double>(StyleProperties.BarChartBandGap, StyleValue<double>.From(3)),
            new StyleDeclaration<double>(StyleProperties.BarChartBarInset, StyleValue<double>.From(4)))])]);
        coordinator.Update(viewport);
        using ControlFrame authoredFrame = coordinator.Capture();
        BarChartDrawing authored = (BarChartDrawing)authoredFrame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, chart)).Drawing!;
        Assert.That(chart.TryGetEffectiveStyle(StyleProperties.BarChartAxisInk, out EffectiveStyle<RgbColor> axisStyle), Is.True);
        Assert.That(axisStyle.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(chart.TryGetEffectiveStyle(StyleProperties.BarChartLabelInk, out EffectiveStyle<RgbColor?> labelStyle), Is.True);
        Assert.That(labelStyle.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(chart.TryGetEffectiveStyle(StyleProperties.BarChartSeriesInk, out EffectiveStyle<RgbColor?> seriesStyle), Is.True);
        Assert.That(seriesStyle.Source.Origin, Is.EqualTo(StyleOrigin.Author));
        Assert.That(authored.AxisColour, Is.EqualTo(axis));
        Assert.That(authored.Foreground, Is.EqualTo(new RgbaColor(labels.R, labels.G, labels.B, 255)));
        Assert.That(authored.SeriesColour, Is.EqualTo(new RgbaColor(series.R, series.G, series.B, 255)));
        Assert.That(authored.AxisThickness, Is.EqualTo(2));
        Assert.That(authored.ValueBandMaximum, Is.EqualTo(14));
        Assert.That(authored.LabelBandMaximum, Is.EqualTo(16));
        Assert.That(authored.BandGapMaximum, Is.EqualTo(3));
        Assert.That(authored.BarInsetMaximum, Is.EqualTo(4));
        var context = new RecordingContext();
        authored.Draw(context, 120, 80);
        Assert.That(context.Fills, Does.Contain((new LogicalBounds(0, 61, 120, 2), axis)));
        Assert.That(context.Fills.Where(fill => fill.Colour == series).Select(fill => fill.Bounds), Is.EqualTo(new[]
        {
            new LogicalBounds(4, 39, 52, 22), new LogicalBounds(64, 17, 52, 44)
        }));
        Assert.That(context.Texts.Select(text => text.Text), Is.EqualTo(["5", "Half", "10", "Full"]));

        root.SetStyleSheets([]);
        coordinator.Update(viewport);
        using ControlFrame resetFrame = coordinator.Capture();
        var reset = (BarChartDrawing)resetFrame.DrawOrder.Single(entry => ReferenceEquals(entry.Origin, chart)).Drawing!;
        Assert.That(reset.AxisColour, Is.EqualTo(stock.AxisColour));
        Assert.That(reset.Foreground, Is.EqualTo(stock.Foreground));
        Assert.That(reset.SeriesColour, Is.EqualTo(stock.SeriesColour));
        Assert.That(reset.AxisThickness, Is.EqualTo(stock.AxisThickness));
        Assert.That(reset.ValueBandMaximum, Is.EqualTo(stock.ValueBandMaximum));
        Assert.That(reset.LabelBandMaximum, Is.EqualTo(stock.LabelBandMaximum));
        Assert.That(reset.BandGapMaximum, Is.EqualTo(stock.BandGapMaximum));
        Assert.That(reset.BarInsetMaximum, Is.EqualTo(stock.BarInsetMaximum));
        Assert.That(authored.AxisColour, Is.EqualTo(axis));
        Assert.That(authored.Foreground, Is.EqualTo(new RgbaColor(labels.R, labels.G, labels.B, 255)));
        Assert.That(authored.SeriesColour, Is.EqualTo(new RgbaColor(series.R, series.G, series.B, 255)));
    }

    [Test]
    public void BarChartRejectsSupersededOuterEnumerationWithoutReplacingInnerBars()
    {
        var chart = new BarChart(10);
        var winner = new BarChartBar("Winner", 7);
        IEnumerable<BarChartBar> Outer()
        {
            yield return new BarChartBar("Before re-entry", 2);
            chart.SetBars([winner]);
            yield return new BarChartBar("Stale outer", 9);
        }

        Assert.That(() => chart.SetBars(Outer()), Throws.TypeOf<InvalidOperationException>());

        Assert.That(chart.Bars, Is.EqualTo(new[] { winner }));
    }

    [Test]
    public void XpSliderCaptureKeepsRangeEdgeWinnersAcrossAuthorInlineLocalAndReset()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
        var slider = new Slider { Value = 50 };
        slider.AddClass("range-edge");
        root.AddChild(slider);
        var resolver = new StyleResolver();

        resolver.Update(root);
        SliderDrawing stock = (SliderDrawing)slider.CaptureDrawing();
        Assert.That(stock.TrackTopEdgeColor, Is.EqualTo(new RgbColor(127, 157, 185)));
        Assert.That(stock.TrackBottomEdgeColor, Is.EqualTo(RgbColor.White));
        var stockInk = Draw(stock, 100, 24);
        Assert.That(stockInk.Fills, Does.Contain((new LogicalBounds(8, 10, 84, 1), new RgbColor(127, 157, 185))));
        Assert.That(stockInk.Fills, Does.Contain((new LogicalBounds(8, 13, 84, 1), RgbColor.White)));

        root.SetStyleSheets([new StyleSheet([
            new StyleRule(".range-edge", new StyleDeclaration<RgbColor>(StyleProperties.SliderTrackTopEdgeColor,
                StyleValue<RgbColor>.From(new RgbColor(12, 34, 56))))])]);
        resolver.Update(root);
        SliderDrawing authoredTop = (SliderDrawing)slider.CaptureDrawing();
        Assert.That(authoredTop.TrackTopEdgeColor, Is.EqualTo(new RgbColor(12, 34, 56)));
        Assert.That(authoredTop.TrackBottomEdgeColor, Is.EqualTo(RgbColor.White));

        slider.InlineStyle.Set(StyleProperties.SliderTrackBottomEdgeColor,
            StyleValue<RgbColor>.From(new RgbColor(90, 80, 70)));
        resolver.Update(root);
        SliderDrawing inlineBottom = (SliderDrawing)slider.CaptureDrawing();
        Assert.That(inlineBottom.TrackTopEdgeColor, Is.EqualTo(new RgbColor(12, 34, 56)));
        Assert.That(inlineBottom.TrackBottomEdgeColor, Is.EqualTo(new RgbColor(90, 80, 70)));

        slider.LocalStyle.Set(StyleProperties.SliderTrackColor, new RgbColor(7, 17, 27));
        slider.LocalStyle.Set(StyleProperties.Color, new RgbaColor(31, 41, 51, 255));
        slider.LocalStyle.Set(StyleProperties.SliderTrackTopEdgeColor, new RgbColor(61, 71, 81));
        resolver.Update(root);
        SliderDrawing localTrack = (SliderDrawing)slider.CaptureDrawing();
        Assert.That(localTrack.TrackColor, Is.EqualTo(new RgbColor(7, 17, 27)));
        Assert.That(localTrack.Foreground, Is.EqualTo(new RgbaColor(31, 41, 51, 255)));
        Assert.That(localTrack.TrackTopEdgeColor, Is.EqualTo(new RgbColor(61, 71, 81)));
        Assert.That(localTrack.TrackBottomEdgeColor, Is.EqualTo(new RgbColor(90, 80, 70)));
        Assert.That(localTrack.CompiledFace?.BackgroundImage, Is.Not.Null,
            "Local Slider colours and edge winners do not suppress the supplied XP thumb image.");
        Assert.That(Draw(localTrack, 100, 24).Fills,
            Does.Contain((new LogicalBounds(8, 10, 84, 1), new RgbColor(61, 71, 81))));

        slider.LocalStyle.Clear(StyleProperties.SliderTrackColor);
        slider.LocalStyle.Clear(StyleProperties.Color);
        Assert.That(slider.InlineStyle.Clear(StyleProperties.SliderTrackBottomEdgeColor), Is.True);
        slider.LocalStyle.Clear(StyleProperties.SliderTrackTopEdgeColor);
        root.SetStyleSheets([]);
        resolver.Update(root);
        SliderDrawing reset = (SliderDrawing)slider.CaptureDrawing();
        Assert.That(reset.TrackTopEdgeColor, Is.EqualTo(new RgbColor(127, 157, 185)));
        Assert.That(reset.TrackBottomEdgeColor, Is.EqualTo(RgbColor.White));
        Assert.That(reset.TrackColor, Is.EqualTo(new RgbColor(127, 157, 185)));
        Assert.That(reset.CompiledFace?.BackgroundImage, Is.Not.Null);
        Assert.That(Draw(reset, 100, 24).Fills, Does.Contain((new LogicalBounds(8, 10, 84, 1), new RgbColor(127, 157, 185))));
        Assert.That(Draw(reset, 100, 24).Fills, Does.Contain((new LogicalBounds(8, 13, 84, 1), RgbColor.White)));
        Assert.That(stock.TrackTopEdgeColor, Is.EqualTo(new RgbColor(127, 157, 185)));
        Assert.That(stock.TrackBottomEdgeColor, Is.EqualTo(RgbColor.White));

        root.SetStyleSheets([new StyleSheet([new StyleRule(".range-edge",
            new StyleDeclaration<RgbColor>(StyleProperties.SliderTrackTopEdgeColor, StyleValue<RgbColor>.Initial))])]);
        resolver.Update(root);
        SliderDrawing typedInitial = (SliderDrawing)slider.CaptureDrawing();
        Assert.That(typedInitial.TrackTopEdgeColor, Is.EqualTo(StyleProperties.SliderTrackTopEdgeColor.InitialValue));
        Assert.That(typedInitial.TrackBottomEdgeColor, Is.EqualTo(RgbColor.White));
        slider.LocalStyle.Clear(StyleProperties.SliderTrackTopEdgeColor);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".range-edge",
            Deferred("-gubb-slider-track-top-edge-color", "var(--missing, initial)"))])]);
        resolver.Update(root);
        SliderDrawing deferredInitial = (SliderDrawing)slider.CaptureDrawing();
        Assert.That(deferredInitial.TrackTopEdgeColor, Is.EqualTo(typedInitial.TrackTopEdgeColor));
        Assert.That(deferredInitial.TrackBottomEdgeColor, Is.EqualTo(typedInitial.TrackBottomEdgeColor));
        root.SetStyleSheets([]);
        resolver.Update(root);
        Assert.That(((SliderDrawing)slider.CaptureDrawing()).TrackTopEdgeColor, Is.EqualTo(reset.TrackTopEdgeColor));
        var retainedStockInk = Draw(stock, 100, 24);
        Assert.That(retainedStockInk.Fills, Is.EqualTo(stockInk.Fills));

        static object Deferred(string key, string value) => CompiledUiRegistry.CreateDefault().MakeDeclaration(
            new CompiledStyleValue(key, StyleKeyword.Value, CompiledValue.From(value),
                DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand));

        static RecordingContext Draw(ControlDrawing drawing, double width, double height)
        {
            var context = new RecordingContext();
            drawing.Draw(context, width, height);
            return context;
        }
    }

    [Test]
    public void ComboBoxArrowAndClosedDropDownKeepIndependentDisclosureMetrics()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
        var combo = new ComboBox(["Alpha"], "Alpha");
        var dropDown = new DropDownList([new DropDownOption("ABC", "a")], selectedIndex: 0);
        root.AddChild(combo);
        root.AddChild(dropDown);
        var resolver = new StyleResolver();
        resolver.Update(root);

        ButtonDrawing arrow = (ButtonDrawing)combo.Arrow.CaptureDrawing();
        Assert.That(arrow.UsesButtonArtwork, Is.True);
        Assert.That(arrow.ButtonArtworkImage, Is.Not.Null);
        Assert.That(arrow.ButtonArtworkExtent, Is.EqualTo((16d, 16d)));
        combo.Arrow.LocalStyle.Set(StyleProperties.Color, new RgbaColor(12, 34, 56, 255));
        resolver.Update(root);
        ButtonDrawing tinted = (ButtonDrawing)combo.Arrow.CaptureDrawing();
        Assert.That(tinted.ButtonArtworkImage, Is.Not.Null);
        DecodedRasterImage tintedPixels = ResolveRaster(tinted.ButtonArtworkImage, 16, 16);
        Assert.That(tintedPixels.Width, Is.EqualTo(16));
        Assert.That(tintedPixels.Height, Is.EqualTo(16));
        Assert.That(tintedPixels.RgbaPixels.ToArray().Where((_, index) => index % 4 == 3).Any(alpha => alpha != 0), Is.True);
        Assert.That(tintedPixels.RgbaPixels.ToArray()
            .Chunk(4).Where(pixel => pixel[3] != 0).All(pixel => pixel[0] == 12 && pixel[1] == 34 && pixel[2] == 56), Is.True);

        var arrowContext = new RecordingContext { SupportsRasterImages = true };
        tinted.Draw(arrowContext, 20, 20);
        Assert.That(arrowContext.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(2, 2, 16, 16)));

        root.SetStyleSheets([new StyleSheet([new StyleRule(".stepper-button",
            new StyleDeclaration<CssArtworkImage?>(StyleProperties.ButtonArtworkImage,
                StyleValue<CssArtworkImage?>.Initial))])]);
        resolver.Update(root);
        ButtonDrawing initialArrow = (ButtonDrawing)combo.Arrow.CaptureDrawing();
        Assert.That(initialArrow.UsesButtonArtwork, Is.True);
        Assert.That(initialArrow.ButtonArtworkImage, Is.Null);
        var initialContext = new RecordingContext { SupportsRasterImages = true };
        initialArrow.Draw(initialContext, 20, 20);
        Assert.That(initialContext.Images, Is.Empty);
        Assert.That(initialContext.Texts, Is.Empty);
        combo.Arrow.LocalStyle.Clear(StyleProperties.Color);
        root.SetStyleSheets([]);
        resolver.Update(root);
        root.SetStyleSheets([new StyleSheet([new StyleRule(".stepper-button",
            Deferred("-gubb-button-artwork-image", "var(--missing, initial)"))])]);
        resolver.Update(root);
        ButtonDrawing deferredArrow = (ButtonDrawing)combo.Arrow.CaptureDrawing();
        Assert.That(deferredArrow.UsesButtonArtwork, Is.True);
        Assert.That(deferredArrow.ButtonArtworkImage, Is.Null);
        var deferredContext = new RecordingContext { SupportsRasterImages = true };
        deferredArrow.Draw(deferredContext, 20, 20);
        Assert.That(deferredContext.Images, Is.Empty);
        Assert.That(deferredContext.Texts, Is.Empty);
        combo.Arrow.LocalStyle.Clear(StyleProperties.ButtonArtworkImage);
        root.SetStyleSheets([]);
        resolver.Update(root);
        Assert.That(((ButtonDrawing)combo.Arrow.CaptureDrawing()).ButtonArtworkExtent, Is.EqualTo((16d, 16d)));

        ContentMeasurement defaultMeasurement = dropDown.MeasureContent(new ContentMeasurementContext(null, MeasureText), 100);
        Assert.That(defaultMeasurement.MinContentWidth, Is.EqualTo(60));
        DropDownListDrawing defaultDrawing = (DropDownListDrawing)dropDown.CaptureDrawing();
        var defaultContext = new RecordingContext();
        defaultDrawing.Draw(defaultContext, 100, 24);
        Assert.That(defaultContext.Texts.Single().Bounds, Is.EqualTo(new LogicalBounds(6, 1, 64, 22)));
        Assert.That(defaultContext.Fills.Where(fill => fill.Bounds.Height == 1 && fill.Bounds.X > 80 &&
            fill.Bounds.Width <= 7 && fill.Bounds.Right < 99).Select(fill => fill.Bounds),
            Is.EqualTo([new LogicalBounds(82.5, 10.5, 7, 1), new LogicalBounds(83.5, 11.5, 5, 1),
                new LogicalBounds(84.5, 12.5, 3, 1), new LogicalBounds(85.5, 13.5, 1, 1)]));

        dropDown.LocalStyle.Set(StyleProperties.DropDownArrowWidth, 18d);
        dropDown.LocalStyle.Set(StyleProperties.DropDownTextLeadingInset, 3d);
        dropDown.LocalStyle.Set(StyleProperties.DropDownTextTrailingReserve, 5d);
        resolver.Update(root);
        ContentMeasurement customMeasurement = dropDown.MeasureContent(new ContentMeasurementContext(null, MeasureText), 100);
        Assert.That(customMeasurement.MinContentWidth, Is.EqualTo(50));
        DropDownListDrawing customDrawing = (DropDownListDrawing)dropDown.CaptureDrawing();
        var customContext = new RecordingContext();
        customDrawing.Draw(customContext, 100, 24);
        Assert.That(customContext.Texts.Single().Bounds, Is.EqualTo(new LogicalBounds(3, 1, 74, 22)));
        Assert.That(customContext.Fills.Where(fill => fill.Bounds.Height == 1 && fill.Bounds.X > 85 &&
            fill.Bounds.Width <= 7 && fill.Bounds.Right < 99).Select(fill => fill.Bounds),
            Is.EqualTo([new LogicalBounds(87.5, 10.5, 7, 1), new LogicalBounds(88.5, 11.5, 5, 1),
                new LogicalBounds(89.5, 12.5, 3, 1), new LogicalBounds(90.5, 13.5, 1, 1)]));
        Assert.That(defaultDrawing.Caption, Is.EqualTo("ABC"));
        Assert.That(defaultDrawing.ArrowWidth, Is.EqualTo(28));
        var retainedDefault = new RecordingContext();
        defaultDrawing.Draw(retainedDefault, 100, 24);
        Assert.That(retainedDefault.Texts.Single().Bounds, Is.EqualTo(new LogicalBounds(6, 1, 64, 22)));
        Assert.That(retainedDefault.Fills.Where(fill => fill.Bounds.Height == 1 && fill.Bounds.X > 80 &&
            fill.Bounds.Width <= 7 && fill.Bounds.Right < 99).Select(fill => fill.Bounds),
            Is.EqualTo([new LogicalBounds(82.5, 10.5, 7, 1), new LogicalBounds(83.5, 11.5, 5, 1),
                new LogicalBounds(84.5, 12.5, 3, 1), new LogicalBounds(85.5, 13.5, 1, 1)]));
        dropDown.LocalStyle.Clear(StyleProperties.DropDownArrowWidth);
        dropDown.LocalStyle.Clear(StyleProperties.DropDownTextLeadingInset);
        dropDown.LocalStyle.Clear(StyleProperties.DropDownTextTrailingReserve);
        resolver.Update(root);
        Assert.That(dropDown.MeasureContent(new ContentMeasurementContext(null, MeasureText), 100).MinContentWidth,
            Is.EqualTo(60));

        static object Deferred(string key, string value) => CompiledUiRegistry.CreateDefault().MakeDeclaration(
            new CompiledStyleValue(key, StyleKeyword.Value, CompiledValue.From(value),
                DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand));
    }

    [Test]
    public void TreeViewDisclosureImageCanBeAuthorSuppressedAndResetWithoutChangingOldCapture()
    {
        using var root = new UiRoot();
        root.SetThemeStyleSheets([]);
        var parent = new TreeNode("Parent", "parent");
        parent.AddNode(new TreeNode("Child", "child"));
        Assert.That(parent.Nodes, Has.Count.EqualTo(1));
        var tree = new TreeView();
        tree.AddNode(parent);
        root.AddChild(tree);
        var resolver = new StyleResolver();
        resolver.Update(root);

        Button disclosure = Descendants(tree).OfType<Button>().Single(button =>
            button.Classes.Contains("tree-disclosure", StringComparer.Ordinal) && button.Caption == "▸");
        Assert.That(disclosure.Caption, Is.EqualTo("▸"));
        ButtonDrawing stock = (ButtonDrawing)disclosure.CaptureDrawing();
        Assert.That(stock.UsesButtonArtwork, Is.True);
        Assert.That(stock.ButtonArtworkImage, Is.Not.Null);
        Assert.That(stock.ButtonArtworkImage!.Value.Source, Is.TypeOf<SvgImage>());
        DecodedRasterImage stockImage = ResolveRaster(stock.ButtonArtworkImage, 16, 16);
        Assert.That(stockImage.Width, Is.EqualTo(16));
        Assert.That(stockImage.Height, Is.EqualTo(16));
        byte[] stockPixels = stockImage.RgbaPixels.ToArray();
        RgbColor[] visibleStockColours = Enumerable.Range(0, stockPixels.Length / 4)
            .Where(index => stockPixels[index * 4 + 3] != 0)
            .Select(index => new RgbColor(stockPixels[index * 4], stockPixels[index * 4 + 1], stockPixels[index * 4 + 2]))
            .Distinct().ToArray();
        Assert.That(visibleStockColours, Is.EqualTo([new RgbColor(190, 211, 222)]),
            "The stock disclosure SVG is tinted with the framework's documented #bed3de foreground.");
        var stockContext = new RecordingContext { SupportsRasterImages = true };
        stock.Draw(stockContext, 16, 21);
        DecodedRasterImage drawnStockImage = stockContext.Images.Single().Source;
        Assert.That(drawnStockImage.Width, Is.EqualTo(16));
        Assert.That(drawnStockImage.Height, Is.EqualTo(16));
        Assert.That(drawnStockImage.RgbaPixels.ToArray(), Is.EqualTo(stockPixels),
            "Drawing the captured disclosure uses the same 16x16 pixels as the direct resolution.");

        parent.IsExpanded = true;
        resolver.Update(root);
        ButtonDrawing expanded = (ButtonDrawing)disclosure.CaptureDrawing();
        Assert.That(expanded.ButtonArtworkImage, Is.Not.Null);
        Assert.That(expanded.ButtonArtworkImage!.Value.Source, Is.TypeOf<SvgImage>());
        DecodedRasterImage expandedImage = ResolveRaster(expanded.ButtonArtworkImage, 16, 16);
        Assert.That(VisibleSize(stockImage).Height, Is.GreaterThan(VisibleSize(stockImage).Width),
            "The collapsed disclosure has a vertically oriented right-pointing chevron.");
        Assert.That(VisibleSize(expandedImage).Width, Is.GreaterThan(VisibleSize(expandedImage).Height),
            "The expanded disclosure uses a horizontal down-pointing chevron.");
        parent.IsExpanded = false;
        resolver.Update(root);

        root.SetStyleSheets([new StyleSheet([new StyleRule(".tree-disclosure",
            new StyleDeclaration<CssArtworkImage?>(StyleProperties.ButtonArtworkImage,
                StyleValue<CssArtworkImage?>.Initial))])]);
        resolver.Update(root);
        ButtonDrawing suppressed = (ButtonDrawing)disclosure.CaptureDrawing();
        Assert.That(suppressed.UsesButtonArtwork, Is.True);
        Assert.That(suppressed.ButtonArtworkImage, Is.Null);
        var suppressedContext = new RecordingContext { SupportsRasterImages = true };
        suppressed.Draw(suppressedContext, 16, 21);
        Assert.That(suppressedContext.Images, Is.Empty,
            "An author initial value suppresses the image; this does not assert that the disclosure button has no text caption.");

        root.SetStyleSheets([]);
        resolver.Update(root);
        ButtonDrawing reset = (ButtonDrawing)disclosure.CaptureDrawing();
        Assert.That(reset.UsesButtonArtwork, Is.True);
        Assert.That(reset.ButtonArtworkImage, Is.Not.Null);
        DecodedRasterImage resetImage = ResolveRaster(reset.ButtonArtworkImage, 16, 16);
        Assert.That(resetImage.Width, Is.EqualTo(16));
        Assert.That(resetImage.Height, Is.EqualTo(16));
        Assert.That(resetImage.RgbaPixels.ToArray(), Is.EqualTo(stockPixels));
        Assert.That(ResolveRaster(stock.ButtonArtworkImage, 16, 16).RgbaPixels.ToArray(), Is.EqualTo(stockPixels),
            "Later style publication must not mutate the earlier captured stock image.");

        static (int Width, int Height) VisibleSize(DecodedRasterImage image)
        {
            byte[] pixels = image.RgbaPixels.ToArray();
            int minimumX = image.Width;
            int minimumY = image.Height;
            int maximumX = -1;
            int maximumY = -1;
            for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
            {
                if (pixels[(y * image.Width + x) * 4 + 3] == 0) continue;
                minimumX = Math.Min(minimumX, x);
                minimumY = Math.Min(minimumY, y);
                maximumX = Math.Max(maximumX, x);
                maximumY = Math.Max(maximumY, y);
            }
            return (maximumX - minimumX + 1, maximumY - minimumY + 1);
        }

        static IEnumerable<UiNode> Descendants(UiNode node)
        {
            yield return node;
            foreach (UiNode child in node.Children)
                foreach (UiNode descendant in Descendants(child)) yield return descendant;
        }
    }

    [Test]
    public void XpTextEditorCaptureKeepsNearAndFarEdgesAcrossFocusAndAuthorReset()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([SuppliedThemes.WindowsXpBlue]);
        var editor = new TextEditor();
        root.AddChild(editor);
        var resolver = new StyleResolver();
        resolver.Update(root);

        TextEditorDrawing idle = (TextEditorDrawing)editor.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: false));
        Assert.That(idle.FrameColor, Is.EqualTo(new RgbColor(127, 157, 185)));
        Assert.That(idle.FarEdgeColor, Is.EqualTo(new RgbColor(219, 228, 235)));
        AssertEditorFrame(idle, new RgbColor(127, 157, 185), new RgbColor(219, 228, 235));
        var idleContext = new RecordingContext(allowTextEditor: true);
        idle.Draw(idleContext, 100, 40);

        editor.SetInteractionState(focused: true);
        resolver.Update(root);
        TextEditorDrawing focused = (TextEditorDrawing)editor.CaptureDrawing(new ControlDrawingCaptureContext(HasFocus: true));
        Assert.That(focused.FrameColor, Is.EqualTo(new RgbColor(49, 106, 197)));
        Assert.That(focused.FarEdgeColor, Is.EqualTo(new RgbColor(197, 213, 239)));
        AssertEditorFrame(focused, new RgbColor(49, 106, 197), new RgbColor(197, 213, 239));

        editor.SetInteractionState(focused: false);
        editor.IsEnabled = false;
        resolver.Update(root);
        TextEditorDrawing disabled = (TextEditorDrawing)editor.CaptureDrawing();
        Assert.That(disabled.FrameColor, Is.EqualTo(new RgbColor(172, 168, 153)));
        Assert.That(disabled.FarEdgeColor, Is.EqualTo(new RgbColor(232, 231, 226)));
        AssertEditorFrame(disabled, new RgbColor(172, 168, 153), new RgbColor(232, 231, 226));

        editor.IsEnabled = true;
        editor.LocalStyle.Set(StyleProperties.TextEditorFrameColor, new RgbColor(12, 34, 56));
        resolver.Update(root);
        TextEditorDrawing authoredPrimary = (TextEditorDrawing)editor.CaptureDrawing();
        Assert.That(authoredPrimary.FrameColor, Is.EqualTo(new RgbColor(12, 34, 56)));
        Assert.That(authoredPrimary.FarEdgeColor, Is.Null);
        editor.LocalStyle.Set(StyleProperties.TextEditorFarEdgeColor, new RgbColor(90, 80, 70));
        resolver.Update(root);
        TextEditorDrawing authoredFar = (TextEditorDrawing)editor.CaptureDrawing();
        Assert.That(authoredFar.FarEdgeColor, Is.EqualTo(new RgbColor(90, 80, 70)));
        AssertEditorFrame(authoredFar, new RgbColor(12, 34, 56), new RgbColor(90, 80, 70));

        editor.LocalStyle.Clear(StyleProperties.TextEditorFrameColor);
        editor.LocalStyle.Clear(StyleProperties.TextEditorFarEdgeColor);
        resolver.Update(root);
        TextEditorDrawing reset = (TextEditorDrawing)editor.CaptureDrawing();
        Assert.That(reset.FrameColor, Is.EqualTo(idle.FrameColor));
        Assert.That(reset.FarEdgeColor, Is.EqualTo(idle.FarEdgeColor));
        Assert.That(idle.FrameColor, Is.EqualTo(new RgbColor(127, 157, 185)));
        Assert.That(idle.FarEdgeColor, Is.EqualTo(new RgbColor(219, 228, 235)));
        var retainedIdleContext = new RecordingContext(allowTextEditor: true);
        idle.Draw(retainedIdleContext, 100, 40);
        Assert.That(retainedIdleContext.Fills, Is.EqualTo(idleContext.Fills));

        static void AssertEditorFrame(TextEditorDrawing drawing, RgbColor near, RgbColor far)
        {
            var context = new RecordingContext(allowTextEditor: true);
            drawing.Draw(context, 100, 40);
            Assert.That(context.Fills, Does.Contain((new LogicalBounds(0, 0, 100, 1), near)));
            Assert.That(context.Fills, Does.Contain((new LogicalBounds(0, 1, 1, 38), near)));
            Assert.That(context.Fills, Does.Contain((new LogicalBounds(0, 39, 100, 1), far)));
            Assert.That(context.Fills, Does.Contain((new LogicalBounds(99, 1, 1, 38), far)));
        }
    }

    [Test]
    public void SuppliedThemesGiveTextEditorRoundedFramesAndDarkRestingInk()
    {
        var root = new UiRoot();
        var editor = new TextEditor();
        root.AddChild(editor);
        var resolver = new StyleResolver();
        var editorBounds = new LogicalBounds(0, 0, 100, 40);
        var layoutBox = new LayoutBox(editorBounds, editorBounds, editorBounds, editorBounds);

        root.SetThemeStyleSheets([SuppliedThemes.GubbLight]);
        resolver.Update(root);
        DrawingSurfaceCapture lightSurface = editor.CaptureDrawingSurface(layoutBox)!.Value;
        Assert.That(lightSurface.ContentContour!.Value.TopLeft, Is.EqualTo(new RoundedCornerRadii(4, 4)));

        root.SetThemeStyleSheets([SuppliedThemes.GubbDark]);
        resolver.Update(root);
        DrawingSurfaceCapture darkSurface = editor.CaptureDrawingSurface(layoutBox)!.Value;
        Assert.That(darkSurface.ContentContour!.Value.TopLeft, Is.EqualTo(new RoundedCornerRadii(7, 7)));

        TextEditorDrawing resting = (TextEditorDrawing)editor.CaptureDrawing();
        Assert.That(resting.FrameColor, Is.EqualTo(new RgbColor(82, 103, 119)));

        editor.SetInteractionState(focused: true);
        resolver.Update(root);
        TextEditorDrawing focused = (TextEditorDrawing)editor.CaptureDrawing(
            new ControlDrawingCaptureContext(HasFocus: true));
        Assert.That(focused.FrameColor, Is.EqualTo(new RgbColor(240, 198, 170)));
    }

    [Test]
    public void FocusedTextEditorDrawKeepsCaretWidthAtBothViewportBoundaries()
    {
        const string text = "abcdefghijklmnop";
        const int anchor = 3;
        const int caret = 5;
        const double caretWidth = 2;
        const double viewportWidth = 40;
        var positions = new[] { (ScrollX: 51d, Width: 0d), (ScrollX: 50d, Width: caretWidth),
            (ScrollX: 30d, Width: caretWidth), (ScrollX: 10d, Width: caretWidth), (ScrollX: 9d, Width: 0d) };

        foreach ((double drawingScrollX, double expectedCaretWidth) in positions)
        {
            var boundaries = Enumerable.Range(0, text.Length + 1).ToArray();
            double[] logicalPositions = Enumerable.Range(0, text.Length + 1).Select(index => index * 10d).ToArray();
            var line = new TextEditorLineGeometry(0, text.Length, text.Length, 10, 160,
                boundaries, logicalPositions, []);
            var geometry = new TextEditorGeometry(14, 18, 8, [line]);
            var drawing = new TextEditorDrawing(text, anchor, caret, true, ForegroundInk, null, Ink, Track,
                drawingScrollX, 0, geometry, string.Empty, null, CaretWidth: caretWidth, FrameWidth: 0);
            var context = new RecordingContext(allowTextEditor: true);

            drawing.Draw(context, viewportWidth, 20);

            var call = context.TextEditorCalls.Single();
            Assert.That(call.Text, Is.EqualTo(text));
            Assert.That(call.Anchor, Is.EqualTo(anchor));
            Assert.That(call.Caret, Is.EqualTo(caret));
            Assert.That(call.CaretWidth, Is.EqualTo(expectedCaretWidth),
                $"unexpected caret width with horizontal scroll={drawingScrollX}");
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TabCloseCaptureKeepsThemeStateWinnersAndOldIdleSnapshot(bool selected)
    {
        foreach ((StyleSheet Theme, bool Windows7) in new[]
        {
            (SuppliedThemes.WindowsXpBlue, false),
            (LoadIndependentTheme("Gubb.Themes.Windows7.gubb"), true)
        })
        {
            var root = new UiRoot();
            root.SetThemeStyleSheets([Theme]);
            var resolver = new StyleResolver();
            var tabs = new TabView([("Selected", new UiElement()), ("Other", new UiElement())]) { ShowCloseButtons = true };
            tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
            tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
            root.AddChild(tabs);
            resolver.Update(root);
            Button close = tabs.TestingCloseButton(selected ? 0 : 1);
            ButtonDrawing idle = (ButtonDrawing)close.CaptureDrawing();
            CapturedBoxDecoration idleDecoration = DrawingStyleCapture.CaptureBoxDecoration(close)!;
            Assert.That(idle.ButtonArtworkImage, Is.Not.Null);
            byte[] idleGlyphPixels = ResolveRaster(idle.ButtonArtworkImage, 16, 16).RgbaPixels.ToArray();
            byte[] idleGlyphAlpha = idleGlyphPixels.Chunk(4).Select(pixel => pixel[3]).ToArray();
            var idleOpaquePixels = idleGlyphPixels.Chunk(4).Where(pixel => pixel[3] != 0).ToArray();
            Assert.That(idleOpaquePixels, Is.Not.Empty);
            RgbaColor idleTint = selected ? new RgbaColor(255, 255, 255, 255) :
                Windows7 ? new RgbaColor(30, 30, 30, 255) : new RgbaColor(0, 0, 0, 255);
            RgbaColor stockRim = Windows7 ? new RgbaColor(174, 186, 197, 255) : new RgbaColor(172, 168, 153, 255);
            RgbaColor idleCloseLeft = Windows7 ? new RgbaColor(253, 253, 253, 255) : new RgbaColor(236, 233, 216, 255);
            Assert.That(idleOpaquePixels.All(pixel => pixel[0] == idleTint.R && pixel[1] == idleTint.G && pixel[2] == idleTint.B), Is.True);
            if (selected)
            {
                Assert.That(idleDecoration.BackgroundImage, Is.Null);
                Assert.That(idle.Foreground, Is.EqualTo(new RgbaColor(255, 255, 255, 255)));
                Assert.That(idleDecoration.Top.Colour, Is.EqualTo(stockRim));
                Assert.That(idleDecoration.Bottom, Is.EqualTo(new CapturedBorderEdge(0, null)));
                Assert.That(idleDecoration.Left, Is.EqualTo(new CapturedBorderEdge(0, null)));
                Assert.That(idleDecoration.Right.Colour, Is.EqualTo(stockRim));
            }
            else
            {
                Assert.That(idle.Foreground, Is.EqualTo(idleTint));
                Assert.That(idleDecoration.Background, Is.EqualTo((RgbaColor?)(Windows7 ? new RgbaColor(253, 253, 253, 255) : new RgbaColor(236, 233, 216, 255))));
                Assert.That(idleDecoration.BackgroundImage, Is.Not.Null);
                Assert.That(idleDecoration.Left.Colour, Is.EqualTo(idleCloseLeft));
                Assert.That(idleDecoration.Top.Colour, Is.EqualTo(stockRim));
                Assert.That(idleDecoration.Right.Colour, Is.EqualTo(stockRim));
                Assert.That(idleDecoration.Bottom.Colour, Is.EqualTo(stockRim));
            }

            close.SetInteractionState(hovered: true);
            resolver.Update(root);
            ButtonDrawing hover = (ButtonDrawing)close.CaptureDrawing();
            CapturedBoxDecoration hoverDecoration = DrawingStyleCapture.CaptureBoxDecoration(close)!;
            Assert.That(hover.Foreground, Is.EqualTo(new RgbaColor(255, 255, 255, 255)));
            Assert.That(hoverDecoration.BackgroundImage, Is.Not.Null);
            Assert.That(hoverDecoration.Background, Is.EqualTo((RgbaColor?)(Windows7 ? new RgbaColor(232, 17, 35, 255) : new RgbaColor(200, 66, 58, 255))));
            if (selected)
            {
                Assert.That(hoverDecoration.Top.Colour, Is.EqualTo(stockRim));
                Assert.That(hoverDecoration.Left, Is.EqualTo(new CapturedBorderEdge(0, null)));
                Assert.That(hoverDecoration.Right.Colour, Is.EqualTo(stockRim));
                Assert.That(hoverDecoration.Bottom, Is.EqualTo(new CapturedBorderEdge(0, null)));
            }
            else
            {
                RgbaColor pairedHoverRim = Windows7 ? new RgbaColor(126, 180, 234, 255) : new RgbaColor(255, 189, 105, 255);
                Assert.That(hoverDecoration.Top.Colour, Is.EqualTo(pairedHoverRim));
                Assert.That(hoverDecoration.Left, Is.EqualTo(new CapturedBorderEdge(0, null)));
                Assert.That(hoverDecoration.Right.Colour, Is.EqualTo(pairedHoverRim));
                Assert.That(hoverDecoration.Bottom.Colour, Is.EqualTo(pairedHoverRim));
            }

            close.SetInteractionState(hovered: false, active: true);
            resolver.Update(root);
            CapturedBoxDecoration activeDecoration = DrawingStyleCapture.CaptureBoxDecoration(close)!;
            Assert.That(activeDecoration.BackgroundImage, Is.Not.Null);
            Assert.That(activeDecoration.Background, Is.EqualTo((RgbaColor?)(Windows7 ? new RgbaColor(197, 15, 31, 255) : new RgbaColor(146, 90, 94, 255))));
            if (selected)
            {
                Assert.That(activeDecoration.Top.Colour, Is.EqualTo(stockRim));
                Assert.That(activeDecoration.Left, Is.EqualTo(new CapturedBorderEdge(0, null)));
                Assert.That(activeDecoration.Right.Colour, Is.EqualTo(stockRim));
                Assert.That(activeDecoration.Bottom, Is.EqualTo(new CapturedBorderEdge(0, null)));
            }
            else
            {
                Assert.That(activeDecoration.Top.Colour, Is.EqualTo(stockRim));
                Assert.That(activeDecoration.Left.Colour, Is.EqualTo(idleCloseLeft));
                Assert.That(activeDecoration.Right.Colour, Is.EqualTo(stockRim));
                Assert.That(activeDecoration.Bottom.Colour, Is.EqualTo(stockRim));
            }

            close.SetInteractionState(hovered: false, active: false, focused: true, focusVisible: true);
            resolver.Update(root);
            CapturedBoxDecoration focusedDecoration = DrawingStyleCapture.CaptureBoxDecoration(close)!;
            RgbaColor focusEdge = Windows7 ? new RgbaColor(51, 153, 255, 255) : new RgbaColor(229, 151, 0, 255);
            if (selected)
            {
                Assert.That(focusedDecoration.Top.Colour, Is.EqualTo(focusEdge));
                Assert.That(focusedDecoration.Left, Is.EqualTo(new CapturedBorderEdge(0, null)));
                Assert.That(focusedDecoration.Right.Colour, Is.EqualTo(focusEdge));
                Assert.That(focusedDecoration.Bottom, Is.EqualTo(new CapturedBorderEdge(0, null)));
            }
            else
            {
                Assert.That(focusedDecoration.Top.Colour, Is.EqualTo(focusEdge));
                Assert.That(focusedDecoration.Left.Colour, Is.EqualTo(focusEdge));
                Assert.That(focusedDecoration.Right.Colour, Is.EqualTo(focusEdge));
                Assert.That(focusedDecoration.Bottom.Colour, Is.EqualTo(focusEdge));
            }

            close.IsEnabled = false;
            close.SetInteractionState(hovered: true, active: true, focused: true, focusVisible: true);
            resolver.Update(root);
            ButtonDrawing disabled = (ButtonDrawing)close.CaptureDrawing();
            CapturedBoxDecoration disabledDecoration = DrawingStyleCapture.CaptureBoxDecoration(close)!;
            Assert.That(disabled.ButtonArtworkImage, Is.Not.Null);
            byte[] disabledGlyphPixels = ResolveRaster(disabled.ButtonArtworkImage, 16, 16).RgbaPixels.ToArray();
            byte[][] disabledOpaquePixels = disabledGlyphPixels.Chunk(4).Where(pixel => pixel[3] != 0).ToArray();
            Assert.That(disabledOpaquePixels, Is.Not.Empty);
            byte disabledTint = (byte)(Windows7 ? 109 : 128);
            Assert.That(disabledOpaquePixels.All(pixel => pixel[0] == disabledTint && pixel[1] == disabledTint && pixel[2] == disabledTint), Is.True);
            byte[] disabledGlyphAlpha = disabledGlyphPixels.Chunk(4).Select(pixel => pixel[3]).ToArray();
            Assert.That(disabledGlyphAlpha, Is.EqualTo(idleGlyphAlpha));
            Assert.That(disabledDecoration.BackgroundImage, Is.Null);
            Assert.That(disabled.Foreground, Is.EqualTo(Windows7 ? new RgbaColor(109, 109, 109, 255) : new RgbaColor(128, 128, 128, 255)));
            Assert.That(disabledDecoration.Background, Is.EqualTo((RgbaColor?)(Windows7 ? new RgbaColor(240, 240, 240, 255) : new RgbaColor(236, 233, 216, 255))));
            RgbaColor disabledEdge = Windows7 ? new RgbaColor(208, 208, 208, 255) : new RgbaColor(172, 168, 153, 255);
            Assert.That(disabledDecoration.Top.Colour, Is.EqualTo(disabledEdge));
            Assert.That(disabledDecoration.Right.Colour, Is.EqualTo(disabledEdge));
            if (selected)
            {
                Assert.That(disabledDecoration.Left, Is.EqualTo(new CapturedBorderEdge(0, null)));
                Assert.That(disabledDecoration.Bottom, Is.EqualTo(new CapturedBorderEdge(0, null)));
                Assert.That(idle.Foreground, Is.EqualTo(new RgbaColor(255, 255, 255, 255)));
                Assert.That(idleDecoration.Right.Colour, Is.EqualTo(stockRim));
                Assert.That(idleDecoration.BackgroundImage, Is.Null);
                Assert.That(idleDecoration.Top.Colour, Is.EqualTo(stockRim));
                Assert.That(idleDecoration.Bottom, Is.EqualTo(new CapturedBorderEdge(0, null)));
                Assert.That(idleDecoration.Left, Is.EqualTo(new CapturedBorderEdge(0, null)));
                Assert.That(idleDecoration.Right.Colour, Is.EqualTo(stockRim));
            }
            else
            {
                Assert.That(idle.Foreground, Is.EqualTo(idleTint));
                Assert.That(idleDecoration.BackgroundImage, Is.Not.Null);
                Assert.That(idleDecoration.Top.Colour, Is.EqualTo(stockRim));
                Assert.That(idleDecoration.Left.Colour, Is.EqualTo(idleCloseLeft));
                Assert.That(idleDecoration.Right.Colour, Is.EqualTo(stockRim));
                Assert.That(idleDecoration.Bottom.Colour, Is.EqualTo(stockRim));
                Assert.That(disabledDecoration.Left.Colour, Is.EqualTo(disabledEdge));
                Assert.That(disabledDecoration.Bottom.Colour, Is.EqualTo(disabledEdge));
            }
            Assert.That(ResolveRaster(idle.ButtonArtworkImage, 16, 16).RgbaPixels.ToArray(), Is.EqualTo(idleGlyphPixels));

        }
    }

    [Test]
    public void TabViewStockArtworkUsesSixteenPixelSlotsAndHonoursOverrideSuppressionAndReset()
    {
        using var root = new UiRoot();
        var tabs = new TabView([("First", new UiElement()), ("Second", new UiElement())])
        {
            ShowCloseButtons = true,
            ShowNewTabButton = true
        };
        tabs.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(360));
        tabs.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(200));
        root.AddChild(tabs);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        LogicalBounds viewport = new(0, 0, 480, 260);
        coordinator.Update(viewport);

        Button close = tabs.TestingCloseButton(0);
        Button[] artworkButtons =
        [
            close,
            tabs.PreviousHeaderButton!,
            tabs.TestingNewTabButton!,
            tabs.NextHeaderButton!
        ];
        ButtonDrawing[] stockDrawings = artworkButtons.Select(button => (ButtonDrawing)button.CaptureDrawing()).ToArray();
        foreach (ButtonDrawing drawing in stockDrawings)
        {
            Assert.That(drawing.UsesButtonArtwork, Is.True);
            Assert.That(drawing.ButtonArtworkExtent, Is.EqualTo((16d, 16d)));
            Assert.That(drawing.ButtonArtworkImage, Is.Not.Null);
            Assert.That(drawing.ButtonArtworkImage!.Value.Source, Is.TypeOf<SvgImage>());
        }

        var largeContext = new RecordingContext { SupportsRasterImages = true };
        stockDrawings[0].Draw(largeContext, 40, 30);
        Assert.That(largeContext.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(12, 7, 16, 16)));
        var smallContext = new RecordingContext { SupportsRasterImages = true };
        stockDrawings[0].Draw(smallContext, 8, 10);
        Assert.That(smallContext.Images.Single().Bounds, Is.EqualTo(new LogicalBounds(0, 1, 8, 8)));

        Assert.That(coordinator.TryGetDisplayPlacement(close, out LogicalBounds originalBounds, out _), Is.True);
        close.LocalStyle.Set(StyleProperties.IconSlotWidth, 24);
        close.LocalStyle.Set(StyleProperties.IconSlotHeight, 10);
        coordinator.Update(viewport);
        ButtonDrawing resizedSlot = (ButtonDrawing)close.CaptureDrawing();
        Assert.That(resizedSlot.ButtonArtworkExtent, Is.EqualTo((24d, 10d)));
        Assert.That(coordinator.TryGetDisplayPlacement(close, out LogicalBounds resizedSlotBounds, out _), Is.True);
        Assert.That(resizedSlotBounds, Is.EqualTo(originalBounds));

        Assert.That(close.LocalStyle.Clear(StyleProperties.IconSlotWidth), Is.True);
        Assert.That(close.LocalStyle.Clear(StyleProperties.IconSlotHeight), Is.True);
        coordinator.Update(viewport);
        Assert.That(((ButtonDrawing)close.CaptureDrawing()).ButtonArtworkExtent, Is.EqualTo((16d, 16d)));

        var authored = RasterImage.FromDecoded(new DecodedRasterImage(1, 1, [1, 2, 3, 255]));
        close.LocalStyle.Set(StyleProperties.ButtonArtworkImage, new CssArtworkImage(authored, false));
        coordinator.Update(viewport);
        ButtonDrawing overrideDrawing = (ButtonDrawing)close.CaptureDrawing();
        Assert.That(overrideDrawing.ButtonArtworkImage!.Value.Source, Is.SameAs(authored));
        Assert.That(coordinator.TryGetDisplayPlacement(close, out LogicalBounds overrideBounds, out _), Is.True);
        Assert.That(overrideBounds, Is.EqualTo(originalBounds));

        close.LocalStyle.Set<CssArtworkImage?>(StyleProperties.ButtonArtworkImage, null);
        coordinator.Update(viewport);
        ButtonDrawing suppressed = (ButtonDrawing)close.CaptureDrawing();
        Assert.That(suppressed.UsesButtonArtwork, Is.True);
        Assert.That(suppressed.ButtonArtworkImage, Is.Null);
        var suppressedContext = new RecordingContext { SupportsRasterImages = true };
        suppressed.Draw(suppressedContext, 40, 30);
        Assert.That(suppressedContext.Images, Is.Empty);
        Assert.That(suppressedContext.Texts, Is.Empty);
        Assert.That(coordinator.TryGetDisplayPlacement(close, out LogicalBounds suppressedBounds, out _), Is.True);
        Assert.That(suppressedBounds, Is.EqualTo(originalBounds));

        Assert.That(close.LocalStyle.Clear(StyleProperties.ButtonArtworkImage), Is.True);
        coordinator.Update(viewport);
        ButtonDrawing reset = (ButtonDrawing)close.CaptureDrawing();
        Assert.That(reset.UsesButtonArtwork, Is.True);
        Assert.That(reset.ButtonArtworkExtent, Is.EqualTo((16d, 16d)));
        Assert.That(reset.ButtonArtworkImage!.Value.Source, Is.TypeOf<SvgImage>());
        Assert.That(coordinator.TryGetDisplayPlacement(close, out LogicalBounds resetBounds, out _), Is.True);
        Assert.That(resetBounds, Is.EqualTo(originalBounds));
    }
    private static void SetBorder(UiElement element, StyleProperty<LayoutLength> widthProperty,
        StyleProperty<LayoutBorderStyle> styleProperty, StyleProperty<RgbaColor?> colourProperty,
        double width, RgbaColor colour)
    {
        element.LocalStyle.Set(widthProperty, LayoutLength.Pixels(width));
        element.LocalStyle.Set(styleProperty, LayoutBorderStyle.Solid);
        element.LocalStyle.Set(colourProperty, colour);
    }

    private static RgbaColor RasterPixel(DecodedRasterImage image, int x, int y)
    {
        int index = (y * image.Width + x) * 4;
        ReadOnlySpan<byte> pixels = image.RgbaPixels;
        return new RgbaColor(pixels[index], pixels[index + 1], pixels[index + 2], pixels[index + 3]);
    }

    private static void AssertLastFillAt(RecordingContext context, double x, double y, RgbColor expected)
    {
        var fills = context.Fills.Where(fill => x >= fill.Bounds.X && x < fill.Bounds.Right &&
            y >= fill.Bounds.Y && y < fill.Bounds.Bottom).ToArray();
        Assert.That(fills, Is.Not.Empty, $"Expected a recorded fill at ({x}, {y}).");
        Assert.That(fills[^1].Colour, Is.EqualTo(expected), $"Unexpected final recorded colour at ({x}, {y}).");
    }

    private static void AssertLastFillAt(RecordingContext context, double x, double y, RgbaColor expected) =>
        AssertLastFillAt(context, x, y, new RgbColor(expected.R, expected.G, expected.B));

    private static void AssertNoFillAt(RecordingContext context, double x, double y)
    {
        Assert.That(context.Fills.Any(fill => x >= fill.Bounds.X && x < fill.Bounds.Right &&
            y >= fill.Bounds.Y && y < fill.Bounds.Bottom), Is.False,
            $"The rounded corner at ({x}, {y}) must remain unpainted.");
    }

    private static StyleSheet LoadIndependentTheme(string resourceName)
    {
        using Stream stream = typeof(SuppliedThemes).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing theme resource '{resourceName}'.");
        CompiledUiDescription description = CompiledUiCodec.Read(stream);
        StyleSheet loaded = CompiledUiLoader.LoadStyleSheet(description);
        return new StyleSheet(loaded.Rules, ThemeAppearance.Light);
    }

    private static TextEditorGeometry PrepareSelectionTextBox(string text, string? fontFamily, double fontSize,
        bool isPassword, FontWeight weight = default, TextSpacing spacing = default)
    {
        double advance = fontSize * 0.55, lineHeight = fontSize * 1.2;
        PreparedGlyph[] glyphs = text.Select((character, index) => new PreparedGlyph(character, advance, 0, 0, 0,
            SourceCluster: index, LogicalFontSize: fontSize)).ToArray();
        int[] boundaries = Enumerable.Range(0, text.Length + 1).ToArray();
        double[] positions = Enumerable.Range(0, text.Length + 1).Select(index => index * advance).ToArray();
        var line = new TextEditorLineGeometry(0, text.Length, text.Length, fontSize * 0.8,
            text.Length * advance, boundaries, positions, glyphs);
        return new TextEditorGeometry(fontSize, lineHeight, advance, [line]);
    }

    internal sealed class RecordingContext : IControlDrawingContext
    {
        private readonly bool _rejectNestedScopes;
        private readonly bool _allowTextEditor;
        private int _scopeDepth;
        private int _currentScopeIndex;
        private readonly bool _allowPreparedText;
        internal RecordingContext(bool rejectNestedScopes = false, bool allowTextEditor = false,
            bool allowPreparedText = false, double? pixelScale = null)
        {
            _rejectNestedScopes = rejectNestedScopes;
            _allowTextEditor = allowTextEditor;
            _allowPreparedText = allowPreparedText;
            PixelScale = pixelScale;
        }
        public double? PixelScale { get; }
        internal LogicalBounds? VisiblePixelBounds { get; init; }
        internal List<(LogicalBounds Bounds, RgbColor Colour)> Fills { get; } = [];
        internal List<(LogicalBounds Bounds, RgbaColor Colour)> RgbaFills { get; } = [];
        internal List<(LogicalBounds Bounds, LogicalBounds ScopeBounds, RgbaColor Colour, int ScopeIndex)> ScopedRgbaFills { get; } =
            [];
        internal List<(LogicalBounds Bounds, LogicalBounds ScopeBounds, RgbColor Colour, int ScopeIndex)> ScopedFills { get; } = [];
        internal List<(string Text, LogicalBounds Bounds, TextAlignment Alignment, bool VerticalCenter)> Texts { get; } = [];
        internal List<RgbaColor> TextForegrounds { get; } = [];
        internal List<(DecodedRasterImage Source, LogicalBounds Bounds)> Images { get; } = [];
        internal List<(LogicalBounds Bounds, double Radius, RgbaColor? Background, double BorderWidth, RgbColor? BorderColour)> Rounded { get; } = [];
        internal List<(LogicalBounds Bounds, LogicalBounds Clip)> Scopes { get; } = [];
        internal List<(LogicalBounds Bounds, double Opacity)> OpacityGroups { get; } = [];
        internal List<BlurGroup> BlurGroups { get; } = [];
        internal List<(LogicalBounds SourceInk, DisplayTransform Transform, LogicalBounds HostClip)> Transforms { get; } = [];
        internal List<(LogicalBounds Bounds, bool HasExplicitClip)> BeginControlCalls { get; } = [];
        internal List<(string Kind, string? Text)> Operations { get; } = [];
        internal List<(LogicalBounds VisibleBounds, CssGradient Gradient, RoundedBoxContour? RoundedContour)> GradientAttempts { get; } = [];
        internal bool AcceptGradients { get; init; }
        internal List<(Polyline Line, double OffsetX, double OffsetY, double Width, RgbaColor Colour)> Polylines { get; } = [];
        internal List<(IRasterPath Path, double OffsetX, double OffsetY, DrawingTransform? Transform)> RasterPaths { get; } = [];
        internal List<(TextEditorGeometry Geometry, string Text, int Anchor, int Caret, RgbaColor Foreground, RgbColor SelectionBackground,
            RgbColor? SelectedForeground, RgbaColor CaretColour, double CaretWidth,
            TextEditorHighlightingSnapshot? HighlightingSnapshot)> TextEditorCalls { get; } = [];
        internal List<(PreparedTextLayout Layout, IReadOnlyList<RgbaColor> Palette, IReadOnlyList<bool> VisibleOwners, LogicalBounds Bounds)> InlinePrepared { get; } = [];
        public bool SupportsRasterImages { get; init; }
        public LogicalBounds GetVisiblePixelBounds(LogicalBounds bounds) => VisiblePixelBounds ?? bounds;

        public IDisposable BeginControl(LogicalBounds bounds)
        {
            EnterScope(bounds);
            Scopes.Add((bounds, bounds));
            BeginControlCalls.Add((bounds, false));
            return new Scope(this);
        }
        public IDisposable BeginControl(LogicalBounds bounds, LogicalBounds clip)
        {
            EnterScope(bounds);
            Scopes.Add((bounds, clip));
            BeginControlCalls.Add((bounds, true));
            return new Scope(this);
        }
        public void DrawOpacityGroup(LogicalBounds bounds, double opacity, Action replay)
        {
            OpacityGroups.Add((bounds, opacity));
            replay();
        }
        public void DrawBlurGroup(BlurGroup group, Action<IControlDrawingContext> replay)
        {
            BlurGroups.Add(group);
            replay(this);
        }
        public void DrawTransformed(LogicalBounds sourceInk, DisplayTransform transform, LogicalBounds hostClip,
            Action<IControlDrawingContext> replay)
        {
            Transforms.Add((sourceInk, transform, hostClip));
            replay(this);
        }
        private void EnterScope(LogicalBounds bounds)
        {
            if (_rejectNestedScopes && _scopeDepth != 0)
                throw new InvalidOperationException("A compiled part opened a nested control drawing scope.");
            _scopeDepth++;
            _currentScopeBounds = bounds;
            _currentScopeIndex = Scopes.Count;
        }
        private void ExitScope() => _scopeDepth--;
        private LogicalBounds _currentScopeBounds;
        public void FillRectangle(LogicalBounds bounds, RgbColor colour)
        {
            Operations.Add(("Fill", null));
            Fills.Add((bounds, colour));
            if (_scopeDepth > 0) ScopedFills.Add((bounds, _currentScopeBounds, colour, _currentScopeIndex));
        }
        public bool TryDrawGradient(LogicalBounds visibleBounds, CssGradient gradient, in GradientGeometry geometry,
            RoundedBoxContour? roundedContour = null)
        {
            GradientAttempts.Add((visibleBounds, gradient, roundedContour));
            return AcceptGradients;
        }
        public void FillRectangle(LogicalBounds bounds, RgbaColor colour)
        {
            RgbaFills.Add((bounds, colour));
            if (_scopeDepth > 0) ScopedRgbaFills.Add((bounds, _currentScopeBounds, colour, _currentScopeIndex));
            if (colour.A != 0) FillRectangle(bounds, new RgbColor(colour.R, colour.G, colour.B));
        }
        public void DrawImage(DecodedRasterImage source, LogicalBounds bounds)
        {
            Operations.Add(("Image", null));
            Images.Add((source, bounds));
        }
        public void DrawRoundedBox(LogicalBounds bounds, double radius, RgbaColor? background, double borderWidth,
            RgbColor? borderColour, RgbColor? bottomBorderColour)
        {
            Operations.Add(("Rounded", null));
            Rounded.Add((bounds, radius, background, borderWidth, borderColour));
        }
        public void DrawPath(IRasterPath path, double offsetX, double offsetY, DrawingTransform? transform = null)
        {
            RasterPaths.Add((path, offsetX, offsetY, transform));
            if (path is not CustomDrawPolyline line)
                return;
            Operations.Add(("Polyline", null));
            Polylines.Add((line.Line, offsetX, offsetY, line.Width, line.Colour));
        }
        public void DrawText(string text, string? fontFamily, double fontSize, RgbaColor foreground, LogicalBounds bounds,
            object? fontFamilyRequestIdentity = null, TextAlignment alignment = TextAlignment.Left, FontWeight fontWeight = default,
            bool verticalCenter = false, TextSpacing spacing = default)
        {
            Operations.Add(("Text", text));
            Texts.Add((text, bounds, alignment, verticalCenter));
            TextForegrounds.Add(foreground);
        }
        public void DrawPreparedText(PreparedTextLayout layout, RgbaColor foreground, LogicalBounds bounds,
            TextAlignment alignment = TextAlignment.Left)
        {
            if (!_allowPreparedText) throw new NotSupportedException("Unexpected prepared text in this replay.");
            string text = string.Concat(layout.Lines.SelectMany(line => line.Glyphs).Select(glyph => (char)glyph.Index));
            Operations.Add(("PreparedText", text));
            Texts.Add((text, bounds, alignment, false));
            TextForegrounds.Add(foreground);
        }
        public void DrawInlinePreparedText(PreparedTextLayout layout, IReadOnlyList<RgbaColor> palette,
            IReadOnlyList<bool> visibleOwners, LogicalBounds bounds)
        {
            Operations.Add(("InlinePreparedText", null));
            InlinePrepared.Add((layout, palette.ToArray(), visibleOwners.ToArray(), bounds));
        }
        public void DrawEditableTextLine(string text, double fontSize, RgbaColor foreground, LogicalBounds bounds, bool showCaret,
            string? fontFamily, FontWeight fontWeight, RgbaColor caretColour, double caretWidth, TextSpacing spacing = default) => throw new NotSupportedException("Unexpected editable text in this replay.");
        public void DrawTextEditor(TextEditorGeometry geometry, string text, int anchor, int caret, double scrollX, double scrollY,
            RgbaColor foreground, RgbColor selectionBackground, LogicalBounds bounds, bool hasFocus,
            TextEditorHighlightingSnapshot? highlightingSnapshot, int caretVisualLine, RgbColor? selectedForeground,
            RgbaColor caretColour, double caretWidth)
        {
            if (!_allowTextEditor) throw new NotSupportedException("Unexpected TextEditor drawing in this replay.");
            TextEditorCalls.Add((geometry, text, anchor, caret, foreground, selectionBackground, selectedForeground,
                caretColour, caretWidth, highlightingSnapshot));
        }

        private sealed class Scope(RecordingContext owner) : IDisposable
        {
            public void Dispose() => owner.ExitScope();
        }
    }

    [Test]
    public void RichTextViewUsesDefiniteContentHeightAndReturnsToItsAutoViewportDefault()
    {
        using var root = new UiRoot();
        var view = new RichTextView([new RichTextRun("A retained paragraph")]);
        view.AddClass("rich-text-sizing");
        root.AddChild(view);
        StyleSheet sized = new(
        [
            new StyleRule(".rich-text-sizing",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Width, StyleValue<LayoutLength>.From(LayoutLength.Pixels(320))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height, StyleValue<LayoutLength>.From(LayoutLength.Pixels(250))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.MinHeight, StyleValue<LayoutLength>.From(LayoutLength.Pixels(205))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.MaxHeight, StyleValue<LayoutLength>.From(LayoutLength.Pixels(210))),
                new StyleDeclaration<LayoutBoxSizing>(LayoutProperties.BoxSizing, StyleValue<LayoutBoxSizing>.From(LayoutBoxSizing.BorderBox)),
                new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(7)),
                new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(9)),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderTopWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(2))),
                new StyleDeclaration<LayoutLength>(LayoutProperties.BorderBottomWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(3))),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderTopStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)),
                new StyleDeclaration<LayoutBorderStyle>(LayoutProperties.BorderBottomStyle, StyleValue<LayoutBorderStyle>.From(LayoutBorderStyle.Solid)))
        ]);
        root.SetStyleSheets([sized]);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: MeasureInline, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 500, 400);
        coordinator.Update(viewport);

        ScrollPanel panel = UiNode.EnumerateAllElements(root).OfType<ScrollPanel>().Single(candidate => view.OwnsScrollPanel(candidate));
        const double defaultViewportHeight = 200;
        Assert.That(panel.ViewportHeight, Is.EqualTo(defaultViewportHeight).Within(0.001));
        Assert.That(root.TryGetLayoutBounds(view, out LayoutBox sizedView), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox sizedViewport), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.VerticalScrollBar, out LayoutBox sizedBar), Is.True);
        Assert.That(panel.VerticalScrollBar.HasScrollableRange, Is.False);
        Assert.That(sizedView.BorderBox.Height, Is.EqualTo(210).Within(0.001));
        Assert.That(sizedView.ContentBox.Height, Is.EqualTo(189).Within(0.001));
        Assert.That(sizedViewport.BorderBox.Height, Is.EqualTo(sizedView.ContentBox.Height).Within(0.001));
        Assert.That(sizedBar.BorderBox.Y, Is.EqualTo(sizedViewport.BorderBox.Y).Within(0.001));
        Assert.That(sizedBar.BorderBox.Bottom, Is.EqualTo(sizedViewport.BorderBox.Bottom).Within(0.001));

        StyleSheet autoHeight = new(
        [
            new StyleRule(".rich-text-sizing",
                new StyleDeclaration<LayoutLength>(LayoutProperties.Height, StyleValue<LayoutLength>.From(LayoutLength.Auto)),
                new StyleDeclaration<LayoutLength>(LayoutProperties.MinHeight, StyleValue<LayoutLength>.From(LayoutLength.Auto)))
        ]);
        root.SetStyleSheets([autoHeight]);
        coordinator.Update(viewport);

        Assert.That(view.OwnsScrollPanel(panel), Is.True);
        Assert.That(root.TryGetLayoutBounds(view, out LayoutBox autoView), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox autoViewport), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.VerticalScrollBar, out LayoutBox autoBar), Is.True);
        Assert.That(panel.VerticalScrollBar.HasScrollableRange, Is.False);
        Assert.That(autoViewport.BorderBox.Height, Is.EqualTo(defaultViewportHeight).Within(0.001));
        Assert.That(autoBar.BorderBox.Y, Is.EqualTo(autoViewport.BorderBox.Y).Within(0.001));
        Assert.That(autoBar.BorderBox.Bottom, Is.EqualTo(autoViewport.BorderBox.Bottom).Within(0.001));
        Assert.That(autoViewport.BorderBox.Height, Is.Not.EqualTo(sizedViewport.BorderBox.Height));
        Assert.That(autoView.ContentBox.Height, Is.EqualTo(defaultViewportHeight).Within(0.001));
    }

    [Test]
    public void RichTextViewAllocatedViewportHeightClampsBelowItsEdgesThenGrows()
    {
        using var root = new UiRoot();
        var view = new RichTextView([new RichTextRun("A retained paragraph")]);
        view.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        view.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(320));
        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(70));
        view.LocalStyle.Set(LayoutProperties.MinHeight, LayoutLength.Pixels(0));
        root.AddChild(view);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareInline: MeasureInline, measureText: MeasureText);
        var viewportBounds = new LogicalBounds(0, 0, 500, 400);
        coordinator.Update(viewportBounds);

        ScrollPanel panel = UiNode.EnumerateAllElements(root).OfType<ScrollPanel>()
            .Single(candidate => view.OwnsScrollPanel(candidate));
        panel.Viewport.LocalStyle.Set(LayoutProperties.PaddingTop, 40d);
        panel.Viewport.LocalStyle.Set(LayoutProperties.PaddingBottom, 40d);
        panel.Viewport.LocalStyle.Set(LayoutProperties.BorderTopWidth, LayoutLength.Pixels(2));
        panel.Viewport.LocalStyle.Set(LayoutProperties.BorderBottomWidth, LayoutLength.Pixels(2));
        panel.Viewport.LocalStyle.Set(LayoutProperties.BorderTopStyle, LayoutBorderStyle.Solid);
        panel.Viewport.LocalStyle.Set(LayoutProperties.BorderBottomStyle, LayoutBorderStyle.Solid);
        panel.Viewport.LocalStyle.Set(LayoutProperties.MarginTop, 5d);
        panel.Viewport.LocalStyle.Set(LayoutProperties.MarginBottom, 5d);
        coordinator.Update(viewportBounds);

        Assert.That(root.TryGetLayoutBounds(panel, out LayoutBox shortPanel), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox clampedViewport), Is.True);
        Assert.That(shortPanel.ContentBox.Height, Is.LessThan(94));
        Assert.That(clampedViewport.ContentBox.Height, Is.Zero);

        view.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(180));
        coordinator.Update(viewportBounds);

        Assert.That(root.TryGetLayoutBounds(panel, out LayoutBox grownPanel), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox grownViewport), Is.True);
        Assert.That(grownPanel.ContentBox.Height, Is.GreaterThan(94));
        Assert.That(grownViewport.ContentBox.Height,
            Is.EqualTo(grownPanel.ContentBox.Height - 94).Within(0.001));
    }

    [Test]
    public void FailedRichTextViewCandidateLayoutKeepsPreviousCompletedBoundsReadable()
    {
        using var root = new UiRoot();
        var view = new RichTextView([new RichTextRun("Initial paragraph")]);
        root.AddChild(view);
        bool failCandidate = false;
        InlineTextPreparer prepareInline = (runs, family, size, width, alignment, whiteSpace, weight, _) =>
        {
            if (failCandidate && runs.Any(run => run.Text == "candidate failure"))
                throw new InvalidOperationException("Candidate inline layout failed.");
            return MeasureInline(runs, family, size, width, alignment, whiteSpace, weight);
        };
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareInline: prepareInline, measureText: MeasureText);
        var viewport = new LogicalBounds(0, 0, 500, 400);
        coordinator.Update(viewport);
        ScrollPanel panel = UiNode.EnumerateAllElements(root).OfType<ScrollPanel>().Single(candidate => view.OwnsScrollPanel(candidate));
        Assert.That(root.TryGetLayoutBounds(view, out LayoutBox previousView), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox previousViewport), Is.True);

        view.SetRuns([new RichTextRun("candidate failure")]);
        failCandidate = true;
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => coordinator.Update(viewport))!;
        Assert.That(error.Message, Is.EqualTo("Candidate inline layout failed."));

        Assert.That(root.TryGetLayoutBounds(view, out LayoutBox retainedView), Is.True);
        Assert.That(root.TryGetLayoutBounds(panel.Viewport, out LayoutBox retainedViewport), Is.True);
        Assert.That(view.Runs[0].Text, Is.EqualTo("candidate failure"));
        Assert.That(retainedView, Is.EqualTo(previousView));
        Assert.That(retainedViewport, Is.EqualTo(previousViewport));
    }
    private static readonly TextContentMeasurer MeasureText = (text, _, size, _, _, _, _, _) =>
        new(text.Length * size * 0.5, text.Length * size * 0.5, size * 1.2);

    private static PreparedInlineTextLayout MeasureInline(IReadOnlyList<InlineTextRun> runs, string? fontFamily,
        double fontSize, double availableWidth, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight, TextSpacing spacing = default) =>
        new(new PreparedTextLayout(fontSize, availableWidth, 0, Array.Empty<PreparedTextLine>()),
            new Dictionary<int, IReadOnlyList<LogicalBounds>>());

    private static void SetBlockAppearance(Control control, RgbaColor background)
    {
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(72));
        control.LocalStyle.Set(StyleProperties.BackgroundColor, (RgbaColor?)background);
        control.LocalStyle.Set(StyleProperties.BorderRadius, 4d);
    }

    private sealed class DisabledChildrenPanel : UiElement
    {
        internal DisabledChildrenPanel() => DisablesChildrenWhenDisabled = true;
    }
}
