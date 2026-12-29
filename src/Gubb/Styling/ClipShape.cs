namespace Gubb.Styling;

internal readonly record struct ClipSegment(double X, double Y, double? X1 = null, double? Y1 = null,
    double? X2 = null, double? Y2 = null);

internal sealed class ClipShape : IEquatable<ClipShape>
{
    private readonly ClipSegment[] _segments;

    internal static ClipShape None { get; } = new([]);
    internal IReadOnlyList<ClipSegment> Segments { get; }

    private ClipShape(ClipSegment[] segments)
    {
        _segments = segments;
        Segments = Array.AsReadOnly(segments);
    }

    public bool Equals(ClipShape? other) => other is not null && _segments.AsSpan().SequenceEqual(other._segments);
    public override bool Equals(object? obj) => obj is ClipShape other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (ClipSegment segment in _segments) hash.Add(segment);
        return hash.ToHashCode();
    }

    internal static ClipShape ParseCss(string value)
    {
        CssAuthoredToken[] tokens = CssAuthoredTokens.TokenizeExpanded(value)
            .Where(token => token.Kind != CssAuthoredTokenKind.Whitespace).ToArray();
        int index = 0;
        if (tokens.Length == 1 && Take("none")) return None;
        if (!Take("shape(") || !Take("from")) throw Invalid();

        var segments = new List<ClipSegment> { new(Coordinate(), Coordinate()) };
        while (Take(","))
        {
            if (Take("close"))
            {
                if (segments.Count < 2 || !Take(")") || index != tokens.Length) throw Invalid();
                return new ClipShape(segments.ToArray());
            }

            if (segments.Count > 64) throw new FormatException("A shape supports at most 64 line or curve commands.");
            bool cubic = Take("curve");
            if (!cubic && !Take("line")) throw Invalid();
            if (!Take("to")) throw Invalid();

            double x = Coordinate();
            double y = Coordinate();
            if (!cubic)
            {
                segments.Add(new ClipSegment(x, y));
                continue;
            }

            if (!Take("with")) throw Invalid();
            double x1 = Coordinate();
            double y1 = Coordinate();
            if (!Take("/")) throw Invalid();
            segments.Add(new ClipSegment(x, y, x1, y1, Coordinate(), Coordinate()));
        }
        throw Invalid();

        bool Take(string text)
        {
            if (index == tokens.Length || !tokens[index].Text.Equals(text, StringComparison.OrdinalIgnoreCase))
                return false;

            index++;
            return true;
        }

        double Coordinate()
        {
            if (index == tokens.Length) throw Invalid();
            CssAuthoredToken token = tokens[index++];
            if (CssSelectedValueParser.StartsWithMathFunction(token.Text))
            {
                int close = CssAuthoredTokens.FindClose(tokens, index - 1);
                string expression = value.Substring(token.Start, tokens[close].Start + tokens[close].Length - token.Start);
                index = close + 1;
                CssSelectedValueParser.CssMathValue calculated = CssSelectedValueParser.ParseMathExpression(expression);
                if (calculated.Kind != CssSelectedValueParser.CssMathKind.Percentage ||
                    Math.Abs(calculated.Value) > 10_000)
                    throw Invalid();
                return calculated.Value / 100;
            }

            bool percent = token.Kind == CssAuthoredTokenKind.Percentage;
            if (!percent && token.Kind != CssAuthoredTokenKind.Number) throw Invalid();

            string number = percent ? token.Text[..^1] : token.Text;
            if (!CssSelectedValueParser.TryParseCssNumber(number, out double coordinate)) throw Invalid();
            if (!percent && coordinate != 0 || Math.Abs(coordinate) > 10_000) throw Invalid();
            return coordinate / 100;
        }

        static FormatException Invalid() =>
            new("clip-path supports none or one closed shape with percentage coordinates and line or cubic curve segments.");
    }
}
