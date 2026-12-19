using Gubb.UiPilot;

internal static class ComboBoxPopupCase
{
    private const string InitialSelection = "Text: \"\"; SelectedIndex: -1";
    private const string CommittedSelection = "Text: \"Beta\"; SelectedIndex: 3";

    internal static async Task<GubbTestReceipt> RunAsync(string executable, CancellationToken token)
    {
        GubbTestComboBoxPopupActionResult? staleAction = null;
        GubbTestComboBoxActionResult? scopeAction = null;
        GubbTestComboBoxActionResult? successorDismissal = null;
        GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, cancellation) =>
        {
            GubbTestWindow window = app.MainWindow;
            GubbTestComboBox combo = window.ById("combo-box-primary").AsComboBox();
            GubbTestElement selection = window.ById("combo-box-selection");
            GubbTestComboBoxSelection initial = await combo.ReadSelectionAsync(cancellation);
            if (initial is not { SelectedIndex: -1, SelectedItem: null })
                throw new InvalidDataException("The initial committed ComboBox selection was not empty.");

            await combo.OpenAsync(cancellation);
            GubbTestComboBoxOption firstBeta = await combo.ReadOptionAsync("Beta", cancellation);
            if (firstBeta.Index != 3) throw new InvalidDataException("The unique Beta row did not resolve to ComboBox index 3.");
            GubbTestComboBoxActionResult down = await combo.PressAsync(firstBeta, GubbTestKey.Down, cancellation);
            if (down is not { InputSent: true, Status: "pressed" }) throw new InvalidOperationException("Down was not sent to the current popup.");
            GubbTestComboBoxOption tentativeBeta = await combo.ReadOptionAsync("Beta", cancellation);
            if (tentativeBeta.TentativeIndex == firstBeta.TentativeIndex)
                throw new InvalidDataException("Native Down did not move the tentative ComboBox row.");
            GubbTestComboBoxSelection tentativeSelection = await combo.ReadSelectionAsync(cancellation);
            if (tentativeSelection is not { SelectedIndex: -1, SelectedItem: null })
                throw new InvalidDataException("Tentative Down changed the committed ComboBox selection.");
            scopeAction = await window.ById("combo-box-selection").AsComboBox()
                .ClickAsync(firstBeta, cancellation);
            if (scopeAction is not { InputSent: false, Status: "refused-owner-scope" })
                throw new InvalidOperationException("A locator from another ComboBox tester scope was not refused before input.");
            await combo.PressAsync(firstBeta, GubbTestKey.Escape, cancellation);
            await selection.ExpectTextAsync(InitialSelection, cancellation);

            await combo.OpenAsync(cancellation);
            GubbTestComboBoxOption currentBeta = await combo.ReadOptionAsync("Beta", cancellation);
            if (currentBeta.Index != 3) throw new InvalidDataException("The reopened unique Beta row did not resolve to ComboBox index 3.");
            if (currentBeta.PopupGeneration == firstBeta.PopupGeneration)
                throw new InvalidDataException("Reopening the ComboBox reused a popup generation.");
            GubbTestComboBoxActionResult committed = await combo.ClickAsync(currentBeta, cancellation);
            if (committed is not { InputSent: true, Status: "clicked" })
                throw new InvalidOperationException("The unique visible Beta row did not receive its admitted native click.");
            await selection.ExpectTextAsync(CommittedSelection, cancellation);
            GubbTestComboBoxSelection selectedBeta = await combo.ReadSelectionAsync(cancellation);
            if (selectedBeta is not { SelectedIndex: 3, SelectedItem: "Beta" })
                throw new InvalidDataException("The committed typed ComboBox selection did not report Beta at index 3.");

            await combo.OpenAsync(cancellation);
            GubbTestComboBoxOption successorBeta = await combo.ReadOptionAsync("Beta", cancellation);
            if (successorBeta.PopupGeneration == currentBeta.PopupGeneration)
                throw new InvalidDataException("A successor popup reused the committed popup generation.");
            GubbTestComboBoxActionResult stale = await combo.ClickAsync(currentBeta, cancellation);
            staleAction = new GubbTestComboBoxPopupActionResult(stale.InputSent, stale.Status,
                stale.ObservedPopupGeneration, stale.Detail);
            if (staleAction is not { InputSent: false, Status: "refused-stale-generation" } ||
                staleAction.ObservedPopupGeneration != successorBeta.PopupGeneration)
                throw new InvalidOperationException("A stale popup row locator was not refused before native input.");

            successorDismissal = await combo.PressAsync(successorBeta, GubbTestKey.Escape, cancellation);
            if (successorDismissal is not { InputSent: true, Status: "pressed" })
                throw new InvalidOperationException("Escape did not close the current popup after the stale row refusal.");
            await selection.ExpectTextAsync(CommittedSelection, cancellation);
            GubbTestComboBoxSelection afterStaleRefusal = await combo.ReadSelectionAsync(cancellation);
            if (afterStaleRefusal is not { SelectedIndex: 3, SelectedItem: "Beta" })
                throw new InvalidDataException("The stale row refusal changed the committed ComboBox selection.");
        }, new GubbTestOptions { Arguments = ["--combo-box"], AllowInitialCaptionClick = true }, token);

        if (receipt.Outcome != "passed" || receipt.ChildExitCode != 0 || !receipt.CloseRequested ||
            staleAction is not { InputSent: false, Status: "refused-stale-generation" } ||
            staleAction.ObservedPopupGeneration is null || receipt.Steps.Count == 0 ||
            scopeAction is not { InputSent: false, Status: "refused-owner-scope" } ||
            successorDismissal is not { InputSent: true, Status: "pressed" } ||
            !receipt.Steps.Any(step => step is { Action: "ComboBox popup locator scope check", Status: "refused-owner-scope",
                AttemptedInputEvents: 0, InsertedInputEvents: 0 }) ||
            !receipt.Steps.Any(step => step is { Action: "private ComboBox popup row click", Status: "refused-stale-generation",
                AttemptedInputEvents: 0, InsertedInputEvents: 0 }) ||
            !receipt.Steps.Any(step => step is { Action: "private ComboBox popup key Escape", Status: "ok",
                AttemptedInputEvents: 2, InsertedInputEvents: 2 }))
        {
            var error = new InvalidDataException("The ComboBox popup case did not retain its stale refusal, successor dismissal and normal child close receipts.");
            error.Data["Gubb.UiPilot.Receipt"] = receipt;
            throw error;
        }
        return receipt;
    }
}
