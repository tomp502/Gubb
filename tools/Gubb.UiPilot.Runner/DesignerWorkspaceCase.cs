using System.Text;
using System.Text.RegularExpressions;
using Gubb.UiPilot;

internal static class DesignerWorkspaceCase
{
    private const string InitialHtml = "<!doctype html><html><head><link rel=\"stylesheet\" href=\"workspace.css\"></head><body><div id=\"workspace-root\" style=\"width: 360px; height: 240px\"><button id=\"workspace-button\" class=\"workspace-button\" style=\"display: block; width: 120px; height: 32px; box-sizing: border-box\">Known button</button></div></body></html>";
    private const string InitialCss = ".workspace-button { min-height: 30px; }\n";

    internal static Task<GubbTestReceipt> RunAsync(string executable, CancellationToken token) =>
        RunCoreAsync(executable, controlsMode: false, token);

    internal static Task<GubbTestReceipt> RunControlsAsync(string executable, CancellationToken token) =>
        RunCoreAsync(executable, controlsMode: true, token);

    internal static async Task<GubbTestReceipt> RunToolboxEnterAsync(string executable, CancellationToken token)
    {
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
            throw new ArgumentException("The designer-workspace-toolbox-enter case requires Gubb.Designer.", nameof(executable));

        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-toolbox-enter-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "workspace.html");
        string cssPath = Path.Combine(root, "workspace.css");
        byte[] htmlBytes = Encoding.UTF8.GetBytes(InitialHtml);
        byte[] cssBytes = Encoding.UTF8.GetBytes(InitialCss + "button { display: block; }\n");

        try
        {
            await File.WriteAllBytesAsync(htmlPath, htmlBytes, token);
            await File.WriteAllBytesAsync(cssPath, cssBytes, token);
            GubbTestWindowGeometry? initialGeometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                GubbTestElement source = window.ById("designer-source");
                initialGeometry = await window.ReadGeometryAsync(caseToken);
                RequirePositiveGeometry(initialGeometry);
                await RequireTextAsync(source, InitialHtml, caseToken,
                    "Designer did not load the exact disposable Toolbox Enter workspace.");
                await window.ById("designer-status").ExpectTextAsync(
                    "Saved | preview current - Opened workspace.html.", caseToken);
                RequireBytes(htmlPath, htmlBytes, "Opening the Toolbox Enter workspace changed its HTML bytes.");
                RequireBytes(cssPath, cssBytes, "Opening the Toolbox Enter workspace changed its stylesheet bytes.");

                await window.ById("designer-toolbox-tab").ClickAsync(caseToken);
                GubbTestElement search = window.ById("designer-toolbox-search");
                await search.ClickAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await search.TypeTextAsync("button", caseToken);
                await RequireTextAsync(search, "button", caseToken,
                    "Toolbox search did not retain the Button filter before keyboard activation.");
                GubbTestTreeViewLeafLocator button = await window.ReadTreeViewLeafLocatorAsync(
                    "designer-toolbox-tree", ["Display", "Button"], caseToken);
                await window.ClickTreeViewLeafAsync("designer-toolbox-tree", button, caseToken);
                await RequireTextAsync(source, InitialHtml, caseToken,
                    "Toolbox selection changed the authored source before Enter.");
                await window.PressAsync(GubbTestKey.Enter, caseToken);

                GubbTestTextState afterAdd = await source.ReadTextStateAsync(caseToken);
                if (afterAdd.Kind != "TextEditor" || afterAdd.Text is not { } addedHtml || addedHtml == InitialHtml ||
                    CountTag(InitialHtml, "button") != 1 || CountTag(addedHtml, "button") != 2 ||
                    !addedHtml.Contains("id=\"workspace-button\"", StringComparison.Ordinal))
                    throw new InvalidDataException("Enter on the focused Toolbox Button leaf did not add exactly one Button while preserving the authored one.");
                string status = await ReadLabelAsync(window, "designer-status", caseToken);
                if (!status.StartsWith("Unsaved | preview current - Added button '", StringComparison.Ordinal) ||
                    !status.EndsWith("'.", StringComparison.Ordinal))
                    throw new InvalidDataException("The Designer status did not identify the Button added by Toolbox Enter.");
                RequireBytes(htmlPath, htmlBytes, "Toolbox Enter changed the HTML on disk before Save.");

                await RestoreOriginalSourceAsync(window, source, InitialHtml, caseToken);
                RequireBytes(htmlPath, htmlBytes, "Restoring the disposable source changed the HTML on disk.");
                RequireBytes(cssPath, cssBytes, "Toolbox Enter changed the stylesheet bytes.");
            }, new GubbTestOptions { Arguments = [htmlPath, "--project-root", root], AllowInitialCaptionClick = true }, token);

            if (receipt.Outcome != "passed" || receipt.Window is not { } closed || !DesignerCaseSupport.IsExpectedHost(closed.Host) ||
                initialGeometry is not { } opened || closed.Id != opened.Id || closed.Handle != opened.Handle ||
                receipt.ChildProcessId != opened.ProcessId || receipt.ChildExitCode != 0 || !receipt.CloseRequested ||
                receipt.UserCloseRequested || receipt.ForcedTermination || receipt.CleanupErrors.Count != 0)
                throw ReceiptFailure("The Toolbox Enter case did not finish with a normal close of its original window.", receipt);
            return receipt;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    internal static async Task<GubbTestReceipt> RunToolboxRatingAsync(string executable,
        Action<GubbTestReceipt> emitReceipt, CancellationToken token)
    {
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
            throw new ArgumentException("The designer-workspace-rating case requires Gubb.Designer.", nameof(executable));

        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-rating-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "workspace.html");
        string cssPath = Path.Combine(root, "workspace.css");
        byte[] htmlBytes = Encoding.UTF8.GetBytes(InitialHtml);
        byte[] cssBytes = Encoding.UTF8.GetBytes(InitialCss + "button { display: block; }\n");
        GubbTestOptions options = new()
        {
            Arguments = [htmlPath, "--project-root", root],
            AllowInitialCaptionClick = true
        };
        string? expectedHtml = null;
        string? ratingId = null;

        try
        {
            await File.WriteAllBytesAsync(htmlPath, htmlBytes, token);
            await File.WriteAllBytesAsync(cssPath, cssBytes, token);

            GubbTestWindowGeometry? firstGeometry = null;
            GubbTestReceipt first = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                GubbTestElement source = window.ById("designer-source");
                firstGeometry = await window.ReadGeometryAsync(caseToken);
                RequirePositiveGeometry(firstGeometry);
                await RequireTextAsync(source, InitialHtml, caseToken,
                    "Designer did not load the exact disposable Rating workspace.");
                await window.ById("designer-status").ExpectTextAsync(
                    "Saved | preview current - Opened workspace.html.", caseToken);
                RequireBytes(htmlPath, htmlBytes, "Opening the Rating workspace changed its HTML bytes.");
                RequireBytes(cssPath, cssBytes, "Opening the Rating workspace changed its stylesheet bytes.");

                await window.ById("designer-toolbox-tab").ClickAsync(caseToken);
                GubbTestElement search = window.ById("designer-toolbox-search");
                await search.ClickAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await search.TypeTextAsync("rating", caseToken);
                await RequireTextAsync(search, "rating", caseToken,
                    "Toolbox search did not retain the Rating filter before keyboard activation.");
                GubbTestTreeViewLeafLocator ratingLeaf = await window.ReadTreeViewLeafLocatorAsync(
                    "designer-toolbox-tree", ["Inputs", "Rating"], caseToken);
                await window.ClickTreeViewLeafAsync("designer-toolbox-tree", ratingLeaf, caseToken);
                await RequireTextAsync(source, InitialHtml, caseToken,
                    "Selecting Rating changed the authored source before Enter.");
                await window.PressAsync(GubbTestKey.Enter, caseToken);

                GubbTestTextState afterAdd = await source.ReadTextStateAsync(caseToken);
                if (afterAdd.Kind != "TextEditor" || afterAdd.Text is not { } addedHtml || addedHtml == InitialHtml ||
                    CountTag(InitialHtml, "button") != CountTag(addedHtml, "button") ||
                    CountTag(addedHtml, "div") <= CountTag(InitialHtml, "div"))
                    throw new InvalidDataException("Enter on the focused Toolbox Rating did not add one unique Rating with its default 0 of 5 values.");

                var initialMarkup = ReadRatingMarkup(addedHtml);
                ratingId = initialMarkup.Id;
                if (ratingId is null || ratingId is "workspace-root" or "workspace-button" ||
                    CountOccurrences(addedHtml, $"id=\"{ratingId}\"") != 1 ||
                    CountOccurrences(addedHtml, "id=\"workspace-button\"") != 1 ||
                    addedHtml.IndexOf("id=\"workspace-button\"", StringComparison.Ordinal) >=
                        addedHtml.IndexOf("data-gubb-rating=\"true\"", StringComparison.Ordinal) ||
                    initialMarkup.Value != "0" || initialMarkup.Maximum != "5")
                    throw new InvalidDataException("Enter on the focused Toolbox Rating did not add one uniquely identified Rating with its default 0 of 5 values.");

                await RequireTextAsync(window.ById("designer-property-id"), ratingId, caseToken,
                    "The added Rating did not retain its generated unique ID.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), "Rating",
                    "newly added Rating control type", caseToken);
                GubbTestNumericUpDownState initialScore = await window.ById("designer-property-number")
                    .ReadNumericUpDownStateAsync(caseToken);
                if (initialScore.Value != 0)
                    throw new InvalidDataException($"The Rating value field did not start at zero; observed {initialScore.Value}.");
                string status = await ReadLabelAsync(window, "designer-status", caseToken);
                if (status != $"Unsaved | preview current - Added rating '{ratingId}'.")
                    throw new InvalidDataException($"The Designer status did not identify the inserted Rating: '{status}'.");
                RequireBytes(htmlPath, htmlBytes, "Toolbox Enter changed the Rating workspace on disk before Save.");

                string editedHtml = addedHtml
                    .Replace("data-gubb-value=\"0\"", "data-gubb-value=\"4\"", StringComparison.Ordinal)
                    .Replace("data-gubb-maximum=\"5\"", "data-gubb-maximum=\"7\"", StringComparison.Ordinal);
                if (editedHtml == addedHtml)
                    throw new InvalidDataException("The inserted Rating source did not expose its score and maximum for an ordinary source edit.");
                await ReplaceSourceTextAsync(window, source, editedHtml, caseToken);
                await window.ById("designer-apply").ClickAsync(caseToken);
                await RequireTextAsync(source, editedHtml, caseToken,
                    "Applying the Rating score and maximum edit changed the authored source.");
                await SelectRatingInDocumentTreeAsync(window, ratingId, caseToken);
                var maximumMarkup = ReadRatingMarkup(editedHtml);
                if (maximumMarkup.Id != ratingId || maximumMarkup.Value != "4" || maximumMarkup.Maximum != "7")
                    throw new InvalidDataException("The applied Rating source did not retain the edited score and maximum.");
                GubbTestNumericUpDownState retainedScore = await window.ById("designer-property-number")
                    .ReadNumericUpDownStateAsync(caseToken);
                if (retainedScore.Value != 4)
                    throw new InvalidDataException($"Changing the Rating maximum discarded its score; observed {retainedScore.Value}.");
                await RequireTextAsync(window.ById("designer-property-id"), ratingId, caseToken,
                    "Changing the Rating maximum changed its ID.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), "Rating",
                    "Rating after maximum edit", caseToken);
                RequireBytes(htmlPath, htmlBytes, "Editing the Rating score or maximum changed the file before Save.");

                await window.ById("designer-save").ClickAsync(caseToken);
                status = await ReadLabelAsync(window, "designer-status", caseToken);
                if (!status.StartsWith("Saved | preview current - Saved source to", StringComparison.Ordinal))
                    throw new InvalidDataException($"Saving the Rating source did not report the normal saved-source status: '{status}'.");
                await RequireTextAsync(source, editedHtml, caseToken,
                    "Saving the Rating edit changed the exact authored source.");
                expectedHtml = editedHtml;
            }, options, token);

            string savedHtml;
            string savedRatingId;
            byte[] expectedBytes;
            try
            {
                RequireNormalClose(first, firstGeometry, "The saved Rating workspace did not end with an ordinary close.");
                if (expectedHtml is null)
                    throw new InvalidDataException("The Rating source was not captured before Save.");
                savedHtml = expectedHtml;
                savedRatingId = ratingId ?? throw new InvalidDataException("The inserted Rating ID was not retained through Save.");
                expectedBytes = Encoding.UTF8.GetBytes(savedHtml);
                RequireBytes(htmlPath, expectedBytes, "Saved HTML bytes did not match the exact edited Rating source.");
                var savedMarkup = ReadRatingMarkup(savedHtml);
                if (savedMarkup.Id != savedRatingId || savedMarkup.Value != "4" || savedMarkup.Maximum != "7")
                    throw new InvalidDataException("The saved Rating bytes did not contain its edited kind, ID, score and maximum.");
            }
            catch (Exception error)
            {
                GubbTest.AttachReceipt(error, first);
                throw;
            }
            emitReceipt(first);

            GubbTestWindowGeometry? reopenedGeometry = null;
            GubbTestReceipt reopened = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                reopenedGeometry = await window.ReadGeometryAsync(caseToken);
                RequirePositiveGeometry(reopenedGeometry);
                await RequireTextAsync(window.ById("designer-source"), savedHtml, caseToken,
                    "Reopening Designer did not load the saved Rating source.");
                await window.ById("designer-status").ExpectTextAsync(
                    "Saved | preview current - Opened workspace.html.", caseToken);
                await SelectRatingInDocumentTreeAsync(window, savedRatingId, caseToken);
                await RequireTextAsync(window.ById("designer-property-id"), savedRatingId, caseToken,
                    "Reopening Designer did not select the saved Rating.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), "Rating",
                    "reopened Rating control type", caseToken);
                GubbTestNumericUpDownState reopenedScore = await window.ById("designer-property-number")
                    .ReadNumericUpDownStateAsync(caseToken);
                if (reopenedScore.Value != 4)
                    throw new InvalidDataException($"Reopening Designer did not restore the saved Rating score; observed {reopenedScore.Value}.");
                RequireBytes(htmlPath, expectedBytes, "Reopening Designer changed the saved Rating bytes.");
            }, options, token);

            try
            {
                RequireNormalClose(reopened, reopenedGeometry, "The reopened Rating workspace did not end with an ordinary close.");
                RequireBytes(htmlPath, expectedBytes, "The reopened Designer changed the saved Rating bytes.");
            }
            catch (Exception error)
            {
                GubbTest.AttachReceipt(error, reopened);
                throw;
            }
            return reopened;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    internal static async Task<GubbTestReceipt> RunIdRenameAsync(string executable, CancellationToken token)
    {
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
            throw new ArgumentException("The designer-id-rename case requires Gubb.Designer.", nameof(executable));

        string initialHtml = InitialHtml.Replace("class=\"workspace-button\" style=\"",
            "class=\"workspace-button\" style=\"color: #123456 !important; ", StringComparison.Ordinal);
        string initialCss = InitialCss + "#workspace-button { min-width: 110px; }\n";
        string renamedHtml = initialHtml.Replace("id=\"workspace-button\"", "id=\"renamed-button\"", StringComparison.Ordinal);
        if (renamedHtml == initialHtml || !initialCss.Contains("#workspace-button", StringComparison.Ordinal))
            throw new InvalidOperationException("The ID-rename fixture did not contain its expected inline ID and linked CSS selector.");

        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-id-rename-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "workspace.html");
        string cssPath = Path.Combine(root, "workspace.css");
        byte[] originalHtmlBytes = Encoding.UTF8.GetBytes(initialHtml);
        byte[] originalCssBytes = Encoding.UTF8.GetBytes(initialCss);

        try
        {
            await File.WriteAllBytesAsync(htmlPath, originalHtmlBytes, token);
            await File.WriteAllBytesAsync(cssPath, originalCssBytes, token);

            GubbTestWindowGeometry? initialGeometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                GubbTestElement source = window.ById("designer-source");
                initialGeometry = await window.ReadGeometryAsync(caseToken);
                RequirePositiveGeometry(initialGeometry);
                await RequireTextAsync(source, initialHtml, caseToken,
                    "Designer did not load the exact disposable ID-rename HTML.");
                await window.ById("designer-status").ExpectTextAsync(
                    "Saved | preview current - Opened workspace.html.", caseToken);
                await RequireTextAsync(window.ById("designer-property-id"), "workspace-button", caseToken,
                    "The initial selected authored button was not workspace-button.");
                await RequireTextAsync(window.ById("designer-property-classes"), "workspace-button", caseToken,
                    "The selected button did not retain its authored class before the ID edit.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), "Button",
                    "selected workspace control type", caseToken);
                await RequireTextAsync(window.ById("designer-property-text"), "Known button", caseToken,
                    "The selected button did not retain its authored text before the ID edit.");
                await RequireTextAsync(window.ById("designer-property-width"), "120px", caseToken,
                    "The selected button did not show its authored width before the ID edit.");
                await RequireTextAsync(window.ById("designer-property-height"), "32px", caseToken,
                    "The selected button did not show its authored height before the ID edit.");
                RequireBytes(htmlPath, originalHtmlBytes, "Opening the disposable HTML changed its file bytes.");
                RequireBytes(cssPath, originalCssBytes, "Opening the linked stylesheet changed its file bytes.");

                GubbTestElement id = window.ById("designer-property-id");
                await id.ClickAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await id.TypeTextAsync("renamed-button", caseToken);
                await RequireTextAsync(id, "renamed-button", caseToken,
                    "The ID editor did not retain the requested ordinary field edit.");
                await RequireTextAsync(window.ById("designer-property-classes"), "workspace-button", caseToken,
                    "Editing the ID also changed the authored class field.");
                await RequireTextAsync(window.ById("designer-property-text"), "Known button", caseToken,
                    "Editing the ID also changed the authored text field.");
                await RequireTextAsync(window.ById("designer-property-width"), "120px", caseToken,
                    "Editing the ID also changed the authored width field.");
                await RequireTextAsync(window.ById("designer-property-height"), "32px", caseToken,
                    "Editing the ID also changed the authored height field.");

                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await window.ById("designer-property-classes").ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await window.ById("designer-property-width").ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await window.ById("designer-property-height").ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await window.ById("designer-property-apply-fields").ExpectFocusedAsync(caseToken);
                await window.ById("designer-property-apply-fields").ClickAsync(caseToken);
                string status = await ReadLabelAsync(window, "designer-status", caseToken);
                const string warningPrefix = "Saved | preview current - Changing an existing ID affects only this";
                if (status != warningPrefix && !status.StartsWith(warningPrefix + " ", StringComparison.Ordinal))
                    throw new InvalidDataException($"The first Apply did not show the ID-change warning prefix: '{status}'.");
                await RequireTextAsync(source, initialHtml, caseToken,
                    "The first Apply changed source before the ID-change confirmation.");
                await RequireTextAsync(id, "renamed-button", caseToken,
                    "The first Apply discarded the pending ID draft.");
                await RequireTextAsync(window.ById("designer-property-classes"), "workspace-button", caseToken,
                    "The first Apply changed the authored class field.");
                await RequireTextAsync(window.ById("designer-property-text"), "Known button", caseToken,
                    "The first Apply changed the authored text field.");
                await RequireTextAsync(window.ById("designer-property-width"), "120px", caseToken,
                    "The first Apply changed the authored width field.");
                await RequireTextAsync(window.ById("designer-property-height"), "32px", caseToken,
                    "The first Apply changed the authored height field.");
                RequireBytes(htmlPath, originalHtmlBytes, "The first Apply changed the original HTML bytes on disk.");
                RequireBytes(cssPath, originalCssBytes, "The first Apply changed the linked CSS bytes on disk.");

                await window.ById("designer-property-apply-fields").ClickAsync(caseToken);
                await RequireTextAsync(source, renamedHtml, caseToken,
                    "The confirmed ID edit changed source beyond the one authored ID attribute.");
                await RequireTextAsync(id, "renamed-button", caseToken,
                    "The selected button did not retain its newly applied ID.");
                await RequireTextAsync(window.ById("designer-property-classes"), "workspace-button", caseToken,
                    "The selected button did not retain its authored class after the ID edit.");
                await RequireLabelContentAsync(window.ById("designer-property-control-type"), "Button",
                    "renamed workspace control type", caseToken);
                await RequireTextAsync(window.ById("designer-property-text"), "Known button", caseToken,
                    "The selected button text changed during the ID edit.");
                await RequireTextAsync(window.ById("designer-property-width"), "120px", caseToken,
                    "The selected button width changed during the ID edit.");
                await RequireTextAsync(window.ById("designer-property-height"), "32px", caseToken,
                    "The selected button height changed during the ID edit.");
                RequireBytes(htmlPath, originalHtmlBytes, "Applying the confirmed ID edit changed the original HTML bytes before Save.");
                RequireBytes(cssPath, originalCssBytes, "Applying the confirmed ID edit changed the linked CSS bytes before Save.");

                await window.ById("designer-save").ClickAsync(caseToken);
                status = await ReadLabelAsync(window, "designer-status", caseToken);
                const string savedStatusPrefix = "Saved | preview current - Saved source to";
                if (status != savedStatusPrefix && !status.StartsWith(savedStatusPrefix + " ", StringComparison.Ordinal))
                    throw new InvalidDataException($"Saving the renamed workspace did not report the normal saved-source status: '{status}'.");
                await RequireTextAsync(source, renamedHtml, caseToken,
                    "Saving the ID edit changed the exact authored source.");
            }, new GubbTestOptions { Arguments = [htmlPath, "--project-root", root], AllowInitialCaptionClick = true }, token);

            if (receipt.Outcome != "passed" || receipt.Window is not { } closed || !DesignerCaseSupport.IsExpectedHost(closed.Host) ||
                initialGeometry is not { } opened || closed.Id != opened.Id || closed.Handle != opened.Handle ||
                receipt.ChildProcessId != opened.ProcessId || receipt.ChildExitCode != 0 ||
                !receipt.CloseRequested || receipt.UserCloseRequested || receipt.ForcedTermination || receipt.CleanupErrors.Count != 0)
                throw ReceiptFailure("The Designer ID-rename case did not finish with a normal close of the original window.", receipt);

            RequireBytes(htmlPath, Encoding.UTF8.GetBytes(renamedHtml),
                "The saved HTML bytes did not match the exact confirmed ID-only edit.");
            RequireBytes(cssPath, originalCssBytes,
                "Saving the ID edit changed the linked CSS bytes or its external ID selector.");
            return receipt;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<GubbTestReceipt> RunCoreAsync(string executable, bool controlsMode, CancellationToken token)
    {
        if (!DesignerCaseSupport.IsDesignerExecutable(executable))
            throw new ArgumentException("The designer-workspace case requires Gubb.Designer.", nameof(executable));

        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-workspace-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "workspace.html");
        string cssPath = Path.Combine(root, "workspace.css");
        byte[] htmlBytes = Encoding.UTF8.GetBytes(InitialHtml);
        byte[] cssBytes = Encoding.UTF8.GetBytes(InitialCss + "button { display: block; }\n");
        string expectedFinalSource = InitialHtml;
        byte[] expectedFinalHtmlBytes = htmlBytes;

        try
        {
            await File.WriteAllBytesAsync(htmlPath, htmlBytes, token);
            await File.WriteAllBytesAsync(cssPath, cssBytes, token);

            GubbTestWindowGeometry? initialGeometry = null;
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                GubbTestElement source = window.ById("designer-source");
                initialGeometry = await window.ReadGeometryAsync(caseToken);
                RequirePositiveGeometry(initialGeometry);
                await RequireTextAsync(source, InitialHtml, caseToken, "Designer did not load the exact disposable workspace HTML.");
                await window.ById("designer-status").ExpectTextAsync(
                    "Saved | preview current - Opened workspace.html.", caseToken);
                await RequireTextAsync(window.ById("designer-property-id"), "workspace-button", caseToken,
                    "The initial selected authored button was not workspace-button.");
                RequireBytes(htmlPath, htmlBytes, "Opening the disposable HTML changed its file bytes.");
                RequireBytes(cssPath, cssBytes, "Opening the linked stylesheet changed its file bytes.");

                await RequirePanelAsync(window, "designer-tools-panel", visible: true, "normal Toolbox panel", caseToken);
                await RequirePanelAsync(window, "designer-document-panel", visible: true, "normal document panel", caseToken);
                await RequirePanelAsync(window, "designer-properties-panel", visible: true, "normal Properties panel", caseToken);

                GubbTestWindowGeometry compact = await window.ResizeRightEdgeAsync(900, caseToken);
                if (compact.ContentWidth >= 1000)
                    throw new InvalidDataException($"The compact workspace resize remained above the 1000-pixel compact-column threshold ({compact.ContentWidth:0.##}).");
                await RequirePanelAsync(window, "designer-tools-panel", visible: true, "compact Toolbox tab", caseToken);
                await RequirePanelAsync(window, "designer-document-panel", visible: false, "unselected compact document panel", caseToken);
                await RequirePanelAsync(window, "designer-properties-panel", visible: false, "unselected compact Properties panel", caseToken);

                await window.ById("designer-document-tab").ClickAsync(caseToken);
                await RequirePanelAsync(window, "designer-tools-panel", visible: false, "unselected compact Toolbox panel", caseToken);
                await RequirePanelAsync(window, "designer-document-panel", visible: true, "selected compact document panel", caseToken);
                await window.ById("designer-properties-tab").ClickAsync(caseToken);
                await RequirePanelAsync(window, "designer-document-panel", visible: false, "unselected compact document panel", caseToken);
                await RequirePanelAsync(window, "designer-properties-panel", visible: true, "selected compact Properties panel", caseToken);

                if (!controlsMode)
                {
                    await source.ClickAsync(caseToken);
                    await window.PressAsync(GubbTestKey.Home, caseToken);
                    GubbTestTextState sourceAtHome = await source.ReadTextStateAsync(caseToken);
                    if (sourceAtHome.Text != InitialHtml || sourceAtHome.CaretIndex != 0 || sourceAtHome.SelectionLength != 0)
                        throw new InvalidDataException("Home did not place the caret at the start of the one-line HTML source without selecting text.");
                    await source.TypeTextAsync(" ", caseToken);
                    string draftHtml = " " + InitialHtml;
                    await RequireUnappliedDraftAsync(window, source, draftHtml, caseToken,
                        "Typing one character did not create the expected unapplied HTML draft.");

                    GubbTestWindowGeometry resized = await window.ResizeRightEdgeAsync(880, caseToken);
                    if (resized.ContentWidth >= compact.ContentWidth)
                        throw new InvalidDataException("The second compact resize did not change the published content width.");
                    await window.ById("designer-document-tab").ClickAsync(caseToken);
                    await window.ById("designer-toolbox-tab").ClickAsync(caseToken);
                    await RequireUnappliedDraftAsync(window, source, draftHtml, caseToken,
                        "Resizing and switching compact panels changed the unapplied HTML draft.");
                    await RestoreOriginalSourceAsync(window, source, InitialHtml, caseToken);
                    await window.ById("designer-properties-tab").ClickAsync(caseToken);
                }
                GubbTestElement widthLabel = window.ById("designer-property-width-label");
                GubbTestElement heightLabel = window.ById("designer-property-height-label");
                GubbTestElement width = window.ById("designer-property-width");
                GubbTestElement height = window.ById("designer-property-height");
                string measured = await ReadLabelAsync(window, "designer-property-measured-size", caseToken);
                if (!measured.StartsWith("Measured preview size:", StringComparison.Ordinal) ||
                    measured.Contains("unavailable", StringComparison.OrdinalIgnoreCase) ||
                    !measured.Contains("×", StringComparison.Ordinal) || !measured.EndsWith(" px", StringComparison.Ordinal))
                    throw new InvalidDataException($"Properties did not distinguish authored dimensions from a committed measured preview size: '{measured}'.");

                GubbTestElement id = window.ById("designer-property-id");
                GubbTestElement classes = window.ById("designer-property-classes");
                await id.ClickAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await classes.ExpectFocusedAsync(caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await width.ExpectFocusedAsync(caseToken);
                await RequireLabelAsync(widthLabel, "Inline width", "persistent Width label", caseToken);
                await RequireTextAsync(width, "120px", caseToken, "Properties did not show the authored inline width.");
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                string editedWidth = controlsMode ? "164px" : "140px";
                await width.TypeTextAsync(editedWidth, caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await height.ExpectFocusedAsync(caseToken);
                await RequireLabelAsync(heightLabel, "Inline height", "persistent Height label", caseToken);
                await RequireTextAsync(height, "32px", caseToken, "Properties did not show the authored inline height.");
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await height.TypeTextAsync(" ", caseToken);
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                GubbTestElement applyFields = window.ById("designer-property-apply-fields");
                await applyFields.ExpectFocusedAsync(caseToken);
                await applyFields.ClickAsync(caseToken);
                await RequireLabelContentAsync(heightLabel, "Inline height", "persistent Height label after applying fields", caseToken);
                await RequireLabelContentAsync(widthLabel, "Inline width", "persistent Width label after applying fields", caseToken);
                GubbTestTextState editedSource = await source.ReadTextStateAsync(caseToken);
                if (editedSource.Text is not { } textWithDimensions ||
                    !textWithDimensions.Contains($"width: {editedWidth}", StringComparison.Ordinal) ||
                    textWithDimensions.Contains("height: 32px", StringComparison.Ordinal))
                    throw new InvalidDataException("Applying dimensions did not write the new width and remove the authored height declaration.");

                await window.ById("designer-toolbox-tab").ClickAsync(caseToken);
                GubbTestElement search = window.ById("designer-toolbox-search");
                await search.ClickAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await search.TypeTextAsync("button", caseToken);
                await RequireTextAsync(search, "button", caseToken, "Toolbox search did not retain its filtered draft.");
                await window.ById("designer-document-tab").ClickAsync(caseToken);
                await window.ById("designer-toolbox-tab").ClickAsync(caseToken);
                await RequireTextAsync(search, "button", caseToken, "Returning to Toolbox discarded the search draft.");

                GubbTestTreeViewLeafLocator button = await window.ReadTreeViewLeafLocatorAsync(
                    "designer-toolbox-tree", ["Display", "Button"], caseToken);
                await window.ClickTreeViewLeafAsync("designer-toolbox-tree", button, caseToken);
                string beforeAdd = (await source.ReadTextStateAsync(caseToken)).Text ??
                    throw new InvalidDataException("The workspace source text was unavailable before Toolbox Add.");
                await window.ById("designer-toolbox-add").ClickAsync(caseToken);
                GubbTestTextState afterAdd = await source.ReadTextStateAsync(caseToken);
                if (afterAdd.Kind != "TextEditor" || afterAdd.Text is not { } addedHtml || addedHtml == beforeAdd ||
                    CountTag(beforeAdd, "button") != 1 || CountTag(addedHtml, "button") != 2 ||
                    !addedHtml.Contains("id=\"workspace-button\"", StringComparison.Ordinal))
                    throw new InvalidDataException("Adding the selected Toolbox Button did not add exactly one button while preserving the known authored button.");
                string status = await ReadLabelAsync(window, "designer-status", caseToken);
                if (!status.StartsWith("Unsaved | preview current - Added button '", StringComparison.Ordinal) || !status.EndsWith("'.", StringComparison.Ordinal))
                    throw new InvalidDataException("The Designer status did not identify the completed Button Add action.");

                await window.ById("designer-toolbox-search").ClickAsync(caseToken);
                await window.PressChordAsync(GubbTestChord.ControlA, caseToken);
                await window.ById("designer-toolbox-search").TypeTextAsync(" ", caseToken);
                GubbTestTextState clearedSearch = await search.ReadTextStateAsync(caseToken);
                if (clearedSearch.Text != " ")
                    throw new InvalidDataException("The Toolbox search did not retain the whitespace used to exercise its blank-query clear branch.");
                await search.ExpectFocusedAsync(caseToken);
                GubbTestControlState addWithButtonSelection = await window.ById("designer-toolbox-add").ReadStateAsync(caseToken);
                if (addWithButtonSelection is not { Status: GubbTestControlStateStatus.Present, Enabled: true })
                    throw new InvalidDataException("The retained Button selection did not leave the Toolbox Add action present and enabled.");
                await window.PressAsync(GubbTestKey.Tab, caseToken);
                await window.PressAsync(GubbTestKey.Home, caseToken);
                GubbTestControlState addWithCategorySelection = await window.ById("designer-toolbox-add").ReadStateAsync(caseToken);
                if (addWithCategorySelection is not { Status: GubbTestControlStateStatus.Present, Enabled: false })
                    throw new InvalidDataException("The Inputs category selection unexpectedly left the Toolbox Add action enabled.");
                await window.PressAsync(GubbTestKey.Right, caseToken);
                GubbTestControlState addWithTextBoxSelection = await window.ById("designer-toolbox-add").ReadStateAsync(caseToken);
                if (addWithTextBoxSelection is not { Status: GubbTestControlStateStatus.Present, Enabled: true })
                    throw new InvalidDataException("Selecting the first Inputs child did not enable the Toolbox Add action.");
                _ = await window.ReadTreeViewLeafLocatorAsync("designer-toolbox-tree", ["Inputs", "TextBox"], caseToken);

                if (controlsMode)
                {
                    await RequireTextAsync(source, addedHtml, caseToken,
                        "Clearing the Toolbox search changed the exact added source draft.");
                    RequireBytes(htmlPath, htmlBytes, "Editing before Save changed the original HTML bytes on disk.");
                    RequireBytes(cssPath, cssBytes, "Editing before Save changed the original CSS bytes on disk.");
                    await window.ById("designer-save").ClickAsync(caseToken);
                    status = await ReadLabelAsync(window, "designer-status", caseToken);
                    const string savedStatusPrefix = "Saved | preview current - Saved source to";
                    if (status != savedStatusPrefix && !status.StartsWith(savedStatusPrefix + " ", StringComparison.Ordinal))
                        throw new InvalidDataException($"Saving the edited workspace did not report the normal saved-source status: '{status}'.");
                    await RequireTextAsync(source, addedHtml, caseToken,
                        "Saving the workspace changed the exact added source text.");
                    expectedFinalSource = addedHtml;
                    expectedFinalHtmlBytes = Encoding.UTF8.GetBytes(addedHtml);
                }
                else
                {
                    await RestoreOriginalSourceAsync(window, source, InitialHtml, caseToken);
                }

                GubbTestTextState sourceBeforeWideRestore = await source.ReadTextStateAsync(caseToken);
                if (sourceBeforeWideRestore.Kind != "TextEditor" || sourceBeforeWideRestore.Text != expectedFinalSource)
                    throw new InvalidDataException("The expected workspace source was not present before returning the window to its captured width.");
                if (initialGeometry is not { } openedGeometry)
                    throw new InvalidDataException("The Designer did not retain the captured initial geometry for resize restoration.");
                GubbTestWindowGeometry restored = await window.ResizeRightEdgeAsync(openedGeometry.ContentWidth, caseToken);
                if (restored.Handle != openedGeometry.Handle || restored.Id != openedGeometry.Id ||
                    restored.ContentHeight != openedGeometry.ContentHeight || restored.PixelHeight != openedGeometry.PixelHeight ||
                    Math.Abs(restored.ContentWidth - openedGeometry.ContentWidth) > 1d / openedGeometry.Scale)
                    throw new InvalidDataException("Returning the Designer to its captured width changed window identity, height or source width.");
                await RequireTextAsync(source, sourceBeforeWideRestore.Text, caseToken,
                    "Returning the Designer to its captured width changed the current source text.");
                await RequirePanelAsync(window, "designer-tools-panel", visible: true, "restored Toolbox panel", caseToken);
                await RequirePanelAsync(window, "designer-document-panel", visible: true, "restored document panel", caseToken);
                await RequirePanelAsync(window, "designer-properties-panel", visible: true, "restored Properties panel", caseToken);
            }, new GubbTestOptions { Arguments = [htmlPath, "--project-root", root], AllowInitialCaptionClick = true }, token);

            if (receipt.Outcome != "passed" || receipt.Window is not { } closed || !DesignerCaseSupport.IsExpectedHost(closed.Host) ||
                initialGeometry is not { } opened || closed.Id != opened.Id || closed.Handle != opened.Handle ||
                receipt.ChildProcessId != opened.ProcessId || receipt.ChildExitCode != 0 ||
                !receipt.CloseRequested || receipt.UserCloseRequested || receipt.ForcedTermination || receipt.CleanupErrors.Count != 0)
                throw ReceiptFailure("The Designer workspace case did not finish with a normal close of the original window.", receipt);

            RequireBytes(htmlPath, expectedFinalHtmlBytes, "The workspace journey did not leave the expected HTML bytes on disk.");
            RequireBytes(cssPath, cssBytes, "The workspace journey changed the linked CSS bytes on disk.");
            return receipt;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task RestoreOriginalSourceAsync(GubbTestWindow window, GubbTestElement source, string original,
        CancellationToken token)
    {
        GubbTestTextState current = await source.ReadTextStateAsync(token);
        if (current.Kind != "TextEditor" || current.Text is null)
            throw new InvalidDataException("Could not read Designer source while restoring the disposable fixture.");
        if (current.Text == original) return;
        await source.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);
        const int chunkLength = 64;
        for (int offset = 0; offset < original.Length; offset += chunkLength)
        {
            int length = Math.Min(chunkLength, original.Length - offset);
            await source.TypeTextAsync(original.Substring(offset, length), token);
            await RequireTextAsync(source, original[..(offset + length)], token,
                $"The restored Designer source did not retain the section through character {offset + length}.");
        }
        await window.ById("designer-apply").ClickAsync(token);
        await RequireTextAsync(source, original, token, "The disposable source fixture could not be restored through the normal editor and Apply action.");
        string status = await ReadLabelAsync(window, "designer-status", token);
        if (!status.StartsWith("Saved |", StringComparison.Ordinal))
            throw new InvalidDataException($"Restoring the original source did not return the Designer to a saved state: '{status}'.");
    }

    private static async Task ReplaceSourceTextAsync(GubbTestWindow window, GubbTestElement source,
        string replacement, CancellationToken token)
    {
        await source.ClickAsync(token);
        await window.PressChordAsync(GubbTestChord.ControlA, token);

        const int chunkLength = 64;
        for (int offset = 0; offset < replacement.Length; offset += chunkLength)
        {
            int length = Math.Min(chunkLength, replacement.Length - offset);
            await source.TypeTextAsync(replacement.Substring(offset, length), token);
        }

        await RequireTextAsync(source, replacement, token,
            "The Designer source editor did not retain the Rating maximum edit.");
    }

    private static async Task SelectRatingInDocumentTreeAsync(GubbTestWindow window, string id,
        CancellationToken token)
    {
        GubbTestTreeViewLeafLocator rating = await window.ReadTreeViewLeafLocatorAsync(
            "designer-document-tree", ["<div>  #workspace-root", $"<div>  #{id}"], token);
        await window.ClickTreeViewLeafAsync("designer-document-tree", rating, token);
    }

    private static void RequireNormalClose(GubbTestReceipt receipt, GubbTestWindowGeometry? opened, string message)
    {
        if (receipt.Outcome != "passed" || opened is not { } initial ||
            receipt.Window is not { } closed || !DesignerCaseSupport.IsExpectedHost(closed.Host) ||
            closed.Id != initial.Id || closed.Handle != initial.Handle || receipt.ChildProcessId != initial.ProcessId ||
            receipt.ChildExitCode != 0 || !receipt.CloseRequested || receipt.UserCloseRequested ||
            receipt.ForcedTermination || receipt.CleanupErrors.Count != 0)
        {
            throw ReceiptFailure(message, receipt);
        }
    }

    private static async Task RequireUnappliedDraftAsync(GubbTestWindow window, GubbTestElement source,
        string expected, CancellationToken token, string message)
    {
        await RequireTextAsync(source, expected, token, message);
        string status = await ReadLabelAsync(window, "designer-status", token);
        if (!status.StartsWith("Unsaved | unapplied", StringComparison.Ordinal))
            throw new InvalidDataException($"{message} The Designer status was '{status}'.");
    }

    private static async Task RequirePanelAsync(GubbTestWindow window, string id, bool visible, string description, CancellationToken token)
    {
        GubbTestControlState state = await window.ById(id).ReadStateAsync(token);
        if (state.Status != GubbTestControlStateStatus.Present)
            throw new InvalidDataException($"The {description} state was {state.Status}, expected Present.");
        if (state.Visible != visible)
            throw new InvalidDataException($"The {description} visibility was {state.Visible}, expected {visible}.");
        if (visible && (state.ClipBounds is not { } bounds ||
            !double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Top) ||
            !double.IsFinite(bounds.Width) || bounds.Width <= 0 ||
            !double.IsFinite(bounds.Height) || bounds.Height <= 0))
            throw new InvalidDataException($"The {description} had no finite positive published visible bounds.");
    }

    private static async Task RequireLabelAsync(GubbTestElement element, string expectedText, string description, CancellationToken token)
    {
        GubbTestElementObservation observation = await element.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || !observation.Visible || observation.Text != expectedText)
            throw new InvalidDataException($"The {description} was not the visible Label '{expectedText}'.");
        RequirePositiveBounds(observation, description);
    }

    private static async Task RequireLabelContentAsync(GubbTestElement element, string expectedText, string description,
        CancellationToken token)
    {
        GubbTestElementObservation observation = await element.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text != expectedText)
            throw new InvalidDataException($"The {description} was not the Label '{expectedText}'.");
    }

    private static void RequirePositiveBounds(GubbTestElementObservation observation, string description)
    {
        if (observation.Left is not { } left || !double.IsFinite(left) ||
            observation.Top is not { } top || !double.IsFinite(top) ||
            observation.Width is not { } width || !double.IsFinite(width) || width <= 0 ||
            observation.Height is not { } height || !double.IsFinite(height) || height <= 0)
            throw new InvalidDataException($"The {description} had no finite positive published bounds.");
    }

    private static async Task RequireTextAsync(GubbTestElement element, string expected, CancellationToken token, string message)
    {
        GubbTestTextState state = await element.ReadTextStateAsync(token);
        if (state.Text == expected) return;
        string actual = state.Text ?? "<unavailable>";
        if (actual.Length > 200) actual = actual[..200] + "…";
        throw new InvalidDataException($"{message} Observed kind={state.Kind}, text='{actual}'.");
    }

    private static async Task<string> ReadLabelAsync(GubbTestWindow window, string id, CancellationToken token)
    {
        GubbTestElementObservation observation = await window.ById(id).ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text is null)
            throw new InvalidDataException($"The {id} observation was not a readable Label.");
        return observation.Text;
    }

    private static int CountTag(string html, string tag)
    {
        int count = 0;
        int offset = 0;
        while ((offset = html.IndexOf("<" + tag, offset, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int end = offset + tag.Length + 1;
            if (end < html.Length && (char.IsWhiteSpace(html[end]) || html[end] is '>' or '/')) count++;
            offset = end;
        }
        return count;
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int searchStart = 0;
        while ((searchStart = text.IndexOf(value, searchStart, StringComparison.Ordinal)) >= 0)
        {
            count++;
            searchStart += value.Length;
        }
        return count;
    }

    private static (string Id, string Value, string Maximum) ReadRatingMarkup(string html)
    {
        MatchCollection ratingTags = Regex.Matches(html,
            "<div\\b(?=[^>]*\\bdata-gubb-rating=\"true\")[^>]*>", RegexOptions.CultureInvariant);
        if (ratingTags.Count != 1)
            throw new InvalidDataException($"Expected one authored Rating element; found {ratingTags.Count}.");

        string tag = ratingTags[0].Value;
        string? ReadAttribute(string name)
        {
            Match match = Regex.Match(tag,
                $"\\b{Regex.Escape(name)}=\"([^\"]*)\"", RegexOptions.CultureInvariant);
            return match.Success ? match.Groups[1].Value : null;
        }

        string? id = ReadAttribute("id");
        string? value = ReadAttribute("data-gubb-value");
        string? maximum = ReadAttribute("data-gubb-maximum");
        if (string.IsNullOrWhiteSpace(id) || value is null || maximum is null)
            throw new InvalidDataException("The authored Rating did not include its ID, score and maximum attributes.");

        return (id, value, maximum);
    }

    private static void RequirePositiveGeometry(GubbTestWindowGeometry? geometry)
    {
        if (geometry is not { } value || !DesignerCaseSupport.IsExpectedHost(value.Host) || !DesignerCaseSupport.HasExpectedHandle(value) || value.ProcessId == 0 ||
            !double.IsFinite(value.Scale) || value.Scale <= 0 || value.ContentWidth <= 0 || value.ContentHeight <= 0 ||
            value.PixelWidth <= 0 || value.PixelHeight <= 0)
            throw new InvalidDataException("Designer did not publish positive initial window geometry.");
    }

    private static void RequireBytes(string path, byte[] expected, string message)
    {
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(expected)) throw new InvalidDataException(message);
    }

    private static InvalidDataException ReceiptFailure(string message, GubbTestReceipt receipt)
    {
        var error = new InvalidDataException(message);
        GubbTest.AttachReceipt(error, receipt);
        return error;
    }
}
