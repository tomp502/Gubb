using System.Diagnostics;
using Gubb.UiPilot;

internal static class PopupControlsCase
{
    private sealed record InstanceResult(string Readback, double TextEditorVerticalMovement,
        double TextEditorHorizontalMovement);

    private const string Replacement = "replacement text";
    private const string EditorReplacement = "replacement editor line";

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement opener = window.ById("popup-controls-open");
        GubbTestElement status = window.ById("popup-controls-result");
        InstanceResult ordinaryResult = await ExerciseAsync(window.ById, key => window.PressAsync(key, token),
            chord => window.PressChordAsync(chord, token), window.ById("popup-controls-readback"), status,
            "ordinary", 1, token);

        await opener.ClickAsync(token);
        GubbTestAnchoredPopupScope popup = await window.OpenAnchoredPopupAsync(token);
        InstanceResult popupResult = await ExerciseAsync(popup.ById, key => popup.PressAsync(key, token), chord => popup.PressChordAsync(chord, token),
            window.ById("popup-controls-readback"), status, "popup", 2, token);
        if (ordinaryResult.Readback[(ordinaryResult.Readback.IndexOf(':') + 1)..] !=
                popupResult.Readback[(popupResult.Readback.IndexOf(':') + 1)..] ||
            Math.Abs(ordinaryResult.TextEditorVerticalMovement - popupResult.TextEditorVerticalMovement) > 0.1 ||
            Math.Abs(ordinaryResult.TextEditorHorizontalMovement - popupResult.TextEditorHorizontalMovement) > 0.1)
            throw new InvalidOperationException($"The same input journey produced different ordinary and anchored-popup values or TextEditor wheel movement: '{ordinaryResult}' versus '{popupResult}'.");

        await opener.ExpectFocusedAsync(token);
        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
        if (geometry.ProcessId == 0 || geometry.Host == "Win32" && geometry.Handle == 0 ||
            geometry.Host == "Wayland" && geometry.Handle != 0)
            throw new InvalidOperationException("The owning window was not available after the anchored popup committed.");

        await opener.ClickAsync(token);
        GubbTestAnchoredPopupScope defaultsPopup = await window.OpenAnchoredPopupAsync(token);
        await defaultsPopup.ById("popup-controls-apply").ClickAsync(token);
        GubbTestTextState defaultReadback = await window.ById("popup-controls-readback").ReadTextStateAsync(token);
        const string appliedPrefix = "Applied 3: ";
        if (defaultReadback.Text is not { } defaultResult ||
            !defaultResult.StartsWith(appliedPrefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"The fresh public popup Apply click did not publish '{appliedPrefix}': {defaultReadback}.");

        string defaultPayload = defaultResult[appliedPrefix.Length..];
        RequireField(defaultPayload, "text", "0123456789abcdefghijklmnopqrst");
        RequireField(defaultPayload, "slider", "40");
        RequireField(defaultPayload, "range", "20-60");
        RequireField(defaultPayload, "events", "0/0/0/0/0");
        RequireField(defaultPayload, "wheel", "0,0");
        RequireField(defaultPayload, "scroll", "0,0");
        RequireField(defaultPayload, "focus", "popup-controls-apply");

        string editorResult = Field(defaultPayload, "editor");
        if (!editorResult.StartsWith("editor line 00: ", StringComparison.Ordinal) ||
            !editorResult.Contains("|editor line 01: ", StringComparison.Ordinal) ||
            editorResult.Contains("replacement editor line", StringComparison.Ordinal))
            throw new InvalidOperationException($"Fresh popup Apply did not report the initial TextEditor content: '{editorResult}'.");

        await opener.ExpectFocusedAsync(token);

        await opener.ClickAsync(token);
        GubbTestAnchoredPopupScope escapePopup = await window.OpenAnchoredPopupAsync(token);
        await escapePopup.PressAsync(GubbTestKey.Escape, token);
        await opener.ExpectFocusedAsync(token);

        GubbTestElement ordinarySlider = window.ById("popup-controls-slider");
        await ordinarySlider.ClickAsync(token);
        GubbTestSliderState afterClick = await ordinarySlider.ReadSliderStateAsync(token);
        if (!afterClick.Focused)
            throw new InvalidOperationException("The ordinary Slider did not receive focus after popup Escape retirement.");

        GubbTestKey direction = afterClick.Value == afterClick.Maximum ? GubbTestKey.Left : GubbTestKey.Right;
        int expectedValue = direction == GubbTestKey.Left
            ? Math.Max(afterClick.Minimum, afterClick.Value - 2)
            : Math.Min(afterClick.Maximum, afterClick.Value + 2);
        if (expectedValue == afterClick.Value)
            throw new InvalidOperationException($"The ordinary Slider has no available key step after click: {afterClick}.");

        await window.PressAsync(direction, token);
        GubbTestSliderState afterKey = await ordinarySlider.ReadSliderStateAsync(token);
        if (afterKey.Value != expectedValue || !afterKey.Focused)
            throw new InvalidOperationException($"The ordinary Slider {direction} key from {afterClick.Value} should produce {expectedValue} and retain focus; observed {afterKey.Value}, focused={afterKey.Focused}.");
    }

    internal static async Task RunGridTabAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement opener = window.ById("popup-controls-grid-open");
        await opener.ClickAsync(token);
        GubbTestAnchoredPopupScope popup = await window.OpenAnchoredPopupAsync(token);
        GubbTestElement before = popup.ById("popup-grid-before");
        GubbTestElement after = popup.ById("popup-grid-after");

        await before.ExpectFocusedAsync(token);
        await popup.PressAsync(GubbTestKey.Tab, token);
        await popup.PressAsync(GubbTestKey.Enter, token);
        await popup.PressChordAsync(GubbTestChord.ControlA, token);
        await popup.PressAsync(GubbTestKey.Digit7, token);
        await popup.PressChordAsync(GubbTestChord.ShiftTab, token);
        await before.ExpectFocusedAsync(token);
        await popup.ById("popup-grid-status").ExpectTextAsync("CellChanged 1: Name='7'.", token);

        await popup.PressAsync(GubbTestKey.Tab, token);
        await popup.PressAsync(GubbTestKey.Right, token);
        await popup.PressAsync(GubbTestKey.Enter, token);
        await popup.PressChordAsync(GubbTestChord.ControlA, token);
        await popup.PressAsync(GubbTestKey.Digit7, token);
        await popup.PressAsync(GubbTestKey.Tab, token);
        await after.ExpectFocusedAsync(token);
        await popup.ById("popup-grid-status").ExpectTextAsync("CellChanged 2: Value='7'.", token);

        await popup.PressAsync(GubbTestKey.Escape, token);
        await opener.ExpectFocusedAsync(token);
    }

    internal static async Task RunX11EditorAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement opener = window.ById("popup-controls-open");
        GubbTestElement ordinaryField = window.ById("popup-controls-text-box");
        const string initialText = "0123456789abcdefghijklmnopqrst";

        RequireText(await ordinaryField.ReadTextStateAsync(token), initialText, "ordinary TextBox before popup");

        await opener.ClickAsync(token);
        GubbTestAnchoredPopupScope popup = await window.OpenAnchoredPopupAsync(token);
        GubbTestElement popupField = popup.ById("popup-controls-text-box");
        await popupField.ExpectFocusedAsync(token);
        await popup.PressAsync(GubbTestKey.End, token);

        await popupField.TypeTextAsync("A B", token);
        GubbTestTextState typed = await popupField.ReadTextStateAsync(token);

        await popup.PressChordAsync(GubbTestChord.ControlA, token);
        GubbTestTextState selected = await popupField.ReadTextStateAsync(token);
        bool literalTextWasTyped = typed.Text == initialText + "A B" && typed.TextLength == initialText.Length + 3;
        bool fullTextWasSelected = selected.Text == typed.Text && selected.SelectionStart == 0 &&
            selected.SelectionLength == typed.TextLength;
        if (!literalTextWasTyped || !fullTextWasSelected)
            throw new InvalidOperationException(
                $"Popup editor input expected the literal-space text '{initialText}A B' and then a full Ctrl+A selection; " +
                $"typed={typed}; selected={selected}.");

        await popupField.TypeTextAsync("replacement", token);
        RequireText(await popupField.ReadTextStateAsync(token), "replacement", "popup TextBox replacement");

        GubbTestElement apply = popup.ById("popup-controls-apply");
        bool applyFocused = false;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            if ((await apply.ReadStateAsync(token)).Focused == true)
            {
                applyFocused = true;
                break;
            }

            await popup.PressAsync(GubbTestKey.Tab, token);
        }

        if (!applyFocused)
            throw new InvalidOperationException("Tab did not focus the popup Apply button within twelve controls.");

        await popup.PressAsync(GubbTestKey.Space, token);
        await opener.ExpectFocusedAsync(token);
        GubbTestTextState applied = await window.ById("popup-controls-readback").ReadTextStateAsync(token);
        if (applied.Text is not { } appliedText || !appliedText.StartsWith("Applied 1: text=replacement;", StringComparison.Ordinal))
            throw new InvalidOperationException($"Space on the focused popup Apply button did not commit and retire the popup: {applied}.");

        RequireText(await ordinaryField.ReadTextStateAsync(token), initialText, "ordinary TextBox after popup commit");

        await opener.ClickAsync(token);
        GubbTestAnchoredPopupScope dismissedPopup = await window.OpenAnchoredPopupAsync(token);
        await dismissedPopup.PressAsync(GubbTestKey.Escape, token);
        await opener.ExpectFocusedAsync(token);
        RequireText(await ordinaryField.ReadTextStateAsync(token), initialText, "ordinary TextBox after popup Escape");
    }

    private static async Task<InstanceResult> ExerciseAsync(Func<string, GubbTestElement> byId,
        Func<GubbTestKey, Task> press, Func<GubbTestChord, Task> chord,
        GubbTestElement readback, GubbTestElement clipboardStatus, string scope, int applyNumber,
        CancellationToken token)
    {
        GubbTestElement field = byId("popup-controls-text-box");
        const string startingText = "0123456789abcdefghijklmnopqrst";
        GubbTestTextState initialField = await field.ReadTextStateAsync(token);
        RequireText(initialField, startingText, "initial TextBox");

        await field.ClickAsync(token);
        GubbTestTextState clickedField = await field.ReadTextStateAsync(token);
        if (clickedField.CaretIndex is not { } fieldCaret || fieldCaret is <= 0 || fieldCaret >= startingText.Length)
            throw new InvalidOperationException($"The centre click did not place an interior TextBox caret: {clickedField}.");
        await chord(GubbTestChord.ShiftHome);
        GubbTestTextState selectedField = await field.ReadTextStateAsync(token);
        if (selectedField.SelectionStart != 0 || selectedField.SelectionLength != fieldCaret)
            throw new InvalidOperationException($"Shift+Home did not select exactly from the measured caret to the start: {selectedField}.");
        string fieldSelection = SelectedText(selectedField, "TextBox click and Shift+Home");
        if (fieldSelection.Length == 0)
            throw new InvalidOperationException("The measured TextBox click did not leave an interior range for Shift+Home.");
        await chord(GubbTestChord.ControlC);
        await chord(GubbTestChord.ControlA);
        await field.TypeTextAsync(Replacement, token);
        await WaitForTextAsync(field, Replacement, "TextBox typing", token);
        await press(GubbTestKey.Enter);
        RequireText(await field.ReadTextStateAsync(token), Replacement, "TextBox submit");
        await chord(GubbTestChord.ControlA);
        await clipboardStatus.ExpectTextAsync($"Clipboard check succeeded for {scope} TextBox.", token);
        await ClipboardPasteAssertions.RequireFocusedSelectionAsync(field, Replacement, "TextBox",
            $"{scope} TextBox", token);
        await chord(GubbTestChord.ControlV);
        await ClipboardPasteAssertions.WaitForPasteAsync(field, fieldSelection, Replacement, "TextBox",
            $"{scope} TextBox", token);

        GubbTestElement slider = byId("popup-controls-slider");
        await slider.ClickAsync(token);
        await press(GubbTestKey.Home);
        GubbTestSliderState sliderMinimum = await slider.ReadSliderStateAsync(token);
        if (sliderMinimum.Value != sliderMinimum.Minimum)
            throw new InvalidOperationException("Slider Home did not select its minimum.");
        await press(GubbTestKey.Right);
        GubbTestSliderState sliderStep = await slider.ReadSliderStateAsync(token);
        if (sliderStep.Value != Math.Min(sliderMinimum.Maximum, sliderMinimum.Value + 2) || !sliderStep.Focused)
            throw new InvalidOperationException("Slider Right did not move its focused value by the configured two-unit step.");
        await press(GubbTestKey.End);
        GubbTestSliderState sliderMaximum = await slider.ReadSliderStateAsync(token);
        if (sliderMaximum.Value != sliderMaximum.Maximum)
            throw new InvalidOperationException("Slider End did not select its maximum.");

        GubbTestElement range = byId("popup-controls-range");
        await range.ClickAsync(token);
        GubbTestRangeSliderState rangeStart = await range.ReadRangeSliderStateAsync(token);
        await press(GubbTestKey.Up);
        await press(GubbTestKey.Right);
        GubbTestRangeSliderState upperMoved = await range.ReadRangeSliderStateAsync(token);
        if (upperMoved.LowerValue != rangeStart.LowerValue ||
            upperMoved.UpperValue != Math.Min(rangeStart.Maximum, rangeStart.UpperValue + 2))
            throw new InvalidOperationException("RangeSlider Up and Right did not move only the upper end by its configured two-unit step.");
        await press(GubbTestKey.Down);
        await press(GubbTestKey.Left);
        GubbTestRangeSliderState lowerMoved = await range.ReadRangeSliderStateAsync(token);
        if (lowerMoved.LowerValue != Math.Max(upperMoved.Minimum, upperMoved.LowerValue - 2) ||
            lowerMoved.UpperValue != upperMoved.UpperValue)
            throw new InvalidOperationException("RangeSlider Down and Left did not move only the lower end by its configured two-unit step.");

        GubbTestElement editor = byId("popup-controls-editor");
        GubbTestTextState initialEditor = await editor.ReadTextStateAsync(token);
        if (initialEditor.Kind != "TextEditor" || initialEditor.Text is null)
            throw new InvalidOperationException("The TextEditor did not expose its initial text state.");

        GubbTestTextEditorScrollState editorStart = await editor.ReadTextEditorScrollAsync(token);
        if (editorStart.WordWrap || !editorStart.VerticalBarVisible || !editorStart.HorizontalBarVisible ||
            editorStart.VerticalUpperBound <= 0 || editorStart.HorizontalUpperBound <= 0)
            throw new InvalidOperationException($"The popup TextEditor did not have both expected scroll ranges: {editorStart}.");
        double textVerticalInput = await editor.WheelAsync(GubbTestWheelAxis.Vertical, -1, token);
        GubbTestTextEditorScrollState editorVertical = await editor.ReadTextEditorScrollAsync(token);
        double textVerticalMovement = editorVertical.VerticalOffset - editorStart.VerticalOffset;
        if (textVerticalInput == 0 || textVerticalMovement <= 0 ||
            OperatingSystem.IsLinux() && Math.Abs(textVerticalMovement - Math.Abs(textVerticalInput)) > 0.1 ||
            editorVertical.HorizontalOffset != editorStart.HorizontalOffset)
            throw new InvalidOperationException($"One vertical TextEditor wheel did not move only the vertical offset: {editorStart} -> {editorVertical}.");
        if (OperatingSystem.IsWindows())
        {
            // This unwrapped sample uses the default line height and has a positive scroll range.
            int unwrappedLineCount = initialEditor.Text.Count(character => character == '\n') + 1;
            double measuredLineHeight = (editorStart.ViewportHeight + editorStart.VerticalUpperBound) / unwrappedLineCount;
            double expectedVerticalMovement = Math.Min(measuredLineHeight * 3,
                editorStart.VerticalUpperBound - editorStart.VerticalOffset);
            if (Math.Abs(textVerticalMovement - expectedVerticalMovement) > 0.1)
                throw new InvalidOperationException($"One Win32 vertical TextEditor detent should move three measured lines, clamped to the committed range: expected {expectedVerticalMovement:0.##}, observed {textVerticalMovement:0.##}.");
        }
        double textHorizontalInput = await editor.WheelAsync(GubbTestWheelAxis.Horizontal, 1, token);
        GubbTestTextEditorScrollState editorHorizontal = await editor.ReadTextEditorScrollAsync(token);
        double textHorizontalMovement = editorHorizontal.HorizontalOffset - editorVertical.HorizontalOffset;
        double expectedTextHorizontalMovement = OperatingSystem.IsLinux() ? Math.Abs(textHorizontalInput) : 24;
        if (textHorizontalInput == 0 || textHorizontalMovement <= 0 ||
            Math.Abs(textHorizontalMovement - expectedTextHorizontalMovement) > 0.1 ||
            editorHorizontal.VerticalOffset != editorVertical.VerticalOffset)
            throw new InvalidOperationException($"One horizontal TextEditor wheel did not move only the horizontal offset: {editorVertical} -> {editorHorizontal}.");

        await editor.ClickAsync(token);
        await chord(GubbTestChord.ShiftHome);
        GubbTestTextState selectedEditor = await editor.ReadTextStateAsync(token);
        string editorSelection = SelectedText(selectedEditor, "TextEditor click and Shift+Home");
        if (editorSelection.Length == 0)
            throw new InvalidOperationException("The measured TextEditor click did not leave a range for Shift+Home.");
        await chord(GubbTestChord.ControlC);
        await chord(GubbTestChord.ControlA);
        await editor.TypeTextAsync(EditorReplacement, token);
        await WaitForTextAsync(editor, EditorReplacement, "TextEditor typing", token);
        await chord(GubbTestChord.ControlA);
        await clipboardStatus.ExpectTextAsync($"Clipboard check succeeded for {scope} TextEditor.", token);
        await ClipboardPasteAssertions.RequireFocusedSelectionAsync(editor, EditorReplacement, "TextEditor",
            $"{scope} TextEditor", token);
        await chord(GubbTestChord.ControlV);
        await ClipboardPasteAssertions.WaitForPasteAsync(editor, editorSelection, EditorReplacement,
            "TextEditor", $"{scope} TextEditor", token);

        double panelVerticalInput = await byId("popup-controls-scroll-row-2")
            .WheelAsync(GubbTestWheelAxis.Vertical, -1, token);
        double panelHorizontalInput = await byId("popup-controls-scroll-row-3")
            .WheelAsync(GubbTestWheelAxis.Horizontal, 1, token);
        if (panelVerticalInput == 0 || panelHorizontalInput == 0)
            throw new InvalidOperationException("The ScrollPanel did not receive both requested wheel axes.");

        GubbTestElement apply = byId("popup-controls-apply");
        bool focused = false;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            if ((await apply.ReadStateAsync(token)).Focused == true)
            {
                focused = true;
                break;
            }
            await press(GubbTestKey.Tab);
        }
        if (!focused) throw new InvalidOperationException("Tab did not reach the Apply button within twelve controls.");
        await press(GubbTestKey.Enter);

        GubbTestTextState report = await readback.ReadTextStateAsync(token);
        string appliedPrefix = $"Applied {applyNumber}: ";
        if (report.Text is not { } result || !result.StartsWith(appliedPrefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"The owner did not publish the expected Apply result for {scope}.");

        string appliedValues = result[appliedPrefix.Length..];
        RequireField(appliedValues, "text", fieldSelection);
        RequireField(appliedValues, "slider", sliderMaximum.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        RequireField(appliedValues, "range", $"{lowerMoved.LowerValue}-{lowerMoved.UpperValue}");
        RequireField(appliedValues, "editor", editorSelection.Replace("\n", "|", StringComparison.Ordinal));
        RequireField(appliedValues, "focus", "popup-controls-apply");

        string[] counts = Field(result, "events").Split('/');
        if (counts.Length != 5 || counts[0] != "1" || counts[1] == "0" || counts[2] == "0" ||
            counts[3] == "0" || counts[4] != "2")
            throw new InvalidOperationException($"Expected one TextBox submit and two ScrollPanel wheel observations, observed {Field(result, "events")}.");

        string[] wheel = Field(result, "wheel").Split(',');
        if (wheel.Length != 2 || !double.TryParse(wheel[0], System.Globalization.CultureInfo.InvariantCulture, out double horizontalWheel) ||
            !double.TryParse(wheel[1], System.Globalization.CultureInfo.InvariantCulture, out double verticalWheel) ||
            horizontalWheel == 0 || verticalWheel == 0)
            throw new InvalidOperationException($"Expected the ScrollPanel to receive both wheel axes, observed {Field(result, "wheel")}.");

        string scrollField = Field(result, "scroll");
        string[] offsets = scrollField.Split(',');
        if (offsets.Length != 2 || !double.TryParse(offsets[0], System.Globalization.CultureInfo.InvariantCulture, out double verticalOffset) ||
            !double.TryParse(offsets[1], System.Globalization.CultureInfo.InvariantCulture, out double horizontalOffset) ||
            verticalOffset <= 0 || horizontalOffset <= 0)
            throw new InvalidOperationException($"Expected vertical and horizontal ScrollPanel offsets after their separate wheel inputs; observed {scrollField}.");
        double expectedVerticalOffset = OperatingSystem.IsLinux() ? Math.Abs(panelVerticalInput) : 48;
        double expectedHorizontalOffset = OperatingSystem.IsLinux() ? Math.Abs(panelHorizontalInput) : 48;
        if (Math.Abs(verticalOffset - expectedVerticalOffset) > 0.1 ||
            Math.Abs(horizontalOffset - expectedHorizontalOffset) > 0.1)
            throw new InvalidOperationException($"ScrollPanel offsets did not match the actual platform wheel distance: expected ({expectedVerticalOffset},{expectedHorizontalOffset}), observed ({verticalOffset},{horizontalOffset}).");

        Console.WriteLine($"Popup-controls instance: {result}");
        Console.WriteLine($"TextEditor offsets: start=({editorStart.VerticalOffset:0.##},{editorStart.HorizontalOffset:0.##}), vertical=({editorVertical.VerticalOffset:0.##},{editorVertical.HorizontalOffset:0.##}), both=({editorHorizontal.VerticalOffset:0.##},{editorHorizontal.HorizontalOffset:0.##}); wheel={textVerticalInput:0.##},{textHorizontalInput:0.##}");
        return new InstanceResult(result, textVerticalMovement, textHorizontalMovement);
    }

    private static string Field(string report, string name)
    {
        string prefix = name + "=";
        string? item = report.Split("; ").FirstOrDefault(part => part.StartsWith(prefix, StringComparison.Ordinal));
        return item is null ? string.Empty : item[prefix.Length..];
    }

    private static void RequireField(string report, string name, string expected)
    {
        string actual = Field(report, name);
        if (actual != expected)
            throw new InvalidOperationException($"Apply field '{name}' did not match the expected {expected.Length}-character value (observed {actual.Length} characters).");
    }

    private static string SelectedText(GubbTestTextState state, string operation)
    {
        if (state.Text is not { } text || state.SelectionStart is not { } start ||
            state.SelectionLength is not { } length || start < 0 || length < 0 || start + length > text.Length)
            throw new InvalidOperationException($"{operation} did not expose a valid selection: {state}.");
        return text.Substring(start, length);
    }

    private static void RequireText(GubbTestTextState state, string expected, string operation)
    {
        if (state.Text != expected || state.TextLength != expected.Length)
            throw new InvalidOperationException($"{operation} expected '{expected}', observed {state}.");
    }

    private static async Task WaitForTextAsync(GubbTestElement element, string expected,
        string operation, CancellationToken token)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(2);
        TimeSpan interval = TimeSpan.FromMilliseconds(30);
        Stopwatch elapsed = Stopwatch.StartNew();

        while (elapsed.Elapsed < timeout)
        {
            token.ThrowIfCancellationRequested();
            GubbTestTextState state = await element.ReadTextStateAsync(token);
            if (state.Text == expected && state.TextLength == expected.Length)
                return;

            if (state.Text is not { } current || !expected.StartsWith(current, StringComparison.Ordinal))
                throw new InvalidOperationException($"{operation} expected a prefix of '{expected}' while typing, observed {state}.");

            await Task.Delay(interval, token);
        }

        throw new TimeoutException($"{operation} did not reach the expected text within {timeout.TotalSeconds:0} seconds.");
    }

}
