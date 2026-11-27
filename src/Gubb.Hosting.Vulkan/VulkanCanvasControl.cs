using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Rendering.Vulkan;
using Silk.NET.Vulkan;

namespace Gubb.Hosting.Vulkan;

internal sealed class FixedVulkanCanvasBinding(VulkanCanvasControl control, Action<FixedVulkanCanvasBinding> released)
    : IUiContentBinding, IUiCanvasContentBinding
{
    private bool _released, _sealed;
    private bool _attached, _drawable;
    private object _wakeGate = new();
    private UiPostHandle? _posts;
    private Action? _invalidate, _suspend;
    private int _wakePending;
    internal VulkanCanvasRegistration Registration => control.Registration;
    public Control? ContinuousControl => control;
    public void ValidateAttachment(Control candidate)
    {
        if (_released || !ReferenceEquals(control, candidate))
            throw new InvalidOperationException("This Vulkan canvas is reserved for another window or has retired.");
    }
    public void ReleaseReservation() { if (_released) return; SealWake(); _released = true; released(this); }
    public void Connect(UiPostHandle posts, Action invalidate)
    {
        lock (_wakeGate)
        {
            _posts = posts;
            _invalidate = invalidate;
            Registration.ImageReady = SignalImageReady;
        }
    }
    public void SetSuspend(Action suspend) { lock (_wakeGate) if (!_sealed) _suspend = suspend; }
    public void SealWake()
    {
        lock (_wakeGate)
        {
            _sealed = true;
            Registration.ImageReady = null;
            _suspend = null;
            _posts = null;
            _invalidate = null;
            Interlocked.Exchange(ref _wakePending, 0);
        }
    }
    public void Suspend()
    {
        Action? suspend;
        lock (_wakeGate) { _attached = false; suspend = _sealed ? null : _suspend; }
        suspend?.Invoke();
    }
    public void SetDrawable(bool drawable)
    {
        Action? suspend = null;
        lock (_wakeGate) { _drawable = drawable; if (!drawable && !_sealed) suspend = _suspend; }
        suspend?.Invoke();
    }
    public bool IsDrawable { get { lock (_wakeGate) return _drawable; } }
    internal void Attach() { lock (_wakeGate) _attached = true; }
    internal bool IsActive { get { lock (_wakeGate) return !_sealed && _attached && _drawable; } }
    private void SignalImageReady()
    {
        UiPostHandle? posts;
        lock (_wakeGate)
        {
            if (_sealed || !_attached || !_drawable || _posts is null || Interlocked.Exchange(ref _wakePending, 1) != 0) return;
            posts = _posts;
        }
        if (!posts.TryPost(DrainWake)) Interlocked.Exchange(ref _wakePending, 0);
    }
    private void DrainWake()
    {
        Action? invalidate = null;
        lock (_wakeGate)
        {
            Interlocked.Exchange(ref _wakePending, 0);
            if (!_sealed && _attached && _drawable) invalidate = _invalidate;
        }
        invalidate?.Invoke();
    }
}

/// <summary>Draws application Vulkan content in one Gubb control's clipped canvas region.</summary>
/// <remarks>Callbacks run on Gubb's Vulkan worker. The application owns resources it creates; callbacks must not submit, present, or end Gubb's render pass.</remarks>
public sealed class VulkanCanvasControl : Control, IUiWindowBoundControl
{
    private FixedVulkanCanvasBinding? _reservation;
    private readonly VulkanCanvasRegistration _registration;

    public VulkanCanvasControl(Action<VulkanCanvasResourceContext> create, Action<VulkanCanvasDrawContext> draw,
        Action<VulkanCanvasReleaseContext> release)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(release);
        _registration = new VulkanCanvasRegistration(
            resources => create(new VulkanCanvasResourceContext(resources)),
            operation => draw(new VulkanCanvasDrawContext(operation)),
            operation => release(new VulkanCanvasReleaseContext(operation)));
    }

    internal VulkanCanvasRegistration Registration => _registration;
    internal FixedVulkanCanvasBinding Reserve()
    {
        VerifyOwnerThread();
        if (IsDisposed || IsAttached || _reservation is not null)
            throw new InvalidOperationException("The Vulkan canvas is disposed, attached, or already reserved.");
        return _reservation = new FixedVulkanCanvasBinding(this, binding => { if (ReferenceEquals(_reservation, binding)) _reservation = null; });
    }
    internal override void OnAttached()
    {
        base.OnAttached();
        FixedVulkanCanvasBinding binding = UiRendering.RequireWindowBinding(this) as FixedVulkanCanvasBinding
            ?? throw new InvalidOperationException("The window does not own this Vulkan canvas.");
        if (!ReferenceEquals(binding, _reservation)) throw new InvalidOperationException("The Vulkan canvas is not reserved by this window.");
        binding.Attach();
    }
    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) => new CanvasDrawing(_registration, _reservation);
    internal override void OnDetaching() { _reservation?.Suspend(); base.OnDetaching(); }
    private sealed record CanvasDrawing(VulkanCanvasRegistration Registration, FixedVulkanCanvasBinding? Binding) : ControlDrawing
    {
        internal override void Draw(IControlDrawingContext context, double width, double height)
        {
            if (context is not VulkanDrawingContext vulkan)
                throw new NotSupportedException("Vulkan canvas controls require the Vulkan drawing backend.");
            if (Binding?.IsActive == true) vulkan.AddCanvas(Registration);
        }
    }
}

public sealed class VulkanCanvasResourceContext
{
    private readonly VulkanCanvasResources _resources;
    internal VulkanCanvasResourceContext(VulkanCanvasResources resources) => _resources = resources;
    public Vk Api => _resources.Api;
    public PhysicalDevice PhysicalDevice => _resources.PhysicalDevice;
    public Device Device => _resources.Device;
    public RenderPass RenderPass => _resources.RenderPass;
    public long Generation => _resources.Generation;
    public Format ColourFormat => _resources.ColourFormat;
    public Extent2D PixelSize => _resources.PixelSize;
}

public sealed class VulkanCanvasDrawContext
{
    private readonly VulkanCanvasDraw _operation;
    private readonly VulkanCanvasResourceContext _resources;
    internal VulkanCanvasDrawContext(VulkanCanvasDraw operation) { _operation = operation; _resources = new(operation.Resources); }
    public VulkanCanvasResourceContext Resources => _resources;
    public CommandBuffer CommandBuffer => _operation.CommandBuffer;
    public CancellationToken CancellationToken => _operation.CancellationToken;
}

public enum VulkanCanvasReleaseReason { Retired, CreationFailed, DeviceLost }

public sealed class VulkanCanvasReleaseContext
{
    private readonly VulkanCanvasRelease _operation;
    private readonly VulkanCanvasResourceContext _resources;
    internal VulkanCanvasReleaseContext(VulkanCanvasRelease operation) { _operation = operation; _resources = new(operation.Resources); }
    public VulkanCanvasResourceContext Resources => _resources;
    public VulkanCanvasReleaseReason Reason => (VulkanCanvasReleaseReason)_operation.Reason;
}
