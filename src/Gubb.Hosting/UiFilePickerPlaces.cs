using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Layout;
using Gubb.Styling;
using Gubb.Ui;

namespace Gubb.Hosting;

internal sealed record FilePickerPlace(string Name, string Path);

/// <summary>Private, compact places row for the framework-owned file picker.</summary>
internal sealed class UiFilePickerPlaces
{
    private readonly UiElement _row = new() { Tag = "div" };

    internal event Action<string>? PlaceSelected;

    internal UiFilePickerPlaces()
    {
        _row.AddClass("gubb-file-picker-places");
        _row.InstallFrameworkStyleDefaults(
            [FrameworkStyleDefaults.FilePickerPlacesDisplay, FrameworkStyleDefaults.FilePickerPlacesDirection,
                FrameworkStyleDefaults.FilePickerPlacesFlexShrink, FrameworkStyleDefaults.FilePickerPlacesGap,
                FrameworkStyleDefaults.FilePickerPlacesAlignItems], discoverLayoutProperties: true);
        _row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.None);

        _row.AddChild(new Label { Text = "Places" });
    }

    internal UiElement Element => _row;

    internal void SetPlaces(IReadOnlyList<FilePickerPlace> places)
    {
        ArgumentNullException.ThrowIfNull(places);
        if (_row.Children.Count > 1) throw new InvalidOperationException("Picker places have already been set.");
        foreach (FilePickerPlace place in places)
        {
            var button = new Button(place.Name);
            button.AddClass("gubb-file-picker-place");
            button.InstallFrameworkStyleDefaults([FrameworkStyleDefaults.FilePickerPlaceFlexShrink], discoverLayoutProperties: true);
            button.OwnerClick += (_, _) => PlaceSelected?.Invoke(place.Path);
            _row.AddChild(button);
        }
        if (places.Count > 0) _row.LocalStyle.Set(LayoutProperties.Display, LayoutDisplay.Flex);
    }

    internal static IReadOnlyList<FilePickerPlace> Resolve(CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return OperatingSystem.IsWindows() ? ResolveWindows(cancellationToken) : ResolveXdg(cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return Array.Empty<FilePickerPlace>();
        }
    }

    private static IReadOnlyList<FilePickerPlace> ResolveWindows(CancellationToken cancellationToken)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        cancellationToken.ThrowIfCancellationRequested();
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        cancellationToken.ThrowIfCancellationRequested();
        string downloads = GetKnownFolder(DownloadsFolderId);
        cancellationToken.ThrowIfCancellationRequested();
        return UsableDistinct(cancellationToken,
            ("Home", home),
            ("Desktop", FirstUsableCandidate(desktop, home, "Desktop", cancellationToken)),
            ("Documents", FirstUsableCandidate(documents, home, "Documents", cancellationToken)),
            ("Downloads", FirstUsableCandidate(downloads, home, "Downloads", cancellationToken)));
    }

    private static IReadOnlyList<FilePickerPlace> ResolveXdg(CancellationToken cancellationToken)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsUsableDirectory(home)) return Array.Empty<FilePickerPlace>();

        string configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? string.Empty;
        if (!Path.IsPathFullyQualified(configHome)) configHome = Path.Combine(home, ".config");
        Dictionary<string, string> configured = ReadUserDirectories(Path.Combine(configHome, "user-dirs.dirs"), home, cancellationToken);
        return UsableDistinct(cancellationToken,
            ("Home", home),
            ("Desktop", FirstUsableCandidate(configured.GetValueOrDefault("XDG_DESKTOP_DIR"), home, "Desktop", cancellationToken)),
            ("Documents", FirstUsableCandidate(configured.GetValueOrDefault("XDG_DOCUMENTS_DIR"), home, "Documents", cancellationToken)),
            ("Downloads", FirstUsableCandidate(configured.GetValueOrDefault("XDG_DOWNLOAD_DIR"), home, "Downloads", cancellationToken)));
    }

    private static Dictionary<string, string> ReadUserDirectories(string file, string home, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] names = ["XDG_DESKTOP_DIR", "XDG_DOCUMENTS_DIR", "XDG_DOWNLOAD_DIR"];
        try
        {
            foreach (string line in File.ReadLines(file))
            {
                cancellationToken.ThrowIfCancellationRequested();
                int separator = line.IndexOf('=');
                if (separator <= 0) continue;
                string name = line[..separator].Trim();
                if (!names.Contains(name, StringComparer.Ordinal)) continue;
                try
                {
                    string? path = ParseUserDirectoryValue(line[(separator + 1)..].Trim(), home);
                    if (path is not null) result[name] = path;
                }
                catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }
        return result;
    }

    private static string? ParseUserDirectoryValue(string value, string home)
    {
        bool quoted = value.Length >= 2 && value[0] == '"' && value[^1] == '"';
        if (quoted) value = value[1..^1];
        if (Path.IsPathFullyQualified(value))
        {
            if (quoted)
            {
                if (!TryDecodePathData(value, out string decodedAbsolute)) return null;
                value = decodedAbsolute;
            }
            else if (value.Contains('$') || value.Contains('`')) return null;
            return Path.GetFullPath(value);
        }

        string suffix;
        if (value == "$HOME" || value == "${HOME}") suffix = string.Empty;
        else if (value.StartsWith("$HOME/", StringComparison.Ordinal)) suffix = value[6..];
        else if (value.StartsWith("${HOME}/", StringComparison.Ordinal)) suffix = value[8..];
        else return null;

        if (!TryDecodePathData(suffix, out string decodedSuffix)) return null;
        string path = Path.GetFullPath(Path.Combine(home, decodedSuffix));
        string homeFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
        string homeBoundary = Path.EndsInDirectorySeparator(homeFull) ? homeFull : homeFull + Path.DirectorySeparatorChar;
        return path.StartsWith(homeBoundary, StringComparison.Ordinal) ||
            string.Equals(path, homeFull, StringComparison.Ordinal) ? path : null;
    }

    private static bool TryDecodePathData(string value, out string decoded)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char character = value[i];
            if (character == '$' || character == '`') { decoded = string.Empty; return false; }
            if (character != '\\') { builder.Append(character); continue; }
            if (++i >= value.Length || value[i] is not ('\\' or '"' or '$' or '`'))
            {
                decoded = string.Empty;
                return false;
            }
            builder.Append(value[i]);
        }
        decoded = builder.ToString();
        return true;
    }

    private static string? FirstUsableCandidate(string? preferred, string home, string fallbackName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsUsableDirectory(preferred)) return preferred;
        cancellationToken.ThrowIfCancellationRequested();
        string fallback = Path.Combine(home, fallbackName);
        return IsUsableDirectory(fallback) ? fallback : null;
    }

    private static IReadOnlyList<FilePickerPlace> UsableDistinct(CancellationToken cancellationToken,
        params (string Name, string? Path)[] candidates)
    {
        var places = new List<FilePickerPlace>(candidates.Length);
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach ((string name, string? path) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsUsableDirectory(path)) continue;
            string fullPath;
            try { fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path!)); }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { continue; }
            if (seen.Add(fullPath)) places.Add(new FilePickerPlace(name, fullPath));
        }
        return places.AsReadOnly();
    }

    private static bool IsUsableDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        try { return Directory.Exists(path); }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static string GetKnownFolder(Guid folderId)
    {
        nint pathPointer = 0;
        try
        {
            int result = SHGetKnownFolderPath(ref folderId, 0, 0, out pathPointer);
            return result == 0 && pathPointer != 0 ? Marshal.PtrToStringUni(pathPointer) ?? string.Empty : string.Empty;
        }
        finally
        {
            if (pathPointer != 0) Marshal.FreeCoTaskMem(pathPointer);
        }
    }

    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, nint hToken, out nint ppszPath);
}
