using Gubb.Compilation;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class BorderRadiusCssConformanceTests
{
    [Test]
    public void One_value_border_radius_retains_the_scalar_compiled_form()
    {
        CompiledStyleValue declaration = Compile("border-radius: 3px;").Rules.Single().Declarations.Single();

        Assert.That(declaration.Key, Is.EqualTo("border-radius"));
        Assert.That(declaration.Value.Value, Is.EqualTo(3d));
    }

    [Test]
    public void Inline_one_value_border_radius_keeps_the_framework_scalar_key()
    {
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(
            "<div id=\"target\" style=\"border-radius: 3px\"></div>", "inline-corner-radius.html");
        CompiledStyleValue declaration = compiled.Nodes.Single(node => node.Id == "target").InlineStyle.Single();

        Assert.That(declaration.Key, Is.EqualTo("border-radius"));
        Assert.That(declaration.Value.Value, Is.EqualTo(3d));
    }

    [TestCase("1px 2px", 1d, 2d, 1d, 2d)]
    [TestCase("1px 2px 3px", 1d, 2d, 3d, 2d)]
    [TestCase("1px 2px 3px 4px", 1d, 2d, 3d, 4d)]
    public void Multiple_values_expand_to_top_left_clockwise_corner_longhands(string value,
        double topLeft, double topRight, double bottomRight, double bottomLeft)
    {
        CompiledUiDescription compiled = Compile($"border-radius: {value};");
        CompiledStyleValue[] declarations = compiled.Rules.Single().Declarations.ToArray();

        Assert.That(declarations.Select(declaration => declaration.Key), Is.EqualTo(new[]
        {
            "border-top-left-radius", "border-top-right-radius", "border-bottom-right-radius", "border-bottom-left-radius"
        }));
        Assert.That(declarations.Select(declaration => declaration.Value.Value),
            Is.EqualTo(new object[] { topLeft, topRight, bottomRight, bottomLeft }));

        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(encoded);

        Assert.That(decoded.Rules.Single().Declarations.Select(declaration => declaration.Key),
            Is.EqualTo(declarations.Select(declaration => declaration.Key)));
    }

    [Test]
    public void Variable_border_radius_is_deferred_and_resolves_after_compiled_roundtrip()
    {
        CompiledUiDescription compiled = Compile("--corners: 1px 2px; border-radius: var(--corners);");
        CompiledStyleValue deferred = compiled.Rules.Single().Declarations.Single(declaration => declaration.Key == "border-radius");
        Assert.That(deferred.DeclarationKind, Is.EqualTo(CompiledStyleDeclarationKind.DeferredShorthand));

        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        using PreparedUi prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(encoded));
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        UiElement target = prepared.Instance.Find<UiElement>("target")!;
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out EffectiveStyle<double> topLeft), Is.True);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.BorderTopRightRadius, out EffectiveStyle<double> topRight), Is.True);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.BorderBottomRightRadius, out EffectiveStyle<double> bottomRight), Is.True);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.BorderBottomLeftRadius, out EffectiveStyle<double> bottomLeft), Is.True);
        Assert.That(new[] { topLeft.Value, topRight.Value, bottomRight.Value, bottomLeft.Value }, Is.EqualTo(new[] { 1d, 2d, 1d, 2d }));
    }

    [Test]
    public void Variable_on_one_corner_is_deferred_and_resolves_after_compiled_roundtrip()
    {
        CompiledUiDescription compiled = Compile("--one: 7px; border-top-left-radius: var(--one);");
        CompiledStyleValue deferred = compiled.Rules.Single().Declarations.Single(declaration => declaration.Key == "border-top-left-radius");
        Assert.That(deferred.DeclarationKind, Is.EqualTo(CompiledStyleDeclarationKind.DeferredLonghand));

        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        using PreparedUi prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(encoded));
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        UiElement target = prepared.Instance.Find<UiElement>("target")!;
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out EffectiveStyle<double> topLeft), Is.True);
        Assert.That(topLeft.Value, Is.EqualTo(7d));
    }

    [Test]
    public void Important_corner_longhand_wins_over_an_important_radius_shorthand()
    {
        using PreparedUi prepared = CompiledUiLoader.Prepare(Compile(
            "border-radius: 1px 2px !important; border-top-left-radius: 3px !important; border-radius: 4px;"));
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        UiElement target = prepared.Instance.Find<UiElement>("target")!;
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.BorderTopLeftRadius, out EffectiveStyle<double> topLeft), Is.True);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.BorderTopRightRadius, out EffectiveStyle<double> topRight), Is.True);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.BorderBottomRightRadius, out EffectiveStyle<double> bottomRight), Is.True);
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.BorderBottomLeftRadius, out EffectiveStyle<double> bottomLeft), Is.True);
        Assert.That(new[] { topLeft.Value, topRight.Value, bottomRight.Value, bottomLeft.Value }, Is.EqualTo(new[] { 3d, 2d, 1d, 2d }));
    }

    [Test]
    public void Css_wide_keywords_expand_to_each_corner()
    {
        CompiledStyleValue[] declarations = Compile("border-radius: inherit;").Rules.Single().Declarations.ToArray();

        Assert.That(declarations.Select(declaration => declaration.Key), Is.EqualTo(new[]
        {
            "border-top-left-radius", "border-top-right-radius", "border-bottom-right-radius", "border-bottom-left-radius"
        }));
        Assert.That(declarations.All(declaration => declaration.Keyword == StyleKeyword.Inherit), Is.True);
    }

    [TestCase("2%")]
    [TestCase("-1px")]
    [TestCase("1px 2px 3px 4px 5px")]
    [TestCase("1px / 2px")]
    public void Unsupported_corner_radius_lengths_and_syntax_are_rejected(string value)
    {
        Assert.That(() => Compile($"border-radius: {value};"), Throws.TypeOf<HtmlCompilationException>());
    }

    private static CompiledUiDescription Compile(string declaration) =>
        HtmlUiCompiler.Compile($"<style>#target {{ {declaration} }}</style><div id=\"target\"></div>", "corner-radius.html");
}
