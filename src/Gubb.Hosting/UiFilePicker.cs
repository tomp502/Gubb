namespace Gubb.Hosting;

using Gubb.Styling;

/// <summary>Selects whether a file picker opens a file, selects a folder, or saves to a file name.</summary>
public enum UiFilePickerMode
{
    /// <summary>Select an existing file.</summary>
    Open,
    /// <summary>Select a destination file name.</summary>
    SaveAs,
    /// <summary>Select an existing folder.</summary>
    OpenFolder
}

/// <summary>Selects the presentation used by a file picker.</summary>
public enum UiFilePickerProvider
{
    /// <summary>Use a Gubb-drawn picker.</summary>
    Gubb,
    /// <summary>Use the platform's native picker when available.</summary>
    Native
}

/// <summary>Describes how a file picker attempt ended.</summary>
public enum UiFilePickerStatus
{
    /// <summary>The user cancelled the picker.</summary>
    Cancelled,
    /// <summary>The user selected a file or destination.</summary>
    Selected,
    /// <summary>The window is already handling an incompatible operation.</summary>
    Busy,
    /// <summary>The requested picker is not available.</summary>
    Unsupported,
    /// <summary>The picker could not complete.</summary>
    Failed
}

/// <summary>A labelled group of literal file suffixes accepted by a file picker. Suffix matches ignore case; filters do not append extensions.</summary>
public sealed class UiFilePickerFilter
{
    private readonly string[] _extensions;
    private readonly IReadOnlyList<string> _extensionView;

    /// <summary>
    /// Creates a filter. Each suffix must start with a dot and contain no path
    /// separators, control characters or line separators. The remaining text
    /// is matched literally, including dots, spaces, punctuation and wildcard
    /// characters. An empty list represents All files.
    /// </summary>
    /// <param name="label">The non-empty, single-line label shown for the filter.</param>
    /// <param name="extensions">Literal dotted suffixes accepted by the filter.</param>
    public UiFilePickerFilter(string label, IReadOnlyList<string> extensions)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(extensions);
        if (string.IsNullOrWhiteSpace(label) || !IsValidLabel(label))
            throw new ArgumentException("A filter label must be non-empty and single-line.", nameof(label));

        _extensions = extensions.ToArray();
        if (_extensions.Any(extension => extension is null || !IsValidExtension(extension)))
            throw new ArgumentException("Extensions must start with a dot and contain no path separators, control characters or line separators; use an empty list for All files.", nameof(extensions));

        Label = label;
        _extensionView = Array.AsReadOnly(_extensions);
    }

    /// <summary>Gets the filter label.</summary>
    public string Label { get; }

    /// <summary>Gets a read-only snapshot of the accepted literal suffixes. Matching ignores case and does not append a suffix to selected names.</summary>
    public IReadOnlyList<string> Extensions => _extensionView;

    private static bool IsValidLabel(string label)
    {
        for (int i = 0; i < label.Length; i++)
        {
            char character = label[i];
            if (char.IsControl(character) || character is '\u2028' or '\u2029') return false;
            if (char.IsHighSurrogate(character))
            {
                if (i + 1 >= label.Length || !char.IsLowSurrogate(label[++i])) return false;
            }
            else if (char.IsLowSurrogate(character)) return false;
        }
        return true;
    }

    internal static bool IsValidExtension(string? extension)
    {
        if (string.IsNullOrEmpty(extension)) return false;
        if (extension[0] != '.') return false;
        for (int i = 1; i < extension.Length; i++)
        {
            char character = extension[i];
            if (character is '/' or '\\' or '\u2028' or '\u2029' || char.IsControl(character)) return false;
        }
        return true;
    }
}

/// <summary>Immutable options for opening a Gubb or native file or folder picker.</summary>
public sealed class UiFilePickerOptions
{
    private readonly UiFilePickerFilter[] _filters;
    private readonly IReadOnlyList<UiFilePickerFilter> _filterView;
    private readonly StyleSheet[] _authorStyleSheets;
    private readonly IReadOnlyList<StyleSheet> _authorStyleSheetView;

    /// <summary>Creates file picker options.</summary>
    /// <param name="mode">Whether to open a file, select a folder, or choose a save destination.</param>
    /// <param name="provider">The picker presentation; defaults to Gubb.</param>
    /// <param name="startingDirectory">An optional initial directory. When supplied, it must be non-empty and fully qualified according to the current platform's path rules. The directory does not need to exist when these options are created.</param>
    /// <param name="suggestedFileName">An optional initial file name.</param>
    /// <param name="filters">Optional labelled extension filters.</param>
    /// <param name="authorStyleSheets">Optional author sheets applied to the generated Gubb picker window.</param>
    public UiFilePickerOptions(UiFilePickerMode mode, UiFilePickerProvider provider = UiFilePickerProvider.Gubb,
        string? startingDirectory = null, string? suggestedFileName = null,
        IReadOnlyList<UiFilePickerFilter>? filters = null,
        IReadOnlyList<StyleSheet>? authorStyleSheets = null)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (!Enum.IsDefined(provider)) throw new ArgumentOutOfRangeException(nameof(provider));
        if (startingDirectory is not null && string.IsNullOrWhiteSpace(startingDirectory))
            throw new ArgumentException("A starting directory must be non-empty when supplied.", nameof(startingDirectory));
        if (startingDirectory is not null && !Path.IsPathFullyQualified(startingDirectory))
            throw new ArgumentException("A starting directory must be a fully qualified path for the current platform.", nameof(startingDirectory));
        if (suggestedFileName is not null && string.IsNullOrWhiteSpace(suggestedFileName))
            throw new ArgumentException("A suggested file name must be non-empty when supplied.", nameof(suggestedFileName));

        _filters = filters?.ToArray() ?? [];
        if (_filters.Any(filter => filter is null))
            throw new ArgumentException("Filters cannot contain null entries.", nameof(filters));
        _authorStyleSheets = authorStyleSheets?.ToArray() ?? [];
        if (_authorStyleSheets.Any(sheet => sheet is null))
            throw new ArgumentException("Author style sheets cannot contain null entries.", nameof(authorStyleSheets));
        _filterView = Array.AsReadOnly(_filters);
        _authorStyleSheetView = Array.AsReadOnly(_authorStyleSheets);
        Mode = mode;
        Provider = provider;
        StartingDirectory = startingDirectory;
        SuggestedFileName = suggestedFileName;
    }

    /// <summary>Gets the open or save mode.</summary>
    public UiFilePickerMode Mode { get; }

    /// <summary>Gets the requested presentation.</summary>
    public UiFilePickerProvider Provider { get; }

    /// <summary>Gets the optional initial directory.</summary>
    public string? StartingDirectory { get; }

    /// <summary>Gets the optional initial file name. Saving preserves its extension as entered; filters do not append one.</summary>
    public string? SuggestedFileName { get; }

    /// <summary>Gets a read-only snapshot of the filters.</summary>
    public IReadOnlyList<UiFilePickerFilter> Filters => _filterView;

    /// <summary>Gets the immutable author style sheet snapshot for the generated Gubb picker window.</summary>
    /// <remarks>These sheets style the Gubb-drawn picker; they do not style a native operating-system picker.</remarks>
    public IReadOnlyList<StyleSheet> AuthorStyleSheets => _authorStyleSheetView;
}

/// <summary>The outcome of a file picker attempt.</summary>
public sealed class UiFilePickerResult
{
    private UiFilePickerResult(UiFilePickerStatus status, string? path, bool overwriteConfirmed, string? detail)
    {
        if (!Enum.IsDefined(status)) throw new ArgumentOutOfRangeException(nameof(status));
        if (status == UiFilePickerStatus.Selected)
        {
            if (path is null || !System.IO.Path.IsPathFullyQualified(path))
                throw new ArgumentException("A selected result needs one absolute path.", nameof(path));
        }
        else if (path is not null || overwriteConfirmed)
        {
            throw new ArgumentException("Only a selected result can contain a path or overwrite confirmation.");
        }
        Status = status;
        Path = path;
        OverwriteConfirmed = overwriteConfirmed;
        Detail = detail;
    }

    /// <summary>Gets the outcome status.</summary>
    public UiFilePickerStatus Status { get; }

    /// <summary>Gets the one selected absolute path, or <see langword="null"/>.</summary>
    public string? Path { get; }

    /// <summary>Gets whether the user confirmed overwriting an existing save destination.</summary>
    public bool OverwriteConfirmed { get; }

    /// <summary>Gets explanatory failure detail when available.</summary>
    public string? Detail { get; }

    internal static UiFilePickerResult Create(UiFilePickerStatus status, string? detail = null) =>
        new(status, null, false, detail);

    internal static UiFilePickerResult Selected(string path, UiFilePickerMode mode, bool overwriteConfirmed = false)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (overwriteConfirmed && mode != UiFilePickerMode.SaveAs)
            throw new ArgumentException("Overwrite confirmation applies only to Save As selections.", nameof(overwriteConfirmed));
        return new(UiFilePickerStatus.Selected, path, overwriteConfirmed, null);
    }
}

/// <summary>The outcome of selecting several files in one Gubb Open picker.</summary>
public sealed class UiFilePickerMultipleResult
{
    private readonly IReadOnlyList<string> _paths;

    private UiFilePickerMultipleResult(UiFilePickerStatus status, IReadOnlyList<string> paths, string? detail)
    {
        if (!Enum.IsDefined(status)) throw new ArgumentOutOfRangeException(nameof(status));
        ArgumentNullException.ThrowIfNull(paths);
        string[] copy = paths.ToArray();
        if (status == UiFilePickerStatus.Selected)
        {
            if (copy.Length == 0 || copy.Any(path => path is null || !Path.IsPathFullyQualified(path)))
                throw new ArgumentException("A selected result needs one or more absolute paths.", nameof(paths));
        }
        else if (copy.Length != 0)
        {
            throw new ArgumentException("Only a selected result can contain paths.", nameof(paths));
        }
        Status = status;
        _paths = Array.AsReadOnly(copy);
        Detail = detail;
    }

    /// <summary>Gets the outcome status.</summary>
    public UiFilePickerStatus Status { get; }

    /// <summary>Gets the immutable selected absolute paths in displayed order, or an empty list.</summary>
    public IReadOnlyList<string> Paths => _paths;

    /// <summary>Gets explanatory failure detail when available.</summary>
    public string? Detail { get; }

    internal static UiFilePickerMultipleResult Create(UiFilePickerStatus status, string? detail = null) =>
        new(status, Array.Empty<string>(), detail);

    internal static UiFilePickerMultipleResult Selected(IReadOnlyList<string> paths) =>
        new(UiFilePickerStatus.Selected, paths, detail: null);

    internal static UiFilePickerMultipleResult FromSingle(UiFilePickerResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Status == UiFilePickerStatus.Selected && result.Path is { } path
            ? Selected([path])
            : Create(result.Status, result.Detail);
    }
}
