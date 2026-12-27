namespace Gubb.Styling;

/// <summary>Units accepted for a transform translation.</summary>
public enum TransformLengthUnit
{
    /// <summary>Logical pixels.</summary>
    Pixels,
    /// <summary>Percentage points of the corresponding border-box dimension.</summary>
    Percentage
}

/// <summary>A signed pixel or percentage translation component.</summary>
public readonly record struct TransformLength
{
    /// <summary>The signed amount; percentages use 100 for the full dimension.</summary>
    public double Value { get; }
    /// <summary>The unit of <see cref="Value"/>.</summary>
    public TransformLengthUnit Unit { get; }

    /// <summary>Creates a finite signed translation length.</summary>
    public TransformLength(double value, TransformLengthUnit unit)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (!Enum.IsDefined(unit)) throw new ArgumentOutOfRangeException(nameof(unit));
        Value = value;
        Unit = unit;
    }

    /// <summary>Creates a signed translation in logical pixels.</summary>
    public static TransformLength Pixels(double value) => new(value, TransformLengthUnit.Pixels);
    /// <summary>Creates a signed translation in percentage points.</summary>
    public static TransformLength Percentage(double value) => new(value, TransformLengthUnit.Percentage);
}

/// <summary>The supported axis-aligned transform function kinds.</summary>
public enum TransformOperationKind
{
    /// <summary>Translate both axes.</summary>
    Translate,
    /// <summary>Translate the horizontal axis.</summary>
    TranslateX,
    /// <summary>Translate the vertical axis.</summary>
    TranslateY,
    /// <summary>Scale both axes independently.</summary>
    Scale,
    /// <summary>Scale the horizontal axis.</summary>
    ScaleX,
    /// <summary>Scale the vertical axis.</summary>
    ScaleY
}

/// <summary>One ordered translate or scale function.</summary>
public readonly record struct TransformOperation
{
    private readonly double _xPercentage;
    private readonly double _yPercentage;

    /// <summary>The operation kind.</summary>
    public TransformOperationKind Kind { get; }
    /// <summary>The horizontal translation or scale.</summary>
    public double X { get; }
    /// <summary>The vertical translation or scale.</summary>
    public double Y { get; }
    /// <summary>The horizontal translation unit.</summary>
    public TransformLengthUnit XUnit { get; }
    /// <summary>The vertical translation unit.</summary>
    public TransformLengthUnit YUnit { get; }
    internal double XPixels => Kind is TransformOperationKind.Translate or TransformOperationKind.TranslateX &&
        XUnit == TransformLengthUnit.Pixels ? X : 0;
    internal double XPercentage => Kind is TransformOperationKind.Translate or TransformOperationKind.TranslateX
        ? XUnit == TransformLengthUnit.Percentage ? X : _xPercentage : 0;
    internal double YPixels => Kind is TransformOperationKind.Translate or TransformOperationKind.TranslateY &&
        YUnit == TransformLengthUnit.Pixels ? Y : 0;
    internal double YPercentage => Kind is TransformOperationKind.Translate or TransformOperationKind.TranslateY
        ? YUnit == TransformLengthUnit.Percentage ? Y : _yPercentage : 0;

    private TransformOperation(TransformOperationKind kind, double x, double y,
        TransformLengthUnit xUnit, TransformLengthUnit yUnit, double xPercentage = 0, double yPercentage = 0)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentOutOfRangeException(nameof(x));
        if (!Enum.IsDefined(xUnit)) throw new ArgumentOutOfRangeException(nameof(xUnit));
        if (!Enum.IsDefined(yUnit)) throw new ArgumentOutOfRangeException(nameof(yUnit));
        Kind = kind;
        X = x;
        Y = y;
        XUnit = xUnit;
        YUnit = yUnit;
        _xPercentage = xPercentage;
        _yPercentage = yPercentage;
    }

    /// <summary>Creates a two-axis translation.</summary>
    public static TransformOperation Translate(TransformLength x, TransformLength y) =>
        new(TransformOperationKind.Translate, x.Value, y.Value, x.Unit, y.Unit);
    internal static TransformOperation TranslateComponents(double xPixels, double xPercentage,
        double yPixels, double yPercentage) =>
        new(TransformOperationKind.Translate, xPixels, yPixels, TransformLengthUnit.Pixels,
            TransformLengthUnit.Pixels, xPercentage, yPercentage);
    /// <summary>Creates a horizontal translation.</summary>
    public static TransformOperation TranslateX(TransformLength x) => new(TransformOperationKind.TranslateX, x.Value, 0, x.Unit, default);
    /// <summary>Creates a vertical translation.</summary>
    public static TransformOperation TranslateY(TransformLength y) => new(TransformOperationKind.TranslateY, 0, y.Value, default, y.Unit);
    /// <summary>Creates an independent two-axis scale.</summary>
    public static TransformOperation Scale(double x, double y) => new(TransformOperationKind.Scale, x, y, default, default);
    /// <summary>Creates a uniform scale.</summary>
    public static TransformOperation Scale(double value) => Scale(value, value);
    /// <summary>Creates a horizontal scale.</summary>
    public static TransformOperation ScaleX(double x) => new(TransformOperationKind.ScaleX, x, 1, default, default);
    /// <summary>Creates a vertical scale.</summary>
    public static TransformOperation ScaleY(double y) => new(TransformOperationKind.ScaleY, 1, y, default, default);
}

/// <summary>An immutable ordered list of supported translate and scale functions.</summary>
public sealed class TransformList : IReadOnlyList<TransformOperation>, IEquatable<TransformList>
{
    private readonly TransformOperation[] _operations;
    /// <summary>The CSS <c>none</c> value.</summary>
    public static TransformList None { get; } = new([]);
    /// <summary>Copies the supplied functions in CSS order.</summary>
    public TransformList(params TransformOperation[] operations) =>
        _operations = (TransformOperation[])(operations ?? throw new ArgumentNullException(nameof(operations))).Clone();
    /// <summary>Whether this value is the CSS <c>none</c> value.</summary>
    public bool IsNone => _operations.Length == 0;
    /// <summary>The number of transform functions.</summary>
    public int Count => _operations.Length;
    /// <summary>Gets a function in authored CSS order.</summary>
    public TransformOperation this[int index] => _operations[index];
    /// <summary>Enumerates functions in authored CSS order.</summary>
    public IEnumerator<TransformOperation> GetEnumerator() => ((IEnumerable<TransformOperation>)_operations).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _operations.GetEnumerator();
    internal static TransformList ParseCss(string value) => CssSelectedValueParser.ParseTransformList(value);

    internal string ToCssString()
    {
        if (IsNone) return "none";
        return string.Join(" ", _operations.Select(operation => operation.Kind switch
        {
            TransformOperationKind.Translate => $"translate({Length(operation.X, operation.XUnit)}, {Length(operation.Y, operation.YUnit)})",
            TransformOperationKind.TranslateX => $"translateX({Length(operation.X, operation.XUnit)})",
            TransformOperationKind.TranslateY => $"translateY({Length(operation.Y, operation.YUnit)})",
            TransformOperationKind.Scale => $"scale({Number(operation.X)}, {Number(operation.Y)})",
            TransformOperationKind.ScaleX => $"scaleX({Number(operation.X)})",
            TransformOperationKind.ScaleY => $"scaleY({Number(operation.Y)})",
            _ => throw new InvalidOperationException("The transform operation kind is invalid.")
        }));

        static string Length(double amount, TransformLengthUnit unit) => Number(amount) +
            (unit == TransformLengthUnit.Percentage ? "%" : "px");
        static string Number(double amount) => amount.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Resolves translation percentages against the border-box dimensions.</summary>
    internal (double ScaleX, double ScaleY, double TranslateX, double TranslateY) Resolve(double width, double height)
    {
        if (!double.IsFinite(width) || width < 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (!double.IsFinite(height) || height < 0) throw new ArgumentOutOfRangeException(nameof(height));
        var coefficients = Compose(_operations);
        double translateX = coefficients.TranslateXPixels + coefficients.TranslateXPercentage * width / 100;
        double translateY = coefficients.TranslateYPixels + coefficients.TranslateYPercentage * height / 100;
        return (coefficients.ScaleX, coefficients.ScaleY, translateX, translateY);
    }

    private static (double ScaleX, double ScaleY, double TranslateXPixels, double TranslateXPercentage,
        double TranslateYPixels, double TranslateYPercentage) Compose(ReadOnlySpan<TransformOperation> operations)
    {
        double scaleX = 1;
        double scaleY = 1;
        double translateXPixels = 0;
        double translateXPercentage = 0;
        double translateYPixels = 0;
        double translateYPercentage = 0;
        foreach (TransformOperation operation in operations)
        {
            switch (operation.Kind)
            {
                case TransformOperationKind.Translate:
                    translateXPixels += scaleX * operation.XPixels;
                    translateXPercentage += scaleX * operation.XPercentage;
                    translateYPixels += scaleY * operation.YPixels;
                    translateYPercentage += scaleY * operation.YPercentage;
                    break;
                case TransformOperationKind.TranslateX:
                    translateXPixels += scaleX * operation.XPixels;
                    translateXPercentage += scaleX * operation.XPercentage;
                    break;
                case TransformOperationKind.TranslateY:
                    translateYPixels += scaleY * operation.YPixels;
                    translateYPercentage += scaleY * operation.YPercentage;
                    break;
                case TransformOperationKind.Scale:
                    scaleX *= operation.X;
                    scaleY *= operation.Y;
                    break;
                case TransformOperationKind.ScaleX:
                    scaleX *= operation.X;
                    break;
                case TransformOperationKind.ScaleY:
                    scaleY *= operation.Y;
                    break;
                default:
                    throw new InvalidOperationException("The transform operation kind is invalid.");
            }
        }

        return (scaleX, scaleY, translateXPixels, translateXPercentage, translateYPixels, translateYPercentage);
    }

    internal static TransformList Interpolate(TransformList from, TransformList to, double progress)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (!double.IsFinite(progress)) throw new ArgumentOutOfRangeException(nameof(progress));
        if (progress <= 0) return from;
        if (progress >= 1) return to;
        var result = new List<TransformOperation>(Math.Max(from.Count, to.Count) + 1);
        int pairedCount = Math.Max(from.Count, to.Count);
        int mismatchedIndex = pairedCount;
        for (int index = 0; index < pairedCount; index++)
        {
            bool hasFrom = index < from.Count;
            bool hasTo = index < to.Count;
            TransformOperation fromOperation = hasFrom ? from[index] : IdentityLike(to[index]);
            TransformOperation toOperation = hasTo ? to[index] : IdentityLike(from[index]);
            if (fromOperation.Kind != toOperation.Kind)
            {
                mismatchedIndex = index;
                break;
            }
            result.Add(InterpolateOperation(fromOperation, toOperation, progress));
        }
        if (mismatchedIndex == pairedCount) return new TransformList(result.ToArray());

        // A mismatched suffix interpolates as an axis-aligned mapping. Percentage
        // translation coefficients stay dimension-relative until Resolve receives a box.
        var firstMatrix = Compose(from._operations.AsSpan(mismatchedIndex));
        var secondMatrix = Compose(to._operations.AsSpan(mismatchedIndex));
        double sx = Lerp(firstMatrix.ScaleX, secondMatrix.ScaleX, progress);
        double sy = Lerp(firstMatrix.ScaleY, secondMatrix.ScaleY, progress);
        double txPx = Lerp(firstMatrix.TranslateXPixels, secondMatrix.TranslateXPixels, progress);
        double txPercent = Lerp(firstMatrix.TranslateXPercentage, secondMatrix.TranslateXPercentage, progress);
        double tyPx = Lerp(firstMatrix.TranslateYPixels, secondMatrix.TranslateYPixels, progress);
        double tyPercent = Lerp(firstMatrix.TranslateYPercentage, secondMatrix.TranslateYPercentage, progress);
        result.Add(TransformOperation.TranslateComponents(txPx, txPercent, tyPx, tyPercent));
        result.Add(TransformOperation.Scale(sx, sy));
        return new TransformList(result.ToArray());

        static double Lerp(double a, double b, double amount) => a + (b - a) * amount;

        static TransformOperation IdentityLike(TransformOperation template) => template.Kind switch
        {
            TransformOperationKind.Translate => TransformOperation.Translate(new(0, template.XUnit), new(0, template.YUnit)),
            TransformOperationKind.TranslateX => TransformOperation.TranslateX(new(0, template.XUnit)),
            TransformOperationKind.TranslateY => TransformOperation.TranslateY(new(0, template.YUnit)),
            TransformOperationKind.Scale => TransformOperation.Scale(1, 1),
            TransformOperationKind.ScaleX => TransformOperation.ScaleX(1),
            TransformOperationKind.ScaleY => TransformOperation.ScaleY(1),
            _ => throw new InvalidOperationException("The transform operation kind is invalid.")
        };

        static TransformOperation InterpolateOperation(TransformOperation first, TransformOperation second, double amount)
        {
            double x = Lerp(first.X, second.X, amount);
            double y = Lerp(first.Y, second.Y, amount);
            return first.Kind switch
            {
                TransformOperationKind.Translate => TransformOperation.TranslateComponents(
                    Lerp(first.XPixels, second.XPixels, amount), Lerp(first.XPercentage, second.XPercentage, amount),
                    Lerp(first.YPixels, second.YPixels, amount), Lerp(first.YPercentage, second.YPercentage, amount)),
                TransformOperationKind.TranslateX => TransformOperation.TranslateComponents(
                    Lerp(first.XPixels, second.XPixels, amount), Lerp(first.XPercentage, second.XPercentage, amount), 0, 0),
                TransformOperationKind.TranslateY => TransformOperation.TranslateComponents(
                    0, 0, Lerp(first.YPixels, second.YPixels, amount), Lerp(first.YPercentage, second.YPercentage, amount)),
                TransformOperationKind.Scale => TransformOperation.Scale(x, y),
                TransformOperationKind.ScaleX => TransformOperation.ScaleX(x),
                TransformOperationKind.ScaleY => TransformOperation.ScaleY(y),
                _ => throw new InvalidOperationException("The transform operation kind is invalid.")
            };
        }

    }

    /// <summary>Compares ordered transform functions.</summary>
    public bool Equals(TransformList? other) => other is not null && _operations.SequenceEqual(other._operations);
    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is TransformList other && Equals(other);
    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (TransformOperation operation in _operations)
            hash.Add(operation);
        return hash.ToHashCode();
    }
}
