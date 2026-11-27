using System.Text;
using Gubb.Testing;

internal static class WorkbenchCase
{
    private const string InitialText = "Welcome to your sample project.\n\nEdit this file to get started.\n";
    private const string SavedText = "Saved by Workbench fixture.";
    private const string DraftText = "Draft to revert.";

    internal static async Task<GubbTestReceipt> RunAsync(string executable, CancellationToken cancellationToken)
    {
        string app = Path.GetFullPath(executable);
        if (!File.Exists(app))
            throw new FileNotFoundException("Workbench executable not found.", app);

        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb-Workbench-fixture-");
        string fixtureRoot = fixture.FullName;
        try
        {
            string notesPath = Path.Combine(fixtureRoot, "SampleProject", "notes.txt");
            byte[] savedBytes = new UTF8Encoding(false, true).GetBytes(SavedText);
            var options = new GubbTestOptions
            {
                Arguments = ["--test-fixture-root", fixtureRoot],
                WorkingDirectory = Path.GetDirectoryName(app)!
            };
            GubbTestReceipt receipt = await GubbTest.RunAsync(app, async (testApp, token) =>
            {
                GubbTestWindow window = testApp.MainWindow;
                GubbTestElement editor = window.ById("editor");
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

                await window.ById("find-close").ClickAsync(token);
                await editor.ClickAsync(token);
                await editor.ExpectFocusedAsync(token);
                byte[] initialBytes = new UTF8Encoding(false, true).GetBytes(InitialText);
                using (new FileStream(notesPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await window.PressChordAsync(GubbTestChord.ControlS, token);
                    await RequireSaveFailureStatusAsync(window.ById("status"), token);
                    await RequireEditorTextAsync(editor, SavedText, token);
                    await editor.ExpectFocusedAsync(token);
                    RequireBytes(notesPath, initialBytes, "A locked Save changed notes.txt");
                }
                await window.PressChordAsync(GubbTestChord.ControlS, token);
                await window.ById("status").ExpectTextAsync("Saved notes.txt.", token);
                await RequireEditorTextAsync(editor, SavedText, token);
                RequireBytes(notesPath, savedBytes, "Save");

                await editor.ClickAsync(token);
                await window.PressChordAsync(GubbTestChord.ControlA, token);
                await editor.TypeTextAsync(DraftText, token);
                await RequireEditorTextAsync(editor, DraftText, token);
                await window.ById("revert").ClickAsync(token);
                await window.ById("status").ExpectTextAsync("Reverted to the loaded snapshot of notes.txt.", token);
                await RequireEditorTextAsync(editor, SavedText, token);
                RequireBytes(notesPath, savedBytes, "Revert");
            }, options, cancellationToken).ConfigureAwait(false);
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
            throw new InvalidOperationException($"The exact notes.txt bytes did not match after {stage}.");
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
            throw new InvalidOperationException("The locked Workbench Save did not report a retained-draft failure.");
    }
}
