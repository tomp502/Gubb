using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class HtmlBindingPlanConformanceTests
{
    [TestCase("", "")]
    [TestCase("bind-source='Image' bind-source-path='Path'", "BindSource='Image' BindSourcePath='Path'")]
    [TestCase("bind-source.two-way='Image'", "BindSource.TwoWay='Image'")]
    [TestCase("bind-source-path='Path' src='photo.png'", "BindSourcePath='Path' Source='photo.png'")]
    public void Image_requires_a_single_fixed_or_one_way_source(string html, string xaml)
    {
        var htmlError = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings($"""
            <div id="form" gubb-model="Samples.Model">
              <img id="photo" {html}>
            </div>
            """, "Form.html", includeSourceMap: false, bindings: null))!;
        Assert.That(htmlError.Line, Is.EqualTo(2));

        var xamlError = Assert.Throws<HtmlCompilationException>(() => Gubb.Xaml.XamlUiCompiler.Compile($"""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Samples.Model">
              <Image x:Name="photo" {xaml}/>
            </View>
            """, "Form.xaml"))!;
        Assert.That(xamlError.Line, Is.EqualTo(2));
    }

    [TestCase("min='2147483648'", "Minimum='2147483648'")]
    [TestCase("min='4' max='2'", "Minimum='4' Maximum='2'")]
    [TestCase("step='0.5'", "Step='0.5'")]
    [TestCase("value='2'", "Value='2'")]
    [TestCase("maxlength='3'", "MaxLength='3'")]
    [TestCase("bind-value.two-way='Other'", "BindValue.TwoWay='Other'")]
    public void Integer_input_rejects_incompatible_attributes_in_the_form(string html, string xaml)
    {
        var htmlError = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings($"""
            <div id="order" gubb-model="Samples.Model">
              <input id="quantity" type="number" bind-value="Quantity" {html}>
            </div>
            """, "Order.html", includeSourceMap: false, bindings: null))!;
        Assert.That((htmlError.File, htmlError.Line), Is.EqualTo(("Order.html", 2)));

        var xamlError = Assert.Throws<HtmlCompilationException>(() => Gubb.Xaml.XamlUiCompiler.Compile($"""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="order" Model="Samples.Model">
              <TextBox x:Name="quantity" ValueType="Int32" BindValue="Quantity" {xaml}/>
            </View>
            """, "Order.xaml"))!;
        Assert.That((xamlError.File, xamlError.Line), Is.EqualTo(("Order.xaml", 2)));
    }

    [TestCase("<gubb-item-template src='A.gubb'>text</gubb-item-template>", "formatting whitespace")]
    [TestCase("<gubb-item-template src='A.gubb' id='row'></gubb-item-template>", "just a src")]
    [TestCase("<gubb-item-template src=''></gubb-item-template>", "relative .gubb")]
    [TestCase("<gubb-item-template src='A.gubb'></gubb-item-template><label>Visible</label>", "only gubb-item-template")]
    [TestCase("<gubb-item-template src='A.gubb'></gubb-item-template><gubb-item-template src='B.gubb'></gubb-item-template>", "already declared")]
    [TestCase("<gubb-item-template src='A.gubb'></gubb-item-template>", "either one", "bind-items='Items' gubb-item-template='B.gubb'")]
    [TestCase("<gubb-item-template src='A.gubb'></gubb-item-template>", "direct child", "")]
    [TestCase("<gubb-item-template src='A.gubb'></gubb-item-template>", "direct child", "bind-items='Items' gubb-src='Component.gubb'")]
    public void Card_choices_belong_only_to_an_empty_repeated_panel(string children, string reason, string attributes = "bind-items='Items'")
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("gubb-feed-");
        try
        {
            string path = Path.Combine(folder.FullName, "Feed.html");
            File.WriteAllText(path, $"""
                <div id="form" gubb-model="Samples.Desk">
                  <div id="feed" {attributes}>{children}</div>
                </div>
                """);
            var error = Assert.Throws<HtmlCompilationException>(() =>
                HtmlUiCompiler.CompileRelativeHtmlFile(path, path, false, folder.FullName,
                    bindings: _ => { }, resolveCard: (_, name) => new(name, "Samples.Message", "Samples.MessageView")))!;
            Assert.That(error.Line, Is.EqualTo(2));
            Assert.That(error.Message, Does.Contain(reason));
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestCase("command", "Command", "$item")]
    [TestCase("command-parameter", "CommandParameter", "$parent.RemoveCommand")]
    [TestCase("command", "Command", "$parent.Child.RemoveCommand")]
    [TestCase("command", "Command", "$parent.Remove()")]
    [TestCase("caption", "Caption", "$item")]
    public void Repeat_operands_only_name_the_parent_command_and_current_item(string html, string xaml, string value)
    {
        var htmlError = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings($"""
            <div id="line" gubb-model="Shop.Line">
              <button id="remove" bind-{html}="{value}">Remove</button>
            </div>
            """, "Line.html", false, null))!;
        Assert.That((htmlError.File, htmlError.Line), Is.EqualTo(("Line.html", 2)));

        var xamlError = Assert.Throws<HtmlCompilationException>(() => Gubb.Xaml.XamlUiCompiler.Compile($"""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="line" Model="Shop.Line">
              <Button x:Name="remove" Text="Remove" Bind{xaml}="{value}"/>
            </View>
            """, "Line.xaml"))!;
        Assert.That((xamlError.File, xamlError.Line), Is.EqualTo(("Line.xaml", 2)));
    }

    [Test]
    public void A_compiled_card_keeps_typed_declarations_without_source_paths_or_generated_code()
    {
        const string markup = """
            <div id="line" gubb-model="Shop.Line">
              <input id="count" type="number" min="1" bind-value="Count">
              <label id="amount" bind-class.late="IsLate" bind-text="Total"></label>
              <img id="photo" bind-source-path="Photo" alt="Product photo">
              <button id="edit" bind-command="EditCommand" bind-command-parameter="$item">Edit</button>
              <button id="remove" bind-command="$parent.RemoveCommand" bind-command-parameter="Key">Remove</button>
            </div>
            """;
        HtmlBindingPlan? plan = null;
        var tree = HtmlUiCompiler.CompileWithBindings(markup, "private/path/Line.html", false, value => plan = value);
        byte[] bytes = CardBuildData.Encode(tree, plan, "Shop.LineView");
        string contents = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.That(contents, Does.Not.Contain("private/path").And.Not.Contain("BindIntegerOwned"));
        var (description, data) = CardBuildData.Read(new MemoryStream(bytes));
        var photo = description.Nodes.Single(node => node.Id == "photo");
        var alternative = photo.Properties.Single(property => property.Key == "alt");
        Assert.That(alternative.Value.Value, Is.EqualTo("Product photo"));
        Assert.That(data!.BindingClass, Is.EqualTo("Shop.LineView"));
        var imported = data.Validate(description, "Items/Line.gubb", null);
        Assert.That(imported.Declarations, Is.EqualTo(plan!.Declarations.Select(item => item with { File = "Line.html" })));

        var card = imported.ToCard("Items/Line.gubb", data.BindingClass);
        Assert.That(card.Context!.ParentCommands, Is.EqualTo(new[] { "RemoveCommand" }));
        Assert.That(imported.GenerateCSharp(data.BindingClass, card.ResourceName), Does.Not.Contain(" Bind("));

        var count = data.Bindings.Declarations[0];
        var bad = data with { Bindings = data.Bindings with { Declarations = [count with { Slot = "caption" }] } };
        var error = Assert.Throws<HtmlCompilationException>(() => bad.Validate(description, "Line.gubb", null))!;
        Assert.That((error.File, error.Line), Is.EqualTo(("Line.html", 2)));
    }

    [Test]
    public void Integer_input_requires_a_value_binding_even_on_an_unbound_form()
    {
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile("<div><input id='quantity' type='number'></div>"));
        Assert.Throws<HtmlCompilationException>(() => Gubb.Xaml.XamlUiCompiler.Compile(
            "<View xmlns='urn:gubb'><TextBox ValueType='Int32'/></View>", "Quantity.xaml"));
    }

    [TestCase("product", "already supplied")]
    [TestCase("9due", "CSS class")]
    [TestCase("overdue.two-way", "CSS class")]
    public void Class_flags_reject_duplicate_or_invalid_tokens_at_the_attribute(string token, string reason)
    {
        var html = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings($"""
            <div id="form" gubb-model="Samples.Model">
              <div id="card" class="product" bind-class.{token}="IsOverdue"></div>
            </div>
            """, "Card.html", includeSourceMap: false, bindings: null))!;
        Assert.That((html.File, html.Line), Is.EqualTo(("Card.html", 2)));
        Assert.That(html.Message, Does.Contain(reason));

        var xaml = Assert.Throws<HtmlCompilationException>(() => Gubb.Xaml.XamlUiCompiler.Compile($"""
            <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Model="Samples.Model" x:Name="form">
              <Panel x:Name="card" Class="product" BindClass.{token}="IsOverdue"/>
            </View>
            """, "Card.xaml"))!;
        Assert.That((xaml.File, xaml.Line), Is.EqualTo(("Card.xaml", 2)));
        Assert.That(xaml.Message, Does.Contain(reason));
    }

    private const string Sample = """
        <div id="form" gubb-model="Samples.FormModel">
          <label id="caption" bind-text="Title">Title</label>
          <input id="name" type="text" bind-value.two-way="Name" />
          <input id="active" type="checkbox" bind-checked.two-way="Active" />
          <input id="amount" type="range" bind-value.two-way="Amount" />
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
    public void External_build_result_round_trips_and_validates_DataGrid_projection_and_selection()
    {
        CompiledPropertyValue model = FormControlModels.DataGrid([new DataGridColumn("Name", 100)]);
        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", id: "form", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("datagrid", id: "grid", tag: "div", properties: [model])
        ]);
        var source = new FormSourceLocation("form.ui", 2, 3);
        var bindings = new FormBindings("Samples.FormModel", new FormSourceLocation("form.ui", 1, 1),
        [
            new FormBinding("grid", "selected-row-key", "SelectedKey", "two-way", source),
            new FormBinding("grid", "items", "Rows", "one-way", source)
                { Grid = new FormDataGridProjection("Columns", "Key", ["Name"]) }
        ]);

        using var stream = new MemoryStream();
        new FormBuildResult([], bindings).Write(stream, description);
        stream.Position = 0;
        FormBuildResult result = FormBuildResult.Read(stream);
        result.Validate(description);
        Assert.That(result.Bindings!.Declarations[1].Grid!.ColumnBindings, Is.EqualTo(new string?[] { "Name" }));

        void Validate(params FormBinding[] declarations) =>
            new FormBuildResult([], bindings with { Declarations = declarations }).Validate(description);

        FormBinding key = bindings.Declarations[0];
        FormBinding items = bindings.Declarations[1];
        var selectedItem = new FormBinding("grid", "selected-item", "SelectedRow", "two-way", source);
        var unkeyed = items with { Grid = new FormDataGridProjection("Columns", null, [null]) };
        Validate(unkeyed, selectedItem);
        Assert.Throws<HtmlCompilationException>(() => Validate(unkeyed, key));
        Assert.Throws<HtmlCompilationException>(() => Validate(key, selectedItem, items));

        var missing = items with { Grid = new FormDataGridProjection(null!, "Key", [null]) };
        var error = Assert.Throws<HtmlCompilationException>(() => Validate(missing, key));
        Assert.That((error!.File, error.Line), Is.EqualTo(("form.ui", 2)));

        var invalid = items with { Grid = new FormDataGridProjection("Bad.Member", "Key", [null]) };
        var mismatch = items with { Grid = new FormDataGridProjection("Columns", "Key", [null, "Other"]) };
        Assert.Throws<HtmlCompilationException>(() => Validate(invalid, key));
        Assert.Throws<HtmlCompilationException>(() => Validate(mismatch, key));
        Assert.Throws<HtmlCompilationException>(() => Validate(items with { Options = new("Name", null, null) }, key));
    }

    [Test]
    public void External_build_result_round_trips_and_validates_DropDownList_projection_and_selection()
    {
        CompiledUiDescription description = HtmlUiCompiler.Compile(
            "<div id='form'><select id='choice'></select></div>", "form.html", includeSourceMap: false);
        var source = new FormSourceLocation("form.ui", 2, 3);
        var items = new FormBinding("choice", "items", "Choices", "one-way", source)
        {
            Options = new FormOptionProjection("Name", "Id", null)
        };
        var selected = new FormBinding("choice", "selected-value", "SelectedId", "two-way", source);
        var bindings = new FormBindings("Samples.FormModel", new FormSourceLocation("form.ui", 1, 1), [items, selected]);
        using var stream = new MemoryStream();
        new FormBuildResult([], bindings).Write(stream, description);
        stream.Position = 0;

        FormBuildResult result = FormBuildResult.Read(stream);
        result.Validate(description);
        string generated = result.Bindings!.GenerateCSharp(description, "Example.FormBindings");
        Assert.That(result.Bindings.Declarations[0].Options, Is.EqualTo(items.Options));
        Assert.That(generated, Does.Contain("UiBinding.BindItemsOwned").And.Contain("BindSelectedValueOwned"));

        void Validate(params FormBinding[] declarations) =>
            new FormBuildResult([], bindings with { Declarations = declarations }).Validate(description);

        Assert.Throws<HtmlCompilationException>(() => Validate(items with { Options = null }, selected));
        Assert.Throws<HtmlCompilationException>(() => Validate(items with
        {
            Options = new FormOptionProjection(null, "Id", "Name")
        }, selected));
        Assert.Throws<HtmlCompilationException>(() => Validate(items with
        {
            Options = new FormOptionProjection("Name", "Bad.Member", null)
        }, selected));
        Assert.Throws<HtmlCompilationException>(() => Validate(items with
        {
            Options = new FormOptionProjection("Name", null, "Id")
        }, selected));
        Assert.Throws<HtmlCompilationException>(() => Validate(items with { Slot = "enabled" }));
        Assert.Throws<HtmlCompilationException>(() => Validate(items with
        {
            Grid = new FormDataGridProjection("Columns", null, [])
        }));
        Assert.Throws<HtmlCompilationException>(() => Validate(selected, selected with { Slot = "selected-item" }, items));
        Assert.Throws<HtmlCompilationException>(() => Validate(selected));
        Assert.Throws<HtmlCompilationException>(() => Validate(items, items with { Source = new FormSourceLocation("form.ui", 3, 4) }));
    }

    [Test]
    public void External_build_result_rejects_invalid_DropDownList_projection_shape_and_initial_options()
    {
        string[] malformed =
        [
            """{"textMember":"Name","unknown":"Id"}""",
            """{"textMember":4}""",
            """{"textMember":"Name","textMember":"Other"}"""
        ];
        foreach (string fields in malformed)
        {
            string json = $$"""
                {
                  "inputs": [],
                  "bindings": {
                    "modelType": "Samples.FormModel", "source": {"file":"form.ui","line":1,"column":1},
                    "declarations": [{
                      "targetId": "choice", "slot": "items", "propertyName": "Choices", "mode": "one-way",
                      "source": {"file":"form.ui","line":2,"column":3}, "options": {{fields}}
                    }]
                  }
                }
                """;
            using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
            Assert.Throws<InvalidDataException>(() => FormBuildResult.Read(input), fields);
        }

        CompiledUiDescription description = HtmlUiCompiler.Compile(
            "<div id='form'><select id='choice'><option>Existing</option></select></div>", "form.html", includeSourceMap: false);
        var source = new FormSourceLocation("form.ui", 2, 3);
        var itemBinding = new FormBinding("choice", "items", "Choices", "one-way", source)
        {
            Options = new FormOptionProjection("Name", null, null)
        };
        var bindings = new FormBindings("Samples.FormModel", new FormSourceLocation("form.ui", 1, 1), [itemBinding]);
        Assert.Throws<HtmlCompilationException>(() => new FormBuildResult([], bindings).Validate(description));
    }

    [Test]
    public void External_build_result_rejects_explicit_null_grid_projection()
    {
        const string json = """
            {"inputs":[],"bindings":{"modelType":"Samples.FormModel","source":{"file":"form.ui","line":1,"column":1},"declarations":[{"targetId":"grid","slot":"items","propertyName":"Rows","mode":"one-way","source":{"file":"form.ui","line":2,"column":3},"grid":null}]}}
            """;

        Assert.Throws<InvalidDataException>(() => FormBuildResult.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))));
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
            "<div id=\"form\"><gubb-list-box id=\"contacts\"></gubb-list-box></div>", "form.html", includeSourceMap: false);
        var source = new FormSourceLocation("form.html", 2, 3);
        var bindings = new FormBindings("Samples.FormModel", new FormSourceLocation("form.html", 1, 1),
            [new FormBinding("contacts", "items", "Contacts", "one-way", source)]);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            bindings.GenerateCSharp(description, "Example.FormBindings"))!;

        Assert.That(error.Message, Does.Contain("template field metadata"));
    }

    [Test]
    public void A_packaged_card_preserves_the_components_own_export_names()
    {
        var component = HtmlUiCompiler.Compile("""
            <div gubb-template="true">
              <input id="editor" gubb-property-value="Items">
              <button id="accept" gubb-action-click="Save">Save</button>
            </div>
            """, "Editor.html", includeSourceMap: false);
        HtmlBindingPlan? plan = null;
        var description = HtmlUiCompiler.CompileWithBindings("""
            <div id="card" gubb-model="Shop.Line">
              <div id="editor" gubb-src="Editor.gubb" bind-items="Caption" bind-save="SaveCommand"></div>
            </div>
            """, "Line.html", false, value => plan = value, (_, _) => ("Editor.gubb", component));

        byte[] card = CardBuildData.Encode(description, plan, "Shop.LineView");
        var (tree, data) = CardBuildData.Read(new MemoryStream(card));
        var imported = data!.Validate(tree, "Line.gubb", null, _ => component);
        Assert.That(imported.Declarations, Is.EqualTo(plan!.Declarations));
    }

    [Test]
    public void Compiled_template_component_exports_round_trip_as_node_data()
    {
        const string source = "<div gubb-template=\"true\" class=\"search-box\"><input id=\"query\" type=\"text\" gubb-property-value=\"Text\" gubb-property-placeholder=\"Placeholder\" /><button id=\"submit\" gubb-action-click=\"Search\">Search</button></div>";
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
        const string source = "<div id=\"form\"><div id=\"notice\" gubb-src=\"Notice.gubb\"></div></div>";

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
        const string source = "<div id=\"form\" gubb-model=\"Samples.FormModel\"><button id=\"save\" bind-caption=\"Caption\" bind-enabled=\"CanSave\" bind-command=\"SaveCommand\" bind-command-parameter=\"SaveParameter\"></button></div>";
        HtmlBindingPlan? plan = null;

        CompiledUiDescription description = HtmlUiCompiler.CompileWithBindings(source, "form.html", includeSourceMap: false, bindings: value => plan = value);
        string generated = plan!.GenerateCSharp("Example.FormBindings");

        Assert.That(plan.Declarations.Select(declaration => (declaration.TargetKind, declaration.PropertyName, declaration.Mode)),
            Is.EqualTo(new[] { ("button-caption", "Caption", "one-way"), ("enabled", "CanSave", "one-way"),
                ("button-command", "SaveCommand", "one-way"), ("button-command-parameter", "SaveParameter", "one-way") }));
        Assert.That(generated, Does.Contain("t.Caption = v"));
        Assert.That(generated, Does.Contain("t.IsEnabled = v"));
        Assert.That(description.Nodes.Count, Is.GreaterThan(0));

        const string modes = "<div id=\"form\" gubb-model=\"Samples.FormModel\"><input id=\"name\" type=\"text\" bind-value.one-way=\"Name\" /></div>";
        _ = HtmlUiCompiler.CompileWithBindings(modes, "form.html", includeSourceMap: false, bindings: value => plan = value);
        Assert.That(plan!.Declarations.Single().Mode, Is.EqualTo("one-way"));
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(
            source.Replace("bind-enabled=\"CanSave\"", "bind-enabled.two-way=\"CanSave\"", StringComparison.Ordinal),
            "form.html", includeSourceMap: false, bindings: null));
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(
            source.Replace("bind-command=\"SaveCommand\"", "bind-command=\"SaveCommand\" on-click=\"Save\"", StringComparison.Ordinal),
            "form.html", includeSourceMap: false, bindings: null));
    }

    [TestCase("bind-value", "bind-value.one-way")]
    [TestCase("bind-value.two-way", "bind-value.one-way")]
    [TestCase("bind-value.one-way", "bind-value")]
    public void Duplicate_binding_directions_report_the_second_attribute(string first, string second)
    {
        string source = $"<div id=\"form\" gubb-model=\"Sample.Model\"><input id=\"name\" {first}=\"Name\" {second}=\"Name\"></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "Form.html", includeSourceMap: true, bindings: null))!;

        Assert.That(error.Message, Does.Contain("both bind 'value'"));
        Assert.That(error.Column, Is.EqualTo(source.LastIndexOf(second, StringComparison.Ordinal) + 1));
    }

    [TestCase("bind-value.")]
    [TestCase("bind-value.one-way.two-way")]
    [TestCase("bind-value.default")]
    public void Malformed_direction_reports_the_attribute_before_a_missing_model(string attribute)
    {
        string source = $"<div id=\"form\"><input id=\"name\" {attribute}=\"Name\" /></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "Form.html", includeSourceMap: false, bindings: null))!;

        Assert.That(error.Message, Does.Contain(attribute).And.Contain(".one-way").And.Contain(".two-way"));
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo(("Form.html", 1,
            source.IndexOf(attribute, StringComparison.Ordinal) + 1)));
    }

    [Test]
    public void Html_template_rejects_an_unrelated_property_at_its_attribute()
    {
        const string source = "<div gubb-template=\"true\"><label id=\"name\" bind-text=\"Name\" bind-value.two-way=\"Value\"></label></div>";

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "Template.html", includeSourceMap: false, bindings: null))!;

        Assert.That(error.Message, Does.Contain("only one-way bind-text"));
        Assert.That((error.File, error.Line, error.Column), Is.EqualTo(("Template.html", 1,
            source.IndexOf("Value", StringComparison.Ordinal) + 1)));
    }

    [Test]
    public void Html_button_bindings_reject_split_buttons_and_accept_button_inputs()
    {
        const string splitButton = "<div id=\"form\" gubb-model=\"Samples.FormModel\"><gubb-split-button id=\"more\" bind-caption=\"Caption\"></gubb-split-button></div>";
        Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(splitButton,
            "form.html", includeSourceMap: false, bindings: null));

        const string inputButton = "<div id=\"form\" gubb-model=\"Samples.FormModel\"><input id=\"save\" type=\"button\" on-click=\"save\" bind-caption=\"Caption\" /></div>";
        HtmlBindingPlan? plan = null;
        _ = HtmlUiCompiler.CompileWithBindings(inputButton, "form.html", includeSourceMap: false,
            bindings: value => plan = value);
        Assert.That(plan!.Declarations.Select(declaration => declaration.TargetKind), Is.EqualTo(new[] { "button-caption" }));
    }

    [Test]
    public void Html_compiled_template_bindings_share_one_asset_and_record_binding_declarations()
    {
        CompiledUiDescription template = CreateContactTemplate();
        var resolutions = new List<(string File, string Reference)>();
        HtmlBindingPlan? plan = null;
        const string source = "<div id=\"form\" gubb-model=\"Samples.ContactsModel\"><gubb-list-box id=\"contacts\" item-template=\"ContactCard.gubb\" item-text=\"Name\" bind-selected-item=\"SelectedContact\" bind-items=\"Contacts\"></gubb-list-box><div id=\"details\" gubb-src=\"ContactCard.gubb\" bind-item=\"SelectedContact\"></div></div>";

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
    }

    [Test]
    public void Html_and_xaml_item_bindings_share_typed_setup_and_keep_compiled_models_strict()
    {
        const string html = """
            <div id="form" gubb-model="Samples.FormModel">
              <select id="choice" bind-items="Choices" gubb-option-text="Name" gubb-option-value="Id" bind-selected-value="SelectedId"></select>
              <gubb-data-grid id="grid" bind-items="Rows" bind-columns="Columns" row-key="Id" bind-selected-row-key="SelectedRow">
                <gubb-column header="Name" width="100" binding="EditableName"></gubb-column>
                <gubb-column header="Code" width="80"></gubb-column>
              </gubb-data-grid>
            </div>
            """;
        HtmlBindingPlan? htmlPlan = null;
        CompiledUiDescription htmlDescription = HtmlUiCompiler.CompileWithBindings(html, "form.html", includeSourceMap: true,
            bindings: plan => htmlPlan = plan);

        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-item-plan-");
        try
        {
            string xamlPath = Path.Combine(directory.FullName, "form.xaml");
            File.WriteAllText(xamlPath, $"<View xmlns='urn:gubb' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='form' Model='Samples.FormModel'><DropDownList x:Name='choice' BindItems.OneWay='Choices' OptionText='Name' OptionValue='Id' BindSelectedValue.TwoWay='SelectedId'/><DataGrid x:Name='grid' BindItems.OneWay='Rows' BindColumns='Columns' RowKey='Id' BindSelectedRowKey.TwoWay='SelectedRow'><Column Header='Name' Width='100' Binding='EditableName'/><Column Header='Code' Width='80'/></DataGrid></View>");
            HtmlBindingPlan? xamlPlan = null;
            CompiledUiDescription xamlDescription = Gubb.Xaml.XamlUiCompiler.CompileRelativeXamlFile(xamlPath, "form.xaml",
                includeSourceMap: true, projectRoot: directory.FullName, bindings: plan => xamlPlan = plan).Description;
            foreach ((HtmlBindingPlan plan, CompiledUiDescription description) in new[]
            {
                (htmlPlan!, htmlDescription), (xamlPlan!, xamlDescription)
            })
            {
                Assert.That(plan.Declarations.Select(declaration => declaration.TargetKind), Is.EqualTo(new[]
                {
                    "dropdown-items", "dropdown-selection-value", "datagrid-items", "datagrid-selection-row-key"
                }));
                string compiledGridModel = (string)description.Nodes.Single(node => node.Id == "grid")
                    .Properties.Single(property => property.Key == "model").Value.Value!;
                Assert.That(compiledGridModel, Does.Contain("\"header\":\"Name\",\"width\":100"));
                Assert.That(compiledGridModel, Does.Not.Contain("binding"));
            }
        }
        finally { directory.Delete(recursive: true); }

        const string invalidOptions = "<div id=\"form\" gubb-model=\"Samples.FormModel\"><select id=\"choice\" bind-items=\"Choices\" gubb-option-selector=\"ToOption\" gubb-option-text=\"Name\"></select></div>";
        HtmlCompilationException optionError = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(invalidOptions, "form.html", includeSourceMap: false, bindings: null))!;
        Assert.That(optionError.Message, Does.Contain("gubb-option-selector"));

        DirectoryInfo invalidDirectory = Directory.CreateTempSubdirectory("gubb-bound-grid-parse-");
        try
        {
            string invalidXamlPath = Path.Combine(invalidDirectory.FullName, "form.xaml");
            File.WriteAllText(invalidXamlPath, """<View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Samples.FormModel"><DataGrid x:Name="grid" BindItems="Rows"><Column Header="Name" Width="100" /></DataGrid></View>""");
            HtmlCompilationException gridError = Assert.Throws<HtmlCompilationException>(() =>
                Gubb.Xaml.XamlUiCompiler.CompileRelativeXamlFile(invalidXamlPath, "form.xaml", includeSourceMap: false,
                    projectRoot: invalidDirectory.FullName, bindings: null))!;
            Assert.That(gridError.Message, Does.Contain("BindColumns"));
        }
        finally { invalidDirectory.Delete(recursive: true); }
    }

    [Test]
    public void Fixed_choices_are_ordered_column_metadata_and_never_become_controls()
    {
        const string fixedChoiceHtml = """
            <div id="form" gubb-model="Samples.FormModel">
              <gubb-data-grid id="grid" bind-items.one-way="Rows" bind-columns="Columns">
                <!-- Comments are ignored around metadata. -->
                <gubb-column header="Status" width="120" editor="fixed-choice">
                  <!-- Comments are ignored between options. -->
                  <option>Ready</option>
                  <option>Draft</option>
                </gubb-column>
              </gubb-data-grid>
            </div>
            """;
        HtmlBindingPlan? fixedChoicePlan = null;
        CompiledUiDescription fixedChoiceDescription = HtmlUiCompiler.CompileWithBindings(fixedChoiceHtml, "columns.html",
            includeSourceMap: true, bindings: plan => fixedChoicePlan = plan);
        Assert.That(fixedChoiceDescription.Nodes.Select(node => node.Id), Is.EqualTo(new[] { "form", "grid" }));
        string fixedChoiceModel = (string)fixedChoiceDescription.Nodes.Single(node => node.Id == "grid")
            .Properties.Single(property => property.Key == "model").Value.Value!;
        Assert.That(fixedChoiceModel, Does.Contain("\"choices\":[\"Ready\",\"Draft\"]"));
        Assert.That(fixedChoicePlan!.Declarations.Single().Grid!.ColumnBindings, Is.EqualTo(new string?[] { null }));
    }

    [Test]
    public void Xaml_bound_grid_columns_compile_typed_metadata_without_visual_children()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gubb-xaml-grid-");
        try
        {
            string path = Path.Combine(directory.FullName, "form.xaml");
            const string source = """
                <View xmlns="urn:gubb" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="form" Model="Samples.FormModel">
                  <DataGrid x:Name="grid" BindItems.OneWay="Rows" BindColumns="Columns" BindSelectedItem="SelectedRow">
                    <Column Header="Name" Width="100" Binding="EditableName"/>
                    <Column Header="Enabled" Width="40" Editor="checkbox"/>
                    <Column Header="Status" Width="120" Editor="fixed-choice">
                      <Choice>Ready</Choice>
                      <Choice>Draft</Choice>
                    </Column>
                  </DataGrid>
                </View>
                """;
            File.WriteAllText(path, source);
            HtmlBindingPlan? plan = null;
            CompiledUiDescription description = Compile();

            Assert.That(description.Nodes.Select(node => node.Id), Is.EqualTo(new[] { "form", "grid" }));
            string model = (string)description.Nodes.Single(node => node.Id == "grid")
                .Properties.Single(property => property.Key == "model").Value.Value!;
            Assert.That(model, Does.Contain("\"editor\":\"checkbox\"").And.Contain("\"choices\":[\"Ready\",\"Draft\"]"));
            Assert.That(model, Does.Not.Contain("binding"));
            var grid = plan!.Declarations.Single(declaration => declaration.TargetKind == "datagrid-items").Grid!;
            Assert.That(grid.ColumnBindings, Is.EqualTo(new string?[] { "EditableName", null, null }));

            Reject("BindSelectedItem", "BindSelectedRowKey.TwoWay", 2, "requires RowKey");
            Reject("BindColumns", "BindColumns.OneWay", 2, "not supported");
            Reject("Width=\"100\"", "Width=\"0\"", 3, "Width");
            Reject("Draft", "Ready", 5, "choice");
            Reject("<Column Header=\"Name\"", "<Model/><Column Header=\"Name\"", 3, "Model");

            CompiledUiDescription Compile() => Gubb.Xaml.XamlUiCompiler.CompileRelativeXamlFile(path, "form.xaml",
                includeSourceMap: true, projectRoot: directory.FullName, bindings: value => plan = value).Description;

            void Reject(string original, string replacement, int line, string reason)
            {
                File.WriteAllText(path, source.Replace(original, replacement, StringComparison.Ordinal));
                var error = Assert.Throws<HtmlCompilationException>(() => Compile())!;
                Assert.That((error.File, error.Line), Is.EqualTo((path, line)));
                Assert.That(error.Message, Does.Contain(reason).IgnoreCase);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public void Bound_grids_require_columns_and_other_elements_cannot_own_them()
    {
        const string emptyColumns = """
            <div id="form" gubb-model="Samples.FormModel">
              <gubb-data-grid id="grid" bind-items="Rows" bind-columns="Columns"></gubb-data-grid>
            </div>
            """;
        HtmlCompilationException emptyGrid = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(emptyColumns, "columns.html", includeSourceMap: false, bindings: null))!;
        Assert.That(emptyGrid.Message, Does.Contain("at least one gubb-column"));

        const string misplacedColumn = """
            <div id="form" gubb-model="Samples.FormModel">
              <gubb-column header="Name" width="100"></gubb-column>
            </div>
            """;
        HtmlCompilationException wrongParent = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(misplacedColumn, "columns.html", includeSourceMap: false, bindings: null))!;
        Assert.That(wrongParent.Line, Is.EqualTo(2));
        Assert.That(wrongParent.Message, Does.Contain("direct child of a DataGrid"));

        const string modelAndColumns = """
            <div id="form" gubb-model="Samples.FormModel">
              <gubb-data-grid id="grid" model='{"columns":[{"header":"Name","width":100}],"rows":[]}' bind-items="Rows" bind-columns="Columns">
                <gubb-column header="Name" width="100"></gubb-column>
              </gubb-data-grid>
            </div>
            """;
        HtmlCompilationException mixedModel = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(modelAndColumns, "columns.html", includeSourceMap: false, bindings: null))!;
        Assert.That(mixedModel.Message, Does.Contain("cannot have a model attribute"));
    }

    [TestCase("<gubb-column header='Status' width='120' editor='fixed-choice'><option>Paid</option><option>Paid</option></gubb-column>", "unique", 3)]
    [TestCase("<gubb-column header=\"Name\" width=\"0\"></gubb-column>", "must be positive", 3)]
    [TestCase("<gubb-column header=\"Name\" width=\"100\" editor=\"unknown\"></gubb-column>", "editor must be", 3)]
    [TestCase("<gubb-column header=\"Name\" width=\"100\" binding=\"Rows.Name\"></gubb-column>", "one C# property", 3)]
    [TestCase("<gubb-column header=\"Name\" width=\"100\" extra=\"x\"></gubb-column>", "Unsupported gubb-column attribute", 3)]
    [TestCase("<gubb-column header=\"Name\" width=\"100\">text</gubb-column>", "formatting whitespace", 3)]
    [TestCase("<gubb-column header=\"Name\" width=\"1e308\"></gubb-column>\n<gubb-column header=\"Second\" width=\"1e308\"></gubb-column>", "sum must be finite", 4)]
    public void Bound_grid_rejects_invalid_column_metadata_at_its_source(string columns, string message, int line)
    {
        string source = $$"""
            <div id="form" gubb-model="Samples.FormModel">
              <gubb-data-grid id="grid" bind-items="Rows" bind-columns="Columns">
                {{columns}}
              </gubb-data-grid>
            </div>
            """;

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            HtmlUiCompiler.CompileWithBindings(source, "columns.html", includeSourceMap: false, bindings: null))!;
        Assert.That(error.File, Is.EqualTo("columns.html"));
        Assert.That(error.Line, Is.EqualTo(line));
        Assert.That(error.Message, Does.Contain(message));
    }

    [TestCase("item-template=\"ContactCard.gubb\"", "item-template", "item-text")]
    [TestCase("item-text=\"Name\"", "item-text", "item-template")]
    public void Bound_listbox_reports_the_present_attribute_when_its_template_partner_is_missing(
        string presentAttribute, string presentName, string missingName)
    {
        string source = $"<div id=\"form\" gubb-model=\"Samples.ContactsModel\"><gubb-list-box id=\"contacts\" {presentAttribute} bind-items=\"Contacts\"></gubb-list-box></div>";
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

    [TestCase("datagrid")]
    [TestCase("select")]
    public void A_placed_selection_requires_local_items_even_when_the_outer_control_has_the_same_id(string kind)
    {
        bool grid = kind == "datagrid";
        CompiledNodeDefinition Lines() => grid
            ? new("datagrid", "lines", "div", properties: [FormControlModels.DataGrid([new DataGridColumn("Qty", 82)])])
            : new("select", "lines", "select", properties: [new("options", CompiledValue.From("[]"))]);

        var description = new CompiledUiDescription(
        [
            new CompiledNodeDefinition("element", "form", content: [CompiledContent.Child(1), CompiledContent.Child(2)]),
            Lines(),
            new CompiledNodeDefinition("element", "details", content: [CompiledContent.Child(3)], isInstanceBoundary: true),
            Lines()
        ]);
        var root = new FormSourceLocation("Quote.ui", 1, 1);
        var child = new FormSourceLocation("Lines.ui", 7, 3);
        var items = new FormBinding("lines", "items", "Lines", "one-way", root)
        {
            Grid = grid ? new FormDataGridProjection("Columns", null, [null]) : null,
            Options = grid ? null : new FormOptionProjection("Name", null, null)
        };
        var selection = new FormBinding("lines", "selected-item", "Selected", "two-way", child);
        var placed = new FormBindingPlacement("details", "Details", root, "Samples.Details", child, [selection]);
        var bindings = new FormBindings("Samples.Quote", root, [items]) { Placements = [placed] };
        var error = Assert.Throws<HtmlCompilationException>(() => bindings.GenerateCSharp(description, "Samples.QuoteView"));
        Assert.That((error!.File, error.Line, error.Column), Is.EqualTo(("Lines.ui", 7, 3)));

        var local = items with
        {
            Source = child,
            Grid = grid ? new FormDataGridProjection("DetailColumns", null, ["Qty"]) : null,
            Options = grid ? null : new FormOptionProjection(null, null, "DetailOption")
        };
        bindings = bindings with { Placements = [placed with { Declarations = [selection, local] }] };
        using var stream = new MemoryStream();
        new FormBuildResult([], bindings).Write(stream, description);
        stream.Position = 0;
        string generated = FormBuildResult.Read(stream).Bindings!.GenerateCSharp(description, "Samples.QuoteView");
        Assert.That(generated, Does.Contain("BindSelectedItemOwned"));
        if (grid)
            Assert.That(generated, Does.Contain("DetailColumns").And.Contain(".Qty"));
        else
            Assert.That(generated, Does.Contain("DetailOption"));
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
        Assert.That(generated, Does.Contain("BindPartial_shipping"));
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
        Assert.That(generated, Does.Contain("Bind(global::Gubb.Ui.UiInstance form, global::Samples.FormModel model)"));
        Assert.That(generated, Does.Contain("UiBinding.BindText"));
        Assert.That(generated, Does.Contain("UiBinding.BindChecked"));
        Assert.That(generated, Does.Contain("UiBindingProperties.SliderValue"));
        Assert.That(generated, Does.Contain("ConditionalWeakTable"));
        Assert.That(generated, Does.Contain("GeneratedBindingCapture.Capture(form, target_0, \"caption\")"));
        Assert.That(generated, Does.Contain("capture.IsCurrent(scope, target)"));
        string immediateBind = ExtractMethod("internal static global::Gubb.Controls.IUiEditBinding Bind(");
        Assert.That(immediateBind, Does.Contain("return __GubbBindCore(form, model, null, 0);"));
        string immediateCore = ExtractMethod("private static global::Gubb.Controls.IUiEditBinding __GubbBindCore(");
        AssertBindOrdering(immediateCore, "return state;");
        string draftBind = ExtractMethod("internal static DraftAttachment Bind(");
        Assert.That(draftBind, Does.Contain("return __GubbBindDraftCore(form, model, options, null, 0);"));
        string draftCore = ExtractMethod("private static DraftAttachment __GubbBindDraftCore(");
        AssertBindOrdering(draftCore, "return new DraftAttachment(state");
        Assert.That(generated, Does.Contain("#line (2,"));
        Assert.That(generated, Does.Contain("#line (1,"));
        Assert.That(generated, Does.Contain($"#line ({captured.ModelLine},{captured.ModelColumn})-({captured.ModelLine},"));
        Assert.That(generated, Does.Contain("\"binding.html\""));
        Assert.That(captured.GenerateCSharp("Example.State"), Does.Contain("internal sealed class __GubbBindingLifetime"));
        Assert.That(captured.GenerateCSharp("Example.States"), Does.Contain("__gubbBindingInstances"));
        Assert.Throws<ArgumentException>(() => captured.GenerateCSharp("Example.Bind"));
        Assert.That(generated, Does.Not.Contain("CreateIn(").And.Not.Contain("RepeatedCard For("));
        Assert.Throws<ArgumentException>(() => captured.GenerateCSharp("Example.For", "order"));
        Assert.That(captured.GenerateCSharp("Example.CreateIn"), Does.Contain("class CreateIn"));
        Assert.That(Assert.Throws<ArgumentException>(() => captured.GenerateCSharp("Example.CreateIn", "order"))!.Message,
            Does.Contain("CreateIn"));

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

        static void AssertBindOrdering(string method, string successReturn)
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
        HtmlUiCompiler.CompileWithBindings("<div id=\"form\" gubb-model=\"Samples.FormModel\"></div>", "empty.html", false, _ => calls++);
        HtmlUiCompiler.CompileWithBindings("<div id=\"form\"></div>", "plain.html", false, _ => calls++);
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void One_way_checkbox_plan_skips_assignments_when_the_boolean_already_matches()
    {
        HtmlBindingPlan? plan = null;
        HtmlUiCompiler.CompileWithBindings(
            "<div id=\"form\" gubb-model=\"Samples.FormModel\"><input id=\"active\" type=\"checkbox\" bind-checked.one-way=\"Active\" /></div>",
            "one-way-checkbox.html", includeSourceMap: false, value => plan = value);

        string generated = plan!.GenerateCSharp("Example.CheckboxBindings");
        Assert.That(plan.Declarations.Single().Mode, Is.EqualTo("one-way"));
        Assert.That(generated, Does.Contain("(t, v) => { if (t.IsChecked != v) t.IsChecked = v; }"));
        Assert.That(generated, Does.Not.Contain("(t, v) => t.IsChecked = v"));
    }

    [TestCase("<div id=\"form\"><input id=\"name\" type=\"text\" bind-text=\"Name\"></div>", "require gubb-model")]
    [TestCase("<div id=\"form\" gubb-model=\"Bad.Type+\"></div>", "qualified C# model type")]
    [TestCase("<div id=\"form\" gubb-model=\"M\"><input id=\"name\" type=\"text\" bind-text=\"Name.Value\"></div>", "single C# property identifier")]
    [TestCase("<div id=\"form\" gubb-model=\"M\"><input id=\"name\" type=\"text\" bind-text=\"Name\"></div>", "unsupported")]
    [TestCase("<div id=\"form\" gubb-model=\"M\"><label bind-text=\"Name\">Name</label></div>", "non-blank id")]
    [TestCase("<div id=\"form\" gubb-model=\"M\"><label id=\"name\" bind-text.two-way=\"Name\">x</label></div>", "one-way")]
    [TestCase("<div id=\"form\" gubb-model=\"M\"><section gubb-instance=\"true\"><input id=\"name\" type=\"text\" bind-value=\"Name\"></section></div>", "UiInstance")]
    [TestCase("<div id=\"form\" gubb-model=\"M\"><input id=\"name\" type=\"text\" bind-value.two-way=\"\"></div>", "single C# property identifier")]
    [TestCase("<div id=\"form\"><section gubb-model=\"M\"></section></div>", "only valid on the named form root")]
    [TestCase("<div id=\"form\" gubb-model=\"M\" bind-visible=\"Shown\"></div>", "descendants of the named form root")]
    public void Invalid_binding_declarations_are_rejected(string source, string message)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.CompileWithBindings(source, "invalid.html", false, null))!;
        Assert.That(error.Message, Does.Contain(message));
    }

    [Test]
    public void Form_without_binding_directives_compiles_without_a_plan_callback()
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
                "<div gubb-model=\"Samples.Address\"><input id=\"postcode\" type=\"text\" bind-value.two-way=\"Postcode\" /></div>");
            const string source = "<div id=\"form\" gubb-model=\"Samples.FormModel\"><input id=\"user-name\" type=\"text\" bind-value.two-way=\"Name\" /><input id=\"legacy\" type=\"text\" bind-value.one-way=\"Legacy\" /><input id=\"active\" type=\"checkbox\" bind-checked.two-way=\"Active\" /><div id=\"shipping\" gubb-include=\"parts/shipping.html\" gubb-bind-model=\"ShippingAddress\"></div></div>";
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

            const string noDraftSource = "<div id=\"form\" gubb-model=\"Samples.FormModel\"><input id=\"legacy\" type=\"text\" bind-value.one-way=\"Legacy\" /><input id=\"active\" type=\"checkbox\" bind-checked.two-way=\"Active\" /></div>";
            HtmlBindingPlan? noDraftPlan = null;
            _ = HtmlUiCompiler.CompileWithBindings(noDraftSource, "immediate.html", includeSourceMap: false, plan => noDraftPlan = plan);
            string immediateOnly = noDraftPlan!.GenerateCSharp("Example.ImmediateBindings");
            Assert.That(immediateOnly, Does.Not.Contain("DraftOptions"));
            Assert.That(immediateOnly, Does.Not.Contain("Draft_"));
        }
        finally { directory.Delete(recursive: true); }
    }
}
