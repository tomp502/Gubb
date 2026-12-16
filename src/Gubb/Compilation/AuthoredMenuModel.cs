using System.Text.Json;

namespace Gubb.Compilation;

/// <summary>Bounded source metadata for one authored menu bar, without runtime callbacks.</summary>
internal sealed class AuthoredMenuModel
{
    public const int MaximumBytes = 1024 * 1024;
    public IReadOnlyList<AuthoredMenuHeader> Headers { get; }
    public string? BarLabel { get; }
    public string? BarLabelledBy { get; }

    public AuthoredMenuModel(IReadOnlyList<AuthoredMenuHeader> headers, string? barLabel = null, string? barLabelledBy = null)
    {
        Headers = Array.AsReadOnly((headers ?? throw new ArgumentNullException(nameof(headers))).ToArray());
        BarLabel = barLabel;
        BarLabelledBy = barLabelledBy;
        Validate();
    }

    public string ToCanonicalJson()
    {
        string json = JsonSerializer.Serialize(new { barLabel = BarLabel, barLabelledBy = BarLabelledBy, headers = Headers.Select(header => new
        {
            id = header.Id,
            label = header.Label,
            popupLabel = header.PopupLabel,
            popupHidden = header.PopupHidden,
            items = header.Items.Select(SerializeItem).ToArray()
        }).ToArray() });
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaximumBytes)
            throw new InvalidDataException("Authored menu metadata exceeds the compiled String byte limit.");
        return json;
    }

    public static AuthoredMenuModel Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaximumBytes)
            throw new InvalidDataException("Authored menu metadata exceeds the compiled String byte limit.");
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            RequireObject(root, "Authored menu metadata must be an object.");
            if (root.EnumerateObject().Count() != 3 || !root.TryGetProperty("headers", out JsonElement headers) || headers.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Authored menu metadata must contain bar labels and a headers array.");
            var parsed = new List<AuthoredMenuHeader>();
            foreach (JsonElement header in headers.EnumerateArray())
            {
                RequireExactProperties(header, "id", "label", "popupLabel", "popupHidden", "items");
                if (!header.TryGetProperty("items", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("An authored menu header requires an items array.");
                parsed.Add(new AuthoredMenuHeader(ReadString(header, "id"), ReadString(header, "label"), items.EnumerateArray().Select(item => ParseItem(item)).ToArray(),
                    ReadOptionalString(header, "popupLabel"), ReadBoolean(header, "popupHidden")));
            }
            var result = new AuthoredMenuModel(parsed, ReadOptionalString(root, "barLabel"), ReadOptionalString(root, "barLabelledBy"));
            if (!string.Equals(result.ToCanonicalJson(), json, StringComparison.Ordinal))
                throw new InvalidDataException("Authored menu metadata must use its canonical JSON encoding.");
            return result;
        }
        catch (JsonException error) { throw new InvalidDataException("Authored menu metadata is malformed JSON.", error); }
    }

    public static bool IsValid(string json)
    {
        try { _ = Parse(json); return true; }
        catch (InvalidDataException) { return false; }
    }

    public static bool IsBoundedJsonString(string? json) => json is not null && json.Length != 0 && json[0] == '{' &&
        System.Text.Encoding.UTF8.GetByteCount(json) <= MaximumBytes;

    private void Validate()
    {
        if (Headers.Count == 0 || Headers.Count > 256) throw new InvalidDataException("An authored menu bar requires 1–256 headers.");
        if (BarLabel is not null && string.IsNullOrWhiteSpace(BarLabel)) throw new InvalidDataException("An authored menu bar label must be non-blank.");
        if (BarLabelledBy is not null && string.IsNullOrWhiteSpace(BarLabelledBy)) throw new InvalidDataException("An authored menu bar labelledby value must be non-blank.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (AuthoredMenuHeader header in Headers)
        {
            if (header is null || string.IsNullOrWhiteSpace(header.Id) || !ids.Add(header.Id))
                throw new InvalidDataException("Authored menu headers require unique non-blank IDs.");
            ValidateLabel(header.Label, "header");
            if (header.PopupLabel is not null && string.IsNullOrWhiteSpace(header.PopupLabel)) throw new InvalidDataException("An authored popup label must be non-blank.");
            ValidateItems(header.Items, allowSubmenu: true);
        }
    }

    private static void ValidateItems(IReadOnlyList<AuthoredMenuItem> items, bool allowSubmenu)
    {
        if (items is null || items.Count == 0 || items.Count > 256 || !items.Any(item => item is AuthoredMenuAction || item is AuthoredMenuSubmenu))
            throw new InvalidDataException("An authored menu list requires 1–256 rows and at least one action.");
        foreach (AuthoredMenuItem item in items)
        {
            switch (item)
            {
                case AuthoredMenuAction action:
                    ValidateLabel(action.Label, "command");
                    if (!IsValidCommandKey(action.CommandKey)) throw new InvalidDataException("An authored menu command key is invalid.");
                    break;
                case AuthoredMenuSeparator:
                    break;
                case AuthoredMenuSubmenu submenu when allowSubmenu:
                    ValidateLabel(submenu.Label, "submenu");
                    if (submenu.AriaLabel is not null && string.IsNullOrWhiteSpace(submenu.AriaLabel))
                        throw new InvalidDataException("An authored submenu label must be non-blank.");
                    ValidateItems(submenu.Items, allowSubmenu: false);
                    break;
                default:
                    throw new InvalidDataException("Authored menu submenus may contain only actions and separators and may be one level deep.");
            }
        }
    }

    public static bool IsValidCommandKey(string? value) => value is not null && value.Length is >= 1 and <= 64 &&
        value.All(character => character is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-');

    internal static void ValidateLabel(string label, string kind)
    {
        if (string.IsNullOrWhiteSpace(label) || label.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
            throw new InvalidDataException($"An authored menu {kind} requires non-blank single-line text.");
    }

    private static object SerializeItem(AuthoredMenuItem item) => item switch
    {
        AuthoredMenuAction action => new { type = "action", label = action.Label, command = action.CommandKey },
        AuthoredMenuSeparator => new { type = "separator" },
        AuthoredMenuSubmenu submenu => new { type = "submenu", label = submenu.Label, ariaLabel = submenu.AriaLabel, hidden = submenu.Hidden, items = submenu.Items.Select(SerializeItem).ToArray() },
        _ => throw new InvalidDataException("Unknown authored menu item.")
    };

    private static AuthoredMenuItem ParseItem(JsonElement item, int submenuDepth = 0)
    {
        if (submenuDepth > 1) throw new InvalidDataException("Authored menu submenus may be one level deep.");
        RequireObject(item, "An authored menu item must be an object.");
        string type = ReadString(item, "type");
        return type switch
        {
            "action" => ParseAction(item),
            "separator" => ParseSeparator(item),
        "submenu" => ParseSubmenu(item, submenuDepth),
            _ => throw new InvalidDataException("An authored menu item has an unknown type.")
        };
    }

    private static AuthoredMenuAction ParseAction(JsonElement item)
    {
        RequireExactProperties(item, "type", "label", "command");
        return new(ReadString(item, "label"), ReadString(item, "command"));
    }

    private static AuthoredMenuSeparator ParseSeparator(JsonElement item)
    {
        RequireExactProperties(item, "type");
        return new();
    }

    private static AuthoredMenuSubmenu ParseSubmenu(JsonElement item, int submenuDepth)
    {
        if (submenuDepth != 0) throw new InvalidDataException("Authored menu submenus may be one level deep.");
        RequireExactProperties(item, "type", "label", "ariaLabel", "hidden", "items");
        JsonElement items = item.GetProperty("items");
        if (items.ValueKind != JsonValueKind.Array) throw new InvalidDataException("An authored submenu requires an items array.");
        return new(ReadString(item, "label"), items.EnumerateArray().Select(child => ParseItem(child, submenuDepth + 1)).ToArray(),
            ReadOptionalString(item, "ariaLabel"), ReadBoolean(item, "hidden"));
    }

    private static string? ReadOptionalString(JsonElement value, string property) =>
        value.TryGetProperty(property, out JsonElement field) && field.ValueKind != JsonValueKind.Null
            ? field.ValueKind == JsonValueKind.String ? field.GetString() : throw new InvalidDataException($"Authored menu metadata '{property}' must be a string or null.")
            : null;

    private static bool ReadBoolean(JsonElement value, string property) =>
        value.TryGetProperty(property, out JsonElement field) && field.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? field.GetBoolean() : throw new InvalidDataException($"Authored menu metadata '{property}' must be Boolean.");

    private static string ReadString(JsonElement value, string property) =>
        value.TryGetProperty(property, out JsonElement field) && field.ValueKind == JsonValueKind.String
            ? field.GetString()! : throw new InvalidDataException($"Authored menu metadata requires string '{property}'.");

    private static void RequireObject(JsonElement value, string message)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException(message);
    }

    private static void RequireExactProperties(JsonElement value, params string[] expected)
    {
        RequireObject(value, "An authored menu metadata value must be an object.");
        if (value.EnumerateObject().Count() != expected.Length || expected.Any(property => !value.TryGetProperty(property, out _)))
            throw new InvalidDataException("An authored menu metadata object has missing or unsupported properties.");
    }
}

internal sealed record AuthoredMenuHeader(string Id, string Label, IReadOnlyList<AuthoredMenuItem> Items,
    string? PopupLabel = null, bool PopupHidden = true);
internal abstract record AuthoredMenuItem;
internal sealed record AuthoredMenuAction(string Label, string CommandKey) : AuthoredMenuItem;
internal sealed record AuthoredMenuSeparator : AuthoredMenuItem;
internal sealed record AuthoredMenuSubmenu(string Label, IReadOnlyList<AuthoredMenuItem> Items,
    string? AriaLabel = null, bool Hidden = true) : AuthoredMenuItem;

internal sealed record AuthoredMenuBinding(Gubb.Controls.Button Header, AuthoredMenuModel Model);
