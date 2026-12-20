using Gubb.UiPilot;

internal static class SliderValueCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement slider = window.ById("slider-input");
        GubbTestElement readout = window.ById("slider-readout");

        GubbTestSliderState initial = await slider.ReadSliderStateAsync(token);
        Require(initial == new GubbTestSliderState(-50, 150, 50, true, false, true),
            $"Unexpected initial Slider state: {initial}.");
        await readout.ExpectTextAsync("Value: 50", token);

        await slider.ClickAsync(token);
        GubbTestSliderState focused = await slider.ReadSliderStateAsync(token);
        Require(focused.Focused, "The Slider did not retain focus after its admitted click.");
        await slider.PressSliderArrowAsync(GubbTestKey.Right, token);
        await readout.ExpectTextAsync("Value: 55", token);
        GubbTestSliderState changed = await slider.ReadSliderStateAsync(token);
        Require(changed.Value == 55, $"Right arrow produced Slider value {changed.Value}, expected 55.");

        await ClickNamedAsync(window, "slider-default-range", token);
        await readout.ExpectTextAsync("Value: 50", token);
        GubbTestSliderState reset = await slider.ReadSliderStateAsync(token);
        Require(reset.Minimum == 0 && reset.Maximum == 100 && reset.Value == 50,
            $"The app model reset did not restore 0..100 at value 50: {reset}.");

        await slider.DragSliderToAsync(60, token);
        await readout.ExpectTextAsync("Value: 60", token);
        GubbTestSliderState dragged = await slider.ReadSliderStateAsync(token);
        Require(dragged.Value == 60, $"The admitted Slider drag produced value {dragged.Value}, expected 60.");
        await ClickNamedAsync(window, "slider-default-range", token);
        await readout.ExpectTextAsync("Value: 50", token);

        await slider.ClickAsync(token);
        for (int step = 0; step < 10; step++)
            await slider.PressSliderArrowAsync(GubbTestKey.Right, token);
        await readout.ExpectTextAsync("Value: 100", token);
        GubbTestSliderState atMaximum = await slider.ReadSliderStateAsync(token);
        Require(atMaximum.Value == 100, $"The Slider did not reach its maximum through admitted arrows: {atMaximum}.");

        // This succeeds as delivered input but leaves the model at its upper boundary.
        await slider.PressSliderArrowAsync(GubbTestKey.Right, token);
        await readout.ExpectTextAsync("Value: 100", token);
        GubbTestSliderState boundaryNoOp = await slider.ReadSliderStateAsync(token);
        Require(boundaryNoOp.Value == 100 && boundaryNoOp.Enabled && boundaryNoOp.Focused,
            $"The delivered maximum-boundary arrow changed or lost the Slider state: {boundaryNoOp}.");

        await ClickNamedAsync(window, "slider-default-range", token);
        await readout.ExpectTextAsync("Value: 50", token);

        await ClickNamedAsync(window, "slider-toggle-enabled", token);
        GubbTestSliderState disabled = await slider.ReadSliderStateAsync(token);
        Require(!disabled.Enabled && !disabled.PointerCandidateEligible && disabled.Value == 50,
            $"Disabling the Slider changed its value or left it pointer-admitted: {disabled}.");
    }

    internal static void RequireMaximumArrowDelivered(GubbTestReceipt receipt)
    {
        int maximumObserved = receipt.Steps.TakeWhile(step =>
            step.Action != "expect text" || step.ExpectedText != "Value: 100").Count();
        GubbTestStep? boundaryArrow = maximumObserved == receipt.Steps.Count
            ? null
            : receipt.Steps.Skip(maximumObserved + 1)
                .TakeWhile(step => step.Action != "click")
                .FirstOrDefault(step => step.Action == "press Slider arrow");
        if (boundaryArrow is { Phase: "complete", AttemptedInputEvents: 2, InsertedInputEvents: 2 })
            return;

        var error = new InvalidOperationException($"The maximum-boundary Slider arrow was not delivered as a successful no-op (phase={boundaryArrow?.Phase ?? "missing"}, attempted={boundaryArrow?.AttemptedInputEvents ?? 0}, inserted={boundaryArrow?.InsertedInputEvents ?? 0}).");
        GubbTest.AttachReceipt(error, receipt);
        throw error;
    }

    private static async Task ClickNamedAsync(GubbTestWindow window, string id, CancellationToken token)
    {
        GubbTestElement button = window.ById(id);
        GubbTestControlState state = await button.ReadStateAsync(token);
        Require(state is { Status: GubbTestControlStateStatus.Present, Kind: "Button", Enabled: true, Visible: true },
            $"Action '{id}' is not a present, enabled button.");
        await button.ClickAsync(token);
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }
}
