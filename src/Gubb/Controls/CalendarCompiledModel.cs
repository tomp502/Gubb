using System.Text;
using System.Text.Json;
using Gubb.Compilation;

namespace Gubb.Controls;

internal sealed record CalendarCompiledModel(DateOnly DisplayMonth, DateOnly? SelectedDate)
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static CalendarCompiledModel Parse(string json)
    {
        try
        {
            if (json is null || StrictUtf8.GetByteCount(json) > 1024 * 1024)
                throw new InvalidDataException("Calendar model is invalid or exceeds the compiled String byte limit.");
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Calendar model must be a JSON object.");

            DateOnly? displayMonth = null;
            DateOnly? selectedDate = null;
            bool sawDisplayMonth = false, sawSelectedDate = false;
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (property.NameEquals("displayMonth"))
                {
                    if (sawDisplayMonth || property.Value.ValueKind != JsonValueKind.String ||
                        !CompiledUiCodec.TryParseCanonicalDate(property.Value.GetString()!, out DateOnly parsed) || parsed.Day != 1)
                        throw new InvalidDataException("Calendar displayMonth must be a unique first-of-month canonical date.");
                    displayMonth = parsed;
                    sawDisplayMonth = true;
                }
                else if (property.NameEquals("selectedDate"))
                {
                    if (sawSelectedDate) throw new InvalidDataException("Calendar selectedDate cannot be duplicated.");
                    if (property.Value.ValueKind == JsonValueKind.String)
                    {
                        if (!CompiledUiCodec.TryParseCanonicalDate(property.Value.GetString()!, out DateOnly parsed))
                            throw new InvalidDataException("Calendar selectedDate must be a canonical date or null.");
                        selectedDate = parsed;
                    }
                    else if (property.Value.ValueKind != JsonValueKind.Null)
                        throw new InvalidDataException("Calendar selectedDate must be a canonical date or null.");
                    sawSelectedDate = true;
                }
                else throw new InvalidDataException($"Calendar model contains unsupported field '{property.Name}'.");
            }
            if (!sawDisplayMonth || !sawSelectedDate)
                throw new InvalidDataException("Calendar model requires displayMonth and selectedDate.");
            return new CalendarCompiledModel(displayMonth!.Value, selectedDate);
        }
        catch (JsonException error) { throw new InvalidDataException("Calendar model is not valid JSON.", error); }
        catch (ArgumentException error) { throw new InvalidDataException("Calendar model contains malformed text.", error); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Calendar model contains malformed text.", error); }
    }

    internal bool IsValid => DisplayMonth.Day == 1;
    internal string ToCanonicalJson() => "{\"displayMonth\":\"" + DisplayMonth.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) +
        "\",\"selectedDate\":" + (SelectedDate is { } selected
            ? "\"" + selected.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + "\""
            : "null") + "}";

    internal static bool IsValidJson(string json)
    {
        try { return Parse(json).IsValid; }
        catch (InvalidDataException) { return false; }
    }
}
