using System.Text;
using Gubb.UiPilot;

internal static class DesignerLinkedCssCase
{
    private const string UpdatedCss = ".sample { color: #c03040; }";
    private const string InvalidCss = ".sample { color: #c03040; ";
    private const string MissingImportCss = "@import url(\"missing.css\"); .sample { color: #c03040; }";

    internal static async Task<GubbTestReceipt> RunAsync(string executable, Action<GubbTestReceipt> emitReceipt,
        CancellationToken token)
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-linked-css-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "linked.html");
        string cssPath = Path.Combine(root, "styles.css");
        byte[] htmlBytes = "<!doctype html>\n<html><head><link rel=\"stylesheet\" href=\"styles.css\"></head><body><div class=\"sample\">Linked</div></body></html>\n"u8.ToArray();
        byte[] initialCssBytes = ".sample { color: #123456; }\n"u8.ToArray();
        string initialHtml = Encoding.UTF8.GetString(htmlBytes);
        byte[] updatedCssBytes = Encoding.UTF8.GetBytes(UpdatedCss);

        try
        {
            await File.WriteAllBytesAsync(htmlPath, htmlBytes, token);
            await File.WriteAllBytesAsync(cssPath, initialCssBytes, token);

            var options = new GubbTestOptions { Arguments = [htmlPath, "--project-root", root], AllowInitialCaptionClick = true };
            GubbTestReceipt first = await GubbTest.RunAsync(executable, EditAndSaveAsync, options, token);
            emitReceipt(first);

            return await GubbTest.RunAsync(executable, ReopenAndVerifyAsync, options, token);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }

        async Task EditAndSaveAsync(GubbTestApp app, CancellationToken cancellation)
        {
            GubbTestWindow window = app.MainWindow;
            await RequireEditorTextAsync(window.ById("designer-source"), initialHtml, cancellation);
            await SelectLinkedStylesheetAsync(window, root, cssPath, cancellation);
            GubbTestElement editor = window.ById("designer-private-linked-css-source");
            await RequireEditorTextAsync(editor, ".sample { color: #123456; }\n", cancellation);

            await editor.ClickAsync(cancellation);
            await window.PressChordAsync(GubbTestChord.ControlA, cancellation);
            await editor.TypeTextAsync(InvalidCss, cancellation);
            await RequireEditorTextAsync(editor, InvalidCss, cancellation);
            await window.ById("designer-apply").ClickAsync(cancellation);
            await RequireStatusStartsWithAsync(window.ById("designer-status"),
                "Unsaved | unapplied | preview retained; refresh failed -", cancellation);
            await RequireEditorTextAsync(editor, InvalidCss, cancellation);
            RequireBytes(cssPath, initialCssBytes, "Invalid Apply changed the linked CSS bytes");
            RequireBytes(htmlPath, htmlBytes, "Invalid Apply changed the HTML bytes");

            await editor.ClickAsync(cancellation);
            await window.PressChordAsync(GubbTestChord.ControlA, cancellation);
            await editor.TypeTextAsync(MissingImportCss, cancellation);
            await window.ById("designer-apply").ClickAsync(cancellation);
            await RequireStatusStartsWithAsync(window.ById("designer-status"),
                "Unsaved | unapplied | preview retained; refresh failed -", cancellation);
            await RequireEditorTextAsync(editor, MissingImportCss, cancellation);
            RequireBytes(cssPath, initialCssBytes, "Missing-import Apply changed the linked CSS bytes");
            RequireBytes(htmlPath, htmlBytes, "Missing-import Apply changed the HTML bytes");

            await editor.ClickAsync(cancellation);
            await window.PressChordAsync(GubbTestChord.ControlA, cancellation);
            await editor.TypeTextAsync(UpdatedCss, cancellation);
            await RequireEditorTextAsync(editor, UpdatedCss, cancellation);
            await window.ById("designer-apply").ClickAsync(cancellation);
            await RequireStatusStartsWithAsync(window.ById("designer-status"),
                "Unsaved | preview current - HTML and linked CSS applied", cancellation);
            await RequireEditorTextAsync(editor, UpdatedCss, cancellation);

            RequireBytes(cssPath, initialCssBytes, "CSS changed on disk before Save");
            RequireBytes(htmlPath, htmlBytes, "HTML changed on disk before Save");

            byte[] externalCssBytes = ".sample { color: #654321; }\r\n"u8.ToArray();
            await File.WriteAllBytesAsync(cssPath, externalCssBytes, cancellation);
            await window.ById("designer-save").ClickAsync(cancellation);
            await RequireStatusStartsWithAsync(window.ById("designer-status"),
                "Unsaved | preview current - Save failed; no files were changed", cancellation);
            await RequireEditorTextAsync(editor, UpdatedCss, cancellation);
            RequireBytes(cssPath, externalCssBytes, "A conflicted Save replaced the external CSS bytes");
            RequireBytes(htmlPath, htmlBytes, "A conflicted Save changed the HTML bytes");
            foreach (string entry in Directory.EnumerateFileSystemEntries(root))
            {
                if (entry != htmlPath && entry != cssPath)
                    throw new InvalidDataException($"A conflicted Save left an unexpected entry in the project: {Path.GetFileName(entry)}.");
            }

            await File.WriteAllBytesAsync(cssPath, initialCssBytes, cancellation);

            await window.ById("designer-save").ClickAsync(cancellation);
            await RequireStatusStartsWithAsync(window.ById("designer-status"),
                "Saved | preview current - Saved 1 stylesheet; HTML was unchanged.", cancellation);
            RequireBytes(cssPath, updatedCssBytes, "Saved CSS bytes did not match the edited source");
            RequireBytes(htmlPath, htmlBytes, "Saving linked CSS changed the HTML bytes");
        }

        async Task ReopenAndVerifyAsync(GubbTestApp app, CancellationToken cancellation)
        {
            GubbTestWindow window = app.MainWindow;
            await RequireEditorTextAsync(window.ById("designer-source"), initialHtml, cancellation);
            await SelectLinkedStylesheetAsync(window, root, cssPath, cancellation);
            GubbTestElement editor = window.ById("designer-private-linked-css-source");
            await RequireEditorTextAsync(editor, UpdatedCss, cancellation);

            RequireBytes(cssPath, updatedCssBytes, "Reopened stylesheet bytes changed");
            RequireBytes(htmlPath, htmlBytes, "Reopening linked CSS changed the HTML bytes");
        }
    }

    private static async Task RequireEditorTextAsync(GubbTestElement editor, string expected, CancellationToken token)
    {
        GubbTestTextState state = await editor.ReadTextStateAsync(token);
        if (state.Kind != "TextEditor" || state.Text != expected)
            throw new InvalidOperationException("The editor did not retain the exact expected source text.");
    }

    private static async Task RequireStatusStartsWithAsync(GubbTestElement status, string prefix, CancellationToken token)
    {
        GubbTestElementObservation observation = await status.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text is not { } text ||
            !text.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"The Designer status did not start with '{prefix}'.");
    }

    private static async Task SelectLinkedStylesheetAsync(GubbTestWindow window, string fixtureRoot,
        string stylesheetPath, CancellationToken token)
    {
        await window.ById("designer-files-tab").ClickAsync(token);
        string rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(fixtureRoot));
        IReadOnlyList<string> exactPath =
        [
            rootName,
            "Stylesheets",
            $"{Path.GetFileName(stylesheetPath)} · linked"
        ];
        GubbTestTreeViewLeafLocator leaf = await window.ReadTreeViewLeafLocatorAsync(
            "designer-form-files-tree", exactPath, token);
        await window.ClickTreeViewLeafAsync("designer-form-files-tree", leaf, token);
    }

    private static void RequireBytes(string path, byte[] expected, string message)
    {
        byte[] actual = File.ReadAllBytes(path);
        if (!actual.AsSpan().SequenceEqual(expected)) throw new InvalidDataException(message);
    }
}
