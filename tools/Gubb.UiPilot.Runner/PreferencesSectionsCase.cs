using Gubb.UiPilot;

internal static class PreferencesSectionsCase
{
    internal static async Task RunAsync(GubbTestApp app, CancellationToken token)
    {
        GubbTestWindow window = app.MainWindow;
        const string openerId = "open-preferences";
        const string title = "Preferences settings";
        GubbTestElement open = window.ById(openerId);
        GubbTestDialog dialog;
        if (OperatingSystem.IsLinux())
        {
            dialog = await window.ClickAndWaitForDialogAsync(openerId, GubbTestDialogRole.UiForm, title, token);
        }
        else
        {
            await open.ClickAsync(token);
            dialog = await window.WaitForDialogAsync(GubbTestDialogRole.UiForm, title, token);
        }

        GubbTestElement greeting = dialog.ById("greeting");
        await dialog.ById("greeting-label").ClickAsync(token);
        await greeting.ExpectFocusedAsync(token);
        await dialog.PressChordAsync(GubbTestChord.ControlA, token);
        await greeting.TypeTextAsync("Draft greeting", token);

        // Collapse Account. Only the Editor heading now lies between Account and its first option.
        await dialog.PressChordAsync(GubbTestChord.ShiftTab, token);
        await dialog.PressAsync(GubbTestKey.Space, token);
        await dialog.PressAsync(GubbTestKey.Tab, token);
        await dialog.PressAsync(GubbTestKey.Tab, token);
        await dialog.ById("hints-enabled").ExpectFocusedAsync(token);

        await dialog.PressChordAsync(GubbTestChord.ShiftTab, token);
        await dialog.PressChordAsync(GubbTestChord.ShiftTab, token);
        await dialog.PressAsync(GubbTestKey.Space, token);
        await dialog.PressAsync(GubbTestKey.Tab, token);
        await greeting.ExpectFocusedAsync(token);
        await TypedTextBoxObservation.RequireAsync(greeting, "Draft greeting", token);

        await dialog.ById("page-size-label").ClickAsync(token);
        GubbTestElement pageSize = dialog.ById("page-size");
        await pageSize.ExpectFocusedAsync(token);
        await dialog.PressChordAsync(GubbTestChord.ControlA, token);
        await pageSize.TypeTextAsync("003", token);
        await pageSize.TypeTextAsync("7", token);
        await TypedTextBoxObservation.RequireAsync(pageSize, "0037", token);
        await pageSize.ExpectFocusedAsync(token);

        await dialog.PressChordAsync(GubbTestChord.ControlA, token);
        await dialog.PressAsync(GubbTestKey.Backspace, token);
        await TypedTextBoxObservation.RequireAsync(pageSize, "", token);
        await dialog.PressAsync(GubbTestKey.Escape, token);
        await pageSize.ExpectFocusedAsync(token);
        await TypedTextBoxObservation.RequireAsync(pageSize, "37", token);
        await TypedTextBoxObservation.RequireAsync(greeting, "Draft greeting", token);

        // Discard both drafts without writing to the user's settings file.
        await dialog.PressAsync(GubbTestKey.Escape, token);
        await dialog.WaitForRetirementAsync(token);
        await open.ExpectFocusedAsync(token);
        await window.CloseAsync(token);
    }
}
