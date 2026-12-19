namespace Gubb.Hosting;

internal readonly record struct FilePickerMetadataStamp(
    FileAttributes Attributes,
    long Length,
    DateTime LastWriteTimeUtc,
    DateTime CreationTimeUtc);

internal readonly record struct FilePickerCheckResult(
    UiFilePickerStatus Status,
    string? Path,
    FilePickerMetadataStamp? ExistingFile,
    string? Error)
{
    internal static FilePickerCheckResult Invalid(string error) =>
        new(UiFilePickerStatus.Failed, null, null, error);

    internal static FilePickerCheckResult Selected(string path, FilePickerMetadataStamp? existingFile) =>
        new(UiFilePickerStatus.Selected, path, existingFile, null);
}

/// <summary>Performs synchronous validation of a selected file name or folder and its filesystem entry.</summary>
internal static class FilePickerSelection
{
    internal static FilePickerCheckResult CheckDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return FilePickerCheckResult.Invalid("Choose an existing folder.");
        if (!Path.IsPathFullyQualified(path))
            return FilePickerCheckResult.Invalid("Choose an absolute folder path.");

        try
        {
            string fullPath = Path.GetFullPath(path);
            FileAttributes attributes = File.GetAttributes(fullPath);
            if ((attributes & FileAttributes.Directory) == 0)
                return FilePickerCheckResult.Invalid("Choose a folder rather than a file.");
            return FilePickerCheckResult.Selected(fullPath, null);
        }
        catch (Exception error) when (IsExpectedFileSystemError(error))
        {
            return FilePickerCheckResult.Invalid(Describe(error, "The folder could not be inspected."));
        }
    }

    /// <summary>
    /// Checks a single file name against an existing directory without opening the file or probing write access.
    /// </summary>
    internal static FilePickerCheckResult Check(string directory, string fileName, UiFilePickerMode mode)
    {
        if (mode is not (UiFilePickerMode.Open or UiFilePickerMode.SaveAs))
            return FilePickerCheckResult.Invalid("The file picker mode is not supported for file selection.");
        if (string.IsNullOrWhiteSpace(directory)) return FilePickerCheckResult.Invalid("Choose an existing starting directory.");
        if (!System.IO.Path.IsPathFullyQualified(directory)) return FilePickerCheckResult.Invalid("Choose an absolute starting directory.");
        if (string.IsNullOrEmpty(fileName)) return FilePickerCheckResult.Invalid("Enter a file name.");

        string fullDirectory;
        try
        {
            fullDirectory = System.IO.Path.GetFullPath(directory);
            FileAttributes directoryAttributes = File.GetAttributes(fullDirectory);
            if ((directoryAttributes & FileAttributes.Directory) == 0)
                return FilePickerCheckResult.Invalid("The starting location is not a directory.");
        }
        catch (Exception error) when (IsExpectedFileSystemError(error))
        {
            return FilePickerCheckResult.Invalid(Describe(error, "The starting directory could not be accessed."));
        }

        string? nameError = ValidateLeaf(fileName);
        if (nameError is not null) return FilePickerCheckResult.Invalid(nameError);

        string fullPath;
        try { fullPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(fullDirectory, fileName)); }
        catch (Exception error) when (IsExpectedPathError(error))
        {
            return FilePickerCheckResult.Invalid(Describe(error, "The file name is not a valid path."));
        }

        FileAttributes attributes;
        try { attributes = File.GetAttributes(fullPath); }
        catch (FileNotFoundException)
        {
            return mode == UiFilePickerMode.SaveAs
                ? FilePickerCheckResult.Selected(fullPath, null)
                : FilePickerCheckResult.Invalid("That file does not exist.");
        }
        catch (DirectoryNotFoundException)
        {
            return FilePickerCheckResult.Invalid("The starting directory no longer exists.");
        }
        catch (Exception error) when (IsExpectedFileSystemError(error))
        {
            return FilePickerCheckResult.Invalid(Describe(error, "The file could not be inspected."));
        }

        if ((attributes & FileAttributes.Directory) != 0)
            return FilePickerCheckResult.Invalid(mode == UiFilePickerMode.Open
                ? "Choose a file rather than a directory."
                : "A directory already uses that name.");

        try
        {
            var info = new FileInfo(fullPath);
            var stamp = new FilePickerMetadataStamp(attributes, info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc);
            return FilePickerCheckResult.Selected(fullPath, stamp);
        }
        catch (FileNotFoundException)
        {
            return mode == UiFilePickerMode.SaveAs
                ? FilePickerCheckResult.Selected(fullPath, null)
                : FilePickerCheckResult.Invalid("That file no longer exists.");
        }
        catch (DirectoryNotFoundException)
        {
            return FilePickerCheckResult.Invalid("The starting directory no longer exists.");
        }
        catch (Exception error) when (IsExpectedFileSystemError(error))
        {
            return FilePickerCheckResult.Invalid(Describe(error, "The file metadata could not be read."));
        }
    }

    internal static string? ValidateLeaf(string fileName, bool rejectWindowsSeparator = false)
    {
        if (fileName is "." or "..") return "Enter a file name other than . or ...";
        if (System.IO.Path.IsPathRooted(fileName) ||
            fileName.Contains(System.IO.Path.DirectorySeparatorChar) || fileName.Contains(System.IO.Path.AltDirectorySeparatorChar) ||
            (rejectWindowsSeparator && fileName.Contains('\\')) ||
            System.IO.Path.GetFileName(fileName) != fileName)
            return "Enter a single file name without path separators or invalid characters.";

        if (OperatingSystem.IsWindows())
        {
            if (fileName.EndsWith(' ') || fileName.EndsWith('.'))
                return "Windows file names cannot end with a space or dot.";
            if (fileName.Contains(':')) return "A file name cannot contain an alternate data stream separator (:).";
            if (IsWindowsDeviceName(fileName)) return "That name is reserved by Windows.";
        }
        if (fileName.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 || fileName.Any(char.IsControl))
            return "Enter a single file name without path separators or invalid characters.";
        return null;
    }

    private static bool IsWindowsDeviceName(string fileName)
    {
        string stem = fileName.Split('.', 2)[0].TrimEnd(' ');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase)) return true;
        if (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
            stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
            (stem[3] is >= '1' and <= '9' or '\u00b9' or '\u00b2' or '\u00b3')) return true;
        return false;
    }

    private static bool IsExpectedPathError(Exception error) => error is ArgumentException or NotSupportedException or PathTooLongException;

    private static bool IsExpectedFileSystemError(Exception error) =>
        IsExpectedPathError(error) || error is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    private static string Describe(Exception error, string fallback) => error switch
    {
        UnauthorizedAccessException or System.Security.SecurityException => "Access to that location was denied.",
        PathTooLongException => "The path is too long.",
        IOException => "The file system could not inspect that location.",
        _ => fallback
    };
}
