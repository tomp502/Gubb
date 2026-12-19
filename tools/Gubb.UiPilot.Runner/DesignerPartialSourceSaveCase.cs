using System.Diagnostics;
using System.Text;
using Gubb.UiPilot;

internal static class DesignerPartialSourceSaveCase
{
    private const string OriginalCaption = "Shared address";
    private const string UpdatedCaption = "Shared delivery address";
    private const string CallerHtml = "<div id=\"form\"><div id=\"shipping\" data-gubb-include=\"Address.html\"></div><div id=\"billing\" data-gubb-include=\"Address.html\"></div></div>";

    internal static bool TryValidateArguments(string executable, string[] arguments, out string? error)
    {
        error = null;
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
        {
            error = "The designer-partial-source-save case requires the Gubb.Designer executable.";
            return false;
        }
        if (arguments.Length != 0)
        {
            error = "The designer-partial-source-save case accepts no child arguments.";
            return false;
        }
        return true;
    }

    internal static async Task<GubbTestReceipt> RunAsync(string executable, Action<GubbTestReceipt> emitReceipt,
        CancellationToken token)
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-partial-source-save-");
        string root = fixture.FullName;
        string partialPath = Path.Combine(root, "Address.html");
        string callerPath = Path.Combine(root, "Form.html");
        const string originalPartial = "<div><label id=\"caption\">Shared address</label></div>";
        string updatedPartial = originalPartial.Replace(OriginalCaption, UpdatedCaption, StringComparison.Ordinal);
        byte[] originalPartialBytes = Encoding.UTF8.GetBytes(originalPartial);
        byte[] updatedPartialBytes = Encoding.UTF8.GetBytes(updatedPartial);
        byte[] callerBytes = Encoding.UTF8.GetBytes(CallerHtml);

        try
        {
            await File.WriteAllBytesAsync(partialPath, originalPartialBytes, token);
            await File.WriteAllBytesAsync(callerPath, callerBytes, token);

            GubbTestOptions partialOptions = new()
            {
                Arguments = ["--preserve-source", partialPath, "--project-root", root, "--partial-source"],
                AllowInitialCaptionClick = true
            };
            GubbTestWindowGeometry? partialGeometry = null;
            GubbTestReceipt partialReceipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                partialGeometry = await window.ReadGeometryAsync(caseToken);
                await RequireTextAsync(window.ById("designer-source"), originalPartial, caseToken,
                    "The source-only Designer process did not open the exact HTML partial.");
                RequireBytes(partialPath, originalPartialBytes, "Opening the source-only partial changed its bytes.");
                GubbTestElement source = window.ById("designer-source");
                await source.ClickAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await source.TypeTextAsync(updatedPartial, caseToken);
                await RequireTextAsync(source, updatedPartial, caseToken,
                    "The source-only Designer editor did not retain the edited caption source.");
                RequireBytes(partialPath, originalPartialBytes, "Editing the shared partial changed disk before Save.");
                await window.ById("designer-save").ClickAsync(caseToken);
                GubbTestElement statusElement = window.ById("designer-status");
                GubbTestElementObservation saveStatus = await WaitForSaveStatusAsync(statusElement, caseToken);
                byte[] savedPartialBytes = await File.ReadAllBytesAsync(partialPath, caseToken);
                string observedStatus = saveStatus.Text ?? "<unavailable>";
                if (!savedPartialBytes.AsSpan().SequenceEqual(updatedPartialBytes))
                    throw new InvalidDataException(
                        $"Saving the shared partial wrote bytes different from the caption edit. Expected UTF-8 hex '{Convert.ToHexString(updatedPartialBytes)}'; actual hex '{Convert.ToHexString(savedPartialBytes)}'; status '{observedStatus}'.");
                RequireSavedSourceStatus(saveStatus);
                RequireBytes(callerPath, callerBytes, "Saving the shared partial changed its caller HTML.");
            }, partialOptions, token);
            RequireNormalClose(partialReceipt, partialGeometry,
                "The source-only partial Designer process did not finish with an ordinary close.");
            emitReceipt(partialReceipt);
            RequireBytes(partialPath, updatedPartialBytes, "The source-only partial process did not retain its saved bytes.");

            return partialReceipt;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task RequireTextAsync(GubbTestElement element, string expected, CancellationToken token, string message)
    {
        GubbTestTextState state = await element.ReadTextStateAsync(token);
        if (state.Kind != "TextEditor" || state.Text != expected) throw new InvalidDataException(message);
    }

    private static void RequireSavedSourceStatus(GubbTestElementObservation observation)
    {
        string? text = observation.Text;
        if (observation.Kind != "Label" || text is null ||
            !text.StartsWith("Saved | preview current - Saved source to", StringComparison.Ordinal))
            throw new InvalidDataException($"Designer did not report saving the edited shared partial source; observed status '{text ?? "<unavailable>"}'.");
    }

    private static async Task<GubbTestElementObservation> WaitForSaveStatusAsync(GubbTestElement status, CancellationToken token)
    {
        const string savedPrefix = "Saved | preview current - Saved source to";
        Stopwatch elapsed = Stopwatch.StartNew();
        GubbTestElementObservation observation;
        do
        {
            observation = await status.ObserveForCaseAsync(token);
            string? text = observation.Text;
            if (text is not null && (text.StartsWith(savedPrefix, StringComparison.Ordinal) ||
                text.StartsWith("Save failed;", StringComparison.Ordinal) ||
                text.StartsWith("Partial save:", StringComparison.Ordinal))) return observation;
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
