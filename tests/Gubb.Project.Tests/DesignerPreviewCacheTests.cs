using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class DesignerPreviewCacheTests
{
    [Test]
    public void Immutable_frame_is_reused_with_fresh_overlay_and_borrowed_provider_survives_invalidation()
    {
        var session = new PreviewSession();
        var rendering = new UiRendering(new PreviewFactory(session));
        using var root = new UiRoot();
        var label = new Label { Text = "Before" };
        SetBoundedBlock(label);
        root.Add(label);
        using var preview = rendering.CreatePreview(root, new LogicalBounds(0, 0, 240, 120));

        PreviewDrawing first = Capture(preview);
        Assert.That(first.Insertion, Is.Null);
        preview.SetInsertionHint(label);
        PreviewDrawing second = Capture(preview);
        Assert.That(second.Frame, Is.SameAs(first.Frame));
        Assert.That(second.Insertion, Is.Not.Null);
        Assert.That(session.OutstandingCaptureLeases, Is.EqualTo(3)); // cached owner plus two drawings

        label.Text = "After";
        Assert.That(session.OutstandingCaptureLeases, Is.EqualTo(3), "Invalidation must retain the provider while drawings borrow the old frame.");
        PreviewDrawing third = Capture(preview);
        Assert.That(third.Frame, Is.Not.SameAs(first.Frame));
        Assert.That(session.OutstandingCaptureLeases, Is.EqualTo(5));

        first.Dispose();
        second.Dispose();
        Assert.That(session.OutstandingCaptureLeases, Is.EqualTo(2), "The old frame's provider lease retires after its final borrow.");

        preview.SetViewport(new LogicalBounds(0, 0, 260, 120));
        PreviewDrawing fourth = Capture(preview);
        Assert.That(fourth.Frame, Is.Not.SameAs(third.Frame));
        UiRoot replacement = new();
        var replacementLabel = new Label { Text = "Replacement" };
        SetBoundedBlock(replacementLabel);
        replacement.Add(replacementLabel);
        UiRoot detached = preview.ReplaceContentForDesigner(replacement, static () => { });
        Assert.That(detached, Is.SameAs(root));
        PreviewDrawing fifth = Capture(preview);
        Assert.That(fifth.Frame, Is.Not.SameAs(fourth.Frame));

        third.Dispose();
        fourth.Dispose();
        fifth.Dispose();
        Assert.That(session.OutstandingCaptureLeases, Is.EqualTo(1), "The current cache keeps its provider until preview disposal.");
        preview.Dispose();
        Assert.That(session.OutstandingCaptureLeases, Is.Zero);
        Assert.That(session.SessionDisposeCount, Is.EqualTo(1));
        replacement.Dispose();
    }

    [Test]
    public void Immutable_composite_reuses_frames_while_nested_mutable_child_bypasses_reuse()
    {
        var comboSession = new PreviewSession();
        var comboRendering = new UiRendering(new PreviewFactory(comboSession));
        using var comboRoot = new UiRoot();
        var comboBox = new ComboBox(["one", "two"]);
        SetBoundedSize(comboBox);
        comboRoot.Add(comboBox);
        using (UiPreview preview = comboRendering.CreatePreview(comboRoot, new LogicalBounds(0, 0, 240, 100)))
        {
            PreviewDrawing first = Capture(preview);
            PreviewDrawing second = Capture(preview);
            Assert.That(second.Frame, Is.SameAs(first.Frame), "The existing ComboBox composite contains only immutable stock drawings.");
            first.Dispose();
            second.Dispose();
        }

        var customSession = new PreviewSession();
        var customRendering = new UiRendering(new PreviewFactory(customSession));
        using var customRoot = new UiRoot();
        customRoot.Add(new ProbeControl());
        using (UiPreview preview = customRendering.CreatePreview(customRoot, new LogicalBounds(0, 0, 180, 100)))
        {
            PreviewDrawing first = Capture(preview);
            PreviewDrawing second = Capture(preview);
            Assert.That(second.Frame, Is.Not.SameAs(first.Frame));
            first.Dispose();
            second.Dispose();
        }

        var nestedSession = new PreviewSession();
        var nestedRendering = new UiRendering(new PreviewFactory(nestedSession));
        using var nestedRoot = new UiRoot();
        var nestedComposite = new UiElement();
        SetBoundedBlock(nestedComposite);
        nestedComposite.Add(new ProbeControl());
        nestedRoot.Add(nestedComposite);
        using (UiPreview preview = nestedRendering.CreatePreview(nestedRoot, new LogicalBounds(0, 0, 240, 100)))
        {
            PreviewDrawing first = Capture(preview);
            PreviewDrawing second = Capture(preview);
            Assert.That(second.Frame, Is.Not.SameAs(first.Frame), "A nested custom mutable child must make the captured frame ineligible.");
            first.Dispose();
            second.Dispose();
        }
    }

    [Test]
    public void Transient_frame_and_provider_cleanup_failures_are_both_retained()
    {
        var session = new PreviewSession { ThrowOnLeaseDispose = true };
        var rendering = new UiRendering(new PreviewFactory(session));
        using var root = new UiRoot();
        var transient = new ProbeControl();
        root.Add(transient);
        using UiPreview preview = rendering.CreatePreview(root, new LogicalBounds(0, 0, 180, 100));
        transient.ThrowOnDispose = true;
        PreviewDrawing drawing = Capture(preview);

        AggregateException error = Assert.Throws<AggregateException>(drawing.Dispose)!;
        Assert.That(error.InnerExceptions, Has.Count.EqualTo(2));
        Assert.That(error.InnerExceptions.Select(exception => exception.Message),
            Is.EquivalentTo(new[] { "transient drawing cleanup", "capture provider cleanup" }));
        Assert.That(session.OutstandingCaptureLeases, Is.Zero);
    }

    private static PreviewDrawing Capture(UiPreview preview) =>
        (PreviewDrawing)preview.CaptureDrawing();

    private static void SetBoundedBlock(UiElement element)
    {
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        SetBoundedSize(element);
    }

    private static void SetBoundedSize(UiElement element)
    {
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(120));
        element.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
    }

    private sealed class PreviewFactory(PreviewSession session) : IUiRenderFactory
    {
        public void Validate(UiNativeTargetKind kind, UiFrameMode frame) => throw new NotSupportedException();
        public void ValidatePreview(UiNativeTargetKind kind) { }
        public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind) { }
        public IUiContentBinding PrepareContent(UiRoot root) => throw new NotSupportedException();
        public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding) => throw new NotSupportedException();
        public IUiDirectRenderSession CreateDirect(UiNativeTarget target) => throw new NotSupportedException();
        public IUiPreviewRenderSession CreatePreviewSession() => session;
    }

    private sealed class PreviewSession : IUiPreviewRenderSession
    {
        internal int OutstandingCaptureLeases { get; private set; }
        internal int SessionDisposeCount { get; private set; }
        internal bool ThrowOnLeaseDispose { get; init; }
        public PlainTextPreparer? PrepareText => null;
        public InlineTextPreparer? PrepareInline => null;
        public TextEditorGeometryPreparer? PrepareEditor => null;
        public TextBoxGeometryPreparer? PrepareTextBox => null;
        public TextContentMeasurer? MeasureText => static (_, _, fontSize, _, _, _) => new(40, 40, fontSize * 1.2);
        public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => null;
        public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => null;

        public IDisposable AcquireCaptureLease()
        {
            OutstandingCaptureLeases++;
            return new CaptureLease(this);
        }

        public void Dispose() => SessionDisposeCount++;

        private sealed class CaptureLease(PreviewSession owner) : IDisposable
        {
            private bool _disposed;
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                owner.OutstandingCaptureLeases--;
                if (owner.ThrowOnLeaseDispose) throw new InvalidOperationException("capture provider cleanup");
            }
        }
    }

    private sealed class ProbeControl : Control
    {
        internal ProbeControl()
        {
            Tag = "label";
            SetBoundedBlock(this);
        }

        internal bool ThrowOnDispose { get; set; }

        internal ProbeControl(bool throwOnDispose)
        {
            Tag = "label";
            ThrowOnDispose = throwOnDispose;
            SetBoundedBlock(this);
        }

        internal override ContentMeasurement MeasureContent(ContentMeasurementContext context, double availableWidth) => new(20, 20, 20);
        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) => new ProbeDrawing(ThrowOnDispose);
    }

    private sealed record ProbeDrawing(bool ThrowOnDispose) : ControlDrawing, IDisposable
    {
        internal override void Draw(IControlDrawingContext context, double width, double height) { }
        public void Dispose()
        {
            if (ThrowOnDispose) throw new InvalidOperationException("transient drawing cleanup");
        }
    }
}
