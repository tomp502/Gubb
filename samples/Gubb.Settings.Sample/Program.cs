using Gubb.Settings;

var applicationId = args.Length > 0 ? args[0] : "gubb.settings.sample";
var location = args.Length > 1 ? SettingsLocation.Custom(Path.GetFullPath(args[1])) : SettingsLocation.UserConfiguration;
var defaults = new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
{
    ["greeting"] = SettingsValue.From("Hello"),
    ["hintsEnabled"] = SettingsValue.From(true),
    ["pageSize"] = SettingsValue.From(20L)
};
var store = new SettingsStore(applicationId, location, defaults);
var pendingOverrides = new Dictionary<string, SettingsValue>(StringComparer.Ordinal);
var result = store.Load();
if (result.Outcome is SettingsOutcome.Loaded or SettingsOutcome.Missing)
    foreach (var pair in result.SavedOverrides) pendingOverrides[pair.Key] = pair.Value;

Console.WriteLine($"Settings sample for {applicationId}");
Console.WriteLine($"Store: {result.Path ?? "unavailable"}");
Show(result);
Console.WriteLine("Commands: load, greeting <text>, hints on|off, page <1-500>, remove <key>, save, quit");
while (true)
{
    Console.Write("> ");
    var line = Console.ReadLine();
    if (line is null) break;
    var separator = line.IndexOf(' ');
    var command = separator < 0 ? line.Trim() : line[..separator].Trim();
    var argument = separator < 0 ? "" : line[(separator + 1)..].Trim();
    switch (command.ToLowerInvariant())
    {
        case "quit": return;
        case "load":
            result = store.Load();
            pendingOverrides.Clear();
            if (result.Outcome is SettingsOutcome.Loaded or SettingsOutcome.Missing)
                foreach (var pair in result.SavedOverrides) pendingOverrides[pair.Key] = pair.Value;
            Show(result);
            break;
        case "greeting": pendingOverrides["greeting"] = SettingsValue.From(argument); Show(result); break;
        case "hints" when argument.Equals("on", StringComparison.OrdinalIgnoreCase) || argument.Equals("off", StringComparison.OrdinalIgnoreCase):
            pendingOverrides["hintsEnabled"] = SettingsValue.From(argument.Equals("on", StringComparison.OrdinalIgnoreCase));
            Show(result);
            break;
        case "page" when long.TryParse(argument, out var pageSize) && pageSize is >= 1 and <= 500:
            pendingOverrides["pageSize"] = SettingsValue.From(pageSize);
            Show(result);
            break;
        case "remove": Console.WriteLine(pendingOverrides.Remove(argument) ? $"Removed override '{argument}' from the pending save map." : $"No pending override for '{argument}'."); Show(result); break;
        case "save":
            if (WouldPreserveInvalidLoadedPageSize(result, pendingOverrides))
            {
                Console.WriteLine("Save refused: loaded pageSize is outside 1–500. Set a valid page size or remove that override first.");
                break;
            }
            var saved = store.Save(pendingOverrides);
            Console.WriteLine($"Save: {saved.Outcome}; {saved.Diagnostic ?? "no diagnostic"}");
            if (saved.Succeeded)
            {
                result = store.Load();
                pendingOverrides.Clear();
                foreach (var pair in result.SavedOverrides) pendingOverrides[pair.Key] = pair.Value;
            }
            Show(result);
            break;
        default: Console.WriteLine("Unknown command or invalid value."); break;
    }
}

void Show(SettingsLoadResult current)
{
    Console.WriteLine($"Load: {current.Outcome}; {current.Diagnostic ?? "no diagnostic"}");
    if (WouldPreserveInvalidLoadedPageSize(current, pendingOverrides)) Console.WriteLine("Application validation: loaded pageSize is outside 1–500; Save is blocked until it is replaced or removed.");
    foreach (var key in defaults.Keys.Order(StringComparer.Ordinal))
    {
        var fallback = defaults[key];
        var effective = current.EffectiveValues.TryGetValue(key, out var value) ? value : fallback;
        var saved = current.SavedOverrides.TryGetValue(key, out var overrideValue) ? overrideValue : (SettingsValue?)null;
        var pending = pendingOverrides.TryGetValue(key, out var pendingValue) ? pendingValue : (SettingsValue?)null;
        Console.WriteLine($"  {key}: default={Display(fallback)}, saved={Display(saved)}, effective={Display(effective)}, pending={Display(pending)}");
    }
    Console.WriteLine("  Saved/effective values are the last Load result; pending values are the map the next Save would write.");
}

static bool IsInvalidLoadedPageSize(SettingsLoadResult current) =>
    current.EffectiveValues.TryGetValue("pageSize", out var value) && value.Kind == SettingsValueKind.Int64 && value.AsInt64() is < 1 or > 500;

static bool WouldPreserveInvalidLoadedPageSize(SettingsLoadResult current, IReadOnlyDictionary<string, SettingsValue> pending) =>
    IsInvalidLoadedPageSize(current) && pending.TryGetValue("pageSize", out var pendingValue) &&
    pendingValue.Kind == SettingsValueKind.Int64 && pendingValue.AsInt64() is < 1 or > 500;

static string Display(SettingsValue? value) => value is null ? "<none>" : value.Value.Kind switch
{
    SettingsValueKind.String => $"\"{value.Value.AsString()}\"",
    SettingsValueKind.Boolean => value.Value.AsBoolean() ? "true" : "false",
    SettingsValueKind.Int64 => value.Value.AsInt64().ToString(),
    SettingsValueKind.Double => value.Value.AsDouble().ToString("R"),
    _ => "<unknown>"
};
