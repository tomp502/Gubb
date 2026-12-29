using System.Reflection;
using System.Runtime.Loader;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
public sealed class SuppliedThemeLazyInitialisationTests
{
    private static readonly string[] SuppliedThemeFields =
    [
        "GubbLightSheet", "GubbDarkSheet", "GubbVividSheet", "WindowsXpBlueSheet", "Windows7Sheet"
    ];

    [Test]
    public void FreshAssemblyLoadsInitialiseOnlyTheChosenSuppliedThemeAndKeepCopiesIndependent()
    {
        string assemblyPath = typeof(Gubb.Themes.SuppliedThemes).Assembly.Location;
        using var first = LoadedGubbAssembly.Create(assemblyPath);
        using var second = LoadedGubbAssembly.Create(assemblyPath);

        foreach (string field in SuppliedThemeFields)
            Assert.That(first.IsValueCreated(field), Is.False, $"{field} must be cold in a fresh load.");

        object firstXp = first.GetTheme("WindowsXpBlue");
        Assert.That(first.GetTheme("WindowsXpBlue"), Is.SameAs(firstXp));
        Assert.That(first.IsValueCreated("WindowsXpBlueSheet"), Is.True);
        Assert.That(first.GetIdentityName(firstXp), Is.EqualTo("Windows XP Blue"));

        object secondXp = second.GetTheme("WindowsXpBlue");
        Assert.That(second.GetIdentityName(secondXp), Is.EqualTo("Windows XP Blue"));
        Assert.That(secondXp, Is.Not.SameAs(firstXp),
            "A separately loaded assembly must own a separate supplied-theme singleton.");

        object independentCopy = first.CreateStyleSheetCopy(firstXp);
        Assert.That(independentCopy, Is.Not.SameAs(firstXp));
        Assert.That(first.GetIdentityName(independentCopy), Is.Null,
            "A separately constructed sheet must not acquire the supplied singleton identity.");
        foreach (string field in SuppliedThemeFields.Where(field => field != "WindowsXpBlueSheet"))
            Assert.That(first.IsValueCreated(field), Is.False, $"{field} must remain cold after XP classification.");

        object vivid = first.GetTheme("GubbVivid");
        Assert.That(first.GetTheme("GubbVivid"), Is.SameAs(vivid));
        Assert.That(first.GetIdentityName(vivid), Is.EqualTo("Gubb Vivid"));
        Assert.That(first.GetThemeAppearance(vivid), Is.EqualTo("Dark"));
        Assert.That(first.IsValueCreated("GubbDarkSheet"), Is.False);

        object firstDark = first.GetTheme("GubbDark");
        Assert.That(first.GetTheme("GubbDark"), Is.SameAs(firstDark));
        Assert.That(first.GetIdentityName(firstDark), Is.EqualTo("Gubb Dark"));
        Assert.That(first.GetThemeAppearance(firstDark), Is.EqualTo("Dark"));
        Assert.That(first.IsValueCreated("GubbDarkSheet"), Is.True);
        Assert.That(second.GetTheme("GubbDark"), Is.Not.SameAs(firstDark),
            "A separately loaded assembly must own a separate supplied-theme singleton.");
    }

    private sealed class LoadedGubbAssembly : IDisposable
    {
        private readonly AssemblyLoadContext _context;
        private readonly Type _themes;
        private readonly Type _styleSheet;

        private LoadedGubbAssembly(AssemblyLoadContext context, Assembly assembly)
        {
            _context = context;
            _themes = assembly.GetType("Gubb.Themes.SuppliedThemes", throwOnError: true)!;
            _styleSheet = assembly.GetType("Gubb.Styling.StyleSheet", throwOnError: true)!;
        }

        internal static LoadedGubbAssembly Create(string assemblyPath)
        {
            var context = new AssemblyLoadContext("supplied-themes-" + Guid.NewGuid(), isCollectible: true);
            context.Resolving += (_, name) =>
            {
                string dependency = Path.Combine(Path.GetDirectoryName(assemblyPath)!, name.Name + ".dll");
                return File.Exists(dependency) ? context.LoadFromAssemblyPath(dependency) : null;
            };
            return new LoadedGubbAssembly(context, context.LoadFromAssemblyPath(assemblyPath));
        }

        internal bool IsValueCreated(string fieldName)
        {
            object lazy = GetField(fieldName).GetValue(null)!;
            return (bool)lazy.GetType().GetProperty("IsValueCreated",
                BindingFlags.Public | BindingFlags.Instance)!.GetValue(lazy)!;
        }

        internal object GetTheme(string propertyName) =>
            _themes.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        internal string? GetIdentityName(object sheet) =>
            (string?)_themes.GetMethod("GetIdentityName", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [sheet]);

        internal string GetThemeAppearance(object sheet) =>
            _styleSheet.GetProperty("ThemeAppearance", BindingFlags.Public | BindingFlags.Instance)!.GetValue(sheet)!.ToString()!;

        internal object CreateStyleSheetCopy(object source)
        {
            object rules = _styleSheet.GetProperty("Rules", BindingFlags.Public | BindingFlags.Instance)!.GetValue(source)!;
            Type appearance = _styleSheet.Assembly.GetType("Gubb.Styling.ThemeAppearance", throwOnError: true)!;
            object light = Enum.Parse(appearance, "Light");
            return Activator.CreateInstance(_styleSheet, [rules, light])!;
        }

        private FieldInfo GetField(string fieldName) =>
            _themes.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new AssertionException($"Supplied theme field '{fieldName}' was not found.");

        public void Dispose()
        {
            _context.Unload();
            GC.SuppressFinalize(this);
        }
    }
}
