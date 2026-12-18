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

        Control? focusedAtStart = expectedEditor ?? (coordinator.FocusedControlForOwner as Control);
        long focusRevisionAtStart = coordinator.KeyboardFocusRevision;
        bool acceptedPaste = false;

        void ReadClipboard(Action<string?, string?> completed) => ReadClipboardText(result =>
        {
            if (result.Status == ClipboardStatus.Success)
            {
                if (result.Text is { } text)
                {
                    completed(text, null);
                    if (acceptedPaste) CompletePendingDropDownRequest(coordinator, focusedAtStart, focusRevisionAtStart);
                }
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
            key is EditorKey.Copy or EditorKey.Cut ? WriteClipboard : null, expectedEditor, ordinaryAdmissible,
            key == EditorKey.Paste ? () => acceptedPaste = true : null);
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
            IsOwnerModalInputBlocked || IsPromptInputBlocked || IsPopupInputBlocked || IsMenuInputBlocked ||
            _dropDownActivationInProgress || _popupSession?.HasConsumedReleases == true ||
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
        previous?.Cancel();
        request.Start();
        return request;
    }

    private void CancelPendingClipboardRead() => _clipboardReadRequest?.Cancel();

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

        internal void Start()
        {
            if (CancellationToken.CanBeCanceled)
            {
                CancellationTokenRegistration registration = CancellationToken.Register(static state =>
                    ((ClipboardReadRequest)state!).CancellationRequested(), this);
                _registration = registration;
                if (IsTerminal) _registration.Unregister();
            }
            if (IsTerminal) return;
            if (!ReferenceEquals(_window._clipboardReadRequest, this))
            {
                Cancel();
                return;
            }
            if (NativeClipboard is null)
            {
                Finish(new(ClipboardStatus.Unavailable), cancelNative: false);
                return;
            }
            try
            {
                NativeClipboard.ReadClipboardText(NativeCompletion);
            }
            catch (Exception error)
            {
                Finish(new(ClipboardStatus.Failed, Detail: error.Message), cancelNative: true);
            }
        }

        internal void Cancel() => Finish(new(ClipboardStatus.Cancelled), cancelNative: true);

        private void Finish(ClipboardReadResult result, bool cancelNative)
        {
            if (Interlocked.Exchange(ref _terminal, 1) != 0) return;
            if (ReferenceEquals(_window._clipboardReadRequest, this)) _window._clipboardReadRequest = null;
            _registration.Unregister();
            if (cancelNative && NativeClipboard is { } clipboard)
            {
                try { clipboard.CancelClipboardRead(NativeCompletion); }
                catch (Exception error) { _window._context.CaptureFailure(error); }
            }
            TryComplete(result);
        }

        internal void TryComplete(ClipboardReadResult result)
        {
            _completion?.TrySetResult(result);
            if (!_window._context.IsRetained && _managedCompletion is { } completed)
                _window.Invoke(() => completed(result));
        }

        private void CancellationRequested()
        {
            if (Environment.CurrentManagedThreadId == _window._ownerThread)
            {
                Cancel();
                return;
            }
            _posts.TryPost(Cancel);
        }

        private void Complete(ClipboardReadResult result)
        {
            if (Environment.CurrentManagedThreadId != _window._ownerThread)
                throw new InvalidOperationException("Clipboard completion must run on the window's owner thread.");
            if (!ReferenceEquals(_window._clipboardReadRequest, this) || IsTerminal) return;
            if (_window._context.IsRetained || _window._state != UiWindowState.Open ||
                !ReferenceEquals(_window._native, NativeWindow) || CancellationToken.IsCancellationRequested)
                result = new(ClipboardStatus.Cancelled);
            Finish(result, cancelNative: false);
        }
    }
}
