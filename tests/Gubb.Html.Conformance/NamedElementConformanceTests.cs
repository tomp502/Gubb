using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class NamedElementConformanceTests
{
    [Test]
    public void Local_output_name_normalises_to_the_existing_source_reference()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("Form.html", "<div><contact-card id=\"details\"></contact-card></div>");
        CompiledUiDescription template = HtmlUiCompiler.Compile(
            "<div data-gubb-template=\"true\"><label id=\"name\" data-gubb-bind-text=\"Name\"></label></div>",
            "ContactCard.gubb", includeSourceMap: false);
        var references = new List<(string Source, string Reference)>();

        var result = HtmlUiCompiler.CompileRelativeHtmlFile(htmlPath, "Form.html", includeSourceMap: false,
            projectRoot: project.Root, projectOutputs: ["ContactCard.gubb"],
            resolveAsset: (source, reference) =>
            {
                references.Add((source, reference));
                return ("Forms.ContactCard", template);
            });

        Assert.That(references, Has.Count.EqualTo(1));
        Assert.That(references[0].Reference, Is.EqualTo("ContactCard.gubb"));
        Assert.That(result.Description.Nodes.Single(node => node.Id == "details").Kind, Is.EqualTo("element"));
    }

    [Test]
    public void Local_named_component_requires_bindings_for_its_exported_actions()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("Form.html", "<div id=\"form\" data-gubb-model=\"Samples.Model\"><search-box id=\"search\"></search-box></div>");
        CompiledUiDescription template = HtmlUiCompiler.Compile(
            "<div data-gubb-template=\"true\"><button id=\"search-button\" data-gubb-action-click=\"Search\">Search</button></div>",
            "SearchBox.gubb", includeSourceMap: false);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileRelativeHtmlFile(htmlPath, "Form.html", includeSourceMap: true,
                projectRoot: project.Root, projectOutputs: ["SearchBox.gubb"],
                resolveAsset: (_, _) => ("Forms.SearchBox", template)))!;

        Assert.That(error.Message, Does.Contain("Compiled component actions require data-gubb-bind-search"));
        Assert.That(error.Message, Does.Contain("Form.html(1,"));
    }

    [Test]
    public void Declared_library_markup_name_normalises_to_its_component_key()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("Form.html", "<div><example-indicator-button id=\"indicator\"></example-indicator-button></div>");
        var declarations = new GubbComponentDeclarations([
            new GubbComponentDeclaration("example.indicator-button", "Gubb.CustomControls", "Gubb.CustomControls.IndicatorButton",
                [new("html", "example-indicator-button")], [new("IsOn", "IsOnProperty")])
        ]);

        var result = HtmlUiCompiler.CompileRelativeHtmlFile(htmlPath, "Form.html", includeSourceMap: false,
            projectRoot: project.Root, componentDeclarations: declarations);

        CompiledNodeDefinition named = result.Description.Nodes.Single(node => node.Id == "indicator");
        Assert.That(named.Kind, Is.EqualTo("component"));
        Assert.That(named.Properties.Single(property => property.Key == "component-key").Value.Value,
            Is.EqualTo("example.indicator-button"));

        string explicitPath = project.Write("Explicit.html",
            "<div id=\"form\"><div id=\"indicator\" data-gubb-component=\"example.indicator-button\"></div></div>");
        CompiledUiDescription explicitDescription = HtmlUiCompiler.CompileRelativeHtmlFile(explicitPath, "Explicit.html",
            includeSourceMap: false, projectRoot: project.Root, componentDeclarations: declarations).Description;
        CompiledNodeDefinition explicitReference = explicitDescription.Nodes.Single(node => node.Id == "indicator");
        Assert.That(explicitReference.Properties.Single(property => property.Key == "component-key").Value.Value,
            Is.EqualTo(named.Properties.Single(property => property.Key == "component-key").Value.Value));
    }

    [Test]
    public void Ambiguous_local_names_fail_only_when_the_name_is_used()
    {
        using var project = new TemporaryProject();
        string unusedPath = project.Write("Form.html", "<div></div>");
        var unused = HtmlUiCompiler.CompileRelativeHtmlFile(unusedPath, "Form.html", includeSourceMap: false,
            projectRoot: project.Root, projectOutputs: ["ContactCard.gubb", "Contact_Card.gubb"]);
        Assert.That(unused.Description.Nodes, Has.Count.EqualTo(1));

        string usedPath = project.Write("Used.html", "<div><contact-card></contact-card></div>");
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileRelativeHtmlFile(usedPath, "Used.html", includeSourceMap: false,
                projectRoot: project.Root, projectOutputs: ["ContactCard.gubb", "Contact_Card.gubb"]))!;

        Assert.That(error.Message, Does.Contain("ContactCard.gubb").And.Contain("Contact_Card.gubb"));
        Assert.That(error.Message, Does.Contain("Used.html(1,"));
    }

    [Test]
    public void Unknown_named_elements_report_project_fallbacks_at_the_tag()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("Form.html", "<div><missing-card></missing-card></div>");

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileRelativeHtmlFile(htmlPath, "Form.html", includeSourceMap: false,
                projectRoot: project.Root, projectOutputs: ["ContactCard.gubb"]))!;

        Assert.That(error.Message, Does.Contain("missing-card").And.Contain("ContactCard.gubb").And.Contain("contact-card"));
        Assert.That(error.Message, Does.Contain("Form.html(1,"));
    }

    [Test]
    public void Named_elements_require_an_explicit_end_tag()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("Form.html", "<div><contact-card></div>");

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileRelativeHtmlFile(htmlPath, "Form.html", includeSourceMap: false,
                projectRoot: project.Root, projectOutputs: ["ContactCard.gubb"]))!;

        Assert.That(error.Message, Does.Contain("does not match open <contact-card>"));
    }

    private sealed class TemporaryProject : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-named-elements-");
        internal string Root => directory.FullName;

        internal string Write(string relativePath, string contents)
        {
            string path = Path.Combine(Root, relativePath);
            File.WriteAllText(path, contents);
            return path;
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
