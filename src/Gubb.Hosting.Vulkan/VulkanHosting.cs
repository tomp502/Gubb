using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Hosting;
using Gubb.Layout;
using Gubb.Rendering.Vulkan;
using Gubb.Rendering.Text;
using Gubb.Styling;
using System.Runtime.ExceptionServices;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Gubb.Ui;
using Gubb.UiPilot.Protocol;

namespace Gubb.Hosting.Vulkan;

/// <summary>Creates the Vulkan renderer used by desktop Gubb contexts.</summary>
public static class VulkanHosting
{
    /// <summary>Creates a renderer for Gubb controls and application Vulkan content.</summary>
    /// <returns>A new Vulkan renderer configuration.</returns>
    public static UiRendering CreateRendering() => new(new VulkanRenderFactory());
}

internal sealed class VulkanRenderFactory : IUiRenderFactory
{
    public string DiagnosticsName => "Vulkan";
    public bool SupportsRasterImages => true;

    public void ValidatePreview(UiNativeTargetKind kind)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported Vulkan preview target.");
    }

    public void ValidatePreviewCompatible(IUiRenderFactory parentFactory, UiNativeTargetKind kind)
    {
        if (parentFactory is not VulkanRenderFactory)
            throw new NotSupportedException("Vulkan previews require a Vulkan-hosted parent window.");
        ValidatePreview(kind);
    }

    public IUiPreviewRenderSession CreatePreviewSession() => new VulkanPreviewRenderSession();

    public void Validate(UiNativeTargetKind kind, UiFrameMode frame)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported native Vulkan target.");
        if (!Enum.IsDefined(frame)) throw new ArgumentOutOfRangeException(nameof(frame), frame, "Unknown window frame mode.");
    }

    public IUiContentBinding PrepareContent(UiRoot root)
    {
        int matchCount = 0;
        Control? match = null;
        void Visit(UiNode node)
        {
            if (node is HostedVulkanControl or VulkanCanvasControl)
            {
                matchCount++;
                match ??= (Control)node;
            }
            foreach (UiNode child in node.InternalChildren) Visit(child);
        }
        Visit(root);
        if (matchCount > 1) throw new InvalidOperationException("A window can contain only one hosted Vulkan control or canvas.");
        return match switch
        {
            VulkanCanvasControl canvas => canvas.Reserve(),
            HostedVulkanControl hosted => hosted.Reserve(),
            _ => EmptyUiContentBinding.Instance
        };
    }

    public IUiRenderSession Create(UiNativeTarget target, IUiContentBinding binding)
    {
        if (binding is FixedHostedVulkanBinding && target.Kind == UiNativeTargetKind.X11)
            throw new NotSupportedException("Hosted Vulkan controls are not supported on X11.");
        if (binding is IUiCanvasContentBinding && target.Kind is not (UiNativeTargetKind.Win32 or UiNativeTargetKind.Wayland))
            throw new NotSupportedException("Vulkan canvas controls require a Win32 or Wayland native target.");
        return new VulkanRenderSession(target, binding);
    }
    public IUiDirectRenderSession CreateDirect(UiNativeTarget target)
    {
        Validate(target.Kind, UiFrameMode.Native);
        if (target.Kind == UiNativeTargetKind.X11)
            throw new NotSupportedException("Direct Vulkan rendering is not supported on X11.");
        if (target.Window == 0) throw new ArgumentException("Vulkan rendering requires a valid native window target.", nameof(target));
        return new VulkanRenderSession(target, EmptyUiContentBinding.Instance);
    }
}

internal sealed class VulkanPreviewRenderSession : IUiPreviewRenderSession
{
    private readonly PortableTextPreparation _text = new();
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private bool _disposed;
    public PlainTextPreparer PrepareText => _text.Prepare;
    public InlineTextPreparer PrepareInline => _text.PrepareInline;
    public TextEditorGeometryPreparer PrepareEditor => _text.PrepareEditor;
    public TextBoxGeometryPreparer PrepareTextBox => _text.PrepareTextBox;
    public TextContentMeasurer MeasureText => _text.MeasureText;
    public InlineTextMaxContentMeasurer MeasureInlineMaxContent => _text.MeasureInlineMaxContent;
    public InlineTextIntrinsicMeasurer MeasureInlineIntrinsic => _text.MeasureInlineIntrinsic;
    public void Dispose()
    {
        VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        _text.Dispose();
    }

    private void VerifyAccess()
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("The Vulkan preview renderer is owner-thread-only.");
    }

}

internal sealed unsafe class VulkanRenderSession : IUiRenderSession, IUiDirectRenderSession, IUiFrameMetricsSource
{
    private readonly PortableTextPreparation _text = new();
    private readonly VulkanRenderer _renderer;
    private readonly List<VulkanDrawOperation> _operations = [];
    private VulkanDrawingContext? _surfaceContext;
    private VulkanDrawingContext? _contentContext;
    private bool _disposed;
    private UiRetirementResult? _retirement;

    internal bool CollectFrameMetrics { get; set; }
    internal VulkanFrameMetrics LastFrameMetrics { get; private set; }
    bool IUiRenderSession.ReplacesWholeSurfaceIndependentlyOfPaintClip => true;
    bool IUiRenderSession.SupportsTransparentFrameCorners => _renderer.SupportsTransparentFrameCorners;

    bool IUiFrameMetricsSource.CollectFrameMetrics
    {
        get => CollectFrameMetrics;
        set => CollectFrameMetrics = value;
    }

    UiRendererFrameMetrics IUiFrameMetricsSource.LastFrameMetrics => new(
        LastFrameMetrics.RecordingTime,
        LastFrameMetrics.DrawCommands,
        LastFrameMetrics.PreparedGlyphQuads);

    internal VulkanRenderSession(UiNativeTarget target, IUiContentBinding binding)
    {
        try
        {
            string surfaceExtension = target.Kind switch
            {
                UiNativeTargetKind.Win32 => KhrWin32Surface.ExtensionName,
                UiNativeTargetKind.Wayland => KhrWaylandSurface.ExtensionName,
                UiNativeTargetKind.X11 => KhrXcbSurface.ExtensionName,
                _ => throw new ArgumentOutOfRangeException(nameof(target), target.Kind, "Unsupported native Vulkan target.")
            };
            Func<Vk, Instance, SurfaceKHR> createSurface = target.Kind switch
            {
            UiNativeTargetKind.Win32 => (vk, instance) =>
            {
                if (!vk.TryGetInstanceExtension(instance, out KhrWin32Surface extension))
                    throw new InvalidOperationException("VK_KHR_win32_surface was not loaded.");
                using (extension)
                {
                    var info = new Win32SurfaceCreateInfoKHR { SType = StructureType.Win32SurfaceCreateInfoKhr, Hinstance = target.Connection, Hwnd = target.Window };
                    Result result = extension.CreateWin32Surface(instance, in info, null, out SurfaceKHR surface);
                    if (result != Result.Success) throw new InvalidOperationException($"vkCreateWin32SurfaceKHR failed: {result}.");
                    return surface;
                }
            },
            UiNativeTargetKind.Wayland => (vk, instance) =>
            {
                if (!vk.TryGetInstanceExtension(instance, out KhrWaylandSurface extension))
                    throw new InvalidOperationException("VK_KHR_wayland_surface was not loaded.");
                using (extension)
                {
                    var info = new WaylandSurfaceCreateInfoKHR { SType = StructureType.WaylandSurfaceCreateInfoKhr, Display = (nint*)target.Connection, Surface = (nint*)target.Window };
                    Result result = extension.CreateWaylandSurface(instance, in info, null, out SurfaceKHR surface);
                    if (result != Result.Success) throw new InvalidOperationException($"vkCreateWaylandSurfaceKHR failed: {result}.");
                    return surface;
                }
            },
            UiNativeTargetKind.X11 => (vk, instance) =>
            {
                if (!vk.TryGetInstanceExtension(instance, out KhrXcbSurface extension))
                    throw new InvalidOperationException("VK_KHR_xcb_surface was not loaded.");
                using (extension)
                {
                    if (target.Connection == 0 || target.Window == 0 || (nuint)target.Window > uint.MaxValue)
                        throw new ArgumentException("Vulkan X11 rendering requires a valid XCB connection and XID.", nameof(target));
                    var info = new XcbSurfaceCreateInfoKHR
                    {
                        SType = StructureType.XcbSurfaceCreateInfoKhr,
                        Connection = (nint*)target.Connection,
                        Window = checked((nint)(uint)target.Window)
                    };
                    Result result = extension.CreateXcbSurface(instance, in info, null, out SurfaceKHR surface);
                    if (result != Result.Success) throw new InvalidOperationException($"vkCreateXcbSurfaceKHR failed: {result}.");
                    return surface;
                }
            },
                _ => throw new ArgumentOutOfRangeException(nameof(target), target.Kind, "Unsupported native Vulkan target.")
            };

            _renderer = VulkanRenderer.Create(surfaceExtension, createSurface,
                (vk, instance, surface) =>
                {
                    if (!vk.TryGetInstanceExtension(instance, out KhrSurface extension))
                        throw new InvalidOperationException("VK_KHR_surface was not loaded during cleanup.");
                    using (extension) extension.DestroySurface(instance, surface, null);
                }, _text.TextProvider, _text.TextProvider,
                (binding as FixedHostedVulkanBinding)?.Registration,
                canvasRegistration: (binding as FixedVulkanCanvasBinding)?.Registration,
                roundedFrameRequested: target.RoundedFrameRequested);
            if (binding is FixedVulkanCanvasBinding canvasBinding)
                canvasBinding.SetSuspend(_renderer.SuspendCanvas);
        }
        catch (VulkanRetainedFailureException creationError)
        {
            throw new UiRetainedFailureException(creationError);
        }
        catch (Exception creationError)
        {
            if (creationError is IUiRetainedFailure) throw;
            try { _text.Dispose(); }
            catch (Exception cleanupError) { throw new AggregateException("Vulkan render-session creation and text cleanup both failed.", creationError, cleanupError); }
            throw;
        }
    }

    public PlainTextPreparer PrepareText => _text.Prepare;
    public InlineTextPreparer PrepareInline => _text.PrepareInline;
    public TextEditorGeometryPreparer PrepareEditor => _text.PrepareEditor;
    public IReadOnlyList<string> GetSupportedTextEditorFontFamilies() => _text.GetSupportedTextEditorFontFamilies();
    public bool TryPrepareTextEditorFontFamily(string singleFamilyRequest, double fontSize, FontWeight weight,
        bool needsBold, out string? canonicalFamily, out string? error)
    {
        return _text.TryPrepareTextEditorFontFamily("The Vulkan renderer", singleFamilyRequest, fontSize,
            weight, needsBold, out canonicalFamily, out error);
    }
    public TextBoxGeometryPreparer PrepareTextBox => _text.PrepareTextBox;
    public TextContentMeasurer MeasureText => _text.MeasureText;
    public InlineTextMaxContentMeasurer MeasureInlineMaxContent => _text.MeasureInlineMaxContent;
    public InlineTextIntrinsicMeasurer MeasureInlineIntrinsic => _text.MeasureInlineIntrinsic;

    public bool Draw(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay, UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
        => DrawCore(frame, overlay, null, geometry);

    public bool Draw(IUiDirectDrawing content, UiGeometrySnapshot geometry, UiNativePaintTarget? paintTarget)
        => DrawCore(null, null, content, geometry);

    public Task<TestingSurfacePixels> CaptureSurfacePixelsAsync(CancellationToken token) =>
        _renderer.CaptureSurfacePixelsAsync(token);

    private bool DrawCore(ICapturedDrawingFrame? frame, ICapturedDrawingFrame? overlay, IUiDirectDrawing? direct, UiGeometrySnapshot geometry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LastFrameMetrics = default;
        if ((frame is null) == (direct is null) || (direct is not null && overlay is not null))
            throw new ArgumentException("Exactly one drawing source is required.");

        try
        {
            if (frame is not null)
                RecordCapturedFrame(frame, overlay, geometry);
            else
                RecordDirectFrame(direct!, geometry);

            _renderer.CollectFrameMetrics = CollectFrameMetrics;
            bool drawn = _renderer.TryDraw(geometry.PixelWidth, geometry.PixelHeight, _operations,
                geometry.FrameCornerContour, geometry.Public.Scale);
            LastFrameMetrics = _renderer.LastFrameMetrics;
            return drawn;
        }
        finally
        {
            ClearRecordedOperations(_operations);
        }
    }

    private void RecordCapturedFrame(ICapturedDrawingFrame frame, ICapturedDrawingFrame? overlay,
        UiGeometrySnapshot geometry)
    {
        try
        {
            double scale = geometry.Public.Scale;
            if (geometry.Frame is null)
                DropContext(ref _surfaceContext);
            else
                GetOrReplaceContext(ref _surfaceContext, scale, 0, 0, geometry.SurfaceBounds);

            VulkanDrawingContext content = GetOrReplaceContext(ref _contentContext, scale,
                geometry.ContentOffsetX, geometry.ContentOffsetY, geometry.DrawingContentBounds);

            using VulkanDrawingContext? footer = overlay is UiDiagnosticsOverlayFrame
                ? content.CreateSibling(geometry.ContentOffsetX, geometry.ContentOffsetY, geometry.FullContentBounds)
                : null;
            UiFrameDrawing.DrawImmediateFrame(_surfaceContext, content, footer, frame, overlay, null, geometry);
        }
        catch
        {
            DropContext(ref _surfaceContext);
            DropContext(ref _contentContext);
            throw;
        }
    }

    private void RecordDirectFrame(IUiDirectDrawing direct, UiGeometrySnapshot geometry)
    {
        // A direct drawing callback borrows the context only for this paint.
        using VulkanDrawingContext? surface = geometry.Frame is not null
            ? new VulkanDrawingContext(geometry.Public.Scale, 0, 0, geometry.SurfaceBounds, null, _operations,
                _text.TextProvider)
            : null;
        using var content = new VulkanDrawingContext(geometry.Public.Scale, geometry.ContentOffsetX,
            geometry.ContentOffsetY, geometry.DrawingContentBounds, null, _operations, _text.TextProvider);

        UiFrameDrawing.DrawImmediateFrame(surface, content, null, null, null, direct, geometry);
    }

    private VulkanDrawingContext GetOrReplaceContext(ref VulkanDrawingContext? current,
        double scale, double offsetX, double offsetY, LogicalBounds viewport)
    {
        if (current is not null && current.Matches(scale, offsetX, offsetY, viewport))
            return current;

        DropContext(ref current);
        current = new VulkanDrawingContext(scale, offsetX, offsetY, viewport, null, _operations,
            _text.TextProvider);
        return current;
    }

    private static void DropContext(ref VulkanDrawingContext? current)
    {
        VulkanDrawingContext? previous = current;
        current = null;
        previous?.Dispose();
    }

    internal static void ClearRecordedOperations(List<VulkanDrawOperation> operations, bool releaseStorage = false)
    {
        int count = operations.Count;
        operations.Clear();
        // Keep capacity across small frame changes; only shrink after a fourfold drop.
        if (releaseStorage || (operations.Capacity > 4 && count <= operations.Capacity / 4))
            operations.Capacity = 0;
    }

    public UiRetirementResult Retire()
    {
        if (_retirement is { } known) return known;
        _disposed = true;
        ClearRecordedOperations(_operations, releaseStorage: true);
        VulkanRetirementResult rendererRetirement = _renderer.Retire();
        DropContext(ref _surfaceContext);
        DropContext(ref _contentContext);
        _retirement = new(rendererRetirement.State == VulkanRetirementState.Retired ? UiRetirementState.Retired : UiRetirementState.Retained,
            rendererRetirement.Error);
        if (_retirement.Value.State == UiRetirementState.Retired)
            try { _text.Dispose(); }
            catch (Exception error)
            {
                Exception? first = _retirement.Value.Error;
                Exception combined = first is null ? error : ReferenceEquals(first, error) ? first : new AggregateException(first, error);
                _retirement = new(UiRetirementState.Retired, combined);
            }
        return _retirement.Value;
    }

    public void Dispose()
    {
        bool alreadyRetired = _retirement.HasValue;
        UiRetirementResult result = Retire();
        if (!alreadyRetired && result.Error is not null) ExceptionDispatchInfo.Capture(result.Error).Throw();
    }
}
