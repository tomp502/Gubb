using System.Text;
using Gubb.UiPilot;

internal static class WorkbenchCase
{
    private const string InitialText = "Welcome to your sample project.\n\nEdit this file to get started.\n";
    private const string InitialOverviewText = "# Sample project\n\nThis project is stored locally on this device.\n";
    private const string SavedText = "Saved by Workbench fixture.";
    private const string DraftText = "Draft to revert.";
    private const string FileCancelDraftText = "Keep this draft after cancelling the file switch.";
    private const string OverviewSavedText = "Saved overview by Workbench fixture.";
    private const string CloseCancelDraftText = "Keep this draft after cancelling close.";
    private static readonly string LongQuery = new string('x', 4_096);
    private static readonly string LongMissingQuery = LongQuery[..^1] + "?";

    internal static async Task<GubbTestReceipt> RunAsync(string executable, CancellationToken cancellationToken,
        bool wayland = false)
    {
        string app = Path.GetFullPath(executable);
        if (!File.Exists(app))
            throw new FileNotFoundException("Workbench executable not found.", app);

        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb-Workbench-fixture-");
        string fixtureRoot = fixture.FullName;
        string browseFolder = Path.Combine(fixtureRoot, "BrowseTarget");
        try
        {
            Directory.CreateDirectory(browseFolder);
            File.WriteAllText(Path.Combine(browseFolder, "read-only.txt"), "Read-only fixture content.", new UTF8Encoding(false));
            string notesPath = Path.Combine(fixtureRoot, "SampleProject", "notes.txt");
            string overviewPath = Path.Combine(fixtureRoot, "SampleProject", "docs", "overview.txt");
            byte[] savedBytes = new UTF8Encoding(false, true).GetBytes(SavedText);
            byte[] initialOverviewBytes = new UTF8Encoding(false, true).GetBytes(InitialOverviewText);
            byte[] overviewSavedBytes = new UTF8Encoding(false, true).GetBytes(OverviewSavedText);
            var options = new GubbTestOptions
            {
                Arguments = ["--test-fixture-root", fixtureRoot],
                WorkingDirectory = Path.GetDirectoryName(app)!,
                AllowInitialCaptionClick = !wayland
            };
            GubbTestReceipt receipt = await GubbTest.RunAsync(app, async (testApp, token) =>
            {
                GubbTestWindow window = testApp.MainWindow;
                GubbTestElement editor = window.ById("editor");
                await window.ById("active").ExpectTextAsync("Active: notes.txt • saved snapshot", token);
                await RequireEditorTextAsync(editor, InitialText, token);

                await window.ById("open-folder").ClickAsync(token);
                GubbTestDialog folderPicker = await window.WaitForDialogAsync(
                    GubbTestDialogRole.FilePicker, "Open folder", token);
                await folderPicker.FileRow("BrowseTarget").ClickAsync(token);
                GubbTestDialogPartState selectedFolder = await folderPicker.FileRow("BrowseTarget")
                    .ReadDialogPartStateAsync(token);
                if (selectedFolder.Selected != true)
                    throw new InvalidOperationException("The selected Workbench folder row did not report its current selection.");
                await folderPicker.ByButtonLabel("Select folder").ClickAsync(token);
                await folderPicker.WaitForRetirementAsync(token);
                await window.ById("status").ExpectTextAsync($"Opened {browseFolder} read-only.", token);
                _ = await window.ReadTreeViewLeafLocatorAsync("tree", ["read-only.txt"], token);
                await window.ById("open-sample").ClickAsync(token);
                await window.ById("status").ExpectTextAsync("Opened notes.txt.", token);
                await RequireEditorTextAsync(editor, InitialText, token);

                await window.ById("open-folder").ClickAsync(token);
                GubbTestDialog cancelledFolder = await window.WaitForDialogAsync(
                    GubbTestDialogRole.FilePicker, "Open folder", token);
                await cancelledFolder.ByButtonLabel("Cancel").ClickAsync(token);
                await cancelledFolder.WaitForRetirementAsync(token);
                await window.ById("status").ExpectTextAsync("Folder selection cancelled.", token);
                await window.ById("active").ExpectTextAsync("Active: notes.txt • saved snapshot", token);
                await RequireEditorTextAsync(editor, InitialText, token);
                RequireBytes(notesPath, new UTF8Encoding(false, true).GetBytes(InitialText), "cancelled folder selection");

                await window.ById("open-folder").ClickAsync(token);
                GubbTestDialog retriedFolder = await window.WaitForDialogAsync(
                    GubbTestDialogRole.FilePicker, "Open folder", token);
                await retriedFolder.FileRow("BrowseTarget").ClickAsync(token);
                GubbTestDialogPartState retriedSelection = await retriedFolder.FileRow("BrowseTarget")
                    .ReadDialogPartStateAsync(token);
                if (retriedSelection.Selected != true)
                    throw new InvalidOperationException("The retried Workbench folder row did not report its current selection.");
                await retriedFolder.ByButtonLabel("Select folder").ClickAsync(token);
                await retriedFolder.WaitForRetirementAsync(token);
                await window.ById("status").ExpectTextAsync($"Opened {browseFolder} read-only.", token);
                _ = await window.ReadTreeViewLeafLocatorAsync("tree", ["read-only.txt"], token);
                await window.ById("active").ExpectTextAsync("Active: (none)", token);
                await RequireEditorTextAsync(editor, string.Empty, token);
                RequireBytes(notesPath, new UTF8Encoding(false, true).GetBytes(InitialText), "successful folder retry");
                RequireBytes(Path.Combine(browseFolder, "read-only.txt"),
                    new UTF8Encoding(false, true).GetBytes("Read-only fixture content."), "successful folder retry");
                await window.ById("open-sample").ClickAsync(token);
                await window.ById("status").ExpectTextAsync("Opened notes.txt.", token);
                await window.ById("active").ExpectTextAsync("Active: notes.txt • saved snapshot", token);
                await RequireEditorTextAsync(editor, InitialText, token);

                await editor.ClickAsync(token);
                await window.PressChordAsync(GubbTestChord.ControlA, token);
                await editor.TypeTextAsync(SavedText, token);
                await RequireEditorTextAsync(editor, SavedText, token);

                await window.PressChordAsync(GubbTestChord.ControlF, token);
                await window.ById("find-query").TypeTextAsync("Workbench", token);
                GubbTestTextState selection = await editor.ReadTextStateAsync(token);
                if (selection.Text != SavedText || selection.SelectionStart != 9 || selection.SelectionLength != 9)
                    throw new InvalidOperationException("Workbench Find did not select the exact 'Workbench' match in the typed draft.");
                await window.ById("status").ExpectTextAsync("Match found.", token);

                await window.ById("find-close").ClickAsync(token);
                await editor.ClickAsync(token);
                await window.PressChordAsync(GubbTestChord.ControlA, token);
                await editor.TypeTextAsync(LongQuery[..2_048], token);
                await editor.TypeTextAsync(LongQuery[2_048..], token);
                await window.PressChordAsync(GubbTestChord.ControlF, token);
                GubbTestElement findQuery = window.ById("find-query");
                await findQuery.TypeTextAsync(LongQuery[..2_048], token);
                await findQuery.TypeTextAsync(LongQuery[2_048..], token);
                await window.ById("status").ExpectTextAsync("Match found.", token);
                GubbTestTextState longMatch = await editor.ReadTextStateAsync(token);
                if (longMatch.Text != LongQuery || longMatch.SelectionStart != 0 || longMatch.SelectionLength != LongQuery.Length)
                    throw new InvalidOperationException("Workbench Find did not select the full long query in the editor.");
                GubbTestTextState submittedQuery = await findQuery.ReadTextStateAsync(token);
                if (submittedQuery.Text != LongQuery)
                    throw new InvalidOperationException("Workbench Find did not retain the complete long query in its field.");
                await window.PressAsync(GubbTestKey.F3, token);
                await window.ById("status").ExpectTextAsync("Match found.", token);
                await window.PressChordAsync(GubbTestChord.ShiftF3, token);
                await window.ById("status").ExpectTextAsync("Match found.", token);

                await findQuery.ClickAsync(token);
                await window.PressChordAsync(GubbTestChord.ControlA, token);
                await findQuery.TypeTextAsync(LongMissingQuery[..2_048], token);
                await findQuery.TypeTextAsync(LongMissingQuery[2_048..], token);
                await window.ById("status").ExpectTextAsync("No match.", token);
                submittedQuery = await findQuery.ReadTextStateAsync(token);
                if (submittedQuery.Text != LongMissingQuery)
                    throw new InvalidOperationException("Workbench Find changed the complete long no-match query.");
                await window.PressAsync(GubbTestKey.F3, token);
                await window.ById("status").ExpectTextAsync("No match.", token);
                await window.PressChordAsync(GubbTestChord.ShiftF3, token);
                await window.ById("status").ExpectTextAsync("No match.", token);
                await window.ById("find-close").ClickAsync(token);
                await editor.ClickAsync(token);
                await window.PressChordAsync(GubbTestChord.ControlA, token);
                await editor.TypeTextAsync(SavedText, token);
                await editor.ExpectFocusedAsync(token);
                byte[] initialBytes = new UTF8Encoding(false, true).GetBytes(InitialText);
                if (OperatingSystem.IsWindows())
                {
                    using (new FileStream(notesPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        await window.PressChordAsync(GubbTestChord.ControlS, token);
                        await RequireSaveFailureStatusAsync(window.ById("status"), token);
                        await RequireEditorTextAsync(editor, SavedText, token);
                        await editor.ExpectFocusedAsync(token);
                        RequireBytes(notesPath, initialBytes, "A locked Save changed notes.txt");
                    }
                }
                else
                {
                    string heldNotesPath = Path.Combine(fixtureRoot, "notes-held-by-workbench-test.txt");
                    File.Move(notesPath, heldNotesPath);
                    try
                    {
                        await window.PressChordAsync(GubbTestChord.ControlS, token);
                        await RequireSaveFailureStatusAsync(window.ById("status"), token);
                        await RequireEditorTextAsync(editor, SavedText, token);
                        await editor.ExpectFocusedAsync(token);
                        if (File.Exists(notesPath))
                            throw new InvalidOperationException("A failed save recreated the missing Workbench target file.");
                        RequireBytes(heldNotesPath, initialBytes, "a failed save changed the moved notes.txt bytes");
                    }
                    finally
                    {
                        if (File.Exists(heldNotesPath))
                        {
                            if (File.Exists(notesPath)) File.Delete(notesPath);
                            File.Move(heldNotesPath, notesPath);
                        }
                    }
                }
                await window.PressChordAsync(GubbTestChord.ControlS, token);
                await window.ById("status").ExpectTextAsync("Saved notes.txt.", token);
                await RequireEditorTextAsync(editor, SavedText, token);
                RequireBytes(notesPath, savedBytes, "Save");

                await editor.ClickAsync(token);
                await window.PressChordAsync(GubbTestChord.ControlA, token);
                await editor.TypeTextAsync(DraftText, token);
                await RequireEditorTextAsync(editor, DraftText, token);
                GubbTestTextState draftState = await editor.ReadTextStateAsync(token);
                GubbTestTreeViewLeafLocator currentFile = await window.ReadTreeViewLeafLocatorAsync("tree", ["notes.txt"], token);
                await window.ClickTreeViewLeafAsync("tree", currentFile, token);
                await window.PressAsync(GubbTestKey.Down, token);
                await window.ById("status").ExpectTextAsync("Folder: docs. Choose a file to open it.", token);
                await window.ById("active").ExpectTextAsync("Active: notes.txt • modified", token);
                await RequireEditorTextAsync(editor, DraftText, token);
                await window.PressAsync(GubbTestKey.Up, token);
                await window.ById("status").ExpectTextAsync("Folder: docs. Choose a file to open it.", token);
                GubbTestTextState sameFileState = await editor.ReadTextStateAsync(token);
                if (sameFileState.Text != draftState.Text || sameFileState.SelectionStart != draftState.SelectionStart ||
                    sameFileState.SelectionLength != draftState.SelectionLength)
                    throw new InvalidOperationException("Folder and same-file navigation changed the active Workbench draft or selection.");
                await editor.ClickAsync(token);
                await window.PressChordAsync(GubbTestChord.ControlZ, token);
                await RequireEditorTextAsync(editor, SavedText, token);
                await window.PressChordAsync(GubbTestChord.ControlY, token);
                await RequireEditorTextAsync(editor, DraftText, token);
                await window.ById("revert").ClickAsync(token);
                await window.ById("status").ExpectTextAsync("Reverted to the loaded snapshot of notes.txt.", token);
                await RequireEditorTextAsync(editor, SavedText, token);
                RequireBytes(notesPath, savedBytes, "Revert");

                await editor.ClickAsync(token);
                await window.PressChordAsync(GubbTestChord.ControlA, token);
                await editor.TypeTextAsync(FileCancelDraftText, token);
                await RequireEditorTextAsync(editor, FileCancelDraftText, token);
                GubbTestTreeViewLeafLocator overviewLeaf = await window.ReadTreeViewLeafLocatorAsync(
                    "tree", ["docs", "overview.txt"], token);
                await window.ClickTreeViewLeafAsync("tree", overviewLeaf, token);
                GubbTestPromptAction cancelSwitch = await window.ObservePromptActionAsync("cancel", "Cancel", token);
                await cancelSwitch.ClickAsync(token);
                await window.ById("status").ExpectTextAsync("File selection cancelled. Changes remain in the editor.", token);
                await window.ById("active").ExpectTextAsync("Active: notes.txt • modified", token);
                await RequireEditorTextAsync(editor, FileCancelDraftText, token);
                RequireBytes(notesPath, savedBytes, "cancelled file switch");
                RequireBytes(overviewPath, initialOverviewBytes, "cancelled file switch");

                overviewLeaf = await window.ReadTreeViewLeafLocatorAsync("tree", ["docs", "overview.txt"], token);
                await window.ClickTreeViewLeafAsync("tree", overviewLeaf, token);
                GubbTestPromptAction discardSwitch = await window.ObservePromptActionAsync("discard", "Discard", token);
                await discardSwitch.ClickAsync(token);
                await window.ById("status").ExpectTextAsync("Opened docs/overview.txt.", token);
                await window.ById("active").ExpectTextAsync("Active: docs/overview.txt • saved snapshot", token);
                await RequireEditorTextAsync(editor, InitialOverviewText, token);
                RequireBytes(notesPath, savedBytes, "discarded file switch");
                RequireBytes(overviewPath, initialOverviewBytes, "discarded file switch");

                await editor.ClickAsync(token);
                await window.PressChordAsync(GubbTestChord.ControlA, token);
                await editor.TypeTextAsync(OverviewSavedText, token);
                await RequireEditorTextAsync(editor, OverviewSavedText, token);
                GubbTestTreeViewLeafLocator notesLeaf = await window.ReadTreeViewLeafLocatorAsync("tree", ["notes.txt"], token);
                await window.ClickTreeViewLeafAsync("tree", notesLeaf, token);
                GubbTestPromptAction saveSwitch = await window.ObservePromptActionAsync("save", "Save", token);
                await saveSwitch.ClickAsync(token);
                await window.ById("status").ExpectTextAsync("Opened notes.txt.", token);
                await window.ById("active").ExpectTextAsync("Active: notes.txt • saved snapshot", token);
                await RequireEditorTextAsync(editor, SavedText, token);
                RequireBytes(notesPath, savedBytes, "save-before-file-switch");
                RequireBytes(overviewPath, overviewSavedBytes, "save-before-file-switch");

                await editor.ClickAsync(token);
                await window.PressChordAsync(GubbTestChord.ControlA, token);
                await editor.TypeTextAsync(CloseCancelDraftText, token);
                await RequireEditorTextAsync(editor, CloseCancelDraftText, token);
                GubbTestWindowGeometry closeGeometry = await window.ReadGeometryAsync(token);
                if (string.IsNullOrWhiteSpace(closeGeometry.Id) || closeGeometry.ProcessId == 0 ||
                    (closeGeometry.Host == "Win32" && closeGeometry.Handle <= 0))
                    throw new InvalidOperationException("Workbench close cancellation requires a fresh authenticated main-window identity.");
                await window.RequestCloseForPromptAsync(token);
                GubbTestPromptAction cancelClose = await window.ObservePromptActionAsync("cancel", "Cancel", token);
                await cancelClose.ClickAsync(token);
                await window.ById("status").ExpectTextAsync("Close cancelled. Changes remain in the editor.", token);
                GubbTestWindowGeometry afterCancelGeometry = await window.ReadGeometryAsync(token);
                if (afterCancelGeometry.Id != closeGeometry.Id || afterCancelGeometry.Handle != closeGeometry.Handle ||
                    afterCancelGeometry.ProcessId != closeGeometry.ProcessId)
                    throw new InvalidOperationException("Cancel closed or replaced the Workbench window.");
                await window.ById("active").ExpectTextAsync("Active: notes.txt • modified", token);
                await RequireEditorTextAsync(editor, CloseCancelDraftText, token);
                RequireBytes(notesPath, savedBytes, "cancelled close");
                RequireBytes(overviewPath, overviewSavedBytes, "cancelled close");
                await editor.ExpectFocusedAsync(token);
                await window.ById("revert").ClickAsync(token);
                await window.ById("status").ExpectTextAsync("Reverted to the loaded snapshot of notes.txt.", token);
                await window.ById("active").ExpectTextAsync("Active: notes.txt • saved snapshot", token);
                await RequireEditorTextAsync(editor, SavedText, token);
                RequireBytes(notesPath, savedBytes, "revert after cancelled close");
                await window.CloseAsync(token);
            }, options, cancellationToken).ConfigureAwait(false);
            if (wayland && receipt.Window is not { Host: "Wayland", Handle: 0, Renderer: "Vulkan" })
                throw new InvalidDataException("The Workbench journey did not use its Wayland Vulkan window.");
            return receipt;
        }
        finally
        {
            Directory.Delete(fixtureRoot, recursive: true);
        }
    }

    private static void RequireBytes(string path, byte[] expected, string stage)
    {
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException($"The exact bytes for '{Path.GetFileName(path)}' did not match after {stage}.");
    }

    private static async Task RequireEditorTextAsync(GubbTestElement editor, string expected, CancellationToken token)
    {
        GubbTestTextState state = await editor.ReadTextStateAsync(token);
        if (state.Text != expected)
            throw new InvalidOperationException("The Workbench editor text did not match the expected fixture value.");
    }

    private static async Task RequireSaveFailureStatusAsync(GubbTestElement status, CancellationToken token)
    {
        GubbTestElementObservation observation = await status.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text is not { } text ||
            !text.StartsWith("Could not save notes.txt:", StringComparison.Ordinal) ||
            !text.EndsWith("Changes remain in the editor.", StringComparison.Ordinal))
            throw new InvalidOperationException("The failed Workbench Save did not report a retained-draft failure.");
    }
}
