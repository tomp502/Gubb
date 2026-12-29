using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Gubb.Compilation;
using Gubb.Controls;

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
        "QTableWidget" => "qtablewidget",
        _ => null
    };

    private static Item ReadModelWidget(XElement item, XElement widget, string name, int row, int column,
        int span, string kind)
    {
        if (kind == "qtablewidget")
            return ReadBoundTable(item, widget, name, row, column, span);

        if (kind == "qcombobox")
            return ReadComboBox(item, widget, name, row, column, span);

        var properties = Properties(widget, "gubbClass", "sizePolicy", "gubbModel");
        ValidateExpandingSizePolicy(widget, properties, name);
        XElement model = properties.GetValueOrDefault("gubbModel")
            ?? throw Error(widget, $"Widget '{name}' requires a gubbModel property.");
        var node = new CompiledNodeDefinition(kind, name, kind == "statusbar" ? "footer" : "div", Classes(properties),
            properties: [new("model", CompiledValue.From(model.Value))]);
        return new Item(item, widget, row, column, span, node, null, null, null, []);
    }

    private static Item ReadComboBox(XElement item, XElement widget, string name, int row, int column, int span)
    {
        var properties = WidgetProperties(widget,
            ["gubbClass", "sizePolicy", "gubbModel", "currentIndex", "editable",
             "gubbOptionText", "gubbOptionValue", "gubbOptionSelector"], out var authored);
        ValidateExpandingSizePolicy(widget, properties, name);
        bool editable = properties.TryGetValue("editable", out XElement? editableValue) && Boolean(editableValue);
        string kind = editable ? "combobox" : "select";
        var bindings = ResolveBindings(kind, authored);

        XElement? text = properties.GetValueOrDefault("gubbOptionText");
        XElement? value = properties.GetValueOrDefault("gubbOptionValue");
        XElement? selector = properties.GetValueOrDefault("gubbOptionSelector");
        XElement? model = properties.GetValueOrDefault("gubbModel");
        XElement[] entries = widget.Elements("item").ToArray();
        FormOptionProjection? options = null;
        if (bindings.Any(binding => binding.Slot == "items"))
        {
            if (model is not null)
                throw Error(model, "A bound QComboBox cannot specify gubbModel.");
            if (entries.Length != 0)
                throw Error(entries[0], "A bound QComboBox cannot contain authored items.");
            options = new FormOptionProjection(text?.Value, value?.Value, selector?.Value);
        }
        else if ((text ?? value ?? selector) is { } unused)
        {
            throw Error(unused, "QComboBox option members require an items binding.");
        }

        string content;
        if (model is not null)
        {
            if (entries.Length != 0 || properties.ContainsKey("currentIndex"))
                throw Error(model, "A QComboBox gubbModel cannot be combined with native items or currentIndex.");
            content = model.Value;
        }
        else
        {
            int currentIndex = ReadCurrentIndex(properties, entries.Length, defaultIndex: entries.Length == 0 ? -1 : 0);
            if (!editable && currentIndex == -1 && entries.Length != 0)
                throw Error(properties["currentIndex"], "A non-empty GubbDropDownList requires a selected item.");
            content = ReadComboModel(widget, entries, kind, currentIndex);
        }

        var node = new CompiledNodeDefinition(kind, name, editable ? "div" : "select", Classes(properties),
            properties: [new(editable ? "model" : "options", CompiledValue.From(content))]);
        return new Item(item, widget, row, column, span, node, null, null, null, bindings, Options: options);
    }

    private static Item ReadBoundTable(XElement item, XElement widget, string name, int row, int column, int span)
    {
        XElement[] headings = widget.Elements("column").ToArray();
        if (headings.Length == 0)
            throw Error(widget, "A bound QTableWidget requires native column headings.");

        var allowed = new List<string> { "gubbClass", "sizePolicy", "rowCount", "columnCount", "gubbRowKey" };
        for (int index = 1; index <= headings.Length; index++)
        {
            string prefix = $"gubbColumn{index}";
            allowed.AddRange([prefix + "Width", prefix + "Editor", prefix + "Binding", prefix + "Choices"]);
        }

        var properties = WidgetProperties(widget, allowed.ToArray(), out var authored);
        ValidateExpandingSizePolicy(widget, properties, name);
        if (properties.TryGetValue("rowCount", out XElement? rowCount))
            Number(rowCount, 0, 0);
        if (properties.TryGetValue("columnCount", out XElement? columnCount))
            Number(columnCount, headings.Length, headings.Length);

        var bindings = ResolveBindings("datagrid", authored);
        if (!bindings.Any(binding => binding.Slot == "items"))
            throw Error(widget, "A QTableWidget requires gubbBindItems.");
        var source = bindings.SingleOrDefault(binding => binding.Slot == "columns");
        if (source.Source is null)
            throw Error(widget, "A QTableWidget requires gubbBindColumns.");
        bindings.Remove(source);

        var columns = new DataGridColumn[headings.Length];
        var replacements = new XElement?[headings.Length];
        for (int index = 0; index < headings.Length; index++)
        {
            string prefix = $"gubbColumn{index + 1}";
            columns[index] = ReadColumn(headings[index], prefix, properties);
            replacements[index] = properties.GetValueOrDefault(prefix + "Binding");
        }

        CompiledPropertyValue model;
        try
        {
            model = FormControlModels.DataGrid(columns);
        }
        catch (InvalidDataException error)
        {
            throw Error(widget, error.Message);
        }

        var grid = new GridSetup(source.Property, source.Source, properties.GetValueOrDefault("gubbRowKey")?.Value, replacements);
        var node = new CompiledNodeDefinition("datagrid", name, "div", Classes(properties), properties: [model]);
        return new Item(item, widget, row, column, span, node, null, null, null, bindings, Grid: grid);
    }

    private static string ColumnPropertyType(XElement property, string name)
    {
        if (name.EndsWith("Width", StringComparison.Ordinal))
            return property.Element("double") is not null ? "double" : "number";
        if (name.EndsWith("Choices", StringComparison.Ordinal))
            return "stringlist";
        return "string";
    }

    private static DataGridColumn ReadColumn(XElement column, string prefix, Dictionary<string, XElement> properties)
    {
        Check(column, [], ["property"]);
        XElement heading = Properties(column, "text").GetValueOrDefault("text")
            ?? throw Error(column, "Each QTableWidget column needs a text heading.");
        if (string.IsNullOrWhiteSpace(heading.Value) || !IsValidTextBoxText(heading.Value))
            throw Error(heading, "A QTableWidget heading must be non-empty single-line text.");

        XElement widthSource = properties.GetValueOrDefault(prefix + "Width")
            ?? throw Error(column, $"Set {prefix}Width on the QTableWidget.");
        if (!double.TryParse(Text(widthSource), NumberStyles.Float, CultureInfo.InvariantCulture, out double width) ||
            !double.IsFinite(width) || width <= 0)
            throw Error(widthSource, $"{prefix}Width must be a positive finite number.");

        XElement? editor = properties.GetValueOrDefault(prefix + "Editor");
        XElement? choices = properties.GetValueOrDefault(prefix + "Choices");
        if (choices is not null && editor?.Value != "FixedChoice")
            throw Error(choices, $"{prefix}Choices requires a FixedChoice editor.");

        switch (editor?.Value)
        {
            case null or "Text":
                return new DataGridColumn(heading.Value, width);
            case "CheckBox":
                return DataGridColumn.CheckBox(heading.Value, width);
            case "FixedChoice":
                if (choices is null)
                    throw Error(editor, $"FixedChoice requires {prefix}Choices.");
                Check(choices, ["notr"], ["string"]);
                try
                {
                    return DataGridColumn.FixedChoice(heading.Value, width,
                        choices.Elements("string").Select(choice => Text(choice, "notr")));
                }
                catch (ArgumentException error)
                {
                    throw Error(choices, error.Message);
                }
            default:
                throw Error(editor, $"{prefix}Editor must be Text, CheckBox or FixedChoice.");
        }
    }

    private static string ReadComboModel(XElement widget, XElement[] entries, string kind, int currentIndex)
    {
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
