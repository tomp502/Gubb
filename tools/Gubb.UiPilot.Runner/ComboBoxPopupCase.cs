using Gubb.UiPilot;

internal static class ComboBoxPopupCase
{
    private const string InitialSelection = "Text: \"\"; SelectedIndex: -1";
    private const string CommittedSelection = "Text: \"Beta\"; SelectedIndex: 3";

    internal static async Task RunX11Async(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        var x11 = (X11GubbTestSession)window.Session;
        GubbTestComboBox combo = window.ById("combo-box-primary").AsComboBox();
        GubbTestElement selection = window.ById("combo-box-selection");
        await selection.ExpectTextAsync(InitialSelection, token);

        await combo.OpenAsync(token);
        GubbTestComboBoxOption beta = await combo.ReadOptionAsync("Beta", token);
        if (beta.Index != 3)
            throw new InvalidOperationException("The open popup did not expose Beta at index 3.");
        GubbTestComboBoxActionResult click = await combo.ClickAsync(beta, token);
        if (click is not { InputSent: true, Status: "clicked" })
            throw new InvalidOperationException($"The X11 popup refused Beta ({click.Status}). {click.Detail}");
        await selection.ExpectTextAsync(CommittedSelection, token);
        await x11.CheckIndependentClickAsync(token);

        await combo.OpenAsync(token);
        GubbTestComboBoxOption middle = await combo.ReadOptionAsync("Echo", token);
        await x11.WheelComboRowAsync(middle, -1, token);
        GubbTestComboBoxOption scrolled = await combo.ReadOptionAsync("Echo", token);
        if (scrolled.PopupGeneration != middle.PopupGeneration || scrolled.Row.Top >= middle.Row.Top)
            throw new InvalidOperationException("Wheel down did not move Echo up in the open popup.");
        await x11.WheelComboRowAsync(scrolled, 1, token);
        GubbTestComboBoxOption restored = await combo.ReadOptionAsync("Echo", token);
        if (restored.PopupGeneration != middle.PopupGeneration || restored.Row.Top != middle.Row.Top)
            throw new InvalidOperationException("Wheel up did not restore Echo in the same popup.");

        GubbTestComboBoxOption other = await combo.ReadOptionAsync("Amber", token);
        if (other.PopupGeneration == beta.PopupGeneration)
            throw new InvalidOperationException("The reopened ComboBox reused the retired popup.");
        await combo.PressAsync(other, GubbTestKey.Escape, token);
        await x11.CheckIndependentClickAsync(token);
        await selection.ExpectTextAsync(CommittedSelection, token);
        if (await combo.ReadSelectionAsync(token) is not { SelectedIndex: 3, SelectedItem: "Beta" })
            throw new InvalidOperationException("Cancelling the reopened ComboBox lost the committed selection.");
    }

    internal static async Task<GubbTestReceipt> RunAsync(string executable, CancellationToken token,
        bool heldKey)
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

            GubbTestComboBox dependent = window.ById("combo-box-dependent").AsComboBox();
            GubbTestComboBoxSelection southDepot = await dependent.ReadSelectionAsync(cancellation);
            if (southDepot is not { SelectedIndex: 0, SelectedItem: "South depot" })
                throw new InvalidDataException("Selecting Beta did not refresh the dependent ComboBox to South depot.");

            await dependent.OpenAsync(cancellation);
            GubbTestComboBoxOption southTerminalOption = await dependent.ReadOptionAsync("South terminal", cancellation);
            if (southTerminalOption.Index != 1)
                throw new InvalidDataException("South terminal did not resolve to dependent ComboBox index 1.");
            GubbTestComboBoxActionResult selectedSouthTerminal = await dependent.ClickAsync(southTerminalOption, cancellation);
            if (selectedSouthTerminal is not { InputSent: true, Status: "clicked" })
                throw new InvalidOperationException("The current South terminal option did not receive its admitted native click.");
            GubbTestComboBoxSelection southTerminal = await dependent.ReadSelectionAsync(cancellation);
            if (southTerminal is not { SelectedIndex: 1, SelectedItem: "South terminal" })
                throw new InvalidDataException("The dependent ComboBox did not commit South terminal.");


            await combo.OpenAsync(cancellation);
            GubbTestComboBoxOption alphaOption = await combo.ReadOptionAsync("Alpha", cancellation);
            if (alphaOption.Index != 0)
                throw new InvalidDataException("Alpha did not resolve to primary ComboBox index 0.");
            GubbTestComboBoxActionResult selectedAlpha = await combo.ClickAsync(alphaOption, cancellation);
            if (selectedAlpha is not { InputSent: true, Status: "clicked" })
                throw new InvalidOperationException("The current Alpha option did not receive its admitted native click.");
            await selection.ExpectTextAsync("Text: \"Alpha\"; SelectedIndex: 0", cancellation);
            GubbTestComboBoxSelection committedAlpha = await combo.ReadSelectionAsync(cancellation);
            if (committedAlpha is not { SelectedIndex: 0, SelectedItem: "Alpha" })
                throw new InvalidDataException("The primary ComboBox did not commit Alpha at index 0.");

            GubbTestComboBoxSelection northDepot = await dependent.ReadSelectionAsync(cancellation);
            if (northDepot is not { SelectedIndex: 0, SelectedItem: "North depot" })
                throw new InvalidDataException("Changing the primary selection to Alpha did not refresh the dependent ComboBox to North depot.");
            await dependent.OpenAsync(cancellation);
            GubbTestComboBoxOption northTerminalOption = await dependent.ReadOptionAsync("North terminal", cancellation);
            if (northTerminalOption.Index != 1)
                throw new InvalidDataException("North terminal did not resolve to dependent ComboBox index 1.");
            GubbTestComboBoxActionResult selectedNorthTerminal = await dependent.ClickAsync(northTerminalOption, cancellation);
            if (selectedNorthTerminal is not { InputSent: true, Status: "clicked" })
                throw new InvalidOperationException("The current North terminal option did not receive its admitted native click.");
            GubbTestComboBoxSelection northTerminal = await dependent.ReadSelectionAsync(cancellation);
            if (northTerminal is not { SelectedIndex: 1, SelectedItem: "North terminal" })
                throw new InvalidDataException("The dependent ComboBox did not commit North terminal.");

            GubbTestTarget primaryEditor = await combo.GetEditorAsync(cancellation);
            await primaryEditor.ClickAsync(cancellation);
            await primaryEditor.ExpectFocusedAsync(cancellation);
            await window.PressChordAsync(GubbTestChord.ControlA, cancellation);
            await primaryEditor.TypeTextAsync("B", cancellation);
            await selection.ExpectTextAsync("Text: \"B\"; SelectedIndex: -1", cancellation);

            GubbTestTextState bDraft = await primaryEditor.ReadTextStateAsync(cancellation);
            if (bDraft is not { Text: "B" })
                throw new InvalidDataException("Typing B did not leave the literal draft in the real ComboBox editor.");

            GubbTestComboBoxOption betaSuggestion = await combo.ReadOptionAsync("Beta", cancellation);
            GubbTestComboBoxOption bravoSuggestion = await combo.ReadOptionAsync("Bravo", cancellation);
            if (betaSuggestion.Index != 3 || betaSuggestion.Label != "Beta" ||
                bravoSuggestion.Index != 4 || bravoSuggestion.Label != "Bravo")
                throw new InvalidDataException("The B suggestions did not retain their original Beta and Bravo indices.");

            GubbTestComboBoxActionResult selectedFilteredBeta = await combo.ClickAsync(betaSuggestion, cancellation);
            if (selectedFilteredBeta is not { InputSent: true, Status: "clicked" })
                throw new InvalidOperationException("The filtered Beta suggestion did not receive its admitted native click.");
            await selection.ExpectTextAsync(CommittedSelection, cancellation);

            GubbTestComboBoxSelection selectedFilteredItem = await combo.ReadSelectionAsync(cancellation);
            if (selectedFilteredItem is not { SelectedIndex: 3, SelectedItem: "Beta" })
                throw new InvalidDataException("Choosing filtered Beta did not commit the original item at index 3.");

            await primaryEditor.ClickAsync(cancellation);
            await primaryEditor.ExpectFocusedAsync(cancellation);
            await window.PressChordAsync(GubbTestChord.ControlA, cancellation);
            await primaryEditor.TypeTextAsync("Al", cancellation);
            await selection.ExpectTextAsync("Text: \"Al\"; SelectedIndex: -1", cancellation);

            GubbTestTextState alDraft = await primaryEditor.ReadTextStateAsync(cancellation);
            if (alDraft is not { Text: "Al" })
                throw new InvalidDataException("Typing Al did not leave the literal draft in the real ComboBox editor.");

            GubbTestComboBoxOption alphaSuggestion = await combo.ReadOptionAsync("Alpha", cancellation);
            GubbTestComboBoxOption alpineSuggestion = await combo.ReadOptionAsync("Alpine", cancellation);
            if (alphaSuggestion.Index != 0 || alpineSuggestion.Index != 1)
                throw new InvalidDataException("The Al suggestions did not retain their original item indices.");

            GubbTestComboBoxActionResult dismissedSuggestions = await combo.PressAsync(
                alphaSuggestion, GubbTestKey.Escape, cancellation);
            if (dismissedSuggestions is not { InputSent: true, Status: "pressed" })
                throw new InvalidOperationException("Escape did not dismiss the current Al suggestions.");

            await primaryEditor.ExpectFocusedAsync(cancellation);
            GubbTestTextState retainedDraft = await primaryEditor.ReadTextStateAsync(cancellation);
            if (retainedDraft is not { Text: "Al" })
                throw new InvalidDataException("Escape did not retain the literal Al draft in the real ComboBox editor.");

            await selection.ExpectTextAsync("Text: \"Al\"; SelectedIndex: -1", cancellation);
            GubbTestComboBoxSelection afterDismissal = await combo.ReadSelectionAsync(cancellation);
            if (afterDismissal is not { SelectedIndex: -1, SelectedItem: null })
                throw new InvalidDataException("Escape changed the uncommitted Al draft into a committed item.");

            if (OperatingSystem.IsLinux() && heldKey)
            {
                string heldBackspaceDraft = new('z', 40);
                await window.PressChordAsync(GubbTestChord.ControlA, cancellation);
                await primaryEditor.TypeTextAsync(heldBackspaceDraft, cancellation);
                await primaryEditor.ExpectFocusedAsync(cancellation);
                await selection.ExpectTextAsync($"Text: \"{heldBackspaceDraft}\"; SelectedIndex: -1", cancellation);

                await window.HoldKeyAsync(GubbTestKey.Backspace, TimeSpan.FromMilliseconds(1200), cancellation);
                await primaryEditor.ExpectFocusedAsync(cancellation);

                GubbTestTextState afterBackspace = await primaryEditor.ReadTextStateAsync(cancellation);
                if (afterBackspace.Text is not { } shortenedDraft ||
                    shortenedDraft.Length < 1 || shortenedDraft.Length > heldBackspaceDraft.Length - 2 ||
                    !heldBackspaceDraft.StartsWith(shortenedDraft, StringComparison.Ordinal))
                    throw new InvalidDataException("Held Backspace did not remove at least two characters and leave a draft in the editable ComboBox.");

                await selection.ExpectTextAsync($"Text: \"{shortenedDraft}\"; SelectedIndex: -1", cancellation);
                await Task.Delay(TimeSpan.FromMilliseconds(150), cancellation);
                GubbTestTextState stableAfterRelease = await primaryEditor.ReadTextStateAsync(cancellation);
                if (stableAfterRelease.Text != shortenedDraft)
                    throw new InvalidDataException("The editable ComboBox draft changed after the held Backspace was released.");

                await primaryEditor.ExpectFocusedAsync(cancellation);
                await window.PressChordAsync(GubbTestChord.ControlA, cancellation);
                await primaryEditor.TypeTextAsync("Am", cancellation);
                await selection.ExpectTextAsync("Text: \"Am\"; SelectedIndex: -1", cancellation);

                GubbTestComboBoxOption narrowSuggestion = await combo.ReadOptionAsync("Amber", cancellation);
                if (narrowSuggestion.Index != 2)
                    throw new InvalidDataException("The Am draft did not show its matching Amber suggestion at the original item index.");

                await primaryEditor.HoldBackspaceAsync(TimeSpan.FromMilliseconds(1200), cancellation);
                GubbTestTextState expandedDraft = await primaryEditor.ReadTextStateAsync(cancellation);
                if (expandedDraft is not { Text: "", SelectionLength: 0 })
                    throw new InvalidDataException($"Held Backspace did not clear the short ComboBox draft: {expandedDraft}.");

                await selection.ExpectTextAsync(InitialSelection, cancellation);
                GubbTestComboBoxSelection stillUncommitted = await combo.ReadSelectionAsync(cancellation);
                if (stillUncommitted is not { SelectedIndex: -1, SelectedItem: null })
                    throw new InvalidDataException("Held Backspace committed a suggestion while clearing the editable draft.");

                GubbTestComboBoxOption expandedSuggestion = await combo.ReadOptionAsync("Alpha", cancellation);
                if (expandedSuggestion.Index != 0)
                    throw new InvalidDataException("The empty draft did not expose the broader matching suggestions after held Backspace.");

                await Task.Delay(TimeSpan.FromMilliseconds(150), cancellation);
                GubbTestTextState stableExpandedDraft = await primaryEditor.ReadTextStateAsync(cancellation);
                await selection.ExpectTextAsync(InitialSelection, cancellation);
                GubbTestComboBoxOption stableExpandedSuggestion = await combo.ReadOptionAsync("Alpha", cancellation);
                if (stableExpandedDraft != expandedDraft || stableExpandedSuggestion.Index != expandedSuggestion.Index)
                    throw new InvalidDataException("The expanded ComboBox suggestions or draft changed after held Backspace was released.");

                GubbTestComboBoxActionResult dismissedExpandedSuggestions = await combo.PressAsync(
                    stableExpandedSuggestion, GubbTestKey.Escape, cancellation);
                if (dismissedExpandedSuggestions is not { InputSent: true, Status: "pressed" })
                    throw new InvalidOperationException("Escape did not dismiss the expanded empty-draft suggestions.");

                await primaryEditor.ExpectFocusedAsync(cancellation);
                GubbTestTextState emptyDraftAfterDismissal = await primaryEditor.ReadTextStateAsync(cancellation);
                if (emptyDraftAfterDismissal is not { Text: "", SelectionLength: 0 })
                    throw new InvalidDataException("Escape did not retain the uncommitted empty ComboBox draft.");

                await selection.ExpectTextAsync(InitialSelection, cancellation);
                GubbTestComboBoxSelection selectionAfterDismissal = await combo.ReadSelectionAsync(cancellation);
                if (selectionAfterDismissal is not { SelectedIndex: -1, SelectedItem: null })
                    throw new InvalidDataException("Escape committed an item while dismissing the expanded suggestions.");
            }

        }, new GubbTestOptions { Arguments = ["--combo-box"], AllowInitialCaptionClick = true }, token);

        bool heldBackspaceReceiptValid = !heldKey;
        if (OperatingSystem.IsLinux() && heldKey)
        {
            GubbTestStep[] heldBackspaces = receipt.Steps.Where(step =>
                step.Action == "hold key" && step.Locator == nameof(GubbTestKey.Backspace)).ToArray();
            heldBackspaceReceiptValid = heldBackspaces.Length == 2 && heldBackspaces.All(HasConfirmedHeldBackspace);
        }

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
                AttemptedInputEvents: 2, InsertedInputEvents: 2 }) || !heldBackspaceReceiptValid)
        {
            var error = new InvalidDataException("The ComboBox popup case did not retain its stale refusal, successor dismissal and normal child close receipts.");
            GubbTest.AttachReceipt(error, receipt);
            throw error;
        }
        return receipt;
    }

    private static bool HasConfirmedHeldBackspace(GubbTestStep step)
    {
        GubbTestWaylandInput? input = step.WaylandInput;
        return step is { Status: "ok", AttemptedInputEvents: 2, InsertedInputEvents: 2 } &&
            input is { Status: "confirmed" } && input.Events.Count == 2 &&
            input.Events[0] is { Kind: "keyboard-key", Down: true } down &&
            input.Events[1] is { Kind: "keyboard-key", Down: false } up && down.Code == up.Code;
    }
}
