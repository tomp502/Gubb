using Gubb.Styling;
using System.Collections;

namespace Gubb.Layout;

public enum LayoutLengthKind { Pixels, Auto, Percentage, MinContent, MaxContent, None, Em, Rem }

public enum PositionMode { Static, Relative, Absolute }
public enum LayoutInsetKind { Pixels, Auto, Percentage, Em, Rem }

public readonly struct LayoutInset : IEquatable<LayoutInset>
{
    private LayoutInset(LayoutInsetKind kind, double value = 0) => (Kind, Value) = (kind, value);
    public static LayoutInset Auto { get; } = new(LayoutInsetKind.Auto);
    public static LayoutInset Pixels(double value) => Numeric(LayoutInsetKind.Pixels, value);
    public static LayoutInset Percentage(double value) => Numeric(LayoutInsetKind.Percentage, value);
    public static LayoutInset Em(double value) => Numeric(LayoutInsetKind.Em, value);
    public static LayoutInset Rem(double value) => Numeric(LayoutInsetKind.Rem, value);
    private static LayoutInset Numeric(LayoutInsetKind kind, double value)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), "A layout inset must be finite.");
        return new(kind, value);
    }
    public LayoutInsetKind Kind { get; }
    public double Value { get; }
    public bool IsAuto => Kind == LayoutInsetKind.Auto;
    public bool Equals(LayoutInset other) => Kind == other.Kind && Value.Equals(other.Value);
    public override bool Equals(object? obj) => obj is LayoutInset other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Kind, Value);
    public static bool operator ==(LayoutInset left, LayoutInset right) => left.Equals(right);
    public static bool operator !=(LayoutInset left, LayoutInset right) => !left.Equals(right);
}

public readonly struct LayoutLength : IEquatable<LayoutLength>
{
    private LayoutLength(LayoutLengthKind kind, double value = 0) => (Kind, Value) = (kind, value);
    public static LayoutLength Auto { get; } = new(LayoutLengthKind.Auto);
    public static LayoutLength MinContent { get; } = new(LayoutLengthKind.MinContent);
    public static LayoutLength MaxContent { get; } = new(LayoutLengthKind.MaxContent);
    public static LayoutLength None { get; } = new(LayoutLengthKind.None);
    public static LayoutLength Pixels(double value) => Numeric(LayoutLengthKind.Pixels, value);
    public static LayoutLength Percentage(double value) => Numeric(LayoutLengthKind.Percentage, value);
    public static LayoutLength Em(double value) => Numeric(LayoutLengthKind.Em, value);
    public static LayoutLength Rem(double value) => Numeric(LayoutLengthKind.Rem, value);
    private static LayoutLength Numeric(LayoutLengthKind kind, double value)
    {
        if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value), "A layout length must be finite and non-negative.");
        return new(kind, value);
    }
    public LayoutLengthKind Kind { get; }
    public bool IsAuto => Kind == LayoutLengthKind.Auto;
    public double Value { get; }
    public bool Equals(LayoutLength other) => Kind == other.Kind && Value.Equals(other.Value);
    public override bool Equals(object? obj) => obj is LayoutLength other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Kind, Value);
    public static bool operator ==(LayoutLength left, LayoutLength right) => left.Equals(right);
    public static bool operator !=(LayoutLength left, LayoutLength right) => !left.Equals(right);
}

public enum LayoutDisplay { Inline, Block, Flex, None, ListItem, Grid, Table, TableHeaderGroup, TableRowGroup, TableFooterGroup, TableRow, TableCell, TableColumnGroup, TableColumn }
public enum ListStyleType { Disc, Decimal, None }
public enum OverflowMode { Visible, Auto, Clip }
public enum LayoutBoxSizing { ContentBox, BorderBox }
public enum FlexAlignItems { Stretch, Center, FlexStart, FlexEnd }
public enum FlexDirection { Row, Column, RowReverse, ColumnReverse }
public enum FlexWrap { NoWrap, Wrap }
public enum FlexJustifyContent { FlexStart, FlexEnd, Center, SpaceBetween, SpaceAround, SpaceEvenly }
public enum FlexAlignContent { Stretch, FlexStart, FlexEnd, Center, SpaceBetween, SpaceAround, SpaceEvenly }
public enum FlexAlignSelf { Auto, Stretch, Center, FlexStart, FlexEnd }
public enum GridJustifyItems { Normal, Stretch, Start, End, Center }
public enum GridJustifySelf { Auto, Normal, Stretch, Start, End, Center }
public enum TableLayoutMode { Auto, Fixed }
public enum TableBorderCollapse { Separate, Collapse }
public enum TableVerticalAlign { Baseline, Top, Middle, Bottom }

public readonly record struct TableBorderSpacing
{
    public TableBorderSpacing(double horizontal, double vertical)
    {
        if (!double.IsFinite(horizontal) || horizontal < 0) throw new ArgumentOutOfRangeException(nameof(horizontal), "Border spacing must be finite and non-negative.");
        if (!double.IsFinite(vertical) || vertical < 0) throw new ArgumentOutOfRangeException(nameof(vertical), "Border spacing must be finite and non-negative.");
        Horizontal = horizontal;
        Vertical = vertical;
    }

    public double Horizontal { get; }
    public double Vertical { get; }
}

public enum LayoutBorderStyle { None, Solid }

public enum GridTrackKind { Pixels, ZeroMinFraction }

public readonly struct GridTrack : IEquatable<GridTrack>
{
    private GridTrack(GridTrackKind kind, double value) => (Kind, Value) = (kind, value);
    public GridTrackKind Kind { get; }
    public double Value { get; }
    public static GridTrack Pixels(double value) => Create(GridTrackKind.Pixels, value);
    public static GridTrack ZeroMinFraction(double value) => Create(GridTrackKind.ZeroMinFraction, value);
    private static GridTrack Create(GridTrackKind kind, double value)
    {
        if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value), "A grid track value must be finite and non-negative.");
        return new(kind, value);
    }
    public bool Equals(GridTrack other) => Kind == other.Kind && Value.Equals(other.Value);
    public override bool Equals(object? obj) => obj is GridTrack other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Kind, Value);
    public static bool operator ==(GridTrack left, GridTrack right) => left.Equals(right);
    public static bool operator !=(GridTrack left, GridTrack right) => !left.Equals(right);
}

public sealed class GridTrackList : IReadOnlyList<GridTrack>, IEquatable<GridTrackList>
{
    private readonly GridTrack[] _tracks;
    public static GridTrackList None { get; } = new(Array.Empty<GridTrack>(), copy: false);

    public GridTrackList(params GridTrack[] tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        _tracks = (GridTrack[])tracks.Clone();
    }
    private GridTrackList(GridTrack[] tracks, bool copy) => _tracks = copy ? (GridTrack[])tracks.Clone() : tracks;
    public int Count => _tracks.Length;
    public GridTrack this[int index] => _tracks[index];
    public IEnumerator<GridTrack> GetEnumerator() => ((IEnumerable<GridTrack>)_tracks).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public bool Equals(GridTrackList? other) => other is not null && this.SequenceEqual(other);
    public override bool Equals(object? obj) => obj is GridTrackList other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var track in this) hash.Add(track);
        return hash.ToHashCode();
    }
    public static bool operator ==(GridTrackList? left, GridTrackList? right) => ReferenceEquals(left, right) || left is not null && left.Equals(right);
    public static bool operator !=(GridTrackList? left, GridTrackList? right) => !(left == right);
}

public enum GridPlacementKind { Auto, Line, Span }

public readonly struct GridPlacement : IEquatable<GridPlacement>
{
    private GridPlacement(GridPlacementKind kind, int value) => (Kind, Value) = (kind, value);
    public GridPlacementKind Kind { get; }
    public int Value { get; }
    public bool IsAuto => Kind == GridPlacementKind.Auto;
    public static GridPlacement Auto { get; } = new(GridPlacementKind.Auto, 0);
    public static GridPlacement Line(int value) => Positive(GridPlacementKind.Line, value);
    public static GridPlacement Span(int value) => Positive(GridPlacementKind.Span, value);
    private static GridPlacement Positive(GridPlacementKind kind, int value) =>
        value > 0 ? new(kind, value) : throw new ArgumentOutOfRangeException(nameof(value), "A grid placement must be a positive integer.");
    public bool Equals(GridPlacement other) => Kind == other.Kind && Value == other.Value;
    public override bool Equals(object? obj) => obj is GridPlacement other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Kind, Value);
    public static bool operator ==(GridPlacement left, GridPlacement right) => left.Equals(right);
    public static bool operator !=(GridPlacement left, GridPlacement right) => !left.Equals(right);
}

public static class LayoutProperties
{
    public static StyleProperty<int> Order { get; } = new("order", 0, false, StyleEffect.Layout);
    public static StyleProperty<PositionMode> Position { get; } = Choice("position", PositionMode.Static);
    public static StyleProperty<int?> ZIndex { get; } = new("z-index", null, false, StyleEffect.Layout);
    public static StyleProperty<LayoutInset> Top { get; } = Inset("top");
    public static StyleProperty<LayoutInset> Right { get; } = Inset("right");
    public static StyleProperty<LayoutInset> Bottom { get; } = Inset("bottom");
    public static StyleProperty<LayoutInset> Left { get; } = Inset("left");
    public static StyleProperty<LayoutDisplay> Display { get; } = Choice("display", LayoutDisplay.Inline);
    public static StyleProperty<GridTrackList> GridTemplateColumns { get; } = new("grid-template-columns", GridTrackList.None, false, StyleEffect.Layout,
        value => value is not null);
    public static StyleProperty<GridPlacement> GridColumnStart { get; } = new("grid-column-start", GridPlacement.Auto, false, StyleEffect.Layout,
        value => Enum.IsDefined(value.Kind) && (value.Kind is GridPlacementKind.Auto or GridPlacementKind.Line) && (value.IsAuto || value.Value > 0));
    public static StyleProperty<GridPlacement> GridColumnEnd { get; } = new("grid-column-end", GridPlacement.Auto, false, StyleEffect.Layout,
        value => Enum.IsDefined(value.Kind) && (value.Kind is GridPlacementKind.Auto or GridPlacementKind.Span) && (value.IsAuto || value.Value > 0));
    public static StyleProperty<GridJustifyItems> JustifyItems { get; } = Choice("justify-items", GridJustifyItems.Normal);
    public static StyleProperty<GridJustifySelf> JustifySelf { get; } = Choice("justify-self", GridJustifySelf.Auto);
    public static StyleProperty<TableLayoutMode> TableLayout { get; } = Choice("table-layout", TableLayoutMode.Auto);
    public static StyleProperty<TableBorderCollapse> BorderCollapse { get; } = new("border-collapse", TableBorderCollapse.Separate, true, StyleEffect.Layout, value => Enum.IsDefined(value));
    public static StyleProperty<TableBorderSpacing> BorderSpacing { get; } = new("border-spacing", default, true, StyleEffect.Layout,
        value => double.IsFinite(value.Horizontal) && value.Horizontal >= 0 && double.IsFinite(value.Vertical) && value.Vertical >= 0);
    public static StyleProperty<TableVerticalAlign> VerticalAlign { get; } = Choice("vertical-align", TableVerticalAlign.Baseline);
    public static StyleProperty<ListStyleType> ListStyleType { get; } = new("list-style-type", Gubb.Layout.ListStyleType.Disc, true, StyleEffect.Layout, Enum.IsDefined);
    public static StyleProperty<OverflowMode> OverflowY { get; } = Choice("overflow-y", OverflowMode.Visible);
    public static StyleProperty<OverflowMode> OverflowX { get; } = Choice("overflow-x", OverflowMode.Visible);
    public static StyleProperty<LayoutBoxSizing> BoxSizing { get; } = Choice("box-sizing", LayoutBoxSizing.ContentBox);
    public static StyleProperty<FlexDirection> Direction { get; } = Choice("flex-direction", FlexDirection.Row);
    public static StyleProperty<FlexWrap> Wrap { get; } = Choice("flex-wrap", FlexWrap.NoWrap);
    public static StyleProperty<FlexAlignItems> AlignItems { get; } = Choice("align-items", FlexAlignItems.Stretch);
    public static StyleProperty<FlexAlignSelf> AlignSelf { get; } = Choice("align-self", FlexAlignSelf.Auto);
    public static StyleProperty<FlexJustifyContent> JustifyContent { get; } = Choice("justify-content", FlexJustifyContent.FlexStart);
    public static StyleProperty<FlexAlignContent> AlignContent { get; } = Choice("align-content", FlexAlignContent.Stretch);
    /// <summary>The legacy scalar gap declaration, which contributes to both axes.</summary>
    public static StyleProperty<double> Gap { get; } = Number("gap");
    public static StyleProperty<double> RowGap { get; } = Number("row-gap");
    public static StyleProperty<double> ColumnGap { get; } = Number("column-gap");
    public static StyleProperty<double> FlexGrow { get; } = Number("flex-grow");
    public static StyleProperty<double> FlexShrink { get; } = Number("flex-shrink", 1);
    public static StyleProperty<LayoutLength> FlexBasis { get; } = Length("flex-basis", LayoutLength.Auto, false, true, false);
    public static StyleProperty<LayoutLength> Width { get; } = Length("width", LayoutLength.Auto, true, true, false);
    public static StyleProperty<LayoutLength> Height { get; } = Length("height", LayoutLength.Auto, false, true, false);
    public static StyleProperty<LayoutLength> MinWidth { get; } = Length("min-width", LayoutLength.Auto, true, true, false);
    public static StyleProperty<LayoutLength> MinHeight { get; } = Length("min-height", LayoutLength.Auto, false, true, false);
    public static StyleProperty<LayoutLength> MaxWidth { get; } = Length("max-width", LayoutLength.None, true, false, true);
    public static StyleProperty<LayoutLength> MaxHeight { get; } = Length("max-height", LayoutLength.None, false, false, true);
    public static StyleProperty<double> PaddingLeft { get; } = Number("padding-left");
    public static StyleProperty<double> PaddingRight { get; } = Number("padding-right");
    public static StyleProperty<double> PaddingTop { get; } = Number("padding-top");
    public static StyleProperty<double> PaddingBottom { get; } = Number("padding-bottom");
    public static StyleProperty<double> MarginLeft { get; } = Number("margin-left");
    public static StyleProperty<double> MarginRight { get; } = Number("margin-right");
    public static StyleProperty<double> MarginTop { get; } = Number("margin-top");
    public static StyleProperty<double> MarginBottom { get; } = Number("margin-bottom");
    public static StyleProperty<LayoutLength> BorderLeftWidth { get; } = BorderWidth("border-left-width");
    public static StyleProperty<LayoutLength> BorderRightWidth { get; } = BorderWidth("border-right-width");
    public static StyleProperty<LayoutLength> BorderTopWidth { get; } = BorderWidth("border-top-width");
    public static StyleProperty<LayoutLength> BorderBottomWidth { get; } = BorderWidth("border-bottom-width");
    public static StyleProperty<LayoutBorderStyle> BorderLeftStyle { get; } = Choice("border-left-style", LayoutBorderStyle.None);
    public static StyleProperty<LayoutBorderStyle> BorderRightStyle { get; } = Choice("border-right-style", LayoutBorderStyle.None);
    public static StyleProperty<LayoutBorderStyle> BorderTopStyle { get; } = Choice("border-top-style", LayoutBorderStyle.None);
    public static StyleProperty<LayoutBorderStyle> BorderBottomStyle { get; } = Choice("border-bottom-style", LayoutBorderStyle.None);
    public static StyleProperty<RgbColor?> BorderLeftColor { get; } = Colour("border-left-color");
    public static StyleProperty<RgbColor?> BorderRightColor { get; } = Colour("border-right-color");
    public static StyleProperty<RgbColor?> BorderTopColor { get; } = Colour("border-top-color");
    public static StyleProperty<RgbColor?> BorderBottomColor { get; } = Colour("border-bottom-color");

    private static StyleProperty<T> Choice<T>(string name, T initial) where T : struct, Enum =>
        new(name, initial, false, StyleEffect.Layout, value => Enum.IsDefined(value));
    private static StyleProperty<double> Number(string name, double initial = 0) =>
        new(name, initial, false, StyleEffect.Layout, value => double.IsFinite(value) && value >= 0);
    private static StyleProperty<RgbColor?> Colour(string name) => new(name, null, false, StyleEffect.Paint);
    private static StyleProperty<LayoutLength> BorderWidth(string name) => new(name, LayoutLength.Auto, false, StyleEffect.Layout,
        value => value.Kind is LayoutLengthKind.Auto or LayoutLengthKind.Pixels);
    private static StyleProperty<LayoutInset> Inset(string name) => new(name, LayoutInset.Auto, false, StyleEffect.Layout, value => Enum.IsDefined(value.Kind) && double.IsFinite(value.Value));
    private static StyleProperty<LayoutLength> Length(string name, LayoutLength initial, bool intrinsic, bool auto, bool none) =>
        new(name, initial, false, StyleEffect.Layout, value => value.Kind is LayoutLengthKind.Pixels or LayoutLengthKind.Percentage or LayoutLengthKind.Em or LayoutLengthKind.Rem ||
            auto && value.IsAuto || none && value.Kind == LayoutLengthKind.None || intrinsic && value.Kind is LayoutLengthKind.MinContent or LayoutLengthKind.MaxContent);
}
