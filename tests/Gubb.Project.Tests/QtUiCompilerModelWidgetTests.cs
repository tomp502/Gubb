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
