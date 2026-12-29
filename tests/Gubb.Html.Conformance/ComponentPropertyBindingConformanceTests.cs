using Gubb.Compilation;
using Gubb.Html;
using Gubb.Styling;
using Gubb.Xaml;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class ComponentPropertyBindingConformanceTests
{
    private const string ComponentType = "Gubb.Html.Conformance.ComponentDeclarationTests.LibraryControl";

    [Test]
    public void Xaml_wrapper_uses_literal_text_and_reports_the_source_of_invalid_content()
    {
        using var project = new TemporaryProject();
        string definition = project.Write("MessageBox.xaml", """
            <View xmlns="urn:gubb">
              <Panel>
                <Label Text="Message" TextFrom="heading"/>
                <Panel GubbContent="true"/>
              </Panel>
            </View>
            """);
        var wrapper = new FormWrapper(definition, CompileDefinition());
        var wrappers = new WrapperCatalogue([wrapper]);
        string path = project.Write("Host.xaml", """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <MessageBox x:Name="message"><Parameter Name="heading" Value=""/></MessageBox>
            </View>
            """);
        CompiledUiDescription description = CompileForm();
        using PreparedUi prepared = CompiledUiLoader.Prepare(description);
        Assert.That(description.Nodes.Single(node => node.Kind == "label").Content,
            Is.EqualTo(new[] { CompiledContent.TextRun("") }));

        string form = File.ReadAllText(path);
        File.WriteAllText(path, form.Replace("Value=\"\"", $"Value=\"{new string('a', 4097)}\"", StringComparison.Ordinal));
        var tooLong = Assert.Throws<HtmlCompilationException>(() => CompileForm())!;
        Assert.That(tooLong.Message, Does.Contain("4096").And.Contain("heading"));

        File.WriteAllText(path, """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <MessageBox x:Name="message">
                <TextBox x:Name="postcode" BindValue.Sideways="Postcode"/>
              </MessageBox>
            </View>
            """);
        var caller = Assert.Throws<HtmlCompilationException>(() => CompileForm())!;
        Assert.That((caller.File, caller.Line), Is.EqualTo((path, 3)));

        File.WriteAllText(definition, """
            <View xmlns="urn:gubb">
              <Panel><Panel GubbContent="true"><Label Text="Not empty"/></Panel></Panel>
            </View>
            """);
        var body = Assert.Throws<HtmlCompilationException>(() => CompileDefinition())!;
        Assert.That((body.File, body.Line), Is.EqualTo((definition, 2)));

        CompiledUiDescription CompileForm() => XamlUiCompiler.CompileRelativeXamlFile(path, path,
            includeSourceMap: true, projectRoot: project.Root, wrappers: wrappers).Description;

        CompiledUiDescription CompileDefinition() => XamlUiCompiler.CompileRelativeXamlFile(definition, definition,
            includeSourceMap: true, projectRoot: project.Root, wrapperDefinition: true).Description;
    }

    [Test]
    public void Wrapper_markers_are_local_to_definitions_and_collisions_name_both_sources()
    {
        using var project = new TemporaryProject();
        string path = project.Write("NoticePanel.html", """
            <div class="notice" style="padding: 8px">
              <label gubb-param="title">Welcome</label>
              <div gubb-content></div>
            </div>
            """);
        CompiledUiDescription description = HtmlUiCompiler.CompileRelativeHtmlFile(path, "NoticePanel.html",
            includeSourceMap: true, projectRoot: project.Root, wrapperDefinition: true).Description;
        var wrapper = new FormWrapper(path, description);
        var catalogue = new WrapperCatalogue([wrapper]);
        string form = project.Write("Form.html", """
            <div><notice-panel title="&lt;safe&gt;" class="urgent" style="padding: 2px"></notice-panel></div>
            """);
        var result = HtmlUiCompiler.CompileRelativeHtmlFile(form, "Form.html", includeSourceMap: true,
            projectRoot: project.Root, wrappers: catalogue).Description;
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, result);
        Assert.That(result.SourceMap!.Locations.Where(location =>
            location.Kind == CompiledSourceRecordKind.InlineDeclaration && location.OwnerIndex == 1)
            .Select(location => location.File), Is.Not.Empty.And.All.EqualTo(form));
        Assert.That(result.Nodes[1].Classes, Is.EqualTo(new[] { "notice", "urgent" }));
        Assert.That(result.Nodes[2].Content.Single(), Is.EqualTo(CompiledContent.TextRun("<safe>")));
        Assert.That(result.Nodes[3].Content, Is.Empty);

        var declarations = new GubbComponentDeclarations(
            [new("example.alert", "Example", "Example.Alert", [new("html", "notice-panel")], [])]);
        var collision = Assert.Throws<InvalidDataException>(() => new WrapperCatalogue([wrapper], declarations))!;
        Assert.That(collision.Message, Does.Contain("NoticePanel.html").And.Contain("example.alert"));
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(File.ReadAllText(path), path));

        project.Write("Form.html", "<div>\n<notice-panel wrong='Title'></notice-panel></div>");
        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileRelativeHtmlFile(
            form, "Form.html", includeSourceMap: true, projectRoot: project.Root, wrappers: catalogue))!;
        Assert.That(error.Message, Does.Contain("wrong"));
        Assert.That((error.File, error.Line), Is.EqualTo((form, 2)));
    }

    [Test]
    public void Wrapper_class_flags_reject_inherited_classes_at_the_binding_attribute()
    {
        using var project = new TemporaryProject();
        string htmlDefinition = project.Write("SettingsSection.html", "<div class='section'><div gubb-content></div></div>");
        var htmlWrapper = new FormWrapper(htmlDefinition, HtmlUiCompiler.CompileRelativeHtmlFile(htmlDefinition,
            htmlDefinition, includeSourceMap: true, projectRoot: project.Root, wrapperDefinition: true).Description);
        var htmlWrappers = new WrapperCatalogue([htmlWrapper]);
        const string html = "<div><settings-section id='account' bind-class.section='Active'></settings-section></div>";
        string htmlPath = project.Write("Form.html", html);

        HtmlCompilationException htmlError = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileRelativeHtmlFile(htmlPath, htmlPath, includeSourceMap: true,
                projectRoot: project.Root, wrappers: htmlWrappers))!;

        Assert.That(htmlError.Message, Does.Contain("account").And.Contain("section"));
        Assert.That(htmlError.Column, Is.EqualTo(html.IndexOf("bind-class.section", StringComparison.Ordinal) + 1));

        string xamlDefinition = project.Write("SettingsSection.xaml", "<View xmlns='urn:gubb'><Panel Class='section'><Panel GubbContent='true'/></Panel></View>");
        var xamlWrapper = new FormWrapper(xamlDefinition, XamlUiCompiler.CompileRelativeXamlFile(xamlDefinition,
            xamlDefinition, includeSourceMap: true, projectRoot: project.Root, wrapperDefinition: true).Description);
        var xamlWrappers = new WrapperCatalogue([xamlWrapper]);
        const string xaml = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><SettingsSection x:Name='account' BindClass.section='Active'/></View>";
        string xamlPath = project.Write("Form.xaml", xaml);

        HtmlCompilationException xamlError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(xamlPath, xamlPath, includeSourceMap: true,
                projectRoot: project.Root, wrappers: xamlWrappers))!;

        Assert.That(xamlError.Message, Does.Contain("account").And.Contain("section"));
        Assert.That(xamlError.Column, Is.EqualTo(xaml.IndexOf("BindClass.section", StringComparison.Ordinal) + 1));
    }

    [TestCase("<link rel='stylesheet' href='External.css'><div><div gubb-content></div></div>")]
    [TestCase("<div id='private'><div gubb-content></div></div>")]
    [TestCase("<div><div gubb-content>occupied</div></div>")]
    [TestCase("<div><span gubb-param='title'><span>Nested</span></span><div gubb-content></div></div>")]
    [TestCase("<div><notice-panel></notice-panel><div gubb-content></div></div>")]
    public void Wrapper_source_rejects_private_names_occupied_bodies_and_non_literal_content(string source)
    {
        using var project = new TemporaryProject();
        project.Write("External.css", ".panel { -gubb-button-artwork-image: url(icon.png); }");
        string path = project.Write("NoticePanel.html", source);
        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileRelativeHtmlFile(
            path, "NoticePanel.html", includeSourceMap: true, projectRoot: project.Root, wrapperDefinition: true))!;
        if (source.Contains("External.css"))
            Assert.That(error.Message, Does.Contain("cannot load an external image"));
        else
            Assert.That(error.File, Is.EqualTo(path));
    }

    [TestCase("section", "label")]
    [TestCase("div", "br")]
    public void Compiled_wrappers_reject_a_non_div_container_or_void_text_destination(string root, string target)
    {
        var description = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("element", id: FormWrapper.VisualId, tag: root, content: [CompiledContent.Child(2), CompiledContent.Child(3)]),
            new("element", id: FormWrapper.BodyId, tag: "div"),
            new("element", id: FormWrapper.ParameterId("title"), tag: target)
        ]);
        var error = Assert.Throws<InvalidDataException>(() => new FormWrapper("BadSection.gubb", description))!;
        Assert.That(error.Message, Does.Contain("BadSection.gubb"));
    }

    [Test]
    public void Form_wrapper_places_an_expander_and_literal_parameters_after_codec_validation()
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, CreateWrapperDescription());
        stream.Position = 0;
        var wrapper = new FormWrapper("Controls/Panel.gubb", CompiledUiCodec.Read(stream));
        Assert.That(wrapper.Accepts("title"), Is.True);
        Assert.That(wrapper.Accepts("subtitle"), Is.True);
        Assert.That(wrapper.Accepts("missing"), Is.False);
        Assert.That(wrapper.VisualKind, Is.EqualTo("expander"));

        var nodes = new List<CompiledNodeDefinition> { null! };
        nodes.Add(new("label", id: "caller-child", content: [CompiledContent.TextRun("child")]));
        var locations = new List<CompiledSourceLocation>();
        wrapper.Place(0, 1, "panel", ["caller", "shared"], [CustomStyle("--caller", "blue")],
            new Dictionary<string, string>
            {
                ["title"] = "<label bind-text='Value'> & raw",
                ["subtitle"] = "literal <input> text"
            }, nodes, locations,
            () =>
            {
                nodes.Add(null!);
                return nodes.Count - 1;
            }, _ => [CompiledContent.Child(1)]);

        Assert.That(nodes[0].Id, Is.EqualTo("panel"));
        Assert.That(nodes[0].Classes, Is.EqualTo(new[] { "root", "shared", "caller" }));
        Assert.That(nodes[0].InlineStyle.Select(style => style.Key), Is.EqualTo(new[] { "--root", "--caller" }));
        Assert.That(nodes[0].Properties.Single(property => property.Key == "caption").Value.Value,
            Is.EqualTo("<label bind-text='Value'> & raw"));
        Assert.That(nodes[0].Properties.Single(property => property.Key == "is-expanded").Value.Value, Is.True);
        Assert.That(nodes.Any(node => node?.Id == FormWrapper.BodyId || node?.Id == FormWrapper.ParameterId("subtitle")), Is.False);
        CompiledNodeDefinition body = nodes.Single(node => node?.Kind == "element" && node.Tag == "div");
        Assert.That(body.Classes, Is.EqualTo(new[] { "body" }));
        Assert.That(body.InlineStyle.Select(style => style.Key), Is.EqualTo(new[] { "--body" }));
        Assert.That(body.Content.OfType<CompiledContent.Node>().Single().Index, Is.EqualTo(1));
        CompiledNodeDefinition subtitle = nodes.Single(node => node.Kind == "label" && node.Id is null);
        Assert.That(subtitle.Content.Cast<CompiledContent.Text>().Single().Value, Is.EqualTo("literal <input> text"));
        Assert.That(locations.Where(location => location.Kind == CompiledSourceRecordKind.Node)
            .Select(location => location.OwnerIndex), Is.EqualTo(new[] { 2, 3 }));
        Assert.That(locations.Where(location => location.Kind == CompiledSourceRecordKind.InlineDeclaration)
            .Select(location => (location.OwnerIndex, location.ItemIndex)), Is.EqualTo(new[] { (0, 0), (2, 0) }));
    }

    [Test]
    public void Form_wrapper_rejects_a_repeated_body_and_an_ordinary_compiled_form()
    {
        var repeatedBody = new CompiledUiDescription(
        [
            new("element", content: [CompiledContent.Child(1)]),
            new("element", id: FormWrapper.VisualId, tag: "div", content: [CompiledContent.Child(2), CompiledContent.Child(3)]),
            new("element", id: FormWrapper.BodyId, tag: "div"),
            new("element", id: FormWrapper.BodyId, tag: "div")
        ]);
        InvalidDataException bodyError = Assert.Throws<InvalidDataException>(() =>
            new FormWrapper("Controls/Repeated.gubb", repeatedBody))!;
        Assert.That(bodyError.Message, Does.Contain("Controls/Repeated.gubb"));

        CompiledUiDescription ordinary = HtmlUiCompiler.Compile("<div><div id='section'></div></div>");
        var ordinaryError = Assert.Throws<InvalidDataException>(() => new FormWrapper("Form.gubb", ordinary))!;
        Assert.That(ordinaryError.Message, Does.Contain("Form.gubb"));
    }

    private static CompiledUiDescription CreateWrapperDescription() => new(
    [
        new("element", content: [CompiledContent.Child(1)]),
        new("expander", id: FormWrapper.ParameterId("title"), tag: "div", classes: ["root", "shared"],
            properties: [new("caption", CompiledValue.From("Settings")), new("is-expanded", CompiledValue.From(true))],
            inlineStyle: [CustomStyle("--root", "red")], content: [CompiledContent.Child(2), CompiledContent.Child(3)]),
        new("element", id: FormWrapper.BodyId, tag: "div", classes: ["body"],
            inlineStyle: [CustomStyle("--body", "green")]),
        new("label", id: FormWrapper.ParameterId("subtitle"), content: [CompiledContent.TextRun("Default")])
    ], [new CompiledStyleRule(Selector.Parse(".body"), [CustomStyle("--rule", "white")])], sourceMap: new CompiledSourceMap(
    [
        new(CompiledSourceRecordKind.Node, 1, 0, "Panel.gubb", 2, 3),
        new(CompiledSourceRecordKind.InlineDeclaration, 1, 0, "Panel.gubb", 2, 20),
        new(CompiledSourceRecordKind.Node, 2, 0, "Panel.gubb", 3, 5),
        new(CompiledSourceRecordKind.InlineDeclaration, 2, 0, "Panel.gubb", 3, 18),
        new(CompiledSourceRecordKind.Node, 3, 0, "Panel.gubb", 4, 5)
    ]));

    private static CompiledStyleValue CustomStyle(string key, string value) =>
        new(key, StyleKeyword.Value, CompiledValue.From(value), DeclarationKind: CompiledStyleDeclarationKind.CustomProperty);

    [Test]
    public void A_registered_body_keeps_labels_and_bindings_in_the_calling_form()
    {
        using var project = new TemporaryProject();
        string path = project.Write("Form.html", """
            <div id="form" gubb-model="Sample.Model">
              <settings-section id="account" caption="Account">
                <!-- The library supplies the heading. -->
                <label id="name-label" for="name">Name</label>
                <input id="name" bind-value="Name">
              </settings-section>
              <div id="editor" gubb-component="sample.section">
                <input id="width" bind-value="Width">
              </div>
            </div>
            """);
        var declarations = new GubbComponentDeclarations(
            [new("sample.section", "Example", "Example.SettingsSection", [new("html", "settings-section")], [])]);
        HtmlBindingPlan? plan = null;
        var result = HtmlUiCompiler.CompileRelativeHtmlFile(path, "Form.html", includeSourceMap: true,
            projectRoot: project.Root, bindings: value => plan = value, componentDeclarations: declarations);

        var nodes = result.Description.Nodes;
        var account = nodes.Single(node => node.Id == "account");
        Assert.That(account.Content.Cast<CompiledContent.Node>().Select(child => nodes[child.Index].Id),
            Is.EqualTo(new[] { "name-label", "name" }));
        Assert.That(plan!.Declarations.Select(item => item.TargetId), Is.EqualTo(new[] { "name", "width" }));
    }

    [Test]
    public void A_registered_component_rejects_loose_text_at_its_source()
    {
        const string source = """
            <div>
              <div id="section" gubb-component="sample.section">Enter your name</div>
            </div>
            """;

        var error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(source, "settings.html"))!;
        Assert.That(error.Message, Does.Contain("formatting whitespace"));
        Assert.That((error.File, error.Line), Is.EqualTo(("settings.html", 2)));
    }

    [Test]
    public void Html_component_properties_generate_one_way_and_descriptor_bindings()
    {
        using var project = new TemporaryProject();
        string path = project.Write("Form.html", "<div id=\"form\" gubb-model=\"Sample.Model\"><div id=\"control\" gubb-component=\"library-control\" bind-caption=\"Caption\" bind-value=\"Count\"></div></div>");
        HtmlBindingPlan? plan = null;

        var result = HtmlUiCompiler.CompileRelativeHtmlFile(path, "Form.html", includeSourceMap: true,
            projectRoot: project.Root, bindings: bindingPlan => plan = bindingPlan,
            componentDeclarations: Declarations());
        string generated = plan!.GenerateCSharp("Example.ComponentBindings");

        Assert.That(result.Description.Nodes.Single(node => node.Id == "control").Properties
            .Single(property => property.Key == "component-key").Value.Value, Is.EqualTo("sample.library-control"));
        Assert.That(generated, Does.Contain($"form.Find<global::{ComponentType}>(\"control\")"));
        Assert.That(generated, Does.Contain("UiBinding.BindOneWayOwned"));
        Assert.That(generated, Does.Contain(".Caption = v"));
        Assert.That(generated, Does.Contain("UiBinding.BindTwoWayOwned"));
        Assert.That(generated, Does.Contain($"global::{ComponentType}.ValueProperty"));
    }

    [Test]
    public void Html_visibility_is_inherited_even_when_the_component_declares_Visible()
    {
        using var project = new TemporaryProject();
        string path = project.Write("Form.html", "<div id=\"form\" gubb-model=\"Sample.Model\"><div id=\"control\" gubb-component=\"visibility-control\" bind-visible=\"Shown\"></div></div>");
        HtmlBindingPlan? plan = null;
        var declarations = new GubbComponentDeclarations(
        [new("sample.visibility-control", "Example", ComponentType, [], [new("Visible", "VisibilityProperty")])]);

        var (description, _, _) = HtmlUiCompiler.CompileRelativeHtmlFile(path, "Form.html", includeSourceMap: true,
            projectRoot: project.Root, bindings: bindingPlan => plan = bindingPlan,
            componentDeclarations: declarations);
        string generated = plan!.GenerateCSharp("Example.ComponentBindings");

        Assert.That(plan.Declarations.Single().TargetKind, Is.EqualTo("visible"));
        Assert.That(generated, Does.Contain("BindVisibleOwned"));
        Assert.That(generated, Does.Not.Contain("VisibilityProperty"));

        var imported = ImportCard(description, plan, declarations);
        Assert.That(imported.Declarations.Single().TargetKind, Is.EqualTo("visible"));
    }

    private static HtmlBindingPlan ImportCard(CompiledUiDescription description, HtmlBindingPlan plan,
        GubbComponentDeclarations declarations)
    {
        byte[] bytes = CardBuildData.Encode(description, plan, "Example.CardView");
        using var stream = new MemoryStream(bytes);
        var (decoded, data) = CardBuildData.Read(stream);
        return data!.Validate(decoded, "Card.gubb", declarations);
    }

    [Test]
    public void Button_bindings_reject_toggle_buttons_but_accept_button_inputs()
    {
        HtmlBindingPlan? plan = null;
        const string input = "<div id=\"form\" gubb-model=\"Samples.Model\"><input id=\"save\" type=\"button\" bind-caption=\"SaveCaption\" bind-command=\"SaveCommand\" /></div>";
        HtmlBindingPlan? inputPlan = null;
        _ = HtmlUiCompiler.CompileWithBindings(input, "Input.html", includeSourceMap: false,
            bindings: value => inputPlan = value);
        Assert.That(inputPlan!.Declarations.Select(item => item.TargetKind), Is.EqualTo(new[] { "button-caption", "button-command" }));

        const string toggle = "<div id=\"form\" gubb-model=\"Samples.Model\"><gubb-toggle-button id=\"save\" bind-command=\"SaveCommand\">Save</gubb-toggle-button></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(toggle, "Toggle.html", includeSourceMap: true, bindings: value => plan = value))!;

        Assert.That(error.Message, Does.Contain("binding declaration is unsupported for this element or property"));
        Assert.That(error.Message, Does.Contain("Toggle.html(1,"));
    }

    [Test]
    public void Component_inherited_enabled_binding_uses_the_stock_route_without_a_declaration()
    {
        const string html = "<div id=\"form\" gubb-model=\"Sample.Model\"><div id=\"control\" gubb-component=\"example.rating\" bind-is-enabled=\"CanEdit\"></div></div>";
        HtmlBindingPlan? plan = null;
        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings(html, "Form.html", includeSourceMap: false,
            bindings: value => plan = value);

        Assert.That(description.Nodes.Single(node => node.Id == "control").Properties
            .Single(property => property.Key == "component-key").Value.Value, Is.EqualTo("example.rating"));
        Assert.That(plan!.Declarations.Single().TargetKind, Is.EqualTo("enabled"));

        FormBuildResult result = new([], new FormBindings("Sample.Model", new("Form.html", 1, 1),
            [new("control", "enabled", "CanEdit", "one-way", new("Form.html", 1, 65))]));
        HtmlBindingPlan externalPlan = result.ValidateAndCreateBindingPlan(description)!;
        Assert.That(externalPlan.Declarations.Single().TargetKind, Is.EqualTo("enabled"));

        using var project = new TemporaryProject();
        string xamlPath = project.Write("Form.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Component x:Name='control' Key='example.rating' BindIsEnabled='CanEdit'/></View>");
        HtmlBindingPlan? xamlPlan = null;
        _ = XamlUiCompiler.CompileRelativeXamlFile(xamlPath, "Form.xaml", includeSourceMap: false,
            projectRoot: project.Root, bindings: value => xamlPlan = value);
        Assert.That(xamlPlan!.Declarations.Single().TargetKind, Is.EqualTo("enabled"));

        const string duplicate = "<div id=\"form\" gubb-model=\"Sample.Model\"><div id=\"control\" gubb-component=\"example.rating\" bind-enabled=\"First\" bind-is-enabled=\"Second\"></div></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(
            duplicate, "Duplicate.html", includeSourceMap: true, bindings: null))!;
        Assert.That(error.Message, Does.Contain("both bind 'enabled'"));
    }

    [TestCase("Enabled")]
    [TestCase("IsEnabled")]
    [TestCase("isEnabled")]
    public void Template_exports_cannot_normalise_to_the_inherited_enabled_slot(string exportName)
    {
        string source = $"<div gubb-template=\"true\"><button id=\"action\" gubb-action-click=\"{exportName}\">Run</button></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "Template.html", includeSourceMap: true, bindings: null))!;

        Assert.That(error.Message, Does.Contain("conflicts with the inherited enabled binding"));
        Assert.That(error.Message, Does.Contain("Rename the export"));
        Assert.That(error.Message, Does.Contain("Template.html(1,"));
    }

    [Test]
    public void Compiled_template_fields_reject_duplicate_text_bindings()
    {
        const string source = "<div gubb-template=\"true\"><label id=\"name\" bind-text=\"Name\" bind-text.one-way=\"Name\"></label></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "Template.html", includeSourceMap: true, bindings: null))!;

        Assert.That(error.Message, Does.Contain("both bind 'text'"));
        Assert.That(error.Column, Is.EqualTo(source.IndexOf("bind-text.one-way", StringComparison.Ordinal) + 1));
    }

    [TestCase("Enabled")]
    [TestCase("IsEnabled")]
    public void Compiled_template_inputs_reject_enabled_exports_at_the_shared_boundary(string exportName)
    {
        CompiledUiDescription host = CreateComponentResourceHost();
        var source = new FormSourceLocation("External.form.json", 1, 1);
        var result = new FormBuildResult([], new FormBindings("Sample.Model", source,
            [new("control", "enabled", "CanRun", "one-way", source)]));

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            result.ValidateAndCreateBindingPlan(host, resolveComponentResource: _ => CreateActionComponent(exportName)))!;

        Assert.That(error.Message, Does.Contain("conflicts with the inherited enabled binding"));
        Assert.That(error.Message, Does.Contain("Rename the export"));
    }

    [Test]
    public void External_form_can_bind_enabled_and_a_separate_exported_action()
    {
        CompiledUiDescription singleHost = CreateComponentResourceHost();
        var source = new FormSourceLocation("External.form.json", 1, 1);
        var existingBindings = new FormBuildResult([], new FormBindings("Sample.Model", source,
            [new("control", "enabled", "CanRun", "one-way", source),
             new("control", "save", "SaveCommand", "one-way", source)]));

        HtmlBindingPlan existingPlan = existingBindings.ValidateAndCreateBindingPlan(singleHost,
            resolveComponentResource: _ => CreateActionComponent("Save"))!;

        Assert.That(existingPlan.Declarations.Select(declaration => declaration.TargetKind),
            Is.EqualTo(new[] { "enabled", "button-command" }));

        CompiledUiDescription host = CreateSiblingActionComponentResourceHost();
        CompiledUiDescription component = CreateActionComponent("Save");
        var firstPlacementSource = new FormSourceLocation("FirstPlacement.form.json", 2, 3);
        var secondPlacementSource = new FormSourceLocation("SecondPlacement.form.json", 4, 5);
        CompiledUiDescription? Resolve(string resourceName) => resourceName == "Example.Action.gubb" ? component : null;

        InvalidDataException missingWithoutBindingData = Assert.Throws<InvalidDataException>(() =>
            new FormBuildResult([]).ValidateAndCreateBindingPlan(host, resolveComponentResource: Resolve))!;
        Assert.That(missingWithoutBindingData.Message, Does.Contain("target 'control'"));

        var noDeclarations = new FormBuildResult([], new FormBindings("Sample.Model", source, []));
        HtmlCompilationException missingWithoutDeclarations = Assert.Throws<HtmlCompilationException>(() =>
            noDeclarations.ValidateAndCreateBindingPlan(host, resolveComponentResource: Resolve))!;
        Assert.That(missingWithoutDeclarations.Message, Does.Contain("External.form.json(1,1)"));
        Assert.That(missingWithoutDeclarations.Message, Does.Contain("target 'control'"));

        FormBindingPlacement secondAction = ActionPlacement("secondScope", secondPlacementSource);
        var oneWiredSibling = new FormBuildResult([], new FormBindings("Sample.Model", source,
            [new("status", "text", "Status", "one-way", source)])
        {
            Placements = [ActionPlacement("firstScope", firstPlacementSource, bindAction: false), secondAction]
        });
        HtmlCompilationException missingBesideWiredSibling = Assert.Throws<HtmlCompilationException>(() =>
            oneWiredSibling.ValidateAndCreateBindingPlan(host, resolveComponentResource: Resolve))!;
        Assert.That(missingBesideWiredSibling.Message, Does.Contain("FirstPlacement.form.json(2,3)"));
        Assert.That(missingBesideWiredSibling.Message, Does.Contain("target 'control'"));

        var firstWiredSibling = new FormBuildResult([], new FormBindings("Sample.Model", source,
            [new("status", "text", "Status", "one-way", source)])
        {
            Placements = [ActionPlacement("firstScope", firstPlacementSource),
                ActionPlacement("secondScope", secondPlacementSource, bindAction: false)]
        });
        HtmlCompilationException missingAtSecondSibling = Assert.Throws<HtmlCompilationException>(() =>
            firstWiredSibling.ValidateAndCreateBindingPlan(host, resolveComponentResource: Resolve))!;
        Assert.That(missingAtSecondSibling.Message, Does.Contain("SecondPlacement.form.json(4,5)"));
        Assert.That(missingAtSecondSibling.Message, Does.Contain("target 'control'"));

        var bothActionsWired = new FormBuildResult([], new FormBindings("Sample.Model", source,
            [new("status", "text", "Status", "one-way", source)])
        {
            Placements = [ActionPlacement("firstScope", firstPlacementSource), secondAction]
        });
        HtmlBindingPlan plan = bothActionsWired.ValidateAndCreateBindingPlan(host, resolveComponentResource: Resolve)!;

        Assert.That(plan.Declarations.Select(declaration => declaration.TargetId), Is.EqualTo(new[] { "status" }));
        Assert.That(plan.Partials.SelectMany(partial => partial.Declarations)
            .Select(declaration => (declaration.TargetId, declaration.TargetKind)),
            Is.EqualTo(new[] { ("control", "button-command"), ("control", "button-command") }));
    }

    private static FormBindingPlacement ActionPlacement(string instanceId, FormSourceLocation source, bool bindAction = true) =>
        new(instanceId, instanceId + "Model", source, "Sample.Model", source,
            bindAction ? [new("control", "save", "SaveCommand", "one-way", source)] : []);

    private static CompiledUiDescription CreateSiblingActionComponentResourceHost() => new(
    [
        new CompiledNodeDefinition("element", id: "form", tag: "div", content:
            [CompiledContent.Child(1), CompiledContent.Child(2), CompiledContent.Child(4)]),
        new CompiledNodeDefinition("label", id: "status", tag: "label", content: [CompiledContent.TextRun("Ready")]),
        new CompiledNodeDefinition("element", id: "firstScope", tag: "div", content: [CompiledContent.Child(3)], isInstanceBoundary: true),
        new CompiledNodeDefinition("element", id: "control", properties:
            [new("component-resource", CompiledValue.From("Example.Action.gubb"))]),
        new CompiledNodeDefinition("element", id: "secondScope", tag: "div", content: [CompiledContent.Child(5)], isInstanceBoundary: true),
        new CompiledNodeDefinition("element", id: "control", properties:
            [new("component-resource", CompiledValue.From("Example.Action.gubb"))])
    ]);

    private static CompiledUiDescription CreateActionComponent(string actionName) => new(
    [
        new CompiledNodeDefinition("element", id: "root", tag: "div", content: [CompiledContent.Child(1)]),
        new CompiledNodeDefinition("button", id: "action", properties:
            [new("component-action-click", CompiledValue.From(actionName))])
    ]);

    private static CompiledUiDescription CreateComponentResourceHost() => new(
    [
        new CompiledNodeDefinition("element", id: "form", tag: "div", content: [CompiledContent.Child(1)]),
        new CompiledNodeDefinition("element", id: "control", properties:
            [new("component-resource", CompiledValue.From("Example.Action.gubb"))])
    ]);

    [Test]
    public void Xaml_component_key_and_named_elements_share_component_binding_emission()
    {
        using var project = new TemporaryProject();
        const string source = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Component x:Name='control' Key='library-control' BindCaption='Caption' BindValue='Count'/></View>";
        string path = project.Write("Form.xaml", source);
        HtmlBindingPlan? plan = null;

        var result = XamlUiCompiler.CompileRelativeXamlFile(path, "Form.xaml", includeSourceMap: true,
            projectRoot: project.Root, bindings: bindingPlan => plan = bindingPlan,
            componentDeclarations: Declarations());

        Assert.That(result.Description.Nodes.Single(node => node.Id == "control").Properties
            .Single(property => property.Key == "component-key").Value.Value, Is.EqualTo("sample.library-control"));
        Assert.That(plan!.GenerateCSharp("Example.XamlComponentBindings"), Does.Contain($"global::{ComponentType}.ValueProperty"));
    }

    [Test]
    public void Xaml_visible_binding_uses_the_existing_owned_hide_and_preserves_component_properties()
    {
        using var project = new TemporaryProject();
        string path = project.Write("Form.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Label x:Name='status' BindVisible='Shown'/><ScrollPanel x:Name='pane' ViewportHeight='120' BindVisible.OneWay='Shown'><Label x:Name='inside'/></ScrollPanel><Component x:Name='control' Key='library-control' BindVisible='Shown'/><Component x:Name='declared' Key='visibility-control' BindVisible='Shown'/></View>");
        HtmlBindingPlan? plan = null;
        var declarations = new GubbComponentDeclarations(
        [
            new("sample.library-control", "Example", ComponentType, [], [new("Caption", null)]),
            new("sample.visibility-control", "Example", ComponentType, [], [new("Visible", "VisibilityProperty")])
        ]);

        var (description, _, _) = XamlUiCompiler.CompileRelativeXamlFile(path, "Form.xaml", includeSourceMap: true,
            projectRoot: project.Root, bindings: bindingPlan => plan = bindingPlan,
            componentDeclarations: declarations);

        Assert.That(plan!.Declarations.Select(binding => (binding.TargetId, binding.TargetKind, binding.PropertyName, binding.Mode)),
            Is.EqualTo(new[]
            {
                ("status", "visible", "Shown", "one-way"),
                ("pane", "visible", "Shown", "one-way"),
                ("control", "visible", "Shown", "one-way"),
                ("declared", "component-property", "Shown", "two-way")
            }));
        string generated = plan.GenerateCSharp("Example.XamlVisibilityBindings");
        Assert.That(generated, Does.Contain("UiBinding.BindVisibleOwned"));
        Assert.That(generated, Does.Contain("VisibilityProperty"));

        var imported = ImportCard(description, plan, declarations);
        Assert.That(imported.Declarations.Select(binding => (binding.TargetKind, binding.Mode)),
            Is.EqualTo(plan.Declarations.Select(binding => (binding.TargetKind, binding.Mode))));

        const string twoWaySource = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Label x:Name='status' BindVisible.TwoWay='Shown'/></View>";
        string twoWay = project.Write("TwoWay.xaml", twoWaySource);
        HtmlCompilationException modeError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(twoWay, "TwoWay.xaml", includeSourceMap: true, projectRoot: project.Root))!;
        Assert.That(modeError.Message, Does.Contain("does not support BindVisible.TwoWay in two-way mode"));
        Assert.That(modeError.Column, Is.EqualTo(twoWaySource.IndexOf("BindVisible.TwoWay", StringComparison.Ordinal) + 1));

        var readOnlyVisible = new GubbComponentDeclarations(
        [new("sample.readonly-visible", "Example", ComponentType, [], [new("Visible", null)])]);
        const string componentModeSource = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Component x:Name='control' Key='readonly-visible' BindVisible.TwoWay='Shown'/></View>";
        string componentModePath = project.Write("ComponentMode.xaml", componentModeSource);
        HtmlCompilationException componentModeError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(componentModePath, "ComponentMode.xaml", includeSourceMap: true,
                projectRoot: project.Root, componentDeclarations: readOnlyVisible))!;
        Assert.That(componentModeError.Message, Does.Contain("has no two-way binding descriptor"));
        Assert.That(componentModeError.Column, Is.EqualTo(componentModeSource.IndexOf("BindVisible.TwoWay", StringComparison.Ordinal) + 1));

        const string missingNameSource = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Label BindVisible='Shown'/></View>";
        string missingName = project.Write("MissingName.xaml", missingNameSource);
        HtmlCompilationException nameError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(missingName, "MissingName.xaml", includeSourceMap: true, projectRoot: project.Root))!;
        Assert.That(nameError.Message, Does.Contain("requires x:Name"));

        string missingScope = project.Write("MissingScope.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form'><Label x:Name='status' BindVisible='Shown'/></View>");
        HtmlCompilationException scopeError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(missingScope, "MissingScope.xaml", includeSourceMap: true, projectRoot: project.Root))!;
        Assert.That(scopeError.Message, Does.Contain("Bindings require Model"));

        string unregisteredPath = project.Write("Unregistered.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Component x:Name='control' Key='example.unregistered' BindVisible='Shown'/></View>");
        HtmlBindingPlan? unregisteredPlan = null;
        _ = XamlUiCompiler.CompileRelativeXamlFile(unregisteredPath, "Unregistered.xaml", includeSourceMap: false,
            projectRoot: project.Root, bindings: bindingPlan => unregisteredPlan = bindingPlan);
        Assert.That(unregisteredPlan!.Declarations.Single().TargetKind, Is.EqualTo("visible"));

        CompiledUiDescription asset = new(
        [
            new CompiledNodeDefinition("element", id: "private-root", tag: "div", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("textbox", id: "private-value", properties:
                [new("component-property-value", CompiledValue.From("Visible"))])
        ]);
        string exportedPath = project.Write("Exported.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Sample.Model'><Component x:Name='control' Source='VisibleControl.gubb' BindVisible='Shown'/></View>");
        HtmlBindingPlan? exportedPlan = null;
        _ = XamlUiCompiler.CompileRelativeXamlFile(exportedPath, "Exported.xaml", includeSourceMap: false,
            projectRoot: project.Root, bindings: bindingPlan => exportedPlan = bindingPlan,
            resolveAsset: (_, _) => ("Example.VisibleControl", asset));
        Assert.That(exportedPlan!.Declarations.Single().TargetKind, Is.EqualTo("textbox"));
        Assert.That(exportedPlan.Declarations.Single().Export?.Name, Is.EqualTo("Visible"));
    }

    [TestCase("BindValue.TwoWay", "declared more than once")]
    [TestCase("BindValue.Both", "Invalid binding direction")]
    [TestCase("BindMode", "not supported")]
    public void Xaml_reports_the_offending_binding_in_the_callers_file(string attribute, string reason)
    {
        using var project = new TemporaryProject();
        string source = $"""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Sample.Model">
              <TextBox x:Name="name" BindValue="Name" {attribute}="Other"/>
            </View>
            """;
        string path = project.Write("Form.xaml", source);
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(path, "Form.xaml", includeSourceMap: true,
                projectRoot: project.Root))!;

        Assert.That(error.Message, Does.Contain(reason));
        Assert.That((error.File, error.Line), Is.EqualTo((path, 2)));
        Assert.That(error.Column, Is.EqualTo(source.Split('\n')[1].IndexOf(attribute, StringComparison.Ordinal) + 1));
    }

    [Test]
    public void Xaml_resolves_exported_properties_with_the_same_prefix_and_an_explicit_action_direction()
    {
        using var project = new TemporaryProject();
        string path = project.Write("Display.xaml", """
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="view" Model="Sample.Model">
              <Component x:Name="control" Source="Display.gubb"
                         BindDisplay="Name" BindDisplayMode.TwoWay="Mode" BindApply.OneWay="Save"/>
            </View>
            """);
        CompiledUiDescription asset = new(
        [
            new CompiledNodeDefinition("element", id: "display", tag: "div"),
            new CompiledNodeDefinition("textbox", id: "name", properties: [new("component-property-value", CompiledValue.From("Display"))]),
            new CompiledNodeDefinition("textbox", id: "mode", properties: [new("component-property-value", CompiledValue.From("DisplayMode"))]),
            new CompiledNodeDefinition("button", id: "confirm", properties: [new("component-action-click", CompiledValue.From("Apply"))])
        ]);
        HtmlBindingPlan? plan = null;
        XamlUiCompiler.CompileRelativeXamlFile(path, "Display.xaml", includeSourceMap: false,
            projectRoot: project.Root, bindings: value => plan = value, resolveAsset: (_, _) => ("Example.Display", asset));
        Assert.That(plan!.Declarations.Select(binding => (binding.Export?.TargetId, binding.PropertyName, binding.Mode)),
            Is.EqualTo(new[] { ("name", "Name", "two-way"), ("mode", "Mode", "two-way"), ("confirm", "Save", "one-way") }));
    }

    [Test]
    public void Xaml_component_source_resolves_a_compiled_asset_without_importing_its_private_ids()
    {
        using var project = new TemporaryProject();
        string path = project.Write("Form.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Example.SearchModel'><Component x:Name='search' Source='SearchBox.gubb' BindText='Query' BindSearch='SearchCommand' BindIsEnabled='CanSearch'/></View>");
        CompiledUiDescription asset = new(
        [
            new CompiledNodeDefinition("element", id: "private-root", tag: "div"),
            new CompiledNodeDefinition("textbox", id: "private-query", properties: [new("component-property-value", CompiledValue.From("Text"))]),
            new CompiledNodeDefinition("button", id: "search-button", properties: [new("component-action-click", CompiledValue.From("Search"))])
        ]);
        var resolutions = new List<(string File, string Reference)>();
        HtmlBindingPlan? plan = null;

        CompiledUiDescription result = XamlUiCompiler.CompileRelativeXamlFile(path, "Form.xaml", includeSourceMap: false,
            projectRoot: project.Root, bindings: value => plan = value, resolveAsset: (file, reference) =>
            {
                resolutions.Add((file, reference));
                return ("Example.SearchBox", asset);
            }).Description;

        CompiledNodeDefinition component = result.Nodes.Single(node => node.Id == "search");
        Assert.That(component.Kind, Is.EqualTo("element"));
        Assert.That(component.Properties.Single(property => property.Key == "component-resource").Value.Value,
            Is.EqualTo("Example.SearchBox"));
        Assert.That(result.Nodes.Any(node => node.Id == "private-query"), Is.False);
        Assert.That(resolutions, Is.EqualTo(new[] { (Path.GetFullPath(path), "SearchBox.gubb") }));
        Assert.That(plan!.Declarations.Select(declaration => (declaration.TargetKind, declaration.PropertyName, declaration.Mode,
                declaration.Export?.Name, declaration.Export?.TargetId)),
            Is.EqualTo(new[] { ("textbox", "Query", "two-way", "Text", "private-query"),
                ("button-command", "SearchCommand", "one-way", "Search", "search-button"),
                ("enabled", "CanSearch", "one-way", null, null) }));
        string generated = plan.GenerateCSharp("Example.SearchBindings");
        Assert.That(generated, Does.Contain("Find<global::Gubb.Controls.TextBox>(\"private-query\")"));
        Assert.That(generated, Does.Contain("Find<global::Gubb.Controls.Button>(\"search-button\")"));

        string conflict = project.Write("Conflict.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><Component x:Name='search' Key='example.search' Source='SearchBox.gubb'/></View>");
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(conflict, "Conflict.xaml", includeSourceMap: false,
                projectRoot: project.Root, resolveAsset: (_, _) => ("Example.SearchBox", asset)))!;
        Assert.That(error.Message, Does.Contain("exactly one of Key or Source"));

        string defaultMode = project.Write("DefaultMode.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Example.SearchModel'><Component x:Name='search' Source='SearchBox.gubb' BindText.Default='Query' BindSearch='SearchCommand'/></View>");
        HtmlCompilationException modeError = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(defaultMode, "DefaultMode.xaml", includeSourceMap: false,
                projectRoot: project.Root, resolveAsset: (_, _) => ("Example.SearchBox", asset)))!;
        Assert.That(modeError.Message, Does.Contain("Invalid binding direction"));
    }

    [Test]
    public void Xaml_unique_and_prefixed_component_names_resolve_to_declared_keys()
    {
        using var project = new TemporaryProject();
        const string source = "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' xmlns:acme='urn:gubb:acme' x:Name='form'><StarScore x:Name='plain'/><acme:Rating x:Name='qualified'/><Rating x:Name='builtin'/></View>";
        string path = project.Write("Names.xaml", source);

        var result = XamlUiCompiler.CompileRelativeXamlFile(path, "Names.xaml", includeSourceMap: false,
            projectRoot: project.Root, componentDeclarations: new GubbComponentDeclarations(
            [
                new("example.star-score", "Example", ComponentType, [], []),
                new("acme.rating", "Acme", ComponentType, [], [])
            ]));

        Assert.That(result.Description.Nodes.Where(node => node.Kind == "component")
            .Select(node => node.Properties.Single(property => property.Key == "component-key").Value.Value),
            Is.EqualTo(new object?[] { "example.star-score", "acme.rating" }));
        Assert.That(result.Description.Nodes.Single(node => node.Id == "builtin").Kind, Is.EqualTo("rating"));
    }

    [Test]
    public void Xaml_component_alias_suppresses_its_previous_short_element_name()
    {
        using var project = new TemporaryProject();
        var declarations = new GubbComponentDeclarations(
        [new("sample.library-control", "Example", ComponentType, [new("xaml", "LibraryControl")], [])])
            .ApplyAliases([new ComponentMarkupAlias("sample.library-control", "xaml", "RenamedControl")]);
        string path = project.Write("Alias.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form'><RenamedControl x:Name='renamed'/></View>");

        var result = XamlUiCompiler.CompileRelativeXamlFile(path, "Alias.xaml", includeSourceMap: false,
            projectRoot: project.Root, componentDeclarations: declarations);

        Assert.That(result.Description.Nodes.Single(node => node.Id == "renamed").Kind, Is.EqualTo("component"));

        string oldNamePath = project.Write("OldAlias.xaml", "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form'><LibraryControl x:Name='old'/></View>");
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            XamlUiCompiler.CompileRelativeXamlFile(oldNamePath, "OldAlias.xaml", includeSourceMap: false,
                projectRoot: project.Root, componentDeclarations: declarations))!;
        Assert.That(error.Message, Does.Contain("No declared XAML component matches element 'LibraryControl'"));
    }

    [TestCase("bind-missing=\"Caption\"", "does not declare bindable property 'missing'")]
    [TestCase("bind-caption.two-way=\"Caption\"", "has no two-way binding descriptor")]
    public void Html_component_bindings_reject_unknown_properties_and_directions(string declaration, string diagnostic)
    {
        using var project = new TemporaryProject();
        string source = $"<div id=\"form\" gubb-model=\"Sample.Model\"><div id=\"control\" gubb-component=\"sample.library-control\" {declaration}></div></div>";
        string path = project.Write("Invalid.html", source);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileRelativeHtmlFile(path, "Invalid.html", includeSourceMap: true,
                projectRoot: project.Root, componentDeclarations: Declarations()))!;

        Assert.That(error.Message, Does.Contain(diagnostic));
        Assert.That(error.Message, Does.Contain("Invalid.html(1,"));
    }

    [Test]
    public void Html_component_aliases_cannot_write_one_property_twice()
    {
        using var project = new TemporaryProject();
        const string source = "<div id=\"form\" gubb-model=\"Sample.Model\"><div id=\"control\" gubb-component=\"sample.library-control\" bind-enabled=\"First\" bind-is-enabled=\"Second\"></div></div>";
        string path = project.Write("Duplicate.html", source);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileRelativeHtmlFile(path, "Duplicate.html", includeSourceMap: true,
                projectRoot: project.Root, componentDeclarations: Declarations()))!;

        Assert.That(error.Message, Does.Contain("both bind 'enabled'"));
        Assert.That(error.Message, Does.Contain("Duplicate.html(1,"));
    }

    [Test]
    public void External_form_build_result_resolves_component_properties_from_supplied_declarations()
    {
        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings(
            "<div id=\"form\" gubb-model=\"Sample.Model\"><div id=\"control\" gubb-component=\"sample.library-control\"></div></div>",
            "Form.html", includeSourceMap: false, bindings: null);
        var source = new FormSourceLocation("Form.html", 1, 70);
        var result = new FormBuildResult([], new FormBindings("Sample.Model", source,
        [new("control", "value", "Count", "two-way", source)]));
        GubbComponentDeclarations declarations = Declarations();

        result.Validate(description, declarations);
        using var stream = new MemoryStream();
        result.Write(stream, description, declarations);

        Assert.That(stream.Length, Is.GreaterThan(0));
        Assert.That(System.Text.Encoding.UTF8.GetString(stream.ToArray()), Does.Not.Contain(ComponentType));
        HtmlBindingPlan plan = result.ValidateAndCreateBindingPlan(description, componentDeclarations: declarations)!;
        Assert.That(plan.GenerateCSharp("Example.ExternalBindings"), Does.Contain($"global::{ComponentType}.ValueProperty"));
    }

    private static GubbComponentDeclarations Declarations() => new(
    [
        new("sample.library-control", "Example", ComponentType, [],
        [
            new("Caption", null),
            new("Value", "ValueProperty"),
            new("IsEnabled", null)
        ])
    ]);

    private sealed class TemporaryProject : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-component-bindings-");
        internal string Root => directory.FullName;

        internal string Write(string name, string contents)
        {
            string path = Path.Combine(Root, name);
            File.WriteAllText(path, contents);
            return path;
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
