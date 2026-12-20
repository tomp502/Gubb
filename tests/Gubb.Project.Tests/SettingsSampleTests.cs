using System.Reflection;
using Gubb.Settings;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class SettingsSampleTests
{
    [Test]
    public void ConsoleCommandsValidateAndPersistCustomFileValues()
    {
        string root = Path.Combine(Path.GetTempPath(), "Gubb.Project.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string settingsPath = Path.Combine(root, "settings.json");
        var defaults = new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
        {
            ["greeting"] = SettingsValue.From("Hello"),
            ["hintsEnabled"] = SettingsValue.From(true),
            ["pageSize"] = SettingsValue.From(20L)
        };
        var store = new SettingsStore("gubb.settings.sample", SettingsLocation.Custom(settingsPath), defaults);
        SettingsSaveResult seeded = store.Save(new Dictionary<string, SettingsValue>(StringComparer.Ordinal)
        {
            ["greeting"] = SettingsValue.From("Welcome"),
            ["hintsEnabled"] = SettingsValue.From(true),
            ["pageSize"] = SettingsValue.From(700L)
        });
        Assert.That(seeded.Succeeded, Is.True);

        TextReader oldIn = Console.In;
        TextWriter oldOut = Console.Out;
        TextWriter oldError = Console.Error;
        using var input = new StringReader("save\npage 501\ngreeting Kia ora\nhints off\npage 37\nsave\nquit\n");
        using var output = new StringWriter();
        try
        {
            Console.SetIn(input);
            Console.SetOut(output);
            Console.SetError(output);
            Assembly.Load("Gubb.Settings.Sample").EntryPoint!.Invoke(null, new object?[] { new[] { "gubb.settings.sample", settingsPath } });
            Assert.That(output.ToString(), Does.Contain("Unknown command or invalid value."));
            Assert.That(output.ToString(), Does.Contain("Save refused: loaded pageSize is outside 1–500."));
            Assert.That(output.ToString(), Does.Contain("Save: Loaded; no diagnostic"));
            Assert.That(output.ToString().Split("Save is blocked until it is replaced or removed.").Length - 1, Is.EqualTo(3));
            SettingsLoadResult loaded = store.Load();
            Assert.That(loaded.Outcome, Is.EqualTo(SettingsOutcome.Loaded));
            Assert.That(loaded.EffectiveValues["greeting"].AsString(), Is.EqualTo("Kia ora"));
            Assert.That(loaded.EffectiveValues["hintsEnabled"].AsBoolean(), Is.False);
            Assert.That(loaded.EffectiveValues["pageSize"].AsInt64(), Is.EqualTo(37));
        }
        finally
        {
            Console.SetIn(oldIn);
            Console.SetOut(oldOut);
            Console.SetError(oldError);
            Directory.Delete(root, recursive: true);
        }

    }
}
