using System.Threading;
using Gubb.Assets;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Ui;

namespace Gubb.Hosting.Win32;

internal sealed class GdiPaintPointerEventArgs(double x, double y) : EventArgs
{
    internal double X { get; } = x;
    internal double Y { get; } = y;
}

internal sealed class FixedGdiPaintCanvasBinding(GdiPaintCanvasControl control,
    Action<FixedGdiPaintCanvasBinding> released) : IUiContentBinding, IUiCanvasContentBinding
{
    private readonly object _gate = new();
    private bool _released, _sealed, _attached, _drawable;
    private UiPostHandle? _posts;
    private Action? _suspend;
    private PendingFrame? _pending;
    private int _wakePending;
    private long _generation;
    private long _lastDeliveredRevision = -1;

    public Control? ContinuousControl => control;

    public void ValidateAttachment(Control candidate)
    {
        lock (_gate)
            if (_released || !ReferenceEquals(control, candidate))
                throw new InvalidOperationException("The GDI canvas is reserved for another window or has retired.");
    }

    public void ReleaseReservation()
    {
        SealWake();
        lock (_gate)
        {
            if (_released) return;
            _released = true;
        }
        released(this);
    }

    public void Connect(UiPostHandle posts, Action invalidate)
    {
        ArgumentNullException.ThrowIfNull(posts);
        ArgumentNullException.ThrowIfNull(invalidate);
        lock (_gate)
        {
            if (_sealed) return;
            _posts = posts;
        }
    }

    public void SetSuspend(Action suspend)
    {
        ArgumentNullException.ThrowIfNull(suspend);
        lock (_gate) if (!_sealed) _suspend = suspend;
    }

    public void SetDrawable(bool drawable)
    {
        Action? suspend = null;
        long generation;
        lock (_gate)
        {
            if (_sealed) return;
            if (_drawable == drawable) return;
            _drawable = drawable;
            if (!drawable)
            {
                _pending = null;
                suspend = _suspend;
                _generation = checked(_generation + 1);
                _lastDeliveredRevision = -1;
            }
            generation = _generation;
        }
        suspend?.Invoke();
        control.NotifyCanvasDrawableChanged(drawable, generation);
    }

    public bool IsDrawable { get { lock (_gate) return _drawable; } }
    internal long Generation { get { lock (_gate) return _generation; } }

    public void SealWake()
    {
        lock (_gate)
        {
            _sealed = true;
            _pending = null;
            _suspend = null;
            _posts = null;
            Interlocked.Exchange(ref _wakePending, 0);
        }
    }

    public void Suspend()
    {
        Action? suspend;
        long generation;
        bool wasActive;
        lock (_gate)
        {
            wasActive = _attached || _drawable;
            _attached = false;
            _drawable = false;
            _pending = null;
            suspend = _sealed ? null : _suspend;
            if (wasActive)
            {
                _generation = checked(_generation + 1);
                _lastDeliveredRevision = -1;
            }
            generation = _generation;
        }
        suspend?.Invoke();
        if (wasActive) control.NotifyCanvasDrawableChanged(false, generation);
    }

    internal void Attach()
    {
        lock (_gate) if (!_sealed) _attached = true;
    }

    internal void SetGeneration(long generation)
    {
        lock (_gate)
        {
            if (_generation == generation) return;
            _generation = generation;
            _lastDeliveredRevision = -1;
            _pending = null;
        }
    }

    internal bool Publish(long revision, long generation, int width, int height, ReadOnlyMemory<byte> rgba)
    {
        UiPostHandle? posts;
        lock (_gate)
        {
            if (_sealed || !_attached || !_drawable || _posts is null || generation != _generation ||
                revision <= _lastDeliveredRevision || rgba.Length != checked(width * height * 4)) return false;
            if (_pending is null || generation != _pending.Generation || revision > _pending.Revision)
                _pending = new PendingFrame(revision, generation, width, height, rgba);
            if (Interlocked.Exchange(ref _wakePending, 1) != 0) return true;
            posts = _posts;
        }
        if (posts.TryPost(DrainWake)) return true;
        lock (_gate) Interlocked.Exchange(ref _wakePending, 0);
        return false;
    }

    private void DrainWake()
    {
        PendingFrame? frame;
        lock (_gate)
        {
            Interlocked.Exchange(ref _wakePending, 0);
            frame = !_sealed && _attached && _drawable && _pending is { } pending && pending.Generation == _generation
                ? pending : null;
            _pending = null;
            if (frame is not null) _lastDeliveredRevision = frame.Revision;
        }
        if (frame is null) return;
        control.ApplyFrame(frame.Generation, frame.Width, frame.Height, frame.Rgba.Span);
    }

    private sealed record PendingFrame(long Revision, long Generation, int Width, int Height, ReadOnlyMemory<byte> Rgba);
}

/// <summary>A private GDI presentation target for immutable Paint readback frames.</summary>
internal sealed class GdiPaintCanvasControl : Control, IUiWindowBoundControl, IControlPointerGestureTarget
{
    private FixedGdiPaintCanvasBinding? _reservation;
    private DecodedRasterImage? _frame;
    private long _generation;

    internal event EventHandler<GdiPaintPointerEventArgs>? PointerPressed;
    internal event EventHandler<GdiPaintPointerEventArgs>? PointerMoved;
    internal event EventHandler<GdiPaintPointerEventArgs>? PointerReleased;
    internal event EventHandler? PointerCancelled;
    internal event Action<bool, long>? DrawableChanged;

    bool IControlPointerGestureTarget.HasPointerPressedHandler => PointerPressed is not null;
    void IControlPointerGestureTarget.RaisePointerPressed(double x, double y) => PointerPressed?.Invoke(this, new(x, y));
    void IControlPointerGestureTarget.RaisePointerMoved(double x, double y) => PointerMoved?.Invoke(this, new(x, y));
    void IControlPointerGestureTarget.RaisePointerReleased(double x, double y) => PointerReleased?.Invoke(this, new(x, y));
    void IControlPointerGestureTarget.RaisePointerCancelled() => PointerCancelled?.Invoke(this, EventArgs.Empty);

    internal FixedGdiPaintCanvasBinding Reserve()
    {
        VerifyOwnerThread();
        if (IsDisposed || IsAttached || Volatile.Read(ref _reservation) is not null)
            throw new InvalidOperationException("The GDI canvas is disposed, attached, or already reserved.");
        var binding = new FixedGdiPaintCanvasBinding(this, releasedBinding =>
        {
            if (ReferenceEquals(Volatile.Read(ref _reservation), releasedBinding))
                Volatile.Write(ref _reservation, null);
        });
        binding.SetGeneration(_generation);
        Volatile.Write(ref _reservation, binding);
        return binding;
    }

    internal void SetGeneration(long generation)
    {
        VerifyOwnerThread();
        Volatile.Write(ref _generation, generation);
        Volatile.Read(ref _reservation)?.SetGeneration(generation);
    }

    internal long Generation => Volatile.Read(ref _reservation)?.Generation ?? Volatile.Read(ref _generation);
    internal bool IsDrawable => Volatile.Read(ref _reservation)?.IsDrawable == true;

    internal void NotifyCanvasDrawableChanged(bool drawable, long generation)
    {
        VerifyOwnerThread();
        Volatile.Write(ref _generation, generation);
        DrawableChanged?.Invoke(drawable, generation);
    }

    internal bool PublishFrame(long revision, long generation, int width, int height, ReadOnlyMemory<byte> rgba)
    {
        FixedGdiPaintCanvasBinding? binding = Volatile.Read(ref _reservation);
        return binding?.Publish(revision, generation, width, height, rgba) == true;
    }

    internal void ApplyFrame(long generation, int width, int height, ReadOnlySpan<byte> rgba)
    {
        VerifyOwnerThread();
        if (IsDisposed || !IsAttached || generation != Volatile.Read(ref _generation)) return;
        _frame = new DecodedRasterImage(width, height, rgba);
        NotifyChanged(UiChangeKind.Paint);
    }

    internal override void OnAttached()
    {
        base.OnAttached();
        FixedGdiPaintCanvasBinding binding = UiRendering.RequireWindowBinding(this) as FixedGdiPaintCanvasBinding
            ?? throw new InvalidOperationException("The window does not own this GDI canvas.");
        if (!ReferenceEquals(binding, Volatile.Read(ref _reservation))) throw new InvalidOperationException("The GDI canvas is not reserved by this window.");
        binding.Attach();
    }

    internal override void OnDetaching()
    {
        Volatile.Read(ref _reservation)?.Suspend();
        _frame = null;
        base.OnDetaching();
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) => new CanvasDrawing(_frame);

    private sealed record CanvasDrawing(DecodedRasterImage? Image) : ControlDrawing
    {
        internal override void Draw(IControlDrawingContext context, double width, double height)
        {
            if (context is not GdiDrawingContext)
                throw new NotSupportedException("The Paint GDI canvas requires the Win32 GDI renderer.");
            if (Image is not null) context.DrawImage(Image, new LogicalBounds(0, 0, width, height));
        }
    }
}
