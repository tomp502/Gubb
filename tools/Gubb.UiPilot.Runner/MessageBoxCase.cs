using Gubb.UiPilot;

internal static class MessageBoxCase
{
    private const string PreviousStaleError = "The scoped dialog is stale. The scoped dialog token is stale or belongs to another child.";
    private const string CurrentStaleError = "The scoped dialog is stale. The scoped child was replaced or its owner is no longer available.";
    private const string ExpectedBlockedError = "An active input owner or overlay blocked the ordinary click route.";
    private const string HelpId = "combined-help";
    private const string DirectChildButtonId = "combined-message-box-test";
    private const string FieldId = "combined-field";
    private const string StatusId = "combined-status";
    private const string QuestionRow = "Question (Yes/No)";
    private const string ChildTitle = "Confirm operation";
    private const string ExpectedOwnerStatus = "Message box action: no.";
    private const string ExpectedCaptionCloseStatus = "owned-message-box-caption-close-verified";
    private const string ExpectedCaptionStaleError = "The scoped MessageBox token is stale, replaced or belongs to another dialog.";

    internal static async Task<GubbTestReceipt> RunAsync(string executable,
        Action<GubbTestReceipt> writeReceipt, CancellationToken token, bool wayland = false,
        bool directChildProof = false)
    {
        if (directChildProof)
        {
            GubbTestReceipt positiveReceipt = await RunOwnedChildScriptAsync(executable,
                writeReceipt, token, wayland, directChildProof).ConfigureAwait(false);
            writeReceipt(positiveReceipt);
        }

        GubbTestReceipt blockedReceipt = await RunBlockedOwnerProbeAsync(executable, token, wayland,
            directChildProof).ConfigureAwait(false);
        writeReceipt(blockedReceipt);
        RequireBlockedOwnerRefusal(blockedReceipt, wayland, directChildProof);

        if (directChildProof) return blockedReceipt;

        return await RunOwnedChildScriptAsync(executable, writeReceipt, token,
            wayland, directChildProof).ConfigureAwait(false);
    }

    private static async Task<GubbTestReceipt> RunOwnedChildScriptAsync(string executable,
        Action<GubbTestReceipt> writeReceipt, CancellationToken token, bool wayland, bool directChildProof)
    {
        GubbTestReceipt unexpected;
        try
        {
            unexpected = await GubbTest.RunAsync(executable,
                (app, caseToken) => RunScriptAsync(app, caseToken, wayland, directChildProof),
                TestOptions(wayland), token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            GubbTestReceipt? failedReceipt = GubbTest.GetReceipt(error);
            if (failedReceipt is null) throw;
            RequireExpectedStaleRefusal(failedReceipt, writeReceipt, wayland, directChildProof);
            return failedReceipt;
        }

        var unexpectedSuccess = new InvalidOperationException("The stale dialog button locator unexpectedly completed successfully.");
        GubbTest.AttachReceipt(unexpectedSuccess, unexpected);
        throw unexpectedSuccess;
    }

    internal static async Task<GubbTestReceipt> RunCaptionAsync(string executable, string[] childArguments,
        Action<GubbTestReceipt> writeReceipt, CancellationToken token)
    {
        string expectedRenderer = childArguments[2] == "gdi" ? "GDI" : "Vulkan";
        GubbTestOptions options = new() { Arguments = childArguments, AllowInitialCaptionClick = true };
        GubbTestReceipt positive = await GubbTest.RunAsync(executable,
            (app, caseToken) => RunCaptionScriptAsync(app, expectedRenderer, caseToken),
            options, token).ConfigureAwait(false);
        RequireCaptionCloseSuccess(positive, expectedRenderer);
        writeReceipt(positive);

        GubbTestReceipt unexpected;
        try
        {
            unexpected = await GubbTest.RunAsync(executable,
                (app, caseToken) => RunCaptionStaleScriptAsync(app, expectedRenderer, caseToken),
                options, token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            GubbTestReceipt? failedReceipt = GubbTest.GetReceipt(error);
            if (failedReceipt is null) throw;
            try
            {
                RequireCaptionStaleRefusal(failedReceipt, expectedRenderer);
            }
            catch
            {
                writeReceipt(failedReceipt);
                throw;
            }
            return failedReceipt;
        }

        var unexpectedSuccess = new InvalidOperationException("The stale owned MessageBox caption locator unexpectedly completed successfully.");
        GubbTest.AttachReceipt(unexpectedSuccess, unexpected);
        throw unexpectedSuccess;
    }

    private static async Task RunCaptionScriptAsync(GubbTestApp app, string expectedRenderer, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        await RequireCaptionSurfaceAsync(window, expectedRenderer, token).ConfigureAwait(false);
        await window.ById(StatusId).ExpectTextAsync(
            "Ready. Choose a control to interact with its live preview.", token).ConfigureAwait(false);

        await CombinedGalleryCase.SelectThemeAsync(window, "Windows XP Blue", 1, 2, token).ConfigureAwait(false);
        await window.ById(StatusId).ExpectTextAsync(
            "Theme: Windows XP Blue. Control values and selections are retained.", token).ConfigureAwait(false);
        await CloseDialogCaptionAsync(window, token).ConfigureAwait(false);

        await CombinedGalleryCase.SelectThemeAsync(window, "Windows 7", 2, 3, token).ConfigureAwait(false);
        await window.ById(StatusId).ExpectTextAsync(
            "Theme: Windows 7. Control values and selections are retained.", token).ConfigureAwait(false);
        await CloseDialogCaptionAsync(window, token).ConfigureAwait(false);
    }

    private static async Task RunCaptionStaleScriptAsync(GubbTestApp app, string expectedRenderer, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        await RequireCaptionSurfaceAsync(window, expectedRenderer, token).ConfigureAwait(false);
        await CombinedGalleryCase.SelectThemeAsync(window, "Windows XP Blue", 1, 2, token).ConfigureAwait(false);
        await window.ById(StatusId).ExpectTextAsync(
            "Theme: Windows XP Blue. Control values and selections are retained.", token).ConfigureAwait(false);
        GubbTestDialog original = await OpenConfirmationAsync(window, token).ConfigureAwait(false);
        GubbTestOwnedDialogInputFacts originalFacts = await original.ReadNativeInputFactsAsync(token).ConfigureAwait(false);
        AssertCaptionOwnedDialogFacts(originalFacts);
        await original.ActivateCaptionCloseAsync(token).ConfigureAwait(false);
        await original.WaitForRetirementAsync(token).ConfigureAwait(false);
        await window.ById(StatusId).ExpectTextAsync(ExpectedOwnerStatus, token).ConfigureAwait(false);
        await window.ById(FieldId).ExpectFocusedAsync(token).ConfigureAwait(false);

        await CombinedGalleryCase.SelectThemeAsync(window, "Windows 7", 2, 3, token).ConfigureAwait(false);
        await window.ById(StatusId).ExpectTextAsync(
            "Theme: Windows 7. Control values and selections are retained.", token).ConfigureAwait(false);
        GubbTestDialog successor = await OpenConfirmationAsync(window, token).ConfigureAwait(false);
        GubbTestOwnedDialogInputFacts successorFacts = await successor.ReadNativeInputFactsAsync(token).ConfigureAwait(false);
        AssertCaptionOwnedDialogFacts(successorFacts);
        if (originalFacts.OwnerHandle != successorFacts.OwnerHandle)
            throw new InvalidOperationException("The same-title successor did not retain the original owner window.");

        // This is terminal: a stale scoped action poisons subsequent driver actions.
        await original.ActivateCaptionCloseAsync(token).ConfigureAwait(false);
    }

    private static async Task RequireCaptionSurfaceAsync(GubbTestWindow window, string expectedRenderer,
        CancellationToken token)
    {
        GubbTestWindowGeometry geometry = await window.ReadGeometryAsync(token).ConfigureAwait(false);
        if (geometry.Host != "Win32" || geometry.Frame != "Gubb-drawn" || geometry.Renderer != expectedRenderer ||
            geometry.Handle == 0 || geometry.ProcessId == 0 || geometry.PixelWidth <= 0 || geometry.PixelHeight <= 0)
            throw new InvalidOperationException($"The owned MessageBox caption proof requires a Win32 Gubb-drawn {expectedRenderer} surface with live identity; observed {geometry.Host}/{geometry.Frame}/{geometry.Renderer}, HWND={geometry.Handle}, PID={geometry.ProcessId}.");
    }

    private static async Task CloseDialogCaptionAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestDialog dialog = await OpenConfirmationAsync(window, token).ConfigureAwait(false);
        AssertCaptionOwnedDialogFacts(await dialog.ReadNativeInputFactsAsync(token).ConfigureAwait(false));
        await dialog.ActivateCaptionCloseAsync(token).ConfigureAwait(false);
        await dialog.WaitForRetirementAsync(token).ConfigureAwait(false);
        await window.ById(StatusId).ExpectTextAsync(ExpectedOwnerStatus, token).ConfigureAwait(false);
        await window.ById(FieldId).ExpectFocusedAsync(token).ConfigureAwait(false);
    }

    private static void RequireCaptionCloseSuccess(GubbTestReceipt receipt, string expectedRenderer)
    {
        GubbTestStep[] steps = receipt.Steps.Where(candidate =>
            candidate.Action == "physically activate owned MessageBox caption Close").ToArray();
        if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32", Frame: "Gubb-drawn" } window ||
            window.Renderer != expectedRenderer || window.Handle == 0 || receipt.ChildProcessId is not > 0 ||
            steps.Length != 2 || steps.Any(step => step.Phase != "complete" || step.Status != ExpectedCaptionCloseStatus ||
                step.Error is not null || step.AttemptedInputEvents != 2 || step.InsertedInputEvents != 2 ||
                step.ObservedText is null || !step.ObservedText.Contains("role=MessageBox", StringComparison.Ordinal) ||
                !step.ObservedText.Contains("hit=20", StringComparison.Ordinal) ||
                !step.ObservedText.Contains("capture=retired; token-retirement=acknowledged", StringComparison.Ordinal)) ||
            !receipt.CloseRequested || receipt.ForcedTermination || receipt.ChildExitCode != 0 ||
            receipt.CleanupErrors.Count != 0)
        {
            var error = new InvalidOperationException($"The owned MessageBox caption-close receipt did not report two clean {expectedRenderer} actions with matching identity.");
            GubbTest.AttachReceipt(error, receipt);
            throw error;
        }
    }

    private static void AssertCaptionOwnedDialogFacts(GubbTestOwnedDialogInputFacts facts)
    {
        AssertOwnedDialogFacts(facts);
    }

    private static void RequireCaptionStaleRefusal(GubbTestReceipt receipt, string expectedRenderer)
    {
        GubbTestStep step = receipt.Steps.LastOrDefault() ??
            throw new InvalidOperationException("The stale caption-close proof returned no terminal step.");
        if (receipt.Outcome != "failed" || receipt.Phase != "script" || receipt.Error != ExpectedCaptionStaleError ||
            receipt.Window is not { Host: "Win32", Frame: "Gubb-drawn" } window || window.Renderer != expectedRenderer ||
            window.Handle == 0 || receipt.ChildProcessId is not > 0 ||
            step.Action != "physically activate owned MessageBox caption Close" || step.Status != "stale" ||
            step.Error != ExpectedCaptionStaleError || step.AttemptedInputEvents != 0 ||
            step.InsertedInputEvents != 0 || !receipt.CloseRequested || receipt.ForcedTermination ||
            receipt.ChildExitCode != 0 || receipt.CleanupErrors.Count != 0)
        {
            var error = new InvalidOperationException("The owned MessageBox stale caption-close receipt did not refuse before native input.");
            GubbTest.AttachReceipt(error, receipt);
            throw error;
        }
    }

    private static async Task<GubbTestReceipt> RunBlockedOwnerProbeAsync(string executable, CancellationToken token,
        bool wayland, bool directChildProof)
    {
        GubbTestReceipt unexpected;
        try
        {
            unexpected = await GubbTest.RunAsync(executable,
                (app, caseToken) => RunBlockedOwnerScriptAsync(app, caseToken, wayland, directChildProof),
                TestOptions(wayland), token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            GubbTestReceipt? receipt = GubbTest.GetReceipt(error);
            if (receipt is null) throw;
            return receipt;
        }

        var unexpectedSuccess = new InvalidOperationException("The blocked Gubb owner unexpectedly admitted a Help-header click.");
        GubbTest.AttachReceipt(unexpectedSuccess, unexpected);
        throw unexpectedSuccess;
    }

    private static GubbTestOptions TestOptions(bool wayland) => new()
    {
        Arguments = ["--combined-themes", "--message-box-test-proof"],
        AllowInitialCaptionClick = !wayland
    };

    private static async Task RunBlockedOwnerScriptAsync(GubbTestApp app, CancellationToken token,
        bool wayland, bool directChildProof)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement help = window.ById(HelpId);
        GubbTestDialog dialog = await OpenConfirmationAsync(window, token, directChildProof, wayland).ConfigureAwait(false);
        if (!wayland)
            AssertOwnedDialogFacts(await dialog.ReadNativeInputFactsAsync(token).ConfigureAwait(false));

        // The active dialog leaves the owner available, but its modal reservation must stop this click before input.
        await help.ClickAsync(token).ConfigureAwait(false);
    }

    private static async Task RunScriptAsync(GubbTestApp app, CancellationToken token,
        bool wayland, bool directChildProof)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement help = window.ById(HelpId);
        GubbTestDialog original = await OpenConfirmationAsync(window, token, directChildProof, wayland).ConfigureAwait(false);
        GubbTestOwnedDialogInputFacts? originalFacts = null;
        if (!wayland)
        {
            originalFacts = await original.ReadNativeInputFactsAsync(token).ConfigureAwait(false);
            AssertOwnedDialogFacts(originalFacts);
        }

        await original.ByButtonLabel("No").ClickAsync(token).ConfigureAwait(false);
        await window.ById(StatusId).ExpectTextAsync(ExpectedOwnerStatus, token).ConfigureAwait(false);
        await ExpectOwnerFocusAsync(window, directChildProof, token).ConfigureAwait(false);

        // Open a same-title successor before observing retirement of the first child.
        GubbTestDialog successor = await OpenConfirmationAsync(window, token, directChildProof, wayland).ConfigureAwait(false);
        if (!wayland)
        {
            GubbTestOwnedDialogInputFacts successorFacts = await successor.ReadNativeInputFactsAsync(token).ConfigureAwait(false);
            AssertOwnedDialogFacts(successorFacts);
            if (successorFacts.OwnerHandle != originalFacts!.OwnerHandle)
                throw new InvalidOperationException("The same-title successor did not retain the original owner window.");
        }

        await original.WaitForRetirementAsync(token).ConfigureAwait(false);

        await successor.ByButtonLabel("No").ClickAsync(token).ConfigureAwait(false);
        await window.ById(StatusId).ExpectTextAsync(ExpectedOwnerStatus, token).ConfigureAwait(false);
        await successor.WaitForRetirementAsync(token).ConfigureAwait(false);
        await ExpectOwnerFocusAsync(window, directChildProof, token).ConfigureAwait(false);

        if (!directChildProof)
        {
            _ = await help.OpenMenuAsync(token).ConfigureAwait(false);
            await help.DismissMenuAsync(token).ConfigureAwait(false);
        }

        // This final action must be refused by the retired dialog binding without sending input.
        await original.ByButtonLabel("No").ClickAsync(token).ConfigureAwait(false);
    }

    private static async Task<GubbTestDialog> OpenConfirmationAsync(GubbTestWindow window,
        CancellationToken token, bool directChildProof = false, bool wayland = false)
    {
        if (directChildProof)
        {
            GubbTestElement opener = window.ById(DirectChildButtonId);
            if (wayland)
                return await window.ClickAndWaitForDialogAsync(DirectChildButtonId,
                    GubbTestDialogRole.MessageBox, ChildTitle, token).ConfigureAwait(false);

            await opener.ClickAsync(token).ConfigureAwait(false);
        }
        else
        {
            await CombinedGalleryCase.SelectControlAsync(window, "text-box", token).ConfigureAwait(false);
            GubbTestElement field = window.ById(FieldId);
            await field.ClickAsync(token).ConfigureAwait(false);
            await field.ExpectFocusedAsync(token).ConfigureAwait(false);

            GubbTestElement help = window.ById(HelpId);
            GubbTestMenuSnapshot menu = await help.OpenMenuAsync(token).ConfigureAwait(false);
            if (!menu.Rows.Any(row => row.Level == 0 && row.Enabled && row.Label == QuestionRow))
                throw new InvalidOperationException("The Help menu did not expose the enabled Question (Yes/No) row.");
            if (wayland)
                return await window.ActivateMenuRowAndWaitForDialogAsync(HelpId, QuestionRow,
                    GubbTestDialogRole.MessageBox, ChildTitle, token).ConfigureAwait(false);

            await help.ActivateMenuRowAsync(QuestionRow, token).ConfigureAwait(false);
        }
        return await window.WaitForDialogAsync(GubbTestDialogRole.MessageBox, ChildTitle, token)
            .ConfigureAwait(false);
    }

    private static Task ExpectOwnerFocusAsync(GubbTestWindow window, bool directChildProof, CancellationToken token) =>
        window.ById(directChildProof ? DirectChildButtonId : FieldId).ExpectFocusedAsync(token);

    private static void AssertOwnedDialogFacts(GubbTestOwnedDialogInputFacts facts)
    {
        if (facts.ChildHandle == 0 || facts.OwnerHandle == 0 || facts.ChildHandle == facts.OwnerHandle ||
            facts.ChildThreadId == 0 || facts.OwnerThreadId == 0 ||
            !facts.ChildEnabled || !facts.OwnerEnabled || !facts.OwnerInputBlocked)
            throw new InvalidOperationException("The exact message-box route did not report its native enabled bits separately from the Gubb-blocked owner.");
    }

    private static void RequireBlockedOwnerRefusal(GubbTestReceipt receipt, bool wayland, bool directChildProof)
    {
        GubbTestStep step = receipt.Steps.LastOrDefault() ??
            throw new InvalidOperationException("The blocked-owner run returned no terminal click step.");
        string openerLocator = directChildProof ? DirectChildButtonId : $"{HelpId} / {QuestionRow}";
        bool selectedWaylandDialog = receipt.Steps.Any(candidate =>
            candidate.Action == (directChildProof ? "open owned dialog" : "open owned dialog from menu") &&
            candidate.Locator == openerLocator && candidate.Status == "dialog-opened" &&
            candidate.ObservedText == $"Owned dialog: MessageBox; title={ChildTitle}" &&
            candidate.WaylandInput is { Status: "confirmed", Events.Count: 2 });
        bool selectedDirectOpener = wayland
            ? receipt.Steps.Any(candidate => candidate.Action == "open owned dialog" &&
                candidate.Locator == DirectChildButtonId && candidate.Error is null &&
                candidate.WaylandInput is { Status: "confirmed", Events.Count: 2 })
            : receipt.Steps.Any(candidate => candidate.Action == "click" &&
                candidate.Locator == DirectChildButtonId && candidate.Error is null);
        bool recordedPlatformFacts = wayland
            ? receipt.Window is { Host: "Wayland", Handle: 0 } && selectedWaylandDialog && step.Status == "ok"
            : receipt.Steps.Any(candidate => candidate.Action == "read owned message-box input facts" &&
                candidate.ObservedText?.Contains("childEnabled=True; ownerEnabled=True; ownerInputBlocked=True", StringComparison.Ordinal) == true);
        var failed = new List<string>();
        if (receipt.Outcome != "failed") failed.Add("receipt outcome was not failed");
        if (receipt.Phase != "script") failed.Add("failure did not occur in the script phase");
        if (receipt.Error != ExpectedBlockedError) failed.Add("receipt error did not identify the blocked click");
        if (step.Error != ExpectedBlockedError) failed.Add("terminal step error did not identify the blocked click");
        if (step.Action != "click" || step.Locator != HelpId) failed.Add("terminal action was not the Help click");
        if (step.AttemptedInputEvents != 0) failed.Add("the refused click attempted native input");
        if (step.InsertedInputEvents != 0) failed.Add("the refused click inserted native input");
        if (!recordedPlatformFacts)
            failed.Add(wayland
                ? "the authenticated Wayland owner route was not observed before the blocked click"
                : "the receipt lacked enabled-child, enabled-owner and Gubb-blocked-owner facts");
        if (directChildProof && !selectedDirectOpener)
            failed.Add("the opted-in direct proof button did not open the owned message box");
        if (!receipt.CloseRequested) failed.Add(wayland ? "normal close was not requested" : "WM_CLOSE was not requested");
        if (receipt.ForcedTermination) failed.Add("the child required forced termination");
        if (receipt.ChildExitCode != 0) failed.Add("the child did not exit cleanly");
        if (receipt.CleanupErrors.Count != 0) failed.Add("cleanup reported errors");
        if (failed.Count != 0)
        {
            var error = new InvalidOperationException("The Gubb-blocked owner receipt failed these checks: " + string.Join("; ", failed));
            GubbTest.AttachReceipt(error, receipt);
            throw error;
        }
    }

    private static void RequireExpectedStaleRefusal(GubbTestReceipt receipt,
        Action<GubbTestReceipt> writeUnexpectedReceipt, bool wayland, bool directChildProof)
    {
        GubbTestStep? step = receipt.Steps.LastOrDefault();
        int ownerStatusChecks = receipt.Steps.Count(candidate => candidate.ExpectedText == ExpectedOwnerStatus &&
            candidate.ObservedText == ExpectedOwnerStatus);
        int requiredOwnerStatusChecks = directChildProof ? 2 : 1;
        bool ownerRecovered = ownerStatusChecks >= requiredOwnerStatusChecks &&
            (directChildProof
                ? wayland
                    ? receipt.Steps.Count(candidate => candidate.Action == "open owned dialog" &&
                        candidate.Locator == DirectChildButtonId && candidate.Status == "dialog-opened" &&
                        candidate.WaylandInput is { Status: "confirmed", Events.Count: 2 }) >= 2
                    : receipt.Steps.Count(candidate => candidate.Action == "click" &&
                        candidate.Locator == DirectChildButtonId && candidate.Error is null) >= 2
                : receipt.Steps.Count(candidate => candidate.Action == "open menu" && candidate.Locator == HelpId) >= 2 &&
                    receipt.Steps.Any(candidate => candidate.Action == "dismiss menu" && candidate.Locator == HelpId));
        string ownerFocusId = directChildProof ? DirectChildButtonId : FieldId;
        int requiredFocusWitnesses = 2;
        bool focusWitnesses = receipt.Steps.Count(candidate => candidate.Action == "expect focused" &&
            candidate.Locator == ownerFocusId && candidate.Error is null) >= requiredFocusWitnesses;
        bool recordedFacts = wayland
            ? receipt.Window is { Host: "Wayland", Handle: 0 } &&
                receipt.Steps.Count(candidate => candidate.Action == (directChildProof
                        ? "open owned dialog" : "open owned dialog from menu") &&
                    candidate.Locator == (directChildProof ? DirectChildButtonId : $"{HelpId} / {QuestionRow}") &&
                    candidate.Status == "dialog-opened" &&
                    candidate.ObservedText == $"Owned dialog: MessageBox; title={ChildTitle}" &&
                    candidate.WaylandInput is { Status: "confirmed", Events.Count: 2 }) >= 2
            : receipt.Steps.Any(candidate => candidate.Action == "read owned message-box input facts" &&
                candidate.ObservedText?.Contains("childEnabled=True; ownerEnabled=True; ownerInputBlocked=True", StringComparison.Ordinal) == true);
        var failed = new List<string>();
        if (receipt.Outcome != "failed") failed.Add("receipt outcome was not failed");
        if (receipt.Phase != "script") failed.Add("failure did not occur in the script phase");
        if (!IsKnownStaleError(receipt.Error)) failed.Add("receipt error was not a known exact stale-scope diagnostic");
        if (step is null) failed.Add("receipt had no terminal step");
        if (!string.Equals(step?.Error, receipt.Error, StringComparison.Ordinal)) failed.Add("terminal step error did not match receipt error");
        if (!ownerRecovered) failed.Add("owner recovery, successor, or fresh owner-operation evidence was missing");
        if (!focusWitnesses) failed.Add("the retained owner-control focus witnesses were missing");
        if (!recordedFacts) failed.Add(wayland
            ? "the authenticated Wayland dialog selection facts were missing"
            : "owned message-box input facts were missing");
        if (step?.Action != "click" || step.Locator != "gubb-dialog-button-label") failed.Add("terminal action was not the scoped message-box button click");
        if (step?.Status != "stale") failed.Add("terminal scoped button locator was not stale");
        if (step?.AttemptedInputEvents != 0) failed.Add("the refused stale click attempted native input");
        if (step?.InsertedInputEvents != 0) failed.Add("the refused stale click inserted native input");
        if (!receipt.CloseRequested) failed.Add(wayland ? "normal close was not requested" : "WM_CLOSE was not requested");
        if (receipt.ForcedTermination) failed.Add("the child required forced termination");
        if (receipt.ChildExitCode != 0) failed.Add("the child did not exit cleanly");
        if (receipt.CleanupErrors.Count != 0) failed.Add("cleanup reported errors");
        if (failed.Count != 0)
        {
            writeUnexpectedReceipt(receipt);
            var error = new InvalidOperationException("The message-box stale-refusal receipt failed these checks: " + string.Join("; ", failed));
            GubbTest.AttachReceipt(error, receipt);
            throw error;
        }
    }

    private static bool IsKnownStaleError(string? error) =>
        string.Equals(error, PreviousStaleError, StringComparison.Ordinal) ||
        string.Equals(error, CurrentStaleError, StringComparison.Ordinal);
}
