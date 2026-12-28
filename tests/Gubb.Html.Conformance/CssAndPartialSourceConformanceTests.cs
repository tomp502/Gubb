using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;
using static Gubb.Html.Conformance.AuthoredHtmlLoweringAssertions;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class CssAndPartialSourceConformanceTests
{
    [Test]
    public void Dynamic_grid_repeat_survives_html_compilation_codec_and_style_resolution()
    {
        const string html = "<style>#cards { display: grid; width: 323px; font-size: 16px; grid-template-columns: repeat(auto-fill, minmax(100px, 1fr)); gap: 0.75em; }</style>" +
            "<div id=\"cards\"><div id=\"first\" style=\"height: 20px\"></div><div id=\"second\" style=\"height: 20px\"></div><div id=\"third\" style=\"height: 20px\"></div></div>";
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(html, "grid.html");

        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(encoded);
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        UiElement grid = prepared.Instance.Find<UiElement>("cards")!;
        Assert.That(grid.TryGetEffectiveStyle(LayoutProperties.GridTemplateColumns,
            out EffectiveStyle<GridTrackList> effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(GridTrackList.AutoFill(100, 1)));
        Assert.That(grid.TryGetEffectiveStyle(LayoutProperties.ColumnGap,
            out EffectiveStyle<double> columnGap), Is.True);
        Assert.That(columnGap.Value, Is.EqualTo(12));

        UiElement first = prepared.Instance.Find<UiElement>("first")!;
        UiElement second = prepared.Instance.Find<UiElement>("second")!;
        UiElement third = prepared.Instance.Find<UiElement>("third")!;
        var twoColumns = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 500, 200));
        Assert.That(twoColumns.TryGetBounds(first, out var firstBounds), Is.True);
        Assert.That(twoColumns.TryGetBounds(second, out var secondBounds), Is.True);
        Assert.That(twoColumns.TryGetBounds(third, out var thirdBounds), Is.True);
        Assert.That(firstBounds.BorderBox.Width, Is.EqualTo(155.5));
        Assert.That(secondBounds.BorderBox.Width, Is.EqualTo(155.5));
        Assert.That(thirdBounds.BorderBox.Y, Is.EqualTo(32));

        grid.LocalStyle.Set(LayoutProperties.Width, LayoutLength.Pixels(324));
        new StyleResolver().Update(root);
        Assert.That(grid.TryGetEffectiveStyle(LayoutProperties.ColumnGap,
            out EffectiveStyle<double> resizedGap), Is.True);
        Assert.That(resizedGap.Value, Is.EqualTo(12));
        var threeColumns = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 500, 200));
        Assert.That(threeColumns.TryGetBounds(third, out var resizedThirdBounds), Is.True);
        Assert.That(resizedThirdBounds.BorderBox, Is.EqualTo(new LogicalBounds(224, 0, 100, 20)));
    }

    [Test]
    public void Object_fit_variable_survives_codec_and_resolves_as_an_image_fit()
    {
        const string html = "<style>#photo { --fit: cover; object-fit: var(--fit); }</style><div id=\"photo\"></div>";
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(html, "image-fit.html");
        CompiledStyleValue fit = compiled.Rules.SelectMany(rule => rule.Declarations)
            .Single(declaration => declaration.Key == "object-fit");
        Assert.That(fit.DeclarationKind, Is.EqualTo(CompiledStyleDeclarationKind.DeferredLonghand));
        Assert.That(fit.Value.Kind, Is.EqualTo(CompiledValueKind.String));

        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(encoded);
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        UiElement imageElement = prepared.Instance.Find<UiElement>("photo")!;
        Assert.That(imageElement.TryGetEffectiveStyle(StyleProperties.ObjectFit,
            out EffectiveStyle<ImageFit> effective), Is.True);
        Assert.That(effective.Value, Is.EqualTo(ImageFit.Cover));
        Assert.That(effective.Source.Origin, Is.EqualTo(StyleOrigin.Author));
    }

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
    public void Public_string_compilation_points_linked_css_authors_to_supported_inputs_at_the_href()
    {
        const string source = "<link rel=\"stylesheet\" href=\"styles/site.css\"><div></div>";
        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "form.html"));

        Assert.That(error!.File, Is.EqualTo("form.html"));
        Assert.That(error.Line, Is.EqualTo(1));
        Assert.That(error.Column, Is.EqualTo(source.IndexOf("styles/site.css", StringComparison.Ordinal) + 1));
        Assert.That(error.Message, Does.Contain("String compilation cannot load linked stylesheet 'styles/site.css'"));
        Assert.That(error.Message, Does.Contain("embedded <style> block"));
        Assert.That(error.Message, Does.Contain("GubbForm project"));
        Assert.That(error.Message, Does.Contain("Gubb.Build compile-html"));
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

    [TestCase(false, false, false)]
    [TestCase(false, false, true)]
    [TestCase(false, true, false)]
    [TestCase(false, true, true)]
    [TestCase(true, false, false)]
    [TestCase(true, false, true)]
    [TestCase(true, true, false)]
    [TestCase(true, true, true)]
    public void Unsupported_layer_statements_and_blocks_report_their_inline_or_linked_source(bool linked,
        bool block, bool afterOrdinaryRule)
    {
        string atRule = block ? "@layer demo { #target { height: 2px; } }" : "@layer reset, base;";
        const string ordinaryRule = "#target { width: 1px; }";
        string css = afterOrdinaryRule ? $"{ordinaryRule}\n{atRule}" : $"{atRule}\n{ordinaryRule}";
        string source;
        string file;
        string cssFile = "";
        using var project = linked ? new TemporaryProject() : null;
        if (linked)
        {
            cssFile = project!.Write("styles/site.css", css);
            file = project.Write("page.html", "<link rel=\"stylesheet\" href=\"styles/site.css\"><div></div>");
            source = File.ReadAllText(file);
        }
        else
        {
            file = "inline-layer.html";
            source = $"<style>{css}</style><div></div>";
        }

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
        {
            if (linked) _ = HtmlUiCompiler.CompileWithRelativeCss(source, file, includeSourceMap: true, projectRoot: project!.Root);
            else _ = HtmlUiCompiler.Compile(source, file);
        })!;

        string expectedFile = linked ? cssFile : file;
        int atRuleOffset = css.IndexOf("@layer", StringComparison.Ordinal);
        string locatedText = linked ? css : source;
        int locatedOffset = linked ? atRuleOffset : source.IndexOf("@layer", StringComparison.Ordinal);
        int expectedLine = 1 + locatedText[..locatedOffset].Count(character => character == '\n');
        int lastLineBreak = locatedText.LastIndexOf('\n', Math.Max(0, locatedOffset - 1));
        int expectedColumn = locatedOffset - lastLineBreak;
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo((expectedFile, expectedLine, expectedColumn)));
        Assert.That(error.Message, Does.Contain("Unsupported CSS at-rule '@layer'."));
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
    public void Relative_pngs_are_embedded_once_for_root_and_partial_icons_before_loading()
    {
        using var project = new TemporaryProject();
        const string html = "<div><img id=\"image\" src=\"../assets/pixel.png\"><button id=\"root-button\" type=\"button\"><img src=\"../assets/pixel.png\" alt=\"\">Root</button><div id=\"card\" data-gubb-include=\"../parts/card.html\"></div></div>";
        string htmlPath = project.Write("forms/page.html", html);
        const string partial = "<div><button id=\"partial-button\" type=\"button\"><img src=\"../assets/pixel.png\" alt=\"\">Partial button</button><label id=\"partial-label\"><img src=\"../assets/pixel.png\" alt=\"\">Partial label</label></div>";
        string partialPath = project.Write("parts/card.html", partial);
        byte[] pngBytes = Convert.FromBase64String(RetainedPickerAndLayoutConformanceTests.OnePixelPng);
        string pngPath = Path.Combine(project.Root, "assets", "pixel.png");
        Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
        File.WriteAllBytes(pngPath, pngBytes);
        IReadOnlyList<RelativeImageInput>? imageInputsRead = null;

        var result = CompileRelative(htmlPath, project.Root, imageInputsRead: inputs => imageInputsRead = inputs);
        CompiledUiDescription decoded = RoundTrip(result.Description);

        Assert.That(result.HtmlPartials.Select(input => input.Path), Is.EqualTo(new[] { partialPath }));
        Assert.That(imageInputsRead, Has.Count.EqualTo(1));
        Assert.That(imageInputsRead![0].Path, Is.EqualTo(pngPath));
        Assert.That(imageInputsRead[0].Format, Is.EqualTo(RelativeImageFormat.Png));
        Assert.That(imageInputsRead[0].Payload, Is.EqualTo(RetainedPickerAndLayoutConformanceTests.OnePixelPng));
        Assert.That(imageInputsRead[0].SourceByteCount, Is.EqualTo(pngBytes.Length));
        Assert.That(StringProperty(Node(decoded, "image"), "png-base64"),
            Is.EqualTo(RetainedPickerAndLayoutConformanceTests.OnePixelPng));
        foreach (string id in new[] { "image", "root-button", "partial-button", "partial-label" })
        {
            string property = id == "image" ? "png-base64" : "icon-png";
            byte[] embeddedBytes = Convert.FromBase64String(StringProperty(Node(decoded, id), property));
            Assert.That(embeddedBytes, Is.EqualTo(pngBytes), $"{id} retains the independently supplied PNG bytes");
        }

        File.Delete(pngPath);
        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        Image image = prepared.Instance.Find<Image>("image")!;
        Button rootButton = prepared.Instance.Find<Button>("root-button")!;
        UiInstance partialScope = prepared.Instance.FindAll<UiInstance>("card").Single();
        Button partialButton = partialScope.Find<Button>("partial-button")!;
        Label partialLabel = partialScope.Find<Label>("partial-label")!;

        Assert.That((image.Source!.Width, image.Source!.Height), Is.EqualTo((1, 1)));
        Assert.That(rootButton.Caption, Is.EqualTo("Root"));
        Assert.That(rootButton.Icon, Is.TypeOf<Gubb.Assets.RasterImage>());
        Gubb.Assets.RasterImage rootIcon = (Gubb.Assets.RasterImage)rootButton.Icon!;
        Assert.That((rootIcon.Width, rootIcon.Height), Is.EqualTo((1, 1)));
        Assert.That(partialButton.Caption, Is.EqualTo("Partial button"));
        Assert.That(partialButton.Icon, Is.TypeOf<Gubb.Assets.RasterImage>());
        Gubb.Assets.RasterImage partialButtonIcon = (Gubb.Assets.RasterImage)partialButton.Icon!;
        Assert.That((partialButtonIcon.Width, partialButtonIcon.Height), Is.EqualTo((1, 1)));
        Assert.That(partialLabel.Text, Is.EqualTo("Partial label"));
        Assert.That(partialLabel.Icon, Is.TypeOf<Gubb.Assets.RasterImage>());
        Gubb.Assets.RasterImage partialLabelIcon = (Gubb.Assets.RasterImage)partialLabel.Icon!;
        Assert.That((partialLabelIcon.Width, partialLabelIcon.Height), Is.EqualTo((1, 1)));
    }

    [Test]
    public void Relative_png_root_escape_reports_source_before_reading_outside_file()
    {
        using var project = new TemporaryProject();
        string outsideName = Path.GetFileName(project.Root) + "-outside.png";
        string reference = "../../" + outsideName;
        string html = $"<div><label id=\"image\"><img src=\"{reference}\" alt=\"\">Outside</label></div>";
        string htmlPath = project.Write("forms/page.html", html);
        string outsidePath = Path.GetFullPath(Path.Combine(project.Root, "..", outsideName));
        Assert.That(File.Exists(outsidePath), Is.False);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => CompileRelative(htmlPath, project.Root))!;

        Assert.That((error.File, error.Line, error.Column),
            Is.EqualTo((htmlPath, 1, html.IndexOf(reference, StringComparison.Ordinal) + 1)));
        Assert.That(error.Message, Does.Contain("escapes the project root"));
        Assert.That(File.Exists(outsidePath), Is.False);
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
    public void Bound_partial_ids_must_differ_from_the_form_id_but_fields_are_local_to_each_placement()
    {
        using var project = new TemporaryProject();
        project.Write("address.html", """
            <div data-gubb-model="Samples.Address">
              <input id="postcode" type="text" data-gubb-bind-value="Postcode">
            </div>
            """);
        const string source = """
            <div id="form" data-gubb-model="Samples.Order">
              <div id="shipping" data-gubb-include="address.html" data-gubb-bind-model="Shipping"></div>
              <div id="billing" data-gubb-include="address.html" data-gubb-bind-model="Billing"></div>
            </div>
            """;
        string path = project.Write("order.html", source);
        HtmlBindingPlan? plan = null;
        var result = HtmlUiCompiler.CompileWithRelativeCss(source, path, includeSourceMap: false,
            projectRoot: project.Root, bindings: observed => plan = observed);
        using PreparedUi prepared = CompiledUiLoader.Prepare(result.Description);
        Assert.That(plan!.Partials.Select(partial => partial.RootId), Is.EqualTo(new[] { "shipping", "billing" }));
        foreach (var partial in plan.Partials)
        {
            UiInstance scope = prepared.Instance.FindAll<UiInstance>(partial.RootId).Single();
            Assert.That(scope.Find<TextBox>(partial.Declarations.Single().TargetId), Is.Not.Null);
        }

        string collision = source.Replace("id=\"billing\"", "id=\"form\"");
        var error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithRelativeCss(collision, path, includeSourceMap: false, projectRoot: project.Root))!;
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo((path, 3, 8)));
        Assert.That(error.Message, Does.Contain("duplicates the form root id"));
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
        int billingAttachStart = generated.IndexOf("private static void AttachPartial_billing(", StringComparison.Ordinal);
        Assert.That(billingAttachStart, Is.GreaterThanOrEqualTo(0));
        int billingAttachEnd = generated.IndexOf("\n    private static ", billingAttachStart + 1, StringComparison.Ordinal);
        Assert.That(billingAttachEnd, Is.GreaterThan(billingAttachStart));
        string billingAttach = generated[billingAttachStart..billingAttachEnd];
        Assert.That(billingAttach, Does.Contain("FindAll<global::Gubb.Ui.UiInstance>(\"billing\")"));
        Assert.That(billingAttach, Does.Contain("scope.Find<global::Gubb.Controls.TextBox>(\"street\")"));
        Assert.That(billingAttach, Does.Contain("UiBinding.BindTextOwned(target_1, model, \"Street\", m => m.Street, (m, v) => m.Street = v,"));
        Assert.That(billingAttach, Does.Not.Contain("state.SetPartial"));
        Assert.That(generated, Does.Contain("state.SetPartial(\"partial:billing\", model_1)"));
        Assert.That(generated, Does.Not.Contain("partialTarget_2_"));
        int captureIndex = generated.IndexOf("GeneratedBindingCapture.Capture(form, scopes_0[0]", StringComparison.Ordinal);
        int shippingModelIndex = generated.IndexOf("model_0 = model.ShippingAddress ??", StringComparison.Ordinal);
        int bindingScopeIndex = generated.IndexOf("__GubbEnsureBindingScope(form, scopes_0, scopeCapture_0", StringComparison.Ordinal);
        Assert.That(captureIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(shippingModelIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(bindingScopeIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(captureIndex, Is.LessThan(shippingModelIndex));
        Assert.That(bindingScopeIndex, Is.LessThan(shippingModelIndex));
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
        string htmlPath, string projectRoot, IReadOnlyDictionary<string, RelativeCssDraft>? drafts = null, bool requireDrafts = false,
        Action<IReadOnlyList<RelativeImageInput>>? imageInputsRead = null)
        => HtmlUiCompiler.CompileWithRelativeCss(File.ReadAllText(htmlPath), htmlPath, true,
            resolvedCssDrafts: drafts, requireResolvedCssDrafts: requireDrafts, projectRoot: projectRoot, imageInputsRead: imageInputsRead);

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
