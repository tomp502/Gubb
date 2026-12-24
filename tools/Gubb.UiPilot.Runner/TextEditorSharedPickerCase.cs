using Gubb.UiPilot;

internal static class TextEditorSharedPickerCase
{
    private const string ExpectedText = "Fixture sample\nSecond line.\n";
    private const string ReplacementText = "Replacement from the editor.";
    private const string PreviousStaleError = "The scoped dialog is stale. The scoped dialog token is stale or belongs to another child.";
    private const string CurrentStaleError = "The scoped dialog is stale. The scoped child was replaced or its owner is no longer available.";

    internal static async Task<GubbTestReceipt> RunMultiplePickerAsync(string executable, CancellationToken token,
        bool wayland = false)
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-text-editor-multiple-picker-");
        string root = fixture.FullName;
        string[] names = ["first.txt", "second.txt", "third.txt"];
        byte[][] contents =
        [
            new System.Text.UTF8Encoding(false).GetBytes("first file\n"),
            new System.Text.UTF8Encoding(false).GetBytes("second file\n"),
            new System.Text.UTF8Encoding(false).GetBytes("third file\n")
        ];
        string[] paths = names.Select(name => Path.Combine(root, name)).ToArray();

        try
        {
            for (int index = 0; index < paths.Length; index++)
                await File.WriteAllBytesAsync(paths[index], contents[index], token);

            var options = new GubbTestOptions
            {
                Arguments = ["--text-editor-themes", "--shared-picker-proof", "--shared-picker-start-folder", root],
                AllowInitialCaptionClick = !wayland
            };
            GubbTestReceipt receipt = await GubbTest.RunAsync(executable, async (app, cancellation) =>
            {
                GubbTestWindow window = app.MainWindow;
                GubbTestElement editor = window.ById("text-editor-theme-editor");
                GubbTestElement status = window.ById("text-editor-theme-status");
                GubbTestTextState initialEditor = await editor.ReadTextStateAsync(cancellation);
                if (initialEditor is not { Kind: "TextEditor", Text: { } initialText })
                    throw new InvalidDataException("The shared-picker sample did not expose its TextEditor.");

                GubbTestDialog picker = await OpenPickerAsync(window, "text-editor-pick-files", "Open file", wayland, cancellation);
                await picker.FileRow(names[0]).ClickAsync(cancellation);
                await RequireFileSelectionAsync(picker, names, 0, cancellation);

                await picker.PressChordAsync(GubbTestChord.ControlA, cancellation);
                await RequireFileSelectionAsync(picker, names, null, cancellation);
                await picker.ByButtonLabel("Open").ClickAsync(cancellation);
                await picker.WaitForRetirementAsync(cancellation);
                await status.ExpectTextAsync("Selected 3 files.", cancellation);
                await RequireEditorTextAsync(editor, initialText, cancellation);
                RequireFixtureFiles(paths, names, contents);

                GubbTestDialog cancelled = await OpenPickerAsync(window, "text-editor-pick-files", "Open file", wayland, cancellation);
                await cancelled.PressAsync(GubbTestKey.Escape, cancellation);
                await cancelled.WaitForRetirementAsync(cancellation);
                await status.ExpectTextAsync("File selection cancelled.", cancellation);
                await RequireEditorTextAsync(editor, initialText, cancellation);
                await VerifyOwnerAcceptsKeyboardAsync(window, editor, initialText, cancellation);
                RequireFixtureFiles(paths, names, contents);
            }, options, token);
            RequireWaylandWindow(receipt, wayland);
            return receipt;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task RequireFileSelectionAsync(GubbTestDialog picker, IReadOnlyList<string> names,
        int? onlySelectedIndex, CancellationToken token)
    {
        for (int index = 0; index < names.Count; index++)
        {
            GubbTestDialogPartState state = await picker.FileRow(names[index]).ReadDialogPartStateAsync(token);
            bool expected = onlySelectedIndex is null || onlySelectedIndex == index;
            if (!state.Visible || !state.Enabled || state.Selected != expected)
                throw new InvalidDataException($"File row '{names[index]}' did not report the expected selection state.");
        }
    }

    private static void RequireFixtureFiles(IReadOnlyList<string> paths, IReadOnlyList<string> names,
        IReadOnlyList<byte[]> contents)
    {
        string root = Path.GetDirectoryName(paths[0])!;
        string[] actualNames = Directory.GetFiles(root)
            .Select(path => Path.GetFileName(path) ?? throw new InvalidDataException("A fixture file had no name."))
            .Order(StringComparer.Ordinal).ToArray();
        string[] expectedNames = names.Order(StringComparer.Ordinal).ToArray();
        if (!actualNames.SequenceEqual(expectedNames, StringComparer.Ordinal))
            throw new InvalidDataException("The multi-file picker changed the owned fixture directory entries.");
        for (int index = 0; index < paths.Count; index++)
        {
            byte[] actual = File.ReadAllBytes(paths[index]);
            if (!actual.AsSpan().SequenceEqual(contents[index]))
                throw new InvalidDataException($"The multi-file picker changed the bytes of '{names[index]}'.");
        }
    }

    internal static async Task<GubbTestReceipt> RunAsync(string executable, CancellationToken token,
        bool wayland = false)
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("Gubb.UiPilot.Runner-text-editor-shared-picker-");
        string root = fixture.FullName;
        string samplePath = Path.Combine(root, "sample.txt");
        string copyPath = Path.Combine(root, "copy.txt");
        string marker = Guid.NewGuid().ToString("N");
        string? reachedFinalRefusalMarker = null;
        byte[] sampleBytes = new System.Text.UTF8Encoding(false).GetBytes(ExpectedText);

        try
        {
            await File.WriteAllBytesAsync(samplePath, sampleBytes, token);
            var options = new GubbTestOptions
            {
                Arguments = ["--text-editor-themes", "--shared-picker-proof", "--shared-picker-start-folder", root],
                AllowInitialCaptionClick = !wayland
            };
            try
            {
                _ = await GubbTest.RunAsync(executable,
                    (app, cancellation) => ExercisePickerAsync(app, cancellation, () => reachedFinalRefusalMarker = marker),
                    options, token);
                throw new InvalidOperationException("Typing through a retired file-picker scope unexpectedly succeeded.");
            }
            catch (Exception error) when (GubbTest.GetReceipt(error) is { } receipt)
            {
                if (!IsExpectedStaleScopeRejection(receipt, reachedFinalRefusalMarker == marker,
                    error.Message, wayland)) throw;
                RequireWaylandWindow(receipt, wayland);
                return receipt;
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }

        async Task ExercisePickerAsync(GubbTestApp app, CancellationToken cancellation, Action markFinalRefusal)
        {
            GubbTestWindow window = app.MainWindow;
            GubbTestElement editor = window.ById("text-editor-theme-editor");
            GubbTestElement status = window.ById("text-editor-theme-status");

            GubbTestDialog open = await OpenPickerAsync(window, "text-editor-open-file", "Open file", wayland, cancellation);
            await open.FileRow("sample.txt").ClickAsync(cancellation);
            await open.ByButtonLabel("Open").ClickAsync(cancellation);
            await open.WaitForRetirementAsync(cancellation);
            await status.ExpectTextAsync("Opened sample.txt.", cancellation);
            await RequireEditorTextAsync(editor, ExpectedText, cancellation);

            GubbTestDialog save = await OpenPickerAsync(window, "text-editor-save-as", "Save as", wayland, cancellation);
            GubbTestElement fileName = save.ByFileName();
            await fileName.ClickAsync(cancellation);
            await save.PressChordAsync(GubbTestChord.ControlA, cancellation);
            await fileName.TypeTextAsync("copy.txt", cancellation);
            await save.ByButtonLabel("Save").ClickAsync(cancellation);
            await save.WaitForRetirementAsync(cancellation);
            await status.ExpectTextAsync("Saved copy.txt.", cancellation);
            RequireBytes(copyPath, sampleBytes, "Save As did not write the exact sample bytes");

            await editor.ClickAsync(cancellation);
            await window.PressChordAsync(GubbTestChord.ControlA, cancellation);
            await editor.TypeTextAsync(ReplacementText, cancellation);
            byte[] replacementBytes = new System.Text.UTF8Encoding(false).GetBytes(ReplacementText);
            GubbTestDialog cancelOverwrite = await OpenPickerAsync(window, "text-editor-save-as", "Save as", wayland, cancellation);
            GubbTestElement cancelName = cancelOverwrite.ByFileName();
            await cancelName.ClickAsync(cancellation);
            await cancelOverwrite.PressChordAsync(GubbTestChord.ControlA, cancellation);
            await cancelName.TypeTextAsync("copy.txt", cancellation);
            await cancelOverwrite.ByButtonLabel("Save").ClickAsync(cancellation);
            await cancelOverwrite.OverwriteAction("Cancel").ClickAsync(cancellation);
            RequireBytes(copyPath, sampleBytes, "Cancelling overwrite changed the existing copy bytes");
            await cancelOverwrite.PressAsync(GubbTestKey.Escape, cancellation);
            await cancelOverwrite.WaitForRetirementAsync(cancellation);
            await VerifyOwnerAcceptsKeyboardAsync(window, editor, ReplacementText, cancellation);

            GubbTestDialog replaceOverwrite = await OpenPickerAsync(window, "text-editor-save-as", "Save as", wayland, cancellation);
            GubbTestElement replaceName = replaceOverwrite.ByFileName();
            await replaceName.ClickAsync(cancellation);
            await replaceOverwrite.PressChordAsync(GubbTestChord.ControlA, cancellation);
            await replaceName.TypeTextAsync("copy.txt", cancellation);
            await replaceOverwrite.ByButtonLabel("Save").ClickAsync(cancellation);
            await replaceOverwrite.OverwriteAction("Replace").ClickAsync(cancellation);
            await replaceOverwrite.WaitForRetirementAsync(cancellation);
            await status.ExpectTextAsync("Saved copy.txt.", cancellation);
            RequireBytes(copyPath, replacementBytes, "Replacing the existing copy did not write the exact replacement bytes");

            GubbTestDialog newFolderPicker = await OpenPickerAsync(window, "text-editor-save-as", "Save as", wayland, cancellation);
            GubbTestDialogPartState existingCopy = await newFolderPicker.FileRow("copy.txt").ReadDialogPartStateAsync(cancellation);
            if (!existingCopy.Visible || !existingCopy.Enabled)
                throw new InvalidDataException("The saved copy was not available after the new Save As picker finished navigating.");
            await newFolderPicker.ByButtonLabel("New folder").ClickAsync(cancellation);
            GubbTestDialogPartState createFolder = await newFolderPicker.ByButtonLabel("Create")
                .ReadDialogPartStateAsync(cancellation);
            if (!createFolder.Visible || !createFolder.Enabled)
                throw new InvalidDataException("The New folder row did not expose its Create button after navigation completed.");
            await newFolderPicker.PressAsync(GubbTestKey.Escape, cancellation);
            await newFolderPicker.WaitForRetirementAsync(cancellation);
            RequireFixtureFiles([samplePath, copyPath], ["sample.txt", "copy.txt"], [sampleBytes, replacementBytes]);

            GubbTestDialog cancelledOpen = await OpenPickerAsync(window, "text-editor-open-file", "Open file", wayland, cancellation);
            await cancelledOpen.PressAsync(GubbTestKey.Escape, cancellation);
            await cancelledOpen.WaitForRetirementAsync(cancellation);
            await status.ExpectTextAsync("Open cancelled.", cancellation);
            await VerifyOwnerAcceptsKeyboardAsync(window, editor, ReplacementText, cancellation);
            RequireBytes(samplePath, sampleBytes, "Cancelling Open changed the sample bytes");
            RequireBytes(copyPath, replacementBytes, "Cancelling Open changed the saved copy bytes");

            markFinalRefusal();
            await cancelledOpen.ByFileName().TypeTextAsync("stale.txt", cancellation);
        }
    }

    private static Task<GubbTestDialog> OpenPickerAsync(GubbTestWindow window, string openerId,
        string title, bool wayland, CancellationToken token)
    {
        if (wayland)
            return window.ClickAndWaitForDialogAsync(openerId, GubbTestDialogRole.FilePicker, title, token);

        return OpenAfterClickAsync();

        async Task<GubbTestDialog> OpenAfterClickAsync()
        {
            await window.ById(openerId).ClickAsync(token);
            return await window.WaitForDialogAsync(GubbTestDialogRole.FilePicker, title, token);
        }
    }

    private static bool IsExpectedStaleScopeRejection(GubbTestReceipt receipt, bool reachedFinalRefusal,
        string error, bool wayland)
    {
        GubbTestStep? rejectedInput = receipt.Steps.LastOrDefault();
        return receipt.Outcome == "failed" && receipt.Phase == "script" && reachedFinalRefusal &&
            (!wayland || receipt.Window is { Host: "Wayland", Handle: 0 }) &&
            rejectedInput is { Action: "type text", Locator: "gubb-dialog-file-name", Status: "stale" } &&
            IsKnownStaleError(receipt.Error) && string.Equals(rejectedInput.Error, receipt.Error, StringComparison.Ordinal) &&
            string.Equals(error, receipt.Error, StringComparison.Ordinal) &&
            rejectedInput.AttemptedInputEvents == 0 && rejectedInput.InsertedInputEvents == 0 &&
            receipt.CloseRequested && !receipt.ForcedTermination && receipt.ChildExitCode == 0 &&
            receipt.CleanupErrors.Count == 0;
    }

    private static bool IsKnownStaleError(string? error) =>
        string.Equals(error, PreviousStaleError, StringComparison.Ordinal) ||
        string.Equals(error, CurrentStaleError, StringComparison.Ordinal);

    private static void RequireWaylandWindow(GubbTestReceipt receipt, bool wayland)
    {
        if (wayland && receipt.Window is not { Host: "Wayland", Handle: 0 })
            throw new InvalidOperationException($"Expected an authenticated Wayland picker route; observed host={receipt.Window?.Host ?? "none"}, handle={receipt.Window?.Handle.ToString() ?? "none"}.");
    }

    private static void RequireBytes(string path, byte[] expected, string message)
    {
        byte[] actual = File.ReadAllBytes(path);
        if (!actual.AsSpan().SequenceEqual(expected)) throw new InvalidDataException(message);
    }

    private static async Task RequireEditorTextAsync(GubbTestElement editor, string expected, CancellationToken token)
    {
        GubbTestTextState state = await editor.ReadTextStateAsync(token);
        if (state.Kind != "TextEditor" || state.Text != expected)
            throw new InvalidOperationException("The shared picker editor did not retain the exact expected text.");
    }

    private static async Task VerifyOwnerAcceptsKeyboardAsync(GubbTestWindow window, GubbTestElement editor,
        string expectedText, CancellationToken token)
    {
        // This proves the owner window accepts keyboard input after retirement; it does not assert a specific restored control.
        await window.PressAsync(GubbTestKey.Tab, token);
        await RequireEditorTextAsync(editor, expectedText, token);
    }
}
