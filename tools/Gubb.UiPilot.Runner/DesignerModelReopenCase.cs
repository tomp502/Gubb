using System.Text;
using Gubb.UiPilot;

internal static class DesignerModelReopenCase
{
    private const string InitialHtml = "<!doctype html><html><head></head><body><div id=\"form\" style=\"display: block; width: 420px; height: 180px\"><div id=\"gallery-date-masked\" style=\"width: 280px\" data-gubb-datepicker=\"true\" data-gubb-picker-mode=\"masked\" data-gubb-selected-date=\"2026-11-23\"></div></div></body></html>";

    internal static async Task<GubbTestReceipt> RunAsync(string executable,
        Action<GubbTestReceipt> emitReceipt, CancellationToken token)
    {
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
            throw new ArgumentException("The designer-model-reopen case requires Gubb.Designer executable.", nameof(executable));

        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-model-reopen-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "workspace.html");
        byte[] initialBytes = new UTF8Encoding(false).GetBytes(InitialHtml);
        string expectedHtml = InitialHtml.Replace("width: 280px", "width: 320px", StringComparison.Ordinal);
        byte[] expectedBytes = new UTF8Encoding(false).GetBytes(expectedHtml);
        GubbTestOptions options = new()
        {
            Arguments = [htmlPath, "--project-root", root],
            AllowInitialCaptionClick = true
        };

        try
        {
            await File.WriteAllBytesAsync(htmlPath, initialBytes, token);
            GubbTestWindowGeometry? firstGeometry = null;
            GubbTestReceipt first = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                firstGeometry = await window.ReadGeometryAsync(caseToken);
                RequirePositiveGeometry(firstGeometry);
                await RequireTextAsync(window.ById("designer-source"), InitialHtml, caseToken,
                    "Designer did not load the exact disposable masked DatePicker form.");
                await RequireOpenedStatusAsync(window, htmlPath, caseToken);
                await RequireTextAsync(window.ById("designer-property-id"), "gallery-date-masked", caseToken,
                    "Designer did not initially select the form's first DatePicker.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), "DatePicker",
                    "selected masked DatePicker type", caseToken);
                await RequireTextAsync(window.ById("designer-property-width"), "280px", caseToken,
                    "The selected DatePicker did not show its authored inline width.");
                RequireBytes(htmlPath, initialBytes, "Opening the disposable form changed its file bytes.");

                GubbTestElement id = window.ById("designer-property-id");
                GubbTestElement classes = window.ById("designer-property-classes");
                GubbTestElement width = window.ById("designer-property-width");
                GubbTestElement height = window.ById("designer-property-height");
                GubbTestElement applyFields = window.ById("designer-property-apply-fields");
                await id.ClickAsync(caseToken);
                await id.ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await classes.ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await width.ExpectFocusedAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await width.TypeTextAsync("320px", caseToken);
                await RequireTextAsync(width, "320px", caseToken,
                    "The Width field did not retain the requested inline width.");
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await height.ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await applyFields.ExpectFocusedAsync(caseToken);
                await applyFields.ClickAsync(caseToken);

                await RequireTextAsync(window.ById("designer-source"), expectedHtml, caseToken,
                    "Applying the Width edit changed source beyond the one inline width value.");
                await RequireTextAsync(window.ById("designer-property-id"), "gallery-date-masked", caseToken,
                    "Applying the Width edit changed the selected DatePicker ID.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), "DatePicker",
                    "DatePicker type after applying Width", caseToken);
                await RequireTextAsync(window.ById("designer-property-width"), "320px", caseToken,
                    "The preview did not retain the applied inline width.");
                string status = await ReadLabelAsync(window, "designer-status", caseToken);
                if (!status.StartsWith("Unsaved | preview current -", StringComparison.Ordinal))
                    throw new InvalidDataException($"Applying the Width edit did not leave a current unsaved preview: '{status}'.");
                RequireBytes(htmlPath, initialBytes, "Applying the Width edit changed the file before Save.");

                await window.ById("designer-save").ClickAsync(caseToken);
                status = await ReadLabelAsync(window, "designer-status", caseToken);
                if (!status.StartsWith("Saved | preview current - Saved source to", StringComparison.Ordinal))
                    throw new InvalidDataException($"Saving the DatePicker Width edit did not report a current saved preview: '{status}'.");
                await RequireTextAsync(window.ById("designer-source"), expectedHtml, caseToken,
                    "Saving the Width edit changed the exact edited source.");
                RequireBytes(htmlPath, expectedBytes, "Saved HTML bytes did not contain only the requested Width edit.");
            }, options, token);

            RequireNormalClose(first, firstGeometry, "The first Designer save did not end with an ordinary close.");
            RequireBytes(htmlPath, expectedBytes, "The first Designer run did not leave the exact saved source.");
            emitReceipt(first);

            GubbTestWindowGeometry? reopenedGeometry = null;
            GubbTestReceipt reopened = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                reopenedGeometry = await window.ReadGeometryAsync(caseToken);
                RequirePositiveGeometry(reopenedGeometry);
                await RequireTextAsync(window.ById("designer-source"), expectedHtml, caseToken,
                    "Reopening Designer did not load the exact saved HTML source.");
                await RequireOpenedStatusAsync(window, htmlPath, caseToken);
                await RequireTextAsync(window.ById("designer-property-id"), "gallery-date-masked", caseToken,
                    "Reopening Designer did not select the saved DatePicker.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), "DatePicker",
                    "reopened masked DatePicker type", caseToken);
                await RequireTextAsync(window.ById("designer-property-width"), "320px", caseToken,
                    "Reopening Designer did not restore the saved inline Width value.");
                string status = await ReadLabelAsync(window, "designer-status", caseToken);
                if (!status.StartsWith("Saved | preview current -", StringComparison.Ordinal))
                    throw new InvalidDataException($"The reopened DatePicker preview was not current: '{status}'.");
                RequireBytes(htmlPath, expectedBytes, "Reopening Designer changed the saved HTML bytes.");
            }, options, token);

            RequireNormalClose(reopened, reopenedGeometry, "The reopened Designer did not end with an ordinary close.");
            RequireBytes(htmlPath, expectedBytes, "The reopened Designer run changed the saved HTML bytes.");
            return reopened;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static void RequirePositiveGeometry(GubbTestWindowGeometry? geometry)
    {
        if (geometry is not { ProcessId: not 0 } current || !DesignerCaseSupport.IsExpectedHost(current.Host) || !DesignerCaseSupport.HasExpectedHandle(current) ||
            !double.IsFinite(current.Scale) || current.Scale <= 0 ||
            !double.IsFinite(current.ContentWidth) || current.ContentWidth <= 0 ||
            !double.IsFinite(current.ContentHeight) || current.ContentHeight <= 0)
            throw new InvalidDataException("Designer did not publish positive window geometry.");
    }

    private static void RequireNormalClose(GubbTestReceipt receipt, GubbTestWindowGeometry? opened, string message)
    {
        if (receipt.Outcome != "passed" || opened is not { } initial ||
            receipt.Window is not { } closed || !DesignerCaseSupport.IsExpectedHost(closed.Host) || closed.Id != initial.Id || closed.Handle != initial.Handle ||
            receipt.ChildProcessId != initial.ProcessId || receipt.ChildExitCode != 0 || !receipt.CloseRequested ||
            receipt.UserCloseRequested || receipt.ForcedTermination || receipt.CleanupErrors.Count != 0)
        {
            var error = new InvalidDataException(message);
            error.Data["Gubb.UiPilot.Receipt"] = receipt;
            throw error;
        }
    }

    private static async Task RequireOpenedStatusAsync(GubbTestWindow window, string htmlPath, CancellationToken token)
    {
        string status = await ReadLabelAsync(window, "designer-status", token);
        string expected = $"Saved | preview current - Opened {Path.GetFileName(htmlPath)}.";
        if (status != expected)
            throw new InvalidDataException($"Designer did not report the expected committed preview; expected '{expected}', observed '{status}'.");
    }

    private static async Task RequireTextAsync(GubbTestElement element, string expected, CancellationToken token, string message)
    {
        GubbTestTextState state = await element.ReadTextStateAsync(token);
        if (state.Text != expected)
            throw new InvalidDataException($"{message} Observed kind={state.Kind}, text='{state.Text ?? "<unavailable>"}'.");
    }

    private static async Task RequireLabelContentAsync(GubbTestElement element, string expected, string description,
        CancellationToken token)
    {
        GubbTestElementObservation observation = await element.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text != expected)
            throw new InvalidDataException($"The {description} was not the Label '{expected}'.");
    }

    private static async Task<string> ReadLabelAsync(GubbTestWindow window, string id, CancellationToken token)
    {
        GubbTestElementObservation observation = await window.ById(id).ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text is not { } text)
            throw new InvalidDataException($"The {id} observation was not a readable Label.");
        return text;
    }

    private static void RequireBytes(string path, byte[] expected, string message)
    {
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(expected))
            throw new InvalidDataException(message);
    }
}
