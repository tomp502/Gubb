using Gubb.Compilation;
using Gubb.Layout;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class CoreCssValueParserTests
{
    [TestCase("none", "none")]
    [TestCase("blur()", "blur(0px)")]
    [TestCase("blur(0)", "blur(0px)")]
    [TestCase("blur(0px)", "blur(0px)")]
    [TestCase("BLUR(1.25px)", "blur(1.25px)")]
    [TestCase("blur(2.5PX)", "blur(2.5px)")]
    public void Filter_blur_accepts_none_or_one_non_negative_pixel_radius(string source, string expected)
    {
        CompiledValue parsed = CssSelectedValueParser.Parse("filter", source);

        Assert.That(parsed.Kind, Is.EqualTo(CompiledValueKind.String));
        Assert.That(parsed.Value, Is.EqualTo(expected));
    }

    [TestCase("blur(-1px)")]
    [TestCase("blur(1%)")]
    [TestCase("blur(1em)")]
    [TestCase("blur(1px) blur(2px)")]
    [TestCase("blur(1px), blur(2px)")]
    [TestCase("drop-shadow(1px 1px 1px #000)")]
    [TestCase("blur(calc(1px + 1px))")]
    public void Filter_blur_rejects_unsupported_values(string source) =>
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("backdrop-filter", source));

    [TestCase("0 6px 18px rgba(0, 0, 0, 0.32)", 0d, 6d, 18d, 0d, false, 82)]
    [TestCase("0 0 8px rgba(82,156,255,0.35)", 0d, 0d, 8d, 0d, false, 89)]
    [TestCase("inset 0px 0px 0px 6px #b92d91", 0d, 0d, 0d, 6d, true, 255)]
    public void Box_shadow_parses_single_soft_and_legacy_hard_inset_values(string source, double offsetX,
        double offsetY, double blur, double spread, bool inset, byte alpha)
    {
        BoxShadow shadow = BoxShadow.Parse(source)!.Value;

        Assert.That(shadow.OffsetX, Is.EqualTo(offsetX));
        Assert.That(shadow.OffsetY, Is.EqualTo(offsetY));
        Assert.That(shadow.Blur, Is.EqualTo(blur));
        Assert.That(shadow.Spread, Is.EqualTo(spread));
        Assert.That(shadow.Inset, Is.EqualTo(inset));
        Assert.That(shadow.Colour.A, Is.EqualTo(alpha));
        Assert.That(BoxShadow.Parse(shadow.ToString()), Is.EqualTo(shadow));
    }

    [TestCase("0px 0px -1px #fff")]
    [TestCase("0px 0px 1px 2px #fff, 0px 0px 2px #000")]
    [TestCase("0px 0px 1px rgba(0,0,0,invalid)")]
    public void Box_shadow_rejects_negative_blur_multiple_shadows_and_malformed_colour(string source) =>
        Assert.Throws<FormatException>(() => BoxShadow.Parse(source));

    [Test]
    public void Box_shadow_list_round_trips_function_commas_and_compares_layers_by_value()
    {
        const string source = "inset 0 2px 4px rgba(3, 8, 13, 0.48), inset 0 -1px 0 rgba(229, 243, 246, 0.30)";

        BoxShadowList parsed = BoxShadowList.Parse(source)!;
        BoxShadowList reparsed = BoxShadowList.Parse(parsed.ToString())!;

        Assert.That(parsed.Count, Is.EqualTo(2));
        Assert.That(parsed[0].Inset, Is.True);
        Assert.That(parsed[0].OffsetY, Is.EqualTo(2));
        Assert.That(parsed[1].OffsetY, Is.EqualTo(-1));
        Assert.That(parsed, Is.EqualTo(reparsed));
        Assert.That(parsed.GetHashCode(), Is.EqualTo(reparsed.GetHashCode()));
        Assert.That(CssSelectedValueParser.Parse("box-shadow", source).Value, Is.EqualTo(parsed.ToString()));
    }

    [TestCase("")]
    [TestCase(", 0 1px #000")]
    [TestCase("0 1px #000,")]
    [TestCase("0 1px #000,, 0 2px #fff")]
    [TestCase("0 1px #000, none")]
    [TestCase("0 1px #000, 0 0 -1px #fff")]
    [TestCase("0 1px rgba(0, 0, invalid, 0.5), 0 2px #fff")]
    public void Box_shadow_list_rejects_malformed_layers_atomically(string source) =>
        Assert.Throws<FormatException>(() => BoxShadowList.Parse(source));

    [Test]
    public void Box_shadow_list_none_is_null_and_single_layers_keep_their_value()
    {
        Assert.That(BoxShadowList.Parse("none"), Is.Null);
        BoxShadow shadow = BoxShadow.Parse("inset 0 0 0 6px #b92d91")!.Value;
        Assert.That(new BoxShadowList(shadow)[0], Is.EqualTo(shadow));
    }

    [TestCase("calc(12px + 3px * 2)", 18)]
    [TestCase("clamp(4px, 2px + 3px, 9px)", 5)]
    [TestCase("min(18px, max(7px, 11px))", 11)]
    public void Same_unit_math_returns_the_expected_length(string expression, double expected)
    {
        var result = CssSelectedValueParser.ParseMathExpression(expression);
        Assert.That(result.Kind, Is.EqualTo(CssSelectedValueParser.CssMathKind.Pixels));
        Assert.That(result.Value, Is.EqualTo(expected));
    }

    [TestCase("calc(1px / 0)")]
    [TestCase("calc(1px + 1)")]
    public void Math_rejects_incompatible_or_undefined_operands(string expression) =>
        Assert.Throws<FormatException>(() => CssSelectedValueParser.ParseMathExpression(expression));

    [Test]
    public void Mixed_font_lengths_remain_calculated_until_their_font_size_is_known()
    {
        var sum = CssSelectedValueParser.ParseMathExpression("calc(1px + 1em)");
        Assert.That(sum.Kind, Is.EqualTo(CssSelectedValueParser.CssMathKind.Calculated));
        Assert.That(sum.Length!.Value.ResolveCalculated(null, 16, 16), Is.EqualTo(17));

        var minimum = CssSelectedValueParser.ParseMathExpression("min(4px, 9em)");
        Assert.That(minimum.Kind, Is.EqualTo(CssSelectedValueParser.CssMathKind.Calculated));
        Assert.That(minimum.Length!.Value.ResolveCalculated(null, 16, 16), Is.EqualTo(4));

        var maximum = CssSelectedValueParser.ParseMathExpression("max(4px, 9em)");
        Assert.That(maximum.Kind, Is.EqualTo(CssSelectedValueParser.CssMathKind.Calculated));
        Assert.That(maximum.Length!.Value.ResolveCalculated(null, 16, 16), Is.EqualTo(144));

        var calculatedOperand = CssSelectedValueParser.ParseMathExpression("min(calc(1px + 1em), 30px)");
        Assert.That(calculatedOperand.Kind, Is.EqualTo(CssSelectedValueParser.CssMathKind.Calculated));
        Assert.That(calculatedOperand.Length!.Value.ResolveCalculated(null, 16, 16), Is.EqualTo(17));

        var clamped = CssSelectedValueParser.ParseMathExpression("clamp(4px, 9em, 20px)");
        Assert.That(clamped.Kind, Is.EqualTo(CssSelectedValueParser.CssMathKind.Calculated));
        Assert.That(clamped.Length!.Value.ResolveCalculated(null, 16, 16), Is.EqualTo(20));
        Assert.That(clamped.Length.Value.ResolveCalculated(null, 2, 2), Is.EqualTo(18));
    }

    [Test]
    public void Invalid_length_literal_guidance_stays_distinct_from_conversion_and_math_errors()
    {
        FormatException invalid = Assert.Throws<FormatException>(() =>
            CssSelectedValueParser.Parse("width", "not-a-length"))!;
        StringAssert.Contains("Invalid value 'not-a-length' for 'width'", invalid.Message);
        StringAssert.Contains("140px", invalid.Message);

        FormatException conversion = Assert.Throws<FormatException>(() =>
            CssSelectedValueParser.Parse("width", "1e308in"))!;
        StringAssert.Contains("conversion is outside the supported numeric range", conversion.Message);
        Assert.That(conversion.Message, Does.Not.Contain("Invalid value"));

        FormatException math = Assert.Throws<FormatException>(() =>
            CssSelectedValueParser.Parse("width", "calc(1px + 1)"))!;
        StringAssert.Contains("Expected a supported finite CSS math expression", math.Message);
        Assert.That(math.Message, Does.Not.Contain("140px"));

        FormatException directNumber = Assert.Throws<FormatException>(() =>
            CssSelectedValueParser.Parse("border-radius", "bad"))!;
        StringAssert.Contains("Expected a non-negative px number", directNumber.Message);
    }

    [Test]
    public void Length_math_accepts_non_negative_clamp_and_rejects_negative_result()
    {
        var width = (LayoutLength)CssSelectedValueParser.Parse("width", "clamp(20px, 25px, 30px)").Value!;
        Assert.That(width, Is.EqualTo(LayoutLength.Pixels(25)));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("width", "calc(2px - 5px)"));
    }

    [Test]
    public void Length_math_folds_signed_single_terms_before_checking_the_final_dimension()
    {
        LayoutLength padding = (LayoutLength)CssSelectedValueParser.Parse("padding-left",
            "calc(1em - 2px - 1em + 6px)").Value!;
        LayoutLength scaledPadding = (LayoutLength)CssSelectedValueParser.Parse("padding-left",
            "calc(2px * -1 + 6px)").Value!;
        LayoutLength negativeMargin = (LayoutLength)CssSelectedValueParser.Parse("margin-left",
            "calc(1em - 2px - 1em - 1px)").Value!;

        Assert.That(padding, Is.EqualTo(LayoutLength.Pixels(4)));
        Assert.That(scaledPadding, Is.EqualTo(LayoutLength.Pixels(4)));
        Assert.That(negativeMargin, Is.EqualTo(LayoutLength.Spacing(LayoutLengthKind.Pixels, -3)));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("width", "calc(1em - 2px - 1em - 1px)"));
        Assert.Throws<ArgumentOutOfRangeException>(() => LayoutLength.Calc(pixels: -2));
    }

    [Test]
    public void Mixed_length_math_keeps_units_until_layout_has_their_bases()
    {
        LayoutLength width = (LayoutLength)CssSelectedValueParser.Parse("width", "calc(100% - 48px)").Value!;
        Assert.That(width.Kind, Is.EqualTo(LayoutLengthKind.Calculated));
        Assert.That(width.ResolveCalculated(null, 16, 16), Is.Null);
        Assert.That(width.ResolveCalculated(500, 16, 16), Is.EqualTo(452));
        LayoutLength negativeFirst = (LayoutLength)CssSelectedValueParser.Parse("width", "calc(-48px + 100%)").Value!;
        Assert.That(negativeFirst, Is.EqualTo(width));

        LayoutLength constrained = (LayoutLength)CssSelectedValueParser.Parse("width", "clamp(240px, 30%, 480px)").Value!;
        Assert.That(constrained.ResolveCalculated(500, 16, 16), Is.EqualTo(240));
        Assert.That(constrained.ResolveCalculated(1200, 16, 16), Is.EqualTo(360));
        Assert.That(constrained.ResolveCalculated(2000, 16, 16), Is.EqualTo(480));
    }

    [Test]
    public void Aspect_ratio_accepts_auto_or_positive_finite_ratio()
    {
        Assert.That(CssSelectedValueParser.Parse("aspect-ratio", "auto").Value, Is.EqualTo("auto"));
        Assert.That(CssSelectedValueParser.Parse("aspect-ratio", "16 / 9").Value, Is.EqualTo((16d / 9d).ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("aspect-ratio", "0"));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("aspect-ratio", "16 / 0"));
    }

    [Test]
    public void Spacing_math_uses_em_and_rem_but_keeps_percentage_gaps_unsupported()
    {
        LayoutLength padding = (LayoutLength)CssSelectedValueParser.Parse("padding-left", "calc(1em - 2px)").Value!;
        Assert.That(padding.Kind, Is.EqualTo(LayoutLengthKind.Calculated));
        Assert.That(LayoutProperties.IsValidSpacingValue(LayoutProperties.PaddingLeft, padding), Is.True);
        Assert.That(padding.ResolveCalculated(null, 16, 16), Is.EqualTo(14));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("gap", "calc(1% + 2px)"));
    }

    [Test]
    public void Insets_preserve_signed_units_while_size_rejects_them()
    {
        Assert.That(CssSelectedValueParser.ParseInsetValue("-1.5em"), Is.EqualTo(LayoutInset.Em(-1.5)));
        Assert.That(CssSelectedValueParser.ParseInsetValue("-4%"), Is.EqualTo(LayoutInset.Percentage(-4)));
        Assert.That(CssSelectedValueParser.ParseInsetValue("auto"), Is.EqualTo(LayoutInset.Auto));
        Assert.That(CssSelectedValueParser.ParseInsetValue("calc(1px + 2px)"), Is.EqualTo(LayoutInset.Pixels(3)));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.Parse("width", "-1px"));
        Assert.Throws<FormatException>(() => CssSelectedValueParser.ParseInsetValue("calc(1px + 2%)"));
    }

    [Test]
    public void Grid_repeat_expands_supported_tracks_to_canonical_values()
    {
        Assert.That(CssSelectedValueParser.ParseGridTrackList("12px repeat(2, minmax(0, 1fr) 8px)", allowRepeat: true),
            Is.EqualTo("12px minmax(0,1fr) 8px minmax(0,1fr) 8px"));
        Assert.That(CssSelectedValueParser.ParseGridTrackList("0 2.5PX", allowRepeat: true), Is.EqualTo("0px 2.5px"));
        Assert.That(CssSelectedValueParser.ParseGridTrackList("1fr minmax(24px, 2fr) minmax(0px, 3fr)"),
            Is.EqualTo("1fr minmax(24px,2fr) minmax(0,3fr)"));
    }

    [Test]
    public void Grid_content_tracks_keep_their_kind_in_typed_and_canonical_values()
    {
        var expected = new GridTrackList(
            GridTrack.MaxContent,
            GridTrack.MinContent,
            GridTrack.Auto,
            GridTrack.Pixels(12),
            GridTrack.ZeroMinFraction(2),
            GridTrack.Fraction(3),
            GridTrack.MinMaxFraction(24, 4));

        var parsed = CssSelectedValueParser.ParseGridTrackListValue("MAX-CONTENT min-content auto 12px minmax(0, 2fr) 3FR minmax(24PX, 4Fr)");

        Assert.That(parsed, Is.EqualTo(expected));
        Assert.That(CssSelectedValueParser.FormatGridTrackList(parsed),
            Is.EqualTo("max-content min-content auto 12px minmax(0,2fr) 3fr minmax(24px,4fr)"));
        Assert.That(CssSelectedValueParser.ParseGridTrackList(
            CssSelectedValueParser.FormatGridTrackList(parsed)),
            Is.EqualTo(CssSelectedValueParser.FormatGridTrackList(parsed)));
    }

    [Test]
    public void Justify_content_accepts_normal_and_keeps_normal_as_its_initial_value()
    {
        Assert.That(LayoutProperties.JustifyContent.InitialValue, Is.EqualTo(FlexJustifyContent.Normal));
        Assert.That(CssSelectedValueParser.Parse("justify-content", "normal").Value, Is.EqualTo("normal"));
        Assert.That(CssSelectedValueParser.Parse("justify-content", "n\\6f rmal").Value, Is.EqualTo("normal"));
        Assert.That(CssSelectedValueParser.Parse("justify-content", "flex-start").Value, Is.EqualTo("flex-start"));
    }

    [Test]
    public void Grid_dynamic_repeat_preserves_mode_and_track_definition()
    {
        var fill = CssSelectedValueParser.ParseGridTrackListValue("repeat(auto-fill, minmax(100px, 1fr))");
        var fit = GridTrackList.AutoFit(100, 1);

        Assert.That(fill.RepeatKind, Is.EqualTo(GridRepeatKind.AutoFill));
        Assert.That(fill.Count, Is.EqualTo(1));
        Assert.That(fill[0], Is.EqualTo(GridTrack.MinMaxFraction(100, 1)));
        Assert.That(fill, Is.EqualTo(GridTrackList.AutoFill(100, 1)));
        Assert.That(fill, Is.Not.EqualTo(fit));
        Assert.That(fill.GetHashCode(), Is.EqualTo(GridTrackList.AutoFill(100, 1).GetHashCode()));
        Assert.That(CssSelectedValueParser.FormatGridTrackList(fit), Is.EqualTo("repeat(auto-fit,minmax(100px,1fr))"));
        Assert.That(CssSelectedValueParser.FormatGridTrackList(fill), Is.EqualTo("repeat(auto-fill,minmax(100px,1fr))"));
        Assert.That(CssSelectedValueParser.ParseGridTrackList(
            CssSelectedValueParser.FormatGridTrackList(fill)), Is.EqualTo(CssSelectedValueParser.FormatGridTrackList(fill)));
    }

    [TestCase("repeat(0, 5px)")]
    [TestCase("10px20px")]
    [TestCase("minmax(-1px, 1fr)")]
    [TestCase("minmax(1em, 1fr)")]
    [TestCase("repeat(auto-fill, minmax(0, 1fr))")]
    [TestCase("repeat(auto-fill, minmax(100px, 1fr) 20px)")]
    [TestCase("repeat(auto-fit, minmax(100px, 1fr) 20px)")]
    [TestCase("repeat(auto-fit, repeat(2, minmax(100px, 1fr)))")]
    [TestCase("repeat(auto-fill, minmax(100px, 1fr)) 20px")]
    [TestCase("repeat(auto-fit, minmax(100px, 2px))")]
    [TestCase("repeat(auto-fit, minmax(100px, 1em))")]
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
