using Gubb.Settings;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class SettingsStoreTests
{
    private static IReadOnlyDictionary<string, SettingsValue> Defaults => new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
    {
        ["name"] = SettingsValue.From("default"),
        ["enabled"] = SettingsValue.From(true),
        ["count"] = SettingsValue.From(12L),
        ["scale"] = SettingsValue.From(1.25d)
    };

    [Test]
    public void LinuxSaveUsesOwnerOnlyModeAndPreservesStricterExistingMode()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("Unix file-mode checks run on Linux only.");
            return;
        }

        var directory = Path.Combine(Path.GetTempPath(), $"Gubb.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var ownerOnlyPath = Path.Combine(directory, "owner-only.json");
            var store = new SettingsStore("test.settings", SettingsLocation.Custom(ownerOnlyPath), Defaults);
            var first = new Dictionary<string, SettingsValue>
            {
                ["name"] = SettingsValue.From("first")
            };
            Assert.That(store.Save(first).Succeeded, Is.True);

            var groupAndOtherBits = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            Assert.That(File.GetUnixFileMode(ownerOnlyPath) & groupAndOtherBits, Is.EqualTo(UnixFileMode.None));

            File.SetUnixFileMode(ownerOnlyPath, UnixFileMode.UserRead);
            var replacement = new Dictionary<string, SettingsValue> { ["name"] = SettingsValue.From("replacement") };

            Assert.That(store.Save(replacement).Succeeded, Is.True);

            Assert.That(File.GetUnixFileMode(ownerOnlyPath), Is.EqualTo(UnixFileMode.UserRead));
            Assert.That(store.Load().SavedOverrides, Is.EquivalentTo(replacement));
            Assert.That(Directory.GetFiles(directory, "*.tmp"), Is.Empty);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Test, Platform("Win")]
    public void SaveFailurePreservesDestinationBytesAndRetiresTemporaryFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"Gubb.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "settings.json");
            var store = new SettingsStore("test.settings", SettingsLocation.Custom(path), Defaults);
            var original = new Dictionary<string, SettingsValue> { ["name"] = SettingsValue.From("original") };
            Assert.That(store.Save(original).Succeeded, Is.True);
            var originalBytes = File.ReadAllBytes(path);
            var replacement = new Dictionary<string, SettingsValue> { ["name"] = SettingsValue.From("replacement") };

            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var failedSave = store.Save(replacement);

                Assert.That(failedSave.Outcome, Is.EqualTo(SettingsOutcome.IoFailure));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(originalBytes));
                Assert.That(Directory.GetFiles(directory, "*.tmp"), Is.Empty);
            }

            Assert.That(store.Save(replacement).Succeeded, Is.True);
            Assert.That(store.Load().SavedOverrides, Is.EquivalentTo(replacement));
            Assert.That(Directory.GetFiles(directory, "*.tmp"), Is.Empty);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
