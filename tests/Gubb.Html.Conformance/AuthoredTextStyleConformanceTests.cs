using Gubb.Compilation;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class AuthoredTextStyleConformanceTests
{
    [TestCase("border-radius 0.25s linear")]
    [TestCase("background-color 0.25s linear")]
    [TestCase("border-color 0.25s linear")]
    [TestCase("box-shadow 0.25s linear")]
    [TestCase("opacity 0.25s linear")]
    [TestCase("border-radius 0.25s linear, background-color 0.08s ease-out, border-radius 1s ease")]
    public void Authored_supported_transition_survives_compile_codec_and_load(string expected)
    {
        string source = $"<style>#target {{ transition: {expected}; }}</style><div id=\"target\"></div>";
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(source, "transition.html"));
        CompiledStyleValue authored = compiled.Rules.Single().Declarations.Single(declaration => declaration.Key == "transition");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        UiElement target = prepared.Instance.Find<UiElement>("target")!;
        Assert.That(authored.Value.Value, Is.EqualTo(expected));
        TransitionList loaded = resolver.GetEffective(target, StyleProperties.Transition);
        Assert.That(loaded.Count, Is.EqualTo(expected.Contains(',') ? 3 : 1));
        string lastPropertyName = expected.Split(',')[^1].Trim().Split(' ')[0];
        TransitionProperty expectedLastProperty = lastPropertyName switch
        {
            "border-radius" => TransitionProperty.BorderRadius,
            "background-color" => TransitionProperty.BackgroundColor,
            "border-color" => TransitionProperty.BorderColor,
            "box-shadow" => TransitionProperty.BoxShadow,
            "opacity" => TransitionProperty.Opacity,
            _ => throw new InvalidOperationException("Unexpected transition property in the test case.")
        };
        Assert.That(loaded[^1].Property, Is.EqualTo(expectedLastProperty));
        Assert.That(loaded[^1].DurationSeconds, Is.EqualTo(expected.Contains(',') ? 1 : 0.25));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void Authored_opacity_clamps_and_roundtrips_with_css_wide_values()
    {
        const string source = """
            <style>
              #parent { opacity: 40%; }
              #number { opacity: 0.4; }
              #below { opacity: -1; }
              #above { opacity: 150%; }
              #inherited { opacity: inherit; }
              #unset { opacity: unset; }
              #initial { opacity: initial; }
            </style>
            <div id="parent">
              <div id="inherited"></div>
              <div id="unset"></div>
              <div id="initial"></div>
              <div id="number"></div>
              <div id="below"></div>
              <div id="above"></div>
            </div>
            """;
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(source, "opacity.html"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);

        new StyleResolver().Update(root);

        AssertOpacity(prepared.Instance.Find<UiElement>("parent")!, 0.4);
        AssertOpacity(prepared.Instance.Find<UiElement>("number")!, 0.4);
        AssertOpacity(prepared.Instance.Find<UiElement>("below")!, 0);
        AssertOpacity(prepared.Instance.Find<UiElement>("above")!, 1);
        AssertOpacity(prepared.Instance.Find<UiElement>("inherited")!, 0.4);
        AssertOpacity(prepared.Instance.Find<UiElement>("unset")!, 1);
        AssertOpacity(prepared.Instance.Find<UiElement>("initial")!, 1);
        Assert.That(StyleProperties.Opacity.InitialValue, Is.EqualTo(1));
        Assert.That(StyleProperties.Opacity.Inherited, Is.False);
        Assert.That(StyleProperties.Opacity.Effect, Is.EqualTo(StyleEffect.Paint));
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void Authored_font_weight_survives_compile_codec_load_and_inheritance()
    {
        const string source = """
            <style>
              #parent { --fractional-weight: 625.25; font-weight: bold; }
              #normal { font-weight: 400; }
              #medium { font-weight: 500; }
              #semibold { font-weight: 600; }
              #fraction { font-weight: 625.25; }
              #deferred { font-weight: var(--fractional-weight); }
              #minimum { font-weight: 1; }
              #maximum { font-weight: 1000; }
            </style>
            <div id="parent">
              <div id="inherited"></div>
              <div id="normal"></div>
              <div id="medium"></div>
              <div id="semibold"></div>
              <div id="fraction"></div>
              <div id="deferred"></div>
              <div id="minimum"></div>
              <div id="maximum"></div>
            </div>
            """;
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(source, "weight.html"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);

        new StyleResolver().Update(root);

        AssertWeight(prepared.Instance.Find<UiElement>("parent")!, FontWeight.Bold, StyleOrigin.Author);
        AssertWeight(prepared.Instance.Find<UiElement>("inherited")!, FontWeight.Bold, StyleOrigin.Inherited);
        AssertWeight(prepared.Instance.Find<UiElement>("normal")!, FontWeight.Normal, StyleOrigin.Author);
        AssertWeight(prepared.Instance.Find<UiElement>("medium")!, FontWeight.Medium, StyleOrigin.Author);
        AssertWeight(prepared.Instance.Find<UiElement>("semibold")!, FontWeight.SemiBold, StyleOrigin.Author);
        AssertWeight(prepared.Instance.Find<UiElement>("fraction")!, new FontWeight(625.25), StyleOrigin.Author);
        AssertWeight(prepared.Instance.Find<UiElement>("deferred")!, new FontWeight(625.25), StyleOrigin.Author);
        AssertWeight(prepared.Instance.Find<UiElement>("minimum")!, new FontWeight(1), StyleOrigin.Author);
        AssertWeight(prepared.Instance.Find<UiElement>("maximum")!, new FontWeight(1000), StyleOrigin.Author);
    }

    [TestCase("font-weight: 0")]
    [TestCase("font-weight: -1")]
    [TestCase("font-weight: 1000.1")]
    [TestCase("font-weight: 650px")]
    [TestCase("font-weight: semibold")]
    public void Invalid_authored_font_weight_reports_its_source_location(string declaration)
    {
        string source = $"<style>#target {{ {declaration}; }}</style><div id=\"target\"></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "weight.html"))!;

        Assert.That(error.File, Is.EqualTo("weight.html"));
        Assert.That(error.Message, Does.Contain($"Unsupported or invalid CSS value '{declaration[(declaration.IndexOf(':') + 1)..].Trim()}' for 'font-weight'."));
        Assert.That(error.Message, Does.Contain($"weight.html(1,{source.IndexOf(declaration, StringComparison.Ordinal) + 1})"));
    }

    [Test]
    public void Authored_line_height_and_letter_spacing_survive_deferred_compile_codec_load_and_inheritance()
    {
        const string source = """
            <style>
              #parent { --leading: 2; --tracking: 0.5px; font-size: 20px; line-height: 1.5; letter-spacing: -0.25px; }
              #fixed { line-height: 12px; letter-spacing: 0; }
              #zero { line-height: 0; letter-spacing: -0px; }
              #zero-pixels { line-height: 0px; }
              #normal { line-height: normal; letter-spacing: normal; }
            </style>
            <div id="parent">
              <div id="inherited"></div>
              <div id="deferred" style="line-height: var(--leading); letter-spacing: var(--tracking)"></div>
              <div id="fixed"></div><div id="zero"></div><div id="zero-pixels"></div><div id="normal"></div>
            </div>
            """;
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(source, "text-metrics.html"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);

        new StyleResolver().Update(root);

        UiElement inherited = prepared.Instance.Find<UiElement>("inherited")!;
        Assert.That(inherited.TryGetEffectiveStyle(StyleProperties.LineHeight, out var inheritedHeight), Is.True);
        Assert.That(inheritedHeight.Value, Is.EqualTo(LineHeight.Multiplier(1.5)));
        Assert.That(inheritedHeight.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));
        Assert.That(inheritedHeight.Value.Resolve(20), Is.EqualTo(30));
        Assert.That(inherited.TryGetEffectiveStyle(StyleProperties.LetterSpacing, out var inheritedSpacing), Is.True);
        Assert.That(inheritedSpacing.Value, Is.EqualTo(-0.25));
        Assert.That(inheritedSpacing.Source.Origin, Is.EqualTo(StyleOrigin.Inherited));

        UiElement deferred = prepared.Instance.Find<UiElement>("deferred")!;
        Assert.That(deferred.TryGetEffectiveStyle(StyleProperties.LineHeight, out var deferredHeight), Is.True);
        Assert.That(deferredHeight.Value, Is.EqualTo(LineHeight.Multiplier(2)));
        Assert.That(deferredHeight.Value.Resolve(20), Is.EqualTo(40));
        Assert.That(deferred.TryGetEffectiveStyle(StyleProperties.LetterSpacing, out var deferredSpacing), Is.True);
        Assert.That(deferredSpacing.Value, Is.EqualTo(0.5));

        UiElement fixedValues = prepared.Instance.Find<UiElement>("fixed")!;
        Assert.That(fixedValues.TryGetEffectiveStyle(StyleProperties.LineHeight, out var fixedHeight), Is.True);
        Assert.That(fixedHeight.Value, Is.EqualTo(LineHeight.Pixels(12)));
        Assert.That(fixedHeight.Value.Resolve(20), Is.EqualTo(12));
        Assert.That(fixedValues.TryGetEffectiveStyle(StyleProperties.LetterSpacing, out var zeroSpacing), Is.True);
        Assert.That(zeroSpacing.Value, Is.EqualTo(0));

        UiElement zero = prepared.Instance.Find<UiElement>("zero")!;
        Assert.That(zero.TryGetEffectiveStyle(StyleProperties.LineHeight, out var zeroHeight), Is.True);
        Assert.That(zeroHeight.Value, Is.EqualTo(LineHeight.Multiplier(0)));
        Assert.That(zeroHeight.Value.Resolve(20), Is.EqualTo(0));
        Assert.That(zero.TryGetEffectiveStyle(StyleProperties.LetterSpacing, out var signedZeroSpacing), Is.True);
        Assert.That(signedZeroSpacing.Value, Is.EqualTo(0));

        UiElement zeroPixels = prepared.Instance.Find<UiElement>("zero-pixels")!;
        Assert.That(zeroPixels.TryGetEffectiveStyle(StyleProperties.LineHeight, out var zeroPixelHeight), Is.True);
        Assert.That(zeroPixelHeight.Value, Is.EqualTo(LineHeight.Pixels(0)));
        Assert.That(zeroPixelHeight.Value.Resolve(20), Is.EqualTo(0));

        UiElement normal = prepared.Instance.Find<UiElement>("normal")!;
        Assert.That(normal.TryGetEffectiveStyle(StyleProperties.LineHeight, out var normalHeight), Is.True);
        Assert.That(normalHeight.Value, Is.EqualTo(LineHeight.Normal));
        Assert.That(normalHeight.Value.Resolve(20), Is.Null);
        Assert.That(normal.TryGetEffectiveStyle(StyleProperties.LetterSpacing, out var normalSpacing), Is.True);
        Assert.That(normalSpacing.Value, Is.Null);
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [TestCase("line-height: -1")]
    [TestCase("line-height: 12em")]
    [TestCase("letter-spacing: 1")]
    [TestCase("letter-spacing: 1 em")]
    public void Unsupported_text_metrics_report_their_source_location(string declaration)
    {
        string source = $"<style>#target {{ {declaration}; }}</style><div id=\"target\"></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "text-metrics.html"))!;

        Assert.That(error.File, Is.EqualTo("text-metrics.html"));
        Assert.That(error.Message, Does.Contain($"text-metrics.html(1,{source.IndexOf(declaration, StringComparison.Ordinal) + 1})"));
    }

    private static void AssertWeight(UiElement element, FontWeight expected, StyleOrigin origin)
    {
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.FontWeight, out var effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(expected));
        Assert.That(effective.Source.Origin, Is.EqualTo(origin));
    }

    private static void AssertOpacity(UiElement element, double expected)
    {
        Assert.That(element.TryGetEffectiveStyle(StyleProperties.Opacity, out var effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(expected));
    }

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
