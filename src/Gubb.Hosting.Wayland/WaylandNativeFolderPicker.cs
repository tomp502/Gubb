using System.Runtime.InteropServices;
using Gubb.Hosting;
using Gubb.Platform.Wayland;
using static Gubb.Platform.Wayland.WaylandProtocol;

namespace Gubb.Hosting.Wayland;

internal sealed partial class WaylandNativeContext
{
    internal IDisposable ExportToplevelHandle(nint surface, Action<string> handleReceived)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(handleReceived);
        if (toplevelExporterName == 0 || toplevelExporterVersion < 1)
            throw new NotSupportedException("The compositor does not advertise xdg-foreign version 2 to identify the native owner window.");

        if (toplevelExporter == 0)
        {
            nint interfaceName = Marshal.StringToCoTaskMemUTF8("zxdg_exporter_v2");
            try
            {
                toplevelExporter = Request(registry, 0, WaylandProtocol.XdgExporterV2, 1,
                    Arg.U(toplevelExporterName), Arg.P(interfaceName), Arg.U(1), Arg.P(0));
            }
            finally { Marshal.FreeCoTaskMem(interfaceName); }
            if (toplevelExporter == 0)
                throw new NotSupportedException("The compositor did not bind its xdg-foreign version 2 exporter.");
        }

        nint exported = Request(toplevelExporter, 1, WaylandProtocol.XdgExportedV2, 1, Arg.P(0), Arg.P(surface));
        if (exported == 0) throw new InvalidOperationException("The compositor could not export the owner toplevel.");
        nint listener = 0;
        try
        {
            listener = Listen(exported, new StringEvent((_, _, handle) => Safe(() =>
            {
                string value = Marshal.PtrToStringUTF8(handle) ??
                    throw new InvalidOperationException("The compositor returned an empty exported window handle.");
                handleReceived(value);
            })));
            return new ToplevelHandleExport(this, exported, listener);
        }
        catch
        {
            if (listener != 0) listeners.Release(listener);
            Destroy(ref exported);
            throw;
        }
    }

    internal IDisposable StartFolderPortalRequest(string parentHandle, string? currentFolder,
        Action<UiFilePickerResult> completed)
    {
        Verify();
        if (GetDesktopBus() is not { } portal)
            throw new NotSupportedException("The desktop file chooser portal is unavailable on the user message bus.");
        return portal.StartFolderPicker(parentHandle, currentFolder, completed);
    }

    internal bool IsDisposed => disposed;

    private void RetireExportedToplevel(nint exported, nint listener)
    {
        if (retained || display == 0) return;
        if (ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Wayland exported toplevels are owner-thread-only.");
        listeners.Release(listener);
        Destroy(ref exported);
    }

    private sealed class ToplevelHandleExport : IDisposable
    {
        private readonly WaylandNativeContext _context;
        private readonly nint _exported;
        private readonly nint _listener;
        private bool _disposed;

        internal ToplevelHandleExport(WaylandNativeContext context, nint exported, nint listener)
        {
            _context = context;
            _exported = exported;
            _listener = listener;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_context.IsDisposed || _context.IsRetained) return;
            _context.RetireExportedToplevel(_exported, _listener);
        }
    }
}

internal sealed class WaylandNativeFolderPickerOperation : IDisposable
{
    private readonly WaylandNativeContext _context;
    private readonly WaylandNativeWindow _window;
    private readonly UiWindow _owner;
    private readonly UiFilePickerOptions _options;
    private readonly CancellationToken _cancellationToken;
    private readonly TaskCompletionSource<UiFilePickerResult> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenRegistration _cancellationRegistration;
    private UiWindow.NativeOwnerModalOperation? _ownerModal;
    private IDisposable? _export;
    private IDisposable? _portalRequest;
    private bool _finished;

    internal WaylandNativeFolderPickerOperation(WaylandNativeContext context, WaylandNativeWindow window,
        UiWindow owner, UiFilePickerOptions options, CancellationToken cancellationToken)
    {
        _context = context;
        _window = window;
        _owner = owner;
        _options = options;
        _cancellationToken = cancellationToken;
    }

    internal Task<UiFilePickerResult> Task => _completion.Task;

    internal void Start()
    {
        try { _ownerModal = _owner.TryBeginNativeOwnerModalOperation(Cancel); }
        catch (Exception error)
        {
            Complete(UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message));
            return;
        }
        if (_ownerModal is null)
        {
            Complete(UiFilePickerResult.Create(UiFilePickerStatus.Busy));
            return;
        }

        if (_cancellationToken.IsCancellationRequested)
        {
            Complete(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
            return;
        }
        if (_cancellationToken.CanBeCanceled)
            _cancellationRegistration = _cancellationToken.Register(static state => ((WaylandNativeFolderPickerOperation)state!).PostCancel(), this);

        try
        {
            _export = _context.ExportToplevelHandle(_window.Surface, HandleExported);
        }
        catch (NotSupportedException error)
        {
            Complete(UiFilePickerResult.Create(UiFilePickerStatus.Unsupported, error.Message));
        }
        catch (Exception error)
        {
            Complete(UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message));
        }
    }

    private void HandleExported(string handle)
    {
        if (_finished) return;
        if (_cancellationToken.IsCancellationRequested)
        {
            Cancel();
            return;
        }

        try
        {
            string parent = $"wayland:{handle}";
            _portalRequest = _context.StartFolderPortalRequest(parent, _options.StartingDirectory, PortalCompleted);
        }
        catch (NotSupportedException error)
        {
            Complete(UiFilePickerResult.Create(UiFilePickerStatus.Unsupported, error.Message));
        }
        catch (Exception error)
        {
            Complete(UiFilePickerResult.Create(UiFilePickerStatus.Failed, error.Message));
        }
    }

    private void PortalCompleted(UiFilePickerResult result)
    {
        _portalRequest = null;
        Complete(result);
    }

    private void PostCancel()
    {
        _window.Posts.TryPost(Cancel);
    }

    internal void Cancel()
    {
        if (_finished) return;
        IDisposable? portalRequest = _portalRequest;
        _portalRequest = null;
        try { portalRequest?.Dispose(); }
        catch (Exception error)
        {
            Complete(UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                $"The desktop folder chooser could not close: {error.Message}"));
            return;
        }
        if (!_finished) Complete(UiFilePickerResult.Create(UiFilePickerStatus.Cancelled));
    }

    private void Complete(UiFilePickerResult result)
    {
        if (_finished) return;
        if (result.Status == UiFilePickerStatus.Selected && _cancellationToken.IsCancellationRequested)
            result = UiFilePickerResult.Create(UiFilePickerStatus.Cancelled);
        _finished = true;
        Exception? cleanupFailure = null;
        void TryCleanup(Action cleanup)
        {
            try { cleanup(); }
            catch (Exception error)
            {
                cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error);
            }
        }

        TryCleanup(() => _ = _cancellationRegistration.Unregister());
        if (_portalRequest is { } portalRequest) TryCleanup(portalRequest.Dispose);
        _portalRequest = null;
        if (_export is { } export) TryCleanup(export.Dispose);
        _export = null;
        if (_ownerModal is { } ownerModal) TryCleanup(ownerModal.Dispose);
        _ownerModal = null;
        if (cleanupFailure is not null)
            result = UiFilePickerResult.Create(UiFilePickerStatus.Failed,
                $"The native folder picker finished but cleanup failed: {cleanupFailure.Message}");
        _completion.TrySetResult(result);
    }

    public void Dispose() => Cancel();
}
