using Gubb.Hosting;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class FilePickerDirectorySnapshotTests
{
    [Test]
    public void ReadSortsDirectoriesFirstThenFileNamesCaseInsensitively()
    {
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(directory.Path, "z"));
        Directory.CreateDirectory(Path.Combine(directory.Path, "Alpha"));
        foreach (string name in new[] { "z.txt", "B.txt", "a.txt" }) File.WriteAllText(Path.Combine(directory.Path, name), name);

        FilePickerDirectorySnapshot snapshot = FilePickerDirectory.Read(directory.Path, CancellationToken.None);

        Assert.That(snapshot.Entries.Select(entry => entry.Name), Is.EqualTo(new[] { "Alpha", "z", "a.txt", "B.txt", "z.txt" }));
        Assert.That(snapshot.Entries.Take(2).All(entry => entry.IsDirectory), Is.True);
        Assert.That(snapshot.Entries.Skip(2).All(entry => !entry.IsDirectory), Is.True);
        Assert.That(snapshot.IsTruncated, Is.False);
    }

    [Test]
    public void ReadListsOnlyImmediateChildrenAndReturnsAnImmutableSnapshot()
    {
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(directory.Path, "folder", "nested"));
        File.WriteAllText(Path.Combine(directory.Path, "folder", "nested", "inside.txt"), "x");
        File.WriteAllText(Path.Combine(directory.Path, "root.txt"), "y");

        FilePickerDirectorySnapshot snapshot = FilePickerDirectory.Read(directory.Path, CancellationToken.None);

        Assert.That(snapshot.FullPath, Is.EqualTo(Path.GetFullPath(directory.Path)));
        Assert.That(snapshot.Entries.Select(entry => entry.Name), Is.EqualTo(new[] { "folder", "root.txt" }));
        Assert.That(((IList<FilePickerDirectoryEntry>)snapshot.Entries).IsReadOnly, Is.True);
        Assert.Throws<NotSupportedException>(() => ((IList<FilePickerDirectoryEntry>)snapshot.Entries).Clear());
    }

    [Test]
    public void ReadMarksTheSnapshotTruncatedAfterTheFiveHundredAndTwelfthInspectedEntry()
    {
        using var directory = new TemporaryDirectory();
        for (int index = 0; index < 513; index++)
            File.WriteAllText(Path.Combine(directory.Path, $"entry-{index:D3}.txt"), string.Empty);

        FilePickerDirectorySnapshot snapshot = FilePickerDirectory.Read(directory.Path, CancellationToken.None);

        Assert.That(snapshot.Entries, Has.Count.EqualTo(512));
        Assert.That(snapshot.IsTruncated, Is.True);
        Assert.That(snapshot.Entries.All(entry => entry.FullPath.StartsWith(directory.Path, StringComparison.OrdinalIgnoreCase)), Is.True);
    }

    [Test]
    public void ReadFolderChoicesFiltersFilesBeforeApplyingTheEntryLimit()
    {
        using var directory = new TemporaryDirectory();
        for (int index = 0; index < 513; index++)
            File.WriteAllText(Path.Combine(directory.Path, $"entry-{index:D3}.txt"), string.Empty);
        Directory.CreateDirectory(Path.Combine(directory.Path, "child"));

        FilePickerDirectorySnapshot snapshot = FilePickerDirectory.Read(directory.Path,
            Array.Empty<string>(), string.Empty, CancellationToken.None, directoriesOnly: true);

        Assert.That(snapshot.Entries.Select(entry => entry.Name), Is.EqualTo(new[] { "child" }));
        Assert.That(snapshot.IsTruncated, Is.False,
            "A folder chooser must not let unrelated files consume the limit before a later directory is found.");
    }

    [Test]
    public void ReadRequiresAnAbsolutePathAndHonoursCancellationBeforeEnumeration()
    {
        using var directory = new TemporaryDirectory();
        Assert.Throws<ArgumentException>(() => FilePickerDirectory.Read("relative", CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => FilePickerDirectory.Read(directory.Path, cancellation.Token));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("gubb-picker-directory-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
