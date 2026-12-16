using Gubb.Layout;

namespace Gubb.Controls;

/// <summary>A read-only snapshot of the prepared text geometry visible in a <see cref="TextEditor"/> viewport.</summary>
/// <remarks>The returned values and row collection are copied and remain readable if retained; they do not update after later layout or scroll changes. The protected getter uses the editor's current prepared geometry and the bounds supplied in its drawing input.</remarks>
public sealed class TextEditorViewport
{
    internal TextEditorViewport(LogicalBounds textBounds, double horizontalScrollOffset,
        double verticalScrollOffset, int logicalLineCount, IReadOnlyList<TextEditorViewportRow> visibleRows)
    {
        TextBounds = textBounds;
        HorizontalScrollOffset = horizontalScrollOffset;
        VerticalScrollOffset = verticalScrollOffset;
        LogicalLineCount = logicalLineCount;
        VisibleRows = Array.AsReadOnly(visibleRows.ToArray());
    }

    /// <summary>The text area's bounds in the control's content-local coordinates.</summary>
    public LogicalBounds TextBounds { get; }

    /// <summary>The current horizontal scroll offset in logical units.</summary>
    public double HorizontalScrollOffset { get; }

    /// <summary>The current vertical scroll offset in logical units.</summary>
    public double VerticalScrollOffset { get; }

    /// <summary>The number of hard logical lines in the prepared document, including an empty document line or a trailing line after a hard break.</summary>
    public int LogicalLineCount { get; }

    /// <summary>Prepared visual rows intersecting the current text viewport, in document order.</summary>
    public IReadOnlyList<TextEditorViewportRow> VisibleRows { get; }
}

/// <summary>One prepared visual row, with its logical-line identity and source offsets in UTF-16 code units.</summary>
/// <remarks>A hard line break is excluded from <see cref="End"/> and included in <see cref="BreakEnd"/> when this row owns it. CRLF is one hard break but occupies two UTF-16 code units. Wrapped visual rows share their hard line's <see cref="LogicalLine"/> index.</remarks>
public sealed class TextEditorViewportRow
{
    internal TextEditorViewportRow(int logicalLine, bool isFirstVisualRow, int start, int end,
        int breakEnd, double top, double baseline, double height)
    {
        LogicalLine = logicalLine;
        IsFirstVisualRow = isFirstVisualRow;
        Start = start;
        End = end;
        BreakEnd = breakEnd;
        Top = top;
        Baseline = baseline;
        Height = height;
    }

    /// <summary>The zero-based hard logical line containing this visual row.</summary>
    public int LogicalLine { get; }

    /// <summary>Whether this is the first visual row of its logical line.</summary>
    public bool IsFirstVisualRow { get; }

    /// <summary>The UTF-16 source offset at the start of this visual row.</summary>
    public int Start { get; }

    /// <summary>The UTF-16 source offset after the row's final text element, before any hard line break owned by the row.</summary>
    public int End { get; }

    /// <summary>The UTF-16 source offset after this row's hard break, or <see cref="End"/> when it owns no hard break.</summary>
    public int BreakEnd { get; }

    /// <summary>The row top in control content-local logical coordinates, after vertical scrolling.</summary>
    public double Top { get; }

    /// <summary>The text baseline in control content-local logical coordinates, after vertical scrolling.</summary>
    public double Baseline { get; }

    /// <summary>The prepared row height in logical units.</summary>
    public double Height { get; }
}
