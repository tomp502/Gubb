using System.Text;
using System.Xml;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Qt;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class QtUiCompilerContainerTests
{
    [Test]
    public void Css_group_ignores_preview_rectangles_and_requires_document_order()
    {
        const string source = """
            <ui version="4.0">
             <class>Jobs</class>
             <widget class="QWidget" name="jobs">
              <layout class="QGridLayout" name="layout">
               <item row="0" column="0">
                <widget class="QWidget" name="header">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <widget class="QLineEdit" name="name">
                  <property name="geometry"><rect><x>80</x><y>10</y><width>120</width><height>20</height></rect></property>
                  <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 </widget>
                </widget>
               </item>
              </layout>
             </widget>
            </ui>
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        CompiledUiDescription form = QtUiCompiler.Compile(input, "Jobs.ui");
        Assert.That(form.Nodes.Single(node => node.Id == "name").InlineStyle, Is.Empty);

        string nested = source.Replace("<widget class=\"QLineEdit\" name=\"name\">",
            "<widget class='QWidget' name='name'><property name='gubbSource'><string>Child.ui</string></property>");
        using var included = new MemoryStream(Encoding.UTF8.GetBytes(nested));
        var placement = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(included, "Jobs.ui"));
        Assert.That(placement!.Message, Does.Contain("root grid"));

        string customOrder = source.Replace("</ui>", "<tabstops><tabstop>name</tabstop></tabstops></ui>");
        using var ordered = new MemoryStream(Encoding.UTF8.GetBytes(customOrder));
        var error = Assert.Throws<XmlException>(() => QtUiCompiler.Compile(ordered, "Jobs.ui"));
        Assert.That(error!.Message, Does.Contain("document order"));
    }

    [Test]
    public void A_Designer_container_marker_does_not_make_a_factory_a_content_host()
    {
        const string source = """
            <ui version="4.0">
             <class>Sections</class>
             <widget class="QWidget" name="form">
              <layout class="QGridLayout" name="layout">
               <item row="0" column="0">
                <widget class="Section" name="group">
                 <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 <property name="gubbParamCaption"><string/></property>
                 <widget class="QLineEdit" name="name">
                  <property name="geometry"><rect><x>80</x><y>10</y><width>120</width><height>20</height></rect></property>
                  <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
                 </widget>
                </widget>
               </item>
              </layout>
             </widget>
             <customwidgets>
              <customwidget><class>Section</class><extends>QWidget</extends><container>1</container></customwidget>
             </customwidgets>
            </ui>
            """;
        var declarations = new GubbComponentDeclarations(
            [new("test.section", "Example", "Example.Section", [new("qt", "Section")], [])]);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var form = QtUiCompiler.CompileForBuild(input, "Sections.ui", null, componentDeclarations: declarations);
        string? caption = null;
        var registry = CompiledUiRegistry.CreateDefault().RegisterComponent(new CompiledComponentRegistration(
            "test.section", new Dictionary<string, string> { ["caption"] = "Default" }, parameters =>
            {
                caption = parameters["caption"];
                return new Expander(caption);
            }));
        var error = Assert.Throws<InvalidOperationException>(() =>
            CompiledUiLoader.Prepare(form.Description, registry: registry));
        Assert.That(caption, Is.Empty);
        Assert.That(error!.Message, Does.Contain("ICompiledContentHost"));
    }

    [TestCase("horizontalScrollBarPolicy", "ScrollBarAlwaysOn", true)]
    [TestCase("horizontalScrollBarPolicy", "Qt::ScrollBarAlwaysOff", false)]
    public void Scroll_area_compiles_explicit_horizontal_bar_allocation(string property, string policy, bool visible)
    {
        string source = ContainerForm.Replace("<property name=\"widgetResizable\">",
            $"<property name=\"{property}\"><enum>{policy}</enum></property>\n             <property name=\"widgetResizable\">");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        CompiledUiDescription description = QtUiCompiler.Compile(input, "Containers.ui", includeSourceMap: false);
        CompiledPropertyValue horizontalBar = description.Nodes.Single(node => node.Id == "scroll")
            .Properties.Single(value => value.Key == "horizontal-scroll-bar");

        Assert.That(horizontalBar.Value.Value, Is.EqualTo(visible));
    }

    [TestCase("horizontalScrollBarPolicy", "ScrollBarAsNeeded")]
    [TestCase("verticalScrollBarPolicy", "ScrollBarAlwaysOff")]
    [TestCase("verticalScrollBarPolicy", "Qt::ScrollBarAsNeeded")]
    public void Scroll_area_rejects_bar_policies_it_cannot_represent(string property, string policy)
    {
        string source = ContainerForm.Replace("<property name=\"widgetResizable\">",
            $"<property name=\"{property}\"><enum>{policy}</enum></property>\n             <property name=\"widgetResizable\">");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        XmlException error = Assert.Throws<XmlException>(() =>
            QtUiCompiler.Compile(input, "Containers.ui", includeSourceMap: false))!;

        Assert.That(error.Message, Does.Contain("QScrollArea"));
    }

    [Test]
    public void Scroll_area_keeps_its_vertical_bar_when_always_on_is_explicit()
    {
        string source = ContainerForm.Replace("<property name=\"widgetResizable\">",
            "<property name=\"verticalScrollBarPolicy\"><enum>Qt::ScrollBarAlwaysOn</enum></property>\n             <property name=\"widgetResizable\">");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));

        CompiledUiDescription description = QtUiCompiler.Compile(input, "Containers.ui", includeSourceMap: false);

        Assert.That(description.Nodes.Single(node => node.Id == "scroll").Properties
            .Any(property => property.Key == "vertical-scroll-bar"), Is.False);
    }

    [Test]
    public void Core_containers_compile_round_trip_and_load_with_their_direct_content()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(ContainerForm));
        CompiledUiDescription compiled = QtUiCompiler.Compile(input, "Containers.ui");
        using var encoded = new MemoryStream();
        CompiledUiCodec.Write(encoded, compiled);
        encoded.Position = 0;
        CompiledUiDescription decoded = CompiledUiCodec.Read(encoded);

        using var root = new UiRoot();
        using PreparedUi prepared = CompiledUiLoader.PrepareHostedForRoot(root, decoded,
            UiForm.CreateHostedFileBrowser, CompiledUiRegistry.CreateDefault(), new Dictionary<string, EventHandler>());

        GroupBox group = prepared.Instance.Find<GroupBox>("group")!;
        Assert.That(prepared.Instance.Find<Button>("groupAction")!.Parent, Is.SameAs(group.Content));

        TabView tabs = prepared.Instance.Find<TabView>("tabs")!;
        Assert.That(tabs.PageCount, Is.EqualTo(2));
        Assert.That(tabs.GetPage(0).Id, Is.EqualTo("overview"));
        Assert.That(prepared.Instance.Find<Button>("overviewAction")!.Parent, Is.SameAs(tabs.GetPage(0)));
        Assert.That(tabs.GetPage(1).Id, Is.EqualTo("details"));

        SplitContainer split = prepared.Instance.Find<SplitContainer>("split")!;
        UiElement firstPane = prepared.Instance.Find<UiElement>("firstPane")!;
        UiElement secondPane = prepared.Instance.Find<UiElement>("secondPane")!;
        Assert.That(firstPane.Parent, Is.SameAs(split.FirstPane));
        Assert.That(secondPane.Parent, Is.SameAs(split.SecondPane));
        Assert.That(prepared.Instance.Find<Button>("firstPaneAction")!.Parent, Is.SameAs(firstPane));
        Assert.That(prepared.Instance.Find<Button>("secondPaneAction")!.Parent, Is.SameAs(secondPane));

        ScrollPanel scroll = prepared.Instance.Find<ScrollPanel>("scroll")!;
        UiElement scrollContent = prepared.Instance.Find<UiElement>("scrollContent")!;
        Assert.That(scrollContent.Parent, Is.SameAs(scroll.Content));
        Assert.That(prepared.Instance.Find<Button>("scrollAction")!.Parent, Is.SameAs(scrollContent));

        Expander expander = prepared.Instance.Find<Expander>("expander")!;
        Assert.That(prepared.Instance.Find<Button>("expanderAction")!.Parent, Is.SameAs(expander.Content));

        ScrollViewport viewport = prepared.Instance.Find<ScrollViewport>("viewport")!;
        UiElement viewportContent = prepared.Instance.Find<UiElement>("viewportContent")!;
        Assert.That(viewportContent.Parent, Is.SameAs(viewport));
        Assert.That(prepared.Instance.Find<Button>("viewportAction")!.Parent, Is.SameAs(viewportContent));
        ScrollBar bar = prepared.Instance.Find<ScrollBar>("viewportBar")!;
        Assert.That(bar.Classes, Does.Contain("gubb-scrollbar"));
        CompiledPropertyValue viewportReference = decoded.Nodes.Single(node => node.Id == "viewportBar")
            .Properties.Single(property => property.Key == "viewport-id");
        Assert.That(viewportReference.Value.Value, Is.EqualTo("viewport"));

        Assert.That(prepared.Instance.Find<UiFileBrowser>("files"), Is.Not.Null);
        ToolBar toolbar = prepared.Instance.Find<ToolBar>("toolbar")!;
        Assert.That(prepared.Instance.Find<Button>("toolbarAction")!.Parent, Is.SameAs(toolbar));
    }

    private const string ContainerForm = """
        <ui version="4.0">
         <class>Containers</class>
         <widget class="QWidget" name="containers">
          <layout class="QGridLayout" name="grid">
           <item row="0" column="0">
            <widget class="QGroupBox" name="group">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="title"><string notr="true">Group</string></property>
             <widget class="QPushButton" name="groupAction">
              <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
              <property name="text"><string>Group action</string></property>
             </widget>
            </widget>
           </item>
           <item row="1" column="0">
            <widget class="QTabWidget" name="tabs">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <widget class="QWidget" name="overview">
              <attribute name="title"><string notr="true">Overview</string></attribute>
              <widget class="QPushButton" name="overviewAction">
               <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
               <property name="text"><string>Overview action</string></property>
              </widget>
             </widget>
             <widget class="QWidget" name="details">
              <attribute name="title"><string notr="true">Details</string></attribute>
              <widget class="QPushButton" name="detailsAction">
               <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
               <property name="text"><string>Details action</string></property>
              </widget>
             </widget>
            </widget>
           </item>
           <item row="2" column="0">
            <widget class="QSplitter" name="split">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="orientation"><enum>Qt::Horizontal</enum></property>
             <widget class="QWidget" name="firstPane">
              <widget class="QPushButton" name="firstPaneAction">
               <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
               <property name="text"><string>First pane</string></property>
              </widget>
             </widget>
             <widget class="QWidget" name="secondPane">
              <widget class="QPushButton" name="secondPaneAction">
               <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
               <property name="text"><string>Second pane</string></property>
              </widget>
             </widget>
            </widget>
           </item>
           <item row="3" column="0">
            <widget class="QScrollArea" name="scroll">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="widgetResizable"><bool>true</bool></property>
             <widget class="QWidget" name="scrollContent">
              <widget class="QPushButton" name="scrollAction">
               <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
               <property name="text"><string>Scroll action</string></property>
              </widget>
             </widget>
            </widget>
           </item>
           <item row="4" column="0">
            <widget class="GubbExpander" name="expander">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="gubbCaption"><string notr="true">Section</string></property>
             <property name="gubbIsExpanded"><bool>true</bool></property>
             <widget class="QPushButton" name="expanderAction">
              <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
              <property name="text"><string>Expander action</string></property>
             </widget>
            </widget>
           </item>
           <item row="5" column="0">
            <widget class="GubbScrollViewport" name="viewport">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <widget class="QWidget" name="viewportContent">
              <widget class="QPushButton" name="viewportAction">
               <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
               <property name="text"><string>Viewport action</string></property>
              </widget>
             </widget>
            </widget>
           </item>
           <item row="6" column="0">
            <widget class="GubbScrollBar" name="viewportBar">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <property name="gubbViewportId"><string notr="true">viewport</string></property>
             <property name="gubbOrientation"><string notr="true">vertical</string></property>
            </widget>
           </item>
           <item row="7" column="0">
            <widget class="GubbFileBrowser" name="files">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
            </widget>
           </item>
           <item row="8" column="0">
            <widget class="GubbToolBar" name="toolbar">
             <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
             <widget class="QPushButton" name="toolbarAction">
              <property name="sizePolicy"><sizepolicy hsizetype="Expanding" vsizetype="Expanding"/></property>
              <property name="text"><string>Toolbar action</string></property>
             </widget>
            </widget>
           </item>
          </layout>
         </widget>
         <connections/>
        </ui>
        """;
}
