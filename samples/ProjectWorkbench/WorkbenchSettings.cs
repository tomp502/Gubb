using Gubb.Settings;

namespace Gubb.ProjectWorkbench;

internal sealed record WorkbenchPreferences(double ExplorerWidth, string SampleFile);

internal sealed class WorkbenchSettings
{
    private const string ExplorerWidthKey = "explorerWidth";
    private const string SampleFileKey = "sampleFile";
    private static readonly WorkbenchPreferences Defaults = new(250d, "notes.txt");
    private static readonly IReadOnlyDictionary<string, SettingsValue> StoreDefaults =
        new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
        {
            [ExplorerWidthKey] = SettingsValue.From(Defaults.ExplorerWidth),
            [SampleFileKey] = SettingsValue.From(Defaults.SampleFile)
        };

    private readonly SettingsStore? _store;
    private readonly bool _canSave;
    private Dictionary<string, SettingsValue> _overrides;
    private WorkbenchPreferences _savedPreferences;

    private WorkbenchSettings(SettingsStore? store, bool canSave, Dictionary<string, SettingsValue> overrides,
        WorkbenchPreferences preferences)
    {
        _store = store;
        _canSave = canSave;
        _overrides = overrides;
        Preferences = preferences;
        _savedPreferences = preferences;
    }

    internal WorkbenchPreferences Preferences { get; }

    internal static WorkbenchSettings Load(bool isolated = false)
    {
        if (isolated)
            return new WorkbenchSettings(null, canSave: false, new Dictionary<string, SettingsValue>(StringComparer.Ordinal), Defaults);

        var store = new SettingsStore("gubb.project-workbench", SettingsLocation.UserConfiguration, StoreDefaults);
        SettingsLoadResult result = store.Load();
        if (result.Outcome is not (SettingsOutcome.Loaded or SettingsOutcome.Missing))
            Console.Error.WriteLine($"Could not load Project Workbench settings ({result.Outcome}): {result.Diagnostic}");

        var preferences = new WorkbenchPreferences(
            ReadExplorerWidth(result.EffectiveValues),
            ReadSampleFile(result.EffectiveValues));
        var overrides = result.Outcome == SettingsOutcome.Loaded
            ? new Dictionary<string, SettingsValue>(result.SavedOverrides, StringComparer.Ordinal)
            : new Dictionary<string, SettingsValue>(StringComparer.Ordinal);
        return new WorkbenchSettings(store, result.Outcome is SettingsOutcome.Loaded or SettingsOutcome.Missing,
            overrides, preferences);
    }

    internal void Save(WorkbenchPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (preferences == _savedPreferences) return;
        if (!IsExplorerWidth(preferences.ExplorerWidth) || !IsSampleFile(preferences.SampleFile))
        {
            Console.Error.WriteLine("Could not save Project Workbench settings: preference value is invalid.");
            return;
        }
        if (!_canSave || _store is null) return;

        var nextOverrides = new Dictionary<string, SettingsValue>(_overrides, StringComparer.Ordinal);
        if (preferences.ExplorerWidth != _savedPreferences.ExplorerWidth)
            nextOverrides[ExplorerWidthKey] = SettingsValue.From(preferences.ExplorerWidth);
        if (!StringComparer.Ordinal.Equals(preferences.SampleFile, _savedPreferences.SampleFile))
            nextOverrides[SampleFileKey] = SettingsValue.From(preferences.SampleFile);

        SettingsSaveResult result;
        try { result = _store.Save(nextOverrides); }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Could not save Project Workbench settings: {error.Message}");
            return;
        }
        if (!result.Succeeded)
        {
            Console.Error.WriteLine($"Could not save Project Workbench settings ({result.Outcome}): {result.Diagnostic}");
            return;
        }

        _overrides = nextOverrides;
        _savedPreferences = preferences;
    }

    private static double ReadExplorerWidth(IReadOnlyDictionary<string, SettingsValue> values) =>
        values.TryGetValue(ExplorerWidthKey, out SettingsValue value) && value.Kind == SettingsValueKind.Double &&
        IsExplorerWidth(value.AsDouble()) ? value.AsDouble() : Defaults.ExplorerWidth;

    private static string ReadSampleFile(IReadOnlyDictionary<string, SettingsValue> values) =>
        values.TryGetValue(SampleFileKey, out SettingsValue value) && value.Kind == SettingsValueKind.String &&
        IsSampleFile(value.AsString()) ? value.AsString() : Defaults.SampleFile;

    private static bool IsExplorerWidth(double value) => double.IsFinite(value) && value is >= 0d and <= 4096d;

    private static bool IsSampleFile(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !Path.IsPathRooted(value) &&
        value.Split('/').All(segment => segment.Length > 0 && segment is not ("." or "..") &&
            segment.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'));
}
