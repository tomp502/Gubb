using Gubb.Layout;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CoreCssValueParserTests
{
    [TestCase("calc(12px + 3px * 2)", 18)]
    [TestCase("clamp(4px, 2px + 3px, 9px)", 5)]
    [TestCase("min(18px, max(7px, 11px))", 11)]
    public void Same_unit_math_returns_the_expected_length(string expression, double expected)
    {
        var result = CssSelectedValueParser.ParseMathExpression(expression);
        Assert.That(result.Kind, Is.EqualTo(CssSelectedValueParser.CssMathKind.Pixels));
        Assert.That(result.Value, Is.EqualTo(expected));
    }

    [TestCase("calc(1px + 1em)")]
    [TestCase("calc(1px / 0)")]
    [TestCase("clamp(4px, 9em, 20px)")]
    public void Math_rejects_incompatible_or_undefined_operands(string expression) =>
        Assert.Throws<FormatException>(() => CssSelectedValueParser.ParseMathExpression(expression));

    [Test]
    public void Length_math_accepts_non_negative_clamp_and_rejects_negative_result()
    {
        var width = (LayoutLength)CssSelectedValueParser.Parse("width", "clamp(20px, 25px, 30px)").Value!;
        Assert.That(width, Is.EqualTo(LayoutLength.Pixels(25)));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("width", "calc(2px - 5px)"));
    }

    [Test]
    public void Insets_preserve_signed_units_while_size_rejects_them()
    {
        Assert.That(CssSelectedValueParser.ParseInsetValue("-1.5em"), Is.EqualTo(LayoutInset.Em(-1.5)));
        Assert.That(CssSelectedValueParser.ParseInsetValue("-4%"), Is.EqualTo(LayoutInset.Percentage(-4)));
        Assert.That(CssSelectedValueParser.ParseInsetValue("auto"), Is.EqualTo(LayoutInset.Auto));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("width", "-1px"));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.ParseInsetValue("calc(1px + 2px)"));
    }

    [Test]
    public void Grid_repeat_expands_supported_tracks_to_canonical_values()
    {
        Assert.That(CssSelectedValueParser.ParseGridTrackList("12px repeat(2, minmax(0, 1fr) 8px)", allowRepeat: true),
            Is.EqualTo("12px minmax(0,1fr) 8px minmax(0,1fr) 8px"));
        Assert.That(CssSelectedValueParser.ParseGridTrackList("0 2.5PX", allowRepeat: true), Is.EqualTo("0px 2.5px"));
    }

    [TestCase("repeat(0, 5px)")]
    [TestCase("repeat(2, 1fr)")]
    [TestCase("10px20px")]
    public void Grid_track_list_rejects_unsupported_repeat_or_track_syntax(string input) =>
        Assert.Throws<FormatException>(() => CssSelectedValueParser.ParseGridTrackList(input, allowRepeat: true));

    [Test]
    public void Grid_column_parses_line_and_span_and_rejects_span_as_start()
    {
        var expanded = CssSelectedValueParser.ExpandShorthand("grid-column", "2 / span 3", StyleKeyword.Value);
        Assert.That(expanded.Select(x => (x.Key, x.Value)), Is.EqualTo(new[]
        {
            ("grid-column-start", "2"), ("grid-column-end", "span 3")
        }));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("grid-column-start", "span 2"));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("grid-column-end", "-1"));
    }

    [Test]
    public void Gap_expansion_uses_row_then_column_order_and_requires_at_most_two_values()
    {
        var single = CssSelectedValueParser.ExpandShorthand("gap", "6px", StyleKeyword.Value);
        Assert.That(single.Select(x => (x.Key, x.Value)), Is.EqualTo(new[] { ("row-gap", "6px"), ("column-gap", "6px") }));
        var pair = CssSelectedValueParser.ExpandShorthand("gap", "3px 9px", StyleKeyword.Value);
        Assert.That(pair.Select(x => (x.Key, x.Value)), Is.EqualTo(new[] { ("row-gap", "3px"), ("column-gap", "9px") }));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.ExpandShorthand("gap", "1px 2px 3px", StyleKeyword.Value));
    }

    [TestCase("1 2 3px", "1", "2", "3px")]
    [TestCase("auto", "1", "1", "auto")]
    [TestCase("none", "0", "0", "auto")]
    public void Flex_shorthand_expands_factor_basis_and_keywords(string input, string grow, string shrink, string basis)
    {
        var expanded = CssSelectedValueParser.ExpandShorthand("flex", input, StyleKeyword.Value);
        Assert.That(expanded.Select(x => x.Value), Is.EqualTo(new[] { grow, shrink, basis }));
        Assert.That(expanded.Select(x => x.Key), Is.EqualTo(new[] { "flex-grow", "flex-shrink", "flex-basis" }));
    }

    [Test]
    public void Flex_rejects_invalid_basis_and_preserves_reset_keyword_on_each_longhand()
    {
        Assert.Throws<FormatException>(() => CssSelectedValueParser.ExpandShorthand("flex", "1 2 nonsense", StyleKeyword.Value));
        var reset = CssSelectedValueParser.ExpandShorthand("flex", "initial", StyleKeyword.Initial);
        Assert.That(reset.Select(x => (x.Key, x.Value, x.Keyword)), Is.EqualTo(new[]
        {
            ("flex-grow", "initial", StyleKeyword.Initial), ("flex-shrink", "initial", StyleKeyword.Initial),
            ("flex-basis", "initial", StyleKeyword.Initial)
        }));
    }
}
