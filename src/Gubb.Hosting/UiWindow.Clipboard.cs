using Gubb.Controls;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private UiClipboard? _clipboard;
    private ClipboardReadRequest? _clipboardReadRequest;

    internal ClipboardWriteResult WriteClipboardText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Verify();
        if (_state != UiWindowState.Open) return new(ClipboardStatus.Cancelled);
        if (_native is not IUiNativeClipboard clipboard) return new(ClipboardStatus.Unavailable);
        using var operation = EnterOperation();
        if (_state != UiWindowState.Open) return new(ClipboardStatus.Cancelled);
        return clipboard.WriteClipboardText(text);
    }

    internal bool HandleEditorClipboardKey(ControlCoordinator coordinator, EditorKey key, TextEditor? expectedEditor = null,
        Func<bool>? stillAdmissible = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        Verify();
        if (_state != UiWindowState.Open) return false;

        void ReadClipboard(Action<string?, string?> completed) => ReadClipboardText(result =>
        {
            if (result.Status == ClipboardStatus.Success)
            {
                if (result.Text is { } text) completed(text, null);
                else completed(null, "Clipboard read succeeded without text.");
            }
            else if (result.Status is ClipboardStatus.NoText or ClipboardStatus.UnsupportedFormat or ClipboardStatus.Cancelled)
                completed(null, null);
            else
                completed(null, string.IsNullOrWhiteSpace(result.Detail)
                    ? $"Clipboard read failed with status {result.Status}." : result.Detail);
        });

        string? WriteClipboard(string text)
        {
            ClipboardWriteResult result = WriteClipboardText(text);
            return result.Status == ClipboardStatus.Success ? null :
                string.IsNullOrWhiteSpace(result.Detail)
                    ? $"Clipboard write failed with status {result.Status}." : result.Detail;
        }

        Func<bool>? ordinaryAdmissible = stillAdmissible;
        if (expectedEditor is null && key == EditorKey.Copy && !coordinator.HasTextFocus)
            ordinaryAdmissible ??= () => CanAdmitNativeEditorClipboardCommand(coordinator);

        return coordinator.ClipboardKeyPressed(key,
            key == EditorKey.Paste ? ReadClipboard : null,
            key is EditorKey.Copy or EditorKey.Cut ? WriteClipboard : null, expectedEditor, ordinaryAdmissible);
    }

    internal bool CanExecuteTextClipboardCommand(TextEditor editor, TextClipboardCommand command)
    {
        Verify();
        if (_state != UiWindowState.Open || _coordinator is not { } coordinator) return false;
        EditorKey? key = ClipboardCommandKey(command);
        if (key is null) return false;
        ClipboardAvailabilityScope? scope = _clipboardAvailabilityScope;
        if (scope is { } opening)
        {
            if (!IsCurrentClipboardAvailabilityScope(opening) || !ReferenceEquals(opening.Coordinator, coordinator)) return false;
        }
        else if (!CanAdmitNativeEditorClipboardCommand(coordinator)) return false;
        return coordinator.CanExecuteTextClipboardCommand(editor, key.Value,
            scope?.ReturnFocus, scope?.AttachmentVersion ?? 0, scope is not null);
    }

    internal bool TryExecuteTextClipboardCommand(TextEditor editor, TextClipboardCommand command)
    {
        ArgumentNullException.ThrowIfNull(editor);
        Verify();
        if (_state != UiWindowState.Open || _coordinator is not { } coordinator) return false;
        EditorKey? key = ClipboardCommandKey(command);
        if (key is null) return false;

        using var operation = EnterOperation();
        if (_state != UiWindowState.Open || !ReferenceEquals(_coordinator, coordinator)) return false;
        MenuKeyDebt? admittedDebt = _menuKeyDebt;
        if (admittedDebt is not null && !ReferenceEquals(_menuActionInvocationDebt, admittedDebt)) return false;
        bool StillAdmissible() => CanAdmitNativeEditorClipboardCommand(coordinator) &&
            ReferenceEquals(_coordinator, coordinator) &&
            (_menuKeyDebt is null || ReferenceEquals(_menuKeyDebt, admittedDebt));
        if (!StillAdmissible()) return false;
        return HandleEditorClipboardKey(coordinator, key.Value, editor, StillAdmissible);
    }

    private bool CanAdmitNativeEditorClipboardCommand(ControlCoordinator coordinator)
    {
        if (_state != UiWindowState.Open || _interactionsStopped || _nativeClosing is not null || _checkingClose ||
            IsOwnerModalInputBlocked || IsPromptInputBlocked || IsDatePickerInputBlocked || IsMenuInputBlocked ||
            _dropDownActivationInProgress || _dropDownSession?.HasConsumedReleases == true ||
            _menuSession?.HasConsumedReleases == true || _menuBarSession?.HasConsumedReleases == true ||
            _nativePointerCaptureOwner is not null || coordinator.HasInputOwner) return false;
        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        return facts.HostAlive && facts.Active && facts.KeyboardFocused && !facts.NativeGestureActive && !facts.NativeInputBlocked;
    }

    private static EditorKey? ClipboardCommandKey(TextClipboardCommand command) => command switch
    {
        TextClipboardCommand.Copy => EditorKey.Copy,
        TextClipboardCommand.Cut => EditorKey.Cut,
        TextClipboardCommand.Paste => EditorKey.Paste,
        _ => null
    };

    internal ValueTask<ClipboardReadResult> ReadClipboardTextAsync(CancellationToken cancellationToken)
    {
        Verify();
        if (_state != UiWindowState.Open) return ValueTask.FromResult(new ClipboardReadResult(ClipboardStatus.Cancelled));
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromResult(new ClipboardReadResult(ClipboardStatus.Cancelled));

        return BeginClipboardRead(cancellationToken, managedCompletion: null).ValueTask;
    }

    internal void ReadClipboardText(Action<ClipboardReadResult> completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        Verify();
        if (_state != UiWindowState.Open)
        {
            Invoke(() => completed(new(ClipboardStatus.Cancelled)));
            return;
        }
        BeginClipboardRead(default, completed);
    }

    private ClipboardReadRequest BeginClipboardRead(CancellationToken cancellationToken,
        Action<ClipboardReadResult>? managedCompletion)
    {
        using var operation = EnterOperation();
        UiPostHandle posts = _posts ?? throw new InvalidOperationException("The window is not open.");
        var request = new ClipboardReadRequest(this, _native as IUiNativeClipboard, posts,
            cancellationToken, managedCompletion);
        ClipboardReadRequest? previous = _clipboardReadRequest;
        _clipboardReadRequest = request;
        if (previous is not null) FinishClipboardRead(previous, new(ClipboardStatus.Cancelled), cancelNative: true);

        if (request.IsTerminal) return request;
        request.RegisterCancellation();
        if (request.IsTerminal) return request;
        if (request.NativeClipboard is null)
        {
            FinishClipboardRead(request, new(ClipboardStatus.Unavailable), cancelNative: false);
            return request;
        }

        try
        {
            request.NativeClipboard.ReadClipboardText(request.NativeCompletion);
            if (request.IsTerminal)
                request.NativeClipboard.CancelClipboardRead(request.NativeCompletion);
        }
        catch (Exception error)
        {
            FinishClipboardRead(request, new(ClipboardStatus.Failed, Detail: error.Message), cancelNative: true);
        }
        return request;
    }

    private void CancelPendingClipboardRead()
    {
        if (_clipboardReadRequest is { } request)
            FinishClipboardRead(request, new(ClipboardStatus.Cancelled), cancelNative: true);
    }

    private void CancelClipboardRead(ClipboardReadRequest request)
    {
        if (!ReferenceEquals(_clipboardReadRequest, request) || request.IsTerminal) return;
        FinishClipboardRead(request, new(ClipboardStatus.Cancelled), cancelNative: true);
    }

    private void CompleteClipboardRead(ClipboardReadRequest request, ClipboardReadResult result)
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Clipboard completion must run on the window's owner thread.");
        if (!ReferenceEquals(_clipboardReadRequest, request) || request.IsTerminal) return;
        if (_context.IsRetained || _state != UiWindowState.Open || !ReferenceEquals(_native, request.NativeWindow) ||
            request.CancellationToken.IsCancellationRequested)
            result = new(ClipboardStatus.Cancelled);
        FinishClipboardRead(request, result, cancelNative: false);
    }

    private void FinishClipboardRead(ClipboardReadRequest request, ClipboardReadResult result, bool cancelNative)
    {
        if (!request.TryMarkTerminal()) return;
        if (ReferenceEquals(_clipboardReadRequest, request)) _clipboardReadRequest = null;
        request.UnregisterCancellation();
        if (cancelNative && request.NativeClipboard is { } clipboard)
        {
            try { clipboard.CancelClipboardRead(request.NativeCompletion); }
            catch (Exception error) { _context.CaptureFailure(error); }
        }
        request.TryComplete(result);
    }

    private sealed class ClipboardReadRequest
    {
        private readonly UiWindow _window;
        private readonly UiPostHandle _posts;
        private readonly TaskCompletionSource<ClipboardReadResult>? _completion;
        private readonly Action<ClipboardReadResult>? _managedCompletion;
        private CancellationTokenRegistration _registration;
        private int _terminal;

        internal ClipboardReadRequest(UiWindow window, IUiNativeClipboard? nativeClipboard,
            UiPostHandle posts, CancellationToken cancellationToken,
            Action<ClipboardReadResult>? managedCompletion)
        {
            _window = window;
            NativeWindow = window._native;
            NativeClipboard = nativeClipboard;
            _posts = posts;
            CancellationToken = cancellationToken;
            _managedCompletion = managedCompletion;
            if (managedCompletion is null)
                _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            NativeCompletion = Complete;
        }

        internal IUiNativeWindow? NativeWindow { get; }
        internal IUiNativeClipboard? NativeClipboard { get; }
        internal CancellationToken CancellationToken { get; }
        internal Action<ClipboardReadResult> NativeCompletion { get; }
        internal bool IsTerminal => Volatile.Read(ref _terminal) != 0;
        internal ValueTask<ClipboardReadResult> ValueTask => new(_completion!.Task);

        internal void RegisterCancellation()
        {
            if (!CancellationToken.CanBeCanceled) return;
            CancellationTokenRegistration registration = CancellationToken.Register(static state =>
                ((ClipboardReadRequest)state!).CancellationRequested(), this);
            _registration = registration;
            if (IsTerminal) _registration.Unregister();
        }

        internal bool TryMarkTerminal() => Interlocked.Exchange(ref _terminal, 1) == 0;
        internal void UnregisterCancellation() => _registration.Unregister();
        internal void TryComplete(ClipboardReadResult result)
        {
            _completion?.TrySetResult(result);
            if (!_window._context.IsRetained && _managedCompletion is { } completed)
                _window.Invoke(() =>
                {
                    ControlCoordinator? coordinator = _window._coordinator;
                    Control? focusedAtCompletionStart = coordinator?.FocusedControlForOwner;
                    long focusRevision = coordinator?.KeyboardFocusRevision ?? 0;
                    completed(result);
                    if (result.Status == ClipboardStatus.Success && coordinator is not null)
                        _window.CompletePendingDropDownRequest(coordinator, focusedAtCompletionStart,
                            focusRevision);
                });
        }

        private void CancellationRequested()
        {
            if (Environment.CurrentManagedThreadId == _window._ownerThread)
            {
                _window.CancelClipboardRead(this);
                return;
            }
            _posts.TryPost(() => _window.CancelClipboardRead(this));
        }

        private void Complete(ClipboardReadResult result) => _window.CompleteClipboardRead(this, result);
    }
}
