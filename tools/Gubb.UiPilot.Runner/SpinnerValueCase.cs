using Gubb.UiPilot;

internal static class SpinnerValueCase
{
    internal static async Task RunInputPageAsync(GubbTestWindow window,
        Func<GubbTestWindow, string, CancellationToken, Task> selectControlAsync, CancellationToken token)
    {
        GubbTestElement numeric = window.ById("gallery-number");
        GubbTestElement domain = window.ById("gallery-domain");

        await selectControlAsync(window, "numeric-up-down", token);
        GubbTestNumericUpDownState initialNumber = await numeric.ReadNumericUpDownStateAsync(token);
        Require(initialNumber.Value == 4m && initialNumber.Increment == 1m && initialNumber.Enabled,
            $"Unexpected initial NumericUpDown state: {initialNumber}.");

        await FocusEditorAsync(window, numeric, "gallery-number", token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        GubbTestNumericUpDownState draft = await numeric.ReadNumericUpDownStateAsync(token);
        Require(draft.Value == 4m && draft.EditorFocused,
            $"Typing a NumericUpDown draft should keep committed value 4 and editor focus: {draft}.");

        await window.PressAsync(GubbTestKey.Escape, token);
        GubbTestNumericUpDownState cancelledDraft = await numeric.ReadNumericUpDownStateAsync(token);
        Require(cancelledDraft.Value == 4m && cancelledDraft.EditorFocused,
            $"Escape should cancel the NumericUpDown draft and keep the editor focused: {cancelledDraft}.");
        await numeric.StepNumericUpDownAsync(GubbTestNumericDirection.Increase, token);
        GubbTestNumericUpDownState increased = await numeric.ReadNumericUpDownStateAsync(token);
        Require(increased.Value == 5m, $"NumericUpDown Up produced value {increased.Value}, expected 5.");
        await numeric.StepNumericUpDownAsync(GubbTestNumericDirection.Decrease, token);
        GubbTestNumericUpDownState restored = await numeric.ReadNumericUpDownStateAsync(token);
        Require(restored.Value == 4m, $"NumericUpDown Down produced value {restored.Value}, expected 4.");

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        await window.PressAsync(GubbTestKey.Enter, token);
        GubbTestNumericUpDownState committed = await numeric.ReadNumericUpDownStateAsync(token);
        Require(committed.Value == 7m && committed.EditorFocused,
            $"Enter should commit the NumericUpDown draft and keep the editor focused: {committed}.");
        await numeric.StepNumericUpDownAsync(GubbTestNumericDirection.Increase, token);
        GubbTestNumericUpDownState committedStep = await numeric.ReadNumericUpDownStateAsync(token);
        Require(committedStep.Value == 8m,
            $"NumericUpDown Up after committing 7 produced {committedStep.Value}, expected 8.");

        await selectControlAsync(window, "domain-up-down", token);
        GubbTestDomainUpDownState initialDomain = await domain.ReadDomainUpDownStateAsync(token);
        Require(initialDomain.SelectedIndex == 0 && initialDomain.ItemCount == 2 &&
            initialDomain.SelectedItem == "Local" && !initialDomain.SelectedItemOmitted && initialDomain.Enabled,
            $"Unexpected initial DomainUpDown state: {initialDomain}.");
        await FocusEditorAsync(window, domain, "gallery-domain", token);
        await domain.StepDomainUpDownAsync(GubbTestDomainDirection.Next, token);
        GubbTestDomainUpDownState next = await domain.ReadDomainUpDownStateAsync(token);
        Require(next.SelectedIndex == 1 && next.SelectedItem == "Remote",
            $"DomainUpDown Down did not select Remote: {next}.");
        await domain.StepDomainUpDownAsync(GubbTestDomainDirection.Previous, token);
        GubbTestDomainUpDownState previous = await domain.ReadDomainUpDownStateAsync(token);
        Require(previous.SelectedIndex == 0 && previous.SelectedItem == "Local",
            $"DomainUpDown Up did not restore Local: {previous}.");
    }

    private static async Task FocusEditorAsync(GubbTestWindow window, GubbTestElement element, string id,
        CancellationToken token)
    {
        for (int attempt = 0; attempt < 16; attempt++)
        {
            await window.PressAsync(GubbTestKey.Tab, token);
            bool focused = id switch
            {
                "gallery-number" => (await element.ReadNumericUpDownStateAsync(token)).EditorFocused,
                "gallery-domain" => (await element.ReadDomainUpDownStateAsync(token)).EditorFocused,
                _ => throw new InvalidOperationException("The spinner focus helper accepts only the gallery's two generated editors.")
            };
            if (focused) return;
        }
        throw new InvalidOperationException($"Tab traversal did not focus the generated editor for '{id}'.");
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }
}
