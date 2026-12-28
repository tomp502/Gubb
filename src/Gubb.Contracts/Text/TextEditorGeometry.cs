using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Drawing;

internal delegate TextEditorGeometry TextEditorGeometryPreparer(string text, double fontSize, double availableWidth, bool wrap,
    FontWeight weight = default, IReadOnlyList<(int Start, int Length)>? boldRuns = null,
    string? fontFamily = "JetBrains Mono", TextSpacing spacing = default);
internal delegate TextEditorGeometry TextBoxGeometryPreparer(string text, string? fontFamily, double fontSize, bool isPassword,
    FontWeight weight = default, TextSpacing spacing = default);
internal sealed class TextEditorGeometry
{
    internal static TextEditorGeometry Empty { get; } = new(14, 18, 8, []);
    internal TextEditorGeometry(double fontSize, double lineHeight, double cellWidth, IReadOnlyList<TextEditorLineGeometry> lines,
        double naturalLineHeight = 0)
    {
        FontSize = fontSize;
        LineHeight = lineHeight;
        NaturalLineHeight = naturalLineHeight == 0 ? lineHeight : naturalLineHeight;
        Lines = Array.AsReadOnly(lines.ToArray());
        ContentWidth = Lines.Count == 0 ? 0 : Lines.Max(line => line.Width);
        ContentHeight = Lines.Count == 0 ? 0 : (Lines.Count - 1) * lineHeight + VisualLineHeight;
        CellWidth = cellWidth;
    }
    internal double FontSize { get; }
    internal double LineHeight { get; }
    internal double NaturalLineHeight { get; }
    internal double VisualLineHeight => Math.Max(LineHeight, NaturalLineHeight);
    internal double ContentWidth { get; }
    internal double ContentHeight { get; }
    internal double CellWidth { get; }
    internal IReadOnlyList<TextEditorLineGeometry> Lines { get; }
    internal (int First, int End) GetVisibleRows(double top, double bottom)
    {
        if (!double.IsFinite(top) || !double.IsFinite(bottom) || bottom <= top || Lines.Count == 0)
            return (0, 0);
        if (LineHeight == 0)
            return top < VisualLineHeight && bottom > 0 ? (0, Lines.Count) : (0, 0);

        double firstValue = Math.Floor((top - VisualLineHeight) / LineHeight) + 1;
        double endValue = Math.Ceiling(bottom / LineHeight);
        int first = firstValue <= 0 ? 0 : firstValue >= Lines.Count ? Lines.Count : (int)firstValue;
        int end = endValue <= 0 ? 0 : endValue >= Lines.Count ? Lines.Count : (int)endValue;
        return first < end ? (first, end) : (0, 0);
    }

    internal (int First, int End) GetLineRange(int start, int end)
    {
        int low = 0, high = Lines.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (Lines[middle].BreakEnd <= start) low = middle + 1;
            else high = middle;
        }
        int first = low;

        low = 0;
        high = Lines.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (Lines[middle].Start < end) low = middle + 1;
            else high = middle;
        }
        return (first, low);
    }

    internal bool TryLocate(int position, out int lineIndex, out double x, out double y, out double lineHeight, int preferredLine = -1)
    {
        int match = -1;
        int afterLastStartedLine = 0, startHigh = Lines.Count;
        while (afterLastStartedLine < startHigh)
        {
            int middle = afterLastStartedLine + (startHigh - afterLastStartedLine) / 2;
            if (Lines[middle].Start <= position) afterLastStartedLine = middle + 1;
            else startHigh = middle;
        }
        int lastStartedLine = afterLastStartedLine - 1;
        if (lastStartedLine >= 0 && position <= Lines[lastStartedLine].BreakEnd)
        {
            if (preferredLine >= 0 && preferredLine < afterLastStartedLine)
            {
                TextEditorLineGeometry preferred = Lines[preferredLine];
                if (position <= preferred.BreakEnd &&
                    (position <= preferred.End || preferred.BreakEnd == preferred.End))
                    match = preferredLine;
            }
            if (match < 0) match = lastStartedLine;
        }
        if (match < 0 && Lines.Count != 0 && position >= Lines[^1].End) match = Lines.Count - 1;
        if (match < 0) { lineIndex = 0; x = y = 0; lineHeight = LineHeight; return false; }
        lineIndex = match; x = Lines[match].XAt(position); y = match * LineHeight; lineHeight = VisualLineHeight; return true;
    }
    internal int HitTest(int lineIndex, double x) => Lines.Count == 0 ? 0 : Lines[Math.Clamp(lineIndex, 0, Lines.Count - 1)].HitTest(x);
}

internal sealed class TextEditorLineGeometry
{
    private readonly PreparedGlyph[] _glyphs;

    internal TextEditorLineGeometry(int start, int end, int breakEnd, double baseline, double width,
        IReadOnlyList<int> boundaries, IReadOnlyList<double> positions, IReadOnlyList<PreparedGlyph> glyphs,
        int logicalLineIndex = 0, bool canSearchVisibleGlyphRange = false)
    {
        Start = start; End = end; BreakEnd = breakEnd; Baseline = baseline; Width = width;
        LogicalLineIndex = logicalLineIndex;
        Boundaries = Array.AsReadOnly(boundaries.ToArray()); Positions = Array.AsReadOnly(positions.ToArray());
        _glyphs = glyphs.ToArray();
        Glyphs = Array.AsReadOnly(_glyphs);
        CanSearchVisibleGlyphRange = canSearchVisibleGlyphRange;
    }
    internal int Start { get; }
    internal int End { get; }
    internal int BreakEnd { get; }
    internal int LogicalLineIndex { get; }
    internal double Baseline { get; }
    internal double Width { get; }
    internal IReadOnlyList<int> Boundaries { get; }
    internal IReadOnlyList<double> Positions { get; }
    internal IReadOnlyList<PreparedGlyph> Glyphs { get; }
    internal bool CanSearchVisibleGlyphRange { get; }
    internal ReadOnlySpan<PreparedGlyph> GetGlyphSpan(int start, int length) => _glyphs.AsSpan(start, length);

    internal bool TryGetSelectionBoundaryRange(int selectionStart, int selectionEnd,
        out int firstBoundary, out int endBoundary, out bool includesLineBreak)
    {
        firstBoundary = 0;
        endBoundary = 0;
        includesLineBreak = selectionStart < selectionEnd && BreakEnd > End &&
            selectionStart < BreakEnd && selectionEnd > End;
        if (selectionStart >= selectionEnd || Boundaries.Count < 2) return includesLineBreak;

        int startAtOrAfter = LowerBound(selectionStart);
        firstBoundary = startAtOrAfter < Boundaries.Count && Boundaries[startAtOrAfter] == selectionStart
            ? startAtOrAfter
            : Math.Max(0, startAtOrAfter - 1);
        endBoundary = Math.Min(LowerBound(selectionEnd), Boundaries.Count - 1);

        bool includesText = firstBoundary < endBoundary &&
            Boundaries[firstBoundary] < selectionEnd && Boundaries[endBoundary] > selectionStart;
        return includesText || includesLineBreak;
    }

    internal (double Left, double Right) GetSelectionRun(ref int firstBoundary, int endBoundary, double scale)
    {
        int runStart = firstBoundary;
        int runEnd = CanSearchVisibleGlyphRange ? endBoundary : runStart + 1;
        firstBoundary = runEnd;

        double left = Positions[runStart];
        double right = Math.Max(Positions[runEnd], Positions[runEnd - 1] + 1 / scale);
        return (left, right);
    }

    private int LowerBound(int position)
    {
        int low = 0;
        int high = Boundaries.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (Boundaries[middle] < position) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    internal void GetSelectionInkCuts(int firstGlyphIndex, int selectionStart, int selectionEnd,
        out int nextGlyphIndex, out double? leftCut, out double? rightCut)
    {
        int sourceCluster = Glyphs[firstGlyphIndex].SourceCluster;
        nextGlyphIndex = firstGlyphIndex + 1;
        while (nextGlyphIndex < Glyphs.Count && Glyphs[nextGlyphIndex].SourceCluster == sourceCluster)
            nextGlyphIndex++;

        int groupStart = Start + sourceCluster;
        int groupEnd = nextGlyphIndex < Glyphs.Count
            ? Start + Glyphs[nextGlyphIndex].SourceCluster
            : End;
        bool hasSelection = selectionStart < selectionEnd;

        leftCut = hasSelection && groupStart < selectionStart && selectionStart < groupEnd
            ? XAt(selectionStart)
            : null;
        rightCut = hasSelection && groupStart < selectionEnd && selectionEnd < groupEnd
            ? XAt(selectionEnd)
            : null;
    }

    internal void GetEditorGlyphInk(int sourceCluster, int selectionStart, int selectionEnd,
        RgbaColor foreground, RgbColor? selectedForeground, TextEditorHighlightingSnapshot? highlighting,
        out bool selected, out RgbaColor ordinaryInk, out RgbaColor selectedInk)
    {
        int sourceIndex = Start + sourceCluster;
        selected = sourceIndex >= selectionStart && sourceIndex < selectionEnd;
        ordinaryInk = highlighting?.GetForeground(sourceIndex, foreground) ?? foreground;
        selectedInk = selectedForeground is { } explicitSelection
            ? new RgbaColor(explicitSelection.R, explicitSelection.G, explicitSelection.B, byte.MaxValue)
            :
            (highlighting?.UseEditorForegroundForSelectedSpans == true ? foreground : ordinaryInk);
    }

    internal double XAt(int position)
    {
        int low = 0, high = Boundaries.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (Boundaries[middle] <= position) low = middle + 1;
            else high = middle;
        }
        int best = Math.Max(0, low - 1);
        return Positions[best];
    }
    internal int HitTest(double x)
    {
        int best = 0;
        for (int i = 1; i < Positions.Count; i++)
            if (Math.Abs(Positions[i] - x) < Math.Abs(Positions[best] - x)) best = i;
        return Boundaries[best];
    }

    internal (int FirstGlyph, int EndGlyph, double StartingPenX) GetVisibleGlyphRange(
        double visibleLeft, double visibleRight, double overhang)
    {
        int glyphCount = Glyphs.Count;
        double firstPosition = Positions.Count == 0 ? 0 : Positions[0];
        if (glyphCount == 0) return (0, 0, firstPosition);
        if (!CanSearchVisibleGlyphRange || Boundaries.Count < 2 || Positions.Count != Boundaries.Count)
            return (0, glyphCount, 0);

        double firstVisibleX = Math.Min(visibleLeft, visibleRight) - overhang;
        double lastVisibleX = Math.Max(visibleLeft, visibleRight) + overhang;
        if (firstVisibleX <= Positions[0] && lastVisibleX >= Positions[^1])
            return (0, glyphCount, firstPosition);
        if (lastVisibleX < Positions[0] || firstVisibleX > Positions[^1])
            return (0, 0, firstPosition);

        int lastBoundary = Boundaries.Count - 1;
        int firstBoundary = Math.Clamp(LowerBound(Positions, firstVisibleX) - 1, 0, lastBoundary);
        int endBoundary = Math.Clamp(UpperBound(Positions, lastVisibleX), firstBoundary, lastBoundary);
        if (endBoundary == firstBoundary && firstBoundary < lastBoundary)
            endBoundary++;

        int firstSource = Boundaries[firstBoundary] - Start;
        int endSource = Boundaries[endBoundary] - Start;
        int firstGlyph = LowerBoundGlyphSource(firstSource);
        if (firstGlyph > 0 &&
            (firstGlyph == glyphCount || Glyphs[firstGlyph].SourceCluster > firstSource))
        {
            int previousCluster = Glyphs[firstGlyph - 1].SourceCluster;
            while (firstGlyph > 0 && Glyphs[firstGlyph - 1].SourceCluster == previousCluster)
                firstGlyph--;
        }

        int endGlyph = LowerBoundGlyphSource(endSource);
        if (firstGlyph >= endGlyph)
            return (0, 0, firstPosition);

        double startingPenX = XAt(Start + Glyphs[firstGlyph].SourceCluster);
        return (firstGlyph, endGlyph, startingPenX);
    }

    private int LowerBoundGlyphSource(int source)
    {
        int low = 0;
        int high = Glyphs.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (Glyphs[middle].SourceCluster < source) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private static int LowerBound(IReadOnlyList<double> values, double target)
    {
        int low = 0;
        int high = values.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (values[middle] < target) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private static int UpperBound(IReadOnlyList<double> values, double target)
    {
        int low = 0;
        int high = values.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (values[middle] <= target) low = middle + 1;
            else high = middle;
        }
        return low;
    }
}
