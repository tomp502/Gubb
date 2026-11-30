using Gubb.Settings;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class SettingsStoreTests
{
    private string _directory = null!;
    private string _path = null!;
    private SettingsStore _store = null!;

    private static IReadOnlyDictionary<string, SettingsValue> Defaults => new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
    {
        ["name"] = SettingsValue.From("default"),
        ["enabled"] = SettingsValue.From(true),
        ["count"] = SettingsValue.From(12L),
        ["scale"] = SettingsValue.From(1.25d)
    };

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "Gubb.Project.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _path = Path.Combine(_directory, "settings.json");
        _store = CreateStore();
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public void MissingFileReturnsDefaultsAndEmptyOverrides()
    {
        var result = _store.Load();

        Assert.That(result.Outcome, Is.EqualTo(SettingsOutcome.Missing));
        Assert.That(result.Path, Is.EqualTo(_path));
        Assert.That(result.Diagnostic, Is.Null);
        Assert.That(result.SavedOverrides, Is.Empty);
        Assert.That(result.EffectiveValues, Is.EquivalentTo(Defaults));
    }

    [Test]
    public void SaveAndLoadRoundTripsAllValueKindsAndUnknownKeys()
    {
        var values = new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
        {
            ["name"] = SettingsValue.From("saved ✓"),
            ["enabled"] = SettingsValue.From(false),
            ["count"] = SettingsValue.From(long.MinValue),
            ["scale"] = SettingsValue.From(0.125d),
            ["future"] = SettingsValue.From(7L)
        };

        var save = _store.Save(values);
        var loaded = _store.Load();

        Assert.That(save.Outcome, Is.EqualTo(SettingsOutcome.Loaded));
        Assert.That(save.Succeeded, Is.True);
        Assert.That(loaded.Outcome, Is.EqualTo(SettingsOutcome.Loaded));
        Assert.That(loaded.SavedOverrides, Is.EquivalentTo(values));
        Assert.That(loaded.EffectiveValues["name"].AsString(), Is.EqualTo("saved ✓"));
        Assert.That(loaded.EffectiveValues["enabled"].AsBoolean(), Is.False);
        Assert.That(loaded.EffectiveValues["count"].AsInt64(), Is.EqualTo(long.MinValue));
        Assert.That(loaded.EffectiveValues["scale"].AsDouble(), Is.EqualTo(0.125d));
        Assert.That(loaded.SavedOverrides["future"].AsInt64(), Is.EqualTo(7L));
        Assert.That(loaded.EffectiveValues.ContainsKey("future"), Is.False);
    }

    [Test]
    public void SaveAndLoadPreservesSupplementaryUnicodeReplacementCharacterAndNewlines()
    {
        const string key = "setting-𐐷-�";
        const string value = "first line\r\nsecond line\n� and 𐐷";
        var values = new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
        {
            [key] = SettingsValue.From(value)
        };

        Assert.That(_store.Save(values).Succeeded, Is.True);
        var loaded = _store.Load();

        Assert.That(loaded.Outcome, Is.EqualTo(SettingsOutcome.Loaded));
        Assert.That(loaded.SavedOverrides, Is.EquivalentTo(values));
        Assert.That(loaded.SavedOverrides[key].AsString(), Is.EqualTo(value));
    }

    [TestCase(0xD800, true)]
    [TestCase(0xDC00, false)]
    public void InvalidUtf16IsRejectedAtDefaultsAndSaveBoundaries(int codeUnit, bool isHighSurrogate)
    {
        var malformed = new string((char)codeUnit, 1);
        Assert.That(char.IsHighSurrogate(malformed[0]), Is.EqualTo(isHighSurrogate));
        var valid = new Dictionary<string, SettingsValue> { ["name"] = SettingsValue.From("before") };
        Assert.That(_store.Save(valid).Succeeded, Is.True);
        var originalBytes = File.ReadAllBytes(_path);

        foreach (var asKey in new[] { true, false })
        {
            var defaults = asKey
                ? new Dictionary<string, SettingsValue> { [malformed] = SettingsValue.From(true) }
                : new Dictionary<string, SettingsValue> { ["name"] = SettingsValue.From(malformed) };
            Assert.Throws<ArgumentException>(() => new SettingsStore("test.settings", SettingsLocation.Custom(_path), defaults));

            var invalid = asKey
                ? new Dictionary<string, SettingsValue> { [malformed] = SettingsValue.From(true) }
                : new Dictionary<string, SettingsValue> { ["name"] = SettingsValue.From(malformed) };
            Assert.Throws<ArgumentException>(() => _store.Save(invalid));
            Assert.That(File.ReadAllBytes(_path), Is.EqualTo(originalBytes));
            Assert.That(Directory.GetFiles(_directory, "*.tmp"), Is.Empty);
        }
    }

    [Test]
    public void LinuxSaveUsesOwnerOnlyModeAndPreservesStricterExistingMode()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("Unix file-mode checks run on Linux only.");
            return;
        }

        var ownerOnlyPath = Path.Combine(_directory, "owner-only.json");
        var ownerOnlyStore = new SettingsStore("test.settings", SettingsLocation.Custom(ownerOnlyPath), Defaults);
        var first = new Dictionary<string, SettingsValue>
        {
            ["name"] = SettingsValue.From("first")
        };
        Assert.That(ownerOnlyStore.Save(first).Succeeded, Is.True);

        var groupAndOtherBits = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        var createdMode = File.GetUnixFileMode(ownerOnlyPath);
        Assert.That(createdMode & groupAndOtherBits, Is.EqualTo(UnixFileMode.None));

        File.SetUnixFileMode(ownerOnlyPath, UnixFileMode.UserRead);
        var replacement = new Dictionary<string, SettingsValue> { ["name"] = SettingsValue.From("replacement") };

        Assert.That(ownerOnlyStore.Save(replacement).Succeeded, Is.True);

        Assert.That(File.GetUnixFileMode(ownerOnlyPath), Is.EqualTo(UnixFileMode.UserRead));
        Assert.That(ownerOnlyStore.Load().SavedOverrides, Is.EquivalentTo(replacement));
        Assert.That(Directory.GetFiles(_directory, "*.tmp"), Is.Empty);
    }

    [Test]
    public void LoadRejectsEscapedUnpairedSurrogateAndSavePreservesInvalidFile()
    {
        const string json = "{\"formatVersion\":1,\"applicationId\":\"test.settings\",\"overrides\":{\"name\":{\"type\":\"string\",\"value\":\"\\uD800\"}}}";
        File.WriteAllText(_path, json);
        var originalBytes = File.ReadAllBytes(_path);

        var loaded = _store.Load();
        var saved = _store.Save(new Dictionary<string, SettingsValue> { ["name"] = SettingsValue.From("replacement") });

        Assert.That(loaded.Outcome, Is.EqualTo(SettingsOutcome.InvalidData));
        Assert.That(loaded.SavedOverrides, Is.Empty);
        Assert.That(loaded.EffectiveValues, Is.EquivalentTo(Defaults));
        Assert.That(saved.Outcome, Is.EqualTo(SettingsOutcome.InvalidData));
        Assert.That(File.ReadAllBytes(_path), Is.EqualTo(originalBytes));
        Assert.That(Directory.GetFiles(_directory, "*.tmp"), Is.Empty);
    }

    [Test]
    public void SaveWritesDeterministicEnvelopeAndReplacesExistingFile()
    {
        var first = new Dictionary<string, SettingsValue> { ["z"] = SettingsValue.From(2L), ["a"] = SettingsValue.From("one") };
        Assert.That(_store.Save(first).Succeeded, Is.True);
        var firstBytes = File.ReadAllBytes(_path);
        Assert.That(_store.Save(first).Succeeded, Is.True);
        Assert.That(File.ReadAllBytes(_path), Is.EqualTo(firstBytes));

        var replacement = new Dictionary<string, SettingsValue> { ["a"] = SettingsValue.From("two") };
        Assert.That(_store.Save(replacement).Succeeded, Is.True);
        Assert.That(_store.Load().SavedOverrides, Is.EquivalentTo(replacement));
        Assert.That(Directory.GetFiles(_directory, "*.tmp"), Is.Empty);
    }

    [Test]
    public void SaveReplacesNearLimitBasenameAndPreservesDestinationOnInvalidSave()
    {
        string longPath = Path.Combine(_directory, new string('s', 240) + ".json");
        Assert.That(Path.GetFileName(longPath).Length, Is.EqualTo(245));
        var store = new SettingsStore("test.settings", SettingsLocation.Custom(longPath), Defaults);
        var first = new Dictionary<string, SettingsValue> { ["name"] = SettingsValue.From("first") };
        var replacement = new Dictionary<string, SettingsValue>
        {
            ["name"] = SettingsValue.From("replacement ✓"),
            ["count"] = SettingsValue.From(42L)
        };

        Assert.That(store.Save(first).Succeeded, Is.True);
        byte[] firstBytes = File.ReadAllBytes(longPath);
        Assert.That(store.Save(first).Succeeded, Is.True);
        Assert.That(File.ReadAllBytes(longPath), Is.EqualTo(firstBytes));
        Assert.That(store.Save(replacement).Succeeded, Is.True);
        byte[] replacementBytes = File.ReadAllBytes(longPath);
        var loaded = store.Load();
        Assert.That(loaded.Outcome, Is.EqualTo(SettingsOutcome.Loaded));
        Assert.That(loaded.SavedOverrides, Is.EquivalentTo(replacement));
        Assert.That(loaded.EffectiveValues["name"].AsString(), Is.EqualTo("replacement ✓"));
        Assert.That(loaded.EffectiveValues["count"].AsInt64(), Is.EqualTo(42L));
        Assert.That(Directory.GetFiles(_directory), Is.EqualTo(new[] { longPath }));

        var invalid = new Dictionary<string, SettingsValue> { ["name"] = SettingsValue.From(new string('\uD800', 1)) };
        Assert.Throws<ArgumentException>(() => store.Save(invalid));
        Assert.That(File.ReadAllBytes(longPath), Is.EqualTo(replacementBytes));
        Assert.That(Directory.GetFiles(_directory), Is.EqualTo(new[] { longPath }));
    }

    [TestCase("{", SettingsOutcome.InvalidData)]
    [TestCase("null", SettingsOutcome.InvalidData)]
    [TestCase("{\"formatVersion\":2,\"applicationId\":\"test.settings\",\"overrides\":{}}", SettingsOutcome.UnsupportedVersion)]
    [TestCase("{\"formatVersion\":1,\"applicationId\":\"other.settings\",\"overrides\":{}}", SettingsOutcome.IdentityMismatch)]
    [TestCase("{\"formatVersion\":1,\"applicationId\":\"test.settings\",\"overrides\":{},\"extra\":1}", SettingsOutcome.InvalidData)]
    [TestCase("{\"formatVersion\":1,\"applicationId\":\"test.settings\",\"overrides\":{\"name\":{\"type\":\"boolean\",\"value\":true}}}", SettingsOutcome.InvalidData)]
    [TestCase("{\"formatVersion\":1,\"applicationId\":\"test.settings\",\"overrides\":{\"x\":{\"type\":\"int64\",\"value\":1,\"other\":2}}}", SettingsOutcome.InvalidData)]
    [TestCase("{\"formatVersion\":1,\"applicationId\":\"test.settings\",\"overrides\":{\"x\":{\"type\":\"unknown\",\"value\":1}}}", SettingsOutcome.InvalidData)]
    public void LoadReportsInvalidOrIncompatibleDocuments(string json, SettingsOutcome expected)
    {
        File.WriteAllText(_path, json);

        var result = _store.Load();

        Assert.That(result.Outcome, Is.EqualTo(expected));
        Assert.That(result.Diagnostic, Is.Not.Null.And.Not.Empty);
        Assert.That(result.SavedOverrides, Is.Empty);
        Assert.That(result.EffectiveValues, Is.EquivalentTo(Defaults));
    }

    [Test]
    public void LoadRejectsDuplicateEnvelopeAndValueProperties()
    {
        File.WriteAllText(_path, "{\"formatVersion\":1,\"formatVersion\":1,\"applicationId\":\"test.settings\",\"overrides\":{}}");
        Assert.That(_store.Load().Outcome, Is.EqualTo(SettingsOutcome.InvalidData));

        File.WriteAllText(_path, "{\"formatVersion\":1,\"applicationId\":\"test.settings\",\"overrides\":{\"x\":{\"type\":\"string\",\"type\":\"string\",\"value\":\"x\"}}}");
        Assert.That(_store.Load().Outcome, Is.EqualTo(SettingsOutcome.InvalidData));
    }

    [Test]
    public void LoadRejectsWrongDefaultTypeAndPreservesDefaults()
    {
        WriteEnvelope("{\"count\":{\"type\":\"string\",\"value\":\"wrong\"}}");

        var result = _store.Load();

        Assert.That(result.Outcome, Is.EqualTo(SettingsOutcome.InvalidData));
        Assert.That(result.EffectiveValues["count"].AsInt64(), Is.EqualTo(12L));
    }

    [Test]
    public void LoadRejectsFilesAboveByteEntryKeyAndStringLimits()
    {
        File.WriteAllBytes(_path, new byte[SettingsStore.MaximumFileBytes + 1]);
        Assert.That(_store.Load().Outcome, Is.EqualTo(SettingsOutcome.InvalidData));

        var tooMany = string.Join(',', Enumerable.Range(0, SettingsStore.MaximumEntries + 1)
            .Select(index => $"\"k{index}\":{{\"type\":\"boolean\",\"value\":true}}"));
        WriteEnvelope($"{{{tooMany}}}");
        Assert.That(_store.Load().Outcome, Is.EqualTo(SettingsOutcome.InvalidData));

        WriteEnvelope($"{{\"{new string('k', SettingsStore.MaximumKeyLength + 1)}\":{{\"type\":\"boolean\",\"value\":true}}}}");
        Assert.That(_store.Load().Outcome, Is.EqualTo(SettingsOutcome.InvalidData));

        WriteEnvelope($"{{\"x\":{{\"type\":\"string\",\"value\":\"{new string('s', SettingsStore.MaximumStringLength + 1)}\"}}}}");
        Assert.That(_store.Load().Outcome, Is.EqualTo(SettingsOutcome.InvalidData));
    }

    [Test]
    public void SaveValidatesArgumentsAndValueBounds()
    {
        Assert.Throws<ArgumentNullException>(() => _store.Save(null!));
        Assert.Throws<ArgumentException>(() => _store.Save(new Dictionary<string, SettingsValue>
        {
            [new string('k', SettingsStore.MaximumKeyLength + 1)] = SettingsValue.From(true)
        }));
        Assert.Throws<ArgumentException>(() => _store.Save(new Dictionary<string, SettingsValue>
        {
            ["text"] = SettingsValue.From(new string('s', SettingsStore.MaximumStringLength + 1))
        }));
        Assert.Throws<ArgumentException>(() => _store.Save(Enumerable.Range(0, SettingsStore.MaximumEntries + 1)
            .ToDictionary(index => $"key{index}", _ => SettingsValue.From(true), StringComparer.Ordinal)));
        Assert.Throws<ArgumentException>(() => _store.Save(new Dictionary<string, SettingsValue> { ["count"] = SettingsValue.From("wrong kind") }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SettingsValue.From(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => SettingsValue.From(double.PositiveInfinity));
    }

    [Test]
    public void SaveRejectsExistingIdentityVersionAndTypeConflicts()
    {
        File.WriteAllText(_path, "{\"formatVersion\":1,\"applicationId\":\"other.settings\",\"overrides\":{}}");
        Assert.That(_store.Save(new Dictionary<string, SettingsValue>()).Outcome, Is.EqualTo(SettingsOutcome.IdentityMismatch));

        File.WriteAllText(_path, "{\"formatVersion\":2,\"applicationId\":\"test.settings\",\"overrides\":{}}");
        Assert.That(_store.Save(new Dictionary<string, SettingsValue>()).Outcome, Is.EqualTo(SettingsOutcome.UnsupportedVersion));

        File.WriteAllText(_path, "{\"formatVersion\":1,\"applicationId\":\"test.settings\",\"overrides\":{\"count\":{\"type\":\"string\",\"value\":\"wrong\"}}}");
        Assert.That(_store.Save(new Dictionary<string, SettingsValue>()).Outcome, Is.EqualTo(SettingsOutcome.InvalidData));
    }

    [Test]
    public void ApplicationIdsAndCustomPathsAreValidated()
    {
        Assert.Throws<ArgumentNullException>(() => new SettingsStore(null!, SettingsLocation.Custom(_path), Defaults));
        Assert.Throws<ArgumentException>(() => new SettingsStore("Uppercase", SettingsLocation.Custom(_path), Defaults));
        Assert.Throws<ArgumentException>(() => new SettingsStore("con.settings", SettingsLocation.Custom(_path), Defaults));
        Assert.Throws<ArgumentException>(() => new SettingsStore("test..settings", SettingsLocation.Custom(_path), Defaults));
        Assert.Throws<ArgumentException>(() => new SettingsStore("test.settings", SettingsLocation.Custom("relative.json"), Defaults));
        Assert.Throws<ArgumentNullException>(() => SettingsLocation.Custom(null!));
    }

    [Test]
    public void LoadedDictionariesAreReadOnlySnapshots()
    {
        Assert.That(_store.Save(new Dictionary<string, SettingsValue> { ["name"] = SettingsValue.From("saved") }).Succeeded, Is.True);
        var result = _store.Load();

        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, SettingsValue>)result.SavedOverrides)["x"] = SettingsValue.From(true));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, SettingsValue>)result.EffectiveValues)["x"] = SettingsValue.From(true));
    }

    private SettingsStore CreateStore() => new("test.settings", SettingsLocation.Custom(_path), Defaults);

    private void WriteEnvelope(string overrides) =>
        File.WriteAllText(_path, $"{{\"formatVersion\":1,\"applicationId\":\"test.settings\",\"overrides\":{overrides}}}");
}
