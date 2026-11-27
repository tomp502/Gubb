using Gubb.Testing;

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
            RequireExpectedStaleRefusal(receipt, expectedStaleEditorId, finalStaleWitnessReached);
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
        await framework.ClickAsync(token);
        Require((await framework.ReadStateAsync(token)).Focused == true,
            "The Framework editor did not report focus after its admitted click.");
        await window.PressAsync(GubbTestKey.End, token);
        await framework.TypeTextAsync("x", token);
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

        markFinalStaleWitness(releaseStatusId);
        await releaseStatus.ClickAsync(token);
    }

    private static void RequireExpectedStaleRefusal(GubbTestReceipt receipt, string? expectedStaleEditorId,
        bool finalStaleWitnessReached)
    {
        GubbTestStep? step = receipt.Steps.LastOrDefault();
        if (!finalStaleWitnessReached || expectedStaleEditorId is null ||
            receipt.Outcome != "failed" || receipt.Phase != "script" ||
            step is not { Action: "click", Phase: "locate click target", Status: "missing",
                AttemptedInputEvents: 0, InsertedInputEvents: 0 } ||
            step.Locator != expectedStaleEditorId ||
            step.Error is null || !step.Error.Contains("timed out during locate click target", StringComparison.Ordinal) ||
            !step.Error.Contains("last status missing", StringComparison.Ordinal) ||
            receipt.ForcedTermination || receipt.ChildExitCode != 0 || receipt.CleanupErrors.Count != 0)
            throw new InvalidOperationException("The retired PropertyGrid editor click was not refused as an exact missing-ID target before native input.");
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
