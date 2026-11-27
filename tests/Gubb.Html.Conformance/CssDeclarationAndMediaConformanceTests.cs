using Gubb.Compilation;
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
        root.Add(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Assert.That(resolver.GetEffective(prepared.Instance.Find<UiElement>("target")!, LayoutProperties.Width),
            Is.EqualTo(LayoutLength.Pixels(expected)));
    }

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
        root.Add(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        return new ResolvedStyle(prepared, root, resolver, prepared.Instance.Find<UiElement>("target")!);
    }

    private sealed class ResolvedStyle(PreparedUi prepared, UiRoot root, StyleResolver resolver, UiElement target) : IDisposable
    {
        public UiRoot Root { get; } = root;
        public StyleResolver Resolver { get; } = resolver;
        public UiElement Target { get; } = target;
        public void Dispose() { Root.Dispose(); prepared.Dispose(); }
    }

    [TestCase("width: -1px", "Expected a non-negative px number.")]
    [TestCase("width: nonsense", "Expected a non-negative px number.")]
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
        root.Add(prepared.Instance);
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
