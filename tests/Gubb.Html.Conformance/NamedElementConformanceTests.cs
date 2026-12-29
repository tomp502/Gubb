using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;
using Gubb.Themes;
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
            "<div gubb-template=\"true\"><label id=\"name\" bind-text=\"Name\"></label></div>",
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
        string htmlPath = project.Write("Form.html", "<div id=\"form\" gubb-model=\"Samples.Model\"><search-box id=\"search\"></search-box></div>");
        CompiledUiDescription template = HtmlUiCompiler.Compile(
            "<div gubb-template=\"true\"><button id=\"search-button\" gubb-action-click=\"Search\">Search</button></div>",
            "SearchBox.gubb", includeSourceMap: false);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileRelativeHtmlFile(htmlPath, "Form.html", includeSourceMap: true,
                projectRoot: project.Root, projectOutputs: ["SearchBox.gubb"],
                resolveAsset: (_, _) => ("Forms.SearchBox", template)))!;

        Assert.That(error.Message, Does.Contain("Compiled component actions require bind-search"));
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
            "<div id=\"form\"><div id=\"indicator\" gubb-component=\"example.indicator-button\"></div></div>");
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

    [Test]
    public void Named_stock_controls_reject_a_mismatched_end_tag_at_the_close_tag()
    {
        const string source = "<div><gubb-list-box id=\"choices\"></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.Compile(source, "list-box-close.html"))!;

        Assert.That(error.Message, Does.Contain("does not match open <gubb-list-box>"));
        Assert.That((error.File, error.Line, error.Column),
            Is.EqualTo(("list-box-close.html", 1, source.IndexOf("</div>", StringComparison.Ordinal) + 1)));
    }

    [Test]
    public void Stock_list_box_tags_round_trip_with_exclusive_type_css_and_layout()
    {
        const string html = """
            <style>
              ul { display: block; width: 11px; }
              gubb-list-box { display: block; width: 17px; }
              span { display: block; }
              gubb-list-box:nth-of-type(1) { width: 31px; }
              gubb-list-box:nth-of-type(2) { width: 37px; }
              .wide { height: 41px; }
              #second { height: 43px; }
            </style>
            <div>
              <ul id="ordinary"></ul>
              <gubb-list-box id="first" class="wide"></gubb-list-box>
              <span></span>
              <gubb-list-box id="second"></gubb-list-box>
            </div>
            """;
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(html, "stock-list-box.html");
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, compiled);
        stream.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(stream);

        Assert.That(decoded.Nodes.Single(node => node.Id == "ordinary").Tag, Is.EqualTo("ul"));
        Assert.That(decoded.Nodes.Where(node => node.Kind == "listbox").Select(node => node.Tag),
            Is.EqualTo(new[] { "gubb-list-box", "gubb-list-box" }));

        using PreparedUi prepared = CompiledUiLoader.Prepare(decoded);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        new StyleResolver().Update(root);

        UiElement ordinary = prepared.Instance.Find<UiElement>("ordinary")!;
        ListBox first = prepared.Instance.Find<ListBox>("first")!;
        ListBox second = prepared.Instance.Find<ListBox>("second")!;
        Assert.That(ordinary.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> ordinaryWidth), Is.True);
        Assert.That(first.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> firstWidth), Is.True);
        Assert.That(second.TryGetEffectiveStyle(LayoutProperties.Width, out EffectiveStyle<LayoutLength> secondWidth), Is.True);
        Assert.That(first.TryGetEffectiveStyle(LayoutProperties.Height, out EffectiveStyle<LayoutLength> firstHeight), Is.True);
        Assert.That(second.TryGetEffectiveStyle(LayoutProperties.Height, out EffectiveStyle<LayoutLength> secondHeight), Is.True);
        Assert.That((ordinaryWidth.Value, firstWidth.Value, secondWidth.Value),
            Is.EqualTo((LayoutLength.Pixels(11), LayoutLength.Pixels(31), LayoutLength.Pixels(37))));
        Assert.That((firstHeight.Value, secondHeight.Value),
            Is.EqualTo((LayoutLength.Pixels(41), LayoutLength.Pixels(43))));

        var layout = BlockLayout.Calculate(root, new LogicalBounds(0, 0, 200, 200));
        Assert.That(layout.TryGetBounds(ordinary, out _), Is.True);
        Assert.That(layout.TryGetBounds(first, out var firstBounds), Is.True);
        Assert.That(layout.TryGetBounds(second, out var secondBounds), Is.True);
        Assert.That(firstBounds.BorderBox.Y, Is.LessThan(secondBounds.BorderBox.Y));
    }

    [Test]
    public void Named_buttons_keep_split_layout_and_toggle_artwork()
    {
        var form = HtmlUiCompiler.Compile("""
            <div>
              <gubb-split-button id="save">Save</gubb-split-button>
              <gubb-toggle-button id="pin">Pin</gubb-toggle-button>
            </div>
            """, "buttons.html");
        using var prepared = CompiledUiLoader.Prepare(form);
        using var root = new UiRoot();
        root.AddChild(prepared.Instance);
        root.SetThemeStyleSheets([SuppliedThemes.GubbDarkModern]);
        new StyleResolver().Update(root);

        var save = prepared.Instance.GetControl<SplitButton>("save");
        Assert.That(save.TryGetEffectiveStyle(LayoutProperties.Display, out var display), Is.True);
        Assert.That(display.Value, Is.EqualTo(LayoutDisplay.Flex));

        var pin = prepared.Instance.GetControl<ToggleButton>("pin");
        Assert.That(pin.TryGetEffectiveStyle(StyleProperties.BackgroundImage, out var image), Is.True);
        Assert.That(image.Value, Is.Not.Null);
    }

    [Test]
    public void Compiled_stock_tags_reject_forged_kinds_and_menu_roles()
    {
        CompiledUiDescription wrongKind = new([
            new CompiledNodeDefinition("element", tag: "gubb-list-box")
        ]);
        CompiledUiDescription missingMenuRole = new([
            new CompiledNodeDefinition("element", tag: "gubb-menu-bar")
        ]);

        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, wrongKind));
        Assert.Throws<InvalidDataException>(() => CompiledUiCodec.Write(Stream.Null, missingMenuRole));
    }

    [Test]
    public void Reserved_stock_aliases_and_unknown_reserved_tags_fail_at_the_tag()
    {
        const string alias = "<div><gubb-list-box id=\"choices\" data-gubb-listbox=\"true\"></gubb-list-box></div>";
        HtmlCompilationException aliasError = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.Compile(alias, "reserved-alias.html"))!;
        Assert.That(aliasError.Message, Does.Contain("gubb-list-box").And.Contain("data-gubb-listbox"));
        Assert.That(aliasError.Message, Does.Contain("reserved-alias.html(1,"));

        const string unknown = "<div><gubb-not-a-control id=\"unknown\"></gubb-not-a-control></div>";
        HtmlCompilationException unknownError = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.Compile(unknown, "unknown-stock-tag.html"))!;
        Assert.That((unknownError.File, unknownError.Line), Is.EqualTo(("unknown-stock-tag.html", 1)));
        Assert.That(unknownError.Column, Is.EqualTo(unknown.IndexOf("<gubb-not-a-control", StringComparison.Ordinal) + 1));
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
