using System.Globalization;
using Gubb.Drawing;
using Gubb.Styling;

namespace Gubb.TextLayout;

// One forced line, shaped before choosing any emergency breaks.
internal sealed class InlineWrapShape
{
    internal readonly record struct Style(int Owner, int Face, double Size, OverflowWrapMode Wrap);
    private readonly record struct Unit(int Start, int End, double Width, double LastClusterAdvance,
        double LetterSpacingAfter, bool Separator, bool Tab)
    {
        internal double TrackingAfter => TextPreparation.TrackingAdjustment(LastClusterAdvance, LetterSpacingAfter);
    }
    private readonly List<Unit> _units = [];
    private readonly List<PreparedGlyph>?[] _clusters;
    private readonly (int End, bool Reversed)[] _runs;

    internal InlineWrapShape(ITextShapingProvider provider, string text, Func<int, Style> styleAt,
        Func<int, double>? letterSpacingAt = null)
    {
        _clusters = new List<PreparedGlyph>?[text.Length];
        _runs = new (int, bool)[text.Length];
        var styles = new Style[text.Length];
        for (int i = 0; i < text.Length; i++) styles[i] = styleAt(i);

        for (int start = 0; start < text.Length;)
        {
            Style style = styles[start];
            int end = start + 1;
            if (text[start] == '\t')
            {
                _clusters[start] = [new PreparedGlyph(0, 0, 0, 0, 0, start, style.Owner, style.Face, style.Size, HasGlyph: false)];
                _runs[start] = (end, false);
            }
            else
            {
                while (end < text.Length && text[end] != '\t' &&
                    styles[end].Face == style.Face && styles[end].Size == style.Size) end++;
                int size = checked((int)Math.Round(style.Size * 64, MidpointRounding.AwayFromZero));
                var glyphs = provider.ShapeResolved(text[start..end], size, style.Face).Glyphs;
                bool reversed = glyphs.Length > 1 && glyphs[0].Cluster > glyphs[^1].Cluster;
                for (int i = start; i < end; i++) _runs[i] = (end, reversed);
                foreach (var glyph in glyphs)
                {
                    if ((uint)glyph.Cluster >= (uint)(end - start))
                        throw new NotSupportedException("The bundled shaper returned an invalid source cluster.");
                    int cluster = start + glyph.Cluster;
                    (_clusters[cluster] ??= []).Add(new PreparedGlyph(glyph.Index, glyph.XAdvance, glyph.YAdvance,
                        glyph.XOffset, glyph.YOffset, cluster, styles[cluster].Owner, glyph.FaceId, style.Size));
                }
                int owner = style.Owner;
                for (int i = start; i < end; i++)
                {
                    if (_clusters[i] is not null) owner = styles[i].Owner;
                    if (styles[i].Owner != owner)
                        throw new NotSupportedException("An inline colour-owner boundary falls inside a final shaping cluster.");
                }
            }
            start = end;
        }

        int unitStart = 0;
        foreach (int boundary in StringInfo.ParseCombiningCharacters(text).Append(text.Length))
        {
            if (boundary == 0) continue;
            if (boundary < text.Length && (_clusters[boundary] is null ||
                !(IsSeparator(text[boundary - 1]) || IsSeparator(text[boundary]) ||
                  styles[boundary - 1].Wrap == OverflowWrapMode.Anywhere || styles[boundary].Wrap == OverflowWrapMode.Anywhere))) continue;

            double width = 0;
            int pendingCluster = -1;
            double pendingAdvance = 0;
            double lastLetterSpacing = 0;
            for (int cluster = unitStart; cluster < boundary; cluster++)
            {
                if (_clusters[cluster] is not { } glyphs) continue;
                if (pendingCluster >= 0)
                {
                    double tracking = letterSpacingAt?.Invoke(pendingCluster) ?? 0;
                    width += pendingAdvance + TextPreparation.TrackingAdjustment(pendingAdvance, tracking);
                }
                pendingCluster = cluster;
                pendingAdvance = 0;
                lastLetterSpacing = letterSpacingAt?.Invoke(cluster) ?? 0;
                foreach (PreparedGlyph glyph in glyphs) pendingAdvance += glyph.XAdvance;
            }
            if (pendingCluster >= 0)
            {
                width += pendingAdvance;
            }
            if (!double.IsFinite(width) || width < 0) throw new NotSupportedException("The bundled font returned an invalid text advance.");
            bool separator = boundary == unitStart + 1 && IsSeparator(text[unitStart]);
            _units.Add(new Unit(unitStart, boundary, width, pendingAdvance, lastLetterSpacing, separator, text[unitStart] == '\t'));
            if (!separator) MinContentWidth = Math.Max(MinContentWidth, width);
            unitStart = boundary;
        }
    }

    internal double MinContentWidth { get; }
    private static bool IsSeparator(char c) => c is ' ' or '\t';

    internal IEnumerable<(int Start, int End)> Lines(double available, bool preserveSpaces, Func<double, double>? tabAdvance = null)
    {
        int lineStart = 0, cursor = 0;
        double x = 0;
        while (cursor < _units.Count)
        {
            int separatorStart = cursor;
            if (cursor > lineStart && !_units[cursor - 1].Separator)
                x += _units[cursor - 1].TrackingAfter;
            while (cursor < _units.Count && _units[cursor].Separator)
            {
                Unit space = _units[cursor++];
                double advance = space.Tab ? tabAdvance!(x) : space.Width;
                x += advance;
                if (cursor < _units.Count)
                    x += space.Tab
                        ? TextPreparation.TrackingAdjustment(advance, space.LetterSpacingAfter)
                        : space.TrackingAfter;
            }
            if (cursor == _units.Count) break;
            int wordStart = cursor;
            double wordWidth = 0;
            while (cursor < _units.Count && !_units[cursor].Separator)
            {
                Unit unit = _units[cursor++];
                wordWidth += unit.Width;
                if (cursor < _units.Count && !_units[cursor].Separator) wordWidth += unit.TrackingAfter;
            }

            if (wordStart > lineStart && x + wordWidth > available)
            {
                int last = preserveSpaces ? wordStart : separatorStart;
                yield return (_units[lineStart].Start, _units[last - 1].End);
                lineStart = wordStart;
                x = 0;
            }
            for (int i = wordStart; i < cursor; i++)
            {
                double previousTracking = i > wordStart ? _units[i - 1].TrackingAfter : 0;
                if (i > wordStart && x + previousTracking + _units[i].Width > available)
                {
                    yield return (_units[lineStart].Start, _units[i].Start);
                    lineStart = i;
                    x = 0;
                }
                else x += previousTracking;
                x += _units[i].Width;
            }
        }
        if (lineStart < _units.Count) yield return (_units[lineStart].Start, _units[^1].End);
    }

    internal IEnumerable<PreparedGlyph> LineGlyphs(int start, int end)
    {
        for (int i = start; i < end;)
        {
            var run = _runs[i];
            int limit = Math.Min(end, run.End);
            for (int pos = i; pos < limit; pos++)
            {
                int cluster = run.Reversed ? limit - 1 - (pos - i) : pos;
                if (_clusters[cluster] is { } glyphs)
                    foreach (var glyph in glyphs) yield return glyph with { SourceCluster = cluster - start };
            }
            i = limit;
        }
    }
}
