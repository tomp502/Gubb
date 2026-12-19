using System.Diagnostics;
using System.Text;
using Gubb.UiPilot;

internal static class DesignerShippingPropertiesCase
{
    private const string InitialPostcode = "AB1 2CD";
    private const string InlineColour = "#123456";
    private const string UpdatedTitle = "Shipping and billing review";

    internal static bool TryValidateArguments(string executable, string[] arguments, out string? error)
    {
        error = null;
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
        {
            error = "The designer-shipping-properties case requires the Gubb.Designer executable.";
            return false;
        }
        if (arguments.Length != 0)
        {
            error = "The designer-shipping-properties case accepts no child arguments.";
            return false;
        }
        return true;
    }

    internal static async Task<GubbTestReceipt> RunAsync(string executable, Action<GubbTestReceipt> emitReceipt,
        CancellationToken token)
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-shipping-properties-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "Form.html");
        string cssPath = Path.Combine(root, "Form.css");
        const string source = "<link rel=\"stylesheet\" href=\"Form.css\">\n<div id=\"order\">\n  <h1 id=\"title\">Shipping and billing</h1>\n  <label id=\"manual-label\" for=\"manual-postcode\">Manual postcode</label>\n  <input id=\"manual-postcode\" type=\"text\">\n</div>\n";
        const string originalInput = "<input id=\"manual-postcode\" type=\"text\">";
        string initialHtml = source;
        string valueHtml = initialHtml.Replace(originalInput,
            $"<input id=\"manual-postcode\" type=\"text\" value=\"{InitialPostcode}\">", StringComparison.Ordinal);
        string colourHtml = valueHtml.Replace(
            $"<input id=\"manual-postcode\" type=\"text\" value=\"{InitialPostcode}\">",
            $"<input id=\"manual-postcode\" type=\"text\" value=\"{InitialPostcode}\" style=\"color: {InlineColour}\">",
            StringComparison.Ordinal);
        string finalHtml = colourHtml.Replace($">Shipping and billing</h1>", $">{UpdatedTitle}</h1>", StringComparison.Ordinal);
        byte[] initialBytes = Encoding.UTF8.GetBytes(initialHtml);
        byte[] finalBytes = Encoding.UTF8.GetBytes(finalHtml);
        byte[] cssBytes = "#order { display: block; width: 600px; padding: 8px; }\nh1 { display: block; height: 32px; font-size: 24px; }\n#manual-label { display: block; height: 24px; }\n#manual-postcode { display: block; width: 260px; height: 32px; }\n"u8.ToArray();

        try
        {
            await File.WriteAllBytesAsync(htmlPath, initialBytes, token);
            await File.WriteAllBytesAsync(cssPath, cssBytes, token);
            GubbTestOptions options = new()
            {
                Arguments = [htmlPath, "--project-root", root],
                AllowInitialCaptionClick = true
            };
            GubbTestWindowGeometry? firstGeometry = null;
            GubbTestReceipt first = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                firstGeometry = await window.ReadGeometryAsync(caseToken);
                await RequireTextAsync(window.ById("designer-source"), initialHtml, caseToken,
                    "Designer did not load the compact ShippingBilling form with its manual postcode field.");
                await RequireCurrentPreviewAsync(window.ById("designer-status"), "Opened Form.html.", caseToken);
                RequireBytes(htmlPath, initialBytes, "Opening the compact ShippingBilling form changed its HTML bytes.");
                await SelectNodeAsync(window, ["<div>  #order", "<input>  #manual-postcode"], caseToken);
                await RequireTextAsync(window.ById("designer-property-id"), "manual-postcode", caseToken,
                    "The Inspector did not select the manual postcode input.");
                await RequireLabelAsync(window.ById("designer-property-control-type"), "TextBox", caseToken,
                    "The manual postcode was not a TextBox in the Inspector.");
                await RequireTextAsync(window.ById("designer-property-text"), "", caseToken,
                    "The Inspector did not show the source's initially empty manual postcode.");

                GubbTestElement text = window.ById("designer-property-text");
                await text.ClickAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await text.TypeTextAsync(InitialPostcode, caseToken);
                await ApplyFromTextFieldAsync(window, text, caseToken);
                await WaitForTextAsync(window.ById("designer-source"), valueHtml, caseToken,
                    "Applying the manual postcode value changed source beyond one value attribute.");
                await RequireCurrentDraftStatusAsync(window.ById("designer-status"), caseToken);
                await RequireTextAsync(window.ById("designer-property-text"), InitialPostcode, caseToken,
                    "The Inspector did not retain the newly applied manual postcode value.");
                RequireBytes(htmlPath, initialBytes, "Applying the value changed the HTML file before Save.");

                GubbTestElement colour = window.ById("designer-property-colour");
                await colour.ClickAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await colour.TypeTextAsync(InlineColour, caseToken);
                await ApplyFromColourFieldAsync(window, colour, caseToken);
                await WaitForTextAsync(window.ById("designer-source"), colourHtml, caseToken,
                    "Applying the manual postcode colour changed source beyond the one colour declaration.");
                await RequireCurrentDraftStatusAsync(window.ById("designer-status"), caseToken);
                await RequireTextAsync(window.ById("designer-property-text"), InitialPostcode, caseToken,
                    "Applying the colour changed the authored manual postcode value.");
                RequireBytes(htmlPath, initialBytes, "Applying the colour changed the HTML file before Save.");
                RequireBytes(cssPath, cssBytes, "Applying the colour changed the linked stylesheet before Save.");

                await window.ById("designer-save").ClickAsync(caseToken);
                await RequireSavedStatusAsync(window.ById("designer-status"), caseToken);
                RequireBytes(htmlPath, Encoding.UTF8.GetBytes(colourHtml),
                    "Saving the postcode value and colour did not write the exact expected source.");

                await SelectNodeAsync(window, ["<div>  #order", "<h1>  #title"], caseToken);
                await RequireTextAsync(window.ById("designer-property-id"), "title", caseToken,
                    "The heading selection changed unexpectedly before its caption edit.");
                await RequireTextAsync(window.ById("designer-property-text"), "Shipping and billing", caseToken,
                    "The Inspector did not show the original heading caption.");
                GubbTestElement textField = window.ById("designer-property-text");
                await FocusByTabAsync(window, textField, caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await textField.TypeTextAsync(UpdatedTitle, caseToken);
                await ApplyFromTextFieldAsync(window, textField, caseToken);
                await WaitForTextAsync(window.ById("designer-source"), finalHtml, caseToken,
                    "Applying the heading caption changed source beyond the postcode colour and caption.");
                await RequireCurrentDraftStatusAsync(window.ById("designer-status"), caseToken);
                RequireBytes(htmlPath, Encoding.UTF8.GetBytes(colourHtml),
                    "Applying the heading caption changed the previously saved postcode value or colour before Save.");
                await window.ById("designer-save").ClickAsync(caseToken);
                await RequireSavedStatusAsync(window.ById("designer-status"), caseToken);
                RequireBytes(htmlPath, finalBytes, "Saving the Designer property edits did not write exactly the expected source.");
            }, options, token);
            RequireNormalClose(first, firstGeometry, "Designer did not close normally after the ShippingBilling property edits.");
            emitReceipt(first);
            RequireBytes(htmlPath, finalBytes, "The first Designer process did not retain the saved ShippingBilling edits.");

            GubbTestWindowGeometry? reopenedGeometry = null;
            GubbTestReceipt reopened = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                reopenedGeometry = await window.ReadGeometryAsync(caseToken);
                await RequireTextAsync(window.ById("designer-source"), finalHtml, caseToken,
                    "Reopening Designer did not load the saved ShippingBilling form.");
                await RequireCurrentPreviewAsync(window.ById("designer-status"), "Opened Form.html.", caseToken);
                await SelectNodeAsync(window, ["<div>  #order", "<input>  #manual-postcode"], caseToken);
                await RequireTextAsync(window.ById("designer-property-text"), InitialPostcode, caseToken,
                    "Reopening Designer did not restore the manual postcode value.");
                await RequireTextAsync(window.ById("designer-property-colour"), InlineColour, caseToken,
                    "Reopening Designer did not restore the authored manual postcode colour.");
                await SelectNodeAsync(window, ["<div>  #order", "<h1>  #title"], caseToken);
                await RequireTextAsync(window.ById("designer-property-text"), UpdatedTitle, caseToken,
                    "Reopening Designer did not restore the edited heading caption.");
                RequireBytes(htmlPath, finalBytes, "Reopening Designer changed the saved ShippingBilling source.");
            }, options, token);
            RequireNormalClose(reopened, reopenedGeometry, "Designer did not close normally after reopening ShippingBilling.");
            RequireBytes(htmlPath, finalBytes, "The reopened Designer process changed the saved ShippingBilling source.");
            emitReceipt(reopened);
            return reopened;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task SelectNodeAsync(GubbTestWindow window, IReadOnlyList<string> path, CancellationToken token)
    {
        GubbTestTreeViewLeafLocator locator = await window.ReadTreeViewLeafLocatorAsync("designer-document-tree", path, token);
        await window.ClickTreeViewLeafAsync("designer-document-tree", locator, token);
    }

    private static async Task RequireTextAsync(GubbTestElement element, string expected, CancellationToken token, string message)
    {
        GubbTestTextState state = await element.ReadTextStateAsync(token);
        if (state.Text != expected) throw new InvalidDataException(message);
    }

    private static async Task RequireLabelAsync(GubbTestElement element, string expected, CancellationToken token, string message)
    {
        GubbTestElementObservation observation = await element.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text != expected) throw new InvalidDataException(message);
    }

    private static async Task RequireCurrentPreviewAsync(GubbTestElement status, string openedMessage, CancellationToken token)
    {
        GubbTestElementObservation observation = await status.ObserveForCaseAsync(token);
        string expected = $"Saved | preview current - {openedMessage}";
        if (observation.Kind != "Label" || observation.Text != expected)
            throw new InvalidDataException($"The compact ShippingBilling source did not produce its current preview; expected '{expected}', observed '{observation.Text ?? "<unavailable>"}'.");
    }

    private static async Task RequireSavedStatusAsync(GubbTestElement status, CancellationToken token)
    {
        GubbTestElementObservation observation = await WaitForStatusAsync(status,
            text => text.StartsWith("Saved | preview current - Saved source to", StringComparison.Ordinal), token);
        if (observation.Kind != "Label" || observation.Text is not { } text || !text.StartsWith("Saved | preview current - Saved source to", StringComparison.Ordinal))
            throw new InvalidDataException("Saving the ShippingBilling property edits did not report a current saved preview.");
    }

    private static async Task RequireCurrentDraftStatusAsync(GubbTestElement status, CancellationToken token)
    {
        GubbTestElementObservation observation = await WaitForStatusAsync(status,
            text => text.StartsWith("Unsaved | preview current -", StringComparison.Ordinal), token);
        if (observation.Kind != "Label" || observation.Text is not { } text ||
            !text.StartsWith("Unsaved | preview current -", StringComparison.Ordinal))
            throw new InvalidDataException($"The Designer did not retain a current unsaved preview after the property edit; observed '{observation.Text ?? "<unavailable>"}'.");
    }

    private static async Task ApplyFromTextFieldAsync(GubbTestWindow window, GubbTestElement textField, CancellationToken token)
    {
        await textField.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await window.ById("designer-property-colour").ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await ApplyFocusedContentButtonAsync(window, token);
    }

    private static async Task ApplyFromColourFieldAsync(GubbTestWindow window, GubbTestElement colourField, CancellationToken token)
    {
        await colourField.ExpectFocusedAsync(token);
        await window.PressAsync(GubbTestKey.Tab, token);
        await ApplyFocusedContentButtonAsync(window, token);
    }

    private static async Task ApplyFocusedContentButtonAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestElement apply = window.ById("designer-property-apply-content");
        await apply.ExpectFocusedAsync(token);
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
            $"Normal Tab navigation did not focus the Inspector Text field after 24 controls; observed kind '{final.Kind}', focus '{final.Focused}'.");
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

    private static async Task<GubbTestElementObservation> WaitForStatusAsync(GubbTestElement element,
        Func<string, bool> matches, CancellationToken token)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        GubbTestElementObservation observation;
        do
        {
            observation = await element.ObserveForCaseAsync(token);
            if (observation.Text is { } text && matches(text)) return observation;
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
