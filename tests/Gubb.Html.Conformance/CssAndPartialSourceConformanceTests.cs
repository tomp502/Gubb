using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class CssAndPartialSourceConformanceTests
{
    [Test]
    public void Catalogue_imports_expand_in_source_order_and_later_rules_override()
    {
        const string html = "<link rel=\"stylesheet\" href=\"../styles/base.css\"><div><div id=\"target\"></div></div>";
        var result = HtmlUiCompiler.CompileWithCssCatalogue(html, "forms/page.html",
        [
            new("styles/base.css", "@import \"tokens.css\"; #target { width: 20px; }"),
            new("styles/tokens.css", "#target { width: 10px; height: 5px; }")
        ], true);

        Assert.That(result.Rules, Has.Count.EqualTo(2));
        Assert.That(result.Rules[0].Declarations.Select(value => value.Key), Is.EqualTo(new[] { "width", "height" }));
        Assert.That(result.Rules[1].Declarations.Single().Value.Value, Is.EqualTo(Gubb.Layout.LayoutLength.Pixels(20)));
        Assert.That(result.SourceMap!.Locations.Where(item => item.Kind == CompiledSourceRecordKind.RuleDeclaration)
            .Select(item => item.File).Distinct().OrderBy(value => value), Is.EqualTo(new[] { "styles/base.css", "styles/tokens.css" }.OrderBy(value => value)));
    }

    [Test]
    public void Catalogue_rejects_duplicate_identity_before_compiling()
    {
        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithCssCatalogue(
            "<div></div>", "page.html", [new("theme.css", ""), new("theme.css", "")], true));
        Assert.That(error!.Message, Is.EqualTo("theme.css(1,1): Duplicate CSS catalogue identity."));
    }

    [Test]
    public void Catalogue_import_cycle_reports_the_identity_chain()
    {
        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithCssCatalogue(
            "<link rel=\"stylesheet\" href=\"a.css\"><div></div>", "page.html",
            [new("a.css", "@import \"b.css\";"), new("b.css", "@import \"a.css\";")], true));
        Assert.That(error!.Message, Does.Contain("CSS import cycle: a.css -> b.css -> a.css."));
    }

    [Test]
    public void Catalogue_requires_imports_before_rules_and_reports_missing_identity()
    {
        var late = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithCssCatalogue(
            "<link rel=\"stylesheet\" href=\"a.css\"><div></div>", "page.html",
            [new("a.css", "#x { width: 1px; } @import \"b.css\";")], true));
        Assert.That(late!.Message, Does.Contain("CSS imports must precede rules"));

        var missing = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithCssCatalogue(
            "<link rel=\"stylesheet\" href=\"a.css\"><div></div>", "page.html",
            [new("a.css", "@import \"missing.css\";")], true));
        Assert.That(missing!.Message, Does.Contain("CSS import 'missing.css' is not in the supplied catalogue."));
    }

    [Test]
    public void Nested_relative_stylesheets_report_absolute_source_provenance_and_hashes()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("forms/page.html", "<link rel=\"stylesheet\" href=\"../styles/base.css\"><div></div>");
        string basePath = project.Write("styles/base.css", "@import \"../tokens/palette.css\"; #x { width: 2px; }");
        string palettePath = project.Write("tokens/palette.css", "#x { height: 3px; }");
        var result = CompileRelative(htmlPath, project.Root);

        Assert.That(result.Inputs.Select(input => input.Path), Is.EqualTo(new[] { basePath, palettePath }));
        Assert.That(result.Inputs.All(input => input.BaselineSha256 is { Length: 32 } && !input.IsSuppliedDraft), Is.True);
        Assert.That(result.Description.SourceMap!.Locations.Where(item => item.Kind == CompiledSourceRecordKind.RuleDeclaration)
            .Select(item => item.File).Distinct(), Is.EquivalentTo(new[] { basePath, palettePath }));
    }

    [Test]
    public void Required_relative_css_drafts_supply_snapshot_text_without_reading_the_disk_copy()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("forms/page.html", "<link rel=\"stylesheet\" href=\"../styles/base.css\"><div></div>");
        string cssPath = project.Write("styles/base.css", "#x { width: 1px; }");
        var drafts = new Dictionary<string, RelativeCssDraft>(StringComparer.OrdinalIgnoreCase)
        {
            [cssPath] = new("#x { width: 9px; }", false)
        };
        var result = CompileRelative(htmlPath, project.Root, drafts, requireDrafts: true);

        Assert.That(result.Inputs, Has.Count.EqualTo(1));
        Assert.That(result.Inputs[0].Text, Is.EqualTo("#x { width: 9px; }"));
        Assert.That(result.Inputs[0].IsSuppliedDraft, Is.True);
        Assert.That(result.Inputs[0].BaselineSha256, Is.Null);
    }

    [Test]
    public void Required_relative_css_drafts_reject_an_unprovided_dependency()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("forms/page.html", "<link rel=\"stylesheet\" href=\"../styles/base.css\"><div></div>");
        project.Write("styles/base.css", "#x { width: 1px; }");
        var error = Assert.Throws<HtmlCompilationException>(() => CompileRelative(htmlPath, project.Root,
            new Dictionary<string, RelativeCssDraft>(), requireDrafts: true));
        Assert.That(error!.Message, Does.Contain("is not present in the frozen draft snapshot"));
    }

    [Test]
    public void Nested_partial_placements_keep_caller_identity_and_partial_source_locations()
    {
        using var project = new TemporaryProject();
        const string source = "<div><section><div id=\"mount\" data-gubb-include=\"../parts/card.html\"></div></section></div>";
        string htmlPath = project.Write("forms/page.html", source);
        string partialPath = project.Write("parts/card.html", "<div><span id=\"caption\">Card</span></div>");
        var result = CompileRelative(htmlPath, project.Root);
        int placement = result.PartialNodes.Single(node => node.NodeIndex == node.PlacementRootIndex).NodeIndex;
        var rootNode = result.Description.Nodes[result.Description.RootNodeIndex];

        Assert.That(result.HtmlPartials.Select(item => item.Path), Is.EqualTo(new[] { partialPath }));
        Assert.That(result.PartialNodes.Select(item => item.NodeIndex).ToArray(), Has.Length.EqualTo(2));
        Assert.That(result.PartialNodes.Single(node => node.NodeIndex == placement).CallerPath, Is.EqualTo(htmlPath));
        Assert.That(result.PartialNodes.Single(node => node.NodeIndex == placement).IncludeSite, Does.Contain("page.html"));
        Assert.That(result.Description.Nodes.Single(node => node.Id == "mount").Tag, Is.EqualTo("div"));
        Assert.That(rootNode.Tag, Is.EqualTo("div"));
        Assert.That(result.Description.SourceMap!.Locations.Any(item => item.File == partialPath), Is.True);
    }

    [Test]
    public void Reusing_a_filebrowser_partial_twice_reports_the_second_include_site()
    {
        using var project = new TemporaryProject();
        const string source = "<div>\n  <div id=\"first\" data-gubb-include=\"../parts/browser.html\"></div>\n  <div id=\"second\" data-gubb-include=\"../parts/browser.html\"></div>\n</div>";
        string htmlPath = project.Write("forms/page.html", source);
        project.Write("parts/browser.html", "<div><div id=\"files\" data-gubb-filebrowser=\"true\"></div></div>");

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => CompileRelative(htmlPath, project.Root))!;

        Assert.That(error.Message, Does.Contain("at most one FileBrowser"));
        Assert.That(error.File, Is.EqualTo(htmlPath));
        int secondIncludeValue = source.LastIndexOf("../parts/browser.html", StringComparison.Ordinal);
        Assert.That((error.Line, error.Column), Is.EqualTo((3, secondIncludeValue - source.LastIndexOf('\n', secondIncludeValue))));
        int secondIncludeElement = source.LastIndexOf("<div id=\"second\"", StringComparison.Ordinal);
        Assert.That(error.Message, Does.Contain(
            $"included from {htmlPath}(3,{secondIncludeElement - source.LastIndexOf('\n', secondIncludeElement)})"));
    }

    [Test]
    public void Partial_placement_ids_must_be_unique()
    {
        using var project = new TemporaryProject();
        const string source = "<div><div id=\"same\" data-gubb-include=\"part.html\"></div><div id=\"same\" data-gubb-include=\"part.html\"></div></div>";
        string htmlPath = project.Write("page.html", source);
        project.Write("part.html", "<div></div>");
        var error = Assert.Throws<HtmlCompilationException>(() => CompileRelative(htmlPath, project.Root));
        Assert.That(error!.Message, Does.Contain("Each HTML partial placement requires a unique non-blank id."));
    }

    [Test]
    public void Repeated_opted_in_partials_keep_local_binding_ids_and_skip_plain_clones()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("forms/page.html", """
            <div id="form" data-gubb-model="Samples.FormModel">
              <div id="shipping" data-gubb-include="../parts/address.html" data-gubb-bind-model="ShippingAddress"></div>
              <div id="billing" data-gubb-include="../parts/address.html" data-gubb-bind-model="BillingAddress"></div>
              <div id="manual" data-gubb-include="../parts/address.html"></div>
            </div>
            """);
        string partialPath = project.Write("parts/address.html", """
            <div data-gubb-model="Samples.AddressModel">
              <label id="city" data-gubb-bind-text="City">City</label>
              <input id="street" type="text" data-gubb-bind-value="Street" data-gubb-bind-mode="two-way" />
            </div>
            """);
        HtmlBindingPlan? plan = null;
        var result = HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(htmlPath), htmlPath, includeSourceMap: true,
            projectRoot: project.Root, bindings: value => plan = value);

        Assert.That(plan, Is.Not.Null);
        Assert.That(plan!.Partials.Select(item => (item.RootId, item.ModelMember, item.ModelType)), Is.EqualTo(new[]
        {
            ("shipping", "ShippingAddress", "Samples.AddressModel"),
            ("billing", "BillingAddress", "Samples.AddressModel")
        }));
        Assert.That(plan.Partials.All(item => item.Declarations.Select(declaration => declaration.TargetId).SequenceEqual(new[] { "city", "street" })), Is.True);
        string generated = plan.GenerateCSharp("Example.PageBindings");
        Assert.That(generated, Does.Contain("FindAll<global::Gubb.Ui.UiInstance>(\"shipping\")"));
        Assert.That(generated, Does.Contain("scopes_0[0].Find<global::Gubb.Controls.Label>(\"city\")"));
        Assert.That(generated, Does.Contain("GeneratedBindingCapture.Capture(form, scopes_0[0], \"shipping\")"));
        Assert.That(generated, Does.Contain("GeneratedBindingCapture.Capture(scopes_0[0], partialTarget_0_0, \"city\")"));
        Assert.That(generated, Does.Contain("global::Samples.AddressModel model_0;"));
        Assert.That(generated, Does.Contain("model_0 = model.ShippingAddress ??"));
        Assert.That(generated, Does.Contain("global::Samples.AddressModel model_1;"));
        Assert.That(generated, Does.Contain("model_1 = model.BillingAddress ??"));
        Assert.That(generated, Does.Contain("UiBinding.BindText(partialTarget_1_1"));
        Assert.That(generated, Does.Not.Contain("partialTarget_2_"));
        Assert.That(generated.IndexOf("GeneratedBindingCapture.Capture(form, scopes_0[0]", StringComparison.Ordinal),
            Is.LessThan(generated.IndexOf("model.ShippingAddress", StringComparison.Ordinal)));
        Assert.That(generated.IndexOf("__GubbEnsureBindingScope(form, scopes_0, scopeCapture_0", StringComparison.Ordinal),
            Is.LessThan(generated.IndexOf("model.ShippingAddress", StringComparison.Ordinal)));
        Assert.That(generated, Does.Contain("#line (2,"));
        Assert.That(generated, Does.Contain("address.html"));
        Assert.That(plan.Partials.SelectMany(item => item.Declarations).All(item => item.File == partialPath), Is.True);
        Assert.That(result.Description.SourceMap!.Locations.Any(item => item.File == partialPath), Is.True);

        HtmlBindingPlan? withoutMap = null;
        var noMapResult = HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(htmlPath), htmlPath, includeSourceMap: false,
            projectRoot: project.Root, bindings: value => withoutMap = value);
        Assert.That(noMapResult.Description.SourceMap, Is.Null);
        Assert.That(withoutMap!.Partials.Select(item => (item.RootId, item.SelectorFile, item.SelectorLine, item.SelectorColumn)),
            Is.EqualTo(plan.Partials.Select(item => (item.RootId, item.SelectorFile, item.SelectorLine, item.SelectorColumn))));
        Assert.That(withoutMap.GenerateCSharp("Example.__GubbNearestInstance"), Does.Contain("__GubbNearestInstance2"));
    }

    [TestCase("<div id=\"form\"><div id=\"shipping\" data-gubb-include=\"part.html\" data-gubb-bind-model=\"Address\"></div></div>", "HTML binding declarations require data-gubb-model on the form root.")]
    [TestCase("<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><div id=\"shipping\" data-gubb-include=\"part.html\" data-gubb-bind-model=\"Address.City\"></div></div>", "data-gubb-bind-model must name one parent model property.")]
    [TestCase("<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><div id=\"shipping\" data-gubb-include=\"part.html\" data-gubb-bind-model=\"Address\"></div></div>", "An opted-in partial must declare data-gubb-model on its root.")]
    public void Malformed_partial_binding_scopes_fail_at_the_include_selector(string html, string message)
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("page.html", html);
        project.Write("part.html", "<div><input id=\"city\" type=\"text\" data-gubb-bind-value=\"City\" /></div>");
        var error = Assert.Throws<HtmlCompilationException>(() => CompileRelative(htmlPath, project.Root));
        Assert.That(error!.Message, Does.Contain(message));
        Assert.That(error.File, Is.EqualTo(htmlPath));
    }

    [Test]
    public void Opted_in_partial_rejects_nested_instances_before_lowering_bindings()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("page.html", "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><div id=\"shipping\" data-gubb-include=\"part.html\" data-gubb-bind-model=\"Address\"></div></div>");
        project.Write("part.html", "<div data-gubb-model=\"Samples.AddressModel\"><section data-gubb-instance=\"true\"><input id=\"city\" type=\"text\" data-gubb-bind-value=\"City\" /></section></div>");
        var error = Assert.Throws<HtmlCompilationException>(() => CompileRelative(htmlPath, project.Root));
        Assert.That(error!.Message, Does.Contain("cannot contain a nested UiInstance scope"));
    }

    [Test]
    public void Opted_in_partial_must_be_a_direct_child_scope_of_the_form()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("page.html", "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><section data-gubb-instance=\"true\"><div id=\"shipping\" data-gubb-include=\"part.html\" data-gubb-bind-model=\"Address\"></div></section></div>");
        project.Write("part.html", "<div data-gubb-model=\"Samples.AddressModel\"><label id=\"city\" data-gubb-bind-text=\"City\">City</label></div>");
        var error = Assert.Throws<HtmlCompilationException>(() => CompileRelative(htmlPath, project.Root));
        Assert.That(error!.Message, Does.Contain("must be a direct child scope"));
        Assert.That(error.File, Is.EqualTo(htmlPath));
    }

    [Test]
    public void Missing_partial_reports_the_requested_reference_and_path()
    {
        using var project = new TemporaryProject();
        string htmlPath = project.Write("page.html", "<div><div id=\"mount\" data-gubb-include=\"missing.html\"></div></div>");
        var error = Assert.Throws<HtmlCompilationException>(() => CompileRelative(htmlPath, project.Root));
        Assert.That(error!.Message, Does.Contain("missing.html"));
        Assert.That(error.Message, Does.Contain("Could not find file"));
    }

    [Test]
    public void Html_partials_are_disabled_without_an_explicit_project_root()
    {
        string htmlPath = Path.Combine(Path.GetTempPath(), "form.html");
        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithRelativeCss(
            "<div><div id=\"mount\" data-gubb-include=\"part.html\"></div></div>", htmlPath, true));
        Assert.That(error!.Message, Does.Contain("HTML partials require relative project-root compilation."));
    }

    [Test]
    public void Opted_in_declaration_recovery_skips_only_the_invalid_declaration_and_warns_at_it()
    {
        const string source = "<style>#x { width: 2px; unsupported-x: 1px; height: 3px; }</style><div><div id=\"x\"></div></div>";
        HtmlCompilationResult result = HtmlUiCompiler.CompileWithCssDeclarationRecovery(source, "recover.html");

        Assert.That(result.Description.Rules.Single().Declarations.Select(item => item.Key), Is.EqualTo(new[] { "width", "height" }));
        Assert.That(result.Warnings, Has.Count.EqualTo(1));
        Assert.That((result.Warnings[0].File, result.Warnings[0].Line, result.Warnings[0].Column),
            Is.EqualTo(("recover.html", 1, source.IndexOf("unsupported-x", StringComparison.Ordinal) + 1)));
    }

    [Test]
    public void Nested_selector_expansions_retain_the_nested_declaration_source_owner()
    {
        const string source = "<style>.panel { & .item { width: 2px; } }</style><div></div>";
        var description = HtmlUiCompiler.Compile(source, "nested.css.html");

        Assert.That(description.Rules, Has.Count.EqualTo(1));
        Assert.That(description.Rules[0].DiagnosticSelectorText, Is.EqualTo(":is(.panel) .item"));
        CompiledSourceLocation declaration = description.SourceMap!.Locations.Single(item => item.Kind == CompiledSourceRecordKind.RuleDeclaration);
        Assert.That((declaration.File, declaration.Line, declaration.Column), Is.EqualTo(("nested.css.html", 1, source.IndexOf("width", StringComparison.Ordinal) + 1)));
    }

    private static (CompiledUiDescription Description, IReadOnlyList<RelativeCssInput> Inputs,
        IReadOnlyList<RelativeHtmlPartialInput> HtmlPartials, IReadOnlyList<HtmlPartialNodeMetadata> PartialNodes) CompileRelative(
        string htmlPath, string projectRoot, IReadOnlyDictionary<string, RelativeCssDraft>? drafts = null, bool requireDrafts = false)
        => HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(htmlPath), htmlPath, true,
            resolvedCssDrafts: drafts, requireResolvedCssDrafts: requireDrafts, projectRoot: projectRoot);

    private sealed class TemporaryProject : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("gubb-html-source-");
        internal string Root => _directory.FullName;

        internal string Write(string relativePath, string text)
        {
            string path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
