using Gubb.Testing;

internal static class TabsThemesCase
{
    private static readonly string[] PageTitles =
    [
        "General preferences",
        "Build configuration",
        "Source control history",
        "Editor and formatting",
        "Keyboard shortcuts",
        "Application appearance",
        "Files and directories",
        "Diagnostics and logging"
    ];

    private const string EditedValue = "Latin entry";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement tabs = window.ById("tabs-theme-view");
        GubbTestElement firstField = window.ById("tabs-general-preferences-field");

        GubbTestTabState state = await tabs.ReadTabStateAsync(token);
        RequireTabs(state, 0);
        await RequireTextAsync(firstField, "First page: type here", token);
        await window.ById("tabs-theme-state").ExpectTextAsync("WinForms Light", token);

        await firstField.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await firstField.TypeTextAsync(EditedValue, token);
        await RequireTextAsync(firstField, EditedValue, token);

        await window.ById("tabs-select-other-page").ClickAsync(token);
        state = await tabs.ReadTabStateAsync(token);
        RequireTabs(state, 1);
        await RequireTextAsync(window.ById("tabs-build-configuration-field"), "Second page: type here", token);

        for (int step = 0; step < PageTitles.Length - 1; step++)
            await window.ById("tabs-select-other-page").ClickAsync(token);

        state = await tabs.ReadTabStateAsync(token);
        RequireTabs(state, 0);
        await RequireTextAsync(firstField, EditedValue, token);

        await window.ById("tabs-theme-cycle").ClickAsync(token);
        await window.ById("tabs-theme-state").ExpectTextAsync("Windows XP Blue", token);
        state = await tabs.ReadTabStateAsync(token);
        RequireTabs(state, 0);
        await RequireTextAsync(firstField, EditedValue, token);
    }

    private static async Task RequireTextAsync(GubbTestElement element, string expected, CancellationToken token)
    {
        GubbTestTextState state = await element.ReadTextStateAsync(token);
        if (state.Kind != "TextBox" || state.Text != expected || state.TextLength != expected.Length)
            throw new InvalidOperationException($"Expected TextBox contents '{expected}', observed '{state.Text}'.");
    }

    private static void RequireTabs(GubbTestTabState state, int selectedIndex)
    {
        if (state.SelectedIndex != selectedIndex || !state.Pages.Select(page => page.Title).SequenceEqual(PageTitles))
            throw new InvalidOperationException($"Expected {PageTitles.Length} Tabs pages with selected index {selectedIndex} in fixture order.");
    }
}
