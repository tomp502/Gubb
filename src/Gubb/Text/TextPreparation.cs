using Gubb.Drawing;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;

namespace Gubb.TextLayout;

// Owns the native shaping provider used before layout. All methods stay on its creating UI thread.
internal class TextPreparation : IDisposable
{
    private const int MaximumTextLength = 4_096;
    private const double MaximumFontSize = 256;
    private const double MaximumLogicalValue = 1_000_000;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private bool _disposed;

    internal ITextShapingProvider TextProvider { get; }

    internal TextPreparation(ITextShapingProvider textProvider) =>
        TextProvider = textProvider ?? throw new ArgumentNullException(nameof(textProvider));

    private readonly record struct TextLineMetrics(double Above, double Below, double Height)
    {
        internal double Baseline => Above;
    }

    private static TextLineMetrics GetLineMetrics(ShapedText metrics, TextSpacing spacing)
    {
        ValidateSpacing(spacing);
        double naturalAbove = metrics.Ascender + metrics.LineGap / 2d;
        double naturalBelow = -metrics.Descender + metrics.LineGap / 2d;
        double naturalHeight = naturalAbove + naturalBelow;
        if (!float.IsFinite(metrics.Ascender) || !float.IsFinite(metrics.Descender) || !float.IsFinite(metrics.LineGap) ||
            !double.IsFinite(naturalAbove) || !double.IsFinite(naturalBelow) || !double.IsFinite(naturalHeight) || naturalHeight <= 0)
            throw new NotSupportedException("The selected font returned invalid line metrics.");
        double height = spacing.LineHeight ?? naturalHeight;
        double halfLeading = (height - naturalHeight) / 2d;
        double above = naturalAbove + halfLeading;
        double below = naturalBelow + halfLeading;
        if (!double.IsFinite(height) || height < 0 || height > MaximumLogicalValue ||
            !double.IsFinite(above) || !double.IsFinite(below))
            throw new NotSupportedException("The selected font returned invalid line metrics.");
        return new TextLineMetrics(above, below, height);
    }

    private static void ValidateSpacing(TextSpacing spacing)
    {
        if (spacing.LineHeight is double lineHeight &&
            (!double.IsFinite(lineHeight) || lineHeight < 0 || lineHeight > MaximumLogicalValue))
            throw new ArgumentOutOfRangeException(nameof(spacing), "Line height must be finite and between zero and the logical layout limit.");
        if (!double.IsFinite(spacing.LetterSpacing) || Math.Abs(spacing.LetterSpacing) > MaximumLogicalValue)
            throw new ArgumentOutOfRangeException(nameof(spacing), "Letter spacing must be finite and within the logical layout limit.");
    }

    internal static double TrackingAdjustment(double clusterAdvance, double letterSpacing) =>
        Math.Max(0, clusterAdvance + letterSpacing) - clusterAdvance;

    private static double ApplyClusterSpacing(List<PreparedGlyph> glyphs, Func<int, double> letterSpacing,
        Func<double, double>? tabAdvance = null)
    {
        double added = 0;
        double x = 0;
        int groupStart = 0;
        while (groupStart < glyphs.Count)
        {
            int groupEnd = groupStart + 1;
            int cluster = glyphs[groupStart].SourceCluster;
            while (groupEnd < glyphs.Count && glyphs[groupEnd].SourceCluster == cluster) groupEnd++;
            double advance = 0;
            for (int glyphIndex = groupStart; glyphIndex < groupEnd; glyphIndex++)
            {
                PreparedGlyph glyph = glyphs[glyphIndex];
                if (!glyph.HasGlyph && tabAdvance is not null)
                {
                    double tabWidth = tabAdvance(x);
                    if (!(tabWidth > 0) || !double.IsFinite(tabWidth))
                        throw new NotSupportedException("The selected font returned an invalid tab advance.");
                    glyphs[glyphIndex] = glyph with { XAdvance = tabWidth };
                    glyph = glyphs[glyphIndex];
                }
                advance += glyph.XAdvance;
            }
            x += advance;
            if (groupEnd < glyphs.Count)
            {
                double adjustment = TrackingAdjustment(advance, letterSpacing(glyphs[groupStart].OwnerSlot));
                int lastGlyph = groupEnd - 1;
                glyphs[lastGlyph] = glyphs[lastGlyph] with { XAdvance = glyphs[lastGlyph].XAdvance + adjustment };
                x += adjustment;
                added += adjustment;
            }
            groupStart = groupEnd;
        }
        return added;
    }

    private static double GetTrackedAdvance(ShapedText shaped, double letterSpacing)
    {
        double advance = 0;
        foreach (ShapedGlyph glyph in shaped.Glyphs) advance += glyph.XAdvance;
        if (!double.IsFinite(advance) || advance < 0 || advance > MaximumLogicalValue)
            throw new NotSupportedException("The bundled font returned an invalid text advance.");
        if (letterSpacing == 0 || shaped.Glyphs.Length < 2) return advance;
        int previousCluster = shaped.Glyphs[0].Cluster;
        double previousAdvance = shaped.Glyphs[0].XAdvance;
        double adjustment = 0;
        for (int index = 1; index < shaped.Glyphs.Length; index++)
        {
            ShapedGlyph glyph = shaped.Glyphs[index];
            if (glyph.Cluster == previousCluster)
            {
                previousAdvance += glyph.XAdvance;
                continue;
            }
            adjustment += TrackingAdjustment(previousAdvance, letterSpacing);
            previousCluster = glyph.Cluster;
            previousAdvance = glyph.XAdvance;
        }
        double tracked = advance + adjustment;
        if (!double.IsFinite(tracked) || tracked < 0 || tracked > MaximumLogicalValue)
            throw new NotSupportedException("The bundled font returned an invalid tracked text advance.");
        return tracked;
    }

    private static double ApplyInlineClusterSpacing(List<PreparedGlyph> glyphs, IReadOnlyDictionary<int, TextSpacing> spacingBySlot,
        Func<double, double>? tabAdvance = null)
    {
        if (glyphs.Count == 0 || (tabAdvance is null && spacingBySlot.Values.All(spacing => spacing.LetterSpacing == 0))) return 0;
        return ApplyClusterSpacing(glyphs, slot => spacingBySlot.TryGetValue(slot, out TextSpacing spacing)
            ? spacing.LetterSpacing : 0, tabAdvance);
    }

    private static List<(int Slot, double X, double Width)> GetOwnerRanges(IReadOnlyList<PreparedGlyph> glyphs)
    {
        var ranges = new List<(int Slot, double X, double Width)>();
        if (glyphs.Count == 0) return ranges;
        double x = 0;
        int activeSlot = glyphs[0].OwnerSlot;
        double activeX = 0;
        foreach (PreparedGlyph glyph in glyphs)
        {
            if (glyph.OwnerSlot != activeSlot)
            {
                ranges.Add((activeSlot, activeX, x - activeX));
                activeSlot = glyph.OwnerSlot;
                activeX = x;
            }
            x += glyph.XAdvance;
        }
        ranges.Add((activeSlot, activeX, x - activeX));
        return ranges;
    }

    private static double GetInlineTrackedAdvance(List<PreparedGlyph> glyphs, IReadOnlyDictionary<int, TextSpacing> spacingBySlot,
        Func<double, double>? tabAdvance = null)
    {
        double advance = 0;
        foreach (PreparedGlyph glyph in glyphs) advance += glyph.XAdvance;
        if (ApplyInlineClusterSpacing(glyphs, spacingBySlot, tabAdvance) != 0 || tabAdvance is not null)
        {
            advance = 0;
            foreach (PreparedGlyph glyph in glyphs) advance += glyph.XAdvance;
        }
        if (!double.IsFinite(advance) || advance < 0 || advance > MaximumLogicalValue)
            throw new NotSupportedException("The bundled font returned an invalid tracked text advance.");
        return advance;
    }

    internal static PreparedTextLine ApplySpacing(ShapedText shaped, double fontSize, TextSpacing spacing)
    {
        ArgumentNullException.ThrowIfNull(shaped);
        ValidateSpacing(spacing);
        if (!double.IsFinite(fontSize) || fontSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        TextLineMetrics metrics = GetLineMetrics(shaped, spacing);
        var glyphs = shaped.Glyphs.Select(glyph => new PreparedGlyph(glyph.Index, glyph.XAdvance,
            glyph.YAdvance, glyph.XOffset, glyph.YOffset, glyph.Cluster, FaceId: glyph.FaceId, LogicalFontSize: fontSize)).ToList();
        if (spacing.LetterSpacing != 0) ApplyClusterSpacing(glyphs, _ => spacing.LetterSpacing);
        return new PreparedTextLine(metrics.Baseline, glyphs, metrics.Height);
    }

    internal TextEditorGeometry PrepareEditor(string text, double fontSize, double availableWidth, bool wrap,
        FontWeight weight = default, IReadOnlyList<(int Start, int Length)>? boldRuns = null,
        string? fontFamily = "JetBrains Mono", TextSpacing spacing = default)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(text);
        ValidateSpacing(spacing);
        if (!double.IsFinite(fontSize) || fontSize <= 0 || fontSize > MaximumFontSize)
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (wrap && (!double.IsFinite(availableWidth) || availableWidth < 0 || availableWidth > MaximumLogicalValue))
            throw new ArgumentOutOfRangeException(nameof(availableWidth));
        double size26 = Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero);
        if (size26 < 1 || size26 > int.MaxValue) throw new NotSupportedException("The editor font size is outside the shaping range.");
        int size = (int)size26;
        ShapedText metrics = TextProvider.ShapeLeftToRight(" ", size, fontFamily, weight);
        double spaceAdvance = metrics.Glyphs.Sum(glyph => glyph.XAdvance);
        double ascender = metrics.Ascender, descender = metrics.Descender, lineGap = metrics.LineGap;
        if (boldRuns is { Count: > 0 })
        {
            ShapedText boldMetrics = TextProvider.ShapeLeftToRight(" ", size, fontFamily, FontWeight.Bold);
            ascender = Math.Max(ascender, boldMetrics.Ascender);
            descender = Math.Min(descender, boldMetrics.Descender);
            lineGap = Math.Max(lineGap, boldMetrics.LineGap);
        }
        ShapedText editorMetrics = new((float)ascender, (float)descender, (float)lineGap, []);
        TextLineMetrics naturalLineMetrics = GetLineMetrics(editorMetrics, default);
        TextLineMetrics lineMetrics = GetLineMetrics(editorMetrics, spacing);
        double lineHeight = lineMetrics.Height;
        double baseline = naturalLineMetrics.Baseline;
        if (!double.IsFinite(lineHeight) || lineHeight < 0 || !double.IsFinite(baseline))
            throw new NotSupportedException("The bundled editor font returned invalid line metrics.");

        int boldRunIndex = 0;
        bool IsBoldAt(int sourceOffset)
        {
            if (boldRuns is null) return false;
            while (boldRunIndex < boldRuns.Count && boldRuns[boldRunIndex].Start + boldRuns[boldRunIndex].Length <= sourceOffset)
                boldRunIndex++;
            return boldRunIndex < boldRuns.Count && sourceOffset >= boldRuns[boldRunIndex].Start;
        }

        var lines = new List<TextEditorLineGeometry>();
        int start = 0;
        int logicalLineIndex = 0;
        while (true)
        {
            int end = start;
            while (end < text.Length && text[end] is not ('\r' or '\n')) end++;
            int breakEnd = end < text.Length
                ? end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1)
                : end;
            if (!wrap)
            {
                string rawLine = text[start..end];
                var boundaries = new List<int> { start };
                var positions = new List<double> { 0 };
                var glyphs = new List<PreparedGlyph>();
                bool canSearchVisibleGlyphRange = true;
                double x = 0; int offset = 0;
                while (offset < rawLine.Length)
                {
                    int elementLength = System.Globalization.StringInfo.GetNextTextElementLength(rawLine, offset);
                    string element = rawLine.Substring(offset, elementLength);
                    FontWeight elementWeight = IsBoldAt(start + offset) ? FontWeight.Bold : weight;
                    string shapedElement = element;
                    if (element == "\t")
                    {
                        int columns = spaceAdvance > 0 ? (int)Math.Round(x / spaceAdvance, MidpointRounding.AwayFromZero) : 0;
                        shapedElement = new string(' ', 4 - columns % 4);
                    }
                    ShapedText measured = TextProvider.ShapeLeftToRight(shapedElement, size, fontFamily, elementWeight);
                    double clusterAdvance = 0;
                    foreach (ShapedGlyph glyph in measured.Glyphs)
                    {
                        glyphs.Add(new PreparedGlyph(glyph.Index, glyph.XAdvance, glyph.YAdvance,
                            glyph.XOffset, glyph.YOffset, SourceCluster: offset, FaceId: glyph.FaceId, LogicalFontSize: fontSize));
                        x += glyph.XAdvance;
                        clusterAdvance += glyph.XAdvance;
                    }
                    offset += elementLength;
                    if (offset < rawLine.Length)
                    {
                        double tracking = Math.Max(-clusterAdvance, spacing.LetterSpacing);
                        if (glyphs.Count != 0) glyphs[^1] = glyphs[^1] with { XAdvance = glyphs[^1].XAdvance + tracking };
                        x += tracking;
                    }
                    if (x < positions[^1]) canSearchVisibleGlyphRange = false;
                    boundaries.Add(start + offset);
                    positions.Add(x);
                }
                lines.Add(new TextEditorLineGeometry(start, end, breakEnd, baseline, x, boundaries, positions,
                    glyphs, logicalLineIndex, canSearchVisibleGlyphRange));
            }
            else
            {
                var tokens = new List<(int Start, int End, string Text, PreparedGlyph[] Glyphs, double Advance)>();
                for (int offset = start; offset < end;)
                {
                    int elementLength = System.Globalization.StringInfo.GetNextTextElementLength(text, offset);
                    string element = text.Substring(offset, elementLength);
                    FontWeight elementWeight = IsBoldAt(offset) ? FontWeight.Bold : weight;
                    ShapedText measured = TextProvider.ShapeLeftToRight(element == "\t" ? " " : element, size, fontFamily, elementWeight);
                    PreparedGlyph[] shaped = measured.Glyphs.Select(glyph => new PreparedGlyph(glyph.Index, glyph.XAdvance,
                        glyph.YAdvance, glyph.XOffset, glyph.YOffset, SourceCluster: offset, FaceId: glyph.FaceId,
                        LogicalFontSize: fontSize)).ToArray();
                    tokens.Add((offset, offset + elementLength, element, shaped, shaped.Sum(glyph => glyph.XAdvance)));
                    offset += elementLength;
                }
                int tokenStart = 0;
                do
                {
                    int tokenEnd = tokenStart;
                    int preferredEnd = -1;
                    double rowWidth = 0;
                    double previousAdvance = 0;
                    while (tokenEnd < tokens.Count)
                    {
                        var token = tokens[tokenEnd];
                        double previousTracking = tokenEnd > tokenStart
                            ? TrackingAdjustment(previousAdvance, spacing.LetterSpacing) : 0;
                        double trackedRowWidth = rowWidth + previousTracking;
                        double advance = token.Text == "\t" && spaceAdvance > 0
                            ? token.Advance * (4 - ((int)Math.Round(trackedRowWidth / spaceAdvance, MidpointRounding.AwayFromZero) % 4))
                            : token.Advance;
                        double candidateWidth = trackedRowWidth + advance;
                        if (tokenEnd > tokenStart && candidateWidth > availableWidth)
                        {
                            if (preferredEnd > tokenStart) tokenEnd = preferredEnd;
                            break;
                        }
                        rowWidth = candidateWidth;
                        previousAdvance = advance;
                        tokenEnd++;
                        if (token.Text is " " or "\t") preferredEnd = tokenEnd;
                        if (rowWidth > availableWidth && tokenEnd == tokenStart + 1) break;
                    }
                    if (tokenEnd == tokenStart && tokenStart < tokens.Count) tokenEnd++;
                    var boundaries = new List<int> { tokenStart < tokens.Count ? tokens[tokenStart].Start : end };
                    var positions = new List<double> { 0 };
                    var glyphs = new List<PreparedGlyph>();
                    bool canSearchVisibleGlyphRange = true;
                    double x = 0;
                    for (int i = tokenStart; i < tokenEnd; i++)
                    {
                        var token = tokens[i];
                        double tokenStartX = x;
                        if (token.Text == "\t" && spaceAdvance > 0)
                        {
                            int columns = (int)Math.Round(x / spaceAdvance, MidpointRounding.AwayFromZero);
                            int spaces = 4 - columns % 4;
                            for (int n = 0; n < spaces; n++)
                            {
                                foreach (PreparedGlyph glyph in token.Glyphs)
                                    glyphs.Add(glyph with { SourceCluster = token.Start - tokens[tokenStart].Start });
                                x += token.Advance;
                            }
                        }
                        else
                        {
                            foreach (PreparedGlyph glyph in token.Glyphs)
                                glyphs.Add(glyph with { SourceCluster = token.Start - tokens[tokenStart].Start });
                            x += token.Advance;
                        }
                        if (i + 1 < tokenEnd)
                        {
                            double tracking = TrackingAdjustment(x - tokenStartX, spacing.LetterSpacing);
                            if (glyphs.Count != 0) glyphs[^1] = glyphs[^1] with { XAdvance = glyphs[^1].XAdvance + tracking };
                            x += tracking;
                        }
                        if (x < positions[^1]) canSearchVisibleGlyphRange = false;
                        boundaries.Add(token.End);
                        positions.Add(x);
                    }
                    int rowStart = tokenStart < tokens.Count ? tokens[tokenStart].Start : end;
                    int rowEnd = tokenEnd > tokenStart ? tokens[tokenEnd - 1].End : end;
                    // The final row of a hard line owns its logical newline; soft rows share their boundary.
                    int rowBreakEnd = tokenEnd == tokens.Count ? breakEnd : rowEnd;
                    lines.Add(new TextEditorLineGeometry(rowStart, rowEnd, rowBreakEnd, baseline, x, boundaries,
                        positions, glyphs, logicalLineIndex, canSearchVisibleGlyphRange));
                    tokenStart = tokenEnd;
                } while (tokenStart < tokens.Count);
            }
            if (end == text.Length) break;
            start = breakEnd;
            logicalLineIndex++;
        }
        return new TextEditorGeometry(fontSize, lineHeight, spaceAdvance, lines, naturalLineMetrics.Height);
    }

    internal TextEditorGeometry PrepareTextBox(string text, string? fontFamily, double fontSize, bool isPassword,
        FontWeight weight = default, TextSpacing spacing = default)
    {
        VerifyAccess(); ArgumentNullException.ThrowIfNull(text); ValidateSpacing(spacing);
        if (!double.IsFinite(fontSize) || fontSize <= 0 || fontSize > MaximumFontSize)
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        double size26 = Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(size26) || size26 < 1 || size26 > int.MaxValue)
            throw new NotSupportedException("The logical font size is outside the shaping range.");
        int size = (int)size26;
        int[] sourceBoundaries = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        string displayed = isPassword ? new string('*', sourceBoundaries.Length) : text;
        ShapedText shaped = TextProvider.Shape(displayed, size, fontFamily, weight);
        ShapedText metrics = TextProvider.Shape(" ", size, fontFamily, weight);
        TextLineMetrics naturalLineMetrics = GetLineMetrics(metrics, default);
        TextLineMetrics lineMetrics = GetLineMetrics(metrics, spacing);
        double lineHeight = lineMetrics.Height;
        bool lineHeightAddsLeading = lineHeight > naturalLineMetrics.Height;
        double baseline = lineHeightAddsLeading
            ? lineMetrics.Baseline : naturalLineMetrics.Baseline;
        if (!double.IsFinite(lineHeight) || lineHeight < 0 || !double.IsFinite(baseline))
            throw new NotSupportedException("The selected font returned invalid line metrics.");
        var boundaries = new List<int>(sourceBoundaries.Length + 1) { 0 };
        boundaries.AddRange(sourceBoundaries.Skip(1));
        if (text.Length != 0) boundaries.Add(text.Length);
        var clusterX = new SortedDictionary<int, double>();
        bool canSearchVisibleGlyphRange = true;
        int previousSourceCluster = -1;
        double x = 0;
        List<PreparedGlyph> preparedGlyphs = shaped.Glyphs.Select(glyph => new PreparedGlyph(glyph.Index, glyph.XAdvance,
            glyph.YAdvance, glyph.XOffset, glyph.YOffset, glyph.Cluster, FaceId: glyph.FaceId, LogicalFontSize: fontSize)).ToList();
        if (spacing.LetterSpacing != 0) ApplyClusterSpacing(preparedGlyphs, _ => spacing.LetterSpacing);
        for (int glyphIndex = 0; glyphIndex < preparedGlyphs.Count; glyphIndex++)
        {
            PreparedGlyph prepared = preparedGlyphs[glyphIndex];
            ShapedGlyph glyph = shaped.Glyphs[glyphIndex];
            int sourceCluster = isPassword
                ? glyph.Cluster >= sourceBoundaries.Length ? text.Length : sourceBoundaries[Math.Max(0, glyph.Cluster)]
                : Math.Clamp(glyph.Cluster, 0, text.Length);
            if (sourceCluster < previousSourceCluster) canSearchVisibleGlyphRange = false;
            previousSourceCluster = sourceCluster;
            if (!clusterX.ContainsKey(sourceCluster)) clusterX.Add(sourceCluster, x);
            x += prepared.XAdvance;
        }
        clusterX.TryAdd(0, 0);
        if (!clusterX.ContainsKey(text.Length)) clusterX[text.Length] = x;
        KeyValuePair<int, double>[] clusterPoints = clusterX.ToArray();
        double[] positions = new double[boundaries.Count];
        int pointIndex = 0;
        for (int boundaryIndex = 0; boundaryIndex < boundaries.Count; boundaryIndex++)
        {
            int boundary = boundaries[boundaryIndex];
            while (pointIndex + 1 < clusterPoints.Length && clusterPoints[pointIndex + 1].Key <= boundary)
                pointIndex++;
            KeyValuePair<int, double> lower = clusterPoints[pointIndex];
            if (lower.Key == boundary || pointIndex + 1 == clusterPoints.Length)
            {
                positions[boundaryIndex] = lower.Value;
            }
            else
            {
                KeyValuePair<int, double> upper = clusterPoints[pointIndex + 1];
                double fraction = (boundary - lower.Key) / (double)(upper.Key - lower.Key);
                positions[boundaryIndex] = lower.Value + (upper.Value - lower.Value) * fraction;
            }
            if (boundaryIndex > 0 && positions[boundaryIndex] < positions[boundaryIndex - 1])
                canSearchVisibleGlyphRange = false;
        }
        PreparedGlyph[] glyphs = preparedGlyphs.Select(glyph => glyph with
            { SourceCluster = isPassword && glyph.SourceCluster < sourceBoundaries.Length
                ? sourceBoundaries[Math.Max(0, glyph.SourceCluster)] : glyph.SourceCluster }).ToArray();
        var line = new TextEditorLineGeometry(0, text.Length, text.Length, baseline, x, boundaries, positions,
            glyphs, canSearchVisibleGlyphRange: canSearchVisibleGlyphRange);
        double spaceWidth = metrics.Glyphs.Sum(glyph => (double)glyph.XAdvance);
        return new TextEditorGeometry(fontSize, lineHeight, spaceWidth, [line], naturalLineMetrics.Height);
    }

    internal PreparedTextLayout Prepare(string text, string? fontFamily, double fontSize, double availableWidth,
        FontWeight weight = default, TextSpacing spacing = default)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(text);
        ValidateSpacing(spacing);
        if (!double.IsFinite(fontSize) || fontSize <= 0 || fontSize > MaximumFontSize)
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (!double.IsFinite(availableWidth) || availableWidth < 0 || availableWidth > MaximumLogicalValue)
            throw new ArgumentOutOfRangeException(nameof(availableWidth));
        if (text.Length > MaximumTextLength)
            throw new NotSupportedException("Prepared text exceeds the proof's length limit.");
        string[] words = GetWrappedWords(text, "Prepared text", out _);
        if (words.Length == 0)
            return new PreparedTextLayout(fontSize, availableWidth, 0, Array.Empty<PreparedTextLine>());

        double size26 = Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(size26) || size26 < 1 || size26 > int.MaxValue)
            throw new NotSupportedException("The logical font size is outside the shaping range.");
        int shapingSize = (int)size26;
        var lines = new List<(ShapedText Shape, double Width)>();
        string current = words[0];
        int face = TextProvider.ResolveFaceId(fontFamily, weight);
        ShapedText shaped = Shape(current);
        double advance = GetTrackedAdvance(shaped, spacing.LetterSpacing);
        for (int i = 1; i < words.Length; i++)
        {
            string candidate = current + " " + words[i];
            ShapedText candidateShape = Shape(candidate);
            double candidateAdvance = GetTrackedAdvance(candidateShape, spacing.LetterSpacing);
            if (candidateAdvance <= availableWidth)
            {
                current = candidate;
                shaped = candidateShape;
                advance = candidateAdvance;
            }
            else
            {
                lines.Add((shaped, advance));
                current = words[i];
                shaped = Shape(current);
                advance = GetTrackedAdvance(shaped, spacing.LetterSpacing);
            }
        }
        lines.Add((shaped, advance));

        ShapedText metrics = lines[0].Shape;
        TextLineMetrics lineMetrics = GetLineMetrics(metrics, spacing);
        double lineHeight = lineMetrics.Height;
        double baseline = lineMetrics.Baseline;
        double height = lineHeight * lines.Count;
        double width = lines.Max(line => line.Width);
        if (!double.IsFinite(height) || height > MaximumLogicalValue || !double.IsFinite(width) || width > MaximumLogicalValue)
            throw new NotSupportedException("Prepared text exceeds the proof's logical layout limits.");

        var preparedLines = new PreparedTextLine[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            var glyphs = lines[i].Shape.Glyphs.Select(glyph => new PreparedGlyph(glyph.Index,
                glyph.XAdvance, glyph.YAdvance, glyph.XOffset, glyph.YOffset, glyph.Cluster, FaceId: glyph.FaceId, LogicalFontSize: fontSize)).ToList();
            if (spacing.LetterSpacing != 0) ApplyClusterSpacing(glyphs, _ => spacing.LetterSpacing);
            preparedLines[i] = new PreparedTextLine(baseline + i * lineHeight, glyphs, lineHeight);
        }
        return new PreparedTextLayout(fontSize, availableWidth, height, preparedLines);

        ShapedText Shape(string value) => TextProvider.ShapeResolved(value, shapingSize, face);
    }

    internal PreparedTextLayout PrepareSingleLine(string text, string? fontFamily, double fontSize,
        FontWeight weight = default, TextSpacing spacing = default)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(text);
        ValidateSpacing(spacing);
        if (!double.IsFinite(fontSize) || fontSize <= 0 || fontSize > MaximumFontSize)
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (text.Length > MaximumTextLength)
            throw new NotSupportedException("Prepared text exceeds the proof's length limit.");
        foreach (char c in text)
            if ((char.IsControl(c) && c is not ('\t' or '\r' or '\n' or '\f')) || c is '\u2028' or '\u2029')
                throw new NotSupportedException("Prepared text does not support control characters or Unicode line separators.");
        int shapingSize = checked((int)Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero));
        ShapedText shaped = TextProvider.Shape(text, shapingSize, fontFamily, weight);
        PreparedTextLine line = ApplySpacing(shaped, fontSize, spacing);
        double width = line.Glyphs.Sum(glyph => glyph.XAdvance);
        return new PreparedTextLayout(fontSize, width, line.LineHeight, [line]);
    }

    internal TextContentMetrics MeasureText(string text, string? fontFamily, double fontSize, bool wrap,
        FontWeight weight = default, object? fontFamilyRequestIdentity = null, bool includeBaseline = false,
        TextSpacing spacing = default)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(text);
        ValidateSpacing(spacing);
        if (!double.IsFinite(fontSize) || fontSize <= 0 || fontSize > MaximumFontSize)
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (text.Length > MaximumTextLength)
            throw new NotSupportedException("Measured text exceeds the proof's length limit.");
        if (!wrap)
        {
            foreach (char c in text)
                if ((char.IsControl(c) && c is not ('\t' or '\r' or '\n' or '\f')) || c is '\u2028' or '\u2029')
                    throw new NotSupportedException("Measured text does not support control characters or Unicode line separators.");
        }

        string collapsed = string.Empty;
        string[]? wrappedWords = wrap ? GetWrappedWords(text, "Measured text", out collapsed) : null;

        double size26 = Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(size26) || size26 < 1 || size26 > int.MaxValue)
            throw new NotSupportedException("The logical font size is outside the shaping range.");
        int shapingSize = (int)size26;
        if (!wrap)
        {
            if (text.Length == 0) return new TextContentMetrics(0, 0, 0);
            ShapedText shaped = TextProvider.Shape(text, shapingSize, fontFamily, weight);
            double width = GetTrackedAdvance(shaped, spacing.LetterSpacing);
            return new TextContentMetrics(width, width, LineHeight(shaped), includeBaseline ? Baseline(shaped) : null);
        }

        string[] words = wrappedWords!;
        if (words.Length == 0) return new TextContentMetrics(0, 0, 0);
        if (words.Length == 1)
        {
            ShapedText word = TextProvider.Shape(words[0], shapingSize, fontFamily, weight);
            double width = GetTrackedAdvance(word, spacing.LetterSpacing);
            return new TextContentMetrics(Math.Max(0, width), width, LineHeight(word), includeBaseline ? Baseline(word) : null);
        }
        double minContentWidth = 0;
        int face = TextProvider.ResolveFaceId(fontFamily, weight);
        foreach (string word in words)
            minContentWidth = Math.Max(minContentWidth, GetTrackedAdvance(TextProvider.ShapeResolved(word, shapingSize, face), spacing.LetterSpacing));
        ShapedText fullLine = TextProvider.ShapeResolved(collapsed, shapingSize, face);
        return new TextContentMetrics(minContentWidth, GetTrackedAdvance(fullLine, spacing.LetterSpacing), LineHeight(fullLine),
            includeBaseline ? Baseline(fullLine) : null);

        double LineHeight(ShapedText value)
        {
            return GetLineMetrics(value, spacing).Height;
        }

        TextBaselineMetrics Baseline(ShapedText value)
        {
            TextLineMetrics lineMetrics = GetLineMetrics(value, spacing);
            double lineHeight = lineMetrics.Height;
            double halfLeading = (lineHeight - (value.Ascender - value.Descender + value.LineGap)) / 2d;
            double topBaseline = value.Ascender + halfLeading;
            double centeredBaseline = topBaseline + value.LineGap / 2d;
            if (!double.IsFinite(topBaseline) || Math.Abs(topBaseline) > MaximumLogicalValue ||
                !double.IsFinite(centeredBaseline) || Math.Abs(centeredBaseline) > MaximumLogicalValue)
                throw new NotSupportedException("The bundled font returned an invalid text baseline.");
            return new TextBaselineMetrics(topBaseline, centeredBaseline, lineHeight);
        }
    }

    private static string[] GetWrappedWords(string text, string operation, out string collapsed)
    {
        ValidateWrappedText(text, operation);
        string[] words = text.Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries);
        collapsed = string.Join(' ', words);
        ValidateWrappedText(collapsed, operation);
        return words;
    }

    private static void ValidateWrappedText(string text, string operation)
    {
        foreach (char c in text)
        {
            if ((char.IsControl(c) && c is not ('\t' or '\r' or '\n' or '\f')) || c is '\u2028' or '\u2029')
                throw new NotSupportedException($"{operation} does not support control characters or Unicode line separators.");
        }

        int offset = 0;
        while (offset < text.Length)
        {
            int length = System.Globalization.StringInfo.GetNextTextElementLength(text, offset);
            bool hasSeparator = false;
            bool hasOther = false;
            for (int i = offset; i < offset + length; i++)
            {
                if (text[i] is ' ' or '\t' or '\r' or '\n' or '\f') hasSeparator = true;
                else hasOther = true;
            }
            if (hasSeparator && hasOther)
                throw new NotSupportedException($"{operation} cannot mix an ASCII separator with other characters in one grapheme.");
            offset += length;
        }
    }

    private PreparedInlineTextLayout BuildMixedNoWrap(IReadOnlyList<InlineTextRun> runs, string? fontFamily,
        double fontSize, double availableWidth, TextAlignment alignment, FontWeight parentWeight = default,
        TextSpacing parentSpacing = default)
    {
        ArgumentNullException.ThrowIfNull(runs);
        if (!double.IsFinite(fontSize) || fontSize <= 0 || fontSize > MaximumFontSize)
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (!double.IsFinite(availableWidth) || availableWidth < 0 || availableWidth > MaximumLogicalValue)
            throw new ArgumentOutOfRangeException(nameof(availableWidth));

        var styles = new Dictionary<int, (string? Family, double Size, FontWeight Weight)> { [0] = (fontFamily, fontSize, parentWeight) };
        var spacingBySlot = new Dictionary<int, TextSpacing> { [0] = parentSpacing };
        var resolvedFaces = new Dictionary<(string? Family, FontWeight Weight), int>();
        int ResolveFace(string? family, FontWeight weight)
        {
            var key = (family, weight);
            if (!resolvedFaces.TryGetValue(key, out int face))
                resolvedFaces.Add(key, face = TextProvider.ResolveFaceId(family, weight));
            return face;
        }
        var resolvedMetrics = new Dictionary<(int Face, double Size), ShapedText>();
        var active = new List<InlineTextRun>();
        var segments = new List<MixedSegment>();
        var current = new MixedSegment();
        int sourceLength = 0;
        List<InlineTextRun> activeForSuccessor = [];
        bool afterBreak = false;

        void AddStyle(InlineTextRun run)
        {
            if (run.OwnerSlot < 0) throw new InvalidOperationException("Inline text owner slots must be non-negative.");
            styles[run.OwnerSlot] = (run.FontFamily, run.FontSize, run.Weight);
            spacingBySlot[run.OwnerSlot] = run.Spacing;
            current.Members.Add(run.OwnerSlot);
            foreach (int ancestor in run.Ancestors ?? Array.Empty<int>()) current.Members.Add(ancestor);
        }

        foreach (InlineTextRun run in runs)
        {
            InlineRunKind kind = run.ForcedBreak ? InlineRunKind.ForcedBreak : run.Kind;
            if (kind == InlineRunKind.ScopeEnter)
            {
                AddStyle(run);
                if (afterBreak && current.Raw.Count == 0 && !current.OpensAfterBreak)
                {
                    current.OpensAfterBreak = true;
                    current.ScopesToResume = activeForSuccessor.ToArray();
                }
                active.Add(run);
            }
            else if (kind == InlineRunKind.ScopeExit)
            {
                if (!afterBreak || current.OpensAfterBreak) AddStyle(run);
                else activeForSuccessor.RemoveAll(scope => scope.OwnerSlot == run.OwnerSlot);
                int index = active.FindLastIndex(scope => scope.OwnerSlot == run.OwnerSlot);
                if (index >= 0) active.RemoveAt(index);
            }
            else if (kind == InlineRunKind.ForcedBreak)
            {
                AddStyle(run);
                foreach (InlineTextRun scope in active) current.Members.Add(scope.OwnerSlot);
                current.Break = run;
                segments.Add(current);
                current = new MixedSegment();
                activeForSuccessor = active.ToList();
                afterBreak = true;
            }
            else
            {
                bool hasRetained = run.Text.Any(c => c is not (' ' or '\t' or '\r' or '\n' or '\f'));
                if (!afterBreak || hasRetained)
                {
                    AddStyle(run);
                    foreach (InlineTextRun scope in active) current.Members.Add(scope.OwnerSlot);
                }
                foreach (char c in run.Text)
                {
                    if (++sourceLength > MaximumTextLength) throw new NotSupportedException("Inline paragraph exceeds the proof's source length limit.");
                    if ((char.IsControl(c) && c is not ('\t' or '\r' or '\n' or '\f')) || c is '\u2028' or '\u2029')
                        throw new NotSupportedException("Inline text does not support control characters or Unicode line separators.");
                    current.Raw.Add(c);
                    current.RawOwners.Add(run.OwnerSlot);
                }
                if (hasRetained) afterBreak = false;
            }
        }
        if (current.Raw.Count != 0) segments.Add(current);

        var normalizedSegments = new List<(MixedSegment Segment, string Text, List<int> Owners)>();
        var fragments = new Dictionary<int, List<LogicalBounds>>();
        var backgrounds = new Dictionary<int, List<LogicalBounds>>();
        var ownerAncestors = BuildOwnerAncestors(runs);
        foreach (MixedSegment segment in segments)
        {
            string rawText = new(segment.Raw.ToArray());
            if (rawText.Length != 0) ValidateInlineSegment(rawText, segment.RawOwners, "raw");
            var chars = new List<char>();
            var owners = new List<int>();
            bool pendingSpace = false;
            int spaceOwner = 0;
            bool hasContent = false;
            for (int i = 0; i < segment.Raw.Count; i++)
            {
                char c = segment.Raw[i];
                if (c is ' ' or '\t' or '\r' or '\n' or '\f')
                {
                    if (hasContent && !pendingSpace)
                    {
                        pendingSpace = true;
                        spaceOwner = segment.RawOwners[i];
                    }
                    continue;
                }
                if (pendingSpace)
                {
                    chars.Add(' '); owners.Add(spaceOwner);
                    pendingSpace = false;
                }
                chars.Add(c); owners.Add(segment.RawOwners[i]);
                hasContent = true;
            }
            string lineText = new(chars.ToArray());
            if (lineText.Length != 0) ValidateInlineSegment(lineText, owners, "collapsed");
            bool emitted = lineText.Length != 0 || segment.Break.HasValue;
            if (!emitted) continue;

            if (segment.OpensAfterBreak && lineText.Length != 0)
                foreach (InlineTextRun scope in segment.ScopesToResume) segment.Members.Add(scope.OwnerSlot);
            if (segment.Break is { } forcedBreak)
            {
                segment.Members.Add(forcedBreak.OwnerSlot);
                foreach (int ancestor in forcedBreak.Ancestors ?? Array.Empty<int>()) segment.Members.Add(ancestor);
            }
            for (int i = 0; i < owners.Count; i++) segment.Members.Add(owners[i]);
            normalizedSegments.Add((segment, lineText, owners));
        }

        double parentSize26 = Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(parentSize26) || parentSize26 < 1 || parentSize26 > int.MaxValue)
            throw new NotSupportedException("The logical font size is outside the shaping range.");
        foreach (int slot in normalizedSegments.SelectMany(normalized => normalized.Segment.Members).Distinct())
        {
            if (!styles.TryGetValue(slot, out var style)) style = (fontFamily, fontSize, FontWeight.Normal);
            if (!double.IsFinite(style.Size) || style.Size <= 0 || style.Size > MaximumFontSize)
                throw new NotSupportedException("Inline font size must be finite, positive and no greater than 256 logical pixels.");
            double size26 = Math.Round(style.Size * 64d, MidpointRounding.AwayFromZero);
            if (!double.IsFinite(size26) || size26 < 1 || size26 > int.MaxValue)
                throw new NotSupportedException("The logical font size is outside the shaping range.");
        }
        if (normalizedSegments.Count != 0)
        {
            int parentFace = ResolveFace(fontFamily, parentWeight);
            bool canonicalHomogeneous = true;
            foreach (var normalized in normalizedSegments)
            {
                foreach (int slot in normalized.Segment.Members)
                {
                    if (!styles.TryGetValue(slot, out var style)) style = (fontFamily, fontSize, parentWeight);
                    if (style.Size != fontSize || ResolveFace(style.Family, style.Weight) != parentFace ||
                        !spacingBySlot.TryGetValue(slot, out TextSpacing slotSpacing) || slotSpacing != parentSpacing)
                    {
                        canonicalHomogeneous = false;
                        break;
                    }
                }
                if (!canonicalHomogeneous) break;
            }
            if (canonicalHomogeneous)
                return PrepareInlineCore(runs, fontFamily, fontSize, availableWidth, alignment, WhiteSpaceMode.NoWrap, false,
                    parentFace, parentWeight, parentSpacing);
        }
        var lines = new List<PreparedTextLine>();
        double totalHeight = 0, maxWidth = 0;
        foreach (var normalized in normalizedSegments)
        {
            MixedSegment segment = normalized.Segment;
            string lineText = normalized.Text;
            List<int> owners = normalized.Owners;

            var metricBySlot = new Dictionary<int, (int Face, double Size, FontWeight Weight, ShapedText Metrics)>();
            (int Face, double Size, FontWeight Weight, ShapedText Metrics) Metric(int slot)
            {
                if (metricBySlot.TryGetValue(slot, out var found)) return found;
                if (!styles.TryGetValue(slot, out var style)) style = (fontFamily, fontSize, FontWeight.Normal);
                double size26 = Math.Round(style.Size * 64d, MidpointRounding.AwayFromZero);
                int face = ResolveFace(style.Family, style.Weight);
                if (!resolvedMetrics.TryGetValue((face, style.Size), out ShapedText? metrics))
                    resolvedMetrics.Add((face, style.Size), metrics = TextProvider.ShapeResolved(string.Empty, (int)size26, face));
                found = (face, style.Size, style.Weight, metrics);
                metricBySlot.Add(slot, found);
                return found;
            }

            var parent = Metric(0);
            TextLineMetrics parentLine = GetLineMetrics(parent.Metrics, parentSpacing);
            double above = parentLine.Above;
            double below = parentLine.Below;
            foreach (int slot in segment.Members)
            {
                var item = Metric(slot);
                TextSpacing slotSpacing = spacingBySlot.TryGetValue(slot, out TextSpacing foundSpacing) ? foundSpacing : parentSpacing;
                TextLineMetrics slotLine = GetLineMetrics(item.Metrics, slotSpacing);
                above = Math.Max(above, slotLine.Above);
                below = Math.Max(below, slotLine.Below);
            }
            double lineHeight = above + below;
            if (!double.IsFinite(lineHeight) || lineHeight < 0 || lineHeight > MaximumLogicalValue || !double.IsFinite(above))
                throw new NotSupportedException("The selected font returned invalid line metrics.");

            var output = new List<PreparedGlyph>();
            double x = 0;
            int rangeStart = 0;
            while (rangeStart < lineText.Length)
            {
                var first = Metric(owners[rangeStart]);
                int rangeEnd = rangeStart + 1;
                while (rangeEnd < lineText.Length)
                {
                    var candidate = Metric(owners[rangeEnd]);
                    if (candidate.Face != first.Face || candidate.Size != first.Size || candidate.Weight != first.Weight) break;
                    rangeEnd++;
                }
                string rangeText = lineText[rangeStart..rangeEnd];
                ShapedText shaped = TextProvider.ShapeResolved(rangeText,
                    checked((int)Math.Round(first.Size * 64d, MidpointRounding.AwayFromZero)), first.Face);
                int[] clusterStarts = shaped.Glyphs.Select(glyph => glyph.Cluster).Distinct().Order().ToArray();
                var clusterEnds = new Dictionary<int, int>();
                for (int i = 0; i < clusterStarts.Length; i++)
                    clusterEnds.Add(clusterStarts[i], i + 1 < clusterStarts.Length ? clusterStarts[i + 1] : rangeText.Length);
                foreach (ShapedGlyph glyph in shaped.Glyphs)
                {
                    if (glyph.Cluster < 0 || glyph.Cluster >= rangeText.Length || !clusterEnds.TryGetValue(glyph.Cluster, out int clusterEnd) || clusterEnd <= glyph.Cluster)
                        throw new NotSupportedException("The bundled shaper returned an invalid source cluster.");
                    int localStart = rangeStart + glyph.Cluster;
                    int slot = owners[localStart];
                    for (int i = glyph.Cluster + 1; i < clusterEnd; i++)
                        if (owners[rangeStart + i] != slot)
                            throw new NotSupportedException("An inline colour-owner boundary falls inside a final shaping cluster.");
                    output.Add(new PreparedGlyph(glyph.Index, glyph.XAdvance, glyph.YAdvance, glyph.XOffset, glyph.YOffset,
                        rangeStart + glyph.Cluster, slot, glyph.FaceId, first.Size));
                    x += glyph.XAdvance;
                }
                rangeStart = rangeEnd;
            }
            if (ApplyInlineClusterSpacing(output, spacingBySlot) != 0)
                x = output.Sum(glyph => glyph.XAdvance);
            List<(int Slot, double X, double Width)> ownerRanges = GetOwnerRanges(output);
            if (!double.IsFinite(x) || x < 0 || x > MaximumLogicalValue)
                throw new NotSupportedException("Prepared inline text exceeds the proof's logical layout limits.");
            double freeWidth = Math.Max(0, availableWidth - x);
            double offset = alignment switch
            {
                TextAlignment.Left => 0,
                TextAlignment.Center => freeWidth / 2,
                TextAlignment.Right => freeWidth,
                _ => throw new ArgumentOutOfRangeException(nameof(alignment))
            };
            for (int i = 0; i < output.Count; i++) output[i] = output[i] with { XOffset = output[i].XOffset + offset };
            foreach (var range in ownerRanges)
            {
                if (range.Width <= 0) continue;
                AddFragment(range.Slot, range.X + offset, range.Width, totalHeight, lineHeight);
            }
            AddBackgroundLine(backgrounds, ownerRanges, ownerAncestors, totalHeight + above, slot =>
            {
                var metric = Metric(slot).Metrics;
                return (metric.Ascender + metric.LineGap / 2d, -metric.Descender + metric.LineGap / 2d);
            }, offset);
            if (segment.Break is { } breakRun) fragments.TryAdd(breakRun.OwnerSlot, []);
            lines.Add(new PreparedTextLine(totalHeight + above, output, lineHeight));
            totalHeight += lineHeight;
            maxWidth = Math.Max(maxWidth, x);
            if (!double.IsFinite(totalHeight) || totalHeight > MaximumLogicalValue)
                throw new NotSupportedException("Prepared inline text exceeds the proof's logical layout limits.");
        }

        return new PreparedInlineTextLayout(new PreparedTextLayout(fontSize, availableWidth, totalHeight, lines),
            fragments.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<LogicalBounds>)pair.Value),
            backgrounds.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<LogicalBounds>)pair.Value));

        void AddFragment(int slot, double x, double width, double y, double height)
        {
            if (!fragments.TryGetValue(slot, out var values)) fragments.Add(slot, values = []);
            values.Add(new LogicalBounds(x, y, width, height));
        }
    }

    private PreparedInlineTextLayout? BuildMixedNormal(IReadOnlyList<InlineTextRun> runs, string? fontFamily,
        double fontSize, double availableWidth, TextAlignment alignment,
        out InlineTextIntrinsicWidths intrinsicWidths, bool intrinsicOnly = false, FontWeight parentWeight = default,
        TextSpacing parentSpacing = default)
    {
        intrinsicWidths = default;
        ArgumentNullException.ThrowIfNull(runs);
        if (!double.IsFinite(fontSize) || fontSize <= 0 || fontSize > MaximumFontSize) throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (!double.IsFinite(availableWidth) || availableWidth < 0 || availableWidth > MaximumLogicalValue) throw new ArgumentOutOfRangeException(nameof(availableWidth));
        var styles = new Dictionary<int, (string? Family, double Size, FontWeight Weight)> { [0] = (fontFamily, fontSize, parentWeight) };
        var spacingBySlot = new Dictionary<int, TextSpacing> { [0] = parentSpacing };
        var anywhereOwners = runs.Where(run => run.OverflowWrap == OverflowWrapMode.Anywhere).Select(run => run.OwnerSlot).ToHashSet();
        var ancestry = new Dictionary<int, IReadOnlyList<int>>();
        void Remember(InlineTextRun run)
        {
            styles[run.OwnerSlot] = (run.FontFamily, run.FontSize, run.Weight);
            spacingBySlot[run.OwnerSlot] = run.Spacing;
            ancestry[run.OwnerSlot] = run.Ancestors ?? Array.Empty<int>();
        }
        void AddMember(HashSet<int> members, int slot)
        {
            members.Add(slot);
            if (ancestry.TryGetValue(slot, out var parents)) foreach (int parent in parents) members.Add(parent);
        }
        var faces = new Dictionary<(string? Family, FontWeight Weight), int>();
        int Face(string? family, FontWeight weight)
        {
            var key = (family, weight);
            if (!faces.TryGetValue(key, out int face)) faces.Add(key, face = TextProvider.ResolveFaceId(family, weight));
            return face;
        }
        var segments = new List<NormalSegment>();
        var segment = new NormalSegment();
        NormalSegment? justBroken = null;
        var active = new List<InlineTextRun>();
        var forcedRaw = new List<char>();
        var forcedRawOwners = new List<int>();
        int sourceLength = 0;
        bool afterBreak = false;
        foreach (InlineTextRun run in runs)
        {
            InlineRunKind kind = run.ForcedBreak ? InlineRunKind.ForcedBreak : run.Kind;
            if (kind == InlineRunKind.ScopeEnter)
            {
                if (afterBreak) { segment = new NormalSegment { InitialScopes = active.ToArray() }; afterBreak = false; justBroken = null; }
                if (run.OwnerSlot < 0) throw new InvalidOperationException("Inline text owner slots must be non-negative.");
                Remember(run);
                segment.Events.Add(new NormalEvent(kind, run, segment.AtomCount++));
                active.Add(run);
            }
            else if (kind == InlineRunKind.ScopeExit)
            {
                NormalSegment target = afterBreak && justBroken is not null ? justBroken : segment;
                target.Events.Add(new NormalEvent(kind, run, target.AtomCount++));
                int index = active.FindLastIndex(scope => scope.OwnerSlot == run.OwnerSlot);
                if (index >= 0) active.RemoveAt(index);
            }
            else if (kind == InlineRunKind.ForcedBreak)
            {
                if (forcedRaw.Count != 0) ValidateInlineSegment(new string(forcedRaw.ToArray()), forcedRawOwners, "raw");
                forcedRaw.Clear(); forcedRawOwners.Clear();
                if (run.OwnerSlot < 0) throw new InvalidOperationException("Inline text owner slots must be non-negative.");
                Remember(run);
                segment.Break = run;
                segment.Events.Add(new NormalEvent(kind, run, segment.AtomCount++));
                segments.Add(segment);
                justBroken = segment;
                segment = new NormalSegment();
                afterBreak = true;
            }
            else
            {
                bool hasRetained = run.Text.Any(c => c is not (' ' or '\t' or '\r' or '\n' or '\f'));
                if (afterBreak && hasRetained) { segment = new NormalSegment { InitialScopes = active.ToArray() }; afterBreak = false; justBroken = null; }
                NormalSegment target = afterBreak && justBroken is not null ? justBroken : segment;
                if (run.OwnerSlot < 0) throw new InvalidOperationException("Inline text owner slots must be non-negative.");
                Remember(run);
                foreach (char c in run.Text)
                {
                    if (++sourceLength > MaximumTextLength) throw new NotSupportedException("Inline paragraph exceeds the proof's source length limit.");
                    if ((char.IsControl(c) && c is not ('\t' or '\r' or '\n' or '\f')) || c is '\u2028' or '\u2029')
                        throw new NotSupportedException("Inline text does not support control characters or Unicode line separators.");
                    forcedRaw.Add(c); forcedRawOwners.Add(run.OwnerSlot);
                    target.Raw.Add(c); target.RawOwners.Add(run.OwnerSlot); target.RawPositions.Add(target.AtomCount++);
                }
            }
        }
        if (forcedRaw.Count != 0) ValidateInlineSegment(new string(forcedRaw.ToArray()), forcedRawOwners, "raw");
        if (segment.Raw.Count != 0 || segment.Events.Count != 0) segments.Add(segment);

        double parent26 = Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(parent26) || parent26 < 1 || parent26 > int.MaxValue) throw new NotSupportedException("The logical font size is outside the shaping range.");
        var outputLines = new List<PreparedTextLine>();
        var fragments = new Dictionary<int, List<LogicalBounds>>();
        var backgrounds = new Dictionary<int, List<LogicalBounds>>();
        var ownerAncestors = BuildOwnerAncestors(runs);
        var metricCache = new Dictionary<(int Face, double Size), ShapedText>();
        double maxUnbreakableWord = 0, maxForcedSegment = 0;
        double totalHeight = 0;

        foreach (NormalSegment source in segments)
        {
            var chars = new List<NormalChar>();
            bool pending = false, hasContent = false;
            int pendingOwner = 0, pendingPosition = 0;
            for (int i = 0; i < source.Raw.Count; i++)
            {
                char c = source.Raw[i];
                if (c is ' ' or '\t' or '\r' or '\n' or '\f')
                {
                    if (hasContent && !pending) { pending = true; pendingOwner = source.RawOwners[i]; pendingPosition = source.RawPositions[i]; }
                    continue;
                }
                if (pending) { chars.Add(new NormalChar(' ', pendingOwner, pendingPosition)); pending = false; }
                chars.Add(new NormalChar(c, source.RawOwners[i], source.RawPositions[i])); hasContent = true;
            }
            string collapsed = new(chars.Select(item => item.Value).ToArray());
            if (collapsed.Length != 0) ValidateInlineSegment(collapsed, chars.Select(item => item.Owner).ToArray(), "collapsed");
            bool emitted = collapsed.Length != 0 || source.Break.HasValue;
            if (!emitted) continue;

            foreach (int slot in chars.Select(item => item.Owner).Concat(source.Events.Select(item => item.Run.OwnerSlot))
                .Concat(source.InitialScopes.Select(scope => scope.OwnerSlot)).Distinct())
            {
                if (!styles.TryGetValue(slot, out var style)) style = (fontFamily, fontSize, FontWeight.Normal);
                if (!double.IsFinite(style.Size) || style.Size <= 0 || style.Size > MaximumFontSize)
                    throw new NotSupportedException("Inline font size must be finite, positive and no greater than 256 logical pixels.");
                double size26 = Math.Round(style.Size * 64d, MidpointRounding.AwayFromZero);
                if (!double.IsFinite(size26) || size26 < 1 || size26 > int.MaxValue) throw new NotSupportedException("The logical font size is outside the shaping range.");
            }

            List<(int Start, int End, int Face, double Size, ShapedText Shape)> ShapeRange(int start, int end)
            {
                var shapedRanges = new List<(int Start, int End, int Face, double Size, ShapedText Shape)>();
                if (start >= end) return shapedRanges;
                int rangeStart = start;
                while (rangeStart < end)
                {
                    var style = styles.TryGetValue(chars[rangeStart].Owner, out var value) ? value : (fontFamily, fontSize, FontWeight.Normal);
                    int face = Face(style.Item1, style.Item3);
                    int rangeEnd = rangeStart + 1;
                    while (rangeEnd < end)
                    {
                        var next = styles.TryGetValue(chars[rangeEnd].Owner, out var nextStyle) ? nextStyle : (fontFamily, fontSize, FontWeight.Normal);
                        if (Face(next.Item1, next.Item3) != face || next.Item2 != style.Item2) break;
                        rangeEnd++;
                    }
                    string text = new(chars.Skip(rangeStart).Take(rangeEnd - rangeStart).Select(item => item.Value).ToArray());
                    int shapingSize = checked((int)Math.Round(style.Item2 * 64d, MidpointRounding.AwayFromZero));
                    ShapedText shaped = TextProvider.ShapeResolved(text, shapingSize, face);
                    shapedRanges.Add((rangeStart, rangeEnd, face, style.Item2, shaped));
                    rangeStart = rangeEnd;
                }
                return shapedRanges;
            }
            double Advance(int start, int end)
            {
                if (spacingBySlot.Values.All(value => value.LetterSpacing == 0))
                {
                    double untracked = 0;
                    foreach (var range in ShapeRange(start, end))
                        foreach (ShapedGlyph glyph in range.Shape.Glyphs) untracked += glyph.XAdvance;
                    return untracked;
                }
                var glyphs = new List<PreparedGlyph>();
                foreach (var range in ShapeRange(start, end))
                {
                    foreach (ShapedGlyph glyph in range.Shape.Glyphs)
                        glyphs.Add(new PreparedGlyph(glyph.Index, glyph.XAdvance, glyph.YAdvance, glyph.XOffset, glyph.YOffset,
                            range.Start + glyph.Cluster, chars[range.Start + glyph.Cluster].Owner, glyph.FaceId, range.Size));
                }
                double total = GetInlineTrackedAdvance(glyphs, spacingBySlot);
                if (!double.IsFinite(total) || total < 0) throw new NotSupportedException("The bundled font returned an invalid line advance.");
                return total;
            }

            InlineWrapShape? wrapShape = anywhereOwners.Count == 0 ? null : new InlineWrapShape(TextProvider, collapsed, i =>
            {
                int owner = chars[i].Owner;
                var style = styles[owner];
                return new(owner, Face(style.Family, style.Weight), style.Size,
                    anywhereOwners.Contains(owner) ? OverflowWrapMode.Anywhere : OverflowWrapMode.Normal);
            }, i => spacingBySlot.TryGetValue(chars[i].Owner, out TextSpacing foundSpacing)
                ? foundSpacing.LetterSpacing : parentSpacing.LetterSpacing);

            if (intrinsicOnly)
            {
                double forcedAdvance;
                if (wrapShape is not null)
                {
                    var forcedGlyphs = wrapShape.LineGlyphs(0, chars.Count).ToList();
                    forcedAdvance = GetInlineTrackedAdvance(forcedGlyphs, spacingBySlot);
                }
                else forcedAdvance = Advance(0, chars.Count);
                if (forcedAdvance > MaximumLogicalValue) throw new NotSupportedException("Prepared inline text exceeds the proof's logical layout limits.");
                maxForcedSegment = Math.Max(maxForcedSegment, forcedAdvance);
                if (wrapShape is not null)
                    maxUnbreakableWord = Math.Max(maxUnbreakableWord, wrapShape.MinContentWidth);
                else
                {
                    int wordCursor = 0;
                    for (int i = 0; i <= chars.Count; i++)
                    {
                        if (i < chars.Count && chars[i].Value != ' ') continue;
                        if (i > wordCursor)
                        {
                            double wordAdvance = Advance(wordCursor, i);
                            if (wordAdvance > MaximumLogicalValue) throw new NotSupportedException("Prepared inline text exceeds the proof's logical layout limits.");
                            maxUnbreakableWord = Math.Max(maxUnbreakableWord, wordAdvance);
                        }
                        wordCursor = i + 1;
                    }
                }
                var participants = new HashSet<int> { 0 };
                foreach (NormalEvent ev in source.Events)
                    if (ev.Kind is InlineRunKind.ScopeEnter or InlineRunKind.ScopeExit or InlineRunKind.ForcedBreak)
                        AddMember(participants, ev.Run.OwnerSlot);
                foreach (InlineTextRun scope in source.InitialScopes) AddMember(participants, scope.OwnerSlot);
                foreach (NormalChar item in chars) AddMember(participants, item.Owner);
                var parentMetric = TextProvider.ShapeResolved(string.Empty,
                    checked((int)Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero)), Face(fontFamily, parentWeight));
                TextLineMetrics parentStrut = GetLineMetrics(parentMetric, parentSpacing);
                double above = parentStrut.Above;
                double below = parentStrut.Below;
                foreach (int slot in participants)
                {
                    if (!styles.TryGetValue(slot, out var style)) style = (fontFamily, fontSize, FontWeight.Normal);
                    var metric = TextProvider.ShapeResolved(string.Empty,
                        checked((int)Math.Round(style.Size * 64d, MidpointRounding.AwayFromZero)), Face(style.Family, style.Weight));
                    TextSpacing slotSpacing = spacingBySlot.TryGetValue(slot, out TextSpacing foundSpacing) ? foundSpacing : parentSpacing;
                    TextLineMetrics slotStrut = GetLineMetrics(metric, slotSpacing);
                    above = Math.Max(above, slotStrut.Above);
                    below = Math.Max(below, slotStrut.Below);
                }
                double strut = above + below;
                if (!double.IsFinite(strut) || strut < 0 || strut > MaximumLogicalValue)
                    throw new NotSupportedException("The selected font returned invalid line metrics.");
                continue;
            }

            var lineRanges = new List<(int Start, int End, int SliceStart, int SliceEnd)>();
            if (wrapShape is not null)
            {
                int sliceStart = 0;
                foreach (var (start, end) in wrapShape.Lines(availableWidth, preserveSpaces: false))
                {
                    int cut = source.AtomCount;
                    if (end < chars.Count)
                    {
                        bool dropsSpace = chars[end].Value == ' ';
                        cut = FindNormalSliceCut(source.Events, chars[dropsSpace ? end : end - 1].Position,
                            chars[dropsSpace ? end + 1 : end].Position);
                    }
                    lineRanges.Add((start, end, sliceStart, cut));
                    sliceStart = cut;
                }
            }
            else if (chars.Count != 0)
            {
                var words = new List<(int Start, int End)>();
                int wordStart = 0;
                for (int i = 0; i <= chars.Count; i++)
                {
                    if (i < chars.Count && chars[i].Value != ' ') continue;
                    if (i > wordStart) words.Add((wordStart, i));
                    wordStart = i + 1;
                }
                int firstWord = 0, sliceStart = 0;
                while (firstWord < words.Count)
                {
                    int lastWord = firstWord;
                    for (int candidateWord = firstWord + 1; candidateWord < words.Count; candidateWord++)
                    {
                        if (Advance(words[firstWord].Start, words[candidateWord].End) > availableWidth) break;
                        lastWord = candidateWord;
                    }
                    int textEnd = words[lastWord].End;
                    if (lastWord == words.Count - 1)
                    {
                        lineRanges.Add((words[firstWord].Start, textEnd, sliceStart, source.AtomCount));
                        break;
                    }
                    int separatorIndex = textEnd;
                    int nextStart = words[lastWord + 1].Start;
                    int cut = FindNormalSliceCut(source.Events, chars[separatorIndex].Position, chars[nextStart].Position);
                    lineRanges.Add((words[firstWord].Start, textEnd, sliceStart, cut));
                    firstWord = lastWord + 1;
                    sliceStart = cut;
                }
            }
            if (lineRanges.Count == 0 && source.Break.HasValue) lineRanges.Add((0, 0, 0, source.AtomCount));
            foreach (var line in lineRanges)
            {
                var members = new HashSet<int> { 0 };
                var open = new List<int>();
                open.AddRange(source.InitialScopes.Select(scope => scope.OwnerSlot));
                foreach (NormalEvent ev in source.Events.Where(ev => ev.Position < line.SliceStart).OrderBy(ev => ev.Position))
                {
                    if (ev.Kind == InlineRunKind.ScopeEnter) open.Add(ev.Run.OwnerSlot);
                    else if (ev.Kind == InlineRunKind.ScopeExit) open.Remove(ev.Run.OwnerSlot);
                }
                foreach (int slot in open) AddMember(members, slot);
                foreach (NormalEvent ev in source.Events)
                {
                    if (ev.Position < line.SliceStart || ev.Position >= line.SliceEnd) continue;
                    if (ev.Kind == InlineRunKind.ScopeEnter) open.Add(ev.Run.OwnerSlot);
                    else if (ev.Kind == InlineRunKind.ScopeExit) open.Remove(ev.Run.OwnerSlot);
                    if (ev.Kind is InlineRunKind.ScopeEnter or InlineRunKind.ScopeExit)
                        AddMember(members, ev.Run.OwnerSlot);
                }
                foreach (int owner in open) AddMember(members, owner);
                for (int i = line.Start; i < line.End; i++)
                    AddMember(members, chars[i].Owner);
                if (line.SliceEnd == source.AtomCount && source.Break is { } forced)
                {
                    AddMember(members, forced.OwnerSlot);
                }
                for (int i = 0; i < chars.Count; i++)
                    if (chars[i].Value == ' ' && chars[i].Position >= line.SliceStart && chars[i].Position < line.SliceEnd)
                        AddMember(members, chars[i].Owner);
                ShapedText Metric(int slot)
                {
                    if (!styles.TryGetValue(slot, out var style)) style = (fontFamily, fontSize, FontWeight.Normal);
                    var key = (Face(style.Family, style.Weight), style.Size);
                    if (!metricCache.TryGetValue(key, out ShapedText? metric)) metricCache.Add(key, metric = TextProvider.ShapeResolved(string.Empty, checked((int)Math.Round(style.Size * 64d, MidpointRounding.AwayFromZero)), key.Item1));
                    return metric;
                }
                var parentMetric = Metric(0);
                TextLineMetrics parentStrut = GetLineMetrics(parentMetric, parentSpacing);
                double above = parentStrut.Above;
                double below = parentStrut.Below;
                foreach (int slot in members)
                {
                    ShapedText m = Metric(slot);
                    TextSpacing slotSpacing = spacingBySlot.TryGetValue(slot, out TextSpacing foundSpacing) ? foundSpacing : parentSpacing;
                    TextLineMetrics strut = GetLineMetrics(m, slotSpacing);
                    above = Math.Max(above, strut.Above);
                    below = Math.Max(below, strut.Below);
                }
                double lineHeight = above + below;
                if (!double.IsFinite(lineHeight) || lineHeight < 0 || lineHeight > MaximumLogicalValue) throw new NotSupportedException("The selected font returned invalid line metrics.");
                IEnumerable<PreparedGlyph> ShapeLine()
                {
                    foreach (var range in ShapeRange(line.Start, line.End))
                    {
                        var glyphs = range.Shape.Glyphs;
                        int[] clusters = glyphs.Select(g => g.Cluster).Distinct().Order().Append(range.End - range.Start).ToArray();
                        foreach (var glyph in glyphs)
                        {
                            if ((uint)glyph.Cluster >= (uint)(range.End - range.Start))
                                throw new NotSupportedException("The bundled shaper returned an invalid source cluster.");
                            int start = range.Start + glyph.Cluster;
                            int end = range.Start + clusters[Array.BinarySearch(clusters, glyph.Cluster) + 1];
                            int owner = chars[start].Owner;
                            for (int j = start + 1; j < end; j++)
                                if (chars[j].Owner != owner) throw new NotSupportedException("An inline colour-owner boundary falls inside a final shaping cluster.");
                            yield return new PreparedGlyph(glyph.Index, glyph.XAdvance, glyph.YAdvance, glyph.XOffset, glyph.YOffset,
                                start - line.Start, owner, glyph.FaceId, range.Size);
                        }
                    }
                }
                var glyphs = (wrapShape?.LineGlyphs(line.Start, line.End) ?? ShapeLine()).ToList();
                double x = GetInlineTrackedAdvance(glyphs, spacingBySlot);
                List<(int Slot, double X, double Width)> ownerRanges = GetOwnerRanges(glyphs);
                if (!double.IsFinite(x) || x > MaximumLogicalValue) throw new NotSupportedException("Prepared inline text exceeds the proof's logical layout limits.");
                double free = Math.Max(0, availableWidth - x);
                double offset = alignment switch { TextAlignment.Left => 0, TextAlignment.Center => free / 2, TextAlignment.Right => free, _ => throw new ArgumentOutOfRangeException(nameof(alignment)) };
                if (offset != 0) for (int i = 0; i < glyphs.Count; i++) glyphs[i] = glyphs[i] with { XOffset = glyphs[i].XOffset + offset };
                foreach (var owner in ownerRanges) if (owner.Width > 0) AddFragment(owner.Slot, owner.X + offset, owner.Width, totalHeight, lineHeight);
                AddBackgroundLine(backgrounds, ownerRanges, ownerAncestors, totalHeight + above, slot =>
                {
                    ShapedText metric = Metric(slot);
                    return (metric.Ascender + metric.LineGap / 2d, -metric.Descender + metric.LineGap / 2d);
                }, offset);
                if (line.SliceEnd == source.AtomCount && source.Break is { } breakRun) fragments.TryAdd(breakRun.OwnerSlot, []);
                outputLines.Add(new PreparedTextLine(totalHeight + above, glyphs, lineHeight));
                totalHeight += lineHeight;
                if (!double.IsFinite(totalHeight) || totalHeight > MaximumLogicalValue) throw new NotSupportedException("Prepared inline text exceeds the proof's logical layout limits.");
            }
        }
        if (intrinsicOnly)
        {
            intrinsicWidths = new InlineTextIntrinsicWidths(maxUnbreakableWord, maxForcedSegment);
            return null;
        }
        return new PreparedInlineTextLayout(new PreparedTextLayout(fontSize, availableWidth, totalHeight, outputLines),
            fragments.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<LogicalBounds>)pair.Value),
            backgrounds.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<LogicalBounds>)pair.Value));

        int FindNormalSliceCut(IReadOnlyList<NormalEvent> events, int separator, int nextWord)
        {
            var pendingScopes = new List<(int Owner, int Position)>();
            foreach (NormalEvent ev in events.Where(ev => ev.Position > separator && ev.Position <= nextWord).OrderBy(ev => ev.Position))
            {
                if (ev.Kind == InlineRunKind.ScopeEnter) pendingScopes.Add((ev.Run.OwnerSlot, ev.Position));
                else if (ev.Kind == InlineRunKind.ScopeExit)
                {
                    int index = pendingScopes.FindLastIndex(scope => scope.Owner == ev.Run.OwnerSlot);
                    if (index >= 0) pendingScopes.RemoveAt(index);
                }
            }
            return pendingScopes.Count == 0 ? nextWord : pendingScopes.Min(scope => scope.Position);
        }

        void AddFragment(int slot, double x, double width, double y, double height)
        {
            if (!fragments.TryGetValue(slot, out var values)) fragments.Add(slot, values = []);
            values.Add(new LogicalBounds(x, y, width, height));
        }
    }

    private sealed record NormalEvent(InlineRunKind Kind, InlineTextRun Run, int Position);
    private readonly record struct NormalChar(char Value, int Owner, int Position);
    private sealed class NormalSegment
    {
        internal List<char> Raw { get; } = [];
        internal List<int> RawOwners { get; } = [];
        internal List<int> RawPositions { get; } = [];
        internal List<NormalEvent> Events { get; } = [];
        internal IReadOnlyList<InlineTextRun> InitialScopes { get; set; } = Array.Empty<InlineTextRun>();
        internal InlineTextRun? Break { get; set; }
        internal int AtomCount { get; set; }
    }

    private sealed class MixedSegment
    {
        internal List<char> Raw { get; } = [];
        internal List<int> RawOwners { get; } = [];
        internal HashSet<int> Members { get; } = [];
        internal InlineTextRun? Break { get; set; }
        internal bool OpensAfterBreak { get; set; }
        internal IReadOnlyList<InlineTextRun> ScopesToResume { get; set; } = Array.Empty<InlineTextRun>();
    }

    internal double MeasureInlineMaxContent(IReadOnlyList<InlineTextRun> runs, string? fontFamily, double fontSize,
        FontWeight weight = default, TextSpacing spacing = default)
    {
        VerifyAccess();
        ValidateSpacing(spacing);
        PreparedTextLayout text = BuildMixedNoWrap(runs, fontFamily, fontSize, 0, TextAlignment.Left, weight, spacing).Text;
        return text.Lines.Select(line => line.Glyphs.Sum(glyph => glyph.XAdvance)).DefaultIfEmpty(0).Max();
    }

    internal InlineTextIntrinsicWidths MeasureInlineIntrinsic(IReadOnlyList<InlineTextRun> runs, string? fontFamily, double fontSize,
        WhiteSpaceMode whiteSpace, FontWeight weight = default, TextSpacing spacing = default)
    {
        VerifyAccess();
        ValidateSpacing(spacing);
        if (whiteSpace is WhiteSpaceMode.Pre or WhiteSpaceMode.PreWrap)
        {
            bool measureAnywhere = whiteSpace == WhiteSpaceMode.PreWrap && runs.Any(run => run.OverflowWrap == OverflowWrapMode.Anywhere);
            var layout = PreparePreserved(runs, fontFamily, fontSize, MaximumLogicalValue, TextAlignment.Left,
                WhiteSpaceMode.Pre, weight, out double min, measureAnywhere, spacing);
            double max = layout.MaxContentWidth;
            if (whiteSpace == WhiteSpaceMode.Pre) return new(max, max);
            return new(measureAnywhere ? min : MeasurePreservedLongestWord(runs, fontFamily, fontSize, weight, spacing), max);
        }
        _ = BuildMixedNormal(runs, fontFamily, fontSize, MaximumLogicalValue, TextAlignment.Left, out var widths, true, weight, spacing);
        return widths;
    }

    private double MeasurePreservedLongestWord(IReadOnlyList<InlineTextRun> runs, string? fontFamily, double fontSize,
        FontWeight weight, TextSpacing parentSpacing)
    {
        var spacingByOwner = new Dictionary<int, TextSpacing> { [0] = parentSpacing };
        foreach (InlineTextRun run in runs) spacingByOwner[run.OwnerSlot] = run.Spacing;
        var word = new List<PreservedChar>();
        double maximum = 0;
        void Flush()
        {
            var glyphs = new List<PreparedGlyph>();
            int i = 0;
            while (i < word.Count)
            {
                var style = word[i];
                int end = i + 1;
                int face = TextProvider.ResolveFaceId(style.Family, style.Weight);
                while (end < word.Count && TextProvider.ResolveFaceId(word[end].Family, word[end].Weight) == face && word[end].Size == style.Size) end++;
                string text = new(word.Skip(i).Take(end - i).Select(item => item.Value).ToArray());
                int size = checked((int)Math.Round(style.Size * 64d, MidpointRounding.AwayFromZero));
                ShapedText shaped = TextProvider.ShapeResolved(text, size, face);
                foreach (ShapedGlyph glyph in shaped.Glyphs)
                    glyphs.Add(new PreparedGlyph(glyph.Index, glyph.XAdvance, glyph.YAdvance, glyph.XOffset, glyph.YOffset,
                        i + glyph.Cluster, style.Owner, glyph.FaceId, style.Size));
                i = end;
            }
            double width = GetInlineTrackedAdvance(glyphs, spacingByOwner);
            maximum = Math.Max(maximum, width);
            word.Clear();
        }
        foreach (InlineTextRun run in runs)
        {
            if (run.ForcedBreak) { Flush(); continue; }
            foreach (char ch in run.Text)
            {
                if (ch is ' ' or '\t' or '\r' || ch == (char)10) { Flush(); continue; }
                word.Add(new PreservedChar(ch, run.OwnerSlot, run.FontFamily ?? fontFamily, run.FontSize > 0 ? run.FontSize : fontSize, Weight: run.Weight));
            }
        }
        Flush();
        return maximum;
    }
    internal PreparedInlineTextLayout PrepareInline(IReadOnlyList<InlineTextRun> runs, string? fontFamily, double fontSize,
        double availableWidth, TextAlignment alignment, WhiteSpaceMode whiteSpace, FontWeight weight = default,
        TextSpacing spacing = default)
        => PrepareInlineCore(runs, fontFamily, fontSize, availableWidth, alignment, whiteSpace, true, null, weight, spacing);

    private sealed record PreservedChar(char Value, int Owner, string? Family, double Size, int Position = 0, FontWeight Weight = default);

    private readonly record struct PreservedLine(List<PreservedChar> Chars, int? BreakOwner, bool Forced, int Start, int End,
        InlineWrapShape? Shape = null, int ShapeStart = 0);

    private PreparedInlineTextLayout PreparePreserved(IReadOnlyList<InlineTextRun> runs, string? fontFamily,
        double fontSize, double availableWidth, TextAlignment alignment, WhiteSpaceMode mode, FontWeight weight, out double minContentWidth,
        bool measureAnywhere = false, TextSpacing parentSpacing = default)
    {
        minContentWidth = 0;
        var anywhereOwners = runs.Where(run => run.OverflowWrap == OverflowWrapMode.Anywhere).Select(run => run.OwnerSlot).ToHashSet();
        var styles = new Dictionary<int, (string? Family, double Size, FontWeight Weight)> { [0] = (fontFamily, fontSize, weight) };
        var spacingBySlot = new Dictionary<int, TextSpacing> { [0] = parentSpacing };
        var ownerAncestors = BuildOwnerAncestors(runs);
        var sourceLines = new List<PreservedLine> { new([], null, false, 0, 0) };
        var scopeStarts = new Dictionary<int, int>();
        var scopeRanges = new List<(int Slot, int Start, int End)>();
        int sourceLength = 0, sourceTextLength = 0;
        bool sawCarriageReturn = false, hasExplicitBreak = false;
        foreach (InlineTextRun run in runs)
        {
            if (run.OwnerSlot < 0) throw new InvalidOperationException("Inline text owner slots must be non-negative.");
            string? family = run.FontFamily ?? fontFamily;
            double size = run.FontSize > 0 ? run.FontSize : fontSize;
            styles[run.OwnerSlot] = (family, size, run.Weight);
            spacingBySlot[run.OwnerSlot] = run.Spacing;
            if (!double.IsFinite(size) || size <= 0 || size > MaximumFontSize)
                throw new NotSupportedException("Inline font size must be finite, positive and no greater than 256 logical pixels.");
            if (run.Kind == InlineRunKind.ScopeEnter)
            {
                scopeStarts[run.OwnerSlot] = sourceLength;
                continue;
            }
            if (run.Kind == InlineRunKind.ScopeExit)
            {
                if (scopeStarts.Remove(run.OwnerSlot, out int scopeStart)) scopeRanges.Add((run.OwnerSlot, scopeStart, sourceLength));
                continue;
            }
            if (run.ForcedBreak)
            {
                sawCarriageReturn = false;
                hasExplicitBreak = true;
                int breakPosition = sourceLength++;
                var current = sourceLines[^1];
                sourceLines[^1] = current with { BreakOwner = run.OwnerSlot, Forced = true, End = breakPosition };
                sourceLines.Add(new([], null, false, sourceLength, sourceLength));
                continue;
            }
            foreach (char ch in run.Text)
            {
                if (++sourceTextLength > MaximumTextLength) throw new NotSupportedException("Inline paragraph exceeds the proof's length limit.");
                int position = sourceLength++;
                if (ch == (char)12) throw new NotSupportedException("Preformatted inline text does not support form-feed characters.");
                if (char.IsControl(ch) && ch is not ((char)9 or (char)10 or (char)13) || ch is (char)0x2028 or (char)0x2029)
                    throw new NotSupportedException("Inline text does not support control characters or Unicode line separators.");
                if (sawCarriageReturn)
                {
                    sawCarriageReturn = false;
                    if (ch == (char)10)
                    {
                        var current = sourceLines[^1];
                        sourceLines[^1] = current with { Start = sourceLength, End = sourceLength };
                        continue;
                    }
                }
                if (ch == (char)13 || ch == (char)10)
                {
                    sawCarriageReturn = ch == (char)13;
                    hasExplicitBreak = true;
                    int breakPosition = sourceLength - 1;
                    var current = sourceLines[^1];
                    sourceLines[^1] = current with { BreakOwner = run.OwnerSlot, Forced = true, End = breakPosition };
                    sourceLines.Add(new([], null, false, sourceLength, sourceLength));
                    continue;
                }
                var currentLine = sourceLines[^1];
                currentLine.Chars.Add(new PreservedChar(ch, run.OwnerSlot, family, size, position, run.Weight));
                sourceLines[^1] = currentLine with { End = sourceLength };
            }
        }
        foreach (var (owner, start) in scopeStarts) scopeRanges.Add((owner, start, sourceLength));
        if (sourceLength == 0 && !hasExplicitBreak)
            return new PreparedInlineTextLayout(new PreparedTextLayout(fontSize, availableWidth, 0, Array.Empty<PreparedTextLine>()),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>(), maxContentWidth: 0);
        if (sourceLines.Count > 1 && sourceLines[^1].Chars.Count == 0 && sourceLines[^2].Forced)
            sourceLines.RemoveAt(sourceLines.Count - 1);
        foreach (var sourceLine in sourceLines)
            ValidateInlineSegment(new string(sourceLine.Chars.Select(c => c.Value).ToArray()),
                sourceLine.Chars.Select(c => c.Owner).ToArray(), "preformatted");

        int parentFace = TextProvider.ResolveFaceId(fontFamily, weight);
        int parentSize = checked((int)Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero));
        double spaceAdvance = TextProvider.ShapeResolved(" ", parentSize, parentFace).Glyphs.Sum(glyph => (double)glyph.XAdvance);
        double halfCh = TextProvider.ShapeResolved("0", parentSize, parentFace).Glyphs.Sum(glyph => (double)glyph.XAdvance) / 2d;
        double TabAdvance(double x)
        {
            double stop = spaceAdvance * 8;
            if (!(spaceAdvance > 0) || !double.IsFinite(stop) || !double.IsFinite(halfCh))
                throw new NotSupportedException("The block font returned an invalid tab metric.");
            double advance = stop - x % stop;
            if (advance < halfCh) advance += stop;
            return advance;
        }
        double Advance(IReadOnlyList<PreservedChar> chars)
        {
            if (spacingBySlot.Values.All(value => value.LetterSpacing == 0))
            {
                double x = 0;
                int start = 0;
                while (start < chars.Count)
                {
                    PreservedChar item = chars[start];
                    if (item.Value == (char)9)
                    {
                        x += TabAdvance(x);
                        start++;
                        continue;
                    }
                    int face = TextProvider.ResolveFaceId(item.Family, item.Weight);
                    int end = start + 1;
                    while (end < chars.Count && chars[end].Value != (char)9 &&
                        TextProvider.ResolveFaceId(chars[end].Family, chars[end].Weight) == face && chars[end].Size == item.Size) end++;
                    string text = new(chars.Skip(start).Take(end - start).Select(c => c.Value).ToArray());
                    int shapingSize = checked((int)Math.Round(item.Size * 64d, MidpointRounding.AwayFromZero));
                    x += TextProvider.ShapeResolved(text, shapingSize, face).Glyphs.Sum(glyph => (double)glyph.XAdvance);
                    start = end;
                }
                return x;
            }
            var glyphs = new List<PreparedGlyph>();
            int i = 0;
            while (i < chars.Count)
            {
                PreservedChar item = chars[i];
                if (item.Value == (char)9)
                {
                    glyphs.Add(new PreparedGlyph(0, 0, 0, 0, 0, i, item.Owner,
                        TextProvider.ResolveFaceId(item.Family, item.Weight), item.Size, HasGlyph: false));
                    i++;
                    continue;
                }
                int face = TextProvider.ResolveFaceId(item.Family, item.Weight);
                int end = i + 1;
                while (end < chars.Count && chars[end].Value != (char)9 &&
                    TextProvider.ResolveFaceId(chars[end].Family, chars[end].Weight) == face && chars[end].Size == item.Size) end++;
                string text = new(chars.Skip(i).Take(end - i).Select(c => c.Value).ToArray());
                int shapingSize = checked((int)Math.Round(item.Size * 64d, MidpointRounding.AwayFromZero));
                ShapedText shaped = TextProvider.ShapeResolved(text, shapingSize, face);
                foreach (ShapedGlyph glyph in shaped.Glyphs)
                    glyphs.Add(new PreparedGlyph(glyph.Index, glyph.XAdvance, glyph.YAdvance, glyph.XOffset, glyph.YOffset,
                        i + glyph.Cluster, chars[i + glyph.Cluster].Owner, glyph.FaceId, item.Size));
                i = end;
            }
            return GetInlineTrackedAdvance(glyphs, spacingBySlot, TabAdvance);
        }

        var visualLines = new List<PreservedLine>();
        int StartOf(List<PreservedChar> chars, int fallback) => chars.Count == 0 ? fallback : chars[0].Position;
        int EndOf(List<PreservedChar> chars, int fallback) => chars.Count == 0 ? fallback : chars[^1].Position + 1;
        var wrapStyles = new Dictionary<int, InlineWrapShape.Style>();
        InlineWrapShape.Style WrapStyle(PreservedChar item)
        {
            if (!wrapStyles.TryGetValue(item.Owner, out var style))
            {
                style = new(item.Owner, TextProvider.ResolveFaceId(item.Family, item.Weight), item.Size,
                    anywhereOwners.Contains(item.Owner) ? OverflowWrapMode.Anywhere : OverflowWrapMode.Normal);
                wrapStyles.Add(item.Owner, style);
            }
            return style;
        }
        foreach (var hardLine in sourceLines)
        {
            if (anywhereOwners.Count != 0 && hardLine.Chars.Count != 0 && (mode == WhiteSpaceMode.PreWrap || measureAnywhere))
            {
                var chars = hardLine.Chars;
                var shape = new InlineWrapShape(TextProvider, new string(chars.Select(c => c.Value).ToArray()),
                    i => WrapStyle(chars[i]), i => spacingBySlot.TryGetValue(chars[i].Owner, out TextSpacing foundSpacing)
                        ? foundSpacing.LetterSpacing : parentSpacing.LetterSpacing);
                minContentWidth = Math.Max(minContentWidth, shape.MinContentWidth);
                if (measureAnywhere)
                    visualLines.Add(hardLine with { Shape = shape });
                else
                {
                    foreach (var (start, end) in shape.Lines(availableWidth, preserveSpaces: true, TabAdvance))
                    {
                        bool last = end == chars.Count;
                        visualLines.Add(new(chars.GetRange(start, end - start), last ? hardLine.BreakOwner : null,
                            last && hardLine.Forced, chars[start].Position, last ? hardLine.End : chars[end].Position, shape, start));
                    }
                }
                continue;
            }
            if (mode == WhiteSpaceMode.Pre || hardLine.Chars.Count == 0)
            {
                visualLines.Add(hardLine);
                continue;
            }
            var current = new List<PreservedChar>();
            int chunkStart = 0;
            while (chunkStart < hardLine.Chars.Count)
            {
                int chunkEnd = chunkStart + 1;
                bool separator = hardLine.Chars[chunkStart].Value is ' ' or (char)9;
                while (chunkEnd < hardLine.Chars.Count && (hardLine.Chars[chunkEnd].Value is ' ' or (char)9) == separator) chunkEnd++;
                var chunk = hardLine.Chars.GetRange(chunkStart, chunkEnd - chunkStart);
                if (separator) current.AddRange(chunk);
                else
                {
                    if (current.Count != 0 && Advance(current.Concat(chunk).ToList()) > availableWidth)
                    {
                        visualLines.Add(new(current, null, false, StartOf(current, hardLine.Start), EndOf(current, hardLine.End)));
                        current = chunk;
                    }
                    else current.AddRange(chunk);
                }
                chunkStart = chunkEnd;
            }
            visualLines.Add(new(current, hardLine.BreakOwner, hardLine.Forced,
                StartOf(current, hardLine.Start), hardLine.Forced ? hardLine.End : EndOf(current, hardLine.End)));
        }

        if (visualLines.Count != 0) visualLines[^1] = visualLines[^1] with { Forced = true };
        var output = new List<PreparedTextLine>();
        var fragments = new Dictionary<int, List<LogicalBounds>>();
        var backgrounds = new Dictionary<int, List<LogicalBounds>>();
        var metricCache = new Dictionary<(int Face, double Size), ShapedText>();
        double totalHeight = 0, maxContentWidth = 0;
        foreach (var line in visualLines)
        {
            var members = line.Chars.SelectMany(c => ownerAncestors.TryGetValue(c.Owner, out var ancestors) ? ancestors : [c.Owner]).ToHashSet();
            var lineScopes = new HashSet<int>();
            members.Add(0);
            foreach (var scope in scopeRanges)
            {
                bool touches = scope.Start == scope.End
                    ? scope.Start >= line.Start && (scope.Start < line.End || line.Forced && scope.Start == line.End || line.Start == line.End && scope.Start == line.Start)
                    : scope.Start < line.End && scope.End > line.Start || line.Start == line.End && scope.Start <= line.Start && scope.End > line.Start;
                if (touches)
                {
                    lineScopes.Add(scope.Slot);
                    members.Add(scope.Slot);
                    if (ownerAncestors.TryGetValue(scope.Slot, out var ancestors))
                    {
                        members.UnionWith(ancestors);
                        lineScopes.UnionWith(ancestors);
                    }
                }
            }
            if (line.BreakOwner is int breakOwner)
            {
                members.Add(breakOwner);
                if (ownerAncestors.TryGetValue(breakOwner, out var ancestors)) members.UnionWith(ancestors);
            }
            var glyphs = new List<PreparedGlyph>();
            double x = 0;
            IEnumerable<PreparedGlyph> ShapeLine()
            {
                int i = 0;
                while (i < line.Chars.Count)
                {
                    PreservedChar item = line.Chars[i];
                    if (item.Value == (char)9)
                    {
                        yield return new PreparedGlyph(0, 0, 0, 0, 0, i, item.Owner,
                            TextProvider.ResolveFaceId(item.Family, item.Weight), item.Size, HasGlyph: false);
                        i++;
                        continue;
                    }
                    int face = TextProvider.ResolveFaceId(item.Family, item.Weight);
                    int end = i + 1;
                    while (end < line.Chars.Count && line.Chars[end].Value != (char)9 &&
                        TextProvider.ResolveFaceId(line.Chars[end].Family, line.Chars[end].Weight) == face && line.Chars[end].Size == item.Size) end++;
                    string text = new(line.Chars.Skip(i).Take(end - i).Select(c => c.Value).ToArray());
                    int shapingSize = checked((int)Math.Round(item.Size * 64d, MidpointRounding.AwayFromZero));
                    ShapedText shaped = TextProvider.ShapeResolved(text, shapingSize, face);
                    int[] clusters = shaped.Glyphs.Select(glyph => glyph.Cluster).Distinct().Order().ToArray();
                    foreach (ShapedGlyph glyph in shaped.Glyphs)
                    {
                        if (glyph.Cluster < 0 || glyph.Cluster >= text.Length) throw new NotSupportedException("The bundled shaper returned an invalid source cluster.");
                        int clusterEnd = clusters.FirstOrDefault(cluster => cluster > glyph.Cluster, text.Length);
                        int owner = line.Chars[i + glyph.Cluster].Owner;
                        for (int j = glyph.Cluster + 1; j < clusterEnd; j++)
                            if (line.Chars[i + j].Owner != owner) throw new NotSupportedException("An inline colour-owner boundary falls inside a final shaping cluster.");
                        yield return new PreparedGlyph(glyph.Index, glyph.XAdvance, glyph.YAdvance, glyph.XOffset, glyph.YOffset,
                            i + glyph.Cluster, owner, glyph.FaceId, item.Size);
                    }
                    i = end;
                }
            }
            var shapedGlyphs = line.Shape?.LineGlyphs(line.ShapeStart, line.ShapeStart + line.Chars.Count) ?? ShapeLine();
            foreach (var shaped in shapedGlyphs)
            {
                glyphs.Add(shaped);
                members.Add(shaped.OwnerSlot);
            }
            ApplyInlineClusterSpacing(glyphs, spacingBySlot, TabAdvance);
            x = glyphs.Sum(glyph => glyph.XAdvance);
            List<(int Slot, double X, double Width)> ranges = GetOwnerRanges(glyphs);

            var parentMetric = TextProvider.ShapeResolved(string.Empty,
                checked((int)Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero)), parentFace);
            TextLineMetrics parentStrut = GetLineMetrics(parentMetric, parentSpacing);
            double above = parentStrut.Above;
            double below = parentStrut.Below;
            foreach (int slot in members)
            {
                var style = styles.TryGetValue(slot, out var found) ? found : (fontFamily, fontSize, weight);
                var key = (TextProvider.ResolveFaceId(style.Item1, style.Item3), style.Item2);
                if (!metricCache.TryGetValue(key, out ShapedText? metric))
                    metricCache.Add(key, metric = TextProvider.ShapeResolved(string.Empty,
                        checked((int)Math.Round(style.Item2 * 64d, MidpointRounding.AwayFromZero)), key.Item1));
                TextSpacing slotSpacing = spacingBySlot.TryGetValue(slot, out TextSpacing foundSpacing) ? foundSpacing : parentSpacing;
                TextLineMetrics strut = GetLineMetrics(metric, slotSpacing);
                above = Math.Max(above, strut.Above);
                below = Math.Max(below, strut.Below);
            }
            double lineHeight = above + below;
            if (!double.IsFinite(lineHeight) || lineHeight < 0 || lineHeight > MaximumLogicalValue ||
                !double.IsFinite(x) || x > MaximumLogicalValue)
                throw new NotSupportedException("Prepared inline text exceeds the proof's logical layout limits.");
            double contentWidth = x;
            if (mode == WhiteSpaceMode.PreWrap)
            {
                int trim = line.Chars.Count;
                while (trim > 0 && (line.Chars[trim - 1].Value == ' ' || line.Chars[trim - 1].Value == (char)9)) trim--;
                double trimmedWidth = line.Shape is null ? Advance(line.Chars.Take(trim).ToArray())
                    : glyphs.Where(glyph => glyph.SourceCluster < trim).Sum(glyph => glyph.XAdvance);
                bool hangs = !line.Forced || x > availableWidth;
                contentWidth = hangs ? (line.Forced ? Math.Min(x, availableWidth) : trimmedWidth) : x;
                maxContentWidth = Math.Max(maxContentWidth, line.Forced ? x : trimmedWidth);
            }
            else maxContentWidth = Math.Max(maxContentWidth, contentWidth);
            double offset = alignment switch
            {
                TextAlignment.Left => 0,
                TextAlignment.Center => Math.Max(0, availableWidth - contentWidth) / 2,
                TextAlignment.Right => Math.Max(0, availableWidth - contentWidth),
                _ => throw new ArgumentOutOfRangeException(nameof(alignment))
            };
            if (offset != 0)
                for (int j = 0; j < glyphs.Count; j++) glyphs[j] = glyphs[j] with { XOffset = glyphs[j].XOffset + offset };
            var fragmentCoverage = new Dictionary<int, (double Left, double Right)>();
            foreach (var range in ranges)
            {
                if (range.Width <= 0) continue;
                IEnumerable<int> owners = ownerAncestors.TryGetValue(range.Slot, out var ancestors) ? ancestors : [range.Slot];
                foreach (int owner in owners.Where(owner => owner != 0))
                {
                    double left = range.X, right = left + range.Width;
                    if (fragmentCoverage.TryGetValue(owner, out var prior))
                        fragmentCoverage[owner] = (Math.Min(prior.Left, left), Math.Max(prior.Right, right));
                    else fragmentCoverage.Add(owner, (left, right));
                }
            }
            foreach (var (owner, coverage) in fragmentCoverage)
            {
                if (!fragments.TryGetValue(owner, out var list)) fragments.Add(owner, list = []);
                list.Add(new LogicalBounds(coverage.Left + offset, totalHeight, coverage.Right - coverage.Left, lineHeight));
            }
            foreach (int scope in lineScopes.Where(scope => scope != 0)) fragments.TryAdd(scope, []);
            if (line.BreakOwner is int ownerBreak && ownerAncestors.TryGetValue(ownerBreak, out var breakAncestors))
                foreach (int owner in breakAncestors.Where(owner => owner != 0)) fragments.TryAdd(owner, []);
            AddBackgroundLine(backgrounds, ranges, ownerAncestors, totalHeight + above, slot =>
            {
                var style = styles.TryGetValue(slot, out var found) ? found : (fontFamily, fontSize, weight);
                var key = (TextProvider.ResolveFaceId(style.Item1, style.Item3), style.Item2);
                if (!metricCache.TryGetValue(key, out ShapedText? metric))
                    metricCache.Add(key, metric = TextProvider.ShapeResolved(string.Empty,
                        checked((int)Math.Round(style.Item2 * 64d, MidpointRounding.AwayFromZero)), key.Item1));
                return (metric.Ascender + metric.LineGap / 2d, -metric.Descender + metric.LineGap / 2d);
            }, offset);
            output.Add(new PreparedTextLine(totalHeight + above, glyphs, lineHeight));
            totalHeight += lineHeight;
            if (!double.IsFinite(totalHeight) || totalHeight > MaximumLogicalValue)
                throw new NotSupportedException("Prepared inline text exceeds the proof's logical layout limits.");
        }
        return new PreparedInlineTextLayout(new PreparedTextLayout(fontSize, availableWidth, totalHeight, output),
            fragments.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<LogicalBounds>)pair.Value),
            backgrounds.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<LogicalBounds>)pair.Value), maxContentWidth);
    }
    private PreparedInlineTextLayout PrepareInlineCore(IReadOnlyList<InlineTextRun> runs, string? fontFamily,
        double fontSize, double availableWidth, TextAlignment alignment, WhiteSpaceMode whiteSpace, bool dispatchMixed,
        int? resolvedFixedFace, FontWeight weight = default, TextSpacing spacing = default)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(runs);
        if (!Enum.IsDefined(alignment)) throw new ArgumentOutOfRangeException(nameof(alignment));
        if (!Enum.IsDefined(whiteSpace)) throw new ArgumentOutOfRangeException(nameof(whiteSpace));
        ValidateSpacing(spacing);
        if (!double.IsFinite(fontSize) || fontSize <= 0 || fontSize > MaximumFontSize)
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (!double.IsFinite(availableWidth) || availableWidth < 0 || availableWidth > MaximumLogicalValue)
            throw new ArgumentOutOfRangeException(nameof(availableWidth));
        if (dispatchMixed && whiteSpace == WhiteSpaceMode.NoWrap && runs.Any(run =>
            (run.FontFamily != fontFamily || run.FontSize != fontSize || run.Weight != weight || run.Spacing != spacing)))
            return BuildMixedNoWrap(runs, fontFamily, fontSize, availableWidth, alignment, weight, spacing);
        if (dispatchMixed && whiteSpace == WhiteSpaceMode.Normal && runs.Any(run =>
            (run.OverflowWrap == OverflowWrapMode.Anywhere || run.FontFamily != fontFamily || run.FontSize != fontSize || run.Weight != weight || run.Spacing != spacing)))
            return BuildMixedNormal(runs, fontFamily, fontSize, availableWidth, alignment, out _, parentWeight: weight, parentSpacing: spacing) ??
                throw new InvalidOperationException("Mixed Normal preparation did not produce a layout.");
        if (whiteSpace is WhiteSpaceMode.Pre or WhiteSpaceMode.PreWrap)
            return PreparePreserved(runs, fontFamily, fontSize, availableWidth, alignment, whiteSpace, weight, out _, parentSpacing: spacing);
        var spacingBySlot = new Dictionary<int, TextSpacing> { [0] = spacing };
        foreach (InlineTextRun run in runs) spacingBySlot[run.OwnerSlot] = run.Spacing;
        var chars = new List<char>();
        var owners = new List<int>();
        var fragmentMap = new Dictionary<int, List<LogicalBounds>>();
        var backgrounds = new Dictionary<int, List<LogicalBounds>>();
        var ownerAncestors = BuildOwnerAncestors(runs);
        var raw = new List<char>();
        var rawOwners = new List<int>();
        int sourceLength = 0;
        foreach (InlineTextRun run in runs)
        {
            if (run.OwnerSlot < 0) throw new InvalidOperationException("Inline text owner slots must be non-negative.");
            if (run.ForcedBreak)
            {
                AppendSegment();
                fragmentMap.TryAdd(run.OwnerSlot, []);
                chars.Add('\0'); owners.Add(run.OwnerSlot);
                continue;
            }
            foreach (char c in run.Text)
            {
                if (++sourceLength > MaximumTextLength) throw new NotSupportedException("Inline paragraph exceeds the proof's source length limit.");
                if ((char.IsControl(c) && c is not ('\t' or '\r' or '\n' or '\f')) || c is '\u2028' or '\u2029')
                    throw new NotSupportedException("Inline text does not support control characters or Unicode line separators.");
                raw.Add(c); rawOwners.Add(run.OwnerSlot);
            }
        }
        AppendSegment();

        void AppendSegment()
        {
            if (raw.Count == 0) return;
            int collapsedStart = chars.Count;
            string rawText = new(raw.ToArray());
            ValidateInlineSegment(rawText, rawOwners, "raw");
            bool pendingSpace = false;
            int spaceOwner = 0;
            bool hasContent = false;
            for (int i = 0; i < raw.Count; i++)
            {
                char c = raw[i];
                if (c is ' ' or '\t' or '\r' or '\n' or '\f')
                {
                    if (hasContent && !pendingSpace) { pendingSpace = true; spaceOwner = rawOwners[i]; }
                    continue;
                }
                if (pendingSpace) { chars.Add(' '); owners.Add(spaceOwner); pendingSpace = false; }
                chars.Add(c); owners.Add(rawOwners[i]);
                hasContent = true;
            }
            string collapsed = new(chars.Skip(collapsedStart).ToArray());
            ValidateInlineSegment(collapsed, owners.Skip(collapsedStart).ToArray(), "collapsed");
            raw.Clear(); rawOwners.Clear();
        }

        double size26 = Math.Round(fontSize * 64d, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(size26) || size26 < 1 || size26 > int.MaxValue)
            throw new NotSupportedException("The logical font size is outside the shaping range.");
        int shapingSize = (int)size26;
        ShapedText ShapeInline(string text) => resolvedFixedFace is int faceId
            ? TextProvider.ShapeResolved(text, shapingSize, faceId)
            : TextProvider.Shape(text, shapingSize, fontFamily, weight);
        ShapedText ShapeRange(int start, int end) => ShapeInline(new string(chars.GetRange(start, end - start).ToArray()));
        if (chars.Count == 0)
            return new PreparedInlineTextLayout(new PreparedTextLayout(fontSize, availableWidth, 0, Array.Empty<PreparedTextLine>()),
                new Dictionary<int, IReadOnlyList<LogicalBounds>>());

        var ranges = new List<(int Start, int End, ShapedText? Shape)>();
        var segments = new List<(int Start, int End)>();
        int segmentStart = 0;
        for (int i = 0; i < chars.Count; i++)
        {
            if (chars[i] != '\0') continue;
            segments.Add((segmentStart, i));
            segmentStart = i + 1;
        }
        if (segmentStart < chars.Count) segments.Add((segmentStart, chars.Count));
        foreach ((int segmentBegin, int segmentEnd) in segments)
        {
            if (segmentBegin == segmentEnd || whiteSpace == WhiteSpaceMode.NoWrap)
            {
                ranges.Add((segmentBegin, segmentEnd, null));
                continue;
            }
            int start = segmentBegin;
            int firstRange = ranges.Count;
            while (start < segmentEnd)
            {
                int nextSpace = chars.FindIndex(start, segmentEnd - start, c => c == ' ');
                int end = nextSpace < 0 ? segmentEnd : nextSpace;
                if (end == start) { start++; continue; }
                if (ranges.Count == firstRange) { ranges.Add((start, end, null)); start = end + 1; continue; }
                var current = ranges[^1];
                ShapedText candidateShape = ShapeRange(current.Start, end);
                if (GetTrackedAdvance(candidateShape, spacing.LetterSpacing) <= availableWidth) ranges[^1] = (current.Start, end, candidateShape);
                else ranges.Add((start, end, null));
                start = end + 1;
            }
        }

        var first = ranges[0];
        ShapedText metrics = first.Start == first.End ? ShapeInline(" ") : first.Shape ?? ShapeRange(first.Start, first.End);
        if (first.Start != first.End) ranges[0] = (first.Start, first.End, metrics);
        TextLineMetrics lineMetrics = GetLineMetrics(metrics, spacing);
        double lineHeight = lineMetrics.Height;
        double baseline = lineMetrics.Baseline;
        var outputLines = new List<PreparedTextLine>();
        double maxWidth = 0;
        foreach ((int lineStart, int lineEnd, ShapedText? acceptedShape) in ranges)
        {
            if (lineStart == lineEnd)
            {
                outputLines.Add(new PreparedTextLine(baseline + outputLines.Count * lineHeight, Array.Empty<PreparedGlyph>(), lineHeight));
                continue;
            }
            int lineLength = lineEnd - lineStart;
            ShapedText shaped = acceptedShape ?? ShapeRange(lineStart, lineEnd);
            var clusterStarts = shaped.Glyphs.Select(glyph => glyph.Cluster).Distinct().Order().ToArray();
            var clusterEnds = new Dictionary<int, int>();
            for (int clusterIndex = 0; clusterIndex < clusterStarts.Length; clusterIndex++)
                clusterEnds.Add(clusterStarts[clusterIndex], clusterIndex + 1 < clusterStarts.Length ? clusterStarts[clusterIndex + 1] : lineLength);
            var output = new PreparedGlyph[shaped.Glyphs.Length];
            double x = 0;
            for (int i = 0; i < shaped.Glyphs.Length; i++)
            {
                ShapedGlyph glyph = shaped.Glyphs[i];
                if (glyph.Cluster < 0 || glyph.Cluster >= lineLength || !clusterEnds.TryGetValue(glyph.Cluster, out int clusterEnd) || clusterEnd <= glyph.Cluster)
                    throw new NotSupportedException("The bundled shaper returned an invalid source cluster.");
                int begin = glyph.Cluster;
                int slot = owners[lineStart + begin];
                for (int j = begin + 1; j < clusterEnd; j++)
                    if (owners[lineStart + j] != slot)
                        throw new NotSupportedException("An inline colour-owner boundary falls inside a final shaping cluster.");
                output[i] = new PreparedGlyph(glyph.Index, glyph.XAdvance, glyph.YAdvance, glyph.XOffset, glyph.YOffset, glyph.Cluster, slot, glyph.FaceId, fontSize);
                x += glyph.XAdvance;
            }
            if (spacing.LetterSpacing != 0)
            {
                var adjusted = output.ToList();
                ApplyClusterSpacing(adjusted, _ => spacing.LetterSpacing);
                output = adjusted.ToArray();
                x = output.Sum(glyph => glyph.XAdvance);
            }
            List<(int Slot, double X, double Width)> ownerRanges = GetOwnerRanges(output);
            double freeWidth = Math.Max(0, availableWidth - x);
            double lineOffset = alignment switch
            {
                TextAlignment.Left => 0,
                TextAlignment.Center => freeWidth / 2,
                TextAlignment.Right => freeWidth,
                _ => throw new ArgumentOutOfRangeException(nameof(alignment))
            };
            if (lineOffset != 0)
            {
                for (int i = 0; i < output.Length; i++)
                    output[i] = output[i] with { XOffset = output[i].XOffset + lineOffset };
                for (int i = 0; i < ownerRanges.Count; i++)
                {
                    var range = ownerRanges[i];
                    ownerRanges[i] = (range.Slot, range.X + lineOffset, range.Width);
                }
            }
            foreach (var range in ownerRanges)
            {
                if (!fragmentMap.TryGetValue(range.Slot, out var list)) fragmentMap.Add(range.Slot, list = []);
                list.Add(new LogicalBounds(range.X, outputLines.Count * lineHeight, range.Width, lineHeight));
            }
            AddBackgroundLine(backgrounds, ownerRanges, ownerAncestors, outputLines.Count * lineHeight + baseline,
                _ => (metrics.Ascender + metrics.LineGap / 2d, -metrics.Descender + metrics.LineGap / 2d), 0);
            outputLines.Add(new PreparedTextLine(baseline + outputLines.Count * lineHeight, output, lineHeight));
            maxWidth = Math.Max(maxWidth, x);
        }
        double height = lineHeight * outputLines.Count;
        if (!double.IsFinite(height) || height > MaximumLogicalValue || !double.IsFinite(maxWidth) || maxWidth > MaximumLogicalValue)
            throw new NotSupportedException("Prepared inline text exceeds the proof's logical layout limits.");
        return new PreparedInlineTextLayout(new PreparedTextLayout(fontSize, availableWidth, height, outputLines),
            fragmentMap.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<LogicalBounds>)pair.Value),
            backgrounds.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<LogicalBounds>)pair.Value));

    }

    private static Dictionary<int, IReadOnlyList<int>> BuildOwnerAncestors(IReadOnlyList<InlineTextRun> runs)
    {
        var result = new Dictionary<int, IReadOnlyList<int>>();
        foreach (InlineTextRun run in runs)
        {
            int[] slots = (run.Ancestors ?? [run.OwnerSlot]).Where(slot => slot != 0).Distinct().ToArray();
            if (!slots.Contains(run.OwnerSlot)) slots = [.. slots, run.OwnerSlot];
            result[run.OwnerSlot] = Array.AsReadOnly(slots);
        }
        return result;
    }

    private static void AddBackgroundLine(Dictionary<int, List<LogicalBounds>> backgrounds,
        IReadOnlyList<(int Slot, double X, double Width)> ranges,
        IReadOnlyDictionary<int, IReadOnlyList<int>> ownerAncestors, double baseline,
        Func<int, (double Above, double Below)> metric, double offset)
    {
        var coverage = new Dictionary<int, (double Left, double Right)>();
        foreach (var range in ranges)
        {
            if (range.Width <= 0) continue;
            IEnumerable<int> owners = ownerAncestors.TryGetValue(range.Slot, out var ancestors)
                ? ancestors : [range.Slot];
            foreach (int owner in owners)
            {
                if (owner == 0) continue;
                double left = range.X + offset, right = left + range.Width;
                if (coverage.TryGetValue(owner, out var prior))
                    coverage[owner] = (Math.Min(prior.Left, left), Math.Max(prior.Right, right));
                else coverage.Add(owner, (left, right));
            }
        }
        foreach (var (owner, horizontal) in coverage)
        {
            if (!(horizontal.Right > horizontal.Left)) continue;
            var (above, below) = metric(owner);
            if (!(above + below > 0)) continue;
            if (!backgrounds.TryGetValue(owner, out var boxes)) backgrounds.Add(owner, boxes = []);
            boxes.Add(new LogicalBounds(horizontal.Left, baseline - above,
                horizontal.Right - horizontal.Left, above + below));
        }
    }

    private static void ValidateInlineSegment(string text, IReadOnlyList<int> owners, string stage)
    {
        int offset = 0;
        while (offset < text.Length)
        {
            int length = System.Globalization.StringInfo.GetNextTextElementLength(text, offset);
            int end = offset + length;
            bool separator = false;
            bool other = false;
            bool ownerMismatch = false;
            int owner = owners[offset];
            for (int i = offset; i < end; i++)
            {
                if (text[i] is ' ' or '\t' or '\r' or '\n' or '\f') separator = true;
                else other = true;
                ownerMismatch |= owners[i] != owner;
            }
            if (separator && other)
                throw new NotSupportedException($"Inline text cannot mix an ASCII separator with other characters in one {stage} grapheme.");
            if (ownerMismatch && other)
                throw new NotSupportedException($"An inline colour-owner boundary falls inside a {stage} grapheme.");
            offset = end;
        }
    }

    private void VerifyAccess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Text preparation must use its creating UI thread.");
    }

    public void Dispose()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Text preparation must be disposed on its creating UI thread.");
        if (_disposed) return;
        _disposed = true;
        TextProvider.Dispose();
    }
}
