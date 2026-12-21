using Gubb.UiPilot;

internal static class ShippingBillingKeyboardCase
{
    internal static bool IsExpectedEscapeClose(Exception error, GubbTestReceipt receipt)
    {
        if (error is not InvalidOperationException ||
            receipt.Outcome != "failed" ||
            receipt.Phase != "script" ||
            receipt.Window?.Host != "Win32" ||
            receipt.ChildProcessId is not > 0 ||
            receipt.ChildExitCode != 0 ||
            receipt.CloseRequested ||
            receipt.UserCloseRequested ||
            receipt.ForcedTermination ||
            receipt.CleanupErrors.Count != 0)
            return false;

        string expectedError = $"Child PID {receipt.ChildProcessId} exited during script with code 0.";
        if (error.Message != expectedError || receipt.Error != expectedError)
            return false;

        GubbTestStep? finalStep = receipt.Steps.LastOrDefault();
        return finalStep is
        {
            Action: "press",
            Locator: "Escape",
            Status: "ok",
            Phase: "complete",
            Error: null,
            AttemptedInputEvents: 2,
            InsertedInputEvents: 2
        };
    }

    internal static async Task RunReplacementAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement summary = window.ById("summary");
        GubbTestElement manualPostcode = window.ById("manual-postcode");

        await summary.ExpectTextAsync("Shipping: SW1A 2AA    Billing: EH1 1YZ", token);
        await ExpectManualPostcodeAsync(manualPostcode, "AB1 2CD", token);

        await manualPostcode.ClickAsync(token);
        await window.PressAsync(GubbTestKey.End, token);
        await manualPostcode.TypeTextAsync(" manual", token);
        await TypedTextBoxObservation.RequireAsync(manualPostcode, "AB1 2CD manual", token);
        await summary.ExpectTextAsync("Shipping: SW1A 2AA    Billing: EH1 1YZ", token);

        await window.ById("replace-order").ClickAsync(token);
        await summary.ExpectTextAsync("Shipping: BN1 1AA    Billing: EH3 3YZ", token);
        await ExpectManualPostcodeAsync(manualPostcode, "AB1 2CD manual", token);

        await window.PressAsync(GubbTestKey.Escape, token);
        await Task.Delay(TimeSpan.FromSeconds(5), token);
        throw new InvalidOperationException("Escape did not close the Shipping and Billing window within five seconds.");
    }

    private static async Task ExpectManualPostcodeAsync(GubbTestElement manualPostcode, string expected,
        CancellationToken token)
    {
        string? actual = (await manualPostcode.ReadTextStateAsync(token)).Text;
        if (actual != expected)
            throw new InvalidOperationException($"Expected manual postcode '{expected}', observed '{actual ?? "<null>"}'.");
    }

    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        GubbTestElement summary = window.ById("summary");

        await summary.ExpectTextAsync("Shipping: SW1A 2AA    Billing: EH1 1YZ", token);

        await window.ById("update-billing").ClickAsync(token);
        await summary.ExpectTextAsync("Shipping: SW1A 2AA    Billing: EH2 2YZ", token);

        await window.PressChordAsync(GubbTestChord.ShiftTab, token);
        await window.PressAsync(GubbTestKey.End, token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        await summary.ExpectTextAsync("Shipping: SW1A 2AA    Billing: EH2 2YZ7", token);

        await window.PressChordAsync(GubbTestChord.ShiftTab, token);
        await window.PressAsync(GubbTestKey.End, token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        await summary.ExpectTextAsync("Shipping: SW1A 2AA7    Billing: EH2 2YZ7", token);

        await window.PressAsync(GubbTestKey.Tab, token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await window.PressAsync(GubbTestKey.Digit7, token);
        await summary.ExpectTextAsync("Shipping: SW1A 2AA7    Billing: 7", token);

        await window.PressAsync(GubbTestKey.Enter, token);
        await summary.ExpectTextAsync("Shipping: SW1A 2AA7    Billing: EH2 2YZ", token);
        await window.CloseAsync(token);
    }
}
