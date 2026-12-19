using System.Text;

namespace Gubb.ProjectWorkbench;

internal sealed class SampleProject
{
    private const int MaximumFileBytes = 256 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly IReadOnlyList<string> FileKeys = Array.AsReadOnly(new[] { "notes.txt", "docs/overview.txt" });
    private static readonly (string RelativePath, string Text)[] Seeds =
    [
        ("notes.txt", "Welcome to your sample project.\n\nEdit this file to get started.\n"),
        ("docs/overview.txt", "# Sample project\n\nThis project is stored locally on this device.\n")
    ];

    internal string RootPath { get; }
    internal IReadOnlyList<string> RelativeFiles => FileKeys;

    private SampleProject(string rootPath) => RootPath = rootPath;

    internal static SampleProject OpenOrCreate() => OpenOrCreateCore(null);

    internal static SampleProject OpenOrCreate(string fixtureRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixtureRoot);
        if (!Path.IsPathFullyQualified(fixtureRoot))
            throw new ArgumentException("The test fixture directory must be an absolute path.", nameof(fixtureRoot));
        string rootPath = Path.GetFullPath(fixtureRoot);
        if (!Directory.Exists(rootPath))
            throw new DirectoryNotFoundException($"The test fixture directory does not exist: {rootPath}");
        EnsureNoReparsePoint(rootPath);
        return OpenOrCreateCore(Path.Combine(rootPath, "SampleProject"));
    }

    private static SampleProject OpenOrCreateCore(string? fixtureRoot)
    {
        string rootPath;
        string parentPath;
        if (fixtureRoot is null)
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
                throw new InvalidOperationException("The local application data directory is unavailable.");

            parentPath = Path.Combine(localAppData, "Gubb", "ProjectWorkbench");
            rootPath = Path.Combine(parentPath, "SampleProject");
            EnsureDirectoryPath(localAppData);
            EnsureDirectoryPath(Path.Combine(localAppData, "Gubb"));
            EnsureDirectoryPath(parentPath);
        }
        else
        {
            rootPath = fixtureRoot;
            parentPath = Path.GetDirectoryName(rootPath)
                ?? throw new IOException("The test fixture directory has no parent directory.");
        }

        EnsureNoReparsePoint(rootPath);
        if (Directory.Exists(rootPath))
            return new SampleProject(rootPath);
        if (File.Exists(rootPath))
            throw new IOException($"The sample project path is a file: {rootPath}");

        string stagePath = Path.Combine(parentPath, $".SampleProject.{Guid.NewGuid():N}.tmp");
        bool ownsStage = false;
        try
        {
            Directory.CreateDirectory(stagePath);
            ownsStage = true;
            EnsureNoReparsePoint(stagePath);

            foreach ((string relativePath, string text) in Seeds)
            {
                string targetPath = GetPath(stagePath, relativePath);
                string? directoryPath = Path.GetDirectoryName(targetPath);
                if (directoryPath is not null)
                    EnsureDirectoryPath(directoryPath);

                byte[] contents = StrictUtf8.GetBytes(text);
                if (contents.Length > MaximumFileBytes)
                    throw new InvalidOperationException("A sample file exceeds the supported size.");
                using FileStream stream = new(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                Directory.Move(stagePath, rootPath);
                ownsStage = false;
            }
            catch (IOException) when (Directory.Exists(rootPath))
            {
                EnsureNoReparsePoint(rootPath);
            }
        }
        finally
        {
            if (ownsStage)
                CleanOwnedStage(stagePath);
        }

        return new SampleProject(rootPath);
    }

    internal SampleDocument Read(string relativePath)
    {
        string path = GetPath(RootPath, relativePath);
        EnsureNoReparsePoint(RootPath);
        EnsureNoReparsePoint(Path.GetDirectoryName(path)!);
        EnsureNoReparsePoint(path);

        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] bytes = ReadBounded(stream);
        bool hasUtf8Bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        int contentOffset = hasUtf8Bom ? Encoding.UTF8.Preamble.Length : 0;
        string text = StrictUtf8.GetString(bytes, contentOffset, bytes.Length - contentOffset);
        return new SampleDocument(relativePath, text, hasUtf8Bom);
    }

    internal void Save(SampleDocument document, string text)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(text);

        string targetPath = GetPath(RootPath, document.RelativePath);
        EnsureNoReparsePoint(RootPath);
        EnsureNoReparsePoint(Path.GetDirectoryName(targetPath)!);
        EnsureNoReparsePoint(targetPath);
        if (!File.Exists(targetPath))
            throw new FileNotFoundException("The sample project file no longer exists.", targetPath);

        byte[] encodedText = StrictUtf8.GetBytes(text);
        int bomLength = document.HasUtf8Bom ? Encoding.UTF8.Preamble.Length : 0;
        if (encodedText.Length > MaximumFileBytes - bomLength)
            throw new IOException($"The file exceeds the {MaximumFileBytes / 1024} KiB limit.");

        string? directoryPath = Path.GetDirectoryName(targetPath);
        if (directoryPath is null)
            throw new IOException("The sample project file has no parent directory.");
        string temporaryPath = Path.Combine(directoryPath, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        bool ownsTemporaryFile = false;
        try
        {
            using (FileStream stream = new(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporaryFile = true;
                if (document.HasUtf8Bom)
                    stream.Write(Encoding.UTF8.Preamble);
                stream.Write(encodedText);
                stream.Flush(flushToDisk: true);
            }

            EnsureNoReparsePoint(targetPath);
            if (!File.Exists(targetPath))
                throw new FileNotFoundException("The sample project file no longer exists.", targetPath);
            File.Replace(temporaryPath, targetPath, destinationBackupFileName: null);
            ownsTemporaryFile = false;
        }
        finally
        {
            if (ownsTemporaryFile)
            {
                try { File.Delete(temporaryPath); }
                catch { }
            }
        }
    }

    private static string GetPath(string rootPath, string relativePath)
    {
        if (!FileKeys.Contains(relativePath, StringComparer.Ordinal))
            throw new ArgumentException("The path is not part of the sample project.", nameof(relativePath));

        string path = Path.GetFullPath(Path.Combine(rootPath, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        string rootWithSeparator = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath)) + Path.DirectorySeparatorChar;
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!path.StartsWith(rootWithSeparator, pathComparison))
            throw new ArgumentException("The path is outside the sample project.", nameof(relativePath));
        return path;
    }

    private static void CleanOwnedStage(string stagePath)
    {
        TryCleanup(() => File.Delete(Path.Combine(stagePath, "notes.txt")));
        TryCleanup(() => File.Delete(Path.Combine(stagePath, "docs", "overview.txt")));
        TryCleanup(() => Directory.Delete(Path.Combine(stagePath, "docs")));
        TryCleanup(() => Directory.Delete(stagePath));
    }

    private static void TryCleanup(Action cleanup)
    {
        try { cleanup(); }
        catch { }
    }

    private static void EnsureDirectoryPath(string path)
    {
        EnsureNoReparsePoint(path);
        if (!Directory.Exists(path))
            Directory.CreateDirectory(path);
        EnsureNoReparsePoint(path);
    }

    private static void EnsureNoReparsePoint(string path)
    {
        if (!Directory.Exists(path) && !File.Exists(path))
            return;

        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Reparse-point paths are not supported: {path}");
    }

    private static byte[] ReadBounded(FileStream stream)
    {
        using MemoryStream buffer = new();
        byte[] chunk = new byte[8192];
        while (true)
        {
            int remainingWithOverflowByte = MaximumFileBytes + 1 - (int)buffer.Length;
            int read = stream.Read(chunk, 0, Math.Min(chunk.Length, remainingWithOverflowByte));
            if (read == 0)
                break;
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaximumFileBytes)
                throw new IOException($"The file exceeds the {MaximumFileBytes / 1024} KiB limit.");
        }

        return buffer.ToArray();
    }
}

internal sealed record SampleDocument(string RelativePath, string Text, bool HasUtf8Bom);
