using Gubb.Compilation;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class FilterCssConformanceTests
{
    [Test]
    public void Filter_values_round_trip_resolve_and_support_css_wide_resets_and_local_styles()
    {
        const string source = """
            <style>
              #parent { filter: blur(4.25px); backdrop-filter: blur(1.5px); }
              #child { filter: blur(0); backdrop-filter: none; }
              #inherited { filter: inherit; backdrop-filter: inherit; }
              #reset { filter: blur(3px); backdrop-filter: blur(6px); filter: unset; backdrop-filter: initial; }
            </style>
            <div id="parent"><div id="child"></div><div id="inherited"></div><div id="reset"></div></div>
            """;

        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "filter.html");
        CompiledStyleValue[] authored = compiled.Rules.SelectMany(rule => rule.Declarations).ToArray();
        Assert.That(authored.Where(value => value.Key == "filter").Select(value => value.Value.Value),
            Does.Contain("blur(4.25px)").And.Contain("blur(0px)"));
        Assert.That(authored.Where(value => value.Key == "backdrop-filter").Select(value => value.Value.Value),
            Does.Contain("blur(1.5px)").And.Contain("none"));

        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        using PreparedUi prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(encoded));
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();
        resolver.Update(root);

        UiElement parent = prepared.Instance.Find<UiElement>("parent")!;
        UiElement child = prepared.Instance.Find<UiElement>("child")!;
        UiElement inherited = prepared.Instance.Find<UiElement>("inherited")!;
        UiElement reset = prepared.Instance.Find<UiElement>("reset")!;
        AssertBlur(parent, StyleProperties.FilterBlur, 4.25);
        AssertBlur(parent, StyleProperties.BackdropFilterBlur, 1.5);
        AssertBlur(child, StyleProperties.FilterBlur, 0);
        AssertBlur(child, StyleProperties.BackdropFilterBlur, null);
        AssertBlur(inherited, StyleProperties.FilterBlur, 4.25);
        AssertBlur(inherited, StyleProperties.BackdropFilterBlur, 1.5);
        AssertBlur(reset, StyleProperties.FilterBlur, null);
        AssertBlur(reset, StyleProperties.BackdropFilterBlur, null);

        child.LocalStyle.Set(StyleProperties.FilterBlur, 2.75);
        child.LocalStyle.Set(StyleProperties.BackdropFilterBlur, 0);
        resolver.Update(root);
        AssertBlur(child, StyleProperties.FilterBlur, 2.75);
        AssertBlur(child, StyleProperties.BackdropFilterBlur, 0);

        Assert.That(StyleProperties.FilterBlur.Inherited, Is.False);
        Assert.That(StyleProperties.BackdropFilterBlur.Inherited, Is.False);
        Assert.That(StyleProperties.FilterBlur.Effect, Is.EqualTo(StyleEffect.Layout));
        Assert.That(StyleProperties.BackdropFilterBlur.Effect, Is.EqualTo(StyleEffect.Layout));
    }

    [TestCase("filter: blur(-1px);")]
    [TestCase("filter: blur(1%);")]
    [TestCase("filter: blur(1em);")]
    [TestCase("filter: blur(1px) blur(2px);")]
    [TestCase("backdrop-filter: drop-shadow(1px 1px 1px #000);")]
    public void Unsupported_filter_values_are_rejected_by_html_compilation(string declaration) =>
        Assert.That(() => Compile(declaration), Throws.TypeOf<HtmlCompilationException>());

    [Test]
    public void Compiled_filter_syntax_errors_are_rejected_when_loading_a_style_sheet()
    {
        CompiledUiDescription valid = Compile("filter: blur(2px);");
        CompiledStyleRule rule = valid.Rules.Single();
        CompiledStyleValue declaration = rule.Declarations.Single() with
        {
            Value = CompiledValue.From("blur(1%)")
        };
        var invalid = new CompiledUiDescription(valid.Nodes,
            [new CompiledStyleRule(rule.Selector, [declaration])], valid.RootNodeIndex);

        Assert.That(() => CompiledUiLoader.LoadStyleSheet(invalid), Throws.TypeOf<InvalidDataException>());
    }

    private static void AssertBlur(UiElement element, StyleProperty<double?> property, double? expected)
    {
        Assert.That(element.TryGetEffectiveStyle(property, out EffectiveStyle<double?> style), Is.True, property.Name);
        Assert.That(style.Value, Is.EqualTo(expected), property.Name);
    }

    private static CompiledUiDescription Compile(string declaration) =>
        HtmlUiCompiler.Compile($"<style>#target {{ {declaration} }}</style><div id=\"target\"></div>", "filter.html");
}
