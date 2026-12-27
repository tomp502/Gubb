using System.Text;
using System.Xml;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Html;
using Gubb.Layout;
using Gubb.Qt;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class QtUiCompilerTests
{
    private const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/sXcAAAAASUVORK5CYII=";
    private const string Form = """
        <ui version="4.0">
         <class>Actions</class>
         <widget class="QWidget" name="actions">
          <layout class="QGridLayout" name="row">
           <item row="0" column="0">
            <widget class="QPushButton" name="left">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="text"><string>Left</string></property>
            </widget>
           </item>
           <item row="0" column="1">
            <widget class="QPushButton" name="right">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="text"><string>Right</string></property>
            </widget>
           </item>
          </layout>
         </widget>
         <tabstops><tabstop>right</tabstop><tabstop>left</tabstop></tabstops>
         <connections/>
        </ui>
        """;

    private const string Fields = """
        <ui version="4.0">
         <class>Fields</class>
         <widget class="QWidget" name="fields">
          <layout class="QGridLayout" name="grid">
           <item row="0" column="0">
            <widget class="QLineEdit" name="quantity">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="text"><string>2</string></property>
            </widget>
           </item>
           <item row="0" column="1">
            <widget class="QCheckBox" name="gift">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="text"><string/></property>
             <property name="checked"><bool>true</bool></property>
            </widget>
           </item>
           <item row="1" column="0">
            <widget class="QLabel" name="quantityLabel">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="text"><string>Quantity</string></property>
             <property name="buddy"><cstring>quantity</cstring></property>
            </widget>
           </item>
           <item row="1" column="1">
            <widget class="QPushButton" name="submit">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="text"><string>Submit</string></property>
            </widget>
           </item>
          </layout>
         </widget>
         <tabstops><tabstop>submit</tabstop><tabstop>quantity</tabstop><tabstop>gift</tabstop></tabstops>
         <connections/>
        </ui>
        """;

    [Test]
    public void Baseline_flex_alignment_is_authored_encoded_and_decoded_for_items_and_self()
    {
        const string css = ".container { align-items: baseline; } .item { align-self: baseline; }";
        var compiler = new CssCompiler(css, "baseline.css", null, null, null, null, null);
        compiler.ParseStyleSources([new CssCompiler.InlineStyleSource(0, css)]);
        var description = new CompiledUiDescription([new CompiledNodeDefinition("element")], compiler.Rules);

        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        CompiledUiDescription roundTrip = CompiledUiCodec.Read(stream);
        var registry = CompiledUiRegistry.CreateDefault();

        var items = (StyleDeclaration<FlexAlignItems>)registry.MakeDeclaration(roundTrip.Rules[0].Declarations[0]);
        var self = (StyleDeclaration<FlexAlignSelf>)registry.MakeDeclaration(roundTrip.Rules[1].Declarations[0]);
        Assert.That(items.Value.Value, Is.EqualTo(FlexAlignItems.Baseline));
        Assert.That(self.Value.Value, Is.EqualTo(FlexAlignSelf.Baseline));
    }

    private const string Address = """
        <ui version="4.0">
         <class>Address</class>
         <widget class="QWidget" name="address">
          <property name="gubbModelType"><string>Example.AddressModel</string></property>
          <layout class="QGridLayout" name="grid">
           <item row="0" column="0">
            <widget class="QLineEdit" name="postcode">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="gubbBindValue"><string>Postcode</string></property>
             <property name="gubbBindMode"><string>two-way</string></property>
            </widget>
           </item>
           <item row="1" column="0">
            <widget class="QPushButton" name="next">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="text"><string>Next</string></property>
            </widget>
           </item>
          </layout>
         </widget>
         <tabstops><tabstop>next</tabstop><tabstop>postcode</tabstop></tabstops>
         <connections/>
        </ui>
        """;

    private static string ListForm(string properties = "", string items = "", string tabstops = "") => $$"""
        <ui version="4.0">
         <class>Choices</class>
         <widget class="QWidget" name="choicesForm">
          <layout class="QGridLayout" name="grid">
           <item row="0" column="0">
            <widget class="QListWidget" name="choices">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             {{properties}}
             {{items}}
            </widget>
           </item>
           <item row="0" column="1">
            <widget class="QPushButton" name="accept">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="text"><string>Accept</string></property>
            </widget>
           </item>
          </layout>
         </widget>
         {{(tabstops.Length == 0 ? "" : $"<tabstops>{tabstops}</tabstops>")}}
         <connections/>
        </ui>
        """;

    private static string IncludedForm(string source = "Address.ui", string? tabstops = null) => $$"""
        <ui version="4.0">
         <class>Shipping</class>
         <widget class="QWidget" name="form">
          <property name="gubbModelType"><string>Example.OrderModel</string></property>
          <layout class="QGridLayout" name="grid">
           <item row="0" column="0">
            <widget class="QWidget" name="shipping">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="gubbSource"><string>{{source}}</string></property>
             <property name="gubbBindModel"><string>ShippingAddress</string></property>
            </widget>
           </item>
           <item row="0" column="1">
            <widget class="QWidget" name="billing">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="gubbSource"><string>{{source}}</string></property>
             <property name="gubbBindModel"><string>BillingAddress</string></property>
            </widget>
           </item>
           <item row="1" column="0">
            <widget class="QLineEdit" name="postcode">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
            </widget>
           </item>
           <item row="1" column="1">
            <widget class="QPushButton" name="submit">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="text"><string>Submit</string></property>
            </widget>
           </item>
          </layout>
         </widget>
        {{(tabstops is null ? "" : $"<tabstops>{tabstops}</tabstops>")}}
         <connections/>
        </ui>
        """;

    [Test]
    public void Unbound_buttons_follow_tabstops_and_keep_their_grid_positions()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Form));
        var description = QtUiCompiler.Compile(input, "Actions.ui");
        var location = description.SourceMap!.Locations.Single(record =>
            record.Kind == CompiledSourceRecordKind.Node && record.OwnerIndex == 1);
        Assert.That(location.File, Is.EqualTo("Actions.ui"));
        Assert.That(location.Line, Is.EqualTo(12));

        using var root = new UiRoot();
        using var form = CompiledUiLoader.PrepareForRoot(root, description, new Dictionary<string, EventHandler>());
        root.AddChild(form.Instance);
        root.SetStyleSheets([form.StyleSheet]);
        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (_, _, size, _, _, _, _, _) => new(40, 40, size * 1.2));
        coordinator.Update(new LogicalBounds(0, 0, 300, 80));
        Button left = form.Instance.Find<Button>("left")!;
        Button right = form.Instance.Find<Button>("right")!;
        Assert.That(root.TryGetLayoutBounds(left, out var leftBox), Is.True);
        Assert.That(root.TryGetLayoutBounds(right, out var rightBox), Is.True);
        Assert.That(leftBox.BorderBox.X, Is.LessThan(rightBox.BorderBox.X));

        coordinator.SetKeyboardFocus(true);
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(right));
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(left));
    }

    [Test]
    public void Text_and_check_fields_keep_values_buddies_and_logical_tab_order()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Fields));
        var description = QtUiCompiler.Compile(input, "Fields.ui");
        Assert.That(description.Nodes.Single(node => node.Id == "quantity").Tag, Is.EqualTo("input"));
        Assert.That(description.Nodes.Single(node => node.Id == "gift").Tag, Is.EqualTo("input"));

        using var root = new UiRoot();
        using var form = CompiledUiLoader.PrepareForRoot(root, description, new Dictionary<string, EventHandler>());
        root.AddChild(form.Instance);
        root.SetStyleSheets([form.StyleSheet]);
        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (_, _, size, _, _, _, _, _) => new(40, 40, size * 1.2));
        coordinator.Update(new LogicalBounds(0, 0, 300, 120));

        TextBox quantity = form.Instance.Find<TextBox>("quantity")!;
        CheckBox gift = form.Instance.Find<CheckBox>("gift")!;
        Label label = form.Instance.Find<Label>("quantityLabel")!;
        Assert.That(quantity.Text, Is.EqualTo("2"));
        Assert.That(gift.IsChecked, Is.True);
        Assert.That(label.Target, Is.SameAs(quantity));

        var textChanges = 0;
        var checkChanges = 0;
        quantity.TextChanged += (_, _) => textChanges++;
        gift.CheckedChanged += (_, _) => checkChanges++;
        quantity.Text = "3";
        gift.IsChecked = false;
        Assert.That((textChanges, checkChanges), Is.EqualTo((1, 1)));

        coordinator.SetKeyboardFocus(true);
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(form.Instance.Find<Button>("submit")));
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(quantity));
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(gift));
    }

    [Test]
    public void Compiled_asset_host_reports_text_placeholder_and_action_slots_for_shared_validation()
    {
        string source = SearchBindingForm("controls/SearchBox.gubb",
            "<property name=\"gubbBindQueryText\"><string>Query</string></property>",
            "<property name=\"gubbBindHint\"><string>Hint</string></property>",
            "<property name=\"gubbBindSubmit\"><string>SearchCommand</string></property>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        var (description, result) = QtUiCompiler.CompileForBuild(input, "forms/Search.ui", "project",
            componentDeclarations: new GubbComponentDeclarations([]));

        CompiledNodeDefinition host = description.Nodes.Single(node => node.Id == "searchBox");
        Assert.That(host.Kind, Is.EqualTo("element"));
        Assert.That(host.Properties.Single(property => property.Key == "component-resource").Value.Value,
            Is.EqualTo("controls/SearchBox.gubb"));
        Assert.That(result.Bindings!.Declarations.Select(binding => (binding.Slot, binding.PropertyName, binding.Mode)),
            Is.EqualTo(new[]
            {
                ("query-text", "Query", "default"),
                ("hint", "Hint", "default"),
                ("submit", "SearchCommand", "default")
            }));

        string explicitDefault = source.Replace(
            "<property name=\"gubbBindQueryText\"><string>Query</string></property>",
            "<property name=\"gubbBindQueryText\"><string>Query</string></property>" +
            "<property name=\"gubbBindQueryTextMode\"><string>default</string></property>",
            StringComparison.Ordinal);
        using var invalidInput = new MemoryStream(Encoding.UTF8.GetBytes(explicitDefault));
        XmlException error = Assert.Throws<XmlException>(() =>
            QtUiCompiler.CompileForBuild(invalidInput, "forms/Search.ui", "project",
                componentDeclarations: new GubbComponentDeclarations([])))!;
        Assert.That(error.Message, Does.Contain("'default' is reported only when no mode is supplied"));

        string conflictingModes = source.Replace(
            "<property name=\"gubbBindQueryText\"><string>Query</string></property>",
            "<property name=\"gubbBindQueryText\"><string>Query</string></property>" +
            "<property name=\"gubbBindMode\"><string>one-way</string></property>" +
            "<property name=\"gubbBindQueryTextMode\"><string>one-way</string></property>",
            StringComparison.Ordinal);
        using var conflictingInput = new MemoryStream(Encoding.UTF8.GetBytes(conflictingModes));
        XmlException conflict = Assert.Throws<XmlException>(() => QtUiCompiler.CompileForBuild(conflictingInput,
            "forms/Search.ui", "project", componentDeclarations: new GubbComponentDeclarations([])))!;
        Assert.That(conflict.Message, Does.Contain("gubbBindQueryTextMode cannot be combined with gubbBindMode"));
        int modeOffset = conflictingModes.IndexOf("<property name=\"gubbBindQueryTextMode\"", StringComparison.Ordinal);
        Assert.That(conflict.LineNumber, Is.EqualTo(conflictingModes[..modeOffset].Count(character => character == '\n') + 1));
    }

    [Test]
    public void Compiled_asset_export_ending_in_Mode_and_its_other_binding_modes_are_resolved()
    {
        string source = SearchBindingForm("SearchBox.gubb",
            "<property name=\"gubbBindQueryTextMode\"><string>one-way</string></property>",
            "<property name=\"gubbBindChangeMode\"><string>SearchCommand</string></property>",
            "<property name=\"gubbBindQueryText\"><string>Query</string></property>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        var (description, result) = QtUiCompiler.CompileForBuild(input, "forms/Search.ui", "project",
            componentDeclarations: new GubbComponentDeclarations([]));

        Assert.That(result.Bindings!.Declarations.Select(binding => (binding.Slot, binding.PropertyName, binding.Mode)),
            Is.EquivalentTo(new[] { ("query-text", "Query", "one-way"), ("change-mode", "SearchCommand", "default") }));

        CompiledUiDescription component = new(
        [
            new CompiledNodeDefinition("element", id: "root", tag: "div", content:
                [CompiledContent.Child(1), CompiledContent.Child(2)]),
            new CompiledNodeDefinition("textbox", id: "query", properties:
                [new("component-property-value", CompiledValue.From("QueryText"))]),
            new CompiledNodeDefinition("button", id: "change", properties:
                [new("component-action-click", CompiledValue.From("ChangeMode"))])
        ]);
        HtmlBindingPlan plan = result.ValidateAndCreateBindingPlan(description,
            resolveComponentResource: _ => component)!;

        Assert.That(plan.Declarations.Select(binding => (binding.TargetKind, binding.PropertyName, binding.Mode)),
            Is.EquivalentTo(new[] { ("textbox", "Query", "one-way"), ("button-command", "SearchCommand", "one-way") }));
    }

    [Test]
    public void Compiled_asset_rejects_a_mode_suffix_that_targets_another_mode()
    {
        string source = SearchBindingForm("SearchBox.gubb",
            "<property name=\"gubbBindQueryTextModeMode\"><string>bogus</string></property>",
            "<property name=\"gubbBindQueryTextMode\"><string>two-way</string></property>",
            "<property name=\"gubbBindQueryText\"><string>Query</string></property>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        XmlException error = Assert.Throws<XmlException>(() => QtUiCompiler.CompileForBuild(input,
            "forms/Search.ui", "project", componentDeclarations: new GubbComponentDeclarations([])))!;

        Assert.That(error.Message, Does.Contain("gubbBindQueryTextModeMode cannot modify another binding mode"));
        int modeOffset = source.IndexOf("<property name=\"gubbBindQueryTextModeMode\"", StringComparison.Ordinal);
        Assert.That(error.LineNumber, Is.EqualTo(source[..modeOffset].Count(character => character == '\n') + 1));
    }

    [Test]
    public void Compiled_asset_unknown_suffix_export_remains_in_shared_export_validation()
    {
        string source = SearchBindingForm("SearchBox.gubb",
            "<property name=\"gubbBindRenameMode\"><string>RenameCommand</string></property>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var (description, result) = QtUiCompiler.CompileForBuild(input, "forms/Search.ui", "project",
            componentDeclarations: new GubbComponentDeclarations([]));
        CompiledUiDescription component = new(
        [
            new CompiledNodeDefinition("element", id: "root", tag: "div", content: [CompiledContent.Child(1)]),
            new CompiledNodeDefinition("button", id: "change", properties:
                [new("component-action-click", CompiledValue.From("ChangeMode"))])
        ]);

        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() =>
            result.ValidateAndCreateBindingPlan(description, resolveComponentResource: _ => component))!;

        Assert.That(error.Message, Does.Contain("Compiled component does not declare export 'rename-mode'"));
        Assert.That(error.File, Is.EqualTo("forms/Search.ui"));
        int bindingLine = source[..source.IndexOf("<property name=\"gubbBindRenameMode\"", StringComparison.Ordinal)]
            .Count(character => character == '\n') + 1;
        Assert.That(error.Line, Is.EqualTo(bindingLine));
    }

    [Test]
    public void Compiled_asset_binding_requires_the_Gubb_Build_resolution_protocol()
    {
        const string source = """
            <ui version="4.0">
             <class>SearchForm</class>
             <widget class="QWidget" name="searchForm">
              <property name="gubbModelType"><string>Example.SearchModel</string></property>
              <layout class="QGridLayout" name="grid">
               <item row="0" column="0">
                <widget class="QWidget" name="searchBox">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbSource"><string>SearchBox.gubb</string></property>
                 <property name="gubbBindText"><string>Query</string></property>
                </widget>
               </item>
              </layout>
             </widget>
             <connections/>
            </ui>
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        XmlException error = Assert.Throws<XmlException>(() => QtUiCompiler.CompileForBuild(input, "Search.ui", "project"))!;

        Assert.That(error.Message, Does.Contain("Gubb.Build project asset resolution"));
        Assert.That(error.LineNumber, Is.GreaterThan(0));
    }

    [Test]
    public void Pixmap_labels_compile_to_deduplicated_images_and_load_the_png()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), "Gubb.Qt.Pixmap." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            File.WriteAllBytes(Path.Combine(rootPath, "pixel.png"), Convert.FromBase64String(OnePixelPng));
            string source = Form
                .Replace("class=\"QPushButton\" name=\"left\"", "class=\"QLabel\" name=\"left\"")
                .Replace("class=\"QPushButton\" name=\"right\"", "class=\"QLabel\" name=\"right\"")
                .Replace("<property name=\"text\"><string>Left</string></property>",
                    "<property name=\"pixmap\"><pixmap>pixel.png</pixmap></property><property name=\"scaledContents\"><bool>true</bool></property>")
                .Replace("<property name=\"text\"><string>Right</string></property>",
                    "<property name=\"pixmap\"><pixmap>pixel.png</pixmap></property><property name=\"scaledContents\"><bool>true</bool></property>")
                .Replace("<tabstop>right</tabstop><tabstop>left</tabstop>", "");
            string formPath = Path.Combine(rootPath, "Form.ui");
            File.WriteAllText(formPath, source);
            using var input = File.OpenRead(formPath);
            var (description, build) = QtUiCompiler.CompileForBuild(input, formPath, rootPath);

            Assert.That(build.Inputs, Is.EqualTo(new[] { "pixel.png" }));
            Assert.That(description.Nodes.Where(node => node.Kind == "image").Select(node => node.Tag),
                Is.EqualTo(new[] { "img", "img" }));
            Assert.That(description.Nodes.Where(node => node.Kind == "image").All(node =>
                node.Properties.Single().Key == "png-base64" && node.Content.Count == 0 && node.Events.Count == 0), Is.True);
            using var root = new UiRoot();
            using var prepared = CompiledUiLoader.PrepareForRoot(root, description, new Dictionary<string, EventHandler>());
            Assert.That(prepared.Instance.Find<Gubb.Controls.Image>("left")!.Source!.Width, Is.EqualTo(1));
            Assert.That(prepared.Instance.Find<Gubb.Controls.Image>("right")!.Source!.Height, Is.EqualTo(1));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Test]
    public void Included_pixmap_inputs_are_reported_with_the_included_source()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), "Gubb.Qt.Pixmap.Include." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            File.WriteAllBytes(Path.Combine(rootPath, "pixel.png"), Convert.FromBase64String(OnePixelPng));
            string included = Address
                .Replace("class=\"QLineEdit\" name=\"postcode\"", "class=\"QLabel\" name=\"postcode\"")
                .Replace("<property name=\"gubbBindValue\"><string>Postcode</string></property>",
                    "<property name=\"pixmap\"><pixmap>pixel.png</pixmap></property><property name=\"scaledContents\"><bool>true</bool></property>")
                .Replace("<property name=\"gubbBindMode\"><string>two-way</string></property>", "")
                .Replace("<tabstop>next</tabstop><tabstop>postcode</tabstop>", "<tabstop>next</tabstop>");
            File.WriteAllText(Path.Combine(rootPath, "Address.ui"), included);
            string formPath = Path.Combine(rootPath, "Form.ui");
            File.WriteAllText(formPath, IncludedForm());
            using var input = File.OpenRead(formPath);
            var (description, build) = QtUiCompiler.CompileForBuild(input, formPath, rootPath);

            Assert.That(build.Inputs, Is.EqualTo(new[] { "Address.ui", "pixel.png" }));
            int imageIndex = Array.FindIndex(description.Nodes.ToArray(), node => node.Kind == "image");
            Assert.That(description.SourceMap!.Locations.Single(location =>
                location.Kind == CompiledSourceRecordKind.Node && location.OwnerIndex == imageIndex).File,
                Is.EqualTo(Path.Combine(rootPath, "Address.ui")));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [TestCase("<pixmap>missing.png</pixmap>", "<bool>true</bool>", "Could not find file")]
    [TestCase("<pixmap>../outside.png</pixmap>", "<bool>true</bool>", "escapes the project root")]
    [TestCase("<pixmap>pixel.png</pixmap>", "<bool>false</bool>", "scaledContents=true")]
    public void Pixmap_label_errors_keep_the_property_location_without_a_source_map(
        string pixmap, string scaled, string reason)
    {
        string source = Form
            .Replace("class=\"QPushButton\" name=\"left\"", "class=\"QLabel\" name=\"left\"")
            .Replace("<property name=\"text\"><string>Left</string></property>",
                $"<property name=\"pixmap\">{pixmap}</property><property name=\"scaledContents\">{scaled}</property>")
            .Replace("<tabstop>left</tabstop>", "");
        string rootPath = Path.Combine(Path.GetTempPath(), "Gubb.Qt.Pixmap.Error." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            string formPath = Path.Combine(rootPath, "Form.ui");
            File.WriteAllText(formPath, source);
            using var input = File.OpenRead(formPath);
            var error = Assert.Throws<XmlException>(() => QtUiCompiler.CompileForBuild(input, formPath, rootPath, includeSourceMap: false));
            Assert.That(error!.Message, Does.Contain(reason));
            Assert.That(error.LineNumber, Is.GreaterThan(1));
            Assert.That(error.LinePosition, Is.Positive);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Test]
    public void Pixmap_label_without_project_root_fails_at_its_pixmap_property()
    {
        string source = Form
            .Replace("class=\"QPushButton\" name=\"left\"", "class=\"QLabel\" name=\"left\"")
            .Replace("<property name=\"text\"><string>Left</string></property>",
                "<property name=\"pixmap\"><pixmap>missing.png</pixmap></property><property name=\"scaledContents\"><bool>true</bool></property>")
            .Replace("<tabstop>left</tabstop>", "");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.CompileForBuild(input, "Form.ui", projectRoot: null, includeSourceMap: false));
        Assert.That(error!.Message, Does.Contain("requires a project root"));
        Assert.That(error.LineNumber, Is.EqualTo(8));
    }

    [Test]
    public void Pixmap_label_rejects_invalid_png_at_its_property_without_a_source_map()
    {
        string source = Form
            .Replace("class=\"QPushButton\" name=\"left\"", "class=\"QLabel\" name=\"left\"")
            .Replace("<property name=\"text\"><string>Left</string></property>",
                "<property name=\"pixmap\"><pixmap>pixel.png</pixmap></property><property name=\"scaledContents\"><bool>true</bool></property>")
            .Replace("<tabstop>left</tabstop>", "");
        string rootPath = Path.Combine(Path.GetTempPath(), "Gubb.Qt.Pixmap.Invalid." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            File.WriteAllText(Path.Combine(rootPath, "pixel.png"), "not a PNG");
            string formPath = Path.Combine(rootPath, "Form.ui");
            File.WriteAllText(formPath, source);
            using var input = File.OpenRead(formPath);
            var error = Assert.Throws<XmlException>(() => QtUiCompiler.CompileForBuild(input, formPath, rootPath, includeSourceMap: false));
            Assert.That(error!.Message, Does.Contain("not supported"));
            Assert.That(error.LineNumber, Is.EqualTo(8));
            Assert.That(error.LinePosition, Is.Positive);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [TestCase("<property name=\"currentRow\"><number>2</number></property>", "<item><property name=\"text\"><string>A</string></property></item><item><property name=\"text\"><string>B</string></property></item>", "integer from -1 to 1")]
    [TestCase("<property name=\"selectionMode\"><enum>MultiSelection</enum></property>", "", "must be SingleSelection")]
    [TestCase("<property name=\"selectionMode\"><enum>QWidget::SingleSelection</enum></property>", "", "must be SingleSelection")]
    [TestCase("<property name=\"selectionMode\"><enum>QAbstractItemView::MultiSelection</enum></property>", "", "must be SingleSelection")]
    [TestCase("<property name=\"sortingEnabled\"><bool>true</bool></property>", "", "sorting is unsupported")]
    [TestCase("", "<item><property name=\"icon\"><iconset>icon.png</iconset></property></item>", "Unsupported  property 'icon'")]
    [TestCase("", "<item><property name=\"text\"><string>A</string></property><property name=\"checked\"><bool>true</bool></property></item>", "Unsupported  property 'checked'")]
    [TestCase("", "<item><property name=\"text\"><number>4</number></property></item>", "Unsupported <number>")]
    [TestCase("", "<item/>", "requires a text string property")]
    public void List_widget_rejects_unsupported_properties_at_their_xml_location_without_a_source_map(
        string properties, string items, string reason)
    {
        string source = ListForm(properties, items);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(input, "List.ui", includeSourceMap: false));
        Assert.That(error!.Message, Does.Contain(reason));
        Assert.That(error.LineNumber, Is.GreaterThan(1));
        Assert.That(error.LinePosition, Is.Positive);
    }

    [Test]
    public void List_widget_preserves_order_empty_and_duplicate_text_selection_and_one_tab_stop()
    {
        string items = "<item><property name=\"text\"><string>Same</string></property></item>" +
            "<item><property name=\"text\"><string/></property></item>" +
            "<item><property name=\"text\"><string>Same</string></property></item>";
        string source = ListForm("<property name=\"currentRow\"><number>2</number></property>", items,
            "<tabstop>accept</tabstop><tabstop>choices</tabstop>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        CompiledUiDescription description = QtUiCompiler.Compile(input, "List.ui");
        CompiledNodeDefinition listNode = description.Nodes.Single(node => node.Id == "choices");
        Assert.That((listNode.Kind, listNode.Tag, listNode.Content.Count, listNode.Events.Count), Is.EqualTo(("listbox", "ul", 0, 0)));
        Assert.That(description.Nodes, Has.Count.EqualTo(3));

        using var root = new UiRoot();
        using var prepared = CompiledUiLoader.PrepareForRoot(root, description, new Dictionary<string, EventHandler>());
        root.AddChild(prepared.Instance);
        root.SetStyleSheets([prepared.StyleSheet]);
        using var coordinator = new ControlCoordinator(root, static () => { },
            measureText: static (_, _, size, _, _, _, _, _) => new(40, 40, size * 1.2));
        coordinator.Update(new LogicalBounds(0, 0, 300, 120));

        Gubb.Controls.ListBox list = prepared.Instance.Find<Gubb.Controls.ListBox>("choices")!;
        Assert.That(list.Items.Select(row => row.Text), Is.EqualTo(new[] { "Same", "", "Same" }));
        Assert.That(list.SelectedItem, Is.SameAs(list.Items[2]));
        Assert.That(prepared.Instance.FindAll<Gubb.Controls.ListBox>("choices"), Has.Count.EqualTo(1));

        coordinator.SetKeyboardFocus(true);
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(prepared.Instance.Find<Button>("accept")));
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        UiElement? focused = coordinator.CaptureKeyboardFocus().Control;
        while (focused is not null && !ReferenceEquals(focused, list)) focused = focused.Parent;
        Assert.That(focused, Is.SameAs(list));
        coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
        Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(prepared.Instance.Find<Button>("accept")));
    }

    [TestCase("SingleSelection")]
    [TestCase("QAbstractItemView::SingleSelection")]
    [TestCase("QAbstractItemView::SelectionMode::SingleSelection")]
    public void List_widget_accepts_the_supported_single_selection_spellings(string selectionMode)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(ListForm(
            $"<property name=\"selectionMode\"><enum>{selectionMode}</enum></property>")));
        CompiledUiDescription description = QtUiCompiler.Compile(input, "List.ui", includeSourceMap: false);
        using var root = new UiRoot();
        using var prepared = CompiledUiLoader.PrepareForRoot(root, description, new Dictionary<string, EventHandler>());

        Assert.That(prepared.Instance.Find<Gubb.Controls.ListBox>("choices")!.SelectionMode,
            Is.EqualTo(ListBoxSelectionMode.Single));
    }

    [Test]
    public void List_widget_model_validation_errors_point_to_the_widget()
    {
        string items = "<item><property name=\"text\"><string>Invalid&#x9;text</string></property></item>";
        string currentRow = "<property name=\"currentRow\"><number>0</number></property>";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(ListForm(currentRow, items)));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(input, "List.ui", includeSourceMap: false));

        Assert.That(error!.Message, Does.Contain("invalid item text"));
        Assert.That(error.LineNumber, Is.EqualTo(6));
    }

    [Test]
    public void List_widget_defaults_to_single_selection_with_no_current_row()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(ListForm()));
        CompiledUiDescription description = QtUiCompiler.Compile(input, "List.ui");
        using var root = new UiRoot();
        using var prepared = CompiledUiLoader.PrepareForRoot(root, description, new Dictionary<string, EventHandler>());
        Gubb.Controls.ListBox list = prepared.Instance.Find<Gubb.Controls.ListBox>("choices")!;

        Assert.That(list.SelectionMode, Is.EqualTo(ListBoxSelectionMode.Single));
        Assert.That(list.SelectedItem, Is.Null);
        Assert.That(list.Items, Is.Empty);
    }

    [Test]
    public void Included_grids_keep_local_ids_bindings_layout_and_tab_order_per_instance()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), "Gubb.Qt.Include." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            File.WriteAllText(Path.Combine(rootPath, "Address.ui"), Address);
            string formPath = Path.Combine(rootPath, "Form.ui");
            File.WriteAllText(formPath, IncludedForm());
            using var input = File.OpenRead(formPath);
            var (description, build) = QtUiCompiler.CompileForBuild(input, formPath, rootPath);

            Assert.That(build.Inputs, Is.EqualTo(new[] { "Address.ui" }));
            Assert.That(build.Bindings!.Placements.Select(placement => (placement.InstanceId, placement.ModelMember)),
                Is.EqualTo(new[] { ("shipping", "ShippingAddress"), ("billing", "BillingAddress") }));
            Assert.That(build.Bindings.Placements.All(placement => placement.Declarations.Single().TargetId == "postcode"), Is.True);
            Assert.That(description.Nodes.Count(node => node.Id == "postcode"), Is.EqualTo(3));
            Assert.That(description.Nodes.Where(node => node.Id is "shipping" or "billing")
                .All(node => node.IsInstanceBoundary), Is.True);
            Assert.That(description.Rules.Select(rule => rule.DiagnosticSelectorText), Does.Contain(
                ":where(#form) > :where(#shipping) > :where(#postcode)"));
            Assert.That(description.Rules.Select(rule => rule.DiagnosticSelectorText), Does.Contain(
                ":where(#form) > :where(#billing) > :where(#postcode)"));
            Assert.That(description.Rules.Select(rule => rule.DiagnosticSelectorText), Does.Contain(
                ":where(div#form) > :where(#postcode)"));
            int[] postcodeIndexes = description.Nodes.Select((node, index) => (node, index))
                .Where(item => item.node.Id == "postcode").Select(item => item.index).ToArray();
            string[] postcodeSources = description.SourceMap!.Locations
                .Where(location => location.Kind == CompiledSourceRecordKind.Node && postcodeIndexes.Contains(location.OwnerIndex))
                .Select(location => location.File).Distinct().ToArray();
            Assert.That(postcodeSources, Is.EquivalentTo(new[] { formPath, Path.Combine(rootPath, "Address.ui") }));

            using var root = new UiRoot();
            using var prepared = CompiledUiLoader.PrepareForRoot(root, description, new Dictionary<string, EventHandler>());
            root.AddChild(prepared.Instance);
            root.SetStyleSheets([prepared.StyleSheet]);
            using var coordinator = new ControlCoordinator(root, static () => { },
                measureText: static (_, _, size, _, _, _, _, _) => new(40, 40, size * 1.2));
            coordinator.Update(new LogicalBounds(0, 0, 400, 160));

            IReadOnlyList<TextBox> postcodes = prepared.Instance.FindAll<TextBox>("postcode");
            IReadOnlyList<Button> nextButtons = prepared.Instance.FindAll<Button>("next");
            Assert.That(postcodes, Has.Count.EqualTo(3));
            Assert.That(nextButtons, Has.Count.EqualTo(2));
            Assert.That(root.TryGetLayoutBounds(postcodes[0], out var shippingBounds), Is.True);
            Assert.That(root.TryGetLayoutBounds(postcodes[1], out var billingBounds), Is.True);
            Assert.That(shippingBounds.BorderBox.X, Is.LessThan(billingBounds.BorderBox.X));
            Assert.That(billingBounds.BorderBox.X, Is.GreaterThanOrEqualTo(shippingBounds.BorderBox.Right));

            coordinator.SetKeyboardFocus(true);
            coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(nextButtons[0]));
            coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(postcodes[0]));
            coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(nextButtons[1]));
            coordinator.KeyboardNavigationKeyPressed(EditorKey.Tab, false, false, false, false, false);
            Assert.That(coordinator.CaptureKeyboardFocus().Control, Is.SameAs(postcodes[1]));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Test]
    public void Included_form_paths_require_a_root_and_report_the_included_file_without_a_source_map()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), "Gubb.Qt.Include.Errors." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            string formPath = Path.Combine(rootPath, "Form.ui");
            File.WriteAllText(formPath, IncludedForm("Missing.ui"));
            using (var input = File.OpenRead(formPath))
            {
                var error = Assert.Throws<XmlException>(() =>
                    QtUiCompiler.CompileForBuild(input, formPath, projectRoot: null, includeSourceMap: false));
                Assert.That(error!.Message, Does.Contain("gubbSource requires a project root"));
            }

            using (var input = File.OpenRead(formPath))
            {
                var error = Assert.Throws<HtmlCompilationException>(() =>
                    QtUiCompiler.CompileForBuild(input, formPath, rootPath, includeSourceMap: false));
                Assert.That(error!.File, Is.EqualTo(formPath));
                Assert.That(error.Message, Does.Contain(Path.Combine(rootPath, "Missing.ui")));
                Assert.That(error.Line, Is.GreaterThan(0));
                Assert.That(error.Column, Is.GreaterThan(0));
            }

            File.WriteAllText(formPath, IncludedForm("../outside.ui"));
            using (var input = File.OpenRead(formPath))
            {
                var error = Assert.Throws<XmlException>(() =>
                    QtUiCompiler.CompileForBuild(input, formPath, rootPath, includeSourceMap: false));
                Assert.That(error!.Message, Does.Contain("escapes the project root"));
            }

            File.WriteAllText(Path.Combine(rootPath, "Address.ui"), "<ui version=\"4.0\"><widget></ui>");
            File.WriteAllText(formPath, IncludedForm());
            using (var input = File.OpenRead(formPath))
            {
                var error = Assert.Throws<HtmlCompilationException>(() =>
                    QtUiCompiler.CompileForBuild(input, formPath, rootPath, includeSourceMap: false));
                Assert.That(error!.File, Is.EqualTo(Path.Combine(rootPath, "Address.ui")));
                Assert.That(error.Line, Is.GreaterThan(0));
            }
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Test]
    public void Parent_tabstops_cannot_address_controls_inside_included_grids()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), "Gubb.Qt.Include.Tabs." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            File.WriteAllText(Path.Combine(rootPath, "Address.ui"), Address);
            string formPath = Path.Combine(rootPath, "Form.ui");
            File.WriteAllText(formPath, IncludedForm(tabstops: "<tabstop>next</tabstop><tabstop>postcode</tabstop><tabstop>submit</tabstop>"));
            using var input = File.OpenRead(formPath);
            var error = Assert.Throws<XmlException>(() =>
                QtUiCompiler.CompileForBuild(input, formPath, rootPath, includeSourceMap: false));
            Assert.That(error!.Message, Does.Contain("Tab stop 'next'"));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [TestCase("Not-Qualified", false, "gubbModelType")]
    [TestCase("Quantity.Draft", true, "gubbBindValue")]
    public void Binding_semantic_errors_keep_their_source_location_without_a_source_map(
        string value, bool invalidMember, string locationProperty)
    {
        string source = Fields.Replace("<widget class=\"QWidget\" name=\"fields\">",
            "<widget class=\"QWidget\" name=\"fields\">\n  <property name=\"gubbModelType\"><string>Example.QuoteModel</string></property>");
        if (!invalidMember)
            source = source.Replace("Example.QuoteModel", value);
        else
            source = source.Replace("<property name=\"text\"><string>2</string></property>",
                "<property name=\"text\"><string>2</string></property>\n             <property name=\"gubbBindValue\"><string>" + value + "</string></property>");

        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(input, "Invalid.ui", includeSourceMap: false));
        int expectedLine = Array.FindIndex(source.Split('\n'), line => line.Contains(locationProperty, StringComparison.Ordinal)) + 1;
        Assert.That(error!.LineNumber, Is.EqualTo(expectedLine));
        Assert.That(error.Message, Does.Contain(invalidMember ? "one C# property" : "qualified C# model type"));
    }

    [Test]
    public void Button_binding_declarations_keep_caption_enabled_command_and_parameter_independent()
    {
        string source = Form.Replace("<widget class=\"QWidget\" name=\"actions\">",
                "<widget class=\"QWidget\" name=\"actions\"><property name=\"gubbModelType\"><string>Example.ActionsModel</string></property>")
            .Replace("<property name=\"text\"><string>Left</string></property>",
                "<property name=\"text\"><string>Left</string></property>" +
                "<property name=\"gubbBindCaption\"><string>Caption</string></property>" +
                "<property name=\"gubbBindIsEnabled\"><string>CanSave</string></property>" +
                "<property name=\"gubbBindCommand\"><string>SaveCommand</string></property>" +
                "<property name=\"gubbBindCommandParameter\"><string>SaveParameter</string></property>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var (description, result) = QtUiCompiler.CompileForBuild(input, "Actions.ui", projectRoot: null, includeSourceMap: false);

        FormBinding[] bindings = result.Bindings!.Declarations.ToArray();
        Assert.That(bindings.Select(binding => (binding.TargetId, binding.Slot, binding.PropertyName, binding.Mode)),
            Is.EquivalentTo(new[]
            {
                ("left", "caption", "Caption", "one-way"),
                ("left", "enabled", "CanSave", "one-way"),
                ("left", "command", "SaveCommand", "one-way"),
                ("left", "command-parameter", "SaveParameter", "one-way")
            }));
        Assert.That(result.Bindings.GenerateCSharp(description, "Example.ActionBindings"),
            Does.Contain("m => m.SaveCommand").And.Contain("CommandParameter").And.Contain("BindOneWayOwned"));
    }

    [Test]
    public void Editable_bindings_default_to_two_way_and_legacy_mode_rejects_multiple_properties()
    {
        string fields = Fields.Replace("<widget class=\"QWidget\" name=\"fields\">",
                "<widget class=\"QWidget\" name=\"fields\"><property name=\"gubbModelType\"><string>Example.QuoteModel</string></property>")
            .Replace("<property name=\"text\"><string>2</string></property>",
                "<property name=\"text\"><string>2</string></property><property name=\"gubbBindValue\"><string>Quantity</string></property><property name=\"gubbBindValueMode\"><string>one-way</string></property><property name=\"gubbBindIsEnabled\"><string>CanEdit</string></property>")
            .Replace("<property name=\"checked\"><bool>true</bool></property>",
                "<property name=\"checked\"><bool>true</bool></property><property name=\"gubbBindChecked\"><string>Gift</string></property>");
        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(fields)))
        {
            var (_, result) = QtUiCompiler.CompileForBuild(input, "Fields.ui", projectRoot: null, includeSourceMap: false);
            Assert.That(result.Bindings!.Declarations.Select(binding => (binding.Slot, binding.Mode)),
                Is.EquivalentTo(new[] { ("value", "one-way"), ("checked", "two-way"), ("enabled", "one-way") }));
        }

        string ambiguous = Form.Replace("<widget class=\"QWidget\" name=\"actions\">",
                "<widget class=\"QWidget\" name=\"actions\"><property name=\"gubbModelType\"><string>Example.ActionsModel</string></property>")
            .Replace("<property name=\"text\"><string>Left</string></property>",
                "<property name=\"text\"><string>Left</string></property><property name=\"gubbBindCaption\"><string>Caption</string></property><property name=\"gubbBindIsEnabled\"><string>CanSave</string></property><property name=\"gubbBindMode\"><string>one-way</string></property>");
        using var ambiguousInput = new MemoryStream(Encoding.UTF8.GetBytes(ambiguous));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.CompileForBuild(
            ambiguousInput, "Actions.ui", projectRoot: null, includeSourceMap: false));
        Assert.That(error!.Message, Does.Contain("ambiguous when a widget declares multiple properties"));
    }

    [Test]
    public void Button_cannot_declare_both_a_click_handler_and_bound_command()
    {
        string source = Form.Replace("<widget class=\"QWidget\" name=\"actions\">",
                "<widget class=\"QWidget\" name=\"actions\"><property name=\"gubbModelType\"><string>Example.ActionsModel</string></property>")
            .Replace("<property name=\"text\"><string>Left</string></property>",
                "<property name=\"text\"><string>Left</string></property><property name=\"gubbClick\"><string>Save</string></property><property name=\"gubbBindCommand\"><string>SaveCommand</string></property>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.CompileForBuild(
            input, "Actions.ui", projectRoot: null, includeSourceMap: false));
        Assert.That(error!.Message, Does.Contain("both a Click handler and a bound command"));
    }

    [Test]
    public void Declared_Qt_widget_class_compiles_to_its_registered_component_key()
    {
        var declarations = new GubbComponentDeclarations(
        [
            new GubbComponentDeclaration("example.indicator", "Example.Controls", "Example.Controls.IndicatorButton",
                [new ComponentMarkupName("qt", "QIndicatorButton")], [])
        ]);
        string source = Form.Replace("class=\"QPushButton\" name=\"left\"", "class=\"QIndicatorButton\" name=\"left\"")
            .Replace("<property name=\"text\"><string>Left</string></property>", "")
            .Replace("<tabstop>right</tabstop><tabstop>left</tabstop>", "<tabstop>right</tabstop>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var (description, result) = QtUiCompiler.CompileForBuild(input, "Actions.ui", projectRoot: null,
            includeSourceMap: false, componentDeclarations: declarations);

        CompiledNodeDefinition component = description.Nodes.Single(node => node.Id == "left");
        Assert.That(component.Kind, Is.EqualTo("component"));
        Assert.That(component.Properties.Single(property => property.Key == "component-key").Value.Value,
            Is.EqualTo("example.indicator"));
        Assert.That(result.Bindings, Is.Null);
    }

    [Test]
    public void Registered_component_takes_precedence_over_a_new_stock_widget_mapping()
    {
        var declarations = new GubbComponentDeclarations(
        [
            new GubbComponentDeclaration("example.rating", "Example.Controls", "Example.Controls.RatingControl",
                [new ComponentMarkupName("qt", "GubbRating")], []),
            new GubbComponentDeclaration("example.button", "Example.Controls", "Example.Controls.CustomButton",
                [new ComponentMarkupName("qt", "QPushButton")], [])
        ]);
        const string declaration = "<customwidgets><customwidget><class>GubbRating</class>" +
            "<extends>QPushButton</extends><header>GubbRating.h</header></customwidget></customwidgets>";
        string source = Form.Replace("<class>Actions</class>", "<class>Actions</class>" + declaration)
            .Replace("class=\"QPushButton\" name=\"left\"", "class=\"GubbRating\" name=\"left\"")
            .Replace("<property name=\"text\"><string>Left</string></property>", "")
            .Replace("<tabstop>right</tabstop><tabstop>left</tabstop>", "<tabstop>right</tabstop>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        CompiledUiDescription description = QtUiCompiler.CompileForBuild(input, "Actions.ui", projectRoot: null,
            includeSourceMap: false, componentDeclarations: declarations).Description;
        CompiledNodeDefinition component = description.Nodes.Single(node => node.Id == "left");

        Assert.That(component.Kind, Is.EqualTo("component"));
        Assert.That(component.Properties.Single(property => property.Key == "component-key").Value.Value,
            Is.EqualTo("example.rating"));
        Assert.That(description.Nodes.Single(node => node.Id == "right").Kind, Is.EqualTo("button"));
    }

    [Test]
    public void Promoted_GubbRating_compiles_with_default_style_and_tab_order()
    {
        string source = Form
            .Replace("<class>Actions</class>", "<class>Actions</class><customwidgets><customwidget><class>GubbRating</class><extends>QWidget</extends><header>GubbRating.h</header></customwidget></customwidgets>")
            .Replace("class=\"QPushButton\" name=\"left\"", "class=\"GubbRating\" name=\"left\"")
            .Replace("<property name=\"text\"><string>Left</string></property>", "<property name=\"gubbMaximum\"><number>3</number></property><property name=\"gubbValue\"><number>7</number></property>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        CompiledUiDescription description = QtUiCompiler.Compile(input, "Actions.ui", includeSourceMap: false);
        CompiledNodeDefinition definition = description.Nodes.Single(node => node.Id == "left");

        Assert.That(definition.Kind, Is.EqualTo("rating"));
        Assert.That(definition.Tag, Is.EqualTo("div"));
        Assert.That(definition.Classes.Count(value => value == "gubb-rating"), Is.EqualTo(1));
        Assert.That(definition.Properties.Select(property => property.Key), Is.EquivalentTo(new[] { "maximum", "value" }));
        Assert.That(description.Nodes.Skip(1).Select(node => node.Id), Is.EqualTo(new[] { "right", "left" }));

        using var root = new UiRoot();
        using var form = CompiledUiLoader.PrepareForRoot(root, description, new Dictionary<string, EventHandler>());
        Rating rating = form.Instance.Find<Rating>("left")!;
        Assert.That((rating.Maximum, rating.Value), Is.EqualTo((3, 3)));
    }

    [TestCase("<customwidget><class>GubbRating</class><extends>QPushButton</extends><header>GubbRating.h</header></customwidget>", "must extend QWidget")]
    [TestCase("<customwidget><class>GubbRating</class><extends>QWidget</extends><header>GubbRating.h</header></customwidget><customwidget><class>GubbRating</class><extends>QWidget</extends></customwidget>", "Duplicate custom widget class")]
    public void Promoted_Qt_widget_declarations_validate_the_base_and_class_name(string declaration, string expectedError)
    {
        string source = Form.Replace("<class>Actions</class>", $"<class>Actions</class><customwidgets>{declaration}</customwidgets>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        XmlException error = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(input, "Actions.ui", includeSourceMap: false))!;

        Assert.That(error.Message, Does.Contain(expectedError));
    }

    [Test]
    public void Qt_scalar_stock_widgets_compile_to_their_existing_Gubb_kinds()
    {
        (string WidgetClass, string Properties, string Kind, string Tag)[] cases =
        [
            ("QRadioButton", "<property name=\"text\"><string/></property><property name=\"gubbGroup\"><string>delivery</string></property>", "radiobutton", "input"),
            ("QPushButton", "<property name=\"text\"><string>Favourite</string></property><property name=\"checkable\"><bool>true</bool></property>", "togglebutton", "button"),
            ("QPlainTextEdit", "<property name=\"plainText\"><string>First&#10;Second</string></property>" +
                "<property name=\"readOnly\"><bool>true</bool></property>" +
                "<property name=\"lineWrapMode\"><enum>QPlainTextEdit::WidgetWidth</enum></property>", "textarea", "textarea"),
            ("QSpinBox", "<property name=\"minimum\"><number>-4</number></property><property name=\"maximum\"><number>20</number></property><property name=\"value\"><number>8</number></property>", "numericupdown", "div"),
            ("QSlider", "<property name=\"orientation\"><enum>Qt::Horizontal</enum></property><property name=\"maximum\"><number>20</number></property><property name=\"value\"><number>8</number></property>", "slider", "input"),
            ("QProgressBar", "<property name=\"minimum\"><number>0</number></property><property name=\"maximum\"><number>200</number></property><property name=\"value\"><number>100</number></property>", "progress", "progress"),
            ("GubbRangeSlider", "<property name=\"lowerValue\"><number>10</number></property><property name=\"upperValue\"><number>40</number></property>", "rangeslider", "div"),
            ("GubbSplitButton", "<property name=\"text\"><string>Run</string></property><property name=\"gubbClick\"><string>Run</string></property>", "splitbutton", "button"),
            ("GubbLinkLabel", "<property name=\"text\"><string>Help</string></property><property name=\"gubbClick\"><string>Help</string></property>", "linklabel", "span"),
            ("QDateEdit", "<property name=\"date\"><date><year>2026</year><month>12</month><day>23</day></date></property>", "datepicker", "div"),
            ("QTimeEdit", "<property name=\"time\"><time><hour>9</hour><minute>30</minute><second>0</second></time></property>", "timepicker", "div"),
            ("QCalendarWidget", "<property name=\"selectedDate\"><date><year>2026</year><month>12</month><day>23</day></date></property>", "calendar", "div"),
            ("GubbColourField", "<property name=\"text\"><string>#204060</string></property>", "colourfield", "div"),
            ("GubbColourPicker", "<property name=\"selectedColour\"><color><red>32</red><green>64</green><blue>96</blue><alpha>255</alpha></color></property>", "colourpicker", "div")
        ];

        foreach ((string widgetClass, string properties, string expectedKind, string expectedTag) in cases)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(StockWidgetForm(widgetClass, properties)));
            CompiledUiDescription description = QtUiCompiler.Compile(input, "Stock.ui", includeSourceMap: false);
            CompiledNodeDefinition node = description.Nodes.Single(item => item.Id == "control");

            Assert.That((node.Kind, node.Tag), Is.EqualTo((expectedKind, expectedTag)), widgetClass);
            if (widgetClass == "QPlainTextEdit")
                Assert.That(node.Properties.Single(property => property.Key == "word-wrap").Value.Value, Is.EqualTo(true));
            using var root = new UiRoot();
            using var form = CompiledUiLoader.PrepareForRoot(root, description,
                new Dictionary<string, EventHandler>
                {
                    ["Run"] = static (_, _) => { },
                    ["Help"] = static (_, _) => { }
                });
            Assert.That(form.Instance.Find<UiElement>("control"), Is.Not.Null, widgetClass);
        }
    }

    [Test]
    public void Tabstops_include_new_focusable_model_controls()
    {
        string source = Form.Replace("class=\"QPushButton\" name=\"left\"", "class=\"QComboBox\" name=\"left\"")
            .Replace("<property name=\"text\"><string>Left</string></property>", "");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        CompiledUiDescription description = QtUiCompiler.Compile(input, "Choices.ui", includeSourceMap: false);

        Assert.That(description.Nodes.Skip(1).Select(node => node.Id), Is.EqualTo(new[] { "right", "left" }));
    }

    [Test]
    public void Label_buddy_can_name_a_field_inside_a_container()
    {
        const string source = """
            <ui version="4.0">
             <class>Fields</class>
             <widget class="QWidget" name="form">
              <layout class="QGridLayout" name="grid">
               <item row="0" column="0">
                <widget class="QLabel" name="caption">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="text"><string>Quantity</string></property>
                 <property name="buddy"><cstring>quantity</cstring></property>
                </widget>
               </item>
               <item row="0" column="1">
                <widget class="QGroupBox" name="group">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="title"><string>Quantity</string></property>
                 <widget class="QLineEdit" name="quantity">
                  <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                  <property name="text"><string/></property>
                 </widget>
                </widget>
               </item>
              </layout>
             </widget>
            </ui>
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        CompiledUiDescription description = QtUiCompiler.Compile(input, "Fields.ui", includeSourceMap: false);

        Assert.That(description.Nodes.Single(node => node.Id == "caption").Properties
            .Single(property => property.Key == "label-for").Value.Value, Is.EqualTo("quantity"));
    }

    [Test]
    public void Checked_radio_groups_include_controls_inside_containers()
    {
        const string source = """
            <ui version="4.0">
             <class>Delivery</class>
             <widget class="QWidget" name="form">
              <layout class="QGridLayout" name="grid">
               <item row="0" column="0">
                <widget class="QGroupBox" name="first">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="title"><string>Standard</string></property>
                 <widget class="QRadioButton" name="standard">
                  <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                  <property name="text"><string/></property>
                  <property name="checked"><bool>true</bool></property>
                  <property name="gubbGroup"><string>delivery</string></property>
                 </widget>
                </widget>
               </item>
               <item row="0" column="1">
                <widget class="QGroupBox" name="second">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="title"><string>Express</string></property>
                 <widget class="QRadioButton" name="express">
                  <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                  <property name="text"><string/></property>
                  <property name="checked"><bool>true</bool></property>
                  <property name="gubbGroup"><string>delivery</string></property>
                 </widget>
                </widget>
               </item>
              </layout>
             </widget>
            </ui>
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        XmlException error = Assert.Throws<XmlException>(() =>
            QtUiCompiler.Compile(input, "Delivery.ui", includeSourceMap: false))!;

        Assert.That(error.Message, Does.Contain("already has an initially checked member"));
    }

    [Test]
    public void Qt_radio_button_uses_an_explicit_group_and_accepts_a_label_buddy()
    {
        string source = Form
            .Replace("class=\"QPushButton\" name=\"left\"", "class=\"QRadioButton\" name=\"left\"")
            .Replace("<property name=\"text\"><string>Left</string></property>", "<property name=\"text\"><string/></property><property name=\"gubbGroup\"><string>delivery</string></property>")
            .Replace("class=\"QPushButton\" name=\"right\"", "class=\"QLabel\" name=\"right\"")
            .Replace("<property name=\"text\"><string>Right</string></property>", "<property name=\"text\"><string>Standard delivery</string></property><property name=\"buddy\"><cstring>left</cstring></property>")
            .Replace("<tabstop>right</tabstop><tabstop>left</tabstop>", "<tabstop>left</tabstop>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        CompiledUiDescription description = QtUiCompiler.Compile(input, "Delivery.ui", includeSourceMap: false);
        CompiledNodeDefinition radio = description.Nodes.Single(node => node.Id == "left");

        Assert.That(radio.Kind, Is.EqualTo("radiobutton"));
        Assert.That(radio.Content, Is.Empty);
        Assert.That(radio.Properties.Single(property => property.Key == "group-key").Value.Value, Is.EqualTo("delivery"));
        Assert.That(description.Nodes.Single(node => node.Id == "right").Properties.Single(property => property.Key == "label-for").Value.Value,
            Is.EqualTo("left"));
    }

    [TestCase("<property name=\"text\"><string/></property>", "requires a non-blank gubbGroup")]
    [TestCase("<property name=\"text\"><string>Delivery</string></property><property name=\"gubbGroup\"><string>delivery</string></property>", "captions are unsupported")]
    public void Qt_radio_button_requires_a_group_and_an_empty_caption(string properties, string expectedError)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(StockWidgetForm("QRadioButton", properties)));

        XmlException error = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(input, "Radio.ui", includeSourceMap: false))!;

        Assert.That(error.Message, Does.Contain(expectedError));
    }

    private static string StockWidgetForm(string widgetClass, string properties)
    {
        string customWidgets = widgetClass.StartsWith("Gubb", StringComparison.Ordinal)
            ? $"<customwidgets><customwidget><class>{widgetClass}</class><extends>QWidget</extends><header>{widgetClass}.h</header></customwidget></customwidgets>"
            : "";
        return $$"""
            <ui version="4.0">
             <class>StockForm</class>
             {{customWidgets}}
             <widget class="QWidget" name="form">
              <layout class="QGridLayout" name="grid">
               <item row="0" column="0">
                <widget class="{{widgetClass}}" name="control">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 {{properties}}
                </widget>
               </item>
              </layout>
             </widget>
            </ui>
            """;
    }

    [Test]
    public void Declared_component_properties_use_shared_binding_slots_and_descriptor_defaults()
    {
        var declarations = new GubbComponentDeclarations(
        [
            new GubbComponentDeclaration("example.indicator", "Example.Controls", "Example.Controls.IndicatorButton",
                [new ComponentMarkupName("qt", "QIndicatorButton")],
                [new GubbBindableProperty("IsOn", null), new GubbBindableProperty("Value", null)])
        ]);
        string source = Form.Replace("<widget class=\"QWidget\" name=\"actions\">",
                "<widget class=\"QWidget\" name=\"actions\"><property name=\"gubbModelType\"><string>Example.ActionsModel</string></property>")
            .Replace("class=\"QPushButton\" name=\"left\"", "class=\"QIndicatorButton\" name=\"left\"")
            .Replace("<property name=\"text\"><string>Left</string></property>",
                "<property name=\"gubbBindIsOn\"><string>Selected</string></property><property name=\"gubbBindValue\"><string>Count</string></property><property name=\"gubbBindIsEnabled\"><string>CanEnable</string></property>")
            .Replace("<tabstop>right</tabstop><tabstop>left</tabstop>", "<tabstop>right</tabstop>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var (_, result) = QtUiCompiler.CompileForBuild(input, "Actions.ui", projectRoot: null,
            includeSourceMap: false, componentDeclarations: declarations);

        Assert.That(result.Bindings!.Declarations.Select(binding => (binding.Slot, binding.PropertyName, binding.Mode)),
            Is.EquivalentTo(new[] { ("is-on", "Selected", "one-way"), ("value", "Count", "one-way"), ("enabled", "CanEnable", "one-way") }));
    }

    [Test]
    public void Declared_component_properties_reject_both_binding_mode_attributes()
    {
        var declarations = new GubbComponentDeclarations(
        [
            new GubbComponentDeclaration("example.indicator", "Example.Controls", "Example.Controls.IndicatorButton",
                [new ComponentMarkupName("qt", "QIndicatorButton")],
                [new GubbBindableProperty("IsOn", null)])
        ]);
        string source = Form.Replace("<widget class=\"QPushButton\" name=\"left\">",
                "<widget class=\"QIndicatorButton\" name=\"left\"><property name=\"gubbBindMode\"><string>one-way</string></property>")
            .Replace("<property name=\"text\"><string>Left</string></property>",
                "<property name=\"gubbBindIsOn\"><string>Selected</string></property><property name=\"gubbBindIsOnMode\"><string>one-way</string></property>")
            .Replace("<tabstop>right</tabstop><tabstop>left</tabstop>", "<tabstop>right</tabstop>");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        XmlException error = Assert.Throws<XmlException>(() => QtUiCompiler.CompileForBuild(input, "Actions.ui",
            projectRoot: null, includeSourceMap: false, componentDeclarations: declarations))!;

        Assert.That(error.Message, Does.Contain("gubbBindIsOnMode cannot be combined with gubbBindMode"));
        int modeOffset = source.IndexOf("<property name=\"gubbBindIsOnMode\"", StringComparison.Ordinal);
        Assert.That(error.LineNumber, Is.EqualTo(source[..modeOffset].Count(character => character == '\n') + 1));
    }

    [TestCase("", new string[0])]
    [TestCase(" primary   primary active ", new[] { "primary", "active" })]
    public void Optional_class_tokens_match_the_other_form_compilers(string classes, string[] expected)
    {
        string source = Form.Replace("<layout class=", $"<property name=\"gubbClass\"><string>{classes}</string></property><layout class=");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var form = QtUiCompiler.Compile(input, "Actions.ui", includeSourceMap: false);
        Assert.That(form.Nodes[form.RootNodeIndex].Classes, Is.EqualTo(expected));
        Assert.That(form.SourceMap, Is.Null);
    }

    [Test]
    public void Label_auto_text_cannot_turn_markup_into_a_literal_caption()
    {
        string source = Form.Replace("QPushButton", "QLabel").Replace(">Left<", ">&lt;b&gt;Left&lt;/b&gt;<");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(input, "Actions.ui", includeSourceMap: false));
        Assert.That(error!.Message, Does.Contain("rich text"));
        Assert.That(error.LineNumber, Is.EqualTo(8));
    }

    [Test]
    public void Label_buddy_mnemonics_are_rejected_until_keyboard_activation_is_supported()
    {
        string source = Form.Replace("QPushButton", "QLabel").Replace(">Left<", ">&amp;Left<");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(input, "Actions.ui", includeSourceMap: false));
        Assert.That(error!.Message, Does.Contain("QLabel mnemonic captions"));
        Assert.That(error.LineNumber, Is.EqualTo(8));
    }

    [Test]
    public void Label_buddy_can_name_a_field_that_follows_it_in_the_grid()
    {
        string source = Form
            .Replace("class=\"QPushButton\" name=\"left\"", "class=\"QLabel\" name=\"caption\"")
            .Replace("<property name=\"text\"><string>Left</string></property>",
                "<property name=\"text\"><string>Left</string></property><property name=\"buddy\"><cstring>right</cstring></property>")
            .Replace("class=\"QPushButton\" name=\"right\"", "class=\"QLineEdit\" name=\"right\"")
            .Replace("<tabstop>left</tabstop>", "");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var description = QtUiCompiler.Compile(input, "Fields.ui");

        using var root = new UiRoot();
        using var form = CompiledUiLoader.PrepareForRoot(root, description, new Dictionary<string, EventHandler>());
        root.AddChild(form.Instance);
        Assert.That(form.Instance.Find<Label>("caption")!.Target, Is.SameAs(form.Instance.Find<TextBox>("right")));
    }

    [TestCase("<string/>", "<string>Gift</string>", "QCheckBox captions")]
    [TestCase("<property name=\"checked\"><bool>true</bool></property>", "<property name=\"checked\"><bool>true</bool></property><property name=\"tristate\"><bool>true</bool></property>", "tristate")]
    [TestCase("<cstring>quantity</cstring>", "<cstring>missing</cstring>", "must name a QLineEdit, QCheckBox or QRadioButton")]
    [TestCase("<property name=\"text\"><string>2</string></property>", "<property name=\"text\"><string>2</string></property><property name=\"checked\"><bool>true</bool></property>", "Unsupported QLineEdit property 'checked'")]
    public void Unsupported_checkbox_and_buddy_metadata_has_source_diagnostics(string before, string after, string reason)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Fields.Replace(before, after)));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(input, "Fields.ui", includeSourceMap: false));
        Assert.That(error!.Message, Does.Contain(reason));
        Assert.That(error.LineNumber, Is.GreaterThan(1));
        Assert.That(error.LinePosition, Is.Positive);
    }

    [Test]
    public void QLineEdit_rejects_unicode_line_separators_at_the_text_value()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Fields.Replace("<string>2</string>", "<string>2&#x2028;3</string>")));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(input, "Fields.ui", includeSourceMap: false));
        Assert.That(error!.Message, Does.Contain("Unicode line separators"));
        Assert.That(error.LineNumber, Is.EqualTo(8));
    }

    [TestCase("Expanding", "Fixed", "Expanding")]
    [TestCase("<property name=\"sizePolicy\"><sizepolicy hsizetype=\"Expanding\" vsizetype=\"Expanding\"/></property>", "", "size policy")]
    [TestCase(">Left<", ">&amp;Left<", "mnemonics")]
    [TestCase(">Left<", ">Left &amp;&amp; Right<", "ampersands")]
    [TestCase("<widget class=\"QPushButton\" name=\"left\">", "<widget class=\"QLabel\" name=\"left\"><property name=\"gubbClick\"><string>test</string></property>", "gubbClick")]
    [TestCase("column=\"1\"", "column=\"2\"", "gaps")]
    [TestCase("column=\"1\"", "column=\"0\"", "overlapping")]
    [TestCase("column=\"1\"", "column=\"1\" rowspan=\"2\"", "row spans")]
    [TestCase("name=\"right\"", "name=\"left\"", "Duplicate object name")]
    [TestCase("name=\"text\"", "name=\"styleSheet\"", "styleSheet")]
    [TestCase("QGridLayout", "QFormLayout", "QGridLayout")]
    [TestCase("<connections/>", "<connections><connection/></connections>", "connection")]
    [TestCase("<tabstop>left</tabstop>", "<tabstop>right</tabstop>", "exactly once")]
    [TestCase("QPushButton", "QDial", "QDial")]
    [TestCase("<string>Left</string>", "<string>&amp;Left</string>", "mnemonics")]
    public void Unsupported_input_reports_the_source_position_without_a_map(string before, string after, string reason)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Form.Replace(before, after)));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(input, "Actions.ui", includeSourceMap: false));
        Assert.That(error!.Message, Does.Contain(reason));
        Assert.That(error.LineNumber, Is.GreaterThan(1));
        Assert.That(error.LinePosition, Is.Positive);
    }

    private static string SearchBindingForm(string resource, params string[] bindingProperties) => $$"""
        <ui version="4.0">
         <class>SearchForm</class>
         <widget class="QWidget" name="searchForm">
          <property name="gubbModelType"><string>Example.SearchModel</string></property>
          <layout class="QGridLayout" name="grid">
           <item row="0" column="0">
            <widget class="QWidget" name="searchBox">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="gubbSource"><string>{{resource}}</string></property>
        {{string.Join(Environment.NewLine, bindingProperties.Select(property => "             " + property))}}
            </widget>
           </item>
          </layout>
         </widget>
         <connections/>
        </ui>
        """;
}
