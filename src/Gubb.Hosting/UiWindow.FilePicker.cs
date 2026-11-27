using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private FilePickerRequest? _filePickerRequest;

    /// <summary>Opens a Gubb-drawn file picker owned by this window.</summary>
    public ValueTask<UiFilePickerResult> PickFileAsync(UiFilePickerOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        Verify();
        if (_state != UiWindowState.Open || _context.IsRetained || cancellationToken.IsCancellationRequested)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
        if (options.Provider == UiFilePickerProvider.Native)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Unsupported,
                "Native file pickers are not available yet."));
        if (_filePickerRequest is not null || _ownerModalReservation is not null || _prompt is not null ||
            _nativeClosing is not null || _interactionsStopped)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Busy));
        if (_geometry is null || _coordinator is null || _renderSession is null)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Unsupported));
        try { ValidateOwnerModalFrame(UiFrameMode.GubbDrawn); }
        catch (NotSupportedException error)
        {
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Unsupported, error.Message));
        }

        using var operation = EnterOperation();
        if (_state != UiWindowState.Open || _context.IsRetained)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
        var request = new FilePickerRequest(this, options, _posts ?? throw new InvalidOperationException("The window is not open."), cancellationToken);
        _filePickerRequest = request;
        request.Starting = true;
        request.RegisterCancellation();
        if (request.IsTerminal) return request.ValueTask;
        if (request.CancellationPending || cancellationToken.IsCancellationRequested)
        {
            request.Starting = false;
            FinishFilePickerStart(request, UiFilePickerStatus.Cancelled, null);
            return request.ValueTask;
        }

        try
        {
            (string? rememberedFolder, long rememberedRevision) = _context.CaptureLastFilePickerFolder();
            var browser = new UiFilePickerBrowser(options.Mode, options.Mode == UiFilePickerMode.Open ? "Open" : "Save",
                options.StartingDirectory, rememberedFolder,
                path => _context.ClearLastFilePickerFolder(path, rememberedRevision), options.SuggestedFileName,
                options.Filters.Select(filter => new FilePickerBrowserFilter(filter.Label, filter.Extensions)).ToArray(),
                current => BeginFilePickerValidation(request, current),
                (current, pickerChild) => IsCurrentFilePicker(request, current) && ReferenceEquals(request.Child, pickerChild),
                () => request.ValidationPending);
            request.Browser = browser;
            request.BrowserRevisionChanged = () => OnFilePickerSelectionRevisionChanged(request, browser);
            browser.SelectionRevisionChanged += request.BrowserRevisionChanged;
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
                return request.ValueTask;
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
                request.PendingResult = cancellationToken.IsCancellationRequested || _state != UiWindowState.Open
                    ? UiFilePickerResult.Create(UiFilePickerStatus.Cancelled)
                    : UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message);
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
        return request.ValueTask;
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
        request.PendingResult = UiFilePickerResult.Selected(path, request.Options.Mode, overwriteConfirmed);
        CancelFilePickerValidation(request);
        try { child.RequestClose(); }
        catch (Exception error)
        {
            request.PendingResult = UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message);
            request.Browser?.ShowError($"The chooser could not close: {error.Message}");
            return;
        }
        if (child.State == UiWindowState.Open)
        {
            request.PendingResult = UiFilePickerResult.Create(UiFilePickerStatus.Cancelled);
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
        UiFilePickerResult result = _state == UiWindowState.Open && !_context.IsRetained &&
            !_context.FormOpeningCancelled && !request.CancellationToken.IsCancellationRequested
            ? request.PendingResult ?? UiFilePickerResult.Create(UiFilePickerStatus.Cancelled)
            : UiFilePickerResult.Create(UiFilePickerStatus.Cancelled);
        if (request.Started && retirement == OwnerModalChildRetirement.Normal && _state == UiWindowState.Open &&
            !_context.IsRetained && !_context.FormOpeningCancelled && !request.CancellationToken.IsCancellationRequested &&
            (result.Status is UiFilePickerStatus.Selected or UiFilePickerStatus.Cancelled) && lastEligibleFolder is not null)
            _context.RememberLastFilePickerFolder(lastEligibleFolder);
        FinishFilePicker(request, result);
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
            request.PendingResult = UiFilePickerResult.Create(UiFilePickerStatus.Cancelled);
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
                request.PendingResult = UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message);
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
        private readonly TaskCompletionSource<UiFilePickerResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CancellationTokenRegistration _registration;
        private int _terminal;

        internal FilePickerRequest(UiWindow owner, UiFilePickerOptions options, UiPostHandle ownerPosts,
            CancellationToken cancellationToken)
        {
            _owner = owner;
            Options = options;
            OwnerPosts = ownerPosts;
            ChildPosts = ownerPosts;
            CancellationToken = cancellationToken;
        }

        internal UiFilePickerOptions Options { get; }
        internal UiPostHandle OwnerPosts { get; }
        internal CancellationToken CancellationToken { get; }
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
        internal bool ValidationPending { get; set; }
        internal long ValidationGeneration { get; set; }
        internal long ValidationRevision { get; set; }
        internal long DroppedValidationGeneration;
        internal CancellationTokenSource? ValidationCancellation { get; set; }
        internal bool IsTerminal => Volatile.Read(ref _terminal) != 0;
        internal ValueTask<UiFilePickerResult> ValueTask => new(_completion.Task);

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
        internal void TryComplete(UiFilePickerResult result) => _completion.TrySetResult(result);
    }
}
