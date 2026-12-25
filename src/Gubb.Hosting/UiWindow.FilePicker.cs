using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private FilePickerRequest? _filePickerRequest;

    /// <summary>Opens a file picker owned by this window and returns one selected absolute path.</summary>
    /// <param name="options">The picker mode, provider, initial location, optional name and filters.</param>
    /// <param name="cancellationToken">Cancels the picker operation.</param>
    /// <returns>The selected path, or a status such as Cancelled, Busy, Unsupported or Failed when no path was selected.</returns>
    /// <remarks>The Gubb picker supports Open, SaveAs and OpenFolder. A native picker supports only OpenFolder.
    /// Unsupported modes and folder options return <see cref="UiFilePickerStatus.Unsupported"/>.
    /// For a valid native folder request, an already cancelled token returns Cancelled. On Win32 a live cancellable
    /// token returns Unsupported because the chooser cannot be cancelled while open. Wayland supports cancellation.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the window owner thread or the window is not in a state that can run the selected picker.</exception>
    public ValueTask<UiFilePickerResult> PickFileAsync(UiFilePickerOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Provider == UiFilePickerProvider.Native)
            return PickNativeFileAsync(options, cancellationToken);

        FilePickerRequest? request = StartFilePicker(options, multipleSelection: false, cancellationToken, out UiFilePickerResult immediate);
        return request is null ? ValueTask.FromResult(immediate) : request.SingleValueTask;
    }

    private ValueTask<UiFilePickerResult> PickNativeFileAsync(UiFilePickerOptions options,
        CancellationToken cancellationToken)
    {
        Verify();
        if (options.Mode != UiFilePickerMode.OpenFolder)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Unsupported,
                "Native file pickers are not available yet."));
        if (options.SuggestedFileName is not null || options.Filters.Count != 0)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Unsupported,
                "Folder selection does not accept file names or file filters."));
        if (_state != UiWindowState.Open || _context.IsRetained || cancellationToken.IsCancellationRequested)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
        if (_filePickerRequest is not null || IsNativePickerAdmissionBlocked)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Busy));
        if (_native is not IUiNativeFolderPicker picker)
            return ValueTask.FromResult(UiFilePickerResult.Create(UiFilePickerStatus.Unsupported,
                "The current platform does not provide a native folder picker."));

        return picker.PickFolderAsync(this, options, cancellationToken);
    }

    /// <summary>Opens a Gubb-drawn picker that returns several files from its current directory.</summary>
    /// <param name="options">Open-mode picker options.</param>
    /// <param name="cancellationToken">Cancels this picker operation.</param>
    /// <returns>The selected absolute paths in displayed order, or an empty list with the returned status.</returns>
    /// <remarks>The Gubb picker selects files from its current directory. It returns at most 512 distinct paths.
    /// Native providers return <see cref="UiFilePickerStatus.Unsupported"/> for multiple-file selection.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> does not request Open mode.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the window owner thread.</exception>
    public ValueTask<UiFilePickerMultipleResult> PickFilesAsync(UiFilePickerOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Mode != UiFilePickerMode.Open)
            throw new ArgumentException("Selecting several files is supported only in Open mode.", nameof(options));
        if (options.Provider == UiFilePickerProvider.Native)
        {
            Verify();
            return ValueTask.FromResult(UiFilePickerMultipleResult.Create(UiFilePickerStatus.Unsupported,
                "Native file pickers are not available yet."));
        }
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
        if (options.Mode == UiFilePickerMode.OpenFolder &&
            (options.SuggestedFileName is not null || options.Filters.Count != 0))
        {
            immediate = UiFilePickerResult.Create(UiFilePickerStatus.Unsupported,
                "Folder selection does not accept file names or file filters.");
            return null;
        }

        if (_state != UiWindowState.Open || _context.IsRetained || cancellationToken.IsCancellationRequested)
        {
            immediate = UiFilePickerResult.Create(UiFilePickerStatus.Cancelled);
            return null;
        }
        if (_filePickerRequest is not null || IsOwnerModalAdmissionBlocked || _prompt is not null || _interactionsStopped)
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
        request.Start();
        return request;
    }

    internal void FilePickerContextRetained()
    {
        _filePickerRequest?.ContextRetained();
    }

    private sealed class FilePickerRequest : IUiFilePickerRequest
    {
        private readonly UiWindow _owner;
        private readonly TaskCompletionSource<UiFilePickerResult>? _singleCompletion;
        private readonly TaskCompletionSource<UiFilePickerMultipleResult>? _multipleCompletion;
        private CancellationTokenRegistration _registration;
        private int _terminal;
        private CancellationTokenSource? _validationCancellation;

        internal FilePickerRequest(UiWindow owner, UiFilePickerOptions options, UiPostHandle ownerPosts,
            CancellationToken cancellationToken, bool multipleSelection)
        {
            _owner = owner;
            Options = options;
            OwnerPosts = ownerPosts;
            ChildPosts = ownerPosts;
            CancellationToken = cancellationToken;
            MultipleSelection = multipleSelection;
            if (multipleSelection)
                _multipleCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            else
                _singleCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        internal UiFilePickerOptions Options { get; }
        internal UiPostHandle OwnerPosts { get; }
        internal CancellationToken CancellationToken { get; }
        internal bool MultipleSelection { get; }
        internal UiFilePickerBrowser? Browser { get; set; }
        internal UiWindow? Child { get; set; }
        internal bool Started { get; set; }
        internal bool Starting { get; set; }
        internal bool CloseRetryRequested { get; set; }
        internal UiFilePickerResult? PendingResult { get; set; }
        internal UiFilePickerMultipleResult? PendingMultipleResult { get; set; }
        internal bool ValidationPending => Volatile.Read(ref _validationCancellation) is not null;
        bool IUiFilePickerRequest.ValidationPending => ValidationPending;
        internal bool IsTerminal => Volatile.Read(ref _terminal) != 0;
        internal ValueTask<UiFilePickerResult> SingleValueTask => new(
            (_singleCompletion ?? throw new InvalidOperationException("This picker returns multiple selections.")).Task);
        internal ValueTask<UiFilePickerMultipleResult> MultipleValueTask => new(
            (_multipleCompletion ?? throw new InvalidOperationException("This picker returns one selection.")).Task);

        internal UiPostHandle ChildPosts { get; set; }

        internal void Start()
        {
            UiWindow owner = _owner;
            Starting = true;
            RegisterCancellation();
            if (IsTerminal) return;
            if (CancellationToken.IsCancellationRequested)
            {
                Starting = false;
                FinishStart(UiFilePickerStatus.Cancelled, null);
                return;
            }

            try
            {
                (string? rememberedFolder, long rememberedRevision) = owner._context.CaptureLastFilePickerFolder();
                string actionCaption = Options.Mode switch
                {
                    UiFilePickerMode.Open => "Open",
                    UiFilePickerMode.SaveAs => "Save",
                    UiFilePickerMode.OpenFolder => "Select folder",
                    _ => throw new ArgumentOutOfRangeException(nameof(Options.Mode))
                };
                string dialogTitle = Options.Mode switch
                {
                    UiFilePickerMode.Open => "Open file",
                    UiFilePickerMode.SaveAs => "Save as",
                    UiFilePickerMode.OpenFolder => "Open folder",
                    _ => throw new ArgumentOutOfRangeException(nameof(Options.Mode))
                };
                var browser = new UiFilePickerBrowser(Options.Mode, actionCaption,
                    Options.StartingDirectory, rememberedFolder,
                    path => owner._context.ClearLastFilePickerFolder(path, rememberedRevision), Options.SuggestedFileName,
                    Options.Filters.Select(filter => new FilePickerBrowserFilter(filter.Label, filter.Extensions)).ToArray(),
                    this,
                    multipleSelection: MultipleSelection);
                Browser = browser;
                browser.Content.Root.SetStyleSheets(Options.AuthorStyleSheets);
                browser.Content.Root.SetInheritedThemeStyleSheets(owner.Content.Root.ThemeStyleSheets, inheritOwner: true);
                UiWindow? child = owner.TryOpenOwnerModalChild(browser.Content,
                    new UiWindowOptions(dialogTitle, 760, 590)
                    { MinimumContentWidth = 560, MinimumContentHeight = 540 },
                    OwnerModalTestingRole.FilePicker,
                    ChildRetired);
                if (child is null)
                {
                    Starting = false;
                    if (owner._context.IsRetained)
                    {
                        ReleaseBrowser(dispose: false);
                        FinishStart(UiFilePickerStatus.Failed,
                            "The UI host retained resources after a native failure.");
                    }
                    else
                    {
                        ReleaseBrowser(dispose: true);
                        Browser = null;
                        UiFilePickerStatus status = CancellationToken.IsCancellationRequested || owner._state != UiWindowState.Open
                            ? UiFilePickerStatus.Cancelled
                            : owner._ownerModalReservation is not null ? UiFilePickerStatus.Busy : UiFilePickerStatus.Failed;
                        FinishStart(status, status == UiFilePickerStatus.Failed ? "The file picker could not be opened." : null);
                    }
                    return;
                }
                Child = child;
                ChildPosts = child._posts ?? OwnerPosts;
                Started = true;
                IUiNativeFileIconSource? iconSource = owner._rendering.Factory.SupportsRasterImages
                    ? child._native as IUiNativeFileIconSource : null;
                browser.Attach(child, iconSource, OwnerPosts);
                Starting = false;
                if (CancellationToken.IsCancellationRequested) Cancel();
            }
            catch (Exception error)
            {
                Starting = false;
                if (owner._context.IsRetained)
                {
                    ReleaseBrowser(dispose: false);
                    FinishStart(UiFilePickerStatus.Failed,
                        "The UI host retained resources after a native failure.");
                }
                else if (Child is { State: UiWindowState.Open } child)
                {
                    SetPendingResult(CancellationToken.IsCancellationRequested || owner._state != UiWindowState.Open
                        ? UiFilePickerResult.Create(UiFilePickerStatus.Cancelled)
                        : UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message));
                    try { child.RequestClose(); }
                    catch { Browser?.ShowError($"The chooser could not close: {error.Message}"); }
                }
                else
                {
                    ReleaseBrowser(dispose: true);
                    Browser = null;
                    FinishStart(CancellationToken.IsCancellationRequested || owner._state != UiWindowState.Open
                        ? UiFilePickerStatus.Cancelled : UiFilePickerStatus.Failed,
                        CancellationToken.IsCancellationRequested || owner._state != UiWindowState.Open ? null : error.Message);
                }
            }
        }

        internal void SelectionChanged(UiFilePickerBrowser browser)
        {
            if (!ReferenceEquals(Browser, browser) || IsTerminal) return;
            if (ValidationPending) CancelValidation();
            if (CancellationToken.IsCancellationRequested) Cancel();
        }

        bool IUiFilePickerRequest.IsCurrent(UiFilePickerBrowser browser, UiWindow child) =>
            IsCurrent(browser) && ReferenceEquals(Child, child);

        void IUiFilePickerRequest.Accept(UiFilePickerBrowser browser) => Accept(browser);

        void IUiFilePickerRequest.SelectionChanged(UiFilePickerBrowser browser) => SelectionChanged(browser);

        private void Accept(UiFilePickerBrowser browser)
        {
            if (CancellationToken.IsCancellationRequested) { Cancel(); return; }
            if (!IsCurrent(browser) || ValidationPending) return;
            if (browser.CaptureSelectionForValidation() is { } selection)
                BeginValidation(browser, selection, confirmedStamp: null);
        }

        private void BeginValidation(UiFilePickerBrowser browser, UiFilePickerBrowser.ValidationSelection selection,
            FilePickerMetadataStamp? confirmedStamp)
        {
            if (CancellationToken.IsCancellationRequested) { Cancel(); return; }
            if (!IsCurrent(browser) || ValidationPending) return;
            var cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            if (!TryBeginValidation(cancellation)) { cancellation.Dispose(); return; }
            _ = CheckSelectionAsync(browser, selection, confirmedStamp, cancellation, token);
        }

        private async Task CheckSelectionAsync(UiFilePickerBrowser browser,
            UiFilePickerBrowser.ValidationSelection selection, FilePickerMetadataStamp? confirmedStamp,
            CancellationTokenSource cancellation, CancellationToken validationToken)
        {
            FilePickerCheckResult[] checks;
            try
            {
                checks = await Task.Run(() =>
                {
                    var results = new FilePickerCheckResult[selection.FileNames.Length];
                    if (selection.FolderPath is { } folderPath)
                    {
                        validationToken.ThrowIfCancellationRequested();
                        return [FilePickerSelection.CheckDirectory(folderPath)];
                    }

                    for (int index = 0; index < selection.FileNames.Length; index++)
                    {
                        validationToken.ThrowIfCancellationRequested();
                        results[index] = FilePickerSelection.Check(selection.Directory, selection.FileNames[index], Options.Mode);
                    }
                    return results;
                }, validationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) { checks = [FilePickerCheckResult.Invalid(error.Message)]; }

            void Deliver()
            {
                if (!CompleteValidation(cancellation)) return;
                if (CancellationToken.IsCancellationRequested) { Cancel(); return; }
                if (validationToken.IsCancellationRequested || !IsCurrent(browser) ||
                    !browser.IsCurrentValidationSelection(selection)) return;
                if (selection.MultipleSnapshot is not null)
                {
                    string? pathMismatch = null;
                    for (int index = 0; index < checks.Length; index++)
                    {
                        FilePickerCheckResult check = checks[index];
                        if (check.Status != UiFilePickerStatus.Selected || check.Path is null)
                        {
                            browser.ShowError(check.Error ?? "A selected file could not be checked.");
                            return;
                        }
                        if (!string.Equals(check.Path, selection.ExpectedPaths![index], OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                            pathMismatch ??= "A selected file changed while it was being checked.";
                    }
                    if (pathMismatch is not null) { browser.ShowError(pathMismatch); return; }
                    CompleteSelection(checks.Select(check => check.Path!).ToArray());
                    return;
                }
                if (selection.FolderPath is { } folderPath)
                {
                    FilePickerCheckResult check = checks[0];
                    if (check.Status != UiFilePickerStatus.Selected || check.Path is null)
                    {
                        browser.ShowError(check.Error ?? "The selected folder could not be checked.");
                        return;
                    }

                    if (!string.Equals(check.Path, folderPath, OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    {
                        browser.ShowError("The selected folder changed while it was being checked.");
                        return;
                    }

                    CompleteSelection(check.Path, overwriteConfirmed: false);
                    return;
                }
                HandleCheck(browser, selection, checks[0], confirmedStamp);
            }

            if (!ChildPosts.TryPost(Deliver) && !OwnerPosts.TryPost(Deliver)) RetireValidation(cancellation);
        }

        private void HandleCheck(UiFilePickerBrowser browser, UiFilePickerBrowser.ValidationSelection selection,
            FilePickerCheckResult check, FilePickerMetadataStamp? confirmedStamp)
        {
            if (check.Status != UiFilePickerStatus.Selected || check.Path is null)
            {
                browser.ShowError(check.Error ?? "The selected file could not be checked.");
                return;
            }
            if (Options.Mode == UiFilePickerMode.SaveAs && check.ExistingFile is { } stamp)
            {
                if (confirmedStamp != stamp) { ShowOverwritePrompt(browser, selection, stamp); return; }
                CompleteSelection(check.Path, overwriteConfirmed: true);
                return;
            }
            CompleteSelection(check.Path, overwriteConfirmed: false);
        }

        private void ShowOverwritePrompt(UiFilePickerBrowser browser,
            UiFilePickerBrowser.ValidationSelection selection, FilePickerMetadataStamp observed)
        {
            if (!IsCurrent(browser) || Child is not { State: UiWindowState.Open } child) return;
            UiPromptStartResult started = child.TryShowFilePickerOverwritePrompt(new UiPromptOptions(
                "This file already exists. Replace it?",
                [new UiPromptAction("replace", "Replace"), new UiPromptAction("cancel", "Cancel")],
                safeActionId: "cancel", blockOwnerInput: true), action =>
            {
                if (CancellationToken.IsCancellationRequested) { Cancel(); return; }
                if (!IsCurrent(browser) || !browser.IsCurrentValidationSelection(selection) || action != "replace") return;
                BeginValidation(browser, selection, confirmedStamp: observed);
            });
            if (started != UiPromptStartResult.Started)
                browser.ShowError("The overwrite confirmation could not be shown. Try again.");
        }

        private bool IsCurrent(UiFilePickerBrowser browser) =>
            ReferenceEquals(_owner._filePickerRequest, this) && !IsTerminal &&
            ReferenceEquals(Browser, browser) && !CancellationToken.IsCancellationRequested &&
            _owner._state == UiWindowState.Open && !_owner._context.IsRetained &&
            !_owner._context.FormOpeningCancelled && Child is { State: UiWindowState.Open, _native: not null };

        private void CompleteSelection(string path, bool overwriteConfirmed)
        {
            if (!IsCurrent(Browser!) || Child is not { State: UiWindowState.Open } child) return;
            SetPendingResult(UiFilePickerResult.Selected(path, Options.Mode, overwriteConfirmed));
            CloseForResult(child);
        }

        private void CompleteSelection(IReadOnlyList<string> paths)
        {
            if (!IsCurrent(Browser!) || !MultipleSelection || Child is not { State: UiWindowState.Open } child) return;
            SetPendingResult(UiFilePickerMultipleResult.Selected(paths));
            CloseForResult(child);
        }

        private void CloseForResult(UiWindow child)
        {
            CancelValidation();
            try { child.RequestClose(); }
            catch (Exception error)
            {
                SetPendingResult(UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message));
                Browser?.ShowError($"The chooser could not close: {error.Message}");
                return;
            }
            if (child.State == UiWindowState.Open)
            {
                SetPendingResult(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
                Browser?.ShowError("The chooser could not close. Close it again to cancel.");
            }
        }

        internal void ReleaseBrowser(bool dispose)
        {
            if (Browser is not { } browser) return;
            if (dispose) browser.Dispose();
            else browser.StopBrowsing();
        }

        internal void ChildRetired(UiWindow child, OwnerModalChildRetirement retirement)
        {
            if (!ReferenceEquals(Child, child)) return;
            UiWindow owner = _owner;
            if (IsTerminal)
            {
                ReleaseBrowser(dispose: retirement != OwnerModalChildRetirement.ContextRetained &&
                    !owner._context.IsRetained && child.State == UiWindowState.Closed);
                Browser = null;
                Child = null;
                if (ReferenceEquals(owner._filePickerRequest, this)) owner._filePickerRequest = null;
                CancelValidation();
                UnregisterCancellation();
                return;
            }
            if (retirement == OwnerModalChildRetirement.ContextRetained || owner._context.IsRetained ||
                child.State != UiWindowState.Closed)
            {
                ReleaseBrowser(dispose: false);
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                    "The UI host retained resources after a native failure."));
                return;
            }

            string? lastEligibleFolder = Browser?.LastEligibleUserNavigation;
            ReleaseBrowser(dispose: true);
            Browser = null;
            Child = null;
            CancelValidation();
            if (retirement == OwnerModalChildRetirement.CleanupFailed)
            {
                Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                    "The file picker did not close cleanly."));
                return;
            }

            bool canReturnSelection = owner._state == UiWindowState.Open && !owner._context.IsRetained &&
                !owner._context.FormOpeningCancelled && !CancellationToken.IsCancellationRequested;
            bool canRememberFolder = Started && retirement == OwnerModalChildRetirement.Normal && canReturnSelection &&
                lastEligibleFolder is not null;
            if (MultipleSelection)
            {
                UiFilePickerMultipleResult result = canReturnSelection
                    ? PendingMultipleResult ?? UiFilePickerMultipleResult.Create(UiFilePickerStatus.Cancelled)
                    : UiFilePickerMultipleResult.Create(UiFilePickerStatus.Cancelled);
                RememberFolderFor(result.Status);
                Finish(result);
                return;
            }

            UiFilePickerResult singleResult = canReturnSelection
                ? PendingResult ?? UiFilePickerResult.Create(UiFilePickerStatus.Cancelled)
                : UiFilePickerResult.Create(UiFilePickerStatus.Cancelled);
            RememberFolderFor(singleResult.Status);
            Finish(singleResult);

            void RememberFolderFor(UiFilePickerStatus status)
            {
                if (canRememberFolder && status is UiFilePickerStatus.Selected or UiFilePickerStatus.Cancelled)
                    owner._context.RememberLastFilePickerFolder(lastEligibleFolder!);
            }
        }

        internal void FinishStart(UiFilePickerStatus status, string? detail)
        {
            if (!ReferenceEquals(_owner._filePickerRequest, this) || IsTerminal) return;
            Finish(UiFilePickerResult.Create(status, detail));
        }

        internal void Finish(UiFilePickerResult result)
        {
            if (!TryMarkTerminal()) return;
            if (ReferenceEquals(_owner._filePickerRequest, this)) _owner._filePickerRequest = null;
            UnregisterCancellation();
            CancelValidation();
            TryComplete(result);
        }

        internal void Finish(UiFilePickerMultipleResult result)
        {
            if (!TryMarkTerminal()) return;
            if (ReferenceEquals(_owner._filePickerRequest, this)) _owner._filePickerRequest = null;
            UnregisterCancellation();
            CancelValidation();
            TryComplete(result);
        }

        internal void ContextRetained()
        {
            ReleaseBrowser(dispose: false);
            Finish(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                "The UI host retained resources after a native failure."));
        }

        internal void Cancel()
        {
            UiWindow owner = _owner;
            if (Environment.CurrentManagedThreadId != owner._ownerThread)
            {
                OwnerPosts.TryPost(Cancel);
                return;
            }
            if (!ReferenceEquals(owner._filePickerRequest, this) || IsTerminal) return;
            if (Starting) return;
            if (Child is { } child)
            {
                if (child.State != UiWindowState.Open) return;
                if (owner._checkingClose || child._checkingClose) { QueueCloseRetry(); return; }
                SetPendingResult(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
                try
                {
                    child.RequestClose();
                    if (child.State == UiWindowState.Open)
                    {
                        QueueCloseRetry();
                        Browser?.ShowError("The chooser could not close. Close it again to cancel.");
                    }
                    return;
                }
                catch (Exception error)
                {
                    SetPendingResult(UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message));
                    Browser?.ShowError($"The chooser could not close: {error.Message}");
                    return;
                }
            }
            if (Started) return;
            Finish(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
        }

        private void QueueCloseRetry()
        {
            if (CloseRetryRequested) return;
            CloseRetryRequested = true;
            if (!ChildPosts.TryPost(Cancel)) OwnerPosts.TryPost(Cancel);
        }

        internal bool TryBeginValidation(CancellationTokenSource cancellation)
        {
            return Interlocked.CompareExchange(ref _validationCancellation, cancellation, null) is null;
        }

        internal bool CompleteValidation(CancellationTokenSource cancellation)
        {
            if (!ReferenceEquals(Interlocked.CompareExchange(ref _validationCancellation, null, cancellation), cancellation))
                return false;
            cancellation.Dispose();
            return true;
        }

        internal void RetireValidation(CancellationTokenSource cancellation)
        {
            if (!ReferenceEquals(Interlocked.CompareExchange(ref _validationCancellation, null, cancellation), cancellation)) return;
            try { cancellation.Cancel(); }
            finally { cancellation.Dispose(); }
        }

        internal void CancelValidation()
        {
            CancellationTokenSource? cancellation = Interlocked.Exchange(ref _validationCancellation, null);
            if (cancellation is null) return;
            try { cancellation.Cancel(); }
            finally { cancellation.Dispose(); }
        }

        internal void RegisterCancellation()
        {
            if (!CancellationToken.CanBeCanceled) return;
            CancellationTokenRegistration registration = CancellationToken.Register(static state =>
                ((FilePickerRequest)state!).Cancel(), this);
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
            if (MultipleSelection) _multipleCompletion!.TrySetResult(UiFilePickerMultipleResult.FromSingle(result));
            else _singleCompletion!.TrySetResult(result);
        }
        internal void TryComplete(UiFilePickerMultipleResult result)
        {
            if (MultipleSelection) _multipleCompletion!.TrySetResult(result);
            else throw new InvalidOperationException("A multi-file result cannot complete a single-file request.");
        }
    }
}
