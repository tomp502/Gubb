namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private FileDropRegistration? _fileDropRegistration;

    /// <summary>Registers one callback for files dropped inside this window's content.</summary>
    /// <param name="onDropped">Receives the ordered path snapshot for an admitted inbound drop.</param>
    /// <returns>A registration token. Disposing it stops delivery for this window.</returns>
    /// <remarks>This accepts files dropped into the Gubb window. It does not start an operating-system file drag.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="onDropped"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The call is not on the window owner thread, the window is closed, or a file-drop callback is already registered.</exception>
    /// <exception cref="NotSupportedException">The current native host does not support file drops.</exception>
    public IDisposable RegisterFileDrop(Action<IReadOnlyList<string>> onDropped)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(onDropped);
        if (_state != UiWindowState.Open) throw new InvalidOperationException("File drops can only be registered on an open window.");
        if (_fileDropRegistration is not null) throw new InvalidOperationException("This window already has a file-drop registration.");
        if (_native is not IUiNativeFileDrop nativeDrop)
            throw new NotSupportedException("The current native window host does not support file drops.");

        var registration = new FileDropRegistration(this, nativeDrop, onDropped);
        _fileDropRegistration = registration;
        try { nativeDrop.SetFileDropHandler(registration.CanAccept, registration.Deliver); }
        catch
        {
            _fileDropRegistration = null;
            throw;
        }
        return registration;
    }

    private bool CanDeliverFileDrop(FileDropRegistration registration, double x, double y)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(_fileDropRegistration, registration) || _state != UiWindowState.Open ||
            _interactionsStopped || _checkingClose || _nativeClosing is not null || _geometry is not { } geometry ||
            !double.IsFinite(x) || !double.IsFinite(y) || !geometry.Public.ContentBounds.Contains(x, y) ||
            IsDiagnosticsFooterPoint(x, y) || IsStatusBarBandPoint(x, y) ||
            IsOwnerModalInputBlocked || IsPromptInputBlocked || HasWindowInputOverlayPriority)
            return false;

        UiNativeInputFacts facts = _native?.ReadInputFacts() ?? default;
        return facts.HostAlive && !facts.NativeGestureActive && !facts.NativeInputBlocked;
    }

    private void RetireFileDropRegistration()
    {
        FileDropRegistration? registration = _fileDropRegistration;
        if (registration is null) return;
        try { registration.Dispose(); }
        catch (Exception error)
        {
            try { _native?.CaptureCallbackError(error); }
            catch { }
        }
    }

    private sealed class FileDropRegistration(UiWindow window, IUiNativeFileDrop native, Action<IReadOnlyList<string>> callback) : IDisposable
    {
        internal Action<IReadOnlyList<string>> Callback { get; } = callback;
        internal bool CanAccept(double x, double y) => window.CanDeliverFileDrop(this, x, y);
        internal void Deliver(IReadOnlyList<string> paths, double x, double y)
        {
            if (window.CanDeliverFileDrop(this, x, y)) Callback(paths);
        }

        public void Dispose()
        {
            window.VerifyOwnerThread();
            if (!ReferenceEquals(window._fileDropRegistration, this)) return;
            window._fileDropRegistration = null;
            native.SetFileDropHandler(null, null);
        }
    }
}
