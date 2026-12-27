using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Silk.NET.Core;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Gubb.Drawing;
using Gubb.TextLayout;
using Gubb.Rendering.Text;
using Gubb.UiPilot.Protocol;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Gubb.Rendering.Vulkan;

internal readonly record struct VulkanFrameMetrics(TimeSpan RecordingTime, int DrawCommands, int PreparedGlyphQuads);
internal sealed class VulkanCanvasWorkerFailureException(Exception error)
    : InvalidOperationException("The offscreen Vulkan canvas worker failed.", error);

internal sealed unsafe partial class VulkanRenderer : IDisposable
{
    private const ulong FrameWaitNanoseconds = 1_000_000;
    private readonly Vk _vk = Vk.GetApi();
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly Func<Vk, Instance, SurfaceKHR> _createSurface;
    private readonly Action<Vk, Instance, SurfaceKHR> _destroySurface;
    private readonly HostedVulkanRegistration? _hostedRegistration;
    private readonly VulkanCanvasRegistration? _canvasRegistration;
    private readonly object _queueGate = new();
    private readonly VulkanPaintResources _paintResources;
    private VulkanCanvasWorker? _canvasWorker;
    private VulkanCanvasImageLease? _canvasRecordingLease, _canvasPendingLease;
    private bool _canvasRecordingLeaseResolved;
    private bool _canvasFailureObserved;
    private Exception? _canvasRetirementError;
    private bool _hostedResourcesLive;
    private bool _hostedCallbackFailed;
    private HostedVulkanResources? _hostedResourceContext;
    private HostedVulkanReleaseReason _hostedReleaseReason = HostedVulkanReleaseReason.Retired;
    private long _hostedGeneration;
    private long _painterGeneration;
    private long _framebufferGeneration;
    private readonly bool _ownsTextProvider;
    private readonly bool _ownsEditorTextProvider;
    private readonly bool _roundedFrameRequested;
    private Instance _instance;
    private SurfaceKHR _surface;
    private KhrSurface _surfaceApi = null!;
    private KhrSwapchain? _swapchainApi;
    private KhrGetPhysicalDeviceProperties2? _propertiesApi;
    private PhysicalDevice[] _candidates = [];
    private int _nextCandidate;
    private PhysicalDevice _physicalDevice;
    private Device _device;
    private uint _graphicsFamily;
    private uint _presentFamily;
    private Queue _graphicsQueue;
    private Queue _presentQueue;
    private CommandPool _commandPool;
    private CommandBuffer _commandBuffer;
    private Fence _frameFence;
    private Semaphore _acquireSemaphore;
    private SwapchainKHR _swapchain;
    private Extent2D _extent;
    private ImageView[] _views = [];
    private Image[] _swapchainImages = [];
    private Framebuffer[] _framebuffers = [];
    private Semaphore[] _presentSemaphores = [];
    private Fence[] _presentFences = [];
    private Fence _pendingPresentFence;
    private RenderPass _renderPass;
    private Format _colourFormat;
    private ColorSpaceKHR _colourSpace;
    private VulkanDrawPipelines? _drawPipelines;
    private uint _requestedWidth;
    private uint _requestedHeight;
    private bool _framePending;
    private bool _recreateRequested;
    private bool _surfaceLost;
    private bool _surfaceRecoveryPending;
    private bool _startupComplete;
    private bool _surfaceMaintenanceAvailable;
    private bool _presentFenceSupported;
    private bool _supportsTransparentFrameCorners;
    private bool _supportsSurfaceReadback;
    private TaskCompletionSource<TestingSurfacePixels>? _surfaceCapture;
    private bool _disposed;
    private bool _completionUnknown;
    private bool _deviceLost;
    private bool _acquireOutcomeUnknown, _acquireOutstanding, _submitOutcomeUnknown, _presentOutcomeUnknown, _presentationPending, _presentRetirementUnknown;
    private bool _retainParents;
    private Exception? _retainedError;
    private VulkanRetirementResult? _retirement;
    private bool _failureObserved;
    private string _deviceDescription = "no device selected";
    private static readonly List<VulkanRenderer> Retained = [];
    private static readonly object RetainedGate = new();

    internal bool CollectFrameMetrics { get; set; }
    internal VulkanFrameMetrics LastFrameMetrics { get; private set; }
    internal bool SupportsTransparentFrameCorners => _supportsTransparentFrameCorners;

    internal Task<TestingSurfacePixels> CaptureSurfacePixelsAsync(CancellationToken token)
    {
        CheckOwner();
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        if (!_supportsSurfaceReadback)
            throw new NotSupportedException("The current Wayland swapchain does not support transfer-source readback.");
        if (_surfaceCapture is not null)
            throw new InvalidOperationException("A Vulkan surface screenshot is already pending.");

        var completion = new TaskCompletionSource<TestingSurfacePixels>(TaskCreationOptions.RunContinuationsAsynchronously);
        _surfaceCapture = completion;
        if (token.CanBeCanceled)
            _surfaceCaptureCancellation = token.Register(() => completion.TrySetCanceled(token));
        return completion.Task;
    }

    internal void SuspendCanvas()
    {
        CheckOwner();
        _canvasWorker?.SetSize(0, 0, false);
    }

    private Result SubmitCanvasCommands(Queue queue, CommandBuffer commandBuffer, Fence fence)
    {
        var submit = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &commandBuffer
        };
        lock (_queueGate)
            return _vk.QueueSubmit(queue, 1, &submit, fence);
    }

    private void UpdateCanvasRequest(IReadOnlyList<VulkanDrawOperation> operations, Extent2D framebuffer = default)
    {
        if (_canvasWorker is null) return;
        VulkanCanvasCallback? canvas = operations.OfType<VulkanCanvasCallback>()
            .FirstOrDefault(operation => ReferenceEquals(operation.Registration, _canvasRegistration));
        if (canvas is null)
        {
            _canvasWorker.SetSize(0, 0, false);
            return;
        }
        uint width = canvas.Bounds.Width <= 0 ? 0 : checked((uint)Math.Ceiling(canvas.Bounds.Width));
        uint height = canvas.Bounds.Height <= 0 ? 0 : checked((uint)Math.Ceiling(canvas.Bounds.Height));
        bool active = width != 0 && height != 0 && !canvas.Clip.IsEmpty;
        if (framebuffer.Width != 0 && framebuffer.Height != 0)
        {
            var frame = new PixelBounds(0, 0, framebuffer.Width, framebuffer.Height);
            active &= !PixelBounds.Intersect(VulkanPaintResources.GetProjectedClip(canvas), frame).IsEmpty;
        }
        _canvasWorker.SetSize(width, height, active);
    }

    private void AbandonCanvasRecording()
    {
        if (_canvasRecordingLease is not { } lease) return;
        _canvasWorker?.AbandonRecording(lease);
        _canvasRecordingLease = null;
    }

    private void CompleteCanvasConsumer(bool deviceLost = false)
    {
        if (_canvasPendingLease is not { } lease) return;
        _canvasWorker?.CompleteConsumer(lease, deviceLost);
        _canvasPendingLease = null;
    }

    private Exception? RetireCanvasWorker()
    {
        VulkanCanvasWorker? worker = _canvasWorker;
        if (worker is null) return null;
        worker.SealAdmission(_deviceLost ? VulkanCanvasReleaseReason.DeviceLost : VulkanCanvasReleaseReason.Retired);
        worker.AuthorizeRetirement();
        if (!worker.WaitForStop())
        {
            var timeout = new TimeoutException("Canvas worker did not stop within its bounded retirement wait.");
            worker.RetainGraph(timeout);
            _retainParents = true;
            _retainedError = worker.TerminalError ?? timeout;
            return _retainedError;
        }
        if (worker.IsRetained)
        {
            _retainParents = true;
            _retainedError = worker.TerminalError
                ?? new InvalidOperationException("Canvas worker retained Vulkan resources after retirement.");
            return _retainedError;
        }
        if (worker.TerminalError is { } error)
        {
            _canvasRetirementError = error;
            _canvasFailureObserved = true;
        }
        _canvasWorker = null;
        return null;
    }

    private VulkanRenderer(Func<Vk, Instance, SurfaceKHR> createSurface,
        Action<Vk, Instance, SurfaceKHR> destroySurface, ITextProvider? textProvider, ITextProvider? editorTextProvider,
        HostedVulkanRegistration? hostedRegistration, VulkanCanvasRegistration? canvasRegistration,
        bool roundedFrameRequested)
    {
        _hostedRegistration = hostedRegistration;
        _canvasRegistration = canvasRegistration;
        _roundedFrameRequested = roundedFrameRequested;
        _paintResources = new VulkanPaintResources(_vk, textProvider, editorTextProvider);
        _createSurface = createSurface;
        _destroySurface = destroySurface;
        _ownsTextProvider = textProvider is null;
        _ownsEditorTextProvider = editorTextProvider is null;
    }

    internal static VulkanRenderer Create(string platformSurfaceExtension,
        Func<Vk, Instance, SurfaceKHR> createSurface,
        Action<Vk, Instance, SurfaceKHR> destroySurface,
        ITextProvider? textProvider = null, ITextProvider? editorTextProvider = null,
        HostedVulkanRegistration? hostedRegistration = null,
        VulkanCanvasRegistration? canvasRegistration = null,
        bool roundedFrameRequested = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(platformSurfaceExtension);
        ArgumentNullException.ThrowIfNull(createSurface);
        ArgumentNullException.ThrowIfNull(destroySurface);
        var renderer = new VulkanRenderer(createSurface, destroySurface, textProvider, editorTextProvider,
            hostedRegistration, canvasRegistration, roundedFrameRequested);
        try
        {
            renderer.InitializeInstance(platformSurfaceExtension);
            renderer._surface = createSurface(renderer._vk, renderer._instance);
            if (renderer._surface.Handle == 0)
                throw new InvalidOperationException("The native backend returned a null Vulkan surface.");
            renderer.FindCandidates();
            renderer.StartNextCandidate();
            return renderer;
        }
        catch (Exception error)
        {
            renderer._failureObserved = true;
            Console.Error.WriteLine($"Vulkan startup failed: {error}");
            VulkanRetirementResult retired = renderer.Retire();
            if (retired.State == VulkanRetirementState.Retained)
                throw new VulkanRetainedFailureException(error, retired.Error);
            if (retired.Error is not null)
                throw new AggregateException("Vulkan startup and safe retirement both failed.", error, retired.Error);
            throw;
        }
    }

    internal bool TryDraw(uint width, uint height, ReadOnlySpan<VulkanRectangle> rectangles)
    {
        var operations = new VulkanDrawOperation[rectangles.Length];
        for (int i = 0; i < rectangles.Length; i++)
        {
            VulkanRectangle rectangle = rectangles[i];
            var bounds = new PixelBounds(rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height);
            operations[i] = new VulkanFill(bounds, bounds, rectangle.R, rectangle.G, rectangle.B, rectangle.A);
        }
        return TryDraw(width, height, operations);
    }

    internal bool TryDraw(uint width, uint height, IReadOnlyList<VulkanDrawOperation> operations,
        RoundedBoxContour? frameCornerContour = null, double scale = 1)
    {
        CheckOwner();
        ObjectDisposedException.ThrowIf(_disposed, this);
        LastFrameMetrics = default;
        _paintResources.ResetDrawCounters();
        if (_failureObserved || _completionUnknown || _retainParents || _acquireOutcomeUnknown
            || _acquireOutstanding || _submitOutcomeUnknown || _presentOutcomeUnknown)
            throw new InvalidOperationException("A failed Vulkan renderer cannot record or submit another frame.");
        ArgumentNullException.ThrowIfNull(operations);
        if (width == 0 || height == 0)
        {
            _canvasWorker?.SetSize(0, 0, false);
            return false;
        }
        Extent2D canvasFrame = _swapchain.Handle != 0 && width == _requestedWidth && height == _requestedHeight
            ? _extent : new Extent2D(width, height);
        UpdateCanvasRequest(operations, canvasFrame);
        if (_canvasWorker?.TerminalError is { } canvasError)
        {
            _canvasFailureObserved = true;
            _failureObserved = true;
            throw new VulkanCanvasWorkerFailureException(canvasError);
        }
        while (true)
        {
            try
            {
                return Draw(width, height, operations, frameCornerContour, scale);
            }
            catch (VulkanCanvasWorkerFailureException)
            {
                _canvasFailureObserved = true;
                _failureObserved = true;
                throw;
            }
            catch (Exception error) when (_canvasWorker?.TerminalError is not null)
            {
                _canvasFailureObserved = true;
                _failureObserved = true;
                if (error is VulkanFailure { Result: Result.ErrorDeviceLost })
                {
                    _deviceLost = true;
                    _hostedReleaseReason = HostedVulkanReleaseReason.DeviceLost;
                    _canvasWorker.ReportDeviceLost();
                }
                Exception workerError = _canvasWorker.TerminalError!;
                throw new VulkanCanvasWorkerFailureException(ReferenceEquals(workerError, error)
                    ? workerError : new AggregateException("Canvas worker and renderer operations both failed.", workerError, error));
            }
            catch (VulkanFailure error) when (error.Result == Result.ErrorDeviceLost && _canvasWorker is not null)
            {
                _deviceLost = true;
                _failureObserved = true;
                _hostedReleaseReason = HostedVulkanReleaseReason.DeviceLost;
                _canvasWorker.ReportDeviceLost();
                throw;
            }
            catch (VulkanFailure error) when (error.Result == Result.ErrorSurfaceLostKhr)
            {
                if (_surfaceRecoveryPending)
                {
                    _failureObserved = true;
                    Console.Error.WriteLine($"Vulkan surface recreation did not restore presentation ({_deviceDescription}): {error}");
                    throw;
                }
                Console.Error.WriteLine($"Vulkan surface invalidated during {error.Operation}; recreating the native surface connection.");
                _surfaceLost = true;
                _surfaceRecoveryPending = true;
                return false;
            }
            catch (VulkanHostedCallbackException error)
            {
                _failureObserved = true;
                Console.Error.WriteLine($"Hosted Vulkan control callback failed ({_deviceDescription}): {error}");
                throw;
            }
            catch (Exception error) when (!_startupComplete)
            {
                Console.Error.WriteLine($"Vulkan startup candidate failed ({_deviceDescription}): {error}");
                Exception? cleanup;
                try { cleanup = DisposeDevice(); }
                catch (Exception cleanupError)
                {
                    _retainParents = true;
                    _retainedError = cleanupError;
                    throw new AggregateException("Vulkan startup candidate and cleanup both failed; dependent resources remain retained.", error, cleanupError);
                }
                if (cleanup is not null)
                {
                    Console.Error.WriteLine($"Vulkan candidate cleanup also failed: {cleanup}");
                    if (_hostedCallbackFailed || _canvasFailureObserved)
                    {
                        _failureObserved = true;
                        throw new AggregateException("Vulkan startup and hosted cleanup both failed.", error, cleanup);
                    }
                    if (_completionUnknown || _retainParents)
                        throw new AggregateException("Vulkan startup candidate failed and dependent resources remain retained.", error, cleanup);
                }
                if (_hostedCallbackFailed || _canvasFailureObserved) { _failureObserved = true; throw; }
                StartNextCandidate();
            }
            catch (Exception error)
            {
                _failureObserved = true;
                Console.Error.WriteLine($"Vulkan rendering failed ({_deviceDescription}, requested {width}x{height}, swapchain {_extent.Width}x{_extent.Height}): {error}");
                throw;
            }
        }
    }

    private bool Draw(uint width, uint height, IReadOnlyList<VulkanDrawOperation> operations,
        RoundedBoxContour? frameCornerContour, double scale)
    {
        if (_framePending)
        {
            Fence fence = _frameFence;
            Result result = _vk.WaitForFences(_device, 1, &fence, true, FrameWaitNanoseconds);
            if (result == Result.Timeout)
                return false;
            if (result == Result.ErrorDeviceLost)
            {
                _deviceLost = true;
                _framePending = false;
                _hostedReleaseReason = HostedVulkanReleaseReason.DeviceLost;
                _canvasWorker?.ReportDeviceLost();
                CompleteCanvasConsumer(deviceLost: true);
            }
            else if (result != Result.Success) _completionUnknown = true;
            else
            {
                _paintResources.RetireCompletedUploads();
                CompleteCanvasConsumer();
            }
            Check(result, "wait for previous frame");
            _framePending = false;
        }
        if (_pendingPresentFence.Handle != 0)
        {
            Fence fence = _pendingPresentFence;
            Result result = _vk.WaitForFences(_device, 1, &fence, true, FrameWaitNanoseconds);
            if (result == Result.Timeout)
                return false;
            if (result == Result.ErrorDeviceLost)
            {
                _deviceLost = true;
                _presentationPending = false;
                _pendingPresentFence = default;
                _hostedReleaseReason = HostedVulkanReleaseReason.DeviceLost;
                _canvasWorker?.ReportDeviceLost();
            }
            else if (result != Result.Success) _completionUnknown = true;
            Check(result, "wait for previous presentation");
            _pendingPresentFence = default;
            _presentationPending = false;
        }

        // The preceding frame fence protects atlas image, descriptor and staging replacement.
        _paintResources.Prepare(operations);

        if (_surfaceLost)
        {
            WaitForDeviceDuringRetirement();
            DestroySwapchain(retirePainter: true);
            _destroySurface(_vk, _instance, _surface);
            _surface = default;
            _surface = _createSurface(_vk, _instance);
            if (_surface.Handle == 0)
                throw new InvalidOperationException("The native backend returned a null recreated Vulkan surface.");
            Check(_surfaceApi.GetPhysicalDeviceSurfaceSupport(_physicalDevice, _presentFamily, _surface, out Bool32 supported),
                "check recreated surface presentation support");
            if (!supported)
                throw new InvalidOperationException("The existing Vulkan device cannot present to the recreated surface.");
            _surfaceLost = false;
        }

        if (_swapchain.Handle == 0 || _recreateRequested || width != _requestedWidth || height != _requestedHeight)
        {
            bool previouslySupportedTransparentCorners = _supportsTransparentFrameCorners;
            VulkanSwapchainTraceSource trace = VulkanSwapchainTraceSource.Log;
            bool traceEnabled = trace.IsEnabled();
            long recreationStart = traceEnabled ? Stopwatch.GetTimestamp() : 0;
            if (_swapchain.Handle != 0)
                WaitForDeviceDuringRetirement();
            DestroySwapchain();
            if (!CreateSwapchain(width, height, out long createElapsedTicks))
                return false;
            _requestedWidth = width;
            _requestedHeight = height;
            _recreateRequested = false;
            UpdateCanvasRequest(operations, _extent);
            if (traceEnabled)
                trace.Created(_painterGeneration, _framebufferGeneration,
                    Stopwatch.GetElapsedTime(recreationStart).Ticks, createElapsedTicks,
                    _extent.Width, _extent.Height, (int)_colourFormat);
            if (previouslySupportedTransparentCorners != _supportsTransparentFrameCorners)
            {
                if (!_supportsTransparentFrameCorners)
                    Console.WriteLine("Vulkan transparent Gubb frame corners became unavailable; the Wayland window will use square opaque corners.");
                return false;
            }
        }

        _paintResources.BeginDrawing(_commandBuffer, _extent, _drawPipelines!, CollectFrameMetrics);
        List<VulkanOpacityGroupPlan.Item>? opacityGroups = null;
        if (operations.Any(operation => operation is VulkanOpacityGroupBegin or VulkanOpacityGroupEnd or
            VulkanBlurGroupBegin or VulkanBlurGroupEnd))
        {
            try
            {
                opacityGroups = VulkanOpacityGroupPlan.Create(operations,
                    new PixelBounds(0, 0, _extent.Width, _extent.Height));
                PrepareOpacityGroups(opacityGroups);
            }
            catch
            {
                _paintResources.DiscardOpacityTargets();
                throw;
            }
        }

        uint imageIndex = 0;
        _acquireOutcomeUnknown = true;
        Result acquired;
        try
        {
            acquired = _swapchainApi!.AcquireNextImage(_device, _swapchain, FrameWaitNanoseconds,
                _acquireSemaphore, default, &imageIndex);
        }
        catch
        {
            _paintResources.DiscardOpacityTargets();
            throw;
        }
        _acquireOutcomeUnknown = false;
        if (acquired is Result.Timeout or Result.NotReady)
        {
            _paintResources.DiscardOpacityTargets();
            return false;
        }
        if (acquired == Result.ErrorOutOfDateKhr)
        {
            _paintResources.DiscardOpacityTargets();
            Console.WriteLine("Vulkan image acquisition reported an out-of-date swapchain; recreation is pending.");
            _recreateRequested = true;
            return false;
        }
        if (acquired == Result.ErrorDeviceLost) { _deviceLost = true; _hostedReleaseReason = HostedVulkanReleaseReason.DeviceLost; }
        else if (acquired is not (Result.Success or Result.SuboptimalKhr or Result.ErrorSurfaceLostKhr)) _completionUnknown = true;
        if (acquired is not (Result.Success or Result.SuboptimalKhr))
            _paintResources.DiscardOpacityTargets();
        if (acquired != Result.SuboptimalKhr)
            Check(acquired, "acquire swapchain image");
        _acquireOutstanding = true;

        TaskCompletionSource<TestingSurfacePixels>? surfaceCapture = _surfaceCapture;
        if (surfaceCapture?.Task.IsCompleted == true)
        {
            CompleteSurfaceCapture(surfaceCapture, null,
                new OperationCanceledException("The Vulkan surface screenshot request was cancelled."));
            surfaceCapture = null;
        }

        SurfaceReadback? surfaceReadback = null;
        if (surfaceCapture is not null)
        {
            try
            {
                if (!_supportsSurfaceReadback)
                    throw new NotSupportedException("The current Wayland swapchain does not support transfer-source readback.");
                if (_colourFormat is not (Format.B8G8R8A8Unorm or Format.B8G8R8A8Srgb or
                    Format.R8G8B8A8Unorm or Format.R8G8B8A8Srgb))
                    throw new NotSupportedException($"The Vulkan surface format {_colourFormat} cannot be returned as 8-bit RGBA pixels.");
                surfaceReadback = CreateSurfaceReadback();
            }
            catch (Exception error)
            {
                CompleteSurfaceCapture(surfaceCapture, null, error);
                surfaceCapture = null;
            }
        }

        long recordingStart = CollectFrameMetrics ? Stopwatch.GetTimestamp() : 0;
        _canvasRecordingLease = null;
        _canvasRecordingLeaseResolved = false;
        try { RecordFrame(imageIndex, operations, opacityGroups, frameCornerContour, scale, surfaceReadback?.Buffer ?? default); }
        catch
        {
            if (surfaceReadback is not null) DestroySurfaceReadback(surfaceReadback);
            if (surfaceCapture is not null)
                CompleteSurfaceCapture(surfaceCapture, null,
                    new InvalidOperationException("Vulkan surface screenshot command recording failed."));
            _paintResources.TraceDiscardedUploads();
            AbandonCanvasRecording();
            throw;
        }
        if (CollectFrameMetrics)
            LastFrameMetrics = new(Stopwatch.GetElapsedTime(recordingStart), _paintResources.FrameDrawCommands, _paintResources.FramePreparedGlyphQuads);
        Fence frameFence = _frameFence;
        try { Check(_vk.ResetFences(_device, 1, &frameFence), "reset frame fence"); }
        catch (VulkanFailure error)
        {
            if (error.Result == Result.ErrorDeviceLost)
            {
                _deviceLost = true;
                _failureObserved = true;
                _canvasWorker?.ReportDeviceLost();
            }
            if (surfaceReadback is not null)
            {
                DestroySurfaceReadback(surfaceReadback);
                surfaceReadback = null;
            }
            if (surfaceCapture is not null)
            {
                CompleteSurfaceCapture(surfaceCapture, null, error);
                surfaceCapture = null;
            }
            _paintResources.TraceDiscardedUploads();
            AbandonCanvasRecording();
            throw;
        }
        Semaphore acquire = _acquireSemaphore;
        Semaphore rendered = _presentSemaphores[imageIndex];
        PipelineStageFlags stage = PipelineStageFlags.ColorAttachmentOutputBit;
        CommandBuffer commandBuffer = _commandBuffer;
        var submit = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &acquire,
            PWaitDstStageMask = &stage,
            CommandBufferCount = 1,
            PCommandBuffers = &commandBuffer,
            SignalSemaphoreCount = 1,
            PSignalSemaphores = &rendered
        };
        _surfaceReadbackPending = surfaceReadback;
        _framePending = true;
        _submitOutcomeUnknown = true;
        _acquireOutstanding = false;
        Result submitted;
        lock (_queueGate)
            submitted = _vk.QueueSubmit(_graphicsQueue, 1, &submit, _frameFence);
        _submitOutcomeUnknown = false;
        if (submitted == Result.ErrorDeviceLost)
        {
            _deviceLost = true;
            _framePending = false;
            _hostedReleaseReason = HostedVulkanReleaseReason.DeviceLost;
            _paintResources.TraceDeviceLostSubmission();
        }
        else if (submitted != Result.Success)
        {
            _completionUnknown = true;
            _paintResources.TraceUnknownSubmission();
        }
        if (submitted == Result.Success)
        {
            _surfaceReadbackPending = surfaceReadback;
            // Record upload ownership before canvas callbacks can fail after the queue accepted work.
            try
            {
                _paintResources.SubmitRecordedUploads();
                if (_canvasRecordingLease is { } canvasLease)
                {
                    _canvasWorker!.CommitConsumer(canvasLease);
                    _canvasPendingLease = canvasLease;
                    _canvasRecordingLease = null;
                }
            }
            catch (Exception error)
            {
                if (surfaceCapture is not null)
                {
                    CompleteSurfaceCapture(surfaceCapture, null, error);
                    surfaceCapture = null;
                }
                throw;
            }
        }
        else if (submitted == Result.ErrorDeviceLost)
        {
            if (surfaceCapture is { } lostCapture && surfaceReadback is { } lostReadback)
            {
                _surfaceReadbackPending = lostReadback;
                CompleteSurfaceCapture(lostCapture, null,
                    new VulkanFailure(submitted, "submit surface screenshot frame"));
                surfaceCapture = null;
                surfaceReadback = null;
            }
            _canvasWorker?.ReportDeviceLost();
            AbandonCanvasRecording();
        }
        else if (_canvasRecordingLease is not null)
        {
            _canvasFailureObserved = true;
            _canvasWorker?.RetainGraph(new VulkanFailure(submitted, "submit canvas-consuming frame"));
        }
        if (submitted != Result.Success && surfaceCapture is not null && surfaceReadback is not null)
        {
            _surfaceReadbackPending = surfaceReadback;
            var error = new VulkanFailure(submitted, "submit surface screenshot frame");
            _retainParents = true;
            _retainedError = error;
            CompleteSurfaceCapture(surfaceCapture, null, error);
            surfaceCapture = null;
            surfaceReadback = null;
        }
        Check(submitted, "submit rectangle frame");

        TestingSurfacePixels? capturedSurfacePixels = null;
        if (surfaceCapture is { } completedCapture && surfaceReadback is { } completedReadback)
        {
            Fence readbackFence = _frameFence;
            Result readbackCompletion = _vk.WaitForFences(_device, 1, &readbackFence, true, 2_000_000_000);
            if (readbackCompletion != Result.Success)
            {
                var error = new VulkanFailure(readbackCompletion, "wait for surface screenshot frame");
                CompleteSurfaceCapture(completedCapture, null, error);
                surfaceCapture = null;
                surfaceReadback = null;
                if (readbackCompletion == Result.ErrorDeviceLost)
                {
                    _deviceLost = true;
                    _framePending = false;
                    _hostedReleaseReason = HostedVulkanReleaseReason.DeviceLost;
                    try
                    {
                        _canvasWorker?.ReportDeviceLost();
                        CompleteCanvasConsumer(deviceLost: true);
                    }
                    finally
                    {
                        try { DestroySurfaceReadback(completedReadback); }
                        finally
                        {
                            if (ReferenceEquals(_surfaceReadbackPending, completedReadback))
                                _surfaceReadbackPending = null;
                        }
                    }
                }
                else
                {
                    _surfaceReadbackPending = completedReadback;
                    _retainParents = true;
                    _completionUnknown = true;
                    _retainedError = error;
                }
                Check(readbackCompletion, "wait for surface screenshot frame");
            }

            _framePending = false;
            try
            {
                _paintResources.RetireCompletedUploads();
                CompleteCanvasConsumer();
                try
                {
                    bool roundedFrameCorners = _supportsTransparentFrameCorners && frameCornerContour is { IsRounded: true };
                    capturedSurfacePixels = ReadSurfacePixels(completedReadback, roundedFrameCorners);
                }
                catch (Exception error)
                {
                    CompleteSurfaceCapture(completedCapture, null, error);
                    surfaceCapture = null;
                }
            }
            catch (Exception error)
            {
                if (surfaceCapture is not null)
                {
                    CompleteSurfaceCapture(surfaceCapture, null, error);
                    surfaceCapture = null;
                }
                throw;
            }
            finally
            {
                DestroySurfaceReadback(completedReadback);
                if (ReferenceEquals(_surfaceReadbackPending, completedReadback))
                    _surfaceReadbackPending = null;
            }
            surfaceReadback = null;
        }

        Fence presentFence = _presentFenceSupported ? _presentFences[imageIndex] : default;
        if (presentFence.Handle != 0)
        {
            try { Check(_vk.ResetFences(_device, 1, &presentFence), "reset presentation fence"); }
            catch (Exception error)
            {
                if (surfaceCapture is not null)
                    CompleteSurfaceCapture(surfaceCapture, null, error);
                throw;
            }
        }
        var fenceInfo = new SwapchainPresentFenceInfoEXT
        {
            SType = StructureType.SwapchainPresentFenceInfoExt,
            SwapchainCount = 1,
            PFences = &presentFence
        };
        SwapchainKHR swapchain = _swapchain;
        var present = new PresentInfoKHR
        {
            SType = StructureType.PresentInfoKhr,
            PNext = _presentFenceSupported ? &fenceInfo : null,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &rendered,
            SwapchainCount = 1,
            PSwapchains = &swapchain,
            PImageIndices = &imageIndex
        };
        _presentOutcomeUnknown = true;
        Result presented;
        try
        {
            if (_presentQueue.Handle == _graphicsQueue.Handle)
            {
                lock (_queueGate)
                    presented = _swapchainApi.QueuePresent(_presentQueue, &present);
            }
            else
                presented = _swapchainApi.QueuePresent(_presentQueue, &present);
        }
        catch (Exception error)
        {
            if (surfaceCapture is not null)
                CompleteSurfaceCapture(surfaceCapture, null, error);
            throw;
        }
        _presentOutcomeUnknown = false;
        // Out-of-date and surface-lost results still enqueue the presentation wait.
        if (presented is Result.Success or Result.SuboptimalKhr or Result.ErrorOutOfDateKhr or Result.ErrorSurfaceLostKhr)
        {
            _pendingPresentFence = presentFence;
            _presentationPending = true;
        }
        else if (presented == Result.ErrorDeviceLost)
        {
            _deviceLost = true;
            _hostedReleaseReason = HostedVulkanReleaseReason.DeviceLost;
            _presentationPending = false;
            _canvasWorker?.ReportDeviceLost();
        }
        else _completionUnknown = true;
        if (presented == Result.ErrorOutOfDateKhr)
        {
            if (surfaceCapture is not null)
                CompleteSurfaceCapture(surfaceCapture, null,
                    new InvalidOperationException("The Vulkan surface screenshot frame was not presented because the swapchain is out of date."));
            Console.WriteLine("Vulkan presentation reported an out-of-date swapchain; recreation is pending.");
            _recreateRequested = true;
            return false;
        }
        if (presented != Result.SuboptimalKhr)
        {
            try { Check(presented, "present rectangle frame"); }
            catch (Exception error)
            {
                if (surfaceCapture is not null)
                    CompleteSurfaceCapture(surfaceCapture, null, error);
                throw;
            }
        }
        if (surfaceCapture is not null)
        {
            if (capturedSurfacePixels is null)
                CompleteSurfaceCapture(surfaceCapture, null,
                    new InvalidOperationException("The Vulkan surface screenshot did not produce pixels from the presented frame."));
            else
                CompleteSurfaceCapture(surfaceCapture, capturedSurfacePixels);
        }
        _surfaceRecoveryPending = false;
        _recreateRequested = acquired == Result.SuboptimalKhr || presented == Result.SuboptimalKhr;
        if (!_startupComplete)
        {
            _startupComplete = true;
            Console.WriteLine($"Vulkan presentation started: {_deviceDescription}; FIFO; extent {_extent.Width}x{_extent.Height}.");
        }
        return true;
    }

    private Exception? DisposeDevice()
    {
        if (_surfaceCapture is { } surfaceCapture)
            CompleteSurfaceCapture(surfaceCapture, null,
                new ObjectDisposedException(nameof(VulkanRenderer), "The Wayland surface closed before its screenshot frame completed."));
        _canvasWorker?.SealAdmission(_deviceLost ? VulkanCanvasReleaseReason.DeviceLost : VulkanCanvasReleaseReason.Retired);
        if (_retainParents) return _retainedError;
        if (_completionUnknown) return new InvalidOperationException("Vulkan completion is unknown; device resources remain retained.");
        if (_device.Handle == 0)
            return null;
        bool deviceLost = false;
        if (_hostedRegistration is not null || _canvasRegistration is not null)
        {
            if (_acquireOutcomeUnknown || _submitOutcomeUnknown || _presentOutcomeUnknown || _completionUnknown)
            {
                _completionUnknown = true;
                return new InvalidOperationException("Vulkan work submission or completion is unknown; dependent resources remain retained.");
            }
            if (_framePending)
            {
                Fence fence = _frameFence;
                Result frame = _vk.WaitForFences(_device, 1, &fence, true, 2_000_000_000);
                if (frame == Result.Timeout)
                {
                    _completionUnknown = true;
                    return new TimeoutException("Timed out waiting for hosted or canvas Vulkan graphics completion; dependent resources remain retained.");
                }
                if (frame == Result.ErrorDeviceLost)
                {
                    deviceLost = true;
                    _framePending = false;
                    _canvasWorker?.ReportDeviceLost();
                    CompleteCanvasConsumer(deviceLost: true);
                }
                else if (frame != Result.Success)
                {
                    _completionUnknown = true;
                    return new VulkanFailure(frame, "hosted graphics retirement fence");
                }
                else
                {
                    _framePending = false;
                    _paintResources.RetireCompletedUploads();
                    CompleteCanvasConsumer();
                }
            }
            if (_pendingPresentFence.Handle != 0)
            {
                Fence fence = _pendingPresentFence;
                Result present = _vk.WaitForFences(_device, 1, &fence, true, 2_000_000_000);
                if (present == Result.Timeout)
                {
                    _completionUnknown = true;
                    return new TimeoutException("Timed out waiting for hosted or canvas Vulkan presentation completion; dependent resources remain retained.");
                }
                if (present == Result.ErrorDeviceLost)
                {
                    deviceLost = true;
                    _presentationPending = false;
                    _pendingPresentFence = default;
                    _canvasWorker?.ReportDeviceLost();
                }
                else if (present != Result.Success)
                {
                    _completionUnknown = true;
                return new VulkanFailure(present, "hosted or canvas presentation retirement fence");
                }
                else { _presentationPending = false; _pendingPresentFence = default; }
            }
            if (deviceLost) _deviceLost = true;
            _hostedReleaseReason = _deviceLost ? HostedVulkanReleaseReason.DeviceLost : HostedVulkanReleaseReason.Retired;
            if (_acquireOutstanding)
            {
                Exception? release = ReleaseHostedResources();
                _retainParents = true;
                _retainedError = release ?? new InvalidOperationException("A Vulkan swapchain image was acquired without a submitted frame; native resources remain retained.");
                return _retainedError;
            }
            if (_presentationPending && !_deviceLost)
            {
                _retainParents = true;
                _retainedError = new InvalidOperationException("Hosted Vulkan presentation completion is not observable; application and native resources remain retained.");
                return _retainedError;
            }
            if (RetireCanvasWorker() is { } canvasRetirementError)
                return canvasRetirementError;
        }
        else
        {
            if (_acquireOutcomeUnknown || _submitOutcomeUnknown || _presentOutcomeUnknown)
            {
                _completionUnknown = true;
                return new InvalidOperationException("Vulkan acquire, submission, or presentation outcome is unknown; device resources remain retained.");
            }
            if (_pendingPresentFence.Handle != 0)
            {
                Fence fence = _pendingPresentFence;
                Result result = _vk.WaitForFences(_device, 1, &fence, true, 2_000_000_000);
                if (result == Result.ErrorDeviceLost)
                {
                    deviceLost = true;
                }
                else if (result != Result.Success)
                {
                    _completionUnknown = true;
                    return new VulkanFailure(result, "cleanup presentation fence");
                }
            }
            if (_acquireOutstanding && !deviceLost && !_deviceLost)
            {
                Exception? acquireRetirement = RetireOrdinaryAcquire(out bool acquireDeviceLost);
                if (acquireRetirement is not null) return acquireRetirement;
                deviceLost |= acquireDeviceLost;
            }
            Result idle = _vk.DeviceWaitIdle(_device);
            if (idle == Result.ErrorDeviceLost) deviceLost = true;
            else if (idle != Result.Success)
            {
                _completionUnknown = true;
                return new VulkanFailure(idle, "cleanup DeviceWaitIdle");
            }
            else _paintResources.RetireCompletedUploads();
            if (_acquireOutstanding) _acquireOutstanding = false;
        }
        _deviceLost |= deviceLost;
        _hostedReleaseReason = _deviceLost ? HostedVulkanReleaseReason.DeviceLost : HostedVulkanReleaseReason.Retired;
        if (_surfaceReadbackPending is { } pendingSurfaceReadback)
        {
            DestroySurfaceReadback(pendingSurfaceReadback);
            _surfaceReadbackPending = null;
        }
        try { DestroySwapchain(retirePainter: true); }
        catch (Exception error)
        {
            if (_hostedCallbackFailed) { _retainParents = true; return error; }
            _retainParents = true;
            return error;
        }
        _paintResources.DestroyDeviceResources();
        if (_acquireSemaphore.Handle != 0) _vk.DestroySemaphore(_device, _acquireSemaphore, null);
        _acquireSemaphore = default;
        if (_frameFence.Handle != 0) _vk.DestroyFence(_device, _frameFence, null);
        _frameFence = default;
        if (_commandPool.Handle != 0) _vk.DestroyCommandPool(_device, _commandPool, null);
        _commandPool = default;
        _commandBuffer = default;
        _vk.DestroyDevice(_device, null);
        _device = default;
        _swapchainApi?.Dispose();
        _swapchainApi = null;
        _framePending = false;
        _presentFenceSupported = false;
        _completionUnknown = false;
        _deviceLost = false;
        _acquireOutcomeUnknown = _acquireOutstanding = _submitOutcomeUnknown = _presentOutcomeUnknown = false;
        _presentationPending = _presentRetirementUnknown = false;
        _hostedReleaseReason = HostedVulkanReleaseReason.Retired;
        return null;
    }

    private Exception? RetireOrdinaryAcquire(out bool deviceLost)
    {
        deviceLost = false;
        if (_framePending || _frameFence.Handle == 0)
        {
            _completionUnknown = true;
            return new InvalidOperationException("The frame fence cannot safely retire an acquired Vulkan image; dependent resources remain retained.");
        }

        Fence fence = _frameFence;
        Result reset = _vk.ResetFences(_device, 1, &fence);
        if (reset == Result.ErrorDeviceLost)
        {
            deviceLost = true;
            _deviceLost = true;
            return null;
        }
        if (reset != Result.Success)
        {
            _completionUnknown = true;
            return new VulkanFailure(reset, "reset acquire retirement fence");
        }

        Semaphore acquire = _acquireSemaphore;
        PipelineStageFlags stage = PipelineStageFlags.AllCommandsBit;
        var wait = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &acquire,
            PWaitDstStageMask = &stage
        };

        // Keep both the acquired-image proof and fence ownership live before the native call.
        _framePending = true;
        _submitOutcomeUnknown = true;
        Result submitted;
        lock (_queueGate)
            submitted = _vk.QueueSubmit(_graphicsQueue, 1, &wait, _frameFence);
        _submitOutcomeUnknown = false;
        if (submitted == Result.ErrorDeviceLost)
        {
            deviceLost = true;
            _deviceLost = true;
        }
        else if (submitted != Result.Success)
        {
            _completionUnknown = true;
            return new VulkanFailure(submitted, "submit acquire semaphore retirement wait");
        }

        Result retired = _vk.WaitForFences(_device, 1, &fence, true, 2_000_000_000);
        if (retired == Result.Success)
        {
            _framePending = false;
            _acquireOutstanding = false;
            return null;
        }
        if (retired == Result.ErrorDeviceLost)
        {
            deviceLost = true;
            _deviceLost = true;
            _framePending = false;
            _acquireOutstanding = false;
            return null;
        }

        _completionUnknown = true;
        return retired == Result.Timeout
            ? new TimeoutException("Timed out waiting for the acquired Vulkan image retirement fence; dependent resources remain retained.")
            : new VulkanFailure(retired, "acquire retirement fence");
    }

    internal VulkanRetirementResult Retire()
    {
        CheckOwner();
        if (_retirement is { } known) return known;
        _disposed = true;
        Exception? cleanup;
        try
        {
            cleanup = DisposeDevice();
        }
        catch (Exception error)
        {
            return RetainAfterFailure(error);
        }
        if (cleanup is not null) return RetainAfterFailure(cleanup);
        if (_completionUnknown || _retainParents)
            return RetainAfterFailure(_retainedError ?? new InvalidOperationException("Vulkan completion was not established; dependent resources remain retained."));
        try
        {
            if (_surface.Handle != 0)
                _destroySurface(_vk, _instance, _surface);
            _surface = default;
        }
        catch (Exception error) { return RetainAfterFailure(error); }
        try
        {
            _propertiesApi?.Dispose();
        }
        catch (Exception error) { return RetainAfterFailure(error); }
        try
        {
            _surfaceApi?.Dispose();
        }
        catch (Exception error) { return RetainAfterFailure(error); }
        try
        {
            if (_instance.Handle != 0) _vk.DestroyInstance(_instance, null);
            _instance = default;
        }
        catch (Exception error) { return RetainAfterFailure(error); }
        var errors = new List<Exception>();
        if (_canvasRetirementError is not null) errors.Add(_canvasRetirementError);
        try { _vk.Dispose(); } catch (Exception error) { errors.Add(error); }
        try { if (_ownsEditorTextProvider) _paintResources.EditorTextProvider?.Dispose(); } catch (Exception error) { errors.Add(error); }
        try { if (_ownsTextProvider) _paintResources.TextProvider?.Dispose(); } catch (Exception error) { errors.Add(error); }
        _retirement = new(VulkanRetirementState.Retired,
            errors.Count == 0 ? null : new AggregateException("Vulkan CPU cleanup failed after native retirement.", errors));
        return _retirement.Value;
    }

    private VulkanRetirementResult RetainAfterFailure(Exception error)
    {
        if (_canvasWorker is not null)
        {
            _canvasWorker.SealAdmission(_deviceLost ? VulkanCanvasReleaseReason.DeviceLost : VulkanCanvasReleaseReason.Retired);
            _canvasWorker.RetainGraph(error);
            if (_canvasWorker.TerminalError is { } canvasError && !ReferenceEquals(canvasError, error))
                error = new AggregateException("Canvas worker and renderer retirement both failed.", canvasError, error);
        }
        _retainParents = true;
        _retainedError = _retainedError is null ? error : new AggregateException(_retainedError, error);
        lock (RetainedGate) Retained.Add(this);
        _retirement = new(VulkanRetirementState.Retained, _retainedError);
        return _retirement.Value;
    }

    public void Dispose()
    {
        VulkanRetirementResult result = Retire();
        if (result.Error is not null) ExceptionDispatchInfo.Capture(result.Error).Throw();
    }

    private void CheckOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Vulkan frame and lifetime operations must run on their native UI thread.");
    }

    internal static void Check(Result result, string operation)
    {
        if (result != Result.Success)
            throw new VulkanFailure(result, operation);
    }

    internal sealed class VulkanFailure(Result result, string operation)
        : InvalidOperationException($"Vulkan {operation} failed: {result} ({(int)result}).")
    {
        internal Result Result { get; } = result;
        internal string Operation { get; } = operation;
    }
}
