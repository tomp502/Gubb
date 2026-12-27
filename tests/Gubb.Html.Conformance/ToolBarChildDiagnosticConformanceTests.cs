using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class ToolBarChildDiagnosticConformanceTests
{
    [Test]
    public void ToolBar_accepts_an_ordinary_button_and_reports_a_marked_toggle_button_at_its_source()
    {
        const string supported = "<div><div id=\"tools\" data-gubb-toolbar=\"true\"><button id=\"save\">Save</button></div></div>";
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(supported, "toolbar.html");
        Assert.That(compiled.Nodes.Single(node => node.Id == "save").Kind, Is.EqualTo("button"));

        const string unsupported = "<div><div id=\"tools\" data-gubb-toolbar=\"true\"><button id=\"save\">Save</button><button id=\"toggle\" data-gubb-togglebutton=\"true\">Toggle</button></div></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.Compile(unsupported, "toolbar.html"))!;

        Assert.That(error.File, Is.EqualTo("toolbar.html"));
        Assert.That(error.Message, Is.EqualTo(
            $"toolbar.html(1,{unsupported.IndexOf("<button id=\"toggle\"", StringComparison.Ordinal) + 1}): A ToolBar accepts only ordinary direct Button elements and ASCII formatting whitespace."));
    }

    [Test]
    public void ToolBar_overflow_attribute_compiles_as_an_optional_boolean_property()
    {
        const string enabledSource = "<div><div id=\"tools\" data-gubb-toolbar=\"true\" data-gubb-overflow=\"true\"><button id=\"save\">Save</button></div></div>";
        CompiledPropertyValue enabled = HtmlUiCompiler.Compile(enabledSource, "toolbar.html")
            .Nodes.Single(node => node.Kind == "toolbar").Properties.Single();
        Assert.That(enabled.Key, Is.EqualTo("overflow-enabled"));
        Assert.That(enabled.Value.Kind, Is.EqualTo(CompiledValueKind.Boolean));
        Assert.That(enabled.Value.Value, Is.EqualTo(true));

        const string disabledSource = "<div><div id=\"tools\" data-gubb-toolbar=\"true\" data-gubb-overflow=\"false\"><button id=\"save\">Save</button></div></div>";
        CompiledPropertyValue disabled = HtmlUiCompiler.Compile(disabledSource, "toolbar.html")
            .Nodes.Single(node => node.Kind == "toolbar").Properties.Single();
        Assert.That(disabled.Value.Value, Is.EqualTo(false));

        const string invalidSource = "<div><div id=\"tools\" data-gubb-toolbar=\"true\" data-gubb-overflow=\"yes\"><button id=\"save\">Save</button></div></div>";
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(invalidSource, "toolbar.html"));
    }
}
