using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Rendering.Vulkan;
using Gubb.Ui;
using Silk.NET.Vulkan;

namespace Gubb.Hosting.Vulkan;

/// <summary>Provides the coordinates reported for a hosted Vulkan pointer gesture.</summary>
/// <remarks>
/// Coordinates are signed logical units from the control's content-box origin; captured moves and
/// releases may be outside the control.
/// </remarks>
public sealed class HostedVulkanPointerEventArgs(double x, double y) : EventArgs
{
    /// <summary>Gets the signed horizontal coordinate in logical units from the content-box origin.</summary>
    public double X { get; } = x;
    /// <summary>Gets the signed vertical coordinate in logical units from the content-box origin.</summary>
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

/// <summary>Records application Vulkan commands inside a Gubb control's active render pass.</summary>
/// <remarks>
/// Add at most one hosted Vulkan control or canvas to a window using Vulkan rendering. The create,
/// draw and release callbacks run synchronously on the window's UI thread. Vulkan resources exposed
/// by the callback contexts are borrowed for that resource generation; the application owns resources
/// it creates and should release them when that generation is released. The command buffer is valid
/// only during its draw callback. Draw callbacks must not submit or present it or end Gubb's render pass.
/// Use <see cref="VulkanCanvasControl"/>
/// when drawing should be limited to a clipped offscreen canvas rather than the active window render pass.
/// </remarks>
public class HostedVulkanControl : Control, IUiWindowBoundControl, IUiContinuousRenderControl, IControlPointerGestureTarget
{
    internal override string TestingControlKind => "HostedVulkanControl";
    internal override bool SupportsOpacityGroups => false;
    private readonly HostedVulkanRegistration _registration;
    private readonly bool _hasPointerPressedOverride;
    private bool _continuousRendering;
    private FixedHostedVulkanBinding? _reservation;

    /// <summary>Raised when Gubb begins a pointer gesture on this control.</summary>
    public event EventHandler<HostedVulkanPointerEventArgs>? PointerPressed;
    /// <summary>Raised when the pointer moves during this control's active gesture.</summary>
    public event EventHandler<HostedVulkanPointerEventArgs>? PointerMoved;
    /// <summary>Raised when the active pointer gesture is released.</summary>
    public event EventHandler<HostedVulkanPointerEventArgs>? PointerReleased;
    /// <summary>Raised when Gubb cancels the active pointer gesture.</summary>
    public event EventHandler? PointerCancelled;

    bool IControlPointerGestureTarget.RequiresEnabledControl => true;
    bool IControlPointerGestureTarget.HasPointerPressedHandler =>
        _hasPointerPressedOverride || PointerPressed is not null;
    void IControlPointerGestureTarget.RaisePointerPressed(double x, double y) =>
        OnPointerPressed(new HostedVulkanPointerEventArgs(x, y));
    void IControlPointerGestureTarget.RaisePointerMoved(double x, double y) =>
        OnPointerMoved(new HostedVulkanPointerEventArgs(x, y));
    void IControlPointerGestureTarget.RaisePointerReleased(double x, double y) =>
        OnPointerReleased(new HostedVulkanPointerEventArgs(x, y));
    void IControlPointerGestureTarget.RaisePointerCancelled() => OnPointerCancelled(EventArgs.Empty);

    /// <summary>Creates a control whose callbacks create resources, record drawing and release resources.</summary>
    /// <param name="create">Creates resources for the current Vulkan resource generation.</param>
    /// <param name="draw">Records commands in Gubb's active render pass.</param>
    /// <param name="release">Releases application-owned resources when this generation is retired or cannot be used.</param>
    /// <exception cref="ArgumentNullException">A callback is <see langword="null"/>.</exception>
    public HostedVulkanControl(Action<VulkanResourceContext> create, Action<VulkanDrawContext> draw,
        Action<VulkanReleaseContext> release)
    {
        System.Reflection.MethodInfo? pointerPressed = GetType().GetMethod(nameof(OnPointerPressed),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            binder: null, [typeof(HostedVulkanPointerEventArgs)], modifiers: null);
        _hasPointerPressedOverride = pointerPressed is not null &&
            pointerPressed.GetBaseDefinition().DeclaringType == typeof(HostedVulkanControl) &&
            pointerPressed.DeclaringType != typeof(HostedVulkanControl);
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(release);
        _registration = new HostedVulkanRegistration(
            resources => create(new VulkanResourceContext(resources)),
            operation => draw(new VulkanDrawContext(operation)),
            operation => release(new VulkanReleaseContext(operation)));
    }

    /// <summary>Raises <see cref="PointerPressed"/> after Gubb accepts a pointer press on this control.</summary>
    /// <param name="args">The gesture coordinates.</param>
    protected virtual void OnPointerPressed(HostedVulkanPointerEventArgs args) => PointerPressed?.Invoke(this, args);
    /// <summary>Raises <see cref="PointerMoved"/> for an active pointer gesture.</summary>
    /// <param name="args">The gesture coordinates.</param>
    protected virtual void OnPointerMoved(HostedVulkanPointerEventArgs args) => PointerMoved?.Invoke(this, args);
    /// <summary>Raises <see cref="PointerReleased"/> when the active gesture ends.</summary>
    /// <param name="args">The gesture coordinates.</param>
    protected virtual void OnPointerReleased(HostedVulkanPointerEventArgs args) => PointerReleased?.Invoke(this, args);
    /// <summary>Raises <see cref="PointerCancelled"/> when Gubb cancels the active gesture.</summary>
    /// <param name="args">The event arguments supplied by Gubb.</param>
    protected virtual void OnPointerCancelled(EventArgs args) => PointerCancelled?.Invoke(this, args);

    /// <summary>Gets or sets whether this control requests continuous rendering while attached.</summary>
    /// <remarks>Access is restricted to the control's owner thread. Changing the value invalidates painting.</remarks>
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

    /// <summary>Requests a paint for this control without enabling continuous rendering.</summary>
    /// <remarks>This method must be called on the control's owner thread.</remarks>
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

/// <summary>Exposes the borrowed Vulkan handles and render-target properties for one hosted resource generation.</summary>
public sealed class VulkanResourceContext
{
    private readonly HostedVulkanResources _resources;
    internal VulkanResourceContext(HostedVulkanResources resources) => _resources = resources;
    /// <summary>Gets the Vulkan API wrapper borrowed for this resource generation.</summary>
    public Vk Api => _resources.Api;
    /// <summary>Gets the instance borrowed for this resource generation.</summary>
    public Instance Instance => _resources.Instance;
    /// <summary>Gets the physical device used for this resource generation.</summary>
    public PhysicalDevice PhysicalDevice => _resources.PhysicalDevice;
    /// <summary>Gets the device borrowed for this resource generation.</summary>
    public Device Device => _resources.Device;
    /// <summary>Gets the render pass borrowed for this resource generation.</summary>
    public RenderPass RenderPass => _resources.RenderPass;
    /// <summary>Gets the resource generation for which this context was created.</summary>
    public long Generation => _resources.Generation;
    /// <summary>Gets the colour attachment format used by the render pass.</summary>
    public Format ColourFormat => _resources.ColourFormat;
    /// <summary>Gets the colour space used for this resource generation.</summary>
    public ColorSpaceKHR ColourSpace => _resources.ColourSpace;
    /// <summary>Gets the sample count used by the active render target.</summary>
    public SampleCountFlags Samples => _resources.Samples;
    /// <summary>Gets the subpass used by the hosted drawing operation.</summary>
    public uint Subpass => _resources.Subpass;
    /// <summary>Gets the render-target size in pixels for this resource generation.</summary>
    public Extent2D PixelSize => _resources.PixelSize;
}

/// <summary>Exposes the borrowed command buffer and geometry for a hosted-control draw callback.</summary>
public sealed class VulkanDrawContext
{
    private readonly HostedVulkanDraw _operation;
    private readonly VulkanResourceContext _resources;
    internal VulkanDrawContext(HostedVulkanDraw operation) { _operation = operation; _resources = new(operation.Resources); }
    /// <summary>Gets the Vulkan resources borrowed for this draw callback's resource generation.</summary>
    public VulkanResourceContext Resources => _resources;
    /// <summary>Gets the command buffer borrowed for this draw callback.</summary>
    public CommandBuffer CommandBuffer => _operation.CommandBuffer;
    /// <summary>Gets the viewport configured for the active render pass.</summary>
    public Viewport Viewport => _operation.Viewport;
    /// <summary>Gets the pixel scissor configured for the active render pass.</summary>
    public Rect2D Scissor => _operation.Scissor;
    /// <summary>Gets the scale from logical units to pixels for this draw operation.</summary>
    public double Scale => _operation.Scale;
}

/// <summary>Identifies why a hosted Vulkan resource generation is being released.</summary>
public enum VulkanReleaseReason
{
    /// <summary>The resource generation is no longer in use.</summary>
    Retired,
    /// <summary>Resource creation failed and the partially created generation must be released.</summary>
    CreationFailed,
    /// <summary>The Vulkan device was lost.</summary>
    DeviceLost
}

/// <summary>Provides the resources and reason supplied to a hosted-control release callback.</summary>
public sealed class VulkanReleaseContext
{
    private readonly HostedVulkanRelease _operation;
    private readonly VulkanResourceContext _resources;
    internal VulkanReleaseContext(HostedVulkanRelease operation) { _operation = operation; _resources = new(operation.Resources); }
    /// <summary>Gets the borrowed Vulkan resources for the generation being released.</summary>
    public VulkanResourceContext Resources => _resources;
    /// <summary>Gets the reason Gubb is releasing this resource generation.</summary>
    public VulkanReleaseReason Reason => (VulkanReleaseReason)_operation.Reason;
}
