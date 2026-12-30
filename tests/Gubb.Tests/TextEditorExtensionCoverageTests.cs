using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.TextLayout;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TextEditorExtensionCoverageTests
{
    [Test]
    public void Protected_viewport_keeps_logical_lines_and_utf16_hard_break_ranges()
    {
        using var preparation = CreatePreparation();
        using var root = new UiRoot();
        var editor = CreateEditor("a\r\nb\n", 120, 50);
        root.AddChild(editor);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareEditor: preparation.PrepareEditor);
        LogicalBounds viewport = new(0, 0, 160, 80);
        coordinator.Update(viewport);

        using (coordinator.Capture()) { }
        TextEditorViewport snapshot = editor.LastViewport!;

        Assert.That(snapshot.LogicalLineCount, Is.EqualTo(3));
        Assert.That(snapshot.VisibleRows.Select(row => (row.LogicalLine, row.IsFirstVisualRow,
                row.Start, row.End, row.BreakEnd)),
            Is.EqualTo(new[] { (0, true, 0, 1, 3), (1, true, 3, 4, 5), (2, true, 5, 5, 5) }));
        Assert.That(snapshot.VisibleRows.Select(row => (row.Top, row.Baseline, row.Height)),
            Is.EqualTo(new[] { (0d, 7.5d, 10d), (10d, 17.5d, 10d), (20d, 27.5d, 10d) }));

        editor.Text = string.Empty;
        coordinator.Update(viewport);
        using (coordinator.Capture()) { }
        snapshot = editor.LastViewport!;

        Assert.That(snapshot.LogicalLineCount, Is.EqualTo(1));
        Assert.That(snapshot.VisibleRows.Select(row => (row.LogicalLine, row.IsFirstVisualRow,
            row.Start, row.End, row.BreakEnd)), Is.EqualTo(new[] { (0, true, 0, 0, 0) }));
    }

    [Test]
    public void Protected_viewport_keeps_wrapped_identity_and_scroll_adjusted_partial_rows()
    {
        using var preparation = CreatePreparation();
        using var root = new UiRoot();
        var wrapped = CreateEditor("aaaa", 16, 30);
        wrapped.WordWrap = true;
        root.AddChild(wrapped);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareEditor: preparation.PrepareEditor);
        LogicalBounds viewport = new(0, 0, 80, 60);
        coordinator.Update(viewport);

        using (coordinator.Capture()) { }
        Assert.That(wrapped.LastViewport!.VisibleRows.Select(row =>
                (row.LogicalLine, row.IsFirstVisualRow, row.Start, row.End, row.BreakEnd)),
            Is.EqualTo(new[] { (0, true, 0, 2, 2), (0, false, 2, 4, 4) }));

        using var scrollingRoot = new UiRoot();
        var scrolling = CreateEditor("0\n1\n2\n3", 80, 25);
        scrolling.ShowVerticalScrollBar = false;
        scrollingRoot.AddChild(scrolling);
        using var scrollingCoordinator = new ControlCoordinator(scrollingRoot, static () => { },
            prepareEditor: preparation.PrepareEditor);
        LogicalBounds scrollingViewport = new(0, 0, 100, 40);
        scrollingCoordinator.Update(scrollingViewport);
        using (scrollingCoordinator.Capture()) { }

        scrollingCoordinator.PointerWheelDistance(2, 2, 0, 2.5);
        using (scrollingCoordinator.Capture()) { }
        TextEditorViewport scrolled = scrolling.LastViewport!;

        Assert.That(scrolled.VerticalScrollOffset, Is.EqualTo(2.5).Within(0.001));
        Assert.That(scrolled.VisibleRows[0].Top, Is.EqualTo(-2.5).Within(0.001));
        Assert.That(scrolled.VisibleRows[0].Baseline, Is.EqualTo(5).Within(0.001));
        Assert.That(scrolled.VisibleRows[^1].Top + scrolled.VisibleRows[^1].Height,
            Is.GreaterThan(scrolled.TextBounds.Bottom));
    }

    [Test]
    public void Editable_geometry_uses_fractional_spacing_and_hit_tests_zero_height_rows()
    {
        using var preparation = CreatePreparation();
        using var root = new UiRoot();
        ProbeTextEditor editor = CreateEditor("a\nb\nc", 80, 40);
        editor.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Pixels(0.25));
        editor.LocalStyle.Set(StyleProperties.LetterSpacing, 0.5d);
        root.AddChild(editor);

        var spacings = new List<TextSpacing>();
        TextEditorGeometry Prepare(string text, double size, double width, bool wrap, FontWeight weight,
            IReadOnlyList<(int Start, int Length)>? boldRuns = null, string? fontFamily = "Fixture Sans",
            TextSpacing spacing = default)
        {
            spacings.Add(spacing);
            return preparation.PrepareEditor(text, size, width, wrap, weight, boldRuns, fontFamily, spacing);
        }

        using var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: Prepare);
        LogicalBounds viewport = new(0, 0, 100, 60);
        coordinator.Update(viewport);
        using (coordinator.Capture()) { }

        Assert.That(spacings, Does.Contain(new TextSpacing(0.25, 0.5)));
        editor.PointerDown(0, 0.3, viewport, extend: false);
        Assert.That(editor.Caret, Is.EqualTo(2));

        editor.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Pixels(0));
        coordinator.Update(viewport);
        using (coordinator.Capture()) { }
        Assert.That(spacings, Does.Contain(new TextSpacing(0, 0.5)));
        editor.PointerDown(0, 0, viewport, extend: false);
        Assert.That(editor.Caret, Is.EqualTo(4));

        editor.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Normal);
        editor.LocalStyle.Set(StyleProperties.LetterSpacing, null);
        coordinator.Update(viewport);
        using (coordinator.Capture()) { }
        Assert.That(spacings[^1], Is.EqualTo(default(TextSpacing)));
    }

    [Test]
    public void Protected_viewport_tracks_horizontal_scroll_and_rebuilds_after_resize_wrap_and_font_change()
    {
        var shaper = new TestShaper();
        using var preparation = new TextPreparation(shaper);
        using var root = new UiRoot();
        var editor = CreateEditor("aa bb cc dd", 42, 30);
        editor.ShowHorizontalScrollBar = false;
        root.AddChild(editor);
        int prepareCount = 0;
        TextEditorGeometry Prepare(string text, double size, double width, bool wrap, FontWeight weight,
            IReadOnlyList<(int Start, int Length)>? boldRuns = null, string? fontFamily = "Fixture Sans",
            TextSpacing spacing = default)
        {
            prepareCount++;
            return preparation.PrepareEditor(text, size, width, wrap, weight, boldRuns, fontFamily, spacing);
        }

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareEditor: Prepare, prepareTextBox: preparation.PrepareTextBox);
        LogicalBounds viewport = new(0, 0, 100, 50);
        coordinator.Update(viewport);
        using (coordinator.Capture()) { }
        editor.Select(1, 2);
        using (coordinator.Capture()) { }
        int anchor = editor.SelectionAnchor;
        int caret = editor.Caret;
        string text = editor.Text;

        coordinator.PointerWheelDistance(2, 2, 5, 0);
        using (coordinator.Capture()) { }
        Assert.That(editor.LastViewport!.HorizontalScrollOffset, Is.EqualTo(5).Within(0.001));

        editor.WordWrap = true;
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(28));
        coordinator.Update(viewport);
        using (coordinator.Capture()) { }
        int wrappedRowCount = editor.LastViewport!.VisibleRows.Count;
        Assert.That(wrappedRowCount, Is.GreaterThan(1));

        editor.LocalStyle.Set(StyleProperties.FontSize, 20d);
        coordinator.Update(viewport);
        using (coordinator.Capture()) { }
        TextEditorViewport largerFont = editor.LastViewport!;

        Assert.That(prepareCount, Is.GreaterThan(1));
        Assert.That(largerFont.VisibleRows[0].Height, Is.EqualTo(20).Within(0.001));
        Assert.That(editor.Text, Is.EqualTo(text));
        Assert.That(editor.SelectionAnchor, Is.EqualTo(anchor));
        Assert.That(editor.Caret, Is.EqualTo(caret));

        shaper.MetricScale = 1.5;
        coordinator.InvalidateScaleDependentTextGeometry();
        coordinator.Update(viewport);
        using (coordinator.Capture()) { }
        TextEditorViewport scaled = editor.LastViewport!;

        Assert.That(prepareCount, Is.GreaterThan(3));
        Assert.That(scaled.VisibleRows[0].Height, Is.EqualTo(30).Within(0.001));
        Assert.That(scaled.VisibleRows[0].Baseline, Is.EqualTo(22.5).Within(0.001));
        Assert.That(editor.Text, Is.EqualTo(text));
        Assert.That(editor.SelectionAnchor, Is.EqualTo(anchor));
        Assert.That(editor.Caret, Is.EqualTo(caret));
    }

    [Test]
    public void Captured_editor_text_uses_padding_font_baseline_clip_and_frozen_draw_order()
    {
        using var preparation = CreatePreparation();
        using var root = new UiRoot();
        var outer = new UiElement();
        outer.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        outer.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(90));
        outer.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        var pane = new UiElement();
        pane.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        pane.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(50));
        pane.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Auto);
        pane.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Auto);
        var content = new UiElement();
        content.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        content.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(140));
        var editor = CreateEditor("stock", 140, 80);
        editor.LocalStyle.Set(StyleProperties.FontSize, 12d);
        editor.LocalStyle.Set(LayoutProperties.PaddingLeft, 12d);
        editor.LocalStyle.Set(LayoutProperties.PaddingRight, 8d);
        editor.LocalStyle.Set(LayoutProperties.PaddingTop, 6d);
        editor.LocalStyle.Set(LayoutProperties.PaddingBottom, 4d);
        editor.LocalStyle.Set(StyleProperties.BorderRadius, 10d);
        editor.SetTextColour(new RgbaColor(31, 47, 63, 255));
        editor.AfterBase = (input, drawing) =>
            drawing.DrawText("badge", new LogicalBounds(-10, 1, 40, 16), TextAlignment.Right, baseline: 9);
        content.AddChild(editor);
        pane.AddChild(content);
        outer.AddChild(pane);
        root.AddChild(outer);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareEditor: preparation.PrepareEditor, prepareTextBox: preparation.PrepareTextBox);
        LogicalBounds viewport = new(0, 0, 160, 100);
        coordinator.Update(viewport);

        using ControlFrame frame = coordinator.Capture();
        CapturedControl[] editorDrawings = frame.DrawOrder
            .Where(item => ReferenceEquals(item.Origin, editor) && item.Drawing is not null).ToArray();
        var customItem = editorDrawings.Single(item => item.Drawing is CustomControlDrawing custom &&
            custom.Commands.ToArray().OfType<CustomDrawText>().Any());
        var stockItem = editorDrawings.Single(item => item.Drawing is TextEditorDrawing);
        CapturedControl logicalItem = frame.Controls.Single(item => ReferenceEquals(item.Origin, editor));
        var customDrawing = (CustomControlDrawing)customItem.Drawing!;
        CustomDrawText command = customDrawing.Commands.ToArray().OfType<CustomDrawText>().Single();
        TextEditorDrawing stock = (TextEditorDrawing)stockItem.Drawing!;
        Assert.That(editorDrawings.Select(item => item.Drawing!.GetType()),
            Is.EqualTo(new[] { typeof(CustomControlDrawing), typeof(TextEditorDrawing), typeof(CustomControlDrawing) }));
        Assert.That(editor.LastInput!.PaddingBounds, Is.EqualTo(new LogicalBounds(-12, -6,
            editor.LastInput.ContentBounds.Width + 20, editor.LastInput.ContentBounds.Height + 10)));
        Assert.That(command.Bounds, Is.EqualTo(new LogicalBounds(-10, 1, 40, 16)));
        Assert.That(customDrawing.OffsetX, Is.EqualTo(12));
        Assert.That(customDrawing.OffsetY, Is.EqualTo(6));
        Assert.That(command.Alignment, Is.EqualTo(TextAlignment.Right));
        Assert.That(command.Foreground, Is.EqualTo(new RgbaColor(31, 47, 63, 255)));
        Assert.That(command.Layout.FontSize, Is.EqualTo(12));
        Assert.That(command.Layout.Lines.Single().Baseline, Is.EqualTo(8).Within(0.001));
        Assert.That(command.Layout.Lines.Single().Glyphs.Select(glyph => (char)glyph.Index),
            Is.EqualTo("badge".ToCharArray()));
        Assert.That(stock.Foreground, Is.EqualTo(new RgbaColor(31, 47, 63, 255)));
        Assert.That(stockItem.ContentBounds, Is.Not.EqualTo(customItem.ContentBounds));
        Assert.That(customItem.RoundedClipReference, Is.SameAs(stockItem.RoundedClipReference),
            "Segments of one rounded editor surface share the captured contour holder even when their content origins differ.");
        Assert.That(editorDrawings.All(item => ReferenceEquals(item.RoundedClipReference,
            customItem.RoundedClipReference)), Is.True);
        Assert.That(logicalItem.RoundedClipReference, Is.SameAs(customItem.RoundedClipReference),
            "The logical record and all replay segments share the surface's contour holder.");
        CapturedControl presentEmptyClip = logicalItem with { RoundedClipReference = new CapturedRoundedClip(default) };
        CapturedControl absentClip = logicalItem with { RoundedClipReference = null };
        Assert.That(presentEmptyClip.RoundedClip, Is.EqualTo(default(RoundedBoxContour)));
        Assert.That(presentEmptyClip, Is.Not.EqualTo(absentClip),
            "A present empty contour remains distinct from an absent clip.");
        Assert.That(stock.RoundedContentClip, Is.Not.Null,
            "The stock text retains its own rounded content clip when the subclass adds padding-local drawing.");
        Assert.That(stockItem.Clip, Is.EqualTo(new LogicalBounds(0, 0, 90, 50)));
        Assert.That(customItem.RoundedClip, Is.Not.Null);

        editor.SetTextColour(new RgbaColor(90, 80, 70, 255));
        editor.Text = "changed";
        coordinator.Update(viewport);
        using ControlFrame nextFrame = coordinator.Capture();
        CapturedControl nextLogicalItem = nextFrame.Controls.Single(item => ReferenceEquals(item.Origin, editor));
        Assert.That(nextLogicalItem.RoundedClipReference, Is.Not.SameAs(logicalItem.RoundedClipReference));
        Assert.That(nextLogicalItem.RoundedClipReference, Is.EqualTo(logicalItem.RoundedClipReference),
            "Caret damage compares contour values across separately captured frames.");
        Assert.That(nextLogicalItem.RoundedClip, Is.EqualTo(logicalItem.RoundedClip));
        Assert.That(command.Foreground, Is.EqualTo(new RgbaColor(31, 47, 63, 255)));
        Assert.That(command.Layout.Lines.Single().Glyphs.Select(glyph => (char)glyph.Index),
            Is.EqualTo("badge".ToCharArray()));
    }

    [Test]
    public void Retained_text_builder_is_sealed_after_success_and_throwing_capture()
    {
        using var preparation = CreatePreparation();
        using var root = new UiRoot();
        var editor = CreateEditor("stock", 100, 40);
        editor.AfterBase = (_, drawing) => drawing.DrawText("badge", new LogicalBounds(0, 0, 40, 20));
        root.AddChild(editor);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareEditor: preparation.PrepareEditor, prepareTextBox: preparation.PrepareTextBox);
        LogicalBounds viewport = new(0, 0, 120, 60);
        coordinator.Update(viewport);

        using (coordinator.Capture()) { }
        Assert.Throws<InvalidOperationException>(() => editor.LastBuilder!.FillRectangle(
            new LogicalBounds(0, 0, 1, 1), new RgbColor(1, 2, 3)));

        editor.ThrowAfterDrawing = true;
        Assert.Throws<InvalidOperationException>(() => coordinator.Capture());
        Assert.Throws<InvalidOperationException>(() => editor.LastBuilder!.DrawText("later",
            new LogicalBounds(0, 0, 20, 12)));
    }

    [Test]
    public void Captured_text_keeps_empty_line_break_and_utf16_admission_rules()
    {
        using var preparation = CreatePreparation();
        using var root = new UiRoot();
        var editor = CreateEditor("stock", 100, 40);
        editor.AfterBase = (_, drawing) => drawing.DrawText(string.Empty, new LogicalBounds(0, 0, 20, 12));
        root.AddChild(editor);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareEditor: preparation.PrepareEditor, prepareTextBox: preparation.PrepareTextBox);
        LogicalBounds viewport = new(0, 0, 120, 60);
        coordinator.Update(viewport);

        using (ControlFrame frame = coordinator.Capture())
        {
            CustomControlDrawing custom = frame.DrawOrder.Where(item => ReferenceEquals(item.Origin, editor))
                .Select(item => item.Drawing).OfType<CustomControlDrawing>().Single();
            Assert.That(custom.Commands.ToArray().OfType<CustomDrawText>(), Is.Empty,
                "Empty text records no command while base content remains available.");
        }

        editor.AfterBase = (_, drawing) => drawing.DrawText("first\nsecond", new LogicalBounds(0, 0, 80, 20));
        Assert.Throws<ArgumentException>(() => coordinator.Capture());

        editor.AfterBase = (_, drawing) => drawing.DrawText(new string('x', 65_537),
            new LogicalBounds(0, 0, 80, 20));
        Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.Capture());

        editor.AfterBase = (_, drawing) =>
        {
            drawing.DrawText("x", new LogicalBounds(0, 0, 10, 12));
            drawing.DrawText(new string('x', 65_536), new LogicalBounds(0, 0, 80, 20));
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.Capture());
    }

    private static TextPreparation CreatePreparation() => new(new TestShaper());

    private static ProbeTextEditor CreateEditor(string text, double width, double height)
    {
        var editor = new ProbeTextEditor { Text = text, WordWrap = false };
        editor.ShowVerticalScrollBar = false;
        editor.ShowHorizontalScrollBar = false;
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(height));
        editor.LocalStyle.Set(LayoutProperties.PaddingLeft, 0d);
        editor.LocalStyle.Set(LayoutProperties.PaddingRight, 0d);
        editor.LocalStyle.Set(LayoutProperties.PaddingTop, 0d);
        editor.LocalStyle.Set(LayoutProperties.PaddingBottom, 0d);
        editor.LocalStyle.Set(StyleProperties.FontFamily, "Fixture Sans");
        editor.LocalStyle.Set(StyleProperties.FontSize, 10d);
        editor.LocalStyle.Set(StyleProperties.FontWeight, FontWeight.Normal);
        editor.LocalStyle.Set(StyleProperties.Color, new RgbaColor(20, 30, 40, 255));
        editor.LocalStyle.Set(StyleProperties.TextEditorFrameWidth, 0d);
        return editor;
    }

    private sealed class ProbeTextEditor : TextEditor
    {
        internal TextEditorViewport? LastViewport { get; private set; }
        internal CustomControlPaintInput? LastInput { get; private set; }
        internal CustomDrawingBuilder? LastBuilder { get; private set; }
        internal Action<CustomControlPaintInput, CustomDrawingBuilder>? AfterBase { get; set; }
        internal bool ThrowAfterDrawing { get; set; }
        internal void SetTextColour(RgbaColor value) => LocalStyle.Set(StyleProperties.Color, value);

        protected override void BuildContentDrawing(CustomControlPaintInput input, CustomDrawingBuilder drawing)
        {
            LastInput = input;
            LastViewport = GetViewport(input);
            LastBuilder = drawing;
            drawing.FillRectangle(new LogicalBounds(0, 0, 1, 1), new RgbColor(1, 2, 3));
            base.BuildContentDrawing(input, drawing);
            AfterBase?.Invoke(input, drawing);
            if (ThrowAfterDrawing) throw new InvalidOperationException("capture callback failed");
        }
    }

    private sealed class TestShaper : ITextShapingProvider
    {
        internal double MetricScale { get; set; } = 1;

        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null,
            FontWeight weight = default) => ShapeText(text, size26Dot6, weight);

        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) =>
            ShapeText(text, size26Dot6, faceId == 2 ? FontWeight.Bold : FontWeight.Normal);

        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono",
            FontWeight weight = default) => ShapeText(text, size26Dot6, weight);

        public int ResolveFaceId(string? fontFamily, FontWeight weight = default) =>
            weight == FontWeight.Bold ? 2 : 1;

        public void Dispose() { }

        private ShapedText ShapeText(string text, int size26Dot6, FontWeight weight)
        {
            float size = (float)(size26Dot6 / 64d * MetricScale);
            float advance = (weight == FontWeight.Bold ? 0.7f : 0.6f) * size;
            var glyphs = new ShapedGlyph[text.Length];
            for (int index = 0; index < text.Length; index++)
            {
                float glyphAdvance = text[index] == ' ' ? 0.3f * size : advance;
                glyphs[index] = new ShapedGlyph(text[index], glyphAdvance, 0, 0, 0, index,
                    weight == FontWeight.Bold ? 2 : 1);
            }

            return new ShapedText(0.7f * size, -0.2f * size, 0.1f * size, glyphs);
        }
    }
}
