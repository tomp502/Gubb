using Gubb.Testing;

internal static class CombinedGalleryCase
{
    private static readonly string[] PageTitles = ["First", "Second", "Controls", "Display", "Input", "Selection", "Pickers", "Calendar", "Layout", "Viewport", "Binding", "Starter"];

    private static readonly (string Id, string Kind)[][] PageElements =
    [
        [("first-tab-label", "Label"), ("first-tab-field", "TextBox"), ("first-tab-slider", "Slider")],
        [("second-tab-label", "Label"), ("second-tab-field", "TextBox"), ("second-tab-slider", "Slider")],
        [("gallery-readonly", "TextBox"), ("gallery-choice", "ComboBox"), ("gallery-tree", "TreeView"), ("gallery-grid", "DataGrid")],
        [("gallery-image", "Image"), ("gallery-progress", "ProgressBar"), ("gallery-chart", "BarChart"),
            ("gallery-rich-text", "RichTextView"), ("gallery-status", "StatusBar"), ("gallery-toolbar", "ToolBar")],
        [("gallery-button", "Button"), ("gallery-toggle", "ToggleButton"), ("gallery-check", "CheckBox"),
            ("gallery-radio", "RadioButton"), ("gallery-slider", "Slider"), ("gallery-number", "NumericUpDown"),
            ("gallery-domain", "DomainUpDown"), ("gallery-text-editor", "TextEditor"), ("gallery-button-label", "Label")],
        [("gallery-dropdown", "DropDownList"), ("gallery-list-box", "ListBox"), ("gallery-list-view", "ListView"),
            ("gallery-link", "LinkLabel")],
        [("gallery-date", "DatePicker"), ("gallery-time", "TimePicker"),
            ("gallery-colour-picker", "ColourPicker"), ("gallery-colour-field", "ColourField")],
        [("gallery-calendar", "Calendar")],
        [("gallery-group", "GroupBox"), ("gallery-expander", "Expander"), ("gallery-split", "SplitContainer")],
        [("gallery-property-grid", "PropertyGrid"), ("gallery-scroll", "ScrollPanel"), ("gallery-scroll-bar", "ScrollBar")],
        [("gallery-binding-text", "TextBox"), ("gallery-binding-check", "CheckBox"),
            ("gallery-binding-readout", "Label"), ("gallery-binding-update", "Button")],
        [("gallery-file-browser", "UiFileBrowser")]
    ];

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        int bindingPage = Array.IndexOf(PageTitles, "Binding");
        int starterPage = Array.IndexOf(PageTitles, "Starter");
        if (PageElements.Length != PageTitles.Length || bindingPage < 0 || starterPage != bindingPage + 1)
            throw new InvalidOperationException("The combined gallery page map is inconsistent.");

        GubbTestElement tabs = window.ById("combined-tabs");
        GubbTestTabState tabState = await tabs.ReadTabStateAsync(token);
        RequireTabs(tabState, 0);
        foreach ((string id, string kind) in PageElements[0])
            await RequireElementAsync(window.ById(id), id, kind, token);

        for (int page = 1; page < bindingPage; page++)
        {
            await window.ById("gallery-next-page").ClickAsync(token);
            tabState = await tabs.ReadTabStateAsync(token);
            RequireTabs(tabState, page);
            foreach ((string id, string kind) in PageElements[page])
                await RequireElementAsync(window.ById(id), id, kind, token);
            if (page == 4)
            {
                await window.ById("gallery-button-label").ExpectTextAsync("Action", token);
                await window.ById("gallery-button").ClickAsync(token);
                await window.ById("gallery-button-label").ExpectTextAsync("Applied", token);
            }
            if (page == 2)
            {
                await RequireGalleryGridAsync(window, token);
            }
            if (page == 3)
            {
                int progress = await window.ById("gallery-progress").ReadProgressBarValueAsync(token);
                if (progress != 64)
                    throw new InvalidOperationException($"Expected gallery ProgressBar value 64, observed {progress}.");
            }
            if (page == 4)
            {
                await RequireInputControlReadbacksAsync(window, token);
                await SpinnerValueCase.RunInputPageAsync(window, token);
            }
            if (page == 5)
            {
                await window.ById("gallery-link").ClickAsync(token);
                await window.ById("combined-status").ExpectTextAsync("Gallery LinkLabel activated.", token);
            }
            if (page == 8)
            {
                await RequireGalleryExpanderAsync(window, token);
                GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
                if (geometry.Host == "Win32")
                    await RequireGallerySplitAsync(window, token);
            }
        }

        await window.ById("gallery-next-page").ClickAsync(token);
        tabState = await tabs.ReadTabStateAsync(token);
        RequireTabs(tabState, bindingPage);
        foreach ((string id, string kind) in PageElements[bindingPage])
            await RequireElementAsync(window.ById(id), id, kind, token);

        GubbTestElement text = window.ById("gallery-binding-text");
        GubbTestElement check = window.ById("gallery-binding-check");
        GubbTestElement readout = window.ById("gallery-binding-readout");
        GubbTestElement update = window.ById("gallery-binding-update");
        await RequireTextBoxAsync(text, "Original", token);
        await readout.ExpectTextAsync("Original | Off", token);

        await update.ClickAsync(token);
        await RequireTextBoxAsync(text, "From model", token);
        await readout.ExpectTextAsync("From model | On", token);

        await window.ById("theme-switch-button").ClickAsync(token);
        await window.ById("combined-status").ExpectTextAsync(
            "Theme: WinForms Dark. Values, focus and editor undo history are retained.", token);
        tabState = await tabs.ReadTabStateAsync(token);
        RequireTabs(tabState, bindingPage);
        await RequireTextBoxAsync(text, "From model", token);
        await readout.ExpectTextAsync("From model | On", token);

        await text.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await text.TypeTextAsync("Edited", token);
        await RequireTextBoxAsync(text, "Edited", token);
        await check.ClickAsync(token);
        await readout.ExpectTextAsync("Edited | Off", token);

        await window.ById("gallery-next-page").ClickAsync(token);
        tabState = await tabs.ReadTabStateAsync(token);
        RequireTabs(tabState, starterPage);
        foreach ((string id, string kind) in PageElements[starterPage])
            await RequireElementAsync(window.ById(id), id, kind, token);

        await window.ById("gallery-next-page").ClickAsync(token);
        tabState = await tabs.ReadTabStateAsync(token);
        RequireTabs(tabState, 0);
        foreach ((string id, string kind) in PageElements[0])
            await RequireElementAsync(window.ById(id), id, kind, token);
    }

    private static async Task RequireGalleryGridAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestDataGrid grid = window.DataGrid("gallery-grid");
        GubbTestDataGridState state = await grid.ReadStateAsync(
            [new GubbTestDataGridCellAddress(0, 0), new GubbTestDataGridCellAddress(0, 1),
             new GubbTestDataGridCellAddress(1, 0), new GubbTestDataGridCellAddress(1, 1)], token);
        string[] headers = state.Headers.OrderBy(header => header.Index).Select(header => header.Header).ToArray();
        string[] cells = state.Cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column)
            .Select(cell => cell.CommittedText).ToArray();
        if (!state.Visible || state.RowCount != 2 || !headers.SequenceEqual(["Name", "State"]) ||
            !cells.SequenceEqual(["Window", "Ready", "Renderer", "Draft"]))
            throw new InvalidOperationException("Expected the visible 2×2 catalogue grid with Name/State columns and Window/Ready, Renderer/Draft rows.");
    }

    private static async Task RequireInputControlReadbacksAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement toggle = window.ById("gallery-toggle");
        GubbTestElement check = window.ById("gallery-check");
        GubbTestElement radio = window.ById("gallery-radio");
        GubbTestElement alternateRadio = window.ById("gallery-radio-alternate");
        if (await toggle.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("Expected the gallery ToggleButton to start unchecked.");
        if (!await check.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("Expected the gallery CheckBox to start checked.");
        if (!await radio.ReadCheckedStateAsync(token) || await alternateRadio.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("Expected the first gallery radio-group member selected and the alternate member clear.");

        await toggle.ClickAsync(token);
        if (!await toggle.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("Expected clicking the gallery ToggleButton to check it.");
        await check.ClickAsync(token);
        if (await check.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("Expected clicking the gallery CheckBox to clear it.");
        await alternateRadio.ClickAsync(token);
        if (await radio.ReadCheckedStateAsync(token) || !await alternateRadio.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("Expected clicking the alternate gallery radio member to transfer group selection.");
    }

    private static async Task RequireGalleryExpanderAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement header = window.ById("gallery-expander-header");
        GubbTestElement content = window.ById("gallery-expander-label");
        await RequireElementAsync(header, "gallery-expander-header", "Button", token);
        await RequireElementAsync(content, "gallery-expander-label", "Label", token);
        await header.ClickAsync(token);
        await content.ExpectStateAsync(new GubbTestControlStateExpectation(Visible: false), token);
        GubbTestElementObservation collapsed = await content.ObserveForCaseAsync(token);
        if (collapsed.Visible)
            throw new InvalidOperationException("Expected the gallery Expander's scoped content to be hidden after collapsing.");
        await header.ClickAsync(token);
        await content.ExpectStateAsync(new GubbTestControlStateExpectation(Visible: true), token);
        await RequireElementAsync(content, "gallery-expander-label", "Label", token);
    }

    private static async Task RequireGallerySplitAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement element = window.ById("gallery-split");
        GubbTestSplitContainerState before = await element.ReadSplitContainerStateAsync(token);
        if (before.Orientation != "left-right" || before.FirstSize <= 0 || before.SecondSize <= 0 ||
            before.DividerAttachment <= 0 || before.FirstPaneAttachment <= 0 || before.SecondPaneAttachment <= 0 ||
            before.CaptureActive || before.DividerClipBounds.Width <= 0 || before.DividerClipBounds.Height <= 0)
            throw new InvalidOperationException("Expected the current gallery SplitContainer to expose committed left-right panes, divider geometry and no active capture.");
        double maximum = before.Bounds.Width - before.DividerThickness - before.MinimumSecondSize;
        double target = Math.Min(maximum, Math.Max(before.MinimumFirstSize, before.FirstSize + 24));
        if (target <= before.FirstSize)
            throw new InvalidOperationException("The visible gallery SplitContainer has no admitted first-pane resize range.");
        GubbTestSplitContainerState after = await element.ResizeSplitContainerDividerToAsync(target, token);
        if (after.Orientation != before.Orientation || after.DividerIdentity != before.DividerIdentity ||
            after.DividerAttachment != before.DividerAttachment || after.FirstPaneIdentity != before.FirstPaneIdentity ||
            after.FirstPaneAttachment != before.FirstPaneAttachment || after.SecondPaneIdentity != before.SecondPaneIdentity ||
            after.SecondPaneAttachment != before.SecondPaneAttachment || Math.Abs(after.FirstSize - target) > 1 ||
            after.SecondSize >= before.SecondSize || after.CaptureActive)
            throw new InvalidOperationException("The exact gallery SplitContainer did not retain its pane identities and requested divider size after release.");
    }

    private static async Task RequireElementAsync(GubbTestElement element, string id, string expectedKind, CancellationToken token)
    {
        GubbTestElementObservation observed = await element.ObserveForCaseAsync(token);
        if (observed.Kind != expectedKind || !observed.Visible)
            throw new InvalidOperationException($"Element '{id}': expected a visible {expectedKind}, observed {observed.Kind} (visible={observed.Visible}).");
        if (observed.Width is double width && width <= 0 || observed.Height is double height && height <= 0)
            throw new InvalidOperationException($"Element '{id}': expected positive visible bounds for {expectedKind}.");
    }

    private static async Task RequireTextBoxAsync(GubbTestElement element, string expected, CancellationToken token)
    {
        GubbTestTextState state = await element.ReadTextStateAsync(token);
        if (state.Kind != "TextBox" || state.Text != expected || state.TextLength != expected.Length)
            throw new InvalidOperationException($"Expected TextBox contents '{expected}', observed '{state.Text}'.");
    }

    private static void RequireTabs(GubbTestTabState state, int selectedIndex)
    {
        if (state.SelectedIndex != selectedIndex || !state.Pages.Select(page => page.Title).SequenceEqual(PageTitles))
            throw new InvalidOperationException($"Expected the combined gallery pages in fixture order with selected index {selectedIndex}.");
    }
}
