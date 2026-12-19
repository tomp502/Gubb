using System.Collections.ObjectModel;

namespace Gubb.Hosting;

internal static class FilePickerDirectory
{
    private const int MaximumEntries = 512;

    internal static FilePickerDirectorySnapshot Read(string fullPath, CancellationToken cancellationToken) =>
        Read(fullPath, Array.Empty<string>(), string.Empty, cancellationToken, directoriesOnly: false);

    internal static FilePickerDirectorySnapshot Read(string fullPath, IReadOnlyList<string> extensions,
        string nameQuery, CancellationToken cancellationToken, bool directoriesOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        if (!Path.IsPathFullyQualified(fullPath))
            throw new ArgumentException("The directory path must be fully qualified.", nameof(fullPath));

        cancellationToken.ThrowIfCancellationRequested();

        string absolutePath = Path.GetFullPath(fullPath);
        var entries = new List<FilePickerDirectoryEntry>(MaximumEntries);
        bool hasEntries = false;
        bool isTruncated = false;
        var options = new EnumerationOptions
        {
            AttributesToSkip = 0,
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        foreach (string entryPath in Directory.EnumerateFileSystemEntries(absolutePath, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasEntries = true;
            string name = Path.GetFileName(entryPath);
            if (nameQuery.Length != 0 && name.IndexOf(nameQuery, StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(entryPath);
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                // Recheck the root so a vanished row is skipped without hiding a lost root.
                FileAttributes rootAttributes = File.GetAttributes(absolutePath);
                if ((rootAttributes & FileAttributes.Directory) == 0)
                    throw new DirectoryNotFoundException($"The directory '{absolutePath}' is no longer available.", exception);

                continue;
            }

            bool isDirectory = (attributes & FileAttributes.Directory) != 0;
            if (directoriesOnly && !isDirectory)
                continue;
            if (!isDirectory && extensions.Count != 0 && !extensions.Any(extension =>
                    name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (entries.Count == MaximumEntries)
            {
                isTruncated = true;
                break;
            }
            entries.Add(new FilePickerDirectoryEntry(name, entryPath, isDirectory));
        }

        cancellationToken.ThrowIfCancellationRequested();
        entries.Sort(static (left, right) =>
        {
            int directoryOrder = right.IsDirectory.CompareTo(left.IsDirectory);
            if (directoryOrder != 0)
                return directoryOrder;

            int nameOrder = CompareNaturalNames(left.Name, right.Name);
            return nameOrder != 0
                ? nameOrder
                : StringComparer.Ordinal.Compare(left.Name, right.Name);
        });

        return new FilePickerDirectorySnapshot(
            absolutePath,
            new ReadOnlyCollection<FilePickerDirectoryEntry>(entries),
            isTruncated,
            hasEntries);
    }

    internal static FilePickerDirectorySnapshot ReadWindowsDrives(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string[] roots = Directory.GetLogicalDrives();
        cancellationToken.ThrowIfCancellationRequested();
        var entries = roots.Select(root => new FilePickerDirectoryEntry(root, root, true))
            .OrderBy(entry => entry.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new FilePickerDirectorySnapshot(string.Empty, Array.AsReadOnly(entries), false, roots.Length != 0);
    }

    private static int CompareNaturalNames(string left, string right)
    {
        int leftIndex = 0;
        int rightIndex = 0;

        while (leftIndex < left.Length && rightIndex < right.Length)
        {
            char leftCharacter = left[leftIndex];
            char rightCharacter = right[rightIndex];
            bool leftIsDigit = IsAsciiDigit(leftCharacter);
            bool rightIsDigit = IsAsciiDigit(rightCharacter);

            if (leftIsDigit && rightIsDigit)
            {
                int leftRunEnd = FindDigitRunEnd(left, leftIndex);
                int rightRunEnd = FindDigitRunEnd(right, rightIndex);
                int leftSignificantStart = FindSignificantDigitStart(left, leftIndex, leftRunEnd);
                int rightSignificantStart = FindSignificantDigitStart(right, rightIndex, rightRunEnd);
                int leftSignificantLength = leftRunEnd - leftSignificantStart;
                int rightSignificantLength = rightRunEnd - rightSignificantStart;

                int significantLengthOrder = leftSignificantLength.CompareTo(rightSignificantLength);
                if (significantLengthOrder != 0)
                    return significantLengthOrder;

                for (int offset = 0; offset < leftSignificantLength; offset++)
                {
                    int digitOrder = left[leftSignificantStart + offset].CompareTo(right[rightSignificantStart + offset]);
                    if (digitOrder != 0)
                        return digitOrder;
                }

                leftIndex = leftRunEnd;
                rightIndex = rightRunEnd;
                continue;
            }

            if (leftIsDigit || rightIsDigit)
            {
                // An ASCII digit cannot compare equal to a non-digit under ordinal-ignore-case.
                int characterOrder = string.Compare(
                    left,
                    leftIndex,
                    right,
                    rightIndex,
                    1,
                    StringComparison.OrdinalIgnoreCase);
                if (characterOrder != 0)
                    return characterOrder;

                leftIndex++;
                rightIndex++;
                continue;
            }

            int leftTextEnd = FindNextDigitOrEnd(left, leftIndex);
            int rightTextEnd = FindNextDigitOrEnd(right, rightIndex);
            int textLength = Math.Min(leftTextEnd - leftIndex, rightTextEnd - rightIndex);
            int textOrder = string.Compare(
                left,
                leftIndex,
                right,
                rightIndex,
                textLength,
                StringComparison.OrdinalIgnoreCase);
            if (textOrder != 0)
                return textOrder;

            leftIndex += textLength;
            rightIndex += textLength;
        }

        return (left.Length - leftIndex).CompareTo(right.Length - rightIndex);
    }

    private static int FindNextDigitOrEnd(string value, int start)
    {
        while (start < value.Length && !IsAsciiDigit(value[start]))
            start++;
        return start;
    }

    private static int FindDigitRunEnd(string value, int start)
    {
        int end = start + 1;
        while (end < value.Length && IsAsciiDigit(value[end]))
            end++;
        return end;
    }

    private static int FindSignificantDigitStart(string value, int start, int end)
    {
        while (start < end && value[start] == '0')
            start++;
        return start;
    }

    private static bool IsAsciiDigit(char value) => value is >= '0' and <= '9';
}

internal sealed record FilePickerDirectoryEntry(string Name, string FullPath, bool IsDirectory);

internal sealed record FilePickerDirectorySnapshot(
    string FullPath,
    IReadOnlyList<FilePickerDirectoryEntry> Entries,
    bool IsTruncated,
    bool HasEntries);
