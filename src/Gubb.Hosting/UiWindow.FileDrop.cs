using Gubb.Controls;
using Gubb.Ui;

namespace Gubb.Hosting;

public sealed partial class UiWindow
{
    private FileDropRegistration? _fileDropRegistration;
    private readonly List<FileDropTargetRegistration> _fileDropTargets = [];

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
        if (_fileDropRegistration is { Callback: not null }) throw new InvalidOperationException("This window already has a file-drop registration.");
        if (_native is not IUiNativeFileDrop nativeDrop)
            throw new NotSupportedException("The current native window host does not support file drops.");

        FileDropRegistration registration;
        if (_fileDropRegistration is { } existing)
            registration = existing;
        else
        {
            registration = new FileDropRegistration(this, nativeDrop);
            _fileDropRegistration = registration;
            try { nativeDrop.SetFileDropHandler(registration.CanAccept, registration.Deliver); }
            catch
            {
                _fileDropRegistration = null;
                try { nativeDrop.SetFileDropHandler(null, null); }
                catch (Exception cleanupError)
                {
                    try { _native?.CaptureCallbackError(cleanupError); }
                    catch { }
                }
                throw;
            }
        }
        var token = new FileDropFallbackRegistration(this, registration);
        registration.SetCallback(onDropped, token);
        return token;
    }

    /// <summary>Registers a live content element to receive files dropped over its visible area.</summary>
    /// <remarks>The deepest eligible registration on the hit path receives each drop once. The window-wide registration, if present, receives drops only when no element matches.</remarks>
    /// <param name="target">A placed element in the outer content root.</param>
    /// <param name="onDropped">Receives the ordered path snapshot when this element owns the drop.</param>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> or <paramref name="onDropped"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The window is closed, the target is not in the live outer content root, or it already has a file-drop registration.</exception>
    /// <exception cref="NotSupportedException">The current native host does not support file drops.</exception>
    public IDisposable RegisterFileDrop(UiElement target, Action<IReadOnlyList<string>> onDropped)
    {
        VerifyOwnerThread();
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(onDropped);
        if (_state != UiWindowState.Open) throw new InvalidOperationException("File drops can only be registered on an open window.");
        if (_native is not IUiNativeFileDrop nativeDrop)
            throw new NotSupportedException("The current native window host does not support file drops.");
        ControlCoordinator coordinator = _coordinator ?? throw new InvalidOperationException("File drops require a live content root.");
        if (!coordinator.IsDragElementInRoot(target))
            throw new InvalidOperationException("File-drop targets must be live elements in the window's outer content root.");
        RetireDetachedFileDropTargets(coordinator);
        if (_fileDropTargets.Any(item => item.Live && ReferenceEquals(item.Target, target)))
            throw new InvalidOperationException("The element already has a file-drop registration.");

        if (!coordinator.UsesBlockLayout && !coordinator.IsDragRegistrationEligible(target, out _))
            throw new InvalidOperationException("Manual file-drop targets must have a current placed control.");

        var registration = new FileDropTargetRegistration(this, target, onDropped);
        _fileDropTargets.Add(registration);
        try
        {
            if (_fileDropRegistration is null)
            {
                var nativeRegistration = new FileDropRegistration(this, nativeDrop);
                _fileDropRegistration = nativeRegistration;
                try { nativeDrop.SetFileDropHandler(nativeRegistration.CanAccept, nativeRegistration.Deliver); }
                catch
                {
                    _fileDropRegistration = null;
                    try { nativeDrop.SetFileDropHandler(null, null); }
                    catch (Exception cleanupError)
                    {
                        try { _native?.CaptureCallbackError(cleanupError); }
                        catch { }
                    }
                    throw;
                }
            }
        }
        catch
        {
            _fileDropTargets.Remove(registration);
            registration.Live = false;
            if (_fileDropRegistration is { Callback: null } nativeRegistration)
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
        registration.ClearCallback();
        try { registration.Disconnect(); }
        catch (Exception error)
        {
            try { _native?.CaptureCallbackError(error); }
            catch { }
        }
        foreach (FileDropTargetRegistration target in _fileDropTargets.ToArray()) target.Dispose();
    }

    private void RetireFileDropTarget(FileDropTargetRegistration registration)
    {
        if (!registration.Live) return;
        registration.Retire();
        _fileDropTargets.Remove(registration);
        if (_fileDropTargets.Count == 0 && _fileDropRegistration is { Callback: null } nativeRegistration)
            nativeRegistration.Disconnect();
    }

    private void RetireFileDropFallback(FileDropFallbackRegistration registration)
    {
        VerifyOwnerThread();
        if (!ReferenceEquals(_fileDropRegistration, registration.Subscription) ||
            !ReferenceEquals(registration.Subscription.FallbackToken, registration)) return;
        registration.Subscription.ClearCallback();
        if (_fileDropTargets.Count == 0) registration.Subscription.Disconnect();
    }

    private void DeliverFileDrop(FileDropRegistration subscription, IReadOnlyList<string> paths, double x, double y)
    {
        if (!CanDeliverFileDrop(subscription, x, y)) return;
        if (_fileDropTargets.Count == 0)
        {
            subscription.Callback?.Invoke(paths);
            return;
        }
        ControlCoordinator? coordinator = _coordinator;
        if (coordinator is null) return;
        bool hasHit = coordinator.TryResolveDragElement(x, y, out UiElement? hit, out _, out _);
        if (!ReferenceEquals(subscription, _fileDropRegistration) || !CanDeliverFileDrop(subscription, x, y)) return;
        if (!ReferenceEquals(coordinator, _coordinator) || !coordinator.HasCompletedDragLayout) return;
        if (hasHit && hit is not null)
        {
            FileDropTargetRegistration? target = null;
            for (UiElement? current = hit; current is not null; current = current.Parent)
            {
                if (!coordinator.TryGetCompletedInputPlacement(current, out LogicalBounds bounds,
                    out _, out LogicalBounds clip) || !bounds.Contains(x, y) || !clip.Contains(x, y)) continue;
                target = _fileDropTargets.FirstOrDefault(item => item.Live && ReferenceEquals(item.Target, current) &&
                    item.Callback is not null && item.Target.AttachmentVersion == item.AttachmentVersion);
                if (target is not null) break;
            }

            if (target is not null)
            {
                if (!ReferenceEquals(subscription, _fileDropRegistration) || !CanDeliverFileDrop(subscription, x, y) ||
                    !ReferenceEquals(coordinator, _coordinator) || !coordinator.HasCompletedDragLayout ||
                    !target.Live || target.Callback is null || target.Target.AttachmentVersion != target.AttachmentVersion ||
                    !coordinator.TryGetCompletedInputPlacement(target.Target, out LogicalBounds targetBounds,
                        out _, out LogicalBounds targetClip) || !targetBounds.Contains(x, y) || !targetClip.Contains(x, y)) return;
                target.Callback?.Invoke(paths);
                return;
            }
        }

        if (ReferenceEquals(subscription, _fileDropRegistration) && CanDeliverFileDrop(subscription, x, y))
            subscription.Callback?.Invoke(paths);
    }

    private void RetireDetachedFileDropTargets(ControlCoordinator coordinator)
    {
        foreach (FileDropTargetRegistration registration in _fileDropTargets.ToArray())
            if (!coordinator.IsDragElementInRoot(registration.Target) ||
                registration.Target.AttachmentVersion != registration.AttachmentVersion)
                RetireFileDropTarget(registration);
    }

    private sealed class FileDropRegistration(UiWindow window, IUiNativeFileDrop native)
    {
        internal Action<IReadOnlyList<string>>? Callback { get; private set; }
        internal FileDropFallbackRegistration? FallbackToken { get; private set; }
        internal void SetCallback(Action<IReadOnlyList<string>> callback, FileDropFallbackRegistration token)
        {
            Callback = callback;
            FallbackToken = token;
        }
        internal void ClearCallback()
        {
            Callback = null;
            FallbackToken = null;
        }
        internal bool CanAccept(double x, double y) => window.CanDeliverFileDrop(this, x, y);
        internal void Deliver(IReadOnlyList<string> paths, double x, double y) =>
            window.DeliverFileDrop(this, paths, x, y);

        internal void Disconnect()
        {
            if (!ReferenceEquals(window._fileDropRegistration, this)) return;
            window._fileDropRegistration = null;
            native.SetFileDropHandler(null, null);
        }
    }

    private sealed class FileDropFallbackRegistration(UiWindow window, FileDropRegistration subscription) : IDisposable
    {
        internal FileDropRegistration Subscription { get; } = subscription;
        public void Dispose() => window.RetireFileDropFallback(this);
    }

    private sealed class FileDropTargetRegistration(UiWindow window, UiElement target,
        Action<IReadOnlyList<string>> callback) : IDisposable
    {
        internal UiElement Target { get; } = target;
        internal Action<IReadOnlyList<string>>? Callback { get; set; } = callback;
        internal long AttachmentVersion { get; } = target.AttachmentVersion;
        internal bool Live = true;
        internal void Retire()
        {
            if (!Live) return;
            Live = false;
            Callback = null;
        }
        public void Dispose()
        {
            window.VerifyOwnerThread();
            window.RetireFileDropTarget(this);
        }
    }
}
