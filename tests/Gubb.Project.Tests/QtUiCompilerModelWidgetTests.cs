using System.Text;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Qt;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class QtUiCompilerModelWidgetTests
{
    [TestCase("<property name='editable'><bool>true</bool></property>", "Unsupported combobox binding")]
    [TestCase("<item><property name='text'><string>Alder</string></property></item>", "authored items")]
    [TestCase("<property name='gubbModel'><string>[]</string></property>", "gubbModel")]
    [TestCase("<property name='currentIndex'><number>0</number></property>", "-1")]
    public void Bound_picker_rejects_a_second_owner_of_its_items(string extra, string problem)
    {
        string source = $$"""
            <ui version="4.0">
             <class>Jobs</class>
             <widget class="QWidget" name="jobs">
              <property name="gubbModelType"><string>Samples.Jobs</string></property>
              <layout class="QGridLayout" name="layout">
               <item row="0" column="0">
                <widget class="QComboBox" name="customer">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbBindItems"><string>Customers</string></property>
                 <property name="gubbOptionText"><string>Name</string></property>
                 {{extra}}
                </widget>
               </item>
              </layout>
             </widget>
            </ui>
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var error = Assert.Throws<System.Xml.XmlException>(() => QtUiCompiler.Compile(input, "Jobs.ui"));
        Assert.That(error!.Message, Does.Contain(problem));
    }

    private const string Table = """
        <ui version="4.0">
         <class>Quote</class>
         <widget class="QWidget" name="quote">
          <property name="gubbModelType"><string>Samples.Quote</string></property>
          <layout class="QGridLayout" name="layout">
           <item row="0" column="0">
            <widget class="QTableWidget" name="lines">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="rowCount"><number>0</number></property>
             <property name="columnCount"><number>2</number></property>
             <property name="gubbBindSelectedRowKey"><string>SelectedId</string></property>
             <property name="gubbBindItems"><string>Lines</string></property>
             <property name="gubbBindColumns"><string>Columns</string></property>
             <property name="gubbRowKey"><string>Id</string></property>
             <property name="gubbColumn1Width" stdset="0"><number>82</number></property>
             <property name="gubbColumn1Editor"><string>CheckBox</string></property>
             <property name="gubbColumn2Width"><double>150.5</double></property>
             <property name="gubbColumn2Editor"><string>FixedChoice</string></property>
             <property name="gubbColumn2Binding"><string>PriorityColumn</string></property>
             <property name="gubbColumn2Choices"><stringlist><string>Low</string><string>High</string></stringlist></property>
             <column><property name="text"><string>Paid</string></property></column>
             <column><property name="text"><string>Priority</string></property></column>
            </widget>
           </item>
          </layout>
         </widget>
        </ui>
        """;

    [Test]
    public void Native_headings_and_numbered_editors_survive_the_external_report()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Table));
        var (description, result) = QtUiCompiler.CompileForBuild(input, "Quote.ui", projectRoot: null);
        using var report = new MemoryStream();
        result.Write(report, description);
        report.Position = 0;
        FormBuildResult copy = FormBuildResult.Read(report);
        copy.Validate(description);
        var bindings = copy.Bindings!.Declarations;
        Assert.That(bindings.Select(binding => (binding.Slot, binding.Mode)),
            Is.EqualTo(new[] { ("selected-row-key", "two-way"), ("items", "one-way") }));
        FormDataGridProjection grid = bindings.Single(binding => binding.Slot == "items").Grid!;
        Assert.That((grid.ColumnsMember, grid.RowKeyMember), Is.EqualTo(("Columns", "Id")));
        Assert.That(grid.ColumnBindings, Is.EqualTo(new string?[] { null, "PriorityColumn" }));

        Assert.That(description.Nodes.Select(node => node.Id), Is.EqualTo(new[] { "quote", "lines" }));
        var model = description.Nodes[1].Properties.Single(property => property.Key == "model");
        var expected = FormControlModels.DataGrid([
            DataGridColumn.CheckBox("Paid", 82),
            DataGridColumn.FixedChoice("Priority", 150.5, ["Low", "High"])
        ]);
        Assert.That(model.Value.Value, Is.EqualTo(expected.Value.Value));
    }

    [TestCase("gubbColumn2Width", "gubbColumn3Width")]
    [TestCase("gubbColumn2Binding", "gubbColumn2Editor")]
    [TestCase("<number>0</number>", "<number>1</number>")]
    [TestCase("<number>2</number>", "<number>1</number>")]
    [TestCase("<double>150.5</double>", "<double>NaN</double>")]
    [TestCase("FixedChoice", "Text", "gubbColumn2Choices")]
    [TestCase(">High<", ">Low<")]
    [TestCase(">Paid<", "><")]
    [TestCase("<column>", "<item row='0' column='0'/><column>")]
    [TestCase("gubbRowKey", "gubbModel")]
    public void Invalid_table_metadata_is_reported_at_the_offending_property(string before, string after, string? offending = null)
    {
        string source = Table.Replace(before, after, StringComparison.Ordinal);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var error = Assert.Throws<System.Xml.XmlException>(() => QtUiCompiler.Compile(input, "Quote.ui"));
        int line = Table[..Table.IndexOf(offending ?? before, StringComparison.Ordinal)].Count(character => character == '\n') + 1;
        Assert.That(error!.LineNumber, Is.EqualTo(line));
    }

    [Test]
    public void Promoted_model_widgets_compile_and_prepare_with_their_Gubb_models()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Form));
        CompiledUiDescription description = QtUiCompiler.Compile(input, "Models.ui");

        using var root = new UiRoot();
        using var prepared = CompiledUiLoader.PrepareForRoot(root, description, new Dictionary<string, EventHandler>());
        root.AddChild(prepared.Instance);

        Assert.That(prepared.Instance.Find<DomainUpDown>("domain"), Is.Not.Null);
        Assert.That(prepared.Instance.Find<TreeView>("tree"), Is.Not.Null);
        Assert.That(prepared.Instance.Find<ListView>("list"), Is.Not.Null);
        Assert.That(prepared.Instance.Find<DataGrid>("grid"), Is.Not.Null);
        Assert.That(prepared.Instance.Find<PropertyGrid>("properties"), Is.Not.Null);
        Assert.That(prepared.Instance.Find<BarChart>("chart"), Is.Not.Null);
        Assert.That(prepared.Instance.Find<RichTextView>("richText"), Is.Not.Null);
        Assert.That(prepared.Instance.Find<StatusBar>("status"), Is.Not.Null);
        DropDownList choice = prepared.Instance.Find<DropDownList>("choice")!;
        ComboBox search = prepared.Instance.Find<ComboBox>("search")!;
        Assert.That(choice.SelectedIndex, Is.EqualTo(1));
        Assert.That(choice.SelectedValue, Is.EqualTo("Two"));
        Assert.That(search.Text, Is.EqualTo("One"));
        Assert.That(search.SelectedIndex, Is.EqualTo(-1));
    }

    [Test]
    public void QComboBox_uses_gubbModel_and_supports_empty_editable_text()
    {
        const string form = """
            <ui version="4.0">
             <class>ComboModels</class>
             <widget class="QWidget" name="comboModels">
              <layout class="QGridLayout" name="comboLayout">
               <item row="0" column="0">
                <widget class="QComboBox" name="modelCombo">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbClass"><string>model-combo</string></property>
                 <property name="editable"><bool>true</bool></property>
                 <property name="gubbModel"><string>{"items":["One"],"text":"Typed text","suggestionsEnabled":false}</string></property>
                </widget>
               </item>
               <item row="0" column="1">
                <widget class="QComboBox" name="emptyCombo">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="editable"><bool>true</bool></property>
                 <property name="currentIndex"><number>-1</number></property>
                </widget>
               </item>
              </layout>
             </widget>
             <connections/>
            </ui>
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(form));
        CompiledUiDescription description = QtUiCompiler.Compile(input, "ComboModels.ui");
        using var root = new UiRoot();
        using var prepared = CompiledUiLoader.PrepareForRoot(root, description, new Dictionary<string, EventHandler>());

        Assert.That(prepared.Instance.Find<ComboBox>("modelCombo")!.Text, Is.EqualTo("Typed text"));
        Assert.That(prepared.Instance.Find<ComboBox>("emptyCombo")!.Text, Is.Empty);
    }

    [Test]
    public void Invalid_promoted_model_is_refused_by_the_compiled_model_validator()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Form.Replace(
            "{\"columns\":[{\"header\":\"Name\",\"width\":120}],\"rows\":[[\"Ada\"]]}",
            "{\"columns\":[],\"rows\":[]}", StringComparison.Ordinal)));

        Assert.That(() => QtUiCompiler.Compile(input, "InvalidModels.ui"),
            Throws.TypeOf<InvalidDataException>());
    }

    private static readonly string Form = """
        <ui version="4.0">
         <class>Models</class>
         <widget class="QWidget" name="models">
          <layout class="QGridLayout" name="modelsLayout">
        """ + Widget("GubbDomainUpDown", "domain", "{\"items\":[\"Local\",\"Remote\"],\"selectedIndex\":0}", 0, 0) +
        Widget("GubbTreeView", "tree", "{\"nodes\":[{\"key\":\"root\",\"text\":\"Root\",\"expanded\":true,\"children\":[]}],\"selected\":\"root\"}", 0, 1) +
        Widget("GubbListView", "list", "{\"columns\":[{\"caption\":\"Name\",\"width\":120}],\"rows\":[[\"Ada\"]],\"selectedIndex\":0}", 0, 2) +
        Widget("GubbDataGrid", "grid", "{\"columns\":[{\"header\":\"Name\",\"width\":120}],\"rows\":[[\"Ada\"]]}", 0, 3) +
        Widget("GubbPropertyGrid", "properties", "{\"items\":[{\"key\":\"name\",\"name\":\"Name\",\"value\":\"Ada\",\"isReadOnly\":false}]}", 0, 4) +
        Widget("GubbBarChart", "chart", "{\"maximum\":10,\"bars\":[{\"label\":\"Done\",\"value\":7}]}", 1, 0) +
        Widget("GubbRichTextView", "richText", "{\"runs\":[{\"text\":\"Hello\",\"foreground\":null,\"fontSize\":null}]}", 1, 1) +
        Widget("GubbStatusBar", "status", "{\"panels\":[{\"text\":\"Ready\",\"width\":null}]}", 1, 2) +
        Combo("QComboBox", "choice", "<property name=\"currentIndex\"><number>1</number></property>", 1, 3) +
        Combo("QComboBox", "search", "<property name=\"editable\"><bool>true</bool></property><property name=\"currentIndex\"><number>0</number></property>", 1, 4) +
        """
          </layout>
         </widget>
         <connections/>
        </ui>
        """;

    private static string Widget(string type, string name, string model, int row, int column) => $$"""
        <item row="{{row}}" column="{{column}}">
         <widget class="{{type}}" name="{{name}}">
          <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
          <property name="gubbClass"><string>gallery-control</string></property>
          <property name="gubbModel"><string>{{model}}</string></property>
         </widget>
        </item>
        """;

    private static string Combo(string type, string name, string state, int row, int column) => $$"""
        <item row="{{row}}" column="{{column}}">
         <widget class="{{type}}" name="{{name}}">
          <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
          <property name="gubbClass"><string>gallery-control</string></property>
          {{state}}
          <item><property name="text"><string>One</string></property></item>
          <item><property name="text"><string>Two</string></property></item>
         </widget>
        </item>
        """;
}
