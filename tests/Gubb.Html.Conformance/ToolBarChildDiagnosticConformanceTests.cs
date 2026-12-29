using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class ToolBarChildDiagnosticConformanceTests
{
    [Test]
    public void ToolBar_accepts_an_ordinary_button_and_reports_a_named_toggle_button_at_its_source()
    {
        const string supported = "<div><gubb-tool-bar id=\"tools\"><button id=\"save\">Save</button></gubb-tool-bar></div>";
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(supported, "toolbar.html");
        Assert.That(compiled.Nodes.Single(node => node.Id == "save").Kind, Is.EqualTo("button"));

        const string unsupported = "<div><gubb-tool-bar id=\"tools\"><button id=\"save\">Save</button><gubb-toggle-button id=\"toggle\">Toggle</gubb-toggle-button></gubb-tool-bar></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.Compile(unsupported, "toolbar.html"))!;

        Assert.That(error.File, Is.EqualTo("toolbar.html"));
        Assert.That(error.Message, Is.EqualTo(
            $"toolbar.html(1,{unsupported.IndexOf("<gubb-toggle-button", StringComparison.Ordinal) + 1}): A ToolBar accepts only ordinary direct Button elements and ASCII formatting whitespace."));
    }

    [Test]
    public void ToolBar_overflow_attribute_compiles_as_an_optional_boolean_property()
    {
        const string enabledSource = "<div><gubb-tool-bar id=\"tools\" overflow=\"true\"><button id=\"save\">Save</button></gubb-tool-bar></div>";
        CompiledPropertyValue enabled = HtmlUiCompiler.Compile(enabledSource, "toolbar.html")
            .Nodes.Single(node => node.Kind == "toolbar").Properties.Single();
        Assert.That(enabled.Key, Is.EqualTo("overflow-enabled"));
        Assert.That(enabled.Value.Kind, Is.EqualTo(CompiledValueKind.Boolean));
        Assert.That(enabled.Value.Value, Is.EqualTo(true));

        const string disabledSource = "<div><gubb-tool-bar id=\"tools\" overflow=\"false\"><button id=\"save\">Save</button></gubb-tool-bar></div>";
        CompiledPropertyValue disabled = HtmlUiCompiler.Compile(disabledSource, "toolbar.html")
            .Nodes.Single(node => node.Kind == "toolbar").Properties.Single();
        Assert.That(disabled.Value.Value, Is.EqualTo(false));

        const string invalidSource = "<div><gubb-tool-bar id=\"tools\" overflow=\"yes\"><button id=\"save\">Save</button></gubb-tool-bar></div>";
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(invalidSource, "toolbar.html"));
    }
}
