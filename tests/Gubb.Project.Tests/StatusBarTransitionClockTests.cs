using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class StatusBarTransitionClockTests
{
    [Test]
    public void Drawable_status_bar_transition_requests_paint_and_retires_when_the_band_is_removed()
    {
        using var fixture = new ManagedWindowFixture();
        fixture.Root.SetStyleSheets([TransitionSheet()]);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        SetFromTransitionState(bar);
        fixture.Window.SetStatusBar(bar);
        fixture.Window.Paint();

        SetToTransitionState(bar);
        fixture.Window.Paint();

        Assert.That(fixture.Window.Coordinator!.HasActiveTransitions, Is.False);
        Assert.That(fixture.Native.LastContinuousRendering, Is.True,
            "The status band owns the only active transition, so it must keep frames scheduled.");

        bar.RemoveClass("clock-transition");
        bar.AddClass("clock-no-transition");
        fixture.Window.Paint();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "Removing the transition must retire the status-band paint demand.");

        bar.RemoveClass("clock-to");
        bar.AddClass("clock-from");
        bar.AddClass("clock-no-transition");
        fixture.Window.Paint();
        bar.RemoveClass("clock-no-transition");
        bar.AddClass("clock-transition");
        SetToTransitionState(bar);
        fixture.Window.Paint();
        Assert.That(fixture.Native.LastContinuousRendering, Is.True);

        fixture.Window.SetStatusBar(new StatusBar([new StatusBarPanel("Replacement")]));
        fixture.Window.Paint();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False,
            "Replacing the band must retire the previous coordinator's transition demand.");

        fixture.Window.SetStatusBar(null);
        fixture.Window.Paint();
        Assert.That(fixture.Native.LastContinuousRendering, Is.False);
    }

    [Test]
    public void Hidden_status_bar_transition_does_not_request_continuous_paint()
    {
        using var fixture = new ManagedWindowFixture();
        fixture.Root.SetStyleSheets([TransitionSheet()]);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        bar.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);
        SetFromTransitionState(bar);
        fixture.Window.SetStatusBar(bar);
        fixture.Window.Paint();
        SetToTransitionState(bar);

        fixture.Window.Paint();

        Assert.That(fixture.Native.LastContinuousRendering, Is.False);
    }

    [Test]
    public void Main_and_status_bar_transitions_both_keep_the_same_paint_loop_active()
    {
        using var fixture = new ManagedWindowFixture();
        fixture.Root.SetStyleSheets([TransitionSheet()]);
        SetFromTransitionState(fixture.MainTarget);
        var bar = new StatusBar([new StatusBarPanel("Ready")]);
        SetFromTransitionState(bar);
        fixture.Window.SetStatusBar(bar);
        fixture.Window.Paint();

        SetToTransitionState(fixture.MainTarget);
        SetToTransitionState(bar);
        fixture.Window.Paint();

        Assert.That(fixture.Window.Coordinator!.HasActiveTransitions, Is.True);
        Assert.That(fixture.Native.LastContinuousRendering, Is.True);
    }

    [Test]
    public void Geometry_changed_during_drawing_capture_skips_stale_frame_then_submits_current_geometry()
    {
        using var fixture = new ManagedWindowFixture();
        WindowGeometry updatedGeometry = new(new LogicalBounds(0, 0, 321, 240), 1);
        var control = new GeometryChangingControl(() =>
        {
            fixture.Native.SetGeometry(updatedGeometry);
            fixture.Window.OnGeometryChanged();
        });
        control.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        control.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        fixture.Root.Add(control);

        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Skipped));
        Assert.That(control.CaptureCount, Is.EqualTo(1), "The change must happen during drawing capture.");
        Assert.That(fixture.Window.Geometry, Is.EqualTo(updatedGeometry),
            "The window must hold the new geometry after the callback returns.");
        Assert.That(fixture.DrawCount, Is.Zero, "A frame captured against stale geometry must not reach the renderer.");

        Assert.That(fixture.Window.PaintWithOutcome(), Is.EqualTo(UiPaintOutcome.Submitted));
        Assert.That(fixture.DrawCount, Is.EqualTo(1), "The next paint should submit exactly once.");
    }

    private sealed class ManagedWindowFixture : IDisposable
    {
        private readonly FakeNativeContext _contextNative = new();
        private readonly FakeRenderFactory _factory = new();
        private readonly UiRoot _root = new();
        private readonly UiContext _context;

        internal FakeNativeWindow Native { get; } = new();
        internal int DrawCount => _factory.DrawCount;
        internal UiRoot Root => _root;
        internal UiElement MainTarget { get; } = new() { Tag = "div" };
        internal UiWindow Window { get; }

        internal ManagedWindowFixture()
        {
            MainTarget.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            MainTarget.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
            _root.Add(MainTarget);
            var rendering = new UiRendering(_factory);
            _context = new UiContext(_contextNative, rendering, new UiContextOptions(UiExitMode.Explicit));
            Window = new UiWindow(_context, rendering, UiContent.Automatic(_root),
                new UiWindowOptions("status band", 320, 240), new EmptyBinding());
            Window.Initialise(Native);
        }

        public void Dispose()
        {
            Window.Dispose();
            _context.Dispose();
            _root.Dispose();
        }
    }

    private static StyleSheet TransitionSheet() => new([
        new StyleRule(".clock-from", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(new RgbaColor(38, 74, 112, 255)))),
        new StyleRule(".clock-to", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
            StyleValue<RgbaColor?>.From(new RgbaColor(112, 74, 38, 255)))),
        new StyleRule(".clock-transition", new StyleDeclaration<BorderRadiusTransition>(StyleProperties.Transition,
            StyleValue<BorderRadiusTransition>.From(BorderRadiusTransition.BackgroundColorLinear(10)))),
        new StyleRule(".clock-no-transition", new StyleDeclaration<BorderRadiusTransition>(StyleProperties.Transition,
            StyleValue<BorderRadiusTransition>.From(BorderRadiusTransition.None)))
    ]);

    private static void SetFromTransitionState(UiElement element)
    {
        element.RemoveClass("clock-to");
        element.AddClass("clock-from");
        element.AddClass("clock-transition");
    }

    private static void SetToTransitionState(UiElement element)
    {
        element.RemoveClass("clock-from");
        element.AddClass("clock-to");
    }

    private sealed class FakeNativeContext : IUiNativeContext
    {
        public void Open(IUiNativeWindowClient window) => throw new InvalidOperationException("This fixture does not open a native window.");
        public void Run(IUiNativeLoopClient context) => throw new InvalidOperationException("This fixture does not run a native loop.");
        public bool Wake() => true;
        public void RetainUntilProcessExit() => throw new InvalidOperationException("This fixture does not retain the process.");
        public void Dispose() { }
    }

    private sealed class FakeNativeWindow : IUiNativeWindow
    {
        private UiGeometrySnapshot _geometry = CreateGeometry(320);
        internal bool LastContinuousRendering { get; private set; }
        public WindowPostQueue Posts { get; } = new(() => true);
        public UiNativeTarget Target { get; } = new(UiNativeTargetKind.Win32, 0, 1);
        public UiGeometrySnapshot? ReadGeometry() => _geometry;
        internal void SetGeometry(WindowGeometry geometry) => _geometry = CreateGeometry((int)geometry.ContentBounds.Width, geometry);
        private static UiGeometrySnapshot CreateGeometry(int width, WindowGeometry? geometry = null) => new(
            geometry ?? new WindowGeometry(new LogicalBounds(0, 0, width, 240), 1), (uint)width, 268,
            ContentPixelWidth: (uint)width, ContentPixelHeight: 240, StatusBarHeight: 28);
        public void SetTitle(string title) { }
        public void Show() { }
        public void Invalidate() { }
        public void SetContinuousRendering(bool enabled) => LastContinuousRendering = enabled;
        public void Destroy() { }
        public void CaptureCallbackError(Exception error) => throw error;
    }

    private sealed class FakeRenderFactory : IUiRenderFactory
    {
        internal int DrawCount { get; private set; }
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) { }
        public void ValidatePreview(UiNativeTargetKind kind) { }
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) { }
        public IUiContentBinding PrepareContent(UiRoot root) => new EmptyBinding();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) => new FakeRenderSession(() => DrawCount++);
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw new NotSupportedException();
        public IUiPreviewRenderSession CreatePreviewSession() => throw new NotSupportedException();
    }

    private sealed class EmptyBinding : IUiContentBinding
    {
        public void ValidateAttachment(Control control) { }
        public Control? ContinuousControl => null;
        public void ReleaseReservation() { }
    }

    private sealed class FakeRenderSession(Action drew) : IUiRenderSession
    {
        public PlainTextPreparer? PrepareText => null;
        public InlineTextPreparer? PrepareInline => null;
        public TextEditorGeometryPreparer? PrepareEditor => null;
        public TextBoxGeometryPreparer? PrepareTextBox => null;
        public TextContentMeasurer? MeasureText => null;
        public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => null;
        public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => null;
        public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay,
            UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
        {
            drew();
            return true;
        }
        public UiRetirementResult Retire() => new(UiRetirementState.Retired);
        public void Dispose() { }
    }

    private sealed class GeometryChangingControl(Action onCapture) : Control
    {
        internal int CaptureCount { get; private set; }

        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default)
        {
            VerifyOwnerThread();
            CaptureCount++;
            if (CaptureCount == 1) onCapture();
            return new RectangleDrawing(new RgbColor(1, 2, 3));
        }
    }
}
