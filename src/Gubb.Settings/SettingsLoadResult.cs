using System.Collections.ObjectModel;

namespace Gubb.Settings;

/// <summary>Describes why a settings load or save succeeded or failed.</summary>
public enum SettingsOutcome
{
    /// <summary>A load read and validated the file, or a save replaced the target file.</summary>
    Loaded,
    /// <summary>A load found no file and returned defaults without creating a file.</summary>
    Missing,
    /// <summary>The file contents, limits, or value types were invalid.</summary>
    InvalidData,
    /// <summary>The file uses a format version this library does not read or write.</summary>
    UnsupportedVersion,
    /// <summary>The file belongs to a different application ID.</summary>
    IdentityMismatch,
    /// <summary>The selected location could not be resolved from the current environment.</summary>
    LocationUnavailable,
    /// <summary>An I/O, access, path, or security failure prevented the operation.</summary>
    IoFailure
}

/// <summary>Reports the outcome and value snapshots from <see cref="SettingsStore.Load"/>.</summary>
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

    /// <summary>Gets the load outcome. A missing file is distinct from a file that could not be read or parsed.</summary>
    public SettingsOutcome Outcome { get; }

    /// <summary>Gets the resolved file path, or <see langword="null"/> when location resolution failed.</summary>
    public string? Path { get; }

    /// <summary>Gets the operation diagnostic, or <see langword="null"/> when no diagnostic was produced.</summary>
    /// <remarks>The text is for display or logging; use <see cref="Outcome"/> for program logic.</remarks>
    public string? Diagnostic { get; }

    /// <summary>Gets a read-only copy of values explicitly stored in the file.</summary>
    /// <remarks>This is empty unless <see cref="Outcome"/> is <see cref="SettingsOutcome.Loaded"/>. Unknown keys are retained here.</remarks>
    public IReadOnlyDictionary<string, SettingsValue> SavedOverrides { get; }

    /// <summary>Gets a read-only copy of defaults with saved values applied for keys present in the defaults.</summary>
    /// <remarks>On a missing or failed load this contains the defaults. Saved keys unknown to the defaults are not included.</remarks>
    public IReadOnlyDictionary<string, SettingsValue> EffectiveValues { get; }
}

/// <summary>Reports whether <see cref="SettingsStore.Save"/> wrote the requested overrides.</summary>
public sealed class SettingsSaveResult
{
    internal SettingsSaveResult(SettingsOutcome outcome, string? path, string? diagnostic)
    {
        Outcome = outcome;
        Path = path;
        Diagnostic = diagnostic;
    }

    /// <summary>Gets the save outcome, including whether existing file data prevented replacement.</summary>
    public SettingsOutcome Outcome { get; }

    /// <summary>Gets the resolved target path, or <see langword="null"/> when location resolution failed.</summary>
    public string? Path { get; }

    /// <summary>Gets the operation diagnostic, or <see langword="null"/> when no diagnostic was produced.</summary>
    /// <remarks>The text is for display or logging; use <see cref="Outcome"/> for program logic.</remarks>
    public string? Diagnostic { get; }

    /// <summary>Gets whether the save completed with <see cref="SettingsOutcome.Loaded"/>.</summary>
    public bool Succeeded => Outcome == SettingsOutcome.Loaded;
}
