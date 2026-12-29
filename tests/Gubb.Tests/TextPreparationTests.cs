using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using Gubb.TextLayout;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TextPreparationTests
{
    [Test]
    public void PreparedTextLineSpanMatchesItsReadOnlyGlyphView()
    {
        PreparedGlyph[] source =
        [
            new PreparedGlyph(65, 4, 0, 1, 0),
            new PreparedGlyph(66, 5, 0, 0, 1)
        ];
        var line = new PreparedTextLine(10, source);
        source[0] = new PreparedGlyph(67, 99, 0, 0, 0);

        Assert.That(line.GlyphSpan.ToArray(), Is.EqualTo(line.Glyphs));
        Assert.That(line.GlyphSpan[0].Index, Is.EqualTo(65));
    }

    [Test]
    public void EditorPreservesHardBreakSourceOffsetsIncludingCrLfAndTrailingEmptyLine()
    {
        using var preparation = Create();

        var geometry = preparation.PrepareEditor("ab\r\ncd\ne\n", 10, 0, wrap: false);

        Assert.That(geometry.Lines.Select(line => (line.Start, line.End, line.BreakEnd)),
            Is.EqualTo(new[] { (0, 2, 4), (4, 6, 7), (7, 8, 9), (9, 9, 9) }));
        Assert.That(geometry.Lines[1].Boundaries, Is.EqualTo(new[] { 4, 5, 6 }));
    }

    [Test]
    public void EditorTabsAdvanceToNextFourColumnStop()
    {
        using var preparation = Create();

        var geometry = preparation.PrepareEditor("a\tb", 10, 0, wrap: false);

        Assert.That(geometry.Lines[0].Width, Is.EqualTo(6));
        Assert.That(geometry.Lines[0].Positions, Is.EqualTo(new[] { 0d, 2d, 4d, 6d }));
        Assert.That(geometry.Lines[0].Glyphs.Select(glyph => glyph.SourceCluster), Is.EqualTo(new[] { 0, 1, 1, 2 }));
    }

    [Test]
    public void EditorTrackedTabUsesTrackedPenWhenWrapping()
    {
        using var preparation = new TextPreparation(new ClusterAwareShaper());

        TextEditorGeometry editor = preparation.PrepareEditor("AB\t", 10, 10, wrap: true,
            spacing: new TextSpacing(LetterSpacing: 2));

        Assert.That(editor.Lines.Select(line => line.Width), Is.EqualTo(new[] { 6d, 4d }));
    }

    [Test]
    public void PreservedTrackedTabUsesTrackedPenForMeasurementAndEmission()
    {
        using var preparation = new TextPreparation(new ClusterAwareShaper());
        InlineTextRun[] runs = [new("A\tB", 1, FontFamily: "fixture", FontSize: 10,
            Spacing: new TextSpacing(LetterSpacing: 1))];

        PreparedInlineTextLayout preserved = preparation.PrepareInline(runs, "fixture", 10, 11,
            TextAlignment.Left, WhiteSpaceMode.Pre);
        InlineTextRun[] anywhereRuns = [runs[0] with { OverflowWrap = OverflowWrapMode.Anywhere }];
        PreparedInlineTextLayout preWrap = preparation.PrepareInline(anywhereRuns, "fixture", 10, 11,
            TextAlignment.Left, WhiteSpaceMode.PreWrap);

        Assert.That(preserved.Text.Lines.Select(line => line.Glyphs.Sum(glyph => glyph.XAdvance)),
            Is.EqualTo(new[] { 11d }));
        Assert.That(preWrap.Text.Lines.Select(line => line.Glyphs.Sum(glyph => glyph.XAdvance)),
            Is.EqualTo(new[] { 11d }));
    }

    [Test]
    public void TextSpacingUsesShapedClustersAndPreservesNaturalEditableLineHeight()
    {
        using var preparation = new TextPreparation(new ClusterAwareShaper());
        var spacing = new TextSpacing(LineHeight: 0, LetterSpacing: 0.5);

        PreparedTextLayout prepared = preparation.Prepare("a\u0301b", "fixture", 10, 100, spacing: spacing);
        TextContentMetrics measured = preparation.MeasureText("a\u0301b", "fixture", 10, wrap: false,
            includeBaseline: true, spacing: spacing);
        PreparedTextLayout rawSingleLine = preparation.PrepareSingleLine("a b", "fixture", 10, spacing: spacing);
        TextEditorGeometry editor = preparation.PrepareEditor("ab", 10, 100, wrap: false, spacing: spacing);
        TextEditorGeometry textBox = preparation.PrepareTextBox("a\u0301b", "fixture", 10, isPassword: false, spacing: spacing);

        Assert.That(prepared.Height, Is.Zero);
        Assert.That(prepared.Lines[0].LineHeight, Is.Zero);
        Assert.That(prepared.Lines[0].Baseline, Is.EqualTo(1));
        Assert.That(prepared.Lines[0].Glyphs.Sum(glyph => glyph.XAdvance), Is.EqualTo(4.5));
        Assert.That(prepared.Lines[0].Glyphs.Select(glyph => glyph.SourceCluster), Is.EqualTo(new[] { 0, 0, 2 }));
        Assert.That(prepared.Lines[0].Glyphs.Select(glyph => glyph.XAdvance), Is.EqualTo(new[] { 2d, 0.5d, 2d }));
        Assert.That(measured.MaxContentWidth, Is.EqualTo(prepared.Lines[0].Glyphs.Sum(glyph => glyph.XAdvance)));
        Assert.That(measured.LineHeight, Is.Zero);
        Assert.That(measured.Baseline!.Value.Centered, Is.EqualTo(1));
        Assert.That(rawSingleLine.Lines, Has.Count.EqualTo(1));
        Assert.That(LineText(rawSingleLine.Lines[0]), Is.EqualTo("a b"));
        Assert.That(rawSingleLine.Width, Is.EqualTo(6));
        Assert.That(editor.LineHeight, Is.Zero);
        Assert.That(editor.NaturalLineHeight, Is.EqualTo(5));
        Assert.That(editor.VisualLineHeight, Is.EqualTo(5));
        Assert.That(editor.ContentHeight, Is.EqualTo(5));
        Assert.That(editor.TryLocate(1, out _, out _, out _, out double caretHeight), Is.True);
        Assert.That(caretHeight, Is.EqualTo(5));
        Assert.That(textBox.Lines[0].Width, Is.EqualTo(4.5));
        Assert.That(textBox.Lines[0].Positions, Is.EqualTo(new[] { 0d, 2.5d, 4.5d }));
    }

    [TestCase(18, false)]
    [TestCase(0, false)]
    [TestCase(40, true)]
    public void TextBoxMeasuredBaselineMatchesPreparedGeometry(double lineHeight, bool clipsLine)
    {
        using var preparation = Create();
        using var root = new UiRoot();
        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.AlignItems, FlexAlignItems.Baseline);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        row.LocalStyle.Set(StyleProperties.FontSize, 10d);
        row.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Pixels(lineHeight));
        var label = new Label { Text = "Label" };
        var textBox = new TextBox { Text = string.Empty, Placeholder = "placeholder" };
        if (clipsLine) textBox.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(16));
        row.AddChild(label);
        row.AddChild(textBox);
        root.AddChild(row);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: preparation.Prepare, measureText: preparation.MeasureText);
        var viewport = new LogicalBounds(0, 0, 180, 40);

        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(textBox, out LayoutBox firstBox), Is.True);
        double placeholderTopBeforePreparation = firstBox.ContentBox.Y;
        var baselineContext = new ContentMeasurementContext(PrepareText: preparation.Prepare,
            MeasureText: preparation.MeasureText, PrepareTextBox: preparation.PrepareTextBox,
            NeedsFirstBaseline: true);
        ContentMeasurement placeholderBeforePreparation = textBox.MeasureContent(baselineContext, firstBox.ContentBox.Width);
        double labelBaselineBeforePreparation = Baseline(label);
        double textBoxBaselineBeforePreparation = Baseline(textBox);
        Assert.That(textBoxBaselineBeforePreparation, Is.EqualTo(labelBaselineBeforePreparation).Within(0.001));
        textBox.PrepareGeometry(firstBox.BorderBox, preparation.PrepareTextBox, static () => true);
        ContentMeasurement placeholderAfterPreparation = textBox.MeasureContent(baselineContext, firstBox.ContentBox.Width);
        Assert.That(placeholderAfterPreparation.FirstBaseline!.Value.LineBaseline,
            Is.EqualTo(placeholderBeforePreparation.FirstBaseline!.Value.LineBaseline).Within(0.001));
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(textBox, out LayoutBox preparedPlaceholderBox), Is.True);
        Assert.That(preparedPlaceholderBox.ContentBox.Y, Is.EqualTo(placeholderTopBeforePreparation).Within(0.001));
        Assert.That(Baseline(textBox), Is.EqualTo(Baseline(label)).Within(0.001));
        Assert.That(Baseline(textBox), Is.EqualTo(textBoxBaselineBeforePreparation).Within(0.001));

        textBox.Text = "typed";
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(textBox, out LayoutBox typedBox), Is.True);
        double typedTopBeforePreparation = typedBox.ContentBox.Y;
        textBox.PrepareGeometry(typedBox.BorderBox, preparation.PrepareTextBox, static () => true);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutBounds(textBox, out LayoutBox preparedTypedBox), Is.True);
        Assert.That(preparedTypedBox.ContentBox.Y, Is.EqualTo(typedTopBeforePreparation).Within(0.001));
        Assert.That(Baseline(textBox), Is.EqualTo(Baseline(label)).Within(0.001));

        double Baseline(Control control)
        {
            Assert.That(root.TryGetLayoutBounds(control, out LayoutBox box), Is.True);
            ContentMeasurement measurement = control.MeasureContent(baselineContext, box.ContentBox.Width);
            return box.ContentBox.Y + measurement.FirstBaseline!.Value.Resolve(box.ContentBox.Width, box.ContentBox.Height);
        }
    }

    [Test]
    public void InheritedTypographySpacingChangesRealParagraphAndControlLayout()
    {
        using var preparation = Create();
        using var root = new UiRoot();
        var panel = Block(220);
        panel.LocalStyle.Set(StyleProperties.FontSize, 10d);
        panel.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Multiplier(1.5));
        panel.LocalStyle.Set(StyleProperties.LetterSpacing, 0.25d);

        UiElement wide = Block(100);
        wide.AddChild(new UiText("aa aa aa aa aa aa"));
        UiElement narrow = Block(12);
        narrow.AddChild(new UiText("aa aa aa aa aa aa"));
        UiElement fixedParagraph = Block(100);
        fixedParagraph.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Pixels(7));
        fixedParagraph.LocalStyle.Set(StyleProperties.LetterSpacing, -0.1d);
        fixedParagraph.AddChild(new UiText("fixed spacing"));
        UiElement reset = Block(100);
        reset.LocalStyle.Set(StyleProperties.LineHeight, LineHeight.Normal);
        reset.LocalStyle.Set(StyleProperties.LetterSpacing, null);
        reset.AddChild(new UiText("natural spacing"));
        var caption = new Label { Text = "Caption" };
        caption.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var following = new Button("Following");
        following.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);

        panel.AddChild(wide);
        panel.AddChild(narrow);
        panel.AddChild(fixedParagraph);
        panel.AddChild(reset);
        panel.AddChild(caption);
        panel.AddChild(following);
        root.AddChild(panel);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: preparation.Prepare,
            prepareInline: preparation.PrepareInline,
            measureText: preparation.MeasureText,
            measureInlineIntrinsic: preparation.MeasureInlineIntrinsic);
        var viewport = new LogicalBounds(0, 0, 220, 500);

        coordinator.Update(viewport);

        Assert.That(root.TryGetLayoutFragments(wide, out IReadOnlyList<LogicalBounds> wideLines), Is.True);
        Assert.That(root.TryGetLayoutFragments(narrow, out IReadOnlyList<LogicalBounds> narrowLines), Is.True);
        Assert.That(wideLines, Has.Count.EqualTo(1));
        Assert.That(narrowLines, Has.Count.EqualTo(3));
        Assert.That(wideLines[0].Height, Is.EqualTo(15));
        Assert.That(narrowLines.All(line => line.Height == 15), Is.True);
        Assert.That(root.TryGetLayoutBounds(fixedParagraph, out LayoutBox fixedBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(reset, out LayoutBox resetBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(caption, out LayoutBox captionBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(following, out LayoutBox followingBox), Is.True);
        Assert.That(fixedBox.BorderBox.Height, Is.EqualTo(7));
        Assert.That(resetBox.BorderBox.Height, Is.EqualTo(5));
        Assert.That(captionBox.BorderBox.Height, Is.EqualTo(15));
        Assert.That(followingBox.BorderBox.Y, Is.EqualTo(captionBox.BorderBox.Bottom));

        panel.LocalStyle.Set(StyleProperties.FontSize, 12d);
        coordinator.Update(viewport);

        Assert.That(root.TryGetLayoutFragments(wide, out wideLines), Is.True);
        Assert.That(wideLines[0].Height, Is.EqualTo(18));
        Assert.That(root.TryGetLayoutBounds(fixedParagraph, out fixedBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(reset, out resetBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(caption, out captionBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(following, out followingBox), Is.True);
        Assert.That(fixedBox.BorderBox.Height, Is.EqualTo(7));
        Assert.That(resetBox.BorderBox.Height, Is.EqualTo(5));
        Assert.That(captionBox.BorderBox.Height, Is.EqualTo(18));
        Assert.That(followingBox.BorderBox.Y, Is.EqualTo(captionBox.BorderBox.Bottom));
    }

    [Test]
    public void NegativeLetterSpacingClampsClusterStepsAtZeroForCaretPositions()
    {
        using var preparation = new TextPreparation(new ClusterAwareShaper());

        TextEditorGeometry geometry = preparation.PrepareTextBox("a\u0301b", "fixture", 10, isPassword: false,
            spacing: new TextSpacing(LetterSpacing: -3));
        TextEditorGeometry wrapped = preparation.PrepareEditor("ab", 10, 1.75, wrap: true, fontFamily: "narrow-a",
            spacing: new TextSpacing(LetterSpacing: -1.5));

        Assert.That(geometry.Lines[0].Width, Is.EqualTo(2));
        Assert.That(geometry.Lines[0].Positions, Is.EqualTo(new[] { 0d, 0d, 2d }));
        Assert.That(wrapped.Lines, Has.Count.EqualTo(2));
        Assert.That(wrapped.Lines.Select(line => line.Width), Is.EqualTo(new[] { 1d, 2d }));
    }

    [Test]
    public void InlineTrackingMatchesPreparedAdvancesAndIntrinsicWidthsAcrossOwners()
    {
        using var preparation = new TextPreparation(new ClusterAwareShaper());
        InlineTextRun[] runs = [
            new("a ", 1, FontFamily: "fixture", FontSize: 10, Spacing: new TextSpacing(LetterSpacing: 0.5)),
            new("b", 2, FontFamily: "fixture", FontSize: 10, Spacing: new TextSpacing(LetterSpacing: 0.5))
        ];

        PreparedInlineTextLayout wrapped = preparation.PrepareInline(runs, "fixture", 10, 5.5,
            TextAlignment.Left, WhiteSpaceMode.Normal);
        PreparedInlineTextLayout unwrapped = preparation.PrepareInline(runs, "fixture", 10, 100,
            TextAlignment.Left, WhiteSpaceMode.NoWrap);
        InlineTextIntrinsicWidths intrinsic = preparation.MeasureInlineIntrinsic(runs, "fixture", 10, WhiteSpaceMode.Normal);

        Assert.That(wrapped.Text.Lines.Select(LineText), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(wrapped.Text.Lines.Select(line => line.Glyphs.Sum(glyph => glyph.XAdvance)), Is.EqualTo(new[] { 2d, 2d }));
        Assert.That(unwrapped.Text.Lines[0].Glyphs.Sum(glyph => glyph.XAdvance), Is.EqualTo(6));
        Assert.That(intrinsic, Is.EqualTo(new InlineTextIntrinsicWidths(2, 6)));
    }

    [Test]
    public void AnywhereWrapIncludesTrackingBetweenWordAndSeparator()
    {
        using var preparation = new TextPreparation(new ClusterAwareShaper());
        InlineTextRun[] runs = [new("a b", 1, FontFamily: "fixture", FontSize: 10,
            OverflowWrap: OverflowWrapMode.Anywhere, Spacing: new TextSpacing(LetterSpacing: 1))];

        PreparedInlineTextLayout layout = preparation.PrepareInline(runs, "fixture", 10, 6,
            TextAlignment.Left, WhiteSpaceMode.Normal);
        InlineTextIntrinsicWidths intrinsic = preparation.MeasureInlineIntrinsic(runs, "fixture", 10, WhiteSpaceMode.Normal);

        Assert.That(layout.Text.Lines.Select(LineText), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(intrinsic, Is.EqualTo(new InlineTextIntrinsicWidths(2, 7)));
    }

    [Test]
    public void EditableVisibleRowsUseVisualBandsAndIncludeCoincidentZeroStepRows()
    {
        var geometry = new TextEditorGeometry(10, 0, 2, [
            new TextEditorLineGeometry(0, 1, 1, 3, 2, [0, 1], [0, 2], []),
            new TextEditorLineGeometry(1, 2, 2, 3, 2, [1, 2], [0, 2], [])
        ], naturalLineHeight: 5);

        Assert.That(geometry.GetVisibleRows(0, 5), Is.EqualTo((0, 2)));
        Assert.That(geometry.GetVisibleRows(5, 8), Is.EqualTo((0, 0)));
        Assert.That(geometry.GetVisibleRows(2, 1), Is.EqualTo((0, 0)));
    }

    [Test]
    public void WrappedEditorUsesWhitespaceBreakAndKeepsAbsoluteSourceBoundaries()
    {
        using var preparation = Create();

        var geometry = preparation.PrepareEditor("ab cd", 10, 7, wrap: true);

        Assert.That(geometry.Lines.Select(line => (line.Start, line.End, line.BreakEnd)), Is.EqualTo(new[] { (0, 3, 3), (3, 5, 5) }));
        Assert.That(geometry.Lines[1].Boundaries, Is.EqualTo(new[] { 3, 4, 5 }));
        Assert.That(geometry.Lines[1].Glyphs.Select(glyph => glyph.SourceCluster), Is.EqualTo(new[] { 0, 1 }));
    }

    [Test]
    public void WrappedEditorKeepsGraphemeAfterBreakAndTabOnAbsoluteHitAndSelectionBoundaries()
    {
        using var preparation = new TextPreparation(new ClusterAwareShaper());

        var geometry = preparation.PrepareEditor("ab \ta\u0301", 10, 7, wrap: true);
        TextEditorLineGeometry line = geometry.Lines[1];

        Assert.That((line.Start, line.End), Is.EqualTo((3, 6)));
        Assert.That(line.Boundaries, Is.EqualTo(new[] { 3, 4, 6 }));
        Assert.That(line.Glyphs.Select(glyph => glyph.SourceCluster), Is.EqualTo(new[] { 0, 0, 0, 0, 1, 1 }));
        Assert.That(line.HitTest(4), Is.EqualTo(4));
        Assert.That(line.TryGetSelectionBoundaryRange(4, 6,
            out int firstBoundary, out int endBoundary, out bool includesLineBreak), Is.True);
        Assert.That((firstBoundary, endBoundary, includesLineBreak), Is.EqualTo((1, 2, false)));
    }

    [Test]
    public void WrappedEditorAllowsAnOverwideTokenAndHitTestsItsBoundaries()
    {
        using var preparation = Create();

        var geometry = preparation.PrepareEditor("abc", 10, 1, wrap: true);
        var line = geometry.Lines[0];

        Assert.That(geometry.Lines, Has.Count.EqualTo(3));
        Assert.That(line.Width, Is.EqualTo(2));
        Assert.That(line.Boundaries, Is.EqualTo(new[] { 0, 1 }));
        Assert.That(line.HitTest(-5), Is.EqualTo(0));
        Assert.That(line.HitTest(100), Is.EqualTo(1));
    }

    [Test]
    public void EditorLocateHonoursCrLfAndPreferredLineAtSharedWrapBoundary()
    {
        using var preparation = Create();
        var hard = preparation.PrepareEditor("a\r\nb", 10, 0, false);
        var soft = preparation.PrepareEditor("ab", 10, 1, true);

        Assert.That(hard.TryLocate(2, out int hardLine, out _, out _, out _), Is.True);
        Assert.That(hardLine, Is.EqualTo(0));
        Assert.That(soft.TryLocate(1, out int defaultLine, out _, out _, out _), Is.True);
        Assert.That(defaultLine, Is.EqualTo(1));
        Assert.That(soft.TryLocate(1, out int preferredLine, out _, out _, out _, preferredLine: 0), Is.True);
        Assert.That(preferredLine, Is.EqualTo(0));
    }

    [Test]
    public void EditorSelectionLineRangeIsHalfOpenAtEmptyWrapCrLfAndEofBoundaries()
    {
        using var preparation = Create();
        var wrapped = preparation.PrepareEditor("abc", 10, 1, wrap: true);
        var hardBreaks = preparation.PrepareEditor("ab\r\ncd", 10, 0, wrap: false);

        Assert.That(wrapped.GetLineRange(0, 0), Is.EqualTo((0, 0)));
        Assert.That(wrapped.GetLineRange(0, 1), Is.EqualTo((0, 1)));
        Assert.That(wrapped.GetLineRange(1, 2), Is.EqualTo((1, 2)));
        Assert.That(wrapped.GetLineRange(1, 1), Is.EqualTo((1, 1)));
        Assert.That(wrapped.GetLineRange(3, 3), Is.EqualTo((3, 3)));

        Assert.That(hardBreaks.GetLineRange(0, 2), Is.EqualTo((0, 1)));
        Assert.That(hardBreaks.GetLineRange(2, 4), Is.EqualTo((0, 1)));
        Assert.That(hardBreaks.GetLineRange(4, 6), Is.EqualTo((1, 2)));
        Assert.That(hardBreaks.GetLineRange(0, 6), Is.EqualTo((0, 2)));
        Assert.That(hardBreaks.GetLineRange(6, 6), Is.EqualTo((2, 2)));
    }

    [Test]
    public void EditorSelectionBoundaryRangeSharesTextAndLineBreakCoverage()
    {
        using var preparation = Create();
        var geometry = preparation.PrepareEditor("ab\r\ncd", 10, 0, wrap: false);
        TextEditorLineGeometry firstLine = geometry.Lines[0];

        Assert.That(firstLine.TryGetSelectionBoundaryRange(0, 1,
            out int firstBoundary, out int endBoundary, out bool includesLineBreak), Is.True);
        Assert.That((firstBoundary, endBoundary, includesLineBreak), Is.EqualTo((0, 1, false)));

        Assert.That(firstLine.TryGetSelectionBoundaryRange(2, 4,
            out firstBoundary, out endBoundary, out includesLineBreak), Is.True);
        Assert.That((firstBoundary, endBoundary, includesLineBreak), Is.EqualTo((2, 2, true)));

        Assert.That(firstLine.TryGetSelectionBoundaryRange(0, 4,
            out firstBoundary, out endBoundary, out includesLineBreak), Is.True);
        Assert.That((firstBoundary, endBoundary, includesLineBreak), Is.EqualTo((0, 2, true)));
    }

    [Test]
    public void EditorSelectionExpandsEndpointsInsideCombiningGraphemes()
    {
        using var preparation = Create();
        var geometry = preparation.PrepareEditor("a\u0301b\u0301", 10, 0, wrap: false);
        TextEditorLineGeometry line = geometry.Lines[0];

        Assert.That(line.Boundaries, Is.EqualTo(new[] { 0, 2, 4 }));
        Assert.That(line.TryGetSelectionBoundaryRange(1, 3,
            out int firstBoundary, out int endBoundary, out bool includesLineBreak), Is.True);
        Assert.That((firstBoundary, endBoundary, includesLineBreak), Is.EqualTo((0, 2, false)));
    }

    [Test]
    public void EditorVisibleRowsUseLogicalDistancesToKeepOverhangingRows()
    {
        var lines = Enumerable.Range(0, 5)
            .Select(index => new TextEditorLineGeometry(index, index + 1, index + 1, 3, 2,
                [index, index + 1], [0, 2], []))
            .ToArray();
        var geometry = new TextEditorGeometry(10, 2, 2, lines, naturalLineHeight: 5);

        Assert.That(geometry.GetVisibleRows(5, 8), Is.EqualTo((1, 4)));
    }

    [Test]
    public void EditorVisibleGlyphRangeSkipsOffscreenPartOfLongLine()
    {
        using var preparation = Create();
        TextEditorLineGeometry line = preparation.PrepareEditor(new string('a', 512), 10, 0, wrap: false).Lines[0];

        var range = line.GetVisibleGlyphRange(400, 410, 0);

        Assert.That(line.CanSearchVisibleGlyphRange, Is.True);
        Assert.That((range.FirstGlyph, range.EndGlyph), Is.EqualTo((199, 206)));
        Assert.That(range.StartingPenX, Is.EqualTo(398));
    }

    [Test]
    public void VisibleGlyphRangeKeepsPartialLigaturesAndGroupedEditorGlyphs()
    {
        using var ligaturePreparation = new TextPreparation(new VisibleRangeShaper());
        TextEditorLineGeometry ligature = ligaturePreparation.PrepareTextBox("fi", "fixture", 10, false).Lines[0];

        var partialLigature = ligature.GetVisibleGlyphRange(2.1, 3.9, 0);

        Assert.That(ligature.CanSearchVisibleGlyphRange, Is.True);
        Assert.That(ligature.Glyphs, Has.Count.EqualTo(1));
        Assert.That((partialLigature.FirstGlyph, partialLigature.EndGlyph, partialLigature.StartingPenX),
            Is.EqualTo((0, 1, 0d)));

        using var editorPreparation = Create();
        TextEditorLineGeometry grouped = editorPreparation.PrepareEditor("a\u0301\tb", 10, 0, wrap: false).Lines[0];
        int tabStart = grouped.Glyphs.ToList().FindIndex(glyph => glyph.SourceCluster == 2);
        int tabEnd = grouped.Glyphs.ToList().FindIndex(glyph => glyph.SourceCluster == 3);

        var combiningMark = grouped.GetVisibleGlyphRange(1, 2, 0);
        var partialTab = grouped.GetVisibleGlyphRange(5, 6, 0);

        Assert.That(grouped.CanSearchVisibleGlyphRange, Is.True);
        Assert.That((combiningMark.FirstGlyph, combiningMark.EndGlyph), Is.EqualTo((0, tabStart)));
        Assert.That(tabEnd - tabStart, Is.GreaterThan(1));
        Assert.That((partialTab.FirstGlyph, partialTab.EndGlyph), Is.EqualTo((tabStart, tabEnd)));
    }

    [Test]
    public void TextBoxVisibleGlyphRangeKeepsReorderedShapingOnWholeLinePath()
    {
        using var preparation = new TextPreparation(new VisibleRangeShaper());
        TextEditorLineGeometry line = preparation.PrepareTextBox("abc", "fixture", 10, false).Lines[0];

        var range = line.GetVisibleGlyphRange(1, 2, 0);

        Assert.That(line.CanSearchVisibleGlyphRange, Is.False);
        Assert.That((range.FirstGlyph, range.EndGlyph), Is.EqualTo((0, line.Glyphs.Count)));
        Assert.That(range.StartingPenX, Is.EqualTo(0), "The fallback starts at the first shaped glyph's pen position.");
    }

    [Test]
    public void EditorAppliesBoldRunsAndUsesTheirLargerLineMetrics()
    {
        using var preparation = Create();

        var geometry = preparation.PrepareEditor("ab", 10, 0, false, boldRuns: new[] { (1, 1) });

        Assert.That(geometry.Lines[0].Glyphs.Select(glyph => glyph.XAdvance), Is.EqualTo(new[] { 2d, 3d }));
        Assert.That(geometry.LineHeight, Is.EqualTo(7));
        Assert.That(geometry.Lines[0].Glyphs.Select(glyph => glyph.SourceCluster), Is.EqualTo(new[] { 0, 1 }));
    }

    [Test]
    public void EditorPreparationUsesTheRequestedFamilyForSpacingWrappingAndBoldMetrics()
    {
        var provider = new FamilySensitiveShaper();
        using var preparation = new TextPreparation(provider);

        TextEditorGeometry defaultGeometry = preparation.PrepareEditor("W W", 10, 9, wrap: true);
        TextEditorGeometry proportional = preparation.PrepareEditor("W W", 10, 9, wrap: true,
            fontFamily: "Fixture Sans");
        TextEditorGeometry bold = preparation.PrepareEditor("W W", 10, 9, wrap: true,
            boldRuns: [(0, 1)], fontFamily: "Fixture Sans");
        TextEditorGeometry inheritedInitial = preparation.PrepareEditor("W W", 10, 0, wrap: false,
            fontFamily: null);
        TextEditorGeometry empty = preparation.PrepareEditor(string.Empty, 10, 0, wrap: false,
            fontFamily: "Fixture Sans");

        Assert.That(defaultGeometry.CellWidth, Is.EqualTo(2));
        Assert.That(proportional.CellWidth, Is.EqualTo(1));
        Assert.That(defaultGeometry.Lines, Has.Count.EqualTo(1));
        Assert.That(proportional.Lines, Has.Count.EqualTo(2));
        Assert.That(bold.LineHeight, Is.GreaterThan(proportional.LineHeight));
        Assert.That(inheritedInitial.LineHeight, Is.EqualTo(14));
        Assert.That(empty.LineHeight, Is.EqualTo(proportional.LineHeight));
        Assert.That(provider.RequestedFamilies, Does.Contain("JetBrains Mono"));
        Assert.That(provider.RequestedFamilies, Does.Contain("Fixture Sans"));
        Assert.That(provider.RequestedFamilies, Does.Contain(null));
    }

    [Test]
    public void EditorFrameworkFamilyKeepsMonospaceDefaultAndHonoursExplicitInherit()
    {
        using var preparation = Create();
        using var root = new UiRoot();
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#font-parent", new StyleDeclaration<string?>(StyleProperties.FontFamily,
                StyleValue<string?>.From("Fixture Serif"))),
            new StyleRule("#inherit-editor", new StyleDeclaration<string?>(StyleProperties.FontFamily,
                StyleValue<string?>.Inherit))])]);
        var parent = new UiElement { Tag = "div", Id = "font-parent" };
        var defaultEditor = new TextEditor { Id = "default-editor", Text = "iii WWW" };
        var inheritedEditor = new TextEditor { Id = "inherit-editor", Text = "iii WWW" };
        foreach (TextEditor editor in new[] { defaultEditor, inheritedEditor })
        {
            editor.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            editor.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(100));
            editor.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(30));
        }
        parent.AddChild(defaultEditor);
        parent.AddChild(inheritedEditor);
        root.AddChild(parent);
        using var coordinator = new ControlCoordinator(root, static () => { }, prepareEditor: preparation.PrepareEditor);

        coordinator.Update(new LogicalBounds(0, 0, 240, 120));

        Assert.That(defaultEditor.FontFamily, Is.EqualTo("JetBrains Mono"));
        Assert.That(inheritedEditor.FontFamily, Is.EqualTo("Fixture Serif"));
    }

    [Test]
    public void TextBoxMasksByGraphemeAndRetainsOriginalSourceOffsets()
    {
        using var preparation = Create();
        const string source = "a\u0301b";

        var geometry = preparation.PrepareTextBox(source, "fixture", 10, isPassword: true);

        Assert.That(geometry.Lines[0].Glyphs.Select(glyph => glyph.SourceCluster), Is.EqualTo(new[] { 0, 2 }));
        Assert.That(geometry.Lines[0].Glyphs.Select(glyph => glyph.Index), Is.EqualTo(new[] { (uint)'*', (uint)'*' }));
        Assert.That(geometry.Lines[0].Glyphs, Has.Count.EqualTo(2));
        Assert.That(geometry.Lines[0].Boundaries, Is.EqualTo(new[] { 0, 2, 3 }));
    }

    [Test]
    public void PlainTextWrapsAtWordsAndLeavesAnUnbreakableWordIntact()
    {
        using var preparation = Create();

        var wrapped = preparation.Prepare("aa bb", "fixture", 10, 5);
        var longWord = preparation.Prepare("abc", "fixture", 10, 1);

        Assert.That(wrapped.Lines.Select(line => string.Concat(line.Glyphs.Select(g => (char)g.Index))), Is.EqualTo(new[] { "aa", "bb" }));
        Assert.That(wrapped.Width, Is.EqualTo(5));
        Assert.That(longWord.Lines, Has.Count.EqualTo(1));
        Assert.That(longWord.Width, Is.EqualTo(1));
        Assert.That(longWord.Lines[0].Glyphs.Sum(g => g.XAdvance), Is.EqualTo(6));
    }

    [Test]
    public void PlainMeasurementReportsMinAndMaxContentAndCollapsesSeparators()
    {
        using var preparation = Create();

        var metrics = preparation.MeasureText("a\tbb  c", "fixture", 10, wrap: true);
        var unwrapped = preparation.MeasureText("a\tb", "fixture", 10, wrap: false);

        Assert.That(metrics.MinContentWidth, Is.EqualTo(4));
        Assert.That(metrics.MaxContentWidth, Is.EqualTo(10));
        Assert.That(unwrapped.MaxContentWidth, Is.EqualTo(6));
    }

    [Test]
    public void InlineNormalCollapsesWhitespaceAndWrapsWithoutLosingOwnerFragments()
    {
        using var preparation = Create();
        InlineTextRun[] runs = [new(" aa  bb ", 7, FontSize: 10)];

        var layout = preparation.PrepareInline(runs, "fixture", 10, 5, TextAlignment.Left, WhiteSpaceMode.Normal);

        Assert.That(layout.Text.Lines, Has.Count.EqualTo(2));
        Assert.That(layout.Text.Lines.Select(line => string.Concat(line.Glyphs.Select(g => (char)g.Index))), Is.EqualTo(new[] { "aa", "bb" }));
        Assert.That(layout.Fragments[7], Has.Count.EqualTo(2));
        Assert.That(layout.Text.Lines.Select(line => line.Glyphs.Sum(g => g.XAdvance)), Is.EqualTo(new[] { 4d, 4d }));
    }

    [Test]
    public void PreservedInlineTextRetainsSpacesAndHardBreaks()
    {
        using var preparation = Create();
        InlineTextRun[] runs = [new("a  b\r\n\r\nc", 3, FontSize: 10)];

        var layout = preparation.PrepareInline(runs, "fixture", 10, 20, TextAlignment.Left, WhiteSpaceMode.Pre);

        Assert.That(layout.Text.Lines, Has.Count.EqualTo(3));
        Assert.That(string.Concat(layout.Text.Lines[0].Glyphs.Select(g => (char)g.Index)), Is.EqualTo("a  b"));
        Assert.That(layout.Text.Lines[1].Glyphs, Is.Empty);
        Assert.That(string.Concat(layout.Text.Lines[2].Glyphs.Select(g => (char)g.Index)), Is.EqualTo("c"));
        Assert.That(layout.MaxContentWidth, Is.EqualTo(6));
    }

    [Test]
    public void PreWrapCanBreakLongWordsAndReportsIntrinsicWidths()
    {
        using var preparation = Create();
        InlineTextRun[] runs = [new("abcd", 2, FontSize: 10, OverflowWrap: OverflowWrapMode.Anywhere)];

        var layout = preparation.PrepareInline(runs, "fixture", 10, 3, TextAlignment.Left, WhiteSpaceMode.PreWrap);
        var intrinsic = preparation.MeasureInlineIntrinsic(runs, "fixture", 10, WhiteSpaceMode.PreWrap);

        Assert.That(layout.Text.Lines, Has.Count.EqualTo(4));
        Assert.That(layout.Text.Lines.Select(line => line.Glyphs.Sum(g => g.XAdvance)), Is.EqualTo(new[] { 2d, 2d, 2d, 2d }));
        Assert.That(intrinsic.MinContentWidth, Is.EqualTo(2));
        Assert.That(intrinsic.MaxContentWidth, Is.EqualTo(8));
    }

    [Test]
    public void LabelOverflowWrapAnywhereRetainsIntrinsicAndPreparedLayoutsAcrossStyleChanges()
    {
        using var preparation = Create();
        using var root = new UiRoot();
        var clip = new UiElement();
        clip.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        clip.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(3));
        clip.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        clip.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Clip);
        clip.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Clip);
        var label = new Label { Text = "abcd", FontSize = 10 };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        clip.AddChild(label);
        root.AddChild(clip);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: preparation.Prepare,
            prepareInline: preparation.PrepareInline,
            measureText: preparation.MeasureText,
            measureInlineIntrinsic: preparation.MeasureInlineIntrinsic);
        var viewport = new LogicalBounds(0, 0, 3, 20);
        var measurementContext = new ContentMeasurementContext(
            preparation.Prepare, preparation.MeasureText,
            MeasureInlineIntrinsic: preparation.MeasureInlineIntrinsic,
            PrepareInline: preparation.PrepareInline);

        coordinator.Update(viewport);
        ContentMeasurement normalMeasurement = label.MeasureContent(measurementContext, 3);
        using ControlFrame normalCapture = coordinator.Capture();
        PreparedTextLayout normalLayout = CapturedPreparedLabel(normalCapture, label).Layout;

        Assert.That(normalMeasurement.MinContentWidth, Is.EqualTo(8));
        Assert.That(normalMeasurement.MaxContentWidth, Is.EqualTo(8));
        Assert.That(normalMeasurement.PreparedText!.Lines, Has.Count.EqualTo(1));
        Assert.That(normalMeasurement.PreparedText.Lines[0].Glyphs.Sum(glyph => glyph.XAdvance), Is.EqualTo(8));
        Assert.That(normalLayout.Lines, Has.Count.EqualTo(1));
        Assert.That(normalLayout.Lines[0].Glyphs.Sum(glyph => glyph.XAdvance), Is.EqualTo(8));

        label.LocalStyle.Set(StyleProperties.OverflowWrap, OverflowWrapMode.Anywhere);
        coordinator.Update(viewport);
        ContentMeasurement anywhereMeasurement = label.MeasureContent(measurementContext, 3);
        using ControlFrame anywhereCapture = coordinator.Capture();
        PreparedTextLayout anywhereLayout = CapturedPreparedLabel(anywhereCapture, label).Layout;

        Assert.That(anywhereMeasurement.MinContentWidth, Is.EqualTo(2));
        Assert.That(anywhereMeasurement.MaxContentWidth, Is.EqualTo(8));
        Assert.That(anywhereMeasurement.Height, Is.EqualTo(20));
        Assert.That(anywhereMeasurement.PreparedText!.Lines, Has.Count.EqualTo(4));
        Assert.That(anywhereMeasurement.PreparedText.Lines.Select(line => line.Glyphs.Sum(glyph => glyph.XAdvance)),
            Is.EqualTo(new[] { 2d, 2d, 2d, 2d }));
        Assert.That(anywhereLayout.Lines.Select(LineText), Is.EqualTo(new[] { "a", "b", "c", "d" }));
        Assert.That(anywhereCapture.Controls.Single(control => control.Drawing is PreparedLabelDrawing).Clip,
            Is.EqualTo(new LogicalBounds(0, 0, 3, 20)));

        label.LocalStyle.Clear(StyleProperties.OverflowWrap);
        coordinator.Update(viewport);
        ContentMeasurement restoredMeasurement = label.MeasureContent(measurementContext, 3);
        using ControlFrame restoredCapture = coordinator.Capture();
        PreparedTextLayout restoredLayout = CapturedPreparedLabel(restoredCapture, label).Layout;

        Assert.That(restoredMeasurement.MinContentWidth, Is.EqualTo(8));
        Assert.That(restoredMeasurement.MaxContentWidth, Is.EqualTo(8));
        Assert.That(restoredLayout.Lines, Has.Count.EqualTo(1));
        Assert.That(LineText(restoredLayout.Lines[0]), Is.EqualTo("abcd"));
        Assert.That(normalLayout.Lines, Has.Count.EqualTo(1));
        Assert.That(anywhereLayout.Lines.Select(LineText), Is.EqualTo(new[] { "a", "b", "c", "d" }));

        label.LocalStyle.Set(StyleProperties.OverflowWrap, OverflowWrapMode.Anywhere);
        label.Text = "e\u0301b";
        coordinator.Update(viewport);
        using ControlFrame graphemeCapture = coordinator.Capture();
        PreparedTextLayout graphemeLayout = CapturedPreparedLabel(graphemeCapture, label).Layout;

        Assert.That(graphemeLayout.Lines.Select(LineText), Is.EqualTo(new[] { "e\u0301", "b" }));
        // SourceCluster is relative to each prepared line, not the full input string.
        Assert.That(graphemeLayout.Lines.Select(line => line.Glyphs.Select(glyph => glyph.SourceCluster).ToArray()),
            Is.EqualTo(new[] { new[] { 0, 1 }, new[] { 0 } }));
    }

    [Test]
    public void NaturalStaticColumnHeightTracksWrappedOrdinaryTextAndRestoresAtKnownWidths()
    {
        using var preparation = Create();
        using var root = new UiRoot();
        var parent = new UiElement();
        parent.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        parent.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        parent.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Percentage(100));
        var fields = new UiElement();
        fields.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        fields.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Column);
        fields.LocalStyle.Set(LayoutProperties.Wrap, FlexWrap.NoWrap);
        fields.LocalStyle.Set(LayoutProperties.FlexGrow, 0d);
        fields.LocalStyle.Set(LayoutProperties.FlexShrink, 0d);
        fields.LocalStyle.Set(LayoutProperties.FlexBasis, LayoutLength.Auto);
        var paragraph = new UiElement { Tag = "p" };
        paragraph.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        paragraph.LocalStyle.Set(StyleProperties.WhiteSpace, WhiteSpaceMode.Normal);
        var text = new UiText("aa bb");
        paragraph.AddChild(text);
        fields.AddChild(paragraph);
        parent.AddChild(fields);
        root.AddChild(parent);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: preparation.Prepare,
            prepareInline: preparation.PrepareInline,
            measureText: preparation.MeasureText,
            measureInlineIntrinsic: preparation.MeasureInlineIntrinsic);

        (double GroupHeight, double ParagraphHeight, IReadOnlyList<LogicalBounds> Fragments) Layout(double width)
        {
            coordinator.Update(new LogicalBounds(0, 0, width, 40));
            Assert.That(root.TryGetLayoutBounds(fields, out LayoutBox groupBox), Is.True);
            Assert.That(root.TryGetLayoutBounds(paragraph, out LayoutBox paragraphBox), Is.True);
            Assert.That(root.TryGetLayoutFragments(paragraph, out IReadOnlyList<LogicalBounds> fragments), Is.True);
            return (groupBox.BorderBox.Height, paragraphBox.BorderBox.Height, fragments);
        }

        var fits = Layout(9);
        Assert.That(fits.GroupHeight, Is.EqualTo(5));
        Assert.That(fits.ParagraphHeight, Is.EqualTo(5));
        Assert.That(fits.Fragments, Has.Count.EqualTo(1));

        var wraps = Layout(8);
        Assert.That(wraps.GroupHeight, Is.EqualTo(10));
        Assert.That(wraps.ParagraphHeight, Is.EqualTo(10));
        Assert.That(wraps.Fragments, Has.Count.EqualTo(2));

        var restored = Layout(9);
        Assert.That(restored.GroupHeight, Is.EqualTo(5));
        Assert.That(restored.ParagraphHeight, Is.EqualTo(5));
        Assert.That(restored.Fragments, Has.Count.EqualTo(1));
        Assert.That(text.Text, Is.EqualTo("aa bb"));
    }

    [Test]
    public void ParagraphAndMixedInlineFragmentsKeepOwnersAndRespectTheirClips()
    {
        using var preparation = Create();
        using var root = new UiRoot();
        var row = new UiElement();
        row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
        row.LocalStyle.Set(LayoutProperties.Direction, FlexDirection.Row);
        row.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(16));
        row.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(6));

        UiElement CreateViewport()
        {
            var viewport = new UiElement();
            viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
            viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(8));
            viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(6));
            viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Clip);
            viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Clip);
            return viewport;
        }

        UiElement paragraphViewport = CreateViewport();
        var paragraph = new UiElement { Tag = "p" };
        paragraph.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var paragraphSpan = new UiElement { Tag = "span" };
        paragraphSpan.AddChild(new UiText("aa bb"));
        var lineBreak = new UiElement { Tag = "br" };
        paragraph.AddChild(paragraphSpan);
        paragraph.AddChild(lineBreak);
        paragraph.AddChild(new UiText("cc dd"));
        paragraphViewport.AddChild(paragraph);

        UiElement mixedViewport = CreateViewport();
        var mixed = new UiElement();
        mixed.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        var mixedSpan = new UiElement { Tag = "span" };
        mixedSpan.AddChild(new UiText("aa bb"));
        var mixedBreak = new UiElement { Tag = "br" };
        var block = new UiElement();
        block.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        mixed.AddChild(mixedSpan);
        mixed.AddChild(mixedBreak);
        mixed.AddChild(block);
        mixed.AddChild(new UiText("cc dd"));
        mixedViewport.AddChild(mixed);

        row.AddChild(paragraphViewport);
        row.AddChild(mixedViewport);
        root.AddChild(row);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: preparation.Prepare,
            prepareInline: preparation.PrepareInline,
            measureText: preparation.MeasureText,
            measureInlineIntrinsic: preparation.MeasureInlineIntrinsic);
        var bounds = new LogicalBounds(0, 0, 16, 6);
        coordinator.Update(bounds);

        Assert.That(root.TryGetLayoutFragments(paragraphSpan, paragraph, out IReadOnlyList<LogicalBounds> paragraphRelative), Is.True);
        Assert.That(paragraphRelative.Select(fragment => fragment.Y), Is.EqualTo(new[] { 0d, 5d }));
        Assert.That(root.TryGetLayoutFragments(lineBreak, out IReadOnlyList<LogicalBounds> breakFragments), Is.True);
        Assert.That(breakFragments, Is.Empty);
        Assert.That(root.TryGetLayoutFragments(mixedSpan, mixed, out IReadOnlyList<LogicalBounds> mixedRelative), Is.True);
        Assert.That(mixedRelative.Select(fragment => fragment.Y), Is.EqualTo(new[] { 0d, 5d }));
        Assert.That(root.TryGetLayoutFragments(mixedBreak, out IReadOnlyList<LogicalBounds> mixedBreakFragments), Is.True);
        Assert.That(mixedBreakFragments, Is.Empty);
        Assert.That(root.TryGetLayoutBounds(mixed, out LayoutBox mixedBounds), Is.True);
        Assert.That(mixedBounds.BorderBox.Width, Is.EqualTo(8));

        Assert.That(root.TryGetLayoutFragments(paragraphSpan, out IReadOnlyList<LogicalBounds> paragraphFragments), Is.True);
        coordinator.PointerMoved(paragraphFragments[0].X + 1, paragraphFragments[0].Y + 1);
        coordinator.Update(bounds);
        Assert.That(paragraphSpan.IsHovered, Is.True);
        coordinator.PointerMoved(paragraphFragments[1].X + 1, paragraphFragments[1].Y + 1);
        coordinator.Update(bounds);
        Assert.That(paragraphSpan.IsHovered, Is.False, "The clipped second line must not receive a hit.");

        Assert.That(root.TryGetLayoutFragments(mixedSpan, out IReadOnlyList<LogicalBounds> mixedFragments), Is.True);
        coordinator.PointerMoved(mixedFragments[0].X + 1, mixedFragments[0].Y + 1);
        coordinator.Update(bounds);
        Assert.That(mixedSpan.IsHovered, Is.True);
        coordinator.PointerMoved(mixedFragments[1].X + 1, mixedFragments[1].Y + 1);
        coordinator.Update(bounds);
        Assert.That(mixedSpan.IsHovered, Is.False, "The clipped mixed-flow line must not receive a hit.");
    }

    [Test]
    public void ParagraphAndMixedInlineLayoutsStillRequireTheirTextProvider()
    {
        using var paragraphRoot = new UiRoot();
        var paragraph = new UiElement { Tag = "p" };
        paragraph.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        paragraph.AddChild(new UiText("text"));
        paragraphRoot.AddChild(paragraph);

        new StyleResolver().Update(paragraphRoot);
        NotSupportedException paragraphError = Assert.Catch<NotSupportedException>(() =>
            BlockLayout.Calculate(paragraphRoot, new LogicalBounds(0, 0, 40, 20), null, null))!;
        Assert.That(paragraphError.Message, Does.Contain("Inline paragraph layout requires a text provider."));

        using var mixedRoot = new UiRoot();
        var mixed = new UiElement();
        mixed.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        mixed.AddChild(new UiText("before"));
        var block = new UiElement();
        block.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        mixed.AddChild(block);
        mixed.AddChild(new UiText("after"));
        mixedRoot.AddChild(mixed);

        new StyleResolver().Update(mixedRoot);
        NotSupportedException mixedError = Assert.Catch<NotSupportedException>(() =>
            BlockLayout.Calculate(mixedRoot, new LogicalBounds(0, 0, 40, 20), null, null))!;
        Assert.That(mixedError.Message, Does.Contain("Mixed normal flow requires a text provider."));
    }

    [Test]
    public void Formatting_whitespace_around_a_block_is_ignored_unless_preserved()
    {
        using var preparation = Create();
        using var root = new UiRoot();
        var container = new UiElement();
        container.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        container.LocalStyle.Set(StyleProperties.WhiteSpace, WhiteSpaceMode.Normal);
        container.AddChild(new UiText("\n  "));

        var block = new UiElement();
        block.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        block.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(10));
        container.AddChild(block);
        root.AddChild(container);

        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: preparation.Prepare,
            prepareInline: preparation.PrepareInline,
            measureText: preparation.MeasureText,
            measureInlineIntrinsic: preparation.MeasureInlineIntrinsic);
        var viewport = new LogicalBounds(0, 0, 40, 40);
        coordinator.Update(viewport);

        Assert.That(root.TryGetLayoutBounds(block, out LayoutBox ordinaryBox), Is.True);
        Assert.That(ordinaryBox.BorderBox.Y, Is.EqualTo(0));

        container.LocalStyle.Set(StyleProperties.WhiteSpace, WhiteSpaceMode.Pre);
        coordinator.Update(viewport);

        Assert.That(root.TryGetLayoutBounds(block, out LayoutBox preservedBox), Is.True);
        Assert.That(preservedBox.BorderBox.Y, Is.GreaterThan(ordinaryBox.BorderBox.Y),
            "Preserved whitespace before the block occupies a line and moves the block down.");
    }

    [Test]
    public void PlainLabelEllipsisUsesPreparedFitBoundsAndKeepsFullSourceAcrossResizeAndIconOffset()
    {
        using var preparation = Create();
        using var root = new UiRoot();
        var viewport = new UiElement();
        viewport.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(8));
        viewport.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        viewport.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Clip);
        viewport.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Clip);
        var label = new Label { Id = "caption", Text = "abcd", FontSize = 10 };
        label.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        label.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(20));
        label.LocalStyle.Set(StyleProperties.WhiteSpace, WhiteSpaceMode.NoWrap);
        label.LocalStyle.Set(LayoutProperties.OverflowX, OverflowMode.Hidden);
        label.LocalStyle.Set(LayoutProperties.OverflowY, OverflowMode.Hidden);
        label.LocalStyle.Set(StyleProperties.TextOverflow, TextOverflowMode.Ellipsis);
        viewport.AddChild(label);
        root.AddChild(viewport);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#caption", new StyleDeclaration<TextOverflowMode>(StyleProperties.TextOverflow,
                StyleValue<TextOverflowMode>.From(TextOverflowMode.Ellipsis)))])]);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: preparation.Prepare,
            prepareInline: preparation.PrepareInline,
            measureText: preparation.MeasureText,
            measureInlineIntrinsic: preparation.MeasureInlineIntrinsic);

        PreparedTextLayout Capture(double width)
        {
            viewport.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
            coordinator.Update(new LogicalBounds(0, 0, width, 20));
            using ControlFrame frame = coordinator.Capture();
            var drawing = CapturedPreparedLabel(frame, label);
            if (width == 15)
            {
                Assert.That(drawing.TextOffset, Is.EqualTo(10));
                Assert.That(drawing.IconSlotHeight, Is.EqualTo(4));
                Assert.That(drawing.Layout.Width, Is.EqualTo(5));
            }
            Assert.That(frame.DrawOrder.Single(control => ReferenceEquals(control.Origin, label)).Clip,
                Is.EqualTo(new LogicalBounds(0, 0, width, 20)));
            return drawing.Layout;
        }

        PreparedTextLayout exact = Capture(8);
        Assert.That(exact.Lines.Select(LineText), Is.EqualTo(new[] { "abcd" }));
        Assert.That(exact.Lines[0].Glyphs.Sum(glyph => glyph.XAdvance), Is.EqualTo(8));
        Assert.That(label.Text, Is.EqualTo("abcd"));

        PreparedTextLayout shortened = Capture(7);
        Assert.That(shortened.Lines.Select(LineText), Is.EqualTo(new[] { "ab…" }));
        Assert.That(shortened.Lines[0].Glyphs.Sum(glyph => glyph.XAdvance), Is.EqualTo(6));
        Assert.That(label.Text, Is.EqualTo("abcd"));

        Assert.That(Capture(8).Lines.Select(LineText), Is.EqualTo(new[] { "abcd" }),
            "Growing back to an exact fit restores the prepared full caption.");

        label.Text = "e\u0301bc";
        Assert.That(Capture(7).Lines.Select(LineText), Is.EqualTo(new[] { "e\u0301…" }));
        Assert.That(label.Text, Is.EqualTo("e\u0301bc"));

        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/nWQAAAAASUVORK5CYII=");
        using (var stream = new MemoryStream(png, writable: false))
            label.Icon = RasterImage.LoadPng(stream);
        label.LocalStyle.Set(StyleProperties.IconSlotWidth, 10d);
        label.LocalStyle.Set(StyleProperties.IconSlotHeight, 4d);
        label.Text = "abcd";
        PreparedTextLayout iconCaption = Capture(15);
        Assert.That(iconCaption.Lines.Select(LineText), Is.EqualTo(new[] { "a…" }));
        Assert.That(label.Text, Is.EqualTo("abcd"));

        label.Icon = null;
        label.LocalStyle.Set(StyleProperties.TextOverflow, TextOverflowMode.Clip);
        Assert.That(Capture(7).Lines.Select(LineText), Is.EqualTo(new[] { "abcd" }),
            "A local clip override suppresses the authored ellipsis rule.");
        Assert.That(label.LocalStyle.Clear(StyleProperties.TextOverflow), Is.True);
        Assert.That(Capture(7).Lines.Select(LineText), Is.EqualTo(new[] { "ab…" }),
            "Clearing the local override restores the authored ellipsis rule.");

        label.LocalStyle.Clear(StyleProperties.WhiteSpace);
        label.LocalStyle.Clear(LayoutProperties.OverflowX);
        label.LocalStyle.Clear(LayoutProperties.OverflowY);
        label.Text = "ab cd";
        PreparedTextLayout overflowAlone = Capture(5);
        Assert.That(overflowAlone.Lines.Select(LineText), Is.EqualTo(new[] { "ab", "cd" }));
        Assert.That(overflowAlone.Lines.Select(LineText), Does.Not.Contain("…"));
        Assert.That(label.Text, Is.EqualTo("ab cd"), "text-overflow alone leaves the full model caption intact.");
    }

    [Test]
    public void ForcedInlineBreakSeparatesNonemptyLinesAndRetainsBreakOwner()
    {
        using var preparation = Create();
        InlineTextRun[] runs = [new("a", 1, FontSize: 10), InlineTextRun.Break(9, "fixture", 10, new[] { 9 }), new("b", 2, FontSize: 10)];

        var layout = preparation.PrepareInline(runs, "fixture", 10, 10, TextAlignment.Left, WhiteSpaceMode.Normal);

        Assert.That(layout.Text.Lines, Has.Count.EqualTo(2));
        Assert.That(layout.Text.Lines.Select(line => string.Concat(line.Glyphs.Select(g => (char)g.Index))), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(layout.Fragments.ContainsKey(9), Is.True);
    }

    [Test]
    public void MixedNoWrapAppliesStyledWeightAndAncestorBackgroundCoverage()
    {
        using var preparation = Create();
        InlineTextRun[] runs = [new("a", 5, FontFamily: "bold", FontSize: 10, Ancestors: new[] { 4 }, Weight: FontWeight.Bold)];

        var layout = preparation.PrepareInline(runs, "fixture", 10, 10, TextAlignment.Right, WhiteSpaceMode.NoWrap);

        Assert.That(layout.Text.Lines[0].Glyphs[0].XAdvance, Is.EqualTo(3));
        Assert.That(layout.Text.Lines[0].Glyphs[0].XOffset, Is.EqualTo(7));
        Assert.That(layout.Fragments[5][0].X, Is.EqualTo(7));
        Assert.That(layout.Backgrounds[4][0].Width, Is.EqualTo(3));
    }

    [Test]
    public void HomogeneousRunsShareLineButRetainPerOwnerFragmentsAndSourceClusters()
    {
        using var preparation = Create();
        InlineTextRun[] runs = [new("ab", 10, FontSize: 10), new("cd", 11, FontSize: 10)];

        var layout = preparation.PrepareInline(runs, "fixture", 10, 20, TextAlignment.Left, WhiteSpaceMode.NoWrap);

        Assert.That(string.Concat(layout.Text.Lines[0].Glyphs.Select(g => (char)g.Index)), Is.EqualTo("abcd"));
        Assert.That(layout.Text.Lines[0].Glyphs.Select(g => (g.SourceCluster, g.OwnerSlot)),
            Is.EqualTo(new[] { (0, 10), (1, 10), (2, 11), (3, 11) }));
        Assert.That(layout.Fragments[10], Is.EqualTo(new[] { new LogicalBounds(0, 0, 4, 5) }));
        Assert.That(layout.Fragments[11], Is.EqualTo(new[] { new LogicalBounds(4, 0, 4, 5) }));
    }

    [Test]
    public void CollapsedWhitespaceKeepsTheOwnerOfItsFirstSeparator()
    {
        using var preparation = Create();
        InlineTextRun[] runs = [new("a ", 1, FontSize: 10), new("  b", 2, FontSize: 10)];

        var layout = preparation.PrepareInline(runs, "fixture", 10, 20, TextAlignment.Left, WhiteSpaceMode.Normal);

        Assert.That(string.Concat(layout.Text.Lines[0].Glyphs.Select(g => (char)g.Index)), Is.EqualTo("a b"));
        Assert.That(layout.Text.Lines[0].Glyphs.Select(g => g.OwnerSlot), Is.EqualTo(new[] { 1, 1, 2 }));
        Assert.That(layout.Fragments[1][0].Width, Is.EqualTo(3));
        Assert.That(layout.Fragments[2][0].X, Is.EqualTo(3));
    }

    [Test]
    public void RightAlignmentOffsetsEachWrappedLineAndItsOwnerFragmentsTogether()
    {
        using var preparation = Create();
        InlineTextRun[] runs = [new("aa bb", 4, FontSize: 10)];

        var layout = preparation.PrepareInline(runs, "fixture", 10, 7, TextAlignment.Right, WhiteSpaceMode.Normal);

        Assert.That(layout.Text.Lines.Select(line => line.Glyphs[0].XOffset), Is.EqualTo(new[] { 3d, 3d }));
        Assert.That(layout.Fragments[4].Select(fragment => fragment.X), Is.EqualTo(new[] { 3d, 3d }));
        Assert.That(layout.Fragments[4].Select(fragment => fragment.Width), Is.EqualTo(new[] { 4d, 4d }));
    }

    [Test]
    public void PreservedInlineTabUsesTheNextEightSpaceStopAndKeepsOwnerFragments()
    {
        using var preparation = Create();
        InlineTextRun[] runs = [new("a\tb", 8, FontSize: 10)];

        var layout = preparation.PrepareInline(runs, "fixture", 10, 20, TextAlignment.Left, WhiteSpaceMode.Pre);

        Assert.That(layout.Text.Lines[0].Glyphs.Select(g => g.Index), Is.EqualTo(new uint[] { 'a', 0, 'b' }));
        Assert.That(layout.Text.Lines[0].Glyphs[1].HasGlyph, Is.False);
        Assert.That(layout.Text.Lines[0].Glyphs[1].XAdvance, Is.EqualTo(6));
        Assert.That(layout.Text.Lines[0].Glyphs.Sum(g => g.XAdvance), Is.EqualTo(10));
        Assert.That(layout.Fragments[8], Is.EqualTo(new[] { new LogicalBounds(0, 0, 10, 5) }));
    }

    [Test]
    public void ConsecutiveForcedBreaksPreserveEmptyLinesAndBothBreakOwners()
    {
        using var preparation = Create();
        InlineTextRun[] runs = [InlineTextRun.Break(1, "fixture", 10, new[] { 7 }), InlineTextRun.Break(2, "fixture", 10, new[] { 7 })];

        var layout = preparation.PrepareInline(runs, "fixture", 10, 20, TextAlignment.Left, WhiteSpaceMode.Normal);

        Assert.That(layout.Text.Lines, Has.Count.EqualTo(2));
        Assert.That(layout.Text.Lines.All(line => line.Glyphs.Count == 0), Is.True);
        Assert.That(layout.Fragments.ContainsKey(1), Is.True);
        Assert.That(layout.Fragments.ContainsKey(2), Is.True);
        Assert.That(layout.Backgrounds.ContainsKey(7), Is.False);
    }

    [Test]
    public void InlineRejectsOwnerBoundaryInsideGrapheme()
    {
        using var preparation = Create();
        InlineTextRun[] runs = [new("a", 1), new("\u0301", 2)];

        Assert.That(() => preparation.PrepareInline(runs, "fixture", 10, 10, TextAlignment.Left, WhiteSpaceMode.NoWrap),
            Throws.TypeOf<NotSupportedException>());
    }

    [Test]
    public void PreparationRejectsInvalidArgumentsAndUnsupportedControls()
    {
        using var preparation = Create();

        Assert.That(() => preparation.Prepare("a", null, double.NaN, 1), Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(() => preparation.PrepareEditor("a", 10, double.NaN, true), Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(() => preparation.MeasureText("a\u0001", null, 10, false), Throws.TypeOf<NotSupportedException>());
        Assert.That(() => preparation.PrepareInline([new("a\u2028b", 1)], null, 10, 10, TextAlignment.Left, WhiteSpaceMode.Normal),
            Throws.TypeOf<NotSupportedException>());
    }

    [Test]
    public void DisposingPreparationDisposesProviderAndPreventsFurtherUse()
    {
        var provider = new SyntheticShaper();
        var preparation = new TextPreparation(provider);
        preparation.Dispose();

        Assert.That(provider.IsDisposed, Is.True);
        Assert.That(() => preparation.Prepare("a", null, 10, 10), Throws.TypeOf<ObjectDisposedException>());
        Assert.That(() => preparation.Dispose(), Throws.Nothing);
    }

    [Test]
    public void Prepared_plain_text_and_empty_paragraph_interior_share_hover_state()
    {
        using var preparation = Create();
        using var root = new UiRoot();
        RgbaColor idleBackground = new(0, 128, 0, 255);
        RgbaColor hoverBackground = new(0, 0, 255, 255);
        root.SetStyleSheets([new StyleSheet([
            new StyleRule("#hover-paragraph", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(idleBackground))),
            new StyleRule("#hover-paragraph:hover", new StyleDeclaration<RgbaColor?>(StyleProperties.BackgroundColor,
                StyleValue<RgbaColor?>.From(hoverBackground)))])]);
        var paragraph = new UiElement { Tag = "p", Id = "hover-paragraph" };
        paragraph.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        paragraph.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(180));
        paragraph.LocalStyle.Set(LayoutProperties.Height, LayoutLength.Pixels(80));
        paragraph.AddChild(new UiText("prepared"));
        root.AddChild(paragraph);
        using var coordinator = new ControlCoordinator(root, static () => { },
            prepareText: preparation.Prepare,
            prepareInline: preparation.PrepareInline,
            measureText: preparation.MeasureText,
            measureInlineIntrinsic: preparation.MeasureInlineIntrinsic);
        var viewport = new LogicalBounds(0, 0, 240, 120);
        coordinator.Update(viewport);
        Assert.That(root.TryGetLayoutFragments(paragraph, out IReadOnlyList<LogicalBounds> textFragments), Is.True);
        Assert.That(textFragments, Is.Not.Empty);
        Assert.That(root.TryGetLayoutBounds(paragraph, out LayoutBox paragraphLayout), Is.True);
        Assert.That(textFragments.All(fragment => fragment.Height < paragraphLayout.BorderBox.Height), Is.True);
        LogicalBounds text = textFragments[0];
        double textX = text.X + text.Width / 2;
        double textY = text.Y + text.Height / 2;
        coordinator.PointerMoved(textX, textY);
        coordinator.Update(viewport);
        Assert.That(paragraph.IsHovered, Is.True);
        Assert.That(paragraph.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> overText), Is.True);
        Assert.That(overText.Value, Is.EqualTo(hoverBackground));

        LogicalBounds paragraphBounds = paragraphLayout.BorderBox;
        double emptyX = paragraphBounds.Right - 8;
        double emptyY = paragraphBounds.Bottom - 8;
        Assert.That(paragraphBounds.Contains(emptyX, emptyY), Is.True);
        Assert.That(textFragments.Any(fragment => fragment.Contains(emptyX, emptyY)), Is.False);
        coordinator.PointerMoved(emptyX, emptyY);
        coordinator.Update(viewport);
        Assert.That(paragraph.IsHovered, Is.True);
        Assert.That(paragraph.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> overEmptyInterior), Is.True);
        Assert.That(overEmptyInterior.Value, Is.EqualTo(hoverBackground));

        coordinator.PointerLeft();
        coordinator.Update(viewport);
        Assert.That(paragraph.IsHovered, Is.False);
        Assert.That(paragraph.TryGetEffectiveStyle(StyleProperties.BackgroundColor, out EffectiveStyle<RgbaColor?> afterLeave), Is.True);
        Assert.That(afterLeave.Value, Is.EqualTo(idleBackground));
    }

    private static TextPreparation Create() => new(new SyntheticShaper());

    internal static TextPreparation CreateSyntheticShaperPreparation() => new(new SyntheticShaper());

    private static UiElement Block(double width)
    {
        var element = new UiElement { Tag = "div" };
        element.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Block);
        element.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(width));
        return element;
    }

    private sealed class ClusterAwareShaper : ITextShapingProvider
    {
        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = default) => Make(text, fontFamily);
        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) => Make(text);
        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = default) => Make(text, fontFamily);
        public int ResolveFaceId(string? fontFamily, FontWeight weight = default) => 1;
        public void Dispose() { }

        private static ShapedText Make(string text, string? fontFamily = null)
        {
            int[] clusterStarts = System.Globalization.StringInfo.ParseCombiningCharacters(text);
            var glyphs = new ShapedGlyph[text.Length];
            for (int index = 0; index < text.Length; index++)
            {
                int clusterIndex = Array.BinarySearch(clusterStarts, index);
                if (clusterIndex < 0) clusterIndex = ~clusterIndex - 1;
                int cluster = clusterStarts.Length == 0 ? 0 : clusterStarts[clusterIndex];
                bool combining = char.GetUnicodeCategory(text[index]) is
                    System.Globalization.UnicodeCategory.NonSpacingMark or
                    System.Globalization.UnicodeCategory.SpacingCombiningMark or
                    System.Globalization.UnicodeCategory.EnclosingMark;
                float advance = char.IsWhiteSpace(text[index]) ? 1 : combining ? 0 : text[index] == 'a' && fontFamily == "narrow-a" ? 1 : 2;
                glyphs[index] = new ShapedGlyph(text[index], advance, 0, 0, 0, cluster, 1);
            }
            return new ShapedText(3, -1, 1, glyphs);
        }
    }

    private static PreparedLabelDrawing CapturedPreparedLabel(ControlFrame frame, Label label)
    {
        CapturedControl captured = frame.DrawOrder.Single(control => ReferenceEquals(control.Origin, label));
        Assert.That(captured.Drawing, Is.TypeOf<PreparedLabelDrawing>());
        return (PreparedLabelDrawing)captured.Drawing!;
    }

    private static string LineText(PreparedTextLine line) => string.Concat(line.Glyphs.Select(glyph => (char)glyph.Index));

    internal sealed class SyntheticShaper : ITextShapingProvider
    {
        public bool IsDisposed { get; private set; }

        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = default) => Make(text, weight);
        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) => Make(text, faceId == 2 ? FontWeight.Bold : FontWeight.Normal);
        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = default) => Make(text, weight);
        public int ResolveFaceId(string? fontFamily, FontWeight weight = default) => weight == FontWeight.Bold || fontFamily == "bold" ? 2 : 1;
        public void Dispose() => IsDisposed = true;

        private static ShapedText Make(string text, FontWeight weight)
        {
            // Test font: spaces advance 1, ordinary Latin code units 2 and bold code units 3.
            float advance = weight == FontWeight.Bold ? 3 : 2;
            var glyphs = new ShapedGlyph[text.Length];
            for (int i = 0; i < text.Length; i++)
                glyphs[i] = new ShapedGlyph(text[i], text[i] == ' ' ? 1 : advance, 0, 0, 0, i, weight == FontWeight.Bold ? 2 : 1);
            float ascender = weight == FontWeight.Bold ? 4 : 3;
            const float descender = -1;
            float lineGap = weight == FontWeight.Bold ? 2 : 1;
            return new ShapedText(ascender, descender, lineGap, glyphs);
        }
    }

    private sealed class FamilySensitiveShaper : ITextShapingProvider
    {
        internal List<string?> RequestedFamilies { get; } = [];
        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = default) => Make(text, fontFamily, weight);
        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = default)
            => Make(text, fontFamily, weight);
        public int ResolveFaceId(string? fontFamily, FontWeight weight = default) => 1;
        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) => Make(text, "Fixture Sans", FontWeight.Normal);
        public void Dispose() { }

        private ShapedText Make(string text, string? family, FontWeight weight)
        {
            RequestedFamilies.Add(family);
            bool fixtureSans = family == "Fixture Sans";
            float advance = fixtureSans ? 2 : 3;
            if (weight == FontWeight.Bold) advance += 1;
            var glyphs = new ShapedGlyph[text.Length];
            for (int index = 0; index < text.Length; index++)
            {
                float glyphAdvance = text[index] switch
                {
                    ' ' => fixtureSans ? 1 : 2,
                    'W' when fixtureSans => 5,
                    _ => advance
                };
                glyphs[index] = new ShapedGlyph(text[index], glyphAdvance, 0, 0, 0, index, 1);
            }
            float ascender = family is null ? 8 : weight == FontWeight.Bold ? 6 : fixtureSans ? 4 : 7;
            float descender = family is null ? -4 : -1;
            float lineGap = family is null ? 2 : 1;
            return new ShapedText(ascender, descender, lineGap, glyphs);
        }
    }

    private sealed class VisibleRangeShaper : ITextShapingProvider
    {
        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = default)
        {
            if (text == "fi") return new ShapedText(3, -1, 1, [new ShapedGlyph(99, 4, 0, 0, 0, 0)]);
            if (text == "abc") return new ShapedText(3, -1, 1,
                [new ShapedGlyph('a', 2, 0, 0, 0, 2), new ShapedGlyph('b', 2, 0, 0, 0, 1), new ShapedGlyph('c', 2, 0, 0, 0, 0)]);
            return Make(text);
        }

        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono",
            FontWeight weight = default) => Make(text);

        public int ResolveFaceId(string? fontFamily, FontWeight weight = default) => 1;

        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) => Make(text);

        public void Dispose() { }

        private static ShapedText Make(string text)
        {
            ShapedGlyph[] glyphs = new ShapedGlyph[text.Length];
            for (int index = 0; index < text.Length; index++)
                glyphs[index] = new ShapedGlyph(text[index], text[index] == ' ' ? 1 : 2, 0, 0, 0, index);
            return new ShapedText(3, -1, 1, glyphs);
        }
    }
}
