using System.Text.Json;
using Gubb.Compilation;
using Gubb.Html;
using NUnit.Framework;

namespace Gubb.Html.Conformance;

[TestFixture]
public sealed class RemainingAuthoredControlLoweringCoverageTests
{
    [Test]
    public void PropertyGridDataGridAndRichTextViewRetainTypedModelFieldsAcrossCodec()
    {
        const string html = """
            <div>
              <div id="properties" data-gubb-propertygrid="true" data-gubb-propertygrid-model='{"items":[{"key":"","name":"Same","value":"first","isReadOnly":true},{"key":"second","name":"Same","value":"","isReadOnly":false}]}'></div>
              <div id="data" data-gubb-datagrid="true" data-gubb-datagrid-model='{"columns":[{"header":"Name","width":120},{"header":"Value","width":80}],"rows":[["A","1"],["B",""]]}'>
              </div>
              <div id="rich" data-gubb-richtextview="true" data-gubb-richtextview-model='{"runs":[{"text":"Hello","foreground":"#aabbcc","fontSize":14},{"text":" world","foreground":null,"fontSize":null}]}'></div>
            </div>
            """;

        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition properties = Node(compiled, "properties");
        CompiledNodeDefinition data = Node(compiled, "data");
        CompiledNodeDefinition rich = Node(compiled, "rich");
        Assert.That(properties.Kind, Is.EqualTo("propertygrid"));
        Assert.That(data.Kind, Is.EqualTo("datagrid"));
        Assert.That(rich.Kind, Is.EqualTo("richtextview"));
        Assert.That(properties.Content, Is.Empty);
        Assert.That(data.Content, Is.Empty);
        Assert.That(rich.Content, Is.Empty);

        using JsonDocument propertyModel = JsonDocument.Parse(StringProperty(properties, "model"));
        Assert.That(propertyModel.RootElement.GetProperty("items")[0].GetProperty("key").GetString(), Is.Empty);
        Assert.That(propertyModel.RootElement.GetProperty("items")[0].GetProperty("isReadOnly").GetBoolean(), Is.True);
        using JsonDocument dataModel = JsonDocument.Parse(StringProperty(data, "model"));
        Assert.That(dataModel.RootElement.GetProperty("columns")[1].GetProperty("width").GetDouble(), Is.EqualTo(80));
        Assert.That(dataModel.RootElement.GetProperty("rows")[1][1].GetString(), Is.Empty);
        using JsonDocument richModel = JsonDocument.Parse(StringProperty(rich, "model"));
        Assert.That(richModel.RootElement.GetProperty("runs")[0].GetProperty("foreground").GetString(), Is.EqualTo("#AABBCC"));
        Assert.That(richModel.RootElement.GetProperty("runs")[1].GetProperty("foreground").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(richModel.RootElement.GetProperty("runs")[1].GetProperty("fontSize").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    [TestCase("data-gubb-propertygrid", "data-gubb-propertygrid-model", "{&quot;items&quot;:[{&quot;key&quot;:&quot;k&quot;,&quot;name&quot;:&quot;A&quot;,&quot;value&quot;:&quot;1&quot;,&quot;isReadOnly&quot;:false},{&quot;key&quot;:&quot;k&quot;,&quot;name&quot;:&quot;B&quot;,&quot;value&quot;:&quot;2&quot;,&quot;isReadOnly&quot;:true}]}", "Compiled model has invalid fields or values")]
    [TestCase("data-gubb-datagrid", "data-gubb-datagrid-model", "{&quot;columns&quot;:[{&quot;header&quot;:&quot;A&quot;,&quot;width&quot;:10}],&quot;rows&quot;:[[&quot;one&quot;,&quot;extra&quot;]]}", "Compiled model has invalid fields or values")]
    [TestCase("data-gubb-richtextview", "data-gubb-richtextview-model", "{&quot;runs&quot;:[{&quot;text&quot;:&quot;A&quot;,&quot;foreground&quot;:&quot;red&quot;,&quot;fontSize&quot;:12}]}", "Compiled model has invalid fields or values")]
    public void Invalid_data_control_model_reports_its_single_defect(string marker, string modelAttribute, string model, string diagnostic)
    {
        string html = $"<div><div id=\"control\" {marker}=\"true\" {modelAttribute}='{model}'></div></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    [Test]
    public void DomainUpDownModelPreservesDuplicateCaptionsAndInitialIndex()
    {
        const string html = """
            <div><div id="domain" data-gubb-domainupdown="true" data-gubb-domainupdown-model='{"items":["Same","Same",""],"selectedIndex":1}'></div></div>
            """;
        CompiledNodeDefinition domain = Node(RoundTrip(HtmlUiCompiler.Compile(html)), "domain");
        Assert.That(domain.Kind, Is.EqualTo("domainupdown"));
        using JsonDocument model = JsonDocument.Parse(StringProperty(domain, "model"));
        Assert.That(model.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetString()),
            Is.EqualTo(new[] { "Same", "Same", "" }));
        Assert.That(model.RootElement.GetProperty("selectedIndex").GetInt32(), Is.EqualTo(1));
    }

    [TestCase("{&quot;items&quot;:[],&quot;selectedIndex&quot;:0}", "selectedIndex")]
    [TestCase("{&quot;items&quot;:[&quot;A&quot;],&quot;selectedIndex&quot;:2}", "selectedIndex")]
    public void Invalid_domainupdown_selection_is_rejected(string model, string diagnostic)
    {
        string html = $"<div><div id=\"domain\" data-gubb-domainupdown=\"true\" data-gubb-domainupdown-model='{model}'></div></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    [Test]
    public void PasswordInputAutofocusLabelAndSoftWrapTextareaLowerToExistingProperties()
    {
        const string html = "<div><label id=\"label\" for=\"secret\">Password</label><input type=\"password\" id=\"secret\" autofocus><textarea id=\"notes\" wrap=\"soft\">Notes</textarea></div>";
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition label = Node(compiled, "label");
        CompiledNodeDefinition secret = Node(compiled, "secret");
        CompiledNodeDefinition notes = Node(compiled, "notes");
        Assert.That(label.Properties.Single(property => property.Key == "label-for").Value.Value, Is.EqualTo("secret"));
        Assert.That(secret.Kind, Is.EqualTo("textbox"));
        Assert.That(BoolProperty(secret, "is-password"), Is.True);
        Assert.That(StringProperty(secret, "autofocus"), Is.EqualTo("autofocus"));
        Assert.That(BoolProperty(notes, "word-wrap"), Is.True);
    }

    [Test]
    public void AutofocusRejectsMoreThanOneSupportedControl()
    {
        const string html = "<div><input type=\"text\" id=\"first\" autofocus><textarea id=\"second\" autofocus></textarea></div>";
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain("A form can have only one autofocus control"));
    }

    [Test]
    public void TableCompilesOrderedColumnAndRowGroupsIncludingDisplayNoneCells()
    {
        const string html = """
            <div>
              <table id="table">
                <colgroup id="columns"><col id="name-column" style="width: 120px"><col id="value-column" span="2"></colgroup>
                <thead id="head"><tr id="head-row"><th id="title" colspan="3">Title</th></tr></thead>
                <tbody id="body"><tr id="data-row"><td id="shown">A</td><td id="hidden" style="display: none">X</td><td id="last">B</td></tr></tbody>
                <tfoot id="foot"><tr><td id="summary" colspan="3">Summary</td></tr></tfoot>
              </table>
            </div>
            """;
        CompiledUiDescription compiled = RoundTrip(HtmlUiCompiler.Compile(html));
        CompiledNodeDefinition table = Node(compiled, "table");
        string[] children = table.Content.OfType<CompiledContent.Node>()
            .Select(child => compiled.Nodes[child.Index].Tag!)
            .ToArray();
        Assert.That(children, Is.EqualTo(new[] { "colgroup", "thead", "tbody", "tfoot" }));
        CompiledNodeDefinition hidden = Node(compiled, "hidden");
        Assert.That(hidden.Tag, Is.EqualTo("td"));
        Assert.That(hidden.InlineStyle.Single(style => style.Key == "display").Value.Value, Is.EqualTo("none"));
        Assert.That(Node(compiled, "value-column").Tag, Is.EqualTo("col"));
        Assert.That(Node(compiled, "summary").Properties.Single(property => property.Key == "table-column-span").Value.Value, Is.EqualTo(3d));
    }

    [TestCase("<div><table><tbody><tr><td>A</td></tr></tbody><colgroup><col></colgroup></table></div>", "colgroup elements must precede table rows and row groups")]
    [TestCase("<div><table><tfoot><tr><td>A</td></tr></tfoot><tbody><tr><td>B</td></tr></tbody></table></div>", "tbody groups must precede the optional tfoot")]
    [TestCase("<div><table><tr><td>A</td></tr><tbody><tr><td>B</td></tr></tbody></table></div>", "table accepts column groups followed by rows or row groups, but not a mixture")]
    [TestCase("<div><table><colgroup span=\"2\"><col></colgroup><tr><td>A</td></tr></table></div>", "colgroup span cannot be used when the group contains col elements")]
    public void Invalid_table_group_structure_is_rejected(string html, string diagnostic)
    {
        HtmlCompilationException error = Assert.Throws<HtmlCompilationException>(() => HtmlUiCompiler.Compile(html))!;
        Assert.That(error.Message, Does.Contain(diagnostic));
    }

    private static CompiledNodeDefinition Node(CompiledUiDescription description, string id) =>
        description.Nodes.Single(node => node.Id == id);

    private static string StringProperty(CompiledNodeDefinition node, string key) =>
        (string)node.Properties.Single(property => property.Key == key).Value.Value!;

    private static bool BoolProperty(CompiledNodeDefinition node, string key) =>
        (bool)node.Properties.Single(property => property.Key == key).Value.Value!;

    private static CompiledUiDescription RoundTrip(CompiledUiDescription description)
    {
        using var stream = new MemoryStream();
        CompiledUiCodec.Write(stream, description);
        stream.Position = 0;
        return CompiledUiCodec.Read(stream);
    }
}
