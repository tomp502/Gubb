using Gubb.Controls;
using Gubb.Hosting.Vulkan;
using Gubb.Hosting.Win32;

namespace Gubb.Paint;

internal sealed class PaintCanvasHost : IDisposable
{
    private readonly Func<PaintVulkanSnapshot> _captureSnapshot;
    private readonly HostedVulkanControl? _vulkanCanvas;
    private readonly GdiPaintCanvasControl? _gdiCanvas;
    private readonly PaintVulkanProducer? _producer;
    private readonly object _gate = new();
    private PaintVulkanSnapshot? _pendingSnapshot;
    private long _generation;
    private bool _producerReady;
    private bool _disposed;
    private bool _inTree;

    internal Control Element => (Control?)_vulkanCanvas ?? _gdiCanvas!;

    internal event EventHandler<HostedVulkanPointerEventArgs>? PointerPressed;
    internal event EventHandler<HostedVulkanPointerEventArgs>? PointerMoved;
    internal event EventHandler<HostedVulkanPointerEventArgs>? PointerReleased;
    internal event EventHandler? PointerCancelled;

    internal PaintCanvasHost(bool useGdi, Func<PaintVulkanSnapshot> captureSnapshot,
        Action<VulkanDrawContext> draw, Action<PaintVulkanSnapshotDrawContext> recordSnapshot)
    {
        ArgumentNullException.ThrowIfNull(captureSnapshot);
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(recordSnapshot);
        _captureSnapshot = captureSnapshot;

        if (!useGdi)
        {
            _vulkanCanvas = new HostedVulkanControl(_ => { }, draw, _ => { });
            _vulkanCanvas.PointerPressed += OnVulkanPointerPressed;
            _vulkanCanvas.PointerMoved += OnVulkanPointerMoved;
            _vulkanCanvas.PointerReleased += OnVulkanPointerReleased;
            _vulkanCanvas.PointerCancelled += OnVulkanPointerCancelled;
            return;
        }

        _gdiCanvas = new GdiPaintCanvasControl();
        _gdiCanvas.DrawableChanged += OnDrawableChanged;
        _gdiCanvas.PointerPressed += OnGdiPointerPressed;
        _gdiCanvas.PointerMoved += OnGdiPointerMoved;
        _gdiCanvas.PointerReleased += OnGdiPointerReleased;
        _gdiCanvas.PointerCancelled += OnGdiPointerCancelled;
        try
        {
            _producer = new PaintVulkanProducer(recordSnapshot, OnFrameReady, OnProducerStateChanged);
            _ = _producer.Retirement.ContinueWith(static task =>
            {
                if (task.Status != TaskStatus.RanToCompletion || task.Result.Status != PaintVulkanRetirementStatus.Retired)
                    Console.Error.WriteLine($"Paint GDI readback producer retirement: {task.Status}; {task.Exception?.GetBaseException() ?? (task.Status == TaskStatus.RanToCompletion ? task.Result.Error : null)}");
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        catch
        {
            _gdiCanvas.DrawableChanged -= OnDrawableChanged;
            _gdiCanvas.Dispose();
            throw;
        }
    }

    internal void RequestRedraw()
    {
        if (_vulkanCanvas is not null)
        {
            _vulkanCanvas.RequestRedraw();
            return;
        }

        SubmitSnapshot(_captureSnapshot());
    }

    internal void MarkAddedToTree() => _inTree = true;

    private void OnDrawableChanged(bool drawable, long generation)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _generation = generation;
            _pendingSnapshot = drawable ? _captureSnapshot() : null;
        }
        if (drawable) TrySubmitPending();
    }

    private void SubmitSnapshot(PaintVulkanSnapshot snapshot)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pendingSnapshot = snapshot;
            _generation = _gdiCanvas?.Generation ?? 0;
        }
        TrySubmitPending();
    }

    private void TrySubmitPending()
    {
        PaintVulkanSnapshot snapshot;
        long generation;
        PaintVulkanProducer producer;
        lock (_gate)
        {
            if (_disposed || !_producerReady || _producer is null || _gdiCanvas?.IsDrawable != true ||
                _pendingSnapshot is not { } pending) return;
            snapshot = pending;
            generation = _generation;
            producer = _producer;
        }

        bool submitted = producer.Submit(snapshot, generation);
        if (!submitted) return;
        lock (_gate)
        {
            if (_pendingSnapshot is { } pending && pending.Revision == snapshot.Revision &&
                ReferenceEquals(pending.Pixels, snapshot.Pixels))
                _pendingSnapshot = null;
        }
    }

    private void OnFrameReady(PaintVulkanReadback frame) =>
        _gdiCanvas?.PublishFrame(frame.Revision, frame.Generation, checked((int)frame.Width), checked((int)frame.Height), frame.Rgba8);

    private void OnProducerStateChanged(PaintVulkanProducerState state, Exception? error)
    {
        if (error is not null && state is (PaintVulkanProducerState.Unavailable or PaintVulkanProducerState.DeviceLost or
            PaintVulkanProducerState.Retained or PaintVulkanProducerState.Failed))
            Console.Error.WriteLine($"Paint GDI readback producer {state}: {error}");
        if (state == PaintVulkanProducerState.Ready)
        {
            lock (_gate) _producerReady = true;
            TrySubmitPending();
        }
        else if (state is PaintVulkanProducerState.Unavailable or PaintVulkanProducerState.DeviceLost or
                 PaintVulkanProducerState.Retiring or PaintVulkanProducerState.Retired or
                 PaintVulkanProducerState.Retained or PaintVulkanProducerState.Failed)
        {
            lock (_gate) _producerReady = false;
        }
    }

    private void OnVulkanPointerPressed(object? sender, HostedVulkanPointerEventArgs args) => PointerPressed?.Invoke(this, args);
    private void OnVulkanPointerMoved(object? sender, HostedVulkanPointerEventArgs args) => PointerMoved?.Invoke(this, args);
    private void OnVulkanPointerReleased(object? sender, HostedVulkanPointerEventArgs args) => PointerReleased?.Invoke(this, args);
    private void OnVulkanPointerCancelled(object? sender, EventArgs args) => PointerCancelled?.Invoke(this, args);
    private void OnGdiPointerPressed(object? sender, GdiPaintPointerEventArgs args) => PointerPressed?.Invoke(this, new(args.X, args.Y));
    private void OnGdiPointerMoved(object? sender, GdiPaintPointerEventArgs args) => PointerMoved?.Invoke(this, new(args.X, args.Y));
    private void OnGdiPointerReleased(object? sender, GdiPaintPointerEventArgs args) => PointerReleased?.Invoke(this, new(args.X, args.Y));
    private void OnGdiPointerCancelled(object? sender, EventArgs args) => PointerCancelled?.Invoke(this, args);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pendingSnapshot = null;
        }
        if (_gdiCanvas is not null)
        {
            _gdiCanvas.DrawableChanged -= OnDrawableChanged;
            _gdiCanvas.PointerPressed -= OnGdiPointerPressed;
            _gdiCanvas.PointerMoved -= OnGdiPointerMoved;
            _gdiCanvas.PointerReleased -= OnGdiPointerReleased;
            _gdiCanvas.PointerCancelled -= OnGdiPointerCancelled;
            _producer?.Seal();
            if (_producer is not null && !_producer.Retirement.Wait(TimeSpan.FromSeconds(3)))
                Console.Error.WriteLine("Paint GDI readback producer did not retire within three seconds after window shutdown; its native graph remains owned by the background producer.");
            if (!_inTree && !_gdiCanvas.IsDisposed) _gdiCanvas.Dispose();
        }
        if (_vulkanCanvas is not null)
        {
            _vulkanCanvas.PointerPressed -= OnVulkanPointerPressed;
            _vulkanCanvas.PointerMoved -= OnVulkanPointerMoved;
            _vulkanCanvas.PointerReleased -= OnVulkanPointerReleased;
            _vulkanCanvas.PointerCancelled -= OnVulkanPointerCancelled;
            if (!_inTree && !_vulkanCanvas.IsDisposed) _vulkanCanvas.Dispose();
        }
    }
}
