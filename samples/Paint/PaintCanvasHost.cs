using Gubb.Controls;
using Gubb.Hosting.Vulkan;
#if WINDOWS
using Gubb.Hosting.Win32;
#endif

namespace Gubb.Paint;

internal sealed class PaintCanvasHost : IDisposable
{
    private readonly HostedVulkanControl? _vulkanCanvas;
    private bool _inTree;
#if WINDOWS
    private readonly Func<PaintVulkanSnapshot> _captureSnapshot;
    private GdiPaintCanvasControl? _gdiCanvas;
    private PaintVulkanProducer? _producer;
    private readonly object _gate = new();
    private PaintVulkanSnapshot? _pendingSnapshot;
    private long _generation;
    private bool _producerReady;
    private bool _disposed;
#endif

#if WINDOWS
    internal Control Element => (Control?)_vulkanCanvas ?? _gdiCanvas!;
#else
    internal Control Element => _vulkanCanvas!;
#endif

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

#if WINDOWS
        _captureSnapshot = captureSnapshot;
        if (!useGdi)
        {
            _vulkanCanvas = CreateVulkanCanvas(draw);
            return;
        }

        CreateGdiCanvas(recordSnapshot);
#else
        if (useGdi)
            throw new PlatformNotSupportedException("The GDI paint canvas is available only on Windows.");

        _vulkanCanvas = CreateVulkanCanvas(draw);
#endif
    }

    private HostedVulkanControl CreateVulkanCanvas(Action<VulkanDrawContext> draw)
    {
        var canvas = new HostedVulkanControl(_ => { }, draw, _ => { });
        canvas.PointerPressed += OnVulkanPointerPressed;
        canvas.PointerMoved += OnVulkanPointerMoved;
        canvas.PointerReleased += OnVulkanPointerReleased;
        canvas.PointerCancelled += OnVulkanPointerCancelled;
        return canvas;
    }

#if WINDOWS
    private void CreateGdiCanvas(Action<PaintVulkanSnapshotDrawContext> recordSnapshot)
    {
        var canvas = new GdiPaintCanvasControl();
        _gdiCanvas = canvas;
        canvas.DrawableChanged += OnDrawableChanged;
        canvas.PointerPressed += OnGdiPointerPressed;
        canvas.PointerMoved += OnGdiPointerMoved;
        canvas.PointerReleased += OnGdiPointerReleased;
        canvas.PointerCancelled += OnGdiPointerCancelled;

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
            canvas.DrawableChanged -= OnDrawableChanged;
            canvas.PointerPressed -= OnGdiPointerPressed;
            canvas.PointerMoved -= OnGdiPointerMoved;
            canvas.PointerReleased -= OnGdiPointerReleased;
            canvas.PointerCancelled -= OnGdiPointerCancelled;
            canvas.Dispose();
            throw;
        }
    }
#endif

    internal void RequestRedraw()
    {
        if (_vulkanCanvas is not null)
        {
            _vulkanCanvas.RequestRedraw();
            return;
        }

#if WINDOWS
        SubmitSnapshot(_captureSnapshot());
#endif
    }

    internal void MarkAddedToTree()
    {
        _inTree = true;
    }

    private void OnVulkanPointerPressed(object? sender, HostedVulkanPointerEventArgs args) => PointerPressed?.Invoke(this, args);
    private void OnVulkanPointerMoved(object? sender, HostedVulkanPointerEventArgs args) => PointerMoved?.Invoke(this, args);
    private void OnVulkanPointerReleased(object? sender, HostedVulkanPointerEventArgs args) => PointerReleased?.Invoke(this, args);
    private void OnVulkanPointerCancelled(object? sender, EventArgs args) => PointerCancelled?.Invoke(this, args);

#if WINDOWS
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
                _pendingSnapshot is not { } pending)
                return;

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
            return;
        }

        if (state is PaintVulkanProducerState.Unavailable or PaintVulkanProducerState.DeviceLost or
            PaintVulkanProducerState.Retiring or PaintVulkanProducerState.Retired or
            PaintVulkanProducerState.Retained or PaintVulkanProducerState.Failed)
        {
            lock (_gate) _producerReady = false;
        }
    }

    private void OnGdiPointerPressed(object? sender, GdiPaintPointerEventArgs args) => PointerPressed?.Invoke(this, new(args.X, args.Y));
    private void OnGdiPointerMoved(object? sender, GdiPaintPointerEventArgs args) => PointerMoved?.Invoke(this, new(args.X, args.Y));
    private void OnGdiPointerReleased(object? sender, GdiPaintPointerEventArgs args) => PointerReleased?.Invoke(this, new(args.X, args.Y));
    private void OnGdiPointerCancelled(object? sender, EventArgs args) => PointerCancelled?.Invoke(this, args);
#endif

    public void Dispose()
    {
#if WINDOWS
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
#endif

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
