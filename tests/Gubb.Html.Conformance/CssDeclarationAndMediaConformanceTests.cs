using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class CssDeclarationAndMediaConformanceTests
{
    private const string Gradient = "linear-gradient(to bottom, #000000 0%, #ffffff 100%)";

    [Test]
    public void Unnamed_container_width_rules_and_container_type_survive_compile_and_codec()
    {
        const string html = """
            <style>
            .pane { --container: inline-size; container-type: var(--container); }
            .find-row { display: block; }
            @container (min-width: 320px) and (max-width: 640px) {
              .find-row { display: flex; }
            }
            </style>
            <div id="pane" class="pane"><div id="find-row" class="find-row"></div></div>
            """;

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html, "container-width.html"));
        CompiledStyleRule query = compiled.Rules.Single(rule => rule.ContainerWidth is not null);
        Assert.That(query.ContainerWidth, Is.EqualTo(new ContainerWidthCondition(320, 640)));

        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.SetStyleSheets([prepared.StyleSheet]);
        root.AddChild(prepared.Instance);
        var resolver = new StyleResolver();
        UiElement pane = prepared.Instance.Find<UiElement>("pane")!;
        UiElement findRow = prepared.Instance.Find<UiElement>("find-row")!;

        Assert.Throws<InvalidOperationException>(() => resolver.Update(root));
        foreach ((double width, LayoutDisplay expectedDisplay) in new[]
                 {
                     (319d, LayoutDisplay.Block),
                     (320d, LayoutDisplay.Flex),
                     (640d, LayoutDisplay.Flex),
                     (641d, LayoutDisplay.Block)
                 })
        {
            resolver.Update(root, width);
            Assert.That(pane.TryGetEffectiveStyle(LayoutProperties.ContainerType,
                out EffectiveStyle<LayoutContainerType> containerType), Is.True);
            Assert.That(containerType.Value, Is.EqualTo(LayoutContainerType.InlineSize));
            Assert.That(findRow.TryGetEffectiveStyle(LayoutProperties.Display,
                out EffectiveStyle<LayoutDisplay> display), Is.True);
            Assert.That(display.Value, Is.EqualTo(expectedDisplay), $"at viewport width {width}px");
        }

        Assert.Throws<ArgumentException>(() => CompiledStyleRule.ForContainerWidth(
            Selector.Parse(".target"), [], default));
    }

    [TestCase("@container .named (min-width: 320px) { .target { display: block; } }")]
    [TestCase("@container (min-height: 320px) { .target { display: block; } }")]
    [TestCase("@container (min-width: 320em) { .target { display: block; } }")]
    [TestCase("@container (min-width: 320px) and { .target { display: block; } }")]
    public void Container_queries_reject_names_height_and_font_relative_widths(string query)
    {
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            $"<style>{query}</style><div class=\"target\"></div>", "unsupported-container-query.html"));
    }

    [Test]
    public void Background_shorthand_resets_image_and_obeys_order_and_importance_after_codec_round_trip()
    {
        CompiledUiDescription ordered = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ background-image: {Gradient}; background: #ff0000; }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle orderedStyle = Resolve(ordered);
        Assert.That(orderedStyle.Resolver.GetEffective(orderedStyle.Target, StyleProperties.BackgroundImage), Is.Null);
        Assert.That(orderedStyle.Resolver.GetEffective(orderedStyle.Target, StyleProperties.BackgroundColor), Is.EqualTo(new RgbaColor(255, 0, 0, 255)));

        CompiledUiDescription important = RoundTrip(HtmlUiCompiler.Compile(
            "<style>#target { background: #ff0000 !important; background: #0000ff; }</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle importantStyle = Resolve(important);
        Assert.That(importantStyle.Resolver.GetEffective(importantStyle.Target, StyleProperties.BackgroundColor), Is.EqualTo(new RgbaColor(255, 0, 0, 255)));
    }

    [Test]
    public void Variable_background_shorthand_resets_gradient_and_invalid_computed_value_resets_with_diagnostic()
    {
        CompiledUiDescription valid = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ background-image: {Gradient}; --paint: #00ff00; background: var(--paint); }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle validStyle = Resolve(valid);
        Assert.That(validStyle.Resolver.GetEffective(validStyle.Target, StyleProperties.BackgroundImage), Is.Null);
        Assert.That(validStyle.Resolver.GetEffective(validStyle.Target, StyleProperties.BackgroundColor), Is.EqualTo(new RgbaColor(0, 255, 0, 255)));

        CompiledUiDescription invalid = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ background-image: {Gradient}; --paint: nonsense; background: var(--paint); }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle invalidStyle = Resolve(invalid);
        Assert.That(invalidStyle.Resolver.GetEffective(invalidStyle.Target, StyleProperties.BackgroundImage), Is.Null);
        Assert.That(invalidStyle.Resolver.GetEffective(invalidStyle.Target, StyleProperties.BackgroundColor), Is.Null);
        Assert.That(invalidStyle.Root.StyleDiagnostics, Has.Some.Matches<StyleResolutionDiagnostic>(item => item is { PropertyName: "background" }));
    }

    [Test]
    public void Supported_gradient_round_trips_and_malformed_gradient_is_rejected()
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ background-image: {Gradient}; }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle style = Resolve(compiled);
        CssVerticalGradient? gradient = style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundImage);
        Assert.That(gradient?.Stops, Is.EqualTo(new[] { new CssGradientStop(0, new RgbColor(0, 0, 0)), new CssGradientStop(1, new RgbColor(255, 255, 255)) }));

        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<style>#target { background-image: linear-gradient(to right, #000000 0%, #ffffff 100%); }</style><div><div id=\"target\"></div></div>"));
    }

    [Test]
    public void Background_none_clears_both_typed_values_after_codec_round_trip()
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ background-color: #123456; background-image: {Gradient}; background: none; }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle style = Resolve(compiled);

        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundColor),
            Is.EqualTo(new RgbaColor(0, 0, 0, 0)));
        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundImage), Is.Null);
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void Variable_background_gradient_keeps_independent_colour_and_stronger_image_winners()
    {
        const string independentGradient = "linear-gradient(to bottom, #112233 0%, #445566 100%)";
        const string substitutedGradient = "linear-gradient(to bottom, #abcdef 0%, #fedcba 100%)";
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ background-image: {independentGradient} !important; --paint: {substitutedGradient}; background: var(--paint); background-color: #ff0000; }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle style = Resolve(compiled);

        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundColor),
            Is.EqualTo(new RgbaColor(255, 0, 0, 255)), "The later independent colour declaration must win.");
        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundImage)?.Stops,
            Is.EqualTo(new[]
            {
                new CssGradientStop(0, new RgbColor(0x11, 0x22, 0x33)),
                new CssGradientStop(1, new RgbColor(0x44, 0x55, 0x66))
            }), "The stronger independent image declaration must survive the shorthand.");
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);

        CompiledUiDescription substituted = RoundTrip(HtmlUiCompiler.Compile(
            "<style>#target { --paint: linear-gradient(to bottom, #abcdef 0%, #fedcba 100%); background: var(--paint); background-color: #ff0000; }</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle substitutedStyle = Resolve(substituted);
        Assert.That(substitutedStyle.Resolver.GetEffective(substitutedStyle.Target, StyleProperties.BackgroundColor),
            Is.EqualTo(new RgbaColor(255, 0, 0, 255)));
        Assert.That(substitutedStyle.Resolver.GetEffective(substitutedStyle.Target, StyleProperties.BackgroundImage)?.Stops,
            Is.EqualTo(new[]
            {
                new CssGradientStop(0, new RgbColor(0xab, 0xcd, 0xef)),
                new CssGradientStop(1, new RgbColor(0xfe, 0xdc, 0xba))
            }), "The image supplied through var() must be the effective image when no stronger image competes.");
    }

    [Test]
    public void Invalid_variable_gradient_shorthand_does_not_restore_or_partially_apply_prior_winners()
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ background-color: #123456; background-image: {Gradient}; --bad: linear-gradient(to right, #ff0000 0%, #0000ff 100%); background: var(--bad); }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle style = Resolve(compiled);

        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundColor), Is.Null);
        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundImage), Is.Null);
        Assert.That(style.Root.StyleDiagnostics, Has.Some.Matches<StyleResolutionDiagnostic>(item => item is { PropertyName: "background" }));

        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<style>#target { background: linear-gradient(to right, #ff0000 0%, #0000ff 100%); }</style><div id=\"target\"></div>"));
    }

    [TestCase("hsl(0 100% 50%)", 255, 0, 0)]
    [TestCase("hwb(120 0% 0%)", 0, 255, 0)]
    [TestCase("hwb(240 0% 0%)", 0, 0, 255)]
    public void Literal_hsl_and_hwb_colours_survive_compile_codec_and_resolution(
        string authoredColour, int red, int green, int blue)
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ color: {authoredColour}; }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle style = Resolve(compiled);

        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.Color), Is.EqualTo(new RgbColor((byte)red, (byte)green, (byte)blue)));
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);
    }

    [TestCase("row", FlexDirection.Row)]
    [TestCase("row-reverse", FlexDirection.RowReverse)]
    [TestCase("column", FlexDirection.Column)]
    [TestCase("column-reverse", FlexDirection.ColumnReverse)]
    public void Flex_flow_and_even_distribution_lower_to_typed_effective_properties(
        string authoredDirection, FlexDirection expectedDirection)
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ flex-flow: {authoredDirection} wrap; flex: 2 3 17px; justify-content: space-evenly; align-content: space-evenly; }}</style><div id=\"target\"></div>"));
        using ResolvedStyle style = Resolve(compiled);

        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.Direction), Is.EqualTo(expectedDirection));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.Wrap), Is.EqualTo(FlexWrap.Wrap));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.JustifyContent), Is.EqualTo(FlexJustifyContent.SpaceEvenly));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.AlignContent), Is.EqualTo(FlexAlignContent.SpaceEvenly));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.FlexGrow), Is.EqualTo(2d));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.FlexShrink), Is.EqualTo(3d));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.FlexBasis), Is.EqualTo(LayoutLength.Pixels(17)));
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<style>#target { flex-flow: row wrap-reverse; }</style><div id=\"target\"></div>"));
    }

    [Test]
    public void Nested_is_where_and_not_selectors_survive_compile_codec_and_filter_resolution()
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            "<style>div:is(.panel, :where(#target, .other)):not(.disabled, #blocked) { color: #13579b; }</style><div><div id=\"target\" class=\"item\"></div><div id=\"blocked\" class=\"other\"></div><div id=\"disabled\" class=\"panel disabled\"></div></div>"));
        using ResolvedStyle style = Resolve(compiled);
        UiElement blocked = style.Prepared.Instance.Find<UiElement>("blocked")!;
        UiElement disabled = style.Prepared.Instance.Find<UiElement>("disabled")!;

        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.Color), Is.EqualTo(new RgbColor(0x13, 0x57, 0x9b)));
        Assert.That(style.Resolver.GetEffective(blocked, StyleProperties.Color), Is.Not.EqualTo(new RgbColor(0x13, 0x57, 0x9b)));
        Assert.That(style.Resolver.GetEffective(disabled, StyleProperties.Color), Is.Not.EqualTo(new RgbColor(0x13, 0x57, 0x9b)));
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void Read_state_and_placeholder_selectors_follow_loaded_textbox_state()
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            "<style>input { background-color: #010203; } input:read-write { color: #123456; } input:read-only { color: #654321; } input:placeholder-shown { background-color: #abcdef; }</style><div><input id=\"target\" type=\"text\" placeholder=\"Enter a value\" /></div>"));
        using ResolvedStyle style = Resolve(compiled);
        var box = (TextBox)style.Target;

        Assert.That(style.Resolver.GetEffective(box, StyleProperties.Color), Is.EqualTo(new RgbColor(0x12, 0x34, 0x56)));
        Assert.That(style.Resolver.GetEffective(box, StyleProperties.BackgroundColor), Is.EqualTo(new RgbaColor(0xab, 0xcd, 0xef, 255)));

        box.Text = "typed";
        style.Resolver.Update(style.Root);
        Assert.That(style.Resolver.GetEffective(box, StyleProperties.Color), Is.EqualTo(new RgbColor(0x12, 0x34, 0x56)));
        Assert.That(style.Resolver.GetEffective(box, StyleProperties.BackgroundColor), Is.EqualTo(new RgbaColor(0x01, 0x02, 0x03, 255)));

        box.IsReadOnly = true;
        style.Resolver.Update(style.Root);
        Assert.That(style.Resolver.GetEffective(box, StyleProperties.Color), Is.EqualTo(new RgbColor(0x65, 0x43, 0x21)));

        box.Text = string.Empty;
        style.Resolver.Update(style.Root);
        Assert.That(style.Resolver.GetEffective(box, StyleProperties.Color), Is.EqualTo(new RgbColor(0x65, 0x43, 0x21)));
        Assert.That(style.Resolver.GetEffective(box, StyleProperties.BackgroundColor), Is.EqualTo(new RgbaColor(0xab, 0xcd, 0xef, 255)));
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void Root_ascii_selector_spacing_and_nth_child_filter_loaded_elements()
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            "<style>:root { font-size: 19px; } :root\t#container > span[id=\"target\"][class~=\"item\"]:nth-child(2 of .item) { color: #2468ac; } span[id=\"target\"] { width: 71px; } span[class~=\"item\"] { height: 13px; } #hidden { visibility: hidden; }</style><div><div id=\"container\"><span id=\"first\" class=\"item\"></span><span id=\"other\" class=\"not-item\"></span><span id=\"target\" class=\"item selected\"></span><span id=\"third\" class=\"item\"></span><div id=\"hidden\"></div></div></div>"));
        using ResolvedStyle style = Resolve(compiled);
        UiElement first = style.Prepared.Instance.Find<UiElement>("first")!;
        UiElement other = style.Prepared.Instance.Find<UiElement>("other")!;
        UiElement third = style.Prepared.Instance.Find<UiElement>("third")!;
        UiElement hidden = style.Prepared.Instance.Find<UiElement>("hidden")!;

        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.Color), Is.EqualTo(new RgbColor(0x24, 0x68, 0xac)));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(71)));
        Assert.That(style.Resolver.GetEffective(first, LayoutProperties.Width), Is.EqualTo(LayoutLength.Auto));
        Assert.That(style.Resolver.GetEffective(other, LayoutProperties.Width), Is.EqualTo(LayoutLength.Auto));
        Assert.That(style.Resolver.GetEffective(third, LayoutProperties.Width), Is.EqualTo(LayoutLength.Auto));
        Assert.That(style.Resolver.GetEffective(first, LayoutProperties.Height), Is.EqualTo(LayoutLength.Pixels(13)));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.Height), Is.EqualTo(LayoutLength.Pixels(13)));
        Assert.That(style.Resolver.GetEffective(third, LayoutProperties.Height), Is.EqualTo(LayoutLength.Pixels(13)));
        Assert.That(style.Resolver.GetEffective(other, LayoutProperties.Height), Is.EqualTo(LayoutLength.Auto));
        Assert.That(style.Resolver.GetEffective(first, StyleProperties.Color), Is.Not.EqualTo(new RgbColor(0x24, 0x68, 0xac)));
        Assert.That(style.Resolver.GetEffective(other, StyleProperties.Color), Is.Not.EqualTo(new RgbColor(0x24, 0x68, 0xac)));
        Assert.That(style.Resolver.GetEffective(third, StyleProperties.Color), Is.Not.EqualTo(new RgbColor(0x24, 0x68, 0xac)));
        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.FontSize), Is.EqualTo(19d));
        Assert.That(style.Resolver.GetEffective(hidden, StyleProperties.Visibility), Is.EqualTo(VisibilityMode.Hidden));
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void Focus_within_selector_survives_codec_and_does_not_match_unfocused_loaded_tree()
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            "<style>.panel:focus-within { width: 73px; }</style><div><section id=\"target\" class=\"panel\"><input id=\"entry\" type=\"text\" /></section></div>"));
        using ResolvedStyle style = Resolve(compiled);

        // The managed positive matcher is covered by TransitionAndEditingSelectorCoverageTests.FocusWithinMatchesAncestorOnlyWhileARealDescendantIsFocused.
        Assert.That(compiled.Rules.Single().Selector.SourceText, Is.EqualTo(".panel:focus-within"));
        Assert.That(compiled.Rules.Single().Selector.Specificity, Is.EqualTo(new Specificity(0, 2, 0)));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.Width), Is.EqualTo(LayoutLength.Auto));
    }

    [TestCase("width: 12px", 12)]
    [TestCase("WIDTH: 12px", 12)]
    [TestCase("width: 0", 0)]
    [TestCase("width: 1.25px", 1.25)]
    [TestCase("width: calc(8px + 4px)", 12)]
    [TestCase("width: calc(3px * 4)", 12)]
    [TestCase("width: min(12px, 18px)", 12)]
    [TestCase("width: max(6px, 12px)", 12)]
    [TestCase("width: clamp(4px, 12px, 20px)", 12)]
    [TestCase("--chosen: 12px; width: var(--chosen)", 12)]
    [TestCase("--chosen: 12px; width: var(--absent, var(--chosen))", 12)]
    [TestCase("width: 4px; width: 12px", 12)]
    public void Supported_width_declarations_lower_to_effective_lengths(string declarations, double expected)
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile($"<style>#target {{ {declarations}; }}</style><div><div id=\"target\"></div></div>", "width.css.html");
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(prepared.Instance.Find<UiElement>("target")!, LayoutProperties.Width),
            Is.EqualTo(LayoutLength.Pixels(expected)));
    }

    [Test]
    public void Registered_control_metrics_match_literal_values_after_compiled_deferred_resolution()
    {
        var sharedInk = new RgbColor(0x12, 0x34, 0x56);
        (string Key, string Literal, object Expected)[] metrics =
        [
            ("-gubb-scrollbar-min-thumb-length-px", "27px", 27d),
            ("-gubb-text-editor-scrollbar-gutter-width-px", "19px", 19d),
            ("-gubb-text-editor-scrollbar-separator-width-px", "3px", 3d),
            ("-gubb-splitter-grip-ink", "#123456", sharedInk),
            ("-gubb-splitter-grip-visible", "false", false),
            ("-gubb-splitter-grip-mark-length", "7px", 7d),
            ("-gubb-splitter-grip-mark-thickness", "3px", 3d),
            ("-gubb-splitter-grip-mark-gap", "2px", 2d),
            ("-gubb-bar-chart-axis-ink", "#123456", sharedInk),
            ("-gubb-bar-chart-label-ink", "#345678", new RgbColor(0x34, 0x56, 0x78)),
            ("-gubb-bar-chart-series-ink", "#56789a", new RgbColor(0x56, 0x78, 0x9a)),
            ("-gubb-bar-chart-axis-thickness-px", "2px", 2d),
            ("-gubb-bar-chart-value-band-px", "23px", 23d),
            ("-gubb-bar-chart-label-band-px", "29px", 29d),
            ("-gubb-bar-chart-band-gap-px", "5px", 5d),
            ("-gubb-bar-chart-bar-inset-px", "4px", 4d)
        ];

        Assert.That(metrics, Has.Length.EqualTo(16));
        foreach ((string key, string literal, object expected) in metrics)
        {
            using ResolvedStyle literalStyle = Resolve(RoundTrip(HtmlUiCompiler.Compile(
                $"<style>#target {{ {key}: {literal}; }}</style><div><div id=\"target\"></div></div>")));
            using ResolvedStyle deferredStyle = Resolve(RoundTrip(HtmlUiCompiler.Compile(
                $"<style>#target {{ --chosen: {literal}; {key}: var(--chosen); }}</style><div><div id=\"target\"></div></div>")));

            IStyleProperty property = FindLoadedProperty(literalStyle.Prepared.StyleSheet);
            Assert.That(ReadEffective(literalStyle, property), Is.EqualTo(expected), $"literal {key}");
            Assert.That(ReadEffective(deferredStyle, property), Is.EqualTo(expected), $"var() {key}");
            Assert.That(literalStyle.Root.StyleDiagnostics, Is.Empty, $"literal {key}");
            Assert.That(deferredStyle.Root.StyleDiagnostics, Is.Empty, $"var() {key}");
        }
    }

    [Test]
    public void Compiled_mixed_checkbox_state_selector_matches_both_states_and_updates_after_transitions()
    {
        const string source = """
            <style>
            #target:indeterminate { color: #aa0000; }
            #target:checked { color: #0000bb; }
            #target:indeterminate:checked { color: #00aa00; }
            </style>
            <div><input id="target" type="checkbox" /></div>
            """;
        CompiledUiDescription description = RoundTrip(HtmlUiCompiler.Compile(source, "mixed-checkbox.html"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();
        CheckBox target = prepared.Instance.Find<CheckBox>("target")!;
        target.ThreeState = true;

        target.CheckState = CheckBoxCheckState.Indeterminate;
        resolver.Update(root);
        Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(new RgbColor(0, 0xaa, 0)),
            "The combined selector wins only when both :indeterminate and :checked match.");

        target.CheckState = CheckBoxCheckState.Checked;
        resolver.Update(root);
        Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(new RgbColor(0, 0, 0xbb)),
            "A checked checkbox no longer matches :indeterminate.");

        target.CheckState = CheckBoxCheckState.Unchecked;
        resolver.Update(root);
        Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(new RgbColor(0x43, 0x53, 0x6b)),
            "An unchecked checkbox matches neither state rule.");
    }

    [Test]
    public void Deferred_splitter_metric_codec_rejects_invalid_source_type_keyword_and_var_framing()
    {
        const string key = "-gubb-splitter-grip-mark-length";
        CompiledUiDescription valid = HtmlUiCompiler.Compile(
            $"<style>#target {{ {key}: 7px; }}</style><div><div id=\"target\"></div></div>");
        CompiledStyleRule rule = valid.Rules.Single();

        AssertInvalidDeferredRoundTrip(valid, rule,
            new CompiledStyleValue(key, StyleKeyword.Value, CompiledValue.From(7d),
                DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand),
            "An authored CSS declaration must retain its source value as a string.");
        AssertInvalidDeferredRoundTrip(valid, rule,
            new CompiledStyleValue(key, StyleKeyword.Initial, default,
                DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand),
            "A deferred declaration has an unsupported keyword.");
        AssertInvalidDeferredRoundTrip(valid, rule,
            new CompiledStyleValue(key, StyleKeyword.Value, CompiledValue.From("var("),
                DeclarationKind: CompiledStyleDeclarationKind.DeferredLonghand),
            "An authored CSS declaration has invalid token framing or exceeds its limits.");
    }

    private static void AssertInvalidDeferredRoundTrip(CompiledUiDescription source, CompiledStyleRule sourceRule,
        CompiledStyleValue invalidDeclaration, string expectedReason)
    {
        var malformed = new CompiledUiDescription(source.Nodes,
            [new CompiledStyleRule(sourceRule.Selector, [invalidDeclaration], sourceRule.DiagnosticSelectorText)],
            source.RootNodeIndex, source.SourceMap);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => RoundTrip(malformed))!;
        Assert.That(error.Message, Is.EqualTo(expectedReason));
    }

    private static IStyleProperty FindLoadedProperty(StyleSheet sheet) =>
        sheet.Rules.SelectMany(rule => rule.Declarations)
            .OfType<IStyleDeclaration>()
            .Select(declaration => declaration.PropertyUntyped)
            .Single();

    private static object? ReadEffective(ResolvedStyle style, IStyleProperty property) => property switch
    {
        StyleProperty<double> number => style.Resolver.GetEffective(style.Target, number),
        StyleProperty<bool> boolean => style.Resolver.GetEffective(style.Target, boolean),
        StyleProperty<RgbColor> colour => style.Resolver.GetEffective(style.Target, colour),
        StyleProperty<RgbColor?> nullableColour => style.Resolver.GetEffective(style.Target, nullableColour),
        _ => throw new InvalidOperationException($"Unexpected registered property type for '{property}'.")
    };

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }

    private static ResolvedStyle Resolve(CompiledUiDescription description)
    {
        PreparedUi prepared = CompiledUiLoader.Prepare(description);
        var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        return new ResolvedStyle(prepared, root, resolver, prepared.Instance.Find<UiElement>("target")!);
    }

    private sealed class ResolvedStyle(PreparedUi prepared, UiRoot root, StyleResolver resolver, UiElement target) : IDisposable
    {
        public PreparedUi Prepared { get; } = prepared;
        public UiRoot Root { get; } = root;
        public StyleResolver Resolver { get; } = resolver;
        public UiElement Target { get; } = target;
        public void Dispose() { Root.Dispose(); Prepared.Dispose(); }
    }

    [TestCase("width: -1px", "Invalid value '-1px' for 'width'. Try a non-negative CSS length such as 140px.")]
    [TestCase("width: nonsense", "Invalid value 'nonsense' for 'width'. Try a non-negative CSS length such as 140px.")]
    [TestCase("width: 1e307in", "The px conversion is outside the supported numeric range.")]
    [TestCase("unknown-property: 1px", "Unsupported or invalid CSS value '1px' for 'unknown-property'.")]
    [TestCase("width: calc(1px +)", "Expected a supported finite CSS math expression.")]
    public void Unsupported_single_declarations_report_the_declaration_location(string declaration, string message)
    {
        string source = $"<style>#target {{ {declaration}; }}</style><div><div id=\"target\"></div></div>";
        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "bad.css.html"));

        Assert.That(error!.File, Is.EqualTo("bad.css.html"));
        Assert.That(error!.Message, Is.EqualTo($"bad.css.html(1,{source.IndexOf(declaration, StringComparison.Ordinal) + 1}): {message}"));
    }

    [TestCase("(min-width: 400px)", 399, 20)]
    [TestCase("(min-width: 400px)", 400, 30)]
    [TestCase("(max-width: 400px)", 401, 20)]
    [TestCase("(max-width: 400px)", 400, 30)]
    [TestCase("(min-width: 300px) and (max-width: 500px)", 400, 30)]
    [TestCase("(min-width: 500px), (max-width: 300px)", 400, 20)]
    public void Media_range_conditions_select_rules_at_viewport_boundaries(string condition, double viewport, double expected)
    {
        string source = $"<style>#target {{ width: 20px; }} @media {condition} {{ #target {{ width: 30px; }} }}</style><div><div id=\"target\"></div></div>";
        CompiledUiDescription description = HtmlUiCompiler.Compile(source, "media.html");
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();

        resolver.Update(root, viewport, 600);

        Assert.That(resolver.GetEffective(prepared.Instance.Find<UiElement>("target")!, LayoutProperties.Width),
            Is.EqualTo(LayoutLength.Pixels(expected)));
    }

    [TestCase("screen and (min-width: 10px)", "Only width and height pixel range conditions are supported in @media.")]
    [TestCase("(min-width: 10em)", "A media range must use px unless its value is unitless zero.")]
    [TestCase("(orientation: landscape)", "Only min-width, max-width, min-height and max-height are supported.")]
    [TestCase("(min-width: 10px) or (max-width: 20px)", "Only 'and' may join range conditions.")]
    public void Unsupported_media_condition_reports_its_single_defect(string condition, string message)
    {
        string source = $"<style>@media {condition} {{ #target {{ width: 30px; }} }}</style><div><div id=\"target\"></div></div>";
        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "bad-media.html"));

        Assert.That(error!.Message, Does.Contain(message));
    }
}
