using System.Collections.ObjectModel;
using System.Text;

namespace Gubb.ProjectWorkbench;

internal enum ProjectFolderEntryKind
{
    Directory,
    TextFile
}

internal sealed record ProjectFolderEntry(
    string RelativePath,
    ProjectFolderEntryKind Kind);

internal sealed class ReadOnlyProjectFolderSnapshot
{
    internal string RootPath { get; }
    internal IReadOnlyList<ProjectFolderEntry> Entries { get; }
    internal bool IsPartial { get; }

    internal ReadOnlyProjectFolderSnapshot(string rootPath, IEnumerable<ProjectFolderEntry> entries, bool isPartial)
    {
        RootPath = rootPath;
        Entries = new ReadOnlyCollection<ProjectFolderEntry>(entries.ToArray());
        IsPartial = isPartial;
    }
}

internal static class ReadOnlyProjectFolder
{
    private const int MaximumDepth = 8;
    private const int MaximumVisitedEntries = 2_000;
    private const int MaximumEligibleFiles = 256;
    private const int MaximumReadBytes = 256 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".cs", ".json", ".xml", ".html", ".htm", ".css", ".js", ".yml", ".yaml", ".toml"
    };
    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    internal static ReadOnlyProjectFolderSnapshot Open(string absoluteRootPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(absoluteRootPath);
        if (!Path.IsPathFullyQualified(absoluteRootPath))
            throw new ArgumentException("The project folder path must be absolute.", nameof(absoluteRootPath));

        string rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(absoluteRootPath));
        if (rootPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            (Path.GetPathRoot(rootPath) is { Length: > 0 } driveRoot && new DriveInfo(driveRoot).DriveType == DriveType.Network))
            throw new ArgumentException("The project folder must be on a local filesystem.", nameof(absoluteRootPath));
        EnsureDirectoryWithoutReparsePoints(rootPath);

        var entries = new List<ProjectFolderEntry>();
        int visitedEntries = 0;
        int eligibleFiles = 0;
        bool isPartial = false;
        bool stop = false;
        VisitDirectory(rootPath, depth: 0);
        entries.Sort(static (left, right) =>
        {
            int byPath = StringComparer.Ordinal.Compare(left.RelativePath, right.RelativePath);
            return byPath != 0 ? byPath : left.Kind.CompareTo(right.Kind);
        });
        return new ReadOnlyProjectFolderSnapshot(rootPath, entries, isPartial);

        void VisitDirectory(string directoryPath, int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<string> children;
            try
            {
                EnsureDirectoryWithoutReparsePoints(directoryPath);
                children = Directory.EnumerateFileSystemEntries(directoryPath);
            }
            catch (Exception error) when (IsReadFailure(error))
            {
                if (depth == 0) throw;
                isPartial = true;
                return;
            }

            try
            {
                foreach (string childPath in children)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (visitedEntries >= MaximumVisitedEntries)
                    {
                        isPartial = true;
                        stop = true;
                        return;
                    }
                    visitedEntries++;

                    string relativePath;
                    try
                    {
                        relativePath = GetRelativeKey(rootPath, childPath);
                        FileAttributes attributes = File.GetAttributes(childPath);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            isPartial = true;
                            continue;
                        }

                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if (depth >= MaximumDepth)
                            {
                                isPartial = true;
                                continue;
                            }
                            entries.Add(new ProjectFolderEntry(relativePath, ProjectFolderEntryKind.Directory));
                            VisitDirectory(childPath, depth + 1);
                            if (stop) return;
                            continue;
                        }

                        if (!TextExtensions.Contains(Path.GetExtension(childPath)))
                            continue;
                        if (eligibleFiles >= MaximumEligibleFiles)
                        {
                            isPartial = true;
                            stop = true;
                            return;
                        }
                        eligibleFiles++;
                        entries.Add(new ProjectFolderEntry(relativePath, ProjectFolderEntryKind.TextFile));
                    }
                    catch (Exception error) when (IsReadFailure(error) || error is ArgumentException or DecoderFallbackException)
                    {
                        isPartial = true;
                    }
                }
            }
            catch (Exception error) when (IsReadFailure(error))
            {
                if (depth == 0) throw;
                isPartial = true;
            }
        }
    }

    internal static string ReadTextFile(ReadOnlyProjectFolderSnapshot snapshot, string relativePath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        cancellationToken.ThrowIfCancellationRequested();
        ProjectFolderEntry? entry = snapshot.Entries.FirstOrDefault(candidate =>
            candidate.Kind == ProjectFolderEntryKind.TextFile &&
            string.Equals(candidate.RelativePath, relativePath, StringComparison.Ordinal));
        if (entry is null)
            throw new ArgumentException("The path is not an eligible text file in this snapshot.", nameof(relativePath));

        string nativeRelativePath = relativePath.Replace('/', Path.DirectorySeparatorChar);
        string validatedPath = Path.GetFullPath(Path.Combine(snapshot.RootPath, nativeRelativePath));
        if (!IsContained(snapshot.RootPath, validatedPath))
            throw new IOException("The discovered file path is outside the project folder.");
        EnsurePathWithoutReparsePoints(snapshot.RootPath, validatedPath, expectFile: true);
        if (!TextExtensions.Contains(Path.GetExtension(validatedPath)))
            throw new IOException("The discovered file is no longer an eligible text file.");

        using FileStream stream = new(validatedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumReadBytes)
            throw new IOException($"The file exceeds the {MaximumReadBytes / 1024} KiB read limit.");

        using MemoryStream buffer = new((int)stream.Length);
        byte[] chunk = new byte[8192];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int remaining = MaximumReadBytes - (int)buffer.Length;
            if (remaining == 0)
            {
                if (stream.Position < stream.Length)
                    throw new IOException($"The file exceeds the {MaximumReadBytes / 1024} KiB read limit.");
                break;
            }
            int read = stream.Read(chunk, 0, Math.Min(chunk.Length, remaining));
            if (read == 0)
                break;
            buffer.Write(chunk, 0, read);
        }

        bool hasUtf8Bom = buffer.GetBuffer().AsSpan(0, (int)buffer.Length).StartsWith(Encoding.UTF8.Preamble);
        int offset = hasUtf8Bom ? Encoding.UTF8.Preamble.Length : 0;
        return StrictUtf8.GetString(buffer.GetBuffer(), offset, (int)buffer.Length - offset);
    }

    private static void EnsureDirectoryWithoutReparsePoints(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? volumeRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(volumeRoot))
            throw new IOException("The project folder has no filesystem root.");

        string current = volumeRoot;
        CheckExistingPath(current, expectDirectory: true);
        string remainder = fullPath[volumeRoot.Length..];
        foreach (string component in remainder.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            CheckExistingPath(current, expectDirectory: true);
        }
    }

    private static void EnsurePathWithoutReparsePoints(string rootPath, string filePath, bool expectFile)
    {
        EnsureDirectoryWithoutReparsePoints(rootPath);
        string relative = Path.GetRelativePath(rootPath, filePath);
        if (relative == "." || Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            throw new IOException("The discovered path is outside the project folder.");

        string current = rootPath;
        string[] components = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (int index = 0; index < components.Length; index++)
        {
            current = Path.Combine(current, components[index]);
            bool isLast = index == components.Length - 1;
            CheckExistingPath(current, expectDirectory: !isLast || !expectFile);
        }
    }

    private static void CheckExistingPath(string path, bool expectDirectory)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Reparse-point paths are not supported: {path}");
        if (((attributes & FileAttributes.Directory) != 0) != expectDirectory)
            throw new IOException($"Unexpected filesystem entry type: {path}");
    }

    private static string GetRelativeKey(string rootPath, string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (!IsContained(rootPath, fullPath))
            throw new IOException("A discovered path is outside the project folder.");
        string relative = Path.GetRelativePath(rootPath, fullPath);
        if (relative == "." || Path.IsPathRooted(relative))
            throw new IOException("A discovered path has no safe relative key.");
        return relative.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
    }

    private static bool IsContained(string rootPath, string path)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(rootWithSeparator, PathComparison);
    }

    private static bool IsReadFailure(Exception error) => error is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}
