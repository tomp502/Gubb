using Gubb.Testing;

internal static class CombinedGalleryCase
{
    private static readonly string[] Categories =
        ["essentials", "text", "data", "pickers", "layout", "display", "binding", "files"];

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestTabView tabs = window.ById("combined-tabs").AsTabView();
        string[] tabTitles = ["First", "Second"];

        await RequireCategoryAsync(window, "essentials", token);
        await RequireElementAsync(window.ById("gallery-button"), "gallery-button", "Button", token);
        await window.ById("gallery-button-label").ExpectTextAsync("Action", token);
        await window.ById("gallery-button").ClickAsync(token);
        await window.ById("gallery-button-label").ExpectTextAsync("Applied", token);
        await RequireInputControlReadbacksAsync(window, token);
        await SpinnerValueCase.RunInputPageAsync(window, token);
        await SelectComboOptionAsync(window, "Vulkan", 2, token);
        await RequireElementAsync(window.ById("gallery-slider"), "gallery-slider", "Slider", token);
        await RequireElementAsync(window.ById("gallery-dropdown"), "gallery-dropdown", "DropDownList", token);
        await RequireElementAsync(window.ById("gallery-number"), "gallery-number", "NumericUpDown", token);
        await RequireElementAsync(window.ById("gallery-domain"), "gallery-domain", "DomainUpDown", token);
        await VisitCategoryAsync(window, "text", token,
            ("combined-field", "TextBox"), ("gallery-readonly", "TextBox"), ("main_editor", "TextEditor"),
            ("gallery-text-editor", "TextEditor"));
        GubbTestElement sampleField = window.ById("combined-field");
        await sampleField.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await sampleField.TypeTextAsync("Category state is retained", token);
        await RequireTextBoxAsync(sampleField, "Category state is retained", token);

        await VisitCategoryAsync(window, "data", token,
            ("gallery-tree", "TreeView"), ("gallery-list-box", "ListBox"), ("gallery-list-view", "ListView"), ("gallery-grid", "DataGrid"));
        await RequireGalleryGridAsync(window, token);
        await VisitCategoryAsync(window, "text", token, ("combined-field", "TextBox"));
        await RequireTextBoxAsync(sampleField, "Category state is retained", token);

        await VisitCategoryAsync(window, "pickers", token,
            ("gallery-date", "DatePicker"), ("gallery-time", "TimePicker"), ("gallery-colour-picker", "ColourPicker"),
            ("gallery-colour-field", "ColourField"), ("gallery-calendar", "Calendar"));

        await VisitCategoryAsync(window, "layout", token,
            ("combined-tabs", "TabView"), ("gallery-group", "GroupBox"), ("gallery-expander-header", "Button"),
            ("gallery-split", "SplitContainer"), ("gallery-property-grid", "PropertyGrid"),
            ("gallery-scroll", "ScrollPanel"), ("gallery-scroll-bar", "ScrollBar"));
        await RequireTwoPageTabsAsync(tabs, tabTitles, token);
        await EditAndRetainTabValuesAsync(window, tabs, tabTitles, token);
        await RequireGalleryExpanderAsync(window, token);
        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
        if (geometry.Host == "Win32") await RequireGallerySplitAsync(window, token);

        await VisitCategoryAsync(window, "display", token,
            ("gallery-image", "Image"), ("gallery-progress", "ProgressBar"), ("gallery-chart", "BarChart"),
            ("gallery-rich-text", "RichTextView"), ("gallery-status", "StatusBar"), ("gallery-toolbar", "ToolBar"));
        int progress = await window.ById("gallery-progress").ReadProgressBarValueAsync(token);
        if (progress != 64) throw new InvalidOperationException($"Expected gallery ProgressBar value 64, observed {progress}.");

        await VisitCategoryAsync(window, "binding", token,
            ("gallery-binding-text", "TextBox"), ("gallery-binding-check", "CheckBox"),
            ("gallery-binding-readout", "Label"), ("gallery-binding-update", "Button"));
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
        await RequireTextBoxAsync(text, "From model", token);
        await readout.ExpectTextAsync("From model | On", token);
        await RequireCategoryAsync(window, "layout", token);
        GubbTestTabActionSnapshot themeTabState = await tabs.ReadStateAsync(token);
        await tabs.SelectAsync(tabs.PageAt(themeTabState, 1), token);
        await RequireTextBoxAsync(window.ById("second-tab-field"), "Second retained edit", token);
        themeTabState = await tabs.ReadStateAsync(token);
        await tabs.SelectAsync(tabs.PageAt(themeTabState, 0), token);
        await RequireTextBoxAsync(window.ById("first-tab-field"), "First retained edit", token);
        await RequireCategoryAsync(window, "binding", token);
        await text.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await text.TypeTextAsync("Edited", token);
        await RequireTextBoxAsync(text, "Edited", token);
        await check.ClickAsync(token);
        await readout.ExpectTextAsync("Edited | Off", token);

        await VisitCategoryAsync(window, "files", token,
            ("gallery-file-browser", "UiFileBrowser"), ("gallery-file-browser-label", "Label"));
        await VisitCategoryAsync(window, "display", token, ("gallery-link", "LinkLabel"));
        await window.ById("gallery-link").ClickAsync(token);
        await window.ById("combined-status").ExpectTextAsync("Gallery LinkLabel activated.", token);

        await RequireCategoryAsync(window, "essentials", token);
        await RequireElementAsync(window.ById("gallery-button"), "gallery-button", "Button", token);
    }

    private static async Task VisitCategoryAsync(GubbTestWindow window, string category, CancellationToken token,
        params (string Id, string Kind)[] elements)
    {
        await RequireCategoryAsync(window, category, token);
        foreach ((string id, string kind) in elements)
            await RequireElementAsync(window.ById(id), id, kind, token);
    }

    private static async Task RequireCategoryAsync(GubbTestWindow window, string selected, CancellationToken token)
    {
        await window.ById($"gallery-nav-{selected}").ClickAsync(token);
        foreach (string category in Categories)
        {
            GubbTestElementObservation page = await window.ById($"gallery-page-{category}").ObserveForCaseAsync(token);
            if (page.Visible != (category == selected))
                throw new InvalidOperationException($"Selecting '{selected}' must show only gallery-page-{selected}; gallery-page-{category} visible={page.Visible}.");
        }
    }

    private static async Task RequireTwoPageTabsAsync(GubbTestTabView tabs, string[] titles, CancellationToken token)
    {
        GubbTestTabActionSnapshot state = await tabs.ReadStateAsync(token);
        if (state.Pages.Select(page => page.Title).SequenceEqual(titles) is false || state.SelectedIndex != 0)
            throw new InvalidOperationException("Expected the Layout sample to retain exactly the First and Second TabView pages, initially selecting First.");
    }

    private static async Task EditAndRetainTabValuesAsync(GubbTestWindow window, GubbTestTabView tabs,
        string[] titles, CancellationToken token)
    {
        GubbTestElement firstField = window.ById("first-tab-field");
        GubbTestElement firstSlider = window.ById("first-tab-slider");
        await firstField.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await firstField.TypeTextAsync("First retained edit", token);
        await firstSlider.ClickAsync(token);
        GubbTestSliderState before = await firstSlider.ReadSliderStateAsync(token);
        await firstSlider.PressSliderArrowAsync(before.Value < before.Maximum ? GubbTestKey.Right : GubbTestKey.Left, token);
        GubbTestSliderState firstAfter = await firstSlider.ReadSliderStateAsync(token);
        if (firstAfter.Value == before.Value)
            throw new InvalidOperationException("The First tab Slider action did not change its value.");

        GubbTestTabActionSnapshot state = await tabs.ReadStateAsync(token);
        await tabs.SelectAsync(tabs.PageAt(state, 1), token);
        state = await tabs.ReadStateAsync(token);
        if (state.SelectedIndex != 1 || !state.Pages.Select(page => page.Title).SequenceEqual(titles))
            throw new InvalidOperationException("The real TabView header did not select the Second page.");
        await RequireTextBoxAsync(window.ById("second-tab-field"), "Second tab: editable", token);
        GubbTestElement secondField = window.ById("second-tab-field");
        await secondField.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await secondField.TypeTextAsync("Second retained edit", token);
        state = await tabs.ReadStateAsync(token);
        if (state.SelectedIndex != 1)
            throw new InvalidOperationException("The Second page was not selected while its edited field was observed.");
        await RequireTextBoxAsync(secondField, "Second retained edit", token);
        await tabs.SelectAsync(tabs.PageAt(state, 0), token);
        state = await tabs.ReadStateAsync(token);
        if (state.SelectedIndex != 0 || !state.Pages.Select(page => page.Title).SequenceEqual(titles))
            throw new InvalidOperationException("The First/Second TabView structure changed while switching tabs.");
        await RequireTextBoxAsync(firstField, "First retained edit", token);
        GubbTestSliderState firstReturned = await firstSlider.ReadSliderStateAsync(token);
        if (firstReturned.Value != firstAfter.Value)
            throw new InvalidOperationException("The First tab Slider value changed while visiting Second.");
    }

    private static async Task SelectComboOptionAsync(GubbTestWindow window, string option, int expectedIndex, CancellationToken token)
    {
        GubbTestComboBox combo = window.ById("gallery-choice").AsComboBox();
        await combo.OpenAsync(token);
        GubbTestComboBoxOption row = await combo.ReadOptionAsync(option, token);
        if (row.Index != expectedIndex) throw new InvalidOperationException($"Expected '{option}' at option index {expectedIndex}, observed {row.Index}.");
        GubbTestComboBoxActionResult action = await combo.ClickAsync(row, token);
        GubbTestComboBoxSelection selection = await combo.ReadSelectionAsync(token);
        if (action is not { InputSent: true, Status: "clicked" } || selection.SelectedIndex != expectedIndex || selection.SelectedItem != option)
            throw new InvalidOperationException($"The exact '{option}' ComboBox option did not commit at index {expectedIndex}.");
    }

    private static async Task RequireGalleryGridAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestDataGrid grid = window.DataGrid("gallery-grid");
        GubbTestDataGridState state = await grid.ReadStateAsync(
            [new(0, 0), new(0, 1), new(1, 0), new(1, 1), new(2, 0), new(2, 1)], token);
        string[] headers = state.Headers.OrderBy(header => header.Index).Select(header => header.Header).ToArray();
        string[] cells = state.Cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column).Select(cell => cell.CommittedText).ToArray();
        if (!state.Visible || state.RowCount != 3 || !headers.SequenceEqual(["Work item", "State"]) ||
            !cells.SequenceEqual(["Window", "Ready", "Renderer", "Draft", "Input", "Review"]))
            throw new InvalidOperationException("Expected the visible three-row Work item/State grid with its committed sample values.");
    }

    private static async Task RequireInputControlReadbacksAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement toggle = window.ById("gallery-toggle");
        GubbTestElement check = window.ById("gallery-check");
        GubbTestElement radio = window.ById("gallery-radio");
        GubbTestElement alternateRadio = window.ById("gallery-radio-alternate");
        if (await toggle.ReadCheckedStateAsync(token) || !await check.ReadCheckedStateAsync(token) ||
            !await radio.ReadCheckedStateAsync(token) || await alternateRadio.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("The Essentials toggle, check and radio controls did not start in their authored states.");
        await toggle.ClickAsync(token);
        await check.ClickAsync(token);
        await alternateRadio.ClickAsync(token);
        if (!await toggle.ReadCheckedStateAsync(token) || await check.ReadCheckedStateAsync(token) ||
            await radio.ReadCheckedStateAsync(token) || !await alternateRadio.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("The Essentials toggle/check/radio actions did not commit their expected states.");
    }

    private static async Task RequireGalleryExpanderAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement header = window.ById("gallery-expander-header");
        GubbTestElement content = window.ById("gallery-expander-label");
        await RequireElementAsync(header, "gallery-expander-header", "Button", token);
        await RequireElementAsync(content, "gallery-expander-label", "Label", token);
        await header.ClickAsync(token);
        await content.ExpectStateAsync(new(Visible: false), token);
        GubbTestElementObservation collapsed = await content.ObserveForCaseAsync(token);
        if (collapsed.Visible)
            throw new InvalidOperationException("Expected the Layout Expander content to be hidden after collapse.");
        await header.ClickAsync(token);
        await content.ExpectStateAsync(new(Visible: true), token);
        await RequireElementAsync(content, "gallery-expander-label", "Label", token);
    }

    private static async Task RequireGallerySplitAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement element = window.ById("gallery-split");
        GubbTestSplitContainerState before = await element.ReadSplitContainerStateAsync(token);
        if (before.Orientation != "left-right" || before.FirstSize <= 0 || before.SecondSize <= 0 ||
            before.DividerAttachment <= 0 || before.FirstPaneAttachment <= 0 || before.SecondPaneAttachment <= 0 ||
            before.CaptureActive || before.DividerClipBounds.Width <= 0 || before.DividerClipBounds.Height <= 0)
            throw new InvalidOperationException("Expected the current Layout SplitContainer to expose committed panes, divider geometry and no active capture.");
        double maximum = before.Bounds.Width - before.DividerThickness - before.MinimumSecondSize;
        double target = Math.Min(maximum, Math.Max(before.MinimumFirstSize, before.FirstSize + 24));
        if (target <= before.FirstSize) throw new InvalidOperationException("The Layout SplitContainer has no admitted first-pane resize range.");
        GubbTestSplitContainerState after = await element.ResizeSplitContainerDividerToAsync(target, token);
        if (after.Orientation != before.Orientation || after.DividerIdentity != before.DividerIdentity ||
            after.DividerAttachment != before.DividerAttachment || after.FirstPaneIdentity != before.FirstPaneIdentity ||
            after.FirstPaneAttachment != before.FirstPaneAttachment || after.SecondPaneIdentity != before.SecondPaneIdentity ||
            after.SecondPaneAttachment != before.SecondPaneAttachment || Math.Abs(after.FirstSize - target) > 1 ||
            after.SecondSize >= before.SecondSize || after.CaptureActive)
            throw new InvalidOperationException("The exact Layout SplitContainer did not retain pane identities and requested divider size after release.");
    }

    private static async Task RequireElementAsync(GubbTestElement element, string id, string expectedKind, CancellationToken token)
    {
        GubbTestElementObservation observed = await element.ObserveForCaseAsync(token);
        if (observed.Kind != expectedKind || !observed.Visible || observed.Width is <= 0 || observed.Height is <= 0)
            throw new InvalidOperationException($"Element '{id}': expected a visible {expectedKind} with positive bounds, observed {observed}.");
    }

    private static async Task RequireTextBoxAsync(GubbTestElement element, string expected, CancellationToken token)
    {
        GubbTestTextState state = await element.ReadTextStateAsync(token);
        if (state.Kind != "TextBox" || state.Text != expected || state.TextLength != expected.Length)
            throw new InvalidOperationException($"Expected TextBox contents '{expected}', observed '{state.Text}'.");
    }
}
