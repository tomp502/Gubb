using Gubb.Styling;
using System.Collections;

namespace Gubb.Layout;

/// <summary>The unit or intrinsic keyword carried by a <see cref="LayoutLength"/>.</summary>
public enum LayoutLengthKind
{
    /// <summary>A logical-pixel length.</summary>
    Pixels,
    /// <summary>Size from the element's content or layout context.</summary>
    Auto,
    /// <summary>A percentage of the applicable containing size.</summary>
    Percentage,
    /// <summary>The minimum-content intrinsic size.</summary>
    MinContent,
    /// <summary>The maximum-content intrinsic size.</summary>
    MaxContent,
    /// <summary>No upper bound, where accepted by a property.</summary>
    None,
    /// <summary>A multiple of the element's computed font size.</summary>
    Em,
    /// <summary>A multiple of the root font size.</summary>
    Rem,
    /// <summary>A calculation evaluated when the required dimensions and font sizes are known.</summary>
    Calculated
}

/// <summary>How an element is positioned in normal flow or relative to its containing block.</summary>
public enum PositionMode
{
    /// <summary>Keep the element in normal flow.</summary>
    Static,
    /// <summary>Keep its normal-flow space and apply inset offsets to its rendered position.</summary>
    Relative,
    /// <summary>Remove it from normal flow and position it from inset edges.</summary>
    Absolute
}

/// <summary>The unit carried by a <see cref="LayoutInset"/>.</summary>
public enum LayoutInsetKind
{
    /// <summary>A logical-pixel offset.</summary>
    Pixels,
    /// <summary>Allow the layout algorithm to choose the offset.</summary>
    Auto,
    /// <summary>A percentage of the containing block's relevant dimension.</summary>
    Percentage,
    /// <summary>A multiple of the element's computed font size.</summary>
    Em,
    /// <summary>A multiple of the root font size.</summary>
    Rem
}

/// <summary>A finite offset used to position an element relative to its containing block.</summary>
public readonly struct LayoutInset : IEquatable<LayoutInset>
{
    private LayoutInset(LayoutInsetKind kind, double value = 0) => (Kind, Value) = (kind, value);
    /// <summary>Gets the automatic inset value.</summary>
    public static LayoutInset Auto { get; } = new(LayoutInsetKind.Auto);
    /// <summary>Creates an inset in logical pixels. Negative values are allowed.</summary>
    /// <param name="value">A finite pixel offset.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not finite.</exception>
    public static LayoutInset Pixels(double value) => Numeric(LayoutInsetKind.Pixels, value);
    /// <summary>Creates an inset as a percentage of its containing block.</summary>
    /// <param name="value">A finite percentage, where 100 represents the full relevant dimension.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not finite.</exception>
    public static LayoutInset Percentage(double value) => Numeric(LayoutInsetKind.Percentage, value);
    /// <summary>Creates an inset as a multiple of the element's computed font size.</summary>
    /// <param name="value">A finite multiplier.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not finite.</exception>
    public static LayoutInset Em(double value) => Numeric(LayoutInsetKind.Em, value);
    /// <summary>Creates an inset as a multiple of the root font size.</summary>
    /// <param name="value">A finite multiplier.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not finite.</exception>
    public static LayoutInset Rem(double value) => Numeric(LayoutInsetKind.Rem, value);
    private static LayoutInset Numeric(LayoutInsetKind kind, double value)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), "A layout inset must be finite.");
        return new(kind, value);
    }
    /// <summary>Gets the unit or automatic mode.</summary>
    public LayoutInsetKind Kind { get; }
    /// <summary>Gets the numeric value; it is zero for <see cref="Auto"/>.</summary>
    public double Value { get; }
    /// <summary>Gets whether this inset uses automatic positioning.</summary>
    public bool IsAuto => Kind == LayoutInsetKind.Auto;
    /// <summary>Compares both the unit and numeric value.</summary>
    public bool Equals(LayoutInset other) => Kind == other.Kind && Value.Equals(other.Value);
    /// <summary>Compares this inset with another object.</summary>
    public override bool Equals(object? obj) => obj is LayoutInset other && Equals(other);
    /// <summary>Returns a hash code based on the unit and value.</summary>
    public override int GetHashCode() => HashCode.Combine(Kind, Value);
    /// <summary>Tests two insets for equality.</summary>
    public static bool operator ==(LayoutInset left, LayoutInset right) => left.Equals(right);
    /// <summary>Tests two insets for inequality.</summary>
    public static bool operator !=(LayoutInset left, LayoutInset right) => !left.Equals(right);
}

/// <summary>A layout length or intrinsic sizing keyword. Registered properties decide which units and values they accept.</summary>
    public readonly struct LayoutLength : IEquatable<LayoutLength>
{
    private readonly LengthCalculation? _calculation;
    private LayoutLength(LayoutLengthKind kind, double value = 0) => (Kind, Value, _calculation) = (kind, value, null);
    private LayoutLength(LengthCalculation calculation) => (Kind, Value, _calculation) = (LayoutLengthKind.Calculated, 0, calculation);
    /// <summary>Gets the automatic size value.</summary>
    public static LayoutLength Auto { get; } = new(LayoutLengthKind.Auto);
    /// <summary>Gets the minimum-content intrinsic size.</summary>
    public static LayoutLength MinContent { get; } = new(LayoutLengthKind.MinContent);
    /// <summary>Gets the maximum-content intrinsic size.</summary>
    public static LayoutLength MaxContent { get; } = new(LayoutLengthKind.MaxContent);
    /// <summary>Gets the unbounded value accepted by maximum-size properties.</summary>
    public static LayoutLength None { get; } = new(LayoutLengthKind.None);
    /// <summary>Creates a length in logical pixels.</summary>
    /// <param name="value">A finite, non-negative pixel amount.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative or non-finite.</exception>
    public static LayoutLength Pixels(double value) => Numeric(LayoutLengthKind.Pixels, value);
    /// <summary>Creates a percentage length.</summary>
    /// <param name="value">A finite, non-negative percentage, where 100 represents the full containing size.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative or non-finite.</exception>
    public static LayoutLength Percentage(double value) => Numeric(LayoutLengthKind.Percentage, value);
    /// <summary>Creates a length as a multiple of the element's computed font size.</summary>
    /// <param name="value">A finite, non-negative multiplier.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative or non-finite.</exception>
    public static LayoutLength Em(double value) => Numeric(LayoutLengthKind.Em, value);
    /// <summary>Creates a length as a multiple of the root font size.</summary>
    /// <param name="value">A finite, non-negative multiplier.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative or non-finite.</exception>
    public static LayoutLength Rem(double value) => Numeric(LayoutLengthKind.Rem, value);

    /// <summary>Combines logical pixels, percentages and font-relative terms for resolution during layout.</summary>
    /// <param name="pixels">The logical-pixel term. For example, use -12 with a percentage of 100 to reserve 12 logical pixels.</param>
    /// <param name="percentage">The percentage term, where 100 represents the full containing size.</param>
    /// <param name="em">The multiple of the element's computed font size.</param>
    /// <param name="rem">The multiple of the root font size.</param>
    /// <returns>A simple typed length when one unit remains, or a calculated length when units are mixed.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A coefficient is non-finite or the only non-zero term is negative.</exception>
    public static LayoutLength Calc(double pixels = 0, double percentage = 0, double em = 0, double rem = 0) =>
        Linear(pixels, percentage, em, rem);

    /// <summary>Uses the smaller of two numeric lengths after their units are resolved.</summary>
    /// <exception cref="ArgumentException">Either value is not numeric.</exception>
    public static LayoutLength Min(LayoutLength first, LayoutLength second) =>
        Combine(LayoutLengthOperation.Min, [RequireCalculatedInput(first), RequireCalculatedInput(second)]);

    /// <summary>Uses the larger of two numeric lengths after their units are resolved.</summary>
    /// <exception cref="ArgumentException">Either value is not numeric.</exception>
    public static LayoutLength Max(LayoutLength first, LayoutLength second) =>
        Combine(LayoutLengthOperation.Max, [RequireCalculatedInput(first), RequireCalculatedInput(second)]);

    /// <summary>Clamps a preferred numeric length between lower and upper lengths after resolving their units.</summary>
    /// <exception cref="ArgumentException">A value is not numeric.</exception>
    public static LayoutLength Clamp(LayoutLength minimum, LayoutLength preferred, LayoutLength maximum) =>
        Combine(LayoutLengthOperation.Clamp,
            [RequireCalculatedInput(minimum), RequireCalculatedInput(preferred), RequireCalculatedInput(maximum)]);

    private static LayoutLength Numeric(LayoutLengthKind kind, double value)
    {
        if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value), "A layout length must be finite and non-negative.");
        return new(kind, value);
    }
    internal static LayoutLength Spacing(LayoutLengthKind kind, double value)
    {
        if (kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem) || !double.IsFinite(value))
            throw new ArgumentOutOfRangeException(nameof(value), "A spacing length must use pixels, em or rem and be finite.");
        return new(kind, value);
    }

    internal static LayoutLength Add(LayoutLength left, LayoutLength right, bool subtract)
    {
        left = RequireCalculatedInput(left);
        right = RequireCalculatedInput(right);
        if (TryGetLinear(left, out double lp, out double lpercent, out double lem, out double lrem) &&
            TryGetLinear(right, out double rp, out double rpercent, out double rem, out double rr))
        {
            double sign = subtract ? -1 : 1;
            return Linear(lp + sign * rp, lpercent + sign * rpercent, lem + sign * rem, lrem + sign * rr,
                allowSignedSingleTerm: true);
        }
        return Combine(subtract ? LayoutLengthOperation.Subtract : LayoutLengthOperation.Add, [left, right]);
    }

    internal static LayoutLength Scale(LayoutLength length, double factor)
    {
        length = RequireCalculatedInput(length);
        if (!double.IsFinite(factor)) throw new ArgumentOutOfRangeException(nameof(factor));
        if (TryGetLinear(length, out double pixels, out double percentage, out double em, out double rem))
            return Linear(pixels * factor, percentage * factor, em * factor, rem * factor,
                allowSignedSingleTerm: true);
        return Combine(LayoutLengthOperation.Scale, [length], factor);
    }

    internal static LayoutLength Minimum(IReadOnlyList<LayoutLength> values) =>
        Combine(LayoutLengthOperation.Min, values.Select(RequireCalculatedInput).ToArray());

    internal static LayoutLength Maximum(IReadOnlyList<LayoutLength> values) =>
        Combine(LayoutLengthOperation.Max, values.Select(RequireCalculatedInput).ToArray());

    internal static LayoutLength CalculatedValue(LayoutLengthOperation operation, IReadOnlyList<LayoutLength> values,
        double scale = 0) => Combine(operation, values.Select(RequireCalculatedInput).ToArray(), scale);

    internal static LayoutLength SignedTerm(LayoutLengthKind kind, double value)
    {
        if (!double.IsFinite(value) || kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem))
            throw new ArgumentOutOfRangeException(nameof(value), "A calculated length term must be a finite numeric length.");
        return CalculatedLinear(kind == LayoutLengthKind.Pixels ? value : 0,
            kind == LayoutLengthKind.Percentage ? value : 0,
            kind == LayoutLengthKind.Em ? value : 0,
            kind == LayoutLengthKind.Rem ? value : 0);
    }

    internal static LayoutLength CalculatedLinear(double pixels, double percentage, double em, double rem)
    {
        if (!double.IsFinite(pixels) || !double.IsFinite(percentage) || !double.IsFinite(em) || !double.IsFinite(rem))
            throw new ArgumentOutOfRangeException(nameof(pixels), "Calculated length coefficients must be finite.");
        return new LayoutLength(new LengthCalculation(LayoutLengthOperation.Linear, pixels, percentage, em, rem));
    }

    private static LayoutLength Linear(double pixels, double percentage, double em, double rem,
        bool allowSignedSingleTerm = false)
    {
        if (!double.IsFinite(pixels) || !double.IsFinite(percentage) || !double.IsFinite(em) || !double.IsFinite(rem))
            throw new ArgumentOutOfRangeException(nameof(pixels), "Calculated length coefficients must be finite.");

        int units = (pixels != 0 ? 1 : 0) + (percentage != 0 ? 1 : 0) + (em != 0 ? 1 : 0) + (rem != 0 ? 1 : 0);
        if (units <= 1)
        {
            if (pixels != 0 || units == 0) return MakeLinearTerm(LayoutLengthKind.Pixels, pixels, allowSignedSingleTerm);
            if (percentage != 0) return MakeLinearTerm(LayoutLengthKind.Percentage, percentage, allowSignedSingleTerm);
            if (em != 0) return MakeLinearTerm(LayoutLengthKind.Em, em, allowSignedSingleTerm);
            return MakeLinearTerm(LayoutLengthKind.Rem, rem, allowSignedSingleTerm);
        }

        return new LayoutLength(new LengthCalculation(LayoutLengthOperation.Linear,
            pixels, percentage, em, rem));
    }

    private static LayoutLength MakeLinearTerm(LayoutLengthKind kind, double value, bool allowSigned)
    {
        if (value < 0 && allowSigned) return SignedTerm(kind, value);
        return Numeric(kind, value);
    }

    private static LayoutLength Combine(LayoutLengthOperation operation, IReadOnlyList<LayoutLength> values,
        double scale = 0)
    {
        int expected = operation == LayoutLengthOperation.Clamp ? 3 : operation == LayoutLengthOperation.Scale ? 1 : -1;
        if (expected >= 0 && values.Count != expected || operation is LayoutLengthOperation.Min or LayoutLengthOperation.Max && values.Count < 2)
            throw new ArgumentException("A calculated length operation has the wrong number of values.", nameof(values));

        var calculation = new LengthCalculation(operation, scale: scale, values: values);
        if (calculation.NodeCount > LengthCalculation.MaximumNodes || calculation.Depth > LengthCalculation.MaximumDepth)
            throw new ArgumentOutOfRangeException(nameof(values), "A calculated length exceeds its expression limits.");
        return new LayoutLength(calculation);
    }

    private static LayoutLength RequireCalculatedInput(LayoutLength value)
    {
        if (value.Kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or
            LayoutLengthKind.Rem or LayoutLengthKind.Calculated))
            throw new ArgumentException("Calculated lengths accept only numeric lengths.", nameof(value));
        return value;
    }

    private static bool TryGetLinear(LayoutLength value, out double pixels, out double percentage, out double em, out double rem)
    {
        pixels = percentage = em = rem = 0;
        if (value.Kind == LayoutLengthKind.Calculated && value._calculation is { Operation: LayoutLengthOperation.Linear } calculation)
        {
            pixels = calculation.Pixels;
            percentage = calculation.Percentage;
            em = calculation.Em;
            rem = calculation.Rem;
            return true;
        }
        switch (value.Kind)
        {
            case LayoutLengthKind.Pixels: pixels = value.Value; return true;
            case LayoutLengthKind.Percentage: percentage = value.Value; return true;
            case LayoutLengthKind.Em: em = value.Value; return true;
            case LayoutLengthKind.Rem: rem = value.Value; return true;
            default: return false;
        }
    }

    internal bool TryGetSingleLinearTerm(out LayoutLengthKind kind, out double value)
    {
        kind = default;
        value = 0;
        if (Kind != LayoutLengthKind.Calculated || _calculation is not { Operation: LayoutLengthOperation.Linear } calculation)
            return false;

        int terms = (calculation.Pixels != 0 ? 1 : 0) + (calculation.Percentage != 0 ? 1 : 0) +
            (calculation.Em != 0 ? 1 : 0) + (calculation.Rem != 0 ? 1 : 0);
        if (terms != 1) return false;

        if (calculation.Pixels != 0) (kind, value) = (LayoutLengthKind.Pixels, calculation.Pixels);
        else if (calculation.Percentage != 0) (kind, value) = (LayoutLengthKind.Percentage, calculation.Percentage);
        else if (calculation.Em != 0) (kind, value) = (LayoutLengthKind.Em, calculation.Em);
        else (kind, value) = (LayoutLengthKind.Rem, calculation.Rem);
        return true;
    }

    internal LengthCalculation? Calculation => _calculation;
    internal bool IsValidCalculated => Kind != LayoutLengthKind.Calculated ||
        _calculation is { NodeCount: <= LengthCalculation.MaximumNodes, Depth: <= LengthCalculation.MaximumDepth };
    internal bool HasPercentageTerm => Kind == LayoutLengthKind.Percentage || _calculation?.HasPercentageTerm == true;

    internal double? ResolveCalculated(double? percentageBasis, double fontSize, double rootFontSize)
    {
        if (Kind != LayoutLengthKind.Calculated || _calculation is null)
            return Kind switch
            {
                LayoutLengthKind.Pixels => Value,
                LayoutLengthKind.Percentage => percentageBasis * Value / 100,
                LayoutLengthKind.Em => fontSize * Value,
                LayoutLengthKind.Rem => rootFontSize * Value,
                _ => throw new InvalidOperationException("The value is not a numeric layout length.")
            };
        return _calculation.Resolve(percentageBasis, fontSize, rootFontSize);
    }
    /// <summary>Gets the unit or intrinsic sizing keyword.</summary>
    public LayoutLengthKind Kind { get; }
    /// <summary>Gets whether this length uses <see cref="LayoutLengthKind.Auto"/>.</summary>
    public bool IsAuto => Kind == LayoutLengthKind.Auto;
    /// <summary>Gets the amount in the specified unit, or zero for a keyword or calculated expression.</summary>
    /// <remarks>Check <see cref="Kind"/> before reading this property. A calculated expression needs layout information to resolve its size. A margin can have a negative amount.</remarks>
    public double Value { get; }
    /// <summary>Compares units and values, including the expression for calculated lengths.</summary>
    public bool Equals(LayoutLength other) => Kind == other.Kind &&
        (Kind == LayoutLengthKind.Calculated ? Equals(_calculation, other._calculation) : Value.Equals(other.Value));
    /// <summary>Compares this length with another object.</summary>
    public override bool Equals(object? obj) => obj is LayoutLength other && Equals(other);
    /// <summary>Returns a hash code based on the kind and value.</summary>
    public override int GetHashCode() => Kind == LayoutLengthKind.Calculated
        ? HashCode.Combine(Kind, _calculation) : HashCode.Combine(Kind, Value);
    /// <summary>Tests two lengths for equality.</summary>
    public static bool operator ==(LayoutLength left, LayoutLength right) => left.Equals(right);
    /// <summary>Tests two lengths for inequality.</summary>
    public static bool operator !=(LayoutLength left, LayoutLength right) => !left.Equals(right);
}

internal enum LayoutLengthOperation : byte { Linear, Add, Subtract, Scale, Min, Max, Clamp }

internal sealed class LengthCalculation : IEquatable<LengthCalculation>
{
    internal const int MaximumNodes = 256;
    internal const int MaximumDepth = 32;
    private readonly LayoutLength[] _values;

    internal LayoutLengthOperation Operation { get; }
    internal double Pixels { get; }
    internal double Percentage { get; }
    internal double Em { get; }
    internal double Rem { get; }
    internal double Scale { get; }
    internal IReadOnlyList<LayoutLength> Values => _values;
    internal bool HasPercentageTerm => Operation == LayoutLengthOperation.Linear
        ? Percentage != 0
        : _values.Any(value => value.HasPercentageTerm);
    internal int NodeCount => 1 + _values.Sum(value => value.Calculation?.NodeCount ?? 1);
    internal int Depth => 1 + _values.Select(value => value.Calculation?.Depth ?? 0).DefaultIfEmpty().Max();

    internal LengthCalculation(LayoutLengthOperation operation, double pixels = 0, double percentage = 0,
        double em = 0, double rem = 0, double scale = 0, IReadOnlyList<LayoutLength>? values = null)
    {
        Operation = operation;
        Pixels = pixels;
        Percentage = percentage;
        Em = em;
        Rem = rem;
        Scale = scale;
        _values = values?.ToArray() ?? [];
        if (_values.Length > MaximumNodes || !double.IsFinite(pixels) || !double.IsFinite(percentage) ||
            !double.IsFinite(em) || !double.IsFinite(rem) || !double.IsFinite(scale))
            throw new ArgumentOutOfRangeException(nameof(values), "Calculated length data must be finite and bounded.");
    }

    internal double? Resolve(double? percentageBasis, double fontSize, double rootFontSize)
    {
        double? Resolve(LayoutLength length) => length.ResolveCalculated(percentageBasis, fontSize, rootFontSize);
        return Operation switch
        {
            LayoutLengthOperation.Linear => Pixels + (Percentage == 0 ? 0 : percentageBasis * Percentage / 100) + fontSize * Em + rootFontSize * Rem,
            LayoutLengthOperation.Add => Resolve(_values[0]) + Resolve(_values[1]),
            LayoutLengthOperation.Subtract => Resolve(_values[0]) - Resolve(_values[1]),
            LayoutLengthOperation.Scale => Resolve(_values[0]) * Scale,
            LayoutLengthOperation.Min => ResolveExtremum(Resolve, minimum: true),
            LayoutLengthOperation.Max => ResolveExtremum(Resolve, minimum: false),
            LayoutLengthOperation.Clamp => ResolveClamp(Resolve),
            _ => throw new InvalidOperationException("Unknown calculated length operation.")
        };

        double? ResolveExtremum(Func<LayoutLength, double?> resolve, bool minimum)
        {
            double?[] values = _values.Select(resolve).ToArray();
            if (values.Any(value => !value.HasValue)) return null;
            return minimum ? values.Min(value => value!.Value) : values.Max(value => value!.Value);
        }

        double? ResolveClamp(Func<LayoutLength, double?> resolve)
        {
            double? minimum = resolve(_values[0]);
            double? preferred = resolve(_values[1]);
            double? maximum = resolve(_values[2]);
            if (minimum is null || preferred is null || maximum is null) return null;
            return Math.Max(minimum.Value, Math.Min(preferred.Value, maximum.Value));
        }
    }


    public bool Equals(LengthCalculation? other) => other is not null && Operation == other.Operation &&
        Pixels.Equals(other.Pixels) && Percentage.Equals(other.Percentage) && Em.Equals(other.Em) && Rem.Equals(other.Rem) &&
        Scale.Equals(other.Scale) && _values.SequenceEqual(other._values);
    public override bool Equals(object? obj) => obj is LengthCalculation other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Operation); hash.Add(Pixels); hash.Add(Percentage); hash.Add(Em); hash.Add(Rem); hash.Add(Scale);
        foreach (LayoutLength value in _values) hash.Add(value);
        return hash.ToHashCode();
    }
}

/// <summary>The display mode used to place an element and lay out its children.</summary>
public enum LayoutDisplay
{
    /// <summary>Place inline content within line flow.</summary>
    Inline,
    /// <summary>Place the element as a block in normal flow.</summary>
    Block,
    /// <summary>Lay out the children using a flex container.</summary>
    Flex,
    /// <summary>Exclude the element and its descendants from layout and drawing.</summary>
    None,
    /// <summary>Place a list item with a generated marker.</summary>
    ListItem,
    /// <summary>Lay out children using the supported grid model.</summary>
    Grid,
    /// <summary>Lay out children using the supported table model.</summary>
    Table,
    /// <summary>Group rows in the table header.</summary>
    TableHeaderGroup,
    /// <summary>Group rows in the table body.</summary>
    TableRowGroup,
    /// <summary>Group rows in the table footer.</summary>
    TableFooterGroup,
    /// <summary>Lay out children as table cells in a row.</summary>
    TableRow,
    /// <summary>Lay out the element as a table cell.</summary>
    TableCell,
    /// <summary>Group table column definitions.</summary>
    TableColumnGroup,
    /// <summary>Define a table column's sizing.</summary>
    TableColumn
}

/// <summary>The generated marker for a <see cref="LayoutDisplay.ListItem"/>.</summary>
public enum ListStyleType
{
    /// <summary>A filled circular marker.</summary>
    Disc,
    /// <summary>A decimal sequence marker.</summary>
    Decimal,
    /// <summary>No marker.</summary>
    None
}

/// <summary>How content outside an element's box is displayed or made scrollable.</summary>
public enum OverflowMode
{
    /// <summary>Allow content to paint outside the element; no scroll offset is exposed.</summary>
    Visible,
    /// <summary>Clip overflowing content and expose scrolling when content exceeds the viewport.</summary>
    Auto,
    /// <summary>Clip overflowing content without exposing scrollbars or scrolling.</summary>
    Clip,
    /// <summary>Clip overflowing content while retaining a programmatic scroll viewport.</summary>
    Hidden
}

/// <summary>Whether declared dimensions apply to the content box or include padding and borders.</summary>
public enum LayoutBoxSizing
{
    /// <summary>Width and height describe the content box.</summary>
    ContentBox,
    /// <summary>Width and height include padding and borders.</summary>
    BorderBox
}

/// <summary>Cross-axis alignment for flex items.</summary>
public enum FlexAlignItems
{
    /// <summary>Stretch items across the available cross-axis space.</summary>
    Stretch,
    /// <summary>Centre items on the cross axis.</summary>
    Center,
    /// <summary>Align items to the cross-axis start.</summary>
    FlexStart,
    /// <summary>Align items to the cross-axis end.</summary>
    FlexEnd,
    /// <summary>Align the first text baselines of flex items.</summary>
    Baseline
}

/// <summary>Main-axis direction for a flex container.</summary>
public enum FlexDirection
{
    /// <summary>Lay out items from left to right.</summary>
    Row,
    /// <summary>Lay out items from top to bottom.</summary>
    Column,
    /// <summary>Lay out items from right to left.</summary>
    RowReverse,
    /// <summary>Lay out items from bottom to top.</summary>
    ColumnReverse
}

/// <summary>Whether flex items remain on one line or may form additional lines.</summary>
public enum FlexWrap
{
    /// <summary>Keep items on one flex line.</summary>
    NoWrap,
    /// <summary>Place items that do not fit on additional flex lines.</summary>
    Wrap
}

/// <summary>Distribution of free space along a flex line or across grid columns.</summary>
public enum FlexJustifyContent
{
    /// <summary>Pack items at the main-axis start.</summary>
    FlexStart,
    /// <summary>Pack items at the main-axis end.</summary>
    FlexEnd,
    /// <summary>Centre the group of items.</summary>
    Center,
    /// <summary>Put equal space between adjacent items.</summary>
    SpaceBetween,
    /// <summary>Put equal space around each item.</summary>
    SpaceAround,
    /// <summary>Put equal space between items and at both ends.</summary>
    SpaceEvenly,
    /// <summary>Align flex items to the start or distribute remaining grid width among automatic columns.</summary>
    Normal
}

/// <summary>Distribution of flex lines along the cross axis.</summary>
public enum FlexAlignContent
{
    /// <summary>Stretch lines across available cross-axis space.</summary>
    Stretch,
    /// <summary>Pack lines at the cross-axis start.</summary>
    FlexStart,
    /// <summary>Pack lines at the cross-axis end.</summary>
    FlexEnd,
    /// <summary>Centre the group of lines.</summary>
    Center,
    /// <summary>Put equal space between adjacent lines.</summary>
    SpaceBetween,
    /// <summary>Put equal space around each line.</summary>
    SpaceAround,
    /// <summary>Put equal space between lines and at both ends.</summary>
    SpaceEvenly
}

/// <summary>Per-item override for cross-axis flex alignment.</summary>
public enum FlexAlignSelf
{
    /// <summary>Use the flex container's <see cref="FlexAlignItems"/> value.</summary>
    Auto,
    /// <summary>Stretch the item across available cross-axis space.</summary>
    Stretch,
    /// <summary>Centre the item on the cross axis.</summary>
    Center,
    /// <summary>Align the item to the cross-axis start.</summary>
    FlexStart,
    /// <summary>Align the item to the cross-axis end.</summary>
    FlexEnd,
    /// <summary>Align the item's first text baseline with the flex line.</summary>
    Baseline
}

/// <summary>Alignment of grid items within their cells.</summary>
public enum GridJustifyItems
{
    /// <summary>Use the layout default for item alignment.</summary>
    Normal,
    /// <summary>Stretch items across the cell.</summary>
    Stretch,
    /// <summary>Align items to the cell's start.</summary>
    Start,
    /// <summary>Align items to the cell's end.</summary>
    End,
    /// <summary>Centre items within the cell.</summary>
    Center
}

/// <summary>Per-item override for alignment within a grid cell.</summary>
public enum GridJustifySelf
{
    /// <summary>Use the grid container's <see cref="GridJustifyItems"/> value.</summary>
    Auto,
    /// <summary>Use the layout default for item alignment.</summary>
    Normal,
    /// <summary>Stretch the item across the cell.</summary>
    Stretch,
    /// <summary>Align the item to the cell's start.</summary>
    Start,
    /// <summary>Align the item to the cell's end.</summary>
    End,
    /// <summary>Centre the item within the cell.</summary>
    Center
}

/// <summary>How the table algorithm determines column widths.</summary>
public enum TableLayoutMode
{
    /// <summary>Size columns from table content.</summary>
    Auto,
    /// <summary>Use the first row and declared column sizes for the table layout.</summary>
    Fixed
}

/// <summary>How adjacent table borders are drawn.</summary>
public enum TableBorderCollapse
{
    /// <summary>Keep cell borders separate and apply border spacing.</summary>
    Separate,
    /// <summary>Collapse adjacent borders into one shared edge.</summary>
    Collapse
}

/// <summary>Vertical alignment of content inside a table cell.</summary>
public enum TableVerticalAlign
{
    /// <summary>Align content to the text baseline.</summary>
    Baseline,
    /// <summary>Align content to the top of the cell.</summary>
    Top,
    /// <summary>Centre content vertically.</summary>
    Middle,
    /// <summary>Align content to the bottom of the cell.</summary>
    Bottom
}

/// <summary>Horizontal and vertical spacing between separate table cell borders, in logical pixels.</summary>
public readonly record struct TableBorderSpacing
{
    /// <summary>Creates border spacing for both table axes.</summary>
    /// <param name="horizontal">Finite non-negative spacing between columns.</param>
    /// <param name="vertical">Finite non-negative spacing between rows.</param>
    /// <exception cref="ArgumentOutOfRangeException">Either spacing is negative or non-finite.</exception>
    public TableBorderSpacing(double horizontal, double vertical)
    {
        if (!double.IsFinite(horizontal) || horizontal < 0) throw new ArgumentOutOfRangeException(nameof(horizontal), "Border spacing must be finite and non-negative.");
        if (!double.IsFinite(vertical) || vertical < 0) throw new ArgumentOutOfRangeException(nameof(vertical), "Border spacing must be finite and non-negative.");
        Horizontal = horizontal;
        Vertical = vertical;
    }

    /// <summary>Gets the spacing between columns in logical pixels.</summary>
    public double Horizontal { get; }
    /// <summary>Gets the spacing between rows in logical pixels.</summary>
    public double Vertical { get; }
}

/// <summary>The supported border painting styles.</summary>
public enum LayoutBorderStyle
{
    /// <summary>Do not draw the border.</summary>
    None,
    /// <summary>Draw a solid border when its width and colour are non-zero/non-null.</summary>
    Solid
}

/// <summary>The unit used by a <see cref="GridTrack"/>.</summary>
public enum GridTrackKind
{
    /// <summary>A fixed width in logical pixels.</summary>
    Pixels,
    /// <summary>A flexible fraction with a zero minimum.</summary>
    ZeroMinFraction,
    /// <summary>Size the track to the largest contribution from its contents.</summary>
    MaxContent,
    /// <summary>Size the track to accommodate the minimum content widths of its items.</summary>
    MinContent,
    /// <summary>Size the track from its contents, subject to available space.</summary>
    Auto,
    /// <summary>A fractional track with its automatic content minimum.</summary>
    Fraction,
    /// <summary>A fractional track with an explicit pixel minimum.</summary>
    MinMaxFraction
}

/// <summary>One grid column track, expressed as a fixed width, fraction, explicit minimum with a fraction, or content sizing keyword.</summary>
public readonly struct GridTrack : IEquatable<GridTrack>
{
    private GridTrack(GridTrackKind kind, double value, double minimumPixels = 0) =>
        (Kind, Value, MinimumPixels) = (kind, value, minimumPixels);
    /// <summary>Gets the grid track unit.</summary>
    public GridTrackKind Kind { get; }
    /// <summary>Gets the width in logical pixels for a fixed track, the weight for a fractional track or zero for a content-sized track.</summary>
    public double Value { get; }
    /// <summary>Gets the explicit pixel minimum for a <see cref="GridTrackKind.MinMaxFraction"/> track.</summary>
    public double MinimumPixels { get; }
    /// <summary>Creates a fixed track width in logical pixels.</summary>
    /// <param name="value">A finite, non-negative width.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative or non-finite.</exception>
    public static GridTrack Pixels(double value) => Create(GridTrackKind.Pixels, value);
    /// <summary>Creates a flexible track with a zero minimum and the supplied fractional weight.</summary>
    /// <param name="value">A finite, non-negative weight. Zero receives no fractional share.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative or non-finite.</exception>
    public static GridTrack ZeroMinFraction(double value) => Create(GridTrackKind.ZeroMinFraction, value);
    /// <summary>Creates a fractional track with an automatic content minimum.</summary>
    /// <param name="weight">The share of free space relative to the other fractional tracks. Zero receives no share.</param>
    /// <returns>A track that can retain its content minimum when space runs out. Use <see cref="ZeroMinFraction"/> to allow shrinking to zero.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The weight is negative or non-finite.</exception>
    public static GridTrack Fraction(double weight) => Create(GridTrackKind.Fraction, weight);
    /// <summary>Creates a fractional track with a fixed minimum width.</summary>
    /// <param name="minimumPixels">The minimum width in logical pixels. Zero selects <see cref="GridTrackKind.ZeroMinFraction"/>.</param>
    /// <param name="weight">The track's relative share of free space above the minimum.</param>
    /// <exception cref="ArgumentOutOfRangeException">Either argument is negative or non-finite.</exception>
    public static GridTrack MinMaxFraction(double minimumPixels, double weight)
    {
        Validate(minimumPixels, nameof(minimumPixels));
        Validate(weight, nameof(weight));
        return minimumPixels == 0
            ? ZeroMinFraction(weight)
            : new(GridTrackKind.MinMaxFraction, weight, minimumPixels);
    }
    /// <summary>Creates a track sized to the largest contribution from its contents.</summary>
    public static GridTrack MaxContent { get; } = new(GridTrackKind.MaxContent, 0);
    /// <summary>Gets a track that accommodates the minimum content widths of its items.</summary>
    public static GridTrack MinContent { get; } = new(GridTrackKind.MinContent, 0);
    /// <summary>Creates a track sized from its contents, subject to available space.</summary>
    public static GridTrack Auto { get; } = new(GridTrackKind.Auto, 0);
    private static GridTrack Create(GridTrackKind kind, double value)
    {
        Validate(value, nameof(value));
        return new(kind, value);
    }
    private static void Validate(double value, string parameterName)
    {
        if (!double.IsFinite(value) || value < 0)
            throw new ArgumentOutOfRangeException(parameterName, "A grid track value must be finite and non-negative.");
    }
    /// <summary>Compares the track kind, value and explicit minimum.</summary>
    public bool Equals(GridTrack other) => Kind == other.Kind && Value.Equals(other.Value) && MinimumPixels.Equals(other.MinimumPixels);
    /// <summary>Compares this track with another object.</summary>
    public override bool Equals(object? obj) => obj is GridTrack other && Equals(other);
    /// <summary>Returns a hash code for the track kind, value and explicit minimum.</summary>
    public override int GetHashCode() => HashCode.Combine(Kind, Value, MinimumPixels);
    /// <summary>Tests two tracks for equality.</summary>
    public static bool operator ==(GridTrack left, GridTrack right) => left.Equals(right);
    /// <summary>Tests two tracks for inequality.</summary>
    public static bool operator !=(GridTrack left, GridTrack right) => !left.Equals(right);
}

/// <summary>The repeat mode applied to a grid track list.</summary>
public enum GridRepeatKind
{
    /// <summary>The list contains fixed track definitions.</summary>
    None,
    /// <summary>Repeat a track as many times as fit, retaining empty tracks.</summary>
    AutoFill,
    /// <summary>Repeat a track as many times as fit, collapsing empty tracks.</summary>
    AutoFit
}

/// <summary>An immutable ordered list of grid column track definitions, optionally repeated with auto-fill or auto-fit.</summary>
public sealed class GridTrackList : IReadOnlyList<GridTrack>, IEquatable<GridTrackList>
{
    private readonly GridTrack[] _tracks;
    /// <summary>Gets an empty track list.</summary>
    public static GridTrackList None { get; } = new(Array.Empty<GridTrack>(), GridRepeatKind.None);

    /// <summary>Copies the supplied grid tracks.</summary>
    /// <param name="tracks">Tracks in column order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tracks"/> is null.</exception>
    public GridTrackList(params GridTrack[] tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        _tracks = (GridTrack[])tracks.Clone();
        RepeatKind = GridRepeatKind.None;
    }
    private GridTrackList(GridTrack[] tracks, GridRepeatKind repeatKind)
    {
        _tracks = tracks;
        RepeatKind = repeatKind;
    }
    /// <summary>Gets the repeat mode for this list.</summary>
    public GridRepeatKind RepeatKind { get; }
    /// <summary>Repeats a column to fit the available width and retains empty columns.</summary>
    /// <param name="minimumPixels">The finite, positive minimum width of each column in logical pixels.</param>
    /// <param name="weight">A finite, non-negative fractional weight for each column.</param>
    /// <returns>One track definition. Layout determines the column count from the available width, minimum and gap.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The minimum is not positive, the weight is negative or either argument is non-finite.</exception>
    public static GridTrackList AutoFill(double minimumPixels, double weight) => CreateRepeat(GridRepeatKind.AutoFill, minimumPixels, weight);
    /// <summary>Repeats a column to fit the available width and collapses unoccupied columns.</summary>
    /// <param name="minimumPixels">The finite, positive minimum width of each column in logical pixels.</param>
    /// <param name="weight">A finite, non-negative fractional weight for each column.</param>
    /// <returns>One track definition. Layout determines the column count from the available width, minimum and gap.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The minimum is not positive, the weight is negative or either argument is non-finite.</exception>
    public static GridTrackList AutoFit(double minimumPixels, double weight) => CreateRepeat(GridRepeatKind.AutoFit, minimumPixels, weight);
    private static GridTrackList CreateRepeat(GridRepeatKind repeatKind, double minimumPixels, double weight)
    {
        if (!double.IsFinite(minimumPixels) || minimumPixels <= 0)
            throw new ArgumentOutOfRangeException(nameof(minimumPixels), "A repeated grid track minimum must be finite and positive.");
        return new([GridTrack.MinMaxFraction(minimumPixels, weight)], repeatKind);
    }
    /// <summary>Gets the number of authored track definitions.</summary>
    public int Count => _tracks.Length;
    /// <summary>Gets an authored track definition before layout expands repetitions.</summary>
    /// <param name="index">The zero-based track index.</param>
    public GridTrack this[int index] => _tracks[index];
    /// <summary>Enumerates tracks in column order.</summary>
    public IEnumerator<GridTrack> GetEnumerator() => ((IEnumerable<GridTrack>)_tracks).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    /// <summary>Compares repeat mode and track definitions in order.</summary>
    public bool Equals(GridTrackList? other) => other is not null && RepeatKind == other.RepeatKind && this.SequenceEqual(other);
    /// <summary>Compares this list with another object.</summary>
    public override bool Equals(object? obj) => obj is GridTrackList other && Equals(other);
    /// <summary>Returns a hash code derived from repeat mode and the ordered track sequence.</summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(RepeatKind);
        foreach (var track in this) hash.Add(track);
        return hash.ToHashCode();
    }
    /// <summary>Tests two track lists for equality, including reference equality and ordered values.</summary>
    public static bool operator ==(GridTrackList? left, GridTrackList? right) => ReferenceEquals(left, right) || left is not null && left.Equals(right);
    /// <summary>Tests two track lists for inequality.</summary>
    public static bool operator !=(GridTrackList? left, GridTrackList? right) => !(left == right);
}

/// <summary>The form of a grid item line placement.</summary>
public enum GridPlacementKind
{
    /// <summary>Let grid auto-placement choose the line.</summary>
    Auto,
    /// <summary>Use a one-based grid line number.</summary>
    Line,
    /// <summary>Span a positive number of tracks from the other edge.</summary>
    Span
}

/// <summary>Specifies an automatically chosen grid line, an explicit line, or a span.</summary>
public readonly struct GridPlacement : IEquatable<GridPlacement>
{
    private GridPlacement(GridPlacementKind kind, int value) => (Kind, Value) = (kind, value);
    /// <summary>Gets whether placement is automatic, a line or a span.</summary>
    public GridPlacementKind Kind { get; }
    /// <summary>Gets the positive line number or span, or zero for automatic placement.</summary>
    public int Value { get; }
    /// <summary>Gets whether placement is automatic.</summary>
    public bool IsAuto => Kind == GridPlacementKind.Auto;
    /// <summary>Gets the automatic placement value.</summary>
    public static GridPlacement Auto { get; } = new(GridPlacementKind.Auto, 0);
    /// <summary>Creates a one-based grid line placement.</summary>
    /// <param name="value">A positive line number.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not positive.</exception>
    public static GridPlacement Line(int value) => Positive(GridPlacementKind.Line, value);
    /// <summary>Creates a placement spanning a positive number of tracks.</summary>
    /// <param name="value">The positive number of tracks.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not positive.</exception>
    public static GridPlacement Span(int value) => Positive(GridPlacementKind.Span, value);
    private static GridPlacement Positive(GridPlacementKind kind, int value) =>
        value > 0 ? new(kind, value) : throw new ArgumentOutOfRangeException(nameof(value), "A grid placement must be a positive integer.");
    /// <summary>Compares placement kind and value.</summary>
    public bool Equals(GridPlacement other) => Kind == other.Kind && Value == other.Value;
    /// <summary>Compares this placement with another object.</summary>
    public override bool Equals(object? obj) => obj is GridPlacement other && Equals(other);
    /// <summary>Returns a hash code based on the kind and value.</summary>
    public override int GetHashCode() => HashCode.Combine(Kind, Value);
    /// <summary>Tests two placements for equality.</summary>
    public static bool operator ==(GridPlacement left, GridPlacement right) => left.Equals(right);
    /// <summary>Tests two placements for inequality.</summary>
    public static bool operator !=(GridPlacement left, GridPlacement right) => !left.Equals(right);
}

/// <summary>Registered CSS layout properties and their initial values.</summary>
public static class LayoutProperties
{
    /// <summary>Controls the order of an element within a flex or grid container; defaults to 0.</summary>
    public static StyleProperty<int> Order { get; } = new("order", 0, false, StyleEffect.Layout);
    /// <summary>Controls normal-flow, relative or absolute positioning; defaults to <see cref="PositionMode.Static"/>.</summary>
    public static StyleProperty<PositionMode> Position { get; } = Choice("position", PositionMode.Static);
    /// <summary>Sets an optional integer paint-order level; elements with a higher value paint above lower values.</summary>
    public static StyleProperty<int?> ZIndex { get; } = new("z-index", null, false, StyleEffect.Layout);
    /// <summary>Offsets the top edge for relative or absolute positioning; lengths use logical pixels, percentages, em or rem.</summary>
    public static StyleProperty<LayoutInset> Top { get; } = Inset("top");
    /// <summary>Offsets the right edge for relative or absolute positioning; lengths use logical pixels, percentages, em or rem.</summary>
    public static StyleProperty<LayoutInset> Right { get; } = Inset("right");
    /// <summary>Offsets the bottom edge for relative or absolute positioning; lengths use logical pixels, percentages, em or rem.</summary>
    public static StyleProperty<LayoutInset> Bottom { get; } = Inset("bottom");
    /// <summary>Offsets the left edge for relative or absolute positioning; lengths use logical pixels, percentages, em or rem.</summary>
    public static StyleProperty<LayoutInset> Left { get; } = Inset("left");
    /// <summary>Selects inline, block, flex, grid, table, list-item or hidden layout; defaults to inline.</summary>
    public static StyleProperty<LayoutDisplay> Display { get; } = Choice("display", LayoutDisplay.Inline);
    /// <summary>Controls whether descendants may query this element's content width.</summary>
    public static StyleProperty<LayoutContainerType> ContainerType { get; } = Choice("container-type", LayoutContainerType.Normal);
    /// <summary>Defines fixed, fractional or content-sized grid columns, including repeated columns that adapt to the available width.</summary>
    public static StyleProperty<GridTrackList> GridTemplateColumns { get; } = new("grid-template-columns", GridTrackList.None, false, StyleEffect.Layout,
        value => value is not null);
    /// <summary>Sets the item's one-based starting grid line, or automatic placement.</summary>
    public static StyleProperty<GridPlacement> GridColumnStart { get; } = new("grid-column-start", GridPlacement.Auto, false, StyleEffect.Layout,
        value => Enum.IsDefined(value.Kind) && (value.Kind is GridPlacementKind.Auto or GridPlacementKind.Line) && (value.IsAuto || value.Value > 0));
    /// <summary>Sets the item's ending grid line, a track span or automatic placement.</summary>
    public static StyleProperty<GridPlacement> GridColumnEnd { get; } = new("grid-column-end", GridPlacement.Auto, false, StyleEffect.Layout,
        value => Enum.IsDefined(value.Kind) && (value.Kind is GridPlacementKind.Auto or GridPlacementKind.Span) && (value.IsAuto || value.Value > 0));
    /// <summary>Sets the default alignment of grid items within their cells.</summary>
    public static StyleProperty<GridJustifyItems> JustifyItems { get; } = Choice("justify-items", GridJustifyItems.Normal);
    /// <summary>Overrides cell alignment for one grid item.</summary>
    public static StyleProperty<GridJustifySelf> JustifySelf { get; } = Choice("justify-self", GridJustifySelf.Auto);
    /// <summary>Selects content-based or fixed table column sizing.</summary>
    public static StyleProperty<TableLayoutMode> TableLayout { get; } = Choice("table-layout", TableLayoutMode.Auto);
    /// <summary>Controls whether table cell borders are separate or share collapsed edges; defaults to separate.</summary>
    public static StyleProperty<TableBorderCollapse> BorderCollapse { get; } = new("border-collapse", TableBorderCollapse.Separate, true, StyleEffect.Layout, value => Enum.IsDefined(value));
    /// <summary>Sets non-negative logical-pixel spacing between separate table borders.</summary>
    public static StyleProperty<TableBorderSpacing> BorderSpacing { get; } = new("border-spacing", default, true, StyleEffect.Layout,
        value => double.IsFinite(value.Horizontal) && value.Horizontal >= 0 && double.IsFinite(value.Vertical) && value.Vertical >= 0);
    /// <summary>Sets the vertical alignment of content in table cells; defaults to the text baseline.</summary>
    public static StyleProperty<TableVerticalAlign> VerticalAlign { get; } = Choice("vertical-align", TableVerticalAlign.Baseline);
    /// <summary>Selects the generated marker for list items; defaults to a disc.</summary>
    public static StyleProperty<ListStyleType> ListStyleType { get; } = new("list-style-type", Gubb.Layout.ListStyleType.Disc, true, StyleEffect.Layout, Enum.IsDefined);
    /// <summary>Controls vertical overflow and scroll viewport behaviour.</summary>
    public static StyleProperty<OverflowMode> OverflowY { get; } = Choice("overflow-y", OverflowMode.Visible);
    /// <summary>Controls horizontal overflow and scroll viewport behaviour.</summary>
    public static StyleProperty<OverflowMode> OverflowX { get; } = Choice("overflow-x", OverflowMode.Visible);
    /// <summary>Determines whether width and height include padding and borders; defaults to content-box sizing.</summary>
    public static StyleProperty<LayoutBoxSizing> BoxSizing { get; } = Choice("box-sizing", LayoutBoxSizing.ContentBox);
    /// <summary>Sets the flex main-axis direction; defaults to a left-to-right row.</summary>
    public static StyleProperty<FlexDirection> Direction { get; } = Choice("flex-direction", FlexDirection.Row);
    /// <summary>Controls whether flex items can form additional lines; defaults to no wrapping.</summary>
    public static StyleProperty<FlexWrap> Wrap { get; } = Choice("flex-wrap", FlexWrap.NoWrap);
    /// <summary>Sets the default cross-axis alignment of flex items; defaults to stretch.</summary>
    public static StyleProperty<FlexAlignItems> AlignItems { get; } = Choice("align-items", FlexAlignItems.Stretch);
    /// <summary>Overrides cross-axis alignment for one flex item.</summary>
    public static StyleProperty<FlexAlignSelf> AlignSelf { get; } = Choice("align-self", FlexAlignSelf.Auto);
    /// <summary>Distributes space along the flex main axis or across grid columns. The default is <see cref="FlexJustifyContent.Normal"/>.</summary>
    public static StyleProperty<FlexJustifyContent> JustifyContent { get; } = Choice("justify-content", FlexJustifyContent.Normal);
    /// <summary>Distributes flex lines along the cross axis when wrapping is enabled.</summary>
    public static StyleProperty<FlexAlignContent> AlignContent { get; } = Choice("align-content", FlexAlignContent.Stretch);
    /// <summary>The legacy scalar gap declaration, which contributes to both axes.</summary>
    /// <remarks>Its numeric value is a non-negative logical-pixel length. CSS and <see cref="SpacingDeclaration"/> also accept em, rem and calculations without percentages. Use <see cref="RowGap"/> or <see cref="ColumnGap"/> when the two axes need different spacing.</remarks>
    public static StyleProperty<double> Gap { get; } = Number("gap");
    /// <summary>Sets the non-negative logical-pixel space between rows or flex lines.</summary>
    public static StyleProperty<double> RowGap { get; } = Number("row-gap");
    /// <summary>Sets the non-negative logical-pixel space between columns or flex items.</summary>
    public static StyleProperty<double> ColumnGap { get; } = Number("column-gap");
    /// <summary>Sets the non-negative flex growth factor; defaults to 0.</summary>
    /// <remarks>In an auto-height column, growing items can share extra space supplied by <see cref="MinHeight"/>. A wrapping row or grid measured at its natural height in that column requires a growth factor of zero.</remarks>
    public static StyleProperty<double> FlexGrow { get; } = Number("flex-grow");
    /// <summary>Sets the non-negative flex shrink factor; defaults to 1.</summary>
    public static StyleProperty<double> FlexShrink { get; } = Number("flex-shrink", 1);
    /// <summary>Sets the initial main-axis size of a flex item before growth or shrinkage.</summary>
    /// <remarks>Use auto or a numeric length. In a column with no definite height, a percentage basis cannot supply the definite size required by an allocated scrolling pane.</remarks>
    public static StyleProperty<LayoutLength> FlexBasis { get; } = Length("flex-basis", LayoutLength.Auto, false, true, false);
    /// <summary>Sets the element width using auto, a logical length, a percentage or an intrinsic-content keyword.</summary>
    public static StyleProperty<LayoutLength> Width { get; } = Length("width", LayoutLength.Auto, true, true, false);
    /// <summary>Sets the element height to auto or a numeric length, including a calculation.</summary>
    /// <remarks>A percentage needs a definite containing height. In a flex column without that height, the percentage cannot determine the initial size of the item.</remarks>
    public static StyleProperty<LayoutLength> Height { get; } = Length("height", LayoutLength.Auto, false, true, false);
    /// <summary>Sets the minimum width using auto, a logical length, a percentage or an intrinsic-content keyword.</summary>
    public static StyleProperty<LayoutLength> MinWidth { get; } = Length("min-width", LayoutLength.Auto, true, true, false);
    /// <summary>Sets the minimum height to auto or a numeric length, including a calculation.</summary>
    /// <remarks>For natural-height column measurement, use auto or a length that can be resolved without a percentage basis.</remarks>
    public static StyleProperty<LayoutLength> MinHeight { get; } = Length("min-height", LayoutLength.Auto, false, true, false);
    /// <summary>Limits the width to a numeric length or an intrinsic size. Use <see cref="LayoutLength.None"/> for no upper limit.</summary>
    /// <remarks>Intrinsic-content keywords are accepted here, but not for flex basis or height.</remarks>
    public static StyleProperty<LayoutLength> MaxWidth { get; } = Length("max-width", LayoutLength.None, true, false, true);
    /// <summary>Sets the maximum height using a logical length, percentage or <see cref="LayoutLength.None"/>.</summary>
    public static StyleProperty<LayoutLength> MaxHeight { get; } = Length("max-height", LayoutLength.None, false, false, true);
    /// <summary>Sets the preferred width divided by height when layout needs to derive an automatic dimension.</summary>
    /// <value>A finite positive ratio, such as <c>16d / 9</c>, or <see langword="null"/> for automatic sizing without a specified ratio.</value>
    public static StyleProperty<double?> AspectRatio { get; } = new("aspect-ratio", null, false, StyleEffect.Layout,
        value => value is null || double.IsFinite(value.Value) && value.Value > 0);
    /// <summary>Sets left padding in non-negative logical pixels, increasing the space between content and border.</summary>
    /// <remarks>CSS and <see cref="SpacingDeclaration"/> also accept em, rem and calculations without percentages.</remarks>
    public static StyleProperty<double> PaddingLeft { get; } = Number("padding-left");
    /// <summary>Sets right padding in non-negative logical pixels, increasing the space between content and border.</summary>
    /// <remarks>CSS and <see cref="SpacingDeclaration"/> also accept em, rem and calculations without percentages.</remarks>
    public static StyleProperty<double> PaddingRight { get; } = Number("padding-right");
    /// <summary>Sets top padding in non-negative logical pixels, increasing the space between content and border.</summary>
    /// <remarks>CSS and <see cref="SpacingDeclaration"/> also accept em, rem and calculations without percentages.</remarks>
    public static StyleProperty<double> PaddingTop { get; } = Number("padding-top");
    /// <summary>Sets bottom padding in non-negative logical pixels, increasing the space between content and border.</summary>
    /// <remarks>CSS and <see cref="SpacingDeclaration"/> also accept em, rem and calculations without percentages.</remarks>
    public static StyleProperty<double> PaddingBottom { get; } = Number("padding-bottom");
    /// <summary>Sets left margin in logical pixels, spacing the border box from adjacent flow content.</summary>
    /// <remarks>Margins may be negative. CSS and <see cref="SpacingDeclaration"/> also accept em, rem, calculations without percentages and auto.</remarks>
    public static StyleProperty<double> MarginLeft { get; } = Number("margin-left", allowNegative: true);
    /// <summary>Sets right margin in logical pixels, spacing the border box from adjacent flow content.</summary>
    /// <remarks>Margins may be negative. CSS and <see cref="SpacingDeclaration"/> also accept em, rem, calculations without percentages and auto.</remarks>
    public static StyleProperty<double> MarginRight { get; } = Number("margin-right", allowNegative: true);
    /// <summary>Sets top margin in logical pixels, spacing the border box from adjacent flow content.</summary>
    /// <remarks>Margins may be negative. CSS and <see cref="SpacingDeclaration"/> also accept em, rem, calculations without percentages and auto.</remarks>
    public static StyleProperty<double> MarginTop { get; } = Number("margin-top", allowNegative: true);
    /// <summary>Sets bottom margin in logical pixels, spacing the border box from adjacent flow content.</summary>
    /// <remarks>Margins may be negative. CSS and <see cref="SpacingDeclaration"/> also accept em, rem, calculations without percentages and auto.</remarks>
    public static StyleProperty<double> MarginBottom { get; } = Number("margin-bottom", allowNegative: true);
    /// <summary>Sets the left border width in logical pixels, or automatic width where supported.</summary>
    public static StyleProperty<LayoutLength> BorderLeftWidth { get; } = BorderWidth("border-left-width");
    /// <summary>Sets the right border width in logical pixels, or automatic width where supported.</summary>
    public static StyleProperty<LayoutLength> BorderRightWidth { get; } = BorderWidth("border-right-width");
    /// <summary>Sets the top border width in logical pixels, or automatic width where supported.</summary>
    public static StyleProperty<LayoutLength> BorderTopWidth { get; } = BorderWidth("border-top-width");
    /// <summary>Sets the bottom border width in logical pixels, or automatic width where supported.</summary>
    public static StyleProperty<LayoutLength> BorderBottomWidth { get; } = BorderWidth("border-bottom-width");
    /// <summary>Selects whether the left border is drawn.</summary>
    public static StyleProperty<LayoutBorderStyle> BorderLeftStyle { get; } = Choice("border-left-style", LayoutBorderStyle.None);
    /// <summary>Selects whether the right border is drawn.</summary>
    public static StyleProperty<LayoutBorderStyle> BorderRightStyle { get; } = Choice("border-right-style", LayoutBorderStyle.None);
    /// <summary>Selects whether the top border is drawn.</summary>
    public static StyleProperty<LayoutBorderStyle> BorderTopStyle { get; } = Choice("border-top-style", LayoutBorderStyle.None);
    /// <summary>Selects whether the bottom border is drawn.</summary>
    public static StyleProperty<LayoutBorderStyle> BorderBottomStyle { get; } = Choice("border-bottom-style", LayoutBorderStyle.None);
    /// <summary>Sets the optional opaque RGB colour of the left border; null leaves colour resolution to the drawing path.</summary>
    public static StyleProperty<RgbColor?> BorderLeftColor { get; } = Colour("border-left-color");
    /// <summary>Sets the optional opaque RGB colour of the right border; null leaves colour resolution to the drawing path.</summary>
    public static StyleProperty<RgbColor?> BorderRightColor { get; } = Colour("border-right-color");
    /// <summary>Sets the optional opaque RGB colour of the top border; null leaves colour resolution to the drawing path.</summary>
    public static StyleProperty<RgbColor?> BorderTopColor { get; } = Colour("border-top-color");
    /// <summary>Sets the optional opaque RGB colour of the bottom border; null leaves colour resolution to the drawing path.</summary>
    public static StyleProperty<RgbColor?> BorderBottomColor { get; } = Colour("border-bottom-color");

    private static StyleProperty<T> Choice<T>(string name, T initial) where T : struct, Enum =>
        new(name, initial, false, StyleEffect.Layout, value => Enum.IsDefined(value));
    internal static bool IsSpacingProperty(IStyleProperty property) =>
        ReferenceEquals(property, Gap) || ReferenceEquals(property, RowGap) || ReferenceEquals(property, ColumnGap) ||
        ReferenceEquals(property, PaddingLeft) || ReferenceEquals(property, PaddingRight) ||
        ReferenceEquals(property, PaddingTop) || ReferenceEquals(property, PaddingBottom) ||
        ReferenceEquals(property, MarginLeft) || ReferenceEquals(property, MarginRight) ||
        ReferenceEquals(property, MarginTop) || ReferenceEquals(property, MarginBottom);

    internal static bool IsMarginProperty(IStyleProperty property) =>
        ReferenceEquals(property, MarginLeft) || ReferenceEquals(property, MarginRight) ||
        ReferenceEquals(property, MarginTop) || ReferenceEquals(property, MarginBottom);

    internal static bool IsValidSpacingValue(StyleProperty<double> property, LayoutLength value)
    {
        if (!IsSpacingProperty(property)) return false;
        bool allowMarginValues = IsMarginProperty(property);
        return IsValidSpacingLength(value, allowAuto: allowMarginValues, allowNegative: allowMarginValues);
    }

    internal static bool IsValidNonNegativeSpacingLength(LayoutLength value) =>
        IsValidSpacingLength(value, allowAuto: false, allowNegative: false);

    private static bool IsValidSpacingLength(LayoutLength value, bool allowAuto, bool allowNegative)
    {
        if (value.Kind == LayoutLengthKind.Auto) return allowAuto;
        if (value.Kind == LayoutLengthKind.Calculated)
            return value.IsValidCalculated && !value.HasPercentageTerm;
        if (value.Kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem) || !double.IsFinite(value.Value))
            return false;
        return allowNegative || value.Value >= 0;
    }

    private static StyleProperty<double> Number(string name, double initial = 0, bool allowNegative = false) =>
        new(name, initial, false, StyleEffect.Layout, value => double.IsFinite(value) && (allowNegative || value >= 0));
    private static StyleProperty<RgbColor?> Colour(string name) => new(name, null, false, StyleEffect.Paint);
    private static StyleProperty<LayoutLength> BorderWidth(string name) => new(name, LayoutLength.Auto, false, StyleEffect.Layout,
        value => value.Kind == LayoutLengthKind.Auto || value.Kind == LayoutLengthKind.Pixels &&
            double.IsFinite(value.Value) && value.Value >= 0);
    private static bool IsNonNegativeNumericLength(LayoutLength value) =>
        value.Kind == LayoutLengthKind.Calculated && value.IsValidCalculated ||
        value.Kind is (LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem) &&
        double.IsFinite(value.Value) && value.Value >= 0;
    private static StyleProperty<LayoutInset> Inset(string name) => new(name, LayoutInset.Auto, false, StyleEffect.Layout, value => Enum.IsDefined(value.Kind) && double.IsFinite(value.Value));
    private static StyleProperty<LayoutLength> Length(string name, LayoutLength initial, bool intrinsic, bool auto, bool none) =>
        new(name, initial, false, StyleEffect.Layout, value => IsNonNegativeNumericLength(value) ||
            auto && value.IsAuto || none && value.Kind == LayoutLengthKind.None ||
            intrinsic && value.Kind is LayoutLengthKind.MinContent or LayoutLengthKind.MaxContent);
}
