using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Ui;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class DragRepresentationCoverageTests
{
    private static readonly LogicalBounds Viewport = new(0, 0, 300, 100);

    [TestCase(true)]
    [TestCase(false)]
    public void RepresentationCapturesDetachedButtonAtThresholdAndTracksPointerWithViewportClip(bool explicitLocalBackground)
    {
        using var fixture = new Fixture();
        var prototype = new Button("snapshot caption");
        RgbaColor explicitBackground = new(18, 52, 86, 255);
        RgbaColor changedBackground = new(171, 205, 239, 255);
        if (explicitLocalBackground)
            prototype.LocalStyle.Set(StyleProperties.BackgroundColor, explicitBackground);
        var placement = new ControlPlacement(prototype, new LogicalBounds(5, 6, 20, 30));
        fixture.DragDrop.RegisterSource(fixture.Source, static () => "payload", fixture.Completions.Add, placement);

        Assert.That(fixture.Coordinator.PointerPressed(10, 10), Is.True);
        fixture.Coordinator.PointerMoved(13, 10);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
        fixture.Coordinator.PointerMoved(14, 10);
        var captured = fixture.DragDrop.CaptureVisual(Viewport);
        Assert.That(captured, Is.Not.Null);
        Assert.That(captured!.Value.Bounds, Is.EqualTo(new LogicalBounds(19, 16, 20, 30)));
        Assert.That(captured.Value.ContentBounds, Is.EqualTo(new LogicalBounds(0, 0, 20, 30)),
            "The generic drag visual keeps its drawing coordinates at the origin while its bounds follow the pointer.");
        Assert.That(captured.Value.Clip, Is.EqualTo(Viewport));
        Assert.That(captured.Value.Drawing, Is.TypeOf<ButtonDrawing>());
        ButtonDrawing capturedDrawing = (ButtonDrawing)captured.Value.Drawing!;
        RgbaColor? expectedDecorationBackground = explicitLocalBackground ? explicitBackground : null;
        RgbaColor? expectedDrawingBackground = explicitLocalBackground ? null : new RgbaColor(64, 64, 64, 255);
        Assert.That(captured.Value.Decoration?.Background, Is.EqualTo(expectedDecorationBackground));
        Assert.That(capturedDrawing.BackgroundColor, Is.EqualTo(expectedDrawingBackground));
        Assert.That(capturedDrawing.Caption, Is.EqualTo("snapshot caption"));
        Assert.That(captured.Value.RoundedClipReference, Is.Null,
            "The current detached Button drag route has no rounded clip to retain.");

        prototype.Caption = "mutated after capture";
        prototype.LocalStyle.Set(StyleProperties.BackgroundColor, changedBackground);
        fixture.Coordinator.PointerMoved(24, 20);
        var moved = fixture.DragDrop.CaptureVisual(Viewport);
        Assert.That(moved!.Value.Bounds, Is.EqualTo(new LogicalBounds(29, 26, 20, 30)));
        Assert.That(moved.Value.RoundedClipReference, Is.Null);
        ButtonDrawing movedDrawing = (ButtonDrawing)moved.Value.Drawing!;
        Assert.That(moved.Value.Decoration?.Background, Is.EqualTo(expectedDecorationBackground));
        Assert.That(movedDrawing.BackgroundColor, Is.EqualTo(expectedDrawingBackground));
        Assert.That(movedDrawing.Caption, Is.EqualTo("snapshot caption"));
        fixture.Coordinator.PointerReleased(24, 20);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
        Assert.That(fixture.Completions.Single().Kind, Is.EqualTo(DragCompletionKind.Rejected));
    }

    [Test]
    public void CancellingDragClearsCapturedRepresentationAndCompletesOnce()
    {
        using var fixture = new Fixture();
        var prototype = new Button("drag");
        fixture.DragDrop.RegisterSource(fixture.Source, static () => "payload", fixture.Completions.Add,
            new ControlPlacement(prototype, new LogicalBounds(0, 0, 20, 20)));
        fixture.Coordinator.PointerPressed(10, 10);
        fixture.Coordinator.PointerMoved(14, 10);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Not.Null);

        fixture.DragDrop.Cancel(DragCompletionReason.Cancelled);

        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
        Assert.That(fixture.Completions, Is.EqualTo([new DragCompletion(DragCompletionKind.Cancelled, DragCompletionReason.Cancelled)]));
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
    }

    [Test]
    public void TextEditorOwnersCaptureAuthoredRoundedDragSnapshotsAtTheirOriginalBounds()
    {
        AssertEditor(new TextBox { Text = "before" }, StyleProperties.TextBoxFrameWidth);
        AssertEditor(new TextEditor { Text = "before" }, StyleProperties.TextEditorFrameWidth);

        static void AssertEditor(Control editor, StyleProperty<double> frameWidthProperty)
        {
            using var root = new UiRoot();
            root.SetThemeStyleSheets([]);
            root.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            root.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
            root.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(40));
            root.LocalStyle.Set(LayoutProperties.PaddingLeft, 13d);
            root.LocalStyle.Set(LayoutProperties.PaddingTop, 7d);
            editor.AddClass("drag-editor");
            if (editor is TextBox)
            {
                editor.AddClass("drag-text-box");
            }
            editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(60));
            editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
            root.AddChild(editor);
            var rules = new List<StyleRule>
            {
                new(".drag-editor",
                new StyleDeclaration<double>(frameWidthProperty, StyleValue<double>.From(5)),
                new StyleDeclaration<double>(StyleProperties.BorderRadius, StyleValue<double>.From(8)))
            };
            if (editor is TextBox)
            {
                rules.Add(new StyleRule(".drag-text-box",
                    new StyleDeclaration<ControlAppearance>(StyleProperties.Appearance, StyleValue<ControlAppearance>.From(ControlAppearance.Auto)),
                    new StyleDeclaration<double>(LayoutProperties.PaddingLeft, StyleValue<double>.From(0)),
                    new StyleDeclaration<double>(LayoutProperties.PaddingTop, StyleValue<double>.From(0)),
                    new StyleDeclaration<double>(LayoutProperties.PaddingRight, StyleValue<double>.From(0)),
                    new StyleDeclaration<double>(LayoutProperties.PaddingBottom, StyleValue<double>.From(0)),
                    new StyleDeclaration<LayoutLength>(LayoutProperties.BorderLeftWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0))),
                    new StyleDeclaration<LayoutLength>(LayoutProperties.BorderTopWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0))),
                    new StyleDeclaration<LayoutLength>(LayoutProperties.BorderRightWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0))),
                    new StyleDeclaration<LayoutLength>(LayoutProperties.BorderBottomWidth, StyleValue<LayoutLength>.From(LayoutLength.Pixels(0)))));
            }
            root.SetStyleSheets([new StyleSheet(rules)]);

            using var coordinator = new ControlCoordinator(root, static () => { });
            coordinator.Update(new LogicalBounds(0, 0, 80, 40));
            using ControlFrame frame = coordinator.Capture();
            CapturedControl published = frame.Controls.Single(control => ReferenceEquals(control.Origin, editor));
            var (drawing, decoration, roundedClip) = editor.CaptureDragRepresentation(published.Bounds, null);

            Assert.That(published.Bounds, Is.EqualTo(new LogicalBounds(13, 7, 60, 30)));
            Assert.That(decoration?.Radius, Is.EqualTo(8));
            Assert.That(roundedClip, Is.EqualTo(Contour(0, 0, 60, 30, 8)));
            if (drawing is TextBoxDrawing textBoxDrawing)
            {
                Assert.That(textBoxDrawing.FrameWidth, Is.EqualTo(5));
                Assert.That(textBoxDrawing.RoundedFrameContour, Is.EqualTo(Contour(0, 0, 60, 30, 8)));
                Assert.That(textBoxDrawing.RoundedContentClip, Is.EqualTo(Contour(5, 5, 50, 20, 3)));
                ChangeSourceText();
                Assert.That(textBoxDrawing.Text, Is.EqualTo("before"), "The captured drag drawing must not follow later source edits.");
            }
            else
            {
                Assert.That(drawing, Is.TypeOf<TextEditorDrawing>());
                var textEditorDrawing = (TextEditorDrawing)drawing;
                Assert.That(textEditorDrawing.FrameWidth, Is.EqualTo(5));
                Assert.That(textEditorDrawing.RoundedFrameContour, Is.EqualTo(Contour(0, 0, 60, 30, 8)));
                Assert.That(textEditorDrawing.RoundedContentClip, Is.EqualTo(Contour(5, 5, 50, 20, 3)));
                ChangeSourceText();
                Assert.That(textEditorDrawing.Text, Is.EqualTo("before"), "The captured drag drawing must not follow later source edits.");
            }
            Assert.That(decoration, Is.Not.Null);

            void ChangeSourceText()
            {
                if (editor is TextBox textBox) textBox.Text = "after";
                else ((TextEditor)editor).Text = "after";
            }

            static RoundedBoxContour Contour(double x, double y, double width, double height, double radius)
            {
                var corner = new RoundedCornerRadii(radius, radius);
                return new RoundedBoxContour(new LogicalBounds(x, y, width, height), corner, corner, corner, corner);
            }
        }
    }

    [Test]
    public void Derived_button_drag_base_marker_retains_button_stock_face_and_css_decoration()
    {
        var button = new DrawingButton("Move me");
        RgbaColor background = new(18, 52, 86, 255);
        button.LocalStyle.Set(StyleProperties.BackgroundColor, background);
        button.LocalStyle.Set(StyleProperties.BorderRadius, 6d);

        (ControlDrawing drawing, CapturedBoxDecoration? decoration, RoundedBoxContour? roundedClip) =
            button.CaptureDragRepresentation(new LogicalBounds(0, 0, 80, 28), null, prepareTextBox: null);

        Assert.That(drawing, Is.TypeOf<SequentialControlDrawing>());
        SequentialControlDrawing sequence = (SequentialControlDrawing)drawing;
        ButtonDrawing stock = sequence.Drawings.OfType<ButtonDrawing>().Single();
        Assert.That(stock.BackgroundColor, Is.Null,
            "The Button's authored background is carried by the captured CSS decoration, not painted twice.");
        Assert.That(decoration?.Background, Is.EqualTo(background));
        Assert.That(decoration?.Radius, Is.EqualTo(6));
        Assert.That(roundedClip, Is.Null);
        Assert.That(sequence.Drawings.OfType<CustomControlDrawing>().Single().Commands.ToArray(),
            Has.Some.TypeOf<CustomFillRectangle>());
    }

    [Test]
    public void Derived_button_drag_reuses_stock_drawing_at_each_base_marker()
    {
        var button = new DrawingAroundStockButton("Move me");

        (ControlDrawing drawing, _, _) = button.CaptureDragRepresentation(
            new LogicalBounds(0, 0, 80, 28), null, prepareTextBox: null);

        Assert.That(drawing, Is.TypeOf<SequentialControlDrawing>());
        ControlDrawing[] parts = ((SequentialControlDrawing)drawing).Drawings.ToArray();
        Assert.That(parts.Select(part => part.GetType()),
            Is.EqualTo([typeof(ButtonDrawing), typeof(CustomControlDrawing), typeof(ButtonDrawing)]));
        Assert.That(parts[0], Is.SameAs(parts[2]),
            "Both base markers reuse the one captured stock drawing while preserving command order.");
    }

    [Test]
    public void SourceBelowThresholdDispatchesClickWithoutCreatingDragVisual()
    {
        using var fixture = new Fixture();
        int clicks = 0;
        fixture.DragDrop.RegisterSourceWithClick(fixture.Source, static () => "unused", () => clicks++, fixture.Completions.Add);
        fixture.Coordinator.PointerPressed(10, 10);
        fixture.Coordinator.PointerMoved(12, 10);
        Assert.That(fixture.DragDrop.CaptureVisual(Viewport), Is.Null);
        fixture.Coordinator.PointerReleased(12, 10);

        Assert.That(clicks, Is.EqualTo(1));
        Assert.That(fixture.Completions, Is.Empty);
        Assert.That(fixture.CaptureReleases, Is.EqualTo(1));
    }

    [Test]
    public void ExplicitRepresentationRejectsUnsupportedAttachedAndInvalidGeometry()
    {
        using var fixture = new Fixture();
        var unsupported = new LinkLabel("link");
        Assert.That(() => fixture.DragDrop.RegisterSource(fixture.Source, static () => "payload", null,
            new ControlPlacement(unsupported, new LogicalBounds(0, 0, 20, 20))), Throws.TypeOf<NotSupportedException>());

        var attached = new Button("attached");
        fixture.Root.AddChild(attached);
        Assert.That(() => fixture.DragDrop.RegisterSource(fixture.Source, static () => "payload", null,
            new ControlPlacement(attached, new LogicalBounds(0, 0, 20, 20))), Throws.ArgumentException);

        var zeroSize = new Button("zero");
        Assert.That(() => fixture.DragDrop.RegisterSource(fixture.Source, static () => "payload", null,
            new ControlPlacement(zeroSize, new LogicalBounds(0, 0, 0, 20))), Throws.ArgumentException);
    }

    private sealed class DrawingAroundStockButton(string caption) : Button(caption)
    {
        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            base.BuildContentDrawing(input, drawing);
            drawing.FillRectangle(new LogicalBounds(1, 1, 2, 2), new RgbColor(1, 2, 3));
            base.BuildContentDrawing(input, drawing);
        }
    }

    private sealed class Fixture : IDisposable
    {
        internal UiRoot Root { get; } = new();
        internal Button Source { get; } = new("source");
        internal ControlCoordinator Coordinator { get; }
        internal UiDragDrop DragDrop { get; }
        internal List<DragCompletion> Completions { get; } = [];
        internal int CaptureReleases { get; private set; }

        internal Fixture()
        {
            Root.AddChild(Source);
            Coordinator = new ControlCoordinator([new(Source, new LogicalBounds(0, 0, 40, 40))], null, static () => { }, Root);
            Coordinator.Update(Viewport);
            DragDrop = new UiDragDrop(Root, Environment.CurrentManagedThreadId,
                () => CaptureReleases++, static _ => { }, static () => { });
            Coordinator.BindDragDrop(DragDrop);
        }

        public void Dispose()
        {
            DragDrop.Close();
            Coordinator.Dispose();
        }
    }

    private sealed class DrawingButton(string caption) : Button(caption)
    {
        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            drawing.FillRectangle(new LogicalBounds(2, 3, 4, 5), new RgbColor(9, 8, 7));
            base.BuildContentDrawing(input, drawing);
        }
    }
}

[TestFixture]
public sealed class LinkLabelInputCoverageTests
{
    [Test]
    public void PointerPressAndReleaseDispatchesOneLocalClickAndClearsPressedState()
    {
        using var fixture = new Fixture();
        int clicks = 0;
        fixture.Link.Click += (_, _) => clicks++;
        Assert.That(fixture.Coordinator.PointerPressed(5, 5), Is.True);
        Assert.That(fixture.Link.IsInputPressPressed, Is.True);
        fixture.Coordinator.PointerReleased(5, 5);
        Assert.That(fixture.Link.IsInputPressPressed, Is.False);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void PointerReleaseOutsideLabelDoesNotDispatchClick()
    {
        using var fixture = new Fixture();
        int clicks = 0; fixture.Link.Click += (_, _) => clicks++;
        fixture.Coordinator.PointerPressed(5, 5);
        fixture.Coordinator.PointerReleased(80, 50);
        Assert.That(clicks, Is.Zero);
        Assert.That(fixture.Link.IsInputPressPressed, Is.False);
    }

    [Test]
    public void DisablingLinkDuringPointerCaptureSuppressesClick()
    {
        using var fixture = new Fixture();
        int clicks = 0; fixture.Link.Click += (_, _) => clicks++;
        fixture.Coordinator.PointerPressed(5, 5);
        fixture.Link.IsEnabled = false;
        fixture.Coordinator.PointerReleased(5, 5);
        Assert.That(clicks, Is.Zero);
        Assert.That(fixture.Link.IsInputPressPressed, Is.False);
    }

    [Test]
    public void DetachingLinkDuringPointerCaptureSuppressesClick()
    {
        using var fixture = new Fixture();
        int clicks = 0; fixture.Link.Click += (_, _) => clicks++;
        fixture.Coordinator.PointerPressed(5, 5);
        fixture.Root.RemoveChild(fixture.Link);
        fixture.Coordinator.PointerReleased(5, 5);
        Assert.That(clicks, Is.Zero);
        Assert.That(fixture.Link.IsInputPressPressed, Is.False);
    }

    [Test]
    public void OnlyAnIdleAnchorActivatesOnPlainEnter()
    {
        using var fixture = new Fixture();
        int clicks = 0;
        fixture.Link.Click += (_, _) => clicks++;
        fixture.Link.Tag = "span";
        Assert.That(fixture.Coordinator.SetKeyboardTarget(fixture.Link), Is.True);
        Assert.That(Enter(), Is.False);

        fixture.Link.Tag = "a";
        Assert.That(Enter(), Is.True);
        Assert.That(Enter(repeat: true), Is.False);
        Assert.That(Enter(shift: true), Is.False);
        Assert.That(clicks, Is.EqualTo(1));

        fixture.Coordinator.SpacePressed(false);
        Assert.That(Enter(), Is.False);
        fixture.Coordinator.SpaceReleased();
        Assert.That(clicks, Is.EqualTo(2));

        bool Enter(bool repeat = false, bool shift = false) =>
            fixture.Coordinator.HandleFocusedKey(EditorKey.Enter, repeat, shift,
                control: false, alt: false, super: false, shortcut: false);
    }

    [Test]
    public void SpaceActivationDispatchesClickForFocusedLinkLabel()
    {
        using var fixture = new Fixture();
        int clicks = 0; fixture.Link.Click += (_, _) => clicks++;
        fixture.Coordinator.SetKeyboardFocus(true);
        Assert.That(fixture.Coordinator.SetKeyboardTarget(fixture.Link), Is.True);
        fixture.Coordinator.SpacePressed(false);
        Assert.That(fixture.Link.IsInputPressPressed, Is.True);
        fixture.Coordinator.SpaceReleased();
        Assert.That(fixture.Link.IsInputPressPressed, Is.False);
        Assert.That(clicks, Is.EqualTo(1));
    }

    [Test]
    public void MouseLinkPressReentersAfterLeavingWhileSpacePressIsIgnored()
    {
        using var fixture = new Fixture();
        int clicks = 0;
        fixture.Link.Click += (_, _) => clicks++;

        Assert.That(fixture.Coordinator.PointerPressed(5, 5), Is.True);
        Assert.That(fixture.Link.IsInputPressPressed, Is.True);
        fixture.Coordinator.SpacePressed(isRepeat: false);
        fixture.Coordinator.SpaceReleased();
        Assert.That(fixture.Link.IsInputPressPressed, Is.True, "Space must not retire the mouse-owned press.");
        Assert.That(clicks, Is.Zero);

        fixture.Coordinator.PointerMoved(80, 30);
        Assert.That(fixture.Link.IsInputPressPressed, Is.False);
        fixture.Coordinator.PointerMoved(5, 5);
        Assert.That(fixture.Link.IsInputPressPressed, Is.True, "re-entering the original link restores its pressed state.");
        Assert.That(clicks, Is.Zero);

        fixture.Coordinator.PointerReleased(5, 5);
        Assert.That(fixture.Link.IsInputPressPressed, Is.False);
        Assert.That(clicks, Is.EqualTo(1));
        fixture.Coordinator.PointerReleased(5, 5);
        Assert.That(clicks, Is.EqualTo(1), "a duplicate release cannot repeat the local action.");
        Assert.That(fixture.Coordinator.HasMouseInteraction, Is.False);
    }

    [Test]
    public void LinkLabelRejectsMultilineAndMalformedUtf16Text()
    {
        Assert.That(() => new LinkLabel("one\ntwo"), Throws.ArgumentException);
        var link = new LinkLabel("valid");
        Assert.That(() => link.Text = "bad\uD800", Throws.ArgumentException);
    }

    private sealed class Fixture : IDisposable
    {
        private static readonly LogicalBounds Viewport = new(0, 0, 120, 40);
        internal UiRoot Root { get; } = new();
        internal LinkLabel Link { get; } = new("Open locally") { IsTabStop = true };
        internal ControlCoordinator Coordinator { get; }

        internal Fixture()
        {
            Root.AddChild(Link);
            Coordinator = new ControlCoordinator([new(Link, new LogicalBounds(0, 0, 60, 24))], null, static () => { }, Root);
            Coordinator.Update(Viewport);
            Coordinator.SetKeyboardFocus(true);
        }

        public void Dispose() => Coordinator.Dispose();
    }
}
