using System.Text;
using System.Text.RegularExpressions;
using Gubb.UiPilot;

internal static class DesignerModelReopenCase
{
    private const string InitialHtml = "<!doctype html><html><head></head><body><div id=\"form\" style=\"display: block; width: 420px; height: 180px\"><gubb-date-picker id=\"gallery-date-masked\" style=\"width: 280px\" picker-mode=\"masked\" selected-date=\"2026-11-23\"></gubb-date-picker></div></body></html>";

    internal static async Task<GubbTestReceipt> RunAsync(string executable,
        Action<GubbTestReceipt> emitReceipt, CancellationToken token, bool boundGrid = false)
    {
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
            throw new ArgumentException("The designer-model-reopen case requires Gubb.Designer executable.", nameof(executable));

        if (boundGrid)
        {
            const string html = """
                <!doctype html><html><head></head><body><div id="form" gubb-model="Samples.Model" style="display: block; width: 420px; height: 180px">
                  <gubb-data-grid id="grid" style="display: block; width: 280px; height: 130px" bind-items="Rows"
                      bind-columns="Columns" row-key="Id" bind-selected-row-key="SelectedRow">
                    <gubb-column header="Name" width="100" binding="EditableName"></gubb-column>
                    <gubb-column header="Code" width="80"></gubb-column>
                  </gubb-data-grid>
                </div></body></html>
                """;
            return await RunWidthEditAndReopenAsync(executable, emitReceipt, token, html,
                "grid", "DataGrid", "280px", "320px", "bound-grid", useProject: true);
        }

        _ = await RunWidthEditAndReopenAsync(executable, emitReceipt, token, InitialHtml,
            "gallery-date-masked", "DatePicker", "280px", "320px", "model-reopen");
        return await RunProgressOmissionAsync(executable, emitReceipt, token);
    }

    private static async Task<GubbTestReceipt> RunWidthEditAndReopenAsync(string executable,
        Action<GubbTestReceipt> emitReceipt, CancellationToken token, string initialHtml,
        string controlId, string controlType, string initialWidth, string editedWidth, string caseName, bool useProject = false)
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-model-reopen-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "workspace.html");
        byte[] initialBytes = new UTF8Encoding(false).GetBytes(initialHtml);
        string expectedHtml = initialHtml.Replace($"width: {initialWidth}", $"width: {editedWidth}", StringComparison.Ordinal);
        byte[] expectedBytes = new UTF8Encoding(false).GetBytes(expectedHtml);
        if (expectedHtml == initialHtml)
            throw new InvalidOperationException($"The {caseName} fixture did not contain its expected initial width.");
        string projectPath = Path.Combine(root, "Workspace.csproj");
        GubbTestOptions options = new()
        {
            Arguments = useProject ? [htmlPath, "--project", projectPath] : [htmlPath, "--project-root", root],
            AllowInitialCaptionClick = true
        };

        try
        {
            if (useProject)
            {
                await File.WriteAllTextAsync(projectPath, """
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                      <ItemGroup><GubbForm Include="workspace.html" BindingClass="Samples.GridView" /></ItemGroup>
                    </Project>
                    """, token);
            }
            await File.WriteAllBytesAsync(htmlPath, initialBytes, token);
            GubbTestWindowGeometry? firstGeometry = null;
            GubbTestReceipt first = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                firstGeometry = await window.ReadGeometryAsync(caseToken);
                RequirePositiveGeometry(firstGeometry);
                await RequireTextAsync(window.ById("designer-source"), initialHtml, caseToken,
                    $"Designer did not load the exact disposable {controlType} form.");
                await RequireOpenedStatusAsync(window, htmlPath, caseToken);
                await RequireTextAsync(window.ById("designer-property-id"), controlId, caseToken,
                    $"Designer did not initially select the {controlType}.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), controlType,
                    $"selected {controlType} type", caseToken);
                await RequireTextAsync(window.ById("designer-property-width"), initialWidth, caseToken,
                    $"The selected {controlType} did not show its authored inline width.");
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
                await width.TypeTextAsync(editedWidth, caseToken);
                await RequireTextAsync(width, editedWidth, caseToken,
                    "The Width field did not retain the requested inline width.");
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await height.ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await applyFields.ExpectFocusedAsync(caseToken);
                await applyFields.ClickAsync(caseToken);

                await RequireTextAsync(window.ById("designer-source"), expectedHtml, caseToken,
                    "Applying the Width edit changed source beyond the one inline width value.");
                await RequireTextAsync(window.ById("designer-property-id"), controlId, caseToken,
                    $"Applying the Width edit changed the selected {controlType} ID.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), controlType,
                    $"{controlType} type after applying Width", caseToken);
                await RequireTextAsync(window.ById("designer-property-width"), editedWidth, caseToken,
                    "The preview did not retain the applied inline width.");
                string status = await ReadLabelAsync(window, "designer-status", caseToken);
                if (!status.StartsWith("Unsaved | preview current -", StringComparison.Ordinal))
                    throw new InvalidDataException($"Applying the Width edit did not leave a current unsaved preview: '{status}'.");
                RequireBytes(htmlPath, initialBytes, "Applying the Width edit changed the file before Save.");

                await window.ById("designer-save").ClickAsync(caseToken);
                status = await ReadLabelAsync(window, "designer-status", caseToken);
                if (!status.StartsWith("Saved | preview current - Saved source to", StringComparison.Ordinal))
                    throw new InvalidDataException($"Saving the {controlType} Width edit did not report a current saved preview: '{status}'.");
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
                await RequireTextAsync(window.ById("designer-property-id"), controlId, caseToken,
                    $"Reopening Designer did not select the saved {controlType}.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), controlType,
                    $"reopened {controlType} type", caseToken);
                await RequireTextAsync(window.ById("designer-property-width"), editedWidth, caseToken,
                    "Reopening Designer did not restore the saved inline Width value.");
                string status = await ReadLabelAsync(window, "designer-status", caseToken);
                if (!status.StartsWith("Saved | preview current -", StringComparison.Ordinal))
                    throw new InvalidDataException($"The reopened {controlType} preview was not current: '{status}'.");
                RequireBytes(htmlPath, expectedBytes, "Reopening Designer changed the saved HTML bytes.");
            }, options, token);

            RequireNormalClose(reopened, reopenedGeometry, "The reopened Designer did not end with an ordinary close.");
            RequireBytes(htmlPath, expectedBytes, "The reopened Designer run changed the saved HTML bytes.");
            emitReceipt(reopened);
            return reopened;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<GubbTestReceipt> RunProgressOmissionAsync(string executable,
        Action<GubbTestReceipt> emitReceipt, CancellationToken token)
    {
        const string initialHtml = "<div id=\"form\" style=\"display: block; width: 420px; height: 180px\"><progress id=\"busy\" max=\"100\" style=\"display: block; height: 16px\"></progress></div>";
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-progress-omission-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "progress.html");
        byte[] initialBytes = new UTF8Encoding(false).GetBytes(initialHtml);
        string? savedHtml = null;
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
                await RequireTextAsync(window.ById("designer-source"), initialHtml, caseToken,
                    "Designer did not load the exact indeterminate ProgressBar source.");
                await RequireOpenedStatusAsync(window, htmlPath, caseToken);
                await RequireTextAsync(window.ById("designer-property-id"), "busy", caseToken,
                    "Designer did not initially select the ProgressBar.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), "ProgressBar",
                    "selected ProgressBar type", caseToken);
                GubbTestNumericUpDownState initialValue = await window.ById("designer-property-number")
                    .ReadNumericUpDownStateAsync(caseToken);
                if (initialValue.Value != 0)
                    throw new InvalidDataException($"An omitted ProgressBar value did not show zero in the Inspector; observed {initialValue.Value}.");
                await window.ById("designer-use-progress-percentage")
                    .ExpectStateAsync(new(Visible: true, Enabled: true), caseToken);
                RequireBytes(htmlPath, initialBytes, "Opening the omitted ProgressBar form changed its file bytes.");

                GubbTestElement width = window.ById("designer-property-width");
                GubbTestElement id = window.ById("designer-property-id");
                await id.ClickAsync(caseToken);
                await id.ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await window.ById("designer-property-classes").ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await width.ExpectFocusedAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await width.TypeTextAsync("240px", caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await window.ById("designer-property-height").ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                GubbTestElement applyFields = window.ById("designer-property-apply-fields");
                await applyFields.ExpectFocusedAsync(caseToken);
                await applyFields.ClickAsync(caseToken);
                await RequireTextAsync(width, "240px", caseToken,
                    "Applying the unrelated ProgressBar Width edit did not retain 240px in the Inspector.");

                string styledHtml = await ReadSourceAsync(window, caseToken);
                RequireProgressMarkup(styledHtml, expectedWidth: true, expectedValue: false,
                    "An unrelated Inspector width edit did not preserve omitted progress.");
                RequireBytes(htmlPath, initialBytes, "The Inspector width edit changed progress source on disk before Save.");
                await window.ById("designer-save").ClickAsync(caseToken);
                await RequireSavedStatusAsync(window, caseToken,
                    "Saving the unrelated width edit did not report a current saved preview.");
                RequireProgressMarkup(await ReadSourceAsync(window, caseToken), expectedWidth: true, expectedValue: false,
                    "Saving the unrelated Inspector edit added an authored ProgressBar value.");
                byte[] savedOmittedBytes = new UTF8Encoding(false).GetBytes(styledHtml);
                RequireBytes(htmlPath, savedOmittedBytes, "Saving the unrelated edit did not write the exact omitted-value source.");

                await window.ById("designer-use-progress-percentage").ClickAsync(caseToken);
                GubbTestNumericUpDownState explicitValue = await window.ById("designer-property-number")
                    .ReadNumericUpDownStateAsync(caseToken);
                if (explicitValue.Value != 0)
                    throw new InvalidDataException($"Use percentage did not select an explicit zero; observed {explicitValue.Value}.");
                savedHtml = await ReadSourceAsync(window, caseToken);
                RequireProgressMarkup(savedHtml, expectedWidth: true, expectedValue: true,
                    "Use percentage did not write explicit zero while retaining the unrelated width edit.");
                RequireBytes(htmlPath, savedOmittedBytes, "Applying Use percentage wrote the source before Save.");

                await window.ById("designer-save").ClickAsync(caseToken);
                await RequireSavedStatusAsync(window, caseToken,
                    "Saving explicit zero did not report a current saved preview.");
                RequireBytes(htmlPath, new UTF8Encoding(false).GetBytes(savedHtml),
                    "Saving explicit zero did not write the exact source shown in the editor.");
            }, options, token);

            RequireNormalClose(first, firstGeometry, "The ProgressBar Inspector edit did not end with an ordinary close.");
            byte[] expectedBytes = new UTF8Encoding(false).GetBytes(
                savedHtml ?? throw new InvalidDataException("The explicit ProgressBar value source was not captured."));
            RequireBytes(htmlPath, expectedBytes, "The first Designer run did not retain the saved explicit-zero source.");
            emitReceipt(first);

            GubbTestWindowGeometry? reopenedGeometry = null;
            GubbTestReceipt reopened = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                reopenedGeometry = await window.ReadGeometryAsync(caseToken);
                RequirePositiveGeometry(reopenedGeometry);
                await RequireTextAsync(window.ById("designer-source"), savedHtml!, caseToken,
                    "Reopening Designer did not restore the saved explicit-zero ProgressBar source.");
                await RequireOpenedStatusAsync(window, htmlPath, caseToken);
                await RequireTextAsync(window.ById("designer-property-id"), "busy", caseToken,
                    "Reopening Designer did not select the saved ProgressBar.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), "ProgressBar",
                    "reopened ProgressBar type", caseToken);
                GubbTestNumericUpDownState reopenedValue = await window.ById("designer-property-number")
                    .ReadNumericUpDownStateAsync(caseToken);
                if (reopenedValue.Value != 0)
                    throw new InvalidDataException($"Reopening Designer did not restore explicit zero; observed {reopenedValue.Value}.");
                await window.ById("designer-use-progress-percentage").ExpectStateAsync(
                    new(Visible: false), caseToken);
                RequireBytes(htmlPath, expectedBytes, "Reopening Designer changed the saved explicit-zero ProgressBar bytes.");
            }, options, token);

            RequireNormalClose(reopened, reopenedGeometry,
                "The reopened explicit-zero ProgressBar form did not end with an ordinary close.");
            RequireBytes(htmlPath, expectedBytes, "The reopened Designer run changed the saved ProgressBar bytes.");
            return reopened;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<string> ReadSourceAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestTextState state = await window.ById("designer-source").ReadTextStateAsync(token);
        if (state.Kind != "TextEditor" || state.Text is not { } source)
            throw new InvalidDataException("The Designer source editor did not expose its current HTML text.");
        return source;
    }

    private static void RequireProgressMarkup(string source, bool expectedWidth, bool expectedValue, string message)
    {
        int progressIndex = source.IndexOf("<progress", StringComparison.Ordinal);
        if (progressIndex < 0)
            throw new InvalidDataException(message + " The ProgressBar declaration was not found.");

        int progressEnd = source.IndexOf('>', progressIndex);
        if (progressEnd < progressIndex)
            throw new InvalidDataException(message + " The ProgressBar declaration was incomplete.");

        string markup = source[progressIndex..(progressEnd + 1)];
        bool hasWidth = markup.Contains("width: 240px", StringComparison.Ordinal);
        bool hasExpectedIdentityAndMaximum = markup.Contains("id=\"busy\"", StringComparison.Ordinal) &&
            markup.Contains("max=\"100\"", StringComparison.Ordinal);
        bool hasValueAttribute = Regex.IsMatch(markup, "\\svalue\\s*=", RegexOptions.CultureInvariant);
        bool hasExplicitZero = Regex.IsMatch(markup, "\\svalue\\s*=\\s*\"0\"", RegexOptions.CultureInvariant);
        if (!hasExpectedIdentityAndMaximum || hasWidth != expectedWidth ||
            hasValueAttribute != expectedValue || (expectedValue && !hasExplicitZero))
            throw new InvalidDataException(message + $" Observed '{markup}'.");
    }

    private static async Task RequireSavedStatusAsync(GubbTestWindow window, CancellationToken token, string message)
    {
        string status = await ReadLabelAsync(window, "designer-status", token);
        if (!status.StartsWith("Saved | preview current - Saved source to", StringComparison.Ordinal))
            throw new InvalidDataException(message + $" Observed '{status}'.");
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
            GubbTest.AttachReceipt(error, receipt);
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
