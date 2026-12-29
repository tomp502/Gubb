using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Hosting.Vulkan;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class DesignerPreviewCacheTests
{
    [Test]
    public void First_preview_capture_resolves_search_field_component_styles_within_its_private_tree()
    {
        var session = new PreviewSession();
        var rendering = new UiRendering(new PreviewFactory(session));
        using var root = new UiRoot();
        root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var searchField = new Gubb.SearchField.SearchField();
        searchField.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        root.AddChild(searchField);
        var sibling = new UiElement { Tag = "div" };
        sibling.AddClass("search-field");
        SetBoundedBlock(sibling);
        root.AddChild(sibling);
        using var preview = rendering.CreatePreview(root, new LogicalBounds(0, 0, 240, 100));

        using PreviewDrawing first = Capture(preview);
        UiElement privateRoot = UiNode.EnumerateAllElements(searchField)
            .Single(element => element.HasClass("search-field"));
        Assert.That(privateRoot.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> background), Is.True);
        Assert.That(background.Value, Is.EqualTo(new RgbaColor(0xed, 0xf2, 0xf7, 255)));
        IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)> placements =
            preview.GetDesignerInsertionPlacements(root)!;
        Assert.That(placements[searchField].Bounds.Height, Is.EqualTo(52));
        Assert.That(sibling.TryGetEffectiveStyle(StyleProperties.BackgroundColor,
            out EffectiveStyle<RgbaColor?> siblingBackground), Is.True);
        Assert.That(siblingBackground.Value, Is.Null);
    }

    [Test]
    public void Vulkan_preview_session_rejects_wrong_thread_disposal_and_stops_measurement_after_owner_disposal()
    {
        IUiPreviewRenderSession session = VulkanHosting.CreateRendering().Factory.CreatePreviewSession();
        TextContentMeasurer measure = session.MeasureText!;

        try
        {
            Assert.That(measure("preview", null, 12, wrap: false).LineHeight, Is.GreaterThan(0));
            Exception? wrongThread = Task.Run(() => CaptureFailure(session.Dispose)).GetAwaiter().GetResult();
            Assert.That(wrongThread, Is.TypeOf<InvalidOperationException>());
            Assert.That(wrongThread!.Message, Is.EqualTo("The Vulkan preview renderer is owner-thread-only."));
            Assert.That(measure("owner thread", null, 12, wrap: false).LineHeight, Is.GreaterThan(0));

            session.Dispose();
            Assert.That(() => measure("disposed", null, 12, wrap: false), Throws.TypeOf<ObjectDisposedException>());
            session.Dispose();
        }
        finally
        {
            session.Dispose();
        }

        static Exception? CaptureFailure(Action action)
        {
            try
            {
                action();
                return null;
            }
            catch (Exception error)
            {
                return error;
            }
        }
    }

    [Test]
    public void Immutable_frame_reuses_overlays_and_borrows_survive_invalidation_and_preview_disposal()
    {
        var session = new PreviewSession();
        var rendering = new UiRendering(new PreviewFactory(session));
        using var root = new UiRoot();
        using var outerRoot = new UiRoot();
        var outerStyleResolver = new StyleResolver();
        var label = new Label { Text = "Before" };
        SetBoundedBlock(label);
        root.AddChild(label);
        using var preview = rendering.CreatePreview(root, new LogicalBounds(0, 0, 240, 120));
        outerRoot.AddChild(preview);
        outerStyleResolver.Update(outerRoot, 240, 120);

        PreviewDrawing first = Capture(preview);
        Assert.That(first.Insertion, Is.Null);
        preview.SetInsertionHint(label);
        PreviewDrawing second = Capture(preview);
        Assert.That(second.Frame, Is.SameAs(first.Frame));
        Assert.That(second.Insertion, Is.Not.Null);
        PreviewOverlayAppearance originalAppearance = second.Appearance;
        preview.HighlightedElement = label;
        preview.LocalStyle.Set(StyleProperties.PreviewSelectionColor, new RgbColor(0x12, 0x34, 0x56));
        preview.LocalStyle.Set(StyleProperties.PreviewSelectionThickness, 3.5);
        preview.LocalStyle.Set(StyleProperties.PreviewInsertionColor, new RgbColor(0x65, 0x43, 0x21));
        preview.LocalStyle.Set(StyleProperties.PreviewInsertionThickness, 4.25);
        outerStyleResolver.Update(outerRoot, 240, 120);
        PreviewDrawing styled = Capture(preview);
        Assert.That(styled.Frame, Is.SameAs(second.Frame), "Paint-only overlay styles reuse the captured content frame.");
        Assert.That(styled.Selected, Is.Not.Null);
        Assert.That(styled.Insertion, Is.Not.Null);
        Assert.That(styled.Appearance.SelectionColor, Is.EqualTo(new RgbColor(0x12, 0x34, 0x56)));
        Assert.That(styled.Appearance.SelectionThickness, Is.EqualTo(3.5));
        Assert.That(styled.Appearance.InsertionColor, Is.EqualTo(new RgbColor(0x65, 0x43, 0x21)));
        Assert.That(styled.Appearance.InsertionThickness, Is.EqualTo(4.25));
        Assert.That(second.Appearance, Is.EqualTo(originalAppearance), "A retained preview drawing keeps its captured appearance.");

        Assert.That(preview.LocalStyle.Clear(StyleProperties.PreviewSelectionColor), Is.True);
        Assert.That(preview.LocalStyle.Clear(StyleProperties.PreviewSelectionThickness), Is.True);
        Assert.That(preview.LocalStyle.Clear(StyleProperties.PreviewInsertionColor), Is.True);
        Assert.That(preview.LocalStyle.Clear(StyleProperties.PreviewInsertionThickness), Is.True);
        outerStyleResolver.Update(outerRoot, 240, 120);
        PreviewDrawing reset = Capture(preview);
        Assert.That(reset.Frame, Is.SameAs(second.Frame), "Resetting paint-only overlay styles keeps the same content frame.");
        Assert.That(reset.Appearance.SelectionColor, Is.EqualTo(new RgbColor(0xff, 0xd2, 0x3c)));
        Assert.That(reset.Appearance.SelectionThickness, Is.EqualTo(2));
        Assert.That(reset.Appearance.InsertionColor, Is.EqualTo(new RgbColor(0x23, 0xdc, 0xeb)));
        Assert.That(reset.Appearance.InsertionThickness, Is.EqualTo(2));
        Assert.That(second.Appearance, Is.EqualTo(originalAppearance));
        styled.Dispose();
        reset.Dispose();

        label.Text = "After";
        PreviewDrawing third = Capture(preview);
        Assert.That(third.Frame, Is.Not.SameAs(first.Frame));

        first.Dispose();
        second.Dispose();

        preview.SetViewport(new LogicalBounds(0, 0, 260, 120));
        PreviewDrawing fourth = Capture(preview);
        Assert.That(fourth.Frame, Is.Not.SameAs(third.Frame));
        UiRoot replacement = new();
        var replacementLabel = new Label { Text = "Replacement" };
        SetBoundedBlock(replacementLabel);
        replacement.AddChild(replacementLabel);
        UiRoot detached = preview.ReplaceContentForDesigner(replacement, static () => { });
        Assert.That(detached, Is.SameAs(root));
        PreviewDrawing fifth = Capture(preview);
        Assert.That(fifth.Frame, Is.Not.SameAs(fourth.Frame));

        third.Dispose();
        fourth.Dispose();
        Exception? wrongThreadBorrow = Task.Run(() =>
        {
            try { fifth.Dispose(); return null; }
            catch (Exception error) { return error; }
        }).GetAwaiter().GetResult();
        Assert.That(wrongThreadBorrow, Is.TypeOf<InvalidOperationException>());
        Assert.That(wrongThreadBorrow!.Message, Is.EqualTo("A cached preview frame must be released on its owning thread."));
        preview.Dispose();
        Assert.That(session.SessionDisposeCount, Is.EqualTo(1));
        fifth.Dispose();
        replacement.Dispose();
    }

    [Test]
    public void Inline_paragraph_preview_reuses_the_captured_frame()
    {
        UiRendering rendering = VulkanHosting.CreateRendering();
        using var root = new UiRoot();
        using var outerRoot = new UiRoot();
        var paragraph = new UiElement { Tag = "p" };
        SetBoundedBlock(paragraph);
        paragraph.AddChild(new UiText("Inline paragraph"));
        root.AddChild(paragraph);
        using var preview = rendering.CreatePreview(root, new LogicalBounds(0, 0, 180, 60));
        outerRoot.AddChild(preview);
        new StyleResolver().Update(outerRoot, 180, 60);

        PreviewDrawing first = Capture(preview);
        PreviewDrawing second = Capture(preview);

        Assert.That(first.Frame.DrawOrder.Any(control => control.Drawing is PreparedInlineDrawing), Is.True,
            "The public preview route captures the paragraph as immutable inline drawing data.");
        Assert.That(second.Frame, Is.SameAs(first.Frame));
        first.Dispose();
        second.Dispose();
    }

    [Test]
    public void Immutable_composite_reuses_frames_while_nested_mutable_child_bypasses_reuse()
    {
        var comboSession = new PreviewSession();
        var comboRendering = new UiRendering(new PreviewFactory(comboSession));
        using var comboRoot = new UiRoot();
        var comboBox = new ComboBox(["one", "two"]);
        SetBoundedSize(comboBox);
        comboRoot.AddChild(comboBox);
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
        customRoot.AddChild(new ProbeControl());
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
        nestedComposite.AddChild(new ProbeControl());
        nestedRoot.AddChild(nestedComposite);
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
    public void Designer_insertion_placements_keep_full_bounds_and_follow_replaced_content()
    {
        var session = new PreviewSession();
        var rendering = new UiRendering(new PreviewFactory(session));
        using var root = new UiRoot();
        var parent = new UiElement();
        SetBoundedBlock(parent);
        var label = new Label { Text = "Original" };
        SetBoundedBlock(label);
        parent.AddChild(label);
        root.AddChild(parent);
        using var replacement = new UiRoot();
        using var preview = rendering.CreatePreview(root, new LogicalBounds(0, 0, 60, 80));

        IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)> visible =
            preview.GetDesignerInsertionPlacements(root)!;
        Assert.That(visible.ContainsKey(parent), Is.True);
        Assert.That(visible.ContainsKey(label), Is.True);
        Assert.That(visible[parent].Bounds.Width, Is.EqualTo(120));
        Assert.That(visible[parent].Clip.Width, Is.EqualTo(60));
        Assert.That(visible[label].Bounds.Width, Is.EqualTo(120));
        Assert.That(visible[label].Clip.Width, Is.EqualTo(60));
        Assert.That(visible[label].Bounds.Contains(80, 10), Is.True);
        Assert.That(visible[label].Clip.Contains(80, 10), Is.False);

        var replacementLabel = new Label { Text = "Replacement" };
        SetBoundedBlock(replacementLabel);
        replacement.AddChild(replacementLabel);
        Assert.That(preview.ReplaceContentForDesigner(replacement, static () => { }), Is.SameAs(root));
        Assert.That(preview.GetDesignerInsertionPlacements(root), Is.Null);
        IReadOnlyDictionary<UiElement, (LogicalBounds Bounds, LogicalBounds Clip)> current =
            preview.GetDesignerInsertionPlacements(replacement)!;
        Assert.That(current.ContainsKey(replacementLabel), Is.True);
        Assert.That(current.ContainsKey(label), Is.False);
    }

    [Test]
    public void Transient_frame_cleanup_is_direct_and_session_cleanup_occurs_on_preview_disposal()
    {
        var session = new PreviewSession { ThrowOnDispose = true };
        var rendering = new UiRendering(new PreviewFactory(session));
        using var root = new UiRoot();
        var transient = new ProbeControl();
        root.AddChild(transient);
        using UiPreview preview = rendering.CreatePreview(root, new LogicalBounds(0, 0, 180, 100));
        transient.ThrowOnDispose = true;
        PreviewDrawing drawing = Capture(preview);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(drawing.Dispose)!;
        Assert.That(error.Message, Is.EqualTo("transient drawing cleanup"));

        InvalidOperationException sessionError = Assert.Throws<InvalidOperationException>(preview.Dispose)!;
        Assert.That(sessionError.Message, Is.EqualTo("capture provider cleanup"));
        Assert.That(session.SessionDisposeCount, Is.EqualTo(1));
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
        internal int SessionDisposeCount { get; private set; }
        internal bool ThrowOnDispose { get; init; }
        public PlainTextPreparer? PrepareText => null;
        public InlineTextPreparer? PrepareInline => null;
        public TextEditorGeometryPreparer? PrepareEditor => null;
        public TextBoxGeometryPreparer? PrepareTextBox => null;
        public TextContentMeasurer? MeasureText => static (_, _, fontSize, _, _, _, _, _) => new(40, 40, fontSize * 1.2);
        public InlineTextMaxContentMeasurer? MeasureInlineMaxContent => null;
        public InlineTextIntrinsicMeasurer? MeasureInlineIntrinsic => null;

        public void Dispose()
        {
            SessionDisposeCount++;
            if (ThrowOnDispose) throw new InvalidOperationException("capture provider cleanup");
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
