using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Shortcuts;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;

namespace Gubb.Playground;

internal static class TreeListThemeCycler
{
    private static readonly (string Name, StyleSheet Sheet)[] ThemeChoices =
    [
        ("Gubb Light", SuppliedThemes.GubbLight),
        ("Windows XP Blue", SuppliedThemes.WindowsXpBlue),
        ("Windows 7", SuppliedThemes.Windows7),
        ("Gubb Dark", SuppliedThemes.GubbDark)
    ];

    internal static IDisposable Attach(UiWindow window, Label readout)
    {
        window.Context.ThemeSet = ThemeChoices.Select(theme => theme.Sheet).ToArray();
        UpdateReadout(window, readout);
        return Hotkeys.Register(window, new KeyChord(Hotkey.F6), () =>
        {
            window.Context.CycleTheme(window);
            UpdateReadout(window, readout);
        });
    }

    private static void UpdateReadout(UiWindow window, Label readout)
    {
        IReadOnlyList<StyleSheet> active = window.Content.Root.ThemeStyleSheets;
        string name = active.Count == 1
            ? ThemeChoices.FirstOrDefault(theme => ReferenceEquals(theme.Sheet, active[0])).Name ?? "Other"
            : "Multiple";
        readout.Text = $"Theme: {name} (F6)";
    }
}
