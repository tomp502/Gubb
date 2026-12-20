using Gubb.Compilation;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Shortcuts;
using Gubb.Styling;
using Gubb.Themes;
using Gubb.Ui;
using System.Text;

namespace Gubb.Playground;

internal sealed class TextEditorThemesFormSample : IDisposable
{
    private const int MaximumFileBytes = 64 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UiFilePickerFilter[] TextFileFilters =
    [
        new UiFilePickerFilter("Text files", [".txt"]),
        new UiFilePickerFilter("All files", Array.Empty<string>())
    ];
    private readonly UiRoot _root = new();
    private readonly PreparedUi _prepared;
    private readonly TextEditor _editor;
    private readonly Button _themeButton;
    private readonly Button _replaceSelectionButton;
    private readonly Button _pickFilesButton;
    private readonly Button _errorPromptButton;
    private readonly Button _nonblockingPromptButton;
    private readonly Button _confirmationPromptButton;
    private readonly Button _nonblockingConfirmationPromptButton;
    private readonly UiElement _promptExamples;
    private readonly ToggleButton _enabledButton;
    private readonly ToggleButton _colourButton;
    private readonly ToggleButton? _wrapLongLinesButton;
    private readonly Button? _proofBufferButton;
    private readonly Button? _openFileButton;
    private readonly Button? _saveAsButton;
    private readonly Label _status;
    private readonly Label? _startupHighlightingOutcome;
    private readonly (string Name, StyleSheet Sheet)[] _themes;
    private readonly string? _sharedPickerStartFolder;
    private UiWindow? _window;
    private IDisposable? _nonblockingConfirmationShortcut;
    private IDisposable? _blockingConfirmationShortcut;
    private IDisposable? _saveShortcut;
    private IDisposable? _findShortcut;
    private CancellationTokenSource? _fileOperationCancellation;
    private int _themeIndex = 0;
    private long _saveShortcutCount, _findShortcutCount;
    private bool _proofBufferIsLong;
    private long _editorRevision;

    internal UiRoot Root => _root;

    internal TextEditorThemesFormSample(bool verticalScrollBarProof = false, bool sharedPickerProof = false,
        string? sharedPickerStartFolder = null, TextEditorHighlightingPalette? csharpStartupPalette = null)
    {
        _sharedPickerStartFolder = sharedPickerStartFolder;
        PreparedUi? prepared = null;
        try
        {
            _themes = LoadThemes();
            prepared = LoadPreparedApp();
            UiInstance instance = prepared.Instance;
            _editor = Find<TextEditor>("text-editor-theme-editor");
            _themeButton = Find<Button>("text-editor-theme-cycle");
            _replaceSelectionButton = Find<Button>("text-editor-replace-selection");
            _pickFilesButton = Find<Button>("text-editor-pick-files");
            _errorPromptButton = Find<Button>("text-editor-error-prompt");
            _nonblockingPromptButton = Find<Button>("text-editor-nonblocking-prompt");
            _confirmationPromptButton = Find<Button>("text-editor-confirmation-prompt");
            _nonblockingConfirmationPromptButton = Find<Button>("text-editor-nonblocking-confirmation");
            _promptExamples = Find<UiElement>("text-editor-prompt-examples");
            _enabledButton = Find<ToggleButton>("editor-enabled");
            _colourButton = Find<ToggleButton>("editor-local-colours");
            _status = Find<Label>("text-editor-theme-status");

            if (csharpStartupPalette is not null)
            {
                _themeIndex = csharpStartupPalette == TextEditorHighlightingPalette.Light ? 0 : 1;
                _editor.Text = "// startup proof\npublic static class StartupProof\n{\n    public const int Count = 42;\n    public const char Marker = 'x';\n    public const string Label = \"ready\";\n}";
                _status.Text = $"C# startup proof: {csharpStartupPalette}.";
                _startupHighlightingOutcome = new Label { Id = "text-editor-csharp-startup-outcome", Tag = "label", Text = "C# highlighting assignment pending." };
                UiElement authoredRoot = Find<UiElement>("text-editor-theme-root");
                _startupHighlightingOutcome.AddClass("editor-layout");
                _startupHighlightingOutcome.AddClass("editor-status");
                authoredRoot.AddChild(_startupHighlightingOutcome);
            }
            if (verticalScrollBarProof)
            {
                _editor.LocalStyle.Set(StyleProperties.TextEditorCaretColor, new RgbColor(255, 0, 255));
                _wrapLongLinesButton = new ToggleButton("Wrap long lines") { Id = "text-editor-proof-wrap", Tag = "button" };
                _proofBufferButton = new Button("Use short buffer") { Id = "text-editor-proof-buffer", Tag = "button" };
                _proofBufferIsLong = true;
                _editor.Text = CreateLongProofBuffer();
                _editor.ShowVerticalScrollBar = true;
                _editor.ShowHorizontalScrollBar = true;
                AddEditorButtonClasses(_wrapLongLinesButton);
                AddEditorButtonClasses(_proofBufferButton);
                _wrapLongLinesButton.CheckedChanged += (_, _) =>
                {
                    _editor.WordWrap = _wrapLongLinesButton.IsChecked;
                    _status.Text = _wrapLongLinesButton.IsChecked ? "Long-line wrapping enabled." : "Long-line wrapping disabled.";
                };
                _proofBufferButton.Click += (_, _) => ToggleProofBuffer();
                _promptExamples.InsertChild(0, _wrapLongLinesButton);
                _promptExamples.InsertChild(1, _proofBufferButton);
            }
            if (sharedPickerProof)
            {
                _openFileButton = new Button("Open text file") { Id = "text-editor-open-file", Tag = "button" };
                _saveAsButton = new Button("Save As") { Id = "text-editor-save-as", Tag = "button" };
                AddEditorButtonClasses(_openFileButton);
                AddEditorButtonClasses(_saveAsButton);
                _promptExamples.AddChild(_openFileButton);
                _promptExamples.AddChild(_saveAsButton);
                _openFileButton.Click += (_, _) => StartFileOperation(UiFilePickerMode.Open);
                _saveAsButton.Click += (_, _) => StartFileOperation(UiFilePickerMode.SaveAs);
            }
            _themeButton.Click += (_, _) => SelectNextTheme();
            _replaceSelectionButton.Click += (_, _) => ReplaceSelectedText();
            _pickFilesButton.Click += (_, _) => StartMultipleFileOperation();
            _errorPromptButton.Click += (_, _) => ShowErrorPrompt();
            _nonblockingPromptButton.Click += (_, _) => ShowNonblockingPrompt();
            _confirmationPromptButton.Click += (_, _) => ShowConfirmationPrompt();
            _nonblockingConfirmationPromptButton.Click += (_, _) => ShowNonblockingConfirmationPrompt();
            _editor.TextChanged += (_, _) => { unchecked { _editorRevision++; } };
            _enabledButton.CheckedChanged += (_, _) => ToggleEnabled();
            _colourButton.CheckedChanged += (_, _) => ToggleColours();
            _root.SetStyleSheets([prepared.StyleSheet]);
            _root.SetThemeStyleSheets([_themes[_themeIndex].Sheet]);
            _root.AddChild(instance);
            if (csharpStartupPalette is { } palette)
            {
                _editor.Highlighting = TextEditorHighlighting.FollowTheme(TextEditorLanguage.CSharp);
                _startupHighlightingOutcome!.Text = _editor.HighlightingDiagnostic is { } diagnostic
                    ? $"C# first assignment: {palette}; diagnostic: {diagnostic}"
                    : $"C# first assignment: {palette}; diagnostic: none";
            }
            else LoadHighlighting();
            _prepared = prepared;
            prepared = null;

            T Find<T>(string id) where T : UiElement => instance.Find<T>(id)
                ?? throw new InvalidDataException($"The authored TextEditor themes control '{id}' is missing or has the wrong type.");
        }
        catch (Exception failure)
        {
            var cleanupFailures = new List<Exception>();
            void TryCleanup(Action cleanup)
            {
                try { cleanup(); }
                catch (Exception cleanupFailure) { cleanupFailures.Add(cleanupFailure); }
            }

            TryCleanup(() =>
            {
                if (!_root.IsDisposed) _root.Dispose();
            });
            if (prepared is not null) TryCleanup(prepared.Dispose);
            if (cleanupFailures.Count != 0)
            {
                cleanupFailures.Insert(0, failure);
                throw new AggregateException("The TextEditor themes sample failed to construct and cleanup also failed.", cleanupFailures);
            }
            throw;
        }
    }

    internal void SelectNextTheme()
    {
        _themeIndex = (_themeIndex + 1) % _themes.Length;
        _root.SetThemeStyleSheets([_themes[_themeIndex].Sheet]);
        _status.Text = $"Theme: {_themes[_themeIndex].Name}. Editor text and selection are retained; local colours {(_colourButton.IsChecked ? "set" : "clear")}.";
    }

    internal void AttachWindow(UiWindow window)
    {
        _window = window;
        try
        {
            _nonblockingConfirmationShortcut = Hotkeys.Register(window, new KeyChord(Hotkey.F8),
                () => PostConfirmation(ShowNonblockingConfirmationPrompt));
            _blockingConfirmationShortcut = Hotkeys.Register(window, new KeyChord(Hotkey.F8, KeyModifiers.Shift),
                () => PostConfirmation(ShowConfirmationPrompt));
            _saveShortcut = Hotkeys.Register(window, new KeyChord(Hotkey.S, KeyModifiers.Control),
                () => RecordEditorShortcut(save: true));
            _findShortcut = Hotkeys.Register(window, new KeyChord(Hotkey.F, KeyModifiers.Control),
                () => RecordEditorShortcut(save: false));
            window.Closing += OnWindowClosing;
            window.Closed += OnWindowClosed;
        }
        catch
        {
            DetachWindow();
            throw;
        }

        void PostConfirmation(Action showPrompt)
        {
            if (!window.Posts.TryPost(showPrompt))
                _status.Text = "The deferred confirmation could not be posted.";
        }
    }

    public void Dispose()
    {
        DetachWindow();
        Exception? failure = null;
        try { _root.Dispose(); }
        catch (Exception error)
        {
            if (!_root.IsDisposed) throw;
            failure = error;
        }
        try { _prepared.Dispose(); }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private void OnWindowClosed(object? sender, EventArgs args) => DetachWindow();

    private void OnWindowClosing(object? sender, EventArgs args) => CancelFileOperation();

    private void DetachWindow()
    {
        if (_window is not { } window) return;
        window.Closing -= OnWindowClosing;
        window.Closed -= OnWindowClosed;
        CancelFileOperation();
        _nonblockingConfirmationShortcut?.Dispose();
        _nonblockingConfirmationShortcut = null;
        _blockingConfirmationShortcut?.Dispose();
        _blockingConfirmationShortcut = null;
        _saveShortcut?.Dispose();
        _saveShortcut = null;
        _findShortcut?.Dispose();
        _findShortcut = null;
        _window = null;
    }

    private void RecordEditorShortcut(bool save)
    {
        if (save) _saveShortcutCount++;
        else _findShortcutCount++;
        _status.Text = $"Save requests {_saveShortcutCount} · Find requests {_findShortcutCount}.";
    }

    private void StartFileOperation(UiFilePickerMode mode)
    {
        if (_window is not { State: UiWindowState.Open } window || _fileOperationCancellation is not null) return;
        byte[]? saveSnapshot = null;
        if (mode == UiFilePickerMode.SaveAs)
        {
            try
            {
                string currentText = _editor.Text;
                if (currentText.Length > MaximumFileBytes)
                {
                    _status.Text = $"Save failed: text exceeds the {MaximumFileBytes / 1024} KiB limit.";
                    return;
                }
                saveSnapshot = StrictUtf8.GetBytes(currentText);
                if (saveSnapshot.Length > MaximumFileBytes)
                {
                    _status.Text = $"Save failed: text exceeds the {MaximumFileBytes / 1024} KiB limit.";
                    return;
                }
            }
            catch (EncoderFallbackException error)
            {
                _status.Text = $"Save failed: text is not valid UTF-8 ({error.Message}).";
                return;
            }
        }

        var cancellation = new CancellationTokenSource();
        _fileOperationCancellation = cancellation;
        long editorRevision = _editorRevision;
        SetFileOperationButtonsEnabled(false);
        _status.Text = mode == UiFilePickerMode.Open ? "Choose a text file to open…" : "Choose where to save the text…";
        _ = RunFileOperationAsync(window, cancellation, mode, saveSnapshot, editorRevision);
    }

    private async Task RunFileOperationAsync(UiWindow window, CancellationTokenSource cancellation,
        UiFilePickerMode mode, byte[]? saveSnapshot, long editorRevision)
    {
        CancellationToken token = cancellation.Token;
        UiPostHandle posts = window.Posts;
        try
        {
            var options = new UiFilePickerOptions(mode, startingDirectory: _sharedPickerStartFolder,
                suggestedFileName: mode == UiFilePickerMode.SaveAs ? "notes.txt" : null,
                filters: TextFileFilters);
            UiFilePickerResult result = await window.PickFileAsync(options, token).ConfigureAwait(false);
            if (result.Status != UiFilePickerStatus.Selected || result.Path is null)
            {
                string status = result.Status switch
                {
                    UiFilePickerStatus.Cancelled => mode == UiFilePickerMode.Open ? "Open cancelled." : "Save cancelled.",
                    UiFilePickerStatus.Busy => "File operation unavailable: the window is busy.",
                    UiFilePickerStatus.Unsupported => $"File operation unavailable: {result.Detail ?? "the picker is unsupported."}",
                    _ => $"File picker failed: {result.Detail ?? "no further detail was provided."}"
                };
                posts.TryPost(() => CompleteFileOperation(window, cancellation, status));
                return;
            }

            if (mode == UiFilePickerMode.Open)
            {
                string text = await Task.Run(() => ReadTextFile(result.Path, token), token).ConfigureAwait(false);
                posts.TryPost(() => CompleteFileOperation(window, cancellation, $"Opened {Path.GetFileName(result.Path)}.", text, editorRevision));
            }
            else
            {
                byte[] bytes = saveSnapshot ?? throw new InvalidOperationException("The Save As snapshot is missing.");
                await Task.Run(() => WriteTextFile(result.Path, bytes, result.OverwriteConfirmed, token), token).ConfigureAwait(false);
                posts.TryPost(() => CompleteFileOperation(window, cancellation,
                    $"Saved {Path.GetFileName(result.Path)}.", expectedEditorRevision: editorRevision));
            }
        }
        catch (OperationCanceledException)
        {
            posts.TryPost(() => CompleteFileOperation(window, cancellation,
                mode == UiFilePickerMode.Open ? "Open cancelled." : "Save cancelled."));
        }
        catch (Exception error)
        {
            string status = $"{(mode == UiFilePickerMode.Open ? "Open" : "Save")} failed: {error.Message}";
            posts.TryPost(() => CompleteFileOperation(window, cancellation, status));
        }
    }

    private void StartMultipleFileOperation()
    {
        if (_window is not { State: UiWindowState.Open } window || _fileOperationCancellation is not null) return;
        var cancellation = new CancellationTokenSource();
        _fileOperationCancellation = cancellation;
        SetFileOperationButtonsEnabled(false);
        _status.Text = "Choose one or more files…";
        _ = RunMultipleFileOperationAsync(window, cancellation);
    }

    private async Task RunMultipleFileOperationAsync(UiWindow window, CancellationTokenSource cancellation)
    {
        CancellationToken token = cancellation.Token;
        UiPostHandle posts = window.Posts;
        try
        {
            var options = new UiFilePickerOptions(UiFilePickerMode.Open,
                startingDirectory: _sharedPickerStartFolder, filters: TextFileFilters);
            UiFilePickerMultipleResult result = await window.PickFilesAsync(options, token).ConfigureAwait(false);
            string status = result.Status switch
            {
                UiFilePickerStatus.Selected => $"Selected {result.Paths.Count} files.",
                UiFilePickerStatus.Cancelled => "File selection cancelled.",
                UiFilePickerStatus.Busy => "File selection unavailable: the window is busy.",
                UiFilePickerStatus.Unsupported => $"File selection unavailable: {result.Detail ?? "the picker is unsupported."}",
                _ => $"File selection failed: {result.Detail ?? "no further detail was provided."}"
            };
            posts.TryPost(() => CompleteFileOperation(window, cancellation, status));
        }
        catch (OperationCanceledException)
        {
            posts.TryPost(() => CompleteFileOperation(window, cancellation, "File selection cancelled."));
        }
        catch (Exception error)
        {
            posts.TryPost(() => CompleteFileOperation(window, cancellation, $"File selection failed: {error.Message}"));
        }
    }

    private void CompleteFileOperation(UiWindow window, CancellationTokenSource cancellation, string status,
        string? loadedText = null, long? expectedEditorRevision = null)
    {
        if (!ReferenceEquals(_window, window) || !ReferenceEquals(_fileOperationCancellation, cancellation) ||
            window.State != UiWindowState.Open) return;
        if (loadedText is not null)
        {
            if (expectedEditorRevision != _editorRevision)
                status = "Open discarded: editor text changed while the file was being read.";
            else
            {
                try { _editor.ResetDocument(loadedText); }
                catch (Exception error) { status = $"Open failed: {error.Message}"; }
            }
        }
        else if (expectedEditorRevision is long savedRevision && savedRevision != _editorRevision)
        {
            status += " The text was edited after saving started.";
        }
        _fileOperationCancellation = null;
        cancellation.Dispose();
        SetFileOperationButtonsEnabled(true);
        _status.Text = status;
    }

    private void CancelFileOperation()
    {
        CancellationTokenSource? cancellation = _fileOperationCancellation;
        _fileOperationCancellation = null;
        if (cancellation is null) return;
        try { cancellation.Cancel(); }
        finally { cancellation.Dispose(); }
    }

    private void SetFileOperationButtonsEnabled(bool enabled)
    {
        _pickFilesButton.IsEnabled = enabled;
        if (_openFileButton is not null) _openFileButton.IsEnabled = enabled;
        if (_saveAsButton is not null) _saveAsButton.IsEnabled = enabled;
    }

    private static string ReadTextFile(string path, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, FileOptions.SequentialScan);
        if (stream.Length > MaximumFileBytes) throw new IOException($"The file exceeds the {MaximumFileBytes / 1024} KiB limit.");
        byte[] bytes = new byte[MaximumFileBytes + 1];
        int total = 0;
        while (total < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            int read = stream.Read(bytes, total, bytes.Length - total);
            if (read == 0) break;
            total += read;
        }
        if (total > MaximumFileBytes) throw new IOException($"The file exceeds the {MaximumFileBytes / 1024} KiB limit.");
        return StrictUtf8.GetString(bytes, 0, total);
    }

    private static void WriteTextFile(string destination, byte[] contents, bool overwriteConfirmed, CancellationToken token)
    {
        string directory = Path.GetDirectoryName(destination)
            ?? throw new IOException("The selected destination has no parent directory.");
        string temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        bool ownsTemporary = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                8192, FileOptions.SequentialScan))
            {
                ownsTemporary = true;
                token.ThrowIfCancellationRequested();
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwriteConfirmed);
            ownsTemporary = false;
        }
        finally
        {
            try { if (ownsTemporary) File.Delete(temporary); }
            catch { }
        }
    }

    private void ReplaceSelectedText()
    {
        int start = _editor.SelectionStart;
        int length = _editor.SelectionLength;
        _editor.Select(start, length);
        _editor.ReplaceSelection("Sample");
        _status.Text = length == 0
            ? "Requested insertion at the editor caret through the selection API."
            : "Requested replacement of the current editor selection through the selection API.";
    }

    private void ToggleProofBuffer()
    {
        if (_proofBufferButton is null) return;
        _proofBufferIsLong = !_proofBufferIsLong;
        _editor.ResetDocument(_proofBufferIsLong
            ? CreateLongProofBuffer()
            : "Short buffer.");
        _proofBufferButton.Caption = _proofBufferIsLong ? "Use short buffer" : "Use long buffer";
        _status.Text = _proofBufferIsLong ? "Long proof buffer loaded." : "Short proof buffer loaded.";
    }

    private static void AddEditorButtonClasses(UiElement element)
    {
        element.AddClass("editor-layout");
        element.AddClass("editor-button");
    }

    private static string CreateLongProofBuffer()
    {
        var lines = new string[48];
        lines[0] = "This deliberately long unwrapped line keeps extending beyond the editor viewport so horizontal scrolling can be inspected while the vertical scrollbar remains available. " +
            "The tail of this line should be reachable without wrapping when the toggle is clear.";
        for (int index = 1; index < lines.Length; index++)
            lines[index] = $"Proof line {index + 1:D2}: vertical range remains available while the editor content continues below the viewport.";
        return string.Join('\n', lines);
    }

    private void ShowErrorPrompt()
    {
        if (_window?.TryShowPrompt(new UiPromptOptions("The requested operation could not be completed.",
            [new UiPromptAction("ok", "OK")], "ok"), id => _status.Text = $"Error prompt action: {id}.") != UiPromptStartResult.Started)
            _status.Text = "The error prompt could not be started.";
    }

    private void ShowNonblockingPrompt()
    {
        if (_window?.TryShowPrompt(new UiPromptOptions("This prompt leaves the editor and other controls available.",
            [new UiPromptAction("dismiss", "Dismiss")], "dismiss", blockOwnerInput: false),
            id => _status.Text = $"Nonblocking prompt action: {id}.") != UiPromptStartResult.Started)
            _status.Text = "The nonblocking prompt could not be started.";
    }

    private void ShowConfirmationPrompt()
    {
        ShowConfirmationPrompt(blockOwnerInput: true);
    }

    private void ShowNonblockingConfirmationPrompt() => ShowConfirmationPrompt(blockOwnerInput: false);

    private void ShowConfirmationPrompt(bool blockOwnerInput)
    {
        if (_window?.TryShowPrompt(new UiPromptOptions("Apply the requested changes?",
            [new UiPromptAction("cancel", "Cancel"), new UiPromptAction("apply", "Apply")], "cancel",
            blockOwnerInput), id => _status.Text = $"Confirmation result: {id}.") != UiPromptStartResult.Started)
            _status.Text = "The confirmation prompt could not be started.";
    }

    private void ToggleEnabled()
    {
        _editor.IsEnabled = _enabledButton.IsChecked;
        _status.Text = _enabledButton.IsChecked ? "Editor enabled." : "Editor disabled.";
    }

    private void ToggleColours()
    {
        if (_colourButton.IsChecked)
        {
            _editor.LocalStyle.Set(StyleProperties.Color, new RgbColor(31, 41, 55));
            _editor.LocalStyle.Set(StyleProperties.BackgroundColor, new RgbaColor(255, 250, 224, byte.MaxValue));
            _editor.LocalStyle.Set(StyleProperties.TextEditorFrameColor, new RgbColor(105, 72, 24));
            _editor.LocalStyle.Set(StyleProperties.TextEditorFocusFrameColor, new RgbColor(153, 91, 12));
            _editor.LocalStyle.Set(StyleProperties.TextEditorSelectionBackgroundColor, new RgbColor(233, 193, 102));
            _status.Text = "Local colours set: foreground, surface, frame and selection ink remain readable.";
        }
        else
        {
            _editor.LocalStyle.Clear(StyleProperties.Color);
            _editor.LocalStyle.Clear(StyleProperties.BackgroundColor);
            _editor.LocalStyle.Clear(StyleProperties.TextEditorFrameColor);
            _editor.LocalStyle.Clear(StyleProperties.TextEditorFocusFrameColor);
            _editor.LocalStyle.Clear(StyleProperties.TextEditorSelectionBackgroundColor);
            _status.Text = "Local colours cleared; the selected theme is visible.";
        }
    }

    private void LoadHighlighting()
    {
        try
        {
            string directory = Path.Combine(AppContext.BaseDirectory, "TextEditorThemes");
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            string language = File.ReadAllText(Path.Combine(directory, "sample-language.json"), utf8);
            string style = File.ReadAllText(Path.Combine(directory, "sample-style.json"), utf8);
            TextEditorHighlighting highlighting = TextEditorHighlighting.Parse(language, style);
            _editor.Highlighting = highlighting;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or FormatException or DecoderFallbackException)
        {
            _status.Text = $"Syntax colours not loaded: {failure.Message}";
        }
    }

    private static PreparedUi LoadPreparedApp()
    {
        const string resourceName = "Gubb.Playground.TextEditorThemes.TextEditorThemes.gubb";
        using var stream = typeof(TextEditorThemesFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The authored TextEditor themes resource '{resourceName}' is missing.");
        var description = CompiledUiCodec.Read(stream);
        return CompiledUiLoader.Prepare(description, registry: CompiledUiRegistry.CreateDefault());
    }

    private static (string Name, StyleSheet Sheet)[] LoadThemes()
    {
        const string resourceName = "Gubb.Playground.TextEditorThemes.CustomEditor.gubb";
        using var stream = typeof(TextEditorThemesFormSample).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The editor theme resource '{resourceName}' is missing.");
        var description = CompiledUiCodec.Read(stream);
        var registry = CompiledUiRegistry.CreateDefault();
        var custom = CompiledUiLoader.LoadStyleSheet(description, registry);
        return
        [
                ("Gubb Light", SuppliedThemes.GubbLight),
                ("Gubb Dark", SuppliedThemes.GubbDark),
                ("Custom editor", custom),
                ("Windows XP Blue", SuppliedThemes.WindowsXpBlue),
                ("Windows 7", SuppliedThemes.Windows7)
        ];
    }
}
