using Gubb.UiPilot;

internal static class ShippingBillingKeyboardCase
{
    internal static async Task RunOrdersAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        var initial = await window.InspectAsync(cancellationToken: token);
        var quantities = Visible(initial, "quantity");
        if (quantities.Length != 2 || quantities[0].Bounds!.Left >= quantities[1].Bounds!.Left)
            throw new InvalidOperationException($"Expected two orders side by side. Observed {string.Join(", ", quantities.Select(item => item.Bounds))}.");

        var second = quantities[1];
        var editor = window.Target(second);
        var remove = Visible(initial, "remove");
        if (remove.Length != 2 || remove.Any(button => button.Caption != "Remove"))
            throw new InvalidOperationException("Each order needs its own Remove button.");

        await editor.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync("4", token);
        await TypedTextBoxObservation.RequireAsync(editor, "4", token);
        var edited = await window.InspectAsync(cancellationToken: token);
        var amounts = Visible(edited, "amount").Select(item => item.Caption);
        if (!amounts.SequenceEqual(["£10.00", "£18.00"]))
            throw new InvalidOperationException($"Expected a discount on the second line only. Saw {string.Join(", ", amounts)}.");

        await window.PressChordAsync(GubbTestChord.ControlA, token);
        await editor.TypeTextAsync("0", token);
        await TypedTextBoxObservation.RequireAsync(editor, "0", token);
        await window.PressAsync(GubbTestKey.F6, token);
        await editor.ExpectFocusedAsync(token);
        var moved = await window.InspectAsync(cancellationToken: token);
        var draft = await editor.ReadTextStateAsync(token);
        if (Visible(moved, "quantity")[0].Identity != second.Identity ||
            Visible(moved, "product")[0].AssociatedTargetIdentity != second.Identity ||
            draft.Text != "0" || draft.CaretIndex != 1)
            throw new InvalidOperationException("Moving the order lost the editor, its label or the unfinished draft.");

        await window.PressAsync(GubbTestKey.Tab, token);
        await window.Target(remove[1]).ExpectFocusedAsync(token);
        await window.ResizeRightEdgeAsync(540, token);
        var wrapped = Visible(await window.InspectAsync(cancellationToken: token), "quantity");
        if (wrapped.Length != 2 || wrapped[0].Bounds!.Left != wrapped[1].Bounds!.Left || wrapped[0].Bounds!.Top >= wrapped[1].Bounds!.Top)
            throw new InvalidOperationException("The orders did not wrap after resizing.");

        var status = window.ById("status");
        await window.ById("save").ClickAsync(token);
        await status.ExpectTextAsync("Check quantity", token);
        await editor.ExpectFocusedAsync(token);
        await window.Target(remove[0]).ClickAsync(token);
        var left = Visible(await window.InspectAsync(cancellationToken: token), "quantity");
        if (left.Length != 1 || left[0].Identity != second.Identity)
            throw new InvalidOperationException("Remove did not retire just the other order's line.");
        await TypedTextBoxObservation.RequireAsync(editor, "0", token);

        await window.ById("save").ClickAsync(token);
        await editor.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.Target(remove[1]).ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Space, token);
        await window.ById("save").ClickAsync(token);
        await status.ExpectTextAsync("Saved", token);

        await window.ById("replace").ClickAsync(token);
        await status.ExpectTextAsync("Replaced", token);
        var fresh = Visible(await window.InspectAsync(cancellationToken: token), "quantity");
        if (fresh.Length != 2 || fresh.Any(item => quantities.Any(old => old.Identity == item.Identity)))
            throw new InvalidOperationException("Replacing the orders should create two fresh editors.");
        await window.PressTerminalEscapeAsync(token);

        static GubbTestInspectionElement[] Visible(IReadOnlyList<GubbTestInspectionElement> elements, string id) =>
            elements.Where(item => item.Id == id && item.Visible).ToArray();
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

        await window.PressTerminalEscapeAsync(token);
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
