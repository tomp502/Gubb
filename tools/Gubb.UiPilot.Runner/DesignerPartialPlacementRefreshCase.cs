using System.Diagnostics;
using System.Text;
using Gubb.UiPilot;

internal static class DesignerPartialPlacementRefreshCase
{
    private const string OldCaption = "Shared address";
    private const string NewCaption = "Shared delivery address";
    private const string OriginalTitle = "Order";
    private const string EditedTitle = "Order review";
    private const string CallerHtml = "<link rel=\"stylesheet\" href=\"Form.css\">\n" +
        "<div id=\"form\"><h1 id=\"title\">Order</h1><div id=\"shipping\" data-gubb-include=\"Address.html\"></div>" +
        "<div id=\"billing\" data-gubb-include=\"Address.html\"></div></div>\n";

    internal static bool TryValidateArguments(string executable, string[] arguments, out string? error)
    {
        error = null;
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
        {
            error = "The designer-partial-placement-refresh case requires the Gubb.Designer executable.";
            return false;
        }
        if (arguments.Length != 0)
        {
            error = "The designer-partial-placement-refresh case accepts no child arguments.";
            return false;
        }
        return true;
    }

    internal static async Task<GubbTestReceipt> RunAsync(string executable, Action<GubbTestReceipt> emitReceipt,
        CancellationToken token)
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-partial-placement-refresh-");
        string root = fixture.FullName;
        string callerPath = Path.Combine(root, "Form.html");
        string partialPath = Path.Combine(root, "Address.html");
        string cssPath = Path.Combine(root, "Form.css");
        const string originalPartial = "<div style=\"display:block\"><label id=\"caption\" style=\"display:block\">Shared address</label></div>\n";
        string updatedPartial = originalPartial.Replace(OldCaption, NewCaption, StringComparison.Ordinal);
        byte[] callerBytes = Encoding.UTF8.GetBytes(CallerHtml);
        byte[] originalPartialBytes = Encoding.UTF8.GetBytes(originalPartial);
        byte[] updatedPartialBytes = Encoding.UTF8.GetBytes(updatedPartial);
        byte[] cssBytes = "#form { display:block; width:640px; height:360px; }\n#title { display:block; height:32px; }\n#shipping, #billing { display:block; height:60px; }\n"u8.ToArray();

        try
        {
            await File.WriteAllBytesAsync(callerPath, callerBytes, token);
            await File.WriteAllBytesAsync(partialPath, originalPartialBytes, token);
            await File.WriteAllBytesAsync(cssPath, cssBytes, token);
            GubbTestOptions options = new()
            {
                Arguments = [callerPath, "--project-root", root],
                AllowInitialCaptionClick = true
            };
            GubbTestWindowGeometry? geometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                geometry = await window.ReadGeometryAsync(caseToken);
                await RequireSourceAsync(window, CallerHtml, caseToken,
                    "Designer did not open the exact two-placement caller source.");
                await RequireStatusAsync(window.ById("designer-status"),
                    "Saved | preview current - Opened Form.html.", caseToken,
                    "The two HTML partial placements were not present in a current preview.");
                RequireBytes(callerPath, callerBytes, "Opening the caller changed its saved bytes.");
                RequireBytes(partialPath, originalPartialBytes, "Opening the caller changed the shared partial bytes.");

                await SelectTitleAsync(window, caseToken);
                await SelectFirstPartialCaptionAsync(window, caseToken);
                await RequirePartialCaptionAsync(window, OldCaption, caseToken, "The shipping placement did not show the original partial caption.");
                await SelectSecondPartialCaptionAsync(window, caseToken);
                await RequirePartialCaptionAsync(window, OldCaption, caseToken, "The billing placement did not show the original partial caption.");

                await File.WriteAllBytesAsync(partialPath, updatedPartialBytes, caseToken);
                await SelectTitleAsync(window, caseToken);
                GubbTestElement titleField = window.ById("designer-property-text");
                await RequireTextAsync(titleField, OriginalTitle, caseToken,
                    "The caller heading did not retain its original caption before the stale-partial check.");
                await FocusByTabAsync(window, titleField, caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await titleField.TypeTextAsync(EditedTitle, caseToken);
                await ApplyInspectorTextAsync(window, titleField, caseToken);
                await RequireStatusContainsAsync(window.ById("designer-status"),
                    "Saved | preview current - A consumed HTML partial", caseToken,
                    "The Designer did not refuse the Inspector edit after the consumed partial changed.");
                await RequireSourceAsync(window, CallerHtml, caseToken,
                    "The refused Inspector edit changed caller source.");
                RequireBytes(callerPath, callerBytes, "The refused Inspector edit changed caller file bytes.");
                RequireBytes(partialPath, updatedPartialBytes, "The stale-partial refusal changed the external partial edit.");
                await SelectFirstPartialCaptionAsync(window, caseToken);
                await RequirePartialCaptionAsync(window, OldCaption, caseToken,
                    "The stale-partial refusal replaced the old shipping preview before Apply.");
                await SelectSecondPartialCaptionAsync(window, caseToken);
                await RequirePartialCaptionAsync(window, OldCaption, caseToken,
                    "The stale-partial refusal replaced the old billing preview before Apply.");

                await window.ById("designer-apply").ClickAsync(caseToken);
                await RequireStatusStartsWithAsync(window.ById("designer-status"),
                    "Saved | preview current - HTML and linked CSS applied",
                    caseToken, "Applying the caller did not refresh its partial placements.");
                await SelectFirstPartialCaptionAsync(window, caseToken);
                await RequirePartialCaptionAsync(window, NewCaption, caseToken,
                    "Applying the caller did not refresh the shipping placement from the saved partial.");
                await SelectSecondPartialCaptionAsync(window, caseToken);
                await RequirePartialCaptionAsync(window, NewCaption, caseToken,
                    "Applying the caller did not refresh the billing placement from the saved partial.");
                RequireBytes(callerPath, callerBytes, "Applying the caller changed its file bytes.");
                RequireBytes(partialPath, updatedPartialBytes, "Applying the caller changed the saved partial bytes.");

                await SelectTitleAsync(window, caseToken);
                titleField = window.ById("designer-property-text");
                await FocusByTabAsync(window, titleField, caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await titleField.TypeTextAsync(EditedTitle, caseToken);
                await ApplyInspectorTextAsync(window, titleField, caseToken);
                string editedCaller = CallerHtml.Replace($">{OriginalTitle}</h1>", $">{EditedTitle}</h1>", StringComparison.Ordinal);
                await WaitForTextAsync(window.ById("designer-source"), editedCaller, caseToken,
                    "The ordinary caller Inspector edit did not produce the exact heading source.");
                await RequireDraftStatusAsync(window.ById("designer-status"), caseToken);
                RequireBytes(callerPath, callerBytes, "The ordinary caller edit wrote the file before Save.");

                GubbTestElement source = window.ById("designer-source");
                await source.ClickAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlZ, caseToken);
                await WaitForTextAsync(source, CallerHtml, caseToken,
                    "Undo did not restore the exact caller source after the Inspector edit.");
                RequireBytes(callerPath, callerBytes, "Undo changed the caller file bytes.");
                await window.ById("designer-apply").ClickAsync(caseToken);
                await RequireStatusStartsWithAsync(window.ById("designer-status"),
                    "Saved | preview current - HTML and linked CSS applied",
                    caseToken, "Applying the undone caller source did not restore the original heading preview.");
                await SelectTitleAsync(window, caseToken);
                await RequireTextAsync(window.ById("designer-property-text"), OriginalTitle, caseToken,
                    "Applying the undone source did not restore the original heading caption.");
                await SelectFirstPartialCaptionAsync(window, caseToken);
                await RequirePartialCaptionAsync(window, NewCaption, caseToken,
                    "The caller Undo/Apply changed the shipping partial placement.");
                await SelectSecondPartialCaptionAsync(window, caseToken);
                await RequirePartialCaptionAsync(window, NewCaption, caseToken,
                    "The caller Undo/Apply changed the billing partial placement.");
                RequireBytes(callerPath, callerBytes, "The final caller preview changed its saved bytes.");
                RequireBytes(partialPath, updatedPartialBytes, "The final caller preview changed the partial's saved bytes.");
            }, options, token);

            RequireNormalClose(receipt, geometry,
                "The Designer did not close normally after the two-placement partial refresh case.");
            emitReceipt(receipt);
            RequireBytes(callerPath, callerBytes, "The Designer process changed caller bytes on close.");
            RequireBytes(partialPath, updatedPartialBytes, "The Designer process changed partial bytes on close.");
            return receipt;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task SelectTitleAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestTreeViewLeafLocator locator = await window.ReadTreeViewLeafLocatorAsync("designer-document-tree",
            ["<div>  #form", "<h1>  #title"], token);
        await window.ClickTreeViewLeafAsync("designer-document-tree", locator, token);
        await RequireTextAsync(window.ById("designer-property-id"), "title", token,
            "The caller heading was not selected in the Designer outline.");
    }

    private static async Task SelectFirstPartialCaptionAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectTitleAsync(window, token);
        await window.PressAsync(GubbTestKey.Down, token);
        await WaitForPropertyIdAsync(window, "shipping", token,
            "Down from the title did not select the shipping placement.");
        await window.PressAsync(GubbTestKey.Right, token);
        string? selectedId = await WaitForPropertyIdOneOfAsync(window, "shipping", "caption", token,
            "Right did not expand the shipping placement or select its caption.");
        if (selectedId == "shipping")
        {
            await window.PressAsync(GubbTestKey.Right, token);
            await WaitForPropertyIdAsync(window, "caption", token,
                "Right did not select the shipping partial caption after expanding its placement.");
        }
        await RequireTextAsync(window.ById("designer-property-id"), "caption", token,
            "Keyboard navigation did not select the shipping partial caption.");
    }

    private static async Task SelectSecondPartialCaptionAsync(GubbTestWindow window, CancellationToken token)
    {
        await SelectFirstPartialCaptionAsync(window, token);
        await window.PressAsync(GubbTestKey.Down, token);
        await WaitForPropertyIdAsync(window, "billing", token,
            "Down from the shipping caption did not select the billing placement.");
        await window.PressAsync(GubbTestKey.Right, token);
        string? selectedId = await WaitForPropertyIdOneOfAsync(window, "billing", "caption", token,
            "Right did not expand the billing placement or select its caption.");
        if (selectedId == "billing")
        {
            await window.PressAsync(GubbTestKey.Right, token);
            await WaitForPropertyIdAsync(window, "caption", token,
                "Right did not select the billing partial caption after expanding its placement.");
        }
        await RequireTextAsync(window.ById("designer-property-id"), "caption", token,
            "Keyboard navigation did not select the billing partial caption.");
    }

    private static async Task RequirePartialCaptionAsync(GubbTestWindow window, string expected,
        CancellationToken token, string message)
    {
        await RequireTextAsync(window.ById("designer-property-text"), expected, token, message);
    }

    private static async Task ApplyInspectorTextAsync(GubbTestWindow window, GubbTestElement text, CancellationToken token)
    {
        await text.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.ById("designer-property-colour").ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.ById("designer-property-apply-content").ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Space, token);
    }

    private static async Task FocusByTabAsync(GubbTestWindow window, GubbTestElement target, CancellationToken token)
    {
        for (int attempt = 0; attempt < 24; attempt++)
        {
            GubbTestControlState state = await target.ReadStateAsync(token);
            if (state.Focused == true) return;
            await window.PressAsync(GubbTestKey.Tab, token);
        }
        GubbTestControlState final = await target.ReadStateAsync(token);
        throw new InvalidDataException(
            $"Normal Tab navigation did not focus the selected heading's Inspector Text field; observed '{final.Focused}'.");
    }

    private static async Task RequireSourceAsync(GubbTestWindow window, string expected, CancellationToken token, string message)
    {
        GubbTestTextState state = await window.ById("designer-source").ReadTextStateAsync(token);
        if (state.Kind != "TextEditor" || state.Text != expected) throw new InvalidDataException(message);
    }

    private static async Task RequireTextAsync(GubbTestElement element, string expected, CancellationToken token, string message)
    {
        GubbTestTextState state = await element.ReadTextStateAsync(token);
        if (state.Text != expected) throw new InvalidDataException(message);
    }

    private static async Task WaitForPropertyIdAsync(GubbTestWindow window, string expected, CancellationToken token, string message)
    {
        string? actual = await WaitForPropertyIdOneOfAsync(window, expected, null, token, message);
        if (actual != expected)
            throw new InvalidDataException($"{message} Expected '{expected}', observed '{actual ?? "<unavailable>"}'.");
    }

    private static async Task<string?> WaitForPropertyIdOneOfAsync(GubbTestWindow window, string first, string? second,
        CancellationToken token, string message)
    {
        GubbTestElement field = window.ById("designer-property-id");
        Stopwatch elapsed = Stopwatch.StartNew();
        string? actual = null;
        do
        {
            actual = (await field.ReadTextStateAsync(token)).Text;
            if (string.Equals(actual, first, StringComparison.Ordinal) ||
                second is not null && string.Equals(actual, second, StringComparison.Ordinal)) return actual;
            await Task.Delay(TimeSpan.FromMilliseconds(30), token);
        }
        while (elapsed.Elapsed < TimeSpan.FromSeconds(2));

        throw new InvalidDataException($"{message} Observed Inspector ID '{actual ?? "<unavailable>"}'.");
    }

    private static async Task WaitForTextAsync(GubbTestElement element, string expected, CancellationToken token, string message)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        while (true)
        {
            GubbTestTextState state = await element.ReadTextStateAsync(token);
            if (state.Kind == "TextEditor" && state.Text == expected) return;
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(2)) throw new InvalidDataException(message);
            await Task.Delay(TimeSpan.FromMilliseconds(30), token);
        }
    }

    private static async Task RequireStatusAsync(GubbTestElement status, string expected, CancellationToken token, string message)
    {
        GubbTestElementObservation observation = await WaitForStatusAsync(status,
            text => string.Equals(text, expected, StringComparison.Ordinal), token);
        if (observation.Kind != "Label" || observation.Text != expected)
            throw new InvalidDataException($"{message} Observed '{observation.Text ?? "<unavailable>"}'.");
    }

    private static async Task RequireStatusContainsAsync(GubbTestElement status, string expected, CancellationToken token, string message)
    {
        GubbTestElementObservation observation = await WaitForStatusAsync(status,
            text => text.Contains(expected, StringComparison.Ordinal), token);
        if (observation.Kind != "Label" || observation.Text is not { } text || !text.Contains(expected, StringComparison.Ordinal))
            throw new InvalidDataException($"{message} Observed '{observation.Text ?? "<unavailable>"}'.");
    }

    private static async Task RequireStatusStartsWithAsync(GubbTestElement status, string expected, CancellationToken token, string message)
    {
        GubbTestElementObservation observation = await WaitForStatusAsync(status,
            text => text.StartsWith(expected, StringComparison.Ordinal), token);
        if (observation.Kind != "Label" || observation.Text is not { } text || !text.StartsWith(expected, StringComparison.Ordinal))
            throw new InvalidDataException($"{message} Observed '{observation.Text ?? "<unavailable>"}'.");
    }

    private static async Task RequireDraftStatusAsync(GubbTestElement status, CancellationToken token)
    {
        GubbTestElementObservation observation = await WaitForStatusAsync(status,
            text => text.StartsWith("Unsaved | preview current -", StringComparison.Ordinal), token);
        if (observation.Text is not { } text || !text.StartsWith("Unsaved | preview current -", StringComparison.Ordinal))
            throw new InvalidDataException($"The ordinary caller edit did not retain a current unsaved preview. Observed '{observation.Text ?? "<unavailable>"}'.");
    }

    private static async Task<GubbTestElementObservation> WaitForStatusAsync(GubbTestElement status,
        Func<string, bool> predicate, CancellationToken token)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        GubbTestElementObservation observation;
        do
        {
            observation = await status.ObserveForCaseAsync(token);
            if (observation.Text is { } text && predicate(text)) return observation;
            await Task.Delay(TimeSpan.FromMilliseconds(30), token);
        }
        while (elapsed.Elapsed < TimeSpan.FromSeconds(2));
        return observation;
    }

    private static void RequireNormalClose(GubbTestReceipt receipt, GubbTestWindowGeometry? opened, string message)
    {
        if (receipt.Outcome != "passed" || opened is not { } initial || !DesignerCaseSupport.IsExpectedHost(initial.Host) ||
            receipt.Window is not { } closed || !DesignerCaseSupport.IsExpectedHost(closed.Host) || closed.Id != initial.Id || closed.Handle != initial.Handle ||
            receipt.ChildProcessId != initial.ProcessId || receipt.ChildExitCode != 0 || !receipt.CloseRequested ||
            receipt.UserCloseRequested || receipt.ForcedTermination || receipt.CleanupErrors.Count != 0)
        {
            var error = new InvalidDataException(message);
            error.Data["Gubb.UiPilot.Receipt"] = receipt;
            throw error;
        }
    }

    private static void RequireBytes(string path, byte[] expected, string message)
    {
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(expected)) throw new InvalidDataException(message);
    }
}
