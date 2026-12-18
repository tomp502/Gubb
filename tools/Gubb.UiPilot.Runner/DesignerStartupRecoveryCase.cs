using Gubb.UiPilot;

internal static class DesignerStartupRecoveryCase
{
    internal static bool TryValidateArguments(string executable, string[] arguments, out string? error)
    {
        error = null;
        if (!string.Equals(Path.GetFileName(executable), "Gubb.Designer.exe", StringComparison.OrdinalIgnoreCase))
        {
            error = "The designer-startup-recovery case requires the Gubb.Designer executable.";
            return false;
        }
        if (arguments is not ["html"] and not ["linked-css"])
        {
            error = "The designer-startup-recovery case requires exactly 'html' or 'linked-css'.";
            return false;
        }
        return true;
    }

    internal static async Task<GubbTestReceipt> RunAsync(string executable, string mode,
        Action<GubbTestReceipt> emitReceipt, CancellationToken token)
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-designer-startup-recovery-");
        string root = fixture.FullName;
        string htmlPath = Path.Combine(root, "startup.html");
        string cssPath = Path.Combine(root, "startup.css");
        byte[] originalHtml = mode == "html"
            ? "<div></div"u8.ToArray()
            : "<!doctype html><html><head><link rel=\"stylesheet\" href=\"startup.css\"></head><body><div class=\"sample\">Ready</div></body></html>\n"u8.ToArray();
        byte[] originalCss = ".sample{"u8.ToArray();
        string expectedHtml = "<div></div>";

        try
        {
            await File.WriteAllBytesAsync(htmlPath, originalHtml, token);
            if (mode == "linked-css") await File.WriteAllBytesAsync(cssPath, originalCss, token);
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, caseToken) =>
            {
                GubbTestWindow window = app.MainWindow;
                GubbTestElement editor;
                byte[] diskBaseline;
                if (mode == "html")
                {
                    editor = window.ById("designer-source");
                    diskBaseline = originalHtml;
                    await RequireTextAsync(editor, "<div></div", caseToken);
                    await RequireFailedOpenStatusAsync(window.ById("designer-status"), caseToken);
                }
                else
                {
                    await window.ById("designer-files-tab").ClickAsync(caseToken);
                    string rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
                    GubbTestTreeViewLeafLocator leaf = await window.ReadTreeViewLeafLocatorAsync(
                        "designer-form-files-tree", [rootName, "Stylesheets", "startup.css · linked"], caseToken);
                    await window.ClickTreeViewLeafAsync("designer-form-files-tree", leaf, caseToken);
                    editor = window.ById("designer-private-linked-css-source");
                    diskBaseline = originalCss;
                    await RequireTextAsync(editor, ".sample{", caseToken);
                    await RequireFailedOpenStatusAsync(window.ById("designer-status"), caseToken);
                }

                await editor.ClickAsync(caseToken);
                await editor.TypeTextAsync(mode == "html" ? ">" : "}", caseToken);
                string repairedText = mode == "html" ? expectedHtml : ".sample{}";
                await RequireTextAsync(editor, repairedText, caseToken);
                await window.ById("designer-apply").ClickAsync(caseToken);
                await RequirePreviewCurrentAsync(window.ById("designer-status"), caseToken);
                RequireBytes(mode == "html" ? htmlPath : cssPath, diskBaseline,
                    "Applying the recovered source changed disk before Save.");

                if (mode == "html")
                {
                    byte[] external = "<external-edit>"u8.ToArray();
                    await File.WriteAllBytesAsync(htmlPath, external, caseToken);
                    await window.ById("designer-save").ClickAsync(caseToken);
                    await RequireConflictStatusAsync(window.ById("designer-status"), caseToken);
                    await RequireTextAsync(editor, repairedText, caseToken);
                    RequireBytes(htmlPath, external, "A conflicted startup-recovery Save replaced external HTML bytes.");
                    await File.WriteAllBytesAsync(htmlPath, originalHtml, caseToken);
                    await window.ById("designer-save").ClickAsync(caseToken);
                    await RequireSavedStatusAsync(window.ById("designer-status"), caseToken);
                    RequireBytes(htmlPath, "<div></div>"u8.ToArray(), "Saving the repaired HTML did not write the corrected source.");
                }
                else
                {
                    await window.ById("designer-save").ClickAsync(caseToken);
                    await RequireSavedCssStatusAsync(window.ById("designer-status"), caseToken);
                    RequireBytes(cssPath, ".sample{}"u8.ToArray(), "Saving recovered CSS wrote unexpected bytes.");
                    RequireBytes(htmlPath, originalHtml, "Saving recovered CSS changed the HTML file.");
                }
            }, new GubbTestOptions { Arguments = [htmlPath], AllowInitialCaptionClick = true }, token);
            emitReceipt(receipt);
            if (receipt.Outcome != "passed" || receipt.Window is not { Host: "Win32" } closed ||
                receipt.ChildExitCode != 0 || !receipt.CloseRequested || receipt.UserCloseRequested ||
                receipt.ForcedTermination || receipt.CleanupErrors.Count != 0)
                throw ReceiptFailure("Designer startup recovery did not finish with an owned normal close.", receipt);
            return receipt;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task RequireTextAsync(GubbTestElement editor, string expected, CancellationToken token)
    {
        GubbTestTextState state = await editor.ReadTextStateAsync(token);
        if (state.Kind != "TextEditor" || state.Text != expected)
            throw new InvalidOperationException($"Designer did not retain the expected recovered text '{expected}'.");
    }

    private static async Task RequireFailedOpenStatusAsync(GubbTestElement status, CancellationToken token)
    {
        GubbTestElementObservation observation = await status.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text is not { } text ||
            !(text.Contains("unapplied", StringComparison.OrdinalIgnoreCase) ||
              text.Contains("error", StringComparison.OrdinalIgnoreCase) ||
              text.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
              text.Contains("invalid", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Designer did not report the invalid startup source as an open failure.");
    }

    private static async Task RequirePreviewCurrentAsync(GubbTestElement status, CancellationToken token)
    {
        GubbTestElementObservation observation = await status.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text is not { } text || !text.Contains("preview current", StringComparison.Ordinal))
            throw new InvalidOperationException("Applying the repaired startup source did not make the preview current.");
    }

    private static async Task RequireConflictStatusAsync(GubbTestElement status, CancellationToken token)
    {
        GubbTestElementObservation observation = await status.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text is not { } text ||
            !text.Contains("Conflict: the HTML destination changed after it was opened", StringComparison.Ordinal))
            throw new InvalidOperationException("Designer did not refuse to overwrite the external HTML edit.");
    }

    private static async Task RequireSavedCssStatusAsync(GubbTestElement status, CancellationToken token)
    {
        GubbTestElementObservation observation = await status.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text is not { } text || !text.StartsWith("Saved |", StringComparison.Ordinal))
            throw new InvalidOperationException("Designer did not save the recovered linked stylesheet.");
    }

    private static async Task RequireSavedStatusAsync(GubbTestElement status, CancellationToken token)
    {
        GubbTestElementObservation observation = await status.ObserveForCaseAsync(token);
        if (observation.Kind != "Label" || observation.Text is not { } text || !text.StartsWith("Saved |", StringComparison.Ordinal))
            throw new InvalidOperationException("Designer did not save the repaired startup HTML.");
    }

    private static void RequireBytes(string path, byte[] expected, string message)
    {
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(expected)) throw new InvalidDataException(message);
    }

    private static InvalidDataException ReceiptFailure(string message, GubbTestReceipt receipt)
    {
        var error = new InvalidDataException(message);
        error.Data["Gubb.UiPilot.Receipt"] = receipt;
        return error;
    }
}
