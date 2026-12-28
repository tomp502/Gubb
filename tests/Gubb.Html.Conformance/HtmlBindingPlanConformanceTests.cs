using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class HtmlBindingPlanConformanceTests
{
    private const string Sample = """
        <div id="form" data-gubb-model="Samples.FormModel">
          <label id="caption" data-gubb-bind-text="Title">Title</label>
          <input id="name" type="text" data-gubb-bind-value="Name" data-gubb-bind-mode="two-way" />
          <input id="active" type="checkbox" data-gubb-bind-checked="Active" data-gubb-bind-mode="two-way" />
          <input id="amount" type="range" data-gubb-bind-value="Amount" data-gubb-bind-mode="two-way" />
        </div>
        """;

    [Test]
    public void Public_build_result_round_trips_and_uses_the_compiled_root_for_binding_validation()
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile(Sample, "form.html", includeSourceMap: false);
        var bindings = new FormBindings("Samples.FormModel", new FormSourceLocation("form.html", 1, 1),
        [
            new FormBinding("caption", "text", "Title", "one-way", new FormSourceLocation("form.html", 2, 3)),
            new FormBinding("name", "value", "Name", "two-way", new FormSourceLocation("form.html", 3, 3)),
            new FormBinding("active", "checked", "Active", "two-way", new FormSourceLocation("form.html", 4, 3))
        ]);
        var result = new FormBuildResult(["parts/form-palette.json"], bindings);
        using var stream = new MemoryStream();
        result.Write(stream, description);
        stream.Position = 0;

        FormBuildResult read = FormBuildResult.Read(stream);
        Assert.That(read.Inputs, Is.EqualTo(new[] { "parts/form-palette.json" }));
        Assert.That(read.Bindings!.GenerateCSharp(description, "Example.FormBindings"), Does.Contain("UiBinding.BindText"));
        Assert.That(read.Bindings.GenerateCSharp(description, "Example.FormBindings", Path.Combine(Path.GetTempPath(), "forms")),
            Does.Contain(Path.Combine(Path.GetTempPath(), "forms", "form.html").Replace('\\', '/')));
        Assert.Throws<HtmlCompilationException>(() => new FormBindings("Samples.FormModel", bindings.Source,
            [new FormBinding("name", "checked", "Name", "two-way", bindings.Source)]).GenerateCSharp(description, "Example.FormBindings"));
    }

    [Test]
    public void Public_build_result_binds_caption_and_enabled_independently_on_one_button()
    {
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("button", id: "save")
        ]);
        var source = new FormSourceLocation("form.html", 2, 3);
        var bindings = new FormBindings("Samples.FormModel", new FormSourceLocation("form.html", 1, 1),
        [
            new FormBinding("save", "caption", "SaveCaption", "one-way", source),
            new FormBinding("save", "enabled", "CanSave", "one-way", source),
            new FormBinding("save", "command", "SaveCommand", "one-way", source),
            new FormBinding("save", "command-parameter", "SaveParameter", "one-way", source)
        ]);

        string generated = bindings.GenerateCSharp(description, "Example.FormBindings");

        Assert.That(generated, Does.Contain("m => m.SaveCaption, (t, v) => t.Caption = v"));
        Assert.That(generated, Does.Contain("m => m.CanSave, (t, v) => t.IsEnabled = v"));
        Assert.That(generated, Does.Contain("t.Command = bound_target_2_command = v"));
        Assert.That(generated, Does.Contain("t.CommandParameter = bound_target_3_parameter = v"));
        Assert.That(generated, Does.Contain("Find<global::Gubb.Controls.Button>(\"save\")"));
        Assert.Throws<HtmlCompilationException>(() => new FormBindings("Samples.FormModel", bindings.Source,
            [new FormBinding("save", "caption", "SaveCaption", "one-way", source),
             new FormBinding("save", "caption", "OtherCaption", "one-way", source)])
            .GenerateCSharp(description, "Example.FormBindings"));
        var clickedDescription = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("button", id: "save", events: [new CompiledEventBinding("Click", "OnSave")])
        ]);
        Assert.Throws<HtmlCompilationException>(() => new FormBindings("Samples.FormModel", bindings.Source,
            [new FormBinding("save", "command", "SaveCommand", "one-way", source)])
            .GenerateCSharp(clickedDescription, "Example.FormBindings"));
    }

    [Test]
    public void Public_build_result_rejects_template_items_without_field_metadata()
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile(
            "<div id=\"form\"><ul id=\"contacts\" data-gubb-listbox=\"true\"></ul></div>", "form.html", includeSourceMap: false);
        var source = new FormSourceLocation("form.html", 2, 3);
        var bindings = new FormBindings("Samples.FormModel", new FormSourceLocation("form.html", 1, 1),
            [new FormBinding("contacts", "items", "Contacts", "one-way", source)]);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            bindings.GenerateCSharp(description, "Example.FormBindings"))!;

        Assert.That(error.Message, Does.Contain("template field metadata"));
    }

    [Test]
    public void Compiled_template_component_exports_round_trip_as_node_data()
    {
        const string source = "<div data-gubb-template=\"true\" class=\"search-box\"><input id=\"query\" type=\"text\" data-gubb-property-value=\"Text\" data-gubb-property-placeholder=\"Placeholder\" /><button id=\"submit\" data-gubb-action-click=\"Search\">Search</button></div>";
        CompiledUiDescription description = HtmlUiCompiler.Compile(source, "SearchBox.html", includeSourceMap: false);
        using var stream = new MemoryStream();

        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(stream);

        Assert.That(decoded.Nodes.SelectMany(node => node.Properties)
            .Where(property => property.Key.StartsWith("component-", StringComparison.Ordinal))
            .Select(property => (property.Key, property.Value.Value)),
            Is.EquivalentTo(new[]
            {
                ("component-property-value", "Text"),
                ("component-property-placeholder", "Placeholder"),
                ("component-action-click", "Search")
            }));
    }

    [Test]
    public void Html_data_src_uses_component_resource_for_a_static_compiled_control()
    {
        CompiledUiDescription component = new(
        [
            new CompiledNodeDefinition("element", tag: "div", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("label", id: "status", tag: "label", content: [CompiledContent.TextRun("Ready")])
        ]);
        const string source = "<div id=\"form\"><div id=\"notice\" data-gubb-src=\"Notice.gubb\"></div></div>";

        CompiledUiDescription host = HtmlUiCompiler.CompileWithBindings(source, "forms/form.html", includeSourceMap: false, bindings: null,
            resolveAsset: (file, reference) =>
            {
                Assert.That(file, Is.EqualTo("forms/form.html"));
                Assert.That(reference, Is.EqualTo("Notice.gubb"));
                return ("Example.Notice", component);
            });

        Assert.That(host.Nodes.Single(node => node.Id == "notice").Properties,
            Does.Contain(new CompiledPropertyValue("component-resource", CompiledValue.From("Example.Notice"))));
    }

    [Test]
    public void Html_bindings_allow_multiple_button_properties_and_property_specific_modes()
    {
        const string source = "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><button id=\"save\" data-gubb-bind-caption=\"Caption\" data-gubb-bind-enabled=\"CanSave\" data-gubb-bind-command=\"SaveCommand\" data-gubb-bind-command-parameter=\"SaveParameter\"></button></div>";
        HtmlBindingPlan? plan = null;

        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings(source, "form.html", includeSourceMap: false, bindings: value => plan = value);
        string generated = plan!.GenerateCSharp("Example.FormBindings");

        Assert.That(plan.Declarations.Select(declaration => (declaration.TargetKind, declaration.PropertyName, declaration.Mode)),
            Is.EqualTo(new[] { ("button-caption", "Caption", "one-way"), ("enabled", "CanSave", "one-way"),
                ("button-command", "SaveCommand", "one-way"), ("button-command-parameter", "SaveParameter", "one-way") }));
        Assert.That(generated, Does.Contain("t.Caption = v"));
        Assert.That(generated, Does.Contain("t.IsEnabled = v"));
        Assert.That(description.Nodes.Count, Is.GreaterThan(0));

        const string modes = "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><input id=\"name\" type=\"text\" data-gubb-bind-value=\"Name\" data-gubb-bind-value-mode=\"one-way\" /></div>";
        _ = HtmlUiCompiler.CompileWithBindings(modes, "form.html", includeSourceMap: false, bindings: value => plan = value);
        Assert.That(plan!.Declarations.Single().Mode, Is.EqualTo("one-way"));
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(
            source.Replace("data-gubb-bind-enabled=\"CanSave\"", "data-gubb-bind-enabled=\"CanSave\" data-gubb-bind-mode=\"one-way\"", StringComparison.Ordinal),
            "form.html", includeSourceMap: false, bindings: null));
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(
            source.Replace("data-gubb-bind-command=\"SaveCommand\"", "data-gubb-bind-command=\"SaveCommand\" onclick=\"Save\"", StringComparison.Ordinal),
            "form.html", includeSourceMap: false, bindings: null));
    }

    [TestCase("data-gubb-bind-mode=\"one-way\" data-gubb-bind-value-mode=\"one-way\"")]
    [TestCase("data-gubb-bind-value-mode=\"one-way\" data-gubb-bind-mode=\"one-way\"")]
    public void Html_binding_modes_reject_matching_general_and_property_modes(string modes)
    {
        string source = $"<div id=\"form\" data-gubb-model=\"Sample.Model\"><input id=\"name\" type=\"text\" data-gubb-bind-value=\"Name\" {modes}></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "Form.html", includeSourceMap: true, bindings: null))!;

        Assert.That(error.Message, Does.Contain("data-gubb-bind-value-mode cannot be combined with data-gubb-bind-mode"));
        const string modeName = "data-gubb-bind-value-mode";
        int modeValueOffset = source.IndexOf(modeName, StringComparison.Ordinal) + modeName.Length + 2;
        Assert.That(error.Column, Is.EqualTo(modeValueOffset + 1));
    }

    [Test]
    public void Html_property_mode_without_a_model_reports_its_missing_binding()
    {
        const string source = "<div id=\"form\"><input id=\"name\" type=\"text\" data-gubb-bind-value-mode=\"one-way\" /></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "Form.html", includeSourceMap: false, bindings: null))!;

        Assert.That(error.Message, Does.Contain("data-gubb-bind-value-mode requires data-gubb-bind-value"));
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo(("Form.html", 1,
            source.IndexOf("one-way", StringComparison.Ordinal) + 1)));
    }

    [Test]
    public void Html_template_rejects_an_unrelated_property_mode_at_its_attribute()
    {
        const string source = "<div data-gubb-template=\"true\"><label id=\"name\" data-gubb-bind-text=\"Name\" data-gubb-bind-value-mode=\"two-way\"></label></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "Template.html", includeSourceMap: false, bindings: null))!;

        Assert.That(error.Message, Does.Contain("data-gubb-bind-value-mode requires data-gubb-bind-value"));
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo(("Template.html", 1,
            source.IndexOf("two-way", StringComparison.Ordinal) + 1)));
    }

    [Test]
    public void Html_button_bindings_reject_split_buttons_and_accept_button_inputs()
    {
        const string splitButton = "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><button id=\"more\" data-gubb-splitbutton=\"true\" data-gubb-bind-caption=\"Caption\"></button></div>";
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(splitButton,
            "form.html", includeSourceMap: false, bindings: null));

        const string inputButton = "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><input id=\"save\" type=\"button\" onclick=\"save\" data-gubb-bind-caption=\"Caption\" /></div>";
        HtmlBindingPlan? plan = null;
        _ = HtmlUiCompiler.CompileWithBindings(inputButton, "form.html", includeSourceMap: false,
            bindings: value => plan = value);
        Assert.That(plan!.Declarations.Select(declaration => declaration.TargetKind), Is.EqualTo(new[] { "button-caption" }));
    }

    [Test]
    public void Html_compiled_template_bindings_share_one_asset_and_generate_items_before_selection()
    {
        CompiledUiDescription template = CreateContactTemplate();
        var resolutions = new List<(string File, string Reference)>();
        HtmlBindingPlan? plan = null;
        const string source = "<div id=\"form\" data-gubb-model=\"Samples.ContactsModel\"><ul id=\"contacts\" data-gubb-listbox=\"true\" data-gubb-item-template=\"ContactCard.gubb\" data-gubb-item-text=\"Name\" data-gubb-bind-selected-item=\"SelectedContact\" data-gubb-bind-items=\"Contacts\"></ul><div id=\"details\" data-gubb-src=\"ContactCard.gubb\" data-gubb-bind-item=\"SelectedContact\"></div></div>";

        _ = HtmlUiCompiler.CompileWithBindings(source, "forms/contacts.html", includeSourceMap: false,
            bindings: value => plan = value,
            resolveAsset: (file, reference) =>
            {
                resolutions.Add((file, reference));
                return ("forms.ContactCard", template);
            });

        Assert.That(resolutions, Is.EqualTo(new[] { ("forms/contacts.html", "ContactCard.gubb"), ("forms/contacts.html", "ContactCard.gubb") }));
        Assert.That(plan!.Declarations.Select(declaration => declaration.TargetKind),
            Is.EqualTo(new[] { "listbox-selection", "listbox-items", "template-item" }));
        string generated = plan.GenerateCSharp("Example.ContactsBindings");
        int templateItemsIndex = generated.IndexOf("BindTemplateItems", StringComparison.Ordinal);
        int selectedItemIndex = generated.IndexOf("BindSelectedItem", StringComparison.Ordinal);
        Assert.That(templateItemsIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(selectedItemIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(templateItemsIndex, Is.LessThan(selectedItemIndex));
        Assert.That(generated, Does.Contain("item => new global::System.Collections.Generic.Dictionary<string, string> { [\"Name\"] = item.Name }"));
        Assert.That(generated, Does.Contain("BindTemplate(target_2, model, \"SelectedContact\""));
    }

    [Test]
    public void Html_and_xaml_item_bindings_share_typed_setup_and_keep_compiled_models_strict()
    {
        const string gridModel = "{\"columns\":[{\"header\":\"Name\",\"width\":100,\"binding\":\"EditableName\"},{\"header\":\"Code\",\"width\":80}],\"rows\":[]}";
        string htmlGridModel = gridModel.Replace("\"", "&quot;", StringComparison.Ordinal);
        string html = "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><select id=\"choice\" data-gubb-bind-items=\"Choices\" data-gubb-option-text=\"Name\" data-gubb-option-value=\"Id\" data-gubb-bind-selected-value=\"SelectedId\"></select><div id=\"grid\" data-gubb-datagrid=\"true\" data-gubb-datagrid-model=\"" + htmlGridModel + "\" data-gubb-bind-items=\"Rows\" data-gubb-bind-columns=\"Columns\" data-gubb-row-key=\"Id\" data-gubb-bind-selected-row-key=\"SelectedRow\"></div></div>";
        HtmlBindingPlan? htmlPlan = null;
        CompiledUiDescription htmlDescription = HtmlUiCompiler.CompileWithBindings(html, "form.html", includeSourceMap: true,
            bindings: plan => htmlPlan = plan);
        string htmlGenerated = htmlPlan!.GenerateCSharp("Samples.HtmlBindings");

        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-item-plan-");
        try
        {
            string xamlPath = Path.Combine(directory.FullName, "form.xaml");
            File.WriteAllText(xamlPath, $"<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Samples.FormModel'><DropDownList x:Name='choice' BindItems='Choices' OptionText='Name' OptionValue='Id' BindSelectedValue='SelectedId'/><DataGrid x:Name='grid' BindItems='Rows' BindColumns='Columns' RowKey='Id' BindSelectedRowKey='SelectedRow'><Model>{gridModel}</Model></DataGrid></View>");
            HtmlBindingPlan? xamlPlan = null;
            CompiledUiDescription xamlDescription = Gubb.Xaml.XamlUiCompiler.CompileRelativeXamlFile(xamlPath, "form.xaml",
                includeSourceMap: true, projectRoot: directory.FullName, bindings: plan => xamlPlan = plan).Description;
            string xamlGenerated = xamlPlan!.GenerateCSharp("Samples.XamlBindings");

            foreach ((HtmlBindingPlan plan, string generated, CompiledUiDescription description) in new[]
            {
                (htmlPlan!, htmlGenerated, htmlDescription), (xamlPlan!, xamlGenerated, xamlDescription)
            })
            {
                Assert.That(plan.Declarations.Select(declaration => declaration.TargetKind), Is.EqualTo(new[]
                {
                    "dropdown-items", "dropdown-selection-value", "datagrid-items", "datagrid-selection-row-key"
                }));
                int dropdownItemsIndex = generated.IndexOf("BindItemsOwned(target_0", StringComparison.Ordinal);
                int dropdownSelectionIndex = generated.IndexOf("BindSelectedValueOwned(dropDownItems_root_0", StringComparison.Ordinal);
                Assert.That(dropdownItemsIndex, Is.GreaterThanOrEqualTo(0));
                Assert.That(dropdownSelectionIndex, Is.GreaterThanOrEqualTo(0));
                Assert.That(dropdownItemsIndex, Is.LessThan(dropdownSelectionIndex));
                Assert.That(generated, Does.Contain("item => new global::Gubb.Controls.DropDownOption(item.Name, item.Id)"));
                const string gridItemsCall = "BindItemsOwned(target_2, model, \"Rows\", m => m.Rows, gridItems_root_2_columns";
                int gridItemsIndex = generated.IndexOf(gridItemsCall, StringComparison.Ordinal);
                Assert.That(generated, Does.Contain("gridItems_root_2_columns[0] = model.EditableName;"));
                int gridSelectionIndex = generated.IndexOf("BindSelectedRowKeyOwned(gridItems_root_2", StringComparison.Ordinal);
                Assert.That(gridItemsIndex, Is.GreaterThanOrEqualTo(0));
                Assert.That(gridSelectionIndex, Is.GreaterThanOrEqualTo(0));
                Assert.That(gridItemsIndex, Is.LessThan(gridSelectionIndex));
                string compiledGridModel = (string)description.Nodes.Single(node => node.Id == "grid")
                    .Properties.Single(property => property.Key == "model").Value.Value!;
                Assert.That(compiledGridModel, Does.Contain("\"header\":\"Name\",\"width\":100"));
                Assert.That(compiledGridModel, Does.Not.Contain("binding"));
            }
        }
        finally { directory.Delete(recursive: true); }

        const string invalidOptions = "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><select id=\"choice\" data-gubb-bind-items=\"Choices\" data-gubb-option-selector=\"ToOption\" data-gubb-option-text=\"Name\"></select></div>";
        HtmlCompilationException optionError = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(invalidOptions, "form.html", includeSourceMap: false, bindings: null))!;
        Assert.That(optionError.Message, Does.Contain("data-gubb-option-selector"));

        DirectoryInfo invalidDirectory = Directory.CreateTempSubdirectory("gubb-bound-grid-parse-");
        try
        {
            string invalidXamlPath = Path.Combine(invalidDirectory.FullName, "form.xaml");
            File.WriteAllText(invalidXamlPath, """<View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Samples.FormModel"><DataGrid x:Name="grid" BindItems="Rows"><Model>{"columns":[{"header":"Name","width":100}],"rows":[]}</Model></DataGrid></View>""");
            HtmlCompilationException gridError = Assert.Throws<HtmlCompilationException>(() =>
                Gubb.Xaml.XamlUiCompiler.CompileRelativeXamlFile(invalidXamlPath, "form.xaml", includeSourceMap: false,
                    projectRoot: invalidDirectory.FullName, bindings: null))!;
            Assert.That(gridError.Message, Does.Contain("BindColumns"));
        }
        finally { invalidDirectory.Delete(recursive: true); }
    }

    [TestCase("data-gubb-item-template=\"ContactCard.gubb\"", "data-gubb-item-template", "data-gubb-item-text")]
    [TestCase("data-gubb-item-text=\"Name\"", "data-gubb-item-text", "data-gubb-item-template")]
    public void Bound_listbox_reports_the_present_attribute_when_its_template_partner_is_missing(
        string presentAttribute, string presentName, string missingName)
    {
        string source = $"<div id=\"form\" data-gubb-model=\"Samples.ContactsModel\"><ul id=\"contacts\" data-gubb-listbox=\"true\" {presentAttribute} data-gubb-bind-items=\"Contacts\"></ul></div>";
        int valuePosition = source.IndexOf(presentName, StringComparison.Ordinal) + presentName.Length + 2;

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "forms/contacts.html", includeSourceMap: false,
                bindings: null,
                resolveAsset: (_, _) => ("forms.ContactCard", CreateContactTemplate())))!;

        Assert.That(error.File, Is.EqualTo("forms/contacts.html"));
        Assert.That(error.Column, Is.EqualTo(valuePosition + 1));
        Assert.That(error.Message, Does.Contain(presentName));
        Assert.That(error.Message, Does.Contain(missingName));
    }

    private static CompiledUiDescription CreateContactTemplate() => new(
    [
        new CompiledNodeDefinition("element", id: "card", content: [CompiledContent.Child(1)]),
        new CompiledNodeDefinition("label", id: "name", properties: [new CompiledPropertyValue("text-field", CompiledValue.From("Name"))])
    ]);

    [Test]
    public void Xaml_bindings_allow_multiple_button_properties_and_share_html_binding_generation()
    {
        DirectoryInfo project = Directory.CreateTempSubdirectory("gubb-xaml-binding-");
        try
        {
            string file = Path.Combine(project.FullName, "form.xaml");
            File.WriteAllText(file, "<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Samples.FormModel'><Button x:Name='save' BindCaption='Caption' BindIsEnabled='CanSave' BindCommand='SaveCommand' BindCommandParameter='SaveParameter'/></View>");
            HtmlBindingPlan? plan = null;

            _ = Gubb.Xaml.XamlUiCompiler.CompileRelativeXamlFile(file, "form.xaml", includeSourceMap: false,
                projectRoot: project.FullName, bindings: value => plan = value);
            string generated = plan!.GenerateCSharp("Example.FormBindings");

            Assert.That(plan.Declarations.Select(declaration => (declaration.TargetKind, declaration.PropertyName, declaration.Mode)),
                Is.EqualTo(new[] { ("button-caption", "Caption", "one-way"), ("enabled", "CanSave", "one-way"),
                    ("button-command", "SaveCommand", "one-way"), ("button-command-parameter", "SaveParameter", "one-way") }));
            Assert.That(generated, Does.Contain("t.Caption = v"));
            Assert.That(generated, Does.Contain("t.IsEnabled = v"));
        }
        finally { project.Delete(recursive: true); }
    }

    [Test]
    public void Public_build_result_validation_rejects_cyclic_and_out_of_range_trees_and_blank_target_ids()
    {
        var cycle = new CompiledUiDescription(
            [new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(0)])]);
        Assert.Throws<InvalidDataException>(() => new FormBuildResult([]).Validate(cycle));

        var invalidChild = new CompiledUiDescription(
            [new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1)])]);
        Assert.Throws<InvalidDataException>(() => new FormBuildResult([]).Validate(invalidChild));

        CompiledUiDescription textbox = HtmlUiCompiler.Compile(
            "<div id=\"form\"><input id=\"name\" type=\"text\" /></div>", "form.html", includeSourceMap: false);
        var blankTarget = new FormBuildResult([], new FormBindings("Samples.FormModel", new FormSourceLocation("form.html", 1, 1),
            [new FormBinding("", "value", "Name", "two-way", new FormSourceLocation("form.html", 1, 1))]));
        Assert.Throws<HtmlCompilationException>(() => blankTarget.Validate(textbox));
    }

    [Test]
    public void Public_build_result_lowers_placed_model_bindings_into_the_existing_partial_helper()
    {
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("element", id: "shipping", content: [CompiledContent.Child(2), CompiledContent.Child(3)], isInstanceBoundary: true),
            new CompiledNodeDefinition("textbox", id: "postcode"),
            new CompiledNodeDefinition("button", id: "save")
        ]);
        var bindings = new FormBindings("Samples.FormModel", new FormSourceLocation("form.html", 1, 1), [])
        {
            Placements =
            [
                new FormBindingPlacement("shipping", "ShippingAddress", new FormSourceLocation("form.html", 2, 4),
                    "Samples.AddressModel", new FormSourceLocation("parts/address.html", 1, 20),
                    [new FormBinding("postcode", "value", "Postcode", "two-way", new FormSourceLocation("parts/address.html", 2, 5)),
                     new FormBinding("postcode", "enabled", "CanEditPostcode", "one-way", new FormSourceLocation("parts/address.html", 2, 40)),
                     new FormBinding("save", "command", "SaveCommand", "one-way", new FormSourceLocation("parts/address.html", 3, 5))])
            ]
        };
        var result = new FormBuildResult(["parts/address.html"], bindings);
        using var stream = new MemoryStream();
        result.Write(stream, description);
        stream.Position = 0;

        FormBuildResult read = FormBuildResult.Read(stream);
        string generated = read.Bindings!.GenerateCSharp(description, "Example.FormBindings");

        Assert.That(read.Bindings.Placements, Has.Count.EqualTo(1));
        Assert.That(generated, Does.Contain("AttachPartial_shipping"));
        Assert.That(generated, Does.Contain("ShippingAddress"));
        Assert.That(generated, Does.Contain("Postcode"));
        Assert.That(generated, Does.Contain("parts/address.html"));
        Assert.That(generated, Does.Contain("TryReplacePartial_Shipping"));
        Assert.That(generated, Does.Contain("t.Command = bound_target_2_command = v"));
        Assert.That(generated, Does.Contain("t.IsEnabled = v"));
    }

    [Test]
    public void Public_build_result_rejects_nested_or_ambiguous_instance_placements()
    {
        static FormBuildResult Placement(string instanceId) => new([], new FormBindings("Samples.FormModel",
            new FormSourceLocation("form.html", 1, 1), [])
        {
            Placements = [new FormBindingPlacement(instanceId, "Address", new FormSourceLocation("form.html", 2, 1),
                "Samples.AddressModel", new FormSourceLocation("parts/address.html", 1, 1), [])]
        });

        var nested = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("element", id: "outer", content: [CompiledContent.Child(2)], isInstanceBoundary: true),
            new CompiledNodeDefinition("element", id: "nested", isInstanceBoundary: true)
        ]);
        Assert.Throws<HtmlCompilationException>(() => Placement("nested").Validate(nested));

        var ambiguous = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("element", id: "shipping", isInstanceBoundary: true),
            new CompiledNodeDefinition("element", id: "shipping", isInstanceBoundary: true)
        ]);
        Assert.Throws<HtmlCompilationException>(() => Placement("shipping").Validate(ambiguous));

        var rootCollision = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "shipping", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("element", id: "shipping", isInstanceBoundary: true)
        ]);
        Assert.Throws<HtmlCompilationException>(() => Placement("shipping").Validate(rootCollision));

        var otherScopeFieldCollision = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1), CompiledContent.Child(3)]),
            new CompiledNodeDefinition("element", id: "shipping", content: [CompiledContent.Child(2)], isInstanceBoundary: true),
            new CompiledNodeDefinition("textbox", id: "postcode"),
            new CompiledNodeDefinition("element", id: "billing", content: [CompiledContent.Child(4)], isInstanceBoundary: true),
            new CompiledNodeDefinition("textbox", id: "shipping")
        ]);
        Assert.DoesNotThrow(() => Placement("shipping").Validate(otherScopeFieldCollision));
    }

    [Test]
    public void Public_compiler_input_path_resolves_from_the_containing_file_and_rejects_escaping_paths()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-form-input-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "parts"));
            string containing = Path.Combine(directory.FullName, "form.ui");
            string referenced = Path.Combine(directory.FullName, "parts", "address.html");
            File.WriteAllText(containing, "form");
            File.WriteAllText(referenced, "part");

            Assert.That(FormCompilerInputs.ResolveInputPath(directory.FullName, containing, "parts/address.html"), Is.EqualTo(referenced));
            Assert.Throws<InvalidDataException>(() => FormCompilerInputs.ResolveInputPath(directory.FullName, containing, "../outside.html"));
            Assert.Throws<InvalidDataException>(() => FormCompilerInputs.ResolveInputPath(directory.FullName, containing,
                Path.Combine(directory.FullName, "parts", "address.html")));
            Assert.Throws<InvalidDataException>(() => FormCompilerInputs.ResolveInputPath(directory.FullName, containing, "C:address.ui"));
            Assert.Throws<InvalidDataException>(() => FormCompilerInputs.ResolveInputPath(directory.FullName, containing, "C:\\parts\\address.ui"));
            Assert.Throws<InvalidDataException>(() => FormCompilerInputs.ResolveInputPath(directory.FullName, containing, "C:/parts/address.ui"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Test]
    public void Build_result_json_accepts_omitted_placements_and_rejects_null_or_unknown_placement_fields()
    {
        const string root = "{\"inputs\":[],\"bindings\":{\"modelType\":\"Samples.FormModel\",\"source\":{\"file\":\"form.html\",\"line\":1,\"column\":1},\"declarations\":[]}}";
        using var omitted = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(root));
        Assert.That(FormBuildResult.Read(omitted).Bindings!.Placements, Is.Empty);

        string nullPlacements = root.Replace("\"declarations\":[]", "\"declarations\":[],\"placements\":null", StringComparison.Ordinal);
        using var nullStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(nullPlacements));
        Assert.Throws<InvalidDataException>(() => FormBuildResult.Read(nullStream));

        string unknownField = root.Replace("\"declarations\":[]", "\"declarations\":[],\"placements\":[],\"extra\":true", StringComparison.Ordinal);
        using var unknownStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(unknownField));
        Assert.Throws<InvalidDataException>(() => FormBuildResult.Read(unknownStream));
    }

    [Test]
    public void Binding_plan_is_lowered_after_valid_parse_without_a_source_map()
    {
        HtmlBindingPlan? captured = null;
        var description = HtmlUiCompiler.CompileWithBindings(Sample, "binding.html", includeSourceMap: false, plan => captured = plan);

        Assert.That(description.SourceMap, Is.Null);
        Assert.That(captured, Is.Not.Null);
        Assert.That(captured!.RootId, Is.EqualTo("form"));
        Assert.That(captured.ModelType, Is.EqualTo("Samples.FormModel"));
        Assert.That(captured.Declarations.Select(item => (item.TargetId, item.TargetKind, item.PropertyName, item.Mode)), Is.EqualTo(new[]
        {
            ("caption", "label", "Title", "one-way"), ("name", "textbox", "Name", "two-way"),
            ("active", "checkbox", "Active", "two-way"), ("amount", "slider", "Amount", "two-way")
        }));
        string generated = captured.GenerateCSharp("Example.Bindings");
        Assert.That(generated, Does.Contain("namespace Example;"));
        Assert.That(generated, Does.Contain("Attach(global::Gubb.Ui.UiInstance form, global::Samples.FormModel model)"));
        Assert.That(generated, Does.Contain("UiBinding.BindText"));
        Assert.That(generated, Does.Contain("UiBinding.BindChecked"));
        Assert.That(generated, Does.Contain("UiBindingProperties.SliderValue"));
        Assert.That(generated, Does.Contain("ConditionalWeakTable"));
        Assert.That(generated, Does.Contain("GeneratedBindingCapture.Capture(form, target_0, \"caption\")"));
        Assert.That(generated, Does.Contain("capture.IsCurrent(scope, target)"));
        string immediateAttach = ExtractMethod("internal static global::System.IDisposable Attach(");
        Assert.That(immediateAttach, Does.Contain("return __GubbAttachCore(form, model, null, 0);"));
        string immediateCore = ExtractMethod("private static global::System.IDisposable __GubbAttachCore(");
        AssertAttachOrdering(immediateCore, "return state;");
        string draftAttach = ExtractMethod("internal static DraftAttachment Attach(");
        Assert.That(draftAttach, Does.Contain("return __GubbAttachDraftCore(form, model, options, null, 0);"));
        string draftCore = ExtractMethod("private static DraftAttachment __GubbAttachDraftCore(");
        AssertAttachOrdering(draftCore, "return new DraftAttachment(state");
        Assert.That(generated, Does.Contain("#line (2,"));
        Assert.That(generated, Does.Contain("#line (1,"));
        Assert.That(generated, Does.Contain($"#line ({captured.ModelLine},{captured.ModelColumn})-({captured.ModelLine},"));
        Assert.That(generated, Does.Contain("\"binding.html\""));
        Assert.That(captured.GenerateCSharp("Example.State"), Does.Contain("internal sealed class __GubbBindingLifetime"));
        Assert.That(captured.GenerateCSharp("Example.States"), Does.Contain("__gubbBindingInstances"));
        Assert.Throws<ArgumentException>(() => captured.GenerateCSharp("Example.Attach"));

        HtmlBindingPlan safePath = new(captured.RootId, captured.ModelType, "C:\\forms\\client\"main.html", 1, 1,
            captured.Declarations.Select(item => item with { File = "C:\\forms\\client\"main.html" }).ToArray());
        string safePathCode = safePath.GenerateCSharp("Example.Bindings");
        Assert.That(safePathCode, Does.Contain("C:/forms/client%22main.html"));
        Assert.That(safePathCode, Does.Not.Contain("C:\\forms"));

        string ExtractMethod(string marker)
        {
            int start = generated.IndexOf(marker, StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), $"Missing generated method: {marker}");
            int end = generated.IndexOf("\n    internal static ", start + marker.Length, StringComparison.Ordinal);
            int privateMethod = generated.IndexOf("\n    private static ", start + marker.Length, StringComparison.Ordinal);
            if (end < 0 || privateMethod >= 0 && privateMethod < end) end = privateMethod;
            Assert.That(end, Is.GreaterThan(start), $"Could not bound generated method: {marker}");
            return generated[start..end];
        }

        static void AssertAttachOrdering(string method, string successReturn)
        {
            int firstValidation = method.IndexOf("__GubbEnsureBindingTarget(form, target_0", StringComparison.Ordinal);
            int firstInstall = method.IndexOf("state.Add(", StringComparison.Ordinal);
            int lastInstall = method.LastIndexOf("state.Add(", StringComparison.Ordinal);
            int finalValidation = method.LastIndexOf("__GubbEnsureBindingTarget(form, target_3", StringComparison.Ordinal);
            int success = method.IndexOf(successReturn, StringComparison.Ordinal);
            Assert.That(firstValidation, Is.GreaterThanOrEqualTo(0));
            Assert.That(firstInstall, Is.GreaterThan(firstValidation));
            Assert.That(lastInstall, Is.GreaterThanOrEqualTo(firstInstall));
            Assert.That(finalValidation, Is.GreaterThan(lastInstall));
            Assert.That(success, Is.GreaterThan(finalValidation));
        }
    }

    [Test]
    public void Model_callback_runs_for_zero_bindings_but_not_for_ordinary_forms()
    {
        int calls = 0;
        HtmlUiCompiler.CompileWithBindings("<div id=\"form\" data-gubb-model=\"Samples.FormModel\"></div>", "empty.html", false, _ => calls++);
        HtmlUiCompiler.CompileWithBindings("<div id=\"form\"></div>", "plain.html", false, _ => calls++);
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void One_way_checkbox_plan_skips_assignments_when_the_boolean_already_matches()
    {
        HtmlBindingPlan? plan = null;
        HtmlUiCompiler.CompileWithBindings(
            "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><input id=\"active\" type=\"checkbox\" data-gubb-bind-checked=\"Active\" data-gubb-bind-mode=\"one-way\" /></div>",
            "one-way-checkbox.html", includeSourceMap: false, value => plan = value);

        string generated = plan!.GenerateCSharp("Example.CheckboxBindings");
        Assert.That(plan.Declarations.Single().Mode, Is.EqualTo("one-way"));
        Assert.That(generated, Does.Contain("(t, v) => { if (t.IsChecked != v) t.IsChecked = v; }"));
        Assert.That(generated, Does.Not.Contain("(t, v) => t.IsChecked = v"));
    }

    [TestCase("<div id=\"form\"><input id=\"name\" type=\"text\" data-gubb-bind-text=\"Name\"></div>", "require data-gubb-model")]
    [TestCase("<div id=\"form\" data-gubb-model=\"Bad.Type+\"></div>", "qualified C# model type")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\"><input id=\"name\" type=\"text\" data-gubb-bind-text=\"Name.Value\"></div>", "single C# property identifier")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\"><input id=\"name\" type=\"text\" data-gubb-bind-text=\"Name\"></div>", "unsupported")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\"><label data-gubb-bind-text=\"Name\">Name</label></div>", "non-blank id")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\"><label id=\"name\" data-gubb-bind-text=\"Name\" data-gubb-bind-mode=\"two-way\">x</label></div>", "one-way")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\"><section data-gubb-instance=\"true\"><input id=\"name\" type=\"text\" data-gubb-bind-value=\"Name\"></section></div>", "UiInstance")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\"><input id=\"name\" type=\"text\" data-gubb-bind-mode=\"two-way\"></div>", "requires a binding")]
    [TestCase("<div id=\"form\"><section data-gubb-model=\"M\"></section></div>", "only valid on the named form root")]
    [TestCase("<div id=\"form\" data-gubb-model=\"M\" data-gubb-bind-mode=\"two-way\"></div>", "descendants of the named form root")]
    public void Invalid_binding_declarations_are_rejected(string source, string message)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(source, "invalid.html", false, null))!;
        Assert.That(error.Message, Does.Contain(message));
    }

    [Test]
    public void A_legacy_form_without_binding_markers_still_compiles_without_a_plan_callback()
    {
        int calls = 0;
        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings("<div><label id=\"plain\">plain text</label></div>",
            "legacy.html", includeSourceMap: false, _ => calls++);
        Assert.That(calls, Is.Zero);
        Assert.That(description.Nodes.Single(node => node.Id == "plain").Kind, Is.EqualTo("label"));
    }

    [Test]
    public void Draft_options_are_emitted_only_for_eligible_two_way_textboxes_in_root_and_partial_scopes()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-draft-plan-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "parts"));
            string mainPath = Path.Combine(directory.FullName, "form.html");
            File.WriteAllText(Path.Combine(directory.FullName, "parts", "shipping.html"),
                "<div data-gubb-model=\"Samples.Address\"><input id=\"postcode\" type=\"text\" data-gubb-bind-value=\"Postcode\" data-gubb-bind-mode=\"two-way\" /></div>");
            const string source = "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><input id=\"user-name\" type=\"text\" data-gubb-bind-value=\"Name\" data-gubb-bind-mode=\"two-way\" /><input id=\"legacy\" type=\"text\" data-gubb-bind-value=\"Legacy\" data-gubb-bind-mode=\"one-way\" /><input id=\"active\" type=\"checkbox\" data-gubb-bind-checked=\"Active\" data-gubb-bind-mode=\"two-way\" /><div id=\"shipping\" data-gubb-include=\"parts/shipping.html\" data-gubb-bind-model=\"ShippingAddress\"></div></div>";
            File.WriteAllText(mainPath, source);
            HtmlBindingPlan? plan = null;
            _ = HtmlUiCompiler.CompileWithRelativeCss(source, mainPath, includeSourceMap: false, projectRoot: directory.FullName,
                bindings: observed => plan = observed);

            string generated = plan!.GenerateCSharp("Example.FormBindings");
            Assert.That(generated, Does.Contain("DraftOptions"));
            Assert.That(generated, Does.Contain("Draft_user_name"));
            Assert.That(generated, Does.Contain("Draft_shipping_postcode"));
            Assert.That(generated, Does.Not.Contain("Draft_legacy"));
            Assert.That(generated, Does.Not.Contain("Draft_active"));
            Assert.That(generated, Does.Contain("UiTextDraftBinding? Draft_user_name"));
            Assert.That(generated, Does.Contain("UiTextDraftBinding? Draft_shipping_postcode"));

            const string noDraftSource = "<div id=\"form\" data-gubb-model=\"Samples.FormModel\"><input id=\"legacy\" type=\"text\" data-gubb-bind-value=\"Legacy\" data-gubb-bind-mode=\"one-way\" /><input id=\"active\" type=\"checkbox\" data-gubb-bind-checked=\"Active\" data-gubb-bind-mode=\"two-way\" /></div>";
            HtmlBindingPlan? noDraftPlan = null;
            _ = HtmlUiCompiler.CompileWithBindings(noDraftSource, "immediate.html", includeSourceMap: false, plan => noDraftPlan = plan);
            string immediateOnly = noDraftPlan!.GenerateCSharp("Example.ImmediateBindings");
            Assert.That(immediateOnly, Does.Not.Contain("DraftOptions"));
            Assert.That(immediateOnly, Does.Not.Contain("Draft_"));
        }
        finally { directory.Delete(recursive: true); }
    }
}
