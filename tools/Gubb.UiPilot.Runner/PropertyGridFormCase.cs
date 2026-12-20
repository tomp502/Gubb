using Gubb.UiPilot;

internal static class PropertyGridFormCase
{
    internal static async Task<GubbTestReceipt> RunAsync(string executable, GubbTestOptions options,
        CancellationToken token)
    {
        string? expectedStaleEditorId = null;
        bool finalStaleWitnessReached = false;
        async Task Run(GubbTestApp app, CancellationToken caseToken) =>
            await RunScriptAsync(app, caseToken, id =>
            {
                expectedStaleEditorId = id;
                finalStaleWitnessReached = true;
            });

        try
        {
            _ = await GubbTest.RunAsync(executable, Run, options, token);
            throw new InvalidOperationException("The stale release-status editor ID unexpectedly accepted a click.");
        }
        catch (Exception error)
        {
            GubbTestReceipt? receipt = GubbTest.GetReceipt(error);
            if (receipt is null) throw;
            try
            {
                RequireExpectedStaleRefusal(receipt, expectedStaleEditorId, finalStaleWitnessReached);
            }
            catch (InvalidOperationException validationError)
            {
                var terminalError = new InvalidOperationException(validationError.Message, error);
                GubbTest.AttachReceipt(terminalError, receipt);
                throw terminalError;
            }
            return receipt;
        }
    }

    private static async Task RunScriptAsync(GubbTestApp app, CancellationToken token,
        Action<string> markFinalStaleWitness)
    {
        GubbTestWindow window = app.MainWindow;
        string statusId = await ReadEditorIdAsync(window, "property-grid-status-editor-readout", token);
        string releaseStatusId = await ReadEditorIdAsync(window, "property-grid-release-status-editor-readout", token);
        string frameworkId = await ReadEditorIdAsync(window, "property-grid-framework-editor-readout", token);
        GubbTestElement status = window.ById(statusId);
        GubbTestElement releaseStatus = window.ById(releaseStatusId);
        GubbTestElement framework = window.ById(frameworkId);

        GubbTestControlState initialStatus = await status.ReadStateAsync(token);
        Require(initialStatus is { Status: GubbTestControlStateStatus.Present, Kind: "TextBox", Visible: true },
            $"The keyed Status editor was not present and visible: {initialStatus}.");
        GubbTestTextState initialText = await status.ReadTextStateAsync(token);
        Require(initialText is { Kind: "TextBox", Text: "Prototype", IsMasked: false, TextOmitted: false },
            $"The Status editor did not contain its initial text: {initialText}.");

        await status.ClickAsync(token);
        Require((await status.ReadStateAsync(token)).Focused == true,
            "The Status editor did not report focus after its admitted click.");
        await window.PressAsync(GubbTestKey.End, token);
        await status.TypeTextAsync("x", token);
        GubbTestTextState edited = await status.ReadTextStateAsync(token);
        Require(edited is { Text: "Prototypex", CaretIndex: 10 },
            $"Typing at the Status editor end did not produce the expected value and caret: {edited}.");
        await window.ById("property-grid-event-readout").ExpectTextAsync("Status (status): ‘Prototype’ → ‘Prototypex’", token);

        GubbTestTextState otherStatus = await releaseStatus.ReadTextStateAsync(token);
        Require(otherStatus is { Text: "In progress", IsMasked: false, TextOmitted: false },
            $"Editing Status changed the other Status row: {otherStatus}.");

        await window.ById("property-grid-framework-readonly-readout").ExpectTextAsync("read-only", token);
        Require((await status.ReadStateAsync(token)).Focused == true,
            "The Status editor was not focused before traversing to the Framework editor.");
        for (int tabPress = 0; tabPress < 7; tabPress++)
            await window.PressAsync(GubbTestKey.Tab, token);
        Require((await framework.ReadStateAsync(token)).Focused == true,
            "Seven normal Tab presses from Status did not focus the Framework editor.");
        await framework.ClickAsync(token);
        Require((await framework.ReadStateAsync(token)).Focused == true,
            "The Framework editor did not report focus after its admitted click.");
        await window.PressAsync(GubbTestKey.End, token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        GubbTestTextState readOnly = await framework.ReadTextStateAsync(token);
        Require(readOnly is { Text: "Gubb", IsMasked: false, TextOmitted: false },
            $"The read-only Framework editor accepted text: {readOnly}.");
        await window.ById("property-grid-event-readout").ExpectTextAsync("Status (status): ‘Prototype’ → ‘Prototypex’", token);

        await window.ById("property-grid-replace-items").ClickAsync(token);
        string retainedStatusId = await ReadEditorIdAsync(window, "property-grid-status-editor-readout", token);
        string replacementReleaseStatusId = await ReadEditorIdAsync(window, "property-grid-release-status-editor-readout", token);
        Require(retainedStatusId == statusId,
            $"The retained Status row changed editor ID from '{statusId}' to '{retainedStatusId}'.");
        Require(replacementReleaseStatusId != releaseStatusId,
            $"The replaced release-status row reused its old editor ID '{releaseStatusId}'.");

        GubbTestControlState retired = await releaseStatus.ReadStateAsync(token);
        Require(retired.Status == GubbTestControlStateStatus.Missing,
            $"The old release-status editor ID still resolved after replacement: {retired}.");
        GubbTestControlState replacement = await window.ById(replacementReleaseStatusId).ReadStateAsync(token);
        Require(replacement is { Status: GubbTestControlStateStatus.Present, Kind: "TextBox", Visible: true },
            $"The new release-status editor ID did not resolve to the live row: {replacement}.");
        Require(replacement.Identity != initialStatus.Identity,
            "The replacement release-status editor reused the retained Status editor identity.");
        GubbTestTextState replacementText = await window.ById(replacementReleaseStatusId).ReadTextStateAsync(token);
        Require(replacementText is { Text: "Ready", IsMasked: false, TextOmitted: false },
            $"The replacement release-status editor did not expose its current value: {replacementText}.");
        GubbTestControlState retainedState = await window.ById(retainedStatusId).ReadStateAsync(token);
        Require(retainedState.Identity == initialStatus.Identity,
            "The retained Status row did not keep the same editor identity across reordering.");
        GubbTestTextState retained = await window.ById(retainedStatusId).ReadTextStateAsync(token);
        Require(retained is { Text: "Prototypex", IsMasked: false, TextOmitted: false },
            $"The retained Status editor lost its value after row reordering: {retained}.");

        GubbTestElement replacementEditor = window.ById(replacementReleaseStatusId);
        await replacementEditor.ClickAsync(token);
        GubbTestControlState focusedReplacement = await replacementEditor.ReadStateAsync(token);
        Require(focusedReplacement is { Status: GubbTestControlStateStatus.Present, Focused: true } &&
                focusedReplacement.Identity == replacement.Identity,
            $"The replacement release-status editor did not remain the focused replacement: {focusedReplacement}.");
        GubbTestTextState focusedReplacementText = await replacementEditor.ReadTextStateAsync(token);
        Require(focusedReplacementText is { Text: "Ready", IsMasked: false, TextOmitted: false },
            $"The replacement release-status editor lost its value after the click: {focusedReplacementText}.");

        markFinalStaleWitness(releaseStatusId);
        await releaseStatus.ClickAsync(token);
    }

    private static void RequireExpectedStaleRefusal(GubbTestReceipt receipt, string? expectedStaleEditorId,
        bool finalStaleWitnessReached)
    {
        GubbTestStep? step = receipt.Steps.LastOrDefault();
        var failedPredicates = new List<string>();
        if (!finalStaleWitnessReached) failedPredicates.Add("the final stale-target witness was not reached");
        if (expectedStaleEditorId is null) failedPredicates.Add("the exact retired editor ID was not recorded");
        if (receipt.Outcome != "failed") failedPredicates.Add($"receipt outcome was '{receipt.Outcome}', expected 'failed'");
        if (receipt.Phase != "script") failedPredicates.Add($"receipt phase was '{receipt.Phase}', expected 'script'");
        if (step is null) failedPredicates.Add("the receipt contains no terminal action step");
        else
        {
            if (step.Action != "click") failedPredicates.Add($"terminal action was '{step.Action}', expected 'click'");
            if (step.Phase != "locate click target") failedPredicates.Add($"terminal phase was '{step.Phase}', expected 'locate click target'");
            if (step.Status != "missing") failedPredicates.Add($"terminal status was '{step.Status ?? "<null>"}', expected 'missing'");
            if (step.AttemptedInputEvents != 0) failedPredicates.Add($"attempted input count was {step.AttemptedInputEvents}, expected 0");
            if (step.InsertedInputEvents != 0) failedPredicates.Add($"inserted input count was {step.InsertedInputEvents}, expected 0");
            if (step.Locator != expectedStaleEditorId)
                failedPredicates.Add($"terminal locator was '{step.Locator ?? "<null>"}', expected '{expectedStaleEditorId ?? "<null>"}'");
        }
        if (receipt.ForcedTermination) failedPredicates.Add("the child required forced termination");
        if (receipt.ChildExitCode != 0) failedPredicates.Add($"child exit code was {receipt.ChildExitCode?.ToString() ?? "<null>"}, expected 0");
        if (receipt.CleanupErrors.Count != 0)
            failedPredicates.Add($"cleanup reported {receipt.CleanupErrors.Count} error(s): {string.Join("; ", receipt.CleanupErrors)}");
        if (failedPredicates.Count != 0)
            throw new InvalidOperationException("The PropertyGrid stale-editor refusal did not satisfy: " +
                string.Join("; ", failedPredicates) + ".");
    }

    private static async Task<string> ReadEditorIdAsync(GubbTestWindow window, string readoutId,
        CancellationToken token)
    {
        GubbTestElementObservation observation = await window.ById(readoutId).ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || string.IsNullOrWhiteSpace(observation.Text) || observation.Text == "missing")
            throw new InvalidOperationException($"The keyed editor readout '{readoutId}' did not return a live editor ID.");
        return observation.Text;
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }
}
