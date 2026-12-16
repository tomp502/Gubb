using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private FilePickerRequest? _filePickerRequest;

    /// <summary>Opens a Gubb-drawn file picker owned by this window.</summary>
    public ValueTask<UiFilePickerResult> PickFileAsync(UiFilePickerOptions options,
        CancellationToken cancellationToken = default)
    {
        FilePickerRequest? request = StartFilePicker(options, multipleSelection: false, cancellationToken, out UiFilePickerResult immediate);
        return request is null ? ValueTask.FromResult(immediate) : request.SingleValueTask;
    }

    /// <summary>Opens a Gubb-drawn picker that returns several files from its current directory.</summary>
    /// <param name="options">Open-mode picker options.</param>
    /// <param name="cancellationToken">Cancels this picker operation.</param>
    /// <remarks>The Gubb picker selects files from its current directory. It returns at most 512 distinct paths.
    /// Native providers currently return <see cref="UiFilePickerStatus.Unsupported"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> does not request Open mode.</exception>
    public ValueTask<UiFilePickerMultipleResult> PickFilesAsync(UiFilePickerOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Mode != UiFilePickerMode.Open)
            throw new ArgumentException("Selecting several files is supported only in Open mode.", nameof(options));
        FilePickerRequest? request = StartFilePicker(options, multipleSelection: true, cancellationToken, out UiFilePickerResult immediate);
        return request is null
            ? ValueTask.FromResult(UiFilePickerMultipleResult.FromSingle(immediate))
            : request.MultipleValueTask;
    }

    private FilePickerRequest? StartFilePicker(UiFilePickerOptions options, bool multipleSelection,
        CancellationToken cancellationToken, out UiFilePickerResult immediate)
    {
        ArgumentNullException.ThrowIfNull(options);
        Verify();
        if (_state != UiWindowState.Open || _context.IsRetained || cancellationToken.IsCancellationRequested)
        {
            immediate = UiFilePickerResult.Create(UiFilePickerStatus.Cancelled);
            return null;
        }
        if (options.Provider == UiFilePickerProvider.Native)
        {
            immediate = UiFilePickerResult.Create(UiFilePickerStatus.Unsupported, "Native file pickers are not available yet.");
            return null;
        }
        if (_filePickerRequest is not null || _ownerModalReservation is not null || _prompt is not null ||
            _nativeClosing is not null || _interactionsStopped)
        {
            immediate = UiFilePickerResult.Create(UiFilePickerStatus.Busy);
            return null;
        }
        if (_geometry is null || _coordinator is null || _renderSession is null)
        {
            immediate = UiFilePickerResult.Create(UiFilePickerStatus.Unsupported);
            return null;
        }
        try { ValidateOwnerModalFrame(UiFrameMode.GubbDrawn); }
        catch (NotSupportedException error)
        {
            immediate = UiFilePickerResult.Create(UiFilePickerStatus.Unsupported, error.Message);
            return null;
        }

        using var operation = EnterOperation();
        if (_state != UiWindowState.Open || _context.IsRetained)
        {
            immediate = UiFilePickerResult.Create(UiFilePickerStatus.Cancelled);
            return null;
        }
        var request = new FilePickerRequest(this, options, _posts ?? throw new InvalidOperationException("The window is not open."), cancellationToken, multipleSelection);
        immediate = UiFilePickerResult.Create(UiFilePickerStatus.Cancelled);
        _filePickerRequest = request;
        request.Starting = true;
        request.RegisterCancellation();
        if (request.IsTerminal) return request;
        if (request.CancellationPending || cancellationToken.IsCancellationRequested)
        {
            request.Starting = false;
            FinishFilePickerStart(request, UiFilePickerStatus.Cancelled, null);
            return request;
        }

        try
        {
            (string? rememberedFolder, long rememberedRevision) = _context.CaptureLastFilePickerFolder();
            var browser = new UiFilePickerBrowser(options.Mode, options.Mode == UiFilePickerMode.Open ? "Open" : "Save",
                options.StartingDirectory, rememberedFolder,
                path => _context.ClearLastFilePickerFolder(path, rememberedRevision), options.SuggestedFileName,
                options.Filters.Select(filter => new FilePickerBrowserFilter(filter.Label, filter.Extensions)).ToArray(),
                current =>
                {
                    if (multipleSelection) BeginMultipleFilePickerValidation(request, current);
                    else BeginFilePickerValidation(request, current);
                },
                (current, pickerChild) => IsCurrentFilePicker(request, current) && ReferenceEquals(request.Child, pickerChild),
                () => request.ValidationPending, multipleSelection: multipleSelection);
            request.Browser = browser;
            request.BrowserRevisionChanged = () => OnFilePickerSelectionRevisionChanged(request, browser);
            browser.SelectionRevisionChanged += request.BrowserRevisionChanged;
            browser.Content.Root.SetStyleSheets(options.AuthorStyleSheets);
            browser.Content.Root.SetOwnerInheritedThemeStyleSheets(Content.Root.ThemeStyleSheets);
            UiWindow? child = TryOpenOwnerModalChild(browser.Content,
                new UiWindowOptions(options.Mode == UiFilePickerMode.Open ? "Open file" : "Save as", 760, 590)
                { MinimumContentWidth = 560, MinimumContentHeight = 540 },
                OwnerModalTestingRole.FilePicker,
                (retired, retirement) => OnFilePickerChildRetired(request, retired, retirement));
            if (child is null)
            {
                request.Starting = false;
                if (_context.IsRetained)
                {
                    ReleaseFilePickerBrowser(request, dispose: false);
                    FinishFilePickerStart(request, UiFilePickerStatus.Failed,
                        "The UI host retained resources after a native failure.");
                }
                else
                {
                    ReleaseFilePickerBrowser(request, dispose: true);
                    request.Browser = null;
                    UiFilePickerStatus status = cancellationToken.IsCancellationRequested || _state != UiWindowState.Open
                        ? UiFilePickerStatus.Cancelled
                        : _ownerModalReservation is not null ? UiFilePickerStatus.Busy : UiFilePickerStatus.Failed;
                    FinishFilePickerStart(request, status,
                        status == UiFilePickerStatus.Failed ? "The file picker could not be opened." : null);
                }
                return request;
            }
            request.Child = child;
            request.ChildNativeWindow = child._native;
            request.ChildPosts = child._posts ?? request.OwnerPosts;
            request.Started = true;
            IUiNativeFileIconSource? iconSource = _rendering.Factory.SupportsRasterImages
                ? child._native as IUiNativeFileIconSource : null;
            browser.Attach(child, iconSource, request.OwnerPosts);
            request.Starting = false;
            if (cancellationToken.IsCancellationRequested || request.CancellationPending)
                CancelFilePicker(request);
        }
        catch (Exception error)
        {
            request.Starting = false;
            if (_context.IsRetained)
            {
                ReleaseFilePickerBrowser(request, dispose: false);
                request.Browser?.StopBrowsing();
                FinishFilePickerStart(request, UiFilePickerStatus.Failed,
                    "The UI host retained resources after a native failure.");
            }
            else if (request.Child is { State: UiWindowState.Open } child)
            {
                request.SetPendingResult(cancellationToken.IsCancellationRequested || _state != UiWindowState.Open
                    ? UiFilePickerResult.Create(UiFilePickerStatus.Cancelled)
                    : UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message));
                try { child.RequestClose(); }
                catch { request.Browser?.ShowError($"The chooser could not close: {error.Message}"); }
            }
            else
            {
                ReleaseFilePickerBrowser(request, dispose: true);
                request.Browser = null;
                FinishFilePickerStart(request,
                    cancellationToken.IsCancellationRequested || _state != UiWindowState.Open
                        ? UiFilePickerStatus.Cancelled : UiFilePickerStatus.Failed,
                    cancellationToken.IsCancellationRequested || _state != UiWindowState.Open ? null : error.Message);
            }
        }
        return request;
    }

    private void BeginFilePickerValidation(FilePickerRequest request, UiFilePickerBrowser browser)
    {
        ClearDroppedFilePickerValidation(request);
        if (request.CancellationToken.IsCancellationRequested)
        {
            CancelFilePicker(request);
            return;
        }
        if (!IsCurrentFilePicker(request, browser) || request.ValidationPending) return;
        string? directory = browser.DirectoryPath;
        string fileName = browser.FileName;
        long revision = browser.SelectionRevision;
        if (directory is null || string.IsNullOrEmpty(fileName))
        {
            browser.ShowError(directory is null ? "Choose a folder." : "Enter a file name.");
            return;
        }

        BeginFilePickerCheck(request, browser, directory, fileName, revision, confirmedStamp: null);
    }

    private void BeginMultipleFilePickerValidation(FilePickerRequest request, UiFilePickerBrowser browser)
    {
        ClearDroppedFilePickerValidation(request);
        if (request.CancellationToken.IsCancellationRequested)
        {
            CancelFilePicker(request);
            return;
        }
        if (!request.MultipleSelection || !IsCurrentFilePicker(request, browser) || request.ValidationPending) return;
        UiFileBrowserSelectionSnapshot? snapshot = browser.CaptureMultipleSelectionSnapshot();
        if (snapshot is null) return;
        FilePickerDirectoryEntry[] candidates = snapshot.SelectedEntries.Where(entry => !entry.IsDirectory)
            .DistinctBy(entry => entry.FullPath, OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        if (candidates.Length == 0)
        {
            browser.ShowError("Select one or more files.");
            return;
        }
        if (candidates.Length > 512)
        {
            browser.ShowError("Select no more than 512 files at once.");
            return;
        }
        request.ValidationPending = true;
        request.ValidationRevision = browser.SelectionRevision;
        request.ValidationGeneration = unchecked(request.ValidationGeneration + 1);
        long generation = request.ValidationGeneration;
        CancellationTokenSource cancellation = new();
        request.ValidationCancellation?.Cancel();
        request.ValidationCancellation?.Dispose();
        request.ValidationCancellation = cancellation;
        _ = CheckMultipleFilePickerSelectionAsync(request, browser, snapshot, candidates, generation, cancellation);
    }

    private async Task CheckMultipleFilePickerSelectionAsync(FilePickerRequest request, UiFilePickerBrowser browser,
        UiFileBrowserSelectionSnapshot snapshot, FilePickerDirectoryEntry[] candidates, long generation,
        CancellationTokenSource cancellation)
    {
        FilePickerCheckResult[] checks;
        try
        {
            checks = await Task.Run(() =>
            {
                var results = new FilePickerCheckResult[candidates.Length];
                for (int index = 0; index < candidates.Length; index++)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    results[index] = FilePickerSelection.Check(snapshot.Directory, candidates[index].Name,
                        UiFilePickerMode.Open);
                }
                return results;
            }, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error)
        {
            checks = [FilePickerCheckResult.Invalid(error.Message)];
        }

        void Deliver()
        {
            if (generation != request.ValidationGeneration ||
                !ReferenceEquals(request.ValidationCancellation, cancellation)) return;
            request.ValidationCancellation = null;
            cancellation.Dispose();
            request.ValidationPending = false;
            if (request.CancellationToken.IsCancellationRequested)
            {
                CancelFilePicker(request);
                return;
            }
            if (cancellation.IsCancellationRequested || !IsCurrentFilePicker(request, browser) ||
                !browser.IsCurrentMultipleSelectionSnapshot(snapshot)) return;

            string? pathComparerMismatch = null;
            for (int index = 0; index < checks.Length; index++)
            {
                FilePickerCheckResult check = checks[index];
                if (check.Status != UiFilePickerStatus.Selected || check.Path is null)
                {
                    browser.ShowError(check.Error ?? "A selected file could not be checked.");
                    return;
                }
                if (!string.Equals(check.Path, candidates[index].FullPath,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    pathComparerMismatch ??= "A selected file changed while it was being checked.";
            }
            if (pathComparerMismatch is not null)
            {
                browser.ShowError(pathComparerMismatch);
                return;
            }
            CompleteFilePickerSelection(request, checks.Select(check => check.Path!).ToArray());
        }

        if (!request.ChildPosts.TryPost(Deliver) && !request.OwnerPosts.TryPost(Deliver))
            Volatile.Write(ref request.DroppedValidationGeneration, generation);
    }

    private void OnFilePickerSelectionRevisionChanged(FilePickerRequest request, UiFilePickerBrowser browser)
    {
        if (!ReferenceEquals(_filePickerRequest, request) || !ReferenceEquals(request.Browser, browser) || request.IsTerminal) return;
        if (request.ValidationPending && request.ValidationRevision != browser.SelectionRevision)
            CancelFilePickerValidation(request);
        if (request.CancellationToken.IsCancellationRequested) CancelFilePicker(request);
    }

    private void ReleaseFilePickerBrowser(FilePickerRequest request, bool dispose)
    {
        UiFilePickerBrowser? browser = request.Browser;
        if (browser is null) return;
        if (request.BrowserRevisionChanged is { } changed) browser.SelectionRevisionChanged -= changed;
        request.BrowserRevisionChanged = null;
        if (dispose) browser.Dispose();
        else browser.StopBrowsing();
    }

    private void BeginFilePickerCheck(FilePickerRequest request, UiFilePickerBrowser browser,
        string directory, string fileName, long revision, FilePickerMetadataStamp? confirmedStamp)
    {
        if (request.CancellationToken.IsCancellationRequested)
        {
            CancelFilePicker(request);
            return;
        }
        if (!IsCurrentFilePicker(request, browser) || request.ValidationPending) return;
        request.ValidationPending = true;
        request.ValidationRevision = revision;
        request.ValidationGeneration = unchecked(request.ValidationGeneration + 1);
        long generation = request.ValidationGeneration;
        CancellationTokenSource cancellation = new();
        request.ValidationCancellation?.Cancel();
        request.ValidationCancellation?.Dispose();
        request.ValidationCancellation = cancellation;
        _ = CheckFilePickerSelectionAsync(request, browser, directory, fileName, revision,
            confirmedStamp, generation, cancellation);
    }

    private async Task CheckFilePickerSelectionAsync(FilePickerRequest request, UiFilePickerBrowser browser,
        string directory, string fileName, long revision, FilePickerMetadataStamp? confirmedStamp,
        long generation, CancellationTokenSource cancellation)
    {
        FilePickerCheckResult result;
        try
        {
            result = await Task.Run(() => FilePickerSelection.Check(directory, fileName, request.Options.Mode), cancellation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error)
        {
            result = FilePickerCheckResult.Invalid(error.Message);
        }

        void Deliver()
        {
            if (generation != request.ValidationGeneration ||
                !ReferenceEquals(request.ValidationCancellation, cancellation)) return;
            request.ValidationCancellation = null;
            cancellation.Dispose();
            request.ValidationPending = false;
            if (request.CancellationToken.IsCancellationRequested)
            {
                CancelFilePicker(request);
                return;
            }
            if (cancellation.IsCancellationRequested || !IsCurrentFilePicker(request, browser) ||
                browser.SelectionRevision != revision || !string.Equals(browser.DirectoryPath, directory, StringComparison.Ordinal) ||
                !string.Equals(browser.FileName, fileName, StringComparison.Ordinal)) return;
            HandleFilePickerCheck(request, browser, directory, fileName, revision, result, confirmedStamp);
        }

        if (!request.ChildPosts.TryPost(Deliver) && !request.OwnerPosts.TryPost(Deliver))
            Volatile.Write(ref request.DroppedValidationGeneration, generation);
    }

    private void ClearDroppedFilePickerValidation(FilePickerRequest request)
    {
        long generation = Interlocked.Exchange(ref request.DroppedValidationGeneration, 0);
        if (generation == 0 || generation != request.ValidationGeneration ||
            request.ValidationCancellation is not { } cancellation) return;
        request.ValidationCancellation = null;
        request.ValidationPending = false;
        cancellation.Dispose();
    }

    private void HandleFilePickerCheck(FilePickerRequest request, UiFilePickerBrowser browser,
        string directory, string fileName, long revision, FilePickerCheckResult check,
        FilePickerMetadataStamp? confirmedStamp)
    {
        if (!IsCurrentFilePicker(request, browser) || browser.SelectionRevision != revision) return;
        if (check.Status != UiFilePickerStatus.Selected || check.Path is null)
        {
            browser.ShowError(check.Error ?? "The selected file could not be checked.");
            return;
        }

        if (request.Options.Mode == UiFilePickerMode.SaveAs && check.ExistingFile is { } stamp)
        {
            if (confirmedStamp != stamp)
            {
                ShowFilePickerOverwritePrompt(request, browser, directory, fileName, revision, stamp);
                return;
            }
            CompleteFilePickerSelection(request, check.Path, overwriteConfirmed: true);
            return;
        }

        CompleteFilePickerSelection(request, check.Path, overwriteConfirmed: false);
    }

    private void ShowFilePickerOverwritePrompt(FilePickerRequest request, UiFilePickerBrowser browser,
        string directory, string fileName, long revision, FilePickerMetadataStamp observed)
    {
        if (!IsCurrentFilePicker(request, browser) || request.Child is not { State: UiWindowState.Open } child) return;
        UiPromptStartResult started = child.TryShowFilePickerOverwritePrompt(new UiPromptOptions(
            "This file already exists. Replace it?",
            [new UiPromptAction("replace", "Replace"), new UiPromptAction("cancel", "Cancel")],
            safeActionId: "cancel", blockOwnerInput: true), action =>
            {
                if (request.CancellationToken.IsCancellationRequested)
                {
                    CancelFilePicker(request);
                    return;
                }
                if (!IsCurrentFilePicker(request, browser) || browser.SelectionRevision != revision ||
                    !string.Equals(browser.DirectoryPath, directory, StringComparison.Ordinal) ||
                    !string.Equals(browser.FileName, fileName, StringComparison.Ordinal)) return;
                if (action != "replace") return;
                BeginFilePickerCheck(request, browser, directory, fileName, revision, observed);
            });
        if (started != UiPromptStartResult.Started)
            browser.ShowError("The overwrite confirmation could not be shown. Try again.");
    }

    private bool IsCurrentFilePicker(FilePickerRequest request, UiFilePickerBrowser browser) =>
        ReferenceEquals(_filePickerRequest, request) && !request.IsTerminal &&
        ReferenceEquals(request.Browser, browser) && request.CancellationToken.IsCancellationRequested == false &&
        _state == UiWindowState.Open && !_context.IsRetained && !_context.FormOpeningCancelled &&
        request.Child is { State: UiWindowState.Open } child && ReferenceEquals(child._native, request.ChildNativeWindow);

    private void CompleteFilePickerSelection(FilePickerRequest request, string path, bool overwriteConfirmed)
    {
        if (!ReferenceEquals(_filePickerRequest, request) || request.IsTerminal || request.Child is not { State: UiWindowState.Open } child) return;
        request.SetPendingResult(UiFilePickerResult.Selected(path, request.Options.Mode, overwriteConfirmed));
        CloseFilePickerChildForResult(request, child);
    }

    private void CompleteFilePickerSelection(FilePickerRequest request, IReadOnlyList<string> paths)
    {
        if (!ReferenceEquals(_filePickerRequest, request) || request.IsTerminal || !request.MultipleSelection ||
            request.Child is not { State: UiWindowState.Open } child) return;
        request.SetPendingResult(UiFilePickerMultipleResult.Selected(paths));
        CloseFilePickerChildForResult(request, child);
    }

    private void CloseFilePickerChildForResult(FilePickerRequest request, UiWindow child)
    {
        CancelFilePickerValidation(request);
        try { child.RequestClose(); }
        catch (Exception error)
        {
            request.SetPendingResult(UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message));
            request.Browser?.ShowError($"The chooser could not close: {error.Message}");
            return;
        }
        if (child.State == UiWindowState.Open)
        {
            request.SetPendingResult(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
            request.Browser?.ShowError("The chooser could not close. Close it again to cancel.");
        }
    }

    private void OnFilePickerChildRetired(FilePickerRequest request, UiWindow child,
        OwnerModalChildRetirement retirement)
    {
        if (!ReferenceEquals(request.Child, child)) return;
        if (request.IsTerminal)
        {
            ReleaseFilePickerBrowser(request, dispose:
                retirement != OwnerModalChildRetirement.ContextRetained && !_context.IsRetained && child.State == UiWindowState.Closed);
            request.Browser = null;
            request.Child = null;
            if (ReferenceEquals(_filePickerRequest, request)) _filePickerRequest = null;
            CancelFilePickerValidation(request);
            request.UnregisterCancellation();
            return;
        }
        if (retirement == OwnerModalChildRetirement.ContextRetained || _context.IsRetained || child.State != UiWindowState.Closed)
        {
            ReleaseFilePickerBrowser(request, dispose: false);
            FinishFilePicker(request, UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                "The UI host retained resources after a native failure."));
            return;
        }
        string? lastEligibleFolder = request.Browser?.LastEligibleUserNavigation;
        ReleaseFilePickerBrowser(request, dispose: true);
        request.Browser = null;
        request.Child = null;
        CancelFilePickerValidation(request);
        bool canReturnSelection = _state == UiWindowState.Open && !_context.IsRetained &&
            !_context.FormOpeningCancelled && !request.CancellationToken.IsCancellationRequested;
        UiFilePickerStatus resultStatus;
        UiFilePickerResult? singleResult = null;
        UiFilePickerMultipleResult? multipleResult = null;
        if (request.MultipleSelection)
        {
            multipleResult = canReturnSelection
                ? request.PendingMultipleResult ?? UiFilePickerMultipleResult.Create(UiFilePickerStatus.Cancelled)
                : UiFilePickerMultipleResult.Create(UiFilePickerStatus.Cancelled);
            resultStatus = multipleResult.Status;
        }
        else
        {
            singleResult = canReturnSelection
                ? request.PendingResult ?? UiFilePickerResult.Create(UiFilePickerStatus.Cancelled)
                : UiFilePickerResult.Create(UiFilePickerStatus.Cancelled);
            resultStatus = singleResult.Status;
        }
        if (request.Started && retirement == OwnerModalChildRetirement.Normal && _state == UiWindowState.Open &&
            !_context.IsRetained && !_context.FormOpeningCancelled && !request.CancellationToken.IsCancellationRequested &&
            (resultStatus is UiFilePickerStatus.Selected or UiFilePickerStatus.Cancelled) && lastEligibleFolder is not null)
            _context.RememberLastFilePickerFolder(lastEligibleFolder);
        if (multipleResult is not null) FinishFilePicker(request, multipleResult);
        else FinishFilePicker(request, singleResult!);
    }

    private void FinishFilePickerStart(FilePickerRequest request, UiFilePickerStatus status, string? detail)
    {
        if (!ReferenceEquals(_filePickerRequest, request) || request.IsTerminal) return;
        FinishFilePicker(request, UiFilePickerResult.Create(status, detail));
    }

    private void FinishFilePicker(FilePickerRequest request, UiFilePickerResult result)
    {
        if (!request.TryMarkTerminal()) return;
        if (ReferenceEquals(_filePickerRequest, request)) _filePickerRequest = null;
        request.UnregisterCancellation();
        CancelFilePickerValidation(request);
        request.TryComplete(result);
    }

    private void FinishFilePicker(FilePickerRequest request, UiFilePickerMultipleResult result)
    {
        if (!request.TryMarkTerminal()) return;
        if (ReferenceEquals(_filePickerRequest, request)) _filePickerRequest = null;
        request.UnregisterCancellation();
        CancelFilePickerValidation(request);
        request.TryComplete(result);
    }

    private void CancelFilePickerValidation(FilePickerRequest request)
    {
        unchecked { request.ValidationGeneration++; }
        request.ValidationPending = false;
        CancellationTokenSource? cancellation = request.ValidationCancellation;
        request.ValidationCancellation = null;
        if (cancellation is null) return;
        try { cancellation.Cancel(); }
        finally { cancellation.Dispose(); }
    }

    internal void FilePickerContextRetained()
    {
        if (_filePickerRequest is { } request)
        {
            ReleaseFilePickerBrowser(request, dispose: false);
            FinishFilePicker(request, UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                "The UI host retained resources after a native failure."));
        }
    }

    private void CancelFilePicker(FilePickerRequest request)
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
        {
            request.OwnerPosts.TryPost(() => CancelFilePicker(request));
            return;
        }
        if (!ReferenceEquals(_filePickerRequest, request) || request.IsTerminal) return;
        if (request.Starting)
        {
            request.CancellationPending = true;
            return;
        }
        if (request.Child is { } child)
        {
            if (child.State is UiWindowState.Closing or UiWindowState.Closed) return;
            if (child.State != UiWindowState.Open) return;
            if (_checkingClose || child._checkingClose)
            {
                QueueFilePickerCloseRetry(request);
                return;
            }
            request.SetPendingResult(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
            try
            {
                child.RequestClose();
                if (child.State == UiWindowState.Open)
                {
                    QueueFilePickerCloseRetry(request);
                    request.Browser?.ShowError("The chooser could not close. Close it again to cancel.");
                }
                return;
            }
            catch (Exception error)
            {
                request.SetPendingResult(UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message));
                request.Browser?.ShowError($"The chooser could not close: {error.Message}");
                return;
            }
        }
        if (request.Started) return;
        FinishFilePicker(request, UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
    }

    private void QueueFilePickerCloseRetry(FilePickerRequest request)
    {
        if (request.CloseRetryQueued || request.CloseRetryAttempted) return;
        request.CloseRetryQueued = true;
        void Retry()
        {
            request.CloseRetryQueued = false;
            request.CloseRetryAttempted = true;
            CancelFilePicker(request);
        }
        if (!request.ChildPosts.TryPost(Retry)) request.OwnerPosts.TryPost(Retry);
    }

    private sealed class FilePickerRequest
    {
        private readonly UiWindow _owner;
        private readonly TaskCompletionSource<UiFilePickerResult> _singleCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<UiFilePickerMultipleResult> _multipleCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CancellationTokenRegistration _registration;
        private int _terminal;

        internal FilePickerRequest(UiWindow owner, UiFilePickerOptions options, UiPostHandle ownerPosts,
            CancellationToken cancellationToken, bool multipleSelection)
        {
            _owner = owner;
            Options = options;
            OwnerPosts = ownerPosts;
            ChildPosts = ownerPosts;
            CancellationToken = cancellationToken;
            MultipleSelection = multipleSelection;
        }

        internal UiFilePickerOptions Options { get; }
        internal UiPostHandle OwnerPosts { get; }
        internal CancellationToken CancellationToken { get; }
        internal bool MultipleSelection { get; }
        internal UiFilePickerBrowser? Browser { get; set; }
        internal Action? BrowserRevisionChanged { get; set; }
        internal UiWindow? Child { get; set; }
        internal bool Started { get; set; }
        internal bool Starting { get; set; }
        internal bool CancellationPending { get; set; }
        internal bool CloseRetryQueued { get; set; }
        internal bool CloseRetryAttempted { get; set; }
        internal IUiNativeWindow? ChildNativeWindow { get; set; }
        internal UiFilePickerResult? PendingResult { get; set; }
        internal UiFilePickerMultipleResult? PendingMultipleResult { get; set; }
        internal bool ValidationPending { get; set; }
        internal long ValidationGeneration { get; set; }
        internal long ValidationRevision { get; set; }
        internal long DroppedValidationGeneration;
        internal CancellationTokenSource? ValidationCancellation { get; set; }
        internal bool IsTerminal => Volatile.Read(ref _terminal) != 0;
        internal ValueTask<UiFilePickerResult> SingleValueTask => new(_singleCompletion.Task);
        internal ValueTask<UiFilePickerMultipleResult> MultipleValueTask => new(_multipleCompletion.Task);

        internal UiPostHandle ChildPosts { get; set; }

        internal void RegisterCancellation()
        {
            if (!CancellationToken.CanBeCanceled) return;
            CancellationTokenRegistration registration = CancellationToken.Register(static state =>
                ((FilePickerRequest)state!)._owner.CancelFilePicker((FilePickerRequest)state!), this);
            _registration = registration;
            if (IsTerminal) _registration.Unregister();
        }

        internal bool TryMarkTerminal() => Interlocked.Exchange(ref _terminal, 1) == 0;
        internal void UnregisterCancellation() => _registration.Unregister();
        internal void SetPendingResult(UiFilePickerResult result)
        {
            PendingResult = result;
            PendingMultipleResult = MultipleSelection ? UiFilePickerMultipleResult.FromSingle(result) : null;
        }
        internal void SetPendingResult(UiFilePickerMultipleResult result)
        {
            if (!MultipleSelection) throw new InvalidOperationException("A multi-file result requires a multiple-selection request.");
            PendingMultipleResult = result;
            PendingResult = null;
        }
        internal void TryComplete(UiFilePickerResult result)
        {
            if (MultipleSelection) _multipleCompletion.TrySetResult(UiFilePickerMultipleResult.FromSingle(result));
            else _singleCompletion.TrySetResult(result);
        }
        internal void TryComplete(UiFilePickerMultipleResult result)
        {
            if (MultipleSelection) _multipleCompletion.TrySetResult(result);
            else throw new InvalidOperationException("A multi-file result cannot complete a single-file request.");
        }
    }
}
