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
}
