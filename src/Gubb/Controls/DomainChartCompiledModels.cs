using System.Text;
using System.Text.Json;

namespace Gubb.Controls;

internal sealed record DomainUpDownCompiledModel(string[] Items, int SelectedIndex)
{
    internal static DomainUpDownCompiledModel Parse(string json)
    {
        try
        {
            using JsonDocument document = ParseJson(json);
            JsonElement root = document.RootElement;
            RequireObjectKeys(root, "items", "selectedIndex");

            JsonElement itemsElement = root.GetProperty("items");
            JsonElement indexElement = root.GetProperty("selectedIndex");
            if (itemsElement.ValueKind != JsonValueKind.Array || indexElement.ValueKind != JsonValueKind.Number ||
                !indexElement.TryGetInt32(out int selectedIndex))
                throw new InvalidDataException("DomainUpDown model requires items and an integer selectedIndex.");

            string[] items = itemsElement.EnumerateArray().Select(item =>
            {
                if (item.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("DomainUpDown items must be strings.");

                string value = item.GetString()!;
                try { DomainUpDown.ValidateText(value, "items"); }
                catch (ArgumentException error) { throw new InvalidDataException("DomainUpDown item text is invalid.", error); }
                return value;
            }).ToArray();

            if (selectedIndex < -1 || selectedIndex >= items.Length)
                throw new InvalidDataException("DomainUpDown selectedIndex is outside the item range.");
            return new(items, selectedIndex);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or FormatException)
        { throw new InvalidDataException("DomainUpDown model is invalid.", error); }
    }

    internal static bool IsValid(string json)
    {
        try { _ = Parse(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal string ToCanonicalJson() => JsonSerializer.Serialize(new { items = Items, selectedIndex = SelectedIndex });

    private static JsonDocument ParseJson(string json)
    {
        try
        {
            if (json is null || !WellFormedUtf16(json) || Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                throw new InvalidDataException("DomainUpDown model exceeds the compiled String limit or contains invalid UTF-16.");
            return JsonDocument.Parse(json, new JsonDocumentOptions
            {
                MaxDepth = 4,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow
            });
        }
        catch (JsonException error) { throw new InvalidDataException("DomainUpDown model is invalid JSON.", error); }
    }

    internal static bool WellFormedUtf16(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (++i >= value.Length || !char.IsLowSurrogate(value[i])) return false;
            }
            else if (char.IsLowSurrogate(value[i])) return false;
        }
        return true;
    }

    internal static void RequireObjectKeys(JsonElement element, params string[] expected)
    {
        switch (CompiledModelJson.ValidateFixedFieldSet(element, expected))
        {
            case CompiledModelJson.FixedFieldSetValidation.Valid:
                return;
            case CompiledModelJson.FixedFieldSetValidation.NotObject:
                throw new InvalidDataException("Model must be a JSON object.");
            case CompiledModelJson.FixedFieldSetValidation.Missing:
                throw new InvalidDataException("Model omits a required field.");
            default:
                throw new InvalidDataException("Model contains a duplicate or unknown field.");
        }
    }
}

internal sealed record BarChartCompiledBar(string Label, double Value);

internal sealed record BarChartCompiledModel(double Maximum, BarChartCompiledBar[] Bars)
{
    internal static BarChartCompiledModel Parse(string json)
    {
        try
        {
            if (json is null || !DomainUpDownCompiledModel.WellFormedUtf16(json) || Encoding.UTF8.GetByteCount(json) > 1024 * 1024)
                throw new InvalidDataException("BarChart model exceeds the compiled String byte limit or contains invalid UTF-16.");

            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                MaxDepth = 5,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow
            });
            JsonElement root = document.RootElement;
            DomainUpDownCompiledModel.RequireObjectKeys(root, "maximum", "bars");

            JsonElement maximumElement = root.GetProperty("maximum");
            JsonElement barsElement = root.GetProperty("bars");
            if (maximumElement.ValueKind != JsonValueKind.Number || !maximumElement.TryGetDouble(out double maximum) ||
                !double.IsFinite(maximum) || maximum <= 0 || barsElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("BarChart model requires a positive finite maximum and a bars array.");

            BarChartCompiledBar[] bars = barsElement.EnumerateArray().Select(element =>
            {
                DomainUpDownCompiledModel.RequireObjectKeys(element, "label", "value");
                JsonElement labelElement = element.GetProperty("label");
                JsonElement valueElement = element.GetProperty("value");
                if (labelElement.ValueKind != JsonValueKind.String || valueElement.ValueKind != JsonValueKind.Number ||
                    !valueElement.TryGetDouble(out double value) || !double.IsFinite(value) || value < 0 || value > maximum)
                    throw new InvalidDataException("BarChart bars require valid labels and finite values from zero through maximum.");

                string label = labelElement.GetString()!;
                try { BarChart.ValidateLabel(label, "bars"); }
                catch (ArgumentException error) { throw new InvalidDataException("BarChart label is invalid.", error); }
                return new BarChartCompiledBar(label, value);
            }).ToArray();

            return new(maximum, bars);
        }
        catch (InvalidDataException) { throw; }
        catch (JsonException error) { throw new InvalidDataException("BarChart model is invalid JSON.", error); }
        catch (InvalidOperationException error) { throw new InvalidDataException("BarChart model contains a value of the wrong JSON type.", error); }
    }

    internal static bool IsValid(string json)
    {
        try { _ = Parse(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal string ToCanonicalJson() => JsonSerializer.Serialize(new
    {
        maximum = Maximum,
        bars = Bars.Select(bar => new { label = bar.Label, value = bar.Value })
    });
}
