using System.Globalization;
using System.Text;
using System.Text.Json;
using Gubb.Styling;

namespace Gubb.Controls;

internal sealed record PropertyGridCompiledItem(string Key, string Name, string Value, bool IsReadOnly);

internal sealed record PropertyGridCompiledModel(PropertyGridCompiledItem[] Items)
{
    internal static PropertyGridCompiledModel Parse(string json) => CompiledModelJson.ParseModel(json, root =>
    {
        CompiledModelJson.RequireKeys(root, "items");
        JsonElement itemArray = root.GetProperty("items");
        if (itemArray.ValueKind != JsonValueKind.Array)
            throw CompiledModelJson.InvalidModel();

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var items = new List<PropertyGridCompiledItem>();
        foreach (JsonElement item in itemArray.EnumerateArray())
        {
            CompiledModelJson.RequireKeys(item, "key", "name", "value", "isReadOnly");
            string key = CompiledModelJson.ReadString(item, "key");
            string name = CompiledModelJson.ReadString(item, "name");
            string value = CompiledModelJson.ReadString(item, "value");
            JsonElement readOnlyElement = item.GetProperty("isReadOnly");
            if (!keys.Add(key) || readOnlyElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw CompiledModelJson.InvalidModel();

            try { PropertyGridItem.ValidateValue(value, "value"); }
            catch (ArgumentException error) { throw new InvalidDataException("Invalid PropertyGrid value.", error); }
            items.Add(new PropertyGridCompiledItem(key, name, value, readOnlyElement.GetBoolean()));
        }

        return new PropertyGridCompiledModel(items.ToArray());
    });

    internal static bool IsValid(string json)
    {
        try { _ = Parse(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal string ToCanonicalJson() => CompiledModelJson.SerializeCanonical(new
    {
        items = Items.Select(item => new
        {
            key = item.Key,
            name = item.Name,
            value = item.Value,
            isReadOnly = item.IsReadOnly
        })
    });

    internal void Verify(PropertyGrid grid)
    {
        IReadOnlyList<PropertyGridItem> actual = grid.Items;
        if (actual.Count != Items.Length)
            throw new InvalidDataException("The PropertyGrid factory must supply the complete compiled tuple.");

        for (int index = 0; index < Items.Length; index++)
        {
            PropertyGridItem actualItem = actual[index];
            PropertyGridCompiledItem expectedItem = Items[index];
            if (actualItem.Key != expectedItem.Key || actualItem.Name != expectedItem.Name ||
                actualItem.Value != expectedItem.Value || actualItem.IsReadOnly != expectedItem.IsReadOnly)
                throw new InvalidDataException("The PropertyGrid factory must supply the complete compiled tuple.");
        }
    }
}

internal sealed record DataGridCompiledModel(DataGridColumn[] Columns, string[][] Rows)
{
    internal static DataGridCompiledModel Parse(string json) => ParseCore(json, allowBoundAuthoring: false).Model;

    internal static (DataGridCompiledModel Model, string?[] ColumnBindings) ParseBoundAuthoring(string json) =>
        ParseCore(json, allowBoundAuthoring: true);

    private static (DataGridCompiledModel Model, string?[] ColumnBindings) ParseCore(string json, bool allowBoundAuthoring) =>
        CompiledModelJson.ParseModel(json, root =>
    {
        CompiledModelJson.RequireKeys(root, "columns", "rows");
        JsonElement columnArray = root.GetProperty("columns");
        JsonElement rowArray = root.GetProperty("rows");
        if (columnArray.ValueKind != JsonValueKind.Array || rowArray.ValueKind != JsonValueKind.Array)
            throw CompiledModelJson.InvalidModel();

        var columns = new List<DataGridColumn>();
        List<string?>? columnBindings = allowBoundAuthoring ? [] : null;
        double totalWidth = 0;
        foreach (JsonElement column in columnArray.EnumerateArray())
        {
            bool hasBinding = allowBoundAuthoring && column.ValueKind == JsonValueKind.Object &&
                column.TryGetProperty("binding", out _);
            string? binding = hasBinding ? CompiledModelJson.ReadString(column, "binding") : null;
            string editor = column.ValueKind == JsonValueKind.Object && column.TryGetProperty("editor", out _)
                ? CompiledModelJson.ReadString(column, "editor") : "text";
            DataGridColumn parsedColumn = editor switch
            {
                "text" => ParseTextColumn(column, hasBinding),
                "checkbox" => ParseCheckBoxColumn(column, hasBinding),
                "fixed-choice" => ParseFixedChoiceColumn(column, hasBinding),
                _ => throw CompiledModelJson.InvalidModel()
            };
            try { TextBox.ValidateSingleLineText(parsedColumn.Header); }
            catch (ArgumentException error) { throw new InvalidDataException("Invalid DataGrid header.", error); }
            double width = parsedColumn.Width;
            if (width <= 0 || !double.IsFinite(totalWidth + width))
                throw CompiledModelJson.InvalidModel();
            totalWidth += width;
            columns.Add(parsedColumn);
            columnBindings?.Add(binding);
        }
        if (columns.Count == 0)
            throw CompiledModelJson.InvalidModel();

        if (allowBoundAuthoring && rowArray.GetArrayLength() != 0)
            throw CompiledModelJson.InvalidModel();

        var rows = new List<string[]>();
        foreach (JsonElement row in rowArray.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != columns.Count)
                throw CompiledModelJson.InvalidModel();

            var cells = new string[columns.Count];
            int columnIndex = 0;
            foreach (JsonElement cell in row.EnumerateArray())
            {
                if (cell.ValueKind != JsonValueKind.String)
                    throw CompiledModelJson.InvalidModel();
                string text = cell.GetString()!;
                try { TextBox.ValidateSingleLineText(text); }
                catch (ArgumentException error) { throw new InvalidDataException("Invalid DataGrid cell.", error); }
                DataGridColumn definition = columns[columnIndex];
                if (!definition.AcceptsValue(text)) throw CompiledModelJson.InvalidModel();
                cells[columnIndex++] = text;
            }
            rows.Add(cells);
        }

        var model = new DataGridCompiledModel(columns.ToArray(), rows.ToArray());
        return (model, columnBindings?.ToArray() ?? []);
    });

    internal static bool IsValid(string json)
    {
        try { _ = Parse(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal string ToCanonicalJson() => CompiledModelJson.SerializeCanonical(new
    {
        columns = Columns.Select(column => column.EditorKind switch
        {
            DataGridColumnEditorKind.Text => (object)new { header = column.Header, width = column.Width },
            DataGridColumnEditorKind.CheckBox => new { header = column.Header, width = column.Width, editor = "checkbox" },
            DataGridColumnEditorKind.FixedChoice => new { header = column.Header, width = column.Width,
                editor = "fixed-choice", choices = column.Choices },
            _ => throw new InvalidDataException("Unsupported DataGrid editor kind.")
        }),
        rows = Rows
    });

    private static DataGridColumn ParseTextColumn(JsonElement column, bool hasBinding)
    {
        if (hasBinding)
            CompiledModelJson.RequireKeys(column, "header", "width", "binding");
        else
            CompiledModelJson.RequireKeys(column, "header", "width");
        return new DataGridColumn(CompiledModelJson.ReadString(column, "header"),
            CompiledModelJson.ReadFiniteNumber(column.GetProperty("width")));
    }

    private static DataGridColumn ParseCheckBoxColumn(JsonElement column, bool hasBinding)
    {
        if (hasBinding)
            CompiledModelJson.RequireKeys(column, "header", "width", "editor", "binding");
        else
            CompiledModelJson.RequireKeys(column, "header", "width", "editor");
        return DataGridColumn.CheckBox(CompiledModelJson.ReadString(column, "header"),
            CompiledModelJson.ReadFiniteNumber(column.GetProperty("width")));
    }

    private static DataGridColumn ParseFixedChoiceColumn(JsonElement column, bool hasBinding)
    {
        if (hasBinding)
            CompiledModelJson.RequireKeys(column, "header", "width", "editor", "choices", "binding");
        else
            CompiledModelJson.RequireKeys(column, "header", "width", "editor", "choices");
        JsonElement choicesElement = column.GetProperty("choices");
        if (choicesElement.ValueKind != JsonValueKind.Array)
            throw CompiledModelJson.InvalidModel();
        string[] choices = choicesElement.EnumerateArray().Select(choice =>
            choice.ValueKind == JsonValueKind.String ? choice.GetString()! : throw CompiledModelJson.InvalidModel()).ToArray();
        try
        {
            return DataGridColumn.FixedChoice(CompiledModelJson.ReadString(column, "header"),
                CompiledModelJson.ReadFiniteNumber(column.GetProperty("width")), choices);
        }
        catch (ArgumentException error) { throw new InvalidDataException("Invalid DataGrid fixed-choice column.", error); }
    }

    internal void Verify(DataGrid grid) => grid.VerifyCompiledModel(this);
}

internal sealed record RichTextViewCompiledModel(RichTextRun[] Runs)
{
    internal static RichTextViewCompiledModel Parse(string json) => CompiledModelJson.ParseModel(json, root =>
    {
        CompiledModelJson.RequireKeys(root, "runs");
        JsonElement runArray = root.GetProperty("runs");
        if (runArray.ValueKind != JsonValueKind.Array)
            throw CompiledModelJson.InvalidModel();

        var runs = new List<RichTextRun>();
        foreach (JsonElement run in runArray.EnumerateArray())
        {
            CompiledModelJson.RequireKeys(run, "text", "foreground", "fontSize");
            string text = CompiledModelJson.ReadString(run, "text");
            RgbColor? foreground = ReadForeground(run.GetProperty("foreground"));
            double? fontSize = ReadFontSize(run.GetProperty("fontSize"));
            try { RichTextRunValidation.Validate(text); }
            catch (ArgumentException error) { throw new InvalidDataException("Invalid RichTextView text.", error); }
            runs.Add(new RichTextRun(text, foreground, fontSize));
        }

        return new RichTextViewCompiledModel(runs.ToArray());
    });

    internal static bool IsValid(string json)
    {
        try { _ = Parse(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal string ToCanonicalJson() => CompiledModelJson.SerializeCanonical(new
    {
        runs = Runs.Select(run => new
        {
            text = run.Text,
            foreground = run.Foreground is RgbColor colour
                ? $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}"
                : null,
            fontSize = run.FontSize
        })
    });

    private static RgbColor? ReadForeground(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Null)
            return null;
        if (element.ValueKind != JsonValueKind.String)
            throw CompiledModelJson.InvalidModel();

        string value = element.GetString()!;
        if (value.Length != 7 || value[0] != '#' ||
            !byte.TryParse(value.AsSpan(1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte red) ||
            !byte.TryParse(value.AsSpan(3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte green) ||
            !byte.TryParse(value.AsSpan(5, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte blue))
            throw CompiledModelJson.InvalidModel();
        return new RgbColor(red, green, blue);
    }

    private static double? ReadFontSize(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Null)
            return null;
        double fontSize = CompiledModelJson.ReadFiniteNumber(element);
        if (fontSize <= 0)
            throw CompiledModelJson.InvalidModel();
        return fontSize;
    }
}

internal sealed record StatusBarCompiledPanel(string Text, double? Width);

internal sealed record StatusBarCompiledModel(StatusBarCompiledPanel[] Panels)
{
    internal static StatusBarCompiledModel Parse(string json) => CompiledModelJson.ParseModel(json, root =>
    {
        CompiledModelJson.RequireKeys(root, "panels");
        JsonElement panelArray = root.GetProperty("panels");
        if (panelArray.ValueKind != JsonValueKind.Array || panelArray.GetArrayLength() == 0)
            throw CompiledModelJson.InvalidModel();

        var panels = new List<StatusBarCompiledPanel>();
        foreach (JsonElement panel in panelArray.EnumerateArray())
        {
            CompiledModelJson.RequireKeys(panel, "text", "width");
            string text = CompiledModelJson.ReadString(panel, "text");
            double? width = ReadWidth(panel.GetProperty("width"));
            try { StatusBarPanel.ValidateText(text, "text"); }
            catch (ArgumentException error) { throw new InvalidDataException("Invalid StatusBar text.", error); }
            panels.Add(new StatusBarCompiledPanel(text, width));
        }
        if (panels.Take(panels.Count - 1).Any(panel => panel.Width is null))
            throw CompiledModelJson.InvalidModel();

        return new StatusBarCompiledModel(panels.ToArray());
    });

    internal static bool IsValid(string json)
    {
        try { _ = Parse(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal string ToCanonicalJson() => CompiledModelJson.SerializeCanonical(new
    {
        panels = Panels.Select(panel => new { text = panel.Text, width = panel.Width })
    });

    internal void Verify(StatusBar statusBar)
    {
        IReadOnlyList<StatusBarPanel> actual = statusBar.Panels;
        if (actual.Count != Panels.Length)
            throw new InvalidDataException("The StatusBar factory must supply the complete compiled tuple.");

        for (int index = 0; index < Panels.Length; index++)
        {
            if (actual[index].Text != Panels[index].Text || actual[index].Width != Panels[index].Width)
                throw new InvalidDataException("The StatusBar factory must supply the complete compiled tuple.");
        }
    }

    private static double? ReadWidth(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Null)
            return null;
        double width = CompiledModelJson.ReadFiniteNumber(element);
        if (width <= 0)
            throw CompiledModelJson.InvalidModel();
        return width;
    }
}

internal static class CompiledModelJson
{
    private const int MaximumStringBytes = 1024 * 1024;

    internal enum FixedFieldSetValidation { Valid, NotObject, UnexpectedOrDuplicate, Missing }

    internal static T ParseModel<T>(string json, Func<JsonElement, T> parse)
    {
        try
        {
            if (json is null || !Gubb.Utf16Text.IsWellFormed(json) ||
                Encoding.UTF8.GetByteCount(json) > MaximumStringBytes)
                throw InvalidModel();
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            return parse(document.RootElement);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException("Compiled model is invalid.", error);
        }
    }

    internal static void RequireKeys(JsonElement element, params string[] expectedNames)
    {
        if (ValidateFixedFieldSet(element, expectedNames) != FixedFieldSetValidation.Valid)
            throw InvalidModel();
    }

    internal static void RequireObjectKeys(JsonElement element, params string[] expectedNames)
    {
        switch (ValidateFixedFieldSet(element, expectedNames))
        {
            case FixedFieldSetValidation.Valid:
                return;
            case FixedFieldSetValidation.NotObject:
                throw new InvalidDataException("Model must be a JSON object.");
            case FixedFieldSetValidation.Missing:
                throw new InvalidDataException("Model omits a required field.");
            default:
                throw new InvalidDataException("Model contains a duplicate or unknown field.");
        }
    }

    internal static FixedFieldSetValidation ValidateFixedFieldSet(JsonElement element, params string[] expectedNames)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return FixedFieldSetValidation.NotObject;

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
            if (!names.Add(property.Name) || !expectedNames.Contains(property.Name, StringComparer.Ordinal))
                return FixedFieldSetValidation.UnexpectedOrDuplicate;
        return names.Count == expectedNames.Length ? FixedFieldSetValidation.Valid : FixedFieldSetValidation.Missing;
    }

    internal static string ReadString(JsonElement element, string name)
    {
        JsonElement valueElement = element.GetProperty(name);
        if (valueElement.ValueKind != JsonValueKind.String)
            throw InvalidModel();
        string value = valueElement.GetString()!;
        if (!Gubb.Utf16Text.IsWellFormed(value))
            throw InvalidModel();
        return value;
    }

    internal static double ReadFiniteNumber(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out double value) || !double.IsFinite(value))
            throw InvalidModel();
        return value;
    }

    internal static string SerializeCanonical<T>(T value)
    {
        string json = JsonSerializer.Serialize(value);
        if (Encoding.UTF8.GetByteCount(json) > MaximumStringBytes)
            throw new InvalidDataException("Canonical model exceeds the compiled String byte limit.");
        return json;
    }

    internal static InvalidDataException InvalidModel() => new("Compiled model has invalid fields or values.");
}

internal static class RichTextRunValidation
{
    internal static void Validate(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[++index]))
                    throw new ArgumentException("Text must contain well-formed UTF-16.");
            }
            else if (char.IsLowSurrogate(character) || char.IsControl(character) || character is '\u2028' or '\u2029')
            {
                throw new ArgumentException("Text must be single-line.");
            }
        }
    }
}
