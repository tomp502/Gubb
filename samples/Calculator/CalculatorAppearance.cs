using System.Reflection;
using Gubb.Assets;
using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Calculator;

internal static partial class Program
{
    internal static StyleSheet LoadAppearanceSheet(Assembly assembly, string name)
    {
        using Stream stream = assembly.GetManifestResourceStream("Gubb.Calculator." + name)
            ?? throw new InvalidOperationException($"Missing embedded Calculator stylesheet {name}.");
        return CompiledUiLoader.LoadStyleSheet(CompiledUiCodec.Read(stream));
    }

    internal static void RefreshDisplay(CalculatorState state, Label display)
    {
        string text = state.Display;
        display.Text = text;
        double fontSize = text.Length switch
        {
            <= 8 => 44d,
            <= 16 => 28d,
            <= 24 => 20d,
            _ => 16d
        };
        // A local value overrides the stylesheet on just this label, so long results fit.
        display.LocalStyle.Set(StyleProperties.FontSize, fontSize);
    }

    internal static void SetInitialAppearance(UiRoot root, CalculatorControls controls, StyleSheet calculatorStyleSheet)
    {
        // Gubb Vivid supplies the accent colours. Unmarked digit buttons keep its default cyan.
        controls.Clear.AddClass("vivid-amber");
        controls.Backspace.AddClass("vivid-amber");
        controls.Sign.AddClass("vivid-amber");

        controls.Divide.AddClass("vivid-violet");
        controls.Multiply.AddClass("vivid-violet");
        controls.Subtract.AddClass("vivid-violet");
        controls.Add.AddClass("vivid-violet");
        controls.Equals.AddClass("vivid-lime");

        SetTheme(root, SuppliedThemes.GubbVivid);
        root.SetStyleSheets([calculatorStyleSheet]);
    }

    private static void CycleAppearance(UiRoot root, StyleSheet calculatorStyleSheet, StyleSheet instrumentStyleSheet)
    {
        int next = (ReadAppearanceIndex(root, instrumentStyleSheet) + 1) % 6;
        StyleSheet theme = next switch
        {
            0 => SuppliedThemes.GubbLight,
            1 or 2 => SuppliedThemes.GubbDark,
            3 => SuppliedThemes.WindowsXpBlue,
            4 => SuppliedThemes.Windows7,
            5 => SuppliedThemes.GubbVivid,
            _ => throw new InvalidOperationException("Unknown Calculator appearance.")
        };

        SetTheme(root, theme);
        root.SetStyleSheets(next == 2 ? [calculatorStyleSheet, instrumentStyleSheet] : [calculatorStyleSheet]);
    }

    internal static void SetTheme(UiRoot root, StyleSheet theme)
    {
        root.SetThemeStyleSheets([theme]);
        if (ReferenceEquals(theme, SuppliedThemes.GubbVivid))
            root.AddClass("vivid");
        else
            root.RemoveClass("vivid");
    }

    private static int ReadAppearanceIndex(UiRoot root, StyleSheet instrumentStyleSheet)
    {
        IReadOnlyList<StyleSheet> themes = root.ThemeStyleSheets;
        StyleSheet currentTheme = themes.Count == 0
            ? throw new InvalidOperationException("Calculator has no effective theme stylesheet.")
            : themes[^1];

        if (ReferenceEquals(currentTheme, SuppliedThemes.GubbVivid)) return 5;
        if (ReferenceEquals(currentTheme, SuppliedThemes.GubbLight)) return 0;
        if (ReferenceEquals(currentTheme, SuppliedThemes.GubbDark))
        {
            StyleSheet? overlay = root.StyleSheets.LastOrDefault();
            if (ReferenceEquals(overlay, instrumentStyleSheet)) return 2;
            return 1;
        }
        if (ReferenceEquals(currentTheme, SuppliedThemes.WindowsXpBlue)) return 3;
        if (ReferenceEquals(currentTheme, SuppliedThemes.Windows7)) return 4;
        throw new InvalidOperationException("Calculator's effective theme is not in its appearance cycle.");
    }

    private static string ThemeName(int appearanceIndex) => appearanceIndex switch
    {
        0 => "Gubb Light",
        1 => "Gubb Dark",
        2 => "Dark Instrument",
        3 => "Windows XP Blue",
        4 => "Windows 7",
        5 => "Gubb Vivid",
        _ => throw new ArgumentOutOfRangeException(nameof(appearanceIndex))
    };
}
