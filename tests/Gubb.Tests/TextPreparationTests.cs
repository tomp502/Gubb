using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.TextLayout;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class TextPreparationTests
{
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
    public void WrappedEditorUsesWhitespaceBreakAndKeepsAbsoluteSourceBoundaries()
    {
        using var preparation = Create();

        var geometry = preparation.PrepareEditor("ab cd", 10, 7, wrap: true);

        Assert.That(geometry.Lines.Select(line => (line.Start, line.End, line.BreakEnd)), Is.EqualTo(new[] { (0, 3, 3), (3, 5, 5) }));
        Assert.That(geometry.Lines[1].Boundaries, Is.EqualTo(new[] { 3, 4, 5 }));
        Assert.That(geometry.Lines[1].Glyphs.Select(glyph => glyph.SourceCluster), Is.EqualTo(new[] { 0, 1 }));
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
    public void EditorAppliesBoldRunsAndUsesTheirLargerLineMetrics()
    {
        using var preparation = Create();

        var geometry = preparation.PrepareEditor("ab", 10, 0, false, boldRuns: new[] { (1, 1) });

        Assert.That(geometry.Lines[0].Glyphs.Select(glyph => glyph.XAdvance), Is.EqualTo(new[] { 2d, 3d }));
        Assert.That(geometry.LineHeight, Is.EqualTo(7));
        Assert.That(geometry.Lines[0].Glyphs.Select(glyph => glyph.SourceCluster), Is.EqualTo(new[] { 0, 1 }));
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

    private static TextPreparation Create() => new(new SyntheticShaper());

    private sealed class SyntheticShaper : ITextShapingProvider
    {
        public bool IsDisposed { get; private set; }

        public ShapedText Shape(string text, int size26Dot6, string? fontFamily = null, FontWeight weight = FontWeight.Normal) => Make(text, weight);
        public ShapedText ShapeResolved(string text, int size26Dot6, int faceId) => Make(text, faceId == 2 ? FontWeight.Bold : FontWeight.Normal);
        public ShapedText ShapeLeftToRight(string text, int size26Dot6, string? fontFamily = "JetBrains Mono", FontWeight weight = FontWeight.Normal) => Make(text, weight);
        public int ResolveFaceId(string? fontFamily, FontWeight weight = FontWeight.Normal) => weight == FontWeight.Bold || fontFamily == "bold" ? 2 : 1;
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
}
