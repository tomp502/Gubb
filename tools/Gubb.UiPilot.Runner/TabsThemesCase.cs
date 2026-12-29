using Gubb.UiPilot;

internal static class TabsThemesCase
{
    private const string StaleCloseError = "structure-changed No native click was inserted.";
    private static readonly (string Id, string Title)[] PageEntries =
    [
        ("tabs-general-preferences", "General preferences"),
        ("tabs-build-configuration", "Build configuration"),
        ("tabs-source-control-history-page", "Source control history"),
        ("tabs-editor-formatting-page", "Editor and formatting"),
        ("tabs-keyboard-shortcuts-page", "Keyboard shortcuts"),
        ("tabs-application-appearance-page", "Application appearance"),
        ("tabs-files-and-directories-page", "Files and directories"),
        ("tabs-diagnostics-and-logging-page", "Diagnostics and logging")
    ];
    private static readonly string[] PageTitles = PageEntries.Select(page => page.Title).ToArray();

    private const string EditedValue = "Latin entry";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement tabs = window.ById("tabs-theme-view");
        GubbTestElement firstField = window.ById("tabs-general-preferences-field");

        GubbTestTabState state = await tabs.ReadTabStateAsync(token);
        RequireTabs(state, 0);
        await RequireTextAsync(firstField, "First page: type here", token);
        await window.ById("tabs-theme-state").ExpectTextAsync("Gubb Light", token);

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
        await window.ById("tabs-theme-state").ExpectTextAsync("Gubb Dark", token);
        state = await tabs.ReadTabStateAsync(token);
        RequireTabs(state, 0);
        await RequireTextAsync(firstField, EditedValue, token);

        GubbTestTabView actionableTabs = tabs.AsTabView();
        GubbTestTabActionSnapshot actionState = await actionableTabs.ReadStateAsync(token);
        await actionableTabs.SelectAsync(actionableTabs.PageAt(actionState, 0), token);
        await RequireSelectedHeaderAsync(actionableTabs, 0, token);

        for (int selectedIndex = 1; selectedIndex < PageTitles.Length; selectedIndex++)
        {
            await window.PressAsync(GubbTestKey.Right, token);
            await RequireSelectedHeaderAsync(actionableTabs, selectedIndex, token);
        }

        await window.PressAsync(GubbTestKey.Left, token);
        await RequireSelectedHeaderAsync(actionableTabs, PageTitles.Length - 2, token);
    }

    internal static async Task<GubbTestReceipt> RunCloseAsync(string executable, CancellationToken token)
    {
        string marker = Guid.NewGuid().ToString("N");
        string? reachedFinalRefusal = null;
        var options = new GubbTestOptions { Arguments = ["--tabs-themes"], AllowInitialCaptionClick = true };

        _ = await GubbTest.RunAsync(executable, ExerciseCloseToEmptyAsync, options, token);

        try
        {
            _ = await GubbTest.RunAsync(executable,
                (app, cancellation) => ExerciseStaleCloseAsync(app, cancellation, () => reachedFinalRefusal = marker),
                options, token);
            throw new InvalidOperationException("Closing the retired TabView page unexpectedly succeeded.");
        }
        catch (InvalidOperationException error) when (GubbTest.GetReceipt(error) is { } receipt)
        {
            if (!IsExpectedStaleClose(receipt, reachedFinalRefusal == marker, error)) throw;
            return receipt;
        }
    }

    private static async Task ExerciseCloseToEmptyAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement tabsElement = window.ById("tabs-theme-view");
        GubbTestTabView tabs = tabsElement.AsTabView();
        GubbTestElement firstField = window.ById("tabs-general-preferences-field");
        (string Id, string Title)[] pages = PageEntries;

        GubbTestTabActionSnapshot initial = await tabs.ReadStateAsync(token);
        RequireClosePages(initial, pages, 0, "initial tabs");
        await RequirePageActionsEnabledAsync(window, true, token);
        await RequireTextAsync(firstField, "First page: type here", token);
        await window.ById("tabs-theme-state").ExpectTextAsync("Gubb Light", token);
        await firstField.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await firstField.TypeTextAsync(EditedValue, token);
        await RequireTextAsync(firstField, EditedValue, token);

        GubbTestTabActionSnapshot beforeInactiveClose = await tabs.ReadStateAsync(token);
        RequireClosePages(beforeInactiveClose, pages, 0, "pre-inactive close");
        GubbTestTabPageLocator removedSecond = tabs.PageAt(beforeInactiveClose, 1);
        await tabs.RequestCloseAsync(removedSecond, token);
        pages = pages.Where(page => page.Id != "tabs-build-configuration").ToArray();
        GubbTestTabActionSnapshot afterInactiveClose = await tabs.ReadStateAsync(token);
        RequireClosePages(afterInactiveClose, pages, 0, "inactive second-page close");
        await RequirePageActionsEnabledAsync(window, pages.Length >= 2, token);
        await RequireTextAsync(firstField, EditedValue, token);

        while (pages.Length > 0)
        {
            GubbTestTabActionSnapshot beforeClose = await tabs.ReadStateAsync(token);
            RequireClosePages(beforeClose, pages, 0, "selected-page close setup");
            GubbTestTabPageLocator selectedPage = tabs.PageAt(beforeClose, 0);
            await tabs.RequestCloseAsync(selectedPage, token);
            pages = pages[1..];
            GubbTestTabActionSnapshot afterClose = await tabs.ReadStateAsync(token);
            RequireClosePages(afterClose, pages, pages.Length == 0 ? null : 0, "selected-page close");
            await RequirePageActionsEnabledAsync(window, pages.Length >= 2, token);
        }
    }

    private static async Task ExerciseStaleCloseAsync(GubbTestApp app, CancellationToken token,
        Action markFinalRefusal)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestTabView tabs = window.ById("tabs-theme-view").AsTabView();

        GubbTestTabActionSnapshot initial = await tabs.ReadStateAsync(token);
        RequireClosePages(initial, PageEntries, 0, "initial stale-close tabs");
        GubbTestTabPageLocator removedSecond = tabs.PageAt(initial, 1);
        await tabs.RequestCloseAsync(removedSecond, token);

        // The old index still resolves to a live page, so an index-only lookup would close the wrong one.
        var pages = PageEntries.Where(page => page.Id != "tabs-build-configuration").ToArray();
        GubbTestTabActionSnapshot afterInactiveClose = await tabs.ReadStateAsync(token);
        RequireClosePages(afterInactiveClose, pages, 0, "inactive second-page close");

        // A refused action terminates the driver session, so check this saved locator last.
        markFinalRefusal();
        await tabs.RequestCloseAsync(removedSecond, token);
    }

    private static async Task RequirePageActionsEnabledAsync(GubbTestWindow window, bool expected, CancellationToken token)
    {
        foreach (string id in new[] { "tabs-select-other-page", "tabs-set-header-override", "tabs-clear-header-override" })
        {
            GubbTestControlState state = await window.ById(id).ReadStateAsync(token);
            if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "Button" || state.Enabled != expected)
                throw new InvalidOperationException(
                    $"Tab action '{id}' should be {(expected ? "enabled" : "disabled")} for the current page count; observed {state}.");
        }
    }

    private static bool IsExpectedStaleClose(GubbTestReceipt receipt, bool reachedFinalRefusal, Exception error)
    {
        GubbTestStep? finalStep = receipt.Steps.LastOrDefault();
        return reachedFinalRefusal && receipt.Outcome == "failed" && receipt.Phase == "script" &&
            string.Equals(receipt.Error, StaleCloseError, StringComparison.Ordinal) && error.Message == StaleCloseError &&
            finalStep is
            {
                Action: "TabView close",
                Locator: "tabs-theme-view",
                Status: "ok",
                Error: StaleCloseError,
                AttemptedInputEvents: 0,
                InsertedInputEvents: 0
            } && receipt.CloseRequested && !receipt.ForcedTermination && receipt.ChildExitCode == 0 &&
            receipt.CleanupErrors.Count == 0;
    }

    private static void RequireClosePages(GubbTestTabActionSnapshot state, (string Id, string Title)[] expected,
        int? selectedIndex, string phase)
    {
        if (state.SelectedIndex != selectedIndex || state.Pages.Count != expected.Length)
            throw new InvalidDataException($"The TabView {phase} did not retain the exact expected page IDs, titles and selected page.");
        for (int index = 0; index < expected.Length; index++)
            if (state.Pages[index].Index != index ||
                !string.Equals(state.Pages[index].Id, expected[index].Id, StringComparison.Ordinal) ||
                !string.Equals(state.Pages[index].Title, expected[index].Title, StringComparison.Ordinal))
                throw new InvalidDataException($"The TabView {phase} did not retain the exact expected page IDs, titles and order.");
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

    private static async Task RequireSelectedHeaderAsync(GubbTestTabView tabs, int selectedIndex, CancellationToken token)
    {
        GubbTestTabActionSnapshot state = await tabs.ReadStateAsync(token);
        if (state.SelectedIndex != selectedIndex)
            throw new InvalidOperationException($"Expected tab {selectedIndex}, observed {state.SelectedIndex}.");

        GubbTestTabActionPage page = state.Pages[selectedIndex];
        if (page.Title != PageTitles[selectedIndex] || !page.HeaderActionable)
            throw new InvalidOperationException(
                $"Expected a visible, actionable '{PageTitles[selectedIndex]}' header, observed '{page.Title}' with HeaderActionable={page.HeaderActionable}.");
    }
}
