using System.Text.Json;
using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;
using static Gubb.Html.Conformance.AuthoredHtmlLoweringAssertions;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class AuthoredMenuLoweringCoverageTests
{
    [Test]
    public void MenuActionsSeparatorsAndOneLevelSubmenusLowerIntoRoundTrippedMetadata()
    {
        const string html = """
            <div>
              <ul id="app-menu" data-gubb-menubar="true" role="menubar" aria-label="Application">
                <li role="none">
                  <button type="button" id="file-menu" role="menuitem" aria-haspopup="menu" aria-expanded="false">File</button>
                  <ul role="menu" aria-labelledby="file-menu" hidden>
                    <li role="none"><button type="button" role="menuitem" data-gubb-command="file.open">Open</button></li>
                    <li role="separator"></li>
                    <li role="none">
                      <button type="button" role="menuitem" aria-haspopup="menu" aria-expanded="false">Recent</button>
                      <ul role="menu" aria-label="Recent files">
                        <li role="none"><button type="button" role="menuitem" data-gubb-command="file.recent.one">One</button></li>
                        <li role="separator"></li>
                        <li role="none"><button type="button" role="menuitem" data-gubb-command="file.recent.two">Two</button></li>
                      </ul>
                    </li>
                  </ul>
                </li>
              </ul>
            </div>
            """;

        CompiledUiDescription compiled = HtmlUiCompiler.Compile(html, "menu.html");
        CompiledNodeDefinition bar = Node(compiled, "app-menu");
        CompiledNodeDefinition header = Node(compiled, "file-menu");
        Assert.That(bar.Properties.Single(property => property.Key == "authored-menu-layout").Value.Value, Is.EqualTo("bar"));
        Assert.That(header.Kind, Is.EqualTo("button"));
        CompiledNodeDefinition topItem = compiled.Nodes.Single(node =>
            node.Properties.Any(property => property.Key == "authored-menu-layout" && Equals(property.Value.Value, "item")));
        Assert.That(topItem.Tag, Is.EqualTo("li"));
        string json = StringProperty(header, "authored-menu");
        using (JsonDocument model = JsonDocument.Parse(json))
        {
            JsonElement headerModel = model.RootElement.GetProperty("headers")[0];
            Assert.That(headerModel.GetProperty("id").GetString(), Is.EqualTo("file-menu"));
            Assert.That(headerModel.GetProperty("label").GetString(), Is.EqualTo("File"));
            Assert.That(headerModel.GetProperty("popupHidden").GetBoolean(), Is.True);
            JsonElement items = headerModel.GetProperty("items");
            Assert.That(items.GetArrayLength(), Is.EqualTo(3));
            Assert.That(items[0].GetProperty("command").GetString(), Is.EqualTo("file.open"));
            Assert.That(items[1].GetProperty("type").GetString(), Is.EqualTo("separator"));
            Assert.That(items[2].GetProperty("type").GetString(), Is.EqualTo("submenu"));
            Assert.That(items[2].GetProperty("ariaLabel").GetString(), Is.EqualTo("Recent files"));
            Assert.That(items[2].GetProperty("items")[1].GetProperty("type").GetString(), Is.EqualTo("separator"));
        }

        CompiledUiDescription decoded = RoundTrip(compiled);
        Assert.That(StringProperty(Node(decoded, "file-menu"), "authored-menu"), Is.EqualTo(json));
    }

    [TestCase("<ul id=\"menu\" data-gubb-menubar=\"true\"><li role=\"none\"><button id=\"head\">H</button><ul role=\"menu\"><li role=\"none\"><button role=\"menuitem\" data-gubb-command=\"bad key\">Run</button></li></ul></li></ul>", "The root element must be div.")]
    [TestCase("<div><section><ul id=\"menu\" data-gubb-menubar=\"true\"></ul></section></div>", "single direct-child ul")]
    [TestCase("<div><ul id=\"menu\" data-gubb-menubar=\"true\"><li role=\"none\"><button id=\"head\" role=\"menuitem\">H</button><ul role=\"menu\"><li role=\"none\"><button role=\"menuitem\" data-gubb-command=\"bad key\">Run</button></li></ul></li></ul></div>", "data-gubb-command must be")]
    [TestCase("<div><ul id=\"menu\" data-gubb-menubar=\"true\"><li role=\"none\"><button id=\"head\" role=\"menuitem\">H</button><ul role=\"menu\"><li role=\"none\"><button role=\"menuitem\" aria-haspopup=\"menu\">Sub</button><ul role=\"menu\"><li role=\"none\"><button role=\"menuitem\" aria-haspopup=\"menu\">Deep</button><ul role=\"menu\"><li role=\"none\"><button role=\"menuitem\" data-gubb-command=\"deep\">Run</button></li></ul></li></ul></li></ul></li></ul></div>", "only one submenu level")]
    [TestCase("<div><ul id=\"menu\" data-gubb-menubar=\"true\"><li role=\"none\"><button id=\"head\" role=\"menuitem\">H</button><ul role=\"menu\"><li role=\"separator\">not empty</li><li role=\"none\"><button role=\"menuitem\" data-gubb-command=\"run\">Run</button></li></ul></li></ul></div>", "separator li must be empty")]
    public void Invalid_menu_source_reports_the_specific_contract(string html, string expectedDiagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(expectedDiagnostic));
    }
}

[TestFixture]
public sealed class AuthoredCollectionAndDataLoweringCoverageTests
{
    [Test]
    public void TreeViewNestedNodesAndInitialSelectionLowerAsModelMetadata()
    {
        const string html = "<div><div id=\"tree\" data-gubb-treeview=\"true\" data-gubb-selected-node=\"child\" data-gubb-is-enabled=\"false\" data-gubb-is-tab-stop=\"false\"><div data-gubb-tree-node=\"root\" data-gubb-text=\"Root\" data-gubb-expanded=\"true\"><div data-gubb-tree-node=\"child\" data-gubb-text=\"Child\"></div></div></div></div>";
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition tree = Node(compiled, "tree");
        Assert.That(tree.Kind, Is.EqualTo("treeview"));
        Assert.That(tree.Content, Is.Empty);
        Assert.That(BoolProperty(tree, "is-enabled"), Is.False);
        Assert.That(BoolProperty(tree, "is-tab-stop"), Is.False);
        using JsonDocument model = JsonDocument.Parse(StringProperty(tree, "model"));
        Assert.That(model.RootElement.GetProperty("selected").GetString(), Is.EqualTo("child"));
        Assert.That(model.RootElement.GetProperty("nodes")[0].GetProperty("children")[0].GetProperty("key").GetString(), Is.EqualTo("child"));
    }

    [TestCase("<div><div id=\"tree\" data-gubb-treeview=\"true\"><div data-gubb-tree-node=\"same\" data-gubb-text=\"A\"></div><div data-gubb-tree-node=\"same\" data-gubb-text=\"B\"></div></div></div>", "Duplicate TreeView node key")]
    [TestCase("<div><div id=\"tree\" data-gubb-treeview=\"true\" data-gubb-selected-node=\"missing\"><div data-gubb-tree-node=\"known\" data-gubb-text=\"A\"></div></div></div>", "must name an existing TreeView node key")]
    [TestCase("<div><div id=\"tree\" data-gubb-treeview=\"true\"><span>bad</span></div></div>", "only model div elements")]
    public void Invalid_tree_models_fail_at_the_model_contract(string html, string expectedDiagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(expectedDiagnostic));
    }

    [Test]
    public void ListBoxPreservesExactItemTextAndExplicitInitialStateAcrossCodec()
    {
        const string html = "<div><ul id=\"choices\" data-gubb-listbox=\"true\" data-gubb-selected-index=\"1\" data-gubb-is-enabled=\"false\" data-gubb-is-tab-stop=\"true\"><li> leading </li><li></li><li>Same</li><li>Same</li></ul></div>";
        CompiledNodeDefinition list = Node(RoundTrip(HtmlUiCompiler.Compile(html)), "choices");
        Assert.That(list.Kind, Is.EqualTo("listbox"));
        Assert.That(list.Content, Is.Empty);
        using JsonDocument model = JsonDocument.Parse(StringProperty(list, "model"));
        Assert.That(model.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetString()),
            Is.EqualTo(new[] { " leading ", "", "Same", "Same" }));
        Assert.That(model.RootElement.GetProperty("selectedIndex").GetInt32(), Is.EqualTo(1));
        Assert.That(BoolProperty(list, "is-enabled"), Is.False);
        Assert.That(BoolProperty(list, "is-tab-stop"), Is.True);
    }

    [Test]
    public void ListBoxTemplateDeclarationSurvivesSourceMapFreeCodecRoundTrip()
    {
        const string html = "<div><ul id=\"contacts\" data-gubb-listbox=\"true\" data-gubb-item-template=\"contacts.card\" data-gubb-item-text=\"Name\"></ul></div>";
        CompiledUiDescription compiled = HtmlUiCompiler.Compile(html, includeSourceMap: false);
        Assert.That(compiled.SourceMap, Is.Null);

        CompiledNodeDefinition list = Node(RoundTrip(compiled), "contacts");
        Assert.That(list.Properties.Single(property => property.Key == "item-template").Value.Value, Is.EqualTo("contacts.card"));
        Assert.That(list.Properties.Single(property => property.Key == "item-text").Value.Value, Is.EqualTo("Name"));
        using JsonDocument model = JsonDocument.Parse(StringProperty(list, "model"));
        Assert.That(model.RootElement.GetProperty("items").GetArrayLength(), Is.Zero);
        Assert.That(model.RootElement.GetProperty("selectedIndex").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    [TestCase("<div><ul id=\"contacts\" data-gubb-listbox=\"true\" data-gubb-item-template=\"contacts.card\"></ul></div>", "must be declared together")]
    [TestCase("<div><ul id=\"contacts\" data-gubb-listbox=\"true\" data-gubb-item-template=\"contacts.card\" data-gubb-item-text=\"Name\" data-gubb-selected-index=\"0\"></ul></div>", "cannot declare an initial selected index")]
    [TestCase("<div><ul id=\"contacts\" data-gubb-listbox=\"true\" data-gubb-item-template=\"contacts.card\" data-gubb-item-text=\"Name\"><li>Seed</li></ul></div>", "cannot contain li seed items")]
    [TestCase("<div><ul id=\"contacts\" data-gubb-listbox=\"true\" data-gubb-item-template=\"contacts.card\" data-gubb-item-text=\"bad field\"></ul></div>", "one field identifier")]
    public void InvalidListBoxTemplateDeclarationsFailCompilation(string html, string expectedDiagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(expectedDiagnostic));
    }

    [TestCase("<div><ul id=\"choices\" data-gubb-listbox=\"true\" data-gubb-selected-index=\"1\"><li>Only</li></ul></div>", "must identify an existing ListBox item")]
    [TestCase("<div><ul id=\"choices\" data-gubb-listbox=\"true\"><li class=\"bad\">Only</li></ul></div>", "item cannot have attributes")]
    [TestCase("<div><ul id=\"choices\" data-gubb-listbox=\"true\"><li><b>Only</b></li></ul></div>", "Unsupported element <b>")]
    public void Invalid_listbox_model_reports_specific_reason(string html, string expectedDiagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(expectedDiagnostic));
    }

    [Test]
    public void ListViewModelCompilesAsOneTypedStringPropertyWithoutChildNodes()
    {
        const string html = "<div><div id=\"rows\" data-gubb-listview=\"true\" data-gubb-is-enabled=\"true\" data-gubb-is-tab-stop=\"false\" data-gubb-listview-model=\'{&quot;columns&quot;:[{&quot;caption&quot;:&quot;Name&quot;,&quot;width&quot;:120},{&quot;caption&quot;:&quot;Count&quot;,&quot;width&quot;:60}],&quot;rows&quot;:[[&quot;Alpha&quot;,&quot;2&quot;],[&quot;Alpha&quot;,&quot;&quot;]],&quot;selectedIndex&quot;:1}\'>  </div></div>";
        CompiledNodeDefinition list = Node(RoundTrip(HtmlUiCompiler.Compile(html)), "rows");
        Assert.That(list.Kind, Is.EqualTo("listview"));
        Assert.That(list.Content, Is.Empty);
        using JsonDocument model = JsonDocument.Parse(StringProperty(list, "model"));
        Assert.That(model.RootElement.GetProperty("columns").GetArrayLength(), Is.EqualTo(2));
        Assert.That(model.RootElement.GetProperty("rows")[1][0].GetString(), Is.EqualTo("Alpha"));
        Assert.That(model.RootElement.GetProperty("selectedIndex").GetInt32(), Is.EqualTo(1));
        Assert.That(BoolProperty(list, "is-enabled"), Is.True);
        Assert.That(BoolProperty(list, "is-tab-stop"), Is.False);
    }

    [TestCase("{&quot;columns&quot;:[],&quot;rows&quot;:[],&quot;selectedIndex&quot;:null}", "requires 1–32 columns")]
    [TestCase("{&quot;columns&quot;:[{&quot;caption&quot;:&quot;Name&quot;,&quot;width&quot;:0}],&quot;rows&quot;:[],&quot;selectedIndex&quot;:null}", "positive finite width")]
    [TestCase("{&quot;columns&quot;:[{&quot;caption&quot;:&quot;Name&quot;,&quot;width&quot;:10}],&quot;rows&quot;:[[&quot;one&quot;,&quot;extra&quot;]],&quot;selectedIndex&quot;:null}", "one cell per column")]
    public void Invalid_listview_models_fail_compilation(string model, string expectedDiagnostic)
    {
        string html = $"<div><div id=\"rows\" data-gubb-listview=\"true\" data-gubb-listview-model='{model}'></div></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(expectedDiagnostic));
    }

    [Test]
    public void ComboBoxModelRetainsRawCaptionsInitialTextAndValueChangeBinding()
    {
        const string html = "<div><div id=\"combo\" data-gubb-combobox=\"true\" data-gubb-text=\"draft\" data-gubb-on-value-changed=\"value.changed\"><option> A  B </option><option></option><option> A  B </option></div></div>";
        CompiledNodeDefinition combo = Node(RoundTrip(HtmlUiCompiler.Compile(html)), "combo");
        Assert.That(combo.Kind, Is.EqualTo("combobox"));
        Assert.That(combo.Events, Is.EqualTo(new[] { new CompiledEventBinding("ValueChanged", "value.changed") }));
        using JsonDocument model = JsonDocument.Parse(StringProperty(combo, "model"));
        Assert.That(model.RootElement.GetProperty("text").GetString(), Is.EqualTo("draft"));
        Assert.That(model.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetString()),
            Is.EqualTo(new[] { " A  B ", "", " A  B " }));
    }

    [TestCase("<div><div id=\"combo\" data-gubb-combobox=\"true\"><option selected>One</option></div></div>", "ComboBox option elements cannot have attributes")]
    [TestCase("<div><div id=\"combo\" data-gubb-combobox=\"true\"><option><b>One</b></option></div></div>", "Unsupported element <b>")]
    public void Invalid_combobox_option_markup_is_rejected(string html, string expectedDiagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(expectedDiagnostic));
    }

    [Test]
    public void DropDownListCompilesSelectedOptionValuesAndHandler()
    {
        const string html = "<div><select id=\"mode\" data-gubb-on-selection-changed=\"selection.changed\"><option value=\"\"> Empty </option><option selected> A  B </option><option value=\"fixed\">Fixed</option></select></div>";
        CompiledNodeDefinition select = Node(RoundTrip(HtmlUiCompiler.Compile(html)), "mode");
        Assert.That(select.Kind, Is.EqualTo("select"));
        Assert.That(select.Events, Is.EqualTo(new[] { new CompiledEventBinding("SelectionChanged", "selection.changed") }));
        using JsonDocument options = JsonDocument.Parse(StringProperty(select, "options"));
        Assert.That(options.RootElement.GetArrayLength(), Is.EqualTo(3));
        Assert.That(options.RootElement[0].GetProperty("text").GetString(), Is.EqualTo(" Empty "));
        Assert.That(options.RootElement[0].GetProperty("value").GetString(), Is.Empty);
        Assert.That(options.RootElement[1].GetProperty("text").GetString(), Is.EqualTo(" A  B "));
        Assert.That(options.RootElement[1].GetProperty("value").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(options.RootElement[1].GetProperty("selected").GetBoolean(), Is.True);
    }

    [TestCase("<div><select id=\"mode\" multiple><option>A</option></select></div>", "Unsupported attribute 'multiple' on <select>")]
    [TestCase("<div><select id=\"mode\"><option selected>A</option><option selected>B</option></select></div>", "select accepts at most one selected option")]
    [TestCase("<div><select id=\"mode\"><option><b>A</b></option></select></div>", "Unsupported element <b>")]
    public void Invalid_dropdown_option_contract_is_rejected(string html, string expectedDiagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(expectedDiagnostic));
    }

    [Test]
    public void StatusBarAndBarChartModelsCompileAsReservedLeafKinds()
    {
        const string html = """
            <div>
              <footer id="status" data-gubb-statusbar="true" data-gubb-statusbar-model='{"panels":[{"text":"Ready","width":140},{"text":"Done","width":null}]}'></footer>
              <div id="chart" data-gubb-barchart="true" data-gubb-barchart-model='{"maximum":100,"bars":[{"label":"A","value":35},{"label":"B","value":100}]}'></div>
            </div>
            """;
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition status = Node(compiled, "status");
        CompiledNodeDefinition chart = Node(compiled, "chart");
        Assert.That(status.Kind, Is.EqualTo("statusbar"));
        Assert.That(chart.Kind, Is.EqualTo("barchart"));
        Assert.That(status.Content, Is.Empty);
        Assert.That(chart.Content, Is.Empty);
        using JsonDocument panels = JsonDocument.Parse(StringProperty(status, "model"));
        Assert.That(panels.RootElement.GetProperty("panels")[1].GetProperty("width").ValueKind, Is.EqualTo(JsonValueKind.Null));
        using JsonDocument bars = JsonDocument.Parse(StringProperty(chart, "model"));
        Assert.That(bars.RootElement.GetProperty("bars")[1].GetProperty("value").GetDouble(), Is.EqualTo(100));
    }

    [Test]
    public void TableSpanAttributesLowerToNumericCompiledProperties()
    {
        const string html = "<div><table id=\"table\"><thead><tr><th id=\"heading\" colspan=\"2\">Name</th></tr></thead><tbody><tr><td id=\"cell\" rowspan=\"3\">A</td><td>B</td></tr></tbody></table></div>";
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        Assert.That(Node(compiled, "table").Tag, Is.EqualTo("table"));
        Assert.That(NumberProperty(Node(compiled, "heading"), "table-column-span"), Is.EqualTo(2));
        Assert.That(NumberProperty(Node(compiled, "cell"), "table-row-span"), Is.EqualTo(3));
    }

    [TestCase("<div><table><tr><td colspan=\"0\">A</td></tr></table></div>", "colspan must be a decimal integer between 1 and 1000")]
    [TestCase("<div><table><tr><td rowspan=\"65535\">A</td></tr></table></div>", "rowspan must be a decimal integer between 1 and 65534")]
    [TestCase("<div><table><colgroup><col span=\"1001\"></colgroup></table></div>", "span must be a decimal integer between 1 and 1000")]
    public void Invalid_table_span_values_report_the_attribute_contract(string html, string expectedDiagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(expectedDiagnostic));
    }
}

internal static class AuthoredHtmlLoweringAssertions
{
    internal static CompiledNodeDefinition Node(CompiledUiDescription description, string id) =>
        description.Nodes.Single(node => node.Id == id);

    internal static string StringProperty(CompiledNodeDefinition node, string key) =>
        (string)node.Properties.Single(property => property.Key == key).Value.Value!;

    internal static bool BoolProperty(CompiledNodeDefinition node, string key) =>
        (bool)node.Properties.Single(property => property.Key == key).Value.Value!;

    internal static double NumberProperty(CompiledNodeDefinition node, string key) =>
        (double)node.Properties.Single(property => property.Key == key).Value.Value!;

    internal static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
