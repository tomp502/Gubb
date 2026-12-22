using Gubb.Compilation;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
internal sealed class SpacingValueResolutionTests
{
    [Test]
    public void Em_rem_auto_and_negative_margin_resolve_after_compiled_form_round_trip()
    {
        const string source = """
            <style>
              :root { font-size: 20px; }
              #parent { font-size: 10px; margin: -2em 1rem; padding: 1em; gap: 2rem; }
              #variable { --space: 1.5em; padding-left: var(--space); }
              #automatic { margin-left: auto; margin-right: 0; }
            </style>
            <div id="parent"><div id="variable"></div><div id="automatic"></div></div>
            """;
        CompiledUiDescription authored = HtmlUiCompiler.Compile(source, "spacing-values.html");
        using var bytes = new MemoryStream();
        CompiledUiCodec.Write(bytes, authored);
        bytes.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(bytes);
        Assert.That(decoded.Rules.SelectMany(rule => rule.Declarations)
            .Any(declaration => declaration.DeclarationKind == CompiledStyleDeclarationKind.TypedSpacing), Is.True);

        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        UiElement parent = prepared.Instance.Find<UiElement>("parent")!;
        UiElement variable = prepared.Instance.Find<UiElement>("variable")!;
        UiElement automatic = prepared.Instance.Find<UiElement>("automatic")!;
        Assert.That(parent.TryGetEffectiveStyle(LayoutProperties.MarginTop, out EffectiveStyle<double> top), Is.True);
        Assert.That(top.Value, Is.EqualTo(-20));
        Assert.That(parent.TryGetEffectiveStyle(LayoutProperties.MarginRight, out EffectiveStyle<double> right), Is.True);
        Assert.That(right.Value, Is.EqualTo(20));
        Assert.That(parent.TryGetEffectiveStyle(LayoutProperties.PaddingTop, out EffectiveStyle<double> padding), Is.True);
        Assert.That(padding.Value, Is.EqualTo(10));
        Assert.That(parent.TryGetEffectiveStyle(LayoutProperties.Gap, out EffectiveStyle<double> gap), Is.True);
        Assert.That(gap.Value, Is.EqualTo(40));
        Assert.That(variable.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> variablePadding), Is.True);
        Assert.That(variablePadding.Value, Is.EqualTo(15));
        Assert.That(automatic.IsMarginAuto(LayoutProperties.MarginLeft), Is.True);
        Assert.That(automatic.IsMarginAuto(LayoutProperties.MarginRight), Is.False);
    }

    [Test]
    public void Font_changes_and_parent_auto_to_zero_are_reflected_by_the_next_style_pass()
    {
        const string source = """
            <div id="parent"><div id="child"></div></div>
            """;
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(source, "spacing-invalidation.html");
        using PreparedUi prepared = CompiledUiLoader.Prepare(compiled);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([MakeSheet(10, automatic: true)]);
        var resolver = new StyleResolver();
        resolver.Update(root);

        UiElement parent = prepared.Instance.Find<UiElement>("parent")!;
        UiElement child = prepared.Instance.Find<UiElement>("child")!;
        Assert.That(child.IsMarginAuto(LayoutProperties.MarginLeft), Is.True);
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> firstPadding), Is.True);
        Assert.That(firstPadding.Value, Is.EqualTo(10));

        root.SetStyleSheets([MakeSheet(20, automatic: true)]);
        resolver.Update(root);
        Assert.That(child.TryGetEffectiveStyle(LayoutProperties.PaddingLeft, out EffectiveStyle<double> resizedPadding), Is.True);
        Assert.That(resizedPadding.Value, Is.EqualTo(20));
        Assert.That(child.IsMarginAuto(LayoutProperties.MarginLeft), Is.True);

        root.SetStyleSheets([MakeSheet(20, automatic: false)]);
        resolver.Update(root);
        Assert.That(parent.IsMarginAuto(LayoutProperties.MarginLeft), Is.False);
        Assert.That(child.IsMarginAuto(LayoutProperties.MarginLeft), Is.False);

        static StyleSheet MakeSheet(double fontSize, bool automatic) => new([
            new StyleRule("#parent",
                new SpacingDeclaration(LayoutProperties.MarginLeft,
                    automatic ? LayoutLength.Auto : LayoutLength.Pixels(0)),
                new StyleDeclaration<double>(StyleProperties.FontSize, StyleValue<double>.From(fontSize))),
            new StyleRule("#child",
                new StyleDeclaration<double>(LayoutProperties.MarginLeft, StyleValue<double>.Inherit),
                new SpacingDeclaration(LayoutProperties.PaddingLeft, LayoutLength.Em(1)))
        ]);
    }

    [Test]
    public void Inline_and_local_spacing_keep_the_registered_property_and_validate_units()
    {
        var inline = new InlineStyle();
        inline.SetSpacing(LayoutProperties.MarginLeft, LayoutLengthKind.Em, -1.5);
        Assert.That(inline.Declarations.Single(), Is.TypeOf<SpacingDeclaration>());
        Assert.That(((SpacingDeclaration)inline.Declarations.Single()).Property, Is.SameAs(LayoutProperties.MarginLeft));

        var element = new UiElement();
        element.LocalStyle.SetSpacing(LayoutProperties.PaddingLeft, LayoutLength.Rem(1.25));
        Assert.That(element.LocalStyle.TryGetSpacing(LayoutProperties.PaddingLeft, out LayoutLength local), Is.True);
        Assert.That(local, Is.EqualTo(LayoutLength.Rem(1.25)));
        Assert.Throws<ArgumentOutOfRangeException>(() => element.LocalStyle.SetSpacing(LayoutProperties.Gap, LayoutLength.Spacing(LayoutLengthKind.Em, -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => inline.SetSpacing(LayoutProperties.PaddingLeft, LayoutLength.Auto));
    }

    [Test]
    public void Typed_spacing_keeps_its_narrow_compiled_kind_and_signed_margin_value()
    {
        CompiledUiDescription basis = HtmlUiCompiler.Compile("<div id=\"target\"></div>", "typed-spacing.html");
        var declaration = new CompiledStyleValue("margin-left", StyleKeyword.Value,
            CompiledValue.From(LayoutLength.Spacing(LayoutLengthKind.Em, -1.5)),
            DeclarationKind: CompiledStyleDeclarationKind.TypedSpacing);
        var source = new CompiledUiDescription(basis.Nodes,
            [new CompiledStyleRule(Selector.Parse("#target"), [declaration,
                new CompiledStyleValue("padding-left", StyleKeyword.Value, CompiledValue.From(7d))])],
            basis.RootNodeIndex, basis.SourceMap);
        using var bytes = new MemoryStream();
        CompiledUiCodec.Write(bytes, source);
        bytes.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(bytes);

        CompiledStyleValue[] actual = decoded.Rules.Single().Declarations.ToArray();
        Assert.That(actual[0].DeclarationKind, Is.EqualTo(CompiledStyleDeclarationKind.TypedSpacing));
        Assert.That(actual[0].Value.Value, Is.EqualTo(LayoutLength.Spacing(LayoutLengthKind.Em, -1.5)));
        Assert.That(actual[1].DeclarationKind, Is.EqualTo(CompiledStyleDeclarationKind.Typed));
        Assert.That(actual[1].Value, Is.EqualTo(CompiledValue.From(7d)));
    }
}
