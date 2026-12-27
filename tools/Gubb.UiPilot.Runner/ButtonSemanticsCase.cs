using Gubb.UiPilot;

internal static class ButtonSemanticsCase
{
    internal static async Task RunWindowInputAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement target = window.ById("button-semantics-target");
        GubbTestElement count = window.ById("button-semantics-click-count");
        GubbTestWindowGeometry initial = await window.ReadGeometryAsync(token);

        await target.ClickAsync(token);
        await count.ExpectTextAsync("Clicks: 1", token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.ById("button-semantics-inspect").ExpectFocusedAsync(token);
        await window.PressChordAsync(GubbTestChord.ShiftTab, token);
        await target.ExpectFocusedAsync(token);

        // The fixture asks the window to close. Normal UiPilot cleanup sends Alt+F4 after the veto.
        await window.PressAsync(GubbTestKey.F6, token);
        await window.ById("button-semantics-description").ExpectTextAsync("Close cancelled", token);
        GubbTestWindowGeometry current = await window.ReadGeometryAsync(token);
        if (current.Id != initial.Id || current.ProcessId != initial.ProcessId)
            throw new InvalidOperationException("Cancelling close replaced the original window.");

        await target.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Space, token);
        await count.ExpectTextAsync("Clicks: 2", token);
    }

    internal static async Task RunSpaceAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement target = window.ById("button-semantics-target");
        GubbTestElement inspect = window.ById("button-semantics-inspect");
        GubbTestElement count = window.ById("button-semantics-click-count");

        await count.ExpectTextAsync("Clicks: 0", token);
        await target.ClickAsync(token);
        await count.ExpectTextAsync("Clicks: 1", token);
        await target.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Space, token);
        await count.ExpectTextAsync("Clicks: 2", token);

        await inspect.ClickAsync(token);
        await inspect.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Space, token);
        await count.ExpectTextAsync("Clicks: 2", token);
    }

    internal static async Task RunPostedWorkAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement target = window.ById("posted-work-target");
        GubbTestElement status = window.ById("posted-work-status");

        await status.ExpectTextAsync("Ready", token);
        await target.ClickAsync(token);
        await target.ExpectFocusedAsync(token);
        await status.ExpectTextAsync("Posted work active", token);

        await window.PressAsync(GubbTestKey.Space, token);
        await status.ExpectTextAsync("Space accepted while posted work remained; queue drained", token);

        await window.PressAsync(GubbTestKey.Space, token);
        await status.ExpectTextAsync("Space accepted while idle", token);
    }

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token, bool inspectionProof = false)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement count = window.ById("button-semantics-click-count");
        GubbTestElement description = window.ById("button-semantics-description");
        GubbTestInspectionElement? initialTarget = null;

        if (inspectionProof)
        {
            IReadOnlyList<GubbTestInspectionElement> initialTree = await window.InspectAsync(cancellationToken: token);
            GubbTestInspectionElement initialCount = FindById(initialTree, "button-semantics-click-count");
            Require(initialCount.Kind == "Label" && initialCount.Caption == "Clicks: 0",
                "The initial live tree did not report Clicks: 0.");

            initialTarget = FindById(initialTree, "button-semantics-target");
            Require(initialTarget.Kind == "Button" && initialTarget.Caption == "Activate target" &&
                    initialTarget.CaptionStatus == GubbTestCaptionStatus.Exact &&
                    initialTarget.Bounds is { Width: > 0, Height: > 0 } &&
                    initialTarget.ClippedBounds is { Width: > 0, Height: > 0 },
                "The live tree did not report the target identity, caption and visible geometry.");

            GubbTestControlState directTarget = await window.ById("button-semantics-target").ReadStateAsync(token);
            Require(directTarget.Status == GubbTestControlStateStatus.Present && directTarget.Kind == "Button" &&
                    directTarget.Identity == initialTarget.Identity && directTarget.Attachment == initialTarget.Attachment &&
                    directTarget.Caption == initialTarget.Caption,
                "The exact-ID read did not match the button from the full live tree.");
        }

        await count.ExpectTextAsync("Clicks: 0", token);
        await window.ById("button-semantics-target").ClickAsync(token);
        await count.ExpectTextAsync("Clicks: 1", token);
        if (inspectionProof)
        {
            IReadOnlyList<GubbTestInspectionElement> countTree =
                await window.InspectAsync("button-semantics-click-count", token);
            GubbTestInspectionElement inspectedCount = countTree.Single();
            GubbTestControlState directCount = await count.ReadStateAsync(token);
            bool countMatches = inspectedCount.Kind == "Label" && inspectedCount.Caption == "Clicks: 1";
            bool directCountMatches = directCount.Status == GubbTestControlStateStatus.Present &&
                directCount.Kind == inspectedCount.Kind && directCount.Caption == inspectedCount.Caption &&
                directCount.Identity == inspectedCount.Identity && directCount.Attachment == inspectedCount.Attachment;
            Require(countMatches && directCountMatches,
                "The fresh scoped and exact-ID reads did not both report Clicks: 1 for the same count label.");

            IReadOnlyList<GubbTestInspectionElement> focusedTree =
                await window.InspectAsync("button-semantics-target", token);
            GubbTestInspectionElement inspectedTarget = focusedTree.Single();
            GubbTestControlState directTarget = await window.ById("button-semantics-target").ReadStateAsync(token);
            bool sameTarget = inspectedTarget.Identity == initialTarget!.Identity &&
                inspectedTarget.Attachment == initialTarget.Attachment &&
                directTarget.Identity == inspectedTarget.Identity && directTarget.Attachment == inspectedTarget.Attachment;
            bool currentTargetStateMatches = directTarget.Bounds == inspectedTarget.Bounds &&
                directTarget.Enabled == inspectedTarget.Enabled && directTarget.Focused == inspectedTarget.Focused;
            Require(sameTarget && currentTargetStateMatches && inspectedTarget.Focused,
                "The fresh scoped and exact-ID reads did not agree on the focused target's current state.");
        }

        await window.ById("button-semantics-invoke").ClickAsync(token);
        await count.ExpectTextAsync("Clicks: 2", token);
        await description.ExpectTextAsync("Invoke accepted.", token);

        await window.ById("button-semantics-toggle-enabled").ClickAsync(token);
        await window.ById("button-semantics-inspect").ClickAsync(token);
        await description.ExpectTextAsync(
            "Role=Button; Name=[Activate target]; Enabled=False; CanInvoke=False", token);
        if (inspectionProof)
        {
            IReadOnlyList<GubbTestInspectionElement> disabledTree =
                await window.InspectAsync("button-semantics-target", token);
            Require(disabledTree.Count == 1 && !disabledTree[0].Enabled &&
                    disabledTree[0].Identity == initialTarget!.Identity &&
                    disabledTree[0].Attachment == initialTarget.Attachment,
                "The fresh scoped read did not report the disabled state on the same target.");
        }

        await window.ById("button-semantics-invoke").ClickAsync(token);
        await description.ExpectTextAsync("Invoke refused.", token);
        await count.ExpectTextAsync("Clicks: 2", token);

        await window.ById("button-semantics-toggle-enabled").ClickAsync(token);
        await window.ById("button-semantics-target").ClickAsync(token);
        await count.ExpectTextAsync("Clicks: 3", token);

        if (!inspectionProof) return;

        await TypeTownAsync(window, "address-editor-first", "York", token);
        GubbTestTextState otherTown = await (await GetTownTargetAsync(window, "address-editor-second", token))
            .ReadTextStateAsync(token);
        Require(otherTown.Text == "Oxford", "Typing in the first address changed the other address Town.");
    }

    private static async Task TypeTownAsync(GubbTestWindow window, string editorId, string value, CancellationToken token)
    {
        GubbTestTarget town = await GetTownTargetAsync(window, editorId, token);
        await town.ClickAsync(token);
        await town.ExpectFocusedAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await town.TypeTextAsync(value, token);
        await TypedTextBoxObservation.RequireAsync(town, value, token);
    }

    private static async Task<GubbTestTarget> GetTownTargetAsync(
        GubbTestWindow window, string editorId, CancellationToken token)
    {
        IReadOnlyList<GubbTestInspectionElement> address = await window.InspectAsync(editorId, token);
        GubbTestInspectionElement townLabel = address.Single(element =>
            element.Kind == "Label" && element.CaptionStatus == GubbTestCaptionStatus.Exact && element.Caption == "Town");
        GubbTestInspectionElement[] siblings = address
            .Where(element => element.ParentIdentity == townLabel.ParentIdentity)
            .ToArray();
        GubbTestInspectionElement townField = siblings
            .SkipWhile(element => element.Identity != townLabel.Identity || element.Attachment != townLabel.Attachment)
            .Skip(1)
            .TakeWhile(element => element.Kind != "Label")
            .Single(element => element.Kind == "TextBox");

        Require(townField.Visible && townField.Enabled && townField.Bounds is { Width: > 0, Height: > 0 } &&
                townField.ClippedBounds is { Width: > 0, Height: > 0 },
            $"The {editorId} Town field was not a visible, enabled live target.");
        return window.Target(townField, townLabel, GubbTestTargetRelation.FollowingTextBoxBeforeNextLabel);
    }

    private static GubbTestInspectionElement FindById(IReadOnlyList<GubbTestInspectionElement> elements, string id) =>
        elements.Single(element => element.Id == id);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
