using Gubb.UiPilot;

internal static class HeldKeyControlsCase
{
    private static readonly TimeSpan HoldDuration = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan ReleaseCheckDelay = TimeSpan.FromMilliseconds(200);

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token);
        if (geometry.Host != "Wayland")
            throw new InvalidOperationException($"Held-key acceptance requires native Wayland, observed {geometry.Host}.");

        await RequireSliderRepeatsAsync(window, token);
        await RequireRangeSliderRepeatsAsync(window, token);
        await RequireScrollBarRepeatsAsync(window, token);
        await HeldTextKeyControlsCase.RunAsync(window, token);
        await RequireSliderRepeatStopsAfterFocusChangesAsync(window, token);
        await RequireSliderRepeatStopsInPopupAsync(window, token);
    }

    private static async Task RequireSliderRepeatsAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement slider = window.ById("popup-controls-slider");
        await slider.ClickAsync(token);
        GubbTestSliderState beforeHold = await slider.ReadSliderStateAsync(token);
        if (!beforeHold.Focused || beforeHold.Value >= beforeHold.Maximum - 2)
            throw new InvalidOperationException($"The ordinary Slider did not receive focus with room to move: {beforeHold}.");

        await window.HoldKeyAsync(GubbTestKey.Right, HoldDuration, token);
        GubbTestSliderState afterHold = await slider.ReadSliderStateAsync(token);
        if (afterHold.Value <= beforeHold.Value + 2 || !afterHold.Focused)
            throw new InvalidOperationException($"Held Right did not repeat movement on the focused Slider: {beforeHold} -> {afterHold}.");

        await Task.Delay(ReleaseCheckDelay, token);
        GubbTestSliderState afterRelease = await slider.ReadSliderStateAsync(token);
        if (afterRelease != afterHold)
            throw new InvalidOperationException($"The Slider continued moving after key release: {afterHold} -> {afterRelease}.");
    }

    private static async Task RequireRangeSliderRepeatsAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement range = window.ById("popup-controls-range");
        await range.ClickAsync(token);
        GubbTestRangeSliderState clicked = await range.ReadRangeSliderStateAsync(token);

        await window.HoldKeyAsync(GubbTestKey.Up, HoldDuration, token);
        GubbTestRangeSliderState afterUp = await range.ReadRangeSliderStateAsync(token);
        RequireSameEnds(clicked, afterUp, "held Up selected a RangeSlider end");

        await window.PressAsync(GubbTestKey.Right, token);
        GubbTestRangeSliderState upperAfterStep = await range.ReadRangeSliderStateAsync(token);
        if (upperAfterStep.LowerValue != afterUp.LowerValue ||
            upperAfterStep.UpperValue != afterUp.UpperValue + 2)
            throw new InvalidOperationException($"Up did not select the upper RangeSlider end: {afterUp} -> {upperAfterStep}.");

        await window.HoldKeyAsync(GubbTestKey.Right, HoldDuration, token);
        GubbTestRangeSliderState upperAfterHold = await range.ReadRangeSliderStateAsync(token);
        if (upperAfterHold.LowerValue != upperAfterStep.LowerValue ||
            upperAfterHold.UpperValue <= upperAfterStep.UpperValue + 2)
            throw new InvalidOperationException($"Held Right did not repeat movement on only the selected upper RangeSlider end: {upperAfterStep} -> {upperAfterHold}.");
        await RequireRangeStableAfterReleaseAsync(range, upperAfterHold, token, "upper-end Right");

        await window.HoldKeyAsync(GubbTestKey.Down, HoldDuration, token);
        GubbTestRangeSliderState afterDown = await range.ReadRangeSliderStateAsync(token);
        RequireSameEnds(upperAfterHold, afterDown, "held Down selected a RangeSlider end");

        await window.PressAsync(GubbTestKey.Left, token);
        GubbTestRangeSliderState lowerAfterStep = await range.ReadRangeSliderStateAsync(token);
        if (lowerAfterStep.LowerValue != afterDown.LowerValue - 2 ||
            lowerAfterStep.UpperValue != afterDown.UpperValue)
            throw new InvalidOperationException($"Down did not select the lower RangeSlider end: {afterDown} -> {lowerAfterStep}.");

        await window.HoldKeyAsync(GubbTestKey.Left, HoldDuration, token);
        GubbTestRangeSliderState lowerAfterHold = await range.ReadRangeSliderStateAsync(token);
        if (lowerAfterHold.LowerValue >= lowerAfterStep.LowerValue - 2 ||
            lowerAfterHold.UpperValue != lowerAfterStep.UpperValue)
            throw new InvalidOperationException($"Held Left did not repeat movement on only the selected lower RangeSlider end: {lowerAfterStep} -> {lowerAfterHold}.");
        await RequireRangeStableAfterReleaseAsync(range, lowerAfterHold, token, "lower-end Left");
    }

    private static async Task RequireScrollBarRepeatsAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement bar = window.ById("popup-controls-scroll-bar");
        GubbTestElement row = window.ById("popup-controls-scroll-row-4");
        GubbTestElement apply = window.ById("popup-controls-apply");
        await apply.ClickAsync(token);

        GubbTestControlState applyFocused = await apply.ReadStateAsync(token);
        if (applyFocused is not { Status: GubbTestControlStateStatus.Present, Kind: "Button", Focused: true })
            throw new InvalidOperationException($"The Apply button did not receive focus before tabbing to the ScrollBar: {applyFocused}.");

        await window.PressChordAsync(GubbTestChord.ShiftTab, token);

        GubbTestControlState focused = await bar.ReadStateAsync(token);
        if (focused is not { Status: GubbTestControlStateStatus.Present, Kind: "ScrollBar", Focused: true })
            throw new InvalidOperationException($"Shift+Tab from the Apply button did not focus the preceding vertical ScrollBar: {focused}.");

        await window.PressAsync(GubbTestKey.Home, token);
        GubbTestControlState afterHome = await bar.ReadStateAsync(token);
        if (afterHome is not { Status: GubbTestControlStateStatus.Present, Kind: "ScrollBar", Focused: true })
            throw new InvalidOperationException($"The vertical ScrollBar lost focus after Home: {afterHome}.");

        GubbTestControlState beforeHold = await row.ReadStateAsync(token);
        if (beforeHold is not { Status: GubbTestControlStateStatus.Present, Bounds: { } initialBounds, Visible: true })
            throw new InvalidOperationException($"The ScrollBar proof row did not expose visible committed bounds after Home: {beforeHold}.");

        await window.HoldKeyAsync(GubbTestKey.Down, HoldDuration, token);
        GubbTestControlState afterHoldFocus = await bar.ReadStateAsync(token);
        if (afterHoldFocus is not { Status: GubbTestControlStateStatus.Present, Kind: "ScrollBar", Focused: true })
            throw new InvalidOperationException($"The vertical ScrollBar lost focus during held Down: {afterHoldFocus}.");

        GubbTestControlState afterHold = await row.ReadStateAsync(token);
        if (afterHold.Bounds is not { } heldBounds || initialBounds.Top - heldBounds.Top <= 48)
            throw new InvalidOperationException($"Held Down moved the uncut ScrollBar proof row by no more than one 48px step: row top {initialBounds.Top} -> {afterHold.Bounds?.Top}.");

        await Task.Delay(ReleaseCheckDelay, token);
        GubbTestControlState afterRelease = await row.ReadStateAsync(token);
        if (afterRelease.Bounds?.Top != heldBounds.Top)
            throw new InvalidOperationException($"The ScrollBar continued moving after key release: row top {heldBounds.Top} -> {afterRelease.Bounds?.Top}.");

        GubbTestControlState settledFocus = await bar.ReadStateAsync(token);
        if (settledFocus is not { Status: GubbTestControlStateStatus.Present, Kind: "ScrollBar", Focused: true })
            throw new InvalidOperationException($"The vertical ScrollBar lost focus after held Down was released: {settledFocus}.");

        await RequireScrollBarTerminalRepeatAsync(window, bar, token);
    }

    private static async Task RequireScrollBarTerminalRepeatAsync(GubbTestWindow window, GubbTestElement bar,
        CancellationToken token)
    {
        await window.PressAsync(GubbTestKey.End, token);
        GubbTestControlState atEnd = await bar.ReadStateAsync(token);
        GubbTestControlState lastRowAtEnd = await window.ById("popup-controls-scroll-row-99").ReadStateAsync(token);
        if (atEnd is not { Status: GubbTestControlStateStatus.Present, Kind: "ScrollBar", Focused: true } ||
            lastRowAtEnd is not { Status: GubbTestControlStateStatus.Present, Visible: true, Bounds: { } endBounds })
            throw new InvalidOperationException($"End did not focus the vertical ScrollBar at its terminal position: bar {atEnd}, last row {lastRowAtEnd}.");

        await window.PressAsync(GubbTestKey.Up, token);
        await window.PressAsync(GubbTestKey.Up, token);
        GubbTestControlState twoStepsUp = await window.ById("popup-controls-scroll-row-99").ReadStateAsync(token);
        if (twoStepsUp is not { Status: GubbTestControlStateStatus.Present, Bounds: { } twoStepsUpBounds } ||
            twoStepsUpBounds.Top <= endBounds.Top)
            throw new InvalidOperationException($"Two Up steps did not move the last row away from the ScrollBar's terminal position: end {endBounds}, observed {twoStepsUp}.");

        await window.HoldKeyAsync(GubbTestKey.Down, HoldDuration, token);
        GubbTestControlState afterTerminalHold = await window.ById("popup-controls-scroll-row-99").ReadStateAsync(token);
        GubbTestControlState terminalFocus = await bar.ReadStateAsync(token);
        if (afterTerminalHold is not { Status: GubbTestControlStateStatus.Present, Bounds: { } terminalBounds } ||
            terminalBounds.Top >= twoStepsUpBounds.Top || terminalBounds.Top != endBounds.Top ||
            terminalFocus is not { Status: GubbTestControlStateStatus.Present, Kind: "ScrollBar", Focused: true })
            throw new InvalidOperationException($"Held Down did not move back to and clamp at the ScrollBar end: end {endBounds}, two steps up {twoStepsUpBounds}, after hold {afterTerminalHold}, focus {terminalFocus}.");

        await Task.Delay(ReleaseCheckDelay, token);
        GubbTestControlState afterTerminalRelease = await window.ById("popup-controls-scroll-row-99").ReadStateAsync(token);
        if (afterTerminalRelease is not { Status: GubbTestControlStateStatus.Present, Bounds: { } releasedBounds } ||
            releasedBounds.Top != terminalBounds.Top)
            throw new InvalidOperationException($"The ScrollBar moved after the terminal held Down was released: {terminalBounds.Top} -> {afterTerminalRelease.Bounds?.Top}.");

        await window.PressAsync(GubbTestKey.Up, token);
        GubbTestControlState movedAwayAfterRelease = await window.ById("popup-controls-scroll-row-99").ReadStateAsync(token);
        if (movedAwayAfterRelease is not { Status: GubbTestControlStateStatus.Present, Bounds: { } movedAwayBounds } ||
            movedAwayBounds.Top <= terminalBounds.Top)
            throw new InvalidOperationException($"A fresh Up after releasing terminal held Down did not move away from the end: {terminalBounds} -> {movedAwayAfterRelease.Bounds}.");
    }

    private static async Task RequireSliderRepeatStopsAfterFocusChangesAsync(GubbTestWindow window,
        CancellationToken token)
    {
        GubbTestElement arm = window.ById("popup-controls-arm-held-slider-focus-change");
        GubbTestElement slider = window.ById("popup-controls-slider");
        GubbTestElement field = window.ById("popup-controls-text-box");
        await arm.ClickAsync(token);

        GubbTestSliderState beforeHold = await slider.ReadSliderStateAsync(token);
        if (!beforeHold.Focused || beforeHold.Value >= beforeHold.Maximum)
            throw new InvalidOperationException($"The test-proof Slider did not receive focus in an in-range state: {beforeHold}.");

        await window.HoldKeyAsync(GubbTestKey.Right, HoldDuration, token);
        GubbTestSliderState afterHold = await slider.ReadSliderStateAsync(token);
        GubbTestTextState transferredFocus = await field.ReadTextStateAsync(token);
        GubbTestControlState fieldState = await field.ReadStateAsync(token);
        if (afterHold.Value != beforeHold.Value + 4 || afterHold.Focused ||
            fieldState.Focused != true || transferredFocus.CaretIndex != 0)
            throw new InvalidOperationException($"The first repeated Slider Right should move focus to the TextBox and stop later repeats before they move its caret: slider {beforeHold} -> {afterHold}, TextBox state {fieldState}, text {transferredFocus}.");

        await Task.Delay(ReleaseCheckDelay, token);
        GubbTestSliderState afterRelease = await slider.ReadSliderStateAsync(token);
        GubbTestTextState settledFocus = await field.ReadTextStateAsync(token);
        GubbTestControlState settledFieldState = await field.ReadStateAsync(token);
        if (afterRelease != afterHold || settledFocus != transferredFocus || settledFieldState != fieldState)
            throw new InvalidOperationException($"State changed after the held Slider key was released: Slider {afterHold} -> {afterRelease}, TextBox {transferredFocus} -> {settledFocus}.");
    }

    private static async Task RequireSliderRepeatStopsInPopupAsync(GubbTestWindow window,
        CancellationToken token)
    {
        GubbTestElement arm = window.ById("popup-controls-arm-held-slider-popup");
        GubbTestElement slider = window.ById("popup-controls-slider");
        await arm.ClickAsync(token);

        GubbTestSliderState beforeHold = await slider.ReadSliderStateAsync(token);
        if (!beforeHold.Focused || beforeHold.Value > beforeHold.Maximum - 4)
            throw new InvalidOperationException($"The test-proof Slider did not receive focus with room for two small steps: {beforeHold}.");

        GubbTestAnchoredPopupScope popup = await window.HoldKeyIntoAnchoredPopupAsync(
            GubbTestKey.Right, HoldDuration, "popup-controls-held-slider-popup-field", token);
        GubbTestElement field = popup.ById("popup-controls-held-slider-popup-field");
        GubbTestControlState fieldState = await field.ReadStateAsync(token);
        GubbTestTextState popupText = await field.ReadTextStateAsync(token);
        if (fieldState is not { Status: GubbTestControlStateStatus.Present, Kind: "TextBox", Focused: true } ||
            popupText.Text != "popup draft" || popupText.CaretIndex != 0)
            throw new InvalidOperationException($"The popup TextBox should be focused with unchanged text and the caret at the start: popup {fieldState}, text {popupText}.");

        await popup.PressAsync(GubbTestKey.Escape, token);
        GubbTestSliderState afterEscape = await slider.ReadSliderStateAsync(token);
        if (afterEscape.Value != beforeHold.Value + 4)
            throw new InvalidOperationException($"The first repeated Slider Right should move the Slider exactly two small steps before the popup takes focus: {beforeHold} -> {afterEscape}.");

        await Task.Delay(ReleaseCheckDelay, token);
        GubbTestSliderState afterRelease = await slider.ReadSliderStateAsync(token);
        if (afterRelease != afterEscape)
            throw new InvalidOperationException($"The Slider changed after the popup was dismissed and the held key was released: {afterEscape} -> {afterRelease}.");
    }

    private static async Task RequireRangeStableAfterReleaseAsync(GubbTestElement range,
        GubbTestRangeSliderState expected, CancellationToken token, string movement)
    {
        await Task.Delay(ReleaseCheckDelay, token);
        GubbTestRangeSliderState afterRelease = await range.ReadRangeSliderStateAsync(token);
        if (afterRelease != expected)
            throw new InvalidOperationException($"RangeSlider {movement} continued after key release: {expected} -> {afterRelease}.");
    }

    private static void RequireSameEnds(GubbTestRangeSliderState expected,
        GubbTestRangeSliderState actual, string operation)
    {
        if (actual.LowerValue != expected.LowerValue || actual.UpperValue != expected.UpperValue)
            throw new InvalidOperationException($"{operation}: expected unchanged endpoints {expected}, observed {actual}.");
    }
}
