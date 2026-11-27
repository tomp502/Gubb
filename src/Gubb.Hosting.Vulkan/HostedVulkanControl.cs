using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Rendering.Vulkan;
using Gubb.Ui;
using Silk.NET.Vulkan;

namespace Gubb.Hosting.Vulkan;

public sealed class HostedVulkanPointerEventArgs(double x, double y) : EventArgs
{
    public double X { get; } = x;
    public double Y { get; } = y;
}

internal sealed class FixedHostedVulkanBinding(Control control, HostedVulkanRegistration registration,
    Action<FixedHostedVulkanBinding> released) : IUiContentBinding
{
    private bool _released;
    public Control? ContinuousControl => control;
    internal HostedVulkanRegistration Registration { get; } = registration;
    public void ValidateAttachment(Control candidate)
    {
        if (_released || !ReferenceEquals(control, candidate))
            throw new InvalidOperationException("This hosted Vulkan control is reserved for another window or has retired.");
    }
    public void ReleaseReservation() { if (_released) return; _released = true; released(this); }
}

/// <summary>Records application Vulkan commands inside Gubb's active render pass.</summary>
public sealed class HostedVulkanControl : Control, IUiWindowBoundControl, IUiContinuousRenderControl, IControlPointerGestureTarget
{
    private readonly HostedVulkanRegistration _registration;
    private bool _continuousRendering;
    private FixedHostedVulkanBinding? _reservation;

    public event EventHandler<HostedVulkanPointerEventArgs>? PointerPressed;
    public event EventHandler<HostedVulkanPointerEventArgs>? PointerMoved;
    public event EventHandler<HostedVulkanPointerEventArgs>? PointerReleased;
    public event EventHandler? PointerCancelled;

    bool IControlPointerGestureTarget.RequiresEnabledControl => true;
    bool IControlPointerGestureTarget.HasPointerPressedHandler => PointerPressed is not null;
    void IControlPointerGestureTarget.RaisePointerPressed(double x, double y) =>
        PointerPressed?.Invoke(this, new HostedVulkanPointerEventArgs(x, y));
    void IControlPointerGestureTarget.RaisePointerMoved(double x, double y) =>
        PointerMoved?.Invoke(this, new HostedVulkanPointerEventArgs(x, y));
    void IControlPointerGestureTarget.RaisePointerReleased(double x, double y) =>
        PointerReleased?.Invoke(this, new HostedVulkanPointerEventArgs(x, y));
    void IControlPointerGestureTarget.RaisePointerCancelled() => PointerCancelled?.Invoke(this, EventArgs.Empty);

    public HostedVulkanControl(Action<VulkanResourceContext> create, Action<VulkanDrawContext> draw,
        Action<VulkanReleaseContext> release)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(release);
        _registration = new HostedVulkanRegistration(
            resources => create(new VulkanResourceContext(resources)),
            operation => draw(new VulkanDrawContext(operation)),
            operation => release(new VulkanReleaseContext(operation)));
    }

    public bool ContinuousRendering
    {
        get { VerifyOwnerThread(); return _continuousRendering; }
        set
        {
            VerifyOwnerThread();
            if (_continuousRendering == value) return;
            _continuousRendering = value;
            NotifyChanged(UiChangeKind.Paint);
        }
    }

    public void RequestRedraw()
    {
        VerifyOwnerThread();
        NotifyChanged(UiChangeKind.Paint);
    }

    internal FixedHostedVulkanBinding Reserve()
    {
        VerifyOwnerThread();
        if (IsDisposed || IsAttached || _reservation is not null)
            throw new InvalidOperationException("The hosted Vulkan control is disposed, attached, or already reserved.");
        var binding = new FixedHostedVulkanBinding(this, _registration, ReleaseReservation);
        _reservation = binding;
        return binding;
    }

    private void ReleaseReservation(FixedHostedVulkanBinding binding)
    {
        if (ReferenceEquals(_reservation, binding)) _reservation = null;
    }

    internal override void OnAttached()
    {
        base.OnAttached();
        FixedHostedVulkanBinding binding = UiRendering.RequireWindowBinding(this) as FixedHostedVulkanBinding
            ?? throw new InvalidOperationException("The window does not own this hosted Vulkan control.");
        if (!ReferenceEquals(binding, _reservation))
            throw new InvalidOperationException("The hosted Vulkan control is not reserved by this window.");
    }

    internal override ControlDrawing CaptureDrawing(ControlDrawingCaptureContext context = default) =>
        new HostedDrawing(_registration);

    private sealed record HostedDrawing(HostedVulkanRegistration Registration) : ControlDrawing
    {
        internal override void Draw(IControlDrawingContext context, double width, double height)
        {
            if (context is not VulkanDrawingContext vulkan)
                throw new NotSupportedException("Hosted Vulkan controls require the Vulkan drawing backend.");
            vulkan.AddHostedCallback(Registration);
        }
    }
}

public sealed class VulkanResourceContext
{
    private readonly HostedVulkanResources _resources;
    internal VulkanResourceContext(HostedVulkanResources resources) => _resources = resources;
    public Vk Api => _resources.Api;
    public Instance Instance => _resources.Instance;
    public PhysicalDevice PhysicalDevice => _resources.PhysicalDevice;
    public Device Device => _resources.Device;
    public RenderPass RenderPass => _resources.RenderPass;
    public long Generation => _resources.Generation;
    public Format ColourFormat => _resources.ColourFormat;
    public ColorSpaceKHR ColourSpace => _resources.ColourSpace;
    public SampleCountFlags Samples => _resources.Samples;
    public uint Subpass => _resources.Subpass;
    public Extent2D PixelSize => _resources.PixelSize;
}

public sealed class VulkanDrawContext
{
    private readonly HostedVulkanDraw _operation;
    private readonly VulkanResourceContext _resources;
    internal VulkanDrawContext(HostedVulkanDraw operation) { _operation = operation; _resources = new(operation.Resources); }
    public VulkanResourceContext Resources => _resources;
    public CommandBuffer CommandBuffer => _operation.CommandBuffer;
    public Viewport Viewport => _operation.Viewport;
    public Rect2D Scissor => _operation.Scissor;
    public double Scale => _operation.Scale;
}

public enum VulkanReleaseReason { Retired, CreationFailed, DeviceLost }

public sealed class VulkanReleaseContext
{
    private readonly HostedVulkanRelease _operation;
    private readonly VulkanResourceContext _resources;
    internal VulkanReleaseContext(HostedVulkanRelease operation) { _operation = operation; _resources = new(operation.Resources); }
    public VulkanResourceContext Resources => _resources;
    public VulkanReleaseReason Reason => (VulkanReleaseReason)_operation.Reason;
}
