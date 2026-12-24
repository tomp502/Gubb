using System.Text.Json;
using System.Xml.Linq;
using Gubb.Compilation;

namespace Gubb.Qt;

public static partial class QtUiCompiler
{
    private static string? ModelWidgetKind(string widgetClass) => widgetClass switch
    {
        "GubbDomainUpDown" => "domainupdown",
        "GubbTreeView" => "treeview",
        "GubbListView" => "listview",
        "GubbDataGrid" => "datagrid",
        "GubbPropertyGrid" => "propertygrid",
        "GubbBarChart" => "barchart",
        "GubbRichTextView" => "richtextview",
        "GubbStatusBar" => "statusbar",
        "QComboBox" => "qcombobox",
        _ => null
    };

    private static Item ReadModelWidget(XElement item, XElement widget, string name, int row, int column,
        int span, string kind)
    {
        string[] extraProperties = kind switch
        {
            "qcombobox" => ["currentIndex", "editable"],
            _ => []
        };
        var properties = Properties(widget, ["gubbClass", "sizePolicy", "gubbModel", .. extraProperties]);
        ValidateExpandingSizePolicy(widget, properties, name);

        if (kind == "qcombobox")
        {
            bool editable = properties.TryGetValue("editable", out XElement? editableValue) && Boolean(editableValue);
            kind = editable ? "combobox" : "select";
        }

        string model;
        string tag = kind == "statusbar" ? "footer" : kind == "select" ? "select" : "div";

        if (kind is "select" or "combobox")
        {
            bool hasNativeItems = widget.Elements("item").Any();
            bool hasCurrentIndex = properties.ContainsKey("currentIndex");
            if (properties.TryGetValue("gubbModel", out XElement? authoredModel))
            {
                if (hasNativeItems || hasCurrentIndex)
                    throw Error(authoredModel, "A QComboBox gubbModel cannot be combined with native items or currentIndex.");
                model = authoredModel.Value;
            }
            else
            {
                XElement[] entries = widget.Elements("item").ToArray();
                int currentIndex = ReadCurrentIndex(properties, entries.Length, defaultIndex: entries.Length == 0 ? -1 : 0);
                if (kind == "select" && currentIndex == -1 && entries.Length != 0)
                    throw Error(properties["currentIndex"], "A non-empty GubbDropDownList requires a selected item.");
                model = ReadComboModel(widget, kind, currentIndex);
            }
        }
        else
        {
            XElement modelProperty = properties.GetValueOrDefault("gubbModel")
                ?? throw Error(widget, $"Widget '{name}' requires a gubbModel property.");
            model = modelProperty.Value;
        }

        var nodeProperties = new List<CompiledPropertyValue>
        {
            new(kind == "select" ? "options" : "model", CompiledValue.From(model))
        };
        var node = new CompiledNodeDefinition(kind, name, tag, Classes(properties), properties: nodeProperties);
        return new Item(item, widget, row, column, span, node, null, null, null, []);
    }

    private static string ReadComboModel(XElement widget, string kind, int currentIndex)
    {
        XElement[] entries = widget.Elements("item").ToArray();
        if (entries.Length > 256)
            throw Error(widget, "A model-backed QComboBox cannot contain more than 256 items.");

        var items = new List<string>(entries.Length);
        foreach (XElement entry in entries)
        {
            Check(entry, [], ["property"]);
            Dictionary<string, XElement> entryProperties = Properties(entry, "text");
            if (!entryProperties.TryGetValue("text", out XElement? text))
                throw Error(entry, "Each model-backed QComboBox item requires a text string property.");
            items.Add(text.Value);
        }

        if (kind == "select")
        {
            return JsonSerializer.Serialize(items.Select((text, index) => new
            {
                text,
                value = (string?)null,
                selected = index == currentIndex
            }));
        }

        string currentText = currentIndex < 0 ? string.Empty : items[currentIndex];

        return JsonSerializer.Serialize(new
        {
            items,
            text = currentText,
            suggestionsEnabled = false
        });
    }

    private static int ReadCurrentIndex(Dictionary<string, XElement> properties, int itemCount, int defaultIndex)
    {
        if (!properties.TryGetValue("currentIndex", out XElement? currentIndex)) return defaultIndex;
        int value = Number(currentIndex, -1, itemCount - 1);
        return value;
    }
}
