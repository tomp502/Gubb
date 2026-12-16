using System.Text.Json;

namespace Gubb.Settings;

/// <summary>Selects the file path used by a <see cref="SettingsStore"/>.</summary>
public enum SettingsLocationKind
{
    /// <summary>Uses the platform user-configuration directory for the application ID.</summary>
    UserConfiguration,
    /// <summary>Uses a file named for the application ID below <see cref="AppContext.BaseDirectory"/>.</summary>
    ApplicationBaseDirectory,
    /// <summary>Uses the fully qualified path supplied to <see cref="SettingsLocation.Custom(string)"/>.</summary>
    CustomFile
}

/// <summary>Describes where a settings store reads and writes its JSON file.</summary>
/// <remarks>The selected path is resolved by <see cref="SettingsStore"/> construction. Environmental resolution failures are reported by load and save results.</remarks>
public sealed record SettingsLocation
{
    private SettingsLocation(SettingsLocationKind kind, string? path)
    {
        Kind = kind;
        Path = path;
    }

    /// <summary>Gets the kind of location.</summary>
    public SettingsLocationKind Kind { get; }

    /// <summary>Gets the custom file path, or <see langword="null"/> for a predefined location.</summary>
    public string? Path { get; }

    /// <summary>Uses the current user's configuration directory.</summary>
    /// <remarks>On Windows this is below LocalApplicationData. On Linux the store uses an absolute <c>XDG_CONFIG_HOME</c>, or falls back to <c>$HOME/.config</c>.</remarks>
    public static SettingsLocation UserConfiguration { get; } = new(SettingsLocationKind.UserConfiguration, null);

    /// <summary>Uses <see cref="AppContext.BaseDirectory"/> and the file name <c>&lt;applicationId&gt;.settings.json</c>.</summary>
    public static SettingsLocation ApplicationBaseDirectory { get; } = new(SettingsLocationKind.ApplicationBaseDirectory, null);

    /// <summary>Uses a caller-selected settings file.</summary>
    /// <param name="filePath">A fully qualified file path.</param>
    /// <returns>A location that retains <paramref name="filePath"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="filePath"/> is null.</exception>
    /// <remarks>The path is checked for qualification when passed to <see cref="SettingsStore"/>.</remarks>
    public static SettingsLocation Custom(string filePath) => new(SettingsLocationKind.CustomFile, filePath ?? throw new ArgumentNullException(nameof(filePath)));
}

/// <summary>Loads and saves a bounded set of application-owned scalar settings in a JSON file.</summary>
/// <remarks>
/// The store copies the supplied defaults and resolves the selected path during construction. It does not load automatically;
/// callers choose when to call <see cref="Load"/> and <see cref="Save(IReadOnlyDictionary{string, SettingsValue})"/>.
/// </remarks>
public sealed class SettingsStore
{
    /// <summary>Maximum encoded file size, including the JSON envelope.</summary>
    public const int MaximumFileBytes = 64 * 1024;

    /// <summary>Maximum number of defaults or saved overrides.</summary>
    public const int MaximumEntries = 128;

    /// <summary>Maximum number of UTF-16 code units in a setting key.</summary>
    public const int MaximumKeyLength = 128;

    /// <summary>Maximum number of UTF-16 code units in a string setting.</summary>
    public const int MaximumStringLength = 4096;

    private readonly string _applicationId;
    private readonly Dictionary<string, SettingsValue> _defaults;
    private readonly string? _path;
    private readonly string? _locationError;

    /// <summary>Creates a store for one application ID and location.</summary>
    /// <param name="applicationId">A 1–128 character lower-case ASCII ID using letters, digits, dots, hyphens and underscores; it must start and end with a letter or digit, have no empty dot-separated parts, and not start with a reserved Windows filename stem.</param>
    /// <param name="location">The file location to use.</param>
    /// <param name="defaults">Values returned when no saved override exists. The store copies and validates this map.</param>
    /// <exception cref="ArgumentNullException"><paramref name="applicationId"/>, <paramref name="location"/> or <paramref name="defaults"/> is null.</exception>
    /// <exception cref="ArgumentException">The ID, location argument, or a default key/value is invalid.</exception>
    /// <remarks>An environmental path that cannot be resolved is retained as a location error and reported by later calls as <see cref="SettingsOutcome.LocationUnavailable"/>.</remarks>
    public SettingsStore(string applicationId, SettingsLocation location, IReadOnlyDictionary<string, SettingsValue> defaults)
    {
        _applicationId = ValidateApplicationId(applicationId);
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(defaults);
        ValidateLocationArgument(location);
        _defaults = CopyAndValidate(defaults, nameof(defaults));
        try
        {
            _path = ResolvePath(_applicationId, location);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _locationError = exception.Message;
        }
    }

    /// <summary>Reads and validates the settings file, returning defaults when the file is missing.</summary>
    /// <returns>A detached snapshot of saved overrides and effective values. Failures return an outcome and diagnostic without partially applying saved values.</returns>
    /// <remarks>A missing file is not created. Files larger than <see cref="MaximumFileBytes"/> are rejected; the read may consume one additional buffer before detecting that limit. Outcomes distinguish invalid data, unsupported format, identity mismatch, unavailable location and I/O failure.</remarks>
    public SettingsLoadResult Load()
    {
        if (_path is null) return LoadFailure(SettingsOutcome.LocationUnavailable, _locationError);
        ReadOnlyMemory<byte> bytes;
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            bytes = ReadBounded(stream);
        }
        catch (FileNotFoundException) { return EmptyResult(SettingsOutcome.Missing, null); }
        catch (DirectoryNotFoundException) { return EmptyResult(SettingsOutcome.Missing, null); }
        catch (InvalidDataException exception) { return LoadFailure(SettingsOutcome.InvalidData, exception.Message); }
        catch (Exception exception) when (IsIo(exception))
        {
            return LoadFailure(SettingsOutcome.IoFailure, exception.Message);
        }

        try
        {
            var overrides = Parse(bytes);
            foreach (var pair in overrides)
            {
                if (_defaults.TryGetValue(pair.Key, out var value) && value.Kind != pair.Value.Kind)
                    return LoadFailure(SettingsOutcome.InvalidData, $"Saved value '{pair.Key}' has a different type from its default.");
            }
            return SuccessResult(overrides);
        }
        catch (UnsupportedFormatException exception)
        {
            return LoadFailure(SettingsOutcome.UnsupportedVersion, exception.Message);
        }
        catch (IdentityException exception)
        {
            return LoadFailure(SettingsOutcome.IdentityMismatch, exception.Message);
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidDataException or OverflowException)
        {
            return LoadFailure(SettingsOutcome.InvalidData, exception.Message);
        }
    }

    /// <summary>Replaces the saved override map with the supplied values.</summary>
    /// <param name="overrides">The complete set of values to persist. Omit a key to make it follow its default again.</param>
    /// <returns>A result describing success or the reason the file was not replaced.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="overrides"/> is null.</exception>
    /// <exception cref="ArgumentException">The map exceeds a limit, contains an invalid key/value, or gives a known default key a different value kind.</exception>
    /// <remarks>
    /// The store creates parent directories only for this operation. It writes and flushes an exclusive temporary file in the target directory,
    /// then moves it over the target. If the existing file is invalid, incompatible or belongs to another application ID, it is left in place and
    /// the result reports the corresponding outcome. Temporary-file cleanup is best-effort after a failed write or move. Calls are synchronous;
    /// applications should serialise writers to the same target. The store does not coordinate other processes or promise power-loss durability.
    /// </remarks>
    public SettingsSaveResult Save(IReadOnlyDictionary<string, SettingsValue> overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        var copy = CopyAndValidate(overrides, nameof(overrides));
        foreach (var pair in copy)
        {
            if (_defaults.TryGetValue(pair.Key, out var value) && value.Kind != pair.Value.Kind)
                throw new ArgumentException($"Override '{pair.Key}' has a different type from its default.", nameof(overrides));
        }
        if (_path is null) return SaveFailure(SettingsOutcome.LocationUnavailable, _locationError);

        ReadOnlyMemory<byte> bytes;
        try
        {
            bytes = Write(copy);
            if (bytes.Length > MaximumFileBytes) return SaveFailure(SettingsOutcome.InvalidData, "Encoded settings exceed 65536 bytes.");
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            return SaveFailure(SettingsOutcome.InvalidData, exception.Message);
        }

        try
        {
            ExistingSettings? existing = null;
            try { existing = ReadExisting(); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (existing is { } previous)
            {
                var parsed = Parse(previous.Bytes);
                foreach (var pair in parsed)
                    if (_defaults.TryGetValue(pair.Key, out var value) && value.Kind != pair.Value.Kind)
                        return SaveFailure(SettingsOutcome.InvalidData, $"Existing value '{pair.Key}' has a different type from its default.");
            }
            var directory = System.IO.Path.GetDirectoryName(_path) ?? throw new IOException("Settings path has no parent directory.");
            Directory.CreateDirectory(directory);
            var tempPath = System.IO.Path.Combine(directory, $".gubb-{Guid.NewGuid():N}.tmp");
            var ownsTemp = false;
            try
            {
                using (var stream = CreateStagingFile(tempPath, existing?.UnixMode))
                {
                    ownsTemp = true;
                    stream.Write(bytes.Span);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(tempPath, _path, overwrite: true);
            }
            finally
            {
                try { if (ownsTemp && File.Exists(tempPath)) File.Delete(tempPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return new SettingsSaveResult(SettingsOutcome.Loaded, _path, null);
        }
        catch (UnsupportedFormatException exception) { return SaveFailure(SettingsOutcome.UnsupportedVersion, exception.Message); }
        catch (IdentityException exception) { return SaveFailure(SettingsOutcome.IdentityMismatch, exception.Message); }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or FormatException or OverflowException)
        {
            return SaveFailure(SettingsOutcome.InvalidData, exception.Message);
        }
        catch (Exception exception) when (IsIo(exception)) { return SaveFailure(SettingsOutcome.IoFailure, exception.Message); }
    }

    private ExistingSettings ReadExisting()
    {
        using var stream = new FileStream(_path!, FileMode.Open, FileAccess.Read, FileShare.Read);
        UnixFileMode? unixMode = OperatingSystem.IsLinux() ? File.GetUnixFileMode(stream.SafeFileHandle) : null;
        return new ExistingSettings(ReadBounded(stream), unixMode);
    }

    private static FileStream CreateStagingFile(string path, UnixFileMode? previousMode)
    {
        if (!OperatingSystem.IsLinux())
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

        const UnixFileMode ownerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = previousMode is { } mode ? mode & ownerReadWrite : ownerReadWrite
        };
        return new FileStream(path, options);
    }

    private static ReadOnlyMemory<byte> ReadBounded(Stream stream)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            if (memory.Length + read > MaximumFileBytes)
                throw new InvalidDataException("Settings file exceeds 65536 bytes.");
            memory.Write(buffer, 0, read);
        }
        return GetWrittenBytes(memory);
    }

    private static ReadOnlyMemory<byte> GetWrittenBytes(MemoryStream memory) =>
        memory.GetBuffer().AsMemory(0, checked((int)memory.Length));

    private Dictionary<string, SettingsValue> Parse(ReadOnlyMemory<byte> bytes)
    {
        try { return ParseDocument(bytes); }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException("Settings JSON contains an invalid string or property value.", exception);
        }
    }

    private Dictionary<string, SettingsValue> ParseDocument(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 8 });
        var root = document.RootElement;
        RequireObject(root);
        var rootProperties = Properties(root);
        if (rootProperties.Count != 3 || !rootProperties.TryGetValue("formatVersion", out var version) || !rootProperties.TryGetValue("applicationId", out var id) || !rootProperties.TryGetValue("overrides", out var values))
            throw new InvalidDataException("Settings envelope must contain formatVersion, applicationId and overrides only.");
        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number)) throw new InvalidDataException("Invalid formatVersion.");
        if (number != 1) throw new UnsupportedFormatException($"Unsupported settings format version {number}.");
        if (id.ValueKind != JsonValueKind.String) throw new InvalidDataException("applicationId must be a string.");
        if (!StringComparer.Ordinal.Equals(id.GetString(), _applicationId)) throw new IdentityException("Settings applicationId does not match this store.");
        RequireObject(values);
        var properties = Properties(values);
        if (properties.Count > MaximumEntries) throw new InvalidDataException("Settings file contains more than 128 overrides.");
        var result = new Dictionary<string, SettingsValue>(StringComparer.Ordinal);
        foreach (var pair in properties)
        {
            ValidatePersistedKey(pair.Key);
            var fields = Properties(pair.Value);
            if (fields.Count != 2 || !fields.TryGetValue("type", out var type) || !fields.TryGetValue("value", out var value) || type.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"Saved value '{pair.Key}' must have type and value fields.");
            var parsed = type.GetString() switch
            {
                "string" when value.ValueKind == JsonValueKind.String => SettingsValue.From(ValidatePersistedString(value.GetString()!)),
                "boolean" when value.ValueKind is JsonValueKind.True or JsonValueKind.False => SettingsValue.From(value.GetBoolean()),
                "int64" when value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var integer) => SettingsValue.From(integer),
                "double" when value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var floating) && double.IsFinite(floating) => SettingsValue.From(floating),
                _ => throw new InvalidDataException($"Saved value '{pair.Key}' has an invalid type or value.")
            };
            result.Add(pair.Key, parsed);
        }
        return result;
    }

    private ReadOnlyMemory<byte> Write(Dictionary<string, SettingsValue> values)
    {
        using var memory = new MemoryStream();
        using (var writer = new Utf8JsonWriter(memory))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", 1);
            writer.WriteString("applicationId", _applicationId);
            writer.WriteStartObject("overrides");
            foreach (var pair in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WriteStartObject(pair.Key);
                writer.WriteString("type", pair.Value.Kind switch
                {
                    SettingsValueKind.String => "string",
                    SettingsValueKind.Boolean => "boolean",
                    SettingsValueKind.Int64 => "int64",
                    SettingsValueKind.Double => "double",
                    _ => throw new InvalidDataException("Unsupported settings value kind.")
                });
                switch (pair.Value.Kind)
                {
                    case SettingsValueKind.String: writer.WriteString("value", pair.Value.AsString()); break;
                    case SettingsValueKind.Boolean: writer.WriteBoolean("value", pair.Value.AsBoolean()); break;
                    case SettingsValueKind.Int64: writer.WriteNumber("value", pair.Value.AsInt64()); break;
                    case SettingsValueKind.Double: writer.WriteNumber("value", pair.Value.AsDouble()); break;
                }
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return GetWrittenBytes(memory);
    }

    private SettingsLoadResult SuccessResult(Dictionary<string, SettingsValue> overrides)
    {
        var effective = new Dictionary<string, SettingsValue>(_defaults, StringComparer.Ordinal);
        foreach (var pair in overrides) if (_defaults.ContainsKey(pair.Key)) effective[pair.Key] = pair.Value;
        return new SettingsLoadResult(SettingsOutcome.Loaded, _path, null, overrides, effective);
    }

    private SettingsLoadResult EmptyResult(SettingsOutcome outcome, string? diagnostic) =>
        new(outcome, _path, diagnostic, new Dictionary<string, SettingsValue>(StringComparer.Ordinal), _defaults);
    private SettingsLoadResult LoadFailure(SettingsOutcome outcome, string? diagnostic) => EmptyResult(outcome, diagnostic);
    private SettingsSaveResult SaveFailure(SettingsOutcome outcome, string? diagnostic) => new(outcome, _path, diagnostic);

    private static Dictionary<string, SettingsValue> CopyAndValidate(IReadOnlyDictionary<string, SettingsValue> values, string parameter)
    {
        if (values.Count > MaximumEntries) throw new ArgumentException("At most 128 settings values are allowed.", parameter);
        var result = new Dictionary<string, SettingsValue>(StringComparer.Ordinal);
        foreach (var pair in values)
        {
            ValidateKey(pair.Key, parameter);
            if (!pair.Value.IsValid) throw new ArgumentException("Settings values must be created by a SettingsValue factory.", parameter);
            if (pair.Value.Kind == SettingsValueKind.String) ValidateString(pair.Value.AsString());
            if (pair.Value.Kind == SettingsValueKind.Double && !double.IsFinite(pair.Value.AsDouble())) throw new ArgumentException("Settings doubles must be finite.", parameter);
            result.Add(pair.Key, pair.Value);
        }
        return result;
    }

    private static void ValidateKey(string key, string parameter)
    {
        if (string.IsNullOrEmpty(key) || key.Length > MaximumKeyLength || key.Any(char.IsControl))
            throw new ArgumentException("Setting keys must contain 1 to 128 non-control characters.", parameter);
        if (!IsWellFormedUtf16(key))
            throw new ArgumentException("Setting keys must contain well-formed UTF-16.", parameter);
    }

    private static string ValidateString(string value)
    {
        if (value.Length > MaximumStringLength) throw new ArgumentException("Setting strings are limited to 4096 characters.");
        if (!IsWellFormedUtf16(value)) throw new ArgumentException("Setting strings must contain well-formed UTF-16.");
        return value;
    }

    private static void ValidatePersistedKey(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > MaximumKeyLength || key.Any(char.IsControl))
            throw new InvalidDataException("Saved setting keys must contain 1 to 128 non-control characters.");
        if (!IsWellFormedUtf16(key))
            throw new InvalidDataException("Saved setting keys must contain well-formed UTF-16.");
    }

    private static string ValidatePersistedString(string value)
    {
        if (value.Length > MaximumStringLength)
            throw new InvalidDataException("Saved setting strings are limited to 4096 characters.");
        if (!IsWellFormedUtf16(value))
            throw new InvalidDataException("Saved setting strings must contain well-formed UTF-16.");
        return value;
    }

    private static bool IsWellFormedUtf16(string value)
    {
        for (int index = 0; index < value.Length; index++)
        {
            if (char.IsHighSurrogate(value[index]))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[++index])) return false;
            }
            else if (char.IsLowSurrogate(value[index])) return false;
        }
        return true;
    }

    private static string ValidateApplicationId(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (id.Length is < 1 or > 128 || !IsAlphaNumeric(id[0]) || !IsAlphaNumeric(id[^1])) throw new ArgumentException("Application ID must be 1 to 128 characters and start/end with a lowercase ASCII letter or digit.", nameof(id));
        if (id.Split('.').Any(segment => segment.Length == 0)) throw new ArgumentException("Application ID dot-separated segments cannot be empty.", nameof(id));
        if (id.Any(character => !(IsAlphaNumeric(character) || character is '.' or '-' or '_'))) throw new ArgumentException("Application ID may contain lowercase ASCII letters, digits, dots, hyphens and underscores.", nameof(id));
        var stem = id.Split('.')[0];
        if (stem is "con" or "prn" or "aux" or "nul" || stem.Length == 4 && (stem.StartsWith("com", StringComparison.Ordinal) || stem.StartsWith("lpt", StringComparison.Ordinal)) && stem[3] is >= '1' and <= '9')
            throw new ArgumentException("Application ID uses a reserved Windows filename stem.", nameof(id));
        return id;
    }

    private static bool IsAlphaNumeric(char value) => value is >= 'a' and <= 'z' or >= '0' and <= '9';

    private static void ValidateLocationArgument(SettingsLocation location)
    {
        switch (location.Kind)
        {
            case SettingsLocationKind.UserConfiguration:
            case SettingsLocationKind.ApplicationBaseDirectory:
                return;
            case SettingsLocationKind.CustomFile:
                if (string.IsNullOrWhiteSpace(location.Path) || !System.IO.Path.IsPathFullyQualified(location.Path))
                    throw new ArgumentException("Custom settings path must be fully qualified.", nameof(location));
                _ = System.IO.Path.GetFullPath(location.Path);
                return;
            default:
                throw new ArgumentException("Unknown settings location.", nameof(location));
        }
    }

    private static string ResolvePath(string id, SettingsLocation location)
    {
        string path;
        switch (location.Kind)
        {
            case SettingsLocationKind.UserConfiguration:
                if (OperatingSystem.IsWindows())
                {
                    var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (string.IsNullOrWhiteSpace(root)) throw new IOException("LocalApplicationData is unavailable.");
                    path = System.IO.Path.Combine(root, id, "settings.json");
                }
                else if (OperatingSystem.IsLinux())
                {
                    var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                    var home = Environment.GetEnvironmentVariable("HOME");
                    var root = !string.IsNullOrWhiteSpace(xdg) && System.IO.Path.IsPathFullyQualified(xdg)
                        ? xdg
                        : !string.IsNullOrWhiteSpace(home) && System.IO.Path.IsPathFullyQualified(home)
                            ? System.IO.Path.Combine(home, ".config")
                            : throw new IOException("Neither XDG_CONFIG_HOME nor HOME provides an absolute configuration root.");
                    path = System.IO.Path.Combine(root, id, "settings.json");
                }
                else throw new IOException("User configuration settings are supported only on Windows and Linux.");
                break;
            case SettingsLocationKind.ApplicationBaseDirectory:
                path = System.IO.Path.Combine(AppContext.BaseDirectory, id + ".settings.json");
                break;
            case SettingsLocationKind.CustomFile:
                if (string.IsNullOrWhiteSpace(location.Path) || !System.IO.Path.IsPathFullyQualified(location.Path)) throw new ArgumentException("Custom settings path must be fully qualified.");
                path = location.Path;
                break;
            default: throw new ArgumentException("Unknown settings location.", nameof(location));
        }
        return System.IO.Path.GetFullPath(path);
    }

    private static Dictionary<string, JsonElement> Properties(JsonElement element)
    {
        RequireObject(element);
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!result.TryAdd(property.Name, property.Value)) throw new InvalidDataException($"Duplicate JSON property '{property.Name}'.");
        return result;
    }

    private static void RequireObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected a JSON object.");
    }

    private static bool IsIo(Exception exception) => exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    private readonly record struct ExistingSettings(ReadOnlyMemory<byte> Bytes, UnixFileMode? UnixMode);

    private sealed class UnsupportedFormatException(string message) : Exception(message);
    private sealed class IdentityException(string message) : Exception(message);
}
