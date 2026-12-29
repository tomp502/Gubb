using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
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
    public void Unknown_property_supports_block_is_skipped_and_following_styles_are_compiled()
    {
        const string html = """
            <style>
            @supports (animation-timeline: --thumb) {
              @supports (scroll-timeline-name: --panel) {
                #browser-only { display: grid; }
              }
            }
            #after { width: 12px; }
            </style>
            <div><div id="browser-only"></div><div id="after"></div></div>
            """;

        CompiledUiDescription compiled = HtmlUiCompiler.Compile(html, "browser-supports.html");

        Assert.That(compiled.Rules.Select(rule => rule.DiagnosticSelectorText), Is.EqualTo(new[] { "#after" }));
        Assert.That(compiled.Rules.Single().Declarations.Single().Key, Is.EqualTo("width"));
    }

    [TestCase("@supports (width: 12px) { #target { display: block; } }")]
    [TestCase("@supports (WIDTH: 12px) { #target { display: block; } }")]
    [TestCase("@supports (padding: 1px) { #target { display: block; } }")]
    [TestCase("@supports (gap: 1px) { #target { display: block; } }")]
    [TestCase("@supports (animation: none) { #target { display: block; } }")]
    [TestCase("@supports (text-decoration: none) { #target { display: block; } }")]
    [TestCase("@supports (not (animation-timeline: --thumb)) { #target { display: block; } }")]
    [TestCase("@supports (animation-timeline: --thumb) and (display: block) { #target { display: block; } }")]
    [TestCase("@supports (--timeline: --thumb) { #target { display: block; } }")]
    [TestCase("@supports (animation-timeline: --thumb) { #target { display: block; }")]
    public void Supports_rejects_known_custom_complex_and_unbalanced_conditions(string query)
    {
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            $"<style>{query}</style><div id=\"target\"></div>", "invalid-supports.html"));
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
        CssGradient? gradient = style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundImage);
        Assert.That(gradient?.Stops, Is.EqualTo(new[] { new CssGradientStop(0, new RgbaColor(0, 0, 0, 255)), new CssGradientStop(1, new RgbaColor(255, 255, 255, 255)) }));

        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<style>#target { background-image: conic-gradient(#000000, #ffffff); }</style><div><div id=\"target\"></div></div>"));
    }

    [TestCase("linear-gradient(to right, #000000, #ffffff)", CssGradientKind.Linear, 90)]
    [TestCase("linear-gradient(to left, #000000, #ffffff)", CssGradientKind.Linear, 270)]
    [TestCase("linear-gradient(to top, #000000, #ffffff)", CssGradientKind.Linear, 0)]
    [TestCase("linear-gradient(to bottom, #000000, #ffffff)", CssGradientKind.Linear, 180)]
    [TestCase("linear-gradient(90deg, #000000, #ffffff)", CssGradientKind.Linear, 90)]
    [TestCase("linear-gradient(100grad, #000000, #ffffff)", CssGradientKind.Linear, 90)]
    [TestCase("linear-gradient(1.5707963267948966rad, #000000, #ffffff)", CssGradientKind.Linear, 90)]
    [TestCase("linear-gradient(0.25turn, #000000, #ffffff)", CssGradientKind.Linear, 90)]
    [TestCase("linear-gradient(0, #000000, #ffffff)", CssGradientKind.Linear, 0)]
    public void Linear_gradient_directions_and_angles_survive_compile_and_codec(
        string value, CssGradientKind expectedKind, double expectedAngle)
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ background-image: {value}; }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle style = Resolve(compiled);
        CssGradient gradient = style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundImage)!;

        Assert.That(gradient.Kind, Is.EqualTo(expectedKind));
        Assert.That(gradient.AngleDegrees, Is.EqualTo(expectedAngle));
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);
    }

    [TestCase("linear-gradient(to top left, #000000, #ffffff)", CssGradientKind.ToTopLeft)]
    [TestCase("linear-gradient(to top right, #000000, #ffffff)", CssGradientKind.ToTopRight)]
    [TestCase("linear-gradient(to bottom right, #000000, #ffffff)", CssGradientKind.ToBottomRight)]
    [TestCase("linear-gradient(to left bottom, #000000, #ffffff)", CssGradientKind.ToBottomLeft)]
    public void Diagonal_gradient_keywords_keep_aspect_ratio_geometry(string value, CssGradientKind expectedKind)
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ background-image: {value}; }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle style = Resolve(compiled);
        CssGradient gradient = style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundImage)!;

        Assert.That(gradient.Kind, Is.EqualTo(expectedKind));
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void Gradient_stops_distribute_omitted_positions_and_clamp_decreasing_offsets()
    {
        CompiledUiDescription distributed = RoundTrip(HtmlUiCompiler.Compile(
            "<style>#target { background-image: linear-gradient(#000000, #555555, #aaaaaa, #ffffff); }</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle distributedStyle = Resolve(distributed);
        Assert.That(distributedStyle.Resolver.GetEffective(distributedStyle.Target, StyleProperties.BackgroundImage)?.Stops
            .Select(stop => stop.Offset), Is.EqualTo(new[] { 0d, 1d / 3, 2d / 3, 1d }));

        CompiledUiDescription decreasing = RoundTrip(HtmlUiCompiler.Compile(
            "<style>#target { background-image: linear-gradient(#000000 70%, #555555 20%, #ffffff); }</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle decreasingStyle = Resolve(decreasing);
        Assert.That(decreasingStyle.Resolver.GetEffective(decreasingStyle.Target, StyleProperties.BackgroundImage)?.Stops
            .Select(stop => stop.Offset), Is.EqualTo(new[] { .7, .7, 1d }));
    }

    [TestCase("radial-gradient(#000000, #ffffff)", CssGradientKind.Ellipse, .5, .5)]
    [TestCase("radial-gradient(circle, #000000, #ffffff)", CssGradientKind.Circle, .5, .5)]
    [TestCase("radial-gradient(ellipse at 28% 24%, #000000, #ffffff)", CssGradientKind.Ellipse, .28, .24)]
    [TestCase("radial-gradient(circle at top right, #000000, #ffffff)", CssGradientKind.Circle, 1, 0)]
    [TestCase("radial-gradient(ellipse at center 20%, #000000, #ffffff)", CssGradientKind.Ellipse, .5, .2)]
    [TestCase("radial-gradient(ellipse at left 20%, #000000, #ffffff)", CssGradientKind.Ellipse, 0, .2)]
    [TestCase("radial-gradient(ellipse at 20% bottom, #000000, #ffffff)", CssGradientKind.Ellipse, .2, 1)]
    [TestCase("radial-gradient(ellipse at center center, #000000, #ffffff)", CssGradientKind.Ellipse, .5, .5)]
    public void Radial_gradient_shapes_and_centres_survive_compile_and_codec(
        string value, CssGradientKind expectedKind, double expectedX, double expectedY)
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ background-image: {value}; }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle style = Resolve(compiled);
        CssGradient gradient = style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundImage)!;

        Assert.That(gradient.Kind, Is.EqualTo(expectedKind));
        Assert.That(gradient.CentreX, Is.EqualTo(expectedX));
        Assert.That(gradient.CentreY, Is.EqualTo(expectedY));
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void Translucent_colour_values_survive_html_compile_codec_and_loaded_cascade()
    {
        const string source = """
            <style>
            #panel { --ink: rgba(18, 52, 86, 0.4); color: var(--ink); }
            #target {
              border-top: 2px solid rgba(1, 2, 3, 0.25);
              border-bottom: 2px solid currentColor;
              outline: 2px solid rgba(4, 5, 6, 0.5);
              background-image: linear-gradient(to bottom, rgba(7, 8, 9, 0.2) 0%, rgba(10, 11, 12, 0.8) 100%);
            }
            #literal { color: rgba(90, 120, 150, 0.5); }
            </style>
            <div id="panel">
              <div id="target"></div>
              <div id="literal"></div>
            </div>
            """;
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(source, "translucent-colours.html"));
        CompiledStyleValue compiledOutline = compiled.Rules
            .SelectMany(rule => rule.Declarations)
            .Single(declaration => declaration.Key == "outline");
        Assert.That(compiledOutline.Value,
            Is.EqualTo(CompiledValue.From("2px solid #04050680")));
        CompiledStyleValue literalColour = compiled.Rules
            .Single(rule => rule.DiagnosticSelectorText == "#literal")
            .Declarations.Single(declaration => declaration.Key == "color");
        Assert.That(literalColour.Value,
            Is.EqualTo(CompiledValue.From(new RgbaColor(90, 120, 150, 128))));
        using ResolvedStyle style = Resolve(compiled);
        UiElement panel = style.Prepared.Instance.Find<UiElement>("panel")!;
        UiElement literal = style.Prepared.Instance.Find<UiElement>("literal")!;

        Assert.That(style.Resolver.GetEffective(panel, StyleProperties.Color),
            Is.EqualTo(new RgbaColor(18, 52, 86, 102)));
        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.Color),
            Is.EqualTo(new RgbaColor(18, 52, 86, 102)));
        Assert.That(style.Resolver.GetEffective(literal, StyleProperties.Color),
            Is.EqualTo(new RgbaColor(90, 120, 150, 128)));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.BorderTopColor),
            Is.EqualTo(new RgbaColor?(new RgbaColor(1, 2, 3, 64))));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.BorderBottomColor),
            Is.Null, "currentColor remains deferred for drawing-time resolution.");
        Assert.That(style.Root.StyleDiagnostics, Is.Empty,
            "the translucent outline survives load and cascade without an authoring diagnostic.");
        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundImage)?.Stops,
            Is.EqualTo(new[]
            {
                new CssGradientStop(0, new RgbaColor(7, 8, 9, 51)),
                new CssGradientStop(1, new RgbaColor(10, 11, 12, 204))
            }));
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
                new CssGradientStop(0, new RgbaColor(0x11, 0x22, 0x33, 255)),
                new CssGradientStop(1, new RgbaColor(0x44, 0x55, 0x66, 255))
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
                new CssGradientStop(0, new RgbaColor(0xab, 0xcd, 0xef, 255)),
                new CssGradientStop(1, new RgbaColor(0xfe, 0xdc, 0xba, 255))
            }), "The image supplied through var() must be the effective image when no stronger image competes.");
    }

    [Test]
    public void Radial_gradient_substituted_through_background_variable_keeps_geometry_and_stops()
    {
        const string source = "<style>#target { --paint: radial-gradient(circle at 18% 24%, rgba(255, 255, 255, 0.8), #1559a6); background: var(--paint); }</style><div><div id=\"target\"></div></div>";
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(source));
        using ResolvedStyle style = Resolve(compiled);
        CssGradient? gradient = style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundImage);

        Assert.That(gradient?.Kind, Is.EqualTo(CssGradientKind.Circle));
        Assert.That(gradient?.CentreX, Is.EqualTo(.18));
        Assert.That(gradient?.CentreY, Is.EqualTo(.24));
        Assert.That(gradient?.Stops.Select(stop => stop.Offset), Is.EqualTo(new[] { 0d, 1d }));
        Assert.That(gradient?.Stops[0].Colour.A, Is.EqualTo(204));
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void Progress_shadows_compile_as_inset_lists_and_none_survives_the_codec()
    {
        const string fill = "inset 0 1px 3px rgba(0, 0, 0, 0.4), inset 0 0 0 1px #ffffff";
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>.fallback {{ -gubb-progress-fill-shadow: inset 0 0 1px #111111; -gubb-progress-overlay-shadow: inset 0 0 2px #222222; }} #target {{ -gubb-progress-fill-shadow: {fill}; -gubb-progress-overlay-shadow: none; }}</style><div id=\"target\" class=\"fallback\"></div>"));
        CompiledStyleValue fillValue = compiled.Rules.SelectMany(rule => rule.Declarations).Last(declaration =>
            declaration.Key == "-gubb-progress-fill-shadow");
        CompiledStyleValue overlayValue = compiled.Rules.SelectMany(rule => rule.Declarations).Last(declaration =>
            declaration.Key == "-gubb-progress-overlay-shadow");
        Assert.That(fillValue.Value.Value, Is.EqualTo(BoxShadowList.Parse(fill)?.ToString()));
        Assert.That(overlayValue.Value.Value, Is.EqualTo("none"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
    }

    [TestCase("-gubb-progress-fill-shadow", "0 1px 3px #000000")]
    [TestCase("-gubb-progress-overlay-shadow", "inset 0 1px 3px #000000, 0 0 2px #ffffff")]
    public void Progress_shadow_css_rejects_outer_and_mixed_lists(string property, string value)
    {
        string source = $"<style>#target {{ {property}: {value}; }}</style><div id=\"target\"></div>";
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source));
    }

    [TestCase("-gubb-progress-fill-shadow", "0 1px 3px #000000")]
    [TestCase("-gubb-progress-overlay-shadow", "inset 0 1px 3px #000000, 0 0 2px #ffffff")]
    public void Compiled_progress_shadow_rejects_outer_and_mixed_values(string property, string value)
    {
        CompiledUiDescription source = HtmlUiCompiler.Compile(
            "<style>#target { color: #000000; }</style><div id=\"target\"></div>");
        CompiledStyleRule rule = source.Rules.Single();
        var malformedRule = new CompiledStyleRule(rule.Selector,
            [new CompiledStyleValue(property, StyleKeyword.Value, CompiledValue.From(value))]);
        var malformed = new CompiledUiDescription(source.Nodes, [malformedRule], source.RootNodeIndex);
        Assert.Throws<InvalidDataException>(() => RoundTrip(malformed));
    }

    [Test]
    public void Invalid_variable_gradient_shorthand_does_not_restore_or_partially_apply_prior_winners()
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            $"<style>#target {{ background-color: #123456; background-image: {Gradient}; --bad: conic-gradient(#ff0000, #0000ff); background: var(--bad); }}</style><div><div id=\"target\"></div></div>"));
        using ResolvedStyle style = Resolve(compiled);

        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundColor), Is.Null);
        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.BackgroundImage), Is.Null);
        Assert.That(style.Root.StyleDiagnostics, Has.Some.Matches<StyleResolutionDiagnostic>(item => item is { PropertyName: "background" }));

        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            "<style>#target { background: conic-gradient(#ff0000, #0000ff); }</style><div id=\"target\"></div>"));
    }

    [TestCase("linear-gradient(to top bottom, #000000, #ffffff)")]
    [TestCase("linear-gradient(45, #000000, #ffffff)")]
    [TestCase("radial-gradient(circle 10px, #000000, #ffffff)")]
    [TestCase("radial-gradient(ellipse at top 20%, #000000, #ffffff)")]
    [TestCase("radial-gradient(ellipse at 20% left, #000000, #ffffff)")]
    public void Unsupported_gradient_syntax_is_rejected(string value)
    {
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(
            $"<style>#target {{ background-image: {value}; }}</style><div><div id=\"target\"></div></div>"));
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

        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.Color), Is.EqualTo(new RgbaColor((byte)red, (byte)green, (byte)blue, 255)));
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

        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.Color), Is.EqualTo(new RgbaColor(0x13, 0x57, 0x9b, 255)));
        Assert.That(style.Resolver.GetEffective(blocked, StyleProperties.Color), Is.Not.EqualTo(new RgbaColor(0x13, 0x57, 0x9b, 255)));
        Assert.That(style.Resolver.GetEffective(disabled, StyleProperties.Color), Is.Not.EqualTo(new RgbaColor(0x13, 0x57, 0x9b, 255)));
        Assert.That(style.Root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void Read_state_and_placeholder_selectors_follow_loaded_textbox_state()
    {
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(
            "<style>input { background-color: #010203; } input:read-write { color: #123456; } input:read-only { color: #654321; } input:placeholder-shown { background-color: #abcdef; }</style><div><input id=\"target\" type=\"text\" placeholder=\"Enter a value\" /></div>"));
        using ResolvedStyle style = Resolve(compiled);
        var box = (TextBox)style.Target;

        Assert.That(style.Resolver.GetEffective(box, StyleProperties.Color), Is.EqualTo(new RgbaColor(0x12, 0x34, 0x56, 255)));
        Assert.That(style.Resolver.GetEffective(box, StyleProperties.BackgroundColor), Is.EqualTo(new RgbaColor(0xab, 0xcd, 0xef, 255)));

        box.Text = "typed";
        style.Resolver.Update(style.Root);
        Assert.That(style.Resolver.GetEffective(box, StyleProperties.Color), Is.EqualTo(new RgbaColor(0x12, 0x34, 0x56, 255)));
        Assert.That(style.Resolver.GetEffective(box, StyleProperties.BackgroundColor), Is.EqualTo(new RgbaColor(0x01, 0x02, 0x03, 255)));

        box.IsReadOnly = true;
        style.Resolver.Update(style.Root);
        Assert.That(style.Resolver.GetEffective(box, StyleProperties.Color), Is.EqualTo(new RgbaColor(0x65, 0x43, 0x21, 255)));

        box.Text = string.Empty;
        style.Resolver.Update(style.Root);
        Assert.That(style.Resolver.GetEffective(box, StyleProperties.Color), Is.EqualTo(new RgbaColor(0x65, 0x43, 0x21, 255)));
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

        Assert.That(style.Resolver.GetEffective(style.Target, StyleProperties.Color), Is.EqualTo(new RgbaColor(0x24, 0x68, 0xac, 255)));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(71)));
        Assert.That(style.Resolver.GetEffective(first, LayoutProperties.Width), Is.EqualTo(LayoutLength.Auto));
        Assert.That(style.Resolver.GetEffective(other, LayoutProperties.Width), Is.EqualTo(LayoutLength.Auto));
        Assert.That(style.Resolver.GetEffective(third, LayoutProperties.Width), Is.EqualTo(LayoutLength.Auto));
        Assert.That(style.Resolver.GetEffective(first, LayoutProperties.Height), Is.EqualTo(LayoutLength.Pixels(13)));
        Assert.That(style.Resolver.GetEffective(style.Target, LayoutProperties.Height), Is.EqualTo(LayoutLength.Pixels(13)));
        Assert.That(style.Resolver.GetEffective(third, LayoutProperties.Height), Is.EqualTo(LayoutLength.Pixels(13)));
        Assert.That(style.Resolver.GetEffective(other, LayoutProperties.Height), Is.EqualTo(LayoutLength.Auto));
        Assert.That(style.Resolver.GetEffective(first, StyleProperties.Color), Is.Not.EqualTo(new RgbaColor(0x24, 0x68, 0xac, 255)));
        Assert.That(style.Resolver.GetEffective(other, StyleProperties.Color), Is.Not.EqualTo(new RgbaColor(0x24, 0x68, 0xac, 255)));
        Assert.That(style.Resolver.GetEffective(third, StyleProperties.Color), Is.Not.EqualTo(new RgbaColor(0x24, 0x68, 0xac, 255)));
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
        Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(new RgbaColor(0, 0xaa, 0, 255)),
            "The combined selector wins only when both :indeterminate and :checked match.");

        target.CheckState = CheckBoxCheckState.Checked;
        resolver.Update(root);
        Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(new RgbaColor(0, 0, 0xbb, 255)),
            "A checked checkbox no longer matches :indeterminate.");

        target.CheckState = CheckBoxCheckState.Unchecked;
        resolver.Update(root);
        Assert.That(resolver.GetEffective(target, StyleProperties.Color), Is.EqualTo(new RgbaColor(0x43, 0x53, 0x6b, 255)),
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
