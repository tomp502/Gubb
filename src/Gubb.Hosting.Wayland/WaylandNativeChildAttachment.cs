using System.ComponentModel;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Platform.Wayland;
using static Gubb.Platform.Wayland.WaylandProtocol;

namespace Gubb.Hosting.Wayland;

internal readonly record struct WaylandNativeChildGeometry(
    LogicalBounds Bounds, int PixelWidth, int PixelHeight, double Scale, bool IsDrawable);

internal sealed class WaylandNativeChildAttachment
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly UiContext _context;
    private readonly UiWindow _window;
    private readonly WaylandNativeContext _nativeContext;
    private readonly WaylandNativeWindow _parent;
    private readonly Func<LogicalBounds, LogicalBounds> _arrange;
    private readonly Action<WaylandNativeChildGeometry> _changed;
    private readonly Func<Task> _quiesceWorker;
    private readonly Action _requestWorkerStop;
    private readonly EventHandler<CancelEventArgs> _closeRequested;
    private readonly Action _nativeClosing;
    private nint _surface, _subsurface;
    private WaylandNativeChildGeometry _geometry;
    private WaylandNativeChildGeometry _desiredGeometry;
    private int _desiredX, _desiredY;
    private Task? _quiescenceTask;
    private Task? _workerQuiescenceTask;
    private bool _hasDesiredGeometry, _hasPendingTransition, _quiesced, _staged;
    private bool _closing, _stopRequested, _retired, _destroyed;

    private WaylandNativeChildAttachment(UiContext context, UiWindow window, WaylandNativeWindow parent,
        Func<LogicalBounds, LogicalBounds> arrange, Action<WaylandNativeChildGeometry> changed,
        Func<Task> quiesceWorker, Action requestWorkerStop)
    {
        _context = context;
        _window = window;
        _parent = parent;
        _nativeContext = parent.Context;
        _arrange = arrange;
        _changed = changed;
        _quiesceWorker = quiesceWorker;
        _requestWorkerStop = requestWorkerStop;
        _closeRequested = OnCloseRequested;
        _nativeClosing = OnNativeClosing;
        bool closeSubscribed = false;
        bool nativeClosingRegistered = false;
        bool parentAttached = false;

        try
        {
            _surface = Request(_nativeContext.Compositor, 0, WaylandProtocol.Surface, 4, Arg.P(0));
            if (_surface == 0) throw new InvalidOperationException("wl_compositor.create_surface returned a null child surface.");
            _subsurface = Request(_nativeContext.Subcompositor, 1, Subsurface, 1,
                Arg.P(0), Arg.P(_surface), Arg.P(_parent.Surface));
            if (_subsurface == 0) throw new InvalidOperationException("wl_subcompositor.get_subsurface returned a null subsurface.");

            nint inputRegion = Request(_nativeContext.Compositor, 1, Region, 1, Arg.P(0));
            if (inputRegion == 0) throw new InvalidOperationException("wl_compositor.create_region returned a null input region.");
            try { Request(_surface, 5, args: [Arg.P(inputRegion)]); }
            finally { Destroy(ref inputRegion); }
            Request(_subsurface, 5); // Desynchronised commits let the UI retire the child buffer before parent commits.
            Request(_surface, 6);

            _window.CloseRequested += _closeRequested;
            closeSubscribed = true;
            _window.RegisterNativeClosing(_nativeClosing);
            nativeClosingRegistered = true;
            _parent.AttachNativeChild(this);
            parentAttached = true;
        }
        catch (Exception primary)
        {
            if (parentAttached) _parent.DetachNativeChild(this);
            if (nativeClosingRegistered) _window.UnregisterNativeClosing(_nativeClosing);
            if (closeSubscribed) _window.CloseRequested -= _closeRequested;
            try { DestroyNativeObjects(); }
            catch (Exception cleanup) { _context.RetainUntilProcessExit(this, new AggregateException(primary, cleanup)); }
            throw;
        }
    }

    internal static WaylandNativeChildAttachment Attach(UiContext context, UiWindow window,
        Func<LogicalBounds, LogicalBounds> arrange, Action<WaylandNativeChildGeometry> changed,
        Func<Task> quiesceWorker, Action requestWorkerStop)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(arrange);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(quiesceWorker);
        ArgumentNullException.ThrowIfNull(requestWorkerStop);
        window.ValidateOwner(context);
        if (window.CreationOptions.Frame != UiFrameMode.Native)
            throw new NotSupportedException("Wayland child Vulkan surfaces require an ordinary Native frame window.");
        WaylandNativeWindow parent = window.GetOpenNativeWindow<WaylandNativeWindow>();
        if (parent.Context.Subcompositor == 0)
            throw new NotSupportedException("The compositor does not advertise optional wl_subcompositor support required for a Wayland Vulkan child surface.");
        var attachment = new WaylandNativeChildAttachment(context, window, parent, arrange, changed,
            quiesceWorker, requestWorkerStop);
        attachment.ParentGeometryChanged();
        return attachment;
    }

    internal nint Display { get { VerifyOwner(); return _nativeContext.Display; } }
    internal nint Surface { get { VerifyOwner(); return _surface; } }
    internal WaylandNativeChildGeometry Geometry { get { VerifyOwner(); return _geometry; } }
    internal bool HasPendingTransition => _hasPendingTransition;
    internal bool PrepareParentPaint()
    {
        VerifyOwner();
        if (_destroyed || !_hasPendingTransition) return false;
        if (!_quiesced)
        {
            if (_quiescenceTask is null || !_quiescenceTask.IsCompleted) return false;
            try { _quiescenceTask.GetAwaiter().GetResult(); }
            catch (Exception error)
            {
                RetainIfNotRetired(error);
                return false;
            }
            _quiesced = true;
        }
        if (_closing) return false;
        if (!_staged)
        {
            try
            {
                int scale = checked((int)Math.Round(_desiredGeometry.Scale));
                int logicalWidth = scale > 0 ? checked((int)Math.Round(_desiredGeometry.PixelWidth / (double)scale)) : 0;
                int logicalHeight = scale > 0 ? checked((int)Math.Round(_desiredGeometry.PixelHeight / (double)scale)) : 0;
                nint opaqueRegion = Request(_nativeContext.Compositor, 1, Region, 1, Arg.P(0));
                if (opaqueRegion == 0) throw new InvalidOperationException("wl_compositor.create_region returned a null opaque region.");
                try
                {
                    if (logicalWidth > 0 && logicalHeight > 0)
                        Request(opaqueRegion, 1, args: [Arg.I(0), Arg.I(0), Arg.I(logicalWidth), Arg.I(logicalHeight)]);
                    Request(_surface, 4, args: [Arg.P(opaqueRegion)]);
                }
                finally { Destroy(ref opaqueRegion); }
                Request(_surface, 8, args: [Arg.I(scale)]);
                Request(_surface, 1, args: [Arg.P(0), Arg.I(0), Arg.I(0)]);
                Request(_surface, 6);
                Request(_subsurface, 1, args: [Arg.I(_desiredX), Arg.I(_desiredY)]);
                _staged = true;
            }
            catch (Exception error) { RetainIfNotRetired(error); return false; }
        }
        return true;
    }

    internal void ParentGeometryChanged()
    {
        VerifyOwner();
        if (_destroyed || _closing || _retired) return;
        try
        {
            UiGeometrySnapshot? snapshot = _parent.ReadGeometry();
            if (snapshot is null && !_hasDesiredGeometry)
            {
                _hasDesiredGeometry = true;
                _desiredGeometry = new(default, 0, 0, 1, false);
                Publish(_desiredGeometry);
                return;
            }
            WaylandNativeChildGeometry next = snapshot is null
                ? new(default, 0, 0, 1, false)
                : CreateGeometry(snapshot);
            (double originX, double originY) = snapshot is null ? (0, 0) : _window.ContentSurfaceOrigin(snapshot);
            int nextX = snapshot is null ? 0 : checked((int)Math.Round(next.Bounds.X + originX));
            int nextY = snapshot is null ? 0 : checked((int)Math.Round(next.Bounds.Y + originY));
            bool changed = !_hasDesiredGeometry || !SameGeometry(_desiredGeometry, next) || _desiredX != nextX || _desiredY != nextY;
            if (!changed) return;
            _hasDesiredGeometry = true;
            _desiredGeometry = next;
            _desiredX = nextX;
            _desiredY = nextY;
            _hasPendingTransition = true;
            _staged = false;

            Publish(next with { IsDrawable = false });
            if (_quiescenceTask is null || _quiescenceTask.IsCompleted && _quiesced)
                BeginQuiescence();
            _parent.InvalidateForChildTransition();
        }
        catch (Exception error) { RetainIfNotRetired(error); }
    }

    internal void ParentPaintQueued()
    {
        VerifyOwner();
        if (_destroyed || _closing || !_hasPendingTransition || !_staged || !_quiesced) return;
        _hasPendingTransition = false;
        _quiescenceTask = null;
        _workerQuiescenceTask = null;
        _quiesced = false;
        _staged = false;
        Publish(_desiredGeometry with { IsDrawable = _desiredGeometry.PixelWidth > 0 && _desiredGeometry.PixelHeight > 0 });
    }

    internal void CompleteRetirement()
    {
        VerifyOwner();
        if (_destroyed) return;
        _retired = true;
        try { DestroyNativeObjects(); }
        catch (Exception error)
        {
            _context.RetainUntilProcessExit(this, error);
            throw;
        }
        _destroyed = true;
        _parent.DetachNativeChild(this);
        _window.CloseRequested -= _closeRequested;
        _window.UnregisterNativeClosing(_nativeClosing);
        if (_closing) _window.RequestClose();
    }

    internal void RetainIfNotRetired(Exception? error = null)
    {
        VerifyOwner();
        if (_retired || _destroyed) return;
        _closing = true;
        RequestWorkerStop();
        _context.RetainUntilProcessExit(this, error ?? new InvalidOperationException(
            "Wayland Vulkan child completion is unknown; native child objects are retained until process exit."));
    }

    private WaylandNativeChildGeometry CreateGeometry(UiGeometrySnapshot snapshot)
    {
        LogicalBounds viewport = _window.Geometry?.ContentBounds ?? snapshot.Public.ContentBounds;
        LogicalBounds bounds = _arrange(viewport);
        double scale = snapshot.Public.Scale;
        if (!double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) || !double.IsFinite(bounds.Width) ||
            !double.IsFinite(bounds.Height) || !double.IsFinite(scale) || scale <= 0)
            throw new InvalidOperationException("The Wayland child arrangement returned non-finite geometry.");
        int logicalWidth = bounds.Width <= 0 ? 0 : checked((int)Math.Round(bounds.Width));
        int logicalHeight = bounds.Height <= 0 ? 0 : checked((int)Math.Round(bounds.Height));
        int integerScale = checked((int)Math.Round(scale));
        int width = checked(logicalWidth * integerScale);
        int height = checked(logicalHeight * integerScale);
        return new(bounds, width, height, scale, width > 0 && height > 0);
    }

    private void BeginQuiescence()
    {
        if (_closing || _destroyed) return;
        _quiesced = false;
        try
        {
            Task task = _quiesceWorker() ?? throw new InvalidOperationException("The Wayland child quiescence callback returned no task.");
            _workerQuiescenceTask = task;
            _quiescenceTask = task.WaitAsync(TimeSpan.FromSeconds(5));
            _ = _quiescenceTask.ContinueWith(static (_, state) => ((WaylandNativeContext)state!).Wake(), _nativeContext,
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        catch (Exception error) { RetainIfNotRetired(error); }
    }

    private void Publish(WaylandNativeChildGeometry geometry)
    {
        if (_geometry == geometry) return;
        _geometry = geometry;
        try { _changed(geometry); }
        catch (Exception error) { RetainIfNotRetired(error); }
    }

    private void OnCloseRequested(object? sender, CancelEventArgs args)
    {
        if (_destroyed) return;
        args.Cancel = true;
        _closing = true;
        RequestWorkerStop();
    }

    private void OnNativeClosing()
    {
        if (_destroyed) return;
        _closing = true;
        RequestWorkerStop();
        RetainIfNotRetired(new InvalidOperationException(
            "The Wayland parent is closing before Vulkan child retirement."));
    }

    private void RequestWorkerStop()
    {
        if (_stopRequested) return;
        _stopRequested = true;
        try { _requestWorkerStop(); }
        catch (Exception error) { RetainIfNotRetired(error); }
    }

    private void DestroyNativeObjects()
    {
        Destroy(ref _subsurface);
        Destroy(ref _surface);
    }

    private static bool SameGeometry(WaylandNativeChildGeometry left, WaylandNativeChildGeometry right) =>
        left.Bounds == right.Bounds && left.PixelWidth == right.PixelWidth && left.PixelHeight == right.PixelHeight && left.Scale == right.Scale;

    private void VerifyOwner()
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The Wayland child attachment is owner-thread-only.");
    }
}
