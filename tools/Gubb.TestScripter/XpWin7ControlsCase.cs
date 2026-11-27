using Gubb.Testing;
using Gubb.Testing.Protocol;

internal static class XpWin7ControlsCase
{
    private static readonly string[] PageTitles =
    [
        "First", "Second", "Controls", "Display", "Input", "Selection",
        "Pickers", "Calendar", "Layout", "Viewport", "Binding", "Starter"
    ];

    private static readonly string[] HelpRows =
    [
        "About Gubb", "Long report", "Long error (OK/Cancel)", "Question (Yes/No)",
        "App-labelled choices", "Check duplicate start"
    ];

    private const string EditedText = "XP and Windows 7 retained edit";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestTabView tabs = window.ById("combined-tabs").AsTabView();
        GubbTestElement field = window.ById("first-tab-field");
        await window.ById("combined-status").ExpectTextAsync(
            "Theme: WinForms Light. OS appearance reports are informational until Follow OS is selected. Type, move controls, scroll, then switch with F6.", token);

        await SelectPageAsync(tabs, 0, token);
        await field.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await field.TypeTextAsync(EditedText, token);
        await RequireTextAsync(field, EditedText, token);

        await window.ById("theme-switch-button").ClickAsync(token);
        await RequireThemeAsync(window, "WinForms Dark", token);
        await window.ById("theme-switch-button").ClickAsync(token);
        await RequireThemeAsync(window, "Windows XP Blue", token);
        await RequireTextAsync(field, EditedText, token);
        await RequireFirstTabSliderInputAsync(window, token);

        await ExerciseXpAsync(window, tabs, field, token);

        await window.ById("theme-switch-button").ClickAsync(token);
        await RequireThemeAsync(window, "Windows 7", token);
        await RequireTextAsync(field, EditedText, token);
        await RequireFirstTabSliderInputAsync(window, token);
        await ExerciseWindows7Async(window, tabs, field, token);
    }

    private static async Task ExerciseXpAsync(GubbTestWindow window, GubbTestTabView tabs,
        GubbTestElement field, CancellationToken token)
    {
        await SelectPageAsync(tabs, 4, token);
        GubbTestElement button = window.ById("gallery-button");
        await window.ById("gallery-button-label").ExpectTextAsync("Action", token);
        await button.ClickAsync(token);
        await window.ById("gallery-button-label").ExpectTextAsync("Applied", token);

        GubbTestElement toggle = window.ById("gallery-toggle");
        if (await toggle.ReadCheckedStateAsync(token))
            throw new InvalidDataException("The Input-page ToggleButton should start unchecked before XP Blue coverage.");
        await toggle.ClickAsync(token);
        if (!await toggle.ReadCheckedStateAsync(token))
            throw new InvalidDataException("The XP Blue ToggleButton click did not commit its checked state.");

        await SelectPageAsync(tabs, 2, token);
        await SelectComboOptionAsync(window, "Vulkan", 2, token);

        await SelectPageAsync(tabs, 0, token);
        await RequireTextAsync(field, EditedText, token);
        await RequireHelpDismissalAsync(window, field, token);
        await RequireTextAsync(field, EditedText, token);
    }

    private static async Task ExerciseWindows7Async(GubbTestWindow window, GubbTestTabView tabs,
        GubbTestElement field, CancellationToken token)
    {
        await SelectPageAsync(tabs, 0, token);
        GubbTestTabActionSnapshot beforeNext = await tabs.ReadStateAsync(token);
        if (beforeNext.SelectedIndex != 0)
            throw new InvalidOperationException("The Windows 7 next-page Button check must start on the First page.");
        await window.ById("gallery-next-page").ClickAsync(token);
        GubbTestTabActionSnapshot afterNext = await tabs.ReadStateAsync(token);
        RequirePages(afterNext, 1);
        await SelectPageAsync(tabs, 4, token);

        GubbTestElement toggle = window.ById("gallery-toggle");
        if (!await toggle.ReadCheckedStateAsync(token))
            throw new InvalidDataException("The ToggleButton lost its XP Blue checked state across the theme change.");
        await toggle.ClickAsync(token);
        if (await toggle.ReadCheckedStateAsync(token))
            throw new InvalidDataException("The Windows 7 ToggleButton click did not clear its checked state.");

        await SelectPageAsync(tabs, 2, token);
        await SelectComboOptionAsync(window, "Wayland", 1, token);

        await SelectPageAsync(tabs, 0, token);
        await RequireTextAsync(field, EditedText, token);
        await RequireHelpDismissalAsync(window, field, token);
        await RequireTextAsync(field, EditedText, token);
    }

    private static async Task RequireFirstTabSliderInputAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement slider = window.ById("first-tab-slider");
        await slider.ClickAsync(token);
        GubbTestSliderState before = await slider.ReadSliderStateAsync(token);
        if (!before.Enabled || before.Minimum >= before.Maximum || before.Value < before.Minimum || before.Value > before.Maximum || !before.Focused)
            throw new InvalidDataException($"The First-page Slider did not receive its guarded focus click in a usable in-range state: {before}.");

        GubbTestKey direction = before.Value < before.Maximum ? GubbTestKey.Right : GubbTestKey.Left;
        await slider.PressSliderArrowAsync(direction, token);
        GubbTestSliderState after = await slider.ReadSliderStateAsync(token);
        bool movedInDirection = direction == GubbTestKey.Right ? after.Value > before.Value : after.Value < before.Value;
        if (!movedInDirection || after.Value < before.Minimum || after.Value > before.Maximum)
            throw new InvalidDataException($"The theme-specific Slider arrow did not commit an in-range value in the {direction} direction; before {before}, after {after}.");
    }

    private static async Task SelectComboOptionAsync(GubbTestWindow window, string option, int expectedIndex,
        CancellationToken token)
    {
        GubbTestComboBox combo = window.ById("gallery-choice").AsComboBox();
        await combo.OpenAsync(token);
        GubbTestComboBoxOption row = await combo.ReadOptionAsync(option, token);
        if (row.Index != expectedIndex)
            throw new InvalidDataException($"The exact '{option}' option resolved at index {row.Index}, expected {expectedIndex}.");
        GubbTestComboBoxActionResult action = await combo.ClickAsync(row, token);
        if (action is not { InputSent: true, Status: "clicked" })
            throw new InvalidOperationException($"The exact '{option}' ComboBox option did not receive its guarded click.");
        GubbTestComboBoxSelection selected = await combo.ReadSelectionAsync(token);
        if (selected.SelectedIndex != expectedIndex || selected.SelectedItem != option)
            throw new InvalidDataException($"Expected committed ComboBox choice '{option}' at index {expectedIndex}; observed '{selected.SelectedItem}' at {selected.SelectedIndex}.");
    }

    private static async Task RequireHelpDismissalAsync(GubbTestWindow window, GubbTestElement focusTarget,
        CancellationToken token)
    {
        await focusTarget.ClickAsync(token);
        await focusTarget.ExpectFocusedAsync(token);
        GubbTestElement header = window.ById("combined-help");
        GubbTestMenuSnapshot menu = await header.OpenMenuAsync(token);
        TestingMenuSnapshot observed = menu.ObservedMenu ??
            throw new InvalidOperationException("The registered Help header did not return an exact current menu identity.");
        string[] rootRows = menu.Rows.Where(row => row.Level == 0).OrderBy(row => row.Index)
            .Select(row => row.Label).ToArray();
        if (observed.HeaderId != "combined-help" || !rootRows.SequenceEqual(HelpRows) ||
            menu.Rows.Where(row => row.Level == 0).Any(row => !row.Enabled || row.Kind != "action"))
            throw new InvalidDataException("The registered Help menu did not expose its exact six enabled root actions in fixture order.");
        await header.DismissMenuAsync(token);
        await focusTarget.ExpectFocusedAsync(token);
    }

    private static async Task SelectPageAsync(GubbTestTabView tabs, int index, CancellationToken token)
    {
        GubbTestTabActionSnapshot state = await tabs.ReadStateAsync(token);
        RequireStructure(state);
        await tabs.SelectAsync(tabs.PageAt(state, index), token);
        RequirePages(await tabs.ReadStateAsync(token), index);
    }

    private static void RequirePages(GubbTestTabActionSnapshot state, int selectedIndex)
    {
        RequireStructure(state);
        if (state.SelectedIndex != selectedIndex)
            throw new InvalidOperationException($"Expected the exact twelve-page Combined Themes TabView with selected page {selectedIndex}.");
    }

    private static void RequireStructure(GubbTestTabActionSnapshot state)
    {
        if (!state.Pages.Select(page => page.Title).SequenceEqual(PageTitles) ||
            state.SelectedIndex is not { } selected || (uint)selected >= PageTitles.Length)
            throw new InvalidOperationException("Expected the exact twelve-page Combined Themes TabView in fixture order with a valid selected page.");
    }

    private static async Task RequireThemeAsync(GubbTestWindow window, string theme, CancellationToken token) =>
        await window.ById("combined-status").ExpectTextAsync(
            $"Theme: {theme}. Values, focus and editor undo history are retained.", token);

    private static async Task RequireTextAsync(GubbTestElement element, string expected, CancellationToken token)
    {
        GubbTestTextState state = await element.ReadTextStateAsync(token);
        if (state.Kind != "TextBox" || state.Text != expected || state.TextLength != expected.Length)
            throw new InvalidDataException($"Expected retained TextBox contents '{expected}', observed '{state.Text}'.");
    }
}
