using Gubb.UiPilot;

internal static class CombinedGalleryCase
{
    private const string CombinedFieldText = "This ordinary text stays intact when changing tabs and themes.";

    private sealed record ControlEntry(string Key, string Group, string Name);

    private static readonly ControlEntry[] Controls =
    [
        new("button", "Basics", "Button"), new("toggle-button", "Basics", "ToggleButton"),
        new("check-box", "Basics", "CheckBox"), new("radio-button", "Basics", "RadioButton"),
        new("label", "Basics", "Label"), new("text-box", "Text", "TextBox"),
        new("text-editor", "Text", "TextEditor"), new("slider", "Input", "Slider"),
        new("rating", "Input", "Rating"), new("range-slider", "Input", "RangeSlider"),
        new("split-button", "Basics", "SplitButton"), new("segmented-choice", "Basics", "Segmented choice"),
        new("numeric-up-down", "Input", "NumericUpDown"), new("domain-up-down", "Input", "DomainUpDown"),
        new("combo-box", "Input", "ComboBox"), new("drop-down-list", "Input", "DropDownList"),
        new("tree-view", "Collections", "TreeView"), new("list-box", "Collections", "ListBox"),
        new("list-view", "Collections", "ListView"), new("data-grid", "Collections", "DataGrid"),
        new("date-picker", "Date & colour", "DatePicker"), new("calendar", "Date & colour", "Calendar"),
        new("time-picker", "Date & colour", "TimePicker"), new("colour-picker", "Date & colour", "ColourPicker"),
        new("colour-field", "Date & colour", "ColourField"), new("group-box", "Layout", "GroupBox"),
        new("expander", "Layout", "Expander"), new("tab-view", "Layout", "TabView"),
        new("split-container", "Layout", "SplitContainer"), new("scroll-panel", "Layout", "ScrollPanel"),
        new("scroll-bar", "Layout", "ScrollBar"), new("progress-bar", "Display", "ProgressBar"),
        new("bar-chart", "Display", "BarChart"), new("rich-text-view", "Display", "RichTextView"),
        new("status-bar", "Application", "StatusBar"), new("tool-bar", "Application", "ToolBar"),
        new("link-label", "Application", "LinkLabel"), new("image", "Display", "Image"),
        new("property-grid", "Application", "PropertyGrid"), new("file-browser", "Application", "FileBrowser"),
        new("binding", "Application", "Binding"), new("menus", "Application", "Menus & dialogs")
    ];

    private static readonly string[] PreviewThemes =
        ["Gubb Light", "Gubb Dark", "Windows XP Blue", "Windows 7", "Gubb Dark (Modern)"];

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestTabView tabs = window.ById("combined-tabs").AsTabView();
        string[] tabTitles = ["First", "Second"];

        await SelectControlAsync(window, "button", token);
        await RequireElementAsync(window.ById("gallery-button"), "gallery-button", "Button", token);
        await window.ById("gallery-button-label").ExpectTextAsync("Enabled", token);
        await window.ById("gallery-button").ClickAsync(token);
        await window.ById("gallery-button-label").ExpectTextAsync("Applied", token);
        await RequireToggleAsync(window, token);
        await RequireCheckBoxAsync(window, token);
        await RequireRadioButtonsAsync(window, token);
        await RequireGalleryLabelsAsync(window, token);
        await SpinnerValueCase.RunInputPageAsync(window, SelectControlAsync, token);
        await SelectControlAsync(window, "combo-box", token);
        await SelectComboOptionAsync(window, "Vulkan", 2, token);
        await SelectControlAsync(window, "slider", token);
        GubbTestElement slider = window.ById("gallery-slider");
        await RequireElementAsync(slider, "gallery-slider", "Slider", token);
        GubbTestSliderState sliderInitial = await slider.ReadSliderStateAsync(token);
        if (sliderInitial is not { Minimum: 0, Maximum: 100, Value: 48, Enabled: true })
            throw new InvalidOperationException($"The Gallery Slider did not start at 48 within 0–100: {sliderInitial}.");

        await slider.DragSliderToAsync(70, token);
        GubbTestSliderState sliderDragged = await slider.ReadSliderStateAsync(token);
        if (sliderDragged.Value != 70 || !sliderDragged.Focused)
            throw new InvalidOperationException($"Dragging the Gallery Slider did not focus it at 70: {sliderDragged}.");

        await slider.PressSliderArrowAsync(GubbTestKey.Right, token);
        GubbTestSliderState sliderKeyed = await slider.ReadSliderStateAsync(token);
        if (!sliderKeyed.Focused || sliderKeyed.Value != sliderDragged.Value + 1)
            throw new InvalidOperationException($"A fresh Right key after the Gallery Slider drag produced {sliderKeyed.Value}, expected {sliderDragged.Value + 1}.");
        await RequireGalleryRatingAsync(window, token);
        await RequireGalleryRangeSliderAsync(window, token);
        await RequireGallerySplitButtonAsync(window, token);
        await RequireGallerySegmentedChoiceAsync(window, token);
        await SelectControlAsync(window, "drop-down-list", token);
        await RequireElementAsync(window.ById("gallery-dropdown"), "gallery-dropdown", "DropDownList", token);
        await SelectControlAsync(window, "text-box", token);
        await RequireElementAsync(window.ById("combined-field"), "combined-field", "TextBox", token);
        await RequireElementAsync(window.ById("gallery-readonly"), "gallery-readonly", "TextBox", token);
        GubbTestElement sampleField = window.ById("combined-field");
        await sampleField.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await sampleField.TypeTextAsync(CombinedFieldText, token);
        await RequireTextBoxAsync(sampleField, CombinedFieldText, token);

        await SelectControlAsync(window, "text-editor", token);
        await RequireElementAsync(window.ById("main_editor"), "main_editor", "TextEditor", token);
        await SelectControlAsync(window, "tree-view", token);
        await RequireCompositeAsync(window.ById("gallery-tree"), "gallery-tree", "TreeView", token);
        await SelectControlAsync(window, "list-box", token);
        await RequireCompositeAsync(window.ById("gallery-list-box"), "gallery-list-box", "ListBox", token);
        await SelectControlAsync(window, "list-view", token);
        await RequireCompositeAsync(window.ById("gallery-list-view"), "gallery-list-view", "ListView", token);
        await SelectControlAsync(window, "data-grid", token);
        await RequireGalleryGridAsync(window, token);

        await SelectControlAsync(window, "text-box", token);
        await RequireTextBoxAsync(sampleField, CombinedFieldText, token);

        foreach ((string key, string id, string kind) in new[]
        {
            ("date-picker", "gallery-date", "DatePicker"),
            ("calendar", "gallery-calendar", "Calendar"),
            ("time-picker", "gallery-time", "TimePicker"),
            ("colour-picker", "gallery-colour-picker", "ColourPicker"),
            ("colour-field", "gallery-colour-field", "ColourField")
        })
        {
            await SelectControlAsync(window, key, token);
            await RequireCompositeAsync(window.ById(id), id, kind, token);
        }

        await RunMaskedDateCaseAsync(window, token);
        await RunMaskedTimeCaseAsync(window, token);
        await RunColourFieldCaseAsync(window, token);

        await SelectControlAsync(window, "tab-view", token);
        await RequireCompositeAsync(window.ById("combined-tabs"), "combined-tabs", "TabView", token);
        await RequireTwoPageTabsAsync(tabs, tabTitles, token);
        await EditAndRetainTabValuesAsync(window, tabs, tabTitles, token);
        await SelectControlAsync(window, "group-box", token);
        await RequireCompositeAsync(window.ById("gallery-group"), "gallery-group", "GroupBox", token);
        await SelectControlAsync(window, "expander", token);
        await RequireGalleryExpanderAsync(window, token);
        await RunSplitAsync(app, token);
        await SelectControlAsync(window, "property-grid", token);
        await RequireCompositeAsync(window.ById("gallery-property-grid"), "gallery-property-grid", "PropertyGrid", token);
        await SelectControlAsync(window, "scroll-panel", token);
        await RequireCompositeAsync(window.ById("gallery-scroll"), "gallery-scroll", "ScrollPanel", token);
        GubbTestElement scrollBar = window.ById("gallery-scroll-bar");
        await RequireElementAsync(scrollBar, "gallery-scroll-bar", "ScrollBar", token);
        await scrollBar.ExpectStateAsync(new(Kind: "ScrollBar", Enabled: true), token);
        GubbTestElement scrollToggle = window.ById("scrollbar-button");
        await RequireGalleryScrollResizeAndWheelAsync(window, scrollToggle, scrollBar, token);
        await SelectControlAsync(window, "scroll-bar", token);
        await RequireElementAsync(window.ById("gallery-scrollbar"), "gallery-scrollbar", "ScrollBar", token);

        await SelectControlAsync(window, "progress-bar", token);
        await RequireElementAsync(window.ById("gallery-progress"), "gallery-progress", "ProgressBar", token);
        int progress = await window.ById("gallery-progress").ReadProgressBarValueAsync(token);
        if (progress != 64) throw new InvalidOperationException($"Expected gallery ProgressBar value 64, observed {progress}.");
        await SelectControlAsync(window, "bar-chart", token);
        await RequireElementAsync(window.ById("gallery-chart"), "gallery-chart", "BarChart", token);
        await SelectControlAsync(window, "rich-text-view", token);
        await RequireCompositeAsync(window.ById("gallery-rich-text"), "gallery-rich-text", "RichTextView", token);
        await SelectControlAsync(window, "image", token);
        await RequireElementAsync(window.ById("gallery-image"), "gallery-image", "Image", token);
        await SelectControlAsync(window, "status-bar", token);
        await RequireCompositeAsync(window.ById("gallery-status"), "gallery-status", "StatusBar", token);
        await SelectControlAsync(window, "tool-bar", token);
        await RequireCompositeAsync(window.ById("gallery-toolbar"), "gallery-toolbar", "ToolBar", token);
        await window.ById("gallery-toolbar-action").ClickAsync(token);
        await window.ById("combined-status").ExpectTextAsync("Preview toolbar: Refreshed.", token);
        await window.ById("gallery-toolbar-open").ClickAsync(token);
        await window.ById("combined-status").ExpectTextAsync("Preview toolbar: Open selected.", token);
        await window.ById("gallery-toolbar-save").ClickAsync(token);
        await window.ById("combined-status").ExpectTextAsync("Preview toolbar: Saved.", token);

        await SelectControlAsync(window, "binding", token);
        GubbTestElement text = window.ById("gallery-binding-text");
        GubbTestElement check = window.ById("gallery-binding-check");
        GubbTestElement readout = window.ById("gallery-binding-readout");
        GubbTestElement update = window.ById("gallery-binding-update");
        await RequireTextBoxAsync(text, "Original", token);
        await readout.ExpectTextAsync("Original | Off", token);
        await update.ClickAsync(token);
        await RequireTextBoxAsync(text, "From model", token);
        await readout.ExpectTextAsync("From model | On", token);

        await SelectThemeAsync(window, "Gubb Light", 1, 0, token);
        await RequireTextBoxAsync(text, "From model", token);
        await readout.ExpectTextAsync("From model | On", token);
        await SelectThemeAsync(window, "Gubb Dark", 0, 1, token);
        await RequireTextBoxAsync(text, "From model", token);
        await readout.ExpectTextAsync("From model | On", token);
        await SelectControlAsync(window, "tab-view", token);
        GubbTestTabActionSnapshot themeTabState = await tabs.ReadStateAsync(token);
        await tabs.SelectAsync(tabs.PageAt(themeTabState, 1), token);
        await RequireTextBoxAsync(window.ById("second-tab-field"), "Second retained edit", token);
        themeTabState = await tabs.ReadStateAsync(token);
        await tabs.SelectAsync(tabs.PageAt(themeTabState, 0), token);
        await RequireTextBoxAsync(window.ById("first-tab-field"), "First retained edit", token);
        await SelectControlAsync(window, "binding", token);
        await text.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await text.TypeTextAsync("Edited", token);
        await RequireTextBoxAsync(text, "Edited", token);
        await check.ClickAsync(token);
        await readout.ExpectTextAsync("Edited | Off", token);

        await SelectControlAsync(window, "file-browser", token);
        await RequireCompositeAsync(window.ById("gallery-file-browser"), "gallery-file-browser", "UiFileBrowser", token);
        await SelectControlAsync(window, "link-label", token);
        await ActivateGalleryLinkAsync(window, token);

        await SelectControlAsync(window, "menus", token);
        await RequireElementAsync(window.ById("gallery-counter"), "gallery-counter", "Button", token);
        await SelectControlAsync(window, "button", token);
        await RequireElementAsync(window.ById("gallery-button"), "gallery-button", "Button", token);
    }

    internal static async Task RunLinkAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        await SelectControlAsync(window, "link-label", token);
        await ActivateGalleryLinkAsync(window, token);
    }

    private static async Task ActivateGalleryLinkAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement link = window.ById("gallery-link");
        const int maximumTabSteps = 12;
        bool linkFocused = false;
        for (int step = 0; step < maximumTabSteps; step++)
        {
            await window.PressAsync(GubbTestKey.Tab, token);
            if ((await link.ReadStateAsync(token)).Focused == true)
            {
                linkFocused = true;
                break;
            }
        }
        if (!linkFocused)
            throw new InvalidOperationException($"Normal Tab navigation did not focus gallery-link within {maximumTabSteps} presses.");

        await link.ExpectFocusedAsync(token);
        await RequireElementAsync(link, "gallery-link", "LinkLabel", token);
        await link.ClickAsync(token);
        await window.ById("combined-status").ExpectTextAsync("Gallery LinkLabel activated.", token);
    }

    internal static async Task SelectControlAsync(GubbTestWindow window, string key, CancellationToken token)
    {
        ControlEntry entry = Controls.SingleOrDefault(control => control.Key == key)
            ?? throw new ArgumentOutOfRangeException(nameof(key), key, "The combined gallery has no control with that key.");
        GubbTestElement search = window.ById("gallery-control-search");
        await search.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await search.TypeTextAsync(entry.Name, token);
        GubbTestTreeViewLeafLocator locator = await window.ReadTreeViewLeafLocatorAsync("gallery-control-tree",
            [entry.Group, entry.Name], token);
        await window.ClickTreeViewLeafAsync("gallery-control-tree", locator, token);
        await window.ById($"gallery-page-{key}").ExpectStateAsync(new(Visible: true), token);
        await window.ById("gallery-preview-title").ExpectTextAsync(entry.Name, token);
    }

    internal static async Task SelectThemeAsync(GubbTestWindow window, string expectedTheme, int currentIndex,
        int targetIndex, CancellationToken token)
    {
        if ((uint)currentIndex >= (uint)PreviewThemes.Length || (uint)targetIndex >= (uint)PreviewThemes.Length ||
            PreviewThemes[targetIndex] != expectedTheme)
            throw new ArgumentOutOfRangeException(nameof(targetIndex), "The requested theme does not match the supplied preview-theme order.");
        await window.ById("combined-theme-readout").ExpectTextAsync($"Theme: {PreviewThemes[currentIndex]}", token);

        GubbTestElement search = window.ById("gallery-control-search");
        GubbTestElement chooser = window.ById("gallery-theme-select");
        await search.ClickAsync(token);
        await search.ExpectFocusedAsync(token);
        const int maximumTabSteps = 12;
        bool chooserFocused = false;
        for (int step = 0; step < maximumTabSteps; step++)
        {
            await window.PressAsync(GubbTestKey.Tab, token);
            if ((await chooser.ReadStateAsync(token)).Focused == true)
            {
                chooserFocused = true;
                break;
            }
        }
        if (!chooserFocused)
            throw new InvalidOperationException($"Normal Tab navigation did not focus gallery-theme-select within {maximumTabSteps} presses.");

        GubbTestKey direction = targetIndex >= currentIndex ? GubbTestKey.Down : GubbTestKey.Up;
        for (int step = 0; step < Math.Abs(targetIndex - currentIndex); step++)
        {
            await chooser.ExpectFocusedAsync(token);
            await window.PressAsync(direction, token);
        }
        await window.ById("combined-theme-readout").ExpectTextAsync($"Theme: {expectedTheme}", token);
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

    private static async Task RunMaskedDateCaseAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectControlAsync(window, "date-picker", token);
        GubbTestElement editor = window.ById("gallery-date-masked-editor");
        GubbTestCalendarDate picker = window.CalendarDate("gallery-date-masked");
        DateOnly initialDate = new(2026, 11, 22);
        DateOnly committedDate = new(2026, 12, 5);
        GubbTestCalendarDateState initial = await picker.ReadStateAsync(token);
        if (initial.SelectedDate != initialDate)
            throw new InvalidOperationException($"The masked DatePicker started at {initial.SelectedDate}, expected {initialDate:yyyy-MM-dd}.");
        await RequireTextBoxAsync(editor, "2026-11-22", token);

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync("2026-12-05", token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await TypedTextBoxObservation.RequireAsync(editor, "2026-12-05", token);
        await window.ById("gallery-date-masked-committed").ExpectTextAsync("Committed date: 2026-12-05", token);
        GubbTestCalendarDateState committed = await picker.ReadStateAsync(token);
        if (committed.SelectedDate != committedDate)
            throw new InvalidOperationException($"The masked DatePicker committed {committed.SelectedDate}, expected {committedDate:yyyy-MM-dd}.");

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync("20261", token);
        await TypedTextBoxObservation.RequireAsync(editor, "2026-1_-__", token);
        await window.PressAsync(GubbTestKey.Escape, token);
        await TypedTextBoxObservation.RequireAsync(editor, "2026-12-05", token);
        committed = await picker.ReadStateAsync(token);
        if (committed.SelectedDate != committedDate)
            throw new InvalidOperationException("Cancelling an incomplete masked DatePicker edit changed its committed date.");
        await window.ById("gallery-date-masked-committed").ExpectTextAsync("Committed date: 2026-12-05", token);
    }

    private static async Task RunMaskedTimeCaseAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectControlAsync(window, "time-picker", token);
        GubbTestElement editor = window.ById("gallery-time-masked-editor");
        await RequireTextBoxAsync(editor, "09:30:00", token);

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync("11:42:17", token);
        await TypedTextBoxObservation.RequireAsync(editor, "11:42:17", token);
        await window.PressAsync(GubbTestKey.Enter, token);
        await TypedTextBoxObservation.RequireAsync(editor, "11:42:17", token);
        await window.ById("gallery-time-masked-committed").ExpectTextAsync("Committed time: 11:42:17", token);

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync("114", token);
        await TypedTextBoxObservation.RequireAsync(editor, "11:4_:__", token);
        await window.ById("gallery-control-search").ClickAsync(token);
        await TypedTextBoxObservation.RequireAsync(editor, "11:42:17", token);
        await window.ById("gallery-time-masked-committed").ExpectTextAsync("Committed time: 11:42:17", token);
    }

    private static async Task RunColourFieldCaseAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectControlAsync(window, "colour-field", token);
        GubbTestElement editor = window.ById("gallery-colour-field-editor");
        GubbTestElement swatchReadout = window.ById("gallery-colour-field-swatch");
        await RequireTextBoxAsync(editor, "#315d92", token);
        await swatchReadout.ExpectTextAsync("Swatch: #315d92", token);

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync("#a1b2c3", token);
        await TypedTextBoxObservation.RequireAsync(editor, "#a1b2c3", token);
        await swatchReadout.ExpectTextAsync("Swatch: #a1b2c3", token);

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync("#12", token);
        await TypedTextBoxObservation.RequireAsync(editor, "#12", token);
        await swatchReadout.ExpectTextAsync("Swatch: none", token);

        await window.ById("gallery-control-search").ClickAsync(token);
        await TypedTextBoxObservation.RequireAsync(editor, "#12", token);
        await swatchReadout.ExpectTextAsync("Swatch: none", token);

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync("#abcdef", token);
        await TypedTextBoxObservation.RequireAsync(editor, "#abcdef", token);
        await swatchReadout.ExpectTextAsync("Swatch: #abcdef", token);
    }

    private static async Task RequireGalleryRatingAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectControlAsync(window, "rating", token);
        GubbTestElement rating = window.ById("gallery-rating");
        GubbTestElement readout = window.ById("gallery-rating-value");
        GubbTestRatingState initial = await rating.ReadRatingStateAsync(token);
        if (initial.Value != 3 || initial.Maximum != 5 || !initial.Enabled)
            throw new InvalidOperationException("Expected the Gallery Rating to start at 3 of 5 and accept input.");
        await readout.ExpectTextAsync("3 of 5", token);

        await rating.ClickAsync(token);
        await window.PressAsync(GubbTestKey.Home, token);
        await readout.ExpectTextAsync("0 of 5", token);
        GubbTestRatingState cleared = await rating.ReadRatingStateAsync(token);
        if (cleared.Value != 0)
            throw new InvalidOperationException($"Rating Home produced value {cleared.Value}, expected 0.");

        await rating.ClickAsync(token);
        await readout.ExpectTextAsync("3 of 5", token);
        GubbTestRatingState clicked = await rating.ReadRatingStateAsync(token);
        if (clicked.Value != 3)
            throw new InvalidOperationException($"Clicking the centre Gallery Rating star produced {clicked.Value}, expected 3.");

        await window.PressAsync(GubbTestKey.Right, token);
        await readout.ExpectTextAsync("4 of 5", token);
        GubbTestRatingState keyed = await rating.ReadRatingStateAsync(token);
        if (keyed.Value != 4 || keyed.Maximum != 5)
            throw new InvalidOperationException($"Rating Right produced {keyed.Value} of {keyed.Maximum}, expected 4 of 5.");
    }

    private static async Task RequireGalleryRangeSliderAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectControlAsync(window, "range-slider", token);
        GubbTestElement range = window.ById("gallery-range-slider");
        GubbTestElement readout = window.ById("gallery-range-slider-readout");
        GubbTestRangeSliderState initial = await range.ReadRangeSliderStateAsync(token);
        if (initial is not { Minimum: 0, Maximum: 100, LowerValue: 20, UpperValue: 80, Enabled: true })
            throw new InvalidOperationException("Expected the Gallery RangeSlider to start at 20–80 within 0–100.");
        await readout.ExpectTextAsync("20–80", token);

        await range.ClickAsync(token);
        GubbTestRangeSliderState clicked = await range.ReadRangeSliderStateAsync(token);
        if (clicked.LowerValue > clicked.UpperValue)
            throw new InvalidOperationException("The Gallery RangeSlider crossed its ends after a pointer click.");
        await readout.ExpectTextAsync($"{clicked.LowerValue}–{clicked.UpperValue}", token);

        await window.PressAsync(GubbTestKey.Up, token);
        await window.PressAsync(GubbTestKey.Right, token);
        GubbTestRangeSliderState upper = await range.ReadRangeSliderStateAsync(token);
        if (!upper.Focused || upper.UpperValue != Math.Min(upper.Maximum, clicked.UpperValue + 1) || upper.LowerValue != clicked.LowerValue)
            throw new InvalidOperationException("RangeSlider Up then Right did not move only the upper end by one step.");
        await window.PressAsync(GubbTestKey.Down, token);
        await window.PressAsync(GubbTestKey.Left, token);
        GubbTestRangeSliderState final = await range.ReadRangeSliderStateAsync(token);
        if (final.LowerValue != Math.Max(final.Minimum, upper.LowerValue - 1) || final.UpperValue != upper.UpperValue ||
            final.LowerValue > final.UpperValue)
            throw new InvalidOperationException("RangeSlider Down then Left did not move only the lower end while preserving order.");
        await readout.ExpectTextAsync($"{final.LowerValue}–{final.UpperValue}", token);

        await range.DragRangeSliderThumbToAsync(lowerThumb: false, value: 90, cancellationToken: token);
        GubbTestRangeSliderState upperDragged = await range.ReadRangeSliderStateAsync(token);
        if (upperDragged.LowerValue != final.LowerValue || upperDragged.UpperValue != 90)
            throw new InvalidOperationException("Dragging the upper RangeSlider thumb did not update only the upper end to 90.");
        await readout.ExpectTextAsync($"{upperDragged.LowerValue}–{upperDragged.UpperValue}", token);

        const int midpoint = 50;
        const int maximumPointerRounding = 1;
        await range.DragRangeSliderThumbToAsync(lowerThumb: true, value: 35, cancellationToken: token);
        GubbTestRangeSliderState beforeMidpointClick = await range.ReadRangeSliderStateAsync(token);
        if (!beforeMidpointClick.Focused || beforeMidpointClick.LowerValue != 35 ||
            beforeMidpointClick.UpperValue != upperDragged.UpperValue)
            throw new InvalidOperationException(
                $"Dragging the lower RangeSlider thumb to 35 should leave the upper endpoint at {upperDragged.UpperValue}: {beforeMidpointClick}.");
        await readout.ExpectTextAsync($"{beforeMidpointClick.LowerValue}–{beforeMidpointClick.UpperValue}", token);

        int upperBeforeMidpointClick = beforeMidpointClick.UpperValue;
        await range.ClickAsync(token);
        GubbTestRangeSliderState midpointClick = await range.ReadRangeSliderStateAsync(token);
        if (midpointClick.LowerValue == beforeMidpointClick.LowerValue ||
            Math.Abs(midpointClick.LowerValue - midpoint) > maximumPointerRounding ||
            midpointClick.UpperValue != upperBeforeMidpointClick || midpointClick.LowerValue > midpointClick.UpperValue)
            throw new InvalidOperationException(
                $"Clicking the RangeSlider midpoint should move only the nearby lower endpoint to about {midpoint}; observed {midpointClick}.");
        await readout.ExpectTextAsync($"{midpointClick.LowerValue}–{midpointClick.UpperValue}", token);

        await range.DragRangeSliderThumbToAsync(lowerThumb: true, value: upperDragged.UpperValue, cancellationToken: token);
        GubbTestRangeSliderState coincident = await range.ReadRangeSliderStateAsync(token);
        if (coincident.LowerValue != upperDragged.UpperValue || coincident.UpperValue != upperDragged.UpperValue)
            throw new InvalidOperationException("Dragging the lower RangeSlider thumb onto the upper thumb did not meet both ends.");
        await readout.ExpectTextAsync($"{coincident.LowerValue}–{coincident.UpperValue}", token);

        await range.DragRangeSliderThumbToAsync(lowerThumb: true, value: 20, cancellationToken: token);
        GubbTestRangeSliderState separated = await range.ReadRangeSliderStateAsync(token);
        if (separated.LowerValue != 20 || separated.UpperValue != coincident.UpperValue)
            throw new InvalidOperationException("Dragging the coincident RangeSlider thumb left did not separate the lower end at 20.");
        await readout.ExpectTextAsync($"{separated.LowerValue}–{separated.UpperValue}", token);

        await window.PressAsync(GubbTestKey.Right, token);
        GubbTestRangeSliderState afterFreshAction = await range.ReadRangeSliderStateAsync(token);
        if (afterFreshAction.LowerValue != 21 || afterFreshAction.UpperValue != separated.UpperValue)
            throw new InvalidOperationException("RangeSlider keyboard input did not target the lower end after the completed thumb drags.");
        await readout.ExpectTextAsync($"{afterFreshAction.LowerValue}–{afterFreshAction.UpperValue}", token);
    }

    private static async Task RequireGallerySplitButtonAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectControlAsync(window, "split-button", token);
        GubbTestElement split = window.ById("gallery-split-save");
        GubbTestElement primary = window.ById("gallery-split-primary");
        GubbTestElement arrow = window.ById("gallery-split-arrow");
        GubbTestElement status = window.ById("gallery-split-status");
        GubbTestElement commandCount = window.ById("gallery-split-command-count");
        await status.ExpectTextAsync("No command run", token);
        await commandCount.ExpectTextAsync("Commands: 0", token);

        const int maximumTabSteps = 12;
        bool splitFocused = (await split.ReadStateAsync(token)).Focused == true;
        for (int step = 0; !splitFocused && step < maximumTabSteps; step++)
        {
            await window.PressAsync(GubbTestKey.Tab, token);
            splitFocused = (await split.ReadStateAsync(token)).Focused == true;
        }
        if (!splitFocused)
            throw new InvalidOperationException($"Normal Tab navigation did not focus gallery-split-save within {maximumTabSteps} presses.");

        await window.PressAsync(GubbTestKey.Enter, token);
        await status.ExpectTextAsync("Save", token);
        await commandCount.ExpectTextAsync("Commands: 1", token);
        await split.ExpectFocusedAsync(token);

        await arrow.ClickAsync(token);
        GubbTestMenuSnapshot menu = await window.ReadMenuAsync(token)
            ?? throw new InvalidOperationException("The Gallery SplitButton arrow did not open its menu.");
        RequireGallerySaveMenu(menu);

        GubbTestMenuRow saveAs = menu.Rows.Single(row => row.Level == 0 && row.Label == "Save As…");
        if (!saveAs.Selected)
        {
            await window.PressMenuKeyAsync(menu, GubbTestKey.Down, "Save As…", token);
            menu = await window.ReadMenuAsync(token)
                ?? throw new InvalidOperationException("The Gallery SplitButton menu closed before Save As was selected.");
            RequireGallerySaveMenu(menu);
            saveAs = menu.Rows.Single(row => row.Level == 0 && row.Label == "Save As…");
        }
        if (!saveAs.Enabled || !saveAs.Selected)
            throw new InvalidOperationException("Save As was not the enabled selected action before Enter.");

        await window.PressMenuKeyAsync(menu, GubbTestKey.Enter, "Save As…", token);
        await status.ExpectTextAsync("Save As", token);
        await commandCount.ExpectTextAsync("Commands: 2", token);
        await split.ExpectFocusedAsync(token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("The Save As action did not retire the SplitButton menu.");

        await arrow.ClickAsync(token);
        GubbTestMenuSnapshot reopened = await window.ReadMenuAsync(token)
            ?? throw new InvalidOperationException("The Gallery SplitButton arrow did not reopen its menu.");
        RequireGallerySaveMenu(reopened);
        await window.DismissMenuAsync(reopened, token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("Escape did not retire the reopened SplitButton menu.");
        await split.ExpectFocusedAsync(token);
        await status.ExpectTextAsync("Save As", token);
        await commandCount.ExpectTextAsync("Commands: 2", token);

        await primary.ClickAsync(token);
        await status.ExpectTextAsync("Save", token);
        await commandCount.ExpectTextAsync("Commands: 3", token);
        await split.ExpectFocusedAsync(token);
        if (await window.ReadMenuAsync(token) is not null)
            throw new InvalidOperationException("The SplitButton primary Save action unexpectedly opened a menu.");
    }

    private static void RequireGallerySaveMenu(GubbTestMenuSnapshot menu)
    {
        GubbTestMenuRow[] actions = menu.Rows.Where(row => row.Level == 0).OrderBy(row => row.Index).ToArray();
        if (menu.HeaderId is not null || menu.HasOpenSubmenu || actions.Length != 2 ||
            actions[0] is not { Label: "Save As…", Kind: "action", Enabled: true } ||
            actions[1] is not { Label: "Save All", Kind: "action", Enabled: true })
            throw new InvalidOperationException("The SplitButton did not open its exact headerless Save As/Save All menu.");
    }

    private static async Task RequireGallerySegmentedChoiceAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectControlAsync(window, "segmented-choice", token);
        GubbTestElement day = window.ById("gallery-segment-day");
        GubbTestElement week = window.ById("gallery-segment-week");
        GubbTestElement month = window.ById("gallery-segment-month");
        GubbTestElement unavailable = window.ById("gallery-segment-unavailable");
        GubbTestElement readout = window.ById("gallery-segment-readout");

        await window.ById("gallery-segment-day-label").ClickAsync(token);
        if (!await day.ReadCheckedStateAsync(token) || await week.ReadCheckedStateAsync(token) || await month.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("Clicking the Day label did not select exactly the Day radio in the segmented choice.");
        await day.ExpectFocusedAsync(token);
        await readout.ExpectTextAsync("Period: Day", token);
        await window.PressAsync(GubbTestKey.Right, token);
        if (await day.ReadCheckedStateAsync(token) || !await week.ReadCheckedStateAsync(token) || await month.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("Right did not move the segmented choice from Day to Week exclusively.");
        await readout.ExpectTextAsync("Period: Week", token);
        await unavailable.ExpectStateAsync(new(Kind: "RadioButton", Enabled: false), token);
        if (await unavailable.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("The disabled segmented choice became selected.");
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

    private static async Task RequireGalleryScrollResizeAndWheelAsync(GubbTestWindow window,
        GubbTestElement scrollToggle, GubbTestElement scrollBar, CancellationToken token)
    {
        GubbTestElement viewport = window.ById("combined-scroll-panel");
        GubbTestElement firstLine = window.ById("gallery-static-label-062");
        GubbTestElement lastLine = window.ById("gallery-static-label-066");
        GubbTestControlState beforeViewport = await viewport.ReadStateAsync(token);
        GubbTestControlState beforeFirst = await firstLine.ReadStateAsync(token);
        GubbTestControlState beforeLast = await lastLine.ReadStateAsync(token);
        if (beforeViewport is not { Status: GubbTestControlStateStatus.Present, Kind: "ScrollPanel", Visible: true,
                Bounds: { Width: > 0, Height: > 0 }, ClipBounds: { Width: > 0, Height: > 0 } } ||
            beforeFirst is not { Status: GubbTestControlStateStatus.Present, Visible: true,
                Bounds: { } firstBounds, ClipBounds: { Width: > 0, Height: > 0 } } ||
            beforeLast is not { Status: GubbTestControlStateStatus.Present, Visible: true,
                Bounds: { Width: > 0, Height: > 0 }, ClipBounds: { Width: > 0, Height: > 0 } })
            throw new InvalidOperationException("The Gallery ScrollPanel and its content lines were not visible before resizing.");

        GubbTestWindowGeometry originalGeometry = await window.ReadGeometryAsync(token);
        // The outer panel follows the window. The demo inside stays capped at 560px even at the 1000px window minimum.
        double narrowWidth = originalGeometry.ContentWidth - 80;
        GubbTestWindowGeometry resizedGeometry = await window.ResizeRightEdgeAsync(narrowWidth, token);
        if (resizedGeometry.ContentWidth >= originalGeometry.ContentWidth - 1)
            throw new InvalidOperationException($"The Gallery window did not narrow at its right edge: {originalGeometry.ContentWidth:R} -> {resizedGeometry.ContentWidth:R}.");

        GubbTestControlState resizedViewport = await viewport.ReadStateAsync(token);
        GubbTestControlState resizedFirst = await firstLine.ReadStateAsync(token);
        if (resizedViewport.Bounds is not { } resizedViewportBounds ||
            Math.Abs((beforeViewport.Bounds.Width - resizedViewportBounds.Width) -
                (originalGeometry.ContentWidth - resizedGeometry.ContentWidth)) > 1 ||
            resizedFirst.Bounds is not { } resizedFirstBounds ||
            Math.Abs(resizedFirstBounds.Width - firstBounds.Width) > 1)
            throw new InvalidOperationException("The outer Gallery pane did not follow the window while preserving the capped demo width.");

        GubbTestControlState lastBeforeWheel = await lastLine.ReadStateAsync(token);
        _ = await scrollBar.WheelAsync(GubbTestWheelAxis.Vertical, -1, token);
        GubbTestControlState afterWheel = await firstLine.ReadStateAsync(token);

        GubbTestControlState movedLast = await lastLine.ReadStateAsync(token);
        if (resizedFirst.ClipBounds is not { } beforeWheelClip ||
            lastBeforeWheel.Bounds is not { } lastBeforeBounds || lastBeforeWheel.ClipBounds is not { } lastBeforeClip ||
            afterWheel.Bounds is not { } afterWheelBounds || afterWheel.ClipBounds is not { } afterWheelClip ||
            afterWheelBounds.Top >= resizedFirstBounds.Top - 1 || afterWheelClip.Height >= beforeWheelClip.Height ||
            movedLast is not { Status: GubbTestControlStateStatus.Present, Visible: true,
                Bounds: { } movedLastBounds, ClipBounds: { Width: > 0, Height: > 0 } movedLastClip } ||
            movedLastBounds.Top >= lastBeforeBounds.Top - 1 || movedLastClip.Height <= lastBeforeClip.Height)
            throw new InvalidOperationException("One Gallery wheel input did not move and clip the first line while moving the last line further into view.");

        await scrollToggle.ClickAsync(token);
        await window.ById("combined-status").ExpectTextAsync("ScrollPanel scrolling disabled by the application.", token);
        await scrollBar.ExpectStateAsync(new(Kind: "ScrollBar", Enabled: false), token);
        await scrollToggle.ClickAsync(token);
        await window.ById("combined-status").ExpectTextAsync("ScrollPanel scrolling enabled.", token);
        await scrollBar.ExpectStateAsync(new(Kind: "ScrollBar", Enabled: true), token);

        _ = await scrollBar.WheelAsync(GubbTestWheelAxis.Vertical, 1, token);
        GubbTestControlState restoredFirst = await firstLine.ReadStateAsync(token);
        if (restoredFirst.Bounds is not { } restoredFirstBounds ||
            Math.Abs(restoredFirstBounds.Top - resizedFirstBounds.Top) > 1 ||
            restoredFirst.ClipBounds is not { } restoredFirstClip ||
            Math.Abs(restoredFirstClip.Height - beforeWheelClip.Height) > 1)
            throw new InvalidOperationException("Reverse wheel input did not return the Gallery ScrollPanel line to its original position.");

        GubbTestWindowGeometry restoredGeometry = await window.ResizeRightEdgeAsync(originalGeometry.ContentWidth, token);
        GubbTestControlState restoredViewport = await viewport.ReadStateAsync(token);
        if (Math.Abs(restoredGeometry.ContentWidth - originalGeometry.ContentWidth) > 1 ||
            restoredViewport.Bounds is not { } restoredViewportBounds ||
            Math.Abs(restoredViewportBounds.Width - beforeViewport.Bounds!.Width) > 1)
            throw new InvalidOperationException("The Gallery ScrollPanel viewport did not return to its original width after restoring the window.");
    }

    private static async Task RequireToggleAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectControlAsync(window, "toggle-button", token);
        GubbTestElement toggle = window.ById("gallery-toggle");
        if (await toggle.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("The ToggleButton should start unchecked.");
        await toggle.ClickAsync(token);
        if (!await toggle.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("The ToggleButton click did not commit its checked state.");
    }

    private static async Task RequireCheckBoxAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectControlAsync(window, "check-box", token);
        GubbTestElement check = window.ById("gallery-check");
        if (!await check.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("The CheckBox should start checked.");
        await check.ClickAsync(token);
        if (await check.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("The CheckBox click did not clear its checked state.");

        await RequireCheckBoxValueAsync(window, "gallery-check-unchecked", false, false, token);
        GubbTestElement binarySwitch = window.ById("gallery-check-switch");
        await RequireCheckBoxValueAsync(window, "gallery-check-switch", true, false, token);
        await binarySwitch.ClickAsync(token);
        await RequireCheckBoxValueAsync(window, "gallery-check-switch", false, false, token);
        await RequireCheckBoxValueAsync(window, "gallery-check", false, false, token);
        await RequireCheckBoxValueAsync(window, "gallery-check-three-state", true, true, token);
        await RequireCheckBoxValueAsync(window, "gallery-check-switch-mixed", true, true, token);
    }

    private static async Task RequireCheckBoxValueAsync(GubbTestWindow window, string id,
        bool isChecked, bool isIndeterminate, CancellationToken token)
    {
        GubbTestControlState state = await window.ById(id).ReadStateAsync(token);
        if (state.Status != GubbTestControlStateStatus.Present || state.Kind != "CheckBox" ||
            state.Value is not { } value || value.IsChecked != isChecked || value.IsIndeterminate != isIndeterminate)
            throw new InvalidOperationException(
                $"CheckBox '{id}' should report checked={isChecked}, indeterminate={isIndeterminate}; observed {state}.");
    }

    private static async Task RequireGalleryLabelsAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectControlAsync(window, "label", token);
        foreach ((string id, string expectedText) in new[]
        {
            ("gallery-label-plain", "A plain label"),
            ("gallery-label-wrapped", "A longer label wraps naturally across several lines when its available width is reduced. This example keeps its natural height."),
            ("gallery-label-aligned", "Right-aligned label")
        })
        {
            GubbTestElementObservation observed = await window.ById(id).ObserveForCaseAsync(token);
            if (observed.Kind != "Label" || !observed.Visible || observed.Width is not > 0 ||
                observed.Height is not > 0 || observed.Text != expectedText)
                throw new InvalidOperationException(
                    $"Label '{id}' should be visible with positive bounds and its authored text, observed {observed}.");
        }
    }

    private static async Task RequireRadioButtonsAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectControlAsync(window, "radio-button", token);
        GubbTestElement radio = window.ById("gallery-radio");
        GubbTestElement alternateRadio = window.ById("gallery-radio-alternate");
        if (!await radio.ReadCheckedStateAsync(token) || await alternateRadio.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("The RadioButton sample should start with Standard selected.");
        await alternateRadio.ClickAsync(token);
        if (await radio.ReadCheckedStateAsync(token) || !await alternateRadio.ReadCheckedStateAsync(token))
            throw new InvalidOperationException("Selecting Compact did not update the RadioButton group.");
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

    internal static async Task RunSplitAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        await SelectControlAsync(window, "split-container", token);
        await RequireGallerySplitAsync(window, token);
    }

    private static async Task RequireElementAsync(GubbTestElement element, string id, string expectedKind,
        CancellationToken token)
    {
        GubbTestElementObservation observed = await element.ObserveForCaseAsync(token);
        if (observed.Kind != expectedKind || !observed.Visible ||
            observed.Width is not > 0 || observed.Height is not > 0)
            throw new InvalidOperationException($"Element '{id}': expected a visible {expectedKind} with positive bounds, observed {observed}.");
    }

    private static async Task RequireCompositeAsync(GubbTestElement element, string id, string expectedKind,
        CancellationToken token)
    {
        GubbTestElementObservation observed = await element.ObserveForCaseAsync(token);
        if (observed.Kind != expectedKind || !observed.Visible)
            throw new InvalidOperationException($"Element '{id}': expected a visible {expectedKind}, observed {observed}.");

        bool hasAnyBounds = observed.Left.HasValue || observed.Top.HasValue ||
            observed.Width.HasValue || observed.Height.HasValue;
        bool hasCompletePositiveBounds = observed.Left.HasValue && observed.Top.HasValue &&
            observed.Width is > 0 && observed.Height is > 0;
        if (hasAnyBounds && !hasCompletePositiveBounds)
            throw new InvalidOperationException($"Element '{id}': expected complete positive bounds when supplied, observed {observed}.");
    }

    private static async Task RequireTextBoxAsync(GubbTestElement element, string expected, CancellationToken token)
    {
        GubbTestTextState state = await element.ReadTextStateAsync(token);
        if (state.Kind != "TextBox" || state.Text != expected || state.TextLength != expected.Length)
            throw new InvalidOperationException($"Expected TextBox contents '{expected}', observed '{state.Text}'.");
    }

}
