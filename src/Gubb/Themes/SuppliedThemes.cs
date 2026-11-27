using Gubb.Compilation;
using Gubb.Styling;

namespace Gubb.Themes;

/// <summary>Reusable built-in theme style sheets. Selection and ownership remain with each application root.</summary>
public static class SuppliedThemes
{
    private static readonly Lazy<StyleSheet> GubbSheet = Create("Gubb.Themes.Gubb.gubb", ThemeAppearance.Dark);
    private static readonly Lazy<StyleSheet> GubbLightSheet = Create("Gubb.Themes.GubbLight.gubb", ThemeAppearance.Light);
    private static readonly Lazy<StyleSheet> GubbDarkSheet = Create("Gubb.Themes.GubbDark.gubb", ThemeAppearance.Dark);
    private static readonly Lazy<StyleSheet> WinFormsLightSheet = Create("Gubb.Themes.WinFormsLight.gubb", ThemeAppearance.Light);
    private static readonly Lazy<StyleSheet> WinFormsDarkSheet = Create("Gubb.Themes.WinFormsDark.gubb", ThemeAppearance.Dark);
    private static readonly Lazy<StyleSheet> WindowsXpBlueSheet = Create("Gubb.Themes.WindowsXpBlue.gubb", ThemeAppearance.Light);
    private static readonly Lazy<StyleSheet> Windows7Sheet = Create("Gubb.Themes.Windows7.gubb", ThemeAppearance.Light);
    private static readonly (Lazy<StyleSheet> Sheet, SuppliedThemeKind Kind, string Name)[] Identities =
    [
        (GubbSheet, SuppliedThemeKind.Gubb, "Gubb"),
        (GubbLightSheet, SuppliedThemeKind.GubbLight, "Gubb Light"),
        (GubbDarkSheet, SuppliedThemeKind.GubbDark, "Gubb Dark"),
        (WinFormsLightSheet, SuppliedThemeKind.WinFormsLight, "WinForms Light"),
        (WinFormsDarkSheet, SuppliedThemeKind.WinFormsDark, "WinForms Dark"),
        (WindowsXpBlueSheet, SuppliedThemeKind.WindowsXpBlue, "Windows XP Blue"),
        (Windows7Sheet, SuppliedThemeKind.Windows7, "Windows 7")
    ];

    public static StyleSheet Gubb => GubbSheet.Value;
    public static StyleSheet GubbLight => GubbLightSheet.Value;
    public static StyleSheet GubbDark => GubbDarkSheet.Value;
    public static StyleSheet WinFormsLight => WinFormsLightSheet.Value;
    public static StyleSheet WinFormsDark => WinFormsDarkSheet.Value;
    public static StyleSheet WindowsXpBlue => WindowsXpBlueSheet.Value;
    public static StyleSheet Windows7 => Windows7Sheet.Value;

    internal static SuppliedThemeKind ResolveIdentity(IEnumerable<StyleSheet> sheets) =>
        ResolveIdentity(sheets, out _);

    internal static SuppliedThemeKind ResolveIdentity(IEnumerable<StyleSheet> sheets, out bool allSupplied)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        allSupplied = true;
        SuppliedThemeKind kind = SuppliedThemeKind.None;
        foreach (StyleSheet sheet in sheets)
        {
            if (TryGetIdentity(sheet, out SuppliedThemeKind identity, out _)) kind = identity;
            else allSupplied = false;
        }
        return kind;
    }

    internal static string? GetIdentityName(StyleSheet sheet) =>
        TryGetIdentity(sheet, out _, out string? name) ? name : null;

    internal static bool TryGetIdentity(StyleSheet sheet, out SuppliedThemeKind kind) =>
        TryGetIdentity(sheet, out kind, out _);

    private static bool TryGetIdentity(StyleSheet sheet, out SuppliedThemeKind kind, out string? name)
    {
        foreach (var identity in Identities)
        {
            if (!identity.Sheet.IsValueCreated || !ReferenceEquals(identity.Sheet.Value, sheet)) continue;
            kind = identity.Kind;
            name = identity.Name;
            return true;
        }
        kind = SuppliedThemeKind.None;
        name = null;
        return false;
    }

    private static Lazy<StyleSheet> Create(string resourceName, ThemeAppearance appearance) =>
        new(() => Load(resourceName, appearance), LazyThreadSafetyMode.ExecutionAndPublication);

    private static StyleSheet Load(string resourceName, ThemeAppearance appearance)
    {
        using var stream = typeof(SuppliedThemes).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The built-in theme resource '{resourceName}' is missing.");
        var description = CompiledUiCodec.Read(stream);
        StyleSheet loaded = CompiledUiLoader.LoadStyleSheet(description);
        return new StyleSheet(loaded.Rules, appearance);
    }
}

internal enum SuppliedThemeKind { None, GubbLight, GubbDark, WinFormsLight, WinFormsDark, WindowsXpBlue, Windows7, Gubb }
