using Gubb.Hosting;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class FilePickerManagedConformanceTests
{
    [Test]
    public void Open_folder_selection_checks_existing_directories_and_rejects_files_and_missing_paths()
    {
        using var directory = new TemporaryDirectory();
        string child = Directory.CreateDirectory(System.IO.Path.Combine(directory.Path, "child")).FullName;
        string file = directory.Write("note.txt", "hello");

        FilePickerCheckResult selected = FilePickerSelection.CheckDirectory(child);
        FilePickerCheckResult rejectedFile = FilePickerSelection.CheckDirectory(file);
        FilePickerCheckResult missing = FilePickerSelection.CheckDirectory(System.IO.Path.Combine(directory.Path, "missing"));

        Assert.That((selected.Status, selected.Path), Is.EqualTo((UiFilePickerStatus.Selected, System.IO.Path.GetFullPath(child))));
        Assert.That(selected.ExistingFile, Is.Null);
        Assert.That(rejectedFile, Is.EqualTo(FilePickerCheckResult.Invalid("Choose a folder rather than a file.")));
        Assert.That(missing.Status, Is.EqualTo(UiFilePickerStatus.Failed));
        Assert.That(missing.Path, Is.Null);
    }

    [Test]
    public void Open_selection_accepts_an_existing_file_and_returns_its_metadata()
    {
        using var directory = new TemporaryDirectory();
        string path = directory.Write("report.final.txt", "hello");

        FilePickerCheckResult result = FilePickerSelection.Check(directory.Path, "report.final.txt", UiFilePickerMode.Open);

        Assert.That(result.Status, Is.EqualTo(UiFilePickerStatus.Selected));
        Assert.That(result.Path, Is.EqualTo(path));
        Assert.That(result.ExistingFile!.Value.Length, Is.EqualTo(5));
        Assert.That(result.Error, Is.Null);
    }

    [Test]
    public void Open_missing_file_and_directory_entries_are_rejected_with_specific_reasons()
    {
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(System.IO.Path.Combine(directory.Path, "child"));

        FilePickerCheckResult missing = FilePickerSelection.Check(directory.Path, "missing.txt", UiFilePickerMode.Open);
        FilePickerCheckResult child = FilePickerSelection.Check(directory.Path, "child", UiFilePickerMode.Open);

        Assert.That((missing.Status, missing.Error), Is.EqualTo((UiFilePickerStatus.Failed, "That file does not exist.")));
        Assert.That((child.Status, child.Error), Is.EqualTo((UiFilePickerStatus.Failed, "Choose a file rather than a directory.")));
    }

    [Test]
    public void Save_selection_distinguishes_new_destinations_from_existing_overwrite_targets()
    {
        using var directory = new TemporaryDirectory();
        directory.Write("existing.txt", "old");

        FilePickerCheckResult fresh = FilePickerSelection.Check(directory.Path, "new.txt", UiFilePickerMode.SaveAs);
        FilePickerCheckResult existing = FilePickerSelection.Check(directory.Path, "existing.txt", UiFilePickerMode.SaveAs);
        UiFilePickerResult confirmed = UiFilePickerResult.Selected(existing.Path!, UiFilePickerMode.SaveAs, overwriteConfirmed: true);

        Assert.That(fresh.Status, Is.EqualTo(UiFilePickerStatus.Selected));
        Assert.That(fresh.ExistingFile, Is.Null);
        Assert.That(existing.ExistingFile!.Value.Length, Is.EqualTo(3));
        Assert.That((confirmed.Status, confirmed.Path, confirmed.OverwriteConfirmed),
            Is.EqualTo((UiFilePickerStatus.Selected, existing.Path, true)));
    }

    [TestCase("../outside.txt", "Enter a single file name without path separators or invalid characters.")]
    [TestCase(".", "Enter a file name other than . or ...")]
    [TestCase("CON.txt", "That name is reserved by Windows.")]
    public void Invalid_leaf_names_are_rejected(string name, string expected)
    {
        if (!OperatingSystem.IsWindows() && name.StartsWith("CON", StringComparison.Ordinal)) Assert.Ignore("Windows device-name rules are platform-specific.");
        using var directory = new TemporaryDirectory();

        FilePickerCheckResult result = FilePickerSelection.Check(directory.Path, name, UiFilePickerMode.SaveAs);

        Assert.That((result.Status, result.Error), Is.EqualTo((UiFilePickerStatus.Failed, expected)));
    }

    [Test]
    public void Picker_options_and_filters_keep_read_only_snapshots()
    {
        var extensions = new List<string> { ".txt", ".tar..gz", ".*?[x]" };
        var filter = new UiFilePickerFilter("Text documents", extensions);
        extensions[0] = ".bin";
        var filters = new List<UiFilePickerFilter> { filter };
        var options = new UiFilePickerOptions(UiFilePickerMode.SaveAs,
            startingDirectory: Path.GetTempPath(), suggestedFileName: "report.tar.gz", filters: filters);
        filters.Clear();

        Assert.That(filter.Extensions, Is.EqualTo(new[] { ".txt", ".tar..gz", ".*?[x]" }));
        Assert.That(options.Filters, Has.Count.EqualTo(1));
        Assert.That((options.Mode, options.Provider, options.SuggestedFileName),
            Is.EqualTo((UiFilePickerMode.SaveAs, UiFilePickerProvider.Gubb, "report.tar.gz")));
        Assert.Throws<NotSupportedException>(() => ((IList<UiFilePickerFilter>)options.Filters).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)filter.Extensions)[0] = ".bin");
    }

    [Test]
    public void Starting_directory_defaults_to_null_and_accepts_a_fully_qualified_missing_path()
    {
        var defaults = new UiFilePickerOptions(UiFilePickerMode.Open);
        Assert.That(defaults.StartingDirectory, Is.Null);

        string missing = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"gubb-picker-missing-{Guid.NewGuid():N}");
        Assert.That(Directory.Exists(missing), Is.False);
        var explicitPath = new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: missing);
        Assert.That(explicitPath.StartingDirectory, Is.EqualTo(missing));
        Assert.That(Directory.Exists(missing), Is.False, "Options admission must not create the requested folder.");
    }

    [TestCase("relative/folder")]
    [TestCase("  ")]
    [TestCase("~/Documents")]
    [TestCase("$HOME/Documents")]
    [TestCase("%USERPROFILE%\\Documents")]
    public void Starting_directory_rejects_relative_blank_and_unexpanded_values(string startingDirectory)
    {
        var error = Assert.Throws<ArgumentException>(() =>
            new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: startingDirectory));
        Assert.That(error!.ParamName, Is.EqualTo("startingDirectory"));
    }

    [Test]
    public void Starting_directory_uses_windows_drive_and_unc_qualification_rules()
    {
        if (!OperatingSystem.IsWindows()) Assert.Ignore("Drive and UNC path rules are Windows-specific.");

        foreach (string relative in new[] { @"D:Reports", @"\Reports" })
        {
            var error = Assert.Throws<ArgumentException>(() =>
                new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: relative));
            Assert.That(error!.ParamName, Is.EqualTo("startingDirectory"));
        }

        const string drivePath = @"C:\Gubb\NotCreated";
        const string uncPath = @"\\server\share\NotCreated";
        Assert.That(new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: drivePath).StartingDirectory,
            Is.EqualTo(drivePath));
        Assert.That(new UiFilePickerOptions(UiFilePickerMode.Open, startingDirectory: uncPath).StartingDirectory,
            Is.EqualTo(uncPath));
    }

    [TestCase("", new[] { ".txt" })]
    [TestCase("Documents\n", new[] { ".txt" })]
    [TestCase("Text", new[] { "txt" })]
    public void Invalid_filter_labels_or_suffixes_are_rejected(string label, string[] extensions)
    {
        Assert.Throws<ArgumentException>(() => new UiFilePickerFilter(label, extensions));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("gubb-picker-");
        internal string Path => _directory.FullName;
        internal string Write(string name, string contents)
        {
            string path = System.IO.Path.Combine(Path, name);
            File.WriteAllText(path, contents);
            return path;
        }
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
