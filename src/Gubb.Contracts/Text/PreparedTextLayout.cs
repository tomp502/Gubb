using Gubb.Controls;
using Gubb.Styling;

namespace Gubb.Drawing;

internal delegate PreparedTextLayout PlainTextPreparer(string text, string? fontFamily, double fontSize, double availableWidth,
    FontWeight weight = default, TextSpacing spacing = default);
internal delegate PreparedInlineTextLayout InlineTextPreparer(IReadOnlyList<InlineTextRun> runs, string? fontFamily, double fontSize,
    double availableWidth, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight = default,
    TextSpacing spacing = default);

internal readonly record struct PreparedGlyph(uint Index, double XAdvance, double YAdvance, double XOffset, double YOffset,
    int SourceCluster = 0, int OwnerSlot = 0, int FaceId = 0, double LogicalFontSize = 0, bool HasGlyph = true);

internal sealed class PreparedTextLine
{
    private readonly PreparedGlyph[] _glyphs;

    internal PreparedTextLine(double baseline, IReadOnlyList<PreparedGlyph> glyphs, double lineHeight = 0)
    {
        if (!double.IsFinite(baseline)) throw new ArgumentOutOfRangeException(nameof(baseline));
        ArgumentNullException.ThrowIfNull(glyphs);
        Baseline = baseline;
        LineHeight = lineHeight;
        _glyphs = glyphs.ToArray();
        Glyphs = Array.AsReadOnly(_glyphs);
    }
    internal double Baseline { get; }
    internal double LineHeight { get; }
    internal IReadOnlyList<PreparedGlyph> Glyphs { get; }
    internal ReadOnlySpan<PreparedGlyph> GlyphSpan => _glyphs;

    internal double LogicalAdvance()
    {
        double advance = 0;
        foreach (PreparedGlyph glyph in _glyphs)
            advance += glyph.XAdvance;
        return advance;
    }
}

internal sealed class PreparedTextLayout
{
    internal PreparedTextLayout(double fontSize, double width, double height, IReadOnlyList<PreparedTextLine> lines)
    {
        if (!double.IsFinite(fontSize) || fontSize <= 0) throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (!double.IsFinite(width) || width < 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (!double.IsFinite(height) || height < 0) throw new ArgumentOutOfRangeException(nameof(height));
        ArgumentNullException.ThrowIfNull(lines);
        FontSize = fontSize;
        Width = width;
        Height = height;
        Lines = Array.AsReadOnly(lines.ToArray());
    }
    internal double FontSize { get; }
    internal double Width { get; }
    internal double Height { get; }
    internal IReadOnlyList<PreparedTextLine> Lines { get; }
}

internal sealed class PreparedInlineTextLayout
{
    internal PreparedTextLayout Text { get; }
    internal IReadOnlyDictionary<int, IReadOnlyList<LogicalBounds>> Fragments { get; }
    internal IReadOnlyDictionary<int, IReadOnlyList<LogicalBounds>> Backgrounds { get; }
    internal double MaxContentWidth { get; }

    internal PreparedInlineTextLayout(PreparedTextLayout text, IReadOnlyDictionary<int, IReadOnlyList<LogicalBounds>> fragments,
        IReadOnlyDictionary<int, IReadOnlyList<LogicalBounds>>? backgrounds = null, double maxContentWidth = 0)
    {
        Text = text ?? throw new ArgumentNullException(nameof(text));
        MaxContentWidth = maxContentWidth;
        Fragments = new System.Collections.ObjectModel.ReadOnlyDictionary<int, IReadOnlyList<LogicalBounds>>(
            (fragments ?? throw new ArgumentNullException(nameof(fragments))).ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<LogicalBounds>)Array.AsReadOnly(pair.Value.ToArray())));
        Backgrounds = new System.Collections.ObjectModel.ReadOnlyDictionary<int, IReadOnlyList<LogicalBounds>>(
            (backgrounds ?? new Dictionary<int, IReadOnlyList<LogicalBounds>>()).ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<LogicalBounds>)Array.AsReadOnly(pair.Value.ToArray())));
    }
}

internal enum InlineRunKind { Text, ScopeEnter, ScopeExit, ForcedBreak }
internal readonly record struct InlineTextRun(string Text, int OwnerSlot, bool ForcedBreak = false,
    InlineRunKind Kind = InlineRunKind.Text, string? FontFamily = null, double FontSize = 0,
    IReadOnlyList<int>? Ancestors = null, FontWeight Weight = default, OverflowWrapMode OverflowWrap = OverflowWrapMode.Normal,
    TextSpacing Spacing = default)
{
    internal static InlineTextRun Scope(int ownerSlot, string? family, double size, IReadOnlyList<int> ancestors, bool enter,
        FontWeight weight = default, TextSpacing spacing = default) =>
        new(string.Empty, ownerSlot, false, enter ? InlineRunKind.ScopeEnter : InlineRunKind.ScopeExit, family, size, ancestors, weight,
            Spacing: spacing);
    internal static InlineTextRun Break(int ownerSlot, string? family, double size, IReadOnlyList<int> ancestors,
        FontWeight weight = default, TextSpacing spacing = default) =>
        new(string.Empty, ownerSlot, true, InlineRunKind.ForcedBreak, family, size, ancestors, weight, Spacing: spacing);
}
