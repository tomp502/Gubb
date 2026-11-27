using Gubb.Compilation;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class CompiledStyleProvenanceTests
{
    private const string Form = """
        <link rel="stylesheet" href="../styles/shared.css">
        <div>
          <div id="target" style="min-height: var(--missing-inline)"></div>
        </div>
        """;

    private const string LinkedCss = """
        #target {
          height: 20px;
          width: var(--missing-rule);
        }
        """;

    public enum DeclarationLocations { Duplicate, Absent, Unmapped }

    [TestCase(DeclarationLocations.Duplicate, false)]
    [TestCase(DeclarationLocations.Duplicate, true)]
    [TestCase(DeclarationLocations.Absent, false)]
    [TestCase(DeclarationLocations.Absent, true)]
    [TestCase(DeclarationLocations.Unmapped, false)]
    [TestCase(DeclarationLocations.Unmapped, true)]
    public void Compiled_declaration_diagnostics_retain_provenance(DeclarationLocations source, bool styleSheetOnly)
    {
        DirectoryInfo project = Directory.CreateTempSubdirectory("gubb-provenance-");
        try
        {
            string htmlPath = Path.Combine(project.CreateSubdirectory("forms").FullName, "form.html");
            string cssPath = Path.Combine(project.CreateSubdirectory("styles").FullName, "shared.css");
            File.WriteAllText(htmlPath, Form);
            File.WriteAllText(cssPath, LinkedCss);

            CompiledUiDescription compiled = CompileProjectForm(htmlPath, project.FullName);
            var locations = compiled.SourceMap!.Locations;
            CompiledSourceLocation rule = locations.Single(location =>
                location.Kind == CompiledSourceRecordKind.RuleDeclaration && location.ItemIndex == 1);
            CompiledSourceLocation inline = locations.Single(location => location.Kind == CompiledSourceRecordKind.InlineDeclaration);
            CompiledSourceMap? sourceMap = source switch
            {
                DeclarationLocations.Duplicate => new([.. locations,
                    rule with { File = "later.css", Line = 9, Column = 8 },
                    inline with { File = "later.html", Line = 7, Column = 6 }]),
                DeclarationLocations.Unmapped => new(locations.Where(location => location != rule && location != inline).ToArray()),
                _ => null
            };
            var description = new CompiledUiDescription(compiled.Nodes, compiled.Rules, compiled.RootNodeIndex, sourceMap);
            using var stream = new MemoryStream();
            CompiledUiCodec.Write(stream, description);
            stream.Position = 0;
            CompiledUiDescription decoded = CompiledUiCodec.Read(stream);

            using var root = new UiRoot();
            using PreparedUi? prepared = styleSheetOnly ? null : CompiledUiLoader.Prepare(decoded);
            UiElement target;
            if (prepared is null)
            {
                target = new UiElement { Id = "target", Tag = "div" };
                root.Add(target);
                root.SetStyleSheets([CompiledUiLoader.LoadStyleSheet(decoded)]);
            }
            else
            {
                root.Add(prepared.Instance);
                root.SetStyleSheets([prepared.StyleSheet]);
                target = prepared.Instance.Find<UiElement>("target")!;
            }

            var resolver = new StyleResolver();
            resolver.Update(root);

            bool mapped = source == DeclarationLocations.Duplicate;
            (string? File, int? Line, int? Column) unmapped = (null, null, null);
            Assert.That(resolver.GetEffective(target, LayoutProperties.Height), Is.EqualTo(LayoutLength.Pixels(20)));
            Assert.That(root.StyleDiagnostics, Has.Count.EqualTo(styleSheetOnly ? 1 : 2));
            AssertDiagnostic(root, target, "width", "rule:0:1", "--missing-rule", mapped ? (cssPath, 3, 3) : unmapped);
            if (!styleSheetOnly)
                AssertDiagnostic(root, target, "min-height", "inline:1:0", "--missing-inline", mapped ? (htmlPath, 3, 27) : unmapped);
        }
        finally
        {
            project.Delete(recursive: true);
        }
    }

    private static CompiledUiDescription CompileProjectForm(string htmlPath, string projectRoot)
    {
        // This is the internal project-root entry point used by Gubb.Build.
        return HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(htmlPath), htmlPath,
            includeSourceMap: true, projectRoot: projectRoot).Description;
    }

    private static void AssertDiagnostic(UiRoot root, UiElement target, string property, string identity, string variable,
        (string? File, int? Line, int? Column) location)
    {
        StyleResolutionDiagnostic diagnostic = root.StyleDiagnostics.Single(item => item.PropertyName == property);
        Assert.That(diagnostic.Element, Is.SameAs(target));
        Assert.That(diagnostic.DeclarationIdentity, Is.EqualTo(identity));
        Assert.That(diagnostic.Reason, Is.EqualTo($"Custom property '{variable}' is missing."));
        Assert.That((diagnostic.File, diagnostic.Line, diagnostic.Column), Is.EqualTo(location));
    }
}
