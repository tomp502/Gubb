using System.Runtime.InteropServices;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Contracts.Hosting;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Rendering.Cpu;
using Gubb.Rendering.Text;
using Gubb.Rendering.Vulkan;
using Gubb.Layout;
using Gubb.Ui;
using Gubb.Styling;
using Gubb.TextLayout;
using NUnit.Framework;
using Gubb.UiPilot.Protocol;
using GlyphMasks = System.Collections.Generic.Dictionary<(uint Glyph, int Size, int Face, bool Italic), Gubb.Rendering.Text.GlyphBitmap>;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed partial class CpuEditorRasterTests
{
    [Test]
    public void StockFreeTypeUsesNativeLayoutsAndRasterizesSyntheticItalicGlyphs()
    {
        int expectedFaceGlyphOffset = IntPtr.Size == 4 ? 84 : OperatingSystem.IsWindows() ? 120 : 152;
        int expectedSlotBitmapOffset = IntPtr.Size == 4 ? 76 : OperatingSystem.IsWindows() ? 104 : 152;
        Assert.That(Marshal.OffsetOf<FreeTypeNative.FaceRecord>(nameof(FreeTypeNative.FaceRecord.Glyph)).ToInt32(),
            Is.EqualTo(expectedFaceGlyphOffset));
        Assert.That(Marshal.OffsetOf<FreeTypeNative.GlyphSlotRecord>(nameof(FreeTypeNative.GlyphSlotRecord.Bitmap)).ToInt32(),
            Is.EqualTo(expectedSlotBitmapOffset));

        using var provider = new HarfBuzzFreeTypeTextProvider();
        ShapedGlyph glyph = provider.Shape("A", 16 * 64, "Noto Sans").Glyphs[0];
        GlyphBitmap upright = provider.Rasterize(glyph.Index, 16 * 64, glyph.FaceId);
        GlyphBitmap italic = provider.Rasterize(glyph.Index, 16 * 64, glyph.FaceId, italic: true);

        Assert.That(upright.Width, Is.GreaterThan(0));
        Assert.That(upright.Height, Is.GreaterThan(0));
        Assert.That(upright.Coverage, Has.Length.EqualTo(upright.Width * upright.Height));
        Assert.That(upright.Coverage.Any(coverage => coverage is > 0 and < byte.MaxValue), Is.True);
        Assert.That(italic.Coverage.Any(coverage => coverage > 0), Is.True);
        Assert.That(italic.Coverage, Has.Length.EqualTo(italic.Width * italic.Height));

        bool italicMatchesUpright = italic.Width == upright.Width && italic.Height == upright.Height
            && italic.Left == upright.Left && italic.Top == upright.Top
            && italic.Coverage.SequenceEqual(upright.Coverage);
        Assert.That(italicMatchesUpright, Is.False);
    }

    [Test]
    public void DisposedTextProviderRejectsAnotherFontBeforeOpeningItsFace()
    {
        var provider = new HarfBuzzFreeTypeTextProvider();
        provider.Dispose();

        Assert.Throws<ObjectDisposedException>(() => provider.ShapeLeftToRight("A", 16 * 64, "JetBrains Mono"));
    }

    [TestCase(40d)]
    [TestCase(3d)]
    [TestCase(0d)]
    public void TextBoxKeepsPlaceholderAndTypedTextAtTheSameVerticalPosition(double lineHeight)
    {
        using var preparation = new PortableTextPreparation();
        using var root = new UiRoot();
        var parent = new UiElement();
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        parent.LocalStyle.Set(StyleProperties.FontSize, 10d);
        parent.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Pixels(lineHeight));
        var ink = new RgbaColor(0, byte.MaxValue, 0, byte.MaxValue);
        var textBox = new TextBox { Placeholder = "A" };
        textBox.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        textBox.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(80));
        textBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
        textBox.LocalStyle.Set(StyleProperties.Color, ink);
        textBox.LocalStyle.Set(StyleProperties.TextEditorPlaceholderColor, new RgbColor(ink.R, ink.G, ink.B));
        textBox.LocalStyle.Set(StyleProperties.TextBoxFrameColor, new RgbColor(24, 24, 24));
        parent.AddChild(textBox);
        root.AddChild(parent);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareTextBox: preparation.PrepareTextBox);
        var viewport = new LogicalBounds(0, 0, 100, 20);
        byte[] placeholderPixels = Draw();
        Assert.That(textBox.Geometry.VisualLineHeight, Is.GreaterThan(0));
        Assert.That(textBox.Geometry.VisualLineHeight > textBox.GetVisibleTextRowBounds(
                new LogicalBounds(0, 0, 80, 16)).Height,
            Is.EqualTo(lineHeight == 40), "only the 40px line is taller than the visible field");

        textBox.Text = "A";
        byte[] typedPixels = Draw();

        (int placeholderTop, int placeholderBottom) = GreenInkVerticalBounds(placeholderPixels, 100);
        (int typedTop, int typedBottom) = GreenInkVerticalBounds(typedPixels, 100);
        Assert.That(placeholderTop, Is.GreaterThanOrEqualTo(0), "the placeholder contributes glyph ink");
        Assert.That(typedTop, Is.GreaterThanOrEqualTo(0), "prepared text contributes glyph ink");
        Assert.That((typedTop, typedBottom), Is.EqualTo((placeholderTop, placeholderBottom)),
            "the typed glyph stays at the placeholder's vertical position");

        byte[] Draw()
        {
            coordinator.Update(viewport);
            using ControlFrame frame = coordinator.Capture();
            byte[] pixels = new byte[100 * 20 * 4];
            var context = new CpuDrawingContext(pixels, 100, 20, 100 * 4,
                (ITextProvider)preparation.TextProvider);
            frame.Draw(context, viewport);
            return pixels;
        }
    }

    [Test]
    public void DataGridIdleCellAndDraftKeepTextVisibleInShortRowWithTallLineHeight()
    {
        using var preparation = new PortableTextPreparation();
        using var root = new UiRoot();
        var ink = new RgbaColor(0, byte.MaxValue, 0, byte.MaxValue);
        var grid = new DataGrid([new DataGridColumn("", 100)], [(IReadOnlyList<string>)["A"]]);
        grid.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
        grid.LocalStyle.Set(StyleProperties.DataGridRowHeight, LayoutLength.Pixels(16));
        grid.LocalStyle.Set(StyleProperties.FontSize, 10d);
        grid.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Pixels(40));
        grid.LocalStyle.Set(StyleProperties.Color, ink);
        grid.LocalStyle.Set(StyleProperties.TextBoxFrameColor, new RgbColor(24, 24, 24));
        root.AddChild(grid);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareTextBox: preparation.PrepareTextBox);
        var viewport = new LogicalBounds(0, 0, 120, 60);
        byte[] idlePixels = Draw();

        Assert.That(grid.SelectCell(0, 0, beginEdit: true), Is.True);
        // The draft has its own foreground, so give both states the same ink.
        grid.SelectedEditor!.LocalStyle.Set(StyleProperties.Color, ink);
        byte[] draftPixels = Draw();

        (int idleTop, int idleBottom) = GreenInkVerticalBounds(idlePixels, 120);
        (int draftTop, int draftBottom) = GreenInkVerticalBounds(draftPixels, 120);
        Assert.That(idleTop, Is.GreaterThanOrEqualTo(0), "the fixed-height idle cell contributes glyph ink");
        Assert.That(draftTop, Is.GreaterThanOrEqualTo(0), "the draft editor contributes glyph ink");
        Assert.That((draftTop, draftBottom), Is.EqualTo((idleTop, idleBottom)),
            "editing preserves the visible glyph position in the short row");

        byte[] Draw()
        {
            coordinator.Update(viewport);
            using ControlFrame frame = coordinator.Capture();
            byte[] pixels = new byte[120 * 60 * 4];
            var context = new CpuDrawingContext(pixels, 120, 60, 120 * 4,
                (ITextProvider)preparation.TextProvider);
            frame.Draw(context, viewport);
            return pixels;
        }
    }

    [Test]
    public void DrawTextSpacingAcceptsScaledFontSizeAboveLogicalLimit()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const double logicalFontSize = 144;
        const double scale = 2;
        const int width = 800;
        const int height = 600;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider, scale);
        var bounds = new LogicalBounds(0, 0, width / scale, height / scale);

        using (context.BeginControl(bounds))
            context.DrawText("AB", "Noto Sans", logicalFontSize, new RgbaColor(20, 40, 60, byte.MaxValue), bounds,
                spacing: new TextSpacing(LetterSpacing: 1));

        Assert.That(CountPixels(pixels, width, static (_, _, _, alpha) => alpha != 0), Is.GreaterThan(0));

        using var preparation = new TextPreparation(new HarfBuzzFreeTypeTextProvider());
        Assert.Throws<ArgumentOutOfRangeException>(() => preparation.Prepare("A", "Noto Sans", 257, 100),
            "logical font sizes remain limited to 256px");
    }

    [Test]
    public void CapturesScrolledEditorSelectionCaretAlphaAndRoundedClipIntoPremultipliedBgra()
    {
        using var preparation = new TextPreparation(new HarfBuzzFreeTypeTextProvider());
        string text = "first row\nsecond row\nselected row\nfourth row\nfifth row";
        var root = new UiRoot();
        var editor = new TextEditor { Text = text };
        editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(130));
        editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(54));
        editor.LocalStyle.Set(StyleProperties.BorderRadius, 12d);
        editor.LocalStyle.Set(StyleProperties.FontSize, 14d);
        editor.LocalStyle.Set(StyleProperties.Color, new RgbaColor(245, 245, 245, byte.MaxValue));
        editor.LocalStyle.Set(StyleProperties.TextEditorSelectionBackgroundColor, new RgbColor(32, 72, 160));
        root.AddChild(editor);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareEditor: (value, size, width, wrap, weight, boldRuns, family, spacing) =>
                preparation.PrepareEditor(value, size, width, wrap, weight, boldRuns, family, spacing));
        var viewport = new LogicalBounds(0, 0, 140, 64);
        coordinator.Update(viewport);
        coordinator.SetKeyboardFocus(true);
        Assert.That(coordinator.SetKeyboardTarget(editor), Is.True);
        int selectionStart = text.IndexOf("selected", StringComparison.Ordinal);
        editor.Select(selectionStart, 8);
        using (coordinator.Capture()) { }
        editor.SetVerticalScrollOffset(28);
        using ControlFrame frame = coordinator.Capture();

        using var operationContext = new VulkanDrawingContext(1, 0, 0, viewport);
        frame.Draw(operationContext, viewport);
        var capturedEditor = operationContext.Operations.Payloads<VulkanTextEditor>().Single();

        byte[] pixels = new byte[140 * 64 * 4];
        var context = new CpuDrawingContext(pixels, 140, 64, 140 * 4, (ITextProvider)preparation.TextProvider);
        frame.Draw(context, viewport);
        AssertSelectionPixel(pixels, 140, capturedEditor);
        Assert.That(capturedEditor.Payload.ShowCaret, Is.True);
        Assert.That(capturedEditor.Payload.ScrollY, Is.GreaterThan(0), "the captured editor is scrolled");
        AssertCaretPixel(pixels, 140, capturedEditor);

        var presenter = new TestCpuPresenter();
        using (var session = new CpuRenderSession(presenter))
        {
            var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, 1), 140, 64);
            Assert.That(session.Draw(frame, null, geometry, null), Is.True);
        }
        Assert.That(presenter.Presented, Is.True, "the captured frame is presented after CPU replay completes");
        AssertSelectionPixel(presenter.Pixels, 140, capturedEditor);
        AssertCaretPixel(presenter.Pixels, 140, capturedEditor);

        byte[] roundedPixels = new byte[24 * 24 * 4];
        var roundedContext = new CpuDrawingContext(roundedPixels, 24, 24, 24 * 4, (ITextProvider)preparation.TextProvider);
        var roundedBounds = new LogicalBounds(0, 0, 24, 24);
        using (roundedContext.BeginControl(roundedBounds, roundedBounds, RoundedBoxContour.FromUniformRadius(roundedBounds, 8)))
            roundedContext.FillRectangle(roundedBounds, new RgbaColor(40, 80, 120, 128));
        Assert.That(Pixel(roundedPixels, 24, 0, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0 }), "rounded clip leaves its corner transparent");
        Assert.That(Pixel(roundedPixels, 24, 12, 12), Is.EqualTo(new byte[] { 60, 40, 20, 128 }), "rounded clip paints premultiplied translucent BGRA");
        Assert.That(Pixel(roundedPixels, 24, 5, 0)[3], Is.InRange(1, 127), "rounded clip coverage is sampled at its curved edge");

        byte[] glyphPixels = new byte[140 * 64 * 4];
        var glyphContext = new CpuDrawingContext(glyphPixels, 140, 64, 140 * 4, (ITextProvider)preparation.TextProvider);
        using (glyphContext.BeginControl(viewport, viewport))
            glyphContext.DrawTextEditor(capturedEditor.Payload.Geometry, text, capturedEditor.Payload.Anchor, capturedEditor.Payload.Caret,
                capturedEditor.Payload.ScrollX, capturedEditor.Payload.ScrollY, capturedEditor.Payload.Colour, capturedEditor.Payload.SelectionBackground,
                new LogicalBounds(capturedEditor.Bounds.X, capturedEditor.Bounds.Y, capturedEditor.Bounds.Width, capturedEditor.Bounds.Height),
                capturedEditor.Payload.ShowCaret, capturedEditor.Payload.HighlightingSnapshot, capturedEditor.Payload.CaretVisualLine,
                capturedEditor.Payload.SelectedForeground, capturedEditor.Payload.CaretColour ?? capturedEditor.Payload.Colour, capturedEditor.Payload.CaretWidth);
        Assert.That(CountPixels(glyphPixels, 140, static (b, g, r, a) => a > 0 && a < 255), Is.GreaterThan(0), "FreeType glyph coverage stays antialiased on transparency");
    }

    [Test]
    public void DrawsPartialSelectionInkAcrossAJoinedGlyphAndIgnoresSelectionDirection()
    {
        using var preparation = new PortableTextPreparation();
        const string text = "fi";
        TextEditorGeometry geometry = preparation.PrepareTextBox(text, "Noto Sans", 32, false);
        TextEditorLineGeometry line = geometry.Lines.Single();
        Assert.That(line.Glyphs, Has.Count.EqualTo(1), "the fixture shapes fi as one glyph");
        Assert.That(line.Boundaries, Is.EqualTo(new[] { 0, 1, 2 }));
        Assert.That(line.Positions[0], Is.LessThan(line.Positions[1]).And.LessThan(line.Positions[2]));
        Assert.That(line.Positions[1], Is.GreaterThan(7), "the chosen cut stays inside the scrolled glyph");

        const double scale = 1.5;
        double scrollX = line.Positions[1] - 7;
        var bounds = new LogicalBounds(0, 4, 110, 36);
        var ordinaryInk = new RgbaColor(30, 50, 70, byte.MaxValue);
        var selectedInk = new RgbColor(245, 248, 252);
        byte[] forwardPixels = DrawSelection(anchor: 0, caret: 1);
        byte[] reversePixels = DrawSelection(anchor: 1, caret: 0);
        int splitPixel = DrawingPixelEdge.Round(bounds.X - scrollX + line.Positions[1], scale);
        int clusterLeftPixel = (int)Math.Floor((bounds.X - scrollX + line.Positions[0]) * scale);
        int clusterRightPixel = (int)Math.Ceiling((bounds.X - scrollX + line.Positions[2]) * scale);
        int top = (int)Math.Floor(bounds.Y * scale);
        int bottom = (int)Math.Ceiling(bounds.Bottom * scale);

        int selectedInkOnLeft = CountPixelsInHorizontalRange(forwardPixels, 180, top, bottom,
            clusterLeftPixel, splitPixel,
            (b, g, r, a) => a == 255 && b == selectedInk.B && g == selectedInk.G && r == selectedInk.R);
        int ordinaryInkOnLeft = CountPixelsInHorizontalRange(forwardPixels, 180, top, bottom,
            clusterLeftPixel, splitPixel,
            (b, g, r, a) => a == 255 && b == ordinaryInk.B && g == ordinaryInk.G && r == ordinaryInk.R);
        int ordinaryInkOnRight = CountPixelsInHorizontalRange(forwardPixels, 180, top, bottom,
            splitPixel, clusterRightPixel,
            (b, g, r, a) => a == 255 && b == ordinaryInk.B && g == ordinaryInk.G && r == ordinaryInk.R);
        int selectedInkOnRight = CountPixelsInHorizontalRange(forwardPixels, 180, top, bottom,
            splitPixel, clusterRightPixel,
            (b, g, r, a) => a == 255 && b == selectedInk.B && g == selectedInk.G && r == selectedInk.R);

        Assert.That(selectedInkOnLeft, Is.GreaterThan(0), "the selected half has selected foreground ink");
        Assert.That(ordinaryInkOnLeft, Is.Zero, "the selected half has no ordinary foreground ink");
        Assert.That(ordinaryInkOnRight, Is.GreaterThan(0), "the unselected half keeps ordinary foreground ink");
        Assert.That(selectedInkOnRight, Is.Zero, "the unselected half has no selected foreground ink");
        Assert.That(splitPixel, Is.EqualTo(11), "the joined-glyph cut at physical x=10.5 rounds away from zero");
        Assert.That(CountPixelsInHorizontalRange(forwardPixels, 180, top, bottom, splitPixel - 1, splitPixel,
            (b, g, r, a) => a == 255 && b == selectedInk.B && g == selectedInk.G && r == selectedInk.R),
            Is.GreaterThan(0), "ink immediately before the cut uses the selected colour");
        Assert.That(CountPixelsInHorizontalRange(forwardPixels, 180, top, bottom, splitPixel, splitPixel + 1,
            (b, g, r, a) => a == 255 && b == ordinaryInk.B && g == ordinaryInk.G && r == ordinaryInk.R),
            Is.GreaterThan(0), "ink at the rounded cut keeps the ordinary colour");
        Assert.That(reversePixels, Is.EqualTo(forwardPixels), "reversing anchor and caret preserves the same partial glyph ink");

        byte[] DrawSelection(int anchor, int caret)
        {
            byte[] pixels = new byte[180 * 60 * 4];
            var context = new CpuDrawingContext(pixels, 180, 60, 180 * 4,
                (ITextProvider)preparation.TextProvider, scale);
            using (context.BeginControl(new LogicalBounds(0, 0, 120, 40)))
                context.DrawTextEditor(geometry, text, anchor, caret, scrollX, 0, ordinaryInk,
                    new RgbColor(32, 72, 160), bounds, hasFocus: false, highlightingSnapshot: null,
                    caretVisualLine: 0, selectedForeground: selectedInk, caretColour: ordinaryInk, caretWidth: 1);
            return pixels;
        }
    }

    [Test]
    public void HiddenMiddleInlineOwnerLeavesItsAdvanceAndTheNextOwnerKeepsItsInkPosition()
    {
        using var preparation = new TextPreparation(new HarfBuzzFreeTypeTextProvider());
        PreparedTextLayout source = preparation.Prepare("ABC", "Noto Sans", 20, 120);
        PreparedGlyph[] glyphs = source.Lines[0].GlyphSpan.ToArray();
        Assert.That(glyphs, Has.Length.EqualTo(3), "the fixture uses one prepared Latin glyph per character");

        PreparedGlyph[] ownedGlyphs = glyphs.Select((glyph, index) => glyph with
        {
            OwnerSlot = index == 0 ? 0 : index == 1 ? 1 : 2
        }).ToArray();
        var inline = new PreparedTextLayout(source.FontSize, source.Width, source.Height,
            [new PreparedTextLine(source.Lines[0].Baseline, ownedGlyphs)]);
        var palette = new[]
        {
            new RgbaColor(220, 30, 30, byte.MaxValue),
            new RgbaColor(30, 30, 220, byte.MaxValue),
            new RgbaColor(30, 210, 60, byte.MaxValue)
        };
        var bounds = new LogicalBounds(6, 4, 110, 32);
        byte[] inlinePixels = new byte[128 * 40 * 4];
        var inlineContext = new CpuDrawingContext(inlinePixels, 128, 40, 128 * 4,
            (ITextProvider)preparation.TextProvider);
        using (inlineContext.BeginControl(new LogicalBounds(0, 0, 128, 40)))
            inlineContext.DrawInlinePreparedText(inline, palette, [true, false, true], bounds);

        double hiddenStart = bounds.X + glyphs[0].XAdvance;
        double hiddenEnd = hiddenStart + glyphs[1].XAdvance;
        int hiddenLeft = (int)Math.Ceiling(hiddenStart + 1);
        int hiddenRight = (int)Math.Floor(hiddenEnd - 1);
        int hiddenPixels = CountPixelsInHorizontalRange(inlinePixels, 128, (int)Math.Floor(bounds.Y),
            (int)Math.Ceiling(bounds.Bottom), hiddenLeft, hiddenRight,
            static (b, g, r, a) => a != 0);

        Assert.That(hiddenPixels, Is.Zero, "the hidden owner's glyph leaves its original advance blank");
        Assert.That(CountPixels(inlinePixels, 128,
            (b, g, r, a) => a == 255 && b == palette[2].B && g == palette[2].G && r == palette[2].R),
            Is.GreaterThan(0), "the following visible owner still draws with its own colour");

        byte[] expectedPixels = new byte[128 * 40 * 4];
        var expectedContext = new CpuDrawingContext(expectedPixels, 128, 40, 128 * 4,
            (ITextProvider)preparation.TextProvider);
        var firstGlyph = new PreparedTextLayout(source.FontSize, source.Width, source.Height,
            [new PreparedTextLine(source.Lines[0].Baseline, [glyphs[0]])]);
        var followingGlyphs = new PreparedTextLayout(source.FontSize, source.Width, source.Height,
            [new PreparedTextLine(source.Lines[0].Baseline, glyphs[2..])]);
        using (expectedContext.BeginControl(new LogicalBounds(0, 0, 128, 40)))
        {
            expectedContext.DrawPreparedText(firstGlyph, palette[0], bounds);
            expectedContext.DrawPreparedText(followingGlyphs, palette[2],
                new LogicalBounds(bounds.X + glyphs[0].XAdvance + glyphs[1].XAdvance,
                    bounds.Y, bounds.Width - glyphs[0].XAdvance - glyphs[1].XAdvance, bounds.Height));
        }

        Assert.That(inlinePixels, Is.EqualTo(expectedPixels),
            "the next owner retains the position it would have after the hidden owner's reserved advance");
    }

    [Test]
    public void RejectsInvalidStrideAndShortPixelExtent()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        Assert.Throws<ArgumentOutOfRangeException>(() => new CpuDrawingContext(new byte[16], 2, 2, 7, provider));
        Assert.Throws<ArgumentException>(() => new CpuDrawingContext(new byte[15], 2, 2, 8, provider));
    }

    [Test]
    public void AppliesPhysicalParentClipAtNonZeroOffsetAndScale()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        byte[] pixels = new byte[12 * 8 * 4];
        var context = new CpuDrawingContext(pixels, 12, 8, 12 * 4, provider, scale: 2,
            offsetX: 1, offsetY: 1, parentClip: new LogicalBounds(4, 2, 4, 4));
        using (context.BeginControl(new LogicalBounds(0, 0, 8, 4)))
            context.FillRectangle(new LogicalBounds(0, 0, 8, 4), new RgbColor(10, 20, 30));

        Assert.That(Pixel(pixels, 12, 3, 3)[3], Is.Zero, "the clip excludes pixels before its physical left edge");
        Assert.That(Pixel(pixels, 12, 4, 3)[3], Is.EqualTo(255));
        Assert.That(Pixel(pixels, 12, 7, 3)[3], Is.EqualTo(255));
        Assert.That(Pixel(pixels, 12, 8, 3)[3], Is.Zero, "the clip excludes pixels after its physical right edge");
        Assert.That(Pixel(pixels, 12, 5, 1)[3], Is.Zero);
        Assert.That(Pixel(pixels, 12, 5, 6)[3], Is.Zero, "the clip keeps its physical bottom edge at the requested row");
    }

    [Test]
    public void AppliesScaledRoundedSurfaceContourToPremultipliedChannels()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        byte[] pixels = new byte[24 * 24 * 4];
        var context = new CpuDrawingContext(pixels, 24, 24, 24 * 4, provider);
        var bounds = new LogicalBounds(0, 0, 24, 24);
        using (context.BeginControl(bounds))
            context.FillRectangle(bounds, new RgbColor(40, 80, 120));
        context.ApplySurfaceContour(RoundedBoxContour.FromUniformRadius(bounds, 8));

        Assert.That(Pixel(pixels, 24, 0, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0 }), "rounded surface corners become transparent");
        Assert.That(Pixel(pixels, 24, 12, 12), Is.EqualTo(new byte[] { 120, 80, 40, 255 }), "the opaque centre is unchanged");
        byte[] edge = Pixel(pixels, 24, 5, 0);
        Assert.That(edge[3], Is.InRange(1, 254), "the curved surface edge receives partial coverage");
        Assert.That(Math.Abs(edge[0] - Math.Round(120d * edge[3] / 255d)), Is.LessThanOrEqualTo(1), "blue uses the edge coverage");
        Assert.That(Math.Abs(edge[1] - Math.Round(80d * edge[3] / 255d)), Is.LessThanOrEqualTo(1), "green uses the edge coverage");
        Assert.That(Math.Abs(edge[2] - Math.Round(40d * edge[3] / 255d)), Is.LessThanOrEqualTo(1), "red uses the edge coverage");
    }

    [Test]
    public void FailedControlClipConversionLeavesReusableScopeAvailableForSibling()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        byte[] pixels = new byte[20 * 20 * 4];
        var context = new CpuDrawingContext(pixels, 20, 20, 20 * 4, provider, scale: 2);
        var bounds = new LogicalBounds(0, 0, 10, 10);
        var oversizedCorner = new RoundedCornerRadii(double.MaxValue, double.MaxValue);
        var invalidClip = new RoundedBoxContour(bounds, oversizedCorner, oversizedCorner,
            oversizedCorner, oversizedCorner);

        Assert.Throws<ArgumentOutOfRangeException>(() => context.BeginControl(bounds, bounds, invalidClip));

        IDisposable firstScope = context.BeginControl(bounds, bounds);
        using (firstScope)
            context.FillRectangle(bounds, new RgbColor(20, 40, 60));

        IDisposable siblingScope = context.BeginControl(new LogicalBounds(5, 0, 5, 5));
        Assert.That(siblingScope, Is.SameAs(firstScope), "the context reuses its control scope after a setup failure");
        using (siblingScope)
            context.FillRectangle(new LogicalBounds(0, 0, 5, 5), new RgbColor(80, 100, 120));

        Assert.That(Pixel(pixels, 20, 2, 2), Is.EqualTo(new byte[] { 60, 40, 20, 255 }),
            "the first control paints after failed clip conversion");
        Assert.That(Pixel(pixels, 20, 12, 2), Is.EqualTo(new byte[] { 120, 100, 80, 255 }),
            "the sibling paints at its own origin");
        Assert.That(Pixel(pixels, 20, 19, 19), Is.EqualTo(new byte[] { 60, 40, 20, 255 }),
            "the sibling does not overwrite the first control outside its own bounds");
    }

    [Test]
    public void ThrowingPreviewReplayRestoresSiblingPositionAndRoundedClip()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        byte[] pixels = new byte[24 * 12 * 4];
        var context = new CpuDrawingContext(pixels, 24, 12, 24 * 4, provider);
        var previewBounds = new LogicalBounds(12, 0, 8, 8);

        // A four-pixel radius leaves the entire corner pixel outside the curve.
        var contour = RoundedBoxContour.FromUniformRadius(new LogicalBounds(0, 0, 8, 8), 4);
        using (context.BeginControl(previewBounds, previewBounds, contour))
            context.DrawPreviewFrame(new RecoveringPreviewFrame(), 8, 8);

        Assert.That(Pixel(pixels, 24, 12, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0 }),
            "the sibling preview inherits its rounded parent corner");
        Assert.That(Pixel(pixels, 24, 16, 4), Is.EqualTo(new byte[] { 0, 255, 0, 255 }),
            "the sibling paints outside the failed child's clip using the inherited parent contour");
        Assert.That(Pixel(pixels, 24, 22, 4), Is.EqualTo(new byte[] { 0, 0, 0, 0 }),
            "the sibling preview does not draw outside its bounds");
    }

    [Test]
    public void IntersectsCrossingRoundedClipsAtFractionalScaleAndRestoresOuterContour()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        byte[] pixels = new byte[25 * 25 * 4];
        var context = new CpuDrawingContext(pixels, 25, 25, 25 * 4, provider, scale: 1.25);
        var bounds = new LogicalBounds(0, 0, 20, 20);
        var outer = new RoundedBoxContour(bounds,
            new RoundedCornerRadii(8, 8), default, default, default);
        var crossing = new RoundedBoxContour(bounds,
            default, default, new RoundedCornerRadii(8, 8), default);

        using (context.BeginControl(bounds, bounds, outer))
        {
            using (context.BeginRoundedClip(crossing))
            {
                context.FillRectangle(bounds, new RgbaColor(200, 100, 40, 128));
                Assert.That(Pixel(pixels, 25, 0, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0 }),
                    "the outer top-left contour clips the nested fill");
                Assert.That(Pixel(pixels, 25, 24, 24), Is.EqualTo(new byte[] { 0, 0, 0, 0 }),
                    "the crossing bottom-right contour clips the nested fill");
            }

            context.FillRectangle(new LogicalBounds(19.2, 19.2, 0.8, 0.8), new RgbColor(20, 80, 160));
            context.FillRectangle(new LogicalBounds(0, 0, 0.8, 0.8), new RgbColor(160, 80, 20));
        }

        Assert.That(Pixel(pixels, 25, 24, 24), Is.EqualTo(new byte[] { 160, 80, 20, 255 }),
            "the bottom-right corner becomes drawable after the nested scope ends");
        Assert.That(Pixel(pixels, 25, 0, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0 }),
            "the outer top-left contour still clips after the nested scope ends");
        Assert.That(Pixel(pixels, 25, 12, 12), Is.EqualTo(new byte[] { 20, 50, 100, 128 }),
            "the intersected rounded region keeps premultiplied translucent colour");
    }

    [Test]
    public void RejectsWindowBoundControlsBeforeAndAfterSoftwareReservation()
    {
        var factory = new CpuRenderFactory(static _ => throw new AssertionException("A presenter must not be created."));
        var boundRoot = new UiRoot();
        boundRoot.AddChild(new WindowBoundTestControl());
        Assert.Throws<NotSupportedException>(() => factory.PrepareContent(boundRoot));

        IUiContentBinding binding = factory.PrepareContent(new UiRoot());
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            binding.ValidateAttachment(new WindowBoundTestControl()))!;
        Assert.That(error.Message, Does.Contain("reservation"));
    }

    [Test]
    public void DrawsFrameAndOverlayOnceAndRetiresPresenterAfterFailedDirectDraw()
    {
        var calls = new List<string>();
        var presenter = new TestCpuPresenter();
        var session = new CpuRenderSession(presenter);
        var viewport = new LogicalBounds(0, 0, 12, 8);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, 1), 12, 8);
        var frame = new CountingFrame("frame", calls);
        var overlay = new CountingFrame("overlay", calls);

        Assert.That(session.Draw(frame, overlay, geometry, null), Is.True);
        Assert.That(calls, Is.EqualTo(new[] { "frame", "overlay" }));
        Assert.That(presenter.PresentCount, Is.EqualTo(1));

        Assert.Throws<InvalidOperationException>(() => session.Draw(new ThrowingDirectDrawing(), geometry, null));
        Assert.That(presenter.PresentCount, Is.EqualTo(1), "a failed direct draw is not presented");

        Assert.That(session.Retire().State, Is.EqualTo(UiRetirementState.Retired));
        Assert.That(session.Retire().State, Is.EqualTo(UiRetirementState.Retired));
        Assert.That(presenter.DisposeCount, Is.EqualTo(1));
    }

    [Test]
    public void SoftwareSessionReusesGlyphMasksAcrossDrawsWithoutChangingPixels()
    {
        var presenter = new TestCpuPresenter();
        using var session = new CpuRenderSession(presenter);
        var viewport = new LogicalBounds(0, 0, 320, 80);
        var title = new UiFrameSnapshot(UiNativeTargetKind.Win32, "T", true, false, 0, 0, 0, 20);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, 1), 320, 100, ContentOffsetY: 20, Frame: title);
        var families = session.GetSupportedTextEditorFontFamilies();

        var baseline = new GlyphBatchDrawing([
            ("A", families[0], 18d, false, new RgbaColor(220, 30, 40, 255)),
            (" ", families[0], 18d, false, new RgbaColor(220, 30, 40, 255))]);
        Assert.That(session.Draw(baseline, geometry, null), Is.True);
        var glyphMasks = GetSessionGlyphMasks(session)!;
        int baselineCount = glyphMasks.Count;
        TestContext.Out.WriteLine($"Warmed Software glyph masks include {baselineCount} entries and {CoverageBytes(glyphMasks)} coverage bytes.");
        Assert.That(baselineCount, Is.EqualTo(3), "the title, content and empty space share one table");
        var warmedGlyph = glyphMasks.Single(pair => pair.Key.Size == 18 * 64 && pair.Value.Coverage.Length > 0);

        Assert.That(session.Draw(baseline, geometry, null), Is.True);
        Assert.That(GetSessionGlyphMasks(session), Is.SameAs(glyphMasks), "a repeated Software draw keeps the same table");
        Assert.That(glyphMasks[warmedGlyph.Key], Is.SameAs(warmedGlyph.Value), "the repeated draw uses the retained bitmap instance");
        byte[] warmPixels = presenter.Pixels.ToArray();

        var coldPresenter = new TestCpuPresenter();
        using var coldSession = new CpuRenderSession(coldPresenter);
        Assert.That(coldSession.Draw(baseline, geometry, null), Is.True);
        Assert.That(warmPixels, Is.EqualTo(coldPresenter.Pixels), "warm and cold draws produce identical pixels");

        var changedInk = new GlyphBatchDrawing([("A", families[0], 18d, false, new RgbaColor(20, 80, 210, 255))]);
        Assert.That(session.Draw(changedInk, geometry, null), Is.True);
        Assert.That(glyphMasks.Count, Is.EqualTo(baselineCount), "foreground colour does not change the glyph-mask key");
        Assert.That(presenter.Pixels, Is.Not.EqualTo(warmPixels), "the new colour is still used when a mask is reused");

        var changedInputs = new GlyphBatchDrawing([
            ("A", families[1], 18d, false, new RgbaColor(20, 80, 210, 255)),
            ("A", families[0], 22d, false, new RgbaColor(20, 80, 210, 255)),
            ("A", families[0], 18d, true, new RgbaColor(20, 80, 210, 255))]);
        Assert.That(session.Draw(changedInputs, geometry, null), Is.True);
        Assert.That(glyphMasks.Count, Is.EqualTo(baselineCount + 3), "face, physical size and italic each keep distinct masks");

        var scaledGeometry = new UiGeometrySnapshot(new WindowGeometry(viewport, 1.5), 480, 120);
        Assert.That(session.Draw(baseline, scaledGeometry, null), Is.True);
        Assert.That(glyphMasks.Count, Is.EqualTo(baselineCount + 5), "a changed scale uses a different physical glyph size");

        Assert.That(session.Retire().State, Is.EqualTo(UiRetirementState.Retired));
        Assert.That(GetSessionGlyphMasks(session), Is.Null, "retirement drops the session's glyph-mask reference before disposal");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SoftwareSessionDropsWholeGlyphTableWhenEitherRetentionLimitIsExceeded(bool exceedCoverageBytes)
    {
        var presenter = new TestCpuPresenter();
        using var session = new CpuRenderSession(presenter);
        var viewport = new LogicalBounds(0, 0, 600, 600);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, 1), 600, 600);
        var ink = new RgbaColor(255, 255, 255, 255);
        GlyphBatchDrawing warmDraw;
        GlyphBatchDrawing overBudgetDraw;
        if (exceedCoverageBytes)
        {
            warmDraw = new([("A", "Noto Sans", 240, false, ink)]);
            overBudgetDraw = new([("ABCDEFGHIJKLMNOPQRSTUVWXYZ", "Noto Sans", 240, false, ink)]);
        }
        else
        {
            // Distinct sizes of a space fill the table without using any coverage bytes.
            var spaces = Enumerable.Range(0, 1024)
                .Select(index => (" ", "Noto Sans", 4d + index * 0.125, false, ink))
                .ToArray();
            warmDraw = new(spaces);
            overBudgetDraw = new([(" ", "Noto Sans", 132, false, ink)]);
        }

        Assert.That(session.Draw(warmDraw, geometry, null), Is.True);
        var glyphMasks = GetSessionGlyphMasks(session)
            ?? throw new AssertionException("The session discarded glyph masks within both limits.");
        Assert.That(glyphMasks.Count, Is.EqualTo(exceedCoverageBytes ? 1 : 1024));

        Assert.That(session.Draw(overBudgetDraw, geometry, null), Is.True);
        Assert.That(glyphMasks.Count, Is.EqualTo(exceedCoverageBytes ? 26 : 1025));
        long coverageBytes = CoverageBytes(glyphMasks);
        TestContext.Out.WriteLine($"Oversized draw used {glyphMasks.Count} entries and {coverageBytes} coverage bytes.");
        if (exceedCoverageBytes)
            Assert.That(coverageBytes, Is.GreaterThan(256 * 1024));
        else
            Assert.That(coverageBytes, Is.Zero);

        Assert.That(GetSessionGlyphMasks(session), Is.Null, "the session drops the table and its backing capacity after an over-budget draw");

        Assert.That(session.Draw(warmDraw, geometry, null), Is.True);
        Assert.That(GetSessionGlyphMasks(session)!.Count, Is.GreaterThan(0), "a later draw starts a fresh retained table");

        presenter.FailPresent = true;
        Assert.Throws<InvalidOperationException>(() => session.Draw(overBudgetDraw, geometry, null));
        Assert.That(GetSessionGlyphMasks(session), Is.Null, "a failing draw also drops an over-budget table");
    }

    [Test]
    public void DirectDrawingKeepsTheGubbFrameWithAnOpaquePresenter()
    {
        const int width = 400;
        const int height = 100;
        const double titleHeight = 20;
        var frame = new UiFrameSnapshot(UiNativeTargetKind.Win32, string.Empty, true, false,
            0, 0, 1, titleHeight);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(new LogicalBounds(0, 0, width, height - titleHeight), 1),
            width, height, ContentOffsetY: titleHeight, Frame: frame);
        var contentBounds = new LogicalBounds(0, 0, width, height - titleHeight);
        var colour = new RgbColor(20, 80, 160);

        var capturedPresenter = new TestCpuPresenter();
        using (var capturedSession = new CpuRenderSession(capturedPresenter))
            Assert.That(capturedSession.Draw(new PartialColourFrame(contentBounds, colour), null, geometry, null), Is.True);

        var directPresenter = new TestCpuPresenter();
        using (var directSession = new CpuRenderSession(directPresenter))
            Assert.That(directSession.Draw(new SolidDirectDrawing(colour), geometry, null), Is.True);

        Assert.That(Pixel(directPresenter.Pixels, width, 150, 10),
            Is.EqualTo(Pixel(capturedPresenter.Pixels, width, 150, 10)),
            "direct content keeps the same caption pixels as captured content, away from the border and buttons");
        Assert.That(Pixel(directPresenter.Pixels, width, 150, 40),
            Is.EqualTo(Pixel(capturedPresenter.Pixels, width, 150, 40)),
            "direct content inside the window frame matches the captured-content route");
    }

    [Test]
    public async Task CapturesNextPresentedFrameAndCopiesReusedPresenterMemory()
    {
        var presenter = new TestCpuPresenter { ReuseMemory = true, BusyAcquisitions = 1 };
        using var session = new CpuRenderSession(presenter);
        var viewport = new LogicalBounds(0, 0, 4, 3);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, 1), 4, 3);

        Task<TestingSurfacePixels> capture = session.CaptureSurfacePixelsAsync(CancellationToken.None);
        Assert.Throws<InvalidOperationException>(() => session.CaptureSurfacePixelsAsync(CancellationToken.None));
        Assert.That(session.Draw(new ColourFrame(new RgbColor(20, 40, 60)), null, geometry, null), Is.False,
            "a busy presenter leaves the request for its next draw");
        Assert.That(capture.IsCompleted, Is.False);

        Assert.That(session.Draw(new ColourFrame(new RgbColor(20, 40, 60)), null, geometry, null), Is.True);
        TestingSurfacePixels pixels = await capture;
        Assert.That(pixels.Format, Is.EqualTo("bgra8-premultiplied"));
        Assert.That(pixels.Width, Is.EqualTo(4));
        Assert.That(pixels.Height, Is.EqualTo(3));
        Assert.That(Pixel(pixels.Bytes, 4, 1, 1), Is.EqualTo(new byte[] { 60, 40, 20, 255 }));
        byte[] capturedBytes = pixels.Bytes.ToArray();
        byte[] presenterMemory = presenter.Pixels;
        Assert.That(session.Draw(new ColourFrame(new RgbColor(90, 80, 70)), null, geometry, null), Is.True);
        Assert.That(presenter.Pixels, Is.SameAs(presenterMemory), "the presenter reused its backing buffer");
        Assert.That(pixels.Bytes, Is.EqualTo(capturedBytes), "later drawing cannot change the completed screenshot");
    }

    [Test]
    public void ClearsMovedContentInReusedPresenterMemoryAndDrawsAtTheResizedGeometry()
    {
        var presenter = new TestCpuPresenter { ReuseMemory = true };
        using var session = new CpuRenderSession(presenter);
        var firstViewport = new LogicalBounds(0, 0, 8, 4);
        var firstGeometry = new UiGeometrySnapshot(new WindowGeometry(firstViewport, 1), 8, 4);

        Assert.That(session.Draw(new PartialColourFrame(new LogicalBounds(1, 1, 3, 2), new RgbColor(210, 30, 20)),
            null, firstGeometry, null), Is.True);
        byte[] reusedPixels = presenter.Pixels;
        Assert.That(Pixel(reusedPixels, 8, 2, 1), Is.EqualTo(new byte[] { 20, 30, 210, 255 }));

        Assert.That(session.Draw(new PartialColourFrame(new LogicalBounds(5, 1, 2, 2), new RgbColor(20, 190, 60)),
            null, firstGeometry, null), Is.True);
        Assert.That(presenter.Pixels, Is.SameAs(reusedPixels), "the presenter reuses memory for the same pixel extent");
        Assert.That(Pixel(presenter.Pixels, 8, 2, 1), Is.EqualTo(new byte[] { 0, 0, 0, 255 }),
            "the old partial frame content is cleared before the next frame draws");
        Assert.That(Pixel(presenter.Pixels, 8, 5, 1), Is.EqualTo(new byte[] { 60, 190, 20, 255 }));

        var resizedViewport = new LogicalBounds(0, 0, 12, 5);
        var resizedGeometry = new UiGeometrySnapshot(new WindowGeometry(resizedViewport, 1), 12, 5);
        Assert.That(session.Draw(new PartialColourFrame(new LogicalBounds(9, 2, 2, 2), new RgbColor(40, 80, 220)),
            null, resizedGeometry, null), Is.True);
        Assert.That(presenter.Pixels, Is.Not.SameAs(reusedPixels), "a changed pixel extent uses resized presenter memory");
        Assert.That(Pixel(presenter.Pixels, 12, 5, 1), Is.EqualTo(new byte[] { 0, 0, 0, 255 }),
            "the resized frame has no stale pixels at the former content position");
        Assert.That(Pixel(presenter.Pixels, 12, 9, 2), Is.EqualTo(new byte[] { 220, 80, 40, 255 }),
            "the moved content is drawn at its resized geometry");
    }

    [Test]
    public void RetiresCancelledAndFailedSoftwareSurfaceCaptures()
    {
        var presenter = new TestCpuPresenter();
        var session = new CpuRenderSession(presenter);
        using var cancellation = new CancellationTokenSource();
        Task<TestingSurfacePixels> cancelled =
            session.CaptureSurfacePixelsAsync(cancellation.Token);
        cancellation.Cancel();
        Assert.That(cancelled.IsCanceled, Is.True);

        var viewport = new LogicalBounds(0, 0, 4, 3);
        var geometry = new UiGeometrySnapshot(new WindowGeometry(viewport, 1), 4, 3);
        Task<TestingSurfacePixels> failedDraw =
            session.CaptureSurfacePixelsAsync(CancellationToken.None);
        Assert.Throws<InvalidOperationException>(() => session.Draw(new ThrowingDirectDrawing(), geometry, null));
        Assert.That(failedDraw.Exception?.InnerException, Is.TypeOf<InvalidOperationException>());

        presenter.FailPresent = true;
        Task<TestingSurfacePixels> failedPresent =
            session.CaptureSurfacePixelsAsync(CancellationToken.None);
        Assert.Throws<InvalidOperationException>(() => session.Draw(new ColourFrame(new RgbColor(1, 2, 3)), null, geometry, null));
        Assert.That(failedPresent.Exception?.InnerException, Is.TypeOf<InvalidOperationException>());

        Task<TestingSurfacePixels> retired =
            session.CaptureSurfacePixelsAsync(CancellationToken.None);
        Assert.That(session.Retire().State, Is.EqualTo(UiRetirementState.Retired));
        Assert.That(retired.Exception?.InnerException, Is.TypeOf<ObjectDisposedException>());
    }

    [Test]
    public void ScalesImagesAndReplaysPreviewWithinRoundedParentClip()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        byte[] pixels = new byte[16 * 16 * 4];
        var context = new CpuDrawingContext(pixels, 16, 16, 16 * 4, provider, scale: 2);
        var viewport = new LogicalBounds(0, 0, 8, 8);
        var image = new Gubb.Assets.DecodedRasterImage(2, 1, [255, 0, 0, 128, 0, 255, 0, 255]);
        using (context.BeginControl(viewport, viewport))
            context.DrawImage(image, new LogicalBounds(1, 1, 2, 1));
        Assert.That(Pixel(pixels, 16, 2, 2), Is.EqualTo(new byte[] { 0, 0, 128, 128 }));
        Assert.That(Pixel(pixels, 16, 5, 2), Is.EqualTo(new byte[] { 0, 255, 0, 255 }));

        byte[] previewPixels = new byte[16 * 16 * 4];
        var previewContext = new CpuDrawingContext(previewPixels, 16, 16, 16 * 4, provider, scale: 2);
        var localBounds = new LogicalBounds(0, 0, 4, 4);
        using (previewContext.BeginControl(new LogicalBounds(2, 2, 4, 4), new LogicalBounds(2, 2, 4, 4),
            RoundedBoxContour.FromUniformRadius(localBounds, 2)))
            previewContext.DrawPreviewFrame(new SolidFrame(), 4, 4);
        Assert.That(Pixel(previewPixels, 16, 4, 4), Is.EqualTo(new byte[] { 0, 0, 0, 0 }), "the preview inherits the parent's rounded corner");
        Assert.That(Pixel(previewPixels, 16, 8, 8), Is.EqualTo(new byte[] { 0, 0, 255, 255 }), "the preview is offset into the parent bounds");
    }

    [Test]
    public void CropsImagesAndBlendsFractionalSharedEdgesWithoutDoublePainting()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        byte[] cropPixels = new byte[4 * 4];
        var cropContext = new CpuDrawingContext(cropPixels, 4, 1, 4 * 4, provider);
        var viewport = new LogicalBounds(0, 0, 4, 1);
        var image = new Gubb.Assets.DecodedRasterImage(4, 1,
            [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 0, 255]);
        using (cropContext.BeginControl(viewport, new LogicalBounds(1, 0, 2, 1)))
            cropContext.DrawImage(image, viewport);
        Assert.That(Pixel(cropPixels, 4, 0, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0 }));
        Assert.That(Pixel(cropPixels, 4, 1, 0), Is.EqualTo(new byte[] { 0, 255, 0, 255 }), "left crop retains the original source coordinates");
        Assert.That(Pixel(cropPixels, 4, 2, 0), Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
        Assert.That(Pixel(cropPixels, 4, 3, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0 }));

        byte[] pixels = new byte[8 * 8 * 4];
        var context = new CpuDrawingContext(pixels, 8, 8, 8 * 4, provider);
        var bounds = new LogicalBounds(0, 0, 8, 8);
        using (context.BeginControl(bounds, bounds))
        {
            context.FillRectangle(new LogicalBounds(0, 0, 1, 1), new RgbColor(10, 30, 100));
            context.FillRectangle(new LogicalBounds(0, 0, 1, 1), new RgbaColor(210, 110, 40, 128));
            context.FillRectangle(new LogicalBounds(2.25, 2.25, 1.25, 1), new RgbaColor(255, 0, 0, 128));
            context.FillRectangle(new LogicalBounds(3.5, 2.25, 1, 1), new RgbaColor(0, 255, 0, 128));
            context.DrawRoundedBox(new LogicalBounds(1, 4, 5, 4), 0,
                new RgbaColor(70, 80, 90, 255), 1, null, new RgbColor(200, 20, 10));
        }

        Assert.That(Pixel(pixels, 8, 0, 0), Is.EqualTo(new byte[] { 70, 70, 110, 255 }), "alpha blends over an opaque premultiplied destination");
        Assert.That(Pixel(pixels, 8, 3, 2), Is.EqualTo(new byte[] { 0, 0, 128, 128 }));
        Assert.That(Pixel(pixels, 8, 4, 2), Is.EqualTo(new byte[] { 0, 128, 0, 128 }), "the shared fractional edge is painted once");
        Assert.That(Pixel(pixels, 8, 2, 4), Is.EqualTo(new byte[] { 90, 80, 70, 255 }), "a bottom-only border keeps the background above it");
        Assert.That(Pixel(pixels, 8, 1, 5), Is.EqualTo(new byte[] { 90, 80, 70, 255 }), "a bottom-only border keeps the background at the sides");
        Assert.That(Pixel(pixels, 8, 2, 7), Is.EqualTo(new byte[] { 10, 20, 200, 255 }), "the bottom border uses its own colour");
    }

    [Test]
    public void DrawsUnscaledImagesFromClippedSourceRowsAndColumns()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 5;
        const int height = 5;
        const int rowPixels = width + 1;
        const int stride = rowPixels * 4;
        byte[] pixels = new byte[stride * height];
        pixels.AsSpan().Fill(40);

        var source = new DecodedRasterImage(4, 4,
        [
            1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 255, 10, 11, 12, 255,
            13, 14, 15, 255, 200, 100, 20, 128, 30, 220, 40, 0, 50, 60, 70, 255,
            21, 22, 23, 255, 80, 90, 200, 255, 100, 110, 120, 128, 31, 32, 33, 255,
            34, 35, 36, 255, 37, 38, 39, 255, 40, 41, 42, 255, 43, 44, 45, 255
        ]);
        var context = new CpuDrawingContext(pixels, width, height, stride, provider, scale: 1.25);

        // The snapped image occupies four pixels per side. Only the middle two rows and columns are visible.
        using (context.BeginControl(new LogicalBounds(1, 1, 3, 3), new LogicalBounds(1.5, 1.5, 1.5, 1.5)))
            context.DrawImage(source, new LogicalBounds(0, 0, 3, 3));

        Assert.That(Pixel(pixels, rowPixels, 2, 2), Is.EqualTo(new byte[] { 30, 70, 120, 148 }),
            "partial alpha blends with the existing background at the cropped source offset");
        Assert.That(Pixel(pixels, rowPixels, 3, 2), Is.All.EqualTo((byte)40),
            "transparent pixels leave the destination unchanged");
        Assert.That(Pixel(pixels, rowPixels, 2, 3), Is.EqualTo(new byte[] { 200, 90, 80, 255 }),
            "opaque pixels are written in BGRA order at the next source row");
        Assert.That(Pixel(pixels, rowPixels, 3, 3), Is.EqualTo(new byte[] { 80, 75, 70, 148 }));
        Assert.That(Pixel(pixels, rowPixels, 1, 2), Is.All.EqualTo((byte)40),
            "pixels outside the clipped image remain untouched");

        for (int y = 0; y < height; y++)
            Assert.That(Pixel(pixels, rowPixels, width, y), Is.All.EqualTo((byte)40), "row padding remains untouched");
    }

    [Test]
    public void SamplesRoundedAndClippedScaledImages()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        byte[] opaquePixels = new byte[8 * 8 * 4];
        opaquePixels.AsSpan().Fill(255);
        var opaqueImage = new DecodedRasterImage(8, 8, opaquePixels);
        byte[] roundedPixels = new byte[8 * 8 * 4];
        var roundedContext = new CpuDrawingContext(roundedPixels, 8, 8, 8 * 4, provider);
        var roundedBounds = new LogicalBounds(0, 0, 8, 8);

        using (roundedContext.BeginControl(roundedBounds, roundedBounds,
            RoundedBoxContour.FromUniformRadius(roundedBounds, 4)))
            roundedContext.DrawImage(opaqueImage, roundedBounds);

        Assert.That(Pixel(roundedPixels, 8, 0, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0 }),
            "the rounded clip keeps the image sampler's corner coverage");
        Assert.That(Pixel(roundedPixels, 8, 4, 4), Is.All.EqualTo((byte)255));

        byte[] scaledPixels = new byte[4 * 2 * 4];
        var scaledContext = new CpuDrawingContext(scaledPixels, 4, 2, 4 * 4, provider, scale: 2);
        var scaledViewport = new LogicalBounds(0, 0, 2, 1);
        var scaledImage = new DecodedRasterImage(2, 1, [255, 0, 0, 255, 0, 255, 0, 255]);

        using (scaledContext.BeginControl(scaledViewport, new LogicalBounds(0, 0, 1, 0.5)))
            scaledContext.DrawImage(scaledImage, scaledViewport);

        Assert.That(Pixel(scaledPixels, 4, 0, 0), Is.EqualTo(new byte[] { 0, 0, 255, 255 }));
        Assert.That(Pixel(scaledPixels, 4, 1, 0), Is.EqualTo(new byte[] { 0, 0, 255, 255 }),
            "the clipped scaled draw keeps sampling from its original destination bounds");
        Assert.That(Pixel(scaledPixels, 4, 2, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0 }));
    }

    [TestCase(1, 0, 0)]
    [TestCase(1, 0.25, 1)]
    [TestCase(1, 0.5, 1)]
    [TestCase(1.25, 2, 3)]
    public void DrawsUnfilledUniformSoftwareBordersAtTheExpectedPixelWidth(
        double scale, double borderWidth, int expectedPixelWidth)
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        int surfaceSize = (int)Math.Ceiling(22 * scale);
        byte[] pixels = new byte[surfaceSize * surfaceSize * 4];
        var context = new CpuDrawingContext(pixels, surfaceSize, surfaceSize, surfaceSize * 4, provider, scale: scale);
        var bounds = new LogicalBounds(4, 4, 16, 16);
        using (context.BeginControl(new LogicalBounds(0, 0, surfaceSize, surfaceSize)))
            context.DrawRoundedBox(bounds, 3, null, borderWidth, new RgbColor(10, 20, 30), null);

        int left = (int)Math.Round(bounds.X * scale);
        int top = (int)Math.Round(bounds.Y * scale);
        int right = (int)Math.Round(bounds.Right * scale);
        int bottom = (int)Math.Round(bounds.Bottom * scale);
        int middle = (int)Math.Round((bounds.X + bounds.Width / 2) * scale);
        byte[] border = [30, 20, 10, 255];

        for (int offset = 0; offset <= expectedPixelWidth; offset++)
        {
            byte[] expected = offset < expectedPixelWidth ? border : [0, 0, 0, 0];
            Assert.That(Pixel(pixels, surfaceSize, middle, top + offset), Is.EqualTo(expected), "top straight side");
            Assert.That(Pixel(pixels, surfaceSize, middle, bottom - 1 - offset), Is.EqualTo(expected), "bottom straight side");
            Assert.That(Pixel(pixels, surfaceSize, left + offset, middle), Is.EqualTo(expected), "left straight side");
            Assert.That(Pixel(pixels, surfaceSize, right - 1 - offset, middle), Is.EqualTo(expected), "right straight side");
        }

        Assert.That(Pixel(pixels, surfaceSize, middle, middle)[3], Is.Zero, "the unfilled centre stays transparent");
        Assert.That(Pixel(pixels, surfaceSize, left - 1, middle)[3], Is.Zero, "pixels outside the left edge stay transparent");
        Assert.That(Pixel(pixels, surfaceSize, right, middle)[3], Is.Zero, "pixels outside the right edge stay transparent");
        Assert.That(Pixel(pixels, surfaceSize, middle, top - 1)[3], Is.Zero, "pixels outside the top edge stay transparent");
        Assert.That(Pixel(pixels, surfaceSize, middle, bottom)[3], Is.Zero, "pixels outside the bottom edge stay transparent");
    }

    [Test]
    public void Rounded_frame_border_keeps_cpu_antialiased_curve_coverage()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const double scale = 1.25;
        const int surfaceSize = 50;
        byte[] pixels = new byte[surfaceSize * surfaceSize * 4];
        var context = new CpuDrawingContext(pixels, surfaceSize, surfaceSize, surfaceSize * 4, provider, scale);
        var colour = new RgbaColor(23, 61, 97, byte.MaxValue);
        var edge = new CapturedBorderEdge(2, colour);
        var decoration = new CapturedBoxDecoration(null, edge, edge, edge, edge, 8);
        var bounds = new LogicalBounds(4, 4, 24, 24);

        using (context.BeginControl(new LogicalBounds(0, 0, surfaceSize / scale, surfaceSize / scale)))
            RoundedBoxPainter.DrawFrameBorder(context, bounds, decoration, scale);

        // At 125% scale the outer arc is centred at (15, 15) with a 10-pixel radius.
        byte cornerAlpha = Pixel(pixels, surfaceSize, 8, 7)[3];
        Assert.That(cornerAlpha, Is.InRange(1, 254));
    }

    [Test]
    public void Translucent_rounded_frame_border_keeps_coloured_edges_and_respects_clip()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const double scale = 1.25;
        const int surfaceSize = 50;
        byte[] pixels = new byte[surfaceSize * surfaceSize * 4];
        var context = new CpuDrawingContext(pixels, surfaceSize, surfaceSize, surfaceSize * 4, provider, scale);
        var bounds = new LogicalBounds(4, 4, 24, 24);
        var left = new CapturedBorderEdge(2, new RgbaColor(20, 40, 220, 128));
        var top = new CapturedBorderEdge(2, new RgbaColor(220, 40, 20, 128));
        var right = new CapturedBorderEdge(2, new RgbaColor(20, 180, 40, 128));
        var bottom = new CapturedBorderEdge(2, new RgbaColor(200, 180, 20, 128));
        var decoration = new CapturedBoxDecoration(null, left, right, top, bottom, 8);
        var clip = new LogicalBounds(7.2, 4, 20.8, 24);

        using (context.BeginControl(new LogicalBounds(0, 0, surfaceSize / scale, surfaceSize / scale), clip))
            RoundedBoxPainter.DrawFrameBorder(context, bounds, decoration, scale);

        Assert.That(Pixel(pixels, surfaceSize, 20, 5), Is.EqualTo(new byte[] { 10, 20, 110, 128 }),
            "the clipped top edge keeps its translucent colour");
        Assert.That(Pixel(pixels, surfaceSize, 20, 7), Is.EqualTo(new byte[] { 5, 10, 55, 64 }),
            "a half-covered straight row keeps half the edge alpha");
        Assert.That(Pixel(pixels, surfaceSize, 9, 9), Is.EqualTo(new byte[] { 49, 16, 49, 105 }),
            "the clipped corner mixes equal parts of the left and top edges at partial coverage");
        Assert.That(Pixel(pixels, surfaceSize, 5, 20), Is.EqualTo(new byte[4]),
            "the clip excludes the left edge");
        Assert.That(Pixel(pixels, surfaceSize, 20, 20), Is.EqualTo(new byte[4]),
            "the border does not fill its centre");
        Assert.That(Pixel(pixels, surfaceSize, 35, 20), Is.EqualTo(new byte[4]),
            "pixels beyond the right edge remain clear");
        Assert.That(Pixel(pixels, surfaceSize, 33, 20), Is.EqualTo(new byte[] { 20, 90, 10, 128 }),
            "the right edge keeps its own translucent colour");
    }

    [Test]
    public void ResolvesCapturedIconsOnlyWhenVisibleAndKeepsTheFullDestinationForPartialDraws()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        var icon = new CountingIcon();
        CapturedIcon captured = icon.Capture(default);
        byte[] pixels = new byte[4 * 2 * 4];
        var context = new CpuDrawingContext(pixels, 4, 2, 4 * 4, provider, scale: 2);
        var viewport = new LogicalBounds(0, 0, 2, 1);

        using (context.BeginControl(viewport, new LogicalBounds(0, 0, 1, 1)))
            context.DrawImage(captured, new LogicalBounds(1, 0, 1, 0.5));
        Assert.That(icon.ResolveCount, Is.Zero, "a fully clipped icon is not resolved");

        using (context.BeginControl(viewport, viewport))
            context.DrawImage(captured, new LogicalBounds(0, 0, 0.2, 1));
        Assert.That(icon.ResolveCount, Is.Zero, "a destination that snaps to zero pixels is not resolved");

        using (context.BeginControl(viewport, new LogicalBounds(0.5, 0, 1, 0.5)))
            context.DrawImage(captured, viewport);

        Assert.That(icon.ResolveCount, Is.EqualTo(1));
        Assert.That((icon.LastWidth, icon.LastHeight), Is.EqualTo((4, 2)), "resolution uses the full snapped, scaled destination");
        Assert.That(Pixel(pixels, 4, 0, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0 }));
        Assert.That(Pixel(pixels, 4, 1, 0), Is.EqualTo(new byte[] { 0, 255, 0, 255 }), "the left clip samples the corresponding destination column");
        Assert.That(Pixel(pixels, 4, 2, 0), Is.EqualTo(new byte[] { 255, 0, 0, 255 }), "the right clip keeps the same full-destination mapping");
        Assert.That(Pixel(pixels, 4, 3, 0), Is.EqualTo(new byte[] { 0, 0, 0, 0 }));
    }

    [Test]
    public void DrawsPlainPreparedInlineAndEditableTextThroughSharedProvider()
    {
        using var preparation = new TextPreparation(new HarfBuzzFreeTypeTextProvider());
        var prepared = preparation.Prepare("prepared", "Noto Sans", 12, 100);
        byte[] pixels = new byte[128 * 64 * 4];
        var context = new CpuDrawingContext(pixels, 128, 64, 128 * 4, (ITextProvider)preparation.TextProvider);
        var bounds = new LogicalBounds(0, 0, 128, 64);
        using (context.BeginControl(bounds, bounds))
        {
            context.DrawText("plain\nignored", "Noto Sans", 12, new RgbaColor(255, 20, 20, 255), new LogicalBounds(0, 0, 60, 18));
            context.DrawItalicText("italic", "Noto Sans", 12, new RgbaColor(20, 255, 20, 255), new LogicalBounds(0, 16, 60, 18));
            context.DrawPreparedText(prepared, new RgbaColor(20, 20, 255, 255), new LogicalBounds(0, 32, 60, 14));
            context.DrawInlinePreparedText(prepared, [new RgbaColor(255, 220, 20, 255)], [true], new LogicalBounds(60, 32, 60, 14));
            context.DrawEditableTextLine("long editable line", 12, new RgbaColor(255, 255, 255, 255), new LogicalBounds(0, 48, 40, 14),
                true, "Noto Sans", FontWeight.Normal, new RgbaColor(255, 0, 255, 255), 1);
        }

        Assert.That(CountPixels(pixels, 128, static (b, g, r, a) => a > 0 && r > g * 2), Is.GreaterThan(5));
        Assert.That(CountPixels(pixels, 128, static (b, g, r, a) => a > 0 && g > r * 2), Is.GreaterThan(5));
        Assert.That(CountPixels(pixels, 128, static (b, g, r, a) => a > 0 && b > r * 2), Is.GreaterThan(5));
        Assert.That(CountPixels(pixels, 128, static (b, g, r, a) => a > 0 && r > 180 && g > 120 && b < 100), Is.GreaterThan(5));
        Assert.That(CountPixels(pixels, 128, static (b, g, r, a) => a > 0 && r > 180 && b > 180), Is.GreaterThan(1), "editable text shows its caret after scrolling to the end");
    }

    [Test]
    public void LetterSpacingMovesTheSecondSharedCpuGlyph()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 100;
        const int height = 32;
        byte[] ordinaryPixels = new byte[width * height * 4];
        byte[] spacedPixels = new byte[width * height * 4];
        var bounds = new LogicalBounds(0, 0, width, height);
        var ordinaryContext = new CpuDrawingContext(ordinaryPixels, width, height, width * 4, provider);
        var spacedContext = new CpuDrawingContext(spacedPixels, width, height, width * 4, provider);

        using (ordinaryContext.BeginControl(bounds))
            ordinaryContext.DrawText("AA", "Noto Sans", 20, new RgbaColor(255, 255, 255, 255), bounds);
        using (spacedContext.BeginControl(bounds))
            spacedContext.DrawText("AA", "Noto Sans", 20, new RgbaColor(255, 255, 255, 255), bounds,
                spacing: new TextSpacing(LetterSpacing: 16));

        int ordinaryRight = RightmostInk(ordinaryPixels, width);
        int spacedRight = RightmostInk(spacedPixels, width);
        Assert.That(spacedRight - ordinaryRight, Is.EqualTo(16),
            "shared CPU glyph placement applies letter spacing between the two clusters");

        static int RightmostInk(byte[] pixels, int surfaceWidth)
        {
            for (int x = surfaceWidth - 1; x >= 0; x--)
                for (int y = 0; y < pixels.Length / (surfaceWidth * 4); y++)
                    if (pixels[(y * surfaceWidth + x) * 4 + 3] != 0) return x;
            return -1;
        }
    }

    [Test]
    public void CpuGlyphsBlendTextAlphaWithCoverageIntoPremultipliedBgra()
    {
        using var provider = new HarfBuzzFreeTypeTextProvider();
        const int width = 100;
        const int height = 32;
        byte[] pixels = new byte[width * height * 4];
        var context = new CpuDrawingContext(pixels, width, height, width * 4, provider);
        using (context.BeginControl(new LogicalBounds(0, 0, width, height)))
            context.DrawText("A", "Noto Sans", 20, new RgbaColor(200, 100, 50, 96),
                new LogicalBounds(0, 0, width, height));

        byte[][] inkPixels = Enumerable.Range(0, width * height)
            .Select(index => pixels.AsSpan(index * 4, 4).ToArray())
            .Where(pixel => pixel[3] != 0)
            .ToArray();
        Assert.That(inkPixels, Is.Not.Empty);
        Assert.That(inkPixels.All(pixel => pixel[3] <= 96), Is.True,
            "glyph coverage multiplies the authored text alpha");
        Assert.That(inkPixels.All(pixel => pixel[0] <= pixel[3] && pixel[1] <= pixel[3] && pixel[2] <= pixel[3]), Is.True,
            "glyph channels remain premultiplied by the resulting alpha");
    }

    private sealed class CountingIcon : IconImage
    {
        public int ResolveCount { get; private set; }
        public int LastWidth { get; private set; }
        public int LastHeight { get; private set; }
        internal override double AspectRatio => 4;

        internal override DecodedRasterImage Resolve(int pixelWidth, int pixelHeight,
            RgbaColor foreground, bool tintWithCurrentColor)
        {
            ResolveCount++;
            LastWidth = pixelWidth;
            LastHeight = pixelHeight;
            return new DecodedRasterImage(4, 2,
                [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 0, 255,
                 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 0, 255]);
        }
    }

    private sealed class SolidFrame : ICapturedDrawingFrame
    {
        public void Draw(IControlDrawingContext context, LogicalBounds viewport)
        {
            using (context.BeginControl(viewport, viewport))
                context.FillRectangle(viewport, new RgbColor(255, 0, 0));
        }

        public void Dispose() { }
    }

    private sealed class RecoveringPreviewFrame : ICapturedDrawingFrame
    {
        public void Draw(IControlDrawingContext context, LogicalBounds viewport)
        {
            var failedBounds = new LogicalBounds(2, 2, 2, 2);
            var localBounds = new LogicalBounds(0, 0, 2, 2);
            var failure = new InvalidOperationException("Preview replay failed.");

            InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() =>
            {
                var contour = RoundedBoxContour.FromUniformRadius(localBounds, 1);
                using IDisposable scope = context.BeginControl(failedBounds, failedBounds, contour);
                context.FillRectangle(localBounds, new RgbColor(255, 0, 0));
                throw failure;
            })!;
            Assert.That(thrown, Is.SameAs(failure));

            using (context.BeginControl(viewport, viewport))
                context.FillRectangle(viewport, new RgbColor(0, 255, 0));
        }

        public void Dispose() { }
    }

    private sealed class ColourFrame(RgbColor colour) : ICapturedDrawingFrame
    {
        public void Draw(IControlDrawingContext context, LogicalBounds viewport)
        {
            using (context.BeginControl(viewport, viewport))
                context.FillRectangle(viewport, colour);
        }

        public void Dispose() { }
    }

    private sealed class PartialColourFrame(LogicalBounds bounds, RgbColor colour) : ICapturedDrawingFrame
    {
        public void Draw(IControlDrawingContext context, LogicalBounds viewport)
        {
            using (context.BeginControl(viewport, viewport))
                context.FillRectangle(bounds, colour);
        }

        public void Dispose() { }
    }

    private static byte[] Pixel(byte[] pixels, int width, int x, int y) => pixels.AsSpan((y * width + x) * 4, 4).ToArray();

    private sealed class TestCpuPresenter : ICpuPresenter
    {
        public byte[] Pixels { get; private set; } = [];
        public bool Presented { get; private set; }
        public int PresentCount { get; private set; }
        public int DisposeCount { get; private set; }
        public bool ReuseMemory { get; init; }
        public int BusyAcquisitions { get; set; }
        public bool FailPresent { get; set; }

        public bool TryAcquire(int width, int height, UiNativePaintTarget? paintTarget, out Memory<byte> pixels)
        {
            if (BusyAcquisitions > 0)
            {
                BusyAcquisitions--;
                pixels = default;
                return false;
            }

            int byteLength = checked(width * height * 4);
            if (!ReuseMemory || Pixels.Length != byteLength)
                Pixels = new byte[byteLength];
            pixels = Pixels;
            return true;
        }

        public void Present(int width, int height, UiNativePaintTarget? paintTarget)
        {
            if (FailPresent)
                throw new InvalidOperationException("Present failed.");
            Presented = true;
            PresentCount++;
        }

        public void Dispose() => DisposeCount++;
    }

    private static GlyphMasks? GetSessionGlyphMasks(CpuRenderSession session) =>
        (GlyphMasks?)typeof(CpuRenderSession).GetField("_glyphMasks",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(session);

    private static long CoverageBytes(GlyphMasks glyphMasks) =>
        glyphMasks.Values.Sum(bitmap => (long)bitmap.Coverage.Length);

    private sealed class GlyphBatchDrawing(
        (string Text, string Family, double Size, bool Italic, RgbaColor Colour)[] glyphs) : IUiDirectDrawing
    {
        public void Draw(IControlDrawingContext drawing, LogicalBounds viewport)
        {
            using var control = drawing.BeginControl(viewport, viewport);
            foreach (var (text, family, size, italic, colour) in glyphs)
            {
                var bounds = new LogicalBounds(viewport.X, viewport.Y, viewport.Width, Math.Max(size * 1.5, 24));
                if (italic)
                    drawing.DrawItalicText(text, family, size, colour, bounds);
                else
                    drawing.DrawText(text, family, size, colour, bounds);
            }
        }
    }

    private sealed class WindowBoundTestControl : Control, IUiWindowBoundControl
    {
        internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) =>
            new EmptyDrawing();
    }

    private sealed record EmptyDrawing : ControlDrawing
    {
        internal override void Draw(IControlDrawingContext context, double width, double height) { }
    }

    private sealed class CountingFrame(string name, List<string> calls) : ICapturedDrawingFrame
    {
        public void Draw(IControlDrawingContext context, LogicalBounds viewport)
        {
            calls.Add(name);
            using (context.BeginControl(viewport))
                context.FillRectangle(viewport, new RgbColor(20, 30, 40));
        }

        public void Dispose() { }
    }

    private sealed class ThrowingDirectDrawing : IUiDirectDrawing
    {
        public void Draw(IControlDrawingContext drawing, LogicalBounds viewport) =>
            throw new InvalidOperationException("Direct drawing failed.");
    }

    private sealed class SolidDirectDrawing(RgbColor colour) : IUiDirectDrawing
    {
        public void Draw(IControlDrawingContext drawing, LogicalBounds viewport)
        {
            using var control = drawing.BeginControl(viewport, viewport);
            drawing.FillRectangle(viewport, colour);
        }
    }

    private static void AssertCaretPixel(byte[] pixels, int width, VulkanDrawPayloadView<VulkanTextEditor> view)
    {
        VulkanTextEditor editor = view.Payload;
        PixelBounds bounds = view.Bounds;
        Assert.That(editor.Geometry.TryLocate(editor.Caret, out int line, out double x, out _, out _, editor.CaretVisualLine), Is.True);
        int pixelX = (int)Math.Clamp(Math.Round(bounds.X - editor.ScrollX + x), bounds.X, bounds.X + bounds.Width - 1);
        int pixelY = (int)Math.Round(bounds.Y - editor.ScrollY + line * editor.Geometry.LineHeight + 1);
        RgbaColor ink = editor.CaretColour ?? editor.Colour;
        Assert.That(Pixel(pixels, width, pixelX, pixelY), Is.EqualTo(new byte[] { ink.B, ink.G, ink.R, ink.A }), "caret ink is present at the captured caret position");
    }

    private static void AssertSelectionPixel(byte[] pixels, int width, VulkanDrawPayloadView<VulkanTextEditor> view)
    {
        VulkanTextEditor editor = view.Payload;
        PixelBounds bounds = view.Bounds;
        int start = Math.Min(editor.Anchor, editor.Caret);
        int end = Math.Max(editor.Anchor, editor.Caret);
        int lineIndex = editor.Geometry.GetLineRange(start, end).First;
        TextEditorLineGeometry line = editor.Geometry.Lines[lineIndex];
        int boundary = 0;
        while (line.Boundaries[boundary] != start) boundary++;
        double x = bounds.X - editor.ScrollX + (line.Positions[boundary] + line.Positions[boundary + 1]) / 2;
        int pixelX = (int)Math.Round(x);
        int pixelY = (int)Math.Round(bounds.Y - editor.ScrollY + lineIndex * editor.Geometry.LineHeight + editor.Geometry.LineHeight - 2);
        Assert.That(Pixel(pixels, width, pixelX, pixelY), Is.EqualTo(new byte[] { 160, 72, 32, 255 }), "the selected cell background is drawn at its captured geometry");
    }

    private static int CountPixels(byte[] pixels, int width, Func<byte, byte, byte, byte, bool> predicate)
    {
        int count = 0;
        for (int index = 0; index < pixels.Length; index += 4)
            if (predicate(pixels[index], pixels[index + 1], pixels[index + 2], pixels[index + 3])) count++;
        return count;
    }

    private static (int Top, int Bottom) GreenInkVerticalBounds(byte[] pixels, int surfaceWidth)
    {
        int top = int.MaxValue;
        int bottom = -1;
        int surfaceHeight = pixels.Length / (surfaceWidth * 4);
        for (int y = 0; y < surfaceHeight; y++)
        for (int x = 0; x < surfaceWidth; x++)
        {
            int index = (y * surfaceWidth + x) * 4;
            if (pixels[index + 3] == 0 || pixels[index + 1] <= pixels[index] + 30 ||
                pixels[index + 1] <= pixels[index + 2] + 30)
                continue;

            top = Math.Min(top, y);
            bottom = y;
        }

        return bottom < 0 ? (-1, -1) : (top, bottom);
    }

    private static int CountPixelsInHorizontalRange(byte[] pixels, int width, int top, int bottom,
        int left, int right, Func<byte, byte, byte, byte, bool> predicate)
    {
        int count = 0;
        int clippedLeft = Math.Clamp(left, 0, width);
        int clippedRight = Math.Clamp(right, clippedLeft, width);
        int surfaceHeight = pixels.Length / (width * 4);
        int clippedTop = Math.Clamp(top, 0, surfaceHeight);
        int clippedBottom = Math.Clamp(bottom, clippedTop, surfaceHeight);
        for (int y = clippedTop; y < clippedBottom; y++)
        for (int x = clippedLeft; x < clippedRight; x++)
        {
            int index = (y * width + x) * 4;
            if (predicate(pixels[index], pixels[index + 1], pixels[index + 2], pixels[index + 3]))
                count++;
        }

        return count;
    }
}
