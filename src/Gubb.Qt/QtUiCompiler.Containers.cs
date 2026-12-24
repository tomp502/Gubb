using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Gubb.Compilation;

namespace Gubb.Qt;

public static partial class QtUiCompiler
{
    private static string? ContainerWidgetKind(string widgetClass) => widgetClass switch
    {
        "QGroupBox" => "groupbox",
        "QTabWidget" => "tabview",
        "QSplitter" => "splitcontainer",
        "QScrollArea" => "scrollpanel",
        "GubbExpander" => "expander",
        "GubbScrollViewport" => "scrollviewport",
        "GubbScrollBar" => "scrollbar",
        "GubbFileBrowser" => "filebrowser",
        "GubbToolBar" => "toolbar",
        _ => null
    };

    private static Item ReadContainerWidget(XElement item, XElement widget, string name, int row, int column,
        int span, string kind, HashSet<string> names, Func<XElement, Item> readChild)
    {
        string[] allowedProperties = kind switch
        {
            "groupbox" => ["title", "gubbClass", "sizePolicy"],
            "tabview" => ["currentIndex", "gubbClass", "sizePolicy"],
            "splitcontainer" => ["orientation", "gubbPreferredFirstSize", "gubbFirstPaneMinimum",
                "gubbSecondPaneMinimum", "gubbDividerThickness", "gubbClass", "sizePolicy"],
            "scrollpanel" => ["widgetResizable", "horizontalScrollBarPolicy", "verticalScrollBarPolicy",
                "gubbClass", "sizePolicy"],
            "expander" => ["gubbCaption", "gubbIsExpanded", "gubbClass", "sizePolicy"],
            "scrollbar" => ["gubbViewportId", "gubbOrientation", "gubbClass", "sizePolicy"],
            "scrollviewport" or "filebrowser" or "toolbar" => ["gubbClass", "sizePolicy"],
            _ => throw new InvalidOperationException($"No container properties for '{kind}'.")
        };
        string[] allowedChildren = ["property", "widget"];
        Check(widget, ["class", "name"], allowedChildren);
        Dictionary<string, XElement> properties = Properties(widget, allowedProperties);
        ValidateExpandingSizePolicy(widget, properties, name);

        var nodeProperties = new List<CompiledPropertyValue>();
        switch (kind)
        {
            case "groupbox":
                AddOptionalString("title", "caption");
                break;
            case "tabview":
                XElement[] pages = widget.Elements("widget").ToArray();
                string[] titles = pages.Select(ReadTabTitle).ToArray();
                nodeProperties.Add(new("page-titles", CompiledValue.From(JsonSerializer.Serialize(titles))));
                if (properties.TryGetValue("currentIndex", out XElement? selectedIndex))
                {
                    int selected = Number(selectedIndex, 0);
                    nodeProperties.Add(new("selected-index", CompiledValue.From((double)selected)));
                }
                break;
            case "splitcontainer":
                if (properties.TryGetValue("orientation", out XElement? orientation))
                {
                    string value = Text(orientation) switch
                    {
                        "Qt::Horizontal" or "Horizontal" => "left-right",
                        "Qt::Vertical" or "Vertical" => "top-bottom",
                        _ => throw Error(orientation, "QSplitter orientation must be horizontal or vertical.")
                    };
                    nodeProperties.Add(new("orientation", CompiledValue.From(value)));
                }
                AddOptionalNumber("gubbPreferredFirstSize", "preferred-first-size");
                AddOptionalNumber("gubbFirstPaneMinimum", "first-pane-minimum");
                AddOptionalNumber("gubbSecondPaneMinimum", "second-pane-minimum");
                AddOptionalNumber("gubbDividerThickness", "divider-thickness", positive: true);
                break;
            case "scrollpanel":
                if (properties.TryGetValue("widgetResizable", out XElement? resizable) && !Boolean(resizable))
                    throw Error(resizable, "QScrollArea widgetResizable=false is unsupported.");
                if (properties.TryGetValue("horizontalScrollBarPolicy", out XElement? horizontalPolicy))
                    nodeProperties.Add(new("horizontal-scroll-bar", CompiledValue.From(ScrollBarIsVisible(horizontalPolicy))));
                if (properties.TryGetValue("verticalScrollBarPolicy", out XElement? verticalPolicy) &&
                    !IsScrollBarPolicy(verticalPolicy, "ScrollBarAlwaysOn", "Qt::ScrollBarAlwaysOn"))
                    throw Error(verticalPolicy, "QScrollArea verticalScrollBarPolicy must be ScrollBarAlwaysOn.");
                break;
            case "expander":
                AddOptionalString("gubbCaption", "caption");
                if (properties.TryGetValue("gubbIsExpanded", out XElement? expanded))
                    nodeProperties.Add(new("is-expanded", CompiledValue.From(Boolean(expanded))));
                break;
            case "scrollbar":
                AddOptionalString("gubbViewportId", "viewport-id");
                AddOptionalString("gubbOrientation", "orientation");
                break;
        }

        Item[] children = kind switch
        {
            "tabview" => widget.Elements("widget").Select(page => ReadNamedContentWidget(page, names, readChild,
                "QTabWidget page", allowTitle: true)).ToArray(),
            "splitcontainer" => ReadSplitPanes(widget, names, readChild),
            "scrollpanel" or "scrollviewport" => ReadSingleWidgetContent(widget, names, readChild, kind),
            "scrollbar" or "filebrowser" => [],
            _ => ReadDirectChildren(widget, readChild)
        };
        if ((kind is "scrollbar" or "filebrowser") &&
            widget.Elements("widget").FirstOrDefault() is { } unexpectedChild)
            throw Error(unexpectedChild, $"{Required(widget, "class").Value} does not accept child widgets.");

        if (kind == "splitcontainer" && children.Length != 2)
            throw Error(widget, "QSplitter requires exactly two direct QWidget pane children.");
        if (kind == "toolbar" && (children.Length > 256 || children.Any(child => child.Node.Kind != "button")))
            throw Error(widget, "GubbToolBar accepts at most 256 direct QPushButton children.");

        string[] classes = Classes(properties);
        if (kind == "scrollbar" && !classes.Contains("gubb-scrollbar", StringComparer.Ordinal))
            classes = [.. classes, "gubb-scrollbar"];
        var node = new CompiledNodeDefinition(kind, name, "div", classes, properties: nodeProperties,
            content: [], events: []);
        return new Item(item, widget, row, column, span, node, null, null, null, [], Children: children);

        void AddOptionalString(string key, string compiledKey)
        {
            if (properties.TryGetValue(key, out XElement? value))
                nodeProperties.Add(new(compiledKey, CompiledValue.From(value.Value)));
        }

        void AddOptionalNumber(string key, string compiledKey, bool positive = false)
        {
            if (!properties.TryGetValue(key, out XElement? value)) return;
            string raw = Text(value);
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
                !double.IsFinite(number) || number < 0 || positive && number <= 0)
                throw Error(value, $"{key} must be a finite {(positive ? "positive" : "non-negative")} number.");
            nodeProperties.Add(new(compiledKey, CompiledValue.From(number)));
        }
    }

    private static Item[] ReadDirectChildren(XElement widget, Func<XElement, Item> readChild)
    {
        XElement[] childWidgets = widget.Elements("widget").ToArray();
        if (childWidgets.Any(child => Required(child, "class").Value == "QWidget"))
            throw Error(widget, "Use direct controls instead of an intermediate QWidget.");
        return childWidgets.Select(readChild).ToArray();
    }

    private static Item[] ReadSingleWidgetContent(XElement widget, HashSet<string> names, Func<XElement, Item> readChild,
        string kind)
    {
        XElement[] content = widget.Elements("widget").ToArray();
        if (content.Length == 0 && kind == "scrollpanel") return [];
        if (content.Length != 1 || Required(content[0], "class").Value != "QWidget")
            throw Error(widget, $"{kind} requires one direct QWidget child.");
        return [ReadNamedContentWidget(content[0], names, readChild, kind)];
    }

    private static Item[] ReadSplitPanes(XElement widget, HashSet<string> names, Func<XElement, Item> readChild)
    {
        XElement[] panes = widget.Elements("widget").ToArray();
        if (panes.Any(pane => Required(pane, "class").Value != "QWidget"))
            throw Error(widget, "QSplitter panes must be QWidget instances.");
        return panes.Select(pane => ReadNamedContentWidget(pane, names, readChild, "QSplitter pane")).ToArray();
    }

    private static Item ReadNamedContentWidget(XElement widget, HashSet<string> names, Func<XElement, Item> readChild,
        string description, bool allowTitle = false)
    {
        Check(widget, ["class", "name"], ["property", "widget", "attribute"]);
        if (Required(widget, "class").Value != "QWidget")
            throw Error(widget, $"{description} must be a QWidget.");
        Dictionary<string, XElement> properties = Properties(widget, "gubbClass", "sizePolicy");
        string name = ObjectName(widget, names);
        if (properties.ContainsKey("sizePolicy")) ValidateExpandingSizePolicy(widget, properties, name);
        if (widget.Elements("attribute").Any(attribute => !allowTitle || (string?)attribute.Attribute("name") != "title"))
            throw Error(widget.Elements("attribute").First(attribute => !allowTitle || (string?)attribute.Attribute("name") != "title"),
                $"{description} has an unsupported attribute.");
        var node = new CompiledNodeDefinition("element", name, "div", Classes(properties), content: []);
        Item[] children = widget.Elements("widget").Select(child =>
        {
            if (Required(child, "class").Value == "QWidget")
                throw Error(child, $"{description} accepts direct controls without another QWidget wrapper.");
            return readChild(child);
        }).ToArray();
        return new Item(widget, widget, 0, 0, 1, node, null, null, null, [], Children: children);
    }

    private static string ReadTabTitle(XElement page)
    {
        XElement[] attributes = page.Elements("attribute").ToArray();
        XElement? title = attributes.FirstOrDefault(attribute => (string?)attribute.Attribute("name") == "title");
        if (title is null) throw Error(page, "Each QTabWidget page requires a title attribute.");
        if (attributes.Length != 1) throw Error(attributes.First(attribute => attribute != title),
            "QTabWidget page attributes other than title are unsupported.");
        Check(title, ["name"], ["string"]);
        return Text(One(title, "string"), "notr");
    }

    private static bool ScrollBarIsVisible(XElement property)
    {
        if (IsScrollBarPolicy(property, "ScrollBarAlwaysOn", "Qt::ScrollBarAlwaysOn")) return true;
        if (IsScrollBarPolicy(property, "ScrollBarAlwaysOff", "Qt::ScrollBarAlwaysOff")) return false;
        throw Error(property, "QScrollArea horizontalScrollBarPolicy must be ScrollBarAlwaysOn or ScrollBarAlwaysOff.");
    }

    private static bool IsScrollBarPolicy(XElement property, string shortName, string qualifiedName)
    {
        string value = Text(property);
        return value == shortName || value == qualifiedName;
    }

}
