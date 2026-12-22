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
    Rem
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
    private LayoutLength(LayoutLengthKind kind, double value = 0) => (Kind, Value) = (kind, value);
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
    /// <summary>Gets the unit or intrinsic sizing keyword.</summary>
    public LayoutLengthKind Kind { get; }
    /// <summary>Gets whether this length uses <see cref="LayoutLengthKind.Auto"/>.</summary>
    public bool IsAuto => Kind == LayoutLengthKind.Auto;
    /// <summary>Gets the numeric value; it is zero for keyword values and may be negative for a margin spacing declaration.</summary>
    public double Value { get; }
    /// <summary>Compares both the kind and numeric value.</summary>
    public bool Equals(LayoutLength other) => Kind == other.Kind && Value.Equals(other.Value);
    /// <summary>Compares this length with another object.</summary>
    public override bool Equals(object? obj) => obj is LayoutLength other && Equals(other);
    /// <summary>Returns a hash code based on the kind and value.</summary>
    public override int GetHashCode() => HashCode.Combine(Kind, Value);
    /// <summary>Tests two lengths for equality.</summary>
    public static bool operator ==(LayoutLength left, LayoutLength right) => left.Equals(right);
    /// <summary>Tests two lengths for inequality.</summary>
    public static bool operator !=(LayoutLength left, LayoutLength right) => !left.Equals(right);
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

/// <summary>Distribution of flex items along the main axis.</summary>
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
    SpaceEvenly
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
    ZeroMinFraction
}

/// <summary>One grid column track, expressed as a fixed logical-pixel width or a fractional weight.</summary>
public readonly struct GridTrack : IEquatable<GridTrack>
{
    private GridTrack(GridTrackKind kind, double value) => (Kind, Value) = (kind, value);
    /// <summary>Gets the grid track unit.</summary>
    public GridTrackKind Kind { get; }
    /// <summary>Gets the pixel amount or fractional weight.</summary>
    public double Value { get; }
    /// <summary>Creates a fixed track width in logical pixels.</summary>
    /// <param name="value">A finite, non-negative width.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative or non-finite.</exception>
    public static GridTrack Pixels(double value) => Create(GridTrackKind.Pixels, value);
    /// <summary>Creates a flexible track with a zero minimum and the supplied fractional weight.</summary>
    /// <param name="value">A finite, non-negative weight. Zero receives no fractional share.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative or non-finite.</exception>
    public static GridTrack ZeroMinFraction(double value) => Create(GridTrackKind.ZeroMinFraction, value);
    private static GridTrack Create(GridTrackKind kind, double value)
    {
        if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value), "A grid track value must be finite and non-negative.");
        return new(kind, value);
    }
    /// <summary>Compares track kind and value.</summary>
    public bool Equals(GridTrack other) => Kind == other.Kind && Value.Equals(other.Value);
    /// <summary>Compares this track with another object.</summary>
    public override bool Equals(object? obj) => obj is GridTrack other && Equals(other);
    /// <summary>Returns a hash code based on the kind and value.</summary>
    public override int GetHashCode() => HashCode.Combine(Kind, Value);
    /// <summary>Tests two tracks for equality.</summary>
    public static bool operator ==(GridTrack left, GridTrack right) => left.Equals(right);
    /// <summary>Tests two tracks for inequality.</summary>
    public static bool operator !=(GridTrack left, GridTrack right) => !left.Equals(right);
}

/// <summary>An immutable ordered list of grid column tracks.</summary>
    public sealed class GridTrackList : IReadOnlyList<GridTrack>, IEquatable<GridTrackList>
{
    private readonly GridTrack[] _tracks;
    /// <summary>Gets an empty track list.</summary>
    public static GridTrackList None { get; } = new(Array.Empty<GridTrack>(), copy: false);

    /// <summary>Copies the supplied grid tracks.</summary>
    /// <param name="tracks">Tracks in column order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tracks"/> is null.</exception>
    public GridTrackList(params GridTrack[] tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        _tracks = (GridTrack[])tracks.Clone();
    }
    private GridTrackList(GridTrack[] tracks, bool copy) => _tracks = copy ? (GridTrack[])tracks.Clone() : tracks;
    /// <summary>Gets the number of tracks.</summary>
    public int Count => _tracks.Length;
    /// <summary>Gets the track at the zero-based column index.</summary>
    /// <param name="index">The zero-based track index.</param>
    public GridTrack this[int index] => _tracks[index];
    /// <summary>Enumerates tracks in column order.</summary>
    public IEnumerator<GridTrack> GetEnumerator() => ((IEnumerable<GridTrack>)_tracks).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    /// <summary>Compares track sequences in order.</summary>
    public bool Equals(GridTrackList? other) => other is not null && this.SequenceEqual(other);
    /// <summary>Compares this list with another object.</summary>
    public override bool Equals(object? obj) => obj is GridTrackList other && Equals(other);
    /// <summary>Returns a hash code derived from the ordered track sequence.</summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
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
    /// <summary>Defines ordered grid column tracks using logical-pixel widths or zero-minimum fractional weights.</summary>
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
    /// <summary>Distributes flex items along the main axis.</summary>
    public static StyleProperty<FlexJustifyContent> JustifyContent { get; } = Choice("justify-content", FlexJustifyContent.FlexStart);
    /// <summary>Distributes flex lines along the cross axis when wrapping is enabled.</summary>
    public static StyleProperty<FlexAlignContent> AlignContent { get; } = Choice("align-content", FlexAlignContent.Stretch);
    /// <summary>The legacy scalar gap declaration, which contributes to both axes.</summary>
    /// <remarks>Its numeric value is a non-negative logical-pixel length. CSS and <see cref="SpacingDeclaration"/> also accept non-negative em and rem lengths. Use <see cref="RowGap"/> or <see cref="ColumnGap"/> when the two axes need different spacing.</remarks>
    public static StyleProperty<double> Gap { get; } = Number("gap");
    /// <summary>Sets the non-negative logical-pixel space between rows or flex lines.</summary>
    public static StyleProperty<double> RowGap { get; } = Number("row-gap");
    /// <summary>Sets the non-negative logical-pixel space between columns or flex items.</summary>
    public static StyleProperty<double> ColumnGap { get; } = Number("column-gap");
    /// <summary>Sets the non-negative flex growth factor; defaults to 0.</summary>
    /// <remarks>Every in-flow child in a natural-height flex column must have a growth factor of 0.</remarks>
    public static StyleProperty<double> FlexGrow { get; } = Number("flex-grow");
    /// <summary>Sets the non-negative flex shrink factor; defaults to 1.</summary>
    public static StyleProperty<double> FlexShrink { get; } = Number("flex-shrink", 1);
    /// <summary>Sets the flex base size using auto or a finite pixel, percentage, em or rem length.</summary>
    /// <remarks>Intrinsic-content keywords are not accepted. A shrinking child in a natural-height flex column must use auto basis.</remarks>
    public static StyleProperty<LayoutLength> FlexBasis { get; } = Length("flex-basis", LayoutLength.Auto, false, true, false);
    /// <summary>Sets the element width using auto, a logical length, a percentage or an intrinsic-content keyword.</summary>
    public static StyleProperty<LayoutLength> Width { get; } = Length("width", LayoutLength.Auto, true, true, false);
    /// <summary>Sets the element height to auto or a finite pixel, percentage, em or rem length.</summary>
    /// <remarks>A shrinking child in a natural-height flex column must use auto or a pixel, em or rem height; percentages are unsupported there.</remarks>
    public static StyleProperty<LayoutLength> Height { get; } = Length("height", LayoutLength.Auto, false, true, false);
    /// <summary>Sets the minimum width using auto, a logical length, a percentage or an intrinsic-content keyword.</summary>
    public static StyleProperty<LayoutLength> MinWidth { get; } = Length("min-width", LayoutLength.Auto, true, true, false);
    /// <summary>Sets the minimum height to auto or a finite pixel, percentage, em or rem length.</summary>
    /// <remarks>A shrinking child in a natural-height flex column must use auto or a pixel, em or rem minimum; percentages are unsupported there.</remarks>
    public static StyleProperty<LayoutLength> MinHeight { get; } = Length("min-height", LayoutLength.Auto, false, true, false);
    /// <summary>Sets the maximum width using a finite pixel, percentage, em or rem length, an intrinsic-content keyword, or <see cref="LayoutLength.None"/>.</summary>
    /// <remarks>Intrinsic-content keywords are accepted here, but not for flex basis or height.</remarks>
    public static StyleProperty<LayoutLength> MaxWidth { get; } = Length("max-width", LayoutLength.None, true, false, true);
    /// <summary>Sets the maximum height using a logical length, percentage or <see cref="LayoutLength.None"/>.</summary>
    public static StyleProperty<LayoutLength> MaxHeight { get; } = Length("max-height", LayoutLength.None, false, false, true);
    /// <summary>Sets left padding in non-negative logical pixels, increasing the space between content and border.</summary>
    /// <remarks>CSS and <see cref="SpacingDeclaration"/> also accept non-negative em and rem lengths.</remarks>
    public static StyleProperty<double> PaddingLeft { get; } = Number("padding-left");
    /// <summary>Sets right padding in non-negative logical pixels, increasing the space between content and border.</summary>
    /// <remarks>CSS and <see cref="SpacingDeclaration"/> also accept non-negative em and rem lengths.</remarks>
    public static StyleProperty<double> PaddingRight { get; } = Number("padding-right");
    /// <summary>Sets top padding in non-negative logical pixels, increasing the space between content and border.</summary>
    /// <remarks>CSS and <see cref="SpacingDeclaration"/> also accept non-negative em and rem lengths.</remarks>
    public static StyleProperty<double> PaddingTop { get; } = Number("padding-top");
    /// <summary>Sets bottom padding in non-negative logical pixels, increasing the space between content and border.</summary>
    /// <remarks>CSS and <see cref="SpacingDeclaration"/> also accept non-negative em and rem lengths.</remarks>
    public static StyleProperty<double> PaddingBottom { get; } = Number("padding-bottom");
    /// <summary>Sets left margin in logical pixels, spacing the border box from adjacent flow content.</summary>
    /// <remarks>Negative values are supported. CSS and <see cref="SpacingDeclaration"/> also accept em, rem and auto.</remarks>
    public static StyleProperty<double> MarginLeft { get; } = Number("margin-left", allowNegative: true);
    /// <summary>Sets right margin in logical pixels, spacing the border box from adjacent flow content.</summary>
    /// <remarks>Negative values are supported. CSS and <see cref="SpacingDeclaration"/> also accept em, rem and auto.</remarks>
    public static StyleProperty<double> MarginRight { get; } = Number("margin-right", allowNegative: true);
    /// <summary>Sets top margin in logical pixels, spacing the border box from adjacent flow content.</summary>
    /// <remarks>Negative values are supported. CSS and <see cref="SpacingDeclaration"/> also accept em, rem and auto.</remarks>
    public static StyleProperty<double> MarginTop { get; } = Number("margin-top", allowNegative: true);
    /// <summary>Sets bottom margin in logical pixels, spacing the border box from adjacent flow content.</summary>
    /// <remarks>Negative values are supported. CSS and <see cref="SpacingDeclaration"/> also accept em, rem and auto.</remarks>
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
        if (value.Kind == LayoutLengthKind.Auto) return IsMarginProperty(property);
        if (value.Kind is not (LayoutLengthKind.Pixels or LayoutLengthKind.Em or LayoutLengthKind.Rem) || !double.IsFinite(value.Value))
            return false;
        return IsMarginProperty(property) || value.Value >= 0;
    }

    private static StyleProperty<double> Number(string name, double initial = 0, bool allowNegative = false) =>
        new(name, initial, false, StyleEffect.Layout, value => double.IsFinite(value) && (allowNegative || value >= 0));
    private static StyleProperty<RgbColor?> Colour(string name) => new(name, null, false, StyleEffect.Paint);
    private static StyleProperty<LayoutLength> BorderWidth(string name) => new(name, LayoutLength.Auto, false, StyleEffect.Layout,
        value => value.Kind == LayoutLengthKind.Auto || value.Kind == LayoutLengthKind.Pixels &&
            double.IsFinite(value.Value) && value.Value >= 0);
    private static bool IsNonNegativeNumericLength(LayoutLength value) =>
        value.Kind is (LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem) &&
        double.IsFinite(value.Value) && value.Value >= 0;
    private static StyleProperty<LayoutInset> Inset(string name) => new(name, LayoutInset.Auto, false, StyleEffect.Layout, value => Enum.IsDefined(value.Kind) && double.IsFinite(value.Value));
    private static StyleProperty<LayoutLength> Length(string name, LayoutLength initial, bool intrinsic, bool auto, bool none) =>
        new(name, initial, false, StyleEffect.Layout, value => IsNonNegativeNumericLength(value) ||
            auto && value.IsAuto || none && value.Kind == LayoutLengthKind.None ||
            intrinsic && value.Kind is LayoutLengthKind.MinContent or LayoutLengthKind.MaxContent);
}
