using System.Collections.ObjectModel;

namespace Gubb.Settings;

public enum SettingsOutcome
{
    Loaded,
    Missing,
    InvalidData,
    UnsupportedVersion,
    IdentityMismatch,
    LocationUnavailable,
    IoFailure
}

public sealed class SettingsLoadResult
{
    internal SettingsLoadResult(SettingsOutcome outcome, string? path, string? diagnostic,
        IDictionary<string, SettingsValue> savedOverrides, IDictionary<string, SettingsValue> effectiveValues)
    {
        Outcome = outcome;
        Path = path;
        Diagnostic = diagnostic;
        SavedOverrides = new ReadOnlyDictionary<string, SettingsValue>(new Dictionary<string, SettingsValue>(savedOverrides, StringComparer.Ordinal));
        EffectiveValues = new ReadOnlyDictionary<string, SettingsValue>(new Dictionary<string, SettingsValue>(effectiveValues, StringComparer.Ordinal));
    }

    public SettingsOutcome Outcome { get; }
    public string? Path { get; }
    public string? Diagnostic { get; }
    public IReadOnlyDictionary<string, SettingsValue> SavedOverrides { get; }
    public IReadOnlyDictionary<string, SettingsValue> EffectiveValues { get; }
}

public sealed class SettingsSaveResult
{
    internal SettingsSaveResult(SettingsOutcome outcome, string? path, string? diagnostic)
    {
        Outcome = outcome;
        Path = path;
        Diagnostic = diagnostic;
    }

    public SettingsOutcome Outcome { get; }
    public string? Path { get; }
    public string? Diagnostic { get; }
    public bool Succeeded => Outcome == SettingsOutcome.Loaded;
}
