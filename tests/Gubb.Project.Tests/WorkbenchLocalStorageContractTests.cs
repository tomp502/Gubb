using System.Text;
using Gubb.ProjectWorkbench;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class WorkbenchLocalStorageContractTests
{
    [Test]
    public void FixtureSampleSeedsBothDocumentsAndReopenPreservesEditedText()
    {
        using var directory = new TemporaryDirectory();
        SampleProject first = SampleProject.OpenOrCreate(directory.Path);
        Assert.That(first.RelativeFiles, Is.EqualTo(new[] { "notes.txt", "docs/overview.txt" }));
        SampleDocument document = first.Read("notes.txt");
        first.Save(document, "Saved from the isolated test fixture.\n");

        SampleProject reopened = SampleProject.OpenOrCreate(directory.Path);
        Assert.That(reopened.Read("notes.txt").Text, Is.EqualTo("Saved from the isolated test fixture.\n"));
        Assert.That(Directory.GetFiles(Path.Combine(directory.Path, "SampleProject"), "*.tmp", SearchOption.AllDirectories), Is.Empty);
    }

    [Test]
    public void SavePreservesAnExistingUtf8BomAndUsesStrictUtf8()
    {
        using var directory = new TemporaryDirectory();
        SampleProject project = SampleProject.OpenOrCreate(directory.Path);
        string path = Path.Combine(project.RootPath, "notes.txt");
        File.WriteAllBytes(path, [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("café")]);
        SampleDocument document = project.Read("notes.txt");
        Assert.That(document.HasUtf8Bom, Is.True);
        project.Save(document, "naïve update");

        byte[] saved = File.ReadAllBytes(path);
        Assert.That(saved.AsSpan().StartsWith(Encoding.UTF8.Preamble), Is.True);
        Assert.That(project.Read("notes.txt").Text, Is.EqualTo("naïve update"));
    }

    [TestCase("")]
    [TestCase("../notes.txt")]
    [TestCase("docs/../notes.txt")]
    [TestCase("docs/overview.txt/")]
    public void ReadRejectsPathsOutsideTheFixedSampleFileSet(string path)
    {
        using var directory = new TemporaryDirectory();
        SampleProject project = SampleProject.OpenOrCreate(directory.Path);
        Assert.Throws<ArgumentException>(() => project.Read(path));
    }

    [Test]
    public void ReadRejectsInvalidUtf8AndFilesOverTheManagedLimit()
    {
        using var directory = new TemporaryDirectory();
        SampleProject project = SampleProject.OpenOrCreate(directory.Path);
        string path = Path.Combine(project.RootPath, "notes.txt");
        File.WriteAllBytes(path, [0xC3, 0x28]);
        Assert.Throws<DecoderFallbackException>(() => project.Read("notes.txt"));

        File.WriteAllBytes(path, new byte[256 * 1024 + 1]);
        Assert.Throws<IOException>(() => project.Read("notes.txt"));
    }

    [Test]
    public void IsolatedWorkbenchSettingsUseDefaultsAndNeverSaveToUserConfiguration()
    {
        WorkbenchSettings settings = WorkbenchSettings.Load(isolated: true);
        WorkbenchPreferences initial = settings.Preferences;
        Assert.That(initial, Is.EqualTo(new WorkbenchPreferences(250d, "notes.txt")));

        settings.Save(new WorkbenchPreferences(400, "docs/overview.txt"));

        Assert.That(settings.Preferences, Is.EqualTo(initial));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("gubb-workbench-app-logic-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
