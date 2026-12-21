using Gubb.Compilation;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class CssPriorityEscapesAndAbsoluteLengthConformanceTests
{
    [TestCase("!important", true)]
    [TestCase("! IMPORTANT", true)]
    [TestCase("! /*comment*/ important", true)]
    [TestCase("!imp\\6frtant", true)]
    public void Important_markers_are_removed_and_retained_as_priority(string marker, bool expected)
    {
        CompiledStyleValue declaration = CompileRule($"width: 12px {marker};");

        Assert.That(declaration.Key, Is.EqualTo("width"));
        Assert.That(declaration.Important, Is.EqualTo(expected));
        Assert.That(declaration.Value.Value, Is.EqualTo(LayoutLength.Pixels(12)));
    }

    [Test]
    public void Important_priority_beats_later_normal_declaration_and_specificity()
    {
        CompiledUiDescription description = Compile("<style>#target { width: 10px !important; width: 20px; } .target { width: 30px; } #target { width: 40px; } .target { height: 50px !important; } #target { height: 60px; }</style><div><div id=\"target\" class=\"target\"></div></div>");
        Assert.That(description.Rules.SelectMany(rule => rule.Declarations).Select(value => value.Important),
            Is.EqualTo(new[] { true, false, false, false, true, false }));
        using var prepared = CompiledUiLoader.Prepare(description);
        using var root = new Gubb.Ui.UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();

        resolver.Update(root);

        Gubb.Ui.UiElement target = prepared.Instance.Find<Gubb.Ui.UiElement>("target")!;
        Assert.That(resolver.GetEffective(target, LayoutProperties.Width), Is.EqualTo(LayoutLength.Pixels(10)),
            "The important ID declaration must beat later normal declarations at both equal and lower specificity.");
        Assert.That(resolver.GetEffective(target, LayoutProperties.Height), Is.EqualTo(LayoutLength.Pixels(50)),
            "The important class declaration must beat a later normal ID declaration with higher specificity.");
    }

    [Test]
    public void Important_longhand_overrides_important_shorthand_while_normal_shorthand_loses()
    {
        CompiledUiDescription description = Compile("<style>#target { padding: 1px 2px 3px 4px !important; padding-left: 9px !important; padding: 5px; }</style><div><div id=\"target\"></div></div>");
        CompiledStyleValue[] declarations = description.Rules.Single().Declarations.ToArray();

        Assert.That(declarations.Select(value => value.Key), Is.EqualTo(new[]
        {
            "padding-top", "padding-right", "padding-bottom", "padding-left",
            "padding-left", "padding-top", "padding-right", "padding-bottom", "padding-left"
        }));
        Assert.That(declarations.Take(4).All(value => value.Important), Is.True);
        Assert.That(declarations[4].Important, Is.True);
        Assert.That(declarations.Skip(5).All(value => !value.Important), Is.True);

        using var prepared = CompiledUiLoader.Prepare(description);
        using var root = new Gubb.Ui.UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        var resolver = new StyleResolver();
        resolver.Update(root);
        Gubb.Ui.UiElement target = prepared.Instance.Find<Gubb.Ui.UiElement>("target")!;
        Assert.That(resolver.GetEffective(target, LayoutProperties.PaddingTop), Is.EqualTo(1d));
        Assert.That(resolver.GetEffective(target, LayoutProperties.PaddingLeft), Is.EqualTo(9d));
    }

    [TestCase("display: b\\6c ock", "block")]
    [TestCase("visibility: h\\69 dden", "hidden")]
    [TestCase("white-space: no\\77 rap", "nowrap")]
    [TestCase("position: st\\61 tic", "static")]
    public void Escaped_supported_value_keywords_decode_to_canonical_output(string declaration, string expected)
    {
        CompiledStyleValue actual = CompileRule(declaration + ";");
        Assert.That(actual.Value.Value, Is.EqualTo(expected));
    }

    [TestCase("width: \\69nitial", StyleKeyword.Initial)]
    [TestCase("width: inh\\65 rit", StyleKeyword.Inherit)]
    [TestCase("width: un\\73 et", StyleKeyword.Unset)]
    public void Escaped_css_wide_keywords_compile_as_keyword_values(string declaration, StyleKeyword expected)
    {
        CompiledStyleValue actual = CompileRule(declaration + ";");
        Assert.That(actual.Keyword, Is.EqualTo(expected));
    }

    [TestCase("1in", 96)]
    [TestCase("72pt", 96)]
    [TestCase("6pc", 96)]
    [TestCase("2.54cm", 96)]
    [TestCase("25.4mm", 96)]
    [TestCase("101.6q", 96)]
    [TestCase("1px", 1)]
    public void Absolute_css_lengths_lower_to_pixel_layout_values(string value, double pixels)
    {
        CompiledStyleValue actual = CompileRule($"width: {value};");
        Assert.That(actual.Value.Value, Is.EqualTo(LayoutLength.Pixels(pixels)));
    }

    [TestCase("width: 2vw", "Invalid value '2vw' for 'width'. Try a non-negative CSS length such as 140px.")]
    [TestCase("width: 2vh", "Invalid value '2vh' for 'width'. Try a non-negative CSS length such as 140px.")]
    [TestCase("width: 2fr", "Invalid value '2fr' for 'width'. Try a non-negative CSS length such as 140px.")]
    [TestCase("width: 2px !important trailing", "Invalid value '2px !important trailing' for 'width'. Try a non-negative CSS length such as 140px.")]
    public void Unsupported_units_and_malformed_priority_fail_at_the_declaration(string declaration, string expected)
    {
        string source = $"<style>#target {{ {declaration}; }}</style><div><div id=\"target\"></div></div>";
        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "declaration.css.html"));
        Assert.That(error!.Message, Does.EndWith(expected));
        Assert.That(error.File, Is.EqualTo("declaration.css.html"));
    }

    private static CompiledStyleValue CompileRule(string declaration)
        => Compile($"<style>#target {{ {declaration} }}</style><div><div id=\"target\"></div></div>").Rules.Single().Declarations.Single();

    private static CompiledUiDescription Compile(string source) => HtmlUiCompiler.Compile(source, "declaration.css.html");
}
