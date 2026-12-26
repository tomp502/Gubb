using System.Globalization;

namespace Gubb.Assets;

internal enum SvgPathVerb
{
    Move,
    Line,
    Quadratic,
    Cubic,
    Close
}

internal readonly record struct SvgPoint(double X, double Y);

internal readonly record struct SvgPathCommand(
    SvgPathVerb Verb,
    SvgPoint End,
    SvgPoint Control1 = default,
    SvgPoint Control2 = default);

internal static class SvgPathParser
{
    private const double DegreesToRadians = Math.PI / 180;

    public static SvgPathCommand[] Parse(string data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var parser = new Parser(data);
        return parser.Parse();
    }

    private static InvalidDataException InvalidPath() =>
        new("An SVG path contains invalid path data.");

    private sealed class Parser(string data)
    {
        private readonly List<SvgPathCommand> _commands = [];
        private int _position;
        private bool _commandHasArgument;
        private SvgPoint _current;
        private SvgPoint _subpathStart;
        private SvgPoint _lastCubicControl;
        private SvgPoint _lastQuadraticControl;
        private char _previousCommand;

        public SvgPathCommand[] Parse()
        {
            SkipWhitespace();
            if (_position == data.Length)
                throw InvalidPath();

            while (_position < data.Length)
            {
                SkipWhitespace();
                if (_position == data.Length)
                    break;

                if (!IsCommand(data[_position]))
                    throw InvalidPath();

                char command = data[_position++];
                if (_commands.Count == 0 && char.ToUpperInvariant(command) != 'M')
                    throw InvalidPath();

                if (command is 'Z' or 'z')
                {
                    Add(new SvgPathCommand(SvgPathVerb.Close, _subpathStart));
                    _current = _subpathStart;
                    _previousCommand = command;
                    continue;
                }

                ParseCommandArguments(command);
            }

            return _commands.ToArray();
        }

        private void ParseCommandArguments(char command)
        {
            bool relative = char.IsLower(command);
            char upper = char.ToUpperInvariant(command);
            bool first = true;
            _commandHasArgument = false;

            do
            {
                switch (upper)
                {
                    case 'M':
                        ParseMove(relative, first);
                        break;
                    case 'L':
                        ParseLine(relative);
                        break;
                    case 'H':
                        ParseHorizontal(relative);
                        break;
                    case 'V':
                        ParseVertical(relative);
                        break;
                    case 'C':
                        ParseCubic(relative);
                        break;
                    case 'S':
                        ParseSmoothCubic(relative);
                        break;
                    case 'Q':
                        ParseQuadratic(relative);
                        break;
                    case 'T':
                        ParseSmoothQuadratic(relative);
                        break;
                    case 'A':
                        ParseArc(relative);
                        break;
                    default:
                        throw InvalidPath();
                }

                _previousCommand = command;
                first = false;
            }
            while (HasNumber());

        }

        private void ParseMove(bool relative, bool first)
        {
            SvgPoint point = ReadPoint(relative);
            if (first)
            {
                Add(new SvgPathCommand(SvgPathVerb.Move, point));
                _subpathStart = point;
            }
            else
            {
                Add(new SvgPathCommand(SvgPathVerb.Line, point));
            }
            _current = point;
        }

        private void ParseLine(bool relative)
        {
            _current = ReadPoint(relative);
            Add(new SvgPathCommand(SvgPathVerb.Line, _current));
        }

        private void ParseHorizontal(bool relative)
        {
            double x = ReadNumber();
            _current = Point(relative ? _current.X + x : x, _current.Y);
            Add(new SvgPathCommand(SvgPathVerb.Line, _current));
        }

        private void ParseVertical(bool relative)
        {
            double y = ReadNumber();
            _current = Point(_current.X, relative ? _current.Y + y : y);
            Add(new SvgPathCommand(SvgPathVerb.Line, _current));
        }

        private void ParseCubic(bool relative)
        {
            SvgPoint control1 = ReadPoint(relative);
            SvgPoint control2 = ReadPoint(relative);
            SvgPoint end = ReadPoint(relative);
            Add(new SvgPathCommand(SvgPathVerb.Cubic, end, control1, control2));
            _current = end;
            _lastCubicControl = control2;
        }

        private void ParseSmoothCubic(bool relative)
        {
            SvgPoint control1 = IsCubic(_previousCommand)
                ? Reflect(_lastCubicControl, _current)
                : _current;
            SvgPoint control2 = ReadPoint(relative);
            SvgPoint end = ReadPoint(relative);
            Add(new SvgPathCommand(SvgPathVerb.Cubic, end, control1, control2));
            _current = end;
            _lastCubicControl = control2;
        }

        private void ParseQuadratic(bool relative)
        {
            SvgPoint control = ReadPoint(relative);
            SvgPoint end = ReadPoint(relative);
            Add(new SvgPathCommand(SvgPathVerb.Quadratic, end, control));
            _current = end;
            _lastQuadraticControl = control;
        }

        private void ParseSmoothQuadratic(bool relative)
        {
            SvgPoint control = IsQuadratic(_previousCommand)
                ? Reflect(_lastQuadraticControl, _current)
                : _current;
            SvgPoint end = ReadPoint(relative);
            Add(new SvgPathCommand(SvgPathVerb.Quadratic, end, control));
            _current = end;
            _lastQuadraticControl = control;
        }

        private void ParseArc(bool relative)
        {
            double radiusX = ReadNumber();
            double radiusY = ReadNumber();
            double rotation = ReadNumber();
            bool largeArc = ReadFlag();
            bool sweep = ReadFlag();
            SvgPoint end = ReadPoint(relative);

            AppendArc(Math.Abs(radiusX), Math.Abs(radiusY), rotation, largeArc, sweep, end);
            _current = end;
        }

        private void AppendArc(double radiusX, double radiusY, double rotation, bool largeArc, bool sweep, SvgPoint end)
        {
            if (_current == end)
                return;

            if (radiusX == 0 || radiusY == 0)
            {
                Add(new SvgPathCommand(SvgPathVerb.Line, end));
                return;
            }

            double phi = Math.IEEERemainder(rotation, 360) * DegreesToRadians;
            double cosine = Math.Cos(phi);
            double sine = Math.Sin(phi);
            double halfX = _current.X / 2 - end.X / 2;
            double halfY = _current.Y / 2 - end.Y / 2;
            double xPrime = cosine * halfX + sine * halfY;
            double yPrime = -sine * halfX + cosine * halfY;
            EnsureFinite(xPrime, yPrime);

            double scale = Math.Max(Math.Max(radiusX, radiusY), Math.Max(Math.Abs(xPrime), Math.Abs(yPrime)));
            double scaledRadiusX = radiusX / scale;
            double scaledRadiusY = radiusY / scale;
            double scaledX = xPrime / scale;
            double scaledY = yPrime / scale;
            double normalizedX = scaledX / scaledRadiusX;
            double normalizedY = scaledY / scaledRadiusY;
            double lambda = normalizedX * normalizedX + normalizedY * normalizedY;
            EnsureFinite(lambda);

            if (lambda > 1)
            {
                double radiusScale = Math.Sqrt(lambda);
                scaledRadiusX *= radiusScale;
                scaledRadiusY *= radiusScale;
                lambda = 1;
            }

            double coefficient = Math.Sqrt(Math.Max(0, (1 - lambda) / lambda));
            if (largeArc == sweep)
                coefficient = -coefficient;

            double centrePrimeX = coefficient * scaledRadiusX * (scaledY / scaledRadiusY) * scale;
            double centrePrimeY = coefficient * -scaledRadiusY * (scaledX / scaledRadiusX) * scale;
            double centreX = cosine * centrePrimeX - sine * centrePrimeY + (_current.X / 2 + end.X / 2);
            double centreY = sine * centrePrimeX + cosine * centrePrimeY + (_current.Y / 2 + end.Y / 2);
            EnsureFinite(centreX, centreY);

            radiusX = scaledRadiusX * scale;
            radiusY = scaledRadiusY * scale;
            EnsureFinite(radiusX, radiusY);

            double startAngle = Angle(1, 0,
                (scaledX - centrePrimeX / scale) / scaledRadiusX,
                (scaledY - centrePrimeY / scale) / scaledRadiusY);
            double deltaAngle = Angle(
                (scaledX - centrePrimeX / scale) / scaledRadiusX,
                (scaledY - centrePrimeY / scale) / scaledRadiusY,
                (-scaledX - centrePrimeX / scale) / scaledRadiusX,
                (-scaledY - centrePrimeY / scale) / scaledRadiusY);

            if (!sweep && deltaAngle > 0)
                deltaAngle -= 2 * Math.PI;
            else if (sweep && deltaAngle < 0)
                deltaAngle += 2 * Math.PI;

            int segments = (int)Math.Ceiling(Math.Abs(deltaAngle) / (Math.PI / 2));
            if (segments == 0)
                return;

            double step = deltaAngle / segments;
            double angle = startAngle;
            for (int segment = 0; segment < segments; segment++)
            {
                double nextAngle = angle + step;
                AppendArcCubic(radiusX, radiusY, cosine, sine, centreX, centreY,
                    angle, nextAngle, segment == segments - 1 ? end : null);
                angle = nextAngle;
            }
        }

        private void AppendArcCubic(double radiusX, double radiusY, double cosine, double sine,
            double centreX, double centreY, double startAngle, double endAngle, SvgPoint? exactEnd)
        {
            double alpha = 4d / 3 * Math.Tan((endAngle - startAngle) / 4);
            SvgPoint startUnit = new(Math.Cos(startAngle), Math.Sin(startAngle));
            SvgPoint endUnit = new(Math.Cos(endAngle), Math.Sin(endAngle));
            SvgPoint control1 = TransformArcPoint(
                startUnit.X - alpha * startUnit.Y,
                startUnit.Y + alpha * startUnit.X,
                radiusX, radiusY, cosine, sine, centreX, centreY);
            SvgPoint control2 = TransformArcPoint(
                endUnit.X + alpha * endUnit.Y,
                endUnit.Y - alpha * endUnit.X,
                radiusX, radiusY, cosine, sine, centreX, centreY);
            SvgPoint end = exactEnd ?? TransformArcPoint(
                endUnit.X, endUnit.Y, radiusX, radiusY, cosine, sine, centreX, centreY);

            Add(new SvgPathCommand(SvgPathVerb.Cubic, end, control1, control2));
            _current = end;
        }

        private double ReadNumber()
        {
            SkipArgumentSeparator();

            int start = _position;
            if (_position < data.Length && data[_position] is '+' or '-')
                _position++;

            bool hasDigits = ReadDigits();
            if (_position < data.Length && data[_position] == '.')
            {
                _position++;
                hasDigits |= ReadDigits();
            }

            if (!hasDigits)
                throw InvalidPath();

            if (_position < data.Length && data[_position] is 'e' or 'E')
            {
                _position++;
                if (_position < data.Length && data[_position] is '+' or '-')
                    _position++;
                if (!ReadDigits())
                    throw InvalidPath();
            }

            ReadOnlySpan<char> token = data.AsSpan(start, _position - start);
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
                throw InvalidPath();

            _commandHasArgument = true;
            return value;
        }

        private bool ReadFlag()
        {
            SkipArgumentSeparator();

            if (_position == data.Length || data[_position] is not ('0' or '1'))
                throw InvalidPath();

            _commandHasArgument = true;
            return data[_position++] == '1';
        }

        private SvgPoint ReadPoint(bool relative)
        {
            double x = ReadNumber();
            double y = ReadNumber();
            return relative ? Point(_current.X + x, _current.Y + y) : Point(x, y);
        }

        private bool ReadDigits()
        {
            int start = _position;
            while (_position < data.Length && char.IsAsciiDigit(data[_position]))
                _position++;
            return _position != start;
        }

        private bool HasNumber()
        {
            int position = _position;
            SkipWhitespace();
            if (_position < data.Length && data[_position] == ',')
            {
                _position++;
                SkipWhitespace();
            }

            bool hasNumber = _position < data.Length && data[_position] is '+' or '-' or '.' ||
                _position < data.Length && char.IsAsciiDigit(data[_position]);
            _position = position;
            return hasNumber;
        }

        private void SkipArgumentSeparator()
        {
            SkipWhitespace();
            if (_position >= data.Length || data[_position] != ',')
                return;

            if (!_commandHasArgument)
                throw InvalidPath();

            _position++;
            SkipWhitespace();
        }

        private void SkipWhitespace()
        {
            while (_position < data.Length && data[_position] is ' ' or '\t' or '\r' or '\n')
                _position++;
        }

        private void Add(SvgPathCommand command)
        {
            _commands.Add(command);
        }

        private static void EnsureFinite(params double[] values)
        {
            if (values.Any(value => !double.IsFinite(value)))
                throw InvalidPath();
        }

        private static SvgPoint Point(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y))
                throw InvalidPath();
            return new SvgPoint(x, y);
        }

        private static SvgPoint Reflect(SvgPoint control, SvgPoint around) =>
            Point(2 * around.X - control.X, 2 * around.Y - control.Y);

        private static bool IsCubic(char command) => char.ToUpperInvariant(command) is 'C' or 'S';
        private static bool IsQuadratic(char command) => char.ToUpperInvariant(command) is 'Q' or 'T';

        private static bool IsCommand(char character) => character is
            'M' or 'm' or 'L' or 'l' or 'H' or 'h' or 'V' or 'v' or 'C' or 'c' or 'S' or 's' or
            'Q' or 'q' or 'T' or 't' or 'A' or 'a' or 'Z' or 'z';

        private static double Angle(double ux, double uy, double vx, double vy) =>
            Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);

        private static SvgPoint TransformArcPoint(double x, double y, double radiusX, double radiusY,
            double cosine, double sine, double centreX, double centreY) =>
            Point(centreX + cosine * radiusX * x - sine * radiusY * y,
                centreY + sine * radiusX * x + cosine * radiusY * y);
    }
}
