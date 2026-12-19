using System.Text;
using Gubb.UiPilot;

internal static class DesignerSourceModelsCase
{
    private const string InvalidCheckboxHtml = """
        <div id="form" style="display:block;width:300px;height:100px">
          <input id="box" type="checkbox" data-gubb-three-state="true" data-gubb-indeterminate="true" style="display:block">
        </div>
        """;

    private const string InvalidComboBoxHtml =
        "<div id=\"form\" style=\"display:block;width:300px;height:100px\">\n" +
        "  <div id=\"combo\" data-gubb-combobox=\"true\" data-gubb-text=\"Alpha\">\n" +
        "<option>Alpha</option>\n" +
        "  </div>\n" +
        "</div>\n";

    private const string InitialHtml = """
        <div id="form" style="display: block; width: 620px; height: 360px">
          <input id="mixed-switch" type="checkbox" data-gubb-appearance="switch" data-gubb-three-state="true" data-gubb-indeterminate="true" tabindex="-1" style="display: block; height: 28px">
          <input id="binary-check" type="checkbox" checked tabindex="0" style="display: block; height: 28px">
          <div id="suggestions-on" data-gubb-combobox="true" data-gubb-text="South &amp; Bay" data-gubb-suggestions="true" data-gubb-on-value-changed="selection-changed"><option>North &amp; West</option><option> South &amp; West </option><option>South &amp; Bay</option></div>
          <div id="suggestions-off" data-gubb-combobox="true" data-gubb-text="Plain"><option>Plain</option><option>Other</option></div>
        </div>
        """;

    internal static async Task<GubbTestReceipt> RunAsync(string executable, Action<GubbTestReceipt> emitReceipt,
        CancellationToken token)
    {
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
            throw new ArgumentException("The Designer source-model case requires Gubb.Designer executable.", nameof(executable));

        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-source-models-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "models.html");
        byte[] initialBytes = new UTF8Encoding(false).GetBytes(InitialHtml);
        byte[] savedBytes = [];
        string? savedHtml = null;
        var options = new GubbTestOptions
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
                await RequireSourceAsync(window, InitialHtml, caseToken, "Open did not retain the standalone HTML fragment.");
                await RequireOpenedStatusAsync(window, htmlPath, caseToken);
                RequireBytes(htmlPath, initialBytes, "Opening the form changed its saved bytes.");

                await SelectNodeAsync(window, "mixed-switch", caseToken);
                await RequireLabelAsync(window.ById("designer-property-control-type"), "CheckBox", caseToken,
                    "The selected mixed model was not a CheckBox.");
                GubbTestControlState initialMixedInspector = await window.ById("designer-property-checked").ReadStateAsync(caseToken);
                if (initialMixedInspector.Value is not { IsChecked: true, IsIndeterminate: true })
                    throw new InvalidDataException("The Inspector did not expose the mixed CheckBox's checked and indeterminate state.");
                GubbTestElement width = window.ById("designer-property-width");
                await window.ById("designer-property-id").ClickAsync(caseToken);
                await window.ById("designer-property-id").ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await window.ById("designer-property-classes").ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await width.ExpectFocusedAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await width.TypeTextAsync("164px", caseToken);
                await RequireTextAsync(width, "164px", caseToken, "The first Inspector edit did not retain its Width value.");
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await window.ById("designer-property-height").ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await window.ById("designer-property-apply-fields").ExpectFocusedAsync(caseToken);
                await window.ById("designer-property-apply-fields").ClickAsync(caseToken);

                savedHtml = await ReadSourceAsync(window, caseToken);
                RequireModelMarkup(savedHtml, binaryChecked: true);
                await RequireTextAsync(width, "164px", caseToken, "Applying the Inspector edit did not retain its Width value.");
                await RequireStatusStartsWithAsync(window.ById("designer-status"),
                    "Unsaved | preview current -", caseToken);
                RequireBytes(htmlPath, initialBytes, "Applying the first Inspector edit wrote the file before Save.");

                await SelectNodeAsync(window, "binary-check", caseToken);
                GubbTestElement checkedField = window.ById("designer-property-checked");
                GubbTestControlState binaryBefore = await checkedField.ReadStateAsync(caseToken);
                if (binaryBefore.Value is not { IsChecked: true, IsIndeterminate: false })
                    throw new InvalidDataException("The Inspector did not expose the checked binary CheckBox before editing it.");
                await checkedField.ClickAsync(caseToken);
                GubbTestControlState binaryEdited = await checkedField.ReadStateAsync(caseToken);
                if (binaryEdited.Value is not { IsChecked: false, IsIndeterminate: false })
                    throw new InvalidDataException("The Inspector did not retain the changed unchecked binary value.");
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await window.ById("designer-property-colour").ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                GubbTestElement applyContent = window.ById("designer-property-apply-content");
                await applyContent.ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Space, caseToken);
                savedHtml = await ReadSourceAsync(window, caseToken);
                RequireModelMarkup(savedHtml);
                await RequireStatusStartsWithAsync(window.ById("designer-status"),
                    "Unsaved | preview current -", caseToken);
                RequireBytes(htmlPath, initialBytes, "Applying the binary CheckBox edit wrote the file before Save.");
                await SelectNodeAsync(window, "mixed-switch", caseToken);
                await window.ById("designer-save").ClickAsync(caseToken);
                await RequireStatusStartsWithAsync(window.ById("designer-status"),
                    "Saved | preview current -", caseToken);
                savedHtml = await ReadSourceAsync(window, caseToken);
                RequireModelMarkup(savedHtml);
                savedBytes = new UTF8Encoding(false).GetBytes(savedHtml);
                RequireBytes(htmlPath, savedBytes, "Save did not write the exact edited HTML fragment bytes.");
            }, options, token);

            RequireOrdinaryClose(first, firstGeometry, "The Designer did not close normally after saving the model edit.");
            emitReceipt(first);
            byte[] expectedSavedBytes = savedBytes;
            string expectedSavedHtml = savedHtml ?? throw new InvalidDataException("The saved model source was not captured.");

            GubbTestWindowGeometry? reopenedGeometry = null;
            GubbTestReceipt reopened = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                reopenedGeometry = await window.ReadGeometryAsync(caseToken);
                await RequireSourceAsync(window, expectedSavedHtml, caseToken, "Reopen did not restore the exact saved source.");
                await RequireOpenedStatusAsync(window, htmlPath, caseToken);
                RequireModelMarkup(await ReadSourceAsync(window, caseToken));
                RequireBytes(htmlPath, expectedSavedBytes, "Reopening the saved form changed its bytes.");

                await SelectNodeAsync(window, "mixed-switch", caseToken);
                GubbTestElement mixedChecked = window.ById("designer-property-checked");
                await mixedChecked.ExpectStateAsync(new GubbTestControlStateExpectation(Present: true, Kind: "CheckBox"), caseToken);
                GubbTestControlState mixedInspector = await mixedChecked.ReadStateAsync(caseToken);
                if (mixedInspector.Value is not { IsChecked: true, IsIndeterminate: true })
                    throw new InvalidDataException("The reopened Inspector did not retain the mixed CheckBox state.");
                await RequireTextAsync(window.ById("designer-property-width"), "164px", caseToken,
                    "Reopening did not restore the first Inspector edit.");
                await SelectNodeAsync(window, "binary-check", caseToken);
                GubbTestElement binaryChecked = window.ById("designer-property-checked");
                await binaryChecked.ExpectStateAsync(new GubbTestControlStateExpectation(Present: true, Kind: "CheckBox"), caseToken);
                GubbTestControlState binaryInspector = await binaryChecked.ReadStateAsync(caseToken);
                if (binaryInspector.Value is not { IsChecked: false, IsIndeterminate: false })
                    throw new InvalidDataException("The reopened Inspector did not retain the edited unchecked binary CheckBox state.");
            }, options, token);

            RequireOrdinaryClose(reopened, reopenedGeometry, "The reopened Designer did not close normally.");
            RequireBytes(htmlPath, savedBytes, "The reopened Designer changed the saved fragment bytes.");
            return reopened;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    internal static Task<GubbTestReceipt> RunInvalidCheckboxAsync(string executable, CancellationToken token) =>
        RunInvalidSourceAsync(executable, token, InvalidCheckboxHtml, "checkbox", isCheckbox: true);

    internal static Task<GubbTestReceipt> RunInvalidComboBoxAsync(string executable, CancellationToken token) =>
        RunInvalidSourceAsync(executable, token, InvalidComboBoxHtml, "combobox", isCheckbox: false);

    private static async Task<GubbTestReceipt> RunInvalidSourceAsync(string executable,
        CancellationToken token, string initialHtml, string testName, bool isCheckbox)
    {
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
            throw new ArgumentException("The Designer invalid-source case requires Gubb.Designer executable.", nameof(executable));

        DirectoryInfo fixture = Directory.CreateTempSubdirectory("d-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "a.html");
        byte[] initialBytes = new UTF8Encoding(false).GetBytes(initialHtml);
        GubbTestWindowGeometry? geometry = null;
        var options = new GubbTestOptions
        {
            Arguments = [htmlPath, "--project-root", root],
            AllowInitialCaptionClick = true
        };

        try
        {
            await File.WriteAllBytesAsync(htmlPath, initialBytes, token);
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                geometry = await window.ReadGeometryAsync(caseToken);
                await RequireSourceAsync(window, initialHtml, caseToken, "Open did not retain the valid fragment.");
                await RequireOpenedStatusAsync(window, htmlPath, caseToken);
                RequireBytes(htmlPath, initialBytes, "Opening the valid fragment changed its saved bytes.");

                if (isCheckbox)
                {
                    await SelectNodeAsync(window, "box", caseToken);
                    await RequireLabelAsync(window.ById("designer-property-control-type"), "CheckBox", caseToken,
                        "The selected model was not a CheckBox.");
                    GubbTestElement checkedField = window.ById("designer-property-checked");
                    await checkedField.ExpectStateAsync(new GubbTestControlStateExpectation(Present: true, Kind: "CheckBox"), caseToken);
                    GubbTestControlState before = await checkedField.ReadStateAsync(caseToken);
                    if (before.Value is not { IsChecked: true, IsIndeterminate: true })
                        throw new InvalidDataException("The Inspector did not expose the valid mixed CheckBox before the conflicting edit.");
                }
                else
                {
                    GubbTestTreeViewLeafLocator locator = await window.ReadTreeViewLeafLocatorAsync("designer-document-tree",
                        ["<div>  #form", "<div>  #combo"], caseToken);
                    await window.ClickTreeViewLeafAsync("designer-document-tree", locator, caseToken);
                    await RequireTextAsync(window.ById("designer-property-id"), "combo", caseToken,
                        "The original ComboBox selection was not exposed in the Inspector.");
                    await RequireLabelAsync(window.ById("designer-property-control-type"), "ComboBox", caseToken,
                        "The selected model was not a ComboBox.");
                }

                GubbTestElement source = window.ById("designer-source");
                await source.ClickAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await window.PressAsync(GubbTestKey.Left, caseToken);
                if (isCheckbox)
                {
                    await window.PressAsync(GubbTestKey.Down, caseToken);
                    await window.PressAsync(GubbTestKey.End, caseToken);
                    await window.PressAsync(GubbTestKey.Left, caseToken);
                    await source.TypeTextAsync(" checked", caseToken);
                }
                else
                {
                    for (int i = 0; i < 2; i++) await window.PressAsync(GubbTestKey.Down, caseToken);
                    await window.PressAsync(GubbTestKey.Home, caseToken);
                    for (int i = 0; i < 7; i++) await window.PressAsync(GubbTestKey.Right, caseToken);
                    await source.TypeTextAsync(" selected", caseToken);
                }

                string invalidHtml = isCheckbox
                    ? initialHtml.Replace("data-gubb-indeterminate=\"true\" style=\"display:block\">", "data-gubb-indeterminate=\"true\" style=\"display:block\" checked>", StringComparison.Ordinal)
                    : initialHtml.Replace("<option>Alpha</option>", "<option selected>Alpha</option>", StringComparison.Ordinal);
                await RequireSourceAsync(window, invalidHtml, caseToken, "The ordinary keyboard edit did not produce the exact conflicting markup.");
                await window.ById("designer-apply").ClickAsync(caseToken);
                GubbTestElement statusElement = window.ById("designer-status");
                GubbTestElementObservation status = await statusElement.ObserveForCaseAsync(caseToken);
                string expectedPrefix = "Unsaved | unapplied | preview retained; refresh failed";
                if (status.Kind != "Label" || status.Text is not { } statusText ||
                    !statusText.StartsWith(expectedPrefix, StringComparison.Ordinal))
                    throw new InvalidDataException($"Applying conflicting markup did not retain the last good preview. Observed '{status.Text ?? "<unavailable>"}'.");

                await RequireSourceAsync(window, invalidHtml, caseToken, "Apply refusal discarded the invalid source draft.");
                RequireBytes(htmlPath, initialBytes, "Apply refusal changed the saved HTML bytes.");
                if (isCheckbox)
                {
                    GubbTestElement checkedField = window.ById("designer-property-checked");
                    await checkedField.ExpectStateAsync(new GubbTestControlStateExpectation(Present: true, Kind: "CheckBox"), caseToken);
                    GubbTestControlState retained = await checkedField.ReadStateAsync(caseToken);
                    if (retained.Value is not { IsChecked: true, IsIndeterminate: true })
                        throw new InvalidDataException("The rejected source changed the last good mixed CheckBox model.");
                }
                else
                {
                    await RequireTextAsync(window.ById("designer-property-id"), "combo", caseToken,
                        "The rejected source changed the last good ComboBox selection.");
                    await RequireLabelAsync(window.ById("designer-property-control-type"), "ComboBox", caseToken,
                        "The rejected source changed the last good ComboBox model.");
                }

                await source.ClickAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlZ, caseToken);
                await RequireSourceAsync(window, initialHtml, caseToken, "Undo did not restore the original valid source.");
                RequireBytes(htmlPath, initialBytes, "Undo changed the saved HTML bytes.");
            }, options, token);

            RequireOrdinaryClose(receipt, geometry,
                $"The Designer did not close normally after the {testName} invalid-source check.");
            return receipt;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task SelectNodeAsync(GubbTestWindow window, string id, CancellationToken token)
    {
        GubbTestTreeViewLeafLocator locator = await window.ReadTreeViewLeafLocatorAsync("designer-document-tree",
            ["<div>  #form", $"<input>  #{id}"], token);
        await window.ClickTreeViewLeafAsync("designer-document-tree", locator, token);
    }

    private static async Task<string> ReadSourceAsync(GubbTestWindow window, CancellationToken token)
    {
        GubbTestTextState state = await window.ById("designer-source").ReadTextStateAsync(token);
        if (state.Kind != "TextEditor" || state.Text is null)
            throw new InvalidDataException("The Designer source was not readable as a TextEditor.");
        return state.Text;
    }

    private static async Task RequireSourceAsync(GubbTestWindow window, string expected, CancellationToken token, string message)
    {
        string actual = await ReadSourceAsync(window, token);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
            throw new InvalidDataException(message);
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

    private static async Task RequireStatusStartsWithAsync(GubbTestElement element, string prefix, CancellationToken token)
    {
        GubbTestElementObservation observation = await element.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text is not { } text ||
            !text.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException($"Designer status did not start with '{prefix}'. Observed '{observation.Text ?? "<unavailable>"}'.");
    }

    private static async Task RequireOpenedStatusAsync(GubbTestWindow window, string htmlPath, CancellationToken token)
    {
        GubbTestElementObservation observation = await window.ById("designer-status").ObserveForCaseAsync(token);
        string expected = $"Saved | preview current - Opened {Path.GetFileName(htmlPath)}.";
        if (observation.Kind != "Label" || observation.Text != expected)
            throw new InvalidDataException($"Designer did not report the expected committed preview '{expected}'. Observed '{observation.Text ?? "<unavailable>"}'.");
    }

    private static void RequireModelMarkup(string source, bool binaryChecked = false)
    {
        RequireContains(source, "width: 164px", "first Inspector Width edit");
        string mixed = FindElement(source, "mixed-switch", ">");
        RequireContains(mixed, "data-gubb-appearance=\"switch\"", "switch appearance");
        RequireContains(mixed, "data-gubb-three-state=\"true\"", "three-state mode");
        RequireContains(mixed, "data-gubb-indeterminate=\"true\"", "mixed initial state");
        RequireContains(mixed, "tabindex=\"-1\"", "mixed switch tab marker");
        string binary = FindElement(source, "binary-check", ">");
        RequireContains(binary, "type=\"checkbox\"", "binary CheckBox mode");
        bool actualBinaryChecked = binary.Contains(" checked", StringComparison.Ordinal);
        if (actualBinaryChecked != binaryChecked ||
            binary.Contains("data-gubb-three-state", StringComparison.Ordinal) ||
            binary.Contains("data-gubb-indeterminate", StringComparison.Ordinal) ||
            binary.Contains("data-gubb-appearance", StringComparison.Ordinal))
            throw new InvalidDataException($"The binary CheckBox was not serialised in the expected {(binaryChecked ? "checked" : "unchecked")} binary mode.");
        RequireContains(binary, "tabindex=\"0\"", "binary CheckBox tab marker");
        string onElement = FindElement(source, "suggestions-on", "</div>");
        RequireContains(onElement, "data-gubb-suggestions=\"true\"", "enabled suggestions setting");
        RequireContains(onElement, "data-gubb-text=\"South &amp; Bay\"", "escaped initial ComboBox text");
        RequireContains(onElement, "data-gubb-on-value-changed=\"selection-changed\"", "selection handler");
        RequireInOrder(onElement, "<option>North &amp; West</option>", "<option> South &amp; West </option>", "enabled ComboBox option order");
        RequireInOrder(onElement, "<option> South &amp; West </option>", "<option>South &amp; Bay</option>", "enabled ComboBox option order");
        string offElement = FindElement(source, "suggestions-off", "</div>");
        RequireContains(offElement, "data-gubb-text=\"Plain\"", "default suggestions-off text");
        if (offElement.Contains("data-gubb-suggestions", StringComparison.Ordinal))
            throw new InvalidDataException("The suggestions-off ComboBox was serialised with suggestions enabled.");
        RequireInOrder(offElement, "<option>Plain</option>", "<option>Other</option>", "default suggestions-off option order");
    }

    private static string FindElement(string source, string id, string terminator)
    {
        int idIndex = source.IndexOf($"id=\"{id}\"", StringComparison.Ordinal);
        if (idIndex < 0) throw new InvalidDataException($"Designer source did not contain the expected '{id}' element.");
        int endIndex = source.IndexOf(terminator, idIndex, StringComparison.Ordinal);
        return idIndex >= 0 && endIndex > idIndex
            ? source[idIndex..endIndex]
            : throw new InvalidDataException($"Designer source did not contain the expected '{id}' element.");
    }

    private static void RequireContains(string source, string value, string description)
    {
        if (!source.Contains(value, StringComparison.Ordinal))
            throw new InvalidDataException($"Saved Designer source did not retain the {description}.");
    }

    private static void RequireInOrder(string source, string first, string second, string description)
    {
        int firstIndex = source.IndexOf(first, StringComparison.Ordinal);
        int secondIndex = source.IndexOf(second, StringComparison.Ordinal);
        if (firstIndex < 0 || secondIndex <= firstIndex)
            throw new InvalidDataException($"The {description} were not retained in their authored order.");
    }

    private static void RequireBytes(string path, byte[] expected, string message)
    {
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(expected)) throw new InvalidDataException(message);
    }

    private static void RequireOrdinaryClose(GubbTestReceipt receipt, GubbTestWindowGeometry? opened, string message)
    {
        if (receipt.Outcome != "passed" || opened is not { } geometry || !DesignerCaseSupport.IsExpectedHost(geometry.Host) || !DesignerCaseSupport.HasExpectedHandle(geometry) ||
            receipt.Window is not { } closedWindow || !DesignerCaseSupport.IsExpectedHost(closedWindow.Host) ||
            closedWindow.Id != geometry.Id || closedWindow.Handle != geometry.Handle ||
            receipt.ChildProcessId != geometry.ProcessId ||
            receipt.ChildExitCode != 0 || !receipt.CloseRequested ||
            receipt.UserCloseRequested || receipt.ForcedTermination || receipt.CleanupErrors.Count != 0)
        {
            var error = new InvalidDataException(message);
            error.Data["Gubb.UiPilot.Receipt"] = receipt;
            throw error;
        }
    }
}
