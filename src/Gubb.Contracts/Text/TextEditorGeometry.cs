using Gubb.Styling;

namespace Gubb.Drawing;

internal delegate TextEditorGeometry TextEditorGeometryPreparer(string text, double fontSize, double availableWidth, bool wrap,
    FontWeight weight = FontWeight.Normal, IReadOnlyList<(int Start, int Length)>? boldRuns = null,
    string? fontFamily = "JetBrains Mono");
internal delegate TextEditorGeometry TextBoxGeometryPreparer(string text, string? fontFamily, double fontSize, bool isPassword, FontWeight weight = FontWeight.Normal);
internal sealed class TextEditorGeometry
{
    internal static TextEditorGeometry Empty { get; } = new(14, 18, 8, []);
    internal TextEditorGeometry(double fontSize, double lineHeight, double cellWidth, IReadOnlyList<TextEditorLineGeometry> lines)
    {
        FontSize = fontSize;
        LineHeight = lineHeight;
        Lines = Array.AsReadOnly(lines.ToArray());
        ContentWidth = Lines.Count == 0 ? 0 : Lines.Max(line => line.Width);
        ContentHeight = Lines.Count * lineHeight;
        CellWidth = cellWidth;
    }
    internal double FontSize { get; }
    internal double LineHeight { get; }
    internal double ContentWidth { get; }
    internal double ContentHeight { get; }
    internal double CellWidth { get; }
    internal IReadOnlyList<TextEditorLineGeometry> Lines { get; }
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
        lineIndex = match; x = Lines[match].XAt(position); y = match * LineHeight; lineHeight = LineHeight; return true;
    }
    internal int HitTest(int lineIndex, double x) => Lines.Count == 0 ? 0 : Lines[Math.Clamp(lineIndex, 0, Lines.Count - 1)].HitTest(x);
}

internal sealed class TextEditorLineGeometry
{
    internal TextEditorLineGeometry(int start, int end, int breakEnd, double baseline, double width,
        IReadOnlyList<int> boundaries, IReadOnlyList<double> positions, IReadOnlyList<PreparedGlyph> glyphs,
        int logicalLineIndex = 0)
    {
        Start = start; End = end; BreakEnd = breakEnd; Baseline = baseline; Width = width;
        LogicalLineIndex = logicalLineIndex;
        Boundaries = Array.AsReadOnly(boundaries.ToArray()); Positions = Array.AsReadOnly(positions.ToArray());
        Glyphs = Array.AsReadOnly(glyphs.ToArray());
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
}
