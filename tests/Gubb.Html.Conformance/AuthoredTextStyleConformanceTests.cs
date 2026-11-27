using Gubb.Compilation;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class AuthoredTextStyleConformanceTests
{
    [TestCase("border-radius", "border-radius 0.25s linear")]
    [TestCase("background-color", "background-color 0.25s linear")]
    public void Authored_supported_transition_survives_compile_codec_and_load(string property, string expected)
    {
        string source = $"<style>#target {{ transition: {expected}; }}</style><div id=\"target\"></div>";
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(source, "transition.html"));
        CompiledStyleValue authored = compiled.Rules.Single().Declarations.Single(declaration => declaration.Key == "transition");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.Add(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        UiElement target = prepared.Instance.Find<UiElement>("target")!;
        Assert.That(authored.Value.Value, Is.EqualTo(expected));
        BorderRadiusTransition loaded = resolver.GetEffective(target, StyleProperties.Transition);
        if (property == "border-radius")
        {
            Assert.That(loaded.Kind, Is.EqualTo(BorderRadiusTransitionKind.Linear));
            Assert.That(loaded.DurationSeconds, Is.EqualTo(0.25));
        }
        else
        {
            // Background-colour transition metadata is kept internally; the public
            // transition style value deliberately resolves to none.
            Assert.That(loaded.Kind, Is.EqualTo(BorderRadiusTransitionKind.None));
        }
        Assert.That(root.StyleDiagnostics, Is.Empty);
    }

    [Test]
    public void Authored_font_weight_survives_compile_codec_load_and_inheritance()
    {
        const string source = "<style>#parent { font-weight: bold; } #normal { font-weight: normal; }</style><div id=\"parent\"><div id=\"inherited\"></div><div id=\"normal\"></div></div>";
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(source, "weight.html"));
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.Add(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);

        new StyleResolver().Update(root);

        AssertWeight(prepared.Instance.Find<UiElement>("parent")!, FontWeight.Bold, StyleOrigin.Author);
        AssertWeight(prepared.Instance.Find<UiElement>("inherited")!, FontWeight.Bold, StyleOrigin.Inherited);
        AssertWeight(prepared.Instance.Find<UiElement>("normal")!, FontWeight.Normal, StyleOrigin.Author);
    }

    [Test]
    public void Unsupported_authored_font_weight_reports_its_source_location()
    {
        const string declaration = "font-weight: 600";
        string source = $"<style>#target {{ {declaration}; }}</style><div id=\"target\"></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "weight.html"))!;

        Assert.That(error.File, Is.EqualTo("weight.html"));
        Assert.That(error.Message, Does.Contain("Unsupported or invalid CSS value '600' for 'font-weight'."));
        Assert.That(error.Message, Does.Contain($"weight.html(1,{source.IndexOf(declaration, StringComparison.Ordinal) + 1})"));
    }

    private static void AssertWeight(UiElement element, FontWeight expected, StyleOrigin origin)
    {
        Assert.That(element.TryGetEffective(StyleProperties.FontWeight, out var effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(expected));
        Assert.That(effective.Source.Origin, Is.EqualTo(origin));
    }

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
