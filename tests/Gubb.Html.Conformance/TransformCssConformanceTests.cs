using Gubb.Compilation;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class TransformCssConformanceTests
{
    [Test]
    public void Transform_round_trips_through_compiled_form_and_resolves_mixed_units_in_css_order()
    {
        CompiledUiDescription compiled = Compile("transform: translate(25%, -4px) scale(-2, 0);");
        CompiledStyleValue authored = compiled.Rules.Single().Declarations.Single();
        Assert.That(authored.Key, Is.EqualTo("transform"));
        Assert.That(authored.Value.Value, Is.EqualTo("translate(25%, -4px) scale(-2, 0)"));

        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        using PreparedUi prepared = CompiledUiLoader.Prepare(CompiledUiCodec.Read(encoded));
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        UiElement target = prepared.Instance.Find<UiElement>("target")!;
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Transform, out EffectiveStyle<TransformList> style), Is.True);
        Assert.That(style.Value.Count, Is.EqualTo(2));
        Assert.That(style.Value[0].Kind, Is.EqualTo(TransformOperationKind.Translate));
        Assert.That(style.Value[0].X, Is.EqualTo(25));
        Assert.That(style.Value[0].XUnit, Is.EqualTo(TransformLengthUnit.Percentage));
        Assert.That(style.Value[0].Y, Is.EqualTo(-4));
        Assert.That(style.Value[0].YUnit, Is.EqualTo(TransformLengthUnit.Pixels));
        Assert.That(style.Value[1].Kind, Is.EqualTo(TransformOperationKind.Scale));
        Assert.That(style.Value[1].X, Is.EqualTo(-2));
        Assert.That(style.Value[1].Y, Is.Zero);
    }

    [Test]
    public void Transform_can_be_selected_as_a_css_transition_property()
    {
        CompiledUiDescription compiled = Compile("transition: transform 250ms linear;");
        CompiledStyleValue declaration = compiled.Rules.Single().Declarations.Single();

        Assert.That(declaration.Key, Is.EqualTo("transition"));
        Assert.That(declaration.Value.Value, Is.EqualTo("transform 0.25s linear"));
    }

    [Test]
    public void Transform_does_not_inherit_and_unset_uses_the_initial_none_value()
    {
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(
            "<style>#parent { transform: scale(2); } #target { transform: unset; }</style><div id=\"parent\"><div id=\"target\"></div></div>",
            "transform-cascade.html");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        UiElement parent = prepared.Instance.Find<UiElement>("parent")!;
        UiElement target = prepared.Instance.Find<UiElement>("target")!;
        Assert.That(parent.TryGetEffectiveStyle(StyleProperties.Transform, out EffectiveStyle<TransformList> parentStyle), Is.True);
        Assert.That(parentStyle.Value[0].Kind, Is.EqualTo(TransformOperationKind.Scale));
        Assert.That(parentStyle.Value[0].X, Is.EqualTo(2d));
        Assert.That(target.TryGetEffectiveStyle(StyleProperties.Transform, out EffectiveStyle<TransformList> targetStyle), Is.True);
        Assert.That(targetStyle.Value.IsNone, Is.True);
    }

    [Test]
    public void Compiled_transform_syntax_errors_are_reported_as_invalid_compiled_data()
    {
        CompiledUiDescription valid = Compile("transform: scale(2);");
        CompiledStyleRule rule = valid.Rules.Single();
        CompiledStyleValue declaration = rule.Declarations.Single() with
        {
            Value = CompiledValue.From("rotate(10deg)")
        };
        var invalid = new CompiledUiDescription(valid.Nodes,
            [new CompiledStyleRule(rule.Selector, [declaration])], valid.RootNodeIndex);

        Assert.That(() => CompiledUiLoader.LoadStyleSheet(invalid), Throws.TypeOf<InvalidDataException>());
    }

    [TestCase("rotate(10deg)")]
    [TestCase("translate(2em, 0)")]
    [TestCase("scale(2px)")]
    [TestCase("translate(10px,, 2px)")]
    public void Unsupported_transform_functions_and_syntax_are_rejected(string value)
    {
        Assert.That(() => Compile($"transform: {value};"), Throws.TypeOf<HtmlCompilationException>());
    }

    private static CompiledUiDescription Compile(string declaration) =>
        HtmlUiCompiler.Compile($"<style>#target {{ {declaration} }}</style><div id=\"target\"></div>", "transform.html");
}
