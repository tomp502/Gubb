using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;
using static Gubb.Html.Conformance.AuthoredHtmlLoweringAssertions;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class AuthoredFormResetConformanceTests
{
    [Test]
    public void Named_form_reset_button_and_external_ranges_compile_with_click_handler()
    {
        const string html = "<div><form id=\"sliders\"><button type=\"reset\" id=\"reset-g\" on-click=\"ResetSliders\">Reset G</button></form><input type=\"range\" id=\"g\" form=\"sliders\" min=\"0\" max=\"100\" value=\"50\" /></div>";

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition form = Node(compiled, "sliders");
        CompiledNodeDefinition reset = Node(compiled, "reset-g");
        CompiledNodeDefinition range = Node(compiled, "g");

        Assert.That(form.Kind, Is.EqualTo("element"));
        Assert.That(form.Tag, Is.EqualTo("form"));
        Assert.That(reset.Events, Is.EqualTo(new[] { new CompiledEventBinding("Click", "ResetSliders") }));
        Assert.That(range.Kind, Is.EqualTo("slider"));
    }

    [TestCase("<div><form id=\"sliders\"><button type=\"reset\" id=\"reset-g\">Reset G</button></form></div>", "explicit on-click handler")]
    [TestCase("<div><form id=\"sliders\"><button type=\"submit\" id=\"save\">Save</button></form></div>", "submit buttons are not supported")]
    [TestCase("<div><input type=\"range\" id=\"g\" form=\"missing\" /></div>", "must name an authored form")]
    [TestCase("<div><form><button type=\"reset\" id=\"reset-g\" on-click=\"ResetSliders\">Reset G</button></form></div>", "requires a non-blank id")]
    [TestCase("<div><form id=\"sliders\"></form><input type=\"text\" id=\"name\" form=\"sliders\" /></div>", "supported only on range inputs")]
    public void Unsupported_form_reset_shapes_are_rejected(string html, string expectedDiagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(expectedDiagnostic));
    }

    [Test]
    public void Invalid_range_form_target_in_partial_reports_the_partial_location()
    {
        using var project = new TemporaryProject();
        string partial = project.Write("parts/ranges.html", "<div>\n<input type=\"range\" id=\"g\" form=\"missing\" />\n</div>");
        string form = project.Write("Form.html", "<div><form id=\"sliders\"></form><div id=\"ranges\" gubb-include=\"parts/ranges.html\"></div></div>");

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileRelativeHtmlFile(form, "Form.html", includeSourceMap: true, projectRoot: project.Root))!;

        Assert.That(error.Message, Does.Contain("must name an authored form"));
        Assert.That((error.File, error.Line), Is.EqualTo((partial, 2)));
    }

    private sealed class TemporaryProject : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-form-reset-");
        internal string Root => directory.FullName;

        internal string Write(string relativePath, string text)
        {
            string path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
